// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Scripts.Runtime.Platform;

internal static class FileContentOperations
{
    private const long MaximumReadableFileBytes = SystemLimits.MaximumUnits;
    private const int CopyChunkBytes = 64 * 1024;
    private const uint DefaultCreationMode = 0x1B6;
    private const string AtomicTemporaryPrefix = ".scs-tmp-";
    private const int AtomicTemporaryNameAttempts = 128;
    public const int MaximumSecretFileBytes = 1_048_576;


    private const uint PermissionBitsMask = 0x1FF;

    public static string Sha256File(string filePath, Action checkInterrupted) =>
        HashFile(filePath, HashAlgorithmName.SHA256, checkInterrupted);

    public static string HashFile(string filePath, HashAlgorithmName algorithm, Action checkInterrupted)
    {
        var opened = RegularFileOpener.OpenReadable(NativeFileSystem.ToNativePath(filePath), checkInterrupted);
        if (!opened.IsOpened)
        {
            throw RegularFileOpener.ToReadFailure(opened, filePath);
        }

        var fileDescriptor = opened.Descriptor;
        try
        {
            using var digest = IncrementalHash.CreateHash(algorithm);
            var buffer = new byte[CopyChunkBytes];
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
                    break;
                }

                digest.AppendData(buffer, 0, (int)bytesRead);
            }

            return Convert.ToHexStringLower(digest.GetHashAndReset());
        }
        finally
        {
            Libc.Close(fileDescriptor);
        }
    }

    public static string ReadFile(string filePath, Action checkInterrupted)
    {
        var opened = OpenReadableBounded(filePath, MaximumReadableFileBytes, checkInterrupted);
        var fileDescriptor = opened.Descriptor;
        try
        {
            var statusError = NativeFileSystem.TryGetStatusFromDescriptor(fileDescriptor, out var status);
            if (statusError != 0)
            {
                throw IoFailureException.FromErrno(statusError, filePath);
            }

            if (status.SizeBytes > MaximumReadableFileBytes)
            {
                throw TooLarge(filePath);
            }

            return ReadDescriptorContent(fileDescriptor, filePath, status.SizeBytes, checkInterrupted);
        }
        finally
        {
            Libc.Close(fileDescriptor);
        }
    }

    public static byte[] ReadBytes(string filePath, Action checkInterrupted)
    {
        var opened = OpenReadableBounded(filePath, MaximumReadableFileBytes, checkInterrupted);
        var fileDescriptor = opened.Descriptor;
        try
        {
            var statusError = NativeFileSystem.TryGetStatusFromDescriptor(fileDescriptor, out var status);
            if (statusError != 0)
            {
                throw IoFailureException.FromErrno(statusError, filePath);
            }

            if (status.SizeBytes > MaximumReadableFileBytes)
            {
                throw TooLarge(filePath);
            }

            return ReadDescriptorBytes(fileDescriptor, filePath, status.SizeBytes, checkInterrupted);
        }
        finally
        {
            Libc.Close(fileDescriptor);
        }
    }

    private static RegularFileOpenResult OpenReadableBounded(string filePath, long maximumBytes, Action checkInterrupted)
    {
        var nativePath = NativeFileSystem.ToNativePath(filePath);
        var statusError = NativeFileSystem.TryGetStatus(nativePath, true, out var status);
        if (statusError != 0)
        {
            throw IoFailureException.FromErrno(statusError, filePath);
        }

        if (status.IsDirectory)
        {
            throw IoFailureException.FromErrno(Errno.IsADirectory, filePath);
        }

        if (!status.IsRegularFile)
        {
            throw IoFailureException.NotARegularFile(filePath);
        }

        if (status.SizeBytes > maximumBytes)
        {
            throw maximumBytes == MaximumReadableFileBytes ? TooLarge(filePath) : BoundedTooLarge(filePath, maximumBytes);
        }

        var opened = RegularFileOpener.OpenReadable(nativePath, checkInterrupted);
        if (!opened.IsOpened)
        {
            throw RegularFileOpener.ToReadFailure(opened, filePath);
        }

        return opened;
    }

    public static string ReadFileNoFollow(string filePath, Action checkInterrupted)
    {



        var nativePath = NativeFileSystem.ToNativePath(filePath);
        var previewPath = NativeText.ToNullTerminated(PathText.TrimTrailingSlashes(filePath));
        var opened = RegularFileOpener.OpenReadableNoFollow(nativePath, previewPath, checkInterrupted);
        if (!opened.IsOpened)
        {
            throw RegularFileOpener.ToReadFailure(opened, filePath);
        }

        try
        {
            var statusError = NativeFileSystem.TryGetStatusFromDescriptor(opened.Descriptor, out var status);
            if (statusError != 0)
            {
                throw IoFailureException.FromErrno(statusError, filePath);
            }

            if (status.SizeBytes > MaximumReadableFileBytes)
            {
                throw TooLarge(filePath);
            }

            return ReadDescriptorContent(opened.Descriptor, filePath, status.SizeBytes, checkInterrupted);
        }
        finally
        {
            Libc.Close(opened.Descriptor);
        }
    }

    private static string ReadDescriptorContent(int fileDescriptor, string filePath, long sizeBytes, Action checkInterrupted)
    {
        var content = ReadDescriptorBytes(fileDescriptor, filePath, sizeBytes, checkInterrupted);
        return NativeText.TryDecodeStrict(content, out var text)
            ? text
            : throw new IoFailureException(IoErrorKinds.InvalidEncoding, filePath, "the content is not valid UTF-8 text");
    }

    private static byte[] ReadDescriptorBytes(int fileDescriptor, string filePath, long sizeBytes, Action checkInterrupted)
    {
        if (sizeBytes > MaximumReadableFileBytes)
        {
            throw TooLarge(filePath);
        }

        var content = new byte[(int)Math.Max(Math.Min(sizeBytes + 1, MaximumReadableFileBytes + 1), 4096)];
        var contentLength = 0;
        while (true)
        {
            checkInterrupted();
            if (contentLength == content.Length)
            {
                if (contentLength > MaximumReadableFileBytes)
                {
                    throw TooLarge(filePath);
                }

                var nextLength = Math.Min((long)content.Length * 2, MaximumReadableFileBytes + 1);
                if (nextLength <= content.Length)
                {
                    throw TooLarge(filePath);
                }

                Array.Resize(ref content, (int)nextLength);
            }

            var bytesRead = Libc.Read(fileDescriptor, content.AsSpan(contentLength), (nuint)(content.Length - contentLength));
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
                break;
            }

            contentLength += (int)bytesRead;
        }

        if (contentLength > MaximumReadableFileBytes)
        {
            throw TooLarge(filePath);
        }

        if (contentLength != content.Length)
        {
            Array.Resize(ref content, contentLength);
        }

        return content;
    }

    public static string ReadFileBounded(string filePath, long maximumBytes, Action checkInterrupted)
    {
        if (maximumBytes < 0)
        {
            throw new IoFailureException(IoErrorKinds.InvalidArgument, filePath, "maximum_bytes must not be negative");
        }

        var effectiveMaximum = Math.Min(maximumBytes, MaximumReadableFileBytes);
        var opened = OpenReadableBounded(filePath, effectiveMaximum, checkInterrupted);
        var fileDescriptor = opened.Descriptor;
        try
        {
            var statusError = NativeFileSystem.TryGetStatusFromDescriptor(fileDescriptor, out var status);
            if (statusError != 0)
            {
                throw IoFailureException.FromErrno(statusError, filePath);
            }

            var capacity = effectiveMaximum + 1;
            if (status.SizeBytes > effectiveMaximum)
            {
                throw BoundedTooLarge(filePath, effectiveMaximum);
            }

            var content = new byte[(int)Math.Min(Math.Max(status.SizeBytes + 1, 4096), capacity)];
            var contentLength = 0;
            while (true)
            {
                checkInterrupted();
                if (contentLength == content.Length)
                {
                    if (content.Length >= capacity)
                    {
                        throw BoundedTooLarge(filePath, effectiveMaximum);
                    }

                    Array.Resize(ref content, (int)Math.Min((long)content.Length * 2, capacity));
                }

                var bytesRead = Libc.Read(fileDescriptor, content.AsSpan(contentLength), (nuint)(content.Length - contentLength));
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
                    break;
                }

                contentLength += (int)bytesRead;
                if (contentLength > effectiveMaximum)
                {
                    throw BoundedTooLarge(filePath, effectiveMaximum);
                }
            }

            return NativeText.TryDecodeStrict(content.AsSpan(0, contentLength), out var text)
                ? text
                : throw new IoFailureException(IoErrorKinds.InvalidEncoding, filePath, "the content is not valid UTF-8 text");
        }
        finally
        {
            Libc.Close(fileDescriptor);
        }
    }

    public static byte[] ReadSecretFile(string filePath, Action checkInterrupted)
    {
        var opened = RegularFileOpener.OpenReadable(NativeFileSystem.ToNativePath(filePath), checkInterrupted);
        if (!opened.IsOpened)
        {
            throw RegularFileOpener.ToReadFailure(opened, filePath);
        }

        var fileDescriptor = opened.Descriptor;
        try
        {
            var statusError = NativeFileSystem.TryGetStatusFromDescriptor(fileDescriptor, out var status);
            if (statusError != 0)
            {
                throw IoFailureException.FromErrno(statusError, filePath);
            }

            if (status.SizeBytes > MaximumSecretFileBytes)
            {
                throw new IoFailureException(
                    IoErrorKinds.TooLarge,
                    filePath,
                    $"secret file too large (maximum {MaximumSecretFileBytes} bytes)");
            }

            var buffer = new byte[MaximumSecretFileBytes + 1];
            try
            {
                var length = 0;
                while (true)
                {
                    checkInterrupted();
                    var bytesRead = Libc.Read(fileDescriptor, buffer.AsSpan(length), (nuint)(buffer.Length - length));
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
                        return buffer.AsSpan(0, length).ToArray();
                    }

                    length += (int)bytesRead;
                    if (length > MaximumSecretFileBytes)
                    {
                        throw new IoFailureException(
                            IoErrorKinds.TooLarge,
                            filePath,
                            $"secret file too large (maximum {MaximumSecretFileBytes} bytes)");
                    }
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(buffer);
            }
        }
        finally
        {
            Libc.Close(fileDescriptor);
        }
    }

    public static void WriteFile(string content, string destinationPath, bool append)
    {
        var nativePath = NativeFileSystem.ToNativePath(destinationPath);
        RefuseFifoOrSocketDestination(nativePath, destinationPath, followLinks: true);
        var creationFlags = Libc.OpenWriteOnly | Libc.OpenCreate | Libc.OpenCloseOnExec | (append ? Libc.OpenAppend : Libc.OpenTruncate);
        var fileDescriptor = Libc.Open(nativePath, creationFlags, DefaultCreationMode);
        if (fileDescriptor < 0)
        {
            throw IoFailureException.FromErrno(Marshal.GetLastPInvokeError(), destinationPath);
        }

        try
        {
            WriteAll(fileDescriptor, NativeText.ToBytes(content), destinationPath);
        }
        catch
        {
            Libc.Close(fileDescriptor);
            throw;
        }

        CloseChecked(fileDescriptor, destinationPath);
    }

    public static void WriteFileExclusive(string content, string destinationPath)
    {
        var nativePath = NativeFileSystem.ToNativePath(destinationPath);
        var fileDescriptor = Libc.Open(
            nativePath,
            Libc.OpenWriteOnly | Libc.OpenCreate | Libc.OpenExclusive | Libc.OpenCloseOnExec,
            DefaultCreationMode);
        if (fileDescriptor < 0)
        {
            throw IoFailureException.FromErrno(Marshal.GetLastPInvokeError(), destinationPath);
        }

        try
        {
            WriteAll(fileDescriptor, NativeText.ToBytes(content), destinationPath);
        }
        catch
        {
            Libc.Close(fileDescriptor);
            throw;
        }

        CloseChecked(fileDescriptor, destinationPath);
    }

    public static void WriteFileExclusiveWithPermissions(string content, string destinationPath, long permissions)
    {
        if (permissions < 0 || permissions > PermissionBitsMask)
        {
            throw new IoFailureException(IoErrorKinds.InvalidArgument, destinationPath, "the permissions must be between 0 and 0o777");
        }

        var nativePath = NativeFileSystem.ToNativePath(destinationPath);
        var fileDescriptor = Libc.Open(
            nativePath,
            Libc.OpenWriteOnly | Libc.OpenCreate | Libc.OpenExclusive | Libc.OpenCloseOnExec,
            (uint)permissions);
        if (fileDescriptor < 0)
        {
            throw IoFailureException.FromErrno(Marshal.GetLastPInvokeError(), destinationPath);
        }

        var statusError = NativeFileSystem.TryGetStatusFromDescriptor(fileDescriptor, out var createdStatus);
        if (statusError != 0)
        {
            Libc.Close(fileDescriptor);
            throw IoFailureException.FromErrno(statusError, destinationPath);
        }

        try
        {
            if (Libc.ChangeFileMode(fileDescriptor, (uint)permissions) != 0)
            {
                throw IoFailureException.FromErrno(Marshal.GetLastPInvokeError(), destinationPath);
            }

            WriteAll(fileDescriptor, NativeText.ToBytes(content), destinationPath);
        }
        catch (IoFailureException failure)
        {

            var remaining = FileSystemMutations.RemoveCreatedEntryOrOriginal(
                failure,
                nativePath,
                destinationPath,
                createdStatus,
                directory: false);
            Libc.Close(fileDescriptor);
            throw remaining;
        }

        CloseChecked(fileDescriptor, destinationPath);
    }

    public static void WriteFileAtomically(string content, string destinationPath)
    {
        RejectEmptyDestination(destinationPath);
        var nativeDestination = NativeFileSystem.ToNativePath(destinationPath);
        RefuseFifoOrSocketDestination(nativeDestination, destinationPath, followLinks: false);

        if (NativeFileSystem.TryGetStatus(nativeDestination, false, out var destinationStatus) == 0 && destinationStatus.IsDirectory)
        {
            throw IoFailureException.FromErrno(Errno.IsADirectory, destinationPath);
        }

        var bytes = NativeText.ToBytes(content);
        for (var attempt = 0; attempt < AtomicTemporaryNameAttempts; attempt++)
        {
            var temporaryPath = TemporarySiblingPath(destinationPath);
            var nativeTemporary = NativeText.ToNullTerminated(temporaryPath);
            var temporaryDescriptor = Libc.Open(
                nativeTemporary,
                Libc.OpenWriteOnly | Libc.OpenCreate | Libc.OpenExclusive | Libc.OpenCloseOnExec,
                DefaultCreationMode);
            if (temporaryDescriptor < 0)
            {
                var openError = Marshal.GetLastPInvokeError();
                if (openError == Errno.AlreadyExists)
                {
                    continue;
                }

                throw IoFailureException.FromErrno(openError, destinationPath);
            }

            try
            {
                WriteAll(temporaryDescriptor, bytes, destinationPath);
                Synchronize(temporaryDescriptor, destinationPath);
            }
            catch
            {
                Libc.Close(temporaryDescriptor);
                RemoveTemporary(temporaryPath);
                throw;
            }

            if (Libc.Close(temporaryDescriptor) != 0)
            {
                var closeError = Marshal.GetLastPInvokeError();
                RemoveTemporary(temporaryPath);
                throw IoFailureException.FromErrno(closeError, destinationPath);
            }

            if (Libc.Rename(nativeTemporary, nativeDestination) != 0)
            {
                var renameError = Marshal.GetLastPInvokeError();
                RemoveTemporary(temporaryPath);
                throw IoFailureException.FromErrno(renameError, destinationPath);
            }

            return;
        }

        throw new IoFailureException(IoErrorKinds.Other, destinationPath, "could not create a temporary file");
    }

    private static void RejectEmptyDestination(string destinationPath)
    {
        if (destinationPath.Length == 0)
        {
            throw IoFailureException.FromErrno(Errno.NoSuchEntry, destinationPath);
        }
    }

    private static string TemporarySiblingPath(string destinationPath)
    {
        var lastSeparator = destinationPath.LastIndexOf('/');
        var directory = lastSeparator switch
        {
            < 0 => ".",
            0 => "/",
            _ => destinationPath[..lastSeparator],
        };

        return PathText.Join(directory, AtomicTemporaryPrefix + FileSystemMutations.CreateTemporarySuffix());
    }

    private static void RemoveTemporary(string temporaryPath) =>
        Libc.Unlink(NativeText.ToNullTerminated(temporaryPath));

    private static void Synchronize(int fileDescriptor, string subject, Action? checkInterrupted = null)
    {
        while (true)
        {
            checkInterrupted?.Invoke();
            if (Libc.SynchronizeFile(fileDescriptor) == 0)
            {
                return;
            }

            var errno = Marshal.GetLastPInvokeError();
            if (errno == Errno.Interrupted)
            {
                continue;
            }

            throw IoFailureException.FromErrno(errno, subject);
        }
    }

    public static void CopyFile(string sourcePath, string destinationPath, bool overwrite, Action throwIfInterrupted)
    {
        var nativeDestination = NativeFileSystem.ToNativePath(destinationPath);
        var opened = RegularFileOpener.OpenReadable(NativeFileSystem.ToNativePath(sourcePath), throwIfInterrupted);
        if (!opened.IsOpened)
        {
            throw RegularFileOpener.ToReadFailure(opened, sourcePath);
        }

        var sourceDescriptor = opened.Descriptor;
        try
        {
            var statusError = NativeFileSystem.TryGetStatusFromDescriptor(sourceDescriptor, out var sourceStatus);
            if (statusError != 0)
            {
                throw IoFailureException.FromErrno(statusError, sourcePath);
            }

            CopyOpenedSource(sourceDescriptor, sourceStatus, sourcePath, destinationPath, nativeDestination, overwrite, throwIfInterrupted);
        }
        finally
        {
            Libc.Close(sourceDescriptor);
        }
    }

    private static void CopyOpenedSource(
        int sourceDescriptor,
        NativeFileStatus sourceStatus,
        string sourcePath,
        string destinationPath,
        byte[] nativeDestination,
        bool overwrite,
        Action throwIfInterrupted)
    {
        var destinationExists = NativeFileSystem.TryGetStatus(nativeDestination, true, out var destinationStatus) == 0;
        if (destinationExists)
        {
            if (destinationStatus.IsDirectory)
            {
                throw IoFailureException.FromErrno(Errno.IsADirectory, destinationPath);
            }

            if (destinationStatus.IsSameFileAs(sourceStatus))
            {
                throw IoFailureException.SameFile(sourcePath);
            }

            if (!overwrite)
            {
                throw IoFailureException.FromErrno(Errno.AlreadyExists, destinationPath);
            }



            if (destinationStatus.IsFifo || destinationStatus.IsSocket)
            {
                throw IoFailureException.NotARegularFile(destinationPath);
            }
        }

        var createsDestination = !destinationExists;
        var destinationFlags = Libc.OpenWriteOnly | Libc.OpenCloseOnExec;
        if (createsDestination)
        {
            destinationFlags |= Libc.OpenCreate | (overwrite ? Libc.OpenTruncate : Libc.OpenExclusive);
        }
        else
        {
            destinationFlags |= Libc.OpenTruncate;
        }

        var destinationDescriptor = Libc.Open(nativeDestination, destinationFlags, sourceStatus.Mode & PermissionBitsMask);
        if (destinationDescriptor < 0)
        {
            throw IoFailureException.FromErrno(Marshal.GetLastPInvokeError(), destinationPath);
        }

        try
        {
            CopyContent(sourceDescriptor, destinationDescriptor, sourcePath, destinationPath, throwIfInterrupted);
            if (createsDestination && Libc.ChangeFileMode(destinationDescriptor, sourceStatus.Mode & PermissionBitsMask) != 0)
            {
                throw IoFailureException.FromErrno(Marshal.GetLastPInvokeError(), destinationPath);
            }
        }
        catch
        {
            Libc.Close(destinationDescriptor);
            if (createsDestination)
            {
                Libc.Unlink(nativeDestination);
            }

            throw;
        }

        CloseChecked(destinationDescriptor, destinationPath);
    }

    private static void CopyContent(
        int sourceDescriptor,
        int destinationDescriptor,
        string sourcePath,
        string destinationPath,
        Action throwIfInterrupted)
    {
        var chunk = new byte[CopyChunkBytes];
        while (true)
        {
            throwIfInterrupted();
            var bytesRead = Libc.Read(sourceDescriptor, chunk, (nuint)chunk.Length);
            if (bytesRead < 0)
            {
                var errno = Marshal.GetLastPInvokeError();
                if (errno == Errno.Interrupted)
                {
                    continue;
                }

                throw IoFailureException.FromErrno(errno, sourcePath);
            }

            if (bytesRead == 0)
            {
                return;
            }

            WriteAll(destinationDescriptor, chunk.AsSpan(0, (int)bytesRead), destinationPath);
        }
    }

    private static void WriteAll(int fileDescriptor, ReadOnlySpan<byte> bytes, string subject)
    {
        var offset = 0;
        while (offset < bytes.Length)
        {
            var bytesWritten = Libc.Write(fileDescriptor, bytes[offset..], (nuint)(bytes.Length - offset));
            if (bytesWritten < 0)
            {
                var errno = Marshal.GetLastPInvokeError();
                if (errno == Errno.Interrupted)
                {
                    continue;
                }

                throw IoFailureException.FromErrno(errno, subject);
            }

            offset += (int)bytesWritten;
        }
    }

    private static void CloseChecked(int fileDescriptor, string subject)
    {
        if (Libc.Close(fileDescriptor) != 0)
        {
            throw IoFailureException.FromErrno(Marshal.GetLastPInvokeError(), subject);
        }
    }

    private static IoFailureException TooLarge(string filePath) =>
        new(IoErrorKinds.TooLarge, filePath, $"file too large (maximum {MaximumReadableFileBytes} bytes)");

    private static IoFailureException BoundedTooLarge(string filePath, long maximumBytes) =>
        new(IoErrorKinds.TooLarge, filePath, $"file is larger than the maximum of {maximumBytes} bytes");

    private static void RefuseFifoOrSocketDestination(ReadOnlySpan<byte> nativePath, string destinationPath, bool followLinks)
    {
        if (NativeFileSystem.IsFifoOrSocket(nativePath, followLinks))
        {
            throw IoFailureException.NotARegularFile(destinationPath);
        }
    }

    internal sealed class AtomicFileTarget : IDisposable
    {
        private readonly string destinationPath;
        private readonly byte[] nativeDestination;
        private int descriptor;
        private string? temporaryPath;
        private bool committed;
        private readonly object gate = new();

        private AtomicFileTarget(string destinationPath, byte[] nativeDestination, int descriptor, string temporaryPath)
        {
            this.destinationPath = destinationPath;
            this.nativeDestination = nativeDestination;
            this.descriptor = descriptor;
            this.temporaryPath = temporaryPath;
        }

        public static AtomicFileTarget Create(string destinationPath)
        {
            RejectEmptyDestination(destinationPath);
            var nativeDestination = NativeFileSystem.ToNativePath(destinationPath);
            RefuseFifoOrSocketDestination(nativeDestination, destinationPath, followLinks: false);

            if (NativeFileSystem.TryGetStatus(nativeDestination, false, out var destinationStatus) == 0 && destinationStatus.IsDirectory)
            {
                throw IoFailureException.FromErrno(Errno.IsADirectory, destinationPath);
            }

            for (var attempt = 0; attempt < AtomicTemporaryNameAttempts; attempt++)
            {
                var temporaryPath = TemporarySiblingPath(destinationPath);
                var nativeTemporary = NativeText.ToNullTerminated(temporaryPath);
                var temporaryDescriptor = Libc.Open(
                    nativeTemporary,
                    Libc.OpenWriteOnly | Libc.OpenCreate | Libc.OpenExclusive | Libc.OpenCloseOnExec,
                    DefaultCreationMode);
                if (temporaryDescriptor < 0)
                {
                    var openError = Marshal.GetLastPInvokeError();
                    if (openError == Errno.AlreadyExists)
                    {
                        continue;
                    }

                    throw IoFailureException.FromErrno(openError, destinationPath);
                }

                return new AtomicFileTarget(destinationPath, nativeDestination, temporaryDescriptor, temporaryPath);
            }

            throw new IoFailureException(IoErrorKinds.Other, destinationPath, "could not create a temporary file");
        }

        public void Append(ReadOnlySpan<byte> bytes)
        {
            lock (gate)
            {
                WriteAll(descriptor, bytes, destinationPath);
            }
        }

        public void Commit() => Commit(null);

        public void Commit(Action? checkInterrupted)
        {
            lock (gate)
            {
                CommitCore(checkInterrupted);
            }
        }

        private void CommitCore(Action? checkInterrupted)
        {
            if (committed)
            {
                return;
            }

            checkInterrupted?.Invoke();
            Synchronize(descriptor, destinationPath, checkInterrupted);
            checkInterrupted?.Invoke();
            var openDescriptor = descriptor;
            descriptor = -1;
            if (Libc.Close(openDescriptor) != 0)
            {
                var closeError = Marshal.GetLastPInvokeError();
                Abandon();
                throw IoFailureException.FromErrno(closeError, destinationPath);
            }

            try
            {
                checkInterrupted?.Invoke();
            }
            catch
            {
                Abandon();
                throw;
            }

            if (Libc.Rename(NativeText.ToNullTerminated(temporaryPath!), nativeDestination) != 0)
            {
                var renameError = Marshal.GetLastPInvokeError();
                Abandon();
                throw IoFailureException.FromErrno(renameError, destinationPath);
            }

            committed = true;
            temporaryPath = null;
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (descriptor >= 0)
                {
                    Libc.Close(descriptor);
                    descriptor = -1;
                }

                Abandon();
            }
        }

        private void Abandon()
        {
            if (committed || temporaryPath is null)
            {
                return;
            }

            RemoveTemporary(temporaryPath);
            temporaryPath = null;
        }
    }
}
