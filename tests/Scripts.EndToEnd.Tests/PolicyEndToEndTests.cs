using System.Security.Cryptography;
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

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static string WritePolicy(
        string workspace,
        string? execute = null,
        string? audit = null,
        IReadOnlyList<string>? extraReads = null,
        string? pinPath = null)
    {
        var readPaths = new List<string> { "${workspace}" };
        readPaths.AddRange(extraReads ?? []);
        var readArray = string.Join(", ", readPaths.Select(path => "\"" + path + "\""));
        var executeLine = execute is null ? string.Empty : ",\n    \"execute\": [\"" + execute + "\"]";
        var processLine = execute is null
            ? string.Empty
            : ",\n  \"process\": { \"allow\": [{ \"path\": \"" + execute + "\", \"sha256\": \"" + Sha256(pinPath ?? execute) + "\" }] }";
        var auditLine = audit is null ? string.Empty : $",\n  \"audit\": \"{audit}\"";
        var policy = $$"""
            {
              "schema_version": 2,
              "filesystem": {
                "read": [{{readArray}}],
                "write": ["${workspace}/out"]{{executeLine}}
              }{{processLine}},
              "environment": { "allow": ["PATH", "HOME", "LANG"] },
              "network": false,
              "limits": { "cpu_seconds": 30, "file_size_bytes": 1048576, "open_files": 256, "processes": 4096 }{{auditLine}}
            }
            """;
        return Write(workspace, "policy.json", policy);
    }

    [Fact]
    public async Task Policy_denies_a_replaced_executable_after_load()
    {
        SkipWithoutLandlock();

        var workspace = CreateWorkspace();
        try
        {
            var tool = Path.Combine(workspace, "tool");
            File.Copy("/usr/bin/echo", tool);
            var policy = WritePolicy(workspace, execute: tool);
            var ready = Path.Combine(workspace, "out", "ready");
            var replaced = Path.Combine(workspace, "out", "replaced");
            var replacement = new[] { "/usr/bin/printf", "/usr/bin/yes", "/usr/bin/true" }
                .First(candidate => !File.ReadAllBytes(tool).SequenceEqual(File.ReadAllBytes(candidate)));
            var script = Write(workspace, "toctou.scs", $$"""
                filesystem.write_file_overwrite("", p"{{ready}}")?
                let mutable waited = 0
                while waited < 2400 {
                    if filesystem.path_exists(p"{{replaced}}") {
                        break
                    }
                    time.sleep_milliseconds(25)?
                    waited += 1
                }
                if not filesystem.path_exists(p"{{replaced}}") {
                    io.write_standard_output_line("not-replaced")
                    process.exit_with_code(9)
                }
                match process.run(process.request("{{tool}}", ["replaced-content"])) {
                    ok(outcome) => io.write_standard_output_line("ran:{outcome.standard_output}")
                    error(failure) => io.write_standard_output_line("denied:{failure.kind}")
                }
                """);

            var call = Task.Run(() => ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script));
            Assert.True(WaitUntil(() => File.Exists(ready), TimeSpan.FromSeconds(10)), "the script never reached the launch point");

            var staging = tool + ".new";
            File.Copy(replacement, staging);
            File.Move(staging, tool, overwrite: true);
            File.WriteAllText(replaced, string.Empty);

            var result = await call;

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("denied:", result.StandardOutput);
            Assert.DoesNotContain("replaced-content", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Policy_refuses_an_audit_file_inside_a_write_root()
    {
        var workspace = CreateWorkspace();
        try
        {
            var policy = WritePolicy(workspace, audit: Path.Combine(workspace, "out", "audit.jsonl"));
            var script = Write(workspace, "hello.scs", """io.write_standard_output_line("hello")""");

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(253, result.ExitCode);
            Assert.Contains("SCRIPTS-RUNTIME-0023", result.StandardError);
            Assert.DoesNotContain("hello", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Policy_with_a_string_process_allow_entry_fails_closed()
    {
        var workspace = CreateWorkspace();
        try
        {
            var policy = Write(workspace, "policy.json", """
                {
                  "schema_version": 2,
                  "process": { "allow": ["/usr/bin/echo"] }
                }
                """);
            var script = Write(workspace, "hello.scs", """io.write_standard_output_line("hello")""");

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(253, result.ExitCode);
            Assert.Contains("SCRIPTS-RUNTIME-0023", result.StandardError);
            Assert.DoesNotContain("hello", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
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
            var echo = HttpTestFiles.CopyProgram(workspace, "/usr/bin/echo");
            var policy = WritePolicy(workspace, execute: echo, audit: audit);
            var script = Write(workspace, "script.scs", """
                let text = filesystem.read_file(p"{{workspace}}/input.txt")?
                filesystem.write_file_overwrite(text, p"{{workspace}}/out/result.txt")?
                let outcome = process.run(process.request("{{echo}}", ["ok"]))?
                io.write_standard_output_line(outcome.standard_output.trim_whitespace())
                """.Replace("{{workspace}}", workspace).Replace("{{echo}}", echo));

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
            Assert.Contains("launcher_refused", result.StandardError);
            Assert.DoesNotContain("shell-ran", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void A_multi_hardlink_allowed_program_is_refused_when_the_policy_has_a_write_root()
    {
        var workspace = CreateWorkspace();
        try
        {
            var bin = Directory.CreateDirectory(Path.Combine(workspace, "bin")).FullName;
            var tool = Path.Combine(bin, "tool");
            File.Copy("/usr/bin/echo", tool);
            var alias = Path.Combine(workspace, "out", "alias");
            using (var process = System.Diagnostics.Process.Start("ln", [tool, alias])!)
            {
                process.WaitForExit();
                Assert.Equal(0, process.ExitCode);
            }

            var policy = WritePolicy(workspace, execute: tool);
            var script = Write(workspace, "hardlink.scs", $$"""
                match process.run(process.request("{{tool}}", ["hello"])) {
                    ok(result) => io.write_standard_output_line(result.standard_output.trim_whitespace())
                    error(failure) => io.write_standard_output_line(failure.kind)
                }
                """);

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("launcher_refused\n", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Policy_denies_a_program_outside_the_allowlist()
    {
        SkipWithoutLandlock();

        var workspace = CreateWorkspace();
        try
        {
            var id = HttpTestFiles.CopyProgram(workspace, "/usr/bin/id");
            var policy = WritePolicy(workspace);
            var script = Write(workspace, "program.scs", """
                let program = "{{id}}"
                let outcome = process.run(process.request(program, ["-un"]))?
                io.write_standard_output_line(outcome.standard_output)
                """.Replace("{{id}}", id));

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(253, result.ExitCode);
            Assert.Contains("permission_denied", result.StandardError);
            Assert.DoesNotContain(Environment.UserName, result.StandardOutput);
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
    public void Policy_denies_the_user_and_group_databases_by_default()
    {
        SkipWithoutLandlock();

        var workspace = CreateWorkspace();
        try
        {
            var policy = WritePolicy(workspace);
            var script = Write(workspace, "user-database.scs", """
                match filesystem.read_file(p"/etc/passwd") {
                    ok(_) => io.write_standard_output_line("passwd:read")
                    error(e) => io.write_standard_output_line("passwd:{e.kind}")
                }
                match filesystem.read_file(p"/etc/group") {
                    ok(_) => io.write_standard_output_line("group:read")
                    error(e) => io.write_standard_output_line("group:{e.kind}")
                }
                match filesystem.read_file(p"/etc/nsswitch.conf") {
                    ok(_) => io.write_standard_output_line("nsswitch:read")
                    error(e) => io.write_standard_output_line("nsswitch:{e.kind}")
                }
                io.write_standard_output_line(system.user_name())
                io.write_standard_output_line("{system.effective_user_id()}")
                """);

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("passwd:permission_denied", result.StandardOutput);
            Assert.Contains("group:permission_denied", result.StandardOutput);
            Assert.Contains("nsswitch:permission_denied", result.StandardOutput);
            var lines = result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(lines[^2], lines[^1]);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Policy_allows_the_user_and_group_databases_when_declared()
    {
        SkipWithoutLandlock();

        var workspace = CreateWorkspace();
        try
        {
            var policy = WritePolicy(workspace, extraReads: ["/etc/passwd", "/etc/group", "/etc/nsswitch.conf"]);
            var script = Write(workspace, "user-database-allowed.scs", """
                match filesystem.read_file(p"/etc/passwd") {
                    ok(_) => io.write_standard_output_line("passwd:read")
                    error(e) => io.write_standard_output_line("passwd:{e.kind}")
                }
                match system.user_id("root") {
                    ok(id) => io.write_standard_output_line("user:{id}")
                    error(e) => io.write_standard_output_line("user:{e.kind}")
                }
                match system.group_id("root") {
                    ok(id) => io.write_standard_output_line("group:{id}")
                    error(e) => io.write_standard_output_line("group:{e.kind}")
                }
                """);

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("passwd:read", result.StandardOutput);
            Assert.Contains("user:0", result.StandardOutput);
            Assert.Contains("group:0", result.StandardOutput);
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
            Assert.Contains("launcher_refused", result.StandardError);
            Assert.DoesNotContain("shell-ran", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Policy_refuses_an_allowed_interpreter_as_a_launcher()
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

            Assert.Equal(253, result.ExitCode);
            Assert.Contains("launcher_refused", result.StandardError);
            Assert.DoesNotContain("child-shell-ran", result.StandardOutput);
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
            var printenv = HttpTestFiles.CopyProgram(workspace, "/usr/bin/printenv");
            var policy = WritePolicy(workspace, execute: printenv);
            var script = Write(workspace, "child-env.scs", """
                let home = process.run(process.request("{{printenv}}", ["HOME"]))?
                let user = process.run(process.request("{{printenv}}", ["USER"]))?
                io.write_standard_output_line("home={home.standard_output.trim_whitespace().length()}")
                io.write_standard_output_line("user={user.standard_output.trim_whitespace().length()}")
                """.Replace("{{printenv}}", printenv));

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
    public void Policy_refuses_the_dynamic_loader_as_a_program()
    {
        SkipWithoutLandlock();

        var workspace = CreateWorkspace();
        try
        {
            var policy = WritePolicy(workspace, execute: "/lib64/ld-linux-x86-64.so.2");
            var script = Write(workspace, "loader.scs", """
                let loader = "/lib64/ld-linux-x86-64.so.2"
                let outcome = process.run(process.request(loader, ["/bin/sh", "-c", "echo loader-ran"]))?
                io.write_standard_output_line(outcome.standard_output)
                """);

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(253, result.ExitCode);
            Assert.Contains("launcher_refused", result.StandardError);
            Assert.DoesNotContain("loader-ran", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Policy_refuses_proc_self_exe()
    {
        SkipWithoutLandlock();

        var workspace = CreateWorkspace();
        try
        {
            var policy = WritePolicy(workspace, execute: "/proc/self/exe", pinPath: ScriptsProcess.Binary);
            var script = Write(workspace, "proc.scs", """
                let target = "/proc/self/exe"
                let outcome = process.run(process.request(target, []))?
                io.write_standard_output_line(outcome.standard_output)
                """);

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(253, result.ExitCode);
            Assert.Contains("launcher_refused", result.StandardError);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Policy_refuses_a_non_scripts_shebang()
    {
        SkipWithoutLandlock();

        var workspace = CreateWorkspace();
        try
        {
            var executable = Write(workspace, "run.sh", """
#!/bin/sh
exit 0
""");
            File.SetUnixFileMode(executable, (UnixFileMode)Convert.ToInt32("755", 8));
            var policy = WritePolicy(workspace, execute: executable);
            var script = Write(workspace, "shebang.scs", $"""
                let outcome = process.run(process.request("{executable}", []))?
                io.write_standard_output_line("ran")
                """);

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(253, result.ExitCode);
            Assert.Contains("script_launcher_refused", result.StandardError);
            Assert.DoesNotContain("ran", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Policy_refuses_a_scripts_shebang_and_points_to_run_script()
    {
        SkipWithoutLandlock();

        var workspace = CreateWorkspace();
        try
        {
            var executable = Write(workspace, "child.scs", """
#!/usr/bin/env -S scripts run
io.write_standard_output_line("child-ran")
""");
            File.SetUnixFileMode(executable, (UnixFileMode)Convert.ToInt32("755", 8));
            var policy = WritePolicy(workspace, execute: executable);
            var script = Write(workspace, "shebang-scripts.scs", $"""
                let outcome = process.run(process.request("{executable}", []))?
                io.write_standard_output_line(outcome.standard_output)
                """);

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(253, result.ExitCode);
            Assert.Contains("script_launcher_refused", result.StandardError);
            Assert.Contains("process.run_script", result.StandardError);
            Assert.DoesNotContain("child-ran", result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Policy_closes_find_exec()
    {
        SkipWithoutLandlock();

        var workspace = CreateWorkspace();
        try
        {
            var policy = WritePolicy(workspace, execute: "/usr/bin/find");
            var script = Write(workspace, "find-exec.scs", """
                let outcome = process.run(process.request("find", ["/tmp", "-maxdepth", "0", "-exec", "/usr/bin/id", "-un", ";"]))?
                io.write_standard_output_line(outcome.standard_output)
                """);

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.DoesNotContain(Environment.UserName, result.StandardOutput);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void Policy_closes_sed_e()
    {
        SkipWithoutLandlock();

        var workspace = CreateWorkspace();
        try
        {
            var policy = WritePolicy(workspace, execute: "/usr/bin/sed");
            var script = Write(workspace, "sed-e.scs", """
                let outcome = process.run(process.request("sed", ["-e", "e /usr/bin/id", "/dev/null"]))?
                io.write_standard_output_line(outcome.standard_output)
                """);

            var result = ScriptsProcess.Run("run", "--no-warnings", "--profile", policy, script);

            Assert.Equal(0, result.ExitCode);
            Assert.DoesNotContain(Environment.UserName, result.StandardOutput);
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
                  "schema_version": 2,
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
            var policy = Write(workspace, "bad.json", """{ "schema_version": 2, "network": true }""");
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

    private static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            Thread.Sleep(25);
        }

        return condition();
    }
}
