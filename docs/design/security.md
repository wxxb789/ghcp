# Security

## Token storage

All OS-specific behavior below is implemented behind `Platform/` interfaces (`IAppDataLocation`,
`ICredentialProtector`, `IOwnerOnlyFileStore`), one implementation per OS, selected at startup.

| Item | Location | Protection |
|---|---|---|
| App dir | Linux: `$XDG_DATA_HOME/ghcp` else `~/.local/share/ghcp`; macOS: `~/Library/Application Support/ghcp`; Windows: `%LOCALAPPDATA%\ghcp`; override `GHCP_HOME` | Unix: created `0700`; Windows: per-user profile ACL |
| `credentials.json` (GitHub OAuth tokens per account) | app dir | same JSON schema as ghc-proxy; Unix: plaintext values, file `0600`, temp file + fsync + rename; Windows: each token value wrapped in a DPAPI CurrentUser envelope (`"dpapi:v1:<base64>"`, a ghcp-only value encoding) |
| `config.json` | app dir | same schema as ghc-proxy; atomic, `0600`; no secrets |
| Account journal | app dir | atomic, `0600` |
| Copilot tokens (short-lived) | memory only | refreshed before expiry and on 401 |
| M365 tokens | memory only, from the broker helper | never persisted by ghcp |

ghcp never reads or writes ghc-proxy's directory (`~/.local/share/ghc-proxy` on every OS) except in
`ghcp import-ghc-proxy`, which copies `config.json` and `credentials.json` into the ghcp app dir
(wrapping token values on Windows) and leaves the source untouched. On load, ghcp warns about, and on
Unix repairs, wider-than-owner permissions. `ghcp debug` reports paths and token *presence*, never
values.

## Token origins

Precedence: `--github-token/-g` > `GHCP_GITHUB_TOKEN` > credentials file. `GH_TOKEN` is **not**
read by the binary (developers commonly export it for the `gh` CLI, and a `gho_` token would
silently replace the device-flow credential); only the P2 container image maps `GH_TOKEN` to
`--github-token`, as ghc-proxy's `entrypoint.sh` does. `--github-token` is rejected when
`accountRouting` is configured (ghc-proxy rule).

## Logs and observability

- No token, `Authorization` header, cookie, prompt, message content, tool arguments, request or
  response body is logged or stored in the request activity store. Enforced by `LoggerMessage`
  templates with typed non-secret parameters and `secret-log-guard`.
- `--show-token` (parity) prints tokens to the console at fetch/refresh only when explicitly
  passed, never to the structured request log; documented as unsafe for shared terminals.
- Upstream error bodies are sanitized (length cap, token patterns masked) before reaching the
  dashboard; raw bodies are written only by `--dump-failed-payloads` to a `0600` file in the app
  dir, with the `Authorization` header excluded.

## Network exposure

- Default bind `127.0.0.1:4141`. Binding a non-loopback address requires `--host` and prints a
  warning that every client on that network can spend the user's Copilot quota. An M365 target
  never serves a non-loopback peer (403) and an M365-only process never binds non-loopback.
- `/token`, `/usage`, `/dashboard*` are loopback-peer only regardless of bind address; the
  dashboard also checks request hostname is loopback, `Sec-Fetch-Site` in {`same-origin`, `none`,
  absent}, `Origin` equals request origin, JSON content type on mutations (CSRF defense), and sends
  ghc-proxy's CSP (`default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self';
  img-src 'self' data:; base-uri 'none'; frame-ancestors 'none'`).
- M365 target gates: path allowlist (Messages family, Responses create, `/`, `/health`, `/models`,
  `/dashboard*`); `/token`, `/usage` and Responses resources refused.
- Hostname routing rejects unknown `Host` values with `421` before any upstream work, which also
  defeats DNS rebinding; `X-Forwarded-Host` is ignored.
- CORS allows loopback origins only, never credentials; operator routes are outside the policy.
- Request body size caps (JSON 32 MB, multipart images 64 MB) and header limits via Kestrel.

## Overrides for tests and benchmarks

| Option (env) | Default | Accepted values |
|---|---|---|
| `githubApiBaseUrl` (`GHCP_GITHUB_API_BASE_URL`) | `https://api.github.com` (or GHE `https://api.<domain>`) | `https` URL, or `http` on a loopback address |
| `githubBaseUrl` (`GHCP_GITHUB_BASE_URL`) | `https://github.com` (or GHE) | same rule; used for device-flow endpoints |
| `editorVersionUrl` (`GHCP_EDITOR_VERSION_URL`) | ghc-proxy's PKGBUILD URL | same rule; `off` disables the remote lookup |
| `editorVersionLocalProbe` | `on` | `on`/`off` (local `code --version` probe) |
| `extraCaCertsPath` (`GHCP_EXTRA_CA_CERTS`) | none | PEM bundle added to the upstream trust store (never disables validation) |

All overrides are logged (value, not secrets) at startup with `--verbose`. M365 endpoints keep
ghc-proxy's Microsoft-host allowlist (authenticated SSRF defense). Tests never reach the internet:
every base URL in HostTests and smoke points at the mock.

## Repository hygiene

No secrets in the repo: `secrets` check (gitleaks) required in CI; fixtures use obviously fake
tokens (`ghu_FAKE...`); workflows reference no secrets except `GITHUB_TOKEN` for release.
