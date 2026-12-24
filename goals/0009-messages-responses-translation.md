# 0009 - Messages <-> Responses through the IR: carriers, structured output, stream guards

Status: Ready (2026-12-24, contract lane).

**Prerequisites, stated as they are today.**

- **0007a merged** (PR #21, `2846d556`): `Kernel/Conversation` (all IR types except the Responses-only members this
  goal adds), `AnthropicMessagesProtocol` decoder/encoders, `CopilotChatWire`, `CopilotMessagesWire`,
  `WireSelection.WireSelector`, `Kernel/JsJson`, `Kernel/Sse`, `source-literal-guard`, `trx-counts`, `self-test`,
  `evidence-guard` and the CI steps this goal extends.
- **0008 merged** (PR #20, `a82f62aa`): `CopilotResponsesWire` (`CopilotResponsesPatchPlan`,
  `ResponsesStreamIdentityPatch`, `ResponsesTerminalObserver`, `ResponsesFrameScanner`),
  `OpenAiResponsesProtocol` (validator and facts scanner), the `/responses` routes, the mock `/responses` endpoint and
  the `responses_tool_normalize` producer (the scoped 13-annotation strip).
- **0007c is Ready in contract at `2f4eb468` and 0007d Ready in contract at `0c4aca4f`; neither is merged.** This goal
  depends on **neither**. It serializes upstream tool arguments with 0007a's `Kernel/JsJson` (`JsJsonWriter`,
  `JsNumberText`), not 0007c's legacy-site migration; it adds no count-mode validator, no tokenizer, no
  `RewriteVocabularyMatrix` case and no Chat SSE field rule. It edits none of their goals, evidence trees, suites,
  thresholds or allowlist entries.
- Base is `main` `5bba917d` ("chore: add corpus capture workflow (#26)"); 0002e (`0065cfdc`), 0012 (`28eb2963`) and
  `c126f7fd` (macOS CI paused, PR #25) are merged. Worktree `Q:/repos/ghcp-wt/g0009`, branch
  `feat/0009-messages-responses-translation`, branched from `main`; no stacking.

This file replaces the Provisional stub of 2026-12-19. The provisional contract's six bullets are kept as outcomes but
restated as commands, counts and fixtures; the goal is self-contained and cites the pinned reference by file:line. The
decisions this activation had to take where the stub, the design docs or the reference disagreed are listed in the
change log. There are no open operator questions.

## Why

`WireSelector` answers the pending 400 for every Messages request whose exact or dash/dot-normalized model advertises
`/responses` and cannot use native Messages (`WireSelector.cs:44-51`, message at `:13-14`, delta
`messages-responses-pending`, parity-matrix.md:46 and :197). That is ghc-proxy's second execution strategy
(`docs/messages-routing-and-translation.md:17-30` at pinned `ee0b3d5`): Messages requests for GPT-class models reach
Copilot `/responses` through the Anthropic <-> Responses translators. Today those models are unreachable from any
Messages client, and structured output carrying `description` or `strict` has nowhere to go.

Closing this cell makes the generative matrix 5 of 6 IR adapters (the sixth is 0010's Responses client) and completes
the streaming story: the Responses SSE stream is the only upstream stream whose Anthropic projection carries a
stateful content-block machine, replay carriers and a protocol-level whitespace guard
(`responses-stream-translator.ts:33-606`, `function-call-stream-guard.ts:1-90`).

## Starting point (`main` `5bba917d`, verified)

- **Selection.** `WireSelector.Select` returns `(Translated, CopilotResponses)` **and** a 400
  `ResponsesPendingMessage` for a non-family model advertising `/responses` (`:46-51`). `MessagesTranslatedParityTests`
  reads `Fixtures/WireSelection/messages.oracle.json` (24 rows): 7 rows carry `ghcProxyPath:"/responses"` plus delta
  `messages-responses-pending` and expect 400 (`SelectionDispatchesOnTheExpectedWireOrRejectsBeforeDispatch`, and
  `AssertSelectionAsync` patches the delta's `oracleBody` into `expectedStatus` at `:52-63`). The suite threshold is 16
  (0007a `count-thresholds.json`), so it is a lower bound that this goal raises.
- **Pending text.** `tests/Ghcp.HostTests/Fixtures/ErrorDialect/messages-responses-pending.{request,upstream,oracle,expected}.json`
  pins the 400 body; `PendingTextFixtureTests` pins the older `until the Chat and Responses paths exist` leaf.
  `DeltaIds.cs:17-21,27-31,38-40` and `FixtureJson.cs:17` allowlist the delta id.
- **Runner.** `GenerationOutput` has two members (`GenerativePipelineRunner.cs:551-555`); the translated Messages branch
  hard-codes `CopilotChatEncodedRequest` / `CopilotChatAdapter.Encode` (`:369-396`) and the Response path branches on
  `GenerationOutput.TranslatedMessages` (`Streams.cs:30,129`, `WriteTranslatedMessagesStreamAsync` at `:178`).
- **Responses wire (0008).** `CopilotResponsesWire` has the patch plan, frame patches, identity patch and terminal
  observer, but **no IR request encoder and no response/SSE decoder**: a grep for `IOutboundConversationWire` in
  `src/Ghcp/Features/CopilotResponsesWire` returns nothing, and `SourceRules.fs:343-345` expects exactly four adapter
  pairs. `CopilotResponsesPatchPlan.Build(...)` is called only from the passthrough branch
  (`GenerativePipelineRunner.cs:416`).
- **Messages protocol (0007a).** `AnthropicMessagesRequestDecoder.Parts.cs:133-142` reads `signature` and
  `redacted_thinking.data` and **discards both** ("The reasoning-history effect accounts for the complete omitted
  block"), producing `ReasoningPart(summary)` at `:163`. `AnthropicMessagesResponseEncoder.cs:41-43` writes a
  `thinking` block with no `signature`. `AnthropicMessagesStreamEncoder.WriteError` (`:132-142`) writes
  `api_error` with the timeout text or `An unexpected error occurred during streaming.` — the Chat path's pinned
  mapping; the event kinds have no signature event (`ConversationStreamEventKind`, 12 members).
- **Usage.** `AnthropicMessagesResponseFields.WriteUsage` (`:45-72`) already emits `cache_read_input_tokens`
  (presence-tracked) and `cache_creation_input_tokens` (only when non-null), so the Responses work is decode-side.
- **Unsupported-feature plumbing.** `ConversationUnsupportedFeature` has `OutputFormat`, `ServiceTier`, `BuiltinTool`,
  `InlineToolDefinition`; `AnthropicMessagesAdapter.MapTranslationFailure` produces Chat-specific text
  ("cannot be translated to Chat Completions") and `SemanticFieldList` reasons cite the Chat adapter. Stop sequences
  are *forwarded* on the Chat path (`CopilotChatRequestEncoder.cs:53`).
- **Bench and smoke.** `bench/scenarios/scenarios.json` has S1-S5 and S7; S6 is described in performance.md:182 but its
  directory does not exist. `smoke` pins S5's upstream body and ordered client SSE (performance.md:191-195).
- **CI.** Jobs today: `guards`, `tier1` (win-x64, linux-x64; osx-arm64 leg commented out by `c126f7fd`), `egress-deny`,
  `tier2` (`continue-on-error: true`). Two `trx-counts --capture` steps exist (`ci.yml:167-174`, `artifacts/counts` and
  `artifacts/counts/0012`).

## Reference map (pinned `ee0b3d5`, `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f`)

Read-only checkout at `Q:/repos/ghc-proxy`; `git status --porcelain` empty when read (2026-12-24). If the checkout has
moved, every generator runs against a detached worktree at this commit. Re-pinning is an operator decision (stop and
report).

- `docs/messages-routing-and-translation.md`: routing order `:17-30`; Responses path `:67-80`; exact table `:82-96`;
  policy table `:98-111`; unsupported table `:113-128` (and the `top_k` note at `:128`); output/signatures/usage
  `:154-172`; streaming guarantees `:251-262`.
- `src/translator/responses/anthropic-to-responses.ts`: request assert `:425-447`; payload assembly `:79-102`; message
  dispatch `:105-114`; system `:116-143`; user `:145-179`; assistant `:181-246` (carriers `:220-236`); instructions
  `:248-259`; tools `:261-300`; tool choice `:302-318`; reasoning `:320-338,371-423`; text format `:340-360`; user id
  `:42-43,449-463`.
- `src/translator/responses/response-items.ts`: `THINKING_TEXT` `:39`; content blocks `:41-67,122-170`; messages and
  phase `:69-120`; reasoning/redacted/compaction `:172-207`; function call `:209-219`; tool result `:221-254`;
  tool-result content conversion `:256-299`.
- `src/translator/responses/responses-to-anthropic.ts`: top level `:21-35`; output mapping `:37-86`; text combine
  `:88-110`; reasoning text `:112-124`; tool use `:126-139`; argument parsing `:141-165`; fallback `:167-177`; stop
  reason `:179-198`; usage `:200-219`.
- `src/translator/responses/signature-codec.ts`: prefix/separator `:1-2`; compaction encode/decode `:9-31` (first `@`);
  reasoning encode/decode `:33-46` (last `@`); predicates `:48-54`.
- `src/translator/responses/responses-stream-translator.ts`: dispatch `:49-79`; terminal/EOF/error `:81-93,404-439`;
  `message_start` `:95-118`; item added/done `:120-239`; text `:241-283`; summary `:285-332`; arguments and guard
  `:334-402`; guard failure `:441-449`; block machine `:451-605`; `buildErrorEvent` `:608-616`.
- `src/translator/responses/function-call-stream-guard.ts`: thresholds `:7-8`; state machine `:33-90`.
- Unsupported/400 shape: `src/lib/error.ts:131-141` (`fromTranslationFailure` -> `type:"translation_error"`,
  `code:<kind>`, **no `param`**); `src/translator/anthropic/translation-issue.ts:9-24`.

## Scope

### A. IR additions (carrier and stream signature)

- `Kernel/Conversation/ConversationOpaqueCarrier.cs`: `public sealed record ConversationOpaqueCarrier(
  ConversationText Signature, ConversationCarrierKind Kind, ConversationText? EncryptedContent = null,
  ConversationText? ItemId = null)`, and `ConversationCarrierKind { Reasoning, Compaction, Redacted }`
  (one top-level type per file, unique names).
- `ConversationPart.ReasoningPart` gains exactly one member: `public ConversationOpaqueCarrier? Carrier { get; init; }`.
  No new part member is added, because an Anthropic `thinking`, `redacted_thinking`, Responses `reasoning` and
  Responses `compaction` item are all one block kind on the client boundary (scope C, row R8).
- `ConversationStreamEventKind` gains `SignatureDelta`, with
  `ConversationStreamEvent.SignatureDeltaEvent(int Index, ConversationText Signature)` and its implicit conversion. The
  Chat decoder never emits it; the Chat and Messages encoders ignore it (Chat has no signature surface); the Responses
  SSE decoder emits it for reasoning and compaction items.
- `AnthropicMessagesRequestDecoder.Parts.cs:133-142` stops discarding: a `thinking` block becomes
  `ReasoningPart(summary)` with `Carrier = ConversationOpaqueCarrierCodec.Decode(signature)`; a `redacted_thinking`
  block becomes `ReasoningPart(null)` with `Carrier = ConversationOpaqueCarrier(Redacted, EncryptedContent: data)` and
  `Signature` empty. `AnthropicMessagesRequestDecoder`'s known-field set, `IgnoredFieldList` and `SemanticFieldList`
  move the thinking-history entries from "dropped by the decoder" to "dropped by the Chat encoder"
  (`lossy_thinking_omitted_from_prompt`, unchanged text and count); the Chat encoder therefore keeps emitting the same
  bytes for every 0007a fixture.
- `ConversationOpaqueCarrierCodec` (`Kernel/Conversation/`, static): `Encode(ConversationPart.ReasoningPart)` and
  `Decode(ConversationText signature)` reproducing `signature-codec.ts` exactly, including its two split rules:
  reasoning splits at the **last** `@` and requires a non-empty id; compaction requires the `cm1#` prefix, splits at the
  **first** `@` and requires a separator index `> 0` and `< length - 1`; a signature without a separator, or with an
  empty side, yields a carrier with an empty id, which no encoder replays.
- `ConversationUnsupportedFeature` gains `StopSequences`, and `AnthropicMessagesAdapter.MapTranslationFailure` takes the
  target wire (`UpstreamWire`) so the four rejection texts are the reference's per-wire texts (scope B, U1-U3, P6) with
  the same `type:"translation_error"` / `code:<kind>` / no-`param` envelope. The Chat texts and codes are unchanged.

### B. Messages -> Responses request cell (`CopilotResponsesWire`)

One encoder, one error mapper, no second shaping path:

- `CopilotResponsesRequestEncoder.Encode(ConversationRequest) -> CopilotResponsesEncodedRequest` writes ghc-proxy's
  field set and order-independent content (`anthropic-to-responses.ts:79-102`): `model`, `input[]`, `instructions`,
  `temperature` (`?? null`), `top_p` (`?? null`), `top_k` (only when decoded), `max_output_tokens`,
  `tools` (`null` when empty), `tool_choice` (`"auto"` when absent), `metadata` (copied object or `null`),
  `safety_identifier` and `prompt_cache_key` from `metadata.user_id` (`user_([^_]+)_account`, `_session_(.+)$`,
  `:42-43,449-463`), `stream` (`?? null`), `store:false`, `parallel_tool_calls:true`, `text` (when the IR carries a
  format) and `reasoning` + `include:['reasoning.encrypted_content']` (when the IR carries an effort or mode).
  Serialization uses `Kernel/JsJson` (`JsJsonWriter`, `JsNumberText`) for the tool `arguments` text and every
  re-serialized subtree; `JsonSerializer`, `ToString`/`Format` and hand-built JSON are forbidden at those sites.
- **Shaping is not duplicated.** The encoder emits the translator's shape only. The runner then runs the existing
  `CopilotResponsesPatchPlan` (`:416`'s plan, unchanged) over the encoded bytes, so `store:false`, the phase removal,
  the `max_output_tokens >= 16` floor, `stream:null` removal, the parameter filter and the effort clamp are the 0008
  ops and appear in the expected upstream fixture after the ops run. The encoder therefore must not re-implement any of
  them; a coding-system test asserts the encoder output still contains `phase`/`stream:null` before the plan and
  neither afterwards.
- Rejections, before dispatch, as `ConversationTranslationException` -> `MapTranslationFailure(..., UpstreamWire.CopilotResponses)`:
  `StopSequences` -> 400 `unsupported_stop_sequences`; `ServiceTier` -> 400 `unsupported_service_tier`; a `BuiltinTool`
  declaration -> 400 `unsupported_server_tool`; a function tool without both name and schema -> 400
  `invalid_tool_schema`. Texts are the reference's (U1-U3, and `anthropic-to-responses.ts:283-291`).
- Message-item construction (`response-items.ts`) is the encoder's own code; it does not import
  `AnthropicMessagesProtocol` helpers. Flattened `search_result` text therefore lives in the wire encoder, and the
  `messages_search_result_flatten` producer in `Kernel/JsonRewrite` keeps serving the native Messages tier. The one new
  slice edge this goal adds is `CopilotResponsesWire -> AnthropicMessagesProtocol`, for the shared
  `formatSearchResultBlock`/`formatDocumentBlock`/`formatToolReferenceBlock` text, which must be byte-identical to the
  Chat tier's flattening.

**Mapping rows and outcomes.** Every row of the reference doc's three tables, plus its `top_k` note, is named here with
its outcome and the budget for its fixture. `Exact` = canonical-JSON-equal to the oracle; `Lossy` = equal plus a
counted effect; `400` = a pre-dispatch rejection with the pinned code and text; `NotApplicable` = unreachable on this
cell, proved by a validation fixture.

| Row (doc line) | ghc-proxy (`ee0b3d5`) | ghcp outcome |
|---|---|---|
| `system` -> `instructions` (`:86`) | `:82,248-259`: a string is kept; block texts join with one space; empty -> `null` | `Exact` (owned text) |
| user text -> `message`/`input_text` (`:87`) | `:145-179`, `response-items.ts:122-124` | `Exact` |
| user image -> `message`/`input_image` (`:88`) | `response-items.ts:130-136`: `data:<media>;base64,<data>`, `detail:"auto"` | `Exact` |
| user `tool_result` -> `function_call_output` (`:89`) | `response-items.ts:221-230`: `call_id`, `output`, `status`; `is_error` -> `incomplete` | `Exact` |
| user `search_result` -> `message`/`input_text` (`:90`) | `response-items.ts:49-50` + the shared flatten text | `Lossy`: `lossy_search_result_flattened` |
| `tool_result` `search_result` content -> `function_call_output` (`:91`) | `response-items.ts:272-274` | `Lossy`: `lossy_search_result_flattened` |
| assistant text -> `message`/`output_text` (`:92`) | `response-items.ts:58-67,126-128`, `phase` from `:95-120` | `Exact`; the `phase` key is removed by 0008 op 8 (part of `Exact`) |
| assistant `tool_use` -> `function_call` (`:93`) | `response-items.ts:209-219`: `call_id`, `name`, `arguments`, `status:"completed"` | `Exact` |
| assistant reasoning with replay signature -> `reasoning` (`:94`) | `anthropic-to-responses.ts:220-236`, `response-items.ts:172-183` | `Exact` when the carrier names an item id; else `Lossy`: `lossy_thinking_omitted_from_prompt` |
| compaction carrier -> `compaction` (`:95`) | `response-items.ts:195-207` | `Exact` |
| function tools -> Responses function tools (`:96`) | `anthropic-to-responses.ts:261-300`: no `strict` invented; the scoped annotation strip | `Exact` (delta `responses-schema-annotation-scope`, 0008) |
| `thinking: disabled` -> `effort:"none"`, `summary:null` (`:102`) | `:375-377,331-337` | `Exact`; clamp-exempt unless the model is in `RejectedUnrankedEfforts` |
| `thinking: adaptive` (no effort) -> candidate `medium` (`:103`) | `:383-385,407-423` | `Exact` after the clamp |
| `thinking: enabled` (no effort) -> configured default `medium` (`:104`) | `:387-389,407-423` | `Exact` after the clamp |
| `output_config.effort` -> `reasoning.effort` (`:105`) | `:379-381,407-423`: ranked values clamp to the highest advertised; `none`/`minimal` pass; `grok-4.5`+`none` -> lowest ranked | `Exact` after `rewriteRejectedUnrankedEffort` (0008) |
| `output_config.format` -> `text.format` (`:106`) | `:340-360`: `json_schema`, name default `anthropic_output`, `description`/`strict` carried | `Exact` (scope E) |
| mid-conversation `tool_addition` (`:107`) | dropped when the tool is already declared; inline definition -> 400 `unsupported_tool_addition_definition` | already-declared -> dropped+counted; inline -> `400` `unsupported_tool_addition_definition` (0007a text) |
| mid-conversation `tool_removal` (`:108`) | flattened to `[tool removed: <name>]` | `Lossy`: `lossy_system_tool_removal_flattened` |
| `tool_result.tool_reference` (`:109`) | flattened only with `acceptToolReference` (default off, `config.ts:48`, `config-store.ts:41`) | `400` by the Messages validator (`acceptToolReference:false`); ghcp has no such config key, so the default behavior is parity and the flattening branch is not implemented |
| `apply_patch` custom tool shim (`:110`) | 0008 op 3, Responses-client only | `NotApplicable`: an Anthropic tool has no `custom` type; proved by the validator fixture for a `custom`-shaped tool |
| Responses context compaction (`:111`) | `responsesApiAutoContextManagement`, off by default | `NotApplicable` here; owned by 0011 |
| `stop_sequences` (`:117`) | 400 `unsupported_stop_sequences`, `:428-436` | `400` |
| `service_tier` (`:118`) | 400 `unsupported_service_tier`, `:438-446` | `400` |
| Anthropic built-in/toolset (`:119`) | 400 `unsupported_server_tool`, `:272-281` | `400` |
| `top_k` forwarded (`:128`, prose note, not a table row) | `:85` | `Exact`: the upstream body keeps `top_k` (the 0008 plan has no strip) |

Extras the table parser cannot see, still counted: `top-k-forwarded` (the `:128` prose note) and `is-error-incomplete`
(the `is_error` outcome of the `tool_result` row). 24 parsed table rows + 2 extras = the 26 cases of
`MessagesToResponsesRequest`.

### C. Responses -> Messages response and stream cell

- `CopilotResponsesResponseDecoder.Decode(ReadOnlySpan<byte>, List<string>) -> ConversationResponse` reproduces
  `responses-to-anthropic.ts`: `id`, `model`, `stop_reason` (`:179-198`), `usage` (`:200-219`), and the output mapping
  `reasoning` -> `ReasoningPart` with `Carrier.Kind = Reasoning` and `Signature = Encode(reasoning item)`
  (`:44-53,112-124`; display text is `THINKING_TEXT` when `summary` is absent or empty); `function_call` -> `ToolCallPart`
  (`:55-61,126-139`; `arguments` parsed with `Kernel/JsJson`: empty/whitespace -> `{}`, array -> `{"arguments":[…]}`,
  object -> itself, invalid -> `{"raw_arguments":<text>}`), `message` -> `TextPart` combining `output_text`, `refusal`
  and any string `text` (`:62-68,88-110`); `compaction` -> `ReasoningPart(null)` with
  `Carrier.Kind = Compaction`, `Signature = cm1#…` (only when `id` and `encrypted_content` are both present,
  `:69-80`). An item type the IR has no mapping for is skipped (no error), and the empty-output fallback emits one
  `TextPart` from `output_text` (`:167-177`).
- `CopilotResponsesSseDecoder` (`IAsyncEnumerable` over `SseFrameReader(FetchEventStream)`) reproduces
  `responses-stream-translator.ts` as a state machine over `ConversationStreamEvent`: `response.created` ->
  `ResponseStarted` with provisional usage (`input_tokens - cached_tokens`, `output_tokens` 0,
  `cache_read` when reported, `:95-118`); `response.output_item.added` for a `function_call` -> `PartStarted(ToolCall)`
  plus an initial `ToolArgumentsDelta` when `arguments` is non-empty (`:120-148`); `response.output_text.delta|done` ->
  `TextDelta` in one block per (`output_index`,`content_index`), `.done` alone emitting one delta (`:241-283`);
  `response.reasoning_summary_text.delta|done` -> `ReasoningDelta` in one block per `output_index`, deduplicated per
  (`output_index`,`summary_index`), and the block stays open until `response.output_item.done` supplies the signature
  (`:285-332`); `response.output_item.done` for `reasoning` / `compaction` -> `ReasoningDelta(THINKING_TEXT)` when the
  block has no delta yet, then `SignatureDelta`, then `PartCompleted` (`:150-210`); `response.function_call_arguments
  .delta|done` -> `ToolArgumentsDelta` then `PartCompleted`, never reopening a closed lane (`:212-239,334-402`);
  `response.completed|incomplete` -> close every open block in ascending index order, `ResponseCompleted` (stop reason
  and final usage) (`:404-425`); `response.failed|error` -> close every open block, then `StreamFailed` with the
  event's own message (`:427-449`); end of stream without a terminal event -> `StreamFailed('Responses stream ended
  without completion')` (`:81-88`); a second terminal event is ignored (`:407-409`). Every upstream frame that is not
  an event of the table above is ignored, not an error.
- `AnthropicMessagesStreamEncoder` gains exactly two behaviors: `SignatureDelta` writes
  `{"type":"content_block_delta","delta":{"type":"signature_delta","signature":…}}`, and `StreamFailed` with
  `ProxyErrorKind.TranslationFailure` writes `error.Message` verbatim (`type:"api_error"`) instead of the generic text.
  Timeout and every other kind keep the existing mapping, so every 0007a Chat stream fixture stays byte-identical.
- `AnthropicMessagesResponseEncoder` writes `signature` from `ReasoningPart.Carrier.Signature` after `thinking` and
  omits the key when the carrier is absent.
- The runner gains `GenerationOutput.TranslatedMessagesResponses`, selected by
  `selection.Decision.Wire == UpstreamWire.CopilotResponses` on the translated tier, and the two write paths branch on
  it exactly as the Chat-translated branch does today (`Streams.cs:30,129`). `PatchOutcome` records tier `translated`
  and the wire; overload fallback stays same-wire (0012 rule, unchanged).

### D. Function-call stream guard (`function-call-stream-guard.ts`)

- `ResponsesFunctionCallGuard` reproduces the state machine byte for byte: structural whitespace limit **20**, in-string
  limit **256**, whitespace is `space`, `\r`, `\n`, `\t` only, `"` toggles the context, `\` inside a string escapes the
  next character, both a quote and a backslash reset the run, and the run **carries across deltas** because the state is
  per function-call lane (`:10-90`). A run **greater than** the limit trips; exactly 20 / exactly 256 does not.
- A trip closes every open block (ascending index) and emits one Anthropic `error` event with the reference text:
  `Received function call arguments delta containing more than 20 consecutive whitespace characters outside a JSON
  string, or more than 256 inside one.` The frame shape is the 0007a encoder's
  `event: error\ndata: {"type":"error","error":{"type":"api_error","message":"<text>"}}\n\n`.
- An arguments delta for a lane that was never opened, or after its block closed, and a reopen of a completed block are
  the same error event with the reference messages (`:349-357,441-449,499-501`). The stream ends after the error: no
  `message_delta`, no `message_stop`, no further frames.

### E. Structured output routing

- On the Responses cell a `ConversationOutputFormat.JsonSchemaFormat` maps to
  `text:{format:{type:"json_schema",name,schema,description?,strict?}}` with name default `anthropic_output` and both
  optional keys carried only when the client sent them (`anthropic-to-responses.ts:340-360`). `TextFormat` and
  `JsonObjectFormat` never reach this cell (the Messages validator produces `JsonSchemaFormat` or nothing).
- Selection is unchanged from 0007a except that the Responses target now succeeds: a format carrying `description` or
  `strict` is `Unsupported` natively and therefore selects Responses (`canonical-ir.md:214-227` rule 3). The fallback
  is ghc-proxy's: when the model has no `/responses` the Chat path answers 400 with the pinned format text
  (`SemanticFieldList.OutputFormatError`), and the field is never silently dropped
  (`docs/messages-routing-and-translation.md:23-30`).

### F. Usage, S6 and the adapter inventory

- **Usage mapping (Responses).** `input_tokens = usage.input_tokens - usage.input_tokens_details.cached_tokens`
  (missing components count as 0); `output_tokens = usage.output_tokens ?? 0`;
  `cache_read_input_tokens` present iff `input_tokens_details.cached_tokens` is present;
  `cache_creation_input_tokens` only when `input_tokens_details.cache_write_tokens` is truthy (a zero write is
  omitted); `usage` absent entirely -> `0`/`0`. Streaming `message_start` is provisional: `output_tokens` 0 and
  `cache_read` present with 0 when unreported (`responses-stream-translator.ts:99-116`,
  `docs/messages-routing-and-translation.md:163-172`). `output_tokens_details.reasoning_tokens` has no Anthropic field:
  it is ignored (a response-side projection drop, not counted, canonical-ir.md section 5) and the suite pins its
  absence.
- **S6.** `bench/scenarios/s6/{request.json,response.sse,upstream.responses.{json,oracle.json,meta.json},client.messages.sse}`
  lands as a `stage:"pre-parity"` row in `scenarios.json`: the S3 request payload against a `/responses`-only catalog
  model with reasoning carriers, a Responses SSE response, the translated upstream body and the ordered Anthropic
  client events. `MessagesToResponsesBenchTests` asserts the fixture integrity and that the S6 request runs the
  translated Responses cell (upstream path `/responses`, captured body equal to `upstream.responses.json`) rather than
  the pending 400.
- **Adapter inventory.** After this goal `adapter-count` enumerates **5 of the 6** IR adapters: inbound
  `OpenAiChatProtocol`, `AnthropicMessagesProtocol`; outbound `CopilotChatWire`, `CopilotMessagesWire`,
  `CopilotResponsesWire`. The sixth, inbound `OpenAiResponsesProtocol` (`IInboundConversationAdapter`), is **0010's**:
  it has no caller here (the `/responses` client routes stay passthrough-patched), and 0010 needs it for both
  directions of its bridge. The rule's expected table therefore grows from 4 to 5 pairs, the plant grows to 5 plus the
  duplicate, and `canonical-ir.md` section 2's "6 adapters" sentence records which half lands when. Stream
  decoder/encoder pairs after this goal: decoders `CopilotChat`, `CopilotMessages`, `CopilotResponses`; encoders
  `OpenAiChat`, `AnthropicMessages`, `OpenAiResponses` (0010).

### G. Fixtures, oracles, provenance, bench, smoke

- Roots: `tests/Ghcp.CodecTests/Fixtures/MessagesToResponses/{case}.{in,oracle,out.responses,meta}.json` for request
  rows (`.error.json` instead of `.out.responses.json` for `400` rows, `.effects.json` also present for `Lossy` rows,
  `matrixRow:{table,row,outcome}` in every `meta.json`), `.../response/<case>.{upstream,oracle,client,meta}.json` and
  `.../stream/<case>.{upstream.sse,oracle.sse,client.sse,meta.json}` for the return direction, and
  `.../matrix-rows.oracle.json` for the parsed tables. The guard, carrier, usage, structured-output and adapter
  assertions are code-only cases (no fixture). The `Bench` suite reads `bench/scenarios/s6`.
- Oracle generation runs ghc-proxy at `ee0b3d5` through Bun and records `ghcProxyCommit` and `ghcProxyClean` in every
  manifest, refusing to write otherwise; `translateAnthropicToResponsesPayload`, `shapeResponsesUpstreamPayload`,
  `translateResponsesToAnthropic` and a driven `ResponsesStreamTranslator` produce the oracle files. Where the oracle
  disagrees with a row above, the oracle wins and the row is corrected in the same PR.
- `smoke` gains one case, `messages translated to responses`, on every tier-1 RID the matrix runs: post the S6 request
  to the published binary, assert 200, the ordered client events equal `client.messages.sse`, and the mock-captured
  upstream body equal to `upstream.responses.json`. `MessagesToResponsesBenchTests` requires that case at `pass` in
  `artifacts/smoke.json`.

### H. Evidence tooling (0012 precedent; no harness migration)

- No harness migration: `CaseResults.fs`, `EvidenceClauses.fs`, `OracleRegen.fs`, `TrxCounters.fs` and
  `SourceLiteralGuard.fs` logic is untouched, and no `--goal` parameter is added. No `evidence-clauses` receipt is used
  or edited.
- The only harness edits are data rows: the `adapter-count` expected table (`SourceRules.fs:343-345`, 4 -> 5 pairs), its
  plant (`Plants.fs:51-62`, 4 -> 5 adapters, duplicate unchanged), `DeltaIds.cs` and `FixtureJson.cs` losing the retired
  `messages-responses-pending` id, and `HostTestTimeoutPolicyTests.OtherChangedTests` gaining
  `MessagesResponsesParityTests`. No threshold, baseline, allowlist reason or frozen evidence file is edited.
- `ci.yml` gains one `trx-counts --capture` step for this goal under `artifacts/counts/0009`, after the 0012 step, with
  `GHCP_CI_CODE_COMMIT` like its neighbours. The `filtered-counts-*` upload already takes all of `artifacts/counts/`.
- Probes live under `docs/evidence/0009-messages-responses-translation/probes/` (TypeScript, run by Bun, each with a
  manifest): `generate-messages-responses.ts` (request, response and stream oracles plus the fixture manifest),
  `parse-mapping-tables.ts` (mdast + GFM over the reference doc's three tables -> `matrix-rows.oracle.json`, and over
  this file's R-COUNTS table -> `count-thresholds.oracle.json`), `parse-mutation-plan.ts` (this file's and the evidence
  file's mutation tables -> `mutation-plan.json`), and `check-generators.ts` (TypeScript compiler API import-closure
  check, the 0007a pattern). This goal's C# tests own a private `EvidenceRoot` constant for that directory and never
  read 0007a's `TranslationOracleFiles` constants.

## Done when

**Shared clauses.** Every item below uses these clauses.

> **Counts (R-COUNTS).** Counts come from TRX, never from console text.
> - One `ci.yml` tier-1 step, after the 0012 step:
>   `dotnet fsi build.fsx trx-counts --capture --trx artifacts/counts/0009 --thresholds docs/evidence/0009-messages-responses-translation/count-thresholds.json`.
>   The directory is per goal because `--capture` deletes and rewrites `<dir>/<project>/<rid>/ci-run.json`; the
>   `filtered-counts-*` upload takes all of `artifacts/counts/`.
> - `--capture` runs every threshold filter itself with `/*/*/<Class>*/*` and fails on: a missing TRX; a missing
>   `Counters` element; a non-integer attribute; `@failed` > 0; `ResultSummary/@outcome` not `Completed`;
>   `@executed` != `@passed`; `@passed` below the threshold; a filter that matches no test (TUnit exit code 8 or
>   `@total` = 0); an executed test class outside the requested filter. It writes `<class>.trx` and `ci-run.json` per
>   project and RID.
> - The step must exit 0 on **every tier-1 RID the `ci.yml` matrix runs on the head**: win-x64 and linux-x64 while the
>   macOS pause of PR #25 holds, and osx-arm64 as well once that leg is restored. There is no cross-RID `--out` receipt.
> - Local iteration for one class reads `TestRun/ResultSummary/Counters/@passed` (and `@total`) from the TRX written by
>   `dotnet test tests/<Project>/<Project>.csproj -c Release -- --treenode-filter "/*/*/<Class>*/*" --report-trx
>   --report-trx-filename <Class>.trx --results-directory artifacts/counts/0009/local`, parsed with `XDocument`
>   (namespace `http://microsoft.com/schemas/VisualStudio/TeamTest/2010`); the console is never parsed.
> - **Thresholds are contract literals.** `probes/parse-mapping-tables.ts` parses the one table under "Filtered counts"
>   whose header row is `Class | Project | Threshold | Composition`, fails unless exactly one matches and the table is
>   non-empty, and writes `probes/count-thresholds.oracle.json` as `[{class, project, threshold}]`.
>   `MessagesToResponsesThresholdsTests` (STJ, its own `EvidenceRoot`) asserts that the committed
>   `docs/evidence/0009-messages-responses-translation/count-thresholds.json` — the file the CI step reads — equals
>   that oracle entry for entry. A lowered threshold is a mutation row.
> - `parse-mapping-tables.ts` also parses the reference doc's Exact/Policy/Unsupported tables at `ee0b3d5` and writes
>   `Fixtures/MessagesToResponses/matrix-rows.oracle.json` as `[{table, row, outcome}]`; `MessagesToResponsesMatrixCoverageTests`
>   asserts every oracle row has exactly one fixture whose `meta.matrixRow` names it, that no fixture names a row outside
>   the oracle plus the two declared extras (`top-k-forwarded`, `is-error-incomplete`, which carry `matrixRow:null`), and
>   that the request suite's case count equals the oracle row count plus those two.

> **Self-test results (R-SELFTEST).** `dotnet fsi build.fsx self-test --json <path>` writes the canonical 0002d
> `{schema:1, cases:[{name, passed, …}]}`. Each named case is checked by parsing those bytes with STJ: the case exists
> and `passed = true`. `self-test --filter <case>` matching zero cases exits 1 (proved by `cli.zero-match-filter`).
> Console text is never parsed.

> **Behavior must-fail.** Against `main` `5bba917d`, as commands whose judgement is a TRX or a gate artifact read with
> `XDocument`/STJ (never a guard's findings-only `--json` output):
> - `dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -c Release -- --treenode-filter "/*/*/MessagesToResponses*/*" --report-trx --report-trx-filename base-m2r.trx --results-directory artifacts/0009/base`
>   exits 8 there and the TRX has `Counters/@total = 0` / `@executed = 0`; the same command on the head exits 0 with
>   `@total = 84`. `--treenode-filter "/*/*/ResponsesCarrier*/*"`, `"/*/*/ResponsesStructuredOutput*/*"` and
>   `"/*/*/ResponsesUsage*/*"` likewise match 0 there and 9 / 5 / 5 on the head. Consequence: the count-thresholds step
>   cannot pass on that tree.
> - `dotnet test tests/Ghcp.HostTests/Ghcp.HostTests.csproj -c Release -- --treenode-filter "/*/*/MessagesResponsesParity*/*" --report-trx --report-trx-filename base-parity.trx --results-directory artifacts/0009/base`
>   exits 8 there (`@total = 0`); on the head it passes 8.
> - **The cell answers 400 there.** With only the head's `tests/Ghcp.CodecTests/Fixtures/WireSelection/messages.oracle.json`
>   copied onto the base tree (`git -C <worktree> show <head>:<path> > <path>`, no source change),
>   `--treenode-filter "/*/*/MessagesTranslatedParity*/*"` fails exactly the 7 rows whose `ghcProxyPath` is
>   `/responses` (TRX `Counters/@failed = 7`, each failure naming
>   `Messages for this model are not supported until the Responses path exists (Goal 0009).`); on the head the same
>   command has `@failed = 0` and the rows dispatch to `/responses`.
> - **The adapter table grows.** With only the head's `SourceRules.fs` expected table and `Plants.fs` plant applied to
>   the base tree, `dotnet fsi build.fsx gate --group guards --json artifacts/0009/base/gate-guards.json` writes
>   `checks[id=source-literal-guard].status = "FAIL"` with one finding `expected one IOutboundConversationWire, found 0`
>   at `src/Ghcp/Features/CopilotResponsesWire`; on the head the same artifact is `PASS` and
>   `self-test --filter source-literal-guard.adapter-count` passes.

1. **Gate and CI.**
   - `dotnet fsi build.fsx gate --json` exits 0 and every check in its JSON has `status` `pass`; `guards` includes
     `source-literal-guard`, and `loc-guard`, `naming-guard`, `slice-deps-guard`, `platform-guard`,
     `deprecated-field-guard` and `evidence-guard` all pass. Hand-written files stay <= 1,000 lines and
     `.harness/loc-ratchet.txt` gains no path and no file grows past 800.
   - `source-literal-guard`'s head artifact (`artifacts/source-literal-guard.json`, read as JSON) reports:
     `adapter-count` 0 findings with 5 expected pairs and no `unexpected` finding; `unbound` 0; `empty-scope` 0;
     generator diagnostics 0; `test-timeout` findings only inside the frozen `a2763737` baseline, with no entry added
     by this goal (every new test carries `[Timeout(10_000)]`).
   - Zero IL2xxx/IL3xxx warnings on `publish` and `test --aot`; no new NuGet package
     (`HarnessBaselineTests` with an empty `allowed-packages.json` for this goal, or the file absent).
   - `deprecated-field-guard` passes over the new `.out.responses.json` fixtures and the S6 upstream fixture.
   - Every job `ci.yml` defines on the final head is `conclusion` `success`: `guards`, `tier1` win-x64 and linux-x64
     (`gate --group build`, `scan-host`, `publish`, `dependency-guard --binaries`, `gate --group tests --no-publish`,
     the 0007a/0012/0009 capture steps, the two `self-test --filter` steps, `bench micro --job dry`, smoke), and
     `egress-deny`. `tier2` runs with `continue-on-error: true` and is not a pass condition. osx-arm64 joins the clause
     if that leg is back on `main` at merge time. The run is read with `gh run view <id> --json jobs,conclusion` and
     recorded; egress violations 0.
2. **R-SELFTEST cases at `pass`** (the self-contained literal list for `selftest-expected.json`):
   - `source-literal-guard.clean`, `source-literal-guard.adapter-count`, `adapter-count.second-adapter` — the plant now
     builds five adapters plus one duplicate, so removing either Responses adapter from the plant, or its row from the
     expected table, turns one of these red;
   - `trx-counts.provenance`, `trx-counts.incomplete`, `cli.zero-match-filter` — the cases R-COUNTS and R-SELFTEST
     consume.
   The list is exactly these six: no new self-test case is added (every candidate plant belongs to 0002f/0002g or
   duplicates an existing one), and no 0007a case is renamed.
3. **Filtered counts (R-COUNTS; every suite CodecTests unless marked)** — the table
   `probes/parse-mapping-tables.ts` parses:

   | Class | Project | Threshold | Composition |
   |---|---|---|---|
   | `MessagesToResponsesRequest` | `Ghcp.CodecTests` | 26 | the 24 reference-table rows (11 exact, 10 policy, 3 unsupported) of scope B plus `is-error-incomplete` and `top-k-forwarded`; one case per row |
   | `MessagesToResponsesResponse` | `Ghcp.CodecTests` | 17 | reasoning carrier, reasoning without summary, function call, array arguments, invalid arguments, empty arguments, text+refusal, compaction, two `completed` stop rows, three `incomplete` stop rows, cache split, usage absent, output-text fallback, tool use missing id |
   | `MessagesToResponsesStream` | `Ghcp.CodecTests` | 20 | message start, item added, argument delta, arguments done with and without a delta, text delta, text done only, summary delta, summary done only, multi-part summary, reasoning signature, reasoning without summary, compaction, function-call close, completed closes all blocks, incomplete, failed, error, EOF, duplicate terminal |
   | `MessagesToResponsesGuard` | `Ghcp.CodecTests` | 11 | structural 20 / 21, a run across deltas, string 256 / 257, escaped quote reset, backslash reset, quote toggles context, CR/LF/TAB, delta after close, reopen of a completed block |
   | `ResponsesCarrier` | `Ghcp.CodecTests` | 9 | reasoning round trip, compaction round trip, last-`@` reasoning split, first-`@` compaction split, non-carrier signature, empty encrypted content, compaction missing a side, redacted thinking, `Thinking...` round trip |
   | `ResponsesStructuredOutput` | `Ghcp.CodecTests` | 5 | json_schema mapping, name default, description+strict carried, strict absent, Chat fallback 400 |
   | `ResponsesUsage` | `Ghcp.CodecTests` | 5 | provisional start, terminal usage, cache read presence, cache write truthiness, reasoning tokens ignored |
   | `MessagesToResponsesMatrixCoverage` | `Ghcp.CodecTests` | 3 | one per parsed table (Exact, Policy, Unsupported), each fixture-to-row bijection |
   | `MessagesToResponsesProvenance` | `Ghcp.CodecTests` | 3 | fixture manifest, probes manifest, `matrix-rows.oracle.json` equals a fresh parse |
   | `MessagesToResponsesThresholds` | `Ghcp.CodecTests` | 1 | committed thresholds equal the parsed contract |
   | `MessagesToResponsesMutationPlan` | `Ghcp.CodecTests` | 1 | every mutation row has an id and `caught` |
   | `MessagesToResponsesBench` | `Ghcp.CodecTests` | 2 | S6 fixture integrity; S6 runs the translated Responses cell |
   | `MessagesResponsesParity` | `Ghcp.HostTests` | 8 | selection dispatch, non-stream 200, stream event list, `stop_sequences` 400, `service_tier` 400, built-in tool 400, format routing, guard error frame at route level |

   **AOT parity.** The CodecTests `@total` and `@passed` from the JIT TRX equal those from the TRX the AOT executable
   writes under `test --aot`, on every tier-1 RID the matrix runs. Every suite above is CodecTests except
   `MessagesResponsesParity`.
4. **Behavior checks behind the counts.**
   - Every request row of scope B produces its `out.responses.json` (canonical equality after the 0008 ops), its
     `error.json` (status, dialect, `type:"translation_error"`, `code`, and the absence of `param`), or its
     `effects.json` with the counted lossy effect.
   - The response and stream rows produce the oracle's event list element for element: Anthropic event names in order,
     block indices, non-monotonic block stops, provisional `message_start`, terminal `message_delta` with the mapped
     usage, `signature_delta` payloads byte-equal to `encodeReasoning`/`encodeCompaction`.
   - The carrier suite asserts both directions byte-equal for encrypted content containing `@`, a `cm1#` prefix inside
     the content, an empty encrypted side and an id-only signature; it asserts the reference's own split asymmetry
     (reasoning last `@`, compaction first `@`) rather than a symmetric rule.
   - The guard suite asserts the exact trip boundary (20/21, 256/257), the cross-delta carry, and the exact error frame
     text and shape, and that no frame follows the error.
   - `MessagesResponsesParityTests` asserts the upstream path is `/responses`, the captured body equals
     `upstream.responses.json`, `X-Initiator` follows 0008's rule, and the client sees the Anthropic envelope for each
     `400`.
   - `MessagesToResponsesProvenanceTests` walks the fixture tree and asserts every file is claimed by exactly one
     manifest entry with a matching sha256, that each probe manifest lists its inputs (this goal file and the evidence
     file) and outputs, and that `check-generators.ts` shows every probe's import closure reaching the pinned ghc-proxy
     checkout or a BCL/`Kernel` module.
5. **Test quality (binding).** One mutation id per right-hand-column entry below, each `caught`.

   | Area | Proof tests (inputs) | Mutation each must catch |
   |---|---|---|
   | Mapping cell (B) | the 26 request rows; `function_call.status`, `phase` presence before and absence after the plan | `status:"completed"` omitted from the encoded `function_call` (`CopilotResponsesRequestEncoder`) |
   | Unsupported row (B) | the `stop_sequences` row and the other two `400` rows | the `StopSequences` rejection removed from the encoder |
   | Carrier round trip (A) | the 9 `ResponsesCarrier` cases | `ConversationOpaqueCarrierCodec.Decode` splits reasoning at the first `@` |
   | Structured routing (E) | the 5 `ResponsesStructuredOutput` cases | `text.format.description` dropped by the encoder |
   | Whitespace guard (D) | the 11 `MessagesToResponsesGuard` cases | `MaxStructuralWhitespace` 20 -> 21 |
   | Usage mapping (F) | the 5 `ResponsesUsage` cases | `cached_tokens` no longer subtracted from `input_tokens` |
   | Stream terminal (C) | `MessagesToResponsesStream` EOF case | the EOF `StreamFailed` removed from the decoder |
   | Adapter count (F) | `source-literal-guard.clean`; the plant | the `CopilotResponsesWire` pair removed from `SourceRules.expected`; the two Responses adapters removed from the `Plants.fs` tree |
   | Harness clauses | threshold literals; mutation plan | `MessagesToResponsesRequest` lowered to 25 in `count-thresholds.json`; `parse-mutation-plan.ts` emitting no ids |

   **How the table is judged.** `probes/parse-mutation-plan.ts` parses this table and the evidence mutation table with
   mdast + GFM and writes `probes/mutation-plan.json` as `[{area, entry, id, result}]`. `MessagesToResponsesMutationPlanTests`
   (STJ, `EvidenceRoot`) asserts every entry has an id and every `result` is `caught`; `not run` is allowed only with a
   stated reason and fails above 10% of the table. There are 11 mutation ids across the 9 rows.
6. **Evidence (0002c/0002e layout).** `docs/evidence/0009-messages-responses-translation.md` plus its directory;
   `evidence-guard` passes over it.
   - Mutations, one id per test-quality mutation: `<id>.json` (`{schema:2, commit, command, mutation:{path,line,old,new},
     restored:{path,line}}`) and `<id>.{red,green}.{trx,json}` logs; recorded only on committed SHAs that are ancestors
     of `HEAD` (`git merge-base --is-ancestor`, exit code only), one mutation per run, the mutated line restored before
     the green run. The `Mutation` cell carries the exact `<path>:<line>` code span; the `Test` cell is the TRX class and
     display name, or `harness:<case>` for a self-test case. Mutate the copy production executes
     (`CopilotResponsesRequestEncoder`, `CopilotResponsesSseDecoder`, `ConversationOpaqueCarrierCodec`,
     `ResponsesFunctionCallGuard`, `SourceRules.fs`, `Plants.fs`).
   - Judging artifacts: `gate.json`, `selftest.json`, `selftest-expected.json`, `count-thresholds.json`, the
     `filtered-counts-*` contents under `artifacts/counts/0009/<project>/<rid>/`, `artifacts/smoke.json`,
     `mutations/`, and `probes/` with its manifests and extracted JSON. The four base-red commands of the behavior
     must-fail clause are kept under `artifacts/0009/base/` and cited from `docs/evidence/0009-…md`.
   - Design edits of this PR (below) are committed before the evidence-only commits.
   - **Merge.** Squash title `feat: Goal 0009 Messages and Responses translation through the IR (#N)`; `Done` becomes the
     first word of `Status:` and of the `docs/design.md` goal-table cell for 0009;
     `0009-messages-responses-translation` is appended to `.harness/evidence-frozen.txt`.
7. **Constraints that must hold.** No behavior change on the native Messages, Chat, or Responses passthrough tiers:
   every 0005/0006/0007a/0008/0012 suite and every existing smoke case stays green except the two deliberately changed
   pins (the WireSelection oracle rows of `messages-responses-pending`, and the deleted `ErrorDialect` pending fixture).
   0007a's Chat-translated bytes, the Chat stream error text and the usage encoder stay byte-identical. No second
   Copilot-Responses shaping path (the encoder emits the translator shape only; the 0008 plan does the shaping). No
   new slice beyond the `CopilotResponsesWire` adapter and no new guard.
8. **Failure control.**
   - Stop and report before code if the reference checkout cannot be pinned clean at `ee0b3d5`; if a row of scope B
     cannot be reproduced from the oracle without changing 0007a's or 0008's product code beyond what scope A lists;
     or if the `adapter-count` change would require a sixth pair (0010's inbound Responses adapter) to be added
     caller-less. That last case is a scope question, not an implementation detail: report it rather than writing an
     adapter with no caller.
   - If the oracle disagrees with the row tables, the oracle wins and the row text is corrected in the same PR. Never
     loosen an assertion to fit.
   - macOS leg: the pass conditions name the tier-1 RIDs the matrix runs. A restore after merge is Goal 0024's concern,
     not a failure of this goal.
   - Rows are never thinned to fit the window. If the goal overruns, stop and report what is done and what is left.
9. **Size.** About 12 h for one agent run:
   - carrier IR members, stream signature event, decoder signature retention, carrier codec 2.75 h;
   - `CopilotResponsesRequestEncoder`, the wire-aware rejection mapping, the selection flip and the runner branch 2.75 h;
   - `CopilotResponsesResponseDecoder`, `CopilotResponsesSseDecoder`, the two encoder additions 2.75 h (shared with the
     line above as one 5.5 h block for the two adapters);
   - function-call guard and the stream state machine parity 0.75 h;
   - oracle generator, ~230 fixtures, manifests, S6 bench fixtures 2.0 h;
   - the 12 Codec suites (103 cases) and the Host suite (8 cases) 1.5 h;
   - probes (thresholds, mapping tables, mutation plan, generator closure) and the four evidence tests 0.75 h;
   - 11 mutation ids 1.0 h;
   - design edits, the smoke case, the `ci.yml` step, evidence assembly and a green gate 0.75 h.

## Out of scope

- **Responses <-> Chat** and the round-trip property (0010), including the inbound `OpenAiResponsesProtocol` adapter,
  the Responses emulator (0015) and `POST /responses` client translation.
- Benchmark work: `bench macro`/`compare`/`report`, new thresholds, and the S6 row leaving `pre-parity` (0022).
- 0002f/0002g: guard waivers, parser migrations, analyzer-host work, any `--goal` parameter, and the evidence-clause
  receipt.
- 0007c's vocabulary matrix, issue-path and boundary work; 0007d's count_tokens, tokenizer and Chat SSE field rule.
- 0007b's corpus and `corpus-guard`.
- `acceptToolReference` and every other ghc-proxy config key not carried by ghcp (0011 owns configurable policies):
  `responsesApiAutoContextManagement`, compaction slicing, context-management injection, configured parameter filters,
  `modelRewrites` and D5 on other scopes.
- Any change to the native Messages sanitizers, the Responses passthrough patch list, `SseFieldRule`, the
  `Spec` branch of `SseFrameReader`, the error dialects, or a client-facing SSE encoder outside the two additions of
  scope C.

## Design-doc edits this goal makes (same PR)

- **canonical-ir.md, section 2.** The adapter table and the "6 adapters" sentence: after 0009, five of six IR adapters
  exist (inbound Chat, Messages; outbound Chat, Messages, Responses) and the inbound Responses adapter is 0010's, with
  the reason (no caller before the bridge). The stream codec row becomes three decoders and two encoders with the
  Responses client encoder at 0010.
- **canonical-ir.md, section 4.** Rule 2: the `messages-responses-pending` instruction is replaced by the translated
  Responses cell, with the three pre-dispatch rejections (`stop_sequences`, `service_tier`, built-in tools) and the
  `invalid_tool_schema` rejection named, and the `top_k` forward recorded. Rule 3 gains the Responses `text.format`
  mapping and states that `description`/`strict` are an `Exact` carrier there.
- **canonical-ir.md, section 5.** `CopilotResponsesWire` gains its translated-tier encoder paragraph: the field set it
  emits, the fact that the same 0008 plan runs after it (no second shaping), and the carrier table
  (reasoning `<enc>@<id>` last-`@`, compaction `cm1#<enc>@<id>` first-`@`, redacted `data` with no id).
- **canonical-ir.md, section 6.** The translated Responses stream is `SseFrameReader(FetchEventStream)` ->
  `CopilotResponsesSseDecoder` -> `ConversationStreamEvent` (now including `SignatureDelta`) -> the Anthropic stream
  encoder; the guard thresholds (20 / 256) and the error frame are named, and the sentence about Chat passthrough
  framing is left for 0007d.
- **canonical-ir.md, section 7.** The new fixture roots and suites are named, with the rule that matrix rows come from
  the reference doc's tables (parsed, never typed) and that each row has exactly one fixture.
- **parity-matrix.md.** The route row for `POST /v1/messages` names 0009 for the Responses cell; the
  `messages-responses-pending` delta row is deleted and its status-table row (`:46`) becomes the translated behavior;
  `messages-sse-multiline` is noted as applying to this cell too.
- **slice-map.md and `.harness/slice-dependencies.txt`.** `CopilotResponsesWire -> AnthropicMessagesProtocol` (shared
  flattening text) and the note that the translated Responses tier is reached through `GenerativePipeline`, not a new
  slice.
- **performance.md.** The S6 row becomes a landed `stage:"pre-parity"` scenario with its fixture list; no micro
  benchmark and no threshold is added.
- **design.md.** The 0009 goal-table cell is **not** edited by the activation commit: it stays `Provisional` so the
  lifecycle check sees a non-`Done` file and a non-`Done` cell. The implementation PR sets it to `Done` at merge,
  together with `Status:`.

## Change log

- **r1 (2026-12-24, contract lane).** First activation of the Provisional stub. Decisions taken where the stub, the
  design docs or the reference disagreed:
  1. **Adapter inventory.** The task shape asked for three inbound and three outbound adapters enumerated by
     `adapter-count`. After this cell only two inbound exist: the third (`OpenAiResponsesProtocol` as
     `IInboundConversationAdapter`) has no caller until 0010's bridge, and adding it caller-less would be dead code the
     naming, LOC and fidelity rules all push against. The contract asserts five pairs (2 + 3) and records the sixth as
     0010's, with `SourceRules.expected` and the plant growing by exactly one pair. Failure control requires reporting
     instead of writing the caller-less adapter if a reviewer wants the 3/3 split here.
  2. **Carrier shape.** `ConversationPart.ReasoningPart` gains one optional `Carrier` rather than a new union member:
     the client-facing carrier is one Anthropic `thinking` block for reasoning, compaction and redacted items, and a new
     union member would force a `NotSupportedException` arm into every encoder for no product gain.
  3. **Compaction split asymmetry.** The reference doc says reasoning splits "at the final `@`" and compaction is
     `cm1#<enc>@<id>`; the code splits compaction at the **first** `@` (`signature-codec.ts:13-31`). The contract
     reproduces the code, pins the asymmetry, and treats a symmetric rule as a defect.
  4. **`system` role inside `messages`.** `anthropic-to-responses.ts:105-114` has a `system` branch; ghcp's Messages
     validator rejects that role, so the branch is unreachable and is not a matrix row.
  5. **`tool_reference`.** The reference flattens it only with `acceptToolReference` enabled (default off). ghcp has no
     such key, so the row's outcome is the validator's existing 400 and the flattening branch is not implemented; this
     is named in Out of scope rather than as a delta because the default behavior matches.
  6. **Two `NotApplicable` rows.** `apply_patch` (a Responses-client shim) and the compaction policy are not reachable
     on this cell. They stay named rows with `NotApplicable` outcomes and validator/selection fixtures, so the table
     stays complete and 0010/0011 inherit the pointer.
  7. **Shaping placement.** The stub implied a responder-side encoder; the contract makes the 0008 patch plan run on
     the encoder's output so Copilot shaping stays in one place, and states that the encoder must not re-implement
     `store`, the phase removal, the floor, the parameter filter or the effort clamp.
  8. **Error text carrier.** The 0007a stream encoder replaces every failure message with a generic one; the Responses
     path must emit the reference's exact texts (guard, terminal, upstream error). The contract adds the
     `TranslationFailure` arm only, so Chat-translated bytes stay identical.
  9. **Harness edits.** The `adapter-count` data rows, the two delta-id allowlists and the Host test registry are the
     only harness edits; no threshold, baseline, evidence file or 0007a suite constant is touched, following the 0012
     precedent. No `evidence-clauses` receipt and no `--goal` parameter.
  10. **Counts.** Thresholds are literals derived here: 26 request rows (24 parsed table rows + 2 extras), 17 response,
     20 stream, 11 guard, 9 carrier, 5 structured, 5 usage, 3 coverage, 3 provenance, 1 + 1 harness, 2 bench, 8 host.
     The mapping-table parser is the arbitration point: if the parse yields a different row count, the contract is
     corrected in the implementation PR rather than the count being forced.
