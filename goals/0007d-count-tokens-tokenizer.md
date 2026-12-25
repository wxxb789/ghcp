# 0007d - Count tokens, tokenizer, and Chat SSE field rule

Status: Done (2026-12-24, implementation lane; the committed oracles under
`tests/Ghcp.CodecTests/Fixtures/MessagesCountTokens/` are the authority for every count number, and
`docs/evidence/0007d-count-tokens-tokenizer.md` records which prose probe values they reproduce).

**Prerequisites, stated as they are today.**

- **0007a merged** (PR #21, `2846d556`, "feat: Goal 0007a canonical IR, wire selection and Anthropic<->Chat
  translation"). It provides everything this goal builds on: `AnthropicMessagesRequestDecoder` /
  `AnthropicMessagesAdapter` (`src/Ghcp/Features/AnthropicMessagesProtocol/`), `CopilotChatRequestEncoder` and
  `CopilotChatAdapter` (`src/Ghcp/Features/CopilotChatWire/`), `ModelResolver` with `ModelResolutionScope.Messages`,
  `Kernel/Conversation/RequestBufferLease`, the JS serializer (`Kernel/JsJson/JsJsonWriter`, `JsJsonTree`,
  `JsNumberText`), `Kernel/Sse/SseFrameReader` with `SseFieldRule`, `trx-counts`, `self-test --json`,
  `source-literal-guard`, `evidence-guard` and the CI steps this goal extends.
- **0007c's implementation is not merged.** What exists is its reviewed contract at `2f4eb468` ("docs: fix goal 0007c
  contract after review r1") — a documentation-only commit on top of `0065cfdc` that is **not an ancestor of `main`**
  and contains no implementation; `git merge-base --is-ancestor 2f4eb468 HEAD` exits 1 on this branch. 0007d needs
  three things from 0007c and nothing else:
  1. the 13-input boundary input set of its section D as a shared *input list*: 0007d copies the input names into its
     own fixtures, and the copy is text-to-text today, so it depends on no commit in the tree;
  2. its `ValidatorBoundaryMessages` / `ValidatorBoundaryChat` / `ValidatorBoundaryResponses` suites merged on `main`,
     so this goal's count-mode class keeps a distinct prefix instead of colliding with them. 0007d edits none of its
     suites, none of its allowlist entries and none of its constants;
  3. a green base. 0007c's J.5 no-early-return behavior is already on `main`
     (`AnthropicMessagesRequestValidator.Fields.cs:183-190` continues after the unsafe `too_small` for positive and
     nonnegative fields), which is the behavior the count-mode boundary oracle pins. 0007c's J.3 issue-path work
     (`AnthropicMessagesRequestValidator.Fields.cs:387-393` still roots the `stream` path at `[property]`) is not a
     dependency: this goal adds no `[name]` site — the count-mode error `param` is a constant, not an interpolation —
     so `source-literal-guard` rule `issue-path-root` is unchanged by this goal with or without that fix.
  **Dispatch rule:** 0007d is dispatched once 0007c's implementation PR has merged on `main`; until then 0007d waits
  and never re-implements J.3 or J.5. No pass condition below names 0007c's head or any other commit that is not an
  ancestor of `main`: every base-side condition uses this PR's merge-base. The wait is **sequencing, not a technical
  dependency**: the only real overlap is that both goals edit `AnthropicMessagesRequestValidator`, and no pass
  condition of this file needs 0007c, an unmerged goal or macOS.
- **0007b is Ready and in implementation.** 0007d needs only one optional artifact,
  `tests/Ghcp.CodecTests/Fixtures/Corpus/count_tokens/claude-code/<case>.json`. **The absent-corpus clause is
  binding and cannot block activation:** if that directory does not exist when implementation starts, 0007d ships
  without it, the count oracle comes from section B's generated cases, the `MessagesCountTokensTests` threshold stays
  **42**, and the evidence records `0 recorded corpus inputs`. If the directory does exist, every `<case>.json`
  under it is added as one more oracle case through the same generator and the threshold is raised to
  42 + the case count in the R-COUNTS table cell and in the committed `count-thresholds.json` alike, so
  `CountTokensThresholdsTests` stays green. A corpus-derived case also states the `anthropic-beta` header and the
  catalog row it is run with (0007b records bodies only). 0007d never edits
  `Fixtures/Corpus/corpus-manifest.json`, `CorpusTests` or `corpus-guard`.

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

**Pinned reference.** ghc-proxy at `ee0b3d56` (`src/lib/tokenizer.ts`, `src/routes/messages/count-tokens-handler.ts`,
`src/lib/error-dialect.ts`) and `gpt-tokenizer@3.4.0` (`bun.lock:632` at that commit; a local checkout's
`node_modules` holds 4.1.2 and is not the oracle).

## Starting point (`main` `5bba917d`, verified)

- **No count route.** `MessagesEndpoint.Map` maps `/v1/messages` only (`src/Ghcp/Features/Messages/MessagesEndpoint.cs:7-9`);
  no `count_tokens` handler exists and `src/Ghcp/Features/` has no `MessagesCountTokens/` folder, although
  `slice-map.md:111` lists it and `.harness/slice-dependencies.txt` has no row for it. No test class starts with
  `MessagesCountTokens`, `TokenizerTests`, `ChatSseFieldRuleTests` or `CountTokensRouteTests`.
- **Router dialects are already decided by path.** `ErrorDialect.ForPath` strips one trailing slash and returns
  `Anthropic` only for the exact `/v1/messages` and `/v1/messages/count_tokens` (`ErrorDialect.cs:11-16`), case
  sensitively; `ErrorDialectTests.cs:49` pins `/V1/MESSAGES` → OpenAi. The fixtures show both envelopes:
  `unknown-route-get-v1-messages.expected.json` is the Anthropic one for a `GET` on the exact path,
  `unknown-route-v1-nope.expected.json` the OpenAI one `{"error":{"message":"Unknown endpoint. Check the request
  path.","type":"not_found_error"}}`. `MessagesTerminalProofTests.NonOrdinalMessagesPathsReturnOpenAi404` (`:38-53`)
  asserts `/V1/MESSAGES` and `/v1/messages//` have no top-level `type`.
- **Ordinal generative path list.** `GhcpApplication.IsNonCanonicalGenerativePath` (`:198-218`) intercepts
  case variants of `/v1/messages`, `/chat/completions`, `/v1/chat/completions` and the Responses paths and answers the
  OpenAI 404; `count_tokens` is not in that list (`:203,207`), and `IsCanonicalGenerativeRawPath` (`:216-218`) does
  not name it either. ASP.NET matches routes case-insensitively, so a mapped count route would answer a
  `/V1/MESSAGES/COUNT_TOKENS` request until the list covers it. (0007a cites `:131-142`; the list moved.)
- **Guard exists and is unused here.** `IRequestGuard.AcquireAsync(ErrorDialectKind, CancellationToken)`
  (`Kernel/InboundGuard/IRequestGuard.cs:5-8`) with `RequestGuardChain` (`Features/RequestGuard/RequestGuardChain.cs:6`)
  registered at `Hosting/GhcpApplication.cs:170`; `ModelsListHandler` (`:12-14`) shows the optional-injection pattern
  for a non-runner handler; the runner's order is syntax parse, then `AcquireAsync`, then schema validation
  (`GenerativePipelineRunner.cs:137-155`). 0012 already lists `count_tokens` among the guarded routes
  (`goals/0012-upstream-queue-recovery.md:219`) and hands it to this goal (`:436`).
- **Validator has one mode.** `AnthropicMessagesRequestValidator.Context` is the constant
  `"anthropic.messages"` (`:13`) and becomes the error `param` (`:83`, `:108`); `max_tokens` is
  `required: true` (`AnthropicMessagesRequestValidator.Fields.cs:490`). ghc-proxy's count schema is the Messages base
  plus `max_tokens: z.number().int().nonnegative().optional()` with `param:"anthropic.messages.count_tokens"`
  (`ingest/validation/anthropic-messages.ts:323-335`). Nothing reads `service_tier` for a 400 at validator level: the
  400 comes from `CopilotChatRequestEncoder.RequireExpressible` (`:200-202`), thrown as
  `ConversationTranslationException(ServiceTier)` and mapped by `AnthropicMessagesAdapter.MapTranslationFailure`
  (`:27-33`).
- **Chat encoder writes the two shaping keys itself.** `CopilotChatRequestEncoder.Encode` writes `stream_options`
  (`:84-86`) and `copilot_cache_control` for messages and the last tool (`:122`, `.Messages.cs:192`) through
  `CopilotChatRequestShaping.StreamOptionsKey`/`CacheControlKey` (`:10,13`). There is no token-count mode.
  `RequireExpressible` (`:193-230`) rejects `OutputFormat`, `ServiceTier`, any `BuiltinTool` and any
  `ToolAdditionPart` with a definition; the decoder turns an Anthropic tool with a non-`custom` `type` into
  `ConversationToolDeclaration.BuiltinTool` (`AnthropicMessagesRequestDecoder.cs:265-268`).
- **The catalog has no `tokenizer` field.** `CopilotModelCapabilities` (`Features/ModelCatalog/CopilotModelCapabilities.cs:5-12`)
  declares `supports` and `limits` only, and `CopilotModelsJsonContext` is source-generated, so
  `capabilities.tokenizer` is dropped today. `ModelResolutionResult.Model` is the `CopilotModel`
  (`ModelResolutionResult.cs:23`), so the count slice names the catalog types.
- **No tokenizer package.** `Directory.Packages.props` has none of `Microsoft.ML.Tokenizers*`; the ids already
  appear in the dependency table (`aot-and-dependencies.md:29`) and therefore in 0007a's generated
  `probes/aot-rows.json`. `HarnessBaselineTests.AddedPackagesAreAllowedAndDocumented` reads that file only for
  packages the PR *adds* (`:40-62`).
- **SSE rules split.** `SseFrameReader(rule = SseFieldRule.Spec)` defaults to Spec (`SseFrameReader.cs:32`); the
  passthrough reader is created with the default (`CopilotChatResponseShaper.cs:104`, 0007a cites `:58`), the
  translated decoder uses `FetchEventStream` (`CopilotChatSseDecoder.Stream.cs:33`), as do the Messages and Responses
  paths (`GenerativePipelineRunner.Streams.cs:250`, `.Responses.cs:22`). `CopilotChatFrameProjectionTests.StreamUsesSpecFieldRuleForChat`
  (`:179`, 0007a cites `:190`) pins Spec on Chat.
- **Capture is CI-only.** `TrxCounters.capture` requires `GITHUB_JOB=tier1` and a RID in
  `tier1Rids = [win-x64; linux-x64; osx-arm64]` (`TrxCounters.fs:28,492`) and runs each filter itself; a local
  `trx-counts --capture` cannot pass. `parseThresholds` rejects a non-positive threshold and a duplicate
  `(project, class)` row *before* the output-existence and ancestor checks (`:414-427`, `:589`, `:616`), and
  `classPattern` appends `*` to every threshold class except `CorpusTests` (`:449-452`).
- **`TrxCounters.fs` has no room.** 797 newlines (798 lines by `Repo.lineCount`), `LocGuard.RatchetThreshold = 800`
  (`LocGuard.fs:15`), and `HarnessBaselineTests.RatchetAddsNoPath` (`:11`) forbids a new ratchet row, so a two-plant
  case cannot live in `TrxCounters.proofs`. `SelfTestTrx.fs` (152 lines) is folded into the same case list at
  `SelfTest.fs:682` and compiles after `TrxCounters.fs`, so it can call the public `TrxCounters.run root dir
  thresholds out` (`TrxCounters.fs:659`) directly.
- **Mutation targets are filtered.** `EvidenceResults.mutationPathAllowed` (`:60-67`) admits only paths under
  `src/`, `tools/`, `tests/`, `.harness/` and `bench/`; a row that mutates `docs/evidence/**` is `not run` by
  construction and is never planned here.
- **Fixture roots must mirror a slice.** `naming-guard` rule `R7.fixture-mirror` requires every
  `tests/<project>/Fixtures/<name>` to be a `src/Ghcp/{Features,Kernel}` folder name unless listed in
  `.harness/NamingGuard.fs:245-248`. A root named after this goal's own slice needs no guard edit.
- **CI today.** `ci.yml` jobs: `guards`, `tier1` (win-x64, linux-x64), `egress-deny`, `tier2` (linux-arm64,
  win-arm64, `continue-on-error: true`). `trx-counts --capture` steps exist for 0007a (`artifacts/counts`) and 0012
  (`artifacts/counts/0012`); the `filtered-counts-*` upload takes all of `artifacts/counts/`. Each tier-1 leg
  uploads `ghcp-<rid>` from `artifacts/publish/<rid>/ghcp*` with 7-day retention (`:181-186`), and `guards` uploads
  `artifacts/selftest.ci-run.json` (`:99`). `corpus-capture.yml` is `workflow_dispatch` only and is not a PR job.
- **Internals.** `[assembly: InternalsVisibleTo("Ghcp.CodecTests")]` (`src/Ghcp/AssemblyInfo.cs:3`) lets the codec
  tests observe an internal tokenizer counter.

## Scope

### A. `POST /v1/messages/count_tokens` (`MessagesCountTokens` slice)

- New slice folder `src/Ghcp/Features/MessagesCountTokens/` with `MessagesCountTokensEndpoint`,
  `MessagesCountTokensHandler` and the counting types named in section B. The endpoint maps
  `/v1/messages/count_tokens`; ASP.NET's route matching already tolerates the trailing slash, and the contract pins
  `/v1/messages/count_tokens/` as a passing case rather than adding a second route string.
- **Handler order, pinned.**
  1. read the body through `Kernel/Conversation/RequestBufferLease` (`RequestBufferLease.ReadAsync`);
  2. syntax phase: malformed JSON, an empty body, invalid UTF-8 or duplicate keys answer **400 `Bad Request`**
     before the guard, so they consume no slot and trigger no prompt (0012's rule, `GenerativePipelineRunner.cs:137-145`);
     the handler calls the validator's own `ParseSyntax` (`AnthropicMessagesRequestValidator.cs:43`) and hands the
     result to `ValidateSchema`, so the body is parsed once and both phases share one parser;
  3. `IRequestGuard? guard` injected as `ModelsListHandler` does (`:12-14`, registered at `GhcpApplication.cs:170`);
     `await guard.AcquireAsync(ErrorDialectKind.Anthropic, ct)`, so the rate limit (429 `rate_limit_error`
     `Rate limit exceeded`, no `Retry-After`) and the manual reject (403 `forbidden` `Request rejected`) answer the
     Anthropic envelope and a rate-limited request is never prompted; a schema-invalid body spends the slot first
     (0012:219);
  4. the 0006 validator in **count mode** (`ValidateSchema(body, contentType, parsed, acceptToolReference: false,
     mode)`; section A.1);
  5. decode with `AnthropicMessagesRequestDecoder.Decode` into `ConversationRequest`;
  6. **translation precheck before resolution:** `InlineToolDefinition` and `ServiceTier` throw the same 400 the
     translated Messages path throws (same sites, `AnthropicMessagesAdapter.MapTranslationFailure`), because
     ghc-proxy's `toTokenCountPayload` runs inside `withTranslationErrors` *before* `resolveModelOrThrow`
     (`count-tokens-handler.ts:80-81`);
  7. `ModelResolver.Resolve(requestedModel, ModelResolutionScope.Messages)`; `Model == null` answers the 400
     `invalid_request_error` "The selected model could not be resolved." with `param:"model"` (ghc-proxy
     `error.ts:142-148`; this route requires a catalog row, unlike the lenient `/v1/messages` dispatch);
  8. strip and encode (section B), count (sections B and C), write `{"input_tokens":N}` with status 200 and the same
     JSON content type the other JSON handlers set (`context.Response.ContentType = "application/json"`, as
     `CopilotChatResponseShaper.cs:30`); the route case asserts the body bytes and that the media type starts with
     `application/json`, not an unprobed charset. **No upstream call**: no dispatcher, no bearer, no retry, and the
     mock upstream records zero requests.
- Errors are the Anthropic envelope through `AnthropicErrorEncoder`; validation failures carry
  `param:"anthropic.messages.count_tokens"`.
- **404s, as ghc-proxy decides them by normalized path.** `/v1/messages/count_tokens` joins the ordinal generative
  path list — both the shape list (`GhcpApplication.cs:203,207`) and the canonical list (`:217`) — so
  `/V1/MESSAGES/COUNT_TOKENS` answers the **OpenAI** envelope
  `{"error":{"message":"Unknown endpoint. Check the request path.","type":"not_found_error"}}`. The double-slash
  `/v1/messages/count_tokens//` needs no list entry: `ErrorDialect.ForPath` strips one slash and the remainder is not
  a Messages path, so the fallback also answers the **OpenAI** envelope; `ErrorDialect` is not edited. The Anthropic
  envelope is kept only for the exact path reached by a wrong method: `GET /v1/messages/count_tokens` answers 404
  `{"type":"error","error":{…}}` today and after this goal. `/messages/count_tokens` stays the OpenAI-dialect 404.
  These three 404s are asserted inline in `CountTokensRouteTests`, the way
  `MessagesTerminalProofTests.NonOrdinalMessagesPathsReturnOpenAi404` asserts its own paths; no `ErrorDialect`
  fixture row is added, so 0006's table stays as it is.
- Slice edges: `MessagesCountTokens -> AnthropicMessagesProtocol` (validator, decoder, error encoder),
  `-> CopilotChatWire` (token-count payload), `-> ModelCatalog` (the `capabilities.tokenizer` field the handler
  reads through `ModelResolutionResult.Model`), `-> ModelResolution` (Messages-scope resolution). **No**
  `-> GenerativePipeline` edge (`RequestBufferLease` is `Kernel/Conversation/RequestBufferLease.cs:7`) and **no**
  `-> RequestGuard` edge (`IRequestGuard` is a `Kernel/InboundGuard` type; the chain is reached through DI at
  `GhcpApplication.cs:170`). `Any -> CopilotRequestHeaders` already covers reading `anthropic-beta`.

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
- A `format`/`output_config` on a count request is **accepted and contributes nothing**: ghc-proxy never maps
  `output_config.format` into the counted Chat payload, so the case asserts a `200` whose number equals the same body
  without `output_config` and matches the generated oracle. No `messages-responses-pending`-style 400 exists on this
  route and no wire selection happens, so a `/responses`-capable model counts normally.

### B. Counting over `ConversationRequest`

- **Types, named once (naming-guard clean).** `MessagesCountTokensEndpoint` and `MessagesCountTokensHandler` in the
  slice, `TokenCounter` (walks the encoded body and returns a `TokenCountResult` carrying input, output, calibrated
  built-ins, encoding, family and effects), `TokenCountFamily` with `TokenCountFamilyTable` (the dash/dot rewrite and
  the `inferModelFamily` port), `TokenizerBackend` (the constructible encoder exposing `LoadCount`/`Backend`, with
  `TiktokenRanks` as the fallback reader), and `CopilotChatEncoderMode` in `CopilotChatWire`. All are new names, so
  `R2.duplicate-type` has nothing to report, and every test class is `<Subject>Tests` (R7).
- **The handler strips before it encodes.** Mirroring `count-tokens-handler.ts:54-77`, the handler splits
  `request.Tools` into function tools and `BuiltinTool`s (by `WireTag.Decode()` membership in the calibrated table)
  and builds the counted request as `request with { Tools = functionTools, OutputFormat = null }`. Therefore
  `RequireExpressible` needs no count-mode branch: on the stripped request it throws only for `ServiceTier` and
  `InlineToolDefinition`, which is exactly the precedence step 6 of section A needs, and `OutputFormat`/`BuiltinTool`
  can no longer reach it. The handler therefore makes `RequireExpressible` internal and calls it on the stripped
  request **before** resolution; `Encode` keeps calling it in both modes (idempotent, one implementation). A `format`
  reaches the encoder as `null` and contributes nothing.
- **The count payload is the Chat request encoder in token-count mode.** `CopilotChatRequestEncoder` gains a mode
  (`CopilotChatEncoderMode.Normal | CountTokens`) whose only difference is that it suppresses the shaper's transport
  writes: no `stream_options` (`:84-86`) and no `copilot_cache_control` on messages or tools (`:122`,
  `.Messages.cs:192`) — the same fields ghc-proxy's `stripTransportFields` removes (`plan-builder.ts:287-296`). The
  default mode stays byte-identical. Every generation field (`model`, `messages`, `max_completion_tokens`, `stop`,
  `stream`, `temperature`, `top_p`, `top_k`, `user`, `tools`, `tool_choice`, `reasoning_effort`,
  `thinking_budget`) is written exactly as today; the counter reads only `messages` and `tools`.
- The counter walks the **encoded Chat body** (a `JsJsonTree` over the token-count bytes) and applies
  `src/lib/tokenizer.ts` at `ee0b3d56` exactly:
  - encoding: the resolved catalog model's `capabilities.tokenizer`, `o200k_base` when absent or unknown (section C);
  - constants (`:30-48`): 3 tokens per message, 1 for a `name`, 3 for reply priming, per-parameter 3 for the
    properties object and 3 for each property key, −3 once for an enum-bearing parameter, 3 per enum item, 12 at the
    end of the tools list, and `functionInitOverhead` 10 when the resolved id is `gpt-3.5-turbo` or `gpt-4` (else 7),
    taken from the resolved id written into the payload (the only model id in it);
  - per message (`:92-116`): 3, plus the tokens of each **top-level** entry's string value (nested strings enter only
    through a content part or a tool call), plus 1 when a `name` key exists, plus per tool call
    `functionInitOverhead` + enc(JS `JSON.stringify` of the call), plus 12 once at the end of that message's tool
    calls, plus per content part: a `data:` image is 1000 (85 when `detail:"low"`), any other image part is
    enc(url) + 85 whatever its `detail`, and a text part is its string;
  - input/output split (`:303-328`): non-assistant messages are one partition, assistant messages the other, each
    primed with +3 **only when it is non-empty** (`:121-131`), so a request with assistant turns is primed twice and
    a request with none is primed once;
  - tools (`:266-298`): per tool `functionInitOverhead` + enc(`name:description` with one trailing `.` removed) +
    parameters, and +12 once for the list. Parameters (`:235-264`): if `properties` is present and non-empty, +3 then
    per property +3 + the property rules; every other key of the parameters object adds enc(`key:value`) where a
    non-string value is JS-stringified. Property rules (`:172-230`): +3 for an object property, and for a
    non-object/non-null value only those 3; `type` defaults to `'string'`; the description has one trailing `.`
    removed; an enum subtracts 3 **once** and then adds per item 3 + enc(`String(item)`); the encoded line is
    `${key}:${type}:${description}`; every other key of the property adds enc(`key:value`) with a non-string value
    JS-stringified;
  - built-ins (`count-tokens-handler.ts:54-77,83-85`): `browser_toolset_20260801` 7550 and
    `computer_toolset_20260801` 4590 are summed calibrated and added **after** the multiplier; every other built-in
    is collected into one array whose JS `JSON.stringify` is encoded **once** and added to input;
  - overhead (`:87-100`): when at least one function tool is present and not (`anthropic-beta` starts with
    `claude-code` and some function tool name starts with `mcp__`), add by family of `requestedModel`: claude 346,
    gpt 346, grok 480, other 0;
  - total (`:102-107`): `Math.round((input + output) * factor) + calibrated`, factor claude 1.15, grok 1.03,
    gpt 1.10, other 1, computed in **double** arithmetic with JavaScript `Math.round` (ties away from zero, not
    banker's). The arithmetic is double, not decimal: `50 * 1.15` is `57.49999999999999` and rounds to 57 where a
    decimal factor rounds to 58. The tie case is a body whose raw `input + output` is exactly 15 under the gpt
    factor — `15 * 1.10` is exactly `16.5`, so `Math.round` gives 17 and banker's rounding gives 16.
- **Family.** The family for the factor and the overhead is computed from `requestedModel` after the dash/dot
  rewrite and **before** family mapping, by `TokenCountFamilyTable`, which ports `inferModelFamily`
  (`core/capi/profile.ts:43-54`): `claude*`, `gpt*`/`o1*`/`o3*`/`o4*` → gpt, `grok*`, else other. The encoding, the
  catalog membership check and the constants use the Messages-scope **resolved** model.
- **Every JS coercion site of the formula goes through `Kernel/JsJson`** — four `JSON.stringify` sites and two
  string coercions, because `1E-07` vs `1e-7`, integer-like key hoisting and `2^53-1` rounding all change token ids:
  1. the tool-call object (`tokenizer.ts:59`) — `JsJsonWriter.Stringify` over the payload's raw slice;
  2. a non-string extra property value (`:223`) — same;
  3. a non-`properties` value of the parameters object (`:258`) — same;
  4. the uncalibrated built-in array (`count-tokens-handler.ts:85`) — same over the decoded `BuiltinTool.Raw` slices,
     which are re-serialized, not copied as bytes;
  5. an enum item (`tokenizer.ts:201`) — `String(item)`: numbers through `JsNumberText.Format`, objects as
     `[object Object]`, arrays as the comma join;
  6. `${paramType}` (`:211`) — a non-string `type` is a JS array join, so `["string","null"]` becomes
     `string,null`.
  `JsonSerializer`, `ToString()` and `CultureInfo` formatting are forbidden at all six.
- **Authority.** The pinned probe values in 0007a `p6-count` are the acceptance numbers, corrected here to the
  numbers `probes/generate-count-oracle.ts` produces from ghc-proxy at the pinned reference: `gpt-4.1` "hello" 9;
  `gpt-4` (cl100k) 19 on the corrected body; Claude system + enum tool 478; `claude-code` beta + one `mcp__` tool 59;
  the same body without the beta 457; image + text 1163; assistant turns 26; browser toolset 7559; `web_search`
  built-in 35; function + computer toolset 5038; grok without endpoints 8. Seven numbers moved because the recorded
  0007a bodies could not be reproduced byte for byte and the generated oracle is authoritative; the other four are
  unchanged. Where this prose and a generated oracle disagree, the oracle (ghc-proxy at the pinned reference) wins
  and this file is corrected in the same PR; the prose is never adjusted to match an implementation.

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
  2. token ids equal `gpt-tokenizer@3.4.0` **exactly** (element for element, no tolerance) for o200k and cl100k on the
     generated oracle of section E, including the `<|endoftext|>`-style string, whose oracle entry is generated with
     the `disallowedSpecial` option named in the special-token bullet below.
  If either fails, the implementation switches to the in-repo **`TiktokenRanks`** reader over embedded rank files
  (data, LOC-exempt) **in the same PR**, generated from the same oracle pins; the `TokenizerTests` suite and every
  threshold stay as written; `allowed-packages.json` then lists nothing, no package is added, and
  `AddedPackagesAreAllowedAndDocumented` returns before it reads any table. On that route the only edit is the
  **prose cell** of the `aot-and-dependencies.md` tokenizer row: the id cell and therefore 0007a's frozen
  `probes/aot-rows.json`, `parse-aot-rows.manifest.json` and `regenerate.json` are left byte-identical, and no
  frozen 0007a file is touched. **The goal is not blocked and no Done-when row changes**; the evidence records which
  route shipped and why.
- **Lazy load, proven without test-order coupling.** `TokenizerBackend` is a constructible type with an internal
  `LoadCount`/`Backend` counter (`InternalsVisibleTo` for `Ghcp.CodecTests`); production holds one `static readonly`
  instance created on first use, and `TokenizerTests` builds its **own** instance. Then "construction loads nothing,
  the first `Count` loads once" is a property of that instance and cannot race a parallel `MessagesCountTokensTests`
  load.
- **Encoding selection and the `tokenizer` effect.** Catalog `capabilities.tokenizer` `o200k_base` → O200k,
  `cl100k_base` → Cl100k. `p50k_base`, `p50k_edit` and `r50k_base` — the three encodings ghc-proxy bundles and ghcp
  does not (`parity-matrix.md:222`) — count with o200k **and record the existing `tokenizer` effect** (delta id
  `tokenizer`, already in `DeltaIds.All`); their numbers therefore differ from ghc-proxy by construction, so that
  case asserts ghcp's own number with `{"deltas":[{"id":"tokenizer"}]}` in its `meta.json`. An absent or unknown
  encoding selects o200k **without** any effect, because ghc-proxy maps both to `o200k_base` (`tokenizer.ts:142-159`)
  and the numbers then agree. The requested and used encoding are recorded on the count result; the effect has no
  client-visible carrier, so it is asserted there and the parity-matrix row is not edited.
- **Special tokens are a recorded delta, not a crash, and both sides are told how to encode them.**
  `gpt-tokenizer`'s `encode` throws on text holding `<|endoftext|>`-style markers by default (ghc-proxy's count route
  therefore fails), so `generate-tokenizer-oracle.ts` calls it for that one string as
  `encode(text, { disallowedSpecial: new Set() })`, which tokenizes the marker as ordinary text, and the probe
  manifest records that call verbatim. On the C# side the tokenizer must be constructed **without registered
  special tokens**. The default factories do not do that: `TiktokenTokenizer.CreateForEncoding`/`CreateForModel`
  register the encoding's own specials (O200kBase `<|endoftext|>` 199999 and `<|endofprompt|>` 200018, Cl100kBase
  `<|endoftext|>` 100257, the three FIM tokens and `<|endofprompt|>`), so `<|endoftext|>` comes back as one id there
  and gate condition 2 fails. The package route therefore constructs the tokenizer explicitly, with no special map:
  `TiktokenTokenizer.Create(<package vocab stream>, new RegexPreTokenizer(<encoding regex>, null), null,
  specialTokens: null)`, which matches no special token and yields the ordinary-text ids the oracle records. The
  rank reader has no special-token concept at all and agrees by construction. Gate condition 2 covers the string
  **with that option**, so a package construction that registers specials fails the gate and ships the rank reader,
  which is the escalation path section C already defines; whichever route ships, the evidence records its
  construction. ghcp answers a number: one counter-level case pins it against that oracle entry with
  `{"deltas":[{"id":"count-tokens-special-tokens"}]}`, and the parity-matrix gains that one-row delta in this PR
  (section "Design-doc edits").
- **U+FEFF is matched, not declared.** `gpt-tokenizer@3.4.0` keys its rank map by decoded strings, so every rank
  whose bytes begin `EF BB BF` — nine in o200k, eight in cl100k — is unreachable there and the reference splits a
  BOM into byte-level ranks instead of the merged token. The backend therefore neutralizes exactly those rank
  payloads at load, in one pass over the rank stream it already decompresses, which leaves every other rank and
  every id untouched while making the reference's ids reachable. Gate condition 2 then covers BOM-leading text
  (the section E oracle carries 13 BOM shapes per encoding, `"\uFEFFusing System;"` included) and **no**
  `count-tokens-bom` delta row exists.
- **Binary size, from CI artifacts, as a merge-evidence item.** NativeAOT cannot cross-publish linux-x64 from the
  Windows agent host, so the numbers come from the `ghcp-<rid>` artifacts (`ci.yml:181-186`), downloaded with
  `gh run download <run> -n ghcp-<rid>`: the last green `main` run at this PR's merge-base (base), and `head` is the
  tier-1 run of the **measured code commit**: the last commit of this PR that changes any path outside `docs/**`,
  `goals/**` and `.harness/evidence-frozen.txt`. `headCommit` must be an ancestor of the final head
  (`git merge-base --is-ancestor <headCommit> HEAD`, exit code only), and
  `git diff --quiet <headCommit> HEAD -- . ':(exclude)docs/**' ':(exclude)goals/**' ':(exclude).harness/evidence-frozen.txt'`
  must exit 0, so the measured binary is the final head's binary. The executable length of each
  `artifacts/publish/<rid>/ghcp*` goes into `docs/evidence/0007d-count-tokens-tokenizer/binary-size.json` as
  `[{rid, base, head, baseCommit, baseRunId, headCommit, headRunId}]`, and the outcome sentence plus the deltas go
  into the `aot-and-dependencies.md` tokenizer row (its prose cell only). **No test asserts this file:** the
  `ghcp-<rid>` upload has no `if:` (`ci.yml:181-186`) and therefore runs only after every earlier tier-1 step
  succeeded, so the artifact of a run cannot be described by a file that run already had to read — the assertion
  would be circular by construction. It is judged at merge (item 6) by one command, `probes/check-binary-size.ts`
  (pass is exit code 0, section E), and the row's prose sentence must quote the same numbers. If the base run's
  artifacts have expired (7-day retention), dispatch `ci.yml` with `workflow_dispatch` on a throwaway branch pinned
  at the merge-base and use that run.

### D. Chat SSE field rule

- ghc-proxy parses every Chat upstream stream with `fetch-event-stream` (`copilot-client.ts:30,263-265`). `CopilotChat`
  switches to `SseFieldRule.FetchEventStream` for **both** the passthrough (`CopilotChatResponseShaper.cs:104`) and the
  translated path (`CopilotChatSseDecoder.Stream.cs:33`, already Fetch): the rule is a property of the wire, not of the
  tier. `SseFrameReader`'s `Spec` branch and its default parameter stay (client-side test readers use them; removing
  them would edit 0006/0007a code for no product reason).
- `CopilotChatFrameProjectionTests.StreamUsesSpecFieldRuleForChat` is **updated, never deleted**: its body moves to
  the new `ChatSseFieldRuleTests` class under the renamed `PassthroughUsesFetchEventStreamRule`, its original input
  (`data:\u00A0[DONE]`) stays unchanged, and the assertion changes from "first frame only, `unprojectable`" to the
  generated ghc-proxy output for the same bytes. That relocated test **is case 2** of the table below — one test, one
  case, no duplicate. The other cases of `CopilotChatFrameProjectionTests` are untouched.
- Eight pinned cases, each on the passthrough and where applicable on the translated path, with oracles generated
  from ghc-proxy (section E). The translated-path expectations come from ghc-proxy's own
  `AnthropicStreamTranslator` (`adapters/anthropic-messages-adapter.ts:330-332`, `createStreamSerializer`) fed by the
  same Chat chunks, so the generator names both ends:
  1. `data:  {"…"}` (a whole whitespace run after the colon) projects as one JSON payload;
  2. `data:\u00A0[DONE]` is the done marker (the NBSP is part of the stripped run), not a JSON parse failure;
  3. a bare `data` line is ignored;
  4. a leading-space ` data:` line is ignored (unchanged across both rules);
  5. `data: [DONE] ` with a trailing space is **not** the done marker: unprojectable on the passthrough, an error
     event on the translated path;
  6. a data-less `retry: 5` frame dispatches under Fetch and is dropped by both tiers (0006 r1 P3-1);
  7. a data-less `id: 7` frame behaves the same;
  8. `data:\t{"id":"x","choices":[{"index":0,"delta":{"content":"a"}}]}`: `FetchEventStream` strips the tab and the
     passthrough emits `data: {…}` (the ghc-proxy oracle). Under `Spec` the reader keeps the tab, the projection
     accepts JSON-leading whitespace (`Utf8JsonReader`) and leaves the frame unchanged, and the passthrough re-emits
     `data: \t{…}`. Only the Fetch bytes are asserted; `Spec` has no ghc-proxy oracle.
- Each case asserts the passthrough bytes and, for cases 2, 5, 6 and 7, the translated tier's events in the same
  case; case 8 asserts the passthrough only, because a tab-led data line is a passthrough-rule edge and the
  translated tier already frames the same divergence through case 1. The class therefore has exactly the eight
  cases this table counts, and "keep `Spec` on the Chat passthrough" flips cases 1, 2 and 8.

### E. Evidence tooling (0012 precedent; no harness migration)

- No harness migration and no `evidence-clauses` requirement: `CaseResults.fs`, `EvidenceClauses.fs`,
  `OracleRegen.fs` and `SourceLiteralGuard.fs` keep their logic. The only F# edits are one new case in
  `SelfTestTrx.fs` (section E.1) and the one smoke case of section F.
- `ci.yml` gains one `trx-counts --capture` step for this goal writing `artifacts/counts/0007d`, after the 0012 step,
  with `GHCP_CI_CODE_COMMIT` set like its neighbours. Nothing else in CI changes; the `filtered-counts-*` upload
  already takes `artifacts/counts/`.
- This goal's probes live under `docs/evidence/0007d-count-tokens-tokenizer/probes/` (TypeScript, run by Bun, each
  with a manifest, following 0007a's `probes/`): `generate-count-oracle.ts` (drives ghc-proxy's
  `handleCountTokensCore`/`getTokenCount` against the pinned reference checkout with a stubbed catalog that carries
  `capabilities.tokenizer` values, writes the count oracles and the manifest), `generate-tokenizer-oracle.ts`
  (`gpt-tokenizer@3.4.0` ids per encoding and string), `generate-sse-oracle.ts` (the eight field-rule cases through
  `fetch-event-stream` for the passthrough and `AnthropicStreamTranslator` for the translated tier, plus the Chat
  client shaper), `parse-count-thresholds.ts`, `parse-mutation-plan.ts`, `check-generators.ts` (TypeScript compiler
  API import-closure check) and `check-binary-size.ts` (the merge-time size checker of section C and item 6:
  `JSON.parse` of `binary-size.json`, the ancestor and path-diff commands, `gh run download` of both runs and the
  length compare; pass is exit code 0, its manifest lists this goal file, the evidence file and `binary-size.json`,
  and its only imports are `node:` builtins, so the generator-closure check covers the five oracle probes). The C#
  tests own a private `EvidenceRoot` constant for this directory, as `OracleProvenanceTests.ProbeRoot` does for
  0012; they never read 0007a's `TranslationOracleFiles` constants and never write outside this goal's evidence
  tree.
- Layout of the new fixtures, all under `tests/Ghcp.CodecTests/Fixtures/MessagesCountTokens/` (the root mirrors the
  slice folder, so `naming-guard` rule `R7.fixture-mirror` needs no `crossSliceFixtures` entry):
  - `<case>.in.json`, `<case>.oracle.json` (`{"input_tokens":N}`), `<case>.meta.json` (model, catalog entry with
    `capabilities.tokenizer`, `anthropic-beta`, expected effects and deltas, source lines);
  - `boundary/<field>-<input>.{in,oracle,error,meta}.json` (39 cells);
  - `tokenizer/<encoding>.oracle.json` (`[{text, ids:[…]}]`);
  - `sse/<case>.upstream.sse`, `<case>.oracle.sse`, `<case>.meta.json`;
  - `manifest.json` with a sha256 per file and the pinned ghc-proxy commit, re-verified by
    `CountTokensProvenanceTests`.

#### E.1 One new self-test case, in `SelfTestTrx.fs`

`SelfTestTrx.fs` gains **one** case, `trx-counts.threshold-shape`, with two plants (a thresholds file that repeats a
`(project, class)` row, and one with `threshold: 0`), each asserted at **two levels**:

1. **The predicate, directly.** `TrxCounters.parseThresholds` is a public function (`TrxCounters.fs:414`, signature
   `parseThresholds path (root: JsonElement)`), so the case parses its own plant with `JsonDocument` and calls
   `TrxCounters.parseThresholds path root`, asserting an `InvalidDataException` whose message **equals**, ordinally,
   `sprintf "%s: invalid or duplicate threshold for %s/%s" path project name` (`TrxCounters.fs:422`). Equality, not
   `String.Contains`: that member is banned in harness F# (`.harness/analyzers/ScrapeModel.fs:261-264`) and a waiver
   would be a new one. This is the level that kills the mutation: with the check removed the function returns rows
   and no exception is thrown.
2. **The entry point.** `TrxCounters.run root dir thresholds out` (`:659`) must exit 1 and write no output file for
   the same two plants. This part is **not** what the mutation breaks — with the check removed the run still exits 1,
   because `readCountOrigin` then throws `FileNotFoundException`, which the catch at `:649-654` turns into the same
   exit code and the same empty output — so the contract states it as the observable end-to-end shape, not as the
   kill. The diagnostic text and "never reaches the ancestor check" are **not** asserted: capturing stderr means
   `Console.SetError` inside a parallel case group (`SelfTest.fs:682` runs these concurrently), which would race
   other cases. `TrxCounters.run` reports through `eprintfn` (`:663`), and the harness's own `cli.blank-filter`
   case builds the whole case list in an isolated tree that requires an **empty stderr** for an unrelated
   filter, so level 2 cannot live in the shared list at all: the case asserts level 1 only, and the
   `trx-counts --capture` step owns the entry point's exit-1/no-output shape. The threshold parse precedes `requireAncestor` by construction (`:589`
   before `:616`), which the case documents rather than observes.

The case proves an existing check (`parseThresholds`, `:414-427`); it closes no gap, and its two plants are what
makes it non-vacuous. It lives in `SelfTestTrx.fs` (152 lines) rather than `TrxCounters.proofs` because
`TrxCounters.fs` is at 798 lines, `LocGuard.RatchetThreshold` is 800 and `HarnessBaselineTests.RatchetAddsNoPath`
forbids a ratchet row; `SelfTest.fs:682` already folds `SelfTestTrx.cases ()` into the case list, so no
`SelfTest.fs` edit is needed either.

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
>   oracle entry for entry, so a lowered threshold in the committed file fails that check; the harness check behind
>   it is what the test-quality table mutates. A row that targets `docs/evidence/**` is never planned, because
>   `EvidenceResults.mutationPathAllowed` rejects that root and the row could only be `not run`.

> **Self-test results (R-SELFTEST).** `dotnet fsi build.fsx self-test --json <path>` writes the canonical 0002d
> `{schema:1, cases:[{name, passed, …}]}`. The guards job records the SHA-256 of those exact bytes in
> `selftest.ci-run.json` with the code commit, workflow run and attempt (`ci.yml:99`, `CaseResults.fs:15`), and this
> goal's evidence copy carries that artifact.
> - Each named case is checked by parsing the digest-verified JSON with STJ: the case exists and `passed = true`.
>   `CountTokensSelfTestExpectedTests` hashes the bytes it reads and requires the result to equal the `sha256` of the
>   sibling `selftest.ci-run.json`, and requires that record to carry `job` `guards` and `suite` `self-test`; in CI
>   the pair is `artifacts/selftest.json` plus `artifacts/selftest.ci-run.json`, both downloaded by `ci.yml:159-162`,
>   and on the committed copy both files live in this goal's evidence directory. It compares the results with this
>   goal's own `selftest-expected.json` literal list and never reads 0007a's.
> - Only cases the **guards** run emits may be listed. `SelfTest.runGuards` passes `includeProductProcesses = false`
>   (`SelfTest.fs:758-759`, called from `Cli.fs:272`), and `SelfTestCli.cases` drops every product-process case in
>   that mode (`SelfTestCli.fs:339,345-346`), so `cli.zero-match-filter` and `cli.unfiltered-suite-exit-eight` never
>   appear in `artifacts/selftest.json` — 0007a's committed `selftest.json` holds `cli.blank-filter` and no
>   product-process name. The zero-match property is proved by the separate tier-1 step
>   (`ci.yml:175-176`, `self-test --filter cli.zero-match-filter`, exit code only), which item 1 already requires;
>   it is a **command**, never a list entry.
> - Console text is never parsed.

> **Behavior must-fail.** Against **this PR's merge-base with `main`** (`5bba917d` today; recompute with
> `git merge-base HEAD origin/main` before recording), as commands:
> - `dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -c Release -- --treenode-filter "/*/*/MessagesCountTokens*/*"`
>   exits 8 (0 tests) there and passes its R-COUNTS threshold on 0007d's head, so the capture step cannot pass on
>   that tree.
> - `dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -c Release -- --treenode-filter "/*/*/ChatSseFieldRule*/*"`
>   exits 8 there and passes at least 8 on the head; `/*/*/Tokenizer*/*`, `/*/*/CountTokens*/*` and
>   `/*/*/ValidatorBoundaryCountTokens*/*` behave the same way, reaching at least 6, 7 and 39 cases on the head.
> - `dotnet test tests/Ghcp.HostTests/Ghcp.HostTests.csproj -c Release -- --treenode-filter "/*/*/CountTokensRoute*/*"`
>   exits 8 there and passes its R-COUNTS threshold on the head.
> - `dotnet fsi build.fsx self-test --filter trx-counts.threshold-shape --json artifacts/selftest.base.json` exits 1
>   there (zero matching cases, the fully prefixed case name included) and 0 on the head.
> - `POST /v1/messages/count_tokens` answers 404 in the **Anthropic** envelope on the merge-base — no route is
>   mapped, so the fallback resolves the exact path to `ErrorDialectKind.Anthropic` (`ErrorDialect.cs:11-16`) — and
>   the head answers 200 with the oracle number. No test asserts it at the base, so the command form of that red is
>   the `CountTokensRoute*` exit-8 line above and the recorded delta `messages-count-tokens-pending`
>   (`parity-matrix.md:198`).

1. **Gate and CI.**
   - `dotnet fsi build.fsx gate --json` exits 0 and every check in its JSON has `status` `pass`; `guards` includes
     `source-literal-guard`, and `loc-guard`, `naming-guard`, `slice-deps-guard`, `platform-guard`,
     `deprecated-field-guard` and `evidence-guard` all pass. Hand-written files stay <= 1,000 lines and
     `.harness/loc-ratchet.txt` gains no path.
   - `source-literal-guard`'s head artifact (`artifacts/source-literal-guard.json`, read as JSON) reports
     `issue-path-root` and `number-format` counts no worse than this PR's merge-base (`Matches` and `Allowed` each
     at most the base value), `unbound` 0, `empty-scope` 0 and generator diagnostics 0; this goal adds no finding
     and no allowlist entry.
   - Zero IL2xxx/IL3xxx warnings; `dependency-guard --binaries` passes on every published RID; on the package route
     the three added packages appear in `allowed-packages.json` and in the dependency table, on the rank-reader
     route no package is added and `allowed-packages.json` lists nothing.
   - Every job `ci.yml` defines on the final head is `conclusion` `success`: `guards`, `tier1` win-x64 and linux-x64
     (`gate --group build`, `scan-host`, `publish`, `dependency-guard --binaries`, `gate --group tests --no-publish`,
     the 0007a/0012/0007d capture steps, the two `self-test --filter` steps, `bench micro --job dry`, smoke) and
     `egress-deny`. `tier2` runs with `continue-on-error: true` and is not a pass condition. osx-arm64 joins the
     clause if that leg is back on `main` at merge time. The run is read with `gh run view <id> --json jobs,conclusion`
     and recorded; egress violations 0.
2. **R-SELFTEST cases at `pass`** (the self-contained literal list for `selftest-expected.json`, all six emitted by
   the guards run):
   - the one new case `trx-counts.threshold-shape` (section E.1);
   - the existing cases this goal's pass conditions consume: `trx-counts.provenance`, `trx-counts.incomplete`,
     `trx-counts.zero-match`, `trx-counts.class-scope`, `source-literal-guard.clean`.
   The list is compared with the digest-verified `selftest.json` by `CountTokensSelfTestExpectedTests` (R-COUNTS
   threshold 1), which fails when a named case is absent or not `passed`. `cli.zero-match-filter` is deliberately
   **not** listed: it is a product-process case the guards run filters out (R-SELFTEST), and listing it would fail
   the consumer on every run; its property is checked by the `ci.yml:175-176` step instead.
3. **Filtered counts (R-COUNTS; each threshold equals the number of cases its row lists)** — the table
   `probes/parse-count-thresholds.ts` parses:

   | Class | Project | Threshold | Composition |
   |---|---|---|---|
   | `MessagesCountTokensTests` | `Ghcp.CodecTests` | 42 | the 11 pinned probe values of section B, each its own case, plus these 31 additional cases (42 total), one per fixture stem: `counter-detail-low-data-url` (counter-level `detail:"low"` on a `data:` URL image), `counter-message-name`, `dash-id`, `document`, `empty-messages-400`, `enum-numeric-item`, `enum-object-item`, `enum-parameter-values`, `family-default`, `family-fallback-non-claude`, `format-accepted`, `gpt-raw-15-tie` (the exactly-15 raw total under the gpt factor), `image-data-url`, `image-detail-low`, `js-array-type` (array `type`), `js-integer-like-keys`, `js-max-safe-integer`, `js-number-exponent`, `multiple-tool-calls`, `non-o200k-fallback` (the `tokenizer` delta), `non-string-parameter-values`, `o-series-family`, `responses-capable-model`, `search-result`, `service-tier-400`, `special-tokens` (the `count-tokens-special-tokens` delta), `system-blocks`, `tool-reference-rejected`, `tool-result-array`, `tool-without-description`, `unknown-model-400` |
   | `TokenizerTests` | `Ghcp.CodecTests` | 7 | o200k ids, cl100k ids, encoding selection, the three-name `tokenizer` effect, a constructible instance that loads nothing until its first count, non-BMP and UTF-8-boundary strings tokenized as the oracle, BOM-leading text tokenized as the oracle (the rank filter that removes the old `count-tokens-bom` divergence) |
   | `ChatSseFieldRuleTests` | `Ghcp.CodecTests` | 8 | the eight cases of section D |
   | `ValidatorBoundaryCountTokensTests` | `Ghcp.CodecTests` | 39 | 13 inputs x 3 fields (`max_tokens` optional, `top_k`, `thinking.budget_tokens`) in count mode |
   | `CountTokensProvenanceTests` | `Ghcp.CodecTests` | 3 | fixture manifest, tokenizer-oracle manifest, probes manifest |
   | `CountTokensThresholdsTests` | `Ghcp.CodecTests` | 1 | thresholds equal the parsed contract |
   | `CountTokensMutationPlanTests` | `Ghcp.CodecTests` | 1 | every planned mutation has a unique id and is `caught` (early return only while the plan file is absent, item 4) |
   | `CountTokensSmokeExpectedTests` | `Ghcp.CodecTests` | 1 | the smoke case at `pass` |
   | `CountTokensSelfTestExpectedTests` | `Ghcp.CodecTests` | 1 | every R-SELFTEST case at `pass` |
   | `CountTokensRouteTests` | `Ghcp.HostTests` | 14 | 200 with the oracle number, trailing slash, `/V1/MESSAGES/COUNT_TOKENS` OpenAI 404, `/v1/messages/count_tokens//` OpenAI 404, `GET` Anthropic 404, `/messages/count_tokens` OpenAI 404, zero upstream requests, `service_tier` 400, unknown model 400, validation 400 with the count `param`, 429 without `Retry-After`, 403 manual reject, 400 malformed JSON with no prompt, translation 400 winning over unknown model 400 |

   **AOT parity.** The token counter lives in `src/Ghcp`, so the CodecTests `@total` and `@passed` in the JIT TRX
   equal those of the TRX the AOT executable writes under `test --aot`, on every tier-1 RID the matrix runs, and the
   counts are equal because the tokenizer is deterministic and platform-independent. Every suite above is
   CodecTests except `CountTokensRouteTests`.
   **Every threshold equals the number of cases its row lists** — 42 = 11 + 31, 14, 7, 8, 39, and the four 1s — so a
   listed case cannot be dropped while the threshold still passes, and the only permitted growth is the corpus clause
   of the prerequisites (42 + the corpus case count).
4. **Behavior checks behind the counts.**
   - The count suites assert `input_tokens` against the committed ghc-proxy oracle for every case except the two
     declared-delta cases (`tokenizer` for the three legacy encodings, `count-tokens-special-tokens`), which assert
     ghcp's own number and carry the delta in `meta.json`; the payload-shape cases also assert that the token-count
     body carries no `stream_options` and no `copilot_cache_control` while carrying the marker-stripped messages, the
     tools and the generation fields.
   - The count-mode boundary suite asserts `param:"anthropic.messages.count_tokens"`, the issue count and order
     against a zod oracle generated in count mode, and that `max_tokens` absent is accepted while `max_tokens: null`
     and the unsafe-integer set behave as Messages mode does.
   - The six JS coercion sites are exercised by cases whose count changes under .NET formatting (`1E-07` versus
     `1e-7`, `2^53-1`, integer-like keys, an array `type`, a numeric enum item, an object enum item) and by a case
     with a non-string parameter value.
   - `TokenizerTests` asserts the token ids element for element, that a freshly constructed instance has load count 0
     and its first `Count` makes it 1, that each of `p50k_base`/`p50k_edit`/`r50k_base` selects o200k with the
     `tokenizer` effect while an absent encoding selects o200k without it, and that a string holding a surrogate pair
     or a multi-byte character split across the encoder's buffer yields the oracle ids (a broken UTF-8 slice would
     change them).
   - `ChatSseFieldRuleTests` asserts the generated oracle bytes/events for the eight cases — cases 2, 5, 6 and 7 on
     both tiers, case 8 on the passthrough — `unprojectable` on the passthrough and one error event on the translated
     path for `data: [DONE] `.
   - `CountTokensRouteTests` asserts the Anthropic envelope for the exact-path `GET` and the OpenAI envelope
     `{"error":{"message":"Unknown endpoint. Check the request path.","type":"not_found_error"}}` for the case variant
     and the double slash, the guard cases (429 with no `Retry-After` header and no prompt, 403 after exactly one
     prompt and zero upstream requests, 400 `Bad Request` for malformed JSON with no prompt and no slot spent), the
     `service_tier`-beats-unknown-model precedence, and that the mock upstream received zero requests.
   - `CountTokensProvenanceTests` walks `Fixtures/MessagesCountTokens/` and asserts every file except `manifest.json`
     itself is claimed by exactly one `manifest.json` entry with a matching sha256, that each probe manifest lists
     its inputs (this goal file and the evidence file) and its outputs, and that `check-generators.ts` shows every
     oracle probe's import closure reaching the pinned ghc-proxy checkout or `gpt-tokenizer`. Those are its three
     cases; **it does not read `binary-size.json`**, because that file can only be written after the run whose
     artifact it measures has finished uploading, so a test reading it would deadlock the run that produces it
     (section C).
   - The three evidence-only consumers tolerate absence the way 0007a's do, and item 6 requires the files on the
     final head: `CountTokensSmokeExpectedTests` returns early when neither `artifacts/smoke.json` nor
     `GHCP_SMOKE_RESULTS` exists (`SmokeExpectedTests.cs:15-19` precedent), `CountTokensMutationPlanTests` returns
     early when `probes/mutation-plan.json` is absent (`EvidenceClausesTests.cs:93-97` precedent), since the plan is
     generated from the evidence mutation table and lands with the evidence commits, and
     `CountTokensSelfTestExpectedTests` returns early when neither `selftest.json` nor its `selftest.ci-run.json`
     sibling exists (`SelfTestCoverageTests.cs:29` precedent).
5. **Test quality (binding).** One mutation id per right-hand-column entry below, 24 in total.

   | Area | Proof tests (inputs) | Mutation each must catch |
   |---|---|---|
   | Route, guard and count mode (A) | `CountTokensRouteTests` 404/400/200/429/403/precedence cases; `ValidatorBoundaryCountTokensTests` absent-`max_tokens` cell | `max_tokens` required again in count mode; count mode reports `param:"anthropic.messages"`; `count_tokens` removed from the ordinal generative path list; the `AcquireAsync` call removed from the handler (the 429 and 403 cases answer 200 instead) |
   | Count formula (B) | the probe values; factor/overhead/family cases, including a claude family id whose configured fallback resolves to a non-claude model; the exactly-15 raw total under the gpt factor; tool and parameter cases; payload-shape cases | factor by resolved instead of requested model; overhead added with `claude-code` + `mcp__`; `Math.round` replaced by banker's rounding; priming dropped; calibrated builtin added before rounding; the parameter value stringified with .NET format; one `JSON.stringify` input re-serialized with `JsonSerializer`; token-count payload keeps `copilot_cache_control`; the handler leaves `OutputFormat` set (the format case turns 400) |
   | Tokenizer (C) | token-id equality for both encodings, BOM-leading text included; encoding selection; instance load count; the three-name effect | wrong encoding selected; eager load at construction; `p50k_base` falls back without the `tokenizer` effect; the effect recorded for an absent encoding (the selection case's effect assertion flips); the category tests reading one UTF-16 unit again (the astral-letter and astral-digit samples' ids diverge); the U+FEFF rank filter disabled at load (the BOM samples' ids diverge) |
   | Chat SSE rule (D) | the eight pinned edges (translated tier for cases 2, 5, 6, 7; passthrough for case 8) | `Spec` rule kept on the Chat passthrough (cases 1, 2 and 8 flip) |
   | Harness clauses | threshold literals; mutation plan; threshold shape | the duplicate/non-positive check removed in `TrxCounters.parseThresholds`; `TrxCounters.classPattern` loses its `*` (the `Sample`/`SampleTests` row stops matching) |
   | Oracle provenance | fixture manifests; tokenizer oracle; SSE oracle | one token id edited by hand in the committed `Fixtures/MessagesCountTokens/tokenizer/` oracle; a count fixture not named in the manifest |

   **How the table is judged.** This goal's `probes/parse-mutation-plan.ts` parses this table and the evidence
   mutation table with mdast + GFM and writes `probes/mutation-plan.json` as `[{area, entry, id, result}]`.
   `result` is **derived, not copied**: the evidence table's Result column is `red` (never `caught` —
   `EvidenceGuard.fs:43-48`), and the generator maps an entry to `caught` only when the evidence row carries `red`,
   a non-`not run` red log and a non-`not run` green log; `not run` is emitted only with a stated reason from the
   evidence's "Mutation proof limits" paragraph, and any other evidence Result aborts the generator — the same
   derivation as 0007a's `parse-mutation-plan.ts:55-67`, so the check is not a tautology over a hardcoded value.
   `CountTokensMutationPlanTests` (STJ, own `EvidenceRoot`) then asserts every entry has an id, ids are unique, and
   every `result` is `caught`. There is **no** `not run` row: every target sits under `src/`, `tests/` or
   `.harness/`, the only roots `EvidenceResults.mutationPathAllowed` admits, and a `docs/evidence/**` target is never
   planned because the guard marks it `not run` by construction. If a future row cannot run, it needs a stated
   reason and may not exceed 10% of the table.
6. **Evidence (0002e v2 layout).** `docs/evidence/0007d-count-tokens-tokenizer.md` plus its directory;
   `evidence-guard` passes over it. No `evidence-clauses` receipt is used by this goal, and 0007a's and 0007c's
   evidence trees are not edited.
   - Mutations, one id per test-quality mutation: `<id>.json`
     (`{schema:2, commit, command, mutation:{path,line,old,new}, restored:{path,line}}`) and
     `<id>.{red,green}.{trx,json}` logs; recorded only on committed SHAs that are ancestors of `HEAD`
     (`git merge-base --is-ancestor`, exit code only), one mutation per run, the mutated line restored before the
     green run. The `Mutation` cell carries the exact `<path>:<line>` code span; the `Test` cell is the TRX class and
     display name, or `harness:<case>` with the fully prefixed case name for a self-test case. Mutate the copy
     production executes (`CopilotChatRequestEncoder`'s mode branch, the counter's own members,
     `CopilotChatResponseShaper`'s reader construction, `TrxCounters.parseThresholds`/`classPattern`).
   - Judging artifacts: `gate.json`, `selftest.json` with `selftest.ci-run.json`, `selftest-expected.json`,
     `count-thresholds.json`, the `filtered-counts-*` contents under `artifacts/counts/0007d/<project>/<rid>/`,
     `smoke-expected.json`, `binary-size.json`, `mutations/`, and `probes/` with its manifests and extracted JSON.
   - `binary-size.json` is judged **here, not by a test**, and must exist on the final head. One command judges it,
     `bun docs/evidence/0007d-count-tokens-tokenizer/probes/check-binary-size.ts` (its manifest lists this goal file,
     the evidence file and `binary-size.json`; pass is exit code 0), which requires one entry per matrix RID, 40-hex
     commits, numeric run ids, `head > base`, and a `headCommit` that is an ancestor of the final head
     (`git merge-base --is-ancestor <headCommit> HEAD`, exit code only) with
     `git diff --quiet <headCommit> HEAD -- . ':(exclude)docs/**' ':(exclude)goals/**' ':(exclude).harness/evidence-frozen.txt'`
     exiting 0, so the measured binary is the final head's binary; it then downloads both artifacts
     (`gh run download <baseRunId> -n ghcp-<rid>`, same for `headRunId`) and requires each recorded length to equal
     the downloaded executable's. The same numbers appear in the `aot-and-dependencies.md` tokenizer row. If the base
     artifacts expired, the `workflow_dispatch` run of section C supplies them and its id is recorded.
   - `probes/mutation-plan.json` must also exist on the final head, with all 24 ids at `caught` (item 5); its absence
     is tolerated only on non-final commits, which is why `CountTokensMutationPlanTests` returns early there.
   - Design edits of this PR (below) are committed before the evidence-only commits.
   - **Merge.** Squash title `feat: Goal 0007d count tokens, tokenizer and Chat SSE field rule (#N)`; `Done` becomes
     the first word of `Status:` and of the `docs/design.md` goal-table cell for 0007d;
     `0007d-count-tokens-tokenizer` is appended to `.harness/evidence-frozen.txt`.
7. **Constraints that must hold.** `/v1/messages` behavior, every 0005/0006/0008/0012 suite, every existing smoke
   case and every existing fixture byte stay green, or a fixture that legitimately flips under `FetchEventStream`
   ships with a regenerated oracle from the same generator and a one-line note in the evidence (the 0007a G rule);
   the one relocated-and-updated Chat SSE pin is the only deleted test name; 0007a's frozen `clauses.json` still
   names that pin in `Done.7.cut-line`, which stays as frozen evidence because this goal does not use an
   `evidence-clauses` receipt; and 0006's frozen mutation row `p-chat-spec-switched`
   (`docs/evidence/0006-messages-native-passthrough.md:180`) calls exactly this goal's switch a defect — it stays as
   frozen evidence and the renamed pin now proves the opposite direction, which the evidence notes in one line. No
   second counting path; the Chat
   request encoder's default mode stays byte-identical; no new guard implementation, no new slice beyond
   `MessagesCountTokens`, no edit to `ErrorDialect`, and no edits to 0007a's or 0007c's evidence, constants, suites
   or allowlist entries.
8. **Failure control.**
   - Stop and report before code if 0007c's implementation is not merged, if the count-mode formula's oracle cannot
     be generated (no reachable pinned ghc-proxy checkout or no `gpt-tokenizer@3.4.0`), or if a pinned probe value
     cannot be reproduced by the port without changing product code owned by another goal. There is no "loosen the
     assertion" escape hatch.
   - Tokenizer: the package-versus-rank-reader switch of section C is a **recorded decision, never a blocked goal**,
     and it changes no threshold.
   - macOS leg: the pass conditions name the tier-1 RIDs the matrix runs. A restore after merge is Goal 0024's
     concern, not a failure of this goal.
   - Rows are never thinned to fit the window. If the goal overruns, stop and report what is done and what is left.
9. **Size.** About 13-13.5 h for one agent run: route, guard wiring, handler, slice edges, ordinal list,
   `CountTokensRouteTests` (14) 2.5 h; count-mode validator, 39 boundary cells, fixtures and provenance 1.75 h;
   counter, token-count encoder mode, 42 oracle cases, oracle generator and manifest 3 h; catalog `tokenizer`
   field 0.25 h; tokenizer (package or rank reader), constructible instance, selection and effect, 6 tests, AOT gate
   and CI-artifact size measurement 1.75 h; Chat SSE rule switch, `ChatSseFieldRuleTests` (8) and the relocated pin
   0.75 h; probes (thresholds, mutation plan, generator closure), five evidence tests, one self-test case 1 h;
   24 mutation ids 1.75 h; design edits, smoke case, `ci.yml` step, evidence
   assembly, `evidence-guard` and a green gate 0.75 h.

## Out of scope

- 0007c's vocabulary matrix, issue-path work and boundary suites; 0007d consumes their merged state and edits none of
  them.
- 0007b's corpus capture, `corpus-guard`, the redactor and the corpus manifest.
- Any harness migration: 0002f/0002g own parser migrations, analyzer-host work, `evidence-clauses` requirements and
  any `--goal` parameter for the evidence commands. This goal adds no ratchet row and moves no harness file.
- 0009's Messages <-> Responses translations and 0010's Responses <-> Chat bridge; `modelRewrites` and D5 (0011);
  queue and retries (0012); `RequestActivity` (0016); every Responses resource route (0008).
- Any change to the existing `tokenizer` delta row's text, to the `Spec` branch of `SseFrameReader`, to
  `ErrorDialect`, or to a client-facing SSE encoder.
- Editing `docs/design.md`'s goal-table cell in the activation commit.

## Design-doc edits this goal makes (same PR)

- **aot-and-dependencies.md, the tokenizer row (`:29`).** The outcome (package kept, or rank reader), the measured
  binary-size delta per matrix RID with its CI run ids, and the effect name. Only prose cells change on the rank-reader
  route: no package is added there, `AddedPackagesAreAllowedAndDocumented` returns before reading the table, and
  0007a's frozen `probes/aot-rows.json`, its manifest and `regenerate.json` stay byte-identical.
- **design.md, decision D3 (`:100`).** Resolved, naming which backend shipped and pointing at the row and the size
  deltas. The 0007d goal-table cell stays `Provisional (no Done-when yet)` in the activation commit so the lifecycle
  check sees a non-`Done` file and a non-`Done` cell; the implementation PR sets it to `Done` at merge, together with
  `Status:`.
- **parity-matrix.md.** The `POST /v1/messages/count_tokens` row (`:16`) drops `(pending)` and reads `0007d`; the
  `messages-count-tokens-pending` delta row (`:198`) is deleted; one new delta row `count-tokens-special-tokens`
  records that ghcp counts text holding a `<|endoftext|>`-style marker where `gpt-tokenizer` throws (and says the
  oracle call is the `disallowedSpecial` one of section C). No bench file exists yet, so no `known-deltas.json` edit
  is due. `DeltaIds.All` (`tests/Ghcp.CodecTests/DeltaIds.cs:38`) gains `count-tokens-special-tokens`, because that
  id is written into a `Fixtures/MessagesCountTokens/**/meta.json` and `All` mirrors this table's fixture-relevant
  ids; the removed `messages-count-tokens-pending` was never listed, so nothing is dropped, and the per-class sets the
  0006/0007a suites assert are untouched. No `count-tokens-bom` row is added either, because the rank filter described
  in section C's tokenizer bullet makes the ids equal, so the delta table gains no tokenizer divergence.
- **canonical-ir.md, section 6 (Stream pipeline).** The sentence "Chat passthrough keeps its existing `Spec` framing
  until 0007d adds cross-tier field-rule parity" is replaced: both Chat tiers parse the upstream stream with
  `SseFieldRule.FetchEventStream`, the rule is a property of the wire, and the eight pinned edges are named. (0007a's
  deferred text says "section 5"; the sentence lives in section 6.)
- **slice-map.md and `.harness/slice-dependencies.txt`.** `MessagesCountTokens` with edges
  `-> AnthropicMessagesProtocol`, `-> CopilotChatWire`, `-> ModelCatalog`, `-> ModelResolution`, and the note that the
  pooled request buffer (`Kernel/Conversation/RequestBufferLease`) and the guard interface
  (`Kernel/InboundGuard/IRequestGuard`) are Kernel types, not slice edges.

## Change log

- **r1 (2026-12-24, contract lane).** First activation: replaces the Provisional stub with self-contained scope
  sections A-F, R-COUNTS, R-SELFTEST and a behavior must-fail in the 0007c shape, a 20-id test-quality table and the
  0002c/0002e evidence layout. Superseded in part by r2 as listed there.
- **r2 (2026-12-24, contract lane).** Review r1 findings applied; several r1 claims were wrong and are corrected here
  rather than defended.
  1. **404 envelopes (P1-1).** r1 pinned the Anthropic envelope for the case variant and the double slash. Both are
     OpenAI: `error-dialect.ts:12-22` is a case-sensitive set lookup after one trailing slash, `ErrorDialect.cs:11-16`
     behaves the same, and `MessagesTerminalProofTests:38-53` pins it. r1's citation,
     `unknown-route-get-v1-messages.expected.json`, is a `GET` on the exact path and never supported the change. The
     contract now pins the OpenAI envelope for both variants, keeps the Anthropic one for the exact-path `GET`, and
     `ErrorDialect` is untouched. r1's change-log deviation 1 is deleted.
  2. **Request guard (P1-2).** r1 omitted the guard 0012 delegated to this route (`:219`, `:436`). The handler now
     calls `IRequestGuard.AcquireAsync(ErrorDialectKind.Anthropic)` after the syntax phase and before schema
     validation, with `CountTokensRouteTests` cases for 429 (no `Retry-After`), 403 and malformed JSON (no prompt),
     and one mutation row.
  3. **Self-test placement (P1-3).** r1 put `trx-counts.threshold-shape` in `TrxCounters.proofs`, which is 798 lines
     with no room under `LocGuard.RatchetThreshold` 800 and no new ratchet row allowed. It moves to `SelfTestTrx.fs`
     and drives the public `TrxCounters.run`, whose threshold parse precedes the ancestor check. r1 also called the
     duplicate-row gap "real"; `parseThresholds` already rejects it, so the case proves an existing check.
  4. **Prerequisite and base (P2-1).** `2f4eb468` is a docs-only commit that is not an ancestor of `main`, so it can
     be a contract reference but never a pass condition. The must-fail now runs against this PR's merge-base, the
     dependency is stated as "0007c's implementation merged on `main`", and 0007c's J.5 item is recorded as already
     on `main`.
  5. **Count mode cannot reject what it must count (P2-2).** `RequireExpressible` throws for `OutputFormat` and every
     `BuiltinTool`, and three of the 11 probe values (browser toolset, `web_search`, computer toolset) plus every
     `format` request need those inputs counted or accepted. The handler now strips first — function tools only,
     `OutputFormat = null` — exactly as `count-tokens-handler.ts:54-77` does, so no count-mode *rejection* branch is
     needed (the mode exists only for the shaping writes) and `format` is accepted with an unchanged count.
  6. **Formula prose (P2-3).** Six corrections: top-level message entries only; +3 priming per non-empty partition;
     −3 once per enum-bearing parameter; one encoded built-in array, not one per tool; `detail:"low"` 85 only for
     `data:` URLs; a non-object property adds 3 only, with `type` defaulting to `'string'` and the trailing `.`
     trimmed from the description. The JS coercion sites are now named and counted (four `JSON.stringify`, plus
     `String(item)` and `${paramType}`), and r1's "four"/"five" disagreement is gone.
  7. **`tokenizer` effect trigger (P2-4).** Only `p50k_base`, `p50k_edit` and `r50k_base` record it; absent and
     unknown encodings map to o200k on both sides and record nothing. That one case asserts ghcp's own number with
     the delta in `meta.json`.
  8. **Catalog field (P2-5).** `CopilotModelCapabilities` gains `tokenizer` (`:5-12` drops it today under source
     generation), named in Scope and added to the slice edges as `MessagesCountTokens -> ModelCatalog`.
  9. **Precedence (P2-6).** Translation 400s (inline definition, `service_tier`) now run before model resolution,
     matching `count-tokens-handler.ts:80-81`, with a case holding both conditions.
  10. **R-SELFTEST consumer (P2-7).** `CountTokensSelfTestExpectedTests` (threshold 1) is the mechanical consumer of
     the literal list, and the digest-verified `selftest.ci-run.json` clause is restored from 0007c.
  11. **Mutation rows (P2-8).** The two `docs/evidence/**` rows are replaced by runnable targets
     (`parseThresholds`' duplicate check and `classPattern`'s `*`), so there is no `not run` row at all; the table
     now has 24 ids and the judging text says so.
  12. **Binary size (P2-9).** Sizes come from the `ghcp-<rid>` CI artifacts of a base run and the head run, with both
     run ids recorded; the Windows agent host cannot cross-publish linux-x64.
  13. **Lazy load (P2-10).** The load counter sits on a constructible instance that `TokenizerTests` owns, with
     production holding one static instance, so the proof does not depend on test order.
  14. **Fallback route (P2-11).** On the rank-reader route only the prose cell changes: no package is added, so
     `AddedPackagesAreAllowedAndDocumented` returns early and 0007a's frozen `aot-rows.json` and its manifests are
     never regenerated. r1's regeneration clause is deleted.
  15. **Review round 2 lessons applied.** The fixture root is `Fixtures/MessagesCountTokens/`, which mirrors the new
     slice folder, so no `crossSliceFixtures` entry is needed; no mutation row targets `docs/evidence/**`; every
     self-test must-fail names the fully prefixed case (`trx-counts.threshold-shape`); and no pass condition names a
     commit that is not an ancestor of `main`.
  16. **Review notes (P3) taken.** SSE case 8 gets its own upstream bytes instead of repeating case 2, and the
     translated-path oracle names `AnthropicStreamTranslator`; the constraint now allows a fixture that legitimately
     flips under Fetch to ship with a regenerated oracle; the pinned reference names `ee0b3d56` and
     `gpt-tokenizer@3.4.0`; special-token text is a recorded delta instead of a crash; `Math.round` requires double
     arithmetic with a named exact-tie case (gpt factor on a raw total of 15, 35 or 75); the factor-by-resolved
     mutation names its kill scenario (a claude family id mapped through a configured fallback to a non-claude
     model); message `name` and `detail:"low"` are counter-level cases, since neither is reachable from Anthropic
     input; an o-series case pins the family table; corpus cases state their `anthropic-beta` header and catalog row;
     the response media type is asserted as `application/json` by the route case rather than pinned to an unprobed
     charset; 0007a's frozen `clauses.json` still names the pre-rename pin in `Done.7.cut-line`, which is noted in
     item 7 and left as frozen evidence; and the size estimate rises to 12.5-13 h.
- **r3 (2026-12-25, contract lane).** Review r2 findings applied. Two of them were defects r2 introduced, and both
  are fixed at the mechanism rather than the wording.
  1. **A list entry the guards run never emits (P1-A).** r2 put `cli.zero-match-filter` in the `selftest-expected.json`
     literal list, but it is a product-process case: `SelfTest.runGuards` passes `includeProductProcesses = false`
     (`SelfTest.fs:758-759` via `Cli.fs:272`) and `SelfTestCli.cases` drops those cases (`:345-346`), so the guards
     JSON holds `cli.blank-filter` and no product name. `CountTokensSelfTestExpectedTests` would therefore fail on
     every run. The entry is removed, the list is the six guards-run cases, and the zero-match property stays a
     separate `ci.yml:175-176` command; R-SELFTEST now names the filter rule so no future entry can repeat it.
  2. **A size assertion circular with its own run (P1-B).** r2 had `CountTokensProvenanceTests` require
     `binary-size.json` to carry the head run id, but the `ghcp-<rid>` upload runs only after every earlier step
     succeeded (`ci.yml:181` has no `if:`), so that run's artifact cannot be described by a file the run had to read
     first. The file is now a merge-evidence item judged at merge (item 6) by reading it with STJ and comparing the
     numbers with the re-downloaded artifacts; the provenance suite keeps its three cases and reads no size file.
     The expired-artifact fallback (a `workflow_dispatch` run at the merge-base) is stated.
  3. **Thresholds equal their rows (P2-A).** `MessagesCountTokensTests` is 42 (the 11 probe values plus 31 enumerated
     cases, with the duplicates `cl100k`/`assistant turns` left to the probe values) and `CountTokensRouteTests` is
     14; the must-fail, the absent-corpus clause and the size estimate follow. Every other row already equalled its
     listed cases.
  4. **The threshold-shape case kills through the predicate (P2-B).** The case now calls the public
     `TrxCounters.parseThresholds` and asserts `InvalidDataException` naming `invalid or duplicate threshold`; the
     `TrxCounters.run` half stays only for the exit-1/no-output shape, because with the check removed the run still
     exits 1 through the missing `ci-run.json`. stderr and "never reaches the ancestor check" are documented, not
     asserted — capturing stderr in a parallel case group would race.
  5. **Rule-sensitive SSE case 8 (P2-C).** The relocated pin keeps its original `data:\u00A0[DONE]` input and **is
     case 2**; case 8 now uses `data:\t{…}`, where `Spec` leaves the tab, fails JSON and yields no payload while
     `FetchEventStream` strips the run and projects it (the `Spec` half of this is corrected in r4). The "keep
     `Spec`" mutation flips cases 1, 2 and 8.
  6. **Defined special-token oracle (P2-D).** `generate-tokenizer-oracle.ts` calls
     `encode(text, { disallowedSpecial: new Set() })` for that string and the manifest records the call; the C#
     side registers no special tokens, the rank reader has none, gate condition 2 covers the string with that
     option, and so a special-registering package construction fails the gate instead of silently forcing the rank
     reader.
  7. **Review notes (P3) taken.** `DeltaIds.All` gains `count-tokens-special-tokens` because the id lands in a
     fixture `meta.json`; the mutation plan's `result` is derived from the evidence table (`red` plus both logs ⇒
     `caught`, `not run` needs a reason) instead of being copied, and its absence is tolerated only on non-final
     commits; 0006's frozen `p-chat-spec-switched` row is noted in item 7; and the 0007c dispatch wait is recorded
     as sequencing, not a technical dependency.
- **r4 (2026-12-25, contract lane).** Review r3 findings applied; r3's two P1s were defects r3 introduced, and both
  are fixed at the mechanism. No further round is planned and no pass condition moved except where a finding
  required it.
  1. **Head commit of the measured run (P1-1).** r3 moved the binary-size assertion into a merge item but still made
     `headCommit` equal to the final head, which a file cannot say about the commit that contains it. `head` is now
     the tier-1 run of the **measured code commit** — the last commit changing anything outside `docs/**`, `goals/**`
     and `.harness/evidence-frozen.txt` — and `headCommit` only has to be an ancestor of the final head with an
     identical code-path diff (`git merge-base --is-ancestor`, `git diff --quiet` over the three excluded roots, exit
     codes only). The `aot-and-dependencies.md` numbers therefore land as a docs-only commit after the measured run.
  2. **Case 8's mechanism was false (P1-2).** A tab is JSON whitespace, so `Utf8JsonReader` accepts the tab-led
     value: under `Spec` the frame still projects and the passthrough re-emits `data: \t{…}`, it does not yield "no
     payload". The case now states that mechanism, asserts only the Fetch bytes (ghc-proxy has no `Spec` oracle), and
     item 4 no longer claims a `Spec` payload. Case 5 is pinned for parity and is rule-insensitive — neither rule
     strips trailing whitespace, so `data: [DONE] ` frames identically on both — and the "keep `Spec`" mutation is
     therefore cases 1, 2 and 8.
  3. **Special tokens (P2-1).** The premise was false: the default `TiktokenTokenizer` factories register the
     encoding's special tokens, so `<|endoftext|>` would come back as one id and fail gate condition 2. The package
     route now constructs the tokenizer explicitly with `specialTokens: null`, or fails the gate and ships the rank
     reader, and the evidence records which construction shipped.
  4. **Threshold-shape message (P2-2).** The case asserts ordinal equality with the deterministic
     `sprintf "%s: invalid or duplicate threshold for %s/%s" path project name` instead of `String.Contains`, which
     harness F# bans and `scrape-guard` rejects.
  5. **Digest verification (P2-3).** `CountTokensSelfTestExpectedTests` hashes the bytes it reads, compares with the
     sibling `selftest.ci-run.json` `sha256`, requires `job` `guards` and `suite` `self-test`, and its absence
     behaviour is stated like the other two evidence-only consumers.
  6. **The size check is a command (P2-4).** `probes/check-binary-size.ts` with its manifest performs the shape,
     ancestry, path-diff, re-download and length comparison and passes at exit code 0; item 6 names it.
  7. **Manifest self-exclusion (P2-5).** The provenance walk claims every file under `Fixtures/MessagesCountTokens/`
     except `manifest.json` itself, which cannot carry its own SHA-256.
  8. **Guard wording (P2-6).** The never-prompted case is the 429, because the rate limiter runs before approval; the
     403 is produced after exactly one prompt. Both places now say so.
  9. **Review notes (P3) taken.** The catch block is `TrxCounters.fs:649-654` and the upload range is `ci.yml:181-186`
     in both places; the must-fail cells say "passes its R-COUNTS threshold" and the corpus clause edits the table
     cell together with the committed file; `TrxCounters.run`'s `eprintfn` `FAIL trx-counts:` line on a passing case
     is documented as harmless; and the count route's base-side red cites the `CountTokensRoute*` exit-8 line
     instead of the unrelated self-test filter.
