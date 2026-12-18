// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Runtime.Versioning;

[assembly: SupportedOSPlatform("linux")]

namespace Scripts.EndToEnd.Tests;

[CollectionDefinition(InheritDescendantsEndToEndTests.CollectionName, DisableParallelization = true)]
public sealed class InheritDescendantsEndToEndTestsCollection
{
}

[Collection(InheritDescendantsEndToEndTests.CollectionName)]
public sealed class InheritDescendantsEndToEndTests
{
    public const string CollectionName = "inherit-descendants";

    [Fact]
    public void A_run_inherit_child_and_its_attached_descendant_are_terminated_at_the_request_deadline()
    {
        var directory = ScriptsProcess.NewTemporaryDirectory();
        try
        {
            var pidFile = Path.Combine(directory, "descendant.pid");
            var child = WriteStubbornChild(directory, pidFile);
            var script = WriteScriptWithEmptyMap(
                directory,
                "inherit.scs",
                $"""
                let inheritance = process.request("{child}", []).with_timeout(5000)
                let code = process.run_inherit(inheritance)?
                io.write_standard_output_line("code done")
                """);

            var pid = RunAndReadDescendantPid(script, pidFile);

            Assert.True(
                WaitUntil(() => !IsAlive(pid), TimeSpan.FromSeconds(30)),
                $"the descendant {pid} of the run_inherit child survived the termination of scripts");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void A_run_inherit_child_and_its_attached_descendant_are_terminated_at_the_deadline_under_capture()
    {
        var directory = ScriptsProcess.NewTemporaryDirectory();
        try
        {
            var pidFile = Path.Combine(directory, "descendant.pid");
            var child = WriteStubbornChild(directory, pidFile);
            var script = WriteScriptWithEmptyMap(
                directory,
                "inherit-capture.scs",
                $"""
                let inheritance = process.request("{child}", []).with_timeout(5000)
                let code = process.run_inherit(inheritance)?
                io.write_standard_output_line("code done")
                """);

            var pid = RunAndReadDescendantPid(script, pidFile, jsonOut: true);

            Assert.True(
                WaitUntil(() => !IsAlive(pid), TimeSpan.FromSeconds(30)),
                $"the descendant {pid} of the run_inherit child survived the termination of scripts under --json-out");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void A_run_inherit_child_and_its_attached_descendant_are_terminated_when_bcs_is_signalled()
    {
        var directory = ScriptsProcess.NewTemporaryDirectory();
        try
        {
            var pidFile = Path.Combine(directory, "descendant.pid");
            var child = WriteStubbornChild(directory, pidFile);
            var script = WriteScriptWithEmptyMap(
                directory,
                "inherit-signalled.scs",
                $"""
                let inheritance = process.request("{child}", [])
                let code = process.run_inherit(inheritance)?
                io.write_standard_output_line("code done")
                """);
            var startInfo = new ProcessStartInfo(ScriptsProcess.Binary)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            startInfo.ArgumentList.Add("run");
            startInfo.ArgumentList.Add(script);
            using var run = Process.Start(startInfo)!;

            Assert.True(WaitUntil(() => File.Exists(pidFile) && new FileInfo(pidFile).Length > 0, TimeSpan.FromSeconds(10)), "the child never started");
            var pid = int.Parse(File.ReadAllText(pidFile).Trim(), System.Globalization.CultureInfo.InvariantCulture);
            Assert.True(AssertSignal(run.Id), "SIGTERM could not be delivered to scripts");
            Assert.True(run.WaitForExit(10_000), "scripts did not end within the SIGTERM + SIGKILL grace period");
            run.StandardOutput.ReadToEnd();
            run.StandardError.ReadToEnd();

            Assert.Equal(143, run.ExitCode);
            Assert.True(WaitUntil(() => !IsAlive(pid), TimeSpan.FromSeconds(6)), $"the descendant {pid} survived the signal to scripts");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void A_deadline_terminates_the_descendants_still_reachable_at_that_moment()
    {
        var directory = ScriptsProcess.NewTemporaryDirectory();
        try
        {
            var pidFile = Path.Combine(directory, "detached.pid");
            var child = ScriptsProcess.WriteScript(
                directory,
                "detaching-child.scs",
                $$"""
                let detached = process.spawn("setsid", ["sleep", "122"])?
                filesystem.write_file_overwrite("{detached.process_identifier}\n", p"{{pidFile}}")?
                time.sleep_milliseconds(300000)?
                """);
            var script = WriteScriptWithEmptyMap(
                directory,
                "deadline.scs",
                $"""
                let inheritance = process.request("{child}", []).with_timeout(5000)
                let code = process.run_inherit(inheritance)?
                io.write_standard_output_line("code done")
                """);

            var pid = RunAndReadDescendantPid(script, pidFile);

            Assert.True(
                WaitUntil(() => !IsAlive(pid), TimeSpan.FromSeconds(30)),
                $"the descendant {pid} reachable at the deadline survived the termination of scripts");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string WriteScriptWithEmptyMap(string directory, string name, string template) =>
        ScriptsProcess.WriteScript(directory, name, template.Replace("EMPTY", "{ }", StringComparison.Ordinal));

    private static int RunAndReadDescendantPid(string script, string pidFile, bool jsonOut = false)
    {
        var arguments = jsonOut ? new[] { "run", "--json-out", script } : ["run", script];
        var start = Stopwatch.StartNew();
        var run = ScriptsProcess.Run(arguments);
        start.Stop();

        Assert.True(File.Exists(pidFile), $"the child did not report its descendant (stderr: {run.StandardError})");
        var pid = int.Parse(File.ReadAllText(pidFile).Trim(), System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(run.ExitCode is 0 or 253, $"unexpected exit {run.ExitCode}: {run.StandardError}");

        return pid;
    }

    private static string WriteStubbornChild(string directory, string pidFile)
    {
        var sleeper = Path.Combine(directory, "sleep");
        File.Copy("/bin/sleep", sleeper, overwrite: true);
        File.SetUnixFileMode(sleeper, (UnixFileMode)Convert.ToInt32("755", 8));
        return ScriptsProcess.WriteScript(
            directory,
            "stubborn-child.scs",
            $$"""
            let descendant = process.spawn("{{sleeper}}", ["30"])?
            filesystem.write_file_overwrite("{descendant.process_identifier}\n", p"{{pidFile}}")?
            time.sleep_milliseconds(300000)?
            """);
    }

    private static string WriteExecutable(string directory, string name, string contents)
    {
        var path = ScriptsProcess.WriteScript(directory, name, contents);
        File.SetUnixFileMode(path, (UnixFileMode)Convert.ToInt32("755", 8));
        return path;
    }

    private static bool IsAlive(int processIdentifier)
    {
        try
        {
            using var process = Process.GetProcessById(processIdentifier);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool AssertSignal(int processIdentifier)
    {
        using var signal = Process.Start(new ProcessStartInfo("/bin/sh")
        {
            UseShellExecute = false,
            ArgumentList = { "-c", "kill -TERM \"$0\"", processIdentifier.ToString(System.Globalization.CultureInfo.InvariantCulture) },
        })!;
        signal.WaitForExit();
        return signal.ExitCode == 0;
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

            Thread.Sleep(50);
        }

        return condition();
    }

}
