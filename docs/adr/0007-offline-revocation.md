# ADR 0007 — offline certificate revocation

Status: **accepted** (2026-12-07, owner decision: offline CRL only; no OCSP or
online fetch). Amended by ADR 0011: `process.run_script` is removed; a `.scs`
child is the script target.
Scope: `network.tls.revocation`, `network.tls.crl`,
`network.tls.revocation_required`, the CRL parser and the HTTP TLS callback.

## Context

The 0.6.0 HTTP client verifies the chain and the hostname but does not check
revocation (audit F9): a revoked certificate signed by a trusted CA is
accepted until it expires. Two mechanisms could fix this:

- a CRL, a signed list of revoked serials that the policy owner can ship;
- OCSP, a live query to the CA.

.NET's built-in offline chain check on Linux cannot take a CRL supplied by the
application: `X509ChainPolicy.ExtraStore` accepts certificates, not CRLs, and
the trust-store loader does not load a hashed CRL from `SSL_CERT_DIR`
(the build-host revocation probe). `X509RevocationMode.Online` would
fetch CRL/OCSP URLs named by the peer certificate, outside the pinned host
allowlist — a new SSRF path and a second DNS path that the policy does not
control.

## Decision

### D1. Offline CRLs only

`network.tls.revocation` is `"none"` (the default, current behaviour) or
`"offline"`. There is no `"online"` value and no OCSP: both would need a network
fetch outside the allowlist. A policy with `"offline"` reads its CRL files at
policy load, before the sandbox.

### D2. The CRL files are policy inputs

`network.tls.crl` is an array of paths. Each path is expanded like the other
policy paths (`${workspace}` is supported), must resolve inside a
`filesystem.read`/`write` root, and is bounded to 16 MiB. A PEM `X509 CRL` or a
DER certificate list is accepted. A malformed or unreadable CRL refuses the
policy with `SCRIPTS-RUNTIME-0023`, so a run never silently loses revocation
data.

### D3. Verification is local and structural

The CRL is parsed with the BCL `System.Formats.Asn1` reader (`AsnReader`);
the parser checks the issuer Name, the signature (`RSA` PKCS#1 or ECDSA, with
SHA-256/384/512), `thisUpdate`/`nextUpdate` (with a five-minute skew), and the
revoked serials. At request time the TLS callback keeps the default chain and
hostname result, then checks every chain element except the trust anchor:

- a valid CRL that names the serial is `tls_failed`;
- a missing, expired or wrongly signed CRL is accepted when
  `revocation_required` is false (soft fail, the documented default), and is
  `tls_failed` when it is true;
- the root is the trust anchor and is not revoked by its own CRL.

### D4. The policy transport carries the CRL bytes

A `process.run_script` child receives the parent's validated policy through the
sealed memfd. The transport carries the CRL DER bytes as base64; the child
reconstructs them without reading a file, resolving DNS or widening the policy.
The policy digest still covers the policy file; the CRL files are read and
parsed at the parent's policy load.

### D5. The audit and the error surface do not change

A failed revocation check is the existing `tls_failed` kind; the audit records
the host, port, method, status and the error kind, never the certificate or the
URL. The callback returns false; the TLS layer reports an authentication
failure and the HTTP client maps it as before.

## Consequences

- A policy that ships a CRL gets a real revoked-certificate check without a
  network path. The default stays `"none"`, so an existing policy is unchanged;
  a security-conscious policy sets `"offline"`, `"crl"` and
  `"revocation_required": true`.
- A CRL that is missing or expired is explicit: soft-fail is documented, and
  hard-fail is one boolean away.
- No OCSP and no live fetch. A certificate whose CA publishes only OCSP is not
  checked. This is the honest boundary of the pinned-DNS model; a future online
  mode would need its own host policy and audit design.
- The CRL parser is a security-sensitive parser; the tests cover a revoked
  leaf, a good leaf, a missing CRL, a CRL outside the read roots, a malformed
  CRL and a custom CA through `SSL_CERT_FILE`.

## Tests

`HttpRevocationEndToEndTests`: revoked -> `tls_failed` and no request; good ->
200; required without a CRL -> policy refused; CRL outside the read roots ->
policy refused. The parser is exercised by the same tests through a real
PEM CRL generated with `CertificateRevocationListBuilder`.
