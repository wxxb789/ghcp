# Goal 0007c — first implementation evidence

The rewrite vocabulary matrix, the validator integer boundary set and the legacy JS-number migration
land together. The pinned reference for every oracle is ghc-proxy `ee0b3d5`
(`ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f`); `probes/generate-validator-boundaries.ts` imports its
zod payload parsers from that checkout and records either the accepted payload or the `HTTPError`
envelope it would send.

Two boundaries are worth stating up front:

- `ghc-proxy` does not validate `max_completion_tokens` (its Chat schema is loose). ghcp validates it,
  which is the existing `chat-validation-current-fields` delta; each of the 13 Chat cells for that
  field records the delta as an RFC 6902 patch from the accepted oracle payload to the 400 envelope
  ghcp returns, exactly as `Fixtures/OpenAiChatProtocol/invalid/mct-2p53.*` does.
- The Responses boundary cells live under `Fixtures/ValidatorBoundaries/responses`, outside
  `Fixtures/OpenAiResponsesProtocol/`: 0012's `OracleProvenanceTests` scans that root recursively and
  requires every file there to be claimed by a 0012 manifest entry. 0007c's own
  `NumberHardeningProvenanceTests` claims the new root instead.

## Regeneration

```text
reference: Q:/repos/ghc-proxy at ee0b3d5 (src/ read from the pinned blobs)
bun: 1.5.0
GHCP_REPO_ROOT=<repo> NODE_PATH="<reference>/node_modules;<temp>/pin" \
  bun docs/evidence/0007c-rewriter-number-hardening/probes/generate-validator-boundaries.ts
GHCP_REPO_ROOT=<repo> NODE_PATH="<reference>/node_modules" \
  bun docs/evidence/0007c-rewriter-number-hardening/probes/parse-mutation-plan.ts
GHCP_REPO_ROOT=<repo> NODE_PATH="<reference>/node_modules" \
  bun docs/evidence/0007c-rewriter-number-hardening/probes/check-generators.ts
```

`<temp>/pin` holds `ghc-proxy` extracted from the pinned commit, so `ghc-proxy/src/...` resolves
without touching the working reference checkout. `generate-validator-boundaries.manifest.json` lists
all 572 generated files with their sha256. `generators.check.json` records every probe's import
closure: the generator imports `ghc-proxy/src/...`; `parse-mutation-plan.ts` imports
`mdast-util-from-markdown`, `mdast-util-gfm` and `micromark-extension-gfm` and declares its two input
files.

## Filtered counts

| Suite (CodecTests) | Threshold | Source |
|---|---:|---|
| `RewriteVocabularyMatrix` | 1404 | 9 depths x 4 shapes x 39 members, counted from `Enum.GetValues<T>()` |
| `RewriteVocabularyMatrixCoverage` | 1 | the literal 9 x 4 x member-count equality |
| `ValidatorBoundaryMessages` | 39 | 13 inputs x `max_tokens`, `top_k`, `thinking.budget_tokens` |
| `ValidatorBoundaryChat` | 65 | 13 inputs x `max_tokens`, `max_completion_tokens`, `n`, `seed`, `thinking_budget` |
| `ValidatorBoundaryResponses` | 39 | 13 inputs x `max_output_tokens`, `max_tool_calls`, `context_management[0].compact_threshold` |
| `JsNumberSites` | 15 | five numbers at each of the three migrated sites |
| `NumberHardeningProvenance` | 2 | boundary manifest, probes and generators |
| `NumberHardeningThresholds` | 1 | committed thresholds equal the R-COUNTS literals |
| `NumberHardeningMutationPlan` | 1 | one id per planned mutation, at most 10% unproven |

`RewriteVocabularyMatrixFramesTests` (36 cases), `RewriteVocabularyMatrixFactsTests` (2 cases per facts-marked
predicate) and `RewriteVocabularyMatrixSpotTests` (3 cases) are not threshold rows: the frames class exists so the
"shape flattened by one level" mutation has a small red log, the facts class proves the marked and unmarked facts
decisions agree across executors, and the spot class runs the three matrix cases the executor mutations turn red so
each of those logs stays scoped. `RewriteVocabularyMatrix*` is a `trx-counts` class prefix, so the CI run executes
1446 cases for that row against its 1404 floor (1404 matrix + 1 coverage + 36 frames + 2 facts + 3 spots).

## Validator parity

The generated cells are the reference's own zod results. ghcp already matched all of them: on the
first run of the 143 cells, 39 Messages, 65 Chat and 39 Responses cells passed with no divergence to
fix, so this PR records "0 fixes" for `OpenAiChatRequestValidator` and
`OpenAiResponsesRequestValidator` and "0 fixes" for `AnthropicMessagesRequestValidator`. The two
`-9007199254740992` cells per field carry the two issues zod emits, in zod's order: `too_small` for
the safe-integer bound, then `too_small` for `>=0`/`>0`.

## Self-test results

`source-literal-guard` reports `issue-path-root` 0 matches / 0 allowed (was 3 / 3) and
`number-format` 9 matches / 9 allowed (was 15 / 15, nine matches across the six permanent members).
`test-timeout` stays at its frozen `a2763737` baseline of 176 matches, all allowed. The one new
plant, `source-literal-guard.issue-path-root.appended-path`, passes: `Issue([.. path, name])` is a
two-element collection built from a parameter and is not a finding, while the existing
`issue-path-root` and `issue-path-root.array` plants still report.

## Mutation proofs

Each recorded pair is one changed physical line, restored byte-for-byte before the green run. Test
rows cite a class-scoped TUnit TRX; the analyzer row cites the guard's own self-test case and its
JSON verdict.

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| m001 | object-frame path capacity `src/Ghcp/Kernel/JsonRewrite/JsonRewriteStream.Frames.cs:47` | `Ghcp.CodecTests.RewriteVocabularyMatrixSpotTests.Spot(63, objects, JsonPatchPredicate·Null)` | [red](0007c-rewriter-number-hardening/mutations/m001.red.trx) | [green](0007c-rewriter-number-hardening/mutations/m001.green.trx) | red |
| m002 | depth source `tests/Ghcp.CodecTests/RewriteVocabularyMatrixTests.cs:17` | `Ghcp.CodecTests.RewriteVocabularyMatrixCoverageTests.GeneratedCasesMatchTheLiteralVocabularyFactors` | [red](0007c-rewriter-number-hardening/mutations/m002.red.trx) | [green](0007c-rewriter-number-hardening/mutations/m002.green.trx) | red |
| m003 | one container frame skipped `tests/Ghcp.CodecTests/VocabularyFrame.cs:27` | `Ghcp.CodecTests.RewriteVocabularyMatrixFramesTests.WrapperReachesTheCaseDepth(objects, 15)` | [red](0007c-rewriter-number-hardening/mutations/m003.red.trx) | [green](0007c-rewriter-number-hardening/mutations/m003.green.trx) | red |
| m004 | stream arm silent for placeholder thinking `src/Ghcp/Kernel/JsonRewrite/JsonRewriteStream.Arrays.cs:380` | `Ghcp.CodecTests.RewriteVocabularyMatrixSpotTests.Spot(32, alternating-array-first, JsonPatchPredicate·MessagesPlaceholderThinking)` | [red](0007c-rewriter-number-hardening/mutations/m004.red.trx) | [green](0007c-rewriter-number-hardening/mutations/m004.green.trx) | red |
| m005 | array predicate throws for chat-delta-role-dropped `src/Ghcp/Kernel/JsonRewrite/JsonRewritePredicates.cs:107` | `Ghcp.CodecTests.RewriteVocabularyMatrixSpotTests.Spot(33, objects, JsonPatchPredicate·ChatDeltaRoleDropped)` | [red](0007c-rewriter-number-hardening/mutations/m005.red.trx) | [green](0007c-rewriter-number-hardening/mutations/m005.green.trx) | red |
| m006 | marker number text `src/Ghcp/Kernel/JsonRewrite/SubagentMarkerValue.cs:76` | `Ghcp.CodecTests.JsNumberSitesTests.MarkerScalarMatchesJavaScript(1E-07, 1e-7)` | [red](0007c-rewriter-number-hardening/mutations/m006.red.trx) | [green](0007c-rewriter-number-hardening/mutations/m006.green.trx) | red |
| m007 | stream clamp number text `src/Ghcp/Kernel/JsonRewrite/JsonRewriteStream.cs:302` | `Ghcp.CodecTests.JsNumberSitesTests.StreamClampReemitsJavaScriptBytes(0, 1e-7, null, 1e-7)` | [red](0007c-rewriter-number-hardening/mutations/m007.red.trx) | [green](0007c-rewriter-number-hardening/mutations/m007.green.trx) | red |
| m008 | max-token caller path `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatRequestValidator.Fields.cs:186` | `Ghcp.CodecTests.ValidatorBoundaryChatTests.CellMatchesZodOracle(max-tokens-fraction)` | [red](0007c-rewriter-number-hardening/mutations/m008.red.trx) | [green](0007c-rewriter-number-hardening/mutations/m008.green.trx) | red |
| m009 | penalty caller path `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatRequestValidator.Fields.cs:244` | `Ghcp.CodecTests.OpenAiChatRequestValidatorTests.InvalidFixtureMatchesOracle(freq-high)` | [red](0007c-rewriter-number-hardening/mutations/m009.red.trx) | [green](0007c-rewriter-number-hardening/mutations/m009.green.trx) | red |
| m010 | issue-path analyzer plant `.harness/analyzers/SourceRules.fs:189` | `harness:source-literal-guard.issue-path-root` | [red](0007c-rewriter-number-hardening/mutations/m010.red.json) | [green](0007c-rewriter-number-hardening/mutations/m010.green.json) | red |
| m011 | Chat unsafe-int early return `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatRequestValidator.Fields.cs:159` | `Ghcp.CodecTests.ValidatorBoundaryChatTests.CellMatchesZodOracle(max-tokens-neg-max-minus-one)` | [red](0007c-rewriter-number-hardening/mutations/m011.red.trx) | [green](0007c-rewriter-number-hardening/mutations/m011.green.trx) | red |
| m012 | Chat non-integer guard inverted `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatRequestValidator.Fields.cs:144` | `Ghcp.CodecTests.ValidatorBoundaryChatTests.CellMatchesZodOracle(n-neg-one)` | [red](0007c-rewriter-number-hardening/mutations/m012.red.trx) | [green](0007c-rewriter-number-hardening/mutations/m012.green.trx) | red |
| m013 | Chat max_completion_tokens `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatRequestValidator.cs:202` | `Ghcp.CodecTests.ValidatorBoundaryChatTests.CellMatchesZodOracle(max-completion-tokens-fraction)` | [red](0007c-rewriter-number-hardening/mutations/m013.red.trx) | [green](0007c-rewriter-number-hardening/mutations/m013.green.trx) | red |
| m014 | Responses non-negative check never fires `src/Ghcp/Features/OpenAiResponsesProtocol/OpenAiResponsesRequestValidator.Primitives.cs:192` | `Ghcp.CodecTests.ValidatorBoundaryResponsesTests.CellMatchesZodOracle(compact-threshold-neg-one)` | [red](0007c-rewriter-number-hardening/mutations/m014.red.trx) | [green](0007c-rewriter-number-hardening/mutations/m014.green.trx) | red |
| m015 | compact_threshold parent path `src/Ghcp/Features/OpenAiResponsesProtocol/OpenAiResponsesRequestValidator.Root.cs:338` | `Ghcp.CodecTests.ValidatorBoundaryResponsesTests.CellMatchesZodOracle(compact-threshold-fraction)` | [red](0007c-rewriter-number-hardening/mutations/m015.red.trx) | [green](0007c-rewriter-number-hardening/mutations/m015.green.trx) | red |
| m016 | generated fixture byte `tests/Ghcp.CodecTests/Fixtures/ValidatorBoundaries/responses/compact-threshold-fraction.oracle.json:1` | `Ghcp.CodecTests.NumberHardeningProvenanceTests.BoundaryManifestsClaimEveryFile` | [red](0007c-rewriter-number-hardening/mutations/m016.red.trx) | [green](0007c-rewriter-number-hardening/mutations/m016.green.trx) | red |
| m017 | DOM facts-marked array fallback `src/Ghcp/Kernel/JsonRewrite/JsonRewriteEngine.cs:291` | `Ghcp.CodecTests.RewriteVocabularyMatrixFactsTests.UnmarkedFactsKeepEveryElement(ResponsesMarkerString)` | [red](0007c-rewriter-number-hardening/mutations/m017.red.trx) | [green](0007c-rewriter-number-hardening/mutations/m017.green.trx) | red |

## Gate and CI

Local gate on Windows x64, `NuGetAudit=false`, `DOTNET_CLI_TELEMETRY_OPTOUT=1`,
`TESTINGPLATFORM_TELEMETRY_OPTOUT=1`:

- `gate --group guards --json`: every guard `PASS` — `loc-guard`, `naming-guard`, `platform-guard`,
  `slice-deps-guard`, `workflow-guard`, `filetype-guard`, `lockfile-guard`, `dependency-guard`,
  `secret-log-guard`, `trust-guard`, `egress-guard`, `scrape-guard`, `banned-api`, `evidence-guard`,
  `deprecated-field-guard`, `source-literal-guard` (`issue-path-root` 0/0, `number-format` 9/9),
  `secrets` — except `self-test`, whose three `dependency-guard.CL-7` cases need the host's
  `msalruntime-fetch` cache. That is the known host-only gap; CI runs the fetch step.
- `gate --group tests --json`: `smoke` 44 checks `PASS`, `test-egress` 30 cases `PASS`,
  `deprecated-field-guard-captures` 0 findings over 489 test and 3 smoke capture files. The CodecTests
  JIT TRX reports 5210 tests with 0 goal failures: the 44 failures are the same host-only
  `msalruntime-fetch` tests, and the host suite reports 1009 tests with 3 failures of the same kind.
  `test-aot` cannot compare counters while the JIT run reports those host failures.

The CI run ids for the head are recorded in the PR; the workflow's tier-1 jobs run
`gate --group guards --json` and `gate --group tests` after `msalruntime-fetch`, plus the 0007c
`trx-counts --capture` step over `artifacts/counts/0007c`.
