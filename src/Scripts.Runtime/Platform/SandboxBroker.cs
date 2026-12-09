using System.Collections.Concurrent;
using System.Globalization;
using Scripts.Core;
using Scripts.Runtime.Processes;

namespace Scripts.Runtime.Platform;

/// <summary>
/// The trusted broker thread: it starts before Landlock/seccomp, so its own syscalls stay
/// unrestricted while every other thread is sandboxed. Each child is a namespace launcher spawned by
/// this thread; the launcher creates the user and PID namespaces and applies the policy. The
/// launcher is a direct child of scripts, so the existing ChildProcess wait/pump/terminate contract
/// is unchanged.
/// </summary>
internal sealed class SandboxBroker : IDisposable
{
    private readonly BlockingCollection<WorkItem> work = new();
    private readonly Thread worker;
    private readonly int policyFileDescriptor;
    private readonly bool hasRunCgroup;
    private int disposed;

    private SandboxBroker(int policyFileDescriptor, bool hasRunCgroup)
    {
        this.policyFileDescriptor = policyFileDescriptor;
        this.hasRunCgroup = hasRunCgroup;
        worker = new Thread(RunWorker)
        {
            IsBackground = true,
            Name = "scripts-sandbox-broker",
        };
    }

    public static bool TryStart(ScriptsPolicy policy, bool hasRunCgroup, out SandboxBroker? broker, out string reason)
    {
        broker = null;
        reason = string.Empty;
        if (!PolicyTransport.TryCreate(policy, policy.RunScriptDepth, out var policyFileDescriptor, out reason))
        {
            return false;
        }

        try
        {
            broker = new SandboxBroker(policyFileDescriptor, hasRunCgroup);
            broker.worker.Start();
            return true;
        }
        catch (Exception exception) when (exception is ThreadStateException or OutOfMemoryException)
        {
            Libc.Close(policyFileDescriptor);
            reason = $"cannot start the sandbox broker ({exception.Message})";
            return false;
        }
    }

    public ChildProcess Launch(
        SpawnSpec spec,
        int targetPolicyFileDescriptor,
        int targetAuditFileDescriptor,
        ChildProcessTable table,
        bool ownProcessGroup)
    {
        var item = new WorkItem(spec, targetPolicyFileDescriptor, targetAuditFileDescriptor, table, ownProcessGroup);
        try
        {
            work.Add(item);
        }
        catch (InvalidOperationException)
        {
            throw ProcessFailureException.Other(spec.Program, "the sandbox broker is closed");
        }

        return item.Completion.Task.GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        work.CompleteAdding();
        worker.Join();
        Libc.Close(policyFileDescriptor);
    }

    private void RunWorker()
    {
        foreach (var item in work.GetConsumingEnumerable())
        {
            try
            {
                item.Completion.SetResult(StartLauncher(item));
            }
            catch (Exception exception)
            {
                item.Completion.SetException(exception);
            }
        }
    }

    private ChildProcess StartLauncher(WorkItem item)
    {
        Span<int> descriptors = stackalloc int[2];
        var socketError = Libc.CreateSocketPair(
            Libc.AddressFamilyUnix,
            Libc.SocketStream | Libc.SocketCloseOnExec,
            0,
            descriptors);
        if (socketError != 0)
        {
            throw ProcessFailureException.Other(item.Spec.Program, $"cannot create the launcher channel (errno {socketError})");
        }

        var brokerEnd = descriptors[0];
        var launcherEnd = descriptors[1];
        var imageFileDescriptor = -1;
        ChildProcess? child = null;
        try
        {
            var request = new SandboxProtocol.LaunchRequest(
                item.Spec.ResolvedPath,
                item.Spec.Arguments,
                item.Spec.EnvironmentBlock,
                ApplyPolicy: item.TargetPolicyFileDescriptor < 0,
                HasRunCgroup: hasRunCgroup);

            // The launcher process is `unshare`, so `/proc/self/exe` there is `unshare`. Pass the running image as
            // an inherited descriptor instead: the launcher executes `/proc/self/fd/<image>`, which is the exact
            // inode of this scripts binary and cannot be replaced by a writable path.
            imageFileDescriptor = Libc.Open(
                NativeText.ToNullTerminated(ProcessFileProbe.RunningImagePath),
                Libc.OpenReadOnly | Libc.OpenCloseOnExec,
                0);
            if (imageFileDescriptor < 0)
            {
                throw ProcessFailureException.Other(item.Spec.Program, "cannot open the running scripts image");
            }

            var unshare = FindUnshare();
            if (unshare is null)
            {
                throw ProcessFailureException.Other(item.Spec.Program, "cannot locate the util-linux `unshare` helper");
            }

            var launcherSpec = new SpawnSpec(
                unshare,
                unshare,
                [
                    "--user",
                    "--map-root-user",
                    "--pid",
                    "--fork",
                    "--kill-child=SIGKILL",
                    "--",
                    $"/proc/self/fd/{SandboxProtocol.ChildImageFileDescriptor}",
                    "--internal-sandbox-launcher",
                ],
                ChildEnvironment.BuildEnviron(null),
                item.Spec.WorkingDirectory,
                item.Spec.RedirectInput,
                item.Spec.RedirectOutputs,
                item.Spec.OwnProcessGroup,
                InputFileDescriptor: item.Spec.InputFileDescriptor,
                PolicyFileDescriptor: item.TargetPolicyFileDescriptor >= 0
                    ? item.TargetPolicyFileDescriptor
                    : policyFileDescriptor,
                AuditFileDescriptor: item.TargetAuditFileDescriptor,
                RequestFileDescriptor: launcherEnd,
                ImageFileDescriptor: imageFileDescriptor);
            child = ChildProcess.Start(launcherSpec, item.Table, item.OwnProcessGroup, sandboxLaunch: true);
            Libc.Close(launcherEnd);
            launcherEnd = -1;

            // The launcher starts and reads fd 5; write after the spawn so a request larger than the
            // socket buffer cannot deadlock the broker before the reader exists.
            if (!SandboxProtocol.TryWriteRequest(brokerEnd, request, out var requestReason))
            {
                throw ProcessFailureException.Other(item.Spec.Program, requestReason);
            }

            var poll = new[]
            {
                new PollFileDescriptor { FileDescriptor = brokerEnd, Events = 1 },
            };
            if (Libc.Poll(poll, 1, 10_000) <= 0)
            {
                child.Kill();
                child.Dispose();
                throw ProcessFailureException.Other(item.Spec.Program, "the namespace launcher did not report ready");
            }

            if (!SandboxProtocol.TryReadStatus(brokerEnd, out var ready, out var statusReason, out _))
            {
                child.Kill();
                child.Dispose();
                throw ProcessFailureException.Other(item.Spec.Program, statusReason);
            }

            if (!ready)
            {
                child.Kill();
                child.Dispose();
                throw ProcessFailureException.Other(item.Spec.Program, statusReason);
            }

            StartMonitor(child);
            return child;
        }
        catch
        {
            if (child is not null)
            {
                child.Kill();
                child.Dispose();
            }

            throw;
        }
        finally
        {
            CloseIfOpen(brokerEnd);
            CloseIfOpen(launcherEnd);
            CloseIfOpen(imageFileDescriptor);
        }
    }

    private static void StartMonitor(ChildProcess child)
    {
        new Thread(() => Monitor(child))
        {
            IsBackground = true,
            Name = "scripts-sandbox-monitor",
        }.Start();
    }

    private static void Monitor(ChildProcess child)
    {
        // The unshare helper is the direct child; its child is the namespace init and the target is the
        // init's child. Record the descendant pids with their start times before the helper exits, then
        // kill only a pid that still names the same process. The helper's --kill-child is the primary
        // path; this is the SIGKILL/crash safety net.
        var descendants = new List<(int ProcessIdentifier, long StartTime)>();
        foreach (var processIdentifier in ProcessTree.DescendantsDeepestFirst(child.ProcessIdentifier))
        {
            if (TryReadStartTime(processIdentifier, out var startTime))
            {
                descendants.Add((processIdentifier, startTime));
            }
        }

        child.ExitSignal.Wait();
        foreach (var (processIdentifier, startTime) in descendants)
        {
            if (TryReadStartTime(processIdentifier, out var currentStartTime) && currentStartTime == startTime)
            {
                Libc.Kill(processIdentifier, Libc.SignalKill);
            }
        }
    }

    private static bool TryReadStartTime(int processIdentifier, out long startTime)
    {
        startTime = 0;
        try
        {
            var status = File.ReadAllText($"/proc/{processIdentifier}/stat");
            var close = status.LastIndexOf(')');
            if (close < 0)
            {
                return false;
            }

            var fields = status[(close + 2)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return fields.Length > 19
                && long.TryParse(fields[19], NumberStyles.None, CultureInfo.InvariantCulture, out startTime);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static string? FindUnshare()
    {
        foreach (var path in new[] { "/usr/bin/unshare", "/bin/unshare" })
        {
            if (File.Exists(path))
            {
                return path;
            }
        }

        return null;
    }

    private static void CloseIfOpen(int fileDescriptor)
    {
        if (fileDescriptor >= 0)
        {
            Libc.Close(fileDescriptor);
        }
    }

    private sealed record WorkItem(
        SpawnSpec Spec,
        int TargetPolicyFileDescriptor,
        int TargetAuditFileDescriptor,
        ChildProcessTable Table,
        bool OwnProcessGroup)
    {
        public TaskCompletionSource<ChildProcess> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
