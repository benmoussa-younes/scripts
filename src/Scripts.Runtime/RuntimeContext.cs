using Scripts.Core;
using Scripts.Runtime.Http;
using Scripts.Runtime.Platform;

namespace Scripts.Runtime;

/// <summary>Buffered text sink for io.write_standard_output_line/io.write_standard_error_line. Implementations are provided by the output layer.</summary>
public interface IOutputChannel
{
    /// <summary>Writes text as UTF-8 (no BOM). Raises BrokenPipeTermination on EPIPE and RuntimeFailure(SCRIPTS-RUNTIME-0019) on any other write error.</summary>
    void Write(string text);

    void Flush();
}

/// <summary>Services shared by every stdlib implementation. The interpreter creates one per run.</summary>
public sealed partial class RuntimeContext
{
    private readonly List<FunctionValue> deferredActions = [];
    private readonly object liveLockGate = new();
    private readonly Dictionary<string, int> liveLockPaths = new(StringComparer.Ordinal);

    /// <summary>The capability policy of the run, or null when the script runs with ambient authority.</summary>
    public ScriptsPolicy? Policy { get; set; }

    /// <summary>
    /// The inherited script-child depth when no policy carries it. A policy's <c>RunScriptDepth</c> is the
    /// authority under a profile; this value carries the cap on the ambient path.
    /// </summary>
    public int ScriptDepth { get; set; }

    /// <summary>
    /// Test-only: the runtime's launch plumbing is exercised with interpreters, while the production App applies
    /// the target-kind rule. Set only by <c>Scripts.Runtime.Tests</c>; never by the App.
    /// </summary>
    internal bool AllowInterpretersForTests { get; set; }

    public PolicyAudit? PolicyAudit { get; set; }

    /// <summary>The trusted broker thread started before the sandbox; null without a policy.</summary>
    internal SandboxBroker? Broker { get; set; }

    /// <summary>The run's cookie jar when <c>network.cookies</c> is enabled; null means no jar.</summary>
    private CookieJar? cookieJar;

    internal CookieJar GetOrCreateCookieJar(CookieSettings settings) =>
        LazyInitializer.EnsureInitialized(ref cookieJar, () => new CookieJar(settings));

    /// <summary>Set by the interpreter: calls a user function/lambda (counts toward the call depth limit, checks for interruption).</summary>
    public Func<FunctionValue, IReadOnlyList<Value>, Value>? FunctionInvoker { get; set; }

    /// <summary>
    /// Calls <paramref name="function"/> with <paramref name="arguments"/>.
    /// </summary>
    /// <remarks>
    /// The <see cref="FunctionInvoker"/> implementation may <b>reuse the
    /// <paramref name="arguments"/> array in place</b> (replacing its elements with their deep copies) to avoid one
    /// allocation per call. The caller must therefore <b>never</b> share this array: in normal use it comes
    /// from <c>params</c>, hence fresh on each call. Passing a persistent array would corrupt the caller.
    /// </remarks>
    public Value Invoke(FunctionValue function, params Value[] arguments) =>
        (FunctionInvoker ?? throw new InvalidOperationException("FunctionInvoker not initialized"))(function, arguments);

    /// <summary>
    /// Registers <paramref name="action"/> for the end of the script (`process.defer`). Actions are invoked in reverse
    /// registration order (LIFO) by the interpreter, on every termination path, after <c>Shutdown()</c>'s flush.
    /// </summary>
    public void RegisterDeferredAction(FunctionValue action) => deferredActions.Add(action);

    /// <summary>
    /// True when a <c>process.defer</c> action caught a <see cref="BrokenPipeTermination"/> (EPIPE). EPIPE is not a
    /// failure (the <c>io.write_standard_output</c>/<c>io.write_standard_output_line</c> contract makes it a silent 141), so the deferred-action chain keeps
    /// running and the CLI maps this flag to 141 only when the run itself was a success termination.
    /// </summary>
    public bool DeferredBrokenPipe { get; private set; }

    /// <summary>Records an EPIPE swallowed by a deferred action; keeps the remaining LIFO actions running.</summary>
    internal void RecordDeferredBrokenPipe() => DeferredBrokenPipe = true;

    /// <summary>The pending deferred actions in LIFO order, consuming the list; empty when none was registered.</summary>
    internal IReadOnlyList<FunctionValue> TakeDeferredActionsInReverseOrder()
    {
        if (deferredActions.Count == 0)
        {
            return [];
        }

        var actions = new List<FunctionValue>(deferredActions);
        actions.Reverse();
        deferredActions.Clear();
        return actions;
    }

    /// <summary>
    /// Suspends signal interruption for the duration of the returned scope (the deferred-action drain). A pending signal
    /// stays recorded — the run already reports it — but no longer aborts deferred cleaning that calls the stdlib.
    /// </summary>
    internal IDisposable SuspendingInterruptionForDeferredActions() => Interruption.Suspend();

    /// <summary>
    /// Allows subprocesses launched by deferred cleanup actions to run: after a signal, the child table would otherwise
    /// kill any child created during the drain. Called once when the drain starts.
    /// </summary>
    internal void AllowChildrenForDeferredActions() => ChildProcesses.AllowChildrenForDeferredActions();

    /// <summary>Records a live file lock acquired by this run, so a temporary-directory release can refuse to unlink its inode.</summary>
    public void RegisterFileLock(string lockPath)
    {
        lock (liveLockGate)
        {
            liveLockPaths[lockPath] = liveLockPaths.TryGetValue(lockPath, out var count) ? count + 1 : 1;
        }
    }

    /// <summary>Forgets one live lock after its descriptor was closed; a repeated release is a no-op.</summary>
    public void UnregisterFileLock(string lockPath)
    {
        lock (liveLockGate)
        {
            if (!liveLockPaths.TryGetValue(lockPath, out var count))
            {
                return;
            }

            if (count <= 1)
            {
                liveLockPaths.Remove(lockPath);
            }
            else
            {
                liveLockPaths[lockPath] = count - 1;
            }
        }
    }

    /// <summary>True when this run holds at least one live lock on a path inside <paramref name="directoryPath"/>.</summary>
    public bool HasFileLockUnder(string directoryPath)
    {
        var directory = directoryPath.TrimEnd('/');
        var prefix = directory + "/";
        lock (liveLockGate)
        {
            foreach (var lockPath in liveLockPaths.Keys)
            {
                var candidate = lockPath.TrimEnd('/');
                if (string.Equals(candidate, directory, StringComparison.Ordinal)
                    || candidate.StartsWith(prefix, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }
}

/// <summary>Stdlib implementation: arguments are the receiver first (methods only) then the parameters in catalog order.</summary>
public delegate Value StdlibImplementation(RuntimeContext context, Value[] arguments);

/// <summary>Table from StdlibEntry.QualifiedName (e.g. "filesystem.read_file", "path.join", "list&lt;T&gt;.filter") to its implementation.</summary>
public static class StdlibRegistry
{
    private static readonly Lazy<Dictionary<string, StdlibImplementation>> Table = new(Build);

    public static StdlibImplementation Get(string qualifiedName) =>
        Table.Value.TryGetValue(qualifiedName, out var implementation)
            ? implementation
            : throw new InvalidOperationException($"stdlib function without implementation: {qualifiedName}");

    public static IReadOnlyCollection<string> ImplementedNames => Table.Value.Keys;

    private static Dictionary<string, StdlibImplementation> Build()
    {
        var table = new Dictionary<string, StdlibImplementation>(StringComparer.Ordinal);
        PureStdlib.Register(table);
        SystemStdlib.Register(table);
        return table;
    }
}
