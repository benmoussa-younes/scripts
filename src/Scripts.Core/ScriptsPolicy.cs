// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Scripts.Core;

public sealed record PolicyLimits(
    long CpuSeconds,
    long FileSizeBytes,
    long OpenFiles,
    long Processes,
    long CapturedOutputBytes,
    long MemoryBytes = 0,
    long WallSeconds = 0)
{
    public static readonly PolicyLimits Default = new(10, 16 * 1024 * 1024, 256, 4096, 8 * 1024 * 1024, 0, 0);
}

public sealed partial class ScriptsPolicy
{
    public const int MaximumRunScriptDepth = 8;

    private const long MaximumPinnedProgramBytes = 256L * 1024 * 1024;

    internal const long MaximumPolicyBytes = 1024 * 1024;

    private const int MaximumPolicyDepth = 64;
    private const int MaximumPolicyArrayEntries = 4096;

    public int RunScriptDepth { get; private set; }

    private static readonly string[] DefaultEnvironment = ["PATH", "HOME", "LANG", "LC_ALL", "TZ"];
    private static readonly string[] TopLevelKeys = ["schema_version", "filesystem", "process", "environment", "network", "limits", "audit"];
    private static readonly string[] FilesystemKeys = ["read", "write", "execute"];
    private static readonly string[] ProcessKeys = ["allow"];
    private static readonly string[] ProcessAllowKeys = ["path", "sha256"];
    private static readonly string[] EnvironmentKeys = ["allow"];
    private static readonly string[] LimitsKeys = ["cpu_seconds", "file_size_bytes", "open_files", "processes", "captured_output_bytes", "memory_bytes", "wall_seconds"];

    private readonly HashSet<string> readPaths = new(StringComparer.Ordinal);
    private readonly HashSet<string> writePaths = new(StringComparer.Ordinal);
    private readonly HashSet<string> executePaths = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> allowedPrograms = new(StringComparer.Ordinal);
    private readonly HashSet<string> allowedEnvironment = new(StringComparer.Ordinal);

    private ScriptsPolicy(string policyPath, string workspace)
    {
        PolicyPath = policyPath;
        Workspace = workspace;
    }

    public string PolicyPath { get; }

    public string PolicyDigest { get; private set; } = string.Empty;

    public string Workspace { get; }

    public IReadOnlyCollection<string> ReadPaths => readPaths;

    public IReadOnlyCollection<string> WritePaths => writePaths;

    public IReadOnlyCollection<string> ExecutePaths => executePaths;

    public IReadOnlyCollection<string> AllowedPrograms => allowedPrograms.Keys;

    public IReadOnlySet<string> AllowedEnvironment => allowedEnvironment;

    /// <summary>The parsed <c>network</c> object; <see cref="NetworkPolicy.IsEnabled"/> is false when no host is allowed.</summary>
    public NetworkPolicy NetworkCapability { get; private set; } = NetworkPolicy.None;

    public bool Network => NetworkCapability.IsEnabled;

    public PolicyLimits Limits { get; private set; } = PolicyLimits.Default;

    private static readonly IReadOnlySet<string> LoaderEnvironmentVariables = new HashSet<string>(StringComparer.Ordinal)
    {
        "LD_PRELOAD",
        "LD_LIBRARY_PATH",
        "LD_AUDIT",
        "GCONV_PATH",
    };

    public string? AuditPath { get; private set; }

    public bool AllowsProgram(string resolvedPath) =>
        allowedPrograms.ContainsKey(CanonicalProgramPath(resolvedPath));

    public bool AllowsEnvironment(string name) => allowedEnvironment.Contains(name);

    public bool AllowsReadPath(string path, bool followLinks)
    {
        var fullPath = Path.GetFullPath(path);
        if (followLinks)
        {
            fullPath = CanonicalProgramPath(fullPath);
        }

        foreach (var root in readPaths.Concat(writePaths))
        {
            if (fullPath == root || fullPath.StartsWith(root.TrimEnd('/') + "/", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public bool AllowsWritePath(string path, bool followLinks)
    {
        var fullPath = Path.GetFullPath(path);
        if (followLinks)
        {
            fullPath = CanonicalProgramPath(fullPath);
        }

        foreach (var root in writePaths)
        {
            if (fullPath == root || fullPath.StartsWith(root.TrimEnd('/') + "/", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public static bool TryLoad(string policyPath, string workspace, out ScriptsPolicy policy, out string reason) =>
        TryLoad(policyPath, workspace, Dns.GetHostAddresses, out policy, out reason);

    internal static bool TryLoad(string policyPath, string workspace, Func<string, IPAddress[]> resolver, out ScriptsPolicy policy, out string reason)
    {
        policy = null!;
        reason = string.Empty;
        string fullPolicyPath;
        string fullWorkspace;
        try
        {
            fullPolicyPath = Path.GetFullPath(policyPath);
            fullWorkspace = Path.GetFullPath(workspace);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            reason = exception.Message;
            return false;
        }

        string text;
        string digest;
        try
        {
            using var stream = new FileStream(fullPolicyPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaximumPolicyBytes)
            {
                reason = $"the policy `{fullPolicyPath}` exceeds {MaximumPolicyBytes} bytes";
                return false;
            }

            var policyBytes = new byte[(int)stream.Length];
            stream.ReadExactly(policyBytes);
            digest = Convert.ToHexString(SHA256.HashData(policyBytes)).ToLowerInvariant();
            text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(policyBytes);
            if (text.Length > 0 && text[0] == '\uFEFF')
            {
                text = text[1..];
            }
        }
        catch (DecoderFallbackException)
        {
            reason = $"the policy `{fullPolicyPath}` is not valid UTF-8";
            return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            reason = $"cannot read `{fullPolicyPath}`: {exception.Message}";
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = MaximumPolicyDepth });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                reason = "the policy root must be a JSON object";
                return false;
            }

            if (!TryRejectUnknown(root, TopLevelKeys, "policy", out reason))
            {
                return false;
            }

            if (!TryReadVersion(root, out reason))
            {
                return false;
            }

            var result = new ScriptsPolicy(fullPolicyPath, fullWorkspace) { PolicyDigest = digest };
            var policyDirectory = Path.GetDirectoryName(fullPolicyPath) ?? fullWorkspace;
            if (!result.ReadFilesystem(root, policyDirectory, out reason)
                || !result.ReadProcess(root, policyDirectory, out reason)
                || !result.ValidateRunnableSet(out reason)
                || !result.ReadEnvironment(root, out reason)
                || !result.ReadNetwork(root, resolver, out reason)
                || !result.ReadLimits(root, out reason)
                || !result.ReadAudit(root, policyDirectory, out reason))
            {
                return false;
            }

            policy = result;
            return true;
        }
        catch (JsonException exception)
        {
            reason = $"invalid JSON: {exception.Message}";
            return false;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            reason = exception.Message;
            return false;
        }
    }

    private static bool TryReadVersion(JsonElement root, out string reason)
    {
        reason = string.Empty;
        if (!root.TryGetProperty("schema_version", out var version)
            || version.ValueKind != JsonValueKind.Number
            || !version.TryGetInt32(out var number))
        {
            reason = "`schema_version` is required and must be the integer 2";
            return false;
        }

        if (number != 2)
        {
            reason = $"unsupported policy schema_version `{number}`; this build accepts 2";
            return false;
        }

        return true;
    }

    private bool ReadFilesystem(JsonElement root, string policyDirectory, out string reason)
    {
        reason = string.Empty;
        if (!root.TryGetProperty("filesystem", out var filesystem))
        {
            return true;
        }

        if (filesystem.ValueKind != JsonValueKind.Object)
        {
            reason = "`filesystem` must be an object";
            return false;
        }

        if (!TryRejectUnknown(filesystem, FilesystemKeys, "filesystem", out reason))
        {
            return false;
        }

        return TryReadPathArray(filesystem, "read", readPaths, policyDirectory, followLinks: true, out reason)
            && TryReadPathArray(filesystem, "write", writePaths, policyDirectory, followLinks: false, out reason)
            && TryReadPathArray(filesystem, "execute", executePaths, policyDirectory, followLinks: true, out reason);
    }

    private bool ReadProcess(JsonElement root, string policyDirectory, out string reason)
    {
        reason = string.Empty;
        if (!root.TryGetProperty("process", out var process))
        {
            return true;
        }

        if (process.ValueKind != JsonValueKind.Object)
        {
            reason = "`process` must be an object";
            return false;
        }

        if (!TryRejectUnknown(process, ProcessKeys, "process", out reason))
        {
            return false;
        }

        if (!process.TryGetProperty("allow", out var allow))
        {
            return true;
        }

        if (allow.ValueKind != JsonValueKind.Array)
        {
            reason = "`process.allow` must be an array of `{ path, sha256 }` objects";
            return false;
        }

        foreach (var item in allow.EnumerateArray())
        {
            if (allowedPrograms.Count >= MaximumPolicyArrayEntries)
            {
                reason = $"`process.allow` has more than {MaximumPolicyArrayEntries} entries";
                return false;
            }

            if (item.ValueKind != JsonValueKind.Object)
            {
                reason = "`process.allow` entries must be objects with `path` and `sha256`";
                return false;
            }

            if (!TryRejectUnknown(item, ProcessAllowKeys, "process.allow entry", out reason))
            {
                return false;
            }

            if (!item.TryGetProperty("path", out var pathElement)
                || pathElement.ValueKind != JsonValueKind.String
                || pathElement.GetString() is not { Length: > 0 } program)
            {
                reason = "`process.allow[].path` must be a non-empty string";
                return false;
            }

            if (!item.TryGetProperty("sha256", out var hashElement)
                || hashElement.ValueKind != JsonValueKind.String
                || hashElement.GetString() is not { Length: > 0 } hash)
            {
                reason = "`process.allow[].sha256` is required and must be 64 hexadecimal characters";
                return false;
            }

            if (!IsSha256(hash))
            {
                reason = $"`process.allow[].sha256` for `{program}` must be 64 hexadecimal characters";
                return false;
            }

            string resolved;
            try
            {
                resolved = ResolvePath(program, policyDirectory, Workspace, followLinks: true);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                reason = $"`process.allow` path `{program}`: {exception.Message}";
                return false;
            }

            if (allowedPrograms.ContainsKey(resolved))
            {
                reason = $"`process.allow` names `{resolved}` more than once";
                return false;
            }

            if (!TryVerifyPinnedProgram(resolved, hash.ToLowerInvariant(), out reason))
            {
                return false;
            }

            allowedPrograms.Add(resolved, hash.ToLowerInvariant());
        }

        if (allowedPrograms.Count > 0 && executePaths.Count == 0)
        {
            reason = "`process.allow` requires a `filesystem.execute` entry for each allowed program";
            return false;
        }

        foreach (var program in allowedPrograms.Keys)
        {
            if (!executePaths.Contains(program))
            {
                reason = $"`process.allow` names `{program}` but `filesystem.execute` does not grant it";
                return false;
            }
        }

        return true;
    }

    private static bool IsSha256(string value) =>
        value.Length == 64 && value.All(char.IsAsciiHexDigit);

    /// <summary>
    /// Re-checks one allowed program against its pin. The namespace launcher calls this before it
    /// applies the sandbox: the launcher is outside the parent's Landlock and adds its execute rule
    /// by path, so a file replaced after policy load would otherwise be granted.
    /// </summary>
    internal bool TryVerifyPinnedProgram(string path, out string reason)
    {
        var canonical = CanonicalProgramPath(path);
        if (!allowedPrograms.TryGetValue(canonical, out var expectedSha256))
        {
            reason = $"`process.allow` does not pin `{canonical}`";
            return false;
        }

        return TryVerifyPinnedProgram(canonical, expectedSha256, out reason);
    }

    private static bool TryVerifyPinnedProgram(string path, string expectedSha256, out string reason)
    {
        reason = string.Empty;
        try
        {
            if (!File.Exists(path))
            {
                reason = $"`process.allow` path `{path}` is not a regular executable file";
                return false;
            }

            var info = new FileInfo(path);
            if (info.Length == 0)
            {
                reason = $"`process.allow` path `{path}` is not a regular executable file";
                return false;
            }

            if (info.Length > MaximumPinnedProgramBytes)
            {
                reason = $"`process.allow` path `{path}` exceeds {MaximumPinnedProgramBytes} bytes";
                return false;
            }

            if (!OperatingSystem.IsLinux())
            {
                reason = "`process.allow` pins are only supported on Linux";
                return false;
            }

            var mode = File.GetUnixFileMode(path);
            if ((mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) == 0)
            {
                reason = $"`process.allow` path `{path}` is not executable";
                return false;
            }

            using var stream = File.OpenRead(path);
            var actualSha256 = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            if (!string.Equals(actualSha256, expectedSha256, StringComparison.Ordinal))
            {
                reason = $"`process.allow` path `{path}` has sha256 `{actualSha256}`, not the pinned `{expectedSha256}`";
                return false;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            reason = $"cannot verify `process.allow` path `{path}`: {exception.Message}";
            return false;
        }

        return true;
    }

    /// <summary>
    /// The runnable set is the executable set: an execute path outside `process.allow` would let an
    /// allowed program run a program the policy never enumerated (for example `find -exec`).
    /// </summary>
    private bool ValidateRunnableSet(out string reason)
    {
        reason = string.Empty;
        foreach (var path in executePaths)
        {
            if (!allowedPrograms.ContainsKey(path))
            {
                reason = $"`filesystem.execute` names `{path}` but `process.allow` does not grant it; every executable path must be runnable through the allowlist";
                return false;
            }

            if (AllowsWritePath(path, followLinks: true))
            {
                reason = $"`filesystem.execute` names `{path}` inside a `filesystem.write` root; a script could replace the allowed program with another executable";
                return false;
            }
        }

        return true;
    }

    private bool ReadEnvironment(JsonElement root, out string reason)
    {
        reason = string.Empty;
        if (root.TryGetProperty("environment", out var environment))
        {
            if (environment.ValueKind != JsonValueKind.Object)
            {
                reason = "`environment` must be an object";
                return false;
            }

            if (!TryRejectUnknown(environment, EnvironmentKeys, "environment", out reason))
            {
                return false;
            }

            if (environment.TryGetProperty("allow", out var allow))
            {
                if (!TryReadStringArray(allow, "environment.allow", out var names, out reason))
                {
                    return false;
                }

                foreach (var name in names)
                {
                    if (name.Length == 0 || name.Contains('=') || name.Contains('\0'))
                    {
                        reason = $"invalid environment variable name `{name}`";
                        return false;
                    }

                    if (LoaderEnvironmentVariables.Contains(name))
                    {
                        reason = $"environment variable `{name}` can inject native code and is refused";
                        return false;
                    }

                    allowedEnvironment.Add(name);
                }

                return true;
            }
        }

        foreach (var name in DefaultEnvironment)
        {
            allowedEnvironment.Add(name);
        }

        return true;
    }

    private bool ReadLimits(JsonElement root, out string reason)
    {
        reason = string.Empty;
        if (!root.TryGetProperty("limits", out var limits))
        {
            return true;
        }

        if (limits.ValueKind != JsonValueKind.Object)
        {
            reason = "`limits` must be an object";
            return false;
        }

        if (!TryRejectUnknown(limits, LimitsKeys, "limits", out reason))
        {
            return false;
        }

        var current = PolicyLimits.Default;
        var cpuSeconds = current.CpuSeconds;
        var fileSize = current.FileSizeBytes;
        var openFiles = current.OpenFiles;
        var processCount = current.Processes;
        var capturedOutput = current.CapturedOutputBytes;
        var memoryBytes = current.MemoryBytes;
        var wallSeconds = current.WallSeconds;
        if (limits.TryGetProperty("cpu_seconds", out var cpu) && !TryReadPositive(cpu, "limits.cpu_seconds", out cpuSeconds, out reason))
        {
            return false;
        }

        if (limits.TryGetProperty("file_size_bytes", out var size) && !TryReadPositive(size, "limits.file_size_bytes", out fileSize, out reason))
        {
            return false;
        }

        if (limits.TryGetProperty("open_files", out var files) && !TryReadPositive(files, "limits.open_files", out openFiles, out reason))
        {
            return false;
        }

        if (limits.TryGetProperty("processes", out var processes) && !TryReadPositive(processes, "limits.processes", out processCount, out reason))
        {
            return false;
        }

        if (limits.TryGetProperty("captured_output_bytes", out var captured) && !TryReadPositive(captured, "limits.captured_output_bytes", out capturedOutput, out reason))
        {
            return false;
        }

        if (limits.TryGetProperty("memory_bytes", out var memory) && !TryReadPositive(memory, "limits.memory_bytes", out memoryBytes, out reason))
        {
            return false;
        }

        if (limits.TryGetProperty("wall_seconds", out var wall) && !TryReadPositive(wall, "limits.wall_seconds", out wallSeconds, out reason))
        {
            return false;
        }

        if (memoryBytes is > 0 and < 64 * 1024 * 1024)
        {
            reason = "`limits.memory_bytes` must be at least 67108864";
            return false;
        }

        if (memoryBytes > (1L << 40))
        {
            reason = "`limits.memory_bytes` must not exceed 1099511627776";
            return false;
        }

        if (wallSeconds > 86400)
        {
            reason = "`limits.wall_seconds` must not exceed 86400";
            return false;
        }

        if (capturedOutput is < 4096 or > Scripts.Core.Limits.MaximumCollectionLength)
        {
            reason = $"`limits.captured_output_bytes` must be from 4096 to {Scripts.Core.Limits.MaximumCollectionLength}";
            return false;
        }

        if (processCount < 1024)
        {
            reason = "`limits.processes` must be at least 1024: the .NET runtime needs threads for its own infrastructure";
            return false;
        }

        if (openFiles < 64)
        {
            reason = "`limits.open_files` must be at least 64: the runtime needs descriptors for its own streams";
            return false;
        }

        if (fileSize < 65536)
        {
            reason = "`limits.file_size_bytes` must be at least 65536";
            return false;
        }

        Limits = new PolicyLimits(cpuSeconds, fileSize, openFiles, processCount, capturedOutput, memoryBytes, wallSeconds);
        return true;
    }

    private bool ReadAudit(JsonElement root, string policyDirectory, out string reason)
    {
        reason = string.Empty;
        if (!root.TryGetProperty("audit", out var audit))
        {
            return true;
        }

        if (audit.ValueKind != JsonValueKind.String || audit.GetString() is not { Length: > 0 } path)
        {
            reason = "`audit` must be a non-empty path string";
            return false;
        }

        AuditPath = ResolvePath(path, policyDirectory, Workspace, followLinks: true);
        if (AllowsWritePath(AuditPath, followLinks: true))
        {
            reason = $"`audit` path `{AuditPath}` is inside a `filesystem.write` root; the script could forge audit records";
            return false;
        }

        return true;
    }

    private bool TryReadPathArray(
        JsonElement parent,
        string name,
        HashSet<string> destination,
        string policyDirectory,
        bool followLinks,
        out string reason)
    {
        reason = string.Empty;
        if (!parent.TryGetProperty(name, out var values))
        {
            return true;
        }

        if (!TryReadStringArray(values, $"filesystem.{name}", out var paths, out reason))
        {
            return false;
        }

        foreach (var path in paths)
        {
            destination.Add(ResolvePath(path, policyDirectory, Workspace, followLinks));
        }

        return true;
    }

    private static bool TryReadStringArray(JsonElement element, string name, out List<string> values, out string reason)
    {
        values = [];
        reason = string.Empty;
        if (element.ValueKind != JsonValueKind.Array)
        {
            reason = $"`{name}` must be an array of strings";
            return false;
        }

        foreach (var item in element.EnumerateArray())
        {
            if (values.Count >= MaximumPolicyArrayEntries)
            {
                reason = $"`{name}` has more than {MaximumPolicyArrayEntries} entries";
                return false;
            }

            if (item.ValueKind != JsonValueKind.String || item.GetString() is not { Length: > 0 } value)
            {
                reason = $"`{name}` must contain non-empty strings";
                return false;
            }

            values.Add(value);
        }

        return true;
    }

    private static bool TryReadPositive(JsonElement element, string name, out long value, out string reason)
    {
        reason = string.Empty;
        value = 0;
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt64(out value) || value <= 0)
        {
            reason = $"`{name}` must be a positive integer";
            return false;
        }

        return true;
    }

    private static bool TryRejectUnknown(JsonElement element, string[] allowed, string name, out string reason)
    {
        reason = string.Empty;
        foreach (var property in element.EnumerateObject())
        {
            if (!allowed.Contains(property.Name, StringComparer.Ordinal))
            {
                reason = $"unknown key `{property.Name}` in `{name}`";
                return false;
            }
        }

        return true;
    }

    private static string ResolvePath(string path, string policyDirectory, string workspace, bool followLinks)
    {
        var expanded = path.Replace("${workspace}", workspace, StringComparison.Ordinal);
        if (expanded.Contains("${", StringComparison.Ordinal))
        {
            throw new ArgumentException($"unsupported policy placeholder in `{path}`");
        }

        if (expanded.Length == 0 || expanded.Contains('\0'))
        {
            throw new ArgumentException("a policy path must be non-empty and must not contain NUL");
        }

        if (!Path.IsPathRooted(expanded))
        {
            expanded = Path.Combine(policyDirectory, expanded);
        }

        var fullPath = Path.GetFullPath(expanded);
        return followLinks ? CanonicalProgramPath(fullPath) : fullPath;
    }

    private static string CanonicalProgramPath(string path)
    {
        var fullPath = Path.GetFullPath(path);
        try
        {
            var target = File.ResolveLinkTarget(fullPath, returnFinalTarget: true);
            return target is null ? fullPath : Path.GetFullPath(target.FullName);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return fullPath;
        }
    }
}
