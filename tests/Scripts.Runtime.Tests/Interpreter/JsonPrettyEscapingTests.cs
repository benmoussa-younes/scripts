// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Runtime.Tests.Pure;

namespace Scripts.Runtime.Tests.InterpreterRuns;

public sealed class JsonPrettyEscapingTests
{
    [Fact]
    public void EncodePretty_preserves_escaped_quotes_backslashes_and_empty_containers()
    {
        var value = new ListValue([
            new StringValue("a\"b\\c"),
            new StringValue("x\\"),
            new StringValue("line\nnext"),
            new ListValue([new IntegerValue(1), new IntegerValue(2)]),
            new ListValue(),
        ]);
        const string expected = "[\n  \"a\\\"b\\\\c\",\n  \"x\\\\\",\n  \"line\\u000anext\",\n  [\n    1,\n    2\n  ],\n  []\n]";
        Assert.Equal(expected, PureTestSupport.OkText(PureTestSupport.Call("json.encode_pretty", value)));
    }
}
