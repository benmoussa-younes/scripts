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
    public static void Validate(string program, string resolvedPath)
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
            throw ProcessFailureException.LauncherRefused(
                program,
                "the program has more than one hard link, so its name does not identify its content");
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
