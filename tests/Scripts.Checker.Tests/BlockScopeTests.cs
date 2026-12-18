// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Core;

namespace Scripts.Checker.Tests;

public sealed class BlockScopeTests
{
    private static BlockStatement BodyOf(string text, bool inLoop = false)
    {
        var program = Checking.Load(text).Entry.Program;
        if (inLoop)
        {
            return program.Statements.OfType<ForStatement>().First().Body;
        }

        return program.Statements.OfType<IfStatement>().First().Branches[0].Body;
    }

    [Fact]
    public void A_block_whose_only_binding_is_a_destructuring_let_introduces_a_scope()
    {
        var body = BodyOf(
            "record Point { x: integer, y: integer }\n" +
            "let point = Point(x = 1, y = 2)\n" +
            "if point.x > 0 {\n" +
            "    let Point { x, y } = point\n" +
            "}");

        Assert.True(body.IntroducesBinding());
    }

    [Fact]
    public void A_loop_body_whose_only_binding_is_a_destructuring_let_introduces_a_scope()
    {
        var body = BodyOf(
            "record Point { x: integer, y: integer }\n" +
            "let point = Point(x = 1, y = 2)\n" +
            "for index in range(0, 2) {\n" +
            "    let Point { x, y } = point\n" +
            "}",
            inLoop: true);

        Assert.True(body.IntroducesBinding());
    }

    [Fact]
    public void A_block_with_a_named_let_introduces_a_scope()
    {
        var body = BodyOf("if true {\n    let value = 1\n}");

        Assert.True(body.IntroducesBinding());
    }

    [Fact]
    public void A_block_with_a_function_declaration_introduces_a_scope()
    {
        var body = BodyOf("if true {\n    function inner() -> integer {\n        return 1\n    }\n}");

        Assert.True(body.IntroducesBinding());
    }

    [Fact]
    public void A_block_of_expression_statements_reuses_the_parent_scope()
    {
        var body = BodyOf("if true {\n    io.write_standard_output_line(\"x\")\n}");

        Assert.False(body.IntroducesBinding());
    }

    [Fact]
    public void A_block_with_only_a_discarded_let_reuses_the_parent_scope()
    {
        var body = BodyOf("if true {\n    let _ = 1\n}");

        Assert.False(body.IntroducesBinding());
    }
}
