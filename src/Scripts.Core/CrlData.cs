// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Formats.Asn1;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Scripts.Core;

/// <summary>
/// One parsed X.509 certificate revocation list. The policy carries the signed lists; the
/// HTTP client verifies them against the TLS chain at request time. No network is used.
/// </summary>
public sealed class CrlData
{
    private static readonly Asn1Tag IntegerTag = new(UniversalTagNumber.Integer);
    private static readonly Asn1Tag SequenceTag = new(UniversalTagNumber.Sequence);
    private static readonly Asn1Tag UtcTimeTag = new(UniversalTagNumber.UtcTime);
    private static readonly Asn1Tag GeneralizedTimeTag = new(UniversalTagNumber.GeneralizedTime);

    private CrlData(
        byte[] rawData,
        byte[] issuerName,
        byte[] tbsCertList,
        byte[] signature,
        string signatureAlgorithmOid,
        DateTimeOffset thisUpdate,
        DateTimeOffset? nextUpdate,
        IReadOnlySet<BigInteger> revokedSerials)
    {
        RawData = rawData;
        IssuerName = issuerName;
        TbsCertList = tbsCertList;
        Signature = signature;
        SignatureAlgorithmOid = signatureAlgorithmOid;
        ThisUpdate = thisUpdate;
        NextUpdate = nextUpdate;
        RevokedSerials = revokedSerials;
    }

    /// <summary>The DER certificate list, carried verbatim to a run_script child.</summary>
    public byte[] RawData { get; }

    /// <summary>The DER issuer Name.</summary>
    public byte[] IssuerName { get; }

    public byte[] TbsCertList { get; }

    public byte[] Signature { get; }

    public string SignatureAlgorithmOid { get; }

    public DateTimeOffset ThisUpdate { get; }

    public DateTimeOffset? NextUpdate { get; }

    public IReadOnlySet<BigInteger> RevokedSerials { get; }

    public bool IsIssuedBy(X509Certificate2 issuer) =>
        IssuerName.AsSpan().SequenceEqual(issuer.SubjectName.RawData);

    public bool IsValidAt(DateTimeOffset now) =>
        now >= ThisUpdate.AddMinutes(-5)
        && (NextUpdate is null || now <= NextUpdate.Value.AddMinutes(5));

    public bool VerifySignature(X509Certificate2 issuer)
    {
        var hash = HashAlgorithmFor(SignatureAlgorithmOid);
        if (hash is null)
        {
            return false;
        }

        try
        {
            using var rsa = issuer.GetRSAPublicKey();
            if (rsa is not null)
            {
                return rsa.VerifyData(TbsCertList, Signature, hash.Value, RSASignaturePadding.Pkcs1);
            }

            using var ecdsa = issuer.GetECDsaPublicKey();
            if (ecdsa is not null)
            {
                return ecdsa.VerifyData(TbsCertList, Signature, hash.Value, DSASignatureFormat.Rfc3279DerSequence);
            }
        }
        catch (CryptographicException)
        {
            return false;
        }

        return false;
    }

    public static bool TryParse(ReadOnlySpan<byte> data, out CrlData crl, out string reason)
    {
        crl = null!;
        reason = string.Empty;
        byte[] der;
        try
        {
            der = Decode(data);
            if (der.Length == 0 || der[0] != 0x30)
            {
                reason = "the CRL is not a DER SEQUENCE";
                return false;
            }

            var reader = new AsnReader(der, AsnEncodingRules.DER);
            var certificateList = reader.ReadSequence();
            var tbsCertList = certificateList.ReadEncodedValue().ToArray();
            var signatureAlgorithm = certificateList.ReadSequence();
            var signatureAlgorithmOid = signatureAlgorithm.ReadObjectIdentifier();
            var signature = certificateList.ReadBitString(out _).ToArray();
            if (certificateList.HasData)
            {
                reason = "the CRL has trailing data after its signature";
                return false;
            }

            var tbs = new AsnReader(tbsCertList, AsnEncodingRules.DER);
            var tbsSequence = tbs.ReadSequence();
            if (tbsSequence.PeekTag().HasSameClassAndValue(IntegerTag))
            {
                _ = tbsSequence.ReadInteger();
            }

            var tbsSignatureAlgorithm = tbsSequence.ReadSequence();
            _ = tbsSignatureAlgorithm.ReadObjectIdentifier();
            var issuerName = tbsSequence.ReadEncodedValue().ToArray();
            var thisUpdateTag = tbsSequence.PeekTag();
            var thisUpdate = thisUpdateTag.HasSameClassAndValue(UtcTimeTag)
                ? tbsSequence.ReadUtcTime()
                : tbsSequence.ReadGeneralizedTime();
            DateTimeOffset? nextUpdate = null;
            if (tbsSequence.HasData && IsTime(tbsSequence.PeekTag()))
            {
                var nextUpdateTag = tbsSequence.PeekTag();
                nextUpdate = nextUpdateTag.HasSameClassAndValue(UtcTimeTag)
                    ? tbsSequence.ReadUtcTime()
                    : tbsSequence.ReadGeneralizedTime();
            }

            var revoked = new HashSet<BigInteger>();
            if (tbsSequence.HasData && tbsSequence.PeekTag().HasSameClassAndValue(SequenceTag))
            {
                var entries = tbsSequence.ReadSequence();
                while (entries.HasData)
                {
                    var entry = entries.ReadSequence();
                    revoked.Add(entry.ReadInteger());
                    var revocationTimeTag = entry.PeekTag();
                    _ = revocationTimeTag.HasSameClassAndValue(UtcTimeTag)
                        ? entry.ReadUtcTime()
                        : entry.ReadGeneralizedTime();
                    if (entry.HasData)
                    {
                        _ = entry.ReadEncodedValue();
                    }
                }
            }

            crl = new CrlData(
                der,
                issuerName,
                tbsCertList,
                signature,
                signatureAlgorithmOid,
                thisUpdate,
                nextUpdate,
                revoked);
            return true;
        }
        catch (Exception exception) when (exception is AsnContentException or ArgumentException or CryptographicException or FormatException)
        {
            reason = "the CRL is malformed: " + exception.Message;
            return false;
        }
    }

    private static byte[] Decode(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith("-----BEGIN"u8))
        {
            var text = Encoding.ASCII.GetString(data);
            if (!PemEncoding.TryFind(text, out var fields)
                || !string.Equals(text[fields.Label], "X509 CRL", StringComparison.Ordinal))
            {
                throw new FormatException("the PEM block is not an X509 CRL");
            }

            return Convert.FromBase64String(text[fields.Base64Data]);
        }

        return data.ToArray();
    }

    private static bool IsTime(Asn1Tag tag) =>
        tag.HasSameClassAndValue(UtcTimeTag) || tag.HasSameClassAndValue(GeneralizedTimeTag);

    private static HashAlgorithmName? HashAlgorithmFor(string oid) => oid switch
    {
        "1.2.840.113549.1.1.11" or "1.2.840.10045.4.3.2" => HashAlgorithmName.SHA256,
        "1.2.840.113549.1.1.12" or "1.2.840.10045.4.3.3" => HashAlgorithmName.SHA384,
        "1.2.840.113549.1.1.13" or "1.2.840.10045.4.3.4" => HashAlgorithmName.SHA512,
        _ => null,
    };
}
