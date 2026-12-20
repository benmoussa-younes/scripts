// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Core;

namespace Scripts.Checker.Tests;

public sealed class ErrorKindCoverageTests
{
    [Fact]
    public void Every_catalogue_error_kind_belongs_to_the_closed_error_set()
    {
        var known = BuiltinTypes.KindsOf("error")!.ToHashSet(StringComparer.Ordinal);
        var missing = StdlibCatalog.All
            .SelectMany(entry => entry.ErrorKinds)
            .Where(kind => !known.Contains(kind))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Empty(missing);
    }

    [Theory]
    [InlineData("authentication_failed")]
    [InlineData("invalid_key_length")]
    [InlineData("invalid_length")]
    [InlineData("invalid_nonce_length")]
    [InlineData("released_secret")]
    [InlineData("unsupported_algorithm")]
    [InlineData("unsupported_platform")]
    public void Crypto_error_kinds_are_accepted_in_error_literals_and_comparisons(string kind)
    {
        Checking.AssertClean($"let failure = error(\"{kind}\", \"/x\", \"message\")");
        Checking.AssertClean(
            "let key = crypto.secret_from_bytes(\"x\".to_bytes())\n"
            + "crypto.release(key)\n"
            + "match crypto.secret_to_bytes(key) {\n"
            + "    ok(_) => io.write_standard_output_line(\"ok\")\n"
            + $"    error(failure) => {{\n        if failure.kind == \"{kind}\" {{\n            io.write_standard_output_line(\"matched\")\n        }}\n    }}\n"
            + "}\n");
    }
}
