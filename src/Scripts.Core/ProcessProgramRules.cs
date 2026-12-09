namespace Scripts.Core;

/// <summary>
/// The program basenames a script may never launch: interpreters and launchers turn their
/// arguments into a program, the dynamic loader runs another program, and libc is not an
/// executable. The check-time refusal and the runtime guard share this one list. The running
/// `scripts` binary is not a launcher: it takes a `.scs` target and passes the remaining
/// arguments as data, so it is recognised by file identity at launch, not by this list.
/// </summary>
public static class ProcessProgramRules
{
    public static readonly IReadOnlySet<string> LauncherBaseNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "sh",
        "bash",
        "dash",
        "ash",
        "zsh",
        "csh",
        "ksh",
        "mksh",
        "tcsh",
        "fish",
        "env",
        "xargs",
        "busybox",
        "toybox",
        "python",
        "python3",
        "perl",
        "ruby",
        "node",
        "php",
        "lua",
    };

    public static bool IsLauncherBaseName(string name) => LauncherBaseNames.Contains(name);

    public static bool IsRefusedProgramBaseName(string name) =>
        IsLauncherBaseName(name)
        || name is "ld.so" or "libc.so.6"
        || name.StartsWith("ld-linux", StringComparison.Ordinal);
}
