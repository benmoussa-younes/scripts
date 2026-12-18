// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace Scripts.Runtime.Crypto;

internal static partial class Ed25519Native
{
    private const int NidEd25519 = 1087;

    [LibraryImport("libcrypto.so.3")]
    private static partial IntPtr EVP_PKEY_new_raw_private_key(int type, IntPtr engine, byte[] key, nuint keyLength);

    [LibraryImport("libcrypto.so.3")]
    private static partial IntPtr EVP_PKEY_new_raw_public_key(int type, IntPtr engine, byte[] key, nuint keyLength);

    [LibraryImport("libcrypto.so.3")]
    private static partial int EVP_PKEY_get_raw_public_key(IntPtr key, byte[] publicKey, ref nuint publicKeyLength);

    [LibraryImport("libcrypto.so.3")]
    private static partial IntPtr EVP_MD_CTX_new();

    [LibraryImport("libcrypto.so.3")]
    private static partial void EVP_MD_CTX_free(IntPtr context);

    [LibraryImport("libcrypto.so.3")]
    private static partial int EVP_DigestSignInit(IntPtr context, out IntPtr keyContext, IntPtr digest, IntPtr engine, IntPtr key);

    [LibraryImport("libcrypto.so.3")]
    private static partial int EVP_DigestSign(IntPtr context, byte[] signature, ref nuint signatureLength, byte[] message, nuint messageLength);

    [LibraryImport("libcrypto.so.3")]
    private static partial int EVP_DigestVerifyInit(IntPtr context, out IntPtr keyContext, IntPtr digest, IntPtr engine, IntPtr key);

    [LibraryImport("libcrypto.so.3")]
    private static partial int EVP_DigestVerify(IntPtr context, byte[] signature, nuint signatureLength, byte[] message, nuint messageLength);

    [LibraryImport("libcrypto.so.3")]
    private static partial void EVP_PKEY_free(IntPtr key);

    public static byte[] PublicKeyFromSeed(byte[] seed)
    {
        var privateKey = EVP_PKEY_new_raw_private_key(NidEd25519, IntPtr.Zero, seed, (nuint)seed.Length);
        if (privateKey == IntPtr.Zero)
        {
            throw new InvalidOperationException("ed25519 key import failed");
        }

        try
        {
            var publicKey = new byte[32];
            nuint length = 32;
            if (EVP_PKEY_get_raw_public_key(privateKey, publicKey, ref length) != 1)
            {
                throw new InvalidOperationException("ed25519 public key export failed");
            }

            return publicKey;
        }
        finally
        {
            EVP_PKEY_free(privateKey);
        }
    }

    public static byte[] Sign(byte[] seed, byte[] message)
    {
        var privateKey = EVP_PKEY_new_raw_private_key(NidEd25519, IntPtr.Zero, seed, (nuint)seed.Length);
        if (privateKey == IntPtr.Zero)
        {
            throw new InvalidOperationException("ed25519 key import failed");
        }

        var context = EVP_MD_CTX_new();
        try
        {
            var signature = new byte[64];
            nuint length = 64;
            if (EVP_DigestSignInit(context, out _, IntPtr.Zero, IntPtr.Zero, privateKey) != 1
                || EVP_DigestSign(context, signature, ref length, message, (nuint)message.Length) != 1)
            {
                throw new InvalidOperationException("ed25519 signing failed");
            }

            return signature;
        }
        finally
        {
            EVP_MD_CTX_free(context);
            EVP_PKEY_free(privateKey);
        }
    }

    public static bool Verify(byte[] publicKey, byte[] message, byte[] signature)
    {
        var key = EVP_PKEY_new_raw_public_key(NidEd25519, IntPtr.Zero, publicKey, (nuint)publicKey.Length);
        if (key == IntPtr.Zero)
        {
            return false;
        }

        var context = EVP_MD_CTX_new();
        try
        {
            return EVP_DigestVerifyInit(context, out _, IntPtr.Zero, IntPtr.Zero, key) == 1
                && EVP_DigestVerify(context, signature, (nuint)signature.Length, message, (nuint)message.Length) == 1;
        }
        finally
        {
            EVP_MD_CTX_free(context);
            EVP_PKEY_free(key);
        }
    }
}
