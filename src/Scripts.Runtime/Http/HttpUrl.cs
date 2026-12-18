// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Net;

namespace Scripts.Runtime.Http;

/// <summary>
/// An absolute HTTPS URL with its normalized host, its effective port and its userinfo and
/// fragment removed. Plain HTTP is refused. The error reasons never repeat the URL: it may carry
/// a token in userinfo or in the query.
/// </summary>
internal sealed record HttpUrl(Uri Uri, string Host, int Port, bool IsSecure, string Text)
{
    public const int MaximumUrlLength = 16 * 1024;

    public static bool TryParse(string text, out HttpUrl url, out string reason)
    {
        url = null!;
        reason = string.Empty;
        if (text.Length == 0 || text.Contains('\0'))
        {
            reason = "the URL is empty or contains NUL";
            return false;
        }

        if (text.Length > MaximumUrlLength)
        {
            reason = $"the URL exceeds {MaximumUrlLength} characters";
            return false;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps)
        {
            reason = "the URL must be an absolute https URL; plain HTTP is disabled";
            return false;
        }

        var host = NormalizeHost(uri.IdnHost);
        if (host.Length == 0)
        {
            reason = "the URL has no host";
            return false;
        }

        if (uri.Port is < 1 or > 65535)
        {
            reason = "the URL port must be from 1 to 65535";
            return false;
        }

        var clean = uri;
        if (uri.UserInfo.Length > 0 || uri.Fragment.Length > 0)
        {
            var builder = new UriBuilder(uri)
            {
                UserName = string.Empty,
                Password = string.Empty,
                Fragment = string.Empty,
            };
            clean = builder.Uri;
        }

        url = new HttpUrl(clean, host, uri.Port, uri.Scheme == Uri.UriSchemeHttps, clean.AbsoluteUri);
        return true;
    }

    public static bool TryResolve(HttpUrl current, Uri location, out HttpUrl next, out string reason)
    {
        var absolute = location.IsAbsoluteUri ? location : new Uri(current.Uri, location);
        return TryParse(absolute.AbsoluteUri, out next, out reason);
    }

    public static string NormalizeHost(string host)
    {
        var text = host;
        if (text.Length > 1 && text[0] == '[' && text[^1] == ']')
        {
            text = text[1..^1];
        }

        if (IPAddress.TryParse(text, out var address))
        {
            return address.ToString();
        }

        return text.TrimEnd('.').ToLowerInvariant();
    }
}
