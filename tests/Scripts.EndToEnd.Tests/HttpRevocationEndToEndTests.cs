// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Net;
using static Scripts.EndToEnd.Tests.HttpTestFiles;

namespace Scripts.EndToEnd.Tests;

public sealed class HttpRevocationEndToEndTests
{
    [Fact]
    public void A_revoked_certificate_is_tls_failed_and_the_request_is_not_sent()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServerWithCrl(workspace, revokeServer: true, _ => LocalHttpResponse.Text(200, "unexpected"));
        try
        {
            var policy = WritePolicy(
                workspace,
                Allow("127.0.0.1", server.Port),
                revocation: "offline",
                crls: ["${workspace}/ca.crl"],
                revocationRequired: true);
            var script = Write(workspace, "revoked.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/") {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("tls_failed\n", result.StandardOutput);
            Assert.Empty(server.Requests);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_revoked_intermediate_is_tls_failed()
    {
        var workspace = CreateWorkspace();
        var chain = LocalCertificateAuthority.CreateServerCertificateWithRevokedIntermediate(workspace);
        try
        {
            using var server = new LocalHttpServer(
                IPAddress.Loopback,
                _ => LocalHttpResponse.Text(200, "unexpected"),
                chain.Leaf,
                intermediates: chain.Intermediates);
            var policy = WritePolicy(
                workspace,
                Allow("127.0.0.1", server.Port),
                revocation: "offline",
                crls: [chain.CrlPath]);
            var script = Write(workspace, "revoked-intermediate.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/") {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("tls_failed\n", result.StandardOutput);
            Assert.Empty(server.Requests);
        }
        finally
        {
            chain.Leaf.Dispose();
            foreach (var intermediate in chain.Intermediates)
            {
                intermediate.Dispose();
            }

            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_good_certificate_with_a_valid_crl_is_ok()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServerWithCrl(workspace, revokeServer: false, _ => LocalHttpResponse.Text(200, "ok"));
        try
        {
            var policy = WritePolicy(
                workspace,
                Allow("127.0.0.1", server.Port),
                revocation: "offline",
                crls: ["${workspace}/ca.crl"],
                revocationRequired: true);
            var script = Write(workspace, "good.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/") {
                    ok(response) => io.write_standard_output_line("{response.status}")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("200\n", result.StandardOutput);
            Assert.Single(server.Requests);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Revocation_required_without_a_crl_is_refused_at_policy_load()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(workspace, _ => LocalHttpResponse.Text(200, "unexpected"));
        try
        {
            var policy = WritePolicy(
                workspace,
                Allow("127.0.0.1", server.Port),
                revocation: "offline",
                revocationRequired: true);
            var script = Write(workspace, "no-crl.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/") {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(253, result.ExitCode);
            Assert.Contains("SCRIPTS-RUNTIME-0023", result.StandardError);
            Assert.Equal(0, server.ConnectionCount);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_crl_outside_the_read_roots_is_refused_at_policy_load()
    {
        var workspace = CreateWorkspace();
        var outside = CreateWorkspace();
        using var server = CreateTlsServerWithCrl(workspace, revokeServer: false, _ => LocalHttpResponse.Text(200, "unexpected"));
        try
        {
            var outsideCrl = Path.Combine(outside, "ca.crl");
            File.Copy(Path.Combine(workspace, "ca.crl"), outsideCrl);
            var policy = WritePolicy(
                workspace,
                Allow("127.0.0.1", server.Port),
                revocation: "offline",
                crls: [outsideCrl],
                revocationRequired: true);
            var script = Write(workspace, "outside.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/") {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(253, result.ExitCode);
            Assert.Contains("outside the policy read roots", result.StandardError);
            Assert.Equal(0, server.ConnectionCount);
        }
        finally
        {
            DeleteWorkspace(outside);
            DeleteWorkspace(workspace);
        }
    }
}
