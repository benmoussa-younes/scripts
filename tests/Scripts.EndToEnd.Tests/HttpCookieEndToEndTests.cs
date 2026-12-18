// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Net;
using static Scripts.EndToEnd.Tests.HttpTestFiles;

namespace Scripts.EndToEnd.Tests;

public sealed class HttpCookieEndToEndTests
{
    private const string JarPolicy = """{"maximum": 8, "maximum_bytes": 4096}""";

    [Fact]
    public void A_cookie_from_one_host_is_absent_on_another_host()
    {
        var workspace = CreateWorkspace();
        var certificate = LocalCertificateAuthority.CreateServerCertificate(workspace, out _);
        using var first = new LocalHttpServer(
            IPAddress.Loopback,
            request => request.Path == "/set"
                ? LocalHttpResponse.Text(200, "set", ("Set-Cookie", "session=alpha; Path=/"))
                : LocalHttpResponse.Text(200, "first"),
            certificate);
        using var second = new LocalHttpServer(
            IPAddress.Parse("127.0.0.2"),
            _ => LocalHttpResponse.Text(200, "second"),
            certificate);
        try
        {
            var policy = WritePolicy(
                workspace,
                Allow("127.0.0.1", first.Port) + "," + Allow("127.0.0.2", second.Port),
                cookies: JarPolicy);
            var script = Write(workspace, "two-hosts.scs", $$"""
                match http.get("https://127.0.0.1:{{first.Port}}/set") {
                    ok(_) => io.write_standard_output_line("set")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.2:{{second.Port}}/check") {
                    ok(response) => io.write_standard_output_line(response.body.to_string()?)
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{first.Port}}/check") {
                    ok(response) => io.write_standard_output_line(response.body.to_string()?)
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("set\nsecond\nfirst\n", result.StandardOutput);
            Assert.False(Assert.Single(second.Requests).Headers.ContainsKey("Cookie"));
            Assert.Equal(2, first.Requests.Count);
            Assert.False(first.Requests[0].Headers.ContainsKey("Cookie"));
            Assert.Equal("session=alpha", first.Requests[1].Headers["Cookie"]);
        }
        finally
        {
            certificate.Dispose();
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_cookie_from_one_port_is_absent_on_another_port()
    {
        var workspace = CreateWorkspace();
        var certificate = LocalCertificateAuthority.CreateServerCertificate(workspace, out _);
        using var first = new LocalHttpServer(
            IPAddress.Loopback,
            _ => LocalHttpResponse.Text(200, "set", ("Set-Cookie", "port=alpha; Path=/")),
            certificate);
        using var second = new LocalHttpServer(
            IPAddress.Loopback,
            _ => LocalHttpResponse.Text(200, "second"),
            certificate);
        try
        {
            var policy = WritePolicy(
                workspace,
                Allow("127.0.0.1", first.Port) + "," + Allow("127.0.0.1", second.Port),
                cookies: JarPolicy);
            var script = Write(workspace, "two-ports.scs", $$"""
                match http.get("https://127.0.0.1:{{first.Port}}/set") {
                    ok(_) => io.write_standard_output_line("set")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{second.Port}}/check") {
                    ok(_) => io.write_standard_output_line("second")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("set\nsecond\n", result.StandardOutput);
            Assert.False(Assert.Single(second.Requests).Headers.ContainsKey("Cookie"));
        }
        finally
        {
            certificate.Dispose();
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_cross_host_redirect_opted_in_does_not_carry_the_source_cookie()
    {
        var workspace = CreateWorkspace();
        var certificate = LocalCertificateAuthority.CreateServerCertificate(workspace, out _);
        using var second = new LocalHttpServer(
            IPAddress.Parse("127.0.0.2"),
            _ => LocalHttpResponse.Text(200, "target"),
            certificate);
        using var first = new LocalHttpServer(
            IPAddress.Loopback,
            _ => new LocalHttpResponse(
                302,
                [
                    ("Location", $"https://127.0.0.2:{second.Port}/target"),
                    ("Set-Cookie", "session=alpha; Path=/"),
                ],
                Array.Empty<byte>()),
            certificate);
        try
        {
            var policy = WritePolicy(
                workspace,
                Allow("127.0.0.1", first.Port) + "," + Allow("127.0.0.2", second.Port),
                crossHost: true,
                cookies: JarPolicy);
            var script = Write(workspace, "cross-host.scs", $$"""
                match http.get("https://127.0.0.1:{{first.Port}}/start") {
                    ok(response) => io.write_standard_output_line(response.body.to_string()?)
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("target\n", result.StandardOutput);
            Assert.False(Assert.Single(second.Requests).Headers.ContainsKey("Cookie"));
        }
        finally
        {
            certificate.Dispose();
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_same_host_path_redirect_sends_the_cookie_only_under_its_path()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(
            workspace,
            request => request.Path switch
            {
                "/a/start" => new LocalHttpResponse(
                    302,
                    [("Location", "/a/next"), ("Set-Cookie", "scoped=alpha; Path=/a")],
                    Array.Empty<byte>()),
                "/a/next" => LocalHttpResponse.Text(200, "a"),
                _ => LocalHttpResponse.Text(200, "b"),
            });
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port), cookies: JarPolicy);
            var script = Write(workspace, "path-redirect.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/a/start") {
                    ok(_) => io.write_standard_output_line("a")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{server.Port}}/b/next") {
                    ok(_) => io.write_standard_output_line("b")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("a\nb\n", result.StandardOutput);
            Assert.Equal(["/a/start", "/a/next", "/b/next"], server.Requests.Select(request => request.Path));
            Assert.False(server.Requests[0].Headers.ContainsKey("Cookie"));
            Assert.Equal("scoped=alpha", server.Requests[1].Headers["Cookie"]);
            Assert.False(server.Requests[2].Headers.ContainsKey("Cookie"));
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Cookie_attributes_and_prefixes_are_parsed_and_invalid_ones_are_dropped()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(
            workspace,
            request => request.Path == "/set"
                ? new LocalHttpResponse(
                    200,
                    [
                        ("Set-Cookie", "good=1; Path=/; Secure; HttpOnly; SameSite=None"),
                        ("Set-Cookie", "insecure_none=2; Path=/; SameSite=None"),
                        ("Set-Cookie", "__Host-valid=3; Path=/; Secure"),
                        ("Set-Cookie", "__Host-bad=4; Path=/; Secure; Domain=127.0.0.1"),
                        ("Set-Cookie", "__Secure-valid=5; Path=/; Secure"),
                        ("Set-Cookie", "__Secure-bad=6; Path=/"),
                        ("Set-Cookie", "__Host-path=7; Path=/sub; Secure"),
                        ("Set-Cookie", "plain-match=8; Path=/; Domain=127.0.0.1"),
                        ("Set-Cookie", "plain-other=9; Path=/; Domain=127.0.0.2")
                    ],
                    Array.Empty<byte>())
                : LocalHttpResponse.Text(200, "ok"));
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port), cookies: JarPolicy);
            var script = Write(workspace, "attributes.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/set") {
                    ok(_) => io.write_standard_output_line("set")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{server.Port}}/check") {
                    ok(_) => io.write_standard_output_line("check")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("set\ncheck\n", result.StandardOutput);
            var cookie = server.Requests[1].Headers["Cookie"];
            Assert.Contains("good=1", cookie, StringComparison.Ordinal);
            Assert.Contains("__Host-valid=3", cookie, StringComparison.Ordinal);
            Assert.Contains("__Secure-valid=5", cookie, StringComparison.Ordinal);
            Assert.Contains("plain-match=8", cookie, StringComparison.Ordinal);
            Assert.DoesNotContain("insecure_none", cookie, StringComparison.Ordinal);
            Assert.DoesNotContain("__Host-bad", cookie, StringComparison.Ordinal);
            Assert.DoesNotContain("__Secure-bad", cookie, StringComparison.Ordinal);
            Assert.DoesNotContain("__Host-path", cookie, StringComparison.Ordinal);
            Assert.DoesNotContain("plain-other", cookie, StringComparison.Ordinal);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void The_cookie_count_bound_evicts_the_oldest_cookie()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(
            workspace,
            request => request.Path.StartsWith("/set/", StringComparison.Ordinal)
                ? LocalHttpResponse.Text(200, "set", ("Set-Cookie", request.Path[5..] + "=1; Path=/"))
                : LocalHttpResponse.Text(200, "check"));
        try
        {
            var policy = WritePolicy(
                workspace,
                Allow("127.0.0.1", server.Port),
                cookies: """{"maximum": 2, "maximum_bytes": 4096}""");
            var script = Write(workspace, "count-bound.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/set/a") {
                    ok(_) => io.write_standard_output_line("a")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{server.Port}}/set/b") {
                    ok(_) => io.write_standard_output_line("b")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{server.Port}}/set/c") {
                    ok(_) => io.write_standard_output_line("c")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{server.Port}}/check") {
                    ok(_) => io.write_standard_output_line("check")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("a\nb\nc\ncheck\n", result.StandardOutput);
            var cookie = server.Requests[3].Headers["Cookie"];
            Assert.Equal("b=1; c=1", cookie);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void The_jar_evicts_the_least_recently_used_cookie_after_a_send()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(
            workspace,
            request => request.Path switch
            {
                "/set/a" => LocalHttpResponse.Text(200, "a", ("Set-Cookie", "a=1; Path=/a")),
                "/set/b" => LocalHttpResponse.Text(200, "b", ("Set-Cookie", "b=1; Path=/b")),
                "/set/c" => LocalHttpResponse.Text(200, "c", ("Set-Cookie", "c=1; Path=/c")),
                "/a/check" => LocalHttpResponse.Text(200, "a"),
                "/b/check" => LocalHttpResponse.Text(200, "b"),
                _ => LocalHttpResponse.Text(200, "c"),
            });
        try
        {
            var policy = WritePolicy(
                workspace,
                Allow("127.0.0.1", server.Port),
                cookies: """{"maximum": 2, "maximum_bytes": 4096}""");
            var script = Write(workspace, "lru.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/set/a") {
                    ok(_) => io.write_standard_output_line("a")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{server.Port}}/set/b") {
                    ok(_) => io.write_standard_output_line("b")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{server.Port}}/a/check") {
                    ok(_) => io.write_standard_output_line("a-check")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{server.Port}}/set/c") {
                    ok(_) => io.write_standard_output_line("c")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{server.Port}}/b/check") {
                    ok(_) => io.write_standard_output_line("b-check")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{server.Port}}/c/check") {
                    ok(_) => io.write_standard_output_line("c-check")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("a\nb\na-check\nc\nb-check\nc-check\n", result.StandardOutput);
            Assert.Equal("a=1", server.Requests[2].Headers["Cookie"]);
            Assert.False(server.Requests[4].Headers.ContainsKey("Cookie"));
            Assert.Equal("c=1", server.Requests[5].Headers["Cookie"]);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void The_cookie_byte_bound_evicts_until_the_new_cookie_fits()
    {
        var workspace = CreateWorkspace();
        var large = new string('x', 600);
        using var server = CreateTlsServer(
            workspace,
            request => request.Path == "/set/a"
                ? LocalHttpResponse.Text(200, "a", ("Set-Cookie", "a=" + large + "; Path=/"))
                : request.Path == "/set/b"
                    ? LocalHttpResponse.Text(200, "b", ("Set-Cookie", "b=" + large + "; Path=/"))
                    : LocalHttpResponse.Text(200, "check"));
        try
        {
            var policy = WritePolicy(
                workspace,
                Allow("127.0.0.1", server.Port),
                cookies: """{"maximum": 8, "maximum_bytes": 1024}""");
            var script = Write(workspace, "byte-bound.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/set/a") {
                    ok(_) => io.write_standard_output_line("a")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{server.Port}}/set/b") {
                    ok(_) => io.write_standard_output_line("b")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{server.Port}}/check") {
                    ok(_) => io.write_standard_output_line("check")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("a\nb\ncheck\n", result.StandardOutput);
            var cookie = server.Requests[2].Headers["Cookie"];
            Assert.DoesNotContain("a=", cookie, StringComparison.Ordinal);
            Assert.StartsWith("b=", cookie, StringComparison.Ordinal);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_cookie_larger_than_the_byte_bound_is_ignored_without_evicting_the_jar()
    {
        var workspace = CreateWorkspace();
        var huge = new string('x', 1100);
        using var server = CreateTlsServer(
            workspace,
            request => request.Path == "/set-large"
                ? LocalHttpResponse.Text(200, "large", ("Set-Cookie", "huge=" + huge + "; Path=/"))
                : request.Path == "/set-small"
                    ? LocalHttpResponse.Text(200, "small", ("Set-Cookie", "small=1; Path=/"))
                    : LocalHttpResponse.Text(200, "check"));
        try
        {
            var policy = WritePolicy(
                workspace,
                Allow("127.0.0.1", server.Port),
                cookies: """{"maximum": 8, "maximum_bytes": 1024}""");
            var script = Write(workspace, "oversize.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/set-large") {
                    ok(_) => io.write_standard_output_line("large")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{server.Port}}/set-small") {
                    ok(_) => io.write_standard_output_line("small")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{server.Port}}/check") {
                    ok(_) => io.write_standard_output_line("check")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("large\nsmall\ncheck\n", result.StandardOutput);
            Assert.Equal("small=1", server.Requests[2].Headers["Cookie"]);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Expiry_and_a_malformed_set_cookie_do_not_fail_the_request()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(
            workspace,
            request => request.Path switch
            {
                "/set" => LocalHttpResponse.Text(200, "set", ("Set-Cookie", "session=alive; Path=/")),
                "/delete" => LocalHttpResponse.Text(200, "delete", ("Set-Cookie", "session=; Max-Age=0; Path=/")),
                "/malformed" => LocalHttpResponse.Text(200, "malformed", ("Set-Cookie", "broken")),
                "/set-age" => LocalHttpResponse.Text(200, "age", ("Set-Cookie", "age=1; Max-Age=60; Path=/")),
                "/set-future" => LocalHttpResponse.Text(200, "future", ("Set-Cookie", "future=1; Expires=Wed, 01 Jan 2031 00:00:00 GMT; Path=/")),
                "/set-past" => LocalHttpResponse.Text(200, "past", ("Set-Cookie", "past=1; Expires=Thu, 01 Jan 1970 00:00:00 GMT; Path=/")),
                _ => LocalHttpResponse.Text(200, "check"),
            });
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port), cookies: JarPolicy);
            var script = Write(workspace, "expiry.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/set") {
                    ok(_) => io.write_standard_output_line("set")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{server.Port}}/check") {
                    ok(_) => io.write_standard_output_line("check")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{server.Port}}/delete") {
                    ok(_) => io.write_standard_output_line("delete")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{server.Port}}/check") {
                    ok(_) => io.write_standard_output_line("check")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{server.Port}}/malformed") {
                    ok(_) => io.write_standard_output_line("malformed")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{server.Port}}/set-age") {
                    ok(_) => io.write_standard_output_line("age")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{server.Port}}/set-future") {
                    ok(_) => io.write_standard_output_line("future")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{server.Port}}/set-past") {
                    ok(_) => io.write_standard_output_line("past")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{server.Port}}/check") {
                    ok(_) => io.write_standard_output_line("check")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("set\ncheck\ndelete\ncheck\nmalformed\nage\nfuture\npast\ncheck\n", result.StandardOutput);
            Assert.Equal("session=alive", server.Requests[1].Headers["Cookie"]);
            Assert.False(server.Requests[3].Headers.ContainsKey("Cookie"));
            Assert.False(server.Requests[4].Headers.ContainsKey("Cookie"));
            Assert.Equal("age=1; future=1", server.Requests[8].Headers["Cookie"]);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_script_cookie_header_is_invalid_request_when_the_jar_is_on()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(workspace, _ => LocalHttpResponse.Text(200, "unexpected"));
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port), cookies: JarPolicy);
            var script = Write(workspace, "script-cookie.scs", $$"""
                let request = http.new_request("GET", "https://127.0.0.1:{{server.Port}}/")
                    .with_header(http.header("cookie", crypto.secret_from_bytes("a=b".to_bytes())))
                match http.request(request) {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("invalid_request\n", result.StandardOutput);
            Assert.Equal(0, server.ConnectionCount);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_script_cookie_header_is_allowed_when_the_jar_is_off()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(workspace, _ => LocalHttpResponse.Text(200, "ok"));
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "script-cookie-off.scs", $$"""
                let request = http.new_request("GET", "https://127.0.0.1:{{server.Port}}/")
                    .with_header(http.header("cookie", crypto.secret_from_bytes("a=b".to_bytes())))
                match http.request(request) {
                    ok(response) => io.write_standard_output_line(response.body.to_string()?)
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("ok\n", result.StandardOutput);
            Assert.Equal("a=b", Assert.Single(server.Requests).Headers["Cookie"]);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_script_child_starts_with_an_empty_cookie_jar()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(
            workspace,
            request => request.Path == "/set-cookie"
                ? LocalHttpResponse.Text(200, "set", ("Set-Cookie", "session=alpha; Path=/"))
                : LocalHttpResponse.Text(200, "echo"));
        try
        {
            var policy = Write(workspace, "policy.json", $$"""
                {
                  "schema_version": 2,
                  "filesystem": { "read": ["${workspace}"], "write": [], "execute": [] },
                  "process": { "allow": [] },
                  "environment": { "allow": ["PATH", "HOME", "LANG", "SSL_CERT_FILE"] },
                  "network": {
                    "allow": [{ "host": "127.0.0.1", "port": {{server.Port}} }],
                    "cookies": { "maximum": 8, "maximum_bytes": 4096 }
                  }
                }
                """);
            Write(workspace, "cookie-child.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/echo") {
                    ok(response) => io.write_standard_output_line(response.body.to_string()?)
                    error(failure) => io.write_standard_output_line("child error {failure.kind}")
                }
                """);
            var script = Write(workspace, "cookie-parent.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/set-cookie") {
                    ok(_) => io.write_standard_output_line("set")
                    error(failure) => io.write_standard_output_line("parent error {failure.kind}")
                }
                match http.get("https://127.0.0.1:{{server.Port}}/echo") {
                    ok(_) => io.write_standard_output_line("parent")
                    error(failure) => io.write_standard_output_line("parent error {failure.kind}")
                }
                match process.run(process.request("cookie-child.scs", [])) {
                    ok(result) => io.write_standard_output_line(result.standard_output.trim_whitespace())
                    error(failure) => io.write_standard_output_line("run error {failure.kind}")
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("set\nparent\necho\n", result.StandardOutput);
            Assert.False(server.Requests[0].Headers.ContainsKey("Cookie"));
            Assert.Equal("session=alpha", server.Requests[1].Headers["Cookie"]);
            Assert.False(server.Requests[2].Headers.ContainsKey("Cookie"));
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void The_audit_records_no_cookie_name_or_value()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(
            workspace,
            request => request.Path == "/set"
                ? LocalHttpResponse.Text(200, "set", ("Set-Cookie", "auditsecret=TOPSECRET; Path=/"))
                : LocalHttpResponse.Text(200, "check"));
        try
        {
            var audit = Path.Combine(workspace, "audit.jsonl");
            var policy = WritePolicy(
                workspace,
                Allow("127.0.0.1", server.Port),
                cookies: JarPolicy,
                audit: audit);
            var script = Write(workspace, "audit.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/set") {
                    ok(_) => io.write_standard_output_line("set")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{server.Port}}/check") {
                    ok(_) => io.write_standard_output_line("check")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("set\ncheck\n", result.StandardOutput);
            Assert.Equal("auditsecret=TOPSECRET", server.Requests[1].Headers["Cookie"]);
            var auditText = File.ReadAllText(audit);
            Assert.DoesNotContain("auditsecret", auditText, StringComparison.Ordinal);
            Assert.DoesNotContain("TOPSECRET", auditText, StringComparison.Ordinal);
            Assert.Contains("\"event\":\"http\"", auditText, StringComparison.Ordinal);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }
}
