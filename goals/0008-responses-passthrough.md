# 0008 - Responses passthrough: ingest validation, unconditional shaping, stream identity, terminal observation, resources, built-in tools

Status: Done (PR #20)
Prerequisites: 0005 merged (`a7a9701`). Functionally independent of 0006/0007, but it **reuses 0006's terminal error
mapping, unknown-route fallback, `SseFieldRule`, the `ModelProfile`/`CopilotModelQuirks` types and the engine dispatch
extraction**, so it is authored on top of 0006 (see "Stacking"): branch from `main` once PR #16 (0006) has merged; if
it has not merged when this goal is dispatched, stack on `feat/0006-messages-native-passthrough` under
`briefs/stacked-goal-guidance.md` (the operator rebases after #16 merges). Do not re-implement any 0006 seam on `main`.
Expected rebase conflicts: `GenerativePipelineRunner.cs` (0007 also edits it), `PassthroughDecision.cs`, `MockEndpointMap.cs`,
`GhcpEndpointMap.cs`, the parity-matrix delta table and `.harness/slice-dependencies.txt` (keep both sides' rows).
Merge prerequisite: 0002d (self-test zero-match fix, R-SELFTEST); this goal does not implement R-SELFTEST.
Design: [canonical-ir](../docs/design/canonical-ir.md) sections 3 (dialect, `ProxyError`), 4 (deprecated-field list,
Responses rows; fidelity rule 6), 5 (vocabulary, `CopilotResponsesWire`, stateful frame producer, frame observers,
`InitiatorResolution`), 7 (fixtures, oracle integrity rule); [parity-matrix](../docs/design/parity-matrix.md) (routes
`/responses*`, status table "unknown model on Responses", Responses shaping/terminal/identity/built-in rows, deltas
`deprecated-dropped`, `legacy-upgrade`, `gpt5-shims`, `queue-pending`, `runtime-error-message`, `diagnostic-headers`);
[design.md](../docs/design.md) decisions 7, 8, 15, 16; [performance](../docs/design/performance.md) (S7).
Parity rows: `POST /responses` root+v1; `POST /responses/input_tokens`; `GET /responses/:id`,
`GET /responses/:id/input_items`, `DELETE /responses/:id` (forwarded); unconditional Responses shaping; Responses
terminal observation; stream identity stabilization; built-in tools (`web_search*`, `x_search`: the `ghc-search`
surface); unknown-model 400; `useFunctionApplyPatch` shim; Copilot header profile and subagent markers (responses,
incl. `input_tokens`); legacy inbound fields (Responses).
Reference: ghc-proxy v0.12.6, `a2ace26` (read-only at `Q:/repos/ghc-proxy`; zod 4.6.7, Elysia 1.4.29,
fetch-event-stream 0.1.6). Lines verified 2026-12-18 by the author (code read + Bun 1.4.5 probes `p1`-`p8`, scratch
`$TMP/g8probe/`, fetch stubbed, loopback only):
- routes: `src/server.ts:55-64,340` (`createResponsesRoutes()` mounted at root **and** `/v1`), `src/routes/responses/route.ts:21,35,46,57,70`
  (`POST /responses`, `POST /responses/input_tokens`, `GET /responses/:responseId/input_items`, `GET /responses/:responseId`,
  `DELETE /responses/:responseId`; no cancel, no compact, no list);
- create: `src/routes/responses/handler.ts:57-125` (`afterTransform` order), `:172-219` (tool transforms), `:225-255`
  (`strict` three states, probe 2026-08-06), `:263-264` (store), `:277-323` (item filter), `:325-361` (remote image),
  `:109-120` (unknown model / endpoint 400s), `:127` (initiator, vision on the final payload);
  `src/routes/responses/capabilities.ts:4-12` (bridge eligibility, 0010);
- shaping: `src/translator/responses/function-schema.ts:3-17` (13 annotations), `:24-81` (recursion, `properties`
  exception), `:101-111` (stripping "currently inert", probe 2026-08-06); `src/transform/responses-upstream.ts:33-61`
  (`shapeResponsesUpstreamPayload`: compaction -> phase -> context management -> parameter filters -> floor -> `stream:null`),
  `:63-88` (terminal observers); `src/transform/responses-input.ts:25-47` (phase strip);
  `src/transform/parameter-filter.ts:16-32,57-130` (reasoning filter, `*-codex` exemption = deleted shim),
  `:192-222` (floor 16, probe 2026-07-26), `:239-324` (effort clamp, `grok-4.5` + `none`, probes 2026-08-04/2026-07-26);
  `src/lib/config.ts:85` (`DEFAULT_USE_FUNCTION_APPLY_PATCH = true`), `src/state/config-store.ts:37`;
- ingest: `src/ingest/validation/responses.ts:22-80,136-163,219-266,329-439` (zod schema, `param:"openai.responses"`,
  `"openai.responses.input_tokens"`), `src/ingest/validation/shared.ts:86-146,202-217`, `src/ingest/responses.ts:12`;
- markers/headers: `src/core/capi/subagent-marker.ts:33-53,252-343` (`sanitizeResponsesInputItem` only touches
  `type:"message"` items, `:285-288`), `src/core/capi/request-context.ts:29-54`,
  `src/transform/context-management.ts:23-36,112-131` (`hasAgentInitiator`, vision), `src/clients/api-config.ts:20,52-98`;
- stream: `src/routes/responses/strategy.ts:20-114` (`processStreamChunk`: one parse, response id, item seeds keyed on
  the SSE `event:` name, `item_id` rewrite, terminal detection), `:129-172`; `src/lib/execution-strategy.ts:84-95,136-144`
  (`passthroughSSEChunk` keeps `event` and `id`); `src/lib/sse-adapter.ts`; `src/clients/copilot-client.ts:30,239-272,445-467`;
- resources: `src/routes/responses/resource-handler.ts:49-62,93-191`, `resource-dispatcher.ts:28-85` (`input_tokens`
  = `{...payload, store:false}`, `:64`), `src/clients/copilot-client.ts:477-542,575-621`;
- errors: `src/lib/error.ts:178-268` (`upstreamErrorType`, `throwUpstreamError`), `src/server.ts:129-212`;
- dated Copilot notes: `docs/responses-upstream-notes.md:5-28` (2026-03-11, 2026-04-30, 2026-08-25: `store:true` ->
  400, resources 404, `previous_response_id` 400), `docs/investigation-responses-404.md:5-53,81`,
  `docs/research/builtin-tool-support.md:8,26-47` (2026-08-04).

## Why

Codex-style clients and `ghc-search` speak OpenAI Responses. ghcp has no `/responses` route, so every such request
gets 404. This goal adds the Responses client protocol on the passthrough-patched tier that 0005 built and 0006
generalized: ghc-proxy's ingest validation, every unconditional Copilot sanitizer as `CopilotResponsesWire` patch ops,
the stateful stream-identity frame producer, the terminal observer, the resource routes and the header profile. The
configurable policies (compaction, context management, user parameter filters) stay in 0011, the Chat bridge in
0010, the emulator in 0015.

## Starting point (code after 0006, read at `7bb429e` on `feat/0006-messages-native-passthrough`)

- `ClientProtocol.OpenAiResponses` and `UpstreamWire.CopilotResponses` exist (`Kernel/Wire`). The runner
  (`GenerativePipelineRunner.cs:47-67`) dispatches Chat and Messages only and throws a 400 "Unsupported client
  protocol" for anything else; `PathFor` (`:262-268`) throws `NotSupportedException` for the Responses wire.
  `PassthroughDecision.Decide` returns `Translated` for an unknown client (`PassthroughDecision.cs:57-58`).
- Vocabulary: `JsonPatchPredicate.ResponsesUnresolvableItem`, `ResponsesBeforeLatestCompaction` and
  `JsonSubtreeProducer.ResponsesToolNormalize` are declared without implementation. After 0006 an unimplemented member
  **throws** (`JsonRewritePredicates.cs`, `JsonRewriteProducers.cs` default arms), so this goal must implement each
  member it uses. `JsonStringTransform` has `SubagentMarkerStrip` only. There is no frame-patch member and no
  stateful frame producer; canonical-ir.md section 5 names one (`ResponsesStreamIdentityPatch`).
- LOC: `JsonRewriteStream.Frames.cs` is 743 lines, `JsonRewriteStream.cs` 619, `JsonRewriteProducers.cs` 476,
  `GenerativePipelineRunner.cs` 369. No file may pass 800 and no new `loc-ratchet` row may be added (split instead);
  Responses code goes in new files (`JsonRewriteResponsesPredicates.cs`, `JsonRewriteResponsesProducers.cs`, and a
  per-protocol runner partial such as `GenerativePipelineRunner.Responses.cs`).
- `ModelResolver.Resolve(id, scope)` (`ModelResolver.cs`) has scopes `Chat` and `Messages`; only `Messages` runs the
  Claude family step. `ModelProfile` exposes `SupportsEndpoint`, `ReasoningEffort`, `MaxOutputTokens`.
  `CopilotModelQuirks` has the two Messages sets; the unranked-effort reject list (`grok-4.5` + `none`, canonical-ir.md
  section 4) is not implemented.
- Errors: `ProxyErrorMapping.Map` (Kernel/ProxyErrors) is total; `UpstreamFailureException.FromResponseAsync(defaultMessage, ...)`
  implements `throwUpstreamError`; `ErrorDialect.ForPath` returns OpenAI for every `/responses*` path;
  `OpenAiErrorEncoder` (OpenAiChatProtocol) writes the OpenAI envelope; `UnknownRouteEndpoint` answers JSON 404s.
- SSE: `SseFrameReader(SseFieldRule.FetchEventStream)` and `CopilotMessagesFrameWriter` exist; the Messages writer
  drops `id:` (ghc-proxy's native strategy keeps only `event`/`data`), Responses must keep it.
- Config: `useFunctionApplyPatch` is parsed but registered as pending for 0011
  (`GhcpConfigKeyRegistry.cs:92`, `AppliedInThisBuild: false`); ghc-proxy's default is **true**.
- Mock: catalog `claude-opus-5.5` advertises `/responses`; no `/responses*` endpoint is served. No catalog entry has
  `supports.reasoning_effort` for a Responses model.
- No `.harness/deprecated-fields.json` exists unless 0005b has merged (see "Stacking").

## Oracle findings this contract pins (author probes 2026-12-18; the implementer re-runs them under `probes/`)

- **Routes.** `POST /responses`, `/v1/responses`, each with one trailing slash; `POST .../responses/input_tokens[/]`;
  `GET .../responses/{id}[/]`, `GET .../responses/{id}/input_items[/]`, `DELETE .../responses/{id}[/]`. 404 (OpenAI
  `not_found_error`): `/V1/Responses`, `/v1/responses//`, `/api/v1/responses`, `GET`/`PUT /v1/responses`,
  `POST /v1/responses/{id}`, `POST /v1/responses/{id}/cancel`, `POST /v1/responses/compact` (probe `p1`).
- **Body parsing** (Elysia, same as 0005): malformed/empty JSON -> `400 Bad Request` body; missing or `text/plain`
  content type -> root `invalid_type`; `Application/JSON` -> root `invalid_type`; `application/json; charset=utf-8`
  accepted; duplicate keys last-wins (`p2`).
- **Validation** (`openai.responses`, all top-level schemas `.loose()`): known fields except `model` are
  `.nullable().optional()`; `model` is a required string of length >= 1 on create and optional on `input_tokens`.
  `superRefine`: any `top_k` key -> `["top_k"]` custom `top_k is not supported by the OpenAI Responses API`;
  truthy `previous_response_id` with truthy `conversation` -> `["previous_response_id"]`; `tool_choice.name` must name
  a declared `function` tool (or the `custom` `apply_patch` while `useFunctionApplyPatch` is on) or a declared `custom`
  tool, only when `tools` is an array (`["tool_choice","name"]`, messages `...must reference a declared function tool` /
  `...declared custom tool`). `tool_choice` built-in enum excludes `x_search` (`{type:"x_search"}` -> 400, `p7`).
  Zod output reorders keys (known keys in schema order, unknown appended); fixture comparison is canonical (sorted
  keys), so this is not a delta.
- **Create order** (`handler.ts:57-125`, `p3`, `p4`): ingest (validation, marker strip) -> model rewrite/dash-dot
  (written back) -> tool transforms (apply_patch shim, then function-schema normalization) -> `store:false` -> item
  filter -> remote-image 400 -> unknown-model 400 -> endpoint 400 -> phase strip -> parameter filter -> floor ->
  `stream:null` removal -> effort clamp -> headers on the final payload. Consequences pinned: an unknown model with a
  remote image answers the image 400; a remote image inside an orphan `function_call_output` is filtered first, so 200.
- **Unknown model:** `400 {"error":{"message":"The selected model could not be resolved.","type":"invalid_request_error","param":"model"}}`,
  no `code`; model lookup is case-sensitive (`GPT-4.1` -> 400); dash/dot normalization applies (`gpt-4-1` -> upstream
  `gpt-4.1`). **Model without `/responses`** (chat-only, messages-only): `400 ... "The selected model does not support
  the responses endpoint."`, `param:"model"` (bridge default off, `config-store.ts:16-18`; this is ghc-proxy's default
  behavior, so it is parity, not a pending delta).
- **Function schema normalization**: the 13 keys are removed recursively in every object and array element; under
  `properties` the property *names* are not checked (only their values recurse); every other key, including
  `$defs`/`definitions`/`patternProperties`/`enum`/`const`, is descended as if it were a schema. So `$defs:{title:..}`
  loses the definition named `title` and `enum:[{title:"x"}]` becomes `[{}]` (`p4`). ghcp uses the scoped rule
  instead (Q1, section C op 3, delta `responses-schema-annotation-scope`). `strict:null` -> key
  removed, `true`/`false` kept, absent stays absent; `parameters:null` stays `null`. Only `type:"function"` tools.
- **apply_patch shim** (default on): `{type:"custom", name:"apply_patch", ...}` becomes
  `{"type":"function","name":"apply_patch","description":"Use the `apply_patch` tool to edit files","parameters":{"type":"object","properties":{"input":{"type":"string","description":"The entire contents of the apply_patch command"}},"required":["input"]},"strict":false}`
  (original `description`/`format` dropped); other custom tools untouched; with the key `false` the custom tool passes
  unchanged and `tool_choice:{type:"function",name:"apply_patch"}` is the validator 400.
- **store** is set to `false` whatever was sent (`true`, absent, `null`).
- **Item filter**: collects `call_id`s of every `function_call` with a string `call_id` (whole array, order
  irrelevant); removes every `item_reference` and every `function_call_output` whose string `call_id` is not in the set;
  keeps outputs with no or `null` `call_id`, outputs before their call, `custom_tool_call_output` orphans, reasoning
  items. Only-`item_reference` input -> `"input":[]`.
- **Remote image 400**: deep scan of `input` for any object `type:"input_image"` whose `image_url` matches
  `/^https?:\/\//i` -> `400 invalid_request_error`, message `The selected Copilot endpoint does not support external
  image URLs on the Responses API. Use file_id or data URL image input instead.`, `param:"input"`,
  `code:"unsupported_input_image_remote_url"`; data URLs pass.
- **Phase strip**: `phase` removed from items with no `type` or `type:"message"`; other items keep it.
- **Parameter filter** (default rule): a model is a reasoning model when `capabilities.supports.reasoning_effort` is a
  non-empty list; then `temperature` and `top_p` keys are removed whatever their value (`null` included). ghc-proxy keeps
  `top_p` for `*-codex` (deleted shim, decision 16; delta `gpt5-shims`).
- **Floor**: a non-null `max_output_tokens` below 16 becomes 16; no ceiling; `null` kept.
- **`stream:null`** removed; `false` kept.
- **Effort clamp** (`reasoning.effort` against `supports.reasoning_effort`): ranked `low<medium<high<xhigh<max`; an
  unadvertised ranked value drops to the highest advertised ranked value; `none`/`minimal` pass unless the model is in
  the unranked-reject set (`grok-4.5`: `none`, probe 2026-08-04), then the lowest advertised ranked value; nothing
  advertised -> unchanged; `effort:null` unchanged; `reasoning.summary` untouched. Effect `responses.reasoning_effort_lowered`.
- **Marker strip** (ingest): `instructions` emptied -> key removed; string `input` emptied -> `null`; only items with
  explicit `type:"message"` are scanned (an untyped `{role,content}` message keeps its marker and yields no subagent
  context); a string `content` emptied -> item removed; emptied `input_text`/`output_text` parts removed, item removed
  when no part remains. Reminder-wrapper and JS-trim rules are 0005's `SubagentMarkerText`.
- **Forwarded untouched** (by ghc-proxy; ghcp applies op 0 to the first four): `reasoning.generate_summary`,
  `prompt_cache_retention`, `prompt`, MCP `connector_id`,
  `include`, `service_tier`, `truncation`, `user`, `metadata`, `parallel_tool_calls`, `background`,
  `previous_response_id`, `conversation`, `safety_identifier`, `prompt_cache_key`, `prompt_cache_options`, `text`
  (json_schema `schema.title` kept), `stream_options`, client `context_management`, `max_tool_calls`, `top_logprobs`,
  reasoning `encrypted_content`, unknown keys, and a `max_tokens` key (not a Responses field; see "Legacy").
- **Built-in tools** pass untouched (`p7`): `web_search` (with `filters`, `user_location`, `search_context_size`),
  `web_search_preview`, `web_search_2025_08_26`, `x_search` (with `allowed_x_handles` etc.), `file_search`,
  `code_interpreter`, `image_generation`, `mcp`, `local_shell`, `shell`, `computer_use_preview`, `apply_patch` (type),
  custom tools with grammars. A `format` inside a function tool's `parameters` is still stripped.
- **Headers** (create): base profile (`x-github-api-version: 2025-04-01`); `X-Initiator` from `hasAgentInitiator` on the
  final `input` (string/null/`[]` -> `user`; last item without `role` -> `agent`; `assistant` -> `agent`; any other role
  -> `user`), overridden by the interaction type (`conversation-agent|subagent|background` -> `agent`,
  `conversation-user` -> `user`); **no** default `X-Interaction-Type` or `X-Interaction-Id`; the six client context
  headers (`x-session-id` alias) forwarded as on Messages; marker -> `conversation-subagent` + task/session ids;
  `copilot-vision-request: true` iff an `input` item is `type:"input_image"` or has an `input_image` in its `content`
  array (images inside `function_call_output.output` do not count; model vision capability not read). Client
  `openai-beta`, `openai-organization`, `user-agent`, `x-initiator` are not forwarded.
- **Non-stream response** (ghc-proxy oracle; ghcp delta `responses-response-bytes`): upstream 2xx JSON re-serialized,
  client status always `200` (a `201` becomes `200`); a body
  with `status:"failed"` or `error` stays 200 and records `response_failed`; a non-JSON 2xx body (incl. empty) ->
  `500 type:"error"`. `stream:false` + SSE body -> 500 (runtime message). `stream:true` + JSON body -> `200`, empty
  body, **no** `Content-Type`.
- **Stream**: parsed by `fetch-event-stream` (same field rule as 0006) and re-framed by Elysia `sse()` keeping `id`
  (`id: <String(id)>\n`) and a truthy `event`, then `data`; `retry:` and comments dropped; multi-line data joined with a
  raw `\n` in one `data:` line; non-JSON data, JSON non-objects and `[DONE]` pass unchanged; an unterminated trailing
  event is discarded. Client headers `Content-Type: text/event-stream`, `Cache-Control: no-cache`. A mid-stream read
  error ends the stream after the frames sent, without an error event; upstream `error`/`response.failed` events pass.
  No event is ever synthesized. `id` is emitted whenever the parsed event has one, including the empty string
  (`id: \n`) and a value containing NUL. A bare `id` line yields none. The last id is not repeated on later events.
  `retry:` is never emitted (valid or not). Each edge has a generated fixture.
- **Stream identity** (`strategy.ts:40-114`, per-request state): for every JSON-object frame with a `response` object
  whose `id` is a string, the first id wins and later different ids are rewritten to it (any event, not only
  terminal ones). Item seeds are recorded **only** when the SSE `event:` name is `response.output_item.added` or
  `.done` and the frame has a numeric `output_index` and a string `item.id`; a later such frame with a different
  `item.id` is rewritten to the seed. Any frame with a numeric `output_index` and a string `item_id` is rewritten to
  that index's seed if one exists (no seed -> untouched, and it does not create one). `sequence_number` untouched. A
  mutated frame is re-serialized whole; an unmutated frame keeps its bytes.
- **Terminal observation**: terminal = `parsed.type` in `response.completed|incomplete|failed` with an object
  `response`; `status:"failed"` or a truthy `error` -> `Upstream HTTP 200 (response_failed)`; EOF with no terminal and
  no client abort -> `Upstream HTTP 200 (response_stream_eof)`; client abort -> nothing.
- **Upstream errors** (OpenAI dialect): a structured `{error:{...}}` body passes unchanged (no `type` added, extra keys
  kept); empty body -> `{message: <route default>, type}` with defaults `Failed to create responses`,
  `Failed to create response input tokens`, `Failed to get response`, `Failed to delete response`,
  `Failed to get response input items`; other bodies -> trimmed text as `message`; `type` 429 `rate_limit_error`, 529
  `overloaded_error`, else `upstream_error`; only upstream `retry-after` copied (queue-synthesized values are 0012's,
  delta `queue-pending`); timeout before headers -> 504 `timeout_error`; connection failure -> 500 (runtime message);
  missing token -> 500 `Copilot token not found`; 401 refreshed and replayed once.
- **Resources**: retrieve forwards `GET /responses/{encodeURIComponent(id)}` with a rebuilt query
  (`include` multi-valued, each split on `,`, trimmed, empties dropped; output order `include, starting_after,
  include_obfuscation, stream`; unknown parameters dropped); 400s (`param` = the parameter, OpenAI envelope):
  `starting_after` non-negative integer, `include_obfuscation`/`stream` must be `true|false`, `stream=true` ->
  `Streaming retrieval is not supported for GET /responses/{response_id}. Use POST /responses with stream=true instead.`
  with `code:"unsupported_streaming_retrieve"`. `input_items`: output order `include, after, limit, order`; `limit`
  integer 1..100 (`Query parameter limit must be an integer between 1 and 100.`), `order` `asc|desc`
  (`Query parameter order must be "asc" or "desc".`). DELETE drops every query parameter. Resource headers: base profile +
  client context headers, no `X-Initiator`, no vision. 2xx -> `200`, valid JSON bytes verbatim (ghc-proxy re-serializes;
  delta `responses-response-bytes`); 2xx with empty body (e.g. 204) -> 500 (runtime message); non-2xx -> the upstream
  rule above. `input_tokens`: validated (`openai.responses.input_tokens`,
  `model` optional), op 0 (ghcp, delta `deprecated-dropped`), marker-stripped, then `{...payload, store:false}` and
  nothing else (no model resolution, no filters, no item removal, no floor).

## Scope

### A. Responses route and ingest validation (`Responses` slice + `OpenAiResponsesProtocol`)

- `ResponsesEndpoint` maps `POST /responses` and `POST /v1/responses` (one registration list, trailing slash accepted
  as 0006 does for Messages). The handler reads the body exactly as `MessagesHandler` does (buffer ownership moves to
  the runner in 0007; whichever goal lands second adapts) and calls
  `GenerativePipelineRunner.ExecuteAsync(context, ClientProtocol.OpenAiResponses, ...)`, with the terminal mapping and
  `OpenAiErrorEncoder`. Wrong methods on these paths -> the 0006 JSON 404.
- `OpenAiResponsesRequestValidator` reproduces the zod schema rule by rule (`validation/responses.ts:22-439`) with the
  same comparison mode as 0005/0006 (ordered `(path, code)` + verbatim `custom` messages, union flattening, dedup, 200
  truncation, zod key order of issues), `param:"openai.responses"`; the `input_tokens` variant
  (`openai.responses.input_tokens`, `model` optional) is the same validator with a mode argument.
  Item/content/tool schemas as in the reference (message roles `user|assistant|system|developer`, `phase`
  `commentary|final_answer`, `function_call` `call_id`/`name` >= 1, `function_call_output.call_id` nullable/optional,
  reasoning, `compaction{id, encrypted_content}`, `item_reference{id}`, unknown item types accepted;
  `input_image` needs `image_url` or `file_id`, `detail` `low|high|auto|original`; `input_file` needs one of
  `file_id|file_url|file_data` and `filename` with `file_data`; `prompt_cache_breakpoint{mode:"explicit"}` on text and
  image parts; function tool `name` >= 1, `parameters` object|null, `strict` bool|null, `description` string|null; other
  tool types accepted; the `tool_choice` union incl. the built-in enum, `function`, `mcp`, `custom`, `allowed_tools`).
  The three `superRefine` rules above, run after field issues and skipped on an aborting issue exactly as zod does
  (author probe `p2`; the implementer adds a `zod`-order probe like 0006's).
- ghcp additions (deltas, same as 0005/0006): duplicate keys and invalid UTF-8 -> exact `Bad Request` body
  (`responses-duplicate-keys`, `responses-invalid-utf8`); Content-Type matched case-insensitively
  (`responses-content-type`).

### B. Model resolution and decision (`ModelResolution`, `GenerativePipeline`)

- `ModelResolutionScope.Responses` (new member, skips the Claude family step like `Chat`; 0011 widens it under D5).
- `PassthroughDecision` for `OpenAiResponses`: `PassthroughPatched` on `CopilotResponses` iff the resolved model is in
  the catalog and advertises `/responses`; otherwise a `Rejection` with ghc-proxy's unknown-model 400 or endpoint 400
  (the Chat bridge is 0010; ghc-proxy's default config gives the same 400). The rejection is raised at ghc-proxy's
  position in the order (after tool transforms, store, item filter, remote image), so the facts scan evaluates the
  remote-image rule first. `ForwardRaw` is never chosen. S7 asserts `passthrough-patched` directly.
- `CopilotModelQuirks.RejectedUnrankedEfforts = {grok-4.5: [none]}` with the dated citation in a comment
  (canonical-ir.md section 4 quirk list). `ModelProfile.IsReasoningModel` = `supports.reasoning_effort` non-empty.

### C. `CopilotResponsesWire` request ops (canonical-ir.md section 5, renumbered by this goal)

Each op is one `JsonRewriteOp`. Facts come from one `OpenAiResponsesRequestScanner` pass (marker emptiness, item
filter marks, remote-image hit, last post-removal item role, image presence, tool kinds, `tool_choice` target).
Numbers are the execution order.

0. **Legacy upgrade** (decision 15), per the deprecated-field list (section G): `reasoning.generate_summary` -> upgrade
   to `reasoning.summary` (current spelling wins when present and non-null; effect
   `deprecated_field_upgraded:reasoning.generate_summary`; owner-approved parity behavior, operator Q2 2026-12-18,
   recorded under delta `legacy-upgrade`); `prompt_cache_retention` -> `RemoveAtPath`, counted
   `lossy_field_ignored:prompt_cache_retention`; `prompt` (non-null) and an MCP tool with `connector_id` ->
   `400 invalid_request_error` with `param` `prompt` / `tools[i].connector_id`, before any other op (local
   pre-dispatch check, not 0007's `SemanticFieldList`). Delta `deprecated-dropped`. `max_tokens` is not a Responses
   field: it is forwarded as an unknown key (fidelity rule 6), not upgraded and not listed.
1. **Marker strip** (`RewriteString subagent_marker_strip` on `instructions` and on `input` string / `type:"message"`
   item text; `RemoveAtPath instructions` when emptied; `SetAtPath input null` when a string input empties;
   `RemoveArrayElementsWhere subagent_marker_emptied` on `input` items and their `content` parts). Untyped messages
   are not scanned (parity; pinned case).
2. **Model** `SetAtPath model <ResolvedModel>` when it differs (same op as Chat/Messages).
3. **Tools** `ReplaceSubtree tools[i] responses_tool_normalize` for each tool the scan marked: apply_patch shim when
   `useFunctionApplyPatch` is on (section E), then the annotation strip on `parameters` of `type:"function"` tools and
   the `strict` rule. Effects `responses.function_apply_patch:<n>`, `responses.function_schema_normalized:<n>`.
   Traversal (operator Q1, 2026-12-18: scoped rule): the same 13 keys are removed; `properties`, `$defs`,
   `definitions`, `patternProperties` and `dependentSchemas` have their member *names* exempt and their values
   recursed as schemas; `enum` and `const` values are not descended; every other key is descended as in ghc-proxy.
   Output differs from ghc-proxy only where ghc-proxy corrupts the schema; delta `responses-schema-annotation-scope`
   (upstream, `exclude`), added to parity-matrix.md by this goal.
4. **`SetAtPath store false`** (effect `responses.store_disabled` when the value changed).
5. **`RemoveArrayElementsWhere input responses_unresolvable_item`** (effect `responses.input_items_filtered:<n>`).
6. **Remote image** -> the 400 above when the scan saw a hit in a surviving item.
7. (decision: unknown-model / endpoint 400, section B.)
8. **Phase** `RemoveAtPath input[*].phase` on items with no `type` or `type:"message"`.
9. **Parameter filter** `RemoveAtPath temperature`, `RemoveAtPath top_p` for a reasoning model (key presence).
10. **Floor** `ClampNumber max_output_tokens min 16` (non-null numbers only).
11. **`RemoveAtPath stream when null`**.
12. **Effort clamp** computed at plan time from `ModelProfile` and emitted as `SetAtPath reasoning.effort <value>`
    (same technique as 0006 op 4).

The configurable ops of canonical-ir.md section 5 (compaction slicing, context-management injection, user parameter
filters, `ReplaceDefault`) are **not** implemented; their keys stay pending for 0011. The op list keeps their slots
in ghc-proxy's order (compaction before 8, context management between 8 and 9, user filters with 9) as comments so
0011 inserts without reordering.

**Headers** (`InitiatorResolution.BuildResponsesHeaders`): as pinned above. Turn inference reads the last item of
the post-op `input`. `copilot-vision-request` from the scan. No `X-Interaction-Type`/`X-Interaction-Id` defaults.

### D. Response handling (Responses)

- Mode from the post-patch `stream == true`. Non-stream: the upstream 2xx JSON is returned verbatim with status 200
  and `Content-Type: application/json` when it parses as one JSON value (delta `responses-response-bytes`, client,
  canonical-equal; same choice the operator accepted for Messages in 0006 Q5); non-JSON -> 500; the outcome records
  `response_failed` for `status:"failed"` or a truthy `error`.
- Stream: `SseFrameReader(SseFieldRule.FetchEventStream)` -> `CopilotResponsesFrameWriter` (Elysia `sse()` framing
  **with** `id:`), one `data:` line per original line (delta `responses-sse-multiline`, the 0006 Q3 choice).
- **`ResponsesStreamIdentityPatch`** (the one stateful frame producer): per-stream `FrameFacts` = first response id +
  `output_index -> item id` map, seeded from the **SSE event name** as pinned (design edit: canonical-ir.md said
  structure only). It applies identity replacements and superseded duplicate-member deletions from the shared
  frame scan without another parse. An untouched frame retains its bytes; on ID drift the writer keeps the winning
  values and preserves unaffected spans (serialization differences from ghc-proxy are covered by `responses-response-bytes`).
- **`ResponsesTerminalObserver`** shares the frame parse and sets `PatchOutcome.Terminal` to `None`,
  `ResponseFailed` or `ResponseStreamEof`; client abort leaves `None`. `RequestActivity` wiring stays 0016.
- `stream:true` + JSON -> 200 empty, no `Content-Type`; `stream:false` + SSE -> 500; mid-stream failure ends without
  an error event and adds `stream_upstream_failed`. Response headers follow 0006's one `diagnostic-headers` rule.
- Errors: the runner throws `UpstreamFailureException` with the route default message; `ProxyErrorMapping` and
  `OpenAiErrorEncoder` do the rest (no new mapping code).

### E. `useFunctionApplyPatch` becomes applied here

The shim is on by default in ghc-proxy and Codex sends a custom `apply_patch` tool, so parity needs it now. The
registry row (`GhcpConfigKeyRegistry.cs:92`) changes owner to 0008 with `AppliedInThisBuild: true`.
`GhcpApplication` reads the resolved bool from `GhcpRuntimeOptions` once and passes it as a plain `bool` (or a
`Kernel` record) into the Responses plan and validator. 0006 does the same for `ModelFallbackSelection`
(`GhcpApplication.cs:64`). Neither `CopilotResponsesWire` nor `OpenAiResponsesProtocol` references a
`GhcpConfiguration` type, and no `slice-dependencies.txt` row is added for it. Config tests: absent -> on, `false` -> off, `true` -> on, invalid -> warning + default on (0004
resilience). parity-matrix row 90 and goal 0011 are edited to drop the key from 0011.

### F. Resource routes (`ResponsesResources` slice)

- `ResponsesResourcesEndpoint` maps `POST /responses/input_tokens`, `GET /responses/{id}`,
  `GET /responses/{id}/input_items`, `DELETE /responses/{id}` at root and `/v1` (trailing slash accepted). Query rules,
  400 messages, id encoding (`resp_a%2Fb` stays `%2F` upstream), header set and response rules exactly as pinned.
- `UpstreamDispatcher` gains `GetAsync`/`DeleteAsync` (or one method with a verb) with the same bearer, header profile,
  401 replay and timeout behavior as `PostAsync`; no retry (ghc-proxy's `retryable:true` retries are queue behavior,
  0012; delta `queue-pending` extended to resource routes).
- `input_tokens`: validator (input_tokens mode), then op 0 (legacy upgrade / drop+count / 400, the same list as
  create, delta `deprecated-dropped`), then the marker strip op, then `SetAtPath store false`. No other op and no
  model resolution: an unknown or absent model is forwarded.
- Emulator mode (`responsesOfficialEmulator`) stays pending for 0015.

### G. `deprecated-field-guard` Responses list

`.harness/deprecated-fields.json` gains `responses: ["reasoning.generate_summary", "prompt_cache_retention",
"prompt", "tools[*].connector_id"]` with their actions. Citations, re-checked by the implementer against the current
OpenAI reference (`developers.openai.com/api/reference/resources/responses/methods/create`, which
`platform.openai.com/docs/api-reference/responses/create` now redirects to):
- MCP `connector_id`: "This field is deprecated for models released after September 1, 2026. Use `server_url` ... or
  `tunnel_id` ..." (fetched 2026-12-18 by the author);
- `prompt`: saved prompts shut down 2026-11-30 (canonical-ir.md section 4); the implementer quotes the current line;
- `prompt_cache_retention`: "Use `prompt_cache_options.ttl` instead" (canonical-ir.md section 4); re-quote;
- `reasoning.generate_summary`: upgraded by owner decision (operator Q2, 2026-12-18; older spelling of the same knob,
  decision 15 "upgrade wherever an equivalent exists"). The implementer still searches the whole reference page and
  cites a deprecation line if one exists; either way the row's action is `upgrade` and its source is the owner
  decision.
Fixture mode scans `*.out.responses.json` and `bench/scenarios/s7/upstream.responses.json`; captures mode reads
`/responses` captures. Captures mode maps `/responses/input_tokens` captures to the `responses` wire list. Resource
GET and DELETE captures carry no body and are skipped. Goal 0005b is already merged; this goal extends its guard
with the Responses list, `input_tokens` capture coverage and `fail-fixture-responses`.

### H. Oracle fixtures and mock

- **Generators (binding; no hand-written oracles).** Every oracle file (`*.oracle.json`, `*.oracle.sse`,
  `*.error.json`, `*.expected.json`, `bench/scenarios/s7/upstream.responses.oracle.json`, and the expected client
  event lists) is the output of a Bun script that imports and executes ghc-proxy `a2ace26` source. A script whose
  output is a literal table, or that imports only `node:*` modules, is not a generator, and its fixtures are not
  evidence. Scripts run from the OS temp dir. Script text, exact command, Bun version and ghc-proxy commit are
  committed under `docs/evidence/0008-responses-passthrough/probes/`. Entry points:
  - request, route, validation, response, stream, error and resource cases: `createServer(...).handle(new Request(...))`
    with `globalThis.fetch` stubbed (non-loopback throws), capturing upstream method, URL, body and headers
    (`Authorization`, `x-request-id` normalized), `authStore.copilotToken` set to a dummy, and
    `configureUpstreamRequestQueue({ maxRetries: 0 })`. `useFunctionApplyPatch` is toggled through
    `configStore.isFunctionApplyPatchEnabled`, as in the author's probe `p4`;
  - terminal observation: the same server with an `onTerminalResponse` spy, or `createResponsesTerminalObservers`
    directly;
  - 429/529: the status/body oracle comes from `throwUpstreamError` + `toErrorResponse` directly (no queue). One
    route-level case per status goes through `createServer`. Its synthesized `retry-after` (review probe: `1` or
    `2`, varying across runs) is recorded as delta `queue-pending` (`exclude`, `retry-after` header only), and ghcp
    asserts exactly one upstream call;
  - ghcp-only outputs (op 0 on `deprecated-dropped`/`legacy-upgrade` cases, the scoped annotation rule) are the
    ghc-proxy oracle plus the RFC 6902 delta of the integrity rule, never a hand-written oracle.
- **Provenance manifest.** Each generator prints one line per written file:
  `wrote <repo-relative path> sha256=<hex>`. The raw stdout is committed as `probes/<script>.out.txt`.
  CodecTests `ResponsesOracleProvenanceTests` (HostTests for the HostTests tree) asserts:
  (a) every oracle file under `Fixtures/CopilotResponsesWire/`, `Fixtures/OpenAiResponsesProtocol/`,
  `Fixtures/ResponsesResources/` and `bench/scenarios/s7/` is named in exactly one manifest, with a matching sha256
  of its committed bytes;
  (b) every `probes/generate-*.ts` contains at least one import whose specifier contains `ghc-proxy/src/`, and calls
  at least one of `createServer`, `throwUpstreamError`, `createResponsesTerminalObservers` or a named ghc-proxy
  transform.
  A hand-edited oracle fails (a). A literal-table generator fails (b).
- **Re-run proof.** On the final committed head, every generator is re-run into a scratch copy of the fixture trees.
  `git diff --no-index --exit-code` against the committed trees must print nothing. The command and its empty output
  are committed as `probes/regenerate.txt`.
- **Fixture catalogs** use non-GPT-5 ids (`gpt-4.1`, `grok-4.5`, synthetic `reasoner-a` with
  `supports.reasoning_effort:["low","medium","high"]`, a chat-only and a messages-only model) so decision 16 greps can
  cover fixtures.
- **Layout**: `tests/Ghcp.CodecTests/Fixtures/CopilotResponsesWire/<case>.{in,oracle,out.responses,meta}.json`,
  `.../CopilotResponsesWire/response/<case>.{upstream,oracle,client}.{json,sse}` + `meta.json`,
  `.../OpenAiResponsesProtocol/invalid/<case>.{in,oracle,error,meta}.json`,
  `tests/Ghcp.HostTests/Fixtures/ResponsesResources/<case>.{request,upstream,oracle,expected}.json`. SSE compared as
  `{id?, event?, data}` event lists (Responses keeps `id`).
- **Integrity rule** unchanged (RFC 6902 deltas, ordered, canonical equality, allowlist). Allowlist: `legacy-upgrade`,
  `deprecated-dropped`, `gpt5-shims`, `responses-duplicate-keys`, `responses-invalid-utf8`, `responses-content-type`,
  `responses-response-bytes`, `responses-sse-multiline`, `diagnostic-headers`, `queue-pending`,
  `runtime-error-message`, `responses-schema-annotation-scope` (Q1).
- **Mock**: `POST /responses` with the scenario/capture/error-injection/stream-gate machinery of `/chat/completions`
  and `/v1/messages`; Part B adds `GET/DELETE /responses/{id}`, `GET /responses/{id}/input_items`,
  `POST /responses/input_tokens`. Catalog gains a Responses reasoning model with `supports.reasoning_effort` and
  `grok-4.5` (`/responses`, `["low","medium","high"]`); pinned catalog bytes updated in the same PR.
- **Bench**: `bench/scenarios/s7/` (`request.json` 20 KB Codex-shaped: function tools with annotations, a custom
  `apply_patch`, `item_reference` + orphan output, a marker, `store:true`; `response.sse` with drifting
  `response.id`/`item_id`; `upstream.responses.{json,oracle.json,meta.json}` under the integrity rule);
  `scenarios.json` gains S7 with `stage: pre-parity`.

## Activation

- No live Copilot call (operator rule from 0005 Q2). The `connector_id` 400 and `store` forcing rely on the dated
  notes above; Copilot's own `store:true` 400 (2026-08-25) is why forcing stays.
- Re-read the reference at `a2ace26`; re-run the author's probes `p1`-`p8` (inputs listed in "Oracle findings") with
  output under `probes/` before writing the matching code. Where a probe disagrees with this contract, follow the probe
  and update the bullet in the same PR.

## Stacking

- Authored on 0006 (PR #16). If #16 is unmerged at dispatch, stack under `stacked-goal-guidance.md`.
- 0007 (Messages <-> Chat) runs in parallel on 0006. Both edit `GenerativePipelineRunner.cs`, `PassthroughDecision.cs`,
  the mock, the endpoint map and the delta table; 0007 also moves buffer ownership into the runner
  (`RequestBufferLease`). Whichever merges second rebases and adopts the other's shape; neither waits.
- After each rebase, `evidence-guard` is re-run. Every row it reports as `MUT.commit-unknown` or `MUT.old-text` is
  re-recorded on the rebased, committed head (commit first, then record). Logs are never edited.
- 0005b: as section G.
- 0009 reuses `CopilotResponsesWire` ops 0-12 on its encoder output and the frame writer/identity patch; 0010 reuses
  the endpoint 400 position for the bridge switch; 0011 inserts the configurable ops into the reserved slots and
  widens `ModelResolutionScope.Responses`; 0012 removes `queue-pending` (incl. resource retries); 0015 replaces the
  resource forwarding with emulator state when enabled; 0016 records `PatchOutcome.Terminal`.

## Done when

1. **Observable pass conditions.**
   - `dotnet fsi build.fsx gate --json` exits 0 with every group `pass`; `guards` report 0 findings; no file over 800
     lines and no new `.harness/loc-ratchet.txt` row.
   - PR CI green on the final pushed head for win-x64, linux-x64, osx-arm64 (`test`, `test --aot`, `smoke`), plus
     `guards` and `egress-deny`.
   - `test --aot`: JIT and AOT CodecTests counts equal on every tier-1 RID; validator, scanner, plan,
     predicates/producers, frame writer, identity patch and observer are CodecTests.
   - Filtered counts (R-COUNTS), at least:
     - `"/*/*/CopilotResponsesWire*/*"` >= **50** (>= 40 request oracle fixtures + integrity + per-op units);
     - `"/*/*/OpenAiResponsesRequestValidator*/*"` >= **35**;
     - `"/*/*/ResponsesToolNormalize*/*"` >= **14**;
     - `"/*/*/ResponsesStreamIdentity*/*"` >= **12**;
     - `"/*/*/ResponsesTerminalObserver*/*"` >= **6**;
     - `"/*/*/CopilotResponsesFrame*/*"` >= **12**;
     - `"/*/*/ResponsesHeaders*/*"` >= **14**;
     - `"/*/*/ResponsesEffortClamp*/*"` >= **8**;
     - `"/*/*/ResponsesParity*/*"` (HostTests) >= **22**;
     - `"/*/*/ResponsesOracleProvenance*/*"` >= **3**;
     - Part B: `"/*/*/ResponsesResources*/*"` (HostTests) >= **20**; `"/*/*/ResponsesResourceQuery*/*"` (CodecTests) >= **12**.
     Every filtered-count command adds `--report-trx --report-trx-filename <Class>.trx --results-directory
     artifacts/counts/<project>/<rid>`. The count is `TestRun/ResultSummary/Counters/@passed`, read with `XDocument`
     (namespace `http://microsoft.com/schemas/VisualStudio/TeamTest/2010`) by `.harness/TrxCounters.fs` (added by
     whichever of 0012, 0007 or 0002d-2 lands first; the others reuse it). A missing TRX, a missing `Counters`
     element, a non-integer attribute or `@failed` > 0 fails the item; a filter that matches no test (exit code 8)
     fails the item. Console text is never parsed. The evidence records `{class, project, rid, passed}` as JSON.
   - `smoke` on every tier-1 RID: existing checks stay green; S7 posted to `/v1/responses` on the published binary:
     the canonicalized mock-captured upstream body equals `bench/scenarios/s7/upstream.responses.json`; the client event
     list equals the expected stream (ids stabilized); `POST /responses` with an unknown model returns the 400 body;
     Part B: `GET /v1/responses/resp_x?stream=true` returns the `unsupported_streaming_retrieve` 400.
   - **Literal and OS checks (no text search).**
     - `LiteralPolicyTests` (HostTests, JIT) opens `Ghcp.dll` with `System.Reflection.Metadata` `PEReader`, decodes
       every method body's IL (`ILOpCode` operand table) and collects `ldstr` operands with their declaring type's
       namespace. It asserts: (1) no operand in any namespace except `Ghcp.Features.GhcpConfiguration` equals or starts
       with `gpt-5`/`gpt5` or ends with `-codex` (ordinal, on decoded strings; decision 16); (2) no operand in
       `Ghcp.Features.CopilotResponsesWire` or `Ghcp.Features.OpenAiResponsesProtocol` equals `max_tokens`. A
       self-check case compiles a planted method into a temp assembly and asserts both rules fire.
     - `ResponsesFixtureModelIdTests` (CodecTests) parses every JSON file under
       `tests/Ghcp.CodecTests/Fixtures/CopilotResponsesWire`, `.../OpenAiResponsesProtocol`,
       `tests/Ghcp.HostTests/Fixtures/ResponsesResources` and `bench/scenarios/s7` with `JsonDocument` and asserts no
       string leaf or property name equals or starts with `gpt-5`/`gpt5` or ends with `-codex`.
     - `platform-guard` rule `R9.os-check-outside-platform` reports 0 findings in `gate --json` (Roslyn-based after
       0002d-1, which this PR rebases onto before merge).
   - **Must-fail.** On `main` (`a2763737`) the S7 smoke's `POST /v1/responses` returns the unknown-route 404 and fails;
     after this goal it passes.
   - Zero IL2xxx/IL3xxx warnings; no new package.
   - Every test `[Timeout(10_000)]` or less; no sleeps; egress detector 0 violations.
   - Self-test results use the R-SELFTEST format shipped by 0002d; Responses fixture and TRX counter cases
     are included in the same results.
   - **Test quality (binding).** Each proof test drives product code and fails under its mutation; every branch the
     implementation adds gets a row; fixtures hold only what an assertion reads.

   | Area | Proof tests (inputs) | Mutation each must catch |
   |---|---|---|
   | Validation (CodecTests) | each rule of section A incl. bounds (`temperature` 2/2.01, `top_p` 1/1.01, `max_output_tokens` -1/`1.5`), every enum, all-nulls body (accepted), `model` null/""/absent (create) and absent (`input_tokens`), `top_k` present (even `null`), `previous_response_id`+`conversation`, `tool_choice` undeclared function/custom, `tool_choice` apply_patch with the key on/off, shim on + function `apply_patch` choice with `tools:[]` (400), no `tools` (no check), `tool_choice:{type:"x_search"}` (400), `input_image` without url/file_id, `input_file` `file_data` without `filename`, `function_call_output.call_id:null` (accepted), unknown item type (accepted), BOM, duplicate keys, invalid UTF-8, malformed/empty body, Content-Type missing/`text/plain`/`Application/JSON`/with charset; compared with oracle `error.json` | a rule removed; `param` changed; nullable rejected; refine run on an aborting issue; apply_patch alias ignored; `x_search` accepted in `tool_choice` |
   | Legacy (op 0) | `generate_summary` alone / with `summary` (current wins) / `null`; `prompt_cache_retention` (dropped, counted); `prompt` (400, `param`); MCP `connector_id` (400 `tools[0].connector_id`); MCP with `server_url` (forwarded); `max_tokens` forwarded unchanged | legacy wins; drop not counted; `prompt` forwarded; `max_tokens` renamed |
   | Request plan (oracle fixtures, >= 40) | every op with probe cases: `schema annotations` (each of 13 keys, depth, `anyOf`, `items`), `properties` named `title`/`id` kept, `required` kept, scoped rule (Q1: `$defs`/`definitions`/`patternProperties`/`dependentSchemas` entry named `title` kept with its value stripped, `enum:[{title}]` and `const:{default}` unchanged), `strict` null/true/false/absent, `parameters:null`, apply_patch on/off, shim on + `tool_choice:{type:"custom",name:"apply_patch"}` (accepted; `tool_choice` forwarded as `custom` while the tool becomes `function`), other custom kept, `store` true/absent/null, item filter (reference, orphan, before-call, no call id, custom orphan, only-reference -> `[]`), remote image (message, nested in output, unknown item, `HTTP://`, data URL, inside orphan -> 200), unknown model + remote image (image 400 wins), unknown model, chat-only/messages-only model (endpoint 400), dash model written back, phase (typed, untyped, reasoning kept), filter on reasoning model incl. `null` values and on non-reasoning model, floor 0/15/16/huge/`null`, `stream:null`/`false`, effort table (xhigh->high, max on an xhigh model, none/minimal passed, `none` on grok-4.5 -> low, `minimal` on grok-4.5 kept, no list, `null`), marker (instructions emptied, string input emptied -> `null`, typed message removed, untyped kept, part removed), built-in tools list unchanged (`web_search` variants with options, `x_search` with handles, mcp, shell, ...), `ghc-search` web and x bodies, forwarded-untouched list | annotation missed at depth; `properties` names stripped; `$defs` names stripped; `enum` descended; `strict:null` forwarded; shim on when off; store not forced; orphan kept; `before-call` removed; remote image check before the item filter; model check before the image check; untyped message marker-stripped; phase stripped on reasoning item; `*-codex` exemption reintroduced; floor applied to `null`; `none` clamped on a non-quirk model; built-in tool altered |
   | Headers | initiator table (string, last user, assistant, function_call_output, system, developer, `[]`, user + `item_reference`), header overrides both ways, no default interaction type/id, six context headers + `x-session-id` alias, marker (subagent + ids, `conversation-user` header still subagent), vision (message image yes, output image no, file_id image yes), client `openai-beta`/`x-initiator` not forwarded | initiator from first item; Chat defaults applied; vision from output; marker ignored |
   | Response (CodecTests + HostTests) | non-stream verbatim + 201 -> 200, failed body -> outcome, non-JSON -> 500, SSE on non-stream -> 500, JSON on stream -> 200 empty without Content-Type; stream framing (`id:` kept, `id:` empty / bare `id` / `id: 0` / NUL in id / no carry-over, `retry:`/comment dropped, multi-line delta, `[DONE]`/non-JSON/`42` untouched, unterminated dropped, CR/CRLF); identity table (`resp_B`/`resp_C` -> `resp_A`, pre-seed delta untouched, drift rewritten, re-added item, no-`event:` added does not seed, seed by `.done`, done drift rewritten, `sequence_number` untouched, unmutated frame byte-identical); observer (completed, incomplete, failed, completed with `error`, EOF, client abort, non-stream failed); mid-stream failure | `id:` dropped; seed taken from `parsed.type`; seed created by an `item_id` frame; rewrite before seed; untouched frame re-serialized; EOF recorded on client abort; error event synthesized |
   | Errors (HostTests) | upstream 400 structured (passed, `retry-after`), 404 `{message:"",code}`, empty-body default per route, text body trimmed, 429/529 types, 429/529: exactly one upstream call (counted), timeout 504, connection 500, missing token 500, 401 replay | `type` added to OpenAI bodies; wrong default message; 504 mapped to 500; 429 retried |
   | Config (E) | key absent/true/false/invalid | key ignored; default off |
   | Resources (Part B, HostTests + CodecTests) | each route root and `/v1`, trailing slash, wrong method 404, retrieve query rebuild (`include=a,b&include=c&starting_after=2&include_obfuscation=false&stream=false&foo=1`), each 400, `stream=true` 400 with code, `input_items` order rebuild and `limit` 0/1/100/101/`x`, `order` bad, DELETE drops query, id `resp_a%2Fb`, 2xx -> 200 verbatim, 204/empty -> 500, upstream 404 passed, headers (no initiator/vision), `input_tokens` (no model, unknown model, `store` forced, marker stripped, `temperature`/`max_output_tokens:1`/`item_reference` untouched), `input_tokens` with `prompt` (400), with `prompt_cache_retention` (dropped, counted), with `reasoning.generate_summary` (upgraded, Q2 owner decision) | query order kept as sent; unknown parameter forwarded; DELETE forwards query; input_tokens gets create ops; `input_tokens` skips op 0; id not encoded |
   | Guard (if G lands here) | `self-test` case `fail-fixture-responses`; captures mode sees a `/responses` and a `/responses/input_tokens` capture | Responses list ignored |
   | Oracle provenance (CodecTests/HostTests) | each fixture tree vs the committed manifests; each committed generator | one oracle byte edited by hand (sha mismatch); a generator whose ghc-proxy import is removed; a fixture not named in any manifest |

2. **Judging artifact.** `gate --json`, the PR CI run id on the final head,
   `docs/evidence/0008-responses-passthrough.md` with `0008-responses-passthrough/` (`mutations/`, `probes/`), the
   fixture trees, the S7 smoke output.
3. **Failure control.**
   - A shaping rule the vocabulary cannot express is a canonical-ir.md change in the same PR with a reason. Known
     edits: the stateful producer seeds from the SSE event name (`FrameFacts` gains the event name); the remote-image
     and endpoint rejections are facts-scan decisions, not ops; `responses_tool_normalize` takes the apply_patch flag as
     a plan input. Any other needs its own reason.
   - Oracle disagreement: the oracle wins; where following it would break decision 7 or 15 or emit a malformed frame,
     stop and propose a delta (done for multi-line SSE and, by operator Q1, for schema over-stripping).
   - Never leave loopback; no live probe.
   - **Cut line (pre-agreed).** Part A = sections A-E, G (or its 0005b move) and the create-route half of H. Part B =
     section F (resource routes, `input_tokens`, dispatcher GET/DELETE) and its mock routes and tests. If the run nears
     its budget after Part A is green, Part B moves whole to `goals/0008b-responses-resources.md` (Ready, prerequisite
     0008). Rows are never thinned. Part A alone leaves `main` compliant: create is complete; resource paths answer the
     0006 JSON 404 (delta `responses-resources-pending`, client, `exclude`, removed by 0008b), which is what ghc-proxy's
     upstream answers for every resource call on current Copilot anyway (404, dated 2026-08-25), but the status class
     still differs for `input_tokens`, hence the delta. Part A has no inner cut; if Part A overruns, stop and report.
4. **Out of scope.** Translation to or from Responses (0009, 0010); the Chat bridge and `unsupported_responses_state`
   (0010); compaction slicing, context-management injection, user parameter filters and `ReplaceDefault` (0011);
   `modelRewrites` (0011); emulator (0015); queue, retries and synthesized `retry-after` (0012); `RequestActivity`
   (0016); CORS (0016); M365 Responses target and `X-Llm-Api-Version` (0019b); `bench macro`/`equivalence` (0022).
5. **Evidence plan** (`docs/evidence/0008-responses-passthrough.md`, 0002c canonical layout).
   - **Commit first, then record.** Code and tests are committed first; each mutation is recorded on that clean
     commit (`commit:` = its SHA, true line numbers), one mutation per run, never batched, never on an uncommitted
     tree; the evidence is committed afterwards. Logs under
     `docs/evidence/0008-responses-passthrough/mutations/<id>.red.txt` and `<id>.green.txt`, LF, UTF-8, <= 64 KiB /
     600 lines, complete raw output (no trimming marker), one complete run summary per invocation, headers
     `commit:`/`command:`/`mutation: <path>:<line>` + `- old`/`+ new` (red) or `restored: <path>:<line>` (green). Command:
     `dotnet test tests/<Project>/<Project>.csproj -c Release -p:RestoreLockedMode=true -- --treenode-filter
     "/*/<Namespace>/<Class>/*" --output detailed --show-test-results all` (or `dotnet fsi build.fsx self-test` for
     harness cases). Table header `| Id | Mutation | Test | Red log | Green log | Result |`; tests cited fully qualified
     (parameterized cases by exact display text) and only those failing in that mutation's own red log. Every
     right-hand-column entry above gets its own id (about 65 in Part A, 11 in Part B). `evidence-guard` passes.
   - Under `probes/`: every generator and probe script, exact command, Bun version, ghc-proxy commit, raw output.
   - A ghc-proxy rule -> op/check -> fixture -> test table covering every bullet of "Oracle findings".
   - The dated OpenAI citations of section G (and the Q2 owner decision for `generate_summary`), the provenance
     manifests and `probes/regenerate.txt`, JIT/AOT counts per RID, filtered counts, smoke output.
   - The merging PR's squash title is `feat: Goal 0008 <title> (#N)`; it makes `Done` the first word of this file's
     `Status:` and of the design.md goal-table cell, and appends `0008-responses-passthrough` to
     `.harness/evidence-frozen.txt`. 0008b, if cut, does the same for its stem.
6. **Mergeable alone.** Yes. Every 0001-0006 smoke case stays green. Behavior changes: new `/responses` routes
   (root+v1), `useFunctionApplyPatch` applied. Chat and Messages unchanged.
   Size: Part A about 13 h (validator 2.5 h, scanner + ops + producers/predicates 3 h, frame writer + identity +
   observer 1.5 h, headers + decision + config 1 h, mock + S7 + smoke 1 h, oracle fixtures + provenance 1.5 h, ~65 mutation ids
   2.5 h); Part B about 3.5 h. One PR if both fit; the cut line above otherwise.

## Design-doc edits this goal makes (same PR, each with its reason)

- **canonical-ir.md section 4:** Responses rows of the deprecated-field list cite the dated OpenAI lines;
  `reasoning.generate_summary` changes from "upgrade (unconfirmed)" to "upgrade (owner decision, operator Q2
  2026-12-18)"; the list applies to `/responses/input_tokens` as well as create; `max_tokens` on Responses noted as
  an unknown key (rule 6), not a deprecated field.
- **canonical-ir.md section 5 `CopilotResponsesWire`:** op list replaced by section C's order (0 legacy, 1 marker,
  2 model, 3 tools, 4 store, 5 item filter, 6 remote image, 7 decision, 8 phase, 9 filter, 10 floor, 11 `stream:null`,
  12 effort, configurable slots named); marker strip moves to ingest position and notes "typed messages only";
  remote-image and endpoint checks named as scan decisions; `responses_tool_normalize` row gets the scoped traversal
  rule of op 3 (Q1); `responses_unresolvable_item` row gets the exact keep rules; headers: no
  interaction defaults, vision rule excludes tool outputs; frame section: `fetch-event-stream` rule, `id` kept,
  identity seeds keyed on the SSE event name, mutated frames rewritten, terminal predicate exact.
- **canonical-ir.md section 4 quirk list:** `RejectedUnrankedEfforts` implemented (0008).
- **parity-matrix.md:** route rows and Responses protocol rows get status; status-table row "Model without
  `/responses` on Responses -> 400 does not support the responses endpoint" added; new deltas
  `responses-duplicate-keys`, `responses-invalid-utf8`, `responses-content-type`, `responses-response-bytes`,
  `responses-sse-multiline`, `responses-resources-pending` (only if cut), `responses-schema-annotation-scope`
  (upstream, `exclude`; operator Q1 2026-12-18: names under `$defs`/`definitions`/`patternProperties`/
  `dependentSchemas` exempt, `enum`/`const` not descended); `legacy-upgrade` gains `reasoning.generate_summary` ->
  `reasoning.summary` marked owner-approved (operator Q2 2026-12-18; ghc-proxy forwards it); `queue-pending` extended
  to resource retries and the route-level 429/529 synthesized `retry-after`; `deprecated-dropped` cites 0008 fixtures
  incl. `input_tokens`; row 90 drops `useFunctionApplyPatch` (applied in 0008).
- **slice-map.md and `.harness/slice-dependencies.txt`:** `Responses` (`ResponsesEndpoint`, `ResponsesHandler`),
  `ResponsesResources`, `OpenAiResponsesProtocol` (`OpenAiResponsesRequestValidator`, `OpenAiResponsesRequestFacts`,
  `OpenAiResponsesRequestScanner`), `CopilotResponsesWire` (`CopilotResponsesPatchPlan`, `CopilotResponsesFrameWriter`,
  `ResponsesStreamIdentityPatch`, `ResponsesTerminalObserver`); rows `Responses -> OpenAiResponsesProtocol`,
  `ResponsesResources -> OpenAiResponsesProtocol`, `CopilotResponsesWire -> OpenAiResponsesProtocol`,
  `CopilotResponsesWire -> ModelResolution`, `ResponsesResources -> CopilotResponsesWire` (op 0 and marker strip on
  `input_tokens`). No row to `GhcpConfiguration` (section E).
## Change log (r1 -> r2, 2026-12-18)

- Review r1 P1-1, P1-2, P2-1, P2-2, P2-3, P3-1, P3-4, P3-5 applied with the reviewer's replacement text.
- P3-2: renumbered as given; the configurable-slot comment positions shift with it (8/9 instead of 7/8).
- P3-3: grep scope applied as given; the note deviates: `git grep -nE` is case-sensitive, so "Codex-style" does not
  match and is allowed; only the lowercase word `codex` is banned.
- P1-1: one bullet added (ghcp-only outputs are oracle + RFC 6902 delta) so op 0 / Q1 fixtures do not read as
  hand-written oracles.
- P1-2: added slice row `ResponsesResources -> CopilotResponsesWire`, which applying op 0 on `input_tokens` needs.
- Operator Q1 (scoped annotation stripping, delta `responses-schema-annotation-scope`) and Q2 (`generate_summary`
  upgrade, owner-approved) applied; all "per Q1"/"Q2 decides"/"only if Q1" conditionals removed.
- **harness-and-ci.md:** smoke S7 and resource checks; mock `/responses*`; guard row (section G).
- **performance.md:** S7 scenario files exist; passthrough-patched asserted.
- **design.md goal table:** 0008 Ready; 0008b listed if cut. **goals/0011:** `useFunctionApplyPatch` removed from its
  key list; its configurable Responses ops insert into the reserved slots.
