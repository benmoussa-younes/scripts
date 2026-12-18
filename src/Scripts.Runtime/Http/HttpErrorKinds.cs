// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace Scripts.Runtime.Http;

/// <summary>The closed set of <c>error.kind</c> values the http module returns.</summary>
internal static class HttpErrorKinds
{
    public const string NetworkDenied = "network_denied";
    public const string DnsFailed = "dns_failed";
    public const string TlsFailed = "tls_failed";
    public const string Timeout = "timeout";
    public const string RedirectRefused = "redirect_refused";
    public const string BodyTooLarge = "body_too_large";
    public const string InvalidUrl = "invalid_url";
    public const string InvalidRequest = "invalid_request";
    public const string ResponseFailed = "response_failed";

    private static readonly HashSet<string> Known =
    [
        NetworkDenied,
        DnsFailed,
        TlsFailed,
        Timeout,
        RedirectRefused,
        BodyTooLarge,
        InvalidUrl,
        InvalidRequest,
        ResponseFailed,
    ];

    public static bool IsKnown(string kind) => Known.Contains(kind);
}

/// <summary>An expected HTTP failure carrying the data of an <c>error</c> value.</summary>
internal sealed class HttpFailureException(string kind, string subject, string reason) : Exception(reason)
{
    public string Kind { get; } = kind;

    public string Subject { get; } = subject;

    public string Reason { get; } = reason;

    public static HttpFailureException NetworkDenied(string host) =>
        new(HttpErrorKinds.NetworkDenied, host, "the network policy does not allow this host and port");

    public static HttpFailureException DnsFailed(string host) =>
        new(HttpErrorKinds.DnsFailed, host, "the host resolved to no usable address");

    public static HttpFailureException TlsFailed(string host, string reason) =>
        new(HttpErrorKinds.TlsFailed, host, reason);

    public static HttpFailureException Timeout(string host, long milliseconds) =>
        new(HttpErrorKinds.Timeout, host, $"the request exceeded {milliseconds} ms");

    public static HttpFailureException RedirectRefused(string host, string reason) =>
        new(HttpErrorKinds.RedirectRefused, host, reason);

    public static HttpFailureException BodyTooLarge(string host, long limit) =>
        new(HttpErrorKinds.BodyTooLarge, host, $"the response body exceeds the policy limit of {limit} bytes");

    public static HttpFailureException InvalidUrl(string reason) =>
        new(HttpErrorKinds.InvalidUrl, string.Empty, reason);

    public static HttpFailureException InvalidRequest(string reason) =>
        new(HttpErrorKinds.InvalidRequest, string.Empty, reason);

    public static HttpFailureException ResponseFailed(string host, string reason) =>
        new(HttpErrorKinds.ResponseFailed, host, reason);
}
