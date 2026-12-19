// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Runtime.Tests.Pure;

namespace Scripts.Runtime.Tests.InterpreterRuns;

public sealed class InterpreterFrameAndCallbackTests
{
    [Fact]
    public void Pooled_three_argument_frames_preserve_recursive_results()
    {
        const string program = """
            function accumulate(limit: integer, first: integer, second: integer) -> integer {
                let doubled = first * 2
                if limit == 0 {
                    return doubled + second
                }
                return accumulate(limit - 1, second, doubled + second)
            }
            let mutable total = 0
            for value in range(0, 10) {
                total += accumulate(5, value, 1)
            }
            io.write_standard_output_line("{total}")
            """;

        Assert.Equal("2320\n", InterpreterHarness.Output(program));
    }

    [Fact]
    public void Closure_free_lambda_reuses_local_slots_without_leaking_values()
    {
        const string program = """
            let scale = (value: integer) => {
                let doubled = value * 2
                doubled + 3
            }
            let total = [1, 2, 3].transform(scale).fold(0, (acc, value) => acc + value)
            io.write_standard_output_line("{total}")
            """;

        Assert.Equal("21\n", InterpreterHarness.Output(program));
    }

    [Fact]
    public void Impure_callback_mutating_the_receiver_iterates_the_snapshot()
    {
        const string program = """
            let mutable items = [1, 2, 3]
            let mutable observed: list<integer> = []
            let grow_and_keep = (value: integer) => {
                observed.append(value)
                items.append(value + 10)
                true
            }
            let kept = items.filter(grow_and_keep)
            let shown = observed.transform(value => "{value}").join(",")
            io.write_standard_output_line("{kept.length()} {items.length()} {shown}")
            """;

        Assert.Equal("3 6 1,2,3\n", InterpreterHarness.Output(program));
    }

    [Fact]
    public void Pure_callback_filters_without_changing_the_receiver()
    {
        const string program = """
            let mutable items = [1, 2, 3, 4]
            let kept = items.filter(value => value % 2 == 0)
            io.write_standard_output_line("{kept.length()} {items.length()}")
            """;

        Assert.Equal("2 4\n", InterpreterHarness.Output(program));
    }

    [Fact]
    public void Pure_string_helpers_match_unicode_and_ascii_cases()
    {
        var parts = PureTestSupport.ToTexts(PureTestSupport.Call(
            "string.split",
            PureTestSupport.Text("A,B,,C"),
            PureTestSupport.Text(",")));
        var uppercased = ((StringValue)PureTestSupport.Call(
            "string.uppercased",
            PureTestSupport.Text("héllo"))).Text;
        var lowercased = ((StringValue)PureTestSupport.Call(
            "string.lowercased",
            PureTestSupport.Text("HELLO"))).Text;

        Assert.Equal(["A", "B", "", "C"], parts);
        Assert.Equal("HÉLLO", uppercased);
        Assert.Equal("hello", lowercased);
    }
}
