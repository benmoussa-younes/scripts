# ADR 0009 — automatic decompression

Status: **accepted** (2026-12-07, owner decision: on by default with gzip,
deflate and br; per-request switch)
Scope: `network.decompression`, `http_request.decompression`,
`http_request.without_decompression`, the `Accept-Encoding` header and the
response body bound.

## Context

The 0.6.0 client sent `AutomaticDecompression = None` and returned compressed
bytes unchanged. A real HTTPS client normally negotiates compression, but the
bound must stay on the **decompressed** body or a small gzip bomb becomes a
memory exhaustion path. The client must also own `Accept-Encoding` while it
decodes; a script-set value could name an encoding the client does not decode.

The probe `/tmp/opencode/decompression-probe` and the BCL
`DecompressionHandler` show two facts that shape the design: the handler
removes `Content-Encoding` and `Content-Length` after it wraps the stream, and
it decodes only the **last** `Content-Encoding` token. A stacked value such as
`gzip, br` therefore leaves a `Content-Encoding` header behind (or fails in the
decoder); the client must reject it explicitly rather than treat the result as
decoded.

## Decisions

### D1. The policy chooses the codings, default all three

`network.decompression` is absent or `true` for `gzip`, `deflate` and `br`;
`false` disables decoding. An object `{ "enabled": true, "encodings":
["gzip", "br"] }` selects a subset; `enabled: false` is off, an unknown
encoding is refused, and an enabled policy with an empty list is refused. The
schema stays 1.

### D2. One request can opt out

`http_request` gains `decompression` (boolean, default `true`). `http.new_request`
sets it to `true`; every copy method preserves it; `without_decompression()`
returns a copy with `false`. The effective switch is the policy **and** the
request: a policy that disables decoding makes every request raw.

### D3. The client owns Accept-Encoding while it decodes

With decoding active, `SocketsHttpHandler.AutomaticDecompression` is set from
the policy subset and the handler sends the negotiated list. A script-set
`Accept-Encoding` is `invalid_request` while decoding is on. With decoding off
the handler is `None`, the script may set the header, and the raw bytes and
original headers are returned.

### D4. The decompressed body is the only bound

`ReadBoundedAsync` counts the decoded stream against `body_limit_bytes`; the
compressed `Content-Length` is not the bound when decoding is active (the
handler has already removed it). A gzip or Brotli bomb stops at the bound
instead of growing in memory. After decoding, the response map has no
`Content-Encoding` and no `Content-Length`; the body those headers described
no longer exists. `without_decompression()` keeps both.

### D5. Stacked and unknown encodings are response_failed

After `SendAsync`, if decoding is active and
`response.Content.Headers.ContentEncoding` is non-empty, the client returns
`response_failed` before reading the body. This covers a stacked value (the
handler decoded only the last token and left the rest), an encoding outside the
policy subset, and an unknown token. The client never returns raw bytes
labelled as decoded. The audit records the existing `response_failed` kind;
no header value enters the audit.

## Consequences

- An existing policy is unchanged: absent `network.decompression` now decodes,
  which is the documented 0.6.0 behavior change; a policy that needs raw bytes
  sets `false`.
- `HEAD`, 204 and 304 keep their empty-body behavior.
- The request record gains one boolean field and one copy method; the
  catalogue, `describe` and the corpus counts move with it.

## Tests

`HttpDecompressionEndToEndTests`: gzip, deflate and Brotli round-trips with the
two headers removed; a gzip bomb and a Brotli bomb against a 1 MiB bound;
policy-off and `without_decompression()` raw bytes; script `Accept-Encoding`
refused while on and allowed while off; a single-encoding subset; an encoding
outside the subset; stacked and unknown encodings; `HEAD` and 204 empty bodies.
`ScriptsPolicyTests` covers the policy shape, bounds, defaults and the
inherited-policy transport; `ExplainTemplateTests`, `DescribeDocumentTests`
and the describe corpus pin the new method and field.
