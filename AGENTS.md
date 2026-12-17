# AGENTS.md — Scripts

`scripts` is a statically typed, interpreted `.scs` language for Linux automation, shipped as one Native AOT .NET 10 binary. A script is loaded, checked and interpreted; there is no build step, and data is never re-parsed as code.

Gate profile: csharp-app + bench

## Gate and build

- `tools/scripts/binaries/gate.scs all` is the mandatory gate; `static` is the fast subset; `self` runs `all` then proves the profile contract; `bench` is the release benchmark. The log is `$TMPDIR/opencode/scripts/logs/gate.log`, or `--log PATH`.
- Clone Core with `CORE_VERSION` and verify `CORE_COMMIT`: `git clone --branch "$(cat CORE_VERSION)" --depth 1 https://github.com/benmoussa-younes/core.git build-dependencies/core`. Never edit `build-dependencies/core`.
- Tests are the six xUnit projects, published and run as Native AOT by `aot-tests.scs`; there is no `dotnet test` path. The gate helpers are `.scs` and run under `scripts`.
- CI and the release workflow publish the checkout app in `debian:trixie`, drop to the runner user, and run the gate with the app first on `PATH`. The official `reuse lint` is a separate CI step; the gate's `reuse` route is the local `.scs` check.
- The build needs the .NET SDK 10.0.405 (`global.json`), clang, zlib1g-dev, `libsodium23`, `libssl3`/`libssl3t64`, `util-linux`, `python3`, `shellcheck`, `gpg` and, for the benchmark, `hyperfine` and `jq`.

## Writing `.scs`

- Discover: `scripts describe --format json --compact --name process|filesystem|cli`; `scripts --help`; `scripts check --effects file.scs`.
- `let` is immutable, `let mutable` rebinds; lists and maps are values; use `result<T, E>` with `?` and `match`, and `option<T>` with `or exit`.
- A bare `import` resolves from the entry script's directory; `./` and `../` stay local to the importing file.
- Records, enums and bytes use named construction, structural equality, `json.encode`, pattern matching and `from_json`.
- A process is an explicit request: `process.run(process.request("git", ["status"]))`. A literal interpreter or launcher basename is refused with `SCRIPTS-PROCESS-0001`; a computed target is classified at launch; a `.scs` target is a child of the running interpreter; `process.run_shell` does not exist.
- Verify: `check --errors-json`, `run --json-out`, `--brief --no-warnings`. Exit codes: 250 usage, 251 static, 252 unreadable, 253 runtime, 254 internal.
- `gate.scs bench` is the release benchmark: eleven workloads against the `v0.6.0` tag, 5% and 2 ms tolerance.

## Repository rules

- Sources are `.scs`; the command is `scripts`; error codes are `SCRIPTS-*`.
- No new comment: a code file carries its shebang and the two SPDX lines; remove a comment when you touch the file. A reason lives in the commit body or the test name.
- Every tracked file is covered by inline SPDX or `REUSE.toml`; source `.cs`/`.scs` carry the two lines, and `tests/Corpus` fixtures are annotated because their line positions are expected diagnostics.
- Tree: `src/`, `tests/`, `tools/scripts/` (gate, release, SBOM), `packaging/`; `build-dependencies/` is external and ignored. Root markdown is `README.md`, `AGENTS.md`, `CHANGELOG.md`, `CONTRIBUTING.md`, `SECURITY.md`, `TRADEMARK.md`.
- `docs/` is deleted and ignored: do not add it back, and do not cite a deleted page.
- Licence: Scripts GPL-3.0-or-later; Core LGPL-3.0-or-later; prose CC-BY-SA-4.0.

## Commits, releases, versioning

- One branch `work/<slug>` and one pull request per task; signed commits; English imperative subject; one concern per commit.
- Delegated under the skill gates: branch push, auto-merge after a fresh review bound to the head sha with all checks green, signed-tag release and pending-deployment approval per `OWNER.md`; any missing precondition stops for the owner.
- Version is derived from `git describe` by `tools/scripts/binaries/version.sh`; there is no root `VERSION`; a tag is the release marker. `tools/release.scs next X.Y.Z` moves the release surfaces.
- Release: `gate.scs all` + `gate.scs bench` + `aot-tests.scs --all` + `reuse lint` + packaging/SBOM. The benchmark is a local maintainer check; the release workflow does not run it. The tag, the release and the release key are the owner's acts.
- Release key `5E8FE6CD18C9BAA30D41DA83E732797757001785` (`packaging/maintainer-key.asc`); commits and tags are signed.
- Owner-only: `main`, tags and releases, the Release key, account acts. No force push and no moving a published tag.
- A patch release changes no grammar, stdlib, accepted programs or error-kind meaning.

## Security

No secret or consumer data in the tree or a fixture. Report a vulnerability privately through `SECURITY.md`, never a public issue.
