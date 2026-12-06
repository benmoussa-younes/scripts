using Scripts.Core;

namespace Scripts.Cli.Tests.Policy;

public sealed class ScriptsPolicyTests
{
    private static string WritePolicy(string text)
    {
        var directory = Path.Combine(Path.GetTempPath(), "scripts-policy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "policy.json");
        File.WriteAllText(path, text);
        return path;
    }

    private static void DeletePolicy(string path) =>
        Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);

    [Fact]
    public void Valid_policy_resolves_workspace_and_keeps_allowlists()
    {
        var echo = File.ResolveLinkTarget("/usr/bin/echo", returnFinalTarget: true)?.FullName ?? "/usr/bin/echo";
        var path = WritePolicy($$"""
            {
              "schema_version": 1,
              "filesystem": {
                "read": ["${workspace}"],
                "write": ["${workspace}/out"],
                "execute": ["{{echo}}"]
              },
              "process": { "allow": ["{{echo}}"] },
              "environment": { "allow": ["PATH", "HOME"] },
              "network": false,
              "limits": { "cpu_seconds": 5, "file_size_bytes": 1048576, "open_files": 256, "processes": 4096 }
            }
            """);
        try
        {
            var workspace = "/tmp/scripts-policy-workspace";
            Assert.True(ScriptsPolicy.TryLoad(path, workspace, out var policy, out var reason), reason);
            Assert.False(policy.Network);
            Assert.Contains(Path.GetFullPath(workspace), policy.ReadPaths);
            Assert.Contains(Path.GetFullPath(Path.Combine(workspace, "out")), policy.WritePaths);
            Assert.Contains(echo, policy.ExecutePaths);
            Assert.True(policy.AllowsProgram(echo));
            Assert.False(policy.AllowsProgram("/usr/bin/sh"));
            Assert.True(policy.AllowsEnvironment("PATH"));
            Assert.False(policy.AllowsEnvironment("TOKEN"));
            Assert.True(policy.AllowsReadPath(Path.Combine(workspace, "input.txt"), followLinks: true));
            Assert.False(policy.AllowsReadPath("/etc/shadow", followLinks: true));
            Assert.True(policy.AllowsWritePath(Path.Combine(workspace, "out", "result.txt"), followLinks: true));
            Assert.False(policy.AllowsWritePath(Path.Combine(workspace, "input.txt"), followLinks: true));
            Assert.Equal(5, policy.Limits.CpuSeconds);
            Assert.Equal(4096, policy.Limits.Processes);
        }
        finally
        {
            DeletePolicy(path);
        }
    }

    [Fact]
    public void Policy_with_unknown_key_is_refused()
    {
        var path = WritePolicy("""{ "schema_version": 1, "unexpected": true }""");
        try
        {
            Assert.False(ScriptsPolicy.TryLoad(path, "/tmp", out _, out var reason));
            Assert.Contains("unknown key", reason);
        }
        finally
        {
            DeletePolicy(path);
        }
    }

    [Fact]
    public void Policy_with_network_true_is_refused()
    {
        var path = WritePolicy("""{ "schema_version": 1, "network": true }""");
        try
        {
            Assert.False(ScriptsPolicy.TryLoad(path, "/tmp", out _, out var reason));
            Assert.Contains("network: true", reason);
        }
        finally
        {
            DeletePolicy(path);
        }
    }

    [Fact]
    public void Policy_with_process_allow_without_execute_directory_is_refused()
    {
        var path = WritePolicy("""{ "schema_version": 1, "process": { "allow": ["/usr/bin/echo"] } }""");
        try
        {
            Assert.False(ScriptsPolicy.TryLoad(path, "/tmp", out _, out var reason));
            Assert.Contains("filesystem.execute", reason);
        }
        finally
        {
            DeletePolicy(path);
        }
    }

    [Fact]
    public void Policy_with_too_few_processes_is_refused_before_the_runtime_breaks()
    {
        var path = WritePolicy("""{ "schema_version": 1, "limits": { "processes": 64 } }""");
        try
        {
            Assert.False(ScriptsPolicy.TryLoad(path, "/tmp", out _, out var reason));
            Assert.Contains("at least 1024", reason);
        }
        finally
        {
            DeletePolicy(path);
        }
    }

    [Fact]
    public void Policy_without_environment_allow_keeps_the_minimal_default()
    {
        var path = WritePolicy("""{ "schema_version": 1 }""");
        try
        {
            Assert.True(ScriptsPolicy.TryLoad(path, "/tmp", out var policy, out var reason), reason);
            Assert.True(policy.AllowsEnvironment("PATH"));
            Assert.True(policy.AllowsEnvironment("HOME"));
            Assert.False(policy.AllowsEnvironment("TOKEN"));
            Assert.Empty(policy.ReadPaths);
            Assert.Empty(policy.WritePaths);
        }
        finally
        {
            DeletePolicy(path);
        }
    }
}
