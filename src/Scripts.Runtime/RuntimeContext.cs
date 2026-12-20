// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.CompilerServices;
using Scripts.Core;
using Scripts.Runtime.Http;
using Scripts.Runtime.Platform;

namespace Scripts.Runtime;

public interface IOutputChannel
{
    void Write(string text);

    void Flush();
}

public sealed partial class RuntimeContext
{
    private readonly List<FunctionValue> deferredActions = [];
    private readonly object liveLockGate = new();
    private readonly Dictionary<string, int> liveLockPaths = new(StringComparer.Ordinal);

    public ScriptsPolicy? Policy { get; set; }

    public int ScriptDepth { get; set; }

    internal bool AllowInterpretersForTests { get; set; }

    public PolicyAudit? PolicyAudit { get; set; }

    internal SandboxBroker? Broker { get; set; }

    private CookieJar? cookieJar;
    private HttpTransport? httpTransport;

    internal CookieJar GetOrCreateCookieJar(CookieSettings settings) =>
        LazyInitializer.EnsureInitialized(ref cookieJar, () => new CookieJar(settings));

    internal HttpTransport GetOrCreateHttpTransport(ScriptsPolicy policy) =>
        LazyInitializer.EnsureInitialized(ref httpTransport, () => new HttpTransport(policy));

    public Func<FunctionValue, IReadOnlyList<Value>, Value>? FunctionInvoker { get; set; }

    internal Func<FunctionValue, Value, Value>? FunctionInvokerOne { get; set; }

    internal Func<FunctionValue, Value, Value>? FunctionInvokerOneOwned { get; set; }

    internal Func<FunctionValue, Value, Value, Value>? FunctionInvokerTwo { get; set; }

    public Value Invoke(FunctionValue function, params Value[] arguments) =>
        (FunctionInvoker ?? throw new InvalidOperationException("FunctionInvoker not initialized"))(function, arguments);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal Value InvokeOne(FunctionValue function, Value argument) =>
        FunctionInvokerOne is { } invoker
            ? invoker(function, argument)
            : Invoke(function, argument);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal Value InvokeOneOwned(FunctionValue function, Value argument) =>
        FunctionInvokerOneOwned is { } invoker
            ? invoker(function, argument)
            : Invoke(function, argument);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal Value InvokeTwo(FunctionValue function, Value first, Value second) =>
        FunctionInvokerTwo is { } invoker
            ? invoker(function, first, second)
            : Invoke(function, first, second);

    public void RegisterDeferredAction(FunctionValue action) => deferredActions.Add(action);

    public bool DeferredBrokenPipe { get; private set; }

    internal void RecordDeferredBrokenPipe() => DeferredBrokenPipe = true;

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

    internal IDisposable SuspendingInterruptionForDeferredActions() => Interruption.Suspend();

    internal void AllowChildrenForDeferredActions() => ChildProcesses.AllowChildrenForDeferredActions();

    public void RegisterFileLock(string lockPath)
    {
        lock (liveLockGate)
        {
            liveLockPaths[lockPath] = liveLockPaths.TryGetValue(lockPath, out var count) ? count + 1 : 1;
        }
    }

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

public delegate Value StdlibImplementation(RuntimeContext context, Value[] arguments);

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
