# Compatibility matrix

The released lines and their machine contracts. `scripts describe` carries
`schema_version` and the capability policy carries its own `schema_version`; a
reader refuses a number it does not know. Scripts is `0.y.z`: a minor may add a
reserved namespace, named in the changelog; a patch does not change the grammar
or the standard-library catalogue.

| Release | New in this line | `describe` schema | policy schema | Platform / runtime |
|---|---|---|---|---|
| v0.3.3 | the 0.3 language and library baseline | 1 | n/a | Linux x86-64, glibc 2.34 |
| v0.4.0 | capability profiles, effect manifests, compact `describe`, brief diagnostics, records/enums/destructuring, `bytes` | 1 | 1 | Linux x86-64, glibc 2.34 |
| v0.5.1 | `crypto` + `secret`, `cli`, `temporary_directory`, compact errors, dependency SBOM | 1 | 1 | Linux x86-64, glibc 2.34, `libsodium23`, `libssl3t64` |
| v0.6.0 | `http` (HTTPS with a TLS 1.2 floor, 1.3 opt-in) + the `network` policy object, offline CRLs, cookie jar, automatic decompression; the process restriction (breaking), `process.allow` content pins (breaking, policy schema 2), `process.run_script` and per-child PID namespaces; `option<T>` / `or exit`; root-relative imports (breaking) | 1 | 2 | Linux x86-64, glibc 2.34, `libsodium23`, `libssl3` or `libssl3t64`, `util-linux` |
| v0.7.0 | process target kinds: a `.scs` script is a child of the running interpreter, a binary is a pinned program, an interpreter is refused; `scripts` is the house interpreter; `SCRIPTS-LINT-0004` retired; `process.run_script` removed; the policy is applied before the source is read; `/proc/self/exe` is the running image; the scripts gate tools are `.scs`, the local `reuse` check is `.scs` | 1 | 2 | Linux x86-64-v3 (AVX2), glibc 2.34, `libsodium23`, `libssl3` or `libssl3t64`, `util-linux` |

## Source compatibility

- A script that checks with `--deny-warnings` on a release is expected to check
  on the next patch.
- A minor may add a reserved namespace. 0.5.1 reserves `crypto` and `cli`;
  0.6.0 reserves `http`. A script that used any of them as a variable must
  rename it.
- 0.6.0 is a breaking minor for process execution: a literal launcher,
  interpreter, loader or libc basename is `SCRIPTS-PROCESS-0001` at check time,
  `process.allow` must equal `filesystem.execute`, and a helper runs through
  `process.run_script`. The policy schema is 2: every `process.allow` entry is
  `{ "path": …, "sha256": … }`, and a string entry or a missing pin refuses the
  policy with `SCRIPTS-RUNTIME-0023`; `CHANGELOG.md` carries the short
  migration.
- 0.6.0 adds `option<T>` with `some`/`none` and `or exit`; `some` and `none`
  become reserved identifiers, so a script that used them as names must rename
  them.
- **Breaking:** 0.6.0 resolves a bare `import "path.scs"` from the entry
  script's directory; `./` and `../` stay local to the importing file.
- `v0.5.0` was tagged but not released; 0.5.1 is the first published 0.5
  release and fixes the Debian changelog date.
- 0.7.0 is a breaking minor for process targets: `process.run_script` and
  `process.run_script_inherit` are removed (`SCRIPTS-TYPE-0068` names
  `process.run(process.request("child.scs", …))`); a computed program no
  longer warns (`SCRIPTS-LINT-0004` is retired) and is classified at launch; a
  non-scripts `#!` program is refused; a literal `scripts` is accepted; a `.scs`
  target is resolved from the working directory (the old `run_script` resolved
  from the parent script's directory). The policy schema stays 2; a `.scs`
  script needs no `process.allow` entry.

## Evidence

- v0.4.0 release artifacts verified offline on 2026-12-06:
  `packaging/verify-release.sh --require-tag` → OK; tag `v0.4.0`, built from
  `8be4aea`, checksums and source match.
- v0.5.1: the same verification → OK; tag `v0.5.1`, built from `f315681`; the
  `.deb` depends on `libsodium23` and `libssl3t64`; two same-toolchain builds
  are byte-identical.
- v0.6.0: `tools/scripts/binaries/gate.scs all` → `VERDICT: PASS`; the `.deb`
  depends on `libsodium23` and `libssl3 | libssl3t64`, installs and runs on
  bookworm and trixie; the owner signs the release tag after the final review.
