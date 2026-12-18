// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Core;

namespace Scripts.Runtime.Tests.InterpreterRuns;

public sealed class SlotResolutionTests
{
    [Fact]
    public void Top_level_variables_are_read_and_written_through_slots()
    {
        var output = InterpreterHarness.Output(
            """
            let mutable total = 0
            let mutable i = 0
            while i < 10 {
                total += i
                i += 1
            }
            io.write_standard_output_line("{total}")
            """);

        Assert.Equal("45\n", output);
    }

    [Fact]
    public void Function_parameters_and_body_locals_are_read_through_slots()
    {
        var output = InterpreterHarness.Output(
            """
            function add(a: integer, b: integer) -> integer {
                let sum = a + b
                return sum
            }
            io.write_standard_output_line("{add(20, 22)}")
            """);

        Assert.Equal("42\n", output);
    }

    [Fact]
    public void A_lambda_parameter_is_read_through_a_slot()
    {
        var output = InterpreterHarness.Output(
            """
            let double = (x: integer) => x * 2
            io.write_standard_output_line("{double(21)}")
            """);

        Assert.Equal("42\n", output);
    }

    [Fact]
    public void A_nested_block_writes_the_enclosing_slotted_binding()
    {
        var output = InterpreterHarness.Output(
            """
            let mutable total = 1
            if total == 1 {
                total += 41
            }
            io.write_standard_output_line("{total}")
            """);

        Assert.Equal("42\n", output);
    }

    [Fact]
    public void A_block_local_slot_keeps_the_outer_binding_visible()
    {
        var output = InterpreterHarness.Output(
            """
            let mutable outer = 40
            if outer == 40 {
                let extra = 2
                outer += extra
            }
            io.write_standard_output_line("{outer}")
            """);

        Assert.Equal("42\n", output);
    }

    [Fact]
    public void A_closure_reads_a_slotted_capture()
    {
        var output = InterpreterHarness.Output(
            """
            function make_counter() -> function() -> integer {
                let mutable count = 0
                function bump() -> integer {
                    count += 1
                    return count
                }
                return bump
            }
            let counter = make_counter()
            io.write_standard_output_line("{counter()} {counter()} {counter()}")
            """);

        Assert.Equal("1 2 3\n", output);
    }

    [Fact]
    public void A_recursive_function_reads_its_slotted_parameter()
    {
        var output = InterpreterHarness.Output(
            """
            function sum_to(n: integer) -> integer {
                if n <= 0 {
                    return 0
                }
                return n + sum_to(n - 1)
            }
            io.write_standard_output_line("{sum_to(10)}")
            """);

        Assert.Equal("55\n", output);
    }

    [Fact]
    public void A_match_arm_without_a_binding_writes_the_enclosing_slot()
    {
        var output = InterpreterHarness.Output(
            """
            let mutable total = 1
            match total {
                1 => {
                    total += 41
                }
                _ => {}
            }
            io.write_standard_output_line("{total}")
            """);

        Assert.Equal("42\n", output);
    }

    [Fact]
    public void A_match_arm_with_a_local_keeps_the_outer_slot_visible()
    {
        var output = InterpreterHarness.Output(
            """
            let mutable total = 0
            match 1 {
                1 => {
                    let add = 42
                    total += add
                }
                _ => {}
            }
            io.write_standard_output_line("{total}")
            """);

        Assert.Equal("42\n", output);
    }

    [Fact]
    public void A_loop_body_slot_is_captured_per_iteration()
    {
        var output = InterpreterHarness.Output(
            """
            let callbacks: list<function() -> integer> = []
            for i in range(0, 3) {
                let value = i * 10
                callbacks.append(() => value)
            }
            io.write_standard_output_line("{callbacks[0]()} {callbacks[1]()} {callbacks[2]()}")
            """);

        Assert.Equal("0 10 20\n", output);
    }

    [Fact]
    public void A_nested_function_mutates_a_captured_slot()
    {
        var output = InterpreterHarness.Output(
            """
            function outer(start: integer) -> integer {
                let mutable total = start
                function add(step: integer) -> integer {
                    total += step
                    return total
                }
                return add(1) + add(2)
            }
            io.write_standard_output_line("{outer(10)}")
            """);

        Assert.Equal("24\n", output);
    }

    [Fact]
    public void A_deeply_captured_slot_decodes_its_index()
    {
        var output = InterpreterHarness.Output(
            """
            function outer() -> integer {
                let first = 1
                let second = 2
                function middle() -> integer {
                    function inner() -> integer {
                        return first + second
                    }
                    return inner()
                }
                return middle()
            }
            io.write_standard_output_line("{outer()}")
            """);

        Assert.Equal("3\n", output);
    }

    [Fact]
    public void A_captured_mutable_slot_is_written_by_index()
    {
        var output = InterpreterHarness.Output(
            """
            function outer() -> integer {
                let mutable zero = 0
                let mutable target = 10
                function add(step: integer) -> integer {
                    target += step
                    return target
                }
                return add(5) + zero
            }
            io.write_standard_output_line("{outer()}")
            """);

        Assert.Equal("15\n", output);
    }

    [Fact]
    public void A_for_variable_is_read_through_a_slot()
    {
        var output = InterpreterHarness.Output(
            """
            let mutable total = 0
            for value in range(0, 5) {
                total += value
            }
            io.write_standard_output_line("{total}")
            """);

        Assert.Equal("10\n", output);
    }

    [Fact]
    public void A_for_body_local_shares_the_iteration_frame()
    {
        var output = InterpreterHarness.Output(
            """
            let mutable result = 0
            for value in range(0, 3) {
                let doubled = value * 2
                result += doubled
            }
            io.write_standard_output_line("{result}")
            """);

        Assert.Equal("6\n", output);
    }

    [Fact]
    public void An_unbound_for_variable_still_opens_a_frame_for_a_body_local()
    {
        var output = InterpreterHarness.Output(
            """
            let mutable count = 0
            for _ in range(0, 3) {
                let step = 1
                count += step
            }
            io.write_standard_output_line("{count}")
            """);

        Assert.Equal("3\n", output);
    }

    [Fact]
    public void An_unbound_for_variable_without_body_bindings_shares_the_enclosing_frame()
    {
        var output = InterpreterHarness.Output(
            """
            let mutable total = 0
            for _ in range(0, 3) {
                total += 1
            }
            io.write_standard_output_line("{total}")
            """);

        Assert.Equal("3\n", output);
    }

    [Fact]
    public void A_lambda_captures_a_slotted_parameter()
    {
        var output = InterpreterHarness.Output(
            """
            function make_adder(base: integer) -> function(integer) -> integer {
                return (x: integer) => x + base
            }
            io.write_standard_output_line("{make_adder(40)(2)}")
            """);

        Assert.Equal("42\n", output);
    }

    [Fact]
    public void A_lambda_captures_a_mutable_script_variable()
    {
        var output = InterpreterHarness.Output(
            """
            let mutable base = 10
            let add = (x: integer) => x + base
            io.write_standard_output_line("{add(32)}")
            """);

        Assert.Equal("42\n", output);
    }

    [Fact]
    public void A_lambda_block_body_reads_a_parameter_by_name()
    {
        var output = InterpreterHarness.Output(
            """
            let compute = (x: integer) => {
                let doubled = x * 2
                doubled + 1
            }
            io.write_standard_output_line("{compute(20)}")
            """);

        Assert.Equal("41\n", output);
    }
}
