using System.Net;
using System.Net.Sockets;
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
    private const uint LandlockRuleNetPort = 2;
    private const uint LandlockNetworkAbiMinimum = 4;
    private const ulong AccessNetConnectTcp = 1UL << 1;
    private const int PrSetNoNewPrivileges = 38;
    private const int PrSetSeccomp = 22;
    private const uint SeccompModeFilter = 2;
    private const int CloneNewUser = 0x10000000;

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
        "/etc/ssl/certs",
        "/etc/ssl/openssl.cnf",
        "/dev/urandom",
    ];

    [StructLayout(LayoutKind.Sequential)]
    private struct LandlockRulesetAttr
    {
        public ulong HandledAccessFileSystem;
        public ulong HandledAccessNet;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LandlockNetPortAttr
    {
        public ulong AllowedAccess;
        public ulong Port;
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

    [LibraryImport("libc", EntryPoint = "unshare", SetLastError = true)]
    private static partial int Unshare(int flags);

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
            && TryApplyFilter(SeccompFilters.Hardening(), out reason)
            && TryProbeHardening(out reason)
            && TryApplyFilter(policy.Network ? SeccompFilters.AllowedNetwork() : SeccompFilters.DeniedNetwork(), out reason)
            && TryApplyLimits(policy.Limits, out reason);
    }

    /// <summary>
    /// Proves the hardening filter is installed: unshare(CLONE_NEWUSER) must be denied. A success
    /// fails the run closed, so a filter that was skipped cannot silently return namespace
    /// creation. On a kernel without user namespaces the syscall fails for a kernel reason and the
    /// probe passes; the capability is then unavailable anyway.
    /// </summary>
    private static bool TryProbeHardening(out string reason)
    {
        reason = string.Empty;
        if (Unshare(CloneNewUser) == 0)
        {
            reason = "the hardening seccomp filter did not deny unshare(CLONE_NEWUSER)";
            return false;
        }

        return true;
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
        if (!TryGetNetworkAccess(abi, policy.Network, out var handledNetwork, out reason))
        {
            return false;
        }

        var ruleset = new LandlockRulesetAttr
        {
            HandledAccessFileSystem = handled,
            HandledAccessNet = handledNetwork,
        };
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

            if (policy.Network)
            {
                foreach (var port in policy.NetworkCapability.AllowedPorts)
                {
                    if (!TryAddNetPortRule(rulesetFileDescriptor, port, out reason))
                    {
                        return false;
                    }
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

            if (policy.Network && !TryProbeNetworkPort(policy.NetworkCapability, out reason))
            {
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

    /// <summary>
    /// The Landlock network access a policy needs. A network policy requires ABI 4, which added
    /// the TCP port rules; an older kernel fails closed instead of silently allowing any port.
    /// </summary>
    internal static bool TryGetNetworkAccess(long abi, bool networkEnabled, out ulong handledAccessNet, out string reason)
    {
        handledAccessNet = 0;
        reason = string.Empty;
        if (!networkEnabled)
        {
            return true;
        }

        if (abi < LandlockNetworkAbiMinimum)
        {
            reason = $"Landlock ABI {LandlockNetworkAbiMinimum} is required for TCP port rules, but this kernel reports ABI {abi}";
            return false;
        }

        handledAccessNet = AccessNetConnectTcp;
        return true;
    }

    private static bool TryAddNetPortRule(int rulesetFileDescriptor, int port, out string reason)
    {
        reason = string.Empty;
        var rule = new LandlockNetPortAttr
        {
            AllowedAccess = AccessNetConnectTcp,
            Port = (ulong)port,
        };
        var ruleMemory = Marshal.AllocHGlobal(Marshal.SizeOf<LandlockNetPortAttr>());
        try
        {
            Marshal.StructureToPtr(rule, ruleMemory, false);
            if (Syscall(LandlockAddRuleSyscall, rulesetFileDescriptor, (nint)LandlockRuleNetPort, ruleMemory, 0, 0) != 0)
            {
                reason = $"landlock_add_rule(TCP port {port}) failed with errno {Marshal.GetLastPInvokeError()}";
                return false;
            }

            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(ruleMemory);
        }
    }

    /// <summary>
    /// Proves the port rules are enforced: after restrict_self, a connection to a port the policy
    /// does not allow must fail with EACCES. A refused or successful connection means the kernel
    /// did not apply the rule, and the run fails closed.
    /// </summary>
    private static bool TryProbeNetworkPort(NetworkPolicy network, out string reason)
    {
        reason = string.Empty;
        var port = FindProbePort(network.AllowedPorts);
        if (port is null)
        {
            reason = "the network allowlist covers every TCP port, so the Landlock port probe has no non-allowed port";
            return false;
        }

        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, port.Value), cancellation.Token).AsTask().GetAwaiter().GetResult();
            reason = $"Landlock allowed a connection to non-allowed TCP port {port.Value}";
            return false;
        }
        catch (SocketException exception) when (exception.ErrorCode is 13 or 1)
        {
            return true;
        }
        catch (Exception exception) when (exception is SocketException or OperationCanceledException)
        {
            reason = $"Landlock did not deny non-allowed TCP port {port.Value}: {exception.Message}";
            return false;
        }
    }

    private static int? FindProbePort(IReadOnlyList<int> allowedPorts)
    {
        for (var port = 1; port <= 65535; port++)
        {
            if (!allowedPorts.Contains(port))
            {
                return port;
            }
        }

        return null;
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

    private static bool TryApplyFilter(IReadOnlyList<FilterInstruction> instructions, out string reason)
    {
        reason = string.Empty;
        var filters = new SockFilter[instructions.Count];
        for (var index = 0; index < instructions.Count; index++)
        {
            var instruction = instructions[index];
            filters[index] = new SockFilter
            {
                Code = instruction.Code,
                JumpTrue = instruction.JumpTrue,
                JumpFalse = instruction.JumpFalse,
                Constant = instruction.Constant,
            };
        }

        var filterSize = Marshal.SizeOf<SockFilter>();
        var filterMemory = Marshal.AllocHGlobal(filterSize * filters.Length);
        var programMemory = Marshal.AllocHGlobal(Marshal.SizeOf<SockFilterProgram>());
        try
        {
            for (var index = 0; index < filters.Length; index++)
            {
                Marshal.StructureToPtr(filters[index], filterMemory + (index * filterSize), false);
            }

            var program = new SockFilterProgram
            {
                Length = (ushort)filters.Length,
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
