using Scripts.Core;

namespace Scripts.EndToEnd.Tests;

public sealed class PolicyEndToEndTests
{
    private const string LandlockSkipReason =
        "Landlock is not enabled in this kernel (/sys/kernel/security/lsm does not list landlock)";

    private static bool LandlockAvailable()
    {
        try
        {
            return File.ReadAllText("/sys/kernel/security/lsm").Contains("landlock", StringComparison.Ordinal);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void SkipWithoutLandlock()
    {
        if (LandlockSkipReasonOrNull(LandlockAvailable()) is { } reason)
        {
            throw Xunit.Sdk.SkipException.ForSkip(reason);
        }
    }

    internal static string? LandlockSkipReasonOrNull(bool landlockAvailable) =>
        landlockAvailable ? null : LandlockSkipReason;

    [Fact]
    public void The_landlock_precondition_names_a_reason_when_landlock_is_absent()
    {
        var reason = LandlockSkipReasonOrNull(false);
        Assert.NotNull(reason);
        Assert.Contains("Landlock", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void The_landlock_precondition_is_silent_when_the_kernel_enforces_it()
    {
        Assert.Null(LandlockSkipReasonOrNull(true));
    }

    private static string CreateWorkspace()
    {
        var path = Path.Combine(Path.GetTempPath(), "scripts-policy-e2e-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        Directory.CreateDirectory(Path.Combine(path, "out"));
        return path;
    }

    private static void DeleteWorkspace(string path) => Directory.Delete(path, recursive: true);

    private static string Write(string workspace, string name, string content)
    {
        var path = Path.Combine(workspace, name);
        File.WriteAllText(path, content);
        return path;
    }

    private static string WritePolicy(string workspace, string execute = "/usr/bin/echo", string? audit = null)
    {
        var auditLine = audit is null ? string.Empty : $",\n  \"audit\": \"{audit}\"";
        var policy = $$"""
            {
              "schema_version": 1,
              "filesystem": {
                "read": ["${workspace}"],
                "write": ["${workspace}/out"],
                "execute": ["{{execute}}"]
              },
              "process": { "allow": ["{{execute}}"] },
              "environment": { "allow": ["PATH", "HOME", "LANG"] },
              "network": false,
              "limits": { "cpu_seconds": 30, "file_size_bytes": 1048576, "open_files": 256, "processes": 4096 }{{auditLine}}
            }
            """;
        return Write(workspace, "policy.json", policy);
    }

    [Fact]
    public void Policy_allows_workspace_read_write_and_audit()
    {
        SkipWithoutLandlock();

        var workspace = CreateWorkspace();
        try
        {
            Write(workspace, "input.txt", "hello\n");
            var audit = Path.Combine(workspace, "audit.jsonl");
            var policy = WritePolicy(workspace, audit: audit);
            var script = Write(workspace, "script.scs", """
                let text = filesystem.read_file(p"{{workspace}}/input.txt")?
                filesystem.write_file_overwrite(text, p"{{workspace}}/out/result.txt")?
                let outcome = process.run(process.request("echo", ["ok"]))?
                io.write_standard_output_line(outcome.standard_output.trim_whitespace())
                """.Replace("{{workspace}}", workspace));

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("ok\n", result.StandardOutput);
            Assert.Equal("hello\n", File.ReadAllText(Path.Combine(workspace, "out", "result.txt")));
            Assert.Contains("\"process\",\"decision\":\"allow\"", File.ReadAllText(audit));
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Policy_denies_shell_and_does_not_run_it()
    {
        SkipWithoutLandlock();

        var workspace = CreateWorkspace();
        try
        {
            var policy = WritePolicy(workspace);
            var script = Write(workspace, "shell.scs", """
                let program = "sh"
                let outcome = process.run(process.request(program, ["-c", "echo shell-ran"]))?
                io.write_standard_output_line(outcome.standard_output)
                """);

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(253, result.ExitCode);
            Assert.Contains("permission_denied", result.StandardError);
            Assert.DoesNotContain("shell-ran", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Policy_denies_reads_and_writes_outside_the_workspace()
    {
        SkipWithoutLandlock();

        var workspace = CreateWorkspace();
        try
        {
            var policy = WritePolicy(workspace);
            var script = Write(workspace, "escape.scs", """
                match filesystem.read_file(p"/etc/shadow") {
                    ok(_) => io.write_standard_output_line("shadow-read")
                    error(e) => io.write_standard_output_line("read:{e.kind}")
                }
                match filesystem.write_file_overwrite("x", p"/tmp/scripts-policy-escape.txt") {
                    ok(_) => io.write_standard_output_line("outside-write")
                    error(e) => io.write_standard_output_line("write:{e.kind}")
                }
                match filesystem.read_file(p"/proc/self/environ") {
                    ok(_) => io.write_standard_output_line("environ-read")
                    error(e) => io.write_standard_output_line("environ:{e.kind}")
                }
                match filesystem.set_permissions(p"/tmp/scripts-policy-escape.txt", 0o600) {
                    ok(_) => io.write_standard_output_line("chmod-outside")
                    error(e) => io.write_standard_output_line("chmod:{e.kind}")
                }
                match filesystem.get_path_status(p"/etc/shadow") {
                    ok(_) => io.write_standard_output_line("status-read")
                    error(e) => io.write_standard_output_line("status:{e.kind}")
                }
                """);

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("read:permission_denied", result.StandardOutput);
            Assert.Contains("write:permission_denied", result.StandardOutput);
            Assert.Contains("environ:permission_denied", result.StandardOutput);
            Assert.Contains("chmod:permission_denied", result.StandardOutput);
            Assert.Contains("status:permission_denied", result.StandardOutput);
            Assert.False(File.Exists("/tmp/scripts-policy-escape.txt"));
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Policy_denies_a_workspace_symlink_to_a_program_outside_the_allowlist()
    {
        SkipWithoutLandlock();

        var workspace = CreateWorkspace();
        try
        {
            var policy = WritePolicy(workspace);
            var link = Path.Combine(workspace, "tool");
            File.CreateSymbolicLink(link, "/usr/bin/sh");
            var script = Write(workspace, "symlink.scs", $"""
                let outcome = process.run(process.request("{link}", ["-c", "echo shell-ran"]))?
                io.write_standard_output_line(outcome.standard_output)
                """);

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(253, result.ExitCode);
            Assert.Contains("permission_denied", result.StandardError);
            Assert.DoesNotContain("shell-ran", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Policy_prevents_an_allowed_interpreter_from_starting_a_shell()
    {
        SkipWithoutLandlock();
        Assert.SkipUnless(
            File.Exists("/usr/bin/python3"),
            "/usr/bin/python3 is missing, so the allowed-interpreter path cannot be exercised");

        var workspace = CreateWorkspace();
        try
        {
            var policy = WritePolicy(workspace, execute: "/usr/bin/python3");
            var script = Write(workspace, "python.scs", """
                let program = "python3"
                let outcome = process.run(process.request(program, ["-c", "import os; print(os.system('sh -c \"echo child-shell-ran\"'))"]))?
                io.write_standard_output_line("exit={outcome.exit_code}")
                io.write_standard_output_line(outcome.standard_output.trim_whitespace())
                """);

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.DoesNotContain("child-shell-ran", result.StandardOutput);
            Assert.Contains("32512", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Policy_denies_environment_outside_the_allowlist()
    {
        SkipWithoutLandlock();

        var workspace = CreateWorkspace();
        try
        {
            var policy = WritePolicy(workspace);
            var script = Write(workspace, "environment.scs", """
                match environment.get_variable("TOKEN") {
                    ok(_) => io.write_standard_output_line("token-read")
                    error(e) => io.write_standard_output_line("token:{e.kind}")
                }
                """);

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("token:permission_denied", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Policy_filters_the_child_environment_as_well_as_the_script_environment()
    {
        SkipWithoutLandlock();

        var workspace = CreateWorkspace();
        try
        {
            var policy = WritePolicy(workspace, execute: "/usr/bin/printenv");
            var script = Write(workspace, "child-env.scs", """
                let home = process.run(process.request("printenv", ["HOME"]))?
                let user = process.run(process.request("printenv", ["USER"]))?
                io.write_standard_output_line("home={home.standard_output.trim_whitespace().length()}")
                io.write_standard_output_line("user={user.standard_output.trim_whitespace().length()}")
                """);

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.DoesNotContain("home=0", result.StandardOutput);
            Assert.Contains("user=0", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Check_effects_reports_program_and_effect()
    {
        var workspace = CreateWorkspace();
        try
        {
            var script = Write(workspace, "effects.scs", """
                let outcome = process.run(process.request("echo", ["hello"]))?
                io.write_standard_output_line(outcome.standard_output)
                """);

            var result = ScriptsProcess.Run("check", "--effects", script);

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("\"effects\"", result.StandardOutput);
            Assert.Contains("\"process\"", result.StandardOutput);
            Assert.Contains("\"programs\":[\"echo\"]", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Check_effects_names_the_temporary_directory_mutation()
    {
        var workspace = CreateWorkspace();
        try
        {
            var script = Write(workspace, "temporary.scs", """
                let handle = filesystem.create_temporary_directory("scripts-effects-")?
                handle.release()?
                """);

            var result = ScriptsProcess.Run("check", "--effects", script);

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("\"filesystem_write\"", result.StandardOutput);
            Assert.Contains("\"unknown\":false", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Check_effects_with_deny_warnings_prints_the_warning_text()
    {
        var workspace = CreateWorkspace();
        try
        {
            var script = Write(workspace, "warn.scs", """
                let program = "printf"
                let outcome = process.run(process.request(program, ["ok"]))?
                io.write_standard_output_line(outcome.standard_output)
                """);

            var result = ScriptsProcess.Run("check", "--effects", "--deny-warnings", script);

            Assert.Equal(251, result.ExitCode);
            Assert.Contains("\"denied_warnings\":true", result.StandardOutput);
            Assert.Contains("warning[SCRIPTS-LINT-0004]", result.StandardError);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Policy_with_network_allow_installs_landlock_port_rules_and_starts()
    {
        SkipWithoutLandlock();

        var workspace = CreateWorkspace();
        try
        {
            var policy = Write(workspace, "network.json", """
                {
                  "schema_version": 1,
                  "network": { "allow": [{ "host": "127.0.0.1", "port": 443 }] }
                }
                """);
            var script = Write(workspace, "sandbox.scs", """io.write_standard_output_line("network-sandbox")""");

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("network-sandbox\n", result.StandardOutput);
            Assert.DoesNotContain(ErrorCodes.Runtime0023, result.StandardError, StringComparison.Ordinal);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Invalid_policy_fails_closed()
    {
        var workspace = CreateWorkspace();
        try
        {
            var policy = Write(workspace, "bad.json", """{ "schema_version": 1, "network": true }""");
            var script = Write(workspace, "hello.scs", """io.write_standard_output_line("hello")""");

            var result = ScriptsProcess.Run("run", "--profile", policy, script);
            var jsonResult = ScriptsProcess.Run("run", "--errors-json", "--profile", policy, script);

            Assert.Equal(253, result.ExitCode);
            Assert.Contains(ErrorCodes.Runtime0023, result.StandardError);
            Assert.Equal(253, jsonResult.ExitCode);
            Assert.Contains(ErrorCodes.Runtime0023, jsonResult.StandardError);
            Assert.Contains("\"schema_version\":1", jsonResult.StandardError, StringComparison.Ordinal);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }
}
