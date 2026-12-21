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

This working tree is not an implementation commit. CI, committed-head regeneration and
mutation evidence are not attested here.

The SDK analyzer independently reproduced the `a2763737` bootstrap baseline: 258 tests without
a timeout across 49 files, 41 above 10,000 ms, and one sleep in
`Ghcp.HostTests.GhcpCliTests.ParserTerminationCannotCutTheThirtySecondDrain`. Four test projects
contributed 157 scoped test files. Checkout, restore, compiler queries and analysis took 56.3 s
on win-x64, against the contract’s 16 s product-only run; these are not a before/after on the same run.
The bootstrap produced zero parse, bind and generator diagnostics.

`dotnet fsi build.fsx oracle-regen --check` exited 0 and matched 784 files from 10 scripts across
two temporary trees and the working tree. It verified 28 synthetic requests and provenance
without attesting a committed head.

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

The stage instruction prohibits creating commits. The contract requires an ancestor commit
containing the code and tests and a clean tree for each mutation. These mutation logs therefore
cannot be recorded during this stage. No log is claimed for a dirty tree or for the base SHA.
The same restriction prevents a CI attestation for the implementation commit and a final-head
oracle regeneration attestation. The verifier must reproduce the runs after committing the code.

## Mutation proofs

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| m001 | chat chosen before responses | not run | not run | not run | not run |
| m002 | responses model routed to chat | not run | not run | not run | not run |
| m003 | unknown id rejected | not run | not run | not run | not run |
| m004 | family-native switched to chat | not run | not run | not run | not run |
| m005 | format reaches chat upstream | not run | not run | not run | not run |
| m006 | family id with responses default routed to pending | not run | not run | not run | not run |
| m007 | max_tokens sent | not run | not run | not run | not run |
| m008 | exclusive sampling applied | not run | not run | not run | not run |
| m009 | effort clamped | not run | not run | not run | not run |
| m010 | budget thresholds off by one | not run | not run | not run | not run |
| m011 | checkpoint misplaced | not run | not run | not run | not run |
| m012 | tool_result reordered | not run | not run | not run | not run |
| m013 | thinking sent upstream | not run | not run | not run | not run |
| m014 | drop not counted | not run | not run | not run | not run |
| m015 | Messages header rules used | not run | not run | not run | not run |
| m016 | arguments written from raw input bytes instead of the JS serializer | not run | not run | not run | not run |
| m017 | msg_ prefix added | not run | not run | not run | not run |
| m018 | signature invented | not run | not run | not run | not run |
| m019 | cached not subtracted | not run | not run | not run | not run |
| m020 | cache_read omitted at 0 | not run | not run | not run | not run |
| m021 | unknown stop mapped | not run | not run | not run | not run |
| m022 | input re-emitted with .NET number format | not run | not run | not run | not run |
| m023 | message_start on usage-only chunk | not run | not run | not run | not run |
| m024 | buffered args lost | not run | not run | not run | not run |
| m025 | blocks closed in order | not run | not run | not run | not run |
| m026 | error closes blocks | not run | not run | not run | not run |
| m027 | ping emitted | not run | not run | not run | not run |
| m028 | EOF not finalized | not run | not run | not run | not run |
| m029 | generation check removed | not run | not run | not run | not run |
| m030 | double dispose | not run | not run | not run | not run |
| m031 | handler still owns buffer | not run | not run | not run | not run |
| m032 | field silently dropped | not run | not run | not run | not run |
| m033 | semantic entry ignored | not run | not run | not run | not run |
| m034 | corpus oracle byte edited | not run | not run | not run | not run |
| m035 | source label removed from one meta.json | not run | not run | not run | not run |
| m036 | a file planted under messages/claude-code/ | not run | not run | not run | not run |
| m037 | rule matches text instead of syntax (comment plant fails) | not run | not run | not run | not run |
| m038 | empty-scope check removed (vacuous pathspec passes) | not run | not run | not run | not run |
| m039 | adapter-count off by one | not run | not run | not run | not run |
| m040 | unbound node skipped instead of reported | not run | not run | not run | not run |
| m041 | generators not run (bind errors reappear) | not run | not run | not run | not run |
| m042 | interpolation form dropped from number-format | not run | not run | not run | not run |
| m043 | one oracle byte edited by hand (sha mismatch) | not run | not run | not run | not run |
| m044 | a generator whose ghc-proxy import is removed | not run | not run | not run | not run |
| m045 | a fixture not named in any manifest | not run | not run | not run | not run |
| m046 | "R" used for integers | not run | not run | not run | not run |
| m047 | integer-like keys not hoisted | not run | not run | not run | not run |
| m048 | exponent written E+/e-07 | not run | not run | not run | not run |
| m049 | zero-match filter exits 0 | not run | not run | not run | not run |
| m050 | trx-counts threshold compare inverted | not run | not run | not run | not run |
| m051 | @failed ignored | not run | not run | not run | not run |
| m052 | evidence-clauses --verify path check removed | not run | not run | not run | not run |
| m053 | a threshold lowered in count-thresholds.json | not run | not run | not run | not run |
| m054 | one rule removed from source-literal-rules.json (SelfTestCoverageTests red) | not run | not run | not run | not run |
| m055 | test-timeout rule removed (plant passes) | not run | not run | not run | not run |
| m056 | scrape-guard misses extra banned API uses in a modified waived file (waiver-growth plant passes) | not run | not run | not run | not run |
| m057 | baseline subset check removed (grow plant passes) | not run | not run | not run | not run |
| m058 | bootstrap set equality bypassed (bootstrap plant passes) | not run | not run | not run | not run |
| m059 | adding-commit subject check removed (readded plant passes) | not run | not run | not run | not run |
| m060 | one finding kind dropped (its planted-* case passes) | not run | not run | not run | not run |
| m061 | test-timeout scope excludes existing test sources (docs-only plant goes red) | not run | not run | not run | not run |
| m062 | bypass shared thinking profile on one dispatch path | not run | not run | not run | not run |
| m063 | bypass shared cache checkpoints on one dispatch path | not run | not run | not run | not run |
| m064 | bypass shared stream_options on one dispatch path | not run | not run | not run | not run |
| m065 | bypass shared initiator inference on one dispatch path | not run | not run | not run | not run |
| m066 | bypass shared interaction defaults on one dispatch path | not run | not run | not run | not run |
| m067 | bypass shared X-Interaction-Id generation on one dispatch path | not run | not run | not run | not run |
| m068 | bypass shared vision detection on one dispatch path | not run | not run | not run | not run |
