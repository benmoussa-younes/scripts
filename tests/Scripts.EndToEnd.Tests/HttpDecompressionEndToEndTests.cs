// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO.Compression;
using System.Net;
using System.Text;
using static Scripts.EndToEnd.Tests.HttpTestFiles;

namespace Scripts.EndToEnd.Tests;

public sealed class HttpDecompressionEndToEndTests
{
    private static readonly byte[] BombSource = new byte[64 * 1024 * 1024];

    [Fact]
    public void Gzip_deflate_and_brotli_are_decoded_by_default_and_their_headers_removed()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(
            workspace,
            request => new LocalHttpResponse(
                200,
                [("Content-Encoding", request.Path[1..])],
                Compress("hello", request.Path[1..])));
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "encodings.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/gzip") {
                    ok(response) => {
                        io.write_standard_output_line("{response.status}")
                        io.write_standard_output_line(response.body.to_string()?)
                        let has_encoding = response.headers.contains_key("Content-Encoding")
                        let has_length = response.headers.contains_key("Content-Length")
                        io.write_standard_output_line("{has_encoding}")
                        io.write_standard_output_line("{has_length}")
                    }
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{server.Port}}/deflate") {
                    ok(response) => {
                        io.write_standard_output_line("{response.status}")
                        io.write_standard_output_line(response.body.to_string()?)
                        let has_encoding = response.headers.contains_key("Content-Encoding")
                        let has_length = response.headers.contains_key("Content-Length")
                        io.write_standard_output_line("{has_encoding}")
                        io.write_standard_output_line("{has_length}")
                    }
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{server.Port}}/br") {
                    ok(response) => {
                        io.write_standard_output_line("{response.status}")
                        io.write_standard_output_line(response.body.to_string()?)
                        let has_encoding = response.headers.contains_key("Content-Encoding")
                        let has_length = response.headers.contains_key("Content-Length")
                        io.write_standard_output_line("{has_encoding}")
                        io.write_standard_output_line("{has_length}")
                    }
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("200\nhello\nfalse\nfalse\n200\nhello\nfalse\nfalse\n200\nhello\nfalse\nfalse\n", result.StandardOutput);
            Assert.All(server.Requests, request =>
            {
                var accept = request.Headers["Accept-Encoding"];
                Assert.Contains("gzip", accept, StringComparison.Ordinal);
                Assert.Contains("deflate", accept, StringComparison.Ordinal);
                Assert.Contains("br", accept, StringComparison.Ordinal);
            });
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_gzip_bomb_hits_the_decompressed_body_limit()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(
            workspace,
            _ => new LocalHttpResponse(200, [("Content-Encoding", "gzip")], Compress(BombSource, "gzip")));
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port), bodyLimit: 1024 * 1024);
            var script = Write(workspace, "gzip-bomb.scs", $$"""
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
    public void A_brotli_bomb_hits_the_decompressed_body_limit()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(
            workspace,
            _ => new LocalHttpResponse(200, [("Content-Encoding", "br")], Compress(BombSource, "br")));
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port), bodyLimit: 1024 * 1024);
            var script = Write(workspace, "brotli-bomb.scs", $$"""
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
    public void The_policy_can_disable_decompression_and_return_the_raw_bytes()
    {
        var workspace = CreateWorkspace();
        var compressed = Compress("hello", "gzip");
        using var server = CreateTlsServer(
            workspace,
            _ => new LocalHttpResponse(200, [("Content-Encoding", "gzip")], compressed));
        try
        {
            var policy = WritePolicy(
                workspace,
                Allow("127.0.0.1", server.Port),
                decompression: "false");
            var script = Write(workspace, "policy-off.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/") {
                    ok(response) => {
                        io.write_standard_output_line("{response.body.length()}")
                        let has_encoding = response.headers.contains_key("Content-Encoding")
                        let has_length = response.headers.contains_key("Content-Length")
                        io.write_standard_output_line("{has_encoding}")
                        io.write_standard_output_line("{has_length}")
                    }
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal($"{compressed.Length}\ntrue\ntrue\n", result.StandardOutput);
            Assert.False(server.Requests[0].Headers.ContainsKey("Accept-Encoding"));
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Without_decompression_returns_the_raw_bytes_for_one_request()
    {
        var workspace = CreateWorkspace();
        var compressed = Compress("hello", "gzip");
        using var server = CreateTlsServer(
            workspace,
            _ => new LocalHttpResponse(200, [("Content-Encoding", "gzip")], compressed));
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "request-off.scs", $$"""
                let request = http.new_request("GET", "https://127.0.0.1:{{server.Port}}/").without_decompression()
                match http.request(request) {
                    ok(response) => {
                        io.write_standard_output_line("{response.body.length()}")
                        let has_encoding = response.headers.contains_key("Content-Encoding")
                        let has_length = response.headers.contains_key("Content-Length")
                        io.write_standard_output_line("{has_encoding}")
                        io.write_standard_output_line("{has_length}")
                    }
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal($"{compressed.Length}\ntrue\ntrue\n", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Without_decompression_allows_a_script_accept_encoding_while_the_policy_is_on()
    {
        var workspace = CreateWorkspace();
        var compressed = Compress("hello", "gzip");
        using var server = CreateTlsServer(
            workspace,
            _ => new LocalHttpResponse(200, [("Content-Encoding", "gzip")], compressed));
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "request-off-accept.scs", $$"""
                let request = http.new_request("GET", "https://127.0.0.1:{{server.Port}}/")
                    .without_decompression()
                    .with_header(http.header("accept-encoding", crypto.secret_from_bytes("gzip".to_bytes())))
                match http.request(request) {
                    ok(response) => {
                        io.write_standard_output_line("{response.status}")
                        io.write_standard_output_line("{response.body.length()}")
                    }
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal($"200\n{compressed.Length}\n", result.StandardOutput);
            Assert.Equal("gzip", server.Requests[0].Headers["Accept-Encoding"]);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_script_accept_encoding_header_is_invalid_request_while_decompression_is_on()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(workspace, _ => LocalHttpResponse.Text(200, "unexpected"));
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "accept-encoding-on.scs", $$"""
                let request = http.new_request("GET", "https://127.0.0.1:{{server.Port}}/")
                    .with_header(http.header("accept-encoding", crypto.secret_from_bytes("gzip".to_bytes())))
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
    public void A_script_accept_encoding_header_is_allowed_when_the_policy_disables_decoding()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(
            workspace,
            _ => new LocalHttpResponse(200, [("Content-Encoding", "gzip")], Compress("hello", "gzip")));
        try
        {
            var policy = WritePolicy(
                workspace,
                Allow("127.0.0.1", server.Port),
                decompression: "false");
            var script = Write(workspace, "accept-encoding-off.scs", $$"""
                let request = http.new_request("GET", "https://127.0.0.1:{{server.Port}}/")
                    .with_header(http.header("accept-encoding", crypto.secret_from_bytes("gzip".to_bytes())))
                match http.request(request) {
                    ok(response) => io.write_standard_output_line("{response.status}")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("200\n", result.StandardOutput);
            Assert.Equal("gzip", server.Requests[0].Headers["Accept-Encoding"]);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_stacked_or_unknown_content_encoding_is_response_failed()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(
            workspace,
            request => request.Path == "/stacked"
                ? new LocalHttpResponse(200, [("Content-Encoding", "gzip, br")], Compress("payload", "br"))
                : new LocalHttpResponse(200, [("Content-Encoding", "zstd")], Encoding.UTF8.GetBytes("payload")));
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "stacked.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/stacked") {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{server.Port}}/unknown") {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("response_failed\nresponse_failed\n", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_malformed_content_encoding_is_response_failed()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(
            workspace,
            _ => new LocalHttpResponse(200, [("Content-Encoding", "gzip,")], Encoding.UTF8.GetBytes("payload")));
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "malformed-encoding.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/") {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("response_failed\n", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Head_and_not_modified_with_a_content_encoding_keep_their_empty_body()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(
            workspace,
            request => request.Path == "/head-encoded"
                ? new LocalHttpResponse(200, [("Content-Encoding", "gzip")], Compress("", "gzip"))
                : new LocalHttpResponse(304, [("Content-Encoding", "gzip")], Array.Empty<byte>()));
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "head-encoded.scs", $$"""
                match http.head("https://127.0.0.1:{{server.Port}}/head-encoded") {
                    ok(response) => {
                        io.write_standard_output_line("{response.status}")
                        io.write_standard_output_line("{response.body.length()}")
                    }
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{server.Port}}/not-modified-encoded") {
                    ok(response) => {
                        io.write_standard_output_line("{response.status}")
                        io.write_standard_output_line("{response.body.length()}")
                    }
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("200\n0\n304\n0\n", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_single_enabled_encoding_is_the_only_one_negotiated()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(
            workspace,
            _ => new LocalHttpResponse(200, [("Content-Encoding", "gzip")], Compress("hello", "gzip")));
        try
        {
            var policy = WritePolicy(
                workspace,
                Allow("127.0.0.1", server.Port),
                decompression: """{"enabled": true, "encodings": ["gzip"]}""");
            var script = Write(workspace, "subset.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/") {
                    ok(response) => io.write_standard_output_line(response.body.to_string()?)
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("hello\n", result.StandardOutput);
            Assert.Equal("gzip", server.Requests[0].Headers["Accept-Encoding"]);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void An_encoding_outside_the_policy_subset_is_response_failed()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(
            workspace,
            _ => new LocalHttpResponse(200, [("Content-Encoding", "br")], Compress("hello", "br")));
        try
        {
            var policy = WritePolicy(
                workspace,
                Allow("127.0.0.1", server.Port),
                decompression: """{"enabled": true, "encodings": ["gzip"]}""");
            var script = Write(workspace, "subset-mismatch.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/") {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("response_failed\n", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Head_no_content_and_not_modified_keep_their_empty_body()
    {
        var workspace = CreateWorkspace();
        using var server = CreateTlsServer(
            workspace,
            request => request.Path switch
            {
                "/head" => LocalHttpResponse.Text(200, ""),
                "/no-content" => LocalHttpResponse.Text(204, ""),
                _ => LocalHttpResponse.Text(304, ""),
            });
        try
        {
            var policy = WritePolicy(workspace, Allow("127.0.0.1", server.Port));
            var script = Write(workspace, "head-no-content.scs", $$"""
                match http.head("https://127.0.0.1:{{server.Port}}/head") {
                    ok(response) => {
                        io.write_standard_output_line("{response.status}")
                        io.write_standard_output_line("{response.body.length()}")
                    }
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{server.Port}}/no-content") {
                    ok(response) => {
                        io.write_standard_output_line("{response.status}")
                        io.write_standard_output_line("{response.body.length()}")
                    }
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                match http.get("https://127.0.0.1:{{server.Port}}/not-modified") {
                    ok(response) => {
                        io.write_standard_output_line("{response.status}")
                        io.write_standard_output_line("{response.body.length()}")
                    }
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = RunProfile(workspace, policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("200\n0\n204\n0\n304\n0\n", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    private static byte[] Compress(byte[] data, string encoding)
    {
        using var output = new MemoryStream();
        using (Stream compressor = encoding switch
        {
            "gzip" => new GZipStream(output, CompressionLevel.SmallestSize, leaveOpen: true),
            "deflate" => new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true),
            "br" => new BrotliStream(output, CompressionLevel.SmallestSize, leaveOpen: true),
            _ => throw new ArgumentOutOfRangeException(nameof(encoding), encoding, "unknown test encoding"),
        })
        {
            compressor.Write(data);
        }

        return output.ToArray();
    }

    private static byte[] Compress(string text, string encoding) =>
        Compress(Encoding.UTF8.GetBytes(text), encoding);
}
