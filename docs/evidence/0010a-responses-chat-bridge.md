# Goal 0010a — Responses -> Chat bridge implementation evidence

The Responses client can reach a chat-only Copilot Bedrock through the canonical IR when
`responsesChatCompletionsFallback` is true: request decoder, IR, Chat encoder, response encoder,
stream encoder and bridge stream decoder are pinned against ghc-proxy at
`ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f`. Base commit: `03edf02c79b4b105f6346efb35fce0ee317fd5f1`.

## Regeneration

Every fixture, oracle and parsed table under this directory is produced by a probe that refuses to
write unless the pinned reference checkout is clean at that commit (`ghcProxyCommit` and
`ghcProxyClean` in each manifest). Bun 1.5.0, `GHCP_PROXY_ROOT` pointing at the pinned checkout,
`NODE_PATH` pointing at the mdast/GFM and typescript packages:

```text
GHCP_PROXY_ROOT=<checkout> bun docs/evidence/0010a-responses-chat-bridge/probes/generate-responses-bridge.ts
GHCP_REPO_ROOT=<this repo> NODE_PATH=<mdast> bun docs/evidence/0010a-responses-chat-bridge/probes/parse-bridge-tables.ts
GHCP_REPO_ROOT=<this repo> NODE_PATH=<mdast> bun docs/evidence/0010a-responses-chat-bridge/probes/parse-mutation-plan.ts
GHCP_REPO_ROOT=<this repo> NODE_PATH=<typescript> bun docs/evidence/0010a-responses-chat-bridge/probes/check-generators.ts
```

`generate-responses-bridge.ts` drives `createResponsesViaChatCompletionsStrategy` through
`runStrategy`'s stream path and generates the request, non-stream response, stream and Host
fixtures under `tests/Ghcp.CodecTests/Fixtures/ResponsesChatBridge/` and
`tests/Ghcp.HostTests/Fixtures/ResponsesChatBridge/`, plus `selection.oracle.json`.
`parse-bridge-tables.ts` parses R1/R2/R3, the 3 x 3 matrix and the filtered-count table into
`matrix-rows.oracle.json` and `count-thresholds.json`/`.oracle.json`. `parse-mutation-plan.ts`
parses the goal's test-quality table and this file's mutation table into `mutation-plan.json`.
`check-generators.ts` records each probe's import closure in `generators.check.json`. The
generated fixture and probe claims are listed in `generate-responses-bridge.manifest.json` and
`parse-bridge-tables.manifest.json`.

Goal 0010b re-recorded `selection.oracle.json`, `generate-responses-bridge.ts`, its manifest,
`.out.txt` and `generators.check.json` as a generator delta: the generator now applies the
ghcp-only `crossWireReach` delta (the six `chat-{messages,responses}` / `responses-messages`
`{minimal,tool}` cells) after the ghc-proxy reference run, recorded under `deltas` in the manifest.
No other 0010a fixture or oracle changed.

## Filtered counts

Committed in `count-thresholds.json`, parsed from the goal's contract table by
`parse-bridge-tables.ts`, and enforced by the `ci.yml` `trx-counts --capture` step after the
0009 capture step:

| Class | Project | Threshold |
|---|---|---|
| `ThreeByThreeMatrix` | `Ghcp.CodecTests` | 18 |
| `BridgeSelectionConfig` | `Ghcp.CodecTests` | 5 |
| `ResponsesToChatRequest` | `Ghcp.CodecTests` | 153 |
| `ResponsesToChatResponse` | `Ghcp.CodecTests` | 50 |
| `ResponsesToChatStream` | `Ghcp.CodecTests` | 46 |
| `ResponsesChatBridgeProvenance` | `Ghcp.CodecTests` | 3 |
| `ResponsesChatBridgeThresholds` | `Ghcp.CodecTests` | 1 |
| `ResponsesChatBridgeMutationPlan` | `Ghcp.CodecTests` | 1 |
| `ResponsesChatBridgeMatrixCoverage` | `Ghcp.CodecTests` | 3 |
| `ResponsesChatBridgeParity` | `Ghcp.HostTests` | 12 |
| `ResponsesChatBridgeConfig` | `Ghcp.HostTests` | 2 |

## Base-red must-fail

The new suites do not exist on the base `03edf02c` (TRX under git-ignored
`artifacts/0010a/base/`), and the copied route-level config class fails there:

| Proof | Command | Result |
|---|---|---|
| the new Codec suites are absent | `/*/*/ThreeByThreeMatrix*/*`, `/*/*/BridgeSelectionConfig*/*`, `/*/*/ResponsesToChatRequest*/*`, `/*/*/ResponsesToChatResponse*/*`, `/*/*/ResponsesToChatStream*/*`, `/*/*/ResponsesChatBridgeProvenance*/*` on `03edf02c` | exit **8**, `@total = 0`, `@executed = 0`, `@passed = 0`, `@failed = 0`, `outcome = Failed` for each filter |
| the route-level config cell is new | `ResponsesChatBridgeConfigTests.cs` copied onto `03edf02c`, then `dotnet test tests/Ghcp.HostTests/Ghcp.HostTests.csproj -c Release -- --treenode-filter "/*/*/ResponsesChatBridgeConfigTests*/*" --report-trx --report-trx-filename base-config.trx --results-directory artifacts/0010a/base` | `@total = 2`, `@failed = 1` (`ConfigFileFlagTrueServesTheBridge`), `@passed = 1` |
| the smoke case is absent on the base script | `dotnet fsi build.fsx smoke --no-publish --json artifacts/0010a/base/smoke.json` on the base tree | JSON has 47 checks, no `responses-chat-bridge` entry, no failed check |

Head TRX counters under `artifacts/0010a/head/`: `head-matrix` 18/18/0, `head-bridge-selection`
5/5/0, `head-request` 153/153/0, `head-response` 50/50/0, `head-stream` 46/46/0, `head-provenance`
3/3/0, `head-config` 2/2/0 (all `outcome = Completed`; `@total/@passed/@failed`); smoke
`artifacts/0010a/smoke.json` has 48 checks, `responses-chat-bridge` at `pass` and no failed entry.
The counters were parsed with `XDocument` (namespace
`http://microsoft.com/schemas/VisualStudio/TeamTest/2010`); the smoke expectation is
`docs/evidence/0010a-responses-chat-bridge/smoke-expected.json`.

## Mutation proofs

One mutation per id, one physical line replaced by one, the mutated line restored before the green
run, both logs from the committed base `be813410164774c4852c105d72597020a0cd9aa8`. TUnit runs use
`--output detailed` with a class-scoped `--treenode-filter`; red failures are the contract's proof
tests, green logs are completed clean runs with the cited test passed.

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| m001 | branch disabled `src/Ghcp/Features/WireSelection/WireSelector.cs:74` | `Ghcp.CodecTests.ThreeByThreeMatrixTests.SelectionMatchesPinnedReference(responses-chat-minimal)` | [red](0010a-responses-chat-bridge/mutations/m001.red.trx) | [green](0010a-responses-chat-bridge/mutations/m001.green.trx) | red |
| m002 | store guard disabled `src/Ghcp/Features/GenerativePipeline/ResponsesChatBridgeRequest.cs:35` | `Ghcp.CodecTests.ResponsesToChatRequestTests.RequestCaseMatchesTheReference(store-absent)` | [red](0010a-responses-chat-bridge/mutations/m002.red.trx) | [green](0010a-responses-chat-bridge/mutations/m002.green.trx) | red |
| m003 | default inverted `src/Ghcp/Features/GhcpConfiguration/GhcpConfigFile.cs:40` | `Ghcp.CodecTests.BridgeSelectionConfigTests.defaults` | [red](0010a-responses-chat-bridge/mutations/m003.red.trx) | [green](0010a-responses-chat-bridge/mutations/m003.green.trx) | red |
| m004 | sequence number frozen `src/Ghcp/Features/OpenAiResponsesProtocol/OpenAiResponsesStreamEncoder.cs:707` | `Ghcp.CodecTests.ResponsesToChatStreamTests.StreamCaseMatchesTheReference(sequence-number-monotonic)` | [red](0010a-responses-chat-bridge/mutations/m004.red.trx) | [green](0010a-responses-chat-bridge/mutations/m004.green.trx) | red |
| m005 | phase dropped `src/Ghcp/Features/CopilotChatWire/CopilotChatRequestEncoder.Messages.cs:81` | `Ghcp.CodecTests.ResponsesToChatRequestTests.RequestCaseMatchesTheReference(message-phase-assistant)` | [red](0010a-responses-chat-bridge/mutations/m005.red.trx) | [green](0010a-responses-chat-bridge/mutations/m005.green.trx) | red |
| m006 | custom wrapper bypassed `src/Ghcp/Features/OpenAiResponsesProtocol/OpenAiResponsesRequestDecoder.Items.Calls.cs:83` | `Ghcp.CodecTests.ResponsesToChatRequestTests.RequestCaseMatchesTheReference(custom-tool-call)` | [red](0010a-responses-chat-bridge/mutations/m006.red.trx) | [green](0010a-responses-chat-bridge/mutations/m006.green.trx) | red |
| m007 | token field renamed `src/Ghcp/Features/CopilotChatWire/CopilotChatRequestEncoder.cs:55` | `Ghcp.CodecTests.ResponsesToChatRequestTests.RequestCaseMatchesTheReference(max-output-tokens-value)` | [red](0010a-responses-chat-bridge/mutations/m007.red.trx) | [green](0010a-responses-chat-bridge/mutations/m007.green.trx) | red |
| m008 | catalog default omitted `src/Ghcp/Features/OpenAiResponsesProtocol/OpenAiResponsesRequestDecoder.cs:413` | `Ghcp.CodecTests.ResponsesToChatRequestTests.RequestCaseMatchesTheReference(max-output-tokens-absent)` | [red](0010a-responses-chat-bridge/mutations/m008.red.trx) | [green](0010a-responses-chat-bridge/mutations/m008.green.trx) | red |
| m009 | custom call typed as function `src/Ghcp/Features/OpenAiResponsesProtocol/OpenAiResponsesResponseEncoder.cs:542` | `Ghcp.CodecTests.ResponsesToChatResponseTests.ResponseCaseMatchesTheReference(tool-call-custom)` | [red](0010a-responses-chat-bridge/mutations/m009.red.trx) | [green](0010a-responses-chat-bridge/mutations/m009.green.trx) | red |
| m010 | structured output gate skipped `src/Ghcp/Features/OpenAiResponsesProtocol/OpenAiResponsesRequestDecoder.cs:365` | `Ghcp.CodecTests.ResponsesToChatRequestTests.RequestCaseMatchesTheReference(unsupported-structured-output-json-schema)` | [red](0010a-responses-chat-bridge/mutations/m010.red.trx) | [green](0010a-responses-chat-bridge/mutations/m010.green.trx) | red |
| m011 | image detail original allowed `src/Ghcp/Features/OpenAiResponsesProtocol/OpenAiResponsesRequestDecoder.Items.cs:561` | `Ghcp.CodecTests.ResponsesToChatRequestTests.RequestCaseMatchesTheReference(image-detail-original-400)` | [red](0010a-responses-chat-bridge/mutations/m011.red.trx) | [green](0010a-responses-chat-bridge/mutations/m011.green.trx) | red |
| m012 | refusal emitted as text `src/Ghcp/Features/OpenAiResponsesProtocol/OpenAiResponsesResponseEncoder.cs:309` | `Ghcp.CodecTests.ResponsesToChatResponseTests.ResponseCaseMatchesTheReference(refusal-only)` | [red](0010a-responses-chat-bridge/mutations/m012.red.trx) | [green](0010a-responses-chat-bridge/mutations/m012.green.trx) | red |
| m013 | same-wire check replaced `src/Ghcp/Features/GenerativePipeline/OverloadFallbackEligibility.cs:95` | `Ghcp.HostTests.ResponsesChatBridgeParityTests.BridgeFallbackToSameWireChatTargetSucceeds` | [red](0010a-responses-chat-bridge/mutations/m013.red.trx) | [green](0010a-responses-chat-bridge/mutations/m013.green.trx) | red |
| m014 | 5xx translation type flattened `src/Ghcp/Kernel/ProxyErrors/ProxyErrorBody.cs:147` | `Ghcp.CodecTests.ResponsesToChatResponseTests.ResponseCaseMatchesTheReference(failed-finish-envelope-502-translation-error)` | [red](0010a-responses-chat-bridge/mutations/m014.red.trx) | [green](0010a-responses-chat-bridge/mutations/m014.green.trx) | red |

## Design and constraints

Bridge selection is opt-in (`responsesChatCompletionsFallback`, default false) and native-first:
`WireSelector` checks `/responses` before the `/chat/completions` bridge branch. `store=false` is
enforced before dispatch; `input_tokens` and resource routes stay passthrough. The bridge reuses
`CopilotChatRequestEncoder` and `CopilotResponsesPatchPlan.ClampEffort`; `CopilotChatResponseDecoder`
and `CopilotChatSseDecoder` are unchanged and the strict bridge decode entry is
`CopilotChatBridgeDecoder`. No adapter pair, slice, package or mock pin was added.

Design docs updated in this PR: `docs/design/canonical-ir.md` sections 1-7, `docs/design/parity-matrix.md`
(status table, translation failure carve-out, `chat-token-field`, `deprecated-dropped`,
`overload-fallback-cross-wire-pending`, config row), `docs/design/slice-map.md` plus
`.harness/slice-dependencies.txt` (`OpenAiResponsesProtocol -> ModelResolution`),
`OpenAiResponsesAdapter.cs` comment, and `docs/design.md` goal row (`Done` at merge).

## Verification

Completed local verification (post-change, on this branch):

- `dotnet build tests/Ghcp.HostTests/Ghcp.HostTests.csproj` — 0 warnings, 0 errors.
- Codec new suites: `ResponsesToChat*` 249/249 (153 + 50 + 46), `ThreeByThreeMatrix` 18/18,
  `BridgeSelectionConfig` 5/5, `ResponsesChatBridgeProvenance` 3/3, `ResponsesChatBridgeThresholds` 1/1,
  `ResponsesChatBridgeMatrixCoverage` 3/3, `ResponsesChatBridgeMutationPlan` 1/1.
- Host new suites: `ResponsesChatBridgeParity` 12/12, `ResponsesChatBridgeConfig` 2/2.
- Mutation proofs: 14 ids, all red on the cited test and green after restore.
- Smoke: `responses-chat-bridge` case passed (48/48 checks) with its own temporary
  `GHCP_HOME/config.json`; base smoke has 47 checks and no bridge entry.

The gate, self-test, AOT and CI verification results are recorded in the PR body.
