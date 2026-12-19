// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Scripts.Runtime.Signals;

namespace Scripts.Runtime.Platform;

internal delegate int StandardInputRead(byte[] buffer, int offset, int count);

internal sealed class StandardInputReader
{
    private const int ChunkBytes = 4096;

    private const int MaximumBytes = SystemLimits.MaximumUnits;

    private readonly StandardInputRead read;
    private readonly InterruptionMonitor? interruption;




    private readonly object gate = new();


    private byte[] pending = [];
    private int pendingOffset;

    public StandardInputReader()
        : this(null, null)
    {
    }

    internal StandardInputReader(InterruptionMonitor interruption)
        : this(interruption, null)
    {
    }

    internal StandardInputReader(StandardInputRead read)
        : this(null, read)
    {
    }

    private StandardInputReader(InterruptionMonitor? interruption, StandardInputRead? read)
    {
        this.interruption = interruption;
        this.read = read ?? ReadFromDescriptor;
    }

    public string ReadToEnd()
    {
        lock (gate)
        {
            return ReadToEndCore();
        }
    }

    private string ReadToEndCore()
    {
        var content = new MemoryStream();
        Append(content, pending.AsSpan(pendingOffset));
        var previousPending = pending;
        pending = [];
        pendingOffset = 0;
        if (previousPending.Length > 0)
        {
            CryptographicOperations.ZeroMemory(previousPending);
        }

        var chunk = new byte[ChunkBytes];
        try
        {
            while (true)
            {
                var bytesRead = read(chunk, 0, chunk.Length);
                if (bytesRead == 0)
                {
                    break;
                }

                Append(content, chunk.AsSpan(0, bytesRead));
            }

            return Decode(content.GetBuffer().AsSpan(0, (int)content.Length));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(chunk);
        }
    }

    public byte[] ReadToEndBytes(int maximumBytes)
    {
        lock (gate)
        {
            return ReadToEndBytesCore(maximumBytes);
        }
    }

    private byte[] ReadToEndBytesCore(int maximumBytes)
    {
        var content = new byte[maximumBytes + 1];
        try
        {
            var length = 0;
            var remainder = pending.AsSpan(pendingOffset);
            var previousPending = pending;
            pending = [];
            pendingOffset = 0;
            if (remainder.Length > maximumBytes)
            {
                if (previousPending.Length > 0)
                {
                    CryptographicOperations.ZeroMemory(previousPending);
                }

                throw RawTooLarge(maximumBytes);
            }

            remainder.CopyTo(content);
            length = remainder.Length;
            if (previousPending.Length > 0)
            {
                CryptographicOperations.ZeroMemory(previousPending);
            }

            var chunk = new byte[ChunkBytes];
            try
            {
                while (true)
                {
                    var bytesRead = read(chunk, 0, chunk.Length);
                    if (bytesRead == 0)
                    {
                        return content.AsSpan(0, length).ToArray();
                    }

                    if (length + bytesRead > maximumBytes)
                    {
                        throw RawTooLarge(maximumBytes);
                    }

                    chunk.AsSpan(0, bytesRead).CopyTo(content.AsSpan(length));
                    length += bytesRead;
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(chunk);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(content);
        }
    }

    private static IoFailureException RawTooLarge(int maximumBytes) =>
        new(IoErrorKinds.TooLarge, string.Empty, $"the standard input exceeds {maximumBytes} bytes");

    public string ReadLine()
    {
        lock (gate)
        {
            return ReadLineCore();
        }
    }

    private string ReadLineCore()
    {
        var line = new MemoryStream();
        while (true)
        {
            var remaining = pending.AsSpan(pendingOffset);
            var newline = remaining.IndexOf((byte)'\n');
            if (newline >= 0)
            {
                Append(line, remaining[..newline]);
                pendingOffset += newline + 1;
                return DecodeLine(line, terminated: true);
            }

            Append(line, remaining);
            var previousPending = pending;
            pending = [];
            pendingOffset = 0;
            if (previousPending.Length > 0)
            {
                CryptographicOperations.ZeroMemory(previousPending);
            }

            var chunk = new byte[ChunkBytes];
            var bytesRead = read(chunk, 0, chunk.Length);
            if (bytesRead == 0)
            {
                if (line.Length == 0)
                {
                    throw EndOfFile();
                }

                return DecodeLine(line, terminated: false);
            }

            pending = chunk[..bytesRead];
            CryptographicOperations.ZeroMemory(chunk);
            pendingOffset = 0;
        }
    }

    private int ReadFromDescriptor(byte[] buffer, int offset, int count)
    {
        while (true)
        {
            if (interruption is not null)
            {



                interruption.ThrowIfInterrupted();
                var ready = PollStandardInput();
                if (ready == PollInvalidDescriptor)
                {

                    return 0;
                }

                if (ready == 0)
                {
                    continue;
                }

                if (ready < 0)
                {
                    var pollError = Marshal.GetLastPInvokeError();
                    if (pollError == Errno.Interrupted)
                    {
                        continue;
                    }

                    if (pollError == Errno.BadFileDescriptor)
                    {
                        return 0;
                    }

                    throw IoFailureException.FromErrno(pollError, string.Empty);
                }

                interruption.ThrowIfInterrupted();
            }

            var bytesRead = Libc.Read(Libc.StandardInput, buffer.AsSpan(offset, count), (nuint)count);
            if (bytesRead >= 0)
            {
                return (int)bytesRead;
            }

            var errno = Marshal.GetLastPInvokeError();
            if (errno == Errno.Interrupted)
            {
                continue;
            }


            if (errno == Errno.BadFileDescriptor)
            {
                return 0;
            }



            if (errno == Errno.IsADirectory)
            {
                throw new IoFailureException(IoErrorKinds.Other, string.Empty, "standard input is a directory");
            }

            throw IoFailureException.FromErrno(errno, string.Empty);
        }
    }

    private const int PollInvalidDescriptor = -2;

    private static int PollStandardInput()
    {
        Span<PollFileDescriptor> descriptors = stackalloc PollFileDescriptor[1];
        descriptors[0] = new PollFileDescriptor
        {
            FileDescriptor = Libc.StandardInput,
            Events = Libc.PollInput,
        };
        var ready = Libc.Poll(descriptors, 1, 100);
        if (ready > 0 && (descriptors[0].ReturnedEvents & Libc.PollInvalid) != 0)
        {
            return PollInvalidDescriptor;
        }

        return ready;
    }

    private static void Append(MemoryStream content, ReadOnlySpan<byte> bytes)
    {
        if (content.Length + bytes.Length > MaximumBytes)
        {
            throw TooLarge();
        }

        content.Write(bytes);
    }

    private static string DecodeLine(MemoryStream line, bool terminated)
    {
        var length = (int)line.Length;
        var buffer = line.GetBuffer();

        if (terminated && length > 0 && buffer[length - 1] == '\r')
        {
            length--;
        }

        return Decode(buffer.AsSpan(0, length));
    }

    private static string Decode(ReadOnlySpan<byte> bytes) =>
        NativeText.TryDecodeStrict(bytes, out var text)
            ? text
            : throw new IoFailureException(
                IoErrorKinds.InvalidEncoding,
                string.Empty,
                "the standard input is not valid UTF-8 text");

    private static IoFailureException TooLarge() =>
        new(IoErrorKinds.TooLarge, string.Empty, $"the standard input exceeds {MaximumBytes} bytes");

    private static IoFailureException EndOfFile() =>
        new(IoErrorKinds.EndOfFile, string.Empty, "end of standard input");
}
