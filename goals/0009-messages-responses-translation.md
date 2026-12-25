# 0009 - Messages <-> Responses through the IR: carriers, structured output, stream guards

Status: Ready (2026-12-25, contract lane r2).

**Prerequisites, stated as they are today.**

- **0007a merged** (PR #21, `2846d556`): `Kernel/Conversation` (all IR types except the members this goal adds),
  `AnthropicMessagesProtocol` decoder/encoders, `CopilotChatWire`, `CopilotMessagesWire`,
  `WireSelection.WireSelector`, `Kernel/JsJson`, `Kernel/Sse`, `source-literal-guard`, `trx-counts`, `self-test`,
  `evidence-guard` and the CI steps this goal extends. This goal **edits the 0007a artifacts section H lists** (the
  selection oracle and its manifest, the selection probe with its re-recorded outputs, the Host provenance test, the
  parity test, the stream-union fixture and its test, two smoke rows and 0007a's `smoke-expected.json`); section H
  names each and the frozen-evidence handling.
- **0008 merged** (PR #20, `a82f62aa`): `CopilotResponsesWire` (`CopilotResponsesPatchPlan`,
  `ResponsesStreamIdentityPatch`, `ResponsesTerminalObserver`, `ResponsesFrameScanner`),
  `OpenAiResponsesProtocol` (validator and facts scanner), the `/responses` routes, the mock `/responses` endpoint and
  the `responses_tool_normalize` producer.
- **0007c is Ready in contract at `2f4eb468` and 0007d Ready in contract at `0c4aca4f`; neither is merged.** This goal
  depends on **neither**. It serializes upstream tool arguments with 0007a's `Kernel/JsJson` (`JsJsonWriter`,
  `JsNumberText`), not 0007c's legacy-site migration; it adds no count-mode validator, no tokenizer, no
  `RewriteVocabularyMatrix` case and no Chat SSE field rule. It edits none of their goals, evidence trees, suites,
  thresholds or allowlist entries, and no 0007a/0007c/0007d pass-condition constant — the 0007a pins it does move are
  the artifacts section H lists, and none of them is a threshold, a TRX filter or a self-test name.
- Base is `main` `5bba917d` ("chore: add corpus capture workflow (#26)"); 0002e (`0065cfdc`), 0012 (`28eb2963`) and
  `c126f7fd` (macOS CI paused, PR #25) are merged. Worktree `Q:/repos/ghcp-wt/g0009`, branch
  `feat/0009-messages-responses-translation`, branched from `main`; no stacking.

This file replaces the Provisional stub of 2026-12-19 and the r1 activation (`4ffbc1b1`). Every placeholder the r1
review found open is closed here with a file:line decision; the change log records each disposition. The goal is
self-contained and cites the pinned reference by file:line. There are no open operator questions.

## Why

`WireSelector` answers the pending 400 for every Messages request whose exact or dash/dot-normalized model advertises
`/responses` and cannot use native Messages (`WireSelector.cs:44-51`, message at `:13-14`, delta
`messages-responses-pending`, parity-matrix.md:46 and :197). That is ghc-proxy's second execution strategy
(`docs/messages-routing-and-translation.md:17-30` at pinned `ee0b3d5`): Messages requests for GPT-class models reach
Copilot `/responses` through the Anthropic <-> Responses translators. Today those models are unreachable from any
Messages client, and structured output carrying `description` or `strict` has nowhere to go.

Closing this cell completes the generative matrix at **3 inbound + 3 outbound** IR entry points and completes the
streaming story: the Responses SSE stream is the only upstream stream whose Anthropic projection carries a stateful
content-block machine, replay carriers and a protocol-level whitespace guard
(`responses-stream-translator.ts:33-616`, `function-call-stream-guard.ts:1-90`).

## Starting point (`main` `5bba917d`, verified)

- **Selection.** `WireSelector.Select` returns `(Translated, CopilotResponses)` **and** a 400 `ResponsesPendingMessage`
  for a non-family model advertising `/responses` (`:46-51`). `MessagesTranslatedParityTests` reads
  `Fixtures/WireSelection/messages.oracle.json` (24 rows): 7 rows carry `ghcProxyPath:"/responses"` plus delta
  `messages-responses-pending` and expect 400 (`SelectionDispatchesOnTheExpectedWireOrRejectsBeforeDispatch`, and
  `AssertSelectionAsync` patches the delta's `oracleBody` into `expectedStatus` at `:52-63`; the non-Chat branch asserts
  initiator `agent` and body id `native` at `:116-120`, and stubs `/responses` with the **Chat** body at `:85`). The
  suite threshold is 16 (0007a `count-thresholds.json`), a lower bound this goal raises.
- **Pending text and fixtures.** `tests/Ghcp.HostTests/Fixtures/ErrorDialect/messages-responses-pending.{request,upstream,oracle,expected}.json`
  pin the 400 body; `generate-selection.ts:8-9,53-58` hard-codes that body, the 400 and the four files;
  `generate-selection.manifest.json` pins all four shas plus `messages.oracle.json` (`985e8a…`);
  `TranslationOracleProvenanceHostTests.cs:12-16` requires the four files by name; `SmokeChat.fs:279-302,340` runs the
  two pending smoke cases `messages-responses-only-pending-400` and `messages-chat-responses-pending-400`, both listed
  in 0007a `smoke-expected.json:38-39`; `DeltaIds.cs:20,30,39`, `FixtureJson.cs:17`, `WireSelectorTests.cs:56`,
  `MessagesTranslatedParityTests.cs:60` and `ErrorRouteTests.cs:191` allowlist the delta id or switch on it.
- **Runner.** `GenerationOutput` has two members (`GenerativePipelineRunner.cs:551-555`); the translated Messages branch
  hard-codes `CopilotChatEncodedRequest` / `CopilotChatAdapter` and returns `encoded.Body` with **empty** request ops
  (`:369-396`); the response path branches on `GenerationOutput.TranslatedMessages`
  (`GenerativePipelineRunner.Streams.cs:27,120,166`). `CopilotResponsesPatchPlan.Build(OpenAiResponsesRequestFacts, …)`
  is called only from the passthrough branch (`GenerativePipelineRunner.cs:416`); `BuildInputTokens` (`:187`) is the
  precedent for a second, narrower entry point.
- **Responses wire (0008).** No `IOutboundConversationWire` implementation in `src/Ghcp/Features/CopilotResponsesWire`,
  and `SourceRules.fs:343-345` expects exactly **four** adapter pairs. Ops 8 (phase strip), 9 (parameter filter),
  10 (`max_output_tokens >= 16` floor), 11 (`stream:null` removal) and 12 (effort clamp) live in
  `CopilotResponsesPatchPlan.cs:127-167`; ops 0/1/2/3/4/5/6 are passthrough-only. Validating encoder output through
  `Build` is **not** usable: it rejects `top_k` (`OpenAiResponsesRequestValidator.Root.cs:75-81`), it runs the op-5
  orphan `function_call_output` filter (`CopilotResponsesPatchPlan.cs:101-105`) that the reference's translated path
  never runs, and ops 0/1/4/6 have no counterpart in `shapeResponsesUpstreamPayload`
  (`src/transform/responses-upstream.ts:33-61`).
- **Reference shaping.** The translated path is `translateAnthropicToResponsesPayload` then
  `shapeResponsesUpstreamPayload` only (`src/routes/messages/strategy-registry.ts:142-171`); the reference clamps effort
  **inside** the translator (`anthropic-to-responses.ts:407-423`) and copies the client model verbatim (`:80`).
- **IR adapters today.** `OpenAiChatAdapter` (`OpenAiChatProtocol/OpenAiChatAdapter.cs`) is `Protocol` plus a `Validate`
  that delegates to `OpenAiChatRequestValidator`; `AnthropicMessagesAdapter` (same shape) and `CopilotChatWire`,
  `CopilotMessagesWire` are the other three. The `adapter-count` rule counts such entry points even when they build no
  IR (canonical-ir.md:49-52).
- **Messages protocol (0007a).** `AnthropicMessagesRequestValidator.Blocks.cs:15-25,97-125` accepts a `system` role
  inside `messages` (text/`tool_addition`/`tool_removal` blocks only) and `:538-540` treats `type:"custom"` as a
  **function** tool; a tool missing `name` or `input_schema` is a validation issue (`:538-556`).
  `AnthropicMessagesRequestDecoder.Parts.cs:133-142` reads `signature` and `redacted_thinking.data` and discards both;
  `ConversationPart.DocumentPart(SourceType, Title, Text, Reference)` keeps `Reference = url ?? file_id ?? media_type`
  and drops base64 `data` (`:232-274`). `CopilotChatRequestEncoder.Messages.cs:282-337` holds the Chat tier's private
  flattening (`FormatDocument`/`FormatSearchResult`).
- **Usage.** `AnthropicMessagesResponseFields.WriteUsage` (`:45-72`) already emits `cache_read_input_tokens`
  (presence-tracked) and `cache_creation_input_tokens` (only when non-null).
- **Stream codecs today.** One decoder (`CopilotChatSseDecoder`) and one encoder (`AnthropicMessagesStreamEncoder`,
  whose `KeepAlive` arm writes nothing at `:48-50` and whose `WriteError` (`:132-142`) writes `api_error` with the
  timeout text or `An unexpected error occurred during streaming.`). `ConversationStreamEventKind` has 12 members.
- **Fallback.** `OverloadFallbackEligibility.cs:49-63` requires the fallback to stay on the source selection's wire, so a
  translated Responses source now has a **same-wire** overload path; nothing pins it today.
- **Bench and smoke.** `bench/scenarios/scenarios.json` has S1-S5 and S7; S6 exists as a `performance.md:183` table row
  but its directory does not. `smoke` pins S5's upstream body and ordered client SSE (performance.md:191-195).
- **CI.** Jobs today: `guards`, `tier1` (win-x64, linux-x64; osx-arm64 commented out by `c126f7fd`), `egress-deny`,
  `tier2` (`continue-on-error: true`). Two `trx-counts --capture` steps exist (`ci.yml:167-174`).
- **Harness facts this goal relies on.** `gate --json` writes `checks[].status` as `PASS`/`FAIL`/`SKIP`
  (`Gate.fs:117-121,406`); `artifacts/source-literal-guard.json` carries `Rules[{Id,Files,Matches,Allowed,Witness}]`
  and `Findings[{Rule,Path,Line,…}]` (`SourceRules.fs:401-403`); `evidence-guard` records a mutation only under
  `src/`, `tools/`, `tests/`, `.harness/`, `bench/` (`EvidenceResults.fs:60-67`); `naming-guard` flags a fixture folder
  that mirrors no slice unless it is listed in `NamingGuard.fs:245-246`.

## Reference map (pinned `ee0b3d5`, `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f`)

Read-only checkout at `Q:/repos/ghc-proxy`; `git status --porcelain` empty when read (2026-12-25). If the checkout has
moved, every generator runs against a detached worktree at this commit. Re-pinning is an operator decision (stop and
report).

- `docs/messages-routing-and-translation.md`: routing order `:17-30`; Responses path `:67-80`; exact table `:82-96`;
  policy table `:98-111`; **Unsupported section `:113-128` — a prose paragraph plus a three-item list, not a table**;
  output/signatures/usage `:154-172`; streaming guarantees `:251-262`.
- `src/translator/responses/anthropic-to-responses.ts`: user-id regexes `:42-43`; payload assembly `:60-103`; message
  dispatch `:105-114`; system messages `:116-143`; user `:145-179`; assistant `:181-246`; instructions `:248-259`;
  tools `:261-300`; tool choice `:302-318`; reasoning and effort clamp `:320-423`; text format `:340-360`; request
  assert `:425-447`; `parseUserId` `:449-463`.
- `src/translator/responses/response-items.ts`: `THINKING_TEXT` `:39`; user block dispatch `:41-56`; assistant block
  dispatch `:58-67`; flush `:69-80`; `createMessage` `:82-93`; phase `:95-120`; text/image content `:122-136`;
  document `:138-170`; reasoning/redacted/compaction `:172-207`; function call `:209-219`; tool-result output
  `:221-254`; tool-result content conversion `:256-300`.
- `src/translator/responses/responses-to-anthropic.ts`: top level `:21-35`; output mapping `:37-86`; text combine
  `:88-110`; reasoning text `:112-124`; tool use `:126-139`; argument parsing `:141-165`; output-text fallback
  `:167-177`; stop reason `:179-198`; usage `:200-219`.
- `src/translator/responses/signature-codec.ts`: prefix/separator `:1-2`; compaction `:9-31` (first `@`, requires
  `cm1#`); reasoning `:33-46` (last `@`); predicates `:48-54`.
- `src/translator/responses/responses-stream-translator.ts`: dispatch `:49-79`; EOF/`onError` `:81-93`;
  `message_start` `:95-118`; item added/done `:120-239`; text `:241-283`; summary `:285-332`; arguments and guard
  `:334-402`; `completed|incomplete` `:404-425`; **`failed`/`error` `:427-439` (no block close)**; guard failure
  `:441-449`; lane open and the reopen throw `:480-518`; block close `:520-605`; `buildErrorEvent` `:608-616`.
- `src/translator/responses/function-call-stream-guard.ts`: thresholds `:7-8`; whitespace alphabet `:25-27`; state
  machine `:33-90`.
- `src/transform/responses-upstream.ts`: `shapeResponsesUpstreamPayload` `:33-61`.
- `src/routes/messages/strategy-registry.ts`: the `responses-api` entry `:142-171`; `shapeResponsesUpstreamPayload`
  call `:153`.
- `src/routes/messages/strategies/responses-api.ts`: ping forwarding `:44-50`; empty-`data` skip `:52-54`; `JSON.parse`
  `:56`; `onStreamError` `:84-88`.
- `src/lib/execution-strategy.ts`: the stream generator's catch that routes a thrown translator error to `onStreamError`
  `:68-95` (client abort excluded).
- `src/ingest/validation/anthropic-messages.ts:87`: `tool_reference` requires `acceptToolReference`;
  `src/lib/config.ts:48`, `src/state/config-store.ts:41` (default off).
- `src/translator/anthropic/document.ts:40-65` (`formatDocumentBlock`) and `src/translator/anthropic/tool-change.ts`
  (`systemContentBlockText`, the `tool_removal` flatten text).
- Unsupported/400 shape: `src/lib/error.ts:131-141` (`type:"translation_error"`, `code:<kind>`, **no `param`**);
  `src/translator/anthropic/translation-issue.ts:9-24`.

## Scope

### A. IR additions (carriers, documents, stream signature)

- `Kernel/Conversation/ConversationOpaqueCarrier.cs`: `public sealed record ConversationOpaqueCarrier(
  ConversationText Signature, ConversationCarrierKind Kind, ConversationText? EncryptedContent = null,
  ConversationText? ItemId = null)`, and `ConversationCarrierKind { Reasoning, Compaction, Redacted }`
  (one top-level type per file, unique names).
- `ConversationPart.ReasoningPart` gains exactly one member: `public ConversationOpaqueCarrier? Carrier { get; init; }`.
  No `Compaction` part member is added: an Anthropic `thinking`, `redacted_thinking`, Responses `reasoning` and Responses
  `compaction` item are one block kind on the client boundary (canonical-ir.md section 3 is edited to match, below).
- `ConversationPart.DocumentPart` replaces `Reference` with the source fields the translated cell must forward:
  `public sealed record DocumentPart(ConversationText SourceType, ConversationText? Title = null,
  ConversationText? Text = null, ConversationText? Url = null, ConversationText? FileId = null,
  ConversationText? Data = null, ConversationText? MediaType = null)`. `AnthropicMessagesRequestDecoder.Parts.cs`
  fills them from `source` (`:232-274`); the Chat flatten keeps its exact bytes by resolving
  `Url ?? FileId ?? MediaType` in that order (`CopilotChatRequestEncoder.Messages.cs:306-320`).
- `ConversationStreamEventKind` gains `SignatureDelta`, with
  `ConversationStreamEvent.SignatureDeltaEvent(int Index, ConversationText Signature)` and its implicit conversion. The
  Chat decoder never emits it; the Responses SSE decoder emits it for reasoning and compaction items; the Anthropic
  stream encoder writes it. Consequence: `tests/Ghcp.CodecTests/Fixtures/AnthropicToChat/ir-union-members.json` is
  regenerated by `build.fsx source-literal-guard --write-unions`, and `AnthropicToChatStreamUnionTests` gains the case
  and its expected frame (a 0007a pin change, section H).
- `AnthropicMessagesRequestDecoder.Parts.cs:133-142` stops discarding: a `thinking` block becomes
  `ReasoningPart(summary)` with `Carrier = ConversationOpaqueCarrierCodec.Decode(signature)`; a `redacted_thinking`
  block becomes `ReasoningPart(null)` with `Carrier = ConversationOpaqueCarrier(Redacted, EncryptedContent: data)` and
  `Signature` empty. The thinking-history entries move in `IgnoredFieldList`/`SemanticFieldList` from "dropped by the
  decoder" to "dropped by the Chat encoder" (`lossy_thinking_omitted_from_prompt`, unchanged text and count), so the
  Chat encoder emits the same bytes for every 0007a fixture.
- `ConversationOpaqueCarrierCodec` (`Kernel/Conversation/`, static): `Encode(ConversationPart.ReasoningPart)` and
  `Decode(ConversationText signature)` reproduce `signature-codec.ts` exactly, including both split rules: reasoning
  splits at the **last** `@` and requires a non-empty id; compaction requires the `cm1#` prefix, splits at the **first**
  `@`, and requires a non-empty encrypted side and id. A signature without a separator, or with an empty side, yields a
  carrier with an empty id. **The `Kind` decides replay, not the id alone:** a `Redacted` carrier always replays (its
  encrypted content is the whole payload and it has no id — `anthropic-to-responses.ts:202-206`,
  `response-items.ts:185-193`); a `Reasoning` or `Compaction` carrier with an empty id never replays.
- `Kernel/Conversation/ConversationFlattening.cs` (static) takes over the Chat tier's three flatteners
  (`FormatDocument`, `FormatSearchResult`, `[tool removed: …]`/`[tool reference: …]` labels,
  `CopilotChatRequestEncoder.Messages.cs:282-337`) and is used by both the Chat encoder and the Responses encoder. That
  adds **no slice edge**: `CopilotResponsesWire` imports `Kernel` only.
- `ConversationUnsupportedFeature` gains `StopSequences`, and `AnthropicMessagesAdapter.MapTranslationFailure` takes the
  target wire (`UpstreamWire`) so the rejection texts are the reference's per-wire texts (U1-U3 below) with the same
  `type:"translation_error"` / `code:<kind>` / no-`param` envelope. The Chat texts and codes are unchanged.

### B. Adapter inventory: 3 inbound + 3 outbound

- New `src/Ghcp/Features/OpenAiResponsesProtocol/OpenAiResponsesAdapter.cs`:
  `public sealed class OpenAiResponsesAdapter : IInboundConversationAdapter` with `Protocol => ClientProtocol.OpenAiResponses`
  and `Validate` delegating to `OpenAiResponsesRequestValidator.Validate` — a mirror of `OpenAiChatAdapter`
  (15 lines, same-protocol caller: the 0008 `/responses` routes). **No IR decoder**: `OpenAiResponsesProtocol`'s
  `ConversationRequest` decoding stays 0010's.
- New `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesAdapter.cs` implementing `IOutboundConversationWire`
  (`Wire => UpstreamWire.CopilotResponses`, the encoder, the two decoders and the stream codec), so
  `SourceRules.fs:343-345` grows 4 -> 6 expected pairs and `Plants.fs:51-62` grows to six adapters plus the duplicate.
  The class is `CopilotResponsesAdapter`, not `CopilotResponsesWire`: a type named after its own namespace does not
  bind from `Ghcp.Features.GenerativePipeline`, because lookup through the enclosing `Ghcp.Features` finds the
  namespace first and yields CS0118. The repo convention is `CopilotChatAdapter`/`CopilotMessagesAdapter`; the
  mutation row that says "the `CopilotResponsesWire` pair" stays valid, since it names the slice.
- `canonical-ir.md` section 2's count sentence becomes: **"0009 completes 3 + 3 entry points (inbound Chat, Messages,
  Responses; outbound Chat, Messages, Responses); the Responses IR decoder/encoder land in 0010."** `design.md` needs
  no edit.
- Stream codecs after this goal: decoders `CopilotChatSseDecoder` and `CopilotResponsesSseDecoder`; encoder
  `AnthropicMessagesStreamEncoder`. There is no Messages SSE decoder and no Chat stream encoder, and this goal adds
  neither.

### C. Messages -> Responses request cell (`CopilotResponsesWire`)

One encoder, one narrowed shaping entry, no second shaping path:

- `CopilotResponsesRequestEncoder.Encode(ConversationRequest, ModelProfile) -> CopilotResponsesEncodedRequest` writes
  ghc-proxy's field set and order-independent content (`anthropic-to-responses.ts:60-103`): `model` = the **resolved**
  model the IR carries, `input[]`, `instructions`, `temperature` (`?? null`), `top_p` (`?? null`), `top_k` (only when decoded),
  `max_output_tokens`, `tools` (`null` when empty), `tool_choice` (`"auto"` when absent), `metadata` (copied object or
  `null`), `safety_identifier`/`prompt_cache_key` from `metadata.user_id` (`:42-43,449-463`), `stream` (`?? null`),
  `store:false`, `parallel_tool_calls:true`, `text` (when the IR carries a format) and `reasoning` +
  `include:['reasoning.encrypted_content']` (when the IR carries an effort or mode). Reasoning effort is resolved and
  clamped **here** (`:371-423`, including `rewriteRejectedUnrankedEffort`), never by a later op: the profile argument
  is what the clamp reads, because the IR carries only `Mode`, `BudgetTokens` and `Effort`
  (`ConversationReasoning.cs`) and no advertised-effort list. The clamp is not a second implementation —
  `CopilotResponsesPatchPlan.ClampEffort(effort, profile, out clamped)` is the 0008 code path
  (`CopilotResponsesPatchPlan.cs:287-330`) and widens from `private static` to `internal static`, so the passthrough
  plan's op 12 and this encoder run the same clamp. Serialization uses
  `Kernel/JsJson` (`JsJsonWriter`, `JsNumberText`) for every tool `arguments` text and re-serialized subtree;
  `JsonSerializer`, `ToString`/`Format` and hand-built JSON are forbidden at those sites.
- **Shaping is not duplicated, and the passthrough plan is not reused.** The runner calls a new
  `CopilotResponsesPatchPlan.BuildTranslated(CopilotResponsesTranslatedFacts facts, ModelProfile profile,
  CopilotRequestContext clientContext)` (the `BuildInputTokens` precedent) whose facts the encoder produces. The facts
  are `OpenAiResponsesRequestFacts`' translated subset: phase count, `max_output_tokens`, `stream`-null,
  `StreamTrue`, **temperature/top-p key presence**, `HasAgentInitiator`, `Vision` and the `SubagentMarkerPayload`
  marker (`CopilotResponsesPatchPlan.cs:47-60,175-178`). Presence means *key present*: the encoder always writes
  `temperature: null` and `top_p: null`, and the reference deletes on `key in payload`
  (`parameter-filter.ts:107-122`), so op 9 strips both keys on a reasoning model and records
  `responses.parameter_filter:2`; a presence flag that meant "non-null" would record nothing and leave the keys
  upstream rejects in the body. It emits **only** op 8 (phase strip), op 9 (reasoning-model parameter filter), op 10
  (floor) and op 11 (`stream:null` removal), plus `SubagentMarker.Apply` and the headers from
  `InitiatorResolution.BuildResponsesHeaders(normalizedContext, facts.HasAgentInitiator, facts.Vision)` with their
  effects. It emits **no** op 0/1/2/3/4/5/6 and **no** op 12: those are passthrough-only (0008) or already inside the
  encoder. `CopilotResponsesRequestEncoder` must not re-implement them; a test asserts the encoder output still
  carries `phase`/`stream:null`/an unfloored `max_output_tokens` and the post-plan body carries neither.
- **Ignored fields are counted, never dropped silently.** `CopilotResponsesRequestEncoder` emits
  `lossy_field_ignored:<path>` for every `ConversationExtension` whose `Path` does not start with `metadata.`, for
  `Metadata.ContextManagement`, and for `ConversationReasoning.BudgetTokens` as `thinking.budget_tokens` (decision 7;
  the Chat cell's rule at `CopilotChatRequestEncoder.cs:15-30,109,135,165,187,236-246`). The decoder keeps most of the
  reference's drops as **typed IR fields**, not as extensions, so the counting is split in two and the encoder does the
  second half itself, path for path as Chat does it:
  - the extension loop carries the keys the decoder names as extensions (`AnthropicMessagesRequestDecoder.cs:146,215,
    260,299,327,350`, `Parts.cs:49,54`): unknown top-level keys (`container`, `mcp_servers`), `messages[*].*` and
    `output_config.<key>`;
  - the typed fields are counted by the encoder: `ConversationPart.CacheHint` as `<path>.cache_control` on
    `system[*]` and `messages[*].content[*]` (recursing into tool-result content), `TextPart.Citations` as
    `<path>.citations`, `DocumentPart.Title` as `messages[*].content[*].title`,
    `FunctionTool.Strict` as `tools[*].strict`, `ToolChoice.ParallelToolCalls` as
    `tool_choice.disable_parallel_tool_use`, and a non-null `ConversationReasoning.Effort` under
    `thinking:{type:"disabled"}` as `output_config.effort`. `metadata.*` is the one carve-out: this cell copies
    `ConversationMetadata.Raw` whole, so counting those paths would count a field it forwards. The
    `ignored-fields-counted` fixture pins all eight paths.
- Rejections, before dispatch, as `ConversationTranslationException` -> `MapTranslationFailure(..., UpstreamWire.CopilotResponses)`:
  - U1 `StopSequences` -> 400 `unsupported_stop_sequences` — `Anthropic stop_sequences cannot be forwarded through the
    Responses execution path.` (`:425-436`);
  - U2 `ServiceTier` -> 400 `unsupported_service_tier` — `Anthropic service_tier is not supported on the Responses
    execution path.` (`:438-446`);
  - U3 a `BuiltinTool` declaration -> 400 `unsupported_server_tool` — `Anthropic built-in/toolset "<type>" cannot be
    translated to the Responses API.` (`:272-281`);
  - U4 an inline `tool_addition` definition -> 400 `unsupported_tool_addition_definition` with 0007a's text.
  `invalid_tool_schema` (`:283-291`) is **not** reachable here: the Messages validator already rejects a non-builtin
  tool without `name`/`input_schema` (`Blocks.cs:538-556`), so that row is `NotApplicable` with a validator fixture.

**Mapping rows and outcomes.** Every row of the reference doc's two tables, its three-item Unsupported list, and its
`top_k` note is named here with its outcome and the budget for its fixture. `Exact` = canonical-JSON-equal to the
oracle; `Lossy` = equal plus a counted effect; `400` = a pre-dispatch rejection with the pinned code and text;
`NotApplicable` = unreachable on this cell, proved by a validation fixture.

| Row (doc line) | ghc-proxy (`ee0b3d5`) | ghcp outcome |
|---|---|---|
| `system` -> `instructions` (`:86`) | `:82,248-259`: a string is kept; block texts join with one space; empty -> `null` | `Exact` (owned text) |
| user text -> `message`/`input_text` (`:87`) | `:145-179`, `response-items.ts:122-124` | `Exact` |
| user image -> `message`/`input_image` (`:88`) | `response-items.ts:130-136`: `data:<media>;base64,<data>`, `detail:"auto"` | `Exact` |
| user `tool_result` -> `function_call_output` (`:89`) | `response-items.ts:221-230`: `call_id`, `output`, `status`; `is_error` -> `incomplete` | `Exact` |
| user `search_result` -> `message`/`input_text` (`:90`) | `response-items.ts:49-50` + the shared `formatSearchResultBlock` text | `Lossy`: `lossy_search_result_flattened` |
| `tool_result` `search_result` content -> `function_call_output` (`:91`) | `response-items.ts:272-274` | `Lossy`: `lossy_search_result_flattened` |
| assistant text -> `message`/`output_text` (`:92`) | `response-items.ts:58-67,126-128`, `phase` from `:95-120` (`commentary` when text and `tool_use` coexist) | `Exact`; op 8 removes the `phase` key |
| assistant `tool_use` -> `function_call` (`:93`) | `response-items.ts:209-219`: `call_id`, `name`, `arguments`, `status:"completed"` | `Exact` |
| assistant reasoning with replay signature -> `reasoning` (`:94`) | `anthropic-to-responses.ts:220-236`, `response-items.ts:172-183` | `Exact` when the carrier is `Reasoning` with an id; else `Lossy`: `lossy_thinking_omitted_from_prompt` |
| compaction carrier -> `compaction` (`:95`) | `response-items.ts:195-207` (needs `id` and `encrypted_content`) | `Exact` |
| function tools -> Responses function tools (`:96`) | `anthropic-to-responses.ts:261-300`: no `strict` invented; the scoped annotation strip | `Exact` (delta `responses-schema-annotation-scope`, 0008) |
| `thinking: disabled` -> `effort:"none"`, `summary:null` (`:102`) | `:375-377,331-337` | `Exact`; clamp-exempt unless the model is in `RejectedUnrankedEfforts` |
| `thinking: adaptive` (no effort) -> candidate `medium` (`:103`) | `:383-385,407-423` | `Exact` after the clamp |
| `thinking: enabled` (no effort) -> the configured default (`:104`) | `:387-389`, `strategy-registry.ts:147-150`: the route always passes `reasoningEffortResolver`, and `config-store.ts:63-65` returns `modelReasoningEfforts?.[model] ?? DEFAULT_REASONING_EFFORT`, which `config.ts:85` sets to `'high'` | `Exact` with **`high`**: the translator's own `?? 'medium'` never fires on the route, so the doc's "defaulting to `medium`" is stale against the code and the code wins; ghcp has no `modelReasoningEfforts` until 0011, so its default is `high` too |
| `output_config.effort` -> `reasoning.effort` (`:105`) | `:379-381,407-423`: ranked values clamp to the highest advertised; `none`/`minimal` pass; `grok-4.5`+`none` -> lowest ranked | `Exact` after `rewriteRejectedUnrankedEffort` |
| `output_config.format` -> `text.format` (`:106`) | `:340-360`: `json_schema`, name default `anthropic_output`, `description`/`strict` carried | `Exact` (scope F) |
| mid-conversation `tool_addition` (`:107`) | dropped when the tool is already declared; inline definition -> 400 (`:107`, `systemContentBlockText`) | already-declared -> dropped+counted; inline -> `400` U4 |
| mid-conversation `tool_removal` (`:108`) | flattened to `[tool removed: <server>/<name>]` | `Lossy`: `lossy_system_tool_removal_flattened` |
| `tool_result.tool_reference` (`:109`) | flattened to `[tool reference: <name>]` only inside `tool_result.content` (`response-items.ts:288-293`); the block itself is a 400 unless `acceptToolReference` | `400` by the Messages validator: ghcp owns the key (`GhcpConfigKeyRegistry.cs:104`, 0011) and the runner hard-codes `acceptToolReference:false`, which is ghc-proxy's default; the flatten branch is unreachable |
| `apply_patch` custom tool shim (`:110`) | 0008 op 3, Responses-client only | `NotApplicable`: the validator treats `type:"custom"` as a function tool (`Blocks.cs:538-540`), so such a tool maps through the function-tools row; the shim never applies to a translated body |
| Responses context compaction (`:111`) | `responsesApiAutoContextManagement`, off by default | `NotApplicable` here; owned by 0011 |
| `stop_sequences` (`:117`) | 400 `unsupported_stop_sequences`, `:428-436` | `400` (U1) |
| `service_tier` (`:118`) | 400 `unsupported_service_tier`, `:438-446` | `400` (U2) |
| Anthropic built-in/toolset (`:119`) | 400 `unsupported_server_tool`, `:272-281` | `400` (U3) |
**Extras the table parser cannot see** — each its own fixture with `matrixRow:null`, counted in the request suite.
`top-k-forwarded` is the reference doc's `:128` prose note; the rest are reference behaviors the doc's tables do not
name:

| Extra | Reference | Outcome |
|---|---|---|
| `system-message` | `:111-143`: `message{role:"system"}` with joined text; empty -> no item | `Exact` |
| `document-file` | `response-items.ts:140-145`: `input_file{file_id}` | `Exact` |
| `document-url` | `:147-152`: `input_file{file_url}` | `Exact` |
| `document-base64` | `:154-163`: `input_file{file_data:"data:<media>;base64,<data>"}` | `Exact` |
| `document-text` | `:165-167`: `input_text` of the source text | `Exact` |
| `document-omitted` | `:169`: `input_text("[document attachment omitted]")` (the Responses cell's own bare fallback, **not** the Chat tier's `[document attachment omitted: <type>]`) | `Exact` |
| `document-in-tool-result` | `:275-287`: file/url/base64 -> `input_file`, text/content -> `formatDocumentBlock` | `Exact` + `Lossy` for the text/content form (`lossy_document_flattened`) |
| `server-tool-use` | `:196-218` + `response-items.ts:209-219`: `server_tool_use`/`mcp_tool_use` -> `function_call` | `Exact` |
| `server-tool-result` | `:232-241`: `output` is the string, or `JSON.stringify(content)` | `Exact` |
| `tool-choice-absent` | `:305-307`: `"auto"` | `Exact` |
| `tool-choice-auto` | `:309-310`: `"auto"` | `Exact` |
| `tool-choice-any` | `:311-312`: `"required"` | `Exact` |
| `tool-choice-tool` | `:313-314`: `{type:"function",name}` | `Exact` |
| `tool-choice-tool-without-name` | `:314`: `"auto"` — dead in the reference too (`anthropic-messages.ts:244-246` requires `name`) | `NotApplicable`: the Messages validator requires `tool_choice.name` (`AnthropicMessagesRequestValidator.Blocks.cs:584`, `:222-234`), proved by that validator fixture |
| `tool-choice-none` | `:315-316`: `"none"` | `Exact` |
| `user-id-parse` | `:42-43,449-463`: `user_<id>_account` and `_session_<id>` -> `safety_identifier`/`prompt_cache_key`, `null` otherwise | `Exact` |
| `metadata-copy` | `:89`: shallow copy, `null` when absent | `Exact` |
| `image-in-tool-result` | `response-items.ts:269-271` | `Exact` |
| `parallel-tool-calls-include` | `:93-101`: `parallel_tool_calls:true`, `include:['reasoning.encrypted_content']` only with `reasoning` | `Exact` |
| `is-error-incomplete` | `:228`: `status:"incomplete"` | `Exact` |
| `top-k-forwarded` | `:85` (the doc's `:128` prose note) | `Exact`: the upstream body keeps `top_k` (no translated op removes it) |
| `invalid-tool-schema` | 400 `invalid_tool_schema`, `:283-291` | `NotApplicable`: the Messages validator rejects a tool without `name`/`input_schema` first (`Blocks.cs:538-556`), proved by that validator fixture |
| `tool-addition-definition` | `:107` + `tool-change.ts:37-44`: an inline definition is a 400 | `400` (U4), `unsupported_tool_addition_definition`, one fixture with its `error.json` |
| `empty-string-content` | `:145-186`: a message whose string content is empty contributes no item, dropped at the service boundary in `core/capi/subagent-marker.ts:86-95` (called from `ingest/anthropic-messages.ts:11`); the reference's oracle body for `[user "hi", assistant "", user ""]` has exactly one `input` item | `Exact`: ghcp keeps the same one item, so the conversation tail (and the `X-Initiator` it derives) matches |
| `ignored-fields-counted` | `anthropic-to-responses.ts:60-103,292-297` + `response-items.ts:122-136`: the payload is built field by field, so an unknown field never reaches it | `Lossy`: one `lossy_field_ignored:<path>` effect per dropped field (the clause above), and none for `metadata.*` |

The row table above is exactly the 24 parsed rows (11 exact, 10 policy, 3 unsupported); the 26 rows of the extras table
are the parser-invisible cases. 24 + 26 = the 50 cases of `MessagesToResponsesRequest`.

### D. Responses -> Messages response and stream cell

**Non-stream decoder.** `CopilotResponsesResponseDecoder.Decode(ReadOnlySpan<byte>, List<string>) -> ConversationResponse`
reproduces `responses-to-anthropic.ts:21-219`: `id`, `model`, `stop_reason` (`:179-198`: `completed` -> `tool_use` when
any `function_call` item exists else `end_turn`; `incomplete` + `max_output_tokens` -> `max_tokens`; `incomplete` +
`content_filter` -> `end_turn`; anything else -> no stop reason), `usage` (`:200-219`), and the output mapping —
`reasoning` -> `ReasoningPart` with `Carrier.Kind = Reasoning` and `Signature = Encode(item)`, **dropped when the joined,
trimmed summary text is empty** (`:45-53,112-124`; `THINKING_TEXT` only when `summary` is absent or empty);
`function_call` -> `ToolCallPart` **only when both `name` and `call_id` are present** (`:55-61,126-139`), with
`arguments` parsed by `Kernel/JsJson` (empty/whitespace -> `{}`, array -> `{"arguments":[…]}`, object -> itself,
invalid -> `{"raw_arguments":<text>}`); `message` -> `TextPart` from `output_text` + `refusal` + any string `text`,
dropped when empty (`:62-68,88-110`); `compaction` -> `ReasoningPart(null)` with `Carrier.Kind = Compaction` only when
`id` and `encrypted_content` are both present (`:69-80`). An unmapped item type is skipped (no error); an empty output
falls back to one `TextPart` from `output_text` (`:167-177`).

**Stream decoder.** `CopilotResponsesSseDecoder` (`IAsyncEnumerable<ConversationStreamEvent>` over
`SseFrameReader(FetchEventStream)`) reproduces `responses-stream-translator.ts` and
`src/routes/messages/strategies/responses-api.ts:44-88`:
- `ping` -> `ConversationStreamEvent.KeepAlive`, and the Anthropic stream encoder writes
  `event: ping\ndata: {"type":"ping"}\n\n` (the reference forwards it, `responses-api.ts:44-50`); an empty `data` frame
  produces no event (`:52-54`).
- `response.created` -> `ResponseStarted` with provisional usage (`input_tokens - cached_tokens`, `output_tokens` 0,
  `cache_read_input_tokens` **always present**, `0` when unreported — `:95-118`).
- `response.output_item.added` for `function_call` -> `PartStarted(ToolCall)` plus one initial `ToolArgumentsDelta` when
  `arguments` is non-empty (`:120-148`).
- `response.output_text.delta|done` -> `TextDelta` in one block per (`output_index`,`content_index`); `.done` alone
  emits one delta (`:241-283`).
- `response.reasoning_summary_text.delta|done` -> `ReasoningDelta` in one block per `output_index`, deduplicated per
  (`output_index`,`summary_index`), the block staying open until `response.output_item.done` supplies the signature
  (`:285-332`).
- `response.output_item.done` for `reasoning`/`compaction` -> `ReasoningDelta(THINKING_TEXT)` when the block has no
  delta yet, then `SignatureDelta`, then `PartCompleted` (`:150-210`).
- `response.function_call_arguments.delta|done` -> guard (`E`), then `ToolArgumentsDelta`; `.done` emits one delta when
  the lane has none; then `PartCompleted` (`:334-402`). A **falsy** delta (empty string) returns before the lane opens
  or is marked as having a payload (`:337-339`), so the following `.done` still carries the arguments; the
  `arguments-empty-delta` stream case pins that (`:338`).
- `response.completed|incomplete` -> close every open block in ascending index order, then `ResponseCompleted` with the
  mapped stop reason and final usage (`:404-425`); a second terminal event is ignored (`:407-409`).
- `response.failed` -> **close nothing**, one `StreamFailed` carrying `response.error.message`, default
  `The response failed due to an unknown error.` (`:427-432`).
- `error` -> **close nothing**, one `StreamFailed` carrying the event's `message`, default
  `An unexpected error occurred during streaming.` (`:434-439`).
- upstream frame whose `data` is not JSON anywhere -> one `StreamFailed` whose message is the pinned replacement
  `Responses stream carried a frame whose data was not JSON.` The whole frame is parsed once before dispatch, so a
  syntax error after the fields a handler reads still fails (the reference's `JSON.parse` covers the chunk). The
  reference passes the engine's `SyntaxError` text, which is not reproducible; parity delta
  `messages-responses-stream-json-error`.
- upstream frame whose JSON parses but whose declared shape is not the protocol's (a JSON `null` frame, a terminal
  event with no `response` envelope, a non-numeric non-`null` `usage.input_tokens`) -> one `StreamFailed` with
  `Responses stream carried a frame whose shape was unexpected.` (the reference throws a `TypeError`-shaped engine
  message, or, for a non-numeric count, forwards `input_tokens:null`; parity delta
  `messages-responses-stream-shape-error`). A `null` `usage` on `response.created` or a terminal event and a `null`
  `input_tokens`/`output_tokens` are treated like absent (0), matching the reference's `?? 0`; only a non-`null`
  non-number count keeps the shape error, so the delta remains registered for `usage-not-a-number`.
- **The conversion covers every handler.** The whole dispatch runs inside one `try`, so the envelope and usage reads
  are guarded like the handlers: only the reopen transition (`E`) throws its own message, through a dedicated
  exception type so no framework `InvalidOperationException` text can leak into the client frame. The reference wraps
  the entire chunk translation in the strategy's catch (`execution-strategy.ts:68-95`); an exception escaping here
  would abort the response instead. The suite pins a trailing-comma frame, a trailing-garbage frame after the read
  fields (key order), a terminal frame with no envelope, a non-numeric `usage.input_tokens`, `usage:null` on created
  and completed, and null token counts.
- end of stream without a terminal event -> `StreamFailed('Responses stream ended without completion')` (`:81-88`).
- Every other event type is ignored (`:76-78`).
- **Kinds.** Every failure above is `ProxyErrorKind.TranslationFailure` (the only kind the encoder writes verbatim); a
  deadline or upstream abort stays `Timeout` with 0007a's text. The guard's throw (the reopen case, `E`) is caught
  **inside the decoder's own event loop**, which emits exactly one `StreamFailed` with the thrown message: the runner's
  stream path catches transport exceptions only (`GenerativePipelineRunner.Streams.cs:147-152`), so an uncaught
  translation error there would abort the response instead of framing an `error` event.

**Encoder additions (`AnthropicMessagesStreamEncoder`), exactly three.** `SignatureDelta` writes
`{"type":"content_block_delta","delta":{"type":"signature_delta","signature":…}}`; `StreamFailed` with
`ProxyErrorKind.TranslationFailure` writes `error.Message` verbatim (`type:"api_error"`) instead of the generic text;
`KeepAlive` writes the `ping` frame. Timeout and every other kind keep the existing mapping, so every 0007a Chat stream
fixture stays byte-identical (the Chat decoder never emits `KeepAlive` or `SignatureDelta`).
`AnthropicMessagesResponseEncoder` writes `signature` from `ReasoningPart.Carrier.Signature` after `thinking`, and
omits the key when the carrier is absent.

**Runner.** `GenerationOutput` gains `TranslatedMessagesResponses`, selected when
`selection.Decision.Wire == UpstreamWire.CopilotResponses` on the translated tier; the plan carries
`BuildTranslated(...)`'s ops plus `encoded.Body` as the generation body, and the two write paths branch on it exactly as
the Chat-translated branch does today (`GenerativePipelineRunner.Streams.cs:27,120,166`). `PatchOutcome` records tier
`translated` and the wire; overload fallback stays same-wire (`OverloadFallbackEligibility.cs:49-63`) and the Host suite
pins that.

### E. Function-call stream guard (`function-call-stream-guard.ts`)

- `ResponsesFunctionCallGuard` reproduces the state machine exactly: structural limit **20**, in-string limit **256**,
  whitespace is `space`, `\r`, `\n`, `\t` only (`:25-27`), `"` toggles the string context, `\` inside a string escapes
  the next character, both a quote and a backslash reset the run, and the run carries across deltas because the state is
  per lane (`:10-90`). A run **greater than** the limit trips; exactly 20 / exactly 256 does not.
- A trip closes every open block (ascending index) and emits one Anthropic `error` event with the reference text:
  `Received function call arguments delta containing more than 20 consecutive whitespace characters outside a JSON
  string, or more than 256 inside one.` (`:359-365,441-449`). Frame shape: the 0007a encoder's
  `event: error\ndata: {"type":"error","error":{"type":"api_error","message":"<text>"}}\n\n`.
- A delta or done for a lane already closed throws `Cannot reopen a completed tool call block.` (`:480-518`); the throw
  leaves `onEvent`, reaches the strategy's catch (`execution-strategy.ts:84-95`) and becomes one `StreamFailed` with
  that message. Nothing is emitted after an error: no `message_delta`, no `message_stop`.

### F. Structured output routing

- On the Responses cell a `ConversationOutputFormat.JsonSchemaFormat` maps to
  `text:{format:{type:"json_schema",name,schema,description?,strict?}}` with name default `anthropic_output` and both
  optional keys carried only when the client sent them (`anthropic-to-responses.ts:340-360`). `TextFormat` and
  `JsonObjectFormat` never reach this cell (the Messages validator produces `JsonSchemaFormat` or nothing).
- Selection is 0007a's except that the Responses target now succeeds: a format carrying `description` or `strict` is
  `Unsupported` natively and therefore selects Responses (`canonical-ir.md:214-227` rule 3). The fallback is
  ghc-proxy's: when the model has no `/responses` the Chat path answers 400 with the pinned format text
  (`SemanticFieldList.OutputFormatError`), and the field is never silently dropped
  (`docs/messages-routing-and-translation.md:23-30`).

### G. Usage, S6

- **Usage mapping (Responses).** `input_tokens = usage.input_tokens - usage.input_tokens_details.cached_tokens`
  (missing components count as 0); `output_tokens = usage.output_tokens ?? 0`; `cache_read_input_tokens` present iff
  `cached_tokens` is present; `cache_creation_input_tokens` only when `cache_write_tokens` is truthy (`:200-219`, so a
  zero write is omitted); `usage` absent -> `0`/`0`. Streaming `message_start` is provisional: `output_tokens` 0 and
  `cache_read_input_tokens` always present (`0` when unreported), matching `:111-115`.
  `output_tokens_details.reasoning_tokens` has no Anthropic field: it is ignored (a response-side projection drop, not
  counted, canonical-ir.md section 5) and the suite pins its absence.
- **S6.** `bench/scenarios/s6/{request.json,response.sse,upstream.responses.{json,oracle.json,meta.json},client.messages.sse}`
  lands as a `stage:"pre-parity"` row in `scenarios.json`: the S3 request against a `/responses`-only catalog model
  with reasoning carriers, a Responses SSE response, the translated upstream body and the ordered Anthropic client
  events. `MessagesToResponsesBenchTests` asserts fixture integrity and that S6 runs the translated Responses cell
  (upstream path `/responses`, captured body equal to `upstream.responses.json`) rather than the pending 400.

### H. 0007a provenance and the pin changes this goal makes

The pending 400 and the translated cell **cannot coexist**: `WireSelector.Select` returns the rejection instead of the
translated Responses decision for exactly the requests this goal serves (`WireSelector.cs:44-51`), and selection is a
pure function of (protocol, facts, target). So the following 0007a artifacts change, and each is a deliberate pin change
recorded here rather than a surprise in review:

- `tests/Ghcp.CodecTests/Fixtures/WireSelection/messages.oracle.json` — the 7 `/responses` rows drop the
  `messages-responses-pending` delta and take the reference status; `ghcProxyPath` stays `/responses`. New sha256
  replaces `985e8a…` in `generate-selection.manifest.json:23`.
- `docs/evidence/0007a-canonical-ir-chat-translation/probes/generate-selection.ts` — the `pendingBody`/`pending`
  replacement (`:8-9`), the `expectedStatus` ternary (`:46`) and the `ErrorDialect` emission block (`:52-58`) are
  removed; `generate-selection.out.txt` and `generate-selection.manifest.json` are re-recorded by re-running the probe
  against the pinned checkout (bun 1.4.5, `ghcProxyCommit`/`ghcProxyClean` asserted).
- The four `tests/Ghcp.HostTests/Fixtures/ErrorDialect/messages-responses-pending.*` files are **deleted**, and the
  Host provenance test is **not** repointed at 0009's data. Its `claims` dictionary comes from
  `TranslationOracleFiles.ManifestFiles(root)` (`TranslationOracleFiles.cs:33-58`), which enumerates only
  `docs/evidence/0007a-…/probes/*.manifest.json` and throws on any other `ghcProxyCommit` — so a 0009 Host claim can
  never appear there, and naming one would turn the test red. `HostOracleFixturesMatchManifests`
  (`TranslationOracleProvenanceHostTests.cs:9-28`) instead asserts that the four
  `ErrorDialect/messages-responses-pending.*` paths are absent from the tree **and** from every 0007a manifest, which
  is the truthful statement its data source can carry. The 0007a `TranslationOracleProvenanceHost` threshold row stays
  1. 0009's own `MessagesToResponsesProvenanceTests` claims
  `tests/Ghcp.HostTests/Fixtures/MessagesResponses/*.json` against 0009's manifest, with the private `EvidenceRoot`
  constant of scope J and the same "claimed by exactly one entry, matching sha256" rule.
- `tests/Ghcp.HostTests/MessagesTranslatedParityTests.cs` — `AssertSelectionAsync` stubs `/responses` with a Responses
  body (`:85`), branches on the Responses wire for the initiator (`user`) and the encoded body's id instead of the Chat
  fixture's `native`, and drops the `messages-responses-pending` arm (`:60`). The initiator is `user`, not `agent`: the
  selection oracle's inputs are a single user message, so `hasAgentInitiator` is false
  (`context-management.ts:14-32`) and `InitiatorResolution.ResolveInitiator(false, null)` returns `user`; the `agent`
  the existing test asserts belongs to the native-Messages arm, whose headers are hard-coded. `RouteRows` (24) is
  unchanged.
- `.harness/SmokeChat.fs` — `checkPendingMessages` (`:279-302,340`) becomes `checkTranslatedMessagesResponses` with two
  cases, `messages-responses-only-translated` and `messages-chat-responses-translated`, asserting 200, the ordered
  client events and the captured `/responses` body. `docs/evidence/0007a-…/smoke-expected.json` loses the two
  `*-pending-400` names; 0009's own `smoke-expected.json` lists the two new ones (the file is unclaimed by any 0007a
  manifest, so no sha moves).
- `DeltaIds.cs:20,30,39` and `FixtureJson.cs:17` drop `messages-responses-pending`; `WireSelectorTests.cs:56` and
  `ErrorRouteTests.cs:191` lose the now-dead arm.
- `tests/Ghcp.CodecTests/AnthropicToChatStreamUnionTests.cs` — the `KeepAlive` arm starts writing
  `event: ping\ndata: {"type":"ping"}\n\n` (scope D), so its union row's expected types change from `[]` to
  `["ping"]` and the `WrittenCount == 0` assertion for that row goes (`:30,47-51`). The `SignatureDelta` member joins
  the same table with its `content_block_delta` frame and `ir-union-members.json` is regenerated
  (`build.fsx source-literal-guard --write-unions`). Both are 0007a pin changes, and the Chat decoder still emits
  neither event, so every Chat fixture stays byte-identical.
- **Frozen evidence.** The 0007a mutation descriptors and their red/green logs are historical records: `evidence-guard`
  validates a frozen row's shape, links and file existence, not its content against the current tree
  (`EvidenceGuard.fs:451-505`), so editing `SmokeChat.fs` or `messages.oracle.json` does not invalidate them. What it
  *does* require, and this goal preserves: no 0007a evidence file is deleted or renamed. `probes/regenerate.json` is
  the one recorded artifact that becomes stale (`head`/`committed`); it is rewritten only by running
  `oracle-regen --check` against the pinned reference with bun, so **the implementation PR runs it once for 0007a** and
  commits the new `regenerate.json` + `regenerate.json`-covered outputs. If the host cannot run bun against the pinned
  checkout, that is a stop-and-report item, not a silent skip.
- **Lesson carried from 0007c/0007d.** No mutation row in this goal targets a file under `docs/evidence/`: the mutation
  plan, the threshold file and every probe live there, so threshold tampering is caught by
  `MessagesToResponsesThresholdsTests` (contract-literal equality) instead of by a mutation row.

### I. Fixtures, oracles, bench, smoke

- Roots: `tests/Ghcp.CodecTests/Fixtures/MessagesToResponses/{case}.{in,oracle,out.responses,meta}.json` for request
  rows (`.error.json` instead of `.out.responses.json` for `400` rows, `.effects.json` also for `Lossy` rows,
  `matrixRow:{table,row,outcome}` — `null` for extras — in every `meta.json`), `.../response/<case>.{upstream,oracle,client,meta}.json`
  and `.../stream/<case>.{upstream.sse,oracle.sse,client.sse,meta.json}` for the return direction, and
  `.../matrix-rows.oracle.json` for the parsed rows. Guard, carrier, usage, structured-output and adapter assertions
  are code-only cases. The `Bench` suite reads `bench/scenarios/s6`. Host fixtures live in
  `tests/Ghcp.HostTests/Fixtures/MessagesResponses/`.
- Both new first-level fixture folders are added to `NamingGuard.fs:245-246`'s `crossSliceFixtures` set, because they
  exercise a protocol pair rather than one slice (`R7.fixture-mirror`).
- Oracle generation runs ghc-proxy at `ee0b3d5` through Bun and records `ghcProxyCommit`/`ghcProxyClean` in every
  manifest, refusing to write otherwise. It drives the **strategy**, not the translator: `createMessagesViaResponsesStrategy`
  wrapped in `runStrategy`'s stream path (`src/lib/execution-strategy.ts:68-95`), so the stream oracle reproduces the
  catch that turns a thrown guard error into one `error` frame. Where the oracle disagrees with a row above, the oracle
  wins and the row is corrected in the same PR.
- Request oracles are produced through `createServer`, as `generate-selection.ts` does, or by calling the translator
  with the same `reasoningEffortResolver` and `supportedEfforts` the route passes (`strategy-registry.ts:145-151`).
  That is what makes `thinking: enabled` record `high` (scope C): a translator call without the resolver would record
  the dead `?? 'medium'` fallback and pin the wrong effort.
- `smoke` gains the two translated cases of section H on every tier-1 RID the matrix runs; `MessagesToResponsesBenchTests`
  requires both at `pass` in `artifacts/smoke.json`.
- **Mock upstream.** `/responses` picks its scenario by model instead of serving S7 unconditionally
  (`MockEndpointMap.Responses.cs:57-62` today): the translated smoke cases and S6 need the S6 body, the way
  `MockEndpointMap.cs:459` keys S5 off the Chat model. `bench/scenarios/scenarios.json` gains the S6 entry with its
  `response` file, since `MockScenarioStore.Load` reads `id` and `response` per scenario (`MockScenarioStore.cs:23-39`).
  `MessagesToResponsesBenchTests` returns early when `artifacts/smoke.json` is absent, like
  `SmokeExpectedTests.cs:16-19`: without that, a local run of the head must-fail ("`@total = 112`, exit 0") fails on
  the missing artifact rather than on the case count.

### J. Evidence tooling (0012 precedent; no harness migration)

- No harness migration: `CaseResults.fs`, `EvidenceClauses.fs`, `OracleRegen.fs`, `TrxCounters.fs` and
  `SourceLiteralGuard.fs` logic is untouched, and no `--goal` parameter is added. No `evidence-clauses` receipt is used
  or edited.
- Harness edits are **data only**: the `adapter-count` expected table (`SourceRules.fs:343-345`, 4 -> 6), its plant
  (`Plants.fs:51-62`, 6 adapters + duplicate), the `crossSliceFixtures` set (`NamingGuard.fs:245-246`, two entries),
  `DeltaIds.cs`/`FixtureJson.cs` losing the retired id and gaining `messages-responses-stream-json-error` and
  `messages-responses-stream-shape-error`
  (`DeltaIds.All`, `FixtureJson.AllowedTranslationDeltas`; `DeltaRegistryTests.cs:62` requires every named allowlist to
  be a subset of `All`, so the ids must reach both or the new fixtures fail the registry test; it also compares
  `DeltaIds.All` against the parity matrix's delta table), and
  `HostTestTimeoutPolicyTests.OtherChangedTests` gaining the new Host classes. No threshold, baseline, allowlist reason
  or frozen evidence file is edited, and
  `HarnessBaselineTests.AddedPackagesAreAllowedAndDocumented` short-circuits because no package is added (no
  `allowed-packages.json` for 0009).
- `ci.yml` gains one `trx-counts --capture` step under `artifacts/counts/0009`, after the 0012 step, with
  `GHCP_CI_CODE_COMMIT` like its neighbours. The `filtered-counts-*` upload already takes all of `artifacts/counts/`.
- Probes under `docs/evidence/0009-messages-responses-translation/probes/` (TypeScript, Bun, each with a manifest):
  `generate-messages-responses.ts` (request, response and stream oracles plus the fixture manifest),
  `parse-mapping-tables.ts` (mdast + GFM: the reference doc's two tables **and** the `list` node under "Explicitly
  Unsupported on Translated Paths" -> `matrix-rows.oracle.json`; this file's R-COUNTS table ->
  `count-thresholds.oracle.json`), `parse-mutation-plan.ts` (both mutation tables -> `mutation-plan.json`) and
  `check-generators.ts`. Import closure follows 0007c's split: `generate-*.ts` must reach the pinned `ghc-proxy/src/`
  tree, `parse-*.ts` and `check-generators.ts` declare their mdast/GFM inputs; neither may import a harness or `Kernel`
  module. This goal's C# tests own a private `EvidenceRoot` constant and never read 0007a's `TranslationOracleFiles`
  constants.

## Done when

**Shared clauses.** Every item below uses these clauses.

> **Counts (R-COUNTS).** Counts come from TRX, never from console text.
> - One `ci.yml` tier-1 step, after the 0012 step:
>   `dotnet fsi build.fsx trx-counts --capture --trx artifacts/counts/0009 --thresholds docs/evidence/0009-messages-responses-translation/count-thresholds.json`.
>   The directory is per goal because `--capture` deletes and rewrites `<dir>/<project>/<rid>/ci-run.json`; the
>   `filtered-counts-*` upload takes all of `artifacts/counts/`.
> - `--capture` runs every threshold filter itself with `/*/*/<Class>*/*` and fails on: a missing TRX; a missing
>   `Counters` element; a non-integer attribute; `@failed` > 0; `ResultSummary/@outcome` not `Completed`;
>   `@executed` != `@passed`; `@passed` below the threshold; a filter that matches no test (TUnit exit code 8 and
>   `TrxCounters`' `Total = 0` both count, `TrxCounters.fs:386,403`); an executed test class outside the requested
>   filter. It writes `<class>.trx` and `ci-run.json` per project and RID.
> - The step must exit 0 on **every tier-1 RID the `ci.yml` matrix runs on the head**: win-x64 and linux-x64 while the
>   macOS pause of PR #25 holds, and osx-arm64 as well once that leg is restored. There is no cross-RID `--out` receipt.
> - Local iteration for one class reads `TestRun/ResultSummary/Counters/@passed` (and `@total`) from the TRX written by
>   `dotnet test tests/<Project>/<Project>.csproj -c Release -- --treenode-filter "/*/*/<Class>*/*" --report-trx
>   --report-trx-filename <Class>.trx --results-directory artifacts/counts/0009/local`, parsed with `XDocument`
>   (namespace `http://microsoft.com/schemas/VisualStudio/TeamTest/2010`); the console is never parsed.
> - **Thresholds are contract literals, not mutations.** `parse-mapping-tables.ts` parses the one table under "Filtered
>   counts" whose header row is `Class | Project | Threshold | Composition`, fails unless exactly one matches and the
>   table is non-empty, and writes `probes/count-thresholds.oracle.json` as `[{class, project, threshold}]`.
>   `MessagesToResponsesThresholdsTests` (STJ, its own `EvidenceRoot`) asserts that the committed
>   `docs/evidence/0009-messages-responses-translation/count-thresholds.json` — the file the CI step reads — equals
>   that oracle entry for entry, so lowering a threshold reds that test rather than being recorded as a mutation.
> - `parse-mapping-tables.ts` writes `Fixtures/MessagesToResponses/matrix-rows.oracle.json` as
>   `[{table, row, outcome}]` from the two tables **and** the Unsupported list (three items). Each parsed row is
>   `table ∈ {exact, policy, unsupported}`; `MessagesToResponsesMatrixCoverageTests` asserts the oracle has 24 rows
>   (11/10/3), that every row has exactly one fixture whose `meta.matrixRow` names it, that no fixture names a row
>   outside the oracle plus the 26 declared extras (which carry `matrixRow:null`), and that the request suite's case
>   count equals 24 + 26.

> **Self-test results (R-SELFTEST).** For each named case `N`, `dotnet fsi build.fsx self-test --filter N --json
> <path>` exits 0 and the JSON parses (STJ) to `{schema:1, cases:[…]}` with exactly one case named `N` and
> `passed = true`. A filter matching zero cases exits 1 and writes `cases: []` (proved by `cli.zero-match-filter`).
> Console text is never parsed, and no `selftest-expected.json` is added for this goal.

> **Behavior must-fail.** Against `main` `5bba917d`, as commands whose judgement is a TRX, a gate artifact or a
> self-test artifact read with `XDocument`/STJ — never a guard's findings-only console text, and never a docs-only
> change (every command below compiles or runs product code):
> - `dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -c Release -- --treenode-filter "/*/*/MessagesToResponses*/*" --report-trx --report-trx-filename base-m2r.trx --results-directory artifacts/0009/base`
>   exits 8 there (a TRX may not be written for zero matches; if one is, `Counters/@total = 0`); the same command on
>   the head exits 0 with `@total = 112`. `--treenode-filter "/*/*/ResponsesCarrier*/*"`,
>   `"/*/*/ResponsesStructuredOutput*/*"` and `"/*/*/ResponsesUsage*/*"` likewise match 0 there and 9 / 5 / 5 on the
>   head.
> - `dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -c Release -- --treenode-filter "/*/*/MessagesToResponsesProvenance*/*" --report-trx --report-trx-filename base-provenance.trx --results-directory artifacts/0009/base`
>   exits 8 there (no TRX, or `Counters/@total = 0`); on the head it exits 0 with `@passed = 3`, including case 3's
>   manifest-and-sha claim over `matrix-rows.oracle.json`. The case reads committed files only — no reference
>   checkout, no Markdown parser, no network — so it runs in `ci.yml`'s `tier1` step unchanged.
> - `dotnet test tests/Ghcp.HostTests/Ghcp.HostTests.csproj -c Release -- --treenode-filter "/*/*/MessagesResponsesParity*/*" --report-trx --report-trx-filename base-parity.trx --results-directory artifacts/0009/base`
>   exits 8 there (`@total = 0`); on the head it passes 9.
> - **The cell answers 400 there.** With only the head's `tests/Ghcp.CodecTests/Fixtures/WireSelection/messages.oracle.json`
>   copied onto the base tree (`git show <head>:<path> > <path>`, no source change),
>   `--treenode-filter "/*/*/MessagesTranslatedParity*/*"` has TRX `Counters/@failed = 7`, and the failed
>   `UnitTestResult` display names are exactly the 7 `/responses` rows at indices `4,5,8,9,10,11,19` of the oracle
>   (the assertion is `status == expectedStatus` with `.Because(row name)`, so the body is not printed); on the head
>   the same command has `@failed = 0` and the rows dispatch to `/responses`.
> - **The adapter table grows.** With only the head's `SourceRules.fs` expected table and `Plants.fs` plant applied to
>   the base tree, `dotnet fsi build.fsx gate --group guards --json artifacts/0009/base/gate-guards.json` writes
>   `checks[id=source-literal-guard].status = "FAIL"`. The judgement is `artifacts/source-literal-guard.json`, the
>   analyzer's own output — `Rules[{Id,Files,Matches,Allowed,Witness}]` and
>   `Findings[{Rule,Member,Path,Line,Message,Allowed}]` — **not** the gate JSON, whose `findings[]` write the
>   lower-case keys `rule`/`path`/`line`/`message` (`GuardRegistry.fs:126-131`, `HostTypes.fs:26-32`). On the base
>   tree `Rules[Id="adapter-count"].Matches = 2` and the rule holds exactly these two findings (order not pinned),
>   because `SourceRules.fs:346-350` yields one finding per missing expected pair and the head's table has two pairs
>   with no implementation:
>   `{Path:"src/Ghcp/Features/OpenAiResponsesProtocol", Message:"expected one IInboundConversationAdapter, found 0"}`
>   and
>   `{Path:"src/Ghcp/Features/CopilotResponsesWire", Message:"expected one IOutboundConversationWire, found 0"}`.
>   On the head the same artifact has `Matches = 0` with no `adapter-count` finding, and
>   `self-test --filter source-literal-guard.adapter-count` exits 0.

1. **Gate and CI.**
   - `dotnet fsi build.fsx gate --json` exits 0 and every check in its JSON has `status` `PASS` (`Gate.fs:117-121`);
     `guards` includes `source-literal-guard`, and `loc-guard`, `naming-guard`, `slice-deps-guard`,
     `platform-guard`, `deprecated-field-guard` and `evidence-guard` all pass. Hand-written files stay <= 1,000 lines
     and `.harness/loc-ratchet.txt` gains no path and no file grows past 800.
   - `artifacts/source-literal-guard.json` reports `Rules[Id="adapter-count"].Matches = 0`, no `Findings` entry whose
     `Rule` is `adapter-count`, `unbound` 0,
     `empty-scope` 0, generator diagnostics 0, and `test-timeout` findings only inside the frozen `a2763737` baseline
     with no entry added by this goal (every new test carries `[Timeout(10_000)]`). The expected-pair count is not an
     artifact field; the plant cases carry it.
   - Zero IL2xxx/IL3xxx warnings on `publish` and `test --aot`; no new NuGet package, so
     `HarnessBaselineTests.AddedPackagesAreAllowedAndDocumented` short-circuits and no `allowed-packages.json` exists
     for 0009.
   - `deprecated-field-guard` passes over the new `.out.responses.json` fixtures and the S6 upstream fixture.
   - Every job `ci.yml` defines on the final head is `conclusion` `success`: `guards`, `tier1` win-x64 and linux-x64
     (`gate --group build`, `scan-host`, `publish`, `dependency-guard --binaries`, `gate --group tests --no-publish`,
     the 0007a/0012/0009 capture steps, the two `self-test --filter` steps, `bench micro --job dry`, smoke), and
     `egress-deny`. `tier2` runs with `continue-on-error: true` and is not a pass condition. osx-arm64 joins the clause
     if that leg is back on `main` at merge time. The run is read with `gh run view <id> --json jobs,conclusion` and
     recorded; egress violations 0.
2. **R-SELFTEST cases at `pass`** (the literal list; every name is fully prefixed and exists in
   `self-test --list-expected`):
   - `source-literal-guard.clean` and `source-literal-guard.adapter-count` — the plant now builds six adapters plus one
     duplicate, so removing either Responses adapter from the plant, or its row from the expected table, turns one of
     these red;
   - `adapter-count.second-adapter` — the duplicate still yields exactly one finding at
     `src/Ghcp/Features/CopilotChatWire`;
   - `trx-counts.provenance` and `trx-counts.incomplete` — the cases R-COUNTS consumes;
   - `cli.zero-match-filter` — the zero-match exit-1 rule R-SELFTEST consumes.
   The list is exactly these six: no new self-test case is added (every candidate plant belongs to 0002f/0002g or
   duplicates an existing one), and no 0007a case is renamed.
3. **Filtered counts (R-COUNTS; every suite CodecTests unless marked)** — the table `parse-mapping-tables.ts` parses:

   | Class | Project | Threshold | Composition |
   |---|---|---|---|
   | `MessagesToResponsesRequest` | `Ghcp.CodecTests` | 50 | the 24 parsed rows (11 exact, 10 policy, 3 unsupported) of scope C plus the 26 declared extras, one case per row or extra; the extras include `tool-addition-definition` (U4), `ignored-fields-counted` (which now also covers the typed IR drops, with repeated fields counting per occurrence), `empty-string-content` and `assistant-content-output-text` (pins assistant content blocks as `output_text`) |
   | `MessagesToResponsesResponse` | `Ghcp.CodecTests` | 21 | reasoning carrier, reasoning without summary, empty summary text drops the block, function call, array arguments, invalid arguments, empty arguments, text+refusal combine, text only, compaction, `completed`->`end_turn`, `completed` with a function call->`tool_use`, `incomplete`+`max_output_tokens`->`max_tokens`, `incomplete`+`content_filter`->`end_turn`, `incomplete` other->no stop reason, cache read/write split, usage absent, usage null, usage with null counts, output-text fallback, function call without an id |
   | `MessagesToResponsesStream` | `Ghcp.CodecTests` | 33 | message start, item added with arguments, item added without arguments, argument delta, arguments done with a delta, arguments done without a delta, an empty argument delta before `.done` (the reference returns early on a falsy delta), text delta, text done only, summary delta, summary done only, multi-part summary, reasoning signature, reasoning without summary, compaction, function-call close, `completed` closes all blocks, `incomplete`, `failed` closes nothing, `error` closes nothing, EOF, duplicate terminal, ping, empty data skipped, malformed JSON, a trailing-comma frame, a trailing-garbage frame after the read fields, a JSON `null` frame, a terminal frame with no envelope, a non-numeric `usage.input_tokens`, `usage:null` on created and completed, null token counts, reopen of a completed block |
   | `MessagesToResponsesGuard` | `Ghcp.CodecTests` | 11 | structural 20 / 21, a run across deltas, string 256 / 257, escaped quote reset, backslash reset, quote toggles context, CR/LF/TAB, other whitespace vs non-whitespace, trip closes blocks and nothing follows |
   | `ResponsesCarrier` | `Ghcp.CodecTests` | 9 | reasoning round trip, compaction round trip, last-`@` reasoning split, first-`@` compaction split, non-carrier signature, empty encrypted content, compaction missing a side, redacted replay without an id, `Thinking...` round trip |
   | `ResponsesStructuredOutput` | `Ghcp.CodecTests` | 5 | json_schema mapping, name default, description+strict carried, strict absent, Chat fallback 400 |
   | `ResponsesUsage` | `Ghcp.CodecTests` | 5 | provisional start, terminal usage, cache read presence, cache write truthiness, reasoning tokens ignored |
   | `MessagesToResponsesMatrixCoverage` | `Ghcp.CodecTests` | 3 | exact table, policy table, unsupported list — each with its fixture-to-row bijection |
   | `MessagesToResponsesProvenance` | `Ghcp.CodecTests` | 3 | fixture manifest, probes manifest, `matrix-rows.oracle.json` claimed by `parse-mapping-tables.manifest.json` with a matching sha256 and `ghcProxyCommit = ee0b3d5…`, `ghcProxyClean = true` — committed files only, so it runs in CI; the fresh parse stays a probe run, not a TUnit case |
   | `MessagesToResponsesThresholds` | `Ghcp.CodecTests` | 1 | committed thresholds equal the parsed contract |
   | `MessagesToResponsesMutationPlan` | `Ghcp.CodecTests` | 1 | every mutation row has an id and `caught` |
   | `MessagesToResponsesBench` | `Ghcp.CodecTests` | 2 | S6 fixture integrity; S6 runs the translated Responses cell |
   | `MessagesResponsesParity` | `Ghcp.HostTests` | 10 | selection dispatch (the S6 request and its captured body against `upstream.responses.json`, plus `X-Initiator` in both directions), non-stream 200, stream event list, `stop_sequences` 400, `service_tier` 400, built-in tool 400, inline `tool_addition` definition 400 (U4), format routing, guard error frame at route level (the guard actually trips and the block closes first), same-wire overload fallback for a translated Responses source (a real 529 onto a `/responses` target, and a Chat-only target that is refused) |

   **AOT parity.** The CodecTests `@total` and `@passed` from the JIT TRX equal those from the TRX the AOT executable
   writes under `test --aot`, on every tier-1 RID the matrix runs. Every suite above is CodecTests except
   `MessagesResponsesParity`; the Codec total is 144.
4. **Behavior checks behind the counts.**
   - Every request row or extra of scope C produces its `out.responses.json` (canonical equality after
     `BuildTranslated`'s ops), its `error.json` (status, dialect, `type:"translation_error"`, `code`, no `param`), or
     its `effects.json` with the counted lossy effect; the `NotApplicable` rows are proved by the validator fixture,
     not by the encoder.
   - The response and stream rows produce the oracle's event list element for element: Anthropic event names in order,
     block indices, non-monotonic block stops, provisional `message_start`, terminal `message_delta` with the mapped
     usage, `signature_delta` payloads byte-equal to `encodeReasoning`/`encodeCompaction`, `ping` frames where the
     upstream sent one, and exactly one `error` frame carrying the pinned text for each failure case.
   - The carrier suite asserts both directions byte-equal for encrypted content containing `@`, a `cm1#` prefix inside
     the content, an empty encrypted side and an id-only signature; it asserts the reference's split asymmetry
     (reasoning last `@`, compaction first `@`), the redacted-without-id replay, and that a `Reasoning`/`Compaction`
     carrier with an empty id is never replayed.
   - The guard suite asserts the exact trip boundary (20/21, 256/257), the cross-delta carry, the exact error frame
     text and shape, and that no frame follows the error.
   - `MessagesResponsesParityTests` asserts the upstream path is `/responses`, the captured body equals
     `upstream.responses.json`, `X-Initiator` follows 0008's rule, the client sees the Anthropic envelope for each
     `400`, and the overload fallback stays on `CopilotResponses`.
   - `MessagesToResponsesProvenanceTests` walks the fixture tree and asserts every file is claimed by exactly one
     manifest entry with a matching sha256, that each probe manifest lists its inputs and outputs, and that
     `check-generators.ts` shows the declared import closure of each probe (ghc-proxy `src/` for generators,
     mdast/GFM inputs for parsers).
5. **Test quality (binding).** One mutation id per right-hand-column entry below, each `caught`.

   | Area | Proof tests (inputs) | Mutation each must catch |
   |---|---|---|
   | Mapping cell (C) | the 47 request cases; `function_call.status`; `phase` present before the plan and absent after; `ignored-fields-counted` | `status:"completed"` omitted from the encoded `function_call` (`CopilotResponsesRequestEncoder`); the encoder strips `phase` itself instead of leaving it to op 8 |
   | Unsupported row (C) | the `stop_sequences` row (U1) | the `StopSequences` rejection removed from the encoder |
   | Carrier round trip (A) | the 9 `ResponsesCarrier` cases | `ConversationOpaqueCarrierCodec.Decode` splits reasoning at the first `@` |
   | Structured routing (F) | the 5 `ResponsesStructuredOutput` cases | `text.format.description` dropped by the encoder |
   | Whitespace guard (E) | the 11 `MessagesToResponsesGuard` cases | `MaxStructuralWhitespace` 20 -> 21 |
   | Usage mapping (G) | the 5 `ResponsesUsage` cases | `cached_tokens` no longer subtracted from `input_tokens` |
   | Stream terminal (D) | the `MessagesToResponsesStream` `failed` and EOF cases | the EOF `StreamFailed` removed from the decoder |
   | Adapter count (B) | `source-literal-guard.clean`; the plant | the `CopilotResponsesWire` pair removed from `SourceRules.expected` |

   **How the table is judged.** `probes/parse-mutation-plan.ts` parses this table and the evidence mutation table with
   mdast + GFM and writes `probes/mutation-plan.json` as `[{area, entry, id, result}]`.
   `MessagesToResponsesMutationPlanTests` (STJ, `EvidenceRoot`) asserts every entry has an id and every `result` is
   `caught`; `not run` is allowed only with a stated reason and fails above 10% of the table. There are **9 mutation
   ids across the 8 rows**, and every mutated path is under `src/`, `tests/` or `.harness/` — never `docs/evidence/`.
6. **Evidence (0002c/0002e layout).** `docs/evidence/0009-messages-responses-translation.md` plus its directory;
   `evidence-guard` passes over it.
   - Mutations, one id per test-quality mutation: `<id>.json` (`{schema:2, commit, command, mutation:{path,line,old,new},
     restored:{path,line}}`) and `<id>.{red,green}.{trx,json}` logs; recorded only on committed SHAs that are ancestors
     of `HEAD` (`git merge-base --is-ancestor`, exit code only), one mutation per run, the mutated line restored before
     the green run. The `Mutation` cell carries the exact `<path>:<line>` code span; the `Test` cell is the TRX class and
     display name, or `harness:<case>` for a self-test case. Mutate the copy production executes
     (`CopilotResponsesRequestEncoder`, `CopilotResponsesSseDecoder`, `ConversationOpaqueCarrierCodec`,
     `ResponsesFunctionCallGuard`, `SourceRules.fs`).
   - Judging artifacts: `gate.json`, `selftest.json`, `count-thresholds.json`, the
     `filtered-counts-*` contents under `artifacts/counts/0009/<project>/<rid>/`, `artifacts/smoke.json`,
     `mutations/`, and `probes/` with its manifests and extracted JSON. The five base-red commands of the behavior
     must-fail clause are kept under `artifacts/0009/base/` and cited from the evidence file.
   - Design edits of this PR are committed before the evidence-only commits; no pass condition in this goal is
     satisfied by a docs-only commit (the design edits are documentation and are not cited as proof of anything the
     commands above do not already prove).
   - **Merge.** Squash title `feat: Goal 0009 Messages and Responses translation through the IR (#N)`; `Done` becomes the
     first word of `Status:` and of the `docs/design.md` goal-table cell for 0009;
     `0009-messages-responses-translation` is appended to `.harness/evidence-frozen.txt`.
7. **Constraints that must hold.** No behavior change on the native Messages, Chat, or Responses passthrough tiers:
   every 0005/0006/0007a/0008/0012 suite and every existing smoke case stays green except the pins enumerated in
   section H. 0007a's Chat-translated bytes, the Chat stream error text and the usage encoder stay byte-identical. No
   second Copilot-Responses shaping path (the encoder emits the translator shape; `BuildTranslated` emits ops 8-11 only).
   No new slice, no new guard, no new package.
8. **Failure control.**
   - Stop and report before code if the reference checkout cannot be pinned clean at `ee0b3d5`; if bun cannot run the
     probes and `oracle-regen --check` on this host (0007a's `regenerate.json` must be rewritten, section H); if a row
     of scope C cannot be reproduced from the oracle without changing 0007a's or 0008's product code beyond what
     sections A, B and H list; or if `BuildTranslated` needs an op outside 8-11 to match the oracle.
   - If the oracle disagrees with the row tables, the oracle wins and the row text is corrected in the same PR. Never
     loosen an assertion to fit.
   - macOS leg: the pass conditions name the tier-1 RIDs the matrix runs. A restore after merge is Goal 0024's concern,
     not a failure of this goal.
   - Rows are never thinned to fit the window. If the goal overruns, stop and report what is done and what is left.
9. **Size.** 22 h for one agent run; the components sum exactly:

   | Work | Hours |
   |---|---|
   | A: carriers, `DocumentPart` source fields, `SignatureDelta`, decoder retention, carrier codec, shared flattening type, union fixture + stream-union test | 3.25 |
   | B: `OpenAiResponsesAdapter`, `adapter-count` table and plant, canonical-ir section 2 | 0.75 |
   | C: request encoder in full (field set, message items, system/document/server-tool rows, tool_choice, user_id, U1-U4) + `BuildTranslated` + effects | 4.0 |
   | D: non-stream decoder + SSE decoder + the three encoder additions | 3.5 |
   | E: guard and the stream error semantics | 0.75 |
   | F: selection flip, runner branches, `GenerationOutput` member, same-wire fallback pin | 0.75 |
   | H: 0007a pins, provenance regeneration, smoke rework | 2.0 |
   | I: oracle generator driving the strategy, ~290 fixtures, manifests, S6 | 2.75 |
   | Suites: 144 Codec cases and 10 Host cases | 1.5 |
   | J: probes and the four evidence tests | 1.0 |
   | Mutations: 9 ids with logs | 0.75 |
   | Design edits, `ci.yml` step, smoke cases, evidence assembly, green gate, AOT | 1.0 |
   | **Total** | **22.0** |

   **Split decision (N6, decided 2026-12-25: operator waiver of the 12 h rule).** Two seams were costed against this
   table before a boundary was invented, and neither is clean, so the owner granted a waiver of the 12 h size rule for
   this goal as a single PR. The waiver is scoped to this goal, dated 2026-12-25, and reads: *the adapter cannot be
   split without shipping dead code or add-then-delete pins (seam 1 costs 4.0 h + 18.0 h and leaves an unexercised
   scaffold with no behavioral must-fail; seam 2 costs 14.0 h + 9.0 h and needs a throwaway `stream:true` pending 400
   plus a `RequestFacts.Stream` member and its fixtures that the second PR deletes), so 0009 ships as one 22.0 h PR.*
   The goal name, its goal-table cell and the parity rows stay unchanged. The two costings:
   - *Messages side + adapter scaffold first* (the owner's framing: scope A, the three `AnthropicMessagesStreamEncoder`
     and response-encoder additions, and `OpenAiResponsesAdapter`): 4.0 h of the 22.0, leaving 18.0 h. It has **no
     behavioral must-fail**: `SignatureDelta` is emitted only by the Responses SSE decoder,
     `ConversationOpaqueCarrierCodec` is read only by the Responses cells, and `ConversationFlattening` keeps the Chat
     tier's bytes identical, so every new line is dead until the second PR. That is the cut the "Done = end to end"
     rule forbids, and no TUnit case can observe it.
   - *Request cell first, flip included* (scope A + B + C + F, the request fixtures and the selection-oracle re-record):
     14.0 h / 9.0 h. The first PR still misses the ~12 h bar by 2 h, and it needs a state this goal does not have: once
     `WireSelector` flips, `stream:true` requests reach the translated cell as well, so the first PR must return a
     pending 400 for exactly those. `RequestFacts` carries no `Stream` member (`RequestFacts.cs:9-45`) and
     `WireSelector.Select` reads only `(clientProtocol, facts, profile)`, so that state costs a new fact plus the
     Messages scanner writing it, a delta id, two `ErrorDialect` fixtures and one smoke case — all deleted by the
     second PR, which then rewrites the same smoke rows, the same selection-oracle rows and the same parity branch. Two
     review rounds on one pin is the second thing the owner's instruction rules out.
   So the split is not clean at the adapter boundary: no cut reaches ~12 h without either shipping dead code or
   adding-then-deleting a client-visible state. Per the waiver above the scope stays as written and this stays a single
   22 h PR.

## Out of scope

- **Responses <-> Chat** and the round-trip property (0010), including `OpenAiResponsesProtocol`'s IR decoder/encoder,
  the Responses emulator (0015) and `POST /responses` client translation.
- Benchmark work: `bench macro`/`compare`/`report`, new thresholds, and the S6 row leaving `pre-parity` (0022).
- 0002f/0002g: guard waivers, parser migrations, analyzer-host work, any `--goal` parameter, and the evidence-clause
  receipt.
- 0007c's vocabulary matrix, issue-path and boundary work; 0007d's count_tokens, tokenizer and Chat SSE field rule.
- 0007b's corpus and `corpus-guard`.
- Every ghc-proxy config key this cell does not carry (0011 owns configurable policies): `acceptToolReference`
  (present but hard-coded false), `responsesApiAutoContextManagement`, compaction slicing, context-management
  injection, configured parameter filters, `modelRewrites`, `modelReasoningEfforts` and D5 on other scopes.
- Any change to the native Messages sanitizers, the Responses passthrough patch list, `SseFieldRule`, the `Spec`
  branch of `SseFrameReader`, the error dialects, or a client-facing SSE encoder outside the three additions of
  scope D.

## Design-doc edits this goal makes (same PR)

- **canonical-ir.md, section 2.** The count sentence becomes "0009 completes 3 + 3 entry points (inbound Chat, Messages,
  Responses; outbound Chat, Messages, Responses); the Responses IR decoder/encoder land in 0010", and the adapter table
  lists all six.
- **canonical-ir.md, section 3.** Line-level corrections to match the chosen shape: the union-member sentence (`:107`)
  lists the Responses-only members this goal adds and drops the promise of a separate compaction part; the
  `ConversationPart` row (`:121`) reads `Reasoning{SummaryText?, Carrier?}` with **no** `Compaction{OpaqueCarrier}`
  member; the stream-event list (`:146`) carries `SignatureDelta{Index, Signature}` instead of
  `ReasoningCarrier{Index, OpaqueCarrier}`; the guard paragraph (`:152`) names `ResponsesFunctionCallGuard` instead of
  the planned `ToolArgumentsWhitespaceGuard`; and the **OpaqueCarrier** paragraph (`:155-157`) becomes
  `ConversationOpaqueCarrier{Signature, Kind, EncryptedContent?, ItemId?}` with the two literal encodings
  (`<enc>@<id>` reasoning, last-`@` decode; `cm1#<enc>@<id>` compaction, first-`@` decode; redacted `data` with no id)
  and **no** versioned prefix sentence.
- **canonical-ir.md, section 4.** Rule 2: the `messages-responses-pending` instruction is replaced by the translated
  Responses cell, naming U1-U4, the `NotApplicable` rows and the `top_k` forward. Rule 3 gains the Responses
  `text.format` mapping and states that `description`/`strict` are an `Exact` carrier there.
- **canonical-ir.md, section 5.** `CopilotResponsesWire` gains its translated-tier paragraph: the field set, the fact
  that `BuildTranslated` emits only ops 8-11 (no second shaping), and the carrier table.
- **canonical-ir.md, section 6.** The translated Responses stream is `SseFrameReader(FetchEventStream)` ->
  `CopilotResponsesSseDecoder` -> `ConversationStreamEvent` (now with `SignatureDelta`) -> the Anthropic stream encoder;
  the guard thresholds (20 / 256), the `ping` forward and the error frame are named.
- **canonical-ir.md, section 7.** The new fixture roots and suites, with the rule that matrix rows come from the
  reference doc's two tables plus its Unsupported list (parsed, never typed) and that each row has exactly one fixture.
- **parity-matrix.md.** The route row for `POST /v1/messages` names 0009 for the Responses cell; the
  `messages-responses-pending` delta row is deleted and its status-table row (`:46`) becomes the translated behavior;
  new rows: `messages-responses-stream-json-error` (our fixed error text instead of the engine's parser text),
  `messages-responses-stream-shape-error` (our fixed shape text; the reference throws or forwards a null count) and
  `messages-responses-carrier` (the `signature` encoding, byte-equal to the reference); `messages-sse-multiline` is
  noted as applying to this cell too.
- **slice-map.md.** The `GenerativePipeline` row records the translated Responses branch; **no** slice-dependency entry
  is added, because the flattening moves to `Kernel/Conversation` and the wire imports `Kernel` only.
- **performance.md.** The S6 row becomes a landed `stage:"pre-parity"` scenario with its fixture list, and `:191-195`'s
  "models advertising `/responses` return the pending 400" sentence becomes the translated-cell behavior; no micro
  benchmark and no threshold is added.
- **design.md.** The 0009 goal-table cell is **not** edited by the activation commit: it stays `Provisional` so the
  lifecycle check sees a non-`Done` file and a non-`Done` cell. The implementation PR sets it to `Done` at merge,
  together with `Status:`.

## Change log

- **r1 (2026-12-24, contract lane).** First activation of the Provisional stub: scope A-J, the mapping tables, R-COUNTS,
  R-SELFTEST, the must-fail commands, the mutation table and the 12 h size estimate. Decisions taken where the stub, the
  design docs or the reference disagreed: carrier shape (one optional `Carrier` on `ReasoningPart`), the compaction
  split asymmetry (first `@`, reproduced from the code), the shaping placement (0008's plan runs after the encoder),
  the additive stream error arm (`TranslationFailure` written verbatim), harness edits as data rows only, and counts as
  contract literals arbitrated by the mapping-table parser.
- **r2 (2026-12-25, contract lane).** Fixes after the r1 review, one line per finding:
  1. **P1-1 adapter count -> 3 + 3.** `OpenAiResponsesAdapter` joins `OpenAiResponsesProtocol` as a 15-line same-protocol
     entry point mirroring `OpenAiChatAdapter` (the `/responses` routes are its callers), `SourceRules.expected` and the
     plant grow to six plus the duplicate, the r1 failure-control bullet that allowed a caller-less adapter is deleted,
     and canonical-ir section 2 carries the new sentence. The r1 rationale ("no caller before 0010") was wrong: the
     caller exists, and the IR *decoder* — not the entry point — is what 0010 adds.
  2. **P1-2 0007a provenance.** Section H now names every artifact the flip changes (the selection oracle and its
     manifest sha, the 0007a selection probe, the four `ErrorDialect` pending fixtures and the Host provenance test
     that hard-codes them, the parity test's `/responses` stub and id assertions, the two smoke cases and 0007a's
     `smoke-expected.json`, the two delta-id allowlists and the two dead switch arms) and says how each is handled
     without breaking frozen evidence: supersession by re-recording the probe's outputs, deletion only of the four
     pending fixtures, `regenerate.json` rewritten in the implementation PR, and no 0007a evidence file deleted or
     renamed.
  3. **P1-3 the 0008 plan cannot be run over encoder output.** `BuildTranslated(...)` replaces the r1 mechanism: it
     emits ops 8-11 only, with facts from the encoder, and the encoder owns the model, the effort clamp and the
     translator shape. The three r1-defeating facts (`top_k` rejection, op 5's orphan filter, ops 0/1/4/6) are stated.
  4. **P1-4 stream rows against the reference.** `failed` and `error` close nothing and carry pinned default texts;
     the never-opened-lane rows are removed as unreachable; the reopen throw is pinned as one `StreamFailed` with
     `Cannot reopen a completed tool call block.`; `ping` is forwarded and empty `data` skipped; malformed JSON gets a
     pinned replacement text and its own parity delta; every failure is `TranslationFailure` except the deadline's
     `Timeout`; the generator drives the strategy's stream path. Stream suite 20 -> 24.
  5. **P1-5 `system` role is reachable.** r1's r1.4 note is deleted, system messages map to `message{role:"system"}`
     (`:111-143`), and `system-message` is a declared extra.
  6. **P1-6 the Unsupported section is a list.** The probe parses two tables plus the `list` node; the coverage suite
     keeps three cases and the row count stays 24 (11/10/3).
  7. **P1-7 unrecordable mutation ids.** The `Harness clauses` row is dropped (its targets live under
     `docs/evidence/`), the threshold-tampering claim becomes `MessagesToResponsesThresholdsTests` equality, and the
     table is 9 ids across 8 rows, all under `src/`, `tests/` or `.harness/`.
  8. **P1-8 documents and server tools.** `DocumentPart` gains `Url`/`FileId`/`Data`/`MediaType`, document and
     server-tool rows become declared extras with outcomes, and the Chat flatten keeps its bytes through
     `ConversationFlattening`.
  9. **P2-1** gate status is `PASS`. **P2-2** the adapter expectation is `Rules[Id="adapter-count"].Matches = 0` (no
     artifact field holds an expected-pair count; the plant cases carry it). **P2-3** the must-fail asserts `@failed = 7` and the row indices
     `4,5,8,9,10,11,19`. **P2-4** the stream codec inventory is two decoders and one encoder. **P2-5** the Messages
     encoder writes `SignatureDelta`, and `ir-union-members.json` plus `AnthropicToChatStreamUnionTests` are 0007a pin
     changes. **P2-6** `message_start` always writes `cache_read_input_tokens`. **P2-7** the flatteners move to
     `Kernel/Conversation`, dropping the slice-dependency edit. **P2-8** `invalid_tool_schema` is `NotApplicable`.
     **P2-9** the `apply_patch` proof is the `type:"custom"`-as-function-tool validator rule.
  10. **P2-10** redacted carriers replay without an id. **P2-11** the canonical-ir section-3 line corrections and the
     performance.md edits are listed. **P2-12** tool_choice, user_id, metadata, image-in-tool-result,
     parallel_tool_calls/include and the document/server-tool rows are named extras (request 26 -> 46).
     **P2-13** recosted to 22 h with the component table and the split analysis above.
  11. **P3.** The `acceptToolReference` row reflects the key ghcp owns but pins `false`; `thinking: enabled` reads
     `medium` until 0011; the empty-summary drop is pinned; R-SELFTEST uses per-name filters and no
     `selftest-expected.json`; the generator-closure rule follows 0007c's split; must-fail 1 asserts exit 8 only;
     the same-wire overload fallback is a Host case; `HarnessBaselineTests` short-circuits because no package is added.
  12. **Lessons from 0007c/0007d.** Both fixture roots join `crossSliceFixtures`; no mutation row targets
     `docs/evidence/`; every self-test name is fully prefixed; no pass condition is satisfied by a docs-only commit.
- **r3 (2026-12-24, contract lane).** Fixes after review r2, one line per finding. N6 is not applied: the owner chose a
  split, and costing the two seams against the size table showed neither is clean, so the numbers went back to the
  owner and the decision is open (section 9).
  1. **N1 adapter must-fail.** The case now reads `artifacts/source-literal-guard.json`, the file `SourceLiteralGuard`
     writes, instead of the gate JSON's lower-case `findings[]` keys: on the base tree
     `Rules[Id="adapter-count"].Matches = 2` and the rule carries exactly the two `{Path, Message}` pairs
     `SourceRules.fs:346-350` emits for the two unimplemented expected pairs, quoted character for character; the head
     is `Matches = 0`. The old text was wrong in both count and key case.
  2. **N2 provenance case 3.** "`matrix-rows.oracle.json` equals a fresh parse" cannot run in CI (no ghc-proxy
     checkout, no Markdown parser in the test projects). Case 3 is the manifest claim now: matching sha256 plus
     `ghcProxyCommit`/`ghcProxyClean`, judged by a TRX on `MessagesToResponsesProvenance` (exit 8 on the base,
     `@passed = 3` on the head); the fresh parse stays a probe run.
  3. **N3 Host provenance test.** The test is not repointed at 0009's Host fixtures: its claims come from
     `TranslationOracleFiles.ManifestFiles`, which reads only 0007a manifests and rejects any other `ghcProxyCommit`.
     It asserts the four pending paths are absent from the tree and from every 0007a manifest, and 0009's own
     `MessagesToResponsesProvenanceTests` claims `Fixtures/MessagesResponses/` against 0009's manifest.
  4. **N4 ignored-field accounting.** Scope C gains the `lossy_field_ignored:<path>` clause (extensions except
     `metadata.*`, `Metadata.ContextManagement`, `DocumentPart.Title`, `Reasoning.BudgetTokens`), the extra
     `ignored-fields-counted` with its `effects.json`, and the counts move 46 -> 47, Codec total 130 -> 131,
     `MessagesToResponses*` 111 -> 112.
  5. **N5 `thinking: enabled` is `high`.** The route always passes `reasoningEffortResolver`
     (`strategy-registry.ts:147-150`) and `DEFAULT_REASONING_EFFORT` is `'high'` (`config-store.ts:63-65`,
     `config.ts:85`), so the translator's `?? 'medium'` is dead on the route; the row says the doc text is stale
     against the code and pins `high`, and the oracle producer must pass the same resolver or it pins `medium`.
  6. **N9 wire class name.** `CopilotResponsesAdapter.cs` replaces `CopilotResponsesWire.cs`, with the CS0118 reason
     stated; the mutation row keeps the slice name.
  7. **N10 encoder clamp.** `Encode(ConversationRequest, ModelProfile)`; the clamp is
     `CopilotResponsesPatchPlan.ClampEffort`, widened to `internal static`, so there is no second clamp.
  8. **N11 `KeepAlive` pin.** The union row's `[]`/`WrittenCount == 0` becomes `["ping"]`
     (`AnthropicToChatStreamUnionTests.cs:30,47-51`), listed in section H with the `SignatureDelta` member.
  9. **N12 `BuildTranslated` facts.** `HasAgentInitiator`, `Vision` and the `SubagentMarkerPayload` marker are named;
     presence means *key present* (the encoder writes `temperature: null`/`top_p: null`, the reference deletes on
     `key in payload`), and op 9's strip is pinned as `responses.parameter_filter:2`.
  10. **N13 initiator.** Section H's parity branch pins `user`, not `agent`: the oracle inputs are a single user
     message, so `hasAgentInitiator` is false and `ResolveInitiator` returns `user`.
  11. **N14 contradictions.** The 0007a and 0007c/0007d prerequisite bullets point at section H instead of counting
     artifacts, and `selftest-expected.json` is gone from the judging artifacts.
  12. **N15 smoke and the mock.** `/responses` scenario selection by model (`MockEndpointMap.Responses.cs:57-62`), the
     S6 `response` entry in `scenarios.json`, and the `artifacts/smoke.json` early return join scope I.
  13. **N16 `tool-choice-tool-without-name`.** `NotApplicable` with a validator fixture; the count is unchanged.
  14. **N17 delta registration.** `messages-responses-stream-json-error` and `messages-responses-stream-shape-error`
     join `DeltaIds.All` and `FixtureJson.AllowedTranslationDeltas` in scope J, and the parity matrix carries both.
