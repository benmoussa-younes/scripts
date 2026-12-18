// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Net;
using Scripts.Runtime.Http;

namespace Scripts.Runtime.Tests.SystemFunctions;

public sealed class HttpRequestTests
{
    [Fact]
    public void Absolute_https_urls_are_parsed_and_normalized()
    {
        Assert.True(HttpUrl.TryParse("HTTPS://Example.COM.:443/path?q=1#frag", out var https, out var reason), reason);
        Assert.Equal("example.com", https.Host);
        Assert.Equal(443, https.Port);
        Assert.True(https.IsSecure);
        Assert.DoesNotContain("#frag", https.Text, StringComparison.Ordinal);
        Assert.StartsWith("https://example.com", https.Text, StringComparison.Ordinal);

        Assert.True(HttpUrl.TryParse("https://127.0.0.1:8080/x", out var ipv4, out reason), reason);
        Assert.Equal("127.0.0.1", ipv4.Host);
        Assert.Equal(8080, ipv4.Port);
        Assert.True(ipv4.IsSecure);

        Assert.True(HttpUrl.TryParse("https://[::1]:8080/", out var v6, out reason), reason);
        Assert.Equal("::1", v6.Host);
        Assert.Equal(8080, v6.Port);

        Assert.False(HttpUrl.TryParse("http://127.0.0.1:8080/x", out _, out var plainReason));
        Assert.Contains("https", plainReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Userinfo_and_fragment_are_removed_from_the_url()
    {
        Assert.True(
            HttpUrl.TryParse("https://user:password@127.0.0.1:8080/echo#section", out var url, out var reason),
            reason);
        Assert.Equal("127.0.0.1", url.Host);
        Assert.DoesNotContain("user", url.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("password", url.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("#section", url.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("ftp://example.com/")]
    [InlineData("http://example.com/")]
    [InlineData("http:///path")]
    public void Invalid_urls_are_refused_without_echoing_them(string text)
    {
        Assert.False(HttpUrl.TryParse(text, out _, out var reason));
        Assert.NotEmpty(reason);
        if (text.Length > 0)
        {
            Assert.DoesNotContain(text, reason, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_relative_location_resolves_against_the_current_url()
    {
        Assert.True(HttpUrl.TryParse("https://example.com/start", out var current, out var reason), reason);
        Assert.True(HttpUrl.TryResolve(current, new Uri("/final", UriKind.Relative), out var next, out reason), reason);
        Assert.Equal("example.com", next.Host);
        Assert.Equal(443, next.Port);
        Assert.EndsWith("/final", next.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Header_names_tokens_and_framing_headers_are_validated()
    {
        Assert.True(HttpHeaderValidation.IsToken("accept"));
        Assert.True(HttpHeaderValidation.IsToken("x-marker_1"));
        Assert.False(HttpHeaderValidation.IsToken(string.Empty));
        Assert.False(HttpHeaderValidation.IsToken("bad name"));
        Assert.False(HttpHeaderValidation.IsToken("bad:name"));
        Assert.True(HttpHeaderValidation.IsValidValue("text/plain"));
        Assert.True(HttpHeaderValidation.IsValidValue("a\tb"));
        Assert.False(HttpHeaderValidation.IsValidValue("a\r\nb"));
        Assert.False(HttpHeaderValidation.IsValidValue("a\0b"));
        Assert.False(HttpHeaderValidation.IsValidValue("a\u0001b"));
        Assert.False(HttpHeaderValidation.IsValidValue("a\u007fb"));
        Assert.False(HttpHeaderValidation.IsValidValue("café"));
        Assert.True(HttpHeaderValidation.IsValidValue("~"));
        Assert.True(HttpHeaderValidation.IsForbidden("Content-Length"));
        Assert.True(HttpHeaderValidation.IsForbidden("transfer-encoding"));
        Assert.True(HttpHeaderValidation.IsForbidden("Host"));
        Assert.True(HttpHeaderValidation.IsForbidden("hOsT"));
        Assert.False(HttpHeaderValidation.IsForbidden("accept"));
    }

    [Fact]
    public void Header_count_and_value_caps_are_enforced()
    {
        Assert.True(HttpHeaderValidation.IsValidCount(0));
        Assert.True(HttpHeaderValidation.IsValidCount(HttpHeaderValidation.MaximumRequestHeaderCount));
        Assert.False(HttpHeaderValidation.IsValidCount(HttpHeaderValidation.MaximumRequestHeaderCount + 1));
        Assert.False(HttpHeaderValidation.IsValidCount(-1));

        Assert.True(HttpHeaderValidation.IsValidValue(new string('a', HttpHeaderValidation.MaximumHeaderValueLength)));
        Assert.False(HttpHeaderValidation.IsValidValue(new string('a', HttpHeaderValidation.MaximumHeaderValueLength + 1)));
    }

    [Fact]
    public void A_url_longer_than_the_cap_is_refused_without_echoing_it()
    {
        var text = "https://example.com/" + new string('a', HttpUrl.MaximumUrlLength);

        Assert.False(HttpUrl.TryParse(text, out _, out var reason));
        Assert.Contains("URL", reason, StringComparison.Ordinal);
        Assert.DoesNotContain(new string('a', 32), reason, StringComparison.Ordinal);
    }

    [Fact]
    public void An_http_request_flattens_its_headers_and_body()
    {
        var secret = new SecretValue("raw_key", [1, 2, 3]);
        var record = new RecordValue(
            "http_request",
            new StringValue("POST"),
            new StringValue("https://example.com/x"),
            new ListValue([new RecordValue("http_header", new StringValue("x-marker"), secret)]),
            new BytesValue([4, 5]),
            IntegerValue.From(250),
            BooleanValue.True);

        var data = HttpRequestData.FromRecord(record);

        Assert.Equal("POST", data.Method);
        Assert.Equal("https://example.com/x", data.Url);
        Assert.Equal("x-marker", Assert.Single(data.Headers).Name);
        Assert.Same(secret, Assert.Single(data.Headers).Value);
        Assert.Equal([4, 5], data.Body.Data.ToArray());
        Assert.Equal(250, data.TimeoutMilliseconds);
        Assert.True(data.Decompression);

        var raw = new RecordValue(
            "http_request",
            new StringValue("GET"),
            new StringValue("https://example.com/x"),
            new ListValue(),
            new BytesValue([]),
            IntegerValue.From(0),
            BooleanValue.False);
        Assert.False(HttpRequestData.FromRecord(raw).Decompression);
    }
}
