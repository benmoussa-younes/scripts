// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace Scripts.Core;

public sealed partial class ScriptsPolicy
{
    private static readonly string[] NetworkKeys = ["allow", "tls", "timeouts", "body_limit_bytes", "redirects", "cookies", "decompression"];
    private static readonly string[] NetworkTlsKeys = ["minimum_version", "revocation", "crl", "revocation_required"];
    private const long MaximumCrlBytes = 16 * 1024 * 1024;
    private static readonly string[] NetworkTimeoutKeys = ["connect_ms", "total_ms"];
    private static readonly string[] NetworkRedirectKeys = ["maximum", "cross_host"];
    private static readonly string[] NetworkAllowKeys = ["host", "port"];
    private static readonly string[] NetworkCookieKeys = ["maximum", "maximum_bytes"];
    private static readonly string[] NetworkDecompressionKeys = ["enabled", "encodings"];

    private sealed record NetworkTlsSettings(
        TlsMinimumVersion Version,
        CrlRevocationMode Revocation,
        IReadOnlyList<string> CrlPaths,
        bool Required);

    /// <summary>
    /// Reads the <c>network</c> object. A missing field and <c>false</c> both deny; <c>true</c>
    /// is refused because it names no host; an object lists the hosts the run may reach.
    /// </summary>
    private bool ReadNetwork(JsonElement root, Func<string, IPAddress[]> resolver, out string reason)
    {
        reason = string.Empty;
        if (!root.TryGetProperty("network", out var network))
        {
            return true;
        }

        if (network.ValueKind == JsonValueKind.False)
        {
            return true;
        }

        if (network.ValueKind == JsonValueKind.True)
        {
            reason = "`network: true` is not supported; use an object with an `allow` list";
            return false;
        }

        if (network.ValueKind != JsonValueKind.Object)
        {
            reason = "`network` must be false or an object";
            return false;
        }

        if (network.TryGetProperty("proxy", out _))
        {
            reason = "`network.proxy` is not supported: the policy file is the only source of network access";
            return false;
        }

        if (!TryRejectUnknown(network, NetworkKeys, "network", out reason))
        {
            return false;
        }

        var endpoints = new List<NetworkEndpoint>();
        if (network.TryGetProperty("allow", out var allow) && !TryReadNetworkAllow(allow, endpoints, out reason))
        {
            return false;
        }

        var tls = new NetworkTlsSettings(TlsMinimumVersion.Tls12, CrlRevocationMode.None, [], false);
        if (network.TryGetProperty("tls", out var tlsElement) && !TryReadNetworkTls(tlsElement, out tls, out reason))
        {
            return false;
        }

        var connectTimeout = NetworkPolicy.DefaultConnectTimeoutMilliseconds;
        var totalTimeout = NetworkPolicy.DefaultTotalTimeoutMilliseconds;
        if (network.TryGetProperty("timeouts", out var timeouts)
            && !TryReadNetworkTimeouts(timeouts, out connectTimeout, out totalTimeout, out reason))
        {
            return false;
        }

        var bodyLimit = NetworkPolicy.DefaultBodyLimitBytes;
        if (network.TryGetProperty("body_limit_bytes", out var bodyLimitElement))
        {
            if (!TryReadPositive(bodyLimitElement, "network.body_limit_bytes", out bodyLimit, out reason))
            {
                return false;
            }

            if (bodyLimit > NetworkPolicy.MaximumBodyLimitBytes)
            {
                reason = $"`network.body_limit_bytes` must be at most {NetworkPolicy.MaximumBodyLimitBytes}";
                return false;
            }
        }

        var maximumRedirects = NetworkPolicy.DefaultMaximumRedirects;
        var crossHostRedirects = false;
        if (network.TryGetProperty("redirects", out var redirects)
            && !TryReadNetworkRedirects(redirects, out maximumRedirects, out crossHostRedirects, out reason))
        {
            return false;
        }

        CookieSettings? cookies = null;
        if (network.TryGetProperty("cookies", out var cookiesElement)
            && !TryReadNetworkCookies(cookiesElement, out cookies, out reason))
        {
            return false;
        }

        var decompression = DecompressionSettings.EnabledAll;
        if (network.TryGetProperty("decompression", out var decompressionElement)
            && !TryReadNetworkDecompression(decompressionElement, out decompression, out reason))
        {
            return false;
        }

        if (endpoints.Count > 0 && allowedPrograms.Count > 0)
        {
            reason = "`network.allow` cannot be combined with a non-empty `process.allow`: an allowed program could bypass the host allowlist";
            return false;
        }

        if (!TryPinNetworkEndpoints(endpoints, resolver, out var pins, out reason))
        {
            return false;
        }

        var crls = new List<CrlData>();
        if (tls.Revocation == CrlRevocationMode.Offline)
        {
            if (tls.Required && tls.CrlPaths.Count == 0)
            {
                reason = "`network.tls.revocation_required` needs at least one `network.tls.crl` path";
                return false;
            }

            var policyDirectory = Path.GetDirectoryName(PolicyPath) ?? Workspace;
            foreach (var crlPath in tls.CrlPaths)
            {
                string resolved;
                try
                {
                    resolved = ResolvePath(crlPath, policyDirectory, Workspace, followLinks: true);
                }
                catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    reason = $"`network.tls.crl` `{crlPath}`: {exception.Message}";
                    return false;
                }

                if (!AllowsReadPath(resolved, followLinks: true))
                {
                    reason = $"`network.tls.crl` `{crlPath}` is outside the policy read roots";
                    return false;
                }

                byte[] crlBytes;
                try
                {
                    var info = new FileInfo(resolved);
                    if (info.Length > MaximumCrlBytes)
                    {
                        reason = $"`network.tls.crl` `{crlPath}` exceeds {MaximumCrlBytes} bytes";
                        return false;
                    }

                    crlBytes = File.ReadAllBytes(resolved);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    reason = $"cannot read `network.tls.crl` `{crlPath}`: {exception.Message}";
                    return false;
                }

                if (crlBytes.Length > MaximumCrlBytes)
                {
                    reason = $"`network.tls.crl` `{crlPath}` exceeds {MaximumCrlBytes} bytes";
                    return false;
                }

                if (!CrlData.TryParse(crlBytes, out var crl, out var crlReason))
                {
                    reason = $"`network.tls.crl` `{crlPath}`: {crlReason}";
                    return false;
                }

                crls.Add(crl);
            }
        }

        NetworkCapability = new NetworkPolicy(
            endpoints,
            pins,
            tls.Version,
            connectTimeout,
            totalTimeout,
            bodyLimit,
            maximumRedirects,
            crossHostRedirects,
            tls.Revocation,
            crls,
            tls.Required,
            cookies,
            decompression);
        return true;
    }

    private static bool TryReadNetworkAllow(JsonElement allow, List<NetworkEndpoint> endpoints, out string reason)
    {
        reason = string.Empty;
        if (allow.ValueKind != JsonValueKind.Array)
        {
            reason = "`network.allow` must be an array of `{host, port}` objects";
            return false;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in allow.EnumerateArray())
        {
            if (endpoints.Count >= MaximumPolicyArrayEntries)
            {
                reason = $"`network.allow` has more than {MaximumPolicyArrayEntries} entries";
                return false;
            }

            if (item.ValueKind != JsonValueKind.Object)
            {
                reason = "`network.allow` entries must be objects";
                return false;
            }

            if (!TryRejectUnknown(item, NetworkAllowKeys, "network.allow entry", out reason))
            {
                return false;
            }

            if (!item.TryGetProperty("host", out var hostElement)
                || hostElement.ValueKind != JsonValueKind.String
                || hostElement.GetString() is not { Length: > 0 } host)
            {
                reason = "`network.allow[].host` must be a non-empty string";
                return false;
            }

            if (!TryNormalizeNetworkHost(host, out var normalizedHost, out reason))
            {
                return false;
            }

            if (!item.TryGetProperty("port", out var portElement)
                || portElement.ValueKind != JsonValueKind.Number
                || !portElement.TryGetInt32(out var port)
                || port is < 1 or > 65535)
            {
                reason = "`network.allow[].port` must be an integer from 1 to 65535";
                return false;
            }

            if (seen.Add(normalizedHost + ":" + port))
            {
                endpoints.Add(new NetworkEndpoint(normalizedHost, port));
            }
        }

        return true;
    }

    /// <summary>
    /// Normalizes an allowed host for exact matching: an IP literal to its canonical text, a DNS
    /// name to lowercase ASCII without the trailing dot. Non-ASCII names are refused because the
    /// build has invariant globalization; write the punycode form instead.
    /// </summary>
    private static bool TryNormalizeNetworkHost(string host, out string normalizedHost, out string reason)
    {
        normalizedHost = string.Empty;
        reason = string.Empty;
        if (host.Contains('\0') || host.Any(char.IsWhiteSpace) || host.Contains('/') || host.Contains('@') || host.Contains('?') || host.Contains('#'))
        {
            reason = $"invalid `network.allow` host `{host}`";
            return false;
        }

        var candidate = host;
        if (candidate.Length > 1 && candidate[0] == '[' && candidate[^1] == ']')
        {
            candidate = candidate[1..^1];
        }

        if (IPAddress.TryParse(candidate, out var address))
        {
            normalizedHost = address.ToString();
            return true;
        }

        if (candidate.EndsWith('.'))
        {
            candidate = candidate[..^1];
        }

        if (candidate.Length == 0
            || !candidate.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '.' or '_')
            || Uri.CheckHostName(candidate) != UriHostNameType.Dns)
        {
            reason = $"invalid `network.allow` host `{host}`";
            return false;
        }

        normalizedHost = candidate.ToLowerInvariant();
        return true;
    }

    /// <summary>
    /// Resolves every allowlisted DNS name once, at policy load, and pins the addresses. A name
    /// that resolves to a loopback, link-local, private, unique-local or metadata address refuses
    /// the run unless the allowlist entry itself is an explicit IP literal; a name that resolves
    /// to nothing refuses it too. A mixed answer is refused as a whole, never filtered down.
    /// </summary>
    private static bool TryPinNetworkEndpoints(
        List<NetworkEndpoint> endpoints,
        Func<string, IPAddress[]> resolver,
        out List<NetworkPin> pins,
        out string reason)
    {
        pins = [];
        reason = string.Empty;
        foreach (var endpoint in endpoints)
        {
            if (IPAddress.TryParse(endpoint.Host, out var literal))
            {
                pins.Add(new NetworkPin(endpoint, [literal], true));
                continue;
            }

            IPAddress[] resolved;
            try
            {
                resolved = resolver(endpoint.Host);
            }
            catch (Exception exception) when (exception is SocketException or ArgumentException or NotSupportedException)
            {
                reason = $"cannot resolve `{endpoint.Host}`: {exception.Message}";
                return false;
            }

            var addresses = new List<IPAddress>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var address in resolved)
            {
                if (address.AddressFamily is not (AddressFamily.InterNetwork or AddressFamily.InterNetworkV6))
                {
                    continue;
                }

                if (!NetworkAddress.IsPublic(address))
                {
                    reason = $"`network.allow` host `{endpoint.Host}` resolves to `{address}`, which is not a public address; list the IP literal explicitly if that is intended";
                    return false;
                }

                if (seen.Add(address.ToString()))
                {
                    addresses.Add(address);
                }
            }

            if (addresses.Count == 0)
            {
                reason = $"`network.allow` host `{endpoint.Host}` resolves to no address";
                return false;
            }

            pins.Add(new NetworkPin(endpoint, addresses, false));
        }

        return true;
    }

    private static bool TryReadNetworkTls(JsonElement tls, out NetworkTlsSettings settings, out string reason)
    {
        settings = new NetworkTlsSettings(TlsMinimumVersion.Tls12, CrlRevocationMode.None, [], false);
        reason = string.Empty;
        if (tls.ValueKind != JsonValueKind.Object)
        {
            reason = "`network.tls` must be an object";
            return false;
        }

        if (!TryRejectUnknown(tls, NetworkTlsKeys, "network.tls", out reason))
        {
            return false;
        }

        var version = TlsMinimumVersion.Tls12;
        if (tls.TryGetProperty("minimum_version", out var element))
        {
            if (element.ValueKind != JsonValueKind.String || element.GetString() is not { } text)
            {
                reason = "`network.tls.minimum_version` must be \"1.2\" or \"1.3\"";
                return false;
            }

            version = text switch
            {
                "1.2" => TlsMinimumVersion.Tls12,
                "1.3" => TlsMinimumVersion.Tls13,
                _ => TlsMinimumVersion.Tls12,
            };
            if (text is not ("1.2" or "1.3"))
            {
                reason = "`network.tls.minimum_version` must be \"1.2\" or \"1.3\"";
                return false;
            }
        }

        var revocation = CrlRevocationMode.None;
        if (tls.TryGetProperty("revocation", out var revocationElement))
        {
            if (revocationElement.ValueKind != JsonValueKind.String || revocationElement.GetString() is not { } mode)
            {
                reason = "`network.tls.revocation` must be \"none\" or \"offline\"";
                return false;
            }

            revocation = mode switch
            {
                "none" => CrlRevocationMode.None,
                "offline" => CrlRevocationMode.Offline,
                _ => CrlRevocationMode.None,
            };
            if (mode is not ("none" or "offline"))
            {
                reason = "`network.tls.revocation` must be \"none\" or \"offline\"";
                return false;
            }
        }

        var crlPaths = new List<string>();
        if (tls.TryGetProperty("crl", out var crlElement))
        {
            if (crlElement.ValueKind != JsonValueKind.Array)
            {
                reason = "`network.tls.crl` must be an array of paths";
                return false;
            }

            foreach (var item in crlElement.EnumerateArray())
            {
                if (crlPaths.Count >= MaximumPolicyArrayEntries)
                {
                    reason = $"`network.tls.crl` has more than {MaximumPolicyArrayEntries} entries";
                    return false;
                }

                if (item.ValueKind != JsonValueKind.String || item.GetString() is not { Length: > 0 } path)
                {
                    reason = "`network.tls.crl` entries must be non-empty strings";
                    return false;
                }

                crlPaths.Add(path);
            }
        }

        var required = false;
        if (tls.TryGetProperty("revocation_required", out var requiredElement))
        {
            if (requiredElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                reason = "`network.tls.revocation_required` must be a boolean";
                return false;
            }

            required = requiredElement.GetBoolean();
        }

        if (revocation == CrlRevocationMode.None && (crlPaths.Count > 0 || required))
        {
            reason = "`network.tls.crl` and `network.tls.revocation_required` need `network.tls.revocation: \"offline\"`";
            return false;
        }

        settings = new NetworkTlsSettings(version, revocation, crlPaths, required);
        return true;
    }

    private static bool TryReadNetworkTimeouts(JsonElement timeouts, out long connectTimeout, out long totalTimeout, out string reason)
    {
        connectTimeout = NetworkPolicy.DefaultConnectTimeoutMilliseconds;
        totalTimeout = NetworkPolicy.DefaultTotalTimeoutMilliseconds;
        reason = string.Empty;
        if (timeouts.ValueKind != JsonValueKind.Object)
        {
            reason = "`network.timeouts` must be an object";
            return false;
        }

        if (!TryRejectUnknown(timeouts, NetworkTimeoutKeys, "network.timeouts", out reason))
        {
            return false;
        }

        if (timeouts.TryGetProperty("connect_ms", out var connect)
            && !TryReadPositive(connect, "network.timeouts.connect_ms", out connectTimeout, out reason))
        {
            return false;
        }

        if (timeouts.TryGetProperty("total_ms", out var total)
            && !TryReadPositive(total, "network.timeouts.total_ms", out totalTimeout, out reason))
        {
            return false;
        }

        if (connectTimeout > NetworkPolicy.MaximumTimeoutMilliseconds || totalTimeout > NetworkPolicy.MaximumTimeoutMilliseconds)
        {
            reason = $"`network.timeouts` values must be at most {NetworkPolicy.MaximumTimeoutMilliseconds} ms";
            return false;
        }

        return true;
    }

    private static bool TryReadNetworkRedirects(JsonElement redirects, out int maximum, out bool crossHost, out string reason)
    {
        maximum = NetworkPolicy.DefaultMaximumRedirects;
        crossHost = false;
        reason = string.Empty;
        if (redirects.ValueKind != JsonValueKind.Object)
        {
            reason = "`network.redirects` must be an object";
            return false;
        }

        if (!TryRejectUnknown(redirects, NetworkRedirectKeys, "network.redirects", out reason))
        {
            return false;
        }

        if (redirects.TryGetProperty("maximum", out var maximumElement))
        {
            if (maximumElement.ValueKind != JsonValueKind.Number
                || !maximumElement.TryGetInt32(out maximum)
                || maximum is < 0 or > NetworkPolicy.MaximumRedirectCount)
            {
                reason = $"`network.redirects.maximum` must be an integer from 0 to {NetworkPolicy.MaximumRedirectCount}";
                return false;
            }
        }

        if (redirects.TryGetProperty("cross_host", out var crossHostElement))
        {
            if (crossHostElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                reason = "`network.redirects.cross_host` must be a boolean";
                return false;
            }

            crossHost = crossHostElement.GetBoolean();
        }

        return true;
    }

    private static bool TryReadNetworkCookies(JsonElement cookies, out CookieSettings? settings, out string reason)
    {
        settings = null;
        reason = string.Empty;
        if (cookies.ValueKind == JsonValueKind.False)
        {
            return true;
        }

        if (cookies.ValueKind == JsonValueKind.True)
        {
            reason = "`network.cookies: true` is not supported; use an object with `maximum` and `maximum_bytes`";
            return false;
        }

        if (cookies.ValueKind != JsonValueKind.Object)
        {
            reason = "`network.cookies` must be false or an object with `maximum` and `maximum_bytes`";
            return false;
        }

        if (!TryRejectUnknown(cookies, NetworkCookieKeys, "network.cookies", out reason))
        {
            return false;
        }

        var maximum = NetworkPolicy.DefaultCookieMaximum;
        if (cookies.TryGetProperty("maximum", out var maximumElement))
        {
            if (maximumElement.ValueKind != JsonValueKind.Number
                || !maximumElement.TryGetInt32(out maximum)
                || maximum is < NetworkPolicy.MinimumCookieMaximum or > NetworkPolicy.MaximumCookieMaximum)
            {
                reason = $"`network.cookies.maximum` must be an integer from {NetworkPolicy.MinimumCookieMaximum} to {NetworkPolicy.MaximumCookieMaximum}";
                return false;
            }
        }

        var maximumBytes = NetworkPolicy.DefaultCookieMaximumBytes;
        if (cookies.TryGetProperty("maximum_bytes", out var maximumBytesElement))
        {
            if (maximumBytesElement.ValueKind != JsonValueKind.Number
                || !maximumBytesElement.TryGetInt32(out maximumBytes)
                || maximumBytes is < NetworkPolicy.MinimumCookieMaximumBytes or > NetworkPolicy.MaximumCookieMaximumBytes)
            {
                reason = $"`network.cookies.maximum_bytes` must be an integer from {NetworkPolicy.MinimumCookieMaximumBytes} to {NetworkPolicy.MaximumCookieMaximumBytes}";
                return false;
            }
        }

        settings = new CookieSettings(maximum, maximumBytes);
        return true;
    }

    private static bool TryReadNetworkDecompression(JsonElement decompression, out DecompressionSettings settings, out string reason)
    {
        settings = DecompressionSettings.EnabledAll;
        reason = string.Empty;
        if (decompression.ValueKind == JsonValueKind.True)
        {
            return true;
        }

        if (decompression.ValueKind == JsonValueKind.False)
        {
            settings = DecompressionSettings.Disabled;
            return true;
        }

        if (decompression.ValueKind != JsonValueKind.Object)
        {
            reason = "`network.decompression` must be a boolean or an object with `enabled` and `encodings`";
            return false;
        }

        if (!TryRejectUnknown(decompression, NetworkDecompressionKeys, "network.decompression", out reason))
        {
            return false;
        }

        var enabled = true;
        if (decompression.TryGetProperty("enabled", out var enabledElement))
        {
            if (enabledElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                reason = "`network.decompression.enabled` must be a boolean";
                return false;
            }

            enabled = enabledElement.GetBoolean();
        }

        var encodings = new List<string> { "gzip", "deflate", "br" };
        if (decompression.TryGetProperty("encodings", out var encodingsElement))
        {
            if (encodingsElement.ValueKind != JsonValueKind.Array)
            {
                reason = "`network.decompression.encodings` must be an array of \"gzip\", \"deflate\" or \"br\"";
                return false;
            }

            encodings.Clear();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in encodingsElement.EnumerateArray())
            {
                if (encodings.Count >= MaximumPolicyArrayEntries)
                {
                    reason = $"`network.decompression.encodings` has more than {MaximumPolicyArrayEntries} entries";
                    return false;
                }

                if (item.ValueKind != JsonValueKind.String || item.GetString() is not { } encoding)
                {
                    reason = "`network.decompression.encodings` must contain only strings";
                    return false;
                }

                if (encoding is not ("gzip" or "deflate" or "br"))
                {
                    reason = $"`network.decompression.encodings` refuses the unknown encoding `{encoding}`";
                    return false;
                }

                if (seen.Add(encoding))
                {
                    encodings.Add(encoding);
                }
            }

            if (enabled && encodings.Count == 0)
            {
                reason = "`network.decompression.encodings` must name at least one encoding when decompression is enabled";
                return false;
            }
        }

        settings = new DecompressionSettings(enabled, encodings);
        return true;
    }
}
