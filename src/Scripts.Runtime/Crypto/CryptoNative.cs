// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Scripts.Core;

namespace Scripts.Runtime.Crypto;

internal static partial class CryptoNative
{
    private const string LibraryName = "sodium";
    private const string LibraryPrefix = "libsodium.so.";
    private static readonly string[] LibraryDirectories =
    [
        "/usr/lib/x86_64-linux-gnu",
        "/lib/x86_64-linux-gnu",
        "/usr/local/lib",
        "/usr/lib64",
        "/lib64",
        "/usr/lib",
        "/lib",
    ];
    private const int PasswordHashBytes = 128;
    private const int XChaCha20KeyBytes = 32;
    private const int XChaCha20NonceBytes = 24;
    private const int XChaCha20TagBytes = 16;
    private const long MaximumArgon2Operations = 10;
    private const long MinimumArgon2MemoryBytes = 8192;
    private const long MaximumArgon2MemoryBytes = 64 * 1024 * 1024;
    private const long MaximumArgon2Parallelism = 4;

    private static readonly Lazy<IntPtr> Handle = new(LoadLibrary);
    private static readonly Lazy<bool> Available = new(Probe);

    static CryptoNative()
    {
        NativeLibrary.SetDllImportResolver(typeof(CryptoNative).Assembly, Resolve);
    }

    public static void Register(Dictionary<string, StdlibImplementation> table)
    {
        table["crypto.argon2id_hash"] = Argon2idHash;
        table["crypto.argon2id_verify"] = Argon2idVerify;
        table["crypto.xchacha20_poly1305_seal"] = XChaChaSeal;
        table["crypto.xchacha20_poly1305_open"] = XChaChaOpen;
    }

    [LibraryImport(LibraryName)]
    private static partial int sodium_init();

    [LibraryImport(LibraryName)]
    private static partial int crypto_pwhash_str(byte[] hash, byte[] password, nuint passwordLength, ulong operationsLimit, nuint memoryLimit);

    [LibraryImport(LibraryName)]
    private static partial int crypto_pwhash_str_verify(byte[] hash, byte[] password, nuint passwordLength);

    [LibraryImport(LibraryName)]
    private static partial int crypto_aead_xchacha20poly1305_ietf_encrypt(
        byte[] ciphertext,
        out ulong ciphertextLength,
        byte[] message,
        ulong messageLength,
        byte[] associatedData,
        ulong associatedDataLength,
        IntPtr secretNonce,
        byte[] nonce,
        byte[] key);

    [LibraryImport(LibraryName)]
    private static partial int crypto_aead_xchacha20poly1305_ietf_decrypt(
        byte[] message,
        out ulong messageLength,
        IntPtr secretNonce,
        byte[] ciphertext,
        ulong ciphertextLength,
        byte[] associatedData,
        ulong associatedDataLength,
        byte[] nonce,
        byte[] key);

    internal static IReadOnlyList<string> OrderSonameFiles(IEnumerable<string> names)
    {
        var numbered = new List<(int Version, string Name)>();
        foreach (var name in names)
        {
            if (!name.StartsWith(LibraryPrefix, StringComparison.Ordinal))
            {
                continue;
            }

            var suffix = name[LibraryPrefix.Length..];
            if (suffix.Length == 0 || !suffix.All(character => character is >= '0' and <= '9'))
            {
                continue;
            }

            if (int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out var version))
            {
                numbered.Add((version, name));
            }
        }

        return numbered
            .OrderByDescending(entry => entry.Version)
            .Select(entry => entry.Name)
            .ToList();
    }

    private static IntPtr LoadLibrary()
    {
        foreach (var directory in LibraryDirectories)
        {
            IEnumerable<string> entries;
            try
            {
                if (!Directory.Exists(directory))
                {
                    continue;
                }

                entries = Directory.EnumerateFiles(directory, "libsodium.so.*").Select(Path.GetFileName).OfType<string>().ToList();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var name in OrderSonameFiles(entries))
            {
                if (NativeLibrary.TryLoad(Path.Combine(directory, name), out var handle))
                {
                    return handle;
                }
            }
        }

        return NativeLibrary.TryLoad("libsodium.so", out var fallback) ? fallback : IntPtr.Zero;
    }

    private static IntPtr Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath) =>
        libraryName == LibraryName ? Handle.Value : IntPtr.Zero;

    private static bool Probe()
    {
        if (Handle.Value == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            return sodium_init() == 0;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return false;
        }
    }

    private static Value Argon2idHash(RuntimeContext context, Value[] arguments)
    {
        if (!Available.Value)
        {
            return Unsupported("crypto.argon2id_hash");
        }

        if (!TrySecret(arguments[0], "crypto.argon2id_hash", out var password, out var failure))
        {
            return failure;
        }

        var operationsLimit = ((IntegerValue)arguments[1]).Number;
        var memoryLimit = ((IntegerValue)arguments[2]).Number;
        if (operationsLimit < 1 || operationsLimit > MaximumArgon2Operations)
        {
            return Failure("invalid_length", "crypto.argon2id_hash", "the operations limit must be between 1 and 10");
        }

        if (memoryLimit < MinimumArgon2MemoryBytes || memoryLimit > MaximumArgon2MemoryBytes)
        {
            return Failure("invalid_length", "crypto.argon2id_hash", "the memory limit must be between 8192 and 67108864 bytes");
        }

        var stored = new byte[PasswordHashBytes];
        var status = crypto_pwhash_str(stored, password.Span.ToArray(), (nuint)password.Span.Length, (ulong)operationsLimit, (nuint)memoryLimit);
        if (status != 0)
        {
            return Failure("invalid_argument", "crypto.argon2id_hash", "the password could not be hashed with these parameters");
        }

        var end = Array.IndexOf(stored, (byte)0);
        return ResultValue.Ok(new StringValue(Encoding.ASCII.GetString(stored, 0, end < 0 ? stored.Length : end)));
    }

    private static Value Argon2idVerify(RuntimeContext context, Value[] arguments)
    {
        if (!Available.Value)
        {
            return Unsupported("crypto.argon2id_verify");
        }

        if (!TrySecret(arguments[0], "crypto.argon2id_verify", out var password, out var failure))
        {
            return failure;
        }

        var hash = Encoding.UTF8.GetBytes(TextAt(arguments, 1));
        if (!TryParseArgon2idPhc(hash, out var reason))
        {
            return Failure("invalid_format", "crypto.argon2id_verify", reason);
        }

        var stored = new byte[hash.Length + 1];
        hash.CopyTo(stored, 0);
        return ResultValue.Ok(BooleanValue.From(
            crypto_pwhash_str_verify(stored, password.Span.ToArray(), (nuint)password.Span.Length) == 0));
    }

    private static bool TryParseArgon2idPhc(byte[] hash, out string reason)
    {
        reason = string.Empty;
        if (Array.IndexOf(hash, (byte)0) >= 0)
        {
            reason = "the stored hash contains NUL";
            return false;
        }

        var parts = Encoding.ASCII.GetString(hash).Split('$');
        if (parts.Length != 6
            || parts[0].Length != 0
            || parts[1] != "argon2id"
            || parts[2] != "v=19"
            || parts[4].Length == 0
            || parts[5].Length == 0)
        {
            reason = "the stored hash is not an Argon2id version 19 PHC string";
            return false;
        }

        long memoryKibibytes = -1;
        long operations = -1;
        long parallelism = -1;
        foreach (var attribute in parts[3].Split(','))
        {
            var separator = attribute.IndexOf('=');
            if (separator <= 0
                || !long.TryParse(attribute[(separator + 1)..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value))
            {
                reason = "the stored hash has a malformed parameter";
                return false;
            }

            switch (attribute[..separator])
            {
                case "m":
                    memoryKibibytes = value;
                    break;
                case "t":
                    operations = value;
                    break;
                case "p":
                    parallelism = value;
                    break;
                default:
                    reason = "the stored hash has an unknown parameter";
                    return false;
            }
        }

        if (memoryKibibytes < MinimumArgon2MemoryBytes / 1024
            || memoryKibibytes > MaximumArgon2MemoryBytes / 1024
            || operations is < 1 or > MaximumArgon2Operations
            || parallelism is < 1 or > MaximumArgon2Parallelism)
        {
            reason = "the stored hash asks for parameters outside the 64 MiB, 10-iteration, 4-lane bound";
            return false;
        }

        return true;
    }

    private static Value XChaChaSeal(RuntimeContext context, Value[] arguments)
    {
        if (!Available.Value)
        {
            return Unsupported("crypto.xchacha20_poly1305_seal");
        }

        if (!TrySecret(arguments[0], "crypto.xchacha20_poly1305_seal", out var secret, out var failure))
        {
            return failure;
        }

        if (secret.Span.Length != XChaCha20KeyBytes)
        {
            return Failure("invalid_key_length", "crypto.xchacha20_poly1305_seal", "the key must be 32 bytes");
        }

        var nonce = BytesAt(arguments, 1).Data.ToArray();
        if (nonce.Length != XChaCha20NonceBytes)
        {
            return Failure("invalid_nonce_length", "crypto.xchacha20_poly1305_seal", "the nonce must be 24 bytes");
        }

        var plaintext = BytesAt(arguments, 2).Data.ToArray();
        var associated = BytesAt(arguments, 3).Data.ToArray();
        var combined = new byte[plaintext.Length + XChaCha20TagBytes];
        var key = secret.Span.ToArray();
        try
        {
            if (crypto_aead_xchacha20poly1305_ietf_encrypt(
                combined,
                out _,
                plaintext,
                (ulong)plaintext.Length,
                associated,
                (ulong)associated.Length,
                IntPtr.Zero,
                nonce,
                key) != 0)
            {
                return Failure("invalid_argument", "crypto.xchacha20_poly1305_seal", "the message could not be sealed");
            }
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
        }

        var ciphertext = combined[..plaintext.Length];
        var tag = combined[plaintext.Length..];
        return ResultValue.Ok(new RecordValue("aead_sealed", new BytesValue(ciphertext), new BytesValue(tag)));
    }

    private static Value XChaChaOpen(RuntimeContext context, Value[] arguments)
    {
        if (!Available.Value)
        {
            return Unsupported("crypto.xchacha20_poly1305_open");
        }

        if (!TrySecret(arguments[0], "crypto.xchacha20_poly1305_open", out var secret, out var failure))
        {
            return failure;
        }

        if (secret.Span.Length != XChaCha20KeyBytes)
        {
            return Failure("invalid_key_length", "crypto.xchacha20_poly1305_open", "the key must be 32 bytes");
        }

        var nonce = BytesAt(arguments, 1).Data.ToArray();
        if (nonce.Length != XChaCha20NonceBytes)
        {
            return Failure("invalid_nonce_length", "crypto.xchacha20_poly1305_open", "the nonce must be 24 bytes");
        }

        if (arguments[2] is not RecordValue { TypeName: "aead_sealed" } sealedValue)
        {
            return Failure("invalid_argument", "crypto.xchacha20_poly1305_open", "the sealed value is not an aead_sealed record");
        }

        var ciphertext = ((BytesValue)sealedValue.Get("ciphertext")).Data.ToArray();
        var tag = ((BytesValue)sealedValue.Get("tag")).Data.ToArray();
        if (tag.Length != XChaCha20TagBytes)
        {
            return Failure("invalid_format", "crypto.xchacha20_poly1305_open", "the tag must be 16 bytes");
        }

        var associated = BytesAt(arguments, 3).Data.ToArray();
        var combined = new byte[ciphertext.Length + tag.Length];
        ciphertext.CopyTo(combined, 0);
        tag.CopyTo(combined, ciphertext.Length);
        var plaintext = new byte[ciphertext.Length];
        var key = secret.Span.ToArray();
        try
        {
            if (crypto_aead_xchacha20poly1305_ietf_decrypt(
                plaintext,
                out _,
                IntPtr.Zero,
                combined,
                (ulong)combined.Length,
                associated,
                (ulong)associated.Length,
                nonce,
                key) != 0)
            {
                return Failure("authentication_failed", "crypto.xchacha20_poly1305_open", "the ciphertext or the associated data was modified");
            }
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
        }

        return ResultValue.Ok(new BytesValue(plaintext));
    }

    private static bool TrySecret(Value argument, string subject, out SecretValue secret, out Value failure)
    {
        secret = null!;
        failure = UnitValue.Instance;
        if (argument is not SecretValue value)
        {
            failure = Failure("invalid_argument", subject, "the password is not a secret");
            return false;
        }

        if (value.IsReleased)
        {
            failure = Failure("released_secret", subject, "the secret was released");
            return false;
        }

        secret = value;
        return true;
    }

    private static Value Unsupported(string subject) =>
        Failure("unsupported_platform", subject, "libsodium (libsodium.so.N) is not available on this host");

    private static string TextAt(Value[] arguments, int position) => ((StringValue)arguments[position]).Text;

    private static BytesValue BytesAt(Value[] arguments, int position) => (BytesValue)arguments[position];

    private static ResultValue Failure(string kind, string subject, string message) =>
        ResultValue.Error(ErrorValues.Error(kind, subject, message));
}
