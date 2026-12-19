// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Core;

namespace Scripts.Syntax.Tests;

public sealed class GrammarConformanceTests
{
    [Fact]
    public void Published_grammar_names_every_pattern_and_destructuring_form_the_parser_accepts()
    {
        Parsing.Parse("""
            record Service {
                name: string,
                port: integer
            }

            enum Health {
                healthy,
                degraded
            }

            let service = Service(name = "api", port = 8080)
            let Service { name, port } = service
            let label = match Health.degraded {
                Health.healthy => "ok"
                Health.degraded => "slow"
            }
            let described = match service {
                Service { name, port } => "{name}:{port}"
            }
            let qualified = match Health.degraded {
                lib.Health.healthy => "ok"
                lib.Health.degraded => "slow"
            }
            """);

        Assert.Contains("letStatement | destructuringLetStatement | assignment", Production("statement"), StringComparison.Ordinal);
        Assert.Contains("| recordPattern | enumPattern", Production("pattern"), StringComparison.Ordinal);
        Assert.Contains("recordPattern", Production("destructuringLetStatement"), StringComparison.Ordinal);
    }

    [Fact]
    public void Published_grammar_covers_newline_separators_the_parser_accepts()
    {
        Parsing.Parse("""
            record Service {
                name: string,

                port: integer
            }

            enum Health {
                healthy
                degraded
            }

            let service = Service(name = "api", port = 8080)
            let described = match service {
                Service {
                    name,

                    port
                } => "{name}:{port}"
            }
            let label = match Health.degraded {
                Health.healthy => "ok"
                Health.degraded => "slow"
            }
            """);

        Assert.Contains("fieldSeparator", Production("recordDeclaration"), StringComparison.Ordinal);
        Assert.Contains("fieldSeparator", Production("enumDeclaration"), StringComparison.Ordinal);
        Assert.Contains("fieldSeparator", Production("recordPattern"), StringComparison.Ordinal);
        Assert.Contains("( ',' | NL ) , { NL }", Production("fieldSeparator"), StringComparison.Ordinal);
    }

    private static string Production(string name)
    {
        var start = GrammarData.Ebnf.IndexOf("\n" + name, StringComparison.Ordinal);
        Assert.True(start >= 0, "missing production " + name);
        var end = GrammarData.Ebnf.IndexOf(';', start);
        Assert.True(end > start, "unterminated production " + name);
        return GrammarData.Ebnf[(start + 1)..(end + 1)];
    }
}
