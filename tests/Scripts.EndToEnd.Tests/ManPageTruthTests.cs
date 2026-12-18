// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Cli;

namespace Scripts.EndToEnd.Tests;

public sealed class ManPageTruthTests
{
    [Fact]
    public void The_man_page_matches_the_help_text_commands_options_and_exit_codes()
    {
        var manPage = File.ReadAllText(RepositoryFile("packaging/debian/scripts.1"));
        var help = HelpText.Full;

        Assert.Equal(HelpCommands(help), ManCommands(manPage));
        Assert.Equal(HelpOptions(help), ManOptions(manPage));
        Assert.Equal(HelpExitCodes(help), ManExitCodes(manPage));
    }

    private static IReadOnlyList<string> ManCommands(string text) =>
        Section(text, ".SH COMMANDS", ".SH OPTIONS")
            .Where(line => line.StartsWith(".B ", StringComparison.Ordinal))
            .Select(line => line[3..].Trim())
            .Where(token => token.Length > 0 && token.All(char.IsAsciiLetterLower))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

    private static IReadOnlyList<string> HelpCommands(string text) =>
        Section(text, "COMMANDS", "OPTIONS")
            .Where(line => line.StartsWith("  ", StringComparison.Ordinal) && !line.StartsWith("   ", StringComparison.Ordinal))
            .Select(line => line.Trim().Split(' ')[0])
            .Where(token => token.Length > 0 && token.All(char.IsAsciiLetterLower))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

    private static IReadOnlyList<string> ManOptions(string text) =>
        Section(text, ".SH OPTIONS", ".SH EXIT STATUS")
            .SelectMany(Options)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

    private static IReadOnlyList<string> HelpOptions(string text) =>
        Section(text, "OPTIONS", "EXIT CODES")
            .SelectMany(Options)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

    private static IReadOnlyList<string> ManExitCodes(string text) =>
        Section(text, ".SH EXIT STATUS", ".SH FILES")
            .Where(line => line.StartsWith(".B ", StringComparison.Ordinal))
            .SelectMany(line => line[3..]
                .Replace("\\-", "-", StringComparison.Ordinal)
                .Split([',', ' '], StringSplitOptions.RemoveEmptyEntries))
            .Where(IsExitCode)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

    private static IReadOnlyList<string> HelpExitCodes(string text) =>
        Section(text, "EXIT CODES", "EXAMPLES")
            .Where(line => line.StartsWith("  ", StringComparison.Ordinal) && !line.StartsWith("   ", StringComparison.Ordinal))
            .Select(line => line.Trim().Split(' ')[0])
            .Where(IsExitCode)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

    private static bool IsExitCode(string token) =>
        System.Text.RegularExpressions.Regex.IsMatch(token, "^[0-9]+(-[0-9]+)?$");

    private static IEnumerable<string> Options(string line)
    {
        var normalized = line.Replace("\\-", "-", StringComparison.Ordinal);
        foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(normalized, "--([a-z][a-z-]*)"))
        {
            yield return "--" + match.Groups[1].Value;
        }
    }

    private static IEnumerable<string> Section(string text, string start, string end)
    {
        var inside = false;
        foreach (var line in text.Split('\n'))
        {
            if (!inside)
            {
                if (line == start)
                {
                    inside = true;
                }

                continue;
            }

            if (line == end)
            {
                yield break;
            }

            yield return line;
        }
    }

    private static string RepositoryFile(string relativePath)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Scripts.slnx")))
            {
                return Path.Combine(directory.FullName, relativePath);
            }
        }

        throw new InvalidOperationException("repository root not found from " + AppContext.BaseDirectory);
    }
}
