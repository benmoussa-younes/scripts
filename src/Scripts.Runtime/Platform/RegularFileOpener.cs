// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace Scripts.Runtime.Platform;

internal enum RegularFileFault
{
    None,
    Directory,
    SymbolicLink,
    NotRegular,
    Errno,
}

internal readonly record struct RegularFileOpenResult(int Descriptor, RegularFileFault Fault, int Errno, NativeFileStatus Status)
{
    public bool IsOpened => Fault == RegularFileFault.None;

    public static RegularFileOpenResult Opened(int descriptor, NativeFileStatus status) => new(descriptor, RegularFileFault.None, 0, status);

    public static RegularFileOpenResult Of(RegularFileFault fault) => new(-1, fault, 0, default);

    public static RegularFileOpenResult Failed(int errno) => new(-1, RegularFileFault.Errno, errno, default);
}

internal static class RegularFileOpener
{
    public static IoFailureException ToReadFailure(RegularFileOpenResult opened, string filePath) =>
        opened.Fault switch
        {
            RegularFileFault.Directory => IoFailureException.FromErrno(Errno.IsADirectory, filePath),
            RegularFileFault.SymbolicLink => IoFailureException.InvalidPath(filePath, "the final component is a symbolic link"),
            RegularFileFault.NotRegular => IoFailureException.NotARegularFile(filePath),
            _ => IoFailureException.FromErrno(opened.Errno, filePath),
        };

    public static RegularFileOpenResult OpenReadable(ReadOnlySpan<byte> nativePath, Action checkInterrupted) =>
        OpenReadable(nativePath, nativePath, followLinks: true, checkInterrupted, preview: true);

    public static RegularFileOpenResult OpenReadableDirect(ReadOnlySpan<byte> nativePath, Action checkInterrupted) =>
        OpenReadable(nativePath, nativePath, followLinks: true, checkInterrupted, preview: false);

    public static RegularFileOpenResult OpenReadableNoFollow(
        ReadOnlySpan<byte> nativePath,
        ReadOnlySpan<byte> previewPath,
        Action checkInterrupted) =>
        OpenReadable(nativePath, previewPath, followLinks: false, checkInterrupted, preview: true);

    private static RegularFileOpenResult OpenReadable(
        ReadOnlySpan<byte> nativePath,
        ReadOnlySpan<byte> previewPath,
        bool followLinks,
        Action checkInterrupted,
        bool preview)
    {
        if (preview && Preview(previewPath, followLinks, checkInterrupted) is { } previewFault)
        {
            return previewFault;
        }

        var openFlags = Libc.OpenReadOnly | Libc.OpenNonBlock | Libc.OpenNoCtty | Libc.OpenCloseOnExec;
        if (!followLinks)
        {
            openFlags |= Libc.OpenNoFollow;
        }

        while (true)
        {
            checkInterrupted();
            var fileDescriptor = Libc.Open(nativePath, openFlags, 0);
            if (fileDescriptor >= 0)
            {


                RegularFileOpenResult verified;
                try
                {
                    verified = VerifyDescriptor(fileDescriptor, checkInterrupted);
                }
                catch
                {
                    _ = Libc.Close(fileDescriptor);
                    throw;
                }

                if (!verified.IsOpened)
                {
                    _ = Libc.Close(fileDescriptor);
                }

                return verified;
            }

            var errno = Marshal.GetLastPInvokeError();
            if (errno == Errno.Interrupted)
            {
                continue;
            }

            return ClassifyOpenFailure(nativePath, errno, followLinks, checkInterrupted);
        }
    }

    public static RegularFileOpenResult VerifyDescriptor(int fileDescriptor, Action checkInterrupted)
    {
        while (true)
        {
            checkInterrupted();
            var errno = NativeFileSystem.TryGetStatusFromDescriptor(fileDescriptor, out var status);
            if (errno == Errno.Interrupted)
            {
                continue;
            }

            if (errno != 0)
            {
                return RegularFileOpenResult.Failed(errno);
            }

            if (status.IsDirectory)
            {
                return RegularFileOpenResult.Of(RegularFileFault.Directory);
            }


            if (status.IsSymbolicLink)
            {
                return RegularFileOpenResult.Of(RegularFileFault.SymbolicLink);
            }

            if (!status.IsRegularFile)
            {
                return RegularFileOpenResult.Of(RegularFileFault.NotRegular);
            }

            return RegularFileOpenResult.Opened(fileDescriptor, status);
        }
    }

    private static RegularFileOpenResult? Preview(
        ReadOnlySpan<byte> nativePath,
        bool followLinks,
        Action checkInterrupted)
    {
        var previewFlags = Libc.OpenPath | Libc.OpenCloseOnExec | (followLinks ? 0 : Libc.OpenNoFollow);
        while (true)
        {
            checkInterrupted();
            var pathDescriptor = Libc.Open(nativePath, previewFlags, 0);
            if (pathDescriptor < 0)
            {
                var errno = Marshal.GetLastPInvokeError();
                if (errno == Errno.Interrupted)
                {
                    continue;
                }

                return ClassifyOpenFailure(nativePath, errno, followLinks, checkInterrupted);
            }

            try
            {
                var status = VerifyDescriptor(pathDescriptor, checkInterrupted);
                return status.IsOpened ? null : status;
            }
            finally
            {
                _ = Libc.Close(pathDescriptor);
            }
        }
    }

    private static RegularFileOpenResult ClassifyOpenFailure(
        ReadOnlySpan<byte> nativePath,
        int openErrno,
        bool followLinks,
        Action checkInterrupted)
    {
        if (openErrno == Errno.TooManyLinks)
        {
            return RegularFileOpenResult.Failed(openErrno);
        }

        while (true)
        {
            checkInterrupted();
            var statusErrno = NativeFileSystem.TryGetStatus(nativePath, followLinks, out var status);
            if (statusErrno == Errno.Interrupted)
            {
                continue;
            }

            if (statusErrno != 0)
            {
                return RegularFileOpenResult.Failed(statusErrno);
            }

            if (status.IsDirectory)
            {
                return RegularFileOpenResult.Of(RegularFileFault.Directory);
            }

            if (status.IsSymbolicLink)
            {
                return RegularFileOpenResult.Of(RegularFileFault.SymbolicLink);
            }

            if (!status.IsRegularFile)
            {
                return RegularFileOpenResult.Of(RegularFileFault.NotRegular);
            }

            return RegularFileOpenResult.Failed(openErrno);
        }
    }
}
