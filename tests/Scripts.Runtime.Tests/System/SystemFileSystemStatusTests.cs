// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using Scripts.Runtime;
using static Scripts.Runtime.Tests.SystemFunctions.SystemCalls;

namespace Scripts.Runtime.Tests.SystemFunctions;

[Collection(SystemTestCollection.Name)]
public sealed class SystemFileSystemStatusTests
{
    [Fact]
    public void Reports_the_same_block_and_name_values_as_stat_f()
    {
        using var workspace = new SystemTestWorkspace();
        using var context = NewContext();
        var before = ReadStatFields(context, workspace.Root);
        var status = Ok<RecordValue>(Call(context, "filesystem.get_file_system_status", PathOf(workspace.Root)));
        var after = ReadStatFields(context, workspace.Root);

        Assert.Equal(after[0], status.GetInteger("block_size"));
        Assert.Equal(after[1], status.GetInteger("fragment_size"));
        AssertBetween(before[2], after[2], status.GetInteger("blocks"));
        AssertBetween(before[3], after[3], status.GetInteger("free_blocks"));
        AssertBetween(before[4], after[4], status.GetInteger("available_blocks"));
        AssertBetween(before[5], after[5], status.GetInteger("total_inodes"));
        AssertBetween(before[6], after[6], status.GetInteger("free_inodes"));
        Assert.Equal(after[7], status.GetInteger("maximum_name_length"));
    }

    [Fact]
    public void Missing_path_is_not_found()
    {
        using var context = NewContext();
        var missing = Path.Combine(Path.GetTempPath(), "scripts-statvfs-missing-" + Guid.NewGuid().ToString("N"));
        AssertIoError(Call(context, "filesystem.get_file_system_status", PathOf(missing)), "not_found");
    }

    private static long Parse(string text) => long.Parse(text, CultureInfo.InvariantCulture);

    private static long[] ReadStatFields(RuntimeContext context, string path)
    {
        var text = SystemScripts.Exec(context, "stat", "-f", "-c", "%s %S %b %f %a %c %d %l", path)
            .GetText("standard_output")
            .Trim();
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(8, parts.Length);
        var fields = new long[parts.Length];
        for (var position = 0; position < parts.Length; position++)
        {
            fields[position] = Parse(parts[position]);
        }

        return fields;
    }

    private static void AssertBetween(long first, long second, long reported)
    {
        var lowest = Math.Min(first, second);
        var highest = Math.Max(first, second);
        Assert.InRange(reported, lowest, highest);
    }
}
