# 0019b - M365 Copilot gateway as a route target (gates, traffic, API)

Status: Provisional (2026-12-27 activation r3, review-r2 fixes: blocked on Goal 0016c merge and owner re-cost/split decision; not dispatchable)

Activation: full contract body below; see "Re-cost and owner decision" for the 12 h ceiling. Re-pin on the 0016c merge
commit before dispatch; implement only after 0016c lands. Any Section F re-pin uses that commit.

Prerequisite: **0016c merged** (which implies 0016a and 0016b merged), plus 0013a, 0013b, 0019 and 0019a merged at
`039b0e2f`. 0013a/0013b/0019/0019a are merged; 0016a/0016b/0016c are the Goal 0016 split in PR #42, and 0016c owns
metadata refresh and contract export.

Base for implementation: the **0016c merge commit**. The activation base for core rows is `039b0e2f` (PR #41, Goal
0013b); every F row, F base-red check and Section H F pin re-pins on the 0016c merge commit. `M365ConfigurationTests`, `ConfigFileStoreTests`,
`AccountRoutingRouteTests`, `M365EndpointSchema`, `M365BrokerCredential`, `M365BrokerOptions`, `M365FailureText`,
`M365Command` and the reserved `m365` target kind are verified on `039b0e2f`.

Design: [canonical-ir section 2](../docs/design/canonical-ir.md) (targets orthogonal to wires; M365 target, header
profile and version table), [security](../docs/design/security.md) (M365 token boundary, loopback gate, allowlist),
[slice-map](../docs/design/slice-map.md) (`M365Target`, `M365TargetGate`, `M365BrokerCredential`, `DashboardM365`);
D15-D17

Parity rows: M365 gateway target, M365 target gates, M365 endpoint settings and header contract, `config.json`
`m365.*` (including `authBackends` and unknown sub-key preservation), `start --upstream m365`,
`--msc-auth-account`, dashboard `/dashboard/api/m365*`, account deletion of `m365`, accounts/models/overview M365
projection fields, and refresh M365 fields.

Pinned reference: ghc-proxy `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` (short `ee0b3d56`, clean checkout at
`Q:/.tools/temp/ghc-proxy-ee0b3d56`). Behavioural reference only; never port line by line.

Split from the former 0019 (2026-12-16): the broker chain and backend B are [0019](0019-m365-broker-chain-winrt.md),
backend A is [0019a](0019a-m365-broker-msalruntime.md). Per the P2-1 owner ruling (Option A), the `ConfigFileStore`
`m365` merge, the three moved `ConfigFileStoreTests` rows, the moved `m365`-merge mutation and the M365
`persistOrFail` messages/methods moved here from 0013b. Goal 0016 split (PR #42) into 0016a (monitor API/guard),
0016b (account mutations/API) and 0016c (refresh/contract export).

## Re-cost and owner decision

**Honest size: 23.0 h, band 20-26 h.** This is above the 12 h contract ceiling and the owner must decide whether to
waive the ceiling for one contract or split. The estimate includes the review-r1/r2 additions (0016c M365 refresh
and overview-health branches, M365 accounts/models/overview projection branches with schema regeneration, endpoint
rows, smoke provenance, and the schema decision). Yardsticks: 0013b 128 cases
/ 11.0 h; 0016a 151 / 11.75 h; 0016b 80 / 10.75 h; 0016c 25 / 4.5 h; 0010a/0010b 21.25/22 h (waived). This goal:
**220 cases** (117 Codec + 103 Host), two new code slices, a dispatcher header profile, a gate and dashboard/refresh
mutations.

| Area | Work | Estimate |
|---|---|---|
| A | `M365Target` slice: endpoints/builtins, typed catalog + static fallback, family rewrites, availability state, initializer, routed runtime wiring, `ModelCatalog` source seam, nullable GitHub runtime fields | 4.0 h |
| B | `M365Headers` + `UpstreamHeaderProfile` on the bearer path, `UpstreamDispatcher` profile switch, 401 passthrough, header/emergency tests | 2.5 h |
| C | `M365BrokerCredential` as `IUpstreamBearerSource` (throw-only); `M365Target` wrapper records state, bounded cause, endpoint/`ApiBase`, `UpdateOptions` selector repin, no replay | 2.0 h |
| D | `M365TargetGate` slice (peer/path/availability policy), error dialect, loopback-only bind rule | 3.0 h |
| E | `m365.authBackends` schema/validation, config precedence, `start --upstream m365`, `--msc-auth-account`, `M365Command` composition, non-Windows unavailable behavior | 2.5 h |
| F | `ConfigFileStore.UpdateM365Async`, `AccountRegistry` M365 register/configure/remove methods and persist messages, dashboard `/dashboard/api/m365*` (Endpoint/Handler), accounts/models/overview + refresh M365 branches and affected schema regeneration, 0016-dependent tests | 6.5 h |
| G | Fixtures/mock, three smoke checks + 0019b provenance, mutation plan (22), count thresholds, provenance/oracle tests, base-red and evidence mechanics | 2.5 h |
| | **Total** | **23.0 h (20-26 h)** |

**Seam analysis and split check (r1 review: F seam is clean).**

- Core target (A-E plus the shared half of G) is **14.0 h + ~2.5 h = 16.5 h** (band 15.5-18 h); it is still over 12 h
  and cannot ship without target, credential, gates, headers, catalog, CLI/config and smoke/evidence.
- Dashboard/persistence (F) is **6.5 h** (band 6.0-7.5 h) and requires **0016c** (which implies 0016a and 0016b). It has
  production callers (dashboard routes/registry) and no core dependency, so an `0019c` split is clean but needs a
  second evidence set (~1 h): 0019c is **~7.5 h** (F 6.5 + ~1 h evidence), or ~7 h before the review-r2 P2-A 0.5 h;
  split total is ~16.5 + 7.5 = ~24.0 h (and leaves frozen 0013a/0013b "0019b" text loosely stale).
- Cutting B or D out of core leaves an M365 target that sends Copilot identity headers or exposes `/token`, `/usage`
  and non-loopback peers to the Microsoft bearer: not a shippable intermediate. Cutting C leaves no credential path.

**Decision requested (owner; presented neutrally — Opus r1 review recommended Option 2, split at the F seam):**

1. **Option 1 — single contract:** waive the 12 h ceiling for 0019b as one ~23.0 h contract after **0016c** merges,
   same pattern as 0010b's dated waiver. Then set `Status: Ready` and dispatch after 0016c merges.
2. **Option 2 — split at the clean F seam:** `0019b` core (~16.5 h, still needs a waiver; prerequisites
   0013a/0013b/0019/0019a, all merged) and `0019c` dashboard/persistence (~7.5 h, <= 12 h, no waiver; prerequisite
   **0016c**, not 0016b). If the owner chooses split, a follow-up restructures this file and the goal table/deltas.
3. **Deferred live version probe (operator confirmation):** no live broker account is available for tests/smoke.
   0019b ships fallback `anthropic-version: 2023-06-01` and `X-Llm-Api-Version: 2026-10-16` (ghc-proxy
   `m365-upstream.ts:17-18`) and records the deferral in `docs/design/canonical-ir.md:355`; no `2026-10-21` request
   actions are added. Confirm this deferral (0006 precedent) or supply a dated owner-run live probe.

Until the owner decides (1 vs 2, and 3) and 0016c merges, this goal stays `Provisional`; do not dispatch it.

## Why

Windows users serve Microsoft 365 Copilot models next to GitHub accounts on one listener. The broker credential and
backends from 0019/0019a become one more `RouteTarget`/`IUpstreamBearerSource` (`M365Target`), with the gateway's own
base URL, catalog, header contract and security gates. This is a route target, not a wire: **no wire adapter is added
(3 inbound + 3 outbound entry points stay 3 + 3)** and no translator or patch list is added. The M365 gateway serves
Messages models on `/v1/messages` and GPT models on `/responses`; target x wire routing already exists.

## Starting point (verified on `039b0e2f`)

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
  and per-path serialization; `ConfigFileStoreTests` has 22 cases.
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
  transaction, snapshot and publish/republish (dashboard mutations and `AccountManagementMutationTests` moved to 0016b).
  The `m365`-specific `ConfigFileStore` merge, `AccountRegistry` M365 methods and `persistOrFail` messages are not
  merged and are this goal's section F.
- **Not merged (0016 split, PR #42).** 0016a (monitor API, `DashboardAccessGuard`, quota cache, overview/requests/
  models/behavior, `AccountRuntime` metadata fields), 0016b (`AccountRegistry` add/remove/default, mutation
  queue/journal/publish/republish, account API routes and `DELETE /dashboard/api/accounts/:name`) and 0016c
  (`POST /dashboard/api/refresh`, `DashboardMetadataRefresher`, `DashboardContract`/contract export) are Ready
  contracts, ordered 0016a -> 0016b -> 0016c. 0016a's overview types are `DashboardQuotaCache`,
  `DashboardQuotaProjection`, `DashboardAccountHealth`, `DashboardOverviewEndpoint`/`Handler`; 0016c owns the
  10-file contract export. 0016a/0016b currently pin `auth.upstream`/models `upstream:"github"`, accounts
  `upstream:"github"` and GitHub health status `ok|unknown|missing` (0016a:336-337,360-362; 0016b:258-261), while
  ghc-proxy's contract carries `Upstream = 'github'|'m365'` and `DashboardGithubHealth.status` including
  `not_applicable` (`contract.ts:9,28,41`). This goal consumes **0016c** (implies 0016a/0016b), updates those M365
  branches and regenerates the affected existing schemas, and adds only M365.

## Reference map (pinned `039b0e2f`; ghc-proxy `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f`)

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
| `m365` config schema and merge | `src/lib/config.ts:63-68,126-131,289-292` | `M365Config.cs:9-14`, `GhcpConfigKeyRegistry.cs:115,233-280`, `ConfigFileStore.cs:17-96` |
| Routing/start acceptance | `src/start.ts:469-485`, `src/lib/account-routing.ts` | `RoutedAccountStartup.cs:48-57` (`M365NotAvailableMessage` removed), `AccountRoutingCompiler.cs:10-13` |
| Dashboard M365 projection | `src/routes/dashboard/m365.ts:42-154`, `src/routes/dashboard/handler.ts:280-303` | new `DashboardM365Endpoint`/`DashboardM365Handler`; 0016a overview/health types |
| Accounts/models/overview M365 projections | `src/routes/dashboard/handler.ts:138-142,178,184,254-256`, `src/routes/dashboard/contract.ts:9,28,41` | 0016b accounts branch + 0016a models/overview branches; regenerate affected schemas |
| Refresh M365 branch | `src/routes/dashboard/metadata-refresh.ts:142-153` | `DashboardMetadataRefresher` (0016c) |
| Dashboard M365 routes/schemas | `src/routes/dashboard/route.ts:97-107,178-262` | new `DashboardM365Endpoint`/`Handler` under 0016a/0016b guard |
| Registry M365 register/configure/remove | `src/accounts/manager.ts:367-523,560-568` | `AccountRegistry.cs` (0016b transaction/journal); M365 methods added here |
| Contract export pin | `DashboardContractCatalog` 10 files (0016c) | 0019b regenerates affected existing `dashboard-{accounts,models,overview}` schemas, catalog stays 10; 0020 adds `dashboard-m365.schema.json` and updates to 11 |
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
- `M365TargetState` — per-target availability (`Ready` or `Unavailable` with bounded `Cause`), selected account
  identity (`username`, `tenant`), token expiry, and catalog/model snapshot. No token is stored in the projection or
  logged.
- `M365Target` — per-runtime composition object used by `AccountRuntime` and implements `IUpstreamBearerSource` as a
  thin wrapper: delegates token/profile/ApiBase to `M365BrokerCredential`; catches `UpstreamTargetUnavailableException`
  from acquisition, records the bounded cause on `M365TargetState`, and rethrows. It owns selected endpoint,
  credential, `ModelCatalog` (target-neutral source seam), state, `InitializeAsync`, and dashboard read helpers
  (`Models`, model count, serving backend, install state via `GetInstallState` only). `AccountRuntime` gains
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
  `M365BrokerCredential.UpdateOptions`; selector changes repin through existing `:51` reset. Endpoint changes are
  applied by replacing the runtime (`DashboardM365`/`AccountRegistry` rebuild), leaving in-flight requests on the old
  runtime; persistent endpoint choices survive target removal and broker changes.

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
- **Responses client on a Messages-only M365 model.** `POST /v1/responses` (or `/responses`) with `claude-opus-5.5`
  returns 400 (OpenAI dialect), `invalid_request_error`, message
  `The selected model does not support the responses endpoint.`, `param: "model"`, with no upstream call and no
  `chat/completions` attempt. M365 models advertise only `/v1/messages` or `/responses`; the catalog strips
  `/chat/completions`, so `ResponsesChatCompletionsFallback` cannot enable Chat. This matches ghc-proxy
  (`routes/responses/handler.ts:115`, `routes/responses/capabilities.ts:5-8`). Goal 0010b's Responses -> Messages
  translated cell is Provisional and is **not a prerequisite**; if 0010b merges first, its contract must re-pin this
  row (the default 400 is the 0019b contract).
- Refusals emitted by the gate use `ErrorDialect.ForPath` on the normalized path: `/v1/messages` and
  `/v1/messages/count_tokens` get the Anthropic envelope; `/responses`, `/v1/responses` and other paths get the
  OpenAI envelope. One trailing slash is removed before the dialect rule (`/v1/messages//` is not a Messages path).
  Statuses/messages are exactly section D. Unknown hostname 421 keeps the existing dialect rule.
- Version policy: ship `anthropic-version: 2023-06-01` and `X-Llm-Api-Version: 2026-10-16`, matching ghc-proxy
  `m365-upstream.ts:17-18`; the activation probe cannot run without an owner broker account. Record the date and
  "probe deferred" in `canonical-ir.md:354-356` at implementation (0006 precedent), subject to owner decision #3.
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
- `GetInstallState`/`StatusAsync`/`AccountsAsync`/`SignInAsync` are passed through; the dashboard read path does not
  acquire a token or probe accounts, and reads only the local `GetInstallState` state.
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
- `config.json` persistence of `m365` is section F; reading/writing through `ConfigFileStore` must preserve unknown
  top-level lexemes and unknown sub-keys.

### F. Config merge, account registry and dashboard API (requires 0016c; implies 0016a and 0016b)

These rows land only after 0016c's merge (implies 0016a and 0016b), using its dashboard guard, STJ projection
contracts, account mutation transaction/journal, snapshot and publish/republish, `DashboardMetadataRefresher` and
contract export. `DashboardM365` is the new slice; HTTP slice names follow NamingGuard R6:
`DashboardM365Endpoint` + `DashboardM365Handler` (path `src/Ghcp/Features/DashboardM365/`).

**F1. `ConfigFileStore.UpdateM365Async` (moved from 0013b; delta `config-m365-merge`, Bytes: none).**

- Signature: `UpdateM365Async(M365ConfigUpdate? update, bool failOnReadError, CancellationToken ct)` where
  `M365ConfigUpdate` carries optional `Account`/`Upn` (string, with null meaning clear), `Endpoint`/`Endpoints`
  (validated `M365EndpointSchema`) and `AuthBackends` (optional list). `update == null` removes the top-level `m365`
  key.
- Read the stored raw `m365` object; merge typed known properties (`account`, `upn`, `endpoint`, `endpoints`,
  `authBackends`) in place (replace an existing property without moving it), append a missing property, remove a
  stored property when the update value is JSON `null`; preserve all untouched known and **unknown** sub-keys (for
  example `futureKey` or a nested object) and all other top-level key lexemes/order. `authBackends` is a typed known
  field after section E, so it is **not** the dropped-unknown-sub-key example; unknown sub-keys such as `futureKey`
  are preserved. Serialize with the existing `ConfigFileStore` 2-space LF/no-trailing-newline writer.
- Validate the merged known fields, including the Microsoft-host endpoint allowlist and `authBackends` validation,
  before writing; an invalid merged object throws `ConfigFieldException` (`config.json m365 is invalid: ...`) and
  leaves the file byte-identical. Read errors obey `failOnReadError` as existing `UpdateFieldAsync`; no silent
  overwrite on a hard-fail read.
- The moved mutation (r2 `c05`): mutating the stored-object raw seed so the merge starts from an empty typed object
  (reconstructing only known fields) drops unknown sub-key `futureKey` and must fail the preservation test.
  `M365UpdateMergesKnownPropertiesAndPreservesUnknownSubKey` includes a stored `futureKey` nested object and verifies
  it survives a known-field update.

**F2. `AccountRegistry` M365 mutation methods and persist messages (moved from 0013b).**

- Methods: `RegisterM365TargetAsync`, `RemoveM365TargetAsync`, `ConfigureM365TargetAsync`, `PersistM365TargetAsync`
  plus shared `M365TargetInput`/`M365TargetUpdate` parsing. Each runs
  through 0016b's existing mutation serialization/journal transaction; routing and `m365` settings persist atomically;
  publish/republish rules match 0016b (register warms the new runtime after commit; configure restores the previous
  committed snapshot and table on failure; remove keeps in-flight requests on the old runtime; endpoint save while
  unregistered is allowed without adding a target, while account/hostname/register require registration where
  ghc-proxy does).
- Exact errors: `Invalid M365 target settings.` (400), `The M365 target is already registered.` (409),
  `The M365 target is not registered.` (404),
  `The M365 target is the only target and cannot be removed.` (409),
  `Choose another default target before removing the M365 target.` (409), `This process cannot persist target
  changes.` (409); hostname conflicts use the existing 409 hostname messages and `parseHostname` 400.
- Exact `persistOrFail` failure messages: `Could not update the M365 target.`, `Could not register the M365 target.`,
  `Could not remove the M365 target.` A failed publish restores the previous snapshot/journal exactly (tested).
- `DELETE /dashboard/api/accounts/:accountName` with `accountName == "m365"` routes to M365 removal (0016b's delete
  route); removing M365 never deletes a Windows/WAM account. Registering is reserved: GitHub credential/routing paths
  still reject the name `m365`.
- Runtime effects: account/UPN/`authBackends` changes call `M365BrokerCredential.UpdateOptions` (selector change
  repins; `authBackends` changes apply to the next chain pass); endpoint changes rebuild the M365 runtime and catalog,
  leaving in-flight requests on the previous runtime; hostname change updates routing only. A blank account
  registration clears saved `m365.account` and returns to `--msc-auth-account`/`upn`; explicit `--msc-auth-account`
  is never written to `config.json`. This is the `AccountRegistry -> M365BrokerCredential` edge.

**F3. Dashboard routes, projection, overview and refresh (`DashboardM365` + 0016a/0016b/0016c branches).**

- `GET /dashboard/api/m365` projection: `registered`, `endpoint`, `endpoints` (built-ins + saved + selected,
  deduplicated), optional `hostname`, `account`, `username`, `tenant`, `tokenExpiresAt`, `modelCount`, `models`,
  `availability` (`ready` or `unavailable` with bounded cause), `routing` rows (`target`, `hostname`, `kind`,
  `isDefault`), `client` (`baseUrl`, `model`), `onboarding` (`available` or `unavailable` with reason for a process
  without account management), plus ghcp-only `servingBackend` (`LastServingBackend`) and `installState`
  (`M365BrokerCredential`/`GetInstallState` only, no token acquisition). Both ghcp-only fields are a deliberate
  dashboard-API addition (delta `m365-dashboard-fields`, Bytes: none). `client.model` prefers the first
  `/v1/messages`-capable catalog model, then the first model, then `claude-opus-5.5`. Unregistered projection reports
  `registered:false`, defaults and `modelCount:0`, `models:[]`, routing table rows, and does not acquire a token.
- **Accounts list M365 row (0016b `DashboardAccountsHandler`).** `GET /dashboard/api/accounts` reports an M365 row
  with `upstream: "m365"`, `identity = mscAuthUsername ?? mscAuthUpn` (omitted when both are absent),
  `tenant = mscAuthTenant || "Microsoft 365"`, and health from the M365 health/quota branches (`handler.ts:138-142`;
  ghc-proxy `contract.ts:9,41,251-259`). Tested in
  `M365DashboardApiTests.AccountsRowProjectsM365UpstreamIdentityAndTenant`.
- **Models catalog M365 upstream (0016a `DashboardModelsHandler`/projection).** `GET /dashboard/api/models` reports
  `target.upstream: "m365"` for an M365 target and `upstream: "m365"` for each M365 entry in `targets[]`; GitHub
  targets stay `"github"` under mixed routing (`handler.ts:178,184`; `contract.ts:9,162-174`). Tested in
  `M365DashboardApiTests.ModelsTargetAndTargetsReportUpstreamM365`.
- `POST /dashboard/api/m365/probe` — readiness/platform/helper/account probe through the credential/broker (no WAM
  unless explicitly required; fake brokers in tests). `POST /dashboard/api/m365/sign-in` — body `{upn?: non-empty}`
  strict schema; invalid body 400 `Invalid M365 sign-in request.`; calls `SignInAsync` only on explicit action,
  returns identity fields without tokens, leaves selected account unchanged until configured; broker failure maps 502
  with the broker message. `POST /dashboard/api/m365/register` (body `{account?: string|null, hostname?: non-empty,
  endpoint?}`, strict) invalid -> 400 `Invalid M365 target payload.`; returns the updated projection.
  `POST /dashboard/api/m365/account` (same schema, `account` only; invalid -> 400 `Invalid account selection
  payload.`), `POST /dashboard/api/m365/hostname` (requires `hostname`; invalid -> 400 `Invalid hostname payload.`),
  `POST /dashboard/api/m365/endpoint` (body `{endpoint, endpoints?}`, strict; invalid -> 400 `Invalid M365 endpoint
  payload. Use an HTTPS URL on a Microsoft host without credentials, query, or fragment.`). All mutations use
  0016a/0016b dashboard guard/CORS/base headers and return the projection. Endpoint payload validation calls
  `M365EndpointSchema` directly from `DashboardM365` (the `DashboardM365 -> GhcpConfiguration` edge).
- **Overview M365 branch (0016a types).** `DashboardAccountHealth`/`DashboardOverviewEndpoint`: M365 target reports
  `auth.upstream = "m365"` and `auth.identity = mscAuthUsername ?? mscAuthUpn` (`handler.ts:254-256`),
  `quota.status = not_applicable` (no GitHub quota call), `github.status = not_applicable`, and `copilotHealthy`
  includes the availability-aware condition (`M365TargetState` is not `Unavailable`) so an unavailable target
  degrades copilot/overall health (`handler.ts:280-303`, specifically `:285-303`). Tokens are never exposed.
  Covered by `M365DashboardApiTests.OverviewAuthReportsM365UpstreamAndIdentity` plus
  `M365OverviewQuotaIsNotApplicable`/`M365OverviewUnavailableTargetDegradesCopilotHealth`.
- **Refresh M365 branch (0016c `DashboardMetadataRefresher`).** For an M365 account,
  `metadata-refresh.ts:142-153` skips `refreshGitHubIdentity`, sets `github.status = not_applicable` and
  `quota.status = not_applicable` (no quota cache refresh), while the model source still refreshes through the M365
  catalog. Aggregate status excludes `not_applicable`; a model failure follows the normal stale/unavailable rule.
  This row is implemented in 0016c's `DashboardMetadataRefresher` and tested in
  `M365DashboardApiTests.RefreshReportsM365GithubAndQuotaNotApplicable`.
- **Contract schema decision (pinned; schema consequence).** 0019b keeps 0016c's `DashboardContractCatalog` at
  exactly **10 files** and does not add `dashboard-m365.schema.json`, but M365 value sets are schema-visible:
  ghc-proxy has `Upstream = 'github' | 'm365'`, `DashboardQuotaStatus` including `not_applicable`, and
  `DashboardGithubHealth.status` `ok|unknown|missing|not_applicable` (`contract.ts:9,28,41`), while 0016a/0016b pin
  `upstream:"github"` and `ok|unknown|missing` (0016a:336-337,360-362;
  0016b:258-261). Therefore 0019b updates the 0016a/0016b DTOs (overview auth upstream/quota/github status, accounts
  upstream/quota/github status, models target/targets upstream) and regenerates the affected existing checked-in schemas
  `dashboard-overview.schema.json`, `dashboard-accounts.schema.json` and `dashboard-models.schema.json` through
  0016c's `Ghcp.ContractExport`; 0016c `DashboardContractExportTests`/fixtures are updated only where they pin the
  narrower value set, and `ui-contract --check` passes. `dashboard-metadata-refresh.schema.json` stays unchanged
  because 0016c's `DashboardMetadataStatus` already includes `not_applicable`. `0020` (M365 dashboard panel) depends
  on 0017 -> 0018 -> 0016a/b/c and is the sole UI consumer; 0020 adds `dashboard-m365.schema.json`, regenerates the
  TS client and updates 0016c's catalog count from 10 to 11 (handoff recorded in goal 0020).

### G. Fixtures, mock, smoke, harness and evidence

- Codec fixtures under `tests/Ghcp.CodecTests/Fixtures/M365Target/`:
  - `m365-oracle.json` (sanitized ghc-proxy-derived header/catalog/fallback/paths/version expectations, pinned
    `ee0b3d56`; no tokens or account identifiers);
  - `scope-coverage.json` (S1-S10 surface-to-class/smoke map);
  - `manifest.json` (sha256 of every fixture, reference commit, generator inputs/outputs).
  The normalization oracle is generated by `probes/generate-m365-oracle.ts` from the pinned ghc-proxy files and is
  compared byte-for-byte by `M365TargetProvenanceTests` and `M365CatalogTests`.
- Host tests use the in-process mock and a fake `IM365TokenBroker`; no test or smoke check calls WAM or
  `login.microsoftonline.com`. `HostFixture` gains head-only options for a prebuilt M365 runtime/fake broker, peer
  identity (loopback/non-loopback), and a route-list hook; existing GitHub tests keep default behavior. Mock
  endpoint mapping for M365 paths is handled by the Host fixture's primary-handler rewrite to the existing mock
  paths (`/api/v1/llmapi/models`, `/api/v1/llmapi/v1/messages`, `/api/v1/llmapi/responses`), so
  `MockEndpointMap` behavior for GitHub is unchanged.
- Smoke checks (3, names exact; `SmokeM365.fs`, called once from `Smoke.fs`; recorded in
  `docs/evidence/0019b-m365-target/smoke-expected.json`):
  1. `Goal 0019b m365 config validation` — all RIDs: invalid `m365.authBackends` (`["winrt","winrt"]`,
     `["bogus"]`, `[]`, wrong type) exits 1 naming `config.json m365 is invalid`, without WAM.
  2. `Goal 0019b m365 dashboard unregistered` — all RIDs (requires 0016c): GitHub mock start in a temp home,
     `GET /dashboard/api/m365` -> 200 with `registered:false`, default endpoint/built-ins, `modelCount:0`, no broker
     token acquisition.
  3. `Goal 0019b m365 routing gate and bind` — non-Windows RIDs: start with `--upstream m365` and a
     loopback/non-loopback-looking host; listener binds `127.0.0.1`; non-loopback-host warning text; `GET /health`
     200; `POST /v1/messages` 503 with `M365 requires the Windows token broker`; `POST /v1/responses` resource path
     400; `GET /token` and `GET /usage` 400 with the refusal message; `/v1/messages` dialect Anthropic,
     `/responses` dialect OpenAI. The runner skips this check on Windows so WAM is never touched.
  - **Judgment (own 0019b class, not 0007a `SmokeExpectedTests`).** `M365TargetProvenanceTests.SmokeChecks` is the
    counted 0019b row: it reads `docs/evidence/0019b-m365-target/smoke-expected.json`, requires all three names pass
    on non-Windows RIDs, and on `win-*` requires the two OS-neutral checks pass and treats the omitted routing/bind
    check as skipped (reads `rid` from the artifact; no 0007a file/edit). `SmokeExpectedTests.cs` and
    `0007a/.../smoke-expected.json` remain byte-identical.
- Harness placement/load order: `.harness/Ghcp.Harness.fsproj` and `.harness/All.fsx` add `SmokeM365.fs` after
  `SmokeDashboardRefresh.fs` (unconditional; 0016c is a prerequisite) and before `Smoke.fs`; `Smoke.fs` calls
  `SmokeM365.run` once after `SmokeDashboardRefresh.run`. No new script type, no `.sh/.ps1/.mjs/.js`.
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
  scenario. No new NamingGuard roots (fixture roots mirror `M365Target`, `M365TargetGate`, `M365BrokerCredential`,
  `DashboardM365`).

### Scope coverage surfaces

`tests/Ghcp.CodecTests/Fixtures/M365Target/scope-coverage.json` names each surface below with the class or smoke
check that covers it; `M365TargetMatrixCoverageTests` asserts every surface appears once, every referenced class
has the threshold in the table below (or is an existing fixture class), and every smoke name matches
`smoke-expected.json`.

| Surface | Coverage |
|---|---|
| S1 endpoint allowlist, default, three built-ins, served-list dedup | `M365ConfigurationTests.InvalidEndpointFailsNamingTheKey`, `M365ConfigurationTests.DefaultEndpointIsLoki`, `M365ConfigurationTests.BuiltInsAreTheThreeMicrosoftGateways`, `M365ConfigurationTests.ServedEndpointListDeduplicatesBuiltInsSavedAndSelected` (parameterized methods match by class+method prefix) |
| S2 catalog fetch, normalize, drop/filter, limits, reasoning effort, empty error, 401/403 | `M365CatalogTests`, `M365TargetTrafficTests` catalog rows |
| S3 static fallback and Claude family rewrites | `M365CatalogTests`, `M365ModelResolutionTests` |
| S4 M365 header set, absent Copilot headers, UUIDs, version fallback, overlay | `M365HeaderTests`, `M365TargetTrafficTests` header rows |
| S5 credential adapter, 400 cause, 401 passthrough, `ApiBase`, repin, availability | `M365TargetCredentialAdapterTests`, `M365TargetTrafficTests` |
| S6 Messages native + Responses traffic, Messages-on-GPT translation, no Chat call, Responses-on-Messages-only 400 | `M365TargetTrafficTests` |
| S7 gates peer/path/dialect/unavailable reacquire/non-inference no-acquire | `M365TargetGateTests`, `M365TargetGateRouteTests` |
| S8 M365-only bind/host warning, config/flag precedence, `--upstream`, CLI, non-Windows unavailable | `M365TargetStartTests`, smoke check `Goal 0019b m365 routing gate and bind`, smoke check `Goal 0019b m365 config validation` |
| S9 `ConfigFileStore` merge, registry messages/rollback, dashboard routes/projection, accounts/models/overview/refresh M365 branches, schema decision | `ConfigFileStoreTests`, `M365DashboardApiTests`, smoke check `Goal 0019b m365 dashboard unregistered` |
| S10 fixtures/probes/oracles, thresholds, mutation plan, provenance/smoke, matrix coverage | `M365TargetThresholdsTests`, `M365TargetMutationPlanTests`, `M365TargetProvenanceTests`, `M365TargetMatrixCoverageTests` |

## Filtered counts (R-COUNTS)

Thresholds are exact case counts from TUnit TRX (method + parameterized argument rows). The contract's 220 cases are
117 Codec + 103 Host.

| Class | Project | Threshold | Composition |
|---|---|---|---|
| `ConfigFileStoreTests` | `Ghcp.CodecTests` | 25 | existing 22 + 3 moved `m365` merge rows (`M365UpdateMergesKnownPropertiesAndPreservesUnknownSubKey`, `M365UpdateClearsNullPropertyAndAbsentUpdateRemovesKey`, `M365UpdateValidatesMergedConfigAndLeavesFileUnchanged`) |
| `M365ConfigurationTests` | `Ghcp.CodecTests` | 22 | existing 12 (10 `InvalidEndpointFailsNamingTheKey` args + `ValidObjectKeepsUnknownSubKeysAndDeduplicatesEndpoints` + `GheDomainIsKeptForTheCommandRefusal`) + 7 new `authBackends`/binding rows + 3 endpoint rows (`DefaultEndpointIsLoki`, `BuiltInsAreTheThreeMicrosoftGateways`, `ServedEndpointListDeduplicatesBuiltInsSavedAndSelected`) |
| `M365CatalogTests` | `Ghcp.CodecTests` | 18 | 5 normalize, 4 fetch, 3 static fallback, 3 family fallback, 3 error/access-denied |
| `M365HeaderTests` | `Ghcp.CodecTests` | 12 | 5 gateway set/exclusions/UUID, 2 version fallback, 2 overlay, 3 catalog header request |
| `M365ModelResolutionTests` | `Ghcp.CodecTests` | 10 | 3 Claude families, 2 exact/normalized, 2 GPT/unknown, 3 Messages/Responses/output-format scope |
| `M365TargetGateTests` | `Ghcp.CodecTests` | 24 | 8 path allowlist/refusals (incl. `RejectsTokenAndUsage`, `RejectsResponsesResources`), 4 loopback/null, 4 unavailable/reacquire, 4 error dialect, 4 bind-host/warning policy (pure; no TestHost) |
| `M365TargetThresholdsTests` | `Ghcp.CodecTests` | 1 | `ThresholdsMatchContract` |
| `M365TargetMutationPlanTests` | `Ghcp.CodecTests` | 1 | `EveryRowHasIdAndCaught` |
| `M365TargetProvenanceTests` | `Ghcp.CodecTests` | 2 | `FixtureAndProbeManifestsClaimEveryFile`, `SmokeChecks` |
| `M365TargetMatrixCoverageTests` | `Ghcp.CodecTests` | 2 | S1-S10 surface closure vs thresholds/smoke, design rows vs goal |
| `M365TargetCredentialAdapterTests` | `Ghcp.HostTests` | 18 | enumerated below |
| `M365TargetTrafficTests` | `Ghcp.HostTests` | 20 | enumerated below |
| `M365TargetGateRouteTests` | `Ghcp.HostTests` | 18 | enumerated below |
| `M365TargetStartTests` | `Ghcp.HostTests` | 20 | enumerated below |
| `M365DashboardApiTests` | `Ghcp.HostTests` | 27 | enumerated below |

Sum: Codec `25 + 22 + 18 + 12 + 10 + 24 + 1 + 1 + 2 + 2 = 117`; Host
`18 + 20 + 18 + 20 + 27 = 103`; grand total `117 + 103 = 220`.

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
  19 `M365ResponsesMessagesOnlyModelIsRejected400`; 20 `M365TargetDoesNotUseGithubCatalogOrQuota`.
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
- `M365DashboardApiTests` (27): 1 `ProjectionUnregisteredReportsDefaults`;
  2 `ProjectionRegisteredReportsIdentityAndTokenExpiry`; 3 `ProjectionReportsServingBackendAndInstallState`;
  4 `ClientModelPrefersMessagesCapableModel`; 5 `ClientModelFallsBackToFirstModelThenDefault`;
  6 `ProjectionReadsInstallStateWithoutTokenAcquire`; 7 `ProbeReportsReadinessWithoutSignIn`;
  8 `SignInInvalidPayload400`; 9 `SignInReturnsIdentityWithoutTokenAndLeavesSelection`;
  10 `RegisterReturnsProjectionAndPersists`; 11 `RegisterInvalidPayload400`;
  12 `RegisterFailureReportsCouldNotRegisterMessage`; 13 `AccountChangeRepinsAndPersists`;
  14 `AccountInvalidPayload400`; 15 `HostnameChangeUpdatesRouting`; 16 `HostnameInvalidPayload400`;
  17 `EndpointChangeRebuildsRuntimeAndCatalog`; 18 `EndpointInvalidPayload400`;
  19 `ConfigureFailureRestoresSnapshotAndJournal`; 20 `RemoveFailureReportsCouldNotRemoveMessage`;
  21 `RemoveViaAccountsRouteRejectsOnlyAndDefaultTargets`; 22 `M365OverviewQuotaIsNotApplicable`;
  23 `M365OverviewUnavailableTargetDegradesCopilotHealth`;
  24 `RefreshReportsM365GithubAndQuotaNotApplicable`;
  25 `AccountsRowProjectsM365UpstreamIdentityAndTenant`;
  26 `ModelsTargetAndTargetsReportUpstreamM365`;
  27 `OverviewAuthReportsM365UpstreamAndIdentity`.

`probes/parse-count-thresholds.ts` parses the single table above (header exactly `Class | Project | Threshold |
Composition`) with mdast + GFM and writes `probes/count-thresholds.oracle.json` as
`[{class, project, threshold}]`. `M365TargetThresholdsTests` asserts `count-thresholds.json` equals the oracle entry
for entry. `M365TargetMutationPlanTests` parses the mutation table below and the evidence mutation table and asserts
all 22 rows have unique ids, every result is `caught`, and red/green logs exist; `not run` is not allowed (every
target is under `src/`). `M365TargetMatrixCoverageTests` asserts the class thresholds sum to 220, the S1-S10
coverage table above matches `scope-coverage.json`/thresholds/smoke names with no unclaimed surface, and the
design-doc row list matches the implementation PR's edits.

## Verification and mechanical Done-when

**Shared clauses.** Every item uses these clauses.

1. **Gate and CI.**
   `dotnet fsi build.fsx gate --group all --json` (local env `NuGetAudit=false`, `CI`/`GITHUB_ACTIONS` unset,
   `DOTNET_CLI_TELEMETRY_OPTOUT=1`, `TESTINGPLATFORM_TELEMETRY_OPTOUT=1`) passes on all tier-1 RIDs. `ci.yml` adds one
   step immediately after the **0016c capture step** (the last existing capture step on the stated prerequisite) and
   before any non-capture verification step:
   `dotnet fsi build.fsx trx-counts --capture --trx artifacts/counts/0019b --thresholds
   docs/evidence/0019b-m365-target/count-thresholds.json` with `GHCP_CI_CODE_COMMIT` set. No existing capture step
   is reordered. The step fails on missing/malformed TRX, failed tests, missing threshold, or extra rows in a
   0019b-owned class. Smoke: `.harness/Ghcp.Harness.fsproj` and `.harness/All.fsx` load `SmokeM365.fs` after
   `SmokeDashboardRefresh.fs` (unconditional) and before `Smoke.fs`; `Smoke.fs` calls `SmokeM365.run` once after
   `SmokeDashboardRefresh.run`.

2. **Filtered counts (R-COUNTS).** On the head, each class threshold in the table passes on win-x64, linux-x64 and
   osx-arm64 tier-1 (and tier-2 where built), with `@failed=0`, `@executed=@passed`. For 0019b-owned classes the
   threshold equals the exact number of enumerated rows. Shared existing classes are not new classes:
   `ConfigFileStoreTests` stays above 0013b's >=22 threshold at head 25; `M365ConfigurationTests` keeps all existing
   12 row names and adds rows to 22 (no existing evidence asserts an exact 12 cap), so their existing capture steps
   stay green; no 0019b threshold names a class outside this table. The oracle, thresholds, mutation-plan,
   provenance/smoke and matrix-coverage tests above
   are the judging artifacts; they use STJ and `XDocument`, never console scraping. `M365TargetProvenanceTests`
   checks `m365-oracle.json`/`manifest.json` SHA256 and the pinned commit `ee0b3d56`; probes regenerate
   byte-identically with `check-generators.ts`.

3. **Base-red (core rows on `039b0e2f`; every F row and F base-red re-pins on the 0016c merge commit).** Commands
   use the TRX/XDocument or smoke JSON judgment, not console text; environment as clause 1. On base `039b0e2f`:
   - New Codec classes (`M365CatalogTests`, `M365HeaderTests`, `M365ModelResolutionTests`, `M365TargetGateTests`,
     `M365TargetThresholdsTests`, `M365TargetMutationPlanTests`, `M365TargetProvenanceTests`,
     `M365TargetMatrixCoverageTests`) match zero tests: run with
     `--results-directory artifacts/0019b/base --report-trx --report-trx-filename base-<class>.trx`, expect exit 8
     (or zero-test TRX with `Counters/@total = 0`). On head each has the threshold above and `@failed = 0`.
   - `M365ConfigurationTests` exists on base with `@total = 12`; the 10 new core row names (7 `authBackends`/binding
     + 3 endpoint) match zero tests on base and pass on head; the existing valid-object row is updated for typed
     `authBackends`, unknown `futureKey`, and `DescribePendingKeys` excluding `m365`, and stays counted in the 12.
   - F base-red is run on the **0016c merge commit**: `ConfigFileStoreTests` exists there with `@total = 22`; the 3
     new F row names (`M365UpdateMergesKnownProperties...`, `M365UpdateClearsNullProperty...`,
     `M365UpdateValidatesMerged...`) match zero tests on that base (exit 8) and 3 passed on head.
   - `AccountRoutingRouteTests` exists on base with `@total = 25`; the old refusal test
     `ExplicitRoutingRefusesM365TargetUntilGoal0019b` passes on base; at head the renamed
     `ExplicitRoutingAcceptsM365Target` passes (same 25 total, no test-count change). The base-red artifact for the
     renamed row is the zero-match filter for `ExplicitRoutingAcceptsM365Target` (exit 8) plus the old-refusal pass
     TRX on base.
   - New core Host classes match zero tests on `039b0e2f` (exit 8): `M365TargetCredentialAdapterTests`,
     `M365TargetTrafficTests`, `M365TargetGateRouteTests`, `M365TargetStartTests`.
   - `Smoke.fs` on base `039b0e2f` reports `ok: true` with no `Goal 0019b ...` checks; smoke checks 1 and 3 are
     core and red-checked there. On the 0016c merge commit, smoke check 2 (`m365 dashboard unregistered`) matches no
     check on base and passes on head; head non-Windows artifacts carry all three names with `status:"pass"`, Windows
     artifacts carry the two OS-neutral checks and omit the routing/bind check; `M365TargetProvenanceTests.SmokeChecks`
     judges `0019b`'s own `smoke-expected.json` and rid-based skip.
   - Section F (`M365DashboardApiTests`, registry M365 methods, `ConfigFileStore.UpdateM365Async`, accounts/models/
     overview/refresh M365 branches, schema regeneration) cannot run on `039b0e2f`; every F row, F base-red TRX and
     Section H pin is re-pinned on the **0016c merge commit** (that base has the 0016a/0016b/0016c dashboard classes
     and zero 0019b M365 rows, so `M365DashboardApiTests` matches zero tests/exit 8). Head adds the 27 dashboard rows
     plus the 3 store rows; the 3 endpoint rows are core and red-checked on `039b0e2f`.
   - Base `evidence-guard --json` reports `findings: []`; base has no 0019b evidence or frozen entry.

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
     Responses client on Messages-only `claude-opus-5.5` returns 400 `The selected model does not support the
     responses endpoint.` (`param:model`, no upstream call), and 0010b is not a prerequisite.
   - Gates: loopback peer (IPv4/IPv6/mapped) accepted; null/non-loopback 403; allowed paths pass; `/token`, `/usage`,
     Chat, Responses resources, Decisions, Embeddings, unknown paths 400; unavailable inference triggers one
     single-flight acquisition then 503; recovered broker serves; non-inference paths never acquire; bind rules;
     Host endpoint-map route coverage.
   - Config/start: authBackends invalid/valid, order/default, unknown `futureKey` preservation, precedence,
     `--upstream` fallback (unknown -> github parity), M365-only no GitHub credential, non-Windows unavailable
     without exit, warning text exact.
   - Persistence/dashboard: merge in place/append/null remove/absent key remove/unknown sub-key preserve/invalid file
     unchanged; registry register/configure/remove journal + rollback + exact messages; projection fields,
     unregistered defaults, probe/sign-in/register/account/hostname/endpoint payload/errors, client model preference,
     delete route, accounts `upstream`/identity/tenant, models target/targets `upstream`, overview
     auth `upstream`/identity, quota/github `not_applicable` + availability-aware health, refresh M365 branch,
     `servingBackend`/`installState`; 0019b regenerates the affected existing `dashboard-{accounts,models,overview}`
     schemas and adds no new schema file (0020 adds `dashboard-m365.schema.json`).
   - No token value appears in logs, errors, dashboard JSON, smoke stdout or evidence.

5. **Smoke.** `dotnet fsi build.fsx smoke --json artifacts/0019b/smoke.json` on each tier-1 RID reports `ok:true`.
   Non-Windows RIDs report all three check names; Windows RIDs report the two OS-neutral checks and omit the
   non-Windows routing/bind check. `M365TargetProvenanceTests.SmokeChecks` (counted row) judges
   `docs/evidence/0019b-m365-target/smoke-expected.json` and the rid-based skip; `SmokeExpectedTests.cs` is unchanged.
   No WAM or network beyond loopback/mock; egress denied passes.

6. **Test quality (binding).** One mutation id per row below, 22 total, all `caught`/`red`; no `not run` row. Each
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
   | c01 | Config merge (moved) | `Ghcp.CodecTests.ConfigFileStoreTests.M365UpdateMergesKnownPropertiesAndPreservesUnknownSubKey` | `src/Ghcp/Features/GhcpConfiguration/ConfigFileStore.cs:<m365 raw seed>` — seed the merged `m365` object from an empty object instead of the stored raw object, dropping unknown `futureKey` |
   | c02 | Config merge | `Ghcp.CodecTests.ConfigFileStoreTests.M365UpdateClearsNullPropertyAndAbsentUpdateRemovesKey` | `src/Ghcp/Features/GhcpConfiguration/ConfigFileStore.cs:<m365 null/absent>` — write `null` for an absent update instead of removing the key |
   | m01 | Registry register | `Ghcp.HostTests.M365DashboardApiTests.RegisterFailureReportsCouldNotRegisterMessage` | `src/Ghcp/Features/AccountRegistry/AccountRegistry.cs:<register failure>` — use `Could not update the M365 target.` for register failure |
   | m02 | Registry configure | `Ghcp.HostTests.M365DashboardApiTests.ConfigureFailureRestoresSnapshotAndJournal` | `src/Ghcp/Features/AccountRegistry/AccountRegistry.cs:<configure rollback>` — skip restoring the previous snapshot/table on configure failure |
   | m03 | Registry remove | `Ghcp.HostTests.M365DashboardApiTests.RemoveFailureReportsCouldNotRemoveMessage` | `src/Ghcp/Features/AccountRegistry/AccountRegistry.cs:<remove failure>` — use `Could not update the M365 target.` for remove failure |
   | d01 | Dashboard client model | `Ghcp.HostTests.M365DashboardApiTests.ClientModelPrefersMessagesCapableModel` | `src/Ghcp/Features/DashboardM365/DashboardM365Projection.cs:<client model>` — pick the first catalog model instead of the first Messages-capable model |
   | d02 | Overview quota | `Ghcp.HostTests.M365DashboardApiTests.M365OverviewQuotaIsNotApplicable` | `src/Ghcp/Features/DashboardOverview/DashboardAccountHealth.cs:<M365 quota branch>` — report `unavailable` instead of `not_applicable` for M365 |
   | r01 | Routing startup | `Ghcp.HostTests.AccountRoutingRouteTests.ExplicitRoutingAcceptsM365Target` | `src/Ghcp/Features/AccountRouting/RoutedAccountStartup.cs:<M365 continue>` — replace the `continue;` in the new `if (kind == AccountTargetKind.M365)` branch of `Prepare` with `throw new InvalidOperationException("accountRouting target \"m365\" is not available until Goal 0019b.");` |
   | r02 | Config applied flag | `Ghcp.CodecTests.M365ConfigurationTests.ValidObjectKeepsUnknownSubKeysAndDeduplicatesEndpoints` | `src/Ghcp/Features/GhcpConfiguration/GhcpConfigKeyRegistry.cs:115` — set `m365` `AppliedInThisBuild` back to `false`, which makes `DescribePendingKeys` list `m365` and fails the proof's pending-key assertion |

   `r01`: the old `:50-56` refusal loop and `M365NotAvailableMessage` are deleted at head; the head line is the
   `continue;` in the new M365 branch of `Prepare` (resolved in `r01.json`; one physical line). One proof only:
   `Ghcp.HostTests.AccountRoutingRouteTests.ExplicitRoutingAcceptsM365Target`. `r02`: proof asserts
   `GhcpConfigKeyRegistry.DescribePendingKeys(file)` excludes `m365`; parse/bind alone would not catch it.
   `c01`: `authBackends` is typed known; the unknown-sub-key example is `futureKey`/nested object. `b04` targets
   `:51` (selector condition; `:50` is a brace). `d02` targets 0016a's `DashboardAccountHealth` (no
   `DashboardOverviewProjection` exists in 0016a).

7. **Evidence (0002c/0002e).** `docs/evidence/0019b-m365-target.md` plus the directory layout in section G;
   `evidence-guard` over the repo reports zero findings. Evidence base is recorded in the implementation PR and in
   every manifest; all F base/re-pin evidence uses the **0016c merge commit** (which implies 0016a/0016b). The evidence
   commit records `gate.json`, `smoke.json`, filtered counts per RID/project/class, base-red zero-match TRX +
   old-refusal pass + default smoke, 22 mutation descriptors/logs, and probe outputs. No evidence-only commit
   satisfies a pass condition. The moved `m365`-merge mutation is `c01` with the exact text in the table. No other
   goal's evidence is edited.

8. **Constraints that must hold.**
   - Adapter counts stay 3 inbound + 3 outbound entry points and 6 + 6 adapters/codecs; no new translator or wire.
   - GitHub routing/headers/catalog/config/CLI/smoke behavior is byte-identical (all existing 0001-0019a tests and
     smoke checks pass; `CopilotHeaders.Apply` output unchanged; existing `M365ConfigurationTests` invalid-endpoint
     arguments and existing 12-row class remain green).
   - No OS check outside `src/Ghcp/Platform/` (`platform-guard`), no banned type/folder names (`naming-guard`),
     no regex/string scraping (`scrape-guard`), no dependencies (`aot-and-dependencies`), no `IL2xxx`/`IL3xxx`.
   - **LOC headroom:** `StartCommand.cs` is 775 lines and `UpstreamDispatcher.cs` is 749 on `039b0e2f`; no file may
     cross the 800-line ratchet or 1,000-line cap. Plan extraction before growth: `StartCommand.M365.cs` (partial
     class) for `--upstream`/`--msc-auth-account` composition, `UpstreamDispatcher.Profile.cs` (partial) for the
     header-profile branch if either would cross 800; new `DashboardM365`/`DashboardOverview` partials stay under
     limits. Do not add lines to existing partials without checking `loc-ratchet`.
   - No token/auth header/prompt/body logged or persisted; M365 token memory-only; egress tests never leave loopback
     (or the explicit canary carve-out); no WAM/login in tests or smoke.
   - Every error path named in Scope is asserted; invalid config exits 1 (or 2 for CLI usage) and never silently
     falls back for M365 hard-fail keys. Unknown `--upstream` silently selects `github` as intentional parity.
   - `git diff --check` passes; `dotnet fsi build.fsx evidence-guard --json` returns `findings: []`.

9. **Out of scope.** Broker chain, selection, token cache and backends (0019/0019a); the dashboard M365 **UI** panel
   and its `dashboard-m365.schema.json` contract snapshot (0020); `debug` M365 tooling (0021); non-Windows M365
   credentials (consumer accounts unsupported); M365 endpoint failover; M365-specific benchmark scenarios; 0010b's
   Responses -> Messages cross-wire cell; 0006c's global `2026-10-21` upgrade (fallback versions and deferred probe
   per owner decision #3); the 0016a/0016b/0016c contracts themselves (only the M365 branches/rows named in F).

10. **Design-doc edits the implementation PR makes (same PR, before evidence-only commits).**
    - `docs/design.md` goal row for 0019b (status, prerequisite 0016c, completion state at merge).
    - `docs/design/parity-matrix.md`: M365 target rows (`:33`, `:122`, `:126`, `:132`, `:139`, `:197`, `:198`,
      `:227` context), remove `m365-routing-pending` (`:248`); add/restore rows: delta `config-m365-merge`
      (Bytes: none; moved from 0013b, unknown sub-key preservation), delta `m365-auth-backends-validation`
      (Bytes: none; ghcp-only hard-fail where ghc-proxy's zod object strips `authBackends`), delta
      `m365-dashboard-fields` (Bytes: none; `servingBackend`/`installState` in `/dashboard/api/m365`), M365 overview/
      refresh `not_applicable` branches, M365 accounts/models/overview projection rows (`upstream`, identity,
      tenant), and the `start --upstream` row noting unknown values fall back to `github` as intentional parity. Tag
      all with 0019b. Record that 0019b regenerates the existing accounts/models/overview schemas; 0020 adds the
      `dashboard-m365` schema export row.
    - `docs/design/canonical-ir.md`: version table (`:354-356`) records the deferred probe/fallback versions after
      owner decision #3; section 2 target/header profile wording and error dialect/path-normalization reference;
      note 0010b's Responses -> Messages cell is outside this goal.
    - `docs/design/slice-map.md`: `M365Target`, `M365TargetGate`, `DashboardM365` (`DashboardM365Endpoint`/
      `DashboardM365Handler`) slices and ownership/rows (`:141-214`), `CopilotRequestHeaders` `M365Headers`,
      `ModelCatalog` source seam, `AccountRuntime` nullable GitHub fields, and the 0016a/0016b/0016c M365 branch
      edits (`DashboardAccounts`, `DashboardModels`, `DashboardOverview`, `DashboardRefresh`).
    - `.harness/slice-dependencies.txt`:
      `AccountRouting -> M365Target`, `AccountRouting -> M365BrokerCredential`;
      `M365Target -> M365BrokerCredential`, `M365Target -> ModelCatalog`, `M365Target -> GhcpConfiguration`;
      `ModelResolution -> M365Target`;
      `M365TargetGate -> AccountRouting`, `M365TargetGate -> M365Target`;
      `AccountRegistry -> M365Target`, `AccountRegistry -> M365BrokerCredential`, `AccountRegistry -> GhcpConfiguration`,
      `AccountRegistry -> AccountRouting` (existing `Any` edges remain);
      `DashboardM365 -> M365Target`, `DashboardM365 -> M365BrokerCredential`, `DashboardM365 -> AccountRouting`,
      `DashboardM365 -> AccountRegistry`, `DashboardM365 -> DashboardAccessGuard`,
      `DashboardM365 -> GhcpConfiguration`;
      `DashboardAccounts -> M365Target`; `DashboardOverview -> M365Target`; `DashboardRefresh -> M365Target`
      (unconditional; 0016c is a prerequisite);
      `StartCommand -> M365Target`, `StartCommand -> M365TargetGate`, `StartCommand -> M365BrokerCredential`;
      `M365Command` already has its edges. `M365BrokerCredential -> M365Target` is **not** an edge (credential throws
      Kernel `UpstreamTargetUnavailableException`; `M365Target` records state).
    - `docs/design/aot-and-dependencies.md`: no new package; document M365Headers/profile and M365Target slices under
      the existing AOT/trimming notes.
    - `docs/design/security.md`: update M365 gate section (`:168-190`) to cite implemented gate/bind and
      no-token/no-log rules (no new policy).
    - `docs/design/harness-and-ci.md`: add the 0019b CI count capture step after the last existing capture step
      (0016c), the three smoke checks and `SmokeM365.fs` load order after `SmokeDashboardRefresh.fs` (mirroring 0013b at
      `:135-145`).
    - `contract/dashboard/*.schema.json`: 0019b regenerates the affected existing `dashboard-overview`,
      `dashboard-accounts` and `dashboard-models` schemas from the updated M365 value-set DTOs and updates 0016c
      `DashboardContractExportTests`/fixtures only where they pin the narrower value set; `DashboardContractCatalog`
      stays at 10 files (no `dashboard-m365.schema.json`); 0020 adds `dashboard-m365.schema.json`, regenerates the
      TS client and updates the pin to 11.
    - `.harness/evidence-frozen.txt`: append `0019b-m365-target` only in the merging PR when `Done` is first word of
      the goal `Status:` and the goal-table cell.

## Section H pins (existing tests/files the implementation edits)

Every pin below is intentional; unlisted files must remain byte-identical. Re-verify line numbers on the **0016c merge
commit** for F rows (core rows on `039b0e2f`).

| File | Pin / reason |
|---|---|
| `src/Ghcp/Features/GhcpConfiguration/M365Config.cs:9-14` | Add typed `AuthBackends`; verify all constructor callers (`GhcpConfigKeyRegistry`, config tests, `M365Command` bindings); unknown `futureKey` stays in `Extensions`. |
| `src/Ghcp/Features/GhcpConfiguration/GhcpConfigKeyRegistry.cs:115,233-280` | `m365` `AppliedInThisBuild=true`; parse/validate `authBackends`; preserve unknown subkeys; `DescribePendingKeys` excludes `m365`. |
| `src/Ghcp/Features/GhcpConfiguration/ConfigFileStore.cs` | Add `UpdateM365Async` + `M365ConfigUpdate` merge using typed known fields + raw unknown preservation (`futureKey`), delta `config-m365-merge`. |
| `tests/Ghcp.CodecTests/ConfigFileStoreTests.cs` | Existing 22 rows unchanged; add 3 rows: `M365UpdateMergesKnownPropertiesAndPreservesUnknownSubKey` (with `futureKey` nested object; also typed `authBackends`), `M365UpdateClearsNullPropertyAndAbsentUpdateRemovesKey`, `M365UpdateValidatesMergedConfigAndLeavesFileUnchanged`. |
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
| `src/Ghcp/Features/AccountRegistry/AccountRegistry.cs` | Add exact `RegisterM365TargetAsync`/`RemoveM365TargetAsync`/`ConfigureM365TargetAsync`/`PersistM365TargetAsync` + exact messages using 0016b transaction/publish; account/UPN/`authBackends` updates call `M365BrokerCredential.UpdateOptions` (`AccountRegistry -> M365BrokerCredential`); GitHub mutation behavior unchanged. |
| `src/Ghcp/Features/DashboardM365/DashboardM365Endpoint.cs`, `DashboardM365Handler.cs`, `DashboardM365Projection.cs` (new) | HTTP slice names per R6; projection/routes use 0016a/0016b guard/CORS/base headers, no duplicate guard. |
| `src/Ghcp/Features/DashboardAccounts/DashboardAccountsHandler.cs` (0016b) | Add M365 account row branch (`upstream:"m365"`, identity, tenant from `M365TargetState`) for `GET /dashboard/api/accounts` (`handler.ts:138-142`); `DashboardAccounts -> M365Target` edge. |
| `src/Ghcp/Features/DashboardModels/DashboardModelsHandler.cs` / projection (0016a) | Add M365 `target.upstream`/`targets[].upstream:"m365"` branches (`handler.ts:178,184`). |
| `src/Ghcp/Kernel/DashboardWire/*` (0016a/0016b) | Widen upstream value sets to `github|m365`, quota status to include `not_applicable` (`contract.ts:28`), `DashboardGithubHealth.status` to include `not_applicable`, and accounts identity/tenant M365 values; regenerate affected schemas. |
| `src/Ghcp/Features/DashboardOverview/DashboardAccountHealth.cs`, `DashboardOverviewHandler.cs` (0016a) | Add M365 auth `upstream`/identity, quota status `not_applicable` (widened `DashboardQuotaStatus`) and github `not_applicable`, plus availability-aware `copilotHealthy` branches (d02 anchor). |
| `src/Ghcp/Features/DashboardRefresh/DashboardMetadataRefresher.cs` (0016c) | Add M365 refresh branch (`metadata-refresh.ts:142-153`): skip identity/quota, models still refresh. |
| `src/Ghcp/Features/DashboardAccessGuard/*` (0016a) | No new code; M365 routes consume existing guard/CORS/base headers. |
| `src/Ghcp/Features/Hosting/*` | Wire `M365TargetGateMiddleware`, `DashboardM365Endpoint`, route table and bind policy; default GitHub pipeline unchanged. |
| `tests/Ghcp.HostTests/HostFixture.cs` | Add head-only M365/fake-broker, peer, route-map hooks; default fixture unchanged. |
| `tests/Ghcp.HostTests/HostTestTimeoutPolicyTests.cs` | Add the five new Host test classes to the timeout-policy scan (existing classes unchanged). |
| `tests/Ghcp.CodecTests/CodecTestTimeoutPolicyTests.cs` | Add the new Codec test classes to the timeout-policy scan (existing classes unchanged). |
| `tests/Ghcp.HostTests/FakeM365Broker.cs` | Reuse/extend fake broker for M365 target Host tests (no WAM). |
| `.harness/Smoke.fs`, `.harness/SmokeM365.fs` (new), `.harness/Ghcp.Harness.fsproj`, `.harness/All.fsx` | Add `SmokeM365.fs` after `SmokeDashboardRefresh.fs` (unconditional) and before `Smoke.fs`; call `SmokeM365.run` once after `SmokeDashboardRefresh.run`; existing checks unchanged. |
| `tests/Ghcp.CodecTests/Fixtures/M365Target/*` (new) | `m365-oracle.json`, `scope-coverage.json`, `manifest.json`; no test fixture outside is edited. |
| `tests/Ghcp.HostTests/Fixtures/M365Target/*` (new, if any) | Host parity fixtures; no existing fixture edited. |
| `.github/workflows/ci.yml` | Insert the 0019b `trx-counts --capture` step after the 0016c capture step; no other step edits. |
| `.harness/evidence-frozen.txt` | Append `0019b-m365-target` only at merge. |
| `docs/design/{design,slice-map,canonical-ir,security,parity-matrix,aot-and-dependencies,harness-and-ci}` | Contract/design edits listed in clause 10. `docs/design.md` row is updated in this activation PR to prerequisite 0016c. |
| `contract/dashboard/*.schema.json` (0016c), `src/Ghcp/Features/DashboardContract/*` (0016c) | 0019b regenerates the affected existing `dashboard-overview`, `dashboard-accounts` and `dashboard-models` schemas through 0016c's exporter; `DashboardContractCatalog` stays at 10 files (no `dashboard-m365.schema.json`); update 0016c `DashboardContractExportTests`/fixtures only where they pin the narrower value set; 0020 adds `dashboard-m365.schema.json` and moves the pin to 11. |
| `tests/Ghcp.HostTests/M365CommandTests.cs` | No required change; existing 0019/0019a command tests must stay green. |

No shipped/Ready/Done goal file other than `docs/design.md` and the design files above is edited; cookbook/probe
manifests for 0019/0019a/0013a/0013b remain unchanged. `NamingGuard` roots/rules are unchanged (new slices use
existing roots; fixture directories mirror slice names).

## Change log

- 2026-12-27 (activation r4, review-r3 fixes): added `DashboardAccounts -> M365Target` to clause 10 and the
  Section H `DashboardAccountsHandler` pin; added quota status `not_applicable` (`contract.ts:28`) to the schema
  consequence and `DashboardWire`/`DashboardOverview` pins; refreshed yardsticks to 0016a 151 / 11.75 h and
  0016b 80 / 10.75 h; Status remains `Provisional` pending 0016c merge and owner decision.
- 2026-12-27 (activation r3, review-r2 fixes): prerequisite is **0016c** (implies 0016a/0016b) with every F row,
  F base-red and Section H pin re-pinned on the 0016c merge commit; refresh/CI/smoke order and
  `DashboardRefresh -> M365Target` unconditional; added M365 accounts/models/overview projection branches with
  3 counted rows (25-27 in `M365DashboardApiTests`), explicit existing-schema regeneration
  (`dashboard-{accounts,models,overview}`; catalog stays 10), 0020 schema handoff, and missing slice edges
  (`AccountRegistry -> M365BrokerCredential`, `DashboardM365 -> GhcpConfiguration`); corrected split/single figures
  to single **23.0 h (20-26 h)** and split core ~16.5 h + 0019c ~7.5 h (~24.0 h); neutral owner options with r1
  reviewer split recommendation noted; 220 cases (117 Codec + 103 Host), 22 mutations; Status remains `Provisional`
  blocked on 0016c and owner decision; `goals/0020-m365-dashboard-panel.md` (Provisional) records the schema
  handoff; no waiver recorded; no product code touched.
- 2026-12-27 (activation r2, review-r1 fixes): prerequisite corrected to 0016b (implies 0016a) with the 0016c
  refresh/export split noted; added F3 M365 refresh/overview-health branches and the schema decision (0020 owns
  `dashboard-m365.schema.json`; 0019b leaves the 10-file export untouched); re-anchored b04 to `:51`, r02 to
  `DescribePendingKeys`, c01/F1 to unknown `futureKey` (authBackends typed known), r01 to the new `Prepare` M365
  branch `continue`; restored delta `config-m365-merge` and added `m365-auth-backends-validation`/
  `m365-dashboard-fields`; added slice edges and one-way credential->target; moved smoke judgment to
  `M365TargetProvenanceTests.SmokeChecks`; made `AccountRuntime` GitHub fields nullable; specified Responses-on-
  Messages-only M365 400 and 0010b non-prerequisite; corrected all line/path pins; 217 cases (117 Codec + 100 Host)
  and 22 mutations, re-cost **22.5 h (20-26 h)**; Status remains `Provisional` blocked on 0016b and owner
  waiver/split decision; no product code touched.
- 2026-12-27 (activation r1): full contract body written; verified against merged 0019/0019a/0013a/0013b at
  `039b0e2f` and ghc-proxy `ee0b3d56`; 210 cases (113 Codec + 97 Host), 22 mutation rows, three smoke checks, CI
  capture step after 0013b; honest re-cost **21.5 h (19-25 h)**; Status Provisional blocked on Goal 0016b merge and
  owner waiver/split decision.
- 2026-12-16: split from former 0019; broker chain/backend B -> 0019, backend A -> 0019a; P2-1 moved M365
  persistence/messages to this goal.
