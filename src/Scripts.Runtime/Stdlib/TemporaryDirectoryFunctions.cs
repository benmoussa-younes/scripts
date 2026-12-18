// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Runtime.Platform;

namespace Scripts.Runtime.Stdlib;

internal static class TemporaryDirectoryFunctions
{
    public static void Register(Dictionary<string, StdlibImplementation> table)
    {
        table["temporary_directory.path"] = Path;
        table["temporary_directory.release"] = Release;
    }

    private static Value Path(RuntimeContext context, Value[] arguments)
    {
        var handle = (TemporaryDirectoryValue)arguments[0];
        return handle.IsReleased
            ? ResultValue.Error(ErrorValues.Error("invalid_argument", "temporary_directory", "the temporary directory is released"))
            : ResultValue.Ok(new PathValue(handle.DirectoryPath));
    }

    private static Value Release(RuntimeContext context, Value[] arguments)
    {
        var handle = (TemporaryDirectoryValue)arguments[0];
        if (handle.IsReleased)
        {
            return SystemValues.Success();
        }

        if (context.HasFileLockUnder(handle.DirectoryPath))
        {
            return ResultValue.Error(ErrorValues.Error(
                "invalid_argument",
                handle.DirectoryPath,
                "a live file lock is held inside the temporary directory"));
        }

        try
        {
            FileSystemMutations.RemoveDirectoryTree(handle.DirectoryPath, context.ThrowIfInterrupted);
            handle.MarkReleased();
            return SystemValues.Success();
        }
        catch (IoFailureException failure)
        {
            return SystemValues.IoFailure(failure);
        }
    }
}
