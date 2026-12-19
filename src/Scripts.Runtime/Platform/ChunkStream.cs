// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace Scripts.Runtime.Platform;

internal delegate bool ByteChunkVisitor(ReadOnlySpan<byte> chunk);

internal static class ChunkStream
{
    public const int MaximumChunkBytes = 1_048_576;

    public static void ForEachChunk(string filePath, int chunkSize, ByteChunkVisitor visit, Action checkInterrupted)
    {
        if (chunkSize < 1 || chunkSize > MaximumChunkBytes)
        {
            throw new IoFailureException(
                IoErrorKinds.InvalidArgument,
                filePath,
                $"chunk_size must be between 1 and {MaximumChunkBytes}");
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

            var buffer = new byte[chunkSize];
            while (true)
            {
                checkInterrupted();
                var bytesRead = Libc.Read(fileDescriptor, buffer, (nuint)buffer.Length);
                if (bytesRead < 0)
                {
                    var errno = Marshal.GetLastPInvokeError();
                    if (errno == Errno.Interrupted)
                    {
                        checkInterrupted();
                        continue;
                    }

                    throw IoFailureException.FromErrno(errno, filePath);
                }

                if (bytesRead == 0)
                {
                    return;
                }

                if (!visit(buffer.AsSpan(0, (int)bytesRead)))
                {
                    return;
                }
            }
        }
        finally
        {
            Libc.Close(fileDescriptor);
        }
    }
}
