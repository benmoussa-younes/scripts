// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;
using System.Text.Json;

namespace Scripts.Corpus.Tests;

public sealed class DoctestTests
{
    private static readonly HashSet<string> InvocationDependent = new(StringComparer.Ordinal)
    {
        "process.exit_with_code",
        "process.exit_with_message",
        "process.script_path",
    };

    [Fact]
    public void Every_catalogue_example_runs_and_matches_its_output()
    {
        var binary = BlackboxRunner.Binary;
        using var root = new BlackboxWorkspace("scripts-doctest-describe-");
        var described = BlackboxRunner.Run(binary, ["describe", "--format", "json"], root.Path, 30_000);
        Assert.Equal(0, described.ExitCode);

        using var document = JsonDocument.Parse(described.StandardOutput);
        var failures = new List<string>();
        var count = 0;
        foreach (var function in document.RootElement.GetProperty("functions").EnumerateArray())
        {
            var name = function.GetProperty("qualified_name").GetString()!;
            var example = function.GetProperty("examples")[0];
            var code = example.GetProperty("code").GetString()!;
            var expected = example.GetProperty("output").GetString()!;
            count++;
            if (InvocationDependent.Contains(name))
            {
                continue;
            }

            using var workspace = new BlackboxWorkspace("scripts-doctest-");
            var result = BlackboxRunner.Run(
                binary,
                ["run", "-"],
                workspace.Path,
                30_000,
                Encoding.UTF8.GetBytes(code));
            if (result.ExitCode != 0)
            {
                failures.Add($"{name}: exit {result.ExitCode}: {result.StandardError.Trim()}");
                continue;
            }

            var actual = result.StandardOutput.TrimEnd('\n', '\r');
            var wanted = expected == "(no output)" ? string.Empty : expected.TrimEnd('\n', '\r');
            if (actual != wanted)
            {
                failures.Add($"{name}: expected [{wanted}] but got [{actual}]");
            }
        }

        Assert.True(count >= 240, $"only {count} examples were found");
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }
}
