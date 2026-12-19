// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using static Scripts.Runtime.Tests.SystemFunctions.SystemCalls;

namespace Scripts.Runtime.Tests.SystemFunctions;

[Collection(SystemTestCollection.Name)]
public sealed class SystemJsonFileTests
{
    private sealed class CallbackFunction(int arity, Func<Value[], Value> body) : FunctionValue
    {
        public override int Arity { get; } = arity;

        public Value Invoke(IReadOnlyList<Value> arguments) => body([.. arguments]);
    }

    private static RuntimeContext WithCallback()
    {
        var context = NewContext();
        context.FunctionInvoker = (function, arguments) => ((CallbackFunction)function).Invoke(arguments);
        return context;
    }

    private static Value Ok() => ResultValue.Ok(UnitValue.Instance);

    [Fact]
    public void Decode_file_reads_and_parses_bytes()
    {
        using var workspace = new SystemTestWorkspace();
        var file = workspace.Write("data.json", "[1, 2]");

        var document = Ok<JsonValue>(Call("json.decode_file", PathOf(file)));

        Assert.Equal("list", Assert.IsType<StringValue>(Call("json_value.kind", document)).Text);
        Assert.Equal("[1,2]", Ok<StringValue>(Call("json.encode", document)).Text);
    }

    [Fact]
    public void Decode_file_reports_missing_file_invalid_json_with_path_subject()
    {
        using var workspace = new SystemTestWorkspace();
        var bad = workspace.Write("bad.json", "{");

        AssertIoError(Call("json.decode_file", PathOf(workspace.Combine("absent.json"))), "not_found");
        AssertIoError(Call("json.decode_file", PathOf(bad)), "invalid_syntax", bad);
    }

    [Fact]
    public void Encode_file_writes_compact_bytes_atomically()
    {
        using var workspace = new SystemTestWorkspace();
        var file = workspace.Combine("data.json");
        var map = new MapValue();
        map.Set(new StringValue("a"), new IntegerValue(1));

        OkUnit(Call("json.encode_file", map, PathOf(file)));

        Assert.Equal("{\"a\":1}", File.ReadAllText(file));
        Assert.Single(Directory.GetFiles(workspace.Root));
    }

    [Fact]
    public void Encode_pretty_file_writes_indented_json()
    {
        using var workspace = new SystemTestWorkspace();
        var file = workspace.Combine("pretty.json");
        var list = new ListValue([new IntegerValue(1), new IntegerValue(2)]);

        OkUnit(Call("json.encode_pretty_file", list, PathOf(file)));

        Assert.Equal("[\n  1,\n  2\n]", File.ReadAllText(file));
    }

    [Fact]
    public void Encode_file_failure_leaves_the_previous_destination_and_no_scratch()
    {
        using var workspace = new SystemTestWorkspace();
        var file = workspace.Combine("data.json");
        File.WriteAllText(file, "previous");

        AssertIoError(
            Call("json.encode_file", new SecretValue("raw_key", [1, 2]), PathOf(file)),
            "not_encodable");

        Assert.Equal("previous", File.ReadAllText(file));
        Assert.Equal([file], Directory.GetFiles(workspace.Root));
    }

    [Fact]
    public void For_each_document_file_streams_non_blank_lines_and_skips_blank_lines()
    {
        using var workspace = new SystemTestWorkspace();
        using var context = WithCallback();
        var file = workspace.Write("lines.json", "1\n\n  \n2\r\n");
        var encoded = new List<string>();

        var result = Call(
            context,
            "json.for_each_document_file",
            PathOf(file),
            new CallbackFunction(1, arguments =>
            {
                encoded.Add(Ok<StringValue>(Call(context, "json.encode", arguments[0])).Text);
                return Ok();
            }));

        OkUnit(result);
        Assert.Equal(["1", "2"], encoded);
    }

    [Fact]
    public void For_each_document_file_reports_the_line_number_without_content()
    {
        using var workspace = new SystemTestWorkspace();
        using var context = WithCallback();
        var file = workspace.Write("bad.jsonl", "1\n{\"secret\":\"x\"");

        var failure = Assert.IsType<ResultValue>(Call(
            context,
            "json.for_each_document_file",
            PathOf(file),
            new CallbackFunction(1, _ => Ok())));

        Assert.False(failure.IsOk);
        var record = Assert.IsType<RecordValue>(failure.Payload);
        Assert.Equal("invalid_syntax", record.GetText("kind"));
        Assert.Equal("line 2", record.GetText("subject"));
        Assert.DoesNotContain("secret", record.GetText("message"), StringComparison.Ordinal);
    }

    [Fact]
    public void For_each_document_file_returns_the_visitor_error_verbatim_and_stops()
    {
        using var workspace = new SystemTestWorkspace();
        using var context = WithCallback();
        var file = workspace.Write("lines.jsonl", "1\n2\n");
        var calls = 0;

        var result = Call(
            context,
            "json.for_each_document_file",
            PathOf(file),
            new CallbackFunction(1, arguments =>
            {
                calls++;
                return ResultValue.Error(ErrorValues.Error("other", "stop", "visitor stopped"));
            }));

        var record = Assert.IsType<RecordValue>(ErrorRecord(result, "error"));
        Assert.Equal("other", record.GetText("kind"));
        Assert.Equal("stop", record.GetText("subject"));
        Assert.Equal(1, calls);
    }
}
