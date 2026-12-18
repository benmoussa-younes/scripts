// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Net;
using System.Net.Sockets;

namespace Scripts.Core;

/// <summary>
/// Classifies an address as public global unicast. The policy pin refuses every other class
/// unless the allowlist entry is an explicit IP literal: loopback, link-local (including the
/// metadata address), RFC1918, carrier-grade NAT, unique-local, documentation, multicast,
/// unspecified and the IPv4-mapped forms of all of them.
/// </summary>
public static class NetworkAddress
{
    public static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            return IsPublic(address.MapToIPv4());
        }

        var bytes = address.GetAddressBytes();
        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => IsPublicIPv4(bytes),
            AddressFamily.InterNetworkV6 => IsPublicIPv6(bytes),
            _ => false,
        };
    }

    private static bool IsPublicIPv4(byte[] bytes)
    {
        var first = bytes[0];
        var second = bytes[1];
        if (first == 0)
        {
            return false;
        }

        if (first == 10 || first == 127)
        {
            return false;
        }

        if (first == 100 && second is >= 64 and <= 127)
        {
            return false;
        }

        if (first == 169 && second == 254)
        {
            return false;
        }

        if (first == 172 && second is >= 16 and <= 31)
        {
            return false;
        }

        if (first == 192 && second == 168)
        {
            return false;
        }

        if (first == 192 && second == 0 && bytes[2] is 0 or 2)
        {
            return false;
        }

        if (first == 198 && second is 18 or 19)
        {
            return false;
        }

        if (first == 198 && second == 51 && bytes[2] == 100)
        {
            return false;
        }

        if (first == 203 && second == 0 && bytes[2] == 113)
        {
            return false;
        }

        // 224.0.0.0/4 is multicast, 240.0.0.0/4 is reserved and includes the broadcast.
        return first < 224;
    }

    private static bool IsPublicIPv6(byte[] bytes)
    {
        // ::/8 is reserved; :: and ::1 are the unspecified and loopback forms.
        if (bytes[0] == 0)
        {
            return false;
        }

        if (bytes[0] == 0xfe && (bytes[1] & 0xc0) == 0x80)
        {
            return false;
        }

        if ((bytes[0] & 0xfe) == 0xfc)
        {
            return false;
        }

        if (bytes[0] == 0xff)
        {
            return false;
        }

        if (bytes[0] == 0x20 && bytes[1] == 0x01)
        {
            // 2001::/23 is the IETF protocol-assignment block: Teredo, ORCHID,
            // benchmarking, AS112 and the other special-purpose anycasts.
            if (bytes[2] < 0x02)
            {
                return false;
            }

            // 2001:db8::/32 is documentation.
            if (bytes[2] == 0x0d && bytes[3] == 0xb8)
            {
                return false;
            }
        }

        // 6to4 (2002::/16) embeds an IPv4 address, and 3fff::/20 is documentation.
        if (bytes[0] == 0x20 && bytes[1] == 0x02)
        {
            return false;
        }

        if (bytes[0] == 0x3f && bytes[1] == 0xff && (bytes[2] & 0xf0) == 0x00)
        {
            return false;
        }

        return true;
    }
}
