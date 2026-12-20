// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace Scripts.Core;

public sealed record EffectManifest(
    IReadOnlyList<string> Effects,
    IReadOnlyList<string> Programs,
    IReadOnlyList<string> Paths,
    bool Unknown)
{
    public static readonly EffectManifest Empty = new([], [], [], false);

    public bool Has(string effect) => Effects.Contains(effect, StringComparer.Ordinal);
}

public sealed class EffectManifestBuilder
{
    private readonly HashSet<string> effects = new(StringComparer.Ordinal);
    private readonly HashSet<string> programs = new(StringComparer.Ordinal);
    private readonly HashSet<string> paths = new(StringComparer.Ordinal);
    private bool unknown;

    public void MarkUnknown() => unknown = true;

    public void Merge(EffectManifest other)
    {
        foreach (var effect in other.Effects) effects.Add(effect);
        foreach (var program in other.Programs) programs.Add(program);
        foreach (var path in other.Paths) paths.Add(path);
        unknown |= other.Unknown;
    }

    public void Record(StdlibEntry entry, IReadOnlyList<CallArgument> arguments)
    {
        foreach (var effect in entry.Effects)
        {
            if (effect != "none")
            {
                effects.Add(effect);
            }
        }

        if (entry.QualifiedName is "process.request" or "process.spawn")
        {
            var programArgument = FindArgument(entry, arguments, "program", 0);
            if (programArgument is not null && TryLiteral(programArgument.Expression, out var program))
            {
                programs.Add(program);
            }
            else
            {
                unknown = true;
            }
        }

        var tracksPaths = entry.Effects.Contains("filesystem_read", StringComparer.Ordinal)
            || entry.Effects.Contains("filesystem_write", StringComparer.Ordinal);
        if (tracksPaths || entry.QualifiedName is "process.request" or "process.pipeline_to_file_overwrite")
        {
            for (var index = 0; index < arguments.Count; index++)
            {
                var argument = arguments[index];
                var parameter = FindParameter(entry, argument, index);
                if (parameter is null)
                {
                    unknown = true;
                    continue;
                }

                if (parameter.Contains("path", StringComparison.Ordinal)
                    || parameter.Contains("directory", StringComparison.Ordinal)
                    || parameter == "file")
                {
                    if (TryLiteral(argument.Expression, out var path))
                    {
                        paths.Add(path);
                    }
                    else
                    {
                        unknown = true;
                    }
                }
            }
        }
    }

    public EffectManifest Build() => new(
        effects.Order(StringComparer.Ordinal).ToArray(),
        programs.Order(StringComparer.Ordinal).ToArray(),
        paths.Order(StringComparer.Ordinal).ToArray(),
        unknown);

    private static CallArgument? FindArgument(StdlibEntry entry, IReadOnlyList<CallArgument> arguments, string name, int position)
    {
        foreach (var argument in arguments)
        {
            if (argument.Name == name)
            {
                return argument;
            }
        }

        return position < arguments.Count && arguments[position].Name is null ? arguments[position] : null;
    }

    private static string? FindParameter(StdlibEntry entry, CallArgument argument, int position)
    {
        if (argument.Name is not null)
        {
            foreach (var parameter in entry.Parameters)
            {
                if (parameter.Name == argument.Name)
                {
                    return parameter.Name;
                }
            }

            return null;
        }

        return position < entry.Parameters.Count ? entry.Parameters[position].Name : null;
    }

    private static bool TryLiteral(Expression expression, out string value)
    {
        switch (expression)
        {
            case StringLiteral literal:
                value = literal.Value;
                return true;
            case PathLiteral path when path.Parts.Count == 1 && path.Parts[0] is TextPart text:
                value = text.Text;
                return true;
            default:
                value = string.Empty;
                return false;
        }
    }
}
