# Agent guide

`scripts` is a statically checked, interpreted language for Linux automation.
Every program is a `.scs` file run by one native binary.

## Discover the language

```sh
scripts describe --format json --compact --name process
scripts describe --format json --compact --name filesystem
scripts describe --format json --compact --name cli
scripts check --effects script.scs
```

The full `describe` document is authoritative but large. Prefer `--compact`;
it returns signatures, summaries, effects and risk flags without examples or
the error catalogue. `scripts --help` prints the command synopsis. `cli.parse`
treats `--help` as a value: `is_help()` is true and `help_text()` returns the
synopsis; the parser prints nothing.

## Write a program

```scs
record Service {
    name: string,
    port: integer
}

enum Health {
    healthy,
    degraded,
    down
}

let service = Service(name = "api", port = 8080)
let health = Health.healthy
```

Values are immutable unless bound with `let mutable`; lists and maps have value
semantics. Use `result<T, error>` and `?` for expected failures, and `match`
for exhaustive decisions. Use `option<T>` (`some`/`none`) when absence is not an
error, and `or exit(code[, message])` at a terminal empty match.

A bare `import "path.scs"` resolves from the entry script's directory, so every
module in a program shares one project root; `./` and `../` stay local to the
importing file.

Records support named construction, field access, structural equality,
`json.encode`, record patterns, `let` destructuring and `from_json`:

```scs
let decoded = Service.from_json(json.encode(service)?)?
match decoded {
    Service { name, port } => io.write_standard_output_line("{name}:{port}")
}
```

Nullary enums support `Health.healthy`, enum patterns and exhaustive `match`.
`bytes` is immutable binary data with `length`, `get_at_index`, `slice`,
`to_string`, `to_hex`, `sha256`, `hmac_sha256` and `constant_time_equal`;
`filesystem.read_bytes`/`write_bytes` handle binary files. There is no bytes
literal.

## Run safely

```scs
let outcome = process.run(process.request("git", ["status", "--short"]))?
```

`process.run` never uses a shell. The target is classified at launch: an ELF
binary runs, a `.scs` file runs as a child of the running interpreter, and an
interpreter is refused. A literal launcher (`sh`, `env`, `xargs`, the loader)
is `SCRIPTS-PROCESS-0001` at check time; a non-scripts `#!` program is
`script_launcher_refused` at run time. The running `scripts` binary is the
house interpreter, not a launcher: a literal `scripts` is accepted, its `run`
mode is the script child, and its `check`, `format`, `explain`, `describe`,
`version` and `help` modes are trusted self modes. A `.scs` child under a
policy inherits the parent's policy, audit and depth; without one it has
ambient authority. There is no `process.run_script`: the target is the child.
For untrusted or generated scripts, use a capability policy:

```sh
scripts run --profile agent.json --json-out script.scs
```

See [`docs/policy.md`](policy.md). The policy is only a boundary when the agent
cannot edit it and the sandbox runs as the intended user.

## Verify

```sh
scripts check --errors-json script.scs
scripts check --brief --no-warnings script.scs
scripts run --json-out script.scs
scripts run --brief --no-warnings script.scs
```

`check` exit 251 means a static error; `run` exit 253 means a runtime failure or
an unhandled top-level error. The JSON documents carry the stable `SCRIPTS-*`
code, position, cause and suggestion. `--brief` renders one header line per
human diagnostic plus an optional suggestion line; `--no-warnings` hides the
human warning block while the JSON documents keep it. `--errors-json --compact`
keeps only `code`, `severity`, `message`, `file`, `line`, `column` and
`suggestion` per diagnostic; the full document stays the default.

For performance regressions, run `tools/scripts/binaries/gate.scs bench`
(baseline `dd2a56f`, eleven workloads, 5% tolerance).

## Current limits

- Record `from_json` accepts primitive, list, string-keyed map, nested
  record/enum and `option<T>` fields; recursive records are not decoded.
- `let` destructuring is for records only.
- Module-qualified enum values are supported; module-qualified type
  annotations are not.
- `http` is HTTPS-only (TLS 1.2 floor, 1.3 opt-in) and reaches the network only
  under a `--profile` whose `network` object allows the host and port; without
  one every call returns `network_denied`, and a plain `http://` URL is
  `invalid_url`. Certificate revocation is offline only: a policy may name
  signed CRLs with `network.tls.revocation: "offline"`; there is no OCSP or
  online fetch. A cookie jar is off by default; `network.cookies` enables an
  origin-scoped, bounded jar, and a script-set `Cookie` header is then
  `invalid_request`. Responses are decoded (`gzip`, `deflate`, `br`) by
  default; `network.decompression` can disable it and
  `http_request.without_decompression()` returns the raw bytes for one request.
  See [`docs/http.md`](http.md).
- No user generics, inheritance, methods on records, payload-carrying enums or
  exceptions.
