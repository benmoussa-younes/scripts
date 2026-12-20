# Samples

Runnable, self-contained examples for Scripts. Each directory is one
feature type with a `main.scs` entry and its `expected.txt`;
`05-modules` also imports a module under `lib/`.

Every sample starts with the shebang and the two SPDX lines and has no other
comment. Every sample except `16-policy` passes `scripts check --deny-warnings`,
`scripts check --effects` and `scripts run --no-warnings` with exit 0, in under
a second; `16-policy` passes the same checks and runs with
`--profile samples/16-policy/policy.json`. Samples run without root, make no
network call, use no secret-source reader and write or remove only files under
a temporary directory they release. The HTTP sample builds requests and shows
the default refusal without a profile; `15-effects` pins the exact
`check --effects` manifest and `16-policy` shows allowed workspace reads and
denied outside access, environment and process launch.

Run one sample from the repository root:

```sh
scripts check samples/01-basics/main.scs
scripts check --effects samples/15-effects/main.scs
scripts run samples/01-basics/main.scs
scripts run --no-warnings samples/05-modules/main.scs
scripts run --profile samples/16-policy/policy.json samples/16-policy/main.scs
```

Run the verifier over every sample entry and module:

```sh
scripts run tools/scripts/binaries/test-samples.scs
```

## Sample index

| Directory | Demonstrates |
| --- | --- |
| [`01-basics/`](01-basics/main.scs) | `let`/`mutable`, literals, interpolation, arithmetic, comparisons, `if`/`else`, `while`, `for`/`range`, `break`/`continue`, literal `match`, `assert`, `integer`/`float` methods, conversions |
| [`02-functions-and-errors/`](02-functions-and-errors/main.scs) | functions, recursion, closures, lambdas, higher-order functions, `result<T,E>` with `?`/`match`/`is_ok`/`value_or`/`value_or_fail`/`ignore_error`/`transform_error`, `list<result>.collect`, `option<T>` |
| [`03-records-and-enums/`](03-records-and-enums/main.scs) | records, enums, named construction, structural equality, destructuring, record patterns, `json.encode`, `from_json`, optional fields |
| [`04-collections/`](04-collections/main.scs) | `list<T>` methods, `map<K,V>` methods, `range`, grouping, flattening, chunking, sorting, value semantics |
| [`05-modules/`](05-modules/main.scs) | `import` with an alias, `public` constants/functions/records/enums, a private helper, `scripts check --module` on [`lib/units.scs`](05-modules/lib/units.scs) |
| [`06-strings-paths-encoding/`](06-strings-paths-encoding/main.scs) | `string` splitting/trimming/replacing/regex/parsing/padding/templates, `path` receiver methods and `/`, `encoding` base64/hex/url |
| [`07-json-csv-and-bytes/`](07-json-csv-and-bytes/main.scs) | `json` encode/decode/pretty/bytes/files/NDJSON, `json_value` accessors and builders, `csv`, `bytes` |
| [`08-files-and-streaming/`](08-files-and-streaming/main.scs) | `filesystem` read/write/atomic/exclusive/bounded, temporary directory handle, `for_each_line`, `for_each_line_bounded`, `for_each_chunk`, `for_each_entry`, `walk_directory`, `glob`, `hash_file`, links, status, permissions, `file_lock` |
| [`09-processes-and-pipelines/`](09-processes-and-pipelines/main.scs) | `process.request`/`run`/`run_inherit`/`spawn`/`wait_for_process`/`terminate`, request modifiers, `process.pipeline`, `pipeline_to_file_overwrite`, `require_success` |
| [`10-cli-and-environment/`](10-cli-and-environment/main.scs) | `cli.option`/`positional`/`definition`/`parse`, `cli_arguments` accessors and help, `environment` get/set/remove/all and child inheritance |
| [`11-parallel/`](11-parallel/main.scs) | bounded `parallel.transform`, `parallel.run_all`, `parallel.walk_directory`, input-order and deterministic-walk guarantees, rejected worker bounds |
| [`12-crypto-and-secrets/`](12-crypto-and-secrets/main.scs) | `crypto` hashes, HMAC, HKDF, PBKDF2-SHA1, AES-256-GCM, ChaCha20-Poly1305, XChaCha20-Poly1305, Argon2id, ML-KEM, ML-DSA, composite signatures, `secret` lifecycle and release |
| [`13-http/`](13-http/main.scs) | `http.new_request`, `http.header` with a `secret`, request modifiers, all verbs, `http.request`/`http.request_to_file` refused with `network_denied` without a profile |
| [`14-system-time-and-random/`](14-system-time-and-random/main.scs) | `system` information and identifiers, `time` parsing/formatting/monotonic/sleep, `random` byte and integer invariants, conversions |
| [`15-effects/`](15-effects/main.scs) | literal path read and `process.request` program, with the exact `check --effects` manifest compared in [`effects.txt`](15-effects/effects.txt) |
| [`16-policy/`](16-policy/main.scs) | `--profile policy.json` with a Landlock/seccomp policy: allowed workspace read, denied outside read, denied environment-variable read and process launch, with its exact [`effects.txt`](16-policy/effects.txt) |

## Feature matrix

| Scripts namespace or capability | Sample |
| --- | --- |
| `assert`, `io`, `integer`, `float`, `to_float`, `to_integer` | [`01-basics`](01-basics/main.scs) |
| `result<T,E>`, `option<T>` | [`02-functions-and-errors`](02-functions-and-errors/main.scs) |
| records, enums, `from_json` | [`03-records-and-enums`](03-records-and-enums/main.scs) |
| `list<T>` (and specializations), `map<K,V>`, `range` | [`04-collections`](04-collections/main.scs) |
| modules | [`05-modules`](05-modules/main.scs) |
| `string`, `path`, `encoding` | [`06-strings-paths-encoding`](06-strings-paths-encoding/main.scs) |
| `json`, `json_value`, `csv`, `bytes` | [`07-json-csv-and-bytes`](07-json-csv-and-bytes/main.scs) |
| `filesystem`, `file_lock`, `temporary_directory` | [`08-files-and-streaming`](08-files-and-streaming/main.scs) |
| `process`, `run_request`, `process_result`, `pipeline_result` | [`09-processes-and-pipelines`](09-processes-and-pipelines/main.scs) |
| `cli`, `cli_arguments`, `environment` | [`10-cli-and-environment`](10-cli-and-environment/main.scs) |
| `parallel` | [`11-parallel`](11-parallel/main.scs) |
| `crypto`, `secret` | [`12-crypto-and-secrets`](12-crypto-and-secrets/main.scs) |
| `http`, `http_request` | [`13-http`](13-http/main.scs) |
| `system`, `time`, `random` | [`14-system-time-and-random`](14-system-time-and-random/main.scs) |
| `check --effects` capability manifest | [`15-effects`](15-effects/main.scs) |
| `run --profile` capability policy | [`16-policy`](16-policy/main.scs) |

Intentionally not called by samples: the secret-source readers
(`environment.get_secret`, `filesystem.read_secret_file`,
`io.read_standard_input_secret`), interactive standard input, successful HTTP
traffic, `process.exit_with_code`/`process.exit_with_message`, ownership
changes that need root, and SLH-DSA key generation (kept out to stay under one
second). `scripts describe --format json` lists the complete surface. The
verifier runs `16-policy` with its `policy.json`; every other sample runs
without a profile.
