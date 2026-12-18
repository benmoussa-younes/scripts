// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;

namespace Scripts.Runtime.Platform;

/// <summary>
/// The private request/status frame between the sandbox broker thread and its per-child launcher.
/// The launcher reads one request from the socket before it creates the namespace; a one-byte
/// ready/error status follows after the target is spawned. The frame is bounded and never parsed as
/// code.
/// </summary>
internal static class SandboxProtocol
{
    public const int ChildRequestFileDescriptor = 5;
    public const int ChildImageFileDescriptor = 6;
    public const int MaximumFrameBytes = 4 * 1024 * 1024;
    private const byte Version = 1;
    private const byte ApplyPolicyFlag = 1;
    private const byte HasRunCgroupFlag = 2;

    internal sealed record LaunchRequest(
        string ResolvedPath,
        IReadOnlyList<string> Arguments,
        byte[] EnvironmentBlock,
        bool ApplyPolicy,
        bool HasRunCgroup);

    public static bool TryWriteRequest(int fileDescriptor, LaunchRequest request, out string reason)
    {
        reason = string.Empty;
        try
        {
            using var buffer = new MemoryStream();
            using (var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true))
            {
                writer.Write(Version);
                writer.Write((byte)((request.ApplyPolicy ? ApplyPolicyFlag : 0) | (request.HasRunCgroup ? HasRunCgroupFlag : 0)));
                writer.Write(request.ResolvedPath);
                writer.Write(request.Arguments.Count);
                foreach (var argument in request.Arguments)
                {
                    writer.Write(argument);
                }

                writer.Write(request.EnvironmentBlock.Length);
                writer.Write(request.EnvironmentBlock);
            }

            return TryWriteFrame(fileDescriptor, buffer.ToArray(), out reason);
        }
        catch (Exception exception) when (exception is IOException or NotSupportedException or ObjectDisposedException)
        {
            reason = $"cannot encode the sandbox request: {exception.Message}";
            return false;
        }
    }

    public static bool TryReadRequest(int fileDescriptor, out LaunchRequest? request, out string reason)
    {
        request = null;
        if (!TryReadFrame(fileDescriptor, out var payload, out reason))
        {
            return false;
        }

        try
        {
            using var buffer = new MemoryStream(payload, writable: false);
            using var reader = new BinaryReader(buffer, Encoding.UTF8, leaveOpen: true);
            if (reader.ReadByte() != Version)
            {
                reason = "the sandbox request version is not supported";
                return false;
            }

            var flags = reader.ReadByte();
            var resolvedPath = reader.ReadString();
            var argumentCount = reader.ReadInt32();
            if (argumentCount < 0 || argumentCount > 4096)
            {
                reason = "the sandbox request argument count is out of bounds";
                return false;
            }

            var arguments = new List<string>(argumentCount);
            for (var index = 0; index < argumentCount; index++)
            {
                arguments.Add(reader.ReadString());
            }

            var environmentLength = reader.ReadInt32();
            if (environmentLength < 0 || environmentLength > MaximumFrameBytes)
            {
                reason = "the sandbox request environment is out of bounds";
                return false;
            }

            var environment = reader.ReadBytes(environmentLength);
            if (environment.Length != environmentLength || buffer.Position != buffer.Length)
            {
                reason = "the sandbox request is truncated";
                return false;
            }

            request = new LaunchRequest(
                resolvedPath,
                arguments,
                environment,
                (flags & ApplyPolicyFlag) != 0,
                (flags & HasRunCgroupFlag) != 0);
            return true;
        }
        catch (Exception exception) when (exception is IOException or FormatException or ArgumentException)
        {
            reason = $"cannot decode the sandbox request: {exception.Message}";
            return false;
        }
    }

    public static bool TryWriteStatus(int fileDescriptor, bool ready, string reasonText, int targetHostPid)
    {
        try
        {
            using var buffer = new MemoryStream();
            using (var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true))
            {
                writer.Write(ready);
                writer.Write(reasonText);
                writer.Write(targetHostPid);
            }

            return TryWriteFrame(fileDescriptor, buffer.ToArray(), out _);
        }
        catch (Exception exception) when (exception is IOException or NotSupportedException or ObjectDisposedException)
        {
            return false;
        }
    }

    public static bool TryReadStatus(int fileDescriptor, out bool ready, out string reason, out int targetHostPid)
    {
        ready = false;
        reason = string.Empty;
        targetHostPid = -1;
        if (!TryReadFrame(fileDescriptor, out var payload, out reason))
        {
            return false;
        }

        try
        {
            using var buffer = new MemoryStream(payload, writable: false);
            using var reader = new BinaryReader(buffer, Encoding.UTF8, leaveOpen: true);
            ready = reader.ReadBoolean();
            reason = reader.ReadString();
            targetHostPid = reader.ReadInt32();
            return true;
        }
        catch (Exception exception) when (exception is IOException or FormatException or ArgumentException)
        {
            reason = $"cannot decode the sandbox status: {exception.Message}";
            return false;
        }
    }

    private static bool TryWriteFrame(int fileDescriptor, byte[] payload, out string reason)
    {
        reason = string.Empty;
        if (payload.Length > MaximumFrameBytes)
        {
            reason = "the sandbox frame is too large";
            return false;
        }

        var frame = new byte[payload.Length + 4];
        BitConverter.TryWriteBytes(frame.AsSpan(0, 4), payload.Length);
        payload.CopyTo(frame, 4);
        var written = 0;
        while (written < frame.Length)
        {
            var count = Libc.Write(fileDescriptor, frame.AsSpan(written), (nuint)(frame.Length - written));
            if (count < 0)
            {
                var errno = System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
                if (errno == Errno.Interrupted)
                {
                    continue;
                }

                reason = $"cannot write the sandbox frame (errno {errno})";
                return false;
            }

            if (count == 0)
            {
                reason = "the sandbox frame write made no progress";
                return false;
            }

            written += (int)count;
        }

        return true;
    }

    private static bool TryReadFrame(int fileDescriptor, out byte[] payload, out string reason)
    {
        payload = [];
        reason = string.Empty;
        var header = new byte[4];
        if (!TryReadExactly(fileDescriptor, header, out reason))
        {
            return false;
        }

        var length = BitConverter.ToInt32(header, 0);
        if (length < 0 || length > MaximumFrameBytes)
        {
            reason = "the sandbox frame length is out of bounds";
            return false;
        }

        payload = new byte[length];
        return TryReadExactly(fileDescriptor, payload, out reason);
    }

    private static bool TryReadExactly(int fileDescriptor, byte[] buffer, out string reason)
    {
        reason = string.Empty;
        var read = 0;
        while (read < buffer.Length)
        {
            var count = Libc.Read(fileDescriptor, buffer.AsSpan(read), (nuint)(buffer.Length - read));
            if (count < 0)
            {
                var errno = System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
                if (errno == Errno.Interrupted)
                {
                    continue;
                }

                reason = $"cannot read the sandbox frame (errno {errno})";
                return false;
            }

            if (count == 0)
            {
                reason = "the sandbox frame ended early";
                return false;
            }

            read += (int)count;
        }

        return true;
    }
}
