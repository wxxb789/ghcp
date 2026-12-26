# 0019b - M365 Copilot gateway as a route target (gates, traffic, API)

Status: Provisional (2026-12-27 activation round: blocked on Goal 0016 not merged and owner re-cost decision; not dispatchable)

Activation: full contract body below; see "Re-cost and owner decision" for the 12 h ceiling. Re-pin on the 0016 merge commit
before dispatch; implement only after 0016 lands.

Prerequisite: 0013a, 0013b, 0019 and 0019a merged; 0016 merged for section F (dashboard M365 API, `AccountRegistry`
M365 methods, `ConfigFileStore.UpdateM365Async`)

Base for implementation: `main` at or after Goal 0016's merge commit. The activation base is `039b0e2f` (PR #41,
Goal 0013b); `M365ConfigurationTests`, `ConfigFileStoreTests`, `AccountRoutingRouteTests`, `M365EndpointSchema`,
`M365BrokerCredential`, `M365BrokerOptions`, `M365FailureText`, `M365Command` and the reserved `m365` target kind
are verified there. Dashboard/persistence rows cannot be implemented against `039b0e2f`; their Section H pins and
base-red logs are re-pinned on the 0016 merge commit.

Design: [canonical-ir section 2](../docs/design/canonical-ir.md) (targets orthogonal to wires; M365 target, header
profile and version table), [security](../docs/design/security.md) (M365 token boundary, loopback gate, allowlist),
[slice-map](../docs/design/slice-map.md) (`M365Target`, `M365TargetGate`, `M365BrokerCredential`, `DashboardM365`);
D15-D17

Parity rows: M365 gateway target, M365 target gates, M365 endpoint settings and header contract, `config.json`
`m365.*` (including `authBackends` and unknown sub-key preservation), `start --upstream m365`,
`--msc-auth-account`, dashboard `/dashboard/api/m365*`, account deletion of `m365`, and overview M365 quota.

Pinned reference: ghc-proxy `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` (short `ee0b3d56`, clean checkout at
`Q:/.tools/temp/ghc-proxy-ee0b3d56`). Behavioural reference only; never port line by line.

Split from the former 0019 (2026-12-16): the broker chain and backend B are [0019](0019-m365-broker-chain-winrt.md),
backend A is [0019a](0019a-m365-broker-msalruntime.md). Per the P2-1 owner ruling (Option A), the `ConfigFileStore`
`m365` merge, the three moved `ConfigFileStoreTests` rows, the moved `m365`-merge mutation and the M365
`persistOrFail` messages/methods moved here from 0013b.

## Re-cost and owner decision

**Honest size: 21.5 h, band 19-25 h.** This is above the 12 h contract ceiling and the owner must decide whether to
waive the ceiling for one contract or split. The estimate is against the merged 0009/0010a/0013b yardstick
(0013b: 128 cases and 11.0 h; 0010a: 12 h contract; this goal: 210 cases, three smoke checks, two new code slices,
a new header profile across dispatch, and dashboard/persistence mutations over 0016).

| Area | Work | Estimate |
|---|---|---|
| A | `M365Target` slice: endpoints/builtins, typed catalog + static fallback, family rewrites, availability state, initializer, routed runtime wiring, `ModelCatalog` source seam | 4.0 h |
| B | `M365Headers` + `UpstreamHeaderProfile` on the bearer path, `UpstreamDispatcher` profile switch, 401 passthrough, header/emergency tests | 2.5 h |
| C | `M365BrokerCredential` as `IUpstreamBearerSource`: bounded cause, availability transitions, endpoint/`ApiBase`, `UpdateOptions` selector repin, no replay | 2.0 h |
| D | `M365TargetGate` slice (peer/path/availability policy), error dialect, loopback-only bind rule | 3.0 h |
| E | `m365.authBackends` schema/validation, config precedence, `start --upstream m365`, `--msc-auth-account`, `M365Command` composition, non-Windows unavailable behavior | 2.5 h |
| F | `ConfigFileStore.UpdateM365Async`, `AccountRegistry` M365 register/configure/remove methods and persist messages, dashboard `/dashboard/api/m365*`, overview quota, 0016-dependent tests | 5.0 h |
| G | Fixtures/mock, three smoke checks, mutation plan (22), count thresholds, provenance/oracle tests, base-red and evidence mechanics | 2.5 h |
| | **Total** | **21.5 h (19-25 h)** |

**Seam analysis and split check.** A clean split would need both halves <= 12 h with a production caller each, no
dead code, no temporary pin and no thinned contract rows. No such seam exists:

- Core target (A-E plus the shared half of G) is **14.0 h + ~2.5 h = ~16.5 h** on its own; it is still over 12 h.
  It cannot ship without the target, credential adapter, gates, headers, catalog, CLI/config and smoke/evidence.
- Dashboard/persistence (F) is ~5.0 h and **requires 0016**; it depends on the 0016 dashboard guard, contract types,
  account-mutation transaction/journal, snapshot and publish/republish. Shipping it before 0016 leaves no production
  caller and no UI consumer.
- Cutting B or D out of the core leaves an M365 target that either sends Copilot identity headers to the gateway or
  accepts non-loopback/unserved traffic (a security failure, not a shippable intermediate). Cutting C leaves no
  credential path. A split into `0019b` (core, ~16.5 h, still needs a waiver) + `0019c` (dashboard/persistence,
  ~5.0 h) only moves the waiver and duplicates evidence/smoke/oracle setup.

**Decision requested (owner):**

1. **Recommended: waive the 12 h ceiling for 0019b as one ~21.5 h contract after 0016** (band 19-25 h), same pattern as
   0010b's dated waiver. Then set `Status: Ready` and dispatch after 0016 merges.
2. **Alternative: split at the F seam** into `0019b` core (~16.5 h) and `0019c` dashboard/persistence (~5.0 h, after
   0016). This does not produce two <= 12 h contracts; it requires a second waiver for 0019b and a new goal file/row.

Until the owner decides and 0016 merges, this goal stays `Provisional`; do not dispatch it.

## Why

Windows users serve Microsoft 365 Copilot models next to GitHub accounts on one listener. The broker credential and
backends from 0019/0019a become one more `RouteTarget`/`IUpstreamBearerSource` (`M365Target`), with the gateway's own
base URL, catalog, header contract and security gates. This is a route target, not a wire: **no wire adapter is added
(3 inbound + 3 outbound entry points stay 3 + 3)** and no translator or patch list is added. The M365 gateway serves
Messages models on `/v1/messages` and GPT models on `/responses`; target x wire routing already exists.

## Starting point (verified on `039b0e2f`)

- **Merged 0019/0019a surface.** `M365BrokerCredential` (`M365BrokerCredential.cs:6`) owns the chain and token cache;
  `UpdateOptions(M365BrokerOptions)` (`:46-58`) resets `identity`/`flight` when the selector or username-only flag
  changes; `LastServingBackend` (`:35`) is the rule-7 serving backend; `GetInstallState` is reached through the
  broker, `M365FailureText.Aggregate` (`M365FailureText.cs:78-86`) builds the class 2/3 hint followed by
  `backend: class: cause` entries, bounded to 600; `M365BrokerOptions` (`M365BrokerOptions.cs:3-43`) has
  `AuthBackends`, `MscAuthAccount`, `Account`, `Upn`, `Selector` and `Validate()`. `M365Command` (`M365Command.cs:17-115`)
  composes `M365BrokerOptions` from flags. `UnsupportedM365TokenBroker` returns `Unavailable` with
  "M365 requires the Windows token broker" on Linux/macOS.
- **Merged 0004 config surface.** `M365Config(Account, Upn, Endpoint, Endpoints, Extensions)` (`M365Config.cs:3-8`),
  `M365EndpointSchema.Parse` (`M365EndpointSchema.cs:15-45`: https, Microsoft-owned host, no credentials/query/fragment,
  trailing slashes stripped), `GhcpConfigKeyRegistry` parses `m365` at `:115` (`AppliedInThisBuild = false`) and
  `ParseM365` at `:233-280`; unknown sub-keys are retained in `Extensions`. `M365ConfigurationTests` has 12 cases
  (10 `InvalidEndpoint` arguments plus valid-object and reserved-name cases). `ConfigFileStore` (`ConfigFileStore.cs:17-96`)
  has `WriteFieldAsync`/`UpdateFieldAsync`, exact-lexeme preservation and per-path serialization; `ConfigFileStoreTests`
  has 22 cases.
- **Merged 0013a routing surface.** `AccountTargetKind { Github, M365 }` (`AccountTargetKind.cs`),
  `AccountRoutingCompiler.ReservedM365Target = "m365"` (`AccountRoutingCompiler.cs:10-13`) and the reserved-target
  refusal in `RoutedAccountStartup.Prepare` (`RoutedAccountStartup.cs:48-57`, specifically `:52`) and
  `M365NotAvailableMessage`; `AccountRuntime` (`AccountRuntime.cs:17-43`) has bearer/catalog/queue/dispatcher/limiter/
  guard and `ResponsesEmulator`; `ModelCatalog` (`ModelCatalog.cs:16-208`) is GitHub-`/models`-specific and
  `ModelResolver` (`ModelResolver.cs:12-61`) maps Claude families via global `ModelFallbackSelection`.
  `AccountRoutingRouteTests` has 25 cases, including `ExplicitRoutingRefusesM365TargetUntilGoal0019b` (`:398`).
- **Merged header/dispatch surface.** `CopilotHeaders` (`CopilotHeaders.cs:10-63`) emits the GitHub/Copilot identity
  set; `UpstreamBearer` (`UpstreamBearer.cs:5-31`) is `(ApiBase, Token, ExpiresAt)`; `UpstreamDispatcher` applies
  `CopilotHeaders.Apply` at `:719` and refreshes after 401 at `:287-326`; `CopilotBearerUnavailableException`
  maps to 500 at `ProxyErrorMapping.cs:46-49`; `LoopbackPeer.IsLoopback` (`LoopbackPeer.cs:7-28`) treats null and
  non-loopback as false; `ErrorDialect.ForPath` exists in `Kernel/ErrorDialect`.
- **0013b merged surface.** `ConfigFileStore` preserves unknown top-level lexemes; `AccountRegistry` owns the journal,
  transaction, snapshot and publish/republish (dashboard mutations and `AccountManagementMutationTests` moved to 0016).
  The `m365`-specific `ConfigFileStore` merge, `AccountRegistry` M365 methods and `persistOrFail` messages are not
  merged and are this goal's section F.
- **Not merged.** Goal 0016 (dashboard API, guard, CORS, overview, account mutation transaction and the moved
  account-mutation cases) is Provisional. This goal consumes its guard/transaction/contract surface and adds only
  the M365 routes/projection/mutations; it does not reimplement 0016.

## Reference map (pinned `039b0e2f`; ghc-proxy `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f`)

| Behaviour | ghc-proxy reference | ghcp starting point / change |
|---|---|---|
| Endpoint allowlist, built-ins, default | `src/lib/m365-endpoints.ts:3-49`, `docs/design/m365-upstream.md:22-40` | `M365EndpointSchema.cs:15-45` (exists); `M365TargetEndpoints` adds built-ins/default |
| Gateway header set and UUIDs | `src/clients/m365-upstream.ts:205-224` (`M365_ANTHROPIC_VERSION` `:17`, `M365_API_VERSION` `:18`) | `CopilotHeaders.cs:10-63` (GitHub only); new `M365Headers` |
| Catalog fetch, normalize, drop, 10 s timeout | `src/clients/m365-upstream.ts:23-190`, `docs/design/m365-upstream.md:96-140` | `ModelCatalog.cs:16-208` (GitHub loader); new `M365Catalog` + source seam |
| Static fallback and Claude family maps | `src/clients/m365-upstream.ts:46-51,171-190`, `docs/design/m365-upstream.md:134-160` | `ModelResolver.cs:12-61`; new `M365CatalogFallbacks` |
| Credential bounded cause and 401/no-refresh | `src/clients/m365-credential.ts:34-55`, `src/clients/copilot-client.ts:157-160` | `M365BrokerCredential.cs:6-58`, `M365FailureText.cs:78-86`; adapter added here |
| Token acquisition and account precedence | `m365-upstream.ts:108-119`; `docs/design/m365-upstream.md:191-205` | `M365BrokerOptions.cs:3-43`, `M365BrokerCredential.cs:46-58`; config/start binding here |
| Target gates, peer, allowlist, 503 reacquire | `src/lib/target-gates.ts:20-82`, `docs/design/m365-upstream.md:263-311` | `LoopbackPeer.cs:7-28`, `ErrorDialect`; new `M365TargetGate` |
| M365-only bind and `--host` warning | `src/start.ts:179,203-262,586-588`, `docs/design/m365-upstream.md:267-277` | `StartCommand.cs`, new `M365TargetGateBind` |
| `m365` config schema and merge | `src/lib/config.ts:63-68,126-131,289-292` | `M365Config.cs`, `GhcpConfigKeyRegistry.cs:115,233-280`, `ConfigFileStore.cs:17-96` |
| Routing/start acceptance | `src/start.ts:469-485`, `src/lib/account-routing.ts` | `RoutedAccountStartup.cs:48-57` (`M365NotAvailableMessage` removed), `AccountRoutingCompiler.cs:10-13` |
| Dashboard M365 projection | `src/routes/dashboard/m365.ts:42-154`, `src/routes/dashboard/handler.ts:280-303` | new `DashboardM365`; 0016 overview/contract surface |
| Dashboard M365 routes/schemas | `src/routes/dashboard/route.ts:97-107,178-262` | new `DashboardM365` routes under 0016 guard |
| Registry M365 register/configure/remove | `src/accounts/manager.ts:367-523,560-568` | `AccountRegistry.cs` (0016 transaction/journal); M365 methods added here |
| Smoke/evidence conventions | n/a (reference only) | `harness-and-ci.md:129-145`, `0013b` evidence layout |

## Scope

### A. M365 target, catalog and routing (`src/Ghcp/Features/M365Target/`)

New slice `M365Target` (names are contract; file name == type name, one top-level type per file):

- `M365TargetEndpoints` — `Default = https://loki.delve.office.com/api/v1/llmapi`; built-ins are default,
  `https://df.loki.delve.office.com/api/v1/llmapi`, `https://msit.loki.delve.office.com/api/v1/llmapi`; selected
  endpoint is config `endpoint` or default; served endpoint list is built-ins + saved `endpoints` + selected,
  deduplicated in first-seen order. Endpoint validation continues to use `M365EndpointSchema`; no second URL parser.
  The endpoint base used on the wire is the selected endpoint with one trailing slash.
- `M365Catalog` — target catalog source over `<selected endpoint>/models` (`GET`, through the target's
  `UpstreamDispatcher` and `M365BrokerCredential`; no GitHub host or catalog call). Parses the gateway `data` array
  through source-generated STJ, drops entries with no `/v1/messages` or `/responses` endpoint, filters each entry's
  `supported_endpoints` to those two, drops entries left empty, and synthesizes `CopilotModel` with:
  `vendor` = lowercased publisher (default `anthropic`), `capabilities.family` = id, tokenizer `cl100k_base`,
  `limits.max_output_tokens = 128000` only when `/v1/messages` is advertised (GPT models advertise no output
  ceiling), `limits.max_context_window_tokens`/`max_prompt_tokens` from gateway `capabilities.limits` when present
  (fallback entries carry `1000000`), `supports.tool_calls`/`parallel_tool_calls`/`streaming = true`, and
  `supports.reasoning_effort` when the gateway lists it. Empty normalized catalog throws
  `M365 model catalog returned no /v1/messages or /responses models`. A 10 s catalog timeout matches ghc-proxy.
- `M365CatalogFallbacks` — static verified Messages catalog (`claude-opus-5.5`, `claude-opus-5`, `claude-sonnet-5.5`,
  `claude-sonnet-5`, `claude-haiku-5.5`) with `max_output_tokens = 128000`; only `5.5` entries advertise the 1M
  context window. GPT ids appear only from a live catalog. Family fallback map is exactly
  `claude-opus-* -> claude-opus-5.5`, `claude-sonnet-* -> claude-sonnet-5.5`, `claude-haiku-* -> claude-haiku-5.5`.
- `M365TargetState` — per-target availability (`Ready` or `Unavailable` with bounded `Cause`), selected account
  identity (`username`, `tenant`), token expiry, and catalog/model snapshot. No token is stored in the projection or
  logged.
- `M365Target` — per-runtime composition object used by `AccountRuntime`: selected endpoint, `M365BrokerCredential`,
  `ModelCatalog` (target-neutral source seam, below), `M365TargetState`, `InitializeAsync`, and dashboard read
  helpers (`Models`, model count, serving backend, install state via `GetInstallState` only). `AccountRuntime` gains
  `M365TargetState? M365` and `ModelResolver` uses `TargetKind == M365` to apply `M365CatalogFallbacks` instead of the
  GitHub fallback config.
- `M365TargetInitializer` — process/runtime single-flight initialization: acquire token through the credential,
  load catalog through the selected endpoint, publish ready state; broker failure publishes `Unavailable` with the
  bounded cause and does not crash the process; catalog 401/403 retains `Unavailable` and reports
  `M365 model catalog request failed with <status>; select a work account with gateway access and a Copilot
  subscription`; other transient discovery failures publish the static fallback so verified Claude models remain
  usable. `M365Target` is constructed only for `AccountTargetKind.M365`; GitHub runtimes keep their existing code path.
- `ModelCatalog` target-neutral source seam: add `IModelCatalogSource` + `ModelCatalogLoadResult` in the ModelCatalog
  slice (or equivalent minimal internal seam), with the existing GitHub `/models` loader as the default source and
  `M365Catalog` supplying the M365 loader/normalizer. `ModelCatalog(UpstreamDispatcher, IUpstreamBearerSource)` keeps
  its current behavior for all existing tests; `M365Target` constructs its catalog with the M365 source. No
  `M365Target -> ModelCatalog -> M365Target` cycle: `M365Target -> ModelCatalog`, `ModelCatalog` knows only its
  slice-owned source abstraction.
- `RoutedAccountStartup`/`RoutedHostingFactories` build an M365 runtime for compiled `AccountTargetKind.M365`
  (including the reserved `m365` target): endpoint from `M365Config.Endpoint`/default, `M365BrokerOptions` from
  config + start flag, M365 bearer source, M365 catalog, same admission/recovery/limiter/guard wiring as GitHub
  targets. `M365NotAvailableMessage` and the `:52` refusal are removed; mixed routing keeps GitHub runtimes unchanged.
  A broken M365 broker sets that target unavailable; it never fails GitHub targets.
- **Config snapshot and hot update.** `M365Target` accepts updated `M365BrokerOptions` through
  `M365BrokerCredential.UpdateOptions`; selector changes repin through existing `:50` reset. Endpoint changes are
  applied by replacing the runtime (`DashboardM365`/`AccountRegistry` rebuild), leaving in-flight requests on the old
  runtime; persistent endpoint choices survive target removal and broker changes.

### B. Wire profile, headers, dispatch and error dialect

- Add `UpstreamHeaderProfile { Copilot, M365 }` (Kernel `UpstreamCredentials`) and an optional
  `Profile = UpstreamHeaderProfile.Copilot` on `UpstreamBearer` (constructor parameter/property; existing callers and
  tests keep Copilot without edits). `M365BrokerCredential` returns `UpstreamHeaderProfile.M365`; GitHub sources keep
  the default.
- Add `M365Headers` to the existing `CopilotRequestHeaders` slice (`CopilotRequestHeaders` is already reachable by
  `Any`; this avoids adding an `UpstreamDispatch <-> M365Target` edge). `M365Headers.Apply(HttpRequestMessage, token,
  overlayHeaders)` emits exactly the gateway set:
  - `Authorization: Bearer <token>`, `content-type: application/json`;
  - `anthropic-version: 2023-06-01` (upgrade probe deferred; see versions below);
  - `X-ClientType: Copilot`, `X-ClientFeature: LlmApiProxy`, `X-ClientScenario: Code`, `X-HostPlatform: Windows`,
    `X-Initiator: user`, `X-Llm-Api-Version: 2026-10-16`;
  - fresh random UUIDs per request in `X-ConversationId` and `X-ClientCallId`.
  It emits **no** Copilot/GitHub identity headers (`editor-version`, `editor-plugin-version`, `user-agent`,
  `copilot-integration-id`, `x-github-api-version`, `openai-intent`, `x-vscode-user-agent-library-version`,
  `x-request-id`). Request-specific overlay is limited to the plan header `anthropic-beta` (Messages-native plan
  headers); `X-Initiator`, context and `copilot-vision-*` headers are never overlaid on M365. `CopilotHeaders`
  behavior and Copilot requests are byte-identical.
- `UpstreamDispatcher.SendOnceAsync` selects `M365Headers.Apply` when the acquired bearer profile is M365, otherwise
  `CopilotHeaders.Apply`; request path/base comes from `bearer.ApiBase` (`<selected endpoint>/v1/messages` or
  `/responses`), and `CopilotHttpVersion` behavior is unchanged for GitHub. M365 upstream 401 is returned as is:
  `M365BrokerCredential.RefreshAfterUnauthorizedAsync` returns `null`, so no broker re-acquire and no replay occur
  (`copilot-client.ts:157-160`). Only 429/529 replay policy remains as for every completion endpoint.
- Refusals emitted by the gate use `ErrorDialect.ForPath` on the normalized path: `/v1/messages` and
  `/v1/messages/count_tokens` get the Anthropic envelope; `/responses`, `/v1/responses` and other paths get the
  OpenAI envelope. One trailing slash is removed before the dialect rule (`/v1/messages//` is not a Messages path).
  Statuses/messages are exactly section D. Unknown hostname 421 keeps the existing dialect rule.
- Version policy: ship `anthropic-version: 2023-06-01` and `X-Llm-Api-Version: 2026-10-16`, matching ghc-proxy
  `m365-upstream.ts:17-18`; the activation probe cannot run without an owner broker account. Record the date and
  "probe deferred" in `canonical-ir.md` at implementation (0006 precedent). No `2026-10-21` request actions are added
  by this goal.

### C. Credential adapter (`M365BrokerCredential`)

- `M365BrokerCredential` implements `IUpstreamBearerSource` (`CurrentToken` returns the cached token string or null,
  never triggering a call). `GetBearerAsync` calls `TokenAsync`; on success returns `UpstreamBearer` with
  `ApiBase = selected endpoint` (trailing slash normalized by `UpstreamBearer`) and M365 profile; on failure records
  `M365TargetState` unavailable with a cause bounded to **400 characters** (prefix of the result's class 2/3 hint +
  per-backend entries; the hint is at most ~100 characters and is always kept; a test with two 600-character backend
  entries asserts the full hint and total <= 400), throws `UpstreamTargetUnavailableException` (new Kernel exception
  with `Cause`), and does not log the token. `GetInstallState`/`StatusAsync`/`AccountsAsync`/`SignInAsync` are
  passed through; the dashboard read path does not acquire a token or probe accounts, and reads only the local
  `GetInstallState` state.
- `RefreshAfterUnauthorizedAsync` returns `null` (no re-acquire, no replay, no state change). `UpdateOptions` is the
  existing 0019 method; a selector change resets identity/flight and re-resolves the pin on the next acquisition;
  `authBackends`, account, UPN and endpoint inputs obey section E precedence. Token expiration uses 0019's 5-minute
  refresh skew and single-flight cache.
- `UpstreamTargetUnavailableException` maps in `ProxyErrorMapping` to `ProxyErrorKind.LocalRefusal`, status 503,
  message `The Microsoft 365 target is unavailable: <cause>` (cause bounded/redacted by 0019's text rules), no
  `Retry-After`. The gate also maps an unavailable target state to the same 503 envelope/dialect before dispatch.
- On non-Windows, `UnsupportedM365TokenBroker` (already registered by 0019) supplies `Unavailable` with
  `M365 requires the Windows token broker`; no `OperatingSystem.Is*` check is added outside `Platform/`.

### D. M365 target gates and bind (`src/Ghcp/Features/M365TargetGate/`)

New slice `M365TargetGate`, with `M365TargetGateMiddleware`, `M365TargetGatePolicy` and `M365TargetGateBind` (endpoint
middleware wiring through the existing slice pattern; tests inject it via the Host fixture):

- The gate applies only when the selected target's `TargetKind == M365`; GitHub targets are untouched.
- **Peer check (before path checks).** Loopback peer only, using `LoopbackPeer.IsLoopback(HttpContext.Connection.
  RemoteIpAddress)`; null, non-loopback and IPv4-mapped non-loopback fail closed with 403
  `The Microsoft 365 target is reachable from the local machine only.` The gate also covers the base hostname and
  `127.0.0.1` alias when `m365` is the default target. No peer-address trust from headers.
- **Path allowlist** after normalizing one trailing slash: `/v1/messages`, `/v1/messages/count_tokens`, `/responses`,
  `/v1/responses` are inference; `/`, `/health`, `/models`, `/v1/models`, `/dashboard`, `/dashboard/*` are
  non-inference and continue to their own handlers/guard. Every other path (Chat Completions, Responses resources
  such as retrieve/delete/`input_items`/`input_tokens`, Embeddings, Decisions, `/token`, `/usage`, unknown paths)
  returns 400 `The Microsoft 365 target serves the Anthropic Messages endpoint and Responses creation only; use
  /v1/messages or /v1/responses.` `/token` is refused so the Microsoft bearer is never exposed to a local caller;
  `/usage` is refused because it would call GitHub quota without a GitHub credential.
- **Availability.** On inference paths, if target availability is `Unavailable`, invoke initialization once
  (single flight through the credential/broker) to allow a recovered broker to restore service; if still not ready,
  return 503 `The Microsoft 365 target is unavailable: <cause ?? unknown cause>` with the path's dialect and no
  `Retry-After`. A ready target proceeds. Non-inference paths never trigger token acquisition.
- **M365-only bind.** When the process routing has only the M365 target (`--upstream m365`), bind `127.0.0.1`
  regardless of `--host`; a non-loopback `--host` emits
  `Ignoring --host "<raw>": an M365-only target listens on 127.0.0.1 because its credential is bound to this machine.`
  A loopback `--host` emits no warning. Mixed routing (GitHub + M365) keeps the configured bind host; the peer gate
  still protects M365 requests. Bind logic lives in `M365TargetGateBind` and is called from start/hosting.
- **Route coverage test invariant.** The 24 `M365TargetGateTests` cases include an allowlist check for every registered
  route in the Host endpoint map: new routes are refused unless deliberately added to the allowlist.

### E. Config, CLI, start and `ghcp m365`

- `M365Config` gains typed `IReadOnlyList<string>? AuthBackends`; `Extensions` keeps only unknown sub-keys (including
  future keys). `GhcpConfigKeyRegistry.ParseM365` parses `authBackends` when present, defaults to
  `["winrt","msal"]`, preserves configured order, and hard-fails with `config.json m365 is invalid: <message>`:
  - non-array: `expected an array for m365.authBackends`;
  - non-string entry: `m365.authBackends entries must be strings`;
  - empty array: `m365.authBackends must not be empty`;
  - unknown/whitespace/non-lowercase: `m365.authBackends accepts only winrt and msal, in lowercase and without
    whitespace.`;
  - duplicate: `m365.authBackends contains duplicate backend '<name>'.`
  `m365` becomes applied in this build (`GhcpConfigKeyRegistry.cs:115` `true`). Existing `M365EndpointSchema` invalid
  endpoint behavior and messages stay unchanged.
- Binding: `M365BrokerOptions` = `AuthBackends` (config list/default), `MscAuthAccount` (`--msc-auth-account`),
  `Account` (`m365.account`), `Upn` (`m365.upn`). Precedence for selection is `--msc-auth-account` > `m365.account`
  > `m365.upn` > unique broker account; `M365BrokerOptions.Validate()` remains the CLI validation path. Config
  validation errors fail `start`/`auth`/`check-usage` with the existing `config.json m365 is invalid` prefix on every
  OS (D11), before any broker call.
- `start --upstream`: default `github`; `m365` selects an M365-only routing table with reserved default target
  `m365`, hostname `m365.localhost`, default client base `localhost`; any other value falls back to `github` like
  ghc-proxy `start.ts:179`. `--upstream m365` requires no GitHub credential (no `--github-token`/env rejection) and
  ignores GHE/account credentials; a valid `["winrt","msal"]` on Linux/macOS starts with unavailable target
  `M365 requires the Windows token broker` (never exits for missing broker). `--msc-auth-account` and
  `m365.*` apply in both start modes. An M365 initialization failure marks unavailable and leaves health/routing up;
  GitHub startup fail-fast behavior is unchanged. Mixed routing builds GitHub targets and the M365 target together;
  `accountRouting` with `target "m365"` is accepted without a GitHub credential (the `RoutedAccountStartup.cs:52`
  refusal and `M365NotAvailableMessage` are removed).
- `ghcp m365` (`M365Command`) keeps its existing subcommands and flag precedence; when config is available it binds
  config `m365.authBackends`/`account`/`upn` and lets explicit `--auth-backends`/`--account`/`--msc-auth-account`
  override them. No flag or config writes a token; no `--show-token` for M365.
- `config.json` persistence of `m365` is section F; reading/writing through `ConfigFileStore` must preserve unknown
  top-level lexemes and unknown sub-keys.

### F. Config merge, account registry and dashboard API (requires 0016)

These rows land only after 0016's merge, using its dashboard guard, STJ projection contracts, account mutation
transaction/journal, snapshot and publish/republish. `DashboardM365` is the new slice; it consumes `M365Target`
through the existing slice edges.

**F1. `ConfigFileStore.UpdateM365Async` (moved from 0013b).**

- Signature: `UpdateM365Async(M365ConfigUpdate? update, bool failOnReadError, CancellationToken ct)` where
  `M365ConfigUpdate` carries optional `Account`/`Upn` (string, with null meaning clear), `Endpoint`/`Endpoints`
  (validated `M365EndpointSchema`) and `AuthBackends` (optional list). `update == null` removes the top-level `m365`
  key.
- Read the stored raw `m365` object; merge known properties in place (replace an existing property without moving it),
  append a missing property, remove a stored property when the update value is JSON `null`; preserve all untouched
  properties, **including unknown sub-keys such as `authBackends`**, and all other top-level key lexemes/order.
  Serialize with the existing `ConfigFileStore` 2-space LF/no-trailing-newline writer.
- Validate the merged known fields, including the Microsoft-host endpoint allowlist and `authBackends` validation,
  before writing; an invalid merged object throws `ConfigFieldException` (`config.json m365 is invalid: ...`) and
  leaves the file byte-identical. Read errors obey `failOnReadError` as existing `UpdateFieldAsync`; no silent
  overwrite on a hard-fail read.
- The moved mutation (r2 `c05`): mutating the stored-object parse/merge to reconstruct only typed known fields drops
  the unknown `authBackends` sub-key and must fail the preservation test.

**F2. `AccountRegistry` M365 mutation methods and persist messages (moved from 0013b).**

- Methods: `RegisterM365TargetAsync`, `RemoveM365TargetAsync`, `ConfigureM365TargetAsync`, `PersistM365TargetAsync`
  plus shared `M365TargetInput`/`M365TargetUpdate` parsing. Each runs
  through 0016's existing mutation serialization/journal transaction; routing and `m365` settings persist atomically;
  publish/republish rules match 0016 (register warms the new runtime after commit; configure restores the previous
  committed snapshot and table on failure; remove keeps in-flight requests on the old runtime; endpoint save while
  unregistered is allowed without adding a target, while account/hostname/register require registration where
  ghc-proxy does).
- Exact errors: `Invalid M365 target settings.` (400), `The M365 target is already registered.` (409),
  `The M365 target is not registered.` (404), `The M365 target is the only target and cannot be removed.` (409),
  `Choose another default target before removing the M365 target.` (409), `This process cannot persist target
  changes.` (409); hostname conflicts use the existing 409 hostname messages and `parseHostname` 400.
- Exact `persistOrFail` failure messages: `Could not update the M365 target.`, `Could not register the M365 target.`,
  `Could not remove the M365 target.` A failed publish restores the previous snapshot/journal exactly (tested).
- `DELETE /dashboard/api/accounts/:accountName` with `accountName == "m365"` routes to M365 removal (0016's delete
  route); removing M365 never deletes a Windows/WAM account. Registering is reserved: GitHub credential/routing paths
  still reject the name `m365`.
- Runtime effects: account/UPN/`authBackends` changes call `M365BrokerCredential.UpdateOptions` (selector change
  repins; `authBackends` changes are applied to the next chain pass); endpoint changes rebuild the M365 runtime and
  catalog, leaving in-flight requests on the previous runtime; hostname change updates routing only. A blank account
  registration clears saved `m365.account` and returns to `--msc-auth-account`/`upn`; explicit `--msc-auth-account`
  is never written to `config.json`.

**F3. Dashboard routes (`DashboardM365`).**

- `GET /dashboard/api/m365` projection: `registered`, `endpoint`, `endpoints` (built-ins + saved + selected,
  deduplicated), optional `hostname`, `account`, `username`, `tenant`, `tokenExpiresAt`, `modelCount`, `models`,
  `availability` (`ready` or `unavailable` with bounded cause), `routing` rows (`target`, `hostname`, `kind`,
  `isDefault`), `client` (`baseUrl`, `model`), `onboarding` (`available` or `unavailable` with reason for a process
  without account management), plus ghcp-only `servingBackend` (`LastServingBackend`) and `installState`
  (`M365BrokerCredential`/`GetInstallState` only, no broker call). `client.model` prefers the first
  `/v1/messages`-capable catalog model, then the first model, then `claude-opus-5.5`. Unregistered projection
  reports `registered:false`, defaults and `modelCount:0`, `models:[]`, routing table rows, and does not acquire a
  token.
- `POST /dashboard/api/m365/probe` — readiness/platform/helper/account probe through the credential/broker (no WAM
  unless explicitly required; fake brokers in tests). `POST /dashboard/api/m365/sign-in` — body
  `{upn?: non-empty}` strict schema; invalid body 400 `Invalid M365 sign-in request.`; calls `SignInAsync` only on
  explicit action, returns identity fields without tokens, leaves selected account unchanged until configured;
  broker failure maps 502 with the broker message. `POST /dashboard/api/m365/register` (body
  `{account?: string|null, hostname?: non-empty, endpoint?}`, strict) invalid -> 400 `Invalid M365 target payload.`;
  returns the updated projection. `POST /dashboard/api/m365/account` (same schema, `account` only; invalid -> 400
  `Invalid account selection payload.`), `POST /dashboard/api/m365/hostname` (requires `hostname`; invalid -> 400
  `Invalid hostname payload.`), `POST /dashboard/api/m365/endpoint` (body `{endpoint, endpoints?}`, strict; invalid ->
  400 `Invalid M365 endpoint payload. Use an HTTPS URL on a Microsoft host without credentials, query, or fragment.`).
  All mutations use 0016's dashboard guard/CORS/base headers and return the projection.
- Overview endpoint: M365 target reports quota `not_applicable`; identity/tenant come from M365 account metadata, not
  GitHub login; GitHub quotas/identity are unchanged for GitHub targets. It does not expose tokens or call GitHub
  quota for M365. `DashboardM365` routes are registered in the same dashboard route table as 0016's overview/routes
  and participate in its loopback guard and `Cache-Control: no-store` headers.

### G. Fixtures, mock, smoke, harness and evidence

- Codec fixtures under `tests/Ghcp.CodecTests/Fixtures/M365Target/`:
  - `m365-oracle.json` (sanitized ghc-proxy-derived header/catalog/fallback/paths/version expectations, pinned
    `ee0b3d56`; no tokens or account identifiers);
  - `manifest.json` (sha256 of every fixture, reference commit, generator inputs/outputs).
  The normalization oracle is generated by `probes/generate-m365-oracle.ts` from the pinned ghc-proxy files and is
  compared byte-for-byte by `M365TargetProvenanceTests` and `M365CatalogTests`.
- Host tests use the in-process mock and a fake `IM365TokenBroker`; no test or smoke check calls WAM or
  `login.microsoftonline.com`. `HostFixture` gains head-only options for a prebuilt M365 runtime/fake broker, peer
  identity (loopback/non-loopback), and a route-list hook; existing GitHub tests keep default behavior. Mock
  endpoint mapping for M365 paths is handled by the Host fixture's primary-handler rewrite to the existing mock
  paths (`/api/v1/llmapi/models`, `/api/v1/llmapi/v1/messages`, `/api/v1/llmapi/responses`), so
  `MockEndpointMap` behavior for GitHub is unchanged.
- Smoke checks (3, names exact; `SmokeM365.fs`, called from `Smoke.fs`; recorded in
  `docs/evidence/0019b-m365-target/smoke-expected.json`):
  1. `Goal 0019b m365 config validation` — all RIDs: invalid `m365.authBackends` (`["winrt","winrt"]`,
     `["bogus"]`, `[]`, wrong type) exits 1 naming `config.json m365 is invalid`, without WAM.
  2. `Goal 0019b m365 dashboard unregistered` — all RIDs (requires 0016): GitHub mock start in a temp home,
     `GET /dashboard/api/m365` -> 200 with `registered:false`, default endpoint/built-ins, `modelCount:0`, no broker
     token acquisition.
  3. `Goal 0019b m365 routing gate and bind` — non-Windows RIDs (the smoke runner skips this check on Windows so WAM
     is never touched; `SmokeExpectedTests` filters it on win-x64/win-arm64): start with `--upstream m365` and a
     loopback/non-loopback-looking host; listener binds `127.0.0.1`; non-loopback-host warning text; `GET /health`
     200; `POST /v1/messages` 503 with `M365 requires the Windows token broker`; `POST /v1/responses` resource path
     400; `GET /token` and `GET /usage` 400 with the refusal message; `/v1/messages` dialect Anthropic,
     `/responses` dialect OpenAI.
- Evidence layout (0002c/0002e):
  - `docs/evidence/0019b-m365-target.md`;
  - `docs/evidence/0019b-m365-target/count-thresholds.json` and `smoke-expected.json`;
  - `docs/evidence/0019b-m365-target/mutations/<id>.{json,red.trx,green.trx}` (schema 2 descriptors; one mutation per
    run, one physical line, restored byte-for-byte; red/green class-scoped TRX);
  - `docs/evidence/0019b-m365-target/probes/`: `oracle-run.ts`, `generate-m365-oracle.ts`,
    `parse-count-thresholds.ts`, `parse-mutation-plan.ts`, `check-generators.ts`, manifests (`*.manifest.json`),
    extracted JSON (`count-thresholds.oracle.json`, `mutation-plan.json`, `generators.check.json`, `*.out.txt`);
  - local/CI judgment artifacts: `artifacts/counts/0019b/<project>/<rid>/`, `artifacts/0019b/gate.json`,
    `artifacts/0019b/smoke.json`, `artifacts/0019b/base/` (base-red TRX and smoke JSON).
  - No receipt in `evidence-clauses`; no other goal's evidence tree is edited. `GitHub`-only evidence remains
    byte-identical.
- Harness-restraint: no new package, no new guard, no new `evidence-clauses`, no `--goal` parameter, no `bench`
  scenario. No new NamingGuard roots (fixture roots mirror the slice names `M365Target`, `M365TargetGate`,
  `M365BrokerCredential`, `DashboardM365`).

### Scope coverage surfaces

`tests/Ghcp.CodecTests/Fixtures/M365Target/scope-coverage.json` names each surface below with the class or smoke
check that covers it; `M365TargetMatrixCoverageTests` asserts every surface appears once, every referenced class
has the threshold in the table below (or is an existing fixture class), and every smoke name matches
`smoke-expected.json`.

| Surface | Coverage |
|---|---|
| S1 endpoint allowlist, default and three built-ins | `M365ConfigurationTests.InvalidEndpoint(...)`, `M365TargetGateTests` endpoint rows, `M365CatalogTests` endpoint-selection rows |
| S2 catalog fetch, normalize, drop/filter, limits, reasoning effort, empty error, 401/403 | `M365CatalogTests`, `M365TargetTrafficTests` catalog rows |
| S3 static fallback and Claude family rewrites | `M365CatalogTests`, `M365ModelResolutionTests` |
| S4 M365 header set, absent Copilot headers, UUIDs, version fallback, overlay | `M365HeaderTests`, `M365TargetTrafficTests` header rows |
| S5 credential adapter, 400 cause, 401 passthrough, `ApiBase`, repin, availability | `M365TargetCredentialAdapterTests`, `M365TargetTrafficTests` |
| S6 Messages native + Responses traffic, Messages-on-GPT translation, no Chat call | `M365TargetTrafficTests` |
| S7 gates peer/path/dialect/unavailable reacquire/non-inference no-acquire | `M365TargetGateTests`, `M365TargetGateRouteTests` |
| S8 M365-only bind/host warning, config/flag precedence, `--upstream`, CLI, non-Windows unavailable | `M365TargetStartTests`, smoke check `Goal 0019b m365 routing gate and bind`, smoke check `Goal 0019b m365 config validation` |
| S9 `ConfigFileStore` merge, registry messages/rollback, dashboard routes/projection, overview quota | `ConfigFileStoreTests`, `M365DashboardApiTests`, smoke check `Goal 0019b m365 dashboard unregistered` |
| S10 fixtures/probes/oracles, thresholds, mutation plan, provenance, matrix coverage | `M365TargetThresholdsTests`, `M365TargetMutationPlanTests`, `M365TargetProvenanceTests`, `M365TargetMatrixCoverageTests` |

## Filtered counts (R-COUNTS)

Thresholds are exact case counts from TUnit TRX (method + parameterized argument rows). The contract's 210 cases are
113 Codec + 97 Host.

| Class | Project | Threshold | Composition |
|---|---|---|---|
| `ConfigFileStoreTests` | `Ghcp.CodecTests` | 25 | existing 22 + 3 moved `m365` merge rows |
| `M365ConfigurationTests` | `Ghcp.CodecTests` | 19 | existing 12 (10 `InvalidEndpoint` args + 2) + 7 new `authBackends`/binding rows |
| `M365CatalogTests` | `Ghcp.CodecTests` | 18 | 5 normalize, 4 fetch, 3 static fallback, 3 family fallback, 3 error/access-denied |
| `M365HeaderTests` | `Ghcp.CodecTests` | 12 | 5 gateway set/exclusions/UUID, 2 version fallback, 2 overlay, 3 catalog header request |
| `M365ModelResolutionTests` | `Ghcp.CodecTests` | 10 | 3 Claude families, 2 exact/normalized, 2 GPT/unknown, 3 Messages/Responses/output-format scope |
| `M365TargetGateTests` | `Ghcp.CodecTests` | 24 | 8 path allowlist/refusals, 4 loopback/null, 4 unavailable/reacquire, 4 error dialect, 4 route-map/bind policy |
| `M365TargetThresholdsTests` | `Ghcp.CodecTests` | 1 | `ThresholdsMatchContract` |
| `M365TargetMutationPlanTests` | `Ghcp.CodecTests` | 1 | `EveryRowHasIdAndCaught` |
| `M365TargetProvenanceTests` | `Ghcp.CodecTests` | 1 | fixture/probe manifest closure and SHA checks |
| `M365TargetMatrixCoverageTests` | `Ghcp.CodecTests` | 2 | S1-S10 surface closure vs thresholds/smoke, design rows vs goal |
| `M365TargetCredentialAdapterTests` | `Ghcp.HostTests` | 18 | token exchange, profile, ApiBase, 400 hinge/hint, 401 no replay, options repin, endpoint/availability |
| `M365TargetTrafficTests` | `Ghcp.HostTests` | 20 | Messages native, Responses, GPT via Messages translation, 401/403/400 passthrough, headers, catalog |
| `M365TargetGateRouteTests` | `Ghcp.HostTests` | 18 | peer 403, path 400 incl `/token`,`/usage`, resources, unavailable 503/reacquire, dialect, bind |
| `M365TargetStartTests` | `Ghcp.HostTests` | 20 | config/flag binding, precedence, `--upstream m365`, non-Windows unavailable, bind warning, routing acceptance |
| `M365DashboardApiTests` | `Ghcp.HostTests` | 21 | projection, probe/sign-in/register/account/hostname/endpoint, failures/rollback, delete, overview quota |

Sum: Codec `25 + 19 + 18 + 12 + 10 + 24 + 1 + 1 + 1 + 2 = 113`; Host
`18 + 20 + 18 + 20 + 21 = 97`; grand total `113 + 97 = 210`.

`probes/parse-count-thresholds.ts` parses the single table above (header exactly `Class | Project | Threshold |
Composition`) with mdast + GFM and writes `probes/count-thresholds.oracle.json` as
`[{class, project, threshold}]`. `M365TargetThresholdsTests` asserts `count-thresholds.json` equals the oracle entry
for entry. `M365TargetMutationPlanTests` parses the mutation table below and the evidence mutation table and asserts
all 22 rows have unique ids, every result is `caught`, and red/green logs exist; `not run` is not allowed (every
target is under `src/`). `M365TargetMatrixCoverageTests` asserts the class thresholds sum to 210, the S1-S10
coverage table above matches `scope-coverage.json`/thresholds/smoke names with no unclaimed surface, and the
design-doc row list matches the implementation PR's edits.

## Verification and mechanical Done-when

**Shared clauses.** Every item uses these clauses.

1. **Gate and CI.**
   `dotnet fsi build.fsx gate --group all --json` (local env `NuGetAudit=false`, `CI`/`GITHUB_ACTIONS` unset,
   `DOTNET_CLI_TELEMETRY_OPTOUT=1`, `TESTINGPLATFORM_TELEMETRY_OPTOUT=1`) passes on all tier-1 RIDs. `ci.yml` adds one
   step immediately after the 0013b capture step (`ci.yml:199-202`) and before `Verify CLI zero-match processes`:
   `dotnet fsi build.fsx trx-counts --capture --trx artifacts/counts/0019b --thresholds
   docs/evidence/0019b-m365-target/count-thresholds.json` with `GHCP_CI_CODE_COMMIT` set. No existing capture step
   is reordered. The step fails on missing/malformed TRX, failed tests, missing threshold, or extra class rows.

2. **Filtered counts (R-COUNTS).** On the head, each class threshold in the table passes on win-x64, linux-x64 and
   osx-arm64 tier-1 (and tier-2 where built), with `@failed=0`, `@executed=@passed`. `--capture` uses
   `/*/*/<Class>*/*`; no non-0019b class is matched by a 0019b threshold. The oracle, thresholds, mutation-plan,
   provenance and matrix-coverage tests above are the judging artifacts; they use STJ and `XDocument`, never console
   scraping. `M365TargetProvenanceTests` checks `m365-oracle.json`/`manifest.json` SHA256 and the pinned commit
   `ee0b3d56`; probes regenerate byte-identically with `check-generators.ts`.

3. **Base-red on `039b0e2f` (re-pin F on 0016 merge).** Commands use the TRX/XDocument or smoke JSON judgment, not
   console text; environment as clause 1. On base `039b0e2f`:
   - New Codec classes (`M365CatalogTests`, `M365HeaderTests`, `M365ModelResolutionTests`, `M365TargetGateTests`,
     `M365TargetThresholdsTests`, `M365TargetMutationPlanTests`, `M365TargetProvenanceTests`,
     `M365TargetMatrixCoverageTests`) match zero tests: run with
     `--results-directory artifacts/0019b/base --report-trx --report-trx-filename base-<class>.trx`, expect exit 8
     (or zero-test TRX with `Counters/@total = 0`). On head each has the threshold above and `@failed = 0`.
   - `ConfigFileStoreTests` exists on base with `@total = 22`; the 3 new row names (`M365UpdateMergesKnownProperties...`,
     `M365UpdateClearsNullProperty...`, `M365UpdateValidatesMerged...`) match zero tests on base (exit 8) and 3 passed
     on head. `M365ConfigurationTests` exists on base with `@total = 12`; the 7 new row names match zero tests on base
     and pass on head; the existing `InvalidEndpoint` arguments and valid-object case remain 12 total on base (the
     valid-object row is updated for typed `authBackends` at head and still passes).
   - `AccountRoutingRouteTests` exists on base with `@total = 25`; the old refusal test
     `ExplicitRoutingRefusesM365TargetUntilGoal0019b` passes on base; at head the renamed
     `ExplicitRoutingAcceptsM365Target` passes (same 25 total, no test-count change). The base-red artifact for the
     renamed row is the zero-match filter for `ExplicitRoutingAcceptsM365Target` (exit 8) plus the old-refusal pass
     TRX on base.
   - New Host classes match zero tests on base (exit 8): `M365TargetCredentialAdapterTests`,
     `M365TargetTrafficTests`, `M365TargetGateRouteTests`, `M365TargetStartTests`, `M365DashboardApiTests`.
   - `Smoke.fs` on base reports `ok: true` with no `Goal 0019b ...` checks; the head artifact carries the three exact
     names above with `status:"pass"` (the non-Windows check skipped on Windows by the smoke runner filter while
     `smoke-expected.json` names all three; `SmokeExpectedTests` asserts the Windows filter).
   - Section F (`M365DashboardApiTests`, registry M365 methods, `ConfigFileStore.UpdateM365Async`) cannot run on
     `039b0e2f`; after 0016 merges, re-pin Section H and base-red TRX/evidence to the 0016 merge commit (base has the
     0016 dashboard classes and zero 0019b M365 rows; head adds the 21 dashboard rows plus the 3 store rows).
   - Base `evidence-guard --json` reports `findings: []`; base has no 0019b evidence or frozen entry.

4. **Behavior checks behind the counts.**
   - Endpoint allowlist: reject lookalike hosts (`office.com.attacker.test`), IP literals (loopback/RFC1918/
     link-local/public), credentials, query, fragment, non-https; accept the exact Microsoft hosts, trailing dot,
     whitespace/trailing slash normalization, dedup. Built-ins/default are exact (3 built-ins).
   - Catalog: live-shaped payload of 10 entries (5 Messages Claude, 5 Responses GPT) normalizes to 10; entries with
     `/chat/completions` or no served endpoint are dropped/filtered; empty catalog throws; `reasoning_effort` kept;
     Messages models get `max_output_tokens=128000`; GPT entries get no output ceiling; static fallback has exactly
     the 5 Claude ids and family fallbacks map opus/sonnet/haiku to the `5.5` ids.
   - Headers: exact M365 set, absent Copilot set, distinct UUIDs, overlay only `anthropic-beta`, versions fallback
     `2023-06-01` / `2026-10-16`; Copilot header output unchanged (existing header tests unchanged).
   - Credential/traffic: `ApiBase` = selected endpoint; `CurrentToken` no refresh; failure cause <=400 keeps full
     class 2/3 hint with two 600-char entries; 401 returned without re-acquire/replay; 403 model_not_allowed returned
     unchanged; Messages native + Responses traffic reach `<endpoint>/v1/messages` and `<endpoint>/responses`; GPT
     on Messages follows the existing Responses translation with M365 endpoint/headers; no Chat Completions call.
   - Gates: loopback peer (IPv4/IPv6/mapped) accepted; null/non-loopback 403; all allowed paths pass; `/token`,
     `/usage`, Chat, Responses resources, Decisions, Embeddings, unknown paths 400; unavailable inference triggers one
     single-flight acquisition then 503; recovered broker serves; non-inference paths never acquire; bind rules.
   - Config/start: authBackends invalid/valid, order/default, unknown sub-key preservation, precedence, `--upstream`
     fallback, M365-only no GitHub credential, non-Windows unavailable without exit, warning text exact.
   - Persistence/dashboard: merge in place/append/null remove/absent key remove/unknown sub-key preserve/invalid file
     unchanged; registry register/configure/remove journal + rollback + exact messages; projection fields,
     unregistered defaults, probe/sign-in/register/account/hostname/endpoint payload/errors, client model preference,
     delete route, overview quota `not_applicable`, `servingBackend`/`installState`.
   - No token value appears in logs, errors, dashboard JSON, smoke stdout or evidence.

5. **Smoke.** `dotnet fsi build.fsx smoke --json artifacts/0019b/smoke.json` on each tier-1 RID reports `ok:true`.
   Non-Windows RIDs report all three check names; Windows RIDs report the two OS-neutral checks and omit the
   non-Windows routing/bind check (`smoke-expected.json` lists all three; `SmokeExpectedTests` applies its Windows
   skip list). No WAM or network beyond loopback/mock; egress denied passes.

6. **Test quality (binding).** One mutation id per row below, 22 total, all `caught`/`red`; no `not run` row. Each
   mutation is one physical line under `src/`; placeholders `<...>` are resolved at implementation to the exact
   `<path>:<line>` of the change in that mutation's `<id>.json` (`mutation:{path,line,old,new}`), while numeric
   anchors on existing files are planned targets (the descriptor records the committed line). Proof tests are fully
   qualified TUnit display names; simple methods have no parameter suffix. `not run` may not exceed 0 (all targets
   are under `src/`). Mutate the production copy, never tests/fixtures.

   | Id | Area | Proof test (display name) | One-line mutation |
   |---|---|---|---|
   | a01 | M365 headers | `Ghcp.CodecTests.M365HeaderTests.MessagesHeadersCarryAnthropicVersionFallback` | `src/Ghcp/Features/CopilotRequestHeaders/M365Headers.cs:<anthropic-version>` — send `2026-10-21` instead of `2023-06-01` |
   | a02 | M365 headers | `Ghcp.CodecTests.M365HeaderTests.CarriesXllmApiVersionFallback` | `src/Ghcp/Features/CopilotRequestHeaders/M365Headers.cs:<X-Llm-Api-Version>` — send `2025-10-16` instead of `2026-10-16` |
   | a03 | M365 headers | `Ghcp.CodecTests.M365HeaderTests.OnlyAnthropicBetaPlanHeaderIsOverlaid` | `src/Ghcp/Features/CopilotRequestHeaders/M365Headers.cs:<overlay filter>` — allow the Copilot `X-Initiator` overlay through |
   | a04 | M365 catalog | `Ghcp.CodecTests.M365CatalogTests.DropsEntriesWithoutServedEndpoint` | `src/Ghcp/Features/M365Target/M365Catalog.cs:<served endpoint filter>` — retain `/chat/completions` entries instead of dropping |
   | b01 | Credential bound | `Ghcp.HostTests.M365TargetCredentialAdapterTests.UnavailableCauseIsBoundedTo400KeepingFullHint` | `src/Ghcp/Features/M365BrokerCredential/M365BrokerCredential.cs:<400 bound>` — truncate to 300 or start mid-hint so the full hint is lost |
   | b02 | Credential 401 | `Ghcp.HostTests.M365TargetTrafficTests.M365Upstream401IsReturnedWithoutReacquireOrReplay` | `src/Ghcp/Features/M365BrokerCredential/M365BrokerCredential.cs:<RefreshAfterUnauthorizedAsync>` — return the cached token instead of null, replaying the 401 |
   | b03 | Credential ApiBase | `Ghcp.HostTests.M365TargetCredentialAdapterTests.ApiBaseIsTheSelectedEndpoint` | `src/Ghcp/Features/M365BrokerCredential/M365BrokerCredential.cs:<ApiBase>` — use the default endpoint instead of the selected endpoint |
   | b04 | Credential repin | `Ghcp.HostTests.M365TargetCredentialAdapterTests.SelectorChangeUpdatesOptionsAndRepins` | `src/Ghcp/Features/M365BrokerCredential/M365BrokerCredential.cs:50` — skip resetting `identity`/`flight` on selector change |
   | g01 | Gate path | `Ghcp.CodecTests.M365TargetGateTests.RejectsTokenAndUsage` | `src/Ghcp/Features/M365TargetGate/M365TargetGatePolicy.cs:<token/usage refusal>` — add `/token` or `/usage` to the allowlist |
   | g02 | Gate resources | `Ghcp.CodecTests.M365TargetGateTests.RejectsResponsesResources` | `src/Ghcp/Features/M365TargetGate/M365TargetGatePolicy.cs:<responses match>` — accept `/responses/*` resource paths as inference |
   | g03 | Gate peer | `Ghcp.HostTests.M365TargetGateRouteTests.NonLoopbackPeerGets403` | `src/Ghcp/Features/M365TargetGate/M365TargetGateMiddleware.cs:<peer check>` — skip the loopback peer check |
   | g04 | Gate reacquire | `Ghcp.HostTests.M365TargetGateRouteTests.UnavailableTargetReacquiresOnceThenServes` | `src/Ghcp/Features/M365TargetGate/M365TargetGateMiddleware.cs:<unavailable acquire>` — return 503 without attempting initialization |
   | g05 | Gate bind | `Ghcp.HostTests.M365TargetStartTests.M365OnlyBindIgnoresNonLoopbackHostWithWarning` | `src/Ghcp/Features/M365TargetGate/M365TargetGateBind.cs:<loopbackOnly>` — bind the configured `--host` in M365-only mode |
   | c01 | Config merge (moved) | `Ghcp.CodecTests.ConfigFileStoreTests.M365UpdateMergesKnownPropertiesAndPreservesUnknownSubKeys` | `src/Ghcp/Features/GhcpConfiguration/ConfigFileStore.cs:<m365 stored parse>` — parse stored `m365` through the typed schema and drop unknown `authBackends` |
   | c02 | Config merge | `Ghcp.CodecTests.ConfigFileStoreTests.M365UpdateClearsNullPropertyAndAbsentUpdateRemovesKey` | `src/Ghcp/Features/GhcpConfiguration/ConfigFileStore.cs:<m365 null/absent>` — write `null` for an absent update instead of removing the key |
   | m01 | Registry register | `Ghcp.HostTests.M365DashboardApiTests.RegisterFailureReportsCouldNotRegisterMessage` | `src/Ghcp/Features/AccountRegistry/AccountRegistry.cs:<register failure>` — use `Could not update the M365 target.` for register failure |
   | m02 | Registry configure | `Ghcp.HostTests.M365DashboardApiTests.ConfigureFailureRestoresSnapshotAndJournal` | `src/Ghcp/Features/AccountRegistry/AccountRegistry.cs:<configure rollback>` — skip restoring the previous snapshot/table on configure failure |
   | m03 | Registry remove | `Ghcp.HostTests.M365DashboardApiTests.RemoveFailureReportsCouldNotRemoveMessage` | `src/Ghcp/Features/AccountRegistry/AccountRegistry.cs:<remove failure>` — use `Could not update the M365 target.` for remove failure |
   | d01 | Dashboard client model | `Ghcp.HostTests.M365DashboardApiTests.ClientModelPrefersMessagesCapableModel` | `src/Ghcp/Features/DashboardM365/M365DashboardProjection.cs:<client model>` — pick the first catalog model instead of the first Messages-capable model |
   | d02 | Overview quota | `Ghcp.HostTests.M365DashboardApiTests.M365OverviewQuotaIsNotApplicable` | `src/Ghcp/Features/DashboardOverview/DashboardOverviewProjection.cs:<quota>` — report `unavailable` instead of `not_applicable` for M365 |
   | r01 | Routing startup | `Ghcp.HostTests.AccountRoutingRouteTests.ExplicitRoutingAcceptsM365Target` | `src/Ghcp/Features/AccountRouting/RoutedAccountStartup.cs:52` — restore the `AccountTargetKind.M365` refusal |
   | r02 | Config applied flag | `Ghcp.CodecTests.M365ConfigurationTests.ValidObjectBindsTypedAuthBackendsAndPreservesUnknownSubKey` | `src/Ghcp/Features/GhcpConfiguration/GhcpConfigKeyRegistry.cs:115` — set `m365` `AppliedInThisBuild` back to `false` |

   `r01` proof name must appear in `M365TargetStartTests` (the `AccountRoutingRouteTests` row is covered by the
   class and base-red; add `M365TargetStartTests.RoutingAcceptsM365TargetWithoutGithubCredential` as the mutation
   proof). Existing `M365ConfigurationTests` valid-object method is renamed/extended to
   `ValidObjectBindsTypedAuthBackendsAndPreservesUnknownSubKey` for the typed schema (count unchanged).

7. **Evidence (0002c/0002e).** `docs/evidence/0019b-m365-target.md` plus the directory layout in section G;
   `evidence-guard` over the repo reports zero findings. Evidence base is recorded in the implementation PR and in
   every manifest. The evidence commit records `gate.json`, `smoke.json`, filtered counts per RID/project/class,
   base-red zero-match TRX + old-refusal pass + default smoke, 22 mutation descriptors/logs, and probe outputs. No
   evidence-only commit satisfies a pass condition. The moved `m365`-merge mutation is `c01` with the exact text in
   the table. No other goal's evidence is edited.

8. **Constraints that must hold.**
   - Adapter counts stay 3 inbound + 3 outbound entry points and 6 + 6 adapters/codecs; no new translator or wire.
   - GitHub routing/headers/catalog/config/CLI/smoke behavior is byte-identical (all existing 0001-0019a tests and
     smoke checks pass; `CopilotHeaders.Apply` output unchanged; existing `M365ConfigurationTests` invalid-endpoint
     rows unchanged).
   - No OS check outside `src/Ghcp/Platform/` (`platform-guard`), no banned type/folder names (`naming-guard`),
     no regex/string scraping (`scrape-guard`), no dependencies (`aot-and-dependencies`), no `IL2xxx`/`IL3xxx`.
   - No token/auth header/prompt/body logged or persisted; M365 token memory-only; egress tests never leave loopback
     (or the explicit canary carve-out); no WAM/login in tests or smoke.
   - Every error path named in Scope is asserted; invalid config exits 1 (or 2 for CLI usage) and never silently
     falls back for M365 hard-fail keys.
   - `git diff --check` passes; `dotnet fsi build.fsx evidence-guard --json` returns `findings: []`.

9. **Out of scope.** Broker chain, selection, token cache and backends (0019/0019a); the dashboard M365 **UI** panel
   (0020); `debug` M365 tooling (0021); non-Windows M365 credentials (consumer accounts are unsupported); M365
   endpoint failover; M365-specific benchmark scenarios; 0006c's global `2026-10-21` upgrade (this goal records
   fallback versions and defers the probe).

10. **Design-doc edits the implementation PR makes (same PR, before evidence-only commits).**
    - `docs/design.md` goal row for 0019b (status, prerequisite 0016, completion state at merge).
    - `docs/design/parity-matrix.md`: M365 target rows (`:33`, `:122`, `:126`, `:132`, `:139`, `:197`, `:198`,
      `:227` context), remove `m365-routing-pending` (`:248`), add M365 config `authBackends`/unknown-subkey merge row
      and dashboard `/dashboard/api/m365*` + overview quota rows; tag all with 0019b.
    - `docs/design/canonical-ir.md`: version table (`:354-356`) records the deferred probe/fallback versions;
      section 2 target/header profile wording and error dialect/path-normalization reference.
    - `docs/design/slice-map.md`: `M365Target`, `M365TargetGate`, `DashboardM365` slices and their ownership/rows
      (`:141-214`), `CopilotRequestHeaders` `M365Headers`, `ModelCatalog` source seam.
    - `.harness/slice-dependencies.txt`: `AccountRouting -> M365Target`; `M365Target -> M365BrokerCredential`,
      `M365Target -> ModelCatalog`, `M365Target -> GhcpConfiguration`; `M365TargetGate -> AccountRouting`,
      `M365TargetGate -> M365Target`, `M365TargetGate -> M365BrokerCredential`; `AccountRegistry -> M365Target`,
      `AccountRegistry -> GhcpConfiguration`, `AccountRegistry -> AccountRouting` (existing `Any` edges remain);
      `DashboardM365 -> M365Target`, `DashboardM365 -> M365BrokerCredential`, `DashboardM365 -> AccountRouting`,
      `DashboardM365 -> AccountRegistry`; `StartCommand -> M365Target`, `StartCommand -> M365TargetGate`;
      `M365Command` already has its edges.
    - `docs/design/aot-and-dependencies.md`: no new package; document M365Headers/profile and M365Target slices under
      the existing AOT/trimming notes (if the slice inventory there names them).
    - `docs/design/security.md`: update M365 gate section (`:168-190`) to cite the implemented gate/bind and
      no-token/no-log rules (no new policy).
    - `docs/design/harness-and-ci.md`: add the 0019b CI count capture step after 0013b and the three smoke checks
      (mirroring the 0013b entries at `:135-145`).
    - `.harness/evidence-frozen.txt`: append `0019b-m365-target` only in the merging PR when `Done` is first word of
      the goal `Status:` and the goal-table cell.

## Section H pins (existing tests/files the implementation edits)

Every pin below is intentional; unlisted files must remain byte-identical. Re-verify line numbers on the 0016 merge
base for F rows.

| File | Pin / reason |
|---|---|
| `src/Ghcp/Features/GhcpConfiguration/M365Config.cs` | Add typed `AuthBackends`; verify all constructor callers (`GhcpConfigKeyRegistry`, config tests, `M365Command` bindings). |
| `src/Ghcp/Features/GhcpConfiguration/GhcpConfigKeyRegistry.cs:115,233-280` | `m365` `AppliedInThisBuild=true`; parse/validate `authBackends`; preserve unknown subkeys. |
| `src/Ghcp/Features/GhcpConfiguration/ConfigFileStore.cs` | Add `UpdateM365Async` + `M365ConfigUpdate` merge using typed known fields + raw unknown preservation; existing `UpdateFieldAsync` behavior unchanged. |
| `tests/Ghcp.CodecTests/ConfigFileStoreTests.cs` | Existing 22 rows unchanged; add 3 `m365` rows (`M365UpdateMergesKnownPropertiesAndPreservesUnknownSubKeys`, `M365UpdateClearsNullPropertyAndAbsentUpdateRemovesKey`, `M365UpdateValidatesMergedConfigAndLeavesFileUnchanged`). |
| `tests/Ghcp.CodecTests/M365ConfigurationTests.cs` | Existing 12 rows updated only for typed `authBackends`/unknown subkey; add 7 rows (`AuthBackendsDefaults`, `KeepConfiguredOrder`, `RejectUnknownBackend`, `RejectDuplicateBackend`, `RejectEmptyList`, `RejectNonArrayOrNonString`, `OptionsBindAccountUpnAndFlagPrecedence`); rename valid-object row to `ValidObjectBindsTypedAuthBackendsAndPreservesUnknownSubKey`. |
| `tests/Ghcp.CodecTests/GhcpConfigResilienceTests.cs` | Round-trip/refused-UTF16 tests exercise `m365` shape; update expectations only for typed `authBackends`, preserve unknown-key behavior. |
| `tests/Ghcp.HostTests/AccountRoutingRouteTests.cs:377-408` | Rename/rewrite `ExplicitRoutingRefusesM365TargetUntilGoal0019b` to `ExplicitRoutingAcceptsM365Target` (25 rows unchanged; startup accepted without GitHub credential). |
| `tests/Ghcp.HostTests/ConfigCommandTests.cs:104-117` | Existing `InvalidM365FailsEveryCommandNamingTheKey` stays unchanged. Invalid `authBackends` hard-fail across commands is covered by `M365ConfigurationTests` and the config-validation smoke check; no new case in this class. |
| `src/Ghcp/Features/M365BrokerCredential/M365BrokerCredential.cs:6-58,158-238` | Implement `IUpstreamBearerSource`, 400 bound, 401 null, profile/ApiBase, state/update hooks; existing `UpdateOptions` selector reset at `:50` is pinned by a04. |
| `src/Ghcp/Features/M365BrokerCredential/M365BrokerOptions.cs` | Bind `AuthBackends`/account/upn from config/flag; existing `Validate` messages stay. |
| `src/Ghcp/Features/StartCommand/StartCommand.cs`, `StartCommandOptions.cs` | Add `--upstream`/`--msc-auth-account` parsing/help and M365-only routing; default github unchanged. |
| `src/Ghcp/Features/AccountRouting/AccountRuntime.cs` | Add `M365TargetState? M365`; `ModelResolver` reads target kind/M365 fallback. |
| `src/Ghcp/Features/AccountRouting/RoutedAccountStartup.cs:48-57` | Remove M365 refusal (`:52`) and `M365NotAvailableMessage`; build M365 target descriptors/runtimes; keep GitHub descriptors. |
| `src/Ghcp/Features/AccountRouting/RoutedHostingFactories.cs` | Compose M365 target, gate middleware and invariant route map. |
| `src/Ghcp/Features/ModelCatalog/ModelCatalog.cs` | Add target-neutral source seam; existing GitHub constructor/behavior and tests unchanged. |
| `src/Ghcp/Features/ModelResolution/ModelResolver.cs` | M365 family fallbacks for `Scope.Messages`; GitHub fallback selection unchanged. |
| `src/Ghcp/Features/UpstreamDispatch/UpstreamDispatcher.cs:173-174,287-326,719` | Profile-aware header application; M365 401 no refresh; ApiBase from bearer. |
| `src/Ghcp/Kernel/UpstreamCredentials/UpstreamBearer.cs`, `IUpstreamBearerSource.cs` | Optional header profile; no breaking callsite changes. |
| `src/Ghcp/Kernel/ProxyErrors/ProxyErrorMapping.cs` | Map `UpstreamTargetUnavailableException` to 503 LocalRefusal; existing mappings unchanged. |
| `src/Ghcp/Features/CopilotRequestHeaders/M365Headers.cs` (new) | M365 header profile/overlay; `CopilotHeaders` untouched. |
| `src/Ghcp/Features/M365BrokerCredential/M365Command.cs` | Compose config `m365.*` with flag precedence; existing commands/counts unchanged. |
| `src/Ghcp/Features/AccountRegistry/AccountRegistry.cs` | Add M365 methods + exact messages using 0016 transaction/publish; no changes to GitHub mutation behavior. |
| `src/Ghcp/Features/DashboardM365/*` (new) | Projection/routes; uses 0016 guard/CORS/base headers, no duplicate guard. |
| `src/Ghcp/Features/DashboardOverview/*` | M365 quota `not_applicable`/identity branch (0016 contract). |
| `src/Ghcp/Features/Hosting/*` | Wire `M365TargetGateMiddleware`, route table, bind policy; default GitHub pipeline unchanged. |
| `tests/Ghcp.HostTests/HostFixture.cs` | Add head-only M365/fake-broker, peer and route-map hooks; default fixture unchanged. |
| `tests/Ghcp.HostTests/HostTestTimeoutPolicyTests.cs` | Add the five new Host test classes to the timeout-policy scan (existing classes unchanged). |
| `tests/Ghcp.CodecTests/CodecTestTimeoutPolicyTests.cs` | Add the new Codec test classes to the timeout-policy scan (existing classes unchanged). |
| `tests/Ghcp.HostTests/FakeM365Broker.cs` | Reuse/extend fake broker for M365 target Host tests (no WAM). |
| `.harness/Smoke.fs`, `.harness/SmokeM365.fs` (new) | Call the three M365 smoke checks; existing checks unchanged. |
| `.harness/All.fsx` (or F# load list) | Load `SmokeM365.fs`; no new script type. |
| `tests/Ghcp.CodecTests/SmokeExpectedTests.cs:22-24` | Add the Windows filter for `Goal 0019b m365 routing gate and bind`; existing m365 status filter remains. |
| `tests/Ghcp.CodecTests/Fixtures/M365Target/*` (new) | Oracle/manifest fixtures; no test fixture outside is edited. |
| `tests/Ghcp.HostTests/Fixtures/M365Target/*` (new, if any) | Host parity fixtures; no existing fixture edited. |
| `.github/workflows/ci.yml:199-203` | Insert the 0019b `trx-counts --capture` step immediately after 0013b; no other step edits. |
| `docs/evidence/0019b-m365-target*` (new) | New evidence; no other goal's evidence/threshold/frozen entry edited. |
| `.harness/evidence-frozen.txt` | Append 0019b only at merge. |
| `.harness/slice-dependencies.txt`, `docs/design/{slice-map,canonical-ir,security,parity-matrix,aot-and-dependencies,harness-and-ci}.md`, `docs/design.md` | Contract/design edits listed in clause 10. |
| `tests/Ghcp.HostTests/M365CommandTests.cs` | No required change; existing 0019/0019a command tests must stay green. |

No shipped/Ready/Done goal file other than `docs/design.md` and the design files above is edited; cookbook/probe
manifests for 0019/0019a/0013a/0013b remain unchanged. `NamingGuard` roots/rules are unchanged (new slices use
existing roots; fixture directories mirror slice names).

## Change log

- 2026-12-27 (activation round): full contract body written; verified against merged 0019/0019a/0013a/0013b at
  `039b0e2f` and ghc-proxy `ee0b3d56`; 210 cases (113 Codec + 97 Host), 22 mutation rows, three smoke checks,
  CI capture step after 0013b; honest re-cost **21.5 h (19-25 h)** with no clean <= 12 h split. Status left
  `Provisional` blocked on Goal 0016 merge and owner waiver/split decision; no implementation code touched.
- 2026-12-16: split from former 0019; broker chain/backend B -> 0019, backend A -> 0019a; P2-1 moved M365
  persistence/messages to this goal.
