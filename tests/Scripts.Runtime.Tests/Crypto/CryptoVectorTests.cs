// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using static Scripts.Runtime.Tests.SystemFunctions.SystemCalls;

namespace Scripts.Runtime.Tests.Crypto;

public sealed class CryptoVectorTests
{
    private static byte[] Hex(string text) => Convert.FromHexString(text);

    private static BytesValue Bytes(string hex) => new(Hex(hex));

    private static SecretValue Secret(string hex) => new("raw_key", Hex(hex));

    private static RecordValue Sealed(Value result) => Ok<RecordValue>(result);

    [Fact]
    public void Aes_256_gcm_matches_the_nist_test_case_16()
    {
        var key = Secret("feffe9928665731c6d6a8f9467308308feffe9928665731c6d6a8f9467308308");
        var nonce = Bytes("cafebabefacedbaddecaf888");
        var plaintext = Bytes("d9313225f88406e5a55909c5aff5269a86a7a9531534f7da2e4c303d8a318a721c3c0c95956809532fcf0e2449a6b525b16aedf5aa0de657ba637b39");
        var associated = Bytes("feedfacedeadbeeffeedfacedeadbeefabaddad2");

        var sealedValue = Sealed(Call("crypto.aes_256_gcm_seal", key, nonce, plaintext, associated));

        Assert.Equal(
            "522dc1f099567d07f47f37a32a84427d643a8cdcbfe5c0c97598a2bd2555d1aa8cb08e48590dbb3da7b08b1056828838c5f61e6393ba7a0abcc9f662",
            Convert.ToHexStringLower(((BytesValue)sealedValue.Get("ciphertext")).Data.Span));
        Assert.Equal(
            "76fc6ece0f4e1768cddf8853bb2d551b",
            Convert.ToHexStringLower(((BytesValue)sealedValue.Get("tag")).Data.Span));

        var opened = Ok<BytesValue>(Call("crypto.aes_256_gcm_open", key, nonce, sealedValue, associated));
        Assert.Equal(plaintext.Data.Span.ToArray(), opened.Data.Span.ToArray());
    }

    [Fact]
    public void ChaCha20_poly1305_matches_rfc_8439_section_2_8_2()
    {
        var key = Secret("808182838485868788898a8b8c8d8e8f909192939495969798999a9b9c9d9e9f");
        var nonce = Bytes("070000004041424344454647");
        var associated = Bytes("50515253c0c1c2c3c4c5c6c7");
        var plaintext = new BytesValue(System.Text.Encoding.ASCII.GetBytes(
            "Ladies and Gentlemen of the class of '99: If I could offer you only one tip for the future, sunscreen would be it."));

        var sealedValue = Sealed(Call("crypto.chacha20_poly1305_seal", key, nonce, plaintext, associated));

        Assert.Equal(
            "1ae10b594f09e26a7e902ecbd0600691",
            Convert.ToHexStringLower(((BytesValue)sealedValue.Get("tag")).Data.Span));
    }

    [Fact]
    public void XChaCha20_poly1305_matches_the_cfrg_draft_vector_a_3()
    {
        var key = Secret("808182838485868788898a8b8c8d8e8f909192939495969798999a9b9c9d9e9f");
        var nonce = Bytes("404142434445464748494a4b4c4d4e4f5051525354555657");
        var associated = Bytes("50515253c0c1c2c3c4c5c6c7");
        var plaintext = new BytesValue(System.Text.Encoding.ASCII.GetBytes(
            "Ladies and Gentlemen of the class of '99: If I could offer you only one tip for the future, sunscreen would be it."));

        var sealedValue = Sealed(Call("crypto.xchacha20_poly1305_seal", key, nonce, plaintext, associated));

        Assert.Equal(
            "c0875924c1c7987947deafd8780acf49",
            Convert.ToHexStringLower(((BytesValue)sealedValue.Get("tag")).Data.Span));
    }

    [Fact]
    public void Hkdf_sha256_matches_rfc_5869_test_case_1()
    {
        var key = Secret("0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b");
        var salt = Bytes("000102030405060708090a0b0c");
        var info = Bytes("f0f1f2f3f4f5f6f7f8f9");

        var derived = Ok<BytesValue>(Call("crypto.hkdf_sha256", key, salt, info, Integer(42)));

        Assert.Equal(
            "3cb25f25faacd57a90434f64d0362f2a2d2d0a90cf1a5a4c5db02d56ecc4c5bf34007208d5b887185865",
            Convert.ToHexStringLower(derived.Data.Span));
    }

    [Fact]
    public void Hmac_sha384_and_sha512_match_rfc_4231_test_case_1()
    {
        var key = Secret("0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b");
        var message = new BytesValue(System.Text.Encoding.ASCII.GetBytes("Hi There"));

        var sha384 = Ok<BytesValue>(Call("crypto.hmac_sha384", key, message));
        var sha512 = Ok<BytesValue>(Call("crypto.hmac_sha512", key, message));

        Assert.Equal(
            "afd03944d84895626b0825f4ab46907f15f9dadbe4101ec682aa034c7cebc59cfaea9ea9076ede7f4af152e8b2fa9cb6",
            Convert.ToHexStringLower(sha384.Data.Span));
        Assert.Equal(
            "87aa7cdea5ef619d4ff0b4241a1d6cb02379f4e2ce4ec2787ad0b30545e17cdedaa833b7d6b8a702038b274eaea3f4e4be9d914eeb61f1702e696c203a126854",
            Convert.ToHexStringLower(sha512.Data.Span));
    }

    [Fact]
    public void Sha3_and_sha2_match_the_fips_202_and_fips_180_4_abc_vectors()
    {
        var message = new BytesValue(System.Text.Encoding.ASCII.GetBytes("abc"));

        Assert.Equal("3a985da74fe225b2045c172d6bd390bd855f086e3e9d525b46bfe24511431532",
            Convert.ToHexStringLower(((BytesValue)Call("crypto.sha3_256", message)).Data.Span));
        Assert.Equal("ec01498288516fc926459f58e2c6ad8df9b473cb0fc08c2596da7cf0e49be4b298d88cea927ac7f539f1edf228376d25",
            Convert.ToHexStringLower(((BytesValue)Call("crypto.sha3_384", message)).Data.Span));
        Assert.Equal("b751850b1a57168a5693cd924b6b096e08f621827444f70d884f5d0240d2712e10e116e9192af3c91a7ec57647e3934057340b4cf408d5a56592f8274eec53f0",
            Convert.ToHexStringLower(((BytesValue)Call("crypto.sha3_512", message)).Data.Span));
        Assert.Equal("ddaf35a193617abacc417349ae20413112e6fa4e89a97ea20a9eeee64b55d39a2192992a274fc1a836ba3c23a3feebbd454d4423643ce80e2a9ac94fa54ca49f",
            Convert.ToHexStringLower(((BytesValue)Call("crypto.sha512", message)).Data.Span));
    }

    [Fact]
    public void A_modified_tag_or_associated_data_is_authentication_failed()
    {
        var key = Secret("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef");
        var nonce = Bytes("0123456789abcdef01234567");
        var plaintext = Bytes("00112233445566778899aabbccddeeff");
        var associated = Bytes("aabbcc");

        var sealedValue = Sealed(Call("crypto.aes_256_gcm_seal", key, nonce, plaintext, associated));
        var tampered = new RecordValue(
            "aead_sealed",
            new BytesValue(((BytesValue)sealedValue.Get("ciphertext")).Data.Span.ToArray()),
            new BytesValue(new byte[16]));

        var failure = Assert.IsType<ResultValue>(Call("crypto.aes_256_gcm_open", key, nonce, tampered, associated));
        Assert.False(failure.IsOk);
        Assert.Equal("authentication_failed", KindOf(failure));

        var wrongAssociated = Assert.IsType<ResultValue>(Call("crypto.aes_256_gcm_open", key, nonce, sealedValue, Bytes("aabbcd")));
        Assert.Equal("authentication_failed", KindOf(wrongAssociated));
    }

    [Fact]
    public void A_released_secret_is_refused_by_every_operation()
    {
        var key = Secret("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef");
        Call("crypto.release", key);

        Assert.Equal("released_secret", KindOf(Call("crypto.hmac_sha384", key, Bytes("00"))));
        Assert.Equal("released_secret", KindOf(Call("crypto.hkdf_sha256", key, Bytes(""), Bytes(""), Integer(16))));
        Assert.Equal("released_secret", KindOf(Call("crypto.aes_256_gcm_seal", key, Bytes("0123456789ab"), Bytes(""), Bytes(""))));
        Assert.Equal("released_secret", KindOf(Call("crypto.secret_to_bytes", key)));
    }

    private static string KindOf(Value result)
    {
        var value = Assert.IsType<ResultValue>(result);
        Assert.False(value.IsOk);
        var error = Assert.IsType<RecordValue>(value.Payload);
        return ((StringValue)error.Get("kind")).Text;
    }
}
