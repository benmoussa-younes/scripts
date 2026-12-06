namespace Scripts.Core;

/// <summary>The TLS floor of a network policy: 1.2 is the default, 1.3 is the one upward choice.</summary>
public enum TlsMinimumVersion
{
    Tls12,
    Tls13,
}

/// <summary>One allowlisted endpoint: a DNS name or an IP literal and its TCP port.</summary>
public sealed record NetworkEndpoint(string Host, int Port);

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

    /// <summary>The largest response body a <c>bytes</c> value can hold (2^28).</summary>
    public const long MaximumBodyLimitBytes = 268435456;

    /// <summary>One day, so a policy cannot turn a timeout into an unbounded wait.</summary>
    public const long MaximumTimeoutMilliseconds = 86400000;

    public const int MaximumRedirectCount = 100;

    public static readonly NetworkPolicy None = new(
        [],
        TlsMinimumVersion.Tls12,
        DefaultConnectTimeoutMilliseconds,
        DefaultTotalTimeoutMilliseconds,
        DefaultBodyLimitBytes,
        DefaultMaximumRedirects,
        false);

    private readonly NetworkEndpoint[] allow;
    private readonly int[] allowedPorts;

    public NetworkPolicy(
        IReadOnlyList<NetworkEndpoint> allow,
        TlsMinimumVersion tlsMinimumVersion,
        long connectTimeoutMilliseconds,
        long totalTimeoutMilliseconds,
        long bodyLimitBytes,
        int maximumRedirects,
        bool allowCrossHostRedirects)
    {
        this.allow = [.. allow];
        allowedPorts = [.. this.allow.Select(endpoint => endpoint.Port).Distinct().Order()];
        TlsMinimumVersion = tlsMinimumVersion;
        ConnectTimeoutMilliseconds = connectTimeoutMilliseconds;
        TotalTimeoutMilliseconds = totalTimeoutMilliseconds;
        BodyLimitBytes = bodyLimitBytes;
        MaximumRedirects = maximumRedirects;
        AllowCrossHostRedirects = allowCrossHostRedirects;
    }

    public IReadOnlyList<NetworkEndpoint> Allow => allow;

    public TlsMinimumVersion TlsMinimumVersion { get; }

    public long ConnectTimeoutMilliseconds { get; }

    public long TotalTimeoutMilliseconds { get; }

    public long BodyLimitBytes { get; }

    public int MaximumRedirects { get; }

    public bool AllowCrossHostRedirects { get; }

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
}
