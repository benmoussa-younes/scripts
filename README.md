# Scripts

Scripts is a statically typed, interpreted language for Linux system
automation — files, processes, services, CLI arguments, environment and HTTP —
shipped as one native executable. It is for people who automate Linux hosts and
want readable code that is checked before it runs, without a language runtime or
package ecosystem to install.

## Why

- Orchestrates the programs, files and services a Linux system is made of,
  where a shell script becomes hard to read and Python brings a runtime and a
  dependency set.
- Stays readable as it grows: static checks, typed errors (`result<T, E>`,
  `option<T>`), records and modules replace fragile shell quoting, with no
  build step and one native executable with no .NET runtime.
- Processes are explicit requests: arguments are arguments, never a shell
  string; a literal interpreter or launcher target is refused by `process.run`
  with `SCRIPTS-PROCESS-0001`, and `process.run_shell` does not exist.
- Capabilities are inspectable and enforceable: `scripts check --effects`
  prints the transitive manifest, and `scripts run --profile policy.json`
  applies a capability policy with Landlock, seccomp, rlimits, an environment
  allowlist and a per-child namespace, failing closed when the kernel cannot
  enforce it.
- Deliberately scoped: not a general-purpose language. Use Bash for a few lines
  of shell, Python for its ecosystem, Go or Rust for services and compute.

## Get started

Prerequisites: Linux x86-64-v3 (AVX2, Haswell 2013+), glibc 2.34 or newer,
`libsodium`, OpenSSL and `util-linux` 2.36 or newer; no .NET runtime for the
released binary. Building from source needs the .NET SDK 10, clang, zlib1g-dev
and Git.

Install a release package:

```sh
sudo apt install ./scripts_0.8.1_amd64.deb
scripts --version
# or from the binary tarball
tar -xzf scripts_0.8.1_linux-x64.tar.gz
sudo install -m 755 scripts-0.8.1/scripts /usr/local/bin/scripts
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

## Samples

Runnable, self-contained examples live in [`samples/`](samples/README.md):
start with `scripts run samples/01-basics/main.scs`, then follow the folder
index for language, stdlib, modules, files, processes, CLI, parallel, crypto,
HTTP, system, effects and policy samples.

## Verify releases

Verify a signed tag and the attestation:

```sh
git verify-tag <tag>
gh attestation verify <asset> --repo benmoussa-younes/scripts
```

## Help

- Security policy and private reports: [`SECURITY.md`](SECURITY.md), never a
  public issue
- Changes: [`CHANGELOG.md`](CHANGELOG.md)
- Licence: Scripts GPL-3.0-or-later, Core LGPL-3.0-or-later, .NET runtime
  components MIT, prose CC-BY-SA-4.0; see [`LICENSE`](LICENSE),
  [`LICENSES/`](LICENSES/) and [`THIRD-PARTY`](THIRD-PARTY)
- Website and contact: <https://bit-crafts.com>

## Contributing

- Issues and discussions are disabled; unsolicited pull requests from outside
  are closed without review.
- Fork the project to change it; the licence grants use, study, change and
  redistribution.
- Workflow: [`CONTRIBUTING.md`](CONTRIBUTING.md)
- Security reports: [`SECURITY.md`](SECURITY.md), never a public issue.

## Maintainers

- Younes BENMOUSSA; maintained as is by one author, with no support contract,
  service level or warranty beyond the licence.
