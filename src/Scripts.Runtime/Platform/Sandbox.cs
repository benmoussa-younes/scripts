using Scripts.Core;

namespace Scripts.Runtime.Platform;

public static class Sandbox
{
    public static bool Apply(
        ScriptsPolicy policy,
        bool createRunCgroup,
        out string reason,
        out IDisposable? runCgroup)
    {
        var applied = NativeSandbox.Apply(policy, createRunCgroup, out reason, out var cgroup);
        runCgroup = cgroup;
        return applied;
    }
}
