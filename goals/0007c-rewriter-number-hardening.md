# 0007c - Rewrite vocabulary, validator boundaries and existing number-path hardening

Status: Done (2026-12-24, PR #27).
Prerequisite: 0007a merged (PR #21, `2846d556`, "feat: Goal 0007a canonical IR, wire selection and Anthropic<->Chat
translation (#21)"). That merge created `Kernel/JsJson/JsNumberText.cs`, `source-literal-guard`, `trx-counts`,
`self-test --json` and the reason-`0007c` allowlist entries this goal consumes. Base is `main` `0065cfdc` ("feat:
Goal 0002e Structured test output and evidence v2 (TRX, harness JSON, Markdig) (#24)"); 0008 (PR #20, `a82f62aa`) and
0012 (PR #22, `28eb2963`) are merged. Branch from `main`; no stacking. Independent of 0007b; 0007d needs this goal.

Contract r2 applies contract review r1 (FIX REQUIRED on `1e553e86`). What changed, and why:
- The harness-takeover section is gone. 0007c leaves `CaseResults.fs`, `EvidenceClauses.fs`, `OracleRegen.fs` and
  `TranslationOracleFiles.*` untouched and follows the 0012 precedent instead: its own CI capture step, its own probes
  constant inside its own provenance test, no `evidence-clauses` requirement. The only harness edits are this goal's
  allowlist entries, its one plant (`Plants.fs`, `SourceLiteralGuard.plantNames`) and one fixture exemption in
  `NamingGuard.fs`'s `crossSliceFixtures` set for `tests/Ghcp.CodecTests/Fixtures/ValidatorBoundaries`, which mirrors no
  single slice.
- The pass condition names the tier-1 RIDs the `ci.yml` matrix actually runs on the head: win-x64 and linux-x64 while
  the macOS pause of PR #25 holds, osx-arm64 once the owner restores that leg (`.github/workflows/ci.yml:117` carries
  the restore instruction). Every requirement that needed a three-RID `trx-counts --out` walk is dropped, including the
  `--out` receipt.
- The guard must-fails read `artifacts/source-literal-guard.json` with STJ, because `--json` prints only unallowed
  findings and every baseline finding is allowlisted on the base.
- The 20 s matrix timeout and the `test-timeout` allowlist entry are gone: TUnit applies `[Timeout]` per invocation, so
  1404 cases need no exemption.
- The Responses boundary cells move out of `Fixtures/OpenAiResponsesProtocol/` so 0012's frozen provenance test keeps
  passing unchanged; the vacuous self-test plants are dropped; section C no longer contradicts itself; the matrix has no
  escape hatch; `JsNumberSites` arithmetic is enumerated; the two deferred 0007a mutation rows are restored; the size
  estimate matches the mutation ids it names.
- `docs/design.md`'s goal-table cell stays `Provisional (no Done-when yet)` in this activation commit: the goal table is
  updated at merge, not by activation, so the lifecycle check sees a non-`Done` file and a non-`Done` cell.
Contract r3 applies contract review r2 (FIX REQUIRED on `2f4eb468`):
- `Fixtures/ValidatorBoundaries` is declared as a `naming-guard` cross-slice fixture, and the four mutations that cannot
  be recorded are dropped (three target `docs/evidence/`, one needs a new fixture file): `evidence-guard` records a
  mutation only under `src/`, `tools/`, `tests/`, `.harness/` or `bench/`, so the positive tests of those clauses are
  their check.
- Two mutations that could not be observed are replaced by ones that can: the Chat non-integer guard becomes a one-line
  `value != Math.Truncate(value)` -> `false` at `OpenAiChatRequestValidator.Fields.cs:144`, and section A now asserts the
  built nesting depth with `Utf8JsonReader.CurrentDepth`, which makes "the shape flattened by one level" observable.
- The matrix delegation keeps the path-aware `SubagentMarkerEmptied` and `MessagesPlaceholderThinking` arms; only the
  `default` throw becomes `ShouldRemoveElement` plus the facts-marked arm.
- Every R-SELFTEST name is run through `self-test --filter` and judged by its exit code, so no `selftest-expected.json`
  is added for this goal, and the import-closure check covers generator probes only.
History is in the change log. There are no open operator questions.

## Why

Three hardenings that 0007a deferred, now without any harness rewrite:

1. The JSON rewrite vocabulary is executed twice, once by the streaming rewriter and once by the DOM rewriter. They are
   tested against each other only for nested objects at six depths, and the streaming side implements four predicates
   the DOM side throws on, so switching executor changes behavior silently.
2. Three members still format floating-point numbers with .NET rules where ghc-proxy emits JavaScript bytes, and those
   bytes reach upstream request bodies and client-visible `arguments` text: 15 significant digits for integer-valued
   doubles below 1e21 (`9007199254740991` becomes `9007199254740990`) and `"R"` exponent spelling (`1E-07` where
   JavaScript prints `1e-7`).
3. Three validator helpers build an issue path from a field name instead of using the caller's path. Correct today
   because every caller is a root field; a nested caller would report the wrong `param` path with nothing to catch it.
   The same validators have no generated coverage of the zod boundary set (unsafe integers, several issues on one
   field), so a second regression of the 0006 early-return bug is possible.

## Starting point (`main` `0065cfdc`)

- **Vocabulary.** `Kernel/JsonRewrite/` holds four closed enums:
  `JsonRewriteOpKind` 10 (`SetAtPath`, `RemoveAtPath`, `RenameKey`, `ProjectObject`, `RemoveArrayElementsWhere`,
  `ReplaceSubtree`, `RewriteString`, `ClampNumber`, `HeaderSet`, `HeaderRemove`), `JsonPatchPredicate` 15 (`None`,
  `Null`, `Falsy`, `CurrentSpellingPresent`, `ChatEmptyToolCalls`, `SubagentMarkerEmptied`, `ChatDeltaRoleDropped`,
  `MessagesPlaceholderThinking`, `ResponsesUnresolvableItem`, `ResponsesBeforeLatestCompaction`,
  `ResponsesMessagePhase`, `MessagesUserTextCitations`, `MessagesCacheControlExtraKeys`, `ResponsesMarkerString`,
  `ResponsesToolNeedsNormalization`), `JsonSubtreeProducer` 12, `JsonStringTransform` 2. Sum 39; 36 at `a2763737`,
  because 0008 added the three Responses predicates and 0012 added none. `9 * 4 * 39 = 1404`.
- **Executors.** DOM: `JsonRewriteEngine.Apply(node, ops, facts, headers)` mutates the header map in place for
  `HeaderSet`/`HeaderRemove`, marks the returned node `Modified` when a document op changed it, and otherwise leaves it
  by reference. Stream: `JsonStreamRewriter.Rewrite(bytes, ops, facts, headers)` returns
  `JsonRewriteResult(body, BodyChanged, Headers)`. Both take an optional `RequestFacts` used by the facts-marked
  predicates (`RequestFacts.MarkPath`).
- **Executor split.** `JsonRewritePredicates.EvaluateArrayPredicate` implements only `MessagesPlaceholderThinking` and
  `SubagentMarkerEmptied` (which itself needs a named parent array: `input`, `content`, `messages`, `.cs:100-110`) and
  throws `NotSupportedException` for the rest, while `JsonRewriteStream.Arrays.cs:372-384` implements `None`, `Null`,
  `Falsy`, `ChatDeltaRoleDropped`, `SubagentMarkerEmptied`, `ResponsesUnresolvableItem`,
  `MessagesPlaceholderThinking` and the facts-marked arm on raw bytes. The DOM array path reaches the throwing copy
  through `JsonRewriteEngine.cs:308`. The one stream-vs-DOM test,
  `JsonStreamRewriterTests.StreamingRewriteMatchesDomAcrossObjectFrameDepthBoundaries`, covers nested objects only, at
  depths 15, 16, 17, 32, 33, 64 (0006 r4 P3). `JsonRewritePredicates.ShouldRemoveElement` already implements the DOM
  predicate decision for six members.
- **Legacy number formatting** (three members; `ToString("0")` for integer-valued doubles below 1e21, `ToString("R")`
  otherwise):
  - `SubagentMarkerValue.JsNumber(double)` (`SubagentMarkerValue.cs:74-101`);
  - `JsonRewriteProducers.ClampNumber(...)` (`:475-477`);
  - `JsonRewriteStream.TryClampNumber(...)` (`JsonRewriteStream.cs:302-304`).
  Both clamps re-emit only when the value changed (`:470` and `:296`). `.harness/source-literal-rules.json` rule
  `number-format` allows these three members with a reason beginning `0007c migrates`, plus six permanent members
  (quota display, log seconds, and the zod/clamp diagnostic texts that J.5 fixtures pin).
  `Kernel/JsJson/JsNumberText.Format(double)` exists and is JavaScript-exact. `ResponsesResourceQuery` already formats
  its `starting_after`/`limit` headers with it (`:181`, `:212`). The 0008 helper `FormatJsNumber` no longer exists: 0008
  routed those call sites through `JsNumberText` itself.
- **Issue paths.** `source-literal-guard` rule `issue-path-root` reports exactly 3 findings on this base, all allowlisted
  with a reason beginning `0007c`:
  `AnthropicMessagesRequestValidator.ValidateOptionalBoolean(...)` builds `[property]`
  (`AnthropicMessagesRequestValidator.Fields.cs:392`; its only caller is `ValidateStream` at `:460`);
  `OpenAiChatRequestValidator.ValidateMaxTokens(..., string name)` (`:181-182`, called with `max_tokens` and
  `max_completion_tokens`) and `ValidatePenalty(..., string name)` (`:235-236`) build `[name]`. A constant collection
  element (`AnthropicMessagesRequestValidator.Blocks.cs:690`, `[LegacyOutputFormatKey]`) is not a finding, and neither
  is a literal one (`["stream"]` at Chat `.Fields.cs:232-233`).
- **Validator integer fields** (every integer call site):
  - `anthropic.messages`: `max_tokens` (`int().nonnegative()`, required), `top_k` (`int().positive().optional()`),
    `thinking.budget_tokens` (`int().positive()`, nested `["thinking","budget_tokens"]`) — 3 fields;
  - `openai.chat`: `max_tokens` and `max_completion_tokens` (one helper), `n` (`int().positive()`), `seed` (`int()`),
    `thinking_budget` (`int().positive()`) — 5 fields;
  - `openai.responses`: `max_output_tokens`, `max_tool_calls`, `compact_threshold` (nested,
    `OpenAiResponsesRequestValidator.Root.cs:35,36,338`) — 3 fields.
  ghc-proxy at the pinned reference `ee0b3d5` declares all of them in zod
  (`src/ingest/validation/anthropic-messages.ts:258,303,320`, `openai-chat.ts:102,104,111,116`,
  `responses.ts:317,349,350`, `shared.ts:10` `nonNegativeIntegerSchema = z.number().int().nonnegative()`), except that
  `openai-chat.ts` has no `max_completion_tokens` key: ghc-proxy accepts that field unvalidated, which is the existing
  delta `chat-validation-current-fields` (already carried by `Fixtures/OpenAiChatProtocol/invalid/mct-*.meta.json`).
  The existing per-protocol validator suites cover named single cases, not the boundary set; no class named
  `ValidatorBoundary*` exists.
- **Provenance precedent (0012).** `tests/Ghcp.CodecTests/OracleProvenanceTests.cs:10` owns its probes root as a
  private constant (`docs/evidence/0012-upstream-queue-recovery/probes`), lists its fixture roots with minimum counts,
  and requires every scanned file to be claimed by exactly one manifest entry under that root
  (`EveryScopedFileHasExactlyOneMatchingManifestEntry`). Its `FixtureRoots` scan
  `Fixtures/OpenAiResponsesProtocol` with `SearchOption.AllDirectories`; they do not scan the Messages or Chat fixture
  roots. `.github/workflows/ci.yml:171-174` gives 0012 its own capture step writing `artifacts/counts/0012`, because
  `--capture` deletes and rewrites `<dir>/<project>/<rid>/ci-run.json`; the `filtered-counts-*` upload takes all of
  `artifacts/counts/`.
- **CI today.** `.github/workflows/ci.yml`'s `tier1` matrix runs win-x64 (windows-latest) and linux-x64 (ubuntu-latest)
  only; the osx-arm64 leg is commented out by `c126f7fd` (PR #25) with the instruction to restore it by reverting the
  line. `guards` and `egress-deny` run on every PR. `TrxCounters` still lists three tier-1 RIDs for the `--out` walk,
  which is why this goal does not use `--out`.

## Scope

### A. Rewrite vocabulary matrix (`RewriteVocabularyMatrixTests`, CodecTests)

One generated suite: one `[Test]` with a `MethodDataSource`, one case per (depth, shape, member).

- Depths, as a named data source: 15, 16, 17, 31, 32, 33, 63, 64, 65.
- Shapes, as a named data source: objects; arrays of arrays; alternating starting with an object; alternating starting
  with an array. A shape is only the outer wrapper.
- Members: every member of `JsonRewriteOpKind`, `JsonPatchPredicate`, `JsonSubtreeProducer` and `JsonStringTransform`,
  produced by `Enum.GetValues<T>()`. No member is written in prose; a new enum member adds cases without editing them.
- Per member, a builder supplies the op **and** the leaf context the member needs. Examples that must be honoured:
  `CurrentSpellingPresent` needs a sibling key; the DOM side of `SubagentMarkerEmptied` needs a named parent array
  (`input`, `content`, `messages`), which the builder wraps even in the array-of-arrays shape; facts-marked predicates
  need `RequestFacts.MarkPath`; `MessagesSearchResultFlatten` needs a `tool_result` parent; `ClampNumber` needs a bound
  that differs from the element value. The builder is an exhaustive `switch` per enum whose default arm fails the case
  naming the unhandled member.
- For each case, run `JsonStreamRewriter.Rewrite` and `JsonRewriteEngine.Apply` against the same input and the same
  header map, then assert:
  - canonical equality of the two bodies (sorted keys, canonical numbers);
  - **effect**: DOM's returned node is `Modified` or the header map changed, and stream's `BodyChanged` is true or its
    `Headers` differ from the input map. Headers are part of "effect" because `HeaderSet` and `HeaderRemove` never
    change a body;
  - **depth**: the frame the builder starts from nests exactly the case's number of containers — the
    `Utf8JsonReader.CurrentDepth` of its innermost placeholder token equals the case depth — so a shape that flattens
    the document by one level turns the case red instead of passing on both executors. The measured document needs
    `MaxDepth` 66 for the depth-65 cases, because the leaf context sits one level below the wrapper; the depth
    measurement itself reads the wrapper's placeholder at `MaxDepth = 66`, as `JsonStreamRewriterTests.ApplyStreamAndDom`
    parses its bodies with `MaxDepth = 256`;
  - **or** both executors throw `NotSupportedException`.
  One executor implementing a member the other throws on is a failure, and so is a member that is silently skipped.
- A second test in its own class, `RewriteVocabularyMatrixCoverageTests`, asserts the generated case count equals
  `9 * 4 * (sum of the four Enum.GetValues lengths)` using the literal factors 9 and 4, so removing a depth or a shape
  from a data source turns it red. On this base the count is 1404.
- A third test in its own class, `RewriteVocabularyMatrixFramesTests`, asserts for every (shape, depth) that the frame's
  measured `CurrentDepth` equals the depth, which is what makes the "shape flattened by one level" mutation observable
  in a small TRX.
- Every test carries `[Timeout(10_000)]`. TUnit applies `[Timeout]` per invocation, and each data row is its own
  invocation, so no exemption is needed and no `test-timeout` allowlist entry is added.
- Predicate split: `JsonRewritePredicates.EvaluateArrayPredicate` keeps both of its arms — the path-aware
  `SubagentMarkerEmptied` one (`input`, `content` under `input`, `content`/`system`, `messages`) and
  `MessagesPlaceholderThinking` — and only its `default` throw becomes the `ShouldRemoveElement` decision (`None`,
  `Null`, `Falsy`, `ChatDeltaRoleDropped`) plus the facts-marked arm, and the DOM engine's array path reaches that
  decision. The facts-marked arm is one method, `JsonRewritePredicates.EvaluateFactsMarkedArrayElement`, called by both
  executors, so a path without marks keeps every element instead of throwing; `RewriteVocabularyMatrixFactsTests` (a
  data row per facts-marked member) runs the marked and unmarked decisions and asserts the same bytes and the same
  `BodyChanged` flag from both executors. The path-aware arm is not folded into `ShouldRemoveElement`: that method's `SubagentMarkerEmptied` case is
  `IsMarkerEmptiedMessage` alone (`JsonRewritePredicates.cs:79-80`), while the array arm at `:104-137` also handles the
  Responses `input`/`content` and the Messages `content`/`system`/`messages` shapes, and folding them together would
  change behavior on both protocols. The streaming arm keeps evaluating raw bytes (it must not materialize a node per
  element); the matrix, not textual sharing, is what proves the two arms equal.

### B. Legacy JS-number call sites (`JsNumberText`)

- `SubagentMarkerValue.JsNumber(double)`, `JsonRewriteProducers.ClampNumber(...)` and
  `JsonRewriteStream.TryClampNumber(...)` delegate to `Kernel/JsJson/JsNumberText` instead of calling `ToString`
  themselves. No magnitude branch remains in those members beyond what `JsNumberText` already does.
- The three reason-`0007c` entries are removed from the `number-format` allowlist. The six permanent entries keep their
  reasons: `CheckUsageReport.ToJavaScriptExponential`, `CheckUsageReport.Number`, the `ShutdownDrainTracker`
  constructor, `AnthropicMessagesRequestValidator.ValidateNumber`, `OpenAiChatRequestValidator.ValidateNumberValue` and
  `CopilotTokenExchanger.ClampExpiresAt`, whose bytes mirror zod/ghc-proxy diagnostics or log text.
- 0008's call sites: `ResponsesResourceQuery` must still format through `JsNumberText.Format` and must not gain a
  `number-format` finding. A finding there is fixed, never allowlisted.
- `JsNumberSitesTests` asserts one number set per site, and the threshold equals the number of assertions:
  - marker (`JsNumber` → the marker string): `9007199254740991`, `9007199254740992`, `12345678901234567`,
    `1E-07` inbound (must print `1e-7`), `1.5e300` — 5 cases;
  - DOM clamp (`ClampNumber`): bound = `9007199254740991` with element `-1`; bound = `12345678901234567` with element
    `0`; bound = `1e-7` with element `0`; max = `1e21` with element `2e21`; max = `1.5e300` with element `1.6e300` —
    5 cases, each asserting the re-emitted number bytes;
  - stream clamp (`TryClampNumber`): the same five bounds and elements, asserting the rewritten body bytes — 5 cases.
  Total 15.

### C. Issue paths (`issue-path-root` reports 0)

- The invariant: an issue path is built by appending the field to the caller's incoming path, and the emitted path for
  `stream` is `["stream"]`, never `["stream","stream"]`.
- `AnthropicMessagesRequestValidator.ValidateOptionalBoolean` takes the caller's `IReadOnlyList<object> path` and
  appends `property` to it; `ValidateStream` passes the empty root path `[]` and the property name.
- `OpenAiChatRequestValidator.ValidateMaxTokens` and `ValidatePenalty` take the caller's path for the issue and keep the
  field name for `FindProperty`; each caller passes both as literals (`["max_tokens"]` with `max_tokens`, and so on), so
  no helper builds a one-element collection from a parameter or local.
- No behavior changes: every current caller is a root field, so the emitted paths are unchanged and the existing
  invalid fixtures stay green.
- The reason-`0007c` entries are removed from the `issue-path-root` allowlist; its `allowed` array becomes empty and its
  report has 0 findings on the head.
- Self-test: the existing finding plants (`issue-path-root`, `issue-path-root.array`) and the constant plant
  (`issue-path-root.constant`) stay; one new plant `issue-path-root.appended-path` writes `Issue([.. path, name])` — a
  two-element collection built from a parameter — and expects no finding, pinning the shape the fixed call sites use.
  It registers as `source-literal-guard.issue-path-root.appended-path` (`Plants.fs` prefixes every case name with
  `source-literal-guard.`), and `--filter` is an exact ordinal match, so the filter runs under that full name. The bare
  `path` argument is not planted: the rule only inspects one-element collections, so that plant would be vacuous.

### D. Validator boundary parity (J.5, three validators)

A generated fixture matrix, one cell per (field, input), with a zod oracle from the pinned ghc-proxy reference:

- Inputs (13): `9007199254740991`, `9007199254740992`, `-9007199254740991`, `-9007199254740992`, `1e300`, `-1e300`,
  `0`, `-0`, `-1`, `1`, `1.5`, absent, `null`. Bodies are otherwise valid so that only the target field yields issues.
- Fields: Messages `max_tokens`, `top_k`, `thinking.budget_tokens` (39 cells); Chat `max_tokens`,
  `max_completion_tokens`, `n`, `seed`, `thinking_budget` (65 cells); Responses `max_output_tokens`, `max_tool_calls`,
  `compact_threshold` (39 cells).
- Layout:
  - Messages: `tests/Ghcp.CodecTests/Fixtures/AnthropicMessagesProtocol/invalid/boundary/<field>-<input>.{in,oracle,error,meta}.json`;
  - Chat: `tests/Ghcp.CodecTests/Fixtures/OpenAiChatProtocol/invalid/boundary/<field>-<input>.{in,oracle,error,meta}.json`;
  - Responses: `tests/Ghcp.CodecTests/Fixtures/ValidatorBoundaries/responses/<field>-<input>.{in,oracle,error,meta}.json`.
  The two `invalid/boundary/` subtrees keep the existing non-recursive `InvalidCaseNames()` suites unchanged. Responses
  cells sit outside `Fixtures/OpenAiResponsesProtocol/` because 0012's frozen `OracleProvenanceTests` scans that root
  recursively and requires every file there to be claimed by a manifest under 0012's probes root; a new
  `Fixtures/ValidatorBoundaries/` root is claimed by this goal's own manifest check (`NumberHardeningProvenanceTests`),
  and 0012's test is not edited.
- `Fixtures/ValidatorBoundaries/` mirrors no single slice (three validators), and `naming-guard`'s `R7.fixture-mirror`
  demands a `src/Ghcp/Features` or `src/Ghcp/Kernel` folder of that name, so `NamingGuard.fs`'s `crossSliceFixtures`
  set gains exactly `tests/Ghcp.CodecTests/Fixtures/ValidatorBoundaries`. That set is the file's existing exemption
  mechanism for `AnthropicToChat` and `Corpus`; this goal adds one entry and nothing else there.
- `oracle.json` is ghc-proxy's validation result at the pinned reference for that body. Where ghcp deliberately differs
  (`max_completion_tokens`, accepted unvalidated there), `meta.json` carries the existing delta
  `chat-validation-current-fields` and `error.json` uses the non-custom `Invalid input` message form, exactly as
  `Fixtures/OpenAiChatProtocol/invalid/mct-2p53.*` does today. Zod-backed cells carry zod's own message text.
- `meta.json` carries what the existing per-protocol suites already read (`contentType`, `kind`, `expectedStatus`,
  `oracleStatus`, `sources`, `deltas`; for Responses also `inputTokens` and `applyPatch`).
- The tests `ValidatorBoundaryMessagesTests`, `ValidatorBoundaryChatTests` and `ValidatorBoundaryResponsesTests` assert
  status, dialect, `param`, `type`, and `details` as an ordered list of `(path, code)` with count and order equal to the
  oracle. Nested paths (`thinking.budget_tokens`, `compact_threshold`) must carry their full parent path; that is also
  J.3's nested-path proof for the Messages mode.
- No validator returns after the unsafe-int `too_small` when a `>0`/`>=0` issue must follow: `-9007199254740992` on a
  positive or non-negative field emits `too_small >=-9007199254740991` and then `too_small >0`/`>=0`, in that order.
- Sibling sweep: every divergence the generated cells expose in `OpenAiChatRequestValidator` and
  `OpenAiResponsesRequestValidator` is fixed in this PR. On this base the Chat helper already continues after the unsafe
  `too_small` and `ValidateNonNegativeInteger` emits both issues; if the oracle shows no divergence, the evidence records
  "0 fixes" per validator rather than claiming one.

### E. Both executors, always

- "Throws for unimplemented" is proven by section A for the whole vocabulary: the member set comes from
  `Enum.GetValues<T>()`, and each throwing member is exercised on the stream executor and the DOM executor in the same
  case. A test that drives one producer does not satisfy this.
- A newly added enum member therefore fails the matrix until a builder exists and both executors either implement it or
  throw, which is the contract for 0009/0010 additions.

### F. Evidence tooling for this goal (0012 precedent; no harness migration)

- No harness migration: `CaseResults.fs`, `EvidenceClauses.fs`, `OracleRegen.fs`, `TrxCounters.fs` and
  `SourceLiteralGuard.fs` keep their logic. The only edits are this goal's allowlist entries in
  `.harness/source-literal-rules.json`, its one plant in `Plants.fs` plus `SourceLiteralGuard.plantNames`, the one
  `crossSliceFixtures` entry in `NamingGuard.fs` (section D), and the `issue-path-root` analyzer mutation of the
  mutation table, which touches `SourceRules.fs` for one red run and is restored.
- `ci.yml` gains one `trx-counts --capture` step for this goal writing `artifacts/counts/0007c`, and nothing else in CI
  changes. The `filtered-counts-*` upload already takes `artifacts/counts/`.
- This goal's evidence tooling lives under `docs/evidence/0007c-rewriter-number-hardening/probes/` (TypeScript, run by
  Bun): the boundary generator, the plan/threshold extractor, and a `check-generators.ts` import-closure check. Its tests
  own a private `ProbeRoot` constant, as `OracleProvenanceTests.ProbeRoot` does for 0012. No `--goal` parameter is
  added; if one is ever wanted it belongs to the 0002g harness goal.
- The closure check covers generator probes only. The `parse-*` probes import `mdast-util-from-markdown` and
  `mdast-util-gfm` and declare their inputs instead, exactly as 0007a's provenance test splits the two kinds
  (`TranslationOracleProvenanceTests.cs:57-76`).
- No byte-stable regeneration check: the manifests' sha256 claims plus `NumberHardeningProvenanceTests` are the
  provenance proof, as for 0012.

## Done when

**Shared clauses.** Every item below uses these clauses.

> **Counts (R-COUNTS).** Counts come from TRX, never from console text.
> - One `ci.yml` tier-1 step:
>   `dotnet fsi build.fsx trx-counts --capture --trx artifacts/counts/0007c --thresholds docs/evidence/0007c-rewriter-number-hardening/count-thresholds.json`.
>   The directory is per goal because `--capture` deletes and rewrites `<dir>/<project>/<rid>/ci-run.json`.
> - `--capture` runs every threshold filter itself with `/*/*/<Class>/*`, and fails on: a missing TRX; a missing
>   `Counters` element; a non-integer attribute; `@failed` > 0; `ResultSummary/@outcome` not `Completed`;
>   `@executed` != `@passed`; `@passed` below the threshold; a filter that matches no test (TUnit exit code 8 or
>   `@total` = 0); an executed test class outside the requested filter. It writes `<class>.trx` and `ci-run.json`
>   (commit, run id, attempt, job `tier1`, RID, project, per-suite digests) per project and RID.
> - The step must exit 0 on **every tier-1 RID the `ci.yml` matrix runs on the head**: win-x64 and linux-x64 while the
>   macOS pause of PR #25 holds, and osx-arm64 as well once that leg is restored. There is no cross-RID `--out` receipt
>   and no three-RID walk requirement.
> - Local iteration for one class reads `TestRun/ResultSummary/Counters/@passed` from the TRX written by
>   `dotnet test tests/<Project>/<Project>.csproj -c Release -- --treenode-filter "/*/*/<Class>/*" --report-trx
>   --report-trx-filename <Class>.trx --results-directory artifacts/counts/0007c/local`, parsed with `XDocument`
>   (namespace `http://microsoft.com/schemas/VisualStudio/TeamTest/2010`); the console is never parsed.
> - **Thresholds are contract literals.** This goal's `probes/parse-mutation-plan.ts` parses this file with mdast
>   (`mdast-util-from-markdown` + `mdast-util-gfm` + `micromark-extension-gfm`) and writes
>   `probes/count-thresholds.oracle.json` as `[{class, project, threshold}]`, listed in its manifest.
>   `NumberHardeningThresholdsTests` (CodecTests, STJ, its own `ProbeRoot` constant) asserts that the committed
>   `docs/evidence/0007c-rewriter-number-hardening/count-thresholds.json` — the file the CI step reads — equals that
>   oracle entry for entry. A lowered threshold is caught by that test, not by a mutation row: `evidence-guard` records
>   a mutation only on a path under `src/`, `tools/`, `tests/`, `.harness/` or `bench/` (`EvidenceResults.fs:60-67`,
>   `EvidenceGuard.fs:539-541`), and the file sits under `docs/evidence/`.

> **Self-test results (R-SELFTEST).** `dotnet fsi build.fsx self-test --json <path>` writes the canonical 0002d
> `{schema:1, cases:[{name, passed, ...}]}`. The guards job records the SHA-256 of those exact bytes in
> `selftest.ci-run.json` with the code commit, workflow run and attempt.
> - Each named case is run as `dotnet fsi build.fsx self-test --filter <name> --json <path>` and must exit 0.
> - `--filter` is an exact ordinal match; a filter that matches zero cases exits 1 (proved by `cli.zero-match-filter`),
>   and a selected case that fails exits 1.
> - The exit code is the verdict; console text is never parsed.

> **Behavior must-fail.** Against the base `0065cfdc`:
> - `dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -c Release -- --treenode-filter "/*/*/RewriteVocabularyMatrix*/*"`
>   exits 8 (0 tests) there, and passes 1446 here (the 1404 matrix cases, the 1 coverage case, the 36 frames cases,
>   the 2 facts cases and the 3 spot cases);
>   the nine new count classes below all match 0 tests there, so the `trx-counts` threshold check cannot pass on that
>   tree.
> - `artifacts/source-literal-guard.json` (the guard's artifact, read with STJ, not the `--json` findings file):
>   `Rules[Id=issue-path-root].Matches` is 3 there and 0 here, with `Allowed` 3 and 0;
>   `Rules[Id=number-format]` has `Matches` 15 and `Allowed` 15 there, and `Matches` 9 and `Allowed` 9 here; and on the
>   head no `Findings[]` entry of rule `number-format` names `SubagentMarkerValue.JsNumber`, `ClampNumber` or
>   `TryClampNumber` in its `Member` field.
> - The new self-test case matches nothing under `self-test --filter source-literal-guard.issue-path-root.appended-path`
>   there (exit 1, `cli.zero-match-filter`) and exits 0 here.

1. **Gate and CI.**
   - On the head, CI's `gate --group guards --json` and `gate --group tests` both exit 0 and every check in the JSON has
     `status` `PASS` (`Gate.fs:117-121` writes `PASS`/`FAIL`/`SKIP`); `guards` includes `source-literal-guard`, and
     `loc-guard`, `naming-guard`, `slice-deps-guard`, `platform-guard`, `deprecated-field-guard` and `evidence-guard`
     all pass. The local `gate --json` is not the citation: without gitleaks the `secrets` check is `SKIP`
     (`Gate.fs:151`). Hand-written files stay <= 1,000 lines and `.harness/loc-ratchet.txt` gains no path.
   - `source-literal-guard`'s head artifact reports: `issue-path-root` `Matches` 0 and `Allowed` 0; `number-format`
     `Matches` 9 and `Allowed` 9, nine matches across the six permanent allowlist members; `unbound` 0; `empty-scope` 0;
     generator diagnostics 0; `test-timeout` findings only inside the frozen `a2763737` baseline, with no entry added by
     this goal. The numbers are read from `artifacts/source-literal-guard.json` as JSON.
   - Zero IL2xxx/IL3xxx warnings; no new NuGet package (`HarnessBaselineTests` with an empty `allowed-packages.json` for
     this goal).
   - Every job the workflow runs on the final head is `conclusion` `success`: tier-1 win-x64 and linux-x64 (`test`,
     `test --aot`, `smoke`, the 0007c capture step), `guards` and `egress-deny`; osx-arm64 is included if that leg is
     back on `main` at merge time. The run id is read with `gh run view <id> --json jobs,conclusion` and recorded.
     Egress violations 0.
2. **R-SELFTEST names exit 0** (the self-contained literal list; each name is run with `--filter` as in the clause
   above, and no `selftest-expected.json` is added because nothing would read it):
   - `source-literal-guard.issue-path-root`, `source-literal-guard.issue-path-root.array`,
     `source-literal-guard.issue-path-root.constant`, `source-literal-guard.issue-path-root.appended-path`,
     `source-literal-guard.number-format`, `source-literal-guard.clean`;
   - `number-format.append`, `number-format.interpolation`, `number-format.concatenation`, `number-format.format`,
     `number-format.convert`, `number-format.receiver`, `number-format.nullable`, `number-format.boxing`;
   - `trx-counts.provenance`, `trx-counts.incomplete`, `cli.zero-match-filter`.
   The new case is `issue-path-root.appended-path` (section C); the rest are existing cases this goal depends on. It
   also keeps `evidence-guard` green by leaving 0007a's evidence untouched.
3. **Filtered counts (R-COUNTS; CodecTests unless marked; each at least):**
   - `RewriteVocabularyMatrix*` **1404**: 9 depths x 4 shapes x 39 members;
   - `RewriteVocabularyMatrixCoverage*` **1**: the 9 x 4 x member-count equality;
   - `ValidatorBoundaryMessages*` **39**: 13 inputs x 3 fields;
   - `ValidatorBoundaryChat*` **65**: 13 inputs x 5 fields;
   - `ValidatorBoundaryResponses*` **39**: 13 inputs x 3 fields;
   - `JsNumberSites*` **15**: five per site (marker, DOM clamp, stream clamp);
   - `NumberHardeningProvenance*` **2**: the boundary fixture manifest and the probes manifest;
   - `NumberHardeningThresholds*` **1**;
   - `NumberHardeningMutationPlan*` **1**.

   Each item is a `trx-counts` class prefix (`TrxCounters.classPattern` appends `*`), so `RewriteVocabularyMatrix*`
   also matches `RewriteVocabularyMatrixCoverageTests`, `RewriteVocabularyMatrixFramesTests`,
   `RewriteVocabularyMatrixFactsTests` and `RewriteVocabularyMatrixSpotTests`: CI executes 1446 for that row against
   its floor of 1404, and 1 for the coverage row.

   **AOT parity.** The CodecTests `@total` and `@passed` from the JIT TRX equal those from the TRX the AOT executable
   writes under `test --aot`, on every tier-1 RID the matrix runs. Every suite above is CodecTests.
4. **Behavior checks behind the counts.**
   - The matrix asserts, per case, canonical stream-vs-DOM equality and either the effect defined in section A (body or
     headers) or a two-executor throw, with members, depths and shapes taken from code, and that the frame's innermost
     placeholder token sits at `Utf8JsonReader.CurrentDepth` equal to the case depth.
   - `JsNumberSitesTests` asserts the 15 cases of section B, including `2^53-1`, `2^53`, `12345678901234567`
     (`12345678901234568`), `1e-7` from an `1E-07` input, `1e+21` and `1.5e+300`.
   - The boundary suites assert `details` count and order against the zod oracle, including two issues on
     `-9007199254740992` in that order, and the full nested path for `thinking.budget_tokens` and `compact_threshold`.
   - `NumberHardeningProvenanceTests` walks the three boundary trees and asserts every file is claimed by exactly one
     entry of `probes/generate-validator-boundaries.manifest.json` with a matching sha256, that
     `probes/parse-mutation-plan.ts`'s manifest lists its inputs (this goal file and the evidence file) and its two
     outputs, and that `probes/check-generators.ts` (TypeScript compiler API, run by Bun, the 0007a pattern) shows every
     generator probe's import closure reaching the pinned ghc-proxy reference. The `parse-*` probes are exempt from that
     closure: they import `mdast-util-from-markdown` and `mdast-util-gfm` and declare their inputs instead, as 0007a's
     test splits the two kinds (`TranslationOracleProvenanceTests.cs:57-76`).
5. **Test quality (binding).** One mutation id per right-hand-column entry below, each `caught`.

   | Area | Proof tests (inputs) | Mutation each must catch |
   |---|---|---|
   | Vocabulary matrix (A) | every member x 9 depths x 4 shapes; effect over body and headers; measured depth; two-executor throws | one `EnsurePathCapacity` call removed for the object frame; one depth removed from the depth source; one container frame skipped in the shape builder (every shape flattened by one level); the streaming arm made silent for `MessagesPlaceholderThinking` |
   | Executor split (A) | `None`, `Null`, `Falsy`, `ChatDeltaRoleDropped` on an array element, both executors | `EvaluateArrayPredicate` throws for `ChatDeltaRoleDropped` again (DOM arm deleted) |
   | Legacy JS numbers (B) | the three migrated sites over the 15 assertions of section B | the marker site reverted to `number.ToString()`; the stream clamp reverted to `clamped.ToString("0", InvariantCulture)` |
   | Issue paths (C) | the 3 fixed members; rule report 0; nested `thinking.budget_tokens` path; the appended-path plant | `ValidateMaxTokens` drops the caller path (`path` -> `[]`); `ValidatePenalty` drops the caller path; `issue-path-root` stops flagging a parameter element (analyzer mutation in `SourceRules.fs`) |
   | Boundary parity (D) | 143 generated cells, zod-equal details and order | early return after the unsafe `too_small` in the Chat helper; the Chat non-integer guard inverted (`!=` -> `==` at `OpenAiChatRequestValidator.Fields.cs:144`); `max_completion_tokens` removed from the Chat field list |
   | Responses sweep (D) | 39 cells, nested `compact_threshold` path | the non-negative check after the unsafe `too_small` in `ValidateNonNegativeInteger` never fires; `compact_threshold` loses its parent path segment |
   | Oracle provenance | boundary manifests; plan parser manifest | one generated fixture byte edited by hand |
   | Executor facts (A) | a facts-marked `RemoveArrayElementsWhere` with marks and without, both executors | the DOM facts-marked array fallback removed, so an unmarked path throws again |

   **How the table is judged.** This goal's `probes/parse-mutation-plan.ts` parses this table and the evidence mutation
   table with mdast + GFM and writes `probes/mutation-plan.json` as `[{area, entry, id, result}]`.
   `NumberHardeningMutationPlanTests` (STJ, `ProbeRoot` constant) asserts every entry has an id and every `result` is
   `caught`. `not run` is allowed only with a stated reason; the test counts those entries and fails above 10% of the
   table. There are 17 mutation ids across the 8 rows, and every one is recordable: `evidence-guard` records a mutation
   only on a path under `src/`, `tools/`, `tests/`, `.harness/` or `bench/`, so the threshold, plan-parser and generator
   checks keep their positive tests (`NumberHardeningThresholdsTests`, `NumberHardeningMutationPlanTests`,
   `NumberHardeningProvenanceTests`) and carry no mutation row.
6. **Evidence (0002e v2 layout).** `docs/evidence/0007c-rewriter-number-hardening.md` plus its directory;
   `evidence-guard` passes over it. No `evidence-clauses` receipt is used by this goal.
   - Mutations, one id per test-quality mutation: `<id>.json` (`{schema:2, commit, command, mutation:{path,line,old,new},
     restored:{path,line}}`) and `<id>.{red,green}.{trx,json}` logs; recorded only on committed SHAs that are ancestors of
     `HEAD` (`git merge-base --is-ancestor`, exit code only), one mutation per run, the mutated line restored before the
     green run. The `Mutation` cell carries the exact `<path>:<line>` code span; the `Test` cell is the TRX class and
     display name, or `harness:<case>` for a self-test case. Mutate the copy production executes (`JsonRewriteEngine`'s
     DOM array dispatch, the streaming arm, the validator helper the runtime calls).
   - Judging artifacts, repository-persisted: `count-thresholds.json`, `mutations/`, and `probes/` with the three
     manifests and the two extracted JSON files.
   - Judging artifacts, CI-only (their artifact names and the otherwise-green run id are recorded in the PR body, not
     committed, as in 0012): `gate.json`, `selftest.json` + `selftest.ci-run.json` (one filtered run per R-SELFTEST
     name), `source-literal-guard.json` (the artifact, not the `--json` findings file), and the `filtered-counts-*`
     contents under `artifacts/counts/0007c/<project>/<rid>/`.
   - Design edits of this PR (below) are committed before the evidence-only commits.
   - **Merge.** Squash title `feat: Goal 0007c <title> (#N)`; `Done` becomes the first word of `Status:` and of the
     `docs/design.md` goal-table cell for 0007c; `0007c-rewriter-number-hardening` is appended to
     `.harness/evidence-frozen.txt`.
7. **Constraints that must hold.** No behavior change beyond the three migrated number sites, the DOM predicate set and
   any validator divergence the oracles expose; every 0007a, 0006, 0008 and 0012 suite and every existing smoke case
   stays green; both executors keep the same predicate set; no new slice, package or guard; 0007a's evidence is not
   edited.
8. **Failure control.**
   - Stop and report before code if the 39-member base does not enumerate to 39 (an out-of-band enum change on `main`),
     if ghc-proxy `ee0b3d5` cannot be checked out clean for the boundary generator, or if a matrix member cannot be built
     or made to throw without a production change that belongs to 0009/0010. There is no test-only hook and no "leave it
     throwing" escape hatch: report the member and stop.
   - If a generated zod cell disagrees with ghcp in a way that is a deliberate delta, add a `deltas` entry with a delta
     id that already exists in `parity-matrix.md`; never invent a delta id and never loosen an assertion to fit.
   - macOS leg: the pass conditions name the tier-1 RIDs the matrix runs. If the osx-arm64 leg is restored on the head at
     merge time, it must be included in the CI clause and in the capture step; the restore instruction lives at
     `.github/workflows/ci.yml:117`, and a restore after merge does not fail this goal.
   - Rows are never thinned to fit the window. If the goal overruns, stop and report what is done and what is left.
9. **Size.** About 13 h for one agent run:
   - boundary fixture generator over 143 cells with the zod oracle, deltas and manifest 2.0 h;
   - the three boundary suites and any divergence fixes 1.5 h;
   - issue-path fixes, allowlist removals and the one plant 0.75 h;
   - legacy number migration, `JsNumberSitesTests` (15) and allowlist removals 1.25 h;
   - vocabulary matrix (39 builders with leaf contexts), the coverage test and the `EvaluateArrayPredicate` unification
     3.0 h;
   - this goal's probes (mutation plan, thresholds oracle, generator check) and its three evidence tests 1.5 h;
   - 17 mutation ids 1.5 h;
   - design edits, evidence assembly, `evidence-guard`, the `ci.yml` step and a green gate 1.25 h.
   If a tighter goal is wanted, sections A and E (matrix plus predicate unification) split cleanly from B, C and D.

## Out of scope

- count_tokens, the tokenizer and the Chat SSE field rule (0007d).
- The recorded corpus and `corpus-guard` (0007b).
- Any harness migration beyond this goal's one plant registration, its allowlist entries and its one
  `crossSliceFixtures` entry: 0002f/0002g own parser migrations, analyzer-host work and any `--goal` parameter for the
  evidence commands. This goal adds no ratchet row.
- Messages -> Responses and every Responses IR member (0009); Responses <-> Chat and the round-trip property (0010).
- New rewrite vocabulary members, new rewrites, and any change to what an existing op does.
- Changing the six permanently-reasoned `number-format` members, or the zod/ghc-proxy diagnostic text the fixtures pin.
- Editing 0012's `OracleProvenanceTests`, 0007a's evidence, or `docs/design.md`'s goal-table cell in the activation
  commit.
- `modelRewrites`, D5 on other scopes, overloads (0011); queue and retries (0012); `RequestActivity` (0016).

## Design-doc edits this goal makes (same PR)

- **canonical-ir.md, section 6.** Add: the streaming rewriter and the DOM rewriter are canonically equal for every
  vocabulary member at nesting depths 15, 16, 17, 31, 32, 33, 63, 64 and 65, in objects, arrays of arrays, and both
  alternating shapes; "effect" covers the body and the header map; a member that neither executor implements throws
  `NotSupportedException` on both, and one executor implementing a member the other throws on is a defect — the
  vocabulary matrix at depth boundaries.
- **canonical-ir.md, section 7.** Replace "The full JSON rewrite vocabulary matrix is 0007c" with the named suites and
  their rule: cases come from `Enum.GetValues<T>()` over the four enums, the count must equal
  `9 * 4 * (sum of the four member counts)` (1404 at `0065cfdc`), and members are never listed by hand.
- **parity-matrix.md.** No row changes: `chat-validation-current-fields` already covers the Chat `max_completion_tokens`
  delta, and the migrated number sites are byte-level parity with ghc-proxy, not a delta.
- **slice-map.md, R7.** Add `Ghcp.CodecTests/Fixtures/ValidatorBoundaries` to the exact cross-slice fixture roots, next
  to `AnthropicToChat` and `Corpus`; the root spans three protocol validators.
- **aot-and-dependencies.md.** No package row (no new dependency).
- **design.md.** The 0007c goal-table cell is **not** edited by the activation commit: it stays
  `Provisional (no Done-when yet)` so the lifecycle check sees a non-`Done` file and a non-`Done` cell, and the
  implementation PR sets it to `Done` at merge, together with `Status:`.

## Change log

- **r5 (2026-12-24, implementation lane, review round 1).** Applies the review of PR #27 head `54358e9f`.
  - P0-1: the lifecycle closes in this PR: `Status:` and the `docs/design.md` goal-table cell become `Done`, and
    `0007c-rewriter-number-hardening` joins `.harness/evidence-frozen.txt`. The plan manifest is regenerated in the same
    commit because it locks this file's sha256.
  - P0-2: the DOM array arm decides a facts-marked predicate through `JsonRewritePredicates.EvaluateFactsMarkedArrayElement`
    in both the `RemoveArrayElementsWhere` and the `RemoveAtPath` array paths, so a path without marks keeps every
    element like the streaming arm. `RewriteVocabularyMatrixFactsTests` proves the marked and unmarked decisions per
    facts-marked member.
  - P1-3: `budget-tokens-absent` and `compact-threshold-absent` now carry every required sibling, so only the target
    field is missing; the generator, the cells and the manifest are regenerated.
  - P1-4: `ResponsesToolNeedsNormalization` is implemented, so the matrix builds the real
    `ReplaceSubtree(..., ResponsesToolNormalize, ResponsesToolNeedsNormalization)` with the scan bitmap set and the leaf
    inside an array element, which makes `originalIndex` 0.
  - P1-5: Done-when 6 splits the judging artifacts into repository-persisted files and CI-only artifacts of the head's
    otherwise-green run, whose run id the PR body records (the 0012 precedent).
  - P1-6 and P3-11: `parse-mutation-plan.ts` reads the pinned commit from mdast `inlineCode` nodes, records it as
    `pinnedCommit`, validates each threshold literal without a regex, and `NumberHardeningProvenanceTests` checks every
    `outputs` sha256 instead of scraping the evidence markdown.
  - P2-7: the Responses `meta.json` cells carry `inputTokens` and `applyPatch`, the fields the existing sets read.
  - P2-8: the executor rows cite the suite that can catch them: the matrix for the capacity and streaming-arm
    mutations, `ChatDeltaRoleDropped` for the DOM arm, and a new row (m017) for the facts fallback.
  - P2-9: the evidence says 572 generated files (143 x 4) and 1446 cases for the `RewriteVocabularyMatrix*` row
    (1404 + 1 + 36 + 2 + 3).
  - P2-10: the r4 mutation-row replacements are recorded: m001 and m004 cite the new matrix suites, m005 mutates
    `ChatDeltaRoleDropped` instead of `MessagesPlaceholderThinking`, and m007 uses `ToString("0", InvariantCulture)` so
    the truncation class is proven.
  - P3-12: the PR body records linux-x64 as `@total` 5205 with `@passed` 5111 (JIT equal to AOT).
- **r4 (2026-12-24, implementation lane).** Corrections the code forced while implementing r3.
  - The depth assertion is measurable: section A and Done-when 4 now pin the `Utf8JsonReader.CurrentDepth` of the
    frame's innermost placeholder token (the wrapper, before leaf context) and record the `MaxDepth = 66` the depth-65
    cases need. `RewriteVocabularyMatrixFramesTests` (36 cases, absent from the counts list because it is not a
    threshold) makes the flattened-shape mutation observable in a small TRX.
  - `slice-map.md` R7 is edited with the rest of the design docs: it gains
    `Ghcp.CodecTests/Fixtures/ValidatorBoundaries` as a cross-slice fixture root, so the old "No slice-map change" line
    is gone.
  - The issue-path mutation row names mutations that are observable: after the fix, `Append(path, property)` and
    `[property]` produce the same path for a root caller, so "builds `[property]` again" could never turn a test red;
    the row now drops the caller path at the two Chat helpers. The legacy-number row names the .NET `ToString()` forms
    actually used by the mutations.
  - The Chat `max_completion_tokens` cells record their delta the way the existing fixtures do: the oracle is the
    reference's accepted payload (200) and the delta patch moves it to the 400 envelope ghcp returns.
- **r3 (2026-12-24, contract lane).** Applies contract review r2 (`0007c-contract-review-r2.md`, FIX REQUIRED on
  `2f4eb468`).
  - P1-1 applied: `Fixtures/ValidatorBoundaries` is declared a cross-slice root, with the one-line `crossSliceFixtures`
    entry in `NamingGuard.fs` recorded in section F, because `R7.fixture-mirror` demands a slice-named folder. The cells
    stay out of `Fixtures/JsJson` and `Fixtures/AnthropicToChat`.
  - P1-2 applied: the four mutations whose targets are under `docs/evidence/` (threshold file, plan parser, generator
    input, unnamed fixture) are dropped with the `Harness clauses` row; their positive tests stay. The recordable roots
    (`src/`, `tools/`, `tests/`, `.harness/`, `bench/`) are cited, and the table is 16 ids across 7 rows.
  - P1-3 applied: the Chat non-integer guard mutation is now `value != Math.Truncate(value)` -> `false` at
    `Fields.cs:144`; section A and Done-when 4 assert the built `Utf8JsonReader.CurrentDepth`, which makes the
    "shape flattened by one level" mutation observable instead of equivalent.
  - P1-4 applied: the must-fail filters `source-literal-guard.issue-path-root.appended-path`, the registered name
    `Plants.fs` produces, since `--filter` is an exact ordinal match.
  - P2 applied: the path-aware `SubagentMarkerEmptied` and `MessagesPlaceholderThinking` arms stay and only the
    `default` throw becomes `ShouldRemoveElement` plus the facts arm; R-SELFTEST is a per-name `--filter` exit-code
    command and `selftest-expected.json` is dropped from the artifacts; the import-closure check covers generator probes
    only, `parse-*` importing mdast + GFM as in 0007a.
  - P3 applied: nine count classes and the 1405-versus-1404 prefix note, "nine matches across six members", CI's
    `gate --group guards --json` plus `gate --group tests` with `PASS` statuses as the gate citation (local `secrets` is
    `SKIP`), `.github/workflows/ci.yml:117` instead of Goal 0024, and the estimate stays 13 h.
- **r2 (2026-12-24, contract lane).** Applies contract review r1 (`0007c-contract-review.md`, FIX REQUIRED on
  `1e553e86`).
  - P0-2 applied: section F is deleted and replaced by the 0012 precedent (own CI capture step under
    `artifacts/counts/0007c`, own probes constant inside this goal's tests, no `evidence-clauses` requirement, no
    harness migration, no goal-table flip).
  - P0-1 applied (option b): pass conditions name the tier-1 RIDs the matrix runs (win-x64, linux-x64; osx-arm64 when
    restored), the `--out` receipt is dropped, and Failure control states the macOS rule.
  - P1-1 applied: must-fails read `artifacts/source-literal-guard.json` (`Rules[]` `Matches`/`Allowed` and `Findings[]`
    `Member`).
  - P1-2 applied: Responses boundary cells move to `Fixtures/ValidatorBoundaries/responses/`, with the reason stated.
  - P1-3 applied: the uncatchable "assertion removed" mutation is replaced by "one depth removed from the depth source".
  - P2 applied: the 20 s timeout and its allowlist entry/plant/mutation row are dropped (`[Timeout(10_000)]` per
    invocation); section C states one path invariant; the four vacuous or out-of-scope plants are dropped and one
    non-vacuous `issue-path-root.appended-path` plant replaces them; the matrix escape hatch becomes "stop and report"
    and "effect" now covers headers and leaf context; predicate "sharing" becomes delegation without materializing on the
    stream path; `JsNumberSites` is enumerated (5 + 5 + 5 = 15); the two deferred 0007a mutation rows are restored
    (streaming arm silent, `issue-path-root` accepts a parameter element); the self-test list is self-contained; the LOC
    note is replaced by "no harness code"; the size estimate is 13 h for 20 mutation ids; `docs/design.md` keeps
    `Provisional`.
  - P3 applied: corrected clamp line references (`:475-477`, `:302-304`), the `ValidatePenalty` lines (`:235-236`), the
    0008/0012 credit for the three new predicates, the base `0065cfdc` as the must-fail reference, the "0002e v2 layout"
    name, and the rephrased non-integer-check mutation.
- **r1 (2026-12-24, contract lane).** First activation of the Provisional stub: self-contained scope sections A-E,
  R-COUNTS/R-SELFTEST in the 0007a shape, a behavior must-fail, a test-quality table with mutation ids, the 0002c
  evidence layout. Superseded in part by r2 as listed above.
