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
| Credentials | device flow (`auth.ts`, `accounts/device-auth.ts`), `--github-token`, `GH_TOKEN` via `entrypoint.sh`, legacy config migration in `credentials.ts`, M365 via `msc-auth.ts`; refresh in `copilot-token.ts` + `copilot-client.ts` + `m365-credential.ts` | origins handled at their call sites |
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
| Config | sources: CLI, env (incl. legacy names), `config.json` (3) -> `IConfiguration` | one bound `GhcpOptions` tree (source-gen binder + validator) | per-option merges | **3 + 1** |
| Dashboard | N projections defined once in C# (STJ contracts) -> generated TS client | M views consume the generated client and one poller | per-view fetch code | **N + M** |
| Platform | concerns: app data dir, credential protection, owner-only files, process/browser launch (4) | implementations: Windows, Linux, macOS (3) | OS checks at call sites | **4 interfaces x 3 OS**, selected once |

M365 is a route target, not a wire: it serves the Messages and Responses wires with its own base
URL, credential source, header profile and gates. Targets and wires are orthogonal (`RouteTarget`
x `UpstreamWire`), so M365 adds zero translators.

Embeddings, images, models, token and usage have one client protocol and one upstream wire with the
same shapes. They are explicit passthrough slices (model admission + body normalization) and do not
use the IR.

## 3. IR outline (`Kernel/Conversation`)

All IR types are sealed records or readonly structs, built by inbound decoders with
`Utf8JsonReader` and consumed by outbound encoders writing with `Utf8JsonWriter`.

**`JsonText`**: a `ReadOnlyMemory<byte>` slice of the pooled request buffer holding the **complete
quoted JSON string token**, from the reader's `TokenStartIndex` through the closing quote, with
escapes as received. It is written back with `WriteRawValue(span, skipInputValidation: true)` in
value position; property-value positions use `WritePropertyName` and then the same raw write.
Nothing is decoded and re-encoded. `JsonText.Decode()` produces a `string` only where needed (token
counting, marker stripping). Fixture `json-text-escapes` covers `\uXXXX`, surrogate pairs, `\"`,
`\\`, control escapes and raw non-ASCII.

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

**ProxyError**: `Kind` (InvalidRequest, Authentication, Permission, NotFound, MisdirectedHost,
RateLimited, Overloaded, Timeout, UpstreamError, TranslationFailure, Internal), `HttpStatus`,
`Message`, `Param?`, `Code?`, `RetryAfter?`, `UpstreamBody?` (sanitized, never logged raw).
Dialect `type` mapping: InvalidRequest -> `invalid_request_error`, NotFound -> `not_found_error`,
RateLimited -> `rate_limit_error`, Overloaded -> `overloaded_error`, Timeout -> `timeout_error`,
TranslationFailure -> `translation_error` (+ `code` = kind), UpstreamError -> normalized upstream
type, Internal -> `error`. OpenAI dialect `{error:{message,type,param,code}}`; Anthropic dialect
`{type:"error",error:{type,message}}`; stream errors as each protocol's error event. Status codes
follow the binding table in parity-matrix.md.

## 4. Wire selection and fidelity

`CopilotFidelityTable` declares, per IR feature x upstream wire, `Exact`, `Lossy(code)` or
`Unsupported(code)`. Inbound decoders report which IR features a request uses (`RequestFacts`).

1. **Legacy default wire.** If the model is unknown to the catalog, or its `supported_endpoints`
   is absent, the candidate list is exactly the client protocol's ghc-proxy default: Chat for Chat
   and Messages clients, Responses for Responses clients (whose handler then applies the 400
   unknown-model rule). No fidelity rejection happens on this branch beyond what ghc-proxy rejects.
2. Otherwise candidates come from the model's advertised endpoints, ordered by the client
   protocol's preference: same protocol first, then Responses, then Chat (ghc-proxy's native >
   responses > chat order for Messages). Image-only models are rejected with 400 first.
3. A candidate is eligible only if no used feature is `Unsupported` on it (e.g. a JSON-schema
   `OutputFormat` with `strict`/`description` is `Unsupported` on native Messages and Chat, `Exact`
   on Responses). The first eligible candidate wins. If none is eligible, the request fails `400
   invalid_request_error` naming the first unsupported feature and its JSON path, before any
   upstream call.
4. `Lossy` mappings must be listed in the table with a code (e.g.
   `lossy_tool_result_error_flag_dropped`, `lossy_search_result_flattened`); each occurrence
   increments an effect counter in `RequestActivity`.
5. Fidelity entries that assert Copilot behavior cite a dated probe or upstream error text in a
   code comment (ghc-proxy's "upstream probe" rule).
6. **Fields unknown to the IR.** Preserved on same-protocol passthrough unless the wire's patch
   list removes them (Chat drops them, matching ghc-proxy's field allowlist). On a translated path
   they are dropped as `Lossy(lossy_field_ignored:<path>)` and counted, matching ghc-proxy's
   `.loose()` ingest followed by known-field mapping. Only fields on the curated
   `SemanticFieldList` are `Unsupported` (400): the ones ghc-proxy rejects explicitly
   (`service_tier`, `stop_sequences` on the Responses path, Anthropic built-in/toolset tools,
   inline `tool_addition` definitions, unsupported structured output). Goal 0007 seeds and tests
   both lists against a corpus of real Claude Code, Codex, Cursor and `ghc-search` requests
   (`metadata`, `context_management`, `container`, `mcp_servers`, `parallel_tool_calls`,
   `prompt_cache_key`, ...), each entry with a reason.

## 5. Passthrough tiers (exact conditions)

`PassthroughDecision` is computed once per request and recorded in the request activity as
`path = forward-raw | passthrough-patched | translated`.

**Patch operation vocabulary** (closed list; adding an op is a design change):

| Op | Meaning |
|---|---|
| `SetAtPath(path, value)` | insert or replace a value (constant or computed from `RequestFacts`) |
| `RemoveAtPath(path)` | remove a property / element |
| `ProjectObject(path, allowedKeys)` | keep only listed keys of the object(s) at `path` (wildcard array segments allowed) |
| `RemoveArrayElementsWhere(path, predicateId)` | remove elements whose index the facts scan marked |
| `ReplaceSubtree(path, producerId)` | replace a subtree with bytes produced from the buffered original subtree |
| `RewriteString(path, transformId)` | rewrite a string value (e.g. subagent-marker stripping) |
| `ClampNumber(path, min?, max?)` | clamp a numeric value |
| `HeaderSet(name, value)` / `HeaderRemove(name)` | upstream request headers |

Paths address object keys and array indices (`messages[3].copilot_cache_control`,
`tools[*].input_schema`). All predicates, indices and computed values come from the
`RequestFactsScanner` pass that runs before the rewrite, so `JsonStreamRewriter` stays a single
forward `Utf8JsonReader` -> `Utf8JsonWriter` pass that copies untouched subtrees as raw spans and
buffers only subtrees targeted by `ReplaceSubtree`/`RemoveArrayElementsWhere`. Frame patches use the
same ops on one SSE `data` JSON document at a time.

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
   the vocabulary cannot express (Responses emulator; overload fallback onto a different wire).

**Per-wire patch lists** (parity, from ghc-proxy source):

| Wire | Request ops | Frame / response ops |
|---|---|---|
| `CopilotChatWire` | `ProjectObject` top level and per message to the CAPI field allowlist; `ReplaceSubtree(tool_choice)` normalization; `SetAtPath` `stream_options.include_usage=true` (profile); `SetAtPath` `copilot_cache_control` at first system/developer message, last tool, last non-user message (profile; indices from facts); `SetAtPath max_tokens` from catalog when absent; rename to `max_completion_tokens` for listed models; `RewriteString` subagent markers; `HeaderSet X-Initiator` (assistant/tool turn present -> `agent`) and the header profile | `ProjectObject` on every response/chunk to the allowlist in parity-matrix.md; `RemoveAtPath delta.role` when `developer` |
| `CopilotMessagesWire` | thinking-block filter (`RemoveArrayElementsWhere`), enabled->adaptive thinking (`ReplaceSubtree` + computed `SetAtPath output_config.effort`), output_config sanitize, exclusive `temperature`/`top_p` (`RemoveAtPath top_p`), `ClampNumber max_tokens`, `RemoveAtPath citations`, mixed `search_result` tool_result flatten (`ReplaceSubtree`), cache_control normalization (`ProjectObject`), marker stripping (`RewriteString` + `RemoveAtPath system` if emptied), `HeaderRemove`/`HeaderSet` for betas | none (events forwarded) |
| `CopilotResponsesWire` | `SetAtPath store=false`; `RemoveArrayElementsWhere input` (`item_reference`, orphan `function_call_output`); remote image URL -> 400 before dispatch; policies from Goal 0011 | `ResponsesStreamIdentityPatch` (`SetAtPath` stable `response.id`/`item_id`) |

The translated path runs the same request ops on the encoder's output (encoders may apply an op
inline when a test proves byte-equal output). Patch lists are unit-tested per op and per wire with
fixtures generated from ghc-proxy's own outputs (canonicalized JSON equality).

## 6. Stream pipeline

```text
upstream HttpResponseMessage.Content stream
  -> PipeReader -> SseFrameReader (shared; CRLF/LF, multi-line data, comments, retry)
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

- Fixtures: `tests/Ghcp.CodecTests/Fixtures/<Slice>/<case>.{in,out}.json|sse`.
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
