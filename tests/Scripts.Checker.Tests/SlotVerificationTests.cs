// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Core;

namespace Scripts.Checker.Tests;

public sealed class SlotVerificationTests
{
    [Fact]
    public void A_depth_zero_slot_is_verified()
    {
        Assert.True(SlotEncoding.RequiresVerification(SlotEncoding.Pack(0, 0)));
    }

    [Fact]
    public void A_slot_captured_at_depth_one_is_verified()
    {
        Assert.True(SlotEncoding.RequiresVerification(SlotEncoding.Pack(0, 1)));
    }

    [Fact]
    public void A_slot_captured_at_depth_two_is_verified()
    {
        Assert.True(SlotEncoding.RequiresVerification(SlotEncoding.Pack(3, 2)));
    }

    [Fact]
    public void An_unsolved_name_is_not_verified()
    {
        Assert.False(SlotEncoding.RequiresVerification(SlotEncoding.None));
    }

    [Fact]
    public void A_packed_slot_round_trips_its_slot_number()
    {
        Assert.Equal(3, SlotEncoding.SlotOf(SlotEncoding.Pack(3, 2)));
    }
}
