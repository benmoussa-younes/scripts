using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Scripts.Core;
using Scripts.Core.Json;
using Scripts.Runtime.Http;
using Scripts.Runtime.Platform;

namespace Scripts.Runtime;

public sealed class PolicyAudit : IDisposable
{
    private readonly FileStream stream;
    private readonly FileStream? inheritedStream;
    private readonly StreamWriter writer;
    private readonly object gate = new();
    private bool disposed;

    private PolicyAudit(FileStream stream, StreamWriter writer, FileStream? inheritedStream = null)
    {
        this.stream = stream;
        this.writer = writer;
        this.inheritedStream = inheritedStream;
    }

    /// <summary>The open audit descriptor used by this process.</summary>
    public int FileDescriptor => (int)stream.SafeFileHandle.DangerousGetHandle();

    /// <summary>
    /// The independent append descriptor inherited by a process.run_script child. A second open of the
    /// audit file has its own position, so the parent's and the child's lines append atomically; a
    /// descriptor dup would share one position and interleave the lines.
    /// </summary>
    public int InheritedFileDescriptor => inheritedStream is null ? -1 : (int)inheritedStream.SafeFileHandle.DangerousGetHandle();

    /// <summary>
    /// Wraps the parent's audit descriptor: the child inherits the parent's Landlock domain, so it cannot
    /// reopen the audit path; writes go to the already-open file description and append atomically.
    /// </summary>
    public static PolicyAudit FromInheritedDescriptor(int fileDescriptor, ScriptsPolicy policy)
    {
        var stream = new FileStream(new SafeFileHandle((nint)fileDescriptor, ownsHandle: true), FileAccess.Write, 4096);
        ForceAppend(stream);
        var writer = new StreamWriter(stream, new UTF8Encoding(false));
        var audit = new PolicyAudit(stream, writer);
        audit.Record("start", "policy", policy.PolicyPath);
        audit.Record("start", "digest", policy.PolicyDigest);
        return audit;
    }

    public static bool TryOpen(string path, ScriptsPolicy policy, out PolicyAudit? audit, out string reason)
    {
        audit = null;
        reason = string.Empty;
        try
        {
            var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            ForceAppend(stream);
            var inheritedStream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            ForceAppend(inheritedStream);
            var writer = new StreamWriter(stream, new UTF8Encoding(false));
            audit = new PolicyAudit(stream, writer, inheritedStream);
            audit.Record("start", "policy", policy.PolicyPath);
            audit.Record("start", "digest", policy.PolicyDigest.Length > 0 ? policy.PolicyDigest : Digest(policy.PolicyPath));
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            reason = $"cannot open audit file `{path}`: {exception.Message}";
            return false;
        }
    }

    private static void ForceAppend(FileStream stream)
    {
        var descriptor = (int)stream.SafeFileHandle.DangerousGetHandle();
        var flags = Libc.FileControl(descriptor, Libc.GetFileStatusFlags, 0);
        if (flags >= 0)
        {
            Libc.FileControl(descriptor, Libc.SetFileStatusFlags, (nint)(flags | Libc.AppendFileStatusFlag));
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
            inheritedStream?.Dispose();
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
