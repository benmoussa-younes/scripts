// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json;
using Scripts.Core;
using Scripts.Runtime.Platform;

namespace Scripts.Runtime.Tests;

public sealed class PolicyAuditTests
{
    [Fact]
    public void Http_audit_records_host_port_method_and_status_without_the_url_or_headers()
    {
        var directory = Path.Combine(Path.GetTempPath(), "scripts-audit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var policyPath = Path.Combine(directory, "policy.json");
            File.WriteAllText(policyPath, """{ "schema_version": 2 }""");
            var auditPath = Path.Combine(directory, "audit.jsonl");
            Assert.True(ScriptsPolicy.TryLoad(policyPath, directory, out var policy, out var policyReason), policyReason);
            Assert.True(PolicyAudit.TryOpen(auditPath, policy, out var audit, out var auditReason), auditReason);
            var openAudit = audit!;
            using (openAudit)
            {
                openAudit.RecordHttp("allow", "api.example.com", 443, "GET", 200);
                openAudit.RecordHttp("deny", "api.example.com", 443, "POST", 0, "network_denied");
                Assert.Throws<ArgumentException>(
                    () => openAudit.RecordHttp("error", "api.example.com", 443, "GET", 0, "http://secret.example/path"));
            }

            var allLines = File.ReadAllLines(auditPath);
            var lines = allLines
                .Where(line => line.StartsWith("{\"event\":\"http\"", StringComparison.Ordinal))
                .ToList();
            Assert.Equal(2, lines.Count);
            Assert.Contains(allLines, line => line.StartsWith("{\"event\":\"start\",\"decision\":\"policy\"", StringComparison.Ordinal));
            Assert.Contains(allLines, line => line.StartsWith("{\"event\":\"start\",\"decision\":\"digest\"", StringComparison.Ordinal));
            using (var allow = JsonDocument.Parse(lines[0]))
            {
                var root = allow.RootElement;
                Assert.Equal("http", root.GetProperty("event").GetString());
                Assert.Equal("allow", root.GetProperty("decision").GetString());
                Assert.Equal("api.example.com", root.GetProperty("host").GetString());
                Assert.Equal(443, root.GetProperty("port").GetInt32());
                Assert.Equal("GET", root.GetProperty("method").GetString());
                Assert.Equal(200, root.GetProperty("status").GetInt32());
                Assert.False(root.TryGetProperty("url", out _));
                Assert.False(root.TryGetProperty("headers", out _));
            }

            using (var deny = JsonDocument.Parse(lines[1]))
            {
                Assert.Equal("network_denied", deny.RootElement.GetProperty("error").GetString());
                Assert.Equal(0, deny.RootElement.GetProperty("status").GetInt32());
            }

            var auditText = string.Join("\n", lines);
            Assert.DoesNotContain("https://", auditText, StringComparison.Ordinal);
            Assert.DoesNotContain("authorization", auditText, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Inherited_descriptor_duplicate_is_checked_and_closed()
    {
        var directory = Path.Combine(Path.GetTempPath(), "scripts-audit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var policyPath = Path.Combine(directory, "policy.json");
            File.WriteAllText(policyPath, """{ "schema_version": 2 }""");
            var auditPath = Path.Combine(directory, "audit.jsonl");
            Assert.True(ScriptsPolicy.TryLoad(policyPath, directory, out var policy, out var policyReason), policyReason);
            Assert.True(PolicyAudit.TryOpen(auditPath, policy, out var audit, out var auditReason), auditReason);
            var openAudit = audit!;

            Assert.True(openAudit.TryDuplicateInherited(out var duplicate, out var duplicateReason), duplicateReason);
            Assert.True(duplicate >= 0);
            Libc.Close(duplicate);

            openAudit.Dispose();
            Assert.False(openAudit.TryDuplicateInherited(out var closed, out var closedReason));
            Assert.Equal(-1, closed);
            Assert.Contains("closed", closedReason, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
