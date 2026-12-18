# 0005 - Chat Completions parity: passthrough-patched tier, Copilot chat shaping, ingest validation

Status: Done (2026-12-18, PR #15); was Ready (refined 2026-12-17; revised after contract review r1)
Prerequisite: [0004](0004-config-catalog-operator-routes.md) accepted (PR #9). Branch from `main` after #9 merges;
0002b (`ba31441`) and 0002c (mutation evidence guard) are on `main` before this goal merges. Not stacked on 0004c:
nothing here needs trust anchors or SOCKS. If 0004c or 0004b merge first, rebase onto them.
Expected rebase conflicts: `CopilotHeaders.cs` (0004b fills `editor-version`), the `harness-and-ci.md` smoke list,
the parity-matrix delta table (keep both sides' rows).
Design: [canonical-ir](../docs/design/canonical-ir.md) sections 3 (`ProxyError`), 4 (version table, deprecated-field
list), 5 (patch vocabulary, `CopilotChatWire`, `InitiatorResolution`), 7 (fixture layout);
[parity-matrix](../docs/design/parity-matrix.md) (chat rows, status table, deltas `chat-token-field`,
`legacy-upgrade`, `github-api-version`, `gpt5-shims`); [design.md](../docs/design.md) decisions 7, 15, 16;
[slice-map](../docs/design/slice-map.md); [harness-and-ci](../docs/design/harness-and-ci.md)
(`deprecated-field-guard`); [performance](../docs/design/performance.md) (`bench micro`, S1/S2).
Parity rows: chat request shaping; chat request defaults; chat response shaping; exact model lookup + dash/dot;
unknown-model forwarding; image-only reject; Copilot header profile + `X-Initiator` + subagent markers (chat);
legacy inbound fields (Chat); `chatCompletionsUseMaxCompletionTokens` (deleted shim).
Reference: ghc-proxy v0.12.6, `a2ace26` (read-only at `Q:/repos/ghc-proxy`; zod 4.6.7, Elysia 1.4.29):
- ingest: `src/ingest/validation/openai-chat.ts:16-140` (zod schema, `.loose()`; file is 146 lines),
  `src/ingest/validation/shared.ts:122-143,202-229` (details flattening and dedup, `Invalid request payload`
  envelope), `src/ingest/openai-chat.ts:7-17` (marker stripping at ingest);
- shaping: `src/adapters/openai-chat-adapter.ts` (`toConversation` `:162-198`, `sanitizeResponse` `:101-120`,
  `sanitizeChunk` `:122-144`, `buildCompletionOptions` `:146-159`), `src/core/capi/plan-builder.ts:26-348`,
  `src/core/capi/profile.ts:15-111`;
- headers: `src/core/capi/request-context.ts:23-93`, `src/core/capi/subagent-marker.ts:23-53,196-250,345-459`,
  `src/clients/api-config.ts:16-98`, `src/clients/copilot-client.ts:307-339`;
- route: `src/routes/chat-completions/{handler,strategy,strategy-registry}.ts` (defaults `handler.ts:40-47`),
  `src/pipeline/runner.ts:260-374`, `src/transform/{resolve-model,model-rewrite}.ts` (normalization
  `model-rewrite.ts:33-36,70-72`), `src/state/model-cache.ts:99-125` (dash/dot rule `:99-105`);
- delivery: `src/lib/execution-strategy.ts:31-144`, `src/lib/sse-adapter.ts:18-26`, Elysia 1.4.29
  `dist/utils.mjs` `sse()` (frame serialization) and `dist/compose.mjs:436-444` (body parser by content type),
  `fetch-event-stream` `esm/mod.js:34-75` (upstream SSE parsing);
- errors: `src/server.ts:129-212` (`localErrorType`, `toErrorResponse`), `src/lib/error.ts:202-268` (retry-after
  copy `:263-267`).

## Why

Since Goal 0001, chat requests are forwarded raw. Copilot therefore never sees the cache checkpoints, `X-Initiator`
or interaction headers that ghc-proxy sends. Premium-request accounting is wrong, and unsupported keys reach Copilot
unfiltered. This goal builds the passthrough-patched tier: `RequestFactsScanner` + `JsonStreamRewriter` + the closed
patch vocabulary. It expresses ghc-proxy's chat rebuild as `CopilotChatWire` patch ops, adds the chat ingest
validation, so a request ghc-proxy rejects is rejected locally with the same status, and upgrades every deprecated
Chat field (decision 15). The vocabulary and rewriter are reused unchanged by 0006 (Messages) and 0008 (Responses).

## Starting point (code after 0004)

- `GenerativePipelineRunner.ExecuteAsync` always picks `PassthroughDecision.ForForwardRaw(..., CopilotChat)` and copies
  request and response bytes. `PassthroughTier.PassthroughPatched` exists but is unused.
- `ChatCompletionsHandler` rents the request buffer and owns it (0001 staging; `RequestBufferLease` stays 0007).
- `ChatCompletionsErrorEncoder` writes `type: "error"` for every local error (0001 deferred note).
  `ProxyError` has no `param`, `code` or details. `ProxyErrorKind` has only `Internal` and `InvalidRequest`.
- `CopilotHeaders.Apply` sets the static profile with `x-github-api-version: 2025-04-01`. There is no `X-Initiator`, no
  interaction header and no vision flag.
- `CopilotModel` carries `id`, `vendor`, `name` and `supported_endpoints` only (no `capabilities.limits`).
  `ModelCatalog.FindByNormalizedId` exists (exact, then `.`->`-`). The mock's `/models`
  (`tools/Ghcp.MockUpstream/MockEndpointMap.cs:35-37`) has no `capabilities.limits` entry.
- `GenerativePipelineRunner.CopyDiagnosticHeaders` copies `retry-after`, `x-request-id`, `x-github-request-id` and
  `x-ratelimit-*` on every response. Its comment cites `src/lib/error.ts`, but ghc-proxy copies only `retry-after`,
  and only on errors (notes Q11). This goal fixes the comment (section E).
- `chatCompletionsUseMaxCompletionTokens` is a pending registry key owned by 0005 (`GhcpConfigKeyRegistry.cs:96`).
- `bench/Ghcp.Benchmarks` (net10.0) compiles `src/Ghcp/Kernel/Sse/*.cs` directly.
- Oracle probes of ghc-proxy's own functions (run 2026-12-17 under Bun 1.4.5, from a temp script importing
  `Q:/repos/ghc-proxy/src/...` read-only; command form under "Oracle fixtures") show behavior that canonical-ir.md
  section 5 does not describe yet. Each item is pinned below and fixed in the design doc by this goal:
  - A message whose content is `""` (any role, including `system` and `tool`) or `[]`, or whose text parts are all
    `""`, is **removed**, unless it carries non-empty `tool_calls`. This happens in the marker stripper, with or
    without a marker. A `user` message with `content: null` is removed too, by the rebuild. Other roles keep `null`.
  - `X-Parent-Agent-Id` and `X-Client-Machine-Id` are forwarded from the client headers.
  - A client `X-Interaction-Type: ""` suppresses the defaulted header, and the initiator comes from turn inference.
  - Response `delta.role` is dropped when falsy or `developer`. Non-stream `message.role` is never dropped.
  - Validation rejects any `top_k` key, `response_format` other than `json_object`, non-text and non-image content
    parts, and a `tool_choice` naming an undeclared tool. Each gets `400 invalid_request_error` with
    `param: "openai.chat"`. It also rejects `role: "function"`; ghcp upgrades it instead (op 0, decision 15).
  - A 2xx non-stream body without a `choices` key is treated as a stream by ghc-proxy and answered `200` with an
    empty body (reviewer probe `nochoices`, 2026-12-17). ghcp answers 500 (delta `chat-response-no-choices`).

## Scope

### A. Passthrough-patched tier (Kernel/JsonRewrite)

- `RequestFactsScanner` is one `Utf8JsonReader` pass over the contiguous request buffer. It records the paths,
  indices, spans and computed values that every op of the wire's list needs: positional indices over the
  post-removal message sequence, marker results, emptied elements, legacy function pairing, the turn-inference
  result, the image flag, and the presence or absence of each key. Validation (section C) runs in this pass, so a
  rejected request is never rewritten. The scanner reports current field names only.
- `JsonStreamRewriter` makes one forward `Utf8JsonReader` -> `Utf8JsonWriter` pass. It implements every op of the
  canonical-ir.md section 5 vocabulary that `CopilotChatWire` uses: `SetAtPath`, `RemoveAtPath` (with `when`),
  `RenameKey`, `ProjectObject` (wildcard array segments), `RemoveArrayElementsWhere`, `ReplaceSubtree` (named
  producers), `RewriteString` (named transforms), `HeaderSet`/`HeaderRemove`. `ClampNumber` is implemented and unit
  tested too, because 0006 and 0008 need it and the vocabulary is one closed list.
  - Untouched subtrees are copied as raw spans. Only `ReplaceSubtree` and `RemoveArrayElementsWhere` targets are
    buffered. "Ops on producer output" (canonical-ir.md section 5) applies in list order.
  - **No-op identity.** When no op changes a document, the output bytes equal the input bytes. This is the fast path
    for frames, and the existing S1/S2 client-byte smoke checks rely on it.
  - String values in slice mode are copied verbatim, including `\uXXXX` and lone surrogate escapes
    (canonical-ir.md section 3, fixture `json-text-escapes`). Owned values (marker-stripped text, computed values) go
    through `WriteStringValue`. Numbers are copied as raw spans (`1.0` and `-0` stay as sent).
- `PassthroughDecision.Decide(clientProtocol, candidates, facts, profile)` is a pure function. Chat client + Chat wire
  gives `PassthroughPatched` for every chat request, unknown model included. `ForwardRaw` stays in the enum for
  non-generative slices and is never chosen for chat.
- The runner gets a `PassthroughPatched` branch. It scans, validates, resolves the model, builds the patch plan,
  rewrites the body into a pooled buffer, and dispatches through `UpstreamDispatcher` with the computed headers. The
  401 refresh replays the **same rewritten bytes** (canonical-ir.md section 5, "Retries"). Response handling is
  section E.
- The patch plan returns a `PatchOutcome`: rewritten bytes, upstream header set and an effect list. The effects are
  `lossy_field_ignored:<path>`, `deprecated_field_upgraded:<field>` and `chat.max_completion_tokens_defaulted`. The
  runner returns it to its caller. `RequestActivity` (0016) consumes it later. Until then, tests read it directly.

### B. `CopilotChatWire` request ops (canonical-ir.md section 5, numbered as there)

The expected output of every op is the oracle output (section F) plus the documented deltas, nothing else.

- **Op 0, legacy upgrade (decision 15).** "Present" below means present and non-null (refines canonical-ir.md's
  `current_spelling_present`; design edit).
  - `max_tokens` -> `max_completion_tokens`. When both are present, the current one wins and `max_tokens` is
    removed. A non-null `max_tokens` with an absent or null `max_completion_tokens` is renamed.
  - `prompt_cache_retention` is removed and counted (`drop+count`).
  - `functions` -> `tools` (`chat_legacy_functions_to_tools`, then `chat_tool_normalize` on the producer output),
    `function_call` -> `tool_choice` (`chat_legacy_function_call_to_tool_choice`), and an assistant `function_call` +
    the following `role:"function"` message -> `tool_calls[0]` with id `call_fn_<turn>` + `role:"tool"` with that
    `tool_call_id` (`chat_legacy_function_message`). The current spelling wins when both are present
    (`current_spelling_present`, effect `deprecated_field_upgraded:<field>`; the losing legacy field is removed).
    Validation accepts `role:"function"` (`name` string >= 1, `content` per the content rule) and an assistant
    `function_call` `{name: string >= 1, arguments: string}`. A `function` message with no preceding unpaired
    assistant `function_call` is `400 invalid_request_error`, `param:"openai.chat"`, custom message
    `function messages require a preceding assistant function_call`, path `["messages", i]`. This is decision 7 (it
    cannot be paired), not decision 15. Oracle output for these cases is a 400 (zod rejects the role) or a body without
    the dropped fields; the fixture records delta `legacy-upgrade`.
  - `<turn>` is the zero-based index of the assistant message in the client's `messages` array (before removals).
- **Op 1, top-level allowlist** (`ProjectObject`, 20 keys as listed in canonical-ir.md), then removal of null-valued
  keys except `model`, `messages`, `temperature` and `top_p`. `stop: []` and `tools: []` are kept as sent (oracle
  `tools-empty`). `stream: null` is removed.
- **Op 2, messages.**
  - Each message is projected to `role`, `content`, `tool_calls` and `tool_call_id`. `tool_call_id` is kept only on
    `tool` messages and `tool_calls` only on `assistant`; elsewhere they are dropped and counted
    (`lossy_field_ignored:messages[*].tool_call_id`; probe `uid-plan`).
  - `tool_calls: []` is removed.
  - Content normalization (producer `chat_message_content_normalize`, corrected). Empty text parts are removed
    **first**; part counting happens after that (`[{text:"a"},{text:""}]` -> `"a"`; `[{text:""},{image}]` ->
    `[{image}]`; oracle case `parts-one-empty`). Then an all-text part array with exactly one part becomes that
    string; more than one stays an array of `{type, text}`; a mixed array is projected per part
    (`type`/`text`/`image_url{url, detail}`). `""` and `[]` become `null` only on an assistant message that keeps
    non-empty `tool_calls`. Every other emptied message is removed (op 9).
  - A `tool` message keeps `tool_call_id`, and its content is normalized the same way.
- **Op 3,** assistant `tool_calls[*]` projected to `id`, `type`, `function.{name, arguments}`.
- **Op 4,** `chat_stop_to_array`, `chat_tool_normalize` (drops `strict` and extras; `parameters` and `description`
  kept as sent), `chat_tool_choice_normalize`.
- **Op 5, thinking profile** (`profile.ts`). The profile is `claude` when the resolved model id starts with `claude`,
  else `base`.
  - With a `thinking_budget`, `reasoning_effort` is the client value if non-null, else <= 8000 -> `low`,
    <= 24000 -> `medium`, else `high`.
  - The Claude profile keeps `thinking_budget`. Others remove it.
  - Without a `thinking_budget`, a client `reasoning_effort` passes unchanged.
- **Op 6,** `stream_options` is replaced by `{"include_usage":true}` when `stream` is `true`, else removed. The
  client's value never survives. A non-null client `stream_options` that is replaced or removed is counted
  (`lossy_field_ignored:stream_options`).
- **Op 7, cache checkpoints.** `copilot_cache_control: {"type":"ephemeral"}` goes on the first `system`/`developer`
  message, the last tool (when `tools` is non-empty) and the last non-`user` message. Positions are computed over the
  post-removal, post-upgrade sequence, so one message can receive it once for two reasons.
- **Op 8, output-token default.** `CopilotModel` gains `capabilities.limits.max_output_tokens` (raw, nullable; the
  `/models` projection bytes are unchanged). When `max_completion_tokens` is absent or null after op 0, it is set from the
  resolved catalog model's `capabilities.limits.max_output_tokens`, if present (effect
  `chat.max_completion_tokens_defaulted`). ghc-proxy writes `max_tokens` (delta `chat-token-field`). `0` is a value,
  not a gap. The HostTests need a catalog entry with limits: `tools/Ghcp.MockUpstream/MockEndpointMap.cs` adds
  `capabilities.limits.max_output_tokens` to the `claude-opus-5.5` entry, and any existing test that pins the mock
  catalog bytes is updated in the same PR.
- **Op 9, marker strip and emptied removal.**
  - `RewriteString subagent_marker_strip` on every string content and text part. Only the first marker per text is
    stripped; the first marker in document order supplies the context.
  - `RemoveArrayElementsWhere subagent_marker_emptied` removes empty text parts, then messages emptied per op 2, plus
    `user` messages with `content: null`.
  - Detection, the `<system-reminder>` range and the JS `trimEnd`/`trimStart` whitespace set must match
    `subagent-marker.ts:345-459`. JS differs from .NET for U+0085 (not JS whitespace) and U+FEFF (JS whitespace);
    U+180E is whitespace in neither. Pin those three code points in a test.
- **Model resolution** (`ModelResolution` slice). Exact catalog id, else the dash/dot normalized id
  (`model-rewrite.ts:33-36`, rule `model-cache.ts:99-105`), else unchanged. `SetAtPath model` only when it changed.
  The lookup uses the loaded catalog and never fetches on the request path. `modelRewrites`, family fallback and M365
  mapping stay in 0011/0019b.
- **Image-only reject.** A resolved model that advertises `/v1/images/generations` or `/v1/images/edits` and none of
  `/chat/completions`, `/v1/messages` or `/responses` gets `400 invalid_request_error`, `param: "model"`, message
  `This model only supports Images. Use /v1/images/generations or /v1/images/edits.`, with 0 upstream calls.

### C. Chat ingest validation (`OpenAiChatProtocol`)

ghc-proxy's zod schema, reproduced rule by rule (`openai-chat.ts:16-140`; zod 4.6.7), plus the legacy function
acceptance of op 0. A violation answers before any upstream call:
`400 {"error":{"message":"Invalid request payload","type":"invalid_request_error","param":"openai.chat","details":[...]}}`.
Each `details` entry has `path` (array of keys and indices), `code` (zod's code: `invalid_type`, `invalid_value`,
`too_small`, `too_big`, `invalid_format`, `custom`, `too_many_issues`) and `message`.

- **`details` comparison (notes Q3).** `details` is compared with the oracle as an **ordered list** of
  `(path, code)`, plus the verbatim `message` for `custom` entries. Other messages are recommended to follow zod's
  text but are not asserted (delta `chat-validation-details`). The order is zod's:
  - schema-shape key order, not input order (array elements by index);
  - object-level `superRefine` issues after all field issues of that object (probe `topkPlusTemp`: `temperature`
    before `top_k`);
  - a union failure flattens to one entry per branch (probe: `content: {}` gives 3 `invalid_type` entries at
    `["messages",0,"content"]`);
  - entries with equal `[path, message, code, expected]` are deduplicated (`shared.ts:122-143`);
  - after 200 entries, one `{path: [], code: "too_many_issues"}` entry is appended and the list ends.
  The scanner collects issues in input order and sorts them by schema ordinal before encoding. If an oracle case
  shows an order this model cannot reproduce, stop and report; do not switch to multiset comparison silently.
- Rules:
  - The body is an object. `model` is a string of length >= 1. `messages` is an array of length >= 1.
  - A message has `role` in {`user`, `assistant`, `system`, `tool`, `developer`, `function`}. `content` is present
    and is a string, `null` or an array of text parts `{type:"text", text:string}` and image parts
    `{type:"image_url", image_url:{url:string, detail?: low|high|auto}}`. `name` is an optional string (required,
    length >= 1, on `function`). `tool_calls[*]` is `{id:string, type:"function", function:{name: string >= 1,
    arguments:string}}`. An assistant `function_call` is `{name: string >= 1, arguments: string}`.
  - A `tool` message needs a non-empty `tool_call_id`. `tool_calls` (even `[]`) on a non-assistant message is
    rejected. An orphan `function` message is rejected (op 0).
  - `temperature` is a finite number in [0,2] or null. `top_p` is in [0,1] or null. `max_tokens` is a non-negative
    integer or null.
  - `stop` is a string, an array of strings, or null. `n` is a positive integer or null. `stream` is a boolean or
    null. `frequency_penalty` and `presence_penalty` are in [-2,2] or null. `logit_bias` is a record whose keys match
    `^\d+$` and whose values are in [-100,100], or null. `logprobs` is a boolean or null.
  - `response_format` is `{type:"json_object"}` (extra keys dropped and counted) or null. `seed` is an integer or
    null.
  - `tools[*]` is `{type:"function", function:{name >= 1, description?: string, parameters: object whose type is
    absent or "object"}}`, or null. `functions[*]` is `{name >= 1, description?: string, parameters?: object}`.
  - `tool_choice` is `none`|`auto`|`required`|`{type:"function", function:{name >= 1}}` or null. An object
    `tool_choice` must name a declared tool. `function_call` is `none`|`auto`|`{name >= 1}`; an object form must name
    a declared function.
  - `user` is a string or null. `reasoning_effort` is one of `none`, `minimal`, `low`, `medium`, `high`, `xhigh`,
    `max`, or null. `thinking_budget` is a positive integer or null.
  - The presence of the key `top_k` (any value) is rejected.
- **ghcp additions** (deltas, notes Q4-Q6):
  - `max_completion_tokens` follows the `max_tokens` rule. ghc-proxy drops it unvalidated (delta
    `chat-validation-current-fields`).
  - Duplicate object keys anywhere in the body (delta `chat-duplicate-keys`) and invalid UTF-8 (delta
    `chat-invalid-utf8`) get the malformed-JSON body below, byte for byte:
    `400 {"error":{"message":"Bad Request","type":"invalid_request_error"}}`.
- **Malformed JSON** (including empty body, trailing data, comments) with a JSON content type:
  `400 {"error":{"message":"Bad Request","type":"invalid_request_error"}}` (Elysia `ParseError`, oracle `server.ts`
  probe). A leading UTF-8 BOM is accepted (oracle `bom`).
- **Request `Content-Type`.** Elysia parses JSON only when character 12 of the raw header is `j`
  (`compose.mjs:436-444`), i.e. `application/json` with any parameters. ghcp:
  - `application/json` and `application/json; charset=utf-8`: parsed as JSON (parity).
  - Missing header, or a `text/*` type: `400 Invalid request payload` with one detail `{path: [], code:
    "invalid_type"}` (parity: Elysia leaves the body `undefined` or a string, and zod rejects the root). The body
    is not parsed, so malformed JSON under these types gets this 400, not `Bad Request`.
  - Any other type (for example `application/x-www-form-urlencoded`, `multipart/form-data`,
    `application/octet-stream`, `Application/JSON`): the same root `invalid_type` 400. ghc-proxy parses some of them
    as forms or byte arrays, or treats any `application/j*` as JSON (delta `chat-content-type`, client, `exclude`).
    ghcp matches the media type `application/json` case-insensitively, per RFC 9110.
- **Integer domain.** "Integer" means what zod 4.6.7 `.int()` accepts: a safe integer value, whatever its JSON
  spelling. Reviewer probe 2026-12-17 on `max_tokens`:
  - `2^53` (`9007199254740992`) and `1e20` -> `too_big`;
  - `2^53-1`, `1.0` and `-0` accepted (oracle output `9007199254740991`, `1`, `0`);
  - `1.5` -> `invalid_type`.
  The forwarded raw span (`1.0`, `-0`) differs from the oracle's (`1`, `0`) only in spelling. The fixture comparison
  canonicalizes numbers, so they are equal and no delta applies. The same domain applies to `n`, `seed`,
  `thinking_budget` and `max_completion_tokens`, with each rule's sign bound.
- Local error encoding on chat routes follows `localErrorType` (`server.ts:129-140`): 404 gives `not_found_error`,
  other 4xx give `invalid_request_error`, otherwise `error`. `ProxyError` gains `Param`, `Code` and `Details`. The 0001
  pin of `type: "error"` on 413 becomes `invalid_request_error` (`ChatCompletionsHandlerTests`). Upstream error
  bodies are still passed through as 0001 does. Their normalization is 0006.

### D. Headers (`CopilotRequestHeaders`: `InitiatorResolution`, `SubagentMarker`)

- Client headers read, case-insensitively: `x-interaction-type`, `x-agent-task-id`, `x-parent-agent-id`,
  `x-client-session-id` (falling back to `x-session-id`), `x-interaction-id` and `x-client-machine-id`.
- **Absent vs empty (JS `??`).** Every fallback below applies only when the header is **absent**. A header sent
  with an empty value suppresses its fallback, and then nothing is sent for it (probe `emptyCSID`:
  `x-client-session-id: ""` + `x-session-id: s` sends no `X-Client-Session-Id`).
- **Marker.** When a marker is found, the interaction type becomes `conversation-subagent` if the header is absent,
  `""` or `conversation-user` (probe `empty-type+marker`). `X-Agent-Task-Id` is the header, else marker `agent_id`,
  else marker `session_id`. `X-Client-Session-Id` is the header, else `x-session-id`, else marker `session_id`. A
  non-string marker value is stringified as JS `String(v)` (oracle `marker-far`: `7` -> `"7"`). A marker value that is
  falsy but not null or absent (`agent_id: 0`, `false`, `""`) is chosen, so there is no fallback to `session_id`,
  and the header is then not sent (probe `agent0`).
- **Initiator.** `conversation-agent`, `conversation-subagent` and `conversation-background` give `agent`;
  `conversation-user` gives `user`; anything else (absent, `""` or unknown) falls back to turn inference (`agent` if
  any post-removal message has role `assistant` or `tool`; upgraded `function` messages count as `tool`).
- **Defaults (Chat wire only).** The interaction type is `conversation-agent` or `conversation-user` from the initiator
  when the resolved type is absent (an explicit `""` stays `""` and is not sent). `X-Interaction-Id` is the client
  value, else a new UUID. A 401 replay keeps the same `X-Interaction-Id` and sends a new `x-request-id`.
- Sent upstream: `X-Initiator`, `X-Interaction-Type` (when non-empty), `X-Agent-Task-Id`, `X-Parent-Agent-Id`,
  `X-Client-Session-Id`, `X-Interaction-Id` and `X-Client-Machine-Id` (each when non-empty), plus
  `copilot-vision-request: true` when any post-removal message has an `image_url` part. All of this comes on top of
  the static profile.
- **`X-GitHub-Api-Version`** on generative POSTs stays `2025-04-01` (no `github-api-version` delta). Probe P-V is
  deferred to 0006 activation (operator Q2, 2026-12-17). The catalog GET keeps `2026-08-01`.

### E. Response shaping

- **Mode.** The request's post-patch `stream == true` selects SSE handling, as ghc-proxy's `requestStreamable` does.
  The upstream content type does not (notes Q12):
  - `stream:false` + an SSE body: the JSON parse fails -> 500 (parity);
  - `stream:true` + a JSON body: no SSE event is found -> `200 text/event-stream` with an empty body and no `[DONE]`
    (parity with `fetch-event-stream` `events()` yielding nothing).
- **Non-stream.** Projection to `id`, `object`, `created`, `model`, `system_fingerprint`, `usage`,
  `choices[*].{index, finish_reason, logprobs, message.{role, content, tool_calls}}`. `message.role` is kept even when
  `developer`, and `message.reasoning_text` is dropped (`sanitizeResponse`). `message.tool_calls` is omitted when
  falsy (`null` dropped, `[]` kept). A 2xx body that is not JSON, or whose `choices` is not an array of objects, or
  that has a choice whose `message` is missing or `null`, gives `500 {"error":{"message":<reason>,"type":"error"}}`
  (status table, "upstream 200 body the proxy cannot index"). A body without a `choices` key also gives 500;
  ghc-proxy answers 200 with an empty body (delta `chat-response-no-choices`, client, `exclude`; reviewer probe
  `nochoices` 2026-12-17). Client `Content-Type: application/json`.
- **Stream.** Each SSE event with non-empty `data` is handled once, by `SseFrameReader` plus one frame patch:
  - `data: [DONE]` is passed through.
  - Several `data:` lines in one event are joined with `\n` (`fetch-event-stream`), parsed as one JSON value, and
    re-emitted as one `data:` line. Such an event is never byte-identical to the input and is excluded from the
    no-op identity rule.
  - Other `data` gets `ProjectObject` to the chunk allowlist plus `delta.{role, content, reasoning_text, tool_calls}`,
    and `RemoveAtPath delta.role when chat_delta_role_dropped` (null, `false`, `0`, `""` or `"developer"`; new
    predicate, design edit).
  - Output framing follows Elysia `sse()`: `id: <id>\n` when present, `event: <event>\n` when present, `data: <json>\n`,
    `\n`. Comment and `retry:` lines are not forwarded. Events with empty `data` are skipped. Client headers are
    `Content-Type: text/event-stream` and `Cache-Control: no-cache`.
  - **Unprojectable frame.** An event whose `data` is not JSON, is not an object, has no `choices` array, or has a
    choice that is not an object or whose `delta` is missing or `null`, ends the client stream there, with no
    further bytes and no `[DONE]`. A non-null primitive `delta` projects to `{}` and the stream continues (probe
    `deltaPrimitive`). The outcome records `stream_frame_unprojectable` (ghc-proxy's `TypeError` path,
    `execution-strategy.ts:66-95`; notes Q7). Reviewer probe 2026-12-17 (`runStrategy` + chat strategy) confirmed:
    frames before the bad one are emitted, then the generator returns normally (no error event). The implementer
    re-runs it including `sseAdapter`, before writing the frame code, and records it in the evidence. If it
    disagrees, follow the probe and update this bullet.
  - The no-op projection is byte-identical (section A). A projected frame keeps the upstream key order. Equivalence
    is canonicalized JSON (performance.md rule 1).
- Response-side projection drops are not counted as `lossy_field_ignored` (decision 7 is about request fields).
- **Diagnostic headers (notes Q11).** The current forwarding stays (delta `chat-diagnostic-headers`). The
  `CopyDiagnosticHeaders` comment is corrected to cite delta `chat-diagnostic-headers`, not `src/lib/error.ts`. The
  delta row notes that ghc-proxy sets its own `x-request-id` on every response (`server.ts:295`).

### F. Oracle fixtures

Expected upstream bodies, headers and client responses are generated by ghc-proxy's own functions, not
hand-derived.

- **Generator.** A script in the OS temp dir imports, read-only:
  - `src/ingest/validation/openai-chat.ts#parseOpenAIChatPayload`;
  - `src/core/capi#normalizeChatRequestContext`;
  - `src/adapters/openai-chat-adapter.ts#OpenAIChatAdapter.toCapiPlan` / `fromCapiResponse` / `serializeStreamChunk`;
  - for mode, unprojectable-frame and no-`choices` cases, `src/lib/execution-strategy.ts#runStrategy` with the chat
    strategy and `sseAdapter`.
  It applies the handler defaults (`handler.ts:40-47` minus the deleted GPT-5 rename) and records the payload, the
  initiator and the request context, or the error body. Run it with `bun run <script> Q:/repos/ghc-proxy` (Bun >=
  1.4.5). The script is not committed (automation is F# only). Its full text and the exact command go into
  `docs/evidence/0005-chat-completions-parity/probes/`, as 0004 did. The ghc-proxy tree is never modified.
- **Layout** (canonical-ir.md section 7):
  - `tests/Ghcp.CodecTests/Fixtures/CopilotChatWire/<case>.in.json`, `<case>.oracle.json`, `<case>.out.chat.json`
    and `<case>.meta.json`. `meta` holds the inbound headers, the catalog entry used, the expected upstream headers
    (per-request ids normalized), the expected effects, the ghc-proxy source lines reproduced, and `deltas`.
  - `Fixtures/CopilotChatWire/response/<case>.upstream.{json,sse}` + `<case>.oracle.{json,sse}` +
    `<case>.client.{json,sse}` + `<case>.meta.json`.
  - `Fixtures/OpenAiChatProtocol/invalid/<case>.in.json` + `<case>.oracle.json` + `<case>.error.json` +
    `<case>.meta.json`.
- **Integrity rule.** Each `meta.json` lists `deltas: [{id, patch}]`, where `patch` is an RFC 6902 patch from
  `<case>.oracle.json` (committed; for an oracle rejection, the oracle error body; for a response case, the oracle
  client output) to the expected file (`out.chat.json`, `client.*` or `error.json`). An SSE file is compared as its
  list of events, each `{id?, event?, data}` with `data` parsed. The integrity test applies the patches in order to
  the oracle output, requires canonical equality (sorted keys, canonical numbers) with the expected file, and
  requires every `id` to be one of `chat-token-field`, `legacy-upgrade`, `chat-validation-current-fields`,
  `chat-duplicate-keys`, `chat-invalid-utf8`, `chat-content-type`, `chat-response-no-choices`. A case with no
  delta has `deltas: []` and must be equal as is. A client-sent `max_completion_tokens` forwarded where ghc-proxy
  wrote the catalog default as `max_tokens` is `chat-token-field` (that row's text in parity-matrix is extended).
  `chat-validation-details` is not a patch: it is the `details` comparison mode of section C, and `error.json` keeps
  zod's message text.
- The same rule covers `bench/scenarios/s1/upstream.chat.json`, with `upstream.chat.oracle.json` and
  `upstream.chat.meta.json` beside it. `deprecated-field-guard` never scans `*.oracle.*` files (the oracle writes
  `max_tokens`).

### G. Config

`chatCompletionsUseMaxCompletionTokens` becomes a consumed key with no effect. A file that sets it (valid or
invalid) gets exactly one warning: `chatCompletionsUseMaxCompletionTokens is ignored: the GPT-5 token-field shim was
removed (decision 16)`. The key leaves the pending-key list. No `gpt-5*` string appears in `src` outside that warning
(grep in "Done when").

### Part B (cut line: moves whole to 0005b, see "Failure control")

- **B2. `deprecated-field-guard`.**
  - `.harness/DeprecatedFieldGuard.fs` and `.harness/deprecated-fields.json` with the Chat list (canonical-ir.md
    section 4).
  - Before it is written, the list is re-checked against the current OpenAI reference with a dated citation. Fetched
    2026-12-17 by the author: `functions`, `function_call`, `max_tokens`, `prompt_cache_retention` and assistant
    `function_call` are marked deprecated. The `function` message role is not marked deprecated, and `user` is "being
    replaced" but is not marked deprecated (notes Q9).
  - Fixture mode scans `tests/**/Fixtures/**/<case>.out.<wire>.json` and `bench/scenarios/**/upstream.<wire>.json`,
    never `*.oracle.*`. `--captures` mode scans mock JSONL captures, taking the wire from the path.
  - Zero scanned files is a finding. The guard is registered in `GuardRegistry` and in gate groups `guards` (fixture
    mode) and `tests` (captures after `test` and `smoke`).
  - `self-test` cases: `pass`; `fail-fixture` (an `out.chat.json` carrying `max_tokens`); `fail-capture` (a captured
    `/chat/completions` request carrying `functions`); `fail-empty` (no files).
- **B3. `bench micro`.**
  - `JsonStreamRewriterBenchmarks` covers the S1 request through the full `CopilotChatWire` plan and one S2 chunk
    projection, with `[MemoryDiagnoser]`. The bench project compiles `Kernel/JsonRewrite` and the `CopilotChatWire`
    sources directly (net10.0, so they must not use net11-only APIs).
  - Threshold: <= 4 KB allocated per S1 request and <= 256 B per S2 chunk, measured with `--job short` on the
    implementation host. PR CI keeps `--job dry`.

## Activation

- P-V deferred to 0006 (operator Q2). Neither the implementer nor a test contacts Copilot.
- Re-read the reference files at `a2ace26` before implementation. If ghc-proxy moved, re-run the oracle and diff it.
- Re-run the Q7 stream probe (section E) before writing the frame code.

## Done when

1. **Observable pass conditions.**
   - `dotnet fsi build.fsx gate --json` exits 0 on the implementation host with every group `pass`. The `guards`
     group (naming, slice-deps, platform, loc, secret-log, trust, egress, evidence guards, plus
     `deprecated-field-guard` under Part B) reports 0 findings.
   - PR CI is green on the final pushed head for all three tier-1 jobs (win-x64, linux-x64, osx-arm64), each running
     `test`, `test --aot` and `smoke`, plus `guards` and `egress-deny`. Marking the goal Done before that run is green
     is a failure.
   - `test --aot`: the JIT and AOT CodecTests counts are equal on every tier-1 RID. The rewriter, scanner, validator,
     patch list, marker and frame projection are all CodecTests, so they run under NativeAOT.
   - Filtered counts. Each command exits 0 with at least this many passed:
     - `test --filter "/*/*/JsonStreamRewriter*/*"` >= **30**;
     - `"/*/*/CopilotChatWire*/*"` >= **70** (one per request fixture, >= 60 fixtures, plus the fixture-integrity
       test);
     - `"/*/*/CopilotChatFrame*/*"` >= **20**;
     - `"/*/*/OpenAiChatRequestValidator*/*"` >= **50**;
     - `"/*/*/ChatLegacyUpgrade*/*"` >= **12**;
     - `"/*/*/SubagentMarker*/*"` >= **18**;
     - `"/*/*/InitiatorResolution*/*"` >= **18**;
     - `"/*/*/ModelResolution*/*"` >= **8**;
     - `"/*/*/PassthroughDecision*/*"` >= **4**;
     - `"/*/*/ChatParity*/*"` (HostTests) >= **24**;
     - Part B: `self-test` reports the 4 `deprecated-field-guard` cases.
     The evidence records the counts per project and RID.
   - `smoke` on every tier-1 RID stays green:
     - S1 and S2 client response bytes still equal the scenario files (no-op projection identity).
     - A new check: the mock-captured S1 upstream request, canonicalized, equals the new
       `bench/scenarios/s1/upstream.chat.json`. That file is oracle-derived under the section F integrity rule, and
       it carries `copilot_cache_control` on the system and assistant messages.
     - The captured S1 headers include `x-initiator: agent` and `x-interaction-type: conversation-agent`.
   - Greps, each printing 0 lines:
     - `git grep -nE "gpt-5|gpt5" -- src ":(exclude)src/Ghcp/Features/GhcpConfiguration/*"`;
     - `git grep -n "\"max_tokens\"" -- src/Ghcp/Features/CopilotChatWire src/Ghcp/Features/OpenAiChatProtocol | grep -v "LegacyMaxTokensKey ="`
       (the deprecated key is named once, as a constant);
     - `git grep -nE "OperatingSystem\.Is|RuntimeInformation" -- src/Ghcp/Kernel/JsonRewrite src/Ghcp/Features/CopilotChatWire src/Ghcp/Features/OpenAiChatProtocol`.
   - Zero IL2xxx/IL3xxx warnings, no new package, no reflection-based JSON (STJ source generation or raw
     reader/writer only).
   - Every test uses `[Timeout(10_000)]` or less. No sleeps and no `Task.Delay`. HostTests use the in-process mock.
     The egress detector (0002b) reports 0 violations.
   - **Test quality (binding).**
     - Each proof test exists, passes, drives product code (the real scanner, rewriter, plan, runner or endpoint),
       and fails under its mutation.
     - The listed inputs are minimums: every branch the implementation adds gets a row.
     - Fixtures hold only what an assertion reads.
     - The 0001 forward-raw HostTests that assert unchanged request bytes (`RequestBytesReachTheUpstreamUnchanged`)
       are replaced, not deleted. The replacement asserts the shaped upstream body for the same input.

   | Area | Proof tests (inputs) | Mutation each must catch |
   |---|---|---|
   | Rewriter ops (CodecTests) | per op: a top-level and a wildcard-array target; `ProjectObject` dropping keys at 3 depths; `RemoveAtPath when null` on a null and a non-null value; `RenameKey` with and without the target present; `ReplaceSubtree` followed by an op on its output; `RemoveArrayElementsWhere` with first, middle, last and all elements marked; `RewriteString` with escapes in the input; `ClampNumber` min and max; no-op identity on S1, S2-chunk and `json-text-escapes` (lone surrogate, `\"`, `\\`, raw non-ASCII); numbers `1.0`/`-0` copied as sent | raw span re-encoded (identity lost); op on producer output skipped; wildcard matches only index 0; `RemoveArrayElementsWhere` off by one; null-only `when` removes non-null |
   | Request plan (oracle fixtures) | >= 60 cases covering every bullet of section B, incl. oracle cases `user-null`, `user-empty-arr`, `sys-empty`, `sys-null`, `tool-empty`, `tool-null`, `asst-empty-no-tc`, `asst-tc-empty`, `asst-null`, `parts`, `parts-one-empty`, `img-nodetail`, `two-text`, `tool-msg-parts`, `uid-plan`, `stop-str`, `tools`, `tools-empty`, `rf-extra`, `effort-explicit`, `budget-base`, `budget-24001`, `budget-only-null-effort`, `effort-only`, `mct`, `dev-role`, `dup-sys`, `agent-turns`, `stream-false-opts`, `stream-opts-only`, `name-field`, `tc-extra`; `max_tokens` alone, both present, `max_tokens: 0`, `max_completion_tokens: null` + `max_tokens: 5`; `prompt_cache_retention`; default from catalog limits, no limits, explicit `0` kept; fixture integrity over every family | cache checkpoint on the last user instead of the last non-user; checkpoint indices computed before removal; `temperature: null` removed; `stream_options` client value kept; `thinking_budget` kept for non-Claude; explicit `reasoning_effort` overridden by the budget; `""` user message forwarded; `tool_calls: []` forwarded; part count taken before empty-part removal; `tool_call_id` kept on a user message; default written as `max_tokens`; `max_tokens` kept when both are present; integrity test accepts an unlisted delta id |
   | Legacy upgrade (CodecTests, `ChatLegacyUpgrade*`) | `functions` + `function_call:"auto"`, `"none"`, `{name}`; both spellings present (`tools` + `functions`, `tool_choice` + `function_call`); assistant `function_call` + `function` message pairs (1 and 3 pairs, ids `call_fn_<turn>`); orphan `function` message (400, custom message, path `["messages", i]`); `function_call` naming an undeclared function (400); `chat_tool_normalize` applied to producer output; `deprecated_field_upgraded:<field>` effects | upgrade skipped; current spelling loses; ids not paired; orphan forwarded; producer output not normalized |
   | Lossy counting | `metadata`, `store`, `parallel_tool_calls`, `prompt_cache_key`, `messages[*].name`, `messages[*].tool_call_id` (non-tool), `tools[*].function.strict`, `tools[*].extra`, `response_format.x`, non-null `stream_options` each yield one `lossy_field_ignored:<wildcard path>` per request; null-valued dropped keys yield none | effect not recorded; recorded per element instead of per path; null drop counted |
   | Validation (CodecTests) | one case per rule in section C, both sides of each numeric bound, every enum, `top_k: null`, undeclared `tool_choice` name, `tool_calls` on a user message, `tool` without `tool_call_id` and with `""`, non-object body (`[]`, string, number), empty `messages`, missing `content`, `input_audio` part, `detail:"max"`, `parameters.type:"string"`, `logit_bias` key `a`, the integer-domain inputs (`2^53`, `2^53-1`, `1e20`, `1.0`, `-0`, `1.5`), `content: {}` (3 union entries), `temperature` + `top_k` (order), > 200 issues (truncation), duplicate keys at top level and inside a message, invalid UTF-8, malformed JSON, empty body, trailing data, BOM accepted; Content-Type missing, `text/plain`, `application/json; charset=utf-8`, `application/x-www-form-urlencoded`. `details` compared with the oracle `error.json` per section C | a rule removed (request forwarded); `param` changed; bound off by one; `top_k` checked by value instead of presence; BOM rejected; details emitted in input order; union flattened to one entry; missing Content-Type parsed as JSON; `1.0` rejected as non-integer |
   | Marker (CodecTests) | oracle cases `marker-user`, `marker-only`, `marker-header-user`, `marker-header-agent`, `marker-noagent`, `marker-array`, `marker-badjson`, `marker-in-asst`, `marker-two`, `marker-trim` (U+0085, U+FEFF, U+180E, U+00A0, U+2028), `marker-far`, `marker-empty-obj`, `marker-null`, `marker-part`, `marker-part-img`, `marker-asst-tc`, `reminder-nested`, `reminder-noclose`, `marker-strjson`, `agent0` | .NET `Trim` whitespace set used; second marker's payload used; reminder range taken from the first open tag; emptied assistant with `tool_calls` removed; falsy marker `agent_id` falls back to `session_id` |
   | Initiator and headers (CodecTests + HostTests capture) | no headers + user-only; assistant turn; tool turn; upgraded `function` turn; `x-interaction-type` each of the 4 known values, `weird`, `""`; `""` + marker -> `conversation-subagent` (`empty-type+marker`); `x-session-id` vs `x-client-session-id` precedence; `x-client-session-id: ""` + `x-session-id` sends neither (`emptyCSID`); `x-agent-task-id: ""` + marker sends none; all six client headers forwarded (`hdrs`); client `x-interaction-id` kept; vision on an image part and off when the only image message was removed; 401 then 200 replays identical body bytes with the same `X-Interaction-Id` and a new `x-request-id`; `x-github-api-version: 2025-04-01` | `X-Parent-Agent-Id` dropped; empty interaction type replaced by the default; empty header falls back (`??` read as `\|\|`); vision computed before removal; body re-encoded on replay |
   | Model resolution | exact hit; `claude-opus-5-5` -> `claude-opus-5.5`; unknown forwarded unchanged; catalog not loaded -> unchanged and 0 catalog fetches; image-only 400 with the exact message and 0 upstream calls; image-only resolved through dash/dot | lookup fetches the catalog; correction not written into the body; image-only check before correction |
   | Response (CodecTests + HostTests) | non-stream with extra keys, `reasoning_text`, a `developer` role (kept), `tool_calls: null` (omitted) and `[]` (kept); non-JSON 200 -> 500; `choices` missing -> 500 (delta `chat-response-no-choices`); `choices: null`, `[{}]`, `message: null` -> 500; `stream:false` + SSE body -> 500; `stream:true` + JSON body -> 200 empty stream; stream: extra keys dropped, `delta.role` `developer`/`""`/`null` dropped and `assistant` kept, `delta: 5` -> `{}` and continues, `id:`/`event:` preserved, comment and `retry:` dropped, empty data skipped, multi-`data:` event re-emitted as one line, `[DONE]` passed, a non-JSON frame ends the stream with no `[DONE]`, a frame without `choices` ends it, `delta: null` ends it; no-op frames byte-identical | `developer` kept in the delta; non-stream `developer` dropped; mode taken from the content type; `[DONE]` projected; stream continues after an unprojectable frame; primitive `delta` ends the stream; no-`choices` body answered 200 |
   | Decision and pipeline | `PassthroughDecision.Decide` for chat: known model, unknown model, image request, stream -> `PassthroughPatched`; never `ForwardRaw`; HostTests on `/chat/completions` and `/v1/chat/completions` | forward-raw kept for unknown models |
   | Errors | local 400s on chat use `invalid_request_error` with `param`/`details`; the 413 pin moves to `invalid_request_error`; a connection failure stays `500 type:"error"`; upstream 4xx/5xx bodies still pass through; diagnostic headers still copied | `localErrorType` inverted; `details` dropped |
   | Config | the key set to `["x"]`, `[]`, `"bad"`: one warning each, no pending-key mention, upstream body equal to the run without the key | warning removed; key still pending |
   | Part B guard | the 4 `self-test` cases; captures mode on `artifacts/mock-captures` after `test` and `smoke` scans >= 1 file; an `*.oracle.json` with `max_tokens` is not scanned | guard accepts a listed field; zero files pass; oracle files scanned |

2. **Judging artifact.** `gate --json`, the PR CI run id on the final head, `docs/evidence/0005-chat-completions-parity.md`
   with its `0005-chat-completions-parity/` directory (`mutations/`, `probes/`), the fixture tree, and (Part B) the
   `bench micro --job short` output.
3. **Failure control.**
   - **Vocabulary.** A shaping rule that the vocabulary cannot express is a design change to canonical-ir.md in the
     same PR, with a reason. It is never an ad-hoc code path. The edits already known are listed under "Design-doc
     edits". Any other new op, producer, predicate or transform needs its own reason.
   - **Oracle disagreement.** If an oracle output contradicts canonical-ir.md or parity-matrix.md, the oracle wins
     for parity: fix the doc. Where following it would break decision 7 or 15, stop and propose a delta. Never ship a
     silent difference.
   - **Never leave loopback.** No test, mock or smoke step contacts Copilot. Probe P-V is deferred to 0006.
   - **Cut line (pre-agreed).** If the run nears its budget after Part A is green, Part B (B2, B3, their rows, the
     harness-and-ci.md guard row and the performance.md micro entry) moves whole to
     `goals/0005b-deprecated-field-guard-bench-micro.md` (Ready, prerequisite 0005). The evidence names the cut. Rows
     are never thinned. Part A alone is mergeable and fully implements decision 15 for Chat. Part A itself has no
     inner cut: the legacy upgrade, validation and shaping ship together, so `main` never rejects or silently drops
     a deprecated Chat field. If Part A overruns, stop and report.
   - No OS-specific code is expected. If some becomes necessary, it goes under `Platform/`.
4. **Out of scope.**
   - Error dialects and upstream error-body normalization (0006).
   - Probe P-V and any `X-GitHub-Api-Version` change (0006 activation).
   - `RequestBufferLease` (0007).
   - Wire selection beyond the chat default, and the Messages/Responses wires (0006-0010).
   - `modelRewrites`, family fallback and other routing policies (0011).
   - Queue, retries beyond the existing 401 replay, timeouts and overload fallback (0012).
   - M365 (0019b).
   - Request activity and dashboard effects (0016). The outcome object is the seam.
   - `bench macro`/`equivalence` re-runs (0022). S1/S2 rows stay `stage: pre-parity`.
5. **Evidence plan** (`docs/evidence/0005-chat-completions-parity.md`, the 0002c canonical layout).
   - **Mutation proofs (owner rule, binding; 0002c format).**
     - One mutation per run, never batched. Logs go to `docs/evidence/0005-chat-completions-parity/mutations/<id>.red.txt`
       and `<id>.green.txt`, with the `commit:`/`command:`/`mutation:`/`- `/`+ ` header. The table links them
       relative to the `.md` file: `[red](0005-chat-completions-parity/mutations/<id>.red.txt)`.
     - The command is `dotnet test tests/<Project>/<Project>.csproj -c Release -p:RestoreLockedMode=true --
       --treenode-filter "/*/<Namespace>/<Class>/*" --output detailed --show-test-results all` (class or narrower;
       host env prefix as in 0004's logs), or `dotnet fsi build.fsx self-test` for harness cases. The green log
       carries `restored:`.
     - The table uses the canonical header `| Id | Mutation | Test | Red log | Green log | Result |`. Each row cites
       fully qualified test names copied from that red log.
     - A mutation without a red log is `not run`. A mutation that does not compile is not evidence.
     - Every right-hand-column entry above gets its own id (about 60 in Part A). `evidence-guard` must pass.
   - Under `probes/`: the oracle generator script text, its exact command, the Bun version, and the ghc-proxy
     commit; the Q7 stream probe (`runStrategy` + chat strategy + `sseAdapter`) script, command and output.
   - A ghc-proxy rule -> op -> fixture -> test table covering every bullet of sections B-E.
   - JIT/AOT counts per RID, the filtered counts, and the smoke output with the S1 upstream check.
   - The P-V deferral note (operator Q2).
   - The dated OpenAI deprecation citation (Part B).
6. **Mergeable alone.** Yes.
   - Every 0001-0004 smoke case stays green: S1/S2 client bytes are unchanged by no-op projection.
   - Behavior changes only on `/chat/completions` and its `/v1` alias: shaped upstream body and headers, local 400s,
     projected responses.
   - Size: Part A about 18 h. Rewriter and scanner 3.5 h, validation incl. details order and Content-Type 2.5 h,
     patch list and producers 2 h, legacy upgrade 2 h, headers and marker 1.5 h, response frames 1 h, oracle
     fixtures and RFC 6902 patches 1.5 h, evidence and about 60 mutation ids 4 h (the long pole; expect overrun
     there). Part B about 2.5 h. The cut line applies, and the rule is stop and report, never thin a row.

## Design-doc edits this goal makes (same PR, each with its reason)

- **canonical-ir.md section 5:**
  - `chat_message_content_normalize` is corrected (empty parts removed before counting; `""`/`[]` -> `null` only
    with `tool_calls`).
  - `subagent_marker_emptied` covers originally-empty text, and a `user` message with `content: null`.
  - New predicate `chat_delta_role_dropped`, replacing the unnamed "when it is `developer`".
  - `current_spelling_present` means present and non-null; `<turn>` in `call_fn_<turn>` is the client index.
  - Op 1 notes `stop: []`/`tools: []` kept and `stream: null` removed. Op 2 notes `tool_call_id`/`tool_calls` kept
    only on their roles. Op 6 counts a non-null client `stream_options`.
  - The header list adds `X-Parent-Agent-Id`, `X-Client-Machine-Id`, the empty-`X-Interaction-Type` rule and the
    absent-vs-empty fallback rule.
  - Response projection gets the mode rule, the framing rule (incl. multi-`data:` joining) and the
    unprojectable-frame rule.
  - The order note: all removals, positions, initiator and vision are computed over the post-removal sequence.
- **canonical-ir.md section 4:** the version table records P-V as deferred to 0006 (operator Q2), generative POSTs on
  `2025-04-01`. Under Part B, the dated Chat deprecation citation.
- **canonical-ir.md section 7:** the `<case>.oracle.*` files and the `meta.deltas` RFC 6902 integrity rule.
- **parity-matrix.md:**
  - Chat rows get their status; the legacy inbound fields (Chat) row is implemented, with the orphan-`function` 400
    under decision 7.
  - New deltas: `chat-validation-details` (client; `exclude`), `chat-validation-current-fields` (client; `exclude`),
    `chat-duplicate-keys` (client; `exclude`), `chat-invalid-utf8` (client; `exclude`), `chat-content-type` (client;
    `exclude`), `chat-response-no-choices` (client; `exclude`), and, per Q11, `chat-diagnostic-headers` (client;
    `exclude`; notes ghc-proxy's own `x-request-id`, `server.ts:295`).
  - `chat-token-field` is extended to a client-sent `max_completion_tokens` forwarded where ghc-proxy writes the
    default as `max_tokens`.
  - The 0001 error-type note becomes "resolved for chat in 0005".
- **slice-map.md and `.harness/slice-dependencies.txt`:**
  - `Kernel/JsonRewrite` types;
  - `OpenAiChatProtocol` (`OpenAiChatRequestValidator`, `OpenAiChatRequestFacts`);
  - `CopilotChatWire` (`CopilotChatPatchPlan`, `CopilotChatFrameProjection`, the legacy producers);
  - `ModelResolution`, and `CopilotRequestHeaders` (`InitiatorResolution`, `SubagentMarker`);
  - new row `ModelResolution -> ModelCatalog`.
- **harness-and-ci.md:** the smoke S1 upstream check. Under Part B, the guard row ownership and `self-test` cases.
- **performance.md:** S1/S2 are now passthrough-patched. Under Part B, the micro entry.
- **`bench/scenarios/known-deltas.json`** gets entries for the new delta ids once that file exists (0022).
