// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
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

    private static string ResolveExecutable(string path) =>
        File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? Path.GetFullPath(path);

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static string PinnedEntry(string path)
    {
        var resolved = ResolveExecutable(path);
        return $$"""{ "path": "{{resolved}}", "sha256": "{{Sha256(resolved)}}" }""";
    }

    [Fact]
    public void Valid_policy_resolves_workspace_and_keeps_allowlists()
    {
        var echo = ResolveExecutable("/usr/bin/echo");
        var path = WritePolicy($$"""
            {
              "schema_version": 2,
              "filesystem": {
                "read": ["${workspace}"],
                "write": ["${workspace}/out"],
                "execute": ["{{echo}}"]
              },
              "process": { "allow": [{{PinnedEntry(echo)}}] },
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
        var path = WritePolicy("""{ "schema_version": 2, "unexpected": true }""");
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
        var path = WritePolicy("""{ "schema_version": 2, "network": true }""");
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
        var path = WritePolicy($$"""{ "schema_version": 2, "process": { "allow": [{{PinnedEntry("/usr/bin/echo")}}] } }""");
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
    public void Policy_with_an_execute_path_inside_a_write_root_is_refused()
    {
        var directory = Path.Combine(Path.GetTempPath(), "scripts-policy-writable-exec-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var tool = Path.Combine(directory, "tool");
        File.Copy("/usr/bin/echo", tool);
        var path = WritePolicy($$"""
            {
              "schema_version": 2,
              "filesystem": {
                "write": ["{{directory}}"],
                "execute": ["{{tool}}"]
              },
              "process": { "allow": [{{PinnedEntry(tool)}}] }
            }
            """);
        try
        {
            Assert.False(ScriptsPolicy.TryLoad(path, "/tmp", out _, out var reason));
            Assert.Contains("filesystem.write", reason);
        }
        finally
        {
            DeletePolicy(path);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Policy_with_execute_outside_process_allow_is_refused()
    {
        var path = WritePolicy("""{ "schema_version": 2, "filesystem": { "execute": ["/usr/bin/echo"] } }""");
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
    public void Policy_with_a_string_process_allow_entry_is_refused()
    {
        var path = WritePolicy("""
            {
              "schema_version": 2,
              "filesystem": { "execute": ["/usr/bin/echo"] },
              "process": { "allow": ["/usr/bin/echo"] }
            }
            """);
        try
        {
            Assert.False(ScriptsPolicy.TryLoad(path, "/tmp", out _, out var reason));
            Assert.Contains("objects", reason);
        }
        finally
        {
            DeletePolicy(path);
        }
    }

    [Fact]
    public void Policy_with_a_missing_process_allow_pin_is_refused()
    {
        var path = WritePolicy("""
            {
              "schema_version": 2,
              "filesystem": { "execute": ["/usr/bin/echo"] },
              "process": { "allow": [{ "path": "/usr/bin/echo" }] }
            }
            """);
        try
        {
            Assert.False(ScriptsPolicy.TryLoad(path, "/tmp", out _, out var reason));
            Assert.Contains("sha256", reason);
        }
        finally
        {
            DeletePolicy(path);
        }
    }

    [Fact]
    public void Policy_with_a_mismatched_process_allow_pin_is_refused()
    {
        var path = WritePolicy("""
            {
              "schema_version": 2,
              "filesystem": { "execute": ["/usr/bin/echo"] },
              "process": {
                "allow": [{ "path": "/usr/bin/echo", "sha256": "0000000000000000000000000000000000000000000000000000000000000000" }]
              }
            }
            """);
        try
        {
            Assert.False(ScriptsPolicy.TryLoad(path, "/tmp", out _, out var reason));
            Assert.Contains("not the pinned", reason);
        }
        finally
        {
            DeletePolicy(path);
        }
    }

    [Fact]
    public void Policy_with_a_valid_pin_allows_the_program()
    {
        var echo = ResolveExecutable("/usr/bin/echo");
        var path = WritePolicy($$"""
            {
              "schema_version": 2,
              "filesystem": { "execute": ["{{echo}}"] },
              "process": { "allow": [{{PinnedEntry(echo)}}] }
            }
            """);
        try
        {
            Assert.True(ScriptsPolicy.TryLoad(path, "/tmp", out var policy, out var reason), reason);
            Assert.True(policy.AllowsProgram(echo));
            Assert.Single(policy.AllowedPrograms);
        }
        finally
        {
            DeletePolicy(path);
        }
    }

    [Fact]
    public void Policy_with_a_copied_launcher_is_allowed_only_with_its_exact_pin()
    {
        var source = File.Exists("/usr/bin/dash") ? "/usr/bin/dash" : "/bin/dash";
        var directory = Path.Combine(Path.GetTempPath(), "scripts-policy-copied-launcher-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var tool = Path.Combine(directory, "tool");
        File.Copy(source, tool);
        var path = WritePolicy($$"""
            {
              "schema_version": 2,
              "filesystem": { "execute": ["{{tool}}"] },
              "process": { "allow": [{{PinnedEntry(tool)}}] }
            }
            """);
        try
        {
            Assert.True(ScriptsPolicy.TryLoad(path, "/tmp", out var policy, out var reason), reason);
            Assert.True(policy.AllowsProgram(tool));
        }
        finally
        {
            DeletePolicy(path);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Transport_carries_the_pinned_programs()
    {
        var echo = ResolveExecutable("/usr/bin/echo");
        var path = WritePolicy($$"""
            {
              "schema_version": 2,
              "filesystem": { "execute": ["{{echo}}"] },
              "process": { "allow": [{{PinnedEntry(echo)}}] }
            }
            """);
        try
        {
            Assert.True(ScriptsPolicy.TryLoad(path, "/tmp", out var policy, out var reason), reason);
            var transported = ScriptsPolicy.FromTransport(policy.ToTransportBytes(0), out var childReason);
            Assert.NotNull(transported);
            Assert.Equal(string.Empty, childReason);
            Assert.True(transported.AllowsProgram(echo));
            Assert.Single(transported.AllowedPrograms);
        }
        finally
        {
            DeletePolicy(path);
        }
    }

    [Fact]
    public void Policy_with_audit_inside_a_write_root_is_refused()
    {
        var directory = Path.Combine(Path.GetTempPath(), "scripts-policy-audit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = WritePolicy("""
            {
              "schema_version": 2,
              "filesystem": { "write": ["${workspace}/out"] },
              "audit": "${workspace}/out/audit.jsonl"
            }
            """);
        try
        {
            Assert.False(ScriptsPolicy.TryLoad(path, directory, out _, out var reason));
            Assert.Contains("filesystem.write", reason);
        }
        finally
        {
            DeletePolicy(path);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Policy_with_audit_outside_a_write_root_loads()
    {
        var directory = Path.Combine(Path.GetTempPath(), "scripts-policy-audit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = WritePolicy("""
            {
              "schema_version": 2,
              "filesystem": { "write": ["${workspace}/out"] },
              "audit": "${workspace}/audit.jsonl"
            }
            """);
        try
        {
            Assert.True(ScriptsPolicy.TryLoad(path, directory, out var policy, out var reason), reason);
            Assert.Equal(Path.Combine(directory, "audit.jsonl"), policy.AuditPath);
        }
        finally
        {
            DeletePolicy(path);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Policy_file_over_the_size_bound_is_refused()
    {
        var path = WritePolicy(new string(' ', (1024 * 1024) + 1) + """{ "schema_version": 2 }""");
        try
        {
            Assert.False(ScriptsPolicy.TryLoad(path, "/tmp", out _, out var reason));
            Assert.Contains("exceeds", reason);
        }
        finally
        {
            DeletePolicy(path);
        }
    }

    [Fact]
    public void Policy_over_the_json_depth_bound_is_refused()
    {
        var nested = new string('[', 100) + new string(']', 100);
        var path = WritePolicy($$"""{ "schema_version": 2, "filesystem": { "read": {{nested}} } }""");
        try
        {
            Assert.False(ScriptsPolicy.TryLoad(path, "/tmp", out _, out var reason));
            Assert.Contains("depth", reason, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            DeletePolicy(path);
        }
    }

    [Fact]
    public void Policy_over_the_array_entry_bound_is_refused()
    {
        var values = string.Join(", ", Enumerable.Repeat("\"/tmp\"", 4097));
        var path = WritePolicy($$"""{ "schema_version": 2, "filesystem": { "read": [{{values}}] } }""");
        try
        {
            Assert.False(ScriptsPolicy.TryLoad(path, "/tmp", out _, out var reason));
            Assert.Contains("more than 4096", reason);
        }
        finally
        {
            DeletePolicy(path);
        }
    }

    [Fact]
    public void Inherited_policy_over_the_size_bound_is_refused()
    {
        var payload = new byte[(int)ScriptsPolicy.MaximumPolicyBytes + 1];
        Assert.Null(ScriptsPolicy.FromTransport(payload, out var reason));
        Assert.Contains("exceeds", reason);
    }

    [Fact]
    public void Policy_with_too_few_processes_is_refused_before_the_runtime_breaks()
    {
        var path = WritePolicy("""{ "schema_version": 2, "limits": { "processes": 64 } }""");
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
    public void Aggregate_limits_are_read_and_bounded()
    {
        var valid = WritePolicy("""{ "schema_version": 2, "limits": { "memory_bytes": 67108864, "wall_seconds": 10 } }""");
        try
        {
            Assert.True(ScriptsPolicy.TryLoad(valid, "/tmp", out var policy, out var reason), reason);
            Assert.Equal(67108864, policy.Limits.MemoryBytes);
            Assert.Equal(10, policy.Limits.WallSeconds);
        }
        finally
        {
            DeletePolicy(valid);
        }

        var tooSmall = WritePolicy("""{ "schema_version": 2, "limits": { "memory_bytes": 33554432 } }""");
        try
        {
            Assert.False(ScriptsPolicy.TryLoad(tooSmall, "/tmp", out _, out var reason));
            Assert.Contains("67108864", reason);
        }
        finally
        {
            DeletePolicy(tooSmall);
        }

        var tooLong = WritePolicy("""{ "schema_version": 2, "limits": { "wall_seconds": 86401 } }""");
        try
        {
            Assert.False(ScriptsPolicy.TryLoad(tooLong, "/tmp", out _, out var reason));
            Assert.Contains("86400", reason);
        }
        finally
        {
            DeletePolicy(tooLong);
        }
    }

    [Fact]
    public void A_captured_output_limit_is_read_and_bounded()
    {
        var valid = WritePolicy("""{ "schema_version": 2, "limits": { "captured_output_bytes": 4096 } }""");
        try
        {
            Assert.True(ScriptsPolicy.TryLoad(valid, "/tmp", out var policy, out var reason), reason);
            Assert.Equal(4096, policy.Limits.CapturedOutputBytes);
        }
        finally
        {
            DeletePolicy(valid);
        }

        var tooSmall = WritePolicy("""{ "schema_version": 2, "limits": { "captured_output_bytes": 4095 } }""");
        try
        {
            Assert.False(ScriptsPolicy.TryLoad(tooSmall, "/tmp", out _, out var reason));
            Assert.Contains("4096", reason);
        }
        finally
        {
            DeletePolicy(tooSmall);
        }

        var tooLarge = WritePolicy("""{ "schema_version": 2, "limits": { "captured_output_bytes": 268435457 } }""");
        try
        {
            Assert.False(ScriptsPolicy.TryLoad(tooLarge, "/tmp", out _, out var reason));
            Assert.Contains("268435456", reason);
        }
        finally
        {
            DeletePolicy(tooLarge);
        }
    }

    [Fact]
    public void Policy_without_environment_allow_keeps_the_minimal_default()
    {
        var path = WritePolicy("""{ "schema_version": 2 }""");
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

    [Theory]
    [InlineData("LD_PRELOAD")]
    [InlineData("LD_LIBRARY_PATH")]
    [InlineData("LD_AUDIT")]
    [InlineData("GCONV_PATH")]
    public void Policy_refuses_a_loader_environment_variable(string name)
    {
        var path = WritePolicy($$"""{ "schema_version": 2, "environment": { "allow": ["{{name}}"] } }""");
        try
        {
            Assert.False(ScriptsPolicy.TryLoad(path, "/tmp", out _, out var reason));
            Assert.Contains(name, reason, StringComparison.Ordinal);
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
              "schema_version": 2,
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
            Assert.True(
                ScriptsPolicy.TryLoad(path, "/tmp", _ => [IPAddress.Parse("1.1.1.1")], out var policy, out var reason),
                reason);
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
            var dnsPin = policy.NetworkCapability.FindPin("api.example.com", 443);
            Assert.NotNull(dnsPin);
            Assert.False(dnsPin.IsLiteral);
            Assert.Equal([IPAddress.Parse("1.1.1.1")], dnsPin.Addresses);
            var literalPin = policy.NetworkCapability.FindPin("127.0.0.1", 8080);
            Assert.NotNull(literalPin);
            Assert.True(literalPin.IsLiteral);
            Assert.Equal([IPAddress.Loopback], literalPin.Addresses);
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
            """{ "schema_version": 2, "network": false }""",
            """{ "schema_version": 2 }""",
            """{ "schema_version": 2, "network": {} }""",
            """{ "schema_version": 2, "network": { "allow": [] } }""",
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
        var path = WritePolicy($$"""
            {
              "schema_version": 2,
              "filesystem": { "execute": ["/usr/bin/echo"] },
              "process": { "allow": [{{PinnedEntry("/usr/bin/echo")}}] },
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
        var path = WritePolicy("""{ "schema_version": 2, "network": { "proxy": "http://127.0.0.1:3128" } }""");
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
            var path = WritePolicy($$"""{ "schema_version": 2, "network": { "allow": {{allow}} } }""");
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
        var path = WritePolicy("""{ "schema_version": 2, "network": { "tls": { "minimum_version": "1.1" } } }""");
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
        var zero = WritePolicy("""{ "schema_version": 2, "network": { "redirects": { "maximum": 0 } } }""");
        var timeout = WritePolicy("""{ "schema_version": 2, "network": { "timeouts": { "connect_ms": 0 } } }""");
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
        var path = WritePolicy("""{ "schema_version": 2, "network": { "body_limit_bytes": 268435457 } }""");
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
        var path = WritePolicy("""{ "schema_version": 2, "network": { "allow": [], "unexpected": true } }""");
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
    public void Network_cookies_default_to_the_documented_bounds_and_are_off_when_absent()
    {
        var path = WritePolicy("""{ "schema_version": 2, "network": { "allow": [], "cookies": {} } }""");
        var absent = WritePolicy("""{ "schema_version": 2, "network": { "allow": [] } }""");
        try
        {
            Assert.True(ScriptsPolicy.TryLoad(path, "/tmp", out var policy, out var reason), reason);
            Assert.NotNull(policy.NetworkCapability.Cookies);
            Assert.Equal(NetworkPolicy.DefaultCookieMaximum, policy.NetworkCapability.Cookies.Maximum);
            Assert.Equal(NetworkPolicy.DefaultCookieMaximumBytes, policy.NetworkCapability.Cookies.MaximumBytes);

            Assert.True(ScriptsPolicy.TryLoad(absent, "/tmp", out var absentPolicy, out var absentReason), absentReason);
            Assert.Null(absentPolicy.NetworkCapability.Cookies);
        }
        finally
        {
            DeletePolicy(path);
            DeletePolicy(absent);
        }
    }

    [Fact]
    public void Network_cookies_false_disables_the_jar()
    {
        var path = WritePolicy("""{ "schema_version": 2, "network": { "allow": [], "cookies": false } }""");
        try
        {
            Assert.True(ScriptsPolicy.TryLoad(path, "/tmp", out var policy, out var reason), reason);
            Assert.Null(policy.NetworkCapability.Cookies);
        }
        finally
        {
            DeletePolicy(path);
        }
    }

    [Fact]
    public void Network_cookies_true_and_unknown_keys_are_refused()
    {
        var truePath = WritePolicy("""{ "schema_version": 2, "network": { "allow": [], "cookies": true } }""");
        var unknown = WritePolicy("""{ "schema_version": 2, "network": { "allow": [], "cookies": { "unexpected": 1 } } }""");
        try
        {
            Assert.False(ScriptsPolicy.TryLoad(truePath, "/tmp", out _, out var trueReason));
            Assert.Contains("network.cookies: true", trueReason);
            Assert.False(ScriptsPolicy.TryLoad(unknown, "/tmp", out _, out var unknownReason));
            Assert.Contains("unknown key", unknownReason);
        }
        finally
        {
            DeletePolicy(truePath);
            DeletePolicy(unknown);
        }
    }

    [Theory]
    [InlineData("""{ "maximum": 0 }""")]
    [InlineData("""{ "maximum": 1025 }""")]
    [InlineData("""{ "maximum_bytes": 1023 }""")]
    [InlineData("""{ "maximum_bytes": 1048577 }""")]
    public void Network_cookies_out_of_range_are_refused(string cookies)
    {
        var path = WritePolicy($$"""{ "schema_version": 2, "network": { "allow": [], "cookies": {{cookies}} } }""");
        try
        {
            Assert.False(ScriptsPolicy.TryLoad(path, "/tmp", out _, out var reason));
            Assert.Contains("cookies", reason);
        }
        finally
        {
            DeletePolicy(path);
        }
    }

    [Fact]
    public void Network_revocation_crls_survive_the_inherited_policy_transport()
    {
        var directory = Path.Combine(Path.GetTempPath(), "scripts-policy-crl-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        using var authority = CreateAuthority();
        var now = DateTimeOffset.UtcNow;
        var builder = new CertificateRevocationListBuilder();
        var crl = builder.Build(
            authority,
            1,
            now.AddDays(1),
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1,
            now.AddHours(-1));
        var crlPath = Path.Combine(directory, "ca.crl");
        File.WriteAllText(crlPath, PemEncoding.WriteString("X509 CRL", crl));
        var path = WritePolicy($$"""
            {
              "schema_version": 2,
              "filesystem": { "read": ["{{directory}}"] },
              "network": {
                "allow": [{ "host": "127.0.0.1", "port": 443 }],
                "tls": {
                  "revocation": "offline",
                  "crl": ["{{directory}}/ca.crl"],
                  "revocation_required": true
                }
              }
            }
            """);
        try
        {
            Assert.True(ScriptsPolicy.TryLoad(path, "/tmp", out var policy, out var reason), reason);
            var transported = ScriptsPolicy.FromTransport(policy.ToTransportBytes(0), out var childReason);
            Assert.NotNull(transported);
            Assert.Equal(CrlRevocationMode.Offline, transported.NetworkCapability.RevocationMode);
            Assert.True(transported.NetworkCapability.RevocationRequired);
            Assert.Single(transported.NetworkCapability.Crls);
            Assert.Equal(crl, transported.NetworkCapability.Crls[0].RawData);
            Assert.Equal(string.Empty, childReason);
        }
        finally
        {
            DeletePolicy(path);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Network_malformed_or_oversized_crls_are_refused()
    {
        var directory = Path.Combine(Path.GetTempPath(), "scripts-policy-crl-bad-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var malformed = Path.Combine(directory, "bad.crl");
        File.WriteAllText(malformed, "not a crl");
        var oversized = Path.Combine(directory, "big.crl");
        using (var stream = File.Create(oversized))
        {
            stream.SetLength(16 * 1024 * 1024 + 1);
        }

        var malformedPolicy = WritePolicy($$"""
            {
              "schema_version": 2,
              "filesystem": { "read": ["{{directory}}"] },
              "network": { "allow": [], "tls": { "revocation": "offline", "crl": ["{{malformed}}"] } }
            }
            """);
        var oversizedPolicy = WritePolicy($$"""
            {
              "schema_version": 2,
              "filesystem": { "read": ["{{directory}}"] },
              "network": { "allow": [], "tls": { "revocation": "offline", "crl": ["{{oversized}}"] } }
            }
            """);
        try
        {
            Assert.False(ScriptsPolicy.TryLoad(malformedPolicy, "/tmp", out _, out var malformedReason));
            Assert.Contains("network.tls.crl", malformedReason);
            Assert.False(ScriptsPolicy.TryLoad(oversizedPolicy, "/tmp", out _, out var oversizedReason));
            Assert.Contains("exceeds", oversizedReason);
        }
        finally
        {
            DeletePolicy(malformedPolicy);
            DeletePolicy(oversizedPolicy);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Network_crl_without_offline_revocation_is_refused()
    {
        var path = WritePolicy("""{ "schema_version": 2, "network": { "allow": [], "tls": { "crl": ["${workspace}/ca.crl"] } } }""");
        try
        {
            Assert.False(ScriptsPolicy.TryLoad(path, "/tmp", out _, out var reason));
            Assert.Contains("offline", reason);
        }
        finally
        {
            DeletePolicy(path);
        }
    }

    [Fact]
    public void Network_revocation_required_must_be_boolean()
    {
        var path = WritePolicy("""{ "schema_version": 2, "network": { "allow": [], "tls": { "revocation": "offline", "revocation_required": "yes" } } }""");
        try
        {
            Assert.False(ScriptsPolicy.TryLoad(path, "/tmp", out _, out var reason));
            Assert.Contains("revocation_required", reason);
        }
        finally
        {
            DeletePolicy(path);
        }
    }

    private static X509Certificate2 CreateAuthority()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=scripts-policy-crl", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        var now = DateTimeOffset.UtcNow;
        return request.CreateSelfSigned(now.AddDays(-1), now.AddDays(3));
    }

    [Fact]
    public void Network_cookie_bounds_survive_the_inherited_policy_transport()
    {
        var path = WritePolicy("""
            {
              "schema_version": 2,
              "network": {
                "allow": [{ "host": "127.0.0.1", "port": 443 }],
                "cookies": { "maximum": 4, "maximum_bytes": 2048 },
                "decompression": { "enabled": true, "encodings": ["gzip", "br"] }
              }
            }
            """);
        try
        {
            Assert.True(ScriptsPolicy.TryLoad(path, "/tmp", out var policy, out var reason), reason);
            var transported = ScriptsPolicy.FromTransport(policy.ToTransportBytes(0), out var childReason);
            Assert.NotNull(transported);
            Assert.Equal(4, transported.NetworkCapability.Cookies?.Maximum);
            Assert.Equal(2048, transported.NetworkCapability.Cookies?.MaximumBytes);
            Assert.Equal(string.Empty, childReason);
            Assert.Equal(DecompressionMethods.GZip | DecompressionMethods.Brotli, transported.NetworkCapability.Decompression.Methods);
        }
        finally
        {
            DeletePolicy(path);
        }
    }

    [Fact]
    public void Network_decompression_is_on_by_default_and_parses_a_subset()
    {
        var absent = WritePolicy("""{ "schema_version": 2, "network": { "allow": [] } }""");
        var subset = WritePolicy("""{ "schema_version": 2, "network": { "allow": [], "decompression": { "enabled": true, "encodings": ["gzip", "br"] } } }""");
        var disabled = WritePolicy("""{ "schema_version": 2, "network": { "allow": [], "decompression": false } }""");
        var objectDisabled = WritePolicy("""{ "schema_version": 2, "network": { "allow": [], "decompression": { "enabled": false } } }""");
        try
        {
            Assert.True(ScriptsPolicy.TryLoad(absent, "/tmp", out var absentPolicy, out var absentReason), absentReason);
            Assert.True(absentPolicy.NetworkCapability.Decompression.IsEnabled);
            Assert.Equal(
                DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
                absentPolicy.NetworkCapability.Decompression.Methods);

            Assert.True(ScriptsPolicy.TryLoad(subset, "/tmp", out var subsetPolicy, out var subsetReason), subsetReason);
            Assert.True(subsetPolicy.NetworkCapability.Decompression.IsEnabled);
            Assert.Contains("gzip", subsetPolicy.NetworkCapability.Decompression.Encodings);
            Assert.Contains("br", subsetPolicy.NetworkCapability.Decompression.Encodings);
            Assert.DoesNotContain("deflate", subsetPolicy.NetworkCapability.Decompression.Encodings);

            Assert.True(ScriptsPolicy.TryLoad(disabled, "/tmp", out var disabledPolicy, out var disabledReason), disabledReason);
            Assert.False(disabledPolicy.NetworkCapability.Decompression.IsEnabled);
            Assert.Equal(DecompressionMethods.None, disabledPolicy.NetworkCapability.Decompression.Methods);

            Assert.True(ScriptsPolicy.TryLoad(objectDisabled, "/tmp", out var objectDisabledPolicy, out var objectDisabledReason), objectDisabledReason);
            Assert.False(objectDisabledPolicy.NetworkCapability.Decompression.IsEnabled);
            Assert.Equal(DecompressionMethods.None, objectDisabledPolicy.NetworkCapability.Decompression.Methods);
        }
        finally
        {
            DeletePolicy(absent);
            DeletePolicy(subset);
            DeletePolicy(disabled);
            DeletePolicy(objectDisabled);
        }
    }

    [Theory]
    [InlineData("""{ "schema_version": 2, "network": { "allow": [], "decompression": "gzip" } }""")]
    [InlineData("""{ "schema_version": 2, "network": { "allow": [], "decompression": { "encodings": ["zstd"] } } }""")]
    [InlineData("""{ "schema_version": 2, "network": { "allow": [], "decompression": { "encodings": [] } } }""")]
    [InlineData("""{ "schema_version": 2, "network": { "allow": [], "decompression": { "enabled": true, "unexpected": 1 } } }""")]
    public void Network_decompression_refuses_an_unknown_encoding_or_shape(string policy)
    {
        var path = WritePolicy(policy);
        try
        {
            Assert.False(ScriptsPolicy.TryLoad(path, "/tmp", out _, out var reason));
            Assert.Contains("decompression", reason);
        }
        finally
        {
            DeletePolicy(path);
        }
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("10.0.0.1")]
    [InlineData("172.16.0.1")]
    [InlineData("192.168.0.1")]
    [InlineData("::1")]
    [InlineData("fe80::1")]
    [InlineData("fd00::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("224.0.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("2001:db8::1")]
    public void Network_resolution_to_a_non_public_address_is_refused(string address)
    {
        var path = WriteNetworkPolicy();
        try
        {
            Assert.False(
                ScriptsPolicy.TryLoad(path, "/tmp", _ => [IPAddress.Parse(address)], out _, out var reason),
                address);
            Assert.Contains("not a public address", reason);
        }
        finally
        {
            DeletePolicy(path);
        }
    }

    [Fact]
    public void Network_resolution_to_nothing_is_refused()
    {
        var path = WriteNetworkPolicy();
        try
        {
            Assert.False(ScriptsPolicy.TryLoad(path, "/tmp", _ => [], out _, out var reason));
            Assert.Contains("resolves to no address", reason);
        }
        finally
        {
            DeletePolicy(path);
        }
    }

    [Fact]
    public void Network_mixed_public_and_private_resolution_is_refused_as_a_whole()
    {
        var path = WriteNetworkPolicy();
        try
        {
            Assert.False(
                ScriptsPolicy.TryLoad(path, "/tmp", _ => [IPAddress.Parse("1.1.1.1"), IPAddress.Parse("10.0.0.1")], out _, out var reason));
            Assert.Contains("not a public address", reason);
        }
        finally
        {
            DeletePolicy(path);
        }
    }

    [Fact]
    public void Network_public_resolution_pins_every_address_and_normalizes_the_host()
    {
        var path = WriteNetworkPolicy();
        try
        {
            var requested = string.Empty;
            Assert.True(
                ScriptsPolicy.TryLoad(
                    path,
                    "/tmp",
                    host =>
                    {
                        requested = host;
                        return [IPAddress.Parse("1.1.1.1"), IPAddress.Parse("2606:4700:4700::1111")];
                    },
                    out var policy,
                    out var reason),
                reason);
            Assert.Equal("example.com", requested);
            var pin = policy.NetworkCapability.FindPin("example.com", 443);
            Assert.NotNull(pin);
            Assert.False(pin.IsLiteral);
            Assert.Equal([IPAddress.Parse("1.1.1.1"), IPAddress.Parse("2606:4700:4700::1111")], pin.Addresses);
        }
        finally
        {
            DeletePolicy(path);
        }
    }

    [Fact]
    public void Network_explicit_literal_skips_resolution_and_is_pinned()
    {
        var path = WriteNetworkPolicy("127.0.0.1", 8080);
        try
        {
            Assert.True(
                ScriptsPolicy.TryLoad(path, "/tmp", _ => throw new InvalidOperationException("the resolver must not run"), out var policy, out var reason),
                reason);
            var pin = policy.NetworkCapability.FindPin("127.0.0.1", 8080);
            Assert.NotNull(pin);
            Assert.True(pin.IsLiteral);
            Assert.Equal([IPAddress.Loopback], pin.Addresses);
        }
        finally
        {
            DeletePolicy(path);
        }
    }

    [Fact]
    public void Network_unresolvable_host_is_refused()
    {
        var path = WriteNetworkPolicy();
        try
        {
            Assert.False(
                ScriptsPolicy.TryLoad(path, "/tmp", _ => throw new SocketException((int)SocketError.HostNotFound), out _, out var reason));
            Assert.Contains("cannot resolve", reason);
        }
        finally
        {
            DeletePolicy(path);
        }
    }

    private static string WriteNetworkPolicy(string host = "example.com", int port = 443) =>
        WritePolicy($$"""{ "schema_version": 2, "network": { "allow": [{ "host": "{{host}}", "port": {{port}} }] } }""");
}
