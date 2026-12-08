using Scripts.Core;
using Scripts.Runtime.Platform;

namespace Scripts.Runtime.Processes;

/// <summary>
/// The runtime half of the process restriction, applied when a policy is active: a program under
/// /proc, a launcher/loader/libc basename (also through a symbolic link) and a shebang or a
/// launcher ELF interpreter are refused before the sandbox grants or the kernel executes anything.
/// Without a policy the script has ambient authority; the checker still refuses a literal launcher.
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

    public static void Validate(string program, string resolvedPath, bool refuseMultiLink = false)
    {
        var canonicalPath = ResolveFinalPath(resolvedPath);
        if (IsProcPath(resolvedPath) || IsProcPath(canonicalPath))
        {
            throw ProcessFailureException.LauncherRefused(program, "a program under `/proc` is refused");
        }

        var baseName = Path.GetFileName(resolvedPath);
        var canonicalBaseName = canonicalPath is null ? baseName : Path.GetFileName(canonicalPath);
        if (ProcessProgramRules.IsRefusedProgramBaseName(baseName) || ProcessProgramRules.IsRefusedProgramBaseName(canonicalBaseName))
        {
            throw ProcessFailureException.LauncherRefused(
                program,
                "the program is an interpreter, a launcher, the dynamic loader or libc");
        }

        var probePath = canonicalPath ?? resolvedPath;
        if (NativeFileSystem.TryGetStatus(NativeFileSystem.ToNativePath(probePath), followLinks: true, out var status) == 0
            && status.IsRegularFile
            && status.LinkCount > 1)
        {
            if (IsHardLinkToRefusedProgram(status))
            {
                throw ProcessFailureException.LauncherRefused(
                    program,
                    "the program is a hard link to a launcher or the running scripts binary");
            }

            if (refuseMultiLink)
            {
                throw ProcessFailureException.LauncherRefused(
                    program,
                    "the program has multiple hard links and the policy has a write root; a writable alias could replace its content");
            }
        }
        if (ProcessFileProbe.TryReadShebang(probePath, out var shebang))
        {
            throw ProcessFailureException.ScriptLauncherRefused(
                program,
                IsScriptsShebang(shebang)
                    ? "a `.scs` program is run with `process.run_script`, not `process.run`"
                    : "the shebang interpreter is not the scripts binary");
        }

        var interpreter = ProcessFileProbe.ReadElfInterpreter(probePath);
        if (interpreter is not null && ProcessProgramRules.IsLauncherBaseName(Path.GetFileName(interpreter)))
        {
            throw ProcessFailureException.LauncherRefused(
                program,
                $"the ELF interpreter `{interpreter}` is a launcher");
        }
    }

    /// <summary>
    /// Recognizes the scripts shebang forms for the refusal message: <c>scripts</c> directly,
    /// <c>env scripts</c> and <c>env -S scripts run</c>. The CLI entry loader runs the <c>-S</c> and
    /// the direct form (ADR 0004 D5); every other interpreter is refused.
    /// </summary>
    internal static bool IsScriptsShebang(string line)
    {
        var text = line.StartsWith("#!", StringComparison.Ordinal) ? line[2..] : line;
        var parts = text.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return false;
        }

        if (string.Equals(Path.GetFileName(parts[0]), "scripts", StringComparison.Ordinal))
        {
            return true;
        }

        if (!string.Equals(Path.GetFileName(parts[0]), "env", StringComparison.Ordinal))
        {
            return false;
        }

        var index = 1;
        if (index < parts.Length && parts[index] == "-S")
        {
            index++;
        }

        return index < parts.Length && string.Equals(Path.GetFileName(parts[index]), "scripts", StringComparison.Ordinal);
    }

    internal static bool IsHardLinkToRefusedProgram(NativeFileStatus status)
    {
        if (Environment.ProcessPath is { Length: > 0 } running
            && TryGetStatus(running, out var self)
            && status.IsSameFileAs(self))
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
