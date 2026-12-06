# Security audit — crypto (0.5.0)

Date: 2026-12-06. Head under audit: `a92312a` plus the conformance tests added
after it. Scope: the `crypto` module, the `secret` type, the two native
dependencies, and the language boundary that protects them.

## 1. Dependency CVE status

| Dependency | Version on this host | Status |
|---|---|---|
| .NET runtime | 10.0.15 (2026-11-10) | **patched**: 10.0.15 is the fixed release for the 16 CVEs of the November 2026 servicing update. The Linux-relevant ones are CVE-2026-109475 (HttpListener stack recursion) and CVE-2026-118747 (CBOR); neither component is used by Scripts. |
| .NET SDK | 10.0.404 | ships 10.0.15; no separate advisory affecting the build. |
| OpenSSL | 3.5.10 (2026-12-01) | **patched**: 3.5.10 fixes the 13 CVEs that reach the 3.5 branch (the three Moderate ones are 4.x only). The one that touches a cipher (CVE-2026-120666, AES-SIV AAD after plaintext) concerns AES-SIV, which the allowlist does not expose. CVE-2026-88823/95692 (AES-GCM-SIV) likewise out of scope. |
| libsodium | 1.0.18-1+deb13u1 | **patched**: the Debian revision carries the fix for CVE-2025-69277 (`crypto_core_ed25519_is_valid_point`). The module uses `crypto_pwhash` (Argon2id) and `crypto_aead_xchacha20poly1305_ietf_*`, neither of which calls that function. No other CVE is open against 1.0.18 in Debian trixie. |

No dependency is unpinned: `global.json` fixes the SDK, the Debian package
version is recorded here, and the binary links `libsodium.so.23` explicitly.

## 2. CWE review

| CWE | Concern | Where it is addressed | Test |
|---|---|---|---|
| CWE-327 | broken or risky algorithm | the allowlist is a closed table; RSA/MD5/SHA-1/DES/RC4/ECB/CBC are absent | corpus `crypto/core`, `pqc`, `native`; allowlist refusals |
| CWE-330/338/331 | weak PRNG | `crypto.random_bytes`/`random_key` use `RandomNumberGenerator` only; `random.*` is documented as non-cryptographic | corpus `core` (length), code review |
| CWE-323/329 | nonce or IV reuse | the nonce is a required argument, documented; no nonce-generating helper that hides reuse; XChaCha20 offered for uncoordinated writers | docs + `A_modified_tag...` test |
| CWE-208/385 | timing side channel on comparison | `bytes.constant_time_equal`; libsodium's `crypto_pwhash_str_verify` is constant time | catalogue entry, code review |
| CWE-312/532/209 | secret in logs, errors, output | `secret` is not interpolable, not JSON, not printable, not an error subject; `--json-out` refuses a non-JSON return; `secret(redacted)` is the only rendering | `SecretValueTests`, `TopLevelReturnTests`, probe matrix (interpolation, `==`, methods, map key, join, contains, process arg/env) |
| CWE-345/347 | insufficient verification of authenticity | AEAD tags are always verified; a failure is `authentication_failed` with no plaintext; composite requires both halves; `verify` returns `ok(false)` — never a fake success | `A_modified_tag...`, composite KAT, `verify` false cases |
| CWE-759/760 | unsalted or one-way-salted password hash | Argon2id through the PHC string, which carries the random salt and parameters | corpus `native`, libsodium vs libargon2 cross-check |
| CWE-916 | weak password hashing | Argon2id only; a bare hash is documented as not a password store | docs, catalogue semantics |
| CWE-190/1284 | integer overflow on lengths | every length is range-checked before allocation (`hkdf`, `random_*`, `argon2id`, context ≤255) | corpus error cases |
| CWE-787/125/476 | out-of-bounds in native calls | fixed buffer sizes validated before each `LibraryImport` call; ML-KEM ciphertext length checked against the algorithm; PHC buffer fixed at 128 bytes | `A_short_ciphertext` case (found and fixed), `native` corpus |
| CWE-78/88 | command/argument injection | no shell; `process` restriction is card 8; the crypto module launches nothing | — |
| CWE-798 | hardcoded credentials | none; the only fixture is the published IETF test vector | reuse lint, review |

## 3. Cross-implementation checks (regression nets now in the suite)

| Primitive | Oracle | Where |
|---|---|---|
| SHA-256/384/512, SHA3-256/384/512 | FIPS 180-4 / FIPS 202 vectors | `CryptoVectorTests` + corpus `core` |
| HMAC-SHA-256/384/512 | RFC 4231 TC1 | `CryptoVectorTests`, corpus |
| HKDF-SHA-256/384/512 | RFC 5869 TC1 (+ openssl `kdf` in the audit) | `CryptoVectorTests` |
| AES-256-GCM | NIST CAVP TC16 | `CryptoVectorTests` |
| ChaCha20-Poly1305 | RFC 8439 §2.8.2 | `CryptoVectorTests` |
| XChaCha20-Poly1305 | draft-irtf-cfrg-xchacha A.3.1 | `CryptoVectorTests` |
| Argon2id | libargon2 (independent implementation, same salt/params) | audit probe; libsodium is the module's backend |
| ML-KEM-768/1024 | OpenSSL CLI, both directions | `CryptoInteropTests` |
| ML-DSA-65 | OpenSSL CLI, both directions | `CryptoInteropTests` |
| SLH-DSA-SHAKE-192s | OpenSSL CLI (our signature verified there) | audit probe |
| Composite ML-DSA-65 + Ed25519 | draft-19 vector (public key derivation + both signatures) | `CompositeMldsaTests` |

Manual cross-tool evidence (2026-12-06): 36 hash/HMAC values identical to
`openssl dgst`; HKDF identical to `openssl kdf`; AES-GCM and ChaCha tags
identical to libsodium's independent implementation (including the empty
message); Argon2id identical to libargon2; ML-KEM shared secret identical after
OpenSSL decapsulation and after OpenSSL encapsulation; ML-DSA and SLH-DSA
signatures accepted by OpenSSL and OpenSSL's accepted by us.

## 4. Residual risks (documented, not hidden)

1. **Nonce reuse is the caller's contract.** The API takes the nonce; no
   construction prevents a repeat. Documented, with XChaCha20 as the mitigation
   for random nonces.
2. **Zeroization is best effort.** The handle buffer is wiped; platform
   internals and short-lived `ToArray` copies may persist. The docs say so.
3. **A record holding a `secret` compares by handle identity** — no material is
   compared, but `==` is accepted on the record type.
4. **The composite is a transition device.** The classical half is deprecated
   after 2030, and the construction follows an Internet-Draft, pinned by its
   vector.
5. **libsodium is a new runtime dependency.** Absent → `unsupported_platform`
   for Argon2id and XChaCha20 only; packaging must declare it (card 9/10).
6. **The language boundary is the security boundary.** `process.run` can pass
   bytes anywhere; the `secret` type cannot be passed as an argument, which is
   enforced statically and tested.
