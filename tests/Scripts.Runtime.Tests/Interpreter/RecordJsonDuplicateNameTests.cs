// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Core;

namespace Scripts.Runtime.Tests.InterpreterRuns;

public sealed class RecordJsonDuplicateNameTests
{
    [Fact]
    public void Duplicate_record_names_across_modules_fail_loudly()
    {
        const string main = """
            import "a.scs" as a
            import "b.scs" as b
            let first = a.decode_a("1")
            let second = b.decode_b("1")
            """;
        const string a = """
            public record Inner {
                value: integer
            }
            public record AOuter {
                inner: Inner
            }
            public function decode_a(text: string) -> result<AOuter, error> {
                return AOuter.from_json(text)
            }
            """;
        const string b = """
            public record Inner {
                label: string
            }
            public record BOuter {
                inner: Inner
            }
            public function decode_b(text: string) -> result<BOuter, error> {
                return BOuter.from_json(text)
            }
            """;
        var program = InterpreterHarness.Load(main, ("/a.scs", a), ("/b.scs", b));
        var record = program.Modules
            .SelectMany(file => file.Program.Statements.OfType<RecordDeclaration>())
            .Single(declaration => declaration.Name == "AOuter");
        var error = Assert.Throws<ArgumentException>(() => RecordJson.Decode("1", record, program));
        Assert.Contains("same key", error.Message, StringComparison.OrdinalIgnoreCase);
    }
}
