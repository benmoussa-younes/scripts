// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using Scripts.Core;

namespace Scripts.Runtime.Http;

/// <summary>
/// The run's in-memory cookie jar. Cookies are scoped to the exact scheme, host and port that set
/// them, are host-only (a Domain attribute never widens the scope), and are bounded by the policy.
/// </summary>
internal sealed class CookieJar
{
    private readonly int maximum;
    private readonly int maximumBytes;
    private readonly List<CookieEntry> cookies = [];
    private readonly object gate = new();
    private long sequence;

    public CookieJar(CookieSettings settings)
    {
        maximum = settings.Maximum;
        maximumBytes = settings.MaximumBytes;
    }

    /// <summary>Builds one Cookie header for the URL from the live cookies; false when none match.</summary>
    public bool TryBuildHeader(HttpUrl url, out string header)
    {
        lock (gate)
        {
            return TryBuildHeaderCore(url, out header);
        }
    }

    private bool TryBuildHeaderCore(HttpUrl url, out string header)
    {
        PurgeExpired(DateTimeOffset.UtcNow);
        var path = RequestPath(url);
        var matching = new List<CookieEntry>();
        foreach (var cookie in cookies)
        {
            if (MatchesOrigin(cookie, url) && MatchesPath(cookie.Path, path))
            {
                matching.Add(cookie);
            }
        }

        if (matching.Count == 0)
        {
            header = string.Empty;
            return false;
        }

        // RFC 6265 §5.4: longer paths first, then the earlier creation order.
        matching.Sort((left, right) =>
        {
            var byPath = right.Path.Length.CompareTo(left.Path.Length);
            return byPath != 0 ? byPath : left.CreationOrder.CompareTo(right.CreationOrder);
        });

        var builder = new StringBuilder();
        foreach (var cookie in matching)
        {
            if (builder.Length > 0)
            {
                builder.Append("; ");
            }

            builder.Append(cookie.Name).Append('=').Append(cookie.Value);
            cookie.LastAccessOrder = NextSequence();
        }

        header = builder.ToString();
        return true;
    }

    /// <summary>Parses every Set-Cookie field of a response; a malformed cookie is ignored.</summary>
    public void Store(HttpUrl url, HttpResponseHeaders headers)
    {
        lock (gate)
        {
            StoreHeadersCore(url, headers);
        }
    }

    private void StoreHeadersCore(HttpUrl url, HttpResponseHeaders headers)
    {
        if (!headers.TryGetValues("Set-Cookie", out var values))
        {
            return;
        }

        try
        {
            foreach (var value in values)
            {
                StoreCore(url, value);
            }
        }
        catch (InvalidOperationException)
        {
            // A malformed header collection never turns a response into a failure.
        }
    }

    public void Store(HttpUrl url, string setCookie)
    {
        lock (gate)
        {
            StoreCore(url, setCookie);
        }
    }

    private void StoreCore(HttpUrl url, string setCookie)
    {
        if (!TryParse(url, setCookie, out var parsed))
        {
            return;
        }

        if (parsed.Delete)
        {
            Remove(url, parsed.Name, parsed.Path);
            return;
        }

        if (parsed.ByteCount > maximumBytes)
        {
            return;
        }

        Remove(url, parsed.Name, parsed.Path);
        while (cookies.Count >= maximum)
        {
            EvictLeastRecentlyUsed();
        }

        while (TotalBytes() + parsed.ByteCount > maximumBytes)
        {
            EvictLeastRecentlyUsed();
        }

        if (TotalBytes() + parsed.ByteCount > maximumBytes)
        {
            return;
        }

        var order = NextSequence();
        cookies.Add(new CookieEntry(
            SchemeOf(url),
            url.Host,
            url.Port,
            parsed.Name,
            parsed.Value,
            parsed.Path,
            parsed.Secure,
            parsed.HttpOnly,
            parsed.SameSite,
            parsed.ExpiresAt,
            parsed.ByteCount,
            order));
    }

    private static bool TryParse(HttpUrl url, string text, out ParsedCookie cookie)
    {
        cookie = null!;
        var parts = text.Split(';');
        var nameValue = parts[0].Trim();
        var equals = nameValue.IndexOf('=');
        if (equals <= 0)
        {
            return false;
        }

        var name = nameValue[..equals].Trim();
        var value = nameValue[(equals + 1)..].Trim();
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
        {
            value = value[1..^1];
        }

        if (!HttpHeaderValidation.IsToken(name) || !IsCookieValue(value))
        {
            return false;
        }

        var path = DefaultPath(url);
        string? domain = null;
        var secure = false;
        var httpOnly = false;
        string? sameSite = null;
        DateTimeOffset? expiresAt = null;
        long? maxAge = null;
        for (var index = 1; index < parts.Length; index++)
        {
            var attribute = parts[index].Trim();
            if (attribute.Length == 0)
            {
                continue;
            }

            var separator = attribute.IndexOf('=');
            var attributeName = separator < 0 ? attribute : attribute[..separator];
            var attributeValue = separator < 0 ? string.Empty : attribute[(separator + 1)..].Trim();
            switch (attributeName.ToLowerInvariant())
            {
                case "path":
                    if (attributeValue.StartsWith('/'))
                    {
                        path = attributeValue;
                    }

                    break;
                case "domain":
                    domain = attributeValue;
                    break;
                case "secure":
                    secure = true;
                    break;
                case "httponly":
                    httpOnly = true;
                    break;
                case "samesite":
                    sameSite = attributeValue;
                    break;
                case "max-age":
                    if (long.TryParse(attributeValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
                    {
                        maxAge = seconds;
                    }

                    break;
                case "expires":
                    if (DateTimeOffset.TryParse(
                        attributeValue,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                        out var expires))
                    {
                        expiresAt = expires;
                    }

                    break;
            }
        }

        if (domain is not null)
        {
            var normalized = domain.TrimStart('.');
            if (normalized.Length > 1 && normalized[0] == '[' && normalized[^1] == ']')
            {
                normalized = normalized[1..^1];
            }

            // Host-only: a Domain that names another host is refused, a matching one changes nothing.
            if (!string.Equals(normalized, url.Host, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        if (name.StartsWith("__Host-", StringComparison.Ordinal)
            && (!secure || path != "/" || domain is not null))
        {
            return false;
        }

        if (name.StartsWith("__Secure-", StringComparison.Ordinal) && !secure)
        {
            return false;
        }

        if (string.Equals(sameSite, "None", StringComparison.OrdinalIgnoreCase) && !secure)
        {
            return false;
        }

        var now = DateTimeOffset.UtcNow;
        var delete = false;
        if (maxAge is { } age)
        {
            if (age <= 0)
            {
                delete = true;
            }
            else
            {
                var maximumSeconds = (DateTimeOffset.MaxValue - now).TotalSeconds;
                expiresAt = age >= maximumSeconds ? DateTimeOffset.MaxValue : now.AddSeconds(age);
            }
        }
        else if (expiresAt is { } expires && expires <= now)
        {
            delete = true;
        }

        var byteCount = Encoding.UTF8.GetByteCount(name)
            + Encoding.UTF8.GetByteCount(value)
            + Encoding.UTF8.GetByteCount(path);
        cookie = new ParsedCookie(
            name,
            value,
            path,
            secure,
            httpOnly,
            sameSite,
            expiresAt,
            delete,
            byteCount);
        return true;
    }

    /// <summary>
    /// RFC 6265 §5.1.4: an absent or invalid Path attribute defaults to the request path up to,
    /// but not including, its rightmost slash; a path with at most one slash defaults to `/`.
    /// </summary>
    private static string DefaultPath(HttpUrl url)
    {
        var requestPath = url.Uri.AbsolutePath;
        if (requestPath.Length == 0 || requestPath[0] != '/')
        {
            return "/";
        }

        var rightmostSlash = requestPath.LastIndexOf('/');
        return rightmostSlash <= 0 ? "/" : requestPath[..rightmostSlash];
    }

    private static bool IsCookieValue(string text) =>
        text.All(character => character == 0x21
            || character is >= (char)0x23 and <= (char)0x2B
            || character is >= (char)0x2D and <= (char)0x3A
            || character is >= (char)0x3C and <= (char)0x5B
            || character is >= (char)0x5D and <= (char)0x7E);

    private static bool MatchesOrigin(CookieEntry cookie, HttpUrl url) =>
        cookie.Port == url.Port
        && string.Equals(cookie.Host, url.Host, StringComparison.Ordinal)
        && string.Equals(cookie.Scheme, SchemeOf(url), StringComparison.Ordinal);

    private static bool MatchesPath(string cookiePath, string requestPath)
    {
        if (string.Equals(requestPath, cookiePath, StringComparison.Ordinal))
        {
            return true;
        }

        if (!requestPath.StartsWith(cookiePath, StringComparison.Ordinal))
        {
            return false;
        }

        if (cookiePath.EndsWith('/'))
        {
            return true;
        }

        return requestPath.Length > cookiePath.Length && requestPath[cookiePath.Length] == '/';
    }

    private static string RequestPath(HttpUrl url)
    {
        var path = url.Uri.AbsolutePath;
        return path.Length == 0 ? "/" : path;
    }

    private static string SchemeOf(HttpUrl url) => url.IsSecure ? "https" : "http";

    private void Remove(HttpUrl url, string name, string path)
    {
        cookies.RemoveAll(cookie =>
            cookie.Port == url.Port
            && string.Equals(cookie.Host, url.Host, StringComparison.Ordinal)
            && string.Equals(cookie.Scheme, SchemeOf(url), StringComparison.Ordinal)
            && string.Equals(cookie.Name, name, StringComparison.Ordinal)
            && string.Equals(cookie.Path, path, StringComparison.Ordinal));
    }

    private void PurgeExpired(DateTimeOffset now) =>
        cookies.RemoveAll(cookie => cookie.ExpiresAt is { } expires && expires <= now);

    private int TotalBytes() => cookies.Sum(cookie => cookie.ByteCount);

    private void EvictLeastRecentlyUsed()
    {
        if (cookies.Count == 0)
        {
            return;
        }

        var oldestIndex = 0;
        for (var index = 1; index < cookies.Count; index++)
        {
            if (cookies[index].LastAccessOrder < cookies[oldestIndex].LastAccessOrder)
            {
                oldestIndex = index;
            }
        }

        cookies.RemoveAt(oldestIndex);
    }

    private long NextSequence() => ++sequence;

    private sealed record ParsedCookie(
        string Name,
        string Value,
        string Path,
        bool Secure,
        bool HttpOnly,
        string? SameSite,
        DateTimeOffset? ExpiresAt,
        bool Delete,
        int ByteCount);

    private sealed class CookieEntry(
        string scheme,
        string host,
        int port,
        string name,
        string value,
        string path,
        bool secure,
        bool httpOnly,
        string? sameSite,
        DateTimeOffset? expiresAt,
        int byteCount,
        long creationOrder)
    {
        public string Scheme { get; } = scheme;

        public string Host { get; } = host;

        public int Port { get; } = port;

        public string Name { get; } = name;

        public string Value { get; } = value;

        public string Path { get; } = path;

        public bool Secure { get; } = secure;

        public bool HttpOnly { get; } = httpOnly;

        public string? SameSite { get; } = sameSite;

        public DateTimeOffset? ExpiresAt { get; } = expiresAt;

        public int ByteCount { get; } = byteCount;

        public long CreationOrder { get; } = creationOrder;

        public long LastAccessOrder { get; set; } = creationOrder;
    }
}
