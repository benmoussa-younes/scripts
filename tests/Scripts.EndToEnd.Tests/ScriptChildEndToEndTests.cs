// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using static Scripts.EndToEnd.Tests.HttpTestFiles;

namespace Scripts.EndToEnd.Tests;

public sealed class ScriptChildEndToEndTests
{
    [Fact]
    public void A_script_captures_output_arguments_stdin_and_the_audit_digest()
    {
        var workspace = CreateWorkspace();
        try
        {
            var audit = Path.Combine(workspace, "audit.jsonl");
            var policy = WriteRunPolicy(workspace, audit: audit);
            var child = Write(workspace, "child.scs", """
                let arguments = process.arguments()
                let separator = "|"
                io.write_standard_output_line("child:{arguments.join(separator)}")
                io.write_standard_error_line("err:{arguments[0]}")
                let input = io.read_standard_input()?
                io.write_standard_output_line("stdin:{input}")
                """);
            var script = Write(workspace, "parent.scs", """
                let request = process.request("child.scs", ["alpha", "--profile", "/etc/passwd"]).with_standard_input("input-text")
                match process.run(request) {
                    ok(result) => {
                        io.write_standard_output_line("{result.exit_code}")
                        io.write_standard_output_line(result.standard_output.trim_whitespace())
                        io.write_standard_output_line(result.standard_error.trim_whitespace())
                        io.write_standard_output_line(result.program)
                    }
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.RunInDirectoryWithStandardInput(workspace, "", "run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("0\nchild:alpha|--profile|/etc/passwd\nstdin:input-text\nerr:alpha\nchild.scs\n", result.StandardOutput);
            var auditText = File.ReadAllText(audit);
            var digests = File.ReadAllLines(audit)
                .Where(line => line.Contains("\"event\":\"start\"", StringComparison.Ordinal)
                    && line.Contains("\"decision\":\"digest\"", StringComparison.Ordinal))
                .Select(line => JsonDocument.Parse(line).RootElement.GetProperty("target").GetString())
                .ToList();
            Assert.Equal(2, digests.Count);
            Assert.Equal(digests[0], digests[1]);
            foreach (var line in File.ReadAllLines(audit))
            {
                using var document = JsonDocument.Parse(line);
            }
            Assert.Contains("script", auditText, StringComparison.Ordinal);
            Assert.Contains(child, auditText, StringComparison.Ordinal);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_script_runs_without_a_profile()
    {
        var workspace = CreateWorkspace();
        try
        {
            Write(workspace, "child.scs", """io.write_standard_output_line("child-ran")""");
            var script = Write(workspace, "parent.scs", """
                match process.run(process.request("child.scs", [])) {
                    ok(result) => io.write_standard_output_line(result.standard_output.trim_whitespace())
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.RunInDirectoryWithStandardInput(workspace, "", "run", "--no-warnings", script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("child-ran\n", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_script_refuses_a_missing_or_non_scs_child()
    {
        var workspace = CreateWorkspace();
        try
        {
            var policy = WriteRunPolicy(workspace);
            Write(workspace, "tool.txt", "#!/usr/bin/env bash\necho not-a-script\n");
            var script = Write(workspace, "parent.scs", """
                match process.run(process.request("missing.scs", [])) {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line("missing:{failure.kind}")
                }
                match process.run(process.request("./tool.txt", [])) {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line("extension:{failure.kind}")
                }
                """);

            var result = ScriptsProcess.RunInDirectoryWithStandardInput(workspace, "", "run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("missing:not_found\nextension:script_launcher_refused\n", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_script_refuses_a_child_outside_the_read_roots()
    {
        var workspace = CreateWorkspace();
        var outside = Directory.CreateTempSubdirectory("scripts-run-script-outside-");
        try
        {
            Write(outside.FullName, "child.scs", """io.write_standard_output_line("outside-ran")""");
            var childPath = Path.Combine(outside.FullName, "child.scs");
            var policy = WriteRunPolicy(workspace);
            var script = Write(workspace, "parent.scs", $$"""
                match process.run(process.request("{{childPath}}", [])) {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.RunInDirectoryWithStandardInput(workspace, "", "run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("permission_denied\n", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
            outside.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_script_child_uses_the_parent_allowlist()
    {
        var workspace = CreateWorkspace();
        try
        {
            var echo = CopyProgram(workspace, "/usr/bin/echo");
            var policy = WriteRunPolicy(workspace, echoPath: echo);
            Write(workspace, "child.scs", $$"""
                match process.run(process.request("{{echo}}", ["child-allowlist"])) {
                    ok(result) => io.write_standard_output_line("ran:{result.standard_output.trim_whitespace()}")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);
            var script = Write(workspace, "parent.scs", """
                match process.run(process.request("child.scs", [])) {
                    ok(result) => io.write_standard_output_line(result.standard_output.trim_whitespace())
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.RunInDirectoryWithStandardInput(workspace, "", "run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("ran:child-allowlist\n", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_script_child_cannot_escape_the_parent_allowlist()
    {
        var workspace = CreateWorkspace();
        try
        {
            var echo = CopyProgram(workspace, "/usr/bin/echo");
            var id = CopyProgram(workspace, "/usr/bin/id");
            var policy = WriteRunPolicy(workspace, echoPath: echo);
            Write(workspace, "child.scs", $$"""
                match process.run(process.request("{{id}}", ["-un"])) {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);
            var script = Write(workspace, "parent.scs", """
                match process.run(process.request("child.scs", [])) {
                    ok(result) => io.write_standard_output_line(result.standard_output.trim_whitespace())
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.RunInDirectoryWithStandardInput(workspace, "", "run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("permission_denied\n", result.StandardOutput);
            Assert.DoesNotContain(Environment.UserName, result.StandardOutput, StringComparison.Ordinal);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public async Task The_policy_file_is_not_reread_when_it_changes_before_the_child_starts()
    {
        var workspace = CreateWorkspace();
        try
        {
            var echo = CopyProgram(workspace, "/usr/bin/echo");
            var policy = WriteRunPolicy(workspace);
            Write(workspace, "child.scs", $$"""
                match process.run(process.request("{{echo}}", ["transport-ran"])) {
                    ok(result) => io.write_standard_output_line("ran:{result.standard_output.trim_whitespace()}")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);
            var script = Write(workspace, "parent.scs", """
                time.sleep_milliseconds(1000)?
                match process.run(process.request("child.scs", [])) {
                    ok(result) => io.write_standard_output_line(result.standard_output.trim_whitespace())
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var startInfo = new ProcessStartInfo(ScriptsProcess.Binary)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                WorkingDirectory = workspace,
            };
            startInfo.ArgumentList.Add("run");
            startInfo.ArgumentList.Add("--no-warnings");
            startInfo.ArgumentList.Add("--profile");
            startInfo.ArgumentList.Add(policy);
            startInfo.ArgumentList.Add(script);
            using var process = Process.Start(startInfo)!;
            var standardOutput = process.StandardOutput.ReadToEndAsync();
            var standardError = process.StandardError.ReadToEndAsync();
            await Task.Delay(300);
            WriteRunPolicy(workspace, echoPath: echo);
            await process.WaitForExitAsync();

            Assert.Equal(0, process.ExitCode);
            Assert.Equal("permission_denied\n", await standardOutput);
            Assert.Empty((await standardError).Trim());
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_captured_child_over_the_output_limit_is_too_large()
    {
        var workspace = CreateWorkspace();
        try
        {
            var seq = CopyProgram(workspace, "/usr/bin/seq");
            var policy = WriteRunPolicy(workspace, seqPath: seq, capturedOutputBytes: 4096);
            var script = Write(workspace, "capture-limit.scs", $$"""
                match process.run(process.request("{{seq}}", ["1", "1000000"])) {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.RunInDirectoryWithStandardInput(workspace, "", "run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("too_large\n", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_spawned_child_over_the_output_limit_is_too_large()
    {
        var workspace = CreateWorkspace();
        try
        {
            var seq = CopyProgram(workspace, "/usr/bin/seq");
            var policy = WriteRunPolicy(workspace, seqPath: seq, capturedOutputBytes: 4096);
            var script = Write(workspace, "spawn-limit.scs", $$"""
                let handle = process.spawn("{{seq}}", ["1", "1000000"])?
                match process.wait_for_process(handle, 5000) {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.RunInDirectoryWithStandardInput(workspace, "", "run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("too_large\n", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_pipeline_over_the_output_limit_is_too_large()
    {
        var workspace = CreateWorkspace();
        try
        {
            var seq = CopyProgram(workspace, "/usr/bin/seq");
            var cat = CopyProgram(workspace, "/usr/bin/cat");
            var policy = WriteRunPolicy(workspace, seqPath: seq, catPath: cat, capturedOutputBytes: 4096);
            var script = Write(workspace, "pipeline-limit.scs", $$"""
                let requests = [
                    process.request("{{seq}}", ["1", "1000000"]),
                    process.request("{{cat}}", []),
                ]
                match process.pipeline(requests) {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.RunInDirectoryWithStandardInput(workspace, "", "run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("too_large\n", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_parallel_child_over_the_output_limit_is_too_large()
    {
        var workspace = CreateWorkspace();
        try
        {
            var seq = CopyProgram(workspace, "/usr/bin/seq");
            var policy = WriteRunPolicy(workspace, seqPath: seq, capturedOutputBytes: 4096);
            var script = Write(workspace, "parallel-limit.scs", $$"""
                let requests = [
                    process.request("{{seq}}", ["1", "1000000"]),
                    process.request("{{seq}}", ["1", "1000000"]),
                ]
                match parallel.run_all(requests, 2) {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.RunInDirectoryWithStandardInput(workspace, "", "run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("too_large\n", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_script_child_over_the_output_limit_is_too_large()
    {
        var workspace = CreateWorkspace();
        try
        {
            var policy = WriteRunPolicy(workspace, capturedOutputBytes: 4096);
            Write(workspace, "child-big.scs", """
                io.write_standard_output_line("x".repeat(1000000)?)
                """);
            var script = Write(workspace, "parent-big.scs", """
                match process.run(process.request("child-big.scs", [])) {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.RunInDirectoryWithStandardInput(workspace, "", "run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("too_large\n", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_script_chain_reaches_the_depth_limit()
    {
        var workspace = CreateWorkspace();
        try
        {
            var audit = Path.Combine(workspace, "audit.jsonl");
            var policy = WriteRunPolicy(workspace, audit: audit);
            var script = Write(workspace, "recursive.scs", """
                match process.run(process.request("recursive.scs", [])) {
                    ok(result) => io.write_standard_output_line(result.standard_output.trim_whitespace())
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.RunInDirectoryWithStandardInput(workspace, "", "run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("invalid_argument", result.StandardOutput, StringComparison.Ordinal);
            var runScriptAllows = File.ReadAllLines(audit)
                .Count(line => line.Contains("\"decision\":\"allow\"", StringComparison.Ordinal)
                    && line.Contains("\"target\":\"script ", StringComparison.Ordinal));
            Assert.Equal(8, runScriptAllows);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }


    [Fact]
    public void A_script_child_inherits_the_network_policy()
    {
        var workspace = CreateWorkspace();
        var certificate = LocalCertificateAuthority.CreateServerCertificate(workspace, out var authorityPath);
        using var server = new LocalHttpServer(
            IPAddress.Loopback,
            _ => LocalHttpResponse.Text(200, "network-child"),
            certificate);
        try
        {
            var policy = WriteRunPolicy(workspace, networkAllow: Allow("127.0.0.1", server.Port));
            Write(workspace, "child.scs", $$"""
                match http.get("https://127.0.0.1:{{server.Port}}/") {
                    ok(response) => io.write_standard_output_line("{response.status}")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);
            var script = Write(workspace, "parent.scs", """
                match process.run(process.request("child.scs", [])) {
                    ok(result) => io.write_standard_output_line(result.standard_output.trim_whitespace())
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.RunInDirectoryWithEnvironment(
                workspace,
                new Dictionary<string, string> { ["SSL_CERT_FILE"] = authorityPath },
                "run",
                "--no-warnings",
                "--profile",
                policy,
                script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("200\n", result.StandardOutput);
            Assert.Single(server.Requests);
        }
        finally
        {
            certificate.Dispose();
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_script_inherit_shares_the_streams()
    {
        var workspace = CreateWorkspace();
        try
        {
            var policy = WriteRunPolicy(workspace);
            Write(workspace, "child.scs", """io.write_standard_output_line("inherit-child")""");
            var script = Write(workspace, "parent.scs", """
                match process.run_inherit(process.request("child.scs", [])) {
                    ok(exitCode) => io.write_standard_output_line("exit:{exitCode}")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.RunInDirectoryWithStandardInput(workspace, "", "run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("inherit-child", result.StandardOutput, StringComparison.Ordinal);
            Assert.Contains("exit:0", result.StandardOutput, StringComparison.Ordinal);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_script_child_exit_code_is_data()
    {
        var workspace = CreateWorkspace();
        try
        {
            var policy = WriteRunPolicy(workspace);
            Write(workspace, "child.scs", "process.exit_with_code(7)");
            var script = Write(workspace, "parent.scs", """
                match process.run(process.request("child.scs", [])) {
                    ok(result) => io.write_standard_output_line("{result.exit_code}")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.RunInDirectoryWithStandardInput(workspace, "", "run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("7\n", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_script_nested_child_keeps_the_audit_outside_the_write_roots()
    {
        var workspace = CreateWorkspace();
        var auditDirectory = Directory.CreateTempSubdirectory("scripts-run-script-audit-");
        try
        {
            var audit = Path.Combine(auditDirectory.FullName, "audit.jsonl");
            var policy = WriteRunPolicy(workspace, audit: audit);
            Write(workspace, "grandchild.scs", """io.write_standard_output_line("grandchild-ran")""");
            Write(workspace, "child.scs", """
                match process.run(process.request("grandchild.scs", [])) {
                    ok(result) => io.write_standard_output_line(result.standard_output.trim_whitespace())
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);
            var script = Write(workspace, "parent.scs", """
                match process.run(process.request("child.scs", [])) {
                    ok(result) => io.write_standard_output_line(result.standard_output.trim_whitespace())
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.RunInDirectoryWithStandardInput(workspace, "", "run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("grandchild-ran\n", result.StandardOutput);
            var lines = File.ReadAllLines(audit);
            Assert.True(lines.Length >= 8, $"expected the parent, child and grandchild starts, got {lines.Length} lines");
            foreach (var line in lines)
            {
                using var document = JsonDocument.Parse(line);
            }
        }
        finally
        {
            DeleteWorkspace(workspace);
            auditDirectory.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_script_refuses_a_nul_argument()
    {
        var workspace = CreateWorkspace();
        try
        {
            var policy = WriteRunPolicy(workspace);
            Write(workspace, "child.scs", """io.write_standard_output_line("child-ran")""");
            var script = Write(workspace, "parent.scs", """
                let request = process.request("child.scs", ["a\0b"])
                match process.run(request) {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.RunInDirectoryWithStandardInput(workspace, "", "run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("invalid_argument\n", result.StandardOutput);
            Assert.DoesNotContain("child-ran", result.StandardOutput, StringComparison.Ordinal);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void An_invalid_inherited_audit_descriptor_fails_closed()
    {
        var workspace = CreateWorkspace();
        try
        {
            var policy = WriteRunPolicy(workspace);
            var script = Write(workspace, "parent.scs", """io.write_standard_output_line("should-not-run")""");

            var result = ScriptsProcess.RunInDirectoryWithStandardInput(workspace, "", "run", "--no-warnings", "--profile", policy, "--audit-fd", "999", script);

            Assert.Equal(253, result.ExitCode);
            Assert.Contains("SCRIPTS-RUNTIME-0023", result.StandardError, StringComparison.Ordinal);
            Assert.DoesNotContain("internal error", result.StandardError, StringComparison.Ordinal);
            Assert.DoesNotContain("should-not-run", result.StandardOutput, StringComparison.Ordinal);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Process_run_refuses_a_computed_interpreter()
    {
        var workspace = CreateWorkspace();
        try
        {
            var policy = WriteRunPolicy(workspace);
            var script = Write(workspace, "parent.scs", """
                let interpreter = "bash"
                match process.run(process.request(interpreter, [])) {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.RunInDirectoryWithStandardInput(workspace, "", "run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("launcher_refused\n", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void The_running_scripts_run_route_runs_a_script_child()
    {
        var workspace = CreateWorkspace();
        try
        {
            Write(workspace, "child.scs", """
                let arguments = process.arguments()
                io.write_standard_output_line("child:{arguments.join("|")}")
                """);
            var script = Write(workspace, "parent.scs", """
                let program = filesystem.read_link("/proc/self/exe".to_path())?.to_string()
                let child = (process.script_path().parent() / "child.scs").to_string()
                match process.run(process.request(program, ["run", child, "alpha", "-data"])) {
                    ok(result) => io.write_standard_output_line("{result.exit_code} {result.standard_output.trim_whitespace()}")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.RunInDirectoryWithStandardInput(workspace, "", "run", "--no-warnings", script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("0 child:alpha|-data\n", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void The_running_scripts_run_route_refuses_standard_input_as_a_script()
    {
        var workspace = CreateWorkspace();
        try
        {
            var script = Write(workspace, "parent.scs", """
                let program = filesystem.read_link("/proc/self/exe".to_path())?.to_string()
                match process.run(process.request(program, ["run", "--", "-"])) {
                    ok(_) => io.write_standard_output_line("unexpected")
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.RunInDirectoryWithStandardInput(workspace, "io.write_standard_output_line(\"stdin-ran\")\n", "run", "--no-warnings", script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("invalid_argument\n", result.StandardOutput);
            Assert.DoesNotContain("stdin-ran", result.StandardOutput, StringComparison.Ordinal);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void The_running_scripts_compiler_modes_run_under_a_policy()
    {
        var workspace = CreateWorkspace();
        try
        {
            var policy = WriteRunPolicy(workspace);
            Write(workspace, "target.scs", "io.write_standard_output_line(\"target-ran\")\n");
            var script = Write(workspace, "parent.scs", $$"""
                let program = "{{ScriptsProcess.Binary}}"
                let target = (process.script_path().parent() / "target.scs").to_string()
                match process.run(process.request(program, ["check", "--deny-warnings", target])) {
                    ok(result) => io.write_standard_output_line("check {result.exit_code}")
                    error(failure) => io.write_standard_output_line("check error {failure.kind}")
                }
                match process.run(process.request(program, ["format", "--check", target])) {
                    ok(result) => io.write_standard_output_line("format {result.exit_code}")
                    error(failure) => io.write_standard_output_line("format error {failure.kind}")
                }
                match process.run(process.request(program, ["check", "--deny-warnings", "/etc/hostname"])) {
                    ok(result) => io.write_standard_output_line("outside {result.exit_code}")
                    error(failure) => io.write_standard_output_line("outside error {failure.kind}")
                }
                """);

            var result = ScriptsProcess.RunInDirectoryWithStandardInput(workspace, "", "run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("check 0", result.StandardOutput);
            Assert.Contains("format 0", result.StandardOutput);
            Assert.Contains("outside 252", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    private static string WriteRunPolicy(
        string workspace,
        string? echoPath = null,
        string? catPath = null,
        string? seqPath = null,
        string? networkAllow = null,
        string? audit = null,
        long capturedOutputBytes = 8 * 1024 * 1024)
    {
        var programs = new List<string>();
        if (echoPath is not null)
        {
            programs.Add(echoPath);
        }

        if (catPath is not null)
        {
            programs.Add(catPath);
        }

        if (seqPath is not null)
        {
            programs.Add(seqPath);
        }

        var programList = programs.Count == 0 ? string.Empty : string.Join(", ", programs.Select(program => $"\"{program}\""));
        var pinnedList = string.Join(", ", programs.Select(program => $"{{ \"path\": \"{program}\", \"sha256\": \"{Sha256(program)}\" }}"));
        var execute = programs.Count == 0 ? string.Empty : ",\n    \"execute\": [" + programList + "]";
        var process = programs.Count == 0 ? string.Empty : ",\n  \"process\": { \"allow\": [" + pinnedList + "] }";
        var network = networkAllow is null ? "false" : "{\n    \"allow\": [" + networkAllow + "]\n  }";
        var auditLine = audit is null ? string.Empty : ",\n  \"audit\": \"" + audit + "\"";
        var limitsLine = ",\n  \"limits\": { \"captured_output_bytes\": " + capturedOutputBytes + " }";
        var policy = $$"""
            {
              "schema_version": 2,
              "filesystem": { "read": ["${workspace}"]{{execute}} }{{process}},
              "environment": { "allow": ["PATH", "HOME", "LANG", "SSL_CERT_FILE"] },
              "network": {{network}}{{auditLine}}{{limitsLine}}
            }
            """;
        return Write(workspace, "policy.json", policy);
    }

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}
