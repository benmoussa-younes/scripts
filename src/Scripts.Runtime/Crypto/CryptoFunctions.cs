// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Security.Cryptography;
using Scripts.Core;

namespace Scripts.Runtime.Crypto;

internal static class CryptoFunctions
{
    public const int TagLength = 16;
    public const int AesGcmNonceLength = 12;
    public const int ChaCha20NonceLength = 12;

    public static void Register(Dictionary<string, StdlibImplementation> table)
    {
        table["crypto.sha384"] = Sha384;
        table["crypto.sha512"] = Sha512;
        table["crypto.sha3_256"] = Sha3_256;
        table["crypto.sha3_384"] = Sha3_384;
        table["crypto.sha3_512"] = Sha3_512;
        table["crypto.hmac_sha384"] = HmacSha384;
        table["crypto.hmac_sha512"] = HmacSha512;
        table["crypto.hkdf_sha256"] = HkdfSha256;
        table["crypto.hkdf_sha384"] = HkdfSha384;
        table["crypto.hkdf_sha512"] = HkdfSha512;
        table["crypto.aes_256_gcm_seal"] = AesGcmSeal;
        table["crypto.aes_256_gcm_open"] = AesGcmOpen;
        table["crypto.chacha20_poly1305_seal"] = ChaChaSeal;
        table["crypto.chacha20_poly1305_open"] = ChaChaOpen;
        table["crypto.random_bytes"] = RandomBytes;
        table["crypto.random_key"] = RandomKey;
        table["crypto.secret_from_bytes"] = SecretFromBytes;
        table["crypto.secret_to_bytes"] = SecretToBytes;
        table["crypto.release"] = Release;
    }

    private static Value Sha384(RuntimeContext context, Value[] arguments) =>
        new BytesValue(SHA384.HashData(BytesAt(arguments, 0).Data.Span));

    private static Value Sha512(RuntimeContext context, Value[] arguments) =>
        new BytesValue(SHA512.HashData(BytesAt(arguments, 0).Data.Span));

    private static Value Sha3_256(RuntimeContext context, Value[] arguments) =>
        new BytesValue(SHA3_256.HashData(BytesAt(arguments, 0).Data.Span));

    private static Value Sha3_384(RuntimeContext context, Value[] arguments) =>
        new BytesValue(SHA3_384.HashData(BytesAt(arguments, 0).Data.Span));

    private static Value Sha3_512(RuntimeContext context, Value[] arguments) =>
        new BytesValue(SHA3_512.HashData(BytesAt(arguments, 0).Data.Span));

    private static Value HmacSha384(RuntimeContext context, Value[] arguments) =>
        Hmac(arguments, HashAlgorithmName.SHA384);

    private static Value HmacSha512(RuntimeContext context, Value[] arguments) =>
        Hmac(arguments, HashAlgorithmName.SHA512);

    private static Value Hmac(Value[] arguments, HashAlgorithmName algorithm)
    {
        if (arguments[0] is not SecretValue secret)
        {
            return Failure("invalid_argument", "crypto.hmac", "the key is not a secret");
        }

        if (secret.IsReleased)
        {
            return Failure("released_secret", "crypto.hmac", "the key was released");
        }

        var material = secret.Span;
        if (material.Length == 0 || material.Length > 1024)
        {
            return Failure("invalid_key_length", "crypto.hmac", "the key must be between 1 and 1024 bytes");
        }

        var data = BytesAt(arguments, 1).Data.Span;
        var tag = algorithm == HashAlgorithmName.SHA384
            ? HMACSHA384.HashData(material, data)
            : HMACSHA512.HashData(material, data);
        return ResultValue.Ok(new BytesValue(tag));
    }

    private static Value HkdfSha256(RuntimeContext context, Value[] arguments) =>
        Hkdf(arguments, HashAlgorithmName.SHA256);

    private static Value HkdfSha384(RuntimeContext context, Value[] arguments) =>
        Hkdf(arguments, HashAlgorithmName.SHA384);

    private static Value HkdfSha512(RuntimeContext context, Value[] arguments) =>
        Hkdf(arguments, HashAlgorithmName.SHA512);

    private static Value Hkdf(Value[] arguments, HashAlgorithmName algorithm)
    {
        if (arguments[0] is not SecretValue secret)
        {
            return Failure("invalid_argument", "crypto.hkdf", "the key is not a secret");
        }

        if (secret.IsReleased)
        {
            return Failure("released_secret", "crypto.hkdf", "the key was released");
        }

        var material = secret.Span;
        if (material.Length == 0 || material.Length > 1024)
        {
            return Failure("invalid_key_length", "crypto.hkdf", "the key must be between 1 and 1024 bytes");
        }

        var length = ((IntegerValue)arguments[3]).Number;
        var digestLength = algorithm == HashAlgorithmName.SHA256 ? 32 : algorithm == HashAlgorithmName.SHA384 ? 48 : 64;
        var maximumLength = 255L * digestLength;
        if (length < 1 || length > maximumLength)
        {
            return Failure("invalid_length", "crypto.hkdf", "the derived key length is outside the HKDF limit");
        }

        var derived = HKDF.DeriveKey(
            algorithm,
            material.ToArray(),
            (int)length,
            BytesAt(arguments, 1).Data.ToArray(),
            BytesAt(arguments, 2).Data.ToArray());
        return ResultValue.Ok(new BytesValue(derived));
    }

    private static Value AesGcmSeal(RuntimeContext context, Value[] arguments) =>
        Seal(arguments, AesGcmNonceLength, static (key, nonce, plaintext, tag, associated) =>
        {
            var sealedBytes = new byte[plaintext.Length];
            using var cipher = new AesGcm(key, TagLength);
            cipher.Encrypt(nonce, plaintext, sealedBytes, tag, associated);
            return sealedBytes;
        });

    private static Value AesGcmOpen(RuntimeContext context, Value[] arguments) =>
        Open(arguments, AesGcmNonceLength, static (key, nonce, ciphertext, tag, associated) =>
        {
            var plaintext = new byte[ciphertext.Length];
            using var cipher = new AesGcm(key, TagLength);
            cipher.Decrypt(nonce, ciphertext, tag, plaintext, associated);
            return plaintext;
        });

    private static Value ChaChaSeal(RuntimeContext context, Value[] arguments) =>
        Seal(arguments, ChaCha20NonceLength, static (key, nonce, plaintext, tag, associated) =>
        {
            var sealedBytes = new byte[plaintext.Length];
            using var cipher = new ChaCha20Poly1305(key);
            cipher.Encrypt(nonce, plaintext, sealedBytes, tag, associated);
            return sealedBytes;
        });

    private static Value ChaChaOpen(RuntimeContext context, Value[] arguments) =>
        Open(arguments, ChaCha20NonceLength, static (key, nonce, ciphertext, tag, associated) =>
        {
            var plaintext = new byte[ciphertext.Length];
            using var cipher = new ChaCha20Poly1305(key);
            cipher.Decrypt(nonce, ciphertext, tag, plaintext, associated);
            return plaintext;
        });

    private static Value Seal(
        Value[] arguments,
        int nonceLength,
        Func<byte[], byte[], byte[], byte[], byte[], byte[]> seal)
    {
        if (!TryKey(arguments[0], 32, "crypto.aead", out var key, out var keyFailure))
        {
            return keyFailure;
        }

        var nonce = BytesAt(arguments, 1).Data;
        if (nonce.Length != nonceLength)
        {
            return Failure("invalid_nonce_length", "crypto.aead", $"the nonce must be {nonceLength} bytes");
        }

        var plaintext = BytesAt(arguments, 2).Data;
        var associated = BytesAt(arguments, 3).Data;
        var tag = new byte[TagLength];
        var sealedBytes = seal(key, nonce.ToArray(), plaintext.ToArray(), tag, associated.ToArray());
        return ResultValue.Ok(new RecordValue("aead_sealed", new BytesValue(sealedBytes), new BytesValue(tag)));
    }

    private static Value Open(
        Value[] arguments,
        int nonceLength,
        Func<byte[], byte[], byte[], byte[], byte[], byte[]> open)
    {
        if (!TryKey(arguments[0], 32, "crypto.aead", out var key, out var keyFailure))
        {
            return keyFailure;
        }

        var nonce = BytesAt(arguments, 1).Data;
        if (nonce.Length != nonceLength)
        {
            return Failure("invalid_nonce_length", "crypto.aead", $"the nonce must be {nonceLength} bytes");
        }

        if (arguments[2] is not RecordValue { TypeName: "aead_sealed" } sealedValue)
        {
            return Failure("invalid_argument", "crypto.aead", "the sealed value is not an aead_sealed record");
        }

        var ciphertext = ((BytesValue)sealedValue.Get("ciphertext")).Data;
        var tag = ((BytesValue)sealedValue.Get("tag")).Data;
        if (tag.Length != TagLength)
        {
            return Failure("invalid_format", "crypto.aead", $"the tag must be {TagLength} bytes");
        }

        try
        {
            var plaintext = open(key, nonce.ToArray(), ciphertext.ToArray(), tag.ToArray(), BytesAt(arguments, 3).Data.ToArray());
            return ResultValue.Ok(new BytesValue(plaintext));
        }
        catch (CryptographicException)
        {
            return Failure("authentication_failed", "crypto.aead", "the ciphertext or the associated data was modified");
        }
    }

    private static bool TryKey(Value argument, int length, string subject, out byte[] key, out Value failure)
    {
        key = [];
        failure = UnitValue.Instance;
        if (argument is not SecretValue secret || secret.IsReleased)
        {
            failure = Failure(argument is null ? "invalid_argument" : "released_secret", subject, "the key is not a live secret");
            return false;
        }

        var material = secret.Span;
        if (material.Length != length)
        {
            failure = Failure("invalid_key_length", subject, $"the key must be {length} bytes");
            return false;
        }

        key = material.ToArray();
        return true;
    }

    private static Value RandomBytes(RuntimeContext context, Value[] arguments)
    {
        var length = ((IntegerValue)arguments[0]).Number;
        if (length < 1 || length > 1_048_576)
        {
            return Failure("invalid_length", "crypto.random_bytes", "the length must be between 1 and 1048576 bytes");
        }

        var bytes = new byte[(int)length];
        RandomNumberGenerator.Fill(bytes);
        return ResultValue.Ok(new BytesValue(bytes));
    }

    private static Value RandomKey(RuntimeContext context, Value[] arguments)
    {
        var length = ((IntegerValue)arguments[0]).Number;
        if (length < 1 || length > 1024)
        {
            return Failure("invalid_length", "crypto.random_key", "the key length must be between 1 and 1024 bytes");
        }

        var material = new byte[(int)length];
        RandomNumberGenerator.Fill(material);
        return ResultValue.Ok(new SecretValue("raw_key", material));
    }

    private static Value SecretFromBytes(RuntimeContext context, Value[] arguments) =>
        new SecretValue("raw_key", BytesAt(arguments, 0).Data.ToArray());

    private static Value SecretToBytes(RuntimeContext context, Value[] arguments)
    {
        if (arguments[0] is not SecretValue secret || secret.IsReleased)
        {
            return Failure("released_secret", "crypto.secret_to_bytes", "the secret was released");
        }

        return ResultValue.Ok(new BytesValue(secret.CopyMaterial()));
    }

    private static Value Release(RuntimeContext context, Value[] arguments)
    {
        if (arguments[0] is SecretValue secret)
        {
            secret.Release();
        }

        return UnitValue.Instance;
    }

    private static BytesValue BytesAt(Value[] arguments, int position) => (BytesValue)arguments[position];

    private static ResultValue Failure(string kind, string subject, string message) =>
        ResultValue.Error(ErrorValues.Error(kind, subject, message));
}
