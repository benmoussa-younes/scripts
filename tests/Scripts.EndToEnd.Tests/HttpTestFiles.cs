// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Net;
using System.Security.Authentication;

namespace Scripts.EndToEnd.Tests;

internal static class HttpTestFiles
{
    public static LocalHttpServer CreateTlsServer(
        string workspace,
        Func<LocalHttpRequest, LocalHttpResponse> handler,
        SslProtocols protocols = SslProtocols.None)
    {
        var certificate = LocalCertificateAuthority.CreateServerCertificate(workspace, out _);
        return new LocalHttpServer(IPAddress.Loopback, handler, certificate, protocols);
    }

    public static LocalHttpServer CreateTlsServerWithCrl(
        string workspace,
        bool revokeServer,
        Func<LocalHttpRequest, LocalHttpResponse> handler,
        SslProtocols protocols = SslProtocols.None)
    {
        var certificate = LocalCertificateAuthority.CreateServerCertificateWithCrl(workspace, revokeServer, out _);
        return new LocalHttpServer(IPAddress.Loopback, handler, certificate, protocols);
    }

    public static string CopyProgram(string workspace, string source)
    {
        var destination = Path.Combine(workspace, Path.GetFileName(source));
        File.Copy(source, destination);
        File.SetUnixFileMode(
            destination,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        return destination;
    }

    public static ScriptsProcessResult RunProfile(string workspace, string policy, string script)
    {
        var authorityPath = Path.Combine(workspace, "e2e-ca.pem");
        return File.Exists(authorityPath)
            ? ScriptsProcess.RunInDirectoryWithEnvironment(
                workspace,
                new Dictionary<string, string> { ["SSL_CERT_FILE"] = authorityPath },
                "run",
                "--no-warnings",
                "--profile",
                policy,
                script)
            : ScriptsProcess.RunInDirectoryWithStandardInput(workspace, "", "run", "--no-warnings", "--profile", policy, script);
    }

    public static string CreateWorkspace() =>
        Directory.CreateTempSubdirectory("scripts-http-e2e-").FullName;

    public static void DeleteWorkspace(string path) => Directory.Delete(path, recursive: true);

    public static string Write(string workspace, string name, string content)
    {
        var path = Path.Combine(workspace, name);
        File.WriteAllText(path, content);
        return path;
    }

    public static string Allow(string host, int port) => $$"""{"host": "{{host}}", "port": {{port}}}""";

    public static string WritePolicy(
        string workspace,
        string allow,
        int bodyLimit = 8 * 1024 * 1024,
        int connectMs = 5000,
        int totalMs = 30000,
        int redirects = 5,
        bool crossHost = false,
        string? cookies = null,
        string? decompression = null,
        string? audit = null,
        string? minimumTls = null,
        string? revocation = null,
        IReadOnlyList<string>? crls = null,
        bool revocationRequired = false,
        bool allowTrustStore = true)
    {
        var tlsParts = new List<string>();
        if (minimumTls is not null)
        {
            tlsParts.Add("\"minimum_version\": \"" + minimumTls + "\"");
        }

        if (revocation is not null)
        {
            tlsParts.Add("\"revocation\": \"" + revocation + "\"");
        }

        if (crls is not null)
        {
            tlsParts.Add("\"crl\": [" + string.Join(", ", crls.Select(path => "\"" + path + "\"")) + "]");
        }

        if (revocationRequired)
        {
            tlsParts.Add("\"revocation_required\": true");
        }

        var tls = tlsParts.Count == 0 ? string.Empty : ",\n    \"tls\": { " + string.Join(", ", tlsParts) + " }";
        var cookiesLine = cookies is null ? string.Empty : ",\n    \"cookies\": " + cookies;
        var decompressionLine = decompression is null ? string.Empty : ",\n    \"decompression\": " + decompression;
        var auditLine = audit is null ? string.Empty : ",\n  \"audit\": \"" + audit + "\"";
        var environmentLine = allowTrustStore
            ? ",\n  \"environment\": { \"allow\": [\"PATH\", \"HOME\", \"LANG\", \"LC_ALL\", \"TZ\", \"SSL_CERT_FILE\"] }"
            : string.Empty;
        var policy = $$"""
            {
              "schema_version": 2,
              "filesystem": { "read": ["${workspace}"] }{{environmentLine}},
              "network": {
                "allow": [{{allow}}],
                "timeouts": { "connect_ms": {{connectMs}}, "total_ms": {{totalMs}} },
                "body_limit_bytes": {{bodyLimit}},
                "redirects": { "maximum": {{redirects}}, "cross_host": {{(crossHost ? "true" : "false")}} }{{tls}}{{cookiesLine}}{{decompressionLine}}
              }{{auditLine}}
            }
            """;
        return Write(workspace, "policy.json", policy);
    }
}
