# Goal 0010b — Cross-wire cells implementation evidence

Goal 0010b closes the remaining three cells of the 3 x 3 client protocol x upstream wire matrix:
Chat -> Responses, Chat -> Messages and Responses -> Messages. The three cells are on by default
behind `crossWireReach`; `false` restores the pre-0010b selection (Chat stays patched Chat and a
Messages-only model on Responses returns its 400). Base commit:
`0a228aa5b3355e8979a297e6b42f6bf7dfe29463` (the Ready contract merge). No 0009 Messages -> Responses request, response or stream
fixture changed; the 0010a Responses -> Chat bridge fixtures changed only through the re-recorded
selection oracle described below.

## Regeneration

Every probe under this directory is reproducible without the ghc-proxy checkout except the two
0010a re-record probes, which still require the pinned checkout at
`ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f`. Bun 1.5.0, `GHCP_PROXY_ROOT` pointing at the
pinned checkout, `NODE_PATH` pointing at the mdast/GFM and typescript packages:

```text
NODE_PATH=<mdast> bun docs/evidence/0010b-cross-wire-cells/probes/parse-cross-wire-tables.ts
NODE_PATH=<mdast> bun docs/evidence/0010b-cross-wire-cells/probes/parse-mutation-plan.ts
bun docs/evidence/0010b-cross-wire-cells/probes/claim-fixtures.ts
NODE_PATH=<typescript> bun docs/evidence/0010b-cross-wire-cells/probes/check-generators.ts
GHCP_REPO_ROOT=<this repo> NODE_PATH=<mdast> bun docs/evidence/0010a-responses-chat-bridge/probes/parse-mutation-plan.ts
```

`parse-cross-wire-tables.ts` parses the contract's filtered-counts and C/D/E row tables into
`probes/matrix-rows.oracle.json` and `probes/count-thresholds.oracle.json`; `claim-fixtures.ts`
hashes every `tests/Ghcp.CodecTests/Fixtures/CrossWire` and `tests/Ghcp.HostTests/Fixtures/CrossWire`
file into `probes/fixtures.manifest.json` (`oracleSource: "hand-authored"`); `parse-mutation-plan.ts`
parses the goal's test-quality table and the canonical mutation table below into
`probes/mutation-plan.json`; `check-generators.ts` records every probe's import closure in
`probes/generators.check.json`.

## Filtered counts

Committed in `count-thresholds.json`, parsed from the goal's contract table by
`parse-cross-wire-tables.ts`, and enforced by the `ci.yml` `trx-counts --capture` step after the
0010a capture step and before the 0013a step:

| Class | Project | Threshold |
|---|---|---|
| `ThreeByThreeMatrix` | `Ghcp.CodecTests` | 18 |
| `CrossWireSelectionConfig` | `Ghcp.CodecTests` | 5 |
| `ChatToResponsesRequest` | `Ghcp.CodecTests` | 27 |
| `ChatToResponsesResponse` | `Ghcp.CodecTests` | 12 |
| `ChatToResponsesStream` | `Ghcp.CodecTests` | 10 |
| `ChatToMessagesRequest` | `Ghcp.CodecTests` | 28 |
| `ChatToMessagesResponse` | `Ghcp.CodecTests` | 5 |
| `ChatToMessagesStream` | `Ghcp.CodecTests` | 5 |
| `ResponsesToMessagesRequest` | `Ghcp.CodecTests` | 21 |
| `ResponsesToMessagesResponse` | `Ghcp.CodecTests` | 5 |
| `ResponsesToMessagesStream` | `Ghcp.CodecTests` | 5 |
| `CrossWireUsage` | `Ghcp.CodecTests` | 8 |
| `CrossWireProvenance` | `Ghcp.CodecTests` | 3 |
| `CrossWireThresholds` | `Ghcp.CodecTests` | 1 |
| `CrossWireMutationPlan` | `Ghcp.CodecTests` | 1 |
| `CrossWireMatrixCoverage` | `Ghcp.CodecTests` | 3 |
| `CrossWireParity` | `Ghcp.HostTests` | 11 |
| `CrossWireReachOff` | `Ghcp.HostTests` | 3 |

## Base-red must-fail

On the base `0a228aa5`, the six new Codec filters exit 8 with zero-test TRX (`@total = 0`,
`@outcome = Failed`): `CrossWireSelectionConfigTests`, `ChatToResponses*`,
`ChatToMessages*`, `ResponsesToMessages*`, `CrossWireUsageTests`, `CrossWireProvenanceTests`.
The inherited `ThreeByThreeMatrixTests` passes `18/18` against the old oracle; the head passes the
same class `18/18` against the re-recorded oracle. The base pins
`WireSelectorTests.MessagesOnlyCatalogModelDoesNotSwitchChatClientToAnotherWire` and
`ResponsesParityTests.UnknownAndEndpointUnsupportedModelsReturn400` each pass `1/1` on the base.

The copied-class Host plan copies only `tests/Ghcp.HostTests/CrossWireParityTests.cs` and
`tests/Ghcp.HostTests/Fixtures/CrossWire/Parity/` onto the base; the class uses only the
base-existing `HostFixture.StartAsync` defaults, `OverloadFallbackMap`, `TestApp.Control`,
`DelegateHttpHandler` and `MockEndpointMap` paths. On the base the filter fails `@total = 11`,
`@failed = 11` (all eleven methods: `ChatToResponsesMinimal`, `ChatToResponsesTool`,
`ChatToResponsesStream`, `ChatToMessagesMinimal`, `ChatToMessagesTool`, `ChatToMessagesStream`,
`ResponsesToMessagesMinimal`, `ResponsesToMessagesTool`, `ResponsesToMessagesStream`,
`FallbackToSameWireResponsesTargetSucceeds`, `FallbackToDifferentWireRejected`); on the head it
passes `11/11` and `CrossWireReachOffTests` passes `3/3`.

Base smoke JSON (`artifacts/0010b/base/base-smoke.json`) has 50 passing checks and none of
`cross-wire-chat-responses`, `cross-wire-chat-messages`, `cross-wire-responses-messages`; head
smoke (`artifacts/0010b/smoke.json`) has 53 passing checks with all three at `status = "pass"` and
`responses-chat-bridge` still `pass`.

## Mutation proofs

One mutation per id, one physical line replaced by one, the mutated line restored before the green
run, both logs at the implementation commit recorded in each descriptor. TUnit runs use
`--output detailed` with a class-scoped `--treenode-filter`; red TRX fails the cited test, green TRX
is a completed clean run with the cited test passed.

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| n001 | Chat `/responses` branch negated `src/Ghcp/Features/WireSelection/WireSelector.cs:36` | `Ghcp.CodecTests.ThreeByThreeMatrixTests.SelectionMatchesPinnedReference(chat-responses-minimal)` | [red](0010b-cross-wire-cells/mutations/n001.red.trx) | [green](0010b-cross-wire-cells/mutations/n001.green.trx) | red |
| n002 | Chat `/v1/messages` branch negated `src/Ghcp/Features/WireSelection/WireSelector.cs:42` | `Ghcp.CodecTests.ThreeByThreeMatrixTests.SelectionMatchesPinnedReference(chat-messages-minimal)` | [red](0010b-cross-wire-cells/mutations/n002.red.trx) | [green](0010b-cross-wire-cells/mutations/n002.green.trx) | red |
| n003 | Responses `/v1/messages` branch negated `src/Ghcp/Features/WireSelection/WireSelector.cs:95` | `Ghcp.CodecTests.ThreeByThreeMatrixTests.SelectionMatchesPinnedReference(responses-messages-minimal)` | [red](0010b-cross-wire-cells/mutations/n003.red.trx) | [green](0010b-cross-wire-cells/mutations/n003.green.trx) | red |
| n004 | default inverted `src/Ghcp/Features/GhcpConfiguration/GhcpConfigFile.cs:45` | `Ghcp.CodecTests.CrossWireSelectionConfigTests.DefaultsCrossWireOn` | [red](0010b-cross-wire-cells/mutations/n004.red.trx) | [green](0010b-cross-wire-cells/mutations/n004.green.trx) | red |
| n005 | assistant `function_call` branch skipped `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatRequestDecoder.cs:262` | `Ghcp.CodecTests.ChatToResponsesRequestTests.RequestCaseMatchesTheReference(legacy-assistant-function-call-upgraded)` | [red](0010b-cross-wire-cells/mutations/n005.red.trx) | [green](0010b-cross-wire-cells/mutations/n005.green.trx) | red |
| n006 | `n:1` rejected instead of counted `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatRequestDecoder.cs:580` | `Ghcp.CodecTests.ChatToResponsesRequestTests.RequestCaseMatchesTheReference(neutral-sampling-values-dropped)` | [red](0010b-cross-wire-cells/mutations/n006.red.trx) | [green](0010b-cross-wire-cells/mutations/n006.green.trx) | red |
| n007 | `parallel_tool_calls` forced true `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesRequestEncoder.cs:103` | `Ghcp.CodecTests.ChatToResponsesRequestTests.RequestCaseMatchesTheReference(parallel-tool-calls)` | [red](0010b-cross-wire-cells/mutations/n007.red.trx) | [green](0010b-cross-wire-cells/mutations/n007.green.trx) | red |
| n008 | carried strict dropped `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesRequestEncoder.Tools.cs:47` | `Ghcp.CodecTests.ChatToResponsesRequestTests.RequestCaseMatchesTheReference(tool-calling-function-tools)` | [red](0010b-cross-wire-cells/mutations/n008.red.trx) | [green](0010b-cross-wire-cells/mutations/n008.green.trx) | red |
| n009 | `max_tokens` written as `max_completion_tokens` `src/Ghcp/Features/CopilotMessagesWire/CopilotMessagesRequestEncoder.cs:62` | `Ghcp.CodecTests.ChatToMessagesRequestTests.RequestCaseMatchesTheReference(max-completion-tokens-to-max-tokens)` | [red](0010b-cross-wire-cells/mutations/n009.red.trx) | [green](0010b-cross-wire-cells/mutations/n009.green.trx) | red |
| n010 | `disable_parallel_tool_use` omitted `src/Ghcp/Features/CopilotMessagesWire/CopilotMessagesRequestEncoder.cs:490` | `Ghcp.CodecTests.ChatToMessagesRequestTests.RequestCaseMatchesTheReference(parallel-tool-calls-false)` | [red](0010b-cross-wire-cells/mutations/n010.red.trx) | [green](0010b-cross-wire-cells/mutations/n010.green.trx) | red |
| n011 | cached tokens omitted `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatResponseEncoder.cs:187` | `Ghcp.CodecTests.CrossWireUsageTests.UsageCaseMatchesTheReference(chat-to-responses-nonstream)` | [red](0010b-cross-wire-cells/mutations/n011.red.trx) | [green](0010b-cross-wire-cells/mutations/n011.green.trx) | red |
| n012 | `max_tokens` stop mapped to end turn `src/Ghcp/Features/CopilotMessagesWire/CopilotMessagesResponseDecoder.cs:62` | `Ghcp.CodecTests.ChatToMessagesResponseTests.ResponseCaseMatchesTheReference(stop-reasons)` | [red](0010b-cross-wire-cells/mutations/n012.red.trx) | [green](0010b-cross-wire-cells/mutations/n012.green.trx) | red |
| n013 | terminal stop reason ignored `src/Ghcp/Features/CopilotMessagesWire/CopilotMessagesSseDecoder.cs:220` | `Ghcp.CodecTests.ChatToMessagesStreamTests.StreamCaseMatchesTheReference(stream-usage-and-stop)` | [red](0010b-cross-wire-cells/mutations/n013.red.trx) | [green](0010b-cross-wire-cells/mutations/n013.green.trx) | red |
| n014 | usage-chunk emission disabled `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatStreamEncoder.cs:224` | `Ghcp.CodecTests.ChatToResponsesStreamTests.StreamCaseMatchesTheReference(stream-usage-tail)` | [red](0010b-cross-wire-cells/mutations/n014.red.trx) | [green](0010b-cross-wire-cells/mutations/n014.green.trx) | red |

## Design and constraints

`crossWireReach` (default true) gates the three default-on cells; native endpoints win and
`responsesChatCompletionsFallback` keeps its opt-in bridge. The Chat decoder owns legacy upgrades,
neutral-sampling accounting and target-aware rejections on the translated paths; the Messages wire
gains the translated request encoder and response/SSE decoders; the Responses request encoder and
response/SSE decoders are target-aware while the default Anthropic target keeps every 0009 byte.
No new slice, adapter pair or package was added.

Design docs updated in this PR: `docs/design/canonical-ir.md` (sections 1, 2, 4, 6, 7),
`docs/design/parity-matrix.md` (status table, config row, `cross-wire-reach`, `chat-token-field`,
`legacy-upgrade`, `overload-fallback-cross-wire-pending`, 0010b row), `docs/design/slice-map.md`
plus `.harness/slice-dependencies.txt` (`OpenAiChatProtocol -> ModelResolution`),
`OpenAiResponsesAdapter.cs` comment, `docs/evidence/0010a-responses-chat-bridge.md` regeneration
paragraph, and `docs/design.md` goal row (`Done` at merge).

## Verification

Completed local verification (post-change, on this branch):

- `dotnet build tests/Ghcp.HostTests/Ghcp.HostTests.csproj -c Release --no-restore` — 0 warnings,
  0 errors; Codec build also 0 warnings, 0 errors.
- Codec new suites: 157/157 across the 18-row matrix and the 139 new cross-wire cases
  (27+12+10+28+5+5+21+5+5+8+5+3+1+1+3 = 139; plus the existing `ThreeByThreeMatrixTests` 18).
- Host new suites: `CrossWireParity` 11/11, `CrossWireReachOff` 3/3 (14/14).
- Pinned regressions pass: 0009 Messages -> Responses (50/21/33/3/3/1/1), 0010a
  Responses -> Chat (153/50/46/3/1/3/1), 0012/0013a Host suites, `ThreeByThreeMatrixTests`
  18/18, `BridgeSelectionConfigTests` 5/5, `WireSelectorTests` 52/52,
  `CopilotResponsesWireRequestTests` 96/96, `CopilotMessagesWireRequestTests` 77/77,
  `GhcpConfigResilienceTests` 28/28.
- Mutation proofs: 14 ids, all red on the cited test and green after restore.
- Smoke: the three `cross-wire-*` checks pass; 0010a `responses-chat-bridge` stays green.
- `dotnet format Ghcp.slnx --verify-no-changes --no-restore` exits 0; Release build and
  `build.fsx build` exit 0 with 0 warnings; `publish --rid win-x64` reports 0 IL warnings.
- `dotnet fsi build.fsx gate --json artifacts/0010b/gate.json`: every check `PASS` except
  `test-aot`, where the non-elevated local host skips
  `MsalRuntimeLoaderDaclTests.NativeDirectoryOwnedByAnotherSidIsRefusedNeverAdopted` (JIT/AOT
  5971 passed, 1 NotExecuted, 0 failed, TRX outcome Completed); `smoke` 53/53, `test` Codec
  5972/5972 and Host 1114/1114, `self-test` 891 cases pass.
- Review-fix round (same 157+14 case counts): corrected streamed tool-call `choices[].delta.tool_calls`,
  dense 0-based tool lane ordinals, zero-argument tool opening chunks, per-selection Chat
  `response_format` validation (`json_object`-only native passthrough; `text`/`json_object`/`json_schema`
  translated; `json_schema` error paths; ignored `json_object` extra counted once), reasoning summary
  completion/status, Messages-target structured-output capability, Chat provisional usage, first-seen
  fixture ID normalization, and review nits; added decode-back/Host chunk-schema and request-policy
  assertions inside existing test rows. `fixtures.manifest.json` still claims 424 fixture files;
  `git diff --check` passes with the CrossWire SSE and TRX whitespace attributes. The re-recorded
  `docs/evidence/0010a-responses-chat-bridge/probes/generate-responses-bridge.out.txt` is
  byte-identical (no churn).

The gate, self-test, AOT, filtered-count capture and base-red artifacts are recorded in the PR body.
