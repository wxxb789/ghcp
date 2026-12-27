# Goal 0011c — Cross-wire overload fallback implementation evidence

Implementation PR: #52 (`feat/0011c-cross-wire-overload-fallback`).

Goal 0011c makes overload-fallback eligibility a selection-based decision per client protocol,
drops the 0012 reach-off override for passthrough Chat sources, re-selects and re-encodes the
pristine request on the target wire, appends one `OVERLOAD_FALLBACK` step to the source trace and
removes the temporary `overload-fallback-cross-wire-pending` delta. Base commit:
`984df9ab88aca67e01b161b67c0d37f661e83bb0` (the merged 0011a commit, PR #50). The pinned
ghc-proxy checkout is `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` at
`Q:/.tools/temp/ghc-proxy-ee0b3d56` (clean status verified by `parse-reference-fallback.ts`).

## Regeneration

Probes under this directory use Bun 1.5.0 and the TypeScript compiler API from the pinned checkout;
no live upstream is contacted. Commands were run from the repository root:

```text
bun docs/evidence/0011c-cross-wire-overload-fallback/probes/parse-cross-wire-fallback-tables.ts
bun docs/evidence/0011c-cross-wire-overload-fallback/probes/parse-reference-fallback.ts
bun docs/evidence/0011c-cross-wire-overload-fallback/probes/claim-fixtures.ts
bun docs/evidence/0011c-cross-wire-overload-fallback/probes/check-generators.ts
```

`parse-cross-wire-fallback-tables.ts` parses the contract's R-COUNTS and mutation-plan tables with
mdast + GFM into `probes/count-thresholds.oracle.json`, `probes/mutation-plan.json` and
`probes/matrix-rows.oracle.json`, copies the thresholds to `count-thresholds.json` and verifies the
removed delta row is absent from `docs/design/parity-matrix.md`. `parse-reference-fallback.ts`
reads the nine pinned ghc-proxy fallback/routing files, verifies the pinned commit and file hashes,
and emits `probes/reference-fallback.oracle.json` (eligibility reasons, the `json_object` bridge
exemption, and the single-dispatch/retry-pin/disclosure rules) with a manifest recording
`ghcProxyCommit`, `ghcProxyClean` and the pinned hashes. `claim-fixtures.ts` hashes both fixture
files under `tests/Ghcp.CodecTests/Fixtures/GenerativePipeline/CrossWireFallback` into
`probes/fixtures.manifest.json`, emits one manifest per fixture oracle (`eligibility-cases.manifest.json`,
`trace-cases.manifest.json`) plus `claim-fixtures.manifest.json`, and records the frozen 0012
`OverloadFallback/eligibility.oracle.json` hash
`a00adb4d72ed47d8c43d9d9ee899a34ae27c004ea555d04beb1b1cc709cab8a2` (unchanged).
`check-generators.ts` records the four probe scripts' import/call closure in
`probes/generators.check.json`. Re-running all four probes produced byte-identical outputs.
Removing the `overload-fallback-cross-wire-pending` delta row also changed
`docs/design/parity-matrix.md`; the 0011a `parse-routing-tables.manifest.json` input hash for that
file was refreshed (all 0011a oracle outputs stayed byte-identical).

## Filtered counts

Committed in `docs/evidence/0011c-cross-wire-overload-fallback/count-thresholds.json` (7 rows:
Codec 21 + Host 12 = 33) and enforced by the `Capture Goal 0011c filtered test counts` step in
`.github/workflows/ci.yml` after the 0011a capture step:

| Class | Project | Threshold |
|---|---|---:|
| `CrossWireOverloadEligibilityTests` | `Ghcp.CodecTests` | 10 |
| `CrossWireOverloadTraceTests` | `Ghcp.CodecTests` | 3 |
| `CrossWireOverloadThresholdsTests` | `Ghcp.CodecTests` | 1 |
| `CrossWireOverloadMutationPlanTests` | `Ghcp.CodecTests` | 1 |
| `CrossWireOverloadProvenanceTests` | `Ghcp.CodecTests` | 3 |
| `CrossWireOverloadMatrixCoverageTests` | `Ghcp.CodecTests` | 3 |
| `CrossWireOverloadFallbackTests` | `Ghcp.HostTests` | 12 |

Head filtered runs on this branch passed: Codec 10, 3, 1, 1, 3, 3 (sum 21), Host 12. Existing
classes keep their counts: `OverloadFallbackEligibilityTests` 613 and `OverloadFallbackRouteTests`
46 (the frozen 0012 thresholds stay satisfied), `CrossWireParityTests` 11,
`ResponsesChatBridgeParityTests` 12 and `MessagesResponsesParityTests` 10.

## Base-red must-fail

The evidence base is `984df9ab` (0011a merged). Each new class filter exits 8 with a zero-test TRX
(`Counters/@total = 0`) under `artifacts/0011c/base/`:
`base-CrossWireOverloadEligibilityTests.trx`, `base-CrossWireOverloadTraceTests.trx`,
`base-CrossWireOverloadThresholdsTests.trx`, `base-CrossWireOverloadMutationPlanTests.trx`,
`base-CrossWireOverloadProvenanceTests.trx`, `base-CrossWireOverloadMatrixCoverageTests.trx`
(Codec) and `base-CrossWireOverloadFallbackTests.trx` (Host).

Existing updated tests were green on the base and remain green on head:

| Test | Base artifact | Base result | Head result |
|---|---|---|---|
| `Ghcp.CodecTests.OverloadFallbackEligibilityTests` (613 cases) | `base-OverloadFallbackEligibilityTests.trx` | 613 passed | 613 passed; `TranslatedMessagesSourceFallsBackAcrossWires` replaces the same-wire-only pin |
| `Ghcp.HostTests.OverloadFallbackRouteTests` (46 cases) | `base-OverloadFallbackRouteTests.trx` | 46 passed | 46 passed; `Rejections` has 22 rows and the two positive methods cover the removed eligible rows |
| `Ghcp.HostTests.CrossWireParityTests.FallbackToDifferentWireRejected` | `base-CrossWireParityTests.trx` | 1 passed | renamed `FallbackToDifferentWireSucceeds`; 11 passed |
| `Ghcp.HostTests.ResponsesChatBridgeParityTests.BridgeFallbackToDifferentWireRejected` | `base-ResponsesChatBridgeParityTests.trx` | 1 passed | renamed `BridgeFallbackToDifferentWireSucceeds`; 12 passed |
| `Ghcp.HostTests.MessagesResponsesParityTests.OverloadRetryStaysOnCopilotResponses` | `base-MessagesResponsesParityTests.trx` | 1 passed | renamed `OverloadRetryFallsBackOnCopilotResponsesAndTranslatedChat`; 10 passed |

Frozen bytes: `tests/Ghcp.CodecTests/Fixtures/GenerativePipeline/OverloadFallback/eligibility.oracle.json`
is unchanged (`a00adb4d…cab8a2`, matches the 0012 manifest); no file under that fixture subfolder
was added or edited; the frozen 0010b `HostTests/Fixtures/CrossWire/Parity/fallback-different-wire.*`
triple and the 0010b `probes/fixtures.manifest.json` are byte-identical; no fixture was added or
removed under Host `Fixtures/CrossWire`.

## Smoke

`docs/evidence/0011c-cross-wire-overload-fallback/smoke-expected.json` lists
`cross-wire-overload-fallback` and `cross-wire-overload-reach-off`; earlier smoke cases stay
unchanged. Both smoke configs set `upstreamQueueMaxRetries:0`. The head smoke artifact
(`artifacts/smoke.json`, 60 checks) reports both checks `pass`; the base build does not register
those two checks (`artifacts/0011c/base/smoke.json`, 58 checks, neither name present).

## Mutation proofs

Each recorded pair is one changed physical line on implementation commit
`299a7dfbfc00398722d09169351bd0beb4d183f6`, restored byte-for-byte before the green run. Every row
cites a class-scoped TUnit TRX; red fails the cited test, green passes the same class cleanly, and
all 9 planned mutations are `caught`.

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| x01 | `src/Ghcp/Features/GenerativePipeline/OverloadFallbackEligibility.cs:53` — Messages selection rejection returns `null` instead of `unsupported-structured-output` | `Ghcp.CodecTests.CrossWireOverloadEligibilityTests.MessagesFormatOnChatTargetRejected` | [red](0011c-cross-wire-overload-fallback/mutations/x01.red.trx) | [green](0011c-cross-wire-overload-fallback/mutations/x01.green.trx) | red |
| x02 | `src/Ghcp/Features/GenerativePipeline/OverloadFallbackEligibility.cs:67` — Responses selection rejection returns `null` instead of `unsupported-endpoint` | `Ghcp.CodecTests.CrossWireOverloadEligibilityTests.ResponsesMessagesOnlyTargetRejectedWithReachOff` | [red](0011c-cross-wire-overload-fallback/mutations/x02.red.trx) | [green](0011c-cross-wire-overload-fallback/mutations/x02.green.trx) | red |
| x03 | `src/Ghcp/Features/GenerativePipeline/OverloadFallbackEligibility.cs:83` — Responses `json_object` bridge exemption disabled (`false`) | `Ghcp.CodecTests.CrossWireOverloadEligibilityTests.ResponsesChatBridgeJsonObjectExemptWithoutStructuredOutputs` | [red](0011c-cross-wire-overload-fallback/mutations/x03.red.trx) | [green](0011c-cross-wire-overload-fallback/mutations/x03.green.trx) | red |
| x04 | `src/Ghcp/Features/GenerativePipeline/OverloadFallbackEligibility.cs:83` — Responses `json_object` exemption widened to every wire | `Ghcp.CodecTests.CrossWireOverloadEligibilityTests.ResponsesMessagesJsonObjectRequiresStructuredOutputs` | [red](0011c-cross-wire-overload-fallback/mutations/x04.red.trx) | [green](0011c-cross-wire-overload-fallback/mutations/x04.green.trx) | red |
| x05 | `src/Ghcp/Features/GenerativePipeline/GenerativePipelineRunner.cs:426` — `Prepare` forces `DisableCrossWireReach: true` | `Ghcp.HostTests.CrossWireOverloadFallbackTests.ChatSourceFallsBackToResponsesTarget` | [red](0011c-cross-wire-overload-fallback/mutations/x05.red.trx) | [green](0011c-cross-wire-overload-fallback/mutations/x05.green.trx) | red |
| x06 | `src/Ghcp/Features/GenerativePipeline/OverloadFallbackEligibility.cs:51` — Messages selection adds a same-wire guard | `Ghcp.CodecTests.CrossWireOverloadEligibilityTests.MessagesChatOnlyTargetEligible` | [red](0011c-cross-wire-overload-fallback/mutations/x06.red.trx) | [green](0011c-cross-wire-overload-fallback/mutations/x06.green.trx) | red |
| x07 | `src/Ghcp/Features/GenerativePipeline/GenerativePipelineRunner.Fallback.cs:22` — trace composition returns only `sourceTrace` | `Ghcp.CodecTests.CrossWireOverloadTraceTests.SourceTracePreservedAndOverloadStepAppended` | [red](0011c-cross-wire-overload-fallback/mutations/x07.red.trx) | [green](0011c-cross-wire-overload-fallback/mutations/x07.green.trx) | red |
| x08 | `src/Ghcp/Features/GenerativePipeline/GenerativePipelineRunner.cs:241` — disclosure is `null` (no served-model replacement) | `Ghcp.HostTests.CrossWireOverloadFallbackTests.ChatSourceFallsBackToResponsesTarget` | [red](0011c-cross-wire-overload-fallback/mutations/x08.red.trx) | [green](0011c-cross-wire-overload-fallback/mutations/x08.green.trx) | red |
| x09 | `src/Ghcp/Features/GenerativePipeline/GenerativePipelineRunner.Fallback.cs:91` — fallback gets one new retry allowance (`RetryCount + 1`) | `Ghcp.HostTests.CrossWireOverloadFallbackTests.CrossWireFallbackUsesSingleDispatchWithoutNewRetryAllowance` | [red](0011c-cross-wire-overload-fallback/mutations/x09.red.trx) | [green](0011c-cross-wire-overload-fallback/mutations/x09.green.trx) | red |

## Design, constraints and pending coordination

- `OverloadFallbackEligibility` exposes one target-selection-based entry per client protocol: Chat
  is unchanged (endpoint-agnostic capability + structured-output checks); Messages rejects
  image-only, checks capabilities and rejects only a `WireSelector` format-on-Chat rejection;
  Responses maps a `WireSelector` rejection to `unsupported-endpoint` and exempts `json_object`
  only on the Chat bridge wire. No `cross-wire-pending` literal remains in `src/` or `tests/`.
- `FindFallbackTarget` drops the source selection; `TryDispatchFallbackAsync` takes
  `sourceTrace`/`sourceModel`, prepares the target with the runtime options only (no reach-off
  override), keeps the pristine lease/output buffer, pins `RetryLimit = RetryCount`, keeps the
  original deadline and catches pre-fetch failures only. `Prepare` has no reach override parameter.
  `ComposeFallbackTrace` appends one `OVERLOAD_FALLBACK` step after the source steps; target steps
  are not appended.
- Disclosure and lease handling are unchanged: `OverloadFallbackModelDisclosure` rewrites JSON and
  SSE model identities across wires and the single lease is disposed once after the response.
- **0016a merge reconciliation (H22).** 0016a merged as `888983b1` before this PR; on that base
  `GenerativePipelineRunner.Activity.cs` `RecordFallbackActivity` consumes the hop's composed
  `plan.ModelTrace` through the same 1:1 `ModelTraceStep.TagText` projection (`ProjectSteps`) as
  `RecordSourceActivity`'s `source.Steps`, so the recorded `ObservedModelMapping` is the single
  `OVERLOAD_FALLBACK` producer (no local `BuildSourceSteps` append remains) and
  `model.overload_fallback` is recorded once. `RequestActivityRouteTests.CrossWireFallbackRecordsComposedTraceOnce`
  pins the two-step composed trace and single effect count; the `0011a` and `0011c` probe manifest
  input hashes for the merged `docs/design/parity-matrix.md` were refreshed (oracle outputs unchanged).
- No new package, config key, CLI flag, route, slice or slice dependency was added. Design docs
  updated: `docs/design/canonical-ir.md` (overload fallback and Responses selector paragraphs) and
  `docs/design/parity-matrix.md` (removed the `overload-fallback-cross-wire-pending` delta row;
  the overload row already carries `0012 (same wire), 0011c (cross wire)`).
