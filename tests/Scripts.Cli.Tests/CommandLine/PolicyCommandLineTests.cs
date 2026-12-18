// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Core;

namespace Scripts.Cli.Tests.CommandLine;

public sealed class PolicyCommandLineTests
{
    private static ParsedCommand Accepted(params string[] arguments)
    {
        var result = CommandLineParser.Parse(arguments);
        return Assert.IsType<CommandLineAccepted>(result).Command;
    }

    private static Diagnostic Rejected(params string[] arguments)
    {
        var result = CommandLineParser.Parse(arguments);
        return Assert.IsType<CommandLineRejected>(result).Diagnostic;
    }

    [Fact]
    public void Run_with_profile_carries_the_policy_path()
    {
        var command = Assert.IsType<RunCommand>(Accepted("run", "--profile", "agent.json", "script.scs"));
        Assert.Equal("agent.json", command.PolicyPath);
        Assert.Equal("script.scs", command.ScriptPath);
    }

    [Fact]
    public void Check_with_effects_sets_the_manifest_flag()
    {
        var command = Assert.IsType<CheckCommand>(Accepted("check", "--effects", "script.scs"));
        Assert.True(command.Effects);
    }

    [Fact]
    public void Profile_without_a_value_is_cli_0013()
    {
        var diagnostic = Rejected("run", "--profile");
        Assert.Equal(ErrorCodes.Cli0013, diagnostic.Code);
        Assert.Equal("option `--profile` requires a value", diagnostic.Message);
    }

    [Fact]
    public void Profile_after_the_script_is_cli_0004()
    {
        var diagnostic = Rejected("run", "script.scs", "--profile", "agent.json");
        Assert.Equal(ErrorCodes.Cli0004, diagnostic.Code);
        Assert.Equal("option `--profile` placed after the script: options precede the script", diagnostic.Message);
    }

    [Fact]
    public void Effects_and_errors_json_cannot_be_combined()
    {
        var diagnostic = Rejected("check", "--effects", "--errors-json", "script.scs");
        Assert.Equal(ErrorCodes.Cli0011, diagnostic.Code);
    }
}
