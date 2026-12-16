# 0004c - Upstream trust anchors and SOCKS5 environment proxy

Status: Ready
Prerequisite: 0004. Split out of [0004](0004-config-catalog-operator-routes.md) by the pre-agreed cut line
(operator decision 2026-12-16) when 0004 neared its run limit: the authoring order is 0004 first, then this.

## Why

Goal 0004 owns the config pipeline, the model catalog, the operator routes, the http/https environment proxy,
the banner and the drain. Two self-contained clauses move here whole, with their proof rows, so neither 0004
nor the goals that depend on them are thinned:

- **Upstream trust** (`extraCaCertsPath`, `GHCP_EXTRA_CA_CERTS`) for every named upstream client. 0004b's
  editor client needs the same trust seam, so 0004b's prerequisite is 0004 **and** 0004c for its
  editor-client trust clause and rows; 0004b's other rows need only 0004. 0019a's `nuget` download client is
  also a consumer of the trust seam, so 0019a's prerequisite is 0019, 0004 **and** 0004c.
- **SOCKS5** proxy support for `UpstreamProxyMode=Environment`. 0004 ships `http`/`https` proxies and fails
  startup, naming the variable, for every other scheme (including `socks5://` and `socks://`); this goal
  replaces that refusal for SOCKS5.

## Scope

### Upstream trust (`extraCaCertsPath`; all upstream TLS, reused by 0004b and 0019a)

- The PEM bundle at `GHCP_EXTRA_CA_CERTS` > `extraCaCertsPath` adds trust anchors for every named upstream client
  (GitHub, Copilot). The system roots stay trusted, and validation is never disabled: a chain that fails for
  any reason other than an untrusted root still fails.
- 0004 already registers `extraCaCertsPath` as a pending key (owner 0004c) and warns when the key or
  `GHCP_EXTRA_CA_CERTS` is present. This goal marks it applied and adds its precedence row: env
  `GHCP_EXTRA_CA_CERTS` > `config.json` `extraCaCertsPath`; no CLI flag; default none. It is ghcp-only
  (security.md). The 0004 consumer model applies: present but invalid is an ordinary invalid field warning with
  the 0004 rules, except that a missing or unreadable path, or a file with no certificate, exits 1 naming the
  key or variable and is never ignored.

### SOCKS5 environment proxy (`UpstreamProxyMode=Environment`)

- Schemes follow undici's `ProxyAgent` under Node (`proxy-agent.js:110-147`), using .NET's native proxy
  support:
  - `http` and `https` are HTTP proxies (landed in 0004);
  - `socks5` and `socks` are SOCKS5;
  - proxy user info becomes credentials: `Basic` proxy authorization for HTTP, user and password for SOCKS5.
- Delta `proxy-env-strict` keeps covering only the genuine differences: an unparsable value, or a scheme other
  than `http`, `https`, `socks5` or `socks`, fails startup naming the variable (never its user info);
  ghc-proxy silently connects direct. `socks5`/`socks` behave like undici's SOCKS5 agent.

### Mock and harness

- `mock --connect-proxy <p>` gains SOCKS5 support: the stub accepts a RFC 1928 greeting and the no-auth or
  username/password authentication method, records `{method:"SOCKS5", authority, proxyAuthorization}` (or the
  decoded username/password) in the same proxy log, relays bytes only to loopback authorities, and refuses any
  other authority. The HTTP `CONNECT` and absolute-form behavior from 0004 stays unchanged.
- The SOCKS proof row drives a real loopback SOCKS5 handshake through this stub (Kestrel on port 0).

### Proof rows (moved from 0004, not thinned)

| Area | Proof tests (inputs) | Mutation each must catch |
|---|---|---|
| Trust | a temp CA and a leaf for `127.0.0.1` on loopback Kestrel: with `GHCP_EXTRA_CA_CERTS`, the exchange and catalog succeed; without it, exit 1 with a TLS error; a leaf from a second CA is still refused; a file-key path, a missing path and a PEM without a certificate exit 1 naming the key | validation disabled; custom roots replacing the chain policy for every error; missing path ignored |
| SOCKS | `socks5://` and `socks://` select SOCKS5 (unit-asserted on the built proxy); `socks4://h:1` exits 1 naming the variable with no user info printed; SOCKS5 user info becomes user and password; a real loopback SOCKS5 handshake through the stub | SOCKS refused; scheme ignored; credentials lost |

## Done when

1. `dotnet fsi build.fsx gate` exits 0 on the implementation host; PR CI green on all three tier-1 jobs.
2. `naming-guard`, `slice-deps-guard`, `platform-guard`, `loc-guard` and `secret-log-guard` report 0 findings;
   zero IL2xxx/IL3xxx warnings; no new package.
3. Every proof row above exists, passes, drives product code, and fails under its mutation; the inputs listed
   are minimums.
4. Evidence: `docs/evidence/0004c-upstream-trust-socks-proxy.md` with the observed red test per mutation, a
   key-to-test table, and the dated probes for the trust store and SOCKS5 behavior.
5. Trust and SOCKS tests use real loopback sockets (Kestrel on port 0); no test leaves loopback.

## Out of scope

- Everything Goal 0004 shipped: config pipeline, catalog, operator routes, http/https env proxy, banner, drain.
- An authenticated corporate SOCKS5 proxy as an external manual check only, never in CI.
