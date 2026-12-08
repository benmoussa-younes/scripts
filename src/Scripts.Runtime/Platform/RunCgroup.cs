using System.Globalization;
using System.Text;
using Scripts.Core;
using Scripts.Runtime.Processes;

namespace Scripts.Runtime.Platform;

/// <summary>
/// The run cgroup: one delegated cgroup v2 subtree per policy run, created before Landlock.
/// The interpreter moves itself in, so every child inherits the aggregate memory, pids and
/// wall-clock boundary; a trusted janitor outside the sandbox kills the remaining tree and
/// removes the directory when the interpreter exits or the wall clock expires.
/// </summary>
internal sealed class RunCgroup : IDisposable
{
    private readonly string? directory;
    private readonly int originalProcsFileDescriptor;
    private readonly int releaseFileDescriptor;
    private int disposed;

    private RunCgroup(string? directory, int originalProcsFileDescriptor, int releaseFileDescriptor)
    {
        this.directory = directory;
        this.originalProcsFileDescriptor = originalProcsFileDescriptor;
        this.releaseFileDescriptor = releaseFileDescriptor;
    }

    /// <summary>
    /// Creates the run cgroup when this process owns the policy run. A policy without the new
    /// aggregate limits is best effort: a host without delegated cgroups keeps the old rlimits.
    /// A policy that asks for <c>memory_bytes</c> or <c>wall_seconds</c> fails closed when the
    /// cgroup cannot be created.
    /// </summary>
    public static bool TryCreate(ScriptsPolicy policy, bool enabled, out RunCgroup? runCgroup, out string reason)
    {
        runCgroup = null;
        reason = string.Empty;
        if (!enabled)
        {
            return true;
        }

        var requiresCgroup = policy.Limits.MemoryBytes > 0 || policy.Limits.WallSeconds > 0;
        if (!TryFindParent(out var parent, out var original, out var parentReason))
        {
            if (requiresCgroup)
            {
                reason = $"the policy requests an aggregate limit but cgroup v2 delegation is unavailable: {parentReason}";
                return false;
            }

            return true;
        }

        var name = string.Create(
            CultureInfo.InvariantCulture,
            $"scripts-run-{Environment.ProcessId}-{Random.Shared.Next(0, int.MaxValue):x8}");
        var directory = Path.Combine(parent, name);
        var procsFileDescriptor = -1;
        var originalProcsFileDescriptor = -1;
        var killFileDescriptor = -1;
        var releaseRead = -1;
        var releaseWrite = -1;
        try
        {
            Directory.CreateDirectory(directory);
            if (policy.Limits.MemoryBytes > 0)
            {
                WriteFile(directory, "memory.max", policy.Limits.MemoryBytes.ToString(CultureInfo.InvariantCulture));
                WriteFile(directory, "memory.swap.max", "0");
            }

            WriteFile(directory, "pids.max", policy.Limits.Processes.ToString(CultureInfo.InvariantCulture));

            procsFileDescriptor = OpenWrite(Path.Combine(directory, "cgroup.procs"));
            originalProcsFileDescriptor = OpenWrite(Path.Combine(original, "cgroup.procs"));
            killFileDescriptor = OpenWrite(Path.Combine(directory, "cgroup.kill"));
            Span<int> releasePipe = stackalloc int[2];
            if (Libc.CreatePipe(releasePipe, Libc.OpenCloseOnExec) != 0)
            {
                throw new IOException($"cannot create the cgroup janitor pipe (errno {System.Runtime.InteropServices.Marshal.GetLastPInvokeError()})");
            }

            releaseRead = releasePipe[0];
            releaseWrite = releasePipe[1];
            if (!SpawnJanitor(directory, killFileDescriptor, releaseRead, policy.Limits.WallSeconds, out var janitorReason))
            {
                throw new IOException(janitorReason);
            }

            Libc.Close(releaseRead);
            releaseRead = -1;
            Libc.Close(killFileDescriptor);
            killFileDescriptor = -1;

            WritePid(procsFileDescriptor, Environment.ProcessId);
            Libc.Close(procsFileDescriptor);
            procsFileDescriptor = -1;

            runCgroup = new RunCgroup(directory, originalProcsFileDescriptor, releaseWrite);
            originalProcsFileDescriptor = -1;
            releaseWrite = -1;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ErrorCleanup(directory, killFileDescriptor);
            CloseIfOpen(ref procsFileDescriptor);
            CloseIfOpen(ref originalProcsFileDescriptor);
            CloseIfOpen(ref releaseRead);
            CloseIfOpen(ref releaseWrite);
            if (requiresCgroup)
            {
                reason = exception.Message;
                return false;
            }

            return true;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0 || directory is null)
        {
            return;
        }

        // Move the interpreter out of the run cgroup before releasing the janitor, so the janitor's
        // final cgroup.kill cannot kill the process that is cleaning up.
        try
        {
            WritePid(originalProcsFileDescriptor, Environment.ProcessId);
        }
        catch (IOException)
        {
            // The run is ending; the janitor's kill still covers any remaining children.
        }

        Libc.Close(originalProcsFileDescriptor);
        Span<byte> release = [1];
        if (Libc.Write(releaseFileDescriptor, release, 1) < 0)
        {
            // EOF is the janitor's other signal; closing below is enough.
        }

        Libc.Close(releaseFileDescriptor);
    }

    private static bool SpawnJanitor(
        string directory,
        int killFileDescriptor,
        int releaseRead,
        long wallSeconds,
        out string reason)
    {
        reason = string.Empty;
        var processPath = Environment.ProcessPath;
        if (string.IsNullOrEmpty(processPath))
        {
            reason = "cannot locate the scripts binary for the cgroup janitor";
            return false;
        }

        var arguments = new[]
        {
            "--internal-cgroup-janitor",
            directory,
            Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
            wallSeconds.ToString(CultureInfo.InvariantCulture),
        };
        var spec = new SpawnSpec(
            processPath,
            processPath,
            arguments,
            ChildEnvironment.BuildEnviron(null),
            null,
            RedirectInput: true,
            RedirectOutputs: false,
            OwnProcessGroup: true,
            InputFileDescriptor: releaseRead,
            PolicyFileDescriptor: killFileDescriptor);
        var errno = PosixSpawn.TryLaunch(spec, out var janitor);
        if (errno != 0)
        {
            reason = $"cannot start the cgroup janitor (errno {errno})";
            return false;
        }

        // The janitor outlives the interpreter; a background waiter keeps the child table clean while
        // the interpreter is alive, and init reaps it after the interpreter exits.
        var processIdentifier = janitor!.ProcessIdentifier;
        new Thread(() => PosixSpawn.TryWait(processIdentifier, out _))
        {
            IsBackground = true,
            Name = "scripts-cgroup-janitor-exit",
        }.Start();
        return true;
    }

    private static void WriteFile(string directory, string name, string content) =>
        File.WriteAllText(Path.Combine(directory, name), content, new UTF8Encoding(false));

    private static int OpenWrite(string path) =>
        Libc.Open(NativeFileSystem.ToNativePath(path), Libc.OpenWriteOnly | Libc.OpenCloseOnExec, 0);

    private static void WritePid(int fileDescriptor, int processIdentifier)
    {
        var bytes = Encoding.ASCII.GetBytes(processIdentifier.ToString(CultureInfo.InvariantCulture));
        if (Libc.Write(fileDescriptor, bytes, (nuint)bytes.Length) < 0)
        {
            throw new IOException($"cannot write the process to cgroup.procs (errno {System.Runtime.InteropServices.Marshal.GetLastPInvokeError()})");
        }
    }

    private static void CloseIfOpen(ref int fileDescriptor)
    {
        if (fileDescriptor >= 0)
        {
            Libc.Close(fileDescriptor);
            fileDescriptor = -1;
        }
    }

    private static void ErrorCleanup(string directory, int killFileDescriptor)
    {
        if (killFileDescriptor >= 0)
        {
            Span<byte> kill = [1];
            Libc.Write(killFileDescriptor, kill, 1);
            Libc.Close(killFileDescriptor);
        }

        try
        {
            Directory.Delete(directory, recursive: false);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static bool TryFindParent(out string parent, out string original, out string reason)
    {
        parent = string.Empty;
        original = string.Empty;
        reason = string.Empty;
        string current;
        try
        {
            var text = File.ReadAllText("/proc/self/cgroup");
            var marker = text.IndexOf("0::", StringComparison.Ordinal);
            if (marker < 0)
            {
                reason = "cannot read the cgroup v2 membership from /proc/self/cgroup";
                return false;
            }

            current = text[(marker + 3)..].TrimEnd('\n');
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            reason = $"cannot read /proc/self/cgroup: {exception.Message}";
            return false;
        }

        original = "/sys/fs/cgroup" + current;
        var candidate = original;
        while (candidate.Length > "/sys/fs/cgroup".Length)
        {
            if (IsDelegatedParent(candidate))
            {
                parent = candidate;
                return true;
            }

            var slash = candidate.LastIndexOf('/');
            if (slash <= "/sys/fs/cgroup".Length)
            {
                break;
            }

            candidate = candidate[..slash];
        }

        reason = "no cgroup with delegated memory and pids controllers and no processes";
        return false;
    }

    private static bool IsDelegatedParent(string directory)
    {
        try
        {
            var controllers = File.ReadAllText(Path.Combine(directory, "cgroup.controllers"));
            var subtree = File.ReadAllText(Path.Combine(directory, "cgroup.subtree_control"));
            var procs = File.ReadAllText(Path.Combine(directory, "cgroup.procs"));
            return controllers.Contains("memory", StringComparison.Ordinal)
                && controllers.Contains("pids", StringComparison.Ordinal)
                && subtree.Contains("memory", StringComparison.Ordinal)
                && subtree.Contains("pids", StringComparison.Ordinal)
                && procs.Trim().Length == 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

}

/// <summary>
/// The trusted cgroup janitor: it is spawned before Landlock and stays outside the sandbox. It
/// waits on stdin, kills the run cgroup when the interpreter exits, and removes the directory; a
/// positive wall clock sends SIGTERM to the interpreter first, then kills the cgroup after a grace
/// period.
/// </summary>
internal static class CgroupJanitor
{
    public static int Run(IReadOnlyList<string> arguments)
    {
        if (arguments.Count != 4
            || !int.TryParse(arguments[2], NumberStyles.None, CultureInfo.InvariantCulture, out var interpreter)
            || !long.TryParse(arguments[3], NumberStyles.None, CultureInfo.InvariantCulture, out var wallSeconds))
        {
            return 2;
        }

        var directory = arguments[1];
        var killFileDescriptor = PolicyTransport.ChildFileDescriptor;
        var done = 0;
        if (wallSeconds > 0)
        {
            new Thread(() =>
            {
                Thread.Sleep(TimeSpan.FromSeconds(wallSeconds));
                if (Volatile.Read(ref done) != 0)
                {
                    return;
                }

                if (IsInCgroup(directory, interpreter))
                {
                    Libc.Kill(interpreter, Libc.SignalTerminate);
                }

                Thread.Sleep(TimeSpan.FromSeconds(2));
                if (Volatile.Read(ref done) == 0)
                {
                    WriteKill(killFileDescriptor);
                }
            })
            {
                IsBackground = true,
                Name = "scripts-cgroup-wall-clock",
            }.Start();
        }

        Span<byte> buffer = stackalloc byte[1];
        while (Libc.Read(0, buffer, 1) > 0)
        {
        }

        Volatile.Write(ref done, 1);
        WriteKill(killFileDescriptor);
        WaitForEmpty(directory);
        Libc.Close(killFileDescriptor);
        try
        {
            Directory.Delete(directory, recursive: false);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return 0;
    }

    private static void WriteKill(int fileDescriptor)
    {
        Span<byte> kill = [1];
        Libc.Write(fileDescriptor, kill, 1);
    }

    private static bool IsInCgroup(string directory, int processIdentifier)
    {
        try
        {
            var procs = File.ReadAllText(Path.Combine(directory, "cgroup.procs"));
            return procs
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Trim())
                .Contains(processIdentifier.ToString(CultureInfo.InvariantCulture), StringComparer.Ordinal);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void WaitForEmpty(string directory)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            try
            {
                var events = File.ReadAllText(Path.Combine(directory, "cgroup.events"));
                if (events.Contains("populated 0", StringComparison.Ordinal))
                {
                    return;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return;
            }

            Thread.Sleep(10);
        }
    }
}
