// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using Scripts.Core;
using Scripts.Runtime.Platform;

namespace Scripts.Runtime.Http;

internal static class HttpOperations
{
    internal const long RequestBodyLimitBytes = 1024 * 1024;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static RecordValue Send(RuntimeContext context, HttpRequestData request) =>
        SendWithDestination(context, request, destinationPath: null);

    public static RecordValue SendToFile(RuntimeContext context, HttpRequestData request, string destinationPath) =>
        SendWithDestination(context, request, destinationPath);

    private static RecordValue SendWithDestination(RuntimeContext context, HttpRequestData request, string? destinationPath)
    {
        if (context.Policy is not { } policy || !policy.NetworkCapability.IsEnabled)
        {
            throw HttpFailureException.NetworkDenied(string.Empty);
        }

        if (destinationPath is not null)
        {
            if (!PolicyPathChecks.AllowsWritePath(policy, destinationPath, followLinks: false))
            {
                throw new IoFailureException(
                    IoErrorKinds.PermissionDenied,
                    destinationPath,
                    "the capability policy does not allow this path");
            }

            if (destinationPath.Length == 0)
            {
                throw new IoFailureException(IoErrorKinds.InvalidPath, destinationPath, "the path is empty");
            }

            _ = NativeFileSystem.ToNativePath(destinationPath);
        }

        if (request.TimeoutMilliseconds < 0)
        {
            throw HttpFailureException.InvalidRequest("the timeout must not be negative");
        }

        if (request.Body.Length > RequestBodyLimitBytes)
        {
            throw HttpFailureException.InvalidRequest($"the request body exceeds {RequestBodyLimitBytes} bytes");
        }

        if (!HttpHeaderValidation.IsValidCount(request.Headers.Count))
        {
            throw HttpFailureException.InvalidRequest(
                $"the request has more than {HttpHeaderValidation.MaximumRequestHeaderCount} headers");
        }

        if (!HttpHeaderValidation.IsToken(request.Method))
        {
            throw HttpFailureException.InvalidRequest("the method is not a valid HTTP token");
        }

        if (string.Equals(request.Method, "CONNECT", StringComparison.Ordinal))
        {
            throw HttpFailureException.InvalidRequest("the CONNECT method is not supported");
        }

        if (!HttpUrl.TryParse(request.Url, out var url, out var urlReason))
        {
            throw HttpFailureException.InvalidUrl(urlReason);
        }

        if (policy.NetworkCapability.FindPin(url.Host, url.Port) is null)
        {
            context.PolicyAudit?.RecordHttp("deny", url.Host, url.Port, request.Method, 0, HttpErrorKinds.NetworkDenied);
            throw HttpFailureException.NetworkDenied(url.Host);
        }

        CookieJar? jar = null;
        if (policy.NetworkCapability.Cookies is { } cookieSettings)
        {
            jar = context.GetOrCreateCookieJar(cookieSettings);
        }

        var decompressionEnabled = policy.NetworkCapability.Decompression.IsEnabled && request.Decompression;
        var totalMilliseconds = request.TimeoutMilliseconds == 0
            ? policy.NetworkCapability.TotalTimeoutMilliseconds
            : Math.Min(request.TimeoutMilliseconds, policy.NetworkCapability.TotalTimeoutMilliseconds);
        return SendCore(context, policy, request, url, totalMilliseconds, jar, decompressionEnabled, destinationPath).GetAwaiter().GetResult();
    }

    private static async Task<RecordValue> SendCore(
        RuntimeContext context,
        ScriptsPolicy policy,
        HttpRequestData request,
        HttpUrl url,
        long totalMilliseconds,
        CookieJar? jar,
        bool decompressionEnabled,
        string? destinationPath)
    {
        var client = context.GetOrCreateHttpTransport(policy).GetClient(decompressionEnabled);
        using var timeoutSource = new CancellationTokenSource(TimeSpan.FromMilliseconds(totalMilliseconds));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeoutSource.Token, context.Interruption.CancellationToken);
        var token = linked.Token;

        var currentUrl = url;
        var currentMethod = request.Method;
        var currentBody = request.Body.ToArray();
        IReadOnlyList<HttpRequestHeader> currentHeaders = request.Headers;
        var hops = 0;
        while (true)
        {
            using var message = new HttpRequestMessage(new HttpMethod(currentMethod), currentUrl.Uri);
            var content = currentBody.Length == 0 ? null : new ByteArrayContent(currentBody);
            if (!TryApplyHeaders(message, content, currentHeaders, jar is not null, decompressionEnabled, out var headerReason))
            {
                context.PolicyAudit?.RecordHttp("deny", currentUrl.Host, currentUrl.Port, currentMethod, 0, HttpErrorKinds.InvalidRequest);
                throw HttpFailureException.InvalidRequest(headerReason);
            }

            if (jar is not null && jar.TryBuildHeader(currentUrl, out var cookieHeader))
            {
                message.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
            }

            message.Content = content;
            HttpResponseMessage response;
            try
            {
                response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, token);
            }
            catch (Exception exception)
            {
                throw Fail(context, exception, currentUrl, currentMethod, totalMilliseconds);
            }

            using (response)
            {
                if (decompressionEnabled && response.Content.Headers.ContentEncoding.Count > 0)
                {
                    throw Fail(
                        context,
                        HttpFailureException.ResponseFailed(currentUrl.Host, "the response uses a stacked or unsupported content encoding"),
                        currentUrl,
                        currentMethod,
                        totalMilliseconds);
                }

                if (jar is not null)
                {
                    jar.Store(currentUrl, response.Headers);
                }

                var status = (int)response.StatusCode;
                if (IsRedirect(status) && response.Headers.Location is { } location)
                {
                    if (hops >= policy.NetworkCapability.MaximumRedirects)
                    {
                        throw RefuseRedirect(context, currentUrl, currentMethod, "the redirect limit is reached");
                    }

                    if (!HttpUrl.TryResolve(currentUrl, location, out var next, out var resolveReason))
                    {
                        throw RefuseRedirect(context, currentUrl, currentMethod, resolveReason);
                    }

                    if (policy.NetworkCapability.FindPin(next.Host, next.Port) is null)
                    {
                        context.PolicyAudit?.RecordHttp("deny", next.Host, next.Port, currentMethod, 0, HttpErrorKinds.RedirectRefused);
                        throw HttpFailureException.RedirectRefused(next.Host, "the redirect target is not allowlisted");
                    }

                    var hostChanged = !string.Equals(next.Host, currentUrl.Host, StringComparison.Ordinal);
                    if (hostChanged && !policy.NetworkCapability.AllowCrossHostRedirects)
                    {
                        context.PolicyAudit?.RecordHttp("deny", next.Host, next.Port, currentMethod, 0, HttpErrorKinds.RedirectRefused);
                        throw HttpFailureException.RedirectRefused(next.Host, "a cross-host redirect is not allowed by the policy");
                    }

                    if (currentUrl.IsSecure && !next.IsSecure)
                    {
                        throw RefuseRedirect(context, next, currentMethod, "an HTTPS request cannot be redirected to HTTP");
                    }

                    var originChanged = hostChanged
                        || next.Port != currentUrl.Port
                        || next.IsSecure != currentUrl.IsSecure;
                    if (originChanged)
                    {
                        currentHeaders = [];
                    }

                    var redirectDropsBody = status == 303
                        || (status is 301 or 302 && string.Equals(currentMethod, "POST", StringComparison.Ordinal));
                    if (originChanged && currentBody.Length > 0 && !redirectDropsBody)
                    {
                        throw RefuseRedirect(
                            context,
                            next,
                            currentMethod,
                            "a body-bearing redirect cannot change origin");
                    }

                    if (redirectDropsBody)
                    {
                        currentMethod = "GET";
                        currentBody = [];
                        currentHeaders = currentHeaders
                            .Where(header => !IsContentHeader(header.Name))
                            .ToArray();
                    }

                    currentUrl = next;
                    hops++;
                    continue;
                }

                byte[] body;
                try
                {
                    if (destinationPath is null)
                    {
                        body = await ReadBoundedAsync(response.Content, policy.NetworkCapability.BodyLimitBytes, token, currentUrl.Host);
                    }
                    else
                    {
                        await WriteResponseBodyToFileAsync(
                            response.Content,
                            policy.NetworkCapability.BodyLimitBytes,
                            token,
                            currentUrl.Host,
                            destinationPath,
                            () => context.ThrowIfInterrupted());
                        body = [];
                    }
                }
                catch (InterruptionTermination)
                {
                    throw;
                }
                catch (IoFailureException failure)
                {
                    context.PolicyAudit?.RecordHttp("error", currentUrl.Host, currentUrl.Port, currentMethod, 0, failure.Kind);
                    throw;
                }
                catch (Exception exception)
                {
                    throw Fail(context, exception, currentUrl, currentMethod, totalMilliseconds);
                }

                context.PolicyAudit?.RecordHttp("allow", currentUrl.Host, currentUrl.Port, currentMethod, status);
                return new RecordValue(
                    "http_response",
                    IntegerValue.From(status),
                    BuildResponseHeaders(response),
                    new StringValue(currentUrl.Text),
                    new BytesValue(body));
            }
        }
    }

    internal static SocketsHttpHandler CreateHandler(ScriptsPolicy policy, bool decompressionEnabled)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            UseCookies = false,
            AllowAutoRedirect = false,
            MaxResponseHeadersLength = 64,
            AutomaticDecompression = decompressionEnabled
                ? policy.NetworkCapability.Decompression.Methods
                : DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromMilliseconds(policy.NetworkCapability.ConnectTimeoutMilliseconds),
            ConnectCallback = (connection, cancellationToken) => ConnectPinnedAsync(policy, connection, cancellationToken),
        };
        handler.SslOptions.EnabledSslProtocols = policy.NetworkCapability.TlsMinimumVersion == TlsMinimumVersion.Tls13
            ? SslProtocols.Tls13
            : SslProtocols.Tls12 | SslProtocols.Tls13;
        if (policy.NetworkCapability.RevocationMode == CrlRevocationMode.Offline)
        {
            handler.SslOptions.RemoteCertificateValidationCallback =
                (_, _, chain, errors) => HttpRevocation.Validate(chain, errors, policy.NetworkCapability);
        }

        return handler;
    }

    private static async ValueTask<Stream> ConnectPinnedAsync(
        ScriptsPolicy policy,
        SocketsHttpConnectionContext connection,
        CancellationToken cancellationToken)
    {
        var host = HttpUrl.NormalizeHost(connection.DnsEndPoint.Host);
        var pin = policy.NetworkCapability.FindPin(host, connection.DnsEndPoint.Port);
        if (pin is null)
        {
            throw HttpFailureException.NetworkDenied(host);
        }

        Exception? lastFailure = null;
        foreach (var address in pin.Addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, pin.Endpoint.Port), cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception exception) when (exception is SocketException or OperationCanceledException)
            {
                socket.Dispose();
                lastFailure = exception;
                if (exception is OperationCanceledException)
                {
                    throw;
                }
            }
        }

        throw lastFailure ?? HttpFailureException.DnsFailed(host);
    }

    private static bool TryApplyHeaders(
        HttpRequestMessage message,
        HttpContent? content,
        IReadOnlyList<HttpRequestHeader> headers,
        bool jarActive,
        bool decompressionActive,
        out string reason)
    {
        reason = string.Empty;
        foreach (var header in headers)
        {
            if (!HttpHeaderValidation.IsToken(header.Name))
            {
                reason = $"the header name `{header.Name}` is not a valid HTTP token";
                return false;
            }

            if (jarActive && string.Equals(header.Name, "Cookie", StringComparison.OrdinalIgnoreCase))
            {
                reason = "the `Cookie` header is controlled by the cookie jar and cannot be set by a script";
                return false;
            }

            if (decompressionActive && string.Equals(header.Name, "Accept-Encoding", StringComparison.OrdinalIgnoreCase))
            {
                reason = "the `Accept-Encoding` header is controlled by the client while automatic decompression is on";
                return false;
            }

            if (HttpHeaderValidation.IsForbidden(header.Name))
            {
                reason = $"the header `{header.Name}` is controlled by the client and cannot be set by a script";
                return false;
            }

            byte[] material;
            try
            {
                material = header.Value.CopyMaterial();
            }
            catch (ObjectDisposedException)
            {
                reason = $"the header `{header.Name}` carries a released secret";
                return false;
            }

            string text;
            try
            {
                text = StrictUtf8.GetString(material);
            }
            catch (DecoderFallbackException)
            {
                reason = $"the value of the header `{header.Name}` is not valid UTF-8";
                return false;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(material);
            }

            if (!HttpHeaderValidation.IsValidValue(text))
            {
                reason = $"the value of the header `{header.Name}` contains a character outside printable ASCII and horizontal tab";
                return false;
            }

            var added = message.Headers.TryAddWithoutValidation(header.Name, text)
                || (content is not null && content.Headers.TryAddWithoutValidation(header.Name, text));
            if (!added)
            {
                reason = $"the header `{header.Name}` cannot be added to the request";
                return false;
            }
        }

        return true;
    }

    private static async Task<byte[]> ReadBoundedAsync(
        HttpContent content,
        long limit,
        CancellationToken cancellationToken,
        string host)
    {
        if (content.Headers.ContentLength is { } contentLength && contentLength > limit)
        {
            throw HttpFailureException.BodyTooLarge(host, limit);
        }

        var capacity = content.Headers.ContentLength is { } length && length is > 0 and <= int.MaxValue
            ? (int)length
            : 0;
        using var buffer = new MemoryStream(capacity);
        await ReadBodyToSinkAsync(
            content,
            limit,
            cancellationToken,
            host,
            chunk =>
            {
                buffer.Write(chunk.Span);
                return ValueTask.CompletedTask;
            });
        return buffer.ToArray();
    }

    internal static async Task WriteResponseBodyToFileAsync(
        HttpContent content,
        long limit,
        CancellationToken cancellationToken,
        string host,
        string destinationPath,
        Action checkInterrupted)
    {
        using var target = FileContentOperations.AtomicFileTarget.Create(destinationPath);
        await ReadBodyToSinkAsync(
            content,
            limit,
            cancellationToken,
            host,
            chunk =>
            {
                target.Append(chunk.Span);
                return ValueTask.CompletedTask;
            });
        checkInterrupted();
        cancellationToken.ThrowIfCancellationRequested();
        target.Commit(() =>
        {
            checkInterrupted();
            cancellationToken.ThrowIfCancellationRequested();
        });
    }

    private static async Task<long> ReadBodyToSinkAsync(
        HttpContent content,
        long limit,
        CancellationToken cancellationToken,
        string host,
        Func<ReadOnlyMemory<byte>, ValueTask> sink)
    {
        if (content.Headers.ContentLength is { } contentLength && contentLength > limit)
        {
            throw HttpFailureException.BodyTooLarge(host, limit);
        }

        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        var chunk = new byte[64 * 1024];
        long total = 0;
        while (true)
        {
            var read = await stream.ReadAsync(chunk.AsMemory(), cancellationToken);
            if (read == 0)
            {
                return total;
            }

            total += read;
            if (total > limit)
            {
                throw HttpFailureException.BodyTooLarge(host, limit);
            }

            await sink(chunk.AsMemory(0, read));
        }
    }

    private static MapValue BuildResponseHeaders(HttpResponseMessage response)
    {
        var map = new MapValue();
        foreach (var header in response.Headers)
        {
            Add(header.Key, header.Value);
        }

        foreach (var header in response.Content.Headers)
        {
            Add(header.Key, header.Value);
        }

        return map;

        void Add(string name, IEnumerable<string> values)
        {
            var text = string.Join(", ", values);
            var key = new StringValue(name);
            if (map.TryGet(key, out var existing) && existing is StringValue current)
            {
                text = current.Text + ", " + text;
            }

            map.Set(key, new StringValue(text));
        }
    }

    private static HttpFailureException RefuseRedirect(
        RuntimeContext context,
        HttpUrl url,
        string method,
        string reason)
    {
        context.PolicyAudit?.RecordHttp("deny", url.Host, url.Port, method, 0, HttpErrorKinds.RedirectRefused);
        return HttpFailureException.RedirectRefused(url.Host, reason);
    }

    private static HttpFailureException Fail(
        RuntimeContext context,
        Exception exception,
        HttpUrl url,
        string method,
        long totalMilliseconds)
    {
        var failure = MapException(exception, url.Host, context, totalMilliseconds);
        context.PolicyAudit?.RecordHttp("error", url.Host, url.Port, method, 0, failure.Kind);
        return failure;
    }

    private static HttpFailureException MapException(
        Exception exception,
        string host,
        RuntimeContext context,
        long totalMilliseconds)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is HttpFailureException failure)
            {
                return failure;
            }

            if (current is OperationCanceledException)
            {
                context.Interruption.ThrowIfInterrupted();
                return HttpFailureException.Timeout(host, totalMilliseconds);
            }

            if (current is AuthenticationException)
            {
                return HttpFailureException.TlsFailed(host, "the TLS handshake failed");
            }

            if (current is SocketException socket)
            {
                return socket.SocketErrorCode switch
                {
                    SocketError.TimedOut => HttpFailureException.Timeout(host, totalMilliseconds),
                    SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain =>
                        HttpFailureException.DnsFailed(host),
                    _ => HttpFailureException.ResponseFailed(host, "the connection failed (errno " + socket.ErrorCode + ")"),
                };
            }

            if (current is HttpRequestException request)
            {
                return request.HttpRequestError switch
                {
                    HttpRequestError.SecureConnectionError => HttpFailureException.TlsFailed(host, "the TLS handshake failed"),
                    HttpRequestError.NameResolutionError => HttpFailureException.DnsFailed(host),
                    _ => HttpFailureException.ResponseFailed(host, "the HTTP exchange failed"),
                };
            }

            if (current is IOException)
            {
                return HttpFailureException.ResponseFailed(host, "the HTTP exchange failed");
            }
        }

        return HttpFailureException.ResponseFailed(host, "the HTTP exchange failed");
    }

    private static bool IsRedirect(int status) => status is 301 or 302 or 303 or 307 or 308;

    private static bool IsContentHeader(string name) =>
        name.StartsWith("Content-", StringComparison.OrdinalIgnoreCase);
}
