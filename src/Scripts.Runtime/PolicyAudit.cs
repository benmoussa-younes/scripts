using System.Security.Cryptography;
using System.Text;
using Scripts.Core;
using Scripts.Core.Json;
using Scripts.Runtime.Http;

namespace Scripts.Runtime;

public sealed class PolicyAudit : IDisposable
{
    private readonly StreamWriter writer;
    private readonly object gate = new();
    private bool disposed;

    private PolicyAudit(StreamWriter writer) => this.writer = writer;

    public static bool TryOpen(string path, ScriptsPolicy policy, out PolicyAudit? audit, out string reason)
    {
        audit = null;
        reason = string.Empty;
        try
        {
            var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
            var writer = new StreamWriter(stream, new UTF8Encoding(false));
            audit = new PolicyAudit(writer);
            audit.Record("start", "policy", policy.PolicyPath);
            audit.Record("start", "digest", Digest(policy.PolicyPath));
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            reason = $"cannot open audit file `{path}`: {exception.Message}";
            return false;
        }
    }

    public void Record(string kind, string decision, string target)
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            var document = new JsonWriter();
            document.BeginObject();
            document.WriteProperty("event", kind);
            document.WriteProperty("decision", decision);
            document.WriteProperty("target", target);
            document.EndObject();
            writer.WriteLine(document.ToString());
            writer.Flush();
        }
    }

    /// <summary>
    /// Writes an HTTP decision with the host, port, method and status only: the URL, its query and
    /// its headers (which may carry a secret) never enter the audit file.
    /// </summary>
    public void RecordHttp(string decision, string host, int port, string method, int status, string? error = null)
    {
        if (error is not null && !HttpErrorKinds.IsKnown(error))
        {
            throw new ArgumentException("the audit error must be an HTTP error kind", nameof(error));
        }

        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            var document = new JsonWriter();
            document.BeginObject();
            document.WriteProperty("event", "http");
            document.WriteProperty("decision", decision);
            document.WriteProperty("host", host);
            document.WriteProperty("port", port);
            document.WriteProperty("method", method);
            document.WriteProperty("status", status);
            if (error is not null)
            {
                document.WriteProperty("error", error);
            }

            document.EndObject();
            writer.WriteLine(document.ToString());
            writer.Flush();
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            writer.Dispose();
        }
    }

    private static string Digest(string path)
    {
        try
        {
            return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return "unreadable:" + exception.GetType().Name;
        }
    }
}
