# Release runbook

The release tool is `tools/release.scs`. It has two commands: `prepare` checks
the tree before the owner cuts a tag, and `next` moves the version surfaces to
the next release. It never creates, moves, deletes or pushes a tag; the tag is
the owner's act.

The Release key is
`5E8FE6CD18C9BAA30D41DA83E732797757001785`; its public half is
`packaging/maintainer-key.asc`. The release workflow imports that file and
`packaging/verify-release.sh --require-tag` requires the signed tag.

The repository rules refuse a direct push to `main`: a release branch reaches
`main` through a pull request with the required status checks. After the merge,
fetch and reset `main` to `origin/main`; the preflight and the tag run from
there.

## Preflight

```sh
scripts run tools/release.scs prepare vX.Y.Z
```

`prepare` fails with exit 1 on any finding and exit 2 on usage. It checks:

- the tree is clean (tracked changes and untracked files);
- `HEAD` is exactly `origin/main` (`git fetch` first, after the release PR merge);
- `vX.Y.Z` is absent locally and on `origin`;
- the version metadata names `X.Y.Z` in `packaging/debian/changelog`,
  `packaging/debian/control`, `CHANGELOG.md` (top release, `[X.Y.Z]` link and
  `Unreleased` compare link) and `README.md`;
- the git-derived version is based on the previous release tag and is not
  ahead of `X.Y.Z`;
- the packaging check (`tools/scripts/modules/packaging.scs`) passes;
- `packaging/maintainer-key.asc` carries the Release key fingerprint and
  `README.md` names it. The policy is presence: the Release key must be in the
  file; extra keys are not a preflight failure.

On success it prints the owner's two commands, exactly:

```sh
git tag -s -u 5E8FE6CD18C9BAA30D41DA83E732797757001785 vX.Y.Z -m "Scripts X.Y.Z"
git push origin vX.Y.Z
```

The tag push triggers `.github/workflows/release.yml`: the gate, the
tag/version check, the Debian package and tarballs, the release evidence, the
smoke test, the licence SBOM, the dependency SBOM
(`packaging/scripts-dependencies.spdx`), the provenance attestation and the
GitHub release.

## Reproducibility

Two clean builds with the same toolchain and `SOURCE_DATE_EPOCH` produce the
same bytes; the 0.5.1 candidate was checked this way for the binary and the
Debian package. A different toolchain (compiler, libc, SDK) may produce a
different binary. The release artifact's provenance is the build attestation,
and the source tarball plus `verify-release.sh` prove coherence with the tagged
tree. A byte-identical cross-toolchain rebuild is not claimed.

Use `--repository <path>` to check another checkout. Use
`--skip-packaging-check` only for a fixture; the real preflight runs the
packaging check.

## Next version

After a release, write the two new entries by hand, then move the remaining
surfaces from one input:

```sh
scripts run tools/release.scs next X.Y.Z
```

Write by hand:

- the new `packaging/debian/changelog` entry at the top, `scripts (X.Y.Z)`,
  with a date **later** than the previous entry; lintian rejects a duplicate
  date (`latest-changelog-entry-without-new-date`);
- the new `CHANGELOG.md` section at the top, `## [X.Y.Z] - <YYYY-MM-DD>`,
  above the previous release section.

`next` then validates the top Debian entry and the top CHANGELOG section and
rewrites:

- the single `Version:` field of `packaging/debian/control`;
- the `[Unreleased]` compare link and a `[X.Y.Z]` link (the hand-written
  `## [X.Y.Z]` heading is kept; an `## [Unreleased]` heading is dated from
  `--date <YYYY-MM-DD>`);
- the `README.md` release badge, the Debian and tarball install lines, the
  current-release sentence and the unsigned-release list; the historical
  first-release sentences are unchanged.

`next` never renames a released Debian entry or a released CHANGELOG section:
when the top Debian line does not already name `X.Y.Z`, or the top CHANGELOG
section is a released version, it refuses and names the hand-written entry
that is missing. This is the guard against the 0.5.0 failure, where the tool
renamed the previous release entry and produced a duplicate date.

It verifies the new surfaces before writing and is idempotent. It refuses a
version that is not greater than the previous release and refuses a malformed
version or date. It does not commit: review the diff, run the gate, commit.

```sh
scripts run tools/release.scs next 0.3.4
tools/scripts/binaries/gate
git diff --check
```

## Tag prune

A tag with no GitHub release is a prune candidate, not a release. List the tags
and the published releases:

```sh
git ls-remote --tags origin
gh release list
```

A published release tag is immutable. A pre-release tag that names the tree's
version but has no release, asset or attestation may be moved by the owner after
recording why. Deleting an unpublished tag is the owner's act; the tool never
deletes, moves or force-pushes a tag. Before asking the owner, confirm that
`gh release view <tag>` fails and that no asset or attestation names it. The
owner then decides whether to delete the tag and re-tag the corrected commit.

## Gate lock

`tools/scripts/binaries/check-all.sh` (and therefore `gate`) and
`gate-static` take an advisory `flock` on
`${TMPDIR:-/tmp}/scripts-gate/scripts-gate.lock` for the whole run. A second
.NET gate prints

```text
gate: another .NET gate holds ${TMPDIR:-/tmp}/scripts-gate/scripts-gate.lock; waiting...
```

and waits. Set `SCRIPTS_GATE_LOCK` to use another file or
`SCRIPTS_GATE_LOCK_DIRECTORY` to use another directory. The release tests
(`tools/scripts/binaries/test-release.scs`) run as part of the gate's script
helpers step.

## The gate

```sh
tools/scripts/binaries/gate
```

The gate ends with exactly one `VERDICT` line and does not change tracked
files. A red gate stops the release: fix the finding, commit, and run
`prepare` again.

`gate --bench` adds the benchmark gate: the eleven pinned workloads are measured
against `dd2a56f` (the 0.4.0 head before the performance work). A workload
fails when it is more than 5 % and more than 2 ms slower. The 2 ms floor
absorbs the measured AOT binary growth of a release that adds a subsystem;
0.6.0's HTTP stack added about 4.7 MB and 1.1-1.3 ms of startup, and the
interpreter workloads stayed at or below the baseline.
