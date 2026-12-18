// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Net.Security;
using System.Numerics;
using System.Security.Cryptography.X509Certificates;
using Scripts.Core;

namespace Scripts.Runtime.Http;

/// <summary>Offline CRL revocation check: the chain and hostname are already verified; this adds the policy's signed CRLs.</summary>
internal static class HttpRevocation
{
    public static bool Validate(X509Chain? chain, SslPolicyErrors errors, NetworkPolicy policy)
    {
        if (errors != SslPolicyErrors.None || chain is null)
        {
            return false;
        }

        if (policy.RevocationMode != CrlRevocationMode.Offline)
        {
            return true;
        }

        var now = DateTimeOffset.UtcNow;
        for (var index = 0; index < chain.ChainElements.Count - 1; index++)
        {
            var certificate = chain.ChainElements[index].Certificate;
            var issuer = chain.ChainElements[index + 1].Certificate;
            var serial = new BigInteger(certificate.SerialNumberBytes.Span, isUnsigned: true, isBigEndian: true);
            var hasValidCrl = false;
            foreach (var crl in policy.Crls)
            {
                if (!crl.IsIssuedBy(issuer) || !crl.IsValidAt(now) || !crl.VerifySignature(issuer))
                {
                    continue;
                }

                hasValidCrl = true;
                if (crl.RevokedSerials.Contains(serial))
                {
                    return false;
                }
            }

            if (!hasValidCrl && policy.RevocationRequired)
            {
                return false;
            }
        }

        return true;
    }
}
