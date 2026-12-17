# 0004 - Config pipeline, model catalog, operator routes, env proxy, upstream trust, banner and drain

Status: Ready (implemented on the feat/0004 branch; done on merge with PR CI green)
Prerequisite: 0003 accepted. This branch is stacked on the Goal 0003 branch and is rebased onto `main` after 0003
merges.

Expected rebase conflicts:
- `IPlatformEnvironment.IsInteractiveTerminal` becomes abstract, so every fake environment added here implements it.
- The owner-only repair warning gets the new "missing owner" wording, which the `config.json` repair assertions must
  use.
- `StartCommand.cs` (non-interactive message; `TryValidateSettings` and `RunAsync` are rewritten here).
- The parity-matrix delta table: keep both sides' rows, including the 0019 split's edit of `m365-in-process`.

Design: [canonical-ir section 2](../docs/design/canonical-ir.md) (config 3 + 1), [aot-and-dependencies](../docs/design/aot-and-dependencies.md)
("Configuration binding", "Options validation", ".NET practices"), [security](../docs/design/security.md) ("Network exposure",
"Upstream proxy and overrides"), [slice-map](../docs/design/slice-map.md); decisions 8, 14 and D11 in [design.md](../docs/design.md)

Parity rows:
- the `config.json` pipeline (reader), env vars (`MODEL_FALLBACK_CLAUDE_*`, proxy env), `GET /`, `GET /health`;
- `GET /models` root+v1, `GET /token`, `GET /usage`, the model catalog;
- `start --verbose/-v`, the startup banner, graceful drain;
- `start --proxy-env` / `GHCP_USE_ENV_PROXY=1` (`UpstreamProxyMode`); `extraCaCertsPath` moved to
  [0004c](0004c-upstream-trust-socks-proxy.md).

Reference: ghc-proxy v0.12.6, `a2ace26`. **Node is the baseline runtime** for every runtime-dependent behavior: under
Bun, `initProxyFromEnv` returns early (`src/cli/proxy.ts:6-7`), and Bun's `fetch` reads the proxy env whatever
`--proxy-env` says. Files:
- config: `src/lib/config.ts`, `src/lib/m365-endpoints.ts:36-49`, `src/lib/account-routing.ts:29-99`;
- catalog: `src/state/model-cache.ts`, `src/clients/factory.ts:60-127`, `src/clients/copilot-client.ts:421-443`,
  `src/clients/api-config.ts`;
- routes: `src/routes/{models,token,usage}/`, `src/routes/middleware/loopback-guard.ts`, `src/lib/peer.ts:48-86`,
  `src/server.ts:171-212,325-343`;
- proxy, banner and startup: `src/cli/{proxy,startup-banner}.ts`, `src/lib/model-resolver.ts:1-52`,
  `src/start.ts:143-315,560-604`, `src/main.ts:24-27`;
- errors: `src/lib/error.ts:168-200,221-267`;
- dependencies: `proxy-from-env` 2.1.0 `index.js`, undici 7.30.1 `lib/dispatcher/proxy-agent.js:110-147`.

## Why

ghcp reads the same `config.json`, flags and env as ghc-proxy and resolves them once into one validated options
object. It lists models, serves the operator routes, honors the env proxy switch and extra trust anchors, prints its
banner only once it is reachable, and drains in-flight streams on shutdown.

Split out by operator decision 2026-12-16:
- the editor version and `check-usage` go to [0004b](0004b-editor-version-check-usage.md);
- the `config.json` writer goes to 0013, its first consumer.

## Starting point (code after 0003)

- `GhcpRuntimeOptions` carries the host, port, token, API base, account type and test seams.
- `StartCommand.TryValidateSettings` resolves the base URLs as CLI > env > default and parses `--port` as
  `Option<int>`. `GhcpCli` returns `root.Parse(args).InvokeAsync()` with System.CommandLine's default parse-error
  action, so parse errors (`--port abc`, an unknown option or command, a missing value) exit **1**. Only handler
  validation exits 2 (`StartCommand.cs:261,312`, `AuthCommand.cs:88,101,111,146`, `GhcProxyImportCommand.cs:62`). No
  test drives the parser (probed 2026-12-16 on the 0003 build).
- `UpstreamDispatcher` only sends POST requests. `CopilotHttpClientSetup` sets `UseProxy = false`.
- `GhcpEndpointMap` maps only chat.
- `StartCommand.RunAsync` prints `ghcp listening on ...` *before* `app.RunAsync`, that is, before bind.
- The mock has no `/models`, no `/copilot_internal/user` and no proxy stub.

## Scope

### Configuration reader (`GhcpConfiguration`)

- **One resolution.** `start` and `auth` (and `check-usage` from 0004b) build one immutable `GhcpOptions` at
  startup. It has three sources: CLI, env via `IPlatformEnvironment`, and `<app dir>/config.json`. Each value is
  tagged with its source. `GhcpRuntimeOptions` is folded into `GhcpOptions` or built from it, and its test seams stay.
  There is no hot reload.
- **`config.json` is not bound through `IConfiguration`.** The binder turns the string `"false"` into a boolean and
  treats `5.0` as a conversion error. ghc-proxy's zod schema rejects the first and accepts the second. A per-key
  schema registry therefore reads the file with `JsonDocument` (`MaxDepth` 1024).
- **Reader rules** (`config.ts:94-194`; zod 4.6.7 behavior probed 2026-12-16 with ghc-proxy's `node_modules`):
  - **Reading.** The file is read through `IOwnerOnlyFileStore`. Wider permissions are repaired with one warning,
    the security.md rule for every app-dir file, carried by delta `app-dir`. A missing, empty or whitespace-only
    file gives all defaults and no warning.
  - **Decoding.** Bytes are decoded as UTF-8 with U+FFFD replacement, as Node's `readFile(..., 'utf8')` does.
  - **BOM.** A leading UTF-8 BOM is stripped and the file is parsed normally. ghc-proxy's `JSON.parse` rejects it
    and falls back to defaults (delta `config-bom`).
  - **Duplicates and depth.** For duplicate keys, the last value wins. Nesting deeper than 1024 takes the
    parse-failure path (delta `config-depth`; `JSON.parse` has no practical limit).
  - **Parse failure.** If the text contains `"accountRouting"`, every command that reads the config fails with
    `config.json accountRouting could not be parsed: ...`. Otherwise, if it contains `"m365"`, the same rule
    applies for `m365`. Otherwise there is one warning, `Failed to parse config.json: ... Using defaults.`
  - **Non-object.** A top-level array, `null` or scalar gives the warning `config.json is not a valid object.
    Using defaults.`
  - **`githubToken`.** The key is removed before validation and is never a token origin. It gets one warning that
    never prints the value (delta `legacy-config-token-migration`).
  - **`accountRouting`** is validated in every command with ghc-proxy's *normalizing* schema
    (`account-routing.ts:29-99`).
    - Shape: a strict object with non-empty `baseHostname` and `defaultAccount` and a `hostnames` record of
      non-empty strings (default `{}`).
    - Each hostname is trimmed, loses one trailing dot, and is lowercased. It must be at most 253 characters and must
      not be an IP literal. Each label must match `^(?!-)[a-z0-9-]{1,63}(?<!-)$`.
    - Account names must match `^[a-z0-9][\w.-]{0,63}$`, case-insensitive.
    - A hostname must not repeat the base hostname, and two hostnames must not normalize to the same name.
    - Normalization must match Node's `url.domainToASCII` + `net.isIP` (the WHATWG host parser, not UTS-46 alone),
      as ghc-proxy's `normalizeDnsHostname` (`account-routing.ts:48-65`) applies them.
    - **Corpus.** The implementing PR generates and commits
      `tests/Ghcp.CodecTests/Fixtures/GhcpConfiguration/domain-to-ascii.json`. Each row is `{input, result}`, where
      `result` is the normalized name or `invalid`.
      - The rows come from a dated Node probe of that normalizer logic. The file's `probe` object records the Node
        version, the date, the ghc-proxy path and commit (`src/lib/account-routing.ts`, `a2ace26`), and the exact
        generating command.
      - Automation is F# only, so the command is a documented manual probe (a `node -e` one-liner) repeated in the
        evidence file. No `.js` file is committed.
      - The file must contain at least the rows below (probed 2026-12-16, Node v26.15.0) and may add more:
        - IP literals: `127.1`, `0x7f000001`, `1.2.3` and `0x` (-> `0.0.0.0`) become IPs, so they are invalid.
        - An ends-in-a-number last label is invalid: `foo.123`, `1.2.3.4.5`, `foo.0x10`, `foo.0X10`, `foo.0x` and
          `foo.09` all become `""`.
        - `foo.0x1g` is valid (-> `foo.0x1g`): it is not a number.
        - Percent-decoding: `a%41.localhost` -> `aa.localhost`.
        - Folding: `ＡＢＣ.com` -> `abc.com`, `bücher.ch` -> `xn--bcher-kva.ch`, `A.localhost.` -> `a.localhost`.
        - Invalid: `-a.localhost`, `a..b`, `[::1]` and `a_b.localhost`.
        - Valid: `foo.localhost`.

      Every row must match on every tier-1 RID. If `IdnMapping` under `InvariantGlobalization` cannot match the
      percent-decoding and folding rows identically, use the ASCII-only fallback. A name with non-ASCII characters or
      `%` is invalid. The last label (after dropping one trailing dot) is checked with WHATWG's "ends in a number"
      test, `^\d+$` or `^0[xX][0-9a-fA-F]*$`: if it matches, the name is invalid. That covers `0x` and `foo.0x`,
      which `IPAddress.TryParse` misses. Any `IPAddress.TryParse` success is also an IP literal.
      Those three rows then differ by design, and delta `routing-idna-ascii` goes into the parity-matrix in this PR.
    - Invalid in any command: exit 1 with `config.json accountRouting is invalid: <reason>`, as ghc-proxy fails
      `start`, `auth` (`auth.ts:34`) and `check-usage` (`check-usage.ts:26`).
    - Valid: `start` exits 1 with `accountRouting needs Goal 0013`, like 0003's GHE refusal. `auth` and
      `check-usage` ignore it. Routing itself lands in 0013.
  - **`gheDomain`.** A non-empty (trimmed) string value makes every command that would use it (`start`, `auth`,
    `check-usage`) exit 1 with `config.json gheDomain needs Goal 0013`. This follows 0003's GHE refusal, because
    ghc-proxy would send device flow and the exchange to the GHE host (`start.ts:228-233`, `auth.ts:46-50`). An
    empty string or an absent key is no GHE. A wrong type is an ordinary invalid field.
  - **`m365`.**
    - Validated with ghc-proxy's schema, including the Microsoft-host endpoint allowlist. Endpoints are trimmed,
      lose trailing slashes, and `endpoints` is deduplicated.
    - Invalid: exit 1 with `config.json m365 is invalid: ...`, in every command.
    - Valid values are kept for 0019b. Sub-keys outside ghc-proxy's schema are kept, not stripped: 0019b binds
      `authBackends`.
  - **Every other key** is validated on its own, at top-level-key granularity, with ghc-proxy's types
    (`config.ts:28-62`).
    - JSON types are strict. `"false"` is not a boolean, and `null` is not a valid optional value.
    - `5.0` and `5e0` are the integer 5. `0` fails `positive`. `1e400` and `2^53` are invalid.
    - Enum values are case-sensitive.
    - All invalid keys go into one warning: `config.json has invalid fields: <path>: <reason>; ... Using defaults
      for invalid fields.` Valid siblings are kept.
    - Unknown keys get one warning that names them, and only when no field is invalid (`config.ts:157-162`).
- **Key registry.** Every `configFileSchema` key, plus the ghcp-only keys below, is one registry entry with its name,
  schema, default and consuming goal.
  - A key that is present but has no consumer in this build is still validated and kept.
  - Startup then prints one warning that lists those keys with their goal, for example `config.json keys not
    applied yet: modelRewrites (0011), upstreamQueueConcurrency (0012)`.
  - Owners:

    | Key(s) | Goal |
    |---|---|
    | `chatCompletionsUseMaxCompletionTokens` | 0005 |
    | `editorVersionUrl`, `editorVersionLocalProbe` | 0004b |
    | `responsesChatCompletionsFallback` | 0010 |
    | `modelFallback` (requests; the banner reads it here), `smallModel`, `compactUseSmallModel`, `useFunctionApplyPatch`, `responsesApi*`, `modelReasoningEfforts`, `modelRewrites`, `acceptToolReference` | 0011 |
    | `upstreamQueue*`, `upstreamRecoveryBudgetSeconds`, `overloadFallbacks` (and its sanitizing) | 0012 |
    | `m365` | 0019b |
    | `responsesOfficialEmulator*` | 0015 |

    `gheDomain` and `accountRouting` are refused, not pending.
- **Precedence** (one row per option; `-` means there is no such source):

  | Option | CLI | Env | `config.json` | Default |
  |---|---|---|---|---|
  | port | `--port/-p` | - | - | 4141 |
  | host | `--host` | - | - | `127.0.0.1` |
  | accountType | `--account-type/-a` | - | - | `individual` |
  | verbose | `--verbose/-v` (`start`, `auth`) | - | - | off |
  | upstreamProxyMode | `--proxy-env` (`start`) | `GHCP_USE_ENV_PROXY` | - | `Off`; either source sets `Environment` |
  | githubApiBaseUrl | `--github-api-base-url` | `GHCP_GITHUB_API_BASE_URL` | `githubApiBaseUrl` | `https://api.github.com/` |
  | githubBaseUrl | `--github-base-url` | `GHCP_GITHUB_BASE_URL` | `githubBaseUrl` | `https://github.com/` |
  | extraCaCertsPath (moved to 0004c) | - | `GHCP_EXTRA_CA_CERTS` | `extraCaCertsPath` | none |
  | editorVersionUrl | - | `GHCP_EDITOR_VERSION_URL` | `editorVersionUrl` | ghc-proxy PKGBUILD URL; `off` disables (consumer 0004b) |
  | editorVersionLocalProbe | - | - | `editorVersionLocalProbe` (boolean) | `true` (consumer 0004b) |
  | modelFallback.claude{Opus,Sonnet,Haiku} | - | `MODEL_FALLBACK_CLAUDE_*` (empty means unset) | `modelFallback.*` | `claude-*-5.5`, with the legacy rule of `model-resolver.ts:31-52` applied against the catalog |

  - **GitHub base URLs are not resilient keys** (operator decision 2026-12-16, security.md).
    - Accepted values are `https`, or `http` to a loopback host. Under the `GhcpApiBaseUrl` rules, user info, a
      query and a fragment are also refused.
    - From `config.json`, any other value exits 1 and names the key. It never falls back to the default host.
    - From the CLI or env, any other value exits 2 and names the flag or variable (as in 0003).
  - `GHCP_USE_ENV_PROXY`: `1` means `Environment`, and unset or empty means `Off`. Any other value warns, naming the
    variable, and means `Off`.
- **Integers** (`start.ts:560-576`). One parser: trim, `^\d+$`, safe integer, range. `--port` becomes an
  `Option<string>` validated by this parser in the handler.
  - It accepts ` 8080 ` and rejects `+80`, `80.0`, `0x50`, `0`, `65536` and the empty string, each with exit 2 and
    `Invalid --port value "<raw>"`.
- **Exit codes (new in 0004).** `GhcpCli` is the one place that maps every System.CommandLine parse error to exit 2:
  an unknown option or command, a missing or unparsable value. It checks `ParseResult.Errors` before invoking and
  keeps System.CommandLine's message on stderr. Handler validation already exits 2.
  - `GhcpCli.InvokeAsync` takes injectable output and error writers, so tests drive the real parser.
  - ghc-proxy's citty `runMain` turns every thrown error into `process.exit(1)` (`citty/dist/index.mjs:395-400`), and
    citty ignores unknown flags, where ghcp rejects them. Both are recorded in delta `cli-usage-exit`.
  - The numeric flags that warn and use their default land with their options in 0012.
- **Secrets in messages.** An error or warning about a URL value (a base URL, a proxy variable,
  `GHCP_EXTRA_CA_CERTS`) prints the key or variable name and the reason. A URL's user info is never printed.
- **`--verbose`.** The minimum log level becomes Debug. One Debug line per option is written as
  `<option>=<value> (<source>)`. The GitHub token renders as `<set>` or `<unset>`, and URL user info is masked.
  Without `--verbose` the level stays Warning and no dump is written.

### Upstream trust (`extraCaCertsPath`; all upstream TLS, reused by 0004b and 0019a) — moved to 0004c

> **Moved to [0004c](0004c-upstream-trust-socks-proxy.md) by the 2026-12-16 cut.** The clause and its proof row
> are owned by 0004c. This build registers `extraCaCertsPath` as a pending key (owner 0004c) and warns when
> `extraCaCertsPath` or `GHCP_EXTRA_CA_CERTS` is present; it does not apply trust anchors.

- The PEM bundle at `GHCP_EXTRA_CA_CERTS` > `extraCaCertsPath` adds trust anchors for every named upstream client
  (GitHub, Copilot). The system roots stay trusted, and validation is never disabled: a chain that fails for any
  reason other than an untrusted root still fails.
- A path that is missing or unreadable, or a file with no certificate, exits 1 naming the key or variable. It is
  never ignored.

### Model catalog (`ModelCatalog`) and `GET /models` (`ModelsList`)

- **Fetch.** The catalog is `GET {copilot base}/models` through `UpstreamDispatcher`. The dispatcher gains GET, with
  the same bearer and the single 401 replay. The request carries the Copilot headers and
  `x-github-api-version: 2026-08-01` (`api-config.ts:21`, `copilot-client.ts:421-427`).
- **Startup.** The catalog is loaded once at startup, after the token exchange. Any failure exits 1, as ghc-proxy
  does: an upstream error, or a body `cacheModels` cannot index (`data` not an array, an entry without a string
  `id`; `model-cache.ts:51-64` throws there).
- **Cache.** It exposes:
  - the catalog list;
  - lookup by id (the last duplicate wins) and by normalized id (dots become dashes; the first wins);
  - the id set and `supported_endpoints` (`model-cache.ts:44-125`).

  The DTOs are typed and source-generated (`types/copilot.ts:200-265`). The quirk sets wait for 0006.
- **Lazy load** (`factory.ts:60-117`, mirrored). An empty cache loads on demand, and concurrent cold callers wait on
  the pending load.
  - A failed load is not cached. Only the caller that started it gets the error; waiters re-check. The first
    waiter to resume finds no pending load and starts a new one, and the others wait on that.
  - An upstream HTTP error returns the upstream status in ghc-proxy's envelope (`throwUpstreamError`). A structured
    `{error:{...}}` body passes through. Otherwise the body is `{error:{message, type}}`, with `type`
    `rate_limit_error` for 429, `overloaded_error` for 529 and `upstream_error` for everything else. `retry-after`
    is carried over.
  - A 200 body that cannot be indexed gives 500 `{error:{message:<reason>, type:"error"}}`. That is ghc-proxy's
    `toErrorResponse` result for the `TypeError` (`server.ts:171-212`) and the new row in the parity-matrix status
    table. ghcp's message names the reason; this is parity, not a delta.
- **Projection.** `/models` and `/v1/models` come from one registration (`models/handler.ts`).
  - Each entry has, in this key order: `id`, `object:"model"`, `type:"model"`, `created:0`,
    `created_at:"1970-01-01T00:00:00.000Z"` (JS `toISOString`, with milliseconds), `owned_by` = `vendor`,
    `display_name` = `name`.
  - A missing `vendor` or `name` omits the key, because `JSON.stringify` drops `undefined`. `null` stays `null`.
  - The top level is `object:"list"`, `data`, `has_more:false`. Duplicates are listed as received.
- ghc-proxy also runs `/models` through its request guard (`guarded: true`). The rate-limit and manual-approval hook
  lands with 0012.

### Operator routes (`Health`, `TokenStatus`, `UsageStatus`; root only, as in `server.ts:325-341`)

- `GET /` returns `Server running` as `text/plain`.
- `GET /health` returns `{status:"ok", copilotToken:<a token is held>, modelsLoaded:<catalog cached>, version:<ghcp
  informational version>}`.
- `GET /token` returns `{token:<the Copilot token currently held>}` and triggers no refresh (`token/handler.ts`).
- `GET /usage` returns `GET {githubApiBaseUrl}/copilot_internal/user` with GitHub headers.
  - A 2xx body is relayed verbatim, after a JSON validity check: the bytes are unchanged and the upstream
    `Content-Type` is copied, or `application/json` if upstream sent none. A body that is not valid JSON gives the
    500 row of the status table. ghc-proxy re-serializes it compactly: number lexemes are normalized, integer-like
    keys reordered and whitespace dropped (delta `usage-json-lexemes`).
  - An upstream failure gets the envelope above, `retry-after` included.
- **Loopback guard**, following `loopback-guard.ts` and `peer.ts:48-86`:
  - The pure predicate `LoopbackPeer.IsLoopback(IPAddress?)` lives in `Kernel/LoopbackPeer/`. It has no I/O, and the
    later dashboard and M365 gates share it.
  - The endpoint filter that writes the 403 is the Feature slice `Features/LoopbackPeerGuard/`
    (`LoopbackPeerGuardFilter`), with `TokenStatus -> LoopbackPeerGuard` and `UsageStatus -> LoopbackPeerGuard` rows
    in `.harness/slice-dependencies.txt`.
  - ghc-proxy lets `live:false` (in-process) requests through. ghcp has no such case: in production a `null`
    `RemoteIpAddress` counts as non-loopback and gets 403.
  - `TestServer` provides no peer address. HostTests therefore set `RemoteIpAddress` explicitly through a test-side
    `IHttpConnectionFeature`, and one test asserts that the unset (null) case gets 403.
  - A peer that is not loopback, or that has no address, gets 403
    `{"error":{"message":"This endpoint is reachable from the local machine only.","type":"invalid_request_error"}}`.
    This happens before any upstream call, whatever the bind.
  - Loopback means `127.0.0.0/8`, `::1` and the IPv4-mapped `::ffff:127.x.y.z`. `0.0.0.0`, `::ffff:10.0.0.1` and
    every other address are not loopback.
  - `/v1/token` and `/v1/usage` do not exist (404).

### Env proxy (`UpstreamProxyFromEnv`)

- With `UpstreamProxyMode=Environment`, every named client gets `UseProxy=true` and ghcp's own `IWebProxy`. Today
  those are GitHub and Copilot; 0004b adds editor version.
- That proxy implements `proxy-from-env` 2.1.0 `getProxyForUrl` over `IPlatformEnvironment`:
  - Names are looked up lowercase first, then uppercase, and an empty value counts as unset. `<scheme>_proxy` is
    tried, then `all_proxy`.
  - A value without a scheme gets the target's scheme.
  - `NO_PROXY`:
    - `*` bypasses everything;
    - entries are split on commas and whitespace;
    - a `host:port` entry must match the port too;
    - a leading `.` or `*` makes a suffix match, and any other entry is an exact host match;
    - loopback has no special case.
- Schemes follow undici's `ProxyAgent` under Node (`proxy-agent.js:110-147`), using .NET's native proxy support:
  - `http` and `https` are HTTP proxies;
  - `socks5` and `socks` are refused in this build, naming the variable and Goal 0004c; the SOCKS5 row lives
    in `goals/0004c-upstream-trust-socks-proxy.md`;
  - proxy user info becomes credentials: `Basic` proxy authorization for HTTP (SOCKS5 credentials move with
    the SOCKS5 rows to 0004c).
- Delta `proxy-env-strict` covers only the genuine differences:
  - An unparsable value fails startup, naming the variable. ghc-proxy's dispatcher catch connects direct
    (`proxy.ts:55-57`).
  - Any other scheme (for example `socks4://`, `ftp://`) also fails startup. undici's `new ProxyAgent(...)` throws
    `InvalidArgumentError: Invalid URL protocol` inside `dispatch` (probed 2026-12-16), so ghc-proxy again connects
    direct silently.
- With `Off`, `UseProxy=false` and the proxy variables are not read.

### Banner, bind and drain (`StartCommand`, `Hosting`)

- **Banner.** It prints to stdout only after Kestrel has bound (`app.StartAsync` returned), and replaces
  `ghcp listening on`. The lines follow `startup-banner.ts:9-34` byte for byte, with `ghcp` for the name:
  - `ghcp v<version>`, then an empty line.
  - Three label lines, each `"  " + dim(label.padEnd(12)) + value`: `Account` (the GitHub login when `/user` ran,
    otherwise `default`), `Endpoint` (the Copilot base without a trailing slash), and `Local Proxy` (value
    `cyan(url)`).
  - An empty line, then `"  " + bold("Fallbacks")`.
  - Three fallback lines:
    - `"    " + dim("claude-opus-*") + "    -> " + target`;
    - `"    " + dim("claude-sonnet-*") + "  -> " + target`;
    - `"    " + dim("claude-haiku-*") + "   -> " + target`.
  - Colours are consola 3.4.2 `colorize`: `dim` = `ESC[2m`..`ESC[22m`, `bold` = `ESC[1m`..`ESC[22m`, `cyan` =
    `ESC[36m`..`ESC[39m`.
  - They are on when consola's `isColorSupported` would be on (`consola/dist/shared/consola.DXBYu-KD.mjs:8-14`):
    - off if `NO_COLOR` is set or the argv contains `--no-color` (ghcp has no such flag, so only the env applies);
    - on if `FORCE_COLOR` is set;
    - otherwise on when Windows and `TERM` is not `dumb`, or stdout is a TTY and `TERM` is set and not `dumb`, or
      `CI` is set together with `GITHUB_ACTIONS`, `GITLAB_CI` or `CIRCLECI`.
  - The env is read via `IPlatformEnvironment`. The Windows term is a per-OS value in `Platform/` (platform-guard).
  - Any other output gets no colour.

  The `Dashboard` line arrives with 0017. A bind failure prints no banner and exits 1.
- **Signals.** SIGINT and SIGTERM print `Shutting down gracefully...` to stdout, stop accepting new connections, let
  in-flight requests finish, and exit 0.
  - The drain is capped at 30 s (`HostOptions.ShutdownTimeout`; delta `drain-cap`).
  - When the cap expires, the remaining requests are aborted with one warning on stderr, and the exit code is still
    0.
  - Warnings and errors go to stderr, as consola does.
- **Trap: System.CommandLine 2.0.16.** It cancels the action token and ends the process after its own
  `ProcessTerminationTimeout` (2 s by default; verify this in its source). That must not cut the drain short:
  disable it or set it above the cap, and give the signals a single owner.

### Mock and harness

- **Catalog.** `GET /models` serves catalog JSON with exactly three entries: a full entry, one without `vendor`, and
  one with a dotted id. Every field is asserted somewhere.
- **Usage.** `GET /copilot_internal/user` serves a usage fixture whose fields follow `types/github.ts:41-52`, and one
  number is written as `1.0`.
- **Control.** `modelsStatus`, `modelsBody` (raw, for the unindexable case), `usageStatus`, `modelsDelayGate` (holds
  `/models` until released), and counters per path.
- **Proxy stub.** `mock --connect-proxy <p>` is a plain-TCP stub with no TLS.
  - It appends `{method, authority}` per connection to a log that tests and smoke can read.
  - For `CONNECT host:port` and for absolute-form requests, it relays bytes only to loopback authorities. Any other
    authority is recorded and answered 502.
  - The mock's Kestrel accepts absolute-form targets.
- **Smoke**, on every tier-1 RID, with published binaries, a temp `GHCP_HOME`, and every URL on the mock:
  - `start` with a `config.json` holding a BOM, an invalid field and an unknown key gives one warning. `/health`
    fields, the `/models` dual shape and `/token` 200 follow. The banner lines are printed, then a connection
    succeeds at once.
  - An invalid `accountRouting` exits 1 naming the key, and a `gheDomain` exits 1 naming the key.
  - `GHCP_USE_ENV_PROXY=1` with `HTTP_PROXY=<stub>`: the stub log holds the mock authority, and chat S1 is 200. With
    `NO_PROXY=127.0.0.1:<mock port>` the log stays empty.
  - **Drain.** An S2 stream is held by the gate, a signal is sent, then the gate is released. The client gets
    `data: [DONE]`, and the process exits 0 within 30 s.
    - Linux and macOS send SIGINT and SIGTERM.
    - Windows sends `CTRL_BREAK_EVENT` to a child started in a new process group. .NET maps that to SIGQUIT,
      which the host lifetime treats as shutdown.

## Done when

1. **Observable pass condition.**
   - `dotnet fsi build.fsx gate` exits 0 on the implementation host.
   - PR CI on the final pushed head is green on all three tier-1 jobs: `test`, `test --aot` (the JIT and AOT
     CodecTests counts are equal), and the extended `smoke`. A goal marked Done before that run is green is a
     failure.
   - `naming-guard`, `slice-deps-guard` (new rows), `platform-guard`, `loc-guard` (no file over 800 lines;
     `StartCommand.cs` under 500) and `secret-log-guard` report 0 findings.
   - There are zero IL2xxx/IL3xxx warnings and no new package.
   - Token-refresh timers use `FakeTimeProvider` and `[Timeout(10_000)]`. No test sleeps or calls `Task.Delay`. The
     drain-cap test may set a 500 ms `ShutdownTimeout` on a real loopback Kestrel.
   - **Test quality (binding).**
     - Each proof test below exists, passes, drives product code (not a copy of it), and fails under its mutation.
     - The listed inputs are minimums: every branch the implementation adds gets a row.
     - Fixtures hold only what an assertion reads.
     - Proxy, trust and drain tests use real loopback sockets (Kestrel on port 0), because `TestServer` bypasses
       `SocketsHttpHandler`.

   | Area | Proof tests (inputs) | Mutation each must catch |
   |---|---|---|
   | Precedence | per option in the table: each source alone, then each pair (CLI over env over file over default); `MODEL_FALLBACK_CLAUDE_OPUS=""` falls to the file; `GHCP_USE_ENV_PROXY` set to `1`, `true` (warns, `Off`) and empty | env and file order swapped; empty env treated as set |
   | Reader | missing; empty; whitespace; BOM (parsed normally); invalid UTF-8 inside a string (U+FFFD kept); comment or trailing comma; array; `null`; duplicate key (the last wins); depth 1000 parses and depth 1100 takes the parse-failure path; malformed text containing `"accountRouting"` (exit 1 in `start` and `auth`) or `"m365"` (exit 1); `githubToken` (a warning without the value) | BOM not stripped; substring rule removed; first duplicate kept; default `MaxDepth` 64 |
   | Resilience | per key class, one invalid key and one valid sibling: `"false"` for a boolean; `null`; `5.0` accepted; `0`, `1e400` and `2^53` for a positive int; `"HIGH"` for a reasoning effort; `responsesApiParameterFilters` with an empty `models`; one combined warning; unknown keys warned about only when nothing is invalid | invalid field dropped together with its siblings; whole-file fallback |
   | Hard-fail keys | `accountRouting`: an extra key; an empty `defaultAccount`; `baseHostname` set to `127.0.0.1`, `127.1`, `foo.123`, `bad host!` or a 64-character label; every `domain-to-ascii.json` row (valid rows accepted with their normalized form, `a%41.localhost` included); account `-x`; `A.localhost` and `a.localhost.` (a duplicate after normalization); a hostname equal to the base. Each exits 1 with the reason in `start` and `auth` (0004b adds `check-usage`). A valid one is refused by `start` (0013 message) and ignored by `auth`. `m365`: `http://`, a non-Microsoft host or user info exits 1; a valid object with an extra sub-key keeps it; duplicate `endpoints` are deduplicated. `gheDomain` `"x.ghe.com"` exits 1 in `start` and `auth`, while `""` is accepted. In the file, `githubApiBaseUrl` or `githubBaseUrl` set to `http://example.test`, `ftp://h`, `https://u:p@h/` or `https://h/?q` exits 1 naming the key with no `u:p` in the output; `http://127.0.0.1:1/` and `https://ghe.test/` are accepted | hard-fail downgraded to a warning; raw schema only (no normalization); a base-URL key falling back to the default; user info echoed |
   | Pending keys | every registry key is either consumed or names a goal; a file using three pending keys gives one warning naming all three | warning removed; a registry entry without an owner |
   | Integers and exit codes | through `GhcpCli.InvokeAsync`: `--port` with ` 8080 `, `+80`, `80.0`, `0x50`, `0`, `65536`, empty, `-p 1`; `start --bogus`; `nosuchcmd`; `start --port` (missing value); `auth --account -x`. Each failure exits 2 with its message on stderr | `int.Parse` with a culture or with signs allowed; default parse-error exit 1 restored; `Option<int>` kept |
   | Trust (moved to 0004c) | a temp CA and a leaf for `127.0.0.1` on loopback Kestrel: with `GHCP_EXTRA_CA_CERTS`, the exchange and catalog succeed; without it, exit 1 with a TLS error; a leaf from a second CA is still refused; a file-key path, a missing path and a PEM without a certificate exit 1 naming the key | validation disabled; custom roots replacing the chain policy for every error; missing path ignored |
   | Catalog and `/models` | exact bytes against `Fixtures/ModelsList/models.json` (key order, `created_at`, omitted `owned_by`); `/v1/models` equal; a cold cache loads; 10 concurrent cold requests make 1 upstream fetch; against a failing upstream, 10 concurrent cold requests make exactly 10 sequential fetches (never 2 at once) and each gets an error; 429 with `retry-after` passes it through; 401 then 200 replays once; an unindexable 200 gives 500 `type:"error"` on the lazy path and exit 1 at startup; normalized and duplicate-id lookups; `x-github-api-version: 2026-08-01` captured | single flight removed; failure cached; failure fanned out to every waiter; projection key renamed |
   | Operator routes | `/` text; `/health` before and after the catalog loads; `/token` and `/usage` from `127.0.0.1`, `127.1.2.3`, `::1` and `::ffff:127.0.0.1` give 200; from `10.0.0.1`, `::ffff:10.0.0.1`, `0.0.0.0` and an unset (null) `RemoteIpAddress` they give 403 with the exact body and 0 upstream calls; `/usage` returns the upstream bytes verbatim (`1.0`, whitespace, key order) with the upstream `Content-Type`; an invalid JSON 200 gives 500; a `/usage` upstream 500 gets the envelope; `/v1/token` is 404 | guard removed; `IPAddress.IsLoopback` alone (mapped addresses refused); guard placed after the upstream call |
   | Env proxy (http/https only in 0004; SOCKS5 is 0004c) | a CodecTests table over `getProxyForUrl`: lowercase over uppercase, `all_proxy`, no scheme, `*`, `.suffix`, `*suffix`, `host:port`, whitespace separators, an IPv6 literal, loopback proxied. Real sockets: with `--proxy-env` and with env mode, the token exchange, catalog and chat go through the stub (its log holds one entry per named client plus the mock authority). User info `u:p` reaches the stub as `Proxy-Authorization: Basic dTpw`. A `NO_PROXY` match leaves the log empty, and so does `Off` with `HTTP_PROXY` set. `socks5://` and `socks://` are refused, naming Goal 0004c (the SOCKS5 proof row moved with them). `socks4://h:1` and `::bad` exit 1 naming the variable, with no user info printed | `UseProxy` left false; `NO_PROXY` ignored; silent direct fallback; SOCKS accepted |
   | Banner and drain | exact banner bytes with `FORCE_COLOR` (SGR codes and padding as specified) and plain with `NO_COLOR`; `TERM=dumb` on a non-TTY gives plain; exact banner lines for the flag origin (`Account default`), the store origin (the login), an endpoint with a trailing slash in the token response (printed without it), fallbacks from env, from the file and from the legacy rule (`claude-sonnet-5` when `claude-sonnet-5.5` is absent from the catalog); banner on stdout and warnings on stderr; the banner appears only after a TCP connect succeeds; an occupied port exits 1 with no banner; the drain completes a held S2 stream with `[DONE]` and refuses new connections; the drain cap aborts with a warning and exits 0; System.CommandLine termination does not cut a 3 s drain | colour rule inverted; padding changed; banner before `StartAsync`; legacy rule removed; `ShutdownTimeout` 0; System.CommandLine 2 s timeout left on |
   | Verbose and secrets | the `--verbose` dump has one line per option with its source; with every log level and both console streams captured, the fake GitHub token, the Copilot token and proxy or base-URL user info never appear, including on the error paths above; no dump without `--verbose` | token printed; dump at Information without the flag |

2. **Judging artifact.** `gate --json`, the PR CI run id on the final head, and
   `docs/evidence/0004-config-catalog-operator-routes.md`.
3. **Failure control.**
   - No test or smoke step leaves loopback, and no test resolves a non-loopback name. A real corporate proxy is
     **external**: an optional manual check, never required and never in CI.
   - If `CTRL_BREAK_EVENT` cannot be delivered on `windows-latest`, stop and report with the attempt's output, and
     propose a replacement for the operator to accept. Never mark the Windows drain smoke passed without a delivered
     signal.
   - If the IDNA port fails any corpus row on any RID, apply the ASCII-only fallback and record
     `routing-idna-ascii`. Do not ship RID-dependent validation.
   - **Cut line (pre-agreed).** If the run overruns, `extraCaCertsPath` (section, proof row, security.md wording)
     and the SOCKS rows move, whole, to a new `goals/0004c-*.md` (Ready, prerequisite 0004). Proof rows are never
     thinned to fit. The evidence names the cut, and the docs keep `extraCaCertsPath` as 0004c. In that case 0004b's
     prerequisite becomes 0004 **and** 0004c for its editor-client trust clause and rows. Its other rows need only
     0004.
   - If .NET rejects an `https://` or `socks5://` proxy URL, stop and report. Never degrade silently.
   - Where ghc-proxy's behavior is unclear, follow its tests (`tests/config-state.test.ts`,
     `server-security.test.ts`, `startup-banner.test.ts`), or probe it under Node with its own `node_modules` and
     add a dated note. Record the choice in parity-matrix.md.
   - This goal adds no OS-specific code. If some becomes necessary, it goes under `Platform/`, and its other-OS
     mutations are proven by one CI run of a temporary `mut/0004` branch, deleted afterwards.
4. **Out of scope.**
   - The editor version and `check-usage` (0004b).
   - The `config.json` writer (`ConfigFileStore`, 0013).
   - Applying the pending keys: request-side model routing and fallback resolution (0011); queue keys and numeric
     flags (0012); `gheDomain` and `accountRouting` (0013); M365 (0019b).
   - `--runtime-stats` (0022).
   - Catalog refresh and the dashboard (0016-0018); `debug` (0021); the quirk sets (0006); CORS (0016).
5. **Evidence plan.**
   - The proof table with the observed red test per mutation.
   - A key -> test table.
   - JIT/AOT CodecTests counts per RID.
   - Smoke output per RID: the banner, the stub log and the drain lines.
   - One `--verbose` dump with no secrets.
   - The dated zod and IDNA probe outputs, with the exact `node -e` command that generated `domain-to-ascii.json`.
   - Design-doc edits with reasons:
     - `parity-matrix.md`: the delta rows added by this refinement stay true to the code. The 0016/0022
       `known-deltas.json` gets `exclude` entries for `usage-json-lexemes` when that file lands. The route rows get
       their status.
     - `slice-map.md` (Kernel `LoopbackPeer` predicate, `LoopbackPeerGuard` slice, `GhcpCli` exit mapping) and the
       `.harness/slice-dependencies.txt` rows for `LoopbackPeerGuard`.
     - The `harness-and-ci.md` smoke list and `mock --connect-proxy`.
6. **Mergeable alone.** Yes. Every 0001 and 0003 smoke case stays green. With no `config.json` and no new flags,
   behavior equals 0003 apart from the banner and the new routes. `editor-version` stays `vscode/unknown` until 0004b.
   A `config.json` that holds a valid `accountRouting` or a non-empty `gheDomain` now stops `start`, including one
   copied by 0003's `import-ghc-proxy`; `gheDomain` also stops `auth`. Both are deliberate refusals until 0013.

## Design-doc edits made by this refinement

- `canonical-ir.md` section 2 (the Config row) and `aot-and-dependencies.md` ("Configuration binding", "Options
  validation"): a per-key `JsonDocument` registry replaces the `IConfiguration` binder.
- `security.md`: the override options are ghcp-only `config.json` keys, the base-URL rule is recorded, and
  `editorVersionLocalProbe` is a boolean.
- `design.md`: decision 8 and D11 name the base-URL and `gheDomain` refusals.
- `parity-matrix.md`:
  - new deltas `proxy-env-strict`, `drain-cap`, `config-bom`, `config-depth`, `cli-usage-exit` and
    `usage-json-lexemes`;
  - `app-dir` notes the repair on load;
  - a status-table row for unindexable upstream bodies;
  - 0004b ownership of the VS Code and `check-usage` rows;
  - the config row's hard-fail list.
- `slice-map.md`: the `GhcpConfiguration` type names and the `Kernel/LoopbackPeer` entry.
- `goals/0003` out-of-scope line, `goals/0013` (writer and open items), `goals/0017` (banner `Dashboard` line).
