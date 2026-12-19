// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Security.Cryptography;
using Scripts.Runtime.Platform;

namespace Scripts.Runtime.Stdlib;

internal static class SystemFileSystemEntriesFunctions
{
    public static void Register(Dictionary<string, StdlibImplementation> table)
    {
        table["filesystem.walk_directory"] = WalkDirectory;
        table["filesystem.for_each_entry"] = ForEachEntry;
        table["filesystem.list_directory"] = ListDirectory;
        table["filesystem.write_file_overwrite_atomically"] = WriteFileAtomically;
        table["filesystem.read_file_bounded"] = ReadFileBounded;
        table["filesystem.sha256_file"] = Sha256File;
        table["filesystem.hash_file"] = HashFile;
    }

    private static Value Sha256File(RuntimeContext context, Value[] arguments) =>
        SystemValues.GuardIo(() =>
        {
            var filePath = SystemValues.PathAt(arguments, 0);
            RequireRead(context, filePath);
            return SystemValues.Success(new StringValue(FileContentOperations.Sha256File(filePath, context.ThrowIfInterrupted)));
        });

    private static Value HashFile(RuntimeContext context, Value[] arguments) =>
        SystemValues.GuardIo(() =>
        {
            var filePath = SystemValues.PathAt(arguments, 0);
            var algorithmName = SystemValues.TextAt(arguments, 1);
            if (!TryHashAlgorithm(algorithmName, out var algorithm))
            {
                throw new IoFailureException(
                    IoErrorKinds.InvalidArgument,
                    algorithmName,
                    "the algorithm must be sha256, sha384, sha512, sha3_256, sha3_384 or sha3_512");
            }

            RequireRead(context, filePath);
            return SystemValues.Success(new StringValue(FileContentOperations.HashFile(filePath, algorithm, context.ThrowIfInterrupted)));
        });

    private static bool TryHashAlgorithm(string name, out HashAlgorithmName algorithm)
    {
        switch (name)
        {
            case "sha256":
                algorithm = HashAlgorithmName.SHA256;
                return true;
            case "sha384":
                algorithm = HashAlgorithmName.SHA384;
                return true;
            case "sha512":
                algorithm = HashAlgorithmName.SHA512;
                return true;
            case "sha3_256":
                algorithm = HashAlgorithmName.SHA3_256;
                return true;
            case "sha3_384":
                algorithm = HashAlgorithmName.SHA3_384;
                return true;
            case "sha3_512":
                algorithm = HashAlgorithmName.SHA3_512;
                return true;
            default:
                algorithm = default;
                return false;
        }
    }

    private static Value ReadFileBounded(RuntimeContext context, Value[] arguments) =>
        SystemValues.GuardIo(() =>
        {
            var filePath = SystemValues.PathAt(arguments, 0);
            RequireRead(context, filePath);
            return SystemValues.Success(new StringValue(
                FileContentOperations.ReadFileBounded(filePath, SystemValues.IntegerAt(arguments, 1), context.ThrowIfInterrupted)));
        });

    private static Value WriteFileAtomically(RuntimeContext context, Value[] arguments) =>
        SystemValues.GuardIo(() =>
        {
            var content = SystemValues.TextAt(arguments, 0);
            var destinationPath = SystemValues.PathAt(arguments, 1);
            RequireWrite(context, destinationPath);
            FileContentOperations.WriteFileAtomically(content, destinationPath);
            return SystemValues.Success();
        });

    private static void RequireWrite(RuntimeContext context, string path)
    {
        if (context.Policy is { } policy && !PolicyPathChecks.AllowsWritePath(policy, path, followLinks: false))
        {
            throw new IoFailureException(IoErrorKinds.PermissionDenied, path, "the capability policy does not allow this path");
        }
    }

    private static Value WalkDirectory(RuntimeContext context, Value[] arguments) =>
        SystemValues.GuardIo(() =>
        {
            var rootPath = SystemValues.PathAt(arguments, 0);
            RequireRead(context, rootPath);
            var report = FileSystemQueries.WalkDirectoryReport(rootPath, context.ThrowIfInterrupted);
            return SystemValues.Success(new RecordValue(
                "walk_report",
                ToDirectoryEntryList(report.Entries),
                ToWalkSkipList(report.Skipped)));
        });

    private static Value ForEachEntry(RuntimeContext context, Value[] arguments) =>
        SystemValues.GuardIo(() =>
        {
            var rootPath = SystemValues.PathAt(arguments, 0);
            var visit = (FunctionValue)arguments[1];
            RequireRead(context, rootPath);
            Value? visitorError = null;
            var skipped = FileSystemQueries.WalkDirectoryStream(
                rootPath,
                entry =>
                {
                    var record = new RecordValue(
                        "directory_entry",
                        new PathValue(entry.Path),
                        new StringValue(entry.Kind));
                    var result = (ResultValue)context.InvokeOneOwned(visit, record);
                    if (result.IsOk)
                    {
                        return true;
                    }

                    visitorError = result.Payload;
                    return false;
                },
                context.ThrowIfInterrupted);

            return visitorError is null
                ? SystemValues.Success(ToWalkSkipList(skipped))
                : ResultValue.Error(visitorError);
        });

    private static Value ListDirectory(RuntimeContext context, Value[] arguments) =>
        SystemValues.GuardIo(() =>
        {
            var directoryPath = SystemValues.PathAt(arguments, 0);
            RequireRead(context, directoryPath);
            return SystemValues.Success(ToDirectoryEntryList(FileSystemQueries.ListDirectoryEntries(directoryPath)));
        });

    private static void RequireRead(RuntimeContext context, string path)
    {
        if (context.Policy is { } policy && !PolicyPathChecks.AllowsReadPath(policy, path, followLinks: true))
        {
            throw new IoFailureException(IoErrorKinds.PermissionDenied, path, "the capability policy does not allow this path");
        }
    }

    private static ListValue ToWalkSkipList(List<WalkSkipResult> skips)
    {
        var items = new List<Value>(skips.Count);
        foreach (var skip in skips)
        {
            items.Add(new RecordValue(
                "walk_skip",
                new StringValue(skip.Path),
                new StringValue(skip.Kind)));
        }

        return new ListValue(items);
    }

    private static ListValue ToDirectoryEntryList(List<DirectoryEntryResult> entries)
    {
        var items = new List<Value>(entries.Count);
        foreach (var entry in entries)
        {
            items.Add(new RecordValue(
                "directory_entry",
                new PathValue(entry.Path),
                new StringValue(entry.Kind)));
        }

        return new ListValue(items);
    }
}
