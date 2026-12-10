# ADR 0008 — origin-scoped cookie jar

Status: **accepted** (2026-12-07, owner decision: off by default; exact
scheme/host/port; bounded memory-only jar; default path aligned to RFC 6265 on
2026-12-08). Amended by ADR 0011: `process.run_script` is removed; a `.scs`
child is the script target.
Scope: `network.cookies`, the `CookieJar`, the `Cookie` request header and the
HTTP audit redaction.

## Context

The 0.6.0 client sent no cookies and accepted a script-set `Cookie` header.
A real HTTPS client needs session state for an allowlisted service, but a
browser-style jar is a cross-origin data path: a cookie must never follow a
redirect to another host, port or scheme, and a script must not be able to
read the jar or smuggle a second `Cookie` header beside it. The policy is the
only place that can enable the state, and the run is the only lifetime.

## Decisions

### D1. The jar is off by default and the policy bounds it

`network.cookies` is absent or `false` for the current behavior. An object
`{ "maximum": 128, "maximum_bytes": 65536 }` enables the jar. `maximum` is the
total cookie count (1 to 1024); `maximum_bytes` is the total stored byte count
(1024 to 1048576). `true`, an unknown key or an out-of-range value refuses the
policy with `SCRIPTS-RUNTIME-0023`; the policy schema stays 1. The byte count is
the UTF-8 length of the name, the value and the path: those are the strings
the jar stores per cookie.

### D2. Scope is the exact origin and cookies are host-only

A cookie belongs to the scheme, host and port that set it. A cookie set by
`https://127.0.0.1:18443` is never sent to another port, host or scheme, even
when the policy allows both. `Domain` never widens the scope: a value that
names another host is rejected; a matching value changes nothing. `__Host-`
requires `Secure`, `Path=/` and no `Domain`; `__Secure-` requires `Secure`;
`SameSite=None` without `Secure` is rejected. `HttpOnly` is parsed and kept but
the script cannot see the jar, so it does not change sending.

### D3. Parsing follows RFC 6265, including its default path

Every `Set-Cookie` field is parsed: name, value, `Path`, `Expires`, `Max-Age`,
`Secure`, `HttpOnly`, `SameSite` and `Domain`. An absent or non-absolute
`Path` takes the RFC 6265 §5.1.4 default path (the request path up to its
rightmost slash; `/` for a path with at most one slash), not `/`. A malformed
field is ignored, never a request failure. Path matching is RFC 6265 §5.1.4.
`Max-Age` wins over `Expires`; `Max-Age=0` or a past `Expires` deletes the
cookie; a session cookie lives until the process exits. The jar is memory only
and is never written to disk.

### D4. The jar is bounded LRU

The jar evicts the least recently used cookie when the total count or the
total byte bound would be exceeded. A cookie that alone exceeds
`maximum_bytes` is ignored rather than evicting the whole jar. Sending a
cookie updates its recency. The bounds are constants of the policy, so the
memory use of one run is bounded before the first request.

### D5. The client owns the Cookie header and the audit stays redacted

The client builds one `Cookie` header from the jar for the current origin and
path. A script-set `Cookie` header is `invalid_request` while the jar is on;
it remains allowed when the jar is off. The two are never merged. On a
redirect, the target origin sees only its own cookies; a host, port or scheme
change never carries the source origin's cookies, even with
`cross_host: true`. The audit records host, port, method, status and error
kind only: never a cookie name or a value. The response map still carries the
server's `Set-Cookie` fields; that is the server's data, not an audit record.

## Consequences

- An existing policy is unchanged: no `network.cookies` means no jar and the
  old script `Cookie` behavior.
- A `process.run_script` child starts with an empty jar. The inherited policy
  carries the bounds, so the child can use cookies, but state never crosses a
  process boundary and never reaches disk.
- A cookie set on a redirect response is stored before the next hop; a cookie
  set by the source origin is not sent to the target origin.

## Tests

`HttpCookieEndToEndTests`: two hosts and two ports, a same-host path redirect,
a cross-host redirect with `cross_host: true`, attribute and prefix
acceptance/rejection, count and byte eviction, expiry and a malformed field,
script `Cookie` refused with the jar on and allowed with it off, and the audit
redaction. `ScriptsPolicyTests` covers the policy shape, bounds and the
inherited-policy transport.
