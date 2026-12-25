# 0010 - Responses <-> Chat bridge and the full 3 x 3 combination table

Status: Ready (2026-12-25, contract lane).

**Prerequisites, stated as they are today.**

- **0009 implemented and merged is the only unmerged prerequisite.** At authoring time `main` is `758f4a12`
  ("feat: Goal 0007d count tokens, tokenizer and Chat SSE field rule (#33)"); merged: 0007a (`2846d556`), 0008
  (`a82f62aa`), 0006 (`a2763737`), 0007c (`372b0dcf`), 0007d (`758f4a12`), 0012 (`28eb2963`), 0019 (`d0b72985`),
  0019a (`5fcb0c06`) and 0002e (`0065cfdc`). The 0009
  contract is merged (`e8325b81`); its implementation is **PR #34, head `4638ad7e` (`feat/0009-messages-responses-impl`),
  NOT merged** (review round 3). **PR #34 must merge and 0010 must branch from the merge commit**; the implementation
  PR is re-based on that commit. 0007b (PR #28) is **not merged** and is not a prerequisite.
- **0009 surface 0010 consumes** (all on PR #34, named so the implementation can verify them after merge):
  `Kernel/Conversation` `ConversationOpaqueCarrier`, `ConversationOpaqueCarrierCodec`, `ConversationCarrierKind`,
  `DocumentPart` source fields, `ConversationFlattening`, `SignatureDelta` / `ConversationStreamEventKind.SignatureDelta`,
  `ConversationUnsupportedFeature.StopSequences`, `ConversationRequest`/`ConversationPart`/`ConversationTurn` as on
  the branch; `OpenAiResponsesProtocol/OpenAiResponsesAdapter` (`IInboundConversationAdapter`, `Validate`,
  `ValidateSchema`, no IR decoder); `CopilotResponsesWire/CopilotResponsesAdapter` (`IOutboundConversationWire`,
  `Encode(ConversationRequest, ModelProfile)`, `BuildTranslated(CopilotResponsesTranslatedFacts, ModelProfile,
  CopilotRequestContext)`), `CopilotResponsesPatchPlan.BuildTranslated` (ops 8-11 only),
  `CopilotResponsesPatchPlan.ClampEffort` (`internal static`), `CopilotResponsesRequestEncoder`,
  `CopilotResponsesResponseDecoder`, `CopilotResponsesSseDecoder`, `ResponsesFunctionCallGuard`;
  `GenerativePipelineRunner`'s translated Messages -> Responses branch and `GenerationOutput.TranslatedMessagesResponses`;
  `WireSelector` without the `messages-responses-pending` 400; `delta` `messages-responses-stream-json-error` and the
  `crossSliceFixtures` entries added by 0009. 0010 adds no new `IInboundConversationAdapter` /
  `IOutboundConversationWire` implementation: the count stays 3 + 3 (`adapter-count` expects six after 0009).
- **Harness-restraint pattern (0012).** 0010 owns `artifacts/counts/0010` and its own probe root
  `docs/evidence/0010-responses-chat-bridge/probes/`. It adds no `evidence-clauses` receipt, no `--goal` parameter,
  no new guard, no new package, and edits no 0007a/0007c/0007d/0009 evidence file, threshold file, filter constant or
  self-test name. Section H names the deliberate pins it does move (0008 test/fixture-selection call and the 0007a
  union manifest) and how each stays inside those boundaries.
- **Base.** `main` after PR #34 merges. Local gate requires `NuGetAudit=false` in the environment on this host and
  `CI` unset for `gate`/`self-test` (an ambient `CI=true` trips the msalruntime CL-7 self-test cases). No stacking.

This file replaces the 33-line Provisional stub of 2026-12-19. Every mapping row below cites the pinned reference by
file:line; the change log records the decisions taken where the stub or the docs were ambiguous. There are no open
operator questions.

## Why

ghc-proxy serves 6 of 9 client protocol x upstream wire combinations (`canonical-ir.md:12`). Two gaps exist in ghc-proxy
and one is an opt-in bridge:

1. **Responses -> Chat create bridge** (`responsesChatCompletionsFallback`, default **false**, `handler.ts:57-78`,
   `capabilities.ts:4-12`): a Responses client whose model lacks `/responses` but advertises `/chat/completions` reaches
   Copilot Chat through `translateResponsesToChat` and `translateChatToResponses` (`responses-to-chat.ts:274-347`,
   `chat-to-responses.ts:49-766`), with a strict `store=false` rule (`handler.ts:60-66`, `responses-to-chat.ts:126-128`)
   and a complete Responses SSE event contract (`responses-stream-compatibility.md:79-142`).
2. **Chat client -> Responses-only / Messages-only models** and **Responses client -> Messages-only models** (delta D6,
   parity-matrix row 90, `canonical-ir.md:12`): ghcp can close both gaps because every protocol is an IR adapter, but the
   shapes do not exist yet: `OpenAiChatProtocol` has no IR decoder and no client response/stream encoder;
   `OpenAiResponsesProtocol` has no IR decoder and no Responses response/stream encoder; `CopilotMessagesWire` has no IR
   request encoder and no Messages response/SSE decoder (`0009` scope D leaves the Messages wire translated tier
   absent). 0010 adds them so all nine cells are either served or rejected with a recorded reason.

## Starting point (verified on `main` `758f4a12`, plus PR #34 `4638ad7e`)

- **WireSelector** (`WireSelector.cs:16-73`): `Select` returns Responses passthrough or 400 for `OpenAiResponses`
  (`:58-72`), image-only 400 for every non-Responses client (`:23-26`), passthrough Chat for every non-image Chat client
  (`:28-31`), and for Messages native > Responses (after 0009) > Chat (`:38-55`). There is no `SelectionOptions`
  parameter and no cross-wire branch for Chat or Responses clients.
- **Config.** `responsesChatCompletionsFallback` is already parsed, typed and registered as pending for 0010
  (`GhcpConfigKeyRegistry.cs:65,103`; `GhcpConfigFile.cs:37`); `GhcpRuntimeOptions` and `GhcpOptionsResolver` do not
  consume it; `GhcpConfigResilienceTests.EveryTypedKeyRoundTripsIntoItsProperty` requires a new key to be added to its
  round-trip JSON and `Check` list (`GhcpConfigResilienceTests.cs:195-269`). `useFunctionApplyPatch` is applied
  (`GhcpApplication.cs:98`; `GenerativePipelineRunner.cs:40,61`).
- **Runner.** `GenerativePipelineRunner.Prepare` calls `WireSelector.Select(request.Protocol, request.Facts, profile)`
  (`GenerativePipelineRunner.cs:345`), handles a translated tier only in the `AnthropicMessagesRequestFacts` case
  (`:369-395`, 0009 adds the Responses branch), and writes/streams translated output only for
  `ClientProtocol.AnthropicMessages && GenerationOutput.TranslatedMessages` (`GenerativePipelineRunner.Streams.cs:24-45`).
  `GenerationOutput` has `Passthrough`, `TranslatedMessages` and (0009) `TranslatedMessagesResponses`
  (`GenerativePipelineRunner.cs:545-575`). `OverloadFallbackEligibility.Rejection(OpenAiResponsesRequestFacts, target)`
  hard-codes a `/responses` target (`OverloadFallbackEligibility.cs:66-77`); the Messages overload is correctly
  same-wire (`:49-63`).
- **Inbound codecs.** `OpenAiChatProtocol` has validator/scanner/facts (`OpenAiChatRequestValidator.cs:24`,
  `OpenAiChatRequestFacts.cs`) and a 10-line `OpenAiChatAdapter`; no Chat `ConversationRequest` decoder and no Chat
  response/stream encoder (`OpenAiErrorEncoder` only). `OpenAiResponsesProtocol` has validator/scanner/facts and
  (after 0009) `OpenAiResponsesAdapter`; no Responses `ConversationRequest` decoder, no Responses response/stream
  encoder. `AnthropicMessagesProtocol` has `AnthropicMessagesRequestDecoder`, `AnthropicMessagesResponseEncoder`,
  `AnthropicMessagesStreamEncoder` (0009 adds `SignatureDelta`, `KeepAlive`, verbatim `TranslationFailure`).
- **Outbound codecs.** `CopilotChatWire` has `CopilotChatRequestEncoder` (`Encode(ConversationRequest)`; always writes
  `max_completion_tokens`; rejects `OutputFormat`, `ServiceTier`, `BuiltinTool`, inline tool definitions at
  `:201-236`; writes no `phase`, `parallel_tool_calls`, tool `strict`, or `response_format`), `CopilotChatResponseDecoder`
  and `CopilotChatSseDecoder` (no `refusal`/`phase` handling). `CopilotResponsesWire` after 0009 has the IR encoder, the
  ops-8-11 translated plan, the non-stream decoder and the SSE decoder. `CopilotMessagesWire` has only the native patch
  plan, frame writer and adapter (`CopilotMessagesAdapter.cs:1-19`); no IR encoder and no response/SSE decoder.
- **Response heads.** `CopilotChatResponseShaper`/`CopilotChatFrameProjection` shape Chat upstream JSON for Chat
  clients; `ResponsesParityTests` and `ResponsesResourcesTests` pin 0008 routes; `MessagesResponsesParityTests` (0009)
  is the translated Host precedent. `HostTestTimeoutPolicyTests.OtherChangedTests` lists the Host classes checked for
  10 s timeouts (`HostTestTimeoutPolicyTests.cs:19-42`).
- **Pins that the new default delta moves.** `tests/Ghcp.CodecTests/Fixtures/CopilotResponsesWire/messages-only.*`
  (0008, manifest-claimed) expects 400 for a messages-only model; `CopilotResponsesWireRequestTests.cs:53-63` calls
  the 3-arg `WireSelector.Select`; `ResponsesParityTests.cs:590-626` expects 400 for `claude-sonnet-4.5`
  (mock catalogue `/v1/messages` only, `MockEndpointMap.cs:57`). Section H handles both without editing 0008 fixtures
  or evidence manifests.
- **Mock.** `/chat/completions` (`MockEndpointMap.cs:17`), `/v1/messages` (`:19`) and `/responses` (`:21`) exist; the
  mock catalogue has `claude-sonnet-5` chat-only (`:56`), `claude-sonnet-4.5` messages-only (`:57`), `claude-haiku-4.5`
  chat+messages (`:58`), `gpt-4.1`/`grok-4.5`/`mock-responses-only` responses-only (`:59-61`). The Responses endpoint
  keys its scenario off model (`MockEndpointMap.Responses.cs:57-62`); `/v1/messages` needs the same for the new cells.

## Reference map (pinned `ee0b3d56`, `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f`)

Read-only checkout at `Q:/.tools/temp/ghc-proxy-ee0b3d56`, clean when read 2026-12-25. Every probe runs against a
detached worktree at this commit and records `ghcProxyCommit`/`ghcProxyClean`; re-pinning is an operator decision.

- `src/routes/responses/handler.ts`: create order `:57-125` (bridge branch `:57-78`, `store` rule `:60-66`, effort
  clamp `:67-68`, translation `:69-77`), tool transforms `:172-219`, `strict` `:225-255`, input policies `:257-269`,
  item strip `:271-323`, remote image `:325-361`.
- `src/routes/responses/capabilities.ts:4-12`: native-first; bridge only when the flag is on and the model advertises
  `/chat/completions`; `fallback-eligibility.ts:12-44` (bridge eligibility, JSON mode needs no structured outputs).
- `src/routes/responses/strategy-registry.ts:16-60`: `responses-passthrough` vs `responses-chat-completions`; context
  carries `chatRequest`. `src/routes/responses/chat-completions.ts:11-57`: strategy options, max output tokens `:18`,
  `translateChatToResponses` `:39`, `JSON.parse` of chunk data `:52`, `[DONE]` `:46-49`, client abort `:42-45,55`.
- `src/transform/parameter-filter.ts`: `applyResponsesParameterFilters` `:107-130`, `DEFAULT_MAX_COMPLETION_TOKENS_MODELS`
  `:147` and `applyChatCompletionsTokenParam` `:154-175` (**deleted shim**, decision 16), floor `:202-222`,
  `clampResponsesReasoningEffort` `:239-278`, rejected unranked `:291-324`, Messages clamp `:344-360`.
- `src/transform/responses-upstream.ts:33-61`: `shapeResponsesUpstreamPayload`; `:63-88` terminal observers.
- `src/lib/config.ts:47` (`responsesChatCompletionsFallback` optional boolean), `:85` (`DEFAULT_REASONING_EFFORT='high'`);
  `src/state/config-store.ts:16-18` (default `false`), `:63-65` (`modelReasoningEfforts`), `:82` (ignored token key).
- `src/translator/responses/responses-to-chat.ts`: `PAYLOAD_KEYS` `:47-79`, `TEXT_KEYS`/`JSON_SCHEMA_KEYS`/
  `REASONING_CONFIG_KEYS`/`STREAM_OPTIONS_KEYS` `:81-84`, `validateModelCapabilities` `:91-113`, `validatePayloadIntent`
  `:115-193`, `responseFormatFor` `:195-243`, `addCapiOnlyFields` `:245-272`, `translateResponsesToChat` `:274-347`
  (effort validation `:298-304`, conversation `:306-321`, plan `:323-332`, tool map `:333-345`).
- `src/translator/responses/responses-to-chat-input.ts`: key sets `:30-38`, `recordOutputMetadataIssue` `:66-83`,
  `recordPromptCacheBreakpointIssue` `:85-105`, `parseImageContent` `:107-132`, `parseContentBlocks` `:134-181`,
  `parseMessageItem` `:183-222`, `parseFunctionCallItem` `:224-262`, `parseCustomCallItem` `:264-290`,
  `parseOutputItem` `:292-325`, `parseReasoningItem` `:327-352`, `parseInputItems` `:354-417`,
  `addHistoricalDescriptors` `:419-446`, `containsImage` `:448-456`, `hasParallelBatch` `:458-470`, `buildTurns`
  `:472-557`.
- `src/translator/responses/responses-to-chat-tools.ts`: alias constants `:23-24`, key sets `:26-45`, hash/sanitize/
  alias `:57-123`, `parseToolParameters` `:125-137`, `parseToolDeclarations` `:139-260`, `resolveToolDescriptor`
  `:262-288`, `resolveToolChoiceDescriptor` `:290-314`, `translateToolChoice` `:316-384`, `toConversationTools`
  `:386-398`, `applyStrictToPlan` `:400-424`.
- `src/translator/responses/responses-to-chat-validation.ts:9-70`: `failResponsesBridge` (400 `TranslationFailure`
  with `kind`), `assertKnownKeys`, `optionalString`, `requiredString`, `requiredText`, `recordBridgeIssue`, `toolKey`.
- `src/translator/responses/chat-bridge-types.ts:1-25`: `ResponsesChatTool`, `ResponsesChatToolMap`, `ResponsesChatRequest`,
  `ResponsesChatOutputOptions`.
- `src/translator/responses/chat-to-responses-protocol.ts:1-457`: `makeResponseId` `:64-66`, `invalidUpstream` (502)
  `:68-73`, `safeErrorMessage` `:75-79`, `sanitizeUpstreamErrorMessage` `:81-88`, optional/number readers `:90-119`,
  `readUpstreamError` `:121-136`, `parseUpstreamUsage` `:138-174`, `mapFinishStatus` `:176-200`, argument/custom
  parsers `:202-235`, `matchesToolChoice`/`validateToolChoice` `:237-279`, `validateToolCalls` `:281-338`,
  `buildTextBlock`/`buildMessageItem`/`buildToolItem`/`buildOutputItems` `:340-417`, `buildResponsesResult` `:419-457`.
- `src/translator/responses/chat-to-responses.ts:43-47` (limits), `:49-68` (non-stream), `:70-766`
  (`ChatToResponsesStreamTranslator`: ctor limits `:97-110`, `onChunk` `:124-136`, `onDone` `:138-162`, `onError`
  `:164-166`, chunk validation `:168-222`, envelope `:224-235`, choice index `:237-246`, finish reason `:248-270`,
  message dispatch `:272-282`, phase `:284-294`, content/refusal `:296-327`, message delta `:329-353`, reasoning
  omission `:355-368`, tool calls `:370-436`, output chars `:438-442`, tool metadata `:444-469`, open lane `:471-497`,
  message lane `:499-538`, created/in_progress `:540-564`, finish `:566-639`, close lanes `:641-728`, emit `:736-744`,
  fail `:746-765`).
- `docs/responses-stream-compatibility.md:79-142`: bridge stream contract; `docs/design/model-routing.md:190-215`
  (Responses strategy selection, bridge eligibility, create only), `:267-283` (bridge owns its own validation and does
  not run native input policies).
- `src/lib/error.ts:115-129` (`throwInvalidRequestError` 400 `{message,type:"invalid_request_error",param,code?}`),
  `:131-140` (`fromTranslationFailure` 400/502 `{message,type:"translation_error",code?}`), `:150-160`
  (`withTranslationErrors`); `src/translator/anthropic/translation-issue.ts:9-24` (`TranslationFailure` 400|502).

## Scope

### A. Selection, config and the 3 x 3 table

**Config keys (defaults).**
- `responsesChatCompletionsFallback`: boolean, **default false** (ghc-proxy parity, `config-store.ts:16-18`). Already
  registered (`GhcpConfigKeyRegistry.cs:103`); 0010 marks it `AppliedInThisBuild: true`, exposes it on
  `GhcpRuntimeOptions`, and passes it to `WireSelector`/`GenerativePipelineRunner`. Only the `/responses` create routes
  use it; `input_tokens`, retrieve, `input_items` and delete keep their existing behavior (`model-routing.md:209-215`).
- `crossWireReach`: **new ghcp-only** boolean, **default true** (D6: on by default, switch to disable). Add it to
  `GhcpConfigKeyRegistry` (owner 0010, `AppliedInThisBuild: true`), `GhcpConfigFile`, `GhcpRuntimeOptions` and
  `GhcpOptionsResolver`; update `GhcpConfigResilienceTests.EveryTypedKeyRoundTripsIntoItsProperty`. One key gates all
  three new-delta cells: Chat client -> Responses-only models, Chat client -> Messages-only models, Responses client ->
  Messages-only models. Document it in parity-matrix.md (Config table + delta `cross-wire-reach`).

**Selector ladder.** `WireSelector.Select` gains a `WireSelectionOptions(bool ResponsesChatCompletionsFallback = false,
bool CrossWireReach = true)` parameter (or an equivalent record with those defaults; the 3-arg call sites in the
existing tests keep production defaults). The ladder is a pure function of `(clientProtocol, facts, profile, options)`:

| Client | Model profile | Order (first match wins) | Result | Reason |
|---|---|---|---|---|
| Chat Completions | image-only (`profile.IsImageOnly`) | 1 | `400 invalid_request_error`, `param:"model"`, `This model only supports Images. Use /v1/images/generations or /v1/images/edits.` | unchanged (`:23-26`) |
| Chat Completions | catalog-known and does **not** advertise `/chat/completions` | 2 | if `CrossWireReach` and advertises `/responses` -> translated `CopilotResponses`; else if `CrossWireReach` and advertises `/v1/messages` -> translated `CopilotMessages` | delta D6; order `responses` before `messages` when both are advertised and chat is not |
| Chat Completions | otherwise (advertises `/chat/completions`, unknown id, no endpoints member, empty endpoints, family-resolved default, `CrossWireReach=false`) | 3 | passthrough-patched `CopilotChat` | 0005 parity; `CrossWireReach=false` restores ghc-proxy chat forwarding |
| Anthropic Messages | image-only | 4 | `400` image-only message | unchanged |
| Anthropic Messages | native eligible (`CopilotFidelityTable.CanServeNativeMessages`) | 5 | passthrough-patched `CopilotMessages` | 0006 |
| Anthropic Messages | `ResolutionReason != Family` and advertises `/responses` | 6 | translated `CopilotResponses` | 0009 (no 400 after 0009) |
| Anthropic Messages | otherwise | 7 | translated `CopilotChat` (with `OutputFormat` rejection when present) | 0007a |
| Responses | model unresolved (`profile.Model is null`) | 8 | `400 invalid_request_error`, `param:"model"`, `The selected model could not be resolved.` | 0008 |
| Responses | advertises `/responses` | 9 | passthrough-patched `CopilotResponses` | 0008 |
| Responses | not `/responses`, `ResponsesChatCompletionsFallback=true`, advertises `/chat/completions` | 10 | translated `CopilotChat` (bridge) | ghc-proxy parity; `capabilities.ts:4-12` |
| Responses | not `/responses`, does not take step 10, `CrossWireReach=true`, advertises `/v1/messages` | 11 | translated `CopilotMessages` | delta D6 |
| Responses | otherwise | 12 | `400 invalid_request_error`, `param:"model"`, `The selected model does not support the responses endpoint.` | 0008 / ghc-proxy (`capabilities.ts:4-12`) |

Image-only gate is checked before steps 2-3 for Chat clients (step 1), before step 5 for Messages clients (step 4), and
does not apply to Responses clients (existing `SelectResponses` behavior). `Family` resolution for Chat/Messages is
unchanged (`ModelResolutionReason.Family`; D5 stays 0011).

**The 3 x 3 table** (nine cells; "minimal" = one user text turn, "tool-calling" = one function tool declared and one
`tool_calls`/`tool_use` round-trip in the history; both served unless the cell is rejected):

| Client \ selected wire | Chat (`chat/completions`) | Messages (`v1/messages`) | Responses (`responses`) |
|---|---|---|---|
| Chat Completions | **served**, passthrough-patched (0005), path `/chat/completions`, for chat-advertising/unknown/empty-endpoint models; image-only 400 (delta reason: 0005 parity) | **served by default** (delta `cross-wire-reach`, `CrossWireReach=true`), translated Chat -> Messages, path `/v1/messages`, when the model does not advertise `/chat/completions` and advertises `/v1/messages`; with `CrossWireReach=false` the cell is not selected and the request stays Chat passthrough (upstream decides); `ChatToMessages` cells | **served by default** (delta `cross-wire-reach`), translated Chat -> Responses, path `/responses`, when the model does not advertise `/chat/completions` and advertises `/responses`; with `CrossWireReach=false` stays Chat passthrough; `ChatToResponses` cells |
| Anthropic Messages | **served**, translated Messages -> Chat, path `/chat/completions` (0007a), when not native-eligible and no eligible Responses target; format on Chat is 400 `translation_error` `unsupported_output_format` | **served**, passthrough-patched (0006), path `/v1/messages`, when native-eligible (protocol valid; structured output gate in `CopilotFidelityTable`); structured output with `description`/`strict` on a model without a Responses target is 400 (0007a) | **served**, translated Messages -> Responses, path `/responses` (0009), when exact/normalized model advertises `/responses` and is not native-eligible; family ids never trigger this cell (0009) |
| Responses | **rejected by default**: `400 invalid_request_error`, `param:"model"`, `The selected model does not support the responses endpoint.` (`responsesChatCompletionsFallback=false`, ghc-proxy `config-store.ts:16-18`); **served when the key is true** and the model advertises `/chat/completions`: translated Responses -> Chat bridge, path `/chat/completions` (`ResponsesChatBridgeParity`); the `store` rule and mapping rows in scope C/D apply. A model advertising both chat and messages takes this cell before the Messages cell when the key is true; with the key false it takes Messages when `CrossWireReach` is true | **served by default** (delta `cross-wire-reach`, `CrossWireReach=true`), translated Responses -> Messages, path `/v1/messages`, when the model does not advertise `/responses` and advertises `/v1/messages`; with `CrossWireReach=false` or no messages endpoint it is the `400` above; `ResponsesToMessages` cells | **served**, passthrough-patched (0008), path `/responses`, when the model advertises `/responses`; unknown model / non-Responses model follow the ladder rows; `/responses/input_tokens` and resource routes do not use the bridge |

`ThreeByThreeMatrix` (18 cases): `chat-chat-{minimal,tool}`, `chat-messages-{minimal,tool}`,
`chat-responses-{minimal,tool}`, `messages-chat-{minimal,tool}`, `messages-messages-{minimal,tool}`,
`messages-responses-{minimal,tool}`, `responses-chat-{minimal,tool}` (asserts the default rejection, and with
`ResponsesChatCompletionsFallback=true` the served selection), `responses-messages-{minimal,tool}`,
`responses-responses-{minimal,tool}`. Each asserts the exact `WireSelection` (`Tier`, `Wire`, `ClientProtocol`), the
path label, and any rejection (`HttpStatus`, `Kind`, `Message`, `Param`, `Code`) against a 0010-owned fixture
`Fixtures/ResponsesChatBridge/selection.oracle.json` (not `Fixtures/WireSelection`).

`BridgeSelectionConfig` (6 cases): `defaults`, `cross-wire-off-chat-responses`, `cross-wire-off-chat-messages`,
`cross-wire-off-responses-messages`, `fallback-on-responses-chat`, `fallback-on-precedence` (chat+messages model:
Chat bridge when the flag is true, Messages when false).

**Parity-matrix delta rows.** `messages-responses-pending` is already deleted by 0009 (absent after the 0009 merge;
0010 does not reintroduce it). `cross-wire-reach` is extended: it names the `crossWireReach` key (default true), the
three new-delta cells (Chat -> Responses-only, Chat -> Messages-only, Responses -> Messages-only) and the disabled
behavior (pre-0010 selection). `chat-token-field` is extended in wording to the Responses -> Chat mapping (always
`max_completion_tokens`; `applyChatCompletionsTokenParam` is the deleted shim, decision 16).
`overload-fallback-cross-wire-pending` **stays**: 0012's same-wire restriction now also covers a Responses source
whose bridge selected `CopilotChat`, a Chat source that selected `CopilotResponses`/`CopilotMessages`, and the new
Messages-wire target; a different target wire still returns the source error. 0011 removes the restriction.

**Runner.** `GenerativePipelineRunner.Prepare` passes the options to `WireSelector.Select` and replaces the
Messages-only translated branch with a translated-tier dispatcher keyed by `(clientProtocol, selected wire)`:
- Chat client + `CopilotResponses`: `OpenAiChatRequestDecoder` -> `CopilotResponsesAdapter.Encode` +
  `BuildTranslated` (0009) -> body.
- Chat client + `CopilotMessages`: `OpenAiChatRequestDecoder` -> `CopilotMessagesAdapter.Encode` (+ Messages clamp).
- Responses client + `CopilotChat`: bridge request mapping (scope C) -> `CopilotChatAdapter.Encode` (bridge mode).
- Responses client + `CopilotMessages`: `OpenAiResponsesRequestDecoder` -> `CopilotMessagesAdapter.Encode`.
- Messages client cases stay exactly as 0007a/0009 implement them.
Each translated plan records `tier=translated`, the wire and the client protocol in `PatchOutcome`; the response path
(`WriteGenerationJsonAsync`/`WriteGenerationStreamAsync`) selects the outbound decoder and inbound encoder by
`(clientProtocol, output)` (scope D/E/F). The pristine request lease stays the single owner through the exchange and
the overload-fallback hop (`GenerativePipelineRunner.cs:166`; canonical-ir.md section 3). Same-wire overload fallback
is preserved: `OverloadFallbackEligibility` calls `WireSelector.Select` with the same options, compares the selected
wire to the source wire, and `Rejection(OpenAiResponsesRequestFacts, target)` is replaced by the same-wire check
(`OverloadFallbackEligibility.cs:66-77`); a different wire still returns `cross-wire-pending` (delta
`overload-fallback-cross-wire-pending` stays; 0011 removes it). No new cross-wire fallback.

### B. IR additions and 0007a pin handling

One IR revision, shared by every cell above; every existing 0007a/0008/0009 byte must stay identical when the new
members are absent:
- `ConversationPart`: add `RefusalPart(ConversationText Text)` (Chat/Responses refusal output). Every existing encoder
  states what it does when it sees one: Chat encoder writes it as `refusal` on a message/delta; Anthropic response
  encoder flattens it to a text block (no Anthropic refusal block) with effect `lossy_refusal_flattened`; Anthropic
  stream encoder treats a refusal delta as `text_delta`.
- `ConversationStreamPartKind`: add `Refusal`; `ConversationStreamEventKind`: add `RefusalDelta`, `PhaseChanged`;
  `ConversationStreamEvent` gains `RefusalDeltaEvent(int Index, ConversationText Text)` and
  `PhaseChangedEvent(ConversationText Phase)`. The Anthropic stream encoder writes `RefusalDelta` as a text delta and
  ignores `PhaseChanged` (no bytes). `Fixtures/AnthropicToChat/ir-union-members.json` is regenerated by
  `build.fsx source-literal-guard --write-unions`, and `AnthropicToChatStreamUnionTests` adds the two rows (expected
  event type `content_block_delta` and `[]`) — a 0007a fixture pin, not an evidence or threshold edit (0009 did the
  same for `SignatureDelta`/`KeepAlive`).
- `ConversationToolDeclaration`: add `CustomTool(ConversationText Name, ConversationText? Description,
  ConversationJson? Format)`; optional `ConversationText? Namespace { get; init; }` on `FunctionTool` and `CustomTool`.
- `ConversationPart.ToolCallPart`: optional `ConversationText? Namespace { get; init; }` and
  `ConversationText? ArgumentsText { get; init; }` (the exact source argument string). `ArgumentsText` wins over
  `ArgumentsJson` re-serialization where the source wire carries a JSON string (Chat/Responses); `ArgumentsJson` stays
  the parsed object used by Messages. Existing encoders write `ArgumentsText` when non-null and keep their current
  bytes when null.
- `ConversationRequest`: `bool? ParallelToolCalls { get; init; }` (Chat/Responses top-level field; the Messages
  `tool_choice.disable_parallel_tool_use` remains `ConversationToolChoice.ParallelToolCalls` with its existing
  0007a lossy handling), `ConversationResponsesEcho? ResponsesEcho { get; init; }`. `ConversationResponsesEcho` is a
  Kernel record holding the raw response-envelope echoes the Responses client supplied: `previous_response_id?`,
  `conversation?`, `instructions?`, `metadata?`, `parallel_tool_calls?`, `temperature?`, `tool_choice?`, `tools?`,
  `top_p?`, `truncation?`, `store?`, `user?`, `service_tier?` (each a borrowed `ConversationJson` or text; null when
  absent), so `buildResponsesResult` (`chat-to-responses-protocol.ts:419-456`) is reproduced without reading the
  request again.
- `ConversationTurn`: optional `ConversationText? Phase { get; init; }` (assistant `commentary`/`final_answer`);
  `ConversationResponse`: optional `ConversationText? Phase { get; init; }`.
- `ProxyErrorBody.TypeFor`: `TranslationFailure` at status >= 500 returns `translation_error` when `Code` is non-null
  (the bridge's `fromTranslationFailure` shape, `error.ts:131-140`), and stays `error` when `Code` is null (existing
  0006/0007a/0009 behavior). Document in canonical-ir.md section 3.
- `OpenAiResponsesProtocol` gains `OpenAiResponsesRequestDecoder` (validated Responses document + `ModelProfile` ->
  `ConversationRequest` + `ResponsesEcho`), `OpenAiResponsesResponseEncoder` and `OpenAiResponsesStreamEncoder`
  (IR -> Responses JSON/SSE, the bridge output contract + tests in scope D/F). `OpenAiChatProtocol` gains
  `OpenAiChatRequestDecoder`, `OpenAiChatResponseEncoder` and `OpenAiChatStreamEncoder` (IR -> Chat JSON/SSE).
  `CopilotMessagesWire` gains `CopilotMessagesRequestEncoder`, `CopilotMessagesResponseDecoder` and
  `CopilotMessagesSseDecoder` (IR <-> Anthropic Messages). The three adapters gain the methods that dispatch to these
  codecs; no new implementation of either adapter interface is added (count stays 6).
- **`OpenAiResponsesAdapter` callers and the 0009 adapter-count deviation.** 0009 added `OpenAiResponsesAdapter` as a
  15-line same-protocol entry point (no IR decoder) so the `/responses` routes validate through
  `IInboundConversationAdapter`, and `adapter-count` expects six pairs (0009's `SourceRules.fs` expected table and
  plant: six adapters plus one duplicate). 0010 keeps those callers (`Responses` create and `ResponsesResources`
  validate/validate-schema through it) and adds `Decode`, `MapTranslationFailure` and the response/stream encoding
  entry points on the same adapter; it adds no seventh pair, does not edit `SourceRules.fs`/`Plants.fs`, and keeps
  the 0009 adapter self-test plants valid.

### C. Responses -> Chat create bridge: request mapping

Applies when scope A selects translated `CopilotChat` for `ClientProtocol.OpenAiResponses`
(`ResponsesChatCompletionsFallback=true`). Handler order (`handler.ts:57-125`): ingest validation (0008 validator,
unchanged) -> marker strip (0008 op 1 semantics, `handler.ts:57-125` marker handling in the ingest) -> resolved model
(0008 resolution) -> **bridge branch**:
1. emulator absent (0015 is out of scope): `originalPayload.store !== false` (absent, `null`, `true`) ->
   `400 invalid_request_error`, `param:"store"`, `code:"unsupported_responses_state"`,
   `store defaults to true and requires the local Responses emulator; set store=false for stateless Chat translation.`
   (`handler.ts:60-66`). The translator's own store check (`responses-to-chat.ts:126-128`) is unreachable through the
   route; one case covers both.
2. clamp `reasoning.effort` with `CopilotResponsesPatchPlan.ClampEffort` (0009's `internal static`; same rules as
   `parameter-filter.ts:239-324`); changed -> effect `responses.reasoning_effort_lowered` (`handler.ts:67-68`).
3. decode and map into IR (`OpenAiResponsesRequestDecoder` + the bridge policy in `OpenAiResponsesProtocol`), then
   `CopilotChatAdapter.Encode` in bridge mode; any `ConversationTranslationException` maps to the reference 400/502
   envelope (scope D error rule). The bridge branch **returns before** native tool transforms, `store:false`, input
   filtering, remote-image rejection, phase strip, parameter filters, floor and `stream:null` removal
   (`handler.ts:57-78`; `model-routing.md:277-283`); those native ops do not run on a bridge request.
4. capability checks (`responses-to-chat.ts:91-113`) run before dispatch with the reference codes/messages:
   `unsupported_tool_calls` (tool declarations or call/output items when `supports.tool_calls !== true`),
   `unsupported_parallel_tool_calls` (`parallel_tool_calls === true` or a parallel call batch when
   `supports.parallel_tool_calls !== true`), `unsupported_streaming` (`stream === true` when `supports.streaming ===
   false`), `unsupported_vision` (any message/tool-output image when `supports.vision !== true`),
   `unsupported_structured_output` (`text.format.type === "json_schema"` without `supports.structured_outputs`, and
   `tools[i].strict === true` without `supports.structured_outputs`, `responses-to-chat.ts:218-220,170-175`).
   `text.format.type === "json_object"` needs no structured-output capability (`fallback-eligibility.ts:31-35`).

**R1 - payload validation and scalar mappings** (`responses-to-chat.ts:115-193,195-272,274-346`; every row is one
`ResponsesToChatRequest` case; `200` = translated, `400` = pre-dispatch `translation_error` unless stated):

| Case | Reference | Outcome |
|---|---|---|
| `unknown-payload-key` | `:119`, `:47-79`, `validation.ts:27-37` | 400 `unsupported_responses_field`: `payload.<k> is not supported by the Responses-to-Chat bridge.` |
| `background-true` | `:120-122` | 400 `unsupported_background`: `background=true is not supported by the Chat bridge.` |
| `conversation` | `:123-125` | 400 `unsupported_responses_state`: `conversation and previous_response_id must be resolved by the local emulator before Chat translation.` |
| `previous-response-id` | `:123-125` | same (validator allows it; 0008 `ValidateConversation`) |
| `store-not-false` (3 fixtures: absent, null, true) | `handler.ts:60-66`; `responses-to-chat.ts:126-128` | 400 `invalid_request_error`, `param:"store"`, `code:"unsupported_responses_state"`, message in scope C step 1; `store:false` is accepted and is on every 200 fixture |
| `prompt-validator-first` | 0008 validator (`Root.cs:245-262`) before `:129-131` | 400 `invalid_request_error`, `param:"prompt"`, `The prompt field is not supported by the Responses API.`; the translator's `unsupported_prompt` row is `NotApplicable` (validator fixture) |
| `max-tool-calls` | `:132-134` | 400 `unsupported_max_tool_calls`: `max_tool_calls has no Chat Completions equivalent.` |
| `safety-identifier` | `:135-137` | 400 `unsupported_safety_identifier`: `safety_identifier has no safe Chat Completions equivalent.` |
| `prompt-cache-options` | `:138-140` | 400 `unsupported_prompt_cache_options`: `prompt_cache_options cannot be guaranteed through Chat Completions.` |
| `prompt-cache-retention` | `:141-143` | 400 `unsupported_prompt_cache_retention`: `prompt_cache_retention cannot be guaranteed through Chat Completions.` (decision 15: on this translated cell the field is a pre-dispatch 400; on the native Responses wire 0008 op 0 still drops+counts. No upstream fixture carries it, so `deprecated-field-guard` passes. The Responses->Messages cell uses the same 400.) |
| `truncation-auto` | `:144-146` | 400 `unsupported_truncation`: `truncation=auto cannot be represented through Chat Completions.`; `truncation:"disabled"` is accepted, echoed in the response envelope, not forwarded |
| `context-management-nonempty` | `:147-149` | 400 `unsupported_responses_compaction`: `context_management cannot be represented through Chat Completions.` |
| `context-management-empty` | `:147-149` | 200; empty array accepted, not forwarded, echoed as an extension only if present in echo (not sent to Chat) |
| `service-tier` | `:150-152` | 400 `unsupported_service_tier`: `service_tier has no safe Chat Completions mapping.` |
| `client-metadata` | `:153-155` | Lossy `lossy_client_metadata_omitted`; omitted from Chat |
| `prompt-cache-key` | `:156-158` | Lossy `lossy_prompt_cache_key`; omitted from Chat |
| `stream-options-include-obfuscation` | `:159-163` | Lossy `lossy_stream_obfuscation`; Chat's own `stream_options.include_usage:true` is written by the Chat encoder when `stream:true` (never the client's value) |
| `stream-options-unknown-key` | `:159-160` | 400 `unsupported_responses_field`: `stream_options.<k> is not supported ...` |
| `reasoning-summary` | `:165-169` | Lossy `lossy_reasoning_summary`; `reasoning.summary` is not forwarded to Chat |
| `reasoning-generate-summary` | `:170-172` + decision 15 | Legacy `generate_summary` is upgraded to `summary` by the decoder, then Lossy `lossy_reasoning_summary` (one issue for the resulting summary); no upstream fixture carries `generate_summary` |
| `reasoning-unknown-key` | `:165-166` | 400 `unsupported_responses_field`: `reasoning.<k> is not supported ...` |
| `include-encrypted-content` | `:174-178` | Lossy `lossy_reasoning_include`; omitted from Chat |
| `include-other` | `:179-181` | 400 `unsupported_include`: `include=<v> cannot be represented through Chat Completions.` |
| `text-verbosity` | `:189-191` | Lossy `lossy_text_verbosity`; omitted from Chat (validator restricts to low/medium/high) |
| `text-unknown-key` | `:188-189` | 400 `unsupported_responses_field`: `text.<k> is not supported ...` |
| `top-k-validator-first` | 0008 validator `Root.cs:75-82`; translator `:257-261` | 400 `invalid_request_error` (0008 validator) on `top_k`; translator row `NotApplicable`, proved by the validator fixture |
| `metadata-echo` | `:89`, `:446` | 200; `metadata` is echoed in the Responses result only, never sent to Chat, no lossy issue (response metadata) |
| `user-forwarded` | `:315` -> CAPI `user` | 200; Chat `user` written when non-null (null/absent omitted) |
| `temperature-top-p` | `:313-314` | 200; forwarded when non-null; null/absent omitted on Chat |
| `max-output-tokens-value` | `:309-311`, `:270-271`; decision 16 | 200; Chat `max_completion_tokens` = the value for **every** model; `applyChatCompletionsTokenParam` (GPT-5.4 list, `parameter-filter.ts:147-175`) is a deleted shim and is not ported; `deprecated-field-guard` passes on every `.out.chat.json` |
| `max-output-tokens-absent` | `:309-311` | 200; Chat `max_completion_tokens` = catalog `limits.max_output_tokens` when that limit exists, else omitted (the reference CAPI plan writes `max_tokens: request.maxTokens`, no later op 8 default runs on the bridge) |
| `max-output-tokens-null` | `:309-310` | 200; key omitted (reference `Object.hasOwn` true -> `null ?? undefined` -> CAPI omits `max_tokens`); no catalog default |
| `parallel-tool-calls-false` | `:253-256` | 200; forwarded as Chat `parallel_tool_calls:false` (also `true` when sent) |
| `stream-null` | `:312` | 200; omitted (Chat request has no `stream` key) |
| `model-resolved-writeback` | `:307`, `:323-325` | 200; resolved catalog id is written as Chat `model` |
| `effort-advertised` | `:298-304`, `:319-321`, `:332` | 200; Chat `reasoning_effort` = effort; no `thinking_budget` (no `thinking` config in CAPI for this request) |
| `effort-clamped` | `handler.ts:67-68`; `parameter-filter.ts:239-278` | 200; ranked effort lowered to the highest advertised; effect `responses.reasoning_effort_lowered`; Chat `reasoning_effort` = clamped value |
| `effort-unadvertised` | `:298-304` | 400 `unsupported_reasoning_effort`: `reasoning.effort=<v> is not advertised by model <id>.` (model with no advertised list) |
| `effort-none-advertised` | `:298-304` | 200; `none` accepted when advertised; Chat `reasoning_effort:"none"` |
| `effort-grok-none` | `parameter-filter.ts:291-324`; `:298-304` | 200; `grok-4.5`+`none` rewritten to the lowest advertised ranked effort with effect `responses.reasoning_effort_lowered`, then sent as `reasoning_effort` |
| `unsupported-tool-calls` | `:97-100` | 400 `unsupported_tool_calls`: `Model <id> does not advertise Chat tool calls.` |
| `unsupported-parallel-tool-calls` | `:101-106` | 400 `unsupported_parallel_tool_calls` (payload `parallel_tool_calls:true` on a model without the capability) |
| `unsupported-parallel-history-batch` | `:101-106`, `input:458-470` | 400 `unsupported_parallel_tool_calls` (two consecutive call items in history) |
| `unsupported-streaming` | `:107-109` | 400 `unsupported_streaming`: `Model <id> does not advertise streaming.` |
| `unsupported-vision` | `:110-112` | 400 `unsupported_vision`: `Model <id> does not advertise vision input.` (message image or tool-output image) |
| `unsupported-structured-output-json-schema` | `:218-220` | 400 `unsupported_structured_output`: `JSON Schema output is not advertised by model <id>.` |
| `unsupported-structured-output-tool-strict` | `:170-175` | 400 `unsupported_structured_output`: `tools[<i>].strict=true cannot be preserved for model <id>.` |
| `json-object-without-structured-outputs` | `:212-214`; `fallback-eligibility.ts:31-35` | 200; `text.format` `json_object` -> Chat `response_format:{type:"json_object"}` |
| `text-format-text` | `:199-211` | 200; no `response_format` |
| `text-format-json-object` | `:212-214` | 200; `response_format:{type:"json_object"}` |
| `text-format-json-schema` | `:215-242` | 200; `response_format:{type:"json_schema",json_schema:{name,schema}}`; `name` required, schema must be object; validator already enforces shape (`ValidateTextConfig`) so missing/invalid fields are validator 400s (NotApplicable translator rows) |
| `text-format-json-schema-description-strict` | `:226-241` | 200; `description` carried when non-null string, `strict` carried when boolean |

**R2 - input items and turns** (`responses-to-chat-input.ts:30-38,134-557`; one case each):

| Case | Reference | Outcome |
|---|---|---|
| `input-absent` | `:358-360` | 200; no turns; `instructions` still leads |
| `input-string` | `:361-365` | 200; one user text message |
| `message-text` | `:183-222`, `:379-381` | 200; user/assistant/system/developer message with string content |
| `message-content-blocks` | `:134-181` | 200; text + image blocks; single text block becomes string `content` in Chat |
| `message-empty-content` | `:142-150` | 200; absent/null/empty content -> one empty text block -> Chat `content:""` |
| `message-status-in-progress` | `:193-196` | 400 `invalid_function_call_history`: `input[i].status=in_progress is not a complete message.` |
| `message-status-failed` | `:197-199` | Lossy `lossy_message_status`; status omitted |
| `message-id` | `:200-203` | Lossy `lossy_response_item_metadata`; non-empty string validated (`invalid_responses_field`) |
| `message-annotations-logprobs` | `:66-83`, `:204-205` | Lossy `lossy_response_item_metadata` for each non-empty array; non-array is 400 `unsupported_responses_field` |
| `message-phase-assistant` | `:206-221`; `plan-builder.ts:151` | 200; `commentary`/`final_answer` on an assistant message carried as Chat message `phase` (via `ConversationTurn.Phase`); validator permits the enum |
| `message-phase-user` | `:210-212` | Lossy `lossy_message_phase`; phase omitted on non-assistant |
| `message-role-developer` | `:190-192`; `plan-builder.ts:186-188` | 200; Chat message role `developer` |
| `message-role-system` | `:190-192` | 200; Chat message role `system` |
| `message-refusal` | `:166-173` | Lossy `lossy_refusal_content`; flattened to text block |
| `message-unknown-key` | `:188`, `:30` | 400 `unsupported_responses_field` |
| `image-data-url` | `:107-132`, `:116-119` | 200; `image_url` http(s) or `data:` URL required; detail `low`/`high`/`auto` carried, absent omitted |
| `image-http-url` | `:116-119` | 200; HTTP(S) URL forwarded as `image_url` (bridge does not run the native remote-image rejection; capability `vision` checked) |
| `image-file-id` | `:112-115` | 400 `unsupported_input_file`: `...file_id cannot be resolved by the Chat bridge.` |
| `image-bad-url` | `:117-119` | 400 `unsupported_input_image`: `...image_url must be an HTTP(S) or data URL.` |
| `image-detail` | `:120-123` | 200; detail carried (validator restricts enum; invalid -> validator 400) |
| `image-breakpoint` | `:85-105`, `:124` | `prompt_cache_breakpoint` with `mode:"explicit"` -> Lossy `lossy_prompt_cache_breakpoint`; unknown keys/modes 400 `unsupported_responses_field` |
| `image-breakpoint-bad-mode` | `:97-99` | 400 `unsupported_responses_field`: `...prompt_cache_breakpoint.mode must be explicit.` |
| `input-file` | `:177-178` | 400 `unsupported_input_file`: `...file attachments are not supported by the Chat bridge.` |
| `content-unknown-type` | `:179` | validator-first 400 (0008 content union; `NotApplicable` translator row) |
| `item-unknown-type` | `:405-407` | 400 `unsupported_hosted_tool`: `Input item type <t> cannot be represented by Chat Completions.` |
| `function-call` | `:224-262`, `:385-387` | 200; assistant `tool_calls` with alias name and raw arguments string |
| `function-call-arguments-invalid-json` | `:243-249` | 400 `invalid_function_call_history`: `...arguments is not valid JSON.` |
| `function-call-arguments-not-object` | `:250-252` | 400 `invalid_function_call_history`: `...arguments must decode to a JSON object.` |
| `function-call-status-unresolved` | `:240-242` | 400 `invalid_function_call_history`: `...status=<s> is unresolved.` |
| `function-call-duplicate-id` | `:408-412` | 400 `invalid_function_call_history`: `Duplicate function call ID <id>.` |
| `custom-tool-call` | `:264-290` | 200; `custom_tool_call` -> assistant `tool_calls` with alias and arguments `{"input":<input>}` (JS `JSON.stringify`), descriptor `{type:"object",properties:{input:{type:"string"}},required:["input"]}` |
| `function-call-output` | `:292-325`, `:391-393` | 200; user turn `tool_result` -> Chat `role:"tool"` with `tool_call_id` and content (string or blocks per CAPI `serializeContentBlocks`) |
| `function-call-output-blocks` | `:313-324`, `:134-181` | 200; text/image content blocks; empty content -> `content:null` |
| `output-orphan` | `:526-529` | 400 `invalid_function_call_history`: `Tool output <id> has no matching function call.` |
| `output-duplicate` | `:530-532` | 400 `invalid_function_call_history`: `Tool output <id> was provided more than once.` |
| `output-kind-mismatch` | `:533-535` | 400 `invalid_function_call_history`: `Tool output <id> does not match its call type.` |
| `output-namespace-mismatch` | `:536-538` | 400 `unsupported_namespace`: `Tool output <id> used a different namespace than its call.` |
| `output-name-mismatch` | `:539-541` | 400 `invalid_function_call_history`: `Tool output <id> used a different tool name than its call.` |
| `custom-tool-call-output` | `:309-311`, `:394-396` | 200; `output` must be a string (`invalid_responses_field` otherwise) -> text tool result |
| `reasoning-plain` | `:327-352`, `:397-399` | Lossy `lossy_reasoning_omitted_from_prompt`; no turn emitted; `summary` shape validated (bad -> 400 `unsupported_responses_field`) |
| `reasoning-encrypted` | `:329-331` | 400 `unsupported_encrypted_reasoning`: `input[i].encrypted_content cannot be decrypted or replayed through Chat.` |
| `reasoning-summary-invalid` | `:333-345` | validator-first 400 if shape fails 0008 validator (`ValidateReasoningSummaryItem`), else translator 400 `unsupported_responses_field`; `NotApplicable` proved by validator fixture |
| `compaction` | `:400-402` | 400 `unsupported_responses_compaction`: `Compaction history cannot be replayed through Chat Completions.` |
| `item-reference` | `:403-404` | 400 `unsupported_responses_state`: `item_reference requires server-side Responses state and is not resolvable by Chat.` (the bridge does not run native op 5) |
| `instructions-string` | `:349`, `:479-481` | 200; leading system message with the instructions text |
| `instructions-empty` | `:479-481` | 200; leading system message `content:""` |
| `unresolved-calls-at-end` | `:552-554` | 400 `invalid_function_call_history`: `The request ended with unresolved function calls.` |
| `message-before-parallel` | `:504-507` | 400 `invalid_function_call_history`: `A message appeared before all parallel tool calls were resolved.` |
| `new-call-before-batch` | `:512-515` | 400 `invalid_function_call_history`: `A new tool call appeared before the prior parallel batch was resolved.` |
| `parallel-batch-roundtrip` | `:486-501` | 200; two consecutive calls -> one assistant message with two `tool_calls`; results -> two tool messages in order |
| `tool-result-ordering` | `:503-550` | 200; text before/after tool outputs splits into user/tool/user messages in the reference order |

**R3 - tools and tool_choice** (`responses-to-chat-tools.ts:23-424`; one case each):

| Case | Reference | Outcome |
|---|---|---|
| `tools-absent` | `:147-149` | 200; Chat `tools` omitted |
| `function-tool` | `:158-193` | 200; `{type:"function",function:{name:<alias>,description?,parameters}}` |
| `function-tool-strict-omitted` | `:176-182` | Lossy `lossy_function_tool_strict_omitted`; Chat tool has no `strict` key |
| `function-tool-strict-true` | `:166-175`, `:400-424` | 200 (when `structured_outputs`); Chat `function.strict:true` |
| `function-tool-strict-false` | same | 200; Chat `function.strict:false` |
| `function-tool-parameters-absent-default` | `:129-131` | 200; schema `{type:"object",properties:{}}` |
| `function-tool-schema-verbatim` | `:125-137` | 200; caller `parameters` kept verbatim, the 13 native annotations are **not** stripped (no native `responses_tool_normalize` on the bridge) |
| `function-tool-description` | `:162-165` | 200; description forwarded; non-string -> validator 400 (`NotApplicable` translator row) |
| `function-tool-unknown-key` | `:159` | 400 `unsupported_responses_field`: `tools[i].<k> is not supported ...` |
| `function-tool-namespace-alias` | `:71-76` | 200; Chat name `<ns>__<name>` (sanitized) and reverse map keeps namespace |
| `alias-sanitize-64-bound` | `:57-84` | 200; `[^\w-]` -> `_`, empty -> `tool`, candidate > 64 or duplicated prefixed with `_<fnv1a-base36(key)>`; sorted by key (`localeCompare`; fixtures use ASCII names where collation and ordinal agree — see failure control) |
| `alias-collision-second-hash` | `:95-109` | 200; collision suffix `_<fnv1a-base36(key:collision)>` |
| `custom-tool-text` | `:194-246` | 200; custom descriptor `{input: string}` schema; Chat function tool with alias |
| `custom-tool-apply-patch-grammar` | `:203-232` | 200 when `useFunctionApplyPatch` is on and the definition equals the pinned grammar (`apply-patch-grammar.ts:1-`): Lossy `lossy_custom_tool_grammar`, lowered to the string-input function tool |
| `custom-tool-apply-patch-grammar-disabled` | `:221-226` | 400 `unsupported_apply_patch_grammar`: `The apply_patch grammar is not in the pinned bridge allowlist or the shim is disabled.` |
| `custom-tool-apply-patch-grammar-not-pinned` | `:221-226` | same 400 |
| `custom-tool-other-grammar` | `:215-220` | 400 `unsupported_apply_patch_grammar`: `Custom grammar for <name> cannot be represented by Chat Completions.` |
| `custom-tool-format-text` | `:208-210` | 200; `format:{type:"text"}` accepted |
| `hosted-tool` | `:248-250` | 400 `unsupported_hosted_tool`: `Tool type <t> cannot be executed through Chat Completions.` |
| `duplicate-tool` | `:252-254` | 400 `duplicate_tool`: `Tool <name> is declared more than once.` |
| `tool-choice-absent` | `:322-324` | 200; Chat `tool_choice` omitted |
| `tool-choice-none` | `:325-329` | 200; `"none"` |
| `tool-choice-auto` | `:325-329` | 200; `"auto"` |
| `tool-choice-required` | `:325-329` | 200; `"required"` |
| `tool-choice-invalid-string` | `:329` | 400 `unsupported_tool_choice`: `Tool choice <s> is not supported.` |
| `tool-choice-function-named` | `:335-342` | 200; `{type:"function",function:{name:<alias>}}` |
| `tool-choice-custom-named` | `:336-342` | 200; custom descriptor resolves and emits the Chat function form with its alias |
| `tool-choice-function-apply-patch-custom-fallback` | `:297-314` | 200; `{type:"function",name:"apply_patch"}` resolves a declared custom `apply_patch` when the shim is on |
| `tool-choice-undeclared` | `:281-283` | 400 `unsupported_tool_choice`: `Tool choice <ns::?name> is not declared.` |
| `tool-choice-ambiguous-namespace` | `:284-286` | 400 `unsupported_namespace`: `Tool choice <name> is ambiguous without a namespace.` |
| `tool-choice-allowed-tools-auto` | `:343-374` | 200; `tool_choice:"auto"` and `tools` filtered to allowed keys |
| `tool-choice-allowed-tools-required` | `:343-374` | 200; `tool_choice:"required"` and filtered tools |
| `tool-choice-allowed-tools-empty` | `:349-351` | 400 `unsupported_tool_choice`: `allowed_tools.tools must contain at least one function or custom tool.` |
| `tool-choice-allowed-tools-hosted` | `:358-361` | 400 `unsupported_tool_choice`: `allowed_tools cannot select hosted tool type <t>.` |
| `tool-choice-allowed-tools-undeclared` | `:362-371`, `:281-283` | 400 `unsupported_tool_choice` (not declared) |
| `tool-choice-apply-patch-object` | `:375-382` | 200; `{type:"function",function:{name:<alias>}}` for the declared custom tool |
| `tool-choice-apply-patch-without-shim` | `:377-379` | 400 `unsupported_tool_choice`: `tool_choice.apply_patch requires the function apply_patch shim.` |
| `tool-choice-hosted` | `:383` | 400 `unsupported_tool_choice`: `Hosted tool choice <t> cannot be represented by Chat Completions.` |
| `tool-choice-unknown-key` | `:334` | 400 `unsupported_responses_field` |
| `historical-tool-descriptor` | `:419-446` | 200; a call item naming a tool not declared in `tools` gets a historical descriptor (function: `{type:"object",properties:{}}`, custom: `{input:string}`) and participates in the alias map, but is never in `toolMap` (new upstream calls cannot use it; scope D `unknown-tool` row) |

**Chat body and headers.** The bridge's Chat request is the reference CAPI plan output (`plan-builder.ts:303-348`)
plus `addCapiOnlyFields`/applyStrictToPlan (`responses-to-chat.ts:245-272`), encoded by `CopilotChatRequestEncoder` in
bridge mode: `model` resolved; `messages` serialized exactly as CAPI (`plan-builder.ts:49-199`; tool results are
`role:"tool"`, assistant `phase` when set, assistant `tool_calls` with `{id,type:"function",function:{name:<alias>,
arguments:<raw string>}}`); `max_completion_tokens`; `stream` only when non-null; `temperature`/`top_p` only when
non-null; `user` only when non-null; `tools` only when declared (with `strict` when set); `tool_choice` only when
resolved; `parallel_tool_calls` when set; `response_format` when `text.format` resolved; `reasoning_effort` when effort
present; `stream_options:{include_usage:true}` when `stream:true`; `copilot_cache_control:{type:"ephemeral"}` on the
first system/developer message, the last tool and the last non-user message (`plan-builder.ts:255-285`). Headers are
`CopilotChatRequestShaping.Headers` (`InitiatorResolution.BuildChatHeaders`): initiator from the posted turns
(`inferInitiator` = any assistant/tool -> `agent`) with the client interaction-type override, `X-Interaction-Type`
defaulted (`conversation-agent`/`conversation-user`), `X-Interaction-Id` client header or new UUID,
`X-Agent-Task-Id`/`X-Parent-Agent-Id`/`X-Client-Session-Id`/`X-Client-Machine-Id` when non-empty,
`copilot-vision-request:true` when any message or tool-output content has an image (`plan-builder.ts:333-335`,
`request-context.ts:56-72`; canonical-ir.md section 5). Effects: one `lossy_<kind>` string per recorded issue
(the issue kinds above: `lossy_client_metadata_omitted`, `lossy_prompt_cache_key`, `lossy_stream_obfuscation`,
`lossy_reasoning_summary`, `lossy_reasoning_include`, `lossy_text_verbosity`, `lossy_response_item_metadata`,
`lossy_message_status`, `lossy_message_phase`, `lossy_prompt_cache_breakpoint`, `lossy_refusal_content`,
`lossy_reasoning_omitted_from_prompt`, `lossy_function_tool_strict_omitted`, `lossy_custom_tool_grammar`) and
`responses.reasoning_effort_lowered` on clamping. The reference's aggregate `responses.chat_translation_lossy` counter
(`handler.ts:73-76`) is not a second effect.

### D. Responses -> Chat bridge: response and stream mapping

The bridge's output is the reference `ChatToResponsesStreamTranslator` (`chat-to-responses.ts:70-766`) fed by either a
non-stream Chat result (`translateChatToResponses`, `:49-68`) or Chat SSE chunks through the strategy
(`chat-completions.ts:11-57`). In ghcp the Chat upstream is decoded by the Chat wire decoder in a strict mode selected
for `ClientProtocol.OpenAiResponses` (scope B), emits IR `ConversationResponse`/`ConversationStreamEvent`, and
`OpenAiResponsesResponseEncoder`/`OpenAiResponsesStreamEncoder` emit the Responses contract. The strict decode mode
carries the chunk-shape checks (`chat-to-responses.ts:168-270`, `chat-to-responses-protocol.ts:90-136`): these failures
arrive as `StreamFailed(ProxyErrorKind.TranslationFailure, 502, message, Code:<kind>)` or throw the equivalent before
streaming; the Responses encoder maps a failed non-stream decode to HTTP 502 (`type:"translation_error"` with `code`,
no `param`, `ErrorDialect` OpenAI) and a stream `StreamFailed` to the `error` + `response.failed` sequence below.

**Non-stream response rows** (`ResponsesToChatResponse`, 38 cases; exact output compared to the reference oracle after
generated-id/time normalization, see section I):

| Case | Reference | Outcome |
|---|---|---|
| `text` | `:296-353`, `:566-639`, `protocol.ts:340-364,398-417` | message item (`output_text` content, `assistant`, status `completed`), `output_text`; terminal `response.completed` only used in stream mode |
| `text-and-refusal` | `:329-353`, `:641-689` | message with `output_text` and `refusal` parts in encounter order; `output_text` joins text parts only |
| `refusal-only` | `:321-327` | message with one `refusal` part; `output_text:""` |
| `empty-content` | `:296-298`, `:499-518` | no message state when content is null/empty; `output:[]`, `output_text:""` |
| `message-phase` | `:272-294`, `:348-364` | `phase:"commentary"`/`"final_answer"` carried on the message item |
| `reasoning-omitted` | `:355-368`, `:47` | effect `lossy_reasoning_omitted` once when any of `reasoning_text`/`reasoning_content`/`reasoning_opaque`/`encrypted_content` is non-empty; no reasoning output |
| `tool-call-function` | `:370-436`, `:471-497`, `:692-725` | function item `{type:"function_call",call_id,name,arguments,status:"completed"}`, arguments validated JSON object |
| `tool-call-custom` | `:374-385`, `:309-311` | custom item `{type:"custom_tool_call",call_id,name,input,status:"completed"}`; input unwrapped from `{"input":string}` |
| `tool-call-custom-invalid-wrapper` | `protocol.ts:216-235` | 502 `invalid_custom_tool_call` (non-empty JSON object with a single string `input`) |
| `tool-call-function-invalid-arguments` | `protocol.ts:202-214` | 502 `invalid_upstream_tool_arguments` (empty / incomplete JSON / non-object) |
| `tool-call-parallel` | `:370-436`, `:641-728` | parallel lanes in upstream index order, output indices in open order |
| `tool-call-namespace-reverse-map` | `:444-469`, `:374-395` | alias/canonical reverse map restores original `name` and `namespace` on the output item |
| `tool-call-historical-only-unknown` | `:448-451` | 502 `unknown_upstream_tool`: `Upstream Chat Completions returned an unknown tool call.` (historical tools are not in `toolMap`) |
| `finish-stop` | `protocol.ts:176-180` | `completed`, `incomplete_details:null` |
| `finish-tool-calls` | `protocol.ts:176-180` | `completed` |
| `finish-length-incomplete` | `protocol.ts:181-182` | `incomplete`, `incomplete_details:{reason:"max_output_tokens"}` |
| `finish-content-filter-incomplete` | `protocol.ts:183-184` | `incomplete`, `incomplete_details:{reason:"content_filter"}` |
| `finish-error-502` | `protocol.ts:185-191`, `:153-159` | non-stream -> 502 `upstream_chat_error` message `Upstream Chat Completions returned an error finish reason.` |
| `finish-unknown-502` | `protocol.ts:192-198` | non-stream -> 502 `unknown_finish_reason` message `Upstream Chat Completions returned an unsupported finish reason.` |
| `tool-choice-required-violation` | `protocol.ts:246-279` | completed with `tool_choice` required/forced and zero calls -> 502 `tool_choice_violation`: `Upstream Chat Completions omitted a required tool call.` |
| `tool-choice-allowed-violation` | `protocol.ts:271-278` | completed call outside `allowed_tools`/forced choice -> 502 `tool_choice_violation`: `Upstream Chat Completions returned a tool outside tool_choice.` |
| `tool-choice-none-violation` | `protocol.ts:294-299` | call with `tool_choice:"none"` -> 502 `tool_choice_violation`: `Upstream Chat Completions returned a tool call while tool_choice was none.` |
| `parallel-tool-calls-violation` | `protocol.ts:288-293` | more than one call with `parallel_tool_calls:false` -> 502 `parallel_tool_calls_violation`: `Upstream Chat Completions returned multiple tool calls while parallel_tool_calls was disabled.` |
| `missing-tool-identity` | `protocol.ts:301-307` | completed lane missing name/id/metadata/output index -> 502 `missing_upstream_tool_identity`: `Upstream Chat Completions returned an incomplete tool call identity.` |
| `usage-full` | `protocol.ts:138-174`, `chat-to-responses-protocol.ts:167-173` | `input_tokens`, `output_tokens`, `total_tokens`, `input_tokens_details.cached_tokens`, `output_tokens_details.reasoning_tokens` when present |
| `usage-absent` | `:138-139` | `usage:null` |
| `usage-missing-total` | `:164-165` | `usage:null` when `prompt_tokens` or `total_tokens` is absent/null |
| `usage-invalid` | `:141-162` | non-object usage/details or non-finite token -> 502 `invalid_upstream_usage` / `invalid_<field>` |
| `upstream-error-chunk` | `protocol.ts:121-136`, `:172-174` | `type:"error"` or an `error` key in the result -> 502 `upstream_chat_error` with sanitized message |
| `missing-choices` | `:176-178` | 502 `missing_upstream_choices`: `Upstream Chat Completions response has no choices array.` |
| `multiple-choices` | `:179-180` | 502 `multiple_upstream_choices` |
| `no-message-or-delta` | `:194-199` | 502 `invalid_upstream_choice` / `conflicting_upstream_choice` |
| `conflicting-phase` | `:284-294` | 502 `conflicting_upstream_phase` |
| `envelope-echo` | `protocol.ts:419-456` | `id` `resp_<24hex>`, `object:"response"`, `created_at` from `created` or clock, `model`; echo of `previous_response_id`, `conversation`, `instructions`, `metadata`, `parallel_tool_calls ?? true`, `temperature ?? null`, `tool_choice ?? "auto"`, `tools ?? []`, `top_p ?? null`, `truncation ?? null`, `store ?? null`, `user ?? null`, `service_tier ?? null`; `error`/`incomplete_details` as mapped |
| `failed-finish-envelope-502-translation-error` | `chat-completions.ts:39`, `error.ts:131-140` | non-stream failed result -> HTTP 502 `{error:{message,type:"translation_error",code}}` (no `param`); `ErrorDialect` uses `translation_error` for a 502 `TranslationFailure` carrying a code (scope B) |
| `apply-patch-reverse-map` | `:240-244`, `:374-385` | `{type:"function",name:"apply_patch"}` upstream call maps to a custom tool item when the declared custom tool is `apply_patch` |
| `canonical-name-unique-match` | `:454-469` | upstream name matching exactly one tool's canonical name (no alias hit) resolves; two matches -> unknown tool |
| `unknown-tool` | `:448-451` | 502 `unknown_upstream_tool` |

**Stream rows** (`ResponsesToChatStream`, 36 cases; ordered event list per oracle, no `id:` line, no `[DONE]`):

| Case | Reference | Outcome |
|---|---|---|
| `first-chunk-created-in-progress` | `:540-564`, `:736-744` | first valid chunk emits `response.created` then `response.in_progress`, both with `sequence_number` 0 and 1 and the in-progress envelope |
| `text-delta` | `:329-353`, `:520-538` | `response.output_item.added` (in_progress message), `response.content_part.added` (`output_text`), `response.output_text.delta` |
| `text-done-only` | `:296-319`, `:329-353` | a chunk with `content` and finish reason but no delta still opens the part and emits one delta |
| `text-multiple-deltas` | `:329-353` | deltas append to the same part; multiple text chunks merge |
| `refusal-delta` | `:321-353` | `response.content_part.added` (`refusal`), `response.refusal.delta`; closes with `response.refusal.done` |
| `phase-commentary` | `:284-294` | `phase` appears on the message item in added/done events |
| `tool-function-args-delta-done` | `:370-436`, `:471-497`, `:692-725` | lane opens only after id+name; `response.function_call_arguments.delta` for each new fragment, `...done` with accumulated arguments, `response.output_item.done` |
| `tool-custom-input-delta-done` | `:374-385`, `:696-711` | custom lane emits `response.custom_tool_call_input.delta` + `.done` at close, not on open |
| `tool-parallel` | `:370-436` | multiple lanes by Chat tool index; independent output indices |
| `reasoning-omitted-once` | `:355-368` | one `lossy_reasoning_omitted` effect even across many chunks |
| `usage-only-tail` | `:182-188`, `:566-639` | a usage-only chunk (`choices:[]`) after `finish_reason` updates usage before the terminal event; no terminal until `[DONE]`/EOF |
| `done-terminal` | `chat-completions.ts:46-49`, `:566-639` | `[DONE]` -> close open lanes (`*.done`, `output_item.done`), then `response.completed` |
| `eof-before-finish` | `:138-151` | stream without finish reason -> `response.created` (if absent), `error` (`upstream_stream_eof`), `response.failed`; observer records `Upstream HTTP 200 (response_stream_eof)` |
| `failed-finish` | `:153-159`, `:746-765` | `finish_reason:"error"` -> `error` (code `upstream_chat_error`) then `response.failed` |
| `malformed-json-chunk` | `chat-completions.ts:52`, `:164-166` | `JSON.parse` failure -> `error` `upstream_chat_error`, message `Upstream Chat Completions stream failed.`, `response.failed` |
| `chunk-not-object` | `:169-170` | 502 `invalid_upstream_response`: `Upstream Chat Completions chunk is not an object.` |
| `error-frame-sanitized` | `protocol.ts:81-88,121-136` | upstream error frame with braces/brackets or >240 chars/empty -> `Upstream Chat Completions returned an error frame.`, code `upstream_chat_error` |
| `error-frame-clean` | same | clean upstream error message carried verbatim in the `error` event |
| `multiple-choices` | `:179-180` | streaming error `multiple_upstream_choices` |
| `missing-choices` | `:176-178` | `missing_upstream_choices` |
| `index-nonzero` | `:237-246` | `unknown_upstream_choice` |
| `conflicting-mode` | `:201-206` | `conflicting_upstream_mode` (message/delta mode changes) |
| `conflicting-finish-reasons` | `:266-270` | `conflicting_finish_reason` |
| `model-drift` | `:224-235` | model changed after created -> `conflicting_upstream_model` |
| `invalid-phase` | `:284-294` | `invalid_upstream_phase` |
| `invalid-tool-arguments-at-close` | `protocol.ts:202-214`, `:327-335` | completed lane invalid arguments -> `error` + `response.failed`, item excluded from done events |
| `tool-choice-violation-at-close` | `protocol.ts:246-279`, `:580-605` | close-time validation failure -> `error` event with `tool_choice_violation` then `response.failed`; no output-item done for invalid lanes |
| `parallel-violation-at-close` | `protocol.ts:288-293` | `parallel_tool_calls_violation` |
| `output-char-limit` | `:43-45,106-109,438-442` | exceeding `min(2_000_000, max(16_384, outputTokens*16))` (null/non-finite -> 2,000,000) -> `upstream_output_too_large`: `Upstream Chat Completions exceeded the buffered output limit.` |
| `tool-lane-limit` | `:46,387-388` | more than 1024 lanes -> `upstream_output_too_large`: `Upstream Chat Completions returned too many tool calls.` |
| `sequence-number-monotonic` | `:736-744` | every emitted event carries `sequence_number` from 0 increasing by 1; all events in one stream share the counter |
| `stream-request-with-message-chunk` | `:201-205` | a `message` choice on a `stream:true` request -> `conflicting_upstream_mode` |
| `empty-data-chunk` | `chat-completions.ts:50-52` | empty `chunk.data` ignored; `[DONE]` handled before JSON parse |
| `choices-empty-before-finish` | `:187-188` | `choices:[]` chunk produces no `created` yet and updates envelope/usage |
| `live-reasoning-issue-once` | `:355-368` | reasoning field in a delta triggers the single lossy issue exactly like non-stream |
| `tool-lane-buffers-args-until-id-name` | `:370-436`, `:471-497` | argument fragments before id/name are buffered in the lane and flushed as deltas once the lane opens; function lanes only, custom lanes hold until close |

**Error-flow rule.** Request-side bridge failures (`failResponsesBridge`) are HTTP 400
`{error:{message,type:"translation_error",code:<kind>}}` with no `param` (`error.ts:131-140`);
`store !== false` is the one `invalid_request_error` with `param:"store"` (`handler.ts:61-65`). Response-side failures
are as the tables above (non-stream 502 `translation_error` + code; stream `error` then `response.failed`). Client
abort never synthesizes frames (`execution-strategy.ts:84-95`; `chat-completions.ts:42-45,55`). No frame is dropped
silently: a failure that cannot be represented is a pinned `error`/`response.failed` pair, and a skipped advisory field
is one counted effect row above.

### E. Chat client cells (Chat -> Responses and Chat -> Messages)

`OpenAiChatRequestDecoder` (validated Chat JSON + `ModelProfile` + `ConversationClientContext` -> `ConversationRequest`):
`messages` (system/developer/user/assistant/tool; string or array content; `text`/`image_url{url,detail}` parts; assistant
`tool_calls` with `ArgumentsText` = source string verbatim; tool messages `tool_call_id`), `tools` (function; `strict`
carried), `tool_choice` (string or `{type:"function",function:{name}}`), `max_completion_tokens` (also the legacy
`max_tokens` after the 0005 legacy upgrade; absent/null -> null), `temperature`, `top_p`, `stop`, `stream`,
`stream_options.include_usage`, `response_format` (`TextFormat`/`JsonObjectFormat`/`JsonSchemaFormat`),
`reasoning_effort`, `thinking_budget`, `user`, `parallel_tool_calls`, `n`, `frequency_penalty`, `presence_penalty`,
`logit_bias`, `logprobs`, `top_logprobs`, `seed`; unknown fields become `ConversationExtension`s (rule 6). The 0005
legacy upgrade (`Chat/q*` / canonical-ir section 4) runs before wire selection, so `max_tokens`, `functions`,
`function_call`, assistant `function_call` and `role:"function"` messages are IR-native before this decoder.

**Chat -> Responses** (`ChatToResponses`, 46 cases: 24 request, 12 response, 10 stream). Request: decode via
`OpenAiChatRequestDecoder`, encode via 0009 `CopilotResponsesAdapter.Encode` + `BuildTranslated` (reused unchanged
except `Strict` writing in `WriteFunctionTool` when non-null — null for every 0009 fixture, so 0009 bytes stay
identical — and `ArgumentsText` when set). Mapping:
- fields map 1:1 through the IR: `model` (resolved), `messages` -> `input` items, `temperature`, `top_p`,
  `max_completion_tokens` -> `max_output_tokens` (present value; absent/null -> omitted/null), `stream`, `tools`
  (function tools, schema normalized by the Responses wire's scoped annotation rule — the native Responses op 3
  semantics now apply because the upstream wire is Responses; `strict` written when non-null),
  `tool_choice` (`none`/`auto`/`required`/named function -> `{type:"function",name}`), `parallel_tool_calls` ->
  top-level `parallel_tool_calls`, `response_format` -> `text.format` (`json_schema` with `name`/`schema`/
  `description`/`strict`; `json_object`; `text` omitted), `reasoning_effort` -> `reasoning.effort` (0009 clamp and
  `reasoning.summary` rules), `user` -> IR `Metadata.User` (0009 `safety_identifier`/`prompt_cache_key` user-id split;
  a User value that matches neither pattern is counted `lossy_field_ignored:user`; `metadata` is written by the encoder
  only when the IR carries it).
- **Rejected before dispatch (400 `translation_error`, code listed, no `param`):** `stop` (`stop_sequences` ->
  `unsupported_stop_sequences`, message `Chat stop cannot be forwarded through the Responses execution path.`);
  `n` (`unsupported_n`); `frequency_penalty` / `presence_penalty` / `logit_bias` / `logprobs` / `top_logprobs`
  (`unsupported_logprobs` for the logprob fields, `unsupported_sampling` for penalties/logit_bias); `seed`
  (`unsupported_seed`); remote `image_url` `http(s)://` (Chat input image URLs; the Responses wire rejects external
  URLs, so the Chat adapter rejects before dispatch: `400 invalid_request_error`, `param:"messages[i].content[j].image_url"`,
  `code:"unsupported_input_image_remote_url"`, message `The selected Copilot endpoint does not support external image
  URLs on the Responses API. Use file_id or data URL image input instead.`; a `data:` URL is converted to IR
  `ImagePart` and encoded as a data URL in the Responses input image). Each rejection is one `ChatToResponses` case;
  unknown fields are counted `lossy_field_ignored:<path>`.
- Request cases (24): `minimal-text`, `system-developer-user-assistant`, `tool-calling-function-tools`,
  `tool-choice-named`, `tool-choice-required`, `tool-choice-none`, `parallel-tool-calls`, `image-data-url`,
  `image-remote-url-400`, `tool-result-and-tool-call-history`, `max-completion-tokens-to-max-output-tokens`,
  `max-completion-tokens-absent`, `temperature-top-p`, `stop-400`, `response-format-json-schema`,
  `response-format-json-object`, `response-format-description-strict`, `reasoning-effort`, `user-and-metadata`,
  `legacy-max-tokens-upgraded`, `legacy-functions-upgraded`, `n-400`,
  `penalties-logprobs-logit-bias-seed-400`, `unknown-field-lossy-counted`.
- Response encoding (`OpenAiChatResponseEncoder`/`StreamEncoder`): OpenAI Chat allowlist from `CopilotChatResponseFields`
  / `CopilotChatResponseShaper` (`id`, `object:"chat.completion"|"chat.completion.chunk"`, `created`, `model`,
  `system_fingerprint`, `usage` with `prompt_tokens`/`completion_tokens`/`total_tokens`/`prompt_tokens_details.cached_tokens`
  /`completion_tokens_details.reasoning_tokens`, `choices[{index,finish_reason,message|delta}]`,
  `message/delta{role,content,reasoning_text,tool_calls,refusal?}`; `refusal` is emitted only when a `RefusalPart`
  exists because the Chat client contract carries it in translated responses). Stop-reason map: `EndTurn` ->
  `finish_reason:"stop"`, `MaxTokens` -> `"length"`, `ToolUse` -> `"tool_calls"`, `ContentFilter` -> `"content_filter"`,
  `Refusal` -> `"stop"` with refusal content, `StopSequence` -> `"stop"`, `Incomplete(MaxTokens)` -> `"length"`,
  other `Incomplete`/`None`/`Unmapped` -> `"stop"`, `Failed` -> no 200 success (the error envelope/frame mapped from
  the failed stop reason). Stream: `role:"assistant"` first delta, content deltas, `reasoning_text` deltas, `tool_calls` deltas with
  `index`/`id`/`type`/`function{name,arguments}`, final chunk with `finish_reason`, usage chunk with
  `choices:[]` + `usage` when `stream_options.include_usage` was requested, then `data: [DONE]`. `KeepAlive` emits no
  Chat frame (Chat upstream never emits one; no bytes). Usage mapping is in the `CrossWireUsage` table below.
- Response cases: `non-stream-text`, `non-stream-tool-calls`, `non-stream-reasoning-text`, `non-stream-refusal`,
  `finish-stop`, `finish-length`, `finish-tool-calls`, `finish-content-filter`, `finish-failed-error`, `usage-mapping`,
  `envelope-fields`, `upstream-invalid-json-500`. Stream cases: `stream-text-deltas`, `stream-reasoning-deltas`,
  `stream-tool-args`, `stream-refusal-delta`, `stream-usage-tail`, `stream-done-marker`,
  `stream-length-incomplete`, `stream-failed-error`, `stream-keepalive-ignored`, `stream-upstream-error`. Together with
  the 24 request cases: 46.

**Chat -> Messages** (`ChatToMessages`, 30 cases: 20 request, 5 response, 5 stream). `OpenAiChatRequestDecoder` ->
`CopilotMessagesRequestEncoder`:
- `messages`: `system`/`developer` messages join the top-level `system` (text blocks in order; a message with a
  non-text part is 400 `unsupported_input_content`); `user`/`assistant` messages keep role and blocks; `text` ->
  `{type:"text",text}`; `image_url` data URL -> `{type:"image",source:{type:"base64",media_type,data}}`; remote
  `http(s)` URL -> 400 `unsupported_input_image` (Messages wire images are base64 in 0006; no URL source); assistant
  `tool_calls` -> `tool_use` blocks with `input` parsed from `ArgumentsJson`; tool messages -> `user` message with
  `tool_result` blocks (`tool_use_id`, content text/images); empty content -> `content:[]`/text `""` per the Messages
  validator.
- `max_tokens` (required by Messages): Chat `max_completion_tokens` value; absent/null -> catalog
  `limits.max_output_tokens` when positive; no advertised limit -> 400 `translation_error` `unsupported_max_tokens`
  (`Chat request has no max_completion_tokens and the model advertises no max_output_tokens.`); above the advertised
  limit -> `CopilotMessagesPatchPlan.ClampNumber` op 7 semantics (clamp to limit, effect
  `messages.output_tokens_lowered`).
- `tools` -> Anthropic `{name,description?,input_schema}` (Chat schema verbatim; Chat `strict:true` -> 400
  `unsupported_tool_strict`; `strict:false`/absent -> omitted; no `lossy` for false because it matches the default);
  `tool_choice` -> `auto`->`{type:"auto"}`, `none`->`{type:"none"}`, `required`->`{type:"any"}`, named->
  `{type:"tool",name}`; `parallel_tool_calls:false` -> `tool_choice` `{type:"auto",disable_parallel_tool_use:true}`
  when `tool_choice` is absent, else adds `disable_parallel_tool_use:true` to the mapped choice; `true` -> omit.
- `stop` -> `stop_sequences`; `temperature`/`top_p` -> same; `stream` -> same; `reasoning_effort` ->
  `output_config.effort` (Chat `low`/`medium`/`high` map as-is; `xhigh`/`max` pass through; `minimal`/`none` -> 400
  `unsupported_reasoning_effort`); `thinking_budget` -> `thinking:{type:"enabled",
  budget_tokens:n}` (when > 0); `response_format.json_schema` -> `output_config.format:{type:"json_schema",schema}`
  with `name` dropped (same as native Messages reduction, `reduceOutputFormatForNativeMessages`), `description`/`strict`
  present -> 400 `unsupported_structured_output` (Messages cannot carry the strictness/description promise; route to
  Responses instead); `json_object` -> 400 `unsupported_structured_output`; `text` format -> none; `user` ->
  `metadata:{user_id}`; `stream_options` -> Lossy `lossy_field_ignored:stream_options`; `n`, penalties, `logit_bias`,
  `logprobs`, `top_logprobs`, `seed` -> 400 (`unsupported_n`, `unsupported_sampling`, `unsupported_logprobs`,
  `unsupported_seed`) same as Chat -> Responses; unknown fields -> counted `lossy_field_ignored:<path>`.
- Headers: `InitiatorResolution.BuildMessagesHeaders` exactly as native Messages (`X-Initiator: agent` always, no
  `anthropic-version`, no `anthropic-beta` from a Chat client, shared context headers, static profile headers).
- Response decoding (`CopilotMessagesResponseDecoder`): `id`, `model`, content blocks (`text` -> TextPart,
  `tool_use` -> ToolCallPart with `ArgumentsJson`, `thinking`/`redacted_thinking` -> ReasoningPart with the 0009
  carrier codec when a signature is present, image/tool_result blocks -> pinned flatten rules), stop reasons
  (`end_turn`->EndTurn, `max_tokens`->MaxTokens, `stop_sequence`->StopSequence, `tool_use`->ToolUse,
  `pause_turn`/`refusal`->PauseTurn/Refusal, `model_context_window_exceeded`->Incomplete,
  unknown->Unmapped), usage (`input_tokens`, `output_tokens`, `cache_read_input_tokens`, `cache_creation_input_tokens`);
  `CopilotMessagesSseDecoder`: `message_start` -> ResponseStarted + usage, `content_block_start` (text/tool_use/thinking
  -> PartStarted; tool name/id), `content_block_delta` (`text_delta`->TextDelta, `input_json_delta`->ToolArgumentsDelta,
  `thinking_delta`->ReasoningDelta, `signature_delta`->SignatureDelta), `content_block_stop`->PartCompleted,
  `message_delta` (stop_reason/usage) -> UsageUpdated + ResponseCompleted data, `message_stop` -> ResponseCompleted,
  `ping`->KeepAlive, `error` -> `StreamFailed(ProxyErrorKind.TranslationFailure, 502, message, Code:error.type)`
  (the client encoder writes its protocol error event: Responses `error` + `response.failed`; Chat the OpenAI
  error data frame with no `[DONE]`); client abort no frame. For the Responses client, `MaxTokens` and `Incomplete`
  both map to `incomplete_details:{reason:"max_output_tokens"}` and `ContentFilter` to
  `{reason:"content_filter"}` (scope F).
- Request cases (20): `minimal-text`, `system-developer-to-system`, `tool-calling-tools`, `tool-choice-mapping`,
  `parallel-tool-calls-false`, `tool-result-history`, `image-data-url`, `image-remote-url-400`,
  `max-completion-tokens-to-max-tokens`, `max-completion-tokens-absent-catalog-default`, `response-format-json-schema`,
  `response-format-json-object-400`, `response-format-description-strict-400`, `reasoning-effort`,
  `thinking-budget`, `user-to-metadata-user-id`, `stop-to-stop-sequences`, `unsupported-n-400`,
  `legacy-max-tokens-upgraded`, `unknown-field-lossy`. Response cases (5): `non-stream-text`, `non-stream-thinking`,
  `non-stream-tool-use`, `stop-reasons`, `usage-mapping`. Stream cases (5): `stream-text`, `stream-thinking`,
  `stream-tool-use`, `stream-usage-and-stop`, `stream-error-event`. Total 30.

### F. Responses client -> Messages cell and the Messages wire translated tier

`ResponsesToMessages` (26 cases: 16 request, 5 response, 5 stream). Request: `OpenAiResponsesRequestDecoder` (the same
decoder as the bridge, without the Chat capability checks that are Chat-specific; the decoder applies the shared
payload-intent checks below) -> `OpenAiResponsesAdapter` maps `ConversationTranslationException` to the
`UpstreamWire.CopilotMessages` texts -> `CopilotMessagesRequestEncoder` (scope E rules for `max_tokens`, tools,
tool_choice, system, blocks, `response_format`, reasoning, headers):
- shared Responses payload-intent rejections on this cell use the same codes/messages as R1 for `unknown payload key`
  (`unsupported_responses_field`), `background` (`unsupported_background`), `conversation`/`previous_response_id`
  (`unsupported_responses_state`), `max_tool_calls`, `safety_identifier`, `prompt_cache_options`,
  `prompt_cache_retention`, `truncation:auto`, non-empty `context_management`, `service_tier`, `compaction`,
  `item_reference`, hosted input items (`unsupported_hosted_tool`), input files (`unsupported_input_file`), encrypted
  reasoning (`unsupported_encrypted_reasoning`), server-side prompt (`prompt` validator-first), `top_k`
  (validator-first); `store !== false` is the same `invalid_request_error` with `param:"store"` and
  `code:"unsupported_responses_state"` with message `store defaults to true and requires the local Responses
  emulator; set store=false for stateless Messages translation.`
- mapped 1:1 through the IR: `instructions` -> top-level `system`; `input` message/tool items -> Messages messages;
  images: a Responses `input_image` carries `image_url` (data or HTTP(S) URL) or `file_id`; `file_id` is 400
  `unsupported_input_file`; a data URL becomes a base64 image block; an HTTP(S) URL is 400 `unsupported_input_image`
  on this cell because the Messages wire images are base64 (0006); `tools` function -> Messages tools
  with alias mapping for names/namespaces (same alias registry as bridge; custom `{input}` tools map to function
  tools with the string input schema; `unsupported_hosted_tool` for hosted tools); `tool_choice` mapping as E;
  `parallel_tool_calls` -> `disable_parallel_tool_use` as E; `max_output_tokens` -> `max_tokens` (present value else
  catalog limit, clamp; same as E); `temperature`/`top_p` as E; `reasoning.effort` clamp+validate as the bridge
  (`unsupported_reasoning_effort` if unadvertised) -> `output_config.effort`; `text.format` `json_schema` ->
  `output_config.format` with name dropped (description/strict -> 400 `unsupported_structured_output`), `json_object`
  -> 400 `unsupported_structured_output`; `user` -> `metadata.user_id`; `metadata` echoed only; `stream` ->
  `stream`; `include`/`text.verbosity`/reasoning summary/client_metadata/prompt_cache_key lossy rows as R1.
- Response: `CopilotMessagesResponseDecoder`/`CopilotMessagesSseDecoder` -> IR -> `OpenAiResponsesResponseEncoder`/
  `StreamEncoder` (the bridge output contract, no Chat-only strict checks: `finish` status from stop reason:
  EndTurn/StopSequence/ToolUse/PauseTurn -> completed; MaxTokens -> incomplete `max_output_tokens`; ContentFilter ->
  incomplete `content_filter`; Failed/Unmapped -> failed/502; usage mapped per `CrossWireUsage`; envelope echo from
  `ConversationResponsesEcho`; generated `resp_`/`msg_`/`fc_` ids and sequence numbers; `error` + `response.failed`
  on failure; tool_choice/parallel violations validated against the decoded request's choices like scope D).
- Cases: request (16) `minimal-text`, `instructions-system`, `tool-calling-tools`, `tool-choice-mapping`,
  `tool-result-history`, `image-data-url`, `max-output-tokens-to-max-tokens`, `max-output-tokens-absent-default`,
  `response-format-json-schema`, `response-format-json-object-400`, `reasoning-effort`, `store-not-false-400`,
  `prompt-cache-retention-400`, `hosted-item-400`, `unknown-field-400`, `tool-namespace-alias`; response (5)
  `non-stream-text`, `non-stream-tool-call`, `non-stream-thinking`, `stop-reasons`, `usage-mapping`; stream (5)
  `stream-text`, `stream-thinking`, `stream-tool-use`, `stream-usage-stop`, `stream-error`. Total 26.

**Messages wire translated tier.** `CopilotMessagesAdapter` gains `Encode(ConversationRequest, ModelProfile)` and the
two response decoders; `CopilotMessagesWire` gains the three codec types. The translated Messages request is clean
Anthropic Messages JSON produced by the encoder; native `CopilotMessagesPatchPlan` ops do not run on it except the
`max_tokens` ceiling clamp (scope E/F), and no client-facing native sanitizer is reused to mutate it. Headers use
`BuildMessagesHeaders` (`X-Initiator: agent` always). The Messages wire response/SSE decoders are shared by the Chat and
Responses clients in the two new-delta cells.

**CrossWireUsage** (8 cases; non-stream and stream for each translated direction):
The four translated directions, each as upstream usage -> client usage:
- Chat -> Responses (Responses wire -> Chat client): `prompt_tokens = input_tokens` (omitted when absent),
  `completion_tokens = output_tokens` (omitted when absent), `total_tokens = total_tokens ?? input_tokens + output_tokens`,
  `prompt_tokens_details.cached_tokens = input_tokens_details.cached_tokens` when reported,
  `completion_tokens_details.reasoning_tokens = output_tokens_details.reasoning_tokens` when reported. A Responses
  stream that carries usage only in `response.completed` holds it until the final Chat chunk / `[DONE]`
  (canonical-ir section 6).
- Chat -> Messages (Messages wire -> Chat client): `prompt_tokens = input_tokens + cache_read_input_tokens +
  cache_creation_input_tokens` (missing components count as 0), `prompt_tokens_details.cached_tokens =
  cache_read_input_tokens` when reported, `completion_tokens = output_tokens` (omitted when absent),
  `total_tokens = prompt_tokens + completion_tokens`. The Messages wire has no reasoning-token field, so no
  `completion_tokens_details.reasoning_tokens`; an absent Messages usage yields `usage` absent.
- Responses -> Chat (Chat wire -> Responses client, the bridge `parseUpstreamUsage` rule, scope D `usage-full`):
  `input_tokens = prompt_tokens`, `output_tokens = completion_tokens` when present, `total_tokens = total_tokens`,
  `input_tokens_details.cached_tokens = prompt_tokens_details.cached_tokens` when reported,
  `output_tokens_details.reasoning_tokens = completion_tokens_details.reasoning_tokens` when reported; when
  `prompt_tokens` or `total_tokens` is absent/null the Responses `usage` is `null`.
- Responses -> Messages (Messages wire -> Responses client): `input_tokens = input_tokens + cache_read_input_tokens +
  cache_creation_input_tokens` (missing components count as 0), `input_tokens_details.cached_tokens =
  cache_read_input_tokens` when reported (Responses has no cache-creation detail), `output_tokens = output_tokens`,
  `total_tokens = input_tokens + output_tokens`; no `output_tokens_details.reasoning_tokens` (Messages has none).
Cases: `chat-to-responses-nonstream`, `chat-to-responses-stream`, `chat-to-messages-nonstream`,
`chat-to-messages-stream`, `responses-to-chat-nonstream`, `responses-to-chat-stream`, `responses-to-messages-nonstream`,
`responses-to-messages-stream`. Threshold 8.

**Structured output / tool schema differences (pinned).**
- Native passthrough Responses keeps the scoped 13-annotation strip (0008 op 3); the bridge Responses -> Chat keeps
  the caller's schema verbatim (`responses-to-chat-tools.ts:135`) because the request never enters the native plan;
  Chat -> Responses traverses the Responses wire encoder, which runs the scoped strip (0009's
  `NormalizeParameters`).
- Native Messages drops `output_config.format.name` and rejects/reroutes `description`/`strict` via selection;
  Chat/Responses -> Messages drops `name` and rejects `description`/`strict` with `unsupported_structured_output`
  (400 before dispatch), never silently drops them.
- The bridge's `strict` handling: Chat tool `function.strict` is written when the Responses request sent `strict`
  (`true`/`false`), omitted when absent (with `lossy_function_tool_strict_omitted`); `strict:true` requires model
  `structured_outputs`. `text.format.description`/`strict` are carried in `response_format.json_schema`.

### G. Design-doc and harness-adjacent edits

- **canonical-ir.md**: section 1 combinations count (default: Chat -> {chat, messages, responses}, Messages -> the same
  after 0009, Responses -> {responses, messages}; Responses -> Chat only with `responsesChatCompletionsFallback`;
  8 of 9 default-served with one opt-in cell); section 2 adapter table/count sentence (3 + 3 entry points unchanged;
  name the new decoders/encoders per slice); section 3 IR additions of scope B; section 4 selection rules (steps
  2/10/11 above, the two config keys, the bridge intent/legacy rule and the `store` rule); section 5 `CopilotChatWire`
  bridge encoder additions, `CopilotMessagesWire` translated tier, `CopilotResponsesWire` reuse for Chat -> Responses,
  `Responses -> Messages` cell; section 6 stream pipeline (Chat/Responses client stream encoders, Messages SSE decoder,
  strict Chat decode mode, `error` + `response.failed` failure rule); section 7 fixture roots and the bridge row rule
  (R1/R2/R3 tables parsed, one fixture per row).
- **parity-matrix.md**: rows 89-90 (bridge row: `responsesChatCompletionsFallback` default false, `store=false` unless
  emulator, request/response/stream mapping and limits; D6 row: three cells + `crossWireReach` on by default);
  status table (model without `/responses` row: default 400, Chat bridge when flag on, Messages when `CrossWireReach`
  on and `/v1/messages` advertised; `messages-responses-pending` is already deleted by 0009); delta table: extend
  `cross-wire-reach` with the `crossWireReach` key and the three cells, extend `chat-token-field` to include the
  Responses -> Chat mapping (`max_tokens` -> `max_completion_tokens`), keep `overload-fallback-cross-wire-pending`
  (0011 removes), add a Config table row for `crossWireReach` (ghcp-only, default true); deleted shims table unchanged
  (its `applyChatCompletionsTokenParam` row already names the bridge).
- **slice-map.md** and `.harness/slice-dependencies.txt`: new edges the compiler needs from the named codecs
  (`OpenAiResponsesProtocol -> ModelResolution` for the decoder's `ModelProfile` input, `OpenAiChatProtocol ->
  ModelResolution` for the Chat decoder's catalog default, `OpenAiResponsesProtocol -> WireSelection` and
  `OpenAiChatProtocol -> WireSelection` when the adapter error mapping reads `SemanticFieldList`); no new slice,
  no new adapter count, `GenerativePipeline` row records the four new translated cells.
- **design.md**: the 0010 goal-table cell is **not** edited by the activation commit (it stays `Provisional` so the
  lifecycle check sees a non-`Done` cell); the implementation PR sets `Status:` to `Done` first and the cell to
  `Done` at merge, together with the evidence entries.

### H. Pins moved and harness-restraint boundaries

- **0008 `messages-only` fixture stays byte-identical.** `CopilotResponsesWireRequestTests.RequestFixtureMatchesOracle`
  calls `WireSelector.Select(ClientProtocol.OpenAiResponses, ...)` (`:53-63`); 0010 passes
  `new WireSelectionOptions(ResponsesChatCompletionsFallback: false, CrossWireReach: false)` for that fixture suite so
  the oracle's 400 (`CrossWireReach=false`, pre-0010 behavior) is still the truthful expected outcome. No 0008 fixture,
  manifest or evidence file is edited.
- **0008 Host pin.** `ResponsesParityTests.UnknownAndEndpointUnsupportedModelsReturn400` (`:590-626`) currently
  loops `claude-sonnet-5` (chat-only) and `claude-sonnet-4.5` (messages-only) expecting 400. Under 0010's default the
  messages-only model is served on `/v1/messages`; the test keeps the chat-only model's 400 and is replaced for
  `claude-sonnet-4.5` by the new `CrossWireParity` route case (the test name stays for the unknown-model and
  chat-only assertions). This is a test pin, not a fixture/evidence edit.
- **0007a union fixture.** `Fixtures/AnthropicToChat/ir-union-members.json` and
  `AnthropicToChatStreamUnionTests` gain `RefusalDelta`/`PhaseChanged`/`RefusalPart`/`CustomTool` (regenerated with
  `source-literal-guard --write-unions`); `AnthropicToMessages` 0007a bytes stay identical (new members are never
  produced by the Chat wire decoder in 0007a flows). No 0007a evidence, threshold or self-test constant is edited.
- **0009 evidence untouched.** 0010 adds no mutation row against a `docs/evidence/` file and does not edit 0009's
  probes, fixture manifest, thresholds or self-test constants. The 0009 fixtures stay byte-identical unless a 0009
  fixture itself exercises the new optional IR members (none does).
- **Harness data edits:** `NamingGuard.fs` `crossSliceFixtures` gains
  `tests/Ghcp.CodecTests/Fixtures/ResponsesChatBridge`; `DeltaIds.cs`/`FixtureJson.cs` gain the new delta id
  `cross-wire-reach` where a fixture carries it (`DeltaIds.All`, suite sets, `FixtureJson.AllowedTranslationDeltas`);
  `HostTestTimeoutPolicyTests.OtherChangedTests` gains `ResponsesChatBridgeParityTests` and `CrossWireParityTests`;
  `GhcpConfigResilienceTests.EveryTypedKeyRoundTripsIntoItsProperty` gains `crossWireReach`;
  `ci.yml` gains the 0010 `trx-counts --capture` step; `SmokeChat.fs`/smoke expected gains the 0010 smoke rows with
  their own `docs/evidence/0010-responses-chat-bridge/smoke-expected.json` (no 0007a/0009 smoke file edited).
  `SourceRules.fs`/`Plants.fs` are unchanged (adapter count already six after 0009). No new package.

### I. Fixtures, oracles, probes, smoke and mock

- **Fixture roots.** `tests/Ghcp.CodecTests/Fixtures/ResponsesChatBridge/` (request/response/stream/oracle fixtures
  and `selection.oracle.json`; first-level root added to `crossSliceFixtures` because it spans a protocol pair):
  `<case>.{in,oracle,out.chat|out.messages|out.responses,meta}.json` for requests, `.error.json` for 400 rows,
  `.effects.json` for lossy rows, `response/<case>.{upstream,oracle,client,meta}.json` and
  `stream/<case>.{upstream.sse,oracle.sse,client.sse,meta.json}` for returns, and `matrix-rows.oracle.json` for the
  parsed R1/R2/R3 rows. `Fixtures/CrossWire/` for the Chat -> Responses, Chat -> Messages, Responses -> Messages and
  usage cells, with the same shapes and `out.<wire>.json` naming so `deprecated-field-guard` scans them. Host fixtures
  live in `tests/Ghcp.HostTests/Fixtures/ResponsesChatBridge/` (request/upstream/oracle/expected pairs for the new
  Host route cases).
- **Oracle generation.** Probe `docs/evidence/0010-responses-chat-bridge/probes/generate-responses-bridge.ts` runs
  ghc-proxy at the pinned commit (`run.ghcProxy`, refusing to write unless `ghcProxyCommit`/`ghcProxyClean` match)
  through Bun 1.4.5 and drives the strategy (`createResponsesViaChatCompletionsStrategy` in `runStrategy`'s stream path,
  `execution-strategy.ts:68-95`; `translateResponsesToChat` with the route's `reasoningEffortResolver` and
  `supportedEfforts` from `strategy-registry.ts`, as 0009 does) so request, non-stream response and stream oracles
  reproduce the route. Generated ids (`resp_`, `msg_`, `fc_`, `ctc_`) and `created_at` are normalized in fixture
  generation and in the test comparator (deterministic placeholders; `TimeProvider`/`IResponsesIdSource` injected);
  the manifest records the normalization rule. If an oracle disagrees with a table row, the oracle wins and the row is
  corrected in the same PR. `parse-bridge-tables.ts` (mdast + GFM) reads this file's R1/R2/R3 tables, the 3 x 3 table
  and the threshold table and writes `matrix-rows.oracle.json`, `count-thresholds.oracle.json`,
  `mutation-plan.json` (with `parse-mutation-plan.ts`); `check-generators.ts` verifies the probe import closure
  (generators reach pinned `ghc-proxy/src/`, parsers declare mdast/GFM inputs, neither imports a harness or Kernel
  module). Probes live only under 0010's own probe root; 0010 C# tests own a private `EvidenceRoot` constant and never
  read 0007a/0009 provenance constants. `oracle-regen --check` must pass for 0010's generators (0007a's own recorded
  `regenerate.json` is not edited by 0010; if a global run requires 0007a's, stop and report per 0009 section H).
- **Smoke.** `SmokeChat.fs` gains two 0010 cases on every tier-1 RID the matrix runs: `responses-chat-bridge` (a
  Responses request for a chat-only mock model with `responsesChatCompletionsFallback=true` captured at
  `/chat/completions`, ordered Responses client events) and `cross-wire-chat-responses` (an OpenAI Chat request for a
  Responses-only mock model captured at `/responses` with the Chat client body). `docs/evidence/0010-responses-chat-bridge/smoke-expected.json`
  lists the two names; `smoke-expected.json` for 0007a/0009 is not edited. The mock's `/v1/messages` and
  `/chat/completions` endpoints select their scripted body by model (like `MockEndpointMap.Responses.cs:57-62`) so the
  bridge/messages cells are deterministic.
- **Mock.** No new endpoint; only model-keyed scenario selection for `/v1/messages` and `/chat/completions` when the
  model needs the bridge or the translated cell (existing S1/S3 fixtures stay the default).

### J. Evidence and harness tooling (0012 precedent)

- No harness migration: `CaseResults.fs`, `EvidenceClauses.fs`, `OracleRegen.fs`, `TrxCounters.fs` and
  `SourceLiteralGuard.fs` logic is untouched; no `--goal` parameter; no `evidence-clauses` receipt used or edited.
- 0010's own probe root and `EvidenceRoot` constant; probes as in section I; `count-thresholds.json` and
  `matrix-rows.oracle.json` generated from this file; `parse-mutation-plan.ts` generates `mutation-plan.json`.
- `ci.yml` gains one tier-1 step after the 0007d capture step (and wherever 0009's step lands after merge):
  `dotnet fsi build.fsx trx-counts --capture --trx artifacts/counts/0010 --thresholds docs/evidence/0010-responses-chat-bridge/count-thresholds.json`
  with `GHCP_CI_CODE_COMMIT` like its neighbours. The existing `filtered-counts-*` upload takes `artifacts/counts/`.
- Evidence: `docs/evidence/0010-responses-chat-bridge.md` + directory in the 0002e/0002c layout (mutations, probes,
  base-red artifacts, `count-thresholds.json`, `gate.json`, `selftest.json`, `smoke-expected.json`); `evidence-guard`
  passes; at merge the squash title is `feat: Goal 0010 Responses and Chat bridge, 3 x 3 cells (#N)`, `Done` becomes
  the first word of `Status:` and the design.md cell, and `0010-responses-chat-bridge` is appended to
  `.harness/evidence-frozen.txt`.

## Done when

**Shared clauses.** Every item below uses these clauses.

> **Counts (R-COUNTS).** Counts come from TRX, never from console text.
> - One `ci.yml` tier-1 step, after the 0012/0009 capture steps:
>   `dotnet fsi build.fsx trx-counts --capture --trx artifacts/counts/0010 --thresholds docs/evidence/0010-responses-chat-bridge/count-thresholds.json`.
>   `--capture` runs every threshold with `/*/*/<Class>*/*` and fails on a missing TRX, missing `Counters`, non-integer
>   attributes, `@failed > 0`, `ResultSummary/@outcome` not `Completed`, `@executed != @passed`, `@passed` below
>   threshold, a filter matching no test, or an executed class outside the filter (`TrxCounters.fs:386,403,500-560`).
>   The step exits 0 on every tier-1 RID the `ci.yml` matrix runs on the head: win-x64 and linux-x64 while the macOS
>   pause of PR #25 holds, and osx-arm64 if restored. Local iteration reads
>   `TestRun/ResultSummary/Counters/@passed`/`@total`/`@failed` from the TRX with `XDocument` (namespace
>   `http://microsoft.com/schemas/VisualStudio/TeamTest/2010`).
> - **Thresholds are contract literals.** `parse-bridge-tables.ts` parses the one table under "Filtered counts" whose
>   header is `Class | Project | Threshold | Composition`, fails unless exactly one matches and is non-empty, and writes
>   `probes/count-thresholds.oracle.json` as `[{class, project, threshold}]`. `ResponsesChatBridgeThresholdsTests`
>   (STJ, its own `EvidenceRoot`) asserts the committed `count-thresholds.json` equals that oracle entry for entry, so
>   lowering a threshold reds that test rather than being recorded as a mutation.
> - `parse-bridge-tables.ts` also writes `Fixtures/ResponsesChatBridge/matrix-rows.oracle.json` from R1, R2, R3 and
>   the 3 x 3 table. `ResponsesChatBridgeMatrixCoverageTests` asserts each table's row count (R1 52, R2 51, R3 40; the
>   3 x 3 table 9) and that every row has exactly one fixture whose `meta.matrixRow` names it, with no fixture naming
>   a row outside the oracle.
>
> **Self-test results (R-SELFTEST).** For each named case `N`, `dotnet fsi build.fsx self-test --filter N --json
> <path>` exits 0 and the JSON parses (STJ) to `{schema:1, cases:[…]}` with exactly one case named `N` and
> `passed = true`. A filter matching zero cases exits 1 and writes `cases: []` (proved by `cli.zero-match-filter`).
> Console text is never parsed; no `selftest-expected.json` is added for 0010.
>
> **Behavior must-fail.** Against the 0010 base commit (the 0009 merge commit; before PR #34 merges, the base is
> `main` `758f4a12` plus PR #34 for local red runs), as commands whose judgement is a TRX (`XDocument`) or a
> self-test/smoke JSON artifact (STJ), never a guard's findings-only console text and never a docs-only change:
> - Codec zero-match/base-red commands (`--results-directory artifacts/0010/base`, `--report-trx
>   --report-trx-filename base-<suite>.trx`): `/*/*/ThreeByThreeMatrix*/*` exits 8 on the base (no TRX, or
>   `Counters/@total = 0`), head exits 0 with `@total = 18`, `@failed = 0`; `/*/*/ResponsesToChatRequest*/*` base
>   exit 8 / head `@total = 143`; `/*/*/ResponsesToChatResponse*/*` base exit 8 / head `@total = 38`;
>   `/*/*/ResponsesToChatStream*/*` base exit 8 / head `@total = 36`; `/*/*/ChatToResponses*/*` base exit 8 / head
>   `@total = 46`; `/*/*/ChatToMessages*/*` base exit 8 / head `@total = 30`; `/*/*/ResponsesToMessages*/*` base
>   exit 8 / head `@total = 26`; `/*/*/CrossWireUsage*/*` base exit 8 / head `@total = 8`;
>   `/*/*/ResponsesChatBridgeProvenance*/*` base exit 8 / head `@passed = 3`.
> - **Behavior on the base (copied head tests).** Copy only
>   `tests/Ghcp.HostTests/ResponsesChatBridgeParityTests.cs`, `tests/Ghcp.HostTests/CrossWireParityTests.cs` and
>   `tests/Ghcp.HostTests/Fixtures/ResponsesChatBridge/` from the head onto the base tree (tests/fixtures only, no
>   product source, no new product types are referenced — both classes talk HTTP through the base `HostFixture`/mock);
>   `dotnet test tests/Ghcp.HostTests/Ghcp.HostTests.csproj -c Release -- --treenode-filter
>   "/*/*/ResponsesChatBridgeParityTests*/*" --report-trx --report-trx-filename base-bridge-parity.trx
>   --results-directory artifacts/0010/base` fails on the base with `Counters/@failed > 0` (bridge 200 cases see the
>   base 400/unsupported path); the same command on the head exits 0 with `@total = 10`, `@failed = 0`.
>   `CrossWireParityTests` likewise fails on the base (`@failed > 0`, the messages-only/chat-only cross-wire cases see
>   the old 400) and passes on the head with `@total = 12`, `@failed = 0`.
> - **JSON artifact red (smoke).** `dotnet fsi build.fsx smoke --no-publish --json artifacts/0010/smoke.json` (after
>   `publish` on each tree; the base command runs the base smoke script, the head command the head script): the base
>   JSON has no `responses-chat-bridge` or `cross-wire-chat-responses` entry (the judge requires both names with
>   `status = "pass"`, STJ); the head JSON has both at `pass` and no `fail` entry. The named case list comes from
>   `docs/evidence/0010-responses-chat-bridge/smoke-expected.json`; 0007a/0009 smoke files are not edited.
> - **Local TRX read.** The same commands on the head write TRX under `artifacts/0010/head/`; the evidence records the
>   parsed `Counters` rows, never console text. Environment for every local run: `NuGetAudit=false`, `CI` unset,
>   `DOTNET_CLI_TELEMETRY_OPTOUT=1`, `TESTINGPLATFORM_TELEMETRY_OPTOUT=1`.

1. **Gate and CI.**
   - `dotnet fsi build.fsx gate --json artifacts/0010/gate.json` exits 0 and every `checks[].status` is `PASS`
     (`Gate.fs:117-121,406`); `guards` includes `source-literal-guard`, `deprecated-field-guard`, `evidence-guard`,
     `loc-guard`, `naming-guard`, `slice-deps-guard`, `platform-guard`. Hand-written files stay <= 1,000 lines;
     `.harness/loc-ratchet.txt` gains no path and no ratcheted file grows past 800.
   - `artifacts/source-literal-guard.json` has `Rules[Id="adapter-count"].Matches = 0`, no `adapter-count` finding,
     `unbound` 0, `empty-scope` 0, generator diagnostics 0, and no new `test-timeout` finding (every new test carries
     `[Timeout(10_000)]`; `HostTestTimeoutPolicyTests.OtherChangedTests` includes the two new Host classes).
   - Zero IL2xxx/IL3xxx warnings on `publish` and `test --aot`; no new package, so
     `HarnessBaselineTests.AddedPackagesAreAllowedAndDocumented` short-circuits and no `allowed-packages.json` exists.
   - `deprecated-field-guard` passes over every new `.out.chat.json`/`.out.messages.json`/`.out.responses.json`
     bridge/cross-wire fixture and the smoke captures (`max_completion_tokens`, never `max_tokens`; no bridge fixture
     carries `generate_summary` on the upstream side; `prompt_cache_retention` is a pre-dispatch 400 so never upstream).
   - `evidence-guard` passes over `docs/evidence/0010-responses-chat-bridge.md` and its directory.
   - Every job `ci.yml` defines on the final head is `conclusion` `success`: `guards`, `tier1` win-x64 and linux-x64
     (`gate --group build`, `scan-host`, `publish`, `dependency-guard --binaries`, `gate --group tests --no-publish`,
     the 0007a/0012/0007c/0007d/0009/0010 capture steps, the two `self-test --filter` steps, `bench micro --job dry`,
     smoke), `egress-deny`; `tier2` runs with `continue-on-error: true` and is not a pass condition. osx-arm64 joins
     if that leg is back on main at merge. Read with `gh run view <id> --json jobs,conclusion`; egress violations 0.
2. **R-SELFTEST cases at `pass`** (literal list; each name exists in `self-test --list-expected`; no new self-test case
   and no renamed case):
   - `source-literal-guard.clean` — scans the whole `src/` tree with the new codecs; any compile/bind error or a
     banned literal fires (the 0009 plant's six adapters included);
   - `source-literal-guard.adapter-count` — the plant still expects six adapter pairs; removing either Responses
     adapter or adding a duplicate fires (0010 adds no adapter pair);
   - `adapter-count.second-adapter` — the duplicate at `CopilotChatWire` yields exactly one finding;
   - `trx-counts.provenance` and `trx-counts.incomplete` — the rules R-COUNTS consumes;
   - `cli.zero-match-filter` — zero-match exit 1 / test exit 8 rule R-SELFTEST consumes;
   - `deprecated-field-guard.fail-fixture` — a fixture carrying a listed field fires `DEPRECATED.listed-field`; the
     plant is the head fixture tree, proving the bridge fixture scan is live (no allowlist entry added).
3. **Filtered counts (R-COUNTS; every suite CodecTests unless marked)** — the table `parse-bridge-tables.ts` parses:

   | Class | Project | Threshold | Composition |
   |---|---|---|---|
   | `ThreeByThreeMatrix` | `Ghcp.CodecTests` | 18 | the nine cells of scope A, minimal and tool-calling each; `responses-chat-*` asserts the default rejection and the enabled bridge selection |
   | `BridgeSelectionConfig` | `Ghcp.CodecTests` | 6 | `defaults`, `cross-wire-off-chat-responses`, `cross-wire-off-chat-messages`, `cross-wire-off-responses-messages`, `fallback-on-responses-chat`, `fallback-on-precedence` |
   | `ResponsesToChatRequest` | `Ghcp.CodecTests` | 143 | R1 52 payload/scalar rows + R2 51 input/turn rows + R3 40 tool/choice rows, one case per row |
   | `ResponsesToChatResponse` | `Ghcp.CodecTests` | 38 | the 38 non-stream bridge rows listed in scope D |
   | `ResponsesToChatStream` | `Ghcp.CodecTests` | 36 | the 36 stream bridge rows listed in scope D |
   | `ChatToResponses` | `Ghcp.CodecTests` | 46 | 24 request + 12 response + 10 stream cases of scope E |
   | `ChatToMessages` | `Ghcp.CodecTests` | 30 | 20 request + 5 response + 5 stream cases of scope E |
   | `ResponsesToMessages` | `Ghcp.CodecTests` | 26 | 16 request + 5 response + 5 stream cases of scope F |
   | `CrossWireUsage` | `Ghcp.CodecTests` | 8 | non-stream and stream usage for each of the four translated directions |
   | `ResponsesChatBridgeProvenance` | `Ghcp.CodecTests` | 3 | fixture manifest; probes manifest; `matrix-rows.oracle.json`/`count-thresholds.oracle.json` claimed by the probe manifests with matching sha256 and `ghcProxyCommit = ee0b3d5…`, `ghcProxyClean = true` — committed files only |
   | `ResponsesChatBridgeThresholds` | `Ghcp.CodecTests` | 1 | committed thresholds equal the parsed contract |
   | `ResponsesChatBridgeMutationPlan` | `Ghcp.CodecTests` | 1 | every mutation row has an id and `caught` |
   | `ResponsesChatBridgeMatrixCoverage` | `Ghcp.CodecTests` | 3 | R1 52 rows, R2 51 rows, R3 40 rows each with a fixture-to-row bijection; the 3 x 3 table 9 rows in the first case |
   | `ResponsesChatBridgeParity` | `Ghcp.HostTests` | 10 | bridge minimal 200, tool-calling 200, stream events 200 + captured body, store absent 400 param store, store true 400 param store, flag-off 400, `input_tokens` stays 400, upstream error frame -> SSE `error`+`response.failed`, non-stream malformed JSON -> 502 `translation_error`, same-wire overload fallback for a translated Responses source |
   | `CrossWireParity` | `Ghcp.HostTests` | 12 | Chat->Responses minimal/tool/stream, Chat->Messages minimal/tool/stream, Responses->Messages minimal/tool/stream, `crossWireReach=false` Chat stays Chat passthrough, `crossWireReach=false` Responses 400, same-wire overload fallback for a translated Chat->Responses source |

   **AOT parity.** The CodecTests `@total` and `@passed` from the JIT TRX equal those from `test --aot` on every
   tier-1 RID the matrix runs. Codec new-suite total: 359; Host new-suite total: 22.

4. **Behavior checks behind the counts.**
   - Every R1/R2/R3 row produces its `out.chat.json` (canonical equality after the bridge/Chat encoder + generated
     ids normalized), its `error.json` (status, dialect, type, code, message, param), or its `effects.json` with the
     counted `lossy_*` effect; `NotApplicable` rows are proved by the 0008 validator fixture; the `store` rule is
     asserted before any upstream call (Host capture count 0 on 400).
   - Every `ResponsesToChatResponse`/`Stream` row produces the oracle's response object/event list element for element:
     envelope echo, generated id shapes (normalized), `sequence_number` monotonic, event names, `output_index`,
     content part indices, arguments/refusal/phase fields, terminal status and `incomplete_details`, usage details,
     `error` code/message/param, and exactly one `response.failed` per failure with no frames after it.
   - Bridge non-stream 502 uses `translation_error` with `code` (no `param`), streaming uses `error` then
     `response.failed`; a request 400 `translation_error` carries `code` and no `param`, except `store` which is
     `invalid_request_error` with `param:"store"` and `code:"unsupported_responses_state"`.
   - `ChatToResponses`/`ChatToMessages`/`ResponsesToMessages` request fixtures match the translated upstream body
     (canonical) and headers; response and stream fixtures match the client event lists (Chat SSE with `[DONE]` and
     Chat response allowlist; Responses event contract as in scope D/F); the Messages-wire tests pin the native
     `messages-*.json` / `.sse` shapes and the clamp effect.
   - `ResponsesChatBridgeParityTests` asserts upstream path `/chat/completions`, captured body equals
     `upstream.chat.json`, `X-Initiator`/interaction headers follow the Chat encoder, the `store` 400 leaves capture
     empty, and the fallback target stays on the same wire. `CrossWireParityTests` asserts each served path label,
     each switch-off outcome, and the same-wire fallback pin.
   - `ResponsesChatBridgeProvenanceTests` walks the 0010 fixture roots and claims every file by exactly one manifest
     entry with a matching sha256; probe manifests list inputs/outputs and `check-generators.ts` shows the declared
     import closure.
5. **Test quality (binding).** One mutation id per row below, each `caught`; `not run` <= 10% (at most 1 of 14 rows).

   | Area | Proof tests (inputs) | Mutation each must catch |
   |---|---|---|
   | 3 x 3 cell served (Chat -> Responses) | `ThreeByThreeMatrix` `chat-responses-*` | `m001`: remove the Chat-client `/responses` branch in `WireSelector.Select` (the cell falls to Chat passthrough) |
   | 3 x 3 cell served (Chat -> Messages) | `ThreeByThreeMatrix` `chat-messages-*` | `m002`: remove the Chat-client `/v1/messages` branch in `WireSelector.Select` |
   | 3 x 3 cell served (Responses -> Messages) | `ThreeByThreeMatrix` `responses-messages-*` | `m003`: remove the Responses-client `/v1/messages` branch / ignore `CrossWireReach` |
   | `store=false` rule | `ResponsesToChatRequest` `store-not-false`; Host `bridge-store-absent-400` | `m004`: delete the `store !== false` check in the bridge branch |
   | Streaming bridge events | `ResponsesToChatStream` `first-chunk-created-in-progress`, `sequence-number-monotonic` | `m005`: stop incrementing `sequence_number` (or omit `response.in_progress`) in `OpenAiResponsesStreamEncoder` |
   | Request mapping row (phase) | `ResponsesToChatRequest` `message-phase-assistant` | `m006`: drop `ConversationTurn.Phase` when writing the Chat message |
   | Request mapping row (custom tool wrapper) | `ResponsesToChatRequest` `custom-tool-call` | `m007`: write `arguments` as the raw input string instead of `{"input":...}` |
   | `max_output_tokens` -> `max_completion_tokens` | `ResponsesToChatRequest` `max-output-tokens-value` (non-GPT-5 model fixture) | `m008`: write `max_tokens` instead of `max_completion_tokens` in the bridge Chat encoder |
   | `max_output_tokens` absent default | `ResponsesToChatRequest` `max-output-tokens-absent` | `m009`: omit the catalog default when the key is absent |
   | Config switch default | `BridgeSelectionConfig` `defaults`; `ThreeByThreeMatrix` | `m010`: default `crossWireReach` to `false` in the resolver/options |
   | Selector cell precedence | `BridgeSelectionConfig` `fallback-on-precedence` | `m011`: check the Messages branch before the Responses Chat-bridge branch |
   | Bridge response reverse map | `ResponsesToChatResponse` `tool-call-custom` | `m012`: emit a function_call item for a custom tool lane |
   | Messages wire request mapping | `ChatToMessages` `tool-calling-tools` | `m013`: omit `max_tokens` (or write `max_completion_tokens`) in `CopilotMessagesRequestEncoder` |
   | Usage mapping | `CrossWireUsage` `chat-to-responses-nonstream`, `responses-to-messages-nonstream` | `m014`: stop mapping `cached_tokens` into the target usage details |

   **How the table is judged.** `probes/parse-mutation-plan.ts` parses this table and the evidence mutation table with
   mdast + GFM and writes `probes/mutation-plan.json` as `[{area, entry, id, result}]`;
   `ResponsesChatBridgeMutationPlanTests` (STJ, `EvidenceRoot`) asserts every entry has an id and every `result` is
   `caught` (a `not run` needs a stated reason and fails above 10%). There are **14 mutation ids across 14 rows**;
   every mutated path is under `src/` or `.harness/` — never `docs/evidence/`.
6. **Evidence (0002c/0002e layout).** `docs/evidence/0010-responses-chat-bridge.md` plus its directory;
   `evidence-guard` passes.
   - Mutations, one per id: `<id>.json` (`{schema:2, commit, command, mutation:{path,line,old,new}, restored:{path,line}}`)
     and `<id>.{red,green}.{trx,json}` logs, recorded only on committed SHAs that are ancestors of `HEAD`, one mutation
     per run, the mutated line restored before the green run; mutate the copy production executes. The `Mutation` cell
     carries the exact `<path>:<line>` span; the `Test` cell is the TRX class and display name or `harness:<case>`.
   - Judging artifacts: `gate.json`, `selftest.json`, `count-thresholds.json`, the `filtered-counts-*` contents under
     `artifacts/counts/0010/<project>/<rid>/`, `artifacts/smoke.json` with the two 0010 smoke rows, `mutations/`, and
     `probes/` with its manifests and extracted JSON. The base-red commands and the copied-head Host TRX live under
     `artifacts/0010/base/` (evidence cites the parsed counters).
   - Design edits of this PR are committed before the evidence-only commits; no pass condition is satisfied by a
     docs-only commit.
   - **Merge.** Squash title `feat: Goal 0010 Responses and Chat bridge, 3 x 3 cells (#N)`; `Done` first word of
     `Status:` and the `docs/design.md` cell; `0010-responses-chat-bridge` appended to `.harness/evidence-frozen.txt`.
7. **Constraints that must hold.** No behavior change on native Chat/Messages/Responses passthrough tiers: every
   0005/0006/0007a/0008/0009/0012 suite and existing smoke case stays green except the pins of section H. 0007a Chat
   bytes, 0009 Messages <-> Responses bytes, the Chat stream error text, and every 0009 fixture stay byte-identical.
   No second Copilot-Responses shaping path (Chat -> Responses reuses 0009's `Encode` + `BuildTranslated`; Messages
   wire translated requests do not run native Messages sanitizers except the ceiling clamp). No new slice, guard,
   package or adapter pair.
8. **Failure control.**
   - Stop and report before code if the pinned checkout cannot be clean at `ee0b3d56`; if bun 1.4.5 cannot run the
     probes and `oracle-regen --check` on this host; if PR #34's named 0009 surface is not on `main` after merge; if a
     reference row cannot be reproduced from the oracle without changing 0009's product surface beyond the additions
     named in sections A-F/H; or if any mapping table row needs a codec or IR member not listed in scope B-E.
   - Where the oracle disagrees with a R1-R3/response/stream row, the oracle wins and the row text is corrected in the
     same PR; never loosen an assertion to fit. The alias sort uses `localeCompare` in the reference; fixtures use
     ASCII names where JS collation and ordinal UTF-16 order agree, and any oracle that disagrees wins.
   - macOS leg: pass conditions name the tier-1 RIDs the matrix runs; restoring osx-arm64 is 0024's concern, not a
     failure of this goal.
   - Rows are never thinned to fit the window. If the goal overruns, stop and report what is done and what is left.
9. **Size.** 12.0 h for one agent run; components sum exactly:

   | Work | Hours |
   |---|---|
   | A: selection ladder, `WireSelectionOptions`, `crossWireReach`/`responsesChatCompletionsFallback` config and options plumbing, runner translated dispatcher, `GenerationOutput`, overload eligibility same-wire, selection fixtures | 1.5 |
   | B: IR additions (refusal, phase, custom tool, namespace, arguments text, parallel_tool_calls, Responses echo), `ProxyErrorBody` code rule, 0007a union manifest pin, Chat encoder/decoder extensions | 1.25 |
   | C: Responses -> Chat request cell (Responses IR decoder, bridge intent/capability checks, R1/R2/R3, aliases, tools, turns, response_format, effort, CAPI-equivalent Chat body/headers) | 2.5 |
   | D: Responses -> Chat response/stream cell (strict Chat decode mode, Responses response/stream encoder, event contract, validation, limits, usage, errors) | 2.0 |
   | E: Chat client cells (Chat IR decoder, Chat response/stream encoders, Chat->Responses + Chat->Messages mappings and tests) | 1.5 |
   | F: Messages wire translated tier + Responses->Messages cell (Messages IR encoder, response/SSE decoders, mappings, CrossWireUsage) | 1.25 |
   | G: fixtures, oracle probes (bridge + selection + cross-wire), manifests, smoke/mock cases, R-COUNTS/provenance/threshold/mutation-plan/matrix-coverage tests | 1.25 |
   | H: mutations (14 ids with logs), design edits, CI step, green gate/AOT/smoke, evidence assembly | 0.75 |
   | **Total** | **12.0** |

   Single PR; no split waiver requested. If implementation finds a missing component outside A-H, stop and report rather
   than add scope silently.

## Out of scope

- **0015 emulator state.** `store:true`, `conversation`, `previous_response_id`, `item_reference` resolution and
  resource-route persistence stay 0015; 0010 rejects them with the pinned codes/messages. `POST /responses/input_tokens`,
  retrieve, `input_items` and delete keep their current behavior (no bridge, no translation).
- **0011 routing policies and cross-wire overload fallback.** `modelRewrites`, `modelReasoningEfforts`,
  `acceptToolReference`, configurable Responses policies (`responsesApiAutoCompactInput`,
  `responsesApiAutoContextManagement`, `responsesApiParameterFilters`, `...ReplaceDefault`, `responsesApiContextManagementModels`),
  D5 scope unification for Chat/Responses and cross-wire overload fallback. `overload-fallback-cross-wire-pending`
  stays until 0011.
- **0007b real-request corpus** if not merged; no `corpus-guard` work.
- **Benchmark work (0022/0023/0024).** No `bench macro`/`compare`/`report`, no new scenario/threshold; the 0009 S6
  row is untouched.
- **0002f/0002g** guard waivers, parser migrations, analyzer-host work, `--goal` parameter and `evidence-clauses`.
- Any change to the native Chat/Messages/Responses passthrough shaping except the pins of section H; any change to
  `SseFieldRule`, the native Responses patch list, error dialects (except the `ProxyErrorBody` code rule in scope B),
  or client-facing SSE encoders outside Chat/Responses/Messages decoders named here.
- Hosted tool execution, remote compaction, WebSocket/Responses cancel/compact endpoints, synthetic encrypted
  reasoning state, and the deleted `applyChatCompletionsTokenParam` model list (decision 16).

## Design-doc edits this goal makes (same PR)

- **canonical-ir.md:** sections 1, 2, 3, 4, 5, 6 and 7 as listed in scope G (bridge cell/adapters, IR additions,
  selector rules, Chat/Messages/Responses wire paragraphs, stream pipeline, fixture row rule).
- **parity-matrix.md:** rows 89-90, the status table's model-without-`/responses` row, delta `cross-wire-reach`
  (with `crossWireReach`) and `chat-token-field` (bridge mention), the Config table row for `crossWireReach`; no
  change to `overload-fallback-cross-wire-pending` or the deleted shims table; `messages-responses-pending` remains
  removed by 0009.
- **slice-map.md + `.harness/slice-dependencies.txt`:** new edges named in scope G; no new slice or adapter count.
- **design.md:** goal-table cell only at merge (`Done` first word), not in the activation commit.

## Change log

- **r1 (2026-12-25, contract lane).** First activation of the Provisional stub. Decisions taken where the stub, the
  design docs or the reference were ambiguous:
  1. **Three new-delta cells, one switch.** Chat -> Responses-only, Chat -> Messages-only and Responses -> Messages-only
     are served by default under ghcp-only `crossWireReach` (default true; `false` restores pre-0010 behavior: Chat
     stays Chat passthrough, Responses returns the 0008 400). `responsesChatCompletionsFallback` remains ghc-proxy's
     opt-in default false; when true it precedes the Messages cell for a chat+messages model.
  2. **Bridge is create only; `store` rule is the handler's.** `input_tokens` and resource routes do not use the bridge;
     the handler's `store !== false` 400 (`param:"store"`, `invalid_request_error`) wins over the translator's
     `translation_error` store check.
  3. **`prompt_cache_retention` stays a 400 on translated Responses cells.** It is not silently dropped there; native
     Responses op 0 still drops+counts. `deprecated-field-guard` passes because no upstream fixture carries it.
  4. **`max_output_tokens` absent vs null differ.** Absent -> catalog limit on the bridge; null -> omitted (the
     reference bridge has no later op-8 default). `max_completion_tokens` is always sent (deleted shim).
  5. **Response-side failure shape.** Non-stream bridge decode failures are 502 `translation_error` with `code` (the
     reference `fromTranslationFailure` shape); `ProxyErrorBody.TypeFor` gives `translation_error` at 5xx only when
     `Code` is set, keeping existing 0006/0007a 502 `error` bytes.
  6. **IR carries what the bridge needs.** Refusal parts/deltas, phase on turns/response and `PhaseChanged`, custom
     tool declarations, tool/call namespaces, exact `ArgumentsText`, top-level `ParallelToolCalls`, and
     `ConversationResponsesEcho` for the reference response envelope. The 0007a union manifest and stream-union test
     gain rows; no 0007a/0009 evidence or constant is edited.
  7. **Cross-wire mappings (no ghc-proxy reference).** Chat -> Responses reuses 0009's Responses encoder and native
     schema normalization; Chat/Responses -> Messages use the Messages wire's base64-only image rule, catalog
     max_tokens default + ceiling clamp, `name` drop and `description`/`strict` 400; unsupported Chat/Responses
     sampling fields are explicit pre-dispatch 400 codes. Usage maps between the three accounting models as pinned in
     `CrossWireUsage`.
  8. **0008 pins.** The 0008 `messages-only` fixture stays byte-identical by running its selection with
     `CrossWireReach=false`; the Host 0008 test keeps the chat-only 400 and the messages-only behavior moves to
     `CrossWireParity`.
  9. **Harness restraint.** Own `artifacts/counts/0010`, own probe root, no `evidence-clauses`, no edits to
     0007a/0007c/0007d/0009 evidence/threshold/self-test constants; the only harness data edits are named in section H.
