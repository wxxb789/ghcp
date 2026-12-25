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
  alternative with the reference's greedy-then-backtrack order. Both reference patterns carry the `u` flag,
  so every category test and every run consumes whole code points: a surrogate pair is the single letter or
  digit it encodes. `TokenizerTests` pins the resulting ids element for element over 33 strings per encoding,
  including astral letters (`U+1D453`), astral digits (`U+1D7CE`), `U+10400`, `U+20000`, non-BMP emoji and
  600-character buffer-boundary strings, and cl100k's `\s+$` tail (`"x\n  "`).
- **U+FEFF is the one declared divergence** (`count-tokens-bom`): `gpt-tokenizer@3.4.0` keys its rank map by
  `TextDecoder`-decoded strings, so a token whose bytes start with the BOM decodes to the BOM-less key and the
  package emits two byte tokens where the shipped backend keeps one. Probed 2026-12-24 through
  `TokenizerBackend.Backend.EncodeToIds` against the pinned package: `"\uFEFF"` is `[3305]`/`[5574]` here and
  `[171,3299]`/`[5416,123]` there, `"\uFEFFimport os\n"` 4 tokens against 5, `"a\uFEFFb"` 3 against 4,
  `"\uFEFF\uFEFF"` 2 against 4 (cl100k) and 1 against 4 (o200k); a BOM after other bytes stays inside the piece
  and agrees (`" \uFEFF"` `[76880]`/`[71280]`, `"the \uFEFF BOM"` identical in both encodings).
  `Fixtures/MessagesCountTokens/tokenizer/bom-delta.json` carries both sides for all twelve rows and
  `TokenizerTests.BomDeltaMatchesTheDeclaredDivergence` asserts the declared ids, keeps the delta flag honest, and
  would fail on a package that closes the gap. Matching instead of declaring would need a hand-written BPE over
  the rank files, which D3 rejects.
- The Chat passthrough now parses upstream with `SseFieldRule.FetchEventStream`, the same rule as the
  translated path. `CopilotChatFrameProjectionTests.StreamUsesSpecFieldRuleForChat` was renamed, not deleted:
  its input is preserved as `ChatSseFieldRuleTests` case `CaseFramesAsTheFetchEventStreamOracle(nbsp-done)`,
  which asserts the done marker instead of `Spec`.
- The catalog gained `capabilities.tokenizer` (`CopilotModelCapabilities.Tokenizer`) and
  `TokenCountFamilyTable` ports `inferModelFamily`; the factor and the tool overhead come from the requested
  id, the encoding and the tool constants from the resolved catalog row.

## Counts and thresholds

`docs/evidence/0007d-count-tokens-tokenizer/count-thresholds.json` is the file the CI capture step reads; it
equals `probes/count-thresholds.oracle.json`, which `probes/parse-count-thresholds.ts` parses out of the goal
file's R-COUNTS table with mdast.

| Class | Project | Threshold | Local result |
|---|---|---|---|
| `MessagesCountTokensTests` | `Ghcp.CodecTests` | 42 | 42 passed |
| `TokenizerTests` | `Ghcp.CodecTests` | 7 | 7 passed |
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
  cases. 42 cases are written to `tests/Ghcp.CodecTests/Fixtures/MessagesCountTokens/` with a SHA-256 per
  file in `manifest.json`.
- The `special-tokens` case is the one ghc-proxy refuses: its marker text is replaced by text with the same
  token count before the number is generated, and the case declares the
  `count-tokens-special-tokens` delta instead of claiming oracle agreement.
- `probes/generate-boundary-oracle.ts` runs `parseAnthropicCountTokensPayload` over the 13-input set of
  0007c for `max_tokens`, `top_k` and `thinking.budget_tokens` and writes the 39 count-mode cells.
- `probes/generate-tokenizer-oracle.ts` writes the `gpt-tokenizer@3.4.0` ids for 33 strings per encoding and
  `tokenizer/bom-delta.json` (both sides of the `count-tokens-bom` divergence, 12 rows).
- `probes/generate-sse-oracle.ts` writes the eight field-rule cases from `fetch-event-stream`; the translated
  tier's bytes come from ghc-proxy's own `AnthropicStreamTranslator` and `serializeAnthropicSSE`.
- `probes/check-generators.ts` reports the import closure of every probe in `probes/generators.check.json`.

## Contract corrections

The goal file's section B listed 11 probe values whose bodies the 0007a probes did not record. Four of them
(`gpt-4.1 "hello"` 9, browser toolset 7559, `web_search` built-in 35, grok without endpoints 8) are
reproduced unchanged; the other seven moved and the goal file's authority paragraph now carries the generated
numbers (`gpt-4` `19`, claude system + enum tool `478`, `claude-code` + `mcp__` `59`, the same body without
the beta `457`, image + text `1163`, assistant turns `26`, function + computer toolset `5038`), so prose,
contract and oracle agree. The fixture metas' own "contract probe value" notes were regenerated from the same
corrected source.

## Self-test case deviation

`trx-counts.threshold-shape` asserts the predicate directly (`TrxCounters.parseThresholds` over the duplicate
and zero plants, message equality included) and does not call `TrxCounters.run`. `run` reports through
`eprintfn`, and the harness's `cli.blank-filter` case builds the whole self-test case list in an isolated tree
that requires an empty stderr for an unrelated filter, so the entry-point half cannot live in the shared list;
the `trx-counts --capture` step is the command that owns that shape.

## Mutation proofs

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| m001 | `src/Ghcp/Features/AnthropicMessagesProtocol/AnthropicMessagesRequestValidator.cs:228` `max_tokens` required again in count mode | `Ghcp.CodecTests.ValidatorBoundaryCountTokensTests.CellMatchesZodOracleInCountMode(thinking-budget-zero)` | [red](0007d-count-tokens-tokenizer/mutations/m001.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m001.green.trx) | red |
| m002 | `src/Ghcp/Features/AnthropicMessagesProtocol/AnthropicMessagesRequestValidator.cs:55` count mode reports `param:"anthropic.messages"` | `Ghcp.CodecTests.ValidatorBoundaryCountTokensTests.CellMatchesZodOracleInCountMode(thinking-budget-neg-max)` | [red](0007d-count-tokens-tokenizer/mutations/m002.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m002.green.trx) | red |
| m003 | `src/Ghcp/Hosting/GhcpApplication.cs:221` `count_tokens` removed from the ordinal generative path list | `Ghcp.HostTests.CountTokensRouteTests.RateLimitAnswersWithoutRetryAfter` | [red](0007d-count-tokens-tokenizer/mutations/m003.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m003.green.trx) | red |
| m004 | `src/Ghcp/Features/MessagesCountTokens/MessagesCountTokensHandler.cs:98` the `AcquireAsync` call removed from the handler (the 429 and 403 cases answer 200 instead) | `Ghcp.HostTests.CountTokensRouteTests.RateLimitAnswersWithoutRetryAfter` | [red](0007d-count-tokens-tokenizer/mutations/m004.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m004.green.trx) | red |
| m005 | `src/Ghcp/Features/MessagesCountTokens/TokenCounter.cs:100` factor by resolved instead of requested model | `Ghcp.CodecTests.MessagesCountTokensTests.CaseCountsAsTheGhcProxyOracle(family-fallback-non-claude)` | [red](0007d-count-tokens-tokenizer/mutations/m005.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m005.green.trx) | red |
| m006 | `src/Ghcp/Features/MessagesCountTokens/TokenCounter.cs:138` overhead added with `claude-code` + `mcp__` | `Ghcp.CodecTests.MessagesCountTokensTests.CaseCountsAsTheGhcProxyOracle(probe-claude-code-mcp)` | [red](0007d-count-tokens-tokenizer/mutations/m006.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m006.green.trx) | red |
| m008 | `src/Ghcp/Features/MessagesCountTokens/TokenCounter.cs:82` priming dropped | `Ghcp.CodecTests.MessagesCountTokensTests.CaseCountsAsTheGhcProxyOracle(js-array-type)` | [red](0007d-count-tokens-tokenizer/mutations/m008.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m008.green.trx) | red |
| m009 | `src/Ghcp/Features/MessagesCountTokens/TokenCounter.cs:107` calibrated builtin added before rounding | `Ghcp.CodecTests.MessagesCountTokensTests.CaseCountsAsTheGhcProxyOracle(probe-computer-toolset)` | [red](0007d-count-tokens-tokenizer/mutations/m009.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m009.green.trx) | red |
| m012 | `src/Ghcp/Features/CopilotChatWire/CopilotChatRequestEncoder.cs:16` token-count payload keeps `copilot_cache_control` | `Ghcp.CodecTests.MessagesCountTokensTests.CaseCountsAsTheGhcProxyOracle(multiple-tool-calls)` | [red](0007d-count-tokens-tokenizer/mutations/m012.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m012.green.trx) | red |
| m013 | `src/Ghcp/Features/MessagesCountTokens/MessagesCountTokensHandler.cs:152` the handler leaves `OutputFormat` set (the format case turns 400) | `Ghcp.CodecTests.MessagesCountTokensTests.CaseCountsAsTheGhcProxyOracle(format-accepted)` | [red](0007d-count-tokens-tokenizer/mutations/m013.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m013.green.trx) | red |
| m014 | `src/Ghcp/Features/MessagesCountTokens/TokenCounter.cs:34` wrong encoding selected | `Ghcp.CodecTests.TokenizerTests.EncodingSelectionMapsTheCatalogName` | [red](0007d-count-tokens-tokenizer/mutations/m014.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m014.green.trx) | red |
| m015 | `src/Ghcp/Features/MessagesCountTokens/TokenizerBackend.cs:25` eager load at construction | `Ghcp.CodecTests.TokenizerTests.ConstructionLoadsNothingUntilTheFirstCount` | [red](0007d-count-tokens-tokenizer/mutations/m015.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m015.green.trx) | red |
| m016 | `src/Ghcp/Features/MessagesCountTokens/TokenCounter.cs:36` `p50k_base` falls back without the `tokenizer` effect | `Ghcp.CodecTests.TokenizerTests.TheThreeLegacyEncodingsRecordTheTokenizerEffect` | [red](0007d-count-tokens-tokenizer/mutations/m016.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m016.green.trx) | red |
| m017 | `src/Ghcp/Features/MessagesCountTokens/TokenCounter.cs:37` the effect recorded for an absent encoding (the selection case's effect assertion flips) | `Ghcp.CodecTests.TokenizerTests.EncodingSelectionMapsTheCatalogName` | [red](0007d-count-tokens-tokenizer/mutations/m017.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m017.green.trx) | red |
| m018 | `src/Ghcp/Features/CopilotChatWire/CopilotChatResponseShaper.cs:106` `Spec` rule kept on the Chat passthrough (cases 1, 2 and 8 flip) | `Ghcp.CodecTests.ChatSseFieldRuleTests.CaseFramesAsTheFetchEventStreamOracle(nbsp-done)` | [red](0007d-count-tokens-tokenizer/mutations/m018.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m018.green.trx) | red |
| m021 | `tests/Ghcp.CodecTests/Fixtures/MessagesCountTokens/tokenizer/o200k_base.oracle.json:5` one token id edited by hand in the committed `Fixtures/MessagesCountTokens/tokenizer/` oracle | `Ghcp.CodecTests.CountTokensProvenanceTests.EveryFixtureIsClaimedOnceWithItsSha256` | [red](0007d-count-tokens-tokenizer/mutations/m021.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m021.green.trx) | red |
| m007 | `src/Ghcp/Features/MessagesCountTokens/TokenCounter.cs:106` `Math.round` replaced by banker's rounding | `Ghcp.CodecTests.MessagesCountTokensTests.CaseCountsAsTheGhcProxyOracle(probe-web-search-builtin)` | [red](0007d-count-tokens-tokenizer/mutations/m007.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m007.green.trx) | red |
| m010 | `src/Ghcp/Features/MessagesCountTokens/TokenCounter.cs:305` the parameter value rendered as empty text instead of `Stringify(value)` (all three JS-coercion parameter cases flip) | `Ghcp.CodecTests.MessagesCountTokensTests.CaseCountsAsTheGhcProxyOracle(js-number-exponent)` | [red](0007d-count-tokens-tokenizer/mutations/m010.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m010.green.trx) | red |
| m011 | `src/Ghcp/Features/MessagesCountTokens/TokenCounter.cs:348` one `JSON.stringify` input re-serialized with `JsonSerializer` semantics (the raw bytes) instead of `JsJsonWriter` | `Ghcp.CodecTests.MessagesCountTokensTests.CaseCountsAsTheGhcProxyOracle(probe-claude-enum-tool)` | [red](0007d-count-tokens-tokenizer/mutations/m011.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m011.green.trx) | red |
| m019 | `.harness/TrxCounters.fs:421` the duplicate/non-positive check removed in `TrxCounters.parseThresholds` | `harness:trx-counts.threshold-shape` | [red](0007d-count-tokens-tokenizer/mutations/m019.red.json) | [green](0007d-count-tokens-tokenizer/mutations/m019.green.json) | red |
| m020 | `.harness/TrxCounters.fs:451` `TrxCounters.classPattern` loses its `*` (the `Sample`/`SampleTests` row stops matching) | `harness:trx-counts.class-scope` | [red](0007d-count-tokens-tokenizer/mutations/m020.red.json) | [green](0007d-count-tokens-tokenizer/mutations/m020.green.json) | red |
| m022 | `tests/Ghcp.CodecTests/Fixtures/MessagesCountTokens/manifest.json:11` a count fixture not named in the manifest: one claim of `probe-gpt41-hello.oracle.json` repointed at `dash-id.oracle.json`, which shares its SHA-256, so the digest check passes and the unclaimed walk is what fails | `Ghcp.CodecTests.CountTokensProvenanceTests.EveryFixtureIsClaimedOnceWithItsSha256` | [red](0007d-count-tokens-tokenizer/mutations/m022.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m022.green.trx) | red |
| m023 | `src/Ghcp/Features/MessagesCountTokens/TiktokenPreTokenizer.cs:403` the category tests reading one UTF-16 unit again (the astral-letter and astral-digit samples' ids diverge) | `Ghcp.CodecTests.TokenizerTests.O200kIdsMatchTheGptTokenizerOracle` | [red](0007d-count-tokens-tokenizer/mutations/m023.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m023.green.trx) | red |

### Mutation proof limits

23 of the 23 mutations are executed above, one mutation per run, each on a single physical line, with the line
restored before the green re-run, so there is **no** `not run` row. Every descriptor cites the merge commit that
produced its log, `4a3fb9ee48e8a285b92ad6fafb87052153254ce8` (the `origin/main` merge on top of this goal's round-3
work): all twenty-three rows were re-run on that tree, and `git diff 4a3fb9ee HEAD -- src .harness` is empty. The
only later `tests/` change is `CountTokensSelfTestExpectedTests.cs`, which no row's filter selects (the rows run
`MessagesCountTokensTests`, `TokenizerTests`, `ChatSseFieldRuleTests`, `ValidatorBoundaryCountTokensTests`,
`CountTokensProvenanceTests` and `CountTokensRouteTests`, or the two `self-test` filters). The table above is
regenerated from those logs, whose `Times/@start` postdate the commit.

`TokenCounter.cs:269` and `:305` are byte-identical, so **m010** names `:305` by line and the guard compares that
line only. **m022** repoints one `manifest.json` claim at a sibling of the same SHA-256, so the digest check passes
and the failure is the unclaimed fixture itself (`Expected to be empty, because
tests/Ghcp.CodecTests/Fixtures/MessagesCountTokens/probe-gpt41-hello.oracle.json`), which is the contract's property.

`probes/mutation-plan.json` is committed: `parse-mutation-plan.ts` derives it from the goal's test-quality table
and this table, so a row is `caught` only when it carries `red` and both logs;
`CountTokensMutationPlanTests` requires every row to be `caught` and both of its logs to exist.

## Self-test and smoke artifacts

`selftest.json` and its `selftest.ci-run.json` receipt (job `guards`, suite `self-test`, runId `51701779905`,
attempt 1, linux-x64, SHA-256 over the bytes) are the **CI** pair downloaded from the guards job of run
`51701779905` (commit `5c5bf71`, the head at the time), not a local artifact; the receipt names that commit, so it
is not presented as the merged head's own run. `CountTokensSelfTestExpectedTests` prefers `artifacts/selftest.json` plus
`artifacts/selftest.ci-run.json` (or `GHCP_SELFTEST_RESULTS` plus that receipt) and falls back to this committed
pair only when no CI artifact is present, verifying the digest before it reads any case, so a substituted file
fails rather than skips. The only failing cases in that artifact are
`dependency-guard.CL-7.{prefix,unsigned,native-fixture}`, which none of the six expected names covers.
`CountTokensSmokeExpectedTests` reads `artifacts/smoke.json` from the published win-x64 binary (`count_tokens
fixed body`, 45 checks, `ok: true`).

## Merger evidence

`binary-size.json` is not committed: it can only be written after the tier-1 run of the measured code commit
uploads `ghcp-<rid>`, which is a merge-time step. `probes/check-binary-size.ts` is the command that judges it.
