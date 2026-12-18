// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Runtime.Stdlib;

namespace Scripts.Runtime.Tests.Stdlib;

public sealed class CliParserTests
{
    [Fact]
    public void An_unknown_long_option_is_invalid_argument()
    {
        var result = CliParser.Parse(Definition(Option("name", "text")), ["--bogus", "x"]);

        Assert.Equal(CliParseStatus.Failure, result.Status);
        Assert.Equal("invalid_argument", result.ErrorKind);
        Assert.Equal("--bogus", result.ErrorSubject);
    }

    [Fact]
    public void An_unknown_short_option_is_invalid_argument()
    {
        var result = CliParser.Parse(Definition(Option("name", "text")), ["-x"]);

        Assert.Equal(CliParseStatus.Failure, result.Status);
        Assert.Equal("invalid_argument", result.ErrorKind);
    }

    [Fact]
    public void A_missing_option_value_is_missing_key()
    {
        var result = CliParser.Parse(Definition(Option("name", "text", required: true)), ["--name"]);

        Assert.Equal(CliParseStatus.Failure, result.Status);
        Assert.Equal("missing_key", result.ErrorKind);
        Assert.Equal("--name", result.ErrorSubject);
    }

    [Fact]
    public void A_next_option_is_not_consumed_as_a_value()
    {
        var result = CliParser.Parse(
            Definition(Option("name", "text"), Option("verbose", "boolean")),
            ["--name", "--verbose"]);

        Assert.Equal(CliParseStatus.Failure, result.Status);
        Assert.Equal("missing_key", result.ErrorKind);
    }

    [Fact]
    public void A_double_dash_is_not_consumed_as_a_value()
    {
        var result = CliParser.Parse(Definition(Option("name", "text")), ["--name", "--"]);

        Assert.Equal(CliParseStatus.Failure, result.Status);
        Assert.Equal("missing_key", result.ErrorKind);
    }

    [Fact]
    public void A_non_integer_value_is_invalid_integer()
    {
        var result = CliParser.Parse(Definition(Option("count", "integer")), ["--count", "nope"]);

        Assert.Equal(CliParseStatus.Failure, result.Status);
        Assert.Equal("invalid_integer", result.ErrorKind);
        Assert.Equal("--count", result.ErrorSubject);
    }

    [Fact]
    public void An_integer_outside_the_64_bit_range_is_out_of_range()
    {
        var result = CliParser.Parse(Definition(Option("count", "integer")), ["--count", "9223372036854775808"]);

        Assert.Equal(CliParseStatus.Failure, result.Status);
        Assert.Equal("out_of_range", result.ErrorKind);
    }

    [Fact]
    public void A_repeated_option_is_already_exists()
    {
        var result = CliParser.Parse(Definition(Option("name", "text")), ["--name", "a", "--name", "b"]);

        Assert.Equal(CliParseStatus.Failure, result.Status);
        Assert.Equal("already_exists", result.ErrorKind);
        Assert.Equal("--name", result.ErrorSubject);
    }

    [Fact]
    public void A_missing_required_option_is_not_found()
    {
        var result = CliParser.Parse(Definition(Option("name", "text", required: true)), []);

        Assert.Equal(CliParseStatus.Failure, result.Status);
        Assert.Equal("not_found", result.ErrorKind);
        Assert.Equal("name", result.ErrorSubject);
    }

    [Fact]
    public void A_missing_required_positional_is_not_found()
    {
        var result = CliParser.Parse(PositionalDefinition(Positional("source", "path", required: true)), []);

        Assert.Equal(CliParseStatus.Failure, result.Status);
        Assert.Equal("not_found", result.ErrorKind);
        Assert.Equal("source", result.ErrorSubject);
    }

    [Fact]
    public void An_extra_positional_is_invalid_argument()
    {
        var result = CliParser.Parse(PositionalDefinition(Positional("source", "path")), ["a", "b"]);

        Assert.Equal(CliParseStatus.Failure, result.Status);
        Assert.Equal("invalid_argument", result.ErrorKind);
        Assert.Equal("arguments", result.ErrorSubject);
    }

    [Fact]
    public void An_enum_value_outside_the_allowed_set_is_invalid_argument()
    {
        var result = CliParser.Parse(
            Definition(Option("colour", "enum", allowed: ["red", "green"])),
            ["--colour", "blue"]);

        Assert.Equal(CliParseStatus.Failure, result.Status);
        Assert.Equal("invalid_argument", result.ErrorKind);
        Assert.Equal("--colour", result.ErrorSubject);
    }

    [Fact]
    public void A_boolean_option_refuses_an_inline_value()
    {
        var result = CliParser.Parse(Definition(Option("verbose", "boolean")), ["--verbose=true"]);

        Assert.Equal(CliParseStatus.Failure, result.Status);
        Assert.Equal("invalid_argument", result.ErrorKind);
    }

    [Fact]
    public void Help_wins_even_when_another_option_is_unknown()
    {
        var result = CliParser.Parse(Definition(Option("name", "text")), ["--bogus", "--help"]);

        Assert.Equal(CliParseStatus.Help, result.Status);
        Assert.Contains("--name", result.HelpText, StringComparison.Ordinal);
    }

    [Fact]
    public void Help_wins_even_when_a_value_is_expected()
    {
        var result = CliParser.Parse(Definition(Option("name", "text")), ["--name", "--help"]);

        Assert.Equal(CliParseStatus.Help, result.Status);
    }

    [Fact]
    public void Help_after_the_terminator_is_positional()
    {
        var result = CliParser.Parse(PositionalDefinition(Positional("source", "text")), ["--", "--help"]);

        Assert.Equal(CliParseStatus.Parsed, result.Status);
        Assert.Equal("--help", result.Values["source"]);
    }

    [Fact]
    public void The_terminator_makes_a_dash_token_positional()
    {
        var result = CliParser.Parse(PositionalDefinition(Positional("source", "text")), ["--", "--name"]);

        Assert.Equal(CliParseStatus.Parsed, result.Status);
        Assert.Equal("--name", result.Values["source"]);
    }

    [Fact]
    public void A_single_dash_is_a_positional()
    {
        var result = CliParser.Parse(PositionalDefinition(Positional("source", "text")), ["-"]);

        Assert.Equal(CliParseStatus.Parsed, result.Status);
        Assert.Equal("-", result.Values["source"]);
    }

    [Fact]
    public void A_negative_integer_value_is_not_an_option()
    {
        var result = CliParser.Parse(Definition(Option("count", "integer")), ["--count", "-5"]);

        Assert.Equal(CliParseStatus.Parsed, result.Status);
        Assert.Equal("-5", result.Values["count"]);
    }

    [Fact]
    public void A_negative_positional_requires_the_terminator()
    {
        var refused = CliParser.Parse(PositionalDefinition(Positional("count", "integer")), ["-5"]);
        var accepted = CliParser.Parse(PositionalDefinition(Positional("count", "integer")), ["--", "-5"]);

        Assert.Equal(CliParseStatus.Failure, refused.Status);
        Assert.Equal("invalid_argument", refused.ErrorKind);
        Assert.Equal(CliParseStatus.Parsed, accepted.Status);
        Assert.Equal("-5", accepted.Values["count"]);
    }

    [Fact]
    public void An_inline_value_is_parsed()
    {
        var result = CliParser.Parse(Definition(Option("name", "text", required: true)), ["--name=Ada"]);

        Assert.Equal(CliParseStatus.Parsed, result.Status);
        Assert.Equal("Ada", result.Values["name"]);
    }

    [Fact]
    public void Parsing_twice_gives_the_same_values()
    {
        var definition = Definition(Option("name", "text", required: true));
        var arguments = new[] { "--name", "Ada" };

        var first = CliParser.Parse(definition, arguments);
        var second = CliParser.Parse(definition, arguments);

        Assert.Equal(first.Status, second.Status);
        Assert.Equal(first.Values, second.Values);
        Assert.Equal(first.HelpText, second.HelpText);
    }

    [Fact]
    public void A_required_positional_after_an_optional_one_is_refused()
    {
        var definition = new CliDefinition(
            "test",
            [],
            [Positional("first", "text"), Positional("second", "text", required: true)]);

        var result = CliParser.Parse(definition, ["a", "b"]);

        Assert.Equal(CliParseStatus.Failure, result.Status);
        Assert.Equal("invalid_argument", result.ErrorKind);
        Assert.Equal("definition", result.ErrorSubject);
    }

    [Fact]
    public void A_duplicate_name_is_refused()
    {
        var definition = new CliDefinition(
            "test",
            [Option("name", "text"), Option("name", "path")],
            []);

        var result = CliParser.Parse(definition, []);

        Assert.Equal(CliParseStatus.Failure, result.Status);
        Assert.Equal("invalid_argument", result.ErrorKind);
        Assert.Equal("definition", result.ErrorSubject);
    }

    [Fact]
    public void Allowed_values_on_a_non_enum_are_refused()
    {
        var definition = Definition(Option("name", "text", allowed: ["a"]));

        var result = CliParser.Parse(definition, []);

        Assert.Equal(CliParseStatus.Failure, result.Status);
        Assert.Equal("invalid_argument", result.ErrorKind);
        Assert.Equal("definition", result.ErrorSubject);
    }

    [Fact]
    public void A_declaration_in_the_wrong_list_is_refused()
    {
        var definition = new CliDefinition("test", [Positional("source", "text")], []);

        var result = CliParser.Parse(definition, ["a"]);

        Assert.Equal(CliParseStatus.Failure, result.Status);
        Assert.Equal("invalid_argument", result.ErrorKind);
        Assert.Equal("definition", result.ErrorSubject);
    }

    [Fact]
    public void An_unknown_kind_is_refused()
    {
        var result = CliParser.Parse(Definition(Option("value", "bogus")), []);

        Assert.Equal(CliParseStatus.Failure, result.Status);
        Assert.Equal("invalid_argument", result.ErrorKind);
        Assert.Equal("definition", result.ErrorSubject);
    }

    [Fact]
    public void An_enum_without_allowed_values_is_refused()
    {
        var result = CliParser.Parse(Definition(Option("colour", "enum")), []);

        Assert.Equal(CliParseStatus.Failure, result.Status);
        Assert.Equal("invalid_argument", result.ErrorKind);
        Assert.Equal("definition", result.ErrorSubject);
    }

    [Fact]
    public void An_option_named_help_is_refused()
    {
        var result = CliParser.Parse(Definition(Option("help", "text")), []);

        Assert.Equal(CliParseStatus.Failure, result.Status);
        Assert.Equal("invalid_argument", result.ErrorKind);
        Assert.Equal("definition", result.ErrorSubject);
    }

    [Fact]
    public void An_option_name_containing_equals_is_refused()
    {
        var result = CliParser.Parse(Definition(Option("a=b", "text")), []);

        Assert.Equal(CliParseStatus.Failure, result.Status);
        Assert.Equal("invalid_argument", result.ErrorKind);
        Assert.Equal("definition", result.ErrorSubject);
    }

    [Fact]
    public void A_boolean_positional_is_refused()
    {
        var result = CliParser.Parse(PositionalDefinition(Positional("flag", "boolean")), []);

        Assert.Equal(CliParseStatus.Failure, result.Status);
        Assert.Equal("invalid_argument", result.ErrorKind);
        Assert.Equal("definition", result.ErrorSubject);
    }

    private static CliDefinition Definition(params CliOptionSpec[] options) => new("test", options, []);

    private static CliDefinition PositionalDefinition(params CliOptionSpec[] positionals) => new("test", [], positionals);

    private static CliOptionSpec Option(string name, string kind, bool required = false, string[]? allowed = null) =>
        new(name, kind, required, allowed ?? [], Positional: false);

    private static CliOptionSpec Positional(string name, string kind, bool required = false) =>
        new(name, kind, required, [], Positional: true);
}
