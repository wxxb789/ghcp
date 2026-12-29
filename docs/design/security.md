# Security

## Token storage

All OS-specific behavior below is implemented behind `Platform/` interfaces (`IAppDataLocation`,
`ICredentialProtector`, `IOwnerOnlyFileStore`, `IM365TokenBroker`), one implementation per OS (two ordered M365
backends on Windows, D16), selected at startup.

| Item | Location | Protection |
|---|---|---|
| App dir | Linux: `$XDG_DATA_HOME/ghcp` else `~/.local/share/ghcp` (empty or relative `XDG_DATA_HOME` ignored); macOS: `~/Library/Application Support/ghcp`; Windows: `%LOCALAPPDATA%\ghcp`; override `GHCP_HOME` (must be absolute, else exit 2) | Unix: created `0700`; Windows: protected DACL (current user + `SYSTEM`, inheritance disabled) |
| `credentials.json` (GitHub OAuth tokens per account) | app dir | Same JSON schema and value encoding as ghc-proxy: `accounts[*].githubToken` is the **canonical Base64 of the UTF-8 token**. The reader enforces the same rules as ghc-proxy's `decodeToken`: Base64 alphabet, non-empty, no surrounding whitespace, re-encoding round-trips. Unix: file `0600`, temp file + fsync + rename (a `dpapi:v1:` value fails naming the account). Windows (delta D9): the value is `"dpapi:v1:" + Base64(DPAPI-CurrentUser(ASCII canonical Base64 bytes))` with a protected DACL (current user + `SYSTEM`, no inheritance); the reader also accepts a plain canonical Base64 value, and the next write protects every account |
| `config.json` | app dir | same schema as ghc-proxy; atomic, `0600`; no secrets |
| Account journal (`account-management-transaction.json`) | app dir | atomic, `0600`/protected DACL; created exclusively if absent, recovered at `start` before `config.json`; a live or unknown owner is refused and an invalid journal fails closed with managed files and journal untouched (Goal 0013b) |
| Copilot tokens (short-lived) | memory only | refreshed before expiry and on 401 |
| M365 gateway tokens | memory only, from the in-process WAM backends (D15-D17) | never persisted, logged or returned by any route; see "M365 broker" below |
| `msalruntime.dll` fetched by backend A (Windows) | `<app dir>/native/msalruntime/<version>/<rid>/` | not secret, integrity-critical: owner = current user, protected DACL (user + SYSTEM, no inheritance); path walk, hash and Authenticode re-verified on held handles at every load |

ghcp never reads or writes ghc-proxy's directory (`~/.local/share/ghc-proxy` on every OS) except in
`ghcp import-ghc-proxy`. The import:

1. Copies `config.json`.
2. For each `accounts[*].githubToken` in `credentials.json`, decodes ghc-proxy's canonical Base64 with
   the same validation (an invalid value aborts the import and names the account; nothing is
   written).
3. Re-encodes each value through `ICredentialProtector`: Base64 on Unix, which is byte-identical to
   the source, and DPAPI envelope on Windows.
4. Leaves the source untouched.

On load, ghcp warns naming the path and the actual problem and repairs a wider-than-owner mode, a
Windows protected DACL, or missing owner mode bits on Unix. `ghcp debug` reports paths and token
*presence*, never values.

## M365 broker (D15, D16, D17)

- The token comes from the first ready backend in `M365BrokerChain`. The default is B (WinRT
  `WebAuthenticationCoreManager`), with A (the `msalruntime` C API) only when B fails. Both run
  in-process, so there is no child process, stdout pipe or helper path, and no `GHC_MSC_AUTH_EXE` or
  `--msc-auth-exe` hijack surface. `M365BrokerCredential` holds the token in memory per credential
  identity until 5 minutes before expiry, for both backends. Every native call has a deadline (30 s, or
  120 s for sign-in). On expiry it is cancelled and abandoned, so a hung WAM call cannot hold the single
  flight (slice-map.md "Deadlines").
- Caches: neither backend persists a token, and the only token cache is the slice's in-memory one. A
  uses `msalruntime` directly with no persistence hooks (`msalruntime` keeps broker state in WAM). The
  refresh token stays in Windows' TokenBroker, owned and protected by the OS, as for the Copilot app. No
  M365 credential file is written, no DPAPI envelope is needed, and
  `%LOCALAPPDATA%\Microsoft\TokenBroker` is never read.
- Logging and PII: A calls `MSALRUNTIME_SetIsPiiEnabled(0)` and never `RegisterLogCallback`. B logs no
  `WebTokenResponse` property. Failures surface only as a failure class, a backend name, a numeric code
  (msalruntime status/error code/tag, or the WAM provider error) and a bounded, token-masked cause. The
  msalruntime error `context` string is never logged (it may contain account data). Usernames appear
  in `ghcp m365 accounts` and the dashboard account picker (ghc-proxy parity), never in logs.
  `ghcp m365 login` opens the desktop WAM UI and, like `ghcp m365 token`, prints only the serving
  backend, token length and expiry. `--show-token` does not apply to M365 tokens.
- ghcp never changes `PATH`. At startup `Platform/Windows` sets
  `SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32 | LOAD_LIBRARY_SEARCH_USER_DIRS)`, so
  `msalruntime`'s own bare-name `LoadLibrary*` calls and imports never search the exe directory, the CWD
  or `PATH`. A test asserts that `PATH` is unchanged after `MSALRUNTIME_Startup`.
- **License position: ghcp ships zero non-MIT code.** No `Microsoft.Identity.Client*` package is
  referenced (`dependency-guard`), and no Microsoft-licensed managed or native code is compiled into,
  embedded in, or released alongside ghcp. Backend A's `LibraryImport` declarations are ghcp's own
  code, transcribed from Microsoft's MIT-licensed `MSALRuntime*.h` headers. Those ship in Microsoft's
  `pymsalruntime` PyPI sdists (`License: MIT`; evidence "Provenance"). The DLL's export table is used to
  confirm names only. Nothing is derived from the Microsoft-licensed `Microsoft.Identity.Client.NativeInterop`
  managed assembly. An earlier spike decoded its P/Invoke metadata. That decode is discarded as a
  source: every declaration was re-checked against the headers, which give the same signatures, the
  same `RESPONSE_STATUS` values (the headers define 0-21), and the same completion shape. The few differences
  (`int32_t` index and flag, `bool_t` = `int`) now follow the headers. The MIT notice travels with the
  transcription: a header comment in `MsalRuntimeNative.cs` and an entry in `THIRD_PARTY_NOTICES.md`,
  which every release archive includes. `msalruntime.dll` reaches a machine only when that user's
  ghcp downloads the `Microsoft.Identity.Client.NativeInterop` package from nuget.org, where Microsoft
  publishes it, under Microsoft's terms between Microsoft and that user. Only the DLL is extracted, and
  ghcp never redistributes it. Before the first download, `ghcp m365 install` and the fallback install
  emit one line through the `IM365TokenBroker.InstallAsync(Action<string>? notice, CancellationToken)`
  hook: `m365 install` writes it to stderr; a background install logs it once via `[LoggerMessage]`.
  The callback runs synchronously exactly once, before the first download request is sent, and never
  when no download happens: the package id and version, that the DLL is Microsoft software under the
  license at `https://www.nuget.org/packages/Microsoft.Identity.Client.NativeInterop/<v>/License`, and
  that it is fetched from nuget.org. Because the package has `requireLicenseAcceptance=false`, ghcp
  records this notice and asks for no acceptance step.
- **Native code supply (backend A)** (aot-and-dependencies.md "M365 broker backends"):
  - The pinned whole-nupkg SHA-256 and the file SHA-256 must match.
  - `WinVerifyTrust` must pass, plus the signer policy: Microsoft Corporation leaf, Code Signing EKU,
    chain to Microsoft Root Certificate Authority 2011.
  - Cache dir: owner = current user, protected DACL (current user + SYSTEM, inheritance removed). A
    pre-existing `native` dir owned by another principal is refused, never adopted, and a wrong DACL on
    a user-owned dir is repaired. Descriptors are read in binary form and SIDs compared by value rather
    than through SDDL text aliases; new cache directories are created with the protected owner
    descriptor (owner = current user), never an elevated administrator's `BUILTIN\Administrators`
    default. Known limitation (owner decision 2026-12-18): `Domain Admins` (`S-1-5-21-*-512`) is not
    trusted; an ancestor granting it dangerous rights is refused, naming its SID.
  - TOCTOU, at every load:
    - Walk every path component from the volume root and refuse any reparse point (junction, symlink,
      mount point), and check owners.
    - Hold the directories and the file (`FileShare.Read`, no delete share), verify the file through its
      handle (pinned length first, then SHA-256, then Authenticode), then
      `LoadLibraryExW(absolutePath, 0, LOAD_LIBRARY_SEARCH_SYSTEM32)` (`0x800` only, through the
      function table): a sibling DLL dropped into the cache directory can never satisfy one of the
      image's static imports.
    - Compare the loaded module's file id with the held handle.
    - What this blocks: the held handle blocks write, rename and delete of the file and of its ancestors
      (review r1 verified this on NTFS). It does not block re-pointing a reparse point. The walk
      refuses reparse points, and the owner rule stops another principal from creating one in the tree.
  - The `[LibraryImport]` resolver throws `DllNotFoundException` until a verified load exists, so a
    `msalruntime.dll` elsewhere on PATH can never be mapped (spike C).
  - Downloads follow `UpstreamProxyMode` and `extraCaCertsPath` (Goal 0004c) and never disable TLS validation.
    Offline, A reports `Unavailable`. Revocation lookups use the system proxy (CryptoAPI). An
    unreachable revocation server when verifying a new download is accepted with a warning through
    the install notice (CLI stderr or the background install log), because the file hash is pinned.
    Reusing an installed file, including a peer installer's winning file, uses cache-only verification
    without revocation. The temporary-file sweep leaves live installers' files alone, even between
    opens.
  - Any verification or self-check failure deletes the file (or refuses it) and records the cause. The
    DLL is never loaded unverified.
- **ABI risk (backend A).** The `msalruntime` C API is undocumented, and a signature mismatch corrupts
  memory instead of failing cleanly. Exposure is contained as follows:
  - Under the default order, A runs only when B has failed (with `["msal","winrt"]` it runs first).
  - The pinned hashes mean ghcp only ever loads the exact build its signatures were checked and tested
    against. The headers' last public sdist is 0.15.0a1; the pinned DLL is 0.20.7.
  - `MsalRuntimeSelfCheck` resolves every bound export before `Startup` and marks A unavailable on any
    miss.
  - A version bump is a separate, re-spiked PR.
- Backend B loads only OS components (`combase.dll`, the WAM runtime classes) and downloads nothing.
- Interactive sign-in (WAM account picker) happens only on an explicit dashboard sign-in action
  (ghc-proxy parity) or an explicit `ghcp m365 login` (ghcp-only, Goal 0019), never on a request path.
  `ghcp m365 token` prints only the serving backend, token length and expiry.

## Token origins

Legacy single-account mode precedence: `--github-token/-g` > `GHCP_GITHUB_TOKEN` > credentials file.
`GH_TOKEN` is **not** read by the binary, because developers commonly export it for the `gh` CLI,
and a `gho_` token would silently replace the device-flow credential. Only the P2 container image maps
`GH_TOKEN` to `--github-token`, as ghc-proxy's `entrypoint.sh` does. When `accountRouting` is
configured, a non-whitespace `--github-token` or `GHCP_GITHUB_TOKEN` fails startup (exit 1) because
neither is bound to a named account; empty/whitespace values count as absent. Routed mode reads each
routed target's named credential from `credentials.json`, applies `--account-type/-a` to every target,
never prints routed tokens even with `--show-token`, and derives that credential's GitHub URLs and
account type from its `gheDomain` (Goal 0013b); config `gheDomain` is ignored in routed mode.
Legacy mode is credential-first: a stored credential's `gheDomain` (including absent, meaning public
GitHub) wins over config `gheDomain`; config is used only when no credential exists. A process-wide
`--ghe-domain`/`--ghe` flag overrides or clears it for the run, and with a non-whitespace token override
config `gheDomain` applies before the flag. `githubBaseUrl`/`githubApiBaseUrl` overrides win over derived
GHE URLs. Every legacy unnamed device-flow persistence (`auth` without `--account`, `start`'s origin and
stored-domain-change re-auth, `check-usage`'s origin) writes the credential `gheDomain` and updates
`config.json` `gheDomain` through `ConfigFileStore` with `failOnReadError=false`: it creates `{}` when
the file is absent (with the field when a domain is effective, plain `{}` otherwise), removes the key
when no domain is effective, and on a malformed config warns `Could not read existing config.json:
<reason>. Starting fresh.` after the reader's `Failed to parse config.json: <reason>. Using defaults.`
and replaces the file.

## Logs and observability

- No token, `Authorization` header, cookie, prompt, message content, tool arguments, request or
  response body is logged or stored in the request activity store. This is enforced by
  `LoggerMessage` templates with typed non-secret parameters and by `secret-log-guard`.
- Request activity (Goal 0016a) is metadata-only: a bounded active map and 256-entry newest-first ring
  hold correlation/internal ids, caller id, selected account name (routed mode only), method
  allowlist (`OTHER` fallback), classifier endpoint (dynamic Responses ids collapsed,
  `/dashboard*` excluded), status, state, duration, requested/effective model allowlist and
  transform trace, selected strategy, ghcp-only tier path, normalized effect counters (dynamic IDs
  grammar-allowlisted to length <= 128 and capped at 256 distinct process-lifetime keys with a fixed
  `lossy_dynamic_effects_capped` overflow bucket) and one
  allowlisted error summary (`Unhandled proxy error`, `Upstream timeout`, `Request validation failed`,
  `Unknown endpoint`, bounded `(Upstream )?HTTP nnn (category)`). No raw URL, query, header, body,
  token, prompt, message, tool argument or raw upstream error enters the store or its projections.
- Console access/recovery logs (Goal 0016a) use the reference line formats with caller/account
  sanitizers (`_` replacement, 128/64 caps), model traces from the completed activity record, 5xx
  error / 4xx warn / verbose-only debug levels, and structured recovery summaries with routine
  cooldown/grant-with-zero-wait/retry suppressed; no token, prompt, body or raw error text is logged.
  `x-request-id` preserves a caller value or generates a UUID v4 and is written in `OnStarting`, so
  it wins over any upstream diagnostic `x-request-id` on every routed response (errors and local 500
  included); 421 hostname refusals keep their reference headers only.
- `--show-token` (parity) prints tokens to the console at fetch/refresh, only when explicitly
  passed and never to the structured request log. It is documented as unsafe for shared terminals.
- Upstream error bodies are sanitized (length cap, token patterns masked) before reaching the
  dashboard.
- `--dump-failed-payloads` / `-D` / `DUMP_FAILED_PAYLOADS` (opt-in; 0021a) writes only the shaped upstream
  request body actually sent (`UpstreamAttempt.Body`; not the raw pre-shaping client body) as
  `payload` plus `{timestamp, error:{status, message}}` for a native-wire `/responses` upstream
  **400**. Files go to owner-only `<app dir>/dumps/400-<ts>.json` (directory `0700`, file `0600`
  on Unix; owner-only ACL on Windows) through `IOwnerOnlyFileStore`, never contain headers, and
  the directory is pruned to the newest 20 matching files (`MAX_DUMPS = 20`). Dump failures never
  alter the client response. Logs never include tokens, prompts or payload contents. The dump itself
  contains the shaped request and can include prompt text; review it before sharing.
- `debug` and `selfcheck` (0021a) never print tokens, ciphertext or payloads: `debug` reports only
  `tokenExists` and a bounded sanitized `credentialError`; `selfcheck`'s M365 probe verifies an
  installed msalruntime with pinned length/SHA-256 + Authenticode read-only (no load, no download,
  no token), and the dashboard integrity probe reports resource paths only.

## Network exposure

- Default bind `127.0.0.1:4141`. Binding a non-loopback address requires `--host` and prints a
  warning that every client on that network can spend the user's Copilot quota. An M365 target never
  serves a non-loopback peer (403), and an M365-only process never binds non-loopback.
- `/token` and `/usage` are loopback-peer only (403 `invalid_request_error`), whatever the bind
  address.
- Dashboard (`/dashboard*`), with the access and header policy from ghc-proxy
  `src/routes/dashboard/route.ts`:
  - Access: loopback peer, loopback request hostname, `Sec-Fetch-Site` in {`same-origin`, `none`,
    absent}, and `Origin` (if present) equal to the request origin.
  - Mutations (`POST`/`PUT`/`PATCH`/`DELETE` on `/dashboard/api/*`): any `Content-Type` that is
    sent must be `application/json`. Routes that parse a JSON body (`accounts`,
    `accounts/bootstrap`, `accounts/default`, `m365/{account,endpoint,hostname,register,sign-in}`)
    also *require* it. Bodyless mutations (`refresh`, `m365/probe`, `DELETE accounts/:name`) are
    accepted without a `Content-Type`.
  - Every response on a registered dashboard route carries the base headers, including guard
    rejections:
    `Cache-Control: no-store`, `Cross-Origin-Resource-Policy: same-origin`,
    `Referrer-Policy: no-referrer`, `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`.
  - The two HTML responses (the shell and the 503 "Dashboard not built" page) also carry the CSP:
    `default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self';
    img-src 'self' data:; base-uri 'none'; frame-ancestors 'none'; form-action 'none';
    object-src 'none'`. The fixed assets, their 503 JSON errors and the API responses carry no CSP.
  - The shell HTML is served as identity and carries `Vary: Accept-Encoding`. The three built asset
    routes set `Vary: Accept-Encoding` and choose Brotli, then gzip, then identity. A coding with `q=0` is not accepted;
    `Content-Encoding` is present only for Brotli and gzip. There is no `ETag` or `Last-Modified`.
  - UI assets contain no secrets. They are built without runtime credentials or process
    configuration, and are served only through the same loopback guard as the shell.
- M365 target gates: path allowlist (Messages family, Responses create, `/`, `/health`, `/models`,
  `/dashboard*`). `/token`, `/usage` and Responses resources are refused.
- Goal 0019b implements the M365 gates and bind: `M365TargetGate` refuses non-loopback peers (403),
  disallowed paths (400) and an unavailable target's inference paths (503 after one single-flight
  reacquire), using the path's error dialect; an M365-only process ignores a non-loopback `--host`
  and binds `127.0.0.1` with the exact warning. The M365 credential keeps tokens in memory only,
  `M365TargetState` stores no token, and bounded causes redact Bearer/JWT values (never logged or
  persisted); no M365 token is written to `config.json` or credentials and `--show-token` does not
  apply to it.
- Goal 0019c adds `/dashboard/api/m365*` under the same `DashboardAccessGuard`/CORS/base headers:
  probe, sign-in and the register/account/hostname/endpoint mutations use the strict payload
  schemas and exact 400/409/502 errors; projections and logs expose no token value, and
  `servingBackend`/`installState` are read without token acquisition. `config.json` `m365.*`
  updates preserve unknown sub-keys and other top-level lexemes, validate merged known fields
  before writing, and leave the file unchanged on any validation or read failure.
- Goal 0020 adds the M365 dashboard panel; its only product change is a test-only seam. `Ghcp.csproj` removes the
  seam sources from compilation unless `-p:GhcpE2eSeams=true` (passed by `build.fsx ui-e2e` alone) or the
  configuration is `Debug` (so the host scan still owns and audits them); no preprocessor directive exists, and the
  seam types (`E2eM365TokenBroker`, `E2eM365CatalogHandler`) and their registration hooks are absent from release,
  tier-1, tier-2 and release.yml publishes. When the seam is compiled and `GHCP_E2E_M365_FAKE=1` is set, the
  platform broker chain is replaced with deterministic fakes and the three built-in M365 gateway GETs are answered
  locally; every other request passes through, and the switch is read through `IPlatformEnvironment`. The panel
  renders identity, model ids and token expiry only, never a token, and a rejected endpoint keeps the server
  message locally.
- Hostname routing rejects unknown or invalid `Host` values with 421 before any route, guard, body read
  or upstream work, which also defeats DNS rebinding. Only the request `Host` authority participates:
  `X-Forwarded-Host`, `Forwarded`, `X-Original-Host` and `X-Host` are ignored. The selection input is
  the WHATWG `URL.hostname` serialization (port dropped, ASCII lowercased, one trailing dot preserved
  on DNS names, IPv6 brackets kept, IPv4 numeric host forms canonicalized to a dotted quad before the
  `127.0.0.1` alias check); the 421 message quotes that canonical hostname as JSON.
- CORS allows loopback origins only and never credentials; operator routes are outside the policy.
- Goal 0016a enforces CORS in `LoopbackCors`: protected paths (`/dashboard`, `/dashboard/*`, `/token`,
  `/usage`, one trailing slash normalized) get no CORS header and no preflight; public routes always
  send `Vary: Origin`, grant only parseable loopback hostname origins (`localhost`, `*.localhost`,
  loopback IP literals; `0.0.0.0` and `null` rejected) without credentials, and answer `OPTIONS` with
  204, fallback/echo allow headers and `Access-Control-Max-Age: 600`. The policy applies only to
  origin-form targets whose path starts with `/`; empty/non-origin-form targets, including
  asterisk-form `OPTIONS *`, fall through to routing's 404 `not_found_error` without CORS headers.
  Registered `/dashboard/api/*`
  monitor routes run `DashboardAccessGuard`: loopback peer (missing rejected), loopback request host,
  `Sec-Fetch-Site` same-origin/none/absent, and exact `Origin` equality; every dashboard
  success/error/guard response carries the five base headers (`Cache-Control: no-store`,
  `Cross-Origin-Resource-Policy: same-origin`, `Referrer-Policy: no-referrer`,
  `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`). Preflights and dashboard routes are
  excluded from the activity ring and console log. Goal 0016b adds the mutation Content-Type rule:
  any `POST`/`PUT`/`PATCH`/`DELETE` on `/dashboard/api/*` that sends a `Content-Type` must use
  `application/json`; `accounts`, `accounts/bootstrap` and `accounts/default` also require it, while
  bodyless mutations (`refresh`, `m365/probe`, `DELETE accounts/:name`) may omit it. All dashboard
  API mutations (account add/remove/default, bootstrap) are serialized behind one registry queue and
  resolved inside the registry/journal transaction before a response is sent; failures roll the
  journal back, and a failed in-journal publish republishes the last committed runtime table (no
  `disableAccountRouting` branch is ported). Strict account API bodies accept only the contract keys:
  `accounts` requires `accountName` + `hostname` and optional trimmed `gheDomain`, `accounts/default`
  requires `accountName`, `accounts/bootstrap` requires `hostname`; unknown or duplicate keys are
  rejected. Credential create-only writes preserve other accounts, active selection and unknown
  fields and leave the file unchanged on conflict, empty token or reserved `m365`; remove deletes the
  entry, selects the first remaining code-unit-sorted account when the active one is removed, and
  deletes the file when the last entry goes. Account responses never contain GitHub tokens, Copilot
  tokens, prompts, device codes or controller/session internals; device-auth sessions expose only
  `{id,state,accountName,hostname,authorization,message?}`, are capped at 32 pending, reject reserved
  `m365` names, and shutdown cancels pending controllers and rejects new begins with 503
  `Account management is shutting down.`. Goal 0016c's `POST /dashboard/api/refresh` is a bodyless
  guarded mutation (omitted `Content-Type` allowed, present non-JSON rejected, JSON accepted) that
  refreshes metadata under the guard/base headers, reports per-source `ok`/`stale`/`unavailable`
  statuses without tokens or raw errors, and is excluded from activity/console logging; the
  checked-in `contract/dashboard/*.schema.json` snapshots are generated wire schemas with no
  runtime secrets.
- Kestrel's default 30,000,000-byte request body limit is raised to 33,554,432 (32 MiB) for all JSON
  routes (including Decisions and System One); multipart image edits get 64 MiB through the per-request
  feature, and handlers additionally use explicit bounded reads with `413 invalid_request_error`
  "Request body too large." before dispatch (`RequestLimits`, Goal 0014a). Host tests prove the
  handler-level checks only; header limits stay Kestrel's defaults. Decisions and System One validation
  errors carry only bounded field paths/messages, normalized upstream errors cap the body at 64 KiB,
  messages at 500 characters and details at 20, and neither route logs request bodies, prompts, models or
  responses (Goal 0014b).

## Upstream proxy and overrides

**Env proxy switch.** There is one switch, `UpstreamProxyMode` = `Off` (default) | `Environment`.
It is set by `--proxy-env` (ghc-proxy flag) or `GHCP_USE_ENV_PROXY=1`, the ghcp counterpart of
Node's `NODE_USE_ENV_PROXY`. With `Environment`, the upstream `SocketsHttpHandler` uses
`UseProxy = true` with per-URL `proxy-from-env` semantics: lowercase variables take precedence,
the scheme-specific proxy takes precedence over `ALL_PROXY`, and `NO_PROXY` can bypass either.
An unparsable proxy value or unsupported scheme fails startup naming the variable, not its value;
there is no direct fallback. `http` and `https` select HTTP proxying; `socks5` and `socks` select SOCKS5.
With `Off`, `UseProxy = false` and proxy env vars are ignored.

The override options below are also ghcp-only `config.json` keys of the same name (except
`runtimeStatsEndpoint`). Where a source is supported, precedence is CLI > env > file > default.

| Option (env) | Default | Accepted values |
|---|---|---|
| `githubApiBaseUrl` (`GHCP_GITHUB_API_BASE_URL`) | `https://api.github.com` (or GHE `https://api.<domain>`) | `https` URL, or `http` on a loopback address |
| `githubBaseUrl` (`GHCP_GITHUB_BASE_URL`) | `https://github.com` (or GHE) | same rule; used for device-flow endpoints |
| `editorVersionUrl` (`GHCP_EDITOR_VERSION_URL`) | ghc-proxy's PKGBUILD URL | `https` URL or `http` to a loopback host; `off` disables the remote lookup. An invalid CLI/env value exits 2 naming the variable; an invalid file value warns and keeps the default key-by-key like other resilient keys. Query is allowed (AUR `PKGBUILD?h=`), user info and fragments are not, and no message echoes the value |
| `editorVersionLocalProbe` | `true` | JSON boolean (local `code --version` + VS Code `package.json` candidates); a package.json value with a non-printable-ASCII character is skipped, never sent as a header |
| `extraCaCertsPath` (`GHCP_EXTRA_CA_CERTS`) | none | Absolute path to a readable regular PEM file, at most 1 MiB. Adds trust anchors for upstream origins without replacing system roots or disabling validation. `start` and `auth` exit 1 on a bad bundle, naming the key or variable. `NODE_EXTRA_CA_CERTS` is not read. |
| `runtimeStatsEndpoint` (`--runtime-stats`) | off | when on, loopback-only `GET /_ghcp/runtime-stats` (performance.md M4) |

`githubApiBaseUrl` and `githubBaseUrl` carry the GitHub token and device codes, so they are not resilient keys.
They must be absolute `https` URLs or `http` URLs to loopback hosts, with no user info, query or fragment.
A non-string JSON value or a string that fails these checks is rejected when reading `config.json`: exit 1,
naming the file key. An invalid CLI or env value exits 2, naming the flag or variable. Errors never echo user
info, and invalid values never fall back to another source or to the default host.

All overrides are logged at startup with `--verbose`. A URL is printed from an allowlist of components, never
from its original text: scheme, `***@` for any user info, the IDN host (bracketed for IPv6), a non-default
port, the path, and `?<redacted>` or `#<redacted>` for a query or fragment. Only an absolute `http`/`https`
URL is shown at all: a relative value, a file or UNC path, an opaque scheme (`urn:`, `news:`, `mailto:`) or a
value that does not parse is printed as `<redacted>` with its source, never echoed even partially. No string
scan can locate a credential outside a hierarchical authority, so the dump fails closed. M365 endpoints
keep ghc-proxy's Microsoft-host allowlist (authenticated SSRF defense). Tests never reach the
internet: every base URL in HostTests and smoke points at the mock. Goal 0002b enforces this in-process (`tests/Ghcp.TestEgress`) and
with the offline `egress-deny` CI job. The single carve-out is the `[Explicit]` canary suite
`tests/Ghcp.TestEgress.Canary`: a TCP SYN to TEST-NET-1 `192.0.2.1:9` (RFC 5737, never routed) with a
500 ms timeout, used to prove that the guard fires. Its reverse-DNS case runs only inside the
offline job.

## Responses emulator state (Goal 0015)

When `responsesOfficialEmulator` is on, each `AccountRuntime` owns one memory-only emulator state
store (no disk, database or cross-runtime sharing). Six bounded maps hold response JSON,
conversation heads, input items, conversations, tombstones and the sweep deadline, capped at
10,000 entries in total, with a lazy 60 s sweep (`TimeProvider`) and a default 4 h TTL
(`responsesOfficialEmulatorTtlSeconds`). Response and input-item bodies stay in bounded process
memory only: they are never logged, never persisted, and never served across accounts. No tokens
or credentials are stored. The existing rate-limit and manual-approval guards apply to the local
resource routes; every resource miss is answered locally without upstream dispatch. Removing a
dashboard-added account disposes its emulator state after the removal commits, clearing entries and
stopping its sweep timer; remaining runtimes are disposed at application stop.

## Repository hygiene

No secrets in the repo. The `secrets` check (gitleaks) is required in CI, fixtures use obviously fake
tokens (`ghu_FAKE...`), and workflows reference no secrets except `GITHUB_TOKEN` for release.
