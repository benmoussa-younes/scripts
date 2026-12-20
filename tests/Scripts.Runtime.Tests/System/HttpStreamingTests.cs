// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Net.Http;
using Scripts.Core;
using Scripts.Runtime.Http;
using static Scripts.Runtime.Tests.SystemFunctions.SystemCalls;

namespace Scripts.Runtime.Tests.SystemFunctions;

[Collection(SystemTestCollection.Name)]
public sealed class HttpStreamingTests
{
    private static RecordValue Request(string method, string url) =>
        new(
            "http_request",
            new StringValue(method),
            new StringValue(url),
            new ListValue([]),
            new BytesValue([]),
            IntegerValue.From(0),
            BooleanValue.True);

    [Fact]
    public async Task Write_response_body_to_file_replaces_atomically_and_writes_empty_body()
    {
        using var workspace = new SystemTestWorkspace();
        var destination = workspace.Combine("out.bin");
        File.WriteAllText(destination, "old");

        await HttpOperations.WriteResponseBodyToFileAsync(
            new ByteArrayContent("new"u8.ToArray()),
            1024,
            CancellationToken.None,
            "example.com",
            destination,
            () => { });

        Assert.Equal("new", File.ReadAllText(destination));
        var empty = workspace.Combine("empty.bin");
        await HttpOperations.WriteResponseBodyToFileAsync(
            new ByteArrayContent([]),
            1024,
            CancellationToken.None,
            "example.com",
            empty,
            () => { });
        Assert.True(File.Exists(empty));
        Assert.Empty(File.ReadAllBytes(empty));
        Assert.Equal([empty, destination], Directory.GetFiles(workspace.Root).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Write_response_body_to_file_cleans_scratch_on_oversize_and_interruption()
    {
        using var workspace = new SystemTestWorkspace();
        var destination = workspace.Combine("out.bin");
        File.WriteAllText(destination, "old");

        var oversize = await Assert.ThrowsAsync<HttpFailureException>(() => HttpOperations.WriteResponseBodyToFileAsync(
            new ByteArrayContent("1234"u8.ToArray()),
            3,
            CancellationToken.None,
            "example.com",
            destination,
            () => { }));
        Assert.Equal("body_too_large", oversize.Kind);
        Assert.Equal("old", File.ReadAllText(destination));
        Assert.Equal([destination], Directory.GetFiles(workspace.Root));

        await Assert.ThrowsAsync<InterruptionTermination>(() => HttpOperations.WriteResponseBodyToFileAsync(
            new ByteArrayContent("new"u8.ToArray()),
            1024,
            CancellationToken.None,
            "example.com",
            destination,
            () => throw new InterruptionTermination("SIGINT", 130)));
        Assert.Equal("old", File.ReadAllText(destination));
        Assert.Equal([destination], Directory.GetFiles(workspace.Root));
    }

    [Fact]
    public void Request_to_file_without_a_profile_is_network_denied_and_creates_nothing()
    {
        using var workspace = new SystemTestWorkspace();
        var destination = workspace.Combine("out.bin");

        var result = Call("http.request_to_file", Request("GET", "https://example.com"), PathOf(destination));

        AssertIoError(result, "network_denied", string.Empty);
        Assert.False(File.Exists(destination));
        Assert.Empty(Directory.GetFiles(workspace.Root));
    }

    [Fact]
    public void Request_to_file_rejects_an_invalid_url_before_touching_the_file()
    {
        using var workspace = new SystemTestWorkspace();
        var policyPath = workspace.Write("policy.json", """
            {
              "schema_version": 2,
              "filesystem": { "read": [], "write": ["${workspace}"], "execute": [] },
              "process": { "allow": [] },
              "environment": { "allow": [] },
              "network": { "allow": [ { "host": "127.0.0.1", "port": 9 } ] },
              "limits": { "cpu_seconds": 5, "file_size_bytes": 1048576, "open_files": 256, "processes": 1024 }
            }
            """);
        Assert.True(ScriptsPolicy.TryLoad(policyPath, workspace.Root, out var policy, out var reason), reason);
        using var context = NewContext();
        context.Policy = policy;
        var destination = workspace.Combine("out.bin");

        var result = Call(context, "http.request_to_file", Request("GET", "http://127.0.0.1:9/"), PathOf(destination));

        AssertIoError(result, "invalid_url");
        Assert.False(File.Exists(destination));
    }

    [Fact]
    public void Http_transport_reuses_one_client_per_decompression_mode_and_disposes()
    {
        using var workspace = new SystemTestWorkspace();
        var policyPath = workspace.Write("policy.json", """
            {
              "schema_version": 2,
              "filesystem": { "read": [], "write": [], "execute": [] },
              "process": { "allow": [] },
              "environment": { "allow": [] },
              "network": false,
              "limits": { "cpu_seconds": 5, "file_size_bytes": 1048576, "open_files": 256, "processes": 1024 }
            }
            """);
        Assert.True(ScriptsPolicy.TryLoad(policyPath, workspace.Root, out var policy, out var reason), reason);

        using var transport = new HttpTransport(policy);
        var decompressed = transport.GetClient(decompressionEnabled: true);
        var decompressedAgain = transport.GetClient(decompressionEnabled: true);
        var raw = transport.GetClient(decompressionEnabled: false);
        var rawAgain = transport.GetClient(decompressionEnabled: false);

        Assert.Same(decompressed, decompressedAgain);
        Assert.Same(raw, rawAgain);
        Assert.NotSame(decompressed, raw);
    }

    [Fact]
    public void Request_to_file_checks_the_write_root_before_connecting()
    {
        using var workspace = new SystemTestWorkspace();
        var policyPath = workspace.Write("policy.json", """
            {
              "schema_version": 2,
              "filesystem": { "read": [], "write": [], "execute": [] },
              "process": { "allow": [] },
              "environment": { "allow": [] },
              "network": { "allow": [ { "host": "127.0.0.1", "port": 9 } ] },
              "limits": { "cpu_seconds": 5, "file_size_bytes": 1048576, "open_files": 256, "processes": 1024 }
            }
            """);
        Assert.True(ScriptsPolicy.TryLoad(policyPath, workspace.Root, out var policy, out var reason), reason);
        using var context = NewContext();
        context.Policy = policy;
        var destination = workspace.Combine("forbidden.bin");

        var result = Call(context, "http.request_to_file", Request("GET", "https://127.0.0.1:9/"), PathOf(destination));

        AssertIoError(result, "permission_denied", destination);
        Assert.False(File.Exists(destination));
    }
}
