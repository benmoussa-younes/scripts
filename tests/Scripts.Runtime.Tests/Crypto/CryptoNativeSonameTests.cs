// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Runtime.Crypto;

namespace Scripts.Runtime.Tests.Crypto;

public sealed class CryptoNativeSonameTests
{
    [Fact]
    public void Soname_selection_orders_numbered_libraries_highest_first_and_ignores_other_files()
    {
        string[] entries =
        [
            "libsodium.so",
            "libsodium.so.",
            "libsodium.so.9",
            "libsodium.so.23",
            "libsodium.so.26",
            "libsodium.so.26.4.0",
            "libsodium.so.100",
            "libsodium.so.dbg",
            "libsodium.a",
            "libcrypto.so.3",
        ];

        var ordered = CryptoNative.OrderSonameFiles(entries);

        Assert.Equal(["libsodium.so.100", "libsodium.so.26", "libsodium.so.23", "libsodium.so.9"], ordered);
    }

    [Fact]
    public void Soname_selection_is_empty_when_no_numbered_library_exists()
    {
        var ordered = CryptoNative.OrderSonameFiles(["libsodium.so", "libsodium.a"]);

        Assert.Empty(ordered);
    }
}
