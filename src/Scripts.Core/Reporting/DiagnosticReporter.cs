// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;
using Scripts.Core;
using Scripts.Core.Json;

namespace Scripts.Core.Reporting;

public static class DiagnosticReporter
{
    private const char Newline = '\n';

    public static string RenderHuman(Diagnostic diagnostic)
    {
        var builder = new StringBuilder();
        AppendHuman(builder, diagnostic);
        return builder.ToString();
    }

    public static string RenderHuman(IReadOnlyList<Diagnostic> errors, IReadOnlyList<Diagnostic> warnings)
    {
        var builder = new StringBuilder();
        foreach (var diagnostic in errors.Concat(warnings))
        {
            if (builder.Length > 0)
            {
                builder.Append(Newline);
            }

            AppendHuman(builder, diagnostic);
        }

        return builder.ToString();
    }

    public static string RenderBrief(Diagnostic diagnostic)
    {
        var builder = new StringBuilder();
        AppendBrief(builder, diagnostic);
        return builder.ToString();
    }

    public static string RenderBrief(IReadOnlyList<Diagnostic> errors, IReadOnlyList<Diagnostic> warnings)
    {
        var builder = new StringBuilder();
        foreach (var diagnostic in errors.Concat(warnings))
        {
            AppendBrief(builder, diagnostic);
        }

        return builder.ToString();
    }

    public static string RenderDiagnosticJson(Diagnostic diagnostic)
    {
        var writer = new JsonWriter();
        WriteDiagnosticJson(writer, diagnostic);
        return writer.ToString();
    }

    public static void WriteDiagnosticJson(JsonWriter writer, Diagnostic diagnostic)
    {
        WriteDiagnosticJson(writer, diagnostic, compact: false);
    }

    public static void WriteDiagnosticJson(JsonWriter writer, Diagnostic diagnostic, bool compact)
    {
        if (compact)
        {
            WriteCompactDiagnosticJson(writer, diagnostic);
            return;
        }

        var hasPosition = diagnostic.File is not null;
        var (startLine, startColumn) = diagnostic.Start;
        var (endLine, endColumn) = diagnostic.End;

        writer.BeginObject();
        writer.WriteProperty("code", diagnostic.Code);
        writer.WriteProperty("severity", diagnostic.Severity == Severity.Error ? "error" : "warning");
        writer.WriteProperty("message", diagnostic.Message);
        writer.WriteProperty("file", hasPosition ? diagnostic.FilePath : null);
        writer.WriteProperty("line", hasPosition ? startLine : (long?)null);
        writer.WriteProperty("column", hasPosition ? startColumn : (long?)null);
        writer.WriteProperty("end_line", hasPosition ? endLine : (long?)null);
        writer.WriteProperty("end_column", hasPosition ? endColumn : (long?)null);
        writer.WriteProperty("source_line", hasPosition ? diagnostic.SourceLine : null);
        writer.WriteProperty("cause", diagnostic.Cause);
        writer.WriteProperty("suggestion", diagnostic.Suggestion);
        if (diagnostic.Fix is { } fix && diagnostic.File is not null)
        {
            var (fixLine, fixColumn) = diagnostic.File.GetPosition(fix.Span.Start);
            var (fixEndLine, fixEndColumn) = diagnostic.File.GetPosition(fix.Span.End);
            writer.WriteName("fix");
            writer.BeginObject();
            writer.WriteProperty("description", fix.Description);
            writer.WriteName("edits");
            writer.BeginArray();
            writer.BeginObject();
            writer.WriteProperty("line", fixLine);
            writer.WriteProperty("column", fixColumn);
            writer.WriteProperty("end_line", fixEndLine);
            writer.WriteProperty("end_column", fixEndColumn);
            writer.WriteProperty("replacement", fix.Replacement);
            writer.EndObject();
            writer.EndArray();
            writer.EndObject();
        }

        writer.EndObject();
    }

    public static string RenderErrorsJsonDocument(IReadOnlyList<Diagnostic> errors, IReadOnlyList<Diagnostic> warnings, bool denyWarnings = false, bool compact = false, int exitCode = 0, int applied = 0)
    {
        var writer = new JsonWriter();
        writer.BeginObject();
        writer.WriteProperty("schema_version", LanguageReference.SchemaVersion);
        writer.WriteProperty("exit_code", exitCode);
        writer.WriteProperty("success", errors.Count == 0 && !(denyWarnings && warnings.Count > 0));
        if (applied > 0)
        {
            writer.WriteProperty("applied", applied);
        }

        WriteDiagnosticArrays(writer, errors, warnings, compact);
        writer.EndObject();
        return writer.ToString();
    }

    public static string RenderRunJsonDocument(
        int exitCode,
        RunTermination termination,
        string standardOutput,
        string standardError,
        string? resultJson,
        IReadOnlyList<Diagnostic> errors,
        IReadOnlyList<Diagnostic> warnings)
    {
        var writer = new JsonWriter();
        writer.BeginObject();
        writer.WriteProperty("schema_version", LanguageReference.SchemaVersion);
        writer.WriteProperty("exit_code", exitCode);
        writer.WriteProperty("success", exitCode == 0 && errors.Count == 0);
        writer.WriteProperty("termination", termination.ToJsonName());
        writer.WriteProperty("stdout", standardOutput);
        writer.WriteProperty("stderr", standardError);
        writer.WriteName("result");
        if (resultJson is null)
        {
            writer.WriteNull();
        }
        else
        {
            writer.WriteRawJson(resultJson);
        }

        WriteDiagnosticArrays(writer, errors, warnings);
        writer.EndObject();
        return writer.ToString();
    }

    private static void WriteDiagnosticArrays(JsonWriter writer, IReadOnlyList<Diagnostic> errors, IReadOnlyList<Diagnostic> warnings, bool compact = false)
    {
        writer.WriteName("errors");
        writer.BeginArray();
        foreach (var error in errors)
        {
            WriteDiagnosticJson(writer, error, compact);
        }

        writer.EndArray();
        writer.WriteName("warnings");
        writer.BeginArray();
        foreach (var warning in warnings)
        {
            WriteDiagnosticJson(writer, warning, compact);
        }

        writer.EndArray();
    }

    private static void WriteCompactDiagnosticJson(JsonWriter writer, Diagnostic diagnostic)
    {
        var hasPosition = diagnostic.File is not null;
        var (startLine, startColumn) = diagnostic.Start;
        writer.BeginObject();
        writer.WriteProperty("code", diagnostic.Code);
        writer.WriteProperty("severity", diagnostic.Severity == Severity.Error ? "error" : "warning");
        writer.WriteProperty("message", diagnostic.Message);
        writer.WriteProperty("file", hasPosition ? diagnostic.FilePath : null);
        writer.WriteProperty("line", hasPosition ? startLine : (long?)null);
        writer.WriteProperty("column", hasPosition ? startColumn : (long?)null);
        writer.WriteProperty("suggestion", diagnostic.Suggestion);
        writer.EndObject();
    }

    public static string RenderSignalHuman(Diagnostic diagnostic)
    {
        var builder = new StringBuilder();
        AppendHeader(builder, diagnostic);
        return builder.ToString();
    }

    private static void AppendHeader(StringBuilder builder, Diagnostic diagnostic)
    {
        var label = diagnostic.Severity == Severity.Error ? "error" : "warning";
        builder.Append(label).Append('[').Append(diagnostic.Code).Append("]: ").Append(MakePrintable(diagnostic.Message)).Append(Newline);
    }

    private static void AppendBrief(StringBuilder builder, Diagnostic diagnostic)
    {
        var label = diagnostic.Severity == Severity.Error ? "error" : "warning";
        if (diagnostic.File is not null)
        {
            var (startLine, startColumn) = diagnostic.Start;
            builder.Append(MakePrintable(diagnostic.FilePath))
                .Append(':').Append(startLine).Append(':').Append(startColumn).Append(": ");
        }

        builder.Append(label).Append('[').Append(diagnostic.Code).Append("]: ")
            .Append(MakePrintable(diagnostic.Message)).Append(Newline);
        if (diagnostic.Suggestion.Length > 0)
        {
            builder.Append("  = ").Append(MakePrintable(diagnostic.Suggestion)).Append(Newline);
        }
    }

    private static void AppendHuman(StringBuilder builder, Diagnostic diagnostic)
    {
        AppendHeader(builder, diagnostic);

        var lineNumberWidth = 1;
        if (diagnostic.File is not null)
        {
            var (startLine, startColumn) = diagnostic.Start;
            var (endLine, endColumn) = diagnostic.End;
            var lineNumberText = startLine.ToString(System.Globalization.CultureInfo.InvariantCulture);
            lineNumberWidth = lineNumberText.Length;
            var gutter = new string(' ', lineNumberWidth);
            var excerpt = Excerpt(diagnostic, startLine, startColumn, endLine, endColumn);
            var sourceLine = excerpt.Text;

            builder.Append(' ').Append(gutter).Append("--> ").Append(MakePrintable(diagnostic.FilePath))
                .Append(':').Append(startLine).Append(':').Append(startColumn).Append(Newline);
            builder.Append(' ').Append(gutter).Append(" |").Append(Newline);
            builder.Append(' ').Append(lineNumberText).Append(" |");
            var carets = Math.Max(1, Math.Min(excerpt.UnderlineLength, CountCodePoints(sourceLine) - excerpt.CaretColumn + 1));
            var caretRow = BuildUnderlineIndent(sourceLine, excerpt.CaretColumn).Append('^', carets);
            if (sourceLine.Length > 0)
            {
                builder.Append(' ').Append(MakePrintable(sourceLine));
            }

            builder.Append(Newline);

            builder.Append(' ').Append(gutter).Append(" | ").Append(caretRow.ToString()).Append(Newline);
        }

        var margin = new string(' ', lineNumberWidth);
        if (diagnostic.Cause.Length > 0)
        {
            builder.Append(' ').Append(margin).Append(" = cause: ").Append(MakePrintable(diagnostic.Cause)).Append(Newline);
        }

        if (diagnostic.Suggestion.Length > 0)
        {
            builder.Append(' ').Append(margin).Append(" = suggestion: ").Append(MakePrintable(diagnostic.Suggestion)).Append(Newline);
        }
    }

    private const int QuotedLineCodePoints = 120;

    private static (int StartColumn, string Text, int UnderlineLength, int CaretColumn) Excerpt(
        Diagnostic diagnostic, int startLine, int startColumn, int endLine, int endColumn)
    {
        var line = diagnostic.SourceLine;
        var length = CountCodePoints(line);
        var underlineLength = startLine == endLine
            ? Math.Max(1, endColumn - startColumn)
            : Math.Max(1, length - startColumn + 1);
        if (length <= QuotedLineCodePoints)
        {
            return (1, line, underlineLength, startColumn);
        }

        const int ContextBefore = 40;
        var textStart = Math.Max(0, startColumn - 1 - ContextBefore);
        var textEnd = Math.Min(length, textStart + QuotedLineCodePoints);
        var hasPrefix = textStart > 0;
        var hasSuffix = textEnd < length;
        var text = (hasPrefix ? "…" : string.Empty)
            + SliceByCodePoints(line, textStart, textEnd)
            + (hasSuffix ? "…" : string.Empty);
        var caretColumn = startColumn - textStart + (hasPrefix ? 1 : 0);
        return (1, text, underlineLength, caretColumn);
    }

    private static string SliceByCodePoints(string text, int startCodePoint, int endCodePoint)
    {
        var start = 0;
        for (var index = 0; index < startCodePoint && start < text.Length; index++)
        {
            start += CodePointLength(text, start);
        }

        var end = start;
        for (var index = startCodePoint; index < endCodePoint && end < text.Length; index++)
        {
            end += CodePointLength(text, end);
        }

        return text[start..end];
    }

    private static StringBuilder BuildUnderlineIndent(string sourceLine, int startColumn)
    {
        var indent = new StringBuilder();
        var charIndex = 0;
        for (var currentColumn = 1; currentColumn < startColumn; currentColumn++)
        {
            if (charIndex < sourceLine.Length)
            {
                indent.Append(sourceLine[charIndex] == '\t' ? '\t' : ' ');
                charIndex += CodePointLength(sourceLine, charIndex);
            }
            else
            {
                indent.Append(' ');
            }
        }

        return indent;
    }

    private static string MakePrintable(string text)
    {
        var printable = new StringBuilder(text.Length);
        for (var index = 0; index < text.Length; index++)
        {
            var current = text[index];
            if (char.IsHighSurrogate(current) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
            {
                printable.Append(current).Append(text[++index]);
            }
            else if (char.IsSurrogate(current) || (Diagnostics.IsUnprintableLineCharacter(current) && current != '\t'))
            {
                printable.Append('\uFFFD');
            }
            else
            {
                printable.Append(current);
            }
        }

        return printable.ToString();
    }

    private static int CountCodePoints(string text)
    {
        var count = 0;
        for (var charIndex = 0; charIndex < text.Length; charIndex += CodePointLength(text, charIndex))
        {
            count++;
        }

        return count;
    }

    private static int CodePointLength(string text, int charIndex) =>
        char.IsHighSurrogate(text[charIndex]) && charIndex + 1 < text.Length && char.IsLowSurrogate(text[charIndex + 1]) ? 2 : 1;
}
