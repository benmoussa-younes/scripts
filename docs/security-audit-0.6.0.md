# Security audit — Scripts 0.6.0

Date: 2026-12-08. Release 0.6.0, branch `work/0.6.0-final`. The findings below
are fixed before the release gate; the test names are the in-tree regression
net and the probes are the build-host campaign harness. The fixed findings are
marked **Fixed**; the historical G1/G2 items are named in the signed tag. The
final review binds the exact head sha. Kernel 6.12.118, Podman 5.4.2 rootless,
Debian bookworm/trixie
userland, glibc 2.34 floor (tested on bookworm 2.36 and trixie 2.41),
libsodium 1.0.18, OpenSSL 3.0/3.5 (host test CA).

The audit covers the 0.6.0 attack surface: the HTTP client and `network`
policy (including the origin-scoped cookie jar and automatic decompression),
offline CRL revocation, the process restriction and `process.run_script`, the
policy parser and transport, the audit, and the Landlock/seccomp/rlimit layers.
The register maps 108 CWE/OWASP risks to a test or a documented boundary; the
findings found by the campaigns are fixed with tests, and the accepted
boundaries are named.

## Method

The published Native AOT binary was run in a rootless Podman container built
from `debian:bookworm-slim`/`debian:trixie` with `ca-certificates`,
`libsodium23` and `libssl3`/`libssl3t64`, as uid 1000, read-only root, a `/tmp`
tmpfs and a writable audit mount. A local plain/TLS HTTP server and a test CA
supplied controlled responses; a second image contained a hard link to `dash`.
The batch harness also exercised the cookie jar, gzip/deflate/br decoding,
stacked/unknown encodings, raw `without_decompression()`, `Accept-Encoding`
ownership, the TLS 1.2 floor and 1.3 opt-in, wrong-SAN refusal, plain-HTTP refusal, network denial,
`process.run_script`, the literal-launcher check and `option`/`or exit`.

```sh
podman run --rm --network host --read-only \
  --tmpfs /tmp:rw,noexec,nosuid,size=64m --user 1000:1000 \
  -v $PWD/src/Scripts.App/bin/Release/net10.0/linux-x64/publish/scripts:/usr/local/bin/scripts:ro \
  -v /work:/work:ro -v /audit:/audit:rw -e SSL_CERT_FILE=/work/ca.pem \
  scripts-sandbox:0.6.0 run --no-warnings --profile /work/policy-http.json /work/http-ok.scs
```

A second image contains a hard link `/usr/local/bin/tool -> dash`; a local
plain/TLS Python server (ports 18080, 18443–18447) supplies controlled
responses; a test CA and certs cover 127.0.0.1, a wrong host and a self-signed
cert. The AOT xUnit suites (`HttpPolicyEndToEndTests`, `HttpTlsEndToEndTests`,
`HttpRevocationEndToEndTests`, `HttpCookieEndToEndTests`,
`HttpDecompressionEndToEndTests`, `PolicyEndToEndTests`,
`RunScriptEndToEndTests`, `Runtime.Tests`) are the in-tree regression net.

## Findings

| ID | Risk | Evidence | Status |
|---|---|---|---|
| F1 | **HTTPS→HTTP redirect followed with secret headers.** A 302 from `https://127.0.0.1:18443` to `http://127.0.0.1:18080` was followed; the server log shows `Authorization: super-secret` on the cleartext port. CWE-319/CWE-522, OWASP A02/A04. | campaign probe; e2e `An_https_redirect_to_http_is_refused_and_the_secret_stays_on_tls` | **Fixed**; plain HTTP is `invalid_url` |
| F2 | **Script-set `Host` bypassed the exact host policy.** A request to the allowlisted `127.0.0.1:18080` with `Host: evil.example` reached the server as `Host: evil.example`. CWE-441/CWE-20, OWASP A01/A05. | `http-host.scs`; server log; e2e `A_script_cannot_set_the_host_header` | **Fixed** in `8302833` |
| F3 | **Control characters in a header value were silently dropped.** `\u{1}` and `\u{7f}` values returned `ok 200` and the header never reached the server; only CR/LF/NUL were rejected. CWE-20/CWE-116, OWASP A03/A04. | `http-control.scs`, `http-del.scs`; e2e `A_control_character_in_a_header_value_is_invalid_request` | **Fixed** in `8302833` |
| F4 | **Hard link to a launcher bypassed the basename guard.** `/usr/local/bin/tool` (hard link to `dash`) was allowed and printed `hardlink-shell`; the guard checked the basename, the symlink target and the ELF interpreter, not the inode. CWE-59/CWE-693, OWASP A01/A04. | `policy-hard.json`, `hardlink.scs` in `scripts-sandbox-hard`; unit `A_program_that_is_a_hard_link_to_the_running_binary_is_refused` | **Fixed**: a hard link to a known launcher or the running binary is refused; other multi-link programs are allowed |
| F5 | **`SSL_CERT_FILE` is process-wide.** A policy whose `environment.allow` omits `SSL_CERT_FILE` still trusted the CA named by the launcher's variable (`http-env` returned `ok 200`). CWE-295/CWE-426. | `A_tls_request_without_the_trust_store_allowance_does_not_trust_the_launcher_ca`; `docs/adr/0002-http.md` | **Fixed**: both trust-store variables are cleared after policy load and before the sandbox and first handshake; a policy opts in through `environment.allow` |
| F6 | **Baseline reads precede the policy roots.** `/etc/passwd` was always readable (882 bytes) and `/etc/group`, `/etc/nsswitch.conf`, `/etc/ssl/certs` were baseline reads. CWE-200/CWE-732. | `Policy_denies_the_user_and_group_databases_by_default`, `Policy_allows_the_user_and_group_databases_when_declared`; `docs/policy.md` | **Fixed**: the user/group databases are not baseline, and the system trust store is a baseline read only when `network` is enabled; a lookup that needs the databases declares them in `filesystem.read` |
| F7 | **A renamed/copied launcher is not detected.** A copy of `dash` named `tool` was an ordinary allowed file; the policy owner had to vet every `process.allow` path, and a path could be replaced after load. CWE-693. | `Policy_with_a_copied_launcher_is_allowed_only_with_its_exact_pin`, `Policy_denies_a_replaced_executable_after_load`; `docs/adr/0004-process.md` | **Fixed**: policy schema 2 pins every allowed program by SHA-256; the launcher re-verifies the launched file before it applies the sandbox |
| F8 | **Audit forgery by a script with write access to the audit file.** A policy that grants write to the audit directory lets the script append arbitrary JSON lines. CWE-117/CWE-778. | `Policy_with_audit_inside_a_write_root_is_refused`, `Policy_refuses_an_audit_file_inside_a_write_root` | **Fixed**: a policy whose audit path is inside a `filesystem.write` root is refused |
| F9 | **Certificate revocation was not checked.** The chain and hostname were verified; a revoked cert signed by a trusted CA would have been accepted. CWE-299. | `HttpRevocationEndToEndTests`; ADR 0007 | **Fixed**: `network.tls.revocation: "offline"` with `network.tls.crl` and `revocation_required`; a revoked leaf or intermediate is `tls_failed` before the request. There is no OCSP or online fetch. |
| F10 | **A non-ASCII request-header value returned an opaque `response_failed`.** `café` was accepted by `IsValidValue` but rejected by the .NET writer at send time; the request never reached the server and the error was not `invalid_request`. CWE-20/CWE-116. | campaign probe; e2e `A_non_ascii_header_value_is_invalid_request` | **Fixed**: printable ASCII + HTAB only |
| F11 | **`CONNECT` returned an opaque `response_failed`.** `CONNECT` is not a normal request method and `HttpClient` refuses it; the client should type it as `invalid_request` before the network. CWE-20. | campaign probe; e2e `The_connect_method_is_invalid_request` | **Fixed** |
| F12 | **Unbounded captured child output caused an OOM crash.** `yes`/`seq` stdout filled the capture buffer; a 128 MiB container died in `BufferingSink.Append` with exit 139. CWE-400/CWE-770. | pre-fix Podman probe; e2e `A_captured_child_over_the_output_limit_is_too_large`, `A_spawned_child...`, `A_pipeline...`, `A_parallel...`, `A_run_script_child...` | **Fixed**: `limits.captured_output_bytes` (default 8 MiB/stream), typed `too_large`, child killed |
| F13 | **`run_script` recursion had no depth cap, and killing a child under Landlock crashed the parent when `/proc` was unreadable.** The output-cap probe exposed `ProcessTree` throwing `UnauthorizedAccessException`; recursion reached the kernel’s nesting limit. CWE-400/CWE-703. | e2e `A_run_script_chain_reaches_the_depth_limit`; Podman 256 MiB recursion probe | **Fixed**: depth 8, `ProcessTree` falls back to the process group |
| F14 | **A writable executable path bypassed `process.allow`.** A policy whose `filesystem.execute` path was inside a `filesystem.write` root let a script overwrite the allowed binary and run arbitrary code under the path. CWE-732/CWE-269. | Writable-exec probe; unit `Policy_with_an_execute_path_inside_a_write_root_is_refused` | **Fixed**: an execute path under a write root refuses the policy; a multi-hardlink allowed program is refused at launch when a write root exists |
| F15 | **Argon2id PHC parameters were unbounded.** A stored hash with `m=262144` allocated 256 MiB on verify; `argon2id_hash` allowed 1 GiB and 1,000,000 iterations. CWE-400/CWE-770. | Argon2 RSS probe; corpus `native.scs` oversized hash/PHC cases | **Fixed**: hash and verify share a 64 MiB, 10-iteration cap; verify also bounds the PHC parallelism at 4 lanes, and an oversized PHC is `invalid_format` |
| F16 | **A 307/308 redirect across an allowed port forwarded the request body.** A POST body with a credential reached a second allowed port when the host was unchanged. CWE-201/CWE-522. | Two-port 307 probe; e2e `A_body_bearing_redirect_across_ports_is_refused` | **Fixed**: a body-bearing redirect that changes origin is `redirect_refused`; a body drop also drops content headers |
| F17 | **`run_inherit` descendants can outlive the direct child.** The captured-child process group is not used by `run_inherit`, and `/proc` is denied under Landlock. | `SandboxBrokerEndToEndTests` (normal and `--json-out`); ADR 0010 | **Fixed**: the trusted broker thread starts before Landlock/seccomp and runs each policy child in a per-child user + PID namespace; a `setpgid`/double-fork descendant dies when namespace PID 1 exits |
| F18 | **No aggregate memory or wall-clock limit.** Per-process rlimits do not compose; a sleep loop uses no CPU and a large list has no policy memory bound. CWE-400/CWE-770. | run-cgroup probes; `RunCgroup` tests; `docs/policy.md` limits note | **Fixed**: a delegated cgroup v2 run cgroup applies `memory.max`, `memory.swap.max=0` and `pids.max`; `memory_bytes`/`wall_seconds` fail closed when the cgroup is unavailable |
| F19 | **`clone(CLONE_NEWUSER)` is not filtered.** The hardening filter covered `unshare`/`setns`; a clone-flag check was missing. | clone probe; `HardeningSyscalls` unit tests | **Fixed**: the hardening seccomp filter checks the namespace flags on `clone`/`clone3` |

## 0.6.0 closure

The final branch closes the remaining register items:

- **F5** — the trust store is explicit. `SSL_CERT_FILE` and `SSL_CERT_DIR` are
  cleared after policy load and before the sandbox and the first handshake
  unless `environment.allow` names them; a custom CA path must also be in
  `filesystem.read`. The regression pair is the no-allow `tls_failed` and the
  allow success in `HttpTlsEndToEndTests`.
- **F6** — the baseline is the loader, not the user database. `/etc/passwd`,
  `/etc/group` and `/etc/nsswitch.conf` are no longer baseline; the system
  trust store (`/etc/ssl/certs`, `/etc/ssl/openssl.cnf`) is added only when
  `network` is enabled. `system.user_name` falls back to the numeric uid and a
  name-to-id lookup needs the databases in `filesystem.read`.
- **F7** — policy schema 2 pins every `process.allow` entry by SHA-256. A
  string entry, a missing pin, a non-regular/non-executable file or a mismatch
  refuses the policy with `SCRIPTS-RUNTIME-0023`; the namespace launcher
  re-verifies the launched file before it applies the sandbox, closing the
  replace-after-load window.
- **F8** — an audit path inside a `filesystem.write` root refuses the policy.
- **#54/#55** — the policy file is capped at 1 MiB, JSON depth at 64 and every
  string array at 4096 entries, in the file and the inherited transport; the
  transport payload is capped too.
- **#49** — reviewed with evidence, no product timing surface. `SecretValue`
  equality is reference identity, so `crypto.secret` is never compared byte
  by byte; public `bytes` use `SequenceEqual`; Argon2id verification is
  libsodium, HMAC/Ed25519/ML-DSA/SLH-DSA verification and TLS/CRL signature
  checks are library-timed; HTTP secret header values are copied, never
  compared; cookie name/path/host equality is not secret material. There is no
  accepted open timing finding.
- **#83** — covered by `Policy_denies_a_replaced_executable_after_load`: a file
  replaced after load cannot run under the old pin.
- **F17** — a policy child runs in a per-child user + PID namespace; a
  `setpgid`/double-fork descendant dies with namespace PID 1.
- **G1/G2** — historical published artefacts that cannot be changed without
  rewriting public history; the signed `v0.6.0` tag message records them. G3 is
  the release act (A1/A2), not a code finding.

The policy rules at this head are: schema 2; an explicit trust store;
`/usr`, `/lib`, `/lib64`, `/etc/ld.so.cache`, `/etc/localtime` and
`/dev/urandom` as the baseline; the network trust store only with `network`;
the user/group databases only in `filesystem.read`; the audit outside every
write root; and a content pin on every allowed program. No register item is
`PLANNED` or an accepted open finding.

## HTTPS feature matrix (campaign probes at 8302833, 9d0510e and the final 0.6.0 head)

| Feature | Result |
|---|---|
| Methods | GET, POST, PUT, PATCH, DELETE, HEAD, OPTIONS, TRACE, PROPFIND, PURGE sent; server echoed them. `CONNECT` is `invalid_request` (F11). |
| Request bodies | POST/PUT/PATCH/DELETE bodies delivered; `HEAD`/`GET` empty; `http.post` body tested. |
| Status classes | 200–999 returned as `ok` with the exact status; 204/304 empty body; 3xx without `Location` returned as `ok`; 4xx/5xx returned as `ok` with body; 599/999 returned as `ok`. |
| Informational | `100 Continue` and `103 Early Hints` consumed, final 200 returned; `101 Switching Protocols` returned as status 101 with an empty body. |
| Redirects | 301/302/303 turn POST into GET and drop the body; 307/308 preserve POST and the body; cross-host/loop/downgrade refused. |
| Request headers | ASCII, empty, HTAB and repeated names work; repeated names are combined as `one, two`; non-ASCII is `invalid_request` (F10). |
| Response headers | Repeated fields joined with `, `; empty, HTAB and UTF-8 values preserved in the map; the map also carries the server's `Set-Cookie` fields. |
| Cookies | Off by default; `network.cookies` enables an exact scheme/host/port, host-only, bounded memory jar; a script `Cookie` header is `invalid_request`; the audit carries no cookie name or value. |
| Decompression | On by default for gzip, deflate and br; the decompressed body is the bound; decoded responses drop `Content-Encoding` and `Content-Length`; stacked or unknown encodings are `response_failed`; `without_decompression()` returns raw bytes. |
| Forbidden headers | `Host`, `Content-Length`, `Transfer-Encoding`, `Connection`, `Proxy-Connection`, `Upgrade`, `Expect` are `invalid_request`. The client owns `Cookie` and, while decoding, `Accept-Encoding`. |
| TLS | 1.2 floor, 1.3 opt-in; wrong-SAN/self-signed `tls_failed`; offline CRLs revoke a leaf or intermediate (F9 fixed); no OCSP or online fetch. |
| Plain HTTP | `invalid_url` before any socket; HTTPS-only (F1/F10). |


## The 108-item register

Status: **PASS** = probed or covered by an existing test, no finding;
**FIXED** = finding closed by a 0.6.0 commit and its regression test;
**COVERED** = in-tree suite, not rerun in Podman; **REVIEWED** = the
comparison surface was reviewed with evidence and no product code change is
needed; **PUBLIC HISTORY** = a historical item that cannot be fixed without
rewriting published history and is named in the signed tag.
OWASP codes are Top 10 2021 (`A01`–`A10`) and API Top 10 2023 (`API1`–`API10`).

### HTTP request, URL and response (1–20)

| # | CWE | OWASP | Attack / control | Result |
|---|---|---|---|---|
| 1 | CWE-918 | A10/API7 | SSRF by URL host | PASS — exact pin, `network_denied` |
| 2 | CWE-441 | A01 | `Host` header confused deputy | **FIXED F2** |
| 3 | CWE-20 | A03 | URL parser confusion (userinfo, IDN, dot) | PASS/COVERED |
| 4 | CWE-93 | A03 | CRLF in path/query | PASS — percent-encoded, no header |
| 5 | CWE-113 | A03 | Response splitting | PASS — .NET parser |
| 6 | CWE-444 | A03 | Request smuggling (CL/TE) | PASS — framing headers forbidden |
| 7 | CWE-444 | A03 | Response smuggling (CL+TE) | PASS — 200/0, client is not a proxy |
| 8 | CWE-400 | A04/API4 | 1 MiB+ request body | PASS — `invalid_request` before connect |
| 9 | CWE-400 | A04/API4 | 9 MB response body | PASS — `body_too_large` |
| 10 | CWE-770 | A04/API4 | Chunked body at the 1 MiB boundary | PASS — exact 1,048,576 accepted |
| 11 | CWE-400 | A04/API4 | Slow headers (slowloris) | PASS — `timeout` |
| 12 | CWE-400 | A04/API4 | Slow body after headers | COVERED — token bounds `ReadBoundedAsync` |
| 13 | CWE-601 | A01 | Open cross-host redirect | PASS — `redirect_refused`, no second connection |
| 14 | CWE-601 | A01 | Redirect loop | PASS — `redirect_refused` |
| 15 | CWE-319 | A02 | HTTPS→HTTP downgrade | **FIXED F1** |
| 16 | CWE-522 | A02 | Secret header on origin change | **FIXED F1/F2** — port/host/scheme drop |
| 17 | CWE-200 | A01 | Secret in URL/audit/error | PASS — audit host/port/method/status only |
| 18 | CWE-200 | A01 | URL userinfo leak | PASS — stripped from request and final URL |
| 19 | CWE-346 | A01 | Origin validation on redirect | **FIXED F1/F2** |
| 20 | CWE-20 | A03 | Method token / CONNECT | PASS — token check; `CONNECT` is `invalid_request` |

### Headers, TLS and DNS (21–40)

| # | CWE | OWASP | Attack / control | Result |
|---|---|---|---|---|
| 21 | CWE-93 | A03 | Header name/value injection | PASS — token + CR/LF/NUL |
| 22 | CWE-116 | A03 | Control/non-ASCII header values | **FIXED F3/F10** |
| 23 | CWE-113 | A03 | Host override | **FIXED F2** |
| 24 | CWE-319 | A02 | Cleartext TLS downgrade | **FIXED F1**; plain HTTP disabled |
| 25 | CWE-295 | A02 | Untrusted/self-signed chain | PASS — `tls_failed` |
| 26 | CWE-297 | A02 | Hostname mismatch | PASS — wrong-SAN cert `tls_failed` |
| 27 | CWE-298 | A02 | Expired certificate | **FIXED D1** — `An_expired_server_certificate_is_tls_failed` |
| 28 | CWE-299 | A02 | Revoked certificate | PASS — offline CRL; revoked leaf or intermediate `tls_failed` (F9 fixed) |
| 29 | CWE-326 | A02 | TLS 1.0/1.1 | PASS — 1.2 floor; 1.3 opt-in |
| 30 | CWE-327 | A02 | Weak cipher suite | COVERED — OpenSSL 3 defaults |
| 31 | CWE-319 | A02 | TLS 1.3 floor bypass | PASS — 1.2-only server `tls_failed` |
| 32 | CWE-522 | A02 | CA trust injection via `SSL_CERT_FILE` | **FIXED F5** — opt-in `environment.allow` |
| 33 | CWE-426 | A05 | Untrusted trust-store search path | **FIXED F5** — `SSL_CERT_DIR` is cleared too |
| 34 | CWE-427 | A05 | Uncontrolled `PATH` for allowed programs | PASS — exact canonical allowlist |
| 35 | CWE-350 | A09 | Reverse-DNS trust | PASS — forward pin only |
| 36 | CWE-367 | A10 | DNS rebinding | COVERED — resolved once at policy load |
| 37 | CWE-918 | A10/API7 | DNS name resolving to a private IP | PASS — policy refused, 253 |
| 38 | CWE-400 | A04 | Thousands of response headers | PASS — 2000 accepted, .NET limit |
| 39 | CWE-20 | A03 | Duplicate `Host` / framing header | **FIXED F2** |
| 40 | CWE-20 | A04 | Cookie jar / proxy inheritance | PASS — BCL cookie jar disabled; the opt-in jar is manual and origin-scoped (HTTP batch) |

### Secrets, audit and errors (41–50)

| # | CWE | OWASP | Attack / control | Result |
|---|---|---|---|---|
| 41 | CWE-532 | A09 | Secret in logs | PASS — audit excludes URL/headers |
| 42 | CWE-117 | A09 | Log injection | COVERED — JSON encoder, validated fields |
| 43 | CWE-778 | A09 | Insufficient logging | PASS — policy/process/HTTP events |
| 44 | CWE-209 | A09 | Error message leaks URL/secret | PASS — reasons omit both |
| 45 | CWE-312 | A02 | Cleartext secret storage | PASS — no storage; secret type |
| 46 | CWE-522 | A02 | Released secret in a header | COVERED — `invalid_request` |
| 47 | CWE-200 | A01 | Secret printed by the script | PASS — non-interpolable secret |
| 48 | CWE-798 | A05 | Hardcoded credentials | PASS — none; REUSE scan |
| 49 | CWE-208 | A02 | Timing side channel | **REVIEWED** — no product secret-byte comparison; `SecretValue.Equals` is reference identity, password and MAC verification are libsodium/OpenSSL |
| 50 | CWE-345 | A08 | Audit tampering | **FIXED F8** — audit refused inside a write root |

### Policy, transport and sandbox plumbing (51–70)

| # | CWE | OWASP | Attack / control | Result |
|---|---|---|---|---|
| 51 | CWE-20 | A05 | Malformed policy JSON | PASS — 253, fail closed |
| 52 | CWE-20 | A05 | Negative limits | PASS — 253 |
| 53 | CWE-20 | A05 | Unknown/missing policy fields | PASS/COVERED — fail closed |
| 54 | CWE-1284 | A05 | Huge/deep policy arrays | **FIXED** — depth 64 and 4096 entries per array, file and transport |
| 55 | CWE-400 | A04 | Huge policy file | **FIXED** — 1 MiB policy file cap before allocation |
| 56 | CWE-59 | A05 | Write root is a symlink | PASS — 253, `SCRIPTS-RUNTIME-0023` |
| 57 | CWE-61 | A01 | Symlink to a launcher | PASS — `launcher_refused` |
| 58 | CWE-367 | A01 | Policy TOCTOU | PASS — read once; rewrite e2e |
| 59 | CWE-367 | A01 | Child re-reads the policy | PASS — transport, no re-read |
| 60 | CWE-345 | A08 | Policy digest | PASS — SHA-256 header |
| 61 | CWE-347 | A08 | Policy authenticity | PASS — digest + sealed memfd |
| 62 | CWE-354 | A08 | Policy integrity after spawn | PASS — F_SEAL_* |
| 63 | CWE-377 | A05 | Insecure temporary policy file | PASS — memfd, `MFD_ALLOW_SEALING` |
| 64 | CWE-400 | A04 | Policy fd read/DoS | COVERED — bounded transport |
| 65 | CWE-403 | A04 | Policy/audit fd leak | PASS — closed after spawn |
| 66 | CWE-404 | A04 | Resource shutdown | COVERED — `using`/dispose |
| 67 | CWE-772 | A04 | Missing release | COVERED — stream disposal |
| 68 | CWE-269 | A01 | Privilege escalation | PASS — Landlock/seccomp |
| 69 | CWE-250 | A05 | Unnecessary privilege | PASS — uid 1000, no root |
| 70 | CWE-732 | A05 | Permissions | PASS — rlimits, Landlock |

### Process and `run_script` (71–90)

| # | CWE | OWASP | Attack / control | Result |
|---|---|---|---|---|
| 71 | CWE-78 | A03 | Shell/command injection | PASS — no shell, typed request |
| 72 | CWE-88 | A03 | NUL/argument truncation | PASS — `invalid_argument` |
| 73 | CWE-78 | A03 | Literal launcher | PASS — checker `SCRIPTS-PROCESS-0001`, exit 251 |
| 74 | CWE-78 | A03 | Computed launcher | PASS — `launcher_refused` under policy |
| 75 | CWE-59 | A01 | Symlink to a launcher | PASS — `launcher_refused` |
| 76 | CWE-59 | A01 | Hard link to a known launcher/running binary | **FIXED F4** |
| 77 | CWE-693 | A01 | Copied/renamed launcher | **FIXED F7** — exact SHA-256 pin |
| 78 | CWE-78 | A03 | Shebang program | PASS — `script_launcher_refused` |
| 79 | CWE-78 | A03 | Launcher `PT_INTERP` | COVERED — guard + tests |
| 80 | CWE-22 | A01 | `run_script` traversal | PASS — `permission_denied` |
| 81 | CWE-22 | A01 | `..` in the child path | PASS — same |
| 82 | CWE-73 | A01 | External path control | PASS — policy roots + Landlock |
| 83 | CWE-367 | A01 | Executable TOCTOU | **COVERED** — `Policy_denies_a_replaced_executable_after_load`; the launcher re-verifies the pin before it applies the sandbox |
| 84 | CWE-400 | A04 | Fork bomb via allowed program | PASS/COVERED — `RLIMIT_NPROC` |
| 85 | CWE-674 | A04 | Unbounded `run_script` recursion | **FIXED F13** — depth 8 |
| 86 | CWE-835 | A04 | Infinite loop | COVERED — `RLIMIT_CPU` |
| 87 | CWE-416 | A04 | Use-after-free (native) | COVERED — managed AOT |
| 88 | CWE-787 | A04 | Out-of-bounds | COVERED — managed AOT |
| 89 | CWE-190 | A04 | Integer overflow | COVERED — checked conversions |
| 90 | CWE-134 | A03 | Format string | PASS — no printf-style API |

### Kernel layers and filesystem (91–100)

| # | CWE | OWASP | Attack / control | Result |
|---|---|---|---|---|
| 91 | CWE-693 | A01 | `unshare` namespace | PASS — `Operation not permitted` |
| 92 | CWE-693 | A01 | `mount` | COVERED — seccomp |
| 93 | CWE-693 | A01 | `ptrace` | COVERED — seccomp |
| 94 | CWE-693 | A01 | Keyring | COVERED — seccomp |
| 95 | CWE-693 | A01 | `io_uring` | COVERED — seccomp |
| 96 | CWE-693 | A01 | `bpf` | COVERED — seccomp |
| 97 | CWE-200 | A01 | `/etc/shadow` | PASS — `permission_denied` |
| 98 | CWE-200 | A01 | Baseline `/etc/passwd` | **FIXED F6** — declared read root only |
| 99 | CWE-59 | A01 | Write outside the roots | PASS — `permission_denied` |
| 100 | CWE-770 | A04 | Captured-output OOM / fd exhaustion | **FIXED F12** for output; `RLIMIT_NOFILE` for fds |

### HTTP state and decoding (101–108)

| # | CWE | OWASP | Attack / control | Result |
|---|---|---|---|---|
| 101 | CWE-1275 | A01 | Cookie tossing / origin confusion | PASS — exact scheme/host/port, host-only `Domain`, two-host/two-port and redirect tests |
| 102 | CWE-1004 | A01 | `HttpOnly` / cookie prefixes | PASS — `__Host-`, `__Secure-` and `SameSite=None` rules; `HttpOnly` has no script API |
| 103 | CWE-400 | A04 | Cookie jar growth | PASS — total count and byte bounds, LRU eviction, an oversize cookie is ignored |
| 104 | CWE-200 | A09 | Cookie in the audit | PASS — host/port/method/status/kind only; no cookie name or value |
| 105 | CWE-400 | A04 | gzip/Brotli bomb | PASS — 64 MiB bomb against a 1 MiB decoded bound; no OOM |
| 106 | CWE-436 | A03 | Stacked/unknown encoding | PASS — `Content-Encoding` left after decoding is `response_failed` |
| 107 | CWE-20 | A03 | `Accept-Encoding` ownership | PASS — `invalid_request` while decoding is on; raw bytes and a script header when off |
| 108 | CWE-299 | A02 | Revocation | PASS — offline CRL; revoked leaf/intermediate `tls_failed` before the request |

## Residual risks and next acts

1. **F5 / F6 / F7 / F8** are fixed, not accepted boundaries: the trust store
   is opt-in, the baseline is narrowed, allowlisted binaries are content-pinned
   and the audit cannot live in a write root.
2. The slow-body and expired-certificate regressions are in the HTTP suites
   (D1); the revoked-intermediate, informational-status, option and TOCTOU
   regressions are in the same final gate.
3. The full gate and the heavy suite are recorded at the final head; the F12/F13
   probes are in the build-host campaign harness, and the in-tree e2e tests are
   the regression net. The review record binds the head sha.
4. The Podman harness is a build-host test tool, not part of the shipped tree.
5. F17 is fixed by the broker thread and the per-child user + PID namespace
   (ADR 0010); `SandboxBrokerEndToEndTests` is the safe regression. A host
   without unprivileged user namespaces or util-linux `unshare` fails a policy
   child launch closed.
6. The aggregate memory and wall-clock limit is the delegated cgroup v2 run
   cgroup (F18); a policy that requests `memory_bytes` or `wall_seconds` where
   the cgroup is not writable is refused, not silently weakened.
7. The hardening seccomp program checks the namespace flags on `clone` and
   `clone3` (F19); `unshare`/`setns` stay denied.
8. An absent cookie `Path` uses the RFC 6265 default path (C2/L8); header names,
   values, count and URL length are capped (C3/L11); a loader variable in a
   policy environment is refused (C4/L16); `RLIMIT_NPROC` remains per-uid, and
   the run cgroup `pids.max` is the per-run bound when it is available.
