# ADR 0010 — per-child containment for policy processes

Status: **accepted** (2026-12-08, owner validated the F17 goal; the broker
thread and the `util-linux` launcher are the implementation). Amended by ADR
0011: `process.run_script` is removed; a `.scs` child is the script target.
Scope: `process.run`, `process.run_inherit`, `process.spawn`, pipelines,
the policy sandbox.

## Context

F17: under a policy, a `process.run_inherit` child could fork a `setpgid`
descendant and exit. The descendant left the child's process group, and
`/proc` is denied under Landlock, so the interpreter could not reach it. The
direct child returned, yet the descendant kept running. The same gap exists for
every child form that starts a process and then returns.

The 2026-12-08 spike proved the kernel side: a per-child PID namespace kills a
`setpgid` descendant when namespace PID 1 dies, on the host and in rootless
Podman. It also proved that a trusted process outside Landlock/seccomp must
create the namespace. A single-threaded C probe can call
`unshare(CLONE_NEWUSER|CLONE_NEWPID)`; a managed .NET process cannot. The
follow-up probe is decisive:

- `unshare(CLONE_NEWUSER)` succeeds in a single-threaded process;
- the same call returns `EINVAL` once the process has a thread, and a .NET
  process always has runtime threads.

The launcher therefore cannot create the user namespace itself. It needs a
single-threaded trampoline. `util-linux` `unshare --user --map-root-user --pid
--fork --kill-child=SIGKILL` is that trampoline: it creates the namespaces,
forks the namespace init, forwards the child's exit code and kills the child
when the trampoline dies. It is unprivileged and already present on the
supported Debian releases.

## Decisions

### D1. One trusted broker thread, started before the sandbox

The interpreter starts a broker thread after creating the run cgroup and before
`NativeSandbox.ApplyKernel`. Landlock and seccomp are per-thread: the broker
thread keeps an empty domain and an empty filter while the interpreter thread
is sandboxed. The thread receives launch requests with the already resolved
program, arguments, environment, working directory and stdio. It never runs
script text and never widens the policy.

### D2. The broker spawns a single-threaded `unshare` trampoline

For each child the broker starts
`/usr/bin/unshare --user --map-root-user --pid --fork --kill-child=SIGKILL --
<scripts> --internal-sandbox-launcher`. The trampoline creates the user and PID
namespaces; the hidden launcher becomes PID 1. The launcher reads the sealed
policy transport and applies Landlock, seccomp and the rlimits, then spawns the
target as PID 2. For `process.run_script` the launcher does not apply the
policy: the child interpreter applies its own inherited policy, so nested
sandboxes compose. If the trampoline or the namespace fails, the launch fails
closed with a process error; there is no process-group fallback under a policy.

### D3. The direct child is the trampoline

The interpreter waits on the trampoline, so the existing `ChildProcess`
wait/pump/terminate contract is preserved. The trampoline's exit code is the
launcher's, and the launcher's exit code is the target's. `unshare`'s
`--kill-child` makes a terminated trampoline kill namespace PID 1, and the
kernel kills every descendant. A sandbox child skips the `/proc` tree walk:
a signal reaches the trampoline, not a `/proc` scan.

### D4. Stdio is inherited; captured children use the existing pipes

`process.run_inherit` inherits the interpreter's stdin/stdout/stderr through the
trampoline and launcher. Captured children use the existing `posix_spawn`
pipes: the pipe write ends are inherited by the trampoline and the launcher;
the interpreter reads the read ends and pumps them as before. There is no
descriptor passing, no broker proxy and no second copy of the output.

### D5. `--json-out` and nested `run_script` use the same boundary

Under `--json-out`, `run_inherit` pumps the same captured pipes; the namespace
still dies with the direct child. A `run_script` child is PID 2 of the parent
namespace and starts its own broker thread before applying its own policy; its
children get a nested namespace. The 292-test EndToEnd suite and the nested
`run_script` probe cover both.

### D6. The deployment requires `util-linux`

The `.deb` depends on `util-linux`; the tarball documents the same. A host
without `/usr/bin/unshare` (or `/bin/unshare`) fails a policy launch closed.
This is an explicit runtime dependency, not a silent weakening.

### D7. Probe safety

The F17 probe must never signal a pid without validating it. The check rejects
empty, non-numeric and `<= 1` pid files, verifies `/proc/<pid>/comm` and the
start time from `/proc/<pid>/stat`, and only then sends a signal. The
destructive regression (invalid pid, verified-pid kill, descendant death) runs
only in a dedicated rootless Podman container with a memory and pid cap. The
product code uses only positive pids from `ChildProcess` and
`ProcessTree.DescendantsDeepestFirst`; it has no `kill(-1)` path.

## Consequences

- One extra process per policy child (`unshare` plus the hidden launcher); the
  target is one process deeper. The process count is bounded by the run cgroup.
- The existing child table, pumps, deadlines and signal handling stay in place.
- The per-child namespace is portable to rootless Podman, where `/sys/fs/cgroup`
  is read-only. The F18 run cgroup remains the aggregate memory/wall-clock
  boundary; no per-child cgroup is needed.
- A host that disables unprivileged user namespaces cannot run a policy child;
  the launch fails closed with a process error.
- `unshare` must preserve fds 3, 4 and 5; the probe confirms that it does.

## Evidence

- `/srv/tmp/opencode/scripts/f17-broker/` spike (host/Podman PID namespace,
  signal/stdin/stdout, red `setpgid` case); scratch removed, record in the plan.
- `tests/Scripts.EndToEnd.Tests/SandboxBrokerEndToEndTests.cs` — normal and
  `--json-out` `run_inherit` with a `setpgid` descendant: alive during the call,
  gone afterwards.
- Full EndToEnd AOT suite: 292/292. The product regression is the suite; the
  destructive probe is the container-only `red_check.sh`.
