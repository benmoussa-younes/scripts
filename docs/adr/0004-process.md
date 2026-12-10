# ADR 0004 — process execution restriction and `process.run_script`

Status: **accepted** (2026-12-06, owner decision); D1, D3, D4 and D5 are
superseded by ADR 0011, D2 and D6 are amended there.
Supersedes: the drafted `PROCESS-ADR` premises corrected below.
Scope: `process.run*`, `.scs` children, policy propagation, migration.

## Context

`process.run` accepted any executable. A launcher (`sh`, `env`, `xargs`,
`busybox`, `python`, `node`, …) turns its arguments into a program, which
defeats "an argument is an argument" and the value of `process.allow`:
`sh -c "curl …"` is one allowed program and any number of unenumerated acts.
A shebang script is the same hole one indirection down, and
`/lib64/ld-linux-x86-64.so.2 /bin/sh` is the same hole through the loader.

The legitimate need behind the hole — "run another script of mine" — gets a
first-class answer: `process.run_script` runs a `.scs` child with the same
binary and the parent's policy.

## Decisions

### D1. Literal launchers are refused at check time

A program whose literal basename is an interpreter, a launcher, the dynamic
loader (`ld.so`, `ld-linux*`), `libc.so.6` or `scripts` is the error
`SCRIPTS-PROCESS-0001` at check time. The basename is a string literal or the
literal tail of an interpolated string after its last `/`. A computed basename
keeps the `SCRIPTS-LINT-0004` warning and is checked against the same list at
run time.

The old `SCRIPTS-LINT-0001` warning is retired: the code is kept in the
catalogue with status `retired` for history, and the check-time refusal is the
new `SCRIPTS-PROCESS-0001` in the new `process` category. This is the error
code decision: a semantic refusal is not a lint style note, and the category
and count pins move in the same commit.

### D2. The runnable set is the executable set

`process.allow` and `filesystem.execute` must be the same set. An execute path
outside the allowlist would let an allowed program run a program the policy
never enumerated — `find -exec /usr/bin/id`, `sed -e 'e id'` — so the policy is
refused. The tests exercise both escapes under Landlock. Each allowlist entry
also carries the SHA-256 of the exact file (policy schema 2): the policy is
verified at load, and an execute path inside a write root is refused, so the
script cannot replace the pinned content. The namespace launcher re-verifies
the launched program immediately before it applies the sandbox, because the
launcher is outside the parent's Landlock and adds the execute rule by path;
this closes the replace-after-load window (#83). A copied launcher is allowed
only when its exact content is pinned; a path-only allow is refused.

### D3. The runtime guard is the policy boundary

When a policy is active, the runtime refuses a program under `/proc` (requested
path and resolved target), a refused basename (also through a symbolic link), a
hard link to a known launcher or the running scripts binary, a `#!` program and an ELF whose
`PT_INTERP` is a launcher. A `#!` program is `script_launcher_refused`; a
`.scs` shebang points at `process.run_script`. Without a policy the script has
ambient authority; the checker still refuses a literal launcher.

The loader and `libc.so.6` are refused as *programs*, not as the normal
`PT_INTERP` of a dynamic executable: `ld-linux*` remains the normal loader when
it is the interpreter, and a policy executable whose interpreter is a launcher
is refused by the sandbox. The review wording "ld-linux* as `PT_INTERP`" would
refuse every dynamic ELF; it is corrected here.

### D4. `process.run_script`

`process.run_script(request) -> result<process_result, error>` and
`process.run_script_inherit(request) -> result<integer, error>` run a `.scs`
child with the same running binary:

- the child path is resolved against the parent script's directory, must
  exist, be readable under the policy and end in `.scs`;
- the parent's validated policy is serialized to `SCRIPTS-POLICY-1` with a
  SHA-256 header, written to a sealed `memfd` (created with
  `MFD_ALLOW_SEALING`), and passed on fd 3; the child reconstructs the policy
  without reading the policy file, resolving DNS or expanding `${workspace}`;
- the parent's audit descriptor is an independent append descriptor passed on
  fd 4, so the child's lines append atomically instead of sharing a file
  position with the parent;
- the child receives the request's arguments (`process.arguments()`), working
  directory, environment overlay and standard input; stdout/stderr are
  captured by default (`run_script_inherit` shares them);
- under a capability policy, the interpreter is runnable only through this
  call: a literal `scripts` in `process.run` is `SCRIPTS-PROCESS-0001` at check
  time and a computed `scripts` is refused at run time under a policy. The
  parent's Landlock ruleset grants the running binary execute as the explicit
  interpreter exemption;
- a parent without a policy is `invalid_argument`; a child that names a
  different profile cannot: the runtime places the request arguments after the
  child path, and the inherited-policy child treats them as script arguments.

### D5. Shebang acceptance

The CLI entry loader accepts `#!/usr/bin/env -S scripts run` and the direct
form `#!/path/to/scripts run` (the kernel passes the one argument `run`). The
form `#!/usr/bin/env scripts run` does **not** work: the kernel passes the
whole `scripts run` as a single argument and `env` looks for a program with a
space in its name; `-S` is what splits it. The shebang line is a comment to
the lexer; the end-to-end tests cover the `-S` and the direct forms.
`process.run` never execs a shebang program because the kernel would run the
interpreter instead; it returns `script_launcher_refused` and names
`process.run_script`.

**Invariant.** `process.run_script` and `process.run_script_inherit` are the
only paths to the interpreter under a capability policy. No other launch form
(`process.run`, `process.spawn`, `process.run_inherit`, a pipeline stage or
`parallel.run_all`) carries the parent policy to a `scripts` child; a literal
`scripts` is `SCRIPTS-PROCESS-0001` at check time, and a computed basename is
refused at run time under a policy.

### D6. Captured output and run_script depth are bounded

A captured child stream is bounded by `limits.captured_output_bytes` (default
8 MiB per stream, 4096 to 268435456 bytes). Exceeding it kills the child and
returns `too_large`; the `*_inherit` forms stream and do not buffer. This
closes the OOM path where a child writing an endless stream filled the
parent's memory. A `run_script` chain is capped at 8: the transport carries
the depth, and a deeper call is `invalid_argument`, so a self-recursive child
cannot exhaust the process limit. The limits are enforced before the fatal
2^28 string/collection cap.

## Migration note

The change is breaking in 0.6.0:

| 0.4.0 form | 0.6.0 form |
|---|---|
| `process.run(process.request("sh", ["-c", "cmd …"]))` | call the program directly: `process.run(process.request("cmd", [...]))` |
| a helper written in another language | rewrite it as a `.scs` child and call `process.run_script` |
| `env NAME=value program` | `run_request.with_environment({"NAME": "value"})` |
| `xargs program` | `list.map` then one `process.run` per item |

A policy with an execute path outside `process.allow`, a launcher in a literal
program, a `/proc` program or a shebang program stops at check time or run
time. The migration is named in `CHANGELOG.md`; the release is a minor.

## Consequences

- A script that used `sh -c` for pipes, redirections or environment expansion
  moves to the language's own values, `process.run` on the direct program, or
  a `.scs` child.
- A child cannot widen the policy: the descriptor carries the parent's pinned
  addresses, allowlist, read/write roots, limits, audit and digest.
- The audit of a child is part of the parent's JSONL stream; the digest line
  repeats the parent's policy digest.

## Tests

Check-time and runtime launcher/loader/`/proc`/shebang refusals; the
`process.allow` equality; `find -exec` and `sed -e` under Landlock; the child
capture/inherit/exit code; the policy rewrite between parent load and child
start; the network pin inside the child; the audit digest and append; the
interpreter-only-through-`run_script` call; the `SCRIPTS-PROCESS-0001` corpus
case and the CLI `--profile`/`--policy-fd` refusal.
