# Scripts (scripts)

[![Release](https://img.shields.io/badge/release-0.7.1-blue)](https://github.com/benmoussa-younes/scripts/releases/tag/v0.7.1)
[![Licence](https://img.shields.io/badge/licence-GPL--3.0--or--later-blue)](LICENSE)
[![CI](https://github.com/benmoussa-younes/scripts/actions/workflows/ci.yml/badge.svg)](https://github.com/benmoussa-younes/scripts/actions/workflows/ci.yml)

`scripts` is a statically typed scripting language for Linux system automation, shipped as one native executable.

`scripts` is a glue language: it orchestrates the programs, files and services a Linux system is made of, where a shell script becomes hard to read and Python brings a runtime and a dependency set. It is not a general-purpose language and not a competitor to Bash, Python, Go or Rust. Use Bash for a few lines of shell, Python for its ecosystem, Go or Rust for services and compute; use `scripts` when the glue needs static checks, typed errors and one binary with no .NET runtime.

## Table of Contents

- [Install](#install)
- [Usage](#usage)
- [Security](#security)
- [Compatibility](#compatibility)
- [Limits](#limits)
- [Performance](#performance)
- [Documentation](#documentation)
- [Build and test](#build-and-test)
- [Contributing](#contributing)
- [License](#license)

## Install

### Dependencies

Linux x86-64-v3 (AVX2, Haswell 2013+), glibc 2.34 or newer; no ARM64 and no musl. The binary links against libc and libm; Argon2id and XChaCha20 use the system `libsodium23`; the .NET cryptography uses the system OpenSSL (`libssl3` on bookworm, `libssl3t64` on trixie). Policy child launches also need `util-linux` (`unshare`) and unprivileged user namespaces. No .NET runtime is needed.

### Debian/Ubuntu package

```sh
sudo apt install ./scripts_0.7.1_amd64.deb
scripts --version
```

Upgrade with the same command; uninstall with `sudo apt remove scripts`. Verify the download with `sha256sum -c SHA256SUMS`.

### Binary tarball

```sh
tar -xzf scripts_0.7.1_linux-x64.tar.gz
sudo install -m 755 scripts-0.7.1/scripts /usr/local/bin/scripts
scripts --version
```

Verify the download with `sha256sum -c tarballs.sha256`; uninstall with `sudo rm /usr/local/bin/scripts`.

### From source

The build needs the .NET SDK 10.0.405 (`global.json`), clang, zlib1g-dev, and the pinned Core checkout:

```sh
git clone --branch "$(cat CORE_VERSION)" --depth 1 \
  https://github.com/benmoussa-younes/core.git build-dependencies/core
dotnet publish src/Scripts.App/Scripts.App.csproj -c Release -r linux-x64 -m:1
```

The binary is `src/Scripts.App/bin/Release/net10.0/linux-x64/publish/scripts`; the gate is under [Build and test](#build-and-test). The complete source is published as `scripts_0.7.1_src.tar.gz`; that archive ships the pinned Core tree under `build-dependencies/core`.

### Verify the download

The release key's public half is `packaging/maintainer-key.asc`, fingerprint `5E8FE6CD18C9BAA30D41DA83E732797757001785`. Releases are signed tags:

```sh
gpg --import packaging/maintainer-key.asc
git verify-tag vX.Y.Z
```

Every asset also carries a build provenance attestation:

```sh
gh attestation verify scripts_<version>_amd64.deb \
  --repo benmoussa-younes/scripts \
  --signer-workflow benmoussa-younes/scripts/.github/workflows/release.yml
```

## Usage

### First script

```sh
printf '%s\n' 'io.write_standard_output_line("hello from scripts")' > hello.scs
scripts check hello.scs
scripts run hello.scs
```

With a shebang (`#!/usr/bin/env -S scripts run`) and the executable bit, `./hello.scs` runs it. `scripts format` rewrites the canonical layout; `scripts format --check` reports it, and only `--check` reads from standard input.

### A typed example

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

### Processes

A program is launched only through an explicit request, never a shell string:

```scs
let outcome = process.run(process.request("git", ["status", "--short"]))?
io.write_standard_output_line(outcome.standard_output)
```

A literal interpreter or launcher basename is refused at check time with `SCRIPTS-PROCESS-0001`; a computed target is classified at launch: a binary runs, a `.scs` script runs as a child of the running interpreter, and an interpreter is refused. `process.run_shell` does not exist.

### CLI

`scripts --help` prints the synopsis; `scripts describe --format json` is the machine-readable language reference. The main commands:

| Command | What it does |
|---|---|
| `scripts run <script.scs> [argument…]` | check, then run; `-` reads standard input |
| `scripts check <script.scs>` | static analysis; `-` reads standard input, `--fix` rewrites a file |
| `scripts explain <script.scs>` | check, then explain each statement |
| `scripts format <script.scs>`, `scripts format --check -` | canonical layout |
| `scripts describe --format json [--name NAME] [--compact]` | language reference |
| `scripts --version`, `scripts help` | version and usage |

Exit codes: `0` success; `1` script failure; `250` usage, `251` static, `252` unreadable, `253` runtime, `254` internal. A script's own `process.exit_with_code` may use 0–255, so 250–254 are indistinguishable from a `scripts` failure.

## Security

`scripts run` executes with your privileges. `scripts run --profile policy.json` applies a capability policy (filesystem read/write/execute roots, `process.allow`, environment allowlist, optional network host/port rules) with Landlock, seccomp, rlimits and a per-child namespace; it fails closed when the kernel cannot enforce it. A policy is a boundary only if the script cannot edit the policy and the sandbox runs as the intended user; it is not a container, VM or syscall sandbox, and aggregate memory/wall limits need a delegated cgroup. Data is never re-parsed as code, a process is an explicit request, and text decoding is strict UTF-8. Report a vulnerability privately through [GitHub private vulnerability reporting](https://github.com/benmoussa-younes/scripts/security/advisories/new), never a public issue; see [`SECURITY.md`](SECURITY.md).

## Compatibility

The project follows `0.y.z`: the language and library may change between minor releases; the `describe` and policy schemas are versioned. Current line: 0.7.x, Linux x86-64-v3, glibc 2.34, `describe` schema 1, policy schema 2. The version is derived from git tags by `tools/scripts/binaries/version.sh`; a tagless clone reports `0.1.0+build.<hash>`. See [`CHANGELOG.md`](CHANGELOG.md).

Scripts 0.7.1 is the current release.

## Limits

No user-defined generics, exceptions, payload enums, operator overloading or threads; the HTTP client is HTTPS-only, with no proxy and no HTTP/2; `process.run_shell` was removed in 0.2.0; a policy is not a sandbox against a malicious policy owner. A hard link to a busybox/toybox applet is accepted under a non-launcher basename; a symlink applet is refused, and an applet that itself execs another program (`find -exec`, `time`, `chroot`) is outside the launcher guarantee. `scripts describe --format json` lists the supported surface, and `scripts check --effects` lists what a script can touch.

## Performance

Startup is a few milliseconds; the release budget is 50 ms. `scripts` is glue, not a compute engine: `gate.scs bench` (eleven workloads against `v0.6.0`, 5% and 2 ms tolerance) is the release evidence, not a claim that the interpreter replaces a compiled language.

## Documentation

- [`AGENTS.md`](AGENTS.md): build, test, gate and release workflow.
- [`CHANGELOG.md`](CHANGELOG.md): notable changes per release.
- [`SECURITY.md`](SECURITY.md): private vulnerability reporting.
- `scripts describe --format json`: the complete language and standard library.
- `scripts explain <file>`: an explanation of one script.

## Build and test

Build, test and gate commands are in [`AGENTS.md`](AGENTS.md); the gate is `tools/scripts/binaries/gate.scs all`, the release benchmark is `tools/scripts/binaries/gate.scs bench`.

## Contributing

External contributions are not accepted at this time; unsolicited pull requests may be closed without review. Security reports go through [`SECURITY.md`](SECURITY.md); questions and bug reports go to [bit-crafts.com/projets/scripts](https://bit-crafts.com/projets/scripts/).

## License

Scripts is GPL-3.0-or-later. The pinned Core library (Results, Serialization, Concurrency) is LGPL-3.0-or-later; the .NET 10 runtime components are MIT (`LICENSE.DOTNET`, `THIRD-PARTY-DOTNET.txt`); the prose documents (README, AGENTS, CHANGELOG, THIRD-PARTY) are CC-BY-SA-4.0. Copyright (C) 2026 Younes BENMOUSSA. See [`LICENSE`](LICENSE), [`LICENSES/`](LICENSES/) and [`THIRD-PARTY`](THIRD-PARTY).
