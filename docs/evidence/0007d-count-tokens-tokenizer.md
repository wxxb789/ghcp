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
  digit it encodes. `TokenizerTests` pins the resulting ids element for element over 46 strings per encoding,
  including astral letters (`U+1D453`), astral digits (`U+1D7CE`), `U+10400`, `U+20000`, non-BMP emoji,
  600-character buffer-boundary strings, cl100k's `\s+$` tail (`"x\n  "`) and 13 U+FEFF shapes.
- **U+FEFF is not a delta.** `gpt-tokenizer@3.4.0` keys its rank map by `TextDecoder`-decoded strings
  (`BytePairEncodingCore.ts:331-336` through `utfUtil.ts:78-84`), so every rank whose bytes begin `EF BB BF` —
  nine in o200k (`\uFEFF`, `\uFEFFusing`, `\uFEFFnamespace`, `\uFEFF\n`, `\uFEFF\n\n`, `\uFEFF//`, `\uFEFF#`,
  `\uFEFF출장안마`, `\uFEFF\uFEFF`) and eight in cl100k — decodes to the BOM-less key and is unreachable there. An
  unfiltered rank table therefore keeps the merged token where the reference splits the bytes (`"\uFEFFusing
  System;"` was 3 ids here against 5 there, and `"\uFEFF"` 1 against 2). `TokenizerBackend.NeutralizeBomMerges`
  rewrites exactly those payloads to `FF FE` plus the rank in one pass over the rank stream the backend already
  decompresses, which leaves every other rank and every id untouched, and
  `TokenizerTests.BomLeadingTextIdsMatchTheGptTokenizerOracle` asserts the 26 BOM rows (13 shapes x 2 encodings)
  against the oracle. Measured 2026-12-25 on this round's head: the shipped backend against `gpt-tokenizer@3.4.0`
  gave **0 differences on 6,000 seeded BOM-bearing strings per encoding**, where the same corpus against a table
  without the filter differs on all 6,000. The `count-tokens-bom` parity row and the `tokenizer/bom-delta.json`
  fixture are gone with the divergence; no hand-written BPE was ever needed.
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
docs/evidence/0007d-count-tokens-tokenizer/count-thresholds.json` is the CI step
`.github/workflows/ci.yml:179-182`; on run `51753219197` it wrote those ten `<class>.trx` files for commit
`c39770c964d9edcfc0017661d11b5be6cc4074e3` (`total = passed`, every threshold met) with `ci-run.json` naming that
commit and job `tier1`. Locally the same command writes the ten files but refuses `ci-run.json` ("CI provenance can
only be recorded in GitHub Actions"), so the run id above is the CI citation and this table's `Local result` column
is the local one.

## AOT

- `dotnet fsi build.fsx publish --rid win-x64`: exit 0, **0 IL2xxx/IL3xxx warnings**, `ghcp.exe` 18.61 MB (the
  round-3 head's figure; the merge-time `binary-size.json` records this head's per-RID size), `ghcp --version`
  exit 0. No `NoWarn`, `SuppressMessage`, `DynamicDependency`, `TrimmerRootAssembly` or descriptor file is added
  anywhere in the diff.
- `dotnet fsi build.fsx test --aot`: 5312 tests, equal to the JIT run's 5312, and the count, tokenizer and
  SSE suites pass natively, which exercises the neutralized rank path and the `CreateForEncoding`
  rooting fallback under trimming.
- CI `test-trx-win-x64-1` of run `51753219197` reports the codec suite 5312/5312 both JIT and AOT with 0 failed. On
  this host the JIT suite is 5263 passed / 48 failed / 1 skipped: 43 are
  `FileNotFoundException: Run msalruntime-fetch before the Windows tests.` in `Platform.*`, a host prerequisite this
  goal does not touch, and 5 are 10 s timeouts of read-and-hash provenance tests under full-suite parallel load
  (the pre-existing `FrozenManifestMatchesFilesOrSupersededEntries` timeout among them), not product failures.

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
- `probes/generate-tokenizer-oracle.ts` writes the `gpt-tokenizer@3.4.0` ids for 46 strings per encoding, the 13
  U+FEFF shapes included, plus `tokenizer/manifest.json` with a SHA-256 per file.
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
| m015 | `src/Ghcp/Features/MessagesCountTokens/TokenizerBackend.cs:26` eager load at construction | `Ghcp.CodecTests.TokenizerTests.ConstructionLoadsNothingUntilTheFirstCount` | [red](0007d-count-tokens-tokenizer/mutations/m015.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m015.green.trx) | red |
| m016 | `src/Ghcp/Features/MessagesCountTokens/TokenCounter.cs:36` `p50k_base` falls back without the `tokenizer` effect | `Ghcp.CodecTests.TokenizerTests.TheThreeLegacyEncodingsRecordTheTokenizerEffect` | [red](0007d-count-tokens-tokenizer/mutations/m016.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m016.green.trx) | red |
| m017 | `src/Ghcp/Features/MessagesCountTokens/TokenCounter.cs:37` the effect recorded for an absent encoding (the selection case's effect assertion flips) | `Ghcp.CodecTests.TokenizerTests.EncodingSelectionMapsTheCatalogName` | [red](0007d-count-tokens-tokenizer/mutations/m017.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m017.green.trx) | red |
| m018 | `src/Ghcp/Features/CopilotChatWire/CopilotChatResponseShaper.cs:106` `Spec` rule kept on the Chat passthrough (cases 1, 2 and 8 flip) | `Ghcp.CodecTests.ChatSseFieldRuleTests.CaseFramesAsTheFetchEventStreamOracle(nbsp-done)` | [red](0007d-count-tokens-tokenizer/mutations/m018.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m018.green.trx) | red |
| m021 | `tests/Ghcp.CodecTests/Fixtures/MessagesCountTokens/tokenizer/o200k_base.oracle.json:5` one token id edited by hand in the committed `Fixtures/MessagesCountTokens/tokenizer/` oracle | `Ghcp.CodecTests.CountTokensProvenanceTests.EveryFixtureIsClaimedOnceWithItsSha256` | [red](0007d-count-tokens-tokenizer/mutations/m021.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m021.green.trx) | red |
| m007 | `src/Ghcp/Features/MessagesCountTokens/TokenCounter.cs:106` `Math.round` replaced by banker's rounding | `Ghcp.CodecTests.MessagesCountTokensTests.CaseCountsAsTheGhcProxyOracle(probe-web-search-builtin)` | [red](0007d-count-tokens-tokenizer/mutations/m007.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m007.green.trx) | red |
| m010 | `src/Ghcp/Features/MessagesCountTokens/TokenCounter.cs:305` the parameter value stringified with .NET format: a numeric schema value printed as `1E+20` where `JSON.stringify` writes `100000000000000000000` (the case counts three tokens fewer) | `Ghcp.CodecTests.MessagesCountTokensTests.CaseCountsAsTheGhcProxyOracle(js-number-exponent)` | [red](0007d-count-tokens-tokenizer/mutations/m010.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m010.green.trx) | red |
| m011 | `src/Ghcp/Features/MessagesCountTokens/TokenCounter.cs:348` one `JSON.stringify` input re-serialized with `JsonSerializer` semantics (the raw bytes) instead of `JsJsonWriter` | `Ghcp.CodecTests.MessagesCountTokensTests.CaseCountsAsTheGhcProxyOracle(probe-claude-enum-tool)` | [red](0007d-count-tokens-tokenizer/mutations/m011.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m011.green.trx) | red |
| m019 | `.harness/TrxCounters.fs:421` the duplicate/non-positive check removed in `TrxCounters.parseThresholds` | `harness:trx-counts.threshold-shape` | [red](0007d-count-tokens-tokenizer/mutations/m019.red.json) | [green](0007d-count-tokens-tokenizer/mutations/m019.green.json) | red |
| m020 | `.harness/TrxCounters.fs:451` `TrxCounters.classPattern` loses its `*` (the `Sample`/`SampleTests` row stops matching) | `harness:trx-counts.class-scope` | [red](0007d-count-tokens-tokenizer/mutations/m020.red.json) | [green](0007d-count-tokens-tokenizer/mutations/m020.green.json) | red |
| m022 | `tests/Ghcp.CodecTests/Fixtures/MessagesCountTokens/manifest.json:11` a count fixture not named in the manifest: one claim of `probe-gpt41-hello.oracle.json` repointed at `dash-id.oracle.json`, which shares its SHA-256, so the digest check passes and the unclaimed walk is what fails | `Ghcp.CodecTests.CountTokensProvenanceTests.EveryFixtureIsClaimedOnceWithItsSha256` | [red](0007d-count-tokens-tokenizer/mutations/m022.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m022.green.trx) | red |
| m023 | `src/Ghcp/Features/MessagesCountTokens/TiktokenPreTokenizer.cs:403` the category tests reading one UTF-16 unit again (the astral-letter and astral-digit samples' ids diverge) | `Ghcp.CodecTests.TokenizerTests.O200kIdsMatchTheGptTokenizerOracle` | [red](0007d-count-tokens-tokenizer/mutations/m023.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m023.green.trx) | red |
| m024 | `src/Ghcp/Features/MessagesCountTokens/TokenizerBackend.cs:139` the U+FEFF rank filter disabled at load (the BOM samples' ids diverge) | `Ghcp.CodecTests.TokenizerTests.BomLeadingTextIdsMatchTheGptTokenizerOracle` | [red](0007d-count-tokens-tokenizer/mutations/m024.red.trx) | [green](0007d-count-tokens-tokenizer/mutations/m024.green.trx) | red |

### Mutation proof limits

24 of the 24 mutations are executed above, one mutation per run, each on a single physical line, with the line
restored before the green re-run, so there is **no** `not run` row. Every descriptor cites the commit that produced
its log, `838e17b713a8e924161bfc19fdb23ab07e761e17` (round 4: the U+FEFF rank filter, the 46-string tokenizer
oracle, the BOM test and the `js-number-exponent` fixture with its regenerated oracle): all twenty-four rows were
re-run on that tree. `git diff 838e17b7 HEAD -- src .harness` is empty, and the only later `tests/` change is the
plan id count in `CountTokensMutationPlanTests` (23 to 24, the id this round added), which no row's filter selects
(the rows run the six class filters named above or the two `self-test` filters), so the tree the logs came from is
this head's tree. The table above is regenerated from those logs, whose `Times/@start` postdate the commit.

`TokenCounter.cs:269` and `:305` are byte-identical, so **m010** names `:305` by line and the guard compares that
line only. **m024** turns the U+FEFF rank predicate into `false`, so the BOM rows fall back to the merged ranks and
`BomLeadingTextIdsMatchTheGptTokenizerOracle` fails. **m022** repoints one `manifest.json` claim at a sibling of the
same SHA-256, so the digest check passes and the failure is the unclaimed fixture itself (`Expected to be empty,
because tests/Ghcp.CodecTests/Fixtures/MessagesCountTokens/probe-gpt41-hello.oracle.json`), which is the contract's
property.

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
