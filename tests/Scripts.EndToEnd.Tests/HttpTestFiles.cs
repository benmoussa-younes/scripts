namespace Scripts.EndToEnd.Tests;

internal static class HttpTestFiles
{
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
        string? audit = null,
        string? minimumTls = null)
    {
        var tls = minimumTls is null ? string.Empty : ",\n    \"tls\": { \"minimum_version\": \"" + minimumTls + "\" }";
        var auditLine = audit is null ? string.Empty : ",\n  \"audit\": \"" + audit + "\"";
        var policy = $$"""
            {
              "schema_version": 1,
              "filesystem": { "read": ["${workspace}"] },
              "network": {
                "allow": [{{allow}}],
                "timeouts": { "connect_ms": {{connectMs}}, "total_ms": {{totalMs}} },
                "body_limit_bytes": {{bodyLimit}},
                "redirects": { "maximum": {{redirects}}, "cross_host": {{(crossHost ? "true" : "false")}} }{{tls}}
              }{{auditLine}}
            }
            """;
        return Write(workspace, "policy.json", policy);
    }
}
