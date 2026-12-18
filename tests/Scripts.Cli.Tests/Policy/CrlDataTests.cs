// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Scripts.Core;

namespace Scripts.Cli.Tests.Policy;

public sealed class CrlDataTests
{
    [Fact]
    public void A_signed_pem_crl_parses_and_verifies_against_its_issuer()
    {
        using var authority = CreateAuthority("CN=scripts-crl-unit");
        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] = 0x01;
        var now = DateTimeOffset.UtcNow;
        var builder = new CertificateRevocationListBuilder();
        builder.AddEntry(serial, now.AddHours(-1), X509RevocationReason.KeyCompromise);
        var crl = builder.Build(
            authority,
            1,
            now.AddDays(1),
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1,
            now.AddHours(-2));
        var pem = PemEncoding.WriteString("X509 CRL", crl);

        Assert.True(CrlData.TryParse(Encoding.ASCII.GetBytes(pem), out var parsed, out var reason), reason);
        Assert.True(parsed.IsIssuedBy(authority));
        Assert.True(parsed.VerifySignature(authority));
        Assert.True(parsed.IsValidAt(now));
        Assert.Contains(parsed.RevokedSerials, serialNumber => serialNumber == new System.Numerics.BigInteger(serial, isUnsigned: true, isBigEndian: true));
    }

    [Fact]
    public void A_der_crl_parses_and_an_expired_crl_is_not_valid()
    {
        using var authority = CreateAuthority("CN=scripts-crl-unit-der");
        var now = DateTimeOffset.UtcNow;
        var builder = new CertificateRevocationListBuilder();
        var crl = builder.Build(
            authority,
            1,
            now.AddDays(-2),
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1,
            now.AddDays(-3));

        Assert.True(CrlData.TryParse(crl, out var parsed, out var reason), reason);
        Assert.False(parsed.IsValidAt(now));
    }

    [Fact]
    public void A_crl_from_another_key_is_neither_issued_nor_verified()
    {
        using var authority = CreateAuthority("CN=scripts-crl-unit-a");
        using var other = CreateAuthority("CN=scripts-crl-unit-b");
        var now = DateTimeOffset.UtcNow;
        var builder = new CertificateRevocationListBuilder();
        var crl = builder.Build(
            authority,
            1,
            now.AddDays(1),
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1,
            now.AddHours(-1));

        Assert.True(CrlData.TryParse(crl, out var parsed, out var reason), reason);
        Assert.False(parsed.IsIssuedBy(other));
        Assert.False(parsed.VerifySignature(other));
    }

    [Fact]
    public void Malformed_bytes_are_refused_with_a_reason()
    {
        Assert.False(CrlData.TryParse([0x01, 0x02, 0x03], out _, out var reason));
        Assert.Contains("SEQUENCE", reason, StringComparison.Ordinal);

        Assert.False(CrlData.TryParse([], out _, out var emptyReason));
        Assert.False(string.IsNullOrEmpty(emptyReason));
    }

    private static X509Certificate2 CreateAuthority(string subject)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        var now = DateTimeOffset.UtcNow;
        return request.CreateSelfSigned(now.AddDays(-1), now.AddDays(3));
    }
}
