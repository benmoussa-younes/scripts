using System.Runtime.InteropServices;
using Scripts.Runtime.Processes;

namespace Scripts.Runtime.Platform;

/// <summary>
/// The hidden namespace launcher: the broker thread starts it as a direct child of scripts; it creates
/// the user and PID namespaces, applies the policy (or lets a scripts child apply it), spawns the
/// target as namespace PID 1 and waits. The target's exit code is the launcher's exit code, so the
/// existing ChildProcess wait/pump/terminate contract stays intact.
/// </summary>
internal static class SandboxLauncher
{
    private static int targetProcessIdentifier;

    public static int Run()
    {
        // The running image descriptor only exists so `unshare` can execute this exact inode. The target must
        // not inherit it.
        Libc.Close(SandboxProtocol.ChildImageFileDescriptor);

        if (!SandboxProtocol.TryReadRequest(SandboxProtocol.ChildRequestFileDescriptor, out var request, out var reason)
            || request is null)
        {
            WriteFailure(reason);
            return 126;
        }

        var policyFileDescriptor = PolicyTransport.ChildFileDescriptor;
        var auditFileDescriptor = PolicyTransport.ChildAuditFileDescriptor;
        var targetPolicyFileDescriptor = -1;
        var targetAuditFileDescriptor = -1;

        if (request.ApplyPolicy)
        {
            if (!PolicyTransport.TryRead(policyFileDescriptor, out var policy, out reason) || policy is null)
            {
                WriteFailure(reason);
                return 126;
            }

            // The running image is the runtime itself, not a pinned script program: it may start the trusted
            // compiler subcommands under this policy, and a script child carries its own target descriptor.
            if (!string.Equals(request.ResolvedPath, ProcessFileProbe.RunningImagePath, StringComparison.Ordinal)
                && !policy.TryVerifyPinnedProgram(request.ResolvedPath, out reason))
            {
                WriteFailure(reason);
                return 126;
            }

            if (!NativeSandbox.ApplyKernel(policy, request.HasRunCgroup, out reason))
            {
                WriteFailure(reason);
                return 126;
            }
        }
        else
        {
            targetPolicyFileDescriptor = policyFileDescriptor;
            targetAuditFileDescriptor = auditFileDescriptor;
        }

        var target = new SpawnSpec(
            request.ResolvedPath,
            request.ResolvedPath,
            request.Arguments,
            request.EnvironmentBlock,
            WorkingDirectory: null,
            RedirectInput: false,
            RedirectOutputs: false,
            OwnProcessGroup: false,
            PolicyFileDescriptor: targetPolicyFileDescriptor,
            AuditFileDescriptor: targetAuditFileDescriptor);
        var errno = PosixSpawn.TryLaunch(target, out var spawned);
        if (errno != 0 || spawned is null)
        {
            WriteFailure($"cannot start the namespace target (errno {errno})");
            return 126;
        }

        Volatile.Write(ref targetProcessIdentifier, spawned.ProcessIdentifier);
        using var terminateSignal = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);
        using var interruptSignal = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
        using var hangUpSignal = PosixSignalRegistration.Create(PosixSignal.SIGHUP, Stop);

        if (!SandboxProtocol.TryWriteStatus(
                SandboxProtocol.ChildRequestFileDescriptor,
                ready: true,
                string.Empty,
                spawned.ProcessIdentifier))
        {
            StopTarget();
            return 126;
        }

        Libc.Close(SandboxProtocol.ChildRequestFileDescriptor);
        var waitError = PosixSpawn.WaitForExitState(spawned.ProcessIdentifier);
        if (waitError != 0)
        {
            return 126;
        }

        waitError = PosixSpawn.ReapExited(spawned.ProcessIdentifier, out var exitCode);
        return waitError == 0 ? exitCode : 126;
    }

    private static void Stop(PosixSignalContext context)
    {
        context.Cancel = true;
        StopTarget();
    }

    private static void StopTarget()
    {
        var processIdentifier = Volatile.Read(ref targetProcessIdentifier);
        if (processIdentifier > 0)
        {
            Libc.Kill(processIdentifier, Libc.SignalKill);
        }
    }

    private static void WriteFailure(string reason) =>
        SandboxProtocol.TryWriteStatus(
            SandboxProtocol.ChildRequestFileDescriptor,
            ready: false,
            string.IsNullOrEmpty(reason) ? "the sandbox launcher failed" : reason,
            targetHostPid: -1);
}
