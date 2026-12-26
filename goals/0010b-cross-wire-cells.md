# 0010b - Cross-wire cells: Chat to Responses/Messages, Responses to Messages, Messages wire translated tier

Status: Provisional (2026-12-26, contract lane r2 fix after review r2; split from 0010 at `72de82de`).
Activation: refine against 0010a merged first. The E/F mappings below are ghcp-only (ghc-proxy has no Chat -> Responses
or Responses -> Messages cell, and no Chat client -> Messages-only cell), so the row-per-fixture tables, final counts
and mutation ids are pinned in the Ready contract written after 0010a lands.
Prerequisite: 0009 merged on `main` (`fa372972`), and 0010a merged.
Design: [canonical-ir](../docs/design/canonical-ir.md) sections 1-7 (3 x 3 combinations, adapter seams, IR, selection,
wire paragraphs, stream pipeline, fixtures); [parity-matrix](../docs/design/parity-matrix.md) rows 89-90 and the delta
rows `cross-wire-reach`, `overload-fallback-cross-wire-pending`, `chat-token-field`, `deprecated-dropped`, `legacy-upgrade`.
Bound to 0010a: this goal extends the `WireSelectionOptions` record (adding `CrossWireReach`) and the selector ladder,
consumes 0010a's IR additions (`ConversationRole.Developer`, `RefusalPart`/`RefusalDelta`/`PhaseChanged`,
`StrictCarried`, `ToolCallPart.Namespace`/`ArgumentsText`, `ConversationRequest.ParallelToolCalls`,
`ConversationTurn/Response.Phase`), `OpenAiResponsesRequestDecoder`/`OpenAiResponsesResponseEncoder`/
`OpenAiResponsesStreamEncoder`/`OpenAiResponsesBridgeContext`, the IR-driven `CopilotChatRequestEncoder` and the Chat
wire bridge decode entry (`CopilotChatBridgeDecoder`) with its refusal/phase parsing. 0010a adds no
`FunctionTool.Namespace` member (namespace lives in `OpenAiResponsesBridgeContext`); 0010b adds one only if its
activated contract names a consumer. It does not reimplement any of them; it adds the cross-wire branches, the Chat
client codecs, the Messages wire translated tier and the cross-wire mappings.

## Intended advance

A Chat Completions client reaches a Responses-only or Messages-only model by default (delta D6, ghcp-only
`crossWireReach`, default true; `false` restores pre-0010 Chat passthrough), and a Responses client reaches a
Messages-only model by default. All nine client protocol x upstream wire cells are then served; ghc-proxy serves 6 of 9.
This adds the Chat `ConversationRequest` decoder and the Chat response/stream client encoders that `OpenAiChatProtocol`
still lacks, and the Messages wire request encoder and response/SSE decoders that 0009 left out
(`CopilotMessagesWire` has only its native patch plan, frame writer and adapter today). Usage maps between the three
accounting models as `CrossWireUsage` pins. No wire adapter is added (count stays 3 + 3).

## Provisional contract

1. **Boundary and prerequisites.** Base is `main` after 0010a merges (0009/PR #34 is on `main` at `fa372972`; the
   rebase onto `fa372972` resolves the `docs/design.md` conflict that keeps the 0009 Done row next to the 0010a/0010b
   rows). The 0009 surface
   0010b edits is only `CopilotResponsesRequestEncoder` (`parallel_tool_calls` line `:103` and
   `WriteFunctionTool` strict handling `:46-49` as verified on PR #34 head `14e274ff`; verify the exact lines on the
   merged `fa372972` tree),
   so Chat -> Responses reuses 0009's `CopilotResponsesAdapter.Encode` + `BuildTranslated` with no second Responses
   shaping path. 0009 fixtures stay byte-identical: `ParallelToolCalls` is null and `StrictCarried` is false for
   Messages -> Responses, so `parallel_tool_calls` still writes `true` and `tools[*].strict` is still counted and
   dropped (`ignored-fields-counted.effects.json` stays `lossy_field_ignored:tools[*].strict: 2`). The byte-identity
   claim depends on the bytes PR #34 delivers; the implementation verifies the 0009 fixture set on the merged tree
   before editing.
2. **Observable pass condition.**
   - **Config and selection.** New ghcp-only key `crossWireReach` (boolean, default **true**): owner `"0010b"`,
     `AppliedInThisBuild: true`, in `GhcpConfigKeyRegistry`, `GhcpConfigFile`, `GhcpRuntimeOptions` and
     `GhcpOptionsResolver`; `GhcpConfigResilienceTests.EveryTypedKeyRoundTripsIntoItsProperty` gains the key in its
     JSON and `Check` list. `WireSelectionOptions` gains `CrossWireReach = true` (3-arg `Select` keeps production
     defaults). Ladder changes: Chat client image-only stays 400; a Chat client whose catalogue model does not
     advertise `/chat/completions` and is not unknown/empty-endpoint resolves: if `CrossWireReach` and advertises
     `/responses` -> translated `CopilotResponses`; else if `CrossWireReach` and advertises `/v1/messages` -> translated
     `CopilotMessages`; else passthrough `CopilotChat`; a Responses client that does not advertise `/responses`, did not
     take the bridge (`responsesChatCompletionsFallback` false or no `/chat/completions`), and has `CrossWireReach=true`
     and advertises `/v1/messages` -> translated `CopilotMessages`; otherwise 400. When both chat and messages are
     advertised and the Responses bridge is on, the bridge precedes the Messages cell (`0010a` scope A precedence). A
     model advertising both responses and messages but not chat takes `/responses` first for a Chat client (`responses`
     before `messages` order). `CrossWireSelectionConfig` (5 cases): `defaults-cross-wire-on` (through
     `GhcpOptionsResolver`), `cross-wire-off-chat-responses`, `cross-wire-off-chat-messages`,
     `cross-wire-off-responses-messages`, `fallback-precedence-chat-messages-model`. 0010a's `ThreeByThreeMatrix`
     (18 cases) keeps its threshold; the six cases for `chat-messages-*`, `chat-responses-*` and
     `responses-messages-*` are updated in place, and `Fixtures/ResponsesChatBridge/selection.oracle.json` plus the
     0010a probe-manifest entry that sha-claims it are re-recorded as a named inherited pin (section "Pins moved"
     below; 0009's 0007a selection-manifest precedent).
   - **Chat client cells (E).** `OpenAiChatRequestDecoder` (validated Chat JSON + `ModelProfile` +
     `ConversationClientContext` -> `ConversationRequest`): `messages` (system/developer/user/assistant/tool; string or
     array content; `text`/`image_url{url,detail}` parts; assistant `tool_calls` with `ArgumentsText` = source string
     verbatim; tool messages `tool_call_id`), `tools` (function; `strict` carried with `StrictCarried=true`),
     `tool_choice` (string or `{type:"function",function:{name}}`), `max_completion_tokens` (absent/null -> null),
     `temperature`, `top_p`, `stop`, `stream`, `stream_options.include_usage`, `response_format`
     (`TextFormat`/`JsonObjectFormat`/`JsonSchemaFormat`), `reasoning_effort`, `thinking_budget`, `user`,
     `parallel_tool_calls`, and the sampling fields pinned below; unknown fields become `ConversationExtension`s.
     **The decoder owns the Chat legacy upgrade** (canonical-ir.md section 4; not the 0005 passthrough op 0, which does
     not run on a translated path): `max_tokens` -> `max_completion_tokens`, `functions` -> `tools`,
     `function_call` -> `tool_choice`, assistant `function_call` + following `role:"function"` messages ->
     assistant `tool_calls` / `role:"tool"` with scanner `call_fn_<turn>` ids (LIFO pairing), an orphan `function`
     message -> `400 invalid_request_error` with the 0005 code/message; effects `deprecated_field_upgraded:<field>`.
     **Neutral sampling values are dropped with `lossy_field_ignored:<path>`** and non-neutral values are 400
     `translation_error`: neutral set `n == 1`, `frequency_penalty == 0`, `presence_penalty == 0`, `logprobs == false`,
     `top_logprobs == 0`, `logit_bias == {}`; non-neutral `n != 1` -> `unsupported_n`; nonzero penalty or non-empty
     `logit_bias` -> `unsupported_sampling`; `logprobs:true` or `top_logprobs > 0` -> `unsupported_logprobs`; non-null
     `seed` -> `unsupported_seed`. The same set applies to both Chat client cells (`ChatToResponses`, `ChatToMessages`).
     `OpenAiChatResponseEncoder`/`OpenAiChatStreamEncoder` (IR -> Chat JSON/SSE): OpenAI Chat allowlist from
     `CopilotChatResponseFields`/`CopilotChatResponseShaper` (`id`, `object:"chat.completion"|"chat.completion.chunk"`,
     `created`, `model`, `system_fingerprint`, `usage` with `prompt_tokens`/`completion_tokens`/`total_tokens`/
     `prompt_tokens_details.cached_tokens`/`completion_tokens_details.reasoning_tokens`,
     `choices[{index,finish_reason,message|delta}]`, `message/delta{role,content,reasoning_text,tool_calls,refusal?}`);
     `refusal` is emitted only when a `RefusalPart` exists. Stop-reason map: `EndTurn` -> `stop`, `MaxTokens` ->
     `length`, `ToolUse` -> `tool_calls`, `ContentFilter` -> `content_filter`, `Refusal` -> `stop` with the refusal
     content, `StopSequence` -> `stop`, `Incomplete(MaxTokens)` -> `length`, other `Incomplete`/`None`/`Unmapped` ->
     `stop`, `Failed` -> error envelope/frame (no 200 success). Stream: `role:"assistant"` first delta, content deltas,
     `reasoning_text` deltas, tool_call deltas with `index`/`id`/`type`/`function{name,arguments}`, final chunk with
     `finish_reason`, usage chunk with `choices:[]` + `usage` when `stream_options.include_usage` was requested, then
     `data: [DONE]`; `KeepAlive` emits no Chat frame.
   - **Chat -> Responses (`ChatToResponses`).** Request: decode via `OpenAiChatRequestDecoder`, encode via 0009
     `CopilotResponsesAdapter.Encode` + `BuildTranslated` (the two 0009 encoder edits above: `parallel_tool_calls` ->
     `ParallelToolCalls ?? true`; `WriteFunctionTool` writes `strict` when `Strict is not null && StrictCarried` and
     otherwise counts+drops as 0009 does). Mapping: `model` resolved; `messages` -> `input` items; `temperature`;
     `top_p`; `max_completion_tokens` -> `max_output_tokens` (present value; absent/null -> `max_output_tokens: null`,
     the 0009 encoder's `WriteNumberOrNull`); `stream`; `tools` (function tools, schema normalized by the Responses
     wire's scoped annotation rule; `strict` written when non-null); `tool_choice` (`none`/`auto`/`required`/named
     function -> `{type:"function",name}`); `parallel_tool_calls` -> top-level `parallel_tool_calls`;
     `response_format` -> `text.format` (`json_schema` with `name`/`schema`/`description`/`strict`; `json_object`;
     `text` omitted); `reasoning_effort` -> `reasoning.effort` (0009 clamp and `reasoning.summary` rules); `user` -> IR
     `Metadata.User` (0009 `safety_identifier`/`prompt_cache_key` split; a `User` value matching neither pattern is
     counted `lossy_field_ignored:user`; `metadata` is written only when the IR carries it). Rejected before dispatch
     (400 `translation_error`, code, no `param`): `stop` (`unsupported_stop_sequences`, `Chat stop cannot be forwarded
     through the Responses execution path.`), non-neutral `n` (`unsupported_n`), non-neutral penalties/logit_bias
     (`unsupported_sampling`), non-neutral logprobs (`unsupported_logprobs`), `seed` (`unsupported_seed`); remote
     `image_url` `http(s)://` -> `400 invalid_request_error`, `param:"messages[i].content[j].image_url"`,
     `code:"unsupported_input_image_remote_url"`, the 0008 remote-image message; a `data:` URL becomes a Responses
     input image. 49 cases: 27 request (`minimal-text`, `system-developer-user-assistant`, `tool-calling-function-tools`,
     `tool-choice-named`, `tool-choice-required`, `tool-choice-none`, `parallel-tool-calls`, `image-data-url`,
     `image-remote-url-400`, `tool-result-and-tool-call-history`, `max-completion-tokens-to-max-output-tokens`,
     `max-completion-tokens-absent`, `temperature-top-p`, `stop-400`, `response-format-json-schema`,
     `response-format-json-object`, `response-format-description-strict`, `reasoning-effort`, `user-and-metadata`,
     `legacy-max-tokens-upgraded`, `legacy-functions-upgraded`, `legacy-assistant-function-call-upgraded`,
     `legacy-role-function-upgraded`, `n-400`, `penalties-logprobs-logit-bias-seed-400`,
     `neutral-sampling-values-dropped`, `unknown-field-lossy-counted`), 12 response (`non-stream-text`,
     `non-stream-tool-calls`, `non-stream-reasoning-text`, `non-stream-refusal`, `finish-stop`, `finish-length`,
     `finish-tool-calls`, `finish-content-filter`, `finish-failed-error`, `usage-mapping`, `envelope-fields`,
     `upstream-invalid-json-500`), 10 stream (`stream-text-deltas`, `stream-reasoning-deltas`, `stream-tool-args`,
     `stream-refusal-delta`, `stream-usage-tail`, `stream-done-marker`, `stream-length-incomplete`,
     `stream-failed-error`, `stream-keepalive-ignored`, `stream-upstream-error`).
   - **Chat -> Messages (`ChatToMessages`).** `OpenAiChatRequestDecoder` -> `CopilotMessagesRequestEncoder`: system and
     developer messages join top-level `system` (text blocks in order; a non-text part -> 400
     `unsupported_input_content`); user/assistant messages keep role and blocks; `text` -> `{type:"text",text}`;
     `image_url` data URL -> `{type:"image",source:{type:"base64",media_type,data}}`; remote `http(s)` URL -> 400
     `unsupported_input_image`; assistant `tool_calls` -> `tool_use` blocks with `input` parsed from `ArgumentsJson`;
     tool messages -> `user` message with `tool_result` blocks. `max_tokens` (required): Chat `max_completion_tokens`;
     absent/null -> catalog `limits.max_output_tokens` when positive else 400 `unsupported_max_tokens`; above the
     advertised limit -> `CopilotMessagesPatchPlan.ClampNumber` op 7 (clamp, effect `messages.output_tokens_lowered`).
     `tools` -> Anthropic `{name,description?,input_schema}` (Chat schema verbatim; `strict:true` -> 400
     `unsupported_tool_strict`; `strict:false`/absent omitted, no lossy); `tool_choice` mapping (`auto`/`none`/
     `required`->`any`/named->`tool`); `parallel_tool_calls:false` -> `disable_parallel_tool_use:true` on the mapped
     choice (or `{type:"auto",disable_parallel_tool_use:true}` when absent); `true` -> omit. `stop` -> `stop_sequences`;
     `temperature`/`top_p`; `stream`; neutral/non-neutral sampling as E; `reasoning_effort` -> `output_config.effort`
     (`low`/`medium`/`high` as-is, `xhigh`/`max` pass, `minimal`/`none` -> 400 `unsupported_reasoning_effort`);
     `thinking_budget` -> `thinking:{type:"enabled",budget_tokens:n}` when > 0; `response_format.json_schema` ->
     `output_config.format:{type:"json_schema",schema}` with `name` dropped, `description`/`strict` present -> 400
     `unsupported_structured_output`, `json_object` -> 400 `unsupported_structured_output`, `text` -> none; `user` ->
     `metadata.user_id`; `stream_options` -> lossy `lossy_field_ignored:stream_options`. Headers:
     `InitiatorResolution.BuildMessagesHeaders` exactly as native Messages (`X-Initiator: agent` always, no
     `anthropic-version`, no `anthropic-beta` from a Chat client, shared context headers, static profile headers).
     33 cases: 23 request (the 20 of the former 0010 E list plus `legacy-assistant-function-call-upgraded`,
     `legacy-role-function-upgraded`, `neutral-sampling-values-dropped`), 5 response (`non-stream-text`,
     `non-stream-thinking`, `non-stream-tool-use`, `stop-reasons`, `usage-mapping`), 5 stream (`stream-text`,
     `stream-thinking`, `stream-tool-use`, `stream-usage-and-stop`, `stream-error-event`).
   - **Messages wire translated tier (F).** `CopilotMessagesWire` gains `CopilotMessagesRequestEncoder`,
     `CopilotMessagesResponseDecoder` and `CopilotMessagesSseDecoder`; `CopilotMessagesAdapter` gains
     `Encode(ConversationRequest, ModelProfile)` and the decoders. The translated request is clean Messages JSON from
     the encoder; native `CopilotMessagesPatchPlan` ops do not run except the `max_tokens` ceiling clamp (above); no
     native client-facing sanitizer mutates it. Headers `BuildMessagesHeaders` (`X-Initiator: agent` always).
     `CopilotMessagesResponseDecoder`: `id`, `model`, content blocks (`text` -> TextPart, `tool_use` -> ToolCallPart with
     `ArgumentsJson`, `thinking`/`redacted_thinking` -> ReasoningPart with 0009's carrier codec when signed,
     image/tool_result blocks -> pinned flatten rules), stop reasons (`end_turn` -> EndTurn, `max_tokens` -> MaxTokens,
     `stop_sequence` -> StopSequence, `tool_use` -> ToolUse, `pause_turn` -> PauseTurn, `refusal` -> Refusal,
     `model_context_window_exceeded` -> Incomplete, unknown -> Unmapped), usage (`input_tokens`, `output_tokens`,
     `cache_read_input_tokens`, `cache_creation_input_tokens`). `CopilotMessagesSseDecoder`: `message_start` ->
     ResponseStarted + usage, `content_block_start` (text/tool_use/thinking -> PartStarted), `content_block_delta`
     (`text_delta`, `input_json_delta`, `thinking_delta`, `signature_delta`), `content_block_stop` -> PartCompleted,
     `message_delta` -> UsageUpdated + ResponseCompleted data, `message_stop` -> ResponseCompleted, `ping` ->
     KeepAlive, `error` -> `StreamFailed(ProxyErrorKind.TranslationFailure, 502, message, Code:error.type)`, client
     abort no frame. Client stop-reason mapping from this wire: for the Chat client, `MaxTokens` -> `length`,
     `ContentFilter` -> `content_filter`, `Refusal` -> `stop` (text carried; the Messages wire carries no refusal
     part), `PauseTurn` -> `stop`, others as the Chat map in E; for the Responses client, `MaxTokens` and `Incomplete`
     -> `incomplete_details:{reason:"max_output_tokens"}`, `ContentFilter` -> `{reason:"content_filter"}`,
     `EndTurn`/`StopSequence`/`ToolUse`/`PauseTurn`/`Refusal` -> `completed` (`PauseTurn` and `Refusal` complete with
     the decoded text; `Refusal` is not turned into a `content_filter` incomplete status).
   - **Responses -> Messages (`ResponsesToMessages`).** Request: 0010a's `OpenAiResponsesRequestDecoder` (same decoder
     without the Chat capability checks; it applies the shared payload-intent checks) -> `CopilotMessagesRequestEncoder`
     (E rules for `max_tokens`, tools, tool_choice, system, blocks, response_format, reasoning, headers), mapping
     `ConversationTranslationException` to the `UpstreamWire.CopilotMessages` texts. Shared payload-intent rejections
     use the same codes/messages as 0010a R1 for unknown payload key, `background`, `conversation`/
     `previous_response_id`, `max_tool_calls`, `safety_identifier`, `prompt_cache_options`, `prompt_cache_retention`,
     `truncation:auto`, non-empty `context_management`, `service_tier`, `compaction`, `item_reference`, hosted input
     items, input files, encrypted reasoning, `prompt` (`unsupported_prompt`, message `Server-side prompt templates are
     not resolved by the Messages bridge.`), `top_k` (validator-first); `store !== false` is the same
     `invalid_request_error` with `param:"store"`, `code:"unsupported_responses_state"` and message `store defaults to
     true and requires the local Responses emulator; set store=false for stateless Messages translation.`. Mapping:
     `instructions` -> top-level `system`; `input` message/tool items -> Messages messages; `input_image`: data URL ->
     base64 image block, HTTP(S) URL -> 400 `unsupported_input_image` (Messages wire images are base64, 0006),
     `file_id` -> 400 `unsupported_input_file`; `tools` function -> Messages tools with the same alias registry as the
     bridge (custom `{input}` tools -> function tools; hosted tools -> `unsupported_hosted_tool`); `tool_choice` as E;
     `parallel_tool_calls` -> `disable_parallel_tool_use` as E; `max_output_tokens` -> `max_tokens` (present value,
     absent -> catalog limit, clamp; null -> 400/omitted per the E max_tokens rule); `temperature`/`top_p` as E;
     `reasoning.effort` clamp+validate as the bridge -> `output_config.effort`; `text.format` `json_schema` ->
     `output_config.format` with `name` dropped (`description`/`strict` -> 400 `unsupported_structured_output`),
     `json_object` -> 400 `unsupported_structured_output`; `user` -> `metadata.user_id`; `metadata` echoed only; `stream`
     -> `stream`; `include`/`text.verbosity`/reasoning summary/client_metadata/prompt_cache_key lossy rows as 0010a R1.
     Response: Messages decoders -> IR -> 0010a's `OpenAiResponsesResponseEncoder`/`StreamEncoder` (the responses-client
     output contract, no Chat-only strict checks; stop mapping above; usage per `CrossWireUsage`; envelope from
     `OpenAiResponsesBridgeContext`; generated `resp_`/`msg_`/`fc_` ids and sequence numbers; `error` +
     `response.failed` on failure). Request-dependent tool_choice/parallel validation is performed in the Responses
     encoder against the decoded request's choices (the rule 0010a scope D states for the bridge; the wire encoders
     stay IR-driven and read no client protocol). 26 cases: 16 request (`minimal-text`, `instructions-system`,
     `tool-calling-tools`, `tool-choice-mapping`, `tool-result-history`, `image-data-url`,
     `max-output-tokens-to-max-tokens`, `max-output-tokens-absent-default`, `response-format-json-schema`,
     `response-format-json-object-400`, `reasoning-effort`, `store-not-false-400`, `prompt-cache-retention-400`,
     `hosted-item-400`, `unknown-field-400`, `tool-namespace-alias`), 5 response (`non-stream-text`,
     `non-stream-tool-call`, `non-stream-thinking`, `stop-reasons`, `usage-mapping`), 5 stream (`stream-text`,
     `stream-thinking`, `stream-tool-use`, `stream-usage-stop`, `stream-error`).
   - **CrossWireUsage (8 cases).** Four translated directions, non-stream and stream each, upstream usage -> client
     usage: (1) Chat -> Responses (Responses wire -> Chat client): `prompt_tokens = input_tokens` (omitted when absent),
     `completion_tokens = output_tokens` (omitted when absent), `total_tokens = total_tokens ?? input_tokens +
     output_tokens`, `prompt_tokens_details.cached_tokens = input_tokens_details.cached_tokens` when reported,
     `completion_tokens_details.reasoning_tokens = output_tokens_details.reasoning_tokens` when reported; a Responses
     stream carrying usage only in `response.completed` holds it until the final Chat chunk/`[DONE]` (canonical-ir
     section 6). (2) Chat -> Messages (Messages wire -> Chat client): `prompt_tokens = input_tokens +
     cache_read_input_tokens + cache_creation_input_tokens` (missing components 0), `prompt_tokens_details.cached_tokens
     = cache_read_input_tokens` when reported, `completion_tokens = output_tokens` (omitted when absent),
     `total_tokens = prompt_tokens + completion_tokens`; no `completion_tokens_details.reasoning_tokens`; absent
     Messages usage yields `usage` absent. (3) Responses -> Chat (Chat wire -> Responses client, 0010a's bridge
     `parseUpstreamUsage` rule): `input_tokens = prompt_tokens`, `output_tokens = completion_tokens` when present,
     `total_tokens = total_tokens`, `input_tokens_details.cached_tokens = prompt_tokens_details.cached_tokens` when
     reported, `output_tokens_details.reasoning_tokens = completion_tokens_details.reasoning_tokens` when reported;
     absent/null `prompt_tokens` or `total_tokens` -> `usage:null`. (4) Responses -> Messages (Messages wire ->
     Responses client): `input_tokens = input_tokens + cache_read_input_tokens + cache_creation_input_tokens`,
     `input_tokens_details.cached_tokens = cache_read_input_tokens` when reported, `output_tokens = output_tokens`,
     `total_tokens = input_tokens + output_tokens`; no `output_tokens_details.reasoning_tokens`.
3. **Judging artifact.** `dotnet fsi build.fsx gate --json artifacts/0010b/gate.json`; TRX counts via
   `dotnet fsi build.fsx trx-counts --capture --trx artifacts/counts/0010b --thresholds
   docs/evidence/0010b-cross-wire-cells/count-thresholds.json`; `evidence-guard` over
   `docs/evidence/0010b-cross-wire-cells.md`; R-SELFTEST as 0010a states (registered names via
   `self-test --filter N`; `--list-expected` reads 0007a's file and is not used; the
   `deprecated-field-guard.fail-fixture` plant is `.harness/fixtures/deprecated-field-guard/fail-fixture`, and the
   new `.out.*.json` fixture scan is proved by the gate's `deprecated-field-guard` check). `oracle-regen --check` is
   not run (it hard-codes the 0007a probes); generators are checked by `check-generators.ts`, the probe manifests and
   `CrossWireProvenance`.
4. **Provisional case counts (to be confirmed at activation).**

   | Class | Project | Threshold | Composition |
   |---|---|---|---|
   | `ThreeByThreeMatrix` | `Ghcp.CodecTests` | 18 | inherited from 0010a; six cross-wire cases updated in place |
   | `CrossWireSelectionConfig` | `Ghcp.CodecTests` | 5 | cross-wire defaults/off/precedence cases listed above |
   | `ChatToResponses` | `Ghcp.CodecTests` | 49 | 27 request + 12 response + 10 stream |
   | `ChatToMessages` | `Ghcp.CodecTests` | 33 | 23 request + 5 response + 5 stream |
   | `ResponsesToMessages` | `Ghcp.CodecTests` | 26 | 16 request + 5 response + 5 stream |
   | `CrossWireUsage` | `Ghcp.CodecTests` | 8 | the four directions, non-stream and stream |
   | `CrossWireProvenance` | `Ghcp.CodecTests` | 3 | fixture manifest; probes manifest; oracle/manifest sha256 claims |
   | `CrossWireThresholds` | `Ghcp.CodecTests` | 1 | committed thresholds equal the parsed contract |
   | `CrossWireMutationPlan` | `Ghcp.CodecTests` | 1 | every mutation row has an id and `caught` |
   | `CrossWireMatrixCoverage` | `Ghcp.CodecTests` | 3 | per-table row counts and fixture-to-row bijections as the activated row tables pin |
   | `CrossWireParity` | `Ghcp.HostTests` | 11 | default-config only: Chat -> Responses minimal/tool/stream (3), Chat -> Messages minimal/tool/stream (3), Responses -> Messages minimal/tool/stream (3), same-wire fallback for a translated Chat -> Responses source accepted, different-wire fallback rejected (2) |
   | `CrossWireReachOff` | `Ghcp.HostTests` | 3 | `crossWireReach=false`: Chat on a responses-only model stays Chat passthrough; Chat on a messages-only model stays Chat passthrough; Responses on a messages-only model returns 400 |

   Codec new-suite total 147 (129 new + the inherited `ThreeByThreeMatrix` 18); Host new-suite total 14. The numbers are
   provisional until the activated row tables are written.
5. **Test quality (provisional plan).** One mutation id per row, each `caught`; `not run` <= 10% (at most 1 of 10).
   Planned rows: `n001` remove the Chat-client `/responses` branch in `WireSelector.Select` (`ThreeByThreeMatrix`
   `chat-responses-*`); `n002` remove the Chat-client `/v1/messages` branch (`chat-messages-*`); `n003` default
   `crossWireReach` to `false` in `GhcpOptionsResolver` (`CrossWireSelectionConfig` `defaults-cross-wire-on`, through the
   resolver); `n004` skip the assistant `function_call` -> `tool_calls` upgrade in `OpenAiChatRequestDecoder`
   (`ChatToResponses` `legacy-assistant-function-call-upgraded`); `n005` reject neutral `n:1` instead of counting it
   (`ChatToResponses` `neutral-sampling-values-dropped`); `n006` hard-write `parallel_tool_calls: true` in
   `CopilotResponsesRequestEncoder` (`ChatToResponses` `parallel-tool-calls`); `n007` always drop `strict` in
   `CopilotResponsesRequestEncoder.WriteFunctionTool` (`ChatToResponses` `function-tool-strict-true`); `n008` write
   `max_completion_tokens` instead of `max_tokens` in `CopilotMessagesRequestEncoder` (`ChatToMessages`
   `max-completion-tokens-to-max-tokens`); `n009` stop mapping `cached_tokens` into the target usage details in the
   Chat -> Responses direction (`CrossWireUsage` `chat-to-responses-nonstream` only); `n010` map Messages `max_tokens`
   to EndTurn in
   `CopilotMessagesResponseDecoder` (`ResponsesToMessages` `stop-reasons`). Every mutated path is under `src/` or
   `.harness/`, one `<path>:<line>` change per id.
6. **Behavior must-fail (executable on the base = the 0010a merge commit).**
   - **Copied default-config Host tests (exact copy set).** Copy only
     `tests/Ghcp.HostTests/CrossWireParityTests.cs` and `tests/Ghcp.HostTests/Fixtures/CrossWire/` from the head onto
     the base tree. `CrossWireParityTests` uses only base-existing product/HostFixture surface (HTTP requests,
     `HostFixture.StartAsync()` defaults, `overloadFallbacks`, the base mock catalogue's `mock-responses-only` and
     `claude-sonnet-4.5`); it references no new option or product type, so it compiles on the base. Run
     `dotnet test tests/Ghcp.HostTests/Ghcp.HostTests.csproj -c Release -- --treenode-filter
     "/*/*/CrossWireParityTests*/*" --report-trx --report-trx-filename base-cross-wire.trx --results-directory
     artifacts/0010b/base`. On the base it fails with `Counters/@failed = 11` (the nine served-cell cases see the old
     Chat passthrough or the old 400, and the two fallback cases see the old behavior); the listed display names are
     the 11 parameterless test method names of the class (recorded from the base TRX at activation). On the head the
     same command exits 0 with `@total = 11`, `@failed = 0`. `CrossWireReachOffTests` (3 cases) references the
     head-only `HostFixture` `crossWireReach` parameter and is **not** copied.
   - **Codec zero-match filters.** On the base (new classes absent) each exits 8 (no TRX / zero tests); on the head
     each exits 0 with its threshold total and `@failed = 0`: `CrossWireSelectionConfig` 5, `ChatToResponses` 49,
     `ChatToMessages` 33, `ResponsesToMessages` 26, `CrossWireUsage` 8, `CrossWireProvenance` 3. Commands as in 0010a's
     base-red clause with `artifacts/0010b/base`.
   - **Smoke JSON red.** Base smoke JSON has none of `cross-wire-chat-responses`, `cross-wire-chat-messages`,
     `cross-wire-responses-messages`; head has all three at `pass` from
     `docs/evidence/0010b-cross-wire-cells/smoke-expected.json`.
   - Environment as 0010a: `NuGetAudit=false`, `CI` unset, `DOTNET_CLI_TELEMETRY_OPTOUT=1`,
     `TESTINGPLATFORM_TELEMETRY_OPTOUT=1`.
7. **Mock, smoke and fixture pins (section H of the activated contract).**
   - **Mock `gpt-4.1` pin (P0-1).** Add `/chat/completions` to the mock catalogue's `gpt-4.1` entry so it advertises
     chat + responses (the shape the 0012 probe uses, `RecoveryRouteProbe.cs:28`). Reason: the S1/S2 Chat baseline and
     every default Chat test send `gpt-4.1` (`bench/scenarios/s1/request.json`, `s2/request.json`,
     `bench/scenarios/scenarios.json` `upstream_wire: copilot-chat`); without the endpoint `crossWireReach=true` would
     reroute that baseline to `/responses` and break `ChatForwardingTests.NonStreamForwardingIsByteEqual` and its
     capture cases, `SmokeChat.fs:88-92` and `Smoke.fs:58-67,105-111,212-248,375-376`, `bench macro` S1
     (`BenchMacro.fs:129-158`, decision 13 equivalence), `BannerDrainTests`, `EditorVersionHeaderTests`,
     `EnvProxyTests`, `GhcpCliTests`, `MockCredentialsTests`, `ProxyCredentialTests`, `UpstreamTransportFixture` users,
     and `WireSelectorTests.MessagesOnlyCatalogModelDoesNotSwitchChatClientToAnotherWire`. Editing bench scenarios is
     out of scope. 0008 Responses cases on `gpt-4.1` are unaffected (`/responses` step precedes the cross-wire steps).
     The new Chat cross-wire cells use `mock-responses-only` (Responses cell) and `claude-sonnet-4.5` (Messages cell),
     never `gpt-4.1`.
   - **`WireSelectorTests` pin.** `MessagesOnlyCatalogModelDoesNotSwitchChatClientToAnotherWire`
     (`WireSelectorTests.cs:157-164`) calls 3-arg `Select` on a Messages-only model for a Chat client; under
     `CrossWireReach=true` that is the translated Messages cell. Update that test to pass
     `new WireSelectionOptions(CrossWireReach: false)` (keeps the pre-0010 assertion for the disabled key); the enabled
     behavior is pinned by `ThreeByThreeMatrix chat-messages-*` and `CrossWireSelectionConfig`. The test name is kept
     (0007a frozen `m003` logs cite it).
   - **0008 fixture and Host pins (listed, no evidence/fixture edit).**
     `CopilotResponsesWireRequestTests.RequestFixtureMatchesOracle` (`:53-63`) calls
     `WireSelector.Select(ClientProtocol.OpenAiResponses, ...)` for the 0008 `messages-only.*` fixture and currently
     expects the 400 oracle. Under `CrossWireReach=true` a messages-only model selects translated `CopilotMessages`;
     the test passes `new WireSelectionOptions(ResponsesChatCompletionsFallback: false, CrossWireReach: false)` for
     that fixture suite so the 400 oracle stays truthful; no 0008 fixture, manifest or evidence file is edited.
     `ResponsesParityTests.UnknownAndEndpointUnsupportedModelsReturn400` (`:590-626`) loops `claude-sonnet-5`
     (chat-only) and `claude-sonnet-4.5` (messages-only) expecting 400; the chat-only and unknown-model assertions
     stay, and the `claude-sonnet-4.5` messages-only assertion moves to `CrossWireParity` (the test name stays).
     0010a's `BridgeSelectionConfig` (`defaults`, `fallback-on-chat-only-served`, `fallback-on-chat-and-messages-served`,
     `fallback-on-no-supported-endpoint-400`, `fallback-on-responses-capable-passthrough`), `ResponsesChatBridgeParity`
     and `ResponsesChatBridgeConfigTests` stay green with no edit: the two flag-off / key-absent 400 Host cases
     (`ResponsesChatBridgeParity`'s flag-off case and
     `ResponsesChatBridgeConfigTests.ConfigFileFlagAbsentKeepsTheResponses400`) run on chat-only `claude-sonnet-5`
     (no upstream call, capture count 0), so they stay 400 under this goal's Responses -> Messages branch; the flag-on
     cases use `claude-haiku-4.5`, and the bridge precedes the Messages cell (`0010a` scope A precedence), so they
     stay served by the bridge. Only `ThreeByThreeMatrix`'s six cross-wire cases are updated as stated above.
     `claude-sonnet-5` stays the chat-only model in the other catalogue assertions.
     The 0012 overload oracle and `OverloadFallbackEligibilityTests` stay green with no edit because a Chat passthrough
     source keeps its pre-0010 fallback rule (no selection check); only translated sources use same-wire selection.
   - **Failure-control start check.** Before code, enumerate every Chat-client request in `tests/`, `.harness/` and
     `bench/` whose model is catalogue-known without `/chat/completions`; a non-empty list that is not in this pin list
     stops the run. (At contract authoring the only such Chat-client baseline requests are the `gpt-4.1` S1/S2 cases
     covered above; Messages-client, Responses-client and codec-only fixtures are not Chat-client requests.)
   - **Mock `/v1/messages` model-keyed scenario selection** so `claude-sonnet-4.5` Chat/Responses cross-wire Host and
     smoke cases get their scripted Messages body (same pattern as `MockEndpointMap.Responses.cs:57-62`); no new
     endpoint.
   - **Naming-guard roots:** add `tests/Ghcp.CodecTests/Fixtures/CrossWire` and `tests/Ghcp.HostTests/Fixtures/CrossWire`
     to `NamingGuard.fs crossSliceFixtures`; `HostTestTimeoutPolicyTests.OtherChangedTests` gains `CrossWireParityTests`
     and `CrossWireReachOffTests`; `GhcpConfigResilienceTests` gains `crossWireReach`; `ci.yml` gains the 0010b
     `trx-counts --capture` step; `SmokeChat.fs` gains the three cross-wire smoke cases with their own
     `docs/evidence/0010b-cross-wire-cells/smoke-expected.json`.
   - **Harness restraint:** own `artifacts/counts/0010b`, own `docs/evidence/0010b-cross-wire-cells/probes/`, own
     `EvidenceRoot`; no `evidence-clauses` receipt, no `--goal`, no new guard or package, no edit to 0007a/0007c/0007d/
     0009/0010a evidence, threshold file, filter constant or self-test name, **except** the named re-record of 0010a's
     `Fixtures/ResponsesChatBridge/selection.oracle.json` and the 0010a probe-manifest entry that sha-claims it (below).
   - **Inherited 0010a selection pin (named re-record).** `ThreeByThreeMatrix` is unchanged, its threshold stays 18,
     and the six cross-wire rows (`chat-messages-*`, `chat-responses-*`, `responses-messages-*`) in
     `tests/Ghcp.CodecTests/Fixtures/ResponsesChatBridge/selection.oracle.json` are updated in place to the 0010b
     state. The oracle's sha256 changes, so the 0010a probe manifest entry claiming it is re-recorded in the same PR
     (and 0010a's `ResponsesChatBridgeProvenanceTests` stays green against the re-recorded manifest). This is the only
     permitted 0010a evidence edit and follows 0009's re-record of 0007a's `generate-selection.manifest.json`.
   - **`HostFixture.cs`:** 0010a already added the `responsesChatCompletionsFallback` parameter; 0010b adds
     `crossWireReach` (shared test infrastructure, default true) for `CrossWireReachOffTests`.
8. **Out of scope.** No change to 0010a's bridge behavior, 0009's Messages <-> Responses cells, native passthrough
   shaping except the `WireSelectorTests` and matrix expectation pins above; no cross-wire overload fallback or routing
   policies (0011); no emulator state (0015); no corpus (0007b); no benchmark work (0022-0024); no new slice, guard,
   package or adapter pair; no deleted-shim revival.
9. **Size (placeholder estimate only; NOT a claimed figure — re-cost at activation; may need its own split).**

   | Work | Hours |
   |---|---|
   | A': `crossWireReach` key/options/resolver, selector cross-wire branches, matrix expectation update, runner dispatcher, overload eligibility for translated Chat sources (passthrough Chat source unchanged), mock `gpt-4.1` pin, `WireSelectorTests` pin, start check | 1.5 |
   | B': 0009 request-encoder edits (`parallel_tool_calls ?? true`, `StrictCarried` strict carriage), Messages wire codec scaffolding, Chat policy | 0.75 |
   | E: Chat client cells (Chat decoder incl. legacy upgrade and neutral sampling, Chat response/stream encoders, Chat -> Responses 49 + Chat -> Messages 33) | 3.5 |
   | F: Messages wire translated tier + Responses -> Messages 26 + CrossWireUsage 8 | 2.5 |
   | G': fixtures, probes/manifests, mock/smoke, Host parity classes, R-COUNTS/provenance/thresholds/mutation-plan/matrix-coverage tests | 1.25 |
   | H': mutations (10 ids with logs), design edits, CI step, green gate/AOT/smoke, evidence assembly | 0.75 |
   | **Total** | **10.25** |

   Single PR, mergeable alone after 0010a. The 10.25 h above is a placeholder on the r1 split basis, not a credible
   claim: 0010a re-costed to 21.25 h for 249 bridge rows against the 0009 yardstick (22.0 h for 154 cases / 1,763
   reference lines), while 0010b carries 108 cross-wire mapping rows (49 + 33 + 26), 8 usage cases, 5 selection cases,
   14 Host cases, a Chat client request decoder and response/stream encoders, and an entire Messages-wire IR translated
   tier, all ghcp-only with no ghc-proxy oracle generator. Activation re-costs against the 0009 yardstick with
   itemized volume (reference lines, rows, fixture files, mutations); if the result exceeds 12 h, activation finds a
   clean split (two <= 12 h contracts, no dead code, no temporary pin) or requests an owner waiver/decision. Do not
   dispatch on 10.25 h.
10. **Design-doc edits at implementation.**
    - **canonical-ir.md:** section 1 combinations served 9 of 9 with the three default-on cells and `crossWireReach`;
      section 2 adapter table (Chat client decoder/response encoders, Messages wire encoder/response decoders; count
      stays 3 + 3; on the rebased `fa372972` tree this updates 0010a's retarget of `:52,65` again — 0010a owns the
      Responses decoder/encoders and custom-tool mapping, 0010b owns the Chat client decoder and Messages wire codecs);
      section 4 selection rules (the two Chat cross-wire steps, Responses -> Messages step, `crossWireReach`
      key, precedence, disabled behavior); section 5 Chat/Messages wire paragraphs (Chat client encoders; Messages IR
      encoder and decoders; `CopilotResponsesRequestEncoder` edits); section 6 stream pipeline (Chat client stream
      encoder, Messages SSE decoder, usage hold across directions); section 7 `Fixtures/CrossWire` roots; the
      round-trip bullet stays deferred to `0010c` (0010b does not claim it).
    - **parity-matrix.md:** row 90 goal `0010b` and status table row for a catalog-known Chat model without
      `/chat/completions` (ghc-proxy forwards; ghcp translates Responses or Messages when `crossWireReach=true`, Chat
      passthrough when false) and the Responses model-without-`/responses` row's Messages-only outcome (served when
      `crossWireReach=true`); delta `cross-wire-reach` (names the `crossWireReach` key, default true, the three cells,
      disabled behavior); delta `overload-fallback-cross-wire-pending` (adds the translated Chat source and Messages
      wire target; 0011 removes); Config table row for `crossWireReach` (ghcp-only, default true); `chat-token-field`
      (Chat -> Messages `max_tokens` mapping); `legacy-upgrade` (Chat decoder owns the upgrade on translated paths);
      status `Translation failure` row unchanged (0010a's bridge carve-out already present).
    - **slice-map.md + `.harness/slice-dependencies.txt`:** new edges for `OpenAiChatProtocol`/`CopilotMessagesWire`
      (e.g. `OpenAiChatProtocol -> ModelResolution`, `CopilotMessagesWire -> ModelResolution`); no new slice.
    - **design.md:** the 0010b row stays `Provisional` at activation; `Done` first word and table cell at merge;
      `0010b-cross-wire-cells` appended to `.harness/evidence-frozen.txt`.

## Refine before activation

- Write the full row-per-fixture tables for `ChatToResponses`, `ChatToMessages` and `ResponsesToMessages` against the
  merged 0010a surface; pin every fixture path and the exact counts/thresholds (the provisional numbers above).
- Verify the 0009 merge SHA, PR #34's final `CopilotResponsesRequestEncoder` bytes and that the 0009 fixture set is
  byte-identical with the two request-encoder edits.
- Re-run the Chat-model failure-control start check on the 0010a merge commit and record the final pin list in the
  activated section H.
- Record the base-red display names and counts from the base TRX for `CrossWireParityTests` (planned 11 failures).
- Fix the mutation table to one `<path>:<line>` per id with proof test display names.
- Re-cost the 10.25 h placeholder against the 0009 yardstick with itemized volume (reference lines, rows, fixture
  files, mutations); if > 12 h, find a clean split or request an owner waiver decision before activation.
- Confirm the named re-record of `Fixtures/ResponsesChatBridge/selection.oracle.json` and its 0010a probe-manifest
  entry in the same PR as the six matrix rows.
- If 0015 (emulator) lands before 0010b, honour the emulator `store` rule in the Responses -> Messages cell:
  `store:true` is accepted when the emulator is enabled, and the 400 `invalid_request_error` `param:"store"`
  `code:"unsupported_responses_state"` applies only with the emulator absent.
- Decide `FunctionTool.Namespace`: add it only if the activated row tables name a reader; otherwise namespace stays in
  `OpenAiResponsesBridgeContext` only.
