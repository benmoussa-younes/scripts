// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace Scripts.Runtime.Platform;

internal delegate bool ByteLineVisitor(ReadOnlySpan<byte> line);

internal static class LineStream
{
    private const int ReadChunkBytes = 64 * 1024;

    private const int MaximumLineBytes = SystemLimits.MaximumUnits;

    private const int RetainedLineCapacity = 1024 * 1024;

    public static void ForEachLine(string filePath, Func<string, bool> visit, Action checkInterrupted) =>
        ForEachLine(filePath, MaximumLineBytes, visit, checkInterrupted);

    public static void ForEachLine(string filePath, int maximumLineBytes, Func<string, bool> visit, Action checkInterrupted)
    {
        if (maximumLineBytes < 1 || maximumLineBytes > MaximumLineBytes)
        {
            throw new IoFailureException(
                IoErrorKinds.InvalidArgument,
                filePath,
                $"maximum_line_bytes must be between 1 and {MaximumLineBytes}");
        }

        var opened = RegularFileOpener.OpenReadable(NativeFileSystem.ToNativePath(filePath), checkInterrupted);
        if (!opened.IsOpened)
        {
            throw RegularFileOpener.ToReadFailure(opened, filePath);
        }

        var fileDescriptor = opened.Descriptor;
        try
        {
            ForEachLine(fileDescriptor, filePath, maximumLineBytes, visit, checkInterrupted);
        }
        finally
        {
            Libc.Close(fileDescriptor);
        }
    }

    public static void ForEachLineBytes(string filePath, int maximumLineBytes, ByteLineVisitor visit, Action checkInterrupted)
    {
        if (maximumLineBytes < 1 || maximumLineBytes > MaximumLineBytes)
        {
            throw new IoFailureException(
                IoErrorKinds.InvalidArgument,
                filePath,
                $"maximum_line_bytes must be between 1 and {MaximumLineBytes}");
        }

        var opened = RegularFileOpener.OpenReadable(NativeFileSystem.ToNativePath(filePath), checkInterrupted);
        if (!opened.IsOpened)
        {
            throw RegularFileOpener.ToReadFailure(opened, filePath);
        }

        var fileDescriptor = opened.Descriptor;
        try
        {
            var verified = RegularFileOpener.VerifyDescriptor(fileDescriptor, checkInterrupted);
            if (!verified.IsOpened)
            {
                throw RegularFileOpener.ToReadFailure(verified, filePath);
            }

            ForEachLineBytes(new DescriptorStream(fileDescriptor, filePath, checkInterrupted), filePath, maximumLineBytes, visit, checkInterrupted);
        }
        finally
        {
            Libc.Close(fileDescriptor);
        }
    }

    internal static void ForEachLine(int fileDescriptor, string filePath, Func<string, bool> visit, Action checkInterrupted) =>
        ForEachLine(fileDescriptor, filePath, MaximumLineBytes, visit, checkInterrupted);

    internal static void ForEachLine(int fileDescriptor, string filePath, int maximumLineBytes, Func<string, bool> visit, Action checkInterrupted)
    {
        var verified = RegularFileOpener.VerifyDescriptor(fileDescriptor, checkInterrupted);
        if (!verified.IsOpened)
        {
            throw RegularFileOpener.ToReadFailure(verified, filePath);
        }

        ForEachLine(new DescriptorStream(fileDescriptor, filePath, checkInterrupted), filePath, maximumLineBytes, visit, checkInterrupted);
    }

    internal static void ForEachLine(Stream source, string filePath, Func<string, bool> visit, Action checkInterrupted) =>
        ForEachLine(source, filePath, MaximumLineBytes, visit, checkInterrupted);

    internal static void ForEachLine(Stream source, string filePath, int maximumLineBytes, Func<string, bool> visit, Action checkInterrupted)
    {
        var buffer = new byte[ReadChunkBytes];
        using var line = new MemoryStream();
        while (true)
        {
            checkInterrupted();
            var bytesRead = source.Read(buffer, 0, buffer.Length);
            if (bytesRead == 0)
            {
                if (line.Length > 0)
                {
                    checkInterrupted();
                    visit(DecodeLine(line, terminated: false, filePath, maximumLineBytes));
                }

                return;
            }

            var remaining = buffer.AsSpan(0, bytesRead);
            while (remaining.Length > 0)
            {
                var newline = remaining.IndexOf((byte)'\n');
                if (newline < 0)
                {
                    AppendLine(line, remaining, filePath, maximumLineBytes);
                    break;
                }

                AppendLine(line, remaining[..newline], filePath, maximumLineBytes);
                checkInterrupted();
                if (!visit(DecodeLine(line, terminated: true, filePath, maximumLineBytes)))
                {
                    return;
                }

                line.SetLength(0);
                if (line.Capacity > RetainedLineCapacity)
                {
                    line.Capacity = RetainedLineCapacity;
                }

                remaining = remaining[(newline + 1)..];
            }
        }
    }

    private static void ForEachLineBytes(
        Stream source,
        string filePath,
        int maximumLineBytes,
        ByteLineVisitor visit,
        Action checkInterrupted)
    {
        var buffer = new byte[ReadChunkBytes];
        using var line = new MemoryStream();
        while (true)
        {
            checkInterrupted();
            var bytesRead = source.Read(buffer, 0, buffer.Length);
            if (bytesRead == 0)
            {
                if (line.Length > 0)
                {
                    checkInterrupted();
                    visit(TrimTerminatedLine(line, terminated: false, filePath, maximumLineBytes));
                }

                return;
            }

            var remaining = buffer.AsSpan(0, bytesRead);
            while (remaining.Length > 0)
            {
                var newline = remaining.IndexOf((byte)'\n');
                if (newline < 0)
                {
                    AppendLine(line, remaining, filePath, maximumLineBytes);
                    break;
                }

                AppendLine(line, remaining[..newline], filePath, maximumLineBytes);
                checkInterrupted();
                if (!visit(TrimTerminatedLine(line, terminated: true, filePath, maximumLineBytes)))
                {
                    return;
                }

                line.SetLength(0);
                if (line.Capacity > RetainedLineCapacity)
                {
                    line.Capacity = RetainedLineCapacity;
                }

                remaining = remaining[(newline + 1)..];
            }
        }
    }

    private static void AppendLine(MemoryStream line, ReadOnlySpan<byte> bytes, string filePath, int maximumLineBytes)
    {
        if (line.Length + bytes.Length > (long)maximumLineBytes + 1)
        {
            throw new IoFailureException(IoErrorKinds.TooLarge, filePath, $"line too large (maximum {maximumLineBytes} bytes)");
        }

        line.Write(bytes);
    }

    private static ReadOnlySpan<byte> TrimTerminatedLine(MemoryStream line, bool terminated, string filePath, int maximumLineBytes)
    {
        var bytes = line.GetBuffer().AsSpan(0, (int)line.Length);
        if (terminated && bytes.Length > 0 && bytes[^1] == (byte)'\r')
        {
            bytes = bytes[..^1];
        }

        if (bytes.Length > maximumLineBytes)
        {
            throw new IoFailureException(IoErrorKinds.TooLarge, filePath, $"line too large (maximum {maximumLineBytes} bytes)");
        }

        return bytes;
    }

    private static string DecodeLine(MemoryStream line, bool terminated, string filePath, int maximumLineBytes)
    {
        var bytes = TrimTerminatedLine(line, terminated, filePath, maximumLineBytes);
        return NativeText.TryDecodeStrict(bytes, out var text)
            ? text
            : throw new IoFailureException(IoErrorKinds.InvalidEncoding, filePath, "the content is not valid UTF-8 text");
    }

    private sealed class DescriptorStream(int fileDescriptor, string filePath, Action checkInterrupted) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            while (true)
            {
                var bytesRead = Libc.Read(fileDescriptor, buffer.AsSpan(offset, count), (nuint)count);
                if (bytesRead >= 0)
                {
                    return (int)bytesRead;
                }

                var errno = Marshal.GetLastPInvokeError();
                if (errno == Errno.Interrupted)
                {

                    checkInterrupted();
                    continue;
                }

                throw IoFailureException.FromErrno(errno, filePath);
            }
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
