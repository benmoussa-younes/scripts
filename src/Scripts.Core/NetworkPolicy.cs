// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Net;

namespace Scripts.Core;

/// <summary>The TLS floor of a network policy: 1.2 is the default, 1.3 is the one upward choice.</summary>
public enum TlsMinimumVersion
{
    Tls12,
    Tls13,
}

/// <summary>Certificate revocation checking is off or uses the policy's signed CRLs; there is no online mode.</summary>
public enum CrlRevocationMode
{
    None,
    Offline,
}

/// <summary>One allowlisted endpoint: a DNS name or an IP literal and its TCP port.</summary>
public sealed record NetworkEndpoint(string Host, int Port);

/// <summary>
/// One allowlisted endpoint with the addresses resolved once at policy load. <see cref="IsLiteral"/>
/// records the explicit-IP waiver of the public-address rule.
/// </summary>
public sealed record NetworkPin(NetworkEndpoint Endpoint, IReadOnlyList<IPAddress> Addresses, bool IsLiteral);

/// <summary>The bounds of the in-memory cookie jar: total cookies and total stored bytes.</summary>
public sealed record CookieSettings(int Maximum, int MaximumBytes);

/// <summary>The content codings the client may negotiate and decode; the policy chooses the subset.</summary>
public sealed class DecompressionSettings
{
    private static readonly string[] KnownEncodings = ["gzip", "deflate", "br"];

    public static readonly DecompressionSettings EnabledAll = new(true, KnownEncodings);
    public static readonly DecompressionSettings Disabled = new(false, []);

    public DecompressionSettings(bool isEnabled, IReadOnlyList<string> encodings)
    {
        IsEnabled = isEnabled;
        Encodings = new HashSet<string>(encodings, StringComparer.Ordinal);
        var methods = DecompressionMethods.None;
        if (isEnabled)
        {
            if (Encodings.Contains("gzip"))
            {
                methods |= DecompressionMethods.GZip;
            }

            if (Encodings.Contains("deflate"))
            {
                methods |= DecompressionMethods.Deflate;
            }

            if (Encodings.Contains("br"))
            {
                methods |= DecompressionMethods.Brotli;
            }
        }

        Methods = methods;
    }

    public bool IsEnabled { get; }

    public IReadOnlySet<string> Encodings { get; }

    /// <summary>The handler flags for the enabled subset; <see cref="DecompressionMethods.None"/> when disabled.</summary>
    public DecompressionMethods Methods { get; }
}


/// <summary>
/// The validated <c>network</c> object of a policy (schema 1). An empty allowlist means no
/// network; the runtime never falls back to an ambient one.
/// </summary>
public sealed class NetworkPolicy
{
    public const long DefaultConnectTimeoutMilliseconds = 5000;
    public const long DefaultTotalTimeoutMilliseconds = 30000;
    public const long DefaultBodyLimitBytes = 8 * 1024 * 1024;
    public const int DefaultMaximumRedirects = 5;
    public const int DefaultCookieMaximum = 128;
    public const int MinimumCookieMaximum = 1;
    public const int MaximumCookieMaximum = 1024;
    public const int DefaultCookieMaximumBytes = 64 * 1024;
    public const int MinimumCookieMaximumBytes = 1024;
    public const int MaximumCookieMaximumBytes = 1024 * 1024;

    /// <summary>The largest response body a <c>bytes</c> value can hold (2^28).</summary>
    public const long MaximumBodyLimitBytes = 268435456;

    /// <summary>One day, so a policy cannot turn a timeout into an unbounded wait.</summary>
    public const long MaximumTimeoutMilliseconds = 86400000;

    public const int MaximumRedirectCount = 100;

    public static readonly NetworkPolicy None = new(
        [],
        [],
        TlsMinimumVersion.Tls12,
        DefaultConnectTimeoutMilliseconds,
        DefaultTotalTimeoutMilliseconds,
        DefaultBodyLimitBytes,
        DefaultMaximumRedirects,
        false);

    private readonly NetworkEndpoint[] allow;
    private readonly NetworkPin[] pins;
    private readonly int[] allowedPorts;

    public NetworkPolicy(
        IReadOnlyList<NetworkEndpoint> allow,
        IReadOnlyList<NetworkPin> pins,
        TlsMinimumVersion tlsMinimumVersion,
        long connectTimeoutMilliseconds,
        long totalTimeoutMilliseconds,
        long bodyLimitBytes,
        int maximumRedirects,
        bool allowCrossHostRedirects,
        CrlRevocationMode revocationMode = CrlRevocationMode.None,
        IReadOnlyList<CrlData>? crls = null,
        bool revocationRequired = false,
        CookieSettings? cookies = null,
        DecompressionSettings? decompression = null)
    {
        this.allow = [.. allow];
        this.pins = [.. pins];
        allowedPorts = [.. this.allow.Select(endpoint => endpoint.Port).Distinct().Order()];
        TlsMinimumVersion = tlsMinimumVersion;
        ConnectTimeoutMilliseconds = connectTimeoutMilliseconds;
        TotalTimeoutMilliseconds = totalTimeoutMilliseconds;
        BodyLimitBytes = bodyLimitBytes;
        MaximumRedirects = maximumRedirects;
        AllowCrossHostRedirects = allowCrossHostRedirects;
        RevocationMode = revocationMode;
        Crls = crls is null ? [] : [.. crls];
        RevocationRequired = revocationRequired;
        Cookies = cookies;
        Decompression = decompression ?? DecompressionSettings.EnabledAll;
    }

    public IReadOnlyList<NetworkEndpoint> Allow => allow;

    /// <summary>The addresses each allowlisted endpoint resolved to at policy load.</summary>
    public IReadOnlyList<NetworkPin> Pins => pins;

    public TlsMinimumVersion TlsMinimumVersion { get; }

    public long ConnectTimeoutMilliseconds { get; }

    public long TotalTimeoutMilliseconds { get; }

    public long BodyLimitBytes { get; }

    public int MaximumRedirects { get; }

    public bool AllowCrossHostRedirects { get; }

    /// <summary>Offline CRL checking; <see cref="CrlRevocationMode.None"/> keeps the chain/hostname check only.</summary>
    public CrlRevocationMode RevocationMode { get; }

    /// <summary>The signed CRLs read at policy load; empty when revocation is off.</summary>
    public IReadOnlyList<CrlData> Crls { get; }

    /// <summary>When true, a chain element without a valid CRL is refused; otherwise it is accepted (soft fail).</summary>
    public bool RevocationRequired { get; }

    /// <summary>The cookie-jar bounds; null means no jar and no script cookie handling.</summary>
    public CookieSettings? Cookies { get; }

    /// <summary>The content codings the client may decode; enabled with all three by default.</summary>
    public DecompressionSettings Decompression { get; }

    public bool IsEnabled => allow.Length > 0;

    /// <summary>The distinct TCP ports Landlock must allow, in ascending order.</summary>
    public IReadOnlyList<int> AllowedPorts => allowedPorts;

    /// <summary>The allowlist entry for a normalized host and port, or null when the host is not allowed.</summary>
    public NetworkEndpoint? FindEndpoint(string normalizedHost, int port)
    {
        foreach (var endpoint in allow)
        {
            if (endpoint.Port == port && string.Equals(endpoint.Host, normalizedHost, StringComparison.Ordinal))
            {
                return endpoint;
            }
        }

        return null;
    }

    /// <summary>The pinned addresses for a normalized host and port, or null when the host is not allowed.</summary>
    public NetworkPin? FindPin(string normalizedHost, int port)
    {
        foreach (var pin in pins)
        {
            if (pin.Endpoint.Port == port && string.Equals(pin.Endpoint.Host, normalizedHost, StringComparison.Ordinal))
            {
                return pin;
            }
        }

        return null;
    }
}
