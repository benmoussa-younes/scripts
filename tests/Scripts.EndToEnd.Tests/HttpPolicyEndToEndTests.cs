// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using static Scripts.EndToEnd.Tests.HttpTestFiles;

namespace Scripts.EndToEnd.Tests;

public sealed class HttpPolicyEndToEndTests
{
    [Fact]
    public void Https_get_returns_status_headers_and_body()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(
            workspace,
            _ => LocalHttpResponse.Text(200, "hello", ("X-Test", "yes")));
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "get.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/hello") {
                    ok(response) => {
                        io.write_standard_output_line("{response.status}")
                        io.write_standard_output_line(response.body.to_string()?)
                        io.write_standard_output_line(response.headers["X-Test"])
                    }
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("200\nhello\nyes\n", result.StandardOutput);
            var request = Assert.Single(server.Requests);
            Assert.Equal("GET", request.Method);
            Assert.Equal("/hello", request.Path);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_secret_header_is_sent_but_never_audited_or_printed()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(workspace, _ => LocalHttpResponse.Text(200, "ok"));
        try
        {
            var audit = Path.Combine(workspace, "audit.jsonl");
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port), audit: audit);
            var script = Write(workspace, "post.scs", $$"""
                let marker = crypto.secret_from_bytes("MARKER-123".to_bytes())
                let request = http.new_request("POST", "https://127.0.0.1:{{server.Port}}/submit")
                    .with_body("payload".to_bytes())
                    .with_header(http.header("x-marker", marker))
                match http.request(request) {
                    ok(response) => io.write_standard_output_line("{response.status}")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("200\n", result.StandardOutput);
            var request = Assert.Single(server.Requests);
            Assert.Equal("POST", request.Method);
            Assert.Equal("payload", Encoding.UTF8.GetString(request.Body));
            Assert.Equal("MARKER-123", request.Headers["x-marker"]);

            var auditText = File.ReadAllText(audit);
            Assert.Contains("\"event\":\"http\"", auditText);
            Assert.Contains("\"method\":\"POST\"", auditText);
            Assert.Contains("\"status\":200", auditText);
            Assert.DoesNotContain("MARKER-123", auditText);
            Assert.DoesNotContain("http://", auditText);
            Assert.DoesNotContain("MARKER-123", result.StandardOutput);
            Assert.DoesNotContain("MARKER-123", result.StandardError);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_request_without_a_profile_is_denied_before_any_connection()
    {
        using var server = new LocalHttpServer(IPAddress.Loopback, _ => LocalHttpResponse.Text(200, "unexpected"));
        var workspace = CreateWorkspace();
        try
        {
            var script = Write(workspace, "no-profile.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/") {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.Run("run", "--no-warnings", script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("network_denied\n", result.StandardOutput);
            Assert.Equal(0, server.ConnectionCount);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_port_outside_the_allowlist_is_denied_before_connect()
    {
        using var allowed = new LocalHttpServer(IPAddress.Loopback, _ => LocalHttpResponse.Text(200, "allowed"));
        using var denied = new LocalHttpServer(IPAddress.Loopback, _ => LocalHttpResponse.Text(200, "denied"));
        var workspace = CreateWorkspace();
        try
        {
            var audit = Path.Combine(workspace, "audit.jsonl");
            var policy = WritePolicy(workspace, Allow("127.0.0.1", allowed.Port), audit: audit);
            var script = Write(workspace, "wrong-port.scs", $$"""
                match http.get("https://127.0.0.1:{{denied.Port}}/") {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("network_denied\n", result.StandardOutput);
            Assert.Equal(0, denied.ConnectionCount);
            var auditText = File.ReadAllText(audit);
            Assert.Contains("\"decision\":\"deny\"", auditText);
            Assert.Contains($"\"port\":{denied.Port}", auditText);
            Assert.DoesNotContain("http://", auditText);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_host_name_resolving_to_loopback_is_refused_at_policy_load()
    {
        using var server = new LocalHttpServer(IPAddress.Loopback, _ => LocalHttpResponse.Text(200, "unexpected"));
        var workspace = CreateWorkspace();
        try
        {
            var policy = WritePolicy(workspace, Allow("localhost", server.Port));
            var script = Write(workspace, "ssrf.scs", $$"""
                match http.get("https://localhost:{{server.Port}}/") {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(253, result.ExitCode);
            Assert.Contains("SCRIPTS-RUNTIME-0023", result.StandardError);
            Assert.Contains("not a public address", result.StandardError);
            Assert.Equal(0, server.ConnectionCount);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_same_host_redirect_is_followed_and_the_final_url_is_reported()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(
            workspace,
            request => request.Path == "/start"
                ? LocalHttpResponse.Redirect("/final")
                : LocalHttpResponse.Text(200, "done"));
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "redirect.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/start") {
                    ok(response) => {
                        io.write_standard_output_line("{response.status}")
                        io.write_standard_output_line(response.body.to_string()?)
                        io.write_standard_output_line(response.url)
                    }
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal($"200\ndone\nhttps://127.0.0.1:{server.Port}/final\n", result.StandardOutput);
            Assert.Equal(["/start", "/final"], server.Requests.Select(request => request.Path));
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_cross_host_redirect_is_refused_by_default()
    {
        var workspace = CreateWorkspace();
        using var second = new LocalHttpServer(IPAddress.Parse("127.0.0.2"), _ => LocalHttpResponse.Text(200, "second"));
        using var first = CreateTlsServer(
            workspace,
            _ => LocalHttpResponse.Redirect($"https://127.0.0.2:{second.Port}/final"));
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", first.Port) + "," + Allow("127.0.0.2", second.Port));
            var script = Write(workspace, "cross.scs", $$"""
                match http.get("https://127.0.0.1:{{first.Port}}/start") {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("redirect_refused\n", result.StandardOutput);
            Assert.Equal(0, second.ConnectionCount);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_cross_host_redirect_opted_in_drops_secret_headers()
    {
        var workspace = CreateWorkspace();
        var certificate = LocalCertificateAuthority.CreateServerCertificate(workspace, out _);
        using var second = new LocalHttpServer(
            IPAddress.Parse("127.0.0.2"),
            _ => LocalHttpResponse.Text(200, "second"),
            certificate);
        using var first = new LocalHttpServer(
            IPAddress.Loopback,
            _ => LocalHttpResponse.Redirect($"https://127.0.0.2:{second.Port}/final"),
            certificate);
        try
        {
            var policy = WritePolicy(
                workspace,
                Allow("127.0.0.1", first.Port) + "," + Allow("127.0.0.2", second.Port),
                crossHost: true);
            var script = Write(workspace, "cross-opt-in.scs", $$"""
                let marker = crypto.secret_from_bytes("MARKER-456".to_bytes())
                let request = http.new_request("GET", "https://127.0.0.1:{{first.Port}}/start")
                    .with_header(http.header("x-marker", marker))
                match http.request(request) {
                    ok(response) => io.write_standard_output_line(response.body.to_string()?)
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("second\n", result.StandardOutput);
            Assert.Equal("MARKER-456", Assert.Single(first.Requests).Headers["x-marker"]);
            Assert.False(Assert.Single(second.Requests).Headers.ContainsKey("x-marker"));
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void An_https_redirect_to_http_is_refused_and_the_secret_stays_on_tls()
    {
        var workspace = CreateWorkspace();
        X509Certificate2? certificate = null;
        try
        {
            certificate = LocalCertificateAuthority.CreateServerCertificate(workspace, out var authorityPath);
            using var plain = new LocalHttpServer(IPAddress.Loopback, _ => LocalHttpResponse.Text(200, "plain"));
            using var secure = new LocalHttpServer(
                IPAddress.Loopback,
                _ => LocalHttpResponse.Redirect($"http://127.0.0.1:{plain.Port}/final"),
                certificate);
            var policy = WritePolicy(
                workspace,
                Allow("127.0.0.1", secure.Port) + "," + Allow("127.0.0.1", plain.Port));
            var script = Write(workspace, "downgrade.scs", $$"""
                let marker = crypto.secret_from_bytes("MARKER-789".to_bytes())
                let request = http.new_request("GET", "https://127.0.0.1:{{secure.Port}}/start")
                    .with_header(http.header("x-marker", marker))
                match http.request(request) {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.RunWithEnvironment(
                new Dictionary<string, string> { ["SSL_CERT_FILE"] = authorityPath },
                "run",
                "--no-warnings",
                "--profile",
                policy,
                script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("redirect_refused\n", result.StandardOutput);
            Assert.Equal("MARKER-789", Assert.Single(secure.Requests).Headers["x-marker"]);
            Assert.Equal(0, plain.ConnectionCount);
        }
        finally
        {
            certificate?.Dispose();
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_same_host_https_port_change_drops_secret_headers()
    {
        var workspace = CreateWorkspace();
        X509Certificate2? certificate = null;
        try
        {
            certificate = LocalCertificateAuthority.CreateServerCertificate(workspace, out var authorityPath);
            using var second = new LocalHttpServer(IPAddress.Loopback, _ => LocalHttpResponse.Text(200, "second"), certificate);
            using var first = new LocalHttpServer(
                IPAddress.Loopback,
                _ => LocalHttpResponse.Redirect($"https://127.0.0.1:{second.Port}/final"),
                certificate);
            var policy = WritePolicy(
                workspace,
                Allow("127.0.0.1", first.Port) + "," + Allow("127.0.0.1", second.Port));
            var script = Write(workspace, "port-change.scs", $$"""
                let marker = crypto.secret_from_bytes("MARKER-321".to_bytes())
                let request = http.new_request("GET", "https://127.0.0.1:{{first.Port}}/start")
                    .with_header(http.header("x-marker", marker))
                match http.request(request) {
                    ok(response) => io.write_standard_output_line(response.body.to_string()?)
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.RunWithEnvironment(
                new Dictionary<string, string> { ["SSL_CERT_FILE"] = authorityPath },
                "run",
                "--no-warnings",
                "--profile",
                policy,
                script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("second\n", result.StandardOutput);
            Assert.Equal("MARKER-321", Assert.Single(first.Requests).Headers["x-marker"]);
            Assert.False(Assert.Single(second.Requests).Headers.ContainsKey("x-marker"));
        }
        finally
        {
            certificate?.Dispose();
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_303_post_drops_a_script_content_type_header_with_the_body()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(
            workspace,
            request => request.Path == "/start"
                ? new LocalHttpResponse(303, [("Location", "/final")], Array.Empty<byte>())
                : LocalHttpResponse.Text(200, "done"));
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "content-type-redirect.scs", $$"""
                let request = http.new_request("POST", "https://127.0.0.1:{{server.Port}}/start")
                    .with_body("payload".to_bytes())
                    .with_header(http.header("content-type", crypto.secret_from_bytes("text/plain".to_bytes())))
                    .with_header(http.header("content-md5", crypto.secret_from_bytes("x".to_bytes())))
                    .with_header(http.header("content-language", crypto.secret_from_bytes("en".to_bytes())))
                    .with_header(http.header("content-disposition", crypto.secret_from_bytes("inline".to_bytes())))
                match http.request(request) {
                    ok(response) => io.write_standard_output_line("{response.status} {response.body.to_string()?}")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("200 done\n", result.StandardOutput);
            Assert.Equal(["/start", "/final"], server.Requests.Select(request => request.Path));
            Assert.False(server.Requests[1].Headers.ContainsKey("Content-Type"));
            Assert.False(server.Requests[1].Headers.ContainsKey("Content-MD5"));
            Assert.False(server.Requests[1].Headers.ContainsKey("Content-Language"));
            Assert.False(server.Requests[1].Headers.ContainsKey("Content-Disposition"));
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_body_bearing_redirect_across_ports_is_refused()
    {
        var workspace = CreateWorkspace();
        X509Certificate2? certificate = null;
        try
        {
            certificate = LocalCertificateAuthority.CreateServerCertificate(workspace, out var authorityPath);
            using var second = new LocalHttpServer(IPAddress.Loopback, _ => LocalHttpResponse.Text(200, "second"), certificate);
            using var first = new LocalHttpServer(
                IPAddress.Loopback,
                _ => new LocalHttpResponse(
                    307,
                    [("Location", $"https://127.0.0.1:{second.Port}/target")],
                    Array.Empty<byte>()),
                certificate);
            var policy = WritePolicy(
                workspace,
                Allow("127.0.0.1", first.Port) + "," + Allow("127.0.0.1", second.Port));
            var script = Write(workspace, "port-body.scs", $$"""
                let request = http.new_request("POST", "https://127.0.0.1:{{first.Port}}/start")
                    .with_body("SECRET-BODY".to_bytes())
                match http.request(request) {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.RunWithEnvironment(
                new Dictionary<string, string> { ["SSL_CERT_FILE"] = authorityPath },
                "run",
                "--no-warnings",
                "--profile",
                policy,
                script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("redirect_refused\n", result.StandardOutput);
            Assert.Equal(0, second.ConnectionCount);
            Assert.Equal("SECRET-BODY", Encoding.UTF8.GetString(Assert.Single(first.Requests).Body));
        }
        finally
        {
            certificate?.Dispose();
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_script_cannot_set_the_host_header()
    {
        using var server = new LocalHttpServer(IPAddress.Loopback, _ => LocalHttpResponse.Text(200, "unexpected"));
        var workspace = CreateWorkspace();
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "host.scs", $$"""
                let request = http.new_request("GET", "https://127.0.0.1:{{server.Port}}/echo")
                    .with_header(http.header("Host", crypto.secret_from_bytes("evil.example".to_bytes())))
                match http.request(request) {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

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
    public void A_control_character_in_a_header_value_is_invalid_request()
    {
        using var server = new LocalHttpServer(IPAddress.Loopback, _ => LocalHttpResponse.Text(200, "unexpected"));
        var workspace = CreateWorkspace();
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "control.scs", $$"""
                let request = http.new_request("GET", "https://127.0.0.1:{{server.Port}}/echo")
                    .with_header(http.header("x-test", crypto.secret_from_bytes("a\u{1}b".to_bytes())))
                match http.request(request) {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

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
    public void A_plain_http_url_is_invalid_url_without_touching_the_network()
    {
        using var server = new LocalHttpServer(IPAddress.Loopback, _ => LocalHttpResponse.Text(200, "unexpected"));
        var workspace = CreateWorkspace();
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "plain.scs", $$"""
                match http.get("http://127.0.0.1:{{server.Port}}/") {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("invalid_url\n", result.StandardOutput);
            Assert.Equal(0, server.ConnectionCount);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_non_ascii_header_value_is_invalid_request()
    {
        using var server = new LocalHttpServer(IPAddress.Loopback, _ => LocalHttpResponse.Text(200, "unexpected"));
        var workspace = CreateWorkspace();
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "unicode.scs", $$"""
                let request = http.new_request("GET", "https://127.0.0.1:{{server.Port}}/echo")
                    .with_header(http.header("x-test", crypto.secret_from_bytes("café".to_bytes())))
                match http.request(request) {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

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
    public void The_connect_method_is_invalid_request()
    {
        using var server = new LocalHttpServer(IPAddress.Loopback, _ => LocalHttpResponse.Text(200, "unexpected"));
        var workspace = CreateWorkspace();
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "connect.scs", $$"""
                let request = http.new_request("CONNECT", "https://127.0.0.1:{{server.Port}}/")
                match http.request(request) {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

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
    public void The_convenience_actions_send_the_expected_method_and_body()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(workspace, _ => LocalHttpResponse.Text(200, "ok"));
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "actions.scs", $$"""
                let results = [
                    http.get("https://127.0.0.1:{{server.Port}}/get"),
                    http.post("https://127.0.0.1:{{server.Port}}/post", "post".to_bytes()),
                    http.put("https://127.0.0.1:{{server.Port}}/put", "put".to_bytes()),
                    http.patch("https://127.0.0.1:{{server.Port}}/patch", "patch".to_bytes()),
                    http.delete("https://127.0.0.1:{{server.Port}}/delete"),
                    http.head("https://127.0.0.1:{{server.Port}}/head"),
                    http.options("https://127.0.0.1:{{server.Port}}/options"),
                ]
                for result in results {
                    match result {
                        ok(response) => io.write_standard_output_line("{response.status}")
                        error(failure) => io.write_standard_output_line(failure.kind)
                    }
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal(string.Concat(Enumerable.Repeat("200\n", 7)), result.StandardOutput);
            var requests = server.Requests;
            Assert.Equal(["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS"], requests.Select(request => request.Method));
            Assert.Equal("post", Encoding.UTF8.GetString(requests[1].Body));
            Assert.Equal("put", Encoding.UTF8.GetString(requests[2].Body));
            Assert.Equal("patch", Encoding.UTF8.GetString(requests[3].Body));
            Assert.Empty(requests[4].Body);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Non_success_statuses_are_values_not_errors()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(
            workspace,
            request => request.Path switch
            {
                "/missing" => LocalHttpResponse.Text(404, "missing"),
                "/error" => LocalHttpResponse.Text(500, "boom"),
                _ => LocalHttpResponse.Text(200, "ok"),
            });
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "statuses.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/missing") {
                    ok(response) => match response.body.to_string() {
                        ok(text) => {
                            io.write_standard_output_line("{response.status}")
                            io.write_standard_output_line(text)
                        }
                        error(failure) => io.write_standard_output_line(failure.kind)
                    }
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{server.Port}}/error") {
                    ok(response) => match response.body.to_string() {
                        ok(text) => {
                            io.write_standard_output_line("{response.status}")
                            io.write_standard_output_line(text)
                        }
                        error(failure) => io.write_standard_output_line(failure.kind)
                    }
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("404\nmissing\n500\nboom\n", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_204_response_has_an_empty_body()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(workspace, _ => new LocalHttpResponse(204, [], []));
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "status-204.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/") {
                    ok(response) => io.write_standard_output_line("{response.status} {response.body.length()}")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("204 0\n", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Informational_responses_are_consumed_and_the_final_status_is_returned()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(
            workspace,
            _ => LocalHttpResponse.Text(200, "final") with { InformationalStatuses = [100, 103] });
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "informational.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/") {
                    ok(response) => io.write_standard_output_line("{response.status} {response.body.to_string()?}")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("200 final\n", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_302_without_location_is_returned_as_ok()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(workspace, _ => new LocalHttpResponse(302, [], []));
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "status-302.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/") {
                    ok(response) => io.write_standard_output_line("{response.status} {response.body.length()}")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("302 0\n", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_101_response_is_returned_with_an_empty_body()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(workspace, _ => new LocalHttpResponse(101, [], []));
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "status-101.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/") {
                    ok(response) => io.write_standard_output_line("{response.status} {response.body.length()}")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("101 0\n", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_303_turns_post_into_get_and_307_and_308_preserve_it()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(
            workspace,
            request => request.Path switch
            {
                "/303" => new LocalHttpResponse(303, [("Location", "/final")], []),
                "/307" => new LocalHttpResponse(307, [("Location", "/final")], []),
                "/308" => new LocalHttpResponse(308, [("Location", "/final")], []),
                _ => LocalHttpResponse.Text(200, $"{request.Method}:{Encoding.UTF8.GetString(request.Body)}"),
            });
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "redirect-methods.scs", $$"""
                let paths = ["/303", "/307", "/308"]
                for path in paths {
                    match http.post("https://127.0.0.1:{{server.Port}}{path}", "payload".to_bytes()) {
                        ok(response) => match response.body.to_string() {
                            ok(text) => io.write_standard_output_line(text)
                            error(failure) => io.write_standard_output_line(failure.kind)
                        }
                        error(failure) => io.write_standard_output_line(failure.kind)
                    }
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("GET:\nPOST:payload\nPOST:payload\n", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void The_redirect_limit_is_enforced()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(
            workspace,
            request => request.Path switch
            {
                "/a" => LocalHttpResponse.Redirect("/b"),
                "/b" => LocalHttpResponse.Redirect("/c"),
                _ => LocalHttpResponse.Text(200, "c"),
            });
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port), redirects: 1);
            var script = Write(workspace, "redirect-limit.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/a") {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("redirect_refused\n", result.StandardOutput);
            Assert.Equal(["/a", "/b"], server.Requests.Select(request => request.Path));
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void The_response_body_limit_is_enforced()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(workspace, _ => LocalHttpResponse.Text(200, new string('x', 32)));
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port), bodyLimit: 16);
            var script = Write(workspace, "body-limit.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/") {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("body_too_large\n", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void The_request_body_limit_is_enforced_before_any_connection()
    {
        using var server = new LocalHttpServer(IPAddress.Loopback, _ => LocalHttpResponse.Text(200, "unexpected"));
        var workspace = CreateWorkspace();
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "request-limit.scs", $$"""
                let body = "x".repeat(1048577)?
                match http.post("https://127.0.0.1:{{server.Port}}/", body.to_bytes()) {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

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
    public void The_total_timeout_is_enforced()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(
            workspace,
            _ => LocalHttpResponse.Text(200, "late") with { Delay = TimeSpan.FromSeconds(2) });
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port), totalMs: 200);
            var script = Write(workspace, "timeout.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/") {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("timeout\n", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_slow_response_body_is_a_timeout()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(
            workspace,
            _ => LocalHttpResponse.Text(200, "late") with { BodyDelay = TimeSpan.FromSeconds(2) });
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port), totalMs: 200);
            var script = Write(workspace, "slow-body.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/") {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("timeout\n", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Url_userinfo_is_stripped_from_the_final_url()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(workspace, _ => LocalHttpResponse.Text(200, "ok"));
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "userinfo.scs", $$"""
                match http.get("https://user:password@127.0.0.1:{{server.Port}}/echo") {
                    ok(response) => io.write_standard_output_line(response.url)
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.DoesNotContain("user", result.StandardOutput, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("password", result.StandardOutput, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("/echo", Assert.Single(server.Requests).Path);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void An_invalid_url_is_typed_without_touching_the_network()
    {
        using var server = new LocalHttpServer(IPAddress.Loopback, _ => LocalHttpResponse.Text(200, "unexpected"));
        var workspace = CreateWorkspace();
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "invalid-url.scs", $$"""
                match http.get("ftp://127.0.0.1:{{server.Port}}/") {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("invalid_url\n", result.StandardOutput);
            Assert.Equal(0, server.ConnectionCount);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public async Task A_connection_closed_after_the_handshake_is_response_failed()
    {
        var workspace = CreateWorkspace();
        var certificate = LocalCertificateAuthority.CreateServerCertificate(workspace, out var authorityPath);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var close = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync();
                }
                catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
                {
                    break;
                }

                using (client)
                {
                    try
                    {
                        await using var stream = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
                        await stream.AuthenticateAsServerAsync(
                            certificate,
                            clientCertificateRequired: false,
                            SslProtocols.Tls12 | SslProtocols.Tls13,
                            checkCertificateRevocation: false);
                    }
                    catch (Exception exception) when (exception is IOException or AuthenticationException or SocketException)
                    {
                    }
                }
            }
        });
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", port));
            var script = Write(workspace, "closed.scs", $$"""
                match http.get("https://127.0.0.1:{{port}}/") {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.RunWithEnvironment(
                new Dictionary<string, string> { ["SSL_CERT_FILE"] = authorityPath },
                "run",
                "--no-warnings",
                "--profile",
                policy,
                script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("response_failed\n", result.StandardOutput);
        }
        finally
        {
            listener.Stop();
            await close;
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Check_effects_reports_the_network_effect()
    {
        var workspace = CreateWorkspace();
        try
        {
            var script = Write(workspace, "effects.scs", """
                match http.get("https://example.com") {
                    ok(response) => io.write_standard_output_line("{response.status}")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.Run("check", "--effects", script);

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("\"network\"", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }
}
