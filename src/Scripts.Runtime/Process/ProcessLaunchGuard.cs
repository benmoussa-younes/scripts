using Scripts.Core;
using Scripts.Runtime.Platform;

namespace Scripts.Runtime.Processes;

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
        var canonicalPath = ResolveFinalPath(resolvedPath) ?? resolvedPath;
        ValidateTarget(program, resolvedPath, canonicalPath);
        ValidateMultiLink(program, canonicalPath, refuseMultiLink);
    }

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
            && IsHardLinkToRefusedProgram(status, out var matchedLauncher))
        {
            var matchedName = matchedLauncher is null ? string.Empty : Path.GetFileName(matchedLauncher);
            if (!IsMulticallApplet(matchedName, baseName, canonicalBaseName))
            {
                throw ProcessFailureException.LauncherRefused(
                    program, "the program is a hard link to a launcher or the running scripts binary");
            }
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

    internal static bool IsScriptsShebang(string line) => TryParseScriptsShebang(line, out _);

    internal static bool IsMulticallApplet(string matchedLauncherName, string baseName, string canonicalBaseName) =>
        (string.Equals(matchedLauncherName, "busybox", StringComparison.Ordinal)
            || string.Equals(matchedLauncherName, "toybox", StringComparison.Ordinal))
        && !ProcessProgramRules.IsRefusedProgramBaseName(baseName)
        && !ProcessProgramRules.IsRefusedProgramBaseName(canonicalBaseName)
        && !baseName.StartsWith(matchedLauncherName, StringComparison.Ordinal)
        && !canonicalBaseName.StartsWith(matchedLauncherName, StringComparison.Ordinal);

    internal static bool IsHardLinkToRefusedProgram(NativeFileStatus status) =>
        IsHardLinkToRefusedProgram(status, out _);

    internal static bool IsHardLinkToRefusedProgram(NativeFileStatus status, out string? matchedLauncher)
    {
        matchedLauncher = null;
        if (TryGetStatus(ProcessFileProbe.RunningImagePath, out var self) && status.IsSameFileAs(self))
        {
            matchedLauncher = ProcessFileProbe.RunningImagePath;
            return true;
        }

        foreach (var directory in LauncherDirectories)
        {
            foreach (var name in ProcessProgramRules.LauncherBaseNames)
            {
                var path = Path.Combine(directory, name);
                if (!TryGetStatus(path, out var launcher) || !status.IsSameFileAs(launcher))
                {
                    continue;
                }

                if (string.Equals(name, "busybox", StringComparison.Ordinal)
                    || string.Equals(name, "toybox", StringComparison.Ordinal))
                {
                    matchedLauncher = path;
                    return true;
                }

                matchedLauncher ??= path;
            }
        }

        foreach (var library in LauncherLibraries)
        {
            if (TryGetStatus(library, out var launcher) && status.IsSameFileAs(launcher))
            {
                matchedLauncher ??= library;
                return true;
            }
        }

        return matchedLauncher is not null;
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
