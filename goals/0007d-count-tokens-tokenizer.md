# 0007d - Count tokens, tokenizer, and Chat SSE field rule

Status: Ready (2026-12-24, contract lane).

**Prerequisites, stated as they are today.**

- **0007a merged** (PR #21, `2846d556`, "feat: Goal 0007a canonical IR, wire selection and Anthropic<->Chat
  translation"). It provides everything this goal builds on: `AnthropicMessagesRequestDecoder` /
  `AnthropicMessagesAdapter` (`src/Ghcp/Features/AnthropicMessagesProtocol/`), `CopilotChatRequestEncoder` and
  `CopilotChatAdapter` (`src/Ghcp/Features/CopilotChatWire/`), `ModelResolver` with `ModelResolutionScope.Messages`,
  `Kernel/Conversation/RequestBufferLease`, the JS serializer (`Kernel/JsJson/JsJsonWriter`, `JsJsonTree`,
  `JsNumberText`), `Kernel/Sse/SseFrameReader` with `SseFieldRule`, `trx-counts`, `self-test --json`,
  `source-literal-guard`, `evidence-guard` and the CI steps this goal extends.
- **0007c is in review at `2f4eb468`, not merged.** 0007d needs four things from it and nothing else:
  1. the J.3 issue-path fix in `AnthropicMessagesRequestValidator.ValidateOptionalBoolean`
     (`.Fields.cs:387-393`) and the two `OpenAiChatRequestValidator` helpers, so a count-mode issue path is built
     from the caller's path and `source-literal-guard` rule `issue-path-root` reports 0 findings on the head;
  2. the J.5 no-early-return behavior in `AnthropicMessagesRequestValidator.ValidateInteger`
     (`.Fields.cs:130-195`), so the count-mode boundary oracle needs no second fix and `-9007199254740992` emits
     `too_small >=-9007199254740991` then `too_small >=0`;
  3. its 13-input boundary input set (section D there) as the shared *input list*; 0007d takes the input names only,
     never its fixtures, its suites or its thresholds;
  4. a green base for the branch. 0007d edits none of its suites, none of its allowlist entries and none of its
     constants.
  If 0007c is not merged when 0007d starts, 0007d waits; it does not re-implement J.3/J.5.
- **0007b is Ready and in implementation.** 0007d needs only one optional artifact,
  `tests/Ghcp.CodecTests/Fixtures/Corpus/count_tokens/claude-code/<case>.json`. **The absent-corpus clause is
  binding and cannot block activation:** if that directory does not exist when implementation starts, 0007d ships
  without it, the count oracle comes from section B's generated cases, the `MessagesCountTokens` threshold stays
  **30**, and the evidence records `0 recorded corpus inputs`. If the directory does exist, every `<case>.json`
  under it is added as one more oracle case through the same generator and the threshold is raised to
  30 + the case count. 0007d never edits `Fixtures/Corpus/corpus-manifest.json`, `CorpusTests` or `corpus-guard`.

Base is `main` `5bba917d` ("chore: add corpus capture workflow (#26)"); 0002e (`0065cfdc`), 0012 (`28eb2963`),
0008 (`a82f62aa`) and `c126f7fd` (macOS CI paused, PR #25) are merged. Worktree
`Q:/repos/ghcp-wt/g0007d`, branch `feat/0007d-count-tokens-tokenizer`, branched from `main`; no stacking.

This file replaces the Provisional stub of 2026-12-19 and copies the 0007a "Deferred contract text" sections F and G,
the Part B Done-when rows and the Part B "items not in the tables above" into self-contained text. Where the copy
could not be mechanical, the deviation is named in the change log with the decision taken. There are no open
operator questions.

## Why

Three things 0007a deferred, and one product gap they close.

1. `POST /v1/messages/count_tokens` answers the Anthropic 404 today (`messages-count-tokens-pending`,
   parity-matrix.md:198). Claude Code calls it before nearly every turn, so the route is a hard client requirement,
   and its counting formula is ghc-proxy's Chat-shaped formula, not a second Anthropic counting path.
2. Design decision D3 (`design.md:100`) is unresolved: `Microsoft.ML.Tokenizers` is chosen for `count_tokens`
   (`aot-and-dependencies.md:29`) but its NativeAOT cleanliness and binary-size cost are unverified, and the agreed
   fallback (an in-repo rank reader) has never been exercised.
3. ghc-proxy parses every Chat upstream stream with `fetch-event-stream`, while ghcp's Chat **passthrough** uses the
   SSE specification grammar (`SseFieldRule.Spec`). The same upstream bytes therefore frame differently on the
   passthrough and the translated path: a `[DONE]` marker behind U+00A0, a double space after `data:`, a bare
   `data` line, and data-less `retry`/`id` frames all diverge. The 0006 follow-up that 0007a records (the external
   note `briefs/follow-ups.md:4`) stays open until one rule covers both tiers.

## Starting point (`main` `5bba917d`, verified)

- **No count route.** `MessagesEndpoint.Map` maps `/v1/messages` only (`src/Ghcp/Features/Messages/MessagesEndpoint.cs:7`);
  no `count_tokens` handler exists and `src/Ghcp/Features/` has no `MessagesCountTokens/` folder, although
  `slice-map.md:111` lists it and `.harness/slice-dependencies.txt` has no row for it. No test class starts with
  `MessagesCountTokens`, `Tokenizer`, `ChatSseFieldRule` or `CountTokensRoute`.
- **Dialect is already right.** `ErrorDialect.ForPath` maps `/v1/messages/count_tokens` (and its trailing slash) to
  the Anthropic dialect (`src/Ghcp/Kernel/ErrorDialect/ErrorDialect.cs:11-16`), so the route's 404 and 400 bodies are
  the Anthropic envelope `{"type":"error","error":{…}}` through `AnthropicErrorEncoder`
  (`Fixtures/ErrorDialect/unknown-route-get-v1-messages.expected.json` pins that shape).
- **Ordinal generative path list.** `GhcpApplication.IsNonCanonicalGenerativePath` (`:198-218`) intercepts
  case variants of `/v1/messages`, `/chat/completions`, `/v1/chat/completions` and the Responses paths and answers the
  OpenAI 404; `count_tokens` is not in that list (`:203,207`), and `IsCanonicalGenerativeRawPath` (`:216-218`) does
  not name it either. ASP.NET matches routes case-insensitively, so a mapped count route would answer a
  `/V1/MESSAGES/COUNT_TOKENS` request until the list covers it. (0007a cites `:131-142`; the list moved.)
- **Validator has one mode.** `AnthropicMessagesRequestValidator.Context` is the constant
  `"anthropic.messages"` (`:13`) and becomes the error `param` (`:83`, `:108`); `max_tokens` is
  `required: true` (`AnthropicMessagesRequestValidator.Fields.cs:490`). No count mode exists, and nothing reads
  `service_tier` for a 400 at validator level: the 400 comes from `CopilotChatRequestEncoder.RequireExpressible`
  (`:200-202`), thrown as `ConversationTranslationException(ServiceTier)` and mapped by
  `AnthropicMessagesAdapter.MapTranslationFailure` (`:27`).
- **Chat encoder writes the two shaping keys itself.** `CopilotChatRequestEncoder.Encode` writes `stream_options`
  (`:84-86`) and `copilot_cache_control` (`:122`, `.Messages.cs:192`) through
  `CopilotChatRequestShaping.StreamOptionsKey`/`CacheControlKey` (`:10,13`). There is no token-count mode.
- **No tokenizer package.** `Directory.Packages.props` has none of `Microsoft.ML.Tokenizers*`; the ids already
  appear in the dependency table (`aot-and-dependencies.md:29`) and therefore in 0007a's generated
  `probes/aot-rows.json`, so `HarnessBaselineTests.AddedPackagesAreAllowedAndDocumented` needs an allowlist file but
  no aot-table row.
- **SSE rules split.** `SseFrameReader(rule = SseFieldRule.Spec)` defaults to Spec (`SseFrameReader.cs:32`); the
  passthrough reader is created with the default (`CopilotChatResponseShaper.cs:104`, 0007a cites `:58`), the
  translated decoder uses `FetchEventStream` (`CopilotChatSseDecoder.Stream.cs:33`), as do the Messages and Responses
  paths (`GenerativePipelineRunner.Streams.cs:250`, `.Responses.cs:22`). `CopilotChatFrameProjectionTests.StreamUsesSpecFieldRuleForChat`
  (`:179`, 0007a cites `:190`) pins Spec on Chat.
- **Capture is CI-only.** `TrxCounters.capture` requires `GITHUB_JOB=tier1` and a RID in
  `tier1Rids = [win-x64; linux-x64; osx-arm64]` (`TrxCounters.fs:488-492`) and runs each filter itself; a local
  `trx-counts --capture` cannot pass. `parseThresholds` already rejects a non-positive threshold and a duplicate
  `(project, class)` row (`:414-427`), and `classPattern` appends `*` to every threshold class except `CorpusTests`
  (`:449-452`).
- **CI today.** `ci.yml` jobs: `guards`, `tier1` (win-x64, linux-x64), `egress-deny`, `tier2` (linux-arm64,
  win-arm64, `continue-on-error: true`). `trx-counts --capture` steps exist for 0007a (`artifacts/counts`) and 0012
  (`artifacts/counts/0012`); the `filtered-counts-*` upload takes all of `artifacts/counts/`. `corpus-capture.yml`
  is `workflow_dispatch` only and is not a PR job.
- **Internals.** `[assembly: InternalsVisibleTo("Ghcp.CodecTests")]` (`src/Ghcp/AssemblyInfo.cs:3`) lets the codec
  tests observe an internal tokenizer counter.

## Scope

### A. `POST /v1/messages/count_tokens` (`MessagesCountTokens` slice)

- New slice folder `src/Ghcp/Features/MessagesCountTokens/` with `MessagesCountTokensEndpoint`,
  `MessagesCountTokensHandler` and the counting types named in section B. The endpoint maps
  `/v1/messages/count_tokens`; ASP.NET's route matching already tolerates the trailing slash, and the contract pins
  `/v1/messages/count_tokens/` as a passing case rather than adding a second route string.
- The handler: read the body through `Kernel/Conversation/RequestBufferLease` (`RequestBufferLease.ReadAsync`), run
  **the 0006 validator in count mode** (section A.1), resolve the model in the **Messages scope** with
  `ModelResolver.Resolve(requestedModel, ModelResolutionScope.Messages)` (`ModelResolver.cs:23-24`), decode the
  body with `AnthropicMessagesRequestDecoder.Decode`, build the token-count payload (section B), count (sections B and
  C) and write `{"input_tokens":N}` as `application/json;charset=utf-8` with status 200. **No upstream call**: no
  dispatcher, no bearer, no retry, no dispatch path, and the mock upstream records zero requests.
- Errors are the Anthropic envelope through `AnthropicErrorEncoder`: validation failures carry
  `param:"anthropic.messages.count_tokens"`; an unresolved model carries `param:"model"` and
  `The selected model could not be resolved.`; `service_tier` carries the translation 400 exactly as the translated
  Messages path does (same throw site, same mapped error).
- `/v1/messages/count_tokens` joins the ordinal generative path list: it is added to both the shape list
  (`GhcpApplication.cs:203,207`) and the canonical list (`:217`), so `/V1/MESSAGES/COUNT_TOKENS` and
  `/v1/messages/count_tokens//` answer 404 `{"type":"error","error":{"message":"Unknown endpoint. Check the request
  path.","type":"not_found_error"}}`, while the exact path and its single trailing slash reach the handler.
  `/messages/count_tokens` stays the OpenAI-dialect 404 (it is not an Anthropic path).
- Slice edges: `MessagesCountTokens -> AnthropicMessagesProtocol` (validator, decoder, error encoder),
  `-> CopilotChatWire` (token-count payload), `-> ModelResolution` (Messages-scope resolution). **No**
  `-> GenerativePipeline` edge: `RequestBufferLease` is `Kernel/Conversation/RequestBufferLease.cs:7`, not the
  runner's, and this route never enters the runner. `Any -> CopilotRequestHeaders` already covers reading
  `anthropic-beta`.

#### A.1 Count mode in the 0006 validator

- `AnthropicMessagesRequestValidator` gains one mode argument (`Normal`, `CountTokens`) threaded from
  `Validate`/`ValidateSchema` (`:37-41`) into the root walk; it changes exactly three things:
  1. `max_tokens` becomes optional (`Fields.cs:490` `required: false` in count mode). Every other rule is identical:
     `messages`, `system`, `top_k`, `thinking.budget_tokens`, `tools`, `tool_choice`, `output_config`,
     `output_format`, `service_tier` enum, media types, block shapes.
  2. the error `param` is `anthropic.messages.count_tokens` in count mode (`:83`, `:108`).
  3. nothing else. A count-mode request that is invalid in Messages mode with `max_tokens` present is invalid there
     too, with the same issue list and order.
- `acceptToolReference` keeps its existing meaning and default (`false`): a `tool_reference` block is rejected in
  count mode as it is today, which the oracle pins.
- A `format`/`output_config` on a count request is **counted, not rejected**: no `messages-responses-pending`-style
  400 exists on this route, and no wire selection happens, so a `/responses`-capable model counts normally.

### B. Counting over `ConversationRequest`

- The count payload is **the Chat request encoder in token-count mode**: `CopilotChatRequestEncoder` gains a mode
  that suppresses exactly the three shaping writes of `stream_options` (`:84-86`) and `copilot_cache_control`
  (`:122`, `.Messages.cs:192`) and writes nothing else differently; the default mode is byte-identical to today.
  There is no second Anthropic counting path and no separate payload builder.
- The counter walks the **encoded Chat body** (a `JsJsonTree` over the token-count bytes) plus the model, and applies
  the pinned formula:
  - encoding: the resolved catalog model's `capabilities.tokenizer`, `o200k_base` when absent or unknown (section C);
  - `init` = 10 for model id `gpt-3.5-turbo` or `gpt-4`, otherwise 7; the id is the resolved id written into the
    payload (the only model id in it);
  - per message: 3, plus the tokens of every string value anywhere in that message object (including `role`,
    `tool_call_id` and string content), plus 1 when `name` is present, plus per tool call `init` + enc(JS
    `JSON.stringify` of the call) + 12, plus per content part: a data-URL image is 1000, an image part with
    `detail:"low"` is 85, any other image part is enc(url) + 85, a text part is its string value above;
  - priming: +3;
  - tools: per tool `init` + enc(`name:description` with one trailing `.` removed) + parameter rules (properties +3;
    each property +3 + enc(`key:type:desc`); each `enum` value −3 then +3 + enc(value); any other key enc(`k:v`) where
    a non-string `v` is JS-stringified), and +12 once for the tools list;
  - input vs output: non-assistant messages add to input, assistant messages add to output;
  - built-in tools are split off before counting: `browser_toolset_20260801` → 7550 and
    `computer_toolset_20260801` → 4590 calibrated (added **after** the multiplier); every other built-in adds
    enc(JS `JSON.stringify` of it);
  - overhead: when function tools are present **and not** (`anthropic-beta` starts with `claude-code` and some tool
    name starts with `mcp__`), add by family of `requestedModel`: claude 346, gpt 346, grok 480, other 0;
  - total: `Math.round((input + output) * factor) + calibratedBuiltins`, factor claude 1.15, grok 1.03, gpt 1.10,
    other 1, `Math.round` = half away from zero (JavaScript), never banker's rounding.
- **Family and model scopes.** The family for the factor and the overhead is computed from `requestedModel` — the
  model id after the dash/dot rewrite and **before** family mapping — so a family id and its mapped id can differ.
  The encoding, the catalog membership check and `init` use the Messages-scope **resolved** model.
- **Every `JSON.stringify` input of the formula goes through the JS serializer** (`Kernel/JsJson`): the tool-call
  object, an uncalibrated built-in tool, a non-string parameter value, and the `k:v` pair text. `JsonSerializer`,
  `ToString`/`Format` and hand-built JSON are forbidden at those four sites, because `1E-07` vs `1e-7`, integer-like
  key hoisting and `2^53-1` rounding all change token ids and therefore the count.
- **Authority.** The pinned probe values in 0007a `p6-count` are the acceptance numbers: `gpt-4.1` "hello" 9;
  `gpt-4` (cl100k) 15; Claude system + enum tool 480; `claude-code` beta + one `mcp__` tool 77; the same body without
  the beta 475; image + text 1110; assistant turns 81; browser toolset 7559; `web_search` built-in 35; function +
  computer toolset 5057; grok without endpoints 8. Where this prose and a generated oracle disagree, the oracle
  (ghc-proxy at the pinned reference) wins and this file is corrected in the same PR; the prose is never adjusted to
  match an implementation.

### C. Tokenizer (D3)

- **First choice.** `Microsoft.ML.Tokenizers` with `Microsoft.ML.Tokenizers.Data.O200kBase` and
  `Microsoft.ML.Tokenizers.Data.Cl100kBase`, added centrally in `Directory.Packages.props` at the current nuget.org
  stable versions, lock files regenerated (`dotnet restore --force-evaluate`), and the three ids listed in
  `docs/evidence/0007d-count-tokens-tokenizer/allowed-packages.json` so
  `HarnessBaselineTests.AddedPackagesAreAllowedAndDocumented` passes. Encoders are selected by encoding name
  (`o200k_base`, `cl100k_base`); the contract pins the package ids, not the concrete type and method names, which are
  read from the resolved package.
- **The gate, and what happens if it fails.** The package route is accepted only when both hold on **every tier-1 RID
  the `ci.yml` matrix runs on the head** (win-x64 and linux-x64 while PR #25's pause holds; osx-arm64 too once that
  leg is restored — the pause is not a goal failure):
  1. `publish` and `test --aot` produce **zero IL2xxx/IL3xxx warnings**, with no added `NoWarn`, `SuppressMessage`,
     `TrimmerRootAssembly`, `DynamicDependency`, `UnconditionalSuppressMessage` or descriptor file anywhere in the
     diff;
  2. token ids equal `gpt-tokenizer` **exactly** (element for element, no tolerance) for o200k and cl100k on the
     generated oracle of section E.
  If either fails, the implementation switches to the in-repo **`TiktokenRanks`** reader over embedded rank files
  (data, LOC-exempt) **in the same PR**, generated from the same oracle pins; the `Tokenizer` suite and every
  threshold stay as written; the three package rows are deleted from `aot-and-dependencies.md` and 0007a's
  `probes/aot-rows.json` is regenerated with the existing `parse-aot-rows.ts` (no code change, `oracle-regen --check`
  green); `allowed-packages.json` then lists nothing. **The goal is not blocked and no Done-when row changes**; the
  evidence records which route shipped and why.
- **Lazy load.** One process-wide instance, created on the first count, never at startup. An internal counter
  (`LoadCount`, `Backend`) observable to `Ghcp.CodecTests` proves construction loads nothing and the first `Count`
  loads exactly once.
- **Encoding selection.** Catalog `capabilities.tokenizer` `o200k_base` → O200k, `cl100k_base` → Cl100k, anything
  else including absent → o200k **with the existing `tokenizer` effect** (`parity-matrix.md:222`, delta id
  `tokenizer`, already in `DeltaIds.All`) and the requested/used encoding recorded on the count result. The effect has
  no client-visible carrier on this route, so it is asserted on the slice's outcome object, and the parity-matrix row
  is not edited.
- **Binary size.** `publish --rid <rid>` on the base `5bba917d` and on the head, per matrix RID; the executable
  length before/after goes into `docs/evidence/0007d-count-tokens-tokenizer/binary-size.json`
  (`[{rid, base, head, baseCommit, headCommit}]`), and the outcome sentence plus the deltas go into the
  `aot-and-dependencies.md` tokenizer row (its prose cell only, so the package-id column and `aot-rows.json` stay
  byte-identical).

### D. Chat SSE field rule

- ghc-proxy parses every Chat upstream stream with `fetch-event-stream` (`copilot-client.ts:30,263-265`). `CopilotChat`
  switches to `SseFieldRule.FetchEventStream` for **both** the passthrough (`CopilotChatResponseShaper.cs:104`) and the
  translated path (`CopilotChatSseDecoder.Stream.cs:33`, already Fetch): the rule is a property of the wire, not of the
  tier. `SseFrameReader`'s `Spec` branch and its default parameter stay (client-side test readers use them; removing
  them would edit 0006/0007a code for no product reason).
- `CopilotChatFrameProjectionTests.StreamUsesSpecFieldRuleForChat` is **updated, never deleted**: its body moves to
  the new `ChatSseFieldRuleTests` class under the renamed `PassthroughUsesFetchEventStreamRule`, the input stays the
  same, and the assertion changes from "first frame only, `unprojectable`" to the generated ghc-proxy output for the
  same bytes. The other cases of `CopilotChatFrameProjectionTests` are untouched.
- Eight pinned cases, each on the passthrough and where applicable on the translated path, with oracles generated from
  ghc-proxy (section E):
  1. `data:  {"…"}` (a whole whitespace run after the colon) projects as one JSON payload;
  2. `data:\u00A0[DONE]` is the done marker (the NBSP is part of the stripped run), not a JSON parse failure;
  3. a bare `data` line is ignored;
  4. a leading-space ` data:` line is ignored (unchanged across both rules);
  5. `data: [DONE] ` with a trailing space is **not** the done marker: unprojectable on the passthrough, an error
     event on the translated path;
  6. a data-less `retry: 5` frame dispatches under Fetch and is dropped by both tiers (0006 r1 P3-1);
  7. a data-less `id: 7` frame behaves the same;
  8. the moved passthrough pin under the Fetch rule.
- Each case asserts the passthrough bytes and, for cases 2, 5, 6 and 7, the translated tier's events in the same
  case, so the class has exactly the eight cases this table counts.

### E. Evidence tooling (0012 precedent; no harness migration)

- No harness migration and no `evidence-clauses` requirement: `CaseResults.fs`, `EvidenceClauses.fs`,
  `OracleRegen.fs` and `SourceLiteralGuard.fs` keep their logic. The only F# edits are one new proof entry in
  `TrxCounters.proofs` (section E.1) and the one smoke case of section F.
- `ci.yml` gains one `trx-counts --capture` step for this goal writing `artifacts/counts/0007d`, after the 0012 step,
  with `GHCP_CI_CODE_COMMIT` set like its neighbours. Nothing else in CI changes; the `filtered-counts-*` upload
  already takes `artifacts/counts/`.
- This goal's probes live under `docs/evidence/0007d-count-tokens-tokenizer/probes/` (TypeScript, run by Bun, each
  with a manifest, following 0007a's `probes/`): `generate-count-oracle.ts` (drives ghc-proxy's
  `handleCountTokensCore`/`getTokenCount` against the pinned reference checkout with a stubbed catalog that carries
  `capabilities.tokenizer` values, writes `Fixtures/CountTokens/**` oracles and the manifest),
  `generate-tokenizer-oracle.ts` (`gpt-tokenizer` ids per encoding and string), `generate-sse-oracle.ts` (the eight
  field-rule cases through `fetch-event-stream` + the Chat client shaper), `parse-count-thresholds.ts`,
  `parse-mutation-plan.ts`, and `check-generators.ts` (TypeScript compiler API import-closure check). The C# tests own
  a private `EvidenceRoot` constant for this directory, as `OracleProvenanceTests.ProbeRoot` does for 0012; they never
  read 0007a's `TranslationOracleFiles` constants and never write outside this goal's evidence tree.
- Layout of the new fixtures, all under `tests/Ghcp.CodecTests/Fixtures/CountTokens/`:
  - `<case>.in.json`, `<case>.oracle.json` (`{"input_tokens":N}`), `<case>.meta.json` (model, catalog entry with
    `capabilities.tokenizer`, `anthropic-beta`, expected effects, source lines);
  - `boundary/<field>-<input>.{in,oracle,error,meta}.json` (39 cells);
  - `tokenizer/<encoding>.oracle.json` (`[{text, ids:[…]}]`);
  - `sse/<case>.upstream.sse`, `<case>.oracle.sse`, `<case>.meta.json`;
  - `manifest.json` with a sha256 per file and the pinned ghc-proxy commit, re-verified by
    `CountTokensProvenanceTests`.

#### E.1 One new self-test case

`TrxCounters.proofs` gains **one** entry, `trx-counts.threshold-shape`, with two non-vacuous plants: a thresholds file
that repeats a `(project, class)` row, and one with `threshold: 0`. Each must make the local run exit 1 without
writing its output file. The gap is real — a duplicate row silently lets a later row win in `thresholdProjects`
(`TrxCounters.fs:484`) and would weaken this goal's nine-row gate — and it is the only plant this goal can add without
harness work owned by 0002f/0002g. No `SelfTestTrx.fs` change is needed: `SelfTest.fs:683` already folds
`TrxCounters.proofs` into the case list.

### F. Smoke case

`smoke` gains one case, `count_tokens fixed body`, run on every tier-1 RID the matrix runs: start the published `ghcp`
against the mock, `POST /v1/messages/count_tokens` with one fixed body for a catalog model without
`capabilities.tokenizer`, and assert status 200 and `input_tokens` equal to the oracle number — the same number on
every RID, because the tokenizer is deterministic. The case name is added to this goal's evidence
`smoke-expected.json`, and `CountTokensSmokeExpectedTests` parses `artifacts/smoke.json` (or `GHCP_SMOKE_RESULTS`) with
STJ and requires the case at `status: pass`; it does not read 0007a's `smoke-expected.json`.

## Done when

**Shared clauses.** Every item below uses these clauses.

> **Counts (R-COUNTS).** Counts come from TRX, never from console text.
> - One new `ci.yml` tier-1 step, after the 0012 step:
>   `dotnet fsi build.fsx trx-counts --capture --trx artifacts/counts/0007d --thresholds docs/evidence/0007d-count-tokens-tokenizer/count-thresholds.json`.
>   The directory is per goal because `--capture` deletes and rewrites `<dir>/<project>/<rid>/`; the
>   `filtered-counts-*` upload takes all of `artifacts/counts/`.
> - `--capture` runs every threshold filter itself with `/*/*/<class>*/*` and fails on: a missing TRX; a missing
>   `Counters` element; a non-integer attribute; `@failed` > 0; `ResultSummary/@outcome` not `Completed`;
>   `@executed` != `@passed`; `@passed` below the threshold; a filter that matches no test (TUnit exit code 8 or
>   `@total` = 0); an executed test class outside the requested filter. It also requires `GITHUB_JOB=tier1` and a
>   tier-1 RID, so capture runs only in CI. It writes `<class>.trx` and `ci-run.json` per project and RID.
> - The step must exit 0 on **every tier-1 RID the `ci.yml` matrix runs on the head**: win-x64 and linux-x64 while
>   the macOS pause of PR #25 holds, and osx-arm64 once that leg is restored. There is no cross-RID `--out` receipt
>   and no three-RID walk.
> - Local iteration for one class reads `TestRun/ResultSummary/Counters/@passed` from the TRX written by
>   `dotnet test tests/<Project>/<Project>.csproj -c Release -- --treenode-filter "/*/*/<Class>*/*" --report-trx
>   --report-trx-filename <Class>.trx --results-directory artifacts/counts/0007d/local`, parsed with `XDocument`
>   (namespace `http://microsoft.com/schemas/VisualStudio/TeamTest/2010`); the console is never parsed.
> - **Thresholds are contract literals.** `probes/parse-count-thresholds.ts` parses this file's R-COUNTS table with
>   mdast (`mdast-util-from-markdown` + `mdast-util-gfm` + `micromark-extension-gfm`) and writes
>   `probes/count-thresholds.oracle.json` as `[{class, project, threshold}]`, listed in its manifest.
>   It selects the one table under "Done when" whose header row is `Class | Project | Threshold | Composition`, fails
>   unless exactly one matches, and fails on an empty table.
>   `CountTokensThresholdsTests` (CodecTests, STJ, its own `EvidenceRoot`) asserts that the committed
>   `docs/evidence/0007d-count-tokens-tokenizer/count-thresholds.json` — the file the CI step reads — equals that
>   oracle entry for entry. A lowered threshold is a mutation row.

> **Self-test results (R-SELFTEST).** `dotnet fsi build.fsx self-test --json <path>` writes the canonical 0002d
> `{schema:1, cases:[{name, passed, …}]}`.
> - Each named case is checked by parsing that JSON with STJ: the case exists and `passed = true`.
> - `self-test --filter <case>` that matches zero cases exits 1 (proved by `cli.zero-match-filter`).
> - Console text is never parsed.

> **Behavior must-fail.** Against 0007c's head `2f4eb468`, as commands:
> - `dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -c Release -- --treenode-filter "/*/*/MessagesCountTokens*/*"`
>   exits 8 (0 tests) there and passes at least 30 cases on 0007d's head, so the capture step cannot pass on that
>   tree.
> - `dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -c Release -- --treenode-filter "/*/*/ChatSseFieldRule*/*"`
>   exits 8 there; the same holds for `/*/*/Tokenizer*/*` and `/*/*/ValidatorBoundaryCountTokens*/*`.
> - `dotnet test tests/Ghcp.HostTests/Ghcp.HostTests.csproj -c Release -- --treenode-filter "/*/*/CountTokensRoute*/*"`
>   exits 8 there and passes at least 8 cases on the head.
> - `dotnet fsi build.fsx self-test --filter trx-counts.threshold-shape --json artifacts/selftest.base.json` exits 1
>   there (zero matching cases) and 0 on the head.
> - The 404 behind the first command is a fact about that tree, not a test there: no `count_tokens` route is mapped,
>   so ASP.NET's fallback answers 404 in the Anthropic envelope (`ErrorDialect.cs:11-16`), and the recorded
>   delta is `messages-count-tokens-pending` (`parity-matrix.md:198`). The head replaces both with the
>   `CountTokensRoute` cases that assert 200 and the two 404s; there is no predecessor test to flip, which is why the
>   command form is the zero-match filter.

1. **Gate and CI.**
   - `dotnet fsi build.fsx gate --json` exits 0 and every check in its JSON has `status` `pass`; `guards` includes
     `source-literal-guard`, and `loc-guard`, `naming-guard`, `slice-deps-guard`, `platform-guard`,
     `deprecated-field-guard` and `evidence-guard` all pass. Hand-written files stay <= 1,000 lines and
     `.harness/loc-ratchet.txt` gains no path.
   - `source-literal-guard`'s head artifact (`artifacts/source-literal-guard.json`, read as JSON) reports
     `issue-path-root` `Matches` 0 and `Allowed` 0 (0007c's state), `number-format` unchanged from 0007c's head,
     `unbound` 0, `empty-scope` 0 and generator diagnostics 0; this goal adds no finding and no allowlist entry.
   - Zero IL2xxx/IL3xxx warnings; `dependency-guard --binaries` passes on every published RID; the three added
     packages appear in `allowed-packages.json` (or none, on the fallback route) and in the dependency table.
   - Every job `ci.yml` defines on the final head is `conclusion` `success`: `guards`, `tier1` win-x64 and linux-x64
     (`gate --group build`, `scan-host`, `publish`, `dependency-guard --binaries`, `gate --group tests --no-publish`,
     the 0007a/0012/0007d capture steps, the two `self-test --filter` steps, `bench micro --job dry`, smoke) and
     `egress-deny`. `tier2` runs with `continue-on-error: true` and is not a pass condition. osx-arm64 joins the
     clause if that leg is back on `main` at merge time. The run is read with `gh run view <id> --json jobs,conclusion`
     and recorded; egress violations 0.
2. **R-SELFTEST cases at `pass`** (the self-contained literal list for `selftest-expected.json`):
   - the one new case `trx-counts.threshold-shape` (section E.1);
   - the existing cases this goal's pass conditions consume: `trx-counts.provenance`, `trx-counts.incomplete`,
     `trx-counts.zero-match`, `trx-counts.class-scope`, `cli.zero-match-filter`, `source-literal-guard.clean`.
3. **Filtered counts (R-COUNTS; each at least)** — the table `probes/parse-count-thresholds.ts` parses:

   | Class | Project | Threshold | Composition |
   |---|---|---|---|
   | `MessagesCountTokens` | `Ghcp.CodecTests` | 30 | the 11 pinned probe values plus at least 19 named cases: system blocks, `tool_result` arrays, `search_result`, `document`, `tool_reference` rejected, message `name`, cl100k model, unknown-encoding fallback, `service_tier` 400, format counted, unknown model 400, family id on the family default, dash id, assistant turns as output, `messages: []` 400 details, enum and non-string parameter values, tool without description, multiple tool calls, image data URL, `detail: low` image, `/responses`-capable model counted |
   | `Tokenizer` | `Ghcp.CodecTests` | 6 | o200k ids, cl100k ids, encoding selection, unknown-encoding fallback effect, lazy load, non-BMP and UTF-8-boundary strings tokenized as the oracle |
   | `ChatSseFieldRule` | `Ghcp.CodecTests` | 8 | the eight cases of section D |
   | `ValidatorBoundaryCountTokens` | `Ghcp.CodecTests` | 39 | 13 inputs x 3 fields (`max_tokens` optional, `top_k`, `thinking.budget_tokens`) in count mode |
   | `CountTokensProvenance` | `Ghcp.CodecTests` | 3 | fixture manifest, tokenizer-oracle manifest, probes manifest |
   | `CountTokensThresholds` | `Ghcp.CodecTests` | 1 | thresholds equal the parsed contract |
   | `CountTokensMutationPlan` | `Ghcp.CodecTests` | 1 | every planned mutation has an id and a disposition |
   | `CountTokensSmokeExpected` | `Ghcp.CodecTests` | 1 | the smoke case at `pass` |
   | `CountTokensRoute` | `Ghcp.HostTests` | 8 | 200 with the oracle number, trailing slash, `/V1/MESSAGES/COUNT_TOKENS` 404, `/v1/messages/count_tokens//` 404, `GET` 404, `/messages/count_tokens` OpenAI 404, zero upstream requests, `service_tier` 400, unknown model 400, validation 400 with the count `param` |

   **AOT parity.** The token counter lives in `src/Ghcp`, so the CodecTests `@total` and `@passed` in the JIT TRX
   equal those of the TRX the AOT executable writes under `test --aot`, on every tier-1 RID the matrix runs, and the
   counts are equal because the tokenizer is deterministic and platform-independent. Every suite above is
   CodecTests except `CountTokensRoute`.
4. **Behavior checks behind the counts.**
   - The count suites assert `input_tokens` against the committed ghc-proxy oracle for every case, including the 11
     pinned probe values, and that the token-count payload carries no `stream_options` and no
     `copilot_cache_control` while carrying the marker-stripped messages, the tools and the generation fields.
   - The count-mode boundary suite asserts `param:"anthropic.messages.count_tokens"`, the issue count and order
     against a zod oracle generated in count mode, and that `max_tokens` absent is accepted while `max_tokens: null`
     and the unsafe-integer set behave as Messages mode does.
   - The five `JSON.stringify` sites are exercised by a case whose count changes under .NET number formatting
     (`1E-07` versus `1e-7`, `2^53-1`, integer-like keys) and by a case with a non-string parameter value.
   - `TokenizerTests` asserts the token ids element for element, that construction loads nothing, that the first
     count loads once, that an unknown encoding selects o200k and records the `tokenizer` effect, and that a string
     holding a surrogate pair or a multi-byte character split across the encoder's buffer yields the oracle ids (a
     broken UTF-8 slice would change them).
   - `ChatSseFieldRuleTests` asserts the generated oracle bytes/events for the eight cases on both tiers, including
     `unprojectable` on the passthrough and one error event on the translated path for `data: [DONE] `.
   - `CountTokensRouteTests` asserts the exact 404 body
     `{"type":"error","error":{"message":"Unknown endpoint. Check the request path.","type":"not_found_error"}}` and
     that the mock upstream received zero requests.
   - `CountTokensProvenanceTests` walks `Fixtures/CountTokens/` and asserts every file is claimed by exactly one
     `manifest.json` entry with a matching sha256, that each probe manifest lists its inputs (this goal file and the
     evidence file) and its outputs, that `check-generators.ts` shows every probe's import closure reaching the pinned
     ghc-proxy checkout or `gpt-tokenizer`, and that `binary-size.json` has one entry per matrix RID with 40-hex
     commits and `head > base`.
5. **Test quality (binding).** One mutation id per right-hand-column entry below, each `caught`.

   | Area | Proof tests (inputs) | Mutation each must catch |
   |---|---|---|
   | Route and count mode (A) | `CountTokensRoute` 404/400/200 cases; `ValidatorBoundaryCountTokens` absent-`max_tokens` cell | `max_tokens` required again in count mode; count mode reports `param:"anthropic.messages"`; `count_tokens` removed from the ordinal generative path list |
   | Count formula (B) | the probe values; factor/overhead/family cases; tool and parameter cases; payload-shape cases | factor by resolved instead of requested model; overhead added with `claude-code` + `mcp__`; `Math.round` replaced by banker's rounding; priming dropped; builtin calibrated before rounding; parameter value stringified with .NET format; one `JSON.stringify` input re-serialized with `JsonSerializer`; token-count payload keeps `copilot_cache_control` |
   | Tokenizer (C) | token-id equality for both encodings; encoding selection; lazy load; fallback effect | wrong encoding selected; eager load; unknown encoding falls back without the `tokenizer` effect |
   | Chat SSE rule (D) | the eight pinned edges on both tiers | `Spec` rule kept on the Chat passthrough |
   | Harness clauses | threshold literals; mutation plan; threshold shape | a threshold lowered in `count-thresholds.json`; the plan parser emits no ids; the duplicate/non-positive threshold check removed in `TrxCounters.parseThresholds` |
   | Oracle provenance | fixture manifests; tokenizer oracle; SSE oracle | one token id edited by hand in the committed oracle; a count fixture not named in the manifest |

   **How the table is judged.** This goal's `probes/parse-mutation-plan.ts` parses this table and the evidence
   mutation table with mdast + GFM and writes `probes/mutation-plan.json` as `[{area, entry, id, result}]`.
   `CountTokensMutationPlanTests` (STJ, own `EvidenceRoot`) asserts every entry has an id and every `result` is
   `caught`; `not run` is allowed only with a stated reason and fails above 10% of the table. There are 20 mutation
   ids across the 6 rows.
6. **Evidence (0002e v2 layout).** `docs/evidence/0007d-count-tokens-tokenizer.md` plus its directory;
   `evidence-guard` passes over it. No `evidence-clauses` receipt is used by this goal, and 0007a's and 0007c's
   evidence trees are not edited.
   - Mutations, one id per test-quality mutation: `<id>.json`
     (`{schema:2, commit, command, mutation:{path,line,old,new}, restored:{path,line}}`) and
     `<id>.{red,green}.{trx,json}` logs; recorded only on committed SHAs that are ancestors of `HEAD`
     (`git merge-base --is-ancestor`, exit code only), one mutation per run, the mutated line restored before the
     green run. The `Mutation` cell carries the exact `<path>:<line>` code span; the `Test` cell is the TRX class and
     display name, or `harness:<case>` for a self-test case. Mutate the copy production executes
     (`CopilotChatRequestEncoder`'s mode branch, the counter's own members, `CopilotChatResponseShaper`'s reader
     construction, `TrxCounters.parseThresholds`).
   - Judging artifacts: `gate.json`, `selftest.json`, `selftest-expected.json`,
     `count-thresholds.json`, the `filtered-counts-*` contents under `artifacts/counts/0007d/<project>/<rid>/`,
     `smoke-expected.json`, `binary-size.json`, `mutations/`, and `probes/` with its manifests and extracted JSON.
   - Design edits of this PR (below) are committed before the evidence-only commits.
   - **Merge.** Squash title `feat: Goal 0007d count tokens, tokenizer and Chat SSE field rule (#N)`; `Done` becomes
     the first word of `Status:` and of the `docs/design.md` goal-table cell for 0007d;
     `0007d-count-tokens-tokenizer` is appended to `.harness/evidence-frozen.txt`.
7. **Constraints that must hold.** `/v1/messages` behavior, every 0005/0006/0008/0012 suite, every existing smoke
   case and every existing fixture byte stay green except the one relocated-and-updated Chat SSE pin; no second
   counting path; the Chat request encoder's default mode stays byte-identical; no new guard, no new slice beyond
   `MessagesCountTokens`, and no edits to 0007a's or 0007c's evidence, constants, suites or allowlist entries.
8. **Failure control.**
   - Stop and report before code if 0007c is not merged, if the count-mode formula's oracle cannot be generated (no
     reachable pinned ghc-proxy checkout or no `gpt-tokenizer`), or if a pinned probe value cannot be reproduced by
     the port without changing product code owned by another goal. There is no "loosen the assertion" escape hatch.
   - Tokenizer: the package-versus-rank-reader switch of section C is a **recorded decision, never a blocked goal**,
     and it changes no threshold.
   - macOS leg: the pass conditions name the tier-1 RIDs the matrix runs. A restore after merge is Goal 0024's
     concern, not a failure of this goal.
   - Rows are never thinned to fit the window. If the goal overruns, stop and report what is done and what is left.
9. **Size.** About 11.5 h for one agent run:
   - route, handler, slice wiring, ordinal list, `CountTokensRouteTests` (>= 8) 2.0 h;
   - count-mode validator, 39 boundary cells, fixtures and provenance 1.75 h;
   - counter, token-count encoder mode, >= 30 oracle cases, oracle generator and manifest 2.5 h;
   - tokenizer (package or rank reader), lazy load, selection and fallback, 6 tests, AOT and size measurement 1.5 h;
   - Chat SSE rule switch, `ChatSseFieldRuleTests` (8) and the relocated pin 0.75 h;
   - probes (thresholds, mutation plan, generator closure), three evidence tests, one self-test case 0.75 h;
   - 20 mutation ids 1.5 h;
   - design edits, smoke case, `ci.yml` step, evidence assembly, `evidence-guard` and a green gate 0.75 h.

## Out of scope

- 0007c's vocabulary matrix, issue-path work and boundary suites; 0007d consumes their merged state and edits none of
  them.
- 0007b's corpus capture, `corpus-guard`, the redactor and the corpus manifest.
- Any harness migration: 0002f/0002g own parser migrations, analyzer-host work, `evidence-clauses` requirements and
  any `--goal` parameter for the evidence commands. This goal adds no ratchet row.
- 0009's Messages <-> Responses translations and 0010's Responses <-> Chat bridge; `modelRewrites` and D5 (0011);
  queue and retries (0012); `RequestActivity` (0016); every Responses resource route (0008).
- Any change to the `tokenizer` delta row, to the `Spec` branch of `SseFrameReader`, or to a client-facing SSE
  encoder.
- Editing `docs/design.md`'s goal-table cell in the activation commit.

## Design-doc edits this goal makes (same PR)

- **aot-and-dependencies.md, the tokenizer row (`:29`).** The outcome (package kept, or rank reader), the measured
  binary-size delta per matrix RID, and the effect name. Only the prose cells change: the package-id cell is edited
  only if the fallback route ships (then those rows are deleted and 0007a's `probes/aot-rows.json` is regenerated),
  so `oracle-regen --check` stays green.
- **design.md, decision D3 (`:100`).** Resolved, naming which backend shipped and pointing at the row and the size
  deltas. The 0007d goal-table cell stays `Provisional (no Done-when yet)` in the activation commit so the lifecycle
  check sees a non-`Done` file and a non-`Done` cell; the implementation PR sets it to `Done` at merge, together with
  `Status:`.
- **parity-matrix.md.** The `POST /v1/messages/count_tokens` row (`:16`) drops `(pending)` and reads `0007d`; the
  `messages-count-tokens-pending` delta row (`:198`) is deleted. No bench file exists yet, so no
  `known-deltas.json` edit is due; `DeltaIds` never carried the id, so no test changes.
- **canonical-ir.md, section 6 (Stream pipeline).** The sentence "Chat passthrough keeps its existing `Spec` framing
  until 0007d adds cross-tier field-rule parity" is replaced: both Chat tiers parse the upstream stream with
  `SseFieldRule.FetchEventStream`, the rule is a property of the wire, and the eight pinned edges are named. (0007a's
  deferred text says "section 5"; the sentence lives in section 6.)
- **slice-map.md and `.harness/slice-dependencies.txt`.** `MessagesCountTokens` with edges
  `-> AnthropicMessagesProtocol`, `-> CopilotChatWire`, `-> ModelResolution`, and the note that the pooled request
  buffer is `Kernel/Conversation/RequestBufferLease`, which is not a slice edge.

## Change log

- **r1 (2026-12-24, contract lane).** First activation: replaces the Provisional stub with self-contained scope
  sections A-F, R-COUNTS, R-SELFTEST and a behavior must-fail in the 0007c shape, a 20-id test-quality table and the
  0002c/0002e evidence layout. Deviations from the 0007a "Deferred contract text", each decided here:
  1. **404 envelope.** The deferred text pinned `{"error":{…}}`; `/v1/messages/count_tokens` is an Anthropic path
     (`ErrorDialect.cs:11-16`), so both 404s are `{"type":"error","error":{…}}`, as the existing
     `unknown-route-get-v1-messages.expected.json` fixture shows. The Anthropic envelope is pinned.
  2. **Citations re-anchored at `5bba917d`.** The ordinal list is `GhcpApplication.cs:198-218` (not `:131-142`); the
     passthrough reader is `CopilotChatResponseShaper.cs:104` (not `:58`); the pin is
     `CopilotChatFrameProjectionTests.cs:179` (not `:190`).
  3. **Design-doc section.** The Chat passthrough SSE sentence is canonical-ir.md **section 6**, not section 5 as the
     deferred text says.
  4. **Probe values.** `p6-count` names 11 distinct numbers, not "13 probe values"; the threshold of 30 is met with
     at least 19 further named cases.
  5. **`init` scope.** The deferred text does not say whether `init` uses the requested or resolved id; the contract
     uses the resolved id written into the count payload, the only id in it.
  6. **Slice edge.** The request lease is `Kernel/Conversation/RequestBufferLease`, so there is no
     `-> GenerativePipeline` edge; the deferred text's conditional resolves to "no".
  7. **AOT gate scope.** "All three RIDs" becomes every tier-1 RID the matrix runs, so PR #25's macOS pause cannot
     block the goal.
  8. **Fallback observability.** The `tokenizer` effect has no client-visible carrier on this route; it is recorded on
     the count result and asserted by `TokenizerTests`, and the parity-matrix delta row is unchanged.
  9. **Self-test.** One new case (`trx-counts.threshold-shape`) instead of a Part-B plant list: every other candidate
     plant is either already covered (class-prefix matching is proven by `trx-counts.below-threshold`, whose
     `Sample` threshold matches the `SampleTests` class) or harness work owned by 0002f/0002g.
  10. **Evidence.** No `evidence-clauses` requirement (0012 precedent); this goal's own CI capture step, its own
      probes root and its own evidence tests carry the proof.
