// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Core;

namespace Scripts.Runtime.Platform;

public static class Sandbox
{
    internal static bool Apply(
        ScriptsPolicy policy,
        bool createRunCgroup,
        out string reason,
        out IDisposable? runCgroup,
        out SandboxBroker? broker)
    {
        broker = null;
        reason = string.Empty;
        runCgroup = null;
        if (!RunCgroup.TryCreate(policy, createRunCgroup, out var cgroup, out reason))
        {
            return false;
        }

        var hasRunCgroup = !createRunCgroup || cgroup is not null;
        if (!SandboxBroker.TryStart(policy, hasRunCgroup, out broker, out reason))
        {
            cgroup?.Dispose();
            return false;
        }

        if (!NativeSandbox.ApplyKernel(policy, hasRunCgroup, out reason))
        {
            broker?.Dispose();
            broker = null;
            cgroup?.Dispose();
            return false;
        }

        runCgroup = cgroup;
        return true;
    }
}
