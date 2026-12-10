# Scripts

[![Release](https://img.shields.io/badge/release-0.7.0-blue)](https://github.com/benmoussa-younes/scripts/releases/tag/v0.7.0)
[![Licence](https://img.shields.io/badge/licence-GPL--3.0--or--later-blue)](LICENSE)
[![CI](https://github.com/benmoussa-younes/scripts/actions/workflows/ci.yml/badge.svg)](https://github.com/benmoussa-younes/scripts/actions/workflows/ci.yml)

`scripts` is a statically typed scripting language for Linux system automation,
shipped as one native executable (Native AOT, .NET 10) with no runtime to
install. A `.scs` file is loaded, statically checked and interpreted; there is
no build step for the script.

## What it does

- **Data is never re-parsed as code.** A program is launched only through an
  explicit request, `process.run(process.request(program, arguments))`, never a
  shell string, so the injection class of shell scripts disappears. A literal
  launcher basename is refused at check time; a computed target is classified
  at launch: a binary runs, a `.scs` script runs as a child of the running
  interpreter, and an interpreter is refused.
- **Static types, explicit failures.** `result<T, E>` and `?` propagate errors;
  `option<T>` and `or exit` handle absence; the checker rejects a discarded
  value and an unreachable branch, and warns on a binding that is never read
  and on two paths passed by position.
- **A typed standard library.** Files, processes, environment, JSON, CSV,
  encoding, cryptography, command-line parsing, regular expressions (the
  `NonBacktracking` engine), a typed HTTPS client (TLS 1.2 floor, 1.3 opt-in, offline CRLs,
  an optional origin-scoped cookie jar and automatic gzip/deflate/br decoding)
  and bounded parallelism, each with typed errors.
- **One binary, no .NET runtime.** The Native AOT executable links against
  libc and libm and uses the system libsodium (Argon2id and XChaCha20) and
  OpenSSL (the .NET cryptography).
- **A capability profile for untrusted scripts.** `scripts run --profile
  policy.json` enforces a JSON policy with Landlock filesystem, execution and
  TCP port rules, seccomp, rlimits, an environment allowlist and an HTTP
  host/port allowlist with pinned DNS and a TLS floor; it fails closed when the
  kernel cannot enforce the policy.
- **A language description for machines.** `scripts describe --format json` is
  the authoritative reference, for tools and agents as well as humans.
- **One project root for modules.** A bare `import "path.scs"` resolves from
  the entry script's directory; `./` and `../` stay local to the importing
  file.

## Requirements

Linux x86-64-v3 (AVX2, Haswell 2013+), glibc 2.34 or newer. A pre-AVX2 CPU is
refused at startup. The binary links against libc and libm;
Argon2id and XChaCha20 use the system `libsodium.so.23` (Debian
`libsodium23`); the .NET cryptography uses the system OpenSSL
(`libcrypto.so.3`; Debian bookworm `libssl3`, trixie `libssl3t64`); no .NET
runtime is needed at run time. Policy child launches also require `util-linux`
(`unshare`) and unprivileged user namespaces; a host without them fails a
policy launch closed. Building from source needs the .NET SDK 10.0.405 (see
`global.json`), clang and zlib1g-dev.

## Install

Download the assets from the
[latest release](https://github.com/benmoussa-younes/scripts/releases/latest)
and verify them with `sha256sum -c SHA256SUMS`. The checksum proves integrity,
not origin. Releases carry no detached OpenPGP signature of it: 0.1.2 had one,
0.2.0, 0.2.1, 0.2.2, 0.3.0, 0.3.3, 0.4.0, 0.5.0, 0.5.1, 0.6.0 and 0.7.0 have none, and the release workflow
produces none.

Origin rests on two facts. `v0.3.3` is the first release signed with the
Release key, whose public half is `packaging/maintainer-key.asc`, with the
fingerprint `5E8FE6CD18C9BAA30D41DA83E732797757001785`:

```sh
gpg --import packaging/maintainer-key.asc
git verify-tag vX.Y.Z
```

Earlier tags are historical and do not verify with this key: `v0.2.2` and
`v0.3.0` carry the retired code-signing key's signature. Verify `v0.3.3` or
later with the key above.

And a release published after 0.2.1 carries a build provenance attestation for
every asset the release workflow uploads:

```sh
gh attestation verify scripts_<version>_amd64.deb \
  --repo benmoussa-younes/scripts \
  --signer-workflow benmoussa-younes/scripts/.github/workflows/release.yml
```

### Debian/Ubuntu package

```sh
sudo apt install ./scripts_0.7.0_amd64.deb
scripts --version
```

### Binary tarball

```sh
tar -xzf scripts_0.7.0_linux-x64.tar.gz
sudo install -m 755 scripts-0.7.0/scripts /usr/local/bin/scripts
```

### From source

```sh
dotnet publish src/Scripts.App/Scripts.App.csproj -c Release -r linux-x64
# binary: src/Scripts.App/bin/Release/net10.0/linux-x64/publish/scripts
```

## Usage

`hello.scs`:

```scs
io.write_standard_output_line("hello from scripts")
```

```sh
scripts run hello
# hello from scripts
```

`scripts run hello` resolves `hello.scs`. With a shebang
(`#!/usr/bin/env -S scripts run`) and the executable bit, `./hello.scs` also
runs it.

A typed example, `lines.scs`, reads a file, propagates the failure with `?` and
matches the result:

```scs
function count_lines(file_path: path) -> result<integer, error> {
    let content = filesystem.read_file(file_path)?
    let trimmed = content.trim_whitespace()
    if trimmed.length() == 0 {
        return ok(0)
    }
    return ok(trimmed.split("\n").length())
}

match count_lines(p"notes.txt") {
    ok(lines) => io.write_standard_output_line("{lines} line(s)")
    error(failure) => process.exit_with_message(1, "{failure.kind}: {failure.message}")
}
```

```sh
scripts run lines
# 2 line(s)
```

Launching a program is a request, never a shell string:

```scs
let outcome = process.run(process.request("git", ["status", "--short"]))?
io.write_standard_output_line(outcome.standard_output)
```

## Commands

| Command | What it does |
|---|---|
| `scripts run [--errors-json] [--json-out] [--no-warnings] [--brief] [--profile FILE] [--] <script.scs>\|- [argument…]` | check, then run; `--no-warnings` hides the human warning block only |
| `scripts check [--errors-json] [--deny-warnings] [--no-warnings] [--brief] [--fix] [--module] [--effects] <script.scs>\|-` | static analysis without running; `--fix` applies the safe fixes; `--module` checks a module on its own |
| `scripts explain [--json-out] <script.scs>` | check, then explain each statement in English |
| `scripts format [--check] <script.scs>\|-` | rewrite the canonical layout, or with `--check` report whether it is canonical |
| `scripts describe --format json [--name NAME] [--compact]` | the machine-readable language reference |
| `scripts --version`, `scripts version`, `scripts --help`, `scripts help` | version and usage |

## Project status

Scripts 0.7.0 is the current release. The language is usable; as a `0.y.z`
release its API may still change. The project is maintained by one author; no
support contract, service level or warranty, express or implied, is provided
beyond the licences.

## Security

- No secret belongs in the tree, in a fixture or in a log.
- Data is never re-parsed as code: there is no shell execution path,
  `process.run_shell` was removed in 0.2.0, and regular expressions use the
  `NonBacktracking` engine.
- Text decoding is strict UTF-8; `check --fix` keeps the `O_NOFOLLOW` and BOM
  guards.
- Report a vulnerability privately through
  [GitHub private vulnerability reporting](https://github.com/benmoussa-younes/scripts/security/advisories/new);
  never in a public issue. See [`SECURITY.md`](SECURITY.md).

## Build and test

Core is consumed as source from a pinned checkout. Fetch it once (or use
`tools/scripts/binaries/core-dependency.scs` with a `scripts` binary on `PATH`),
then build and gate:

```sh
git clone --branch "$(cat CORE_VERSION)" --depth 1 \
  https://github.com/benmoussa-younes/core.git build-dependencies/core
tools/scripts/binaries/gate.scs all
```

Tests run only as Native AOT executables, published by
`tools/scripts/binaries/aot-tests.scs`; there is no `dotnet test` path. The
gate is `.scs` and runs the `csharp-app` mandatory checks: tree, secrets, build,
format, analyzers, unit tests, integration tests, helpers, AOT publish and
self-test, packaging, SBOM, Core pin, reuse, shellcheck, bench and self.
`gate.scs static` is the fast subset; `gate.scs --list` prints the contract and
`gate.scs <check>` runs one check. `all` and `self` skip `bench` unless
`--bench`; `gate.scs bench` is the mandatory interpreter benchmark. It prints
one `VERDICT` line and does not change tracked files. `reuse` 5.0.2 is
needed for the licence step, and `shellcheck` for the shell step. CI publishes
the checkout's app in a clean Debian container, drops to the runner user and
runs the gate with that app first on `PATH`; the release workflow still
bootstraps the pinned `v0.5.1` asset with its SHA-256.

`reuse lint` scans the whole tree; the undecodable-name fixture used by the
filesystem corpus is generated at test time.

## Layout

- `src/`: the lexer, parser and static checker, the interpreter/runtime and the
  CLI; Core is consumed as source from the pinned `build-dependencies/core`
  checkout (`tools/scripts/binaries/core-dependency.scs`).
- `tests/`: the xUnit projects, published and run as Native AOT executables;
  `Scripts.Corpus.Tests` runs the `Corpus/` data (base, stdlib, errors,
  explain, stdin, migration, differential, json, describe) and the four
  black-box axes (fuzz, semantics, JSON, system).
- `tools/scripts/`: the gate, the release-metadata check and the helpers.
- `packaging/`: the Debian package and the source and binary tarballs.

## Documentation

- [`AGENTS.md`](AGENTS.md): how the repository is built, tested and released.
- [`docs/policy.md`](docs/policy.md): the capability policy schema and its limits.
- [`docs/http.md`](docs/http.md): the HTTPS client, network policy, cookies, decoding and revocation.
- [`docs/agents.md`](docs/agents.md): the compact guide for agent-generated scripts.
- [`docs/release.md`](docs/release.md): the release preflight, the tag prune and `next`.
- [`docs/governance.md`](docs/governance.md): the compatibility promise, the deprecation policy and the release checklist.
- [`docs/compatibility.md`](docs/compatibility.md): the released lines, their schema versions and the runtime dependencies.
- [`docs/crypto.md`](docs/crypto.md): the crypto allowlist, the `secret` type and the native dependencies.
- [`docs/security-audit-crypto.md`](docs/security-audit-crypto.md): the recorded crypto security audit.
- [`docs/security-audit-0.6.0.md`](docs/security-audit-0.6.0.md): the recorded 0.6.0 HTTP, process and sandbox audit.
- `scripts describe --format json`: the complete language and standard library.
- `scripts explain <file>`: an explanation of one script.
- [`CHANGELOG.md`](CHANGELOG.md): notable changes per release; the project
  follows [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## Licence

Scripts is GPL-3.0-or-later. The pinned Core library (`Results`,
`Serialization`, `Concurrency`) fetched into `build-dependencies/core` is
LGPL-3.0-or-later; the .NET 10 runtime components are MIT. The prose
documents (README, AGENTS, CHANGELOG, THIRD-PARTY) are CC-BY-SA-4.0. See
[`LICENSE`](LICENSE), [`LICENSES/`](LICENSES/), [`LICENSE.DOTNET`](LICENSE.DOTNET)
and [`THIRD-PARTY`](THIRD-PARTY) for the exact texts and provenance.

## Forking

A fork is welcome. You maintain it: the licence grants use, study, change and
redistribution, and the software is delivered **as is**, without warranty or
support beyond the licence.

## Contributing and security

External contributions are **not accepted at this time**; unsolicited pull
requests or patches may be closed without review. No support, service level or
warranty is provided beyond the licences. See [`AGENTS.md`](AGENTS.md) for the
maintainer workflow and [`SECURITY.md`](SECURITY.md) for the private
vulnerability report.
