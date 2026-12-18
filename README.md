# Scripts

A statically typed scripting language for Linux system automation, shipped as
one native executable.

## Why

- Orchestrates the programs, files and services a Linux system is made of,
  where a shell script becomes hard to read and Python brings a runtime and a
  dependency set.
- Static checks, typed errors and one binary with no .NET runtime.
- Not a general-purpose language: use Bash for a few lines of shell, Python
  for its ecosystem, Go or Rust for services and compute.
- A program is launched only through an explicit request, never a shell string.
- `scripts run --profile policy.json` applies a capability policy with
  Landlock, seccomp, rlimits and a per-child namespace, and fails closed when
  the kernel cannot enforce it.

## Get started

Prerequisites: Linux x86-64-v3 (AVX2, Haswell 2013+), glibc 2.34 or newer,
`libsodium` and OpenSSL; no .NET runtime for the released binary. Building
from source needs the .NET SDK 10, clang, zlib1g-dev and Git.

Install a release package:

```sh
sudo apt install ./scripts_<version>_amd64.deb
scripts --version
```

Write and run a first script:

```sh
printf '%s\n' 'io.write_standard_output_line("hello from scripts")' > hello.scs
scripts check hello.scs
scripts run hello.scs
```

Build from source:

```sh
git clone https://github.com/benmoussa-younes/scripts.git
cd scripts
git clone --branch "$(cat CORE_VERSION)" --depth 1 \
  https://github.com/benmoussa-younes/core.git build-dependencies/core
dotnet publish src/Scripts.App/Scripts.App.csproj -c Release -r linux-x64 -m:1
src/Scripts.App/bin/Release/net10.0/linux-x64/publish/scripts --version
```

`scripts describe --format json` is the machine-readable language reference;
`scripts explain <file>` explains one script.

## Help

- Security policy and private reports: [`SECURITY.md`](SECURITY.md), never a
  public issue
- Changes: [`CHANGELOG.md`](CHANGELOG.md)
- Licence: Scripts GPL-3.0-or-later, Core LGPL-3.0-or-later, .NET runtime
  components MIT, prose CC-BY-SA-4.0; see [`LICENSE`](LICENSE),
  [`LICENSES/`](LICENSES/) and [`THIRD-PARTY`](THIRD-PARTY)
- Website and contact: <https://bit-crafts.com>

## Contributing

- External contributions are not accepted; unsolicited pull requests may be
  closed without review.
- Fork the project to change it; the licence grants use, study, change and
  redistribution.
- Security reports: [`SECURITY.md`](SECURITY.md), never a public issue.

## Maintainers

- Younes BENMOUSSA; maintained as is by one author, with no support contract,
  service level or warranty beyond the licence.
