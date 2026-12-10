# Governance

## Compatibility promise

scripts is a `0.y.z` project. Until 1.0.0:

- a patch release does not change the grammar, the set of accepted programs,
  the standard-library catalogue or the meaning of an existing error kind;
- a minor release may add or rename a surface; it removes a surface only after
  that surface was deprecated in an earlier minor release, and the
  `CHANGELOG.md` names every break;
- the machine contracts are versioned: `describe` carries `schema_version` and
  the policy carries its own `schema_version`; a reader refuses a number it does
  not know;
- the `.scs` source is the compatibility boundary: a script that checks with
  `--deny-warnings` and runs on the previous minor is expected to check on the
  next one, except for a break listed in the changelog.

## Deprecation policy

- a surface is deprecated in the `CHANGELOG.md` of a minor release, with the
  replacement named;
- it keeps working for at least one minor release;
- it is removed in a later minor, never in a patch release, and the changelog
  names the removal and the migration;
- an opaque type or a builtin record is removed only with a migration note.

## Release checklist

Before a tag:

- `tools/scripts/binaries/gate.scs all` prints `VERDICT: PASS`;
- `tools/scripts/binaries/gate.scs bench` passes;
- `tools/scripts/binaries/aot-tests.scs --all` passes;
- `SCRIPTS_HEAVY_TESTS=1` on the runtime tests passes;
- `reuse lint` passes;
- `scripts run tools/scripts/binaries/check-packaging.scs` passes and the SBOM
  (`packaging/scripts-dependencies.spdx`) is fresh;
- every version surface reads the release version;
- the security test suites report zero skips on the release host.

The owner performs the tag, the release, the key acts and the account acts; the
agent does not tag, release or push to `main`.

## No 1.0.0

This 0.y series does not promise 1.0.0 and does not reserve a date for it. A
1.0.0 is a future owner decision that requires a frozen compatibility promise,
which this page does not yet give.
