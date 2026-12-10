# AGENTS.md — Scripts

A statically typed scripting language for Linux system automation, shipped as
one native executable (Native AOT, .NET 10). A `.scs` file is loaded, statically
checked and interpreted; there is no build step for the script, and data is
never re-parsed as code.

Gate profile: csharp-app + bench

The `gate` skill names the profile's mandatory checks; `gate.scs bench` is the
release benchmark.

## Build and test

```sh
git clone --branch "$(cat CORE_VERSION)" --depth 1 \
  https://github.com/benmoussa-younes/core.git build-dependencies/core
tools/scripts/binaries/gate.scs all     # the mandatory csharp-app checks
tools/scripts/binaries/gate.scs static  # tree, secrets, format, analyzers, reuse, shellcheck, self
tools/scripts/binaries/gate.scs bench   # the interpreter benchmark (mandatory for a release)
tools/scripts/binaries/gate.scs self    # the profile contract
scripts run tools/scripts/binaries/test-gate.scs  # parser smoke test
```

The gate is the only entry point: `all` (default), `static`, `self`, `bench`,
`profile`, `help`, every mandatory check by name (`gate.scs build`, `tests`,
`aot`, …), `--no-build`, `--bench`, `--log PATH`, `--list`. `all` and `self`
skip `bench` unless `--bench` is given; `gate.scs bench` and
`gate.scs self --bench` run it. It parses once, routes to
`tools/scripts/modules/gate-*.scs`, writes one `PASS`/`FAIL` line per check and
prints one `VERDICT` line. The log is
`$TMPDIR/opencode/scripts/logs/gate.log` unless `--log` names another path.
Tests run only as Native AOT executables
(`tools/scripts/binaries/aot-tests.scs`, six projects); there is no
`dotnet test`/VSTest path. CI publishes the app from the checkout inside a
clean `debian:trixie` container, drops to the runner user, and runs
`gate.scs all` with that app first on `PATH`; the release workflow uses the
same container gate. `reuse lint` scans the whole tree and the
undecodable-name fixture is generated at test time.

## Conventions

- No comment: a code file carries only its two SPDX header lines; a `.scs` file
  keeps its shebang. A reason lives in the commit body, the test name or `docs/`.
- Sources are `.scs`; the command is `scripts`; error codes are `SCRIPTS-*`.
- A literal program basename that is a known interpreter or launcher is
  refused with `SCRIPTS-PROCESS-0001`; a literal `scripts` is accepted. A
  computed target is classified at launch: an ELF binary runs, a `.scs` file
  runs as a child of the running interpreter, and an interpreter is refused.
  `SCRIPTS-LINT-0004` is retired; a constant binding is not propagated.
- The tree is `src/`, `tests/`, `tools/scripts/` and `packaging/`; no samples.
- `tests/Scripts.Corpus.Tests` runs the corpus in xUnit, with the four
  black-box axes (fuzz, semantics, JSON, system) in the same project.
- A subfolder may carry a short `AGENTS.md`; the closest file wins.

## Repository facts

- Source `.cs` and `.scs` files carry the two inline SPDX lines; the
  `tests/Corpus/**/*.scs` fixtures are annotated in `REUSE.toml` because their
  line positions are part of the expected diagnostics (`divide_by_zero.scs:2:1`).
- Scripts is `GPL-3.0-or-later`; Core is consumed as source from the pinned
  `build-dependencies/core` checkout (`CORE_VERSION`, `CORE_COMMIT`, fetched by
  `tools/scripts/binaries/core-dependency.scs`) and is `LGPL-3.0-or-later`; the
  .NET 10 runtime components are MIT (`LICENSE.DOTNET`,
  `THIRD-PARTY-DOTNET.txt`).
- The prose documents (README, AGENTS, CHANGELOG, THIRD-PARTY) are
  `CC-BY-SA-4.0`; see `THIRD-PARTY` and `LICENSES/`.
- Scripts is consumed as source; no NuGet package is produced.
- Root markdown is limited to `README.md`, `AGENTS.md`, `CHANGELOG.md` and
  `SECURITY.md`.

## Commits and releases

- One branch per task, `work/<slug>`; one concern per commit; English,
  imperative subject; the body says why.
- Commits and tags are GPG-signed. A change lands on `main` only when
  `tools/scripts/binaries/gate.scs all` prints `VERDICT: PASS`; a release is
  the maintainer's decision.

## Security

- No secret and no consumer's data in the tree or in a fixture.
- A vulnerability report is private: report it privately (GitHub's private vulnerability reporting), never in a public issue.

## Maintenance

- Keep the version and `CHANGELOG.md` up to date after every release.
