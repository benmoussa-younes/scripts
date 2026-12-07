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
            // Teredo (2001::/32), ORCHIDv2 (2001:20::/28), ORCHID (2001:10::/28)
            // and the documentation prefix (2001:db8::/32).
            if (bytes[2] == 0x00 && bytes[3] == 0x00)
            {
                return false;
            }

            if (bytes[2] == 0x00 && (bytes[3] & 0xf0) is 0x10 or 0x20)
            {
                return false;
            }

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
