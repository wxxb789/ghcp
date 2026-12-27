# 0016a - Observability, correlation, CORS and dashboard monitor API evidence

Goal: `goals/0016a-observability-dashboard-api.md`.

## Done when

- Codec 89 + Host 62 = 151 targeted cases pass and the `count-thresholds.json` rows match the
  contract R-COUNTS table (15 rows).
- Base-red on `2f22c9a2` (the branch start; code identical to contract base `039b0e2f`; zero tests in every new class, exit 8), 17 mutation proofs (`o01`-`o17`),
  probes regenerate byte-identically, and the three `SmokeObservability.fs` checks pass on the
  published binary.

## Deviations and review resolutions (r1, 2026-12-27)

- **o08**: the mutation renames the `strategy.responses_chat_completions` definition id instead of dropping it, because dropping one catalog entry would change the 35-definition cardinality contract; renaming is a single physical-line edit that fails the exact catalog fixture test.
- **o10**: the proof test is Host `RequestActivityRouteTests.UpstreamDiagnosticRequestIdReplacedByCorrelationOnErrorAndLocal500`; Codec `RequestCorrelationTests.CallerRequestIdPreservedAndInternalDistinct` calls `RequestCorrelation.Create` directly and cannot observe the middleware response header.
- **o12**: the mutation changes the actual protected-path early return in `LoopbackCorsMiddleware.cs`; `LoopbackCorsPolicy.IsProtectedPath` is a pure predicate that does not independently gate CORS without the middleware call.
- **Evidence log format**: schema-2 JSON descriptors plus class-scoped red/green `.trx` logs follow `.harness/EvidenceGuard.fs` (v2) and the merged 0013b precedent; AGENTS prose mentioning `.txt` is outdated.
- **Dynamic effect hardening**: `RequestEffectNormalizer` enforces the exact grammar and `RequestActivityStore` revalidates it; distinct dynamic IDs are capped at 256 per store with overflow collapsed into `lossy_dynamic_effects_capped`. This is recorded in the goal effect mapping, parity matrix (`lossy-counted`), and security docs; test counts are unchanged.
- **Dead code and extension points**: removed `DashboardOverviewEnvelope`, `RequestErrorSanitizer.SanitizeProxyError`, `RequestConsoleLogWriter.WriteRecovery`, `RequestActivityStore.ActiveCount`, the redundant snapshot `Where`, and `GhcpRuntimeOptions.GitHubLogin` (legacy login now crosses `GhcpApplication.CreateAsync(..., legacyGitHubLogin)` into `RoutedLegacyRuntime.GitHubLogin`). `DashboardJsonSerializerContext` is retained as the contract-named shared Kernel context for 0016b/0016c shared DTO serialization and `DashboardQuotaCache.RefreshAsync` as the documented 0016c force-refresh extension point.

## Deviations and review resolutions (r2, 2026-12-27)

- **LoopbackCors target form (P1-1)**: `LoopbackCorsMiddleware` applies its policy only when `Request.Path.Value` starts with `/`; empty/non-origin-form targets such as asterisk-form `OPTIONS *` fall through to routing, which returns 404 `not_found_error` with no CORS headers. This preserves 0012 `ResponsesResourcesEdgeTests.KestrelEncodedSlashesAndWrongMethodsMatchElysiaRoutes`; the existing `CorsRouteTests.PublicPreflightReturns204WithFallbackAndEchoedHeaders` row also sends an asterisk-form TestServer request and asserts 404 `not_found_error` with no ACAO/Vary.
- **Exact JSON.stringify unknownTarget quoting (P3-1)**: `DashboardModelsEndpoint.QuoteJsonString` uses a char loop matching JSON.stringify (short escapes for `\b\f\n\r\t`, lowercase `\u00xx` for other C0, raw U+007F/U+2028/U+2029/non-BMP); the existing `DashboardMonitorRouteTests.ModelsTargetParameterSelectsOtherAndRejectsUnknown` row adds control/emoji cases.
- **Discriminating async correlation proof (P3-2)**: the existing `RequestActivityRouteTests.UpstreamDiagnosticRequestIdReplacedByCorrelationOnErrorAndLocal500` row now uses an await-probing `SynchronizationContext` plus bound-in-next/restored-after assertions; it fails against a synchronous `return next(context)` implementation locally.
- **Effect-ID length boundary (P3-3)**: the existing `RequestEffectCatalogTests.InvalidAndOverlongEffectsAreDropped` row pins 128 characters kept and 129 dropped.
- **Optional P3-4/P3-5**: unchanged (`CountDynamicKeys` rescans remain bounded at ~292 keys and the strict 256 cap is enforced; the trailing optional `legacyGitHubLogin` parameter is left for source simplicity and already covered by static caller audit).

## Mutation proofs

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| o01 | `src/Ghcp/Features/RequestActivity/RequestActivityStore.cs:291` — force failed classification false in `Complete` | `Ghcp.CodecTests.RequestActivityStoreTests.LateAbortDoesNotOverwriteFailed` | [red](0016a-observability-dashboard-api/mutations/o01.red.trx) | [green](0016a-observability-dashboard-api/mutations/o01.green.trx) | red |
| o02 | `src/Ghcp/Features/RequestActivity/RequestActivityStore.cs:49` — remove duplicate request-id guard in `Start` | `Ghcp.CodecTests.RequestActivityStoreTests.DuplicateStartIsIgnored` | [red](0016a-observability-dashboard-api/mutations/o02.red.trx) | [green](0016a-observability-dashboard-api/mutations/o02.green.trx) | red |
| o03 | `src/Ghcp/Features/RequestActivity/RequestActivityStore.cs:281` — complete stream-owned requests at header time | `Ghcp.HostTests.RequestActivityRouteTests.StreamRemainsActiveUntilStreamEnd` | [red](0016a-observability-dashboard-api/mutations/o03.red.trx) | [green](0016a-observability-dashboard-api/mutations/o03.green.trx) | red |
| o04 | `src/Ghcp/Features/RequestActivity/RequestActivityStore.cs:265` — reclassify failed recent entry as aborted | `Ghcp.CodecTests.RequestActivityStoreTests.LateAbortDoesNotOverwriteFailed` | [red](0016a-observability-dashboard-api/mutations/o04.red.trx) | [green](0016a-observability-dashboard-api/mutations/o04.green.trx) | red |
| o05 | `src/Ghcp/Features/RequestActivity/RequestActivityStore.cs:8` — `RecentRequestLimit = 257` | `Ghcp.CodecTests.RequestActivityStoreTests.RingHardCapExactly256NewestFirst` | [red](0016a-observability-dashboard-api/mutations/o05.red.trx) | [green](0016a-observability-dashboard-api/mutations/o05.green.trx) | red |
| o06 | `src/Ghcp/Features/RequestActivity/RequestErrorSanitizer.cs:94` — store raw summary instead of `Unhandled proxy error` | `Ghcp.CodecTests.RequestActivitySanitizerTests.ErrorSummaryUnknownCollapsesToUnhandled` | [red](0016a-observability-dashboard-api/mutations/o06.red.trx) | [green](0016a-observability-dashboard-api/mutations/o06.green.trx) | red |
| o07 | `src/Ghcp/Features/RequestActivity/RequestEndpointClassifier.cs:82` — retain dynamic response id instead of `:responseId` | `Ghcp.CodecTests.RequestActivitySanitizerTests.DynamicResponseEndpointsNormalized` | [red](0016a-observability-dashboard-api/mutations/o07.red.trx) | [green](0016a-observability-dashboard-api/mutations/o07.green.trx) | red |
| o08 | `src/Ghcp/Features/RequestActivity/RequestEffectCatalog.cs:20` — replace the `strategy.responses_chat_completions` definition id | `Ghcp.CodecTests.RequestEffectCatalogTests.CatalogMatchesPinnedReferenceFixture` | [red](0016a-observability-dashboard-api/mutations/o08.red.trx) | [green](0016a-observability-dashboard-api/mutations/o08.green.trx) | red |
| o09 | `src/Ghcp/Features/RequestActivity/RequestEffectNormalizer.cs:82` — reject `lossy_field_ignored:` dynamic effect | `Ghcp.CodecTests.RequestEffectCatalogTests.LossyFieldIgnoredPreservedAsDynamicEffect` | [red](0016a-observability-dashboard-api/mutations/o09.red.trx) | [green](0016a-observability-dashboard-api/mutations/o09.green.trx) | red |
| o10 | `src/Ghcp/Features/RequestCorrelation/RequestCorrelationMiddleware.cs:22` — ignore caller `x-request-id` header | `Ghcp.HostTests.RequestActivityRouteTests.UpstreamDiagnosticRequestIdReplacedByCorrelationOnErrorAndLocal500` | [red](0016a-observability-dashboard-api/mutations/o10.red.trx) | [green](0016a-observability-dashboard-api/mutations/o10.green.trx) | red |
| o11 | `src/Ghcp/Features/LoopbackCors/LoopbackCorsPolicy.cs:41` — skip loopback origin check | `Ghcp.HostTests.CorsRouteTests.ForeignOriginGetsNoGrant` | [red](0016a-observability-dashboard-api/mutations/o11.red.trx) | [green](0016a-observability-dashboard-api/mutations/o11.green.trx) | red |
| o12 | `src/Ghcp/Features/LoopbackCors/LoopbackCorsMiddleware.cs:14` — disable protected-path early return after target-form guard | `Ghcp.HostTests.CorsRouteTests.ProtectedPathsGetNoCorsAndNoPreflight` | [red](0016a-observability-dashboard-api/mutations/o12.red.trx) | [green](0016a-observability-dashboard-api/mutations/o12.green.trx) | red |
| o13 | `src/Ghcp/Features/DashboardAccessGuard/DashboardAccessGuardFilter.cs:26` — skip loopback hostname check | `Ghcp.HostTests.DashboardAccessGuardTests.ZeroAddressHostRejected` | [red](0016a-observability-dashboard-api/mutations/o13.red.trx) | [green](0016a-observability-dashboard-api/mutations/o13.green.trx) | red |
| o14 | `src/Ghcp/Features/RequestActivity/RequestActivityRecorder.cs:62` — drop `response_failed` terminal error record | `Ghcp.HostTests.RequestActivityRouteTests.ResponsesTerminalFailureRecordedAsFailed` | [red](0016a-observability-dashboard-api/mutations/o14.red.trx) | [green](0016a-observability-dashboard-api/mutations/o14.green.trx) | red |
| o15 | `src/Ghcp/Features/DashboardOverview/DashboardQuotaCache.cs:106` — key quota cache by account name instead of runtime identity | `Ghcp.CodecTests.DashboardQuotaCacheTests.SameNameReplacementHasSeparateCache` | [red](0016a-observability-dashboard-api/mutations/o15.red.trx) | [green](0016a-observability-dashboard-api/mutations/o15.green.trx) | red |
| o16 | `src/Ghcp/Features/RequestConsoleLog/RequestConsoleLogWriter.cs:31` — log 2xx unconditionally | `Ghcp.HostTests.RequestConsoleLogTests.SuccessLoggedOnlyAtDebug` | [red](0016a-observability-dashboard-api/mutations/o16.red.trx) | [green](0016a-observability-dashboard-api/mutations/o16.green.trx) | red |
| o17 | `src/Ghcp/Features/GenerativePipeline/GenerativePipelineRunner.Activity.cs:87` — drop mapping of `PassthroughTier` to `ObservedRequestPath` | `Ghcp.HostTests.RequestActivityRouteTests.TierPathFollowsPassthroughDecision` | [red](0016a-observability-dashboard-api/mutations/o17.red.trx) | [green](0016a-observability-dashboard-api/mutations/o17.green.trx) | red |

## Base-red proofs

The branch starts at `2f22c9a2` (contract activation; code identical to the contract base `039b0e2f`).
Every new class filter exits 8 on the base with a zero-test TRX (`Counters/@total = 0`) under
`artifacts/0016a/base/` (`base-<class>.trx`, 15 files): `RequestActivityStoreTests`,
`RequestActivitySanitizerTests`, `RequestEffectCatalogTests`, `RequestCorrelationTests`,
`DashboardQuotaCacheTests`, `DashboardModelsProjectionTests`, `DashboardBehaviorProjectionTests`,
`DashboardMonitorThresholdsTests`, `DashboardMonitorMutationPlanTests`,
`DashboardMonitorProvenanceTests`, `RequestActivityRouteTests`, `RequestConsoleLogTests`,
`CorsRouteTests`, `DashboardAccessGuardTests` and `DashboardMonitorRouteTests`.
`dotnet fsi build.fsx smoke --json artifacts/0016a/base/smoke.json` on the base exits 0 with
`ok: true`, 52 checks and none of the three `Goal 0016a ...` check names.

## Head verification

| Class | Project | Passed | Threshold |
|---|---|---|---|
| `RequestActivityStoreTests` | `Ghcp.CodecTests` | 22 | 22 |
| `RequestActivitySanitizerTests` | `Ghcp.CodecTests` | 14 | 14 |
| `RequestEffectCatalogTests` | `Ghcp.CodecTests` | 12 | 12 |
| `RequestCorrelationTests` | `Ghcp.CodecTests` | 8 | 8 |
| `DashboardQuotaCacheTests` | `Ghcp.CodecTests` | 10 | 10 |
| `DashboardModelsProjectionTests` | `Ghcp.CodecTests` | 12 | 12 |
| `DashboardBehaviorProjectionTests` | `Ghcp.CodecTests` | 8 | 8 |
| `DashboardMonitorThresholdsTests` | `Ghcp.CodecTests` | 1 | 1 |
| `DashboardMonitorMutationPlanTests` | `Ghcp.CodecTests` | 1 | 1 |
| `DashboardMonitorProvenanceTests` | `Ghcp.CodecTests` | 1 | 1 |
| `RequestActivityRouteTests` | `Ghcp.HostTests` | 18 | 18 |
| `RequestConsoleLogTests` | `Ghcp.HostTests` | 10 | 10 |
| `CorsRouteTests` | `Ghcp.HostTests` | 9 | 9 |
| `DashboardAccessGuardTests` | `Ghcp.HostTests` | 11 | 11 |
| `DashboardMonitorRouteTests` | `Ghcp.HostTests` | 14 | 14 |

Codec total 89, Host total 62 (151). All 17 mutation proofs are `caught`: o01-o11 and
o13-o17 on commit `29c2c3213423ffc07cf66d2a2e22e6c0edcb18d3`, and o12 refreshed on commit
`2c21d5468fc438e95021f6ea3a22b04cbae66add` after the origin-form CORS fix, each with
class-scoped red/green TRX logs; the four probes regenerate byte-identically (`check-generators.ts`
reports `probes: 4`). Head verification on commit `2c21d546`: `dotnet build Ghcp.slnx -c Release`
(0 warnings, 0 errors), `dotnet format Ghcp.slnx --verify-no-changes --no-restore` (pass), targeted
filters (151 pass), regression suites (`OracleProvenanceTests` 5, `CodecTestTimeoutPolicyTests` 1,
`ErrorRouteTests` 33, `UpstreamRecoveryRouteTests` 77, `ResponsesResourcesTests` 61,
`ChatParityTests` 46, `UpstreamFailureTests` 10, `HostTestTimeoutPolicyTests` 1,
`CrossWireReachOffTests` 3), full `gate --group tests` `test` check PASS
(`codec: 6150 tests, 0 failed`; `host: 1215 tests, 0 failed`; 0 egress violations), `smoke` PASS
(58 checks, the three `Goal 0016a ...` checks `pass`), `test-egress` PASS (30 cases), and
`deprecated-field-guard-captures` PASS (601 test + 3 smoke capture files). Local `test --aot` ran
JIT 6150 (6149 passed, 1 skipped, 0 failed) and AOT 6150 (6149 passed, 1 skipped, 0 failed); the
gate `test-aot` check remains local-only red because the non-elevated Windows skip
`NativeDirectoryOwnedByAnotherSidIsRefusedNeverAdopted` is `NotExecuted` in TRX (CI win-x64 runs
elevated). Evidence-guard and the harness guard set (0 findings) pass after review fixes and merge
of `origin/main` (`0b475503`); `dotnet fsi build.fsx smoke --json artifacts/smoke.json` is
`ok: true`, 58 checks, three 0016a checks `pass` (win-x64).
The S1 before/after macro benchmark (3 × 10,000 requests, 1,000 warmup, concurrency 1, win-x64; before `2f22c9a2`, after `9432c913`, clean checkouts) is stored under `bench/`: p50 404.05 → 416.10 us (+12.05 us, threshold 40.41), p99 617.70 → 638.70 us (+21.00 us, threshold 61.77), `compare: no regression`.
