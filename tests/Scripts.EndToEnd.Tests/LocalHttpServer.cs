// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Scripts.EndToEnd.Tests;

internal sealed record LocalHttpRequest(
    string Method,
    string Path,
    IReadOnlyDictionary<string, string> Headers,
    byte[] Body);

internal sealed record LocalHttpResponse(
    int Status,
    IReadOnlyList<(string Name, string Value)> Headers,
    byte[] Body,
    TimeSpan? Delay = null,
    TimeSpan? BodyDelay = null,
    IReadOnlyList<int>? InformationalStatuses = null)
{
    public static LocalHttpResponse Text(int status, string body, params (string Name, string Value)[] headers) =>
        new(status, headers, Encoding.UTF8.GetBytes(body));

    public static LocalHttpResponse Redirect(string location) =>
        new(302, [("Location", location)], []);
}

/// <summary>
/// A minimal HTTP/1.1 listener for the end-to-end tests: plain or TLS, one response per request,
/// recording every request so a test can assert what reached the wire.
/// </summary>
internal sealed record ServerCertificateChain(
    X509Certificate2 Leaf,
    X509Certificate2Collection Intermediates,
    string AuthorityPath,
    string CrlPath);

internal sealed class LocalHttpServer : IDisposable
{
    private readonly TcpListener listener;
    private readonly Func<LocalHttpRequest, LocalHttpResponse> handler;
    private readonly X509Certificate2? certificate;
    private readonly X509Certificate2Collection? intermediates;
    private readonly SslProtocols protocols;
    private readonly CancellationTokenSource stopping = new();
    private readonly Task loop;
    private readonly List<LocalHttpRequest> requests = [];
    private readonly object gate = new();
    private int connections;

    public LocalHttpServer(
        IPAddress address,
        Func<LocalHttpRequest, LocalHttpResponse> handler,
        X509Certificate2? certificate = null,
        SslProtocols protocols = SslProtocols.None,
        X509Certificate2Collection? intermediates = null)
    {
        this.handler = handler;
        this.certificate = certificate;
        this.intermediates = intermediates;
        this.protocols = protocols;
        listener = new TcpListener(address, 0);
        listener.Start();
        Address = address;
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        loop = AcceptLoopAsync();
    }

    public IPAddress Address { get; }

    public int Port { get; }

    public int ConnectionCount => Volatile.Read(ref connections);

    public IReadOnlyList<LocalHttpRequest> Requests
    {
        get
        {
            lock (gate)
            {
                return [.. requests];
            }
        }
    }

    public void Dispose()
    {
        stopping.Cancel();
        listener.Stop();
        try
        {
            loop.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }

        stopping.Dispose();
    }

    private async Task AcceptLoopAsync()
    {
        while (!stopping.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(stopping.Token);
            }
            catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                break;
            }

            Interlocked.Increment(ref connections);
            _ = HandleAsync(client);
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        try
        {
            using (client)
            {
                await using var stream = await OpenStreamAsync(client);
                var request = await ReadRequestAsync(stream, stopping.Token);
                if (request is null)
                {
                    return;
                }

                lock (gate)
                {
                    requests.Add(request);
                }

                var response = handler(request);
                if (response.Delay is { } delay)
                {
                    await Task.Delay(delay, stopping.Token);
                }

                await WriteResponseAsync(stream, response, stopping.Token);
            }
        }
        catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    private async Task<Stream> OpenStreamAsync(TcpClient client)
    {
        if (certificate is null)
        {
            return client.GetStream();
        }

        var stream = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
        var enabled = protocols == SslProtocols.None ? SslProtocols.Tls12 | SslProtocols.Tls13 : protocols;
        await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
        {
            ServerCertificateContext = intermediates is null
                ? null
                : SslStreamCertificateContext.Create(certificate, intermediates, offline: true),
            ServerCertificate = intermediates is null ? certificate : null,
            ClientCertificateRequired = false,
            EnabledSslProtocols = enabled,
        });
        return stream;
    }

    private static async Task<LocalHttpRequest?> ReadRequestAsync(Stream stream, CancellationToken cancellationToken)
    {
        var header = new List<byte>();
        var one = new byte[1];
        while (true)
        {
            var read = await stream.ReadAsync(one, cancellationToken);
            if (read == 0)
            {
                return null;
            }

            header.Add(one[0]);
            if (header.Count >= 4
                && header[^4] == (byte)'\r' && header[^3] == (byte)'\n'
                && header[^2] == (byte)'\r' && header[^1] == (byte)'\n')
            {
                break;
            }

            if (header.Count > 64 * 1024)
            {
                return null;
            }
        }

        var lines = Encoding.ASCII.GetString(header.ToArray()).Split("\r\n", StringSplitOptions.None);
        var requestLine = lines[0].Split(' ');
        if (requestLine.Length < 2)
        {
            return null;
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 1; index < lines.Length; index++)
        {
            if (lines[index].Length == 0)
            {
                break;
            }

            var colon = lines[index].IndexOf(':');
            if (colon > 0)
            {
                headers[lines[index][..colon].Trim()] = lines[index][(colon + 1)..].Trim();
            }
        }

        var length = headers.TryGetValue("Content-Length", out var contentLength)
            && int.TryParse(contentLength, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : 0;
        var body = new byte[length];
        var offset = 0;
        while (offset < length)
        {
            var read = await stream.ReadAsync(body.AsMemory(offset), cancellationToken);
            if (read == 0)
            {
                break;
            }

            offset += read;
        }

        return new LocalHttpRequest(requestLine[0], requestLine[1], headers, body);
    }

    private static async Task WriteResponseAsync(Stream stream, LocalHttpResponse response, CancellationToken cancellationToken)
    {
        var headers = new List<(string Name, string Value)>(response.Headers)
        {
            ("Content-Length", response.Body.Length.ToString(CultureInfo.InvariantCulture)),
            ("Connection", "close"),
        };
        var text = new StringBuilder();
        foreach (var status in response.InformationalStatuses ?? [])
        {
            text.Append("HTTP/1.1 ").Append(status.ToString(CultureInfo.InvariantCulture)).Append(' ')
                .Append(Reason(status)).Append("\r\n\r\n");
        }

        text.Append("HTTP/1.1 ").Append(response.Status.ToString(CultureInfo.InvariantCulture)).Append(' ')
            .Append(Reason(response.Status)).Append("\r\n");
        foreach (var (name, value) in headers)
        {
            text.Append(name).Append(": ").Append(value).Append("\r\n");
        }

        text.Append("\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(text.ToString()), cancellationToken);
        if (response.BodyDelay is { } bodyDelay)
        {
            await Task.Delay(bodyDelay, cancellationToken);
        }

        if (response.Body.Length > 0)
        {
            await stream.WriteAsync(response.Body, cancellationToken);
        }

        await stream.FlushAsync(cancellationToken);
    }

    private static string Reason(int status) => status switch
    {
        100 => "Continue",
        101 => "Switching Protocols",
        103 => "Early Hints",
        200 => "OK",
        302 => "Found",
        303 => "See Other",
        304 => "Not Modified",
        500 => "Internal Server Error",
        _ => "Status",
    };
}

internal static class LocalCertificateAuthority
{
    public static X509Certificate2 CreateServerCertificate(string directory, out string authorityPath)
    {
        var notBefore = DateTimeOffset.UtcNow.AddDays(-1);
        var notAfter = notBefore.AddDays(3);
        using var authorityKey = RSA.Create(2048);
        var authorityRequest = new CertificateRequest("CN=scripts-e2e-ca", authorityKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        authorityRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        authorityRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        using var authority = authorityRequest.CreateSelfSigned(notBefore, notAfter);
        authorityPath = Path.Combine(directory, "e2e-ca.pem");
        File.WriteAllText(authorityPath, authority.ExportCertificatePem());

        using var serverKey = RSA.Create(2048);
        var serverRequest = new CertificateRequest("CN=127.0.0.1", serverKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        serverRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        serverRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        serverRequest.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        names.AddIpAddress(IPAddress.Parse("127.0.0.2"));
        names.AddDnsName("localhost");
        serverRequest.CertificateExtensions.Add(names.Build());

        var server = serverRequest.Create(authority, notBefore, notAfter, RandomNumberGenerator.GetBytes(16));
        return server.CopyWithPrivateKey(serverKey);
    }

    /// <summary>Creates a server certificate whose validity ended yesterday; the CA itself stays valid.</summary>
    public static X509Certificate2 CreateExpiredServerCertificate(string directory, out string authorityPath)
    {
        var notBefore = DateTimeOffset.UtcNow.AddDays(-10);
        var notAfter = DateTimeOffset.UtcNow.AddDays(-1);
        using var authorityKey = RSA.Create(2048);
        var authorityRequest = new CertificateRequest("CN=scripts-e2e-ca", authorityKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        authorityRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        authorityRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        using var authority = authorityRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-30), DateTimeOffset.UtcNow.AddDays(30));
        authorityPath = Path.Combine(directory, "e2e-ca.pem");
        File.WriteAllText(authorityPath, authority.ExportCertificatePem());

        using var serverKey = RSA.Create(2048);
        var serverRequest = new CertificateRequest("CN=127.0.0.1", serverKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        serverRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        serverRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        serverRequest.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        serverRequest.CertificateExtensions.Add(names.Build());

        var server = serverRequest.Create(authority, notBefore, notAfter, RandomNumberGenerator.GetBytes(16));
        return server.CopyWithPrivateKey(serverKey);
    }

    /// <summary>
    /// Creates a root -> intermediate -> leaf chain and a root-signed CRL that revokes the
    /// intermediate. The leaf itself is not revoked.
    /// </summary>
    public static ServerCertificateChain CreateServerCertificateWithRevokedIntermediate(string directory)
    {
        var notBefore = DateTimeOffset.UtcNow.AddDays(-1);
        var notAfter = DateTimeOffset.UtcNow.AddDays(3);

        using var rootKey = RSA.Create(2048);
        var rootRequest = new CertificateRequest("CN=scripts-e2e-root", rootKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        rootRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        using var root = rootRequest.CreateSelfSigned(notBefore, notAfter);
        var authorityPath = Path.Combine(directory, "e2e-ca.pem");
        File.WriteAllText(authorityPath, root.ExportCertificatePem());

        using var intermediateKey = RSA.Create(2048);
        var intermediateRequest = new CertificateRequest("CN=scripts-e2e-intermediate", intermediateKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        intermediateRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        intermediateRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        using var intermediate = intermediateRequest.Create(root, notBefore, notAfter, RandomNumberGenerator.GetBytes(16));
        using var intermediateWithKey = intermediate.CopyWithPrivateKey(intermediateKey);

        using var leafKey = RSA.Create(2048);
        var leafRequest = new CertificateRequest("CN=127.0.0.1", leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        leafRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        leafRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        leafRequest.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        leafRequest.CertificateExtensions.Add(names.Build());
        using var leaf = leafRequest.Create(intermediateWithKey, notBefore, notAfter, RandomNumberGenerator.GetBytes(16));
        var leafWithKey = leaf.CopyWithPrivateKey(leafKey);

        var builder = new CertificateRevocationListBuilder();
        builder.AddEntry(intermediate.SerialNumberBytes.ToArray(), DateTimeOffset.UtcNow.AddHours(-1), X509RevocationReason.KeyCompromise);
        var crl = builder.Build(root, 1, DateTimeOffset.UtcNow.AddDays(2), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1, DateTimeOffset.UtcNow.AddHours(-1));
        var crlPath = Path.Combine(directory, "ca.crl");
        File.WriteAllText(crlPath, PemEncoding.WriteString("X509 CRL", crl));

        var intermediates = new X509Certificate2Collection(X509CertificateLoader.LoadCertificate(intermediate.RawData));
        return new ServerCertificateChain(leafWithKey, intermediates, authorityPath, crlPath);
    }

    /// <summary>Creates a server certificate and a CRL signed by its CA; the CRL can revoke that server.</summary>
    public static X509Certificate2 CreateServerCertificateWithCrl(string directory, bool revokeServer, out string authorityPath)
    {
        var notBefore = DateTimeOffset.UtcNow.AddDays(-1);
        var notAfter = notBefore.AddDays(3);
        using var authorityKey = RSA.Create(2048);
        var authorityRequest = new CertificateRequest("CN=scripts-e2e-ca", authorityKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        authorityRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        authorityRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        using var authority = authorityRequest.CreateSelfSigned(notBefore, notAfter);
        authorityPath = Path.Combine(directory, "e2e-ca.pem");
        File.WriteAllText(authorityPath, authority.ExportCertificatePem());

        using var serverKey = RSA.Create(2048);
        var serverRequest = new CertificateRequest("CN=127.0.0.1", serverKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        serverRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        serverRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        serverRequest.CertificateExtensions.Add(names.Build());
        var server = serverRequest.Create(authority, notBefore, notAfter, RandomNumberGenerator.GetBytes(16));
        var serverWithKey = server.CopyWithPrivateKey(serverKey);

        var builder = new CertificateRevocationListBuilder();
        if (revokeServer)
        {
            builder.AddEntry(serverWithKey.SerialNumberBytes.ToArray(), DateTimeOffset.UtcNow.AddHours(-1), X509RevocationReason.KeyCompromise);
        }

        var crl = builder.Build(authority, 1, DateTimeOffset.UtcNow.AddDays(2), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1, DateTimeOffset.UtcNow.AddHours(-1));
        File.WriteAllText(Path.Combine(directory, "ca.crl"), PemEncoding.WriteString("X509 CRL", crl));
        return serverWithKey;
    }
}
