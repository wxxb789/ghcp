# 0016a - Observability, correlation, CORS and dashboard monitor API

Status: Done (PR #48, 2026-12-27)

Prerequisite: **0013a merged** (`66f342b1`, PR #38) and **0013b merged** (`039b0e2f`, PR #41); plus 0012
(`28eb2963`, PR #22), 0009 (`fa372972`, PR #34), 0010a (`2de43cb9`, PR #39), 0003 and 0004. This goal is the first
of three contracts split from former 0016; [0016b](0016b-dashboard-account-api-contract.md) (account API/mutations)
and [0016c](0016c-dashboard-refresh-contract.md) (metadata refresh + contract export) depend on this goal.

**Split and ordering.** Split the former 0016 (2026-12-27, no waiver; r1 review 2026-12-27) at the clean seams
between request observability/monitor reads, account management, and refresh/contract export. 0016a owns:
`RequestActivity`, `RequestCorrelation`, `RequestConsoleLog`, `LoopbackCors`, `DashboardAccessGuard` (peer/hostname/
fetch-metadata/Origin guard + base headers; 0016b adds the mutation Content-Type rule), the shared envelope/error
DTOs in `Kernel/DashboardWire/`, `DashboardQuotaCache`, `DashboardOverview`, `DashboardRequests`, `DashboardModels`
(projection only), `DashboardBehavior` and the monitor GET routes
(`GET /dashboard/api/{overview,requests,models,behavior}`), plus the read side of the account snapshot
(`AccountRegistry.GetSnapshot()` and the Hosting accessor; routed-start registry construction/attachment), and the
catalog/usage/bearer/runtime fields the monitor projections read. 0016b owns: the moved `AccountRegistry`
add/remove/default mutations, `GitHubTokenStore` create-only/remove-account operations, dashboard
`POST .../accounts/bootstrap` reachable 409 + Codec guard rows, the mutation serialization queue, in-journal
publish/republish (`d01`), device-auth add-account session orchestration, the account API routes
(`GET/POST /dashboard/api/accounts`, `POST .../accounts/bootstrap`, `GET .../account-auth/:id`,
`POST .../accounts/default`, `DELETE .../accounts/:name`), the mutation half of the dashboard content-type guard, and
the deferred 0013a mutation-behavior verifications. 0016c owns `POST /dashboard/api/refresh`
(`DashboardMetadataRefresher`, identity/model delegates), `DashboardContract`, `tools/Ghcp.ContractExport`,
`ui-contract` and `contract/dashboard/*.schema.json`. Ordering: **0016a -> 0016b -> 0016c**; 0016a has no dependency
on 0016b/0016c and is mergeable alone (monitor API usable with curl; no `ui/` or pnpm). All three contracts are
<= 12 h with no dead code, no temporary pin and no thinned rows (see Size); no owner waiver is required. Case split
(new, exact): 0016a **89 Codec + 62 Host = 151**; 0016b **53 Codec + 27 Host = 80**; 0016c **21 Codec + 4 Host =
25**; series **163 Codec + 93 Host = 256**, 33 mutations, 6 smoke checks.

**Pinned reference.** ghc-proxy at `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` (clean checkout at
`Q:/.tools/temp/ghc-proxy-ee0b3d56`, verified 2026-12-26). Every rule, message and threshold below cites that commit.

## Why

Every request must be observable as bounded metadata (never tokens, prompts or bodies), the console must show the
same access/recovery lines ghc-proxy shows, public routes must answer loopback-only CORS, `x-request-id` must correlate
requests, `/dashboard*` must enforce the loopback/Origin/Sec-Fetch-Site guard with base headers and the
ghcp-only request tier `path` record, and the dashboard's monitor API (`overview`, `requests`, `models`, `behavior`)
must exist so the UI (0017), the account/refresh halves (0016b/0016c) and contract export (0016c) can build on it. On
`main` `039b0e2f` none of these surfaces exists: `AccountRegistry` is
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
- **Correlation/CORS/guard absent.** `GhcpApplication.CreateAsync` (`:41`) installs hostname selection first
  (`GhcpApplication.cs:225-226`), then the drain/non-canonical-path middleware (`:227-248`), then `GhcpEndpointMap.Map`
  (`:249`). There is no `x-request-id` read/write, no `Vary`/CORS headers, no `/dashboard*` route or guard, and the
  `LoopbackPeer` kernel only exposes `IsLoopback(IPAddress?)` (`Kernel/LoopbackPeer/LoopbackPeer.cs:9-28`);
  `LoopbackPeerGuardFilter` only guards `/token` and `/usage` (`LoopbackPeerGuardFilter.cs:12-26`). `GhcpRuntimeOptions`
  (`GhcpRuntimeOptions.cs:1-104`) has no `Dashboard` switch; `ConsoleOut`/`ConsoleError`/`Verbose` exist for logging
  (the console log reuses them; no new option is added).
- **Account snapshot absent.** `AccountRegistry` (`AccountRegistry.cs:16-281`) is constructed only by
  `LegacyAccountMigration.BootstrapAsync` (`LegacyAccountMigration.cs:129-141`) inside `StartCommand` after
  `GhcpApplication.CreateAsync` returns (`StartCommand.cs:489-531`); it has `GetRoutingSummary()` (`AccountRegistry.cs:65-66`)
  and `Compile` but no `GetSnapshot()`. `GhcpApplication` registers `AccountRuntimeTable` and `AccountRuntimeAccessor`
  (`GhcpApplication.cs:79-80`), not an `AccountRegistry`; a legacy process with no migration has no registry and
  must keep serving on its single runtime with an unattached accessor (no registry/table fallback).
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
  `callerRequestId` from raw `x-request-id`, `responseRequestId = callerRequestId ?? requestId`; present-but-empty
  header gives `callerRequestId` omitted and `responseRequestId` empty string); `:88-229` recovery event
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
  `:142-168,376-410` dashboard access guard (live peer loopback, loopback host incl. rejecting `0.0.0.0`,
  `Sec-Fetch-Site` case-insensitive trim in {same-origin, none, absent}, `Origin` equal request origin; the
  `:66-81` mutation Content-Type rule is 0016b's); `:416-426` 403 body
  `{"error":{"message":"Dashboard access is restricted to the local machine.","type":"invalid_request_error"}}`
  with base headers; `:457-483` `apiError`/`apiResponse` envelope (`schemaVersion:1`, `generatedAt`,
  `error:{message,type:"invalid_request_error"}`).
- `routes/dashboard/handler.ts:22-24` quota TTL 60 s/timeout 5 s; `:43-124` `DashboardQuotaCache` keyed by runtime
  `WeakMap` (cached/in-flight), force refresh, stale/unavailable on failure, timeout; `:128-150` account projection
  fields; `:152-189` model catalog projection/target views; `:191-239` behavior projection; `:241-274` overview
  projection/activity/upstream queue snapshot; `:276-319` account health (github/copilot/quota); `:321-323`
  requests snapshot; `:325-372,374-424,426-464` model projection/billing/capability; `:466-493` quota projection/toIso.
- `routes/dashboard/contract.ts:1-350` — wire contract shapes for `DashboardEnvelope`, `DashboardErrorBody`,
  `DashboardQuota*`, `DashboardGithubHealth`, `DashboardCopilotHealth`, `UpstreamQueueSnapshot`, `OverviewResponse`,
  `DashboardModel*`, `ModelsResponse`, `BehaviorResponse`, `ObservedRequest`, `RequestsResponse`,
  `AccountRoutingSummary`, `DashboardAccount`, `AccountsResponse`, `AccountAuthenticationSession`,
  `MetadataRefreshResponse`, request bodies (0016a implements the monitor response subset; 0016b/0016c complete it
  and 0016c exports all schemas).
- `src/server.ts:254-328` — request observation lifecycle: `onRequest` ignores `OPTIONS` and dashboard paths, starts
  activity with account name; second `onRequest` records target-gate refusals; CORS hook; `x-request-id` response
  header; requested model from POST body; `onAfterResponse` completion; `onError` sanitized error; preflights leave no
  active entry. `src/deliver/index.ts:12-65` stream ownership/finalizer.
- `src/pipeline/runner.ts:279-372` model mapping/strategy/effect buffering and abort marking;
  `src/clients/upstream-queue-recovery.ts:364-387` recovery effect mapping; `src/transform/responses-upstream.ts:40-87`
  Responses effects and terminal failure/EOF summaries; `src/routes/messages/strategy-registry.ts:101-125` messages
  effects; `src/routes/chat-completions/handler.ts:46-53` chat default/rename effects;
  `tests/dashboard-store.test.ts`, `tests/dashboard-introspection.test.ts`, `tests/dashboard-runtime.test.ts`,
  `tests/dashboard-recovery-correlation.test.ts`, `tests/server-security.test.ts`, `tests/reliability.test.ts` are
  the reference behavior rows.

**Repo map pinned on `039b0e2f`:**

- `src/Ghcp/Hosting/GhcpApplication.cs:41-249` (CreateAsync `:41`, DI registrations `:79-116`, routed/legacy startup
  `:183-210`, hostname selection `:225-226`, drain/non-canonical `:227-248`, endpoint map `:249`);
  `src/Ghcp/Hosting/GhcpEndpointMap.cs:10-23`;
  `src/Ghcp/Hosting/UnknownRouteEndpoint.cs:10-43`; `src/Ghcp/Hosting/ShutdownDrainTracker.cs`.
- `src/Ghcp/Features/GenerativePipeline/GenerativePipelineRunner.cs:127-256` (`ExecuteWithLeaseAsync`),
  `:341-447` (`Prepare`), `:612-639` (upstream response diagnostic copy), `:649-680`
  (`GenerationRequest`/`GenerationPlan`/`PipelineActiveRuntime`);
  `GenerativePipelineRunner.Streams.cs:22-492`; `GenerativePipelineRunner.Fallback.cs:18-107`;
  `PatchOutcome.cs:5-13`; `ResponsesChatBridgeRequest.cs:47-68`.
  `src/Ghcp/Features/UpstreamDispatch/UpstreamFailureException.cs:131-146` (`CaptureDiagnostics`).
- `src/Ghcp/Features/CopilotResponsesWire/ResponsesTerminalObserver.cs:11-83`;
  `src/Ghcp/Kernel/Wire/PatchTerminal.cs:1-8`; `src/Ghcp/Features/UpstreamRecovery/UpstreamRecoveryRecord.cs:1-60`;
  `src/Ghcp/Features/UpstreamDispatch/UpstreamDispatcher.cs:48-49,208,528,539,547`;
  `src/Ghcp/Features/UpstreamAdmission/UpstreamAdmissionQueue.cs:185-207` (`Snapshot`), `:437-448` (observer);
  `src/Ghcp/Features/UpstreamAdmission/UpstreamAdmissionSnapshot.cs:1-9`.
- `src/Ghcp/Features/AccountRouting/AccountRuntime.cs:11-49`; `AccountRuntimeTable.cs:9-100`;
  `AccountRuntimeAccessor.cs:10-51`; `AccountRoutingSelectionMiddleware.cs:15-75`; `WhatwgHostname.cs`.
- `src/Ghcp/Features/AccountRegistry/AccountRegistry.cs:16-281`, `AccountRoutingSummary.cs:4`,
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
    `ObservedRequestPath` (`forward-raw` | `passthrough-patched` | `translated`), `RequestActivitySummary`,
    `RequestActivityStoreOptions` (capacity default 256; tests may not exceed 256). `ObservedRequest` gains the
    **ghcp-only** optional `path` field (`ObservedRequestPath?`, JSON name `path`, omitted when absent); on generative
    requests `GenerativePipeline` maps the `WireSelection`/`PassthroughDecision` tier to `ObservedRequestPath` before
    calling the recorder (`RequestActivity` itself has no `WireSelection` dependency); non-generative endpoints omit
    it. This is an
    intentional dashboard-only delta (`request-activity-tier-path`, Bytes `none`), documented in parity-matrix.md and
    included in the 0016c `requests` schema snapshot.
  - `RequestActivityAccessor` + `RequestActivityRecorder` (request-scoped store/request-id binding; Hosting sets the
    accessor per request, avoids global static state; recorder helpers used by the runner/handlers). Final names.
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
      Dynamic IDs are additionally capped per store lifetime at 256 distinct keys (`RequestActivityStore.MaxDynamicEffectIds`);
      every further new dynamic ID collapses into the fixed bucket `lossy_dynamic_effects_capped` (valid grammar,
      `lossy_*` prefix), which is excluded from the cap count and preserves occurrence counts. The store revalidates
      the same grammar before recording as defense in depth.
    - reference `chat.max_tokens_defaulted` maps to ghcp `chat.max_completion_tokens_defaulted` (ghcp always writes
      `max_completion_tokens`, decision 16); reference `chat.max_tokens_renamed` is never emitted (ghcp's
      `deprecated_field_upgraded:max_tokens` covers the inbound upgrade). `model.config_rewrite` and
      `model.compact_route` stay in the catalog with zero counts until 0011a supplies their producer (the
      `ModelResolutionResult.Steps` -> `ObservedModelTransform` projection; conditional on 0016a merge, 0011a
      H27); `model.auto_correct` is emitted for normalized/dash-dot model resolution, `model.family_fallback`
      for the `MODEL_RESOLVE` family step on every scope after 0011a, `model.overload_fallback` for the one-hop
      overload fallback (0011c consumes `PatchOutcome.ModelTrace` rather than appending a second step, H22);
      `strategy.*` is emitted for the six
      currently served client/wire cells (Chat->Chat `strategy.chat_completions`; Messages native
      `strategy.native_messages`, Messages->Responses `strategy.responses_translation`, Messages->Chat
      `strategy.chat_fallback`; Responses passthrough `strategy.responses_passthrough`, Responses bridge
      `strategy.responses_chat_completions`). 0010b's not-yet-merged cells are out of scope; if 0010b lands first the
      mapping adds no new reference ID and emits the closest existing strategy ID only where the reference table has
      one (contract update required otherwise).
    - `Behavior.effects` = the 35 catalogue entries in reference order (each with live total count) followed by every
      observed dynamic ID sorted with `StringComparer.Ordinal`, category `"Compatibility"`, label equal to the id, and
      live count; capped dynamic IDs appear as the fixed overflow bucket. `Requests.effectCounts` is the raw
      `Record<string, number>` of all normalized IDs (catalogue and capped dynamic IDs, including the overflow
      bucket), sorted by key at serialization.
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
  `ResponseRequestId`), `RequestCorrelationAccessor`, `RequestCorrelationMiddleware`. Read the raw `x-request-id`
  header value unchanged (no trim; absent -> null; present empty -> empty string). Store `CallerRequestId` only when
  the header value is non-empty; `ResponseRequestId` is the header value when present (including present-empty) else
  a freshly generated UUID v4; response header `x-request-id` = `ResponseRequestId`. Two requests with the same
  caller id get distinct internal ids. **Precedence (binding, Option A):** the correlation id wins on every routed
  response after hostname selection — dashboard guard 403, 404/405 fallback, local 500 and upstream errors —
  including over any upstream diagnostic `x-request-id`; upstream diagnostic copying in
  `GenerativePipelineRunner`/`UpstreamFailureException`/`ResponsesResourcesHandler` (`IsDiagnosticHeader`) excludes
  `x-request-id` so the upstream value never reaches the client, and `RequestCorrelationMiddleware` writes
  `ResponseRequestId` in `OnStarting` so the correlation id wins before headers flush even if a handler writes one.
  Reference behavior agrees: Elysia `mergeHeaders` keeps returned Response headers over `set.headers`
  and `HTTPError` carries only `retry-after`, so ghc-proxy's own correlation id wins on upstream errors; there is
  no dated probe showing ghc-proxy emits an upstream `x-request-id` on these routes. The 421 hostname refusal keeps
  its reference headers only (no `x-request-id`). `docs/design/parity-matrix.md` `diagnostic-headers` records this
  precedence; Section H pins existing test-expectation updates only (fixture bytes untouched). Caller id/account
  name log sanitizers exact
  reference (`_` replacement, max 128/64).
- **`RequestConsoleLog`**: `RequestConsoleLogWriter` + `RecoveryEventLog` (final names). Access line exact
  reference format `<- METHOD path status duration [ model=orig -[TAG]-> next ] [ account=..] rid=<first8>
  [callerRid=..]`; `path` = pathname + query for parseable URLs else raw; model mapping from the completed
  `ObservedRequest` (same record as dashboard); level: >=500 error, >=400 warn, else debug; `shouldLogRequest` =
  `status >= 400 || options.Verbose` (existing `--verbose` flag maps reference debug level; no new option is added).
  Hosting reads the existing `GhcpRuntimeOptions.ConsoleOut`/`ConsoleError`/`Verbose` values and passes the two
  `TextWriter`s and the `Verbose` bool to `RequestConsoleLogWriter` (no `RequestConsoleLog -> GhcpConfiguration`
  dependency); debug access lines go to the passed stdout writer, warn/error access lines and recovery summaries go
  to the passed stderr writer. A null writer suppresses that stream's output while the activity store still records
  every request; tests capture both writers or pass null. Recovery summaries: structured line
  `Upstream <rate limit|overload|recovery> <decision/event> account=.. status=.. model=.. scope=.. retry=.. connection=..
  wait=.. source=.. queueWait=.. slots=.. queue=.. budget=.. rid=<first8>`; routine events (cooldown, grant with
  queueWait 0, retry with status and decision retry) are suppressed at default logger; caller/account sanitized;
  recovery summary source is the structured recovery event, never console parsing. No tokens/prompts/bodies in any
  line (security.md; `secret-log-guard` + redaction test).
- **`LoopbackCors`**: `LoopbackCorsPolicy` pure policy (`IsProtectedPath`, `AllowedOrigin`) + `LoopbackCorsMiddleware`
  installed after hostname selection and before route/guard; protected paths normalized one trailing slash
  (`/dashboard`, `/dashboard/*`, `/token`, `/usage`) receive no CORS header and no preflight response; public
  origin-form routes (path starts with `/`; empty/non-origin-form targets such as asterisk-form `OPTIONS *` fall
  through to routing and its 404 `not_found_error`) always add `Vary: Origin`, add `Access-Control-Allow-Origin:
  <origin>` only when origin parses and its hostname is
  loopback (`localhost`, `*.localhost`, loopback IP literal; `0.0.0.0` excluded; `null` rejected), never
  `Access-Control-Allow-Credentials`; `OPTIONS` public route answers 204 with exact fallback/echo headers and
  `Access-Control-Max-Age: 600`; foreign/no origin answers 204 without ACAO; preflights never enter the activity store
  or console log; 421 hostname refusal happens before CORS (no ACAO on 421).
- **`Kernel/DashboardWire`** (shared across slices; AGENTS: cross-slice exchange types live in Kernel):
  `DashboardEnvelope` (`schemaVersion:1`, `generatedAt`), `DashboardErrorBody` (`error:{message,type}`),
  `DashboardApiErrorBody` (`{"error":{"message":"Dashboard access is restricted to the local machine.","type":
  "invalid_request_error"}}` constant shape), `DashboardJsonSerializerContext` (STJ source generation for these DTOs
  plus shared response containers). No slice dependency row is needed for Kernel types.
- **`DashboardAccessGuard`**: `DashboardAccessGuardFilter`/middleware + `DashboardBaseHeaders` + `DashboardErrorResponses`
  (response helper returning the 403 exact body from `Kernel/DashboardWire` with the five base headers; shared by
  monitor routes here, account routes in 0016b and refresh in 0016c via explicit slice edges). Applies to every
  registered `/dashboard/api/*` route and any dashboard route 0017 adds; unmapped paths are plain 404s (guard runs
  on the route plugin, not globally). Exact rules from `route.ts:376-410`: live peer must be loopback (ghcp resolves
  `HttpContext.Connection.RemoteIpAddress`; null is non-loopback -> 403); request hostname after WHATWG canonicalization
  must be loopback (`localhost`, `*.localhost`, loopback IPv4/IPv6 literal; `0.0.0.0` rejected) else 403; present
  `Sec-Fetch-Site` trimmed/case-insensitive must be `same-origin` or `none` else 403; present `Origin` must equal the
  request's scheme+authority origin else 403. **0016a implements only these method-independent checks** (0016a maps
  GET monitor routes only); 0016b adds the mutation Content-Type rule (present non-JSON on any
  `POST`/`PUT`/`PATCH`/`DELETE` -> 403; JSON-body routes require JSON; bodyless DELETE allowed) for its account
  routes, and 0016c reuses it for bodyless refresh. Rejections use the 403 exact body from `Kernel/DashboardWire`,
  Content-Type `application/json`, and the five base headers. Every
  dashboard response (success/error/guard rejection) carries `Cache-Control: no-store`,
  `Cross-Origin-Resource-Policy: same-origin`, `Referrer-Policy: no-referrer`, `X-Content-Type-Options: nosniff`,
  `X-Frame-Options: DENY`. Guard runs before route handler/body parsing; dashboard API routes are excluded from the
  activity ring and console log (reference `classifyObservedEndpoint` returns undefined). No `/dashboard` HTML or
  assets are mapped here (0017).
- **`DashboardOverview`**: `DashboardQuotaCache` (per-runtime identity cache/in-flight using
  `ConditionalWeakTable<AccountRuntime, ...>`; TTL 60 s, timeout 5 s, force refresh, coalescing, cached failure,
  stale on failure with prior value, runtime replacement isolation; uses injected quota loader
  delegate/`CopilotUsageClient`, `TimeProvider`, no `Date.Now`), `DashboardQuotaCacheEntry`,
  `DashboardQuotaProjection`, `DashboardAccountHealth`,
  `DashboardGithubHealth`, `DashboardCopilotHealth`, `DashboardOverviewResponse`/`DashboardOverviewEnvelope`,
  `DashboardOverviewHandler`. Projection exact reference: `status` = `ok` when copilot healthy (`token configured`,
  catalog loaded, not expired, last refresh succeeded != false) else `degraded`; `version` `GhcpVersion.Informational`;
  `startedAt` process start ISO (from hosting startup time, injectable `TimeProvider`), `uptimeMs` >=0 from
  `TimeProvider`; `auth.upstream` `"github"`, `identity` = runtime GitHub login when known (nullable), `github`
  `{status: ok|unknown|missing, login?, lastValidatedAt?, accountType}` (missing when no GitHub token; unknown when
  token present but no validation timestamp; ok after validation), `copilot` `{status: ok|degraded|missing,
  modelsLoaded, expiresAt?, lastRefreshAt?, lastRefreshSucceeded?}`, `accounts {currentAccount, defaultAccount,
  totalAccounts}` from the live runtime + attached registry snapshot, or for legacy unmanaged (detached accessor)
  `currentAccount = defaultAccount = live runtime.Name`, `totalAccounts = 1`; `quota` cache projection; `activity` summary
  (`activeRequests`, `recentRequests`, started/completed/failed/aborted) + selected runtime queue `Snapshot()`
  (`active`, `concurrency`, `pending`, `maxPending`, `accountCooldown`, `modelCooldowns`). Never exposes token values,
  raw errors, prompts or bodies. Account health fields require adding read-only status to `CopilotBearerSource`
  (`ExpiresAt`, `LastRefreshAt`, `LastRefreshSucceeded`) and `AccountRuntime` (`AccountType`, `GitHubLogin`,
  `GitHubValidatedAt`); `DashboardOverview` reads bearer status through `runtime.Bearer as CopilotBearerSource`
  (null -> omitted/false; `IUpstreamBearerSource` and test doubles stay unchanged) and reads the runtime queue
  snapshot (`UpstreamAdmissionQueue.Snapshot()`; explicit `DashboardOverview -> UpstreamAdmission` and
  `DashboardOverview -> CopilotTokenExchange` edges). Legacy start sets login/validation from the resolved origin
  when available, routed startup leaves them unset until 0016c's identity-refresh delegate validates `/user`.
- **`DashboardRequests`**: `DashboardRequestsHandler` + response contracts (`RequestsResponse` with envelope,
  `capacity: 256`, `active`, `recent`, `totals`, `effectCounts`; each `ObservedRequest` includes the ghcp-only
  optional `path` field); reads `RequestActivityStore.Snapshot()`; excludes dashboard paths; no query/body/headers;
  serialization order exact contract fixtures.
- **`DashboardModels`**: `DashboardModelsHandler`, `DashboardModelCatalog`, `DashboardModelProjection`,
  `DashboardModelsResponse`, `DashboardTargetProjection` (no metadata refresher/route; those are 0016c).
  Hosting passes the resolved `ResponsesChatCompletionsFallback` boolean in the handler input; `DashboardModels`
  has no `GhcpConfiguration` reference or row.
  - `GET /dashboard/api/models`: optional `target` query (non-empty other than absent; empty string treated as
    absent per reference `target && target`); project selected runtime's catalog; response `{schemaVersion:1,
    generatedAt, target:{name, hostname?, upstream:"github", current}, targets:[{name,hostname,upstream:"github",
    isDefault}], models:[DashboardModel]}`. `targets` come from the attached registry snapshot sorted
    InvariantCulture when attached; for legacy unmanaged (detached accessor) `targets` is `[]` and `target` is
    `{name: runtime.Name, upstream:"github", current:true}` (no hostname). Unknown requested target -> 404
    `{"error":{"message":"Unknown target \"x\".","type":"invalid_request_error"}}` (message JSON quotes target);
    omitting target or naming current selects current runtime; every projection runs inside the selected runtime's
    `AccountRuntimeAccessor.Bind`. No `AccountRuntimeTable` snapshot fallback.
  - `DashboardModel` fields exact contract: `id`, `name`, `vendor`, `version`, `preview`, `pickerEnabled` from
    `CopilotModel`. Sparse metadata rule (binding): `vendor`/`name` preserve raw `JsonElement`; an absent catalog
    property (JSON `undefined`) is omitted from the Dashboard JSON, while an explicit JSON `null` is emitted as
    `null`; absent `version`/`preview`/`pickerEnabled` omit the property. `upstream.endpoints` filtered
    `SupportedEndpoints` starting `/` and length <=128; `upstream.capabilities`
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
    `responsesParameterFilters` (empty while 0011b policy keys are unapplied; 0011b replaces the source, H26-H27),
    `contextManagement` (false while 0011b is unapplied), `chatTokenParameter` (`"max_completion_tokens"`, constant for
    ghcp; reference's `max_tokens` rename shim is deleted). `CopilotModel` gains the raw fields (`Capabilities.Family/
    Object/Type`, full limits/vision, policy, billing) without changing `/models` public projection bytes.
- **`DashboardBehavior`**: `DashboardBehaviorHandler` + `BehaviorResponse` contracts. Hosting passes an immutable
  `DashboardBehaviorInput` with static resolved option fields from startup plus a Hosting-supplied live projection
  delegate invoked per request under the selected runtime bind: `modelRouting` (`rewrites` empty until 0011a
  applies `modelRewrites` and populates `DashboardBehaviorInput`; `autoCorrect.enabled` = live bound runtime
  catalog has models; `compact {enabled:false, smallModel? absent}` until 0011a supplies `CompactEnabled`/
  `CompactSmallModel`; `familyFallbacks` from `ModelFallbackSelection.Resolve` against the live bound runtime
  catalog; `overloadFallbacks` from resolved `OverloadFallbackMap` sorted ordinal),
  `strategies` (`messages:["native-messages","responses-api","chat-completions"]`,
  `responses:["responses-passthrough","responses-chat-completions"]`, `chatCompletions:["chat-completions"]`),
  `parameterHandling` (`responsesFiltersReplaceDefault:false`, `responsesFilters:[]` until 0011b supplies them;
  `responsesOutputTokenFloor:16`, `chatMaxCompletionTokenModels:[]` with no config key),
  `contextManagement` (`enabled:false`, `models:[]`, `autoCompactInput:false` until 0011b supplies them;
  `defaultCompactThreshold:50000`),
  `toolCompatibility` (`responsesChatCompletionsFallback` and `functionApplyPatch` from resolved options,
  `remoteResponsesImageUrlsRejected:true`, `unresolvableResponsesItemsFiltered:true`), and `effects` from
  `RequestActivityStore.Summary()` using the catalogue + dynamic rule above. Every field is fixture-pinned; no
  invented value for unapplied 0011a/0011b/0015 keys.
- **Read account snapshot (`AccountRegistry.GetSnapshot()` + accessor)**: add `AccountSnapshot`/`AccountSnapshotEntry`
  (`Name`, `Hostname`, `IsDefault`, `Runtime`) and `AccountRegistry.GetSnapshot()` sorted by `Name` with
  `StringComparer.InvariantCulture` (matching ghc-proxy `localeCompare`); `AccountRoutingSummary` already exists.
  Add Hosting `AccountRegistryAccessor` (registered singleton) with `Current` nullable and read-only `Snapshot()`:
  returns the attached registry snapshot when `Current` is non-null, else an empty account list (no
  `AccountRuntimeTable` fallback — production routed and migrated processes always attach a registry; legacy
  unmanaged with `--github-token`/env or multi-account/incompatible-name migration refusal is detached and uses the
  explicit legacy projection rules above). **0016a owns routed-start registry construction/attachment**: `StartCommand`
  attaches the migrated registry after `LegacyAccountMigration.BootstrapAsync` (0013b path untouched) and routed
  start constructs and attaches the registry from startup routing/runtimes/paths/file store/liveness/config
  store/token store through one Hosting factory. `RoutedHostApp` attaches a real registry through that same
  factory; `HostFixture` stays detached (legacy single-account host) and covers the legacy projection/detached
  409 rows; no test-only production branch. 0016b extends that factory with the mutation dependencies only.
  0016a adds no mutation methods. This method/type is production-called by overview/models/behavior target views,
  by 0016b account routes and by 0016c refresh.

### B. Instrumentation points (binding)

- **Hosting pipeline order** (`GhcpApplication.cs`): hostname selection (`AccountRoutingSelectionMiddleware`) stays
  first; then (1) `RequestCorrelationMiddleware` (correlation id; response header after selection), (2) request
  activity start for non-OPTIONS non-dashboard requests (records account name from selected runtime only when routing
  enabled; legacy omits `accountName`), (3) `LoopbackCorsMiddleware` (origin-form public routes; protected paths and
  non-origin-form targets skipped), (4)
  drain tracker/non-canonical-path middleware (unchanged), (5) endpoint map; responses/errors complete the activity
  record and write console log. Preflight OPTIONS and dashboard paths never start an activity entry. No new
  `GhcpRuntimeOptions` member is added: Hosting reads existing `ConsoleOut`/`ConsoleError`/`Verbose` and passes the
  two `TextWriter`s and `Verbose` bool to `RequestConsoleLogWriter`.
  `RequestActivityAccessor` binds request id/store for handlers/runner; no `HttpContext` ambient static.
- **Generative pipeline** (`GenerativePipelineRunner` + partials): record requested model after validation; model
  mapping trace projects `ModelResolutionResult.Steps` 1:1 (`CONFIG_REWRITE`, `AUTO_CORRECT`, `MODEL_RESOLVE`,
  `COMPACT`, `OVERLOAD_FALLBACK` via `ModelTraceStep.TagText`; exact no-op -> empty trace) — a single producer
  when 0011a/0011c have merged (0011a H27, 0011c H22), never re-derived from `ModelResolutionReason`; overload
  fallback is the composed `PatchOutcome.ModelTrace` (`OVERLOAD_FALLBACK` from the source trace);
  record selected strategy via the mapping table; map `PassthroughTier` from `WireSelection`/`PassthroughDecision`
  (`forward-raw`, `passthrough-patched`, `translated`) to `ObservedRequestPath` and record it exactly once per
  generative request,
  with the latest committed attempt winning after a fallback; record normalized `PatchOutcome.Effects` and recovery effects from
  `UpstreamRecoveryRecord`; source attempt trace/strategy/effects stay recorded when a fallback preflight fails or is
  discarded (fallback attempt effects buffered until the fallback commit); stream ownership marks active `streaming`
  and defers terminal completion to the response stream's `finally`/client-abort backstop; client abort marks
  `aborted` (real failure wins over a later abort); Responses terminal `ResponseFailed`/`ResponseStreamEof` records
  `Upstream HTTP 200 (response_failed)`/`Upstream HTTP 200 (response_stream_eof)` and failed state even on HTTP 200
  (both direct Responses and Messages-via-Responses); no raw error/body strings. `PatchOutcome` carries normalized
  effect/terminal metadata to the handler but wire bytes and existing 0009/0010a/0012 fixture bytes stay unchanged.
- **Non-generative handlers:** `ResponsesResourcesHandler` creates one `UpstreamRecoveryRecord` with an effects
  collector and records its normalized effects for input_tokens/resources; its `CopyDiagnosticHeaders` /
  `IsDiagnosticHeader` path excludes `x-request-id` so 2xx retrieve never copies the upstream diagnostic id;
  `ModelsListHandler` + `ModelCatalog`
  accept an optional recovery/effects collector so a model-cache-miss queue wait/retry/cooldown attributes to the
  active request (no signature break for startup catalog initialization; existing callers default null); `Health`,
  `TokenStatus`, `UsageStatus`, `MessagesCountTokens` record requested model/error/abort as applicable through the
  activity accessor (non-generative endpoints never record a `path` tier value); all endpoints complete through the
  hosting response lifecycle. Recovery effects from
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
  loader is injected in Codec tests and the mock serves `/copilot_internal/user` for Host overview rows; add the
  missing usage fields to the mock usage body only if they are absent today, asserted by existing mock tests).

### D. Smoke cases (published binary, every tier-1 RID)

New `.harness/SmokeObservability.fs` module called once from `.harness/Smoke.fs` after `SmokeAccountRegistry.run`
(`Smoke.fs:691`) and registered in `.harness/All.fsx`/`.harness/Ghcp.Harness.fsproj`; cases are recorded by
`dotnet fsi build.fsx smoke --json`:

- `Goal 0016a request activity and dashboard monitor API`: start mock + published `ghcp start` with a mock token
  and loopback base URLs; send S1 chat (200), a malformed request (400), and a Responses request; assert each
  response has an `x-request-id` (generated UUID when absent; caller value preserved when supplied), `GET
  /dashboard/api/requests` has capacity 256, one completed and one failed recent entry with sanitized error and no
  prompt/token strings, `GET /dashboard/api/{overview,requests,models,behavior}` return 200 with `schemaVersion:1`,
  base headers and no mock token/prompt strings; no account route is asserted here (0016b covers them).
- `Goal 0016a CORS correlation and dashboard guard`: loopback `Origin` preflight on `/v1/messages` returns 204 with
  echoed ACAO, no `Access-Control-Allow-Credentials`, max-age 600 and Vary; foreign Origin gets 204 without ACAO;
  `/dashboard` preflight gets no 204/ACAO; `/dashboard/api/overview` with cross-origin `Origin` returns 403 exact
  body plus all five base headers; `Host: 0.0.0.0` returns 403; `GET /dashboard/api/overview` polling is absent
  from `/dashboard/api/requests` recent; no mutation Content-Type assertion here (0016b owns those routes).
- `Goal 0016a dashboard redaction and projections`: provision a routed two-account temp home with the published
  `ghcp auth --account a` / `--account b` against the loopback mock (`--device-script token`), write
  `config.json` `{baseHostname:"localhost", defaultAccount:"a", hostnames:{"a.localhost":"a","b.localhost":"b"}}`,
  start published `ghcp start` with mock base URLs; assert `GET /dashboard/api/models` for `a` reports the model
  projection fields and `targets` contains both sorted entries, `GET /dashboard/api/models?target=b` selects `b`,
  `GET /dashboard/api/behavior` reports the 35 catalogue entries in order and the expected strategy/default values,
  public `/models` returns 200 without dashboard-only keys (`effective`, `upstream`), and no dashboard response or
  stderr contains the mock GitHub token or prompt fixture string.

### E. Slice dependencies to add in `.harness/slice-dependencies.txt` and describe in `slice-map.md`

0016a adds exactly these feature-slice rows (Kernel/Platform/Hosting references need none; `Hosting` is outside the
table and wires everything):
- `RequestConsoleLog -> RequestActivity`
- `RequestConsoleLog -> UpstreamRecovery` (structured recovery events)
- `ResponsesResources -> RequestActivity` (activity accessor/effects)
- `ResponsesResources -> UpstreamRecovery` (`UpstreamRecoveryRecord` effects collector)
- `ModelsList -> RequestActivity` (activity accessor for model list lifecycle)
- `ModelsList -> UpstreamRecovery` (optional recovery/effects collector)
- `ModelCatalog -> UpstreamRecovery` (optional recovery/effects collector on catalog refresh)
- `Health -> RequestActivity` (activity accessor metadata)
- `TokenStatus -> RequestActivity` (activity accessor metadata)
- `UsageStatus -> RequestActivity` (activity accessor metadata)
- `MessagesCountTokens -> RequestActivity` (activity accessor metadata)
- `DashboardOverview -> RequestActivity` (activity summary)
- `DashboardOverview -> AccountRegistry` (`GetSnapshot`/summary)
- `DashboardOverview -> UsageStatus` (quota loader/projection)
- `DashboardOverview -> ModelCatalog` (health/loaded state)
- `DashboardOverview -> UpstreamAdmission` (selected runtime queue `Snapshot()`)
- `DashboardOverview -> CopilotTokenExchange` (`CopilotBearerSource` read-only status cast)
- `DashboardOverview -> DashboardAccessGuard` (base headers/error helper)
- `DashboardRequests -> RequestActivity`
- `DashboardRequests -> DashboardAccessGuard` (base headers/error helper)
- `DashboardModels -> ModelCatalog`
- `DashboardModels -> ModelResolution` (`CopilotModelQuirks`/fallbacks)
- `DashboardModels -> WireSelection`
- `DashboardModels -> AccountRegistry`
- `DashboardModels -> DashboardAccessGuard` (base headers/error helper)
- `DashboardBehavior -> RequestActivity` (effect counts)
- `DashboardBehavior -> DashboardAccessGuard` (base headers/error helper)
- `RequestActivity` uses `TimeProvider` and `Kernel` only; `RequestCorrelation`/`LoopbackCors` use Kernel only.
- `RequestActivity` has no `WireSelection` edge: `GenerativePipeline` (already `-> WireSelection` and
  `-> RequestActivity`) maps `PassthroughTier` to `ObservedRequestPath` before calling the recorder.
- No `DashboardAccessGuard -> AccountRouting` row (the existing `Any -> AccountRouting` row covers runtime access;
  hostname canonicalization for the guard uses a Kernel `LoopbackPeer` helper, not `WhatwgHostname`).
- No `DashboardModels -> DashboardOverview`/`GitHubDeviceFlow`/`UsageStatus` rows: quota/refresh moved to 0016c;
  Hosting passes the resolved `ResponsesChatCompletionsFallback` boolean in `DashboardModelsInput` (no
  `GhcpConfiguration` row). Hosting builds `DashboardBehaviorInput` (plain static option record plus a live
  projection delegate returning plain bool/familyFallback records) and computes live
  `autoCorrect.enabled`/`familyFallbacks` from the bound runtime catalog via
  `ModelCatalog`/`ModelResolution`, so `DashboardBehavior` depends only on `RequestActivity` and the response helper
  (no `DashboardBehavior -> ModelCatalog`/`ModelResolution` row); the delegate is invoked under the request's
  selected runtime bind (`Any -> AccountRouting` covers runtime access).
- `GenerativePipeline -> RequestActivity` already exists (`slice-dependencies.txt`), and `Any -> AccountRouting` covers
  runtime access. Recovery effects stay in `UpstreamRecoveryRecord` collectors; `DashboardOverview` only reads the
  admission queue snapshot through its explicit row. No mutual edges.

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
>   class, fixture root or probe path collides with 0007a/0007c/0007d/0009/0010a/0010b/0012/0013a/0013b, 0016b or 0016c,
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
>   `AccountRoutingRouteTests`, `ModelsListProjectionTests`, `ModelCatalogTests`, `CheckUsage*Tests`,
>   `AccountMigrationStartTests`, `GheCommandTests`) stay green with no count or name change. Fixture-driven tests
>   whose expected fixtures pin an upstream `x-request-id` — `ErrorRouteTests` (8 ErrorDialect fixtures),
>   `UpstreamRecoveryRouteTests.TerminalCapacityMatchesPinnedOracle` (30 UpstreamRecovery/Route fixtures), and
>   `ResponsesResourcesTests.ResourceFixtureMatchesOracleAndGhcpContract` (7 ResponsesResources fixtures) — update only
>   their response `x-request-id` assertion per Section H item 21 while all 45 fixture files stay byte-identical;
>   `UpstreamFailureTests`, `UpstreamFailureException`, `ResponsesResourcesHandler` and
>   `ChatParityTests.UpstreamErrorBodyPassesThroughWithDiagnosticHeaders` are updated per Section H items 7 and 22-23.
>   `OracleProvenanceTests` stays green; base-red is the new classes/smoke names, not a copied-class pin.
>
> **R-COUNTS table — 0016a total: Codec 89, Host 62 (151).**

| Class | Project | Threshold | Composition |
|---|---|---|---|
| `RequestActivityStoreTests` | `Ghcp.CodecTests` | 22 | active start/sanitize/account; duplicate start ignored; requested model; model mapping/trace/effects; strategy; effect buffer commit; effect buffer discard; effect count floor/ignore; error summary; streaming state; complete active to recent; stream-owned deferral/status; completeStream default; failed/aborted classification; markAborted active; late abort reclassifies completed; late abort keeps failed; complete unknown request is no-op; ring cap 256 newest-first; active separate/snapshot order; summary/reset plus dynamic effect cap 256 with overflow bucket; snapshot arrays cloned |
| `RequestActivitySanitizerTests` | `Ghcp.CodecTests` | 14 | known endpoints; trailing-slash/unknown; dynamic response IDs collapsed; dashboard excluded; malformed URL; method allowlist; model-id allowlist; tag allowlist; accepted error summaries; unknown error summary; timeout/504; NOT_FOUND/VALIDATION/PARSE; HTTP/4xx safe category; 5xx/unknown and unsafe category |
| `RequestEffectCatalogTests` | `Ghcp.CodecTests` | 12 | catalog ids unique/non-empty/ordered with valid categories and labels; fixture oracle equality for definitions plus mapping rows; model-tag mapping; six strategy cells; unknown mapping undefined; catalog id count 1; catalog id count suffix; lossy dynamic preserved (including bracket/star path); deprecated dynamic preserved; ghcp-only chat/stream effects preserved and reference rename absent; invalid/long/allowlist-violating effect dropped; behavior list order with dynamic sorted |
| `RequestCorrelationTests` | `Ghcp.CodecTests` | 8 | generated UUID/response id; caller preserved/internal distinct; same caller two requests distinct internal; empty caller behavior; caller sanitizer; account sanitizer; UUID format; independent per-request records |
| `DashboardQuotaCacheTests` | `Ghcp.CodecTests` | 10 | quota projection fields; TTL cache hit; force bypass; concurrent coalesce; distinct runtimes isolated; same-name replacement isolated; unavailable cached; stale prior value; timeout/stale; reset |
| `DashboardModelsProjectionTests` | `Ghcp.CodecTests` | 12 | billing normalization/long-context; malformed billing; image-only messages unavailable; bridge strategy; sparse metadata; upstream/effective separation; structured output gates; allowlisted capabilities/limits/vision/policy; `/models` bytes unchanged; `/models` v1 alias bytes; unknown fields tolerated; strategy mapping fixture |
| `DashboardBehaviorProjectionTests` | `Ghcp.CodecTests` | 8 | default routing/strategies/parameters/context/tools; configured fallbacks; overload fallbacks map; tool compatibility toggles; effects catalogue plus live counts; unapplied keys stay production defaults; strategy order; empty catalog state |
| `DashboardMonitorThresholdsTests` | `Ghcp.CodecTests` | 1 | committed count thresholds equal parsed oracle (15 rows) |
| `DashboardMonitorMutationPlanTests` | `Ghcp.CodecTests` | 1 | every planned mutation id unique, `caught`, red+green logs exist (early return only while plan file absent) |
| `DashboardMonitorProvenanceTests` | `Ghcp.CodecTests` | 1 | fixture trees claimed exactly once with matching sha256; probe manifests list goal+evidence, pinned commit/clean; generator closure imports ghc-proxy src; parser declares mdast/GFM inputs; then the three 0016a smoke names `pass` in smoke artifact (early return only while smoke artifact absent after every other assertion) |
| `RequestActivityRouteTests` | `Ghcp.HostTests` | 18 | successful JSON recorded; unmatched 404 sanitized; validation 400; upstream category; 5xx; timeout 504; stream active/complete; abort before headers; abort mid-stream; late abort vs failed; Responses terminal failed; Responses EOF/no terminal; Messages-via-Responses terminal; model trace/strategy/effects including unknown property name with space dropped and absent from /dashboard/api/requests; failed fallback preserves source then successful fallback trace; non-pipeline resource/model recovery effects attributed; tier path records forward-raw/passthrough-patched/translated from WireSelection and follows a fallback; upstream diagnostic x-request-id is replaced by the correlation id on upstream error and local 500 (no upstream value leaked) plus correlation scope bound across an async continuation |
| `RequestConsoleLogTests` | `Ghcp.HostTests` | 10 | 2xx debug only; 4xx warn; 5xx error; path+query and model trace format; sanitized caller/account; log reads completed record; absent console writer suppresses access log but still records store; dashboard excluded; routine recovery suppressed; non-routine recovery line sanitized/bounded |
| `CorsRouteTests` | `Ghcp.HostTests` | 9 | loopback origin grant/Vary/no credentials; foreign origin no ACAO served; null origin; public preflight 204 fallback/echo/max-age/Vary plus asterisk-form OPTIONS * falls through to 404 not_found_error without CORS; foreign preflight 204 no ACAO; protected paths no CORS/preflight; dashboard OPTIONS not permissive; 421 unknown host no CORS; preflights leave no active record |
| `DashboardAccessGuardTests` | `Ghcp.HostTests` | 11 | non-loopback peer 403 body+headers; missing peer 403; foreign host 403; 0.0.0.0 host 403; loopback hosts accepted; cross-site Sec-Fetch-Site rejected; same-origin/none/absent accepted; foreign Origin rejected; matching Origin accepted; guard runs before handler/body parsing (mock request count unchanged); base headers on success/403/404/500 |
| `DashboardMonitorRouteTests` | `Ghcp.HostTests` | 14 | overview envelope/fields; overview current/default/total accounts (routed and detached legacy); overview no tokens/unsafe quota; quota statuses; activity+queue snapshot; requests snapshot capacity/order/totals with ghcp-only path; models current target/targets/models; models?target other/unknown 404 with first value on repeated target and JSON-quoted unknown target; target picker routed/legacy; behavior projection from live bound runtime (autoCorrect/familyFallbacks follow catalog); behavior live effect counts; dashboard excluded from activity/log; guard base headers on routes/errors; overview redaction of fixture tokens/prompts |

4. **Behavior checks behind the counts.**
   - Store/sanitizer/effect tests run pure with `FakeTimeProvider` (no sleeps), deterministic ring/order/summary,
     fixture oracle equality for the 35 definitions, mapping and sanitized endpoint/error rows, and exact JSON
     serialization order for snapshot/summary; no static mutable store state leaks between tests (new store per test).
   - Host route tests use `TestServer`/in-process mock; time comes from `FakeTimeProvider` where duration matters;
     no test leaves loopback; responses are asserted byte-for-byte for headers/JSON envelope where the
     contract fixes bytes and field-by-field for dynamic timestamps/ids; redaction tests run both projection records
     and captured console stdout/stderr against fixture token/prompt strings.
   - CORS/guard tests assert headers on public/protected/dashboard paths, exact 403 body and all five base headers,
     guard precedence before handler (mock request count unchanged), and absence of an active entry for
     preflights/dashboard calls. Mutation Content-Type guard rows live in 0016b's `DashboardAccountApiTests`.
   - Dashboard model/behavior/quota tests use the checked-in fixture cases (each row reads its named case and checks
     the exact expected JSON value/order); `/models` byte equality is asserted against a pre-change projection
     fixture; quota tests inject a fake loader and fake clock (TTL/force/coalesce/stale/unavailable/timeout/replacement).
   - `bench compare` S1 before/after uses the documented pre-parity rule (no regression; output stored under
     `docs/evidence/0016a-observability-dashboard-api/bench/`).
5. **Test quality (binding).** One mutation id per row below, **17 in total**, all `caught`; every mutation is one
   physical line under `src/` or `.harness/` (never docs/evidence), one mutation per run, restored before the green
   run. Proof tests are fully qualified display names (parameterized names include `(arg)` exactly); no row is
   `not run` (0 of 17). Numeric lines on new files are planned targets; `<id>.json` records the committed line.

   | Area | Proof tests (inputs) | Mutation each must catch |
   |---|---|---|
   | Request activity store | `Ghcp.CodecTests.RequestActivityStoreTests.DuplicateStartIsIgnored`; `Ghcp.HostTests.RequestActivityRouteTests.StreamRemainsActiveUntilStreamEnd`; `Ghcp.CodecTests.RequestActivityStoreTests.LateAbortDoesNotOverwriteFailed`; `Ghcp.CodecTests.RequestActivityStoreTests.RingHardCapExactly256NewestFirst` | **o01** `src/Ghcp/Features/RequestActivity/RequestActivityStore.cs:300` — force failed classification false in `Complete`; **o02** `src/Ghcp/Features/RequestActivity/RequestActivityStore.cs:142` — remove duplicate request-id guard in `Start`; **o03** `src/Ghcp/Features/RequestActivity/RequestActivityStore.cs:335` — complete stream-owned requests at header time; **o04** `src/Ghcp/Features/RequestActivity/RequestActivityStore.cs:315` — reclassify failed recent entry as aborted; **o05** `src/Ghcp/Features/RequestActivity/RequestActivityStore.cs:7` — `RecentRequestLimit = 257` |
   | Sanitizers and effects | `Ghcp.CodecTests.RequestActivitySanitizerTests.ErrorSummaryUnknownCollapsesToUnhandled`; `Ghcp.CodecTests.RequestActivitySanitizerTests.DynamicResponseEndpointsNormalized`; `Ghcp.CodecTests.RequestEffectCatalogTests.CatalogMatchesPinnedReferenceFixture`; `Ghcp.CodecTests.RequestEffectCatalogTests.LossyFieldIgnoredPreservedAsDynamicEffect` | **o06** `src/Ghcp/Features/RequestActivity/RequestErrorSanitizer.cs:70` — store raw summary instead of `Unhandled proxy error`; **o07** `src/Ghcp/Features/RequestActivity/RequestEndpointClassifier.cs:56` — retain dynamic response id instead of `:responseId`; **o08** `src/Ghcp/Features/RequestActivity/RequestEffectCatalog.cs:40` — drop `strategy.responses_chat_completions` definition; **o09** `src/Ghcp/Features/RequestActivity/RequestEffectNormalizer.cs:45` — drop `lossy_field_ignored:` dynamic effect |
   | Correlation, CORS and guard | `Ghcp.CodecTests.RequestCorrelationTests.CallerRequestIdPreservedAndInternalDistinct`; `Ghcp.HostTests.CorsRouteTests.ForeignOriginGetsNoGrant`; `Ghcp.HostTests.CorsRouteTests.ProtectedPathsGetNoCorsAndNoPreflight`; `Ghcp.HostTests.DashboardAccessGuardTests.ZeroAddressHostRejected` | **o10** `src/Ghcp/Features/RequestCorrelation/RequestCorrelationMiddleware.cs:40` — ignore caller header; **o11** `src/Ghcp/Features/LoopbackCors/LoopbackCorsPolicy.cs:24` — skip loopback origin check; **o12** `src/Ghcp/Features/LoopbackCors/LoopbackCorsPolicy.cs:43` — drop protected-path early return; **o13** `src/Ghcp/Features/DashboardAccessGuard/DashboardAccessGuardFilter.cs:80` — skip loopback hostname check |
   | Terminal errors, logging, tier path and quota projection | `Ghcp.HostTests.RequestActivityRouteTests.ResponsesTerminalFailureRecordedAsFailed`; `Ghcp.HostTests.RequestActivityRouteTests.TierPathFollowsPassthroughDecision`; `Ghcp.HostTests.RequestConsoleLogTests.SuccessLoggedOnlyAtDebug`; `Ghcp.CodecTests.DashboardQuotaCacheTests.SameNameReplacementHasSeparateCache` | **o14** `src/Ghcp/Features/RequestActivity/RequestActivityRecorder.cs:95` — drop `response_failed` terminal error record; **o15** `src/Ghcp/Features/DashboardOverview/DashboardQuotaCache.cs:78` — key quota cache by account name instead of runtime identity; **o16** `src/Ghcp/Features/RequestConsoleLog/RequestConsoleLogWriter.cs:55` — log 2xx unconditionally; **o17** `src/Ghcp/Features/GenerativePipeline/GenerativePipelineRunner.Activity.cs:78` — drop mapping of `PassthroughTier` to `ObservedRequestPath` before calling the recorder |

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
   the added `x-request-id`, CORS/Vary headers and the new `/dashboard/api/*` routes; the correlation id replaces an
   upstream diagnostic `x-request-id` per the pinned precedence (other upstream diagnostic headers unchanged; the three
   fixture-driven tests update only their `x-request-id` expectation per Section H 21 while all 45 fixture files and the
   0006/0008/0012 sha256 manifests stay byte-identical, so all 0009/0010a/0012 fixture bytes, smoke cases and frozen
   evidence stay unchanged); `/models` bytes unchanged; no new package, no new config key, no
   new guard implementation, no new CLI flag; no `OperatingSystem.Is*` outside `Platform/`; no new NuGet package; no
   `ui/`, pnpm or `tools/Ghcp.ContractExport` in this goal (0016c); no account mutations or account API routes
   (0016b); no `POST refresh`/metadata refresher (0016c); no M365 target (0019b) or M365 routes (0019c); no `disableAccountRouting`;
   files stay <=1,000 lines and no file crosses
   the 800-line ratchet (split new slices so `GenerativePipelineRunner` partials, `GhcpApplication` and handlers stay
   under limits). Stop and report before code if the pinned reference checkout is not clean at `ee0b3d56`, a new
   goal-specific fixture/oracle cannot be generated (frozen 0006/0008/0012 fixture bytes stay untouched), or a named
   behavior cannot be tested without leaving loopback.
8. **Size.** Honest estimate **11.75 h** (<= 12 h, no waiver; band 11-12.5 h). Component sum:

   | Work | Hours |
   |---|---|
   | A. `RequestActivity` store/effects/normalizer/sanitizers + `RequestCorrelation` pure slices and tests (56 Codec cases) | 2.25 |
   | B. Instrumentation (hosting middleware, runner/streams/fallback, non-pipeline resources/models recovery, correlation precedence, tier path, console log/recovery summaries) + `RequestConsoleLog`/`RequestActivityRoute` Host cases (28 Host cases plus redaction checks) | 3.0 |
   | C. `LoopbackCors` + `DashboardAccessGuard`/base headers + 20 Host cases | 1.25 |
   | D. `DashboardQuotaCache`, catalog/usage field extensions, account snapshot/accessor (no table fallback), `DashboardOverview`/`Requests`/`Models`/`Behavior` projections, STJ contexts + 30 Codec + 14 Host cases | 2.75 |
   | E. Fixture/probe generators and manifests, 3 evidence tests, 17 mutation logs, 3 smoke checks (`SmokeObservability.fs`), `ci.yml` step, timeout/list pins, design docs, gate/AOT/bench compare | 2.5 |
   | **Total** | **11.75** |

   The r1 review re-costed the original 0016a at ~12.75 h (rows A/B/D/E were thin against the 0013b yardstick);
   moving `POST /dashboard/api/refresh` + `DashboardMetadataRefresher` + the identity delegate to 0016c removes
   ~1.25 h. The r2 review adds correlation-precedence coverage and Section H fixture/test updates (+0.25 h in row B);
   this half is **11.75 h** (band 11-12.5 h). The three contracts total **~27.0 h** (11.75 + 10.75 + 4.5;
   band 24-29 h), all <= 12 h, with no dead code, no temporary pin and no thinned rows; no owner waiver is requested
   and the goals are `Ready` in order 0016a -> 0016b -> 0016c.

## Design-doc edits the implementation PR makes (same PR)

- **`docs/design.md`**: goal-table row for 0016a becomes `Done` (first word) at merge; the activation split rows for
  0016a/0016b/0016c and the 0017 prerequisite (0016a, 0016b, 0016c) / 0022 prerequisite (0016a) are already in the
  activation PR; append `0016a-observability-dashboard-api` to `.harness/evidence-frozen.txt` only in the merging PR.
- **`docs/design/security.md`**: record the request activity metadata allowlist (no raw URL/query/headers/tokens/
  prompts/bodies; 256 ring), console log sanitization/levels, `x-request-id` preserve/generate, loopback CORS and
  the dashboard access guard/base-headers enforcement for the monitor routes; reference 0016a.
- **`docs/design/parity-matrix.md`**: activation PR already tags the rows `0016a`, records the ghcp-only
  `request-activity-tier-path` delta and the `diagnostic-headers` correlation-id precedence (correlation id wins on
  every routed response, including upstream errors/local 500; upstream `x-request-id` is not exposed; 421 unchanged).
  Implementation keeps that row accurate if behavior wording changes.
- **`docs/design/slice-map.md` + `.harness/slice-dependencies.txt`**: materialize the 0016a slices and rows of
  section E; `Hosting` wires the new middleware/handlers and `AccountRegistryAccessor`; `Dashboard*` snapshot rule is
  narrowed to read-only projections + `GetSnapshot`; no `DashboardAccounts`/`DashboardShell` in 0016a.
- **`docs/design/harness-and-ci.md`**: note the 0016a capture step and `SmokeObservability.fs`; `ui-contract`
  belongs to 0016c; no new guard.

## Section H pins (every existing test/file this implementation edits, and why)

1. **Existing 0013b/0013a/0009/0010a/0012 frozen artifacts stay untouched:** no edits to 0013a/0013b goal files,
   evidence trees, `docs/evidence/0013b-account-registry-ghe/mutations/*`, `count-thresholds.json`, or other goals'
   evidence; 0013a/0013b are frozen Done goals. 0012 oracle, mutation logs and all untouched 0009/0010a fixtures
   stay unchanged; all 45 expected/oracle fixture files that pin an upstream `x-request-id` (ErrorDialect 8,
   UpstreamRecovery/Route 30, ResponsesResources 7) and their 0006/0008/0012 sha256 manifests stay byte-identical;
   only the three fixture-driven tests' `x-request-id` expectations in item 21 and the handler/source pins in items
   7 and 22-23 change for correlation precedence, so `OracleProvenanceTests` stays green.
2. **`src/Ghcp/Hosting/GhcpApplication.cs`** (`:41-249`): register `RequestActivityStore`, `RequestActivityAccessor`,
   `RequestCorrelationAccessor`, `DashboardQuotaCache`, `DashboardBehaviorInput`, monitor handlers,
   `AccountRegistryAccessor`, logger/console writers and the registry factory; install correlation/activity/CORS
   middleware in the exact order after hostname selection; keep `routed`/`legacy` startup behavior and existing
   shutdown behavior; no new `GhcpRuntimeOptions` member.
3. **`src/Ghcp/Hosting/GhcpEndpointMap.cs`**: call the new monitor endpoint mappings; each HTTP slice in the map must
   have `<Slice>Endpoint.cs` (NamingGuard R6), including `DashboardOverviewEndpoint`, `DashboardRequestsEndpoint`,
   `DashboardModelsEndpoint`, `DashboardBehaviorEndpoint`.
4. **`src/Ghcp/Features/StartCommand/StartCommand.cs`**: attach the migrated `AccountRegistry` to the hosting
   `AccountRegistryAccessor` before `app.StartAsync` (reusing the existing `migratedRegistry` path; the 0013b
   after-commit `Configure` bootstrap path stays untouched); routed start constructs and attaches its registry
   after `GhcpApplication.CreateAsync` builds runtimes/table (through the Hosting factory; 0016b adds mutation
   deps only); no CLI flag/config key change; existing `AccountMigrationStartTests` and `GheCommandTests` stay
   green.
5. **`src/Ghcp/Features/AccountRegistry/AccountRegistry.cs`**: add `GetSnapshot()`/snapshot types only (no mutation
   methods, queue, publish/republish or credential ops; 0016b). Existing `AccountManagementMutationTests` (9) and
   `LegacyAccountMigrationTests` (6) behavior/names stay green with no rewrite; no ctor change required for 0016a
   (optional accessor reads existing routing/runtimes).
6. **`src/Ghcp/Features/GenerativePipeline/GenerativePipelineRunner.cs` + `.Streams.cs` + `.Fallback.cs` +
   `PatchOutcome.cs` + new `.Activity.cs` partial**: wire activity recording/effects/normalization/abort/stream
   ownership/terminal summaries; exclude `x-request-id` from upstream response diagnostic copying so the correlation
   id wins; keep
   every existing partial under the 800-line ratchet (new instrumentation in a new partial file if needed);
   existing 0009/0010a/0012/0008/0013a tests stay green except the Section H items 21-22 correlation-precedence
   updates.
7. **`src/Ghcp/Features/ResponsesResources/ResponsesResourcesHandler.cs`, `ModelsList/ModelsListHandler.cs`,
   `ModelCatalog/ModelCatalog.cs`**: add recovery/effect collection without breaking existing method signatures used by
   startup/tests (optional/default parameters); exclude `x-request-id` from `ResponsesResourcesHandler.IsDiagnosticHeader`
   (`:352-356`) on its `CopyDiagnosticHeaders` path (`:329-356`) so 2xx retrieve never copies the upstream diagnostic id
   (the `RequestCorrelationMiddleware` `OnStarting` write pinned in Scope is the precedence writer); existing
   `ResponsesResourcesEdgeTests`, `OperatorRoutesTests`, `ModelCatalogTests` stay green, other `ResponsesResourcesTests`
   stay green, and `ResponsesResourcesTests.ResourceFixtureMatchesOracleAndGhcpContract` updates only the
   `x-request-id` expectation per item 21 with fixture bytes unchanged.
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
15. **`tests/Ghcp.HostTests/HostFixture.cs`**: add optional `verbose`/diagnostic writer parameters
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
20. **`docs/design/*` and `docs/design.md`**: implementation PR edits listed above; activation PR already adds split
    rows/prerequisite links, goal tags and the `diagnostic-headers`/canonical-ir correlation precedence; no edit to
    frozen goals 0013a/0013b or other Done goals.
21. **Fixture-driven tests with frozen expected/oracle fixtures — 0 fixture files edited (45 fixtures over 3 roots):**
    keep all existing expected/oracle fixture bytes and the 0006/0008/0012 sha256 manifests unchanged; do not
    regenerate any fixture. Under correlation-id precedence, update only the response `x-request-id` assertion in:
    - `tests/Ghcp.HostTests/ErrorRouteTests.cs` — 8 `Fixtures/ErrorDialect` fixtures (two `mock-correlation-0001`,
      six `fixture-upstream-request`; six `-queue` files are 0012-manifested);
    - `tests/Ghcp.HostTests/UpstreamRecoveryRouteTests.cs` `TerminalCapacityMatchesPinnedOracle` — 30
      `Fixtures/UpstreamRecovery/Route` fixtures (chat/messages/responses 429/529; all 0012-manifested);
    - `tests/Ghcp.HostTests/ResponsesResourcesTests.cs` `ResourceFixtureMatchesOracleAndGhcpContract` — 7
      `Fixtures/ResponsesResources` fixtures (6 `-queue`: input_items 529, input_tokens 429; plus
      `retrieve-diagnostic-headers-2xx`; all 0012/0008-manifested).
    For every expected `x-request-id` (`mock-correlation-0001`, `fixture-upstream-request`, `upstream-req-2xx`), assert
    the response header equals the caller id the test supplies, or a non-empty UUID when none is supplied, and is not
    equal to the fixture upstream value; all other expected headers (`retry-after`, `x-github-request-id`,
    `x-ratelimit-*`, etc.) keep their fixture value assertions. The 0006/0008/0012 frozen bytes stay untouched and
    `OracleProvenanceTests.EveryScopedFileHasExactlyOneMatchingManifestEntry` stays green.
22. **`tests/Ghcp.HostTests/ChatParityTests.cs` (`UpstreamErrorBodyPassesThroughWithDiagnosticHeaders`)** and
    **`tests/Ghcp.HostTests/UpstreamFailureTests.cs`** (`UpstreamErrorStatusBodyAndDiagnosticsAreForwarded` (2
    argument rows), `InvalidSuccessfulBodyDoesNotLeakUpstreamDiagnostics` (5 argument rows),
    `InvalidTranslatedMessagesBodyDoesNotLeakUpstreamDiagnostics`): update assertions for correlation precedence.
    `ChatParityTests` calls `ChatCompletionsHandler.HandleAsync` on a bare `DefaultHttpContext` with no
    `RequestCorrelationMiddleware`, so its handler-level response `x-request-id` is absent (empty/missing); assert
    `response.Header("x-request-id")` is empty, skip `x-request-id` in the pass-through header loop, and never equal
    `upstream-request` (other headers `retry-after`, `x-github-request-id`, `x-ratelimit-remaining` stay asserted).
    `UpstreamFailureTests` runs the host middleware: response `x-request-id` is non-empty and equals the correlation id
    (caller value if supplied, else generated UUID), never the upstream fixture value (`mock-correlation-0001`,
    `invalid-body-request`, `translated-invalid-request`); other upstream diagnostics keep their existing
    pass-through/absence assertions.
23. **`src/Ghcp/Features/UpstreamDispatch/UpstreamFailureException.cs`** and
    **`src/Ghcp/Features/ResponsesResources/ResponsesResourcesHandler.cs`**: drop `x-request-id` from
    `UpstreamFailureException.CaptureDiagnostics` (`:131-139`) and from `ResponsesResourcesHandler.IsDiagnosticHeader`
    (`:352-356`, used by `CopyDiagnosticHeaders` `:329-356`) so upstream error envelopes and 2xx retrieve never copy the
    upstream diagnostic id; keep `retry-after`, `x-github-request-id` and `x-ratelimit-*` copying; existing test
    updates are pinned in items 21-22.

## Change log

- **Implementation review r2 (2026-12-27, PR #48 head fixes).** Restricted `LoopbackCorsMiddleware` to origin-form
  targets so asterisk-form `OPTIONS *` falls through to the 404 `not_found_error` path (preserving 0012
  `ResponsesResourcesEdgeTests`); replaced relaxed JSON encoding of unknown model targets with a JSON.stringify-
  equivalent char loop (lowercase `\u00xx`, raw DEL/U+2028/U+2029/non-BMP) and added control/emoji assertions; made
  the correlation async-scope test discriminating via an await-probing `SynchronizationContext` (old synchronous
  `return next` fails); added effect-ID length boundary rows at 128 kept / 129 dropped. Optional P3-4
  (`_dynamicKeyCount`) and P3-5 (parameter order) unchanged. Counts unchanged: 89 Codec + 62 Host = 151, 17
  mutations (o12 refreshed), 3 smoke checks.
- **Implementation review r1 (2026-12-27, PR #48 head fixes).** Merged current `origin/main` (`0b475503`). Enforced the binding dynamic-effect grammar with a pure char-loop and a 256-distinct dynamic-ID cap plus the fixed `lossy_dynamic_effects_capped` overflow bucket (store also revalidates grammar); added Codec negative/cap assertions and a Host unknown-property-name row. Removed dead `DashboardOverviewEnvelope`, `RequestErrorSanitizer.SanitizeProxyError`, `RequestConsoleLogWriter.WriteRecovery`, `RequestActivityStore.ActiveCount`, and the redundant AccountRegistry snapshot filter; kept `DashboardJsonSerializerContext` as the contract-named shared 0016b/0016c Kernel context and `DashboardQuotaCache.RefreshAsync` as the documented 0016c force-refresh extension point. Removed `GhcpRuntimeOptions.GitHubLogin` (legacy login now flows through `GhcpApplication.CreateAsync(legacyGitHubLogin)` and `RoutedLegacyRuntime.GitHubLogin`, keeping Section B/H no-new-option binding). Fixed `RequestCorrelationMiddleware` async scope disposal, JSON-quoted/quoted-target and first-repeated `?target=` handling in `DashboardModelsEndpoint`, and `[LoggerMessage]` Warning logging in monitor endpoint catch blocks. Recorded evidence deviations for o08 (rename keeps 35 definitions), o10 (Host proof observes middleware), o12 (actual early return in `LoopbackCorsMiddleware`), and guard-v2 `.trx` format. Counts unchanged: 89 Codec + 62 Host = 151, 17 mutations, 3 smoke checks.
- **2026-12-27 - Goal 0011 activation retarget (docs-only).** Replaced `until 0011` references with the split
  successors: 0011a supplies `ModelResolutionResult.Steps` as the single trace producer projected to
  `ObservedModelTransform` (`CONFIG_REWRITE`/`COMPACT` model effects, `MODEL_RESOLVE` family step) and populates
  `DashboardBehaviorInput` rewrites/compact; 0011b supplies `DashboardBehavior` parameter-handling/context
  management fields and `DashboardModels` `responsesParameterFilters`/`contextManagement`; 0011c makes
  `RecordFallbackActivity` consume the composed `PatchOutcome.ModelTrace`. No requirement, count or fixture changed.
- **Activation r3 (2026-12-27, contract lane; r3 review fixes folded into this contract).** Chose no-fixture-edit
  strategy: all 45 expected/oracle fixture files that pin upstream `x-request-id` (ErrorDialect 8,
  UpstreamRecovery/Route 30, ResponsesResources 7) and 0006/0008/0012 sha256 manifests stay byte-identical; updated
  the three fixture-driven test pins (`ErrorRouteTests`, `UpstreamRecoveryRouteTests`, `ResponsesResourcesTests`) to
  assert correlation-id precedence in test code; pinned `ResponsesResourcesHandler.IsDiagnosticHeader` exclusion and
  `RequestCorrelationMiddleware.OnStarting` write order; corrected `ChatParityTests` handler-level expectation
  (absent header, no middleware); moved fixture-driven suites out of "stay green unchanged" text; clarified
  `RequestConsoleLog` receives two writers and `Verbose` from Hosting (no `GhcpConfiguration` row). Row counts
  unchanged (89 Codec + 62 Host = 151), mutations 17, Size 11.75 h unchanged (r2 row B already priced
  precedence/test updates and r3 removes fixture editing).
- **Activation r2 (2026-12-27, contract lane; r2 review fixes folded into this contract).** Pinned correlation-id
  precedence Option A over upstream diagnostic `x-request-id` (parity: Elysia `mergeHeaders` keeps response headers
  over `set.headers`, `HTTPError` carries only `retry-after`; no probe shows ghc-proxy emits upstream id on these
  routes); added `RequestActivityRouteTests` precedence case (Host 61 -> 62), updated parity `diagnostic-headers`,
  Section H pins for `UpstreamFailureTests`/`ErrorRouteTests`/8 ErrorDialect expected fixtures/ChatParity, and
  `UpstreamFailureException` capture pin; completed final Section E rows (non-generative handlers -> RequestActivity,
  recovery edges, tier mapping in GenerativePipeline with o17 moved, DashboardOverview bearer/queue sources,
  DashboardModels input bool, DashboardBehavior live runtime delegate); fixed row D count, `HostFixture` stays
  detached, `RoutedHostApp` attaches registry only; Size 11.5 -> 11.75 h; counts 89 Codec + 62 Host (151).
- **Activation r1 (2026-12-27, contract lane, base `039b0e2f`; r1 review fixes folded into this contract).** Re-costed to **11.5 h**;
  split refresh/`DashboardMetadataRefresher`/identity delegate and contract export into new 0016c; moved the
  mutation Content-Type guard to 0016b (0016a has GET routes only); added ghcp-only `path` tier field + test row +
  mutation `o17`; resolved all hedged clauses and final slice edges (Kernel `DashboardWire`, guard edges, recovery
  edge); removed `LogRequests`; fixed anchors and references; dropped redundant canonical-ir/performance edit
  lines; counts 89 Codec + 61 Host (150), 17 mutations (`o01`-`o17`). Replaces the Provisional stub's unsplit
  scope.
