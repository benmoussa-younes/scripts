// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json;
using Scripts.Runtime.Crypto;

namespace Scripts.Runtime.Tests.Crypto;

public sealed class CompositeMldsaTests
{
    private static (byte[] PrivateKey, byte[] PublicKey, byte[] Message, byte[] Context, byte[] Signature, byte[] SignatureWithContext) LoadVector()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Crypto", "composite-mldsa65-ed25519.json");
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = document.RootElement;
        return (
            Convert.FromBase64String(root.GetProperty("sk").GetString()!),
            Convert.FromBase64String(root.GetProperty("pk").GetString()!),
            Convert.FromBase64String(root.GetProperty("m").GetString()!),
            Convert.FromBase64String(root.GetProperty("ctx").GetString()!),
            Convert.FromBase64String(root.GetProperty("s").GetString()!),
            Convert.FromBase64String(root.GetProperty("sWithContext").GetString()!));
    }

    [Fact]
    public void The_draft_public_key_is_derived_from_the_draft_private_key()
    {
        var vector = LoadVector();

        Assert.Equal(64, vector.PrivateKey.Length);
        Assert.Equal(1984, vector.PublicKey.Length);
        Assert.Equal(vector.PublicKey, CryptoComposite.PublicKeyFromPrivateKey(vector.PrivateKey));
    }

    [Fact]
    public void The_draft_signatures_verify_with_and_without_a_context()
    {
        var vector = LoadVector();

        Assert.True(CryptoComposite.VerifyWithPublicKey(vector.PublicKey, vector.Message, vector.Signature, []));
        Assert.True(CryptoComposite.VerifyWithPublicKey(vector.PublicKey, vector.Message, vector.SignatureWithContext, vector.Context));
        Assert.False(CryptoComposite.VerifyWithPublicKey(vector.PublicKey, vector.Message, vector.SignatureWithContext, []));
    }

    [Fact]
    public void A_fresh_signature_verifies_and_a_modified_one_does_not()
    {
        var vector = LoadVector();
        var signature = CryptoComposite.SignWithPrivateKey(vector.PrivateKey, vector.Message, vector.Context);

        Assert.Equal(3373, signature.Length);
        Assert.True(CryptoComposite.VerifyWithPublicKey(vector.PublicKey, vector.Message, signature, vector.Context));
        Assert.False(CryptoComposite.VerifyWithPublicKey(vector.PublicKey, vector.Message, signature, []));

        signature[0] ^= 0xFF;
        Assert.False(CryptoComposite.VerifyWithPublicKey(vector.PublicKey, vector.Message, signature, vector.Context));
    }

    [Fact]
    public void A_truncated_public_key_or_signature_is_refused()
    {
        var vector = LoadVector();

        Assert.False(CryptoComposite.VerifyWithPublicKey(vector.PublicKey[..100], vector.Message, vector.Signature, []));
        Assert.False(CryptoComposite.VerifyWithPublicKey(vector.PublicKey, vector.Message, vector.Signature[..100], []));
    }
}
