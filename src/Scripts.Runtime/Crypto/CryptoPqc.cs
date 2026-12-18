// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

#pragma warning disable SYSLIB5006
using System.Security.Cryptography;
using Scripts.Core;

namespace Scripts.Runtime.Crypto;

internal static class CryptoPqc
{
    private static readonly string[] KemAlgorithms = ["ml_kem_768", "ml_kem_1024"];

    private static readonly string[] SignatureAlgorithms =
    [
        "ml_dsa_65", "ml_dsa_87",
        "slh_dsa_sha2_192s", "slh_dsa_sha2_192f", "slh_dsa_sha2_256s", "slh_dsa_sha2_256f",
        "slh_dsa_shake_192s", "slh_dsa_shake_192f", "slh_dsa_shake_256s", "slh_dsa_shake_256f",
    ];

    public static void Register(Dictionary<string, StdlibImplementation> table)
    {
        table["crypto.kem_generate"] = KemGenerate;
        table["crypto.kem_public_key"] = KemPublicKey;
        table["crypto.kem_encapsulate"] = KemEncapsulate;
        table["crypto.kem_decapsulate"] = KemDecapsulate;
        table["crypto.signing_key_generate"] = SigningKeyGenerate;
        table["crypto.signing_public_key"] = SigningPublicKey;
        table["crypto.sign"] = Sign;
        table["crypto.verify"] = Verify;
    }

    private static Value KemGenerate(RuntimeContext context, Value[] arguments)
    {
        var name = TextAt(arguments, 0);
        var algorithm = name switch
        {
            "ml_kem_768" => MLKemAlgorithm.MLKem768,
            "ml_kem_1024" => MLKemAlgorithm.MLKem1024,
            _ => null,
        };
        if (algorithm is null)
        {
            return Failure("unsupported_algorithm", "crypto.kem_generate", $"`{name}` is not an allowed key-encapsulation algorithm ({string.Join(", ", KemAlgorithms)})");
        }

        try
        {
            using var key = MLKem.GenerateKey(algorithm);
            return ResultValue.Ok(new SecretValue(name, key.ExportPkcs8PrivateKey()));
        }
        catch (CryptographicException)
        {
            return Failure("unsupported_platform", "crypto.kem_generate", $"the platform cannot generate {name}");
        }
    }

    private static Value KemPublicKey(RuntimeContext context, Value[] arguments)
    {
        if (!TrySecret(arguments[0], "crypto.kem_public_key", out var secret, out var failure))
        {
            return failure;
        }

        if (!KemAlgorithms.Contains(secret.Kind))
        {
            return Failure("invalid_argument", "crypto.kem_public_key", "the secret is not a key-encapsulation private key");
        }

        try
        {
            using var key = MLKem.ImportPkcs8PrivateKey(secret.Span.ToArray());
            return ResultValue.Ok(new BytesValue(key.ExportSubjectPublicKeyInfo()));
        }
        catch (Exception exception) when (exception is CryptographicException or ArgumentException)
        {
            return Failure("invalid_format", "crypto.kem_public_key", "the private key is not a PKCS#8 ML-KEM key");
        }
    }

    private static Value KemEncapsulate(RuntimeContext context, Value[] arguments)
    {
        var publicKey = BytesAt(arguments, 0);
        try
        {
            using var key = MLKem.ImportSubjectPublicKeyInfo(publicKey.Data.ToArray());
            var name = NameOf(key.Algorithm.Name);
            if (!KemAlgorithms.Contains(name))
            {
                return Failure("unsupported_algorithm", "crypto.kem_encapsulate", $"`{key.Algorithm.Name}` is not an allowed key-encapsulation algorithm");
            }

            key.Encapsulate(out var ciphertext, out var sharedSecret);
            return ResultValue.Ok(new RecordValue("kem_sealed", new BytesValue(ciphertext), new SecretValue(name, sharedSecret)));
        }
        catch (Exception exception) when (exception is CryptographicException or ArgumentException)
        {
            return Failure("invalid_format", "crypto.kem_encapsulate", "the public key is not a SubjectPublicKeyInfo ML-KEM key");
        }
    }

    private static Value KemDecapsulate(RuntimeContext context, Value[] arguments)
    {
        if (!TrySecret(arguments[0], "crypto.kem_decapsulate", out var secret, out var failure))
        {
            return failure;
        }

        var ciphertext = BytesAt(arguments, 1).Data.ToArray();
        try
        {
            using var key = MLKem.ImportPkcs8PrivateKey(secret.Span.ToArray());
            var name = NameOf(key.Algorithm.Name);
            if (!KemAlgorithms.Contains(name))
            {
                return Failure("unsupported_algorithm", "crypto.kem_decapsulate", $"`{key.Algorithm.Name}` is not an allowed key-encapsulation algorithm");
            }

            if (ciphertext.Length != key.Algorithm.CiphertextSizeInBytes)
            {
                return Failure("invalid_format", "crypto.kem_decapsulate", $"the ciphertext must be {key.Algorithm.CiphertextSizeInBytes} bytes");
            }

            return ResultValue.Ok(new SecretValue(name, key.Decapsulate(ciphertext)));
        }
        catch (Exception exception) when (exception is CryptographicException or ArgumentException)
        {
            return Failure("invalid_format", "crypto.kem_decapsulate", "the private key or the ciphertext is malformed");
        }
    }

    private static Value SigningKeyGenerate(RuntimeContext context, Value[] arguments)
    {
        var name = TextAt(arguments, 0);
        if (!SignatureAlgorithms.Contains(name))
        {
            return Failure("unsupported_algorithm", "crypto.signing_key_generate", $"`{name}` is not an allowed signature algorithm");
        }

        try
        {
            if (name.StartsWith("ml_dsa_", StringComparison.Ordinal))
            {
                using var key = MLDsa.GenerateKey(MldsaAlgorithmOf(name)!);
                return ResultValue.Ok(new SecretValue(name, key.ExportPkcs8PrivateKey()));
            }

            using var slh = SlhDsa.GenerateKey(SlhdsaAlgorithmOf(name)!);
            return ResultValue.Ok(new SecretValue(name, slh.ExportPkcs8PrivateKey()));
        }
        catch (CryptographicException)
        {
            return Failure("unsupported_platform", "crypto.signing_key_generate", $"the platform cannot generate {name}");
        }
        catch (PlatformNotSupportedException)
        {
            return Failure("unsupported_platform", "crypto.signing_key_generate", $"the platform cannot generate {name}");
        }
    }

    private static Value SigningPublicKey(RuntimeContext context, Value[] arguments)
    {
        if (!TrySecret(arguments[0], "crypto.signing_public_key", out var secret, out var failure))
        {
            return failure;
        }

        try
        {
            if (secret.Kind.StartsWith("ml_dsa_", StringComparison.Ordinal))
            {
                using var key = MLDsa.ImportPkcs8PrivateKey(secret.Span.ToArray());
                return ResultValue.Ok(new BytesValue(key.ExportSubjectPublicKeyInfo()));
            }

            if (secret.Kind.StartsWith("slh_dsa_", StringComparison.Ordinal))
            {
                using var key = SlhDsa.ImportPkcs8PrivateKey(secret.Span.ToArray());
                return ResultValue.Ok(new BytesValue(key.ExportSubjectPublicKeyInfo()));
            }
        }
        catch (CryptographicException)
        {
            return Failure("invalid_format", "crypto.signing_public_key", "the private key is not a PKCS#8 signature key");
        }

        return Failure("invalid_argument", "crypto.signing_public_key", "the secret is not a signature private key");
    }

    private static Value Sign(RuntimeContext context, Value[] arguments)
    {
        if (!TrySecret(arguments[0], "crypto.sign", out var secret, out var failure))
        {
            return failure;
        }

        var message = BytesAt(arguments, 1).Data.ToArray();
        var signatureContext = BytesAt(arguments, 2).Data.ToArray();
        if (signatureContext.Length > 255)
        {
            return Failure("invalid_length", "crypto.sign", "the context is at most 255 bytes");
        }

        try
        {
            if (secret.Kind.StartsWith("ml_dsa_", StringComparison.Ordinal))
            {
                using var key = MLDsa.ImportPkcs8PrivateKey(secret.Span.ToArray());
                return ResultValue.Ok(new BytesValue(key.SignData(message, signatureContext)));
            }

            if (secret.Kind.StartsWith("slh_dsa_", StringComparison.Ordinal))
            {
                using var key = SlhDsa.ImportPkcs8PrivateKey(secret.Span.ToArray());
                return ResultValue.Ok(new BytesValue(key.SignData(message, signatureContext)));
            }
        }
        catch (CryptographicException)
        {
            return Failure("invalid_format", "crypto.sign", "the private key is malformed");
        }

        return Failure("invalid_argument", "crypto.sign", "the secret is not a signature private key");
    }

    private static Value Verify(RuntimeContext context, Value[] arguments)
    {
        var publicKey = BytesAt(arguments, 0).Data.ToArray();
        var message = BytesAt(arguments, 1).Data.ToArray();
        var signature = BytesAt(arguments, 2).Data.ToArray();
        var signatureContext = BytesAt(arguments, 3).Data.ToArray();
        if (signatureContext.Length > 255)
        {
            return Failure("invalid_length", "crypto.verify", "the context is at most 255 bytes");
        }

        try
        {
            using var mlDsa = MLDsa.ImportSubjectPublicKeyInfo(publicKey);
            if (!SignatureAlgorithms.Contains(NameOf(mlDsa.Algorithm.Name)))
            {
                return Failure("unsupported_algorithm", "crypto.verify", $"`{mlDsa.Algorithm.Name}` is not an allowed signature algorithm");
            }

            return ResultValue.Ok(BooleanValue.From(mlDsa.VerifyData(message, signature, signatureContext)));
        }
        catch (CryptographicException)
        {
        }

        try
        {
            using var slhDsa = SlhDsa.ImportSubjectPublicKeyInfo(publicKey);
            if (!SignatureAlgorithms.Contains(NameOf(slhDsa.Algorithm.Name)))
            {
                return Failure("unsupported_algorithm", "crypto.verify", $"`{slhDsa.Algorithm.Name}` is not an allowed signature algorithm");
            }

            return ResultValue.Ok(BooleanValue.From(slhDsa.VerifyData(message, signature, signatureContext)));
        }
        catch (CryptographicException)
        {
        }

        return Failure("invalid_format", "crypto.verify", "the public key is not a SubjectPublicKeyInfo signature key");
    }

    private static MLDsaAlgorithm? MldsaAlgorithmOf(string name) => name switch
    {
        "ml_dsa_65" => MLDsaAlgorithm.MLDsa65,
        "ml_dsa_87" => MLDsaAlgorithm.MLDsa87,
        _ => null,
    };

    private static SlhDsaAlgorithm? SlhdsaAlgorithmOf(string name) => name switch
    {
        "slh_dsa_sha2_192s" => SlhDsaAlgorithm.SlhDsaSha2_192s,
        "slh_dsa_sha2_192f" => SlhDsaAlgorithm.SlhDsaSha2_192f,
        "slh_dsa_sha2_256s" => SlhDsaAlgorithm.SlhDsaSha2_256s,
        "slh_dsa_sha2_256f" => SlhDsaAlgorithm.SlhDsaSha2_256f,
        "slh_dsa_shake_192s" => SlhDsaAlgorithm.SlhDsaShake192s,
        "slh_dsa_shake_192f" => SlhDsaAlgorithm.SlhDsaShake192f,
        "slh_dsa_shake_256s" => SlhDsaAlgorithm.SlhDsaShake256s,
        "slh_dsa_shake_256f" => SlhDsaAlgorithm.SlhDsaShake256f,
        _ => null,
    };

    private static string NameOf(string platformName) => platformName switch
    {
        "ML-KEM-768" => "ml_kem_768",
        "ML-KEM-1024" => "ml_kem_1024",
        "ML-DSA-65" => "ml_dsa_65",
        "ML-DSA-87" => "ml_dsa_87",
        "SLH-DSA-SHA2-192s" => "slh_dsa_sha2_192s",
        "SLH-DSA-SHA2-192f" => "slh_dsa_sha2_192f",
        "SLH-DSA-SHA2-256s" => "slh_dsa_sha2_256s",
        "SLH-DSA-SHA2-256f" => "slh_dsa_sha2_256f",
        "SLH-DSA-SHAKE-192s" => "slh_dsa_shake_192s",
        "SLH-DSA-SHAKE-192f" => "slh_dsa_shake_192f",
        "SLH-DSA-SHAKE-256s" => "slh_dsa_shake_256s",
        "SLH-DSA-SHAKE-256f" => "slh_dsa_shake_256f",
        _ => platformName,
    };

    private static bool TrySecret(Value argument, string subject, out SecretValue secret, out Value failure)
    {
        secret = null!;
        failure = UnitValue.Instance;
        if (argument is not SecretValue value)
        {
            failure = Failure("invalid_argument", subject, "the key is not a secret");
            return false;
        }

        if (value.IsReleased)
        {
            failure = Failure("released_secret", subject, "the key was released");
            return false;
        }

        secret = value;
        return true;
    }

    private static string TextAt(Value[] arguments, int position) => ((StringValue)arguments[position]).Text;

    private static BytesValue BytesAt(Value[] arguments, int position) => (BytesValue)arguments[position];

    private static ResultValue Failure(string kind, string subject, string message) =>
        ResultValue.Error(ErrorValues.Error(kind, subject, message));
}
