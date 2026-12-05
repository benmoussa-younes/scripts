using Scripts.Core;

namespace Scripts.Runtime.Platform;

public static class Sandbox
{
    public static bool Apply(ScriptsPolicy policy, out string reason) => NativeSandbox.Apply(policy, out reason);
}
