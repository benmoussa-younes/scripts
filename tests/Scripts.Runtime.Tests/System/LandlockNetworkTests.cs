// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Runtime.Platform;

namespace Scripts.Runtime.Tests.SystemFunctions;

public sealed class LandlockNetworkTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void A_network_policy_requires_abi_four_and_fails_closed_below_it(int abi)
    {
        Assert.False(NativeSandbox.TryGetNetworkAccess(abi, networkEnabled: true, out var access, out var reason));
        Assert.Equal(0UL, access);
        Assert.Contains("ABI 4", reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void Abi_four_and_later_carry_the_connect_tcp_access(int abi)
    {
        Assert.True(NativeSandbox.TryGetNetworkAccess(abi, networkEnabled: true, out var access, out var reason), reason);
        Assert.Equal(1UL << 1, access);
    }

    [Fact]
    public void A_policy_without_network_needs_no_network_access()
    {
        Assert.True(NativeSandbox.TryGetNetworkAccess(abi: 1, networkEnabled: false, out var access, out var reason), reason);
        Assert.Equal(0UL, access);
    }
}
