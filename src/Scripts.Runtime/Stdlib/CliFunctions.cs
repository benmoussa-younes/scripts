// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;

namespace Scripts.Runtime.Stdlib;

internal static class CliFunctions
{
    public static void Register(Dictionary<string, StdlibImplementation> table)
    {
        table["cli.option"] = Option;
        table["cli.positional"] = Positional;
        table["cli.definition"] = Definition;
        table["cli.parse"] = Parse;
        table["cli_arguments.text"] = Text;
        table["cli_arguments.path"] = Path;
        table["cli_arguments.integer"] = Integer;
        table["cli_arguments.has"] = Has;
        table["cli_arguments.is_help"] = IsHelp;
        table["cli_arguments.help_text"] = HelpText;
    }

    private static Value Option(RuntimeContext context, Value[] arguments) => OptionRecord(arguments, positional: false);

    private static Value Positional(RuntimeContext context, Value[] arguments) => OptionRecord(arguments, positional: true);

    private static RecordValue OptionRecord(Value[] arguments, bool positional)
    {
        var allowed = new ListValue([.. SystemValues.TextListAt(arguments, 3).Select(text => (Value)new StringValue(text))]);
        return new RecordValue(
            "cli_option",
            new StringValue(SystemValues.TextAt(arguments, 0)),
            new StringValue(SystemValues.TextAt(arguments, 1)),
            BooleanValue.From(((BooleanValue)arguments[2]).Flag),
            allowed,
            BooleanValue.From(positional));
    }

    private static Value Definition(RuntimeContext context, Value[] arguments) =>
        new RecordValue(
            "cli_definition",
            new StringValue(SystemValues.TextAt(arguments, 0)),
            ((ListValue)arguments[1]).DeepCopy(),
            ((ListValue)arguments[2]).DeepCopy());

    private static Value Parse(RuntimeContext context, Value[] arguments)
    {
        var definition = DefinitionFrom((RecordValue)arguments[0]);
        var parsed = CliParser.Parse(definition, SystemValues.TextListAt(arguments, 1));
        var kinds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var option in definition.Options.Concat(definition.Positionals))
        {
            kinds[option.Name] = option.Kind;
        }

        return parsed.Status switch
        {
            CliParseStatus.Parsed => ResultValue.Ok(new CliArgumentsValue(parsed.Values, kinds, parsed.HelpText, isHelp: false)),
            CliParseStatus.Help => ResultValue.Ok(new CliArgumentsValue(parsed.Values, kinds, parsed.HelpText, isHelp: true)),
            _ => ResultValue.Error(ErrorValues.Error(parsed.ErrorKind, parsed.ErrorSubject, parsed.ErrorMessage)),
        };
    }

    private static CliDefinition DefinitionFrom(RecordValue definition) =>
        new(
            ((StringValue)definition.Get("description")).Text,
            [.. ((ListValue)definition.Get("options")).Items.Select(item => OptionFrom((RecordValue)item))],
            [.. ((ListValue)definition.Get("positionals")).Items.Select(item => OptionFrom((RecordValue)item))]);

    private static CliOptionSpec OptionFrom(RecordValue option) =>
        new(
            ((StringValue)option.Get("name")).Text,
            ((StringValue)option.Get("kind")).Text,
            ((BooleanValue)option.Get("required")).Flag,
            [.. ((ListValue)option.Get("allowed")).Items.Select(item => ((StringValue)item).Text)],
            ((BooleanValue)option.Get("positional")).Flag);

    private static Value Text(RuntimeContext context, Value[] arguments)
    {
        var parsed = (CliArgumentsValue)arguments[0];
        var name = SystemValues.TextAt(arguments, 1);
        if (!parsed.TryGet(name, out var value))
        {
            return Missing(name);
        }

        return parsed.KindOf(name) is "text" or "enum"
            ? ResultValue.Ok(new StringValue(value))
            : WrongKind(name, "text");
    }

    private static Value Path(RuntimeContext context, Value[] arguments)
    {
        var parsed = (CliArgumentsValue)arguments[0];
        var name = SystemValues.TextAt(arguments, 1);
        if (!parsed.TryGet(name, out var value))
        {
            return Missing(name);
        }

        return parsed.KindOf(name) is "path"
            ? ResultValue.Ok(new PathValue(value))
            : WrongKind(name, "path");
    }

    private static Value Integer(RuntimeContext context, Value[] arguments)
    {
        var parsed = (CliArgumentsValue)arguments[0];
        var name = SystemValues.TextAt(arguments, 1);
        if (!parsed.TryGet(name, out var value))
        {
            return Missing(name);
        }

        if (parsed.KindOf(name) is not "integer")
        {
            return WrongKind(name, "integer");
        }

        return long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)
            ? ResultValue.Ok(IntegerValue.From(number))
            : ResultValue.Error(ErrorValues.Error("invalid_integer", name, $"{name} is not an integer"));
    }

    private static Value Has(RuntimeContext context, Value[] arguments) =>
        BooleanValue.From(((CliArgumentsValue)arguments[0]).Has(SystemValues.TextAt(arguments, 1)));

    private static Value IsHelp(RuntimeContext context, Value[] arguments) =>
        BooleanValue.From(((CliArgumentsValue)arguments[0]).IsHelp);

    private static Value HelpText(RuntimeContext context, Value[] arguments) =>
        new StringValue(((CliArgumentsValue)arguments[0]).HelpText);

    private static ResultValue Missing(string name) =>
        ResultValue.Error(ErrorValues.Error("missing_key", name, $"no argument named {name}"));

    private static ResultValue WrongKind(string name, string expected) =>
        ResultValue.Error(ErrorValues.Error("invalid_argument", name, $"{name} is not an argument of kind {expected}"));
}
