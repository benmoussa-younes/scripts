// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace Scripts.EndToEnd.Tests;

public sealed class RecordNameCollisionEndToEndTests
{
    [Fact]
    public void Private_records_with_the_same_name_in_modules_construct_normally()
    {
        var directory = ScriptsProcess.NewTemporaryDirectory();
        try
        {
            ScriptsProcess.WriteScript(directory, "a.scs", """
                record State {
                    value: integer
                }
                public function describe_a() -> string {
                    let state = State(value = 7)
                    return "a {state.value}"
                }
                """);
            ScriptsProcess.WriteScript(directory, "b.scs", """
                record State {
                    label: string
                }
                public function describe_b() -> string {
                    let state = State(label = "x")
                    return "b {state.label}"
                }
                """);
            var main = ScriptsProcess.WriteScript(directory, "main.scs", """
                import "a.scs" as a
                import "b.scs" as b
                io.write_standard_output_line("{a.describe_a()} {b.describe_b()}")
                """);

            var result = ScriptsProcess.Run("run", "--no-warnings", main);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("a 7 b x\n", result.StandardOutput);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Duplicate_record_names_used_by_from_json_fail_loudly()
    {
        var directory = ScriptsProcess.NewTemporaryDirectory();
        try
        {
            ScriptsProcess.WriteScript(directory, "a.scs", """
                public record Inner {
                    value: integer
                }
                public record AOuter {
                    inner: Inner
                }
                public function decode_a(text: string) -> result<AOuter, error> {
                    return AOuter.from_json(text)
                }
                """);
            ScriptsProcess.WriteScript(directory, "b.scs", """
                public record Inner {
                    label: string
                }
                public record BOuter {
                    inner: Inner
                }
                public function decode_b(text: string) -> result<BOuter, error> {
                    return BOuter.from_json(text)
                }
                """);
            var main = ScriptsProcess.WriteScript(directory, "main.scs", """
                import "a.scs" as a
                import "b.scs" as b
                match a.decode_a("1") {
                    ok(_) => io.write_standard_output_line("a ok")
                    error(_) => io.write_standard_output_line("a error")
                }
                match b.decode_b("1") {
                    ok(_) => io.write_standard_output_line("b ok")
                    error(_) => io.write_standard_output_line("b error")
                }
                """);

            var result = ScriptsProcess.Run("run", "--no-warnings", main);

            Assert.Equal(254, result.ExitCode);
            Assert.Contains("internal error", result.StandardError, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
