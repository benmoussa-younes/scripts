// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Security.Cryptography;
using System.Text;
using Scripts.Core;

namespace Scripts.Runtime.Crypto;

internal static class CryptoComposite
{
    public const string Algorithm = "ml_dsa_65_ed25519";
    private const int SeedBytes = 32;
    private const int MLDsaPublicKeyBytes = 1952;
    private const int MLDsaSignatureBytes = 3309;
    private const int Ed25519PublicKeyBytes = 32;
    private const int Ed25519SignatureBytes = 64;
    private const int PrivateKeyBytes = SeedBytes * 2;

    private static readonly byte[] Prefix = Encoding.ASCII.GetBytes("CompositeAlgorithmSignatures2025");
    private static readonly byte[] Label = Encoding.ASCII.GetBytes("COMPSIG-MLDSA65-Ed25519-SHA512");

    public static void Register(Dictionary<string, StdlibImplementation> table)
    {
        table["crypto.composite_key_generate"] = Generate;
        table["crypto.composite_public_key"] = PublicKey;
        table["crypto.composite_sign"] = Sign;
        table["crypto.composite_verify"] = Verify;
    }

    public static byte[] Representative(byte[] context, byte[] message)
    {
        var digest = SHA512.HashData(message);
        var output = new byte[Prefix.Length + Label.Length + 1 + context.Length + digest.Length];
        var offset = 0;
        Prefix.CopyTo(output, offset);
        offset += Prefix.Length;
        Label.CopyTo(output, offset);
        offset += Label.Length;
        output[offset++] = (byte)context.Length;
        context.CopyTo(output, offset);
        offset += context.Length;
        digest.CopyTo(output, offset);
        return output;
    }

    public static byte[] PublicKeyFromPrivateKey(ReadOnlySpan<byte> privateKey)
    {
        var mldsaSeed = privateKey[..SeedBytes].ToArray();
        var edSeed = privateKey[SeedBytes..PrivateKeyBytes].ToArray();
        try
        {
            using var mldsa = MLDsa.ImportMLDsaPrivateSeed(MLDsaAlgorithm.MLDsa65, mldsaSeed);
            var mldsaPublic = mldsa.ExportMLDsaPublicKey();
            var edPublic = Ed25519Native.PublicKeyFromSeed(edSeed);
            var publicKey = new byte[mldsaPublic.Length + edPublic.Length];
            mldsaPublic.CopyTo(publicKey, 0);
            edPublic.CopyTo(publicKey, mldsaPublic.Length);
            return publicKey;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(mldsaSeed);
            CryptographicOperations.ZeroMemory(edSeed);
        }
    }

    public static byte[] SignWithPrivateKey(ReadOnlySpan<byte> privateKey, byte[] message, byte[] context)
    {
        var mldsaSeed = privateKey[..SeedBytes].ToArray();
        var edSeed = privateKey[SeedBytes..PrivateKeyBytes].ToArray();
        try
        {
            var representative = Representative(context, message);
            using var mldsa = MLDsa.ImportMLDsaPrivateSeed(MLDsaAlgorithm.MLDsa65, mldsaSeed);
            var mldsaSignature = mldsa.SignData(representative, Label);
            var edSignature = Ed25519Native.Sign(edSeed, representative);
            var signature = new byte[mldsaSignature.Length + edSignature.Length];
            mldsaSignature.CopyTo(signature, 0);
            edSignature.CopyTo(signature, mldsaSignature.Length);
            return signature;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(mldsaSeed);
            CryptographicOperations.ZeroMemory(edSeed);
        }
    }

    public static bool VerifyWithPublicKey(byte[] publicKey, byte[] message, byte[] signature, byte[] context)
    {
        if (publicKey.Length != MLDsaPublicKeyBytes + Ed25519PublicKeyBytes
            || signature.Length != MLDsaSignatureBytes + Ed25519SignatureBytes)
        {
            return false;
        }

        var representative = Representative(context, message);
        try
        {
            using var mldsa = MLDsa.ImportMLDsaPublicKey(MLDsaAlgorithm.MLDsa65, publicKey[..MLDsaPublicKeyBytes]);
            if (!mldsa.VerifyData(representative, signature[..MLDsaSignatureBytes], Label))
            {
                return false;
            }
        }
        catch (CryptographicException)
        {
            return false;
        }

        return Ed25519Native.Verify(
            publicKey[MLDsaPublicKeyBytes..],
            representative,
            signature[MLDsaSignatureBytes..]);
    }

    private static Value Generate(RuntimeContext context, Value[] arguments)
    {
        var material = new byte[PrivateKeyBytes];
        RandomNumberGenerator.Fill(material);
        try
        {
            _ = PublicKeyFromPrivateKey(material);
        }
        catch (Exception exception) when (exception is CryptographicException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
        {
            CryptographicOperations.ZeroMemory(material);
            return Failure("unsupported_platform", "crypto.composite_key_generate", "the platform cannot generate the composite key");
        }

        return ResultValue.Ok(new SecretValue(Algorithm, material));
    }

    private static Value PublicKey(RuntimeContext context, Value[] arguments)
    {
        if (!TrySecret(arguments[0], "crypto.composite_public_key", out var secret, out var failure))
        {
            return failure;
        }

        try
        {
            return ResultValue.Ok(new BytesValue(PublicKeyFromPrivateKey(secret.Span)));
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return Failure("unsupported_platform", "crypto.composite_public_key", "libcrypto (OpenSSL) is not available on this host");
        }
        catch (Exception exception) when (exception is CryptographicException or InvalidOperationException)
        {
            return Failure("invalid_format", "crypto.composite_public_key", "the composite private key is malformed");
        }
    }

    private static Value Sign(RuntimeContext context, Value[] arguments)
    {
        if (!TrySecret(arguments[0], "crypto.composite_sign", out var secret, out var failure))
        {
            return failure;
        }

        var signatureContext = BytesAt(arguments, 2).Data.ToArray();
        if (signatureContext.Length > 255)
        {
            return Failure("invalid_length", "crypto.composite_sign", "the context is at most 255 bytes");
        }

        try
        {
            return ResultValue.Ok(new BytesValue(SignWithPrivateKey(
                secret.Span,
                BytesAt(arguments, 1).Data.ToArray(),
                signatureContext)));
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return Failure("unsupported_platform", "crypto.composite_sign", "libcrypto (OpenSSL) is not available on this host");
        }
        catch (Exception exception) when (exception is CryptographicException or InvalidOperationException)
        {
            return Failure("invalid_format", "crypto.composite_sign", "the composite private key is malformed");
        }
    }

    private static Value Verify(RuntimeContext context, Value[] arguments)
    {
        var signatureContext = BytesAt(arguments, 3).Data.ToArray();
        if (BytesAt(arguments, 3).Data.Length > 255)
        {
            return Failure("invalid_length", "crypto.composite_verify", "the context is at most 255 bytes");
        }

        try
        {
            return ResultValue.Ok(BooleanValue.From(VerifyWithPublicKey(
                BytesAt(arguments, 0).Data.ToArray(),
                BytesAt(arguments, 1).Data.ToArray(),
                BytesAt(arguments, 2).Data.ToArray(),
                signatureContext)));
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return Failure("unsupported_platform", "crypto.composite_verify", "libcrypto (OpenSSL) is not available on this host");
        }
    }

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

        if (!string.Equals(value.Kind, Algorithm, StringComparison.Ordinal) || value.Span.Length != PrivateKeyBytes)
        {
            failure = Failure("invalid_argument", subject, "the secret is not a composite private key");
            return false;
        }

        secret = value;
        return true;
    }

    private static BytesValue BytesAt(Value[] arguments, int position) => (BytesValue)arguments[position];

    private static ResultValue Failure(string kind, string subject, string message) =>
        ResultValue.Error(ErrorValues.Error(kind, subject, message));
}
