# 0007a - Canonical IR: Messages <-> Chat translation and wire selection (synthetic fixtures)

Status: Ready (r12 2026-12-19, Opus).
- r6 split the r5 contract `0007-canonical-ir-chat-translation.md` into four goals:
  - this file;
  - [0007b](0007b-real-request-corpus.md), the recorded corpus;
  - [0007c](0007c-rewriter-number-hardening.md), now also holding J.3 and J.5-Messages;
  - [0007d](0007d-count-tokens-tokenizer.md), count_tokens.
- r7 applies split review r1.
- History is in the change log. There are no open operator questions.
Prerequisites: 0006 merged (`main` `a2763737`, `a2763737eb3eae0fd5d37dea5a2f3daf9fe44102`, "feat: Goal 0006 Messages
native passthrough (#16)"). Branch from `main`; no stacking. 0008 may still be in review on
`feat/0008-responses-passthrough` (see "Stacking"). This goal does not need the corpus capture workflow, a Claude Code
install or a Linux sandbox.
Starting implementation: snapshot `refs/wip/g0007-sol-1` (`eb4bd07`). It is an r5 Part A implementation and has
not been accepted. The ref exists only in the implementer host's local repository. It already contains most of sections A-E, I and J. The corpus-capture files in it belong to 0007b; the
split note lists them. The implementer reuses what passes the Done-when below and removes what belongs to 0007b.
Split from 0007:
- 0007b: the recorded corpus. Prerequisite 0007a plus the precursor workflow PR.
- 0007c: Part C hardening plus J.3 and J.5-Messages. Provisional; prerequisite 0007a.
- 0007d: Part B count_tokens, tokenizer and Chat SSE rule. Provisional; prerequisite 0007a and 0007c. It was
  formerly the `0007b` stub and was renamed because the corpus goal takes that letter. The text that 0007c and 0007d reference stays in this file under "Deferred
contract text".
Expected rebase conflicts (only if 0008 merges first): `GenerativePipelineRunner.cs`, `PassthroughDecision.cs`,
`GhcpEndpointMap.cs`, `src/Ghcp/Hosting/GhcpApplication.cs`, `MockEndpointMap.cs`, parity-matrix delta table,
`.harness/slice-dependencies.txt`, `docs/design/slice-map.md`.
Design: [canonical-ir](../docs/design/canonical-ir.md) (sections 2-7, especially 3 IR outline and buffer ownership, 4
fidelity rules 1-6, 5 `CopilotChatWire` ops and headers, 6 stream pipeline, 7 test contract); D5 in
[design.md](../docs/design.md); decisions 5, 6, 7, 15; [performance](../docs/design/performance.md) (S5, line 151).
Parity rows: Messages -> Chat translation (+ stream transducer, tool-argument buffering); path selection (native >
responses > chat; structured-output rule; unknown model -> chat); usage mapping (Chat). `POST /v1/messages/count_tokens`
(parity-matrix.md:16) is 0007d.
Reference: ghc-proxy `ee0b3d5` (`ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f`, read-only working-tree HEAD on 2026-12-19,
clean `git status --porcelain`), one commit after the v0.12.6 release commit `a2ace26`. Its `src/` delta from
`a2ace26` is `src/clients/msc-auth.ts` and `src/clients/msc-auth-payload.ts` only, outside this goal's import closure,
so every line citation below holds at both commits. Every generator records `git -C <ghc-proxy> rev-parse HEAD` and
an empty `git status --porcelain` in its manifest (`ghcProxyCommit`, `ghcProxyClean`) and refuses to write otherwise;
`TranslationOracleProvenanceTests` asserts that all manifests carry the same full commit and that the evidence names
it. If ghc-proxy has moved, the generators run against a detached worktree of ghc-proxy at this commit. Re-pinning is
an operator decision (stop and report).
Verified 2026-12-18 by the author (code read + Bun 1.4.5 probes `p1-strategy`, `p2-request`, `p3-nonstream`, `p3b`,
`p4-stream`, `p6-count`, `p7-misc`, OS temp dir, `fetch` stubbed, loopback only), 2026-12-19 (`g7r2probe`: JS number
and key-order serialization) and by review r1 (`r1.ts`-`r3.ts`, 22 of 23 claims matched; the two mismatches are fixed
here). The count_tokens citations serve 0007d:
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

0006 serves Messages natively. For every other Messages request it answers `400 ... until the Chat and Responses paths
exist (Goal 0007)`. ghc-proxy sends those requests to Copilot `/chat/completions` (or `/responses`) through its
Anthropic adapter. This goal builds the first cross-protocol path the binding way (decision 5):
- Anthropic Messages inbound adapter -> canonical IR -> `CopilotChatWire` outbound adapter;
- the reverse path for responses and streams;
- wire selection as one pure function.

Every behavior claim is pinned by an oracle that ghc-proxy generates from synthetic inputs. The goal makes **no claim
of fidelity to real Claude Code traffic**: the recorded corpus, its capture sandbox, its guard and its minimum counts
are [0007b](0007b-real-request-corpus.md). This split exists because the r5 contract tied the translation path to a
capture that could not run. Claude Code 2.1.352 did not start after an `--ignore-scripts` install. 2.1.100 requested
`GET /` on the capture mock, so the capture aborted with 28 synthetic requests and 0 real ones.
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
  (0006 r1 P1-2); 0007d flips it with a ghc-proxy-generated oracle; 0007a leaves it unchanged.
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
  `is_error`, ...), plus every further key a synthetic case (section H) shows; 0007b extends the list from the recorded corpus. Any decoded field on neither list and not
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
  every synthetic corpus `*.out.chat.json` and `bench/scenarios/s5/upstream.chat.json`, and asserts that the root object has no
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


### H. Synthetic request fixtures (no recorded corpus)

- **What this goal commits.** Synthetic Messages request cases only, under
  `tests/Ghcp.CodecTests/Fixtures/Corpus/messages/synthetic/`. They are produced by
  `docs/evidence/0007a-canonical-ir-chat-translation/probes/generate-synthetic-corpus.ts` under the provenance rule
  of section I: inputs only, and each case is validated through ghc-proxy's `parseAnthropicMessagesPayload` before it
  is written. Each case has `<case>.json` (request), `<case>.meta.json`, `<case>.oracle.json` and, when the oracle
  is 2xx, `<case>.out.chat.json`. Cases cover at least:
  - subagent marker variants and the compact summary turn;
  - `search_result`, `document` and `tool_reference` blocks;
  - `mcp_tool_use` and `server_tool_use` history;
  - `service_tier`, built-in and toolset tools, `tool_addition`/`tool_removal`;
  - `context_management`, `container`, `mcp_servers`, legacy `output_format`;
  - `metadata.user_id`, `top_k`, `disable_parallel_tool_use`;
  - `cache_control` on every block kind.
  The snapshot holds 28 such cases.
- **Label.** Every synthetic `meta.json` carries `"source": "synthetic"`. Every test display name that replays these
  cases includes `synthetic`. The evidence calls them synthetic fixtures. No text in this goal's tests, evidence or
  design edits claims fidelity to real Claude Code traffic, and no count of recorded requests appears anywhere.
- **What this goal does not commit** (all of it is [0007b](0007b-real-request-corpus.md)):
  - any file under `Fixtures/Corpus/**/claude-code/`, `Fixtures/Corpus/count_tokens/` or `Fixtures/Corpus/capture/`;
  - `corpus-manifest.json`;
  - `corpus-guard`;
  - `corpus-capture` and `.github/workflows/corpus-capture.yml`;
  - the mock's `--messages-script` mode;
  - `cli-install.json` and any capture log;
  - a test that asserts a recorded or unique corpus minimum.
  `SyntheticCorpusLayoutTests` enumerates `Fixtures/Corpus/` and asserts two things: every file is under
  `messages/synthetic/`, and every `meta.json` there has `source` = `synthetic`. On 0007b's head this test is replaced
  by that goal's layout rule.
- **Replay** (offline; no `claude`, no network). `CorpusTests` runs each synthetic request through decode -> select
  (on a chat-only catalog entry) -> encode, and checks three things:
  - (a) it produces 0 unexpected 400s; each expected 400 is listed in its `meta.json` with its `SemanticFieldList`
    entry;
  - (b) every dropped field appears as `lossy_field_ignored:<path>` or as a named lossy effect;
  - (c) the encoded upstream body equals the ghc-proxy oracle generated from the same file, modulo listed deltas.
  Case enumeration is a `MethodDataSource` over the directory. A directory with 0 cases fails the source, so an empty
  tree cannot pass.
### I. Oracle fixtures, provenance, mock, bench

- **Oracles are generated by running ghc-proxy; hand-written oracles are forbidden.** Every oracle file (request,
  response, stream, error bodies with `oracleStatus`, count values, tokenizer ids, the JS-number table, selection rows,
  corpus `out.chat` oracles) is written by a committed generator under
  `docs/evidence/0007a-canonical-ir-chat-translation/probes/` that imports ghc-proxy (or `gpt-tokenizer`, or for the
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
  `Fixtures/JsJson/`, `Fixtures/Corpus/messages/synthetic/*.oracle.*`, `Fixtures/ModelResolution/claude-family.oracle.json`, the edited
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
  is empty and `ghcProxyCommit` equals the manifests' commit. `evidence-clauses --verify` (Done when 6) also asserts
  that `head` equals the code commit `C`, so no reviewer comparison remains.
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
  stream. The tokenizer values serve 0007d and are inert here. The `--messages-script` capture mode is 0007b.
- `bench/scenarios/s5/` (S3 request, chat-shaped `response.sse` with 200 chunks incl. tool-argument fragments and a
  usage-only trailer, `upstream.chat.{json,oracle.json,meta.json}`), `stage: pre-parity`. `bench micro` gains
  `AnthropicDecode`, `ChatEncode`, `ChatSseDecode`, `AnthropicStreamEncode` over S3/S5 (numbers recorded, no
  threshold).

### J. Carried review lessons (binding; from 0006 r1-r4, the Neon PR #16 gate, 0008 r1-r2)

1. **Stream-vs-DOM equality at capacity boundaries.** (First half = 0007c; 0007a owns only the last sentence, the
   new request decoder's depth fixtures.) A generated CodecTests matrix
   (`RewriteVocabularyMatrixTests`) runs `JsonStreamRewriter` against the DOM executor at nesting depths 15, 16, 17,
   31, 32, 33, 63, 64, 65 for four shapes (objects; arrays of arrays; alternating starting with an object; alternating
   starting with an array) and for **every** member of `JsonRewriteOpKind`, `JsonPatchPredicate`,
   `JsonSubtreeProducer` and `JsonStringTransform` (`Enum.GetValues<T>()`). Each case asserts canonical equality and
   that the op had an effect, or that both executors throw `NotSupportedException`. The latent
   `EvaluateArrayPredicate` split (`JsonRewritePredicates.cs:72-86` vs `JsonRewriteStream.Arrays.cs:342-350`) is
   resolved so the matrix passes. The new request decoder gets the same depth set: oracle fixtures with `tool_use.input`,
   `input_schema` and `tool_result` content nested at each depth, decoded and encoded equal to the ghc-proxy oracle.
2. **"Throws for unimplemented" is tested on every executor.** (0007a: IR encoders and `ConversationStreamEvent`
   kinds; JsonRewrite vocabulary members are 0007c.) Every member the contract says throws (JsonRewrite
   vocabulary members, IR union members an encoder does not implement yet such as the 0009-deferred ones once
   declared, unknown `ConversationStreamEvent` kinds) has a test that drives **both** the streaming and the DOM path
   (and, for IR encoders, both the non-stream response encoder and the stream encoder). A test that calls only one
   producer does not count. The member sets are enumerated, never listed in prose: `Enum.GetValues<T>()` for the
   rewrite vocabulary and for enum-shaped IR members, and for closed-record unions the nested member types listed by
   `source-literal-guard` (Roslyn) into `ir-union-members.json`, which the test parses with STJ and compares with its
   own case list.
3. **Issue paths are never hardcoded.** (Moved whole to 0007c by the 0007a cut line. On the 0007a head the
   `issue-path-root` rule carries the 3 baseline sites on its allowlist with reason `0007c`; 0007c removes them.) Every validation issue path is built by appending to the caller's incoming
   path. `ValidateOptionalBoolean` (`.Fields.cs:387-393`) takes a path, as do the two root-field helpers in
   `OpenAiChatRequestValidator.Fields.cs:182,236` that build `[name]` today (correct now, same hazard). Check:
   `source-literal-guard` rule `issue-path-root` (J.10) reports exactly these 3 findings on `a2763737` (baseline in
   "Starting point"; recorded in the evidence) and 0 on the 0007c head. Messages mode gets generated invalid fixtures for
   the same nested paths; count mode (0007d) gets generated
   invalid fixtures for nested paths (system `tool_addition`/`tool_removal` `tool.name`/`server_name`, nested
   `tool_result` content, `messages[i].content[j]` blocks) with `param:"anthropic.messages.count_tokens"`.
4. **JS number formatting and key-order parity wherever JSON is re-serialized.** One Kernel serializer
   (`Kernel/JsJson/JsJsonWriter.cs` + `JsNumberText.cs`) implements `JSON.stringify` and `String(number)`: shortest
   round-trip digits, JS exponent form (`e+21`, `e-7`), `-0` -> `0`, integer-like keys first ascending, lone
   surrogates escaped, U+2028/2029 raw. Used for `arguments`, `*_tool_result` content, the non-stream `input`
   re-emit, (0007d) every count_tokens `JSON.stringify` input, and (0007c) the three `main` sites
   (`SubagentMarkerValue.JsNumber`, both `ClampNumber` formatters; 0008's `ResponsesResourceQuery.FormatJsNumber` too
   if 0008 merged first). Check:
   `source-literal-guard` rule `number-format` (J.10) reports exactly the 15 baseline findings in 9 members on
   `a2763737` and, on the 0007a head, findings only inside the allowlisted members of J.10 (6 members, plus the three
   JS-number members with reason `0007c` until 0007c lands). Oracle: `Fixtures/JsJson/*.oracle.json` generated by Bun
   over >= 60 numbers (0, -0, 1, 1.0, 1E2, 0.1+0.2, 5e-7, 1e-7, 1e21, 1e21-1 neighbours, 2^53-1, 2^53, 2^53+1,
   12345678901234567, 123456789012345678901, 1.5e300, -1e300, max/min double, subnormal) and >= 10 key-order
   objects; `JsJsonTests` assert byte equality.
5. **zod boundary parity, including unsafe integers, no early returns.** (Moved whole to 0007c by the 0007a cut line;
   kept here as the text 0007c references.) Generated validator fixtures (both modes:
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
    in the test lockfiles). No `System.Text.RegularExpressions` reference, no `git grep`/`grep`/`diff` invocation
    (exception: `git` commands whose output is NUL-separated structured data or a single object id, namely
    `git diff --name-only -z`, `git log --format=%H -z`, `git log -1 --format=%s%x00 <sha>` (one NUL-terminated
    field), `git rev-list` and `git merge-base`; file bytes, namely
    `git show <rev>:<path>`, which are then parsed; an exit code only, namely `git merge-base --is-ancestor`; or
    tree setup, namely `git worktree add --detach`), and no
    line or substring scraping in any new file under `.harness/`, `tests/`, `tools/` or
    `docs/evidence/0007a-*/probes/`. Lexical checks are allowed only on values a parser has already produced: ordinal
    equality, `StartsWith` or `Contains` against a typed rule table, applied to a JSON string leaf, a Roslyn
    `Token.ValueText`, a `Uri` component, a `MailAddress`, or a path segment. The one remaining lexical step (0007b) is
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
         **Test projects.** For rules whose scope includes `tests/` (`test-timeout`, and the test scan of
         `removed-symbol`), the guard also runs `dotnet restore --locked-mode` and the same `-getItem`/`-getProperty`
         query on `tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj` and `tests/Ghcp.HostTests/Ghcp.HostTests.csproj`.
         Each project becomes its own `CSharpCompilation`, with its generators run as for `src`, so `Timeout` arguments
         and `Task.Delay` overloads are bound symbols, never syntax guesses. The same restore and query run inside the
         `a2763737` bootstrap worktree. The evidence records the guard's added runtime, against the 16 s measured for
         `src` only.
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
        (constants and fields are not findings); 3 now; on the 0007a head exactly those 3, allowlisted with reason
        `0007c`, and any other site fails; 0 after 0007c;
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
        - until 0007c lands: `SubagentMarkerValue.JsNumber(double)`, `JsonRewriteProducers.ClampNumber(...)`,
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

- No live Copilot call. Re-read the reference at `ee0b3d5` (header "Reference"). Write and run the generators of
  section I before the matching code. Where a generated oracle disagrees with an "Oracle findings" bullet, follow the
  oracle and update the bullet in this file.
- The Roslyn, FSharp.Compiler.Service and STJ checks of J.10 are written before the code they check. Their
  `a2763737` baselines ("Starting point", including the scoped-file-list sha256 and 0 bind errors) are reproduced
  first. A rule that does not reproduce its baseline is fixed before any other work relies on it.
- Start from `refs/wip/g0007-sol-1`. Move the 0007b and 0007c files out (split note).
- Rename the evidence tree to `docs/evidence/0007a-canonical-ir-chat-translation[.md]`, and re-point every constant
  that names the old goal or evidence path. On the snapshot these are:
  - `.harness/EvidenceClauses.fs:13,40`;
  - `.harness/OracleRegen.fs`;
  - `tests/Ghcp.CodecTests/EvidenceClausesTests.cs:8`;
  - `tests/Ghcp.CodecTests/TranslationOracleFiles.cs`;
  - `probes/parse-mutation-plan.ts:12-13`, which reads `goals/0007-canonical-ir-chat-translation.md`;
  - `probes/check-generators.ts:16`;
  - every `probes/*.manifest.json` path.
  The `oracle-regen --check` run and `TranslationOracleProvenanceTests` fail on any missed constant. Then verify the remaining code against the Done-when
  below. Nothing from the snapshot counts as evidence until it is re-run on this goal's commits.

## Stacking

- 0008 is in review on `feat/0008-responses-passthrough` (head `6518bd4` on 2026-12-19). Both goals edit the runner,
  `PassthroughDecision`, the mock, the endpoint map, the `GhcpApplication` path list and the delta table. 0007a owns
  `RequestBufferLease`, `WireSelector` and the JS serializer.
  - If 0008 merges first, 0007a rebases with 0008's tests unchanged. It moves the Responses handler onto the lease and
    the Responses decision into the selector (`OpenAiResponses` -> `CopilotResponses` or its 400s), folds
    `FormatJsNumber` into `JsNumberText`, and reuses 0008's provenance helper instead of a copy.
  - If 0007a merges first, 0008 adopts all of these.
- 0007b (recorded corpus) builds on 0007a's decoder, selector, encoder, synthetic layout and `CorpusTests`.
- 0007c (Part C hardening, plus J.3 and J.5-Messages from this split) and 0007d (count_tokens, tokenizer, Chat SSE
  rule) are independent of 0007b.
  - 0007c needs 0007a. It consumes `source-literal-guard`, the reason-`0007c` allowlist entries and
    `Kernel/JsJson/JsNumberText`, all of which 0007a creates.
  - 0007d needs 0007a and 0007c. Its count-mode fixtures need the J.3 and J.5 validator fixes.
- 0009 replaces the `messages-responses-pending` 400 with the Responses path and adds the IR members listed as
  deferred. The round-trip property where both directions of a protocol exist is 0010.
- 0011 widens `ModelResolutionScope` (D5) and may move family-mapped ids only through a dated quirk entry.
- 0012 removes `queue-pending`; 0016 records effects.

## Done when

**Shared clauses.** Every item below uses these clauses.

> **Counts (R-COUNTS).** Every filtered-count command is
> `dotnet test tests/<Project>/<Project>.csproj -c Release -p:RestoreLockedMode=true -- --treenode-filter "<filter>"
> --report-trx --report-trx-filename <Class>.trx --results-directory artifacts/counts/<project>/<rid>`.
> - The count is `TestRun/ResultSummary/Counters/@passed`, read with `XDocument` (namespace
>   `http://microsoft.com/schemas/VisualStudio/TeamTest/2010`) by `.harness/TrxCounters.fs`. Whichever of 0012, 0007a
>   or 0002d-2 lands first adds that file; the others reuse it.
> - The item fails on any of these: a missing TRX; a missing `Counters` element; a non-integer attribute;
>   `@failed` > 0; a count below its threshold; a filter that matches no test (exit code 8, or `@total` = 0).
>   `dotnet fsi build.fsx trx-counts --trx artifacts/counts --thresholds <thresholds.json> --out <counts.json>` applies
>   the thresholds and exits 1 on any failure. The output `counts.json` records
>   `{class, project, rid, total, passed, failed, threshold}`.
> - **Thresholds are contract literals.** `probes/parse-mutation-plan.ts` already parses this goal file with mdast. It
>   also extracts the item 3 list as `[{class, project, threshold}]` into `count-thresholds.oracle.json`, which is
>   manifest-listed. `CountThresholdsTests` (CodecTests, STJ) asserts that the committed `count-thresholds.json`, the
>   file `trx-counts` reads, equals that oracle entry for entry. A lowered threshold therefore fails, and it is a
>   mutation row.
> - Console text is never parsed.

> **Self-test results (R-SELFTEST).** `dotnet fsi build.fsx self-test --json <path>` writes
> `{schema:1, cases:[{name, status}]}`, with `status` one of `pass|fail|not-run`. The goal adds the option; 0002d-2's
> `--results <path>` supersedes it.
> - Each named case is checked by parsing that file with STJ: the case exists and `status = "pass"`.
> - A `--filter` that matches zero cases exits 1.
> - Must-fail: on `main` (`a2763737`), `self-test --filter no-such-case` exits 0; on this goal's head it exits 1.

> **Behavior must-fail.** On `main` (`a2763737`) the item 3 filters `AnthropicToChat*`, `WireSelector*`,
> `RequestBufferLease*` and HostTests `MessagesTranslatedParity*` match 0 tests, so `trx-counts` exits 1. The S5
> smoke cases of item 4 are absent there too, and `smoke-expected.json` fails on them.

1. **Gate and CI.**
   - `dotnet fsi build.fsx gate --json` exits 0. In its JSON every check has `status` `pass`, and the `guards` group
     includes `source-literal-guard`. `loc-guard` passes: no hand-written file over 1,000 lines, and ratcheted files
     do not grow.
   - `HarnessBaselineTests` (CodecTests) compares files between `git show <B>:<path>` and the working tree, where `<B>`
     is `git merge-base HEAD origin/main`. CI fetches `origin/main` with `fetch-depth: 0`. The comparison is always
     against the PR's own base, so the test never blocks a later goal. When `HEAD` equals `<B>`, which is the case on
     `main` itself, the test passes trivially.
     - It parses `.harness/loc-ratchet.txt` as a list of path rows and asserts that it adds no path.
     - It parses `Directory.Packages.props` with `XDocument` and asserts that every added `PackageVersion` id is in the
       union of the `docs/evidence/*/allowed-packages.json` files changed between `<B>` and `HEAD`. Those files are
       found with `git diff --name-only -z` (NUL-split). If no such file changed, as in a non-goal `chore:` PR, the
       allowlist is empty, so a package can only be added by a PR that commits an `allowed-packages.json`.
       - For 0007a the file is `[]`.
       - 0007b's file is `["YamlDotNet"]`.
     - It also asserts that every added `PackageVersion` id appears in an `aot-and-dependencies.md` row. The rows are
       read from `probes/aot-rows.json`. A dedicated doc parser, `probes/parse-aot-rows.ts` (mdast + GFM; its only input
       is `docs/design/aot-and-dependencies.md`, under the `parse-*` checks of section I), writes that file and
       `parse-aot-rows.manifest.json`. `regenerate.json` and `oracle-regen --check` include it, and
       `TranslationOracleProvenanceTests` covers it. So no package can be added without a
       doc row.
     - It does not check the test-timeout baseline; `source-literal-guard` owns that check (one copy).
   - The PR CI run on the final head has `conclusion` `success` for every job: win-x64, linux-x64 and osx-arm64
     (`test`, `test --aot`, `smoke`), `guards` and `egress-deny`. This is read with
     `gh run view <id> --json jobs,conclusion` and parsed as JSON. The run id is recorded in the evidence.
   - Zero IL2xxx/IL3xxx warnings (the build treats warnings as errors). No new NuGet package (checked by
     `HarnessBaselineTests`). Roslyn and FCS are the SDK's own copies (J.10 hosting), not packages.
   - **Test timeouts and sleeps.** The `source-literal-guard` rule `test-timeout` uses Roslyn over the test
     compilations.
     - **Scope.** The whole `tests/` tree, so the scope is never empty and `empty-scope` cannot fire on `main` or on a
       PR that adds no test.
     - **Findings.** Each of these is a finding:
       - a `[Test]` method that has no `Timeout` attribute;
       - a `[Test]` method whose bound `Timeout` argument is greater than 10,000;
       - a bound call to `Thread.Sleep`;
       - a bound call to `Task.Delay`, unless it binds to an overload with a `TimeProvider` parameter, or to the
         `(Timeout.Infinite, CancellationToken)` form, which blocks until cancelled and does not sleep.
     - **Frozen baseline (expected counts from review r4's heuristic on `a2763737`; the Roslyn run is authoritative).** The rule's report on `main` has:
       - **258** `[Test]` methods in 49 files with no `Timeout` attribute at method or class level;
       - **41** `Timeout` attributes over 10,000 ms, in CodecTests `ChatRequestFactsDifferentialTests`,
         `ModelCatalogTests` and `JsonStreamRewriterTests`, and in HostTests including `AuthEnvProxyTests`,
         `BannerDrainTests` x7, `Catalog*` x5, `CheckUsageCommandTests` x9, `EditorVersionHeaderTests` x5,
         `EnvProxyTests` x2 and `ProxyCredentialTests` x2;
       - **1** `sleep` finding (`GhcpCliTests.cs:62`, `Task.Delay(TimeSpan.FromSeconds(3), ct)`). The other 4
         `Task.Delay` sites bind exempt overloads: `EditorVersionResolverTests.cs:174` (`Timeout.Infinite` plus a token)
         and `M365BrokerCredentialTests.cs:241,246,251` (`TimeProvider`).

       The implementer runs the rule once on `a2763737` and commits its exact report as
       `docs/evidence/0007a-canonical-ir-chat-translation/test-timeout-baseline.json`: `{schema:1, commit:"a2763737...",
       entries:[{member, kind}]}`, where `member` is the Roslyn `ToDisplayString()` of the containing member and `kind`
       is `missing|over|sleep`.
       - **The Roslyn run is authoritative.** The review r4 numbers (258 missing in 49 files, 41 over, 1 sleep) come from
         a text heuristic. If the Roslyn counts differ, record both counts and the per-member diff in the evidence, and
         continue.
       - **Stop and report** only if `missing` or `over` differs by more than 10%, or if any `sleep` entry other than
         `GhcpCliTests` appears.
       - The mechanical bound is the exact-set check against the `a2763737` re-run (below), not these prose numbers.

       That file **is** the rule's `pre-0007a` allowlist. Later PRs cannot grow it: the guard bounds the `HEAD` entries
       by the copy at the commit that added the file, and by the `<B>` copy. (`evidence-frozen.txt` freezes mutation
       evidence only, not file content.)
     - **Fix on touch.** Entries are keyed by `ToDisplayString()`, which includes the parameter list. If a baseline
       member is renamed or its signature changes, its old entry goes stale. The member then has to comply: a `Timeout`
       of 10 s or less, and no sleep. Remove-only forbids re-adding it under the new key. To avoid that, keep the
       signature unchanged. This applies to 0007a's own edits to baseline members: the J.7 pin tests
       (`ClaudeFamilyRoutingPinTests`, `PassthroughDecisionTests`) and the J.8 `EditorVersionHeaderTests` (15 s, in the
       baseline). Stale entries are allowed, but the evidence lists them.
     - **Head rule.** 0 findings outside the baseline file and the reason-tagged entries in `source-literal-rules.json`.
       Files added in 0007a are never baseline: they must carry `[Timeout(<= 10_000)]` and use no sleep. On the snapshot,
       `JsJsonTests.cs` (4 `[Test]`, 0 `Timeout`) and `RequestBufferLeaseTests.cs` (7 `[Test]`, 1 `Timeout`) violate this
       and are fixed in 0007a.
     - **Remove-only (in `source-literal-guard`, harness, STJ; one copy).** The guard evaluates two bounds:
       - **Upper bound: the baseline file.** The guard reads `test-timeout-baseline.json` at `HEAD`. Its entries must
         be a subset of the frozen literal's entries at the commit that first added it. That adding commit must have
         the subject prefix `feat: Goal 0007a ` and be an ancestor of `HEAD`. The subject is read with
         `git log -1 --format=%s%x00 <sha>`, and the prefix test is an ordinal `StartsWith` on that one parsed field,
         the same way `evidence-guard` reads squash subjects; otherwise the entries are bounded by the
         `a2763737` re-run below. So a delete-and-re-add cannot reset the bound. That commit is found with
         `git log --diff-filter=A --format=%H -z -- <path>`, NUL-split, and read with `git show`.
         - **Bootstrap (first PR).** On the 0007a PR the file is new, so the frozen literal is the `HEAD` copy.
           - The check is that the file's `commit` equals `a2763737eb3eae0fd5d37dea5a2f3daf9fe44102`, and that its
             entry set **equals** the set the rule reports on that tree.
           - The guard re-runs the rule over `git worktree add --detach <tmp> a2763737`, with the restore and MSBuild
             query of J.10 step 1 run in that worktree, for `src` and both test projects.
           - The bootstrap runs **only when the baseline file is absent at `<B>`**, which is true on the 0007a PR only,
             and when the adding-commit check falls back. Later `guards` jobs do not pay for it.
       - **Merge-base bound.** When the file exists at `<B>` (`git merge-base HEAD origin/main`), the `HEAD` entries
         must also be a subset of the `<B>` entries. If the file is absent at `<B>`, the frozen literal is the only
         bound.
       - A reason-tagged entry in `source-literal-rules.json` for this rule must name a goal other than `pre-0007a`.
     - **Proofs** (self-test plants exercising that same guard code):
       - `test-timeout.planted-missing`: in an added temp file, a `[Test]` without `Timeout`, expected `FAIL`;
       - `test-timeout.planted-over`: a `[Timeout(30_000)]`, expected `FAIL`;
       - `test-timeout.planted-sleep`: a `Thread.Sleep` and a `Task.Delay(TimeSpan)`, expected `FAIL`;
       - `test-timeout.planted-delay-exempt`: a `Task.Delay(delay, timeProvider, ct)`, expected `pass`;
       - `test-timeout.baseline-readded`: in a temp history, the baseline file is deleted and then re-added with one
         extra entry by a commit whose subject is not `feat: Goal 0007a`, expected `FAIL`;
       - `test-timeout.allowlist-grow`: an entry not in the frozen literal is added to a temp copy of the baseline file,
         expected `FAIL`;
       - `test-timeout.baseline-bootstrap`: a temp copy whose baseline `commit` is not `a2763737`, or which contains an
         entry the `a2763737` run does not report, expected `FAIL`;
       - `test-timeout.docs-only`: a tree that adds no test file, expected `pass` (the must-fail for the empty-scope
         regression).
   - Egress 0 violations, read from the `test-egress` gate check.
2. **R-SELFTEST cases at `pass`:**
   - `source-literal-guard.<rule>` for every rule in `.harness/source-literal-rules.json`;
   - the comment and identifier non-findings;
   - `.empty-scope`, `.parse`, `.roslyn-behind`, `.unbound`, `.generator-failed`, `.sdk-mismatch`;
   - `number-format.<form>` for `sb.Append(d)`, `$"{d}"` and `"x" + d`;
   - `adapter-count.second-adapter`;
   - `parsers-only.<file>` for every added or modified harness, test and tool file, plus `parsers-only.planted-regex`
     and `parsers-only.planted-regex-modified` (a regex inserted into a new member of an existing `.harness/*.fs`
     file in a temp copy, expecting `FAIL`);
   - `evidence-clauses.path-outside` (item 6);
   - `self-test.zero-match` (a zero-match filter exits 1).

   **Expected list (contract literal).** `docs/evidence/0007a-canonical-ir-chat-translation/selftest-expected.json` is
   written by hand from this item and committed. It is never generated from the harness. It holds:
   - the exact names `source-literal-guard.<id>` for the rule ids `chatwire-max-tokens`, `chat-extension-literal`,
     `gpt5-literal`, `pending-text`, `removed-symbol`, `issue-path-root`, `number-format`, `adapter-count` and
     `test-timeout`;
   - `.comment`, `.identifier`, `.empty-scope`, `.parse`, `.roslyn-behind`, `.unbound`, `.generator-failed`,
     `.sdk-mismatch` and `.clean`;
   - the three `number-format.<form>` names, `adapter-count.second-adapter`, `parsers-only.planted-regex`,
     `parsers-only.planted-regex-modified`, `test-timeout.planted-missing`, `.planted-over`, `.planted-sleep`,
     `.planted-delay-exempt`, `test-timeout.docs-only`, `test-timeout.allowlist-grow`, `test-timeout.baseline-bootstrap`,
     `test-timeout.baseline-readded`,
     `evidence-clauses.path-outside` and `self-test.zero-match`.

   For `parsers-only.<file>`, the expected file set is `git diff --name-only -z --diff-filter=AM <merge-base> C`
   (NUL-split), restricted to `.harness/`, `tests/` and `tools/`; it is never taken from the harness registry.
   - Added files are checked whole.
   - For a **modified** file, the check covers the members it adds or changes. FCS and Roslyn compare the member set
     at `<merge-base>` with `C`, and only new or changed members are checked.
   - Existing regex use in untouched members of existing guards is exempt: it is the follow-up named under
     "Design-doc edits". 0007b uses the same rule.

   `SelfTestCoverageTests` (CodecTests, STJ) asserts that every literal name and every derived `parsers-only` name is
   present with `pass` in the `selftest.json` from the CI run of commit `C` (item 6). The check is the literal list
   being a subset of the results. Mutation row: removing one rule from `source-literal-rules.json` makes the test fail.

   `self-test --list-expected` may exist only as a cross-check. No `corpus-guard.*` case exists in this goal.
3. **Filtered counts (R-COUNTS; CodecTests unless marked; each at least):**
   - `AnthropicToChatRequest*` **45**: every request-side matrix row and probe case, plus the J.1 depth cases;
   - `AnthropicToChatResponse*` **18**;
   - `AnthropicToChatStream*` **22**;
   - `WireSelector*` **20**: Messages and Chat clients, every rule branch;
   - `FidelityLists*` **6**: completeness plus each list;
   - `RequestBufferLease*` **5**;
   - `CorpusTests` **28**: one per synthetic case. The class also asserts that its case count equals the number of
     request files in `messages/synthetic/`;
   - `SyntheticCorpusLayout*` **2**;
   - `TranslationOracleProvenance*` **3**;
   - `DeprecatedFieldFixture*` **2**, one per fixture tree: `AnthropicToChat` and synthetic `Corpus` (S5 is covered
     by the S5 smoke check);
   - `PendingTextFixture*` **1**;
   - `MatrixCoverage*` **3**, one per matrix table;
   - `EvidenceClauses*` **1**;
   - `SelfTestCoverage*` **1**;
   - `SmokeExpected*` **1**, `CountThresholds*` **1**, `HarnessBaseline*` **2**;
   - `MutationPlan*` **1**;
   - `JsJson*` **70**;
   - HostTests `MessagesTranslatedParity*` **16**;
   - HostTests `TranslationOracleProvenanceHost*` **1**.

   **AOT parity.** For every tier-1 RID, the `@total` and `@passed` values from the CodecTests TRX of the JIT run equal
   those from the TRX that the AOT test executable writes under `test --aot`. If `AotTests.fs` does not yet pass
   `--report-trx` to that executable, this goal adds it. IR, decoders, encoders, selector, lease and JS serializer
   tests are all CodecTests.
4. **Behavior checks (each is a test in item 3 or a smoke case):**
   - **Matrix coverage.**
     - `probes/parse-matrix-rows.ts` parses ghc-proxy's `docs/anthropic-translation-matrix.md` with mdast and GFM
       tables. It writes `Fixtures/AnthropicToChat/matrix-rows.oracle.json` as `[{table, row, outcome}]`, plus the user
       `document` row the doc omits. Like every oracle, the file is manifest-listed.
     - Every fixture `meta.json` names `matrixRow`.
     - `MatrixCoverageTests` parses both files with STJ and asserts:
       - every row has at least 1 fixture with the same Exact/Lossy/Unsupported outcome;
       - Lossy fixtures assert an effect counter;
       - Unsupported fixtures assert the 400 and 0 upstream calls.
     - The evidence table is generated from the same JSON.
   - **Adapter count.**
     - `source-literal-guard` rule `adapter-count` uses the Roslyn semantic model, not reflection. It counts the
       non-abstract types in `Features/*Protocol` that implement the inbound adapter interface and those in
       `Features/*Wire` that implement the outbound wire interface. This PR names both interfaces in canonical-ir.md
       section 2.
     - It asserts exactly one type per implemented client protocol (Chat, Messages[, Responses]) and exactly one per
       implemented wire.
     - The self-test case `adapter-count.second-adapter` (item 2) plants a second adapter.
   - **Smoke.**
     - `dotnet fsi build.fsx smoke --json <path>` exits 0 on every tier-1 RID. The goal adds `--json` with the
       R-SELFTEST shape.
     - The parsed file has these cases at `pass`:
       - every name in `docs/evidence/0007a-canonical-ir-chat-translation/smoke-expected.json`. That contract literal
         is committed by hand: it holds the exact smoke case names of the `a2763737` case table in
         `.harness/Smoke.fs`/`SmokeChat.fs`, read once and committed, plus the four new cases below.
         `SmokeExpectedTests` (CodecTests, STJ) asserts that each name is present with `pass` in the parsed smoke JSON
         from CI;
       - `s5-messages-chat-only-upstream-body`: the captured upstream body equals `upstream.chat.json` (canonical) and
         carries `max_completion_tokens`;
       - `s5-messages-chat-only-client-events`: the client's Anthropic event list equals the expected list;
       - `messages-responses-only-pending-400`;
       - `messages-chat-responses-pending-400`.
   - **Analyzer rules instead of grep.** Each r2 grep is replaced by an analyzer rule with a proven `a2763737` baseline
     (J.10 and "Starting point"). The rule counts are read from the `source-literal-guard` JSON output (`out.json`)
     and recorded in the evidence as JSON. Head values:

     | Rule | Head |
     |---|---|
     | `chatwire-max-tokens` | 0 |
     | `pending-text` | 0 (from 1) |
     | `PendingTextFixtureTests` | 0 (from 1) |
     | `removed-symbol` | 0 |
     | `chat-extension-literal` | 0 |
     | `gpt5-literal` | 0 |
     | `issue-path-root` | exactly the 3 baseline sites (0007c drives it to 0) |
     | `number-format` | sites only in allowlisted members |

     The r2 OS-check grep is covered by `platform-guard` with 0 findings in `gate --json`. `platform-guard` is still
     regex-based on `main`, so the evidence lists it as resting on a guard not yet migrated (audit cross-cutting 4).
   - `DeprecatedFieldFixtureTests` is green over every `*.out.chat.json` tree and S5.
5. **Test quality (binding).** One mutation id per right-hand-column entry below, plus one per shared chat member
   (section D).

   | Area | Proof tests (inputs) | Mutation each must catch |
   |---|---|---|
   | Selection | image-only; native; native + strict format (format 400); `/responses`-only model (pending 400); chat+responses model (pending 400, not chat); `/responses` + format (pending 400); chat-only; unknown id (forwarded unchanged); no `supported_endpoints`; family-mapped id with native default (native, 0006 pin rows unchanged), with chat-only default (chat, mapped id upstream), with absent default (chat, mapped id upstream), with responses default (chat, mapped id upstream; ghc-proxy parity, probe `r3`); Chat client unchanged | chat chosen before responses; responses model routed to chat; unknown id rejected; family-native switched to chat; format reaches chat upstream; family id with responses default routed to pending |
   | Request (oracle, >= 45) | each pinned field/flattening/400; `user` from `metadata.user_id`; no `max_tokens` in any `out.chat` (`DeprecatedFieldFixtureTests`); thinking table (both profiles, adaptive, disabled + effort, `max` unclamped); cache checkpoints; turn splitting `before`/tool/`after`; interleaving; multi-text parts; empty assistant `null`; `max_tokens:0` -> `max_completion_tokens:0`; `top_p` + `temperature` both kept; `top_k`; `metadata.user_id`; `disable_parallel_tool_use` dropped + counted; legacy `output_format` -> format 400; marker; tool `input` with integer-like keys and JS-sensitive numbers; depth cases 15-17/31-33/63-65; headers (initiator user/agent, override, interaction default, UUID present, vision via tool message, editor-version, no beta) | `max_tokens` sent; exclusive sampling applied; effort clamped; budget thresholds off by one; checkpoint misplaced; tool_result reordered; thinking sent upstream; drop not counted; Messages header rules used; `arguments` written from raw input bytes instead of the JS serializer |
   | Response | full message; multi-choice order; empty/null content; bad/empty/array args; args with integer-like keys and `1E2`/`-0`; data-URL and http image parts; zero choices 502; no `choices` key -> 500 (delta); stop map incl. unknown (key absent); usage arithmetic, cached 0, missing usage | `msg_` prefix added; signature invented; cached not subtracted; `cache_read` omitted at 0; unknown stop mapped; `input` re-emitted with .NET number format |
   | Stream | text; thinking then text; tool args before id; parallel lanes; text after tool (stop order); lane never started; usage-only first chunk; trailing usage; multi-choice; finish then content; `[DONE]` only; no `[DONE]` (EOF finalization, `length`); unknown finish; mid-stream error, timeout error, bad JSON frame; client abort; frames split across segments | `message_start` on usage-only chunk; buffered args lost; blocks closed in order; error closes blocks; ping emitted; EOF not finalized |
   | Lease | early dispose -> `ObjectDisposedException` from `ConversationText` read (Release and AOT); dispose once after commit; no handler rents | generation check removed; double dispose; handler still owns buffer |
   | Fidelity lists | completeness; each semantic entry 400 + 0 calls; each ignored entry counted | field silently dropped; semantic entry ignored |
   | Synthetic corpus | every synthetic case vs its ghc-proxy oracle; layout (synthetic only, `source` label) | corpus oracle byte edited; `source` label removed from one `meta.json`; a file planted under `messages/claude-code/` |
   | Analyzer guards (J.10) | each `source-literal-guard` rule vs its baseline and a planted hit; comment/identifier non-findings; empty scope; parse, roslyn-behind, unbound and generator-failure plants; each `number-format` form; `parsers-only` planted regex; `adapter-count` planted second adapter | rule matches text instead of syntax (comment plant fails); empty-scope check removed (vacuous pathspec passes); `adapter-count` off by one; unbound node skipped instead of reported; generators not run (bind errors reappear); interpolation form dropped from `number-format` |
   | Oracle provenance | each tree vs manifests; each generator | one oracle byte edited by hand (sha mismatch); a generator whose ghc-proxy import is removed; a fixture not named in any manifest |
   | JS serializer (J.4) | number table; key-order table; surrogates | `"R"` used for integers; integer-like keys not hoisted; exponent written `E+`/`e-07` |
   | Harness clauses | zero-match self-test filter; count below threshold; TRX with `@failed` > 0; evidence path outside the allowed set; threshold literals; self-test literal list | zero-match filter exits 0; `trx-counts` threshold compare inverted; `@failed` ignored; `evidence-clauses --verify` path check removed; a threshold lowered in `count-thresholds.json`; one rule removed from `source-literal-rules.json` (`SelfTestCoverageTests` red); `test-timeout` rule removed (plant passes); `parsers-only` skips modified files (modified plant passes); baseline subset check removed (grow plant passes); bootstrap re-run skipped (bootstrap plant passes); adding-commit subject check removed (readded plant passes); one finding kind dropped (its `planted-*` case passes); `test-timeout` scope narrowed to added files (docs-only plant goes red) |

   - `probes/parse-mutation-plan.ts` parses this table and the evidence mutation table with mdast + GFM and writes
     `mutation-plan.json` (`[{area, entry, id, result}]`).
   - `MutationPlanTests` parses it with STJ and asserts two things: every entry has an id, and every `result` is
     `caught`.
   - `not run` is allowed only with a `reason` field. The test counts those entries, and the evidence lists them. A
     count above 10% of the entries fails the test.
6. **Evidence.** The evidence is `docs/evidence/0007a-canonical-ir-chat-translation.md` plus its directory, in the
   0002c canonical layout. `evidence-guard` passes.
   - **Mutations.**
     - Mutations are recorded only on committed SHAs, one per run, never on a dirty tree. Every `commit:` line
       satisfies `git merge-base --is-ancestor <sha> HEAD` (exit code only).
     - After any rebase or merge of `main`, rows whose commit is no longer an ancestor, or whose mutated line
       changed, are re-recorded on the new head.
     - Logs follow AGENTS.md (0002c): `dotnet test ... --treenode-filter "/*/<Namespace>/<Class>/*" --output detailed`
       for TUnit, and `self-test --filter <case> --json <path>` for harness cases. For a harness case, the red and
       green status is the parsed `status` of that case, and the JSON file is committed beside the log.
   - **Clause map.**
     - `clauses.json` (`[{clause, testFqn | command}]`) covers every Done-when bullet and J.1-J.10.
     - The CI test steps publish TRX and `selftest.json` as artifacts.
     - `dotnet fsi build.fsx evidence-clauses --trx <dir>` runs on the artifacts of the CI run for the last code commit
       `C`. It parses them with `XDocument` and STJ and writes `clauses.check.json`
       (`{commit: C, runId, entries: [{clause, testFqn, outcome}]}`).
     - `EvidenceClausesTests` asserts that every clause has at least 1 entry and that every FQN is `Passed`.
   - **Evidence-only commits after `C`** (replaces r5's reviewer `git diff` check).
     - `dotnet fsi build.fsx evidence-clauses --verify` exits 0 on the PR head.
     - It checks that `C` is an ancestor of `HEAD` (exit code of `git merge-base --is-ancestor`).
     - It runs `git diff --name-only -z C HEAD`, splits the output on NUL, and asserts that every path is under
       `docs/evidence/`, is `goals/0007a-canonical-ir-chat-translation.md`, is `docs/design.md`, or is
       `.harness/evidence-frozen.txt`. The comparison uses path segments, with no pattern matching.
     - The self-test case `evidence-clauses.path-outside` plants a `src/` path and expects exit 1.
     - This check runs on the PR head before the squash merge; it is not a test in the suite.
   - **Judging artifact.** The evidence includes:
     - `gate --json`, `selftest.json`, `counts.json` and the smoke JSON;
     - the PR CI run id;
     - `mutations/` and `probes/` (including `*.manifest.json`, `generators.check.json` and `regenerate.json`);
     - `clauses.json` and `clauses.check.json`;
     - the analyzer rule baselines and head counts;
     - the micro-benchmark numbers (recorded, no threshold).
   - **Merge.** The squash title is `feat: Goal 0007a <title> (#N)`. `Done` becomes the first word of `Status:` and
     of the goal-table cell. `0007a-canonical-ir-chat-translation` is appended to `.harness/evidence-frozen.txt`.
7. **Constraints that must hold.** Messages requests for these models are served via Chat:
   - chat-only models;
   - unknown models;
   - family ids whose default is not native-eligible.

   The pending 400 narrows to exact or normalized `/responses` models. Every 0001-0006 smoke case stays green, and
   0006's native family routing pins are unchanged. `count_tokens` keeps 0006's Anthropic 404, with delta
   `messages-count-tokens-pending`. Chat keeps `SseFieldRule.Spec`. There is no fidelity claim about real Claude Code
   requests.
8. **Failure control.**
   - **Stop at the start** and report if any of these holds:
     - ghc-proxy `ee0b3d5` cannot be checked out clean;
     - the SDK's Roslyn or FCS cannot be hosted as J.10 specifies;
     - `eb4bd07` (`refs/wip/g0007-sol-1`) cannot be resolved on the implementer host. Publishing it, for example as
       a branch, is an operator action. The ref is not part of any pass condition.

     After the start, take and record reversible defaults.
   - If the IR outline cannot express a matrix row without a loss ghc-proxy avoids, change canonical-ir.md in the same
     PR and say why. Never add a pair-specific shortcut; the `adapter-count` rule fails on one.
   - The oracle wins. Break from it only for decisions 7 or 15 or for a malformed frame, with a named delta.
   - If a J.10 analyzer cannot reproduce its `a2763737` baseline, fix the analyzer. Never fall back to a text match.
   - Rows are never thinned to fit the window. If 0007a overruns, stop and report what is done and what is left.
   - End with a report that pairs each Done-when item with its evidence (`clauses.check.json` and the JSON files
     above).
9. **Size and cut line.**
   - **Estimate.** From scratch about 15 h:
     - IR + lease 2.5 h;
     - decoder 2.5 h;
     - chat encoder + shared shaping 2 h;
     - response + stream codecs 3 h;
     - selector + lists 1.5 h;
     - generators + provenance 1.5 h;
     - JS serializer 0.5 h;
     - analyzers 1 h;
     - mutations 3 h, with no corpus or prose rows.
   - **From the snapshot.** The snapshot already holds most of that code, and 551 of 552 of its CodecTests scope pass.
     So the remaining work is about 10-12 h:
     - remove the 0007b files;
     - add the R-COUNTS, R-SELFTEST and smoke JSON plumbing and `evidence-clauses --verify`;
     - re-run every proof on this goal's commits;
     - record the mutations;
     - get CI green.
   - **Cut line, fixed now** (it is not contingent):
     - J.3 moves to 0007c: the 3 `issue-path-root` fixes and the nested-path fixtures. The count-mode nested paths go
       to 0007d.
     - J.5 for the Messages validator moves to 0007c: the `ValidatorBoundary` 39 Messages-mode cases and the
       `ValidateInteger` sweep. 0007c then covers J.5 for both validators.
     - The snapshot's validator edits move with them (split note).
     - Nothing else moves. If 0007a still overruns, stop and report; do not cut further rows.

## Out of scope

- Messages -> Responses and every Responses member of the IR (0009).
- Responses <-> Chat, D6 cross-wire reach and the round-trip property (0010).
- The recorded Claude Code corpus, the capture workflow, `corpus-guard` and the capture mock mode (0007b).
- count_tokens, the tokenizer and the Chat SSE field rule (0007d).
- The vocabulary matrix, legacy JS-number sites, J.3 and J.5 (0007c).
- `modelRewrites`, compact small-model routing, D5 on other scopes and overload fallback (0011, 0012).
- Queue and retries (0012).
- `RequestActivity` (0016).
- `anthropic-version` adoption (0006c).
- M365 (0019b).
- `bench macro` and `equivalence` (0022).
- Retrofitting sha256 manifests onto 0006 fixture trees this goal does not edit.
## Design-doc edits this goal makes (same PR)

- **canonical-ir.md, section 3.**
  - The buffer lease check runs in every build (a generation compare), not only in "debug builds".
  - IR members land per goal (list above).
  - Add the outline name -> type name mapping table (section A): `Conversation` prefix, unique union member suffixes,
    `JsonText` -> `ConversationText`, fixture `json-text-escapes` -> `conversation-text-escapes`.
  - Add `ConversationStopReason.Unmapped`.
  - `TranslationFailure` row: request side 400 `translation_error` with `code` and no `param`; response side 502
    `type:"error"` with no `code`.
  - Add the JS serialization rule for re-serialized JSON (`Kernel/JsJson`).
- **canonical-ir.md, section 4.**
  - Restate fidelity rules 1-3 as `WireSelector`, with the Messages order including the 0009 pending step (no interim
    Chat route).
  - `SemanticFieldList` and `IgnoredFieldList` are seeded with reasons.
  - Legacy `output_format` on the chat path is the format 400.
  - Family ids select on the unmapped id (chat even when the default advertises `/responses`).
  - The field lists are seeded from ghc-proxy's normalizer and synthetic cases. The recorded Claude Code corpus that
    extends them is 0007b. canonical-ir.md:215 ("Claude Code, Codex, Cursor and `ghc-search`") is narrowed:
    Codex/Cursor/`ghc-search` move to 0009/0010.
  - Add the dated note on Chat `user` (section D).
- **canonical-ir.md, section 5.** The translated path uses the shared chat shaping members (named). `top_k` is allowed
  on the translated encoder only. The Chat wire SSE rule is unchanged (0007d changes it).
- **canonical-ir.md, section 2.** The inbound adapter and outbound wire interface names that `adapter-count`
  resolves.
- **canonical-ir.md, sections 6 and 7.**
  - Anthropic stream encoder rules: no ping, the error event, non-monotonic stops.
  - The round-trip property moves to 0010.
  - Fixture families of section I.
  - The `adapter-count` rule (Roslyn, not reflection).
  - JSON provenance manifests.
  - "Throws" is tested on every executor.
- **parity-matrix.md.**
  - Rows Messages -> Chat, path selection and usage mapping (Chat) get a status.
  - Delta `messages-non-native-pending` is renamed and narrowed to `messages-responses-pending`.
  - New delta `messages-chat-no-choices`.
  - `legacy-upgrade` notes the chat-path format 400.
  - `messages-family-native` text: "kept in 0007a; no live test available".
  - `messages-count-tokens-pending` stays.
- **slice-map.md and slice-dependencies.**
  - New: `Kernel/Conversation`, `Kernel/JsJson`, `WireSelection`.
  - New edges: `CopilotChatWire -> Kernel/Conversation` and `AnthropicMessagesProtocol -> Kernel/Conversation`.
    Kernel is exempt in `SliceDepsGuard.fs:30`; they are listed for readers.
  - Existing edge: `GenerativePipeline -> WireSelection`.
  - Every new edge is named in the PR body (0008 r1 P3-3).
- **harness-and-ci.md.**
  - New commands, none of them in `gate`: `oracle-regen --check`, `evidence-clauses --trx|--verify`, `trx-counts`,
    `self-test --json|--list-expected`, `smoke --json`.
  - `source-literal-guard` in the guard list, with its child-process analyzer hosting.
  - `harness-compile` covers `.harness/analyzers/Ghcp.HarnessAnalyzers.fsproj`.
  - `parsers-only` self-test cases and the parsers-only rule (J.10) for new automation.
  - CI test steps publish TRX and `selftest.json`.
  - No corpus rows (0007b).
- **aot-and-dependencies.md.**
  - Add a note (not a package row) that the harness analyzers use the SDK-shipped Roslyn
    (`<RoslynTargetsPath>/bincore`) and FCS (`<sdk>/FSharp`) in a child `dotnet fsi`.
  - Line 503: `JsonText` escapes -> `ConversationText` escapes.
- **performance.md.** The S5 files exist.
- **Retarget references from the stub rename to 0007d** (the split already made these edits; the 0007a PR keeps
  them):
  - aot-and-dependencies.md:29 ("verified in Goal 0007d (D3)");
  - canonical-ir.md:721;
  - parity-matrix.md:16 and :184;
  - design.md D3.
  The 0007a evidence doc says count_tokens is 0007d. goals/0009 now requires 0007a.
- **design.md.** At merge the goal-table cell for 0007a becomes `Done`.
- **Follow-ups (`briefs/follow-ups.md`).** Existing regex-based harness guards (15 `.harness/*.fs` files reference
  `Regex` on `a2763737`) are candidates for parser rewrites under the owner rule. They are not in this goal.

## Deferred contract text (referenced by 0007c and 0007d; not part of 0007a)

The sections below are kept verbatim from r5 so the 0007c and 0007d stubs keep a stable anchor. They are **not**
0007a scope. When 0007c or 0007d is activated, its owner copies the bullets it needs into its own file and applies
R-COUNTS and R-SELFTEST to them, as 0007a does.

#### F. `POST /v1/messages/count_tokens` (`MessagesCountTokens` slice; Part B)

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

#### G. Chat SSE field rule (Part B)

ghc-proxy parses every chat upstream stream with `fetch-event-stream` (`copilot-client.ts:30,263-265`). `CopilotChat`
switches to `SseFieldRule.FetchEventStream` for both the passthrough (`CopilotChatResponseShaper.cs:58`) and the
translated path (the rule is per wire), closing the 0006 follow-up (`briefs/follow-ups.md:4`).
`StreamUsesSpecFieldRuleForChat` is updated, not deleted, to the generated ghc-proxy output and renamed for the new
rule. Edge cases pinned with generated oracle fixtures through the 0005 chat passthrough and the new decoder:
`data:  {..}` (whole whitespace run), `data:\u00A0[DONE]`, bare `data` line ignored, ` data:` ignored,
`data: [DONE] ` with a trailing space (not the done marker in ghc-proxy: `JSON.parse` fails -> unprojectable on
passthrough, error event on translated), data-less `retry`/`id` events (0006 r1 P3-1). 0005 chat fixtures stay green
or carry a regenerated oracle.

#### Part B and Part C Done-when rows (r5)

     - Part B: `"/*/*/MessagesCountTokens*/*"` >= **30** (oracle-equal cases) and HostTests
       `"/*/*/CountTokensRoute*/*"` >= **8**; `"/*/*/Tokenizer*/*"` >= **6**; `"/*/*/ChatSseFieldRule*/*"` >= **8**;
       count-mode `ValidatorBoundary` >= **39** (13 x 3);
     - Part C: `"/*/*/RewriteVocabularyMatrix*/*"` >= **1296** (9 depths x 4 shapes x 36 members at `a2763737`:
       `JsonRewriteOpKind` 10 + `JsonPatchPredicate` 12 + `JsonSubtreeProducer` 12 + `JsonStringTransform` 2); the test
       asserts its generated case count equals `9 * 4 * (sum of Enum.GetValues lengths)`, so a new member raises the bar
       automatically; Chat sibling `ValidatorBoundary` >= **65** (13 x 5 integer fields, J.5).

   | Area | Proof tests (inputs) | Mutation each must catch |
   |---|---|---|
   | Vocabulary matrix (J.1/J.2; Part C) | every member x depth x shape; throws on both executors | one `EnsurePathCapacity` call removed (array frame); DOM predicate arm deleted; streaming arm made silent for an unimplemented member |
   | JS serializer (J.4) | number table; key-order table; surrogates; (Part C) marker and clamp sites through `JsNumberText` | `"R"` used for integers; integer-like keys not hoisted; exponent written `E+`/`e-07`; (Part C) one legacy site reverted to `ToString("0")` |
   | Validator boundary (J.3/J.5) | nested-path fixtures; unsafe-int set per field and mode; (Part C) Chat sibling set | early return after unsafe `too_small`; nested helper writes `[property]`; (Part C) Chat early return |
   | count_tokens (B) | the 13 probe values + >= 17 more (system blocks, tool_result arrays, search_result, documents, tool_reference rejected, `name` keys, cl100k model, unknown encoding fallback, `service_tier` 400, format counted, unknown model 400, family id counted on default, dash id, trailing slash, case variant path, `messages: []` 400 details, enum/non-string parameter values) | factor by resolved instead of requested model; overhead added with `claude-code` + `mcp__`; `Math.round` replaced by banker's rounding; priming dropped; builtin calibrated before rounding; parameter value stringified with .NET format |
   | Tokenizer (B) | token ids equal `gpt-tokenizer` for o200k and cl100k on the corpus strings; lazy load; fallback effect | wrong encoding selected; eager load |
   | Chat SSE rule (B) | the pinned edges on passthrough and translated | Spec rule kept on Chat |
   | Validator boundary (J.3, 0007c) | nested-path fixtures | `issue-path-root` accepts a parameter element |

#### Part B and Part C items not in the tables above (r5, restored by split review r1 P3-5)

- **Part B smoke (0007d).** `count_tokens` on a fixed body returns the oracle number on every tier-1 RID.
- **Part B AOT parity (0007d).** The token counter is in CodecTests, so the JIT and AOT counts must be equal.
- **Part B design edits (0007d).**
  - aot-and-dependencies.md: the tokenizer row outcome (package kept or rank reader) and the size delta.
  - design.md: D3 resolved.
  - parity-matrix.md: the `count_tokens` row gets a status, and `messages-count-tokens-pending` is removed.
  - canonical-ir.md section 5: the Chat wire uses `SseFieldRule.FetchEventStream`.
  - slice-map.md and slice-dependencies: `MessagesCountTokens` with edges `-> AnthropicMessagesProtocol`,
    `-> CopilotChatWire` and `-> ModelResolution`, plus `-> GenerativePipeline` only if it reuses the runner's lease.
  - harness-and-ci.md: none.
- **Part C (0007c).**
  - canonical-ir.md sections 6 and 7: the vocabulary matrix at depth boundaries.
  - `RewriteVocabularyMatrixTests` may use `[Timeout(20_000)]`. Since it is a file 0007c adds, 0007c lists it in the
    `test-timeout` allowlist of `source-literal-rules.json` with reason `0007c vocabulary matrix`.

## Change log

- **r12 (2026-12-19, Opus).** Split review r6 (APPROVED). P3: the `git log -1 --format=%s%x00` carve-out, the
  fix-on-touch rule for renamed baseline members, and the baseline heading reworded.
- **r11 (2026-12-19, Opus).** Split review r5.
  - P1-1: the Roslyn run is authoritative, with a 10% tolerance; the count is 1 sleep finding (4 exempt delays).
  - P2-1: both test projects are restored and queried, at `HEAD` and in the bootstrap.
  - P2-2: protection by the adding-commit bound, not `evidence-frozen.txt`; new `baseline-readded` plant.
  - P3: `planted` split into four cases; the bootstrap runs only when the file is absent at `<B>`.
- **r10 (2026-12-19, Opus).** Split review r4.
  - P1-1: the frozen `test-timeout-baseline.json` with the measured counts (258 missing, 41 over, 5 delay sites).
    `JsJsonTests` and `RequestBufferLeaseTests` must be fixed.
  - P1-2: the frozen literal is the upper bound, plus a bootstrap re-run on `a2763737` for the first PR.
  - P2-1: the subset check moved into `source-literal-guard`.
  - P3-1: duplicated egress sentence removed.
  - P3-2: `parse-aot-rows.ts`, with a manifest, regen and provenance.
- **r9 (2026-12-19, Opus).** Split review r3.
  - P1-1, option (a): `test-timeout` covers all of `tests/`, with a per-member `pre-0007a` allowlist that may only
    shrink, plus must-fail plants.
  - P3-1: the base is `origin/main`.
  - P3-2: the allowlist is the union of changed `allowed-packages.json` files, empty otherwise.
  - P3-3: the `parsers-only.planted-regex-modified` plant.
- **r8 (2026-12-19, Opus).** Split review r2.
  - P1-1: `HarnessBaselineTests` compares against the merge-base, uses an `allowed-packages.json` literal, and
    requires a doc row for every added package.
  - P2-1: `test-timeout` covers only test files this goal adds; the condition is corrected; the existing over-limit
    sites are named as out of scope.
  - P2-2: Stacking prerequisites updated.
  - P2-3: `parsers-only` uses `--diff-filter=AM`, with member-level checks for modified files.
- **r7 (2026-12-19, Opus).** Split review r1 (`g0007-split-review-r1.md`).
  - P1-2: `selftest-expected.json` is a hand-written contract literal, and the `parsers-only` file set comes from
    `git diff -z`.
  - P2-2: rename constants listed, and references to 0007d retargeted.
  - P2-8: `smoke-expected.json` literal.
  - P2-9: `CountThresholdsTests` ties the thresholds to this file through mdast.
  - P3-1: header.
  - P3-3: `HarnessBaselineTests`, plus the `test-timeout` rule.
  - P3-4: the `git -z` carve-out in J.10.
  - P3-5 a-d: restored under "Deferred contract text".
  - P3-8: the snapshot ref is recorded as local to the host (`eb4bd07`).
  - P3-9: the behavior must-fail is named.
  - 0007c and 0007d are Provisional, with prerequisites 0007a and 0007a+0007c.
- **r6 (2026-12-19, Opus).** Split, applying audit R-0007, R-SELFTEST and R-COUNTS and the operator decision
  (coordinator msg_f5f82fd0f2fd).
  - **What changed.**
    - The file is renamed from `0007-...` to `0007a-...`.
    - Section H is now synthetic fixtures only, labelled `synthetic`, with no fidelity claim about real traffic.
      Capture, the guard, prose redaction and the 40/50 minimums move to `0007b-real-request-corpus.md`.
    - Part B moves to `0007d-count-tokens-tokenizer.md`, renamed from the `0007b` stub.
    - J.3 and J.5-Messages move to 0007c (fixed cut line, about 1.5 h).
  - **Done-when rewritten.**
    - Every count comes from TRX `Counters` through `trx-counts`.
    - Every self-test case comes from `self-test --json`, and a zero-match filter fails.
    - Smoke cases come from `smoke --json`.
    - The reviewer-only `git diff` check is replaced by `evidence-clauses --verify`.
    - The CI result is read from `gh run view --json`.
    - `platform-guard` is named as still regex-based.
  - **Starting implementation.** `refs/wip/g0007-sol-1`.
  - **Reference.** The ghc-proxy re-pin needs an operator decision; the implementer may no longer re-pin.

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

