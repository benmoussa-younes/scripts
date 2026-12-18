// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace Scripts.Runtime.Platform;

/// <summary>One classic-BPF instruction of a seccomp filter, with its jump offsets already resolved.</summary>
internal readonly record struct FilterInstruction(ushort Code, byte JumpTrue, byte JumpFalse, uint Constant);

/// <summary>
/// The seccomp programs of the sandbox, built as data so a test can evaluate their decisions
/// without installing them. The hardenings are always applied; the network program is either the
/// deny-all form or the AF_INET/AF_INET6 stream form.
/// </summary>
internal static class SeccompFilters
{
    public const uint Allow = 0x7fff0000;
    public const uint DenyAccess = 0x00050000 | 13;
    public const uint DenyNoSyscall = 0x00050000 | 38;

    public const uint AuditArchX8664 = 0xC000003E;
    public const uint X32Bit = 0x40000000;

    private const ushort LoadWordAbsolute = 0x20;
    private const ushort JumpEqualConstant = 0x15;
    private const ushort JumpGreaterEqualConstant = 0x35;
    private const ushort BitwiseAndConstant = 0x54;
    private const ushort ReturnConstant = 0x06;

    private const uint SyscallClone = 56;
    private const uint SyscallSocket = 41;
    private const uint SyscallConnect = 42;
    private const uint SyscallAccept = 43;
    private const uint SyscallBind = 49;
    private const uint SyscallListen = 50;
    private const uint SyscallSocketPair = 53;
    private const uint SyscallAccept4 = 288;

    private const uint AddressFamilyInet = 2;
    private const uint AddressFamilyInet6 = 10;
    private const uint SocketTypeMask = 0xf;
    private const uint SocketStream = 1;
    private const uint IpProtocolDefault = 0;
    private const uint IpProtocolTcp = 6;

    private const uint ArchitectureOffset = 4;
    private const uint SyscallNumberOffset = 0;
    private const uint Argument0Offset = 16;

    /// <summary>
    /// The namespace flags of clone(2). clone3 is answered with ENOSYS, so glibc
    /// falls back to clone(2); a raw clone(2) with any of these flags must be
    /// denied because it can create a user namespace and escape the rlimits.
    /// CLONE_NEWTIME is 0x80, CLONE_NEWNS 0x00020000, CLONE_NEWCGROUP
    /// 0x02000000, CLONE_NEWUTS 0x04000000, CLONE_NEWIPC 0x08000000,
    /// CLONE_NEWUSER 0x10000000, CLONE_NEWPID 0x20000000 and CLONE_NEWNET
    /// 0x40000000.
    /// </summary>
    private const uint CloneNamespaceMask = 0x7E020080;

    private const uint SocketDomainOffset = 16;
    private const uint SocketTypeOffset = 24;
    private const uint SocketProtocolOffset = 32;

    /// <summary>
    /// The always-on denials: namespaces, mounts, tracing, keyrings, io_uring and the newer
    /// pidfd/namespace entry points. clone3 answers ENOSYS so glibc falls back to clone(2) for
    /// its own threads instead of failing under EACCES.
    /// </summary>
    private static readonly (uint Syscall, uint Action)[] HardeningSyscalls =
    [
        (112, DenyAccess),
        (101, DenyAccess),
        (155, DenyAccess),
        (161, DenyAccess),
        (165, DenyAccess),
        (166, DenyAccess),
        (248, DenyAccess),
        (249, DenyAccess),
        (250, DenyAccess),
        (272, DenyAccess),
        (298, DenyAccess),
        (308, DenyAccess),
        (310, DenyAccess),
        (311, DenyAccess),
        (321, DenyAccess),
        (323, DenyAccess),
        (424, DenyAccess),
        (425, DenyAccess),
        (426, DenyAccess),
        (427, DenyAccess),
        (428, DenyAccess),
        (429, DenyAccess),
        (430, DenyAccess),
        (431, DenyAccess),
        (432, DenyAccess),
        (433, DenyAccess),
        (434, DenyAccess),
        (435, DenyNoSyscall),
        (438, DenyAccess),
        (442, DenyAccess),
    ];

    private static readonly uint[] DeniedNetworkSyscalls =
    [
        SyscallSocket,
        SyscallConnect,
        SyscallAccept,
        SyscallBind,
        SyscallListen,
        SyscallSocketPair,
        SyscallAccept4,
    ];

    public static IReadOnlyList<FilterInstruction> Hardening()
    {
        var builder = new ProgramBuilder();
        AddArchitectureGuard(builder);
        AddSyscallNumberGuard(builder);
        AddCloneNamespaceGuard(builder);
        foreach (var (syscall, action) in HardeningSyscalls)
        {
            builder.Add(JumpEqualConstant, syscall, jumpTrue: 0, jumpFalse: 1);
            builder.Add(ReturnConstant, action);
        }

        builder.Add(ReturnConstant, Allow);
        return builder.Build();
    }

    /// <summary>
    /// Denies clone(2) when argument 0 carries any namespace flag. A clone
    /// without namespace flags (a thread) stays allowed; the syscall-number
    /// guard above already rejected x32 and other architectures.
    /// </summary>
    private static void AddCloneNamespaceGuard(ProgramBuilder builder)
    {
        var start = builder.Count;
        builder.AddJump(JumpEqualConstant, SyscallClone, trueTarget: start + 1, falseTarget: start + 5);
        builder.Add(LoadWordAbsolute, Argument0Offset);
        builder.Add(BitwiseAndConstant, CloneNamespaceMask);
        builder.AddJump(JumpEqualConstant, 0, trueTarget: start + 5, falseTarget: start + 4);
        builder.Add(ReturnConstant, DenyAccess);
    }

    public static IReadOnlyList<FilterInstruction> DeniedNetwork()
    {
        var builder = new ProgramBuilder();
        AddArchitectureGuard(builder);
        AddSyscallNumberGuard(builder);
        foreach (var syscall in DeniedNetworkSyscalls)
        {
            builder.Add(JumpEqualConstant, syscall, jumpTrue: 0, jumpFalse: 1);
            builder.Add(ReturnConstant, DenyAccess);
        }

        builder.Add(ReturnConstant, Allow);
        return builder.Build();
    }

    /// <summary>
    /// Permits socket(2) only for AF_INET/AF_INET6 + SOCK_STREAM; connect stays port-bounded by
    /// Landlock, and bind/listen/accept/accept4/socketpair stay denied. send/recv on a connected
    /// TCP socket need no extra allowance.
    /// </summary>
    public static IReadOnlyList<FilterInstruction> AllowedNetwork()
    {
        var builder = new ProgramBuilder();
        AddArchitectureGuard(builder);
        AddSyscallNumberGuard(builder);
        builder.AddJump(JumpEqualConstant, SyscallSocket, 13, 7);
        builder.AddJump(JumpEqualConstant, SyscallConnect, 22, 8);
        builder.AddJump(JumpEqualConstant, SyscallBind, 23, 9);
        builder.AddJump(JumpEqualConstant, SyscallListen, 23, 10);
        builder.AddJump(JumpEqualConstant, SyscallAccept, 23, 11);
        builder.AddJump(JumpEqualConstant, SyscallAccept4, 23, 12);
        builder.AddJump(JumpEqualConstant, SyscallSocketPair, 23, 22);
        builder.Add(LoadWordAbsolute, SocketDomainOffset);
        builder.AddJump(JumpEqualConstant, AddressFamilyInet, 16, 15);
        builder.AddJump(JumpEqualConstant, AddressFamilyInet6, 16, 23);
        builder.Add(LoadWordAbsolute, SocketTypeOffset);
        builder.Add(BitwiseAndConstant, SocketTypeMask);
        builder.AddJump(JumpEqualConstant, SocketStream, 19, 23);
        builder.Add(LoadWordAbsolute, SocketProtocolOffset);
        builder.AddJump(JumpEqualConstant, IpProtocolDefault, 22, 21);
        builder.AddJump(JumpEqualConstant, IpProtocolTcp, 22, 23);
        builder.Add(ReturnConstant, Allow);
        builder.Add(ReturnConstant, DenyAccess);
        return builder.Build();
    }

    private static void AddArchitectureGuard(ProgramBuilder builder)
    {
        builder.Add(LoadWordAbsolute, ArchitectureOffset);
        builder.Add(JumpEqualConstant, AuditArchX8664, jumpTrue: 1, jumpFalse: 0);
        builder.Add(ReturnConstant, DenyAccess);
    }

    private static void AddSyscallNumberGuard(ProgramBuilder builder)
    {
        builder.Add(LoadWordAbsolute, SyscallNumberOffset);
        builder.Add(JumpGreaterEqualConstant, X32Bit, jumpTrue: 0, jumpFalse: 1);
        builder.Add(ReturnConstant, DenyAccess);
    }

    private sealed class ProgramBuilder
    {
        private readonly List<FilterInstruction> instructions = [];
        private readonly List<(int Index, int TrueTarget, int FalseTarget)> jumps = [];

        public int Count => instructions.Count;

        public int Add(ushort code, uint constant, byte jumpTrue = 0, byte jumpFalse = 0)
        {
            instructions.Add(new FilterInstruction(code, jumpTrue, jumpFalse, constant));
            return instructions.Count - 1;
        }

        public int AddJump(ushort code, uint constant, int trueTarget, int falseTarget)
        {
            var index = Add(code, constant);
            jumps.Add((index, trueTarget, falseTarget));
            return index;
        }

        public IReadOnlyList<FilterInstruction> Build()
        {
            foreach (var (index, trueTarget, falseTarget) in jumps)
            {
                var trueOffset = trueTarget - (index + 1);
                var falseOffset = falseTarget - (index + 1);
                if (trueOffset is < 0 or > byte.MaxValue || falseOffset is < 0 or > byte.MaxValue)
                {
                    throw new InvalidOperationException($"seccomp jump out of range at instruction {index}");
                }

                var instruction = instructions[index];
                instructions[index] = instruction with { JumpTrue = (byte)trueOffset, JumpFalse = (byte)falseOffset };
            }

            return instructions;
        }
    }
}
