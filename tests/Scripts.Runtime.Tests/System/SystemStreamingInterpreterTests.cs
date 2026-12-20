// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Runtime.Tests.InterpreterRuns;

namespace Scripts.Runtime.Tests.SystemFunctions;

[Collection(SystemTestCollection.Name)]
public sealed class SystemStreamingInterpreterTests
{
    [Fact]
    public void For_each_chunk_runs_the_direct_owned_callback_path()
    {
        using var workspace = new SystemTestWorkspace();
        var file = workspace.Combine("data.bin");
        File.WriteAllBytes(file, [1, 2, 3, 4, 5]);
        var script = """
            function visit_chunk(chunk: bytes) -> result<unit, error> {
                io.write_standard_output_line("{chunk.length()}")
                return ok()
            }
            let target = process.arguments()[0].to_path()
            filesystem.for_each_chunk(target, 2, visit_chunk)?
            io.write_standard_output_line("done")
            """;
        var run = InterpreterHarness.RunWithArguments(script, [file]);
        Assert.Equal(0, run.ExitCode);
        Assert.Null(run.Outcome.Failure);
        Assert.Equal(InterpreterHarness.Lines("2", "2", "1", "done"), run.StandardOutput);
    }

    [Fact]
    public void For_each_entry_runs_the_direct_owned_callback_path()
    {
        using var workspace = new SystemTestWorkspace();
        var root = workspace.Combine("tree");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "a.txt"), "x");
        var script = """
            function visit_entry(entry: directory_entry) -> result<unit, error> {
                io.write_standard_output_line("{entry.path.base_name()} {entry.kind}")
                return ok()
            }
            let target = process.arguments()[0].to_path()
            let skipped = filesystem.for_each_entry(target, visit_entry)?
            io.write_standard_output_line("skipped {skipped.length()}")
            """;
        var run = InterpreterHarness.RunWithArguments(script, [root]);
        Assert.Equal(0, run.ExitCode);
        Assert.Null(run.Outcome.Failure);
        Assert.Equal(InterpreterHarness.Lines("a.txt file", "skipped 0"), run.StandardOutput);
    }
}
