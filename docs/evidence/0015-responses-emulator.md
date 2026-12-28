# Goal 0015 — Responses official emulator implementation evidence

Implementation branch: `feat/0015-responses-emulator-impl`; base `origin/main` `880d6d8e`
(PR #54 0019b merged). Reference checkout: ghc-proxy `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` at
`Q:/.tools/temp/ghc-proxy-ee0b3d56` (clean).

## Regeneration

Probes live in `docs/evidence/0015-responses-emulator/probes/` and run with Bun 1.5.0, no live
upstream:

```text
bun docs/evidence/0015-responses-emulator/probes/generate-emulator-oracles.ts
bun docs/evidence/0015-responses-emulator/probes/parse-emulator-tables.ts
bun docs/evidence/0015-responses-emulator/probes/claim-fixtures.ts
NODE_PATH=Q:/.tools/temp/node_modules bun docs/evidence/0015-responses-emulator/probes/check-generators.ts
bun docs/evidence/0015-responses-emulator/probes/parse-mutation-plan.ts
```

- `generate-emulator-oracles.ts` drives the pinned reference `prepareEmulatorRequest`,
  `decorateStoredResponse`, `persistEmulatorResponse`, `getStoredResponseOrThrow`,
  `listStoredInputItemsOrThrow`, `deleteStoredResponseOrThrow`, `estimateEmulatorInputTokens`
  and the state module under `setSystemTime`, with `node:crypto.randomUUID` stubbed to a per-case
  deterministic sequence so fresh conversation ids are byte-stable; writes the four Codec
  `.oracle.json` files and a manifest pinning `ghcProxyCommit`/`ghcProxyClean`/`bunVersion` and
  file SHA-256s.
- `parse-emulator-tables.ts` parses the goal R-COUNTS table and the prepare/decorate/resource/
  input-tokens/Host row tables with mdast + GFM; writes `matrix-rows.oracle.json`,
  `count-thresholds.oracle.json` and `count-thresholds.json`.
- `claim-fixtures.ts` claims every file under both `Fixtures/ResponsesEmulator` roots with
  SHA-256 and records `oracleSource` in `fixtures.manifest.json`.
- `check-generators.ts` records the generator/parser import and call closure in
  `generators.check.json`.
- `parse-mutation-plan.ts` parses the goal mutation table and this document's mutation table into
  `mutation-plan.json`.

No `oracle-regen --check` is added for 0015; probes are deterministic and byte-stable on re-run
(two consecutive full runs produced identical fixture/probe manifests).

## Filtered counts

Committed in `docs/evidence/0015-responses-emulator/count-thresholds.json` (12 rows; Codec 95 +
Host 27 = 122) and enforced by the `Capture Goal 0015 filtered test counts` step in
`.github/workflows/ci.yml` after the 0019b capture step.

| Class | Project | Threshold |
|---|---|---:|
| `ResponsesEmulatorStateTests` | `Ghcp.CodecTests` | 16 |
| `ResponsesEmulatorPrepareTests` | `Ghcp.CodecTests` | 25 |
| `ResponsesEmulatorDecorateTests` | `Ghcp.CodecTests` | 14 |
| `ResponsesEmulatorResourcesTests` | `Ghcp.CodecTests` | 13 |
| `ResponsesEmulatorInputTokensTests` | `Ghcp.CodecTests` | 12 |
| `ResponsesEmulatorSelectionTests` | `Ghcp.CodecTests` | 8 |
| `ResponsesEmulatorProvenanceTests` | `Ghcp.CodecTests` | 3 |
| `ResponsesEmulatorThresholdsTests` | `Ghcp.CodecTests` | 1 |
| `ResponsesEmulatorMutationPlanTests` | `Ghcp.CodecTests` | 1 |
| `ResponsesEmulatorMatrixCoverageTests` | `Ghcp.CodecTests` | 2 |
| `ResponsesEmulatorParityTests` | `Ghcp.HostTests` | 25 |
| `ResponsesEmulatorConfigTests` | `Ghcp.HostTests` | 2 |

Local head targeted runs: Codec 95/95 and Host 27/27 after mutation-plan generation.

## Pending-key re-pin (H1)

On base `880d6d8e`, PR #54 (0019b core) is merged, so `m365` is also `AppliedInThisBuild: true`.
After both 0015 registry entries flip to `AppliedInThisBuild: true`, no pending key remains for the
H1 fixtures carrying `responsesOfficialEmulator`, `upstreamQueueConcurrency` and the valid
`m365` object shape `{"m365":{"endpoint":"https://delve.office.com/api"}}`. The three tests assert
the registry-derived pending list (empty), and
`ResponsesEmulatorSelectionTests.RegistryKeysAreAppliedWithOwner0015AndNotPending` asserts the same
with `m365Pending == !m365Applied`.

## Smoke

`docs/evidence/0015-responses-emulator/smoke-expected.json` lists the three cases in
`SmokeResponsesEmulator.fs`:

- `emulator-create-continuation-local-resources`
- `emulator-stream-and-bridge-cells`
- `emulator-default-off-passthrough`

Local head smoke (`dotnet fsi build.fsx smoke --json artifacts/0015/smoke.json`): `ok: true`, all
three emulator checks `pass` (stream retrieve uses the stabilized `response.created` id; Messages
cell request carries `max_output_tokens:128` for the mock catalog's messages-only model).

## Mutation proofs

Each recorded pair is one changed physical line on commit
`1ac9b7f0af5343496a952a382fbc2c2d76011494`, restored byte-for-byte before the green run. Every
row cites a class-scoped TUnit TRX with `--output detailed`; red fails the cited test, green passes
the same class cleanly, and all 19 planned mutations are `caught`.

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| e001 | `src/Ghcp/Features/GhcpConfiguration/GhcpConfigFile.cs:57` — `EffectiveResponsesOfficialEmulator` default `false` -> `true` | `Ghcp.HostTests.ResponsesEmulatorConfigTests.DefaultConfigKeepsStatelessPassthrough` | [red](0015-responses-emulator/mutations/e001.red.trx) | [green](0015-responses-emulator/mutations/e001.green.trx) | red |
| e002 | `src/Ghcp/Features/GhcpConfiguration/GhcpConfigFile.cs:75` — `EffectiveResponsesOfficialEmulatorTtlSeconds` default `14400` -> `60` | `Ghcp.CodecTests.ResponsesEmulatorSelectionTests.ConfigDefaultsAreOffAndFourHourTtl` | [red](0015-responses-emulator/mutations/e002.red.trx) | [green](0015-responses-emulator/mutations/e002.green.trx) | red |
| e003 | `src/Ghcp/Features/GhcpConfiguration/GhcpConfigKeyRegistry.cs:104` — `responsesOfficialEmulator` applied flag `true` -> `false` | `Ghcp.CodecTests.ResponsesEmulatorSelectionTests.RegistryKeysAreAppliedWithOwner0015AndNotPending` | [red](0015-responses-emulator/mutations/e003.red.trx) | [green](0015-responses-emulator/mutations/e003.green.trx) | red |
| e004 | `src/Ghcp/Features/WireSelection/WireSelector.cs:86` — native `/responses` branch always selects `PassthroughPatched` | `Ghcp.CodecTests.ResponsesEmulatorSelectionTests.EmulatorOnNativeResponsesModelSelectsTranslatedTier` | [red](0015-responses-emulator/mutations/e004.red.trx) | [green](0015-responses-emulator/mutations/e004.green.trx) | red |
| e005 | `src/Ghcp/Features/ResponsesEmulator/ResponsesEmulatorRequests.cs:150` — background rejection returns normally | `Ghcp.CodecTests.ResponsesEmulatorPrepareTests.PrepareCaseMatchesReference(error-background-true)` | [red](0015-responses-emulator/mutations/e005.red.trx) | [green](0015-responses-emulator/mutations/e005.green.trx) | red |
| e006 | `src/Ghcp/Features/ResponsesEmulator/ResponsesEmulatorRequests.cs:224` — unknown `previous_response_id` throw -> `null` | `Ghcp.CodecTests.ResponsesEmulatorPrepareTests.PrepareCaseMatchesReference(error-unknown-previous-response-id)` | [red](0015-responses-emulator/mutations/e006.red.trx) | [green](0015-responses-emulator/mutations/e006.green.trx) | red |
| e007 | `src/Ghcp/Features/ResponsesEmulator/ResponsesEmulatorRequests.cs:235` — unknown `conversation` throw -> empty object | `Ghcp.CodecTests.ResponsesEmulatorPrepareTests.PrepareCaseMatchesReference(error-unknown-conversation)` | [red](0015-responses-emulator/mutations/e007.red.trx) | [green](0015-responses-emulator/mutations/e007.green.trx) | red |
| e008 | `src/Ghcp/Features/ResponsesEmulator/ResponsesEmulatorRequests.cs:277` — continuation history drops converted output items | `Ghcp.CodecTests.ResponsesEmulatorPrepareTests.PrepareCaseMatchesReference(continuation-previous-response-id)` | [red](0015-responses-emulator/mutations/e008.red.trx) | [green](0015-responses-emulator/mutations/e008.green.trx) | red |
| e009 | `src/Ghcp/Features/ResponsesEmulator/ResponsesEmulatorRequests.cs:176` — `store` is not removed from the expanded payload | `Ghcp.CodecTests.ResponsesEmulatorPrepareTests.PrepareCaseMatchesReference(upstream-removes-state-fields)` | [red](0015-responses-emulator/mutations/e009.red.trx) | [green](0015-responses-emulator/mutations/e009.green.trx) | red |
| e010 | `src/Ghcp/Features/ResponsesEmulator/ResponsesEmulatorRequests.cs:163` — `shouldStore` defaults to `false` | `Ghcp.CodecTests.ResponsesEmulatorPrepareTests.PrepareCaseMatchesReference(store-absent-defaults-true)` | [red](0015-responses-emulator/mutations/e010.red.trx) | [green](0015-responses-emulator/mutations/e010.green.trx) | red |
| e011 | `src/Ghcp/Features/ResponsesEmulator/ResponsesEmulatorRequests.cs:198` — decoration `previous_response_id` becomes `null` | `Ghcp.CodecTests.ResponsesEmulatorDecorateTests.CaseMatchesReference(decorate-all-fields)` | [red](0015-responses-emulator/mutations/e011.red.trx) | [green](0015-responses-emulator/mutations/e011.green.trx) | red |
| e012 | `src/Ghcp/Features/ResponsesEmulator/ResponsesEmulatorRequests.cs:67` — persistence skips `SetInputItems` | `Ghcp.CodecTests.ResponsesEmulatorDecorateTests.CaseMatchesReference(persist-stores-response-conversation-head-and-input-items)` | [red](0015-responses-emulator/mutations/e012.red.trx) | [green](0015-responses-emulator/mutations/e012.green.trx) | red |
| e013 | `src/Ghcp/Features/ResponsesEmulator/ResponsesEmulatorState.cs:442` — expiry boundary `<=` -> `<` | `Ghcp.CodecTests.ResponsesEmulatorStateTests.EntriesExpireAtTtlBoundaryAndReadDeletesThem` | [red](0015-responses-emulator/mutations/e013.red.trx) | [green](0015-responses-emulator/mutations/e013.green.trx) | red |
| e014 | `src/Ghcp/Features/ResponsesEmulator/ResponsesEmulatorState.cs:340` — cap check `<` -> `<=` (allows cap + 1) | `Ghcp.CodecTests.ResponsesEmulatorStateTests.CapEvictsOldestExpiryFromLargestMap` | [red](0015-responses-emulator/mutations/e014.red.trx) | [green](0015-responses-emulator/mutations/e014.green.trx) | red |
| e015 | `src/Ghcp/Features/ResponsesEmulator/ResponsesEmulatorState.cs:38` — sweep period 60 s -> 600 s | `Ghcp.CodecTests.ResponsesEmulatorStateTests.SweepArmsLazilyOnFirstWriteAndPrunesEverySixtySeconds` | [red](0015-responses-emulator/mutations/e015.red.trx) | [green](0015-responses-emulator/mutations/e015.green.trx) | red |
| e016 | `src/Ghcp/Features/GenerativePipeline/ResponsesChatBridgeRequest.cs:37` — bridge Chat store rule no longer waived when emulator-prepared | `Ghcp.HostTests.ResponsesEmulatorParityTests.BridgeChatCellAcceptsStoreTrueDecoratesAndPersists` | [red](0015-responses-emulator/mutations/e016.red.trx) | [green](0015-responses-emulator/mutations/e016.green.trx) | red |
| e017 | `src/Ghcp/Features/GenerativePipeline/ResponsesMessagesRequest.cs:39` — bridge Messages store rule no longer waived when emulator-prepared | `Ghcp.HostTests.ResponsesEmulatorParityTests.BridgeMessagesCellAcceptsStoreTrueDecoratesAndPersists` | [red](0015-responses-emulator/mutations/e017.red.trx) | [green](0015-responses-emulator/mutations/e017.green.trx) | red |
| e018 | `src/Ghcp/Features/ResponsesResources/ResponsesResourcesHandler.cs:106` — local retrieve branch disabled | `Ghcp.HostTests.ResponsesEmulatorParityTests.CreatePersistsAndRetrievesResponse` | [red](0015-responses-emulator/mutations/e018.red.trx) | [green](0015-responses-emulator/mutations/e018.green.trx) | red |
| e019 | `src/Ghcp/Features/ResponsesEmulator/ResponsesEmulatorRequests.cs:136` — `input_tokens` drops continuation history | `Ghcp.CodecTests.ResponsesEmulatorInputTokensTests.CaseMatchesReference(continuation-previous-response-id)` | [red](0015-responses-emulator/mutations/e019.red.trx) | [green](0015-responses-emulator/mutations/e019.green.trx) | red |

## Design and constraints

- Implementation review r1 fixes: dashboard-added runtimes use the shared
  `RoutedAccountStartup.CreateEmulator` factory, and `AccountRegistry.RemoveAccountAsync` disposes the removed
  runtime's emulator state after the removal commits (stopping its sweep timer and clearing entries); dead
  `CurrentInputFromRoot`/`PruneExpired`/`Settings.Enabled`/`Prepare` parameters were removed, the frame-pipeline
  parse options were hoisted, and the ResponsesEmulator `.sse` fixtures joined the EOF-whitespace `.gitattributes`
  rule. Host regression method `DashboardAddedAccountUsesEmulatorAndRemovalDisposesState` covers dashboard add,
  prepare/decorate/persist, local 404, and removal disposal; counts are now Codec 95 + Host 27 = 122.
- The emulator is a default-off per-runtime in-memory state (`ResponsesEmulatorState`): six ordered
  TTL-bound maps, lazy 60 s sweep timer via `TimeProvider`, 10,000-entry cap pruning expired entries
  before evicting the oldest expiry from the largest map, deletion tombstones, conversation heads.
- `ResponsesEmulatorRequests` owns request preparation, continuation resolution, output-to-input
  conversion, decoration inputs, effective-input extraction and persistence. `ResponsesEmulatorResources`
  owns local retrieve/list/delete/input_tokens; `ResponsesEmulatorTokenCounter` reuses
  `JsJsonWriter.Stringify` and `TokenCounter.SelectEncoding` (o200k default, p50k/r50k fallback).
- The runner prepares/rescans the expanded payload before model resolution, selects the translated
  tier on native `/responses` when the emulator is on, attaches the served attempt's effective input
  (including fallback targets), decorates native non-stream/stream frames and bridge/messages
  responses, and persists once on terminal responses. Bridge Chat/Messages store rules are waived
  only when `emulatorPrepared`.
- No new package, CLI flag, env var, route, slice guard, self-test case or mock scenario change.
  No `OperatingSystem.Is*` outside `Platform/`. New files stay under the 800-line hand-written cap.
- `docs/design/parity-matrix.md` edits refreshed the pinned input SHA-256 in the existing 0011a,
  0011b and 0011c probe manifests (same practice as PR #54); their provenance suites pass.
- `docs/design/performance.md` is unchanged: no new scenario, emulator default off, state tests use
  `FakeTimeProvider` and no sleeps.
