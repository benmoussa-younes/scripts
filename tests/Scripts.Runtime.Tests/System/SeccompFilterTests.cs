// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Runtime.Platform;

namespace Scripts.Runtime.Tests.SystemFunctions;

/// <summary>
/// Evaluates the seccomp programs as data, so a decision is tested without installing a filter
/// that would restrict the test process for the rest of the run.
/// </summary>
public sealed class SeccompFilterTests
{
    private static uint Evaluate(
        IReadOnlyList<FilterInstruction> program,
        uint syscall,
        uint argument0 = 0,
        uint argument1 = 0,
        uint argument2 = 0,
        uint architecture = SeccompFilters.AuditArchX8664)
    {
        var data = new uint[16];
        data[0] = syscall;
        data[1] = architecture;
        data[4] = argument0;
        data[6] = argument1;
        data[8] = argument2;
        var accumulator = 0u;
        var pointer = 0;
        while (true)
        {
            var instruction = program[pointer];
            switch (instruction.Code)
            {
                case 0x20:
                    accumulator = data[instruction.Constant / 4];
                    pointer++;
                    break;
                case 0x15:
                    pointer += (accumulator == instruction.Constant ? instruction.JumpTrue : instruction.JumpFalse) + 1;
                    break;
                case 0x35:
                    pointer += (accumulator >= instruction.Constant ? instruction.JumpTrue : instruction.JumpFalse) + 1;
                    break;
                case 0x54:
                    accumulator &= instruction.Constant;
                    pointer++;
                    break;
                case 0x06:
                    return instruction.Constant;
                default:
                    throw new InvalidOperationException($"unsupported BPF instruction 0x{instruction.Code:x4}");
            }
        }
    }

    [Theory]
    [InlineData(101)]
    [InlineData(112)]
    [InlineData(155)]
    [InlineData(161)]
    [InlineData(165)]
    [InlineData(166)]
    [InlineData(248)]
    [InlineData(249)]
    [InlineData(250)]
    [InlineData(272)]
    [InlineData(298)]
    [InlineData(308)]
    [InlineData(310)]
    [InlineData(311)]
    [InlineData(321)]
    [InlineData(323)]
    [InlineData(424)]
    [InlineData(425)]
    [InlineData(426)]
    [InlineData(427)]
    [InlineData(428)]
    [InlineData(429)]
    [InlineData(430)]
    [InlineData(431)]
    [InlineData(432)]
    [InlineData(433)]
    [InlineData(434)]
    [InlineData(438)]
    [InlineData(442)]
    public void Hardening_denies_a_dangerous_syscall(int syscall) =>
        Assert.Equal(SeccompFilters.DenyAccess, Evaluate(SeccompFilters.Hardening(), (uint)syscall));

    [Fact]
    public void Hardening_answers_enosys_for_clone3_so_glibc_falls_back_to_clone()
    {
        Assert.Equal(SeccompFilters.DenyNoSyscall, Evaluate(SeccompFilters.Hardening(), 435));
    }

    [Theory]
    [InlineData(0x00000080)]
    [InlineData(0x00020000)]
    [InlineData(0x02000000)]
    [InlineData(0x04000000)]
    [InlineData(0x08000000)]
    [InlineData(0x10000000)]
    [InlineData(0x20000000)]
    [InlineData(0x40000000)]
    public void Hardening_denies_clone_with_a_namespace_flag(int flag) =>
        Assert.Equal(SeccompFilters.DenyAccess, Evaluate(SeccompFilters.Hardening(), 56, (uint)flag));

    [Fact]
    public void Hardening_denies_clone_with_several_namespace_flags() =>
        Assert.Equal(SeccompFilters.DenyAccess, Evaluate(SeccompFilters.Hardening(), 56, 0x10000000 | 0x20000000));

    [Theory]
    [InlineData(0)]
    [InlineData(0x00000100)]
    [InlineData(0x00000200)]
    [InlineData(0x00000400)]
    [InlineData(0x00010000)]
    [InlineData(0x00010F00)]
    public void Hardening_allows_clone_without_namespace_flags(int flag) =>
        Assert.Equal(SeccompFilters.Allow, Evaluate(SeccompFilters.Hardening(), 56, (uint)flag));

    [Fact]
    public void Hardening_leaves_the_socket_syscalls_to_the_network_filter()
    {
        foreach (var syscall in new uint[] { 41, 42, 53 })
        {
            Assert.Equal(SeccompFilters.Allow, Evaluate(SeccompFilters.Hardening(), syscall));
        }
    }

    [Fact]
    public void Denied_network_filter_denies_socket_connect_and_every_server_call()
    {
        foreach (var syscall in new uint[] { 41, 42, 43, 49, 50, 53, 288 })
        {
            Assert.Equal(SeccompFilters.DenyAccess, Evaluate(SeccompFilters.DeniedNetwork(), syscall));
        }

        Assert.Equal(SeccompFilters.Allow, Evaluate(SeccompFilters.DeniedNetwork(), 0));
    }

    [Fact]
    public void Allowed_network_filter_permits_inet_stream_sockets_with_the_tcp_protocol()
    {
        Assert.Equal(SeccompFilters.Allow, Evaluate(SeccompFilters.AllowedNetwork(), 41, 2, 1, 0));
        Assert.Equal(SeccompFilters.Allow, Evaluate(SeccompFilters.AllowedNetwork(), 41, 2, 1, 6));
        Assert.Equal(SeccompFilters.Allow, Evaluate(SeccompFilters.AllowedNetwork(), 41, 10, 1, 0));
        Assert.Equal(SeccompFilters.Allow, Evaluate(SeccompFilters.AllowedNetwork(), 41, 10, 1, 6));
        Assert.Equal(SeccompFilters.Allow, Evaluate(SeccompFilters.AllowedNetwork(), 41, 2, 1 | 0x80000, 6));
    }

    [Fact]
    public void Allowed_network_filter_denies_sctp_and_mptcp_stream_protocols()
    {
        Assert.Equal(SeccompFilters.DenyAccess, Evaluate(SeccompFilters.AllowedNetwork(), 41, 2, 1, 132));
        Assert.Equal(SeccompFilters.DenyAccess, Evaluate(SeccompFilters.AllowedNetwork(), 41, 2, 1, 262));
        Assert.Equal(SeccompFilters.DenyAccess, Evaluate(SeccompFilters.AllowedNetwork(), 41, 10, 1, 132));
    }

    [Fact]
    public void Allowed_network_filter_denies_other_families_and_socket_types()
    {
        Assert.Equal(SeccompFilters.DenyAccess, Evaluate(SeccompFilters.AllowedNetwork(), 41, 1, 1));
        Assert.Equal(SeccompFilters.DenyAccess, Evaluate(SeccompFilters.AllowedNetwork(), 41, 2, 2));
        Assert.Equal(SeccompFilters.DenyAccess, Evaluate(SeccompFilters.AllowedNetwork(), 41, 2, 3));
        Assert.Equal(SeccompFilters.DenyAccess, Evaluate(SeccompFilters.AllowedNetwork(), 41, 2, 5));
        Assert.Equal(SeccompFilters.DenyAccess, Evaluate(SeccompFilters.AllowedNetwork(), 41, 10, 2));
    }

    [Fact]
    public void Allowed_network_filter_permits_connect_and_denies_server_calls()
    {
        Assert.Equal(SeccompFilters.Allow, Evaluate(SeccompFilters.AllowedNetwork(), 42));
        foreach (var syscall in new uint[] { 43, 49, 50, 53, 288 })
        {
            Assert.Equal(SeccompFilters.DenyAccess, Evaluate(SeccompFilters.AllowedNetwork(), syscall));
        }

        Assert.Equal(SeccompFilters.Allow, Evaluate(SeccompFilters.AllowedNetwork(), 0));
    }

    [Fact]
    public void Every_filter_denies_another_architecture_and_x32_syscall_numbers()
    {
        foreach (var program in new[] { SeccompFilters.Hardening(), SeccompFilters.DeniedNetwork(), SeccompFilters.AllowedNetwork() })
        {
            Assert.Equal(SeccompFilters.DenyAccess, Evaluate(program, 0, architecture: 0xC00000B7));
            Assert.Equal(SeccompFilters.DenyAccess, Evaluate(program, 0x40000000));
        }
    }
}
