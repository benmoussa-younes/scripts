// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace Scripts.Runtime.Http;

/// <summary>One request header: its name and the opaque secret that holds its value.</summary>
internal sealed record HttpRequestHeader(string Name, SecretValue Value);

/// <summary>The flattened <c>http_request</c> record read by the client.</summary>
internal sealed record HttpRequestData(
    string Method,
    string Url,
    IReadOnlyList<HttpRequestHeader> Headers,
    BytesValue Body,
    long TimeoutMilliseconds,
    bool Decompression = true)
{
    public static HttpRequestData FromRecord(RecordValue request)
    {
        var headers = new List<HttpRequestHeader>();
        foreach (var item in ((ListValue)request.Get("headers")).Items)
        {
            var header = (RecordValue)item;
            headers.Add(new HttpRequestHeader(header.GetText("name"), (SecretValue)header.Get("value")));
        }

        return new HttpRequestData(
            request.GetText("method"),
            request.GetText("url"),
            headers,
            (BytesValue)request.Get("body"),
            request.GetInteger("timeout_milliseconds"),
            ((BooleanValue)request.Get("decompression")).Flag);
    }
}

/// <summary>The HTTP token and header-value checks applied before a request is built.</summary>
internal static class HttpHeaderValidation
{
    public const int MaximumRequestHeaderCount = 100;
    public const int MaximumHeaderValueLength = 8192;

    private const string TokenPunctuation = "!#$%&'*+-.^_`|~";

    private static readonly HashSet<string> Forbidden = new(StringComparer.OrdinalIgnoreCase)
    {
        "content-length",
        "transfer-encoding",
        "connection",
        "proxy-connection",
        "upgrade",
        "expect",
        "host",
    };

    public static bool IsToken(string text) =>
        text.Length is > 0 and <= 256
        && text.All(character => char.IsAsciiLetterOrDigit(character) || TokenPunctuation.Contains(character, StringComparison.Ordinal));

    public static bool IsValidCount(int count) => count is >= 0 and <= MaximumRequestHeaderCount;

    public static bool IsValidValue(string text) =>
        text.Length <= MaximumHeaderValueLength
        && text.All(character => character == '\t' || (character >= 0x20 && character <= 0x7e));

    /// <summary>Framing and the Host header stay under the client's control; a script cannot set them.</summary>
    public static bool IsForbidden(string name) => Forbidden.Contains(name);
}
