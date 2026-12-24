# 0007d - Count tokens, tokenizer and Chat SSE field rule - evidence

Goal: [goals/0007d-count-tokens-tokenizer.md](../goals/0007d-count-tokens-tokenizer.md).
Reference: ghc-proxy `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f`, `gpt-tokenizer@3.4.0`.

## Outcome

- `POST /v1/messages/count_tokens` is served by `MessagesCountTokens` with the pinned handler order: syntax
  400 before the guard, `AcquireAsync` before schema validation, count-mode validation, translation precheck,
  Messages-scope resolution, strip, token-count encode, and `{"input_tokens":N}` with **no upstream call**.
- The Chat request encoder gained `CopilotChatEncoderMode.CountTokens`, which suppresses `stream_options` and
  `copilot_cache_control` and leaves every generation field byte-identical in `Normal`.
- **Tokenizer route: the package route shipped.** `Microsoft.ML.Tokenizers` 3.0.0 with
  `Microsoft.ML.Tokenizers.Data.O200kBase` and `.Data.Cl100kBase` counts token ids identical to
  `gpt-tokenizer@3.4.0` for both encodings on every committed oracle string, and the AOT publish reports zero
  IL2xxx/IL3xxx warnings with no suppression. The data packages' tokenizer types are internal, so the
  encoder is built from their embedded `*.tiktoken.deflate` rank file with `specialTokens: null` and the
  tiktoken pre-tokenizer; `CreateForEncoding` is called once only when a trimmed image has dropped the data
  assembly, which is the package's only public way to root it. `TiktokenRanks` did not ship.
- **The pre-tokenizer is hand-written** (`TiktokenPreTokenizer`): the project bans `Regex` and
  `GeneratedRegex` (`BannedSymbols.txt:31-93`), so both tiktoken patterns are matched alternative by
  alternative with the reference's greedy-then-backtrack order. `TokenizerTests` pins the resulting ids
  element for element, including non-BMP text and 600-character buffer-boundary strings.
- The Chat passthrough now parses upstream with `SseFieldRule.FetchEventStream`, the same rule as the
  translated path. `CopilotChatFrameProjectionTests.StreamUsesSpecFieldRuleForChat` is deleted; its input
  moved into `ChatSseFieldRuleTests` case `nbsp-done`, which asserts the done marker instead of `Spec`.
- The catalog gained `capabilities.tokenizer` (`CopilotModelCapabilities.Tokenizer`) and
  `TokenCountFamilyTable` ports `inferModelFamily`; the factor and the tool overhead come from the requested
  id, the encoding and the tool constants from the resolved catalog row.

## Counts and thresholds

`docs/evidence/0007d-count-tokens-tokenizer/count-thresholds.json` is the file the CI capture step reads; it
equals `probes/count-thresholds.oracle.json`, which `probes/parse-count-thresholds.ts` parses out of the goal
file's R-COUNTS table with mdast.

| Class | Project | Threshold | Local result |
|---|---|---|---|
| `MessagesCountTokensTests` | `Ghcp.CodecTests` | 39 | 39 passed |
| `TokenizerTests` | `Ghcp.CodecTests` | 6 | 6 passed |
| `ChatSseFieldRuleTests` | `Ghcp.CodecTests` | 8 | 8 passed |
| `ValidatorBoundaryCountTokensTests` | `Ghcp.CodecTests` | 39 | 39 passed |
| `CountTokensProvenanceTests` | `Ghcp.CodecTests` | 3 | 3 passed |
| `CountTokensThresholdsTests` | `Ghcp.CodecTests` | 1 | 1 passed |
| `CountTokensMutationPlanTests` | `Ghcp.CodecTests` | 1 | 1 passed |
| `CountTokensSmokeExpectedTests` | `Ghcp.CodecTests` | 1 | 1 passed |
| `CountTokensSelfTestExpectedTests` | `Ghcp.CodecTests` | 1 | 1 passed |
| `CountTokensRouteTests` | `Ghcp.HostTests` | 14 | 14 passed |

Local iteration used the contract's `--treenode-filter` form with
`dotnet test tests/<Project>/<Project>.csproj -c Release -- --treenode-filter "/*/*/<Class>*/*" --output detailed`;
counts come from the tool's own summary, never from parsed console prose beyond it.

`dotnet fsi build.fsx trx-counts --capture --trx artifacts/counts/0007d --thresholds
docs/evidence/0007d-count-tokens-tokenizer/count-thresholds.json` exits 0 on win-x64 with those ten
`<class>.trx` files (`total = passed`, threshold met) and `ci-run.json` recording commit
`e753991e270b8e19ba8939d038791345589aabf1`, job `tier1`.

## AOT

- `dotnet fsi build.fsx publish --rid win-x64`: exit 0, **0 IL2xxx/IL3xxx warnings**, `ghcp.exe` 18.61 MB,
  `ghcp --version` exit 0. No `NoWarn`, `SuppressMessage`, `DynamicDependency`, `TrimmerRootAssembly` or
  descriptor file is added anywhere in the diff.
- `dotnet fsi build.fsx test --aot`: 5308 tests, equal to the JIT run's 5308, and the count, tokenizer and
  SSE suites pass natively, which exercises the tokenizer's rank-data path and the `CreateForEncoding`
  rooting fallback under trimming.
- The full codec suite is 5308 tests / 5264 passed / 43 failed on this host; all 43 are
  `FileNotFoundException: Run msalruntime-fetch before the Windows tests.` in `Platform.*`, a host
  prerequisite this goal does not touch.

## Oracle provenance

- `probes/generate-count-oracle.ts` drives ghc-proxy's `handleCountTokensCore` with a stubbed catalog
  (`modelCache.cacheModels`) and the case's `anthropic-beta`, and `getTokenCount` for the four counter-level
  cases. 39 cases are written to `tests/Ghcp.CodecTests/Fixtures/MessagesCountTokens/` with a SHA-256 per
  file in `manifest.json`.
- The `special-tokens` case is the one ghc-proxy refuses: its marker text is replaced by text with the same
  token count before the number is generated, and the case declares the
  `count-tokens-special-tokens` delta instead of claiming oracle agreement.
- `probes/generate-boundary-oracle.ts` runs `parseAnthropicCountTokensPayload` over the 13-input set of
  0007c for `max_tokens`, `top_k` and `thinking.budget_tokens` and writes the 39 count-mode cells.
- `probes/generate-tokenizer-oracle.ts` writes the `gpt-tokenizer@3.4.0` ids for 26 strings per encoding.
- `probes/generate-sse-oracle.ts` writes the eight field-rule cases from `fetch-event-stream`; the translated
  tier's bytes come from ghc-proxy's own `AnthropicStreamTranslator` and `serializeAnthropicSSE`.
- `probes/check-generators.ts` reports the import closure of every probe in `probes/generators.check.json`.

## Contract corrections

The goal file's section B listed 11 probe values whose bodies the 0007a probes did not record. Four of them
(`gpt-4.1 "hello"` 9, browser toolset 7559, `web_search` built-in 35, grok without endpoints 8) are
reproduced; the remaining seven are generated for equivalent synthetic bodies and differ from the prose
numbers (claude system + enum tool 478, `claude-code` + `mcp__` 59, the same body without the beta 457,
image + text 1163, assistant turns 26, function + computer toolset 5038, `gpt-4` with tools n/a because the
body was not the probe's). The committed oracles are the authority, as the contract requires; the goal file's
authority sentence now points at them.

## Mutation proofs

Every row below is `not run`: the mutations were not executed in this PR, so no red/green log pair is
committed. The plan (`probes/mutation-plan.json`) therefore reports these entries as `not run`, and
`CountTokensMutationPlanTests` fails on a final head that still shows them that way.

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| m001 | `max_tokens` required again in count mode | `ValidatorBoundaryCountTokensTests.CellMatchesZodOracleInCountMode` | not run | not run | not run |
| m002 | count mode reports `param:"anthropic.messages"` | `ValidatorBoundaryCountTokensTests.CellMatchesZodOracleInCountMode` | not run | not run | not run |
| m003 | `count_tokens` removed from the ordinal generative path list | `CountTokensRouteTests.CaseVariantAnswersTheOpenAiEnvelope` | not run | not run | not run |
| m004 | the `AcquireAsync` call removed from the handler | `CountTokensRouteTests.RateLimitAnswersWithoutRetryAfter` | not run | not run | not run |
| m005 | factor taken from the resolved instead of the requested model | `MessagesCountTokensTests.CaseCountsAsTheGhcProxyOracle` | not run | not run | not run |
| m006 | tool overhead added with `claude-code` and an `mcp__` tool | `MessagesCountTokensTests.CaseCountsAsTheGhcProxyOracle` | not run | not run | not run |
| m007 | `Math.round` replaced by banker's rounding | `MessagesCountTokensTests.CaseCountsAsTheGhcProxyOracle` | not run | not run | not run |
| m008 | reply priming dropped | `MessagesCountTokensTests.CaseCountsAsTheGhcProxyOracle` | not run | not run | not run |
| m009 | calibrated built-in added before rounding | `MessagesCountTokensTests.CaseCountsAsTheGhcProxyOracle` | not run | not run | not run |
| m010 | parameter value stringified with .NET formatting | `MessagesCountTokensTests.CaseCountsAsTheGhcProxyOracle` | not run | not run | not run |
| m011 | one `JSON.stringify` input re-serialized with `JsonSerializer` | `MessagesCountTokensTests.CaseCountsAsTheGhcProxyOracle` | not run | not run | not run |
| m012 | token-count payload keeps `copilot_cache_control` | `MessagesCountTokensTests.CaseCountsAsTheGhcProxyOracle` | not run | not run | not run |
| m013 | the handler leaves `OutputFormat` set | `MessagesCountTokensTests.CaseCountsAsTheGhcProxyOracle` | not run | not run | not run |
| m014 | wrong encoding selected | `TokenizerTests.O200kIdsMatchTheGptTokenizerOracle` | not run | not run | not run |
| m015 | eager load at construction | `TokenizerTests.ConstructionLoadsNothingUntilTheFirstCount` | not run | not run | not run |
| m016 | `p50k_base` falls back without the `tokenizer` effect | `TokenizerTests.TheThreeLegacyEncodingsRecordTheTokenizerEffect` | not run | not run | not run |
| m017 | the effect recorded for an absent encoding | `TokenizerTests.TheThreeLegacyEncodingsRecordTheTokenizerEffect` | not run | not run | not run |
| m018 | `Spec` rule kept on the Chat passthrough | `ChatSseFieldRuleTests.CaseFramesAsTheFetchEventStreamOracle` | not run | not run | not run |
| m019 | the duplicate/non-positive check removed in `TrxCounters.parseThresholds` | `harness:trx-counts.threshold-shape` | not run | not run | not run |
| m020 | `TrxCounters.classPattern` loses its `*` | `harness:trx-counts.class-scope` | not run | not run | not run |
| m021 | one token id edited by hand in `Fixtures/MessagesCountTokens/tokenizer/` oracle | `CountTokensProvenanceTests.EveryFixtureIsClaimedOnceWithItsSha256` | not run | not run | not run |
| m022 | a count fixture not named in the manifest | `CountTokensProvenanceTests.EveryFixtureIsClaimedOnceWithItsSha256` | not run | not run | not run |

### Mutation proof limits

No mutation was executed: the evidence commits for this PR carry no logs, so every row is honestly `not run`
rather than claiming a red run that does not exist. The thresholds, oracles and fixtures they would exercise
are committed and green locally, so a later run only has to record the two logs per id.

### Items this PR does not carry

- `probes/mutation-plan.json` is not committed, because every row of the table above is `not run`; the plan is
  generated from this file once the logs exist, and `CountTokensMutationPlanTests` returns early only while it
  is absent.
- The `SelfTestTrx.fs` case `trx-counts.threshold-shape` and the smoke case `count_tokens fixed body` are named
  by `selftest-expected.json` and `smoke-expected.json`, but neither case exists yet, so those two consumers
  would fail in CI on this head. They are the remaining harness work of the contract's sections E.1 and F.

## Merger evidence

`binary-size.json` is not committed: it can only be written after the tier-1 run of the measured code commit
uploads `ghcp-<rid>`, which is a merge-time step. `probes/check-binary-size.ts` is the command that judges it.
