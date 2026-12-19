// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Security.Cryptography;
using Scripts.Core;
using Scripts.Runtime.Platform;

namespace Scripts.Runtime.Stdlib;

internal static class SystemFileSystemFunctions
{
    private const uint PermissionBitsMask = 0xFFF;

    public static void Register(Dictionary<string, StdlibImplementation> table)
    {
        table["filesystem.read_file"] = ReadFile;
        table["filesystem.read_bytes"] = ReadBytes;
        table["filesystem.read_secret_file"] = ReadSecretFile;
        table["filesystem.write_bytes"] = WriteBytes;
        table["filesystem.read_file_no_follow"] = (context, arguments) =>
            SystemValues.GuardIo(() =>
            {
                var filePath = SystemValues.PathAt(arguments, 0);
                RequireRead(context, filePath, followLinks: false);
                return SystemValues.Success(
                    new StringValue(FileContentOperations.ReadFileNoFollow(filePath, context.ThrowIfInterrupted)));
            });
        table["filesystem.for_each_line"] = ForEachLine;
        table["filesystem.for_each_line_bounded"] = ForEachLineBounded;
        table["filesystem.for_each_chunk"] = ForEachChunk;
        table["filesystem.write_file_overwrite"] = (_, arguments) => WriteFile(arguments, append: false);
        table["filesystem.append_file"] = (_, arguments) => WriteFile(arguments, append: true);
        table["filesystem.path_exists"] = PathExists;
        table["filesystem.get_path_status"] = GetPathStatus;
        table["filesystem.get_file_system_status"] = GetFileSystemStatus;
        table["filesystem.remove_file"] = (_, arguments) => Mutate(() => FileSystemMutations.RemoveFile(SystemValues.PathAt(arguments, 0)));
        table["filesystem.remove_empty_directory"] = (_, arguments) => Mutate(() => FileSystemMutations.RemoveEmptyDirectory(SystemValues.PathAt(arguments, 0)));
        table["filesystem.remove_directory_tree"] = RemoveDirectoryTree;
        table["filesystem.make_directory"] = (_, arguments) => Mutate(() => FileSystemMutations.MakeDirectory(SystemValues.PathAt(arguments, 0)));
        table["filesystem.make_directory_with_permissions"] = MakeDirectoryWithPermissions;
        table["filesystem.make_directory_tree"] = (_, arguments) => Mutate(() => FileSystemMutations.MakeDirectoryTree(SystemValues.PathAt(arguments, 0)));
        table["filesystem.copy_file"] = (context, arguments) => CopyFile(context, arguments, overwrite: false);
        table["filesystem.copy_file_overwrite"] = (context, arguments) => CopyFile(context, arguments, overwrite: true);
        table["filesystem.move_path"] = (context, arguments) => MovePath(context, arguments, overwrite: false);
        table["filesystem.move_path_overwrite"] = (context, arguments) => MovePath(context, arguments, overwrite: true);
        table["filesystem.get_current_directory"] = CurrentDirectory;
        table["filesystem.set_current_directory"] = (_, arguments) => Mutate(() => FileSystemMutations.ChangeDirectory(SystemValues.PathAt(arguments, 0)));
        table["filesystem.make_temporary_directory"] = MakeTemporaryDirectory;
        table["filesystem.create_temporary_directory"] = CreateTemporaryDirectory;
        table["filesystem.copy_directory_tree"] = CopyDirectoryTree;
        table["filesystem.make_symbolic_link"] = MakeSymbolicLink;
        table["filesystem.make_hard_link"] = (_, arguments) => Mutate(() =>
            FileSystemMutations.MakeHardLink(SystemValues.PathAt(arguments, 0), SystemValues.PathAt(arguments, 1)));
        table["filesystem.read_link"] = ReadLink;
        table["filesystem.get_real_path"] = GetRealPath;
        table["filesystem.set_permissions"] = SetPermissions;
        table["filesystem.set_owner"] = (context, arguments) => SetOwner(context, arguments, followLinks: true);
        table["filesystem.set_owner_no_follow"] = (context, arguments) => SetOwner(context, arguments, followLinks: false);
        table["filesystem.make_temporary_file"] = MakeTemporaryFile;
        table["filesystem.write_file_exclusive"] = WriteFileExclusive;
        table["filesystem.write_file_exclusive_with_permissions"] = WriteFileExclusiveWithPermissions;
        table["filesystem.touch"] = Touch;
        table["filesystem.glob"] = Glob;
    }

    private static Value Mutate(Action operation) =>
        SystemValues.GuardIo(() =>
        {
            operation();
            return SystemValues.Success();
        });

    private static Value ReadBytes(RuntimeContext context, Value[] arguments) =>
        SystemValues.GuardIo(() =>
        {
            var filePath = SystemValues.PathAt(arguments, 0);
            RequireRead(context, filePath, followLinks: true);
            return SystemValues.Success(new BytesValue(FileContentOperations.ReadBytes(filePath, context.ThrowIfInterrupted)));
        });

    private static Value WriteBytes(RuntimeContext context, Value[] arguments) =>
        SystemValues.GuardIo(() =>
        {
            var data = (BytesValue)arguments[0];
            var destinationPath = SystemValues.PathAt(arguments, 1);
            if (Directory.Exists(destinationPath))
            {
                throw new IoFailureException(IoErrorKinds.IsADirectory, destinationPath, "is a directory");
            }

            try
            {
                File.WriteAllBytes(destinationPath, data.ToArray());
                return SystemValues.Success();
            }
            catch (FileNotFoundException)
            {
                throw new IoFailureException(IoErrorKinds.NotFound, destinationPath, "directory not found");
            }
            catch (DirectoryNotFoundException)
            {
                throw new IoFailureException(IoErrorKinds.NotFound, destinationPath, "directory not found");
            }
            catch (UnauthorizedAccessException)
            {
                throw new IoFailureException(IoErrorKinds.PermissionDenied, destinationPath, "permission denied");
            }
            catch (PathTooLongException)
            {
                throw new IoFailureException(IoErrorKinds.InvalidPath, destinationPath, "path too long");
            }
            catch (IOException exception)
            {
                throw new IoFailureException(IoErrorKinds.Other, destinationPath, exception.Message);
            }
        });

    private static Value ReadSecretFile(RuntimeContext context, Value[] arguments) =>
        SystemValues.GuardIo(() =>
        {
            var filePath = SystemValues.PathAt(arguments, 0);
            RequireRead(context, filePath, followLinks: true);
            return SystemValues.Success(new SecretValue(
                "raw_key",
                FileContentOperations.ReadSecretFile(filePath, context.ThrowIfInterrupted)));
        });

    private static Value ReadFile(RuntimeContext context, Value[] arguments) =>
        SystemValues.GuardIo(() =>
        {
            var filePath = SystemValues.PathAt(arguments, 0);
            RequireRead(context, filePath, followLinks: true);
            return SystemValues.Success(new StringValue(FileContentOperations.ReadFile(filePath, context.ThrowIfInterrupted)));
        });

    private static Value ForEachLine(RuntimeContext context, Value[] arguments) =>
        SystemValues.GuardIo(() =>
        {
            var filePath = SystemValues.PathAt(arguments, 0);
            RequireRead(context, filePath, followLinks: true);
            return StreamLines(context, filePath, SystemLimits.MaximumUnits, (FunctionValue)arguments[1]);
        });

    private static Value ForEachLineBounded(RuntimeContext context, Value[] arguments) =>
        SystemValues.GuardIo(() =>
        {
            var filePath = SystemValues.PathAt(arguments, 0);
            var maximumLineBytes = SystemValues.IntegerAt(arguments, 1);
            if (maximumLineBytes < 1 || maximumLineBytes > SystemLimits.MaximumUnits)
            {
                throw new IoFailureException(
                    IoErrorKinds.InvalidArgument,
                    filePath,
                    $"maximum_line_bytes must be between 1 and {SystemLimits.MaximumUnits}");
            }

            RequireRead(context, filePath, followLinks: true);
            return StreamLines(context, filePath, (int)maximumLineBytes, (FunctionValue)arguments[2]);
        });

    private static Value StreamLines(RuntimeContext context, string filePath, int maximumLineBytes, FunctionValue visit)
    {
        Value? visitorError = null;
        LineStream.ForEachLine(
            filePath,
            maximumLineBytes,
            line =>
            {
                var result = (ResultValue)context.InvokeOneOwned(visit, new StringValue(line));
                if (result.IsOk)
                {
                    return true;
                }

                visitorError = result.Payload;
                return false;
            },
            context.ThrowIfInterrupted);

        return visitorError is null ? SystemValues.Success() : ResultValue.Error(visitorError);
    }

    private static Value ForEachChunk(RuntimeContext context, Value[] arguments) =>
        SystemValues.GuardIo(() =>
        {
            var filePath = SystemValues.PathAt(arguments, 0);
            var chunkSize = SystemValues.IntegerAt(arguments, 1);
            if (chunkSize < 1 || chunkSize > ChunkStream.MaximumChunkBytes)
            {
                throw new IoFailureException(
                    IoErrorKinds.InvalidArgument,
                    filePath,
                    $"chunk_size must be between 1 and {ChunkStream.MaximumChunkBytes}");
            }

            var visit = (FunctionValue)arguments[2];
            RequireRead(context, filePath, followLinks: true);
            Value? visitorError = null;
            ChunkStream.ForEachChunk(
                filePath,
                (int)chunkSize,
                chunk =>
                {
                    var result = (ResultValue)context.InvokeOneOwned(visit, new BytesValue(chunk.ToArray()));
                    if (result.IsOk)
                    {
                        return true;
                    }

                    visitorError = result.Payload;
                    return false;
                },
                context.ThrowIfInterrupted);

            return visitorError is null ? SystemValues.Success() : ResultValue.Error(visitorError);
        });

    private static Value WriteFile(Value[] arguments, bool append) =>
        Mutate(() => FileContentOperations.WriteFile(SystemValues.TextAt(arguments, 0), SystemValues.PathAt(arguments, 1), append));

    private static Value PathExists(RuntimeContext context, Value[] arguments)
    {
        var targetPath = SystemValues.PathAt(arguments, 0);
        if (context.Policy is { } policy && !PolicyPathChecks.AllowsReadPath(policy, targetPath, followLinks: true))
        {
            return BooleanValue.From(false);
        }

        return BooleanValue.From(FileSystemQueries.PathExists(targetPath));
    }

    private static Value GetPathStatus(RuntimeContext context, Value[] arguments) =>
        SystemValues.GuardIo(() =>
        {
            var targetPath = SystemValues.PathAt(arguments, 0);
            RequireRead(context, targetPath, followLinks: true);
            var status = FileSystemQueries.GetStatus(targetPath);
            if (status.InodeNumber > (ulong)long.MaxValue)
            {
                throw new IoFailureException(
                    IoErrorKinds.Other,
                    targetPath,
                    "the inode number exceeds the signed 64-bit range");
            }

            return SystemValues.Success(new RecordValue(
                "path_status",
                new StringValue(status.KindName),
                IntegerValue.From(status.SizeBytes),
                IntegerValue.From(status.ModifiedSeconds),
                IntegerValue.From(status.Mode & PermissionBitsMask),
                IntegerValue.From(status.OwnerUserId),
                IntegerValue.From(status.OwnerGroupId),
                IntegerValue.From(status.DeviceMajor),
                IntegerValue.From(status.DeviceMinor),
                IntegerValue.From((long)status.InodeNumber),
                IntegerValue.From(status.LinkCount),
                IntegerValue.From(status.AccessedSeconds),
                IntegerValue.From(status.ChangedSeconds)));
        });

    private static Value GetFileSystemStatus(RuntimeContext context, Value[] arguments) =>
        SystemValues.GuardIo(() =>
        {
            var targetPath = SystemValues.PathAt(arguments, 0);
            RequireRead(context, targetPath, followLinks: true);
            var status = FileSystemQueries.GetFileSystemStatus(targetPath);
            return SystemValues.Success(new RecordValue(
                "file_system_status",
                SignedCounter(status.BlockSize, targetPath, "block size"),
                SignedCounter(status.FragmentSize, targetPath, "fragment size"),
                SignedCounter(status.Blocks, targetPath, "block count"),
                SignedCounter(status.FreeBlocks, targetPath, "free block count"),
                SignedCounter(status.AvailableBlocks, targetPath, "available block count"),
                SignedCounter(status.TotalInodes, targetPath, "inode count"),
                SignedCounter(status.FreeInodes, targetPath, "free inode count"),
                SignedCounter(status.AvailableInodes, targetPath, "available inode count"),
                IntegerValue.From(unchecked((long)status.FileSystemIdentifier)),
                SignedCounter(status.MaximumNameLength, targetPath, "maximum name length")));
        });

    private static IntegerValue SignedCounter(ulong value, string subject, string field)
    {
        if (value > (ulong)long.MaxValue)
        {
            throw new IoFailureException(
                IoErrorKinds.Other,
                subject,
                $"the {field} exceeds the signed 64-bit range");
        }

        return IntegerValue.From((long)value);
    }

    private static Value RemoveDirectoryTree(RuntimeContext context, Value[] arguments) =>
        Mutate(() => FileSystemMutations.RemoveDirectoryTree(SystemValues.PathAt(arguments, 0), context.ThrowIfInterrupted));

    private static Value CopyFile(RuntimeContext context, Value[] arguments, bool overwrite) =>
        Mutate(() => FileContentOperations.CopyFile(
            SystemValues.PathAt(arguments, 0),
            SystemValues.PathAt(arguments, 1),
            overwrite,
            context.ThrowIfInterrupted));

    private static Value MovePath(RuntimeContext context, Value[] arguments, bool overwrite) =>
        Mutate(() => FileSystemMutations.MovePath(
            SystemValues.PathAt(arguments, 0),
            SystemValues.PathAt(arguments, 1),
            overwrite,
            context.ThrowIfInterrupted));

    private static Value CurrentDirectory(RuntimeContext context, Value[] arguments) =>
        SystemValues.GuardIo(() => SystemValues.Success(new PathValue(FileSystemQueries.CurrentDirectory())));

    private static Value MakeTemporaryDirectory(RuntimeContext context, Value[] arguments) =>
        SystemValues.GuardIo(() => SystemValues.Success(new PathValue(FileSystemMutations.MakeTemporaryDirectory(SystemValues.TextAt(arguments, 0)))));

    private static Value CreateTemporaryDirectory(RuntimeContext context, Value[] arguments) =>
        SystemValues.GuardIo(() => SystemValues.Success(
            new TemporaryDirectoryValue(FileSystemMutations.MakeTemporaryDirectory(SystemValues.TextAt(arguments, 0)))));

    private static Value CopyDirectoryTree(RuntimeContext context, Value[] arguments) =>
        Mutate(() => FileSystemMutations.CopyDirectoryTree(
            SystemValues.PathAt(arguments, 0),
            SystemValues.PathAt(arguments, 1),
            context.ThrowIfInterrupted));

    private static Value MakeSymbolicLink(RuntimeContext context, Value[] arguments) =>
        Mutate(() => FileSystemMutations.MakeSymbolicLink(
            SystemValues.PathAt(arguments, 0),
            SystemValues.PathAt(arguments, 1)));

    private static Value ReadLink(RuntimeContext context, Value[] arguments) =>
        SystemValues.GuardIo(() =>
        {
            var targetPath = SystemValues.PathAt(arguments, 0);
            RequireRead(context, targetPath, followLinks: false);
            return SystemValues.Success(new PathValue(FileSystemMutations.ReadLink(targetPath)));
        });

    private static Value GetRealPath(RuntimeContext context, Value[] arguments) =>
        SystemValues.GuardIo(() =>
        {
            var targetPath = SystemValues.PathAt(arguments, 0);
            RequireRead(context, targetPath, followLinks: true);
            return SystemValues.Success(new PathValue(FileSystemMutations.GetRealPath(targetPath)));
        });

    private static Value SetPermissions(RuntimeContext context, Value[] arguments) =>
        Mutate(() =>
        {
            var targetPath = SystemValues.PathAt(arguments, 0);
            RequireWrite(context, targetPath, followLinks: true);
            FileSystemMutations.SetPermissions(targetPath, SystemValues.IntegerAt(arguments, 1));
        });

    private static Value SetOwner(RuntimeContext context, Value[] arguments, bool followLinks) =>
        Mutate(() =>
        {
            var targetPath = SystemValues.PathAt(arguments, 0);
            RequireWrite(context, targetPath, followLinks);
            FileSystemMutations.SetOwner(
                targetPath,
                SystemValues.IntegerAt(arguments, 1),
                SystemValues.IntegerAt(arguments, 2),
                followLinks);
        });

    private static Value MakeTemporaryFile(RuntimeContext context, Value[] arguments) =>
        SystemValues.GuardIo(() => SystemValues.Success(
            new PathValue(FileSystemMutations.MakeTemporaryFile(
                SystemValues.TextAt(arguments, 0),
                SystemValues.TextAt(arguments, 1)))));

    private static Value WriteFileExclusive(RuntimeContext context, Value[] arguments) =>
        Mutate(() => FileContentOperations.WriteFileExclusive(
            SystemValues.TextAt(arguments, 0),
            SystemValues.PathAt(arguments, 1)));

    private static Value WriteFileExclusiveWithPermissions(RuntimeContext context, Value[] arguments) =>
        Mutate(() => FileContentOperations.WriteFileExclusiveWithPermissions(
            SystemValues.TextAt(arguments, 0),
            SystemValues.PathAt(arguments, 1),
            SystemValues.IntegerAt(arguments, 2)));

    private static Value MakeDirectoryWithPermissions(RuntimeContext context, Value[] arguments) =>
        Mutate(() => FileSystemMutations.MakeDirectoryWithPermissions(
            SystemValues.PathAt(arguments, 0),
            SystemValues.IntegerAt(arguments, 1)));

    private static Value Touch(RuntimeContext context, Value[] arguments) =>
        Mutate(() =>
        {
            var targetPath = SystemValues.PathAt(arguments, 0);
            RequireWrite(context, targetPath, followLinks: false);
            FileSystemMutations.Touch(targetPath);
        });

    private static void RequireRead(RuntimeContext context, string path, bool followLinks)
    {
        if (context.Policy is { } policy && !PolicyPathChecks.AllowsReadPath(policy, path, followLinks))
        {
            throw new IoFailureException(IoErrorKinds.PermissionDenied, path, "the capability policy does not allow this path");
        }
    }

    private static void RequireWrite(RuntimeContext context, string path, bool followLinks)
    {
        if (context.Policy is { } policy && !PolicyPathChecks.AllowsWritePath(policy, path, followLinks))
        {
            throw new IoFailureException(IoErrorKinds.PermissionDenied, path, "the capability policy does not allow this path");
        }
    }

    private static Value Glob(RuntimeContext context, Value[] arguments) =>
        SystemValues.GuardIo(() =>
        {
            var patternText = SystemValues.TextAt(arguments, 1);
            if (!GlobPattern.TryCompile(patternText, out var pattern, out var reason))
            {
                throw new IoFailureException(IoErrorKinds.InvalidArgument, patternText, reason);
            }

            var rootPath = SystemValues.PathAt(arguments, 0);
            RequireRead(context, rootPath, followLinks: true);
            var paths = FileSystemQueries.Glob(
                rootPath,
                pattern!,
                context.ThrowIfInterrupted);
            return SystemValues.Success(new ListValue([.. paths.Select(path => (Value)new PathValue(path))]));
        });
}
