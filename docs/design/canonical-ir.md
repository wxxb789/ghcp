# Canonical IR, adapters, passthrough tiers and patch operations

## 1. Where ghc-proxy is pairwise today

| Axis | ghc-proxy today | Count |
|---|---|---|
| Request translation | Anthropic -> Chat (`anthropic-normalizer` -> `core/conversation` -> `core/capi/plan-builder`), Anthropic -> Responses (`anthropic-to-responses.ts`, direct typed mapping), Responses -> Chat (`responses-to-chat*.ts`) | 3 directed translators, each with its own validation/policy code |
| Response translation | Chat -> Anthropic (`openai-normalizer`, `openai-anthropic-mapper`), Responses -> Anthropic (`responses-to-anthropic.ts`), Chat -> Responses (`chat-to-responses*.ts`) | 3 more |
| Stream translation | `anthropic-stream-transducer.ts` (Chat SSE -> Anthropic), `responses-stream-translator.ts` (Responses SSE -> Anthropic), `chat-to-responses` stream bridge | 3 stateful transducers |
| Same-protocol shaping | Chat: full rebuild via `OpenAIChatAdapter` + CAPI plan on every request and chunk. Messages native: sanitizer functions on the parsed payload. Responses: input policies + stream-id shim. Each written against its own parsed object model | 3 separate shaping styles |
| Strategy selection | Three registries (`routes/{messages,responses,chat-completions}/strategy-registry.ts`), each with own fallback-eligibility file | 3 x registry + 3 x eligibility |
| Combinations served | messages->{messages,responses,chat}, responses->{responses,chat}, chat->{chat} = 6 of 9 | Chat clients cannot reach Responses-only models; Responses clients cannot reach Messages-only models |
| Credentials | device flow (`auth.ts`, `accounts/device-auth.ts`), `--github-token`, `GH_TOKEN` via `entrypoint.sh`, legacy config migration in `credentials.ts`, M365 via `msc-auth.ts` (in-process in ghcp, D15); refresh in `copilot-token.ts` + `copilot-client.ts` + `m365-credential.ts` | origins handled at their call sites |
| Config | `start.ts` merges CLI args with `config.json` per field (`parseIntArg` + manual fallbacks), env read at use sites (`model-resolver.ts`, `start.ts`), `ConfigStore` plus legacy `shouldUse*()` | each option resolved ad hoc |
| UI | Each view fetches its own `/dashboard/api/*` projection; contract types hand-maintained in `routes/dashboard/contract.ts` | per-view fetch/poll code |

Adding a fourth client protocol or upstream wire in ghc-proxy means up to 2 x 3 new
request/response translators and 3 stream transducers. In ghcp it means one adapter on one side.

## 2. Adapter seams and counts

```text
client JSON/SSE <-> [inbound adapter: decoder + response encoder + stream encoder + error encoder]
                         <-> ConversationRequest / ConversationResponse / ConversationStreamEvent / ProxyError
                    <-> [outbound wire adapter: request encoder + request patch ops + response decoder
                         + SSE decoder + frame patch ops]
                         <-> Copilot wire on a RouteTarget (GitHub Copilot, GHE Copilot, M365 gateway)
```

| Axis | Inbound (M) | Outbound (N) | Pairwise would be | ghcp |
|---|---|---|---|---|
| Generative request/response | OpenAI Chat, OpenAI Responses, Anthropic Messages (M = 3) | Copilot `/chat/completions`, `/responses`, `/v1/messages` (N = 3) | 9 directed pairs x 2 directions | **6 adapters** |
| Streaming | 3 client SSE encoders | 3 upstream SSE decoders | 9 transducers | **6 codecs** + 1 shared `SseFrameReader`/`SseFrameWriter` |
| Copilot shaping | - | one patch-op list per wire, used by passthrough and translated paths alike | 3 shaping styles x paths | **3 patch lists** |
| Decisions | OpenAI Decisions, System One (2) | Copilot `/v1/decisions`, `/v1/systemone` (2) | 4 | **4** via `DecisionQuestionSet` |
| Credentials | origins: device flow, `--github-token`, `GHCP_GITHUB_TOKEN`, credentials file, ghc-proxy import (5) -> `GitHubTokenStore` | consumers through `IUpstreamBearerSource`: `CopilotTokenExchanger` (GitHub, GHE), `M365BrokerCredential` (2) | 10 | **7** |
| Config | sources: CLI, env (incl. legacy names), `config.json` (3); a per-key `JsonDocument` registry reads strict JSON types instead of using the `IConfiguration` binder | one immutable `GhcpOptions` tree, merged per key with its source recorded; hard-fail file settings exit 1, CLI/env usage errors exit 2 | per-option merges | **3 + 1** |
| Dashboard | N projections defined once in C# (STJ contracts) -> generated TS client | M views consume the generated client and one poller | per-view fetch code | **N + M** |
| Platform | concerns: app data dir, credential protection, owner-only files, process/browser launch, editor install probe, M365 token broker (6) | implementations: Windows, Linux, macOS (3); M365 broker: 2 named Windows backends, ordered only by `M365BrokerChain` (D16) | OS checks at call sites | **6 interfaces x 3 OS**, selected once |

M365 is a route target, not a wire: it serves the Messages and Responses wires with its own base
URL, credential source, header profile and gates. Targets and wires are orthogonal (`RouteTarget`
x `UpstreamWire`), so M365 adds zero translators.

Embeddings, images, models, token and usage have one client protocol and one upstream wire with the
same shapes. They are explicit passthrough slices (model admission + body normalization) and do not
use the IR.

## 3. IR outline (`Kernel/Conversation`)

All IR types are sealed records or readonly structs, built by inbound decoders with
`Utf8JsonReader` and consumed by outbound encoders writing with `Utf8JsonWriter`.

**Buffer ownership.** The request body is read into one contiguous buffer rented from
`ArrayPool<byte>` through a `RequestBufferLease` (`IDisposable`). The lease has exactly one owner,
`GenerativePipelineRunner`, on every tier (forward-raw, passthrough-patched and translated). It
rents the lease and disposes it once, at the end of the exchange: after the response has been
committed and after the overload-fallback hop, if any (section 5). `ConversationRequest`, its
`JsonText` slices and the passthrough rewriter only *borrow* the buffer; none of them disposes it.

0001 staging: `ChatCompletionsHandler` rents and grows the pooled request buffer and returns it in
`finally`; `GenerativePipelineRunner` only borrows the `ReadOnlyMemory<byte>`. Goal 0007 introduces
`RequestBufferLease` and runner ownership: rent once, dispose once after response commit and after
the overload-fallback hop, if any. Goals 0007 and 0012 already rely on this invariant; only its
landing goal changes.

**SSE frames are contiguous.** `SseFrameReader` linearizes each frame's `data` payload into a
reusable contiguous pooled scratch buffer. That step is needed anyway to concatenate multi-line
`data:` fields, and it also means a frame never straddles `PipeReader` segments. Decoders therefore
always see a single-segment `ReadOnlyMemory<byte>`, and stream-event `JsonText` slices point into
that scratch buffer. They stay valid only for the callback (`ConversationStreamEvent` is borrowed).
At end of stream the decoder passes `isFinalBlock: true` once, so a stream that ends `data: tail\r\r`
dispatches its last event instead of holding the trailing CR back for a byte that never arrives; an
event still missing its blank line is discarded, as the SSE spec requires.

**`JsonText`** has two modes:

- **Slice mode** holds the complete quoted JSON string token as received, from the reader's
  `TokenStartIndex` through the closing quote, in the request buffer or the frame scratch buffer.
  It is written with `WriteRawValue(span, skipInputValidation: true)`. That is safe because the
  bytes were already accepted by `Utf8JsonReader` as exactly one string token (invariant asserted
  in debug builds). Lone surrogate escapes such as `\uD800` pass through unchanged, exactly as
  ghc-proxy forwards them.
- **Owned mode** holds a `string` for values the proxy synthesizes or rewrites: concatenated
  blocks, flattened `search_result` text, joined instructions, marker-stripped text. It is written
  with `WriteStringValue`, so normal escaping applies.

`JsonText.Decode()` produces a `string` only where needed (token counting, marker detection).
Fixture `json-text-escapes` covers `\uXXXX`, surrogate pairs, lone surrogates, `\"`, `\\`, control
escapes, raw non-ASCII, and frames split across pipe segments.

**ConversationRequest**

| Field | Type / notes |
|---|---|
| `RequestedModel` | string as sent; `ResolvedModel` set by `ModelResolver` |
| `Instructions` | `ConversationPart[]` (system / developer; Responses `instructions`) with `CacheHint?` |
| `Turns` | `ConversationTurn[]`: `Role` (User, Assistant, Tool), `Parts` |
| `ConversationPart` (closed union) | `Text{JsonText, Citations?}`, `Image{url or base64 + media type, detail}`, `Document{source, title}`, `SearchResult{source,title,content}`, `ToolCall{CallId, Name, ArgumentsJson, Kind: Function/Custom/Builtin}`, `ToolResult{CallId, Parts, IsError}`, `Reasoning{SummaryText?, Opaque: OpaqueCarrier?}`, `Compaction{OpaqueCarrier}`, `Refusal{JsonText}`, `ToolAddition/ToolRemoval/ToolReference{Name}`; any part may carry `CacheHint` |
| `Tools` | `ToolDeclaration`: `Function{Name, Description, ParametersSchema: raw JSON, Strict?}`, `Custom{Name, Format}`, `Builtin{WireTag ("web_search", "x_search", "bash_20250124", ...), Raw, OriginProtocol}` |
| `ToolChoice` | Auto, None, Required, Named(name), Allowed(names, mode); `ParallelToolCalls?` |
| `Generation` | `MaxOutputTokens?`, `Temperature?`, `TopP?`, `TopK?`, `StopSequences[]`, `Seed?`, `N?`, `PresencePenalty?`, `FrequencyPenalty?`, `LogitBias?`, `Logprobs?`, `TopLogprobs?` |
| `Reasoning` | `Mode` (Unspecified, Disabled, Enabled{BudgetTokens}, Adaptive), `Effort?` (None, Minimal, Low, Medium, High, XHigh, Max), `SummaryMode?` |
| `OutputFormat` | Text, JsonObject, JsonSchema{Name?, Schema raw, Description?, Strict?} |
| `Streaming` | `Stream`, `IncludeUsage` |
| `Continuation` | `PreviousResponseId?`, `ConversationId?`, `Store?`, `Truncation?` (Responses) |
| `Metadata` | `User?`, `Metadata` (raw), `ServiceTier?`, `Betas[]` (anthropic-beta), `ContextManagement?` (raw) |
| `ClientContext` | session id (`x-session-id`/`X-Client-Session-Id`), interaction/agent-task ids, subagent flag, initiator |
| `Extensions` | unknown fields: `(OriginProtocol, path, raw JSON)`; re-emitted only on the same protocol's wire, otherwise handled by fidelity rule 6 |

**ConversationResponse**: `Id`, `ServedModel`, `Output: ConversationPart[]`, `StopReason`
(EndTurn, MaxTokens, StopSequence(seq), ToolUse, ContentFilter, Refusal, PauseTurn,
Incomplete(reason), Failed), `Usage: TokenUsage`, `Created`, `ServiceTier?`.

**TokenUsage**: `InputTokens?`, `OutputTokens?`, `CacheReadInputTokens?`,
`CacheCreationInputTokens?`, `ReasoningTokens?`, `TotalTokens?`. Null means "unknown"; encoders
that must emit a number (Anthropic) write `0` and never estimate.

**ConversationStreamEvent** (readonly struct, borrowed: valid only during the callback; holders copy):
`ResponseStarted{Id, Model, Usage?}`, `PartStarted{Index, Kind, CallId?, Name?}`,
`TextDelta{Index, JsonText}`, `ReasoningDelta{Index, JsonText}`, `ReasoningCarrier{Index, OpaqueCarrier}`,
`ToolArgumentsDelta{Index, fragment}`, `CitationAdded{Index, raw}`, `PartCompleted{Index}`,
`UsageUpdated{TokenUsage}`, `ResponseCompleted{StopReason, TokenUsage}`, `StreamFailed{ProxyError}`,
`KeepAlive`. Builtin-tool items (`web_search_call`, `custom_tool_call`) travel as
`OpaqueItem{WireTag, raw}` and are encodable only to the protocol they came from.
`ToolArgumentsWhitespaceGuard` (structural whitespace run > 20, in-string run > 256, as in
ghc-proxy's `function-call-stream-guard.ts`) runs inside wire decoders and turns a runaway into
`StreamFailed`.

**OpaqueCarrier**: `(OriginWire, ItemId?, EncryptedContent?, Signature?)`. Replaces ghc-proxy's
`signature-codec` and `cm1#` compaction carrier; carriers encode into Anthropic `signature`
strings with a versioned prefix and decode back to Responses `reasoning`/`compaction` items.

**ProxyError**: `Kind`, `HttpStatus`, `Message`, `Param?`, `Code?`, `Details?`, `RetryAfter?`, and
`UpstreamBody?` (sanitized, never logged raw). The table below is the complete kind -> status ->
`type` mapping. It matches ghc-proxy (`src/lib/error.ts`, `error-dialect.ts`, `server.ts`,
`routes/middleware/loopback-guard.ts`).

| Kind | Status | `type` | Source in ghc-proxy |
|---|---|---|---|
| InvalidRequest | 400 (or the validator's 4xx) | `invalid_request_error` | `throwInvalidRequestError`, `resolveModelOrThrow` |
| LocalRefusal | 403 (loopback guard, M365 peer gate), 400 (M365 path gate), 503 (M365 unavailable) | `invalid_request_error` | `rejectNonLoopbackPeer`, `pathRefusalResponse` |
| MisdirectedHost | 421 | `invalid_request_error` | `pathRefusalResponse` in the account-routing wrapper |
| NotFound | 404 | `not_found_error` ("Unknown endpoint. Check the request path.") | `localErrorType`, `NOT_FOUND_MESSAGE` |
| QueueFull | 503 | `overloaded_error` (+ `Retry-After`) | upstream queue |
| Timeout | 504 | `timeout_error` | `toErrorResponse` |
| TranslationFailure | 400 / 502 | `translation_error`, `code` = kind | `fromTranslationFailure` |
| UpstreamError | upstream status | upstream body passed through; when absent or unparseable: 429 -> `rate_limit_error`, 529 -> `overloaded_error`, else `upstream_error` (this covers upstream 401/403) | `upstreamErrorType` |
| Internal | 500 (incl. connection failure after retries and a missing Copilot token) | `error` | `claimedErrorStatus ?? 500` |

Each kind is encoded in the OpenAI dialect `{error:{message,type,param,code}}` or the Anthropic
dialect `{type:"error",error:{type,message}}`, and stream errors use each protocol's error event.
The dialect is chosen from the request path (`isMessagesPath`). The status-code table in
parity-matrix.md is binding.

## 4. Wire selection and fidelity

Fidelity is evaluated as `CopilotFidelity.Evaluate(feature, wire, ModelProfile)` and returns
`Exact`, `Lossy(code)` or `Unsupported(code)`. Inbound decoders report which IR features a request
uses (`RequestFacts`). `ModelProfile` is the resolved model's advertised capabilities from the
catalog combined with dated quirk sets:

- **Advertised capabilities**: `supported_endpoints`, `supports.{structured_outputs, adaptive_thinking,
  reasoning_effort[], tool_calls, parallel_tool_calls, streaming, vision}`, and
  `limits.{max_output_tokens, max_prompt_tokens}`.
- **Quirk sets** (`CopilotModelQuirks`): `MODELS_REJECTING_OUTPUT_CONFIG` (`claude-sonnet-4.5`,
  `claude-haiku-4.5`), `MODELS_BLOCKING_NATIVE_STRUCTURED_OUTPUT` (`claude-opus-4.7`,
  `claude-sonnet-4.6`), the unranked-effort reject list (`grok-4.5` + `none`), and the image-only
  classification. Each entry carries its probe citation and date, as in ghc-proxy. The GPT-5-only
  quirks (the `gpt-5.4`/`gpt-5.4-*` token-field list and the `*-codex` `top_p` exemption) are
  deleted, not ported (design.md decision 16; parity-matrix.md "Deleted shims").

A static feature x wire table alone cannot express these gates, so wire-level facts and model-level
facts are kept separate, and the selector consults both.

1. **Legacy default wire.** If the model is unknown to the catalog, or its `supported_endpoints`
   is absent, the candidate list is exactly the client protocol's ghc-proxy default: Chat for Chat
   and Messages clients, Responses for Responses clients (whose handler then applies the 400
   unknown-model rule). No fidelity rejection happens on this branch beyond what ghc-proxy rejects.
2. Otherwise candidates come from the model's advertised endpoints, ordered by the client
   protocol's preference: same protocol first, then Responses, then Chat (ghc-proxy's native >
   responses > chat order for Messages). Image-only models are rejected with 400 first.
3. A candidate is eligible only if no used feature is `Unsupported` for (wire, model). The first
   eligible candidate wins. Example, structured output on native Messages:
   - Bare `{type, schema}` is `Exact`.
   - `{type, schema, name}` is `Exact` after the `name` reduction patch (ghc-proxy
     `reduceOutputFormatForNativeMessages`).
   - A format carrying `description` or `strict` is `Unsupported`.
   - Native Messages is ineligible for any structured output when the model lacks
     `structured_outputs`, is in `MODELS_BLOCKING_NATIVE_STRUCTURED_OUTPUT`, or is in
     `MODELS_REJECTING_OUTPUT_CONFIG` (ghc-proxy `supportsOutputConfig`: op 3 of
     `CopilotMessagesWire` would remove the schema there, so the request moves to the next wire).
   - On Responses, structured output is `Exact`; on Chat it is `Unsupported`. If none is eligible, the request fails `400
   invalid_request_error` naming the first unsupported feature and its JSON path, before any
   upstream call.
4. `Lossy` mappings must be listed in the table with a code (e.g.
   `lossy_tool_result_error_flag_dropped`, `lossy_search_result_flattened`); each occurrence
   increments an effect counter in `RequestActivity`.
5. Fidelity entries that assert Copilot behavior cite a dated probe or upstream error text in a
   code comment (ghc-proxy's "upstream probe" rule).
6. **Fields unknown to the IR.** Preserved on same-protocol passthrough unless the wire's patch
   list removes them or they are on the deprecated-field list below (which always wins) (Chat drops them, matching ghc-proxy's field allowlist). On a translated path
   they are dropped as `Lossy(lossy_field_ignored:<path>)` and counted, matching ghc-proxy's
   `.loose()` ingest followed by known-field mapping. Only fields on the curated
   `SemanticFieldList` are `Unsupported` (400): the ones ghc-proxy rejects explicitly
   (`service_tier`, `stop_sequences` on the Responses path, Anthropic built-in/toolset tools,
   inline `tool_addition` definitions, unsupported structured output). Goal 0007 seeds and tests
   both lists against a corpus of real Claude Code, Codex, Cursor and `ghc-search` requests
   (`metadata`, `context_management`, `container`, `mcp_servers`, `parallel_tool_calls`,
   `prompt_cache_key`, ...), each entry with a reason.

### Protocol versions: latest outbound, legacy inbound (design.md decision 15)

Every encoder and every patch list emits only the latest protocol version the target accepts, with
that version's field names. Inbound decoders accept older spellings. A request is never rejected
only for being old.

**Order.** The legacy upgrade runs first on every path, before wire selection and fidelity gating:
`RequestFactsScanner` reports features under their current names (a legacy `output_format` is
reported as `output_config.format`), inbound decoders map legacy spellings straight into the IR,
and on passthrough-patched the legacy ops are op 0 of each wire's list. Section 4 gates and every
later op therefore see current names only.

**Version per wire and target.** Owner rule: the latest version the upstream actually accepts. The
value ghcp sends is fixed by a dated probe at the named goal's activation. Until then the table
records the candidate (latest official) and the fallback (what ghc-proxy sends today); the goal
ships the candidate if the probe accepts it and the fallback otherwise, and records the result here.

| Wire / target | Version signal | Candidate | Fallback (ghc-proxy) | Probe at |
|---|---|---|---|---|
| Chat, Responses, Messages on Copilot | `X-GitHub-Api-Version` (all generative calls) | deferred: probe P-V moves to 0006 activation (operator Q2, 2026-12-17); generative POSTs stay on `2025-04-01`, models listing on `2026-08-01` | `2025-04-01` (`api-config.ts:20`); models listing `2026-08-01` | 0006 activation |
| Chat, Responses (OpenAI bodies) | none: unversioned, current field names only | - | - | - |
| Messages on Copilot | `anthropic-version` | `2026-10-21` | header not sent | 0006 |
| Messages on M365 | `anthropic-version` | `2026-10-21` | `2023-06-01` (`m365-upstream.ts:17`) | 0019b |
| Messages, Responses on M365 | `X-Llm-Api-Version` | newest value the M365 gateway documents at activation | `2026-10-16` (`m365-upstream.ts:18`) | 0019b |
| Messages (either target), per request | `anthropic-version` fallback | - | a request with a `document` block in an `assistant` turn is sent with the target's fallback version, and the `2026-10-21` actions below do not apply to it | 0006 / 0019b |

An inbound client `anthropic-version` is accepted with any value and never forwarded (ghc-proxy
forwards only `anthropic-beta`); the body is upgraded to current names as for every client.
Anthropic's migration-2026-10-21 notes ("Breaking changes > Messages API") list three request-side
changes, each with a ghcp action:

1. `temperature`, `top_p`, `top_k` removed (400 on every model): `drop+count` (list rows below);
   `CopilotMessagesWire` op 4 no longer applies on that target.
2. A `document` block in an `assistant` message returns 400: the per-request version fallback in
   the table above (no content is dropped or moved).
3. A `text` block with non-empty `citations` in a `user` message, directly or inside a
   `search_result` block, returns 400: `drop+count` of those `citations` keys via
   `RemoveAtPath ... when messages_user_text_citations`.

A target adopts the candidate only when all three are implemented and the activation probe covers
them: the header is accepted; each of the three shapes is rejected unhandled and accepted after
handling; and the fallback version is still accepted for the document case. Otherwise the target
stays on its fallback and records why.

**Deprecated-field list.** Every field the current official reference marks deprecated is on the
per-wire list at `.harness/deprecated-fields.json`, so `deprecated-field-guard` (harness-and-ci.md)
sees it. A listed field is never sent upstream; rule 6 above yields to the list. Each entry has one
action:

- `upgrade`: an equivalent exists. When both spellings are present, the current one wins and the
  deprecated one is removed.
- `drop+count`: no equivalent and not semantic. Removed as `lossy_field_ignored:<path>`.
- `400`: no equivalent and semantic (decision 7). The facts scan rejects the request locally with
  `invalid_request_error` and `param` before dispatch, in the goal that owns the wire; Goal 0007
  later lists these fields in `SemanticFieldList` too.

| Wire | Deprecated field | Action | Mapping / reason | ghc-proxy today |
|---|---|---|---|---|
| Chat | top-level `max_tokens` | upgrade | IR `MaxOutputTokens` -> `max_completion_tokens`. Not synonyms: per ghc-proxy `docs/research/sampling-parameters.md` (probed 2026-07-26), `max_tokens` counts thinking tokens on reasoning models and truncates differently on Gemini; the rename is mandated, so the change is disclosed (delta `chat-token-field`) | forwards `max_tokens`, drops a client `max_completion_tokens` |
| Chat | `functions`, `function_call` | upgrade | `tools`, `tool_choice` (`"none"`/`"auto"` kept, `{name}` -> named function) | dropped by the rebuild |
| Chat | assistant `function_call`; `role: "function"` messages | upgrade | `tool_calls[0]` with a scanner-synthesized `call_fn_<turn>` id; the following `function` message becomes `role: "tool"` with that `tool_call_id` | `role: "function"` rejected 400 by the role enum |
| Chat | `prompt_cache_retention` | drop+count | no equivalent; the Chat allowlist drops it anyway | dropped by the rebuild |
| Responses | `reasoning.generate_summary` | upgrade (unconfirmed) | `reasoning.summary` (same value set). The reference fetched 2026-12-16 shows no deprecation text, so this entry is pending a citable source: if Goal 0008 finds none, the owner decides between keeping the upgrade as an owner decision and forwarding the field as ghc-proxy does | forwarded |
| Responses | MCP tool `connector_id` (`tools[*]` with `type: "mcp"`) | 400 | deprecated "for models released after September 1, 2026" in favor of `server_url`/`tunnel_id`, which address a different thing, so no equivalent; semantic (selects the server). Goal 0008 re-checks at activation whether Copilot needs it | forwarded (delta `deprecated-dropped`) |
| Responses | `prompt_cache_retention` | drop+count | "Use `prompt_cache_options.ttl` instead", but retention is a maximum and `ttl` a minimum, so not equivalent; Copilot does not need it | forwarded (delta `deprecated-dropped`) |
| Responses | `prompt` (saved prompts, shut down 2026-11-30) | 400 | semantic: it carries the instructions | forwarded (delta `deprecated-dropped`) |
| Messages | top-level `output_format` (structured-outputs beta) | upgrade | `output_config.format`, merged into an existing `output_config`; an existing `output_config.format` wins | forwarded |
| Messages (target on `2026-10-21` only) | `temperature`, `top_p`, `top_k` | drop+count | removed in that version, no equivalent | forwarded |
| Messages (target on `2026-10-21` only) | non-empty `citations` on `user` text blocks, direct or inside `search_result` | drop+count | rejected in that version, no equivalent | forwarded |

Each entry has a CodecTests fixture in the goal that owns the wire (Chat 0005, Messages 0006,
Responses 0008), which also confirms it against the current OpenAI or Anthropic reference with a
dated citation. Changing an entry is a design change.

## 5. Passthrough tiers (exact conditions)

`PassthroughDecision` is a pure function of (client protocol, wire candidates, `RequestFacts`,
`ModelProfile`). It is computed once per request and returned to the caller, which makes it
directly testable. Goal 0016 also records it in the request activity as
`path = forward-raw | passthrough-patched | translated`.

**Patch operation vocabulary.** The list is closed: adding an op, a producer, a predicate or a
transform is a design change.

| Op | Meaning |
|---|---|
| `SetAtPath(path, value)` | insert or replace a value (constant or computed from `RequestFacts`) |
| `RemoveAtPath(path, when?)` | remove a property / element; `when` is optional: `null` (only when the value is `null`) or a predicate id from the table below |
| `RenameKey(path, newName)` | move a value to a sibling key, keeping the value |
| `ProjectObject(path, allowedKeys)` | keep only listed keys of the object(s) at `path` (wildcard array segments allowed) |
| `RemoveArrayElementsWhere(path, predicateId)` | remove elements whose index the facts scan marked |
| `ReplaceSubtree(path, producerId)` | replace a subtree with bytes produced from the buffered original subtree and any other subtree span the facts scan recorded (the request buffer is contiguous, so this stays one forward pass) |
| `RewriteString(path, transformId)` | rewrite a string value |
| `ClampNumber(path, min?, max?)` | clamp a numeric value |
| `HeaderSet(name, value)` / `HeaderRemove(name)` | upstream request headers |

Named producers (`ReplaceSubtree`):

| Producer | Behavior |
|---|---|
| `chat_message_content_normalize` | empty text parts are removed first; an all-text array with exactly one surviving part becomes that string, more than one stays `{type,text}`, a mixed array is projected; `""`/`[]` -> `null` only on an assistant message that keeps non-empty `tool_calls` (all other emptied messages are removed by op 9) |
| `chat_stop_to_array` | string -> `[string]` |
| `chat_tool_choice_normalize` | `required`/`none`/`auto` kept, other strings -> `auto`; an object keeps only `function.name` |
| `chat_tool_normalize` | `{type:"function", function:{name, description, parameters}}`; drops `strict` and extras |
| `messages_thinking_to_adaptive` | enabled -> adaptive thinking |
| `messages_search_result_flatten` | mixed `search_result` tool_result -> one text block |
| `chat_legacy_functions_to_tools` | `functions[*]` `{name, description, parameters}` -> `tools[*]` `{type:"function", function:{...}}` |
| `chat_legacy_function_call_to_tool_choice` | `"none"`/`"auto"` kept; `{name}` -> `{type:"function", function:{name}}` |
| `chat_legacy_function_message` | an assistant message with `function_call` -> `tool_calls:[{id, type:"function", function}]`; a `role:"function"` message -> `role:"tool"` with `tool_call_id`. Ids come from the facts scan (`call_fn_<turn>`, `<turn>` is the zero-based index of the assistant message in the client's `messages` array before removals; function messages pair with the nearest preceding unpaired assistant `function_call`, LIFO). Synthesized ids are not de-duplicated against client ids. |
| `messages_output_format_to_output_config` | writes `output_config` with `format` from the recorded `output_format` span, merged with an existing `output_config`'s other keys (an existing `format` wins) |
| `responses_tool_normalize` | recursive removal of the 13 Copilot-rejected JSON Schema annotations (`$schema`, `$id`, `id`, `title`, `format`, `default`, `example`, `examples`, `deprecated`, `readOnly`, `writeOnly`, `contentEncoding`, `contentMediaType`) from `parameters`; `strict: null` omitted, `true`/`false` kept; optional `apply_patch` custom -> function shim (`useFunctionApplyPatch`) |

Named predicates (`RemoveArrayElementsWhere`, or `RemoveAtPath ... when <predicate>`):

| Predicate | Matches |
|---|---|
| `messages_placeholder_thinking` | thinking blocks that are only placeholders or encoded Responses state |
| `responses_unresolvable_item` | `item_reference` items and orphan `function_call_output` items |
| `subagent_marker_emptied` | elements whose text is empty after marker stripping, plus originally-empty Chat content (`""`, `[]`, all-`""` text parts) and `user` messages with `content: null`: Chat messages (unless they carry non-empty `tool_calls`), Chat content parts, Messages messages and content blocks, `system` blocks, Responses `input` items and their content parts |
| `responses_before_latest_compaction` | `input` items before the latest compaction item (`responsesApiAutoCompactInput`) |
| `messages_user_text_citations` | (`RemoveAtPath when`) non-empty `citations` on a `text` block in a `user` message, directly or inside a `search_result` block |
| `current_spelling_present` | (`RemoveAtPath when`) a deprecated key whose current spelling is also present and non-null in the same object |
| `chat_empty_tool_calls` | (`RemoveAtPath when`) assistant `tool_calls` arrays of length 0 |
| `chat_delta_role_dropped` | (`RemoveAtPath when`) a stream `delta.role` that is `null`, `false`, `0`, `""` or `"developer"` (arrays, objects, `true` and other strings are truthy and kept) |
| `falsy` | (`RemoveAtPath when`) a JavaScript-falsy JSON value: `null`, `false`, `0` or `""`; arrays (including `[]`) and objects are truthy |

Named transforms (`RewriteString`): `subagent_marker_strip`.

**Ops on producer output.** An op whose path lies inside a `ReplaceSubtree` target (or a key that
`RenameKey` moved into place) is applied to the producer's buffered output, in list order. Examples:
Chat op 4 `chat_tool_normalize` on `tools[*]` written by `chat_legacy_functions_to_tools`; Messages
ops 2-3 on the `output_config` written by op 0. The subtree is already buffered, so the request is
still one forward pass.

**Stateful frame producer.** One member only: `ResponsesStreamIdentityPatch`. It keeps per-stream
`FrameFacts` (the first `response.id` seen, and an `output_index -> item.id` map) and applies
`SetAtPath response.id` / `item_id` / `item.id` to later frames from that state, as ghc-proxy's
`routes/responses/strategy.ts` does. Adding a second stateful producer is a design change.

Paths address object keys and array indices (`messages[3].copilot_cache_control`,
`tools[*].parameters`). All predicates, indices and computed values come from the
`RequestFactsScanner` pass that runs before the rewrite. The scanner also evaluates marker
stripping (so `subagent_marker_emptied` is known up front) and computes positional indices, such as
the cache checkpoints of `CopilotChatWire` op 7 and the latest compaction item, over the
post-removal sequence. `JsonStreamRewriter` therefore stays a
single forward `Utf8JsonReader` -> `Utf8JsonWriter` pass: it copies untouched subtrees as raw spans
and buffers only subtrees targeted by `ReplaceSubtree` or `RemoveArrayElementsWhere`. Frame patches
use the same ops on one SSE `data` JSON document at a time.

**Frame observers** are read-only and are not patch ops. A wire may register observers that see each
parsed frame (sharing the single parse with its frame patches) and the end of the stream.
`CopilotResponsesWire` registers `ResponsesTerminalObserver`:

- a terminal `response.failed`, or a terminal response carrying `status: "failed"` or `error`,
  records `Upstream HTTP 200 (response_failed)`;
- end of stream with no terminal event and no client abort records
  `Upstream HTTP 200 (response_stream_eof)`.

The non-stream JSON body gets the same check. These records feed `RequestActivity` from Goal 0016;
before that, they surface through the decision/outcome object returned to the caller.

**Tiers**

1. **forward-raw**: request bytes and response bytes/SSE frames copied without parsing. Allowed
   only when the wire's patch list for this request is empty. **No ghc-proxy generative route
   qualifies at parity** (chat always shapes, Messages and Responses usually do); it exists for
   embeddings/models-style slices and as the Goal 0001 pre-parity forwarding path, which is labeled
   as such and never benchmarked against ghc-proxy.
2. **passthrough-patched**: client protocol == upstream wire, the selector chose that wire without
   a fidelity rejection, and every required change is in the vocabulary above. Request bytes go
   through `JsonStreamRewriter`; response frames go through frame patches (raw copy when no frame
   patch applies to that event).
3. **translated**: any cross-wire request, and any same-wire request needing state or reordering
   the vocabulary cannot express (for example the Responses emulator).

**Retries vs overload fallback.** These are two different layers.

- **Same-model transport retries** live in `UpstreamDispatcher`. Retries for 429/529 cooldowns,
  approved connection failures and 401 refresh-and-retry replay the *already encoded* upstream bytes
  for the same model and wire. The dispatcher never re-encodes.
- **Overload model fallback** lives in `GenerativePipelineRunner`, above wire selection, as in
  ghc-proxy's `runPipeline`. On a terminal model-scoped 529 (or a pre-existing cooldown for the
  source model) it takes the pristine `ConversationRequest` or pristine request bytes, which stay
  valid because the runner disposes the lease only at the end of the exchange (section 3). It then
  re-runs model resolution,
  wire selection, the passthrough decision and encoding/patching for the configured fallback model.
  The fallback may therefore land on a different wire and tier. It gets one dispatch and no new
  retry allowance.

**Per-wire patch lists.** Parity, audited from ghc-proxy source. Ops apply in the order listed.

`CopilotChatWire`. This list reproduces `OpenAIChatAdapter.toConversation` + `buildCapiExecutionPlan`
+ `copilotHeaders`.

Request ops:

0. Legacy upgrade (section 4, decision 15), first so later ops see current names only:
   "Present" means present and non-null; the current spelling wins and the losing legacy field is
   removed and counted as `deprecated_field_upgraded:<field>`.
   - `RemoveAtPath max_tokens when current_spelling_present`, else
     `RenameKey max_tokens -> max_completion_tokens`;
   - the same pair for `functions -> tools` and `function_call -> tool_choice`, each followed by
     `ReplaceSubtree` with `chat_legacy_functions_to_tools` /
     `chat_legacy_function_call_to_tool_choice`;
   - `ReplaceSubtree chat_legacy_function_message` on each message the scan marked;
   - `RemoveAtPath prompt_cache_retention` (`drop+count`).
   Validation accepts `role: "function"` (`name` length >= 1, the shared content rule) and an
   assistant `function_call` `{name >= 1, arguments: string}`; a `function` message with no
   preceding unpaired assistant `function_call` is `400 invalid_request_error`, `param:
   "openai.chat"`, custom message `function messages require a preceding assistant function_call`,
   path `["messages", i]` (decision 7). A non-null assistant `tool_calls` wins over `function_call`
   even when it is `[]`.
1. `ProjectObject` at the top level to the CAPI key set: `model`, `messages`,
   `max_completion_tokens`, `stop`, `stream`, `temperature`, `top_p`, `user`, `tools`,
   `tool_choice`, `n`, `frequency_penalty`, `presence_penalty`, `logit_bias`, `logprobs`,
   `response_format`, `seed`, `reasoning_effort`, `thinking_budget`, `stream_options`. Then
   `RemoveAtPath <key>` (only when `null`) for every key except `model`, `messages`, `temperature`
   and `top_p`, which keep an explicit `null` (ghc-proxy `buildCompletionOptions` `!= null` filters).
   `stop: []` and `tools: []` are kept as sent; `stream: null` is removed.
2. Per message: `ProjectObject` to `role`, `content`, `tool_calls`, `tool_call_id`;
   `tool_call_id` is kept only on `tool` messages and `tool_calls` only on `assistant` messages
   (elsewhere dropped and counted as `lossy_field_ignored:messages[*].tool_call_id` /
   `messages[*].tool_calls`); `RemoveAtPath tool_calls when chat_empty_tool_calls`;
   `chat_message_content_normalize`.
   Per content part: `ProjectObject messages[*].content[*]` to `type`, `text`, `image_url`, and
   `messages[*].content[*].image_url` to `url`, `detail` (ghc-proxy `asContentPart`).
3. Per assistant `tool_calls[*]`: `ProjectObject` to `id`, `type`, `function.{name, arguments}`.
4. `chat_stop_to_array`, `chat_tool_normalize` on `tools[*]`, `chat_tool_choice_normalize`, and
   `ProjectObject response_format` to `type` (extra keys dropped and counted).
5. Thinking profile:
   - `thinking_budget` maps to `SetAtPath reasoning_effort`: an explicit `reasoning_effort` wins,
     otherwise <= 8000 -> `low`, <= 24000 -> `medium`, else `high`.
   - Profile is `claude` when the resolved model id starts with `claude`, else `base`; the Claude
     profile keeps `thinking_budget`, other profiles get `RemoveAtPath thinking_budget`. Without
     a `thinking_budget`, a client `reasoning_effort` passes unchanged.
6. `SetAtPath stream_options = {include_usage: true}` only when `stream == true`; otherwise
   `RemoveAtPath stream_options`. A non-null client `stream_options` that is replaced or removed is
   counted as `lossy_field_ignored:stream_options`; the client's value never survives.
7. `SetAtPath copilot_cache_control = {type: "ephemeral"}` on the first system/developer message,
   the last tool (when `tools` is non-empty after upgrade), and the last non-user message.
   Positions are computed over the post-removal, post-upgrade sequence; when one message satisfies
   two reasons the key is still written once.
8. `SetAtPath max_completion_tokens` from the catalog's `max_output_tokens` when absent. ghc-proxy
   sends this default as `max_tokens`; ghcp always uses the current name (delta, tag
   `bytes: upstream`). `0` is a value, not a gap; the effect is
   `chat.max_completion_tokens_defaulted`.
9. `RewriteString subagent_marker_strip` on every message string content and `content[*].text`
   part (only the first marker per text; the first marker in document order supplies the context),
   `ReplaceSubtree messages[*].content` with `chat_message_content_normalize` again (a single
   surviving text part collapses, and an emptied assistant with `tool_calls` becomes `null`), then
   `RemoveArrayElementsWhere subagent_marker_emptied` on `messages[*].content` and `messages`
   (empty text parts, messages emptied per op 2, and `user` messages with `content: null`).
   All removals, positional indices, initiator/vision inputs are computed over the post-removal,
   post-upgrade sequence.

Headers (shared `InitiatorResolution`, used by all three wires):

- Interaction type, in precedence order:
  1. a subagent marker found in the payload yields `conversation-subagent` when the
     `X-Interaction-Type` header is absent, `""`, or `conversation-user`;
  2. otherwise the header value;
  3. otherwise, per wire: on every Chat-wire request (passthrough and every translated encode into
     Chat) `conversation-agent` when the inferred initiator is `agent`, else `conversation-user`,
     and `X-Interaction-Id` is the client's header or a new UUID (ghc-proxy
     `buildCapiRequestContext`); on Messages and Responses, none (they pass the raw context).
  The marker also supplies `X-Agent-Task-Id` (marker `agent_id`, else `session_id`) and
  `X-Client-Session-Id` (`x-session-id` header, else marker `session_id`) when those headers are
  absent (ghc-proxy `withSubagentMarker`). Every header fallback follows JavaScript `??`: a
  header sent with an empty value suppresses its fallback and is then not sent. A marker value
  that is present but falsy (`0`, `false`, `""`) is chosen by `??`, so there is no fallback to
  `session_id`, and the header is not sent. Non-string marker values are stringified with
  JavaScript `String(v)`.
- `X-Initiator`: `conversation-agent`, `conversation-subagent`, `conversation-background` ->
  `agent`; `conversation-user` -> `user`; with no interaction type, the wire's turn inference (Chat:
  `agent` if any post-removal message has role `assistant` or `tool`; upgraded `function` messages
  count as `tool`; else `user`). An explicit client `X-Interaction-Type: ""` suppresses the
  defaulted header and keeps turn inference.
- Sent headers: `X-Initiator`, `X-Interaction-Type` (when non-empty), `X-Agent-Task-Id`,
  `X-Parent-Agent-Id`, `X-Client-Session-Id`, `X-Interaction-Id`, `X-Client-Machine-Id` (each when
  non-empty), plus `copilot-vision-request: true` when any post-removal message has an `image_url`
  part.
- The header profile.

Response handling. The request's post-patch `stream == true` selects SSE handling; the upstream
content type does not. `stream: false` + an SSE body fails JSON parsing with `500` (`type: "error"`);
`stream: true` + a JSON body yields `200 text/event-stream` with an empty body and no `[DONE]`.

- Non-stream: `ProjectObject` to `id`, `object`, `created`, `model`, `system_fingerprint`, `usage`,
  `choices[*].{index, finish_reason, logprobs, message}`, `message.{role, content, tool_calls}`,
  then `RemoveAtPath message.tool_calls when falsy` (`null`, `false`, `0`, `""` are dropped; `[]`
  is kept). `message.role` is never dropped (even `developer`); `reasoning_text` is dropped. A 2xx
  body that is not JSON, whose `choices` is absent or not an array of objects, or whose choice has
  no `message`/`message: null` gives `500 {"error":{"message":<reason>,"type":"error"}}`; a body
  without `choices` is a delta (`chat-response-no-choices`) because ghc-proxy answers `200` empty.
  Client `Content-Type: application/json`.
- Stream: each SSE event with non-empty `data` is handled once. `data: [DONE]` passes through.
  Several `data:` lines in one event are joined with `\n`, parsed as one JSON value, and re-emitted
  as one `data:` line (such an event is never byte-identical). Other data gets `ProjectObject` to
  the chunk allowlist (`id`, `object`, `created`, `model`, `system_fingerprint`, `usage`,
  `choices[*].{index, finish_reason, logprobs, delta}`, `delta.{role, content, reasoning_text,
  tool_calls}`) and `RemoveAtPath delta.role when chat_delta_role_dropped`. Output framing follows
  Elysia `sse()`: `id: <id>\n` when present, `event: <event>\n` when present, `data: <json>\n\n`;
  comments and `retry:` lines are not forwarded, empty-`data` events are skipped; client headers
  are `Content-Type: text/event-stream` and `Cache-Control: no-cache`. An event whose `data` is
  not JSON, is not an object, has no `choices` array, or has a non-object choice or a missing/null
  `delta` ends the client stream silently there (no further bytes, no `[DONE]`) and records
  `stream_frame_unprojectable`; a non-null primitive `delta` projects to `{}` and continues.
  A no-op projection is byte-identical and keeps upstream key order.
  Chat's frame projector validates and applies these projection rules on the same forward reader
  pass, copying preserved JSON as raw spans and writing the re-framed event to the response pipe.
  Response-side projection drops are not counted as `lossy_field_ignored`.

`CopilotMessagesWire`. This list reproduces the native strategy, `sanitize.ts`, `native-messages.ts`
and `createMessages`.

Request ops:

0. Legacy upgrade (decision 15), first: `ReplaceSubtree messages_output_format_to_output_config`
   (on `output_config` when present, else on `output_format` after
   `RenameKey output_format -> output_config`), then `RemoveAtPath output_format` if it remains.
   On a `2026-10-21` target only, `RemoveAtPath temperature|top_p|top_k` (`drop+count`). Because
   the facts scan already reported the format as `output_config.format`, section 4 gates and op 3
   apply to it (a legacy `name` is stripped; `MODELS_REJECTING_OUTPUT_CONFIG` models are not
   native). `max_tokens` is the current Messages name and is kept.
1. `RemoveArrayElementsWhere messages_placeholder_thinking`.
2. When the model advertises adaptive thinking: `messages_thinking_to_adaptive`, plus a computed
   `SetAtPath output_config.effort` from `budget_tokens` (>= 24000 high, >= 8000 medium, else low)
   unless the caller set one.
3. `output_config`:
   - removed entirely for the `MODELS_REJECTING_OUTPUT_CONFIG` quirk set;
   - otherwise a null/no-op effort is removed and an unsupported effort is replaced by the
     highest advertised;
   - `RemoveAtPath output_config.format.name`.
4. `RemoveAtPath top_p` when `temperature` is also present.
5. `ClampNumber max_tokens <= limits.max_output_tokens`.
6. `RemoveAtPath citations`; `messages_search_result_flatten` on mixed tool results.
7. `ProjectObject cache_control -> {type}` at exactly `system[*]`, `messages[*]`,
   `messages[*].content[*]` and `tools[*]`. Blocks nested in `tool_result.content` keep their
   `cache_control` unchanged (ghc-proxy `sanitizeCacheControl`).
8. `RewriteString subagent_marker_strip`, then `RemoveArrayElementsWhere subagent_marker_emptied`
   on `system`, `messages[*].content` and `messages`, and `RemoveAtPath system` if that empties it.

Headers:

- `X-Initiator: agent`, always (ghc-proxy hardcodes it for `/v1/messages`). The marker still
  supplies `X-Interaction-Type`, `X-Agent-Task-Id` and `X-Client-Session-Id` as above.
- `HeaderRemove`/`HeaderSet anthropic-beta` with unsupported betas stripped.
- `anthropic-version` per the version table in section 4 (client value never forwarded).
- The header profile.

Frame ops: none (events forwarded raw).

`CopilotResponsesWire`.

Request ops, unconditional (Goal 0008):

0. Legacy upgrade (decision 15), first: `RemoveAtPath reasoning.generate_summary when
   current_spelling_present`, else `RenameKey reasoning.generate_summary -> summary`;
   `RemoveAtPath prompt_cache_retention` (`drop+count`); `prompt` is rejected 400 before dispatch.
1. `responses_tool_normalize` on `tools[*]`.
2. `SetAtPath store = false`.
3. `RemoveArrayElementsWhere responses_unresolvable_item` on `input`.
4. A remote image URL in `input` is rejected with 400 before dispatch.
5. Phase strip: `RemoveAtPath phase` on input messages.
6. Default parameter filter: `temperature`/`top_p` removed for reasoning models (no model
   exemptions: the `*-codex` `top_p` exemption is a deleted GPT-5 shim).
7. `ClampNumber max_output_tokens >= 16`.
8. `RemoveAtPath stream` when it is `null` (M365 rejects null).
9. Reasoning-effort clamp to the advertised set.
10. `RewriteString subagent_marker_strip` on `instructions` and `input` text, then
    `RemoveArrayElementsWhere subagent_marker_emptied` on `input` items and their content (also on
    `/responses/input_tokens`).

Request ops, configurable (Goal 0011): compaction slicing
(`RemoveArrayElementsWhere responses_before_latest_compaction`, enabled by
`responsesApiAutoCompactInput`), context management injection, configured parameter filters. They
run in ghc-proxy's order: compaction -> phase -> context management -> parameter filters -> output
floor.

Headers:

- `X-Initiator` through `InitiatorResolution` (marker > header > inference). Responses turn
  inference: the last `input` item has no role, or role `assistant` -> `agent`, else `user`
  (ghc-proxy `hasAgentInitiator`).
- `copilot-vision-request: true` when `input` contains an image.
- The header profile.

Frame ops: `ResponsesStreamIdentityPatch` (the stateful frame producer above).

Frame observers: `ResponsesTerminalObserver`.

The translated path runs the same request ops on the encoder's output. An encoder may apply an op
inline when a test proves byte-equal output. Patch lists are unit-tested per op and per wire with
fixtures derived from ghc-proxy source and tests, and re-verified by `bench equivalence` (Goal
0022). Equivalence normalizes only the documented deltas.

## 6. Stream pipeline

```text
upstream HttpResponseMessage.Content stream
  -> PipeReader -> SseFrameReader (shared; CRLF/LF, multi-line data, comments, retry, EOF completion)
  -> [forward-raw] frame bytes -> HttpResponse.BodyWriter (flush per read batch, not per frame)
  -> [passthrough-patched] frame patches on matching events, raw copy otherwise
  -> [translated] <Wire>SseDecoder (Utf8JsonReader, per-wire state: index map, tool-arg lanes, guard)
       -> ConversationStreamEvent (borrowed)
       -> <Protocol>StreamEncoder (Utf8JsonWriter on BodyWriter; per-protocol state machine)
```

Client cancellation cancels the upstream request through one linked `CancellationToken`. A decode
failure after headers are committed becomes `StreamFailed`, and the client encoder emits its
protocol's error event (Anthropic `event: error`, OpenAI `error` chunk / `response.failed`). Client
aborts never synthesize errors. Usage-only trailing chunks (Chat `include_usage`) are held until the
terminal event, as in ghc-proxy.

## 7. Test contract for adapters and patches

- Fixtures: `tests/Ghcp.CodecTests/Fixtures/<Slice>/<case>.{in,out}.json|sse`. An `out` file that
  is an upstream request names its wire: `<case>.out.<wire>.json` (`chat`, `responses`,
  `messages`), which `deprecated-field-guard` relies on.
- Oracle fixtures (Goal 0005): request cases live under `Fixtures/CopilotChatWire/<case>.in.json`,
  `<case>.oracle.json`, `<case>.out.chat.json`, `<case>.meta.json`; response cases under
  `Fixtures/CopilotChatWire/response/<case>.upstream.{json,sse}`, `.oracle.{json,sse}`,
  `.client.{json,sse}`, `.meta.json`; validation cases under
  `Fixtures/OpenAiChatProtocol/invalid/<case>.in.json`, `.oracle.json`, `.error.json`,
  `.meta.json`. `meta` records inbound headers, the catalog entry, expected upstream headers (with
  per-request ids normalized), expected effects, source lines and
  `deltas: [{id, patch}]`. `patch` is an RFC 6902 patch from the oracle output to the expected file
  (`out.chat.json`, `client.*`, or `error.json`), and the integrity test applies the patches in
  order, requires canonical equality (sorted keys, canonical numbers), and allows only the delta
  ids named in parity-matrix.md. An SSE file is compared as a list of events `{id?, event?, data}`
  with `data` parsed. Validation details are compared as an ordered list of `(path, code)` plus
  the verbatim message for `custom` entries; non-custom zod message text is not asserted. The same
  integrity rule covers `bench/scenarios/s1/upstream.chat.{json,oracle.json,meta.json}`.
  `deprecated-field-guard` never scans `*.oracle.*` files (the oracle writes `max_tokens`).
- Round-trip property: for each protocol P, `encode_P(decode_P(x))` is JSON-equivalent to `x`
  for the "exact" fixture set.
- Cross-protocol tests are generated, not hand-written per pair: the same canonical scenarios
  (text, tools, images, reasoning, structured output, errors, streaming with tool-arg fragments)
  run through each decoder -> encoder pair; adding a protocol adds one fixture column.
- Patch-list parity fixtures: input request -> expected upstream body, derived from ghc-proxy
  source and tests (each fixture cites them). Goal 0022's `bench equivalence` re-verifies them
  against a live, unmodified ghc-proxy through mock capture.
- All codec, rewriter and SSE suites live in `Ghcp.CodecTests` and run both JIT and as a
  NativeAOT-published binary (`test --aot`).
