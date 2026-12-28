# 0019b - M365 Copilot gateway route target (core: gates, traffic, catalog, config)

Status: Done (2026-12-27 merged; owner decision (item 78): split at F seam; 12 h waiver approved for 0019b core (~16.5 h band 15-18 h) under the owner standing rule (<=24 h, review confirmed no clean smaller split))

Activation: full core contract body below. The dashboard/API/persistence F scope moved to
[0019c](0019c-m365-dashboard-persistence.md).

Prerequisite: **0013a, 0013b, 0019 and 0019a merged** (all merged on `main`).

Base for implementation: the actual implementation merge-base on `main` (current activation main `984df9ab`, or later;
all prerequisites merged). All line anchors and base-red commands are **base-relative**: re-verify them on that
merge-base because 0010b/0011a merged after `039b0e2f`. `M365ConfigurationTests`, `AccountRoutingRouteTests`,
`M365EndpointSchema`, `M365BrokerCredential`, `M365BrokerOptions`, `M365FailureText`,
`M365Command` and the reserved `m365` target kind are verified there.

Design: [canonical-ir section 2](../docs/design/canonical-ir.md) (targets orthogonal to wires; M365 target, header
profile and version table), [security](../docs/design/security.md) (M365 token boundary, loopback gate, allowlist),
[slice-map](../docs/design/slice-map.md) (`M365Target`, `M365TargetGate`, `M365BrokerCredential`); D15-D17.

Parity rows: M365 gateway target, M365 target gates, M365 endpoint settings and header contract, `config.json`
`m365.*` schema/`authBackends` validation, `start --upstream m365`, `--msc-auth-account`, and protocol versions.

Pinned reference: ghc-proxy `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` (short `ee0b3d56`, clean checkout at
`Q:/.tools/temp/ghc-proxy-ee0b3d56`). Behavioural reference only; never port line by line.

Split from the former 0019 (2026-12-16): the broker chain and backend B are [0019](0019-m365-broker-chain-winrt.md),
backend A is [0019a](0019a-m365-broker-msalruntime.md). Per the P2-1 owner ruling (Option A), the `ConfigFileStore`
`m365` merge, the moved `m365`-merge mutation/messages and dashboard API/persistence moved to
[0019c](0019c-m365-dashboard-persistence.md) under the 2026-12-27 owner decision item 78 (split at the F seam).
This goal is the M365 route-target core only.

## Size and owner waiver

**Honest size: 16.5 h, band 15-18 h.** This is above the 12 h contract ceiling. **2026-12-27 owner decision (item 78): split at F seam; 12 h waiver approved for 0019b core (~16.5 h band 15-18 h) under the owner standing rule (<=24 h, review confirmed no clean smaller split).**

The F scope (config merge, registry/dashboard API, overview/refresh, schema regeneration) is
[0019c](0019c-m365-dashboard-persistence.md) (~8.0 h, <=12 h, no waiver). Yardsticks: 0013b 128 cases / 11.0 h;
0010a/0010b 21.25/22 h (waived). This core goal:
**168 cases** (92 Codec + 76 Host), 15 mutations, two smoke checks.

| Area | Work | Estimate |
|---|---|---|
| A | `M365Target` slice: endpoints/builtins, typed catalog + static fallback, family rewrites, availability state, initializer, routed runtime wiring, `ModelCatalog` source seam, nullable GitHub runtime fields | 4.0 h |
| B | `M365Headers` + `UpstreamHeaderProfile` on the bearer path, `UpstreamDispatcher` profile switch, 401 passthrough, header/emergency tests | 2.5 h |
| C | `M365BrokerCredential` as `IUpstreamBearerSource` (throw-only); `M365Target` wrapper records state, bounded cause, endpoint/`ApiBase`, `UpdateOptions` selector repin, no replay | 2.0 h |
| D | `M365TargetGate` slice (peer/path/availability policy), error dialect, loopback-only bind rule | 3.0 h |
| E | `m365.authBackends` schema/validation, config precedence, `start --upstream m365`, `--msc-auth-account`, `M365Command` composition, non-Windows unavailable behavior | 2.5 h |
| G | Core fixtures/mock, two smoke checks + 0019b provenance, mutation plan (15), count thresholds, provenance/oracle tests, base-red and evidence mechanics | 2.5 h |
| | **Total** | **16.5 h (15-18 h)** |

The live version probe is deferred per owner decision #3: fallback `anthropic-version: 2023-06-01` and
`X-Llm-Api-Version: 2026-10-16` (ghc-proxy `m365-upstream.ts:17-18`), recorded in `docs/design/canonical-ir.md:382-384`
at implementation (0006 precedent); no `2026-10-21` request actions are added.

## Why

Windows users serve Microsoft 365 Copilot models next to GitHub accounts on one listener. The broker credential and
backends from 0019/0019a become one more `RouteTarget`/`IUpstreamBearerSource` (`M365Target`), with the gateway's own
base URL, catalog, header contract and security gates. This is a route target, not a wire: **no wire adapter is added
(3 inbound + 3 outbound entry points stay 3 + 3)** and no translator or patch list is added. The M365 gateway serves
Messages models on `/v1/messages` and GPT models on `/responses`; target x wire routing already exists.

## Base facts and starting point (base-relative; verified on activation main `984df9ab`)

All line anchors below are re-verified on the implementation merge-base. `0010b` (cross-wire cells) and `0011a`
(model routing policy) are merged on `984df9ab`; base-red and Section H adapt to that base.

- **Merged 0019/0019a surface.** `M365BrokerCredential` (`M365BrokerCredential.cs:6`) owns the chain and token cache;
  `UpdateOptions(M365BrokerOptions)` (`:46-58`) resets `identity`/`flight` at the selector check (`:51` is the
  condition; `:50` is the lock brace) when selector or username-only changes; `LastServingBackend` (`:37`) is the
  rule-7 serving backend; `GetInstallState` is reached through the broker; `M365FailureText.Aggregate`
  (`M365FailureText.cs:63-71`) builds the class 2/3 hint followed by `backend: class: cause` entries, bounded to 600;
  `M365BrokerOptions` (`M365BrokerOptions.cs:3-43`) has `AuthBackends`, `MscAuthAccount`, `Account`, `Upn`,
  `Selector` and `Validate()`. `M365Command` (`src/Ghcp/Features/M365Command/M365Command.cs:17-115`) composes
  `M365BrokerOptions` from flags. `UnsupportedM365TokenBroker` returns `Unavailable` with "M365 requires the Windows
  token broker" on Linux/macOS.
- **Merged 0004 config surface.** `M365Config(Account, Upn, Endpoint, Endpoints, Extensions)`
  (`M365Config.cs:9-14`), `M365EndpointSchema.Parse` (`M365EndpointSchema.cs:15-45`: https, Microsoft-owned host,
  no credentials/query/fragment, trailing slashes stripped), `GhcpConfigKeyRegistry` parses `m365` at `:115`
  (`AppliedInThisBuild = false`) and `ParseM365` at `:233-280`; unknown sub-keys are retained in `Extensions`.
  `DescribePendingKeys` (`GhcpConfigKeyRegistry.cs:32-45`) is the only reader of `AppliedInThisBuild`.
  `M365ConfigurationTests` has 12 cases (10 `InvalidEndpointFailsNamingTheKey` arguments plus
  `ValidObjectKeepsUnknownSubKeysAndDeduplicatesEndpoints` and `GheDomainIsKeptForTheCommandRefusal`).
  `ConfigFileStore` (`ConfigFileStore.cs:17-96`) has `WriteFieldAsync`/`UpdateFieldAsync`, exact-lexeme preservation
  and per-path serialization.
- **Merged 0013a routing surface.** `AccountTargetKind { Github, M365 }` (`AccountTargetKind.cs`),
  `AccountRoutingCompiler.ReservedM365Target = "m365"` (`AccountRoutingCompiler.cs:10-13`) and the reserved-target
  refusal in `RoutedAccountStartup.Prepare` (`RoutedAccountStartup.cs:48-57`, specifically `:52`) and
  `M365NotAvailableMessage`; `AccountRuntime` (`AccountRuntime.cs:17-43`) has required `GitHubToken`/`GitHubApiBaseUrl`
  (`:25-27`), bearer/catalog/queue/dispatcher/limiter/guard and `ResponsesEmulator`; `ModelCatalog`
  (`ModelCatalog.cs:16-208`) is GitHub-`/models`-specific and `ModelResolver` (`ModelResolver.cs:12-61`) maps Claude
  families via global `ModelFallbackSelection`. `AccountRoutingRouteTests` has 25 cases, including
  `ExplicitRoutingRefusesM365TargetUntilGoal0019b` (`:397-416`).
- **Merged header/dispatch surface.** `CopilotHeaders` (`CopilotHeaders.cs:10-63`) emits the GitHub/Copilot identity
  set; `UpstreamBearer` (`UpstreamBearer.cs:5-31`) is `(ApiBase, Token, ExpiresAt)`; `UpstreamDispatcher` applies
  `CopilotHeaders.Apply` at `:719` and refreshes after 401 at `:287-326`; `CopilotBearerUnavailableException`
  maps to 500 at `ProxyErrorMapping.cs:54-57`; `LoopbackPeer.IsLoopback` (`LoopbackPeer.cs:7-28`) treats null and
  non-loopback as false; `ErrorDialect.ForPath` exists in `Kernel/ErrorDialect`.
- **0013b merged surface.** `ConfigFileStore` preserves unknown top-level lexemes; `AccountRegistry` owns the journal,
  transaction, snapshot and publish/republish; dashboard add/remove/default mutations are 0016b's;
  `AccountManagementMutationTests` is 0013b's class (9 cases) and stays untouched (0016b pins it); 0019c does not
  claim them.
  The `m365`-specific `ConfigFileStore` merge, `AccountRegistry` M365 methods and `persistOrFail` messages are not
  merged; they are 0019c F scope. This core goal adds no dashboard or persistence code.
- **0010b merged surface.** `WireSelector.SelectResponses` translates a Responses client on a Messages-only model
  to Messages when `crossWireReach` is true (default), and returns the 400 when false; M365 inherits this behavior.

## Reference map (base-relative; ghc-proxy `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f`)

| Behaviour | ghc-proxy reference | ghcp starting point / change |
|---|---|---|
| Endpoint allowlist, built-ins, default | `src/lib/m365-endpoints.ts:3-49`, `docs/design/m365-upstream.md:22-40` | `M365EndpointSchema.cs:15-45` (exists); `M365TargetEndpoints` adds three built-ins/default/served list |
| Gateway header set and UUIDs | `src/clients/m365-upstream.ts:205-224` (`M365_ANTHROPIC_VERSION` `:17`, `M365_API_VERSION` `:18`) | `CopilotHeaders.cs:10-63` (GitHub only); new `M365Headers` |
| Catalog fetch, normalize, drop, 10 s timeout | `src/clients/m365-upstream.ts:23-190`, `docs/design/m365-upstream.md:96-140` | `ModelCatalog.cs:16-208` (GitHub loader); new `M365Catalog` + source seam |
| Static fallback and Claude family maps | `src/clients/m365-upstream.ts:39-50` (`VERIFIED_MODELS`), `:56-60` (`M365_FALLBACKS`), `:171-190` | `ModelResolver.cs:12-61`; new `M365CatalogFallbacks` |
| Credential bounded cause and 401/no-refresh | `src/clients/m365-credential.ts:34-55`, `src/clients/copilot-client.ts:157-160` | `M365BrokerCredential.cs:6-58`, `M365FailureText.cs:63-71`; adapter added here |
| Token acquisition and account precedence | `m365-upstream.ts:108-119`; `docs/design/m365-upstream.md:191-205` | `M365BrokerOptions.cs:3-43`, `M365BrokerCredential.cs:46-58`; config/start binding here |
| Target gates, peer, allowlist, 503 reacquire | `src/lib/target-gates.ts:20-79`, `docs/design/m365-upstream.md:263-311` | `LoopbackPeer.cs:7-28`, `ErrorDialect`; new `M365TargetGate` |
| M365-only bind and `--host` warning | `src/start.ts:179,203-262,584-589`, `docs/design/m365-upstream.md:267-277` | `StartCommand.cs`, new `M365TargetGateBind` |
| `m365` config schema and `authBackends` validation | `src/lib/config.ts:63-68,126-131,289-292` | `M365Config.cs:9-14`, `GhcpConfigKeyRegistry.cs:115,233-280`; merge is 0019c |
| Routing/start acceptance | `src/start.ts:469-485`, `src/lib/account-routing.ts` | `RoutedAccountStartup.cs:48-57` (`M365NotAvailableMessage` removed), `AccountRoutingCompiler.cs:10-13` |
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
  `UpstreamDispatcher` and `M365Target`/credential; no GitHub host or catalog call). Parses the gateway `data` array
  through source-generated STJ, drops entries with no `/v1/messages` or `/responses` endpoint, filters each entry's
  `supported_endpoints` to those two, drops entries left empty, and synthesizes `CopilotModel` with:
  `vendor` = lowercased publisher (default `anthropic`), `capabilities.family` = id, tokenizer `cl100k_base`,
  `limits.max_output_tokens = 128000` only when `/v1/messages` is advertised (GPT models advertise no output
  ceiling), `limits.max_context_window_tokens`/`max_prompt_tokens` from gateway `capabilities.limits` when present
  (fallback entries carry `1000000`), `supports.tool_calls`/`parallel_tool_calls`/`streaming = true`, and
  `supports.reasoning_effort` when the gateway lists it. Empty normalized catalog throws
  `M365 model catalog returned no /v1/messages or /responses models`. A 10 s catalog timeout matches ghc-proxy.
- `M365CatalogFallbacks` — static verified Messages catalog (`claude-opus-5.5`, `claude-opus-5`,
  `claude-sonnet-5.5`, `claude-sonnet-5`, `claude-haiku-5.5`) with `max_output_tokens = 128000`; only `5.5`
  entries advertise the 1M context window. GPT ids appear only from a live catalog. Family fallback map is exactly
  `claude-opus-* -> claude-opus-5.5`, `claude-sonnet-* -> claude-sonnet-5.5`,
  `claude-haiku-* -> claude-haiku-5.5`.
- `M365TargetState` — per-target availability (`Ready` or `Unavailable` with bounded `Cause`) and catalog/model
  snapshot. No token is stored in the projection or logged. Dashboard identity/tenant/token-expiry fields and read
  helpers are added by 0019c.
- `M365Target` — per-runtime composition object used by `AccountRuntime` and implements `IUpstreamBearerSource` as a
  thin wrapper: delegates token/profile/ApiBase to `M365BrokerCredential`; catches `UpstreamTargetUnavailableException`
  from acquisition, records the bounded cause on `M365TargetState`, and rethrows. It owns selected endpoint,
  credential, `ModelCatalog` (target-neutral source seam), state and `InitializeAsync`. `AccountRuntime` gains
  `M365TargetState? M365`; `ModelResolver` uses `TargetKind == M365` to apply `M365CatalogFallbacks` instead of the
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
  its current behavior for all existing tests; `M365Target` constructs its catalog with the M365 source. Edge is
  one-way `M365Target -> ModelCatalog`.
- `RoutedAccountStartup`/`RoutedHostingFactories` build an M365 runtime for compiled `AccountTargetKind.M365`
  (including the reserved `m365` target): endpoint from `M365Config.Endpoint`/default, `M365BrokerOptions` from
  config + start flag, M365 bearer source, M365 catalog, same admission/recovery/limiter/guard wiring as GitHub
  targets. `Prepare` keeps an explicit `if (kind == AccountTargetKind.M365) { continue; }` branch while building
  GitHub descriptors (see r01); the old `:50-56` refusal loop and `M365NotAvailableMessage` are deleted. Mixed
  routing keeps GitHub runtimes unchanged. A broken M365 broker sets that target unavailable; it never fails GitHub
  targets.
- **GitHub-only fields.** `AccountRuntime.GitHubToken`/`GitHubApiBaseUrl` become nullable (`string?`/`Uri?`), with
  M365 runtimes setting both `null`; no empty-string or fake-URL placeholder is used. `RoutedAccountDescriptor` gains
  an M365 descriptor shape (or nullable GitHub pair with M365 defaults) so M365 never carries a placeholder credential;
  GitHub-target code keeps a non-null invariant on `TargetKind == Github` (existing GitHub tests unchanged).
- **Config snapshot and hot update.** `M365Target` accepts updated `M365BrokerOptions` through
  `M365BrokerCredential.UpdateOptions`; selector changes repin through existing `:51` reset. Endpoint replacement,
  persistent endpoint choices and dashboard read helpers are 0019c F scope.

### B. Wire profile, headers, dispatch and error dialect

- Add `UpstreamHeaderProfile { Copilot, M365 }` (Kernel `UpstreamCredentials`) and an optional
  `Profile = UpstreamHeaderProfile.Copilot` on `UpstreamBearer` (constructor parameter/property; existing callers and
  tests keep Copilot without edits). `M365BrokerCredential`/`M365Target` return `UpstreamHeaderProfile.M365`; GitHub
  sources keep the default.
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
- **Responses client on a Messages-only M365 model.** 0010b is merged (`984df9ab`): with `crossWireReach` true
  (default), `POST /v1/responses` (or `/responses`) with `claude-opus-5.5` follows 0010b's Responses -> Messages
  translated cell to `<endpoint>/v1/messages` with M365 headers; with `crossWireReach=false` it returns 400 (OpenAI
  dialect), `invalid_request_error`, message `The selected model does not support the responses endpoint.`,
  `param: "model"`, with no upstream call and no `chat/completions` attempt. M365 models advertise only
  `/v1/messages` or `/responses`; the catalog strips `/chat/completions`, so `ResponsesChatCompletionsFallback`
  cannot enable Chat. This matches ghc-proxy (`routes/responses/handler.ts:115`,
  `routes/responses/capabilities.ts:5-8`) plus 0010b's reach-off escape; no new translator is added.
- Refusals emitted by the gate use `ErrorDialect.ForPath` on the normalized path: `/v1/messages` and
  `/v1/messages/count_tokens` get the Anthropic envelope; `/responses`, `/v1/responses` and other paths get the
  OpenAI envelope. One trailing slash is removed before the dialect rule (`/v1/messages//` is not a Messages path).
  Statuses/messages are exactly section D. Unknown hostname 421 keeps the existing dialect rule.
- Version policy: ship `anthropic-version: 2023-06-01` and `X-Llm-Api-Version: 2026-10-16`, matching ghc-proxy
  `m365-upstream.ts:17-18`; the activation probe cannot run without an owner broker account. Record the date and
  "probe deferred" in `canonical-ir.md:382-384` at implementation (0006 precedent), subject to owner decision #3.
  No `2026-10-21` request actions are added by this goal.

### C. Credential adapter (`M365BrokerCredential`)

- `M365BrokerCredential` implements `IUpstreamBearerSource` (`CurrentToken` returns the cached token string or null,
  never triggering a call). `GetBearerAsync` calls `TokenAsync`; on success returns `UpstreamBearer` with
  `ApiBase = selected endpoint` (trailing slash normalized by `UpstreamBearer`) and M365 profile; on failure computes
  the cause bounded to **400 characters** (prefix of the result's class 2/3 hint + per-backend entries; the hint is at
  most ~100 characters and is always kept; a test with two 600-character backend entries asserts the full hint and
  total <= 400), throws `UpstreamTargetUnavailableException` (new Kernel exception with `Cause`), and does not log
  the token. The credential does **not** reference `M365TargetState`; `M365Target` catches the exception and records
  state (one-way edge `M365Target -> M365BrokerCredential`).
- `GetInstallState`/`StatusAsync`/`AccountsAsync`/`SignInAsync` are passed through; install/status/account reads do
  not acquire a token or probe accounts.
- `RefreshAfterUnauthorizedAsync` returns `null` (no re-acquire, no replay, no state change). `UpdateOptions` is the
  existing 0019 method; a selector change resets identity/flight at `:51` and re-resolves the pin on the next
  acquisition; `authBackends`, account, UPN and endpoint inputs obey section E precedence. Token expiration uses
  0019's 5-minute refresh skew and single-flight cache.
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
- **Route coverage invariant.** `M365TargetGateRouteTests.HostEndpointMapCoverageMatchesAllowlist` (Host, not Codec)
  enumerates the Host's `GhcpEndpointMap` and asserts every registered route is either on the allowlist or refused by
  the gate; new routes are refused unless deliberately added. Codec `M365TargetGateTests` exercises pure policy only
  (no TestHost dependency).

### E. Config, CLI, start and `ghcp m365`

- `M365Config` gains typed `IReadOnlyList<string>? AuthBackends`; `Extensions` keeps only unknown sub-keys (for
  example `futureKey` objects). `GhcpConfigKeyRegistry.ParseM365` parses `authBackends` when present, defaults to
  `["winrt","msal"]`, preserves configured order, and hard-fails with `config.json m365 is invalid: <message>`:
  - non-array: `expected an array for m365.authBackends`;
  - non-string entry: `m365.authBackends entries must be strings`;
  - empty array: `m365.authBackends must not be empty`;
  - unknown/whitespace/non-lowercase: `m365.authBackends accepts only winrt and msal, in lowercase and without
    whitespace.`;
  - duplicate: `m365.authBackends contains duplicate backend '<name>'.`
  `m365` becomes applied in this build (`GhcpConfigKeyRegistry.cs:115` `true`), so `DescribePendingKeys` no longer
  lists `m365`; existing `M365EndpointSchema` invalid endpoint behavior and messages stay unchanged. This ghcp-only
  key validation is a deliberate divergence from ghc-proxy's zod object stripping (delta
  `m365-auth-backends-validation`, Bytes: none).
- Binding: `M365BrokerOptions` = `AuthBackends` (config list/default), `MscAuthAccount` (`--msc-auth-account`),
  `Account` (`m365.account`), `Upn` (`m365.upn`). Precedence for selection is `--msc-auth-account` > `m365.account`
  > `m365.upn` > unique broker account; `M365BrokerOptions.Validate()` remains the CLI validation path. Config
  validation errors fail `start`/`auth`/`check-usage` with the existing `config.json m365 is invalid` prefix on every
  OS (D11), before any broker call.
- `start --upstream`: default `github`; `m365` selects an M365-only routing table with reserved default target
  `m365`, hostname `m365.localhost`, default client base `localhost`; any other value falls back to `github` like
  ghc-proxy `start.ts:179`. This silent fallback for an unknown `--upstream` value is an **intentional parity
  choice** (not a `cli-usage-exit` exit-2 error) and is recorded in the parity-matrix start row; do not reject it.
  `--upstream m365` requires no GitHub credential (no `--github-token`/env rejection) and ignores GHE/account
  credentials; a valid `["winrt","msal"]` on Linux/macOS starts with unavailable target
  `M365 requires the Windows token broker` (never exits for missing broker). `--msc-auth-account` and `m365.*` apply
  in both start modes. An M365 initialization failure marks unavailable and leaves health/routing up; GitHub startup
  fail-fast behavior is unchanged. Mixed routing builds GitHub targets and the M365 target together;
  `accountRouting` with `target "m365"` is accepted without a GitHub credential (the `RoutedAccountStartup.cs:50-56`
  refusal and `M365NotAvailableMessage` are removed; `Prepare` keeps an explicit M365 skip branch for r01).
- `ghcp m365` (`src/Ghcp/Features/M365Command/M365Command.cs`) keeps its existing subcommands and flag precedence;
  when config is available it binds config `m365.authBackends`/`account`/`upn` and lets explicit
  `--auth-backends`/`--account`/`--msc-auth-account` override them. No flag or config writes a token; no
  `--show-token` for M365.
- `config.json` persistence of `m365` is 0019c F scope; this core goal only reads it through the existing
  configuration reader.

### G. Fixtures, mock, smoke, harness and evidence

- Codec fixtures under `tests/Ghcp.CodecTests/Fixtures/M365Target/`:
  - `m365-oracle.json` (sanitized ghc-proxy-derived header/catalog/fallback/paths/version expectations, pinned
    `ee0b3d56`; no tokens or account identifiers);
  - `scope-coverage.json` (S1-S8/S10 surface-to-class/smoke map; S9 dashboard/persistence is 0019c);
  - `manifest.json` (sha256 of every fixture, reference commit, generator inputs/outputs).
  The normalization oracle is generated by `probes/generate-m365-oracle.ts` from the pinned ghc-proxy files and is
  compared byte-for-byte by `M365TargetProvenanceTests` and `M365CatalogTests`.
- Host tests use the in-process mock and a fake `IM365TokenBroker`; no test or smoke check calls WAM or
  `login.microsoftonline.com`. `HostFixture` gains head-only options for a prebuilt M365 runtime/fake broker, peer
  identity (loopback/non-loopback), and a route-list hook; existing GitHub tests keep default behavior. Mock
  endpoint mapping for M365 paths is handled by the Host fixture's primary-handler rewrite to the existing mock
  paths (`/api/v1/llmapi/models`, `/api/v1/llmapi/v1/messages`, `/api/v1/llmapi/responses`), so
  `MockEndpointMap` behavior for GitHub is unchanged.
- Smoke checks (2, names exact; `SmokeM365.fs`, called once from `Smoke.fs`; recorded in
  `docs/evidence/0019b-m365-target/smoke-expected.json`):
  1. `Goal 0019b m365 config validation` — all RIDs: invalid `m365.authBackends` (`["winrt","winrt"]`,
     `["bogus"]`, `[]`, wrong type) exits 1 naming `config.json m365 is invalid`, without WAM.
  2. `Goal 0019b m365 routing gate and bind` — non-Windows RIDs: start with `--upstream m365` and a
     loopback/non-loopback-looking host; listener binds `127.0.0.1`; non-loopback-host warning text; `GET /health`
     200; `POST /v1/messages` 503 with `M365 requires the Windows token broker`; `POST /v1/responses` resource path
     400; `GET /token` and `GET /usage` 400 with the refusal message; `/v1/messages` dialect Anthropic,
     `/responses` dialect OpenAI. The runner skips this check on Windows so WAM is never touched.
  - **Judgment (own 0019b class, not 0007a `SmokeExpectedTests`).** `M365TargetProvenanceTests.SmokeChecks` is the
    counted 0019b row: it reads `docs/evidence/0019b-m365-target/smoke-expected.json`, requires both names pass on
    non-Windows RIDs, and on `win-*` requires the config-validation check pass and treats the omitted routing/bind
    check as skipped (reads `rid` from the artifact; no 0007a file/edit). `SmokeExpectedTests.cs` and
    `0007a/.../smoke-expected.json` remain byte-identical.
- Harness placement/load order: `.harness/Ghcp.Harness.fsproj` and `.harness/All.fsx` add `SmokeM365.fs` after
  the last existing `Smoke*.fs` module on the implementation base (base-relative) and before `Smoke.fs`; `Smoke.fs`
  calls `SmokeM365.run` once. No new script type, no `.sh/.ps1/.mjs/.js`.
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
  - No receipt in `evidence-clauses`; no other goal's evidence tree is edited. GitHub-only evidence remains
    byte-identical.
- Harness-restraint: no new package, no new guard, no `evidence-clauses` receipt, no `--goal` parameter, no `bench`
  scenario. No new NamingGuard roots (fixture roots mirror `M365Target`, `M365TargetGate`, `M365BrokerCredential`).

### Scope coverage surfaces

`tests/Ghcp.CodecTests/Fixtures/M365Target/scope-coverage.json` names each core surface S1-S8 and S10 below with the
class or smoke check that covers it (S9 dashboard/persistence is 0019c); `M365TargetMatrixCoverageTests` asserts every
surface appears once, every referenced class has the threshold in the table below (or is an existing fixture class),
and every smoke name matches `smoke-expected.json`.

| Surface | Coverage |
|---|---|
| S1 endpoint allowlist, default, three built-ins, served-list dedup | `M365ConfigurationTests.InvalidEndpointFailsNamingTheKey`, `M365ConfigurationTests.DefaultEndpointIsLoki`, `M365ConfigurationTests.BuiltInsAreTheThreeMicrosoftGateways`, `M365ConfigurationTests.ServedEndpointListDeduplicatesBuiltInsSavedAndSelected` (parameterized methods match by class+method prefix) |
| S2 catalog fetch, normalize, drop/filter, limits, reasoning effort, empty error, 401/403 | `M365CatalogTests`, `M365TargetTrafficTests` catalog rows |
| S3 static fallback and Claude family rewrites | `M365CatalogTests`, `M365ModelResolutionTests` |
| S4 M365 header set, absent Copilot headers, UUIDs, version fallback, overlay | `M365HeaderTests`, `M365TargetTrafficTests` header rows |
| S5 credential adapter, 400 cause, 401 passthrough, `ApiBase`, repin, availability | `M365TargetCredentialAdapterTests`, `M365TargetTrafficTests` |
| S6 Messages native + Responses traffic, Messages-on-GPT translation, no Chat call, Responses-on-Messages-only `crossWireReach` (translated default, 400 with reach off) | `M365TargetTrafficTests` |
| S7 gates peer/path/dialect/unavailable reacquire/non-inference no-acquire | `M365TargetGateTests`, `M365TargetGateRouteTests` |
| S8 M365-only bind/host warning, config/flag precedence, `--upstream`, CLI, non-Windows unavailable | `M365TargetStartTests`, smoke check `Goal 0019b m365 routing gate and bind`, smoke check `Goal 0019b m365 config validation` |
| S10 core fixtures/probes/oracles, thresholds, mutation plan, provenance/smoke, matrix coverage | `M365TargetThresholdsTests`, `M365TargetMutationPlanTests`, `M365TargetProvenanceTests`, `M365TargetMatrixCoverageTests` |

## Filtered counts (R-COUNTS)

Thresholds are exact case counts from TUnit TRX (method + parameterized argument rows). Core's contract is **168
cases** (92 Codec + 76 Host); 0019c carries **58** (30 Codec + 28 Host), for a combined split of **226 cases**
(122 Codec + 104 Host); no fixed original total is pinned.

| Class | Project | Threshold | Composition |
|---|---|---|---|
| `M365ConfigurationTests` | `Ghcp.CodecTests` | 22 | existing 12 (10 `InvalidEndpointFailsNamingTheKey` args + `ValidObjectKeepsUnknownSubKeysAndDeduplicatesEndpoints` + `GheDomainIsKeptForTheCommandRefusal`) + 7 new `authBackends`/binding rows + 3 endpoint rows (`DefaultEndpointIsLoki`, `BuiltInsAreTheThreeMicrosoftGateways`, `ServedEndpointListDeduplicatesBuiltInsSavedAndSelected`) |
| `M365CatalogTests` | `Ghcp.CodecTests` | 18 | 5 normalize, 4 fetch, 3 static fallback, 3 family fallback, 3 error/access-denied |
| `M365HeaderTests` | `Ghcp.CodecTests` | 12 | 5 gateway set/exclusions/UUID, 2 version fallback, 2 overlay, 3 catalog header request |
| `M365ModelResolutionTests` | `Ghcp.CodecTests` | 10 | 3 Claude families, 2 exact/normalized, 2 GPT/unknown, 3 Messages/Responses/output-format scope |
| `M365TargetGateTests` | `Ghcp.CodecTests` | 24 | 8 path allowlist/refusals (incl. `RejectsTokenAndUsage`, `RejectsResponsesResources`), 4 loopback/null, 4 unavailable/reacquire, 4 error dialect, 4 bind-host/warning policy (pure; no TestHost) |
| `M365TargetThresholdsTests` | `Ghcp.CodecTests` | 1 | `ThresholdsMatchContract` |
| `M365TargetMutationPlanTests` | `Ghcp.CodecTests` | 1 | `EveryRowHasIdAndCaught` |
| `M365TargetProvenanceTests` | `Ghcp.CodecTests` | 2 | `FixtureAndProbeManifestsClaimEveryFile`, `SmokeChecks` |
| `M365TargetMatrixCoverageTests` | `Ghcp.CodecTests` | 2 | S1-S8/S10 surface closure vs thresholds/smoke, design rows vs goal |
| `M365TargetCredentialAdapterTests` | `Ghcp.HostTests` | 18 | enumerated below |
| `M365TargetTrafficTests` | `Ghcp.HostTests` | 20 | enumerated below |
| `M365TargetGateRouteTests` | `Ghcp.HostTests` | 18 | enumerated below |
| `M365TargetStartTests` | `Ghcp.HostTests` | 20 | enumerated below |

Sum: Codec `22 + 18 + 12 + 10 + 24 + 1 + 1 + 2 + 2 = 92`; Host
`18 + 20 + 18 + 20 = 76`; core total `92 + 76 = 168`. With 0019c's 58 cases the combined split is `226`.

**Host rows (case-by-case; threshold == row count).**

- `M365TargetCredentialAdapterTests` (18): 1 `TokenSuccessReturnsM365Bearer`; 2 `ApiBaseIsTheSelectedEndpoint`;
  3 `BearerCarriesM365Profile`; 4 `CurrentTokenDoesNotTriggerAcquisition`; 5 `ConcurrentAcquireIsSingleFlight`;
  6 `CachedTokenReusedOutsideSkew`; 7 `TokenReacquiredInsideFiveMinuteSkew`;
  8 `UnavailableCauseIsBoundedTo400KeepingFullHint`;
  9 `UnavailableCauseKeepsFullHintWithTwo600CharacterEntries`; 10 `UnavailableCauseRedactsBearerAndJwtValues`;
  11 `RefreshAfterUnauthorizedReturnsNullWithoutAcquire`; 12 `SelectorChangeUpdatesOptionsAndRepins`;
  13 `AuthBackendsChangeUpdatesNextPassOrder`; 14 `AccountUpnAndFlagBindOptionsWithPrecedence`;
  15 `NonWindowsBackendUnavailableCauseIsPreserved`; 16 `LastServingBackendReportsRule7Backend`;
  17 `InstallStateReadsThroughCredentialWithoutAcquiringToken`; 18 `DisposeCancelsBackgroundInstallAndFlight`.
- `M365TargetTrafficTests` (20): 1 `MessagesNativeSendsToSelectedEndpointWithM365Headers`;
  2 `MessagesStreamPassesAnthropicSse`; 3 `MessagesNativeCatalogsMessagesCapability`;
  4 `ResponsesClientGptSendsToSelectedEndpointWithM365Headers`; 5 `ResponsesStreamPassesOpenAiSse`;
  6 `MessagesClientOnGptTranslatesToResponses`; 7 `MessagesClientOnGptStreamTranslates`;
  8 `M365Upstream401IsReturnedWithoutReacquireOrReplay`; 9 `M365Upstream403ModelNotAllowedReturnedUnchanged`;
  10 `M365Upstream400InvalidBodyReturnedUnchanged`; 11 `M365NoChatCompletionsCallForAnyCatalogModel`;
  12 `M365CatalogFetchesSelectedEndpointModelsWithM365Headers`; 13 `M365CatalogRefreshUsesSameEndpoint`;
  14 `MessagesHeaderSetMatchesGatewayContract`; 15 `ResponsesHeaderSetMatchesGatewayContract`;
  16 `AnthropicBetaOnlyOverlayOnMessages`; 17 `CopilotIdentityHeadersAbsentOnAllM365Requests`;
  18 `UuidConversationAndClientCallIdsAreFreshPerRequest`;
  19 `M365ResponsesMessagesOnlyModelObeysCrossWireReach` (exercises both default translate and reach-off 400);
  20 `M365TargetDoesNotUseGithubCatalogOrQuota`.
- `M365TargetGateRouteTests` (18): 1 `LoopbackPeerGets200`; 2 `Ipv6LoopbackPeerGets200`;
  3 `Ipv4MappedLoopbackPeerGets200`; 4 `NonLoopbackPeerGets403`; 5 `NullPeerFailsClosed403`;
  6 `TokenRouteRefused400`; 7 `UsageRouteRefused400`; 8 `ResponsesResourceRoutesRefused400`;
  9 `ChatCompletionsRefused400`; 10 `DecisionsAndEmbeddingsRefused400`; 11 `UnknownRouteRefused400`;
  12 `AllowedNonInferenceRoutesPassWithoutAcquire`; 13 `UnavailableTargetReacquiresOnceThenServes`;
  14 `UnavailableTargetStillUnavailableReturns503`; 15 `NonInferencePathDoesNotReacquireUnavailableTarget`;
  16 `RefusalUsesPathErrorDialect`; 17 `HostEndpointMapCoverageMatchesAllowlist`;
  18 `BaseHostnameAnd127AliasUseM365Gate`.
- `M365TargetStartTests` (20): 1 `M365OnlyBindIgnoresNonLoopbackHostWithWarning`;
  2 `M365OnlyLoopbackHostBindsWithoutWarning`; 3 `MixedRoutingKeepsConfiguredBindHost`;
  4 `UpstreamM365StartsWithNoGithubCredential`; 5 `UpstreamDefaultIsGithub`;
  6 `UpstreamOtherFallsBackToGithub`; 7 `MscAuthAccountFlagBindsToBrokerOptions`;
  8 `ConfigM365AccountAndUpnBindToBrokerOptions`; 9 `ConfigAuthBackendsKeepConfiguredOrder`;
  10 `ConfigInvalidAuthBackendsFailsStartEveryOs`; 11 `CliAuthBackendsOverridesConfig`;
  12 `NonWindowsValidBackendsStartUnavailable`; 13 `M365InitFailureLeavesGithubTargetsServing`;
  14 `MixedRoutingBuildsGithubAndM365Targets`; 15 `ExplicitRoutingStartServesM365WithFakeBroker`;
  16 `M365OnlyHostnameDefaultsToM365Localhost`; 17 `M365OnlyDefaultClientBaseIsLocalhost`;
  18 `GheDomainIgnoredForM365Only`; 19 `GithubCredentialFlagsIgnoredForM365Only`;
  20 `M365StartupDoesNotCallQuotaOrGithubModels`.

`probes/parse-count-thresholds.ts` parses the single table above (header exactly `Class | Project | Threshold |
Composition`) with mdast + GFM and writes `probes/count-thresholds.oracle.json` as
`[{class, project, threshold}]`. `M365TargetThresholdsTests` asserts `count-thresholds.json` equals the oracle entry
for entry. `M365TargetMutationPlanTests` parses the mutation table below and the evidence mutation table and asserts
all 15 rows have unique ids, every result is `caught`, and red/green logs exist; `not run` is not allowed (every
target is under `src/`). `M365TargetMatrixCoverageTests` asserts the core class thresholds sum to 168, the S1-S8/S10
coverage table above matches `scope-coverage.json`/thresholds/smoke names with no unclaimed surface, and the
design-doc row list matches the implementation PR's edits.

## Verification and mechanical Done-when

**Shared clauses.** Every item uses these clauses.

1. **Gate and CI.**
   `dotnet fsi build.fsx gate --group all --json` (local env `NuGetAudit=false`, `CI`/`GITHUB_ACTIONS` unset,
   `DOTNET_CLI_TELEMETRY_OPTOUT=1`, `TESTINGPLATFORM_TELEMETRY_OPTOUT=1`) passes on all tier-1 RIDs. `ci.yml` adds one
   step immediately after the **last existing capture step on the implementation merge-base** (base-relative) and
   before any non-capture verification step:
   `dotnet fsi build.fsx trx-counts --capture --trx artifacts/counts/0019b --thresholds
   docs/evidence/0019b-m365-target/count-thresholds.json` with `GHCP_CI_CODE_COMMIT` set. No existing capture step
   is reordered. The step fails on missing/malformed TRX, failed tests, missing threshold, or extra rows in a
   0019b-owned class. Smoke: `.harness/Ghcp.Harness.fsproj` and `.harness/All.fsx` load `SmokeM365.fs` after
   the last existing `Smoke*.fs` module on the implementation base (base-relative) and before `Smoke.fs`; `Smoke.fs`
   calls `SmokeM365.run` once.

2. **Filtered counts (R-COUNTS).** On the head, each class threshold in the table passes on win-x64, linux-x64 and
   osx-arm64 tier-1 (and tier-2 where built), with `@failed=0`, `@executed=@passed`. For 0019b-owned classes the
   threshold equals the exact number of enumerated rows. `M365ConfigurationTests` keeps all existing 12 row names
   and adds rows to 22 (no existing evidence asserts an exact 12 cap); `ConfigFileStoreTests` (25) belongs to 0019c.
   No 0019b threshold names a class outside this table. The oracle, thresholds, mutation-plan,
   provenance/smoke and matrix-coverage tests above
   are the judging artifacts; they use STJ and `XDocument`, never console scraping. `M365TargetProvenanceTests`
   checks `m365-oracle.json`/`manifest.json` SHA256 and the pinned commit `ee0b3d56`; probes regenerate
   byte-identically with `check-generators.ts`.

3. **Base-red (base-relative on the actual implementation merge-base: current activation main `984df9ab` or later).**
   Commands use the TRX/XDocument or smoke JSON judgment, not console text; environment as clause 1. On that base:
   - New Codec classes (`M365CatalogTests`, `M365HeaderTests`, `M365ModelResolutionTests`, `M365TargetGateTests`,
     `M365TargetThresholdsTests`, `M365TargetMutationPlanTests`, `M365TargetProvenanceTests`,
     `M365TargetMatrixCoverageTests`) match zero tests: run with
     `--results-directory artifacts/0019b/base --report-trx --report-trx-filename base-<class>.trx`, expect exit 8
     (or zero-test TRX with `Counters/@total = 0`). On head each has the threshold above and `@failed = 0`.
   - `M365ConfigurationTests` exists on base with `@total = 12`; the 10 new core row names (7 `authBackends`/binding
     + 3 endpoint) match zero tests on base and pass on head; the existing valid-object row is updated for typed
     `authBackends`, unknown `futureKey`, and `DescribePendingKeys` excluding `m365`, and stays counted in the 12.
   - `AccountRoutingRouteTests` exists on base with `@total = 25`; the old refusal test
     `ExplicitRoutingRefusesM365TargetUntilGoal0019b` passes on base; at head the renamed
     `ExplicitRoutingAcceptsM365Target` passes (same 25 total, no test-count change). The base-red artifact for the
     renamed row is the zero-match filter for `ExplicitRoutingAcceptsM365Target` (exit 8) plus the old-refusal pass
     TRX on base.
   - New core Host classes match zero tests on base (exit 8): `M365TargetCredentialAdapterTests`,
     `M365TargetTrafficTests`, `M365TargetGateRouteTests`, `M365TargetStartTests`.
   - `Smoke.fs` on base reports `ok: true` with no `Goal 0019b ...` checks; head non-Windows artifacts carry both
     core names with `status:"pass"`, Windows artifacts carry the config-validation check and omit the routing/bind
     check; `M365TargetProvenanceTests.SmokeChecks`
     judges `0019b`'s own `smoke-expected.json` and rid-based skip.
   - Base `evidence-guard --json` reports `findings: []`; base has no 0019b evidence or frozen entry. 0019c carries
     the F base-red on its own merge-base.

4. **Behavior checks behind the counts.**
   - Endpoint allowlist/default/built-ins: reject lookalike hosts (`office.com.attacker.test`), IP literals
     (loopback/RFC1918/link-local/public), credentials, query, fragment, non-https; accept the exact Microsoft hosts,
     trailing dot, whitespace/trailing slash normalization, dedup; default is
     `https://loki.delve.office.com/api/v1/llmapi`; built-ins are exactly default + `df.loki` + `msit.loki`; served
     list deduplicates built-ins + saved + selected in first-seen order.
   - Catalog: live-shaped payload of 10 entries (5 Messages Claude, 5 Responses GPT) normalizes to 10; entries with
     `/chat/completions` or no served endpoint are dropped/filtered; empty catalog throws; `reasoning_effort` kept;
     Messages models get `max_output_tokens=128000`; GPT entries get no output ceiling; static fallback has exactly
     the 5 Claude ids and family fallbacks map opus/sonnet/haiku to the `5.5` ids.
   - Headers: exact M365 set, absent Copilot set, distinct UUIDs, overlay only `anthropic-beta`, versions fallback
     `2023-06-01` / `2026-10-16`; Copilot header output unchanged.
   - Credential/traffic: `ApiBase` = selected endpoint; `CurrentToken` no refresh; failure cause <=400 keeps full
     class 2/3 hint with two 600-char entries; 401 returned without re-acquire/replay; 403 model_not_allowed returned
     unchanged; Messages native + Responses traffic reach `<endpoint>/v1/messages` and `<endpoint>/responses`; GPT
     on Messages follows the existing Responses translation with M365 endpoint/headers; no Chat Completions call;
     Responses client on Messages-only `claude-opus-5.5` obeys 0010b `crossWireReach`: default translates to
     `<endpoint>/v1/messages` with M365 headers; `crossWireReach=false` returns 400 `The selected model does not
     support the responses endpoint.` (`param:model`, no upstream call).
   - Gates: loopback peer (IPv4/IPv6/mapped) accepted; null/non-loopback 403; allowed paths pass; `/token`, `/usage`,
     Chat, Responses resources, Decisions, Embeddings, unknown paths 400; unavailable inference triggers one
     single-flight acquisition then 503; recovered broker serves; non-inference paths never acquire; bind rules;
     Host endpoint-map route coverage.
   - Config/start: authBackends invalid/valid, order/default, unknown `futureKey` preservation, precedence,
     `--upstream` fallback (unknown -> github parity), M365-only no GitHub credential, non-Windows unavailable
     without exit, warning text exact.
   - No token value appears in logs, errors, smoke stdout or evidence.

5. **Smoke.** `dotnet fsi build.fsx smoke --json artifacts/0019b/smoke.json` on each tier-1 RID reports `ok:true`.
   Non-Windows RIDs report both core check names; Windows RIDs report the config-validation check and omit the
   non-Windows routing/bind check. `M365TargetProvenanceTests.SmokeChecks` (counted row) judges
   `docs/evidence/0019b-m365-target/smoke-expected.json` and the rid-based skip; `SmokeExpectedTests.cs` is unchanged.
   No WAM or network beyond loopback/mock; egress denied passes.

6. **Test quality (binding).** One mutation id per row below, 15 total, all `caught`/`red`; no `not run` row. Each
   mutation is one physical line under `src/`; placeholders `<...>` are resolved at implementation to the exact
   `<path>:<line>` of the change in that mutation's `<id>.json` (`mutation:{path,line,old,new}`), while numeric
   anchors on existing files are planned targets (the descriptor records the committed line). Proof tests are fully
   qualified TUnit display names, one proof per row, character-exact; simple methods have no parameter suffix.
   `not run` may not exceed 0 (all targets are under `src/`). Mutate the production copy, never tests/fixtures.

   | Id | Area | Proof test (display name) | One-line mutation |
   |---|---|---|---|
   | a01 | M365 headers | `Ghcp.CodecTests.M365HeaderTests.MessagesHeadersCarryAnthropicVersionFallback` | `src/Ghcp/Features/CopilotRequestHeaders/M365Headers.cs:<anthropic-version>` — send `2026-10-21` instead of `2023-06-01` |
   | a02 | M365 headers | `Ghcp.CodecTests.M365HeaderTests.CarriesXllmApiVersionFallback` | `src/Ghcp/Features/CopilotRequestHeaders/M365Headers.cs:<X-Llm-Api-Version>` — send `2025-10-16` instead of `2026-10-16` |
   | a03 | M365 headers | `Ghcp.CodecTests.M365HeaderTests.OnlyAnthropicBetaPlanHeaderIsOverlaid` | `src/Ghcp/Features/CopilotRequestHeaders/M365Headers.cs:<overlay filter>` — allow the Copilot `X-Initiator` overlay through |
   | a04 | M365 catalog | `Ghcp.CodecTests.M365CatalogTests.DropsEntriesWithoutServedEndpoint` | `src/Ghcp/Features/M365Target/M365Catalog.cs:<served endpoint filter>` — retain `/chat/completions` entries instead of dropping |
   | b01 | Credential bound | `Ghcp.HostTests.M365TargetCredentialAdapterTests.UnavailableCauseIsBoundedTo400KeepingFullHint` | `src/Ghcp/Features/M365BrokerCredential/M365BrokerCredential.cs:<400 bound>` — truncate to 300 or start mid-hint so the full hint is lost |
   | b02 | Credential 401 | `Ghcp.HostTests.M365TargetTrafficTests.M365Upstream401IsReturnedWithoutReacquireOrReplay` | `src/Ghcp/Features/M365BrokerCredential/M365BrokerCredential.cs:<RefreshAfterUnauthorizedAsync>` — return the cached token instead of null, replaying the 401 |
   | b03 | Credential ApiBase | `Ghcp.HostTests.M365TargetCredentialAdapterTests.ApiBaseIsTheSelectedEndpoint` | `src/Ghcp/Features/M365BrokerCredential/M365BrokerCredential.cs:<ApiBase>` — use the default endpoint instead of the selected endpoint |
   | b04 | Credential repin | `Ghcp.HostTests.M365TargetCredentialAdapterTests.SelectorChangeUpdatesOptionsAndRepins` | `src/Ghcp/Features/M365BrokerCredential/M365BrokerCredential.cs:51` — negate the selector condition (`options.Selector != next.Selector` / username-only) so identity/flight are not reset |
   | g01 | Gate path | `Ghcp.CodecTests.M365TargetGateTests.RejectsTokenAndUsage` | `src/Ghcp/Features/M365TargetGate/M365TargetGatePolicy.cs:<token/usage refusal>` — add `/token` or `/usage` to the allowlist |
   | g02 | Gate resources | `Ghcp.CodecTests.M365TargetGateTests.RejectsResponsesResources` | `src/Ghcp/Features/M365TargetGate/M365TargetGatePolicy.cs:<responses match>` — accept `/responses/*` resource paths as inference |
   | g03 | Gate peer | `Ghcp.HostTests.M365TargetGateRouteTests.NonLoopbackPeerGets403` | `src/Ghcp/Features/M365TargetGate/M365TargetGateMiddleware.cs:<peer check>` — skip the loopback peer check |
   | g04 | Gate reacquire | `Ghcp.HostTests.M365TargetGateRouteTests.UnavailableTargetReacquiresOnceThenServes` | `src/Ghcp/Features/M365TargetGate/M365TargetGateMiddleware.cs:<unavailable acquire>` — return 503 without attempting initialization |
   | g05 | Gate bind | `Ghcp.HostTests.M365TargetStartTests.M365OnlyBindIgnoresNonLoopbackHostWithWarning` | `src/Ghcp/Features/M365TargetGate/M365TargetGateBind.cs:<loopbackOnly>` — bind the configured `--host` in M365-only mode |
   | r01 | Routing startup | `Ghcp.HostTests.AccountRoutingRouteTests.ExplicitRoutingAcceptsM365Target` | `src/Ghcp/Features/AccountRouting/RoutedAccountStartup.cs:<M365 continue>` — replace the `continue;` in the new `if (kind == AccountTargetKind.M365)` branch of `Prepare` with `throw new InvalidOperationException("accountRouting target \"m365\" is not available until Goal 0019b.");` |
   | r02 | Config applied flag | `Ghcp.CodecTests.M365ConfigurationTests.ValidObjectKeepsUnknownSubKeysAndDeduplicatesEndpoints` | `src/Ghcp/Features/GhcpConfiguration/GhcpConfigKeyRegistry.cs:115` — set `m365` `AppliedInThisBuild` back to `false`, which makes `DescribePendingKeys` list `m365` and fails the proof's pending-key assertion |

   `r01`: the old `:50-56` refusal loop and `M365NotAvailableMessage` are deleted at head; the head line is the
   `continue;` in the new M365 branch of `Prepare` (resolved in `r01.json`; one physical line). One proof only:
   `Ghcp.HostTests.AccountRoutingRouteTests.ExplicitRoutingAcceptsM365Target`. `r02`: proof asserts
   `GhcpConfigKeyRegistry.DescribePendingKeys(file)` excludes `m365`; parse/bind alone would not catch it.
   `b04` targets `:51` (selector condition; `:50` is a brace). The moved `c01`/`c02`/`m01`-`m03`/`d01`/`d02`
   mutations are 0019c's 7 rows.

7. **Evidence (0002c/0002e).** `docs/evidence/0019b-m365-target.md` plus the directory layout in section G;
   `evidence-guard` over the repo reports zero findings. Evidence base is recorded in the implementation PR and in
   every manifest; core base evidence uses the actual implementation merge-base (base-relative). The evidence
   commit records `gate.json`, `smoke.json`, filtered counts per RID/project/class, base-red zero-match TRX +
   old-refusal pass + default smoke, 15 mutation descriptors/logs, and probe outputs. No evidence-only commit
   satisfies a pass condition. 0019c evidence (F rows, 7 mutations, smoke check) is separate; no other goal's
   evidence is edited.

8. **Constraints that must hold.**
   - Adapter counts stay 3 inbound + 3 outbound entry points and 6 + 6 adapters/codecs; no new translator or wire.
   - GitHub routing/headers/catalog/config/CLI/smoke behavior is byte-identical (all existing 0001-0019a tests and
     smoke checks pass; `CopilotHeaders.Apply` output unchanged; existing `M365ConfigurationTests` invalid-endpoint
     arguments and existing 12-row class remain green).
   - No OS check outside `src/Ghcp/Platform/` (`platform-guard`), no banned type/folder names (`naming-guard`),
     no regex/string scraping (`scrape-guard`), no dependencies (`aot-and-dependencies`), no `IL2xxx`/`IL3xxx`.
   - **LOC headroom:** `StartCommand.cs` and `UpstreamDispatcher.cs` have 775/749 lines on `039b0e2f`; re-check their
     actual line counts on the implementation merge-base (`0011a` landed since) and extract before crossing 800; no file may
     cross the 800-line ratchet or 1,000-line cap. Plan extraction before growth: `StartCommand.M365.cs` (partial
     class) for `--upstream`/`--msc-auth-account` composition, `UpstreamDispatcher.Profile.cs` (partial) for the
     header-profile branch if either would cross 800. Do not add lines to existing partials without checking
     `loc-ratchet`.
   - No token/auth header/prompt/body logged or persisted; M365 token memory-only; egress tests never leave loopback
     (or the explicit canary carve-out); no WAM/login in tests or smoke.
   - Every error path named in Scope is asserted; invalid config exits 1 (or 2 for CLI usage) and never silently
     falls back for M365 hard-fail keys. Unknown `--upstream` silently selects `github` as intentional parity.
   - `git diff --check` passes; `dotnet fsi build.fsx evidence-guard --json` returns `findings: []`.

9. **Out of scope.** Dashboard/API/persistence F scope (0019c); broker chain, selection, token cache and backends
   (0019/0019a); the dashboard M365 **UI** panel and its `dashboard-m365.schema.json` contract snapshot (0020);
   `debug` M365 tooling (0021); non-Windows M365 credentials (consumer accounts unsupported); M365 endpoint failover;
   M365-specific benchmark scenarios; 0006c's global `2026-10-21` upgrade (fallback versions and deferred probe per
   owner decision #3). 0010b's Responses -> Messages cross-wire cell is merged and reused, not reimplemented here.

10. **Design-doc edits the implementation PR makes (same PR, before evidence-only commits).**
    - `docs/design.md` goal row for 0019b (completion state at merge; prerequisite 0013a, 0013b, 0019, 0019a;
      owner waiver 2026-12-27 item 78 recorded).
    - `docs/design/parity-matrix.md`: M365 target rows (`:33` dashboard is 0019c; core rows `:124`, `:128`, `:134`,
      `:143`, `:201`, `:202` context), remove `m365-routing-pending` (`:252`); add delta
      `m365-auth-backends-validation` (Bytes: none; ghcp-only hard-fail where ghc-proxy's zod object strips
      `authBackends`), and the `start --upstream` row noting unknown values fall back to `github` as intentional
      parity. Tag all core rows with 0019b; dashboard/schema/config-merge rows stay 0019c.
    - `docs/design/canonical-ir.md`: version table (`:382-384`) records the deferred probe/fallback versions after
      owner decision #3; section 2 target/header profile wording and error dialect/path-normalization reference;
      note 0010b's merged Responses -> Messages cell is reused by M365, no new translator.
    - `docs/design/slice-map.md`: `M365Target`, `M365TargetGate`, `M365BrokerCredential` slices and ownership/rows,
      `CopilotRequestHeaders` `M365Headers`, `ModelCatalog` source seam, `AccountRuntime` nullable GitHub fields.
    - `.harness/slice-dependencies.txt`:
      `AccountRouting -> M365Target`, `AccountRouting -> M365BrokerCredential`;
      `M365Target -> M365BrokerCredential`, `M365Target -> ModelCatalog`, `M365Target -> GhcpConfiguration`;
      `ModelResolution -> M365Target`;
      `M365TargetGate -> AccountRouting`, `M365TargetGate -> M365Target`;
      `StartCommand -> M365Target`, `StartCommand -> M365TargetGate`, `StartCommand -> M365BrokerCredential`;
      `M365Command` already has its edges. `M365BrokerCredential -> M365Target` is **not** an edge (credential throws
      Kernel `UpstreamTargetUnavailableException`; `M365Target` records state). 0019c adds registry/dashboard edges.
    - `docs/design/aot-and-dependencies.md`: no new package; document M365Headers/profile and M365Target slices under
      the existing AOT/trimming notes.
    - `docs/design/security.md`: update M365 gate section (`:168-190`) to cite implemented gate/bind and
      no-token/no-log rules (no new policy).
    - `docs/design/harness-and-ci.md`: add the 0019b CI count capture step after the last existing capture step on
      the implementation base (base-relative), the two core smoke checks (`Goal 0019b m365 config validation`,
      `Goal 0019b m365 routing gate and bind`) and `SmokeM365.fs` load order (mirroring 0013b at `:135-145`).
    - Dashboard/schema/contract export edits are 0019c's (no `contract/dashboard/*` edit in 0019b).
    - `.harness/evidence-frozen.txt`: append `0019b-m365-target` only in the merging PR when `Done` is first word of
      the goal `Status:` and the goal-table cell.

## Section H pins (existing tests/files the implementation edits)

Every pin below is intentional; unlisted files must remain byte-identical. Re-verify line numbers on the actual
implementation merge-base (base-relative; activation main `984df9ab` or later).

| File | Pin / reason |
|---|---|
| `src/Ghcp/Features/GhcpConfiguration/M365Config.cs:9-14` | Add typed `AuthBackends`; verify all constructor callers (`GhcpConfigKeyRegistry`, config tests, `M365Command` bindings); unknown `futureKey` stays in `Extensions`. |
| `src/Ghcp/Features/GhcpConfiguration/GhcpConfigKeyRegistry.cs:115,233-280` | `m365` `AppliedInThisBuild=true`; parse/validate `authBackends`; preserve unknown subkeys; `DescribePendingKeys` excludes `m365`. |
| `tests/Ghcp.CodecTests/M365ConfigurationTests.cs` | Existing 12 rows stay names (`InvalidEndpointFailsNamingTheKey` args, `ValidObjectKeepsUnknownSubKeysAndDeduplicatesEndpoints` updated for typed `authBackends`, unknown `futureKey`, dedup endpoints and `DescribePendingKeys` excludes `m365`, `GheDomainIsKeptForTheCommandRefusal`); add 7 rows (`AuthBackendsDefaults`, `KeepConfiguredOrder`, `RejectUnknownBackend`, `RejectDuplicateBackend`, `RejectEmptyList`, `RejectNonArrayOrNonString`, `OptionsBindAccountUpnAndFlagPrecedence`) + 3 endpoint rows (`DefaultEndpointIsLoki`, `BuiltInsAreTheThreeMicrosoftGateways`, `ServedEndpointListDeduplicatesBuiltInsSavedAndSelected`). |
| `tests/Ghcp.CodecTests/GhcpConfigResilienceTests.cs` | Round-trip/refused-UTF16 tests exercise `m365` shape; update expectations only for typed `authBackends`, preserve unknown-key behavior. |
| `tests/Ghcp.HostTests/AccountRoutingRouteTests.cs:397-416` | Rename/rewrite `ExplicitRoutingRefusesM365TargetUntilGoal0019b` to `ExplicitRoutingAcceptsM365Target`: direct `RoutedAccountStartup.Prepare` assertion that m365 target compiles without GitHub credential/WAM (25 rows unchanged; no CLI startup). |
| `tests/Ghcp.HostTests/ConfigCommandTests.cs:104-117` | Existing `InvalidM365FailsEveryCommandNamingTheKey` stays unchanged; invalid `authBackends` covered by `M365ConfigurationTests` and config-validation smoke, no new case here. |
| `src/Ghcp/Features/M365BrokerCredential/M365BrokerCredential.cs:6-58,158-238` | Implement `IUpstreamBearerSource` (throw-only), 400 bound, 401 null, profile/ApiBase; `UpdateOptions` selector condition at `:51` pinned by b04; no reference to `M365TargetState`. |
| `src/Ghcp/Features/M365BrokerCredential/M365BrokerOptions.cs` | Bind `AuthBackends`/account/upn from config/flag; existing `Validate` messages stay. |
| `src/Ghcp/Features/M365Command/M365Command.cs` | Compose config `m365.*` with flag precedence; existing commands/counts unchanged. |
| `src/Ghcp/Features/StartCommand/StartCommand.cs`, `StartCommandOptions.cs` | Add `--upstream`/`--msc-auth-account` parsing/help and M365-only routing; default github unchanged; 775 LOC -> extract `StartCommand.M365.cs` before crossing 800. |
| `src/Ghcp/Features/AccountRouting/AccountRuntime.cs:17-43` | Add `M365TargetState? M365`; make `GitHubToken`/`GitHubApiBaseUrl` nullable (`string?`/`Uri?`) for M365 (null, not empty placeholder); GitHub paths assert non-null. |
| `src/Ghcp/Features/AccountRouting/RoutedAccountDescriptor.cs`, `RoutedAccountStartup.cs:48-57` | M365 descriptor shape or nullable GitHub pair; remove M365 refusal loop/`M365NotAvailableMessage`; add explicit `if (kind == M365) { continue; }` branch (r01); build M365 runtime in startup. |
| `src/Ghcp/Features/AccountRouting/RoutedHostingFactories.cs` | Compose M365 target, gate middleware and invariant route map. |
| `src/Ghcp/Features/ModelCatalog/ModelCatalog.cs` | Add target-neutral source seam; existing GitHub constructor/behavior/tests unchanged. |
| `src/Ghcp/Features/ModelResolution/ModelResolver.cs` | M365 family fallbacks for `Scope.Messages`; GitHub fallback selection unchanged. |
| `src/Ghcp/Features/UpstreamDispatch/UpstreamDispatcher.cs:173-174,287-326,719` | Profile-aware header application; M365 401 no refresh; `ApiBase` from bearer; 749 LOC -> extract partial before crossing 800. |
| `src/Ghcp/Kernel/UpstreamCredentials/UpstreamBearer.cs`, `IUpstreamBearerSource.cs`, `UpstreamTargetUnavailableException.cs` (new) | Optional header profile; Kernel exception with cause; no breaking callsite changes. |
| `src/Ghcp/Kernel/ProxyErrors/ProxyErrorMapping.cs:54-57` context | Map `UpstreamTargetUnavailableException` to 503 LocalRefusal; existing mappings unchanged. |
| `src/Ghcp/Features/CopilotRequestHeaders/M365Headers.cs` (new) | M365 header profile/overlay; `CopilotHeaders` untouched. |
| `src/Ghcp/Features/Hosting/*` | Wire `M365TargetGateMiddleware`, route table and bind policy; default GitHub pipeline unchanged. |
| `tests/Ghcp.HostTests/HostFixture.cs` | Add head-only M365/fake-broker, peer, route-map hooks; default fixture unchanged. |
| `tests/Ghcp.HostTests/HostTestTimeoutPolicyTests.cs` | Add the four new core Host test classes (`M365TargetCredentialAdapterTests`, `M365TargetTrafficTests`, `M365TargetGateRouteTests`, `M365TargetStartTests`) to the timeout-policy scan (existing classes unchanged; `M365DashboardApiTests` is 0019c). |
| `tests/Ghcp.CodecTests/CodecTestTimeoutPolicyTests.cs` | Add the new core Codec classes (`M365CatalogTests`, `M365HeaderTests`, `M365ModelResolutionTests`, `M365TargetGateTests`, `M365TargetThresholdsTests`, `M365TargetMutationPlanTests`, `M365TargetProvenanceTests`, `M365TargetMatrixCoverageTests`) to the timeout-policy scan (existing classes unchanged; 0019c adds its own classes). |
| `tests/Ghcp.HostTests/FakeM365Broker.cs` | Reuse/extend fake broker for M365 target Host tests (no WAM). |
| `.harness/Smoke.fs`, `.harness/SmokeM365.fs` (new), `.harness/Ghcp.Harness.fsproj`, `.harness/All.fsx` | Add `SmokeM365.fs` after the last existing `Smoke*.fs` module on the implementation base (base-relative) and before `Smoke.fs`; call `SmokeM365.run` once; existing checks unchanged. |
| `tests/Ghcp.CodecTests/Fixtures/M365Target/*` (new) | `m365-oracle.json`, `scope-coverage.json`, `manifest.json`; no test fixture outside is edited. |
| `tests/Ghcp.HostTests/Fixtures/M365Target/*` (new, if any) | Host parity fixtures; no existing fixture edited. |
| `.github/workflows/ci.yml` | Insert the 0019b `trx-counts --capture` step after the last existing capture step on the implementation base (base-relative); no other step edits. |
| `.harness/evidence-frozen.txt` | Append `0019b-m365-target` only at merge. |
| `docs/design/{design,slice-map,canonical-ir,security,parity-matrix,aot-and-dependencies,harness-and-ci}` | Contract/design edits listed in clause 10. `docs/design.md` row is updated in this activation PR to Ready, prerequisite 0013a/0013b/0019/0019a, with the 2026-12-27 item 78 waiver note. |
| `tests/Ghcp.HostTests/M365CommandTests.cs` | No required change; existing 0019/0019a command tests must stay green. |

No shipped/Ready/Done goal file other than `docs/design.md` and the design files above is edited; cookbook/probe
manifests for 0019/0019a/0013a/0013b remain unchanged. `NamingGuard` roots/rules are unchanged (new slices use
existing roots; fixture directories mirror slice names). Dashboard/persistence rows and 0019c pins are in the
0019c contract.

## Change log

- 2026-12-27 (activation r5, owner decision item 78): split at the F seam; **2026-12-27 owner decision (item 78): split at F seam; 12 h waiver approved for 0019b core (~16.5 h band 15-18 h) under the owner standing rule (<=24 h, review confirmed no clean smaller split)**.
  Moved dashboard/API/persistence (F1-F3, 7 mutations, smoke check 2,
  58 cases (30 Codec + 28 Host), schema regeneration/handoff, and config merge/registry methods) to
  `0019c-m365-dashboard-persistence.md`. Core is Ready with prerequisite 0013a, 0013b, 0019, 0019a:
  168 cases (92 Codec + 76 Host), 15 mutations, two smoke checks, base-relative anchors on current main
  `984df9ab`; 0010b merged crossWireReach reuse adopted; Status Ready; no product code touched.
- 2026-12-27 (activation r1-r4): full contract body written and revised through review rounds r1-r4 (r3/r4 fixes:
  accounts/models/overview projections, schema consequence, required slice edges, corrected yardsticks); all F
  content superseded by the 0019c split above.
- 2026-12-16: split from former 0019; broker chain/backend B -> 0019, backend A -> 0019a.
