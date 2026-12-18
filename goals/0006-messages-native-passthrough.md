# 0006 - Native Messages passthrough, Messages ingest validation, error dialects and terminal mapping

Status: Done (PR pending); was Ready (refined 2026-12-17; contract reviews r1, r2 and r3 check approved by Opus; operator Q2=B and messages-family-native accepted 2026-12-18)
Prerequisites: 0005 (Part A) and 0002c merged to `main` (both merged: 0002c fa6bfe1, 0005 a7a9701; 0004c 73a0fd6).
Branch from `main` after both merge. Not stacked on 0004b/0004c.
Expected rebase conflicts: `GenerativePipelineRunner.cs` (0005b does not touch it; 0004b touches `CopilotHeaders.cs`),
`.harness/deprecated-fields.json` and `DeprecatedFieldGuard.fs` if 0005b merges first (add the Messages list to its
file; if 0005b has not merged, see "Stacking"), the parity-matrix delta table (keep both sides' rows).
Design: [canonical-ir](../docs/design/canonical-ir.md) sections 3 (`ProxyError` table, dialect rule), 4 (fidelity
rule 3 structured output, version table, deprecated-field list), 5 (vocabulary, `CopilotMessagesWire`,
`InitiatorResolution`), 7 (fixture layout, oracle integrity rule); [parity-matrix](../docs/design/parity-matrix.md)
(routes, status table, native Messages shaping row, error dialects row, deltas `anthropic-version`,
`deprecated-dropped`, `legacy-upgrade`); [design.md](../docs/design.md) decisions 7, 8, 15, 16;
[slice-map](../docs/design/slice-map.md); [harness-and-ci](../docs/design/harness-and-ci.md)
(`deprecated-field-guard`); [performance](../docs/design/performance.md) (S3/S4).
Parity rows: `POST /v1/messages` (native); native Messages shaping; error dialects; unknown path -> 404
`not_found_error`; Copilot header profile + `X-Initiator` + subagent markers (messages); legacy inbound fields
(Messages `output_format`); upstream timeout -> 504 (status table, 0001 deferred note).
Reference: ghc-proxy v0.12.6, `a2ace26` (read-only at `Q:/repos/ghc-proxy`; zod 4.6.7, Elysia 1.4.29,
fetch-event-stream 0.1.6):
- route: `src/routes/messages/route.ts:11-30` (`POST /messages` under `group('/v1')`, `server.ts:340`; no root alias),
  `src/routes/messages/handler.ts:24-66` (beta header, image-only check `:47-50`),
  `src/routes/messages/strategy-registry.ts:159-195` (`canUseNativeMessages`, `resolveMessagesStrategyName`),
  `:216-260` (native entry: sanitizer order), `:293-303` (chat entry structured-output 400);
- shaping: `src/transform/sanitize.ts:8-33` (thinking filter), `:124-172` (format gates and `name` reduction),
  `:178-221` (enabled -> adaptive), `:231-261` (`sanitizeOutputConfig`), `:263-301` (`sanitizeCacheControl`),
  `:321-332` (exclusive sampling); `src/transform/parameter-filter.ts:326-360` (`clampMessagesOutputTokens`);
  `src/routes/messages/strategies/native-messages.ts:28-136` (`citations` strip, search-result flatten, frame
  passthrough); `src/transform/beta-headers.ts:1-26` + `constants.ts:1` (beta strip);
  `src/translator/anthropic/{search-result,document,tool-reference}.ts` (flatten text);
  `src/translator/responses/signature-codec.ts:1-63` (carrier detection);
  `src/state/model-cache.ts:18-42,115-154` (quirk sets, capability predicates);
- headers: `src/core/capi/subagent-marker.ts:33-195,345-459` (`withSubagentMarker`, Anthropic strip),
  `src/core/capi/request-context.ts:29-38,74-79`, `src/clients/copilot-client.ts:545-568` (`createMessages`),
  `src/clients/api-config.ts:52-98`;
- model: `src/transform/resolve-model.ts:43-82` (rewrite written back to `payload.model`), `src/transform/model-rewrite.ts:20-49`
  (dash/dot normalization first), `src/lib/model-resolver.ts:14-52` (family defaults, legacy rule, env > file),
  `:67-82` (`resolveModel`: exact id, else `startsWith` `claude-opus-`/`claude-sonnet-`/`claude-haiku-`), called from
  `src/routes/messages/shared.ts:10-15` on the chat strategy only;
- ingest: `src/ingest/validation/anthropic-messages.ts:16-335` (zod schema, `param:"anthropic.messages"`),
  `src/ingest/validation/shared.ts:19-29,122-229`, `src/ingest/anthropic-messages.ts:7-30`;
- delivery: `src/lib/execution-strategy.ts:31-144`, `src/lib/sse-adapter.ts:162-170`, Elysia `dist/utils.mjs:534-547`
  (`sse()` framing), `fetch-event-stream` `esm/mod.js:34-75`, `esm/utils.js:1-18`;
- errors: `src/server.ts:118-238` (`localErrorType`, `NOT_FOUND_MESSAGE`, `toErrorResponse`, `withErrorDialect`,
  `requestTargetsMessages`), `src/lib/error-dialect.ts:12-31` (`isMessagesPath`, trailing-slash normalization),
  `src/lib/error.ts:115-160` (`throwInvalidRequestError`, `fromTranslationFailure`), `:178-268`
  (`upstreamErrorType`, `throwUpstreamError`), `src/lib/timeout-error.ts:28-60`.

## Why

Claude Code speaks Anthropic Messages. ghcp has no `/v1/messages` route, so every Claude Code request gets a 404.
Every local or upstream error is written by `ChatCompletionsErrorEncoder` in the OpenAI dialect, and a timeout
still surfaces as an empty 500 (0001 deferred note). This goal adds the Messages client protocol on the
passthrough-patched tier that 0005 built, expresses ghc-proxy's native sanitizers as `CopilotMessagesWire` patch
ops, reproduces ghc-proxy's Messages ingest validation, and moves error encoding behind one terminal mapping that
answers in the route's dialect. `count_tokens` and the chat/responses fallbacks for non-native models stay in
0007/0009.

## Starting point (code after 0005, read at `00871c0`)

- `Kernel/JsonRewrite` has the closed vocabulary. `JsonPatchPredicate` already lists `MessagesPlaceholderThinking`
  and `MessagesUserTextCitations`; `JsonSubtreeProducer` lists `MessagesOutputFormatToOutputConfig` and
  `MessagesSearchResultFlatten`; `CurrentSpellingPresent` maps `output_format -> output_config`
  (`JsonRewriteEngine.cs:690`). None of the Messages members has an implementation: `JsonRewriteProducers.Produce`
  falls through `_ => node` (`JsonRewriteProducers.cs:30`) and `ShouldRemoveElement` returns `false`
  (`JsonRewriteEngine.cs:712`). `ShouldRemoveProperty`'s default arm is not `false`: it is the facts-marked path
  (`JsonRewriteEngine.cs:672-679`, `facts.IsPathMarked`; same in `JsonRewriteStream.Frames.cs:358-367`), and no
  product code calls `RequestFacts.MarkPath` (`RequestFacts.cs:46`) today. A Messages op would therefore be a silent
  no-op. This goal implements them and makes an unimplemented member throw (failure control), keeping the
  facts-marked mechanism for the predicates that are declared facts-marked.
- `JsonRewriteEngine.cs` is 833 lines and ratcheted at 833 (`.harness/loc-ratchet.txt:2`); it may not grow. Messages
  predicates and producers go in new files, and the predicate/producer dispatch is extracted out of the engine
  (section C, "Engine dispatch").
- `ModelResolver.Resolve` (`ModelResolution/ModelResolver.cs:20-31`) is exact id, else dash/dot normalized
  (`FindByNormalizedId`), else unchanged; it has no family mapping. `ModelFallbackSelection.Resolve`
  (`GhcpConfiguration/ModelFallbackSelection.cs:26-49`) already implements ghc-proxy's family-default and legacy rule
  (`model-resolver.ts:31-52`), but only the banner reads it (`StartCommand.cs:428`). `CopilotChatPatchPlan` writes
  `ResolvedModel` with `SetAtPath("model", ...)` when it differs (`CopilotChatPatchPlan.cs:151-154`).
- `SseFrameReader.Apply` (`Kernel/Sse/SseFrameReader.cs:115-131`) strips exactly one space after the colon and treats
  a line without a colon as a field with an empty value (SSE spec). ghc-proxy's parser does neither (section D).
- `GenerativePipelineRunner.ExecuteAsync` hardcodes `[UpstreamWire.CopilotChat]`, the chat validator and
  `PathFor` throws `NotSupportedException` for any other wire. `PassthroughDecision.Decide` ignores `facts` and
  `profile`; it returns `Translated` for a non-chat client on the chat wire and `ForwardRaw` for any other wire.
- `ProxyErrorKind` has `Internal` and `InvalidRequest` only. `ProxyError` has no `RetryAfter`/`UpstreamBody`.
  `ChatCompletionsErrorEncoder` (in the `ChatCompletions` slice) writes the OpenAI envelope;
  `ChatCompletionsHandler` catches `ProxyErrorException`, `BadHttpRequestException`, `HttpRequestException` and
  `IOException` only. A `TaskCanceledException` from `ConnectTimeout` (10 s, `CopilotHttpClientSetup.cs:72`) escapes.
- Upstream non-2xx responses on the passthrough path are copied raw (`CopyRawResponseAsync`), not normalized.
  `UpstreamFailureException.FromResponseAsync` implements `throwUpstreamError` but only the catalog and usage
  routes use it.
- `CopilotModel` carries `capabilities.limits.max_output_tokens` only; there is no `capabilities.supports`
  (`adaptive_thinking`, `structured_outputs`, `reasoning_effort`). There is no quirk set type.
- `CopilotRequestContext.Read` folds `x-session-id` into `ClientSessionId` at read time, and
  `SubagentMarker.Apply` falls back to the marker `session_id`. ghc-proxy's `withSubagentMarker` re-reads
  `x-session-id` (`subagent-marker.ts:42`), which gives the same result for every header combination (0005 probe
  `emptyCSID`), so no change is needed.
- The mock (`tools/Ghcp.MockUpstream/MockEndpointMap.cs`) serves `POST /chat/completions` only. Its catalog entry
  `claude-opus-5.5` advertises `/v1/messages` with `limits.max_output_tokens: 32000`; `claude-sonnet-4.5` has an
  empty endpoint list. The capture allowlist records `x-initiator` and `x-interaction-type` values only.
- No unmatched-route handling: an unknown path gets Kestrel's empty 404 and a wrong method an empty 405.
- Oracle probes (author, 2026-12-17, Bun 1.4.5, scripts in the OS temp dir importing `Q:/repos/ghc-proxy/src/...`
  read-only; text and outputs go to `docs/evidence/0006-messages-native-passthrough/probes/` as the implementer
  re-runs them) established the behaviors below, which canonical-ir.md section 5 does not yet describe. Each is
  pinned in Scope and corrected in the design docs by this goal:
  - **Routes.** `POST /v1/messages` and `POST /v1/messages/` (trailing slash) are served. `/messages` (no `/v1`),
    `/V1/Messages`, `/v1/messages//`, and any other method on `/v1/messages` (GET, PUT, HEAD) are 404. A query
    string is ignored. `OPTIONS` is answered by the CORS hook (out of scope here; 0016).
  - **Dialect selection.** The Anthropic envelope `{"type":"error","error":{...}}` is used exactly when the
    request path, with one trailing slash removed, is `/v1/messages` or `/v1/messages/count_tokens`, whatever the
    method or status. `GET /v1/messages` -> `404` in the Anthropic dialect. Every other path, including `/foo`,
    `/v1/foo`, `/messages` and `/chat/completions`, uses the OpenAI envelope.
  - **Body parsing.** Same Elysia rules as 0005: malformed JSON or an empty body with a JSON content type ->
    `400 Bad Request` (in the Anthropic dialect on a Messages path); a missing or `text/*` content type -> root
    `invalid_type`; `Application/JSON` -> root `invalid_type` (ghc-proxy does not parse it). A duplicate key is
    last-wins in ghc-proxy (`dupkey` -> 200). A leading BOM is accepted.
  - **Upstream errors** (`throwUpstreamError` via `toErrorResponse`): a structured `{error:{...}}` body is passed
    through, and on a Messages path `type:"error"` is prepended unless the body already has a `type` key
    (`up400-anthropic` passes `{"type":"error","error":{...}}` unchanged; `up400-openai` becomes
    `{"type":"error","error":{"message":"bad","type":"x"}}`). An empty body -> `{message:"Failed to create
    messages", type: upstreamErrorType}`; a non-structured body (text, `[1,2]`, `{"message":"x"}`) -> the trimmed
    raw text as `message`. Only the upstream `retry-after` is copied, and only on errors
    (`error.ts:263-267`); through `createServer` a 429/529 additionally gets a queue-synthesized `retry-after` and is
    retried once by default (`config.ts:22`, `upstreamQueueMaxRetries` 1), which is 0012's behavior (see section F,
    delta `queue-pending`). `Content-Type` is `application/json;charset=utf-8`. A 401 with a text body is
    `401 upstream_error` (after the refresh replay).
  - **Terminal mapping.** A timeout-like failure before the first byte -> `504 timeout_error`, message
    `Upstream request timed out before a response was received.`, in the route's dialect. A connection failure ->
    `500 type:"error"` with the exception message (the message text itself is runtime-specific and not compared,
    delta `runtime-error-message`, section E). A missing Copilot token -> `500 "Copilot token not found"`.
    A 2xx non-stream body that is not JSON -> `500 type:"error"`. A 2xx non-stream body that is any JSON value
    (`[1,2]`, an object without `type`) is returned re-serialized (`JSON.stringify(JSON.parse(x))`, whitespace and
    `1.0` normalized). `stream:true` + a JSON body -> `200` with an empty body and no SSE headers
    (`chat-stream-json-body`, same for Messages). `stream:false` + an SSE body -> `500` JSON parse error.
  - **Native frames** are re-framed, not copied: `fetch-event-stream` parses events (CR, LF and CRLF line ends;
    multiple `data:` lines joined with `\n`; numeric `id` normalized). Its field split is `/[:]\s*/`
    (`esm/utils.js:7-17`), so: every field value has its whole leading whitespace run removed (spaces, tabs, any
    count, and every JS `\s` character, e.g. U+00A0, U+3000, U+FEFF; probes `p9`, `sse`), trailing whitespace is kept
    (`data: [1, 2]  `); a line without `:` (a bare `data`) is ignored, not an empty field; a line starting with `:`
    is a comment; a field name is compared exactly (` data: x` and `data : x` are unknown fields, ignored). Then the
    native strategy keeps only `event` and `data` (`translateStreamChunk`, `native-messages.ts:129-134`), and
    Elysia's `sse()` writes `event: <e>\n` only when the value is truthy (an empty or whitespace-only `event:` value
    emits no `event:` line) + `data: <d>\n\n`. So `id:` and `retry:` are dropped, comments are dropped, an
    event with no `data` is emitted as `data: \n\n` (`retry: 5` alone, `id: 9` alone, `event: ping` alone all emit),
    a multi-line `data` is emitted as **one** `data:` line containing a raw newline (`data: a\nb\n\n`, which an SSE
    client reads as `data: a` plus a bogus `b` line), and a trailing event without its blank line is discarded.
    A mid-stream upstream read error ends the client stream after the frames already sent, with no error event.
    Client headers: `Content-Type: text/event-stream`, `Cache-Control: no-cache`.
  - **Sanitizer behaviors**:
    - `cache_control` on `system[*]`, `messages[*]`, `messages[*].content[*]` and `tools[*]` is rewritten to
      `{type}` only when it is a truthy object with a key other than `type`; `{ttl:"1h"}` (no `type`) becomes `{}`;
      a string `cache_control` is kept; a `cache_control` inside `tool_result.content[*]` is kept unchanged.
    - Top-level `citations` is removed (any value). Block-level `citations` are kept.
    - A `tool_result`/`mcp_tool_result` whose array `content` mixes `search_result` with any other block type is
      flattened to one text block (`[search result]\nTitle: ..\nSource: ..\nContent:\n..`, parts joined with
      `\n\n`, empty parts dropped). Images become `[image omitted: <media_type>]`.
    - The thinking filter keeps a `thinking` block only if `thinking` is non-empty and not `Thinking...`, and
      `signature` is non-empty, contains no `@` and does not start with `cm1#`. It runs on assistant array content
      only and runs **before** the marker strip, so an assistant message left with `content: []` is forwarded
      (`marker-then-thinking`). Messages emptied by the marker strip itself are removed.
    - `output_config` with `effort: null` and no `format` is removed entirely, other keys included (`effort-null`:
      `{effort:null, x:1}` -> removed). With `format`, a null `effort` key is deleted and other keys kept.
    - An effort not advertised is replaced by the highest-ranked advertised effort (`xhigh` -> `high` when
      `[low,medium,high]` are advertised; rank `low<medium<high<xhigh<max`; non-ranked advertised values are
      ignored); with nothing advertised it is kept.
    - `top_p` is removed when `temperature` is also present (any value, including `null` - `!== undefined`).
    - `max_tokens` above `limits.max_output_tokens` is lowered to it; equal or lower is kept; no limit, no clamp.
    - The marker strip on Messages removes a `system` string that becomes empty (`|| undefined`), drops emptied
      text blocks in `system[*]`, user, assistant and system-role messages, removes a message whose content
      becomes `""` or `[]`, and removes `system` when its array becomes empty. It also removes originally-empty
      messages of any role, system role included (`""`, `[]`, all-empty text blocks), whether or not a marker exists
      (`empties`, `sys-role-empty`).
      `system: []` is removed.
    - A legacy `output_format` is not touched by ghc-proxy (forwarded as sent, `unknown-model` case); no
      native gate sees it.
  - **Headers.** `X-Initiator: agent` always. No `X-Interaction-Type` default and no `X-Interaction-Id` default
    on Messages (unlike Chat): only client headers and the marker supply them. `copilot-vision-request` is never
    sent on Messages, even with an image block (`vision`). Client `anthropic-version` is not forwarded.
    `anthropic-beta` is split on `,`, trimmed, empty entries dropped (`,,`; `filter(Boolean)`, `beta-headers.ts:11`),
    `context-<n>[km]-*` and `mid-conversation-system-YYYY-MM-DD` are removed, survivors joined with `,` (no space);
    an empty result sends no header.
  - **Model id.** ghc-proxy writes the resolved id back into the payload before dispatch (`resolve-model.ts:49-73`),
    so the native upstream body carries the catalog id: `claude-opus-5-5` goes upstream as `claude-opus-5.5`
    (probe `dash-model`). A non-catalog id with a `claude-opus-`/`claude-sonnet-`/`claude-haiku-` prefix is not in
    the catalog, so it is not native; ghc-proxy sends it to the chat strategy, where `resolveModel`
    (`model-resolver.ts:67-82`) maps it to the family default (probe `fam`, catalog A: `claude-opus-4-1-20250805`,
    `claude-sonnet-4-5-20250929`, `claude-haiku-4-5-20251001` -> `/chat/completions` with `claude-opus-5.5`,
    `claude-sonnet-5.5`, `claude-haiku-5.5`; catalog B without the current sonnet/haiku defaults -> the legacy
    `claude-sonnet-5`, `claude-haiku-4.5`). A non-Claude-prefixed unknown id (`claude-3-5-haiku-20241022`,
    `Claude-Opus-4-1`, `claude-opus`, `claude-x`) is not mapped.

## Scope

### A. Messages route and ingest validation (`Messages` slice + `AnthropicMessagesProtocol`)

- `MessagesEndpoint` maps `POST /v1/messages` and `POST /v1/messages/` only (no root alias; parity). The handler
  reads the body into the pooled buffer exactly as `ChatCompletionsHandler` does (`RequestBufferLease` stays 0007)
  and calls `GenerativePipelineRunner.ExecuteAsync(context, ClientProtocol.AnthropicMessages, ...)`.
- **Validation** (`AnthropicMessagesRequestValidator`, same structure as `OpenAiChatRequestValidator`): ghc-proxy's
  zod schema reproduced rule by rule (`anthropic-messages.ts:16-321`), `param: "anthropic.messages"`, same
  `Invalid request payload` envelope, same `details` comparison mode as 0005 section C (ordered `(path, code)` plus
  verbatim `custom` messages; zod order: schema-shape key order, `superRefine` after fields, union flattening one
  entry per branch, dedup, 200 truncation). Three order rules come from the schema's construction
  (`anthropic-messages.ts:289-321`) and are pinned, one validator row each (probes `zod`, `p4`):
  - `max_tokens` is added by `.extend()`, so its issue comes **after** every base field, `service_tier` included
    (`{model:"", service_tier:"priority"}` without `max_tokens` -> `model`, `service_tier`, `max_tokens`);
  - the root `superRefine` (`tool_choice.name`) runs after `max_tokens` (`max_tokens: -1` + undeclared tool ->
    `max_tokens too_small`, then `tool_choice.name custom`);
  - the refine is skipped when any aborting issue exists: `invalid_type` (`temperature: "x"`, missing
    `max_tokens`) or enum `invalid_value` (`service_tier: "priority"`) gives no `custom` entry; a non-aborting
    `too_small`/`too_big` (`model: ""`, `temperature: 9`) still gets it.
  Rules:
  - root object; `model` string >= 1; `messages` array >= 1; `max_tokens` integer >= 0 (required); safe-integer
    domain as 0005 (`1.0`, `-0` accepted; `1.5` invalid_type; `2^53` too_big).
  - message union `user | assistant | system` (each `.loose()`), content `string | array` of the per-role block
    unions listed in `anthropic-messages.ts:134-208`. Block schemas: text (`text` string), image (base64,
    `media_type` in the 4 values, `data` >= 1), `search_result` (`source`, `title` >= 1, `content` text array >= 1),
    `thinking` (`thinking` string, optional `signature` string), `redacted_thinking`, `tool_use`/`server_tool_use`
    (`id`, `name` >= 1, `input` object), `mcp_tool_use` (+ `server_name`), `document` (`source` object),
    `tool_result`/`mcp_tool_result` (`tool_use_id` >= 1, content string or array of the tool-result union,
    optional boolean `is_error`), the 8 server tool result types, `tool_addition`/`tool_removal` (system role only).
  - `tool_reference` inside `tool_result.content` fails with custom message `tool_reference blocks require
    acceptToolReference in config.json` (path `[..., "content", i]`) while `acceptToolReference` is unset or
    false. The key is pending for 0011 (`GhcpConfigKeyRegistry.cs:99`); this goal reads its value through the
    options already resolved (no new key) so `true` accepts the block. If the options path is not reachable from
    the validator without a new slice dependency, the block is always rejected and the notes record it (Q6).
  - `system` string or text-block array; `metadata` object with optional string `user_id`; `stop_sequences`
    string array; `stream` boolean; `temperature` [0,2]; `top_p` [0,1]; `top_k` positive integer;
    `tools[*]` per `anthropicToolSchema` (custom tools need `name` and an object `input_schema`, custom messages
    `function tools require a name` / `tool input_schema must describe an object`; a tool with a string `type`
    other than `custom` is a built-in and skips both); `tool_choice` union `auto|any|none|tool{name}` with the
    `tool_choice.name must reference a declared tool` superRefine at `["tool_choice","name"]`; `thinking` union
    `disabled|adaptive|enabled{budget_tokens positive int}`; `output_config` loose with `effort` in
    `low|medium|high|xhigh|max|null` and a **strict** `format` (`type:"json_schema"`, `schema` object, optional
    `name` >= 1, `description` string|null, `strict` boolean; any other key -> `unrecognized_keys`);
    `service_tier` in `auto|standard_only`.
  - **No `null` is accepted** where zod uses `.optional()` without `.nullable()` (e.g. `temperature: null` ->
    `invalid_type`). This differs from Chat and is parity.
  - **Legacy `output_format` (decision 15).** The validator applies the `format` rule to a top-level
    `output_format` (same strict object, path `["output_format", ...]`) so an invalid legacy format is rejected
    exactly as the current one would be. ghc-proxy forwards `output_format` unvalidated (delta `legacy-upgrade`,
    Messages row).
  - ghcp additions (deltas, same as 0005): duplicate keys -> `400 Bad Request` (`messages-duplicate-keys`),
    invalid UTF-8 -> same (`messages-invalid-utf8`), Content-Type per 0005's rule (`application/json` matched
    case-insensitively; delta `messages-content-type` for `Application/JSON` and form/octet types, which ghc-proxy
    reports as root `invalid_type` or field errors).
- **Image-only reject** runs after model resolution, as on Chat: `400 invalid_request_error`, `param:"model"`,
  same message, 0 upstream calls, in the Anthropic dialect.
- **Ingest marker context** is computed from the scan (section C, op 8) and merged with the headers by
  `SubagentMarker.Apply` (already Chat-agnostic).

### B. Wire eligibility and `ModelProfile` (`ModelResolution` + `CopilotModelQuirks`)

- `CopilotModelCapabilities` gains `supports` with `adaptive_thinking` (bool), `structured_outputs` (bool) and
  `reasoning_effort` (string list), raw and nullable; the `/models` projection bytes stay unchanged (the existing
  `ModelsListProjectionTests` pin them).
- `CopilotModelQuirks` (new, in `ModelResolution`): `RejectingOutputConfig = {claude-sonnet-4.5,
  claude-haiku-4.5}` (ghc-proxy probe 2026-03-14, `model-cache.ts:12-21`) and `BlockingNativeStructuredOutput =
  {claude-opus-4.7, claude-sonnet-4.6}` (probe 2026-07-26, `:23-42`). Each entry carries the citation in a code
  comment (canonical-ir.md section 4 rule 5). `SupportsOutputConfig(model)` is `true` for an unknown model
  (`model-cache.ts:143-147`).
- **Claude family mapping (operator decision 2026-12-17, P1-4 option B; parity fix).** ghc-proxy family-maps every
  non-catalog id that starts with `claude-opus-`, `claude-sonnet-` or `claude-haiku-` (`model-resolver.ts:75-80`,
  case-sensitive `startsWith`, after dash/dot normalization failed) to the family default, and Claude Code sends such
  ids by default (dated ids, including its background small-model calls). ghcp reproduces this in `ModelResolver`,
  as **one table-driven seam**:
  - `ModelResolver.Resolve` becomes: exact id, else dash/dot normalized (`FindByNormalizedId`, unchanged), else the
    first row of `ClaudeFamilyTable` whose prefix the id starts with (ordinal), resolved to
    `ModelFallbackValues.<Family>` from `ModelFallbackSelection.Resolve(catalog.ModelIdSet)` (the existing
    env > file > default + legacy rule, `ModelFallbackSelection.cs:26-49`), else unchanged. The table is data: three
    rows `(prefix, family)` = `("claude-opus-", Opus)`, `("claude-sonnet-", Sonnet)`, `("claude-haiku-", Haiku)`, in
    ghc-proxy's order. No other code tests a Claude family prefix (`claude-opus-`/`claude-sonnet-`/`claude-haiku-`) or names a
    dated id; a grep pins it (Done when).
  - The mapped id is then looked up again (`FindById`); `ModelResolutionResult` carries it as `ResolvedModel` with a
    new `Reason` (`Exact`, `Normalized`, `Family`) for the request trace. When the family default itself is not in
    the catalog the result has `Model == null` and the request takes the non-native path below (parity: ghc-proxy
    then sends the unknown default id to chat).
  - The values come from the already-resolved `GhcpOptions.ModelFallback` (the 0004 pipeline reads
    `MODEL_FALLBACK_CLAUDE_*` and `modelFallback`); the `modelFallback` key's registry row
    (`GhcpConfigKeyRegistry.cs:87`) is already `AppliedInThisBuild: true`, so no key changes state. The resolver gets
    `ModelFallbackSelection` through DI (registered from `GhcpOptions`; `GhcpRuntimeOptions` gains the field, as
    `StartCommand.cs:245-259` builds it from the resolved options); this adds the slice edge
    `ModelResolution -> GhcpConfiguration` (slice-map and `.harness/slice-dependencies.txt`). The banner keeps
    reading the same `Resolve` call, so banner and routing cannot disagree.
  - Scope of the seam: the runner enables the family step for the `AnthropicMessages` client only
    (`Resolve(id, ModelResolutionScope.Messages)`; the Chat client passes `ModelResolutionScope.Chat`, which skips it).
    This is ghc-proxy's behavior: its Chat route does not family-map (probe `fam`, `chat-route`:
    `claude-opus-4-1-20250805` reaches `/chat/completions` unchanged), and it keeps Part A's promise that Chat is
    exactly as 0005 shipped it. Design decision D5 (family fallback unified across all generative paths, delta
    `family-fallback`) stays with 0011, which turns the step on for Chat and Responses by changing the scope
    argument, not by adding a second table.
  - Routing difference that stays: in ghc-proxy a family-mapped Messages request always takes the **chat** strategy
    (the source id is not in the catalog, so `canUseNativeMessages` is false, `strategy-registry.ts:53-63`), even
    when the mapped default advertises `/v1/messages`. ghcp resolves first, so a family-mapped request whose default
    is native-eligible is served **natively** on `/v1/messages` (decision D5 again: model resolution is
    path-independent). Recorded as delta `messages-family-native` (upstream; `exclude` on the upstream path and
    body shape for those fixtures), kept by 0007 as the default (passthrough fast path). 0007 switches a mapped id to the chat path only if a test
    against real catalog behavior shows native fails for that mapped model. Without it the family mapping
    would still answer the pending 400 for every dated id, which is the failure the operator decision fixes.
  - Not mapped (parity, each with a probe row): `claude-3-5-haiku-20241022`, `claude-3-7-sonnet-20250219` (old id
    shape, no family prefix), `Claude-Opus-4-1` (case), `claude-opus` (no trailing dash), `claude-x`, `gpt-4-1`
    (dash/dot only). `claude-opus-` (bare prefix) and `claude-opus-4.1` are mapped (prefix rule). These keep the
    non-native 400 below.
- `ModelProfile` is the resolved `CopilotModel?` plus these predicates. `PassthroughDecision.Decide` becomes the
  function canonical-ir.md section 5 describes for the two wires that exist:
  - Messages client: native (`CopilotMessages`, `PassthroughPatched`) iff the resolved model advertises
    `/v1/messages` and (no `output_config.format` after the op-0 upgrade, or (`SupportsOutputConfig` and
    `SupportsStructuredOutputs` and the format has neither `strict` nor `description`)). `hasOutputConfigFormat` is
    `format != null`. The validator rejects `output_config: null` and `output_config.format: null` with
    `invalid_type` (probes `ofmt+ocfg-null`, `ocfg-format-null`), so a null format never reaches the decision from a
    request; `format: null` remains only as a direct `PassthroughDecision` unit input (absent).
  - Otherwise the Messages request is **not native**. Which 400 applies:
    - when the request has an `output_config.format`, the resolved model is not native-eligible for it, and the
      model does **not** advertise `/responses` (unknown models included): ghc-proxy's own final 400, message
      `Anthropic output_config.format requires a model whose native Messages endpoint accepts output_config, or
      Responses endpoint support.`, `param:"output_config.format"`, `code:"unsupported_output_config_format"`
      (`strategy-registry.ts:176-181`; probes `unknown-fmt`, `desc-null`);
    - every other non-native request (unknown non-Claude-family model, model without `/v1/messages`, a format on a
      `/responses` model) gets `400 invalid_request_error`, `param: "model"`, message `Messages for this model are
      not supported until the Chat and Responses paths exist (Goal 0007).`, with 0 upstream calls. Delta
      `messages-non-native-pending` (client, `exclude`) records it; 0007 removes it.
    - This affects only ids that are neither in the catalog, nor dash/dot equal to a catalog id, nor family-mapped,
      and models that do not advertise `/v1/messages`. Clients that send catalog ids, dash spellings or Claude
      family ids (dated or not) keep working; Claude Code's defaults are covered by the family mapping above.
  - Chat client: unchanged from 0005 (`PassthroughPatched` on the chat wire). `ForwardRaw` is never chosen for a
    generative client.
  - The decision is returned in `PatchOutcome` and asserted directly (`passthrough-patched` for S3/S4).

### C. `CopilotMessagesWire` request ops (canonical-ir.md section 5, renumbered by this goal)

Each op is one `JsonRewriteOp` from the closed vocabulary. The expected output of every op is the oracle output
(section F) plus the listed deltas. ghc-proxy's order is: op 0 (ghcp only), marker strip at ingest, then the
native entry order (adaptive, thinking filter, output_config, format reduction, sampling, cache_control, clamp),
then `citations` strip and search flatten inside the strategy. The op list below follows that order; the design
doc list (which puts the marker last) is corrected.

0. **Legacy upgrade (decision 15).** `output_format` present and non-null:
   - if `output_config` is absent (`output_config: null` never gets here: the validator rejects it, probe
     `ofmt+ocfg-null`): `RenameKey output_format -> output_config` is not enough (the format
     must sit under `format`), so `ReplaceSubtree messages_output_format_to_output_config` writes
     `output_config: {format: <output_format>}` and `RemoveAtPath output_format`;
   - if `output_config` exists without a non-null `format`: the producer merges `format` into it, keeping other
     keys;
   - if `output_config.format` is present and non-null, it wins and `output_format` is removed
     (`current_spelling_present` extended to the nested spelling; design edit).
   - Effect `deprecated_field_upgraded:output_format`. A `null` `output_format` is removed and counted as
     `lossy_field_ignored:output_format`.
   - The scanner reports the format under `output_config.format`, so section B eligibility, op 3 and op 4 see it.
   - No `2026-10-21` actions run (version table: Copilot stays on "no header", see Activation).
0a. **Model.** `SetAtPath model <ResolvedModel>` when the resolved id differs from the sent one, exactly as
   `CopilotChatPatchPlan.cs:151-154` does on Chat. ghc-proxy forwards the catalog id (`resolve-model.ts:49-73`;
   probe `dash-model`: `claude-opus-5-5` -> upstream `"model":"claude-opus-5.5"`). A family-mapped id (section B) is
   written the same way, through the same op; there is no second model-writing path. No effect is counted (the
   request trace records `ModelResolutionResult.Reason`).
1. **Marker strip and emptied removal** (`RewriteString subagent_marker_strip`, then
   `RemoveArrayElementsWhere subagent_marker_emptied`): text in `system` (string or blocks), in `text` blocks of
   user, assistant and system-role messages, and string message content. Emptied text blocks, messages whose
   content becomes `""` or `[]`, originally-empty messages of any role (system role included, probe
   `sys-role-empty`), and an emptied or empty `system` are removed. Detection, reminder range and JS trim set are 0005's (`SubagentMarkerText`). The first marker in
   document order (system first, then messages) supplies the context.
2. **Adaptive thinking** (`ReplaceSubtree thinking` with `messages_thinking_to_adaptive`): only when
   `thinking.type == "enabled"` and the model advertises `adaptive_thinking`. `thinking` becomes
   `{"type":"adaptive"}`. When `output_config.effort` is null or absent and `SupportsOutputConfig`, a computed
   `SetAtPath output_config.effort` from `budget_tokens` (>= 24000 `high`, >= 8000 `medium`, else `low`) creates
   `output_config` if needed. Effect `messages.thinking_adapted`.
3. **Thinking filter** (`RemoveArrayElementsWhere messages[*].content messages_placeholder_thinking`, assistant
   array content only): the predicate matches a `thinking` block unless `thinking` is a non-empty string other than
   `Thinking...` and `signature` is a non-empty string with no `@` and no `cm1#` prefix. Effect
   `messages.thinking_blocks_filtered:<n>`. An assistant message emptied by this op is **kept** with
   `content: []` (parity; Copilot's answer to it is not probed, notes Q4).
4. **`output_config`** (`sanitizeOutputConfig` then `reduceOutputFormatForNativeMessages`):
   - `RemoveAtPath output_config` when the model is in `RejectingOutputConfig` (unreachable with a format, since
     such a request is not native);
   - `effort` null or absent: remove `output_config` when it has no non-null `format`; otherwise remove the
     `effort` key if present;
   - otherwise replace an unadvertised `effort` with the highest-ranked advertised one. The plan computes the
     clamped value from `ModelProfile` at plan time and emits `SetAtPath output_config.effort <value>`;
     `RewriteString` gets no model-aware transform (it has no access to facts or the profile,
     `JsonRewriteProducers.cs:387-392`). No new transform member is added;
   - `RemoveAtPath output_config.format.name` (the remaining keys `type`, `schema` are kept; eligibility already
     excluded `description`/`strict`). Effects `messages.output_config_sanitized`, `messages.output_format_reduced`.
5. **Exclusive sampling.** `RemoveAtPath top_p` when the `temperature` key is present (any value). Effect
   `messages.sampling_filtered`. ghc-proxy logs a warning; ghcp logs a `[LoggerMessage]` warning with the two
   numeric values only.
6. **`cache_control`** (`ProjectObject <path>.cache_control -> {type}` at exactly `system[*]`, `messages[*]`,
   `messages[*].content[*]`, `tools[*]`), applied only to a truthy object `cache_control` that has a key other
   than `type` (new predicate `messages_cache_control_extra_keys`; design edit). `ProjectObject` has no predicate
   today (`JsonRewriteOp.cs:45-46`, `ProjectObject(path, allowedKeys)`), so it gains an optional `When` predicate;
   this op-signature change is listed under design edits. JS truthiness and `Object.keys` decide
   (`sanitize.ts:263-271`): `{ttl}` -> `{}`; a string is kept; an empty array `[]` is truthy with no keys, so it is
   kept; a non-empty array (keys `"0"`...) becomes `{}` (`{type: undefined}` serializes to `{}`). Blocks inside
   `tool_result.content` are untouched. Effect `messages.cache_control_sanitized:<n>`.
7. **Output clamp.** `ClampNumber max_tokens max: limits.max_output_tokens` when the limit is a number. Effect
   `messages.output_tokens_lowered`; warning log as op 5.
8. **Native sanitizer** (`sanitizeNativeMessagesPayloadForCopilot`): `RemoveAtPath citations` (top level, any
   value; counted `lossy_field_ignored:citations`), then `ReplaceSubtree messages[*].content[*].content
   messages_search_result_flatten` on user and assistant `tool_result`/`mcp_tool_result` blocks whose array
   content mixes `search_result` with other types (count `lossy_search_result_flattened`). The flatten text
   reproduces `formatSearchResultBlock`, `formatDocumentBlock`, `formatToolReferenceBlock`, `[image omitted: <mt>]`
   and the `filter(Boolean).join("\n\n")` rule, including JS `trim()` semantics (0005 whitespace set).

**Engine dispatch.** Every new predicate and producer arm would otherwise grow `JsonRewriteEngine.cs`, which is at
its ratchet. The predicate dispatch (`ShouldRemoveProperty`, `ShouldRemoveElement`, `JsonRewriteEngine.cs:651-713`)
and the producer dispatch (`JsonRewriteProducers.Produce`) move into a new `JsonRewritePredicates.cs` (plus
per-family files for the Messages predicates and producers), so the engine shrinks; the ratchet row in
`.harness/loc-ratchet.txt` is lowered to the new line count in the same PR. Default arms: `ShouldRemoveProperty`
keeps `facts.IsPathMarked` for the predicates declared facts-marked (one static set, declared once; it starts
empty, because no product code calls `RequestFacts.MarkPath` today, and a member joins it in the PR that adds its
`MarkPath` caller) and throws `NotSupportedException` for every other unlisted member; the streaming default arm
(`JsonRewriteStream.Frames.cs:358-367`) uses the same set; `ShouldRemoveElement`'s and `Produce`'s default arms throw; `RewriteString` throws
for a transform other than the implemented ones. A test proves each throws.

Ops not in ghc-proxy are not added. The design doc's op "RemoveAtPath top_p when temperature" (old op 4) and
"ClampNumber" (old op 5) keep their meaning; the citation-upgrade predicate `messages_user_text_citations` stays
unused until a target adopts `2026-10-21`.

**Headers** (`InitiatorResolution.BuildMessagesHeaders`): `X-Initiator: agent`; `X-Interaction-Type`,
`X-Agent-Task-Id`, `X-Parent-Agent-Id`, `X-Client-Session-Id`, `X-Interaction-Id`, `X-Client-Machine-Id` from the
client headers and marker exactly as 0005's absent-vs-empty rules, **without** the Chat defaults (no
`conversation-agent`/`-user` default, no generated `X-Interaction-Id`); no `copilot-vision-request`;
`anthropic-beta` per the strip rule above (`HeaderSet` or nothing); no `anthropic-version`; the static profile
with `x-github-api-version: 2025-04-01`. A client `anthropic-version` or `x-api-key` is never forwarded (the
dispatcher builds headers from the allowlist only; a test pins both).

**Mock.** `MockEndpointMap` adds `POST /v1/messages` with the same scenario, capture, error-injection and stream
gate machinery as `/chat/completions`, and the capture allowlist adds `anthropic-beta` (non-secret). The catalog
gains `supports` for `claude-opus-5.5` (`adaptive_thinking: true`, `structured_outputs: true`, `reasoning_effort:
["low","medium","high"]`) and a `claude-sonnet-4.5` entry that advertises `/v1/messages` with
`structured_outputs: true` (quirk case). It also gains `claude-haiku-4.5` (advertises `/v1/messages` and
`/chat/completions`, `limits.max_output_tokens: 32000`). With it, a dated haiku id resolves through the legacy rule
to a native model, and the dated sonnet id resolves to the chat-only `claude-sonnet-5` (pending 400). This is the
mock half of the P1-1 routing pin. `claude-haiku-4.5` is in `RejectingOutputConfig`, so this entry also exercises
op 4's removal arm natively. Any test pinning the catalog bytes is updated in the same PR.

### D. Response handling (Messages)

- **Mode** follows the post-patch request `stream == true`, as on Chat. `stream:false` + SSE body -> 500;
  `stream:true` + JSON body -> `200` with an empty body.
- **Non-stream.** The upstream 2xx JSON body is returned with `Content-Type: application/json`. ghc-proxy
  re-serializes it; ghcp copies the bytes verbatim when they parse as one JSON value (delta
  `messages-response-bytes`, client, `exclude` for byte comparison, canonical JSON equal). A body that is not JSON
  gives `500 {"type":"error","error":{"message":<reason>,"type":"error"}}`.
- **Stream.** Each upstream event is parsed and re-emitted per the ghc-proxy framing rule above, through a new
  frame writer that reproduces Elysia `sse()` exactly. **Field parsing follows `fetch-event-stream`, not the SSE
  spec:** `SseFrameReader` gains a field rule selected once per wire (`SseFieldRule.Spec`, today's behavior and the
  Chat default; `SseFieldRule.FetchEventStream` for the Messages wire). Under `FetchEventStream`: the value starts
  after the colon and the whole following run of JS `\s` characters (ASCII whitespace plus the Unicode `\s` set:
  U+00A0, U+1680, U+2000-U+200A, U+2028, U+2029, U+202F, U+205F, U+3000, U+FEFF), trailing whitespace is kept, a
  line without `:` is ignored, a line starting with `:` is a comment. Chat keeps `Spec` (Part A changes nothing on
  Chat; notes, "Follow-ups"). Pinned cases: `id:`/`retry:`/comments dropped; data-less events (`retry` only, `id`
  only, `event` only, an empty `event:` alone) emitted as `data: \n\n`, with `event:` only when its value is
  non-empty; `data:  two` -> `data: two`, `data:\tx` -> `data: x`, `data:\u00A0x` -> `data: x`; `data:\uFEFFx` -> `data: x`; `data:\u0085x` and `data:\u200Bx` keep the
  character (JS `\s` excludes NEL and ZWSP; probe `nel`); the set is a literal table, not `char.IsWhiteSpace` or
  Regex `\s` (both include U+0085 and exclude U+FEFF on .NET 11, the reverse of JS; verified 2026-12-18);
  `data: [1, 2]  `
  keeps its trailing spaces; a bare `data` line emits nothing (`data\n\ndata: END` -> only `data: END`); an empty
  `event:` before `data: q` emits `data: q` with no `event:` line; ` data: x` and `data : x` are ignored;
  single-line data copied as raw bytes after the leading-whitespace strip above; a trailing unterminated event
  discarded; CR/CRLF input accepted (probes `p9`, `sse`, `p2` `sse-cr`). Invalid UTF-8 / a leading BOM in upstream
  SSE: not reproduced (not observed upstream). ghc-proxy's `TextDecoderStream` turns invalid bytes into U+FFFD and
  drops a stream-start BOM (verified 2026-12-18); ghcp copies bytes, and no oracle case is built from such input. The bare-`data` rule is parity, not the
  SSE spec; it is not a delta (Copilot never sends a bare field line, and parity is the default). **Multi-line `data`:** ghc-proxy writes
  the joined value with a raw `\n` inside one `data:` line, which corrupts the event for the client. ghcp writes
  one `data:` line per original line instead (delta `messages-sse-multiline`, client, `exclude`; notes Q3).
  No frame patch exists on the native wire (the vocabulary's frame ops are not used), so each event is one write
  of borrowed bytes. A mid-stream read failure ends the response after the frames already sent, without an error
  event (parity), and records `stream_upstream_failed`.
- Client headers on stream: `Content-Type: text/event-stream`, `Cache-Control: no-cache`.
- **Response headers (one rule).** Messages error and success responses carry the `diagnostic-headers` set (0005's
  `chat-diagnostic-headers` delta renamed, one row for both routes: `retry-after`, `x-request-id`,
  `x-github-request-id`, `x-ratelimit-*`), and nothing else from upstream. Section E's "only the upstream
  `retry-after`" describes ghc-proxy (the oracle side of that delta), not an additional ghcp rule.

### E. Error dialects and terminal mapping (`Kernel/ProxyErrors` + `<Protocol>ErrorEncoder`)

- `ProxyErrorKind` gets the full canonical-ir.md section 3 list: `InvalidRequest`, `LocalRefusal`,
  `MisdirectedHost`, `NotFound`, `QueueFull`, `Timeout`, `TranslationFailure`, `UpstreamError`, `Internal`.
  `ProxyError` gains `RetryAfter` and `UpstreamBody` (raw bytes, never logged). Kinds without a producer yet
  (`LocalRefusal` M365 cases, `MisdirectedHost`, `QueueFull`, `TranslationFailure`) are encoded and tested
  through the encoder only; their producers land in 0012, 0013, 0007 and 0019b.
- **One terminal mapping** (`ProxyErrorMapping`): every exception that escapes a generative or unmatched route
  becomes exactly one `ProxyError`:
  - `ProxyErrorException` -> its error;
  - `UpstreamFailureException` -> `UpstreamError` with the status, the `throwUpstreamError` body rule (structured
    `{error:{...}}` object passed through, else fallback `{message, type: upstreamErrorType}` with message = trimmed
    text or `Failed to create messages`/`Failed to create chat completions`), and the response headers of section D
    ("Response headers", `diagnostic-headers`). **Who throws it (Part A vs Part B):** the runner is shared, so
    Part A makes it throw `UpstreamFailureException` for an upstream non-2xx (after the 401 replay) on the
    `CopilotMessages` wire only; the `CopilotChat` wire keeps `CopyRawResponseAsync`
    (`GenerativePipelineRunner.cs:104,145`) until Part B. A Part A HostTest
    (`ErrorRouteTests.ChatUpstreamErrorIsStillCopiedRaw`) pins chat's raw copy so the cut is observable, and Part B
    flips it (the same test, updated, with its mutation);
  - timeout-like (`TaskCanceledException`/`OperationCanceledException` not caused by the client abort token,
    `TimeoutException`, `SocketException` `TimedOut`, an `HttpRequestException` whose inner chain has one of these)
    -> `504 timeout_error` with ghc-proxy's message;
  - `HttpRequestException`/`IOException` (connection failure) -> `500 error` with the exception message. The
    message comes from the .NET exception and cannot equal the JS one (`fetch failed`, `JSON Parse error: ...`).
    Fixture comparison for every case whose oracle message is a runtime exception text (connection failure, the
    2xx non-JSON body, `stream:false` + SSE body) asserts status, dialect, `type` and the presence of a non-empty
    `message`, and not the message text: delta `runtime-error-message` (client, `exclude` on `/error/message` only,
    same style as `chat-validation-details`);
  - missing bearer -> `500 error` `Copilot token not found`. The bearer source throws a dedicated
    `CopilotBearerUnavailableException` (new, in `Kernel/UpstreamCredentials` next to `IUpstreamBearerSource`;
    `CopilotBearerSource.cs:183` changes from `InvalidOperationException`), and only that type maps here. Any other
    `InvalidOperationException` is an `Internal` 500 with the generic message; a test
    (`ProxyErrorMappingTests.OtherInvalidOperationIsNotMissingToken`) pins it;
  - client abort -> no response body (the connection is gone; nothing is written).
- **Dialect** is chosen by path only, through one function `ErrorDialect.ForPath(PathString)` equal to
  `isMessagesPath(normalizeRequestPathname(path))`. Encoders: `OpenAiErrorEncoder` (moves
  `ChatCompletionsErrorEncoder` to `OpenAiChatProtocol`, slice-map note) and `AnthropicErrorEncoder`
  (`AnthropicMessagesProtocol`). The Anthropic encoder prepends `"type":"error"` unless the body already has a
  top-level `type` key (upstream pass-through rule). Local error `type` follows `localErrorType`; upstream
  bodies keep their own.
- **Unknown path / wrong method.** A terminal fallback (`MapFallback` + a 405 -> 404 rewrite for the generative
  routes) answers `404 not_found_error` `Unknown endpoint. Check the request path.` in the path's dialect. Operator
  routes keep their existing behavior (`GET /token` and `/usage` 404 rows in `OperatorRoutesTests` stay).
- **Chat routes** switch to the same mapping in Part B. Visible changes on chat: upstream error bodies are
  normalized (`throwUpstreamError`), response headers follow the one `diagnostic-headers` rule (section D), a
  timeout is 504 (resolves the 0001 deferred note). The unknown-path JSON 404 is not route-specific and lands in
  Part A.
- Stream errors after headers are committed: no error event on either route (parity with the native and chat
  strategies, which pass no `onStreamError`); the response is ended.

### F. Oracle fixtures (0005 mechanism, extended)

- **Generator** (OS temp dir, not committed; text, exact command, Bun version, ghc-proxy commit under
  `docs/evidence/0006-messages-native-passthrough/probes/`):
  - request cases: `parseAnthropicMessagesPayload`, `normalizeAnthropicRequestContext`,
    `processAnthropicBetaHeader`, the native entry's sanitizers in registry order with a seeded `modelCache`,
    `clampMessagesOutputTokens`, then `CopilotClient.createMessages` with an injected `fetch` that captures the
    upstream body and headers (`x-request-id` and `Authorization` normalized);
  - response cases: `createNativeMessagesStrategy` + `runStrategy` + `sseAdapter` with a stubbed upstream;
  - route/error cases: `createServer(...).handle(new Request(...))` with `globalThis.fetch` stubbed and
    `authStore.copilotToken` set (as the author's `server.ts` probe did);
  - **429/529 cases** (the queue is 0012's): through `createServer` the default config retries a 429/529 once
    (`config.ts:22`) and the queue synthesizes a `retry-after` from its cooldown even with `maxRetries: 0` (review
    probe `p3`: 429 without an upstream `retry-after` and 529 `[1,2]` answer a synthesized value (observed `1` or `2`
    across runs)). So the status/body oracle for 429 and 529 on both dialects is generated from
    `throwUpstreamError` + `toErrorResponse` directly (probe `direct`: 429 without upstream `retry-after` -> no
    header; with `retry-after: 7` -> `7`; 529 `[1,2]` -> message `[1,2]`, `overloaded_error`, no header). In
    addition, one route-level case per status is generated through `createServer` with
    `configureUpstreamRequestQueue({ maxRetries: 0 })`, and its `retry-after` difference is recorded as delta
    `queue-pending` (client, `exclude` for the `retry-after` header only; 0012 removes it). ghcp makes exactly one
    upstream call for a 429/529 in this goal (the default-config retry is also 0012's, same delta);
  - **model resolution cases**: for each id and catalog in the section B table, the full ghc-proxy chain
    `rewriteModel` (`model-rewrite.ts:20-49`, dash/dot first) then, when the result is not in the catalog,
    `resolveModel(id, modelCache.getModelIdSet(), getModelFallbackConfig(...))` (`model-resolver.ts:31-82`);
    `resolveModel` alone is not the oracle (it maps `claude-haiku-4-5` to the family default where the route
    serves `claude-haiku-4.5`). The same requests go through `createServer` to record the upstream path and body
    `model` (review probe `fam`). The two catalog fixtures are committed as data with endpoint lists:
    - catalog A: `claude-opus-5.5`, `claude-sonnet-5.5` and `claude-haiku-5.5` advertise `/v1/messages` and
      `/chat/completions`; `claude-haiku-4.5` advertises the same two; `gpt-4.1` advertises `/chat/completions` only;
    - catalog B: `claude-opus-5.5` advertises `/v1/messages` and `/chat/completions`; `claude-sonnet-5` advertises
      `/chat/completions` only; `claude-haiku-4.5` advertises `/v1/messages` and `/chat/completions`.

    There is also one `MODEL_FALLBACK_CLAUDE_HAIKU` env case. The fixture is committed as
    `Fixtures/ModelResolution/claude-family.oracle.json` with rows `{catalog, env, id, resolved, ghcpRoute}`:
    - `resolved` is ghc-proxy's output;
    - `ghcpRoute` is `native` or `pending-400`, computed from the catalog's endpoint list. It is ghcp's 0006
      expectation, not oracle data.

    Route rows whose ghc-proxy upstream path is `/chat/completions` carry delta `messages-family-native` when
    `ghcpRoute` is `native`, and delta `messages-non-native-pending` when it is `pending-400`.
- **Layout**: `tests/Ghcp.CodecTests/Fixtures/CopilotMessagesWire/<case>.{in,oracle,out.messages,meta}.json`,
  `.../CopilotMessagesWire/response/<case>.{upstream,oracle,client}.{json,sse}` + `meta.json`,
  `.../AnthropicMessagesProtocol/invalid/<case>.{in,oracle,error,meta}.json`, and
  `tests/Ghcp.HostTests/Fixtures/ErrorDialect/<case>.{request,upstream,oracle,expected}.json` for route-level
  cases.
- **Integrity rule** unchanged from 0005 (RFC 6902 `meta.deltas` from oracle to expected, ordered, canonical
  equality, id allowlist). The allowlist for this goal: `legacy-upgrade`, `messages-duplicate-keys`,
  `messages-invalid-utf8`, `messages-content-type`, `messages-non-native-pending`, `messages-response-bytes`,
  `messages-sse-multiline`, `messages-family-native`, `diagnostic-headers`, `queue-pending`,
  `runtime-error-message`, `chat-response-no-choices` (chat cases re-run through the new mapping). For `.sse` files the comparison is the event list `{event?, data}` (no `id`, since neither side
  forwards one).
- `bench/scenarios/s3/` and `s4/` are added: `request.json` (Claude Code-shaped, 200 KB: 30 tools, 40 turns,
  `cache_control` with `ttl`, thinking blocks, one marker), `response.json`/`response.sse` (200 events), and
  `upstream.messages.{json,oracle.json,meta.json}` under the integrity rule. `scenarios.json` gains S3/S4 with
  `stage: pre-parity` until 0022.

### G. `deprecated-field-guard` Messages list

- `.harness/deprecated-fields.json` gains `messages: ["output_format"]` (top level). The citation (fetched
  2026-12-17 by the author, re-checked by the implementer): the Anthropic Messages API reference
  (`platform.claude.com/docs/en/api/messages/create`) documents only `output_config.format`; `output_format` is
  absent from the API and survives only as an SDK helper argument that "sends it as `output_config.format`"
  (structured-outputs page). No request parameter is marked deprecated. The `2026-10-21` sampling and citation
  rows stay target-conditional and are not listed while Copilot stays on "no header".
- Fixture mode scans `*.out.messages.json` and `bench/scenarios/**/upstream.messages.json`; captures mode reads
  `/v1/messages` captures. If 0005b has not merged when this goal starts, the guard itself is out of scope here
  and the Messages list is added to `goals/0005b-...md` instead (see "Stacking"); the canonical-ir.md row and the
  fixture names do not change.

## Activation

- **Probe P-V and P-M are deferred** (no live Copilot call is scheduled; same operator rule as 0005 Q2). This goal
  ships the fallbacks: generative POSTs keep `x-github-api-version: 2025-04-01`, Messages to Copilot sends **no**
  `anthropic-version` header, and no `2026-10-21` request action runs. canonical-ir.md section 4 records
  "deferred, fallback in effect (0006, 2026-12-17)" in both rows and in the per-request fallback row, and the
  `anthropic-version` delta stays reserved. When an owner runs the probes later, adoption is a separate goal
  (0006c, see notes Q1) with the three request-side changes, each with a fixture, as canonical-ir.md section 4
  already requires.
- Re-read the reference files at `a2ace26` before implementation. If ghc-proxy moved, re-run every oracle and diff.
- Re-run the author's probes (`server.ts`, `native.ts`, `ct.ts`, `val.ts`, `s2.ts`, `case.ts`), the review probes
  (`p2`-`p9`, `ctorder`, `ct4`) and the revision probes (`fam`, `sse`, `direct`, `zod`) with output saved under
  `probes/` before writing the corresponding code. Where a probe disagrees with this contract, follow the
  probe and update the bullet in the same PR.

## Stacking

- 0005b (`deprecated-field-guard`, `bench micro`) is independent. If it merges first, section G edits its files.
  If not, section G's guard work moves to 0005b as an added row (Messages list) and this goal only names the
  fixtures `*.out.messages.json`. Either way no Messages fixture may carry `output_format`.
- 0007 depends on this goal's `PassthroughDecision`, `ModelProfile`, error mapping and the
  `messages-non-native-pending` 400 that it removes; it keeps `messages-family-native` (native stays the default for a
  family-mapped id) unless a real-catalog test shows native fails for a mapped model, in which case only that model
  moves to the chat path.
- 0011 reuses `ClaudeFamilyTable` and widens `ModelResolutionScope` (D5); it adds no second table.
- 0012's 504 row and 0013's 421 row reuse `ProxyErrorMapping` and `ErrorDialect.ForPath`; 0012 removes
  `queue-pending`.

## Done when

1. **Observable pass conditions.**
   - `dotnet fsi build.fsx gate --json` exits 0 on the implementation host with every group `pass`; `guards`
     (naming, slice-deps, platform, loc, secret-log, trust, egress, evidence guards, and
     `deprecated-field-guard` when present) report 0 findings. `JsonRewriteEngine.cs` shrinks below 833 lines and
     its `.harness/loc-ratchet.txt` value is lowered to the new count in the same PR.
   - PR CI is green on the final pushed head for all three tier-1 jobs (win-x64, linux-x64, osx-arm64), each
     running `test`, `test --aot` and `smoke`, plus `guards` and `egress-deny`.
   - `test --aot`: JIT and AOT CodecTests counts are equal on every tier-1 RID. Validator, patch plan, predicates,
     producers, frame writer, dialect encoders and the error mapping's pure parts are CodecTests.
   - Filtered counts, each command exits 0 with at least this many passed:
     - `test --filter "/*/*/CopilotMessagesWire*/*"` >= **55** (>= 45 request fixtures + integrity + per-op
       units);
     - `"/*/*/CopilotMessagesFrame*/*"` >= **15**;
     - `"/*/*/AnthropicMessagesRequestValidator*/*"` >= **45**;
     - `"/*/*/MessagesLegacyUpgrade*/*"` >= **8**;
     - `"/*/*/MessagesSubagentMarker*/*"` >= **12**;
     - `"/*/*/PassthroughDecision*/*"` >= **12** (both clients);
     - `"/*/*/CopilotModelQuirks*/*"` >= **6**;
     - `"/*/*/ClaudeFamilyResolution*/*"` (CodecTests) >= **37** (every row of the committed
       `claude-family.oracle.json`: the 17 listed ids x catalogs A and B = 34, the env case, the absent-default
       case and the Chat-scope-skips case), and
       `"/*/*/ClaudeFamilyRoutingPin*/*"` (CodecTests) >= **34** (every id x catalog row);
     - `"/*/*/ProxyErrorMapping*/*"` >= **14**;
     - `"/*/*/ErrorDialect*/*"` >= **20** (every kind x both dialects + path rule);
     - `"/*/*/MessagesParity*/*"` (HostTests) >= **24**;
     - `"/*/*/ErrorRoute*/*"` (HostTests) >= **12**.
     The evidence records the counts per project and RID.
   - `smoke` on every tier-1 RID: the existing S1/S2 checks stay green; new checks post S3 and S4 to
     `/v1/messages` on the published binary: the canonicalized mock-captured upstream request equals
     `bench/scenarios/s3/upstream.messages.json`; captured headers include `x-initiator: agent` and no
     `anthropic-version`; the S4 client stream equals the expected event list; `GET /v1/messages` returns
     `404 {"type":"error",...}` (Messages path dialect) and `GET /v1/nope` the OpenAI-dialect 404.
   - Greps, each printing 0 lines:
     - `git grep -nE "gpt-5|gpt5" -- src ":(exclude)src/Ghcp/Features/GhcpConfiguration/*"`;
     - `git grep -n "\"output_format\"" -- src/Ghcp/Features/CopilotMessagesWire src/Ghcp/Features/AnthropicMessagesProtocol | grep -v "LegacyOutputFormatKey ="`;
     - `git grep -n "anthropic-version" -- src/Ghcp/Features/CopilotMessagesWire src/Ghcp/Features/UpstreamDispatch`
       (no header is sent);
     - `git grep -nE "OperatingSystem\.Is|RuntimeInformation" -- src/Ghcp/Features/CopilotMessagesWire src/Ghcp/Features/AnthropicMessagesProtocol src/Ghcp/Features/Messages src/Ghcp/Kernel/ProxyErrors`;
     - family seam is single: `git grep -nE "\"claude-(opus|sonnet|haiku)-\"" -- src ":(exclude)src/Ghcp/Features/ModelResolution/ClaudeFamilyTable.cs"`
       and `git grep -nE "claude-[a-z0-9.-]+-20[0-9]{6}" -- src` (no dated id in product code).
   - Zero IL2xxx/IL3xxx warnings; no new package; STJ source generation or raw reader/writer only.
   - Every test `[Timeout(10_000)]` or less; no sleeps, no `Task.Delay` (timeouts via a handler that throws the
     timeout exception and `FakeTimeProvider` where a clock is read). HostTests use the in-process mock; the
     egress detector (0002b) reports 0 violations.
   - **Test quality (binding).** Each proof test exists, passes, drives product code (validator, scanner, plan,
     rewriter, runner, endpoint or mapping) and fails under its mutation. Inputs below are minimums; every branch
     the implementation adds gets a row. Fixtures hold only what an assertion reads. The 0005 chat HostTests that
     pin raw upstream error bodies (`UpstreamErrorStatusBodyAndDiagnosticsAreForwarded`) are updated, not
     deleted, to the normalized body.
     An unimplemented vocabulary member (`Produce` default arm, `ShouldRemoveElement` default arm,
     `ShouldRemoveProperty` default arm for a predicate outside the declared facts-marked set, `RewriteString`
     transform) throws `NotSupportedException`; a test proves each throws, and one test proves a member in the
     facts-marked set still reads `IsPathMarked` (mutation: facts-marked arm made to throw).

   | Area | Proof tests (inputs) | Mutation each must catch |
   |---|---|---|
   | Validation (CodecTests) | one case per rule in section A, both sides of numeric bounds, every enum, `temperature: null` (rejected), missing `max_tokens`, `max_tokens` `1.0`/`-0`/`1.5`/`2^53`, every block type accepted per role, a `document` on assistant (rejected, union entries), unknown block type (flattened union entries, order), `tool_reference` with key unset and set, built-in tool without `input_schema` (accepted), custom tool without name/schema, `input_schema.type:"string"`, undeclared `tool_choice.name`, `thinking.enabled` with `budget_tokens: 0`, effort `huge`, strict `format` extra key, legacy `output_format` with an extra key, `service_tier: "priority"`, zod order rows (`{model:"", service_tier:"priority"}` without `max_tokens` -> `model, service_tier, max_tokens`; `max_tokens:-1` + undeclared tool -> refine after `max_tokens`; refine skipped under `temperature:"x"`, missing `max_tokens`, `service_tier:"priority"`; refine kept under `model:""` and `temperature: 9`), `output_config: null` and `output_config.format: null` (`invalid_type`), `system: {}`, empty `messages`, duplicate keys, invalid UTF-8, BOM, malformed/empty body, Content-Type missing/`text/plain`/`Application/JSON`/form; all compared with oracle `error.json` | a rule removed; `param` changed; nullable accepted where zod rejects; union order changed; `tool_reference` accepted while unset; legacy format not validated; `max_tokens` ordered in base-schema position; refine run despite an aborting issue; refine skipped after `too_small` |
   | Legacy upgrade (`MessagesLegacyUpgrade*`) | `output_format` alone; with `output_config.effort`; with `output_config.format` (current wins); `output_format: null`; with `name` on an eligible model (reaches upstream as `output_config.format` without `name`); with `name` on `claude-sonnet-4.5` (not native; the mock entry has no `/responses`, so the format 400 `unsupported_output_config_format`, section B); with `strict` (not native, same 400); effects | upgrade skipped; legacy wins; upgrade after selection (eligibility misses the format); `name` survives |
   | Request plan (oracle fixtures, >= 45) | every op of section C incl. the probe cases `dash-model` (upstream `model` is the catalog id), `basic`, `thinking`, `outfmt`, `outcfg-rejecting`, `effort-null`, `effort-low-clamp`, `cache`, `cc-ttl`, `marker`, `marker-then-thinking`, `empties`, `searchflat` (+ image, document, tool_reference, empty-text parts), `vision`; adaptive with explicit effort kept, without `adaptive_thinking` (unchanged), on a rejecting model (no effort injected); thinking filter each keep/drop condition; `temperature: null` + `top_p`; clamp equal/above/no limit; `citations` top-level vs block-level; `system` string emptied by the marker; `sys-role-empty` (system-role `""` and `[]` removed); `cache_control: []` kept and `["a"]` -> `{}`; effort clamp emitted as `SetAtPath`; fixture integrity over every family | model not rewritten (sent id forwarded); originally-empty system-role message kept; empty-array `cache_control` rewritten; `cache_control` in `tool_result.content` normalized; `{ttl}` kept; string `cache_control` dropped; marker strip after the thinking filter; emptied assistant removed after the filter; effort computed when caller set one; clamp below the limit; block `citations` removed; flatten join wrong; integrity accepts an unlisted id |
   | Headers (CodecTests + HostTests capture) | `X-Initiator: agent` on a first user-only turn; no default `X-Interaction-Type`/`X-Interaction-Id`; client `x-interaction-type: conversation-user` + no marker (forwarded, initiator still `agent`); marker -> subagent + task/session ids; all six client headers forwarded; no `copilot-vision-request` with an image; `anthropic-beta` strip (context, mid-conversation, spaces, empty entries `a,,b` -> `a,b`, all stripped -> absent); client `anthropic-version` and `x-api-key` not forwarded; 401 replay keeps body bytes and headers | Chat defaults applied on Messages; vision sent; beta joined with `, `; empty beta entry kept; empty beta header sent; anthropic-version forwarded |
   | Decision and profile | `PassthroughDecision` for Messages: native model; model without `/v1/messages`; unknown model; structured output on native-eligible, on `claude-sonnet-4.5`, on `claude-opus-4.7`, without `structured_outputs`, with `strict`, with `description`, `format: null` (direct unit input only); which 400: format on an unknown model and on a chat-only model (format 400), format on a `/responses`-only model (pending 400), no format on an unknown model (pending 400); image-only; chat client unchanged; `CopilotModelQuirks` each set member and an unknown model | native chosen for a rejecting model; `format: null` treated as present; format 400 given to a `/responses` model; pending 400 given to an unknown model with a format; non-native forwarded; chat client gets ForwardRaw |
   | Claude family mapping (`ClaudeFamilyResolution*` CodecTests, `MessagesParity` HostTests) | every row of `Fixtures/ModelResolution/claude-family.oracle.json` (ghc-proxy `resolveModel` output) for: `claude-opus-4-1-20250805`, `claude-opus-5-5-20261101`, `claude-sonnet-4-5-20250929`, `claude-sonnet-5-5-20261101`, `claude-haiku-4-5-20251001`, `claude-haiku-5-5-20261101`, `claude-opus-4-1`, `claude-opus-4.1`, `claude-opus-` (all mapped); `claude-opus-5-5`, `claude-haiku-4-5` (dash/dot wins over family: `claude-haiku-4.5` in catalog A, not the default); `claude-3-5-haiku-20241022`, `claude-3-7-sonnet-20250219`, `Claude-Opus-4-1`, `claude-opus`, `claude-x` (unmapped -> pending 400); `gpt-4-1` (dash/dot to `gpt-4.1` in catalog A, unchanged in B; never family-mapped); each on catalog A (current defaults) and catalog B (legacy `claude-sonnet-5`/`claude-haiku-4.5`); `MODEL_FALLBACK_CLAUDE_HAIKU` env override; family default absent from the catalog (non-native 400); Chat scope skips the table (`claude-opus-4-1-20250805` forwarded unchanged on `/chat/completions`, as 0005); HostTests: a dated haiku id and a dated opus id POSTed to `/v1/messages` reach the mock `/v1/messages` with the catalog id in `model` (delta `messages-family-native`); **routing pin (operator 2026-12-18):** `ClaudeFamilyRoutingPinTests` asserts, for every row of both catalog fixtures, `PassthroughDecision` = native or the pending 400 exactly as `ghcpRoute` says. Catalog B pins at least one mapped id that stays `pending-400` (dated sonnet -> `claude-sonnet-5`, chat-only). HostTests post one `native` row and one `pending-400` row per catalog | a table row removed; rows reordered so `claude-haiku-` is tested after a broader prefix; prefix matched case-insensitively; family step run before dash/dot normalization; legacy rule ignored (catalog B gets the current default); env override ignored; family step applied on Chat; mapped id not written upstream (op 0a); a mapped id routed native although its default lacks `/v1/messages`; `ghcpRoute` column ignored (a test passes with a flipped value) |
   | Response (CodecTests + HostTests) | non-stream JSON verbatim; non-JSON 200 -> 500 Anthropic dialect; `stream:false` + SSE -> 500; `stream:true` + JSON -> 200 empty; stream: `id:`/`retry:`/comment dropped, data-less events (`retry` only, `id` only, `event` only, empty `event:` alone) emitted as `data: `, event names kept, empty `event:` value emits no `event:` line, `data:` without space, `data:  two`, `data:\tx`, `data:\u00A0x`, `data:\uFEFFx` (whole leading-whitespace run stripped), `data:\u0085x` and `data:\u200Bx` (kept), trailing spaces kept, bare `data` line ignored, ` data: x`/`data : x` ignored, CRLF and CR input, multi-line data (delta), unterminated trailing event discarded, mid-stream failure ends without error event; byte-level expected output | `id:` forwarded; data-less event skipped; one-space strip only (`data:  two` keeps a space); bare `data` line emits an event; empty `event:` line written; Chat switched to the fetch-event-stream rule; whitespace set replaced by `char.IsWhiteSpace`; trailing event emitted; multi-line data joined on one line; error event synthesized |
   | Error dialects (CodecTests) | every `ProxyErrorKind` encoded in both dialects with `param`/`code`/`details`/`Retry-After`; upstream body with top-level `type` not wrapped; without it wrapped; non-object upstream body fallback; empty body fallback message per route; `upstreamErrorType` 429/529/other incl. 401/403; 429/529 bodies and `retry-after` from the direct `throwUpstreamError` oracle; `runtime-error-message` cases assert presence, not text; path rule (`/v1/messages`, `/v1/messages/`, `/v1/messages/count_tokens`, `/v1/messages//`, `/V1/Messages`, `/messages`, `/chat/completions`) | dialect chosen by route instead of path; double wrap; `retry-after` dropped; 401 typed as `authentication_error` |
   | Terminal mapping and routes (HostTests) | timeout before headers -> 504 on Messages (Part A) and on Chat (Part B; Part A keeps chat's 0005 behavior); connection refused -> 500; missing bearer (`CopilotBearerUnavailableException`) -> 500 message; another `InvalidOperationException` -> generic 500; Part A: chat upstream 400 still copied raw (`ChatUpstreamErrorIsStillCopiedRaw`), Part B flips it; upstream 400/401/429/529/500 on Messages (bodies normalized; one upstream call for 429/529) and, in Part B, on Chat; `GET /v1/messages`, `PUT /v1/messages`, `/v1/nope`, `/nope`, `/messages` -> 404 per dialect; `/v1/messages/` served; `/v1/messages?x=1` served; client abort writes nothing; S3/S4 through the host | any `InvalidOperationException` mapped to `Copilot token not found`; Part A chat error normalized (cut not observable); timeout mapped to 500; wrong-method 405 kept; trailing slash 404; upstream body copied raw |
   | Guard (if section G lands here) | `self-test` case `fail-fixture-messages` (an `out.messages.json` with `output_format`); captures mode sees a `/v1/messages` capture | Messages list ignored |

2. **Judging artifact.** `gate --json`, the PR CI run id on the final head,
   `docs/evidence/0006-messages-native-passthrough.md` with `0006-messages-native-passthrough/` (`mutations/`,
   `probes/`), the fixture trees, and the S3/S4 smoke output.
3. **Failure control.**
   - **Vocabulary.** A shaping rule the vocabulary cannot express is a canonical-ir.md change in the same PR with a
     reason, never an ad-hoc path. Known edits are listed below; any other needs its own reason.
   - **Oracle disagreement.** The oracle wins for parity; fix the doc. Where following it would break decision 7
     or 15, or would emit a malformed protocol frame, stop and propose a delta (as done for
     `messages-sse-multiline`). Never ship a silent difference.
   - **Never leave loopback.** No test, mock or smoke step contacts Copilot or Anthropic. P-V and P-M stay
     deferred.
   - **Model resolution.** The family mapping is one table (`ClaudeFamilyTable`) behind `ModelResolver`; a
     per-model branch, a second prefix test or a dated id anywhere else in `src` fails the Done-when greps. If a
     probe shows a Claude id shape that ghc-proxy maps and the table cannot express (a non-prefix rule), stop and
     report; do not add a special case.
   - **Cut line (pre-agreed).** Part A = sections A-D + F + the Messages half of E (dialect encoders, the mapping
     for Messages routes, the runner throwing `UpstreamFailureException` on the Messages wire only, unknown-path
     404, the bearer exception) + the Messages-scoped family mapping. Part B = moving the chat route onto the shared mapping (chat upstream
     body normalization, chat 504) and section G. If the run nears its budget after Part A is green, Part B moves
     whole to `goals/0006b-chat-terminal-mapping.md` (Ready, prerequisite 0006). Rows are never thinned. Part A
     alone leaves `main` compliant with every binding decision: Messages is complete, errors on Messages routes
     are dialect-correct, chat keeps its 0005 behavior (raw upstream error copy pinned by `ChatUpstreamErrorIsStillCopiedRaw`, the
     0001 empty-500 timeout note stays open and listed, model resolution without the family step, SSE `Spec` rule), and decision 15 holds because no Messages fixture or capture carries `output_format`
     (asserted by a CodecTests check over `*.out.messages.json` even without the guard). Part A has no inner cut.
     If Part A overruns, stop and report.
   - No OS-specific code is expected; if some becomes necessary it goes under `Platform/`.
4. **Out of scope.**
   - `POST /v1/messages/count_tokens` (0007; until then the path is 404 in the Anthropic dialect, delta
     `messages-count-tokens-pending`).
   - Messages -> Chat (0007) and Messages -> Responses (0009); the `messages-non-native-pending` 400 covers them.
   - `modelRewrites`, compact small-model routing (`smallModel`, `compactUseSmallModel`), and the family fallback on
     Chat and Responses (D5; 0011 flips the scope argument of the section B seam, no new table). The Messages
     family mapping is **in** scope (section B, operator decision 2026-12-17). ghc-proxy applies compact routing on
     Messages (`applyModelPolicy: true`); with the keys pending, ghcp's behavior equals ghc-proxy's default config.
   - Changing Chat's SSE field rule to `fetch-event-stream` (notes, "Follow-ups"); Chat keeps `SseFieldRule.Spec`.
   - `--manual`/`runGuard`, queue, 429/529 retries, queue-synthesized `retry-after` (delta `queue-pending`) and
     overload fallback (0012). `X-Initiator` replay semantics
     beyond the existing 401 replay.
   - `anthropic-version` / `X-GitHub-Api-Version` adoption and the `2026-10-21` request actions (P-M, P-V; notes
     Q1).
   - M365 target and its `anthropic-version: 2023-06-01` (0019b).
   - CORS preflight and dashboard (0016). Request activity recording of the new effects (0016; `PatchOutcome` is
     the seam).
   - `bench macro`/`equivalence` re-runs (0022). S3/S4 rows stay `stage: pre-parity`.
5. **Evidence plan** (`docs/evidence/0006-messages-native-passthrough.md`, 0002c canonical layout).
   - **Mutation proofs (owner rule, binding; 0002c format).** One mutation per run, never batched. Logs go to
     `docs/evidence/0006-messages-native-passthrough/mutations/<id>.red.txt` and `<id>.green.txt` with the
     `commit:`/`command:`/`mutation:`/`- `/`+ ` header, linked relative to the `.md`. The command is
     `dotnet test tests/<Project>/<Project>.csproj -c Release -p:RestoreLockedMode=true -- --treenode-filter
     "/*/<Namespace>/<Class>/*" --output detailed --show-test-results all` (class or narrower; host env prefix as
     in 0005's logs), or `dotnet fsi build.fsx self-test` for harness cases. The green log carries `restored:`. The
     table header is `| Id | Mutation | Test | Red log | Green log | Result |`, and each row cites fully qualified
     test names copied from its red log. A mutation without a red log is `not run`; a mutation that does not
     compile is not evidence. Every right-hand-column entry above gets its own id (about 72 in Part A, 9 in
     Part B). `evidence-guard` must pass.
   - The `x-facts-marked-arm` row stays `not run` while the facts-marked predicate set is empty; it activates
     with the first `MarkPath` caller that adds a member to that set (section C).
   - The merging PR's squash title is `feat: Goal 0006 <title> (#N)`. It makes `Done` the first word of this file's
     `Status:` and of the design.md goal-table cell, and appends `0006-messages-native-passthrough` to
     `.harness/evidence-frozen.txt`. If the cut line is used, 0006b's PR does the same for its own stem.
   - Under `probes/`: every oracle generator and probe script text, exact command, Bun version, ghc-proxy commit,
     and raw output.
   - A ghc-proxy rule -> op -> fixture -> test table covering every bullet of sections A-E.
   - The dated Anthropic citation for section G and the P-V/P-M deferral note.
   - JIT/AOT counts per RID, filtered counts, smoke output.
6. **Mergeable alone.** Yes.
   - Every 0001-0005 smoke case stays green.
   - Behavior changes: new `/v1/messages` route; Claude family ids on Messages resolve to the family default;
     JSON 404 for unknown paths; Anthropic dialect on Messages paths; under Part B, chat upstream errors normalized
     and chat timeouts 504. Chat model resolution is unchanged (the family step is Messages-scoped).
   - Size: Part A about 15.5 h. Validator incl. union and zod order 3 h, Messages predicates/producers/plan and the
     dispatch extraction 3 h, decision/profile/quirks 1 h, family mapping seam + oracle table 1 h, frame writer,
     SSE field rule and response 1.5 h, error kinds, encoders, mapping, bearer exception and 404 fallback 1.5 h,
     mock + S3/S4 + smoke 1 h, oracle fixtures and RFC 6902 patches 1 h, evidence and ~72 mutation ids 3.5 h (the
     long pole). Part B about 2 h. Still one PR (0005 was comparable); the cut line below Part A is unchanged. Stop and report at the budget, never thin a row.

## Design-doc edits this goal makes (same PR, each with its reason)

- **canonical-ir.md section 3:** `ProxyError` gains `RetryAfter`/`UpstreamBody` (already listed) as implemented;
  the dialect rule names `ErrorDialect.ForPath` (one trailing slash normalized) and the "do not wrap a body that
  already has `type`" rule; `upstreamErrorType` covers 401/403 explicitly (already stated).
- **canonical-ir.md section 4:** fidelity rule 3 states `format: null` is absent; version table rows for Copilot
  Messages `anthropic-version` and `X-GitHub-Api-Version` record "deferred (0006, 2026-12-17), fallback in
  effect"; the deprecated-field row for Messages `output_format` cites the 2026-12-17 Anthropic reference.
- **canonical-ir.md section 5:**
  - `CopilotMessagesWire` op list replaced by section C's order (op 0 legacy, op 1 marker strip, then the native
    entry order); the op-0 text fixes "`RenameKey output_format -> output_config`" (wrong nesting) to the
    producer-only form; `current_spelling_present` covers the nested `output_config.format` spelling.
  - Op 0a (model write-back, same `SetAtPath model` as Chat) added to the `CopilotMessagesWire` list.
  - New predicate `messages_cache_control_extra_keys`; `ProjectObject` gains an optional `When` predicate (op
    signature change, reason: op 6 applies only to `cache_control` objects with a key other than `type`); the effort
    clamp is a plan-time `SetAtPath output_config.effort` (no new string transform; `RewriteString` has no profile);
    predicate/producer dispatch lives outside `JsonRewriteEngine.cs`, with one declared facts-marked set; the
    `messages_placeholder_thinking` row gets the exact keep rule; `subagent_marker_emptied` notes the Messages
    order (filter-emptied assistant messages are kept).
  - Messages headers: no Chat defaults, no vision flag; beta strip rule; no `anthropic-version` while deferred.
  - "Frame ops: none" becomes "frames parsed with the `fetch-event-stream` field rule (`SseFieldRule`; whole
    leading-whitespace run stripped, colon-less lines ignored) and re-framed per Elysia `sse()` (no `id`, data-less
    events kept, empty `event` omitted), one `data:` line per original line (delta)".
  - `ModelResolver` row (section 5 vocabulary, `ResolvedModel`): exact, dash/dot, then the `ClaudeFamilyTable`
    step (Messages scope in 0006, all generative scopes after 0011), with `ModelResolutionResult.Reason`.
  - The vocabulary paragraph adds: an unimplemented member throws.
- **canonical-ir.md section 7:** Messages fixture families and `.out.messages.json`.
- **parity-matrix.md:** rows `POST /v1/messages` (native implemented; non-native pending), native Messages
  shaping, error dialects, unknown path 404, header profile (messages), legacy inbound (Messages) get status; the
  0001 timeout note resolved (Part B) or kept (if cut); new deltas `messages-non-native-pending`,
  `messages-count-tokens-pending`, `messages-duplicate-keys`, `messages-invalid-utf8`, `messages-content-type`,
  `messages-response-bytes`, `messages-sse-multiline`, `messages-family-native` (upstream: a family-mapped id
  whose default is native-eligible goes to `/v1/messages`, where ghc-proxy uses chat; 0007 keeps native by default; it switches to chat only on a failing real-catalog
  test),
  `queue-pending` (client: no queue-synthesized `retry-after` and no 429/529 retry until 0012),
  `runtime-error-message` (client: runtime exception text not compared); `chat-diagnostic-headers` renamed
  `diagnostic-headers` covering both routes; `legacy-upgrade` extended with Messages `output_format`.
  **Parity fix recorded (operator decision 2026-12-17, P1-4 option B):** the `modelFallback` row (line 89) gets
  "Messages family mapping of non-catalog `claude-opus-`/`claude-sonnet-`/`claude-haiku-` ids: 0006 (parity with
  `model-resolver.ts:67-82`; Chat/Responses scope and D5 remain 0011)", and the Notes section gains one bullet
  saying the 0006 draft's "non-native 400 for dated Claude ids" was a parity gap closed in 0006, not a delta. The
  `family-fallback` delta row is unchanged (it describes the D5 extension to other paths, still 0011's).
- **slice-map.md and `.harness/slice-dependencies.txt`:** `Messages` (`MessagesEndpoint`, `MessagesHandler`),
  `AnthropicMessagesProtocol` (`AnthropicMessagesRequestValidator`, `AnthropicMessagesRequestFacts`,
  `AnthropicErrorEncoder`), `CopilotMessagesWire` (`CopilotMessagesPatchPlan`, `CopilotMessagesFrameWriter`,
  producers/predicates), `ModelResolution` (`CopilotModelQuirks`, `ModelProfile`, `ClaudeFamilyTable`,
  `ModelResolutionScope`), `Kernel/ProxyErrors` (`ProxyErrorMapping`, `ErrorDialect`), `Kernel/Sse`
  (`SseFieldRule`), `Kernel/UpstreamCredentials` (`CopilotBearerUnavailableException`), `OpenAiChatProtocol` (`OpenAiErrorEncoder`, moved from
  `ChatCompletions`); rows `CopilotMessagesWire -> AnthropicMessagesProtocol`, `CopilotMessagesWire ->
  ModelResolution`, `ModelResolution -> GhcpConfiguration` (family defaults), `Hosting` fallback route.
- **harness-and-ci.md:** smoke S3/S4 and 404 checks; mock `/v1/messages` and `anthropic-beta` capture; guard row
  (section G).
- **performance.md:** S3/S4 scenario files exist; passthrough-patched on native.
- **design.md goal table:** 0006 Ready; 0006c (version adoption, notes Q1) listed; 0006b listed if the cut is used.
- **goals/0011-model-routing-policies.md:** its family-fallback item becomes "turn the 0006 family step on for
  Chat and Responses (D5)"; the table and the Messages tests already exist.
- **`.harness/loc-ratchet.txt`:** `JsonRewriteEngine.cs` lowered to its new line count.
