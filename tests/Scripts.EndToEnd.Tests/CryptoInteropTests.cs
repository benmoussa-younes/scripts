// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;

namespace Scripts.EndToEnd.Tests;

/// <summary>
/// Interoperability with the OpenSSL command-line tool: our keys and signatures
/// must be accepted there, and its keys, signatures and encapsulations must be
/// accepted here. The platform fixes OpenSSL 3.5, where ML-DSA, SLH-DSA and
/// ML-KEM exist; a host without them skips the test with an explicit reason.
/// </summary>
public sealed class CryptoInteropTests
{
    private static (int ExitCode, string StandardOutput, string StandardError) OpenSsl(params string[] arguments)
    {
        var start = new ProcessStartInfo("openssl")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, error);
    }

    private static void SkipUnlessOpenSslSupports(string algorithm, string listing = "-signature-algorithms")
    {
        var result = OpenSsl("list", listing);
        Assert.SkipUnless(
            result.ExitCode == 0 && result.StandardOutput.Contains(algorithm, StringComparison.Ordinal),
            $"this OpenSSL does not provide {algorithm}");
    }

    private static string Directory() => ScriptsProcess.NewTemporaryDirectory();

    [Fact]
    public void Our_ml_dsa_signature_verifies_with_openssl()
    {
        SkipUnlessOpenSslSupports("ML-DSA-65");
        var directory = Directory();
        try
        {
            var script = ScriptsProcess.WriteScript(directory, "sign.scs", """
                let message = "interop message".to_bytes()
                filesystem.write_bytes(message, p"{{directory}}/message.bin")?
                let key = crypto.signing_key_generate("ml_dsa_65")?
                filesystem.write_bytes(crypto.signing_public_key(key)?, p"{{directory}}/public.der")?
                filesystem.write_bytes(crypto.sign(key, message, "".to_bytes())?, p"{{directory}}/signature.bin")?
                crypto.release(key)
                """.Replace("{{directory}}", directory));

            Assert.Equal(0, ScriptsProcess.Run("run", script).ExitCode);

            var verify = OpenSsl(
                "pkeyutl", "-verify", "-pubin", "-inkey", Path.Combine(directory, "public.der"),
                "-keyform", "DER", "-rawin", "-in", Path.Combine(directory, "message.bin"),
                "-sigfile", Path.Combine(directory, "signature.bin"));

            Assert.Equal(0, verify.ExitCode);
            Assert.Contains("Signature Verified Successfully", verify.StandardOutput, StringComparison.Ordinal);
        }
        finally
        {
            System.IO.Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void An_openssl_ml_dsa_signature_verifies_in_scripts()
    {
        SkipUnlessOpenSslSupports("ML-DSA-65");
        var directory = Directory();
        try
        {
            var message = Path.Combine(directory, "message.bin");
            File.WriteAllText(message, "interop message");
            Assert.Equal(0, OpenSsl("genpkey", "-algorithm", "ML-DSA-65", "-out", Path.Combine(directory, "key.pem")).ExitCode);
            Assert.Equal(0, OpenSsl("pkey", "-in", Path.Combine(directory, "key.pem"), "-pubout",
                "-outform", "DER", "-out", Path.Combine(directory, "public.der")).ExitCode);
            Assert.Equal(0, OpenSsl("pkeyutl", "-sign", "-inkey", Path.Combine(directory, "key.pem"),
                "-rawin", "-in", message, "-out", Path.Combine(directory, "signature.bin")).ExitCode);

            var script = ScriptsProcess.WriteScript(directory, "verify.scs", """
                let message = filesystem.read_bytes(p"{{directory}}/message.bin")?
                let public_key = filesystem.read_bytes(p"{{directory}}/public.der")?
                let signature = filesystem.read_bytes(p"{{directory}}/signature.bin")?
                io.write_standard_output_line("{crypto.verify(public_key, message, signature, "".to_bytes())?}")
                """.Replace("{{directory}}", directory));

            var result = ScriptsProcess.Run("run", script);
            Assert.Equal(0, result.ExitCode);
            Assert.Equal("true\n", result.StandardOutput);
        }
        finally
        {
            System.IO.Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Our_ml_kem_ciphertext_decapsulates_in_openssl()
    {
        SkipUnlessOpenSslSupports("ML-KEM-768", "-kem-algorithms");
        var directory = Directory();
        try
        {
            var script = ScriptsProcess.WriteScript(directory, "encapsulate.scs", """
                let key = crypto.kem_generate("ml_kem_768")?
                let public_key = crypto.kem_public_key(key)?
                let sealed = crypto.kem_encapsulate(public_key)?
                filesystem.write_bytes(crypto.secret_to_bytes(key)?, p"{{directory}}/key.der")?
                filesystem.write_bytes(sealed.ciphertext, p"{{directory}}/ciphertext.bin")?
                io.write_standard_output_line(crypto.secret_to_bytes(sealed.shared_secret)?.to_hex())
                crypto.release(key)
                crypto.release(sealed.shared_secret)
                """.Replace("{{directory}}", directory));

            var result = ScriptsProcess.Run("run", script);
            Assert.Equal(0, result.ExitCode);
            var ourSecret = result.StandardOutput.Trim();

            Assert.Equal(0, OpenSsl("pkeyutl", "-decap", "-inkey", Path.Combine(directory, "key.der"),
                "-keyform", "DER", "-in", Path.Combine(directory, "ciphertext.bin"),
                "-out", Path.Combine(directory, "shared.bin")).ExitCode);

            var shared = File.ReadAllBytes(Path.Combine(directory, "shared.bin"));
            Assert.Equal(ourSecret, Convert.ToHexStringLower(shared));
        }
        finally
        {
            System.IO.Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void An_openssl_ml_kem_encapsulation_decapsulates_in_scripts()
    {
        SkipUnlessOpenSslSupports("ML-KEM-768", "-kem-algorithms");
        var directory = Directory();
        try
        {
            var keys = ScriptsProcess.WriteScript(directory, "key.scs", """
                let key = crypto.kem_generate("ml_kem_768")?
                filesystem.write_bytes(crypto.kem_public_key(key)?, p"{{directory}}/public.der")?
                filesystem.write_bytes(crypto.secret_to_bytes(key)?, p"{{directory}}/key.der")?
                crypto.release(key)
                """.Replace("{{directory}}", directory));
            Assert.Equal(0, ScriptsProcess.Run("run", keys).ExitCode);

            Assert.Equal(0, OpenSsl("pkeyutl", "-encap", "-pubin", "-inkey", Path.Combine(directory, "public.der"),
                "-keyform", "DER", "-out", Path.Combine(directory, "ciphertext.bin"),
                "-secret", Path.Combine(directory, "shared.bin")).ExitCode);
            var opensslSecret = Convert.ToHexStringLower(File.ReadAllBytes(Path.Combine(directory, "shared.bin")));

            var decapsulate = ScriptsProcess.WriteScript(directory, "decapsulate.scs", """
                let key = crypto.secret_from_bytes(filesystem.read_bytes(p"{{directory}}/key.der")?)
                let ciphertext = filesystem.read_bytes(p"{{directory}}/ciphertext.bin")?
                io.write_standard_output_line(crypto.secret_to_bytes(crypto.kem_decapsulate(key, ciphertext)?)?.to_hex())
                crypto.release(key)
                """.Replace("{{directory}}", directory));

            var result = ScriptsProcess.Run("run", decapsulate);
            Assert.Equal(0, result.ExitCode);
            Assert.Equal(opensslSecret, result.StandardOutput.Trim());
        }
        finally
        {
            System.IO.Directory.Delete(directory, recursive: true);
        }
    }
}
