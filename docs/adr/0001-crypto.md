# ADR 0001 — crypto allowlist, the `secret` type and the native dependency

Status: **accepted** (2026-12-06, owner decision)
Supersedes: nothing. Scope: `crypto` module, `secret` type, native library use.

## Context

0.5.0 adds cryptography to a language whose security boundary is the
capability policy. The platform is fixed: .NET 10.0.15 on OpenSSL 3.5.10,
published Native AOT, no network dependency.

The published guidance read for this decision: NIST IR 8547 (final,
2026-10-27), FIPS 180-4/202/203/204/205, BSI TR-02102-1 (2026-01), CNSA 2.0,
RFC 8439/8452/5869/9106/10024, the CIRG assessment of the November 2026 lattice
results, and the IETF composite-ML-DSA draft (revision 19).

## Decisions

### D1. The allowlist is a closed table

| Verb | Allowed |
|---|---|
| hash | SHA-256 (existing helper), SHA-384, SHA-512, SHA3-256/384/512 |
| MAC | HMAC-SHA-256 (existing helper), HMAC-SHA-384/512 |
| KDF | HKDF-SHA-256/384/512, Argon2id (passwords) |
| AEAD | AES-256-GCM, ChaCha20-Poly1305, XChaCha20-Poly1305 |
| signature | ML-DSA-65/87, SLH-DSA-SHA2/SHAKE 192 and 256, composite ML-DSA-65 + Ed25519 |
| KEM | ML-KEM-768 (default), ML-KEM-1024 |
| random | the OS CSPRNG only |

Rejected permanently: MD5, SHA-1, DES, 3DES, RC4, ECB, CBC, RSA in any form
(signature, PKCS#1 v1.5, OAEP), truncated hashes below 120-bit security.
ML-KEM-512 and ML-DSA-44 are not exposed: category 1 and 2, recommended by no
authority we align with, and CIRG (2026-11-30) advises the highest practical
level. SHA-224 is out for the same 120-bit floor.

### D2. `secret` is opaque and cannot be rendered

`secret` is a built-in opaque type (like `file_lock`). Interpolation,
`to_string`, hashing, ordering, equality, `io.write_*`, process arguments and
environment values are static errors. JSON is refused too: `json.encode` of a
`secret` is the runtime error `not_encodable`, and a top-level `return` of a
value containing one is the static error `SCRIPTS-TYPE-0054`. The only exits
are `crypto.secret_to_bytes` (a deliberate export) and `crypto.release`
(zeroizing, idempotent). A released secret yields `error(released_secret)`.
Redaction everywhere else: `secret(redacted)`.

### D3. Keys travel as DER

Public keys are SubjectPublicKeyInfo DER, private keys PKCS#8 DER, so the
algorithm travels with the key and an unsupported algorithm is refused on
import (`unsupported_algorithm`). The composite keeps the draft's own
concatenated encoding.

### D4. One optional native dependency: libsodium

.NET 10 and OpenSSL 3.5.10 provide neither Argon2id nor XChaCha20-Poly1305
(verified: the types are absent). Both are reached through one adapter file and
`LibraryImport` against the system `libsodium.so.23` (Debian `libsodium23`,
ISC). When the library is absent those functions return
`error(unsupported_platform)`; every other primitive is unaffected.

BLAKE3 and xxHash stay out: BLAKE3 has no library packaged for the target
distribution and no national approval; xxHash is not a cryptographic hash.

### D5. Composite ML-DSA-65 + Ed25519 follows the draft, with its vectors

`M' = Prefix ‖ Label ‖ len(ctx) ‖ ctx ‖ SHA-512(M)`, ML-DSA-65 signs `M'` with
`ctx = Label`, Ed25519 signs `M'`, the signature is the concatenation. Verified
against `draft-ietf-lamps-pq-composite-sigs` test vector
`id-MLDSA65-Ed25519-SHA512` with empty and non-empty context; the Ed25519
primitive is `EVP_PKEY`/`EVP_DigestSign` over `libcrypto.so.3`, KAT-verified
against RFC 8032 test 1 under Native AOT.

### D6. Experimental platform APIs are isolated

`SlhDsa` and `CompositeMLDsa` carry `[Experimental("SYSLIB5006")]`. The
suppression lives in one adapter file, next to a capability table that turns
`IsSupported`/`IsAlgorithmSupported` into `error(unsupported_platform)`.

## Consequences

- The .deb gains `Depends: libsodium23`; `THIRD-PARTY` and the SBOM gain one
  ISC entry. The binary remains one executable plus one system library.
- A .NET update that changes the experimental types touches one file.
- Composite is a transition device: the classical half is deprecated after 2030.
