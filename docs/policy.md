# Capability policy

`scripts run --profile policy.json script.scs` runs a script under an explicit
capability policy. A policy is a JSON object with `schema_version: 1`. The run
fails closed with `SCRIPTS-RUNTIME-0023` when the policy is invalid or the
kernel cannot enforce it.

```json
{
  "schema_version": 1,
  "filesystem": {
    "read": ["${workspace}"],
    "write": ["${workspace}/out"],
    "execute": ["/usr/bin/echo"]
  },
  "process": {
    "allow": ["/usr/bin/echo"]
  },
  "environment": {
    "allow": ["PATH", "HOME", "LANG"]
  },
  "network": false,
  "audit": "${workspace}/audit.jsonl",
  "limits": {
    "cpu_seconds": 10,
    "file_size_bytes": 1048576,
    "open_files": 256,
    "processes": 4096
  }
}
```

`${workspace}` is the directory containing the entry script; the current
directory when the script is read from standard input.

- `filesystem.read` and `filesystem.write` are path roots. A write root must
  not contain a symbolic link. `filesystem.execute` names executable files,
  not directories; the ELF interpreter of each file is granted automatically.
- `process.allow` names exact canonical executable paths. Every entry must
  also appear in `filesystem.execute`. A symbolic link is resolved before the
  allowlist check.
- `environment.allow` is the only environment visible to the script and to
  child processes. `all_variables` omits every other name.
- `network` must be `false` in this release. The seccomp filter denies socket
  creation and a set of namespace, mount, process-inspection and io_uring
  syscalls.
- `audit` names a JSONL file opened before the sandbox. Events cover policy
  start, process allow/deny and environment deny. The file must be writable.
- `limits` are `RLIMIT_CPU`, `RLIMIT_FSIZE`, `RLIMIT_NOFILE` and
  `RLIMIT_NPROC`. `processes` must be at least 1024 and `open_files` at least
  64 because the runtime itself needs threads and descriptors.

The policy is enforced by the kernel. Landlock provides filesystem and
execution restrictions; seccomp covers the network and dangerous syscalls;
rlimits bound resource use. Landlock is available on Linux 5.13 and newer.
The process allowlist is checked at each `scripts` launch. An allowed program
runs with the filesystem and execution rights of the policy, so allow only
programs whose own behaviour you accept.

A policy is a security boundary only if the agent cannot edit it. Keep it
outside the agent's writable roots and run the sandbox as a separate user when
you need isolation from the agent process itself.
