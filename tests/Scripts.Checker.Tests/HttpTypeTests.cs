// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace Scripts.Checker.Tests;

public sealed class HttpTypeTests
{
    [Fact]
    public void A_secret_header_value_cannot_be_interpolated()
    {
        Checking.AssertMarked("""
            let header = http.header("accept", crypto.secret_from_bytes("x".to_bytes()))
            io.write_standard_output_line("{‸header.value}")
            """, "SCRIPTS-TYPE-0023");
    }

    [Fact]
    public void An_http_request_cannot_be_returned_at_top_level()
    {
        Checking.AssertMarked("""
            let request = http.new_request("GET", "https://example.com")
            return ‸request
            """, "SCRIPTS-TYPE-0054");
    }
}
