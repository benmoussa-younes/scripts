using Scripts.Runtime.Processes;

namespace Scripts.Runtime.Tests.SystemFunctions;

public sealed class ProcessLaunchGuardTests
{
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
