# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [0.8.1] - 2026-12-20

### Added

- Runnable `samples/` directory with one folder per feature type, covering
  language basics, modules, stdlib, process, CLI, parallel, crypto, HTTP,
  system, effects (`check --effects`) and capability policies
  (`run --profile`), with expected outputs and a gate verifier.
- `samples/15-effects` and `samples/16-policy` pin the exact
  `check --effects` manifests and show a Landlock/seccomp policy with allowed
  workspace reads and denied outside access.

### Changed

- Expand the README description: language purpose, process and capability
  model, and section structure; move release verification out of Samples and
  align Contributing with `CONTRIBUTING.md`.
- Packaging and release checks no longer require a per-release status sentence
  in the README; the release helper updates only the versioned install
  commands.
- Refresh the Debian description and man page for the current surface.

## [0.8.0] - 2026-12-19

### Added

- `filesystem.for_each_chunk`, `filesystem.for_each_line_bounded`,
  `filesystem.for_each_entry` and `filesystem.hash_file` for bounded streaming
  reads, streaming directory walks and streamed digests.
- `environment.get_secret`, `filesystem.read_secret_file` and
  `io.read_standard_input_secret` to load secret material without a renderable
  string.
- `json.encode_bytes`, `json.decode_bytes`, `json.decode_file`,
  `json.encode_file`, `json.encode_pretty_file` and
  `json.for_each_document_file` for byte, file and newline-delimited JSON
  workflows.
- `crypto.pbkdf2_hmac_sha1` for legacy WPA-PSK interoperability.
- `http.request_to_file` writes a response body atomically to a file without
  buffering it in memory.

### Changed

- JSON decoding checks number ranges in a single pass and enforces
  `maximum_json_bytes` and `maximum_json_nodes`; encoding builds UTF-8 bytes
  directly, including the indented file form.
- File reads share the regular-file opener, check interruption during long
  reads and enforce the policy read roots before opening.
- The HTTP client reuses one handler and client per run and decompression mode,
  caps response header length explicitly and streams bounded reads with a
  larger buffer.
- AEAD, HKDF, PQC imports and Argon2id use spans or zeroize temporary key
  copies; `bytes.constant_time_equal` compares word-sized constant-time
  chunks.
- Read buffers cap growth at the read limit plus one byte, secret reads size
  and zeroize their buffers, and HTTP downloads check interruption through
  the commit.
- The interpreter keeps scope slots inline, caches standard calls per thread,
  dispatches member and module calls from checked targets, uses positional
  call fast paths and skips copying fresh streaming callback values. JSON
  pretty output writes through one buffer, the JSON reader reuses
  duplicate-key sets per depth, record field names and user-record JSON tables
  are cached, `list.distinct` uses a hash set and `string.index_of` has an
  ASCII fast path.
- Closure-free function and lambda calls pool scopes and parameter bindings
  per thread and cache resolved direct targets. JSON encoding writes values
  directly to UTF-8, pure list callbacks skip receiver snapshots,
  `string.split` is single-pass, ASCII case conversion and directory name
  sorting have fast paths.

### Fixed

- `describe` publishes the crypto error kinds in the closed `error.kind` set,
  and `check --effects` records literal paths for JSON and HTTP file
  functions. `help`, the man page, `describe` group notes and `explain`
  templates match the current command, option and stdlib surface.

## [0.7.3] - 2026-12-19

### Fixed

- The crypto module loads libsodium from whichever numbered soname is
  installed (`libsodium.so.23` on trixie, `libsodium.so.26` on forky) instead
  of a hard-coded `libsodium.so.23`, and the Debian package depends on
  `libsodium23 | libsodium26`.

## [0.7.2] - 2026-12-19

### Changed

- Core is pinned to v0.5.0.
- The Verdant Signal palette name is removed from names and documentation.
- CI drops the benchmark from the release workflow, pins the CodeQL actions
  together and adds CONTRIBUTING; the legacy mark document leaves the licence
  allowlist and the metadata uses the owner contact address.

### Fixed

- `scripts describe` publishes record patterns, enum patterns, `let` record
  destructuring and the parser's newline separators; a conformance test guards
  the published grammar and the 310-entry catalogue count.

## [0.7.1] - 2026-12-10

### Changed

- CI pins the Debian container image by digest, verifies the .NET installer,
  uses the minimal container capabilities and runs the Landlock policy tests
  instead of skipping them.
- The man page is checked against `scripts --help`, and the dependency SBOM
  namespace carries the release version.

### Fixed

- The gate creates its log and lock directories natively, so the release
  benchmark runs on a host whose coreutils are hard-linked to a launcher.
- The release evidence check reads the source archive Core at
  `build-dependencies/core`, matching the archive layout.

## [0.7.0] - 2026-12-10

### Added

- The process target kind model (ADR 0011): a resolved target is classified at
  launch as an ELF binary, a `.scs` script, or an interpreter. A `.scs` file is
  a child of the running interpreter; under a policy it carries the parent
  policy, audit and depth, and `process.run_inherit` shares its streams.
- The running `scripts` binary is the house interpreter, recognised by file
  identity: a literal `scripts` is accepted; its `run` mode is the script child;
  its `check`, `format`, `explain`, `describe`, `version` and `help` modes are
  trusted self modes that execute no program, and run under the
  launcher-applied policy when a profile is active.
- `--script-child` and `--run-script-depth` are the hidden options of a script
  child without a profile; the depth cap is 8 in both modes.

### Changed

- `SCRIPTS-LINT-0004` is retired: a computed program has no statically knowable
  kind, so the runtime classifies it. The checker refuses only a literal
  interpreter or launcher basename (`SCRIPTS-PROCESS-0001`); a computed
  interpreter is `launcher_refused` at run time.
- A `.scs` target is resolved from the effective working directory (the old
  `run_script` resolved from the parent script's directory); use
  `process.script_path().parent()` or `with_working_directory` for the old
  base.
- The policy is loaded, the audit opened and the sandbox applied **before** the
  entry and its imports are read; a parse-error excerpt cannot print a file
  outside the read roots.
- The native binary targets the x86-64-v3 baseline (AVX2, Haswell 2013+); a
  pre-AVX2 CPU is refused at startup. The README compatibility section states
  the floor.
- The namespace broker, the script child and the cgroup janitor start
  `/proc/self/exe`; the broker passes the running image to `unshare` as an
  inherited descriptor, so a writable binary path cannot be replaced before
  the launcher execs it.
- The README follows the standard README structure and states the project's
  positioning: a checked glue language for Linux automation, not a competitor
  to Bash, Python, Go or Rust. Install, upgrade, uninstall, checksums, exit
  codes, limits, compatibility and the source build are documented against the
  shipped CLI.
- The capability-policy, compatibility and process-target contracts are
  summarised in the README and AGENTS.md.
- `scripts <command> --help` prints the help; `explain` escapes control
  characters and carries `exit_code` and `success` in its JSON document;
  `--errors-json` and `--json-out` are documented as mutually exclusive.
- The benchmark baseline is the public `v0.6.0` tag and clones its own pinned
  Core; the release workflow runs the benchmark; the SBOM `Created` derives
  from `SOURCE_DATE_EPOCH`; the source tarball ships Core under
  `build-dependencies/core`.

### Removed

- `process.run_script` and `process.run_script_inherit` (`SCRIPTS-TYPE-0068`
  names `process.run(process.request("child.scs", …))`); a `.scs` script needs
  no `process.allow` entry.
- The scripts gate's Python and bash process targets: `aot-tests`,
  `aot-self-test`, `script-helpers`, `version` and `bench` are `.scs`; the
  local `reuse` check is a `.scs` licence check and the official `reuse lint`
  runs in CI.
- The `docs/` directory (ADRs, policy, HTTP, crypto, release, governance and
  the security audits) is removed from the repository and ignored. The records
  remain only in the git history and the source archives of earlier releases;
  future source archives no longer carry them.

### Fixed

- A non-scripts `#!` program is refused with or without a policy; a `.scs`
  script is the only script form. `scripts` itself is no longer a launcher:
  a literal `scripts` is not `SCRIPTS-PROCESS-0001`; a copy named `scripts` is
  `launcher_refused`, and a neutral-name copy runs as an ELF.
- A busybox/toybox applet hard link under a non-launcher basename (`cat`,
  `sleep`, `pwd`, …) is a binary; a basename that begins with the multicall
  launcher name (`busyboxx`, `toyboxx`) is the multiplexer and is refused, as
  is a hard link to a shell, interpreter, the running `scripts` binary or the
  loader.
- The MIT text is restored as `LICENSE.DOTNET`, and `util-linux` is listed in
  `THIRD-PARTY`.
- `scripts describe` no longer cites `docs/` or the deleted ADRs; the
  documentation-truth test checks README, AGENTS and CHANGELOG.
- The man page exit status says `1-255` like `--help`; the README no longer
  claims shell/Python comparisons; the tarball comments match
  `build-dependencies/core`.

## [0.6.0] - 2026-12-07

### Added

- `option<T>` with `some`/`none`, exhaustive `match`, `is_some`, `is_none`,
  `value_or`, `?` propagation and `or exit(code)` / `or exit(code, message)`;
  `json.encode` renders `some(v)` as `v` and `none` as `null`, and a record
  field decodes an absent or `null` field to `none` and a present value to
  `some(v)`.
- `http`: a typed HTTPS client (HTTP/1.1, TLS 1.2 floor, 1.3 opt-in) — `http.new_request`,
  `http.header`, `http.request`, `http.get`, `http.post`, `http.put`,
  `http.patch`, `http.delete`, `http.head`, `http.options` and the
  `http_request` copy methods, with the `http_request`, `http_header` and
  `http_response` records and nine HTTP `error.kind` values. Only `https://` URLs
  are accepted; a plain `http://` URL is `invalid_url`. A non-2xx status is
  `ok` with the status in the response; 301, 302, 303, 307 and 308 with a
  `Location` are the redirects. A run without a profile, or a host and port
  outside the policy, is `network_denied` before any socket is opened.
- The `network` policy object: an exact host/port allowlist, DNS
  pinned at policy load with non-public address refusal, a TLS 1.2 floor with
  1.3 opt-in, connect and total timeouts, a response body bound, redirects with
  cross-host off by default, and no proxy. Landlock TCP port rules (ABI 4) and
  a split seccomp filter enforce the kernel layer.
- An origin-scoped cookie jar, off by default: `network.cookies` enables it
  with a total count and byte bound, cookies are host-only and scoped to the
  exact scheme, host and port, and a script-set `Cookie` header is
  `invalid_request` while the jar is on.
- Automatic response decompression, on by default: `gzip`, `deflate` and
  `br`; `network.decompression` selects a subset or disables it,
  `http_request.without_decompression()` returns the raw bytes for one
  request, the decompressed body is the bound, and a stacked or unknown
  `Content-Encoding` is `response_failed`.
- Offline certificate revocation: `network.tls.revocation: "offline"` with
  `network.tls.crl` (signed PEM or DER CRLs inside the read roots, at most
  16 MiB) and `network.tls.revocation_required`; a revoked leaf or
  intermediate is `tls_failed` before the request is sent. There is no OCSP
  and no online fetch.
- `process.run_script` and `process.run_script_inherit`: a `.scs` child run by
  the same binary with the parent's validated policy carried in an inherited
  descriptor — no policy file re-read, no DNS, `${workspace}` pinned, captured
  or inherited streams, and an inherited audit descriptor.
- The launch guard: under a policy, a program under `/proc`, a launcher, the
  dynamic loader, libc, a shebang program or an ELF with a launcher
  `PT_INTERP` is refused; the `process` error kinds `launcher_refused` and
  `script_launcher_refused`.
- The `process` error category and `SCRIPTS-PROCESS-0001`; the CLI
  `SCRIPTS-CLI-0018` when `--profile` and the internal inherited-policy
  descriptor are combined.
- `release.scs next` refuses to rename a released Debian changelog entry or a
  released CHANGELOG section; the operator writes the new entries by hand.

### Changed

- **Breaking:** a literal launcher, interpreter, loader or libc basename in
  `process.run`, `process.spawn`, `process.run_inherit`, the pipeline stages or
  `parallel.run_all` is now the `SCRIPTS-PROCESS-0001` error at check time;
  `SCRIPTS-LINT-0001` is retired. Migration: call the program directly, run a
  helper as a `.scs` child with `process.run_script`, use
  `run_request.with_environment` instead of `env`, and `list.map` instead of
  `xargs`.
- Under a capability policy, the interpreter is reachable only through
  `process.run_script`: a literal `scripts` in `process.run` is
  `SCRIPTS-PROCESS-0001` at check time everywhere, and a computed `scripts` is
  refused at run time under a policy.
- **Breaking:** `process.allow` and `filesystem.execute` must be the same set;
  an execute path outside the runnable set refuses the policy, closing
  `find -exec` and `sed -e` escapes.
- **Breaking:** the capability policy schema is 2. Every `process.allow`
  entry is `{ "path": "<canonical path>", "sha256": "<64 hex>" }`; the path
  must be a regular executable of at most 256 MiB and the digest is verified
  once at load. A string entry, a missing pin or a mismatch refuses the policy
  with `SCRIPTS-RUNTIME-0023`. Migration: run `sha256sum <path>` for every
  allowed program and replace each string with the pinned object. The pin is
  a trust anchor chosen by the policy owner; a copied launcher is allowed only
  when its exact content is pinned.
- The TLS trust store is explicit: `SSL_CERT_FILE` and `SSL_CERT_DIR` are
  cleared unless `environment.allow` names them, and a custom CA path must be
  in `filesystem.read`. `/etc/passwd`, `/etc/group` and `/etc/nsswitch.conf`
  are no longer baseline reads; `system.user_name` falls back to the numeric
  uid when the database is not declared, and name-to-id lookups need the
  database files in `filesystem.read`. The system trust store
  (`/etc/ssl/certs`, `/etc/ssl/openssl.cnf`) is a baseline read only when the
  policy enables `network`.
- **Breaking:** `some` and `none` are reserved identifiers; a script that used
  them as variable or function names must rename them. `option<T>` is the new
  optional value type and `or exit` is its terminal empty-match form.
- **Breaking:** a bare `import "path.scs"` resolves from the entry script's
  directory, so every module in a program shares one project root; `./` and
  `../` stay local to the importing file.
- The interpreter reuses one iteration scope per `for` loop instead of
  allocating a fresh scope per iteration; semantics are unchanged.
- The Native AOT binary is built with `OptimizationPreference=Speed`; the
  pinned Core dependency is at v0.4.1 and checked by the gate.
- Debian packaging identifiers use English names; the installed command and
  package names are unchanged.
- The `http` namespace is reserved.
- The HTTP client is HTTPS-only; there is no proxy, HTTP/2 or `CONNECT`
  tunnel.
- The gate is `tools/scripts/binaries/gate.scs`, the only entry point, with the
  `csharp-app` profile: tree, secrets, build, format, analyzers, unit and
  integration tests, AOT publish/self-test, packaging, SBOM, Core pin, reuse,
  shellcheck and self. The shell `gate`, `gate-static` and `check-all.sh` entry
  points are removed; CI and the release workflow publish the checkout app in
  a clean `debian:trixie` container, drop to the runner user and run
  `gate.scs all` with that app first on `PATH`. `gate.scs bench` is the
  mandatory release benchmark.
- Policy child launches use the util-linux `unshare` helper to create the
  per-child user + PID namespace. A host without it fails a policy launch
  closed; the `.deb` depends on `util-linux`.

### Fixed

- The HTTP client refuses an HTTPS-to-HTTP redirect, a script-set `Host`
  header and a header value with a control character other than a horizontal
  tab. The `Host` and framing headers stay under the client's control.
- The process launch guard refuses a hard link to a known launcher or the
  running scripts binary, so an interpreter cannot hide behind a harmless
  basename; a legitimate program with multiple hard links is allowed.
- Captured child stdout/stderr is bounded by `limits.captured_output_bytes`
  (default 8 MiB per stream); a child that exceeds it is killed and the call
  returns `too_large`. A `run_script` chain is capped at 8; a deeper call is
  `invalid_argument`. Both close the OOM and process-exhaustion paths.
- A policy whose `filesystem.execute` path is inside a `filesystem.write` root
  is refused: the script could replace the allowed program with another
  executable under the same path. A multi-hardlink allowed program is refused
  at launch when the policy has a write root, because a writable alias could
  replace its content. The namespace launcher re-verifies the launched
  program's content pin before it applies the sandbox, so a file replaced
  after policy load cannot run under the old rule (#83).
- Argon2id hash and verify are capped at 64 MiB and 10 iterations; verify also
  bounds the PHC parallelism at 4 lanes. A larger stored value is
  `invalid_format` instead of an unbounded allocation.
- A body-preserving redirect that changes origin is `redirect_refused`; a
  redirect that drops the body also drops its content headers, and the cookie
  jar is serialized for parallel workers.
- **F17:** under a policy, every child runs in a per-child user + PID
  namespace. A `setpgid` or double-fork descendant no longer outlives the
  direct child: namespace PID 1 exits with the target and the kernel kills the
  namespace. `run_inherit`, `run`, `spawn`, pipelines and `run_script` all use
  the boundary.
- The package depends on `util-linux (>= 2.36)` so lintian accepts the
  essential-package version pin; `verify-release.sh` checks the embedded pinned
  Core tree and the `CORE-COMMIT.txt` record in the source archive.

### Deferred

- The tagged `Value` representation (ADR 0005) is accepted as the 0.7.0 design
  but is not shipped in 0.6.0.
- `scripts run --dry-run` and the arm64/musl builds are not in 0.6.0; the
  0.5.0 note that named them for this release is superseded.

## [0.5.1] - 2026-12-06

### Fixed

- The Debian changelog date. `v0.5.0` was tagged but not released because
  lintian rejected the duplicate date; 0.5.1 is the first published 0.5
  release.

## [0.5.0] - 2026-12-06

### Added

- `crypto`: an allowlisted cryptographic module — SHA-384/512, SHA3,
  HMAC-SHA-384/512, HKDF-SHA-256/384/512, AES-256-GCM, ChaCha20-Poly1305,
  XChaCha20-Poly1305, Argon2id, ML-KEM-768/1024, ML-DSA-65/87, SLH-DSA
  SHA2/SHAKE 192/256 and composite ML-DSA-65 + Ed25519 — with the opaque
  `secret` type, published-vector tests and OpenSSL interop tests. libsodium
  is the one runtime dependency, used for Argon2id and XChaCha20 only.
- `cli`: a declarative argument parser. A definition declares named options
  and ordered positionals (`text`, `path`, `integer`, `enum`, `boolean`);
  `cli.parse` returns a builtin `cli_arguments`; `--help` is a value with a
  generated synopsis.
- `filesystem.create_temporary_directory`: an opaque `temporary_directory`
  handle with `path()` and an idempotent `release()`, which refuses while a
  live file lock is inside the tree. `filesystem.make_temporary_directory`
  stays the 0.4.0 path-returning form.
- `scripts check --errors-json --compact` and `run --errors-json --compact`:
  one-line diagnostics for tools.
- The Debian package depends on `libsodium23` and `libssl3t64`;
  `packaging/DEPENDENCIES` and the generated
  `packaging/scripts-dependencies.spdx` list them.

### Changed

- `crypto` and `cli` are new intrinsic namespaces and therefore reserved
  identifiers; a script that used either as a variable must rename it.
- The package declares its runtime dependencies: libsodium for Argon2id and
  XChaCha20 (absent → `error(unsupported_platform)` for those two only) and
  OpenSSL for the .NET cryptography.

### Deferred

- Narrow `scripts run --dry-run` and the arm64/musl builds are 0.6.0.

## [0.4.0] - 2026-12-06

### Added

- `scripts run --profile FILE`: a JSON capability policy enforced with
  Landlock filesystem and execution rules, a seccomp network/syscall filter,
  rlimits and an environment allowlist. A run under a profile fails closed
  with `SCRIPTS-RUNTIME-0023` when the policy or the kernel cannot enforce it.
- `scripts check --effects`: a JSON manifest of the transitive standard-library
  effects, literal programs and literal paths of a script.
- `scripts describe --format json --compact`: a compact, filtered language
  reference with signatures, summaries, effects and risk flags, without
  examples, grammar or the error table. One function is under 500 bytes.
- `--brief` on `check` and `run`: one header line per human diagnostic plus an
  optional suggestion line, without the source frame or cause paragraph.
- `check --no-warnings` hides the human warning block; the JSON documents keep
  the warnings, and `--deny-warnings` still prints the denied warning.
- Block lambda bodies: `(x: T) => { statements; value }` in every callback
  position, with the last expression as the value. `return` and `?` remain
  forbidden inside a lambda; the block's value is its last line.
- `record` declarations: immutable product values with named fields,
  named construction, field access, structural equality and JSON encoding.
- Nullary `enum` declarations: `Type.tag` values, enum patterns and
  exhaustive `match` coverage.
- Record patterns: `Service { name, port }` binds the named fields in a `match`.
- `Service.from_json(text)`: decodes a JSON object into a record with primitive,
  list, string-keyed map and nested record/enum fields; missing or mistyped
  fields return `error(invalid_format)`. `let` record destructuring is also
  supported.
- `bytes`: an immutable binary value with `length`, `get_at_index`, `slice`,
  strict UTF-8 `to_string`, `to_hex`, `sha256`, `hmac_sha256`,
  `constant_time_equal` and `string.to_bytes`, plus `filesystem.read_bytes` and
  `filesystem.write_bytes`. There is no bytes literal; binary data is created
  from text or read from a file.
- Module-qualified enum values and patterns (`lib.Health.healthy`).
- A doctest gate runs every catalogue example against the published binary.
- `docs/agents.md`, a compact guide for agent-generated scripts.
- The policy `audit` field writes JSONL events for policy start, process
  allow/deny and environment deny.
- End-to-end policy tests for workspace read/write, `sh` denial, symlink
  programs, environment filtering, `/proc/self` denial, metadata writes and
  JSON policy failures.

### Changed

- Tight loops, calls and `for` loops are faster: identifiers resolve through
  frame slots, file-level calls skip the scope walk, and the interpreter keeps
  its run state ready. `tools/scripts/binaries/gate --bench` compares eleven pinned
  workloads against `dd2a56f`.
- `process.allow` is an exact canonical path; a symbolic link is resolved
  before the allowlist check, and `filesystem.execute` names executable files
  (their ELF interpreter is added automatically).
- A policy write path containing a symbolic link is refused.
- `filesystem.execute` directories are refused; exact files keep the
  authority boundary rather than granting a whole directory.

## [0.3.3] - 2026-12-04

### Changed

- Release evidence verifies the signed `vX.Y.Z` tag with the Release key
  `5E8FE6CD18C9BAA30D41DA83E732797757001785`, replacing the retired
  code-signing key; `packaging/maintainer-key.asc` carries the new public half.
- `v0.3.1` is tagged but never produced a release: a published release tag is
  immutable, so `0.3.3` is the first published release with the Release key.
- `v0.3.2` was tagged before its version metadata was committed and never
  produced a release; the code content of `0.3.3` is the `0.3.2` change set.

### Fixed

- A signal termination (`SIGINT`, `SIGTERM` or `SIGHUP`) prints one header
  line, `error[SCRIPTS-RUNTIME-0018]: interrupted by SIGTERM (exit code 143)`,
  instead of the full catalogue cause and suggestion. `--json-out`,
  `--errors-json` and the `error_codes` entry of
  `scripts describe --format json` are unchanged.
- The end-to-end corpus asserts the exact one-line stderr of a `SIGTERM` run
  (`tests/Corpus/json/run-human-signal.expect`).

## [0.3.0] - 2026-11-26

### Added

- `scripts run --no-warnings` hides the human warning block on stderr; errors
  still print, and `--json-out`/`--errors-json` keep the warnings in their
  JSON. The hidden block includes the launcher lints `SCRIPTS-LINT-0001` and
  `SCRIPTS-LINT-0004`; `check` is unchanged.
- `scripts check --module` checks a module file on its own: `public`
  declarations and imports are allowed, and the entry is not treated as a
  program. Top-level statements are refused with `SCRIPTS-MODULE-0008`.
- `scripts format <file>` rewrites the file to the canonical layout (LF, no
  BOM, final newline, no tab or trailing space, four spaces per open brace);
  `format --check` reports without writing, and the rewrite is idempotent.
  A final symbolic link is refused, and the standard input can only be checked.

### Removed

- The deprecated `fmt` alias is removed: `scripts fmt` is an unknown command
  (`SCRIPTS-CLI-0002`). Use `scripts format`.

### Changed

- `scripts format` without `--check` now rewrites the file; `--check` keeps
  the reporting behavior. `SCRIPTS-CLI-0015` is retired, and a rewrite of the
  standard input is `SCRIPTS-CLI-0016`. A file that declares `public` is
  refused by `check`, `run` and `explain`; `check --module` is the mode that
  accepts it.
- NuGet restore is locked: one `packages.lock.json` per project and
  `RestoreLockedMode`; a stale lock fails the build with `NU1004`, and the CI
  cache keys on the locks.
- The gate runs `shellcheck -S warning` on the packaging and tooling scripts.

### Fixed

- `check --module` analyzes the entry module once instead of twice; the
  duplicate analysis was invisible because identical diagnostics are
  deduplicated.
- The `SCRIPTS-PARSE-0049` suggestion only sends a file that is a module to
  `check --module`, not one with a misplaced `public`.

## [0.2.2] - 2026-11-26

### Changed

- Releases no longer carry a detached OpenPGP signature of the checksum files:
  0.1.2 had one, 0.2.0, 0.2.1 and 0.2.2 have none, and the release workflow
  produces none. It attests the provenance of every asset it uploads instead, and
  refuses to publish unless the artefacts name the signed `vX.Y.Z` tag,
  verified with the committed maintainer key. The README says what a reader can
  check with `git verify-tag` and `gh attestation verify`.

### Fixed

- `SCRIPTS-LINT-0004` no longer warns when the program's basename is written
  literally inside an interpolated string (`"{out}/example-tool"`): a literal
  launcher basename still warns (`SCRIPTS-LINT-0001`), and a basename that is
  not determined syntactically (`"{prefix}ash"`, `"{dir}/{name}"`) still warns
  (`0004`). The `0004` suggestion now points to a `run_request` built where the
  program is literal.
- `SCRIPTS-LINT-0004` no longer adds a warning when the call already has a type
  or arity error: `process.request(p"/bin/bash", …)` and
  `process.request(p"/bin/bash")` report `SCRIPTS-TYPE-0012`/`SCRIPTS-TYPE-0013`
  only.

## [0.2.1] - 2026-11-22

### Changed

- `scripts fmt` is renamed `scripts format`; `fmt` still runs and prints a
  deprecation warning, and will be removed in 0.3.0.
- The README is rewritten for a first-time reader: why the language exists, a
  verified quick start with its output, the install steps with their checksum,
  a security policy with private reporting, and the licence last. External
  contributions are not accepted; a fork is the supported way to build on the
  work, and no warranty is provided beyond the licences.

### Fixed

- The Debian package is built with `xz` compression (`dpkg-deb -Zxz`), so it
  installs on a dpkg older than 1.21.18 (Ubuntu 22.04) and is identical across
  build hosts.

## [0.2.0] - 2026-11-21

### Added

- `process.exit_with_message(exit_code, message)`: exit with a message on
  stderr (`SCRIPTS-RUNTIME-0016` for a code outside 1..255).
- `result<unit, E>.ignore_error()`, the explicit way to drop a cleanup failure
  (`SCRIPTS-TYPE-0071` on a result that carries a value).
- A block as a `match` arm expression (`=> { …; value }`, `SCRIPTS-TYPE-0072`
  when it does not end with a value; `SCRIPTS-TYPE-0073` for `break`,
  `continue` or `return` leaving a lambda).
- Warnings `SCRIPTS-LINT-0013` (binding never read, fixed by `check --fix`)
  and `SCRIPTS-LINT-0014` (two paths passed by position, `check --fix` names
  them); `SCRIPTS-PARSE-0059` explains that `{{` is not an escape and
  `check --fix` applies syntax fixes on the entry script.
- Numeric and math methods: `integer.power`, `integer.clamp`, `integer.minimum`,
  `integer.maximum`; `float.floor`, `float.ceiling`, `float.round`,
  `float.truncate`, `float.power`, `float.square_root`, `float.natural_log`,
  `float.log2`, `float.log10`, `float.exponential`, `float.clamp`,
  `float.minimum`, `float.maximum`; `list<float>.sum_floats`.
- `string.find_all_regex(pattern)` (NonBacktracking engine),
  `encoding.url_encode`/`encoding.url_decode` (RFC 3986, strict UTF-8),
  `list<T>.chunked(size)`, and intrinsic `csv` module (`csv.parse`,
  `csv.parse_row`, `csv.encode_row`, `csv.encode`, RFC 4180).

### Changed

- **Breaking (syntax):** a `{` after `=>` in a `match` now opens a block, so a
  map literal arm is written `({ … })`; `SCRIPTS-PARSE-0023` names the
  parenthesised form. A block arm of a `match` expression takes the value of
  its last line (`SCRIPTS-TYPE-0072` when it has none).
- Updated pinned .NET SDK to `10.0.404` (Native AOT runtime and ILCompiler
  `10.0.15`), which carries the November 2026 .NET runtime security fixes,
  among them `CVE-2026-109475` (denial of service) and `CVE-2026-105544` /
  `CVE-2026-114155` (elevation of privilege). `CVE-2026-118747` is in the
  standalone `System.Formats.Cbor` package, which this project does not
  reference.

### Removed

- Removed `process.run_shell` (moved to `RetiredNames`, rejected with
  `SCRIPTS-TYPE-0068` pointing to `process.run(process.request(program, arguments))`,
  and retired `SCRIPTS-LINT-0002`).

### Fixed

- `parallel.run_all` and process waits could hang forever after a lost wake-up
  caused by concurrent `Dispose` on wait handles.
- A `SIGINT` or `SIGHUP` ignored when `scripts` started (a background job,
  `nohup`) is kept ignored, per POSIX convention: no handler is installed, so
  the inherited disposition is not overridden.
- The `system.get_information` catalogue entry named itself instead of
  `uname(2)`.

## [0.1.2] - 2026-11-17

### Changed

- Make the release gate portable on GitHub Actions: the parallel promptness
  bound follows the runner's CPU count, and the spawn descriptor probe
  duplicates a low descriptor above stdio. No language or binary behaviour
  change.

## [0.1.1] - 2026-11-17

### Fixed

- Treat a descriptor 0 opened by the .NET runtime with `FD_CLOEXEC` as an
  absent standard input, so `scripts run -` and `check -` with a closed
  standard input remain an empty script on hosts where the runtime leaves a
  regular file on descriptor 0 (GitHub Actions); this removes the 251
  static-error regression.

## [0.1.0] - 2026-11-17

### Added

- Initial public release of Scripts 0.1.0: the `scripts` command, `.scs`
  sources and `SCRIPTS-*` error codes.
- Statically typed scripting language, implemented as an interpreter shipped as
  a single Native AOT binary (no .NET runtime dependency); a `.scs` file is
  loaded, statically checked and interpreted, with no build step for the script.
- Static checker, `run`, `check`, `explain`, `fmt --check` and
  `describe --format json`, with `--errors-json` and `--json-out`.
- Frozen standard library (filesystem, processes, environment) with typed
  errors and bounded-concurrency helpers, including `process.set_umask`,
  `filesystem.make_hard_link`, `filesystem.get_file_system_status`,
  `integer.absolute` and `float.absolute`.

### Fixed

- `json.decode` rejects a document with a duplicate object key as
  `invalid_syntax` instead of an ambiguous last-wins map.

### Security

- Vendored the Core subset (`Results`, `Serialization.Values`, `Concurrency`)
  at Core v0.1.1 (security release) under LGPL-3.0-or-later; the JSON codecs
  are local GPL-3.0-or-later adaptations.

[Unreleased]: https://github.com/benmoussa-younes/scripts/compare/v0.8.1...HEAD
[0.8.1]: https://github.com/benmoussa-younes/scripts/compare/v0.8.0...v0.8.1
[0.8.0]: https://github.com/benmoussa-younes/scripts/compare/v0.7.3...v0.8.0
[0.7.3]: https://github.com/benmoussa-younes/scripts/compare/v0.7.2...v0.7.3
[0.7.2]: https://github.com/benmoussa-younes/scripts/compare/v0.7.1...v0.7.2
[0.7.1]: https://github.com/benmoussa-younes/scripts/compare/v0.7.0...v0.7.1
[0.7.0]: https://github.com/benmoussa-younes/scripts/compare/v0.6.0...v0.7.0
[0.6.0]: https://github.com/benmoussa-younes/scripts/compare/v0.5.1...v0.6.0
[0.5.1]: https://github.com/benmoussa-younes/scripts/compare/v0.5.0...v0.5.1
[0.5.0]: https://github.com/benmoussa-younes/scripts/compare/v0.4.0...v0.5.0
[0.4.0]: https://github.com/benmoussa-younes/scripts/compare/v0.3.3...v0.4.0
[0.3.3]: https://github.com/benmoussa-younes/scripts/compare/v0.3.2...v0.3.3
[0.3.0]: https://github.com/benmoussa-younes/scripts/compare/v0.2.2...v0.3.0
[0.2.2]: https://github.com/benmoussa-younes/scripts/compare/v0.2.1...v0.2.2
[0.2.1]: https://github.com/benmoussa-younes/scripts/compare/v0.2.0...v0.2.1
[0.2.0]: https://github.com/benmoussa-younes/scripts/releases/tag/v0.2.0
[0.1.2]: https://github.com/benmoussa-younes/scripts/releases/tag/v0.1.2
[0.1.1]: https://github.com/benmoussa-younes/scripts/releases/tag/v0.1.1
[0.1.0]: https://github.com/benmoussa-younes/scripts/releases/tag/v0.1.0
