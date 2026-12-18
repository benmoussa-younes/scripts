// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using Scripts.Core;
using Scripts.Runtime.Platform;
using Scripts.Runtime.Processes;

namespace Scripts.Runtime.Tests.SystemFunctions;

public sealed class ProcessLaunchGuardTests
{
    private static DirectoryInfo CreateScratch(string prefix) =>
        Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, prefix + Guid.NewGuid().ToString("N")));

    private static string? BusyboxPath()
    {
        foreach (var candidate in new[] { "/bin/busybox", "/usr/bin/busybox", "/usr/local/bin/busybox" })
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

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

    [Theory]
    [InlineData("busybox", "cat", "cat", true)]
    [InlineData("busybox", "sleep", "sleep", true)]
    [InlineData("busybox", "busyboxx", "busyboxx", false)]
    [InlineData("busybox", "busybox-applet", "busybox-applet", false)]
    [InlineData("toybox", "cat", "cat", true)]
    [InlineData("toybox", "toyboxx", "toyboxx", false)]
    [InlineData("busybox", "sh", "sh", false)]
    [InlineData("busybox", "env", "env", false)]
    [InlineData("busybox", "busybox", "busybox", false)]
    [InlineData("sh", "cat", "cat", false)]
    public void The_multicall_exception_accepts_applets_and_refuses_multiplexer_aliases(
        string matchedLauncher,
        string baseName,
        string canonicalBaseName,
        bool accepted)
    {
        Assert.Equal(accepted, ProcessLaunchGuard.IsMulticallApplet(matchedLauncher, baseName, canonicalBaseName));
    }

    [Theory]
    [InlineData("busybox", true)]
    [InlineData("busyboxx", true)]
    [InlineData("busybox-tool", true)]
    [InlineData("toybox", true)]
    [InlineData("toyboxx", true)]
    [InlineData("ld-linux-x86-64.so.2", true)]
    [InlineData("cat", false)]
    public void A_basename_that_begins_with_a_multicall_launcher_name_is_refused(string name, bool refused)
    {
        Assert.Equal(refused, ProcessProgramRules.IsRefusedProgramBaseName(name));
    }

    [Fact]
    public void The_multicall_launcher_is_preferred_over_the_first_applet()
    {
        var busybox = BusyboxPath();
        if (busybox is null)
        {
            throw Xunit.Sdk.SkipException.ForSkip("busybox is not installed");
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
