// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Core;

namespace Scripts.Checker.Tests;

public sealed class TopLevelReturnTests
{
    private static CheckResult Check(string text) => Checking.Check(text);

    [Fact]
    public void A_secret_cannot_be_returned_at_top_level()
    {
        var result = Check("let key = crypto.random_key(16)?\nreturn key");

        Assert.Equal(ErrorCodes.Type0054, Assert.Single(result.Errors).Code);
    }

    [Fact]
    public void A_kem_sealed_record_cannot_be_returned_at_top_level()
    {
        var result = Check("let key = crypto.kem_generate(\"ml_kem_768\")?\nreturn crypto.kem_encapsulate(crypto.kem_public_key(key)?)?");

        Assert.Equal(ErrorCodes.Type0054, Assert.Single(result.Errors).Code);
    }

    [Fact]
    public void A_record_with_a_secret_field_cannot_be_returned_at_top_level()
    {
        var result = Check("record Box { s: secret }\nlet key = crypto.random_key(16)?\nreturn Box(s = key)");

        Assert.Equal(ErrorCodes.Type0054, Assert.Single(result.Errors).Code);
    }

    [Fact]
    public void A_record_of_json_values_can_be_returned_at_top_level()
    {
        var result = Check("record Point { x: integer, y: integer }\nreturn Point(x = 1, y = 2)");

        Assert.Empty(result.Errors);
    }
}
