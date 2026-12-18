// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace Scripts.EndToEnd.Tests;

public sealed class ClosedStandardInputEndToEndTests
{
    [Fact]
    public void A_file_standard_input_is_fed_when_bcs_standard_input_is_closed()
    {
        var directory = ScriptsProcess.NewTemporaryDirectory();
        try
        {
            File.WriteAllText(Path.Combine(directory, "input.txt"), "contenu\n");
            var cat = Path.Combine(directory, "cat");
            File.Copy("/bin/cat", cat, overwrite: true);
            File.SetUnixFileMode(cat, (UnixFileMode)Convert.ToInt32("755", 8));
            var script = ScriptsProcess.WriteScript(
                directory,
                "closed-stdin.scs",
                $$"""
                let outcome = process.run(process.request("{{cat}}", []).with_standard_input_from_file(p"input.txt"))?
                io.write_standard_output(outcome.standard_output)
                """);

            var result = ScriptsProcess.RunWithClosedStandardInput(directory, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("contenu\n", result.StandardOutput);
            Assert.Equal(string.Empty, result.StandardError);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
