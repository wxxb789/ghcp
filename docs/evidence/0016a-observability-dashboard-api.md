# 0016a - Observability, correlation, CORS and dashboard monitor API evidence

Goal: `goals/0016a-observability-dashboard-api.md`.

## Done when

- Codec 89 + Host 62 = 151 targeted cases pass and the `count-thresholds.json` rows match the
  contract R-COUNTS table (15 rows).
- Base-red on `039b0e2f` (zero tests in every new class, exit 8), 17 mutation proofs (`o01`-`o17`),
  probes regenerate byte-identically, and the three `SmokeObservability.fs` checks pass on the
  published binary.

## Mutation proofs

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| o01 | `RequestActivityStore.cs` force failed classification false in `Complete` | `Ghcp.CodecTests.RequestActivityStoreTests.LateAbortDoesNotOverwriteFailed` | [red](0016a-observability-dashboard-api/mutations/o01.red.trx) | [green](0016a-observability-dashboard-api/mutations/o01.green.trx) | red |
| o02 | `RequestActivityStore.cs` remove duplicate request-id guard in `Start` | `Ghcp.CodecTests.RequestActivityStoreTests.DuplicateStartIsIgnored` | [red](0016a-observability-dashboard-api/mutations/o02.red.trx) | [green](0016a-observability-dashboard-api/mutations/o02.green.trx) | red |
| o03 | `RequestActivityStore.cs` complete stream-owned requests at header time | `Ghcp.HostTests.RequestActivityRouteTests.StreamRemainsActiveUntilStreamEnd` | [red](0016a-observability-dashboard-api/mutations/o03.red.trx) | [green](0016a-observability-dashboard-api/mutations/o03.green.trx) | red |
| o04 | `RequestActivityStore.cs` reclassify failed recent entry as aborted | `Ghcp.CodecTests.RequestActivityStoreTests.LateAbortDoesNotOverwriteFailed` | [red](0016a-observability-dashboard-api/mutations/o04.red.trx) | [green](0016a-observability-dashboard-api/mutations/o04.green.trx) | red |
| o05 | `RequestActivityStore.cs` `RecentRequestLimit = 257` | `Ghcp.CodecTests.RequestActivityStoreTests.RingHardCapExactly256NewestFirst` | [red](0016a-observability-dashboard-api/mutations/o05.red.trx) | [green](0016a-observability-dashboard-api/mutations/o05.green.trx) | red |
| o06 | `RequestErrorSanitizer.cs` store raw summary instead of `Unhandled proxy error` | `Ghcp.CodecTests.RequestActivitySanitizerTests.ErrorSummaryUnknownCollapsesToUnhandled` | [red](0016a-observability-dashboard-api/mutations/o06.red.trx) | [green](0016a-observability-dashboard-api/mutations/o06.green.trx) | red |
| o07 | `RequestEndpointClassifier.cs` retain dynamic response id instead of `:responseId` | `Ghcp.CodecTests.RequestActivitySanitizerTests.DynamicResponseEndpointsNormalized` | [red](0016a-observability-dashboard-api/mutations/o07.red.trx) | [green](0016a-observability-dashboard-api/mutations/o07.green.trx) | red |
| o08 | `RequestEffectCatalog.cs` drop `strategy.responses_chat_completions` definition | `Ghcp.CodecTests.RequestEffectCatalogTests.CatalogMatchesPinnedReferenceFixture` | [red](0016a-observability-dashboard-api/mutations/o08.red.trx) | [green](0016a-observability-dashboard-api/mutations/o08.green.trx) | red |
| o09 | `RequestEffectNormalizer.cs` drop `lossy_field_ignored:` dynamic effect | `Ghcp.CodecTests.RequestEffectCatalogTests.LossyFieldIgnoredPreservedAsDynamicEffect` | [red](0016a-observability-dashboard-api/mutations/o09.red.trx) | [green](0016a-observability-dashboard-api/mutations/o09.green.trx) | red |
| o10 | `RequestCorrelationMiddleware.cs` ignore caller header | `Ghcp.CodecTests.RequestCorrelationTests.CallerRequestIdPreservedAndInternalDistinct` | [red](0016a-observability-dashboard-api/mutations/o10.red.trx) | [green](0016a-observability-dashboard-api/mutations/o10.green.trx) | red |
| o11 | `LoopbackCorsPolicy.cs` skip loopback origin check | `Ghcp.HostTests.CorsRouteTests.ForeignOriginGetsNoGrant` | [red](0016a-observability-dashboard-api/mutations/o11.red.trx) | [green](0016a-observability-dashboard-api/mutations/o11.green.trx) | red |
| o12 | `LoopbackCorsPolicy.cs` drop protected-path early return | `Ghcp.HostTests.CorsRouteTests.ProtectedPathsGetNoCorsAndNoPreflight` | [red](0016a-observability-dashboard-api/mutations/o12.red.trx) | [green](0016a-observability-dashboard-api/mutations/o12.green.trx) | red |
| o13 | `DashboardAccessGuardFilter.cs` skip loopback hostname check | `Ghcp.HostTests.DashboardAccessGuardTests.ZeroAddressHostRejected` | [red](0016a-observability-dashboard-api/mutations/o13.red.trx) | [green](0016a-observability-dashboard-api/mutations/o13.green.trx) | red |
| o14 | `RequestActivityRecorder.cs` drop `response_failed` terminal error record | `Ghcp.HostTests.RequestActivityRouteTests.ResponsesTerminalFailureRecordedAsFailed` | [red](0016a-observability-dashboard-api/mutations/o14.red.trx) | [green](0016a-observability-dashboard-api/mutations/o14.green.trx) | red |
| o15 | `DashboardQuotaCache.cs` key quota cache by account name instead of runtime identity | `Ghcp.CodecTests.DashboardQuotaCacheTests.SameNameReplacementHasSeparateCache` | [red](0016a-observability-dashboard-api/mutations/o15.red.trx) | [green](0016a-observability-dashboard-api/mutations/o15.green.trx) | red |
| o16 | `RequestConsoleLogWriter.cs` log 2xx unconditionally | `Ghcp.HostTests.RequestConsoleLogTests.SuccessLoggedOnlyAtDebug` | [red](0016a-observability-dashboard-api/mutations/o16.red.trx) | [green](0016a-observability-dashboard-api/mutations/o16.green.trx) | red |
| o17 | `GenerativePipelineRunner.Activity.cs` drop mapping of `PassthroughTier` to `ObservedRequestPath` | `Ghcp.HostTests.RequestActivityRouteTests.TierPathFollowsPassthroughDecision` | [red](0016a-observability-dashboard-api/mutations/o17.red.trx) | [green](0016a-observability-dashboard-api/mutations/o17.green.trx) | red |
