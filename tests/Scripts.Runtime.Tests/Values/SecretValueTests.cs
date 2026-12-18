// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace Scripts.Runtime.Tests.Values;

public sealed class SecretValueTests
{
    [Fact]
    public void Release_zeroizes_the_material_and_is_idempotent()
    {
        var material = new byte[] { 1, 2, 3, 4 };
        var secret = new SecretValue("raw_key", material);

        secret.Release();
        secret.Release();

        Assert.True(secret.IsReleased);
        Assert.All(material, item => Assert.Equal(0, item));
    }

    [Fact]
    public void A_released_secret_refuses_to_reveal_its_material()
    {
        var secret = new SecretValue("raw_key", new byte[] { 9 });
        secret.Release();

        Assert.False(secret.Matches("raw_key"));
        Assert.Throws<ObjectDisposedException>(() => secret.CopyMaterial());
    }

    [Fact]
    public void A_secret_is_only_equal_to_itself()
    {
        var first = new SecretValue("raw_key", new byte[] { 1 });
        var second = new SecretValue("raw_key", new byte[] { 1 });

        Assert.True(first.Equals(first));
        Assert.False(first.Equals(second));
    }

    [Fact]
    public void A_secret_copies_by_identity_so_a_release_is_visible_through_every_handle()
    {
        var secret = new SecretValue("raw_key", new byte[] { 5 });
        var copy = (SecretValue)secret.DeepCopy();

        secret.Release();

        Assert.Same(secret, copy);
        Assert.True(copy.IsReleased);
    }

    [Fact]
    public void A_secret_never_renders_its_material()
    {
        var secret = new SecretValue("raw_key", new byte[] { 0x41, 0x42 });

        Assert.Equal("secret(redacted)", secret.ToString());
        Assert.DoesNotContain("AB", secret.ToString(), StringComparison.Ordinal);
    }
}
