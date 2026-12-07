using System.Diagnostics;
using Scripts.Runtime.Processes;

namespace Scripts.Runtime.Tests.SystemFunctions;

public sealed class ProcessLaunchGuardTests
{
    [Fact]
    public void A_legitimate_program_with_multiple_hard_links_is_allowed()
    {
        var directory = Directory.CreateTempSubdirectory("scripts-hardlink-allow-");
        try
        {
            var source = Path.Combine(directory.FullName, "source");
            File.Copy("/usr/bin/echo", source);
            var link = Path.Combine(directory.FullName, "tool");
            using (var process = Process.Start("ln", [source, link])!)
            {
                process.WaitForExit();
                Assert.Equal(0, process.ExitCode);
            }

            ProcessLaunchGuard.Validate(link, link);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_program_that_is_a_hard_link_to_the_running_binary_is_refused()
    {
        var directory = Directory.CreateTempSubdirectory("scripts-hardlink-guard-");
        try
        {
            var link = Path.Combine(directory.FullName, "tool");
            using (var process = Process.Start("ln", [Environment.ProcessPath!, link])!)
            {
                process.WaitForExit();
                Assert.Equal(0, process.ExitCode);
            }

            var failure = Assert.Throws<ProcessFailureException>(() => ProcessLaunchGuard.Validate(link, link));

            Assert.Equal(ProcessErrorKinds.LauncherRefused, failure.Kind);
            Assert.Contains("hard link", failure.Reason, StringComparison.Ordinal);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("#!/usr/bin/env -S scripts run")]
    [InlineData("#!/usr/bin/env -S /usr/local/bin/scripts run")]
    [InlineData("#!/usr/bin/scripts")]
    [InlineData("#!/usr/bin/env scripts")]
    public void The_scripts_shebang_forms_are_recognized_for_the_refusal_message(string line) =>
        Assert.True(ProcessLaunchGuard.IsScriptsShebang(line));

    [Theory]
    [InlineData("#!/bin/sh")]
    [InlineData("#!/usr/bin/env -S bash")]
    [InlineData("#!/usr/bin/python3")]
    [InlineData("#!")]
    [InlineData("")]
    public void Every_other_shebang_is_refused(string line) =>
        Assert.False(ProcessLaunchGuard.IsScriptsShebang(line));
}
