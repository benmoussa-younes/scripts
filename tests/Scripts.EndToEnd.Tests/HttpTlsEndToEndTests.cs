// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using static Scripts.EndToEnd.Tests.HttpTestFiles;

namespace Scripts.EndToEnd.Tests;

public sealed class HttpTlsEndToEndTests
{
    [Fact]
    public void A_tls_request_trusts_the_local_ca()
    {
        var workspace = CreateWorkspace();
        X509Certificate2? certificate = null;
        try
        {
            certificate = LocalCertificateAuthority.CreateServerCertificate(workspace, out var authorityPath);
            using var server = new LocalHttpServer(
                IPAddress.Loopback,
                _ => LocalHttpResponse.Text(200, "secure"),
                certificate);
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "tls.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/secure") {
                    ok(response) => {
                        io.write_standard_output_line("{response.status}")
                        io.write_standard_output_line(response.body.to_string()?)
                    }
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
            Assert.Equal("200\nsecure\n", result.StandardOutput);
        }
        finally
        {
            certificate?.Dispose();
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_tls_request_without_the_trust_store_allowance_does_not_trust_the_launcher_ca()
    {
        var workspace = CreateWorkspace();
        X509Certificate2? certificate = null;
        try
        {
            certificate = LocalCertificateAuthority.CreateServerCertificate(workspace, out var authorityPath);
            using var server = new LocalHttpServer(
                IPAddress.Loopback,
                _ => LocalHttpResponse.Text(200, "secure"),
                certificate);
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port), allowTrustStore: false);
            var script = Write(workspace, "tls-no-allow.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/secure") {
                    ok(response) => io.write_standard_output_line("{response.status}")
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
            Assert.Equal("tls_failed\n", result.StandardOutput);
        }
        finally
        {
            certificate?.Dispose();
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void An_expired_server_certificate_is_tls_failed()
    {
        var workspace = CreateWorkspace();
        X509Certificate2? certificate = null;
        try
        {
            certificate = LocalCertificateAuthority.CreateExpiredServerCertificate(workspace, out var authorityPath);
            using var server = new LocalHttpServer(
                IPAddress.Loopback,
                _ => LocalHttpResponse.Text(200, "expired"),
                certificate);
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "expired.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/") {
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
            Assert.Equal("tls_failed\n", result.StandardOutput);
        }
        finally
        {
            certificate?.Dispose();
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public async Task A_tls_request_to_a_plain_server_is_tls_failed()
    {
        var workspace = CreateWorkspace();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var plainServer = Task.Run(async () =>
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync();
                await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
                    "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
            }
            catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException)
            {
            }
        });
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", port));
            var script = Write(workspace, "plain-tls.scs", $$"""
                match http.get("https://127.0.0.1:{{port}}/") {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("tls_failed\n", result.StandardOutput);
            await plainServer;
        }
        finally
        {
            listener.Stop();
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_tls_13_floor_rejects_a_tls_12_only_server()
    {
        var workspace = CreateWorkspace();
        X509Certificate2? certificate = null;
        try
        {
            certificate = LocalCertificateAuthority.CreateServerCertificate(workspace, out var authorityPath);
            using var server = new LocalHttpServer(
                IPAddress.Loopback,
                _ => LocalHttpResponse.Text(200, "secure"),
                certificate,
                SslProtocols.Tls12);
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port), minimumTls: "1.3");
            var script = Write(workspace, "tls13.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/secure") {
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
            Assert.Equal("tls_failed\n", result.StandardOutput);
        }
        finally
        {
            certificate?.Dispose();
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_tls_12_floor_accepts_a_tls_12_server()
    {
        var workspace = CreateWorkspace();
        X509Certificate2? certificate = null;
        try
        {
            certificate = LocalCertificateAuthority.CreateServerCertificate(workspace, out var authorityPath);
            using var server = new LocalHttpServer(
                IPAddress.Loopback,
                _ => LocalHttpResponse.Text(200, "secure"),
                certificate,
                SslProtocols.Tls12);
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "tls12.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/secure") {
                    ok(response) => io.write_standard_output_line("{response.status}")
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
            Assert.Equal("200\n", result.StandardOutput);
        }
        finally
        {
            certificate?.Dispose();
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void The_proxy_environment_variable_is_ignored()
    {
        var workspace = CreateWorkspace();
        X509Certificate2? certificate = null;
        try
        {
            certificate = LocalCertificateAuthority.CreateServerCertificate(workspace, out var authorityPath);
            using var server = new LocalHttpServer(
                IPAddress.Loopback,
                _ => LocalHttpResponse.Text(200, "direct"),
                certificate);
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "proxy.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/") {
                    ok(response) => io.write_standard_output_line(response.body.to_string()?)
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.RunWithEnvironment(
                new Dictionary<string, string>
                {
                    ["HTTP_PROXY"] = "http://127.0.0.1:1",
                    ["SSL_CERT_FILE"] = authorityPath,
                },
                "run",
                "--no-warnings",
                "--profile",
                policy,
                script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("direct\n", result.StandardOutput);
            Assert.Single(server.Requests);
        }
        finally
        {
            certificate?.Dispose();
            DeleteWorkspace(workspace);
        }
    }
}
