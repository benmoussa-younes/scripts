using System.Globalization;
using System.Linq;
using Scripts.Core;
using Scripts.Runtime.Platform;

namespace Scripts.Runtime.Processes;

/// <summary>
/// The launch plan of one process target. A target is classified once, at launch, from its resolved file: an ELF
/// binary is a program, a `.scs` file (or a scripts shebang) is a script child of the running interpreter, and an
/// interpreter target is refused. The plan owns the policy until the child is started.
/// </summary>
internal static partial class ProcessOperations
{
    private enum ProcessTargetKind
    {
        Binary,
        Script,
        Self,
    }

    private sealed class ProcessLaunchPlan : IDisposable
    {
        public required string Program { get; init; }

        public required ProcessTargetKind Kind { get; init; }

        public required string ExecPath { get; init; }

        public required string ResolvedPath { get; init; }

        public required IReadOnlyList<string> Arguments { get; init; }

        public required byte[] EnvironmentBlock { get; init; }

        public required string? WorkingDirectory { get; init; }

        public required bool RedirectInput { get; init; }

        public required bool RedirectOutputs { get; init; }

        public required bool OwnProcessGroup { get; init; }

        public int InputFileDescriptor { get; init; } = -1;

        public int PolicyFileDescriptor { get; set; } = -1;

        public int AuditFileDescriptor { get; set; } = -1;

        /// <summary>True for a script child: the broker passes the policy descriptor to the target.</summary>
        public bool TargetPolicy { get; init; }

        public bool UseBroker { get; init; }

        public void Dispose()
        {
            if (PolicyFileDescriptor >= 0)
            {
                Libc.Close(PolicyFileDescriptor);
                PolicyFileDescriptor = -1;
            }

            if (AuditFileDescriptor >= 0)
            {
                Libc.Close(AuditFileDescriptor);
                AuditFileDescriptor = -1;
            }
        }
    }

    private static ProcessLaunchPlan PlanLaunch(
        RuntimeContext context,
        string program,
        IReadOnlyList<string> arguments,
        bool redirectInput,
        bool redirectOutputs,
        ProcessLaunchContext launchContext,
        int inputFileDescriptor)
    {
        ProgramResolver.ValidateProgram(program);
        ProgramResolver.ValidateArguments(program, arguments);
        ValidateEnvironment(program, launchContext.EnvironmentOverlay);
        var workingDirectory = ResolveWorkingDirectory(program, launchContext.WorkingDirectory);
        context.ThrowIfInterrupted();
        var environment = ChildEnvironment.BuildEnviron(launchContext.EnvironmentOverlay, context.Policy?.AllowedEnvironment);
        var ownProcessGroup = redirectInput;

        if (context.AllowInterpretersForTests)
        {
            // The runtime unit tests exercise the launch plumbing with `/bin/sh` and shebang fixtures; the
            // language target rule is covered end to end by the App. The policy checks still run.
            var testResolved = ProgramResolver.ResolveForLaunch(program, workingDirectory, launchContext.EffectivePathVariable);
            if (context.Policy is { } testPolicy)
            {
                ProcessLaunchGuard.Validate(program, testResolved, testPolicy.WritePaths.Count > 0);
            }

            return PlanBinary(
                context, program, arguments, testResolved, testResolved, workingDirectory, environment,
                redirectInput, redirectOutputs, ownProcessGroup, inputFileDescriptor, validateTarget: false);
        }

        // A `.scs` target is a file path, never a PATH name: it is resolved against the effective working
        // directory, exactly like the CLI's `run`. A non-.scs target is a program (PATH resolution).
        if (program.EndsWith(".scs", StringComparison.Ordinal))
        {
            var scriptPath = ResolveScriptPath(program, workingDirectory);
            return PlanScript(context, program, scriptPath, [], arguments, workingDirectory, environment, redirectInput, redirectOutputs, ownProcessGroup, inputFileDescriptor);
        }

        var resolvedPath = ProgramResolver.ResolveForLaunch(program, workingDirectory, launchContext.EffectivePathVariable);
        if (IsProcPath(resolvedPath))
        {
            context.PolicyAudit?.Record("process", "deny", $"{resolvedPath} (launcher_refused)");
            throw ProcessFailureException.LauncherRefused(program, "a program under `/proc` is refused");
        }

        var canonicalPath = ResolveFinalPath(resolvedPath) ?? resolvedPath;
        if (IsRunningBinary(resolvedPath))
        {
            return PlanSelf(context, program, arguments, workingDirectory, environment, redirectInput, redirectOutputs, ownProcessGroup, inputFileDescriptor);
        }

        return IsScriptTarget(canonicalPath)
            ? PlanScript(context, program, resolvedPath, ShebangRunOptions(canonicalPath), arguments, workingDirectory, environment, redirectInput, redirectOutputs, ownProcessGroup, inputFileDescriptor)
            : PlanBinary(context, program, arguments, resolvedPath, canonicalPath, workingDirectory, environment, redirectInput, redirectOutputs, ownProcessGroup, inputFileDescriptor);
    }

    /// <summary>
    /// The running `scripts` binary is the house interpreter, not a launcher. Its `run` mode is the script child;
    /// its compiler and documentation modes run under the launcher-applied policy; every other mode is refused.
    /// </summary>
    private static ProcessLaunchPlan PlanSelf(
        RuntimeContext context,
        string program,
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        byte[] environment,
        bool redirectInput,
        bool redirectOutputs,
        bool ownProcessGroup,
        int inputFileDescriptor)
    {
        var subcommand = arguments.Count == 0 ? string.Empty : arguments[0];
        if (subcommand == "run")
        {
            return PlanRunScript(
                context,
                program,
                arguments.Skip(1).ToList(),
                workingDirectory,
                environment,
                redirectInput,
                redirectOutputs,
                ownProcessGroup,
                inputFileDescriptor);
        }

        if (subcommand is "check" or "format" or "explain" or "describe" or "version" or "help" or "--version" or "--help" || subcommand.Length == 0)
        {
            context.PolicyAudit?.Record("process", "allow", subcommand.Length == 0 ? "self help" : $"self {subcommand}");
            return new ProcessLaunchPlan
            {
                Program = program,
                Kind = ProcessTargetKind.Self,
                ExecPath = ProcessFileProbe.RunningImagePath,
                ResolvedPath = ProcessFileProbe.RunningImagePath,
                Arguments = arguments,
                EnvironmentBlock = environment,
                WorkingDirectory = workingDirectory,
                RedirectInput = redirectInput,
                RedirectOutputs = redirectOutputs,
                OwnProcessGroup = ownProcessGroup,
                InputFileDescriptor = inputFileDescriptor,
                UseBroker = context.Policy is not null,
            };
        }

        throw ProcessFailureException.InvalidArgument(
            program,
            "the running scripts binary is a process target only through `run <script>`, `check`, `format`, `explain`, `describe`, `version` or `help`");
    }

    /// <summary>
    /// The running binary's `run` mode: parse the user's run options and the script path in the parent, so the
    /// script is read under the policy and `run -` / `run -- -` cannot smuggle standard input as a child script.
    /// </summary>
    private static ProcessLaunchPlan PlanRunScript(
        RuntimeContext context,
        string program,
        IReadOnlyList<string> runArguments,
        string? workingDirectory,
        byte[] environment,
        bool redirectInput,
        bool redirectOutputs,
        bool ownProcessGroup,
        int inputFileDescriptor)
    {
        var runOptions = new List<string>();
        var scriptArguments = new List<string>();
        string? scriptPath = null;
        var position = 0;
        var endOfOptions = false;
        while (position < runArguments.Count)
        {
            var token = runArguments[position];
            if (scriptPath is not null)
            {
                scriptArguments.Add(token);
                position++;
                continue;
            }

            if (!endOfOptions && token == "--")
            {
                endOfOptions = true;
                position++;
                continue;
            }

            if (!endOfOptions && token is "--errors-json" or "--json-out" or "--no-warnings" or "--brief" or "--compact")
            {
                runOptions.Add(token);
                position++;
                continue;
            }

            if (!endOfOptions && token == "--profile")
            {
                if (position + 1 >= runArguments.Count)
                {
                    throw ProcessFailureException.InvalidArgument(program, "`--profile` needs a value");
                }

                runOptions.Add(token);
                runOptions.Add(runArguments[position + 1]);
                position += 2;
                continue;
            }

            if (!endOfOptions && token is "--policy-fd" or "--audit-fd" or "--script-child" or "--run-script-depth")
            {
                throw ProcessFailureException.InvalidArgument(program, "the runtime owns the hidden run options");
            }

            if (!endOfOptions && token.StartsWith('-'))
            {
                throw ProcessFailureException.InvalidArgument(program, "unknown run option before the script path");
            }

            scriptPath = token;
            position++;
        }

        if (scriptPath is null or "-")
        {
            throw ProcessFailureException.InvalidArgument(
                program, "the `run` mode needs a `.scs` path; standard input is not a process target");
        }

        return PlanScript(
            context,
            program,
            scriptPath,
            runOptions,
            scriptArguments,
            workingDirectory,
            environment,
            redirectInput,
            redirectOutputs,
            ownProcessGroup,
            inputFileDescriptor);
    }

    /// <summary>
    /// A script child: the running interpreter receives `run` and a `.scs` path. Under a policy the parent
    /// policy travels in the descriptor and the child applies it; without one the child has ambient authority.
    /// </summary>
    private static ProcessLaunchPlan PlanScript(
        RuntimeContext context,
        string program,
        string? scriptPath,
        IReadOnlyList<string> runOptions,
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        byte[] environment,
        bool redirectInput,
        bool redirectOutputs,
        bool ownProcessGroup,
        int inputFileDescriptor)
    {
        var effectiveScript = scriptPath;
        if (effectiveScript is not null)
        {
            effectiveScript = ResolveScriptPath(effectiveScript, workingDirectory);
            var canonicalPath = ResolveFinalPath(effectiveScript) ?? effectiveScript;
            if (Directory.Exists(effectiveScript))
            {
                throw new ProcessFailureException(ProcessErrorKinds.IsADirectory, program, "the script is a directory");
            }

            if (!File.Exists(effectiveScript))
            {
                throw ProcessFailureException.NotFound(program, "the script was not found");
            }

            if (!IsScriptTarget(canonicalPath))
            {
                throw ProcessFailureException.InvalidArgument(program, "the target is not a `.scs` script");
            }

            if (context.Policy is { } policy && !policy.AllowsReadPath(effectiveScript, followLinks: true))
            {
                context.PolicyAudit?.Record("process", "deny", $"{effectiveScript} (script)");
                throw ProcessFailureException.PermissionDenied(program, "the policy does not allow reading the script");
            }
        }

        var depth = context.Policy?.RunScriptDepth ?? context.ScriptDepth;
        if (depth >= ScriptsPolicy.MaximumRunScriptDepth)
        {
            throw ProcessFailureException.InvalidArgument(
                program, $"the script depth limit ({ScriptsPolicy.MaximumRunScriptDepth}) is reached");
        }

        var childDepth = depth + 1;
        var childArguments = new List<string> { "run" };
        var policyFileDescriptor = -1;
        var auditFileDescriptor = -1;
        if (context.Policy is { } activePolicy)
        {
            if (!PolicyTransport.TryCreate(activePolicy, childDepth, out policyFileDescriptor, out var reason))
            {
                throw ProcessFailureException.Other(program, reason);
            }

            auditFileDescriptor = OpenAuditDescriptor(context, effectiveScript ?? program);
            childArguments.Add("--policy-fd");
            childArguments.Add(PolicyTransport.ChildFileDescriptor.ToString(CultureInfo.InvariantCulture));
            if (auditFileDescriptor >= 0)
            {
                childArguments.Add("--audit-fd");
                childArguments.Add(PolicyTransport.ChildAuditFileDescriptor.ToString(CultureInfo.InvariantCulture));
            }
        }
        else
        {
            childArguments.Add("--script-child");
            childArguments.Add("--run-script-depth");
            childArguments.Add(childDepth.ToString(CultureInfo.InvariantCulture));
        }

        foreach (var option in runOptions)
        {
            childArguments.Add(option);
        }

        if (effectiveScript is not null)
        {
            childArguments.Add(effectiveScript);
        }

        childArguments.AddRange(arguments);
        context.PolicyAudit?.Record("process", "allow", effectiveScript is null ? "script run" : $"script {effectiveScript}");
        return new ProcessLaunchPlan
        {
            Program = program,
            Kind = ProcessTargetKind.Script,
            ExecPath = ProcessFileProbe.RunningImagePath,
            ResolvedPath = ProcessFileProbe.RunningImagePath,
            Arguments = childArguments,
            EnvironmentBlock = environment,
            WorkingDirectory = workingDirectory,
            RedirectInput = redirectInput,
            RedirectOutputs = redirectOutputs,
            OwnProcessGroup = ownProcessGroup,
            InputFileDescriptor = inputFileDescriptor,
            PolicyFileDescriptor = policyFileDescriptor,
            AuditFileDescriptor = auditFileDescriptor,
            TargetPolicy = context.Policy is not null,
            UseBroker = context.Policy is not null,
        };
    }

    /// <summary>A binary target: a pinned program under a policy, an ordinary exec without one.</summary>
    private static ProcessLaunchPlan PlanBinary(
        RuntimeContext context,
        string program,
        IReadOnlyList<string> arguments,
        string resolvedPath,
        string canonicalPath,
        string? workingDirectory,
        byte[] environment,
        bool redirectInput,
        bool redirectOutputs,
        bool ownProcessGroup,
        int inputFileDescriptor,
        bool validateTarget = true)
    {
        try
        {
            if (validateTarget)
            {
                ProcessLaunchGuard.ValidateTarget(program, resolvedPath, canonicalPath);
            }
            if (context.Policy is { } policy)
            {
                ProcessLaunchGuard.ValidatePolicy(resolvedPath, policy);
                if (!policy.AllowsProgram(resolvedPath))
                {
                    throw ProcessFailureException.PermissionDenied(program, "the capability policy does not allow this program");
                }
            }
        }
        catch (ProcessFailureException failure)
        {
            context.PolicyAudit?.Record("process", "deny", $"{resolvedPath} ({failure.Kind})");
            throw;
        }

        if (program.Contains('/', StringComparison.Ordinal))
        {
            RefuseUnreachableOrDirectory(resolvedPath, program);
        }

        context.PolicyAudit?.Record("process", "allow", resolvedPath);
        return new ProcessLaunchPlan
        {
            Program = program,
            Kind = ProcessTargetKind.Binary,
            ExecPath = resolvedPath,
            ResolvedPath = resolvedPath,
            Arguments = arguments,
            EnvironmentBlock = environment,
            WorkingDirectory = workingDirectory,
            RedirectInput = redirectInput,
            RedirectOutputs = redirectOutputs,
            OwnProcessGroup = ownProcessGroup,
            InputFileDescriptor = inputFileDescriptor,
            UseBroker = context.Policy is not null,
        };
    }

    private static bool IsScriptTarget(string canonicalPath) =>
        canonicalPath.EndsWith(".scs", StringComparison.Ordinal)
        || (ProcessFileProbe.TryReadShebang(canonicalPath, out var shebang) && ProcessLaunchGuard.IsScriptsShebang(shebang));

    /// <summary>The `run` options written on a `.scs` shebang line; the policy options are never accepted there.</summary>
    private static IReadOnlyList<string> ShebangRunOptions(string canonicalPath)
    {
        if (!ProcessFileProbe.TryReadShebang(canonicalPath, out var shebang))
        {
            return [];
        }

        if (!ProcessLaunchGuard.TryParseScriptsShebang(shebang, out var options))
        {
            return [];
        }

        foreach (var option in options)
        {
            if (option is "--profile" or "--policy-fd" or "--audit-fd")
            {
                throw ProcessFailureException.InvalidArgument(
                    canonicalPath, "the shebang cannot select a capability policy");
            }
        }

        return options;
    }

    private static string ResolveScriptPath(string program, string? workingDirectory)
    {
        try
        {
            if (Path.IsPathRooted(program))
            {
                return Path.GetFullPath(program);
            }

            var baseDirectory = workingDirectory;
            if (baseDirectory is null)
            {
                if (NativeFileSystem.TryGetCurrentDirectory(out var currentDirectory) != 0)
                {
                    throw ProcessFailureException.NotFound(program, "current directory inaccessible");
                }

                baseDirectory = NativeText.DecodeLenient(currentDirectory);
            }

            return Path.GetFullPath(Path.Combine(baseDirectory, program));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw ProcessFailureException.InvalidArgument(program, "the script path is invalid");
        }
    }

    private static bool IsRunningBinary(string resolvedPath) =>
        NativeFileSystem.TryGetStatus(NativeFileSystem.ToNativePath(ProcessFileProbe.RunningImagePath), followLinks: true, out var runningStatus) == 0
        && NativeFileSystem.TryGetStatus(NativeFileSystem.ToNativePath(resolvedPath), followLinks: true, out var targetStatus) == 0
        && targetStatus.IsSameFileAs(runningStatus);

    private static bool IsProcPath(string path) =>
        string.Equals(path, "/proc", StringComparison.Ordinal)
        || path.StartsWith("/proc/", StringComparison.Ordinal);

    private static string? ResolveFinalPath(string path)
    {
        try
        {
            var target = File.ResolveLinkTarget(path, returnFinalTarget: true);
            return Path.GetFullPath(target is null ? path : target.FullName);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

}
