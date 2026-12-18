// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;

namespace Scripts.EndToEnd.Tests;

/// <summary>
/// F17 regression: a policy-run child that leaves the process group with setpgid must not outlive
/// the direct child. The helper is a small native program: it forks the descendant, writes a ready
/// marker, waits one second and exits. The broker's namespace kills the descendant when the direct
/// child exits; the test observes it alive during the call and gone afterwards.
/// </summary>
[Collection(InheritDescendantsEndToEndTests.CollectionName)]
public sealed class SandboxBrokerEndToEndTests
{
    private const string HelperSource = """
#define _GNU_SOURCE
#include <fcntl.h>
#include <signal.h>
#include <unistd.h>

int main(int argc, char **argv)
{
    if (argc != 2)
    {
        return 2;
    }

    pid_t child = fork();
    if (child < 0)
    {
        return 3;
    }
    if (child == 0)
    {
        if (setpgid(0, 0) != 0)
        {
            _exit(4);
        }
        close(0);
        close(1);
        close(2);
        signal(SIGTERM, SIG_IGN);
        signal(SIGINT, SIG_IGN);
        signal(SIGHUP, SIG_IGN);
        for (;;)
        {
            pause();
        }
    }

    int fd = open(argv[1], O_WRONLY | O_CREAT | O_TRUNC, 0644);
    if (fd >= 0)
    {
        write(fd, "ready\n", 6);
        close(fd);
    }
    sleep(1);
    _exit(0);
}
""";

    [Fact]
    public void A_policy_run_inherit_setpgid_descendant_is_gone_after_the_direct_child_exits()
    {
        RunEscapingChild(jsonOut: false);
    }

    [Fact]
    public void A_policy_run_inherit_setpgid_descendant_is_gone_after_the_direct_child_exits_under_capture()
    {
        RunEscapingChild(jsonOut: true);
    }

    private static void RunEscapingChild(bool jsonOut)
    {
        SkipWithoutLandlock();
        var compiler = FindCompiler();
        if (compiler is null)
        {
            throw Xunit.Sdk.SkipException.ForSkip("no C compiler is available for the native F17 helper");
        }

        var workspace = ScriptsProcess.NewTemporaryDirectory();
        try
        {
            var binaryDirectory = Directory.CreateDirectory(Path.Combine(workspace, "bin")).FullName;
            var runDirectory = Directory.CreateDirectory(Path.Combine(workspace, "run")).FullName;
            var helperName = "f17h" + Random.Shared.Next(0, 0x1000000).ToString("x6", CultureInfo.InvariantCulture);
            var helper = Path.Combine(binaryDirectory, helperName);
            var source = Path.Combine(binaryDirectory, "helper.c");
            File.WriteAllText(source, HelperSource);
            Compile(compiler, source, helper);

            var marker = Path.Combine(runDirectory, "ready");
            var script = ScriptsProcess.WriteScript(
                workspace,
                "inherit.scs",
                $$"""
                let code = process.run_inherit(process.request("{{helper}}", ["{{marker}}"]))?
                io.write_standard_output_line("direct-child-exit {code}")
                """);
            var policy = WritePolicy(workspace, helper, runDirectory);

            var arguments = jsonOut
                ? new[] { "run", "--json-out", "--no-warnings", "--profile", policy, script }
                : ["run", "--no-warnings", "--profile", policy, script];
            var call = Task.Run(() => ScriptsProcess.Run(arguments));

            Assert.True(WaitUntil(() => File.Exists(marker), TimeSpan.FromSeconds(10)), "the helper never wrote its marker");
            Assert.True(
                Process.GetProcessesByName(helperName).Length >= 2,
                "the helper's setpgid descendant was not alive during the call");

            var result = call.GetAwaiter().GetResult();
            Assert.True(result.ExitCode is 0 or 253, $"unexpected exit {result.ExitCode}: {result.StandardError}");
            Assert.True(
                WaitUntil(() => Process.GetProcessesByName(helperName).Length == 0, TimeSpan.FromSeconds(10)),
                "the helper's setpgid descendant survived the direct child");
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    private static string WritePolicy(string workspace, string helper, string runDirectory)
    {
        using var stream = File.OpenRead(helper);
        var sha256 = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        var policy = Path.Combine(workspace, "policy.json");
        File.WriteAllText(
            policy,
            $$"""
            {
              "schema_version": 2,
              "filesystem": {
                "read": ["{{workspace}}"],
                "write": ["{{runDirectory}}"],
                "execute": ["{{helper}}"]
              },
              "process": {
                "allow": [{ "path": "{{helper}}", "sha256": "{{sha256}}" }]
              },
              "environment": {
                "allow": ["PATH", "HOME", "LANG"]
              }
            }
            """);
        return policy;
    }

    private static string? FindCompiler()
    {
        foreach (var path in new[] { "/usr/bin/clang", "/usr/bin/gcc" })
        {
            if (File.Exists(path))
            {
                return path;
            }
        }

        return null;
    }

    private static void Compile(string compiler, string source, string destination)
    {
        var startInfo = new ProcessStartInfo(compiler)
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add("-O2");
        startInfo.ArgumentList.Add("-o");
        startInfo.ArgumentList.Add(destination);
        startInfo.ArgumentList.Add(source);
        using var compile = Process.Start(startInfo)!;
        var error = compile.StandardError.ReadToEnd();
        var output = compile.StandardOutput.ReadToEnd();
        Assert.True(compile.WaitForExit(30_000), "the F17 helper compiler did not finish");
        Assert.True(compile.ExitCode == 0, $"cannot compile the F17 helper: {error}{output}");
    }

    private static void SkipWithoutLandlock()
    {
        if (PolicyEndToEndTests.LandlockSkipReasonOrNull(LandlockAvailable()) is { } reason)
        {
            throw Xunit.Sdk.SkipException.ForSkip(reason);
        }
    }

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
