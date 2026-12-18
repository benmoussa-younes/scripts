// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace Scripts.Core;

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
        || name.StartsWith("ld-linux", StringComparison.Ordinal)
        || name.StartsWith("busybox", StringComparison.Ordinal)
        || name.StartsWith("toybox", StringComparison.Ordinal);
}
