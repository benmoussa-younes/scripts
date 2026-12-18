// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace Scripts.Runtime.Tests.Values;

public sealed class TemporaryDirectoryValueTests
{
    [Fact]
    public void Marking_released_twice_is_idempotent()
    {
        var handle = new TemporaryDirectoryValue("/tmp/example");

        handle.MarkReleased();
        handle.MarkReleased();

        Assert.True(handle.IsReleased);
    }

    [Fact]
    public void A_released_handle_refuses_its_path()
    {
        var handle = new TemporaryDirectoryValue("/tmp/example");
        handle.MarkReleased();

        Assert.Throws<ObjectDisposedException>(() => handle.DirectoryPath);
    }

    [Fact]
    public void A_live_lock_under_the_directory_is_detected_until_it_is_released()
    {
        using var context = new RuntimeContext();
        context.RegisterFileLock("/tmp/example/state.lock");

        Assert.True(context.HasFileLockUnder("/tmp/example"));
        Assert.False(context.HasFileLockUnder("/tmp/other"));

        context.UnregisterFileLock("/tmp/example/state.lock");

        Assert.False(context.HasFileLockUnder("/tmp/example"));
    }

    [Fact]
    public void A_handle_is_only_equal_to_itself()
    {
        var handle = new TemporaryDirectoryValue("/tmp/example");

        Assert.Equal(handle, handle);
        Assert.NotEqual(handle, new TemporaryDirectoryValue("/tmp/example"));
    }
}
