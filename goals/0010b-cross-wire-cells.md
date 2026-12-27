# 0010b - Cross-wire cells: Chat to Responses/Messages, Responses to Messages, Messages wire translated tier

Status: Done (PR #45, 2026-12-27; contract lane r3 READY; owner waived the 12 h rule for 0010b as one contract at **22.0 h**,
band **20-26 h**, 0009/0010a precedent; do not split). The Size section records the dated owner waiver; the stop
clause ("If the goal overruns, stop and report") stays in force. The rest of this file is the final contract body.

Prerequisites, stated as they are today.

- **0009 is merged on `main` (`fa372972`, PR #34); 0010a is merged on `main` (`2de43cb9`, PR #39); 0013a is merged on
  `main` (`66f342b1`, PR #38).** Verified 2026-12-26 on `2de43cb9` and re-pinned on `66f342b1`; merged goals on
  `main` include 0009, 0010a and 0013a. No stacking.
- **Base for implementation:** `main` at or after `66f342b1`. The 0009 surface 0010b edits is listed in scope B:
  `CopilotResponsesRequestEncoder` (`parallel_tool_calls` at `:103`; `WriteFunctionTool` strict at
  `Tools.cs:47-50`; `WriteTurn` role switch at `:185-199`; `WriteTextFormat` at `OutputFormat.cs:9-35`) and the
  target-aware `CopilotResponsesResponseDecoder`/`CopilotResponsesSseDecoder` rules (stop map, refusal parts/deltas,
  usage). The 0009 fixture set stays byte-identical (verified on `2de43cb9`: 421 files under
  `tests/Ghcp.CodecTests/Fixtures/MessagesToResponses`; 43 `.out.responses.json` carry
  `"parallel_tool_calls": true`; `ignored-fields-counted.effects.json` carries
  `"lossy_field_ignored:tools[*].strict": 2`; 0009 `text-and-refusal` expects `"AB"`, `usage-cache-split` expects
  `input_tokens = 60 = 100 - 40`, `incomplete-content-filter` expects `end_turn`). Messages -> Responses leaves
  `ParallelToolCalls` null, `StrictCarried` false, never emits Developer/JsonObjectFormat, and 0009 call sites omit
  the decoder target parameter (default `AnthropicMessages`), so the scope B edits keep every 0009 byte and effect
  unchanged.
- **0010a surface consumed (verified on `2de43cb9`; anchors re-pinned on `66f342b1`):** `WireSelectionOptions` (`WireSelectionOptions.cs:4`,
  `ResponsesChatCompletionsFallback = false`; 0010b adds `DisableCrossWireReach = false`); `WireSelector.Select`
  3-arg/4-arg (`WireSelector.cs:13-87`, Chat branch
  `:32-35`, Responses ladder `:61-81`); `OpenAiResponsesAdapter` (`OpenAiResponsesAdapter.cs:9-53`: `Validate`,
  `ValidateSchema`, `Decode`, `EncodeResponse`, `CreateStreamEncoder`) and `OpenAiResponsesBridgeDecoded`
  (`Request`, `Context`, `Effects`), `OpenAiResponsesBridgeContext` (`OpenAiResponsesBridgeContext.cs`; tool map,
  echo, parallel/tool-choice context, effective max output tokens, output char limit), `OpenAiResponsesEcho`,
  `OpenAiResponsesRequestDecoder` (`OpenAiResponsesRequestDecoder.cs:38-152`, `ValidateModelCapabilities` `:580-611`),
  `OpenAiResponsesResponseEncoder`/`OpenAiResponsesStreamEncoder`; `CopilotChatRequestEncoder` (IR-driven:
  `parallel_tool_calls` when non-null, `StrictCarried` strict at `:117-120`, `response_format` from IR,
  `developer` role); `CopilotChatBridgeDecoder`/`CopilotChatSseDecoder` (`CopilotChatBridgeDecoder.State.cs:11-22`
  finish map, `:99-149` usage, `CopilotChatBridgeDecoder.cs:173-177` usage capture); `ResponsesShapingOptions`
  (`Kernel/Wire/ResponsesShapingOptions.cs:4`); `GenerationOutput.TranslatedResponsesBridge`
  (`GenerativePipelineRunner.cs:641-647`); `ResponsesChatBridgeRequest` (`ResponsesChatBridgeRequest.cs`).
  `OpenAiResponsesProtocol` slice edge exists (`OpenAiResponsesProtocol -> ModelResolution`). No new
  `IInboundConversationAdapter` / `IOutboundConversationWire` implementation is added: the count stays 3 + 3.
- **What 0010b adds on top:** `WireSelectionOptions.DisableCrossWireReach` (default false, so `default(T)` is reach
  on) and the three cross-wire selector branches; Chat client `OpenAiChatRequestDecoder`, `OpenAiChatResponseEncoder`,
  `OpenAiChatStreamEncoder` and `OpenAiChatResponseContext`; Messages wire `CopilotMessagesRequestEncoder`,
  `CopilotMessagesResponseDecoder`, `CopilotMessagesSseDecoder`; the `CopilotMessagesAdapter` entry points; the
  scope B 0009 request-encoder edits (parallel, strict, Developer role, `json_object`) and target-aware 0009 response
  decoder/SSE rules (content_filter/failed/refusal/usage); stop/reasoning/usage extensions to 0010a's Responses
  response/stream encoders; the
  `OpenAiResponsesRequestDecoder` Messages target for `Responses -> Messages`; `ResponsesMessagesRequest` in
  `GenerativePipeline`; `GenerationOutput` values `TranslatedChatResponses`, `TranslatedChatMessages`,
  `TranslatedResponsesMessages`; and `OpenAiChatRequestDecoder` target-aware Rejection of stop/remote images.
  `FunctionTool.Namespace` is **not** added: the alias namespace/name map stays in `OpenAiResponsesBridgeContext`;
  the `tool-namespace-alias` row reads the alias in `OpenAiResponsesRequestDecoder`/`OpenAiResponsesResponseEncoder`
  through that context, not an IR member.
- **Harness-restraint pattern.** 0010b owns `artifacts/counts/0010b` and
  `docs/evidence/0010b-cross-wire-cells/probes/`. It adds no `evidence-clauses` receipt, no `--goal` parameter, no
  new guard, no new package, and edits no 0007a/0007c/0007d/0009/0010a evidence file, threshold file, filter constant
  or self-test name except the named 0010b generator-delta re-record of the selection oracle and its 0010a probe
  files (`generate-responses-bridge.ts`, its manifest, `.out.txt`, `generators.check.json`, and the 0010a evidence
  note; section H).
- **Base/gate environment.** Local gate requires `NuGetAudit=false` in the environment on this host and `CI` unset for
  `gate`/`self-test`; `DOTNET_CLI_TELEMETRY_OPTOUT=1`, `TESTINGPLATFORM_TELEMETRY_OPTOUT=1`.

## Why

ghc-proxy serves 6 of 9 client-protocol x upstream-wire combinations (`docs/design/canonical-ir.md:12`). 0010a closed the
opt-in Responses -> Chat bridge; the three remaining cells are ghcp-only (delta D6 `cross-wire-reach`,
`docs/design/parity-matrix.md:185`): Chat -> Responses-only, Chat -> Messages-only, and Responses -> Messages-only.
0010b serves all three by default under the ghcp-only `crossWireReach` key (default true; `false` restores pre-0010
behavior), so all nine cells are served. It adds the Chat client decoder/response/stream encoders that
`OpenAiChatProtocol` lacks and the Messages-wire IR translated tier (request encoder, response decoder, SSE decoder)
that 0009 left out, plus the usage mapping matrix `CrossWireUsage`.

## Starting point (verified on `main` `66f342b1`, after 0013a; 0009/0010a surface verified on `2de43cb9`)

- **WireSelector** (`WireSelector.cs:13-87`): `OpenAiChat` is always passthrough-patched `CopilotChat` (`:32-35`);
  image-only 400 precedes it (`:27-30`). `SelectResponses` (`:61-81`): unresolved 400, `/responses` passthrough,
  `ResponsesChatCompletionsFallback && /chat/completions` translated Chat, else 400. No Chat or Responses ->
  `CopilotMessages` branch exists.
- **Config.** `responsesChatCompletionsFallback` is applied: registry owner `"0010a"`
  (`GhcpConfigKeyRegistry.cs:103`, binding `:65`), `GhcpConfigFile` `:37,40`, `GhcpRuntimeOptions.cs:61`,
  `StartCommand.cs:403`, `GhcpApplication.cs:87-89,97-101`. `GhcpConfigResilienceTests.cs:205,247` already has the
  JSON and `Check` row. `crossWireReach` does not exist yet.
- **Runner.** `GenerativePipelineRunner.Prepare` (`GenerativePipelineRunner.cs:341-441`) calls
  `WireSelector.Select(..., new WireSelectionOptions(_responsesChatCompletionsFallback))` at `:349-353`; Chat always
  takes `ChatWire.BuildPassthrough` at `:356-371` (call at `:362`); Messages translated branch `:378-385`; Responses
  bridge branch `:406-428`. `GenerationOutput` is `Passthrough`, `TranslatedMessages`,
  `TranslatedMessagesResponses`, `TranslatedResponsesBridge` (`:641-647`).
  `FindFallbackTarget(ModelResolver, sourceModel, request, selection)`
  (`Fallback.cs:18-23`) passes options only for a translated Responses bridge source (`:44-58`); Chat overload has no
  selection check (`OverloadFallbackEligibility.cs:12-21`), translated Responses overload accepts only
  `sourceWire == CopilotChat` (`:83-109`). `TryDispatchFallbackAsync(PipelineActiveRuntime active, request, target,
  ...)` (`Fallback.cs:63-74`) re-prepares the target through `Prepare` (`:80`); the runner passes `active` and
  `plan.Selection` is already in scope at the call (`GenerativePipelineRunner.cs:188-204`), which is why scope A pins
  a reach-off target prepare for a passthrough Chat source (scope A, H4).
- **Inbound codecs.** `OpenAiChatProtocol` has validator/scanner/facts and `OpenAiChatAdapter` with only `Validate`
  (`OpenAiChatAdapter.cs:1-11`); no IR decoder, no response/stream encoder. `OpenAiResponsesProtocol` has the 0010a
  decoder and response/stream encoders (they handle text, refusal, tool calls, phase, usage; they do **not** emit
  Responses `reasoning` items from `ReasoningPart`/`ReasoningDelta`/`PartStarted(Reasoning)` and their terminal switch
  covers `EndTurn`/`ToolUse`/`MaxTokens`/`ContentFilter`/`Failed`/`Unmapped` only;
  `OpenAiResponsesResponseEncoder.cs:269-294`, `OpenAiResponsesStreamEncoder.cs:339-370`). `AnthropicMessagesProtocol`
  has 0009's `AnthropicMessagesRequestDecoder`/response/stream encoders.
- **Outbound codecs.** `CopilotResponsesWire`: `CopilotResponsesRequestEncoder.cs:103` writes
  `parallel_tool_calls: true`; `Tools.cs:47-50` counts+drops `tool.Strict`; `WriteTurn` switch `:185-199` handles only
  System/Assistant/User/Tool (`Developer` throws). 0009 `CopilotResponsesResponseDecoder`/`SseDecoder` exist for
  Messages client. `CopilotChatWire` has `CopilotChatRequestEncoder`, `CopilotChatResponseDecoder`,
  `CopilotChatSseDecoder`, `CopilotChatBridgeDecoder` (with refusal/phase parsing), `CopilotChatResponseFields`/
  `CopilotChatResponseShaper`. `CopilotMessagesWire` has only `CopilotMessagesPatchPlan`
  (`BuildMessagesHeaders` at `CopilotMessagesPatchPlan.cs:299`, clamp op 7 at `:274-283`) and a 22-line
  `CopilotMessagesAdapter` with only `BuildPassthrough` (`CopilotMessagesAdapter.cs:1-22`); no request encoder, no
  response decoder, no SSE decoder.
- **IR** (`src/Ghcp/Kernel/Conversation/`): 0010a added `ConversationRole.Developer`, `ConversationPart.RefusalPart`,
  `ToolCallPart.Namespace`/`ArgumentsText`, `ConversationRequest.ParallelToolCalls`, `ConversationTurn.Phase`/
  `Response.Phase`, `ConversationStreamEvent.Created`, `RefusalDeltaEvent`, `PhaseChangedEvent`,
  `ConversationStreamPartKind.Refusal`, `FunctionTool.StrictCarried`. `ConversationUnsupportedFeature` still has only
  `OutputFormat`, `ServiceTier`, `BuiltinTool`, `InlineToolDefinition`, `StopSequences`.
- **Redirected 0010a pins.** `ThreeByThreeMatrixTests.cs:77` (3-arg), `:82` (`new WireSelectionOptions(true)`);
  `BridgeSelectionConfigTests.cs` (5 cases stay green); `WireSelectorTests.cs:155-161`
  `MessagesOnlyCatalogModelDoesNotSwitchChatClientToAnotherWire` (3-arg, currently passthrough Chat);
  `CopilotResponsesWireRequestTests.cs:53-56` (3-arg on 0008 `messages-only.*` oracle 400);
  `ResponsesParityTests.cs:590-630` loops `claude-sonnet-5` + `claude-sonnet-4.5` expecting 400.
- **Fixtures/mock/smoke.** `Fixtures/ResponsesChatBridge/selection.oracle.json` is 0010a-owned and sha-claimed at
  `docs/evidence/0010a-responses-chat-bridge/probes/generate-responses-bridge.manifest.json:4132`; its six
  cross-wire cells pin 0010a state. Mock catalogue (`MockEndpointMap.cs:57-64`): `claude-sonnet-5` chat-only,
  `claude-sonnet-4.5` messages-only, `claude-haiku-4.5` chat+messages, `gpt-4.1`/`grok-4.5`/`mock-responses-only`
  responses-only, `mock-chat-responses` chat+responses, `claude-opus-5.5` all three. `/responses` keys streaming off
  model (`MockEndpointMap.Responses.cs:56-64`: `mock-responses-only`/`mock-chat-responses` -> S6, else S7); `/v1/messages`
  serves S4 stream / S3 non-stream for every model (`MockEndpointMap.cs:572-576`), so no model-keyed Messages branch is
  needed (see section F). `SmokeChat.fs:275-350` has the 0010a `responses-chat-bridge` case; `ci.yml:191-194` has the
  0010a capture step, followed by the 0013a step at `:195-198`. `NamingGuard.fs:245-253` `crossSliceFixtures`;
  `HostFixture.cs:103,127,198,233` `responsesChatCompletionsFallback`; `HostTestTimeoutPolicyTests.cs:19-47`
  `OtherChangedTests`.

## Reference map (pinned `66f342b1`; 0009/0010a surface verified on `2de43cb9`; ghc-proxy `ee0b3d56`, `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f`)

No ghc-proxy cell exists for Chat -> Responses, Chat -> Messages or Responses -> Messages, and ghc-proxy has no
`crossWireReach` key (`src/lib/config.ts:47`, `src/state/config-store.ts:16-18`: only
`responsesChatCompletionsFallback`, default false). 0010b fixtures are hand-authored / derived from the analogous
reference modules and the existing ghcp 0009/0010a fixtures; there is no ghc-proxy oracle generator. The analogous
reference modules (read-only checkout `Q:/.tools/temp/ghc-proxy-ee0b3d56`, clean at that commit, read 2026-12-26):

| Reference file | Lines | Used for |
|---|---|---|
| `src/adapters/openai-chat-adapter.ts` | 220 | Chat client protocol shapes, stop reasons, legacy fields |
| `src/translator/anthropic/openai-normalizer.ts` | 131 | Chat message normalization/upgrade semantics |
| `src/translator/anthropic/openai-anthropic-mapper.ts` | 62 | Chat <-> Messages block/tool mapping |
| `src/adapters/anthropic-messages-adapter.ts` | 337 | Messages wire request/response shapes and headers |
| `src/core/capi/plan-builder.ts` | 348 | Messages `max_tokens` default/clamp and thinking/effort shaping |
| `src/translator/anthropic/anthropic-normalizer.ts` | 260 | Messages request normalization |
| `src/translator/anthropic/anthropic-stream-transducer.ts` | 412 | Messages SSE event set and stream state |

**Repo map pinned on `66f342b1` (line anchors re-verified 2026-12-26 after the 0013a merge):**

- `src/Ghcp/Features/WireSelection/WireSelector.cs:13-87`; `WireSelectionOptions.cs:4`.
- `src/Ghcp/Features/GhcpConfiguration/GhcpConfigKeyRegistry.cs:65,103`; `GhcpConfigFile.cs:37,40`;
  `GhcpRuntimeOptions.cs:61`; `GhcpConfiguration/GhcpOptionsResolver.cs` (returns `GhcpOptions.File`);
  `StartCommand/StartCommand.cs:403`; `Hosting/GhcpApplication.cs:87-89,97-101`;
  `Kernel/Wire/ResponsesShapingOptions.cs:4`.
- `src/Ghcp/Features/GenerativePipeline/GenerativePipelineRunner.cs:341-441,641-647`;
  `GenerativePipelineRunner.Fallback.cs:18-23,44-58,63-74`; `GenerativePipelineRunner.Streams.cs:24-110`;
  `ResponsesChatBridgeRequest.cs`; `OverloadFallbackEligibility.cs:12-21,26-64,66-77,83-109`.
- `src/Ghcp/Features/OpenAiResponsesProtocol/OpenAiResponsesAdapter.cs:9-53`;
  `OpenAiResponsesRequestDecoder.cs:38-152,405-414,580-611`; `OpenAiResponsesRequestDecoder.Items.cs:318,524-547`;
  `OpenAiResponsesResponseEncoder.cs:269-294,301-311,405-475`; `OpenAiResponsesStreamEncoder.cs:61-127,129-173,
  339-370`; `OpenAiResponsesBridgeContext.cs`; `OpenAiResponsesBridgeDecoded.cs`; `OpenAiResponsesEcho.cs`.
- `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatAdapter.cs:1-11`; `OpenAiChatRequestValidator*.cs`;
  `OpenAiChatRequestFacts.cs`; `OpenAiErrorEncoder.cs`.
- `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesRequestEncoder.cs:103,126-129,137-147,179-261,292-430,589-639`;
  `CopilotResponsesRequestEncoder.Tools.cs:42-63,180-215`; `CopilotResponsesResponseDecoder.cs:22-40,83-134,256-323`;
  `CopilotResponsesSseDecoder.cs:20-30,135-139,162-175,418-423`; `CopilotResponsesAdapter.cs`.
- `src/Ghcp/Features/CopilotChatWire/CopilotChatRequestEncoder.cs:9-127`; `CopilotChatBridgeDecoder.State.cs:11-22,
  99-149`; `CopilotChatBridgeDecoder.cs:173-177,535-555`; `CopilotChatResponseFields.cs`;
  `CopilotChatResponseShaper.cs`; `CopilotChatEncodedRequest.cs`.
- `src/Ghcp/Features/CopilotMessagesWire/CopilotMessagesPatchPlan.cs:12-18,83-103,274-299`;
  `CopilotMessagesAdapter.cs:1-22`.
- `src/Ghcp/Features/CopilotRequestHeaders/InitiatorResolution.cs:18-103`; `CopilotHeaders.cs:15-75`.
- `tests/Ghcp.CodecTests/Fixtures/ResponsesChatBridge/` (1032 files; `selection.oracle.json` cells
  `chat-messages-*`, `chat-responses-*`, `responses-messages-*`); `Fixtures/MessagesToResponses/` (421 files);
  `tests/Ghcp.HostTests/Fixtures/ResponsesChatBridge/`.
- `tools/Ghcp.MockUpstream/MockEndpointMap.cs:56-65,572-576`; `MockEndpointMap.Responses.cs:56-64`;
  `MockEndpointMap.Script.cs:131-186`; `MockControlState.cs:193`.
- `.harness/NamingGuard.fs:244-255`; `HostTestTimeoutPolicyTests.cs:19-47`; `HostFixture.cs:90-128,185-234`;
  `ci.yml:191-198`; `SmokeChat.fs:275-350`; `Smoke.fs:568-585`.

## Scope

### A. Cross-wire selection, config, runner, overload

**Config key.**
- `crossWireReach`: boolean, **default true** (ghcp-only delta `cross-wire-reach`). Add to `GhcpConfigKeyRegistry`
  with owner `"0010b"` and `AppliedInThisBuild: true`, binding `CrossWireReach = (bool?)Get("crossWireReach")`
  (mirroring `responsesChatCompletionsFallback` at `:65,103`); `GhcpConfigFile`:
  `public bool? CrossWireReach { get; init; }` and `public bool EffectiveCrossWireReach => CrossWireReach ?? true;`
  (the one production default line); `GhcpRuntimeOptions`: `public bool CrossWireReach { get; init; } = true;`;
  `StartCommand` mapping `CrossWireReach = options.File.EffectiveCrossWireReach` (after `:403`);
  `GhcpApplication` builds `ResponsesShapingOptions` at `:87-89` (third parameter for `CrossWireReach`) and its
  `GenerativePipelineRunner` factory at `:97-101` consumes it;
  `ResponsesShapingOptions` becomes
  `public sealed record ResponsesShapingOptions(bool UseFunctionApplyPatch, bool ResponsesChatCompletionsFallback = false, bool CrossWireReach = true);`
  existing 2-arg callers and positional `new WireSelectionOptions(bool)` stay source-compatible.
  `GhcpConfigResilienceTests.EveryTypedKeyRoundTripsIntoItsProperty` gains `"crossWireReach":true` in JSON and
  `Check("crossWireReach", file.CrossWireReach)`.
- `WireSelectionOptions` becomes
  `public readonly record struct WireSelectionOptions(bool ResponsesChatCompletionsFallback = false, bool DisableCrossWireReach = false);`.
  The member is inverted on purpose: record-struct `default(T)` and `new WireSelectionOptions()` zero every field,
  so `DisableCrossWireReach=false` makes every 3-arg `Select(..., default)` and every 2-arg
  `new WireSelectionOptions(true)` run with **reach on** (the production default). `WireSelectionOptions.cs:4`'s
  only existing member stays first; `default(T)` is now unambiguously production default. `GenerativePipelineRunner`
  stores `_crossWireReach` from `ResponsesShapingOptions` and passes
  `new WireSelectionOptions(_responsesChatCompletionsFallback, DisableCrossWireReach: !_crossWireReach)` in
  `Prepare` and `FindFallbackTarget`.

**Selector ladder (post-0010b).** Pure function of `(clientProtocol, facts, profile, options)`; first match wins:

| Client | Profile | Step | Result |
|---|---|---|---|
| Chat | image-only | 1 | `400 invalid_request_error`, `param:"model"`, image-only message (unchanged `:27-30`) |
| Chat | `!options.DisableCrossWireReach && profile.Model is not null && !profile.SupportsEndpoint("/chat/completions") && profile.SupportsEndpoint("/responses")` | 2 | translated `CopilotResponses` |
| Chat | same, else `profile.SupportsEndpoint("/v1/messages")` | 3 | translated `CopilotMessages` |
| Chat | otherwise (advertises `/chat/completions`, unknown model, empty/no endpoints, family with no matching endpoint) | 4 | passthrough-patched `CopilotChat` (unchanged) |
| Messages | image-only / native eligible / non-family `/responses` / else Chat | 5-8 | unchanged from 0007a/0009 |
| Responses | model unresolved | 9 | `400 invalid_request_error`, `param:"model"`, `The selected model could not be resolved.` |
| Responses | advertises `/responses` | 10 | passthrough `CopilotResponses` (unchanged) |
| Responses | `ResponsesChatCompletionsFallback && advertises /chat/completions` | 11 | translated `CopilotChat` bridge (0010a; precedes the Messages cell) |
| Responses | `!options.DisableCrossWireReach && advertises /v1/messages` | 12 | translated `CopilotMessages` |
| Responses | otherwise | 13 | `400 invalid_request_error`, `param:"model"`, `The selected model does not support the responses endpoint.` |

Precedence notes: a chat+messages model for a Responses client with the bridge flag on takes step 11; with the flag
off it takes step 12. A model advertising both `/responses` and `/v1/messages` but not `/chat/completions` takes step 2
for a Chat client (`responses` before `messages`). A chat-advertising model never takes a cross-wire step. Family
resolution is unchanged (D5 stays 0011).

**Cross-wire selection config (5 cases; class `CrossWireSelectionConfigTests`, one parameterless test method per
case, display names `Ghcp.CodecTests.CrossWireSelectionConfigTests.<Case>`).** It reads
`Fixtures/CrossWire/Selection/config-cases.json` (catalog + config JSON + client/model payload per case; the
`DefaultsCrossWireOn` case resolves `{}` through `GhcpOptionsResolver.ResolveAsync`, reads
`GhcpOptions.File.EffectiveCrossWireReach`, and passes `new WireSelectionOptions(EffectiveResponsesChatCompletionsFallback,
DisableCrossWireReach: !EffectiveCrossWireReach)` as production does, plus 3-arg `Select` — with the inverted
member `default(T)` and `new WireSelectionOptions()` also mean reach on, and `new WireSelectionOptions(true)` means
fallback on + reach on):
1. `DefaultsCrossWireOn` - config `{}`: effective reach true; Chat on responses-only -> translated `CopilotResponses`;
   Chat on messages-only -> translated `CopilotMessages`; Responses on messages-only -> translated `CopilotMessages`.
2. `CrossWireOffChatResponses` - config `{"crossWireReach":false}` -> Chat on responses-only passthrough Chat.
3. `CrossWireOffChatMessages` - config false -> Chat on messages-only passthrough Chat.
4. `CrossWireOffResponsesMessages` - config false -> Responses on messages-only 400 (`param:"model"`, message above).
5. `FallbackPrecedenceChatMessagesModel` - Responses on a chat+messages model: with
   `responsesChatCompletionsFallback=true` -> translated `CopilotChat`; with flag false and reach true -> translated
   `CopilotMessages`.

**Overload fallback eligibility.**
- Passthrough Chat source (`OpenAiChatRequestFacts` existing overload `:12-21`) keeps its endpoint-agnostic
  eligibility, but its fallback hop **must not** become a cross-wire translated hop (0011 owns cross-wire overload
  fallback). The runner already holds `plan.Selection` at the call (`GenerativePipelineRunner.cs:188-204`) and passes
  it as a new `SelectedWire sourceSelection` parameter to
  `TryDispatchFallbackAsync(PipelineActiveRuntime active, SelectedWire sourceSelection, ...)` (`Fallback.cs:63-74`),
  which forwards it to `Prepare` (`Fallback.cs:80`); `Prepare` (`GenerativePipelineRunner.cs:341`) gains an optional
  `bool enableCrossWireReach = true` parameter. When the source is passthrough Chat
  (`request.ProtocolFacts is OpenAiChatRequestFacts` and
  `sourceSelection.Decision.Tier == PassthroughTier.PassthroughPatched`), the fallback hop calls `Prepare(...,
  enableCrossWireReach: false)`, which selects with
  `new WireSelectionOptions(_responsesChatCompletionsFallback, DisableCrossWireReach: true)`. A passthrough Chat
  source therefore keeps pre-0010b target preparation: target selection is step 4 passthrough Chat for any
  endpoint advertisement, and no translated target is dispatched. The existing Chat overload eligibility and the
  passthrough Chat arm of `FindFallbackTarget` are unchanged; translated Chat sources take the new overload. In
  particular, `OverloadFallbackRouteTests.DashSpelledRequestUsesResolvedKeyAndChatDoesNotCheckEndpoints`
  (source `gpt-4.1` -> target `thin-responses`) still dispatches two captures to `/chat/completions`; no edit to
  that test or to the 0012 mutation logs that cite it (`docs/evidence/0012-upstream-queue-recovery.md:172`, f05,
  and the passing citations in f04/f05/b02/f01/f03 logs). The 0012 `eligibility.oracle.json` stays green with no
  edit: it checks endpoint-agnostic eligibility only (`checkChatCompletionsFallbackTarget` returns `reason:null` for
  `responsesOnly`/`messagesOnly` targets), and the reach-off fallback prepare preserves the old dispatch, so the
  oracle's "stays green with no edit" claim is now backed by the reach-off rule rather than by eligibility alone.
- New overload `Rejection(OpenAiChatRequestFacts request, ModelProfile target, WireSelectionOptions options, UpstreamWire sourceWire)`
  for translated Chat sources (`CopilotResponses` or `CopilotMessages`): requires
  `WireSelector.Select(ClientProtocol.OpenAiChat, request.GenericFacts, target, options)` to succeed with
  `Decision.Wire == sourceWire`; otherwise `"cross-wire-pending"`; then the existing capability checks
  (`CheckCapabilities` + `CheckStructuredOutput`) apply.
- Extend the translated Responses overload (`:83-109`): `sourceWire == CopilotChat` (0010a bridge) unchanged;
  `sourceWire == CopilotMessages` (0010b Responses -> Messages) selects the target through
  `WireSelector.Select(ClientProtocol.OpenAiResponses, request.GenericFacts, target, options)`, requires no rejection
  and equal wire (else `"cross-wire-pending"`), then `CheckCapabilities` + `CheckStructuredOutput(request.StructuredOutputRequested, target)`
  (no `JsonObjectFormat` exemption: that cell rejects `json_object`). Other source wires keep the passthrough Responses
  overload. `FindFallbackTarget` (`Fallback.cs:18-23,44-58`) passes `new WireSelectionOptions(_responsesChatCompletionsFallback, DisableCrossWireReach: !_crossWireReach)`
  for translated Chat and translated Responses sources.
- The 0012 oracle `Fixtures/GenerativePipeline/OverloadFallback/eligibility.oracle.json` and
  `OverloadFallbackEligibilityTests` stay green with no edit (see the reach-off rationale above); 0011 still
  removes `"cross-wire-pending"`.

**Runner.**
- `GenerationOutput` gains `TranslatedChatResponses`, `TranslatedChatMessages`, `TranslatedResponsesMessages`.
- `Prepare` Chat case: if `selection.Decision.Tier == Translated`:
  - `CopilotResponses`: `OpenAiChatAdapter.Decode(...)` -> `CopilotResponsesAdapter.Encode(decoded.Request, profile)`
    + `BuildTranslated(encoded.Facts, profile, clientContext)` (0009 ops 8-11; `PreEncodedBody` + ops);
    `GenerationOutput.TranslatedChatResponses`; effects `decoded.Effects + encoded.Effects + plan.Effects`.
  - `CopilotMessages`: `OpenAiChatAdapter.Decode(..., UpstreamWire.CopilotMessages)` ->
    `CopilotMessagesAdapter.Encode(decoded.Request, profile)`; `GenerationOutput.TranslatedChatMessages`; no patch ops
    on the clean Messages body; effects `decoded.Effects + encoded.Effects`.
  - Chat passthrough (`selection` passthrough) keeps `ChatWire.BuildPassthrough`; image-only rejection unchanged.
- `Prepare` Responses case: if `selection` is translated `CopilotMessages`, take `ResponsesMessagesRequest.Encode`
  (new, in `GenerativePipeline`) before `ResponsesWire.BuildPassthrough`; `GenerationOutput.TranslatedResponsesMessages`;
  context is the 0010a `OpenAiResponsesBridgeContext` from the decoder. The 0010a bridge branch (`CopilotChat`) is
  unchanged and still checked first.
- `GenerationPlan` carries an `OpenAiChatResponseContext?` (for Chat client outputs) alongside the existing
  `OpenAiResponsesBridgeContext?`; Chat client outputs use `OpenAiChatResponseContext(decoded.Request.Streaming.IncludeUsage)`.
- Response paths (`GenerativePipelineRunner.Streams.cs`):
  - `(OpenAiChat, TranslatedChatResponses)` -> `CopilotResponsesResponseDecoder.Decode` / `CopilotResponsesSseDecoder`
    -> `OpenAiChatAdapter.EncodeResponse` / `CreateStreamEncoder`.
  - `(OpenAiChat, TranslatedChatMessages)` -> `CopilotMessagesResponseDecoder.Decode` /
    `CopilotMessagesSseDecoder` -> `OpenAiChatAdapter.EncodeResponse` / `CreateStreamEncoder`.
  - `(OpenAiResponses, TranslatedResponsesMessages)` -> Messages decoders -> `OpenAiResponsesAdapter.EncodeResponse` /
    `CreateStreamEncoder` with the stored bridge context (echo, tool map, effective max tokens, generated ids,
    sequence numbers).
  - `disclosure?.Model` overrides the client response `model` for all translated outputs (existing pattern).
  - An upstream HTTP error stays on the existing dispatcher error path (no translated envelope synthesis);
    decode failures after a 2xx body use the rules in scope B.

### B. IR, Chat client codecs, Messages wire codecs and 0010a/0009 codec extensions

**IR and feature enum.**
- Extend `ConversationUnsupportedFeature` with the wire-level rejections the new Messages encoder and Chat adapter map:
  `ToolStrict`, `ReasoningEffort`, `StructuredOutput`, `MaxOutputTokens`, `InputImage`, `InputContent`.
  `ConversationTranslationException` and its existing values are unchanged; 0007a/0009/0010a mappings stay identical
  because no existing producer throws the new values.
- No new IR type or member beyond 0010a. `FunctionTool.Namespace` is not added (see prerequisites); `RefusalPart`
  comes only from Responses wire refusal blocks, not from the Messages wire (Messages has no refusal block; a
  `stop_reason:"refusal"` is text plus `Refusal` stop mapped in scope E).
- `ConversationTokenUsage.CacheReadInputTokensPresent` stays honored; the Messages decoder sets it true whenever
  `cache_read_input_tokens` is present (including 0) so cached-token details are reported only when upstream did.

**0009 Responses codec edits (request encoder, role/format writers, target-aware response/SSE decoders; 0009 bytes
identical).** All 0009 call sites omit the new optional target parameters (default `ClientProtocol.AnthropicMessages`),
so every 0009 fixture stays byte-identical. The edits are:
- `CopilotResponsesRequestEncoder.cs:103`: `writer.WriteBoolean("parallel_tool_calls", request.ParallelToolCalls ?? true);`.
  Messages -> Responses IR leaves `ParallelToolCalls` null -> `true` (43 fixtures unchanged); Chat -> Responses
  `parallel_tool_calls:false` writes `false`; absent/null writes `true`.
- `CopilotResponsesRequestEncoder.Tools.cs:47-50`: `StrictCarried = Strict is not null`; count
  `lossy_field_ignored:tools[*].strict` only when `Strict is not null && !StrictCarried`, and when
  `Strict is not null && StrictCarried` write `strict` right after `description`. 0009 `StrictCarried` is false, so
  its effect and bytes are unchanged; the Chat decoder sets `StrictCarried = Strict is not null` (so `strict:false`
  is written as `"strict":false` with no effect and absent writes nothing). The 0010a Chat encoder
  (`CopilotChatRequestEncoder.cs:129-132`) writes `strict` after `parameters`; that output order is Chat-wire-only.
  `OpenAiResponsesRequestDecoder.Tools.cs:554-556` already sets `StrictCarried=true` when a Responses tool carries
  strict; Responses -> Messages handles that in the Messages encoder (`strict:true` -> 400; `strict:false` omitted).
- `CopilotResponsesRequestEncoder.cs:185-199`: add `case ConversationRole.Developer:` writing a Responses message with
  `"role":"developer"` and the same content shape as `WriteSystemTurn` (string content -> content string; array ->
  `input_text` content array; tool addition/removal rules identical); no effect. System bytes unchanged.
- `CopilotResponsesRequestEncoder.OutputFormat.cs:9-35` (`WriteTextFormat`): handle
  `ConversationOutputFormat.JsonObjectFormat` by writing `text.format:{type:"json_object"}` (no `name`/`schema`);
  `JsonSchemaFormat` keeps its current bytes. 0009's Messages decoder never produces `JsonObjectFormat` (it only
  produces `JsonSchemaFormat` or rejects), so 0009 request bytes are unchanged.
- `CopilotResponsesRequestEncoder.cs:126-129` already throws `ConversationTranslationException(StopSequences)` when
  `Generation.StopSequences` is non-empty; Chat -> Responses maps that feature in the Chat adapter to `400
  translation_error`, `code:"unsupported_stop_sequences"`, message
  `Chat stop cannot be forwarded through the Responses execution path.`; no encoder edit.
- **`user` lossy count lives in the Chat decoder, not the encoder.** 0009's `CopilotResponsesRequestEncoder` already
  parses `Metadata.User` into `safety_identifier`/`prompt_cache_key` when it matches the pattern and silently ignores
  an unmatched value (`metadata-copy` and `ignored-fields-counted` carry `user_id:"plain-fixture"` with no `user`
  effect). On the Chat -> Responses target the Chat decoder mirrors the `user_<a>_account…_session_<s>` parse
  locally (no `OpenAiChatProtocol -> CopilotResponsesWire` edge); an unmatched `user` adds
  `lossy_field_ignored:user` to the Chat decoder's effects (`C` row 27) and a matched `user` adds no effect (`C` row
  19). On Chat -> Messages `user` is carried as `Metadata.User` -> `metadata.user_id` with no loss. 0009 bytes and
  effects are untouched.
- **`CopilotResponsesResponseDecoder` / `CopilotResponsesSseDecoder` target-aware rules.** Add an optional trailing
  `ClientProtocol client = ClientProtocol.AnthropicMessages` parameter to `Decode`, internal `MapResult`/`MapTerminal`
  and the SSE decoder constructor/`DecodeAsync` (or an equivalent defaulted parameter). The 0009 call sites
  (`MessagesToResponsesResponseTests`, `MessagesToResponsesStreamTests`, runner stream path) omit it and keep every
  0009 byte. `ClientProtocol.OpenAiChat` (the 0010b Chat client) changes these six rules:
  - **Stop map:** `incomplete` + `content_filter` -> `ContentFilter` for Chat, `EndTurn` for the 0009 default
    (0009 `incomplete-content-filter.client.json` stays `end_turn`); `status:"failed"` -> `Failed` for Chat and
    `None` for the 0009 default (nothing else produces `Failed`; the Chat encoder maps `Failed` to the 502
    `upstream_responses_error` row 9). `response.failed` SSE stays the existing `StreamFailed` event for both targets
    (Chat encoder emits one error frame; 0009 stays unchanged).
  - **Refusal parts:** finite decode for Chat emits a `RefusalPart` for each `content[].type:"refusal"` block
    alongside `TextPart` for `output_text` blocks (in block order; Chat encoder concatenates each kind separately),
    instead of merging refusal text into the message text. The 0009 default keeps `ReadCombinedText` (0009
    `text-and-refusal` stays `"AB"`).
  - **Refusal deltas:** SSE decode for Chat handles `response.refusal.delta` by opening a `PartStarted(index,
    Refusal)` block and emitting `RefusalDeltaEvent(index, delta)`, and `response.refusal.done` by closing that block
    (`PartCompleted(index)`; if no delta arrived, the done text is emitted once as `RefusalDeltaEvent`). For the 0009
    default these event names stay unknown and are ignored (`_ => true`), so 0009 stream bytes are unchanged.
  - **Usage:** for Chat, `ReadUsage` sets `InputTokens = input_tokens` (inclusive, not subtracting cached),
    `OutputTokens = output_tokens`, `CacheReadInputTokens = input_tokens_details.cached_tokens` (with presence),
    `TotalTokens = usage.total_tokens` when reported, and `ReasoningTokens =
    output_tokens_details.reasoning_tokens` when reported; the Chat encoder writes `prompt_tokens=InputTokens`,
    `cached_tokens=CacheReadInputTokens`, `total_tokens = TotalTokens ?? InputTokens + OutputTokens`, and
    `reasoning_tokens=ReasoningTokens`. The 0009 default keeps the existing exclusive
    `InputTokens = input_tokens - cached` (0009 `usage-cache-split` expects `60`), and does not read
    `total_tokens`/`reasoning_tokens`; `MapTerminal` used by SSE follows the same target split.
  - **Tool arguments verbatim:** finite decode for Chat sets `ToolCallPart.ArgumentsText` to the upstream
    `arguments` string verbatim (no `ParseArguments` canonicalization/wrapping); `ArgumentsJson` still carries a
    valid parse result (or `{}`), which the Chat encoder ignores because `ArgumentsText` wins, so a
    whitespace-bearing, array, or invalid-JSON upstream `arguments` string reaches the Chat client unchanged. The
    0009 default keeps `ParseArguments` (`ArgumentsJson`, `ArgumentsText` null), so 0009 bytes are unchanged; the
    SSE path already forwards `input_json_delta` fragments verbatim.
  - **No reasoning placeholder for Chat:** finite decode and SSE for Chat omit reasoning items (and compaction items)
    that have no/empty summary instead of emitting 0009's `"Thinking..."` placeholder text/deltas; items with a
    non-empty summary emit their summary text as before. The 0009 default keeps the placeholder unchanged. The Chat
    encoder omits `reasoning_text` when no summary text exists.

**Chat client codecs (`OpenAiChatProtocol`).**
- New `OpenAiChatDecoded(ConversationRequest Request, IReadOnlyList<string> Effects)`; `OpenAiChatAdapter` gains
  `Decode(RequestBufferLease lease, OpenAiChatRequestFacts facts, ModelProfile profile, string resolvedModel,
  CopilotRequestContext clientContext, UpstreamWire targetWire)`, `EncodeResponse(ConversationResponse, OpenAiChatResponseContext,
  string? modelOverride = null, TimeProvider? timeProvider = null)` and `CreateStreamEncoder(IBufferWriter<byte>,
  OpenAiChatResponseContext, string? modelOverride = null, TimeProvider? timeProvider = null)`.
- New `OpenAiChatRequestDecoder`. Validation is target-aware: the strict Chat validator is unchanged for native
  passthrough Chat (`response_format.type` remains `json_object` only, so a passthrough `json_schema`/`text` stays the
  same 400 as base/ghc-proxy), while the translated Chat cells validate through a translated response_format policy
  accepting `text`, `json_object`, and `json_schema` (an invalid or missing `json_schema` error names
  `response_format.json_schema*`, and `json_object` with an extra non-null `json_schema` records
  `lossy_field_ignored:response_format.json_schema` once). An orphan `role:"function"` message is already rejected by
  the validator's existing 400 `invalid_request_error` `function messages require a preceding assistant function_call`,
  so no new orphan error shape is invented. It decodes `OpenAiChatRequestFacts`/leased JSON into IR:
  - `messages`: System/Developer/User/Assistant/Tool turns; string content sets `ContentIsString=true`; array content
    decodes `text` -> `TextPart`, `image_url` string or `{url,detail}` -> parse `data:<media;base64,<data>` into
    `ImagePart(Base64, MediaType, Detail)` or keep `Url` for `http(s)`; assistant `tool_calls` -> `ToolCallPart` with
    `ArgumentsText` = source argument string verbatim and `ArgumentsJson` = parsed object when it parses to a JSON
    object (empty when invalid/non-object); `role:"tool"` message -> `ConversationTurn(Tool, [ToolResultPart(call_id,
    Parts)])` with `ContentText` for string content, array content parts decoded as above; `role:"assistant"`
    `ContentIsString` false when tool_calls are present (`content:null` produces `[]` parts or text parts).
  - `tools`: function tools -> `FunctionTool(Name, Description, ParametersSchema, Strict)` with
    `StrictCarried = Strict is not null`; unknown tool type is validator-first rejected.
  - `tool_choice`: string `auto|none|required` or `{type:"function",function:{name}}` -> `ConversationToolChoice`
    (`Named`).
  - `max_completion_tokens` -> `Generation.MaxOutputTokens` (absent/null -> null); `temperature`, `top_p`, `stop` ->
    `Generation.StopSequences` (array or single string normalized to array); `stream` -> `Streaming.Stream`;
    `stream_options.include_usage` -> `Streaming.IncludeUsage` (boolean, absent false); `response_format` ->
    `ConversationOutputFormat` (`text` -> `TextFormat`; `json_object` -> `JsonObjectFormat`; `json_schema` ->
    `JsonSchemaFormat(Schema, Name, Description, Strict)`); `reasoning_effort` -> `Reasoning.Effort`;
    `thinking_budget` -> `Reasoning.BudgetTokens` and `Reasoning.Mode = Enabled` when > 0; `user` ->
    `Metadata.User` (target Responses mirrors the 0009 `user_<a>_account…_session_<s>` parse locally and adds
    `lossy_field_ignored:user` when it yields neither `safety_identifier` nor `prompt_cache_key`; target Messages
    carries it as `metadata.user_id` with no loss); `parallel_tool_calls` -> `ConversationRequest.ParallelToolCalls`.
  - **Legacy upgrade owned here** (0005 op 0 semantics; the passthrough op 0 does not run on a translated path):
    `max_tokens` -> `MaxOutputTokens` (when `max_completion_tokens` absent/null), effect
    `deprecated_field_upgraded:max_tokens`; `functions` -> tools when `tools` absent/null, effect
    `deprecated_field_upgraded:functions`; `function_call` -> `ToolChoice` when `tool_choice` absent/null, effect
    `deprecated_field_upgraded:function_call`; assistant `function_call` -> one `ToolCallPart` (call id
    `call_fn_<assistantIndex>`) when `tool_calls` absent/null, effect `deprecated_field_upgraded:messages[*].function_call`;
    each `role:"function"` message -> a Tool turn with `ToolResultPart` call id `call_fn_<assistantIndex>` paired to
    the nearest preceding assistant function call/call id (LIFO over the validator's scanner ids), effect
    `deprecated_field_upgraded:messages[*].role`.
  - **Sampling policy (both Chat client cells)**: neutral values are dropped with `lossy_field_ignored:<path>` and
    non-neutral values are 400 `translation_error` (code, no param): `n:1` neutral, `n != 1` -> `unsupported_n`;
    `frequency_penalty:0`, `presence_penalty:0`, `logit_bias:{}` neutral, nonzero/non-empty -> `unsupported_sampling`;
    `logprobs:false`, `top_logprobs:0` neutral, `logprobs:true`/`top_logprobs > 0` -> `unsupported_logprobs`;
    `seed` non-null -> `unsupported_seed`; `null` equals absent/neutral. Paths are top-level field names
    (`n`, `frequency_penalty`, `presence_penalty`, `logit_bias`, `logprobs`, `top_logprobs`), counted once each.
  - **Unknown fields** become `ConversationExtension(ClientProtocol.OpenAiChat, path, raw)`; the target encoder counts
    `lossy_field_ignored:<path>` once. Known fields whose value is unsupported by the IR (e.g. `modalities` if
    unknown) follow the same extension rule.
  - **Target-aware pre-dispatch rejections** (after shared decode; exact client dialect):
    - `targetWire == CopilotResponses`: non-empty `stop` -> `400 translation_error`, code
      `unsupported_stop_sequences`, message `Chat stop cannot be forwarded through the Responses execution path.`;
      a remote `http(s)` image URL -> `400 invalid_request_error`, `param:"messages[i].content[j].image_url"`, code
      `unsupported_input_image_remote_url`, message `The selected Copilot endpoint does not support external image
      URLs on the Responses API. Use file_id or data URL image input instead.` (the 0008 remote-image message).
    - `targetWire == CopilotMessages`: remote `http(s)` image URL -> `400 translation_error`, code
      `unsupported_input_image`; invalid/non-object assistant tool arguments -> `400 translation_error`, code
      `unsupported_tool_arguments` (message `Chat tool call arguments must be a JSON object string.`); other
      Messages-encoder rejections (max tokens absent with no catalog limit, strict tool, non-text system content,
      unsupported format) map through the Chat adapter to `400 translation_error` with the codes in scope D/E.
- New `OpenAiChatResponseContext(bool IncludeUsage)`. New `OpenAiChatResponseEncoder`/`OpenAiChatStreamEncoder`:
  - Non-stream `OpenAiChatResponseEncoder`: the OpenAI Chat allowlist/field order and sha shaping **mirrors**
    `CopilotChatResponseFields`/`CopilotChatResponseShaper` locally (it does not reference those `internal`
    `CopilotChatWire` types; there is no `OpenAiChatProtocol -> CopilotChatWire` slice edge):
    `id` = `response.Id` verbatim; `object:"chat.completion"`; `created` = `response.Created ?? timeProvider now unix
    seconds`; `model` = `modelOverride ?? response.ServedModel`; `choices:[{index:0,finish_reason,message}]`;
    `message {role:"assistant", content?, reasoning_text?, tool_calls?, refusal?}`: `content` = concatenated
    `TextPart` text (omit or null when no text; null when refusal/tool-only), `reasoning_text` = concatenated
    ReasoningPart `SummaryText` (only when non-empty), `tool_calls` = `[{id,type:"function",function:{name,arguments}}]`
    in output order (`arguments` = `ArgumentsText` else serialized `ArgumentsJson`), `refusal` = concatenated
    `RefusalPart` text (only when a RefusalPart exists). `usage` mapped when `HasUsage` (below), otherwise omitted.
    `system_fingerprint` is omitted (IR has none; no effect). Stop map: `EndTurn` -> `"stop"`, `MaxTokens` ->
    `"length"`, `ToolUse` -> `"tool_calls"`, `ContentFilter` -> `"content_filter"`, `Refusal` -> `"stop"`,
    `StopSequence` -> `"stop"`, `Incomplete` -> `"stop"` (D response row 4 `model_context_window_exceeded`),
    `None`/`Unmapped` -> `"stop"`, `Failed` -> throw
    `ProxyErrorException(new ProxyError(ProxyErrorKind.TranslationFailure, 502, "Upstream Responses returned an error
    finish reason.", Code: "upstream_responses_error"))` (non-stream HTTP 502 `translation_error` error envelope via
    `OpenAiErrorEncoder`, no `param`).
  - Stream `OpenAiChatStreamEncoder`: `ResponseStarted` records id/model/created and emits one first chunk
    `choices:[{index:0,delta:{role:"assistant"},finish_reason:null}]`; `TextDelta` -> `delta:{content}`;
    `ReasoningDelta` -> `delta:{reasoning_text}`; `RefusalDelta` -> `delta:{refusal}`; tool lanes: each tool lane gets a
    dense 0-based ordinal in first-seen order (independent of upstream block indexes), the first `ToolArgumentsDelta`
    for a part emits `delta:{tool_calls:[{index,id,type:"function",function:{name,arguments:<delta>}}]}`, later deltas
    emit `delta:{tool_calls:[{index,function:{arguments:<delta>}}]}`, and a tool part with no argument delta emits its
    opening chunk with `arguments:""` at `PartCompleted` (or before the finish chunk); `SignatureDelta`, `PhaseChanged`,
    `KeepAlive`, and non-tool `PartStarted`/`PartCompleted` parts emit no Chat frame (no lossy effect on output);
    `UsageUpdated` holds the latest usage. Every intermediate chunk is `object:"chat.completion.chunk"` with
    `finish_reason:null`; `ResponseCompleted` emits a final chunk with `finish_reason` (same map; `Failed`/`Unmapped`
    handled as below; `Unmapped` maps to `"stop"` for Chat), then when `IncludeUsage` and usage `HasUsage`, a usage
    chunk `choices:[]` + `usage` (mapped), then `data: [DONE]\n\n`; no further frames. `StreamFailed(error)` emits one
    `data: <OpenAiErrorEncoder.Encode(error)>\n\n` frame (no `[DONE]`, no finish chunk) and closes; `Unmapped` on
    `ResponseCompleted` is not failed and maps to `finish_reason:"stop"`; `Failed` on `ResponseCompleted` emits the
    same error frame using `ProxyError(TranslationFailure, 502, "Upstream Responses returned an error finish reason.",
    Code:"upstream_responses_error")`.
  - Usage mapping in the Chat encoder: `prompt_tokens = InputTokens` (omit when null),
    `completion_tokens = OutputTokens` (omit when null), `total_tokens = TotalTokens ?? InputTokens + OutputTokens`
    when either input/output present, `prompt_tokens_details.cached_tokens = CacheReadInputTokens` when non-null,
    `completion_tokens_details.reasoning_tokens = ReasoningTokens` when non-null.

**Messages wire codecs (`CopilotMessagesWire`).**
- New `CopilotMessagesEncodedRequest(ReadOnlyMemory<byte> Body, IReadOnlyDictionary<string,string> Headers,
  IReadOnlyList<string> Effects)` (same shape as `CopilotChatEncodedRequest`); `CopilotMessagesAdapter` gains
  `Encode(ConversationRequest, ModelProfile)`, `DecodeResponse(ReadOnlyMemory<byte>, List<string>)`,
  `CreateStreamDecoder(Action<ConversationStreamEvent>)` (wrappers over the codec classes). No new adapter pair.
- `CopilotMessagesRequestEncoder.Encode(ConversationRequest request, ModelProfile profile)` writes clean Messages
  JSON (native `CopilotMessagesPatchPlan` ops never mutate this body):
  - `model` = `request.ResolvedModel`; `max_tokens` = `request.Generation.MaxOutputTokens ?? profile.MaxOutputTokens`;
    if absent and no positive catalog limit -> `ConversationTranslationException(MaxOutputTokens)` mapped to 400
    `translation_error` code `unsupported_max_tokens` message
    `Chat request has no max_completion_tokens and the model advertises no max_output_tokens.` (Responses text uses
    the same code/message with `max_output_tokens` wording when the request came from Responses; the Messages encoder
    carries the feature and `ResponsesMessagesRequest` maps its message). If above `profile.MaxOutputTokens`, clamp to
    the limit and add `messages.output_tokens_lowered` once (op 7 semantics `CopilotMessagesPatchPlan.cs:274-283`).
  - `system`: text blocks from `request.Instructions` and from every `System` and `Developer` turn in order (blocks
    `{type:"text",text}`); a non-text part in an instruction/system/developer turn -> `InputContent` -> 400
    `translation_error`, code `unsupported_input_content`; those turns are removed from `messages`. If no system text,
    omit `system`.
  - `messages`: remaining User/Assistant/Tool turns. User/assistant content arrays: `TextPart` -> `{type:"text",text}`;
    `ImagePart` with Base64+MediaType -> `{type:"image",source:{type:"base64",media_type,data}}`; an `ImagePart` with
    only Url (`http(s)` or data not parsed) -> `InputImage` -> 400 `translation_error` code `unsupported_input_image`;
    `ToolCallPart` -> `{type:"tool_use",id,name,input:ArgumentsJson}` (`input` empty object `{}` when absent; the
    decoder's `unsupported_tool_arguments` already rejected non-object for this target); `ToolResultPart` in Tool
    turns -> a `user` message containing `tool_result` blocks, grouping a consecutive run of Tool turns into one
    user message, blocks `{type:"tool_result",tool_use_id,content:[...]}` with content text/image parts decoded by
    the same rules (`is_error` when set). An assistant turn with only tool calls has content blocks only
    `tool_use` (no empty text).
  - `tools` (when non-empty): `{name,description?,input_schema}`; `FunctionTool` name is the IR (alias) name;
    `strict:true` -> `ToolStrict` -> 400 `translation_error`, code `unsupported_tool_strict`; `strict:false`/absent
    omitted with no effect; `BuiltinTool` -> `BuiltinTool`; no inline addition/removal in 0010b inputs.
  - `tool_choice`: kind `Auto` -> `{"type":"auto"}`, `None` -> `{"type":"none"}`, `Required` -> `{"type":"any"}`,
    `Named` -> `{"type":"tool","name":<name>}`; `request.ParallelToolCalls == false` adds
    `"disable_parallel_tool_use":true` to that choice, or emits `{"type":"auto","disable_parallel_tool_use":true}`
    when `ToolChoice` is absent; `true`/null adds nothing. (An existing `ToolChoice.ParallelToolCalls == false` from
    0007a maps the same way; no 0007a flow reaches this encoder.)
  - `stop_sequences` from `Generation.StopSequences` when non-empty; `temperature`, `top_p` when non-null;
    `stream` boolean when `Streaming.Stream` is non-null (omit when null).
  - `reasoning_effort` (`Reasoning.Effort`) -> `output_config:{effort}` for `low|medium|high|xhigh|max`;
    `minimal`/`none` -> `ReasoningEffort` -> 400 `translation_error`, code `unsupported_reasoning_effort`;
    `Reasoning.Mode == Enabled && BudgetTokens > 0` -> `thinking:{type:"enabled",budget_tokens:<n>}`.
  - `OutputFormat`: `JsonSchemaFormat` -> `output_config.format:{type:"json_schema",schema}` with `name` dropped
    (native Messages reduction; no effect), `Description`/`Strict` non-null -> `StructuredOutput` -> 400
    `translation_error`, code `unsupported_structured_output`; `JsonObjectFormat` -> `StructuredOutput`; `TextFormat`
    or null -> no format.
  - `Metadata.User` -> `metadata:{user_id}`; `Metadata.Raw`/`ServiceTier`/extensions: `Extensions` counted
    `lossy_field_ignored:<path>`; `Metadata.ContextManagement`/`Betas` not written (no 0010b input sets them).
  - Headers: `InitiatorResolution.BuildMessagesHeaders` with an overload accepting `ConversationClientContext` and
    `anthropicBetaHeader: null` (`X-Initiator: agent` always, context headers, no `anthropic-version`, no
    `anthropic-beta`); static profile headers (`x-github-api-version`, editor headers) are added by the dispatcher's
    `CopilotHeaders.Apply` exactly as native Messages.
- `CopilotMessagesResponseDecoder.Decode(ReadOnlyMemory<byte> body, List<string> effects)`:
  - `id`, `model`, `content[]`, `stop_reason`, `stop_sequence`, `usage`; non-object/unparsable body -> 500
    `ProxyError.Internal` for unparsable JSON; valid JSON non-object/malformed shape -> 502 `translation_error`, code
    `invalid_upstream_response` (same pattern as 0010a); `ServedModel` = `model` (or empty -> client encoder falls
    back? client encoders write `ServedModel`; fixtures always carry model; define `model` missing -> empty, and Chat
    encoder treats empty model as `modelOverride ?? empty`; no fixture omits model).
  - Content blocks: `text` -> `TextPart(text)`; `thinking` -> `ReasoningPart(thinking)` with `Carrier =
    ConversationOpaqueCarrierCodec.Decode(signature)` when `signature` non-empty; `redacted_thinking` ->
    `ReasoningPart(null)` with `Carrier = new ConversationOpaqueCarrier(ConversationText.FromOwned(data),
    ConversationCarrierKind.Redacted)`; `tool_use` -> `ToolCallPart(id, name, input, Function)`; `image` ->
    `TextPart("[unsupported image content omitted: <media_type or image>]")`; `tool_result` -> `TextPart` of
    concatenated text parts in its `content` (string content verbatim, else `\n`-joined text blocks; non-text parts
    rendered by the image/unknown placeholder rules); unknown block -> `TextPart("[unsupported content block omitted:
    <type>]")`.
  - Stop map: `end_turn` -> `EndTurn`, `max_tokens` -> `MaxTokens`, `stop_sequence` -> `StopSequence`, `tool_use` ->
    `ToolUse`, `pause_turn` -> `PauseTurn`, `refusal` -> `Refusal`, `model_context_window_exceeded` -> `Incomplete`,
    missing/null/unknown -> `Unmapped`.
  - Usage: `InputTokens = input_tokens + cache_read_input_tokens + cache_creation_input_tokens` (missing components
    0; null when none of the three fields reported), `CacheReadInputTokens = cache_read_input_tokens` when reported
    (`CacheReadInputTokensPresent = true`), `CacheCreationInputTokens = cache_creation_input_tokens` when reported,
    `OutputTokens = output_tokens` when reported, `TotalTokens = InputTokens + OutputTokens` when InputTokens or
    OutputTokens reported; absent usage object -> default empty usage (all null), Chat client omits `usage`, Responses
    client writes `usage:null`.
- `CopilotMessagesSseDecoder`: event-driven decoder reading `event:`/`data:` frames into `ConversationStreamEvent`:
  - `message_start`: `ResponseStarted(id, model, usage: input_tokens + cache components as above, output_tokens if
    present)`; `created` null.
  - `content_block_start`: `PartStarted(index, Text|ToolCall|Reasoning, call id/name for tool_use)`; tool_use start
    carries `id`/`name`; thinking/redacted starts Reasoning.
  - `content_block_delta`: `text_delta` -> `TextDelta(index, text)`; `input_json_delta` -> `ToolArgumentsDelta(index,
    partial_json)`; `thinking_delta` -> `ReasoningDelta(index, thinking)`; `signature_delta` -> `SignatureDelta(index,
    signature)`; malformed delta -> `StreamFailed(TranslationFailure, 502, "Upstream Messages stream carried an
    unknown content block delta.", Code: "invalid_upstream_stream")`.
  - `content_block_stop` -> `PartCompleted(index)`.
  - `message_delta`: record `delta.stop_reason`/`delta.stop_sequence` (mapped by the stop map) and merge
    `usage.output_tokens`/`input_tokens`/cache fields into current usage; emit `UsageUpdated(usage)` when any usage
    field is present; do not emit `ResponseCompleted` yet.
  - `message_stop` -> `ResponseCompleted(saved stop reason, current usage, saved stop sequence)`; mark terminal.
  - `ping` -> `KeepAlive`; `error` -> `StreamFailed(TranslationFailure, 502, error.message or "Upstream Messages
    stream returned an error." , Code: error.type)`; unknown event -> `StreamFailed(TranslationFailure, 502,
    "Upstream Messages stream carried an unsupported event.", Code: "invalid_upstream_stream")`; client abort emits
    no frame (existing runner abort handling); EOF without `message_stop` -> one `StreamFailed(TranslationFailure,
    502, "Upstream Messages stream ended without completion.", Code: "upstream_stream_eof")`.
- **0010a Responses encoder extensions for `Responses -> Messages` (no 0010a bytes change):**
  - `OpenAiResponsesResponseEncoder` and `OpenAiResponsesStreamEncoder` emit `ConversationPart.ReasoningPart` /
    `PartStarted(Reasoning)` / `ReasoningDelta` as Responses `reasoning` output items: non-stream item
    `{id:"rs_<generated>", type:"reasoning", summary:[{type:"summary_text", text:<SummaryText>}], status:"completed"}`
    when SummaryText non-empty (empty summary array when null/empty; `encrypted_content` is not emitted for Messages
    signatures); reasoning items precede the message and tool items in output order (in part order). Stream:
    `PartStarted(Reasoning)` -> `response.output_item.added` with `item:{id,type:"reasoning",summary:[],
    status:"in_progress"}`; `ReasoningDelta` -> `response.reasoning_summary_part.added` (part
    `{type:"summary_text",text:""}`) once, then `response.reasoning_summary_text.delta` per delta;
    `PartCompleted` -> `response.reasoning_summary_text.done`, `response.reasoning_summary_part.done` (full text),
    `response.output_item.done` (status completed), with monotonic `sequence_number`, `output_index`, `item_id`,
    `summary_index:0`. 0010a fixtures carry no `ReasoningPart`/`ReasoningDelta`, so every 0010a byte and effect stays
    identical.
  - Terminal mapping for the Responses client extends to: `EndTurn`, `StopSequence`, `ToolUse`, `PauseTurn`,
    `Refusal` -> `completed`; `MaxTokens`, `Incomplete` -> `incomplete_details:{reason:"max_output_tokens"}`;
    `ContentFilter` -> `incomplete_details:{reason:"content_filter"}`; `Failed` keeps 0010a's Chat failure
    (`502 translation_error` `upstream_chat_error` / stream `error`+`response.failed`); `Unmapped` keeps
    `unknown_finish_reason`; `None` stays `upstream_stream_eof`. `Refusal` stop with Messages text is `completed`
    text (not `content_filter`). No existing 0010a fixture uses the new completed/incomplete reasons, so 0010a
    bytes stay identical.
- **Shared 0010a request decoder target.** Add `OpenAiResponsesTranslationTarget { Chat, Messages }` (or an equivalent
  enum in `OpenAiResponsesProtocol`) and an optional trailing `target = Chat` parameter to
  `OpenAiResponsesRequestDecoder.Decode` / `OpenAiResponsesAdapter.Decode`; existing 0010a callers keep the 7-argument
  call. `Messages` target skips `ValidateModelCapabilities` (the Chat capability advertisement checks at `:580-611`)
  and still builds the full `OpenAiResponsesBridgeDecoded` context (alias `ToolMap`, echo, tool choice, effective max
  output tokens) for the response encoder; tool aliases/custom-tool mapping are the 0010a decoder's existing
  behavior; the Messages encoder writes the alias IR names.
  **Exact Messages-target error text (M3).** Codes and HTTP/error types are unchanged from 0010a R1. The `Messages`
  target rewrites only these messages (the 0010a `Chat` target keeps its existing text):

  | Code | 0010a Sites | `Messages` target message |
  |---|---|---|
  | `unsupported_background` | `OpenAiResponsesRequestDecoder.cs:213` | `background=true is not supported by the Messages bridge.` |
  | `unsupported_prompt` | `:225` | `Server-side prompt templates are not resolved by the Messages bridge.` |
  | `unsupported_input_file` (content) | `Items.cs:524` | `{path} file attachments are not supported by the Messages bridge.` |
  | `unsupported_input_file` (file_id) | `Items.cs:538` | `{path}.file_id cannot be resolved by the Messages bridge.` |
  | `unsupported_input_content` (block) | `Items.cs:526-528` | `{path}.type={type} is not supported by the Messages bridge.` |
  | `unsupported_hosted_tool` (input item type, null/unknown) | `Items.cs:288-290,321-323` | `Input item type {type} cannot be represented by the Messages bridge.` |
  | `unsupported_hosted_tool` (tool declaration) | `Tools.cs:357-359` | `Tool type {type} cannot be executed through the Messages bridge.` |
  | `unsupported_tool_choice` (hosted choice) | `Tools.cs:532-534` | `Hosted tool choice {type} cannot be represented by the Messages bridge.` |
  | `unsupported_responses_compaction` (compaction item) | `Items.cs:313-315` | `Compaction history cannot be replayed through the Messages bridge.` |
  | `unsupported_responses_state` (`item_reference`) | `Items.cs:317-319` | `item_reference requires server-side Responses state and is not resolvable by the Messages bridge.` |
  | `unsupported_apply_patch_grammar` (custom grammar) | `Tools.cs:327-329` | `Custom grammar for {name} cannot be represented by the Messages bridge.` |
  | `unsupported_structured_output` (`text.format.type`) | `OpenAiResponsesRequestDecoder.cs:362` | `text.format.type={type} is not supported by Messages.` |
  | `unsupported_responses_field` (unknown key) | `OpenAiResponsesRequestDecoder.cs:573-575` | `{path}.{property.Name} is not supported by the Responses-to-Messages bridge.` |

  The following Codes **keep the 0010a R1 message text verbatim on both targets by owner decision (L4)** (Chat wording
  stays even on the Messages target; they are shared payload-intent rejections and E rows pin them):
  `unsupported_responses_state` for
  `conversation`/`previous_response_id` (`conversation and previous_response_id must be resolved by the local
  emulator before Chat translation.`) and the `ResponsesMessagesRequest` store message below; `unsupported_max_tool_calls`
  (`max_tool_calls has no Chat Completions equivalent.`); `unsupported_safety_identifier` (`safety_identifier has no
  safe Chat Completions equivalent.`); `unsupported_prompt_cache_options` (`prompt_cache_options cannot be guaranteed
  through Chat Completions.`); `unsupported_prompt_cache_retention` (`prompt_cache_retention cannot be guaranteed
  through Chat Completions.`); `unsupported_truncation` (`truncation=auto cannot be represented through Chat
  Completions.`); `unsupported_responses_compaction` for the `context_management` array (`context_management cannot be
  represented through Chat Completions.`); `unsupported_service_tier` (`service_tier has no safe Chat Completions
  mapping.`); `unsupported_include` (`include={value} cannot be represented through Chat Completions.`); and all
  `invalid_*` / `unsupported_*_history` validation messages (which never mention Chat). `unsupported_input_image`
  (`{path}.image_url must be an HTTP(S) or data URL.`) and `invalid_responses_field` messages are identical on both
  targets. `ResponsesMessagesRequest`'s `unsupported_max_tokens` message for an absent max is
  `Responses request has no max_output_tokens and the model advertises no max_output_tokens.`; the Chat adapter's
  Chat-target message is `Chat request has no max_completion_tokens and the model advertises no max_output_tokens.`
- **`ResponsesMessagesRequest` (`GenerativePipeline`).** New static encoder parallel to `ResponsesChatBridgeRequest`:
  enforces the handler-ordered emulator-absent `store` rule: `store` must be JSON `false` (`facts.Root` property
  `store` kind False) else `400 invalid_request_error`, `param:"store"`, code `unsupported_responses_state`, message
  `store defaults to true and requires the local Responses emulator; set store=false for stateless Messages
  translation.` (0015 note below); applies `CopilotResponsesPatchPlan.ClampEffort` with effect
  `responses.reasoning_effort_lowered`; calls `OpenAiResponsesAdapter.Decode(..., target: Messages)`; encodes with
  `CopilotMessagesRequestEncoder`; returns encoded body/headers, combined effects (`decoded.Effects + encoded.Effects`),
  and the bridge context. `0015` (responses official emulator) is not landed on `2de43cb9` (`design.md` row
  Provisional): the 400 store rule applies; if 0015 lands before implementation, honor the emulator rule
  (`store:true` accepted when the emulator is enabled; the 400 applies only with the emulator absent) as a named
  conditional, not a silent change.

### C. Chat -> Responses (49 cases: 27 request + 12 response + 10 stream)

Root: `tests/Ghcp.CodecTests/Fixtures/CrossWire/ChatToResponses/`. Every request row has `<case>.request.json`,
`<case>.meta.json` (model/catalog/headers/row id), and exactly one of `<case>.expected.responses.json`,
`<case>.error.json` or `<case>.effects.json`; every response row has `response/<case>.upstream.json`,
`response/<case>.meta.json`, `response/<case>.expected.chat.json` (or `.expected.error.json`); every stream row has
`stream/<case>.upstream.sse`, `stream/<case>.meta.json`, `stream/<case>.expected.chat.sse` (or `.expected.error.sse`).
All files are claimed by `docs/evidence/0010b-cross-wire-cells/probes/fixtures.manifest.json`. The test class
names end in `Tests` (NamingGuard R7): `ChatToResponsesRequestTests.RequestCaseMatchesTheReference(<case>)` (27),
`ChatToResponsesResponseTests.ResponseCaseMatchesTheReference(<case>)` (12), and
`ChatToResponsesStreamTests.StreamCaseMatchesTheReference(<case>)` (10); each data source is one case per fixture
row, fully qualified `Ghcp.CodecTests.<Class>Tests.<Method>(<case>)`.

**Request rows (27; `ChatToResponsesRequestTests.RequestCaseMatchesTheReference`).**

| # | Case | Fixture (under `ChatToResponses/`) | Input / expected |
|---|---|---|---|
| 1 | `minimal-text` | `minimal-text.request.json` / `.expected.responses.json` | one user text string -> Responses `input` user item with string content, `parallel_tool_calls:true`, `store:false`, `max_output_tokens:null` |
| 2 | `system-developer-user-assistant` | `system-developer-user-assistant.request.json` / `.expected.responses.json` | system, developer, user, assistant text messages -> Responses input items, developer item `"role":"developer"` |
| 3 | `tool-calling-function-tools` | `tool-calling-function-tools.request.json` / `.expected.responses.json` | function tools incl. `strict:true` -> tools with `strict:true`, schema normalized by 0009 op3 rule; absent `parallel_tool_calls` -> `true` |
| 4 | `tool-choice-named` | `tool-choice-named.request.json` / `.expected.responses.json` | `tool_choice:{type:"function",function:{name:"lookup"}}` -> `{type:"function",name:"lookup"}` |
| 5 | `tool-choice-required` | `tool-choice-required.request.json` / `.expected.responses.json` | `tool_choice:"required"` -> `"required"` |
| 6 | `tool-choice-none` | `tool-choice-none.request.json` / `.expected.responses.json` | `tool_choice:"none"` -> `"none"` |
| 7 | `parallel-tool-calls` | `parallel-tool-calls.request.json` / `.expected.responses.json` | `parallel_tool_calls:false` -> top-level `false` (not `true`) |
| 8 | `image-data-url` | `image-data-url.request.json` / `.expected.responses.json` | user array `image_url` data URL -> Responses `input_image` data URL |
| 9 | `image-remote-url-400` | `image-remote-url-400.request.json` / `.error.json` | `http(s)` image URL -> 400 `invalid_request_error`, `param:"messages[0].content[1].image_url"`, code `unsupported_input_image_remote_url`, 0008 remote-image message |
| 10 | `tool-result-and-tool-call-history` | `tool-result-and-tool-call-history.request.json` / `.expected.responses.json` | assistant `tool_calls` + `role:"tool"` result -> `function_call` + `function_call_output` items with `call_id` |
| 11 | `max-completion-tokens-to-max-output-tokens` | `max-completion-tokens-to-max-output-tokens.request.json` / `.expected.responses.json` | `max_completion_tokens:128` -> `max_output_tokens:128` |
| 12 | `max-completion-tokens-absent` | `max-completion-tokens-absent.request.json` / `.expected.responses.json` | absent -> `max_output_tokens:null` (0009 encoder) |
| 13 | `temperature-top-p` | `temperature-top-p.request.json` / `.expected.responses.json` | `temperature`/`top_p` -> same fields on Responses body |
| 14 | `stop-400` | `stop-400.request.json` / `.error.json` | `stop:["END"]` -> 400 `translation_error`, code `unsupported_stop_sequences`, message `Chat stop cannot be forwarded through the Responses execution path.`, no `param` |
| 15 | `response-format-json-schema` | `response-format-json-schema.request.json` / `.expected.responses.json` | `response_format` json_schema with `name`/`schema` -> `text.format` |
| 16 | `response-format-json-object` | `response-format-json-object.request.json` / `.expected.responses.json` | `response_format:{type:"json_object"}` -> `text.format:{type:"json_object"}` (0009 `WriteTextFormat` `JsonObjectFormat` edit) |
| 17 | `response-format-description-strict` | `response-format-description-strict.request.json` / `.expected.responses.json` | json_schema `description`/`strict` -> `text.format` carries both |
| 18 | `reasoning-effort` | `reasoning-effort.request.json` / `.expected.responses.json` | `reasoning_effort:"high"` -> `reasoning:{effort:"high"}` per 0009 clamp/summary rules |
| 19 | `user-and-metadata` | `user-and-metadata.request.json` / `.expected.responses.json` | `user:"user_abc_account_session_s1"` -> `safety_identifier:"abc"`, `prompt_cache_key:"s1"`, `metadata:null` |
| 20 | `legacy-max-tokens-upgraded` | `legacy-max-tokens-upgraded.request.json` / `.expected.responses.json` + `.effects.json` | `max_tokens:64` -> `max_output_tokens:64`, effect `deprecated_field_upgraded:max_tokens` |
| 21 | `legacy-functions-upgraded` | `legacy-functions-upgraded.request.json` / `.expected.responses.json` + `.effects.json` | `functions` -> `tools`, effect `deprecated_field_upgraded:functions` |
| 22 | `legacy-assistant-function-call-upgraded` | `legacy-assistant-function-call-upgraded.request.json` / `.expected.responses.json` + `.effects.json` | assistant `function_call` -> `function_call` item with `call_fn_1`, effect `deprecated_field_upgraded:messages[*].function_call` |
| 23 | `legacy-role-function-upgraded` | `legacy-role-function-upgraded.request.json` / `.expected.responses.json` + `.effects.json` | assistant `function_call` + `role:"function"` -> `function_call` + `function_call_output` with matching `call_fn_1`, effects for function_call and role |
| 24 | `n-400` | `n-400.request.json` / `.error.json` | `n:2` -> 400 `translation_error`, code `unsupported_n` |
| 25 | `penalties-logprobs-logit-bias-seed-400` | `penalties-logprobs-logit-bias-seed-400.cases.json` | multi-subcase fixture (5 subcases): `frequency_penalty:0.5`/`presence_penalty:0.5`/`logit_bias:{"1":1}` -> `unsupported_sampling`; `logprobs:true`/`top_logprobs:2` -> `unsupported_logprobs`; `seed:7` -> `unsupported_seed` (400 `translation_error`, no param) |
| 26 | `neutral-sampling-values-dropped` | `neutral-sampling-values-dropped.request.json` / `.expected.responses.json` + `.effects.json` | `n:1`, penalties 0, `logit_bias:{}`, `logprobs:false`, `top_logprobs:0`, null seed -> effects `lossy_field_ignored:n` etc. for each present neutral field |
| 27 | `unknown-field-lossy-counted` | `unknown-field-lossy-counted.request.json` / `.expected.responses.json` + `.effects.json` | unknown root field `custom_extension` + unmapped `user:"plain-user"` -> effects `lossy_field_ignored:custom_extension` and `lossy_field_ignored:user` |

`penalties-logprobs-logit-bias-seed-400.cases.json` is one row with subcases `[{"name":"frequency_penalty","request":...,
"error":{...}}, ...]`; the row counts as one case in the threshold. `neutral-sampling-values-dropped` includes each
field explicitly; `unknown-field-lossy-counted` pins both a root extension and the unmapped `user` loss.

**Response rows (12; `ChatToResponsesResponseTests.ResponseCaseMatchesTheReference`).**

| # | Case | Fixture (under `ChatToResponses/response/`) | Upstream -> expected Chat |
|---|---|---|---|
| 1 | `non-stream-text` | `non-stream-text.upstream.json` / `.expected.chat.json` | Responses text output -> `message.content` string, `finish_reason:"stop"` |
| 2 | `non-stream-tool-calls` | `non-stream-tool-calls.upstream.json` / `.expected.chat.json` | Responses `function_call` item -> Chat `tool_calls` with `id`/`name`/`arguments`, `finish_reason:"tool_calls"`; the upstream `arguments` string is whitespace-bearing and copied verbatim (not canonicalized) |
| 3 | `non-stream-reasoning-text` | `non-stream-reasoning-text.upstream.json` / `.expected.chat.json` | Responses `reasoning` item summary -> `message.reasoning_text` (no `content` when only reasoning); a second reasoning item with no/empty summary is omitted (no `"Thinking..."` placeholder) |
| 4 | `non-stream-refusal` | `non-stream-refusal.upstream.json` / `.expected.chat.json` | Responses `refusal` content part -> Chat `RefusalPart` -> `message.refusal`, `content:null`, `finish_reason:"stop"` |
| 5 | `finish-stop` | `finish-stop.upstream.json` / `.expected.chat.json` | `status:"completed"` -> `finish_reason:"stop"` |
| 6 | `finish-length` | `finish-length.upstream.json` / `.expected.chat.json` | `status:"incomplete"`, `incomplete_details.reason:"max_output_tokens"` -> `finish_reason:"length"` |
| 7 | `finish-tool-calls` | `finish-tool-calls.upstream.json` / `.expected.chat.json` | completed function call -> `finish_reason:"tool_calls"` |
| 8 | `finish-content-filter` | `finish-content-filter.upstream.json` / `.expected.chat.json` | `incomplete_details.reason:"content_filter"` -> Chat target `ContentFilter` -> `finish_reason:"content_filter"` (0009 target keeps `end_turn`) |
| 9 | `finish-failed-error` | `finish-failed-error.upstream.json` / `.expected.error.json` | `status:"failed"` -> Chat target `Failed` -> 502 `translation_error`, code `upstream_responses_error`, message `Upstream Responses returned an error finish reason.`, no `param` |
| 10 | `usage-mapping` | `usage-mapping.upstream.json` / `.expected.chat.json` | Responses usage -> Chat `prompt_tokens=input_tokens` (inclusive), `completion_tokens=output_tokens`, `total_tokens = total_tokens ?? input+output`, cached detail, `reasoning_tokens` from `output_tokens_details` (scope F) |
| 11 | `envelope-fields` | `envelope-fields.upstream.json` / `.expected.chat.json` | `id` verbatim, `object:"chat.completion"`, finite `created`, `model` served, `system_fingerprint` omitted |
| 12 | `upstream-invalid-json-500` | `upstream-invalid-json-500.upstream.json` / `.expected.error.json` | unparsable 2xx body -> 500 `error` (runtime invalid-JSON message; no translated frames) |

**Stream rows (10; `ChatToResponsesStreamTests.StreamCaseMatchesTheReference`).**

| # | Case | Fixture (under `ChatToResponses/stream/`) | Upstream -> expected Chat SSE |
|---|---|---|---|
| 1 | `stream-text-deltas` | `stream-text-deltas.upstream.sse` / `.expected.chat.sse` | Responses text deltas -> role chunk then content delta chunks, final stop, `[DONE]` |
| 2 | `stream-reasoning-deltas` | `stream-reasoning-deltas.upstream.sse` / `.expected.chat.sse` | Responses reasoning summary deltas -> `reasoning_text` deltas (role first); a second reasoning item with no/empty summary emits no `reasoning_text` delta (no `"Thinking..."` placeholder) |
| 3 | `stream-tool-args` | `stream-tool-args.upstream.sse` / `.expected.chat.sse` | Responses function-call argument deltas -> Chat `tool_calls` deltas verbatim, `finish_reason:"tool_calls"` |
| 4 | `stream-refusal-delta` | `stream-refusal-delta.upstream.sse` / `.expected.chat.sse` | Responses `response.refusal.delta`/`done` -> `PartStarted(Refusal)`/`RefusalDeltaEvent`/`PartCompleted` -> Chat `refusal` deltas, finish stop |
| 5 | `stream-usage-tail` | `stream-usage-tail.upstream.sse` / `.expected.chat.sse` | usage only in `response.completed` held until final; with `include_usage:true` usage chunk after finish, then `[DONE]` |
| 6 | `stream-done-marker` | `stream-done-marker.upstream.sse` / `.expected.chat.sse` | terminal `[DONE]` after final chunk; no frames after |
| 7 | `stream-length-incomplete` | `stream-length-incomplete.upstream.sse` / `.expected.chat.sse` | `response.incomplete` max_output_tokens -> `finish_reason:"length"` |
| 8 | `stream-failed-error` | `stream-failed-error.upstream.sse` / `.expected.error.sse` | `response.failed` -> one `data: {"error":...}` frame, no `[DONE]` |
| 9 | `stream-keepalive-ignored` | `stream-keepalive-ignored.upstream.sse` / `.expected.chat.sse` | Responses `ping` -> no Chat frame; surrounding text frames unchanged |
| 10 | `stream-upstream-error` | `stream-upstream-error.upstream.sse` / `.expected.error.sse` | Responses `error` event -> one Chat error data frame, no `[DONE]` |

### D. Chat -> Messages (38 cases: 28 request + 5 response + 5 stream)

Root: `tests/Ghcp.CodecTests/Fixtures/CrossWire/ChatToMessages/`. Same file convention as ChatToResponses, with
`.expected.messages.json` for request rows and `.expected.chat.json` / `.expected.chat.sse` for response rows.

**Request rows (28; `ChatToMessagesRequestTests.RequestCaseMatchesTheReference`).**

| # | Case | Fixture (under `ChatToMessages/`) | Input / expected upstream Messages body |
|---|---|---|---|
| 1 | `minimal-text` | `minimal-text.request.json` / `.expected.messages.json` | user text -> `{model,max_tokens:<catalog default>,messages:[{role:"user",content:[{type:"text",text}]}]}`; headers `X-Initiator: agent` |
| 2 | `system-developer-to-system` | `system-developer-to-system.request.json` / `.expected.messages.json` | system + developer messages -> top-level `system` text blocks in order, removed from `messages` |
| 3 | `tool-calling-tools` | `tool-calling-tools.request.json` / `.expected.messages.json` | function tools (strict false/absent) -> `{name,description?,input_schema}`; strict omitted |
| 4 | `tool-choice-mapping` | `tool-choice-mapping.cases.json` | multi-subcase auto/none/required/named -> `auto`/`none`/`any`/`{type:"tool",name}` |
| 5 | `parallel-tool-calls-false` | `parallel-tool-calls-false.request.json` / `.expected.messages.json` | `parallel_tool_calls:false` -> `tool_choice` `disable_parallel_tool_use:true` (auto choice when absent) |
| 6 | `tool-result-history` | `tool-result-history.request.json` / `.expected.messages.json` | assistant `tool_calls` -> `tool_use`; `role:"tool"` -> user `tool_result` group with `tool_use_id` and content |
| 7 | `image-data-url` | `image-data-url.request.json` / `.expected.messages.json` | data URL -> `image` base64 source (`media_type`,`data`) |
| 8 | `image-remote-url-400` | `image-remote-url-400.request.json` / `.error.json` | `http(s)` URL -> 400 `translation_error`, code `unsupported_input_image`, no `param` |
| 9 | `max-completion-tokens-to-max-tokens` | `max-completion-tokens-to-max-tokens.request.json` / `.expected.messages.json` | `max_completion_tokens:128` -> `max_tokens:128` |
| 10 | `max-completion-tokens-absent-catalog-default` | `max-completion-tokens-absent-catalog-default.request.json` / `.expected.messages.json` | absent -> catalog `limits.max_output_tokens` (32000) |
| 11 | `response-format-json-schema` | `response-format-json-schema.request.json` / `.expected.messages.json` | `json_schema` name/schema -> `output_config.format:{type:"json_schema",schema}`, name dropped |
| 12 | `response-format-json-object-400` | `response-format-json-object-400.request.json` / `.error.json` | `json_object` -> 400 `translation_error`, code `unsupported_structured_output` |
| 13 | `response-format-description-strict-400` | `response-format-description-strict-400.request.json` / `.error.json` | schema `description`/`strict` -> 400 `translation_error`, code `unsupported_structured_output` |
| 14 | `reasoning-effort` | `reasoning-effort.request.json` / `.expected.messages.json` | `reasoning_effort:"high"` -> `output_config:{effort:"high"}` |
| 15 | `thinking-budget` | `thinking-budget.request.json` / `.expected.messages.json` | `thinking_budget:2048` -> `thinking:{type:"enabled",budget_tokens:2048}` |
| 16 | `user-to-metadata-user-id` | `user-to-metadata-user-id.request.json` / `.expected.messages.json` | `user:"u"` -> `metadata:{user_id:"u"}` |
| 17 | `stop-to-stop-sequences` | `stop-to-stop-sequences.request.json` / `.expected.messages.json` | `stop` -> `stop_sequences` |
| 18 | `unsupported-n-400` | `unsupported-n-400.cases.json` | multi-subcase n/penalties/logit_bias/logprobs/top_logprobs/seed -> 400 `translation_error` codes `unsupported_n`, `unsupported_sampling`, `unsupported_logprobs`, `unsupported_seed` |
| 19 | `legacy-max-tokens-upgraded` | `legacy-max-tokens-upgraded.request.json` / `.expected.messages.json` + `.effects.json` | `max_tokens:64` -> `max_tokens:64`, effect `deprecated_field_upgraded:max_tokens` |
| 20 | `unknown-field-lossy` | `unknown-field-lossy.request.json` / `.expected.messages.json` + `.effects.json` | unknown root field -> `lossy_field_ignored:<path>` |
| 21 | `legacy-assistant-function-call-upgraded` | `legacy-assistant-function-call-upgraded.request.json` / `.expected.messages.json` + `.effects.json` | assistant `function_call` -> `tool_use`, effect `deprecated_field_upgraded:messages[*].function_call` |
| 22 | `legacy-role-function-upgraded` | `legacy-role-function-upgraded.request.json` / `.expected.messages.json` + `.effects.json` | assistant function_call + role function -> `tool_use` + `tool_result` user message, effects for both |
| 23 | `neutral-sampling-values-dropped` | `neutral-sampling-values-dropped.request.json` / `.expected.messages.json` + `.effects.json` | neutral sampling values -> counted `lossy_field_ignored:<path>` |
| 24 | `tool-strict-400` | `tool-strict-400.request.json` / `.error.json` | function tool `strict:true` -> 400 `translation_error`, code `unsupported_tool_strict` |
| 25 | `max-completion-tokens-absent-no-limit-400` | `max-completion-tokens-absent-no-limit-400.request.json` / `.error.json` | absent max tokens + catalog without limit -> 400 `translation_error`, code `unsupported_max_tokens`, message `Chat request has no max_completion_tokens and the model advertises no max_output_tokens.` |
| 26 | `system-non-text-400` | `system-non-text-400.request.json` / `.error.json` | non-text part in system/developer -> 400 `translation_error`, code `unsupported_input_content` |
| 27 | `stream-options-lossy` | `stream-options-lossy.request.json` / `.expected.messages.json` + `.effects.json` | `stream_options` -> effect `lossy_field_ignored:stream_options` (not forwarded; `include_usage` drives the Chat response usage chunk) |
| 28 | `tool-arguments-invalid-400` | `tool-arguments-invalid-400.request.json` / `.error.json` | assistant `tool_calls` arguments not a JSON object -> 400 `translation_error`, code `unsupported_tool_arguments`, message `Chat tool call arguments must be a JSON object string.` |

**Response rows (5; `ChatToMessagesResponseTests.ResponseCaseMatchesTheReference`).**

| # | Case | Fixture (under `ChatToMessages/response/`) | Upstream Messages -> expected Chat |
|---|---|---|---|
| 1 | `non-stream-text` | `non-stream-text.upstream.json` / `.expected.chat.json` | `content:[{type:"text"}]` -> Chat `message.content` text, `finish_reason:"stop"` |
| 2 | `non-stream-thinking` | `non-stream-thinking.upstream.json` / `.expected.chat.json` | `thinking` block + signature -> Chat `reasoning_text` (signature not exposed in Chat) |
| 3 | `non-stream-tool-use` | `non-stream-tool-use.upstream.json` / `.expected.chat.json` | `tool_use` -> Chat `tool_calls`, `finish_reason:"tool_calls"` |
| 4 | `stop-reasons` | `stop-reasons.cases.json` | multi-subcase `end_turn`/`max_tokens`/`stop_sequence`/`tool_use`/`pause_turn`/`refusal`/`model_context_window_exceeded`/unknown -> Chat finish `stop`/`length`/`stop`/`tool_calls`/`stop`/`stop`/`stop`/`stop` |
| 5 | `usage-mapping` | `usage-mapping.upstream.json` / `.expected.chat.json` | Messages input/cache/output usage -> Chat prompt/completion/total + cached details per scope F |

**Stream rows (5; `ChatToMessagesStreamTests.StreamCaseMatchesTheReference`).**

| # | Case | Fixture (under `ChatToMessages/stream/`) | Upstream Messages SSE -> expected Chat SSE |
|---|---|---|---|
| 1 | `stream-text` | `stream-text.upstream.sse` / `.expected.chat.sse` | message_start/content deltas/message_delta/message_stop -> role chunk, content deltas, finish, optional usage, `[DONE]` |
| 2 | `stream-thinking` | `stream-thinking.upstream.sse` / `.expected.chat.sse` | thinking_delta -> `reasoning_text` deltas, signature_delta ignored, finish |
| 3 | `stream-tool-use` | `stream-tool-use.upstream.sse` / `.expected.chat.sse` | input_json_delta fragments -> Chat `tool_calls` deltas, `finish_reason:"tool_calls"` |
| 4 | `stream-usage-and-stop` | `stream-usage-and-stop.upstream.sse` / `.expected.chat.sse` | message_delta `stop_reason:"max_tokens"` + output usage, message_stop -> finish `"length"` then usage chunk (`include_usage:true`), `[DONE]` |
| 5 | `stream-error-event` | `stream-error-event.upstream.sse` / `.expected.error.sse` | Messages `event: error` -> one Chat `data: {"error":{"message":...,"type":"translation_error","code":<error.type>}}` frame, no `[DONE]` |

### E. Responses -> Messages (31 cases: 21 request + 5 response + 5 stream)

Root: `tests/Ghcp.CodecTests/Fixtures/CrossWire/ResponsesToMessages/`. Request rows produce
`.expected.messages.json` / `.error.json` / `.effects.json`; response rows produce `.expected.responses.json`;
stream rows produce `.expected.responses.sse`. Flow: `ResponsesMessagesRequest` -> 0010a decoder (Messages target) ->
`CopilotMessagesRequestEncoder` -> Messages wire; response: Messages decoders -> IR -> 0010a Responses encoders
with `OpenAiResponsesBridgeContext`. Payload-intent rejection codes and HTTP/error types are the 0010a R1 codes;
the Messages-target message text is exactly the scope B "Messages-target error text" table (rows 13-15 pin the
representative cases; validator-first `top_k`/unknown-field validation stays the existing 0010a validator text);
the cell-specific rows below pin the Messages wire outcomes.

**Request rows (21; `ResponsesToMessagesRequestTests.RequestCaseMatchesTheReference`).**

| # | Case | Fixture (under `ResponsesToMessages/`) | Input / expected upstream Messages body |
|---|---|---|---|
| 1 | `minimal-text` | `minimal-text.request.json` / `.expected.messages.json` | `store:false`, one user input -> `model`, `max_tokens` catalog default, user text; headers `X-Initiator: agent`; `user` -> `metadata.user_id` when present |
| 2 | `instructions-system` | `instructions-system.request.json` / `.expected.messages.json` | `instructions` -> top-level `system` text blocks |
| 3 | `tool-calling-tools` | `tool-calling-tools.request.json` / `.expected.messages.json` | Responses function tools -> Messages tools `{name,description?,input_schema}` |
| 4 | `tool-choice-mapping` | `tool-choice-mapping.cases.json` | multi-subcase auto/none/required/named + `parallel_tool_calls:false` -> Messages choices with `disable_parallel_tool_use` |
| 5 | `tool-result-history` | `tool-result-history.request.json` / `.expected.messages.json` | `function_call` + `function_call_output` items -> assistant `tool_use` + user `tool_result` |
| 6 | `image-data-url` | `image-data-url.request.json` / `.expected.messages.json` | data URL `input_image` -> Messages base64 image block |
| 7 | `max-output-tokens-to-max-tokens` | `max-output-tokens-to-max-tokens.request.json` / `.expected.messages.json` | `max_output_tokens:128` -> `max_tokens:128` |
| 8 | `max-output-tokens-absent-default` | `max-output-tokens-absent-default.request.json` / `.expected.messages.json` | absent -> catalog `limits.max_output_tokens` (32000) as `max_tokens` (clamped if over limit) |
| 9 | `response-format-json-schema` | `response-format-json-schema.request.json` / `.expected.messages.json` | `text.format:{type:"json_schema",name,schema}` -> `output_config.format` with name dropped |
| 10 | `response-format-json-object-400` | `response-format-json-object-400.request.json` / `.error.json` | `text.format:{type:"json_object"}` -> 400 `translation_error`, code `unsupported_structured_output` |
| 11 | `reasoning-effort` | `reasoning-effort.request.json` / `.expected.messages.json` | `reasoning.effort:"high"` -> `output_config:{effort:"high"}` (0010a clamp/validate) |
| 12 | `store-not-false-400` | `store-not-false-400.cases.json` | store absent and `store:true` -> 400 `invalid_request_error`, `param:"store"`, code `unsupported_responses_state`, message `store defaults to true and requires the local Responses emulator; set store=false for stateless Messages translation.`; capture count 0 in Host |
| 13 | `prompt-cache-retention-400` | `prompt-cache-retention-400.request.json` / `.error.json` | `prompt_cache_retention` -> 400 `translation_error`, code `unsupported_prompt_cache_retention`, message `prompt_cache_retention cannot be guaranteed through Chat Completions.` (0010a R1 text kept verbatim on both targets by owner decision; L4) |
| 14 | `hosted-item-400` | `hosted-item-400.request.json` / `.error.json` | hosted input item -> 400 `translation_error`, code `unsupported_hosted_tool`, message `Input item type {type} cannot be represented by the Messages bridge.` |
| 15 | `unknown-field-400` | `unknown-field-400.request.json` / `.error.json` | unknown payload key -> 400 `translation_error`, code `unsupported_responses_field`, message `{path}.{property.Name} is not supported by the Responses-to-Messages bridge.` |
| 16 | `tool-namespace-alias` | `tool-namespace-alias.request.json` / `.expected.messages.json` | namespaced/custom Responses tools -> aliased Messages `tools[0].name` from the 0010a alias registry; response reverse map via `OpenAiResponsesBridgeContext` |
| 17 | `parallel-tool-calls` | `parallel-tool-calls.request.json` / `.expected.messages.json` | `parallel_tool_calls:false` with no `tool_choice` -> `{"type":"auto","disable_parallel_tool_use":true}` |
| 18 | `image-http-url-400` | `image-http-url-400.request.json` / `.error.json` | HTTP(S) `input_image` -> 400 `translation_error`, code `unsupported_input_image` |
| 19 | `custom-tool-alias` | `custom-tool-alias.request.json` / `.expected.messages.json` | Responses custom `{input}` tool -> aliased function tool with string input schema (0010a mapping) |
| 20 | `lossy-fields-counted` | `lossy-fields-counted.request.json` / `.expected.messages.json` + `.effects.json` | `include`/`text.verbosity`/`client_metadata`/`prompt_cache_key`/reasoning summary -> 0010a R1 counted effects (`lossy_include`, `lossy_text_verbosity`, etc.) |
| 21 | `tool-strict-400` | `tool-strict-400.request.json` / `.error.json` | function tool `strict:true` -> 400 `translation_error`, code `unsupported_tool_strict` |

**Response rows (5; `ResponsesToMessagesResponseTests.ResponseCaseMatchesTheReference`).**

| # | Case | Fixture (under `ResponsesToMessages/response/`) | Upstream Messages -> expected Responses |
|---|---|---|---|
| 1 | `non-stream-text` | `non-stream-text.upstream.json` / `.expected.responses.json` | text -> Responses `message` output, `status:"completed"` |
| 2 | `non-stream-tool-call` | `non-stream-tool-call.upstream.json` / `.expected.responses.json` | `tool_use` -> Responses `function_call` item with reverse-mapped name/namespace and `status:"completed"` |
| 3 | `non-stream-thinking` | `non-stream-thinking.upstream.json` / `.expected.responses.json` | `thinking` block -> Responses `reasoning` item `{id:"rs_...",type:"reasoning",summary:[{type:"summary_text",text}],status:"completed"}` before message |
| 4 | `stop-reasons` | `stop-reasons.cases.json` | multi-subcase `end_turn`/`stop_sequence`/`tool_use`/`pause_turn`/`refusal` -> completed; `max_tokens`/`model_context_window_exceeded` -> incomplete `max_output_tokens`; unknown -> 502 `unknown_finish_reason` |
| 5 | `usage-mapping` | `usage-mapping.upstream.json` / `.expected.responses.json` | Messages usage -> Responses `input_tokens` (sum), `input_tokens_details.cached_tokens`, `output_tokens`, `total_tokens` per scope F |

**Stream rows (5; `ResponsesToMessagesStreamTests.StreamCaseMatchesTheReference`).**

| # | Case | Fixture (under `ResponsesToMessages/stream/`) | Upstream Messages SSE -> expected Responses SSE |
|---|---|---|---|
| 1 | `stream-text` | `stream-text.upstream.sse` / `.expected.responses.sse` | message_start/text deltas/message_delta/message_stop -> `response.created`..`response.completed` with sequence numbers |
| 2 | `stream-thinking` | `stream-thinking.upstream.sse` / `.expected.responses.sse` | thinking_delta -> `response.output_item.added` (reasoning), `response.reasoning_summary_part.added`, `response.reasoning_summary_text.delta`/done, then text item |
| 3 | `stream-tool-use` | `stream-tool-use.upstream.sse` / `.expected.responses.sse` | input_json_delta -> `response.output_item.added`/`response.function_call_arguments.delta`/done, completed |
| 4 | `stream-usage-stop` | `stream-usage-stop.upstream.sse` / `.expected.responses.sse` | message_delta usage/stop + message_stop -> usage in `response.completed`, sequence monotonic |
| 5 | `stream-error` | `stream-error.upstream.sse` / `.expected.responses.sse` | Messages `event: error` -> Responses `error` event with code from `error.type` then `response.failed`, no frames after |

### F. CrossWireUsage, matrix, Host parity, mock, smoke, fixtures and evidence

**CrossWireUsage (8 cases; `CrossWireUsageTests.UsageCaseMatchesTheReference(<case>)`).** Root
`tests/Ghcp.CodecTests/Fixtures/CrossWire/Usage/`; each row has `.<dialect>.upstream.json` or `.upstream.sse` and
`.expected.<chat|responses>.json|sse`; `responses-to-chat-*` re-use the 0010a bridge decoders/encoders (no 0010b
product code) to pin the four-direction matrix. All run through the real decoders/encoders; expected files carry the
client usage object (or its absence/null) and full client envelope.

| # | Case | Fixture (under `Usage/`) | Direction / expectation |
|---|---|---|---|
| 1 | `chat-to-responses-nonstream` | `chat-to-responses-nonstream.upstream.json` / `.expected.chat.json` | Responses upstream -> Chat client: `prompt_tokens=input_tokens`, `completion_tokens=output_tokens`, `total_tokens=total_tokens ?? input+output`; the fixture reports `input_tokens_details.cached_tokens` -> `prompt_tokens_details.cached_tokens` and `output_tokens_details.reasoning_tokens` -> `completion_tokens_details.reasoning_tokens` |
| 2 | `chat-to-responses-stream` | `chat-to-responses-stream.upstream.sse` / `.expected.chat.sse` | usage only in `response.completed` -> held to final Chat usage chunk then `[DONE]` |
| 3 | `chat-to-messages-nonstream` | `chat-to-messages-nonstream.upstream.json` / `.expected.chat.json` | Messages upstream -> Chat client: `prompt_tokens=input+cache_read+cache_creation`, cached= cache_read, completion=output, total=prompt+completion; absent usage -> no `usage` |
| 4 | `chat-to-messages-stream` | `chat-to-messages-stream.upstream.sse` / `.expected.chat.sse` | Messages stream usage merged from message_start/message_delta -> Chat usage chunk |
| 5 | `responses-to-chat-nonstream` | `responses-to-chat-nonstream.upstream.json` / `.expected.responses.json` | 0010a bridge Chat upstream -> Responses client (0010a `parseUpstreamUsage`): input/output/total/cached/reasoning; absent/null prompt or total -> `usage:null` |
| 6 | `responses-to-chat-stream` | `responses-to-chat-stream.upstream.sse` / `.expected.responses.sse` | 0010a bridge streaming usage-only tail -> `response.completed` usage |
| 7 | `responses-to-messages-nonstream` | `responses-to-messages-nonstream.upstream.json` / `.expected.responses.json` | Messages upstream -> Responses client: input=sum, cached=cache_read, output, total=input+output; no reasoning detail |
| 8 | `responses-to-messages-stream` | `responses-to-messages-stream.upstream.sse` / `.expected.responses.sse` | Messages stream usage -> `response.completed` usage with the same sums |

`chat-to-responses-nonstream` explicitly reports `input_tokens_details.cached_tokens` (and
`output_tokens_details.reasoning_tokens`), so `n011` removes a non-zero `prompt_tokens_details.cached_tokens` from
that fixture's expected Chat usage and fails the row.

**Matrix / selection / harness classes (Codec).** `ThreeByThreeMatrixTests` is inherited from 0010a, threshold 18;
its six cross-wire rows in `Fixtures/ResponsesChatBridge/selection.oracle.json` are updated in place by the 0010a
generator delta (see section H and M1) to the 0010b state
(`chat-messages-*` -> translated CopilotMessages, `chat-responses-*` -> translated CopilotResponses,
`responses-messages-*` -> translated CopilotMessages for both `default` and `flagged`; `responses-chat` rows keep
their bridge flag-on assertion; `ThreeByThreeMatrixTests.SelectionMatchesPinnedReference` uses the 3-arg overload,
which now runs reach on because `DisableCrossWireReach` defaults false). `CrossWireSelectionConfigTests` 5 cases
are above. `CrossWireProvenanceTests` 3: `FixtureManifestClaimsEveryFile`, `ProbeManifestClaimsInputsOutputs`,
`OracleAndThresholdShaClaims`. `CrossWireThresholdsTests` 1: `ThresholdsMatchContract` (committed thresholds equal
`probes/count-thresholds.oracle.json`). `CrossWireMutationPlanTests` 1: `EveryRowHasIdAndCaught`.
`CrossWireMatrixCoverageTests` 3: `ChatToResponsesRowsMatchFixtures` (27/12/10), `ChatToMessagesRowsMatchFixtures`
(28/5/5), `ResponsesToMessagesRowsMatchFixtures` (21/5/5), each parsing the goal's tables into
`probes/matrix-rows.oracle.json` (mdast + GFM) and asserting the fixture-to-row bijection and no unclaimed fixture.

**Mock and smoke.** Add `/chat/completions` to `gpt-4.1`'s `supported_endpoints` in `MockEndpointMap.cs:61`
(becomes `["/chat/completions","/responses"]`, the S1/S2 baseline shape; `0008` Responses cases still take `/responses`
before the cross-wire steps; 0007a/0010a native tests use explicit models). Do **not** add a model-keyed
`/v1/messages` branch: S3 (non-stream) and S4 (stream) are deterministic text bodies for every `/v1/messages` model
(`MockEndpointMap.cs:572-576`), and the new Host/smoke cases assert the captured request model `claude-sonnet-4.5`,
path `/v1/messages`, and the decoded S3/S4 text; tool cases assert the captured request body and use S3's text response.
Do **not** add `limits.max_output_tokens` to the mock's `claude-sonnet-4.5` (`MockEndpointMap.cs:59`): the mock
catalogue keeps its pre-0010b shape (no native clamp-op change for existing Messages tests/smoke), and every
Messages-target Host/smoke request sends an explicit max (`max_completion_tokens:128` for Chat, `max_output_tokens:128`
for Responses), so the encoder never needs a catalog default there; the Host rows drop their former "`max_tokens`
default" assertion and assert the captured `max_tokens:128`. Codec rows still pin catalog-default behavior with their
own fixture catalogs (`C`/`D`/`E`).
No new benchmark scenario and no edit to `bench/scenarios`. `SmokeChat.fs` gains three cases, names:
`cross-wire-chat-responses` (`mock-responses-only`, request `{"model":"mock-responses-only","messages":[{"role":"user","content":"hello"}],"stream":true}` -> `/responses` capture model/path, Chat SSE `[DONE]` and text), `cross-wire-chat-messages` (`claude-sonnet-4.5`, same request -> `/v1/messages` capture, Chat SSE deltas + `[DONE]`), `cross-wire-responses-messages` (`claude-sonnet-4.5`, `store:false`, `input` text, `stream:true` -> `/v1/messages` capture, Responses SSE `response.created` + `response.completed`).
`cross-wire-chat-messages` sends `max_completion_tokens:128` and `cross-wire-responses-messages` sends
`max_output_tokens:128` (both assert captured `max_tokens:128`); `cross-wire-chat-responses` has no max.
`docs/evidence/0010b-cross-wire-cells/smoke-expected.json` is
`["cross-wire-chat-responses","cross-wire-chat-messages","cross-wire-responses-messages"]`; `Smoke.fs` runs the
existing 0010a bridge case unchanged.

**Host parity classes.** Root `tests/Ghcp.HostTests/Fixtures/CrossWire/`; `Parity/<case>.{request,meta,expected}.json`
(11 cases) and `ReachOff/<case>.{request,meta,expected}.json` (3 cases). `CrossWireParityTests` is default-config only
(no new `HostFixture` parameter; compiles on the base) and `CrossWireReachOffTests` uses the new head-only
`HostFixture.StartAsync` `crossWireReach` parameter (default true). All class tests carry `[Timeout(10_000)]`.

| Class | # | Method | Fixture `Parity/` or `ReachOff/` | Model / path / assertion |
|---|---|---|---|---|
| `CrossWireParityTests` | 1 | `ChatToResponsesMinimal` | `Parity/chat-to-responses-minimal.*` | Chat `mock-responses-only` -> 200 Chat JSON from `/responses` default non-stream body; capture path `/responses`, model `mock-responses-only`, body `input`/`store:false` |
| `CrossWireParityTests` | 2 | `ChatToResponsesTool` | `Parity/chat-to-responses-tool.*` | Chat request with tools -> 200; capture `/responses` tools transformed (`strict`/schema), model; response Chat text |
| `CrossWireParityTests` | 3 | `ChatToResponsesStream` | `Parity/chat-to-responses-stream.*` | stream true -> 200 `text/event-stream`; capture `/responses`; Chat SSE role/finish/`[DONE]` and S6 text |
| `CrossWireParityTests` | 4 | `ChatToMessagesMinimal` | `Parity/chat-to-messages-minimal.*` | Chat `claude-sonnet-4.5` with `max_completion_tokens:128` -> 200 Chat JSON from S3; capture `/v1/messages`, model, `max_tokens:128`, `X-Initiator: agent` |
| `CrossWireParityTests` | 5 | `ChatToMessagesTool` | `Parity/chat-to-messages-tool.*` | tools with `max_completion_tokens:128` -> capture `/v1/messages` tools and `max_tokens:128`; 200 Chat JSON |
| `CrossWireParityTests` | 6 | `ChatToMessagesStream` | `Parity/chat-to-messages-stream.*` | stream true with `max_completion_tokens:128` -> 200 SSE; capture `/v1/messages`; Chat SSE deltas + `[DONE]` (`include_usage` if requested) |
| `CrossWireParityTests` | 7 | `ResponsesToMessagesMinimal` | `Parity/responses-to-messages-minimal.*` | Responses `claude-sonnet-4.5`, `store:false`, `max_output_tokens:128` -> 200 Responses JSON from S3; capture `/v1/messages`, model, `max_tokens:128`, headers |
| `CrossWireParityTests` | 8 | `ResponsesToMessagesTool` | `Parity/responses-to-messages-tool.*` | Responses tools with `max_output_tokens:128` -> capture `/v1/messages` tools alias and `max_tokens:128`; 200 Responses JSON |
| `CrossWireParityTests` | 9 | `ResponsesToMessagesStream` | `Parity/responses-to-messages-stream.*` | stream true with `max_output_tokens:128` -> 200 Responses SSE (`response.created`..`response.completed`); capture `/v1/messages` |
| `CrossWireParityTests` | 10 | `FallbackToSameWireResponsesTargetSucceeds` | `Parity/fallback-same-wire.*` | Chat `mock-responses-only` fallback to `grok-4.5`; script first `/responses` 529 then default 200 -> 200, 2 captures `/responses` (models `mock-responses-only`, `grok-4.5`) |
| `CrossWireParityTests` | 11 | `FallbackToDifferentWireRejected` | `Parity/fallback-different-wire.*` | Chat `mock-responses-only` fallback to `mock-chat-responses` (Chat selects `/chat/completions`) -> 529 source error, 1 capture, no fallback dispatch |
| `CrossWireReachOffTests` | 1 | `ChatOnResponsesOnlyModelStaysChatPassthroughWithReachOff` | `ReachOff/chat-responses-only.*` | `crossWireReach:false`; Chat `mock-responses-only` -> 200, capture `/chat/completions` |
| `CrossWireReachOffTests` | 2 | `ChatOnMessagesOnlyModelStaysChatPassthroughWithReachOff` | `ReachOff/chat-messages-only.*` | `crossWireReach:false`; Chat `claude-sonnet-4.5` -> 200, capture `/chat/completions` |
| `CrossWireReachOffTests` | 3 | `ResponsesOnMessagesOnlyModelReturns400WithReachOff` | `ReachOff/responses-messages-only.*` | `crossWireReach:false`; Responses `claude-sonnet-4.5` `store:false` -> 400 `invalid_request_error`, `param:"model"`, message `The selected model does not support the responses endpoint.`, capture count 0 |

### G. Evidence and harness tooling

`docs/evidence/0010b-cross-wire-cells.md` plus its directory; `evidence-guard` passes. Layout:

- `docs/evidence/0010b-cross-wire-cells/count-thresholds.json` (above table), `smoke-expected.json`.
- `docs/evidence/0010b-cross-wire-cells/probes/`: `parse-cross-wire-tables.ts` (mdast+GFM; parses the filtered counts
  table and the four row tables into `matrix-rows.oracle.json` and `count-thresholds.oracle.json`),
  `parse-mutation-plan.ts` (parses the goal mutation table and the evidence mutation table into
  `mutation-plan.json`), `claim-fixtures.ts` (sha256-claims every `Fixtures/CrossWire` file and writes
  `fixtures.manifest.json`; records `oracleSource: "hand-authored"`, no `ghcProxyCommit` dependency),
  `check-generators.ts` (import closure in `generators.check.json`; no ghc-proxy checkout needed). No ghc-proxy oracle
  generator and no `oracle-regen --check` (that hard-codes 0007a probes).
- `mutations/<id>.json` (`{schema:2, commit, command, mutation:{path,line,old,new}, restored:{path,line}}`) and
  `<id>.{red,green}.{trx,json}` logs; one mutation per run on committed SHAs that are ancestors of `HEAD`, mutated line
  restored before the green run; mutate the copy production executes. Red/green logs use `--output detailed` with a
  class-scoped `--treenode-filter` or `PASS|FAIL <case>` for harness checks; cite fully qualified display names
  character-for-character (parameterized names include `(<arg>)`). `Mutation` cell carries exact `<path>:<line>`;
  `Test` cell carries the TRX class and display name.
- Judging artifacts: `artifacts/0010b/gate.json`, `artifacts/0010b/selftest.json`,
  `artifacts/counts/0010b/<project>/<rid>/`, `artifacts/0010b/smoke.json`, `artifacts/0010b/base/` (base-red TRX and
  copied-class logs), `probes/` extracted JSON. The implementation PR records the base SHA and design edits before
  evidence-only commits; no pass condition is satisfied by a docs-only commit.
- Merge: squash title `feat: Goal 0010b Cross-wire cells (#N)`; `Done` first word of `Status:` and the goal-table cell;
  `0010b-cross-wire-cells` appended to `.harness/evidence-frozen.txt`.

## Done when

**Shared clauses.** Every item below uses these clauses.

> **Counts (R-COUNTS).** Counts come from TRX, never console text.
> - One `ci.yml` tier-1 step, immediately after the 0010a capture step (`ci.yml:191-194`) and before the 0013a step
>   (`ci.yml:195-198`):
>   `dotnet fsi build.fsx trx-counts --capture --trx artifacts/counts/0010b --thresholds
>   docs/evidence/0010b-cross-wire-cells/count-thresholds.json`.
>   `--capture` runs every threshold with `/*/*/<Class>*/*` and fails on a missing TRX, missing `Counters`,
>   non-integer attributes, `@failed > 0`, `ResultSummary/@outcome` not `Completed`, `@executed != @passed`, `@passed`
>   below threshold, a filter matching no test, or an executed class outside the filter. The step exits 0 on every
>   tier-1 RID the `ci.yml` matrix runs on the head (win-x64, linux-x64, osx-arm64 if restored). Local TRX reads use
>   `XDocument` with namespace `http://microsoft.com/schemas/VisualStudio/TeamTest/2010`.
> - **Thresholds are contract literals.** `parse-cross-wire-tables.ts` parses the one table under "Filtered counts"
>   whose header is `Class | Project | Threshold | Composition`, fails unless exactly one matches and is non-empty,
>   and writes `probes/count-thresholds.oracle.json` as `[{class, project, threshold}]`. `CrossWireThresholdsTests`
>   (STJ, its own `EvidenceRoot`) asserts `count-thresholds.json` equals that oracle entry for entry.
> - `parse-cross-wire-tables.ts` also writes `probes/matrix-rows.oracle.json` from the C/D/E row tables.
>   `CrossWireMatrixCoverageTests` asserts each table's row count (C 27/12/10, D 28/5/5, E 21/5/5) and that every
>   row has exactly one fixture with a matching `meta.row`, and no fixture names a row outside the oracle.
>
> **Self-test results (R-SELFTEST).** For each named case `N`, `dotnet fsi build.fsx self-test --filter N --json
> <path>` exits 0 and the JSON parses (STJ) to `{schema:1, cases:[...]}` with exactly one case named `N` and
> `passed = true` (registered; `--list-expected` is not used and must not list 0010b names). A filter matching zero
> cases exits 1 and writes `cases: []` (proved by `cli.zero-match-filter`). No `selftest-expected.json` is added.
> The `deprecated-field-guard.fail-fixture` plant remains `.harness/fixtures/deprecated-field-guard/fail-fixture`,
> not in the fixture tree; the new fixture scan is proved by the gate's `deprecated-field-guard` check.
>
> **Behavior must-fail.** Against the 0010b base (`main` at or after `66f342b1` or the head the implementation PR branches
> from; the implementation PR records the base SHA in evidence), as commands whose judgement is a TRX (`XDocument`) or
> smoke JSON artifact (STJ), never console text and never a docs-only change (environment for every local run:
> `NuGetAudit=false`, `CI` unset, `DOTNET_CLI_TELEMETRY_OPTOUT=1`, `TESTINGPLATFORM_TELEMETRY_OPTOUT=1`):
> - **Codec zero-match/base-red commands** (`--results-directory artifacts/0010b/base`, `--report-trx
>   --report-trx-filename base-<suite>.trx`, project `tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -c Release --`):
>   on the base `/*/*/CrossWireSelectionConfigTests*/*` exits 8 (no TRX/zero tests) and on the head exits 0 with
>   `@total = 5`, `@failed = 0`; `/*/*/ChatToResponses*/*` base exit 8 / head `@total = 49` (three classes: Request
>   27, Response 12, Stream 10); `/*/*/ChatToMessages*/*` base exit 8 / head `@total = 38` (28/5/5);
>   `/*/*/ResponsesToMessages*/*` base exit 8 / head `@total = 31` (21/5/5); `/*/*/CrossWireUsageTests*/*` base
>   exit 8 / head `@total = 8`; `/*/*/CrossWireProvenanceTests*/*` base exit 8 / head `@passed = 3`;
>   `/*/*/ThreeByThreeMatrixTests*/*` exists on the base: base exits 0 with `@total = 18`, `@failed = 0`
>   against the old oracle, and the head exits 0 with `@total = 18`, `@failed = 0` after the six cross-wire rows are
>   re-recorded (the threshold is unchanged).
> - **Behavior on the base (one copied default-source Host class).** Copy only
>   `tests/Ghcp.HostTests/CrossWireParityTests.cs` and `tests/Ghcp.HostTests/Fixtures/CrossWire/Parity/` from the head
>   onto the base tree. `CrossWireParityTests` uses only base-existing surface (HTTP requests, `HostFixture.StartAsync()`
>   defaults, `HostFixture.ScenariosDirectory`, `OverloadFallbackMap`, `OverloadFallbackMap` entries and
>   `MockEndpointMap` paths); it references no head-only option or product type and compiles on the base. Run
>   `dotnet test tests/Ghcp.HostTests/Ghcp.HostTests.csproj -c Release -- --treenode-filter "/*/*/CrossWireParityTests*/*"
>   --report-trx --report-trx-filename base-parity.trx --results-directory artifacts/0010b/base`. On the base it fails
>   with `Counters/@failed = 11` and `@total = 11`; the eleven display names (class
>   `Ghcp.HostTests.CrossWireParityTests`) are `ChatToResponsesMinimal`, `ChatToResponsesTool`,
>   `ChatToResponsesStream`, `ChatToMessagesMinimal`, `ChatToMessagesTool`, `ChatToMessagesStream`,
>   `ResponsesToMessagesMinimal`, `ResponsesToMessagesTool`, `ResponsesToMessagesStream`,
>   `FallbackToSameWireResponsesTargetSucceeds`, `FallbackToDifferentWireRejected` (parameterless method names; capture
>   the exact TRX display names at implementation). On the head the same command exits 0 with `@total = 11`,
>   `@failed = 0`. `CrossWireReachOffTests` (3 cases) references the head-only `HostFixture` `crossWireReach` parameter
>   and is **not** copied; its head run is `@total = 3`, `@failed = 0`.
> - **Smoke JSON red.** `dotnet fsi build.fsx smoke --no-publish --json artifacts/0010b/smoke.json` (after `publish` on
>   each tree): base JSON has none of `cross-wire-chat-responses`, `cross-wire-chat-messages`,
>   `cross-wire-responses-messages`; head JSON has all three at `status = "pass"` from
>   `docs/evidence/0010b-cross-wire-cells/smoke-expected.json` and no `fail` entry.
> - **Base pin evidence (already verified on `2de43cb9` during activation).** `WireSelectorTests.MessagesOnlyCatalogModelDoesNotSwitchChatClientToAnotherWire`
>   and `ResponsesParityTests.UnknownAndEndpointUnsupportedModelsReturn400` pass on the base (local TRX:
>   `@total = 1`, `@failed = 0` each; classes `Ghcp.CodecTests.WireSelectorTests` and
>   `Ghcp.HostTests.ResponsesParityTests`) and are the two existing tests whose assertions move on the head as section H
>   pins. The base TRX artifacts are recorded under `artifacts/0010b/base/` by the implementation PR; no head product
>   code is copied for them.
> - **Start check (failure control).** Before code, run the Chat-model start check on the base (`66f342b1` or later):
>   it was re-run after 0013a merged; 0013a's routed catalogs advertise all three endpoints (`RoutedHostApp.cs:193`),
>   and `SmokeAccountRouting.fs` sends only `/models`, so the pin list below is unchanged. Enumerate every
>   Chat-client request in `tests/`, `.harness/` and `bench/` whose model resolves in the mock catalogue without
>   `/chat/completions` (catalogue models: `claude-sonnet-4.5` messages-only, `gpt-4.1`/`grok-4.5`/`mock-responses-only`
>   responses-only; `claude-sonnet-5` chat-only). The pinned list is the `gpt-4.1` baseline only:
>   `bench/scenarios/s1/request.json`, `bench/scenarios/s2/request.json` (and `scenarios.json` `upstream_wire:
>   copilot-chat`), `SmokeChat.fs` s1/s2 cases, `Smoke.fs` Chat cases, `BenchMacro.fs` S1/S2, `ChatForwardingTests`
>   (`NonStreamForwardingIsByteEqual` and capture cases), `ErrorRouteTests` six `chat-*.request.json` fixtures,
>   `BannerDrainTests`, `EditorVersionHeaderTests`, `EnvProxyTests`, `GhcpCliTests`, `MockCredentialsTests`,
>   `ProxyCredentialTests`, `UpstreamTransportFixture` users. Custom-catalog tests (`RecoveryRouteProbe.Catalog` etc.)
>   already advertise `/chat/completions` for `gpt-4.1`, and non-Chat clients/fixtures are excluded. The only mock pin
>   is `gpt-4.1` gaining `/chat/completions`; a non-empty Chat-client list outside this pin stops the run and reports.
>   The new cross-wire Host/smoke cells use `mock-responses-only` (Responses target) and `claude-sonnet-4.5`
>   (Messages target), never `gpt-4.1`.

1. **Gate and CI.**
   - `dotnet fsi build.fsx gate --json artifacts/0010b/gate.json` exits 0 and every `checks[].status` is `PASS`;
     `guards` includes `source-literal-guard`, `deprecated-field-guard`, `evidence-guard`, `loc-guard`, `naming-guard`,
     `slice-deps-guard`, `platform-guard`. Hand-written files stay <= 1,000 lines; `.harness/loc-ratchet.txt` gains no
     path and no ratcheted file grows past 800.
   - `artifacts/source-literal-guard.json` has `Rules[Id="adapter-count"].Matches = 0`, no `adapter-count` finding,
     `unbound` 0, `empty-scope` 0, generator diagnostics 0, and no new `test-timeout` finding (every new test carries
     `[Timeout(10_000)]`; `HostTestTimeoutPolicyTests.OtherChangedTests` includes `CrossWireParityTests` and
     `CrossWireReachOffTests`).
   - Zero IL2xxx/IL3xxx warnings on `publish` and `test --aot`; no new package, so
     `HarnessBaselineTests.AddedPackagesAreAllowedAndDocumented` short-circuits and no `allowed-packages.json` exists.
   - `deprecated-field-guard` passes over every new `.expected.messages.json`/`.out.messages.json` fixture and smoke
     captures: upstream Messages uses `max_tokens` (its current field), upstream Responses uses `max_output_tokens`;
     no deprecated field is sent upstream (Chat legacy `max_tokens`/`functions`/`function_call` are upgraded in the
     decoder and never appear in a Chat fixture's target output; the decoder's effects are pinned). The guard's
     scanned-file count includes the new fixtures and no `DEPRECATED.listed-field` finding names a 0010b fixture.
   - `evidence-guard` passes over `docs/evidence/0010b-cross-wire-cells.md` and its directory.
   - Every job `ci.yml` defines on the final head is `conclusion` `success`: `guards`, `tier1` win-x64 and linux-x64
     (`gate --group build`, `scan-host`, `publish`, `dependency-guard --binaries`, `gate --group tests --no-publish`,
     the 0007a/0012/0007c/0007d/0009/0010a/0010b capture steps, the two `self-test --filter` steps,
     `bench micro --job dry`, smoke), `egress-deny`; `tier2` runs with `continue-on-error: true` and is not a pass
     condition. osx-arm64 joins if that leg is on main at merge.
2. **R-SELFTEST cases at `pass`** (literal list; each registered, no new or renamed case):
   - `source-literal-guard.clean` — scans the whole `src/` tree with the new codecs; any compile/bind error or banned
     literal fires (the 0009 plant's six adapters included);
   - `source-literal-guard.adapter-count` — still expects six adapter pairs; 0010b adds no adapter pair;
   - `adapter-count.second-adapter` — duplicate at `CopilotChatWire` yields exactly one finding;
   - `trx-counts.provenance` and `trx-counts.incomplete` — the rules R-COUNTS consumes;
   - `cli.zero-match-filter` — zero-match exit 1 / test exit 8 rule R-SELFTEST consumes;
   - `deprecated-field-guard.fail-fixture` — the `.harness/fixtures/deprecated-field-guard/fail-fixture` plant; the
     fixture scan is proved by the gate's `deprecated-field-guard` check in item 1.
3. **Filtered counts (R-COUNTS; every suite `Ghcp.CodecTests` unless marked)** — the table
   `parse-cross-wire-tables.ts` parses:

   | Class | Project | Threshold | Composition |
   |---|---|---|---|
   | `ThreeByThreeMatrixTests` | `Ghcp.CodecTests` | 18 | inherited from 0010a; six cross-wire rows re-recorded in place by the 0010a generator delta (chat-responses-*, chat-messages-*, responses-messages-*); 3-arg `Select` runs reach on via `DisableCrossWireReach=false` |
   | `CrossWireSelectionConfigTests` | `Ghcp.CodecTests` | 5 | `DefaultsCrossWireOn`, `CrossWireOffChatResponses`, `CrossWireOffChatMessages`, `CrossWireOffResponsesMessages`, `FallbackPrecedenceChatMessagesModel` |
   | `ChatToResponsesRequestTests` | `Ghcp.CodecTests` | 27 | request rows of scope C |
   | `ChatToResponsesResponseTests` | `Ghcp.CodecTests` | 12 | response rows of scope C |
   | `ChatToResponsesStreamTests` | `Ghcp.CodecTests` | 10 | stream rows of scope C |
   | `ChatToMessagesRequestTests` | `Ghcp.CodecTests` | 28 | request rows of scope D |
   | `ChatToMessagesResponseTests` | `Ghcp.CodecTests` | 5 | response rows of scope D |
   | `ChatToMessagesStreamTests` | `Ghcp.CodecTests` | 5 | stream rows of scope D |
   | `ResponsesToMessagesRequestTests` | `Ghcp.CodecTests` | 21 | request rows of scope E |
   | `ResponsesToMessagesResponseTests` | `Ghcp.CodecTests` | 5 | response rows of scope E |
   | `ResponsesToMessagesStreamTests` | `Ghcp.CodecTests` | 5 | stream rows of scope E |
   | `CrossWireUsageTests` | `Ghcp.CodecTests` | 8 | the four directions non-stream/stream rows of scope F |
   | `CrossWireProvenanceTests` | `Ghcp.CodecTests` | 3 | fixture manifest; probes manifest/import closure; selection-oracle and threshold sha claims |
   | `CrossWireThresholdsTests` | `Ghcp.CodecTests` | 1 | committed thresholds equal the parsed contract |
   | `CrossWireMutationPlanTests` | `Ghcp.CodecTests` | 1 | every mutation row has an id and `caught` |
   | `CrossWireMatrixCoverageTests` | `Ghcp.CodecTests` | 3 | C/D/E row counts and fixture-to-row bijections (27/12/10, 28/5/5, 21/5/5) |
   | `CrossWireParityTests` | `Ghcp.HostTests` | 11 | methods of scope F; default config only |
   | `CrossWireReachOffTests` | `Ghcp.HostTests` | 3 | methods of scope F (`crossWireReach=false`) |

   **AOT parity.** The CodecTests `@total` and `@passed` from the JIT TRX equal those from `test --aot` on every
   tier-1 RID the matrix runs. Codec new-suite total: 18 + 5 + (27 + 12 + 10) + (28 + 5 + 5) + (21 + 5 + 5) + 8 + 3 + 1 + 1 + 3 = 157; Host
   new-suite total: 14.
4. **Behavior checks behind the counts.**
   - Every request row produces its `.expected.messages.json`/`.expected.responses.json` canonical-equal (after
     generated request header/ordering normalization only), `.error.json` (status, dialect, type, code, message,
     param) or `.effects.json` (counted `lossy_*`/`deprecated_field_upgraded:*`); multi-subcase fixtures assert each
     subcase; validator-first rows assert the existing validator 400 from their own fixture.
   - Every response/stream row produces the expected client object/event list element for element: envelope (`id`,
     `object`/`type`, `model`, `created`/`created_at` finite normalized, `choices`/`output`), stop/finish mapping,
     reasoning items/deltas, refusal, tool calls/deltas, usage details, error frame counts (no `[DONE]`/frames after
     a failure), sequence monotonicity for Responses streams and `KeepAlive` silence for Chat.
   - `CrossWireUsageTests` rows assert the four usage tables in scope F on both non-stream and stream, including absence
     rules (`usage` omitted for absent Messages usage on Chat; `usage:null` on Responses; held usage tail).
   - `CrossWireParityTests` asserts upstream path `/responses` or `/v1/messages`, captured body equals the fixture's
     expected request body, headers (`X-Initiator: agent` for Messages, interaction headers as applicable), response
     shape, capture count, and that the overload fallback target stays on the same wire (same-wire accepted,
     different-wire rejected without dispatch). `CrossWireReachOffTests` asserts the `crossWireReach=false` pass-through
     and 400 behavior with capture count.
   - `CrossWireProvenanceTests` walks `Fixtures/CrossWire`, claims every file by exactly one manifest entry with
     matching sha256, and checks probe manifests/import closure; 0010a's `ResponsesChatBridgeProvenanceTests` stays
     green against the re-recorded 0010a selection manifest.
5. **Test quality (binding).** One mutation id per row below, each `caught`; `not run` <= 10% (at most 1 of 14 rows).
   Every mutation is one physical line under `src/` or `.harness/` (never `docs/evidence/`). All proof tests are
   fully qualified class + method + parameter display names (NamingGuard R7 requires the `Tests` suffix;
   parameterized names use `(<arg>)` exactly as TUnit prints them). Every placeholder `<…>` in a mutation cell
   below (`n005`, `n006`, `n009`-`n014`) is resolved at implementation to the exact `<path>:<line>` of the one-line
   change and recorded in that mutation's `<id>.json` (`mutation:{path,line,old,new}`); the numeric lines on
   `n001`-`n004`, `n007` and `n008` are planned targets and `<id>.json` records the committed line. `n003` is a
   one-line condition negation, not a multi-line branch deletion. `n013`: D stream row 4 is pinned to
   `stop_reason:"max_tokens"` -> Chat `finish_reason:"length"`, so ignoring `delta.stop_reason` (`Unmapped` -> `"stop"`)
   fails it; the Responses stream row maps `EndTurn` and fails with 502 on `Unmapped`.

   | Area | Proof tests (display names, inputs) | Mutation (one physical line) |
   |---|---|---|
   | Chat -> Responses selection | `Ghcp.CodecTests.ThreeByThreeMatrixTests.SelectionMatchesPinnedReference(chat-responses-minimal)`, `Ghcp.CodecTests.ThreeByThreeMatrixTests.SelectionMatchesPinnedReference(chat-responses-tool)` | `n001`: `src/Ghcp/Features/WireSelection/WireSelector.cs:36` - negate the Chat-client `/responses` branch (`profile.SupportsEndpoint("/responses")` -> `false`) |
   | Chat -> Messages selection | `Ghcp.CodecTests.ThreeByThreeMatrixTests.SelectionMatchesPinnedReference(chat-messages-minimal)`, `Ghcp.CodecTests.ThreeByThreeMatrixTests.SelectionMatchesPinnedReference(chat-messages-tool)` | `n002`: `src/Ghcp/Features/WireSelection/WireSelector.cs:40` - negate the Chat-client `/v1/messages` branch (`profile.SupportsEndpoint("/v1/messages")` -> `false`) |
   | Responses -> Messages selection | `Ghcp.CodecTests.ThreeByThreeMatrixTests.SelectionMatchesPinnedReference(responses-messages-minimal)`, `Ghcp.CodecTests.ThreeByThreeMatrixTests.SelectionMatchesPinnedReference(responses-messages-tool)` | `n003`: `src/Ghcp/Features/WireSelection/WireSelector.cs:81` - one-line negation on the Responses `/v1/messages` condition (`false && !options.DisableCrossWireReach && profile.SupportsEndpoint("/v1/messages")`) so the cell falls to 400 |
   | Config switch default | `Ghcp.CodecTests.CrossWireSelectionConfigTests.DefaultsCrossWireOn` (through `GhcpOptionsResolver`) | `n004`: `src/Ghcp/Features/GhcpConfiguration/GhcpConfigFile.cs:44` - `EffectiveCrossWireReach` returns `CrossWireReach ?? true` -> `?? false` |
   | Chat legacy upgrade | `Ghcp.CodecTests.ChatToResponsesRequestTests.RequestCaseMatchesTheReference(legacy-assistant-function-call-upgraded)` | `n005`: `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatRequestDecoder.cs:<assistant-function_call upgrade>` - skip the assistant `function_call` -> `ToolCallPart` branch |
   | Neutral sampling | `Ghcp.CodecTests.ChatToResponsesRequestTests.RequestCaseMatchesTheReference(neutral-sampling-values-dropped)` | `n006`: `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatRequestDecoder.cs:<n==1 branch>` - reject `n:1` instead of counting `lossy_field_ignored:n` |
   | Responses `parallel_tool_calls` | `Ghcp.CodecTests.ChatToResponsesRequestTests.RequestCaseMatchesTheReference(parallel-tool-calls)` | `n007`: `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesRequestEncoder.cs:103` - `request.ParallelToolCalls ?? true` -> `true` |
   | Responses tool strict | `Ghcp.CodecTests.ChatToResponsesRequestTests.RequestCaseMatchesTheReference(tool-calling-function-tools)` | `n008`: `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesRequestEncoder.Tools.cs:47` - drop `&& !tool.StrictCarried` so carried strict is still dropped/counted |
   | Messages `max_tokens` name | `Ghcp.CodecTests.ChatToMessagesRequestTests.RequestCaseMatchesTheReference(max-completion-tokens-to-max-tokens)` | `n009`: `src/Ghcp/Features/CopilotMessagesWire/CopilotMessagesRequestEncoder.cs:<max_tokens write>` - write `max_completion_tokens` instead of `max_tokens` |
   | Messages parallel tool use | `Ghcp.CodecTests.ChatToMessagesRequestTests.RequestCaseMatchesTheReference(parallel-tool-calls-false)` | `n010`: `src/Ghcp/Features/CopilotMessagesWire/CopilotMessagesRequestEncoder.cs:<tool_choice write>` - omit `disable_parallel_tool_use` when `ParallelToolCalls == false` |
   | Chat cached usage | `Ghcp.CodecTests.CrossWireUsageTests.UsageCaseMatchesTheReference(chat-to-responses-nonstream)` (`input_tokens_details.cached_tokens` is reported) | `n011`: `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatResponseEncoder.cs:<prompt_tokens_details>` - omit `prompt_tokens_details.cached_tokens` |
   | Messages response stop map | `Ghcp.CodecTests.ResponsesToMessagesResponseTests.ResponseCaseMatchesTheReference(stop-reasons)`, `Ghcp.CodecTests.ChatToMessagesResponseTests.ResponseCaseMatchesTheReference(stop-reasons)` | `n012`: `src/Ghcp/Features/CopilotMessagesWire/CopilotMessagesResponseDecoder.cs:<max_tokens stop case>` - map `"max_tokens"` -> `EndTurn` |
   | Messages SSE stop/usage | `Ghcp.CodecTests.ChatToMessagesStreamTests.StreamCaseMatchesTheReference(stream-usage-and-stop)` (`stop_reason:"max_tokens"` -> `"length"`), `Ghcp.CodecTests.ResponsesToMessagesStreamTests.StreamCaseMatchesTheReference(stream-usage-stop)` | `n013`: `src/Ghcp/Features/CopilotMessagesWire/CopilotMessagesSseDecoder.cs:<message_delta stop>` - ignore `delta.stop_reason` when recording the terminal stop |
   | Chat stream usage tail | `Ghcp.CodecTests.ChatToResponsesStreamTests.StreamCaseMatchesTheReference(stream-usage-tail)`, `Ghcp.CodecTests.CrossWireUsageTests.UsageCaseMatchesTheReference(chat-to-responses-stream)` | `n014`: `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatStreamEncoder.cs:<usage chunk gate>` - drop the `IncludeUsage && HasUsage` usage-chunk emission |

   **How the table is judged.** `probes/parse-mutation-plan.ts` parses this table and the evidence mutation table with
   mdast + GFM and writes `probes/mutation-plan.json` as `[{area, entry, id, result}]`; `CrossWireMutationPlanTests`
   (STJ, `EvidenceRoot`) asserts every entry has an id and every `result` is `caught` (a `not run` needs a stated
   reason and fails above 10%). There are **14 mutation ids across 14 rows**. `n001`-`n003` are one-line
   condition negations on the new selector branch lines; `n007`/`n008` target the existing 0009 lines after the
   edits. Every placeholder `<…>` row (`n005`, `n006`, `n009`-`n014`) records the exact `<path>:<line>` in
   `<id>.json` at implementation, and `n001`-`n004`/`n007`/`n008` record the committed line there too.
6. **Constraints that must hold.** No behavior change on native Chat/Messages/Responses passthrough tiers or any
   0005/0006/0007a/0008/0009/0012 suite except the deliberate pins in section H: the scope B 0009 edits keep all 421
   Messages -> Responses fixtures byte-identical (43 `parallel_tool_calls:true`, `ignored-fields-counted.effects.json`
   unchanged) and the 0009 response/SSE fixtures byte-identical (0009 call sites omit the defaulted
   `ClientProtocol.AnthropicMessages` target; `text-and-refusal`, `usage-cache-split`, `incomplete-content-filter`
   unchanged); 0010a fixtures/behavior are unchanged except the named selection-oracle rows and the 0010b
   generator-delta re-record (generator, manifest, `.out.txt`, `generators.check.json`, 0010a evidence note);
   `crossWireReach=false` restores pre-0010 selection for the three cells (Chat passthrough, Responses 400);
   passthrough-Chat overload fallback prepares its target with reach off (no new cross-wire fallback hop), so
   `OverloadFallbackRouteTests` and the 0012 oracle/evidence stay unchanged; no second
   Responses shaping path (Chat -> Responses reuses 0009 `Encode`+`BuildTranslated`; Responses -> Messages reuses 0010a
   decoder/response encoders + the new Messages wire codecs); no silent drops (`lossy_field_ignored`/`deprecated_field_upgraded`
   rows pinned; invalid request features 400 before dispatch); no new slice, guard, package or adapter pair; no
   `bench/scenarios` or 0007b corpus work; `FunctionTool.Namespace` not added.
7. **Failure control.** Stop and report before code if the base (`main` at or after `66f342b1`) lacks the named
   0009/0010a surface or the 0009 byte-identity check fails; if the start check finds a Chat-client baseline request
   outside the `gpt-4.1` pin list; if any existing default-config test, smoke case or bench scenario changes selection
   after only the `gpt-4.1` endpoint pin (the pinned `WireSelectorTests`/0008/ResponsesParity assertions change only
   as section H states, and the 0012 `DashSpelledRequestUsesResolvedKeyAndChatDoesNotCheckEndpoints` stays at two
   `/chat/completions` captures); if any 0009 response/SSE fixture changes bytes; if 0015 has landed without honoring
   its store rule; if the `claude-sonnet-4.5` Host/smoke Messages requests do not explicitly carry max tokens (no
   mock catalog limit edit); or if a reference row needs a new IR member/codec not listed in scope B. Where a hand-authored
   fixture disagrees with the contract text, the pinned
   contract row wins and the fixture is corrected in the same PR; never loosen an assertion to fit. Rows are never
   thinned to fit the window: if the goal overruns, stop and report what is done and what is left. The 12 h rule is
   waived by the dated owner decision in Size below; the stop clause stays in force.
8. **Size (re-costed; owner waiver recorded 2026-12-27).** **22.0 h** for one agent run against the 0009 yardstick; realistic
   band **20-26 h**. The Provisional draft's placeholder figure is withdrawn as a claimed figure and is not
   dispatchable.

   **Yardstick and 0010a precedent.** 0009 is costed at 22.0 h for 1,763 reference translator lines, 421 fixture files,
   154 cases and 9 mutations (owner waiver of the 12 h rule). 0010a merged at `2de43cb9` was re-costed to 21.25 h
   for 2,648 reference lines, 249 bridge rows (~1,000 fixture files), 294 cases and 14 mutations, and added 5,336 src
   lines. 0010b has no ghc-proxy reference translator for the three cells (ghcp-only); its analogous reference
   modules total **1,770 lines** (`openai-chat-adapter.ts` 220 + `openai-normalizer.ts` 131 +
   `openai-anthropic-mapper.ts` 62 + `anthropic-messages-adapter.ts` 337 + `plan-builder.ts` 348 +
   `anthropic-normalizer.ts` 260 + `anthropic-stream-transducer.ts` 412), and the unit of work is the new ghcp
   codecs (3.2-4.0k src lines: Chat request decoder 700-900, Chat response/stream encoders 600-800, Messages request
   encoder 500-700, Messages response/SSE decoders 900-1,100, selector/runner/overload/config ~250, 0010a encoder
   reasoning/terminal extensions ~200) plus **157 Codec cases** (incl. inherited 18) and **14 Host cases**, ~540
   fixture files, 14 mutations, and two TS table/mutation/fixture-claim probes plus the 0010a generator-delta
   re-record (no ghc-proxy oracle generator). All expected bodies are hand-authored; the 0009 byte-identity edits
   (five request/role/format rules plus target-aware response/SSE rules) add ~0.75-1.0 h to B.

   | Work | Hours | Basis against 0009 / 0010a |
   |---|---|---|
   | A: `crossWireReach` key/default/options/resolver/`ResponsesShapingOptions`/`StartCommand`/`GhcpApplication`, selector ladder (3 branches + precedence), runner dispatch for 3 outputs, Messages wire fallback/overload eligibility including reach-off passthrough-Chat fallback prepare (H4), mock `gpt-4.1` pin, `WireSelectorTests`/0008/ResponsesParity pins, start check | 2.5 | 0010a A 1.25 for one key + one branch; 3 branches, 3 output modes, merged overload rules, reach-off fallback prepare and the mock pin add ~1.25; band 2.25-2.5 |
   | B: 0009 edits (parallel/strict/Developer/`json_object`; target-aware content_filter/failed/refusal/usage in response+SSE decoders), IR `ConversationUnsupportedFeature` additions, Chat client `OpenAiChatRequestDecoder` (legacy upgrade, sampling policy, `user` lossy count, target rejections), `OpenAiChatResponseEncoder`/`OpenAiChatStreamEncoder`/context (mirrors, no cross-slice reuse), Messages wire `CopilotMessagesRequestEncoder` + response/SSE decoders, 0010a request-decoder Messages target/wording table + Responses encoder reasoning/terminal extensions | 7.5 | 3.2-4.0k new src lines vs 0010a's 5,336 for 2,648 ref lines; Chat decoder 0.7-0.9k, Chat encoders 0.6-0.8k, Messages request encoder 0.5-0.7k, Messages response/SSE decoders 0.9-1.1k (0009 analogues 642+794), selector/runner 0.25k, 0010a extensions 0.2k, plus 0.75-1.0 h for the unlisted 0009 target-aware edits; band 7.0-8.0 |
   | C: Chat -> Responses mapping + 49 row fixtures (request/response/stream, tool/refusal/reasoning/usage, legacy upgrade, neutral sampling) | 2.25 | 0010a C/D 12.25 for 249 generated rows; 49 hand-authored rows with a reused 0009 Responses shape, refusal/content_filter/failed/usage target rules; band 2.0-2.5 |
   | D: Chat -> Messages mapping + 38 row fixtures (tools, images, structured output, reasoning/thinking, legacy, tool strict/arguments, response/SSE states) | 2.0 | analogous to C with Messages wire shapes; 38 hand-authored rows; band 1.75-2.25 |
   | E: Responses -> Messages mapping + 31 row fixtures (0010a decoder Messages target + exact error wording, store rule, aliases, lossy rows, response/stream) + Responses encoder reasoning/terminal extensions | 1.75 | 0010a C/D reuse for decoder/response encoders; Messages encoder reuse from B; band 1.5-2.0 |
   | F: fixtures (hand-authored ~500 Codec + 42 Host files), fixture/table/mutation-claim probes and manifests, CrossWireUsage/matrix/selection/provenance/threshold/mutation-plan/matrix-coverage classes, Host parity/reach-off classes, smoke cases + `smoke-expected.json`, mock/Smoke wiring (no `claude-sonnet-4.5` limit edit; explicit max in Host/smoke) | 3.75 | 0010a G 3.75 for ~1,000 files/294 cases/3 probes/2 Host classes; 0010b ~540 files/171 cases with 2 probes and 2 Host classes, but every expected body is hand-authored (no oracle generator) and H3/H4 need explicit-max/reach-off fixtures; band 3.75-4.5 |
   | G: 14 mutations with logs, design-doc edits, CI step, base-red artifacts, green gate/AOT/smoke, evidence assembly, 0010a generator-delta selection-oracle re-record (generator + manifest + `.out.txt` + `generators.check.json`) | 2.25 | 0010a H 2.0 for 14 mutations + design/CI/evidence; plus the generator-delta oracle re-record, H2/H3/H4 pins and the base-red copied-class plan; band 2.25-2.5 |
   | **Total** | **22.0** | realistic band **20-26 h** (central 22 h; hand-authored fixtures, stream lanes, target-aware 0009 decoder edits and full Messages wire tier can grow to ~26 h) |

   **Owner waiver (2026-12-27, recorded):** the owner waived the 12 h rule for Goal 0010b as **one contract at
   22.0 h (band 20-26 h)** on the 0009 (22.0 h) / 0010a (21.25 h) precedent; **do not split**. Dispatch may proceed;
   the stop clause ("If the goal overruns, stop and report") stays in force.

   **Seam analysis (the 12 h rule is breached).**
   - *Seam (a): "Chat client cells first vs Responses->Messages + Messages wire tier second".* First half = all shared
     Chat client codecs + 0009 edits + Messages request encoder + selection/config for Chat cells + ChatToResponses and
     ChatToMessages rows (87) + usage directions + fixtures/probes/Host share: A 2.0 + Chat codecs 4.0 + 0009 target
     edits 1.0 + Messages request encoder 0.75 + C 2.25 + D 2.0 + F/H share ~2.5 = **~14.5 h** (band 13-16), over 12;
     second half Responses->Messages + Messages response/SSE decoders + remaining work ~7.5 h. Rejected: first half
     exceeds 12 h, and it leaves the Messages response codecs for only one cell.
   - *Seam (b): "Responses-target cell first": 0010b1 = selection/config key + Chat client codecs + 0009 edits +
     ChatToResponses (49) + Chat->Responses overload + its Host/smoke/selection/generator-oracle pins; 0010b2 =
     ChatToMessages (38) + ResponsesToMessages (31) + Messages wire codecs + remaining selection/Host/smoke rows.*
     0010b1 = A partial 1.75-2.0 + Chat codecs 4.0-4.5 + 0009 edits 1.0 + C 2.0-2.5 + F/H share 2.25 (49 rows +
     shared probe/Host scaffolding + own goal/evidence overhead) + 8 mutations/CI/evidence 1.75 =
     **~12.75-14.0 h** (over 12). 0010b2 = three Messages codecs 3.0-3.5 + Responses
     encoder/decoder target 1.0-1.25 + D 1.75-2.0 + E 1.5-2.0 + A 0.5-0.75 + F 2.0 + G 1.75 + goal/evidence
     overhead ~0.5 = **~12.0-13.75 h**. Both halves are at or above the 12 h rule; the split total is
     **~24.75-27.75 h** (~+2.75-5.75 h). It also re-records the 0010a generator delta/selection oracle/manifest/`generators.check.json` twice
     (0010b1 2 rows, 0010b2 4 rows), widens `crossWireReach`'s meaning from one cell to three, and splits
     `CrossWireUsage` and the Host classes across two goals/evidence roots/CI steps. Not clean; not written as a
     split at activation.
   - *Seam (c): Chat -> Responses non-stream vs stream.* Splits the same response/stream encoder state and fixtures;
     stream is ~2 h, non-stream ~10-11 h, leaving stream as a tiny contract with duplicated goal/evidence scaffolding
     and 0010b1 still ~11-12 h; rejected.
   - *Seam (d): thin rows or drop legacy/sampling/usage rows.* Violates "Rows are never thinned"; the mapping tables
     name those rows explicitly. Rejected.
   - *Seam (e): split Chat->Responses request mapping from its response/stream.* Leaves the response path absent or a
     temporary pending 502 for the Chat client; the exact temporary pin the owner caveat forbids. Rejected.
   - **Conclusion:** no clean split yields two <=12 h contracts without dead paths, a second evidence set, double
     oracle/manifest/smoke churn, or a halved Messages tier. 0010b stays one contract at **22.0 h** (band 20-26 h).
     **Owner waiver (2026-12-27, recorded decision):** the owner waived the 12 h rule for Goal 0010b as one contract
     at 22.0 h (band 20-26 h) on the 0009 (22.0 h) / 0010a (21.25 h) precedent; do NOT split (the rejected split was
     0010b1 ~12.75-14.0 h / 0010b2 ~12.0-13.75 h, total ~24.75-27.75 h, ~+2.75-5.75 h, with double oracle re-record).
     This satisfies the 12 h gate; Status is `Ready`. Stop clause ("If the goal overruns, stop and report") stays in
     force.

## Out of scope

- No change to 0010a's bridge behavior above the named selection-oracle rows and the Responses encoder extensions
  needed by `Responses -> Messages` (which leave every 0010a fixture byte-identical), plus the named generator-delta
  re-record of the selection oracle (generator, manifest, `.out.txt`, `generators.check.json`, 0010a evidence note);
  no change to 0009's Messages <-> Responses cells beyond the scope B request-encoder and target-aware response/SSE
  edits kept byte-identical; no second Chat/Responses shaping path.
- No cross-wire overload fallback beyond same-wire selection for translated Chat/Responses sources (`0011` owns
  cross-wire overload fallback and routing policies: `modelRewrites`, `modelReasoningEfforts`, `acceptToolReference`,
  `responsesApi*` policies, D5 family unification).
- No `0015` emulator state (`store:true`, `conversation`, `previous_response_id`, `item_reference`, resources); the
  store rule is stateless-only as stated.
- No `0010c` round-trip property / fixture set (contracted after 0010b; neither 0010a nor 0010b claims
  `encode_P(decode_P(x))`).
- No corpus (`0007b`), no benchmark scenario/threshold/`bench macro`/`compare`/`report` work (`0022`-`0024`), no
  `0002f`/`0002g` guard waivers/parser migration/`--goal`/`evidence-clauses`.
- No new slice, adapter pair, guard, package, CLI flag or config key other than `crossWireReach`; no change to native
  passthrough shaping, `SseFieldRule`, error dialects outside the pinned translated errors, or hosted tool execution.

## Design-doc edits this goal makes (same PR)

- **canonical-ir.md:** section 1 combinations served 9 of 9 with the three default-on cells and `crossWireReach`;
  section 2 adapter table (Chat client decoder/response encoders, Messages wire encoder/response decoders; count stays
  3 + 3; update 0010a's retarget at `:52,64-67` — 0010a owns the Responses decoder/encoders and custom-tool mapping,
  0010b owns the Chat client decoder and Messages wire codecs); section 4 selection rules (two Chat cross-wire steps,
  Responses -> Messages step, `crossWireReach` key, precedence, disabled behavior); section 5 Chat/Messages wire
  paragraphs (Chat client encoders; Messages IR encoder/decoders; `CopilotResponsesRequestEncoder` edits); section 6
  stream pipeline (Chat client stream encoder, Messages SSE decoder, usage hold across directions, Responses reasoning
  items for the Messages wire); section 7 `Fixtures/CrossWire` roots; `:313` and the round-trip bullet (`:946-948`)
  stay deferred to `0010c`.
- **parity-matrix.md:** row 90 goal `0010b`; status table row `:44` adds the Messages-only outcome under
  `crossWireReach=true`; delta `cross-wire-reach` (`:185`) names the `crossWireReach` key, default true, the three
  cells and disabled behavior; delta `overload-fallback-cross-wire-pending` (`:209`) adds the translated Chat sources
  (`CopilotResponses`/`CopilotMessages`) and the Responses -> Messages source (`CopilotMessages`); Config table gains
  the `crossWireReach` row (ghcp-only, default true, owner `0010b`); `chat-token-field` (`:187`) adds Chat -> Messages
  `max_tokens` and Responses -> Messages mapping; `legacy-upgrade` (`:188`) notes the Chat decoder owns op 0 on
  translated paths; `Translation failure` (`:50`) is unchanged (0010a's bridge carve-out already present; 0010b's
  errors use existing `translation_error`/`error` rules).
- **slice-map.md + `.harness/slice-dependencies.txt`:** add `OpenAiChatProtocol -> ModelResolution` (the decoder takes
  `ModelProfile`); `CopilotMessagesWire` already has `ModelResolution`/`AnthropicMessagesProtocol`; `Any ->
  CopilotRequestHeaders` covers `InitiatorResolution.BuildMessagesHeaders`. Do not add `OpenAiChatProtocol ->
  CopilotChatWire`: `OpenAiChatResponseEncoder` mirrors the response field/sha shaping locally, so no reverse
  internal-type reference exists. Do not add `OpenAiChatProtocol -> CopilotResponsesWire`: the Chat decoder mirrors
  the `ParseUserId` parse locally. No new slice or adapter count.
- **`docs/design.md`:** goal-table row stays `Provisional` until the implementation merge (`Ready` is the contract-lane
  status; `Done` comes at merge); at merge `Done` is the first word and the goal-table cell;
  `0010b-cross-wire-cells` appended to `.harness/evidence-frozen.txt` by the merging PR; `0010c` prerequisite/`0011`
  prerequisite stay `0010b` (no split).
- **`src/Ghcp/Features/OpenAiResponsesProtocol/OpenAiResponsesAdapter.cs:9`:** update the "Chat client decoder is
  0010b's" comment when the Chat decoder lands (comment only).

## Section H pins and Refine-list resolution

**Pins moved (every existing test/file 0010b edits, with why):**
1. **Selection-oracle re-record is a generator-delta edit (M1), not a hand edit.**
   `docs/evidence/0010a-responses-chat-bridge/probes/generate-responses-bridge.ts` selection block (`:531-594`)
   gets a `ghcpDelta` step after the ghc-proxy run: it applies the 0010b ghcp-only `crossWireReach` delta to the six
   cells `chat-messages-{minimal,tool}` -> translated `CopilotMessages`, `chat-responses-{minimal,tool}` -> translated
   `CopilotResponses`, `responses-messages-{minimal,tool}` -> translated `CopilotMessages` (both `default` and
   `flagged`; status 200, `dispatchPath`/`pathLabel` `/v1/messages` or `/responses`, `tier:"Translated"`,
   `rejection:null`). `responses-chat-*` keep the ghc-proxy reference bridge values; `chat-*` keep no `flagged`
   property. The generator records the delta in its manifest via `run.finish` extra metadata
   (`deltas:[{id:"cross-wire-reach", goal:"0010b", cells:[...]}]`), and the generator source comments name goal
   0010b; the six oracle cells themselves keep the 0010a schema. The generator is then re-run; it writes
   `tests/Ghcp.CodecTests/Fixtures/ResponsesChatBridge/selection.oracle.json` and
   `docs/evidence/0010a-responses-chat-bridge/probes/generate-responses-bridge.manifest.json` (new
   `selection.oracle.json` sha plus `deltas` metadata;
   the 0010a generator manifest has no `inputs` array — unlike the 0007a parser manifests — so the generator source
   sha is carried by `generators.check.json`, not `inputs`), and
   `docs/evidence/0010a-responses-chat-bridge/probes/generate-responses-bridge.out.txt` is re-recorded from that run.
   `check-generators.ts` is re-run to re-record
   `docs/evidence/0010a-responses-chat-bridge/probes/generators.check.json` (generator sha/calls); the 0010a evidence
   note `docs/evidence/0010a-responses-chat-bridge.md` regeneration paragraph gets a prose line naming the 0010b
   selection delta. This five-file set (oracle + generator + manifest + `.out.txt` + `generators.check.json`) plus the
   0010a evidence note is the one permitted 0010a evidence re-record; no other 0010a fixture, oracle, threshold,
   parser manifest, mutation log or `smoke-expected` changes. `ThreeByThreeMatrixTests` count 18 and names unchanged;
   `ResponsesChatBridgeProvenanceTests` stays green (it checks the manifest sha and any `inputs` it finds, and its
   manifest-count/parse checks are unaffected). 0009's precedent is `fa372972`, which edited
   `generate-selection.ts` and re-recorded its manifest/out/`generators.check.json`.
2. `docs/evidence/0010a-responses-chat-bridge/probes/generate-responses-bridge.manifest.json` and
   `generators.check.json` are the re-record files in item 1; no `inputs` entry is invented and no hand edit of
   `selection.oracle.json` is allowed. If the implementation adds `inputs` to the generator manifest, each input sha
   must match its committed file (0010a provenance checks it).
3. `tests/Ghcp.CodecTests/ThreeByThreeMatrixTests.cs`: only the six oracle rows drive behavior; 3-arg
   `SelectionMatchesPinnedReference` now runs reach on because `WireSelectionOptions.DisableCrossWireReach` defaults
   false, and `new WireSelectionOptions(true)` is fallback on + reach on (not reach-off); `ResponsesChatCompletionsFallback:
   true` remains source-equivalent. Count 18 and test names unchanged.
4. `tests/Ghcp.CodecTests/WireSelectorTests.cs:155-161`
   `MessagesOnlyCatalogModelDoesNotSwitchChatClientToAnotherWire`: pass
   `new WireSelectionOptions(DisableCrossWireReach: true)` to keep the pre-0010 assertion; test name kept because 0007a
   frozen mutation logs cite it. Enabled behavior is pinned by `ThreeByThreeMatrixTests` `chat-messages-*` and
   `CrossWireSelectionConfigTests`.
5. `tests/Ghcp.CodecTests/CopilotResponsesWireRequestTests.cs:53-56`: pass
   `new WireSelectionOptions(ResponsesChatCompletionsFallback: false, DisableCrossWireReach: true)` for the 0008
   `messages-only.*` 400 oracle; no 0008 fixture/manifest/evidence edit.
6. `tests/Ghcp.HostTests/ResponsesParityTests.cs:608-620`: the `claude-sonnet-4.5` messages-only 400 assertion leaves
   `ResponsesParityTests` (the `claude-sonnet-5` chat-only and unknown-model assertions stay); test name and count
   kept. The reach-off 400 (`store:false`, `param:"model"`) is
   `CrossWireReachOffTests.ResponsesOnMessagesOnlyModelReturns400WithReachOff`; under default config the existing
   request (no `store`) instead hits the `param:"store"` 400.
7. `tests/Ghcp.CodecTests/BridgeSelectionConfigTests.cs` (5 cases), `ResponsesChatBridgeParityTests` (12),
   `ResponsesChatBridgeConfigTests` (2): stay green with no edit — flag-off 400 cases use chat-only
   `claude-sonnet-5` (no upstream call, capture 0); flag-on cases use `claude-haiku-4.5` and the bridge precedes the
   Messages cell; `BridgeSelectionConfig`'s `new WireSelectionOptions(fallback)` and its 3-arg overload now both run
   with reach on (`DisableCrossWireReach` defaults false), and every case's expected outcome is unchanged
   (`cfg-none` has no messages endpoint, `cfg-chat` has no messages endpoint, `cfg-chat-messages` with fallback on
   takes the step-11 bridge before step 12).
8. `tools/Ghcp.MockUpstream/MockEndpointMap.cs:61`: `gpt-4.1` gains `/chat/completions` (`["/chat/completions","/responses"]`)
   because the S1/S2 Chat baseline and every default Chat test send `gpt-4.1` (see Done-when start-check pin list;
   `bench/scenarios` edits out of scope); new cells use `mock-responses-only`/`claude-sonnet-4.5`. `MockEndpointMap.cs:59`
   `claude-sonnet-4.5` is **not** edited: no `limits.max_output_tokens` is added, and the Messages-target Host/smoke
   requests send `max_completion_tokens:128`/`max_output_tokens:128` explicitly (H3).
9. `tests/Ghcp.CodecTests/GhcpConfigResilienceTests.cs:205,247`: add `"crossWireReach":true` and
   `Check("crossWireReach", file.CrossWireReach)`.
10. `tests/Ghcp.HostTests/HostFixture.cs:103,127,198,233`: add `bool crossWireReach = true` (forwarded to
    `GhcpRuntimeOptions` through `BuildOptions`) for `CrossWireReachOffTests`; default true keeps every existing Host
    test unchanged. `GhcpRuntimeOptions`/`ResponsesShapingOptions` defaults true.
11. `tests/Ghcp.HostTests/HostTestTimeoutPolicyTests.cs:19-47` `OtherChangedTests`: add `typeof(CrossWireParityTests)`
    and `typeof(CrossWireReachOffTests)`.
12. `.harness/NamingGuard.fs:245-253` `crossSliceFixtures`: add `tests/Ghcp.CodecTests/Fixtures/CrossWire` and
    `tests/Ghcp.HostTests/Fixtures/CrossWire`.
13. `.github/workflows/ci.yml:191-194`: add one 0010b capture step immediately after the 0010a step and before the
    0013a step (`:195-198`), with the command in R-COUNTS; the 0013a step moves down one position with no content
    edit.
14. `.harness/SmokeChat.fs:275-350` (and `Smoke.fs` call if a new child config is needed; default-config cross-wire
    smoke needs no flag): add the three `cross-wire-*` cases; `docs/evidence/0010b-cross-wire-cells/smoke-expected.json`
    holds the three names; no edit to `docs/evidence/0010a-responses-chat-bridge/smoke-expected.json` or the 0010a
    smoke case behavior.
15. `tests/Ghcp.CodecTests/Fixtures/ResponsesChatBridge/selection.oracle.json` + the 0010a generator/manifest/`.out.txt`/
    `generators.check.json`/evidence-note re-record: items 1-2; no other 0010a/0009 threshold/filter/self-test
    constant edits. New fixture roots are
    `tests/Ghcp.CodecTests/Fixtures/CrossWire/` and `tests/Ghcp.HostTests/Fixtures/CrossWire/` (not existing
    `ResponsesChatBridge` roots).
16. **Unchanged pins checked by H4/M3/H2:** `tests/Ghcp.HostTests/OverloadFallbackRouteTests.cs`
    (`DashSpelledRequestUsesResolvedKeyAndChatDoesNotCheckEndpoints` keeps two `/chat/completions` captures because a
    passthrough-Chat fallback target is prepared with reach off), the 0012 `eligibility.oracle.json` and its
    evidence/mutation logs (no edit; endpoint-agnostic eligibility unchanged), `ResponsesChatBridgeProvenanceTests`
    (green against items 1-2), 0009 `MessagesToResponses*` fixtures/tests (defaulted `AnthropicMessages` decoder
    target; all 421 + response/SSE bytes unchanged), `BridgeSelectionConfigTests`, and
    `MockEndpointMap.cs:59`.

**Refine list resolved (the activation removes the placeholder list):**
- **0009 byte identity / encoder lines:** verified on `2de43cb9`; 421 files, 43 `parallel_tool_calls:true`
  `.out.responses.json`, `ignored-fields-counted.effects.json` `tools[*].strict: 2`; the scope B edits are
  `parallel_tool_calls ?? true`, strict carriage, Developer role, `JsonObjectFormat` `WriteTextFormat`, plus the
  defaulted-target response/SSE rules (`content_filter` -> `EndTurn` default/`ContentFilter` Chat, `failed` ->
  `None`/`Failed`, refusal merged default / `RefusalPart`+`RefusalDeltaEvent` Chat, usage exclusive default /
  inclusive+total+reasoning Chat), and the `user` lossy count in the Chat decoder; Messages -> Responses leaves
  `ParallelToolCalls` null, `StrictCarried` false and never emits Developer/JsonObjectFormat; 0009 call sites omit
  the target parameter, so every 0009 byte/effect is unchanged.
- **Chat-model failure-control start check:** performed on `2de43cb9`, re-run on `66f342b1` after 0013a; final pin
  list (unchanged) and enumeration method are in Done-when. One mock pin (`gpt-4.1`); no bench-scenario edit.
- **0015 store-rule note:** 0015 not merged on `2de43cb9`; stateless `store !== false` 400 applies; conditional
  emulator wording in scope B.
- **`FunctionTool.Namespace` decision:** not added; no activated row needs a consumer beyond the 0010a
  `OpenAiResponsesBridgeContext` alias map (the `tool-namespace-alias` row uses the existing context).
- **Selection oracle/manifest re-record (M1):** generator-delta edit on
  `generate-responses-bridge.ts`, re-run to rewrite `selection.oracle.json`, its manifest (new sha + delta metadata),
  `.out.txt`, and `generators.check.json`; 0010a evidence note prose; 0010a provenance stays green; no hand edit.
- **Base-red artifacts plan:** copied `CrossWireParityTests` + `Parity/` fixtures on the base (11 failures,
  `base-parity.trx`); Codec zero-match classes exit 8; `ThreeByThreeMatrixTests` base 18/0 and head 18/0 after the
  generator-delta re-record; smoke JSON base
  has none of the three names; base pin TRX for `WireSelectorTests`/`ResponsesParityTests` recorded.
- **Mock `/v1/messages` scenario selection:** resolved to no model-keyed branch (S3/S4 are model-agnostic text;
  assertions use captured model and decoded S3/S4 text); no new mock scenario; `claude-sonnet-4.5` keeps no
  `limits.max_output_tokens` and Messages Host/smoke requests send explicit max tokens (H3).
- **H1/H4/M2/M3/M4/M5 resolved:** `WireSelectionOptions` uses `DisableCrossWireReach = false` so `default(T)` is reach
  on and 2-arg `new WireSelectionOptions(true)` stays fallback-on/reach-on; passthrough-Chat fallback prepares its
  target with reach off, keeping `DashSpelledRequestUsesResolvedKeyAndChatDoesNotCheckEndpoints` and 0012 green;
  all test class/method display names use the real `...Tests` classes; scope B carries the exact Messages-target error
  wording table and the shared Chat-worded codes list; `n003` is one line and every placeholder row resolves its
  exact `<path>:<line>` in `<id>.json`; `OpenAiChatResponseEncoder` mirrors Chat response fields/sha locally (no
  `OpenAiChatProtocol -> CopilotChatWire` edge).
- **Provisional counts resolved:** activated table above is 157 Codec / 14 Host (total 171); the +10 Codec rows
  over the provisional 147 are the four ChatToMessages request rows (`tool-strict-400`,
  `max-completion-tokens-absent-no-limit-400`, `system-non-text-400`, `stream-options-lossy`), the five
  ResponsesToMessages request rows (`parallel-tool-calls`, `image-http-url-400`, `custom-tool-alias`,
  `lossy-fields-counted`, `tool-strict-400`), and the one ChatToMessages `tool-arguments-invalid-400` row, all added
  to cover a named rule in the provisional contract; the 147 provisional sum is superseded by 157.
- **Size:** 22.0 h (band 20-26 h); owner waived the 12 h rule on 2026-12-27 for one contract at 22.0 h, no split;
  `Status` is `Ready`; `docs/design.md` row stays `Provisional` until merge.

## Change log

- **Activation (2026-12-26, contract lane, base `2de43cb9`).** Full Ready contract body written and verified against
  merged 0010a; provisional "to be confirmed" items resolved:
  - Every provisional number is replaced by the row-per-fixture tables in scopes C/D/E/F and the filtered-count table:
    ChatToResponses 49 (27/12/10), ChatToMessages 38 (28/5/5), ResponsesToMessages 31 (21/5/5), CrossWireUsageTests 8,
    CrossWireSelectionConfigTests 5, CrossWireProvenanceTests 3, CrossWireThresholdsTests 1,
    CrossWireMutationPlanTests 1, CrossWireMatrixCoverageTests 3, Host CrossWireParityTests 11 +
    CrossWireReachOffTests 3; Codec 157 (incl. inherited
    ThreeByThreeMatrixTests 18), Host 14. Ten rows added over the provisional 147 to cover named rules (listed in the
    refine resolution).
  - Reference map re-pinned to `2de43cb9` and ghc-proxy `ee0b3d56`; 0009 byte identity verified (421 files,
    43 `parallel_tool_calls:true`, strict effect 2); 0010a surface lines verified; `FunctionTool.Namespace` kept out;
    `ResponsesMessagesRequest`/`OpenAiResponsesTranslationTarget`/`OpenAiChatResponseContext` and 0010a Responses
    encoder reasoning/terminal extensions made explicit (no 0010a bytes change).
  - Mutation table fixed to 14 ids (`n001`-`n014`), one physical line each, with fully qualified proof display names;
    one line per id under `src/`/`.harness/`.
  - Base-red plan made executable: copied `CrossWireParityTests` (11 named failures, base/head counters), Codec
    zero-match filters for the new classes, inherited `ThreeByThreeMatrixTests` 18/18, smoke JSON three names, and the two
    existing base pins verified on `2de43cb9` (`WireSelectorTests`/`ResponsesParityTests`, local TRX `@total=1`,
    `@failed=0`). Base-red artifacts plan in Done-when.
  - Size re-costed to **22.0 h** (band 20-26 h) against the 0009 yardstick and 0010a precedent, with seam analysis of
    five seams; no clean <=12 h two-way split; owner decision requested (waive 12 h for one 22.0 h PR or choose the
    0010b1/0010b2 split at ~12.75-14.0 h/~12.0-13.75 h, total ~24.75-27.75 h with double oracle re-record); Status
    was then `Provisional` pending that decision (superseded by the 2026-12-27 owner waiver); the old placeholder
    figure is withdrawn and not cited as a claimed figure.
  - Section H pins every existing file/test edit (selection-oracle generator delta + 0010a manifest/`.out.txt`/
    `generators.check.json`/evidence note, `WireSelectorTests`, 0008
    request test, `ResponsesParityTests`, `ThreeByThreeMatrixTests` wiring, `GhcpConfigResilienceTests`, `HostFixture`,
    `HostTestTimeoutPolicyTests`, `NamingGuard`, `ci.yml`, `SmokeChat.fs`, mock `gpt-4.1` endpoint, naming roots).
  - Design-doc edit list updated for the merged 0010a surface (canonical-ir, parity-matrix, slice map/deps, design
    goal row, adapter comment).
- **Contract review r1 fixes (2026-12-26, PR #40, base `2de43cb9`).**
  - H1: `WireSelectionOptions` becomes `(ResponsesChatCompletionsFallback=false, DisableCrossWireReach=false)`; 3-arg
    `Select(default)` and 2-arg `new WireSelectionOptions(true)` are reach on; runner/config/selection pins restated.
  - H2: the unlisted 0009 codec edits are in scope B with byte-identity proofs: `content_filter` and `failed` stop
    mapping (Chat `ContentFilter`/`Failed`, 0009 `EndTurn`/`None`), `RefusalPart`/refusal-delta for Chat (0009
    merges text/ignores), target-aware usage (Chat inclusive + `total_tokens` + reasoning; 0009 exclusive subtraction),
    `JsonObjectFormat` `text.format`, and the unmatched `user` `lossy_field_ignored:user` in the Chat decoder.
  - H3: no mock `claude-sonnet-4.5` `max_output_tokens` edit; Messages Host/smoke requests carry explicit
    `max_completion_tokens:128`/`max_output_tokens:128` and assert captured `max_tokens:128`.
  - H4: passthrough-Chat overload fallback prepares its target with reach off; `OverloadFallbackRouteTests` and 0012
    oracle/evidence stay unchanged (re-checked endpoint-agnostic eligibility).
  - M1: selection-oracle re-record is a 0010a generator-delta edit touching generator, oracle, manifest, `.out.txt`,
    `generators.check.json` and the evidence note; M2: real `...Tests` class/method display names everywhere;
    M3: exact Messages-target message table and shared Chat-worded code list; M4: `n003` one-line negation and the
    placeholder `<path>:<line>` rule for every placeholder row; M5: Chat response encoder mirrors Chat fields/sha
    locally, no `OpenAiChatProtocol -> CopilotChatWire` reuse edge.
  - Size re-costed to **22.0 h** (band 20-26 h): B 7.5 (7.0-8.0), C+D+E 6.0 central (item bands 5.25-6.75), A 2.5,
    F 3.75, G 2.25; split halves recomputed to ~12.75-14.0 h / ~12.0-13.75 h (total ~24.75-27.75 h, double
    oracle/manifest/smoke churn), so
    no clean split; recommendation: waive 12 h for one 22.0 h contract on the 0009/0010a precedent; Status was then
    `Provisional` pending the owner decision (superseded by the 2026-12-27 owner waiver).
- **Contract review r2 fixes (2026-12-26, PR #40, base `66f342b1` after the 0013a merge).**
  - N1: E response `stop-reasons` drops the `content_filter` subcase; the Messages stop map has no such entry
    (`Unmapped`), and the row count stays 5.
  - N2: scope B adds two more target-aware 0009 Chat rules: `ToolCallPart.ArgumentsText` is the upstream `arguments`
    string verbatim (0009 default keeps `ParseArguments`/`ArgumentsJson`), and no `"Thinking..."` placeholder
    reasoning text/deltas for summary-less reasoning or compaction items (0009 default keeps them). Fixture pins:
    whitespace-bearing `arguments` in `non-stream-tool-calls`; a second summary-less reasoning item in
    `non-stream-reasoning-text` and `stream-reasoning-deltas`; counts unchanged.
  - N3: split arithmetic corrected: 0010b1 **~12.75-14.0 h**, 0010b2 **~12.0-13.75 h**, total
    **~24.75-27.75 h** (~+2.75-5.75 h); change log C+D+E central 6.0 with item bands 5.25-6.75. Conclusion unchanged
    (do not split; recommend waive for one 22.0 h contract, band 20-26 h).
  - N4: D stream row 4 `stream-usage-and-stop` pins `stop_reason:"max_tokens"` -> Chat `finish_reason:"length"`
    (so `n013` fails in red); `n011` states the `chat-to-responses-nonstream` fixture reports
    `input_tokens_details.cached_tokens`.
  - N5: Chat decoder mirrors the `user_<a>_account…_session_<s>` parse locally; no
    `OpenAiChatProtocol -> CopilotResponsesWire` edge.
  - N6: anchors re-pinned on `66f342b1` (`StartCommand.cs:403`, `GhcpApplication.cs:87-89,97-101`,
    `GenerativePipelineRunner.cs:341,349-353`, `Fallback.cs:18-23,63-74`, `MockEndpointMap.cs:572-576`,
    `HostTestTimeoutPolicyTests.cs:19-47`); base is `main` at or after `66f342b1`; H4 fits the
    `PipelineActiveRuntime` runner shape (`plan.Selection` passed into `TryDispatchFallbackAsync(active, ...)`); CI
    step lands after 0010a (`:191-194`) and before 0013a (`:195-198`); start check re-run after 0013a, pin list
    unchanged.
  - L1: `ResponsesParityTests` `claude-sonnet-4.5` assertion destination is
    `CrossWireReachOffTests.ResponsesOnMessagesOnlyModelReturns400WithReachOff`; under default config the existing
    no-`store` request hits the `param:"store"` 400. L2: strict bullet is one rule (`StrictCarried = Strict is not
    null`; `strict` right after `description`; 0010a Chat encoder writes it after `parameters`). L3: passthrough
    Chat arm unchanged; translated Chat sources take the new overload.
- **Owner waiver and contract r3 finalization (2026-12-27, contract lane r3 READY at head `070bf6f8`).**
  - **Owner decision (2026-12-27, recorded):** the 12 h rule is waived for Goal 0010b as one contract at **22.0 h**
    (band **20-26 h**), 0009/0010a precedent; do NOT split. The stop clause ("If the goal overruns, stop and
    report") stays in force. Status moved to `Ready`; `docs/design.md` row stays `Provisional` until the merge PR
    makes it `Done`.
  - L-a: split delta wording is ~+2.75-5.75 h against 22.0 h (total ~24.75-27.75 h).
  - L-b: starting-point sub-anchors re-pinned on `66f342b1`: Chat `BuildPassthrough` `:356-371` (call `:362`),
    Messages translated branch `:378-385`, Responses bridge branch `:406-428`, `GenerationOutput` `:641-647`.
  - L4: `unsupported_prompt_cache_retention` keeps the 0010a R1 `through Chat Completions.` wording verbatim on
    both targets by owner decision (M3 and E row 13 pin it).
