using Scripts.Core;
using Scripts.Runtime.Platform;

namespace Scripts.Runtime.Processes;

/// <summary>process.run/process.run_inherit, process.spawn, process.wait_for_process, process.terminate (SPEC-STDLIB §7.3). Expected failures are ProcessFailureException.</summary>
internal static class ProcessOperations
{
    /// <summary>
    /// process.run: captures one run_request in its own working directory and environment. A zero deadline means no
    /// deadline, a negative one is invalid_argument (DESIGN §7.3).
    /// </summary>
    public static RecordValue ExecuteRequest(RuntimeContext context, RunRequestData request)
    {
        if (request.TimeoutMilliseconds < 0)
        {
            throw ProcessFailureException.InvalidArgument(request.Program, "the timeout must not be negative");
        }

        var timeout = ProcessTimings.ToTimeout(request.TimeoutMilliseconds);
        return RunCaptured(
            context,
            request.Program,
            request.StandardInput,
            request.StandardInputFile,
            timeout,
            request.TimeoutMilliseconds,
            inputFile => LaunchWithInput(
                context,
                request.Program,
                request.Arguments,
                redirectInput: true,
                redirectOutputs: true,
                request.LaunchContext,
                inputFile));
    }

    /// <summary>
    /// process.run_script: runs a .scs child with the same binary and the parent policy carried in an
    /// inherited descriptor. The child path is resolved against the parent script's directory.
    /// </summary>
    public static RecordValue ExecuteScript(RuntimeContext context, RunRequestData request)
    {
        if (request.TimeoutMilliseconds < 0)
        {
            throw ProcessFailureException.InvalidArgument(request.Program, "the timeout must not be negative");
        }

        var timeout = ProcessTimings.ToTimeout(request.TimeoutMilliseconds);
        var childScript = ResolveChildScript(context, request);
        var depth = context.Policy?.RunScriptDepth ?? 0;
        if (depth >= ScriptsPolicy.MaximumRunScriptDepth)
        {
            throw ProcessFailureException.InvalidArgument(
                request.Program,
                $"the run_script depth limit ({ScriptsPolicy.MaximumRunScriptDepth}) is reached");
        }

        if (!PolicyTransport.TryCreate(context.Policy!, depth + 1, out var policyFileDescriptor, out var reason))
        {
            throw ProcessFailureException.Other(request.Program, reason);
        }

        var auditFileDescriptor = -1;
        try
        {
            auditFileDescriptor = OpenAuditDescriptor(context, request.Program);
            context.PolicyAudit?.Record("process", "allow", $"run_script {childScript}");
            return RunCaptured(
                context,
                request.Program,
                request.StandardInput,
                request.StandardInputFile,
                timeout,
                request.TimeoutMilliseconds,
                inputFile => LaunchInterpreterWithInput(
                    context,
                    childScript,
                    request,
                    redirectInput: true,
                    redirectOutputs: true,
                    inputFile,
                    policyFileDescriptor,
                    auditFileDescriptor));
        }
        finally
        {
            Libc.Close(policyFileDescriptor);
            if (auditFileDescriptor >= 0)
            {
                Libc.Close(auditFileDescriptor);
            }
        }
    }

    /// <summary>
    /// process.run_script_inherit: the same child, sharing scripts's stdin/stdout/stderr; the request's
    /// standard input must be empty because stdin is inherited.
    /// </summary>
    public static long ExecuteScriptInheriting(RuntimeContext context, RunRequestData request)
    {
        if (request.StandardInput.Length != 0)
        {
            throw ProcessFailureException.InvalidArgument(
                request.Program, "the standard input must be empty: process.run_script_inherit inherits stdin");
        }

        if (request.TimeoutMilliseconds < 0)
        {
            throw ProcessFailureException.InvalidArgument(request.Program, "the timeout must not be negative");
        }

        context.FlushAll();
        var timeout = ProcessTimings.ToTimeout(request.TimeoutMilliseconds);
        var childScript = ResolveChildScript(context, request);
        var depth = context.Policy?.RunScriptDepth ?? 0;
        if (depth >= ScriptsPolicy.MaximumRunScriptDepth)
        {
            throw ProcessFailureException.InvalidArgument(
                request.Program,
                $"the run_script depth limit ({ScriptsPolicy.MaximumRunScriptDepth}) is reached");
        }

        if (!PolicyTransport.TryCreate(context.Policy!, depth + 1, out var policyFileDescriptor, out var reason))
        {
            throw ProcessFailureException.Other(request.Program, reason);
        }

        var auditFileDescriptor = -1;
        try
        {
            auditFileDescriptor = OpenAuditDescriptor(context, request.Program);
            context.PolicyAudit?.Record("process", "allow", $"run_script {childScript}");
            return RunInheriting(
                context,
                request.Program,
                request.StandardInput,
                request.StandardInputFile,
                timeout,
                request.TimeoutMilliseconds,
                inputFile => LaunchInterpreterWithInput(
                    context,
                    childScript,
                    request,
                    redirectInput: false,
                    redirectOutputs: context.CapturesChildStreams,
                    inputFile,
                    policyFileDescriptor,
                    auditFileDescriptor));
        }
        finally
        {
            Libc.Close(policyFileDescriptor);
            if (auditFileDescriptor >= 0)
            {
                Libc.Close(auditFileDescriptor);
            }
        }
    }

    private static long CapturedOutputLimit(RuntimeContext context) =>
        context.Policy?.Limits.CapturedOutputBytes ?? PolicyLimits.Default.CapturedOutputBytes;

    private static int OpenAuditDescriptor(RuntimeContext context, string program)
    {
        if (context.PolicyAudit is not { } audit)
        {
            return -1;
        }

        if (!audit.TryDuplicateInherited(out var fileDescriptor, out var reason))
        {
            throw ProcessFailureException.Other(program, reason);
        }

        return fileDescriptor;
    }

    private static RecordValue RunCaptured(
        RuntimeContext context,
        string program,
        string standardInput,
        string standardInputFile,
        TimeSpan? timeout,
        long? timeoutMilliseconds,
        Func<StandardInputFile?, ChildProcess> launch)
    {
        var inputFile = StandardInputFile.Prepare(program, standardInput, standardInputFile, context.ThrowIfInterrupted);
        var usesInputFile = inputFile is not null;
        using var child = launch(inputFile);
        var standardOutput = new BufferingSink(CapturedOutputLimit(context), child.Kill);
        var standardError = new BufferingSink(CapturedOutputLimit(context), child.Kill);
        child.StartPumps(standardOutput, standardError);
        // A file input is already wired to fd 0 by the launch: scripts never reads its bytes. Otherwise an empty
        // standard input closes the child's stdin immediately: a dedicated feeder thread is only needed when
        // there are bytes to write (SPEC-STDLIB §7.3). This also keeps the failure path of a launch under a low
        // descriptor limit from accumulating feeder resources.
        if (!usesInputFile)
        {
            if (string.IsNullOrEmpty(standardInput))
            {
                child.CloseStandardInput();
            }
            else
            {
                child.FeedStandardInputAndClose(NativeText.ToBytes(standardInput));
            }
        }

        if (!child.WaitForCompletion(context.Interruption, timeout))
        {
            child.Terminate();
            throw ProcessFailureException.TimedOut(program, timeoutMilliseconds!.Value);
        }

        return CreateProcessResult(child.ExitCode, standardOutput, standardError, program);
    }

    /// <summary>
    /// process.run_inherit: runs one run_request sharing scripts's stdin/stdout/stderr, or pumping stdout/stderr into the
    /// capture buffers in capture mode (DESIGN §7.3). The standard input must be empty (it is inherited) and the
    /// deadline must not be negative; a non-zero exit code is data.
    /// </summary>
    public static long ExecuteRequestInheriting(RuntimeContext context, RunRequestData request)
    {
        if (request.StandardInput.Length != 0)
        {
            throw ProcessFailureException.InvalidArgument(
                request.Program, "the standard input must be empty: process.run_inherit inherits stdin");
        }

        if (request.TimeoutMilliseconds < 0)
        {
            throw ProcessFailureException.InvalidArgument(request.Program, "the timeout must not be negative");
        }

        // Flush scripts's output first: a flush failure terminates the call and must not leave a prepared input
        // descriptor undisposed (the file is opened only after every pre-launch step that can fail this way).
        context.FlushAll();
        var timeout = ProcessTimings.ToTimeout(request.TimeoutMilliseconds);
        return RunInheriting(
            context,
            request.Program,
            request.StandardInput,
            request.StandardInputFile,
            timeout,
            request.TimeoutMilliseconds,
            inputFile => LaunchWithInput(
                context,
                request.Program,
                request.Arguments,
                redirectInput: false,
                redirectOutputs: context.CapturesChildStreams,
                request.LaunchContext,
                inputFile));
    }

    private static long RunInheriting(
        RuntimeContext context,
        string program,
        string standardInput,
        string standardInputFile,
        TimeSpan? timeout,
        long timeoutMilliseconds,
        Func<StandardInputFile?, ChildProcess> launch)
    {
        var inputFile = StandardInputFile.Prepare(program, standardInput, standardInputFile, context.ThrowIfInterrupted);
        using var child = launch(inputFile);
        if (context.CapturesChildStreams)
        {
            child.StartPumps(new ChannelForwardingSink(context.StandardOutput), new ChannelForwardingSink(context.StandardError));
        }

        // run_inherit reports the exit code only: it waits for the direct child, never for the end of its pipes
        // (DESIGN §6). Under capture a descendant that kept them open would otherwise block the call until its own
        // end, whatever the child did.
        if (!child.WaitForExitOnly(context.Interruption, timeout))
        {
            child.Terminate();
            throw ProcessFailureException.TimedOut(program, timeoutMilliseconds);
        }

        // The child is gone: give its pipes a short, bounded drain so the bytes it wrote reach the document, then
        // return (a descendant that keeps them open is not waited for, DESIGN §6).
        child.DrainPumpsWithin(ProcessTimings.InheritDrainBudget);
        child.ThrowIfPumpFailed();
        return child.ExitCode;
    }

    private static string ResolveChildScript(RuntimeContext context, RunRequestData request)
    {
        try
        {
            var program = request.Program;
            if (context.Policy is null)
            {
                throw ProcessFailureException.InvalidArgument(program, "process.run_script requires a capability policy");
            }

            if (program.Length == 0 || PathText.ContainsNul(program))
            {
                throw ProcessFailureException.InvalidArgument(program, "the child path is empty or contains NUL");
            }

            if (context.ScriptPath.Length == 0)
            {
                throw ProcessFailureException.InvalidArgument(program, "process.run_script requires the parent script to have a path");
            }

            string fullPath;
            try
            {
                var parentDirectory = Path.GetDirectoryName(context.ScriptPath) ?? "/";
                fullPath = Path.GetFullPath(Path.IsPathRooted(program) ? program : Path.Combine(parentDirectory, program));
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                throw ProcessFailureException.InvalidArgument(program, "the child path is invalid");
            }

            if (!fullPath.EndsWith(".scs", StringComparison.Ordinal))
            {
                throw ProcessFailureException.InvalidArgument(program, "the child script must end in .scs");
            }

            if (Directory.Exists(fullPath))
            {
                throw new ProcessFailureException(ProcessErrorKinds.IsADirectory, program, "the child script is a directory");
            }

            if (!File.Exists(fullPath))
            {
                throw ProcessFailureException.NotFound(program, "the child script was not found");
            }

            if (!context.Policy.AllowsReadPath(fullPath, followLinks: true))
            {
                throw ProcessFailureException.PermissionDenied(program, "the policy does not allow reading the child script");
            }

            return fullPath;
        }
        catch (ProcessFailureException failure)
        {
            context.PolicyAudit?.Record("process", "deny", $"{request.Program} (run_script: {failure.Kind})");
            throw;
        }
    }

    private static ChildProcess LaunchInterpreterWithInput(
        RuntimeContext context,
        string childScript,
        RunRequestData request,
        bool redirectInput,
        bool redirectOutputs,
        StandardInputFile? inputFile,
        int policyFileDescriptor,
        int auditFileDescriptor)
    {
        try
        {
            return LaunchInterpreter(
                context,
                childScript,
                request,
                redirectInput,
                redirectOutputs,
                inputFile?.Descriptor ?? -1,
                policyFileDescriptor,
                auditFileDescriptor);
        }
        finally
        {
            inputFile?.Dispose();
        }
    }

    private static ChildProcess LaunchInterpreter(
        RuntimeContext context,
        string childScript,
        RunRequestData request,
        bool redirectInput,
        bool redirectOutputs,
        int inputFileDescriptor,
        int policyFileDescriptor,
        int auditFileDescriptor)
    {
        var interpreter = Environment.ProcessPath;
        if (string.IsNullOrEmpty(interpreter))
        {
            throw ProcessFailureException.Other(childScript, "cannot locate the running scripts binary");
        }

        ProgramResolver.ValidateArguments(childScript, request.Arguments);
        ValidateEnvironment(childScript, request.LaunchContext.EnvironmentOverlay);
        var workingDirectory = ResolveWorkingDirectory(childScript, request.LaunchContext.WorkingDirectory);
        var arguments = new List<string>(request.Arguments.Count + 6)
        {
            "run",
            "--policy-fd",
            PolicyTransport.ChildFileDescriptor.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        if (auditFileDescriptor >= 0)
        {
            arguments.Add("--audit-fd");
            arguments.Add(PolicyTransport.ChildAuditFileDescriptor.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        arguments.Add(childScript);
        arguments.AddRange(request.Arguments);
        var spec = new SpawnSpec(
            childScript,
            interpreter,
            arguments,
            ChildEnvironment.BuildEnviron(request.LaunchContext.EnvironmentOverlay, context.Policy?.AllowedEnvironment),
            workingDirectory,
            redirectInput,
            redirectOutputs,
            OwnProcessGroup: redirectInput,
            InputFileDescriptor: inputFileDescriptor,
            PolicyFileDescriptor: policyFileDescriptor,
            AuditFileDescriptor: auditFileDescriptor);
        if (context.Broker is { } broker)
        {
            return broker.Launch(
                spec,
                targetPolicyFileDescriptor: policyFileDescriptor,
                targetAuditFileDescriptor: auditFileDescriptor,
                context.ChildProcesses,
                ownProcessGroup: redirectInput);
        }

        return ChildProcess.Start(spec, context.ChildProcesses, ownProcessGroup: redirectInput);
    }

    public static RecordValue Spawn(RuntimeContext context, string program, IReadOnlyList<string> arguments)
    {
        var child = Launch(context, program, arguments, redirectInput: true, redirectOutputs: true);
        var standardOutput = new BufferingSink(CapturedOutputLimit(context), child.Kill);
        var standardError = new BufferingSink(CapturedOutputLimit(context), child.Kill);
        child.StartPumps(standardOutput, standardError);
        child.CloseStandardInput();
        context.SpawnedProcesses.Add(new SpawnedProcess(child, standardOutput, standardError, program));
        return new RecordValue("process_handle", IntegerValue.From(child.ProcessIdentifier));
    }

    /// <summary>
    /// process.wait_for_process: waits for the child and for EOF on its streams, then returns its buffered outputs. The
    /// handle is consumed in every outcome (SPEC-STDLIB §7.3). A deadline of 0 waits without bound; a positive deadline
    /// counts from the call and expiry terminates the child tree and returns timed_out with the spawned program as
    /// subject; a negative deadline is invalid_argument before waiting.
    /// </summary>
    public static RecordValue WaitForSpawned(RuntimeContext context, long processIdentifier, long timeoutMilliseconds)
    {
        // Consume the handle first: a later wait/kill must be invalid_argument whatever this call returns.
        var spawned = context.SpawnedProcesses.TakeForWait(processIdentifier)
            ?? throw ProcessFailureException.InvalidArgument(string.Empty, "invalid handle, already waited on or killed");
        try
        {
            if (timeoutMilliseconds < 0)
            {
                // The handle is valid, so the spawned program is known: use it as subject (invalid handle keeps "").
                throw ProcessFailureException.InvalidArgument(spawned.Program, "the timeout must not be negative");
            }

            // 0 means no deadline; a positive value counts from the call, with no upper bound (ProcessTimings).
            var timeout = timeoutMilliseconds == 0 ? null : ProcessTimings.ToTimeout(timeoutMilliseconds);
            if (!spawned.Child.WaitForCompletion(context.Interruption, timeout))
            {
                spawned.Child.Terminate();
                throw ProcessFailureException.TimedOut(spawned.Program, timeoutMilliseconds);
            }

            spawned.Child.ThrowIfPumpFailed();
            return CreateProcessResult(spawned.Child.ExitCode, spawned.StandardOutput, spawned.StandardError, spawned.Program);
        }
        finally
        {
            spawned.Child.Dispose();
        }
    }

    public static void KillSpawned(RuntimeContext context, long processIdentifier)
    {
        var spawned = context.SpawnedProcesses.ReserveForKill(processIdentifier)
            ?? throw ProcessFailureException.InvalidArgument(string.Empty, "invalid handle, already waited on or killed");
        try
        {
            // The handle is already reserved (Killed = true under the table gate). If the child exits between the
            // reservation and the signal, kill(2) reports ESRCH, which is the normal no-op outcome.
            var errno = spawned.Child.RequestTermination();
            if (errno is not 0 and not Errno.NoSuchProcess)
            {
                throw new ProcessFailureException(ProcessErrorKinds.Other, string.Empty, "cannot send SIGTERM (errno " + errno + ")");
            }
        }
        finally
        {
            // Release the process object and the pipes once the child has exited and the pumps reached EOF.
            spawned.Child.Dispose();
        }
    }

    /// <summary>
    /// Launches a child and closes the prepared input file's parent descriptor as soon as the child owns its fd 0.
    /// The file is closed on a launch failure too, so no path leaks it.
    /// </summary>
    private static ChildProcess LaunchWithInput(
        RuntimeContext context,
        string program,
        IReadOnlyList<string> arguments,
        bool redirectInput,
        bool redirectOutputs,
        ProcessLaunchContext? launchContext,
        StandardInputFile? inputFile)
    {
        try
        {
            return Launch(context, program, arguments, redirectInput, redirectOutputs, launchContext, inputFile?.Descriptor ?? -1);
        }
        finally
        {
            inputFile?.Dispose();
        }
    }

    internal static ChildProcess Launch(
        RuntimeContext context,
        string program,
        IReadOnlyList<string> arguments,
        bool redirectInput,
        bool redirectOutputs,
        ProcessLaunchContext? launchContext = null,
        int inputFileDescriptor = -1)
    {
        var requestedContext = launchContext ?? ProcessLaunchContext.Inherit;
        ProgramResolver.ValidateProgram(program);
        ProgramResolver.ValidateArguments(program, arguments);
        ValidateEnvironment(program, requestedContext.EnvironmentOverlay);
        var workingDirectory = ResolveWorkingDirectory(program, requestedContext.WorkingDirectory);
        context.ThrowIfInterrupted();
        var resolvedPath = ProgramResolver.ResolveForLaunch(program, workingDirectory, requestedContext.EffectivePathVariable);
        if (context.Policy is { } policy)
        {
            try
            {
                ProcessLaunchGuard.Validate(program, resolvedPath, policy.WritePaths.Count > 0);
            }
            catch (ProcessFailureException failure)
            {
                context.PolicyAudit?.Record("process", "deny", $"{resolvedPath} ({failure.Kind})");
                throw;
            }

            if (!policy.AllowsProgram(resolvedPath))
            {
                context.PolicyAudit?.Record("process", "deny", resolvedPath);
                throw ProcessFailureException.PermissionDenied(program, "the capability policy does not allow this program");
            }

            context.PolicyAudit?.Record("process", "allow", resolvedPath);
        }
        if (program.Contains('/', StringComparison.Ordinal))
        {
            RefuseUnreachableOrDirectory(resolvedPath, program);
        }

        // P8d: posix_spawn with an explicit envp and (for every captured child) its own process group created
        // before exec. process.run_inherit inherits stdin in both modes, so it must keep scripts's foreground group:
        // a background group reading the terminal would stop with SIGTTIN. `redirectInput` is the discriminant:
        // it is true for run/spawn/pipeline stages, false for run_inherit.
        var ownProcessGroup = redirectInput;
        var spec = new SpawnSpec(
            program,
            resolvedPath,
            arguments,
            ChildEnvironment.BuildEnviron(requestedContext.EnvironmentOverlay, context.Policy?.AllowedEnvironment),
            workingDirectory,
            redirectInput,
            redirectOutputs,
            OwnProcessGroup: ownProcessGroup,
            InputFileDescriptor: inputFileDescriptor);
        if (context.Broker is { } broker)
        {
            return broker.Launch(
                spec,
                targetPolicyFileDescriptor: -1,
                targetAuditFileDescriptor: -1,
                context.ChildProcesses,
                ownProcessGroup);
        }

        return ChildProcess.Start(spec, context.ChildProcesses, ownProcessGroup: ownProcessGroup);
    }

    /// <summary>
    /// Returns the absolute effective working directory, or null to inherit the process directory (DESIGN §7.3).
    /// A relative directory is resolved against the process directory at launch; an absent or non-directory path
    /// is <c>not_found</c> / <c>not_a_directory</c>. The validation happens before the program is resolved.
    /// </summary>
    private static string? ResolveWorkingDirectory(string program, string workingDirectory)
    {
        if (workingDirectory.Length == 0)
        {
            return null;
        }

        if (PathText.ContainsNul(workingDirectory))
        {
            throw ProcessFailureException.InvalidArgument(program, "the working directory contains a NUL character");
        }

        string effective;
        if (workingDirectory[0] == '/')
        {
            effective = workingDirectory;
        }
        else
        {
            if (NativeFileSystem.TryGetCurrentDirectory(out var currentDirectory) != 0)
            {
                throw ProcessFailureException.NotFound(program, "current directory inaccessible");
            }

            effective = PathText.Join(NativeText.DecodeLenient(currentDirectory), workingDirectory);
        }

        var errno = NativeFileSystem.TryGetStatus(NativeText.ToNullTerminated(effective), true, out var status);
        if (errno != 0)
        {
            // A cwd failure names the working directory, never the program: the subject stays the program.
            throw errno switch
            {
                Errno.NoSuchEntry => ProcessFailureException.NotFound(program, "working directory not found"),
                Errno.NotADirectory => ProcessFailureException.NotADirectory(program, "working directory is not a directory"),
                Errno.AccessDenied or Errno.NotPermitted =>
                    ProcessFailureException.PermissionDenied(program, "working directory not accessible"),
                _ => ProcessFailureException.FromErrno(errno, program),
            };
        }

        if (!status.IsDirectory)
        {
            throw ProcessFailureException.NotADirectory(program, "working directory is not a directory");
        }

        // `statx` succeeds on a directory even when it lacks every search bit, but `chdir` then fails with EACCES.
        // Detect that here so the diagnostic names the working directory, not the program.
        if ((status.Mode & DirectorySearchBits) == 0)
        {
            throw ProcessFailureException.PermissionDenied(program, "working directory not accessible");
        }

        return effective;
    }

    /// <summary>The three execute/search permission bits of a directory (0o111).</summary>
    private const uint DirectorySearchBits = 0x49;

    /// <summary>
    /// A malformed overlay entry is invalid_argument before launch (DESIGN §7.3): an empty key, '=' or NUL in a
    /// key, or NUL in a value.
    /// </summary>
    private static void ValidateEnvironment(string program, IReadOnlyDictionary<string, string>? overlay)
    {
        if (overlay is null)
        {
            return;
        }

        foreach (var (name, value) in overlay)
        {
            if (name.Length == 0)
            {
                throw ProcessFailureException.InvalidArgument(program, "an environment variable name is empty");
            }

            if (name.Contains('=', StringComparison.Ordinal) || PathText.ContainsNul(name))
            {
                throw ProcessFailureException.InvalidArgument(program, "an environment variable name contains '=' or NUL");
            }

            if (PathText.ContainsNul(value))
            {
                throw ProcessFailureException.InvalidArgument(program, "an environment variable value contains NUL");
            }
        }
    }

    // execve fails with the errno of the path walk (and EACCES for a directory); report it exactly as the kernel would.
    private static void RefuseUnreachableOrDirectory(string resolvedPath, string program)
    {
        var errno = NativeFileSystem.TryGetStatus(NativeText.ToNullTerminated(resolvedPath), true, out var status);
        if (errno != 0)
        {
            throw ProcessFailureException.FromErrno(errno, program);
        }

        if (status.IsDirectory)
        {
            throw ProcessFailureException.FromErrno(Errno.AccessDenied, program);
        }
    }

    // The `program` field is the program string as passed to the call, appended last (DESIGN §3.4).
    private static RecordValue CreateProcessResult(int exitCode, BufferingSink standardOutput, BufferingSink standardError, string program) =>
        new(
            "process_result",
            IntegerValue.From(exitCode),
            new StringValue(standardOutput.ReadText(program)),
            new StringValue(standardError.ReadText(program)),
            new StringValue(program));
}
