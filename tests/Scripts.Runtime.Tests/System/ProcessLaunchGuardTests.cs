using System.Diagnostics;
using Scripts.Runtime.Platform;
using Scripts.Runtime.Processes;

namespace Scripts.Runtime.Tests.SystemFunctions;

public sealed class ProcessLaunchGuardTests
{
    private static DirectoryInfo CreateScratch(string prefix) =>
        Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, prefix + Guid.NewGuid().ToString("N")));

    [Fact]
    public void A_legitimate_program_with_multiple_hard_links_is_allowed()
    {
        var directory = CreateScratch("scripts-hardlink-allow-");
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
    public void A_multi_link_program_is_refused_when_a_write_root_exists()
    {
        var directory = CreateScratch("scripts-hardlink-write-");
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

            var failure = Assert.Throws<ProcessFailureException>(() => ProcessLaunchGuard.Validate(link, link, refuseMultiLink: true));

            Assert.Equal(ProcessErrorKinds.LauncherRefused, failure.Kind);
            Assert.Contains("multiple hard links", failure.Reason, StringComparison.Ordinal);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_known_launcher_inode_is_recognized_for_the_hard_link_refusal()
    {
        var launcher = File.Exists("/usr/bin/dash") ? "/usr/bin/dash" : "/bin/dash";
        Assert.Equal(0, NativeFileSystem.TryGetStatus(NativeFileSystem.ToNativePath(launcher), followLinks: true, out var status));

        Assert.True(ProcessLaunchGuard.IsHardLinkToRefusedProgram(status));
    }

    [Fact]
    public void A_multicall_applet_under_a_non_launcher_name_is_not_refused()
    {
        var applet = File.Exists("/bin/cat") ? "/bin/cat" : "/usr/bin/cat";
        Assert.Equal(0, NativeFileSystem.TryGetStatus(NativeFileSystem.ToNativePath(applet), followLinks: true, out var status));
        if (!ProcessLaunchGuard.IsHardLinkToRefusedProgram(status, out var matched) || matched is null)
        {
            return;
        }

        var matchedName = Path.GetFileName(matched);
        if (!string.Equals(matchedName, "busybox", StringComparison.Ordinal)
            && !string.Equals(matchedName, "toybox", StringComparison.Ordinal))
        {
            return;
        }

        ProcessLaunchGuard.Validate("cat", applet);
    }

    [Fact]
    public void The_multicall_launcher_is_preferred_over_the_first_applet()
    {
        var busybox = File.Exists("/usr/bin/busybox")
            ? "/usr/bin/busybox"
            : File.Exists("/bin/busybox") ? "/bin/busybox" : null;
        if (busybox is null)
        {
            return;
        }

        Assert.Equal(0, NativeFileSystem.TryGetStatus(NativeFileSystem.ToNativePath(busybox), followLinks: true, out var status));
        Assert.True(ProcessLaunchGuard.IsHardLinkToRefusedProgram(status, out var matched));
        Assert.Equal("busybox", Path.GetFileName(matched));
    }

    [Fact]
    public void A_program_that_is_a_hard_link_to_the_running_binary_is_refused()
    {
        var directory = CreateScratch("scripts-hardlink-guard-");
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
    public void The_scripts_shebang_forms_are_recognized_for_the_refusal_message(string line) =>
        Assert.True(ProcessLaunchGuard.IsScriptsShebang(line));

    [Theory]
    [InlineData("#!/bin/sh")]
    [InlineData("#!/usr/bin/env -S bash")]
    [InlineData("#!/usr/bin/env scripts")]
    [InlineData("#!/usr/bin/python3")]
    [InlineData("#!")]
    [InlineData("")]
    public void Every_other_shebang_is_refused(string line) =>
        Assert.False(ProcessLaunchGuard.IsScriptsShebang(line));
}
