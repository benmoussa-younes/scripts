using System.Runtime.InteropServices;
using Scripts.Core;

namespace Scripts.Runtime.Platform;

internal static partial class NativeSandbox
{
    private const long LandlockCreateRulesetSyscall = 444;
    private const long LandlockAddRuleSyscall = 445;
    private const long LandlockRestrictSelfSyscall = 446;
    private const uint LandlockCreateRulesetVersion = 1;
    private const uint LandlockRulePathBeneath = 1;
    private const int PrSetNoNewPrivileges = 38;
    private const int PrSetSeccomp = 22;
    private const uint SeccompModeFilter = 2;
    private const uint SeccompReturnAllow = 0x7fff0000;
    private const uint SeccompReturnErrno = 0x00050000;
    private const uint SeccompRetErrnoAccess = SeccompReturnErrno | 13;

    private const int ResourceCpu = 0;
    private const int ResourceFileSize = 1;
    private const int ResourceCore = 4;
    private const int ResourceProcesses = 6;
    private const int ResourceOpenFiles = 7;

    private const ulong AccessExecute = 1UL << 0;
    private const ulong AccessWriteFile = 1UL << 1;
    private const ulong AccessReadFile = 1UL << 2;
    private const ulong AccessReadDirectory = 1UL << 3;
    private const ulong AccessRemoveDirectory = 1UL << 4;
    private const ulong AccessRemoveFile = 1UL << 5;
    private const ulong AccessMakeCharacter = 1UL << 6;
    private const ulong AccessMakeDirectory = 1UL << 7;
    private const ulong AccessMakeRegular = 1UL << 8;
    private const ulong AccessMakeSocket = 1UL << 9;
    private const ulong AccessMakeFifo = 1UL << 10;
    private const ulong AccessMakeBlock = 1UL << 11;
    private const ulong AccessMakeSymbolicLink = 1UL << 12;
    private const ulong AccessRefer = 1UL << 13;
    private const ulong AccessTruncate = 1UL << 14;
    private const ulong AccessIoctlDevice = 1UL << 15;

    private const int OpenPath = 0x200000;
    private const int OpenCloseOnExec = 0x80000;

    private const ushort BpfLoadWordAbsolute = 0x20;
    private const ushort BpfJumpEqualConstant = 0x15;
    private const ushort BpfJumpGreaterEqualConstant = 0x35;
    private const ushort BpfReturnConstant = 0x06;
    private const uint AuditArchX8664 = 0xC000003E;
    private const uint X32Bit = 0x40000000;

    private static readonly string[] BaselineReadPaths =
    [
        "/usr",
        "/lib",
        "/lib64",
        "/etc/ld.so.cache",
        "/etc/localtime",
        "/etc/passwd",
        "/etc/group",
        "/etc/nsswitch.conf",
        "/dev/urandom",
    ];

    private static readonly long[] DeniedSyscalls =
    [
        41,
        42,
        53,
        101,
        155,
        161,
        165,
        166,
        250,
        272,
        308,
        298,
        310,
        311,
        321,
        323,
        424,
        425,
        428,
        429,
        430,
        431,
        432,
        433,
        434,
        438,
        442,
    ];

    [StructLayout(LayoutKind.Sequential)]
    private struct LandlockRulesetAttr
    {
        public ulong HandledAccessFileSystem;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LandlockPathBeneathAttr
    {
        public ulong AllowedAccess;
        public int ParentFileDescriptor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ResourceLimit
    {
        public ulong Current;
        public ulong Maximum;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SockFilter
    {
        public ushort Code;
        public byte JumpTrue;
        public byte JumpFalse;
        public uint Constant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SockFilterProgram
    {
        public ushort Length;
        public nint Filter;
    }

    [LibraryImport("libc", EntryPoint = "syscall", SetLastError = true)]
    private static partial long Syscall(long number, nint argument1, nint argument2, nint argument3, nint argument4, nint argument5);

    [LibraryImport("libc", EntryPoint = "prctl", SetLastError = true)]
    private static partial int Prctl(int option, nuint argument2, nuint argument3, nuint argument4, nuint argument5);

    [LibraryImport("libc", EntryPoint = "setrlimit", SetLastError = true)]
    private static partial int SetResourceLimit(int resource, ref ResourceLimit limit);

    [LibraryImport("libc", EntryPoint = "getrlimit", SetLastError = true)]
    private static partial int GetResourceLimit(int resource, out ResourceLimit limit);

    [LibraryImport("libc", EntryPoint = "open", SetLastError = true)]
    private static partial int Open(ReadOnlySpan<byte> path, int flags, uint mode);

    [LibraryImport("libc", EntryPoint = "close")]
    private static partial int Close(int fileDescriptor);

    public static bool Apply(ScriptsPolicy policy, out string reason)
    {
        reason = string.Empty;
        return TryApplyLandlock(policy, out reason)
            && (policy.Network || TryApplyNetworkFilter(out reason))
            && TryApplyLimits(policy.Limits, out reason);
    }

    private static bool TryApplyLimits(PolicyLimits limits, out string reason)
    {
        reason = string.Empty;
        if (!TrySetLimit(ResourceCpu, limits.CpuSeconds, out reason)
            || !TrySetLimit(ResourceFileSize, limits.FileSizeBytes, out reason)
            || !TrySetLimit(ResourceOpenFiles, limits.OpenFiles, out reason)
            || !TrySetLimit(ResourceProcesses, limits.Processes, out reason)
            || !TrySetLimit(ResourceCore, 0, out reason))
        {
            return false;
        }

        return true;
    }

    private static bool TrySetLimit(int resource, long requested, out string reason)
    {
        reason = string.Empty;
        if (GetResourceLimit(resource, out var current) != 0)
        {
            reason = $"getrlimit({resource}) failed with errno {Marshal.GetLastPInvokeError()}";
            return false;
        }

        var value = current.Maximum == ulong.MaxValue
            ? (ulong)requested
            : Math.Min((ulong)requested, current.Maximum);
        var limit = new ResourceLimit { Current = value, Maximum = value };
        if (SetResourceLimit(resource, ref limit) != 0)
        {
            reason = $"setrlimit({resource}) failed with errno {Marshal.GetLastPInvokeError()}";
            return false;
        }

        return true;
    }

    private static bool TryApplyLandlock(ScriptsPolicy policy, out string reason)
    {
        reason = string.Empty;
        var abi = Syscall(LandlockCreateRulesetSyscall, 0, 0, (nint)LandlockCreateRulesetVersion, 0, 0);
        if (abi < 1)
        {
            reason = $"Landlock is unavailable (errno {Marshal.GetLastPInvokeError()})";
            return false;
        }

        var handled = HandledAccessForAbi(abi);
        var ruleset = new LandlockRulesetAttr { HandledAccessFileSystem = handled };
        var rulesetSize = Marshal.SizeOf<LandlockRulesetAttr>();
        var rulesetMemory = Marshal.AllocHGlobal(rulesetSize);
        var rulesetFileDescriptor = -1;
        try
        {
            Marshal.StructureToPtr(ruleset, rulesetMemory, false);
            rulesetFileDescriptor = (int)Syscall(LandlockCreateRulesetSyscall, rulesetMemory, rulesetSize, 0, 0, 0);
            if (rulesetFileDescriptor < 0)
            {
                reason = $"landlock_create_ruleset failed with errno {Marshal.GetLastPInvokeError()}";
                return false;
            }

            foreach (var path in BaselineReadPaths)
            {
                if (PathExists(path) && !TryAddPathRule(rulesetFileDescriptor, path, AccessReadFile | AccessReadDirectory, handled, out reason))
                {
                    return false;
                }
            }

            if (!TryAddPathRule(rulesetFileDescriptor, "/dev/null", AccessReadFile | AccessWriteFile, handled, out reason)
                && PathExists("/dev/null"))
            {
                return false;
            }

            foreach (var path in policy.ReadPaths)
            {
                if (!TryAddPathRule(rulesetFileDescriptor, path, AccessReadFile | AccessReadDirectory, handled, out reason))
                {
                    return false;
                }
            }

            foreach (var path in policy.WritePaths)
            {
                if (!TryAddWriteRule(rulesetFileDescriptor, path, WriteAccessForAbi(abi) | AccessReadFile | AccessReadDirectory, handled, out reason))
                {
                    return false;
                }
            }

            foreach (var path in policy.ExecutePaths)
            {
                if (!TryAddExecuteRule(rulesetFileDescriptor, path, handled, out reason))
                {
                    return false;
                }
            }

            if (Prctl(PrSetNoNewPrivileges, 1, 0, 0, 0) != 0)
            {
                reason = $"prctl(PR_SET_NO_NEW_PRIVS) failed with errno {Marshal.GetLastPInvokeError()}";
                return false;
            }

            if (Syscall(LandlockRestrictSelfSyscall, rulesetFileDescriptor, 0, 0, 0, 0) != 0)
            {
                reason = $"landlock_restrict_self failed with errno {Marshal.GetLastPInvokeError()}";
                return false;
            }

            return true;
        }
        finally
        {
            if (rulesetFileDescriptor >= 0)
            {
                Close(rulesetFileDescriptor);
            }

            Marshal.FreeHGlobal(rulesetMemory);
        }
    }

    private static bool TryAddWriteRule(int rulesetFileDescriptor, string path, ulong access, ulong handled, out string reason)
    {
        reason = string.Empty;
        if (ContainsSymbolicLink(path))
        {
            reason = $"a write path must not contain a symbolic link: `{path}`";
            return false;
        }

        if (!PathExists(path))
        {
            reason = $"policy path does not exist: `{path}`";
            return false;
        }

        return TryAddPathRule(rulesetFileDescriptor, path, access, handled, out reason);
    }

    private static bool ContainsSymbolicLink(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var root = Path.GetPathRoot(fullPath) ?? "/";
        var current = root;
        foreach (var component in fullPath[root.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, component);
            try
            {
                if (File.ResolveLinkTarget(current, returnFinalTarget: false) is not null)
                {
                    return true;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryAddExecuteRule(int rulesetFileDescriptor, string path, ulong handled, out string reason)
    {
        reason = string.Empty;
        if (!PathExists(path))
        {
            reason = $"policy path does not exist: `{path}`";
            return false;
        }

        if (Directory.Exists(path))
        {
            reason = $"filesystem.execute must name an executable file, not a directory: `{path}`";
            return false;
        }

        if (!TryAddPathRule(rulesetFileDescriptor, path, AccessExecute | AccessReadFile, handled, out reason))
        {
            return false;
        }

        var interpreter = ReadElfInterpreter(path);
        if (interpreter is null)
        {
            return true;
        }

        var resolvedInterpreter = ResolveExistingPath(interpreter);
        if (resolvedInterpreter is null)
        {
            reason = $"the ELF interpreter of `{path}` does not exist: `{interpreter}`";
            return false;
        }

        return TryAddPathRule(rulesetFileDescriptor, resolvedInterpreter, AccessExecute | AccessReadFile, handled, out reason);
    }

    private static string? ReadElfInterpreter(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var header = new byte[64];
            if (stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) != header.Length
                || header[0] != 0x7F || header[1] != (byte)'E' || header[2] != (byte)'L' || header[3] != (byte)'F'
                || header[4] != 2 || header[5] != 1)
            {
                return null;
            }

            var programHeaderOffset = BitConverter.ToUInt64(header, 0x20);
            var programHeaderSize = BitConverter.ToUInt16(header, 0x36);
            var programHeaderCount = BitConverter.ToUInt16(header, 0x38);
            for (var index = 0; index < programHeaderCount; index++)
            {
                var programHeader = new byte[programHeaderSize];
                stream.Position = (long)(programHeaderOffset + ((ulong)index * programHeaderSize));
                if (stream.ReadAtLeast(programHeader, programHeader.Length, throwOnEndOfStream: false) != programHeader.Length)
                {
                    return null;
                }

                if (BitConverter.ToUInt32(programHeader, 0) != 3)
                {
                    continue;
                }

                var interpreterOffset = BitConverter.ToUInt64(programHeader, 8);
                var interpreterSize = BitConverter.ToUInt64(programHeader, 32);
                if (interpreterSize == 0 || interpreterSize > 4096)
                {
                    return null;
                }

                var interpreterBytes = new byte[interpreterSize];
                stream.Position = (long)interpreterOffset;
                if (stream.ReadAtLeast(interpreterBytes, interpreterBytes.Length, throwOnEndOfStream: false) != interpreterBytes.Length)
                {
                    return null;
                }

                return System.Text.Encoding.UTF8.GetString(interpreterBytes).TrimEnd('\0');
            }

            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static string? ResolveExistingPath(string path)
    {
        try
        {
            var resolved = File.ResolveLinkTarget(path, returnFinalTarget: true);
            return resolved?.FullName ?? (PathExists(path) ? Path.GetFullPath(path) : null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static bool TryAddPathRule(int rulesetFileDescriptor, string path, ulong access, ulong handled, out string reason)
    {
        reason = string.Empty;
        if (!PathExists(path))
        {
            reason = $"policy path does not exist: `{path}`";
            return false;
        }

        var pathBytes = System.Text.Encoding.UTF8.GetBytes(path + "\0");
        var pathFileDescriptor = Open(pathBytes, OpenPath | OpenCloseOnExec, 0);
        if (pathFileDescriptor < 0)
        {
            reason = $"cannot open policy path `{path}` (errno {Marshal.GetLastPInvokeError()})";
            return false;
        }

        try
        {
            if (!Directory.Exists(path))
            {
                access &= ~AccessReadDirectory;
            }

            var rule = new LandlockPathBeneathAttr
            {
                AllowedAccess = access & handled,
                ParentFileDescriptor = pathFileDescriptor,
            };
            var ruleMemory = Marshal.AllocHGlobal(Marshal.SizeOf<LandlockPathBeneathAttr>());
            try
            {
                Marshal.StructureToPtr(rule, ruleMemory, false);
                if (Syscall(LandlockAddRuleSyscall, rulesetFileDescriptor, (nint)LandlockRulePathBeneath, ruleMemory, 0, 0) != 0)
                {
                    reason = $"landlock_add_rule(`{path}`) failed with errno {Marshal.GetLastPInvokeError()}";
                    return false;
                }

                return true;
            }
            finally
            {
                Marshal.FreeHGlobal(ruleMemory);
            }
        }
        finally
        {
            Close(pathFileDescriptor);
        }
    }

    private static bool TryApplyNetworkFilter(out string reason)
    {
        reason = string.Empty;
        var filters = new List<SockFilter>
        {
            new() { Code = BpfLoadWordAbsolute, Constant = 4 },
            new() { Code = BpfJumpEqualConstant, JumpTrue = 1, JumpFalse = 0, Constant = AuditArchX8664 },
            new() { Code = BpfReturnConstant, Constant = SeccompRetErrnoAccess },
            new() { Code = BpfLoadWordAbsolute, Constant = 0 },
            new() { Code = BpfJumpGreaterEqualConstant, JumpTrue = 0, JumpFalse = 1, Constant = X32Bit },
            new() { Code = BpfReturnConstant, Constant = SeccompRetErrnoAccess },
        };
        foreach (var syscall in DeniedSyscalls)
        {
            filters.Add(new SockFilter
            {
                Code = BpfJumpEqualConstant,
                JumpTrue = 0,
                JumpFalse = 1,
                Constant = (uint)syscall,
            });
            filters.Add(new SockFilter
            {
                Code = BpfReturnConstant,
                Constant = SeccompRetErrnoAccess,
            });
        }

        filters.Add(new SockFilter
        {
            Code = BpfReturnConstant,
            Constant = SeccompReturnAllow,
        });

        var filterSize = Marshal.SizeOf<SockFilter>();
        var filterMemory = Marshal.AllocHGlobal(filterSize * filters.Count);
        var programMemory = Marshal.AllocHGlobal(Marshal.SizeOf<SockFilterProgram>());
        try
        {
            for (var index = 0; index < filters.Count; index++)
            {
                Marshal.StructureToPtr(filters[index], filterMemory + (index * filterSize), false);
            }

            var program = new SockFilterProgram
            {
                Length = (ushort)filters.Count,
                Filter = filterMemory,
            };
            Marshal.StructureToPtr(program, programMemory, false);
            if (Prctl(PrSetSeccomp, (nuint)SeccompModeFilter, (nuint)programMemory, 0, 0) != 0)
            {
                reason = $"seccomp filter failed with errno {Marshal.GetLastPInvokeError()}";
                return false;
            }

            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(programMemory);
            Marshal.FreeHGlobal(filterMemory);
        }
    }

    private static bool PathExists(string path) => File.Exists(path) || Directory.Exists(path);

    private static ulong HandledAccessForAbi(long abi)
    {
        var handled = AccessExecute
            | AccessWriteFile
            | AccessReadFile
            | AccessReadDirectory
            | AccessRemoveDirectory
            | AccessRemoveFile
            | AccessMakeCharacter
            | AccessMakeDirectory
            | AccessMakeRegular
            | AccessMakeSocket
            | AccessMakeFifo
            | AccessMakeBlock
            | AccessMakeSymbolicLink;
        if (abi >= 2)
        {
            handled |= AccessRefer;
        }

        if (abi >= 3)
        {
            handled |= AccessTruncate;
        }

        if (abi >= 5)
        {
            handled |= AccessIoctlDevice;
        }

        return handled;
    }

    private static ulong WriteAccessForAbi(long abi)
    {
        var access = AccessWriteFile
            | AccessRemoveDirectory
            | AccessRemoveFile
            | AccessMakeCharacter
            | AccessMakeDirectory
            | AccessMakeRegular
            | AccessMakeSocket
            | AccessMakeFifo
            | AccessMakeBlock
            | AccessMakeSymbolicLink;
        if (abi >= 2)
        {
            access |= AccessRefer;
        }

        if (abi >= 3)
        {
            access |= AccessTruncate;
        }

        if (abi >= 5)
        {
            access |= AccessIoctlDevice;
        }

        return access;
    }
}
