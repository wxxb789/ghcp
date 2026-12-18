# 0007 - Canonical IR: Messages <-> Chat translation, wire selection, ignored-field corpus, count_tokens

Status: Ready (refined 2026-12-18 by Opus; r2 2026-12-19 re-anchored to `main` `a2763737`
(`a2763737eb3eae0fd5d37dea5a2f3daf9fe44102`); r3 2026-12-19 applies review r1, operator decision Q3 and the
parsers-only owner rule; r4 2026-12-19 applies review r2 and operator decision Q4; no open operator question)
Prerequisites: 0006 merged (`main` `a2763737`, "feat: Goal 0006 Messages native passthrough (#16)"). Branch from
`main`; no stacking. 0008 may still be in review on `feat/0008-responses-passthrough` (see "Stacking"). The corpus
capture workflow lands first in a separate precursor PR (section H, "Capture").
Corpus producer: recorded once, in `tests/Ghcp.CodecTests/Fixtures/Corpus/corpus-manifest.json` (`producer`,
`cliPackage`, `enforcement`); `corpus-guard` parses and checks it, and the evidence quotes it. Any Claude Code version
is acceptable if it is recorded there (the author host had `2.1.352 (Claude Code)` on 2026-12-19).
Expected rebase conflicts (only if 0008 merges first): `GenerativePipelineRunner.cs`, `PassthroughDecision.cs`,
`GhcpEndpointMap.cs`, `src/Ghcp/Hosting/GhcpApplication.cs`, `MockEndpointMap.cs`, parity-matrix delta table,
`.harness/slice-dependencies.txt`, `docs/design/slice-map.md`.
Design: [canonical-ir](../docs/design/canonical-ir.md) (sections 2-7, especially 3 IR outline and buffer ownership, 4
fidelity rules 1-6, 5 `CopilotChatWire` ops and headers, 6 stream pipeline, 7 test contract); D3, D5 in
[design.md](../docs/design.md); decisions 5, 6, 7, 15; [aot-and-dependencies](../docs/design/aot-and-dependencies.md)
(tokenizer row, line 29); [performance](../docs/design/performance.md) (S5, line 151).
Parity rows: Messages -> Chat translation (+ stream transducer, tool-argument buffering); path selection (native >
responses > chat; structured-output rule; unknown model -> chat); usage mapping (Chat); `POST /v1/messages/count_tokens`
(parity-matrix.md:16).
Reference: ghc-proxy `ee0b3d5` (`ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f`, read-only working-tree HEAD on 2026-12-19,
clean `git status --porcelain`), one commit after the v0.12.6 release commit `a2ace26`. Its `src/` delta from
`a2ace26` is `src/clients/msc-auth.ts` and `src/clients/msc-auth-payload.ts` only, outside this goal's import closure,
so every line citation below holds at both commits. Every generator records `git -C <ghc-proxy> rev-parse HEAD` and
an empty `git status --porcelain` in its manifest (`ghcProxyCommit`, `ghcProxyClean`) and refuses to write otherwise;
`TranslationOracleProvenanceTests` asserts that all manifests carry the same full commit and that the evidence names
it. If ghc-proxy moves before the implementation starts, the implementer re-pins here with the new `src/` delta.
Verified 2026-12-18 by the author (code read + Bun 1.4.5 probes `p1-strategy`, `p2-request`, `p3-nonstream`, `p3b`,
`p4-stream`, `p6-count`, `p7-misc`, OS temp dir, `fetch` stubbed, loopback only), 2026-12-19 (`g7r2probe`: JS number
and key-order serialization) and by review r1 (`r1.ts`-`r3.ts`, 22 of 23 claims matched; the two mismatches are fixed
here):
- selection: `src/routes/messages/strategy-registry.ts:53-75` (`canUseNativeMessages`, `resolveMessagesStrategyName`:
  image-only -> `unavailable`, native, `/responses` -> responses, else chat), `:173-212` (chat entry: structured-output
  400 `:177-183`, `withTranslationErrors(adapter.toCapiPlan)`), `:214-217` (registration order),
  `src/dispatch/strategy-registry.ts:23-38`; `src/state/model-cache.ts:18-42,115-154`;
- model: `src/routes/messages/shared.ts:10-20`, `src/lib/model-resolver.ts:14-82` (family default on the chat path,
  not checked against the catalog), `src/transform/model-rewrite.ts:20-49`;
- request translation: `src/adapters/anthropic-messages-adapter.ts:59-127,196-244,298-334`
  (`argumentsText: JSON.stringify(block.input)` `:81`; `normalizeAnthropicConversation` `:220`: `service_tier` 400
  `:225-233`, built-in 400 `:235-244`; thinking override `:196`; `toCapiPlan`; `toTokenCountPayload`),
  `src/translator/anthropic/{anthropic-normalizer,search-result,document,tool-reference,tool-change,translation-issue,translation-policy}.ts`
  (`*_tool_result` content `JSON.stringify` at `anthropic-normalizer.ts:88`),
  `src/core/capi/plan-builder.ts:49-348` (content serialization, turn splitting, cache checkpoints `:255-285`, token
  payload `:287-296`, payload field order `:314-331`), `src/core/capi/profile.ts:15-111` (thinking profile; `disabled`
  returns `{}`), `src/core/capi/request-context.ts:23-72`, `src/clients/copilot-client.ts:307-335`;
- response translation: `src/translator/anthropic/{openai-normalizer,openai-anthropic-mapper,shared}.ts`
  (`openai-normalizer.ts:70` `JSON.parse(arguments)`; `shared.ts:3-36` stop map and usage),
  `src/routes/messages/strategies/chat-completions.ts:13-89`;
- stream: `src/translator/anthropic/anthropic-stream-transducer.ts:65-408` (`AnthropicStreamTranslator` `:204`,
  buffered `partial_json` `:169,181`, `onError` `:303-314`), `src/lib/execution-strategy.ts:84-95`,
  `src/lib/sse-adapter.ts:10-12`, `fetch-event-stream` `events()` via `copilot-client.ts:30,263-265`;
- errors: `src/lib/error.ts:115-160,221-268`, `src/server.ts:129-212` (`toErrorResponse` `:171`, `createServer` `:240`);
- count_tokens: `src/routes/messages/route.ts:28-33`, `src/routes/messages/count-tokens-handler.ts:25-114`
  (`handleCountTokensCore` `:41`), `src/lib/tokenizer.ts:12-16,30-167,172-333` (`gpt-tokenizer` ^3.4.0;
  `getTokenCount` `:303`, `JSON.stringify` at `:59,223,258,332`), `src/ingest/validation/anthropic-messages.ts:258,303,320-335`
  (`budget_tokens`/`top_k` `int().positive()`, `max_tokens` `int().nonnegative()` and its `.optional()` count form,
  `parseAnthropicMessagesPayload` `:329`, `parseAnthropicCountTokensPayload` `:333`);
- docs: `docs/anthropic-translation-matrix.md` (Anthropic Request -> OpenAI Request, OpenAI Response -> Anthropic
  Response, OpenAI Stream -> Anthropic Stream tables), `docs/messages-routing-and-translation.md`.

## Why

0006 serves Messages natively and answers `400 ... until the Chat and Responses paths exist (Goal 0007)` for every
other Messages request. ghc-proxy sends those to Copilot `/chat/completions` (or `/responses`) through its Anthropic
adapter. This goal builds the first cross-protocol path the binding way (decision 5): Anthropic Messages inbound
adapter -> canonical IR -> `CopilotChatWire` outbound adapter, and back for responses and streams, with wire
selection as one pure function. It also adds `count_tokens` over the decoded IR with ghc-proxy's Chat-shaped formula
and the tokenizer (D3), and a recorded Claude Code request corpus that seeds and checks the fidelity lists.

## Starting point (`main` `a2763737`)

- `GenerativePipelineRunner.cs` (369 lines) dispatches by client protocol in `ExecuteAsync` (`:47-67`) to
  `ExecuteChatAsync` (`:69-139`) and `ExecuteMessagesAsync` (`:141-230`). The Messages path validates
  (`AnthropicMessagesRequestValidator.Validate(..., acceptToolReference: false)` `:146-153`), resolves
  (`ModelResolutionScope.Messages` `:156`), rejects image-only (`RejectImageOnly` `:157`, body `:250-260`), calls
  `PassthroughDecision.Decide(AnthropicMessages, [CopilotMessages], facts.GenericFacts, profile)` (`:159-168`) and
  throws `decision.Rejection`. `PathFor` `:262`; `WriteMessagesStreamAsync` `:270-343` reads with
  `new SseFrameReader(SseFieldRule.FetchEventStream)` (`:283`) and ends without an error event on a mid-stream failure
  (`catch (Exception)` `:298-302`, effect `stream_upstream_failed`). `CopyDiagnosticHeaders` `:345`.
- `PassthroughDecision.cs` (112 lines): `Decide` overloads `:18-59`; `FormatNotSupportedMessage` `:61-62`;
  `NonNativePendingMessage` `:64-65` (`"Messages for this model are not supported until the Chat and Responses paths
  exist (Goal 0007)."`); `DecideMessages` `:67-111` (native rule `:69-76`; format 400 when the model lacks
  `/responses` `:86-93`; else the pending 400 with `param:"model"` `:95-101`). There is no `WireSelection` slice and no
  `Kernel/Conversation`; `.harness/slice-dependencies.txt` already allows `GenerativePipeline -> WireSelection`.
- `ModelResolver.Resolve(id, scope)` (`ModelResolver.cs:23-50`) returns exact, dash/dot, or for
  `ModelResolutionScope.Messages` the `ClaudeFamilyTable` default (`:45-50`, `ModelResolutionReason.Family`) with
  `Model == null` when the default is not in the catalog. `claude-family.oracle.json` (CodecTests
  `Fixtures/ModelResolution/`) has 36 rows: 16 `native` + `/chat/completions` + `messages-family-native`, 4 `native` +
  `/v1/messages`, 16 `pending-400` + `/chat/completions` + `messages-non-native-pending`;
  `ClaudeFamilyRoutingPinTests.cs:55-78` pins them.
- `MessagesHandler.cs` rents (`:28-41`) and returns (`:85-90`) the pooled body buffer, as does
  `ChatCompletionsHandler.cs` (`:29-42`, `:86-90`); the runner borrows `ReadOnlyMemory<byte>`.
- `CopilotChatPatchPlan.Build(OpenAiChatRequestFacts, ModelResolutionResult, CopilotRequestContext)`
  (`CopilotChatPatchPlan.cs:131`) holds the chat ops (allowlist `:18-40`, `thinking_budget` `:38,58,102`, stream options
  `:103-105`, cache checkpoints `:282-300`). `InitiatorResolution.ResolveInitiator` (`:8`), `BuildChatHeaders` (`:18`)
  and `BuildMessagesHeaders` (`:49`) hold the header rules; `CopilotRequestContext.Read` (`:23`).
- `CopilotChatResponseShaper.cs:58` reads Chat streams with `new SseFrameReader()` (`SseFieldRule.Spec`, the default at
  `SseFrameReader.cs:32`). `CopilotChatFrameProjectionTests.StreamUsesSpecFieldRuleForChat` (`:190`) pins Spec on Chat
  (0006 r1 P1-2); Part B flips it with a ghc-proxy-generated oracle.
- `ErrorDialect.cs:12` already maps `/v1/messages/count_tokens` to the Anthropic dialect, but no endpoint exists, so
  it answers the Anthropic 404 (delta `messages-count-tokens-pending`, inside the `messages-non-native-pending` row at
  parity-matrix.md:182). `src/Ghcp/Hosting/GhcpApplication.cs:131-142` sends non-ordinal case variants of the three generative paths to
  the OpenAI 404 (0006 r1 P2-3); `count_tokens` is not in that list. `GhcpEndpointMap.Map` `:12-20`.
- `AnthropicMessagesRequestValidator` (`Context = "anthropic.messages"`, `:13`; `Validate` `:37`). `ValidateInteger`
  (`.Fields.cs:130-195`) keeps the 0006 zod fix (no early return after the unsafe-int `too_small` when
  `positive || nonnegative`, `:183-189`). `ValidateOptionalBoolean` (`.Fields.cs:387-393`) still builds its issue path
  as `[property]` (0006 r4 note; only caller root `stream`).
- `Kernel/JsonText/JsonText.cs` is an existing static helper named `JsonText` (UTF-16-safe string reads, 10 callers).
  The IR type canonical-ir.md section 3 calls `JsonText` would collide under `naming-guard`; see section A.
- JS number re-serialization on `main` is not JS-exact: `SubagentMarkerValue.JsNumber` (`SubagentMarkerValue.cs:74-101`)
  and `ClampNumber` (`JsonRewriteProducers.cs:471-473`, `JsonRewriteStream.cs:279-281`) use `ToString("0")` for
  integers below 1e21 (15 significant digits: `9007199254740991` -> `9007199254740990`, `12345678901234567` ->
  `12345678901234600`) and `"R"` otherwise (`1E-07`; JS prints `1e-7`). Verified 2026-12-19 (`dotnet fsi` vs Bun 1.4.5).
- Stream-vs-DOM: `JsonStreamRewriterTests.StreamingRewriteMatchesDomAcrossObjectFrameDepthBoundaries` (`:435-470`)
  covers depths 15, 16, 17, 32, 33, 64 for nested objects only (0006 r4 P3: no arrays-of-arrays or alternating
  shapes). `JsonRewritePredicates.EvaluateArrayPredicate` (`:72-86`) throws for `None`/`Null`/`Falsy`/
  `ChatDeltaRoleDropped` while `JsonRewriteStream.Arrays.cs:342-350` implements them (0006 r4 P3, latent split).
- Mock (`tools/Ghcp.MockUpstream`): catalog `MockEndpointMap.cs:42-51` (`claude-opus-5.5` chat+messages+responses,
  `claude-sonnet-5` chat only, `claude-sonnet-4.5` messages only, `claude-haiku-4.5` chat+messages); routes `:72-81`;
  `HandleMessagesAsync` `:338-375` serves scenarios S3/S4; `MockCaptureWriter` writes JSONL when
  `GHCP_MOCK_CAPTURE_DIR` is set. No `capabilities.tokenizer` values, no `/responses`-only model.
- 0006 probe manifests (`docs/evidence/0006-messages-native-passthrough/probes/*.out.txt`) carry no sha256 lines;
  0008's branch introduces `wrote <path> sha256=<hex>` manifests and `ResponsesOracleProvenanceTests`.
- No tokenizer package; `Directory.Packages.props` has none of `Microsoft.ML.Tokenizers*`.
- **Analyzer baselines** (author probe r4, 2026-12-19, run from the OS temp dir with the J.10 hosting exactly as
  specified: `dotnet msbuild src/Ghcp/Ghcp.csproj` JSON output for the compile inputs, then a child `dotnet fsi` that
  references the SDK's own Roslyn `Microsoft.CodeAnalysis.CSharp` 5.12.0 from `<RoslynTargetsPath>/bincore`; SDK
  11.0.101, `MaxSupportedLangVersion` 15.0, `LanguageVersion.Latest` = C# 15; 265 `Compile` items (264 `src/Ghcp`
  files + `obj/.../Ghcp.GlobalUsings.g.cs`), 310 reference assemblies, 27 `Analyzer` items of which 15 are source
  generators, run through `CSharpGeneratorDriver` with the project's editorconfig options: 18 generated trees, 0
  generator diagnostics, 0 parse errors, **0 bind errors** (37 without the generators); end-to-end 16 s on win-x64).
  The sorted list of the 264 repo-relative scoped paths (`/`-separated, `\n`-joined, no trailing newline) has sha256
  `7fdea46abed785f1ce80150036a5e6c65a92db0fa0191fe8bac7bb0df0d39b7c`; the evidence records the same value from the
  implementer's re-run (Activation), so the baselines are comparable. The r3 probe (Roslyn 4.14 from the NuGet cache,
  no generators, 41 bind errors) is superseded. These are the expected results of the section J.10
  `source-literal-guard` rules on `a2763737`:
  - `issue-path-root`: exactly 3 findings, `AnthropicMessagesRequestValidator.Fields.cs:392` (`[property]`),
    `OpenAiChatRequestValidator.Fields.cs:182` and `:236` (`[name]`). The single-identifier collection argument at
    `AnthropicMessagesRequestValidator.Blocks.cs:690` (`[LegacyOutputFormatKey]`) binds to a const field and is not a
    finding. (The r2 `git grep -- src/Ghcp/Features/*Protocol` printed 0 lines because the glob matched no file; review
    r1 P1-2.)
  - `number-format` (widened rule of J.10): exactly 15 findings in 9 containing members, nothing else:
    - `ToString`: `SubagentMarkerValue.cs:98,101` (`JsNumber`), `JsonRewriteProducers.cs:472,473` (`ClampNumber`),
      `JsonRewriteStream.cs:281,282` (`TryClampNumber`): the six JS-number sites in three members;
      `CheckUsageReport.cs:107` (`ToJavaScriptExponential`), `:120` (`Number`), `ShutdownDrainTracker.cs:28`
      (constructor, `"0.###"` log text);
    - interpolation: `AnthropicMessagesRequestValidator.Fields.cs:122,126` (`ValidateNumber`),
      `OpenAiChatRequestValidator.Fields.cs:105,109` (`ValidateNumberValue`), `CopilotTokenExchanger.cs:159,165`
      (`ClampExpiresAt`);
    - listed-sink argument, `+` concatenation, boxing to `object`/`IFormattable`: 0 (2 `[LoggerMessage]` call sites
      with double arguments, `GenerativePipelineRunner.cs:241,246`, are not sinks; see the J.10 rule).
    Integer overloads (`ProxyErrorBody.cs:64` `WriteNumberValue(int)`, `JsonWireString.cs:141` `x4`) are not
    findings. Reach is proven by planted forms in a tree added to the same compilation: `StringBuilder.Append(double)`,
    `"x" + d`, `$"{d}"`, `string.Format("{0}", d)` and `Convert.ToString(d)` are each found, and an unbound
    `Missing.Value.ToString("R")` is reported as unbound.
  - `unbound`: 0 (every `path` argument element and every sink-named invocation in scope binds; constant elements
    such as `[LegacyOutputFormatKey]` are classified through `GetConstantValue`).
  - `string-literal` `max_tokens` in `Features/CopilotChatWire`: 0; the same visitor finds 8 `max_tokens` literals
    elsewhere (`CopilotMessagesWire`, `OpenAiChatProtocol`, `AnthropicMessagesProtocol`, `Kernel/JsonRewrite`).
  - `string-literal` `copilot_cache_control`/`thinking_budget` outside `CopilotChatWire`/`OpenAiChatProtocol`: 0; the
    visitor finds 9 inside them, interpolated-string text included (`CopilotChatPatchPlan.cs:286,292,298`).
  - `string-literal` ordinal `gpt-5`/`gpt5`: 0; the case-insensitive variant finds 1 (`GhcpOptionsResolver.cs:82`,
    the decision 16 warning), proving the visitor reaches interpolated and verbatim literals.
  - `string-literal` pending text `until the Chat and Responses paths exist`: 1 (`PassthroughDecision.cs:65`); the
    JSON leaf rule finds 1 fixture (`tests/Ghcp.HostTests/Fixtures/ErrorDialect/messages-unknown-model-pending.expected.json`).
  - `os-check` (symbol whose containing type is `System.OperatingSystem` or
    `System.Runtime.InteropServices.RuntimeInformation`) outside `Platform/`: 0; inside `Platform/`: 7.

## Oracle findings this contract pins (author probes 2026-12-18/19; regenerated by the implementer's generators)

**Selection** (`p1-strategy`). Image-only -> 400 (Anthropic dialect). Native when eligible (0006 rule). Else a model
advertising `/responses` -> the responses strategy (0009). Else chat, including unknown ids, models without
`supported_endpoints`, and a native model whose format carries `strict`/`description` (which then hits the chat
entry's format 400). A `claude-opus-|sonnet-|haiku-` id not in the catalog goes to chat **before** family mapping, then
the adapter maps it to the family default without checking the catalog (`claude-opus-4-1-20250805` -> upstream
`/chat/completions` `"model":"claude-opus-5.5"` even though that model is native). The same holds when the default
advertises `/responses` (review r1 probe `r3`: default `claude-opus-5.5` given `/responses` + `/chat/completions`, the
family id goes to `/chat/completions` with `"model":"claude-opus-5.5"`; the exact id goes to `/responses`): ghc-proxy
selects on the unmapped id, so a family id never reaches the responses strategy.

**Request** (`p2-request`; order: format 400 -> `service_tier` 400 -> built-in tool 400 -> per-message normalize).
- Upstream fields in `plan-builder.ts:314-331` order: `model`, `messages`, `max_tokens` (ghc-proxy always this name, `0`
  kept, no clamp), `stop` (= `stop_sequences`), `stream`, `temperature`, `top_p` (both kept together, no exclusive
  rule), `top_k` (Copilot extension, when non-null), `user` (= `metadata.user_id`), `tools`
  (`{type:"function",function:{name,description,parameters:input_schema}}`, schema not normalized), `tool_choice`
  (`none`->`"none"`, `auto`->`"auto"`, `any`->`"required"`, `tool`->`{type:"function",function:{name}}`;
  `disable_parallel_tool_use` dropped, no `parallel_tool_calls`), `reasoning_effort`/`thinking_budget` (profile),
  `stream_options:{include_usage:true}` when streaming.
- Thinking profile (Claude = resolved id starts with `claude`): `disabled` -> neither field and an
  `output_config.effort` is dropped too; no thinking + effort -> `reasoning_effort` only; `enabled`/`adaptive` (adaptive
  = budget 24000) -> `reasoning_effort` (explicit effort wins, unclamped, `max` passes; else <=8000 low, <=24000
  medium, else high) + `thinking_budget` on Claude only.
- Cache checkpoints `copilot_cache_control:{type:"ephemeral"}` on the first system message, the last tool and the
  last non-user message; client `cache_control` anywhere is dropped.
- Content: single text block -> string; several text blocks -> parts array; images -> `image_url` data URL parts
  without `detail`; empty -> `null`. User turns split in order (text before a `tool_result` flushed as a user
  message, then `role:"tool"`, later text a new user message). Assistant text/images merged into `content`, every
  `tool_use`/`server_tool_use`/`mcp_tool_use` into `tool_calls` (`arguments = JSON.stringify(input)`), assistant server
  tool results emitted as tool messages right after. `system` string/blocks and `role:"system"` messages -> system
  messages.
- **JS re-serialization** (`g7r2probe`, 2026-12-19). Wherever ghc-proxy rebuilds JSON text from a parsed value
  (`arguments = JSON.stringify(input)`, `*_tool_result` content, non-stream `input = JSON.parse(arguments)` re-emitted by
  Elysia, count_tokens `JSON.stringify` inputs) the bytes follow JS: integer-like keys (canonical array indices up to
  4294967294) first in ascending numeric order, then the other keys in insertion order (`{"b":1,"2":2,"1":3,"01":4}`
  -> `{"1":3,"2":2,"b":1,"01":4}`); numbers in shortest round-trip form with JS exponents (`1.0`->`1`, `1E2`->`100`,
  `-0`->`0`, `5e-7`, `1e+21`, `1.5e+300`, `12345678901234567`->`12345678901234568`); lone surrogates escaped
  (`\ud800`), U+2028/U+2029 raw. ghcp reproduces these bytes (section J.4).
- Lossy flattenings: user `document` -> `[document attachment omitted: <source.type>]`; `search_result` ->
  `[search result]\nTitle: ..\nSource: ..\nContent:\n..` (content parts trimmed and joined with `\n`, section omitted
  when empty); `tool_result` documents inline text (`[document]\n<trim>`), refs as `[document: <ref>]`;
  `tool_reference` -> `[tool reference: <name>]`; `*_tool_result` content JSON-stringified; `thinking`/
  `redacted_thinking` omitted; `tool_result.is_error` dropped; system `tool_addition` (reference only) dropped, a
  message left empty removed; `tool_removal` -> `[tool removed: <server>/<name>]`; block `citations`/`cache_control`
  dropped; unknown top-level keys (`context_management`, `container`, `mcp_servers`, `output_config` keys other than
  `format`/`effort`, top-level `citations`) dropped. ghc-proxy records none of these (`getLastIssues()` has no consumer).
- 400s: format -> `invalid_request_error`, `param:"output_config.format"`, `code:"unsupported_output_config_format"`;
  `service_tier` (any value) -> `{"type":"error","error":{"message":"Anthropic service_tier cannot be translated to Chat Completions.","type":"translation_error","code":"unsupported_service_tier"}}`
  (no `param`); built-in/toolset tool -> `Anthropic built-in/toolset "<type|name|unknown>" cannot be translated to
  Chat Completions.`, `code:"unsupported_server_tool"`; `tool_addition` with `definition` -> ``A mid-conversation tool
  definition cannot be translated; declare the tool in `tools` instead.``, `code:"unsupported_tool_addition_definition"`.
  A legacy `output_format` is silently dropped by ghc-proxy on this path.
- Headers: Chat rules, not Messages rules: `X-Initiator` from turns (any assistant or tool turn -> `agent`, else
  `user`) overridden by the interaction type; `X-Interaction-Type` always (defaulted from the initiator);
  `X-Interaction-Id` client value or a new UUID; context headers as Chat; `editor-version` as every Copilot call;
  `copilot-vision-request` when any message, tool messages included, has an `image_url` part; no `anthropic-beta`,
  no `anthropic-version`.

**Non-stream response** (`p3-nonstream`). `{id: upstream id, type:"message", role:"assistant", model: upstream model,
content, stop_reason, stop_sequence:null, usage}`; choices sorted by `index`, first taken; content order thinking
(`reasoning_text`, no `signature`) -> text -> `tool_use`; `""`/`null` content -> `[]`; tool `arguments` parsed with
`JSON.parse` (failure or `""` -> 502 `Invalid upstream tool arguments for tool "<name>"`; `[1]` accepted) and
re-emitted with JS serialization; content parts: data-URL image -> text `[unsupported image content omitted: <mt>]`,
other image -> 502; zero choices -> 502 `Upstream response contained no choices`. Response-side failures are
`{"type":"error","error":{"message":..,"type":"error"}}` (no `code`). Stop map `stop`->`end_turn`,
`length`->`max_tokens`, `tool_calls`->`tool_use`, `content_filter`->`refusal`, `null`->`null`, other -> key absent.
Usage `input_tokens = prompt - cached`, `output_tokens = completion`, `cache_read_input_tokens` present iff
`cached_tokens` is defined (0 included), never `cache_creation_input_tokens`, missing usage -> zeros. `stream:false` +
body without `choices` -> ghc-proxy treats it as a stream: `200 text/event-stream` with one `api_error` event.

**Stream** (`p4-stream`). Data only (`event:`/`id:`/comments ignored); `[DONE]` ends reading; empty data skipped;
others `JSON.parse`d. `message_start` on the first chunk with non-empty `choices` (usage from that chunk, else zeros,
`output_tokens:0`); usage-only chunks update the last usage only; only the lowest-index choice; per delta
`reasoning_text` -> `content` -> `tool_calls` -> `finish_reason`; thinking/text blocks close each other; tool lanes per
`tool_calls[].index`, started only once both `id` and `name` arrived (earlier argument fragments buffered and flushed
as one `input_json_delta`, bytes unchanged), never-started lanes dropped silently; text after a tool opens a new block
while the tool block stays open (non-monotonic `content_block_stop` order, e.g. 0,2,1,3); `finish_reason` closes all
blocks (thinking, text, tool lanes by index) and defers `message_delta` to done; content after finish opens a new
block; `message_delta {delta:{stop_reason, stop_sequence:null}, usage?}` (usage key absent when none) +
`message_stop` on `[DONE]` or EOF; only `[DONE]` (no `message_start`) or `stream:true` + JSON body -> 200, empty body,
no content type; no `ping`; mid-stream failure -> one `event: error`
`{"type":"error","error":{"type":"api_error","message":M}}` with `M` = `Upstream streaming request timed out. Please
retry.` (timeout) or `An unexpected error occurred during streaming.`, nothing else (open blocks not closed); a bad
JSON frame -> the same error; client abort -> nothing. Framing `event: <type>\ndata: <json>\n\n`;
`text/event-stream`, `no-cache`.

**Upstream errors** on this path: 0006's `throwUpstreamError` rule with default message `Failed to create chat
completions`, Anthropic dialect; `stream:true` + upstream non-2xx -> JSON error, not SSE.

**count_tokens** (`p6-count`). Routes `/v1/messages/count_tokens[/]`; schema = Messages with optional `max_tokens`,
`param:"anthropic.messages.count_tokens"`; marker strip as ingest; no upstream call. Model: `rewriteModel` (dash/dot)
-> `requestedModel`; built-in tools split off (`browser_toolset_20260801` 7550 and `computer_toolset_20260801` 4590
calibrated, others uncalibrated); count payload = `toTokenCountPayload` (Chat plan without `stream_options` and
`copilot_cache_control`; `service_tier` still 400; **no** format 400); the family-mapped id must be in the catalog,
else `400 invalid_request_error`, `param:"model"`, `The selected model could not be resolved.`. `getTokenCount`:
encoding `capabilities.tokenizer || o200k_base` (unknown -> o200k); non-assistant messages count as input, assistant
as output; per message 3 + tokens of every string value (incl. `role`, `tool_call_id`) + 1 if `name` + tool calls
(`init` + enc(JSON of the call) each, +12) + content parts (data-URL image 1000, `detail:low` 85, other URL enc+85);
+3 priming; tools: per tool `init` + enc(`name:description` without trailing period) + parameter rules (properties +3,
each property +3 + enc(`key:type:desc`), enum -3 then +3+enc per value, other keys enc(`k:v`) with `v` JSON-stringified
when not a string), +12 total; `init` 10 for ids `gpt-3.5-turbo`/`gpt-4`, else 7. Uncalibrated built-ins add enc(JSON
of them). Function tools present and not (`anthropic-beta` starts with `claude-code` and some name starts with
`mcp__`) -> + overhead by family of `requestedModel` (claude 346, gpt 346, grok 480, other 0). Then
`round((input+output) * factor)` (claude 1.15, grok 1.03, gpt 1.10, other 1; `Math.round`, .5 up) + calibrated
built-ins. Response `{"input_tokens":N}`. Probe values: `gpt-4.1` "hello" 9; `gpt-4` (cl100k) 15; Claude system + enum
tool 480; `claude-code` beta + `mcp__` tool 77, without beta 475; image + text 1110; assistant turns 81; browser
toolset 7559; `web_search` built-in 35; function + computer toolset 5057; grok no endpoints 8. Every token count
that passes through `JSON.stringify` depends on JS serialization (section J.4).

## Scope

### A. Canonical IR and buffer ownership (`Kernel/Conversation`, `GenerativePipeline`)

- `Kernel/Conversation` gets the section 3 types **that this goal's adapters read or write** (request, turn, the part
  union members text/image/document/search result/tool call/tool result/reasoning/tool addition/tool removal/tool
  reference, function and built-in tool declarations, tool choice, generation, reasoning, output format, streaming,
  metadata, client context, extensions, response, stop reason with an `Unmapped` member that encoders write as an
  absent key, token usage, stream event, and the slice/owned text type), named as below. Members only Responses needs
  (`Compaction`, `Continuation`, `Custom` tools, `OpaqueCarrier`) land with 0009; the outline stays the target.
- **Type names.** All `Kernel/Conversation` types carry a `Conversation` prefix so they stay unique repo-wide under
  `naming-guard` R2, which counts nested types (`NamingGuard.fs:218-239`; `CSharpDeclarations` records `IsNested`, R2
  does not filter on it):
  - `ConversationText` (the section 3 `JsonText`; slice/owned modes as specified; `Ghcp.Kernel.JsonText.JsonText`
    already exists and is not renamed, so 0005/0006/0008 code does not churn);
  - `ConversationRequest`, `ConversationTurn`, `ConversationPart`, `ConversationResponse`, `ConversationStreamEvent`;
  - `ConversationReasoning`, `ConversationOutputFormat`, `ConversationToolChoice`, `ConversationToolDeclaration`,
    `ConversationGeneration`, `ConversationStreaming`, `ConversationMetadata`, `ConversationClientContext`,
    `ConversationExtensions`, `ConversationStopReason`, `ConversationTokenUsage`.

  Union members carry a kind suffix that is unique across unions: `ConversationPart.TextPart`, `.ImagePart`,
  `.DocumentPart`, `.SearchResultPart`, `.ToolCallPart`, `.ToolResultPart`, `.ReasoningPart`, `.ToolAdditionPart`,
  `.ToolRemovalPart`, `.ToolReferencePart`; `ConversationOutputFormat.TextFormat/JsonObjectFormat/JsonSchemaFormat`;
  `ConversationToolDeclaration.FunctionTool/BuiltinTool`; stream events end in `Event`
  (`ConversationStreamEvent.TextDeltaEvent`, ...). `ConversationToolChoice` and `ConversationStopReason` are enums or
  closed records whose nested names are unique repo-wide. canonical-ir.md sections 3 and 6 get the mapping table
  (outline name -> type name) in this PR; fixture `json-text-escapes` (canonical-ir.md:89) becomes
  `conversation-text-escapes`; aot-and-dependencies.md:503 (`JsonText` escapes) and slice-map.md are updated. `gate`
  (`naming-guard`) is the check.
- **`RequestBufferLease`** (`IDisposable`, pooled, generation-stamped). `MessagesHandler` and
  `ChatCompletionsHandler` stop renting; the runner rents once per exchange and disposes once after the response is
  committed (canonical-ir.md section 3). `ConversationText` slice reads and decoders check the lease generation **in
  every build** (one integer compare) and throw `ObjectDisposedException` after release, so the use-after-release test
  runs under Release and `test --aot` (design edit: "debug builds" wording replaced). Applies to Chat, Messages and (if
  merged) Responses.
- Decoders accept frames split across `PipeReader` segments (`SseFrameReader` linearizes, as 0006).

### B. Wire selection (`WireSelection` slice: `WireSelector`, `CopilotFidelityTable`, `SemanticFieldList`, `IgnoredFieldList`)

- `WireSelector.Select(clientProtocol, RequestFacts, ModelProfile) -> WireSelection` implements fidelity rules 1-6 for
  the wires that exist. For a Messages client, in ghc-proxy's order:
  1. image-only -> 400 (unchanged, `RejectImageOnly`);
  2. native eligible (0006 rule, `PassthroughDecision.cs:69-76`, unchanged; family-mapped ids keep
     `messages-family-native`) -> `CopilotMessages` passthrough-patched;
  3. the request's model resolved with `ModelResolutionReason.Exact` or `Normalized` advertises `/responses` ->
     **narrowed pending 400** until 0009 (operator Q2, 2026-12-18): `400 invalid_request_error`, `param:"model"`,
     `Messages for this model are not supported until the Responses path exists (Goal 0009).` Delta
     `messages-non-native-pending` is renamed `messages-responses-pending` and narrowed to this case. **No temporary
     Chat route** for these models, even when they also advertise `/chat/completions`. With an `output_config.format`
     the same pending 400 applies (ghc-proxy would take the responses path, not the chat format 400). A `Family`
     resolution that is not native-eligible goes to step 4 (chat, mapped id) even when its default advertises
     `/responses`: ghc-proxy selects on the unmapped id, which is absent from the catalog (probe `r3`). **P1-4
     resolution: behaviour changed to parity, no new delta.** Operator Q2 covers models ghc-proxy routes to
     `/responses`; it never routes a family id there, so chat for that id is ghc-proxy's own route, not the temporary
     Chat route Q2 forbids;
  4. otherwise `CopilotChat`, tier `translated`: with an `output_config.format` -> ghc-proxy's format 400 (unchanged
     text, `FormatNotSupportedMessage`); else the chat path. This includes unknown ids, models without
     `supported_endpoints`, chat-only models and a family-mapped id whose default is not native-eligible, not in the
     catalog, or advertises `/responses` (forwarded with the mapped id, as ghc-proxy does).
  For a Chat client the selector returns `CopilotChat` passthrough-patched (0005 behavior, `PassthroughDecision.cs:18-59`).
- `PassthroughDecision` becomes the selector's tier output (no second decision function); `NonNativePendingMessage`
  is deleted. `ClaudeFamilyRoutingPinTests` keeps its 20 native rows unchanged; its 16 `pending-400` rows all become
  `chat` (mapped id upstream; there is no `responses-pending` category for family rows, because ghc-proxy never sends
  a family id to `/responses`), regenerated from ghc-proxy (section I) with the expected ghcp route **derived** in the
  test from `ghcProxyPath` and the delta list, never typed by hand. The regenerated oracle includes at least one row
  whose default advertises `/responses` (the `r3` shape).
- **`messages-family-native` stays** (operator 2026-12-18). The switch to chat for a mapped model requires "a test
  against real catalog behavior showing native fails"; no such test can run here (loopback only, no live probe), so
  0007 adds none. If an owner probe later shows a failure, the switch is one dated `CopilotModelQuirks` entry plus
  fixture in its own goal.
- `SemanticFieldList` (fidelity rule 6, `Unsupported` -> 400 before dispatch) seeded with ghc-proxy's explicit
  rejects on this path: `service_tier`, built-in/toolset tools, `tool_addition.definition`, structured output on Chat.
  Each entry: reason + ghc-proxy file:line. `IgnoredFieldList` (`Lossy(lossy_field_ignored:<path>)`, counted, not
  rejected): every key the normalizer drops (`context_management`, `container`, `mcp_servers`, `output_config.*` other
  than `format`/`effort`, top-level `citations`, `metadata.*` other than `user_id`,
  `tool_choice.disable_parallel_tool_use`, block `citations`, `cache_control`, `thinking`/`redacted_thinking` history,
  `is_error`, ...), plus every further key the corpus (section H) shows. Any decoded field on neither list and not
  mapped by the encoder fails a CodecTests completeness check (the decoder's known-field set equals mapped +
  semantic + ignored). The three sets are typed tables in code (no prose list); the test compares them as sets.
- Legacy `output_format` is upgraded first (0006 op 0) and therefore reaches the chat path as a format, which is the
  format 400; ghc-proxy silently drops it there. Recorded under `legacy-upgrade` (client).

### C. `AnthropicMessagesProtocol` decoder and encoders

- `AnthropicMessagesRequestDecoder`: validated bytes -> `ConversationRequest` (after the 0006 validator and the marker
  strip semantics of 0006 op 1, applied in the decoder; ingest marker context unchanged). One forward
  `Utf8JsonReader` pass; strings as `ConversationText` slices, synthesized text owned. Tool `input` and
  `input_schema` subtrees of any depth up to the validator's 1024 limit are held as raw slices; `input` is converted
  to `arguments` only through the JS serializer (section J.4).
- `AnthropicMessagesResponseEncoder` (IR -> Anthropic JSON) and `AnthropicMessagesStreamEncoder`
  (`ConversationStreamEvent` -> Anthropic SSE) reproducing the pinned shapes, including key absence rules
  (`stop_reason` unmapped, `usage` absent in `message_delta`), the non-monotonic block stop order, and the error event.
- Lossy effects (`lossy_tool_result_error_flag_dropped`, `lossy_thinking_omitted_from_prompt`,
  `lossy_interleaving_flattened`, `lossy_system_tool_removal_flattened`, `lossy_tool_reference_flattened`,
  `lossy_search_result_flattened`, `lossy_document_flattened`, `lossy_multiple_choices_ignored`,
  `lossy_field_ignored:<path>`) are counted in `PatchOutcome.Effects` (existing delta `lossy-counted`; ghc-proxy
  records them nowhere).

### D. `CopilotChatWire` encoder, decoders and shared shaping

- `CopilotChatRequestEncoder`: IR -> Chat bytes with the pinned field mapping, except decision 15: the output limit is
  always `max_completion_tokens` (existing delta `chat-token-field`, whose row already names the Messages -> Chat
  mapping). `top_k` is emitted (Copilot extension, parity) although the Chat **client** protocol rejects it.
- **`user` (decision 15 check).** `user` (= `metadata.user_id`) is emitted as ghc-proxy does. The OpenAI Chat
  reference (developers.openai.com, fetched 2026-12-19 by review r1) says "This field is being replaced by
  `safety_identifier` and `prompt_cache_key`" without a deprecation tag, so it stays off the deprecated-field list.
  canonical-ir.md section 4 gets this dated note. The implementer re-fetches the reference before merge and records
  the date; if it is then tagged deprecated, the action is `upgrade` -> `safety_identifier` (named delta).
- **`DeprecatedFieldFixtureTests`** (CodecTests) parses with STJ every `Fixtures/AnthropicToChat/**/*.out.chat.json`,
  every corpus `*.out.chat.json` and `bench/scenarios/s5/upstream.chat.json`, and asserts that the root object has no
  `max_tokens` member and that `max_completion_tokens` is present whenever the input had `max_tokens`. 0005b's
  `deprecated-field-guard` (not on `main`; `.harness/deprecated-fields.json` does not exist) supersedes it when it lands.
- **One implementation of Copilot chat shaping** (decision 6): the thinking profile, cache checkpoints,
  `stream_options`, initiator inference, interaction defaults, `X-Interaction-Id` generation and vision detection are
  extracted from `CopilotChatPatchPlan.Build` / `InitiatorResolution.BuildChatHeaders` into named members called by
  both the passthrough plan and the encoder. Proof: for each shared member, one mutation turns at least one 0005 chat
  passthrough fixture **and** one Messages -> Chat fixture red (listed per member in the evidence).
  `source-literal-guard` rule `chat-extension-literal` (section J.10) pins that `copilot_cache_control` and
  `thinking_budget` string literals occur only in `CopilotChatWire` and `OpenAiChatProtocol` (the 0005
  scanner/validator read the client field).
- `CopilotChatResponseDecoder` (JSON -> `ConversationResponse`) and `CopilotChatSseDecoder` (frames ->
  `ConversationStreamEvent`, per-lane tool-argument buffering) with the pinned rules.
- Translation failures: request side -> `ProxyErrorKind.TranslationFailure` (exists, `ProxyErrorKind.cs:11`), 400,
  `type:"translation_error"`, `code:<kind>`, no `param`; response side -> 502 `type:"error"`, no `code` (parity;
  canonical-ir.md section 3 table edited). `stream:false` + 2xx body without `choices` -> 500 `type:"error"` in the
  Anthropic dialect (delta `messages-chat-no-choices`, client, `exclude`; the 0005 `chat-response-no-choices`
  choice), instead of ghc-proxy's 200 SSE error.
- Upstream non-2xx, timeout, connection failure: the 0006 mapping with `Failed to create chat completions`.

### E. Runner (translated tier)

- `ExecuteMessagesAsync` branches on the selector: native (0006, unchanged) or translated: decode -> encode -> dispatch
  `chat/completions` with the chat headers -> decode response/stream -> encode Anthropic. `PatchOutcome` carries the
  selection, tier `translated`, effects. The runner file stays <= 800 lines (protocol partials,
  `GenerativePipelineRunner.<Protocol>.cs`).

### F. `POST /v1/messages/count_tokens` (`MessagesCountTokens` slice; Part B)

- `MessagesCountTokensEndpoint` maps `/v1/messages/count_tokens` and its trailing-slash form; the 0006 validator in
  count mode (`max_tokens` optional, `param:"anthropic.messages.count_tokens"`); Anthropic dialect; no upstream call.
  `/v1/messages/count_tokens` joins the ordinal generative path list (`src/Ghcp/Hosting/GhcpApplication.cs:141-142`) so case variants
  get ghc-proxy's answer. Expected (review r1 probe, regenerated by the implementer with `createServer`):
  `/V1/MESSAGES/COUNT_TOKENS` and `/v1/messages/count_tokens//` both answer 404
  `{"error":{"message":"Unknown endpoint. Check the request path.","type":"not_found_error"}}`.
- Counting over the decoded `ConversationRequest` through the Chat request encoder in token-count mode (no
  `stream_options`, no `copilot_cache_control`), so there is no second Anthropic counting path; the formula, constants,
  built-in split, `claude-code`/`mcp__` rule, overheads and factors exactly as pinned; family by `requestedModel`
  (dash/dot result before family mapping); the model for counting is the Messages-scope resolution, and
  `Model == null` -> the unknown-model 400. `service_tier` -> the translation 400; a format is counted, not rejected.
  Every `JSON.stringify` input of the formula goes through the JS serializer (section J.4).
- **Tokenizer (D3).** First choice `Microsoft.ML.Tokenizers` + `.Data.O200kBase` + `.Data.Cl100kBase` (row exists in
  aot-and-dependencies.md:29). Gate: 0 IL2xxx/IL3xxx warnings on all three RIDs and token-id equality with
  `gpt-tokenizer` on the generated corpus oracle. Any AOT warning or mismatch switches to the in-repo `TiktokenRanks`
  reader over embedded rank files (data, LOC-exempt); no suppression. Loaded lazily on first count. Other encodings
  fall back to o200k with an effect (existing delta `tokenizer`). The published binary-size delta per RID is
  recorded (before/after file length of the published executable).

### G. Chat SSE field rule (Part B)

ghc-proxy parses every chat upstream stream with `fetch-event-stream` (`copilot-client.ts:30,263-265`). `CopilotChat`
switches to `SseFieldRule.FetchEventStream` for both the passthrough (`CopilotChatResponseShaper.cs:58`) and the
translated path (the rule is per wire), closing the 0006 follow-up (`briefs/follow-ups.md:4`).
`StreamUsesSpecFieldRuleForChat` is updated, not deleted, to the generated ghc-proxy output and renamed for the new
rule. Edge cases pinned with generated oracle fixtures through the 0005 chat passthrough and the new decoder:
`data:  {..}` (whole whitespace run), `data:\u00A0[DONE]`, bare `data` line ignored, ` data:` ignored,
`data: [DONE] ` with a trailing space (not the done marker in ghc-proxy: `JSON.parse` fails -> unprojectable on
passthrough, error event on translated), data-less `retry`/`id` events (0006 r1 P3-1). 0005 chat fixtures stay green
or carry a regenerated oracle.

### H. Corpus (Part A; operator Q1 2026-12-18, Q3 2026-12-19)

**Production.** No human capture. Claude Code runs headless against a loopback-only capture server. Capture is
Linux-only with enforced no-egress (operator Q3); there is no Windows/macOS or env-var-only path.
- **Capture server.** `tools/Ghcp.MockUpstream` gains a `--messages-script <file>` mode: it binds `127.0.0.1` only,
  answers `POST /v1/messages` (stream and non-stream, Anthropic SSE) and `POST /v1/messages/count_tokens` from a
  committed response script (tool_use turns for the scripted tool steps, then `end_turn` text), and records every
  request body and path through `MockCaptureWriter`. Every other path answers 404 and is recorded as an unserved
  request. No upstream, no ghcp in between, so the bodies are the client's own.
- **Install (separate step, network on).** The pinned CLI is installed while network is available, preferably in the
  `install` job of a GitHub Actions workflow `.github/workflows/corpus-capture.yml` on `ubuntu-24.04`:
  `npm install --global --ignore-scripts @anthropic-ai/claude-code@<pinned version>` into a job-local prefix against
  the default public registry (no registry change is ever committed; this host cannot reach registry.npmjs.org, which
  is why install runs in Actions). The job writes `cli-install.json` (package name, version, `npm` integrity value of
  the installed tarball, `claude --version` line) and uploads the prefix plus that file as an artifact. The install
  job runs `claude --version` from the installed prefix after `--ignore-scripts`; if that fails, the version is
  unusable and is reported (no install scripts are ever enabled). A host that can reach the registry may run the same
  step locally as `dotnet fsi build.fsx corpus-capture --install-only`.
- **Capture (separate step, network denied).** The `capture` job (same workflow, `needs: install`, `ubuntu-24.04`)
  downloads the artifact, restores and builds the mock with network, then runs
  `dotnet fsi build.fsx corpus-capture --cli <prefix>/bin/claude --out <dir>` inside a network namespace with only
  `lo` up, dropped to the runner's non-root uid exactly as the `egress-deny` job does: `sudo unshare --net -- sh -c
  'ip link set lo up; exec setpriv --reuid=<uid> --regid=<gid> --init-groups -- env -i PATH=<path> HOME=<scratch>
  ... dotnet fsi build.fsx corpus-capture ...'`, passing `PATH` (with the installed prefix's `bin` and the `node` the
  CLI needs) the way `ci.yml:130` passes `PATH="$3"`. A local run is equivalent only on Linux with the same `unshare --net` + `setpriv` shape, or in
  a container started with `--network none` as a non-root user (`--user <uid>:<gid>`), with the mock inside it.
- **Driver.** `.harness/CorpusCapture.fs` (not part of `gate`) refuses to capture unless all of these hold, each
  checked through an API, not by parsing command output: `OperatingSystem.IsLinux()` (F# harness code; `platform-guard`
  scans `.cs` files only), effective uid != 0 (`Environment.IsPrivilegedProcess` is false),
  `NetworkInterface.GetAllNetworkInterfaces()` lists only loopback interfaces in the `Up` state, and a TCP connect to
  `192.0.2.1:9` fails within 500 ms. It writes the enforcement record `{method: "unshare-net"|"container-network-none",
  uid, interfacesUp, egressProbe: {target, result, elapsedMs}}`. It creates a scratch project and a fresh Claude
  config directory in the OS temp dir with synthetic files only, starts the capture server, and runs each scripted
  prompt as `claude -p <prompt> --output-format json` with `ANTHROPIC_BASE_URL=http://127.0.0.1:<port>`, a dummy
  non-secret API key value generated at run time, `CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC=1`, `DISABLE_TELEMETRY=1`,
  `DISABLE_AUTOUPDATER=1`, and no inherited proxy variables. Any recorded request to a path the script does not serve
  fails the run and lists the path. It records the exact `claude --version` line and checks that it equals the
  `cli-install.json` version.
- **Trigger.** `corpus-capture.yml` is `on: workflow_dispatch` only (input: CLI version), `permissions: contents:
  read`, and uploads the redacted corpus as an artifact that the implementer commits; it is not a per-PR job and has
  no `push`/`pull_request` trigger. `workflow-guard` covers it as any workflow (SHA-pinned actions, permissions,
  telemetry, setup-dotnet pin). The harness command is the same code path for a local Linux run. A skeleton of the
  workflow lands first in a separate precursor PR (`chore: add corpus capture workflow`), because `workflow_dispatch`
  is offered only for workflows on the default branch; the real run is then dispatched with `ref: <goal branch>`, so
  GitHub uses the workflow file and `build.fsx corpus-capture` from the goal branch and the precursor needs only a
  working skeleton. The goal PR commits the artifact. If the precursor cannot merge first, the capture is a local
  Linux run with one of the two recorded methods above. Evidence: when `workflowRunId` is non-null, the evidence links
  the run and its uploaded capture log; when it is null (local run), the evidence includes the driver's full stdout
  with the four API check results, because `enforcement` is self-reported and `corpus-guard` can only check that it is
  present and consistent.
- **Scripted prompts** (committed `tests/Ghcp.CodecTests/Fixtures/Corpus/capture/prompts.json`, non-sensitive text
  only; the capture server's response script is `Fixtures/Corpus/capture/response-script.json`; both sit inside the
  `corpus-guard` scan, since prompt text is committed content too) cover at least: plain question;
  tool use (Read, Write, Edit, Bash, Grep, Glob over the scratch project, single and multi-step); parallel tool calls;
  tool error results; thinking (`MAX_THINKING_TOKENS` set and an "think hard" prompt); images (a synthetic PNG read
  through the Read tool and one passed in the prompt); long context (a >= 200 KB synthetic file read in chunks);
  subagent-style calls (Task/Agent tool spawning a sub-conversation); the model ids Claude Code sends by default
  (family ids) and explicit `--model` ids from the mock catalog (`claude-sonnet-5` chat-only, `claude-opus-5.5`); the
  startup and quota probes and any `count_tokens` calls Claude Code makes on its own.
- **Redaction.** The capture environment is synthetic, so redaction is value substitution, not pattern matching:
  `HOME` and the Claude config dir point into the scratch temp root; the scratch repo has `user.name=user`,
  `user.email=user@example.invalid` and no remote; `USER`/`LOGNAME` are `user` in the `env -i` environment. The F#
  redactor streams each recorded body through `Utf8JsonReader` -> `Utf8JsonWriter`
  (`JavaScriptEncoder.UnsafeRelaxedJsonEscaping`). Number, literal and untouched string tokens are copied with
  `WriteRawValue` of their original bytes. Only a string token whose decoded value contains one of the run-time values
  (scratch root, temp root, real home, real user name, machine name, generated dummy key) is rewritten, by ordinal
  replacement with `/workspace/project`, `/home/user`, `user`, `host.invalid` or `REDACTED`. A `source.data` leaf of
  an image block is replaced with the fixed 1x1 PNG. Scratch-repo git SHAs (the driver reads them from the scratch
  repo through `git rev-list --all`, run as a process whose stdout is a list of SHAs, one per line, validated with
  `Convert.FromHexString`) are run-time values too and are replaced with one fixed 40-hex value; they are synthetic,
  and without this the `blob` class (fail-closed) would flag them. The prose step (next bullet) runs in the same pass.
  The capture-time check parses the redacted output with `JsonDocument` and fails if any decoded string leaf still
  contains a run-time value; the values are never committed. A redactor unit test asserts that a body with no run-time
  value and no prose pointer comes out byte-identical. `redactionRules` in the manifest lists: run-time value
  substitution, image data, scratch git SHAs, prose filler.
- **Synthetic edge cases** (`tests/Ghcp.CodecTests/Fixtures/Corpus/messages/synthetic/`, produced by
  `docs/evidence/0007-canonical-ir-chat-translation/probes/generate-synthetic-corpus.ts` under the provenance rule of
  section I, inputs only): subagent
  marker variants, compact summary turn, `search_result`/`document`/`tool_reference` blocks, `mcp_tool_use`/
  `server_tool_use` history, `service_tier`, built-in/toolset tools, `tool_addition`/`tool_removal`,
  `context_management`, `container`, `mcp_servers`, legacy `output_format`, `metadata.user_id`, `top_k`,
  `disable_parallel_tool_use`, cache_control on every block kind.
- **Layout.** Every corpus path is under `tests/Ghcp.CodecTests/Fixtures/Corpus/`: `capture/prompts.json`,
  `capture/response-script.json`, `capture/scratch-vocabulary.json`, `messages/{claude-code,synthetic}/<case>.json`,
  `count_tokens/claude-code/<case>.json`
  (they also feed section F), and `corpus-manifest.json`. No README: the single home of provenance is the manifest:
  `{ producer, cliPackage: {name, version, integrity}, captureDate, os: "linux", rid, enforcement: {method, uid,
  interfacesUp, egressProbe}, workflowRunId | null, promptsSha256, redactionRules, prose: [{file, pointer,
  originalSha256, originalBytes}], counts: {<folder>: n}, files: [{path, sha256}] }`. `workflowRunId` is non-null
  whenever the workflow path is used.
- **Corpus guard.** `corpus-guard` (`.harness/CorpusGuard.fs`, registered in `GuardRegistry.fs` and `Gate.fs`, group
  `guards`) does two things.
  1. **Manifest check** (operator Q3). It parses `corpus-manifest.json` with STJ and fails
     (`corpus-guard.manifest`) unless: `producer` is non-empty and contains `cliPackage.version` as a whitespace-
     separated token of the parsed string; `os` is `linux` and `rid` starts with `linux-`; `enforcement.method` is
     `unshare-net` or `container-network-none`; `enforcement.uid` is a positive integer; `enforcement.interfacesUp`
     is exactly `["lo"]`; `enforcement.egressProbe.target` is `192.0.2.1:9` with `result` in {`unreachable`,
     `timeout`, `refused`}; `promptsSha256` equals the SHA-256 of `capture/prompts.json`; `files` names every file under
     `Fixtures/Corpus/**/claude-code/` exactly once with a matching sha256 (a hand-edited capture fails); `counts`
     equals the per-folder file counts; and `prose` is non-empty when any `claude-code/` file has a `system` or
     `tools` member.
  2. **Prose check** (operator Q4; `corpus-guard.prose`). For every `claude-code/` file, parsed with `JsonDocument`:
     every leaf at the prose pointers (defined in "Prose replacement" below) (`/system`, `/system/<i>/text`, `/tools/<i>/description`, and every
     `description` member under `/tools/<i>/input_schema`) must consist only of the filler sequence (checked by
     comparing the decoded string with the filler of its own length), must have a `prose` manifest entry with that
     `file` and `pointer`, and its UTF-8 byte length must equal the entry's `originalBytes`; and every `prose` entry
     must point at an existing leaf. Any other string leaf in a `claude-code/` file longer than 200 UTF-8 bytes is a
     finding (`corpus-guard.prose-unlisted`) unless it is filler, equals a string of `capture/prompts.json` or
     `capture/response-script.json` (parsed with STJ), or is `tool_result` content **whose every token is in the
     scratch vocabulary**. The driver generates every synthetic scratch file and every scripted Bash command output
     from `capture/scratch-vocabulary.json` (committed; non-prose words chosen by the generator, plus digits). The token
     split of the content check is reused; a token is allowed if it is a vocabulary word (ordinal equality), a number
     (`Double.TryParse`, invariant culture), a path whose segments start with `/workspace/project`, or filler. A
     `tool_result` leaf over 200 bytes with any other token is a finding (`corpus-guard.prose-tool-result`), because
     Claude Code injects its own text into tool results (reminders appended to Read results, tool error and denial
     messages, truncation notices, Task/Agent result wrappers). So client-injected text inside `/messages` and any new
     prose-carrying member fail closed until the redactor covers them. The redactor applies the same classification
     inside the sandbox: a user-turn text block that is not a scripted prompt, and a `tool_result` text block that
     fails the vocabulary test, are prose and get same-length filler with a `prose` entry, so client-injected
     reminders and wrappers never leave the sandbox.
  3. **Content check.** It reads every file under `tests/*/Fixtures/Corpus/`. Any file that is not JSON fails
     (`corpus-guard.non-json`). Every file is parsed with `JsonDocument`,
     and the walker visits every property name and string leaf with its JSON Pointer, after JSON unescaping, so
     `\u0040` and `\\Users\\` are seen decoded. Each decoded leaf whose first non-space rune is `{` or `[` and that
     parses as a JSON object or array with `JsonDocument` is walked recursively (every leaf of the inner document,
     to any depth), so doubly escaped nested JSON is seen decoded too; the leaf is also scanned as text. Leaves are
     split into tokens at Unicode whitespace and the delimiters ``"'`()<>[]{},;=|`` by an F# scanner over `Rune`s (no
     regex); each token is then trimmed of trailing `.`, `:`, `!`, `?`. Every token goes through **all** classifiers
     (not first match), on the token and on each `@`-split and `:`-split part:
     1. `Uri.TryCreate(token, UriKind.Absolute)`, and `Uri.TryCreate("ssh://" + token)` when the token has the form
        `<user>@<host>:<path>` (the scp-style `git@<host>:org/repo` form): when `Uri.Host` is non-empty, the host must
        be in {`localhost`, loopback literals, `host.invalid`, `example.com|org|net|invalid`}, or the token fails
        `corpus-guard.host`; `userinfo` must be empty, `user` or `git` with an allowed host. A token with an empty host
        (for example `TODO:fix` or `corp.net:8080`, which `Uri.TryCreate` accepts with a scheme and no host) is not a
        host finding; its `:`-split parts are classified (already required). Bare DNS names without a scheme or `@`
        are not classified; they are covered by the redactor's machine-name substitution and, after Q4, by filler.
        Self-test plants a token shaped like the capture host's `Environment.MachineName` inside a `tool_result` and
        asserts the redactor replaces it (`PASS corpus-guard.machine-name`).
     2. `MailAddress.TryCreate` on the trimmed token: the address must be `user@example.invalid`
        (`corpus-guard.email`).
     3. Path segments (split on `/` and `\`, with leading backticks and quotes removed): a segment sequence
        `[<drive>:] Users <x>`, `home <x>` with `x != user`, or `root` at the start fails (`corpus-guard.home-path`).
     4. Credentials: a token whose ordinal prefix is in the typed table (Anthropic, OpenAI, GitHub, AWS prefixes, built
        by concatenation so no credential-shaped literal is committed) fails (`corpus-guard.key-prefix`). So does a
        token that splits on `.` into three parts that all base64url-decode, where the first part decodes to a JSON
        object with an `alg` member (`corpus-guard.jwt`). So does any JSON member named `authorization` or `x-api-key`
        (any case) whose value is not `REDACTED` (`corpus-guard.auth-header`).
     5. Opaque blobs: a token of 32+ chars that `Convert.TryFromBase64String` or `Convert.FromHexString` accepts fails
        (`corpus-guard.blob`), unless its JSON Pointer ends in `/source/data` and the decoded bytes are the fixed
        1x1 PNG.

  No gitleaks (no external binary, no regex rule set). `build.fsx self-test` plants one hit per class in a temp copy
  of the corpus, one plant per content class JSON-escaped (`\u0040`, `\\Users\\`) to prove decoding, plus the
  separator plants of review r2 P2-4 (a backtick-quoted home path, a `url=` host, an email followed by `.`, a
  `git@<host>:` form, a doubly escaped email inside nested JSON), plus one manifest plant per field
  (`enforcement.method` = `env-flags`, `os` = `windows`, `uid` = 0, `interfacesUp` with `eth0`, `producer` without
  the version, a capture byte edited), plus prose plants (one system text character changed off the filler, a `prose`
  entry removed, a 201-byte unlisted string leaf, an `originalBytes` mismatch); each asserts `FAIL`, and the clean tree
  asserts `PASS corpus-guard.clean`.
- **Tests replay the committed corpus offline** (no `claude`, no network). `CorpusTests`: each request runs through
  decode -> select (on a chat-only catalog entry) -> encode and (a) produces 0 unexpected 400s (expected 400s listed
  per case with the `SemanticFieldList` entry), (b) every dropped field appears as `lossy_field_ignored:<path>` or a
  named lossy effect, and (c) the encoded upstream body equals the ghc-proxy oracle generated from the same corpus
  file (section I) modulo listed deltas. Responses-client captures (Codex, `ghc-search`) are 0009/0010's corpus.
- **Prose replacement (operator decision Q4, 2026-12-19, binding).** ghcp is a public MIT repository and Claude
  Code's system prompt and tool descriptions are Anthropic-authored proprietary text, so they are never committed
  (git history is irreversible). Inside the capture step (inside the Linux no-egress sandbox, before anything leaves
  it), the redactor replaces only the prose:
  - every string leaf at `/system` (string form) or `/system/<i>/text` (block form), and every
    `/tools/<i>/description`, is replaced by deterministic filler of the **identical UTF-8 byte length**: the
    repeated ASCII sequence `ghcp-filler ` truncated to the length, written so the JSON-escaped form adds no escapes
    (ASCII without `"`, `\` or controls);
  - JSON shape, block count, block order and `cache_control` placement are unchanged; nothing else is touched.
  Structural fields stay exactly as captured: tool names, `input_schema` keywords and types, property names,
  `required` lists, and the message and content block structure (property `description` strings inside
  `input_schema` are prose; next bullet). Per replaced
  leaf, the manifest records `{file, pointer, originalSha256, originalBytes}` under `prose` (hashes of the original
  bytes, never the text). The unredacted capture never leaves the sandbox: the capture step writes only the redacted
  tree to the job artifact (or, locally, to `--out`), and its scratch root, which held the raw bodies, is deleted
  before the step exits; the capture log records the deletion. Consequence, accepted: tokenizer-equality strings and
  count values over these cases are computed on the committed filler, which is what the oracles see.
- **`input_schema` descriptions.** A property `description` inside `/tools/<i>/input_schema` is also
  Anthropic-authored prose. It is replaced by the same filler rule (same byte length) and recorded in `prose`; the
  key and its position stay, so the schema shape (keywords, types, property names, `required`) is unchanged. This is
  within Q4's "replace only the prose" and outside its structural-field list.

### I. Oracle fixtures, provenance, mock, bench

- **Oracles are generated by running ghc-proxy; hand-written oracles are forbidden.** Every oracle file (request,
  response, stream, error bodies with `oracleStatus`, count values, tokenizer ids, the JS-number table, selection rows,
  corpus `out.chat` oracles) is written by a committed generator under
  `docs/evidence/0007-canonical-ir-chat-translation/probes/` that imports ghc-proxy (or `gpt-tokenizer`, or for the
  JS table evaluates `JSON.stringify`/`String` in Bun) and drives it: request cases via `createServer(...).handle(...)`
  with a capturing `fetch`; response/stream cases via `createMessagesViaChatCompletionsStrategy`/
  `AnthropicStreamTranslator` with stubbed upstream bodies; count cases via `handleCountTokensCore` and the route;
  validator cases via `parseAnthropicMessagesPayload`/`parseAnthropicCountTokensPayload`. Generators capture non-200
  results as oracles (never `throw` on them; 0008 r1 P1-3). ghcp-only outputs are the ghc-proxy oracle plus the RFC
  6902 `meta.deltas` of the integrity rule. Bun version and ghc-proxy commit are recorded in each manifest.
- **Provenance manifest.** Each generator writes `probes/<script>.manifest.json`, an object `{ ghcProxyCommit,
  ghcProxyClean, bunVersion, files: [{path, sha256}] }` (full 40-hex commit from `git -C <ghc-proxy> rev-parse HEAD`;
  the generator refuses to write when `git status --porcelain` is non-empty). Raw stdout is still committed as
  `probes/<script>.out.txt` for humans; no test reads it. CodecTests `TranslationOracleProvenanceTests` (HostTests twin
  for the HostTests tree) parses every manifest with STJ and asserts: (a) every oracle file under the trees this goal
  creates or edits (`Fixtures/AnthropicToChat/`, `Fixtures/MessagesCountTokens/`, `Fixtures/WireSelection/`,
  `Fixtures/JsJson/`, `Fixtures/Corpus/**/*.oracle.*`, `Fixtures/ModelResolution/claude-family.oracle.json`, the edited
  `Fixtures/CopilotChatWire/` and `Fixtures/Sse/` cases, `bench/scenarios/s5/`) is named in exactly one manifest with a
  matching sha256, and every manifest carries the same `ghcProxyCommit` with `ghcProxyClean: true`; (b)
  `probes/check-generators.ts`, run by Bun, parses every `probes/generate-*.ts` with the `typescript` compiler API
  (`ts.createSourceFile`, walking `ImportDeclaration`, dynamic `import()` call expressions and `CallExpression`
  callees; `typescript` 5.9.3 resolved from ghc-proxy's `node_modules`, nothing installed) and writes
  `probes/generators.check.json`: per generator, the import specifiers and the called entry-point identifiers. That file
  is listed in its own manifest. The test parses it with STJ and asserts that each generator has a specifier under
  `ghc-proxy/src/` (or `gpt-tokenizer` for the tokenizer generator) and calls at least one entry point from the named
  set above. A hand-edited oracle fails (a); a literal-table generator fails (b). The evidence names the commit.
  Doc-parsing scripts are named `probes/parse-*.ts` (`parse-matrix-rows.ts`, `parse-mutation-plan.ts`) and are not
  generators; `generate-*.ts` keeps check (b). `check-generators.ts` also parses every `parse-*.ts` and records, and
  the test asserts, two things: it imports `mdast-util-from-markdown` and `mdast-util-gfm`; and its only file inputs
  are `ghc-proxy/docs/anthropic-translation-matrix.md` (resolved under the pinned ghc-proxy root) or this goal file and
  the evidence doc, read from the string-literal arguments of `readFileSync`/`Bun.file` calls found by the compiler
  API (a non-literal argument is a failure). `matrix-rows.oracle.json` keeps its manifest entry; the `ghcProxyCommit`
  pin covers the ghc-proxy doc it was parsed from. `mutation-plan.json` is listed in a manifest without the `oracle`
  name. `generate-synthetic-corpus.ts` is a `generate-*` script whose named entry point is
  `parseAnthropicMessagesPayload` (every synthetic case is validated through ghc-proxy's own parser before it is
  written).
- **Byte-stable regeneration.** A harness command `dotnet fsi build.fsx oracle-regen --check`
  (`.harness/OracleRegen.fs`, not part of `gate`; needs Bun and the ghc-proxy checkout) runs every generator twice
  into two temp trees and compares them file by file (`File.ReadAllBytes` equality plus the manifest sha256). 0006 r2
  P3-1 applies: no timing-dependent values; a value that cannot be stable is written as `"<present>"` and documented.
  On the final committed head it runs once more against the committed trees, and `probes/regenerate.json` records
  `{ head, ghcProxyCommit, commands, differences: [] }`; `TranslationOracleProvenanceTests` asserts that `differences`
  is empty and `ghcProxyCommit` equals the manifests' commit (the `head` value is checked by the reviewer against the
  PR head, like the mutation `commit:` lines).
- Layout: `Fixtures/AnthropicToChat/<case>.{in,oracle,out.chat,meta}.json`,
  `Fixtures/AnthropicToChat/response/<case>.{upstream,oracle,client}.{json,sse}` + `meta.json`,
  `Fixtures/MessagesCountTokens/<case>.{in,oracle,meta}.json`, `Fixtures/WireSelection/<case>.json`,
  `Fixtures/JsJson/numbers.oracle.json` + `keys.oracle.json`. Integrity rule unchanged; allowlist:
  `chat-token-field`, `legacy-upgrade`, `lossy-counted`, `messages-chat-no-choices`, `messages-responses-pending`,
  `messages-family-native`, `messages-duplicate-keys`, `messages-invalid-utf8`, `messages-content-type`,
  `diagnostic-headers`, `queue-pending`, `runtime-error-message`, `tokenizer`. Chat SSE is compared as
  `{event?, data}` lists.
- Mock: catalog gains a `/responses`-only model and a chat+responses model (for the pending 400), and
  `capabilities.tokenizer` values (`o200k_base`, `cl100k_base`, one unknown); `/chat/completions` scenarios for the S5
  stream; the `--messages-script` mode of section H.
- `bench/scenarios/s5/` (S3 request, chat-shaped `response.sse` with 200 chunks incl. tool-argument fragments and a
  usage-only trailer, `upstream.chat.{json,oracle.json,meta.json}`), `stage: pre-parity`. `bench micro` gains
  `AnthropicDecode`, `ChatEncode`, `ChatSseDecode`, `AnthropicStreamEncode` over S3/S5 (numbers recorded, no
  threshold).

### J. Carried review lessons (binding; from 0006 r1-r4, the Neon PR #16 gate, 0008 r1-r2)

1. **Stream-vs-DOM equality at capacity boundaries.** A generated CodecTests matrix
   (`RewriteVocabularyMatrixTests`) runs `JsonStreamRewriter` against the DOM executor at nesting depths 15, 16, 17,
   31, 32, 33, 63, 64, 65 for four shapes (objects; arrays of arrays; alternating starting with an object; alternating
   starting with an array) and for **every** member of `JsonRewriteOpKind`, `JsonPatchPredicate`,
   `JsonSubtreeProducer` and `JsonStringTransform` (`Enum.GetValues<T>()`). Each case asserts canonical equality and
   that the op had an effect, or that both executors throw `NotSupportedException`. The latent
   `EvaluateArrayPredicate` split (`JsonRewritePredicates.cs:72-86` vs `JsonRewriteStream.Arrays.cs:342-350`) is
   resolved so the matrix passes. The new request decoder gets the same depth set: oracle fixtures with `tool_use.input`,
   `input_schema` and `tool_result` content nested at each depth, decoded and encoded equal to the ghc-proxy oracle.
2. **"Throws for unimplemented" is tested on every executor.** Every member the contract says throws (JsonRewrite
   vocabulary members, IR union members an encoder does not implement yet such as the 0009-deferred ones once
   declared, unknown `ConversationStreamEvent` kinds) has a test that drives **both** the streaming and the DOM path
   (and, for IR encoders, both the non-stream response encoder and the stream encoder). A test that calls only one
   producer does not count. The member sets are enumerated, never listed in prose: `Enum.GetValues<T>()` for the
   rewrite vocabulary and for enum-shaped IR members, and for closed-record unions the nested member types listed by
   `source-literal-guard` (Roslyn) into `ir-union-members.json`, which the test parses with STJ and compares with its
   own case list.
3. **Issue paths are never hardcoded.** Every validation issue path is built by appending to the caller's incoming
   path. `ValidateOptionalBoolean` (`.Fields.cs:387-393`) takes a path, as do the two root-field helpers in
   `OpenAiChatRequestValidator.Fields.cs:182,236` that build `[name]` today (correct now, same hazard). Check:
   `source-literal-guard` rule `issue-path-root` (J.10) reports exactly these 3 findings on `a2763737` (baseline in
   "Starting point"; recorded in the evidence) and 0 on the PR head. Count mode gets generated
   invalid fixtures for nested paths (system `tool_addition`/`tool_removal` `tool.name`/`server_name`, nested
   `tool_result` content, `messages[i].content[j]` blocks) with `param:"anthropic.messages.count_tokens"`.
4. **JS number formatting and key-order parity wherever JSON is re-serialized.** One Kernel serializer
   (`Kernel/JsJson/JsJsonWriter.cs` + `JsNumberText.cs`) implements `JSON.stringify` and `String(number)`: shortest
   round-trip digits, JS exponent form (`e+21`, `e-7`), `-0` -> `0`, integer-like keys first ascending, lone
   surrogates escaped, U+2028/2029 raw. Used for `arguments`, `*_tool_result` content, the non-stream `input`
   re-emit, every count_tokens `JSON.stringify` input, and the three `main` sites (`SubagentMarkerValue.JsNumber`,
   both `ClampNumber` formatters; 0008's `ResponsesResourceQuery.FormatJsNumber` too if 0008 merged first). Check:
   `source-literal-guard` rule `number-format` (J.10) reports exactly the 15 baseline findings in 9 members on
   `a2763737` and, on the PR head, findings only inside the allowlisted members of J.10 (6 members, plus the three
   JS-number members if Part C is cut, see failure control). Oracle: `Fixtures/JsJson/*.oracle.json` generated by Bun
   over >= 60 numbers (0, -0, 1, 1.0, 1E2, 0.1+0.2, 5e-7, 1e-7, 1e21, 1e21-1 neighbours, 2^53-1, 2^53, 2^53+1,
   12345678901234567, 123456789012345678901, 1.5e300, -1e300, max/min double, subnormal) and >= 10 key-order
   objects; `JsJsonTests` assert byte equality.
5. **zod boundary parity, including unsafe integers, no early returns.** Generated validator fixtures (both modes:
   `anthropic.messages` and `anthropic.messages.count_tokens`) for every integer field (`max_tokens`, `top_k`,
   `thinking.budget_tokens`) at 9007199254740991, 9007199254740992, -9007199254740991, -9007199254740992, 1e300,
   -1e300, 0, -0, -1, 1, 1.5, and absent/null; the `details` arrays equal zod's (count and order). No validator returns
   after the unsafe-int `too_small` when a `>0`/`>=0` issue must follow (the 0006 a6f8300 fix); sibling sweep: the
   same generated set runs against `OpenAiChatRequestValidator` integer fields (on `a2763737`: `max_tokens`,
   `max_completion_tokens`, `n`, `seed`, `thinking_budget`, i.e. the `ValidateInteger` call sites at
   `OpenAiChatRequestValidator.cs:185-186` and `.Fields.cs:230,316,575`, enumerated in the evidence) and, if merged,
   the Responses validator, and any divergence is fixed in this PR. Counts: 13 inputs x 3 fields = 39 per Anthropic
   mode, 13 x 5 = 65 for Chat.
6. **Mutations must be catchable and target the production copy.** Every right-hand-column entry of the test-quality
   table gets an id and a row; the implementer runs each mutation before recording and, if it survives, adds the
   distinguishing input (0008 r1 P1-1/P1-2) instead of recording `not run`. When logic has two copies (stream and DOM,
   facts and rewriter), the row mutates the copy production executes (0006 r1 P3-2). `not run` is allowed only with
   a stated reason a reviewer can verify.
7. **Pins move with behavior.** A test that pins behavior this goal changes (`StreamUsesSpecFieldRuleForChat`,
   `ClaudeFamilyRoutingPinTests`, `PassthroughDecisionTests` pending rows, 0006 `messages-non-native-pending` fixtures)
   is updated to the new generated oracle with an input that differs between old and new behavior, never deleted
   (0006 r1 P3-3).
8. **Header pins on every new upstream path.** `EditorVersionHeaderTests.TheTokenExchangeUsageAndChatCarryTheResolvedEditorVersion`
   adds `/v1/messages` native and translated (0006 r3 P3).
9. **CI is green on the final head, all jobs.** Including `egress-deny`; the run id is recorded; a failure is
   reproduced and explained, never retried as a flake without a stated cause (0006 r1 P1-1, r2 P3-3).
10. **Parsers only (owner rule 2026-12-19, binding).** Every guard, checker, test helper and pass condition this goal
    adds reads its input with a real parser or analyzer: JSON with `System.Text.Json` (`Utf8JsonReader`/
    `JsonDocument`); C# with Roslyn and F# with FSharp.Compiler.Service, both the copies shipped in the selected SDK
    (hosting below); TypeScript with the `typescript` compiler API run by Bun; Markdown with mdast
    (`mdast-util-from-markdown` + `mdast-util-gfm` + `micromark-extension-gfm`, all present in ghc-proxy's
    `node_modules`, run by Bun in a generator); test results with TRX (`Microsoft.Testing.Extensions.TrxReport`, already
    in the test lockfiles). No `System.Text.RegularExpressions` reference, no `git grep`/`grep`/`diff` invocation, and no
    line or substring scraping in any new file under `.harness/`, `tests/`, `tools/` or
    `docs/evidence/0007-*/probes/`. Lexical checks are allowed only on values a parser has already produced: ordinal
    equality, `StartsWith` or `Contains` against a typed rule table, applied to a JSON string leaf, a Roslyn
    `Token.ValueText`, a `Uri` component, a `MailAddress`, or a path segment. The one remaining lexical step is
    `corpus-guard`'s split of a decoded JSON string leaf into tokens; it is complete because it runs after JSON
    unescaping over every property name and string leaf the parser yields (numbers and literals cannot carry the
    classes), each class is then decided by a parser (`Uri`, `MailAddress`, base64/hex decoders, JWT header JSON), and
    the self-test plants an escaped variant to prove the decode-first order. Existing regex-based harness guards are not
    rewritten here (out of scope; listed as a follow-up).
    - **Analyzer hosting (review r2 P1-1; proven by the author probe r4, OS temp dir, 2026-12-19).** No NuGet package
      is added for either analyzer, no `#r "nuget:"` is used, and `.harness/All.fsx` and `Ghcp.Harness.fsproj` stay
      free of both (the main `build.fsx` process may run under `fsion`'s net10.0 daemon, whose compiler is not the
      SDK's). The analyzers run in a **child process**:
      1. `SourceLiteralGuard` (in the main harness) runs `dotnet msbuild src/Ghcp/Ghcp.csproj -nologo -nr:false
         -t:ResolveReferences;FindReferenceAssembliesForReferences;GenerateGlobalUsings;GenerateMSBuildEditorConfigFile`
         with `-getItem:Compile,ReferencePathWithRefAssemblies,Analyzer,EditorConfigFiles` and
         `-getProperty:DefineConstants,LangVersion,MaxSupportedLangVersion,Features,InterceptorsPreviewNamespaces,
         RoslynTargetsPath,NETCoreSdkVersion`, and parses the JSON it prints with STJ. It first runs `dotnet restore
         src/Ghcp/Ghcp.csproj --locked-mode` itself, because the CI `guards` job runs `gate --group guards` without a
         build step (needs network for packages, like every other restore in CI). That restore honours the harness
         `--configfile` option and `NuGetAudit` from the environment, exactly like the other restore calls the harness
         makes (AGENTS.md host feed rule; nothing is committed). This is the SDK selected by `global.json`, the same one that builds the product.
      2. It writes a loader `.fsx` into a fresh OS temp dir with exactly these lines: `#r` of
         `<RoslynTargetsPath>/bincore/Microsoft.CodeAnalysis.dll` and `.../Microsoft.CodeAnalysis.CSharp.dll` (absolute
         paths, emitted as F# string literals through `JsonSerializer.Serialize`), `#r "FSharp.Compiler.Service"`
         (which `dotnet fsi` resolves to the SDK's own `<sdk>/FSharp/FSharp.Compiler.Service.dll`), and `#load` of
         the analyzer sources under `.harness/analyzers/`, then runs `dotnet fsi <loader> <repo> <msbuild.json>
         <rules.json> <out.json>` with `WorkingDirectory = <repo root>`, so `global.json` selects the same SDK as the
         MSBuild query (only the loader file lives in the temp dir), and parses `out.json` with STJ. Exit code non-zero
         or a missing `out.json` is a guard failure (`source-literal-guard.host`). The child writes into `out.json` the
         loaded Roslyn (`Microsoft.CodeAnalysis`, `Microsoft.CodeAnalysis.CSharp`) and FCS assembly paths and versions
         and `RuntimeEnvironment.GetRuntimeDirectory()`. The guard fails with `source-literal-guard.sdk-mismatch` unless
         the FCS path is `<sdk>/FSharp/FSharp.Compiler.Service.dll` and both Roslyn paths are `<sdk>/Roslyn/bincore/...`,
         where `<sdk>` is the SDK directory MSBuild reported (the parent of `RoslynTargetsPath`, whose name equals
         `NETCoreSdkVersion`); paths are compared after `Path.GetFullPath`, case-insensitively on Windows and macOS.
         Author probe (r5): a child started in the repo root on a host with SDKs 6.0.417, 8.0.100 and 11.0.101 loaded
         FCS from `sdk/11.0.101/FSharp/FSharp.Compiler.Service.dll` (runtime `Microsoft.NETCore.App/11.0.1`).
      3. Probe results (win-x64, SDK 11.0.101): Roslyn loaded = 5.12.0.0 (the SDK compiler, `LanguageVersion.Latest`
         = C# 15, SDK `MaxSupportedLangVersion` 15.0); FCS loaded = 43.14.102.0 from the SDK; both load together in
         one child; `FSharpChecker.ParseFile` parses `.harness/NamingGuard.fs` with 0 diagnostics and reports
         `open System.Text.RegularExpressions` and the call `Regex.IsMatch` in a planted file; end to end (MSBuild
         query + child compile with generators) 16 s. `#r` of a package name (`#r "Microsoft.CodeAnalysis.CSharp"`)
         fails with FS0078 and a NuGet FCS cannot load beside the host's own, which is why neither is used.
      4. Compile-checking: `.harness/analyzers/Ghcp.HarnessAnalyzers.fsproj` (`net11.0`) references the same three
         assemblies by `HintPath` (`$(RoslynTargetsPath)/bincore/...`, `$(MSBuildExtensionsPath)/FSharp/
         FSharp.Compiler.Service.dll`, `Private=false`), so it has no package references and no lockfile delta; the
         probe built such a project with 0 warnings. `harness-compile` builds it alongside `Ghcp.Harness.fsproj`,
         and its drift check compares the project's `Compile` items with the loader's `#load` list.
      5. **Version coupling.** Because the analyzers are the SDK's own compiler copies, the parser can never be behind
         the compiler that builds `src/`. The child still checks: if
         `LanguageVersionFacts.MapSpecifiedToEffectiveVersion(Latest)` is below the MSBuild `MaxSupportedLangVersion`,
         the guard fails with `source-literal-guard.roslyn-behind`; any parse diagnostic in a scoped file fails with
         `source-literal-guard.parse`. Self-test proves both and the hosting on win-x64, linux-x64 and osx-arm64 in CI
         (`RoslynTargetsPath`/`bincore` and `<sdk>/FSharp` exist in every SDK layout; the child prints both loaded
         versions and paths, and the CI evidence records both paths per RID). `self-test` plants a wrong
         `RoslynTargetsPath` in the MSBuild JSON (pointing at another directory) and asserts
         `FAIL source-literal-guard.sdk-mismatch`.
    - **`parsers-only` check.** `self-test` gains `PASS parsers-only.<file>` for every harness, test and tool file this
      PR adds: F# files are parsed with the SDK's FSharp.Compiler.Service in the analyzer child
      (`FSharpChecker.ParseFile`; no package) and fail on any
      `open`/long identifier that resolves to `System.Text.RegularExpressions` or a `Process` start of `grep`/`git
      grep`/`diff`; C# files are parsed with Roslyn and fail on any `IdentifierNameSyntax` `RegularExpressions`. Proven
      against today: the Roslyn form finds exactly 7 `src` files and 2 `tests` files
      (`UpstreamTrustWiringTests.cs`, `WinRtAbiTests.cs`) and 0 `tools` files on `a2763737`; only files new in this PR
      are in scope, so the baseline is 0. A planted `Regex.IsMatch` in a temp copy asserts `FAIL`.
    - **`source-literal-guard`** (`.harness/SourceLiteralGuard.fs` + `.harness/analyzers/*.fs`, group `guards`) builds
      one `CSharpCompilation` from the MSBuild-reported inputs (all `Compile` items including
      `Ghcp.GlobalUsings.g.cs`, all `ReferencePathWithRefAssemblies`, `DefineConstants`, `Features`,
      `InterceptorsPreviewNamespaces`, nullable enabled, unsafe allowed, `LanguageVersion.Latest`).
      **Generators (review r2 P2-1).** It runs every source generator among the project's `Analyzer` items (15 on
      `a2763737`: STJ, `LoggerMessage`, Options, `LibraryImport`/COM/JS interop, Regex, RDG, configuration binder,
      validation and the ASP.NET Core generators) through `CSharpGeneratorDriver`, with the editorconfig global options
      from `EditorConfigFiles`, loading each analyzer directory in its own `AssemblyLoadContext` that resolves sibling
      assemblies (without that, the interop generators fail to initialize). A generator diagnostic of severity warning
      or above (for example CS8784 "failed to initialize") fails the guard (`source-literal-guard.generator-failed`).
      Any bind error in the generator-updated compilation inside the scope fails it (`source-literal-guard.unbound`;
      baseline 0, 37 without generators). A candidate node that a rule inspects but cannot bind is a finding, never a
      skip: an invocation named `ToString`, `TryFormat`, `WriteNumberValue`, `WriteNumber`, `WriteRawValue`, `Append*`,
      `Insert`, `Format`, `Concat`, `Join`, `Write`, `WriteLine` or `AppendFormatted` with a null symbol; a `path`
      argument whose element has neither a symbol nor a constant value; a type in `Features/*Protocol` or
      `Features/*Wire` whose interface list does not bind (for `adapter-count`). The guard then evaluates the typed rules in
      `.harness/source-literal-rules.json` (`{id, kind, value, scope, allowed: [{member, reason}]}`, parsed with STJ)
      on syntax nodes and symbols, never on text. A string value is the `Token.ValueText` of a
      `LiteralExpressionSyntax` (string or UTF-8 string kind) or an `InterpolatedStringTextSyntax`, so escapes, verbatim
      and raw strings are seen decoded. Rules and their proven baselines on `a2763737` ("Starting point"):
      - `chatwire-max-tokens` (`string-literal`, value `max_tokens`, scope `Features/CopilotChatWire`): 0 now, 0
        required; the visitor proves reach with 8 hits outside the scope;
      - `chat-extension-literal` (`string-literal`, `copilot_cache_control`/`thinking_budget` by ordinal `Contains`,
        scope `src` minus `Features/CopilotChatWire` and `Features/OpenAiChatProtocol`): 0 now, 0 required; 9 hits inside
        the allowed folders, interpolated text included;
      - `gpt5-literal` (`string-literal`, ordinal `Contains` of `gpt-5` or `gpt5`, scope `src`): 0 now, 0 required;
        the case-insensitive probe finds the decision 16 warning at `GhcpOptionsResolver.cs:82`, proving reach;
        an identifier rule over `IdentifierToken.ValueText` (41,029 tokens) finds 0 `gpt5`/`gpt_5`;
      - `pending-text` (`string-literal`, value `until the Chat and Responses paths exist`, scope `src`): 1 now, 0
        required; the JSON half lives in `DeprecatedFieldFixtureTests`' sibling `PendingTextFixtureTests`, which walks
        every fixture JSON leaf under `tests/*/Fixtures/` with STJ (1 now: the `ErrorDialect` fixture; 0 required);
      - `removed-symbol` (`symbol`, `Ghcp.Features.GenerativePipeline.PassthroughDecision.NonNativePendingMessage`):
        the declaration must not exist in the `src` compilation (`GetTypeByMetadataName` + `GetMembers`); 1 declaration
        + 1 `src` reference now, 0 required. Test references (4 today) are not scanned: once the declaration is gone
        they fail the test build, so a test compilation adds nothing (review r2 deviation 3, simpler alternative taken);
      - `issue-path-root` (scope `Features/*Protocol`): an argument bound to a parameter named `path` whose expression
        is a one-element collection expression or array creation whose element binds to a parameter or local symbol
        (constants and fields are not findings); 3 now, 0 required;
      - `number-format` (review r2 P2-2, strict): any expression that turns a `double`, `float` or `decimal` value
        (or its nullable form) into text, outside `Kernel/JsJson`:
        - an invocation of `ToString`/`TryFormat` whose receiver has such a type;
        - an argument of such a type passed to a method of `StringBuilder` (`Append*`, `Insert`), `string`
          (`Concat`, `Format`, `Join`), `Convert.ToString`, `TextWriter` or a subclass (`Write*`), `Console`,
          `Utf8Formatter.TryFormat`, `Utf8JsonWriter` (`WriteNumber*`, `WriteRawValue`) or
          `DefaultInterpolatedStringHandler` (`AppendFormatted`), whatever the bound parameter type;
        - a binary `+` whose result type is `string` and one operand has such a type;
        - an `InterpolationSyntax` whose expression has such a type;
        - an implicit conversion of such a value to `object`, `IFormattable`, `ISpanFormattable` or
          `IUtf8SpanFormattable` (boxing on the way to any formatter).
        A site is allowed only if its **containing member** (Roslyn `ToDisplayString()` of the declared symbol) is on
        the allowlist with a reason; any new site in any other member fails. Baseline on `a2763737`: 15 findings in 9
        members (Starting point). Allowlist on the head (6 members):
        - `CheckUsageReport.ToJavaScriptExponential(double)` and `CheckUsageReport.Number(double)`: check-usage display
          text. Not JS-exact for magnitudes >= 1e15 or < 1e-6 (`"R"` vs JS `String`); quota values stay far below
          that. Follow-up: route through `JsNumberText` once Part A or 0007c lands;
        - `ShutdownDrainTracker` constructor: `"0.###"` seconds in a log line;
        - `AnthropicMessagesRequestValidator.ValidateNumber(...)`, `OpenAiChatRequestValidator.ValidateNumberValue(...)`
          and `CopilotTokenExchanger.ClampExpiresAt(...)`: zod/ghc-proxy display text (`>={min}`, `<={max}`, clamp
          warning) whose bytes J.5 fixtures pin;
        - only if Part C is cut: `SubagentMarkerValue.JsNumber(double)`, `JsonRewriteProducers.ClampNumber(...)`,
          `JsonRewriteStream.TryClampNumber(...)`, reason `0007c`.
        Not sinks: `[LoggerMessage]` partial methods (log text, never a response or upstream body; 2 call sites with
        double arguments on `a2763737`, `GenerativePipelineRunner.cs:241,246`). Generated trees (no repo path) are
        outside the rule scope; `unbound` and `generator-failed` still cover them. `System.Half` and
        `System.Runtime.InteropServices.NFloat` count as floating-point types.
      - `adapter-count` (see Done when);
      - `os-check` is **not** added: `platform-guard` already runs in `gate`; the Roslyn probe confirms 0 OS-check
        symbols outside `Platform/` (7 inside).

      A rule whose scope resolves to 0 files, or whose reach witness above is 0, is a guard failure
      (`source-literal-guard.empty-scope`), so a vacuous pathspec like r2's cannot pass. `self-test` plants one hit per
      rule in a temp copy and asserts `FAIL`, plants a same-text comment and a same-text identifier (both must stay
      `PASS`, proving syntax rather than text), plants the parse, roslyn-behind, unbound, generator-failure and three
      `number-format` forms of Done when, and asserts `PASS source-literal-guard.clean`. The author probe already ran
      the widened `number-format`, `issue-path-root` and unbound rules over the generator-updated compilation with the
      baselines above, and the planted forms `StringBuilder.Append(d)`, `"x" + d`, `$"{d}"`, `string.Format("{0}", d)`,
      `Convert.ToString(d)` (found) and `Missing.Value.ToString("R")` (reported unbound).

## Activation

- No live Copilot call. Re-read the reference at `ee0b3d5` (header "Reference"); write and run the generators of
  section I before the matching code; where a generated oracle disagrees with an "Oracle findings" bullet, follow the
  oracle and update the bullet in the goal file.
- Section H needs the precursor workflow PR (or a Linux host with `unshare --net` + `setpriv`, or a `--network none`
  non-root container) and a CLI install step with registry access; every other section can start immediately. The
  corpus is captured once, early (it seeds `IgnoredFieldList`), and re-captured only if the prompt file changes.
- The Roslyn, FSharp.Compiler.Service and STJ checks of J.10 are written before the code they check, and their
  `a2763737` baselines ("Starting point", including the scoped-file-list sha256 and 0 bind errors) are reproduced
  first; a rule that does not reproduce its baseline is fixed before any other work relies on it.
- Operator Q4 is decided (prose filler, section H); capture is not blocked on any open question.

## Stacking

- 0008 is in review on `feat/0008-responses-passthrough` (head `6518bd4` on 2026-12-19); both edit the runner,
  `PassthroughDecision`, mock, endpoint map, `GhcpApplication` path list and delta table. 0007 owns
  `RequestBufferLease`, `WireSelector`, the JS serializer and the vocabulary matrix. If 0008 merges first, 0007 rebases,
  moves the Responses handler onto the lease and its decision into the selector (`OpenAiResponses` ->
  `CopilotResponses` or its 400s) with 0008's tests unchanged, folds `FormatJsNumber` into `JsNumberText`, adds the
  Responses validator to the J.5 sweep, and reuses 0008's provenance helper instead of a copy. If 0007 merges first,
  0008 adopts all of these.
- 0009 replaces the `messages-responses-pending` 400 with the Responses path, adds the IR members listed as deferred,
  and adds the round-trip property where both directions of a protocol exist (0010).
- 0011 widens `ModelResolutionScope` (D5) and may move family-mapped ids only through a dated quirk entry.
- 0012 removes `queue-pending`; 0016 records effects.

## Done when

1. **Observable pass conditions.**
   - `dotnet fsi build.fsx gate --json` exits 0, every group `pass`, `guards` 0 findings (including `corpus-guard`
     and `source-literal-guard`; the rule ids and their `a2763737` -> head counts are listed in the evidence); no
     hand-written file over 800 lines; no new ratchet row.
   - PR CI green on the final head for win-x64, linux-x64, osx-arm64 (`test`, `test --aot`, `smoke`) + `guards` +
     `egress-deny`; run id recorded in the evidence.
   - `dotnet fsi build.fsx self-test` exits 0 and prints `PASS corpus-guard.<class>` for every planted content class
     (`non-json`, `host`, `email`, `home-path`, `key-prefix`, `jwt`, `auth-header`, `blob`: 8, plus the 2 escaped
     variants), `PASS corpus-guard.manifest.<field>` for every planted manifest field (>= 6) and
     `PASS corpus-guard.clean`, the five separator plants, the four prose plants, `PASS corpus-guard.prose-tool-result`
     (a 201-byte `tool_result` with one non-vocabulary word) and the machine-name plant (P3-3 below);
     `PASS source-literal-guard.sdk-mismatch`; `PASS source-literal-guard.<rule>`
     for every rule plus the comment/identifier non-findings, `.empty-scope`, `.parse` (a planted syntax error fails),
     `.roslyn-behind` (simulated: the SDK's `MaxSupportedLangVersion` reported above the loaded Roslyn's latest in a
     temp copy), `.unbound` (a planted unbound `x.ToString("R")` fails), `.generator-failed` (a generator that throws
     fails), and one `number-format.<form>` plant each for `sb.Append(d)`, `$"{d}"` in a new member and `"x" + d`; `PASS parsers-only.<file>` for every new harness, test and tool file plus the
     planted-regex case.
   - `test --aot`: JIT and AOT CodecTests counts equal per tier-1 RID; IR, decoders, encoders, selector, lease, JS
     serializer and the token counter are CodecTests.
   - Filtered counts (each exits 0 with at least):
     - `"/*/*/AnthropicToChatRequest*/*"` >= **45** (every request-side matrix row and probe case, plus the J.1 depth
       cases);
     - `"/*/*/AnthropicToChatResponse*/*"` >= **18**;
     - `"/*/*/AnthropicToChatStream*/*"` >= **22**;
     - `"/*/*/WireSelector*/*"` >= **20** (Messages and Chat clients; every rule branch);
     - `"/*/*/FidelityLists*/*"` >= **6** (completeness + each list);
     - `"/*/*/RequestBufferLease*/*"` >= **5**;
     - `"/*/*/CorpusTests*/*"` >= **50** distinct request bodies (by sha256 of the committed bytes, so repeated quota
       probes do not inflate the count), of which >= **40** from `claude-code/`;
     - `"/*/*/TranslationOracleProvenance*/*"` >= **3**;
     - `"/*/*/DeprecatedFieldFixture*/*"` >= **1** per fixture tree (3) and `"/*/*/PendingTextFixture*/*"` >= **1**;
     - `"/*/*/MatrixCoverage*/*"` >= **3** (one per matrix table) and `"/*/*/EvidenceClauses*/*"` >= **1**;
     - `"/*/*/JsJson*/*"` >= **70**;
     - `"/*/*/ValidatorBoundary*/*"` >= **39** (Messages mode: 13 inputs x 3 fields);
     - `"/*/*/MessagesTranslatedParity*/*"` (HostTests) >= **16**;
     - Part B: `"/*/*/MessagesCountTokens*/*"` >= **30** (oracle-equal cases) and HostTests
       `"/*/*/CountTokensRoute*/*"` >= **8**; `"/*/*/Tokenizer*/*"` >= **6**; `"/*/*/ChatSseFieldRule*/*"` >= **8**;
       count-mode `ValidatorBoundary` >= **39** (13 x 3);
     - Part C: `"/*/*/RewriteVocabularyMatrix*/*"` >= **1296** (9 depths x 4 shapes x 36 members at `a2763737`:
       `JsonRewriteOpKind` 10 + `JsonPatchPredicate` 12 + `JsonSubtreeProducer` 12 + `JsonStringTransform` 2); the test
       asserts its generated case count equals `9 * 4 * (sum of Enum.GetValues lengths)`, so a new member raises the bar
       automatically; Chat sibling `ValidatorBoundary` >= **65** (13 x 5 integer fields, J.5).
   - **Matrix coverage.** `probes/parse-matrix-rows.ts` parses ghc-proxy `docs/anthropic-translation-matrix.md`
     with mdast + GFM tables and writes `Fixtures/AnthropicToChat/matrix-rows.oracle.json` as
     `[{table, row, outcome}]`, plus the user `document` row the doc omits (manifest-listed like every oracle). Every
     fixture `meta.json` names `matrixRow`. `MatrixCoverageTests` parses both with STJ and asserts: every row has at
     least 1 fixture with the same Exact/Lossy/Unsupported outcome; Lossy fixtures assert an effect counter;
     Unsupported fixtures assert the 400 and 0 upstream calls. The evidence table is generated from the same JSON.
   - **Adapter count.** `source-literal-guard` rule `adapter-count` (Roslyn semantic model, no reflection, so
     `test --aot` stays free of IL2026) counts the non-abstract types in `Features/*Protocol` that implement the inbound
     adapter interface and those in `Features/*Wire` that implement the outbound wire interface (both interfaces named
     in canonical-ir.md section 2 by this PR), and asserts exactly one per implemented client protocol (Chat, Messages
     [, Responses]) and one per implemented wire. `self-test` plants a second adapter and asserts `FAIL`.
   - `smoke` on every tier-1 RID: existing checks green; S5 posted to `/v1/messages` with a chat-only model: captured
     upstream body equals `upstream.chat.json` (canonical) and carries `max_completion_tokens`; client Anthropic event
     list equals the expected one; a `/responses`-only model gets the pending 400; Part B: `count_tokens` on a fixed
     body returns the oracle number.
   - **No grep pass conditions.** Each r2 grep is replaced by an analyzer rule with a proven `a2763737` baseline
     (J.10 and "Starting point"): `chatwire-max-tokens` 0; `pending-text` + `PendingTextFixtureTests` 0 (from 1 + 1);
     `removed-symbol` 0 (from 5 references); `chat-extension-literal` 0; `gpt5-literal` 0; `issue-path-root` 0 (from
     3); `number-format` = the allowlisted members only (from 9). The r2 OS-check grep is covered by `platform-guard`
     in `gate`. No pass condition in this goal uses text matching.
   - `DeprecatedFieldFixtureTests` (section D) green over every `*.out.chat.json` tree and S5.
   - Zero IL2xxx/IL3xxx warnings (tokenizer included); the only new packages are the tokenizer ones, each with its
     aot-and-dependencies row and lockfiles. Roslyn and FCS are the SDK's own copies (J.10 hosting), not packages.
   - Every test `[Timeout(10_000)]` or less (the vocabulary matrix may use 20 000 like the 0006 depth test), no
     sleeps, egress 0 violations.
   - **Test quality (binding).**

   | Area | Proof tests (inputs) | Mutation each must catch |
   |---|---|---|
   | Selection | image-only; native; native + strict format (format 400); `/responses`-only model (pending 400); chat+responses model (pending 400, not chat); `/responses` + format (pending 400); chat-only; unknown id (forwarded unchanged); no `supported_endpoints`; family-mapped id with native default (native, 0006 pin rows unchanged), with chat-only default (chat, mapped id upstream), with absent default (chat, mapped id upstream), with responses default (chat, mapped id upstream; ghc-proxy parity, probe `r3`); Chat client unchanged | chat chosen before responses; responses model routed to chat; unknown id rejected; family-native switched to chat; format reaches chat upstream; family id with responses default routed to pending |
   | Request (oracle, >= 45) | each pinned field/flattening/400; `user` from `metadata.user_id`; no `max_tokens` in any `out.chat` (`DeprecatedFieldFixtureTests`); thinking table (both profiles, adaptive, disabled + effort, `max` unclamped); cache checkpoints; turn splitting `before`/tool/`after`; interleaving; multi-text parts; empty assistant `null`; `max_tokens:0` -> `max_completion_tokens:0`; `top_p` + `temperature` both kept; `top_k`; `metadata.user_id`; `disable_parallel_tool_use` dropped + counted; legacy `output_format` -> format 400; marker; tool `input` with integer-like keys and JS-sensitive numbers; depth cases 15-17/31-33/63-65; headers (initiator user/agent, override, interaction default, UUID present, vision via tool message, editor-version, no beta) | `max_tokens` sent; exclusive sampling applied; effort clamped; budget thresholds off by one; checkpoint misplaced; tool_result reordered; thinking sent upstream; drop not counted; Messages header rules used; `arguments` written from raw input bytes instead of the JS serializer |
   | Response | full message; multi-choice order; empty/null content; bad/empty/array args; args with integer-like keys and `1E2`/`-0`; data-URL and http image parts; zero choices 502; no `choices` key -> 500 (delta); stop map incl. unknown (key absent); usage arithmetic, cached 0, missing usage | `msg_` prefix added; signature invented; cached not subtracted; `cache_read` omitted at 0; unknown stop mapped; `input` re-emitted with .NET number format |
   | Stream | text; thinking then text; tool args before id; parallel lanes; text after tool (stop order); lane never started; usage-only first chunk; trailing usage; multi-choice; finish then content; `[DONE]` only; no `[DONE]` (EOF finalization, `length`); unknown finish; mid-stream error, timeout error, bad JSON frame; client abort; frames split across segments | `message_start` on usage-only chunk; buffered args lost; blocks closed in order; error closes blocks; ping emitted; EOF not finalized |
   | Lease | early dispose -> `ObjectDisposedException` from `ConversationText` read (Release and AOT); dispose once after commit; no handler rents | generation check removed; double dispose; handler still owns buffer |
   | Fidelity lists | completeness; each semantic entry 400 + 0 calls; each ignored entry counted | field silently dropped; semantic entry ignored |
   | Corpus | every case vs its ghc-proxy oracle; manifest fields; guard self-test per content class and manifest field; redactor identity on a clean body | as Fidelity; corpus oracle byte edited; capture byte edited (manifest sha); guard class removed (self-test case FAIL->PASS); `enforcement.method` check removed; JSON unescaping skipped (escaped plant passes) |
   | Analyzer guards (J.10) | each `source-literal-guard` rule vs its baseline and a planted hit; comment/identifier non-findings; empty scope; parse, roslyn-behind, unbound and generator-failure plants; each `number-format` form; `parsers-only` planted regex; `adapter-count` planted second adapter | rule matches text instead of syntax (comment plant fails); `issue-path-root` accepts a parameter element; empty-scope check removed (vacuous pathspec passes); `adapter-count` off by one; unbound node skipped instead of reported; generators not run (bind errors reappear); interpolation form dropped from `number-format` |
   | Prose (Q4) | filler byte length equals `originalBytes`; shape, block count and `cache_control` unchanged; structural fields byte-equal to the raw capture inside the sandbox; prose plants | filler length off by one; `cache_control` dropped from a replaced block; a tool `description` left verbatim; `prose-unlisted` threshold check removed |
   | Oracle provenance | each tree vs manifests; each generator | one oracle byte edited by hand (sha mismatch); a generator whose ghc-proxy import is removed; a fixture not named in any manifest |
   | Vocabulary matrix (J.1/J.2; Part C) | every member x depth x shape; throws on both executors | one `EnsurePathCapacity` call removed (array frame); DOM predicate arm deleted; streaming arm made silent for an unimplemented member |
   | JS serializer (J.4) | number table; key-order table; surrogates; (Part C) marker and clamp sites through `JsNumberText` | `"R"` used for integers; integer-like keys not hoisted; exponent written `E+`/`e-07`; (Part C) one legacy site reverted to `ToString("0")` |
   | Validator boundary (J.3/J.5) | nested-path fixtures; unsafe-int set per field and mode; (Part C) Chat sibling set | early return after unsafe `too_small`; nested helper writes `[property]`; (Part C) Chat early return |
   | count_tokens (B) | the 13 probe values + >= 17 more (system blocks, tool_result arrays, search_result, documents, tool_reference rejected, `name` keys, cl100k model, unknown encoding fallback, `service_tier` 400, format counted, unknown model 400, family id counted on default, dash id, trailing slash, case variant path, `messages: []` 400 details, enum/non-string parameter values) | factor by resolved instead of requested model; overhead added with `claude-code` + `mcp__`; `Math.round` replaced by banker's rounding; priming dropped; builtin calibrated before rounding; parameter value stringified with .NET format |
   | Tokenizer (B) | token ids equal `gpt-tokenizer` for o200k and cl100k on the corpus strings; lazy load; fallback effect | wrong encoding selected; eager load |
   | Chat SSE rule (B) | the pinned edges on passthrough and translated | Spec rule kept on Chat |

2. **Judging artifact.** `gate --json`, `self-test` output, PR CI run id, `docs/evidence/0007-canonical-ir-chat-translation.md`
   with `0007-canonical-ir-chat-translation/` (`mutations/`, `probes/` incl. `*.manifest.json`,
   `generators.check.json` and `regenerate.json`, `clauses.json` + `clauses.check.json`, the capture workflow run id
   or local enforcement record, `cli-install.json`, the capture log), the committed
   `Fixtures/Corpus/corpus-manifest.json` (single home of `producer` and `enforcement`), fixture trees, S5 smoke
   output, micro-benchmark numbers (recorded, no threshold), tokenizer AOT/size record, analyzer rule baselines and
   head counts, vocabulary-matrix case count (Part C).
3. **Failure control.**
   - If the IR outline cannot express a matrix row without a loss ghc-proxy avoids, change canonical-ir.md in the same
     PR and say why; never a pair-specific shortcut (the adapter-count test fails on one).
   - Any AOT warning or token mismatch from `Microsoft.ML.Tokenizers` switches to the in-repo rank reader; no
     suppression.
   - Oracle wins; break only for decisions 7/15 or a malformed frame, with a named delta.
   - If `claude -p` cannot run against the capture server (CLI change, auth gate), stop section H and report; do not
     substitute synthetic requests for the >= 40 recorded ones. If `claude -p` requests any path the script does not
     serve, the run fails and lists the path. If the driver's enforcement checks fail (not Linux, uid 0, a non-loopback
     interface up, `192.0.2.1:9` reachable), nothing is recorded; there is no fallback to env-var isolation.
   - If a J.10 analyzer cannot reproduce its `a2763737` baseline, fix the analyzer; never fall back to a text match.
   - **Cut line (pre-agreed; review r1 P2-6 accepted with one deviation).** Three parts, each mergeable alone; cut
     order C, then B.
     - **Part A** = sections A-E, H, I, and J as follows: J.1 second half (the new request decoder's depth fixtures);
       J.2 for the IR encoders and `ConversationStreamEvent` kinds; J.3 whole (all three `issue-path-root` sites,
       including the two in `OpenAiChatRequestValidator`, because `source-literal-guard` requires 0 on the head and the
       fix is three call sites); J.4 `Kernel/JsJson` (`JsJsonWriter`, `JsNumberText`, the `JsJson` oracle tables) and
       its use by every new translation and count path; J.5 for the Messages validator; J.6-J.10.
     - **Part B** = sections F and G (count_tokens incl. its count-mode validator fixtures, tokenizer, Chat SSE rule).
       Cut target `goals/0007b-count-tokens-tokenizer.md` (Ready, prerequisite 0007).
     - **Part C** = hardening of code that predates 0007: J.1 first half (`RewriteVocabularyMatrixTests`, 1,296 cases,
       and the `EvaluateArrayPredicate` stream/DOM fix); J.2 for the `JsonRewrite` vocabulary members; the J.4
       retrofit of `SubagentMarkerValue.JsNumber`, `JsonRewriteProducers.ClampNumber` and
       `JsonRewriteStream.TryClampNumber` (and 0008's `FormatJsNumber` if merged); the J.5 Chat (and Responses, if
       merged) sibling sweep. Cut target `goals/0007c-rewriter-number-hardening.md` (Ready, no prerequisite beyond
       `main`; may merge before 0007; whichever lands first creates `Kernel/JsJson/JsNumberText`, the other reuses
       it).
     - Part A alone leaves `main` compliant: `count_tokens` keeps 0006's Anthropic 404 (delta
       `messages-count-tokens-pending` stays); Chat keeps `SseFieldRule.Spec` (`StreamUsesSpecFieldRuleForChat`
       unchanged, follow-up stays listed); if C is cut, the six legacy JS-number call sites (in the three members
       above) are added to the `number-format` allowlist with reason `0007c`, and 0007c deletes those entries. Rows
       are never thinned; if Part A overruns, stop and report.
4. **Out of scope.** Messages -> Responses and every Responses member of the IR (0009); Responses <-> Chat, D6
   cross-wire reach and the round-trip property (0010); `modelRewrites`, compact small-model routing, D5 on other
   scopes, overload fallback (0011, 0012); queue and retries (0012); `RequestActivity` (0016); `anthropic-version`
   adoption (0006c); M365 (0019b); `bench macro`/`equivalence` (0022); retrofitting sha256 manifests onto 0006 fixture
   trees this goal does not edit.
5. **Evidence plan** (`docs/evidence/0007-canonical-ir-chat-translation.md`, 0002c canonical layout).
   - **Mutation evidence only on committed SHAs.** Code and tests are committed first; each mutation is recorded on
     that clean commit (`commit:` = its SHA, true line numbers), one per run, never batched, never on a dirty tree;
     evidence is committed after. Every `commit:` in a log must satisfy `git merge-base --is-ancestor <sha> HEAD` on
     the PR head.
   - **Re-record after any rebase or merge of `main`.** After a rebase or a merge commit, run `evidence-guard` on the
     new head; every row whose commit is no longer an ancestor of the head, or whose mutated line differs between
     its commit and the head, is re-recorded on the new head before review. `probes/regenerate.json` is
     re-recorded on the final head.
   - Logs `mutations/<id>.red.txt`/`.green.txt` (LF, UTF-8, <= 64 KiB / 600 lines, complete raw output, one run summary
     per invocation), headers `commit:`/`command:`/`mutation:` + `- `/`+ ` or `restored:`; command `dotnet test
     tests/<Project>/<Project>.csproj -c Release -p:RestoreLockedMode=true -- --treenode-filter
     "/*/<Namespace>/<Class>/*" --output detailed --show-test-results all` (TUnit) or `dotnet fsi build.fsx self-test
     --filter <case>` printing `PASS|FAIL <case>` (harness); table `| Id | Mutation | Test | Red log | Green log |
     Result |` with fully qualified names copied from the red log. One id per right-hand-column entry of the
     test-quality table plus one per shared chat member (section D): `probes/parse-mutation-plan.ts` parses this goal
     file's test-quality table and the evidence mutation table with mdast + GFM and writes `mutation-plan.json`
     (`[{area, entry, id, result}]`); `MutationPlanTests` parses it with STJ and asserts every entry has an id and a
     `Result` other than `not run` unless a reason is given. `evidence-guard` passes.
   - Matrix row -> fixture -> test table (generated from `matrix-rows.oracle.json`); clause map
     `0007-canonical-ir-chat-translation/clauses.json` (`[{clause, testFqn | command}]`, J.1-J.10 and every Done-when
     bullet). The CI test steps publish TRX (`--report-trx`, `Microsoft.Testing.Extensions.TrxReport`, already locked)
     as run artifacts. `dotnet fsi build.fsx evidence-clauses --trx <dir>` runs on the TRX artifacts of the CI run for
     the last code commit `C` (the run id is recorded), parses them with `XDocument`, and writes `clauses.check.json`
     (`{commit: C, runId, entries: [{clause, testFqn, outcome}]}`). The evidence commit(s) after `C` may change only
     `docs/evidence/**`, `goals/0007-*.md` and `.harness/evidence-frozen.txt`. `EvidenceClausesTests` parses both
     files with STJ and asserts every clause id has at least 1 entry, every FQN is `Passed`, and `commit` is an
     ancestor of `HEAD` (`git merge-base --is-ancestor`, exit code only). The reviewer checks that
     `git diff --name-only C HEAD` stays inside those paths, the same rule as mutation `commit:` lines; there is no
     "final CI run" input, so committing the evidence does not invalidate it. Corpus summary (counts per kind, expected
     400s, lossy paths seen, `producer` and `enforcement.method` quoted from the manifest); adapter-count output;
     probes with commands and manifests; tokenizer AOT/size record; JIT/AOT counts per RID; CI run id.
   - Merge: squash title `feat: Goal 0007 <title> (#N)`; `Done` first word of `Status:` and the goal-table cell;
     `0007-canonical-ir-chat-translation` appended to `.harness/evidence-frozen.txt` (0007b/0007c likewise if cut).
6. **Mergeable alone.** Yes. Every 0001-0006 smoke case stays green; 0006's native family routing pins unchanged.
   Behavior changes: Messages requests to chat-only/unknown models and to family ids whose default is not
   native-eligible are served via Chat; the pending 400 narrows to exact/normalized `/responses` models; (Part B)
   `count_tokens` served, Chat SSE field rule; (Part C) marker and clamp number text becomes JS-exact for >= 16-digit
   integers and small exponents.
   Size: Part A about 18 h + 4 h mutation recording (IR + lease 2.5 h, decoder 2.5 h, chat encoder + shared shaping
   2 h, response + stream codecs 3 h, selector + lists 1.5 h, corpus workflow + server + driver + redaction + guard
   3.5 h, generators + provenance + mdast/TS checkers 1.5 h, JS serializer 0.5 h, `source-literal-guard` +
   `parsers-only` 1 h); Part B about 5.5 h (counter 2 h, tokenizer + AOT/size 1.5 h, SSE rule 0.5 h, count-mode boundary
   fixtures 0.5 h, evidence 1 h); Part C about 4 h. Part A is the long pole; the cut line is expected to be used
   unless the run is fast.

## Design-doc edits this goal makes (same PR)

- **canonical-ir.md section 3:** buffer lease check in every build (generation compare), not "debug builds"; IR
  members land per goal (list above); outline name -> type name mapping table (section A: `Conversation` prefix,
  unique union member suffixes; `JsonText` -> `ConversationText`, fixture `json-text-escapes` ->
  `conversation-text-escapes`); `ConversationStopReason.Unmapped`; `TranslationFailure` row: request 400 `translation_error` + `code`,
  no `param`; response-side 502 `type:"error"`, no `code`; JS serialization rule for re-serialized JSON (`Kernel/JsJson`).
- **section 4:** fidelity rules 1-3 restated as `WireSelector` with the Messages order including the 0009 pending
  step (no interim Chat route); `SemanticFieldList`/`IgnoredFieldList` seeded with reasons; legacy `output_format` on
  chat = format 400; family ids select on the unmapped id (chat even when the default advertises `/responses`); the
  corpus is the recorded Claude Code corpus + synthetic cases (canonical-ir.md:215 "Claude Code, Codex, Cursor and
  `ghc-search`" narrowed; Codex/Cursor/`ghc-search` move to 0009/0010); dated note on Chat `user` (section D).
- **section 5:** translated path uses the shared chat shaping members (named), `top_k` allowed on the translated
  encoder only; Chat wire uses `SseFieldRule.FetchEventStream` (Part B).
- **section 2:** the inbound adapter and outbound wire interface names that `adapter-count` resolves.
- **section 6/7:** Anthropic stream encoder rules (no ping, error event, non-monotonic stops); the round-trip property
  moves to 0010; fixture families of section I; adapter-count rule (Roslyn, not reflection); JSON provenance
  manifests; vocabulary matrix at depth boundaries (Part C); "throws" tested on every executor.
- **parity-matrix.md:** rows Messages -> Chat, path selection, usage mapping (Chat), `count_tokens` get status;
  deltas: `messages-non-native-pending` renamed/narrowed to `messages-responses-pending`; new `messages-chat-no-choices`;
  `legacy-upgrade` notes the chat-path format 400; `messages-count-tokens-pending` removed (Part B);
  `messages-family-native` text: "kept in 0007; no live test available".
- **slice-map.md / slice-dependencies:** `Kernel/Conversation`, `Kernel/JsJson`; `WireSelection`;
  `MessagesCountTokens` (`-> AnthropicMessagesProtocol`, `-> CopilotChatWire`, `-> ModelResolution`,
  `-> GenerativePipeline` only if it reuses the runner's lease); `CopilotChatWire -> Kernel/Conversation` and
  `AnthropicMessagesProtocol -> Kernel/Conversation` (Kernel is exempt in `SliceDepsGuard.fs:30`, listed for readers);
  `GenerativePipeline -> WireSelection` (exists). Every new edge is named in the PR body (0008 r1 P3-3).
- **harness-and-ci.md:** commands `corpus-capture [--install-only]`, `oracle-regen --check`, `evidence-clauses --trx`
  (goal 0007, none in `gate`); `corpus-guard` and `source-literal-guard` in the guard list, the latter with its
  child-process analyzer hosting and `harness-compile` covering `.harness/analyzers/Ghcp.HarnessAnalyzers.fsproj`; `parsers-only` self-test
  cases; the parsers-only rule (J.10) for new automation; workflow `corpus-capture.yml` (`workflow_dispatch` only,
  install job with network, capture job in `unshare --net` + `setpriv`); CI test steps publish TRX.
- **aot-and-dependencies.md:** tokenizer row outcome (package kept or rank reader) with size delta; a note (not a
  package row) that the harness analyzers use the SDK-shipped Roslyn (`<RoslynTargetsPath>/bincore`) and FCS
  (`<sdk>/FSharp`) in a child `dotnet fsi`; line 503 `JsonText` escapes ->
  `ConversationText` escapes.
- **performance.md:** S5 files exist. **design.md:** 0007 Ready; 0007b/0007c if cut; D3 resolved.
- **follow-ups (`briefs/follow-ups.md`):** existing regex-based harness guards (15 `.harness/*.fs` files reference
  `Regex` on `a2763737`) are candidates for parser rewrites under the owner rule; not in this goal.

## Change log

- **r5 (2026-12-19, Opus).** Review r3 (`g0007-contract-review-r3.md`).
  - r3 P2-1: the analyzer child runs with `WorkingDirectory = <repo root>` so `global.json` picks the MSBuild-reported
    SDK; it reports loaded Roslyn and FCS paths and the runtime directory; `source-literal-guard.sdk-mismatch` fails
    unless both come from that SDK's `Roslyn/bincore` and `FSharp` folders; self-test plants a wrong
    `RoslynTargetsPath`. Author probe: repo-root child loads FCS from `sdk/11.0.101` with 6.0/8.0 SDKs also installed.
  - r3 P2-2: the `tool_result` exemption from `prose-unlisted` now requires every token to be in the committed
    `capture/scratch-vocabulary.json` (or a number, a `/workspace/project` path, or filler); otherwise
    `corpus-guard.prose-tool-result`; the redactor applies the same test in the sandbox and fills failing blocks;
    vocabulary file added to Layout and manifest `files`; new self-test plant.
  - r3 P3-1: `[LoggerMessage]` methods, generated trees, `Half`/`NFloat` stated for `number-format`. P3-2: baseline
    wording names the 2 logger call sites. P3-3: host check only when `Uri.Host` is non-empty; machine-name plant.
    P3-4: the guard's restore honours `--configfile` and `NuGetAudit`.

- **r4 (2026-12-19, Opus).** Review r2 (`g0007-contract-review-r2.md`) and operator decision Q4.
  - r2 P1-1 (analyzer hosting): J.10 now specifies a child `dotnet fsi` that `#r`s the SDK's own Roslyn from
    `<RoslynTargetsPath>/bincore` (5.12.0.0) by absolute path and `#r "FSharp.Compiler.Service"` (resolves to the SDK
    copy, 43.14.102.0), with compile inputs taken from `dotnet msbuild -getItem/-getProperty` JSON parsed by STJ;
    compile-checked by `.harness/analyzers/Ghcp.HarnessAnalyzers.fsproj` with `HintPath` references. Proven by an author
    probe in the OS temp dir (both load in one child; FCS parses harness F#; 0 parse and 0 bind errors on `src`).
    Deviation from the reviewer's text: no pinned `Microsoft.CodeAnalysis.CSharp` package and no `All.fsx` `#r`,
    because the SDK copy is always the same version as the compiler that builds `src/` (so `roslyn-behind` cannot
    arise except by fault; it is still checked) and `build.fsx` may run under `fsion`'s net10.0 daemon. The r3 FCS and
    Roslyn package rows are removed.
  - r2 P2-1 (unbound symbols): generators run through `CSharpGeneratorDriver` with per-directory load contexts
    (15 generators, 18 trees, 0 generator diagnostics, bind errors 37 -> 0); generator failure, bind errors and
    unbound candidate nodes are findings; planted unbound `ToString("R")` proven.
  - r2 P2-2 (number-format): strict rule reinstated and widened to `ToString`/`TryFormat`, text-sink arguments
    (`StringBuilder`, `string.Concat/Format/Join`, `Convert.ToString`, `TextWriter`, `Console`, `Utf8Formatter`,
    `Utf8JsonWriter`, interpolation handler), string `+`, interpolation and boxing to formatter interfaces. Fails on
    any site outside an allowlisted containing member. Baseline re-proven: 15 findings in 9 members, no sink, `+` or
    boxing sites; planted forms found. `CheckUsageReport.Number` reason carries the not-JS-exact note and follow-up.
  - r2 P2-3 (provenance): doc parsers renamed `parse-*.ts` with their own import and input checks;
    `generate-synthetic-corpus.ts` named under check (b).
  - r2 P2-4 (token split): backtick, `=`, `|` delimiters; trailing `.:!?` trim; all classifiers on every token and its
    `@`/`:` parts; scp-style `git@<host>:` via `ssh://`; recursive walk of JSON nested in string leaves; five new
    plants. Scratch git SHAs are redacted (the `blob` class is fail-closed on them).
  - r2 P2-5 (TRX circularity): `evidence-clauses` reads the TRX of the CI run for the last code commit `C`; later
    commits may touch only evidence paths; `clauses.check.json` records `commit` and the test checks ancestry.
  - r2 P2-6 (paths): every corpus path under `tests/Ghcp.CodecTests/Fixtures/Corpus/` (`capture/prompts.json`,
    `capture/response-script.json`, `messages/...`, `count_tokens/...`, manifest); synthetic generator under `probes/`.
  - r2 P3-1: `PATH` passed through `env -i`; `claude --version` check after `--ignore-scripts`; dispatch with
    `ref: <goal branch>` so the precursor is a skeleton; `workflowRunId` non-null on the workflow path.
  - r2 P3-2: evidence links the run and capture log, or includes the driver stdout for a local run.
  - r2 P3-3 and operator Q4 (answered, binding): Q4 is no longer open or a blocker. Prose (system text, tool
    descriptions, and `input_schema` property descriptions) is replaced inside the sandboxed capture step by
    same-byte-length filler with shape, block count and `cache_control` unchanged; structural fields kept; manifest
    `prose` entries record original sha256 and byte length; raw capture deleted inside the sandbox; `corpus-guard`
    prose check parses and proves no captured prose survives, plus an unlisted-long-string fail-closed rule.
    Extension beyond the notes' list: `input_schema` property descriptions are treated as prose (they are
    Anthropic-authored text); keys, positions and all schema structure stay. Client-injected user-turn text that is
    neither a scripted prompt nor `tool_result` content is also filler, and `prose-unlisted` fails closed on any other
    long string, including inside `/messages`.
  - r2 P3-4: scoped-file-list sha256 recorded; full `main` SHA in the header.
  - r2 deviation 3: `removed-symbol` checks the declaration only (reviewer's simpler alternative).

- **r3 (2026-12-19, Opus).** Review r1 (`g0007-contract-review-r1.md`), operator Q3 and the parsers-only owner rule.
  - P1-1 + owner rule: new J.10. Every grep, regex and text-scraping check is replaced by a parser or analyzer:
    `corpus-guard` (STJ walk + `Uri`/`MailAddress`/path/prefix/base64 classifiers, no gitleaks), value-substitution
    redaction through `Utf8JsonReader`/`Utf8JsonWriter`, JSON provenance manifests, TypeScript compiler API generator
    check, F# `oracle-regen --check` instead of `diff -r`, mdast matrix rows and mutation plan, TRX clause check,
    `source-literal-guard` (Roslyn) for all seven Done-when greps and the section D grep, `parsers-only` self-test
    (FCS/Roslyn). Every rule's `a2763737` baseline was proven by an author Roslyn probe (new "Analyzer baselines"
    bullet); a 0-file scope or 0 reach witness fails the guard. No pass condition is text-matched. Deviations from the
    reviewer text: (1) `number-format` keeps three display-text members on an allowlist instead of 0, because the
    probe found `CheckUsageReport` and `ShutdownDrainTracker` sites the reviewer did not list; interpolated doubles are
    counted, not findings, because they reproduce zod/ghc-proxy text pinned by fixtures; (2) `removed-symbol` also
    scans the test projects (4 references today), not only `src`; (3) the pending-text JSON fixture is checked by a
    STJ test, since `source-literal-guard` reads C# only; (4) the r2 OS-check grep is dropped in favour of the existing
    `platform-guard` (probe: 0 outside `Platform/`).
  - P1-2: J.3 states the 3-finding baseline and 0 on the head; the vacuous pathspec is recorded in "Starting point".
  - P1-3: `Conversation`-prefixed IR type names and unique union member suffixes; doc rename sites listed.
  - P1-4 + reference: **behaviour changed to ghc-proxy parity**, no new delta. Selection step 3 applies only to
    `Exact`/`Normalized` resolutions; a family id whose default advertises `/responses` goes to chat with the mapped
    id. Family pin rows all become `chat`. Reference re-pinned to ghc-proxy `ee0b3d5` (`src/` delta from `a2ace26` is
    msc-auth only); manifests record the commit and a clean tree.
  - P2-1: dated `user` note and `DeprecatedFieldFixtureTests`. P2-2: reference pin as above. P2-3: numeric thresholds
    (1,296 matrix cases, 39/39/65 boundary cases, distinct corpus bodies, mutation ids from the parsed table). P2-4:
    adapter count by Roslyn. P2-5 and operator Q3: Linux-only capture; install (network, Actions ubuntu job or
    `--install-only`) separate from capture (`unshare --net` + `setpriv` non-root, or `--network none` non-root
    container); `workflow_dispatch` workflow landed by a precursor PR, or the harness command; the driver checks OS,
    uid, interfaces and a TEST-NET-1 connect through APIs; `corpus-manifest.json` records `producer`, `cliPackage`
    and `enforcement`; `corpus-guard` parses and checks them; the non-Linux env-var path is removed; unserved paths
    fail the run. P2-6: Part C (0007c) accepted; cut line stated in failure control. One deviation: all three
    `issue-path-root` fixes stay in Part A, because the guard requires 0 on the head and the fix is three call sites.
  - P3-1: open operator question Q4 (verbatim Claude Code prompts) with a default. P3-2: count_tokens case/slash 404
    pinned. P3-3: `clauses.json` + TRX check. P3-4: J.2 member sets enumerated by code.
  - `README.md` and the `Corpus producer:` header value are gone: the corpus manifest is the single home of the
    producer and enforcement fields. `GhcpApplication.cs` references carry `src/Ghcp/Hosting/`.

- **r2 (2026-12-19, Opus).**
  - Re-anchored every starting-point reference and file:line to `main` `a2763737` (0006 merged as PR #16); removed the
    stacked-on-0006 prerequisite and the `8147df0` citations. New facts from the merged code: the runner/decision line
    ranges, `StreamUsesSpecFieldRuleForChat` pinning Spec on Chat, the ordinal generative-path middleware, the
    `ValidateOptionalBoolean` hardcoded path, the `EvaluateArrayPredicate` stream/DOM split, the 36-row family pin
    split, the mock catalog, and the `JsonText` name collision (IR type becomes `ConversationText`).
  - Applied operator Q2: narrowed pending 400 for `/responses` models (including chat+responses models and the format
    case), no temporary Chat route.
  - Applied operator Q1: corpus generated by `claude -p` against a loopback-only capture server, redacted, plus
    synthetic cases; `corpus-guard` with a planted-hit self-test; `Corpus producer:` header line and
    `CorpusProvenanceTests`. Removed the pending markers and the "Section H blocked" activation rule.
  - Folded in review lessons as section J and matching Done-when rows: generated oracles only with sha256 manifests,
    provenance test and byte-stable regeneration; stream-vs-DOM matrix at 15-17/31-33/63-65 over four shapes and every
    vocabulary member; no hardcoded issue paths; zod boundary parity with unsafe integers and a sibling sweep; JS
    number and key-order parity through one Kernel serializer (fixing three `ToString("0")` sites on `main`);
    "throws" tested on every executor; catchable mutations on the production copy; pins updated not deleted;
    editor-version pin on `/v1/messages`; full CI green with run id; mutation evidence only on committed ancestor SHAs;
    re-record after any rebase or merge.
  - Added greps (`[property]`, `ToString("0")`), filtered counts (corpus provenance, oracle provenance, vocabulary
    matrix, JS serializer, validator boundary), test-quality rows, and a corpus failure-control rule. Cut line kept
    (Part A now includes sections H-J; Part B adds count-mode boundary fixtures). Size re-estimated (Part A ~21 h,
    Part B ~5.5 h).
- **r1 (2026-12-18, Opus).** Initial refinement against 0006 at `8147df0`, replacing the Provisional text; open
  questions Q1 (corpus source) and Q2 (Messages for `/responses` models before 0009).

## Implementer notes from the final contract review (r4, non-blocking)
- Before capture, check the Read tool-result format. Line-number prefixes can make every tool result over 200 bytes
  fall back to filler. That is safe, but it loses real samples.
- Record in the corpus manifest how many blocks were replaced in each case.
