# Goal 0025 transcoding audit (report only)

Base: `ddec11e0`, branch `docs/0025-transcoding-audit`. All paths are relative to `src/Ghcp/`, except paths that start with
`tests/`, `bench/`, `.harness/` or `docs/`, which are relative to the repository root.
Method: static source reading plus shape statistics of `bench/scenarios/*`. Nothing was built,
run or measured. **Every cost and byte figure below is an estimate (`est.`), not a measurement.**
Line numbers come from search and partial reads at this base.

## Summary

- **65 site groups** (rows in the ranked table; a row may cover several adjacent calls of one kind).
  Rows 64 and 65 were added after review and are appended unranked, so that earlier row numbers stay stable.
- The passthrough request paths already copy untouched values as bytes. The remaining cost is
  (a) property names, type discriminators and small values materialized per node, (b) whole large
  strings decoded for marker or prefix checks when the raw token contains any escape,
  (c) translated paths (S5/S6, count_tokens, Chat/Responses cross-wire) that decode text to UTF-16
  where a byte copy would do, and (d) per-SSE-event decoding on translated streams.
- **Main risk the fixtures hide.** The S3/S5/S6 system prompt is 128,879 chars with **no escape**
  (`system[0].text`), and only 995 chars of the whole body are in an escaped string. Real Claude Code
  prompts contain `\n` and `\"` (unverified here: no real-corpus read). With any escape,
  `AnthropicMessagesRequestFacts.StartsWithCompactPrefix` (`:336`) and `ApplyMarker` (`:524`) take the
  decode path and materialize the full text. Estimate for a 128 KB escaped prompt: about 256 KB per
  decode, 2 decodes on `system` (prefix check + marker scan), so **about 0.5 MB LOH per request**,
  plus one per escaped text block in `messages`. This is invisible to today's S3-S6 benchmarks.
- S7 has the same shape and its fixture does show it: 15,531 of 17,353 string chars sit in one escaped,
  marker-bearing `input_text` (`$.input[5].content[0].text`).
- One redundant round trip is certain: `ResponsesStreamFramePipeline.SanitizeData` and
  `CopilotChatResponseFields.EnsureValidUtf8` use `GetString` + `GetBytes`, but only on invalid UTF-8
  (error path, fine).

### Fixture facts used for estimates

| Fixture | Bytes | Objects | Property names | String values | `"type"` members | Escaped string values (chars) |
|---|---|---|---|---|---|---|
| s1 request | 964 | 5 | 13 | 9 | 0 | 0 |
| s3/s5/s6 request | ~204,800 | 273 | 678 | 448 | 171 | 1 (995) |
| s7 request | 20,481 | 59 | 237 | 142 | 50 | 2 (15,549) |

Streams: s2 202 `data:` lines; s4 200 events with `event:` lines; s5 201 chunks; s6 12 events; s7 6 events.

Cost model (est.): a .NET string costs about `22 + 2 * chars` bytes; strings over 85,000 bytes go to
the LOH. A short name or discriminator is about 30-50 B and 20-40 ns.

## Ranked sites table

Columns: Freq = req / msg / block / field / event. Path S = success, E = error/log.
"Byte alt" = whether a byte-level alternative exists. "Need" = whether the destination truly needs a string.
Rank is by estimated cost across S1-S7 and likely real traffic.

| # | file:line | Code fact | Path / feature | Freq | Est. bytes | Byte alt | Need string? | S/E | Lane |
|---|---|---|---|---|---|---|---|---|---|
| 1 | `Features/AnthropicMessagesProtocol/AnthropicMessagesRequestFacts.cs:336` | `StartsWithCompactPrefix` calls `TryGetString` on the whole system text when it has any escape | Messages, count_tokens routing (S3-S6) | req, per system block until match | 0 on fixture; up to ~256 KB per 128 KB block | Yes: hand-written escape-aware prefix walk over the raw token that stops at the prefix length (`Utf8JsonReader.CopyString` does not help: it unescapes the whole value and throws `ArgumentException` if the destination is too small) | No | S | **C7-adjacent, new: N1** |
| 2 | `Features/AnthropicMessagesProtocol/AnthropicMessagesRequestFacts.cs:524,529` | `ApplyMarker`: escaped string -> full decode + `SubagentMarkerText.Strip` just to learn "empty or not" | Messages facts (S3-S6) | every escaped system/text string | ~2 KB fixture; real: sum of escaped text (100 KB-1 MB) | Yes: raw `IndexOf(PrefixUtf8)` and `\u` check (same proof as `MayContainToken`); only a marker hit needs decode | No (marker payload only) | S | **new: N1** |
| 3 | `Kernel/JsonRewrite/JsonRewriteParser.cs:97` (+`:74` per-object `HashSet<string>`) | `JsonWireString.Decode` allocates a string for **every** property name | all JSON requests and non-stream responses | field (678 on S3, 237 on S7) | ~25-30 KB S3, ~9 KB S7 | Yes: fixed name table, UTF-8 name slices | Only unknown names / facts paths | S | C4 |
| 4 | `Kernel/JsonRewrite/JsonRewriteStream.cs:265-272` | marker rewrite: `Decode` -> `Strip` (2 substrings + concat) -> `JsonWireString.Encode` (`Kernel/JsonRewrite/JsonWireString.cs:64`, 2 arrays) | S3/S4/S7 passthrough rewrite | per marker-bearing (or `\u`-bearing) string | S3 ~5 KB; S7 ~156 KB (Lane 0) | Yes: locate marker/reminder/whitespace range in raw bytes, copy the two halves | Only the small marker JSON | S | C3 / C7 (shared) |
| 5 | `Features/OpenAiResponsesProtocol/OpenAiResponsesRequestScanner.cs:21-23,33-35,58-61,92-95` | decodes `instructions`, `input`, every message `content`, every part `text`, then `Strip` | Responses (S7, S1-class Responses) | msg / block | S7 ~31 KB+; real: all prompt text as UTF-16 | Yes: raw marker probe first (as Messages does) | No unless marker present | S | C3 |
| 6 | `Kernel/JsonRewrite/JsonRewriteStream.cs:232,356,596` and `Kernel/JsonRewrite/JsonRewriteStream.Arrays.cs:202-205,270` | `BuildConcretePath` = new `StringBuilder` + string (decodes raw names). It exists because `RequestFacts` (`Kernel/JsonRewrite/RequestFacts.cs:11-15`) keys its three per-request lookups (array removals, path marks, values) by path strings | S3/S4/S7 rewrite | per array op per array (`:205` runs even when `useFacts` is false) and per marked string | ~100-200 B each, tens to hundreds per request | Yes: compare path segments, no string | No | S | C7 |
| 7 | `Kernel/JsonRewrite/JsonRewriteStream.Arrays.cs:641,662,676,682` (+`Kernel/JsonRewrite/JsonRewriteStream.Frames.cs:452,469`) | predicates parse a subtree into a DOM (all names -> strings) to read `type`/`text` | S3/S4/S7 rewrite | per candidate element | 0.2-2 KB per element; large blocks only rescanned, not copied | Yes: `Utf8JsonReader` + `ValueTextEquals` (the fast path at `Kernel/JsonRewrite/JsonRewriteStream.Arrays.cs:~540-620` already does this) | No | S | C7 (C8 for no-op fast path) |
| 8 | `Kernel/JsonRewrite/SubagentMarkerText.cs:16-28,44-63,113,118` | `Strip` works on UTF-16: `IndexOf`, `TrimEndJs`/`TrimStartJs` substrings, `before + "\n" + after`, `JsonDocument.Parse(chars)` | all marker paths; runs again per consumer (facts, rewrite, decoder) | per marker string, 2x per request | S7 ~62-93 KB per pass | Yes: UTF-8 span version (`Kernel/Sse/SseFrameReader.cs:213-216` has a leading-only JS-whitespace scanner, `StripLeadingJsWhitespace`/`TryReadJsWhitespace`; trailing trim would be new) | Payload fields only | S | C3 / C7 |
| 9 | `Features/AnthropicMessagesProtocol/AnthropicMessagesRequestFacts.cs:185,203,366,411,426,487,565,585,598-600` | `GetString(node,"type"/"role"/"model")` materializes discriminators | Messages facts | field (~250 on S3) | ~8-10 KB | Yes: `ValueTextEquals(u8)` on the raw token | `model` only | S | C4/C8; new N2 (discriminators) |
| 10 | `Kernel/JsonRewrite/JsonRewriteMessagesPredicates.cs:16,22,27` | `IsPlaceholderThinking` decodes `type`, full `thinking` text and full `signature` | S3/S4 rewrite | per assistant content element that reaches the DOM predicate | up to several KB per thinking block, x2 UTF-16 | Yes: emptiness by raw length, equality by `ValueTextEquals`, `@`/`cm1#` by byte search | No | S | C7 |
| 11 | `Features/AnthropicMessagesProtocol/AnthropicMessagesRequestFacts.cs:565,570,572` | same predicate again in the facts scan (thinking text + signature decoded) | Messages facts | per assistant thinking block | same as #10, duplicated | Yes | No | S | **unassigned (gap)** |
| 12 | `Features/AnthropicMessagesProtocol/AnthropicMessagesRequestDecoder.cs:431-432` | `ReadPromptText`: escaped prompt -> `text.Decode()` + `Strip`, discarded unless a marker is found | S5/S6, count_tokens | per escaped text block | real: all escaped prompt text | Yes: skip decode when raw has no marker and no `\u` (current test decodes on **any** escape) | No | S | **new: N1** (C8 tape candidate) |
| 13 | `Features/AnthropicMessagesProtocol/AnthropicMessagesRequestDecoder.cs:454,204` and `Features/AnthropicMessagesProtocol/AnthropicMessagesRequestDecoder.Parts.cs:337,355` | `ReadProperty` allocates every property name; role and `__proto__` checks decode | S5/S6, count_tokens decode | field (~678) | ~25 KB | Yes: `ValueTextEquals` switch | No | S | **new: N2** / C8 |
| 14 | `Features/AnthropicMessagesProtocol/AnthropicMessagesRequestDecoder.Parts.cs:13-36,170,233,258,307,440,492` | path strings (`path + "." + property`) built while decoding parts | S5/S6, count_tokens | block (path) / extension (concat) | ~5-15 KB | Yes: build only when an extension/loss is recorded | Extension path only | S | N2 (folded into C8a) |
| 15 | `Features/CopilotResponsesWire/CopilotResponsesRequestEncoder.cs:585`; `Kernel/JsJson/JsJsonWriter.cs:11` | `Stringify` -> `Encoding.UTF8.GetString` of tool arguments, then re-encoded by the writer | S6 (Messages->Responses) tool_use | block | 2x args size (KBs; large for file-write tools) | Yes: a `Canonicalize`-into-buffer + escape-from-UTF-8 writer | No | S | **new: N3** |
| 16 | `Features/CopilotChatWire/CopilotChatRequestEncoder.Messages.cs:340,184`; `Features/CopilotResponsesWire/CopilotResponsesRequestEncoder.cs:605` | `WriteString(writer, Stringify(bytes))`: UTF-8 -> UTF-16 -> UTF-8 | S5/S6 tool calls and raw tool results, count_tokens | block | 2x payload | Yes (as #15) | No | S | N3 |
| 17 | `Features/CopilotChatWire/CopilotChatRequestEncoder.Messages.cs:254`; `Features/CopilotResponsesWire/CopilotResponsesRequestEncoder.cs:539,571` | `$"data:{media.Decode()};base64,{data.Decode()}"` | S5/S6 images and documents | per image/document | base64 x2 UTF-16, twice (decode + interpolation): MBs, LOH | Yes: write prefix + raw base64 bytes into one token | No | S | **new: N3** (highest per-hit cost) |
| 18 | `Features/CopilotMessagesWire/CopilotMessagesRequestEncoder.cs:331-334,350,383` | decode base64 / data URL, slice, re-write | Chat/Responses -> Messages images | per image | as #17 | Yes | No | S | N3 |
| 19 | `Features/CopilotResponsesWire/CopilotResponsesRequestEncoder.Instructions.cs:129-132` (JoinInstructions) | fallback decodes all instructions into `StringBuilder` when any block is not JS-spelled | S6 | req | 0 when raw path holds; else ~2x system prompt, twice | Partly done (`TryWriteRawInstructions`); make the fallback unescape into a pooled buffer sized to the whole token | No | S | new: N3 |
| 20 | `Features/CopilotResponsesWire/CopilotResponsesTranslatedScan.cs:13,19-22,104-106` | re-parses the just-encoded body into a DOM for root keys, model, compaction, vision | S6 | req | ~25-30 KB names + DOM | Yes: the encoder already knows these facts | No | S | C8 (A-to-A) |
| 21 | `Features/CopilotResponsesWire/CopilotResponsesRequestEncoder.cs:116` | `output.WrittenMemory.ToArray()` (not transcoding; noted for context) | S6 | req | ~200 KB | - | - | S | C2 |
| 22 | `Features/CopilotChatWire/CopilotChatRequestEncoder.cs:194,238`; `Features/CopilotResponsesWire/CopilotResponsesRequestEncoder.cs:96,520,653,705,718`; `Features/CopilotResponsesWire/CopilotResponsesRequestEncoder.Tools.cs:30,177` | `Decode()` of effort, builtin tag, user id, source type, encrypted content, summary | S5/S6 | req / block | effort tiny; `encrypted_content`/summary KBs per reasoning turn | Yes for discriminators and pass-through (`WriteTo`) | Only `ParseUserId`, error tag | S | N3 |
| 23 | `Kernel/Conversation/ConversationOpaqueCarrierCodec.cs:41,70-71` (encode `:23-24`) | decodes whole `signature`, splits into 2 substrings | S5/S6 reasoning carriers | per thinking block | several KB x3 | Yes: split on the raw token bytes | No | S | **new: N3** |
| 24 | `Features/CopilotResponsesWire/CopilotResponsesSseDecoder.cs:138,231,251` (`Features/CopilotResponsesWire/CopilotResponsesResponseDecoder.cs:709-740`) | event `type` decoded to string for the switch; each field read rescans the frame | S6 translated stream | event | ~80 B/event | Yes: `ValueTextEquals` to enum | No | S | **new: N4** |
| 25 | `Features/CopilotResponsesWire/CopilotResponsesSseDecoder.cs:442` | `delta.Decode().AsSpan()` only to count whitespace runs | S6 tool argument deltas | event | 2x delta | Yes: run the state machine over the escaped UTF-8 token | No | S | N4 |
| 26 | `Features/CopilotResponsesWire/CopilotResponsesSseDecoder.cs:276,303` | `$"cm1#{enc.Decode()}@{id.Decode()}"` then re-encoded | S6 reasoning | per reasoning item | `encrypted_content` KBs x4 | Yes: concatenate raw token content | No | S | N4 |
| 27 | `Features/CopilotChatWire/CopilotChatSseDecoder.cs:221,226,231,248` | tool id/name decoded when split across frames; args accumulate in `StringBuilder` | S5 tool streams | lane start | small; args KBs | Yes: pooled UTF-8 buffer | No | S | N4 |
| 28 | `Features/CopilotMessagesWire/CopilotMessagesSseDecoder.cs:85-87,146,220,369-377` | frame parsed to DOM (names -> strings), `Text()` decodes every delta then `FromOwned` (re-encoded) | Messages upstream -> Chat/Responses client | event | ~0.5 KB + 2x delta | Yes: `ConversationText.FromToken` like the other decoders | No | S | **new: N4** |
| 29 | `Features/OpenAiChatProtocol/OpenAiChatStreamEncoder.cs:99,101,121,122` | id/model/tool id/name decoded once per stream | translated -> Chat | req / tool | tiny | Yes | No | S | N4 |
| 30 | `Features/OpenAiResponsesProtocol/OpenAiResponsesStreamEncoder.cs:237,357,447` | every text/reasoning/args delta decoded into `StringBuilder` (re-encoded in delta and done events) | translated -> Responses | event | 2x total output text | Partly: delta can pass the token; accumulate UTF-8 | Custom-tool validation only | S | **new: N4** |
| 31 | `Features/OpenAiResponsesProtocol/OpenAiResponsesStreamEncoder.cs:20,55,433,700` | `TextValue` / `ToString(offset,len)` materializes accumulated text per done event | translated -> Responses | block | full text x2 | Yes | No | S | N4 |
| 32 | `Features/OpenAiResponsesProtocol/OpenAiResponsesStreamEncoder.cs:737` | `Encoding.UTF8.GetBytes(eventName)` per emitted event | translated -> Responses | event | ~40 B array | Yes: u8 literals | No | S | N4 |
| 33 | `Kernel/Sse/SseFrameReader.cs:161,164,194,199` | `event:` and `id:` values -> string | every upstream SSE (S4, S6, S7 carry `event:`) | event | S4: 200 x ~60 B = ~12 KB | Yes: intern the known event names by bytes, or keep `ReadOnlyMemory<byte>` | Decoders take `string?`; change signature | S | **new: N4** |
| 34 | `Features/CopilotMessagesWire/CopilotMessagesFrameWriter.cs:118-120`; `Features/CopilotResponsesWire/CopilotResponsesFrameWriter.cs:58,65,112,119` (`WriteText`); `Features/CopilotChatWire/CopilotChatResponseShaper.cs:224` | encodes that event/id string back to UTF-8 | S4, S7 forwarding | event | no alloc, CPU only | Removed by #33 | No | S | N4 |
| 35 | `Features/CopilotResponsesWire/ResponsesFrameScanner.cs:105,197,218,235` | `type`, `status`, `response_id`, `item_id`, item `id` -> strings per frame | S7 passthrough stream | event | ~100-250 B/event | Yes: compare ids by bytes, `type` to enum | Stable id stored once | S | **new: N4** |
| 36 | `Features/CopilotResponsesWire/ResponsesFrameScanner.cs:264,283,304` | `GetString` for name comparison with escaped names or >32 members | S7 frames | rare | small | Yes | No | S | N4 |
| 37 | `Features/CopilotChatWire/CopilotChatStreamProjection.cs:93,169` | `ValueTextEquals(string)` and `WritePropertyName(string)` transcode constant keys on every chunk | S2, S5-shape passthrough | field per chunk (~800 on S2) | 0 alloc; CPU only | Yes: `u8` keys / `JsonEncodedText` | No | S | **new: N4** (cheap win) |
| 38 | `Features/OpenAiResponsesProtocol/OpenAiResponsesRequestScanner.cs:51,66,84,100,106` | interpolated `input[i].content[j]` paths for marks; `:51` and `:84` add removal entries **for every item**, marker or not | S7 | item / part | ~60 B each + list growth | Yes: (int,int) keys | No | S | C3 |
| 39 | `Features/OpenAiResponsesProtocol/OpenAiResponsesRequestScanner.cs:169-175,266,312,323` | `HashSet<string>` root keys and call ids; `GetString(type/call_id)` | S7 | req / item | ~1-2 KB | Partly: byte compare | `model`, root keys used by filters | S | C3 |
| 40 | `Features/OpenAiResponsesProtocol/OpenAiResponsesRequestValidator.cs:325,337`, `Features/OpenAiResponsesProtocol/OpenAiResponsesRequestValidator.Primitives.cs:218,237`; `Kernel/JsonRewrite/JsonRewriteResponsesProducers.cs:54-57,267-269` | enum/discriminator values decoded for comparison | Responses validator, tool normalization | field | S7 ~50 x 40 B | Yes: `ValueTextEquals` | No | S | C3 |
| 41 | `Features/AnthropicMessagesProtocol/AnthropicMessagesRequestValidator.Fields.cs:222,241`; `Features/AnthropicMessagesProtocol/AnthropicMessagesRequestValidator.Blocks.cs:525,539`; `Features/AnthropicMessagesProtocol/AnthropicMessagesRequestValidator.cs:238-240,263,273-275` | enum/literal/tool-name checks decode strings | Messages validator (S3-S6) | field | ~170 x 40 B | Yes: `ValueTextEquals` | `tool_choice.name` cross-check can byte-compare | S | C1 |
| 42 | `Features/AnthropicMessagesProtocol/AnthropicMessagesRequestFacts.cs:241` | `Encoding.UTF8.GetString(raw output_format)` stored as a string fact, later re-encoded | deprecated `output_format` upgrade | req (legacy only) | schema size x2 | Yes: store bytes in `RequestFacts` | No | S | C7 / N2 |
| 43 | `Features/OpenAiChatProtocol/OpenAiChatRequestValidator.Messages.cs:55,140,176,253,275,308,323,385` | role/type/detail decoded | S1/S2, Chat | msg / part | S1 <1 KB; long histories more | Yes | No | S | **new: N2** |
| 44 | `Features/OpenAiChatProtocol/OpenAiChatRequestDecoder.cs:84,183,202,306-382,474,519,703` | all content text, image URLs, base64 and arguments -> string -> `FromOwned` -> re-encoded | translated Chat -> Responses/Messages | msg / block | 2x body + re-encode | Yes: IR already supports borrowed tokens (`ConversationText.FromToken`) | No | S | **new: N2** / C8 |
| 45 | `Features/OpenAiResponsesProtocol/OpenAiResponsesRequestDecoder*.cs` (`Features/OpenAiResponsesProtocol/OpenAiResponsesRequestDecoder.Items.Calls.cs:30,90`; `Features/OpenAiResponsesProtocol/OpenAiResponsesRequestDecoder.Items.cs:144,210,492,537,604`; `Features/OpenAiResponsesProtocol/OpenAiResponsesRequestDecoder.Turns.cs:90-113`) | same pattern; arguments are `GetString` from bytes **and** kept as bytes | translated Responses -> Chat/Messages | msg / block | 2x body | Yes | Custom-tool validation only | S | **new: N2** |
| 46 | `Features/OpenAiChatProtocol/OpenAiChatResponseEncoder.cs:91,94,98,152-153` | `text = text + part.Decode()` then serialized; args `Stringify` | translated non-stream -> Chat | block | 2x output, O(n^2) over blocks | Yes | No | S | new: N3 |
| 47 | `Features/OpenAiResponsesProtocol/OpenAiResponsesResponseEncoder.cs:312-394` (`:342`) | all output parts decoded to a DTO, then serialized | translated non-stream -> Responses | block | 2x output | Yes | No | S | N3 |
| 48 | `Features/CopilotMessagesWire/CopilotMessagesResponseDecoder.cs:45,210,242,274,285,305` | DOM + decode + `StringBuilder` of response text | translated non-stream from Messages | block | 2x output | Yes | No | S | N3 |
| 49 | `Features/CopilotChatWire/CopilotChatResponseDecoder.cs:194-210,285,316-344` | URL/media substring; arguments decode -> canonicalize (`EncodeJsonInput` re-encodes) | S5-shape non-stream | tool call | 2x args | Yes: unescape into a byte buffer (`CopyString(Span<byte>)`) | No | S | N3 |
| 50 | `Features/CopilotResponsesWire/CopilotResponsesResponseDecoder.cs:334,567,574` | carrier interpolation; `Canonicalize(string)`; `$"{{\"arguments\":...}}"` | translated non-stream from Responses | item | 2x payload | Yes | No | S | N3 |
| 51 | `Features/ResponsesEmulator/*`, `Features/GenerativePipeline/GenerativePipelineRunner.Planning.cs:147`, `Features/GenerativePipeline/GenerativePipelineRunner.Streams.cs:196-200` | `JsonNode` round trip: `ToJsonString()` + `Encoding.UTF8.GetBytes` (also a `Features/ResponsesEmulator/ResponsesEmulatorTokenCounter.cs:16` `Stringify`) | Responses official emulator (off by default) | req | 3-4x body | Yes: `JsonSerializer.SerializeToUtf8Bytes` / `Utf8JsonWriter`; `GetBytes(ToJsonString())` is a pure waste | No | S (opt-in) | **new: N5** |
| 52 | `Features/CopilotResponsesWire/ResponsesStreamFramePipeline.cs:81-109` | same `JsonNode` + `ToJsonString` per frame | emulator streams | event | 3x frame | Yes | No | S (opt-in) | N5 |
| 53 | `Features/MessagesCountTokens/TokenCounter.cs:154,183,205,240,270,306,330-410` and `Kernel/JsJson/JsJsonWriter.cs:11` | all text decoded; `$"{name}:{text}"`; `Stringify` of calls/schemas | count_tokens | field | 2-3x body | Partly: `Tokenizer.EncodeToIds` takes chars; decode into pooled `char` spans instead of strings, which also needs row 65 | **Yes, chars** (not strings) | S | **new: N6** |
| 54 | `Features/MessagesCountTokens/MessagesCountTokensHandler.cs:145,204-205` | decode -> IR -> Chat encode -> DOM parse -> tokens | count_tokens | req | body transcoded ~3 times | Yes: count from the first parse | No | S | N6 / C8 |
| 55 | `Features/CopilotRequestHeaders/InitiatorResolution.cs:29`; `Features/UpstreamDispatch/UpstreamDispatcher.cs:187,348`; `Features/RequestCorrelation/RequestCorrelation.cs:16`; `Features/CopilotRequestHeaders/M365Headers.cs:36-37` | `Guid.NewGuid().ToString()` | all requests | req (1-3) | ~100 B each | No useful one: `HttpHeaders` takes `string` | **Yes** | S | keep |
| 56 | `Features/CopilotRequestHeaders/CopilotHeaders.cs:26`; `Features/CopilotRequestHeaders/CopilotRequestContext.cs:45`; `Features/CopilotRequestHeaders/InitiatorResolution.cs:35-52,142-155` | `"Bearer " + token`; `StringValues.ToString()`; per-request `Dictionary<string,string>`; `anthropic-beta` Split/Trim/Join. `Kernel/JsonRewrite/JsonStreamRewriter.cs:85` also calls `JsonRewriteEngine.CopyHeaders` (`Kernel/JsonRewrite/JsonRewriteEngine.cs:41-45`), but production callers pass no headers, so it returns `null` and copies nothing today | all requests | req | ~0.5-1.5 KB | Bearer can be cached per lease | **Yes** (header APIs) | S | **new: N7** (cache bearer value) |
| 57 | `Features/UpstreamDispatch/UpstreamDispatcher.cs:742,748` | `MediaTypeHeaderValue.Parse` of a constant media type per attempt | all requests | attempt | ~150 B | Cache/clone or `TryAddWithoutValidation` | Yes | S | N7 |
| 58 | `Features/AnthropicMessagesProtocol/AnthropicMessagesRequestValidator.cs:104` (+Responses twin) | `contentType[..semicolon].Trim()` | all requests | req | ~60 B | `AsSpan().Trim()` | No | S | C1/C3 |
| 59 | `Features/ModelResolution/ModelProfile.cs:21`, `Features/ModelResolution/CopilotModelQuirks.cs:82`, `Features/ModelCatalog/ModelCatalog.cs:180` (`Replace`) | `JsonElement.GetString()` of the catalog model id on every access; `Normalize` per miss | all requests | 1-4 per request | ~50 B each | Materialize once when the catalog loads | Yes (dictionary keys), but cacheable | S | **new: N7** |
| 60 | `Features/RequestConsoleLog/RequestConsoleLogWriter.cs:57-94`, `Features/RequestActivity/RequestActivityStore.cs:621`, `Features/RequestConsoleLog/RecoveryEventLog.cs:53-123` | interpolated log lines | logging | req (request line) / event | ~300 B-1 KB | Logging takes strings | Yes | **E/log** | keep |
| 61 | `Features/AnthropicMessagesProtocol/AnthropicErrorEncoder.cs:56`, `Kernel/ProxyErrors/ProxyErrorMapping.cs:47,124-132`, `Features/UpstreamDispatch/UpstreamFailureException.cs:138,189,211`, `Features/UpstreamDispatch/UpstreamDispatcher.Failure.cs:51-57`, `Features/RequestActivity/RequestErrorSanitizer.Exceptions.cs:103-143` | error bodies as string / `JsonDocument` | errors | failure only | body size | Possible | Yes | **E** | keep |
| 62 | `Kernel/JsJson/JsJsonString.cs:28,60,92`, `Kernel/JsonRewrite/JsonWireString.cs:20-58`, `Features/CopilotResponsesWire/ResponsesStreamFramePipeline.cs:125`, `Features/CopilotChatWire/CopilotChatResponseFields.cs:23` | lone-surrogate and invalid-UTF-8 fallbacks | rare | hostile input | payload size | Not worth it | n/a | E-like | keep |
| 63 | `Features/Embeddings/*`, `Features/ImagesGenerations/*`, `Features/ImagesEdits/ImagesMultipartCodec.cs:99-131,252`, `Features/Decisions/DecisionsRequestValidator.cs:231-618`, `Features/CopilotSystemOneWire/DecisionRequestMap.cs:93-239`, response `ContentType?.ToString()` (`Features/Embeddings/EmbeddingsHandler.cs:110`, `Features/ImagesGenerations/ImagesHandler.cs:208`, `Features/SystemOne/SystemOneHandler.cs:139`) | prompt/input strings materialized for length checks; multipart name/type encode; decision text built as `string` | secondary endpoints (not S1-S7) | req / field | input size; images edits: multipart text parts | Yes for checks | Mostly no | S | **new: N8** (low priority) |
| 64 | `Kernel/JsonRewrite/JsonRewriteNode.cs:264,165-171` | `TryDecodeScalar` turns every number read by `TryGetNumber` into a string (`Encoding.UTF8.GetString(reader.ValueSpan)`), then `double.TryParse`; callers include Messages facts (`Features/AnthropicMessagesProtocol/AnthropicMessagesRequestFacts.cs:208,214-217`), validators and `IsTruthy` (`:187`) | every request with numeric fields (S1-S7) | numeric field, per read (no cache) | S3 ~1 number, S7 ~25; ~30-40 B each | Yes: `double.TryParse` (or `Utf8Parser.TryParse`, whose accepted formats must be checked for parity) on the UTF-8 bytes | No | S | C8a |
| 65 | `Features/MessagesCountTokens/TiktokenPreTokenizer.cs:33-34` | `PreTokenize(ReadOnlySpan<char>)` does `new string(text)` before splitting | count_tokens | per span-based tokenizer call (not verified whether the library takes this overload for today's string input) | 2x the text passed | Yes: make `Split` work on a span | No, if `Split` takes a span | S | C8e |

Also checked and already byte-level (no action): `CopilotMessagesFrameWriter`/`CopilotResponsesFrameWriter`
data lines, `CopilotChatSseDecoder` text/reasoning deltas (`ConversationText.FromToken`),
`ConversationText.WriteTo`, `CopilotResponsesResponseDecoder` root walk (`ValueTextEquals u8`),
`AnthropicMessagesStreamEncoder`, `ResponsesStreamIdentityPatch` no-drift path,
`OverloadFallbackModelDisclosure` (`IndexOf "model"u8` gate), `JsonRewriteStream.SubtreeSkip` probes.

`JsonNode` / `JsonSerializer`: on S1-S7 none is used; `JsonNode` appears only in the emulator
(rows 51-52). `JsonSerializer.DeserializeAsync` in `Features/ModelCatalog/GitHubModelCatalogSource.cs:40` is catalog load,
not per request (but keeps ids as `JsonElement`, row 59).

## Per-path details

| Path | Main transcoding rows | Notes (est.) |
|---|---|---|
| S1/S2 Chat passthrough | 3, 37, 43, 55-57, 59 | Request is tiny; non-stream response parses a DOM (`Features/CopilotChatWire/CopilotChatResponseShaper.cs` `TryShapeNonStream`, row 3 applies). S2: CPU only per chunk (37). |
| S3/S4 Messages passthrough | 1-4, 6-11, 33-34, 41 | Property names (3) and discriminators (9, 41) are the fixture-visible cost, about 40 KB. Rows 1, 2, 10 dominate on escaped real prompts. S4 adds ~12 KB of `event:` strings per stream. |
| S5 Messages -> Chat | 1-3, 9, 11-14, 16, 17, 23, 27 | Request is scanned by validator DOM + facts + IR decoder: names allocated twice (3, 13). |
| S6 Messages -> Responses | as S5 plus 15, 19-22, 24-26 | Adds a third name materialization (20). |
| S7 Responses passthrough | 3-8, 35, 38-40 | Lane 0's 156 KB marker cost = rows 4, 5, 8 together (same 15.5 KB string decoded and re-encoded several times). |
| count_tokens | 12-14, 53, 54 | Full translate + second DOM parse + per-field strings. |
| Translated Chat/Responses cells | 18, 28-31, 44-50 | No bench scenario covers them; cost scales with body and output. |
| Errors/logging | 60-62 | Acceptable by the owner principle. |

## Lane mapping

| Lane | Rows | Comment |
|---|---|---|
| C1 (Messages validator) | 41, 58 | C1's stated scope is paths/closures/issue lists. Byte comparisons for enums/literals are a natural addition; `MessageTokens` etc. are not C1. |
| C3 (Responses scanner/validator/normalization/marker) | 5, 38, 39, 40, 58; shares 4, 8 | C3's contract already requires JS UTF-16 trim semantics: a UTF-8 `Strip` must keep unpaired-surrogate behaviour. |
| C4 (parser) - not in the task's list but in goal 0025 | 3, part of 9 | C4 covers names, not values. |
| C7 (S3 rewrite/marker) | 4, 6, 7, 8, 10, 42 | 6, 7, 10 are not marker strings; check they are inside C7's `RewriteInto` scope (they are, by call path). |
| C8 (tape / A-to-A / no-op) | 7, 14, 20, 54, 64 (C8a), 65 (C8e) | Piece names come from the goal 0025 C8 revision (PR #94). |
| C2 | 21 | Buffers, not transcoding. |
| **Outside: N1** Messages marker/prefix probes on raw bytes | 1, 2, 12 | Highest-risk item; small change, ASCII probes with the existing `\u` rule. Could be folded into C7 if the owner widens "marker/string rewrite" to the facts scan and decoder. |
| **Unassigned** | 11 | Gap: N1 covers rows 1, 2 and 12, and no C8 piece names row 11. It fits N1 or C8a; the owner decides. |
| **N2** inbound decoders and discriminators by `ValueTextEquals` | 9, 13, 14, 43-45 | Rows 9, 13, 14 are folded into C8a; rows 43-45 into C8b. |
| **N3** translated encoders: UTF-8 splice for JSON-in-string, data URLs, carriers | 15-19, 22, 23, 46-50 | Needs a UTF-8 -> JS-escaped writer (`WriteQuoted` is char-based today). |
| **N4** SSE decode/encode without strings | 24-37 | |
| **N5** emulator `JsonNode` round trips | 51, 52 | Opt-in feature; low priority. |
| **N6** count_tokens | 53, 54 | |
| **N7** per-request header/model-id caching | 56, 57, 59 | Small, cheap. |
| **N8** secondary endpoints | 63 | Low. |

## Guard proposal

Recommendation: a **new candidate (G1)**, landed before or with the first transcoding fix; not part of
this audit. It should not be a text scan, and a ban-list analyzer alone cannot see frequency or size.

**What exists.** `tests/Ghcp.CodecTests` already has allocation tests with
`GC.GetAllocatedBytesForCurrentThread` after warm-up (`tests/Ghcp.CodecTests/ResponsesInstructionsTests.cs:129-141`), runs
under JIT and `test --aot`; benchmarks carry `[MemoryDiagnoser]`; `.harness/analyzers` has Roslyn
operation-based rules (`.harness/analyzers/BannedRules.fs`, `scrape-guard`) and `.harness` has ratchet files
(`loc-ratchet.txt`).

**Primary: allocation-budget test (measurement).**
- Where: `tests/Ghcp.CodecTests/TranscodingBudgetTests.cs`, budgets in
  `tests/Ghcp.CodecTests/Fixtures/TranscodingBudget/budgets.json`.
- What is measured: the synchronous CPU stages only (validate -> facts/scan -> plan -> rewrite or
  decode+encode; for streams, frame decode -> encode over the whole fixture SSE), on one thread,
  after warm-up, averaged over N iterations with `GetAllocatedBytesForCurrentThread`. No sleeps,
  sockets or host.
- Why not count `string` objects directly: an exact count needs `GC/AllocationTick` (sampled, about
  every 100 KB) or runtime object-allocation events that are not dependable under Native AOT. Bytes
  are exact and deterministic. Transcoding is isolated by **scaling**: run each scenario twice, with
  the fixture and with a generated variant whose text payloads are 4x longer **and escaped** (`\n`,
  `\"`, non-ASCII). Assert `(alloc_large - alloc_small) / added_utf8_bytes <= k`. A byte-level path
  gives k near 0 (pooled buffers) or 1 (one owned UTF-8 copy); one decode to string adds about 2.0.
  This catches rows 1, 2, 5, 12, 15-17 which the current fixtures cannot.
- Second assertion: absolute bytes per scenario, which catches small per-field strings (names,
  discriminators).
- Scenarios: S1-S7 requests, S2/S4/S5/S6/S7 streams, count_tokens, one image request.
- Budgets: measure the base head in both JIT and AOT; set
  `budget = ceil(max(jit, aot) * 1.05)` per row and `k = measured_k + 0.25`. Each lane that wins
  lowers its rows in the same PR (ratchet: a value may only go down; raising one needs a stated
  reason in the PR). No number is proposed now because nothing was measured.
- Planted regression (must-fail): a test-only stage wrapper that adds
  `Encoding.UTF8.GetString(textSpan)` to the S3 stage must exceed both `k` and the absolute budget;
  the test asserts the guard reports failure. For the PR evidence, additionally plant the decode in
  product code once and show the red run.
- Diagnostics: on failure print scenario, stage, bytes and slope, so the stage is identified.

**Secondary (optional): analyzer ratchet.** A Roslyn operation rule over hot-path slices that counts
invocations of `Utf8JsonReader.GetString`, `JsonElement.GetString`, `Encoding.GetString/GetBytes`,
`JsonRewriteNode.TryGetString`, `ConversationText.Decode`, and interpolations outside `throw`
expressions, per file, against a ratchet file like `loc-ratchet.txt`. It names the new line at review
time; the allocation test remains the authority. Wrappers must be in the symbol list, or they hide
calls.

**Limits of the guard.** Allocation tests do not see CPU-only transcoding (rows 34, 37) or pooled
`char` buffers; those stay with benchmarks and the analyzer. Async and Kestrel allocations are out of
scope by design.

## Unknowns / limits

- Nothing measured. Byte figures are arithmetic on fixture shapes; ranks can change with a profile.
  Suggested first check (after C7 releases the host): an S3 variant with an escaped 128 KB system
  prompt through `S3RequestValidate` to confirm rows 1-2.
- The escape frequency of real Claude Code traffic is an assumption; no corpus file was opened.
- Read in full or near full: parser, stream rewriter, marker code, wire strings, Messages facts,
  Responses scanner and frame scanner, SSE reader. Decoders, response encoders, secondary endpoints
  and Decisions/SystemOne were mostly checked by search plus excerpts, so rows 44-50 and 63 are
  grouped and may omit individual calls.
- Out of scope and not audited: `Dashboard*`, auth/config/import/CLI slices, token exchange, model
  catalog load, Platform code (not per generation request).
- Whether `HttpClient`/Kestrel header encoding transcodes internally was not examined (framework).
