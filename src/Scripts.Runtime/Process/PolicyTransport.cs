// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Scripts.Core;
using Scripts.Runtime.Platform;

namespace Scripts.Runtime.Processes;

/// <summary>
/// Carries the resolved policy to a <c>process.run_script</c> child through a sealed anonymous
/// memory file: the child never re-reads the policy file, never resolves DNS and never expands
/// <c>${workspace}</c>. A SHA-256 header binds the payload; the descriptor is sealed against writes.
/// </summary>
internal static class PolicyTransport
{
    private const string HeaderName = "SCRIPTS-POLICY-1";
    internal const int ChildFileDescriptor = 3;
    internal const int ChildAuditFileDescriptor = 4;

    public static bool TryCreate(ScriptsPolicy policy, int runScriptDepth, out int fileDescriptor, out string reason)
    {
        fileDescriptor = -1;
        reason = string.Empty;
        var payload = policy.ToTransportBytes(runScriptDepth);
        if (payload.Length > ScriptsPolicy.MaximumPolicyBytes)
        {
            reason = $"the inherited policy exceeds {ScriptsPolicy.MaximumPolicyBytes} bytes";
            return false;
        }

        var digest = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        var header = Encoding.ASCII.GetBytes(HeaderName + " " + digest + "\n");
        var name = NativeText.ToNullTerminated("scripts-policy");
        var descriptor = Libc.CreateMemoryFile(name, Libc.MemoryFileCloseOnExec | Libc.MemoryFileAllowSealing);
        if (descriptor < 0)
        {
            reason = $"memfd_create failed with errno {Marshal.GetLastPInvokeError()}";
            return false;
        }

        try
        {
            using (var stream = new FileStream(new SafeFileHandle((nint)descriptor, ownsHandle: false), FileAccess.Write, 4096))
            {
                stream.Write(header);
                stream.Write(payload);
                stream.Flush();
            }

            var seals = Libc.MemoryFileSealSeal | Libc.MemoryFileSealShrink | Libc.MemoryFileSealGrow | Libc.MemoryFileSealWrite;
            if (Libc.FileControl(descriptor, Libc.AddSeals, (nint)(int)seals) != 0)
            {
                reason = $"F_ADD_SEALS failed with errno {Marshal.GetLastPInvokeError()}";
                Libc.Close(descriptor);
                return false;
            }

            fileDescriptor = descriptor;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            reason = $"cannot fill the inherited policy: {exception.Message}";
            Libc.Close(descriptor);
            return false;
        }
    }

    public static bool TryRead(int fileDescriptor, out ScriptsPolicy? policy, out string reason)
    {
        policy = null;
        reason = string.Empty;
        try
        {
            using var stream = new FileStream(new SafeFileHandle((nint)fileDescriptor, ownsHandle: true), FileAccess.Read, 4096);
            stream.Seek(0, SeekOrigin.Begin);
            if (stream.Length > ScriptsPolicy.MaximumPolicyBytes + 1024)
            {
                reason = $"the inherited policy exceeds {ScriptsPolicy.MaximumPolicyBytes} bytes";
                return false;
            }

            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            var data = buffer.ToArray();
            var newline = Array.IndexOf(data, (byte)'\n');
            if (newline < 0)
            {
                reason = "the inherited policy has no digest header";
                return false;
            }

            var header = Encoding.ASCII.GetString(data, 0, newline).Split(' ');
            if (header.Length != 2 || header[0] != HeaderName)
            {
                reason = "the inherited policy header is not recognized";
                return false;
            }

            var payload = data.AsSpan(newline + 1);
            if (payload.Length > ScriptsPolicy.MaximumPolicyBytes)
            {
                reason = $"the inherited policy exceeds {ScriptsPolicy.MaximumPolicyBytes} bytes";
                return false;
            }

            var digest = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
            if (!string.Equals(header[1], digest, StringComparison.Ordinal))
            {
                reason = "the inherited policy digest does not match the payload";
                return false;
            }

            policy = ScriptsPolicy.FromTransport(payload, out reason);
            return policy is not null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            reason = $"cannot read the inherited policy: {exception.Message}";
            return false;
        }
    }
}
