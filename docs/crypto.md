# Cryptography

`crypto` is a closed allowlist of modern primitives. Everything else is
absent, not disabled: there is no RSA, no MD5, no SHA-1, no DES/3DES, no RC4,
no ECB, no CBC, and no unauthenticated mode.

The choices follow NIST IR 8547 (final, October 2026), FIPS 180-4/202/203/204/205,
BSI TR-02102-1 version 2026-01, CNSA 2.0, RFC 8439/5869/9106 and RFC 10024.

## Hashing, MAC and derivation

| Function | Output | Notes |
|---|---|---|
| `bytes.sha256` | 32 bytes | the 0.4.0 helper, kept |
| `crypto.sha384` `crypto.sha512` | 48 / 64 bytes | SHA-2; use 384/512 for long-lived material (CNSA 2.0 requires it, BSI advises ≥384-bit output) |
| `crypto.sha3_256` `crypto.sha3_384` `crypto.sha3_512` | 32 / 48 / 64 bytes | SHA-3, a different design from SHA-2: the hedge against a structural break in one family |
| `bytes.hmac_sha256` | 32 bytes | the 0.4.0 helper, `string` key |
| `crypto.hmac_sha384` `crypto.hmac_sha512` | 48 / 64 bytes | `secret` key, 1–1024 bytes |
| `crypto.hkdf_sha256` `crypto.hkdf_sha384` `crypto.hkdf_sha512` | requested length | RFC 5869; limit 255 × digest size |

Compare tags with `bytes.constant_time_equal`, never by decoding them and using
`==`.

## Authenticated encryption

| Function | Key | Nonce | Tag |
|---|---|---|---|
| `crypto.aes_256_gcm_seal` / `_open` | 32 bytes | 12 bytes | 16 bytes |
| `crypto.chacha20_poly1305_seal` / `_open` | 32 bytes | 12 bytes | 16 bytes |

Both return or consume `aead_sealed { ciphertext: bytes, tag: bytes }`; a
modified ciphertext, tag or associated data is `error(authentication_failed)`
and no plaintext is returned.

**A nonce must never repeat under one key.** One repeat in GCM exposes the
authentication key and the plaintext; in ChaCha20-Poly1305 it exposes the
keystream and the one-time MAC key. With random 96-bit nonces, NIST limits one
GCM key to about 2^32 messages. When nonce uniqueness cannot be guaranteed,
use a fresh key per message or derive one with HKDF, and see the extended-nonce
XChaCha20-Poly1305 that follows (`crypto.xchacha20_poly1305_seal`, 24-byte
nonce, provided by libsodium).

## Randomness

`crypto.random_bytes(length)` and `crypto.random_key(length)` draw from the
operating-system CSPRNG. `random.*` is **not** cryptographic and is never a key
source.

## The `secret` type

Key material is a `secret`, not `bytes`. A `secret`:

- cannot be interpolated, encoded as JSON, printed by `io.write_standard_*`,
  compared with `==`, ordered, hashed, or passed as a process argument or
  environment value — each of these is a static error;
- is created by `crypto.random_key`, or adopted explicitly with
  `crypto.secret_from_bytes`;
- is read only through `crypto.secret_to_bytes`, a deliberate export;
- is zeroized by `crypto.release`, which is idempotent; using a released secret
  is `error(released_secret)`.

Zeroization is best effort: the module wipes its own buffer, but a copy the
platform made internally cannot be reached, and material a script has already
printed is leaked.

## Errors

`crypto` functions return `result<_, error>` with these kinds: `released_secret`,
`invalid_key_length`, `invalid_nonce_length`, `invalid_length`,
`invalid_argument`, `invalid_format`, `authentication_failed`,
`unsupported_platform`.

## Platform

.NET 10.0.15 and OpenSSL 3.5.10 provide ML-KEM, ML-DSA, SLH-DSA, AES-GCM,
ChaCha20-Poly1305 and HKDF. Argon2id and XChaCha20-Poly1305 are not in either
library; they come from the system `libsodium` (`libsodium.so.23`, Debian
package `libsodium23`) through one adapter file. When the library is absent,
those two functions return `error(unsupported_platform)` and every other
primitive keeps working.

## Out of scope

- RSA in any form (Shor; NIST deprecates it after 2030 and disallows it after
  2035).
- Password *storage* by a bare hash: use `crypto.argon2id_hash` (libsodium,
  RFC 9106) when it is available.
- BLAKE3 and xxHash: not approved by a standards body (BLAKE3) and not a
  cryptographic hash at all (xxHash). If added later, they belong to a separate,
  explicitly non-approved namespace.
