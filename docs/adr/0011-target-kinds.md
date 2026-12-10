# ADR 0011 — process target kinds

Status: **accepted** (2026-12-09, owner decision)
Supersedes: ADR 0004 D1, D3, D4 and D5.
Amends: ADR 0004 D2 and D6.
Scope: `process.request`, `process.run`, `process.run_inherit`, `process.spawn`,
pipelines, `parallel.run_all`, the capability policy, the checker warning
`SCRIPTS-LINT-0004`, the identity of the running interpreter.

## Context

ADR 0004 refused a literal interpreter or launcher in `process.request` and
warned, with `SCRIPTS-LINT-0004`, whenever the program argument was computed.
That warning is a property of a string expression, not of the program:

- it fires on `scripts` (the house interpreter), on `git` and on `child.scs`
  alike, although those are the sanctioned targets;
- it fires on `bash` without stopping it, so it is not a boundary;
- a gate that runs `scripts check` therefore carries a scoped exemption from
  `--deny-warnings`, which hides every other warning on the exempt files.

The program's kind is not statically knowable. A string can name a binary, a
`.scs` script, a missing file, or an interpreter; PATH, a symlink, a policy
read root and the filesystem decide at launch. The checker must not stat the
filesystem, and a type annotation cannot prove the file's content.

## Decisions

### D1. Four target kinds, decided at launch

`ProcessOperations.Launch` classifies the resolved target once, on every launch,
with or without a policy:

| Target | Kind | Launch |
|---|---|---|
| ELF with a normal or absent `PT_INTERP` | **binary** | the program, exactly as before |
| `.scs` extension, or a scripts shebang | **script** | a child of the running interpreter (`run`) |
| a non-scripts shebang | **interpreter** | refused always (`script_launcher_refused`) |
| a literal or resolved interpreter/launcher basename, `/proc`, a hard link to a known launcher (a busybox/toybox applet under a non-launcher basename is a binary) | **interpreter** | refused always (`launcher_refused`) |

A busybox/toybox applet is a hard link to a multicall launcher. It is allowed
when the requested and resolved basenames are not launcher names, because the
applet dispatches by its basename, not to a shell. A basename that begins with
the launcher name (`busyboxx`, `toyboxx`) reaches the multiplexer and is
refused. A hard link to `sh`, `bash`, the running `scripts` binary, an
interpreter or the loader is still refused. An applet that itself execs
another program (`find -exec`, `time`, `chroot`, …) is a program that execs
another file and is outside this ADR's guarantee (D5).

The classification is in the existing launch funnel, not in `process.request`:
`with_working_directory` and `with_environment` can change resolution after the
request value is built, so the plan is computed at launch. The `.scs` path is a
file path: a target ending in `.scs` is resolved against the effective working
directory, never searched in PATH. A relative child path is therefore relative
to the working directory (the one `with_working_directory` sets, or the process
directory); the old `run_script` parent-script-relative base is retired.

### D2. The checker keeps one static rule

`process.request` and `process.spawn` with a **literal** basename in the
interpreter/launcher/loader/libc set is `SCRIPTS-PROCESS-0001` at check time; a
literal `scripts` is accepted. A computed program emits no diagnostic: its kind
is a runtime fact. `SCRIPTS-LINT-0004` is retired; `--deny-warnings` keeps its
meaning for every warning that remains.

### D3. The running `scripts` binary is the house interpreter

The running binary is recognised by device and inode (`/proc/self/exe`), not by
its name. Its subcommands are classified:

- `run <script> <args>` is the script kind; the target receives the parent
  policy in an inherited descriptor and the depth is capped at 8.
- `check`, `format`, `explain`, `describe`, `version` and `help` execute no
  program and are trusted self modes. Under a policy the namespace launcher
  applies the policy to the child, so the compiler reads and writes under the
  policy's filesystem rules; no policy descriptor is needed.
- an empty argument list, `--version` and `--help` are the same self modes;
  `run` without a path, `run -`, an unknown subcommand and the hidden
  `--internal-*` entries are `invalid_argument`.

A different file named `scripts` is an interpreter copy, not the running one:
it is refused. Without a policy a script target runs with the parent's ambient
authority; the script child depth is carried by the hidden `--script-child` and
`--run-script-depth` options, so the cap applies in both modes.

### D4. `process.run_script` is removed

`process.run_script` and `process.run_script_inherit` were the explicit spelling
of the script kind. The one spelling is now a request whose target is a `.scs`
file (or a running `scripts run`):

```scs
process.run(process.request("child.scs", arguments))
process.run_inherit(process.request("child.scs", arguments))
```

`SCRIPTS-TYPE-0068` names the replacement for the old spelling. There is no
alias and no second resolver.

### D5. The capability policy is unchanged in schema, type-aware in meaning

The policy schema stays 2. `process.allow` is the set of pinned **programs**
(ELF binaries); a `.scs` script is code, not a capability: it needs no entry,
and the parent must be able to read it (`filesystem.read` or a write root). The
child receives the parent policy and applies its own kernel sandbox, so nested
scripts compose. A `.scs` target is not added to `filesystem.execute`; the
running interpreter is the runtime's own exemption.

`process.allow` and `filesystem.execute` remain the same set for binaries. The
runtime adds exactly its mechanics: a pinned ELF's `PT_INTERP` and the running
interpreter. An interpreter is never a `process.allow` entry; a pinned program
that execs another file is outside this ADR's guarantee, as before.

### D6. Two corrections

1. **The running image.** The namespace broker, the script child and the cgroup
   janitor start `/proc/self/exe`, not `Environment.ProcessPath`. The broker
   passes the running image to `unshare` as an inherited descriptor
   (`/proc/self/fd/6`), because `/proc/self/exe` inside `unshare` is `unshare`.
   A writable binary path can no longer be replaced before the launcher execs
   it.
2. **The policy before the source.** A `run` with `--profile` or `--policy-fd`
   loads the policy, opens the audit and applies the sandbox **before**
   `LoadProgram`; a `.scs` child's entry and imports are read under the policy's
   read roots, and a parse-error excerpt cannot print a file outside them.

### D7. No interpreted program under a policy

A non-scripts shebang is refused with or without a policy. A Python or shell
tool is not a process target; the scripts profile's own tools are ported to
`.scs` or run outside the `.scs` gate. A future interpreted-program policy would
need its own ADR: the interpreter becomes executable for every allowed program,
which is a weaker contract than a pinned ELF.

## Consequences

- A gate runs `scripts check`/`format`/`run` with no literal or computed
  launcher and no warning; the identity launchers keep their
  `/proc/self/exe` module or use the literal `scripts`.
- A `.scs` child no longer needs a profile; under one it keeps the policy,
  audit and depth.
- A computed `bash` is a runtime `launcher_refused` (under a policy, and the
  direct name always); a computed `git` runs.
- The scripts repository's own `.sh` helpers are ported to `.scs`; the gate's
  `reuse` check becomes a `.scs` licence check and the official `reuse lint`
  runs in CI.
- `process.run_script` disappears from `describe`; the catalogue count drops by
  two.

## Tests

Check-time: the literal launcher refusal, the literal `scripts` acceptance, a
computed program is clean, `--deny-warnings` still fails on an unused binding.
Runtime: a `.scs` target captures/inherits, runs with and without a policy,
keeps the policy/audit/depth, is read under the read roots; a foreign shebang is
refused with and without a policy; a computed interpreter is refused; a copy
named `scripts` is refused (a neutral-name copy runs as an ELF); the running
`scripts` `check`/`format`/`run` work under a
policy; `/proc/self/exe` as a requested target is refused.
Security: the running image is `/proc/self/exe`; the policy is applied before
the source is read; the broker passes the image by descriptor.
