# Goal 0007a evidence - Messages to Chat via canonical IR

Base: `a2763737eb3eae0fd5d37dea5a2f3daf9fe44102` (Goal 0006, PR #16). Reference: clean
`ghc-proxy` `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f`, run with Bun 1.4.5. The source
reference is read-only. Recorded cases, validator hardening, and token counting are separate goals.

## Implementation choices

- Keep a single Messages validation parse. Validation runs once before wire selection, with
  `acceptToolReference` defaulting to `false` until configured opt-in lands in Goal 0011; a request
  carrying `tool_reference` is rejected with 400 before dispatch. The successful `tool-reference`
  fixture passes the opt-in directly to the validator and pins codec coverage only: no HTTP route
  enables it yet.
- The runner owns the request lease through response commitment (including errors and empty 2xx
  responses). An outcome contains selection, upstream headers and effects, not request bytes that
  could outlive the lease. The codec contracts carry the borrowed text and raw subtrees explicitly.
- Use Goal 0006's fixture layout, named deltas, scoped tests and evidence layout. Each new oracle
  comes from the pinned reference or Bun's JavaScript runtime, not from ghcp's output. The contract
  stays in `goals/`, like 0006 and 0001; only change lifecycle status at merge.
- Keep `count_tokens`, tokenizer choice and the Chat passthrough SSE field-rule change in 0007d;
  keep the old rewriter and Chat-validator number hardening in 0007c.

## Snapshot baseline and activation

The following observations describe the starting snapshot and reference probes, not a final-head
attestation for 0007a. The current fixtures are synthetic only.

The host's selected SDK was 11.0.101. The SDK child against `a2763737` loaded Roslyn 5.12.0.0
and FCS 43.14.102.0 on runtime 11.0.1: 265 compile items, 310 references, 27 analyzers, 15
generators, 18 generated trees, 0 generator diagnostics, 0 parse errors, 0 bind errors. Scoped
path digest: `7fdea46abed785f1ce80150036a5e6c65a92db0fa0191fe8bac7bb0df0d39b7c`.

| Rule | Baseline findings | Baseline reach |
|---|---:|---:|
| `chatwire-max-tokens` | 0 | 8 outside scope |
| `chat-extension-literal` | 0 | 9 inside the exception scope |
| `gpt5-literal` | 0 | 1 case-insensitive witness |
| `pending-text` | 1 | 1 |
| `removed-symbol` | 2 | 1 declaration and 1 reference |
| `issue-path-root` | 3 | 3 |
| `number-format` | 15 | 9 containing members |
| `unbound` | 0 | 0 bind errors |
| `adapter-count` | 4 | Neither adapter interface existed |

The pre-change Release command below exited 0. Its TRX records 22 executed selector pins,
22 passed, 0 failed, 0 skipped, all in `Ghcp.CodecTests.PassthroughDecisionTests`. The other
filter alternatives did not execute in that invocation:

```text
dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -c Release -p:RestoreLockedMode=true -- --treenode-filter '/*/*/PassthroughDecisionTests/*|/*/*/ClaudeFamilyRoutingPinTests/*|/*/*/MessagesLegacyUpgradeTests/*' --output detailed --report-trx
```

Reference selection activation yielded 24 Messages rows and 2 Chat rows. The regenerated family
oracle has 37 rows: 16 Chat rows with the native exception delta, 4 native rows, and 17 Chat rows
with no route delta, including the new Responses-default family pin. Request and response fixture generation used the pinned reference.

## Verification status

CI attestation is bound to PR #21 code commit `2407a6fe4ab3ef07adc678e4cb402c86e25d4bb1`,
GitHub Actions [run 50914006370](https://github.com/wxxb789/ghcp/actions/runs/50914006370)
(attempt `1`), where all 7/7 checks passed (`guards`, `windows-latest / win-x64`,
`ubuntu-latest / linux-x64`, `macos-latest / osx-arm64`, `egress-deny`,
`tier2 ubuntu-24.04-arm / linux-arm64`, `tier2 windows-11-arm / win-arm64`).

Committed CI and judging artifacts under `docs/evidence/0007a-canonical-ir-chat-translation/`:

- [`clauses.json`](0007a-canonical-ir-chat-translation/clauses.json) and
  [`clauses.check.json`](0007a-canonical-ir-chat-translation/clauses.check.json) (44 test mappings,
  48 command mappings, and all 16 four-job CI TRX report digests verified by
  `dotnet fsi build.fsx evidence-clauses --trx ...` and `--verify`);
- [`selftest.json`](0007a-canonical-ir-chat-translation/selftest.json) and
  [`selftest.ci-run.json`](0007a-canonical-ir-chat-translation/selftest.ci-run.json) (CI `guards` job
  self-test report);
- [`counts.json`](0007a-canonical-ir-chat-translation/counts.json) (63 filtered tier-1 TRX count
  rows across `linux-x64`, `osx-arm64`, `win-x64` against `count-thresholds.json`);
- [`smoke.json`](0007a-canonical-ir-chat-translation/smoke.json) (`linux-x64` canonical copy), plus
  [`smoke.linux-x64.json`](0007a-canonical-ir-chat-translation/smoke.linux-x64.json),
  [`smoke.osx-arm64.json`](0007a-canonical-ir-chat-translation/smoke.osx-arm64.json), and
  [`smoke.win-x64.json`](0007a-canonical-ir-chat-translation/smoke.win-x64.json);
- [`gate.json`](0007a-canonical-ir-chat-translation/gate.json) (full 26-check `dotnet fsi build.fsx gate --json`
  report on `2407a6fe4ab3ef07adc678e4cb402c86e25d4bb1`, `ok: true`, 0 failures) and
  [`source-literal-guard.json`](0007a-canonical-ir-chat-translation/source-literal-guard.json)
  (structured Roslyn/FCS analyzer report on `2407a6fe4ab3ef07adc678e4cb402c86e25d4bb1`);
- [`probes/regenerate.json`](0007a-canonical-ir-chat-translation/probes/regenerate.json),
  `probes/*.manifest.json`, `probes/generators.check.json`, and `probes/self-test-mutations/`.

Head analyzer counts on `2407a6fe4ab3ef07adc678e4cb402c86e25d4bb1` (`dotnet fsi build.fsx source-literal-guard`,
350 scoped files, sha256 `ff1571c48fee526ecff701b34e110e997d98f695d4ddbee81efb26ef1cf78a26`,
353 Compile, 310 references, 29 analyzers, 15 generators, 17 generated trees, 0 generator diagnostics):

| Rule | Head findings | Allowed | Witnesses |
|---|---:|---:|---:|
| `chatwire-max-tokens` | 0 | 0 | 10 |
| `chat-extension-literal` | 0 | 0 | 5 |
| `gpt5-literal` | 0 | 0 | 1 |
| `pending-text` | 0 | 0 | 0 |
| `removed-symbol` | 0 | 0 | 0 |
| `issue-path-root` | 3 | 3 | 0 |
| `number-format` | 15 | 15 | 0 |
| `adapter-count` | 0 | 0 | 0 |
| `test-timeout` | 302 | 302 | 0 |

Micro-benchmark numbers (`dotnet fsi build.fsx bench micro --filter "*CanonicalTranslationBenchmarks*" --job short`,
recorded with no threshold, win-x64):

| Method | Mean | Error | StdDev | Allocated |
|---|---:|---:|---:|---:|
| `AnthropicDecode` | 58.12 us | 55.43 us | 3.038 us | 38,816 B |
| `ChatEncode` | 107.49 us | 17.79 us | 0.975 us | 394,303 B |
| `ChatSseDecode` | 321.18 us | 1,523.83 us | 83.526 us | 111,944 B |
| `AnthropicStreamEncode` | 49.54 us | 11.15 us | 0.611 us | 280 B |

The SDK analyzer independently reproduced the `a2763737` bootstrap baseline: 258 tests without
a timeout across 49 files, 41 above 10,000 ms, and one sleep in
`Ghcp.HostTests.GhcpCliTests.ParserTerminationCannotCutTheThirtySecondDrain`. Four test projects
contributed 157 scoped test files. Checkout, restore, compiler queries and analysis took 56.3 s
on win-x64, against the contract’s 16 s product-only run; these are not a before/after on the same run.
The bootstrap produced zero parse, bind and generator diagnostics.

`dotnet fsi build.fsx oracle-regen --check` exited 0 on a clean detached checkout of
`2407a6fe4ab3ef07adc678e4cb402c86e25d4bb1`, using Bun 1.4.5. All 840 files from 10 scripts matched across two temporary output
trees and the repository. No fixture changed; [`regenerate.json`](0007a-canonical-ir-chat-translation/probes/regenerate.json)
records `committed: true` and an empty `differences` array.

## Translation matrix proof map

Generated from the parsed reference matrix and fixture metadata. Each row below names every matching
fixture and the test that executes it.

| Matrix | Row | Outcome | Fixtures | Test |
|---|---|---|---|---|
| Anthropic Request | System text | Exact | `system-text` | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle` |
| Anthropic Request | User text | Exact | `user-text` | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle` |
| Anthropic Request | User image | Exact | `user-image` | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle` |
| Anthropic Request | User tool_result | Exact | `tool-result-turn-split` | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle` |
| Anthropic Request | tool_result.is_error | Lossy | `tool-result-is-error` | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle` |
| Anthropic Request | User search_result | Lossy | `user-search-result` | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle` |
| Anthropic Request | tool_result search_result content | Lossy | `tool-result-search-result` | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle` |
| Anthropic Request | tool_result tool_reference content | Lossy | `tool-result-tool-reference` | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle` |
| Anthropic Request | tool_result document content | Lossy | `tool-result-document` | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle` |
| Anthropic Request | System tool_addition | Lossy | `system-tool-addition` | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle` |
| Anthropic Request | System tool_removal | Lossy | `system-tool-removal` | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle` |
| Anthropic Request | Assistant text | Exact | `assistant-text` | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle` |
| Anthropic Request | Assistant tool_use | Exact | `assistant-tool-use` | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle` |
| Anthropic Request | Assistant server tool result (for example advisor_tool_result) | Lossy | `assistant-server-tool-result` | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle` |
| Anthropic Request | Assistant thinking history | Lossy | `assistant-thinking-history` | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle` |
| Anthropic Request | Assistant text/tool_use/text interleaving | Lossy | `assistant-interleaving` | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle` |
| Anthropic Request | thinking.enabled | Exact | `thinking-enabled` | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle` |
| Anthropic Request | thinking.adaptive | Lossy | `thinking-adaptive` | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle` |
| Anthropic Request | thinking.disabled | Exact | `thinking-disabled` | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle` |
| Anthropic Request | output_config.effort | Exact | `effort-max-overrides-budget` | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle` |
| Anthropic Request | top_k | Exact | `top-k` | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle` |
| Anthropic Request | service_tier | Unsupported | `service-tier` | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle` |
| Anthropic Request | Function tools | Exact | `function-tools` | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle` |
| Anthropic Request | Anthropic built-ins and client toolsets | Unsupported | `built-in` | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle` |
| OpenAI Response | Single-choice text response | Exact | `response/text-response` | `Ghcp.CodecTests.AnthropicToChatResponseTests.NonStreamMatchesPinnedResponse` |
| OpenAI Response | Single-choice tool call response | Exact | `response/full-message` | `Ghcp.CodecTests.AnthropicToChatResponseTests.NonStreamMatchesPinnedResponse` |
| OpenAI Response | Multiple choices | Lossy | `response/lowest-choice-wins` | `Ghcp.CodecTests.AnthropicToChatResponseTests.NonStreamMatchesPinnedResponse` |
| OpenAI Response | Malformed tool call JSON | Unsupported | `response/bad-tool-arguments` | `Ghcp.CodecTests.AnthropicToChatResponseTests.NonStreamMatchesPinnedResponse` |
| OpenAI Response | finish_reason: content_filter | Lossy | `response/stop-refusal` | `Ghcp.CodecTests.AnthropicToChatResponseTests.NonStreamMatchesPinnedResponse` |
| OpenAI Response | usage.cached_tokens | Exact | `response/usage-cached` | `Ghcp.CodecTests.AnthropicToChatResponseTests.NonStreamMatchesPinnedResponse` |
| OpenAI Response | Missing usage | Exact | `response/usage-missing` | `Ghcp.CodecTests.AnthropicToChatResponseTests.NonStreamMatchesPinnedResponse` |
| OpenAI Stream | Text deltas | Exact | `response/stream-text` | `Ghcp.CodecTests.AnthropicToChatStreamTests.StreamMatchesPinnedEvents` |
| OpenAI Stream | Thinking deltas | Exact | `response/stream-thinking-before-text` | `Ghcp.CodecTests.AnthropicToChatStreamTests.StreamMatchesPinnedEvents` |
| OpenAI Stream | Sequential tool call deltas | Exact | `response/stream-tool-args-before-id` | `Ghcp.CodecTests.AnthropicToChatStreamTests.StreamMatchesPinnedEvents` |
| OpenAI Stream | Interleaved tool call deltas across indexes | Exact | `response/stream-parallel-lanes` | `Ghcp.CodecTests.AnthropicToChatStreamTests.StreamMatchesPinnedEvents` |
| OpenAI Stream | [DONE] without final finish chunk | Lossy | `response/stream-default-stop` | `Ghcp.CodecTests.AnthropicToChatStreamTests.StreamMatchesPinnedEvents` |
| Anthropic Request | User document | Lossy | `user-document` | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle` |


## Mutation proof limits

Recorded 65 of 68 planned mutations. Evidence v1 accepts single-line replacements only in
`src/`, `tools/`, `tests/`, `.harness/`, or `bench/`. The actual targets for m044 (generator import),
m045 (manifest coverage), and m053 (count threshold) are in `docs/evidence/`; adding an unlisted
fixture for m045 would also exceed the one-line replacement format. Those rows remain `not run`.
Their positive provenance and threshold checks are part of CodecTests.

## Mutation proofs

Each recorded pair uses one changed physical line and the same command before and after
byte-for-byte restoration. Every TUnit mutation uses a class-scoped `--treenode-filter`, and each of
the 17 harness mutation runs (`m037`–`m042`, `m049`–`m052`, `m055`–`m061`) invokes
`dotnet fsi build.fsx self-test --filter <case> --json <path>` with red/green JSON verdict files
committed under `docs/evidence/0007a-canonical-ir-chat-translation/probes/self-test-mutations/`
(outside `mutations/` so `evidence-guard` `MUT.orphan-log` stays strict on `.red.txt`/`.green.txt`
log pairs). Each shared Chat shaping row cites one Chat passthrough fixture and one Messages-to-Chat
fixture for the same mutation.

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| m001 | [chat chosen before responses](../../src/Ghcp/Features/WireSelection/WireSelector.cs#L46 "src/Ghcp/Features/WireSelection/WireSelector.cs:46") | `Ghcp.HostTests.MessagesTranslatedParityTests.SelectionDispatchesOnTheExpectedWireOrRejectsBeforeDispatch(9)` | [red](0007a-canonical-ir-chat-translation/mutations/m001.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m001.green.txt) | red |
| m002 | [responses model routed to chat](../../src/Ghcp/Features/WireSelection/WireSelector.cs#L46 "src/Ghcp/Features/WireSelection/WireSelector.cs:46") | `Ghcp.HostTests.MessagesTranslatedParityTests.SelectionDispatchesOnTheExpectedWireOrRejectsBeforeDispatch(8)` | [red](0007a-canonical-ir-chat-translation/mutations/m002.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m002.green.txt) | red |
| m003 | [unknown id rejected](../../src/Ghcp/Features/WireSelection/WireSelector.cs#L55 "src/Ghcp/Features/WireSelection/WireSelector.cs:55") | `Ghcp.CodecTests.WireSelectorTests.UnknownModelWithoutFormatIsTranslated` | [red](0007a-canonical-ir-chat-translation/mutations/m003.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m003.green.txt) | red |
| m004 | [family-native switched to chat](../../src/Ghcp/Features/WireSelection/WireSelector.cs#L39 "src/Ghcp/Features/WireSelection/WireSelector.cs:39") | `Ghcp.HostTests.MessagesTranslatedParityTests.SelectionDispatchesOnTheExpectedWireOrRejectsBeforeDispatch(22)` | [red](0007a-canonical-ir-chat-translation/mutations/m004.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m004.green.txt) | red |
| m005 | [format reaches chat upstream](../../src/Ghcp/Features/GenerativePipeline/GenerativePipelineRunner.Messages.cs#L39 "src/Ghcp/Features/GenerativePipeline/GenerativePipelineRunner.Messages.cs:39") | `Ghcp.HostTests.MessagesParityTests.Sonnet45FormatIsRejectedWithFormat400` | [red](0007a-canonical-ir-chat-translation/mutations/m005.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m005.green.txt) | red |
| m006 | [family id with responses default routed to pending](../../src/Ghcp/Features/WireSelection/WireSelector.cs#L46 "src/Ghcp/Features/WireSelection/WireSelector.cs:46") | `Ghcp.HostTests.MessagesTranslatedParityTests.SelectionDispatchesOnTheExpectedWireOrRejectsBeforeDispatch(21)` | [red](0007a-canonical-ir-chat-translation/mutations/m006.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m006.green.txt) | red |
| m007 | [max_tokens sent](../../src/Ghcp/Features/CopilotChatWire/CopilotChatRequestEncoder.cs#L52 "src/Ghcp/Features/CopilotChatWire/CopilotChatRequestEncoder.cs:52") | `Ghcp.HostTests.MessagesTranslatedParityTests.SelectionDispatchesOnTheExpectedWireOrRejectsBeforeDispatch(12)` | [red](0007a-canonical-ir-chat-translation/mutations/m007.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m007.green.txt) | red |
| m008 | [exclusive sampling applied](../../src/Ghcp/Features/CopilotChatWire/CopilotChatRequestEncoder.cs#L70 "src/Ghcp/Features/CopilotChatWire/CopilotChatRequestEncoder.cs:70") | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle(zero-limit-and-sampling)` | [red](0007a-canonical-ir-chat-translation/mutations/m008.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m008.green.txt) | red |
| m009 | [effort clamped](../../src/Ghcp/Features/CopilotChatWire/CopilotChatRequestEncoder.cs#L182 "src/Ghcp/Features/CopilotChatWire/CopilotChatRequestEncoder.cs:182") | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle(effort-max-overrides-budget)` | [red](0007a-canonical-ir-chat-translation/mutations/m009.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m009.green.txt) | red |
| m010 | [budget thresholds off by one](../../src/Ghcp/Features/CopilotChatWire/CopilotChatRequestShaping.cs#L21 "src/Ghcp/Features/CopilotChatWire/CopilotChatRequestShaping.cs:21") | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle(thinking-budget-24000)` | [red](0007a-canonical-ir-chat-translation/mutations/m010.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m010.green.txt) | red |
| m011 | [checkpoint misplaced](../../src/Ghcp/Features/CopilotChatWire/CopilotChatRequestEncoder.cs#L48 "src/Ghcp/Features/CopilotChatWire/CopilotChatRequestEncoder.cs:48") | `Ghcp.CodecTests.ChatRequestShapingTests.MessagesTranslationMatchesOracle(cache-and-citations)` | [red](0007a-canonical-ir-chat-translation/mutations/m011.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m011.green.txt) | red |
| m012 | [tool_result reordered](../../src/Ghcp/Features/CopilotChatWire/CopilotChatRequestEncoder.Messages.cs#L61 "src/Ghcp/Features/CopilotChatWire/CopilotChatRequestEncoder.Messages.cs:61") | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle(tool-result-turn-split)` | [red](0007a-canonical-ir-chat-translation/mutations/m012.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m012.green.txt) | red |
| m013 | [thinking sent upstream](../../src/Ghcp/Features/CopilotChatWire/CopilotChatRequestEncoder.Messages.cs#L77 "src/Ghcp/Features/CopilotChatWire/CopilotChatRequestEncoder.Messages.cs:77") | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle(assistant-thinking-history)` | [red](0007a-canonical-ir-chat-translation/mutations/m013.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m013.green.txt) | red |
| m014 | [drop not counted](../../src/Ghcp/Features/CopilotChatWire/CopilotChatRequestEncoder.Messages.cs#L169 "src/Ghcp/Features/CopilotChatWire/CopilotChatRequestEncoder.Messages.cs:169") | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle(tool-result-is-error)` | [red](0007a-canonical-ir-chat-translation/mutations/m014.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m014.green.txt) | red |
| m015 | [Messages header rules used](../../src/Ghcp/Features/CopilotChatWire/CopilotChatRequestShaping.cs#L32 "src/Ghcp/Features/CopilotChatWire/CopilotChatRequestShaping.cs:32") | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle(interaction-override)` | [red](0007a-canonical-ir-chat-translation/mutations/m015.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m015.green.txt) | red |
| m016 | [arguments written from raw input bytes instead of the JS serializer](../../src/Ghcp/Features/CopilotChatWire/CopilotChatRequestEncoder.Messages.cs#L364 "src/Ghcp/Features/CopilotChatWire/CopilotChatRequestEncoder.Messages.cs:364") | `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle(tool-arguments-js-serialization)` | [red](0007a-canonical-ir-chat-translation/mutations/m016.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m016.green.txt) | red |
| m017 | [msg_ prefix added](../../src/Ghcp/Features/AnthropicMessagesProtocol/AnthropicMessagesResponseEncoder.cs#L16 "src/Ghcp/Features/AnthropicMessagesProtocol/AnthropicMessagesResponseEncoder.cs:16") | `Ghcp.CodecTests.AnthropicToChatResponseIdTests.PreservesUpstreamResponseId` | [red](0007a-canonical-ir-chat-translation/mutations/m017.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m017.green.txt) | red |
| m018 | [signature invented](../../src/Ghcp/Features/AnthropicMessagesProtocol/AnthropicMessagesResponseEncoder.cs#L43 "src/Ghcp/Features/AnthropicMessagesProtocol/AnthropicMessagesResponseEncoder.cs:43") | `Ghcp.CodecTests.AnthropicToChatResponseTests.NonStreamMatchesPinnedResponse(full-message)` | [red](0007a-canonical-ir-chat-translation/mutations/m018.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m018.green.txt) | red |
| m019 | [cached not subtracted](../../src/Ghcp/Features/CopilotChatWire/CopilotChatResponseFields.cs#L194 "src/Ghcp/Features/CopilotChatWire/CopilotChatResponseFields.cs:194") | `Ghcp.CodecTests.AnthropicToChatResponseTests.NonStreamMatchesPinnedResponse(usage-cached)` | [red](0007a-canonical-ir-chat-translation/mutations/m019.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m019.green.txt) | red |
| m020 | [cache_read omitted at 0](../../src/Ghcp/Features/AnthropicMessagesProtocol/AnthropicMessagesResponseFields.cs#L52 "src/Ghcp/Features/AnthropicMessagesProtocol/AnthropicMessagesResponseFields.cs:52") | `Ghcp.CodecTests.AnthropicToChatResponseTests.UsageCacheReadPreservesMissingNullAndZero` | [red](0007a-canonical-ir-chat-translation/mutations/m020.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m020.green.txt) | red |
| m021 | [unknown stop mapped](../../src/Ghcp/Features/CopilotChatWire/CopilotChatResponseFields.cs#L91 "src/Ghcp/Features/CopilotChatWire/CopilotChatResponseFields.cs:91") | `Ghcp.CodecTests.AnthropicToChatResponseTests.NonStreamMatchesPinnedResponse(stop-unmapped)` | [red](0007a-canonical-ir-chat-translation/mutations/m021.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m021.green.txt) | red |
| m022 | [input re-emitted with .NET number format](../../src/Ghcp/Kernel/JsJson/JsJsonWriter.cs#L75 "src/Ghcp/Kernel/JsJson/JsJsonWriter.cs:75") | `Ghcp.CodecTests.AnthropicToChatResponseTests.NonStreamMatchesPinnedResponse(js-tool-arguments)` | [red](0007a-canonical-ir-chat-translation/mutations/m022.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m022.green.txt) | red |
| m023 | [message_start on usage-only chunk](../../src/Ghcp/Features/CopilotChatWire/CopilotChatSseDecoder.cs#L65 "src/Ghcp/Features/CopilotChatWire/CopilotChatSseDecoder.cs:65") | `Ghcp.CodecTests.AnthropicToChatStreamTests.StreamMatchesPinnedEvents(stream-usage-only-first)` | [red](0007a-canonical-ir-chat-translation/mutations/m023.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m023.green.txt) | red |
| m024 | [buffered args lost](../../src/Ghcp/Features/CopilotChatWire/CopilotChatSseDecoder.cs#L235 "src/Ghcp/Features/CopilotChatWire/CopilotChatSseDecoder.cs:235") | `Ghcp.CodecTests.AnthropicToChatStreamTests.StreamMatchesPinnedEvents(stream-tool-args-before-id)` | [red](0007a-canonical-ir-chat-translation/mutations/m024.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m024.green.txt) | red |
| m025 | [blocks closed in order](../../src/Ghcp/Features/CopilotChatWire/CopilotChatSseDecoder.cs#L95 "src/Ghcp/Features/CopilotChatWire/CopilotChatSseDecoder.cs:95") | `Ghcp.CodecTests.AnthropicToChatStreamTests.StreamMatchesPinnedEvents(stream-text-after-tool)` | [red](0007a-canonical-ir-chat-translation/mutations/m025.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m025.green.txt) | red |
| m026 | [error closes blocks](../../src/Ghcp/Features/CopilotChatWire/CopilotChatSseDecoder.cs#L145 "src/Ghcp/Features/CopilotChatWire/CopilotChatSseDecoder.cs:145") | `Ghcp.CodecTests.AnthropicToChatStreamTests.StreamMatchesPinnedEvents(stream-mid-error)` | [red](0007a-canonical-ir-chat-translation/mutations/m026.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m026.green.txt) | red |
| m027 | [ping emitted](../../src/Ghcp/Features/AnthropicMessagesProtocol/AnthropicMessagesStreamEncoder.cs#L20 "src/Ghcp/Features/AnthropicMessagesProtocol/AnthropicMessagesStreamEncoder.cs:20") | `Ghcp.CodecTests.AnthropicToChatStreamTests.StreamMatchesPinnedEvents(stream-text)` | [red](0007a-canonical-ir-chat-translation/mutations/m027.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m027.green.txt) | red |
| m028 | [EOF not finalized](../../src/Ghcp/Features/CopilotChatWire/CopilotChatSseDecoder.Stream.cs#L81 "src/Ghcp/Features/CopilotChatWire/CopilotChatSseDecoder.Stream.cs:81") | `Ghcp.CodecTests.AnthropicToChatStreamTests.StreamMatchesPinnedEvents(stream-eof)` | [red](0007a-canonical-ir-chat-translation/mutations/m028.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m028.green.txt) | red |
| m029 | [generation check removed](../../src/Ghcp/Kernel/Conversation/RequestBufferLease.cs#L119 "src/Ghcp/Kernel/Conversation/RequestBufferLease.cs:119") | `Ghcp.CodecTests.RequestBufferLeaseTests.DecoderBorrowFailsAfterRelease` | [red](0007a-canonical-ir-chat-translation/mutations/m029.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m029.green.txt) | red |
| m030 | [double dispose](../../src/Ghcp/Kernel/Conversation/RequestBufferLease.cs#L111 "src/Ghcp/Kernel/Conversation/RequestBufferLease.cs:111") | `Ghcp.CodecTests.RequestBufferLeaseTests.TextReadFailsAfterRelease` | [red](0007a-canonical-ir-chat-translation/mutations/m030.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m030.green.txt) | red |
| m031 | [handler still owns buffer](../../src/Ghcp/Features/Messages/MessagesHandler.cs#L9 "src/Ghcp/Features/Messages/MessagesHandler.cs:9") | `Ghcp.HostTests.MessagesTranslatedParityDispatchTests.UnknownModelBodyReachesChatUpstream` | [red](0007a-canonical-ir-chat-translation/mutations/m031.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m031.green.txt) | red |
| m032 | [field silently dropped](../../src/Ghcp/Features/CopilotChatWire/CopilotChatRequestEncoder.cs#L29 "src/Ghcp/Features/CopilotChatWire/CopilotChatRequestEncoder.cs:29") | `Ghcp.CodecTests.FidelityListsTests.EachIgnoredOccurrenceIsCounted(unknown-fields, lossy_field_ignored:context_management)` | [red](0007a-canonical-ir-chat-translation/mutations/m032.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m032.green.txt) | red |
| m033 | [semantic entry ignored](../../src/Ghcp/Features/CopilotChatWire/CopilotChatRequestEncoder.cs#L200 "src/Ghcp/Features/CopilotChatWire/CopilotChatRequestEncoder.cs:200") | `Ghcp.HostTests.MessagesTranslatedParityTests.RejectedTranslationNeverCallsChat(service-tier)` | [red](0007a-canonical-ir-chat-translation/mutations/m033.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m033.green.txt) | red |
| m034 | [corpus oracle byte edited](../../tests/Ghcp.CodecTests/Fixtures/Corpus/messages/synthetic/positive-top-k.oracle.json#L10 "tests/Ghcp.CodecTests/Fixtures/Corpus/messages/synthetic/positive-top-k.oracle.json:10") | `Ghcp.CodecTests.CorpusTests.RequestMatchesOracle(synthetic, positive-top-k)` | [red](0007a-canonical-ir-chat-translation/mutations/m034.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m034.green.txt) | red |
| m035 | [source label removed from one meta.json](../../tests/Ghcp.CodecTests/Fixtures/Corpus/messages/synthetic/positive-top-k.meta.json#L2 "tests/Ghcp.CodecTests/Fixtures/Corpus/messages/synthetic/positive-top-k.meta.json:2") | `Ghcp.CodecTests.SyntheticCorpusLayoutTests.EveryMetadataFileDeclaresSyntheticSource` | [red](0007a-canonical-ir-chat-translation/mutations/m035.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m035.green.txt) | red |
| m036 | [a file planted under messages/claude-code/](../../tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj#L18 "tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj:18") | `Ghcp.CodecTests.SyntheticCorpusLayoutTests.FilesAreOnlyUnderMessagesSynthetic` | [red](0007a-canonical-ir-chat-translation/mutations/m036.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m036.green.txt) | red |
| m037 | [rule matches text instead of syntax (comment plant fails)](../../.harness/analyzers/SourceRules.fs#L458 ".harness/analyzers/SourceRules.fs:458") | `harness:source-literal-guard.comment` | [red](0007a-canonical-ir-chat-translation/mutations/m037.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m037.green.txt) | red |
| m038 | [empty-scope check removed (vacuous pathspec passes)](../../.harness/analyzers/SourceRules.fs#L489 ".harness/analyzers/SourceRules.fs:489") | `harness:source-literal-guard.empty-scope` | [red](0007a-canonical-ir-chat-translation/mutations/m038.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m038.green.txt) | red |
| m039 | [adapter-count off by one](../../.harness/analyzers/SourceRules.fs#L355 ".harness/analyzers/SourceRules.fs:355") | `harness:adapter-count.second-adapter` | [red](0007a-canonical-ir-chat-translation/mutations/m039.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m039.green.txt) | red |
| m040 | [unbound node skipped instead of reported](../../.harness/analyzers/SourceRules.fs#L278 ".harness/analyzers/SourceRules.fs:278") | `harness:source-literal-guard.unbound` | [red](0007a-canonical-ir-chat-translation/mutations/m040.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m040.green.txt) | red |
| m041 | [generators not run (bind errors reappear)](../../.harness/analyzers/ProjectCompilation.fs#L475 ".harness/analyzers/ProjectCompilation.fs:475") | `harness:source-literal-guard.clean` | [red](0007a-canonical-ir-chat-translation/mutations/m041.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m041.green.txt) | red |
| m042 | [interpolation form dropped from number-format](../../.harness/analyzers/SourceRules.fs#L284 ".harness/analyzers/SourceRules.fs:284") | `harness:number-format.interpolation` | [red](0007a-canonical-ir-chat-translation/mutations/m042.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m042.green.txt) | red |
| m043 | [one oracle byte edited by hand (sha mismatch)](../../tests/Ghcp.CodecTests/Fixtures/JsJson/numbers.oracle.json#L29 "tests/Ghcp.CodecTests/Fixtures/JsJson/numbers.oracle.json:29") | `Ghcp.CodecTests.TranslationOracleProvenanceTests.ManifestsCoverEveryFixture` | [red](0007a-canonical-ir-chat-translation/mutations/m043.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m043.green.txt) | red |
| m044 | a generator whose ghc-proxy import is removed | not run | not run | not run | not run |
| m045 | a fixture not named in any manifest | not run | not run | not run | not run |
| m046 | ["R" used for integers](../../src/Ghcp/Kernel/JsJson/JsNumberText.cs#L44 "src/Ghcp/Kernel/JsJson/JsNumberText.cs:44") | `Ghcp.CodecTests.JsJsonNumberSyntaxTests.DecimalAndExponentCutoverMatchesOracle(83)` | [red](0007a-canonical-ir-chat-translation/mutations/m046.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m046.green.txt) | red |
| m047 | [integer-like keys not hoisted](../../src/Ghcp/Kernel/JsJson/JsJsonTree.cs#L180 "src/Ghcp/Kernel/JsJson/JsJsonTree.cs:180") | `Ghcp.CodecTests.JsJsonTests.ValueMatchesOracle(0)` | [red](0007a-canonical-ir-chat-translation/mutations/m047.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m047.green.txt) | red |
| m048 | [exponent written E+/e-07](../../src/Ghcp/Kernel/JsJson/JsNumberText.cs#L112 "src/Ghcp/Kernel/JsJson/JsNumberText.cs:112") | `Ghcp.CodecTests.JsJsonNumberSyntaxTests.DecimalAndExponentCutoverMatchesOracle(12)` | [red](0007a-canonical-ir-chat-translation/mutations/m048.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m048.green.txt) | red |
| m049 | [zero-match filter exits 0](../../.harness/Cli.fs#L624 ".harness/Cli.fs:624") | `harness:cli.zero-match-filter` | [red](0007a-canonical-ir-chat-translation/mutations/m049.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m049.green.txt) | red |
| m050 | [trx-counts threshold compare inverted](../../.harness/TrxCounters.fs#L260 ".harness/TrxCounters.fs:260") | `harness:trx-counts.below-threshold` | [red](0007a-canonical-ir-chat-translation/mutations/m050.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m050.green.txt) | red |
| m051 | [@failed ignored](../../.harness/TrxCounters.fs#L258 ".harness/TrxCounters.fs:258") | `harness:trx-counts.failed` | [red](0007a-canonical-ir-chat-translation/mutations/m051.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m051.green.txt) | red |
| m052 | [evidence-clauses --verify path check removed](../../.harness/EvidenceClauses.fs#L57 ".harness/EvidenceClauses.fs:57") | `harness:evidence-clauses.path-outside` | [red](0007a-canonical-ir-chat-translation/mutations/m052.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m052.green.txt) | red |
| m053 | a threshold lowered in count-thresholds.json | not run | not run | not run | not run |
| m054 | [one rule removed from source-literal-rules.json (SelfTestCoverageTests red)](../../.harness/source-literal-rules.json#L29 ".harness/source-literal-rules.json:29") | `Ghcp.CodecTests.SelfTestCoverageTests.EveryContractCasePassed` | [red](0007a-canonical-ir-chat-translation/mutations/m054.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m054.green.txt) | red |
| m055 | [test-timeout rule removed (plant passes)](../../.harness/analyzers/SourceRules.fs#L108 ".harness/analyzers/SourceRules.fs:108") | `harness:source-literal-guard.test-timeout` | [red](0007a-canonical-ir-chat-translation/mutations/m055.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m055.green.txt) | red |
| m056 | [scrape-guard misses extra banned API uses in a modified waived file (waiver-growth plant passes)](../../.harness/analyzers/ScrapeRules.fs#L286 ".harness/analyzers/ScrapeRules.fs:286") | `harness:scrape.waiver-grew`; `harness:scrape.waiver-binding-scope` | [red](0007a-canonical-ir-chat-translation/mutations/m056.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m056.green.txt) | red |
| m057 | [baseline subset check removed (grow plant passes)](../../.harness/SourceLiteralGuard.fs#L142 ".harness/SourceLiteralGuard.fs:142") | `harness:test-timeout.allowlist-grow` | [red](0007a-canonical-ir-chat-translation/mutations/m057.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m057.green.txt) | red |
| m058 | [bootstrap set equality bypassed (bootstrap plant passes)](../../.harness/SourceLiteralGuard.fs#L145 ".harness/SourceLiteralGuard.fs:145") | `harness:test-timeout.baseline-bootstrap` | [red](0007a-canonical-ir-chat-translation/mutations/m058.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m058.green.txt) | red |
| m059 | [adding-commit subject check removed (readded plant passes)](../../.harness/SourceLiteralGuard.fs#L165 ".harness/SourceLiteralGuard.fs:165") | `harness:test-timeout.baseline-readded` | [red](0007a-canonical-ir-chat-translation/mutations/m059.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m059.green.txt) | red |
| m060 | [one finding kind dropped (its planted-* case passes)](../../.harness/analyzers/SourceRules.fs#L381 ".harness/analyzers/SourceRules.fs:381") | `harness:test-timeout.planted-over` | [red](0007a-canonical-ir-chat-translation/mutations/m060.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m060.green.txt) | red |
| m061 | [test-timeout scope excludes existing test sources (docs-only plant goes red)](../../.harness/analyzers/SourceRules.fs#L143 ".harness/analyzers/SourceRules.fs:143") | `harness:test-timeout.docs-only` | [red](0007a-canonical-ir-chat-translation/mutations/m061.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m061.green.txt) | red |
| m062 | [bypass shared thinking profile on one dispatch path](../../src/Ghcp/Features/CopilotChatWire/CopilotChatRequestShaping.cs#L21 "src/Ghcp/Features/CopilotChatWire/CopilotChatRequestShaping.cs:21") | `Ghcp.CodecTests.CopilotChatWireRequestTests.RequestFixtureMatchesOracle(budget-base)`; `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle(thinking-enabled)` | [red](0007a-canonical-ir-chat-translation/mutations/m062.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m062.green.txt) | red |
| m063 | [bypass shared cache checkpoints on one dispatch path](../../src/Ghcp/Features/CopilotChatWire/CopilotChatRequestShaping.cs#L27 "src/Ghcp/Features/CopilotChatWire/CopilotChatRequestShaping.cs:27") | `Ghcp.CodecTests.ChatRequestShapingTests.ChatPassthroughMatchesOracle(sys-null)`; `Ghcp.CodecTests.ChatRequestShapingTests.MessagesTranslationMatchesOracle(cache-and-citations)` | [red](0007a-canonical-ir-chat-translation/mutations/m063.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m063.green.txt) | red |
| m064 | [bypass shared stream_options on one dispatch path](../../src/Ghcp/Features/CopilotChatWire/CopilotChatRequestShaping.cs#L24 "src/Ghcp/Features/CopilotChatWire/CopilotChatRequestShaping.cs:24") | `Ghcp.CodecTests.CopilotChatWireRequestTests.RequestFixtureMatchesOracle(stream-opts-only)`; `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle(stream-options)` | [red](0007a-canonical-ir-chat-translation/mutations/m064.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m064.green.txt) | red |
| m065 | [bypass shared initiator inference on one dispatch path](../../src/Ghcp/Features/CopilotRequestHeaders/InitiatorResolution.cs#L14 "src/Ghcp/Features/CopilotRequestHeaders/InitiatorResolution.cs:14") | `Ghcp.CodecTests.ChatRequestShapingTests.ChatPassthroughMatchesOracle(agent-turns)`; `Ghcp.CodecTests.ChatRequestShapingTests.MessagesTranslationMatchesOracle(cache-and-citations)` | [red](0007a-canonical-ir-chat-translation/mutations/m065.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m065.green.txt) | red |
| m066 | [bypass shared interaction defaults on one dispatch path](../../src/Ghcp/Features/CopilotRequestHeaders/InitiatorResolution.cs#L27 "src/Ghcp/Features/CopilotRequestHeaders/InitiatorResolution.cs:27") | `Ghcp.CodecTests.ChatRequestShapingTests.ChatPassthroughMatchesOracle(agent-turns)`; `Ghcp.CodecTests.ChatRequestShapingTests.MessagesTranslationMatchesOracle(cache-and-citations)` | [red](0007a-canonical-ir-chat-translation/mutations/m066.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m066.green.txt) | red |
| m067 | [bypass shared X-Interaction-Id generation on one dispatch path](../../src/Ghcp/Features/CopilotRequestHeaders/InitiatorResolution.cs#L28 "src/Ghcp/Features/CopilotRequestHeaders/InitiatorResolution.cs:28") | `Ghcp.CodecTests.ChatRequestShapingTests.ChatPassthroughMatchesOracle(budget-only-null-effort)`; `Ghcp.CodecTests.ChatRequestShapingTests.MessagesTranslationMatchesOracle(cache-and-citations)` | [red](0007a-canonical-ir-chat-translation/mutations/m067.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m067.green.txt) | red |
| m068 | [bypass shared vision detection on one dispatch path](../../src/Ghcp/Features/CopilotRequestHeaders/InitiatorResolution.cs#L41 "src/Ghcp/Features/CopilotRequestHeaders/InitiatorResolution.cs:41") | `Ghcp.CodecTests.CopilotChatWireRequestTests.RequestFixtureMatchesOracle(vision-on)`; `Ghcp.CodecTests.AnthropicToChatRequestTests.RequestFixtureMatchesOracle(user-image)` | [red](0007a-canonical-ir-chat-translation/mutations/m068.red.txt) | [green](0007a-canonical-ir-chat-translation/mutations/m068.green.txt) | red |
