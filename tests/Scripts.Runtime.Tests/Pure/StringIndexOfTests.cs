// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using static Scripts.Runtime.Tests.Pure.PureTestSupport;

namespace Scripts.Runtime.Tests.Pure;

public sealed class StringIndexOfTests
{
    [Theory]
    [InlineData("abc", "b", 1L)]
    [InlineData("abc", "abc", 0L)]
    [InlineData("a😀b", "😀", 1L)]
    [InlineData("a😀b", "b", 2L)]
    [InlineData("éx", "x", 1L)]
    public void IndexOf_counts_unicode_scalars_with_ascii_fast_path(string text, string search, long expected) =>
        Assert.Equal(Integer(expected), OkPayload(Call("string.index_of", Text(text), Text(search))));
}
