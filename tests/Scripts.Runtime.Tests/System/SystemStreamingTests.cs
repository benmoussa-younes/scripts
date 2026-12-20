// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Security.Cryptography;
using System.Text;
using Scripts.Runtime.Platform;
using static Scripts.Runtime.Tests.SystemFunctions.SystemCalls;

namespace Scripts.Runtime.Tests.SystemFunctions;

[Collection(SystemTestCollection.Name)]
public sealed class SystemStreamingTests
{
    private sealed class CallbackFunction(int arity, Func<Value[], Value> body) : FunctionValue
    {
        public override int Arity { get; } = arity;

        public Value Invoke(IReadOnlyList<Value> arguments) => body([.. arguments]);
    }

    private static RuntimeContext ContextWithCallback(Func<Value[], Value> body)
    {
        var context = NewContext();
        context.FunctionInvoker = (function, arguments) => ((CallbackFunction)function).Invoke(arguments);
        return context;
    }

    private static Value Ok() => ResultValue.Ok(UnitValue.Instance);

    private static Value Failed() => ResultValue.Error(ErrorValues.Error("other", "stop", "visitor stopped"));

    [Fact]
    public void For_each_chunk_streams_bounded_chunks_in_order()
    {
        using var workspace = new SystemTestWorkspace();
        using var context = ContextWithCallback(arguments => Ok());
        var file = workspace.Combine("data.bin");
        File.WriteAllBytes(file, [1, 2, 3, 4, 5]);
        var chunks = new List<byte[]>();

        var result = Call(
            context,
            "filesystem.for_each_chunk",
            PathOf(file),
            Integer(2),
            new CallbackFunction(1, arguments =>
            {
                chunks.Add(Assert.IsType<BytesValue>(arguments[0]).Data.ToArray());
                return Ok();
            }));

        OkUnit(result);
        Assert.Equal(3, chunks.Count);
        Assert.Equal([1, 2], chunks[0]);
        Assert.Equal([3, 4], chunks[1]);
        Assert.Equal([5], chunks[2]);
    }

    [Fact]
    public void For_each_chunk_empty_file_calls_nothing_and_bad_size_is_invalid_argument()
    {
        using var workspace = new SystemTestWorkspace();
        using var context = ContextWithCallback(arguments => Ok());
        var file = workspace.Write("empty.bin", string.Empty);
        var calls = 0;
        OkUnit(Call(
            context,
            "filesystem.for_each_chunk",
            PathOf(file),
            Integer(4),
            new CallbackFunction(1, arguments =>
            {
                calls++;
                return Ok();
            })));
        Assert.Equal(0, calls);

        AssertIoError(
            Call(context, "filesystem.for_each_chunk", PathOf(file), Integer(0), new CallbackFunction(1, _ => Ok())),
            "invalid_argument",
            file);
        AssertIoError(
            Call(context, "filesystem.for_each_chunk", PathOf(file), Integer(ChunkStream.MaximumChunkBytes + 1), new CallbackFunction(1, _ => Ok())),
            "invalid_argument",
            file);
    }

    [Fact]
    public void For_each_chunk_returns_the_visitor_error_verbatim_and_stops()
    {
        using var workspace = new SystemTestWorkspace();
        using var context = ContextWithCallback(arguments => Ok());
        var file = workspace.Combine("data.bin");
        File.WriteAllBytes(file, [1, 2, 3, 4]);
        var calls = 0;
        var error = Assert.IsType<ResultValue>(Call(
            context,
            "filesystem.for_each_chunk",
            PathOf(file),
            Integer(2),
            new CallbackFunction(1, arguments =>
            {
                calls++;
                return Failed();
            })));

        Assert.False(error.IsOk);
        var record = Assert.IsType<RecordValue>(error.Payload);
        Assert.Equal("other", record.GetText("kind"));
        Assert.Equal("stop", record.GetText("subject"));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void For_each_chunk_rejects_a_fifo_without_blocking_and_reports_the_safe_fault()
    {
        using var workspace = new SystemTestWorkspace();
        using var context = ContextWithCallback(arguments => Ok());
        var fifo = workspace.Combine("pipe");
        SystemRawFiles.MakeFifo(fifo);

        AssertIoError(
            Call(context, "filesystem.for_each_chunk", PathOf(fifo), Integer(4), new CallbackFunction(1, _ => Ok())),
            "other",
            fifo);
    }

    [Fact]
    public void For_each_line_bounded_enforces_the_caller_bound()
    {
        using var workspace = new SystemTestWorkspace();
        using var context = ContextWithCallback(arguments => Ok());
        var file = workspace.Write("lines.txt", "abc\ndefg\n");
        var lines = new List<string>();

        var result = Call(
            context,
            "filesystem.for_each_line_bounded",
            PathOf(file),
            Integer(3),
            new CallbackFunction(1, arguments =>
            {
                lines.Add(((StringValue)arguments[0]).Text);
                return Ok();
            }));

        AssertIoError(result, "too_large", file);
        Assert.Equal(["abc"], lines);
        AssertIoError(
            Call(context, "filesystem.for_each_line_bounded", PathOf(file), Integer(0), new CallbackFunction(1, _ => Ok())),
            "invalid_argument",
            file);
    }

    [Fact]
    public void For_each_line_bounded_accepts_an_exact_boundary_line()
    {
        using var workspace = new SystemTestWorkspace();
        using var context = ContextWithCallback(arguments => Ok());
        var file = workspace.Write("lines.txt", "abc\ndef\n");
        var lines = new List<string>();

        OkUnit(Call(
            context,
            "filesystem.for_each_line_bounded",
            PathOf(file),
            Integer(3),
            new CallbackFunction(1, arguments =>
            {
                lines.Add(((StringValue)arguments[0]).Text);
                return Ok();
            })));

        Assert.Equal(["abc", "def"], lines);
    }

    [Fact]
    public void For_each_entry_visits_in_preorder_without_returning_entries()
    {
        using var workspace = new SystemTestWorkspace();
        using var context = ContextWithCallback(arguments => Ok());
        var root = workspace.Combine("tree");
        Directory.CreateDirectory(Path.Combine(root, "b"));
        workspace.Write("tree/a.txt", "a");
        workspace.Write("tree/b/c.txt", "c");
        var visited = new List<string>();

        var result = Call(
            context,
            "filesystem.for_each_entry",
            PathOf(root),
            new CallbackFunction(1, arguments =>
            {
                var entry = Assert.IsType<RecordValue>(arguments[0]);
                var path = ((PathValue)entry.Get("path")).Text;
                visited.Add(Path.GetRelativePath(root, path).Replace('\\', '/') + ":" + entry.GetText("kind"));
                return Ok();
            }));

        var skipped = Ok<ListValue>(result);
        Assert.Empty(skipped.Items);
        Assert.Equal(["a.txt:file", "b:directory", "b/c.txt:file"], visited);
    }

    [Fact]
    public void For_each_entry_stops_on_visitor_error_and_propagates_it()
    {
        using var workspace = new SystemTestWorkspace();
        using var context = ContextWithCallback(arguments => Ok());
        var root = workspace.Combine("tree");
        workspace.Write("tree/a.txt", "a");
        workspace.Write("tree/b.txt", "b");
        var calls = 0;

        var result = Assert.IsType<ResultValue>(Call(
            context,
            "filesystem.for_each_entry",
            PathOf(root),
            new CallbackFunction(1, arguments =>
            {
                calls++;
                return Failed();
            })));

        Assert.False(result.IsOk);
        var record = Assert.IsType<RecordValue>(result.Payload);
        Assert.Equal("other", record.GetText("kind"));
        Assert.Equal("stop", record.GetText("subject"));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void For_each_entry_reports_a_missing_root()
    {
        using var context = ContextWithCallback(arguments => Ok());
        var missing = "/scripts-streaming-missing-root";

        AssertIoError(
            Call(context, "filesystem.for_each_entry", PathOf(missing), new CallbackFunction(1, _ => Ok())),
            "not_found",
            missing);
    }

    [Theory]
    [InlineData("sha256", "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")]
    [InlineData("sha384", "cb00753f45a35e8bb5a03d699ac65007272c32ab0eded1631a8b605a43ff5bed8086072ba1e7cc2358baeca134c825a7")]
    [InlineData("sha512", "ddaf35a193617abacc417349ae20413112e6fa4e89a97ea20a9eeee64b55d39a2192992a274fc1a836ba3c23a3feebbd454d4423643ce80e2a9ac94fa54ca49f")]
    public void Hash_file_returns_the_documented_digest(string algorithm, string expected)
    {
        using var workspace = new SystemTestWorkspace();
        var file = workspace.Write("abc.txt", "abc");

        var result = Call("filesystem.hash_file", PathOf(file), Text(algorithm));

        Assert.Equal(expected, Ok<StringValue>(result).Text);
    }

    [Fact]
    public void Hash_file_supports_sha3_and_refuses_an_unknown_algorithm()
    {
        using var workspace = new SystemTestWorkspace();
        var file = workspace.Write("abc.txt", "abc");

        Assert.Equal(
            Convert.ToHexStringLower(SHA3_256.HashData(Encoding.UTF8.GetBytes("abc"))),
            Ok<StringValue>(Call("filesystem.hash_file", PathOf(file), Text("sha3_256"))).Text);
        AssertIoError(
            Call("filesystem.hash_file", PathOf(file), Text("md5")),
            "invalid_argument",
            "md5");
    }

    [Fact]
    public void Read_secret_file_returns_raw_bytes_as_a_releasable_secret()
    {
        using var workspace = new SystemTestWorkspace();
        var file = workspace.Combine("secret.bin");
        File.WriteAllBytes(file, [0x00, 0xFF, 0x41]);

        var secret = Ok<SecretValue>(Call("filesystem.read_secret_file", PathOf(file)));
        var bytes = Ok<BytesValue>(Call("crypto.secret_to_bytes", secret));
        Assert.Equal(new byte[] { 0x00, 0xFF, 0x41 }, bytes.Data.ToArray());
        Call("crypto.release", secret);
        AssertIoError(Call("crypto.secret_to_bytes", secret), "released_secret");
    }

    [Fact]
    public void Read_secret_file_enforces_the_size_cap_and_missing_file()
    {
        using var workspace = new SystemTestWorkspace();
        var file = workspace.Combine("huge.bin");
        File.WriteAllBytes(file, new byte[FileContentOperations.MaximumSecretFileBytes + 1]);

        AssertIoError(Call("filesystem.read_secret_file", PathOf(file)), "too_large", file);
        AssertIoError(Call("filesystem.read_secret_file", PathOf(workspace.Combine("absent"))), "not_found");
    }
}
