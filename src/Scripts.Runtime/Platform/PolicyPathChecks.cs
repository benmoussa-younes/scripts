// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Core;

namespace Scripts.Runtime.Platform;

internal static class PolicyPathChecks
{
    public static bool AllowsReadPath(ScriptsPolicy policy, string path, bool followLinks) =>
        Allows(() => policy.AllowsReadPath(path, followLinks));

    public static bool AllowsWritePath(ScriptsPolicy policy, string path, bool followLinks) =>
        Allows(() => policy.AllowsWritePath(path, followLinks));

    private static bool Allows(Func<bool> check)
    {
        try
        {
            return check();
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return true;
        }
    }
}
