# Canonical IR, adapters, passthrough tiers and patch operations

## 1. Where ghc-proxy is pairwise today

| Axis | ghc-proxy today | Count |
|---|---|---|
| Request translation | Anthropic -> Chat (`anthropic-normalizer` -> `core/conversation` -> `core/capi/plan-builder`), Anthropic -> Responses (`anthropic-to-responses.ts`, direct typed mapping), Responses -> Chat (`responses-to-chat*.ts`) | 3 directed translators, each with its own validation/policy code |
| Response translation | Chat -> Anthropic (`openai-normalizer`, `openai-anthropic-mapper`), Responses -> Anthropic (`responses-to-anthropic.ts`), Chat -> Responses (`chat-to-responses*.ts`) | 3 more |
| Stream translation | `anthropic-stream-transducer.ts` (Chat SSE -> Anthropic), `responses-stream-translator.ts` (Responses SSE -> Anthropic), `chat-to-responses` stream bridge | 3 stateful transducers |
| Same-protocol shaping | Chat: full rebuild via `OpenAIChatAdapter` + CAPI plan on every request and chunk. Messages native: sanitizer functions on the parsed payload. Responses: input policies + stream-id shim. Each written against its own parsed object model | 3 separate shaping styles |
| Strategy selection | Three registries (`routes/{messages,responses,chat-completions}/strategy-registry.ts`), each with own fallback-eligibility file | 3 x registry + 3 x eligibility |
| Combinations served | messages->{messages,responses,chat}, responses->{responses,chat}, chat->{chat} = 6 of 9 | ghcp: messages->{messages,responses,chat}, responses->{responses,chat (bridge, `responsesChatCompletionsFallback`),messages}, chat->{chat,responses,messages} = 9 of 9; the three default-on cross-wire cells use `crossWireReach` (default true; false restores the pre-0010b behavior) |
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

The M365 target uses the same three inbound adapters and three outbound wire adapters as GitHub:
`UpstreamBearer.Profile` selects the `M365Headers` header profile in `UpstreamDispatcher`
(Bearer, `Content-Type: application/json`, versioned M365 host headers, fresh conversation/call
UUIDs, overlay only `anthropic-beta`; no Copilot identity headers), and the merged 0010b Responses
-> Messages cross-wire cell is reused unchanged for M365 (no new translator). Path gates normalize
one trailing slash and choose their error dialect through `ErrorDialect.ForPath` (Messages family
Anthropic; all other paths OpenAI); Responses creation paths are `/responses` and `/v1/responses`
only, while resource paths are refused before routing.

Goal 0019c adds the M365 dashboard API, account registry mutations and `config.json` `m365.*`
persistence on top of this target boundary; it adds no wire, translator or adapter.

The six adapter entry points the counts above rely on (`IInboundConversationAdapter` x 3 inbound,
`IOutboundConversationWire` x 3 outbound):

| Side | Type | Protocol / wire | Entry points |
|---|---|---|---|
| Inbound | `OpenAiChatAdapter` | OpenAI Chat | request decoder (`OpenAiChatRequestDecoder`), response encoder (`OpenAiChatResponseEncoder`), stream encoder (`OpenAiChatStreamEncoder`), error encoder |
| Inbound | `AnthropicMessagesAdapter` | Anthropic Messages | the same four, with the Anthropic SSE encoder (`messages-sse-multiline` framing) |
| Inbound | `OpenAiResponsesAdapter` | OpenAI Responses | validator, request decoder (`OpenAiResponsesRequestDecoder`, Chat/Messages target), response/stream/error encoders (`OpenAiResponsesResponseEncoder`, `OpenAiResponsesStreamEncoder`); 0010a bridge context |
| Outbound | `CopilotChatAdapter` | Copilot `/chat/completions` | request encoder, patch plan, JSON decoder, SSE decoder |
| Outbound | `CopilotMessagesAdapter` | Copilot `/v1/messages` | the same four: patch plan, `CopilotMessagesRequestEncoder`, `CopilotMessagesResponseDecoder`, `CopilotMessagesSseDecoder` |
| Outbound | `CopilotResponsesAdapter` | Copilot `/responses` | the same four, plus `BuildTranslated`/`Encode` for the translated Messages cell (section 5) |

Goal 0015 adds no adapter pair: `ResponsesResponseDecoration` lives in `OpenAiResponsesProtocol`,
and the emulator state layer sits around the existing Responses wire/cell entry points.

Embeddings, images, models, token and usage have one client protocol and one upstream wire with the
same shapes. They are explicit passthrough slices (model admission + body normalization) and do not
use the IR: `Embeddings` forwards JSON with only a string `input` wrapped to an array;
`ImagesGenerations` and `ImagesEdits` forward JSON or multipart (`ImagesEdits`, with the 64 MiB
multipart cap and original boundary/content-type transport) after model admission, and return raw
JSON or SSE frames without IR/adapters.

`IInboundConversationAdapter` and `IOutboundConversationWire` identify the implemented protocol
and wire entry points. The Roslyn `adapter-count` rule requires one implementation per protocol
or wire, including same-protocol paths that do not build an IR. 0009 completes 3 + 3 entry points
(inbound Chat, Messages, Responses; outbound Chat, Messages, Responses). 0010a lands the Responses
request decoder and client response/stream encoders plus the Chat wire strict bridge decode entry
`CopilotChatBridgeDecoder` (the 0007a `CopilotChatResponseDecoder`/`CopilotChatSseDecoder` stay
unchanged). 0010b lands the Chat client decoder/response encoders and the
Messages wire request encoder/response decoders (the count stays 3 + 3).

The Decisions family uses the separate decision IR in `Kernel/Decisions/`: 2 + 2 adapters
(`DecisionsInboundAdapter`, `SystemOneInboundAdapter`; `CopilotDecisionsAdapter`,
`CopilotSystemOneAdapter`) exchange `DecisionQuestionSet`/typed questions, answers and usage.
`/decisions` takes the native `/v1/decisions` wire when the resolved model advertises it and otherwise
translates to System One; `/systemone` is a strict keyed passthrough. Upstream shape failures are 502
`translation_error` with code `invalid_upstream_decisions_response` (translated/native decisions
responses) or `invalid_upstream_systemone_response` (direct System One responses); normalized upstream
errors keep status-derived types, safe question/state paths, bounded messages/details and `retry-after`
only.

## 3. IR outline (`Kernel/Conversation`)

All IR types are sealed records or readonly structs, built by inbound decoders with
`Utf8JsonReader` and consumed by outbound encoders writing with `Utf8JsonWriter`.

**Buffer ownership.** The request body is read into one contiguous buffer rented from
`ArrayPool<byte>` through a `RequestBufferLease` (`IDisposable`). The lease has exactly one owner,
`GenerativePipelineRunner`, on every tier (forward-raw, passthrough-patched and translated). It
rents the lease and disposes it once, at the end of the exchange: after the response has been
committed and after the overload-fallback hop, if any (section 5). `ConversationRequest`, its
`ConversationText` and `ConversationJson` slices, and the passthrough rewriter only *borrow* the
buffer; none of them disposes it. A generation comparison checks borrowed text and raw subtrees on
every access in every build, including NativeAOT. Access after release throws
`ObjectDisposedException`. SSE frame slices have callback lifetime instead.

**SSE frames are contiguous.** `SseFrameReader` linearizes each frame's `data` payload into a
reusable contiguous pooled scratch buffer. That step is needed anyway to concatenate multi-line
`data:` fields, and it also means a frame never straddles `PipeReader` segments. Decoders therefore
always see a single-segment `ReadOnlyMemory<byte>`, and stream-event `ConversationText` slices point into
that scratch buffer. They stay valid only for the callback (`ConversationStreamEvent` is borrowed).
At end of stream the decoder passes `isFinalBlock: true` once, so a stream that ends `data: tail\r\r`
dispatches its last event instead of holding the trailing CR back for a byte that never arrives; an
event still missing its blank line is discarded, as the SSE spec requires.

**`ConversationText`** has two modes:

- **Slice mode** holds the complete quoted JSON string token as received, from the reader's
  `TokenStartIndex` through the closing quote, in the request buffer or the frame scratch buffer.
  It is written with `WriteRawValue(span, skipInputValidation: true)`. That is safe because the
  bytes were already accepted by `Utf8JsonReader` as exactly one string token. Lone surrogate
  escapes such as `\uD800` pass through unchanged, exactly as
  ghc-proxy forwards them.
- **Owned mode** holds a `string` for values the proxy synthesizes or rewrites: concatenated
  blocks, flattened `search_result` text, marker-stripped text. It is written with
  `WriteStringValue`, so normal escaping applies. Where a value has to keep the JavaScript
  spelling instead (`WriteJsTo`), it goes through `JsJsonWriter.WriteString`.

**JS-spelling reuse.** `ConversationText.TryGetJsEscapedContent` returns a borrowed token's content
bytes when they already equal what the JavaScript escaper would write: raw bytes for everything that
needs no escape, plus the escapes `JsJsonString.WriteQuoted` spells (`\"`, `\\`, the named C0
escapes, lowercase `\u00xx` for the other controls, lowercase `\udXXX` for a lone surrogate). The
Responses encoder joins the translated `instructions` value from those bytes (one space between
non-empty blocks, `null` when the joined text is empty) instead of decoding every block to UTF-16 and
escaping it back; a token with any other escape spelling, invalid UTF-8, or an owned value falls back
to that transcode, which produces the identical token.

`ConversationText.Decode()` produces a `string` only where needed (token counting, marker detection).
Fixture `conversation-text-escapes` covers `\uXXXX`, surrogate pairs, lone surrogates, `\"`, `\\`, control
escapes, raw non-ASCII, and frames split across pipe segments.

| Outline | Goal 0007a type |
|---|---|
| Request, turn, part, response, stream event | `ConversationRequest`, `ConversationTurn`, `ConversationPart`, `ConversationResponse`, `ConversationStreamEvent` |
| JsonText, raw subtree | `ConversationText`, `ConversationJson` |
| Generation, reasoning, output format | `ConversationGeneration`, `ConversationReasoning`, `ConversationOutputFormat` |
| Tool declaration and choice | `ConversationToolDeclaration`, `ConversationToolChoice` |
| Streaming, metadata, client context, extensions | `ConversationStreaming`, `ConversationMetadata`, `ConversationClientContext`, `ConversationExtensions` |
| Stop reason, token usage | `ConversationStopReason`, `ConversationTokenUsage` |

Union members carry distinct suffixes: `TextPart`, `ImagePart`, `DocumentPart`, `SearchResultPart`,
`ToolCallPart`, `ToolResultPart`, `ReasoningPart`, `ToolAdditionPart`, `ToolRemovalPart`,
`ToolReferencePart`; `TextFormat`, `JsonObjectFormat`, `JsonSchemaFormat`; `FunctionTool`,
`BuiltinTool`; and stream `Event` members. Opaque carriers land with 0009 as one optional `Carrier`
on `ReasoningPart` — an Anthropic `thinking`/`redacted_thinking` and a Responses
`reasoning`/`compaction` item are one block kind on the client boundary — so there is no separate
`Compaction` part. Custom tools land with 0010a as aliased `FunctionTool`s plus the bridge context
tool map. Responses-only continuation (`previous_response_id`, `conversation`) is resolved by the
0015 emulator when it is enabled and the request is emulator-prepared; on translated cells without
it, and for `item_reference` everywhere, continuation stays a 400 rejection. The outline below
remains the target.

Goal 0010a adds, without changing any existing 0007a/0009 bytes when absent:
`ConversationPart.RefusalPart(ConversationText)` (bridge Chat decode refusal output);
`ConversationToolCallPart.Namespace` and `ArgumentsText` (Responses namespace and exact argument
text); `ConversationToolDeclaration.FunctionTool.StrictCarried` (true only when a Chat/Responses
inbound decoder carried the caller's strict flag verbatim); `ConversationRequest.ParallelToolCalls`;
`ConversationTurn.Phase` and `ConversationResponse.Phase` (Responses `commentary`/`final_answer`);
`ConversationRole.Developer`; and stream events `RefusalDelta`, `PhaseChanged` and `Created`.
`OpenAiResponsesRequestFacts` gains `JsonObjectFormat` for the translated overload exemption, and
`ProxyErrorBody.TypeFor` maps the Responses bridge's non-stream response translation failure to
`502 translation_error` with `code` and no `param` (every other client/wire keeps `502 error`).

Values rebuilt from parsed JSON (tool inputs, opaque tool results and decoded upstream tool
arguments) use `Kernel/JsJson` for JavaScript numbers, array-index keys first, and JavaScript
string escaping. Already-validated raw slices like function schemas need no parse to forward.

**ConversationRequest**

| Field | Type / notes |
|---|---|
| `RequestedModel` | string as sent; `ResolvedModel` set by `ModelResolver` |
| `ModelResolver` | exact catalog id, else dash/dot normalized, else `ClaudeFamilyTable` prefix -> family default (all generative scopes since 0011a, D5; Messages since 0006); `ModelResolutionResult.Reason` is `Exact`, `Normalized` or `Family`. Requests resolve through `ModelRoutingPolicy.ModelRoutingResolver`: `modelRewrites` glob first-match -> `/v1/messages` compact routing -> `ModelResolver`. `ModelResolutionResult.Steps` carries the ordered `Kernel/Wire` `ModelTraceStep(Tag, From, To)` entries (`CONFIG_REWRITE`, `AUTO_CORRECT`, `MODEL_RESOLVE`, `COMPACT`; 0011c appends `OVERLOAD_FALLBACK`); `PatchOutcome.ModelTrace` exposes the served attempt's trace and is the single trace producer (0016a projects `Steps` 1:1 when it lands) |
| `Instructions` | `ConversationPart[]` (system / developer; Responses `instructions`) with `CacheHint?` |
| `Turns` | `ConversationTurn[]`: `Role` (User, Assistant, Tool), `Parts` |
| `ConversationPart` (closed union) | `Text{JsonText, Citations?}`, `Image{url or base64 + media type, detail}`, `Document{SourceType, Title?, Text?, Url?, FileId?, Data?, MediaType?}`, `SearchResult{source,title,content}`, `ToolCall{CallId, Name, ArgumentsJson, Kind: Function/Custom/Builtin}`, `ToolResult{CallId, Parts, IsError}`, `Reasoning{SummaryText?, Carrier?}`, `Refusal{JsonText}`, `ToolAddition/ToolRemoval/ToolReference{Name}`; any part may carry `CacheHint` |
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
Incomplete(reason), Failed, Unmapped), `Usage: TokenUsage`, `Created`, `ServiceTier?`. `Unmapped`
omits the stop-reason key; a known absence writes JSON `null`.

**TokenUsage**: `InputTokens?`, `OutputTokens?`, `CacheReadInputTokens?`,
`CacheCreationInputTokens?`, `ReasoningTokens?`, `TotalTokens?`. Null means "unknown"; encoders
that must emit a number (Anthropic) write `0` and never estimate. `CacheReadInputTokensPresent`
distinguishes a wire-reported `null` from an absent cache-read field, so an encoder emits `null`
instead of omitting the key.

**ConversationStreamEvent** (readonly struct, borrowed: valid only during the callback; holders copy):
`ResponseStarted{Id, Model, Usage?}`, `PartStarted{Index, Kind, CallId?, Name?}`,
`TextDelta{Index, JsonText}`, `ReasoningDelta{Index, JsonText}`, `SignatureDelta{Index, Signature}`,
`ToolArgumentsDelta{Index, fragment}`, `CitationAdded{Index, raw}`, `PartCompleted{Index}`,
`UsageUpdated{TokenUsage}`, `ResponseCompleted{StopReason, TokenUsage}`, `StreamFailed{ProxyError}`,
`KeepAlive`. Builtin-tool items (`web_search_call`, `custom_tool_call`) travel as
`OpaqueItem{WireTag, raw}` and are encodable only to the protocol they came from.
The Responses wire's `ResponsesFunctionCallGuard` (structural whitespace run > 20 bytes, in-string
run > 256 bytes, as in ghc-proxy's `function-call-stream-guard.ts`) turns a runaway into
`StreamFailed`; `CopilotResponsesSseDecoder` runs it per tool-argument fragment, and a trip emits
exactly one `error` frame. The translated Chat wire preserves fragments as emitted by the reference.

**OpaqueCarrier**: `ConversationOpaqueCarrier{Signature, Kind (Reasoning, Compaction, Redacted),
EncryptedContent?, ItemId?}` (`ConversationOpaqueCarrierCodec`). It reproduces ghc-proxy's
`signature-codec` literally: reasoning encodes `<encrypted>@<id>` and decodes at the **last** `@`;
compaction encodes `cm1#<encrypted>@<id>` and decodes at the **first** `@`; a redacted block's
`data` is the whole payload and carries no id. A signature without a usable separator yields a
carrier with an empty id. The kind decides replay, not the id alone: a `Redacted` carrier always
replays, a `Reasoning` or `Compaction` carrier with an empty id never does.

### Messages ⇄ Responses through the IR

The translated cell is the Messages inbound adapter plus the `CopilotResponsesWire` outbound wire and
`CopilotResponsesSseDecoder` back:

- Requests: the encoder (`CopilotResponsesRequestEncoder`) emits gpt-style `input` items — `message`,
  `reasoning` (carrier summary), `function_call`, `function_call_output` — with `instructions` for the
  system prompt. `phase` is written by the encoder and filtered by `BuildTranslated` op 8, so the
  pre-plan body carries it and the dispatched body never does.
- Structured output: `output_config.format` becomes `text.format` (`{type:"json_schema",name,schema,
  description?,strict?}`, default name `anthropic_output`); the two optional keys are carried only when
  the client sent them.
- Results: `reasoning`/`compaction` items become carrier signatures (`<enc>@<id>`, `cm1#<enc>@<id>`),
  `function_call` becomes `tool_use`, `output_text` becomes `text`; `status` decides the stop reason
  (`completed` → `end_turn`/`tool_use`, `incomplete` → `max_tokens`).
- Usage: `input_tokens - input_tokens_details.cached_tokens`, `cache_read_input_tokens` iff the field is
  present, `cache_creation_input_tokens` only for a truthy `cache_write_tokens`; `message_start` is
  provisional (`output_tokens` 0, cache-read always present) and `reasoning_tokens` has no Anthropic
  field and stays behind.
- Streams: a function call's structural whitespace is bounded at 20 bytes, 256 bytes inside a string;
  a trip emits exactly one `error` frame and closes every open block.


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
| QueueFull | 503 | `overloaded_error`, no `Retry-After`; message names the bounded queue (`Upstream queue full`, `Approval queue full`, `Rate limit queue full`) | upstream queue, manual approval pending prompts, `--wait` rate-limit waiters (each capped at 1000) |
| LocalCapacity | 429 / 529 / 504 | `rate_limit_error` / `overloaded_error` / `timeout_error` | upstream queue and recovery budget |
| RateLimited | 429 | `rate_limit_error`, no `Retry-After`; `Rate limit exceeded` | local request guard |
| ApprovalRejected | 403 | `forbidden`; `Request rejected` | manual approval |
| Timeout | 504 | `timeout_error` | `toErrorResponse` |
| TranslationFailure | 400 on requests, 502 on responses | request: `translation_error`, `code` names the failure, no `param`; response: `error`, no `code` | `fromTranslationFailure` |
| UpstreamError | upstream status | upstream body passed through; when absent or unparseable: 429 -> `rate_limit_error`, 529 -> `overloaded_error`, else `upstream_error` (this covers upstream 401/403) | `upstreamErrorType` |
| Internal | 500 (incl. connection failure after retries and a missing Copilot token) | `error` | `claimedErrorStatus ?? 500` |

Each kind is encoded in the OpenAI dialect `{error:{message,type,param,code}}` or the Anthropic
dialect `{type:"error",error:{type,message}}`, and stream errors use each protocol's error event.
The dialect is chosen by path only through `ErrorDialect.ForPath(PathString | string)` — equal to
`isMessagesPath(normalizeRequestPathname(path))` (one trailing slash normalized;
`/v1/messages` and `/v1/messages/count_tokens` are Anthropic, every other path OpenAI) — and the
Anthropic encoder prepends top-level `"type":"error"` only when the body does not already carry a
top-level `type` key (so a typed upstream error is not double-wrapped). `upstreamErrorType` covers
401/403 explicitly (`upstream_error`). The status-code table in parity-matrix.md is binding.

Local capacity reports `The upstream account is temporarily rate limited.` or `The selected
upstream model is temporarily overloaded.`, with the remaining cooldown rounded up into
`Retry-After`. When the fallback fetch exhausts recovery, it reports `The upstream recovery budget
was exhausted.` (`504`).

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
  `claude-sonnet-4.6`), `RejectedUnrankedEfforts` (`grok-4.5` + `none`; implemented in 0008,
  probe 2026-08-04), and the image-only
  classification. Each entry carries its probe citation and date, as in ghc-proxy. The GPT-5-only
  quirks (the `gpt-5.4`/`gpt-5.4-*` token-field list and the `*-codex` `top_p` exemption) are
  deleted, not ported (design.md decision 16; parity-matrix.md "Deleted shims").

A static feature x wire table alone cannot express these gates, so wire-level facts and model-level
facts are kept separate, and the selector consults both.

1. `WireSelector` rejects image-only models first. A Chat client stays on patched Chat unless
   `crossWireReach` is on, the model is resolved and lacks `/chat/completions`: `/responses`
   selects translated `CopilotResponses` first, else `/v1/messages` selects translated
   `CopilotMessages`; unknown ids and chat-advertising models stay patched Chat. Messages prefers
   native when eligible, then Responses for exact and normalized catalog matches, then Chat
   (including unknown ids and models with no advertised endpoint).
2. When an exact or normalized model advertises `/responses` and is not eligible for native
   Messages, select the translated Responses cell, even if the model also advertises Chat or the
   request carries a format; that cell rejects `stop_sequences`, `service_tier` and a built-in
   toolset before dispatch and forwards `top_k`. Family ids select as if unmapped, so a Responses
   endpoint on the mapped default does not select that cell. The `messages-family-native`
   exception still prefers an eligible native default.
3. Native Messages structured-output eligibility is:
   - Bare `{type, schema}` is `Exact`.
   - `{type, schema, name}` is `Exact` after the `name` reduction patch (ghc-proxy
     `reduceOutputFormatForNativeMessages`).
   - A format carrying `description` or `strict` is `Unsupported`.
   - `format: null` is absent when gating the decision (the wire validator rejects it with
     `invalid_type`; the decision treats a direct `null` input as absent).
   - Native Messages is ineligible for any structured output when the model lacks
     `structured_outputs`, is in `MODELS_BLOCKING_NATIVE_STRUCTURED_OUTPUT`, or is in
     `MODELS_REJECTING_OUTPUT_CONFIG` (ghc-proxy `supportsOutputConfig`: op 3 of
     `CopilotMessagesWire` would remove the schema there, so the request moves to the next wire).
   - On Responses, structured output is `Exact` (landed in 0009); on Chat it is
     `Unsupported`, including legacy `output_format` after upgrade. Reject it with `400`,
     `param:"output_config.format"`, before dispatch.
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
   inline `tool_addition` definitions, unsupported structured output). The `IgnoredFieldList`
   covers Messages fields known to be lossy. The corpus has two halves: 0007a's synthetic
   Messages cases under `Fixtures/Corpus/messages/synthetic/`, and the recorded Claude Code
   corpus under `Fixtures/Corpus/messages/claude-code/`, captured at the CLI version pinned in
   `Fixtures/Corpus/capture/cli-pin.json` by `corpus-capture.yml` (redacted inside the sandbox,
   provenance in `corpus-manifest.json`, minimum 40 distinct recorded bodies checked by
   `corpus-guard`). Both halves are replayed by the same oracle test. Responses-client captures
   land with 0009 (Messages) and 0010a/0010b (the Responses -> Chat bridge and the cross-wire cells).
7. **Responses -> Chat bridge and cross-wire reach selection.** `WireSelector.Select` takes
   `WireSelectionOptions(bool ResponsesChatCompletionsFallback = false, bool DisableCrossWireReach = false)`
   (3-arg callers keep both defaults; `default(T)` is reach on). For a Chat client the ladder is:
   image-only 400; with reach on and a resolved model lacking `/chat/completions`, `/responses`
   -> translated `CopilotResponses`, else `/v1/messages` -> translated `CopilotMessages`;
   otherwise patched `CopilotChat`. For a Responses client: unresolved model -> 400; model
   advertising `/responses` -> passthrough-patched `CopilotResponses` first (native-first, the
   flag never changes it); otherwise with `ResponsesChatCompletionsFallback=true` and
   `/chat/completions` advertised -> translated `CopilotChat` bridge with intent
   `TranslatedResponsesBridge`; otherwise with reach on and `/v1/messages` advertised ->
   translated `CopilotMessages`; otherwise the existing 400 `The selected model does not support
   the responses endpoint.`. `crossWireReach=false` disables the two Chat cross-wire steps and
   the Responses -> Messages step (Chat stays patched Chat; Responses returns the 400). The
   bridge requires `store=false` (absent or `true` -> 400
   `unsupported_responses_state` on `store`, before dispatch); `input_tokens`, retrieve,
   `input_items` and delete are unchanged. Overload fallback eligibility is selection-based per
   client protocol (Goal 0011c): Chat targets are endpoint-agnostic (capability and
   structured-output checks only); Messages targets reject image-only, check capabilities and
   reject only a format that `WireSelector.Select(Messages, ...)` maps onto Chat; Responses
   targets call `WireSelector.Select(Responses, ..., options)` (a rejection becomes
   `unsupported-endpoint`) and require structured outputs except a `json_object` format on the
   Chat bridge wire. The fallback hop re-selects and re-encodes the pristine request on the
   target's wire with the runtime options; no source-wire comparison applies.
   `GenerationOutput.TranslatedResponsesBridge`
   dispatches the bridge in `GenerativePipeline` before `ResponsesWire.BuildPassthrough`; effort
   clamping reuses `CopilotResponsesPatchPlan.ClampEffort`. The deprecated Responses
   `prompt_cache_retention` and `prompt` rows carve out the translated bridge cells' pre-dispatch
   400 (the same 400 `deprecated-dropped` already applies to Responses create).
8. **Chat and Messages wire translated codecs (0010b).** The Chat client decoder owns legacy
   upgrades on translated paths (`max_tokens`, `functions`/`function_call`, assistant
   `function_call`, `role:"function"`), neutral-sampling lossy counts and non-neutral sampling
   400s, local `user` id parsing on the Responses target, and target-aware stop/remote-image/tool-
   argument rejections. The Messages wire encoder emits clean Messages JSON from IR (top-level
   system text blocks from instructions/System/Developer turns, tool_use/tool_result grouping,
   `max_tokens` from `max_completion_tokens`/`max_output_tokens` or the catalog default,
   `output_config`, `thinking`, `metadata.user_id`, `X-Initiator: agent`); its response and SSE
   decoders map text/thinking/tool_use, stop reasons and summed usage into IR.
   `CopilotResponsesRequestEncoder` writes `parallel_tool_calls ?? true`, carries `strict` when
   `StrictCarried`, writes Developer role messages and `json_object` text.format; the Responses
   response/SSE decoders take a defaulted client target (Chat rules for
   content_filter/failed, refusal parts/deltas, inclusive usage, verbatim tool arguments and no
   reasoning placeholder). The 0010a Responses encoders emit reasoning items (non-stream and
   stream) and map the Messages stop reasons.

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
| Chat, Responses, Messages on Copilot | `X-GitHub-Api-Version` (all generative calls) | deferred (0006, 2026-12-17), fallback in effect: probe P-V is deferred by operator Q2; generative POSTs stay on `2025-04-01`, models listing on `2026-08-01` | `2025-04-01` (`api-config.ts:20`); models listing `2026-08-01` | 0006c (after probe) |
| Chat, Responses (OpenAI bodies) | none: unversioned, current field names only | - | - | - |
| Messages on Copilot | `anthropic-version` | `2026-10-21` | deferred (0006, 2026-12-17), fallback in effect: no header is sent | 0006c (after probe P-M) |
| Messages on M365 | `anthropic-version` | `2026-10-21` (probe deferred by owner decision #3, 2026-12-17; fallback in effect) | `2023-06-01` (`m365-upstream.ts:17`) | 0019b (fallback shipped; candidate probe deferred to 0006c) |
| Messages, Responses on M365 | `X-Llm-Api-Version` | newest value the M365 gateway documents at activation (probe deferred by owner decision #3, 2026-12-17; fallback in effect) | `2026-10-16` (`m365-upstream.ts:18`) | 0019b (fallback shipped; candidate probe deferred to 0006c) |
| Messages (either target), per request | `anthropic-version` fallback | - | probe deferred (0006, 2026-12-17), fallback in effect: no `2026-10-21` actions run; the document-version fallback arrives with 0006c | 0006c |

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
| Responses | `reasoning.generate_summary` | upgrade (owner decision, operator Q2 2026-12-18) | `reasoning.summary` (same value set); ghc-proxy forwards the old spelling. The owner decided the upgrade matches decision 15's "upgrade wherever an equivalent exists"; no deprecation line was found in the OpenAI reference fetched 2026-12-18, so the row's source is the owner decision | forwarded |
| Responses | MCP tool `connector_id` (`tools[*]` with `type: "mcp"`) | 400 | OpenAI reference fetched 2026-12-18: "This field is deprecated for models released after September 1, 2026. Use `server_url` ... or `tunnel_id` ..."; those address a different thing, so no equivalent; semantic (selects the server) | forwarded (delta `deprecated-dropped`) |
| Responses | `prompt_cache_retention` | drop+count | OpenAI reference fetched 2026-12-18: "Use `prompt_cache_options.ttl` instead", but retention is a maximum and `ttl` a minimum, so not equivalent; Copilot does not need it | forwarded (delta `deprecated-dropped`) |
| Responses | `prompt` (saved prompts, shut down 2026-11-30) | 400 | semantic: it carries the instructions; OpenAI reference fetched 2026-12-18 documents saved prompts shut down 2026-11-30 | forwarded (delta `deprecated-dropped`) |
| Messages | top-level `output_format` (structured-outputs beta) | upgrade | `output_config.format`, merged into an existing `output_config`; an existing `output_config.format` wins. Citation (fetched 2026-12-17): the Anthropic Messages API reference (`platform.claude.com/docs/en/api/messages/create`) documents only `output_config.format`; `output_format` is absent from the API and survives only as an SDK helper argument that sends it as `output_config.format` (structured-outputs page) | forwarded |
| Messages (target on `2026-10-21` only) | `temperature`, `top_p`, `top_k` | drop+count | removed in that version, no equivalent | forwarded |
| Messages (target on `2026-10-21` only) | non-empty `citations` on `user` text blocks, direct or inside `search_result` | drop+count | rejected in that version, no equivalent | forwarded |

Each entry has a CodecTests fixture in the goal that owns the wire (Chat 0005, Messages 0006,
Responses 0008), which also confirms it against the current OpenAI or Anthropic reference with a
dated citation. Changing an entry is a design change. The Responses list applies to
`POST /responses/input_tokens` as well as create. On Responses, `max_tokens` is not a Responses
field: it is forwarded as an unknown key under rule 6, never upgraded and not listed.

The [OpenAI Chat reference](https://developers.openai.com/api/reference/resources/chat/subresources/completions/methods/create)
(checked 2026-12-19) describes `user` as being replaced by `safety_identifier` and
`prompt_cache_key`, but does not tag it deprecated. The translated Chat encoder emits it for
Messages `metadata.user_id`.

## 5. Passthrough tiers (exact conditions)

`WireSelector.Select` is a pure function of (client protocol, `RequestFacts`, `ModelProfile`). Its
`WireSelection` carries the `PassthroughDecision` and any rejection and is computed once per request.
Goal 0016a also records the tier in the request activity as
`path = forward-raw | passthrough-patched | translated`.

### A-to-A carries no intermediate layer (binding, design.md D26)

The canonical IR, and any other intermediate representation, exists only for A-to-B translation
between different wire formats. An A-to-A request (same wire in and out) carries none: no IR, and no
full `JsonRewriteNode` object tree built only to feed validation and facts. Its work is limited to:

1. an allocation-free validation probe over the original bytes;
2. the facts that decide which patches apply;
3. either forwarding the original bytes unchanged (no patch applies) or one splice pass that edits
   only the patched ranges.

The object tree may be built only lazily, to produce the 400 body of an invalid request. Accept/reject,
400 bytes and duplicate-key behavior do not change. One exclusion (owner, 2027-01-01), until the
rewrite engine is redesigned: the sub-document parses that the engine runs for an op predicate or
producer, including `TryApplyProducer` (`JsonRewriteStream.cs:348`) and the producer parses
(`JsonRewriteMessagesProducers.cs:60-62`). A full-body parse or `RewriteDocument` is never excluded.
A request with no patch makes no full-document parse, and from Goal 0025 C8c it builds no node at all.

No unnecessary encoding conversions (binding, design.md D27): data stays UTF-8 bytes from socket to
socket on every tier, and becomes UTF-16 only where the destination truly requires it (an API with no
byte overload, or error bodies and logs built off the success path).

Recorded exceptions: these same-wire routes are outside Goal 0025 C8a-C8e and still build trees. The
owner has not scheduled them (audit N8): `POST /responses/input_tokens` and the other Responses
resource routes, Embeddings, Images, SystemOne and Decisions. The principle still applies to them.

**Byte-level probe (Goal 0025 C8a).** `Kernel/JsonProbe` records token offsets over the request bytes in
a pooled array and accepts exactly what `JsonRewriteParser` with duplicate-key rejection accepts. Messages
requests validate and take their facts from it; the tree is built only when the allocation-free schema probe
rejects, by the issue-collecting walk that owns the 400 body. The two express the same rules, so a schema
change edits both and the differential test compares them. The translated Messages decoder reads the request
bytes too. `JsonParseObserver` counts parses, nodes and IR decoder entries in test builds only
(`-p:GhcpTestSeams=true`, set by the harness `build` and `test` commands).

This is the required end state. Goal 0025 C8a-C8e deliver and test it; code that predates them still
builds the tree on these paths. D26 does not by itself decide the same-wire requests that tier 3
below sends through translation because they need state or reordering (the Responses emulator): a C8
piece stops and reports to the owner before changing that classification.

**Patch operation vocabulary.** The list is closed: adding an op, a producer, a predicate or a
transform is a design change.

| Op | Meaning |
|---|---|
| `SetAtPath(path, value)` | insert or replace a value (constant or computed from `RequestFacts`) |
| `RemoveAtPath(path, when?)` | remove a property / element; `when` is optional: `null` (only when the value is `null`) or a predicate id from the table below |
| `RenameKey(path, newName)` | move a value to a sibling key, keeping the value |
| `ProjectObject(path, allowedKeys, when?)` | keep only listed keys of the object(s) at `path` (wildcard array segments allowed); `when` is an optional predicate so the projection applies only to matching values |
| `RemoveArrayElementsWhere(path, predicateId)` | remove elements whose index the facts scan marked |
| `ReplaceSubtree(path, producerId, when?)` | replace a subtree with bytes produced from the buffered original subtree and any other subtree span the facts scan recorded (the request buffer is contiguous, so this stays one forward pass); a predicate may limit which subtrees are buffered and replaced |
| `RewriteString(path, transformId, when?)` | rewrite a string value; `when` is an optional predicate id from the table below |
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
| `responses_tool_normalize` | scoped removal of the 13 Copilot-rejected JSON Schema annotations (`$schema`, `$id`, `id`, `title`, `format`, `default`, `example`, `examples`, `deprecated`, `readOnly`, `writeOnly`, `contentEncoding`, `contentMediaType`) from `parameters`: removed recursively in every object/array element; under `properties`, `$defs`, `definitions`, `patternProperties` and `dependentSchemas` only the member values recurse (names are exempt); `enum` and `const` are not descended (delta `responses-schema-annotation-scope`, operator Q1 2026-12-18); `strict: null` omitted, `true`/`false` kept, absent stays absent; `parameters: null` stays `null`; optional `apply_patch` custom -> function shim (`useFunctionApplyPatch`) |

Named predicates (`RemoveArrayElementsWhere`, or `... when <predicate>`):

| Predicate | Matches |
|---|---|
| `messages_placeholder_thinking` | assistant array-content `thinking` blocks that are placeholders or encoded Responses state: keep only when `thinking` is a non-empty string other than `Thinking...` and `signature` is a non-empty string with no `@` and no `cm1#` prefix; an assistant message emptied by this filter is kept with `content: []` |
| `messages_cache_control_extra_keys` | (`ProjectObject when`) a truthy `cache_control` object that has a key other than `type` (JS truthiness and `Object.keys`: `{ttl}` matched, string and `[]` kept, non-empty array matched) |
| `responses_unresolvable_item` | removes every `item_reference` and every `function_call_output` whose string `call_id` is not in the set of string `call_id`s collected from all `function_call` items (whole input array, order irrelevant); keeps outputs with no or `null` `call_id`, outputs before their call, `custom_tool_call_output` orphans and reasoning items; only-reference input becomes `[]` |
| `subagent_marker_emptied` | elements whose text is empty after marker stripping, plus originally-empty Chat content (`""`, `[]`, all-`""` text parts) and `user` messages with `content: null`: Chat messages (unless they carry non-empty `tool_calls`), Chat content parts, Messages messages and content blocks, `system` blocks, Responses `input` items and their content parts. Messages order: the thinking filter runs after the marker strip, and an assistant message emptied by the thinking filter is kept with `content: []` |
| `responses_before_latest_compaction` | `input` items before the latest compaction item (`responsesApiAutoCompactInput`) |
| `messages_user_text_citations` | (`RemoveAtPath when`) non-empty `citations` on a `text` block in a `user` message, directly or inside a `search_result` block |
| `current_spelling_present` | (`RemoveAtPath when`) a deprecated key whose current spelling is also present and non-null in the same object |
| `chat_empty_tool_calls` | (`RemoveAtPath when`) assistant `tool_calls` arrays of length 0 |
| `chat_delta_role_dropped` | (`RemoveAtPath when`) a stream `delta.role` that is `null`, `false`, `0`, `""` or `"developer"` (arrays, objects, `true` and other strings are truthy and kept) |
| `falsy` | (`RemoveAtPath when`) a JavaScript-falsy JSON value: `null`, `false`, `0` or `""`; arrays (including `[]`) and objects are truthy |
| `responses_marker_string` | (`RewriteString when`) a string value the Responses scan found marker-bearing and eligible for strip: explicit `type:"message"` item string content or `input_text`/`output_text` part text only |
| `responses_tool_needs_normalization` | (`ReplaceSubtree when`) a `tools[*]` element marked by its original index during the Responses facts scan |

Named transforms (`RewriteString`): `subagent_marker_strip` only; `RewriteString` has no model-aware
transform (a computed value such as the effort clamp is a plan-time `SetAtPath`). Unlisted
predicate/producer/transform members, and the additional vocabulary members added by later goals,
throw `NotSupportedException` from their dispatch default arms; predicate/producer dispatch lives
outside `JsonRewriteEngine.cs` (`JsonRewritePredicates.cs` plus per-family files) with one declared
facts-marked predicate set (`responses_marker_string`; a member joins it in the PR that adds its
`MarkPath` caller).

**`responses_tool_normalize` in the streaming engine** (Goal 0025 C3) works on the tool's own bytes
(`ResponsesToolNormalizer`): one pass marks the containers that lose an annotation, and one splice
pass re-emits only those, so no tree is built. The tree producer stays the authority for the DOM
engine and for the inputs the byte pass refuses (a repeated `type`, `name`, `strict` or `parameters`
key, or a surrogate escape); a stream == DOM test holds the two equal. The Responses facts scan marks
`input` and its content arrays as complete for `subagent_marker_emptied`, so the rewrite reads no
element there that the scan did not mark.

**Ops on producer output.** An op whose path lies inside a `ReplaceSubtree` target (or a key that
`RenameKey` moved into place) is applied to the producer's buffered output, in list order. Examples:
Chat op 4 `chat_tool_normalize` on `tools[*]` written by `chat_legacy_functions_to_tools`; Messages
ops 2-3 on the `output_config` written by op 0. The subtree is already buffered, so the request is
still one forward pass.

**Stateful frame producer.** One member only: `ResponsesStreamIdentityPatch`. It keeps per-stream
`FrameFacts` (the first `response.id` seen, and an `output_index -> item.id` map seeded only from
frames whose SSE event name is `response.output_item.added` or `response.output_item.done` with a
numeric `output_index` and string `item.id`) and applies `SetAtPath response.id` / `item_id` /
`item.id` to later frames from that state, as ghc-proxy's `routes/responses/strategy.ts` does. The
same scan records terminal facts and spans of members superseded by duplicate keys. Unmutated
frames retain their bytes; on ID drift the writer consumes the replacement and deletion spans
without re-parsing the frame, keeping last-key-wins semantics. Adding a second stateful producer
is a design change.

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

The non-stream JSON body gets the same check. These records feed `RequestActivity` from Goal 0016a;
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
   the vocabulary cannot express. With `WireSelectionOptions.ResponsesEmulator` on, a native
   `/responses` selection takes this tier so the emulator can expand `previous_response_id` /
   `conversation`, strip state fields from the upstream payload, and decorate/persist the terminal
   response; the emulator state layer wraps the existing passthrough patch ops and Responses cell.

**Retries vs overload fallback.** These are two different layers.

- **Same-model transport retries** live in `UpstreamDispatcher`. `Capacity` retries HTTP 429/529;
  `EffectFree` also retries 408/500/502/503/504; `None` does not replay those failures. `Capacity`
  and `EffectFree` share their status retry allowance with socket refusal (`ConnectionRefused`) and
  DNS establishment failures (`HostNotFound`, `TryAgain`), never resets, timeouts, TLS or proxy
  tunnel failures. Retries reuse the encoded bytes, bearer and `x-request-id`. A 401 refresh releases
  the slot and re-enters admission with a new bearer and request ID without spending a retry.
  The dispatcher never re-encodes or retries after a 2xx response is returned.
- **Overload model fallback** lives in `GenerativePipelineRunner`, above wire selection, as in
  ghc-proxy's `runPipeline`. On a terminal model-scoped 529 (or a pre-existing cooldown for the
  source model) it takes the pristine `ConversationRequest` or pristine request bytes, which stay
  valid because the runner disposes the lease only at the end of the exchange (section 3). It then
  re-runs model resolution, wire selection and the passthrough decision for the configured
  fallback model, using eligibility facts from the protocol scanners. Goal 0011c makes eligibility
  selection-based per protocol (Chat endpoint-agnostic; Messages through `WireSelector` with the
  format-on-Chat rejection; Responses through `WireSelector` with a rejection ->
  `unsupported-endpoint` and `json_object` exempt only on the Chat bridge wire) and re-encodes the
  pristine request on the target's wire with the runtime options. The fallback gets one dispatch,
  no new retry allowance and the same upstream deadline; `PatchOutcome.ModelTrace` appends one
  `OVERLOAD_FALLBACK` step after the source steps. A successful fallback discloses the served
  model in JSON and SSE.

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
and `createMessages` in ghc-proxy's order (goal 0006).

Request ops:

0. **Legacy upgrade (decision 15), first.** `output_format` present and non-null:
   - no `output_config`: `ReplaceSubtree messages_output_format_to_output_config` (producer writes
     `output_config: {format: <output_format>}` from the recorded raw span) then
     `RemoveAtPath output_format`. `RenameKey output_format -> output_config` alone is wrong
     because the format sits under `format`;
   - `output_config` present without a non-null `format`: the producer merges `format` into the
     existing object, keeping its other keys, then `RemoveAtPath output_format`;
   - `output_config.format` present and non-null: it wins and
     `RemoveAtPath output_format when current_spelling_present` removes the legacy copy
     (`current_spelling_present` checks the nested `output_config.format` spelling; design edit).
   Effect `deprecated_field_upgraded:output_format`; a `null` `output_format` is removed and
   counted `lossy_field_ignored:output_format`. The scanner reports the effective format as
   `output_config.format`, so section B eligibility, op 4 and format reduction see it. No
   `2026-10-21` target actions run (version table: Copilot stays on no header).
0a. **Model write-back.** `SetAtPath model <ResolvedModel>` when the resolved id differs from the
   sent one (same op as `CopilotChatPatchPlan`; family-mapped ids use the same path). No effect is
   counted; `ModelResolutionResult.Steps` (and after 0011c the composed `PatchOutcome.ModelTrace`)
   carries the transform trace while `Reason` stays `Exact`/`Normalized`/`Family`.
1. **Marker strip and emptied removal.** `RewriteString subagent_marker_strip` on `system`,
   `system[*].text`, string `messages[*].content` and `messages[*].content[*].text`; then
   `RemoveArrayElementsWhere subagent_marker_emptied` on `system`, `messages[*].content` and
   `messages`, and `RemoveAtPath system` when emptied. Emptied text blocks, messages whose content
   becomes `""` or `[]`, originally-empty messages of any role (system role included), and an
   emptied or empty `system` are removed. The first marker in document order supplies the context.
2. **Adaptive thinking.** Only when `thinking.type == "enabled"` and the model advertises
   `adaptive_thinking`: `ReplaceSubtree thinking messages_thinking_to_adaptive` (`{type:"adaptive"}`).
   When `output_config.effort` is null or absent and `SupportsOutputConfig`, a plan-time
   `SetAtPath output_config.effort` derives `high` (`budget_tokens >= 24000`), `medium`
   (`>= 8000`) or `low`, creating `output_config` if needed. Effect `messages.thinking_adapted`.
3. **Thinking filter.** `RemoveArrayElementsWhere messages[*].content messages_placeholder_thinking`
   (assistant array content only; keep rule on the predicate row). Effect
   `messages.thinking_blocks_filtered:<n>`; an assistant message emptied by this op is kept with
   `content: []`.
4. **`output_config`.** (`sanitizeOutputConfig` then `reduceOutputFormatForNativeMessages`)
   - `RemoveAtPath output_config` when the model is in `RejectingOutputConfig`;
   - `effort` null or absent: remove `output_config` when it has no non-null `format`; otherwise
     remove only `output_config.effort` if present;
   - otherwise an unadvertised `effort` is replaced by the highest-ranked advertised one through a
     plan-time `SetAtPath output_config.effort <value>` (no new `RewriteString` member);
   - `RemoveAtPath output_config.format.name` (remaining `type`, `schema` kept; eligibility already
     excluded `description`/`strict`). Effects `messages.output_config_sanitized`,
     `messages.output_format_reduced`.
5. **Exclusive sampling.** `RemoveAtPath top_p` when `temperature` is present (any value). Effect
   `messages.sampling_filtered`; the runner logs one `[LoggerMessage]` warning with the two numeric
   values.
6. **`cache_control`.** `ProjectObject <path>.cache_control -> {type}` at exactly `system[*]`,
   `messages[*]`, `messages[*].content[*]` and `tools[*]` with `when =
   messages_cache_control_extra_keys` (truthy object with a key other than `type`); blocks nested in
   `tool_result.content` are untouched. Effect `messages.cache_control_sanitized:<n>`.
7. **Output clamp.** `ClampNumber max_tokens max: limits.max_output_tokens` when the limit is a
   number. Effect `messages.output_tokens_lowered`; warning log as op 5.
8. **Native sanitizer.** `RemoveAtPath citations` (top level, any value; counted
   `lossy_field_ignored:citations`), then
   `ReplaceSubtree messages[*].content[*].content messages_search_result_flatten` on user and
   assistant `tool_result`/`mcp_tool_result` blocks whose array content mixes `search_result` with
   another type (count `lossy_search_result_flattened`; raw fallback text per 0005).

Headers (`InitiatorResolution.BuildMessagesHeaders`): `X-Initiator: agent` always; there are no Chat
defaults (`X-Interaction-Type` and `X-Interaction-Id` are sent only from the client/marker);
`X-Agent-Task-Id`, `X-Parent-Agent-Id`, `X-Client-Session-Id`, `X-Client-Machine-Id` follow the
shared absent-vs-empty rules; no `copilot-vision-request`; `anthropic-beta` is split on `,`,
trimmed, empty entries dropped, `context-<n>[km]-*` and `mid-conversation-system-YYYY-MM-DD`
removed and survivors joined with `,` (no header when empty); no `anthropic-version` (deferred, no
header sent; an inbound client `anthropic-version` or `x-api-key` is never forwarded); static
`x-github-api-version: 2025-04-01` profile header.

Response handling: `stream:false` + non-JSON 2xx body -> `500 type:"error"`; any non-stream JSON
value is copied verbatim when it parses (delta `messages-response-bytes`); `stream:true` + JSON
body -> `200 text/event-stream` (`Cache-Control: no-cache`) with an empty body; `stream:false` + SSE
body -> `500 JSON parse error`. Non-2xx upstream responses go through the shared terminal mapping
(`UpstreamFailureException` / `ProxyErrorMapping`, diagnostics copied except `x-request-id`, which always
takes the `RequestCorrelation` id per `parity-matrix.md` `diagnostic-headers`) in both dialects.

Frame ops: none (no per-frame JSON patch). Frames are parsed with the `fetch-event-stream` field
rule (`SseFieldRule.FetchEventStream`: field value starts after the colon and whole leading JS `\s`
run is stripped, trailing whitespace kept, colon-less lines ignored, exact field names, comments
skipped, multiple `data:` lines joined with `\n`) and re-framed per Elysia `sse()`: only `event`
and `data` are kept (`id`/`retry` dropped), data-less events emit `data: \n\n`, an empty/falsy
`event` emits no `event:` line, and each `data` line is written as its own `data: ` line (one data
line per original line, delta `messages-sse-multiline`). A mid-stream upstream read error ends the
stream after the frames already sent, with no error event.

`CopilotResponsesWire`.

Request ops, unconditional (Goal 0008), in execution order:

0. Legacy upgrade (decision 15), first: `reasoning.generate_summary` -> `reasoning.summary`
   (`RemoveAtPath ... when current_spelling_present`, else `RenameKey`; effect
   `deprecated_field_upgraded:reasoning.generate_summary`); `RemoveAtPath prompt_cache_retention`
   (`lossy_field_ignored:prompt_cache_retention`); `prompt` (non-null) and MCP `connector_id`
   reject 400 before dispatch (params `prompt` / `tools[i].connector_id`). `max_tokens` stays an
   unknown key (rule 6).
1. Marker strip at the ingest position: `RewriteString subagent_marker_strip` on `instructions`,
   string `input` and explicit `type:"message"` item text/content parts only (untyped messages are
   not scanned); remove emptied instructions, set an emptied string input to `null`, and
   `RemoveArrayElementsWhere subagent_marker_emptied` on typed items and their
   `input_text`/`output_text` parts. The message content/part rewrites are the fixed wildcard ops
   `input[*].content` and `input[*].content[*].text` gated by `responses_marker_string` path marks,
   so the op table stays constant regardless of item count.
2. Model write-back `SetAtPath model <ResolvedModel>` when resolution changed.
3. A single `ReplaceSubtree tools[*]` with `responses_tool_normalize` when
   `responses_tool_needs_normalization` matches (apply_patch shim when enabled, then scoped
   annotation strip and `strict` handling above).
4. `SetAtPath store = false`.
5. `RemoveArrayElementsWhere responses_unresolvable_item` on `input`.
6. Remote image URL scan decision: a surviving `input` item of type `input_image` whose `image_url`
   matches `^https?://` (case-insensitive) rejects 400 `input`, code
   `unsupported_input_image_remote_url`, message "The selected Copilot endpoint does not support
   external image URLs on the Responses API. Use file_id or data URL image input instead." This is
   a facts-scan decision, not an op.
7. Model decision (unknown model / endpoint 400), after op 6.
8. Phase strip: `RemoveAtPath input[*].phase` on items with no `type` or `type:"message"`.
9. Default parameter filter: `temperature`/`top_p` removed for reasoning models (no model
   exemptions: the `*-codex` `top_p` exemption is a deleted GPT-5 shim).
10. `ClampNumber max_output_tokens >= 16` (non-null numbers only; no ceiling).
11. `RemoveAtPath stream` when it is `null` (M365 rejects null).
12. Reasoning-effort clamp to the advertised set (`responses.reasoning_effort_lowered`).

Request ops, configurable (Goal 0011b): compaction slicing
(`RemoveArrayElementsWhere responses_before_latest_compaction`, enabled by
`responsesApiAutoCompactInput`), context management injection and configured parameter filters.
They run in ghc-proxy's order: compaction -> phase -> context management -> parameter filters ->
output floor -> `stream: null` -> effort clamp (passthrough only). `responses_before_latest_compaction`
is facts-marked: the scan records the indices before the last `type:"compaction"` item after marker
removal and the unresolvable-item filter (passthrough) or in the encoded body (translated); only
those indices are removed and `responses.input_compacted:<n>` is recorded when `n > 0`. Context
management injects `context_management:[{"type":"compaction","compact_threshold":<n>}]` (threshold
`floor(max_prompt_tokens * 0.9)` when the resolved model advertises a positive finite limit, else
50000) only when enabled, the resolved model id is an exact ordinal member of
`responsesApiContextManagementModels`, and the payload root has no `context_management` key
(`null` counts as present); effects: `responses.context_management`. Parameter filters use the
default `temperature`/`top_p` rule for reasoning models unless
`responsesApiParameterFiltersReplaceDefault` is true (no `*-codex` exemption), then union every
glob-matching configured rule's params in order, deduped; a param is removed (deleted, never nulled)
only when it is a root key of the payload about to dispatch, including an injected
`context_management`; effect: `responses.parameter_filter:<removed>`. Root-key presence is read
from the scanner (`RootKeys`) on passthrough and from the encoded-body scan on the translated
cell, whose facts carry `RootKeys`, `Model`, `CompactionFacts` and `PhaseCountAfterCompaction`;
`GenerationPlan.RewriteFacts` carries those compaction marks. `/responses/input_tokens` runs none
of these three policies (`BuildInputTokens` is unchanged).

Headers:

- `X-Initiator` through `InitiatorResolution` (marker > interaction-type header > inference).
  Responses turn inference on the final `input`: string/`null`/`[]` -> `user`; last item without a
  `role` or with role `assistant` -> `agent`; any other role -> `user` (ghc-proxy
  `hasAgentInitiator`). There are no default `X-Interaction-Type`/`X-Interaction-Id` headers.
- `copilot-vision-request: true` iff an `input` item is `type:"input_image"` or has an
  `input_image` in its `content` array; images inside `function_call_output.output` do not count
  (model vision capability is not read).
- The header profile plus the six client context headers (`x-session-id` alias).

Frame ops: `ResponsesStreamIdentityPatch` (the stateful frame producer above). Frames are parsed
with `SseFieldRule.FetchEventStream` and re-framed with Elysia `sse()` framing keeping `id:`
(including empty and NUL values), one `data:` line per original data line (delta
`responses-sse-multiline`), dropping `retry:`/comments; unmutated frames keep their raw bytes and
mutated frames are rewritten.

Frame observers: `ResponsesTerminalObserver` (terminal `response.completed|incomplete|failed` with
an object `response`; `status:"failed"` or a truthy `error` -> `Upstream HTTP 200
(response_failed)`; EOF without terminal and without client abort -> `Upstream HTTP 200
(response_stream_eof)`; client abort -> nothing; non-stream JSON body uses the same check).

Translated tier (`CopilotResponsesAdapter.Encode` + `BuildTranslated`), Messages -> Responses. The
encoder writes the pre-plan body (`input` items, `instructions`, `max_output_tokens`,
`parallel_tool_calls: true`, `store: false`, `temperature`/`top_p` as `null`) and defines the request
facts; `BuildTranslated` then emits only ops 8-11 of the list above, in that order — phase strip,
the reasoning-model `temperature`/`top_p` removal (key presence, because the encoder always writes
both keys), the `max_output_tokens >= 16` floor and the `stream: null` removal. Ops 0-7 and 12 are
not run on this cell: the encoder owns the legacy upgrade, the marker strip, the model write-back,
tool normalization, `store`, unresolvable items, the remote-image decision, the model decision and
the effort clamp. `CopilotResponsesTranslatedFacts` carries the nine inputs those ops and the
request headers read: `PhaseCount`, `MaxOutputTokens`, `StreamNull`, `StreamTrue`,
`TemperaturePresent`, `TopPPresent`, `HasAgentInitiator`, `Vision` and `Marker`.

Carriers on this cell: a `reasoning` item becomes an Anthropic `thinking` block whose `signature` is
`<encrypted>@<id>`, a `compaction` item becomes a `thinking` block whose signature is
`cm1#<encrypted>@<id>`, and a redacted item's `data` is carried verbatim. On the way back the
decoder classifies by prefix (`cm1#` first, then the last `@`), which is the same rule the
`ConversationOpaqueCarrierCodec` applies, so a Messages client can replay a Responses reasoning
item unchanged.

The translated Chat encoder and the Chat patch plan share `CopilotChatRequestShaping`:
`ThinkingProfile`, `CacheCheckpoints`, `StreamOptions` and `Headers`. The last delegates to
`InitiatorResolution.BuildChatHeaders` for initiator inference, interaction defaults, UUID
generation and the vision header. The encoder emits Copilot `top_k` for Messages requests, while
the Chat client validator still rejects that field. Patch lists are unit-tested per op and per wire with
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

Client cancellation cancels the upstream request through one linked `CancellationToken`. On the
translated Messages path, a canceled or completed downstream flush also ends upstream reads.
A decode failure after headers are committed becomes `StreamFailed`, and the client encoder emits
its protocol's error event (Anthropic `event: error`, OpenAI `error` chunk / `response.failed`).
Client aborts never synthesize errors. An upstream deadline while forwarding a committed stream ends it
without adding an error event or terminator. Usage-only trailing chunks (Chat `include_usage`) are held
until the terminal event, as in ghc-proxy.

The streaming rewriter (`JsonStreamRewriter.Rewrite`) and the DOM rewriter (`JsonRewriteEngine.Apply`
through `JsonStreamRewriter.RewriteDocument`) are canonically equal for every member of the four
vocabulary enums at nesting depths 15, 16, 17, 31, 32, 33, 63, 64 and 65, in objects, arrays of
arrays, and both alternating object/array shapes (Goal 0007c). "Effect" covers the body and the
header map, because `HeaderSet`/`HeaderRemove` never change a body. A member that neither executor
implements throws `NotSupportedException` on both; one executor implementing a member the other
throws on is a defect, not a documented delta.

For the translated Responses cell the frame decoder is `CopilotResponsesSseDecoder`: it maps
`response.output_item.added`/`.done`, `response.output_text.delta`, per-item reasoning and signature
deltas, `response.function_call_arguments.delta`/`.done` (an empty delta is skipped, so `done` still
carries the arguments) and the terminal `response.completed|incomplete|failed` onto
`ConversationStreamEvent`. Upstream `ping` frames are forwarded to the client as Anthropic
`event: ping`. A tool-argument fragment that trips `ResponsesFunctionCallGuard` (a structural run
> 20 bytes or an in-string run > 256 bytes) produces exactly one `StreamFailed`, which the Messages
stream encoder writes as one `event: error` frame with the pinned text, then closes every open block;
a malformed frame — a JSON syntax error anywhere in `data` (the whole frame is parsed once before
dispatch), a JSON `null` frame, or a malformed shape (a terminal event with no `response` envelope,
a non-numeric non-`null` `usage.*_tokens`) — takes the same one-`error`-frame path instead of
aborting the connection. A `null` `usage` or a `null` token count is treated as absent (0), as the
reference's `?? 0` does; an unknown event `type` or a non-object frame other than `null` is ignored.

For translated Chat streams, tool lanes emit a start only after both id and name arrive. Earlier
argument fragments are buffered and emitted in order. The client stream can close blocks out of
index order, emits no ping, and does not close open blocks after emitting an error. A completed
stream with no start event has no content type or body. The `ConversationStreamEvent` outline
names map to corresponding `…Event` members (for example `TextDelta` to `TextDeltaEvent`).
Both Chat tiers parse the upstream stream with `SseFieldRule.FetchEventStream`, the grammar
ghc-proxy's `fetch-event-stream` client applies: the rule is a property of the wire, not of the
tier. The pinned edges are a whitespace run after `data:` (one payload), `data:` + U+00A0 + `[DONE]`
(the done marker), a bare `data` line (ignored), a leading-space ` data:` line (ignored), `[DONE]`
with a trailing space (an unprojectable payload, an error event on the translated tier), a data-less
`retry`/`id` frame (dispatched and dropped), and a tab after `data:` (stripped).

For the 0010a Responses -> Chat bridge the upstream Chat SSE is decoded by the strict bridge entry
`CopilotChatBridgeDecoder` into `ConversationStreamEvent` (text, refusal, reasoning phase,
tool-argument lanes and usage); the Responses client stream encoder emits the ordered Responses
events (`response.created`, `response.in_progress`, `response.output_item.added`,
`response.content_part.added`, deltas, `response.output_text.done`/`response.content_part.done`/
`response.output_item.done`, `response.completed`), and an upstream `error` frame becomes one
Responses `error` event followed by `response.failed`, with no frames after it. Client aborts
cancel the upstream request and never synthesize `error`/`response.failed`.

For the 0010b cross-wire cells, the Chat client stream encoder emits OpenAI Chat chunks
(`role`, `content`, `reasoning_text`, `refusal`, `tool_calls` deltas, finish chunk, optional
`include_usage` usage chunk and `[DONE]`; a failure writes one OpenAI error frame and closes
without `[DONE]`). Tool-call chunks carry `choices[].delta.tool_calls` with dense 0-based lane
indexes (not upstream block indexes) and flush a zero-argument tool lane's opening chunk with
`arguments:""`. Native Chat passthrough keeps the base `response_format` validation (`json_object`
only); the translated Chat cells validate `text`/`json_object`/`json_schema` and count a non-null
`response_format.json_schema` ignored beside `json_object`. The Messages wire upstream SSE decoder emits the same `ConversationStreamEvent`
monoid from `message_start`/content/message_delta/message_stop (usage merged across events and held
for the terminal chunk, error events as `StreamFailed`) and maps stop reasons through the Messages
table; the Responses client stream encoder emits reasoning items
(`response.output_item.added`/`reasoning_summary_part.added`/summary deltas/done/done) before
message and tool items. The Responses SSE decoder target-aware Chat rules emit refusal parts as
`RefusalDelta`, keep usage inclusive, and omit empty reasoning placeholders for the Chat client,
while the default Anthropic target keeps every 0009 stream byte.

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
- Messages oracle fixtures (Goal 0006) follow the same layout under
  `Fixtures/CopilotMessagesWire/<case>.in.json`, `.oracle.json`, `.out.messages.json`,
  `.meta.json`; response cases under `Fixtures/CopilotMessagesWire/response/`; validation cases
  under `Fixtures/AnthropicMessagesProtocol/invalid/`; route-level error cases under
  `tests/Ghcp.HostTests/Fixtures/ErrorDialect/<case>.{request,upstream,oracle,expected}.json`; model
  resolution under `Fixtures/ModelResolution/claude-family.oracle.json`. No Messages expected
  upstream fixture or capture carries `output_format` (`*.out.messages.json`,
  `bench/scenarios/**/upstream.messages.json`); the same integrity rule covers
  `bench/scenarios/s3|s4/upstream.messages.{json,oracle.json,meta.json}`. SSE files compared as
  event lists omit `id` (neither side forwards one); `messages-sse-multiline` is the listed delta.
  Route-level error fixtures assert status, dialect, `type` and non-empty `message` for runtime
  exception text (delta `runtime-error-message`).
- Round-trip property: Goal 0007a deferred `encode_P(decode_P(x))` (for each protocol P, JSON-equivalent
  to `x` for the "exact" fixture set) to 0010, and 0009 did not add it. After 0010 split into
  0010a/0010b, neither claims it or names an "exact" fixture set with a count: 0010a is the Responses
  request decoder and client response encoders, 0010b the translated cross-wire cells. Follow-up goal
  `0010c` (round-trip suite, contracted after 0010b) owns the fixture set, the case count and the
  restated property.
- Goal 0007a adds `AnthropicToChat`, `WireSelection`, `JsJson` and synthetic `Corpus` fixtures;
  SHA-256 provenance manifests identify the pinned ghc-proxy checkout and every generated oracle.
  Roslyn counts adapters and enumerates IR union members for unsupported-case tests. Unknown
  cases must throw in every corresponding encoder, not only the first backend tested.
- The JSON rewrite vocabulary matrix (Goal 0007c) is `RewriteVocabularyMatrixTests`: one case per
  (depth, shape, member) from `Enum.GetValues<T>()` over `JsonRewriteOpKind`, `JsonPatchPredicate`,
  `JsonSubtreeProducer` and `JsonStringTransform`, so members are never listed by hand. Members are
  39 (10 + 15 + 12 + 2) and the case count must equal `9 * 4 * 39 = 1404`;
  `RewriteVocabularyMatrixCoverageTests` pins the literal factors and `RewriteVocabularyMatrixFramesTests`
  pins each frame's measured `Utf8JsonReader.CurrentDepth`, so a dropped depth or a flattened shape is
  red. The validators' integer boundary set is generated into
  `Fixtures/AnthropicMessagesProtocol/invalid/boundary`, `Fixtures/OpenAiChatProtocol/invalid/boundary`
  and `Fixtures/ValidatorBoundaries/responses` (13 inputs x 11 fields), and `JsNumberSitesTests` pins
  the JavaScript number bytes of the three migrated formatting sites.
- Messages -> Responses (Goal 0009) keeps the 0006/0007a layout under
  `tests/Ghcp.CodecTests/Fixtures/MessagesToResponses/`: request cases are `<case>.in.json` (the
  Anthropic client request), `.oracle.json` (the reference's dispatched body), `.out.responses.json`
  (the ghcp expected body, byte-equal to the oracle), `.effects.json` (the expected counters) or
  `.error.json` (a 400 pre-dispatch rejection), and `.meta.json` (matrix row, catalog, inbound
  headers, expected status and `notApplicable` for validator/unreachable cases). Response cases live
  under `response/`, stream cases under `stream/` (`.upstream.sse`, `.oracle.sse`, `.client.sse`,
  `.meta.json`). Suites: `MessagesToResponsesRequestTests` (49 rows: the 24 parsed mapping rows plus
  25 extras), `MessagesToResponsesResponseTests` (19), `MessagesToResponsesStreamTests` (29),
  `MessagesToResponsesGuardTests` (11), `MessagesToResponsesMatrixCoverageTests` (3: the fixture to
  table-row bijection with the outcome both sides declare),
  `MessagesToResponsesProvenanceTests` (3: sha256 of every claimed file, probe pins hashed with LF
  line endings), `MessagesToResponsesThresholdsTests` (1), `MessagesToResponsesMutationPlanTests`
  (1) and `MessagesToResponsesBenchTests` (2). Route-level behaviour is
  `tests/Ghcp.HostTests/MessagesResponsesParityTests` (9), and the S6 scenario is asserted by
  `smoke`.
- Responses -> Chat bridge (Goal 0010a) uses `tests/Ghcp.CodecTests/Fixtures/ResponsesChatBridge/`:
  request cases `<case>.{in,oracle,out.chat,meta}.json` (plus `.error.json` or `.effects.json`),
  response cases `response/<case>.{upstream,oracle,client,meta}.json`, stream cases
  `stream/<case>.{upstream.sse,oracle.sse,client.sse,meta.json}`, and `selection.oracle.json` +
  `matrix-rows.oracle.json`. One fixture per parsed table row (R1 56, R2 56, R3 41, matrix 9);
  the bridge row rule compares upstream `.out.chat.json` to the ghc-proxy oracle with the
  `chat-token-field` key normalization (`max_tokens` <-> `max_completion_tokens`) recorded in the
  probe manifest. Suites: `ResponsesToChatRequestTests` (153), `ResponsesToChatResponseTests` (50),
  `ResponsesToChatStreamTests` (46), `ResponsesChatBridgeProvenanceTests` (3),
  `ResponsesChatBridgeMutationPlanTests` (1), `ResponsesChatBridgeMatrixCoverageTests` (3),
  `ResponsesChatBridgeThresholdsTests` (1), `BridgeSelectionConfigTests` (5),
  `ThreeByThreeMatrixTests` (18); Host `ResponsesChatBridgeParityTests` (12) and
  `ResponsesChatBridgeConfigTests` (2); the `responses-chat-bridge` smoke case.
- Cross-wire cells (Goal 0010b) use `tests/Ghcp.CodecTests/Fixtures/CrossWire/`
  (`ChatToResponses/`, `ChatToMessages/`, `ResponsesToMessages/`, `Selection/`, `Usage/`) and
  `tests/Ghcp.HostTests/Fixtures/CrossWire/` (`Parity/`, `ReachOff/`). Suites:
  `CrossWireSelectionConfigTests` (5), `ChatToResponses{Request,Response,Stream}Tests`
  (27/12/10), `ChatToMessages{Request,Response,Stream}Tests` (28/5/5),
  `ResponsesToMessages{Request,Response,Stream}Tests` (21/5/5), `CrossWireUsageTests` (8),
  `CrossWireProvenanceTests` (3), `CrossWireThresholdsTests` (1),
  `CrossWireMutationPlanTests` (1), `CrossWireMatrixCoverageTests` (3); Host
  `CrossWireParityTests` (11) and `CrossWireReachOffTests` (3); smoke
  `cross-wire-{chat-responses,chat-messages,responses-messages}`.
- Responses official emulator (Goal 0015) uses `tests/Ghcp.CodecTests/Fixtures/ResponsesEmulator/` and
  `tests/Ghcp.HostTests/Fixtures/ResponsesEmulator/`, oracle/manifest probes under
  `docs/evidence/0015-responses-emulator/probes/`, and evidence root
  `docs/evidence/0015-responses-emulator.md`; Codec classes
  `ResponsesEmulator{State,Prepare,Decorate,Resources,InputTokens,Selection,Provenance,Thresholds,MutationPlan,MatrixCoverage}Tests`
  (95), Host `ResponsesEmulatorParityTests` (24) and `ResponsesEmulatorConfigTests` (2), smoke cases
  `emulator-create-continuation-local-resources`, `emulator-stream-and-bridge-cells`,
  `emulator-default-off-passthrough`.
- Cross-protocol tests are generated, not hand-written per pair: the same canonical scenarios
  (text, tools, images, reasoning, structured output, errors, streaming with tool-arg fragments)
  run through each decoder -> encoder pair; adding a protocol adds one fixture column.
- Patch-list parity fixtures: input request -> expected upstream body, derived from ghc-proxy
  source and tests (each fixture cites them). Goal 0022's `bench equivalence` re-verifies them
  against a live, unmodified ghc-proxy through mock capture.
- All codec, rewriter and SSE suites live in `Ghcp.CodecTests` and run both JIT and as a
  NativeAOT-published binary (`test --aot`).
