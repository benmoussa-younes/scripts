// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Text;

namespace Scripts.Runtime.Stdlib;

internal enum CliParseStatus
{
    Parsed,
    Help,
    Failure,
}

internal sealed record CliOptionSpec(string Name, string Kind, bool Required, IReadOnlyList<string> Allowed, bool Positional);

internal sealed record CliDefinition(string Description, IReadOnlyList<CliOptionSpec> Options, IReadOnlyList<CliOptionSpec> Positionals);

internal sealed record CliParseResult(
    CliParseStatus Status,
    IReadOnlyDictionary<string, string> Values,
    string HelpText,
    string ErrorKind,
    string ErrorSubject,
    string ErrorMessage)
{
    public static CliParseResult Parsed(IReadOnlyDictionary<string, string> values, string helpText) =>
        new(CliParseStatus.Parsed, values, helpText, "", "", "");

    public static CliParseResult Help(string helpText) =>
        new(CliParseStatus.Help, new Dictionary<string, string>(StringComparer.Ordinal), helpText, "", "", "");

    public static CliParseResult Failure(string kind, string subject, string message) =>
        new(CliParseStatus.Failure, new Dictionary<string, string>(StringComparer.Ordinal), "", kind, subject, message);
}

internal static class CliParser
{
    private static readonly HashSet<string> Kinds = new(StringComparer.Ordinal)
    {
        "text", "path", "integer", "enum", "boolean",
    };

    public static CliParseResult Parse(CliDefinition definition, IReadOnlyList<string> arguments)
    {
        var helpText = BuildHelp(definition);
        var validation = Validate(definition);
        if (validation is { } problem)
        {
            return CliParseResult.Failure(problem.Kind, problem.Subject, problem.Message);
        }

        var helpBoundary = arguments.Count;
        for (var index = 0; index < arguments.Count; index++)
        {
            if (string.Equals(arguments[index], "--", StringComparison.Ordinal))
            {
                helpBoundary = index;
                break;
            }
        }

        for (var index = 0; index < helpBoundary; index++)
        {
            if (string.Equals(arguments[index], "--help", StringComparison.Ordinal))
            {
                return CliParseResult.Help(helpText);
            }
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var positionalIndex = 0;
        var positionalOnly = false;
        for (var index = 0; index < arguments.Count; index++)
        {
            var argument = arguments[index];
            if (!positionalOnly && string.Equals(argument, "--", StringComparison.Ordinal))
            {
                positionalOnly = true;
                continue;
            }

            if (!positionalOnly && argument.StartsWith("--", StringComparison.Ordinal) && argument.Length > 2)
            {
                var equals = argument.IndexOf('=', 2);
                var name = equals < 0 ? argument[2..] : argument[2..equals];
                var inlineValue = equals < 0 ? null : argument[(equals + 1)..];
                var option = definition.Options.FirstOrDefault(candidate => string.Equals(candidate.Name, name, StringComparison.Ordinal));
                if (option is null)
                {
                    return CliParseResult.Failure("invalid_argument", "--" + name, $"unknown option --{name}");
                }

                if (!seen.Add(option.Name))
                {
                    return CliParseResult.Failure("already_exists", "--" + option.Name, $"option --{option.Name} is repeated");
                }

                if (string.Equals(option.Kind, "boolean", StringComparison.Ordinal))
                {
                    if (inlineValue is not null)
                    {
                        return CliParseResult.Failure("invalid_argument", "--" + option.Name, $"boolean option --{option.Name} takes no value");
                    }

                    values[option.Name] = "true";
                    continue;
                }

                string value;
                if (inlineValue is not null)
                {
                    value = inlineValue;
                }
                else
                {
                    if (index + 1 >= arguments.Count || StartsLikeOption(arguments[index + 1]))
                    {
                        return CliParseResult.Failure("missing_key", "--" + option.Name, $"option --{option.Name} needs a value");
                    }

                    value = arguments[index + 1];
                    index++;
                }

                var accepted = ValidateValue(option, value);
                if (accepted is { } valueProblem)
                {
                    return CliParseResult.Failure(valueProblem.Kind, "--" + option.Name, valueProblem.Message);
                }

                values[option.Name] = value;
                continue;
            }

            if (!positionalOnly && argument.StartsWith('-') && argument.Length > 1)
            {
                return CliParseResult.Failure("invalid_argument", argument, $"unknown option {argument}");
            }

            if (positionalIndex >= definition.Positionals.Count)
            {
                return CliParseResult.Failure("invalid_argument", "arguments", "unexpected positional argument");
            }

            var positional = definition.Positionals[positionalIndex];
            var positionalAccepted = ValidateValue(positional, argument);
            if (positionalAccepted is { } positionalProblem)
            {
                return CliParseResult.Failure(positionalProblem.Kind, positional.Name, positionalProblem.Message);
            }

            values[positional.Name] = argument;
            positionalIndex++;
        }

        foreach (var option in definition.Options.Concat(definition.Positionals))
        {
            if (option.Required && !values.ContainsKey(option.Name))
            {
                return CliParseResult.Failure("not_found", option.Name, $"required argument {option.Name} is missing");
            }
        }

        return CliParseResult.Parsed(values, helpText);
    }

    private static bool StartsLikeOption(string token) =>
        string.Equals(token, "--", StringComparison.Ordinal)
        || token.StartsWith("--", StringComparison.Ordinal);

    private static (string Kind, string Subject, string Message)? Validate(CliDefinition definition)
    {
        if (definition.Options.FirstOrDefault(option => option.Positional) is { } misplacedPositional)
        {
            return DefinitionProblem($"positional argument {misplacedPositional.Name} is declared in the options list");
        }

        if (definition.Positionals.FirstOrDefault(positional => !positional.Positional) is { } misplacedOption)
        {
            return DefinitionProblem($"option {misplacedOption.Name} is declared in the positionals list");
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var optionalPositionalSeen = false;
        foreach (var option in definition.Options.Concat(definition.Positionals))
        {
            if (!IsValidName(option.Name))
            {
                return DefinitionProblem($"argument name '{option.Name}' is refused: expected a non-empty name without NUL, '=', whitespace or a leading '-', and not 'help'");
            }

            if (!names.Add(option.Name))
            {
                return DefinitionProblem($"argument {option.Name} is declared twice");
            }

            if (!Kinds.Contains(option.Kind))
            {
                return DefinitionProblem($"argument {option.Name} has an unknown kind");
            }

            if (string.Equals(option.Kind, "enum", StringComparison.Ordinal))
            {
                if (option.Allowed.Count == 0)
                {
                    return DefinitionProblem($"enum argument {option.Name} declares no allowed value");
                }
            }
            else if (option.Allowed.Count != 0)
            {
                return DefinitionProblem($"allowed values are only valid for an enum argument ({option.Name})");
            }

            if (option.Positional && string.Equals(option.Kind, "boolean", StringComparison.Ordinal))
            {
                return DefinitionProblem($"positional argument {option.Name} cannot be boolean");
            }
        }

        foreach (var positional in definition.Positionals)
        {
            if (positional.Required)
            {
                if (optionalPositionalSeen)
                {
                    return DefinitionProblem($"required positional argument {positional.Name} follows an optional one");
                }
            }
            else
            {
                optionalPositionalSeen = true;
            }
        }

        return null;
    }

    private static (string Kind, string Subject, string Message) DefinitionProblem(string message) =>
        ("invalid_argument", "definition", message);

    private static bool IsValidName(string name) =>
        !string.IsNullOrEmpty(name)
        && !name.Contains('\0')
        && !name.Contains('=')
        && !name.Any(char.IsWhiteSpace)
        && !name.StartsWith('-')
        && !string.Equals(name, "help", StringComparison.Ordinal);

    private static (string Kind, string Message)? ValidateValue(CliOptionSpec option, string value)
    {
        switch (option.Kind)
        {
            case "text":
            case "path":
                return value.Contains('\0')
                    ? ("invalid_argument", $"{option.Name} must not contain NUL")
                    : null;
            case "integer":
                return ParseInteger(value) switch
                {
                    IntegerParseStatus.Ok => null,
                    IntegerParseStatus.OutOfRange => ("out_of_range", $"{option.Name} is outside the integer range"),
                    _ => ("invalid_integer", $"{option.Name} must be an integer"),
                };
            case "enum":
                return option.Allowed.Contains(value, StringComparer.Ordinal)
                    ? null
                    : ("invalid_argument", $"{option.Name} must be one of: {string.Join(", ", option.Allowed)}");
            default:
                return null;
        }
    }

    private enum IntegerParseStatus
    {
        Ok,
        Invalid,
        OutOfRange,
    }

    private static IntegerParseStatus ParseInteger(string text)
    {
        if (text.Length == 0)
        {
            return IntegerParseStatus.Invalid;
        }

        var start = text[0] is '+' or '-' ? 1 : 0;
        if (start == text.Length)
        {
            return IntegerParseStatus.Invalid;
        }

        for (var index = start; index < text.Length; index++)
        {
            if (!char.IsAsciiDigit(text[index]))
            {
                return IntegerParseStatus.Invalid;
            }
        }

        return long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _)
            ? IntegerParseStatus.Ok
            : IntegerParseStatus.OutOfRange;
    }

    private static string BuildHelp(CliDefinition definition)
    {
        var builder = new StringBuilder();
        if (!string.IsNullOrEmpty(definition.Description))
        {
            builder.Append(definition.Description);
            builder.Append("\n\n");
        }

        builder.Append("Usage: [options]");
        foreach (var positional in definition.Positionals)
        {
            builder.Append(positional.Required ? " <" : " [");
            builder.Append(positional.Name);
            builder.Append(positional.Required ? '>' : ']');
        }

        builder.Append("\n\nOptions:");
        foreach (var option in definition.Options)
        {
            builder.Append("\n  --");
            builder.Append(option.Name);
            AppendKind(builder, option);
            if (option.Required)
            {
                builder.Append(" (required)");
            }
        }

        builder.Append("\n  --help                prints this help");
        builder.Append("\n\nCommon:");
        builder.Append("\n  --                    ends option parsing; every later token is positional");

        if (definition.Positionals.Count > 0)
        {
            builder.Append("\n\nPositionals:");
            foreach (var positional in definition.Positionals)
            {
                builder.Append("\n  ");
                builder.Append(positional.Name);
                AppendKind(builder, positional);
                if (positional.Required)
                {
                    builder.Append(" (required)");
                }
            }
        }

        return builder.ToString();
    }

    private static void AppendKind(StringBuilder builder, CliOptionSpec option)
    {
        if (string.Equals(option.Kind, "boolean", StringComparison.Ordinal))
        {
            return;
        }

        builder.Append(" <");
        builder.Append(option.Kind == "enum"
            ? "one of: " + string.Join(", ", option.Allowed)
            : option.Kind);
        builder.Append('>');
    }
}
