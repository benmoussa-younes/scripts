// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;

namespace Scripts.Runtime.Platform;

/// <summary>
/// Reads the two facts a launch guard needs from a program file: whether it is a shebang script
/// and, for an ELF, its <c>PT_INTERP</c> interpreter. The calls never throw: an unreadable file is
/// left to the exec, which reports its own errno.
/// </summary>
internal static class ProcessFileProbe
{
    internal const string RunningImagePath = "/proc/self/exe";

    public static bool TryReadShebang(string path, out string line)
    {
        line = string.Empty;
        try
        {
            using var stream = File.OpenRead(path);
            var head = new byte[2];
            if (stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) != head.Length
                || head[0] != (byte)'#' || head[1] != (byte)'!')
            {
                return false;
            }

            stream.Position = 0;
            var bytes = new List<byte>();
            var one = new byte[1];
            while (bytes.Count < 4096)
            {
                if (stream.Read(one, 0, 1) == 0 || one[0] == (byte)'\n')
                {
                    break;
                }

                bytes.Add(one[0]);
            }

            line = Encoding.UTF8.GetString([.. bytes]).TrimEnd('\r');
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    public static string? ReadElfInterpreter(string path)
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

                return Encoding.UTF8.GetString(interpreterBytes).TrimEnd('\0');
            }

            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
