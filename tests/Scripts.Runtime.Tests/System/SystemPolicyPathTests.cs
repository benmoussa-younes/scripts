// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Core;
using static Scripts.Runtime.Tests.SystemFunctions.SystemCalls;

namespace Scripts.Runtime.Tests.SystemFunctions;

[Collection(SystemTestCollection.Name)]
public sealed class SystemPolicyPathTests
{
    private sealed class CallbackFunction(int arity, Func<Value[], Value> body) : FunctionValue
    {
        public override int Arity { get; } = arity;

        public Value Invoke(IReadOnlyList<Value> arguments) => body([.. arguments]);
    }

    private static RuntimeContext ContextWithPolicy(SystemTestWorkspace workspace, string network)
    {
        var policyPath = workspace.Write("policy.json", $$"""
            {
              "schema_version": 2,
              "filesystem": { "read": ["${workspace}"], "write": ["${workspace}"], "execute": [] },
              "process": { "allow": [] },
              "environment": { "allow": [] },
              "network": {{network}},
              "limits": { "cpu_seconds": 5, "file_size_bytes": 1048576, "open_files": 256, "processes": 1024 }
            }
            """);
        Directory.CreateDirectory(workspace.Combine("root"));
        Assert.True(ScriptsPolicy.TryLoad(policyPath, workspace.Combine("root"), out var policy, out var reason), reason);
        var context = NewContext();
        context.Policy = policy;
        context.FunctionInvoker = (function, arguments) => ((CallbackFunction)function).Invoke(arguments);
        return context;
    }

    [Fact]
    public void Policy_checks_preserve_invalid_path_and_missing_path_errors()
    {
        using var workspace = new SystemTestWorkspace();
        using var context = ContextWithPolicy(workspace, "false");

        AssertIoError(Call(context, "filesystem.read_file", PathOf("a\0b")), "invalid_path", "a\0b");
        AssertIoError(Call(context, "filesystem.read_bytes", PathOf("a\0b")), "invalid_path", "a\0b");
        AssertIoError(Call(context, "filesystem.hash_file", PathOf("a\0b"), Text("sha256")), "invalid_path", "a\0b");
        AssertIoError(Call(context, "filesystem.read_secret_file", PathOf("a\0b")), "invalid_path", "a\0b");
        AssertIoError(Call(context, "filesystem.read_file", PathOf(string.Empty)), "not_found", string.Empty);
        Assert.False(Assert.IsType<BooleanValue>(Call(context, "filesystem.path_exists", PathOf("a\0b"))).Flag);
    }

    [Fact]
    public void Policy_checks_preserve_invalid_path_in_entries_and_json_file()
    {
        using var workspace = new SystemTestWorkspace();
        using var context = ContextWithPolicy(workspace, "false");

        AssertIoError(
            Call(context, "filesystem.for_each_entry", PathOf("a\0b"), new CallbackFunction(1, _ => ResultValue.Ok(UnitValue.Instance))),
            "invalid_path",
            "a\0b");
        AssertIoError(Call(context, "json.decode_file", PathOf("a\0b")), "invalid_path", "a\0b");
        AssertIoError(Call(context, "json.encode_file", new IntegerValue(1), PathOf("a\0b")), "invalid_path", "a\0b");
    }

    [Fact]
    public void Atomic_writers_reject_empty_destinations_without_touching_the_working_directory()
    {
        using var workspace = new SystemTestWorkspace();
        var writable = workspace.Combine("writable");
        var run = workspace.Combine("run");
        Directory.CreateDirectory(writable);
        Directory.CreateDirectory(run);
        var policyPath = workspace.Write("policy.json", $$"""
            {
              "schema_version": 2,
              "filesystem": { "read": [], "write": ["${workspace}"], "execute": [] },
              "process": { "allow": [] },
              "environment": { "allow": [] },
              "network": false,
              "limits": { "cpu_seconds": 5, "file_size_bytes": 1048576, "open_files": 256, "processes": 1024 }
            }
            """);
        Assert.True(ScriptsPolicy.TryLoad(policyPath, writable, out var policy, out var reason), reason);
        using var context = NewContext();
        context.Policy = policy;

        WithWorkingDirectory(run, () =>
        {
            AssertIoError(
                Call(context, "filesystem.write_file_overwrite_atomically", Text("a"), PathOf(string.Empty)),
                "not_found",
                string.Empty);
            AssertIoError(Call(context, "json.encode_file", new IntegerValue(1), PathOf(string.Empty)), "not_found", string.Empty);
            AssertIoError(Call(context, "json.encode_pretty_file", new IntegerValue(1), PathOf(string.Empty)), "not_found", string.Empty);
        });

        Assert.Empty(Directory.GetFileSystemEntries(run));
        Assert.Empty(Directory.GetFileSystemEntries(writable));
    }

    [Fact]
    public void Request_to_file_rejects_nul_and_empty_destinations_without_connecting()
    {
        using var workspace = new SystemTestWorkspace();
        using var context = ContextWithPolicy(workspace, """{ "allow": [ { "host": "127.0.0.1", "port": 9 } ] }""");
        var request = new RecordValue(
            "http_request",
            new StringValue("GET"),
            new StringValue("https://127.0.0.1:9/"),
            new ListValue([]),
            new BytesValue([]),
            IntegerValue.From(0),
            BooleanValue.True);

        AssertIoError(Call(context, "http.request_to_file", request, PathOf("a\0b")), "invalid_path", "a\0b");
        AssertIoError(Call(context, "http.request_to_file", request, PathOf(string.Empty)), "invalid_path", string.Empty);
    }
}
