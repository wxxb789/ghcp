# 0016a - Observability, correlation, CORS and dashboard monitor API

Status: Ready (2026-12-27, contract lane; split from former 0016 under the 12 h ceiling with no waiver: 0016a
~11.0 h, 0016b ~10.5 h; combined ~21.5 h, band 20-26 h)

Prerequisite: **0013a merged** (`66f342b1`, PR #38) and **0013b merged** (`039b0e2f`, PR #41); plus 0012
(`28eb2963`, PR #22), 0009 (`fa372972`, PR #34), 0010a (`2de43cb9`, PR #39), 0003, 0004 and 0019/0019a. This goal is
half of the former 0016; [0016b](0016b-dashboard-account-api-contract.md) is the account-management and contract-export
half and depends on this goal.

**Split and ordering.** Split the former 0016 (2026-12-27, no waiver) at the clean seam between the request
observability/monitor read surface and the account-management mutation surface. 0016a owns: `RequestActivity`,
`RequestCorrelation`, `RequestConsoleLog`, `LoopbackCors`, `DashboardAccessGuard`, `DashboardQuotaCache`,
`DashboardOverview`, `DashboardRequests`, `DashboardModels`, `DashboardBehavior` and the monitor routes
(`GET /dashboard/api/{overview,requests,models,behavior}`, `POST /dashboard/api/refresh`), plus the read side of the
account snapshot (`AccountRegistry.GetSnapshot()` and the Hosting accessor) and the catalog/usage fields the monitor
projections read. 0016b owns: the moved `AccountRegistry` add/remove/default mutations, `GitHubTokenStore`
create-only/remove-account operations, dashboard `POST .../accounts/bootstrap` guards, the mutation serialization queue,
in-journal publish/republish (`d01`), device-auth add-account session orchestration, the account API routes
(`GET/POST /dashboard/api/accounts`, `POST .../accounts/bootstrap`, `GET .../account-auth/:id`,
`POST .../accounts/default`, `DELETE .../accounts/:name`), the contract export tool and `ui-contract`, and the
deferred 0013a mutation-behavior verifications. Ordering: **0016a first, then 0016b**; 0016a has no dependency on
0016b and is mergeable alone (monitor API usable with curl; no `ui/` or pnpm). 0016b's account routes reuse the
snapshot/accessor and `DashboardQuotaCache` introduced here. A split into two contracts <= 12 h exists without dead
code, a temporary pin or thinned rows (see Size); no owner waiver is required. Case split (new, exact): 0016a
**89 Codec + 67 Host = 156**; 0016b **60 Codec + 28 Host = 88**; total **149 Codec + 95 Host = 244**.

**Pinned reference.** ghc-proxy at `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` (clean checkout at
`Q:/.tools/temp/ghc-proxy-ee0b3d56`, verified 2026-12-26). Every rule, message and threshold below cites that commit.

## Why

Every request must be observable as bounded metadata (never tokens, prompts or bodies), the console must show the
same access/recovery lines ghc-proxy shows, public routes must answer loopback-only CORS, `x-request-id` must correlate
requests, `/dashboard*` must enforce the exact loopback/Origin/Sec-Fetch-Site/Content-Type guard with base headers,
and the dashboard's monitor API (`overview`, `requests`, `models`, `behavior`, `refresh`) must exist so the UI (0017)
and contract export (0016b) can build on it. On `main` `039b0e2f` none of these surfaces exists: `AccountRegistry` is
only bootstrap/migration, there is no request ring, correlation, CORS policy, console request log, quota projection,
dashboard guard or `/dashboard/api/*` route; `CopilotModel`/`CopilotUsage` do not carry the fields the monitor
projections report; `GetSnapshot()` is still deferred from 0013b.

## Starting point (verified on `main` `039b0e2f`, 2026-12-27)

- **Observability absent.** No `RequestActivity`, `RequestCorrelation`, `RequestConsoleLog`, `LoopbackCors`,
  `DashboardAccessGuard`, `DashboardQuotaCache`, `DashboardOverview`, `DashboardRequests`, `DashboardModels`,
  `DashboardBehavior` folder exists under `src/Ghcp/Features/`. `docs/design/slice-map.md:151-153` already lists the
  planned slice names. `GenerativePipelineRunner` collects effect strings in a `List<string>` (`GenerativePipelineRunner.cs:162`
  `var effects = new List<string>()`, `:223` `effects.InsertRange(0, plan.Effects)`, `PatchOutcome.cs:5-13` carries
  `Effects`, `Selection`, `Terminal`, `OverloadFallback`); there is no record of request lifecycle, model transform trace,
  selected strategy, sanitized error, status, duration or bounded ring. `UpstreamRecoveryRecord` collects recovery effect
  strings (`recovery.queued`, `recovery.retry`, `recovery.cooldown`, `recovery.budget_exhausted`; `UpstreamDispatcher.cs:208,528,539,547`;
  `UpstreamRecoveryRecord.cs:31-49`). Responses terminal observation exists (`ResponsesTerminalObserver.cs:11-83`,
  `PatchTerminal.cs:1-8`) but is only returned in `PatchOutcome.Terminal`; nothing records `response_failed` /
  `response_stream_eof`.
- **Correlation/CORS/guard absent.** `GhcpApplication.CreateAsync` installs hostname selection first
  (`GhcpApplication.cs:202-205`), then the drain/non-canonical-path middleware (`:205-233`), then `GhcpEndpointMap.Map`
  (`:235`). There is no `x-request-id` read/write, no `Vary`/CORS headers, no `/dashboard*` route or guard, and the
  `LoopbackPeer` kernel only exposes `IsLoopback(IPAddress?)` (`Kernel/LoopbackPeer/LoopbackPeer.cs:9-28`);
  `LoopbackPeerGuardFilter` only guards `/token` and `/usage` (`LoopbackPeerGuardFilter.cs:12-26`). `GhcpRuntimeOptions`
  (`GhcpRuntimeOptions.cs:1-104`) has no `Dashboard` or `LogRequests` switch; `ConsoleOut`/`ConsoleError`/`Verbose`
  exist for logging.
- **Account snapshot absent.** `AccountRegistry` (`AccountRegistry.cs:15-287`) is constructed only by
  `LegacyAccountMigration.BootstrapAsync` (`LegacyAccountMigration.cs:129-141`) inside `StartCommand` after
  `GhcpApplication.CreateAsync` returns (`StartCommand.cs:489-531`); it has `GetRoutingSummary()` (`AccountRegistry.cs:65-66`)
  and `Compile` but no `GetSnapshot()`. `GhcpApplication` registers `AccountRuntimeTable` and `AccountRuntimeAccessor`
  (`GhcpApplication.cs:79-80`), not an `AccountRegistry`; a legacy process with no migration has no registry.
  `AccountRuntime` (`AccountRuntime.cs:11-49`) carries no GitHub login/validation timestamp; `CopilotBearerSource`
  (`CopilotBearerSource.cs:5-457`) exposes `CurrentToken`/`ApiBase` only (`:113-135`), not expiry/last-refresh state.
- **Catalog/usage fields absent.** `CopilotModel` (`CopilotModel.cs:10-24`) deserializes only `id`, `vendor`, `name`,
  `supported_endpoints`, `capabilities` (`supports`, `limits.max_output_tokens`, `tokenizer`; `CopilotModelCapabilities.cs:6-24`,
  `CopilotModelLimits.cs:6-10`, `CopilotModelSupports.cs:9-28`). No `capabilities.family/object/type`, no
  `limits.max_context_window_tokens/max_prompt_tokens/max_inputs/vision`, no `policy` or `billing`. Public `/models`
  projection is `ModelsListProjection.Build` (`ModelsListProjection.cs:12-53`) and must stay byte-identical.
  `CopilotUsage`/`CopilotQuota` (`CopilotUsage.cs:1-214`, `CopilotQuota.cs:4`) parse plan/reset and three numeric
  quota fields; no `unlimited`/`overage_permitted`. `CopilotUsageClient` (`CopilotUsageClient.cs:15-54`) calls GitHub
  `copilot_internal/user` with the current runtime's token/base.
- **Existing test/build pins to respect.** `OperatorRoutesTests`, `AccountRoutingRouteTests`, `MultiAccountIsolationTests`,
  `MessageParityTests`/`ResponsesParityTests` (0009/0010a), `UpstreamRecoveryRouteTests` (0012), `AccountMigrationStartTests`
  and `GheCommandTests` (0013b) must stay green; `CodecTestTimeoutPolicyTests.cs:19-46` and
  `HostTestTimeoutPolicyTests.cs:19-47` list changed suites by `typeof`; `.harness/NamingGuard.fs:245-253` mirrors
  fixture roots to slices; `.github/workflows/ci.yml:199-202` is the 0013b capture step; `.harness/Smoke.fs:685-691`
  calls the smoke modules after `SmokeAccountRegistry.run`.

## Reference map (pinned `039b0e2f`; ghc-proxy `ee0b3d56`)

**ghc-proxy reference (`src/`):**

- `observability/effects.ts:3-144` — 35 `PROXY_EFFECT_DEFINITIONS` (id, category, label) in order; `:148-163`
  `effectForModelTransform` (`AUTO_CORRECT`->`model.auto_correct`, `CONFIG_REWRITE`->`model.config_rewrite`,
  `COMPACT`->`model.compact_route`, `MODEL_RESOLVE`->`model.family_fallback`, `OVERLOAD_FALLBACK`->`model.overload_fallback`);
  `:165-184` `effectForStrategy` (Anthropic Messages: native-messages/responses-api/chat-completions; Responses:
  responses-passthrough/responses-chat-completions; OpenAI chat: chat-completions).
- `observability/request-store.ts:7` `RECENT_REQUEST_LIMIT = 256`; `:9-55` endpoint/error allowlists;
  `:67-106` `ObservedRequest`/`RequestActivitySnapshot`/`RequestActivitySummary` shapes; `:116-160` fixed ring
  newest-first `updateFirst`; `:162-421` `RequestActivityStore` (`start`, `recordRequestedModel`, `recordModelMapping`,
  `recordStrategy`, effect buffers, `recordEffect`, `recordError`, `markStreaming`, `markStreamOwned`, `markAborted`,
  `complete`, `completeStream`, `snapshot`, `summary`, `reset`); `:424-434` `classifyObservedEndpoint` (excludes
  `/dashboard` and `/dashboard/*`; malformed -> `unmatched`); `:436-453` normalize trailing slash, known endpoints,
  `/responses/:responseId`, `/responses/:responseId/input_items`; `:455-474` `sanitizeObservedError`; `:476-532`
  projection and sanitizers (`OBSERVED_METHOD_RE`, model id, tag, error summary); `:534-565` safe error category
  allowlist.
- `observability/request-completion.ts:1-65` — `completeRequest` (header-time; stream-owned records status only),
  `completeStreamRequest` (terminal from stream `finally`), console log from the terminal record.
- `lib/request-logger.ts:8-24` model transform types; `:26-86` `RequestCorrelation` (`requestId` UUID,
  `callerRequestId` from `x-request-id`, `responseRequestId = callerRequestId ?? requestId`); `:88-229` recovery event
  names/fields, `isRoutineRecoveryEvent` suppression, `formatRecoveryEventLine`, `sanitizeCallerRequestId` (`_`, max
  128), `sanitizeAccountName` (`_`, max 64); `:240-286` elapsed/path/effective model; `:291-300` append model step;
  `:302-321` model mapping format; `:323-325` `shouldLogRequest` (`status >= 400 || debug`); `:332-370` `logRequest`
  line format and level (5xx error, 4xx warn, else debug).
- `lib/cors-policy.ts:1-78` — protected paths `/dashboard`, `/dashboard/*`, `/token`, `/usage`; loopback origin
  predicate; `Vary: Origin`; preflight 204 headers (`access-control-allow-origin` only for allowed origin,
  `access-control-allow-methods` echo or `GET, POST, DELETE, OPTIONS`, `access-control-allow-headers` echo or
  `content-type, authorization, anthropic-version, x-api-key`, `access-control-max-age: 600`, `Vary: Origin,
  Access-Control-Request-Method, Access-Control-Request-Headers`); never `Access-Control-Allow-Credentials`.
- `routes/dashboard/route.ts:47-53` base headers (`cache-control: no-store`, `cross-origin-resource-policy:
  same-origin`, `referrer-policy: no-referrer`, `x-content-type-options: nosniff`, `x-frame-options: DENY`);
  `:66-81` JSON-body mutation paths/methods; `:142-168,376-410` dashboard access guard (live peer loopback, loopback
  host incl. rejecting `0.0.0.0`, `Sec-Fetch-Site` case-insensitive trim in {same-origin, none, absent}, `Origin` equal
  request origin, mutating `/dashboard/api/*` non-JSON Content-Type rejected, JSON-body paths require Content-Type);
  `:416-426` 403 body `{"error":{"message":"Dashboard access is restricted to the local machine.","type":"invalid_request_error"}}`
  with base headers; `:457-483` `apiError`/`apiResponse` envelope (`schemaVersion:1`, `generatedAt`,
  `error:{message,type:"invalid_request_error"}`).
- `routes/dashboard/handler.ts:22-24` quota TTL 60 s/timeout 5 s; `:43-124` `DashboardQuotaCache` keyed by runtime
  `WeakMap` (cached/in-flight), force refresh, stale/unavailable on failure, timeout; `:128-150` account projection
  fields; `:152-189` model catalog projection/target views; `:191-239` behavior projection; `:241-274` overview
  projection/activity/upstream queue snapshot; `:276-319` account health (github/copilot/quota); `:321-323`
  requests snapshot; `:325-372,374-424,426-464` model projection/billing/capability; `:466-493` quota projection/toIso.
- `routes/dashboard/metadata-refresh.ts:8-182` — `DashboardMetadataRefresher`: 5 s per-account timeout, fingerprint
  coalescing, pending newest snapshot, per-account `runWithAccountRuntime`, independent github/quota/models settle,
  `not_applicable` omitted from status aggregate, `ok`/`partial`/`unavailable`, `stale` when previous data exists.
- `routes/dashboard/contract.ts:1-350` — wire contract shapes for `DashboardEnvelope`, `DashboardErrorBody`,
  `DashboardQuota*`, `DashboardGithubHealth`, `DashboardCopilotHealth`, `UpstreamQueueSnapshot`, `OverviewResponse`,
  `DashboardModel*`, `ModelsResponse`, `BehaviorResponse`, `ObservedRequest`, `RequestsResponse`,
  `AccountRoutingSummary`, `DashboardAccount`, `AccountsResponse`, `AccountAuthenticationSession`,
  `MetadataRefreshResponse`, request bodies.
- `src/server.ts:254-328` — request observation lifecycle: `onRequest` ignores `OPTIONS` and dashboard paths, starts
  activity with account name; second `onRequest` records target-gate refusals; CORS hook; `x-request-id` response
  header; requested model from POST body; `onAfterResponse` completion; `onError` sanitized error; preflights leave no
  active entry. `src/deliver/index.ts:12-65` stream ownership/finalizer.
- `src/pipeline/runner.ts:279-372` model mapping/strategy/effect buffering and abort marking;
  `src/clients/upstream-queue-recovery.ts:364-387` recovery effect mapping; `src/transform/responses-upstream.ts:40-87`
  Responses effects and terminal failure/EOF summaries; `src/routes/messages/strategy-registry.ts:101-125` messages
  effects; `src/routes/chat-completions/handler.ts:46-53` chat default/rename effects;
  `tests/dashboard-store.test.ts`, `tests/dashboard-introspection.test.ts`, `tests/dashboard-metadata-refresh.test.ts`,
  `tests/dashboard-runtime.test.ts`, `tests/dashboard-recovery-correlation.test.ts`, `tests/server-security.test.ts`,
  `tests/reliability.test.ts` are the reference behavior rows.

**Repo map pinned on `039b0e2f`:**

- `src/Ghcp/Hosting/GhcpApplication.cs:31-235` (CreateAsync, DI registrations `:79-116`, routed/legacy startup
  `:183-210`, middleware order `:202-233`, endpoint map `:235`); `src/Ghcp/Hosting/GhcpEndpointMap.cs:10-23`;
  `src/Ghcp/Hosting/UnknownRouteEndpoint.cs:10-43`; `src/Ghcp/Hosting/ShutdownDrainTracker.cs`.
- `src/Ghcp/Features/GenerativePipeline/GenerativePipelineRunner.cs:127-256` (`ExecuteWithLeaseAsync`),
  `:341-447` (`Prepare`), `:649-680` (`GenerationRequest`/`GenerationPlan`/`PipelineActiveRuntime`);
  `GenerativePipelineRunner.Streams.cs:22-492`; `GenerativePipelineRunner.Fallback.cs:18-107`;
  `PatchOutcome.cs:5-13`; `ResponsesChatBridgeRequest.cs:47-68`.
- `src/Ghcp/Features/CopilotResponsesWire/ResponsesTerminalObserver.cs:11-83`;
  `src/Ghcp/Kernel/Wire/PatchTerminal.cs:1-8`; `src/Ghcp/Features/UpstreamRecovery/UpstreamRecoveryRecord.cs:1-60`;
  `src/Ghcp/Features/UpstreamDispatch/UpstreamDispatcher.cs:48-49,208,528,539,547`;
  `src/Ghcp/Features/UpstreamAdmission/UpstreamAdmissionQueue.cs:185-207` (`Snapshot`), `:437-448` (observer);
  `src/Ghcp/Features/UpstreamAdmission/UpstreamAdmissionSnapshot.cs:1-9`.
- `src/Ghcp/Features/AccountRouting/AccountRuntime.cs:11-49`; `AccountRuntimeTable.cs:9-100`;
  `AccountRuntimeAccessor.cs:10-51`; `AccountRoutingSelectionMiddleware.cs:15-75`; `WhatwgHostname.cs`.
- `src/Ghcp/Features/AccountRegistry/AccountRegistry.cs:15-287`, `AccountRoutingSummary.cs:4`,
  `LegacyAccountMigration.cs:129-141`; `src/Ghcp/Features/StartCommand/StartCommand.cs:489-531`.
- `src/Ghcp/Features/ModelCatalog/CopilotModel.cs:10-24`, `CopilotModelCapabilities.cs:6-24`,
  `CopilotModelLimits.cs:6-10`, `CopilotModelSupports.cs:9-28`, `ModelCatalog.cs:14-255`;
  `src/Ghcp/Features/ModelsList/ModelsListHandler.cs:10-55`, `ModelsListProjection.cs:12-78`;
  `src/Ghcp/Features/ModelResolution/ModelResolver.cs:13-68`, `ModelResolutionResult.cs:7-31`,
  `ModelResolutionReason.cs:3-8`, `CopilotModelQuirks.cs:5-70`, `ModelFallbackSelection.cs:6-58`.
- `src/Ghcp/Features/UsageStatus/CopilotUsage.cs:1-214`, `CopilotQuota.cs:4`, `CopilotUsageClient.cs:15-54`,
  `UsageStatusHandler.cs:15-165`; `src/Ghcp/Features/Health/HealthHandler.cs:11-38`;
  `src/Ghcp/Features/TokenStatus/TokenStatusHandler.cs:9-36`.
- `src/Ghcp/Features/ResponsesResources/ResponsesResourcesHandler.cs:22-215`;
  `src/Ghcp/Features/ChatCompletions/ChatCompletionsHandler.cs:6-14`;
  `src/Ghcp/Features/Messages/MessagesHandler.cs:6-14`; `src/Ghcp/Features/Responses/ResponsesHandler.cs:6-14`;
  `src/Ghcp/Features/MessagesCountTokens/MessagesCountTokensHandler.cs:23-90`.
- `src/Ghcp/Kernel/LoopbackPeer/LoopbackPeer.cs:9-28`; `src/Ghcp/Features/LoopbackPeerGuard/LoopbackPeerGuardFilter.cs:12-26`;
  `src/Ghcp/Kernel/ErrorDialect/ErrorDialect.cs:7-18`; `src/Ghcp/Kernel/RequestTargetPath/RequestTargetPath.cs:10-38`.
- `src/Ghcp/Features/WireSelection/WireSelector.cs:13-87`, `WireSelection.cs:5`, `PassthroughDecision.cs:5`,
  `WireSelectionOptions.cs:4`; `src/Ghcp/Features/GhcpConfiguration/GhcpRuntimeOptions.cs:1-104`,
  `GhcpConfigFile.cs:1-77`, `GhcpOptions.cs:1-57`, `ModelFallbackSelection.cs:6-58`.
- `tests/Ghcp.CodecTests/AccountRegistryThresholdsTests.cs`, `AccountRegistryMutationPlanTests.cs`,
  `AccountRegistryProvenanceTests.cs`, `AccountRegistryEvidence.cs`, `AccountRegistryTestStore.cs`;
  `tests/Ghcp.HostTests/RoutedHostApp.cs`, `HostFixture.cs`, `RemoteIpAccessor.cs`;
  `tests/Ghcp.CodecTests/CodecTestTimeoutPolicyTests.cs:19-46`;
  `tests/Ghcp.HostTests/HostTestTimeoutPolicyTests.cs:19-47`.
- `.harness/Smoke.fs:685-691`, `.harness/All.fsx:60-70`, `.harness/Ghcp.Harness.fsproj` (same load order),
  `.harness/NamingGuard.fs:140-180,245-253`, `.github/workflows/ci.yml:195-202`.

## Scope

### A. Slices and types (0016a)

New slices under `src/Ghcp/Features/` (slice-map.md names; one top-level type per file; no banned suffixes):

- **`RequestActivity`** (owner of observation metadata and effect catalog):
  - `RequestActivityStore` (ring capacity 256, active map, stream-owned map, effect buffers, totals, snapshot/summary,
    reset; thread-safe lock; `TimeProvider` injected so tests use `FakeTimeProvider`, no `Date.Now`); `ObservedRequest`,
    `ObservedRequestState`, `ObservedModelTransform`, `ObservedModelMapping`, `ObservedEffect`, `RequestActivitySnapshot`,
    `RequestActivitySummary`, `RequestActivityStoreOptions` (capacity default 256; tests may not exceed 256).
  - `RequestActivityAccessor` / `RequestActivityFeature` (request-scoped request id/activity sink; hosting sets it;
    avoids global static state; `RequestActivityRecorder` helper used by runner/handlers) — names indicative.
  - `RequestEffectCatalog` (35 reference definitions exactly in reference order + category/label; code-owned immutable
    table; fixture oracle `Fixtures/RequestActivity/effect-catalog.oracle.json`); `RequestEffectNormalizer`
    (normalizes ghcp effect strings to `(id, count)` per the mapping table below); `RequestEndpointClassifier`
    (exact `classifyObservedEndpoint` port; `/dashboard*` -> excluded; dynamic response IDs collapsed); `RequestErrorSanitizer`
    (exact `sanitizeObservedError`, method/model/tag/error-summary allowlists); `RequestActivityLimits` constants.
  - **Effect mapping (binding).** The 35 reference IDs are the catalogue in reference order. Existing ghcp
    `PatchOutcome.Effects`/`UpstreamRecoveryRecord` strings are normalized without changing any wire or fixture effect:
    - `<catalog-id>:<positive integer>` -> catalog id with that count (`messages.thinking_blocks_filtered:2`,
      `responses.function_apply_patch:2`, `responses.phase_filtered:1`, `responses.parameter_filter:3`, etc.);
      a bare catalog id -> count 1.
    - ghcp-only effect strings kept verbatim as dynamic IDs with count 1 (`lossy_field_ignored:<path>`,
      `deprecated_field_upgraded:<path>`, `lossy_*`, `stream_upstream_failed`, `stream_frame_unprojectable`,
      `chat.max_completion_tokens_defaulted`, `responses.chat_translation_lossy`); accepted only when matching
      `^[a-z][a-z0-9_.-]*(?::[A-Za-z0-9_*\[\].-]+)?$` and length <= 128; anything else is dropped, never stored.
    - reference `chat.max_tokens_defaulted` maps to ghcp `chat.max_completion_tokens_defaulted` (ghcp always writes
      `max_completion_tokens`, decision 16); reference `chat.max_tokens_renamed` is never emitted (ghcp's
      `deprecated_field_upgraded:max_tokens` covers the inbound upgrade). `model.config_rewrite` and
      `model.compact_route` have no producer until 0011 and stay in the catalog with zero counts; `model.auto_correct`
      is emitted for normalized/dash-dot model resolution, `model.family_fallback` for the Messages Claude family
      mapping, `model.overload_fallback` for the one-hop overload fallback; `strategy.*` is emitted for the six
      currently served client/wire cells (Chat->Chat `strategy.chat_completions`; Messages native
      `strategy.native_messages`, Messages->Responses `strategy.responses_translation`, Messages->Chat
      `strategy.chat_fallback`; Responses passthrough `strategy.responses_passthrough`, Responses bridge
      `strategy.responses_chat_completions`). 0010b's not-yet-merged cells are out of scope; if 0010b lands first the
      mapping adds no new reference ID and emits the closest existing strategy ID only where the reference table has
      one (contract update required otherwise).
    - `Behavior.effects` = the 35 catalogue entries in reference order (each with live total count) followed by every
      observed dynamic ID sorted with `StringComparer.Ordinal`, category `"Compatibility"`, label equal to the id, and
      live count. `Requests.effectCounts` is the raw `Record<string, number>` of all normalized IDs (catalogue and
      dynamic), sorted by key at serialization.
  - **Sanitizers (exact reference allowlists):** known endpoints set (root and `/v1` aliases for models, chat,
    Responses, Messages, images, decisions, systemone, `/`, `/health`, `/token`, `/usage`, `/embeddings`,
    `/responses/input_tokens`); dynamic regexes for `/responses/:responseId` and
    `/responses/:responseId/input_items`; trailing slash normalized once; unknown/unmatched path -> `unmatched`;
    `/dashboard` and `/dashboard/*` -> excluded (`undefined`); method `^[A-Z]{1,12}$` else `OTHER`; model id
    `^[a-z\d][\w.:/-]{0,127}$` else `invalid-model-id`; tag `^[a-z\d][\w.:-]{0,63}$` else `unknown`; error summary
    allowlist exact regex (Unhandled proxy error, Upstream timeout, Request validation failed, Unknown endpoint,
    (Upstream )?HTTP 1-5xx with optional bounded category) else `Unhandled proxy error`; observed error categories
    exact 13-name allowlist. No raw URL/query/header/body/token/prompt ever enters the store.
  - **Store semantics (exact reference):** start ignores duplicate request id; active recorded newest-first in
    snapshot; complete writes one ring slot O(1), returns terminal record, sets state `aborted` when aborted without
    errorSummary, else `failed` when status >= 400 or errorSummary set, else `completed`; totals started/completed/
    failed/aborted; `markAborted` on active sets aborted (completion counts aborted), on a recent completed entry
    reclassifies it (decrement completed, increment aborted), never reclassifies failed; stream-owned request defers
    terminal completion to `completeStream` while header-time complete only records status (first status wins);
    effect buffer start/commit/discard; recordEffect floors count and ignores <=0/non-finite; late abort after failed
    keeps failed. Request duration computed from injected `TimeProvider` (ms >= 0). Snapshot clones arrays; synopsis
    never mutates stored entries.
- **`RequestCorrelation`**: `RequestCorrelation` record (`RequestId` UUID v4 string, optional `CallerRequestId`,
  `ResponseRequestId`), `RequestCorrelationAccessor`, `RequestCorrelationMiddleware`. Read caller `x-request-id`
  header (trimmed? exact header string; present-but-empty yields `CallerRequestId` omitted and `ResponseRequestId`
  empty string per reference `??`), generate a fresh UUID v4 per request, response header `x-request-id` =
  `ResponseRequestId`; two requests with the same caller id get distinct internal ids. Header is set on every
  response after hostname selection (including dashboard guard 403, 404/405 fallback and errors); the 421 hostname
  refusal keeps its reference headers only (no `x-request-id`). Caller id/account name log sanitizers exact reference
  (`_` replacement, max 128/64).
- **`RequestConsoleLog`**: `RequestConsoleLogWriter` + `RecoveryEventLog` (names indicative). Access line exact
  reference format `<- METHOD path status duration [ model=orig -[TAG]-> next ] [ account=..] rid=<first8>
  [callerRid=..]`; `path` = pathname + query for parseable URLs else raw; model mapping from the completed
  `ObservedRequest` (same record as dashboard); level: >=500 error, >=400 warn, else debug; `shouldLogRequest` =
  `status >= 400 || verbose` (ghcp's `--verbose` maps reference debug level; a `GhcpRuntimeOptions.LogRequests`
  bool default true is added for parity with reference `logRequests` option and tests; no config key). Writes to
  `ConsoleOut`/`ConsoleError` as reference consola streams (warn/error to error writer, debug to out? Contract pins:
  writer passed from options; tests capture both). Recovery summaries: structured line
  `Upstream <rate limit|overload|recovery> <decision/event> account=.. status=.. model=.. scope=.. retry=.. connection=..
  wait=.. source=.. queueWait=.. slots=.. queue=.. budget=.. rid=<first8>`; routine events (cooldown, grant with
  queueWait 0, retry with status and decision retry) are suppressed at default logger; caller/account sanitized;
  recovery summary source is the structured recovery event, never console parsing. No tokens/prompts/bodies in any
  line (security.md; `secret-log-guard` + redaction test).
- **`LoopbackCors`**: `LoopbackCorsPolicy` pure policy (`IsProtectedPath`, `AllowedOrigin`) + `LoopbackCorsMiddleware`
  installed after hostname selection and before route/guard; protected paths normalized one trailing slash
  (`/dashboard`, `/dashboard/*`, `/token`, `/usage`) receive no CORS header and no preflight response; public routes
  always add `Vary: Origin`, add `Access-Control-Allow-Origin: <origin>` only when origin parses and its hostname is
  loopback (`localhost`, `*.localhost`, loopback IP literal; `0.0.0.0` excluded; `null` rejected), never
  `Access-Control-Allow-Credentials`; `OPTIONS` public route answers 204 with exact fallback/echo headers and
  `Access-Control-Max-Age: 600`; foreign/no origin answers 204 without ACAO; preflights never enter the activity store
  or console log; 421 hostname refusal happens before CORS (no ACAO on 421).
- **`DashboardAccessGuard`**: `DashboardAccessGuardFilter`/middleware + `DashboardBaseHeaders` + `DashboardApiErrorBody`
  (shared by monitor routes here and account routes in 0016b). Applies to every registered `/dashboard/api/*` route
  and any dashboard route 0017 adds. Exact rules from `route.ts:376-410`: live peer must be loopback (ghcp resolves
  `HttpContext.Connection.RemoteIpAddress`; null is non-loopback -> 403); request hostname after WHATWG canonicalization
  must be loopback (`localhost`, `*.localhost`, loopback IPv4/IPv6 literal; `0.0.0.0` rejected) else 403; present
  `Sec-Fetch-Site` trimmed/case-insensitive must be `same-origin` or `none` else 403; present `Origin` must equal the
  request's scheme+authority origin else 403; for `POST`/`PUT`/`PATCH`/`DELETE` on `/dashboard/api/*`: any present
  Content-Type must have media type `application/json` (case-insensitive, parameters ignored) else 403; routes in
  JSON-body set (`accounts`, `accounts/bootstrap`, `accounts/default`, plus the M365 JSON-body paths reserved for
  0019b) require Content-Type else 403; bodyless mutations (`refresh`, `DELETE accounts/:name`, M365 `probe`) may omit
  Content-Type. Rejections use 403 exact body `{"error":{"message":"Dashboard access is restricted to the local
  machine.","type":"invalid_request_error"}}`, Content-Type `application/json`, and the five base headers. Every
  dashboard response (success/error/guard rejection) carries `Cache-Control: no-store`,
  `Cross-Origin-Resource-Policy: same-origin`, `Referrer-Policy: no-referrer`, `X-Content-Type-Options: nosniff`,
  `X-Frame-Options: DENY`. Guard runs before route handler/body parsing; dashboard API routes are excluded from the
  activity ring and console log (reference `classifyObservedEndpoint` returns undefined). No `/dashboard` HTML or
  assets are mapped here (0017).
- **`DashboardOverview`**: `DashboardQuotaCache` (per-runtime identity cache/in-flight using `ConditionalWeakTable`
  or reference-counted runtime key; TTL 60 s, timeout 5 s, force refresh, coalescing, cached failure, stale on
  failure with prior value, runtime replacement isolation; uses injected quota loader delegate/`CopilotUsageClient`,
  `TimeProvider`, no `Date.Now`), `DashboardQuotaCacheEntry`, `DashboardQuotaProjection`, `DashboardAccountHealth`,
  `DashboardGithubHealth`, `DashboardCopilotHealth`, `DashboardOverviewResponse`/`DashboardOverviewEnvelope`,
  `DashboardOverviewHandler`. Projection exact reference: `status` = `ok` when copilot healthy (`token configured`,
  catalog loaded, not expired, last refresh succeeded != false) else `degraded`; `version` `GhcpVersion.Informational`;
  `startedAt` process start ISO (from hosting startup time, injectable `TimeProvider`), `uptimeMs` >=0 from
  `TimeProvider`; `auth.upstream` `"github"`, `identity` = runtime GitHub login when known (nullable), `github`
  `{status: ok|unknown|missing, login?, lastValidatedAt?, accountType}` (missing when no GitHub token; unknown when
  token present but no validation timestamp; ok after validation), `copilot` `{status: ok|degraded|missing,
  modelsLoaded, expiresAt?, lastRefreshAt?, lastRefreshSucceeded?}`, `accounts {currentAccount, defaultAccount,
  totalAccounts}` from the live runtime + account snapshot; `quota` cache projection; `activity` summary
  (`activeRequests`, `recentRequests`, started/completed/failed/aborted) + selected runtime queue `Snapshot()`
  (`active`, `concurrency`, `pending`, `maxPending`, `accountCooldown`, `modelCooldowns`). Never exposes token values,
  raw errors, prompts or bodies. Account health fields require adding read-only status to `CopilotBearerSource`
  (`ExpiresAt`, `LastRefreshAt`, `LastRefreshSucceeded`) and `AccountRuntime` (`AccountType`, `GitHubLogin`,
  `GitHubValidatedAt`); legacy start sets login/validation from the resolved origin when available, routed startup
  leaves them unset until metadata refresh validates `/user`.
- **`DashboardRequests`**: `DashboardRequestsHandler` + response contracts (`RequestsResponse` with envelope,
  `capacity: 256`, `active`, `recent`, `totals`, `effectCounts`); reads `RequestActivityStore.Snapshot()`; excludes
  dashboard paths; no query/body/headers; serialization order exact contract fixtures.
- **`DashboardModels`**: `DashboardModelsHandler`, `DashboardModelCatalog`, `DashboardMetadataRefresher`,
  `DashboardMetadataRefreshRequest`, `DashboardModelProjection`, `DashboardModelsResponse`, `DashboardTargetProjection`.
  - `GET /dashboard/api/models`: optional `target` query (non-empty other than absent; empty string treated as
    absent per reference `target && target`); project selected runtime's catalog; response `{schemaVersion:1,
    generatedAt, target:{name, hostname?, upstream:"github", current}, targets:[{name,hostname,upstream:"github",
    isDefault}], models:[DashboardModel]}`. `targets` from account snapshot sorted InvariantCulture when managed,
    else from `AccountRuntimeTable` routing/runtimes when routing enabled, else empty (legacy unmanaged); unknown
    requested target -> 404 `{"error":{"message":"Unknown target \"x\".","type":"invalid_request_error"}}` (message JSON
    quotes target); omitting target or naming current selects current runtime; every projection runs inside the
    selected runtime's `AccountRuntimeAccessor.Bind`.
  - `DashboardModel` fields exact contract: `id`, `name`, `vendor`, `version`, `preview`, `pickerEnabled` from
    `CopilotModel` (new fields default/absent rules: missing vendor/name omitted? contract fixture pins sparse
    behavior); `upstream.endpoints` filtered `SupportedEndpoints` starting `/` and length <=128; `upstream.capabilities`
    (`family`, `object`, `tokenizer`, `type`, `limits` including `max_context_window_tokens`, `max_output_tokens`,
    `max_prompt_tokens`, `max_inputs`, `vision` with `max_prompt_image_size`, `max_prompt_images`,
    `supported_media_types`, and `supports` with tool_calls/parallel_tool_calls/dimensions/adaptive_thinking/vision/
    streaming/structured_outputs/reasoning_effort copied only when present); `upstream.policy {state, terms}` when
    present; `upstream.billing.tokenPrices` with USD normalization `(credits / batchSize) * 10000` rounded to 6
    decimals, `batchSize` nonnegative finite, zero batch allowed only with zero credits, longContext only when a
    field differs, `maxPromptTokens`; `effective`:
    `defaultMessagesStrategy` (`"unavailable"` for image-only; `"native-messages"` when `/v1/messages` advertised and
    output_config-compatible; else `"responses-api"` when `/responses` advertised; else `"chat-completions"`),
    `nativeMessagesAvailable` (`/v1/messages` support), `responsesAvailable`/`nativeResponsesAvailable` (`/responses`),
    `defaultResponsesStrategy` (`"responses-passthrough"` when `/responses`; else `"responses-chat-completions"` when
    `ResponsesChatCompletionsFallback` and `/chat/completions`; else null), `outputConfig`
    (`CopilotModelQuirks.SupportsOutputConfig`), `nativeStructuredOutput` (`CopilotModelQuirks.SupportsStructuredOutputs`),
    `messagesStructuredOutput` (`(native || responses) && OutputConfig && SupportsStructuredOutputs`),
    `toolCalls`, `vision`, `adaptiveThinking` (from `CopilotModelQuirks`/supports), `reasoningEffort` array,
    `responsesParameterFilters` (empty while 0011 policy keys are unapplied; later 0011 replaces the source),
    `contextManagement` (false while 0011 unapplied), `chatTokenParameter` (`"max_completion_tokens"`, constant for
    ghcp; reference's `max_tokens` rename shim is deleted). `CopilotModel` gains the raw fields (`Capabilities.Family/
    Object/Type`, full limits/vision, policy, billing) without changing `/models` public projection bytes.
  - `POST /dashboard/api/refresh`: bodyless mutation; requires account snapshot with `RoutingEnabled` true and an
    attached registry/manager, else 409 `Account management is unavailable for this process configuration.`; calls
    `DashboardMetadataRefresher.Refresh(accounts, quotaCache)`; for each account binds its runtime, runs with 5 s
    timeout: GitHub identity refresh (through a Hosting-supplied delegate using `GitHubDeviceFlowClient.GetUserAsync`
    with runtime GitHub token/API base, setting runtime login/validatedAt on success), quota cache `Refresh()`,
    model catalog refresh (reload catalog for that runtime; failure preserves prior catalog), concurrently;
    response `{schemaVersion, generatedAt, status: ok|partial|unavailable, accounts:[{name, github:{status}, models:
    {status}, quota:{status}}]}`; statuses `ok` on fulfilled/available, `stale` on failure with prior data,
    `unavailable` otherwise; `not_applicable` omitted from aggregate; `ok` if every non-not_applicable status ok,
    `partial` if any ok/stale, else `unavailable`. Coalesce concurrent refreshes by account fingerprint (name +
    hostname + runtime identity), run the newest pending snapshot after an active refresh completes, timeout a hung
    source without blocking later refreshes. No M365 target in this goal (`isM365` branch absent; 0019b adds it).
- **`DashboardBehavior`**: `DashboardBehaviorHandler` + `BehaviorResponse` contracts. Hosting passes an immutable
  `DashboardBehaviorInput` snapshot built from resolved options at startup (and refreshed only by future reload
  owners): `modelRouting` (`rewrites` empty until 0011 applies `modelRewrites`; `autoCorrect.enabled` = catalog has
  models; `compact {enabled:false, smallModel? absent}`; `familyFallbacks` from `ModelFallbackSelection.Resolve`
  against selected runtime catalog; `overloadFallbacks` from resolved `OverloadFallbackMap` sorted ordinal),
  `strategies` (`messages:["native-messages","responses-api","chat-completions"]`,
  `responses:["responses-passthrough","responses-chat-completions"]`, `chatCompletions:["chat-completions"]`),
  `parameterHandling` (`responsesFiltersReplaceDefault:false`, `responsesFilters:[]`,
  `responsesOutputTokenFloor:16`, `chatMaxCompletionTokenModels:[]` until 0011),
  `contextManagement` (`enabled:false`, `models:[]`, `autoCompactInput:false`, `defaultCompactThreshold:50000`),
  `toolCompatibility` (`responsesChatCompletionsFallback` and `functionApplyPatch` from resolved options,
  `remoteResponsesImageUrlsRejected:true`, `unresolvableResponsesItemsFiltered:true`), and `effects` from
  `RequestActivityStore.Summary()` using the catalogue + dynamic rule above. Every field is fixture-pinned; no
  invented value for unapplied 0011/0015 keys.
- **Read account snapshot (`AccountRegistry.GetSnapshot()` + accessor)**: add `AccountSnapshot`/`AccountSnapshotEntry`
  (`Name`, `Hostname`, `IsDefault`, `Runtime`) and `AccountRegistry.GetSnapshot()` sorted by `Name` with
  `StringComparer.InvariantCulture` (matching ghc-proxy `localeCompare`); `AccountRoutingSummary` already exists.
  Add Hosting `AccountRegistryAccessor` (registered singleton) with `Current` nullable and a read-only
  `Snapshot()` that returns the attached registry snapshot when present, else synthesizes the same sorted entries
  from `AccountRuntimeTable` when routing is enabled, else an empty accounts list for legacy unmanaged. `StartCommand`
  attaches the migrated registry after `LegacyAccountMigration.BootstrapAsync` (existing call path) and routed start
  attaches a registry built from startup routing/runtimes/paths/file store/liveness/config store/token store; in
  `RoutedHostApp`/HostFixture tests that do not attach a registry, monitor routes use the table fallback and account
  routes in 0016b answer 409 unavailable. 0016a adds no mutation methods. This method/type is production-called by
  overview/models/behavior target views and by 0016b account routes.

### B. Instrumentation points (binding)

- **Hosting pipeline order** (`GhcpApplication.cs`): hostname selection (`AccountRoutingSelectionMiddleware`) stays
  first; then (1) `RequestCorrelationMiddleware` (correlation id; response header after selection), (2) request
  activity start for non-OPTIONS non-dashboard requests (records account name from selected runtime only when routing
  enabled; legacy omits `accountName`), (3) `LoopbackCorsMiddleware` (public routes; protected paths skipped), (4)
  drain tracker/non-canonical-path middleware (unchanged), (5) endpoint map; responses/errors complete the activity
  record and write console log. Preflight OPTIONS and dashboard paths never start an activity entry. `LogRequests`
  default true added to `GhcpRuntimeOptions` (reference `logRequests` option; no config key). `RequestActivityAccessor`
  binds request id/store for handlers/runner; no `HttpContext` ambient static.
- **Generative pipeline** (`GenerativePipelineRunner` + partials): record requested model after validation; model
  mapping trace from `ModelResolver` (`Normalized`/changed -> `AUTO_CORRECT`; `Family` -> `MODEL_RESOLVE`; exact no-op
  -> empty trace) and overload fallback (`OVERLOAD_FALLBACK` from source.ResolvedModel to target.ResolvedModel);
  record selected strategy via the mapping table; record normalized `PatchOutcome.Effects` and recovery effects from
  `UpstreamRecoveryRecord`; source attempt trace/strategy/effects stay recorded when a fallback preflight fails or is
  discarded (fallback attempt effects buffered until the fallback commit); stream ownership marks active `streaming`
  and defers terminal completion to the response stream's `finally`/client-abort backstop; client abort marks
  `aborted` (real failure wins over a later abort); Responses terminal `ResponseFailed`/`ResponseStreamEof` records
  `Upstream HTTP 200 (response_failed)`/`Upstream HTTP 200 (response_stream_eof)` and failed state even on HTTP 200
  (both direct Responses and Messages-via-Responses); no raw error/body strings. `PatchOutcome` may carry normalized
  effect/terminal metadata to the handler but wire bytes and existing 0009/0010a/0012 fixtures stay unchanged.
- **Non-generative handlers:** `ResponsesResourcesHandler` creates one `UpstreamRecoveryRecord` with an effects
  collector and records its normalized effects for input_tokens/resources; `ModelsListHandler` + `ModelCatalog`
  accept an optional recovery/effects collector so a model-cache-miss queue wait/retry/cooldown attributes to the
  active request (no signature break for startup catalog initialization; existing callers default null); `Health`,
  `TokenStatus`, `UsageStatus`, `MessagesCountTokens` record requested model/error/abort as applicable through the
  activity accessor; all endpoints complete through the hosting response lifecycle. Recovery effects from
  `UpstreamAdmissionQueue`/`UpstreamDispatcher` remain in `UpstreamRecoveryRecord` (one collector per request) and
  never depend on an injected logger.
- **Redaction:** no fixture token (`ghu_FAKE_*`, `mock-github-token`, `mock-copilot-*`), prompt/message string, tool
  argument, request/response body, auth header or raw URL query enters any activity projection, console line or log
  template; a dedicated test scans every projection/serialized JSON/log line in the fixture corpus for forbidden
  fixture tokens and prompt strings. `secret-log-guard` remains green (no new template placeholder words).
- **Performance/allocation:** start/update records metadata only; effect normalization allocates only on actual
  non-empty effects; snapshots allocate only on dashboard reads; no body cloning or reflection. `bench compare` of
  S1 before/after reports no regression per performance.md (measurement recorded in evidence; not waived).

### C. Fixtures, probes and mock

- Own probes root `docs/evidence/0016a-observability-dashboard-api/probes/` (never another goal's directory):
  - `generate-effect-oracle.ts` (Bun, pinned reference `ee0b3d56`) imports `ghc-proxy/src/observability/effects.ts`
    and writes `tests/Ghcp.CodecTests/Fixtures/RequestActivity/effect-catalog.oracle.json` (35 definitions in order
    plus model-tag/strategy mapping rows); manifest records `ghcProxyCommit`, `ghcProxyClean` and file SHA-256s.
  - `generate-request-store-oracle.ts` drives reference `ghc-proxy/src/observability/request-store.ts` with a
    scripted fake clock/event sequence (active/complete/stream deferral/abort/ring/effect buffer/sanitizers) and
    writes `tests/Ghcp.CodecTests/Fixtures/RequestActivity/store.oracle.json`.
  - `parse-count-thresholds.ts` (mdast + GFM) parses this goal's one R-COUNTS table into
    `probes/count-thresholds.oracle.json`; `parse-mutation-plan.ts` parses the test-quality table + evidence mutation
    table into `probes/mutation-plan.json`; `check-generators.ts` proves generator/parser inputs and generator closure;
    each writes `*.manifest.json` with goal+evidence inputs, pinned commit/clean and SHA-256s.
- Hand-authored reference-derived fixtures (each with `manifest.json` claiming every file and `ghcProxyCommit`/`ghcProxyClean`):
  - `tests/Ghcp.CodecTests/Fixtures/DashboardModels/models-cases.json` — model projection cases (billing
    normalization/long-context/malformed billing/image-only/bridge/sparse metadata/effective mapping/limits/vision/
    policy; `/models` byte identity).
  - `tests/Ghcp.CodecTests/Fixtures/DashboardBehavior/behavior-cases.json` — default/configured behavior snapshots
    and effect list ordering.
  - `tests/Ghcp.CodecTests/Fixtures/DashboardOverview/quota-cases.json` — quota projection/cache cases (input usage
    JSON + fake clock/loader outcomes).
  - `tests/Ghcp.CodecTests/Fixtures/RequestActivity/` also holds a redaction corpus file listing fixture token and
    prompt strings that must never appear in projections/logs.
- Fixture roots mirror new slice folders (`RequestActivity`, `DashboardModels`, `DashboardBehavior`,
  `DashboardOverview`), so no `NamingGuard` allowlist entry is needed and no root collides with another goal.
- Mock reuse: existing `MockUpstream`/`HostMockServer` scenarios S1/S2 and catalog/usage endpoints; extend `MockAccount`
  or catalog body only if a focused Host row needs usage fields; no new mock API required for monitor rows (quota
  loader is injected in Codec tests and the mock serves `/copilot_internal/user` for Host refresh/overview rows; add
  the missing usage fields to the mock usage body only if they are absent today, asserted by existing mock tests).

### D. Smoke cases (published binary, every tier-1 RID)

New `.harness/SmokeObservability.fs` module called once from `.harness/Smoke.fs` after `SmokeAccountRegistry.run`
(`Smoke.fs:691`) and registered in `.harness/All.fsx`/`.harness/Ghcp.Harness.fsproj`; cases are recorded by
`dotnet fsi build.fsx smoke --json`:

- `Goal 0016a request activity and dashboard monitor API`: start mock + published `ghcp start` with a mock token
  and loopback base URLs; send S1 chat (200), a malformed request (400), and a Responses request; assert each
  response has an `x-request-id` (generated UUID when absent; caller value preserved when supplied), `GET
  /dashboard/api/requests` has capacity 256, one completed and one failed recent entry with sanitized error and no
  prompt/token strings, `GET /dashboard/api/{overview,requests,models,behavior}` return 200 with `schemaVersion:1`,
  base headers and no mock token/prompt strings; `POST /dashboard/api/refresh` on legacy unmanaged process returns
  409 `Account management is unavailable for this process configuration.`.
- `Goal 0016a CORS correlation and dashboard guard`: loopback `Origin` preflight on `/v1/messages` returns 204 with
  echoed ACAO, no `Access-Control-Allow-Credentials`, max-age 600 and Vary; foreign Origin gets 204 without ACAO;
  `/dashboard` preflight gets no 204/ACAO; `/dashboard/api/overview` with cross-origin `Origin` returns 403 exact
  body plus all five base headers; `Header 0.0.0.0` host returns 403; `POST /dashboard/api/accounts` (0016b route
  may 404 or 409, guard first) without JSON Content-Type returns 403; `POST /dashboard/api/refresh` without a
  Content-Type is not 403; `/dashboard/api/overview` polling is absent from `/dashboard/api/requests` recent.
- `Goal 0016a dashboard redaction and projections`: with a routed two-account host (`RoutedHostApp` behavior not
  available to published smoke; use published `ghcp` with a routed config and mock accounts? use existing single
  mock and `--github-token` legacy for monitor projections), assert `GET /dashboard/api/models` reports the model
  projection fields, `GET /dashboard/api/behavior` reports the 35 catalogue entries in order and the expected
  strategy/default values, `/models` bytes are unchanged from the pre-0016 projection, and no dashboard response
  or stderr contains the mock GitHub token or prompt fixture string.

### E. Slice dependencies to add in `.harness/slice-dependencies.txt` and describe in `slice-map.md`

0016a adds exactly these feature-slice rows (Kernel/Platform/Hosting references need none; `Hosting` is outside the
table and wires everything):
- `RequestConsoleLog -> RequestActivity`
- `DashboardAccessGuard -> AccountRouting` (`WhatwgHostname` canonicalization)
- `DashboardOverview -> RequestActivity` (activity summary)
- `DashboardOverview -> AccountRegistry` (`GetSnapshot`/summary)
- `DashboardOverview -> UsageStatus` (quota loader/projection)
- `DashboardOverview -> ModelCatalog` (health/loaded state)
- `DashboardRequests -> RequestActivity`
- `DashboardModels -> RequestActivity` (behavior/effect summary if shared? Behavior is separate; Models uses catalog)
- `DashboardModels -> ModelCatalog`
- `DashboardModels -> ModelResolution` (`CopilotModelQuirks`/fallbacks)
- `DashboardModels -> WireSelection`
- `DashboardModels -> AccountRegistry`
- `DashboardModels -> DashboardOverview` (`DashboardQuotaCache` in metadata refresh)
- `DashboardModels -> GitHubDeviceFlow`? No: Hosting supplies an identity-refresh delegate (`Func<AccountRuntime,
  CancellationToken, Task<GitHubUserIdentity?>>`) so `DashboardModels` never names `GitHubDeviceFlow`; no edge.
- `DashboardModels -> UsageStatus`? Quota cache lives in `DashboardOverview`; Models injects the cache type through
  `DashboardOverview` edge; no direct `UsageStatus` edge.
- `DashboardBehavior -> RequestActivity` (effect counts)
- `DashboardBehavior -> AccountRegistry`? Behavior uses Hosting input snapshot and selected runtime catalog; no edge.
- `DashboardBehavior -> ModelCatalog` (catalog presence/fallbacks) and `ModelResolution` (`ModelFallbackSelection`
  values are passed in `DashboardBehaviorInput` from Hosting; avoid edge if input is plain; contract: Hosting builds
  the input, `DashboardBehavior` only uses `RequestActivity` plus its input record — one row `DashboardBehavior ->
  RequestActivity`).
- `RequestActivity` uses `TimeProvider` and `Kernel` only; `RequestCorrelation`/`LoopbackCors` use Kernel only.
- `GenerativePipeline -> RequestActivity` already exists (`slice-dependencies.txt`), and `Any -> AccountRouting` covers
  runtime access; no new `UpstreamDispatch`/`UpstreamAdmission` edge because recovery effects stay in
  `UpstreamRecoveryRecord` collectors and counters rather than a slice reference. No mutual edges.

## Done when

**Shared clauses.**

> **Counts (R-COUNTS).** Counts come from TRX, never from console text.
> - One new `ci.yml` tier-1 step, immediately after the 0013b capture step (`ci.yml:199-202`):
>   `dotnet fsi build.fsx trx-counts --capture --trx artifacts/counts/0016a --thresholds
>   docs/evidence/0016a-observability-dashboard-api/count-thresholds.json`, with `GHCP_CI_CODE_COMMIT` like its
>   neighbours. The directory is per goal; `--capture` runs every threshold filter with `/*/*/<class>*/*` and fails on
>   a missing TRX, missing `Counters`, non-integer attribute, `@failed > 0`, `ResultSummary/@outcome` not `Completed`,
>   `@executed != @passed`, `@passed` below threshold, a filter matching no test (exit 8/Total 0), or an executed test
>   class outside the filter. It must exit 0 on every tier-1 RID the `ci.yml` matrix runs on the head (win-x64,
>   linux-x64; osx-arm64 when restored). Local iteration reads `TestRun/ResultSummary/Counters/@passed` with
>   `XDocument` (namespace `http://microsoft.com/schemas/VisualStudio/TeamTest/2010`); console text is never parsed.
> - **Thresholds are contract literals.** `probes/parse-count-thresholds.ts` parses the one table under "Done when"
>   whose header is `Class | Project | Threshold | Composition`, fails unless exactly one matches and is non-empty,
>   and writes `probes/count-thresholds.oracle.json` as `[{class, project, threshold}]`, listed in its manifest.
>   `DashboardMonitorThresholdsTests` (Codec, STJ, own `EvidenceRoot`) asserts the committed
>   `docs/evidence/0016a-observability-dashboard-api/count-thresholds.json` equals that oracle entry for entry.
> - Every threshold equals the number of cases its row enumerates. Every suite is a new class with a unique name; no
>   class, fixture root or probe path collides with 0007a/0007c/0007d/0009/0010a/0010b/0012/0013a/0013b or 0016b,
>   and no row's `Class` is a strict prefix of another row's `Class`. `DashboardMonitor*` evidence classes are
>   mutually distinct; `RequestActivity*`, `RequestCorrelation`, `DashboardQuotaCache`, `DashboardModelsProjection`,
>   `DashboardBehaviorProjection`, `RequestConsoleLog`, `CorsRoute`, `DashboardAccessGuard`, `DashboardMonitorRoute`
>   are distinct.
>
> **Self-test results (R-SELFTEST).** For each named case `N`,
> `dotnet fsi build.fsx self-test --filter N --json <path>` exits 0 and the JSON parses to
> `{schema:1, cases:[…]}` with exactly one case named `N` and `passed = true`; a zero-match filter exits 1 and writes
> `cases: []` (`cli.zero-match-filter`). No `selftest-expected.json` is added for this goal and no new harness
> self-test case is added (0016a adds no harness rule): the literal list is the eight existing cases
> `evidence-guard.pass`, `evidence-guard.goal-status`, `trx-counts.provenance`, `trx-counts.incomplete`,
> `trx-counts.zero-match`, `trx-counts.class-scope`, `trx-counts.threshold-shape`, `cli.zero-match-filter`.
>
> **Behavior must-fail (base `039b0e2f`, 2026-12-27).** As commands whose judgement is a TRX, smoke JSON artifact or
> self-test artifact read with `XDocument`/STJ — never a guard's findings-only console text and never a docs-only
> change:
> - Every new Codec class filter exits 8 on `039b0e2f` (`Zero tests ran`, TRX `Counters/@total = 0` or no TRX) under
>   `artifacts/0016a/base/`: `RequestActivityStoreTests`, `RequestActivitySanitizerTests`,
>   `RequestEffectCatalogTests`, `RequestCorrelationTests`, `DashboardQuotaCacheTests`,
>   `DashboardModelsProjectionTests`, `DashboardBehaviorProjectionTests`, `DashboardMonitorThresholdsTests`,
>   `DashboardMonitorMutationPlanTests`, `DashboardMonitorProvenanceTests`. The base commands use
>   `dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -c Release -- --treenode-filter "/*/*/<Class>*/*"
>   --report-trx --report-trx-filename base-<class>.trx --results-directory artifacts/0016a/base`; the same commands
>   on the head exit 0 with the `@passed` values below.
> - Every new Host class filter exits 8 on `039b0e2f` (`@total = 0`): `RequestActivityRouteTests`,
>   `RequestConsoleLogTests`, `CorsRouteTests`, `DashboardAccessGuardTests`, `DashboardMonitorRouteTests`; on the
>   head the same commands exit 0 with the values below.
> - **JSON artifact red:** `dotnet fsi build.fsx smoke --json artifacts/0016a/base/smoke.json` on `039b0e2f`
>   produces `{schema_version:1, rid, ok, checks:[{name,status,detail}]}` with none of the three `Goal 0016a ...`
>   check names; the STJ read assertion (all three present with `status == "pass"`) is red on the base artifact and
>   green on the head artifact. The producer itself exits 0 on base because old checks still pass; the required
>   judgement is the check-name/status assertion over `artifacts/0016a/base/smoke.json`.
> - Existing suites whose behavior changes only add headers/fields that their assertions do not pin (`OperatorRoutesTests`,
>   `AccountRoutingRouteTests`, `ResponsesResourcesTests`, `ModelsListProjectionTests`, `ModelCatalogTests`,
>   `CheckUsage*Tests`, `UpstreamRecoveryRouteTests`, `AccountMigrationStartTests`, `GheCommandTests`) stay green with no
>   count or name change; base-red is the new classes/smoke names, not a copied-class pin.
>
> **R-COUNTS table — 0016a total: Codec 89, Host 67 (156).**

| Class | Project | Threshold | Composition |
|---|---|---|---|
| `RequestActivityStoreTests` | `Ghcp.CodecTests` | 22 | active start/sanitize/account; duplicate start ignored; requested model; model mapping/trace/effects; strategy; effect buffer commit; effect buffer discard; effect count floor/ignore; error summary; streaming state; complete active to recent; stream-owned deferral/status; completeStream default; failed/aborted classification; markAborted active; late abort reclassifies completed; late abort keeps failed; complete unknown request is no-op; ring cap 256 newest-first; active separate/snapshot order; summary/reset; snapshot arrays cloned |
| `RequestActivitySanitizerTests` | `Ghcp.CodecTests` | 14 | known endpoints; trailing-slash/unknown; dynamic response IDs collapsed; dashboard excluded; malformed URL; method allowlist; model-id allowlist; tag allowlist; accepted error summaries; unknown error summary; timeout/504; NOT_FOUND/VALIDATION/PARSE; HTTP/4xx safe category; 5xx/unknown and unsafe category |
| `RequestEffectCatalogTests` | `Ghcp.CodecTests` | 12 | 35 catalog definitions exact order/fields; model-tag mapping; six strategy cells; unknown mapping undefined; catalog id count 1; catalog id count suffix; lossy dynamic preserved; deprecated dynamic preserved; ghcp-only chat/stream effects preserved and reference rename absent; invalid/long effect dropped; behavior list order with dynamic sorted; fixture oracle equality |
| `RequestCorrelationTests` | `Ghcp.CodecTests` | 8 | generated UUID/response id; caller preserved/internal distinct; same caller two requests distinct internal; empty caller behavior; caller sanitizer; account sanitizer; UUID format; independent per-request records |
| `DashboardQuotaCacheTests` | `Ghcp.CodecTests` | 10 | quota projection fields; TTL cache hit; force bypass; concurrent coalesce; distinct runtimes isolated; same-name replacement isolated; unavailable cached; stale prior value; timeout/stale; reset |
| `DashboardModelsProjectionTests` | `Ghcp.CodecTests` | 12 | billing normalization/long-context; malformed billing; image-only messages unavailable; bridge strategy; sparse metadata; upstream/effective separation; structured output gates; allowlisted capabilities/limits/vision/policy; `/models` bytes unchanged; `/models` v1 alias bytes; unknown fields tolerated; strategy mapping fixture |
| `DashboardBehaviorProjectionTests` | `Ghcp.CodecTests` | 8 | default routing/strategies/parameters/context/tools; configured fallbacks; overload fallbacks map; tool compatibility toggles; effects catalogue plus live counts; unapplied keys stay production defaults; strategy order; empty catalog state |
| `DashboardMonitorThresholdsTests` | `Ghcp.CodecTests` | 1 | committed count thresholds equal parsed oracle (15 rows) |
| `DashboardMonitorMutationPlanTests` | `Ghcp.CodecTests` | 1 | every planned mutation id unique, `caught`, red+green logs exist (early return only while plan file absent) |
| `DashboardMonitorProvenanceTests` | `Ghcp.CodecTests` | 1 | fixture trees claimed exactly once with matching sha256; probe manifests list goal+evidence, pinned commit/clean; generator closure imports ghc-proxy src; parser declares mdast/GFM inputs; then the three 0016a smoke names `pass` in smoke artifact (early return only while smoke artifact absent after every other assertion) |
| `RequestActivityRouteTests` | `Ghcp.HostTests` | 16 | successful JSON recorded; unmatched 404 sanitized; validation 400; upstream category; 5xx; timeout 504; stream active/complete; abort before headers; abort mid-stream; late abort vs failed; Responses terminal failed; Responses EOF/no terminal; Messages-via-Responses terminal; model trace/strategy/effects; failed fallback preserves source then successful fallback trace; non-pipeline resource/model recovery effects attributed |
| `RequestConsoleLogTests` | `Ghcp.HostTests` | 10 | 2xx debug only; 4xx warn; 5xx error; path+query and model trace format; sanitized caller/account; log reads completed record; LogRequests false suppresses log not store; dashboard excluded; routine recovery suppressed; non-routine recovery line sanitized/bounded |
| `CorsRouteTests` | `Ghcp.HostTests` | 9 | loopback origin grant/Vary/no credentials; foreign origin no ACAO served; null origin; public preflight 204 fallback/echo/max-age/Vary; foreign preflight 204 no ACAO; protected paths no CORS/preflight; dashboard OPTIONS not permissive; 421 unknown host no CORS; preflights leave no active record |
| `DashboardAccessGuardTests` | `Ghcp.HostTests` | 14 | non-loopback peer 403 body+headers; missing peer 403; foreign host 403; 0.0.0.0 host 403; loopback hosts accepted; cross-site Sec-Fetch-Site rejected; same-origin/none/absent accepted; foreign Origin rejected; matching Origin accepted; mutation non-JSON Content-Type 403; JSON with charset accepted; JSON-body routes require Content-Type; bodyless refresh/DELETE allowed without; base headers on success/403/404/409/500 |
| `DashboardMonitorRouteTests` | `Ghcp.HostTests` | 18 | overview envelope/fields; overview current/default/total accounts; overview no tokens/unsafe quota; quota statuses; activity+queue snapshot; requests snapshot capacity/order/totals; models current target/targets/models; models?target other/unknown 404; target picker routed/legacy; behavior projection; behavior live effect counts; refresh per-account statuses; refresh 409 when routing disabled/unavailable; refresh coalesces timeout/recovery; refresh runtime isolation/preserved catalog; dashboard excluded from activity/log; guard base headers on routes/errors; overview redaction of fixture tokens/prompts |

4. **Behavior checks behind the counts.**
   - Store/sanitizer/effect tests run pure with `FakeTimeProvider` (no sleeps), deterministic ring/order/summary,
     fixture oracle equality for the 35 definitions, mapping and sanitized endpoint/error rows, and exact JSON
     serialization order for snapshot/summary; no static mutable store state leaks between tests (new store per test).
   - Host route tests use `TestServer`/in-process mock; time comes from `FakeTimeProvider` where duration/refresh
     timeout matters; no test leaves loopback; responses are asserted byte-for-byte for headers/JSON envelope where the
     contract fixes bytes and field-by-field for dynamic timestamps/ids; redaction tests run both projection records
     and captured console stdout/stderr against fixture token/prompt strings.
   - CORS/guard tests assert headers on public/protected/dashboard paths, exact 403 body and all five base headers,
     guard precedence before body parsing/handler (mock request count unchanged), and absence of an active entry for
     preflights/dashboard calls.
   - Dashboard model/behavior/quota tests use the checked-in fixture cases (each row reads its named case and checks
     the exact expected JSON value/order); `/models` byte equality is asserted against a pre-change projection
     fixture; quota tests inject a fake loader and fake clock (TTL/force/coalesce/stale/unavailable/timeout/replacement).
   - `bench compare` S1 before/after uses the documented pre-parity rule (no regression; output stored under
     `docs/evidence/0016a-observability-dashboard-api/bench/`).
5. **Test quality (binding).** One mutation id per row below, **18 in total**, all `caught`; every mutation is one
   physical line under `src/` or `.harness/` (never docs/evidence), one mutation per run, restored before the green
   run. Proof tests are fully qualified display names (parameterized names include `(arg)` exactly); no row is
   `not run` (0 of 18). Numeric lines on new files are planned targets; `<id>.json` records the committed line.

   | Area | Proof tests (inputs) | Mutation each must catch |
   |---|---|---|
   | Request activity store | `Ghcp.CodecTests.RequestActivityStoreTests.DuplicateStartIsIgnored`; `Ghcp.HostTests.RequestActivityRouteTests.StreamRemainsActiveUntilStreamEnd`; `Ghcp.CodecTests.RequestActivityStoreTests.LateAbortDoesNotOverwriteFailed`; `Ghcp.CodecTests.RequestActivityStoreTests.RingHardCapExactly256NewestFirst` | **o01** `src/Ghcp/Features/RequestActivity/RequestActivityStore.cs:300` — force failed classification false in `Complete`; **o02** `src/Ghcp/Features/RequestActivity/RequestActivityStore.cs:142` — remove duplicate request-id guard in `Start`; **o03** `src/Ghcp/Features/RequestActivity/RequestActivityStore.cs:335` — complete stream-owned requests at header time; **o04** `src/Ghcp/Features/RequestActivity/RequestActivityStore.cs:315` — reclassify failed recent entry as aborted; **o05** `src/Ghcp/Features/RequestActivity/RequestActivityStore.cs:7` — `RecentRequestLimit = 257` |
   | Sanitizers and effects | `Ghcp.CodecTests.RequestActivitySanitizerTests.ErrorSummaryUnknownCollapsesToUnhandled`; `Ghcp.CodecTests.RequestActivitySanitizerTests.DynamicResponseEndpointsNormalized`; `Ghcp.CodecTests.RequestEffectCatalogTests.CatalogMatchesPinnedReferenceFixture`; `Ghcp.CodecTests.RequestEffectCatalogTests.LossyFieldIgnoredPreservedAsDynamicEffect` | **o06** `src/Ghcp/Features/RequestActivity/RequestErrorSanitizer.cs:70` — store raw summary instead of `Unhandled proxy error`; **o07** `src/Ghcp/Features/RequestActivity/RequestEndpointClassifier.cs:56` — retain dynamic response id instead of `:responseId`; **o08** `src/Ghcp/Features/RequestActivity/RequestEffectCatalog.cs:40` — drop `strategy.responses_chat_completions` definition; **o09** `src/Ghcp/Features/RequestActivity/RequestEffectNormalizer.cs:45` — drop `lossy_field_ignored:` dynamic effect |
   | Correlation, CORS and guard | `Ghcp.CodecTests.RequestCorrelationTests.CallerRequestIdPreservedAndInternalDistinct`; `Ghcp.HostTests.CorsRouteTests.ForeignOriginGetsNoGrant`; `Ghcp.HostTests.CorsRouteTests.ProtectedPathsGetNoCorsAndNoPreflight`; `Ghcp.HostTests.DashboardAccessGuardTests.ZeroAddressHostRejected`; `Ghcp.HostTests.DashboardAccessGuardTests.JsonBodyRouteRequiresJsonContentType` | **o10** `src/Ghcp/Features/RequestCorrelation/RequestCorrelationMiddleware.cs:40` — ignore caller header; **o11** `src/Ghcp/Features/LoopbackCors/LoopbackCorsPolicy.cs:24` — skip loopback origin check; **o12** `src/Ghcp/Features/LoopbackCors/LoopbackCorsPolicy.cs:43` — drop protected-path early return; **o13** `src/Ghcp/Features/DashboardAccessGuard/DashboardAccessGuardFilter.cs:80` — skip loopback hostname check; **o14** `src/Ghcp/Features/DashboardAccessGuard/DashboardAccessGuardFilter.cs:112` — skip JSON-body Content-Type requirement |
   | Terminal errors, logging and monitor projections | `Ghcp.HostTests.RequestActivityRouteTests.ResponsesTerminalFailureRecordedAsFailed`; `Ghcp.HostTests.RequestConsoleLogTests.SuccessLoggedOnlyAtDebug`; `Ghcp.HostTests.DashboardMonitorRouteTests.RefreshRunsEachAccountInItsRuntime`; `Ghcp.CodecTests.DashboardQuotaCacheTests.SameNameReplacementHasSeparateCache` | **o15** `src/Ghcp/Features/RequestActivity/RequestActivityRecorder.cs:95` — drop `response_failed` terminal error record; **o16** `src/Ghcp/Features/DashboardModels/DashboardMetadataRefresher.cs:106` — run refresh outside each account runtime bind; **o17** `src/Ghcp/Features/DashboardOverview/DashboardQuotaCache.cs:78` — key quota cache by account name instead of runtime identity; **o18** `src/Ghcp/Features/RequestConsoleLog/RequestConsoleLogWriter.cs:55` — log 2xx unconditionally |

   **How the table is judged.** `probes/parse-mutation-plan.ts` parses this table and the evidence mutation table
   with mdast + GFM and writes `probes/mutation-plan.json` as `[{area, entry, id, result}]`; `result` is derived
   from the evidence row (`red` plus both logs => `caught`; `not run` only with a stated reason), never copied from a
   hardcoded value. `DashboardMonitorMutationPlanTests` asserts every entry has an id, ids are unique, every result is
   `caught`, and both logs exist; it returns early only while `mutation-plan.json` is absent. Mutate production code
   only (never tests/fixtures); `not run` <= 10% (0 planned).
6. **Evidence (0002c/0002e layout).** `docs/evidence/0016a-observability-dashboard-api.md` plus its directory
   `docs/evidence/0016a-observability-dashboard-api/`; `evidence-guard` passes. No `evidence-clauses` receipt, no
   other goal's evidence tree edited (0013a/0013b frozen evidence untouched).
   - Mutations: `<id>.json` (`{schema:2, commit, command, mutation:{path,line,old,new}, restored:{path,line}}`) and
     `<id>.{red,green}.trx`; one mutation per run on committed SHAs that are ancestors of `HEAD`, line restored before
     green; evidence table `| Id | Mutation | Test | Red log | Green log | Result |` under `## Mutation proofs`; every
     row `red` (guard maps to `caught`).
   - Judging artifacts: `gate.json`, `smoke.json` with the three 0016a checks, `count-thresholds.json` + oracle,
     `filtered-counts-*` under `artifacts/counts/0016a/<project>/<rid>/`, base-red outputs under
     `artifacts/0016a/base/` (TRX exits 8 and `smoke.json`), `bench/` compare output, `mutations/`, `probes/` with
     manifests and extracted JSON.
   - **Merge.** Squash title `feat: Goal 0016a Observability, dashboard monitor API, CORS and correlation (#N)`;
     `Done` becomes the first word of `Status:` and of the `docs/design.md` goal-table cell for 0016a;
     `0016a-observability-dashboard-api` is appended to `.harness/evidence-frozen.txt`.
7. **Constraints that must hold.** No wire-visible change to any existing generative/resource/operator route except
   the added `x-request-id`, CORS/Vary headers and the new `/dashboard/api/*` routes; all 0009/0010a/0012 fixtures,
   smoke cases and frozen evidence stay unchanged; `/models` bytes unchanged; no new package, no new config key, no
   new guard implementation, no new CLI flag; no `OperatingSystem.Is*` outside `Platform/`; no new NuGet package; no
   `ui/`, pnpm or `tools/Ghcp.ContractExport` in this goal (0016b); no account mutations or account API routes
   (0016b); no M365 routes/target (0019b); no `disableAccountRouting`; files stay <=1,000 lines and no file crosses
   the 800-line ratchet (split new slices so `GenerativePipelineRunner` partials, `GhcpApplication` and handlers stay
   under limits). Stop and report before code if the pinned reference checkout is not clean at `ee0b3d56`, a fixture
   oracle cannot be regenerated, or a named behavior cannot be tested without leaving loopback.
8. **Size.** Honest estimate **11.0 h** (<= 12 h, no waiver; band 10-12 h). Component sum:

   | Work | Hours |
   |---|---|
   | A. `RequestActivity` store/effects/normalizer/sanitizers + `RequestCorrelation` pure slices and tests (54 Codec cases) | 2.0 |
   | B. Instrumentation (hosting middleware, runner/streams/fallback, non-pipeline resources/models recovery, console log/recovery summaries) + `RequestConsoleLog`/`RequestActivityRoute` Host cases (26 Host cases plus redaction checks) | 2.5 |
   | C. `LoopbackCors` + `DashboardAccessGuard`/base headers + 23 Host cases | 1.5 |
   | D. `DashboardQuotaCache`, catalog/usage field extensions, account snapshot/accessor, `DashboardOverview`/`Requests`/`Models`/`Behavior`/refresh projections, STJ contexts + 35 Codec + 18 Host cases | 3.5 |
   | E. Fixture/probe generators and manifests, 3 evidence tests, 18 mutation logs, 3 smoke checks (`SmokeObservability.fs`), `ci.yml` step, timeout/list pins, design docs, gate/AOT/bench compare | 1.5 |
   | **Total** | **11.0** |

   Combined former-0016 cost if unsplit is **~21.5 h** (band 20-26 h: 0016a 11.0 h + 0016b 10.5 h): over the 12 h
   ceiling as one contract, but the split at the observability/monitor vs account-mutation seam gives two contracts
   both <= 12 h with no dead code, no temporary pending route/pin, no duplicated evidence root and no thinned rows
   (the only shared code is the read snapshot/accessor and quota cache introduced here and consumed by 0016b). No
   owner waiver is therefore requested; both goals are `Ready` in order (0016a first).

## Design-doc edits the implementation PR makes (same PR)

- **`docs/design.md`**: goal-table row for 0016a becomes `Done` (first word) at merge; the activation split rows for
  0016a/0016b and the 0017 prerequisite (0016a, 0016b) / 0022 prerequisite (0016a) are already in the activation PR;
  append `0016a-observability-dashboard-api` to `.harness/evidence-frozen.txt` only in the merging PR.
- **`docs/design/security.md`**: record the request activity metadata allowlist (no raw URL/query/headers/tokens/
  prompts/bodies; 256 ring), console log sanitization/levels, `x-request-id` preserve/generate, loopback CORS and
  the dashboard access guard/base-headers enforcement for the monitor routes; reference 0016a.
- **`docs/design/parity-matrix.md`**: tag monitor/CORS/correlation/observability rows `0016a`; keep account API row
  `0016b`; note `lossy-counted` and `diagnostic-headers` interaction with `x-request-id` (new response header for all
  routed responses, including 404/405/guard 403; 421 unchanged); no new behavior delta id (no upstream/client bytes
  change; record `RequestActivity` additions under existing rows).
- **`docs/design/canonical-ir.md`**: change `Goal 0016` references at `:417` and `:511` to `Goal 0016a`; tier path
  recorded from `WireSelection`; terminal observer records feed `RequestActivity` in 0016a.
- **`docs/design/slice-map.md` + `.harness/slice-dependencies.txt`**: materialize the 0016a slices and rows of
  section E; `Hosting` wires the new middleware/handlers and `AccountRegistryAccessor`; `Dashboard*` snapshot rule is
  narrowed to read-only projections + `GetSnapshot`; no `DashboardAccounts`/`DashboardShell` in 0016a.
- **`docs/design/harness-and-ci.md`**: note the 0016a capture step and `SmokeObservability.fs`; `ui-contract` stays
  0016b's; no new guard.
- **`docs/design/performance.md`**: line `:16`/`:19`/`:64` reference the observability half as `0016a` (headline
  parity still waits for both queue and observability; no benchmark work in this goal).

## Section H pins (every existing test/file this implementation edits, and why)

1. **Existing 0013b/0013a/0009/0010a/0012 frozen artifacts stay untouched:** no edits to 0013a/0013b goal files,
   evidence trees, `docs/evidence/0013b-account-registry-ghe/mutations/*`, `count-thresholds.json`, or other goals'
   evidence; 0013a/0013b are frozen Done goals. 0009/0010a fixtures, 0012 oracle, and their mutation logs stay
   unchanged.
2. **`src/Ghcp/Hosting/GhcpApplication.cs`** (`:31-235`): register `RequestActivityStore`, `RequestActivityAccessor`,
   `RequestCorrelationAccessor`, `DashboardQuotaCache`, `DashboardBehaviorInput`, monitor handlers, `AccountRegistryAccessor`,
   logger/console writers, metadata identity delegate; install correlation/activity/CORS middleware in the exact
   order after hostname selection; keep `routed`/`legacy` startup behavior and existing shutdown behavior; add
   `GhcpRuntimeOptions.LogRequests` default true.
3. **`src/Ghcp/Hosting/GhcpEndpointMap.cs`**: call the new monitor endpoint mappings; each HTTP slice in the map must
   have `<Slice>Endpoint.cs` (NamingGuard R6), including `DashboardOverviewEndpoint`, `DashboardRequestsEndpoint`,
   `DashboardModelsEndpoint`, `DashboardBehaviorEndpoint`.
4. **`src/Ghcp/Features/StartCommand/StartCommand.cs`**: attach the migrated `AccountRegistry` to the hosting
   `AccountRegistryAccessor` before `app.StartAsync` (reusing the existing `migratedRegistry` path); routed start
   attach its registry after `GhcpApplication.CreateAsync` builds runtimes/table (or pass startup account-management
   inputs to `CreateAsync`); no CLI flag/config key change; existing `AccountMigrationStartTests` and `GheCommandTests`
   stay green.
5. **`src/Ghcp/Features/AccountRegistry/AccountRegistry.cs`**: add `GetSnapshot()`/snapshot types only (no mutation
   methods, queue, publish/republish or credential ops; 0016b). Existing `AccountManagementMutationTests` (9) and
   `LegacyAccountMigrationTests` (6) behavior/names stay green; no ctor change required for 0016a (optional accessor
   reads existing routing/runtimes).
6. **`src/Ghcp/Features/GenerativePipeline/GenerativePipelineRunner.cs` + `.Streams.cs` + `.Fallback.cs` +
   `PatchOutcome.cs`**: wire activity recording/effects/normalization/abort/stream ownership/terminal summaries; keep
   every existing partial under the 800-line ratchet (new instrumentation in a new partial file if needed);
   existing 0009/0010a/0012/0008/0013a tests stay green.
7. **`src/Ghcp/Features/ResponsesResources/ResponsesResourcesHandler.cs`, `ModelsList/ModelsListHandler.cs`,
   `ModelCatalog/ModelCatalog.cs`**: add recovery/effect collection without breaking existing method signatures used by
   startup/tests (optional/default parameters); existing `ResponsesResourcesTests`, `ResponsesResourcesEdgeTests`,
   `OperatorRoutesTests`, `ModelCatalogTests` stay green.
8. **`src/Ghcp/Features/ModelCatalog/CopilotModel*.cs` + `CopilotModelsJsonContext.cs`** (`CopilotModel.cs`,
   `CopilotModelCapabilities.cs`, `CopilotModelLimits.cs`, plus new `CopilotModelVisionLimits.cs`,
   `CopilotModelPolicy.cs`, `CopilotModelBilling.cs`, `CopilotModelTokenPrices.cs`, `CopilotModelTokenPriceTier.cs`):
   extend deserialization for dashboard fields; `/models` public projection and `ModelsListProjectionTests` stay
   byte-identical; existing `CatalogInvalidStringTests`/`CatalogNullEntryTests` stay green (new fields are tolerant
   raw/optional and never fail a valid catalog).
9. **`src/Ghcp/Features/UsageStatus/CopilotUsage.cs`, `CopilotQuota.cs`**: add optional `Unlimited`/`OveragePermitted`
   fields (init/optional, existing constructors still compile) and parse them; existing `CheckUsageReportTests` and
   `CheckUsageCommandTests` stay green with counts unchanged; `CopilotUsageClient` gains a reusable quota fetch
   method for `DashboardQuotaCache` (existing `/usage` relay behavior unchanged).
10. **`src/Ghcp/Features/CopilotTokenExchange/CopilotBearerSource.cs`**: add read-only status properties
   (`ExpiresAt`, `LastRefreshAt`, `LastRefreshSucceeded`) set from the existing lease/refresh paths; no token output,
    no refresh-schedule change; existing `CopilotToken*Tests` stay green.
11. **`src/Ghcp/Features/AccountRouting/AccountRuntime.cs`**: add `AccountType`, `GitHubLogin`, `GitHubValidatedAt`
    init/set properties (no required-member break for existing test fixtures; default nullable/string) and populate in
    `RoutedAccountStartup`/`BuildLegacy`; existing `AccountRoutingRouteTests`/`MultiAccountIsolationTests`/
    `AccountHostnameRoutingTests`/`AccountRoutingRuntimeTableTests` stay green.
12. **`src/Ghcp/Kernel/LoopbackPeer/LoopbackPeer.cs`**: add pure `IsLoopbackHostname`/`IsLoopbackAddress` helpers; no
    OS checks; existing `LoopbackPeerTests` stay green (extend only if new helper rows are placed there; otherwise new
    guard Host tests cover it). No `OperatingSystem.Is*` outside `Platform/`.
13. **`tests/Ghcp.CodecTests/CodecTestTimeoutPolicyTests.cs:19-46`**: add `typeof` entries for
    `RequestActivityStoreTests`, `RequestActivitySanitizerTests`, `RequestEffectCatalogTests`,
    `RequestCorrelationTests`, `DashboardQuotaCacheTests`, `DashboardModelsProjectionTests`,
    `DashboardBehaviorProjectionTests`, `DashboardMonitorThresholdsTests`, `DashboardMonitorMutationPlanTests`,
    `DashboardMonitorProvenanceTests`; all new tests carry `[Timeout(10_000)]` (or class `[Timeout(10_000)]`).
14. **`tests/Ghcp.HostTests/HostTestTimeoutPolicyTests.cs:19-47`**: add `RequestActivityRouteTests`,
    `RequestConsoleLogTests`, `CorsRouteTests`, `DashboardAccessGuardTests`, `DashboardMonitorRouteTests` to
    `OtherChangedTests` (finite timeout; mock/TestServer tests may inject a fake time provider explicitly, no
    `NewRouteTests` time-provider rule unless they exercise recovery routes).
15. **`tests/Ghcp.HostTests/HostFixture.cs`**: add optional `logRequests`/`verbose`/diagnostic writer parameters
    (defaults keep every existing caller unchanged) for console-log and redaction tests; no behavior change for
    existing tests.
16. **`.harness/NamingGuard.fs`**: no edit needed if fixture roots are `Fixtures/RequestActivity`,
    `Fixtures/DashboardModels`, `Fixtures/DashboardBehavior`, `Fixtures/DashboardOverview` (all mirror new slices);
    if any cross-slice fixture root is added, add it to `crossSliceFixtures` (`:245-253`) with the reason. Existing
    R1-R7 rules unchanged.
17. **`.harness/Smoke.fs:685-691`, `.harness/All.fsx` (after `SmokeAccountRegistry.fs`),
    `.harness/Ghcp.Harness.fsproj` (same order):** add `SmokeObservability.fs` and one call; no change to existing
    smoke cases or `docs/evidence/0007a-canonical-ir-chat-translation/smoke-expected.json` (no new
    `smoke-expected.json` for 0016a).
18. **`.github/workflows/ci.yml:199-202`:** add one capture step after 0013b as specified in R-COUNTS; workflow SHA
    pins, telemetry and matrix unchanged.
19. **`.harness/Cli.fs`/`Gate.fs`/`HarnessCompile`:** no new command/check; `gate --group build`/`guards`/`tests`
    unchanged except the new tests/smoke/modules.
20. **`docs/design/*` and `docs/design.md`**: implementation PR edits listed above; activation PR only adds split
    rows/prerequisite links and goal tags; no edit to frozen goals 0013a/0013b or other Done goals.

## Change log

- **Activation r1 (2026-12-27, contract lane, base `039b0e2f`).** Split former 0016 into `0016a` (this file) and
  `0016b`; wrote the full Ready contract with verified 039b0e2f surface (no dashboard route/observability slices;
  `AccountRegistry` only bootstrap; `CopilotModel`/`CopilotUsage` missing monitor fields; `GhcpApplication` no registry),
  reference map pinned to `ee0b3d56`, exact 156-case row enumeration (89 Codec + 67 Host), 18 mutation ids
  (`o01`-`o18`), base-red plan (new class filters exit 8, smoke names), Section H pins, design-doc edits and 11.0 h
  honest size table; combined 0016 series 21.5 h with no waiver. Replaces the Provisional stub's unsplit scope.
