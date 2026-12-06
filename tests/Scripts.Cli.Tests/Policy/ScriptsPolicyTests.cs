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

    [Fact]
    public void Network_object_parses_allow_tls_timeouts_body_and_redirects()
    {
        var path = WritePolicy("""
            {
              "schema_version": 1,
              "network": {
                "allow": [
                  { "host": "API.Example.COM.", "port": 443 },
                  { "host": "127.0.0.1", "port": 8080 },
                  { "host": "[::1]", "port": 8443 },
                  { "host": "api.example.com", "port": 443 }
                ],
                "tls": { "minimum_version": "1.3" },
                "timeouts": { "connect_ms": 1500, "total_ms": 9000 },
                "body_limit_bytes": 1048576,
                "redirects": { "maximum": 2, "cross_host": true }
              }
            }
            """);
        try
        {
            Assert.True(ScriptsPolicy.TryLoad(path, "/tmp", out var policy, out var reason), reason);
            Assert.True(policy.Network);
            Assert.True(policy.NetworkCapability.IsEnabled);
            Assert.Equal(
                new[]
                {
                    new NetworkEndpoint("api.example.com", 443),
                    new NetworkEndpoint("127.0.0.1", 8080),
                    new NetworkEndpoint("::1", 8443),
                },
                policy.NetworkCapability.Allow);
            Assert.Equal([443, 8080, 8443], policy.NetworkCapability.AllowedPorts);
            Assert.Equal(TlsMinimumVersion.Tls13, policy.NetworkCapability.TlsMinimumVersion);
            Assert.Equal(1500, policy.NetworkCapability.ConnectTimeoutMilliseconds);
            Assert.Equal(9000, policy.NetworkCapability.TotalTimeoutMilliseconds);
            Assert.Equal(1048576, policy.NetworkCapability.BodyLimitBytes);
            Assert.Equal(2, policy.NetworkCapability.MaximumRedirects);
            Assert.True(policy.NetworkCapability.AllowCrossHostRedirects);
            Assert.NotNull(policy.NetworkCapability.FindEndpoint("api.example.com", 443));
            Assert.Null(policy.NetworkCapability.FindEndpoint("api.example.com", 80));
        }
        finally
        {
            DeletePolicy(path);
        }
    }

    [Fact]
    public void Network_false_missing_and_empty_allow_all_deny()
    {
        var policies = new[]
        {
            """{ "schema_version": 1, "network": false }""",
            """{ "schema_version": 1 }""",
            """{ "schema_version": 1, "network": {} }""",
            """{ "schema_version": 1, "network": { "allow": [] } }""",
        };
        foreach (var text in policies)
        {
            var path = WritePolicy(text);
            try
            {
                Assert.True(ScriptsPolicy.TryLoad(path, "/tmp", out var policy, out var reason), reason);
                Assert.False(policy.Network);
                Assert.False(policy.NetworkCapability.IsEnabled);
                Assert.Empty(policy.NetworkCapability.AllowedPorts);
            }
            finally
            {
                DeletePolicy(path);
            }
        }
    }

    [Fact]
    public void Network_allow_with_process_allow_is_refused()
    {
        var path = WritePolicy("""
            {
              "schema_version": 1,
              "filesystem": { "execute": ["/usr/bin/echo"] },
              "process": { "allow": ["/usr/bin/echo"] },
              "network": { "allow": [{ "host": "example.com", "port": 443 }] }
            }
            """);
        try
        {
            Assert.False(ScriptsPolicy.TryLoad(path, "/tmp", out _, out var reason));
            Assert.Contains("process.allow", reason);
        }
        finally
        {
            DeletePolicy(path);
        }
    }

    [Fact]
    public void Network_proxy_is_refused()
    {
        var path = WritePolicy("""{ "schema_version": 1, "network": { "proxy": "http://127.0.0.1:3128" } }""");
        try
        {
            Assert.False(ScriptsPolicy.TryLoad(path, "/tmp", out _, out var reason));
            Assert.Contains("network.proxy", reason);
        }
        finally
        {
            DeletePolicy(path);
        }
    }

    [Fact]
    public void Network_allow_entry_refuses_a_url_and_an_out_of_range_port()
    {
        foreach (var allow in new[]
        {
            """[{ "host": "https://example.com", "port": 443 }]""",
            """[{ "host": "example.com", "port": 0 }]""",
            """[{ "host": "example.com", "port": 65536 }]""",
            """[{ "host": "example.com" }]""",
        })
        {
            var path = WritePolicy($$"""{ "schema_version": 1, "network": { "allow": {{allow}} } }""");
            try
            {
                Assert.False(ScriptsPolicy.TryLoad(path, "/tmp", out _, out _), allow);
            }
            finally
            {
                DeletePolicy(path);
            }
        }
    }

    [Fact]
    public void Network_tls_below_12_is_refused()
    {
        var path = WritePolicy("""{ "schema_version": 1, "network": { "tls": { "minimum_version": "1.1" } } }""");
        try
        {
            Assert.False(ScriptsPolicy.TryLoad(path, "/tmp", out _, out var reason));
            Assert.Contains("minimum_version", reason);
        }
        finally
        {
            DeletePolicy(path);
        }
    }

    [Fact]
    public void Network_zero_redirects_is_allowed_and_timeouts_must_be_positive()
    {
        var zero = WritePolicy("""{ "schema_version": 1, "network": { "redirects": { "maximum": 0 } } }""");
        var timeout = WritePolicy("""{ "schema_version": 1, "network": { "timeouts": { "connect_ms": 0 } } }""");
        try
        {
            Assert.True(ScriptsPolicy.TryLoad(zero, "/tmp", out var policy, out var reason), reason);
            Assert.Equal(0, policy.NetworkCapability.MaximumRedirects);
            Assert.False(ScriptsPolicy.TryLoad(timeout, "/tmp", out _, out var timeoutReason));
            Assert.Contains("connect_ms", timeoutReason);
        }
        finally
        {
            DeletePolicy(zero);
            DeletePolicy(timeout);
        }
    }

    [Fact]
    public void Network_body_limit_above_the_bytes_maximum_is_refused()
    {
        var path = WritePolicy("""{ "schema_version": 1, "network": { "body_limit_bytes": 268435457 } }""");
        try
        {
            Assert.False(ScriptsPolicy.TryLoad(path, "/tmp", out _, out var reason));
            Assert.Contains("body_limit_bytes", reason);
        }
        finally
        {
            DeletePolicy(path);
        }
    }

    [Fact]
    public void Network_unknown_key_is_refused()
    {
        var path = WritePolicy("""{ "schema_version": 1, "network": { "allow": [], "unexpected": true } }""");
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
}
