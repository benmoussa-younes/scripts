using Scripts.Core;
using Scripts.Runtime.Platform;

namespace Scripts.Runtime.Processes;

/// <summary>
/// The target-kind rules of a process launch. A target is classified from its resolved file: an interpreter or
/// launcher basename, a <c>/proc</c> target, a hard link to a known launcher and a non-scripts shebang are refused;
/// a binary is a program and a `.scs`/scripts target is routed as a script child before this check. The policy
/// adds the pinned-program allowlist and the multi-hardlink rule. The rules apply with or without a policy.
/// </summary>
internal static class ProcessLaunchGuard
{
    private static readonly string[] LauncherDirectories = ["/bin", "/usr/bin", "/usr/local/bin"];

    private static readonly string[] LauncherLibraries =
    [
        "/lib64/ld-linux-x86-64.so.2",
        "/lib/x86_64-linux-gnu/ld-linux-x86-64.so.2",
        "/lib/x86_64-linux-gnu/libc.so.6",
        "/lib/ld.so",
    ];

    /// <summary>The old entry point kept for the runtime tests: target rules plus the optional multi-hardlink rule.</summary>
    public static void Validate(string program, string resolvedPath, bool refuseMultiLink = false)
    {
        var canonicalPath = ResolveFinalPath(resolvedPath) ?? resolvedPath;
        ValidateTarget(program, resolvedPath, canonicalPath);
        ValidateMultiLink(program, canonicalPath, refuseMultiLink);
    }

    /// <summary>The target-kind rules: interpreter/launcher names, `/proc`, hard links to a launcher, foreign shebangs.</summary>
    public static void ValidateTarget(string program, string resolvedPath, string canonicalPath)
    {
        if (IsProcPath(resolvedPath) || IsProcPath(canonicalPath))
        {
            throw ProcessFailureException.LauncherRefused(program, "a program under `/proc` is refused");
        }

        var requestedBaseName = Path.GetFileName(program);
        var baseName = Path.GetFileName(resolvedPath);
        var canonicalBaseName = Path.GetFileName(canonicalPath);
        if (ProcessProgramRules.IsRefusedProgramBaseName(requestedBaseName)
            || ProcessProgramRules.IsRefusedProgramBaseName(baseName)
            || ProcessProgramRules.IsRefusedProgramBaseName(canonicalBaseName)
            || baseName == "scripts"
            || canonicalBaseName == "scripts")
        {
            throw ProcessFailureException.LauncherRefused(
                program, "the program is an interpreter, a launcher, the dynamic loader or libc");
        }

        if (NativeFileSystem.TryGetStatus(NativeFileSystem.ToNativePath(canonicalPath), followLinks: true, out var status) == 0
            && status.IsRegularFile
            && status.LinkCount > 1
            && IsHardLinkToRefusedProgram(status))
        {
            throw ProcessFailureException.LauncherRefused(
                program, "the program is a hard link to a launcher or the running scripts binary");
        }

        if (ProcessFileProbe.TryReadShebang(canonicalPath, out var shebang))
        {
            throw ProcessFailureException.ScriptLauncherRefused(
                program, "only a `.scs` script or a binary is a process target");
        }

        var interpreter = ProcessFileProbe.ReadElfInterpreter(canonicalPath);
        if (interpreter is not null && ProcessProgramRules.IsLauncherBaseName(Path.GetFileName(interpreter)))
        {
            throw ProcessFailureException.LauncherRefused(
                program, $"the ELF interpreter `{interpreter}` is a launcher");
        }
    }

    /// <summary>The policy-only multi-hardlink rule: a writable alias could replace the pinned content.</summary>
    public static void ValidatePolicy(string resolvedPath, ScriptsPolicy policy)
    {
        var canonicalPath = ResolveFinalPath(resolvedPath) ?? resolvedPath;
        ValidateMultiLink(resolvedPath, canonicalPath, policy.WritePaths.Count > 0);
    }

    private static void ValidateMultiLink(string program, string canonicalPath, bool refuseMultiLink)
    {
        if (!refuseMultiLink)
        {
            return;
        }

        if (NativeFileSystem.TryGetStatus(NativeFileSystem.ToNativePath(canonicalPath), followLinks: true, out var status) == 0
            && status.IsRegularFile
            && status.LinkCount > 1)
        {
            throw ProcessFailureException.LauncherRefused(
                program, "the program has multiple hard links and the policy has a write root; a writable alias could replace its content");
        }
    }

    /// <summary>
    /// Parses a scripts shebang. The direct form <c>#!/path/to/scripts [run [options]]</c> and the
    /// <c>#!/usr/bin/env -S scripts [run [options]]</c> form are accepted; <c>env scripts run</c> is not a working
    /// kernel shebang and is refused. The options after <c>run</c> are the child's `run` options.
    /// </summary>
    internal static bool TryParseScriptsShebang(string line, out IReadOnlyList<string> runOptions)
    {
        runOptions = [];
        var text = line.StartsWith("#!", StringComparison.Ordinal) ? line[2..] : line;
        var parts = text.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return false;
        }

        var index = 0;
        if (string.Equals(Path.GetFileName(parts[0]), "scripts", StringComparison.Ordinal))
        {
            index = 1;
        }
        else if (string.Equals(Path.GetFileName(parts[0]), "env", StringComparison.Ordinal))
        {
            index = 1;
            if (index >= parts.Length || parts[index] != "-S")
            {
                return false;
            }

            index++;
            if (index >= parts.Length || !string.Equals(Path.GetFileName(parts[index]), "scripts", StringComparison.Ordinal))
            {
                return false;
            }

            index++;
        }
        else
        {
            return false;
        }

        if (index < parts.Length && parts[index] == "run")
        {
            index++;
        }

        var options = new List<string>();
        for (; index < parts.Length; index++)
        {
            options.Add(parts[index]);
        }

        runOptions = options;
        return true;
    }

    /// <summary>
    /// Recognizes the scripts shebang forms for the refusal message: <c>scripts</c> directly,
    /// <c>env -S scripts</c>. Every other interpreter is refused.
    /// </summary>
    internal static bool IsScriptsShebang(string line) => TryParseScriptsShebang(line, out _);

    internal static bool IsHardLinkToRefusedProgram(NativeFileStatus status)
    {
        if (TryGetStatus(ProcessFileProbe.RunningImagePath, out var self) && status.IsSameFileAs(self))
        {
            return true;
        }

        foreach (var directory in LauncherDirectories)
        {
            foreach (var name in ProcessProgramRules.LauncherBaseNames)
            {
                if (TryGetStatus(Path.Combine(directory, name), out var launcher)
                    && status.IsSameFileAs(launcher))
                {
                    return true;
                }
            }
        }

        foreach (var library in LauncherLibraries)
        {
            if (TryGetStatus(library, out var launcher) && status.IsSameFileAs(launcher))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryGetStatus(string path, out NativeFileStatus status) =>
        NativeFileSystem.TryGetStatus(NativeFileSystem.ToNativePath(path), followLinks: true, out status) == 0;

    private static bool IsProcPath(string? path) =>
        path is not null
        && (string.Equals(path, "/proc", StringComparison.Ordinal)
            || path.StartsWith("/proc/", StringComparison.Ordinal));

    private static string? ResolveFinalPath(string path)
    {
        try
        {
            var target = File.ResolveLinkTarget(path, returnFinalTarget: true);
            return target is null ? Path.GetFullPath(path) : Path.GetFullPath(target.FullName);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
