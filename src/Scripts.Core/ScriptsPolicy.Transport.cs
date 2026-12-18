// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Net;
using System.Text;
using System.Text.Json;
using Scripts.Core.Json;

namespace Scripts.Core;

public sealed partial class ScriptsPolicy
{
    /// <summary>
    /// The resolved policy as the inherited-policy descriptor: absolute paths, the pins and the
    /// digest. The child reconstructs this object without reading the policy file or resolving DNS.
    /// </summary>
    internal byte[] ToTransportBytes(int runScriptDepth)
    {
        var writer = new JsonWriter();
        writer.BeginObject();
        writer.WriteProperty("schema_version", 2);
        writer.WriteProperty("workspace", Workspace);
        writer.WriteProperty("policy_path", PolicyPath);
        writer.WriteProperty("policy_digest", PolicyDigest);
        writer.WriteProperty("run_script_depth", runScriptDepth);

        writer.WriteName("filesystem");
        writer.BeginObject();
        writer.WriteStringArrayProperty("read", readPaths.Order(StringComparer.Ordinal));
        writer.WriteStringArrayProperty("write", writePaths.Order(StringComparer.Ordinal));
        writer.WriteStringArrayProperty("execute", executePaths.Order(StringComparer.Ordinal));
        writer.EndObject();

        writer.WriteName("process");
        writer.BeginObject();
        writer.WriteName("allow");
        writer.BeginArray();
        foreach (var program in allowedPrograms.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            writer.BeginObject();
            writer.WriteProperty("path", program.Key);
            writer.WriteProperty("sha256", program.Value);
            writer.EndObject();
        }

        writer.EndArray();
        writer.EndObject();

        writer.WriteName("environment");
        writer.BeginObject();
        writer.WriteStringArrayProperty("allow", allowedEnvironment.Order(StringComparer.Ordinal));
        writer.EndObject();

        writer.WriteName("network");
        if (NetworkCapability.IsEnabled)
        {
            WriteNetwork(writer, NetworkCapability);
        }
        else
        {
            writer.WriteNull();
        }

        writer.WriteName("audit");
        if (AuditPath is null)
        {
            writer.WriteNull();
        }
        else
        {
            writer.WriteString(AuditPath);
        }

        writer.WriteName("limits");
        writer.BeginObject();
        writer.WriteProperty("cpu_seconds", Limits.CpuSeconds);
        writer.WriteProperty("file_size_bytes", Limits.FileSizeBytes);
        writer.WriteProperty("open_files", Limits.OpenFiles);
        writer.WriteProperty("processes", Limits.Processes);
        writer.WriteProperty("captured_output_bytes", Limits.CapturedOutputBytes);
        writer.WriteProperty("memory_bytes", Limits.MemoryBytes);
        writer.WriteProperty("wall_seconds", Limits.WallSeconds);
        writer.EndObject();

        writer.EndObject();
        return Encoding.UTF8.GetBytes(writer.ToString());
    }

    /// <summary>The policy of an inherited descriptor; no file read, no DNS and no placeholder expansion.</summary>
    internal static ScriptsPolicy? FromTransport(ReadOnlySpan<byte> payload, out string reason)
    {
        reason = string.Empty;
        if (payload.Length > MaximumPolicyBytes)
        {
            reason = $"the inherited policy exceeds {MaximumPolicyBytes} bytes";
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(payload.ToArray(), new JsonDocumentOptions { MaxDepth = MaximumPolicyDepth });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                reason = "the inherited policy root must be an object";
                return null;
            }

            if (!root.TryGetProperty("schema_version", out var version)
                || !version.TryGetInt32(out var number)
                || number != 2)
            {
                reason = "the inherited policy schema_version must be 2";
                return null;
            }

            if (!TryReadText(root, "workspace", out var workspace)
                || !TryReadText(root, "policy_path", out var policyPath)
                || !TryReadText(root, "policy_digest", out var digest))
            {
                reason = "the inherited policy is missing its workspace, path or digest";
                return null;
            }

            var policy = new ScriptsPolicy(policyPath, workspace) { PolicyDigest = digest };
            if (root.TryGetProperty("run_script_depth", out var depth) && depth.TryGetInt32(out var depthValue))
            {
                policy.RunScriptDepth = Math.Clamp(depthValue, 0, MaximumRunScriptDepth);
            }
            if (root.TryGetProperty("filesystem", out var filesystem))
            {
                if (!ReadStringSet(filesystem, "read", policy.readPaths, out reason)
                    || !ReadStringSet(filesystem, "write", policy.writePaths, out reason)
                    || !ReadStringSet(filesystem, "execute", policy.executePaths, out reason))
                {
                    return null;
                }
            }

            if (root.TryGetProperty("process", out var process)
                && !ReadPinnedPrograms(process, policy.allowedPrograms, out reason))
            {
                return null;
            }

            if (root.TryGetProperty("environment", out var environment)
                && !ReadStringSet(environment, "allow", policy.allowedEnvironment, out reason))
            {
                return null;
            }

            if (root.TryGetProperty("network", out var network) && network.ValueKind != JsonValueKind.Null)
            {
                if (!TryReadNetwork(network, out var networkPolicy, out reason))
                {
                    return null;
                }

                policy.NetworkCapability = networkPolicy;
            }

            if (root.TryGetProperty("audit", out var audit) && audit.ValueKind == JsonValueKind.String)
            {
                policy.AuditPath = audit.GetString();
            }

            if (root.TryGetProperty("limits", out var limits))
            {
                var capturedOutput = limits.TryGetProperty("captured_output_bytes", out var captured)
                    ? captured.GetInt64()
                    : PolicyLimits.Default.CapturedOutputBytes;
                var memoryBytes = limits.TryGetProperty("memory_bytes", out var memory)
                    ? memory.GetInt64()
                    : PolicyLimits.Default.MemoryBytes;
                var wallSeconds = limits.TryGetProperty("wall_seconds", out var wall)
                    ? wall.GetInt64()
                    : PolicyLimits.Default.WallSeconds;
                policy.Limits = new PolicyLimits(
                    limits.GetProperty("cpu_seconds").GetInt64(),
                    limits.GetProperty("file_size_bytes").GetInt64(),
                    limits.GetProperty("open_files").GetInt64(),
                    limits.GetProperty("processes").GetInt64(),
                    capturedOutput,
                    memoryBytes,
                    wallSeconds);
            }

            return policy;
        }
        catch (JsonException exception)
        {
            reason = $"invalid inherited policy: {exception.Message}";
            return null;
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            reason = $"invalid inherited policy: {exception.Message}";
            return null;
        }
    }

    private static void WriteNetwork(JsonWriter writer, NetworkPolicy network)
    {
        writer.BeginObject();
        writer.WriteProperty("tls", network.TlsMinimumVersion == TlsMinimumVersion.Tls13 ? "1.3" : "1.2");
        writer.WriteProperty("connect_ms", network.ConnectTimeoutMilliseconds);
        writer.WriteProperty("total_ms", network.TotalTimeoutMilliseconds);
        writer.WriteProperty("body_limit_bytes", network.BodyLimitBytes);
        writer.WriteProperty("maximum_redirects", network.MaximumRedirects);
        writer.WriteProperty("cross_host", network.AllowCrossHostRedirects);
        writer.WriteProperty("revocation", network.RevocationMode == CrlRevocationMode.Offline ? "offline" : "none");
        writer.WriteProperty("revocation_required", network.RevocationRequired);
        writer.WriteName("cookies");
        if (network.Cookies is null)
        {
            writer.WriteNull();
        }
        else
        {
            writer.BeginObject();
            writer.WriteProperty("maximum", network.Cookies.Maximum);
            writer.WriteProperty("maximum_bytes", network.Cookies.MaximumBytes);
            writer.EndObject();
        }

        writer.WriteName("decompression");
        writer.BeginObject();
        writer.WriteProperty("enabled", network.Decompression.IsEnabled);
        writer.WriteStringArrayProperty("encodings", network.Decompression.Encodings.Order(StringComparer.Ordinal));
        writer.EndObject();
        writer.WriteName("crls");
        writer.BeginArray();
        foreach (var crl in network.Crls)
        {
            writer.WriteString(Convert.ToBase64String(crl.RawData));
        }

        writer.EndArray();
        writer.WriteName("allow");
        writer.BeginArray();
        foreach (var pin in network.Pins)
        {
            writer.BeginObject();
            writer.WriteProperty("host", pin.Endpoint.Host);
            writer.WriteProperty("port", pin.Endpoint.Port);
            writer.WriteProperty("literal", pin.IsLiteral);
            writer.WriteName("addresses");
            writer.BeginArray();
            foreach (var address in pin.Addresses)
            {
                writer.WriteString(address.ToString());
            }

            writer.EndArray();
            writer.EndObject();
        }

        writer.EndArray();
        writer.EndObject();
    }

    private static bool TryReadNetwork(JsonElement network, out NetworkPolicy policy, out string reason)
    {
        policy = NetworkPolicy.None;
        reason = string.Empty;
        var endpoints = new List<NetworkEndpoint>();
        var pins = new List<NetworkPin>();
        if (network.TryGetProperty("allow", out var allow) && allow.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in allow.EnumerateArray())
            {
                var endpoint = new NetworkEndpoint(item.GetProperty("host").GetString()!, item.GetProperty("port").GetInt32());
                var addresses = new List<IPAddress>();
                foreach (var address in item.GetProperty("addresses").EnumerateArray())
                {
                    addresses.Add(IPAddress.Parse(address.GetString()!));
                }

                endpoints.Add(endpoint);
                pins.Add(new NetworkPin(endpoint, addresses, item.GetProperty("literal").GetBoolean()));
            }
        }

        if (endpoints.Count == 0)
        {
            return true;
        }

        var tls = string.Equals(network.GetProperty("tls").GetString(), "1.3", StringComparison.Ordinal)
            ? TlsMinimumVersion.Tls13
            : TlsMinimumVersion.Tls12;
        var revocation = network.TryGetProperty("revocation", out var revocationElement)
            && string.Equals(revocationElement.GetString(), "offline", StringComparison.Ordinal)
                ? CrlRevocationMode.Offline
                : CrlRevocationMode.None;
        var required = network.TryGetProperty("revocation_required", out var requiredElement)
            && requiredElement.ValueKind == JsonValueKind.True;
        var crls = new List<CrlData>();
        if (network.TryGetProperty("crls", out var crlsElement) && crlsElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in crlsElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String
                    || !CrlData.TryParse(Convert.FromBase64String(item.GetString()!), out var crl, out reason))
                {
                    reason = "the inherited policy carries a malformed CRL";
                    return false;
                }

                crls.Add(crl);
            }
        }

        CookieSettings? cookies = null;
        if (network.TryGetProperty("cookies", out var cookiesElement)
            && cookiesElement.ValueKind != JsonValueKind.Null
            && !TryReadNetworkCookies(cookiesElement, out cookies, out reason))
        {
            return false;
        }

        var decompression = DecompressionSettings.EnabledAll;
        if (network.TryGetProperty("decompression", out var decompressionElement)
            && !TryReadNetworkDecompression(decompressionElement, out decompression, out reason))
        {
            return false;
        }

        policy = new NetworkPolicy(
            endpoints,
            pins,
            tls,
            network.GetProperty("connect_ms").GetInt64(),
            network.GetProperty("total_ms").GetInt64(),
            network.GetProperty("body_limit_bytes").GetInt64(),
            network.GetProperty("maximum_redirects").GetInt32(),
            network.GetProperty("cross_host").GetBoolean(),
            revocation,
            crls,
            required,
            cookies,
            decompression);
        return true;
    }

    private static bool TryReadText(JsonElement root, string name, out string value)
    {
        value = string.Empty;
        if (!root.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = element.GetString()!;
        return true;
    }

    private static bool ReadPinnedPrograms(JsonElement process, Dictionary<string, string> destination, out string reason)
    {
        reason = string.Empty;
        if (!process.TryGetProperty("allow", out var values))
        {
            return true;
        }

        if (values.ValueKind != JsonValueKind.Array)
        {
            reason = "the inherited policy `process.allow` must be an array";
            return false;
        }

        foreach (var item in values.EnumerateArray())
        {
            if (destination.Count >= MaximumPolicyArrayEntries)
            {
                reason = $"the inherited policy `process.allow` has more than {MaximumPolicyArrayEntries} entries";
                return false;
            }

            if (item.ValueKind != JsonValueKind.Object
                || !TryRejectUnknown(item, ProcessAllowKeys, "inherited process.allow entry", out reason))
            {
                reason = reason.Length > 0 ? reason : "the inherited policy `process.allow` entries must be objects";
                return false;
            }

            if (!item.TryGetProperty("path", out var pathElement)
                || pathElement.ValueKind != JsonValueKind.String
                || pathElement.GetString() is not { Length: > 0 } program
                || !item.TryGetProperty("sha256", out var hashElement)
                || hashElement.ValueKind != JsonValueKind.String
                || hashElement.GetString() is not { Length: > 0 } hash
                || !IsSha256(hash))
            {
                reason = "the inherited policy `process.allow` entries must carry a path and a 64-character sha256";
                return false;
            }

            if (!destination.TryAdd(program, hash.ToLowerInvariant()))
            {
                reason = $"the inherited policy names `{program}` more than once";
                return false;
            }
        }

        return true;
    }

    private static bool ReadStringSet(JsonElement parent, string name, HashSet<string> destination, out string reason)
    {
        reason = string.Empty;
        if (!parent.TryGetProperty(name, out var values))
        {
            return true;
        }

        if (values.ValueKind != JsonValueKind.Array)
        {
            reason = $"the inherited policy `{name}` must be an array";
            return false;
        }

        foreach (var item in values.EnumerateArray())
        {
            if (destination.Count >= MaximumPolicyArrayEntries)
            {
                reason = $"the inherited policy `{name}` has more than {MaximumPolicyArrayEntries} entries";
                return false;
            }

            if (item.ValueKind != JsonValueKind.String)
            {
                reason = $"the inherited policy `{name}` must contain strings";
                return false;
            }

            destination.Add(item.GetString()!);
        }

        return true;
    }
}
