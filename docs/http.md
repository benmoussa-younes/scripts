# HTTP client

`http` is a typed HTTPS client (HTTP/1.1 over TLS). It reaches the network only
under a capability policy that names the host and port; without a profile every
call returns `error(network_denied)` and no socket is opened. Only `https://`
URLs are accepted: a plain `http://` URL is `invalid_url` before any socket.
There is no `curl`, no shell and no raw-socket API in the language.

## Surface

```scs
let header = http.header("authorization", crypto.secret_from_bytes("example".to_bytes()))
let request = http.new_request("POST", "https://api.example.com/items")
    .with_header(header)
    .with_body("{\"name\":\"example\"}".to_bytes())
    .with_timeout(10000)

match http.request(request) {
    ok(response) => {
        io.write_standard_output_line("{response.status}")
        io.write_standard_output_line(response.body.to_string()?)
        io.write_standard_output_line(response.url)
    }
    error(failure) => io.write_standard_output_line(failure.kind)
}
```

- `http.new_request(method, url) -> http_request` builds the record:
  `method`, `url`, `headers`, `body` (`bytes`), `timeout_milliseconds` and
  `decompression` (default `true`). `http_request.with_header`, `with_headers`,
  `with_body`, `with_timeout` and `without_decompression` return a copy; the
  receiver is unchanged.
- `http.header(name, secret) -> http_header` builds a header whose value is a
  `secret`. The value cannot be interpolated, printed, JSON-encoded or audited;
  a released secret makes the request `invalid_request`.
- `http.request(request) -> result<http_response, error>`,
  `http.get(url)`, `http.post(url, body)`, `http.put(url, body)`,
  `http.patch(url, body)`, `http.delete(url)`, `http.head(url)` and
  `http.options(url)` send the request. The convenience forms use the named
  method and no `Content-Type`; use `http.request` with a header when the
  server needs one. `TRACE` and other methods use `http.new_request`;
  `CONNECT` is `invalid_request`.
- The client owns the request framing and the `Host` header; a script cannot
  set `Host`, `Content-Length`, `Transfer-Encoding`, `Connection`,
  `Proxy-Connection`, `Upgrade` or `Expect`. A header value may contain
  printable ASCII and horizontal tabs; any other character is
  `invalid_request`.
- `http_response` carries `status` (`integer`), `headers`
  (`map<string, string>`; repeated fields are joined with `, `), `url` (the
  final URL after redirects, without userinfo or fragment) and `body`
  (`bytes`).

## The network policy

A run without a profile has no network. With `--profile`, the policy's
`network` object is the boundary:

```json
{
  "schema_version": 1,
  "network": {
    "allow": [{ "host": "api.example.com", "port": 443 }],
    "tls": { "minimum_version": "1.2" },
    "timeouts": { "connect_ms": 5000, "total_ms": 30000 },
    "body_limit_bytes": 8388608,
    "redirects": { "maximum": 5, "cross_host": false },
    "cookies": { "maximum": 128, "maximum_bytes": 65536 },
    "decompression": true
  }
}
```

- `allow` entries are exact host/port pairs; a missing `allow` list or `false`
  means no network, and `true` or `null` is refused.
- Every DNS name is resolved **once at policy load** and pinned. A name that
  resolves to loopback, link-local (including the metadata address), RFC1918,
  carrier-grade NAT, unique-local, documentation, multicast or an unspecified
  address refuses the run; an explicit IP literal is the documented waiver.
  A name that resolves to nothing refuses the run too.
- TLS verification is always on. `tls.minimum_version` is `"1.2"` (default,
  which also permits 1.3) or `"1.3"`; there is no insecure switch.
- `timeouts` bound the connect and the whole request; a positive
  `http_request.timeout_milliseconds` is capped by the policy total.
- `body_limit_bytes` bounds the response (default 8 MiB); the request body is
  capped at 1 MiB.
- `redirects.maximum` bounds the chain (0 to 100, default 5). A redirect is
  followed only if its host and port are allowlisted; an HTTPS request is
  never redirected to HTTP; a host change is refused unless `cross_host` is
  `true`, and a header carrying a `secret` is dropped on a host, port or
  scheme change. A body-preserving redirect (307/308, or a non-POST 301/302)
  with a body that changes origin is `redirect_refused`; a body-dropping
  redirect also drops its content headers.
- There is no proxy: `network.proxy` is refused, and `HTTP_PROXY` and
  `HTTPS_PROXY` are ignored.
- Certificate revocation is offline only. `tls.revocation` is `"none"` (the
  default) or `"offline"`; `tls.crl` lists signed CRL files (PEM or DER,
  inside the read roots, at most 16 MiB) and `tls.revocation_required` makes
  a missing, expired or wrongly signed CRL a failure (soft fail by default).
  The leaf and each intermediate are checked against the CRL of their issuer;
  the root is the trust anchor. A revoked certificate is `tls_failed` and the
  request is not sent. There is no OCSP and no online fetch: a CRL is a policy
  input, not a second network path. `tls.crl` and `revocation_required`
  require `tls.revocation: "offline"`, otherwise the policy is refused.
- The trust store is explicit. With `network` enabled, the system store is
  read from `/etc/ssl/certs` and `/etc/ssl/openssl.cnf`. A custom CA is named
  by `SSL_CERT_FILE` or `SSL_CERT_DIR`; the policy must list the variable in
  `environment.allow` and the CA path in `filesystem.read`. A policy that does
  not allow the variable clears it after policy load and before the first
  handshake, so the launcher environment cannot inject a trust anchor.

## Cookies

The jar is off by default. `network.cookies` is an object with `maximum` (the
total cookie count, 1 to 1024, default 128) and `maximum_bytes` (the total
stored name, value and path bytes, 1024 to 1048576, default 65536). The jar is
memory only and lives for one run; a `process.run_script` child starts empty
and never persists cookies to disk.

- Scope is the exact scheme, host and port. A cookie set by
  `https://127.0.0.1:18443` is never sent to another port or host, even when
  both are allowlisted. Cookies are host-only: a `Domain` attribute that names
  another host is rejected and a matching one never widens the scope.
- Every `Set-Cookie` response field is parsed: name, value, `Path` (default
  `/`), `Expires`, `Max-Age`, `Secure`, `HttpOnly`, `SameSite` and `Domain`.
  `__Host-` requires `Secure`, `Path=/` and no `Domain`; `__Secure-` requires
  `Secure`; `SameSite=None` requires `Secure`. `HttpOnly` is kept in the jar
  but has no script-facing API; it does not change sending. A malformed field
  is ignored, not a request failure.
- An explicit `Path` matches per RFC 6265; an absent `Path` defaults to `/`
  (the documented deviation), so a cookie set under `/deep` without a `Path`
  is also sent to `/other`. `Max-Age=0` or an expiry in the past deletes the
  cookie; a session cookie lives until the process exits. The jar evicts the
  least recently used cookie when the count or byte bound is reached.
- The client builds one `Cookie` header from the jar for the current origin and
  path. A script-supplied `Cookie` header is `invalid_request` when the jar is
  on; it is allowed when the jar is off. The two are never merged.
- On a redirect, same-origin cookies follow the path rules; a host, port or
  scheme change never carries the source origin's cookies. `cross_host: true`
  does not change that.
- The audit records host, port, method, status and the error kind; never a
  cookie name or value. The response map still carries the server's
  `Set-Cookie` fields.

## Decoding

`network.decompression` is on by default with `gzip`, `deflate` and `br`. The
client sends the negotiated `Accept-Encoding` list and decodes the response;
`false` disables decoding, and an object `{ "enabled": true, "encodings":
["gzip", "br"] }` selects a subset. `enabled: false` is off and an unknown
encoding is refused at policy load. A script-set `Accept-Encoding` is
`invalid_request` while decoding is on; it is allowed when decoding is off and
the raw bytes are returned with their original headers.

`http_request.without_decompression()` turns decoding off for one request, even
when the policy enables it; the response body is the raw bytes and keeps
`Content-Encoding` and `Content-Length`. A decoded response carries neither
header: the body those headers described no longer exists.

Only the decompressed body is bounded: when decoding is active the compressed
`Content-Length` is ignored and `ReadBoundedAsync` counts the decoded stream
against `body_limit_bytes`. A gzip or Brotli bomb therefore stops at the bound
instead of growing in memory. A stacked or unknown `Content-Encoding` (for
example `gzip, br` or `zstd`) is `response_failed`; the client never returns
raw bytes labelled as decoded.

## Errors

The nine `error.kind` values are `network_denied`, `dns_failed`, `tls_failed`,
`timeout`, `redirect_refused`, `body_too_large`, `invalid_url`,
`invalid_request` and `response_failed`. A non-2xx status is **not** an error:
the response is `ok` and `status` carries the code, including 4xx and 5xx. The
client consumes 100 and 103 interim responses, returns 101 as a response, and
returns 204 and 304 with an empty body. A 3xx without a `Location` is returned
as `ok`; 301, 302, 303, 307 and 308 with a `Location` are the redirects.

## Audit

Each HTTP decision appends one JSONL event with `host`, `port`, `method`,
`status` and the error kind when the decision failed. The URL, its query and
its headers never enter the audit file. See [`policy.md`](policy.md).

## Limits of this release

No proxy, no HTTP/2, no `CONNECT` tunnel and no re-resolution of a pinned
name. Revocation is offline CRL only; OCSP and online fetching are not
available. A long-running script keeps the addresses resolved when its policy
loaded.
