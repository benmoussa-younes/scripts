# Capability policy

`scripts run --profile policy.json script.scs` runs a script under an explicit
capability policy. A policy is a JSON object with `schema_version: 2`. The run
fails closed with `SCRIPTS-RUNTIME-0023` when the policy is invalid or the
kernel cannot enforce it.

```json
{
  "schema_version": 2,
  "filesystem": {
    "read": ["${workspace}"],
    "write": ["${workspace}/out"],
    "execute": ["/usr/bin/echo"]
  },
  "process": {
    "allow": [
      { "path": "/usr/bin/echo", "sha256": "0000000000000000000000000000000000000000000000000000000000000000" }
    ]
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
    "processes": 4096,
    "captured_output_bytes": 8388608
  }
}
```

`${workspace}` is the directory containing the entry script; the current
directory when the script is read from standard input.

- `filesystem.read` and `filesystem.write` are path roots. A write root must
  not contain a symbolic link. `filesystem.execute` names executable files,
  not directories; the ELF interpreter of each file is granted automatically.
  The runtime also grants read to the baseline it needs for the loader and
  libc: `/usr`, `/lib`, `/lib64`, `/etc/ld.so.cache`, `/etc/localtime` and
  `/dev/urandom`. When `network` is enabled it also grants `/etc/ssl/certs`
  and `/etc/ssl/openssl.cnf` for the system trust store. The `read` roots add
  to that set; they cannot remove it. The user and group databases are not
  baseline: without `/etc/passwd` in a `filesystem.read` root,
  `system.user_name` falls back to the numeric uid; name-to-id lookups
  (`system.user_id`, `system.group_id`) fail closed and need `/etc/passwd`,
  `/etc/group` and `/etc/nsswitch.conf` in `filesystem.read` when names must
  resolve.
- `process.allow` names exact canonical executable paths and pins their
  content. An entry is `{ "path": "<canonical path>", "sha256": "<64 lowercase
  hex characters>" }`; a string entry, a missing pin or a malformed digest
  refuses the policy with `SCRIPTS-RUNTIME-0023`. At policy load the path is
  resolved, must be a regular executable file of at most 256 MiB, and is
  hashed; a mismatch refuses the policy. The pin is checked at load and again
  in the namespace launcher, immediately before it applies the sandbox: the
  launcher is outside the parent's Landlock and adds the execute rule by path,
  so a file replaced after load would otherwise be granted. An execute path
  inside a `filesystem.write` root is refused, so the script cannot swap the
  content under the pin. A symbolic link is resolved before the check. A
  copied launcher is allowed only when its exact content is pinned; a
  path-only allow is refused. The allowlist must be the
  same set as `filesystem.execute`: every allowlist entry must appear in the
  execute list, and every execute entry must appear in the allowlist. A path
  granted for execution but absent from the runnable set would let an allowed
  program execute it (for example `find -exec`); the policy is refused. A
  multi-hardlink allowed program is refused at launch when the policy has a
  write root, for the same reason. A `.scs` script is code, not a capability:
  it needs no `process.allow` entry and is not added to `filesystem.execute`.
  The example above shows a zero digest as a placeholder; compute the real
  digest with `sha256sum <path>`.
- The runtime classifies the resolved target on every launch: an ELF binary is
  a program, a `.scs` file (or a scripts shebang) is a script child of the
  running interpreter, and an interpreter is refused. With a policy, the
  runtime refuses a program under `/proc`, a basename that is a launcher, an
  interpreter, the dynamic loader or libc (also when a symbolic link resolves
  to it), a hard link to a known launcher or the running scripts binary, and an
  ELF whose `PT_INTERP` is a launcher. A non-scripts `#!` program is
  `script_launcher_refused` with or without a policy; a literal interpreter or
  launcher basename is `SCRIPTS-PROCESS-0001` at check time. Without a policy
  the script has ambient authority; the checker still refuses a literal
  launcher.
- A `.scs` target is a script child with the same binary; under a policy the
  parent policy travels in an inherited descriptor, the parent must be able to
  read the script (a `filesystem.read` root or a write root), and the child
  receives the request's arguments, directory, environment and standard input;
  `process.run` captures its streams and `process.run_inherit` shares them. A
  nested chain deeper than 8 is `invalid_argument`, so a self-recursive child
  cannot exhaust the process limit. The running `scripts` binary is the house
  interpreter, recognised by file identity: a literal `scripts` is accepted,
  its `run` mode is the script child, and its `check`, `format`, `explain`,
  `describe`, `version` and `help` modes execute no program and run under the
  launcher-applied policy. A copied `scripts` binary is refused.
- Every child under a policy runs in a per-child user + PID namespace. A trusted
  broker thread, started before Landlock/seccomp, spawns util-linux `unshare`;
  the hidden launcher is namespace PID 1, applies the policy and exits with the
  target, so the kernel kills every descendant even when it left the process
  group. `process.run_inherit`, `process.run`, `spawn`, pipelines and a `.scs`
  script child share the boundary; a missing `unshare` or a failed namespace
  creation is a process error, not a process-group fallback. See ADR 0010.
- `environment.allow` is the only environment visible to the script and to
  child processes. `all_variables` omits every other name.
- `network` is `false` (or missing) when no network is allowed, or an object:

  ```json
  {
    "network": {
      "allow": [{ "host": "api.example.com", "port": 443 }],
      "tls": { "minimum_version": "1.2", "revocation": "offline", "crl": ["${workspace}/ca.crl"], "revocation_required": true },
      "timeouts": { "connect_ms": 5000, "total_ms": 30000 },
      "body_limit_bytes": 8388608,
      "redirects": { "maximum": 5, "cross_host": false },
      "cookies": { "maximum": 128, "maximum_bytes": 65536 },
      "decompression": true
    }
  }
  ```

  `network: true` is refused because it names no host; a policy that lists no
  host allows no host. Every host is resolved once at policy load and pinned;
  a name that resolves to a loopback, link-local (including the metadata
  address), private, carrier-grade NAT, unique-local, documentation,
  multicast or unspecified address refuses the run unless the allowlist entry
  is an explicit IP literal. Only `https://` URLs are accepted; a plain
  `http://` URL is `invalid_url` before any socket. TLS verification is always
  on, with a 1.2 floor or an explicit 1.3 floor; there is no insecure switch and
  no proxy. `tls.revocation` is `"none"` (the default) or `"offline"`;
  `tls.crl` lists the signed CRL files read at policy load (PEM or DER, inside
  the read roots, at most 16 MiB), and `tls.revocation_required` makes a
  missing, expired or wrongly signed CRL a failure (the default is soft fail).
  Both `tls.crl` and `tls.revocation_required` require
  `tls.revocation: "offline"`; the policy is refused otherwise. There is no
  OCSP and no online fetch; the CRL check never leaves the pinned policy.
  Redirects are followed only to an allowlisted host and port; an
  HTTPS request is never redirected to HTTP; a cross-host redirect is refused
  unless `redirects.cross_host` is `true`. A policy that allows a host cannot
  also have a non-empty `process.allow`, because an allowed program would
  bypass the host check.
- `network.cookies` is off by default. An object
  `{ "maximum": 128, "maximum_bytes": 65536 }` enables a memory-only jar:
  `maximum` is the total cookie count (1 to 1024) and `maximum_bytes` the total
  stored bytes (1024 to 1048576). Cookies are scoped to the exact scheme, host
  and port that set them and are host-only; a `Domain` attribute never widens
  the scope. The client sends one `Cookie` header from the jar; a script-set
  `Cookie` header is `invalid_request` while the jar is on. The audit records
  no cookie name or value.
- `network.decompression` is on by default with `gzip`, `deflate` and `br`.
  `false` disables it; an object `{ "enabled": true, "encodings": ["gzip",
  "br"] }` selects a subset (`enabled: false` is off; an unknown encoding is
  refused). The client owns `Accept-Encoding` while decoding is on; a
  script-set `Accept-Encoding` is `invalid_request`. The `body_limit_bytes`
  bound applies to the decompressed body. A stacked or unknown
  `Content-Encoding` is `response_failed`.
- `audit` names a JSONL file opened before the sandbox. Events cover policy
  start, process allow/deny, environment deny and each HTTP decision
  (host, port, method and status; never the URL, a header, a cookie name or a
  cookie value). The file must be writable; keep it outside the script's write
  roots, because the audit is a log, not a tamper-proof record.
- `limits` are `RLIMIT_CPU`, `RLIMIT_FSIZE`, `RLIMIT_NOFILE` and
  `RLIMIT_NPROC`, plus `captured_output_bytes`: the bound on **each** captured
  stdout/stderr stream of a child (default 8 MiB, from 4096 to 268435456). A
  child that exceeds it is killed and the call returns `too_large`; the
  `run_inherit` form streams instead of capturing. `processes` must be at
  least 1024 and `open_files` at least 64 because the runtime itself needs
  threads and descriptors.
- `limits.memory_bytes` (at least 64 MiB) and `limits.wall_seconds` (at most
  86400) bound the **whole run**: the interpreter and every child share one
  delegated cgroup v2 run cgroup with `memory.max`, `memory.swap.max=0` and
  `pids.max`; the process count is therefore per-cgroup, not per-uid. A
  trusted janitor outside the sandbox kills the remaining tree and removes
  the cgroup when the interpreter exits, and a `wall_seconds` expiry is a
  SIGTERM (exit 143) followed by a cgroup kill after two seconds. A policy
  that sets either aggregate limit is refused when the cgroup cannot be
  created; a host without delegated cgroups keeps the per-process rlimits and
  the per-uid `RLIMIT_NPROC` caveat. Under a policy each live child also has a
  namespace trampoline and launcher process, so `limits.processes` and
  `pids.max` count three pids per captured child; the effective child count is
  about a third of the limit.

The policy is enforced by the kernel. Landlock provides filesystem and
execution restrictions, and — for a network policy — TCP connect rules by
port (Landlock ABI 4 or later; an older kernel fails closed with
`SCRIPTS-RUNTIME-0023`). Seccomp always denies the namespace, mount, tracing,
keyring and io_uring syscalls; when the policy allows network it permits only
`AF_INET`/`AF_INET6` stream sockets with the TCP protocol. rlimits bound
resource use. When the policy enables `network`, the TLS trust store is read
from `/etc/ssl/certs` (public data) and `/etc/ssl/openssl.cnf`. A custom CA is
named by `SSL_CERT_FILE` or `SSL_CERT_DIR`; the variable must be listed in
`environment.allow` and the CA path must be inside the policy's `read` roots.
A policy that does not allow the variable clears it once after policy load,
before the sandbox and the first handshake, so the launcher's test CA is never
trusted implicitly. Certificate revocation is checked only
when the policy sets `tls.revocation: "offline"`: the signed CRLs are read and
parsed at policy load, and a revoked leaf or intermediate is `tls_failed`.
There is no OCSP and no online fetch. The process allowlist is checked at each
program launch. An allowed program runs with the filesystem and execution rights of
the policy, so allow only programs whose own behaviour you accept.

A policy is a security boundary only if the agent cannot edit it. Keep it
outside the agent's writable roots and run the sandbox as a separate user when
you need isolation from the agent process itself.
