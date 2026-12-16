# Security

## Token storage

All OS-specific behavior below is implemented behind `Platform/` interfaces (`IAppDataLocation`,
`ICredentialProtector`, `IOwnerOnlyFileStore`, `IM365TokenBroker`), one implementation per OS, selected at startup.

| Item | Location | Protection |
|---|---|---|
| App dir | Linux: `$XDG_DATA_HOME/ghcp` else `~/.local/share/ghcp`; macOS: `~/Library/Application Support/ghcp`; Windows: `%LOCALAPPDATA%\ghcp`; override `GHCP_HOME` | Unix: created `0700`; Windows: per-user profile ACL |
| `credentials.json` (GitHub OAuth tokens per account) | app dir | Same JSON schema and value encoding as ghc-proxy: `accounts[*].githubToken` is the **canonical Base64 of the UTF-8 token**. The reader enforces the same rules as ghc-proxy's `decodeToken`: Base64 alphabet, non-empty, no surrounding whitespace, re-encoding round-trips. Unix: file `0600`, temp file + fsync + rename. Windows (delta D9): the value is `"dpapi:v1:" + Base64(DPAPI-CurrentUser(Base64 token bytes))`; the reader unwraps DPAPI, then applies the same canonical-Base64 decode |
| `config.json` | app dir | same schema as ghc-proxy; atomic, `0600`; no secrets |
| Account journal | app dir | atomic, `0600` |
| Copilot tokens (short-lived) | memory only | refreshed before expiry and on 401 |
| M365 gateway tokens | memory only, from the in-process WAM broker (D15) | never persisted, logged or returned by any route; see "M365 broker" below |
| Extracted `msalruntime.dll` (Windows) | `<app dir>/native/<sha256-16>/` | not secret; owner-only, SHA-256 checked against the embedded copy at every start (aot-and-dependencies.md) |

ghcp never reads or writes ghc-proxy's directory (`~/.local/share/ghc-proxy` on every OS) except in
`ghcp import-ghc-proxy`. The import:

1. Copies `config.json`.
2. For each `accounts[*].githubToken` in `credentials.json`, decodes ghc-proxy's canonical Base64 with
   the same validation (an invalid value aborts the import and names the account; nothing is
   written).
3. Re-encodes each value through `ICredentialProtector`: Base64 on Unix, which is byte-identical to
   the source, and DPAPI envelope on Windows.
4. Leaves the source untouched.

On load, ghcp warns about, and on Unix repairs, wider-than-owner permissions. `ghcp debug` reports
paths and token *presence*, never values.

## M365 broker (D15)

- The token comes from `IM365TokenBroker` (MSAL.NET + WAM, in-process). `M365BrokerCredential` holds
  it in memory per credential identity until 5 minutes before expiry. There is no child process,
  stdout pipe or helper path, so the helper-hijack surface of `--msc-auth-exe` / `GHC_MSC_AUTH_EXE`
  is gone.
- What MSAL caches: ghcp registers no token-cache serialization callbacks, so MSAL's cache is
  in-memory only and dies with the process. Under the broker it stays empty (the spike logged
  `cache partitions found: 0`), and the refresh token lives in Windows' TokenBroker store, owned and
  protected by the OS, as for the Copilot app itself. ghcp writes no credential file for M365,
  needs no DPAPI envelope, and never reads `%LOCALAPPDATA%\Microsoft\TokenBroker`.
- Logging: no MSAL logging callback is registered (`WithLogging` is not called), and PII logging is
  never enabled. Failures surface only as a broker error class, the `MsalException.ErrorCode` and a
  bounded, token-masked cause on the target (`unavailable`), dashboard and `--verbose` log.
  `--show-token` does not apply to M365 tokens.
- Native code: `msalruntime` is bound only by absolute path to the hash-checked extracted copy, never
  through the DLL search order (a foreign `msalruntime.dll` on PATH was observed in the spike).
- Interactive sign-in (WAM account picker) happens only on an explicit dashboard sign-in action
  (ghc-proxy parity), never on a request path.

## Token origins

Precedence: `--github-token/-g` > `GHCP_GITHUB_TOKEN` > credentials file. `GH_TOKEN` is **not** read
by the binary, because developers commonly export it for the `gh` CLI, and a `gho_` token would
silently replace the device-flow credential. Only the P2 container image maps `GH_TOKEN` to
`--github-token`, as ghc-proxy's `entrypoint.sh` does. `--github-token` is rejected when
`accountRouting` is configured (ghc-proxy rule).

## Logs and observability

- No token, `Authorization` header, cookie, prompt, message content, tool arguments, request or
  response body is logged or stored in the request activity store. This is enforced by
  `LoggerMessage` templates with typed non-secret parameters and by `secret-log-guard`.
- `--show-token` (parity) prints tokens to the console at fetch/refresh, only when explicitly
  passed and never to the structured request log. It is documented as unsafe for shared terminals.
- Upstream error bodies are sanitized (length cap, token patterns masked) before reaching the
  dashboard.
- `--dump-failed-payloads` / `DUMP_FAILED_PAYLOADS` (parity) writes only the request payload, status
  and error message of a `/responses` upstream **400**. Files go to `<app dir>/dumps/<status>-<ts>.json`
  with mode `0600` and never contain headers. The directory is pruned to the newest 20 files
  (`MAX_DUMPS = 20`).

## Network exposure

- Default bind `127.0.0.1:4141`. Binding a non-loopback address requires `--host` and prints a
  warning that every client on that network can spend the user's Copilot quota. An M365 target never
  serves a non-loopback peer (403), and an M365-only process never binds non-loopback.
- `/token` and `/usage` are loopback-peer only (403 `invalid_request_error`), whatever the bind
  address.
- Dashboard (`/dashboard*`), exactly as ghc-proxy `src/routes/dashboard/route.ts`:
  - Access: loopback peer, loopback request hostname, `Sec-Fetch-Site` in {`same-origin`, `none`,
    absent}, and `Origin` (if present) equal to the request origin.
  - Mutations (`POST`/`PUT`/`PATCH`/`DELETE` on `/dashboard/api/*`): any `Content-Type` that is
    sent must be `application/json`. Routes that parse a JSON body (`accounts`,
    `accounts/bootstrap`, `accounts/default`, `m365/{account,endpoint,hostname,register,sign-in}`)
    also *require* it. Bodyless mutations (`refresh`, `m365/probe`, `DELETE accounts/:name`) are
    accepted without a `Content-Type`.
  - Every dashboard response (HTML, assets, API, errors) carries the base headers:
    `Cache-Control: no-store`, `Cross-Origin-Resource-Policy: same-origin`,
    `Referrer-Policy: no-referrer`, `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`.
  - The two HTML responses (the shell and the 503 "Dashboard not built" page) also carry the CSP:
    `default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self';
    img-src 'self' data:; base-uri 'none'; frame-ancestors 'none'; form-action 'none';
    object-src 'none'`. Assets and API responses carry no CSP (ghc-proxy `route.ts`).
  - No ETag or conditional caching (`no-store` makes it moot). Precompressed variants are still
    chosen by `Accept-Encoding`.
- M365 target gates: path allowlist (Messages family, Responses create, `/`, `/health`, `/models`,
  `/dashboard*`). `/token`, `/usage` and Responses resources are refused.
- Hostname routing rejects unknown `Host` values with 421 before any upstream work, which also
  defeats DNS rebinding. `X-Forwarded-Host` is ignored.
- CORS allows loopback origins only and never credentials; operator routes are outside the policy.
- Kestrel enforces request body size caps (JSON 32 MB, multipart images 64 MB) and header limits.

## Upstream proxy and overrides

**Env proxy switch.** There is one switch, `UpstreamProxyMode` = `Off` (default) | `Environment`.
It is set by `--proxy-env` (ghc-proxy flag) or `GHCP_USE_ENV_PROXY=1`, the ghcp counterpart of
Node's `NODE_USE_ENV_PROXY`. With `Environment`, the upstream `SocketsHttpHandler` uses
`UseProxy = true` with the environment proxy (`HTTP_PROXY`/`HTTPS_PROXY`/`NO_PROXY`, per URL).
With `Off`, `UseProxy = false` and proxy env vars are ignored, as ghc-proxy ignores them without
`--proxy-env`.

| Option (env) | Default | Accepted values |
|---|---|---|
| `githubApiBaseUrl` (`GHCP_GITHUB_API_BASE_URL`) | `https://api.github.com` (or GHE `https://api.<domain>`) | `https` URL, or `http` on a loopback address |
| `githubBaseUrl` (`GHCP_GITHUB_BASE_URL`) | `https://github.com` (or GHE) | same rule; used for device-flow endpoints |
| `editorVersionUrl` (`GHCP_EDITOR_VERSION_URL`) | ghc-proxy's PKGBUILD URL | same rule; `off` disables the remote lookup |
| `editorVersionLocalProbe` | `on` | `on`/`off` (local `code --version` + VS Code `package.json` candidates) |
| `extraCaCertsPath` (`GHCP_EXTRA_CA_CERTS`) | none | PEM bundle added to the upstream trust store (never disables validation) |
| `runtimeStatsEndpoint` (`--runtime-stats`) | off | when on, loopback-only `GET /_ghcp/runtime-stats` (performance.md M4) |

All overrides are logged (values only, never secrets) at startup with `--verbose`. M365 endpoints
keep ghc-proxy's Microsoft-host allowlist (authenticated SSRF defense). Tests never reach the
internet: every base URL in HostTests and smoke points at the mock.

## Repository hygiene

No secrets in the repo. The `secrets` check (gitleaks) is required in CI, fixtures use obviously fake
tokens (`ghu_FAKE...`), and workflows reference no secrets except `GITHUB_TOKEN` for release.
