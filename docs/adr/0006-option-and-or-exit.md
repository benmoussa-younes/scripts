# ADR 0006 — optional values and the `or exit` form

Status: **accepted** (2026-12-07, owner decision: the ADR decides; this ADR
accepts the narrow form below)
Scope: `option<T>`, `some`/`none`, `or exit(code)`, record/JSON fields, the
checker and `describe`.

## Context

`result<T, error>` is the only absence channel today. Its failure side is the
closed `error` type, and the standard library uses the kinds `not_found`,
`missing_index` and `missing_key` for a value that is absent. That model is
right for an operation that can fail with a typed error.

It cannot express one ordinary case: **a record field that may be absent**. A
record decoded from JSON requires every declared field
(`RecordJson.TryDecodeRecord` returns `invalid_format` for a missing one). A
sentinel (`""`, `0`, a special enum tag) conflates absent with a real value; a
`result` field forces a dummy error and a nested `match` in every consumer. The
same gap appears in a user function whose ordinary answer is "a value or
nothing" and whose caller should not invent an error kind.

The second problem is ceremony. A top-level script that wants "use this value,
or stop" writes:

```scs
let content = match filesystem.read_file(path) {
    ok(text) => text
    error(failure) => process.exit_with_message(1, "{failure.kind}: {failure.message}")
}
```

`?` propagates to a caller, `value_or` supplies a default, and `ignore_error`
drops a `result<unit, E>` silently. There is no linear terminal form.

The duplicate-surface audit (2026-12-07) warned that a second absence channel is
bloat unless the ADR names a task that cannot be written cleanly. The optional
record field is that task. The audit's cheaper proposal — a documented
`not_found` kind — does not reach a record field: the decoder still has to fail
the whole record or invent a sentinel.

## Decision

### D1. `option<T>` is a built-in generic type, separate from `result`

`option<T>` is `some(value)` or `none`. `none` carries no error, no subject and
no message. The `result<T, error>` type and the closed `error` set are
unchanged. This is a narrow second channel:

- `result<T, error>`: an operation failed with a typed error;
- `option<T>`: a value is normally absent.

The standard library does not migrate an existing `result` API and does not add
a twin (`find_first_option`, `get_value_option`, …) in 0.6.0. A future card may
add a twin only with a deprecation plan; the `not_found`/`missing_*` kinds stay
the result API's answer.

### D2. Constructors and patterns

- Expressions: `some(value)` and the nullary `none`.
- Patterns: `some(name)` or `some(_)`, and the nullary `none`.
- `some` and `none` become reserved identifiers (like `ok` and `error`); a
  script that used them as names must rename them. The change is listed in
  `CHANGELOG.md`.
- A `match` over `option<T>` is exhaustive with `some(_)` and `none`; a
  wildcard or a binding arm also covers it. `none` is not a binding.
- `some`/`none` are not module-qualified and have no user-defined overloads.

### D3. `?` on an option

`?` on `option<T>` is allowed only in a function whose declared return type is
`option<U>` with the same element type; it returns `none` to that caller. In a
`result`-returning function, at top level, or in a lambda it is a type error
(`?` on a result keeps its existing rules). This keeps propagation non-silent:
the caller receives `none` and must handle it.

### D4. `or exit(code)` is the only empty-match sugar

The form is:

```scs
let value = fallible() or exit(1)
let value = fallible() or exit(1, "the configuration is incomplete")
```

- On `result<T, error>` and on `option<T>` it is an expression of type `T`.
- On `error(failure)` it writes one line to standard error in the same form as
  `process.exit_with_message` (`kind : subject : message`, or `kind : message`
  when the subject is empty) and exits with `code`.
- On `none` it writes `none` (or the supplied message) and exits with `code`.
- On a successful `ok`/`some` it yields the payload; the value keeps its
  ownership and aliasing rules.
- The code must be an `integer`; the runtime accepts 1..255, because a failure
  message cannot announce success. A non-fallible operand is
  `SCRIPTS-TYPE-0077`.
- `or` remains the short-circuit boolean operator everywhere else. The parser
  recognises the contextual `or exit (` form in the `or` position; no other
  `exit` name is introduced. A top-level or nested expression may use it; it is
  terminal, so a lambda may use it even though `?` is forbidden there.
- There is no `or return` and no `ignore`. `or return` would duplicate `?`, and
  in a `unit` function it could silently drop the failure; `ignore` is already
  the unit-only `ignore_error`, which this ADR does not extend.
- `or exit` prints; it never continues on the failure path. This is the
  no-silent-discard rule.

### D5. JSON and record fields

- `json.encode(some(v))` renders `v`; `json.encode(none)` renders `null`.
- A record field typed `option<T>` is optional in `from_json`: an absent
  property or `null` decodes to `none`, a present value to `some(converted)`.
  Every non-option field remains required.
- A top-level `return` of an `option` uses the same rendering; `--json-out`
  writes the value or `null`.
- `none` cannot be encoded as a value of a non-option type; the record decoder
  still rejects `null` for a non-option field.
- `json.decode` returns the opaque `json_value`; it does not construct options.

### D6. Checker and `describe`

- An option binding that is never read is an error, like an unread result
  (`SCRIPTS-TYPE-0049`/`0070` are generalised to fallible values); `_`/`_name`
  option bindings are rejected unless read.
- `none` without an expected type is `SCRIPTS-TYPE-0029` (undetermined type);
  annotate the binding, the return type or the record field.
- `scripts describe` reports the `option` type and the `some`/`none`
  constructors; the schema stays 1. The grammar text names the new patterns and
  the `or exit` form.
- The standard library gains three methods on `option<T>`: `is_some()`,
  `is_none()` and `value_or(default_value)`. There is no `value_or_fail`; use
  `or exit` or `match`.

## Task that cannot be written cleanly today

A configuration record with an optional field:

```scs
record Configuration {
    name: string,
    timeout_seconds: option<integer>
}

function read_configuration(text: string) -> result<Configuration, error> {
    return Configuration.from_json(text)?
}
```

Today `from_json` fails the whole record when `timeout_seconds` is absent; the
only alternatives are a sentinel (`0` means "unset"?) or a `result` field with
a dummy error. With `option`, absence is a value and the consumer chooses
`or exit`, `match` or `value_or`.

## Consequences

- Two absence channels, but with a stated boundary and no library twins.
- `some`/`none` are reserved; scripts using them as names must rename them in a
  minor release (listed in the changelog).
- The option value is a normal value: structural equality, deep copy, list/map
  storage and `json.encode` work; a function cannot be stored in an option
  field because the JSON/record rules already reject function fields.
- `or exit` is a terminal expression, not a function; `describe` exposes it in
  the grammar and the language reference, not as a standard-library entry.
- The audit gains a new section for the absence model and the terminal form; the
  existing `ignore_error` warning remains.

## Alternatives considered

- **`result<T, error>` with a new `not_found` kind**: rejected for record fields
  (the decoder still fails the record) and because the closed set already has
  `not_found`.
- **A sentinel value**: rejected; it silently conflates absence with data.
- **`or return`**: rejected; it is `?` under another name and can hide a
  failure in a `unit` function.
- **`ignore`**: rejected; it is the existing `ignore_error` hazard.
- **A `.or_exit(code)` method**: readable, but the owner chose the operator form;
  a method would also need special handling in statement position.
- **`Option.some`/`Option.none` qualification**: rejected; the language's
  `ok`/`error` are unqualified and the shorter form is the house style.

## Acceptance

- Corpus: `some`/`none` construction and patterns; exhaustive and unreachable
  arms; `none` with and without an expected type; `?` on an option in an
  option-returning function and its type errors in a result function, at top
  level and in a lambda; `or exit` success and failure for both result and
  option; a non-fallible operand; an unread option binding.
- Record/JSON: absent, `null` and present optional fields; a non-option field
  with `null` still fails; `json.encode` of `some`/`none`; `--json-out`.
- `describe`: the `option` type, the three methods, the grammar and the
  `or exit` form; the catalogue count and the type list test are updated.
- Gate and the focused suites are green; the change is reviewed fresh.
