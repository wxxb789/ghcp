# 0007c - Rewrite vocabulary, validator boundaries and existing number-path hardening

Status: Ready (2026-12-24, contract lane).
Prerequisite: 0007a merged (PR #21, `2846d556`, "feat: Goal 0007a canonical IR, wire selection and Anthropic<->Chat
translation (#21)"). That merge created `Kernel/JsJson/JsNumberText.cs`, `source-literal-guard`, `trx-counts`,
`self-test --json` and the reason-`0007c` allowlist entries this goal consumes. Base is `main` `0065cfdc` ("feat:
Goal 0002e Structured test output and evidence v2 (TRX, harness JSON, Markdig) (#24)"); 0008 (PR #20, `a82f62aa`) and
0012 (PR #22, `28eb2963`) are merged, so their rewriter vocabulary members and the Responses validator are part of the
baseline. Branch from `main`; no stacking. Independent of 0007b. 0007d needs this goal.

Revision r1 activates the Provisional stub. What changed:
- The stub's "contract text to copy" list is replaced by self-contained scope sections: A (rewrite vocabulary matrix,
  J.1/J.2), B (legacy JS-number call sites, J.4), C (issue paths, J.3), D (validator boundary parity, J.5), with the
  member and field sets enumerated from code, never from prose.
- Done when is written in the 0007a shape: R-COUNTS through `TrxCounters.fs` with contract-literal thresholds,
  R-SELFTEST through `self-test --json`, a behavior must-fail against `2846d556`, a test-quality table with one
  mutation id per row, and the 0002c evidence layout.
- Two facts the stub could not know are recorded: 0008 merged, and its `ResponsesResourceQuery.FormatJsNumber` no longer
  exists (0008 routed those headers through `JsNumberText.Format` itself), so section B is a verification for it; and
  the rewrite vocabulary has **39** members on this base, not the 36 of `a2763737`, so the matrix threshold is 1404.
- The harness evidence machinery is single-goal (one constant names the current goal's evidence directory); this goal
  takes it over as section F states.
History is in the change log. There are no open operator questions.

## Why

Three hardenings that 0007a deferred, plus one guard takeover:

1. The JSON rewrite vocabulary ("op kinds", predicates, subtree producers, string transforms) is executed twice, once by
   the streaming rewriter and once by the DOM rewriter. They are only tested against each other for nested objects at six
   depths. The streaming side implements four predicates the DOM side throws on, so a caller that switches executor
   changes behavior silently.
2. Three `main`-era members still format floating-point numbers with .NET rules where ghc-proxy emits JavaScript bytes,
   and these bytes reach upstream request bodies and client-visible `arguments` text. The divergences are 15 significant
   digits for integer-valued doubles below 1e21 (`9007199254740991` becomes `9007199254740990`) and `"R"` exponent
   spelling (`1E-07` where JavaScript prints `1e-7`).
3. Three validator helpers build an issue path from a field name instead of appending to the caller's path. Correct
   today because every caller is a root field; a nested caller would report the wrong `param` path with no test to catch
   it. The same validators have no generated coverage of the zod boundary set (unsafe integers, ordering of several
   issues on one field), so a second regression of the 0006 early-return bug is possible.
4. `source-literal-guard`, `trx-counts`, `self-test --json` and `evidence-clauses` exist but are wired to 0007a's
   evidence directory through single constants. This goal makes that ownership explicit and takes it over.

## Starting point (`main` `0065cfdc`)

- **Vocabulary.** `Kernel/JsonRewrite/` holds four closed enums:
  `JsonRewriteOpKind` 10 (`SetAtPath`, `RemoveAtPath`, `RenameKey`, `ProjectObject`, `RemoveArrayElementsWhere`,
  `ReplaceSubtree`, `RewriteString`, `ClampNumber`, `HeaderSet`, `HeaderRemove`), `JsonPatchPredicate` 15 (`None`,
  `Null`, `Falsy`, `CurrentSpellingPresent`, `ChatEmptyToolCalls`, `SubagentMarkerEmptied`, `ChatDeltaRoleDropped`,
  `MessagesPlaceholderThinking`, `ResponsesUnresolvableItem`, `ResponsesBeforeLatestCompaction`,
  `ResponsesMessagePhase`, `MessagesUserTextCitations`, `MessagesCacheControlExtraKeys`, `ResponsesMarkerString`,
  `ResponsesToolNeedsNormalization`), `JsonSubtreeProducer` 12, `JsonStringTransform` 2. Sum 39; 36 at `a2763737`
  (0008 and 0012 added the rest). `Points = 9 * 4 * 39 = 1404`.
- **Executor split.** `JsonRewritePredicates.EvaluateArrayPredicate` implements only `MessagesPlaceholderThinking` and
  `SubagentMarkerEmptied` and throws `NotSupportedException` for the rest, while
  `JsonRewriteStream.Arrays.cs` implements `None`, `Null`, `Falsy`, `ChatDeltaRoleDropped`, `SubagentMarkerEmptied`,
  `ResponsesUnresolvableItem`, `MessagesPlaceholderThinking` and every facts-marked predicate. `JsonRewriteEngine`
  dispatches DOM array removal through the throwing copy. The one stream-vs-DOM test,
  `JsonStreamRewriterTests.StreamingRewriteMatchesDomAcrossObjectFrameDepthBoundaries`, covers nested objects only, at
  depths 15, 16, 17, 32, 33, 64 (0006 r4 P3).
- **Legacy number formatting** (three members, all formatting doubles with `ToString("0")` for integer-valued doubles
  below 1e21 and `ToString("R")` otherwise):
  - `SubagentMarkerValue.JsNumber(double)` (`SubagentMarkerValue.cs:74-101`);
  - `JsonRewriteProducers.ClampNumber(...)` (`:471-473`);
  - `JsonRewriteStream.TryClampNumber(...)` (`:279-281`).
  `.harness/source-literal-rules.json` rule `number-format` allows `JsNumber`, `ClampNumber` and `TryClampNumber` with
  the reason text beginning `0007c migrates`; six other members carry permanent reasons (quota display, log seconds, and
  the zod/clamp diagnostic texts that J.5 fixtures pin). `Kernel/JsJson/JsNumberText.Format(double)` exists and is
  JavaScript-exact. `ResponsesResourceQuery` already formats its `starting_after`/`limit` headers with it
  (`:181`, `:212`); the 0008 helper named `FormatJsNumber` is gone, so this goal only proves that stays true.
- **Issue paths.** `source-literal-guard` rule `issue-path-root` reports exactly 3 findings on this base, all
  allowlisted with reason text beginning `0007c`:
  `AnthropicMessagesRequestValidator.ValidateOptionalBoolean(...)` builds `[property]`
  (`AnthropicMessagesRequestValidator.Fields.cs:392`, only caller root `stream` at `:460`);
  `OpenAiChatRequestValidator.ValidateMaxTokens(..., string name)` and `ValidatePenalty(..., string name)` build
  `[name]` (`OpenAiChatRequestValidator.Fields.cs:181-182` and `:236-237`). A constant collection element
  (`AnthropicMessagesRequestValidator.Blocks.cs:690`, `[LegacyOutputFormatKey]`) is not a finding.
- **Validator integer fields** (every `ValidateInteger`/`ValidateNonNegativeInteger` call site):
  - `anthropic.messages`: `max_tokens` (`int().nonnegative()`, required), `top_k` (`int().positive().optional()`),
    `thinking.budget_tokens` (`int().positive()`, nested `["thinking","budget_tokens"]`) — 3 fields;
  - `openai.chat`: `max_tokens` and `max_completion_tokens` (one helper, `LegacyMaxTokensKey` and the modern name),
    `n` (`int().positive()`), `seed` (`int()`), `thinking_budget` (`int().positive()`) — 5 fields;
  - `openai.responses`: `max_output_tokens`, `max_tool_calls`, `compact_threshold` (nested,
    `OpenAiResponsesRequestValidator.Root.cs:35,36,338`) — 3 fields.
  ghc-proxy at the pinned reference `ee0b3d5` has zod declarations for all of them
  (`src/ingest/validation/anthropic-messages.ts:258,303,320`, `openai-chat.ts:102,104,111,116`,
  `responses.ts:317,349,350`, `shared.ts:10` `nonNegativeIntegerSchema = z.number().int().nonnegative()`), except
  `openai-chat.ts` has no `max_completion_tokens` key: ghc-proxy accepts that field unvalidated, which is the existing
  delta `chat-validation-current-fields` (already carried by `Fixtures/OpenAiChatProtocol/invalid/mct-*.meta.json`).
  Anchoring `details` order needs a per-cell zod oracle; the existing suites (`AnthropicMessagesRequestValidatorTests`,
  `OpenAiChatRequestValidatorTests`, `OpenAiResponsesRequestValidatorTests`) cover named single cases, not the boundary
  set, and there is no class named `ValidatorBoundary*`.
- **Evidence machinery is single-goal.** One constant decides which evidence directory the harness reads:
  `.harness/CaseResults.fs:10` `evidenceRelativeDirectory = "docs/evidence/0007a-canonical-ir-chat-translation"` (used by
  `evidence-clauses --trx|--verify` and `self-test --list-expected`); `.harness/EvidenceClauses.fs:54` names
  `goals/0007a-canonical-ir-chat-translation.md` as the only allowed goal path after the code commit; `.harness/
  OracleRegen.fs:11,67-76` names the 0007a probes directory and generator list; `tests/Ghcp.CodecTests/
  TranslationOracleFiles.cs:8` and `EvidenceClausesTests.cs:8` repeat the 0007a stem. `TrxCounters.fs` (797 lines) and
  `EvidenceClauses.fs` (792 lines) are below the 800-line ratchet, so small additions are allowed.
- Tests that this goal edits are green on this base; the four suites (`test/codec`, `test/host`, `test-aot/jit`,
  `test-aot/aot`) and `egress-deny` all publish TRX and digest sidecars on every tier-1 RID.

## Scope

### A. Rewrite vocabulary matrix (`RewriteVocabularyMatrixTests`, CodecTests)

One generated suite, one `[Test]` with a `MethodDataSource`, one case per (depth, shape, member):

- Depths: 15, 16, 17, 31, 32, 33, 63, 64, 65.
- Shapes: objects; arrays of arrays; alternating starting with an object; alternating starting with an array.
- Members: every member of all four enums, obtained from `Enum.GetValues<T>()` inside the test and, in the same run,
  from a `MethodDataSource` that enumerates them. Prose member lists are not allowed anywhere in the suite; a new enum
  member adds cases without editing the test.
- For each case, the suite builds one op through an exhaustive per-enum builder (`switch` over every member, default
  arm fails the case naming the unhandled member), runs `JsonStreamRewriter` and the DOM executor, and asserts:
  - both outputs are canonically equal (sorted keys, canonical numbers) to each other;
  - the op had an effect (the output differs from the input), **or** both executors throw `NotSupportedException`.
  A case where one executor implements the member and the other throws is a failure, and so is a member that is silently
  skipped.
- The suite asserts its own case count equals `9 * 4 * (sum of the four Enum.GetValues lengths)` — 1404 on this base —
  so a member added later raises the bar instead of shrinking coverage.
- `EvaluateArrayPredicate` split: `JsonRewritePredicates.EvaluateArrayPredicate` is unified with the streaming arm so both
  executors implement the same predicate set. One shared implementation per predicate; a second copy is not acceptable.
- Timeout: the suite may use `[Timeout(20_000)]` because 1404 cases exceed the 10 s test bound. That is a
  `test-timeout` finding (`over`) unless allowlisted, so this goal adds one entry to the `test-timeout` rule of
  `.harness/source-literal-rules.json`: `goal` `0007c`, `member` equal to the guard-reported `ToDisplayString()` of the
  matrix test method, `reason` `0007c vocabulary matrix`. The member string is copied from the
  `source-literal-guard.json` report, never guessed. No entry may use `pre-0007a`.
- Every other case class this goal adds carries `[Timeout(10_000)]`, no sleeps, and no `Task.Delay` outside the exempt
  overloads.

### B. Legacy JS-number call sites (`JsNumberText`)

- `SubagentMarkerValue.JsNumber(double)`, `JsonRewriteProducers.ClampNumber(...)` and
  `JsonRewriteStream.TryClampNumber(...)` delegate to `Kernel/JsJson/JsNumberText.Format(double)` (and to the writer
  path where JSON bytes are produced) instead of formatting with `ToString`. No branching on magnitude remains in the
  three members beyond what `JsNumberText` already does.
- The three reason-`0007c` entries are removed from the `number-format` allowlist. `AnthropicMessagesRequestValidator.
  ValidateNumber`, `OpenAiChatRequestValidator.ValidateNumberValue`, `CopilotTokenExchanger.ClampExpiresAt`,
  `CheckUsageReport.ToJavaScriptExponential`, `CheckUsageReport.Number` and the `ShutdownDrainTracker` constructor keep
  their entries and reasons: their bytes mirror zod/ghc-proxy diagnostics or log text, not JSON.
- 0008 touched the same class of code: `ResponsesResourceQuery` must still format header values through
  `JsNumberText.Format` and must not gain a `number-format` finding. If a finding appears, it is fixed here, not
  allowlisted.
- `JsNumberSitesTests` pins the migrated bytes for the same number set the `JsJson` oracle covers at the three sites:
  `9007199254740991`, `9007199254740992`, `12345678901234567`, `1E-07` inbound (`1e-7` out), `1e21`, `-0`, `1.5e300`.
  The marker test asserts the string value; the two clamp tests assert the re-emitted JSON number bytes for both the DOM
  (node) and the stream (op) executor.

### C. Issue paths (`issue-path-root` reports 0)

- `AnthropicMessagesRequestValidator.ValidateOptionalBoolean` takes the caller's path and appends its property to it;
  `ValidateStream` passes `["stream"]` as the path. `OpenAiChatRequestValidator.ValidateMaxTokens` and `ValidatePenalty`
  do the same; their callers pass the field path built from a literal element, so the helper never sees a bare `name`
  string.
- No behavior changes: every current caller is a root field, so the emitted paths are unchanged, and the existing
  invalid fixtures stay green.
- The reason-`0007c` entries are removed from the `issue-path-root` allowlist; the rule's `allowed` array for that rule
  becomes empty and its report on the head has 0 findings.
- The self-test keeps the finding plants (`issue-path-root`, `issue-path-root.array`) and the constant plant
  (`issue-path-root.constant`), and adds `issue-path-root.caller-path`: a plant that forwards its own `path` parameter
  produces no finding, proving the fixed shape is accepted rather than merely unreported.

### D. Validator boundary parity (J.5, three validators)

A generated fixture matrix, one cell per (field, input), with a zod oracle from the pinned ghc-proxy reference:

- Inputs (13): `9007199254740991`, `9007199254740992`, `-9007199254740991`, `-9007199254740992`, `1e300`, `-1e300`,
  `0`, `-0`, `-1`, `1`, `1.5`, absent, `null`. Bodies are otherwise valid so only the target field yields issues.
- Fields: Messages `max_tokens`, `top_k`, `thinking.budget_tokens` (39 cells); Chat `max_tokens`,
  `max_completion_tokens`, `n`, `seed`, `thinking_budget` (65 cells); Responses `max_output_tokens`, `max_tool_calls`,
  `compact_threshold` (39 cells).
- Layout: `tests/Ghcp.CodecTests/Fixtures/AnthropicMessagesProtocol/invalid/boundary/<field>-<input>.{in,oracle,error,
  meta}.json` and the same under `OpenAiChatProtocol` and `OpenAiResponsesProtocol`. The subdirectory keeps the existing
  non-recursive `InvalidCaseNames()` suites unchanged.
- `oracle.json` is ghc-proxy's actual validation result at the pinned reference for that body. Where ghcp deliberately
  differs (`max_completion_tokens`, accepted unvalidated there), `meta.json` carries the existing delta
  `chat-validation-current-fields` and the `error.json` message text is the non-custom `Invalid input` form, exactly as
  `Fixtures/OpenAiChatProtocol/invalid/mct-2p53.*` does today. Zod-backed cells carry zod's own message text.
- The tests (`ValidatorBoundaryMessagesTests`, `ValidatorBoundaryChatTests`, `ValidatorBoundaryResponsesTests`) assert
  status, dialect, `param`, `type`, and `details` as an ordered list of `(path, code)` with count and order equal to the
  oracle; nested paths (`thinking.budget_tokens`, `compact_threshold`) must carry their full parent path — this is also
  J.3's nested-path proof for the Messages mode.
- No validator returns after the unsafe-int `too_small` when a `>0`/`>=0` issue must follow: `-9007199254740992` on a
  positive or non-negative field emits `too_small >=-9007199254740991` and then `too_small >0`/`>=0`, in that order, in
  both fields of every validator.
- Sibling sweep: every divergence the generated cells expose in `OpenAiChatRequestValidator` and
  `OpenAiResponsesRequestValidator` is fixed in this PR. On this base the Chat helper already continues after the unsafe
  `too_small`; `ValidateNonNegativeInteger` in the Responses validator emits both issues too. If the oracle shows no
  divergence, the evidence says "0 fixes" per validator rather than claiming a fix.

### E. Both executors, always

- "Throws for unimplemented" is proven by section A's matrix for the whole rewrite vocabulary: the member set comes from
  `Enum.GetValues<T>()`, and each throwing member is exercised on the stream executor and the DOM executor in the same
  case. A test that drives one producer does not satisfy this.
- A newly added enum member therefore fails the matrix until an op builder exists and both executors either implement it
  or throw, which is the intended contract for 0009/0010 additions.

### F. Harness takeover (current-goal evidence constants)

The evidence tooling is single-goal by construction; this goal becomes the current goal:

- `.harness/CaseResults.fs:10` names `docs/evidence/0007c-rewriter-number-hardening`.
- `.harness/EvidenceClauses.fs` allowed post-code pathspec names `goals/0007c-rewriter-number-hardening.md`
  (the `0007a` line is replaced).
- `.harness/OracleRegen.fs` names this goal's probes directory and generator list.
- `tests/Ghcp.CodecTests/TranslationOracleFiles.cs` and `EvidenceClausesTests.cs` name this goal's stem (the test name
  that mentions 0007a is renamed).
- 0007a's committed evidence stays in the tree unchanged as the frozen record of that goal; it is no longer re-verified
  by the tests that move, which is the existing single-goal design. `evidence-guard` still validates its rows against
  the frozen list.

## Done when

**Shared clauses.** Every item below uses these clauses.

> **Counts (R-COUNTS).** Counts come from TRX, never from console text.
> - A filtered run is
>   `dotnet test tests/<Project>/<Project>.csproj -c Release -- --treenode-filter "/*/*/<Class>/*" --report-trx
>   --report-trx-filename <Class>.trx --results-directory artifacts/counts/<Project>/<rid>`, and the count is
>   `TestRun/ResultSummary/Counters/@passed`, read with `XDocument` (namespace
>   `http://microsoft.com/schemas/VisualStudio/TeamTest/2010`) by `.harness/TrxCounters.fs`.
> - In CI, each tier-1 job runs
>   `dotnet fsi build.fsx trx-counts --capture --trx artifacts/counts --thresholds
>   docs/evidence/0007c-rewriter-number-hardening/count-thresholds.json`; it runs every threshold filter itself.
> - The merged artifacts are re-verified with
>   `dotnet fsi build.fsx trx-counts --trx artifacts/counts --thresholds
>   docs/evidence/0007c-rewriter-number-hardening/count-thresholds.json --out artifacts/evidence/counts.json`
>   (the output path must not exist).
> - An item fails on: a missing TRX; a missing `Counters` element; a non-integer attribute; `@failed` > 0;
>   `ResultSummary/@outcome` not `Completed`; `@executed` != `@passed`; a count below its threshold; a filter that
>   matches no test (TUnit exit code 8, or `@total` = 0); a report whose suite set, digest or CI origin
>   (commit, run id, attempt, job `tier1`, RID, project) does not match the threshold list.
> - **Thresholds are contract literals.** This goal's `probes/parse-mutation-plan.ts` parses this file with mdast
>   (`mdast-util-from-markdown` + `mdast-util-gfm` + `micromark-extension-gfm`) and writes
>   `probes/count-thresholds.oracle.json` as `[{class, project, threshold}]`, listed in its manifest.
>   `CountThresholdsTests` (CodecTests, STJ) asserts the committed
>   `docs/evidence/0007c-rewriter-number-hardening/count-thresholds.json` — the file the harness reads — equals that
>   oracle entry for entry. A lowered threshold is a mutation row.

> **Self-test results (R-SELFTEST).** `dotnet fsi build.fsx self-test --json <path>` writes the canonical 0002d
> `{schema:1, cases:[{name, passed, ...}]}`. The guards job records the SHA-256 of those exact bytes in
> `selftest.ci-run.json` with the code commit, workflow run and attempt.
> - Each named case is checked by parsing the digest-verified JSON with STJ: the case exists and `passed = true`.
> - `self-test --filter <case>` that matches zero cases exits 1.
> - `SelfTestCoverageTests` (CodecTests) asserts the committed literal list
>   `docs/evidence/0007c-rewriter-number-hardening/selftest-expected.json` is a subset of the CI report's passing
>   cases. The file is written by hand from item 2, never generated from the harness.
> - Console text is never parsed.

> **Behavior must-fail.** Against the 0007a merge `2846d556` (`git worktree add --detach <tmp> 2846d556`):
> - `dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -c Release -- --treenode-filter "/*/*/RewriteVocabularyMatrix*/*"`
>   exits 8 (0 tests) there and passes 1404 cases here; the same filter therefore fails the `trx-counts` threshold check
>   there (absent or empty TRX, `@passed` 0 < 1404) and passes here.
> - `source-literal-guard` reports 3 `issue-path-root` findings there and 0 here.
> - `.harness/source-literal-rules.json` has 3 `number-format` allowlist entries whose reason starts with `0007c` there
>   and 0 here, and the guard reports those three members as findings there and none here.
> - The five new self-test case names of item 2 are absent there (each `--filter` matches nothing) and `pass` here.

1. **Gate and CI.**
   - `dotnet fsi build.fsx gate --json` exits 0 and, in its JSON, every check has `status` `pass`; the `guards` group
     includes `source-literal-guard`, and `loc-guard`, `naming-guard`, `slice-deps-guard`, `platform-guard` and
     `deprecated-field-guard` all pass. Hand-written files stay <= 1,000 lines; `.harness/loc-ratchet.txt` gains no path.
   - `source-literal-guard` reports on the head: `issue-path-root` 0, `number-format` findings only inside the six
     permanently-reasoned members, `test-timeout` findings only inside the frozen `a2763737` baseline and the one
     reason-`0007c vocabulary matrix` entry, `unbound` 0, `empty-scope` 0, generator diagnostics 0. The exact numbers are
     recorded as JSON from the guard's `--json` report, not from console text.
   - Zero IL2xxx/IL3xxx warnings; no new NuGet package (`HarnessBaselineTests` with an empty `allowed-packages.json`
     for this goal).
   - The PR CI run on the final head has `conclusion` `success` for every job on win-x64, linux-x64 and osx-arm64
     (`test`, `test --aot`, `smoke`), plus `guards` and `egress-deny`; the run id is read with
     `gh run view <id> --json jobs,conclusion` and recorded. Egress violations 0.
2. **R-SELFTEST cases at `pass`** (literal list for `selftest-expected.json`; every existing case in the current list
   stays required):
   - the five new cases: `number-format.writer-sink`, `number-format.join-sink`, `issue-path-root.caller-path`,
     `test-timeout.allowlisted-over`, `evidence-clauses.goal-paths`;
   - the unchanged guards this goal depends on: `source-literal-guard.issue-path-root`,
     `source-literal-guard.issue-path-root.array`, `source-literal-guard.issue-path-root.constant`,
     `source-literal-guard.number-format`, `source-literal-guard.test-timeout`, `source-literal-guard.clean`,
     `number-format.append`, `number-format.interpolation`, `number-format.concatenation`, `number-format.format`,
     `number-format.convert`, `number-format.receiver`, `number-format.nullable`, `number-format.boxing`,
     `test-timeout.planted-missing`, `test-timeout.planted-over`, `test-timeout.planted-sleep`,
     `test-timeout.planted-delay-exempt`, `test-timeout.docs-only`, `test-timeout.allowlist-grow`,
     `test-timeout.baseline-bootstrap`, `test-timeout.baseline-readded`, `evidence-clauses.path-outside`,
     `trx-counts.provenance`, `trx-counts.incomplete`, `cli.blank-filter`.
   - The new cases mean: `writer-sink` and `join-sink` plant `Utf8JsonWriter.WriteNumber`, `Console.Write(double)` and
     `string.Join(sep, double)` arguments and expect findings (the sink arms the migration relies on lose no reach);
     `caller-path` plants `Issue(path)` forwarding its own parameter and expects no finding; `allowlisted-over` plants a
     `[Timeout(20_000)]` test whose member is on a temporary allowlist copy (expected `pass`) and off it (expected
     `FAIL`); `goal-paths` materializes a temp history whose allowed pathspec names this goal's file and still fails a
     `src/` change.
   - The vocabulary matrix's proof is the mutation rows of item 5, not a self-test case: `self-test` runs guard
     fixtures, not CodecTests.
3. **Filtered counts (R-COUNTS; CodecTests unless marked; each at least):**
   - `RewriteVocabularyMatrix*` **1404**: 9 depths x 4 shapes x 39 members; the suite also asserts its generated case
     count equals `9 * 4 * (sum of Enum.GetValues lengths)`;
   - `ValidatorBoundaryMessages*` **39**: 13 inputs x 3 fields, zod-equal details;
   - `ValidatorBoundaryChat*` **65**: 13 inputs x 5 fields;
   - `ValidatorBoundaryResponses*` **39**: 13 inputs x 3 fields;
   - `JsNumberSites*` **12**: four per migrated site (marker, DOM clamp, stream clamp) over the sensitive number set;
   - `CountThresholds*` **1**;
   - `MutationPlan*` **1**;
   - `SelfTestCoverage*` **1**;
   - `EvidenceClauses*` **1**;
   - `SmokeExpected*` **1**;
   - `HarnessBaseline*` **2**.

   **AOT parity.** The CodecTests `@total` and `@passed` from the JIT TRX equal those from the TRX the AOT executable
   writes under `test --aot`, for every tier-1 RID. Every suite above is CodecTests.
4. **Behavior checks behind the counts.**
   - The matrix asserts, per case, canonical stream-vs-DOM equality and either an effect or a two-executor throw, with
     the member and depth sets taken from code (section A).
   - `JsNumberSitesTests` asserts the JS bytes named in section B at the three migrated members, including the integer
     below `2^53`, the integer above `2^53`, `2^53-1`, `1e-7` from an `1E-07` input, `1e21`, `-0` and `1.5e300`.
   - The boundary suites assert `details` count and order against the zod oracle, including two issues on
     `-9007199254740992` in that order, and the full nested path for `thinking.budget_tokens` and `compact_threshold`.
   - `source-literal-guard`'s head report has 0 `issue-path-root` findings and 0 `number-format` findings outside the six
     permanent allowlist members (JSON, recorded in the evidence).
5. **Test quality (binding).** One mutation id per right-hand-column entry below, each `caught`.

   | Area | Proof tests (inputs) | Mutation each must catch |
   |---|---|---|
   | Vocabulary matrix (A) | every member x 9 depths x 4 shapes; effect or two-executor throw; generated count formula | one `EnsurePathCapacity` call removed for the array frame; depth 65 dropped from the depth list; the array-of-arrays shape flattened by one level; the case-count equality assertion removed |
   | Executor split (A) | `None`, `Null`, `Falsy`, `ChatDeltaRoleDropped` on an array element, both executors | `EvaluateArrayPredicate` throws for `ChatDeltaRoleDropped` again (DOM arm deleted) |
   | Legacy JS numbers (B) | the three migrated sites over the sensitive number set; the six permanent allowlist members untouched | one legacy site reverted to `ToString("0")`; one site reverted to `ToString("R")`; the exponent written `E-07` |
   | Issue paths (C) | the 3 fixed members; rule report 0; nested `thinking.budget_tokens` path | `ValidateOptionalBoolean` builds `[property]` again; `ValidateMaxTokens` builds `[name]` again |
   | Boundary parity (D) | 143 generated cells, zod-equal details and order | early return after the unsafe `too_small` in the Chat helper; `too_big` emitted before `invalid_type` for `1.5`; `max_completion_tokens` removed from the Chat field list |
   | Responses sweep (D) | 39 cells, nested `compact_threshold` path | early return after the unsafe `too_small` in `ValidateNonNegativeInteger`; `compact_threshold` loses its parent path segment |
   | Harness clauses | threshold literals; self-test literal list; mutation plan; counts; the 20 s matrix entry | a threshold lowered in `count-thresholds.json`; one rule removed from `source-literal-rules.json`; one mutation-plan id removed; the `0007c vocabulary matrix` entry removed (the matrix reports `over`) |
   | Oracle provenance | boundary generator manifest; plan parser manifest; regeneration | one generated fixture byte edited by hand; a generator whose ghc-proxy input is removed; a boundary fixture not named in any manifest |

   **How the table is judged.** `probes/parse-mutation-plan.ts` parses this table and the evidence mutation table with
   mdast + GFM and writes `probes/mutation-plan.json` as `[{area, entry, id, result}]`. `MutationPlanTests` parses it
   with STJ and asserts every entry has an id and every `result` is `caught`. `not run` is allowed only with a stated
   reason; the test counts those entries and fails above 10% of the table.
6. **Evidence.** `docs/evidence/0007c-rewriter-number-hardening.md` plus its directory, in the 0002c layout, and
   `evidence-guard` passes.
   - Mutations: per id `<id>.json` (`{schema:2, commit, command, mutation:{path,line,old,new}, restored:{path,line}}`)
     and `<id>.{red,green}.{trx,json}` logs; recorded only on committed SHAs that are ancestors of `HEAD`
     (`git merge-base --is-ancestor`, exit code only), one mutation per run; each row's `Test` cell is the TRX class and
     display name (or `harness:<case>` for a self-test case); each row's `Mutation` cell carries the exact
     `<path>:<line>` code span. Mutate the copy production executes (`JsonRewriteEngine`'s DOM dispatch, the streaming
     arm, the validator helper the runtime calls).
   - `clauses.json` maps every Done-when bullet and every scope section of this file to a test FQN or a command;
     `dotnet fsi build.fsx evidence-clauses --trx <dir>` writes `clauses.check.json` from the CI artifacts of the last
     code commit `C` (four suites: `test/codec`, `test/host`, `test-aot/jit`, `test-aot/aot` per tier-1 RID, plus
     `egress-deny`, plus the self-test artifacts, all from one run and attempt); `EvidenceClausesTests` asserts every
     clause has an entry and every FQN is `Passed`.
   - After `C`, only evidence paths change. `dotnet fsi build.fsx evidence-clauses --verify` exits 0 on the PR head; it
     checks `C` is an ancestor, the receipt matrix, the filtered-count rows against the threshold plan and the same CI
     run and attempt, passing smoke reports for every tier-1 RID, and that the diff outside `docs/evidence/`,
     `goals/0007c-rewriter-number-hardening.md`, `docs/design.md` and `.harness/evidence-frozen.txt` is empty.
   - Judging artifacts: `gate.json`, `selftest.json` + `selftest.ci-run.json`, `selftest-expected.json`,
     `count-thresholds.json` + `counts.json`, `smoke.json` per tier-1 RID, `source-literal-guard.json`, `clauses.json`,
     `clauses.check.json`, `probes/` with manifests and `regenerate.json`/`generators.check.json`, `mutations/`.
   - Design edits of the same PR are committed before `C` (see "Design-doc edits").
   - **Merge.** The squash title is `feat: Goal 0007c <title> (#N)`. `Done` becomes the first word of `Status:` and of
     the `docs/design.md` goal-table cell, and `0007c-rewriter-number-hardening` is appended to
     `.harness/evidence-frozen.txt`.
7. **Constraints that must hold.** No behavior change beyond the three migrated number sites and any validator
   divergence the oracles expose; every 0007a fixture, every 0006/0008/0012 suite and every existing smoke case stays
   green; `Checks` on the rewrite vocabulary never regress (both executors implement the same set); no new slice, no new
   package, no new guard.
8. **Failure control.**
   - Stop and report before code if `git worktree add --detach <tmp> 2846d556` fails, if ghc-proxy `ee0b3d5` cannot be
     checked out clean for the boundary generator, or if the 1404 member base does not enumerate to 39 members (that
     would mean an out-of-band enum change on `main`; record it and stop).
   - If a matrix case cannot be built without a new production API, do not add a test-only hook: report the member and
     the missing capability, and leave that case throwing on both executors so the matrix stays honest.
   - If a generated zod cell disagrees with ghcp in a way that is a deliberate delta, add a `deltas` entry with a delta
     id that already exists in `parity-matrix.md`; never invent a delta id, never loosen an assertion to fit.
   - Rows are never thinned to fit the window. If the goal overruns, stop and report what is done and what is left.
9. **Size.** About 12 h for one agent run:
   - harness takeover + design/status edits 0.5 h;
   - boundary fixture generator over 143 cells with zod oracle, deltas and manifests 1.5 h;
   - the three boundary suites and any divergence fixes 1.5 h;
   - issue-path fixes and allowlist removals 0.5 h;
   - legacy number migration, `JsNumberSitesTests` and allowlist removals 1.0 h;
   - vocabulary matrix (1404 cases) and the `EvaluateArrayPredicate` unification 2.5 h;
   - the `test-timeout` entry and the five new self-test cases 1.0 h;
   - probes, regeneration and provenance 1.0 h;
   - mutations (8 rows) 2.0 h;
   - evidence assembly, `evidence-clauses --verify` and CI green 0.5 h.

## Out of scope

- count_tokens, the tokenizer and the Chat SSE field rule (0007d).
- The recorded corpus and `corpus-guard` (0007b).
- 0002f/0002g harness work: migrating the remaining regex-based guards, new parser primitives, analyzer-host changes.
  This goal only repoints the current-goal evidence constants (section F) and extends existing rules with one allowlist
  entry and two plants.
- Messages -> Responses and every Responses IR member (0009); Responses <-> Chat and the round-trip property (0010).
- New rewrite vocabulary members, new rewrites and any change to what the ops do. The matrix proves the existing set.
- Changing the six permanently-reasoned `number-format` members (quota display, log seconds, zod/clamp diagnostics).
- Changing zod/ghc-proxy diagnostic message text that the fixtures pin.
- `modelRewrites`, D5 on other scopes, overloads (0011); queue and retries (0012); `RequestActivity` (0016).

## Design-doc edits this goal makes (same PR)

- **canonical-ir.md, section 6.** Add: the streaming rewriter and the DOM rewriter are canonically equal for every
  vocabulary member at nesting depths 15, 16, 17, 31, 32, 33, 63, 64 and 65, in objects, arrays of arrays, and both
  alternating shapes; a member that neither executor implements throws `NotSupportedException` on both, and one
  executor implementing a member the other throws on is a defect — the vocabulary matrix at depth boundaries.
- **canonical-ir.md, section 7.** Replace "The full JSON rewrite vocabulary matrix is 0007c" with the named suite and
  its rule: cases come from `Enum.GetValues<T>()` over the four enums, the count must equal
  `9 * 4 * (sum of the four member counts)` (1404 at `0065cfdc`), and the member list is never written by hand.
- **harness-and-ci.md.** Note that the current-goal evidence constants (`CaseResults.fs`, the `EvidenceClauses.fs`
  allowed-goal path, `OracleRegen.fs`, the CodecTests goal constants) move to 0007c with this PR, and that 0007a's
  committed evidence remains as the frozen record.
- **design.md.** The 0007c goal-table cell becomes `Ready` in this PR and `Done` at merge.
- **parity-matrix.md.** No row changes: `chat-validation-current-fields` already covers the Chat
  `max_completion_tokens` delta, and the migrated number sites are byte-level parity with ghc-proxy, not a delta.
- **aot-and-dependencies.md.** No package row (no new dependency). No slice-map change.

## Change log

- **r1 (2026-12-24, contract lane).** Activation. What changed versus the Provisional stub:
  - Scope is self-contained: A (vocabulary matrix at 9 depths x 4 shapes x every member, 39 members, 1404 cases,
    `[Timeout(20_000)]` with a reason-`0007c vocabulary matrix` entry in `source-literal-rules.json`), B (the three
    legacy JS-number members through `JsNumberText`, 0008's `FormatJsNumber` recorded as already folded in), C (the 3
    `issue-path-root` fixes and allowlist removals), D (143 boundary cells: 39 Messages, 65 Chat, 39 Responses, zod
    details order, no early return, sibling sweep), E (both-executor throw proof from the enumerated member set),
    F (current-goal evidence takeover).
  - Done when gained R-COUNTS in the 0002e `trx-counts` form (`--capture`, digest-verified `--out`, thresholds as
    contract literals through mdast), R-SELFTEST with a boxed literal list and five new cases, a four-part behavior
    must-fail against `2846d556`, the 0002c mutation layout with one id per test-quality row, the design edits, and the
    ~12 h size table.
  - Removed: the stub's "copy the J.1/J.3/J.4/J.5 text from 0007a" instructions and its three candidate must-fail
    bullets, now expressed as commands.
