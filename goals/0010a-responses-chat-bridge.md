# 0010a - Responses client to Copilot Chat: the Responses -> Chat create bridge

Status: Ready (2026-12-26, contract lane r2; split from 0010 at `72de82de` after review r1).

**Prerequisites, stated as they are today.**

- **0009 implemented and merged is the only unmerged prerequisite.** On `main`, `758f4a12` ("feat: Goal 0007d count
  tokens, tokenizer and Chat SSE field rule (#33)") is the head; merged: 0007a (`2846d556`), 0008 (`a82f62aa`), 0006
  (`a2763737`), 0007c (`372b0dcf`), 0007d (`758f4a12`), 0012 (`28eb2963`), 0019 (`d0b72985`), 0019a (`5fcb0c06`) and
  0002e (`0065cfdc`). The 0009 contract is merged (`e8325b81`); its implementation is **PR #34, head `14e274ff`
  (`feat/0009-messages-responses-impl`), NOT merged** at authoring time (2026-12-26). **PR #34 must merge; the 0010a
  base is that merge commit on `main`**, and the implementation PR branches from it. Its 40-hex SHA is recorded in the
  0010a evidence at activation (it is not known while PR #34 is unmerged). 0007b (PR #28) is not merged and is not a
  prerequisite. No stacking.
- **0009 surface 0010a consumes** (all on PR #34 head `14e274ff`, named so the implementation verifies them after
  merge): `OpenAiResponsesAdapter` (the 0009 entry point; 0010a adds `Decode` and the response/stream encoding entry
  points on the same class), `CopilotResponsesPatchPlan.ClampEffort` (`internal static`), `OpenAiResponsesRequestFacts`
  / scanner / validator (0008, extended with nothing), `CopilotChatPatchPlan` (0005), `CopilotChatRequestEncoder`,
  `CopilotChatResponseDecoder`, `CopilotChatSseDecoder`, `GenerativePipelineRunner`'s translated Messages branch and
  `GenerationOutput.TranslatedMessages` / `TranslatedMessagesResponses` as they land from 0009, and the `crossSliceFixtures`
  list as 0009 leaves it. 0010a adds **no** new `IInboundConversationAdapter` / `IOutboundConversationWire`
  implementation: the count stays 3 + 3 (`adapter-count` expects six after 0009).
- **Harness-restraint pattern.** 0010a owns `artifacts/counts/0010a` and its own probe root
  `docs/evidence/0010a-responses-chat-bridge/probes/`. It adds no `evidence-clauses` receipt, no `--goal` parameter, no
  new guard, no new package, and edits no 0007a/0007c/0007d/0009 evidence file, threshold file, filter constant or
  self-test name. Section H names the deliberate pins it does move (the 0007a IR union fixture and stream-union test,
  the naming-guard fixture roots, the Chat mock scenario selection) and how each stays inside those boundaries.
- **Base.** `main` after PR #34 merges. Local gate requires `NuGetAudit=false` in the environment on this host and
  `CI` unset for `gate`/`self-test` (an ambient `CI=true` trips the msalruntime CL-7 self-test cases).

**Split note (owner ruling, 2026-12-26).** The former single Goal 0010 is now:
- **0010a (this file)** — the Responses -> Chat create bridge: the `responsesChatCompletionsFallback` config key, the
  Responses-client bridge selection, the bridge request mapping (scope C) and the bridge response/stream mapping
  (scope D), with the IR additions and Chat wire codec changes those need.
- **0010b (`goals/0010b-cross-wire-cells.md`, Provisional)** — the Chat client cells (Chat -> Responses-only and
  Chat -> Messages-only models), the Messages-wire translated tier, the Responses -> Messages cell, `CrossWireUsage`
  and the ghcp-only `crossWireReach` key.

Boundary decision inside former scope A: `crossWireReach` and the three new cross-wire selector branches (Chat ->
Responses-only, Chat -> Messages-only, Responses -> Messages-only) are **in 0010b**, not here. Implementing them in
0010a would select translated cells whose Chat decoder/encoders and Messages wire encoder/decoders do not exist until
0010b — a default-on path with no implementation (dead code, the exact seam the owner caveat forbids). 0010a therefore
keeps pre-0010 behavior for every Chat client and for a Responses client on a Messages-only model, and adds only the
opt-in bridge. The 3 x 3 table below is the post-0010a state.

This file replaces the 33-line Provisional stub of 2026-12-19 and the single 0010 contract at `72de82de`; every review
r1 finding that applies to the bridge is applied here. Every mapping row cites the pinned reference by file:line; the
change log records the decisions taken. There are no open operator questions.

## Why

ghc-proxy serves 6 of 9 client protocol x upstream wire combinations (`canonical-ir.md:12`). The one gap it closes
that ghcp still lacks is the **Responses -> Chat create bridge** (`responsesChatCompletionsFallback`, default **false**,
`handler.ts:57-78`, `capabilities.ts:4-12`): a Responses client whose model lacks `/responses` but advertises
`/chat/completions` reaches Copilot Chat through `translateResponsesToChat` and `translateChatToResponses`
(`responses-to-chat.ts:274-347`, `chat-to-responses.ts:49-766`), with a strict `store=false` rule (`handler.ts:60-66`,
`responses-to-chat.ts:126-128`) and a complete Responses SSE event contract
(`responses-stream-compatibility.md:79-142`). Today ghcp returns `400 invalid_request_error` for every model without
`/responses`. 0010a closes that parity gap (6 of 9, with the bridge opt-in exactly as in ghc-proxy) and leaves the
three ghcp-only cells to 0010b.

## Starting point (verified on `main` `758f4a12`, plus PR #34 head `14e274ff`)

- **WireSelector** (`WireSelector.cs:16-73`): `Select` returns Responses passthrough or 400 for `OpenAiResponses`
  (`:58-72`), image-only 400 for every non-Responses client (`:23-26`), passthrough Chat for every non-image Chat client
  (`:28-31`), and for Messages native > Responses (after 0009) > Chat (`:38-55`). There is no `SelectionOptions`
  parameter and no bridge branch for Responses clients.
- **Config.** `responsesChatCompletionsFallback` is already parsed, typed and registered as pending for 0010
  (`GhcpConfigKeyRegistry.cs:65,103`, owner string `"0010"`; `GhcpConfigFile.cs:37`); `GhcpRuntimeOptions` and
  `GhcpOptionsResolver` do not consume it. `GhcpConfigResilienceTests.EveryTypedKeyRoundTripsIntoItsProperty` already
  round-trips the key (`GhcpConfigResilienceTests.cs:205,247`); 0010a changes no test there. `useFunctionApplyPatch` is applied
  (`GhcpApplication.cs:98`; `GenerativePipelineRunner.cs:40,61`).
- **Runner.** `GenerativePipelineRunner.Prepare` calls `WireSelector.Select(request.Protocol, request.Facts, profile)`
  (`GenerativePipelineRunner.cs:345`), handles a translated tier only in the `AnthropicMessagesRequestFacts` case
  (`:369-395`, 0009 adds the Responses branch), and writes/streams translated output only for
  `ClientProtocol.AnthropicMessages && GenerationOutput.TranslatedMessages` (`GenerativePipelineRunner.Streams.cs:24-45`).
  `GenerationOutput` has `Passthrough`, `TranslatedMessages` and (0009) `TranslatedMessagesResponses`
  (`GenerativePipelineRunner.cs:545-575`). `OverloadFallbackEligibility.Rejection(OpenAiResponsesRequestFacts, target)`
  hard-codes a `/responses` target (`OverloadFallbackEligibility.cs:66-77`); the Chat overload has no selection check
  (`:12-21`) and the Messages overload is same-wire (`:49-63`).
- **Inbound codecs.** `OpenAiChatProtocol` has validator/scanner/facts (`OpenAiChatRequestValidator.cs:24`,
  `OpenAiChatRequestFacts.cs`) and a 10-line `OpenAiChatAdapter`; no Chat `ConversationRequest` decoder and no Chat
  response/stream encoder (`OpenAiErrorEncoder` only). `OpenAiResponsesProtocol` has validator/scanner/facts and
  (after 0009) `OpenAiResponsesAdapter`; no Responses `ConversationRequest` decoder, no Responses response/stream
  encoder. `AnthropicMessagesProtocol` has `AnthropicMessagesRequestDecoder`, `AnthropicMessagesResponseEncoder`,
  `AnthropicMessagesStreamEncoder` (0009 adds `SignatureDelta`, `KeepAlive`, verbatim `TranslationFailure`).
- **Outbound codecs.** `CopilotChatWire` has `CopilotChatRequestEncoder`
  (`Encode(ConversationRequest, CopilotChatEncoderMode)`; always writes `max_completion_tokens`; rejects `OutputFormat`,
  `ServiceTier`, `BuiltinTool`, inline tool definitions in `RequireExpressible` at `:201-236`; writes no `phase`,
  `parallel_tool_calls`, tool `strict`, or `response_format`;
  `CopilotChatEncoderMode` only distinguishes `Normal` / `CountTokens`), `CopilotChatResponseDecoder` and
  `CopilotChatSseDecoder` (neither reads `refusal` or `phase`). `CopilotResponsesWire` after 0009 has its IR encoder
  (writing `parallel_tool_calls: true` hard-coded at `CopilotResponsesRequestEncoder.cs:103` and counting+dropping
  `tool.Strict` at `CopilotResponsesRequestEncoder.Tools.cs:46-49`), the ops-8-11 translated plan
  (`BuildTranslated`), the non-stream decoder and the SSE decoder. `CopilotMessagesWire` has only the native patch
  plan, frame writer and adapter (`CopilotMessagesAdapter.cs:1-19`).
- **Response heads.** `CopilotChatResponseShaper`/`CopilotChatFrameProjection` shape Chat upstream JSON for Chat
  clients; `ResponsesParityTests` and `ResponsesResourcesTests` pin 0008 routes; `MessagesResponsesParityTests` (0009)
  is the translated Host precedent. `HostTestTimeoutPolicyTests.OtherChangedTests` lists the Host classes checked for
  10 s timeouts (`HostTestTimeoutPolicyTests.cs:19-42`).
- **Pins 0010a does not move.** With `responsesChatCompletionsFallback=false` (the default) and no `crossWireReach`
  branch, every existing selection is unchanged: the 0008 `messages-only.*` fixture, `ResponsesParityTests`, the 0012
  overload oracle and `WireSelectorTests` all keep their pre-0010 behavior. 0010a moves only the 0007a union fixture
  and stream-union test of scope B.
- **Mock.** `/chat/completions` (`MockEndpointMap.cs:17`), `/v1/messages` (`:19`) and `/responses` (`:21`) exist; the
  mock catalogue has `claude-sonnet-5` chat-only (`:56`), `claude-sonnet-4.5` messages-only (`:57`), `claude-haiku-4.5`
  chat+messages (`:58`), `gpt-4.1`/`grok-4.5`/`mock-responses-only` responses-only (`:59-61`). The Responses endpoint
  keys its scenario off model (`MockEndpointMap.Responses.cs:57-62`); `/chat/completions` selects a fixed script. The
  bridge Host and smoke cases need a scripted Chat result selected by model (`claude-sonnet-5`), so 0010a adds
  model-keyed scenario selection to `/chat/completions` (section H mock pin; no new endpoint).

## Reference map (pinned `ee0b3d56`, `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f`)

Read-only checkout at `Q:/.tools/temp/ghc-proxy-ee0b3d56`, clean when read 2026-12-25. Every probe runs against a
detached worktree at this commit and records `ghcProxyCommit`/`ghcProxyClean`; re-pinning is an operator decision.

- `src/routes/responses/handler.ts`: create order `:57-125` (bridge branch `:57-78`, `store` rule `:60-66`, effort
  clamp `:67-68`, translation `:69-77`, lossy counter `:73-76`), tool transforms `:172-219`, `strict` `:225-255`,
  input policies `:257-269`, item strip `:271-323`, remote image `:325-361`.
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

### A. Bridge selection and config

**Config key.**
- `responsesChatCompletionsFallback`: boolean, **default false** (ghc-proxy parity, `config-store.ts:16-18`). Already
  registered (`GhcpConfigKeyRegistry.cs:103`, owner `"0010"`); 0010a changes the owner to `"0010a"`, marks it
  `AppliedInThisBuild: true`, exposes `GhcpRuntimeOptions.ResponsesChatCompletionsFallback` (default false), and passes
  it from `GhcpOptionsResolver` (CLI/env/config precedence unchanged: the key is `config.json` only today; no new CLI
  flag) to `WireSelector`/`GenerativePipelineRunner`. Only the `/responses` create routes use it; `input_tokens`,
  retrieve, `input_items` and delete keep their existing behavior (`model-routing.md:209-215`). `crossWireReach` and the
  three ghcp-only cross-wire cells are 0010b; 0010a adds no other key.

**Selector ladder (post-0010a).** `WireSelector.Select` gains `WireSelectionOptions(bool ResponsesChatCompletionsFallback
= false)`; the 3-arg call sites in existing tests keep production defaults (the record default `false` is the same value
the resolver produces when the key is absent). The ladder is a pure function of `(clientProtocol, facts, profile, options)`:

| Client | Model profile | Order (first match wins) | Result | Reason |
|---|---|---|---|---|
| Chat Completions | image-only (`profile.IsImageOnly`) | 1 | `400 invalid_request_error`, `param:"model"`, `This model only supports Images. Use /v1/images/generations or /v1/images/edits.` | unchanged (`:23-26`) |
| Chat Completions | otherwise (advertises `/chat/completions`, unknown id, no endpoints member, empty endpoints, family default, or a catalogue model without `/chat/completions`) | 2 | passthrough-patched `CopilotChat` | 0005 parity; the cross-wire cells are 0010b |
| Anthropic Messages | image-only | 3 | `400` image-only message | unchanged |
| Anthropic Messages | native eligible (`CopilotFidelityTable.CanServeNativeMessages`) | 4 | passthrough-patched `CopilotMessages` | 0006 |
| Anthropic Messages | `ResolutionReason != Family` and advertises `/responses` | 5 | translated `CopilotResponses` | 0009 (no 400 after 0009) |
| Anthropic Messages | otherwise | 6 | translated `CopilotChat` (with `OutputFormat` rejection when present) | 0007a |
| Responses | model unresolved (`profile.Model is null`) | 7 | `400 invalid_request_error`, `param:"model"`, `The selected model could not be resolved.` | 0008 |
| Responses | advertises `/responses` | 8 | passthrough-patched `CopilotResponses` | 0008 (native-first, `capabilities.ts:4-12`) |
| Responses | not `/responses`, `ResponsesChatCompletionsFallback=true`, advertises `/chat/completions` | 9 | translated `CopilotChat` (bridge) | ghc-proxy parity; `capabilities.ts:4-12` |
| Responses | otherwise | 10 | `400 invalid_request_error`, `param:"model"`, `The selected model does not support the responses endpoint.` | 0008 / ghc-proxy (`capabilities.ts:4-12`) |

Image-only gate is checked before the Chat/Messages ladders (steps 1, 3) and does not apply to Responses clients
(existing `SelectResponses` behavior). Family resolution for Chat/Messages is unchanged (`ModelResolutionReason.Family`;
D5 stays 0011). `responsesChatCompletionsFallback` never changes a model that advertises `/responses` (step 8 precedes
step 9) and never changes a Messages client (steps 3-6 unchanged).

**The 3 x 3 table (post-0010a; the two cells marked 0010b are not served by 0010a).**

| Client \ selected wire | Chat (`chat/completions`) | Messages (`v1/messages`) | Responses (`responses`) |
|---|---|---|---|
| Chat Completions | **served**, passthrough-patched (0005), path `/chat/completions`, for chat-advertising/unknown/empty-endpoint models; image-only 400 (0005 parity) | **not served by 0010a**: a Chat request for a messages-only model stays Chat passthrough (upstream decides), pre-0010 behavior; 0010b serves the translated cell | **not served by 0010a**: a Chat request for a responses-only model stays Chat passthrough (upstream decides), pre-0010 behavior; 0010b serves the translated cell |
| Anthropic Messages | **served**, translated Messages -> Chat, path `/chat/completions` (0007a), when not native-eligible and no eligible Responses target; format on Chat is 400 `translation_error` `unsupported_output_format` | **served**, passthrough-patched (0006), path `/v1/messages`, when native-eligible; structured output with `description`/`strict` on a model without a Responses target is 400 (0007a) | **served**, translated Messages -> Responses, path `/responses` (0009), when exact/normalized model advertises `/responses` and is not native-eligible; family ids never trigger this cell (0009) |
| Responses | **rejected by default**: `400 invalid_request_error`, `param:"model"`, `The selected model does not support the responses endpoint.` (`responsesChatCompletionsFallback=false`, `config-store.ts:16-18`); **served when the key is true** and the model advertises `/chat/completions`: translated Responses -> Chat bridge, path `/chat/completions` (`ResponsesChatBridgeParity`); the `store` rule and mapping rows in scope C/D apply | **not served by 0010a**: `400 invalid_request_error` for a messages-only model (0010b serves translated Responses -> Messages under `crossWireReach`) | **served**, passthrough-patched (0008), path `/responses` |

`ThreeByThreeMatrix` (18 cases; one per cell, `minimal` = one user text turn and `tool` = one function tool declared and
one tool-call round-trip in the history): `chat-chat-{minimal,tool}`, `chat-messages-{minimal,tool}`,
`chat-responses-{minimal,tool}`, `messages-chat-{minimal,tool}`, `messages-messages-{minimal,tool}`,
`messages-responses-{minimal,tool}`, `responses-chat-{minimal,tool}` (asserts the default rejection and, with
`ResponsesChatCompletionsFallback=true`, the served bridge selection; the `responses-chat` profile is a chat-only model
with `/chat/completions` only, so both assertions stay true in 0010b), `responses-messages-{minimal,tool}`,
`responses-responses-{minimal,tool}`. Each asserts the exact `WireSelection` (`Tier`, `Wire`, `ClientProtocol`), the
path label, and any rejection (`HttpStatus`, `Kind`, `Message`, `Param`, `Code`) against the 0010a-owned fixture
`Fixtures/ResponsesChatBridge/selection.oracle.json` (not `Fixtures/WireSelection`). The six cases for the three cells
that 0010b serves (`chat-messages-*`, `chat-responses-*`, `responses-messages-*`) pin the 0010a state; 0010b updates
them as an inherited pin (its section H) without changing this class and threshold.

`BridgeSelectionConfig` (5 cases, through the real `GhcpOptionsResolver` where a default is asserted):
`defaults` (no key -> `false` on `GhcpRuntimeOptions` and in 3-arg `Select`; Responses on a chat-only model is 400;
Responses on a responses-capable model is passthrough), `fallback-on-chat-only-served` (`true` + chat-only ->
translated `CopilotChat`), `fallback-on-chat-and-messages-served` (`true` + chat+messages -> translated `CopilotChat`),
`fallback-on-no-supported-endpoint-400` (`true` + a model advertising no `/responses`, `/chat/completions` or
`/v1/messages` -> 400; the assertion stays true in 0010b), `fallback-on-responses-capable-passthrough` (`true` +
`/responses` advertised -> passthrough `CopilotResponses`).

**Parity-matrix delta rows.** 0010a adds no delta id (the bridge is ghc-proxy parity; `messages-responses-pending` is
already deleted by 0009). It edits two existing rows:
- `chat-token-field`: extended in wording to the Responses -> Chat mapping (always `max_completion_tokens`;
  `applyChatCompletionsTokenParam` is the deleted shim, decision 16). The ghc-proxy bridge oracle's Chat body carries
  `max_tokens` (its CAPI `plan-builder.ts`), while the 0010a `.out.chat.json` carries `max_completion_tokens`; the
  fixture comparator applies the `chat-token-field` key normalization (`max_tokens` <-> `max_completion_tokens`) and the
  probe manifest records that rule.
- `overload-fallback-cross-wire-pending`: **one rule, no passthrough change.** For a passthrough source, the target is
  evaluated with the source's 0012 semantics: a Chat passthrough source has no selection/endpoint check (unchanged,
  `OverloadFallbackEligibility.cs:12-21`); a Responses passthrough source keeps the `/responses` endpoint check
  (`OverloadFallbackEligibility.cs:66-77`); the Messages overload stays as 0009 pins it. Only a **translated** source
  uses same-wire selection: select the target with the same `WireSelectionOptions` and require the selected wire to be
  the source wire; a different target wire returns the source error (`cross-wire-pending`). 0010a adds exactly one
  translated source: the Responses bridge (source wire `CopilotChat`). 0011 removes the restriction. This keeps the
  0012 oracle (`Fixtures/GenerativePipeline/OverloadFallback/eligibility.oracle.json`) and
  `OverloadFallbackEligibilityTests` green with no test or fixture edit.

**Runner.** `GenerativePipelineRunner.Prepare` passes the options to `WireSelector.Select` and, for
`OpenAiResponsesRequestFacts` with a translated `CopilotChat` selection, decodes through the bridge policy, encodes with
`CopilotChatRequestEncoder` and records the bridge context (scope B) in the plan. `GenerationOutput` gains
`TranslatedResponsesBridge`; the response path (`WriteGenerationJsonAsync`/`WriteGenerationStreamAsync`) selects the
strict Chat-upstream decode entry and the `OpenAiResponsesResponseEncoder`/`StreamEncoder` by `(clientProtocol, output)`
(scope D). The pristine request lease stays the single owner through the exchange and the overload-fallback hop
(`GenerativePipelineRunner.cs:166`; canonical-ir.md section 3). `OverloadFallbackEligibility` adds an overload for a
translated Responses source (`sourceWire`: `CopilotChat`) that calls `WireSelector.Select(OpenAiResponses, facts, target,
options)` and accepts only an equal wire; the existing passthrough overload (`sourceWire`: `CopilotResponses`) is
unchanged; the Chat overload is unchanged. No new cross-wire fallback.

### B. IR additions, protocol codecs and 0007a pin handling

One IR revision; every existing 0007a/0009 byte stays identical when the new members are absent:
- `ConversationPart`: add `RefusalPart(ConversationText Text)` (Responses refusal output and Chat upstream refusal).
  Every existing consumer states what it does when it sees one: `CopilotChatRequestEncoder` projects it as a refusal
  text block only on the bridge (a Responses-input refusal becomes a Chat message text per scope C `message-refusal`
  lossy rule); `AnthropicMessagesResponseEncoder` flattens it to a text block with effect `lossy_refusal_flattened`
  (no Anthropic refusal block); `AnthropicMessagesStreamEncoder` treats a `RefusalDelta` as `text_delta` and records
  `lossy_refusal_flattened` once; `OpenAiResponsesResponseEncoder` emits a Responses `refusal` content part.
- `ConversationStreamPartKind`: add `Refusal`; `ConversationStreamEventKind`: add `RefusalDelta`, `PhaseChanged`;
  `ConversationStreamEvent` gains `RefusalDeltaEvent(int Index, ConversationText Text)` and
  `PhaseChangedEvent(ConversationText Phase)`. `Fixtures/AnthropicToChat/ir-union-members.json` is regenerated by
  `build.fsx source-literal-guard --write-unions`, and `AnthropicToChatStreamUnionTests` adds the two rows (expected
  event type `content_block_delta` and `[]`) — a 0007a fixture pin, not an evidence or threshold edit (0009 did the
  same for `SignatureDelta`/`KeepAlive`). `ConversationStreamEvent.Text` does not include `RefusalDelta`; the new event
  carries its own text accessor.
- `ConversationToolDeclaration.FunctionTool`: add optional `ConversationText? Namespace { get; init; }` and
  `bool StrictCarried { get; init; }`. `StrictCarried` is set true only by the Chat/Responses **inbound** decoders
  (0010a's `OpenAiResponsesRequestDecoder`; 0010b's `OpenAiChatRequestDecoder`); the 0007a Anthropic decoder leaves it
  false. `CopilotChatRequestEncoder.WriteTools` writes `function.strict` when `tool.Strict is not null && tool.StrictCarried`;
  otherwise it keeps the 0007a behavior (count `lossy_field_ignored:tools[*].strict` and drop). This keeps 0007a bytes
  and effects identical, including the Anthropic decoder's `strict` mapping. No `CustomTool` declaration is added:
  Responses custom tools are mapped to aliased `FunctionTool` declarations plus a tool-map entry (`Kind = Custom`) in
  the bridge context; no wire in 0010a/0010b carries a custom declaration verbatim.
- `ConversationPart.ToolCallPart`: optional `ConversationText? Namespace { get; init; }` and
  `ConversationText? ArgumentsText { get; init; }` (the exact source argument string). `ArgumentsText` wins over
  `ArgumentsJson` re-serialization where the source wire carries a JSON string (Responses/Chat); `ArgumentsJson` stays
  the parsed object used by Messages. Existing encoders write `ArgumentsText` when non-null and keep their current
  bytes when null.
- `ConversationRequest`: `bool? ParallelToolCalls { get; init; }` (Chat/Responses top-level field; the Messages
  `tool_choice.disable_parallel_tool_use` remains `ConversationToolChoice.ParallelToolCalls` with its existing 0007a
  lossy handling). `CopilotChatRequestEncoder` writes `parallel_tool_calls` only when non-null; 0007a fixtures have it
  null, so 0007a bytes stay identical.
- `ConversationRole`: add `Developer` (Responses/Chat `developer` messages). `CopilotChatRequestEncoder` writes role
  `developer` (not folded into `system`); `AnthropicMessagesResponseEncoder`/`AnthropicMessagesRequestDecoder` never
  produce it; 0010b's Messages encoder folds `System`/`Developer` into top-level `system`. No existing fixture changes.
- `ConversationTurn`: optional `ConversationText? Phase { get; init; }` (assistant `commentary`/`final_answer`);
  `ConversationResponse`: optional `ConversationText? Phase { get; init; }`. `CopilotChatRequestEncoder` writes
  assistant `phase` when set; 0007a turns have it null.
- No `ConversationResponsesEcho` in `Kernel/Conversation`: the Responses-only echo stays in `OpenAiResponsesProtocol`
  as `OpenAiResponsesEcho` (borrowed text/JSON of `previous_response_id`, `conversation`, `instructions`, `metadata`,
  `parallel_tool_calls`, `temperature`, `tool_choice`, `tools`, `top_p`, `truncation`, `store`, `user`,
  `service_tier`; null when absent). `OpenAiResponsesBridgeContext` (same slice) carries the echo, the tool map
  (alias -> canonical name/namespace, function/custom kind, historical flag, declared flag), the declared
  `tool_choice`/`parallel_tool_calls`, and the effective Chat output-token value (`max_completion_tokens ?? max_tokens`,
  catalog default included). The runner holds the context in its generation plan and passes it to the Responses
  encoders; no Responses-only type crosses `Kernel/Conversation`.
- `ProxyErrorBody.TypeFor`: `TranslationFailure` at status >= 500 returns `translation_error` when `Code` is non-null
  (the bridge's `fromTranslationFailure` shape, `error.ts:131-140`), and stays `error` when `Code` is null (existing
  0006/0007a/0009 behavior). Document in canonical-ir.md section 3.
- **Protocol codecs.** `OpenAiResponsesProtocol` gains `OpenAiResponsesRequestDecoder` (validated Responses document +
  `ModelProfile` + `ConversationClientContext` + bridge policy -> `ConversationRequest` + bridge context),
  `OpenAiResponsesEcho`, `OpenAiResponsesBridgeContext`, `OpenAiResponsesResponseEncoder` and
  `OpenAiResponsesStreamEncoder` (IR + bridge context -> Responses JSON/SSE, scope D). `OpenAiResponsesAdapter` gains
  `Decode` and the response/stream encoding entry points; no new adapter pair. `CopilotChatWire` changes:
  - `CopilotChatRequestEncoder.Encode` is driven by IR presence, with no client-protocol or bridge mode:
    it writes `response_format` from `ConversationRequest.OutputFormat` (`JsonObjectFormat` ->
    `{"type":"json_object"}`; `JsonSchemaFormat` -> `{"type":"json_schema","json_schema":{name,schema,description?,strict?}}`;
    `TextFormat` -> no `response_format`), `parallel_tool_calls` when `ParallelToolCalls` is non-null, assistant
    `phase` when `ConversationTurn.Phase` is set, tool `strict` when `StrictCarried` (above), and `reasoning_effort`
    from `ConversationReasoning` (the existing `WriteReasoning`; with a null budget it writes the effort verbatim and
    no `thinking_budget`). `RequireExpressible` keeps rejecting `OutputFormat`, `ServiceTier`, `BuiltinTool` and inline
    tool definitions for the count-token handler (`MessagesCountTokensHandler.cs:153` calls it before `Encode`);
    `Encode` calls a `RequireEncodable` that omits the `OutputFormat` check so the bridge can write `response_format`.
    The 0007a Messages-client `OutputFormat` rejection stays at selection (`SemanticFieldList.OutputFormatError`,
    `WireSelector.cs:55`); no 0007a flow reaches `Encode` with `OutputFormat` set.
  - `CopilotChatResponseDecoder`/`CopilotChatSseDecoder` parse `message.refusal`/`delta.refusal` into `RefusalPart`/
    `RefusalDelta` and `phase` into turn/response phase and `PhaseChangedEvent` in **every** flow; they take no client
    protocol parameter. 0007a upstream Chat fixtures contain no `refusal`/`phase` field, so 0007a bytes stay identical;
    a live 0007a Messages -> Chat response that carries them is flattened by the Anthropic encoders with the new
    `lossy_refusal_flattened` effect (listed in canonical-ir).
  - The bridge's **wire-shape** validation (`chat-to-responses.ts`/`chat-to-responses-protocol.ts` codes: chunk not an
    object, `missing_upstream_choices`, `multiple_upstream_choices`, `invalid_upstream_choice`,
    `conflicting_upstream_choice`, `conflicting_upstream_mode`, `unknown_upstream_choice`, `missing_finish_reason`,
    `invalid_finish_reason`, `conflicting_finish_reason`, `invalid_upstream_message`/`invalid_upstream_delta`,
    `invalid_upstream_content`, `unsupported_upstream_content`, `invalid_upstream_refusal`,
    `invalid_upstream_tool_calls`, `invalid_upstream_tool_call`, `invalid_upstream_tool_arguments`,
    `conflicting_upstream_tool_call`, `conflicting_upstream_model`, `invalid_upstream_phase`,
    `conflicting_upstream_phase`, `invalid_upstream_usage`, `upstream_chat_error`, `invalid_upstream_response`,
    `upstream_stream_eof`, `upstream_output_too_large`) lives in a client-neutral strict decode entry point in
    `CopilotChatWire` (`CopilotChatBridgeDecoder.Decode` / `CopilotChatBridgeDecoder.DecodeSse`, returning
    `ProxyError(TranslationFailure, 502, message, Code: kind)` or `StreamFailed`), used by the runner when the decoded
    Chat result feeds `OpenAiResponsesResponseEncoder`/`StreamEncoder`; the existing 0007a entry points
    (`CopilotChatResponseDecoder.Decode`/`CopilotChatSseDecoder`) and their pinned behavior (`AnthropicToChatResponseTests`,
    `messages-chat-no-choices`) are untouched. The wire never reads `ClientProtocol`. The **request/choice-dependent**
    bridge checks (`tool_choice` satisfaction, `parallel_tool_calls` violation, alias reverse map, `unknown_upstream_tool`,
    `missing_upstream_tool_identity`, custom-tool wrapper, `apply_patch-reverse-map`) live in
    `OpenAiResponsesResponseEncoder`/`StreamEncoder` against the `OpenAiResponsesBridgeContext` (scope D).
  - `CopilotResponsesWire` is untouched by 0010a (0009's `CopilotResponsesRequestEncoder` keeps its hard-coded
    `parallel_tool_calls: true` and its `strict` count+drop). 0010b changes those two lines for Chat -> Responses.
  - `AnthropicMessagesResponseEncoder`/`AnthropicMessagesStreamEncoder` gain the `RefusalPart`/`RefusalDelta`
    flattening (with `lossy_refusal_flattened` in the request effects list; the encoders take the effects list where
    they do not already) and ignore `PhaseChanged` (no bytes). 0007a fixtures produce none of these members, so no
    0007a bytes or effects change.

### C. Responses -> Chat create bridge: request mapping

Applies when scope A selects translated `CopilotChat` for `ClientProtocol.OpenAiResponses`
(`ResponsesChatCompletionsFallback=true`). Handler order (`handler.ts:57-125`): ingest validation (0008 validator,
unchanged; shape errors stay 0008 `invalid_request_error` details) -> marker strip (0008 op 1 semantics in the
reference ingest, `handler.ts:57-125`) -> resolved model (0008 resolution) -> **bridge branch**:
1. emulator absent (0015 is out of scope): `originalPayload.store !== false` (absent, `null`, `true`) ->
   `400 invalid_request_error`, `param:"store"`, `code:"unsupported_responses_state"`,
   `store defaults to true and requires the local Responses emulator; set store=false for stateless Chat translation.`
   (`handler.ts:60-66`). The translator's own store check (`responses-to-chat.ts:126-128`) is unreachable through the
   route; one row per payload value covers both.
2. clamp `reasoning.effort` with `CopilotResponsesPatchPlan.ClampEffort` (0009's `internal static`; same rules as
   `parameter-filter.ts:239-324`); changed -> effect `responses.reasoning_effort_lowered` (`handler.ts:67-68`).
3. bridge intent validation in the bridge policy (`responses-to-chat.ts:115-193`): `prompt` (a shape-valid saved
   prompt) -> `400 translation_error`, `code:"unsupported_prompt"`, `Server-side prompt templates are not resolved by
   the Chat bridge.` (`responses-to-chat.ts:129-131`), raised by the bridge policy after the 0008 validator's shape
   check (`OpenAiResponsesRequestValidator.Root.cs:245-262` validates shape only; the native Responses
   `PromptRejectedMessage` lives in `CopilotResponsesPatchPlan.AddLegacyOps`, a native op that does not run on the
   bridge). Decode and map into IR (`OpenAiResponsesRequestDecoder` + bridge policy), then
   `CopilotChatRequestEncoder.Encode` (IR-driven, scope B); any `ConversationTranslationException` maps to the
   reference 400/502 envelope (scope D error rule). The bridge branch **returns before** native tool transforms,
   `store:false`, input filtering, remote-image rejection, phase strip, parameter filters, floor and `stream:null`
   removal (`handler.ts:57-78`; `model-routing.md:277-283`); those native ops do not run on a bridge request.
4. capability checks (`responses-to-chat.ts:91-113`) run before dispatch with the reference codes/messages:
   `unsupported_tool_calls` (tool declarations or call/output items when `supports.tool_calls !== true`),
   `unsupported_parallel_tool_calls` (`parallel_tool_calls === true` or a parallel call batch when
   `supports.parallel_tool_calls !== true`), `unsupported_streaming` (`stream === true` when `supports.streaming ===
   false`), `unsupported_vision` (any message/tool-output image when `supports.vision !== true`),
   `unsupported_structured_output` (`text.format.type === "json_schema"` without `supports.structured_outputs`, and
   `tools[i].strict === true` without `supports.structured_outputs`, `responses-to-chat.ts:218-220,170-175`).
   `text.format.type === "json_object"` needs no structured-output capability (`fallback-eligibility.ts:31-35`).

**Validator-first rows (NotApplicable translator rows) get their own 0010a fixture** running the 0008 validator first
and asserting its `400 invalid_request_error`; the 0008 fixtures are not referenced and cannot carry `meta.matrixRow`.
Each row below (validator-first or translator) has exactly one 0010a fixture whose `meta.matrixRow` names it.

**R1 - payload validation and scalar mappings** (`responses-to-chat.ts:115-193,195-272,274-346`; every row is one
`ResponsesToChatRequest` case; `200` = translated, `400` = pre-dispatch `translation_error` unless stated):

| Case | Reference | Outcome |
|---|---|---|
| `unknown-payload-key` | `:119`, `:47-79`, `validation.ts:27-37` | 400 `unsupported_responses_field`: `payload.<k> is not supported by the Responses-to-Chat bridge.` |
| `background-true` | `:120-122` | 400 `unsupported_background`: `background=true is not supported by the Chat bridge.` |
| `conversation` | `:123-125` | 400 `unsupported_responses_state`: `conversation and previous_response_id must be resolved by the local emulator before Chat translation.` |
| `previous-response-id` | `:123-125` | same (validator allows it; 0008 `ValidateConversation`) |
| `store-absent` | `handler.ts:60-66` | 400 `invalid_request_error`, `param:"store"`, `code:"unsupported_responses_state"`, message in scope C step 1 |
| `store-null` | `handler.ts:60-66` | same |
| `store-true` | `handler.ts:60-66` | same |
| `prompt-unsupported` | `responses-to-chat.ts:129-131`; 0008 validator `Root.cs:245-262` (shape only) | 400 `translation_error`, `code:"unsupported_prompt"`, `Server-side prompt templates are not resolved by the Chat bridge.`; raised by the bridge policy (not the validator, not `AddLegacyOps`); shape-invalid prompts stay 0008 validator 400s |
| `max-tool-calls` | `:132-134` | 400 `unsupported_max_tool_calls`: `max_tool_calls has no Chat Completions equivalent.` |
| `safety-identifier` | `:135-137` | 400 `unsupported_safety_identifier`: `safety_identifier has no safe Chat Completions equivalent.` |
| `prompt-cache-options` | `:138-140` | 400 `unsupported_prompt_cache_options`: `prompt_cache_options cannot be guaranteed through Chat Completions.` |
| `prompt-cache-retention` | `:141-143` | 400 `unsupported_prompt_cache_retention`: `prompt_cache_retention cannot be guaranteed through Chat Completions.` (decision 15: on this translated cell the field is a pre-dispatch 400; on the native Responses wire 0008 op 0 still drops+counts. No upstream fixture carries it, so `deprecated-field-guard` passes. The Responses->Messages cell in 0010b uses the same 400) |
| `truncation-auto` | `:144-146` | 400 `unsupported_truncation`: `truncation=auto cannot be represented through Chat Completions.`; `truncation:"disabled"` is accepted, echoed in the response envelope, not forwarded |
| `context-management-nonempty` | `:147-149` | 400 `unsupported_responses_compaction`: `context_management cannot be represented through Chat Completions.` |
| `context-management-empty` | `:147-149` | 200; `context_management:[]` accepted, not forwarded to Chat; the reference response envelope (`buildResponsesResult`, `chat-to-responses-protocol.ts:419-456`) has no `context_management` field, so nothing is echoed |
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
| `top-k-validator-first` | 0008 validator `Root.cs:75-82`; translator `:257-261` | 0008 validator 400 `invalid_request_error` (own 0010a fixture); translator row `NotApplicable` |
| `metadata-echo` | `:89`, `:446` | 200; `metadata` is echoed in the Responses result only, never sent to Chat, no lossy issue (response metadata) |
| `user-forwarded` | `:315` -> CAPI `user` | 200; Chat `user` written when non-null (null/absent omitted) |
| `temperature-top-p` | `:313-314` | 200; forwarded when non-null; null/absent omitted on Chat |
| `max-output-tokens-value` | `:309-311`, `:270-271`; decision 16 | 200; Chat `max_completion_tokens` = the value for **every** model; `applyChatCompletionsTokenParam` (GPT-5.4 list, `parameter-filter.ts:147-175`) is a deleted shim and is not ported; `deprecated-field-guard` passes on every `.out.chat.json` |
| `max-output-tokens-absent` | `:309-311` | 200; Chat `max_completion_tokens` = catalog `limits.max_output_tokens` when that limit exists, else omitted (the reference CAPI plan writes `max_tokens: request.maxTokens`, no later op 8 default runs on the bridge) |
| `max-output-tokens-null` | `:309-310` | 200; key omitted (reference `Object.hasOwn` true -> `null ?? undefined` -> CAPI omits `max_tokens`); no catalog default |
| `parallel-tool-calls-false` | `:253-256` | 200; forwarded as Chat `parallel_tool_calls:false` (also `true` when sent) |
| `stream-null` | `:312` | 200; omitted (Chat request has no `stream` key) |
| `model-resolved-writeback` | `:307`, `:323-325` | 200; resolved catalog id is written as Chat `model` |
| `effort-advertised` | `:298-304`, `:319-321`, `:332` | 200; Chat `reasoning_effort` = effort (raw write, `:266-269`); no `thinking_budget` (no `thinking` config in CAPI for this request) |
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
| `text-format-json-schema` | `:215-242` | 200; `response_format:{type:"json_schema",json_schema:{name,schema}}`; `name` required, schema must be object |
| `text-format-json-schema-description-strict` | `:226-241` | 200; `description` carried when non-null string, `strict` carried when boolean |
| `text-format-json-schema-missing-name` | 0008 validator `ValidateTextConfig`; translator `:215-242` | 0008 validator 400 `invalid_request_error` (own 0010a fixture); translator row `NotApplicable` |
| `text-format-json-schema-invalid-schema` | 0008 validator `ValidateTextConfig`; translator `:215-242` | 0008 validator 400 `invalid_request_error` (own 0010a fixture); translator row `NotApplicable` |

**R2 - input items and turns** (`responses-to-chat-input.ts:30-38,134-557`; one case each):

| Case | Reference | Outcome |
|---|---|---|
| `input-absent` | `:358-360` | 200; no turns; `instructions` still leads |
| `input-string` | `:361-365` | 200; one user text message |
| `message-text` | `:183-222`, `:379-381` | 200; user/assistant/system/developer message with string content; `status:"completed"` accepted |
| `message-content-blocks` | `:134-181` | 200; text + image blocks; single text block becomes string `content` in Chat |
| `message-empty-content` | `:142-150` | 200; absent/null/empty content -> one empty text block -> Chat `content:""` |
| `message-status-in-progress` | `:193-196` | 400 `invalid_function_call_history`: `input[i].status=in_progress is not a complete message.` |
| `message-status-incomplete` | `:193-196` | 400 `invalid_function_call_history`: `input[i].status=incomplete is not a complete message.` (other status values are 0008 validator 400s) |
| `message-id` | `:200-203` | Lossy `lossy_response_item_metadata`; non-empty string validated (`invalid_responses_field`) |
| `message-annotations-logprobs` | `:66-83`, `:204-205` | Lossy `lossy_response_item_metadata` for each non-empty array; non-array is 400 `unsupported_responses_field` |
| `message-phase-assistant` | `:206-221`; `plan-builder.ts:151` | 200; `commentary`/`final_answer` on an assistant message carried as Chat message `phase` (via `ConversationTurn.Phase`); validator permits the enum |
| `message-phase-user` | `:210-212` | Lossy `lossy_message_phase`; phase omitted on non-assistant |
| `message-role-developer` | `:190-192`; `plan-builder.ts:186-188` | 200; Chat message role `developer` (IR `ConversationRole.Developer`) |
| `message-role-system` | `:190-192` | 200; Chat message role `system` |
| `message-refusal` | `:166-173` | Lossy `lossy_refusal_content`; flattened to text block |
| `message-unknown-key` | `:188`, `:30` | 400 `unsupported_responses_field` |
| `image-data-url` | `:107-132`, `:116-119` | 200; `image_url` http(s) or `data:` URL required; detail `low`/`high`/`auto` carried, absent omitted |
| `image-http-url` | `:116-119` | 200; HTTP(S) URL forwarded as `image_url` (bridge does not run the native remote-image rejection; capability `vision` checked) |
| `image-file-id` | `:112-115` | 400 `unsupported_input_file`: `...file_id cannot be resolved by the Chat bridge.` |
| `image-bad-url` | `:117-119` | 400 `unsupported_input_image`: `...image_url must be an HTTP(S) or data URL.` |
| `image-detail-carried` | `:120-123` | 200; `detail` `low`/`high`/`auto` carried on Chat `image_url.detail`; absent omitted |
| `image-detail-original-400` | `:120-123` | 400 `unsupported_image_detail`: `...detail=original is not supported by Chat.` (the 0008 validator accepts `original`; the bridge translator rejects it) |
| `image-breakpoint` | `:85-105`, `:124` | `prompt_cache_breakpoint` with `mode:"explicit"` -> Lossy `lossy_prompt_cache_breakpoint`; unknown keys/modes 400 `unsupported_responses_field` |
| `image-breakpoint-bad-mode` | `:97-99` | 400 `unsupported_responses_field`: `...prompt_cache_breakpoint.mode must be explicit.` |
| `input-file` | `:177-178` | 400 `unsupported_input_file`: `...file attachments are not supported by the Chat bridge.` |
| `content-unknown-type` | `:179` | 0008 validator 400 `invalid_request_error` (own 0010a fixture); translator row `NotApplicable` |
| `item-unknown-type` | `:405-407` | 400 `unsupported_hosted_tool`: `Input item type <t> cannot be represented by Chat Completions.` |
| `function-call` | `:224-262`, `:385-387` | 200; assistant `tool_calls` with alias name and raw arguments string (`ArgumentsText`) |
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
| `reasoning-summary-invalid` | `:333-345` | 0008 validator 400 (`ValidateReasoningSummaryItem`) for shape failures (own 0010a fixture); translator row `NotApplicable` |
| `compaction` | `:400-402` | 400 `unsupported_responses_compaction`: `Compaction history cannot be replayed through Chat Completions.` |
| `item-reference` | `:403-404` | 400 `unsupported_responses_state`: `item_reference requires server-side Responses state and is not resolvable by Chat.` (the bridge does not run native op 5) |
| `instructions-string` | `:349`, `:479-481` | 200; leading system message with the instructions text |
| `instructions-empty` | `:479-481` | 200; leading system message `content:""` |
| `unresolved-calls-at-end` | `:552-554` | 400 `invalid_function_call_history`: `The request ended with unresolved function calls.` |
| `message-before-parallel` | `:504-507` | 400 `invalid_function_call_history`: `A message appeared before all parallel tool calls were resolved.` |
| `new-call-before-batch` | `:512-515` | 400 `invalid_function_call_history`: `A new tool call appeared before the prior parallel batch was resolved.` |
| `parallel-batch-roundtrip` | `:486-501` | 200; two consecutive calls -> one assistant message with two `tool_calls`; results -> two tool messages in order |
| `tool-result-ordering` | `:503-550` | 200; text before/after tool outputs splits into user/tool/user messages in the reference order |
| `unsupported-message-role` | `:190-191`; 0008 validator `MessageRoles` | 0008 validator 400 `invalid_request_error` (own 0010a fixture); translator row `NotApplicable` |

**R3 - tools and tool_choice** (`responses-to-chat-tools.ts:23-424`; one case each):

| Case | Reference | Outcome |
|---|---|---|
| `tools-absent` | `:147-149` | 200; Chat `tools` omitted |
| `function-tool` | `:158-193` | 200; `{type:"function",function:{name:<alias>,description?,parameters}}` |
| `function-tool-strict-omitted` | `:176-182` | Lossy `lossy_function_tool_strict_omitted`; Chat tool has no `strict` key |
| `function-tool-strict-true` | `:166-175`, `:400-424` | 200 (when `structured_outputs`); Chat `function.strict:true` (IR `StrictCarried`) |
| `function-tool-strict-false` | same | 200; Chat `function.strict:false` |
| `function-tool-parameters-absent-default` | `:129-131` | 200; schema `{type:"object",properties:{}}` |
| `function-tool-schema-verbatim` | `:125-137` | 200; caller `parameters` kept verbatim, the 13 native annotations are **not** stripped (no native `responses_tool_normalize` on the bridge) |
| `function-tool-description` | `:162-165` | 0008 validator 400 for a non-string description (own 0010a fixture); translator row `NotApplicable` |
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
| `invalid-tool-schema` | `:133,153,168`; 0008 validator `OpenAiResponsesRequestValidator.Tools.cs` | 0008 validator 400 `invalid_request_error` for a non-object schema (own 0010a fixture); translator row `NotApplicable` |

**Chat body and headers.** The bridge's Chat request is the reference CAPI plan output (`plan-builder.ts:303-348`)
plus `addCapiOnlyFields`/applyStrictToPlan (`responses-to-chat.ts:245-272`), encoded by the IR-driven
`CopilotChatRequestEncoder` (scope B): `model` resolved; `messages` serialized exactly as CAPI (`plan-builder.ts:49-199`;
tool results are `role:"tool"`, assistant `phase` when set, assistant `tool_calls` with `{id,type:"function",function:
{name:<alias>,arguments:<raw string>}}`); `max_completion_tokens`; `stream` only when non-null;
`temperature`/`top_p` only when non-null; `user` only when non-null; `tools` only when declared (with `strict` when
set); `tool_choice` only when resolved; `parallel_tool_calls` when set; `response_format` when `text.format` resolved;
`reasoning_effort` when effort present; `stream_options:{include_usage:true}` when `stream:true`;
`copilot_cache_control:{type:"ephemeral"}` on the first system/developer message, the last tool and the last non-user
message (`plan-builder.ts:255-285`). Headers are `CopilotChatRequestShaping.Headers`
(`InitiatorResolution.BuildChatHeaders`): initiator from the posted turns (`inferInitiator` = any assistant/tool ->
`agent`) with the client interaction-type override, `X-Interaction-Type` defaulted
(`conversation-agent`/`conversation-user`), `X-Interaction-Id` client header or new UUID,
`X-Agent-Task-Id`/`X-Parent-Agent-Id`/`X-Client-Session-Id`/`X-Client-Machine-Id` when non-empty,
`copilot-vision-request:true` when any message or tool-output content has an image (`plan-builder.ts:333-335`,
`request-context.ts:56-72`; canonical-ir.md section 5). Effects: one `lossy_<kind>` string per recorded issue
(the issue kinds above: `lossy_client_metadata_omitted`, `lossy_prompt_cache_key`, `lossy_stream_obfuscation`,
`lossy_reasoning_summary`, `lossy_reasoning_include`, `lossy_text_verbosity`, `lossy_response_item_metadata`,
`lossy_message_phase`, `lossy_prompt_cache_breakpoint`, `lossy_refusal_content`,
`lossy_reasoning_omitted_from_prompt`, `lossy_function_tool_strict_omitted`, `lossy_custom_tool_grammar`) and
`responses.reasoning_effort_lowered` on clamping. The reference's aggregate `responses.chat_translation_lossy` counter
(`handler.ts:73-76`) is not a second effect. The reference oracle `.oracle.json` for the Chat request carries
`max_tokens` (ghc-proxy's CAPI `plan-builder`), while the 0010a `.out.chat.json` carries `max_completion_tokens`; the
fixture comparator normalizes the key per delta `chat-token-field` (scope A) and the probe manifest records it.

### D. Responses -> Chat bridge: response and stream mapping

The bridge's output is the reference `ChatToResponsesStreamTranslator` (`chat-to-responses.ts:70-766`) fed by either a
non-stream Chat result (`translateChatToResponses`, `:49-68`) or Chat SSE chunks through the strategy
(`chat-completions.ts:11-57`). In ghcp the Chat upstream is decoded by `CopilotChatWire` (client-neutral; strict
bridge decode entry for wire-shape failures, scope B) into IR `ConversationResponse`/`ConversationStreamEvent`, and
`OpenAiResponsesResponseEncoder`/`OpenAiResponsesStreamEncoder` emit the Responses contract using the
`OpenAiResponsesBridgeContext`. Wire-shape failures arrive as `ProxyError(TranslationFailure, 502, message, Code:<kind>)`
or a `StreamFailed` event; the Responses encoder maps a failed non-stream decode to HTTP 502
(`type:"translation_error"` with `code`, no `param`, `ErrorDialect` OpenAI) and a stream `StreamFailed` to the `error` +
`response.failed` sequence below. Request/choice-dependent validation (`tool_choice`, `parallel_tool_calls`, tool map
and alias reverse map, unknown tool, missing identity, custom-tool wrapper, apply_patch reverse map) is performed by
the Responses encoders against the bridge context; `maxOutputTokens` for the output character limit is the effective
Chat request `max_completion_tokens ?? max_tokens` including the catalog default (e.g. catalogue `limits.max_output_tokens`
32000 -> `min(2_000_000, max(16_384, 32000*16)) = 512_000` chars; absent limit -> 2,000,000).

**Non-stream response rows** (`ResponsesToChatResponse`, 49 cases; exact output compared to the reference oracle after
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
| `usage-invalid` | `:141-162` | non-object usage/details or non-finite token -> 502 `invalid_upstream_usage` / `invalid_<field>` (one family row) |
| `upstream-error-chunk` | `protocol.ts:121-136`, `:172-174` | `type:"error"` or an `error` key in the result -> 502 `upstream_chat_error` with sanitized message |
| `missing-choices` | `:176-178` | 502 `missing_upstream_choices`: `Upstream Chat Completions response has no choices array.` |
| `multiple-choices` | `:179-180` | 502 `multiple_upstream_choices` |
| `no-message-or-delta` | `:194-199` | 502 `invalid_upstream_choice` |
| `conflicting-message-and-delta` | `:198-199` | 502 `conflicting_upstream_choice` |
| `conflicting-phase` | `:284-294` | 502 `conflicting_upstream_phase` |
| `envelope-echo` | `protocol.ts:419-456` | `id` `resp_<24hex>`, `object:"response"`, `created_at` from `created` or clock, `model`; echo of `previous_response_id`, `conversation`, `instructions`, `metadata`, `parallel_tool_calls ?? true`, `temperature ?? null`, `tool_choice ?? "auto"`, `tools ?? []`, `top_p ?? null`, `truncation ?? null`, `store ?? null`, `user ?? null`, `service_tier ?? null`; `error`/`incomplete_details` as mapped |
| `failed-finish-envelope-502-translation-error` | `chat-completions.ts:39`, `error.ts:131-140` | non-stream failed result -> HTTP 502 `{error:{message,type:"translation_error",code}}` (no `param`); `ErrorDialect` uses `translation_error` for a 502 `TranslationFailure` carrying a code (scope B) |
| `apply-patch-reverse-map` | `:240-244`, `:374-385` | `{type:"function",name:"apply_patch"}` upstream call maps to a custom tool item when the declared custom tool is `apply_patch` |
| `canonical-name-unique-match` | `:454-469` | upstream name matching exactly one tool's canonical name (no alias hit) resolves; two matches -> unknown tool |
| `unknown-tool` | `:448-451` | 502 `unknown_upstream_tool` |
| `missing-finish-reason` | `:248-259` | non-stream result without `finish_reason` (absent or null) -> 502 `missing_finish_reason`: `Upstream Chat Completions response omitted finish_reason.` |
| `invalid-finish-reason` | `:261-262` | non-string or empty `finish_reason` -> 502 `invalid_finish_reason` |
| `invalid-upstream-content` | `:304-311` | `content` neither string nor array, or an element not an object -> 502 `invalid_upstream_content` |
| `unsupported-upstream-content` | `:312-317` | content part not `{type:"text",text:string}` or `{type:"refusal",refusal:string}` -> 502 `unsupported_upstream_content` |
| `invalid-upstream-refusal` | `:325` | non-string `refusal` -> 502 `invalid_upstream_refusal` |
| `invalid-upstream-tool-calls` | `:374-375` | non-array `tool_calls` -> 502 `invalid_upstream_tool_calls` |
| `invalid-upstream-tool-call` | `:378-411` | element not an object, invalid index, or invalid `function` object -> 502 `invalid_upstream_tool_call` |
| `conflicting-upstream-tool-call` | `:385-416` | duplicate index/id, conflicting id/name, or changed index -> 502 `conflicting_upstream_tool_call` |
| `invalid-upstream-message` | `:212-216` | non-stream `message` is not an object -> 502 `invalid_upstream_message` |
| `malformed-upstream-json` | `chat-completions.ts:39`; scope B Chat decode | non-stream upstream Chat body not valid JSON -> 502 `translation_error`, `code:"invalid_upstream_response"` (Chat decode failure mapped by `ProxyErrorBody.TypeFor`) |

**Stream rows** (`ResponsesToChatStream`, 46 cases; ordered event list per oracle, no `id:` line, no `[DONE]`):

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
| `output-char-limit` | `:43-45,106-109,438-442`; `chat-completions.ts:18` | exceeding `min(2_000_000, max(16_384, outputTokens*16))` where `outputTokens` is the effective Chat request `max_completion_tokens ?? max_tokens` including the catalog default (absent/non-finite -> 2,000,000); absent-key fixture with catalogue 32000 -> 512,000 chars; error `upstream_output_too_large`: `Upstream Chat Completions exceeded the buffered output limit.` |
| `tool-lane-limit` | `:46,387-388` | more than 1024 lanes -> `upstream_output_too_large`: `Upstream Chat Completions returned too many tool calls.` |
| `sequence-number-monotonic` | `:736-744` | every emitted event carries `sequence_number` from 0 increasing by 1; all events in one stream share the counter |
| `stream-request-with-message-chunk` | `:201-205` | a `message` choice on a `stream:true` request -> `conflicting_upstream_mode` |
| `empty-data-chunk` | `chat-completions.ts:50-52` | empty `chunk.data` ignored; `[DONE]` handled before JSON parse |
| `choices-empty-before-finish` | `:187-188` | `choices:[]` chunk produces no `created` yet and updates envelope/usage |
| `live-reasoning-issue-once` | `:355-368` | reasoning field in a delta triggers the single lossy issue exactly like non-stream |
| `tool-lane-buffers-args-until-id-name` | `:370-436`, `:471-497` | argument fragments before id/name are buffered in the lane and flushed as deltas once the lane opens; function lanes only, custom lanes hold until close |
| `finish-length-incomplete-stream` | `:566-639`, `protocol.ts:181-182` | a stream ending with `finish_reason:"length"` emits `response.incomplete` with `incomplete_details:{reason:"max_output_tokens"}` |
| `finish-content-filter-incomplete-stream` | `:566-639`, `protocol.ts:183-184` | `finish_reason:"content_filter"` stream emits `response.incomplete` with `incomplete_details:{reason:"content_filter"}` |
| `invalid-upstream-delta` | `:212-216` | delta payload not an object -> `invalid_upstream_delta` |
| `invalid-finish-reason-stream` | `:261-262` | non-string or empty `finish_reason` -> `invalid_finish_reason` |
| `invalid-upstream-content-stream` | `:304-311` | `content` neither string nor array, or non-object element -> `invalid_upstream_content` |
| `unsupported-upstream-content-stream` | `:312-317` | unsupported content part -> `unsupported_upstream_content` |
| `invalid-upstream-refusal-stream` | `:325` | non-string `refusal` -> `invalid_upstream_refusal` |
| `invalid-upstream-tool-calls-stream` | `:374-375` | non-array `tool_calls` -> `invalid_upstream_tool_calls` |
| `invalid-upstream-tool-call-stream` | `:378-411` | invalid tool-call element/index/function -> `invalid_upstream_tool_call` |
| `conflicting-upstream-tool-call-stream` | `:385-416` | duplicate index/id or conflicting id/name -> `conflicting_upstream_tool_call` |

**Error-flow rule.** Request-side bridge failures (`failResponsesBridge`) are HTTP 400
`{error:{message,type:"translation_error",code:<kind>}}` with no `param` (`error.ts:131-140`);
`store !== false` is the one `invalid_request_error` with `param:"store"` (`handler.ts:61-65`). Response-side failures
are as the tables above (non-stream 502 `translation_error` + code; stream `error` then `response.failed`). Client
abort never synthesizes frames (`execution-strategy.ts:84-95`; `chat-completions.ts:42-45,55`); a Host case pins that
the upstream request is cancelled and no frame is emitted after the abort. No frame is dropped silently: a failure
that cannot be represented is a pinned `error`/`response.failed` pair, and a skipped advisory field is one counted
effect row above.

### G. Design-doc and harness-adjacent edits

- **canonical-ir.md**: section 1 combinations served (`ghcp 6 of 9`: messages -> the three wires, chat -> chat,
  responses -> responses + the opt-in Responses -> Chat bridge; the three remaining cells are 0010b); section 2 adapter
  table/count sentence (3 + 3 entry points unchanged; name the new `OpenAiResponsesProtocol` decoder/response
  encoders and the Chat wire strict decode entry); section 3 IR additions of scope B and the `ProxyErrorBody.TypeFor`
  rule; section 4 selection (the Responses bridge step and `responsesChatCompletionsFallback`, the bridge intent and
  `store` rule; the deprecated table's Responses `prompt_cache_retention` row and `prompt` row carve out the
  translated Responses cells' pre-dispatch 400); section 5 `CopilotChatRequestEncoder` IR-driven fields
  (`response_format`, `parallel_tool_calls`, `phase`, `StrictCarried`), `OpenAiResponsesProtocol` decoder/encoders,
  `messages-responses-pending` remains removed by 0009; section 6 stream pipeline (Responses client stream encoder,
  Chat SSE refusal/phase, strict Chat decode entry, `error` + `response.failed` failure rule); section 7 fixture
  roots and the bridge row rule (R1/R2/R3 tables parsed, one fixture per row).
- **parity-matrix.md**: rows 89-90 (row 89 bridge goal cell `0010a`; row 90 Chat cross-wire cells goal cell `0010b`);
  the status-code table's model-without-`/responses` row (default 400, bridge when `responsesChatCompletionsFallback`
  is true; Messages-only remains 400 until 0010b); the Status-code parity table row `Translation failure` (`:50`): keep
  the binding wording and carve out the bridge's non-stream response failure (`502 translation_error` with `code`, no
  `param`, scope B `TypeFor` rule) while every other client/wire keeps `502 error` with no `code`; delta
  `overload-fallback-cross-wire-pending` wording (scope A one-rule text); delta `chat-token-field` wording (bridge
  mapping + oracle comparator normalization); delta `deprecated-dropped` and the canonical-ir Responses
  `prompt_cache_retention`/`prompt` rows carve out the translated Responses cells' 400; Config table row for
  `responsesChatCompletionsFallback` (config.json key, default false, applied); deleted shims table unchanged (its
  `applyChatCompletionsTokenParam` row already names the bridge).
- **slice-map.md** and `.harness/slice-dependencies.txt`: new edges the compiler needs (`OpenAiResponsesProtocol` ->
  `ModelResolution` for the decoder's `ModelProfile`, `OpenAiResponsesProtocol` -> `WireSelection`/`CopilotChatWire`
  only if its bridge policy reads `SemanticFieldList`; `CopilotChatWire` -> nothing new that a slice edge is needed
  for); no new slice, no new adapter count, `GenerativePipeline` row records the bridge cell.
- **design.md**: the 0010a goal-table cell stays `Provisional` in the activation commit (the lifecycle check compares
  the table with the goal file and the frozen set); the implementation PR sets `Status:` to `Done` first and the cell
  to `Done` at merge, together with the evidence entries.

### H. Pins moved and harness-restraint boundaries

- **0007a union fixture.** `Fixtures/AnthropicToChat/ir-union-members.json` and `AnthropicToChatStreamUnionTests`
  gain `RefusalPart`, `RefusalDelta`, `PhaseChanged` (regenerated with `source-literal-guard --write-unions`);
  `AnthropicToMessages` 0007a bytes stay identical (no 0007a fixture upstream Chat message carries `refusal`/`phase`).
  No 0007a evidence, threshold or self-test constant is edited.
- **0008 and 0012 pins stay green with no edit.** `Fixtures/CopilotResponsesWire/messages-only.*` (Responses on a
  messages-only model) still expects 400 because 0010a has no `crossWireReach` branch; `ResponsesParityTests` and
  `WireSelectorTests` keep their current assertions; the 0012 overload oracle and `OverloadFallbackEligibilityTests`
  keep their current assertions because the passthrough fallback rule is unchanged.
- **0009 evidence untouched.** 0010a does not edit 0009's probes, fixture manifest, thresholds, `CopilotResponsesWire`
  code or self-test constants. The 0009 contract surface is consumed as named in Prerequisites; 0010b edits the two
  0009 request-encoder lines it needs.
- **Naming-guard roots.** `NamingGuard.fs` `crossSliceFixtures` gains
  `tests/Ghcp.CodecTests/Fixtures/ResponsesChatBridge` and `tests/Ghcp.HostTests/Fixtures/ResponsesChatBridge`
  (`NamingGuard.fs:245-251`; `CrossWire` belongs to 0010b).
- **Harness data edits:** `HostTestTimeoutPolicyTests.OtherChangedTests` gains `ResponsesChatBridgeParityTests`;
  `GhcpConfigKeyRegistry.cs` owner string `"0010"` -> `"0010a"` and `AppliedInThisBuild: true` (product); `ci.yml`
  gains the 0010a `trx-counts --capture` step; `SmokeChat.fs` gains the 0010a smoke case with its own
  `docs/evidence/0010a-responses-chat-bridge/smoke-expected.json` (no 0007a/0009 smoke file edited).
  `SourceRules.fs`/`Plants.fs` are unchanged (adapter count already six after 0009). No new package.
- **Mock pin (test-only infrastructure):** `tools/Ghcp.MockUpstream/MockEndpointMap.cs` gains model-keyed scenario
  selection on `/chat/completions` so the bridge Host/smoke `claude-sonnet-5` request gets its scripted Chat result
  (the pattern of `MockEndpointMap.Responses.cs:57-62`); no new endpoint; existing S1/S2/S3 scripts stay the default.

### I. Fixtures, oracles, probes, smoke and mock

- **Fixture roots.** `tests/Ghcp.CodecTests/Fixtures/ResponsesChatBridge/` (request/response/stream/oracle fixtures
  and `selection.oracle.json`; first-level root added to `crossSliceFixtures` because it spans a protocol pair):
  `<case>.{in,oracle,out.chat,meta}.json` for requests (`.error.json` for 400 rows, `.effects.json` for lossy rows),
  `response/<case>.{upstream,oracle,client,meta}.json` and `stream/<case>.{upstream.sse,oracle.sse,client.sse,meta.json}`
  for returns, and `matrix-rows.oracle.json` claimed by the probe manifest. Host fixtures live in
  `tests/Ghcp.HostTests/Fixtures/ResponsesChatBridge/` (request/upstream/oracle/expected pairs for the new Host route
  cases).
- **Oracle generation.** Probe `docs/evidence/0010a-responses-chat-bridge/probes/generate-responses-bridge.ts` runs
  ghc-proxy at the pinned commit (`run.ghcProxy`, refusing to write unless `ghcProxyCommit`/`ghcProxyClean` match)
  through Bun 1.4.5 and drives the strategy (`createResponsesViaChatCompletionsStrategy` in `runStrategy`'s stream path,
  `execution-strategy.ts:68-95`; `translateResponsesToChat` with the route's `reasoningEffortResolver` and
  `supportedEfforts` from `strategy-registry.ts`, as 0009 does) so request, non-stream response and stream oracles
  reproduce the route. Generated ids (`resp_`, `msg_`, `fc_`, `ctc_`) and `created_at` are normalized in fixture
  generation and in the test comparator (deterministic placeholders; `TimeProvider`/`IResponsesIdSource` injected);
  the manifest records the normalization rule and the `chat-token-field` key normalization for the request oracle.
  If an oracle disagrees with a table row, the oracle wins and the row is corrected in the same PR.
  `parse-bridge-tables.ts` (mdast + GFM) reads this file's R1/R2/R3 tables, the 3 x 3 table and the threshold table
  and writes `probes/matrix-rows.oracle.json`, `probes/count-thresholds.oracle.json`, `probes/mutation-plan.json`
  (with `parse-mutation-plan.ts`); `check-generators.ts` verifies the probe import closure (generators reach pinned
  `ghc-proxy/src/`, parsers declare mdast/GFM inputs, neither imports a harness or Kernel module). Probes live only
  under 0010a's own probe root; 0010a C# tests own a private `EvidenceRoot` constant and never read 0007a/0009
  provenance constants. **`oracle-regen --check` is not run for 0010a**: `OracleRegen.fs:11,67-76` hard-codes the
  0007a probes and rewrites 0007a's `regenerate.json`, and 0010a must not edit `OracleRegen.fs` or 0007a evidence.
  The generators are checked by `check-generators.ts`, the probe manifests and `ResponsesChatBridgeProvenanceTests`.
- **Smoke.** `SmokeChat.fs` gains one 0010a case on every tier-1 RID the matrix runs: `responses-chat-bridge` (a
  Responses request for the chat-only mock model `claude-sonnet-5` with a temporary `GHCP_HOME/config.json` carrying
  `{"responsesChatCompletionsFallback":true}`, captured at `/chat/completions`, ordered Responses client events).
  `docs/evidence/0010a-responses-chat-bridge/smoke-expected.json` lists that name; `smoke-expected.json` for
  0007a/0009 is not edited.
- **Mock.** No new endpoint; model-keyed scenario selection for `/chat/completions` (section H) when the model is
  `claude-sonnet-5`; existing S1/S2/S3 fixtures stay the default.

### J. Evidence and harness tooling (0012/0009 precedent)

- No harness migration: `CaseResults.fs`, `EvidenceClauses.fs`, `OracleRegen.fs`, `TrxCounters.fs` and
  `SourceLiteralGuard.fs` logic is untouched; no `--goal` parameter; no `evidence-clauses` receipt used or edited.
- 0010a's own probe root and `EvidenceRoot` constant; probes as in section I; `count-thresholds.json` and
  `matrix-rows.oracle.json` generated from this file; `parse-mutation-plan.ts` generates `mutation-plan.json`.
- `ci.yml` gains one tier-1 step after the 0009 capture step:
  `dotnet fsi build.fsx trx-counts --capture --trx artifacts/counts/0010a --thresholds docs/evidence/0010a-responses-chat-bridge/count-thresholds.json`
  with `GHCP_CI_CODE_COMMIT` like its neighbours. The existing `filtered-counts-*` upload takes `artifacts/counts/`.
- Evidence: `docs/evidence/0010a-responses-chat-bridge.md` + directory in the 0002e/0002c layout (mutations, probes,
  base-red artifacts, `count-thresholds.json`, `gate.json`, `selftest.json`, `smoke-expected.json`); `evidence-guard`
  passes; at merge the squash title is `feat: Goal 0010a Responses to Chat bridge (#N)`, `Done` becomes the first word
  of `Status:` and the design.md cell, and `0010a-responses-chat-bridge` is appended to `.harness/evidence-frozen.txt`.

## Done when

**Shared clauses.** Every item below uses these clauses.

> **Counts (R-COUNTS).** Counts come from TRX, never from console text.
> - One `ci.yml` tier-1 step, after the 0009 capture step:
>   `dotnet fsi build.fsx trx-counts --capture --trx artifacts/counts/0010a --thresholds docs/evidence/0010a-responses-chat-bridge/count-thresholds.json`.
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
> - `parse-bridge-tables.ts` also writes `probes/matrix-rows.oracle.json` from R1, R2, R3 and the 3 x 3 table.
>   `ResponsesChatBridgeMatrixCoverageTests` asserts each table's row count (R1 56, R2 53, R3 41; the 3 x 3 table 9)
>   and that every row has exactly one fixture whose `meta.matrixRow` names it, with no fixture naming a row outside
>   the oracle; validator-first rows point at their own 0010a fixture.
>
> **Self-test results (R-SELFTEST).** For each named case `N`, `dotnet fsi build.fsx self-test --filter N --json
> <path>` exits 0 and the JSON parses (STJ) to `{schema:1, cases:[…]}` with exactly one case named `N` and
> `passed = true` (registered: `--filter N` matches exactly one; `self-test --list-expected` reads 0007a's
> `selftest-expected.json` and is not used and must not list 0010a names). A filter matching zero cases exits 1 and
> writes `cases: []` (proved by `cli.zero-match-filter`). Console text is never parsed; no `selftest-expected.json` is
> added for 0010a. The `deprecated-field-guard.fail-fixture` case plants at `.harness/fixtures/deprecated-field-guard/fail-fixture`
> (`SelfTest.fs:27-28,617-623`), not in the repository fixture tree; the bridge fixture scan is proved by the gate's
> `deprecated-field-guard` check over `Repo.treeFiles` (including the new `.out.chat.json` files) instead.
>
> **Behavior must-fail.** Against the 0010a base commit (the 0009 merge commit on `main`; PR #34 is unmerged at
> contract authoring, head `14e274ff`; the activation records the merge SHA), as commands whose judgement is a TRX
> (`XDocument`) or a smoke JSON artifact (STJ), never a guard's findings-only console text and never a docs-only change:
> - Codec zero-match/base-red commands (`--results-directory artifacts/0010a/base`, `--report-trx
>   --report-trx-filename base-<suite>.trx`): `/*/*/ThreeByThreeMatrix*/*` exits 8 on the base (no TRX, or
>   `Counters/@total = 0`); head exits 0 with `@total = 18`, `@failed = 0`; `/*/*/BridgeSelectionConfig*/*` base exit 8 /
>   head `@total = 5`; `/*/*/ResponsesToChatRequest*/*` base exit 8 / head `@total = 150`;
>   `/*/*/ResponsesToChatResponse*/*` base exit 8 / head `@total = 49`; `/*/*/ResponsesToChatStream*/*` base exit 8 /
>   head `@total = 46`; `/*/*/ResponsesChatBridgeProvenance*/*` base exit 8 / head `@passed = 3`.
>   Commands run on each tree as `dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -c Release --
>   --treenode-filter "<filter>" --report-trx --report-trx-filename base-<suite>.trx --results-directory artifacts/0010a/base`.
> - **Behavior on the base (copied head tests).** No head Host test is copied onto the base: every bridge Host case
>   enables `responsesChatCompletionsFallback` through a head-only `HostFixture.StartAsync` parameter /
>   `GhcpRuntimeOptions` property; copying `HostFixture.cs` onto the base would reference that missing property and
>   fail to compile, and the default-config behavior is identical (bridge off: 400) on base and head, so no
>   default-config Host case can go red. The executable base-red behaviour proof for 0010a is the codec zero-match
>   filters above plus the smoke JSON below; the head-side Host proof is `ResponsesChatBridgeParity` (12 cases,
>   `@failed = 0`).
> - **JSON artifact red (smoke).** `dotnet fsi build.fsx smoke --no-publish --json artifacts/0010a/smoke.json` (after
>   `publish` on each tree; the base command runs the base smoke script, the head command the head script): the base
>   JSON has no `responses-chat-bridge` entry (the judge requires that name with `status = "pass"`, STJ); the head
>   JSON has it at `pass` and no `fail` entry. The named case list comes from
>   `docs/evidence/0010a-responses-chat-bridge/smoke-expected.json`; 0007a/0009 smoke files are not edited.
> - **Local TRX read.** The same commands on the head write TRX under `artifacts/0010a/head/`; the evidence records the
>   parsed `Counters` rows, never console text. Environment for every local run: `NuGetAudit=false`, `CI` unset,
>   `DOTNET_CLI_TELEMETRY_OPTOUT=1`, `TESTINGPLATFORM_TELEMETRY_OPTOUT=1`.

1. **Gate and CI.**
   - `dotnet fsi build.fsx gate --json artifacts/0010a/gate.json` exits 0 and every `checks[].status` is `PASS`
     (`Gate.fs:117-121,406`); `guards` includes `source-literal-guard`, `deprecated-field-guard`, `evidence-guard`,
     `loc-guard`, `naming-guard`, `slice-deps-guard`, `platform-guard`. Hand-written files stay <= 1,000 lines;
     `.harness/loc-ratchet.txt` gains no path and no ratcheted file grows past 800.
   - `artifacts/source-literal-guard.json` has `Rules[Id="adapter-count"].Matches = 0`, no `adapter-count` finding,
     `unbound` 0, `empty-scope` 0, generator diagnostics 0, and no new `test-timeout` finding (every new test carries
     `[Timeout(10_000)]`; `HostTestTimeoutPolicyTests.OtherChangedTests` includes `ResponsesChatBridgeParityTests`).
   - Zero IL2xxx/IL3xxx warnings on `publish` and `test --aot`; no new package, so
     `HarnessBaselineTests.AddedPackagesAreAllowedAndDocumented` short-circuits and no `allowed-packages.json` exists.
   - `deprecated-field-guard` passes over every new `.out.chat.json` bridge fixture and the smoke captures
     (`max_completion_tokens`, never `max_tokens`; no fixture carries `generate_summary` on the upstream side;
     `prompt_cache_retention` is a pre-dispatch 400 so never upstream); the guard's scanned-file count includes the new
     `.out.chat.json` files and no `DEPRECATED.listed-field` finding names a 0010a fixture.
   - `evidence-guard` passes over `docs/evidence/0010a-responses-chat-bridge.md` and its directory.
   - Every job `ci.yml` defines on the final head is `conclusion` `success`: `guards`, `tier1` win-x64 and linux-x64
     (`gate --group build`, `scan-host`, `publish`, `dependency-guard --binaries`, `gate --group tests --no-publish`,
     the 0007a/0012/0007c/0007d/0009/0010a capture steps, the two `self-test --filter` steps, `bench micro --job dry`,
     smoke), `egress-deny`; `tier2` runs with `continue-on-error: true` and is not a pass condition. osx-arm64 joins
     if that leg is back on main at merge. Read with `gh run view <id> --json jobs,conclusion`; egress violations 0.
2. **R-SELFTEST cases at `pass`** (literal list; each name is registered — `self-test --filter N` matches exactly one;
   no new self-test case and no renamed case):
   - `source-literal-guard.clean` — scans the whole `src/` tree with the new codecs; any compile/bind error or a
     banned literal fires (the 0009 plant's six adapters included);
   - `source-literal-guard.adapter-count` — the plant still expects six adapter pairs; removing either Responses
     adapter or adding a duplicate fires (0010a adds no adapter pair);
   - `adapter-count.second-adapter` — the duplicate at `CopilotChatWire` yields exactly one finding;
   - `trx-counts.provenance` and `trx-counts.incomplete` — the rules R-COUNTS consumes;
   - `cli.zero-match-filter` — zero-match exit 1 / test exit 8 rule R-SELFTEST consumes;
   - `deprecated-field-guard.fail-fixture` — a fixture carrying a listed field fires `DEPRECATED.listed-field` (the
     `.harness/fixtures/deprecated-field-guard/fail-fixture` plant; the bridge fixture scan is proved by the gate's
     `deprecated-field-guard` check in item 1, not by this case).
3. **Filtered counts (R-COUNTS; every suite CodecTests unless marked)** — the table `parse-bridge-tables.ts` parses:

   | Class | Project | Threshold | Composition |
   |---|---|---|---|
   | `ThreeByThreeMatrix` | `Ghcp.CodecTests` | 18 | the nine cells of scope A, minimal and tool-calling each; `responses-chat-*` asserts the default rejection and the enabled bridge selection; the six cases for `chat-messages-*`, `chat-responses-*` and `responses-messages-*` pin the 0010a state (0010b updates them) |
   | `BridgeSelectionConfig` | `Ghcp.CodecTests` | 5 | `defaults`, `fallback-on-chat-only-served`, `fallback-on-chat-and-messages-served`, `fallback-on-no-supported-endpoint-400`, `fallback-on-responses-capable-passthrough` |
   | `ResponsesToChatRequest` | `Ghcp.CodecTests` | 150 | R1 56 payload/scalar rows + R2 53 input/turn rows + R3 41 tool/choice rows, one case and one fixture per row |
   | `ResponsesToChatResponse` | `Ghcp.CodecTests` | 49 | the 49 non-stream bridge rows listed in scope D |
   | `ResponsesToChatStream` | `Ghcp.CodecTests` | 46 | the 46 stream bridge rows listed in scope D |
   | `ResponsesChatBridgeProvenance` | `Ghcp.CodecTests` | 3 | fixture manifest; probes manifest; `matrix-rows.oracle.json`/`count-thresholds.oracle.json` claimed by the probe manifests with matching sha256 and `ghcProxyCommit = ee0b3d5…`, `ghcProxyClean = true` — committed files only |
   | `ResponsesChatBridgeThresholds` | `Ghcp.CodecTests` | 1 | committed thresholds equal the parsed contract |
   | `ResponsesChatBridgeMutationPlan` | `Ghcp.CodecTests` | 1 | every mutation row has an id and `caught` |
   | `ResponsesChatBridgeMatrixCoverage` | `Ghcp.CodecTests` | 3 | R1 56 rows, R2 53 rows, R3 41 rows each with a fixture-to-row bijection; the 3 x 3 table 9 rows in the first case |
   | `ResponsesChatBridgeParity` | `Ghcp.HostTests` | 12 | bridge minimal 200 + captured body, tool-calling 200 + captured body, stream events 200 + captured body, store absent 400 param store + capture count 0, store true 400 param store + capture count 0 (the bridge model is `claude-sonnet-5`, chat-only), flag-off 400 on `claude-sonnet-5` + capture count 0, `input_tokens` stays 400, upstream error frame -> SSE `error`+`response.failed`, non-stream malformed JSON -> 502 `translation_error`, bridge stream client abort cancels upstream with no synthesized frames, same-wire overload fallback for a translated Responses source, different-wire fallback rejected |

   **AOT parity.** The CodecTests `@total` and `@passed` from the JIT TRX equal those from `test --aot` on every
   tier-1 RID the matrix runs. Codec new-suite total: 18 + 5 + 150 + 49 + 46 + 3 + 1 + 1 + 3 = 276; Host new-suite
   total: 12.

4. **Behavior checks behind the counts.**
   - Every R1/R2/R3 row produces its `out.chat.json` (canonical equality after the bridge/Chat encoder + generated
     ids normalized, with the `chat-token-field` key normalization against the oracle), its `error.json` (status,
     dialect, type, code, message, param), or its `effects.json` with the counted `lossy_*` effect; validator-first
     rows assert the 0008 validator's 400 from their own 0010a fixture; the `store` rule is asserted before any
     upstream call (Host capture count 0 on 400).
   - Every `ResponsesToChatResponse`/`Stream` row produces the oracle's response object/event list element for
     element: envelope echo, generated id shapes (normalized), `sequence_number` monotonic, event names,
     `output_index`, content part indices, arguments/refusal/phase fields, terminal status (`response.completed` or
     `response.incomplete` for length/content_filter) and `incomplete_details`, usage details, `error`
     code/message/param, and exactly one `response.failed` per failure with no frames after it.
   - Bridge non-stream 502 uses `translation_error` with `code` (no `param`), streaming uses `error` then
     `response.failed`; a request 400 `translation_error` carries `code` and no `param`, except `store` which is
     `invalid_request_error` with `param:"store"` and `code:"unsupported_responses_state"`.
   - `ResponsesChatBridgeParityTests` asserts upstream path `/chat/completions`, captured body equals the fixture's
     `<case>.out.chat.json`, `X-Initiator`/interaction headers follow the Chat encoder, the `store` 400 leaves capture
     empty, the bridge client abort cancels the upstream exchange without a synthesized frame, and the overload
     fallback target stays on the same wire (same-wire accepted, different wire rejected).
   - `ResponsesChatBridgeProvenanceTests` walks the 0010a fixture roots and claims every file by exactly one manifest
     entry with a matching sha256; probe manifests list inputs/outputs and `check-generators.ts` shows the declared
     import closure.
5. **Test quality (binding).** One mutation id per row below, each `caught`; `not run` <= 10% (at most 1 of 14 rows).

   | Area | Proof tests (inputs) | Mutation each must catch |
   |---|---|---|
   | Bridge selection served | `ThreeByThreeMatrix` `responses-chat-minimal`, `responses-chat-tool`; `BridgeSelectionConfig` `fallback-on-chat-only-served` | `m001`: remove the Responses-client `/chat/completions` bridge branch in `WireSelector.Select` (the cell falls to 400) |
   | `store=false` rule | `ResponsesToChatRequest` `store-absent`, `store-true`; Host `BridgeStoreAbsentReturns400WithStoreParamAndNoCapture` | `m002`: delete the `store !== false` check in the bridge branch |
   | Config switch default | `BridgeSelectionConfig` `defaults` (through `GhcpOptionsResolver`) | `m003`: default `responsesChatCompletionsFallback` to `true` in `GhcpOptionsResolver` (the copy production executes; not the record default) |
   | Streaming bridge events | `ResponsesToChatStream` `first-chunk-created-in-progress`, `sequence-number-monotonic` | `m004`: stop incrementing `sequence_number` in `OpenAiResponsesStreamEncoder` |
   | Request mapping row (phase) | `ResponsesToChatRequest` `message-phase-assistant` | `m005`: drop `ConversationTurn.Phase` when writing the Chat assistant message in `CopilotChatRequestEncoder` |
   | Request mapping row (custom tool wrapper) | `ResponsesToChatRequest` `custom-tool-call` | `m006`: write the raw input string instead of `{"input":...}` as Chat `arguments` in the Responses bridge input mapping |
   | `max_output_tokens` -> `max_completion_tokens` | `ResponsesToChatRequest` `max-output-tokens-value` | `m007`: write `max_tokens` instead of `max_completion_tokens` in `CopilotChatRequestEncoder` |
   | `max_output_tokens` absent default | `ResponsesToChatRequest` `max-output-tokens-absent` | `m008`: omit the catalog `limits.max_output_tokens` default when the key is absent in the bridge input mapping |
   | Bridge response reverse map | `ResponsesToChatResponse` `tool-call-custom` | `m009`: emit a `function_call` item instead of `custom_tool_call` for a custom lane in `OpenAiResponsesResponseEncoder` |
   | Capability check | `ResponsesToChatRequest` `unsupported-structured-output-json-schema` | `m010`: skip the `structured_outputs` capability check in the bridge capability validation |
   | Image detail rejection | `ResponsesToChatRequest` `image-detail-original-400` | `m011`: drop the `unsupported_image_detail` check in the bridge input image mapper (`original` passes through) |
   | Refusal mapping | `ResponsesToChatResponse` `refusal-only` | `m012`: drop `RefusalPart` emission in `OpenAiResponsesResponseEncoder` (the refusal becomes text) |
   | Same-wire overload fallback (translated source) | Host `BridgeFallbackToSameWireChatTargetSucceeds`, `BridgeFallbackToDifferentWireRejected` | `m013`: replace the translated Responses source's same-wire check with the pre-0010 `!target.SupportsEndpoint("/responses")` check in `OverloadFallbackEligibility` |
   | 502 translation-error type | `ResponsesToChatResponse` `failed-finish-envelope-502-translation-error` | `m014`: make `ProxyErrorBody.TypeFor` return `error` for a 5xx `TranslationFailure` with a non-null `Code` |

   **How the table is judged.** `probes/parse-mutation-plan.ts` parses this table and the evidence mutation table with
   mdast + GFM and writes `probes/mutation-plan.json` as `[{area, entry, id, result}]`;
   `ResponsesChatBridgeMutationPlanTests` (STJ, `EvidenceRoot`) asserts every entry has an id and every `result` is
   `caught` (a `not run` needs a stated reason and fails above 10%). There are **14 mutation ids across 14 rows**;
   every mutated path is under `src/` or `.harness/` — never `docs/evidence/` — and each id is exactly one
   `<path>:<line>` change.
6. **Evidence (0002c/0002e layout).** `docs/evidence/0010a-responses-chat-bridge.md` plus its directory;
   `evidence-guard` passes.
   - Mutations, one per id: `<id>.json` (`{schema:2, commit, command, mutation:{path,line,old,new}, restored:{path,line}}`)
     and `<id>.{red,green}.{trx,json}` logs, recorded only on committed SHAs that are ancestors of `HEAD`, one mutation
     per run, the mutated line restored before the green run; mutate the copy production executes. The `Mutation` cell
     carries the exact `<path>:<line>` span; the `Test` cell is the TRX class and display name or `harness:<case>`.
   - Judging artifacts: `gate.json`, `selftest.json`, `count-thresholds.json`, the `filtered-counts-*` contents under
     `artifacts/counts/0010a/<project>/<rid>/`, `artifacts/smoke.json` with the `responses-chat-bridge` row,
     `mutations/`, and `probes/` with its manifests and extracted JSON. The base-red commands' TRX (`artifacts/0010a/base/`)
     live there too (evidence cites the parsed counters; no copied Host TRX is claimed).
   - Design edits of this PR are committed before the evidence-only commits; no pass condition is satisfied by a
     docs-only commit.
   - **Merge.** Squash title `feat: Goal 0010a Responses to Chat bridge (#N)`; `Done` first word of `Status:` and the
     `docs/design.md` cell; `0010a-responses-chat-bridge` appended to `.harness/evidence-frozen.txt`.
7. **Constraints that must hold.** No behavior change on native Chat/Messages/Responses passthrough tiers or on any
   0005/0006/0007a/0008/0009/0012 suite except the 0007a union fixture/test pin of section H: with
   `responsesChatCompletionsFallback=false` the selector and every route behave exactly as before. 0007a Chat bytes
   and 0009 Messages <-> Responses bytes stay byte-identical; no 0009 fixture or effect changes; the bridge's Chat
   request fixtures are `.out.chat.json` with `max_completion_tokens` only. No second Copilot-Chat shaping path (the
   bridge reuses `CopilotChatRequestEncoder`/`CopilotChatPatchPlan` semantics; `CopilotResponsesWire` is not touched
   by 0010a). No new slice, guard, package or adapter pair.
8. **Failure control.**
   - Stop and report before code if the pinned checkout cannot be clean at `ee0b3d56`; if bun 1.4.5 cannot run the
     probes on this host; if PR #34's named 0009 surface is not on `main` after merge; if a reference row cannot be
     reproduced from the oracle without changing 0009's product surface beyond the additions named in sections A/B/H;
     or if any mapping table row needs a codec or IR member not listed in scope B.
   - Stop and report if any existing default-config test, smoke case or bench scenario changes selection with
     `responsesChatCompletionsFallback=false` (the bridge must remain opt-in in 0010a), or if the 0008 `messages-only`
     fixture / 0012 overload oracle are not green without edits.
   - Where the oracle disagrees with a R1-R3/response/stream row, the oracle wins and the row text is corrected in the
     same PR; never loosen an assertion to fit. The alias sort uses `localeCompare` in the reference; fixtures use
     ASCII names where JS collation and ordinal UTF-16 order agree, and any oracle that disagrees wins.
   - macOS leg: pass conditions name the tier-1 RIDs the matrix runs; restoring osx-arm64 is 0024's concern, not a
     failure of this goal.
   - Rows are never thinned to fit the window. If the goal overruns, stop and report what is done and what is left.
9. **Size.** 11.25 h for one agent run; components sum exactly:

   | Work | Hours |
   |---|---|
   | A: `responsesChatCompletionsFallback` key (owner/applied/resolver/options), `WireSelectionOptions`, bridge selector branch, `GenerationOutput.TranslatedResponsesBridge`, runner bridge dispatch, same-wire overload eligibility for the translated Responses source, selection fixtures/tests | 0.75 |
   | B: IR additions (role, refusal part/delta, phase, namespace, `ArgumentsText`, `ParallelToolCalls`, `StrictCarried`, no Kernel echo), `OpenAiResponsesEcho`/`OpenAiResponsesBridgeContext`, `ProxyErrorBody.TypeFor` rule, 0007a union manifest pin, Chat encoder/decoder IR-driven changes and strict bridge decode entry | 1.25 |
   | C: Responses -> Chat request cell (Responses IR decoder, bridge intent/capability checks, R1/R2/R3 150 rows, aliases, tools, turns, response_format, effort, CAPI-equivalent Chat body/headers) | 4.25 |
   | D: Responses -> Chat response/stream cell (strict Chat decode entry, Responses response/stream encoder, event contract, validation, limits, usage, errors, 49 + 46 rows) | 2.75 |
   | G: fixtures, oracle/table/mutation probes, manifests, Host parity, smoke/mock bridge case, R-COUNTS/provenance/threshold/mutation-plan/matrix-coverage tests | 1.25 |
   | H: mutations (14 ids with logs), design edits, CI step, green gate/AOT/smoke, evidence assembly | 0.75 |
   | **Total** | **11.25** |

   Single PR; under the 12 h rule with no waiver. If implementation finds a missing component outside A-D/G/H, stop
   and report rather than add scope silently. 0010b is a separate goal after this merges.

## Out of scope

- **0010b (`goals/0010b-cross-wire-cells.md`).** Chat client -> Responses-only and Messages-only models, Responses
  client -> Messages-only models, the `crossWireReach` key, the selector's cross-wire branches, the Chat client
  decoder/response encoders, the Messages-wire translated tier (`CopilotMessagesRequestEncoder`, response/SSE decoders),
  `ResponsesToMessages`, `ChatToResponses`, `ChatToMessages`, `CrossWireUsage`, the `CopilotResponsesRequestEncoder`
  `parallel_tool_calls`/`strict` edits and the cross-wire smoke/mock/fixture roots.
- **0011 routing policies and cross-wire overload fallback.** `modelRewrites`, `modelReasoningEfforts`,
  `acceptToolReference`, configurable Responses policies (`responsesApiAutoCompactInput`,
  `responsesApiAutoContextManagement`, `responsesApiParameterFilters`, `...ReplaceDefault`,
  `responsesApiContextManagementModels`), D5 scope unification for Chat/Responses and cross-wire overload fallback.
  `overload-fallback-cross-wire-pending` stays until 0011.
- **0015 emulator state.** `store:true`, `conversation`, `previous_response_id`, `item_reference` resolution,
  resource-route persistence and the bridge `store=true` acceptance with the emulator on.
- **0007b real-request corpus** if not merged; no `corpus-guard` work.
- **Benchmark work (0022/0023/0024).** No `bench macro`/`compare`/`report`, no new scenario/threshold.
- **0002f/0002g** guard waivers, parser migrations, analyzer-host work, `--goal` parameter and `evidence-clauses`.
- Any change to native Chat/Messages/Responses passthrough shaping, `SseFieldRule`, the native Responses patch list,
  error dialects (except the `ProxyErrorBody.TypeFor` code rule in scope B), or client-facing SSE encoders outside the
  Chat/Responses codecs named here; hosted tool execution, remote compaction, WebSocket/Responses cancel/compact
  endpoints, synthetic encrypted reasoning state, the deleted `applyChatCompletionsTokenParam` model list.

## Design-doc edits this goal makes (same PR)

- **canonical-ir.md:** sections 1, 2, 3, 4, 5, 6 and 7 as listed in scope G (6 of 9 cells, adapter table, IR
  additions, bridge selector/intent/deprecated carve-outs, Chat encoder IR-driven fields, stream pipeline, bridge table
  rule).
- **parity-matrix.md:** row 89 goal `0010a`, row 90 goal `0010b`; status table model-without-`/responses` row and the
  `Translation failure` carve-out; delta rows `overload-fallback-cross-wire-pending` (one-rule wording) and
  `chat-token-field` (bridge + comparator); `deprecated-dropped` carve-out; Config table row for
  `responsesChatCompletionsFallback`; `messages-responses-pending` stays removed by 0009.
- **slice-map.md + `.harness/slice-dependencies.txt`:** new edges named in scope G; no new slice or adapter count.
- **design.md:** goal-table cell only at merge (`Done` first word), not in the activation commit; this contract commit
  already replaced the old 0010 row with 0010a and 0010b rows (both `Provisional`).

## Change log

- **r1 (2026-12-25, contract lane).** First activation of the Provisional stub. Decisions taken where the stub, the
  design docs or the reference were ambiguous:
  1. **Three new-delta cells, one switch.** (Now 0010b scope.) Chat -> Responses-only, Chat -> Messages-only and
     Responses -> Messages-only are served by default under ghcp-only `crossWireReach` (default true; `false` restores
     pre-0010 behavior: Chat stays Chat passthrough, Responses returns the 0008 400). `responsesChatCompletionsFallback`
     remains ghc-proxy's opt-in default false; when true it precedes the Messages cell for a chat+messages model.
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
  6. **IR carries what the bridge needs.** Refusal parts/deltas, phase on turns/response and `PhaseChanged`, tool/call
     namespaces, exact `ArgumentsText`, top-level `ParallelToolCalls`, `Developer` role and the tool `StrictCarried`
     flag for the Responses/Chat decoders; no Responses-only echo in `Kernel/Conversation` (kept in
     `OpenAiResponsesProtocol`). The 0007a union manifest and stream-union test gain rows; no 0007a/0009 evidence or
     constant is edited.
  7. **Cross-wire mappings (no ghc-proxy reference).** (Now 0010b scope.)
  8. **0008 pins.** 0010a keeps all 0008 pins untouched because the bridge is opt-in; 0010b owns the cross-wire pins.
  9. **Harness restraint.** Own `artifacts/counts/0010a`, own probe root, no `evidence-clauses`, no edits to
     0007a/0007c/0007d/0009 evidence/threshold/self-test constants; the only harness data edits are named in section H.
- **r2 (2026-12-26, contract lane, after Opus r1 review).** Split former 0010 into 0010a (this file) and 0010b:
  - **P0-1:** the cross-wire selector branches and `crossWireReach` (the only default reroute) are in 0010b, with the
    `gpt-4.1` mock `/chat/completions` pin, the `WireSelectorTests` `CrossWireReach:false` pin and the Chat-model
    failure-control start check. 0010a has no default-config behaviour change and needs none of them; its mock pin is
    only `/chat/completions` model-keyed selection for the bridge case.
  - **P1-1:** one overload-fallback rule: passthrough sources keep 0012 semantics (Chat unchanged, Responses
    `/responses` endpoint check); only translated sources use same-wire selection. 0010a adds the translated Responses
    source; the 0012 oracle and tests are untouched; the delta row is edited.
  - **P1-2:** base-red is executable: codec zero-match filters (new classes absent on base -> exit 8) and the smoke
    JSON; no copied head Host test is claimed because the flag-on Host cases need the head-only
    `responsesChatCompletionsFallback` option and default-config behaviour is unchanged on the base.
  - **P1-3:** 0010a does not edit the 0009 encoder; the `parallel_tool_calls ?? true` and `StrictCarried` changes are
    0010b scope and their dependency on PR #34 head `14e274ff` (not merged; base = its merge commit) is stated there.
  - **P1-4:** split with 0010b; hours 11.25.
  - **P2-1:** naming-guard roots for both 0010a fixture roots listed; **P2-2:** R-SELFTEST `--list-expected` removed,
    `deprecated-field-guard.fail-fixture` plant corrected, bridge scan proved by the gate guard; **P2-3:**
    `oracle-regen --check` removed; **P2-4:** `store` split into three rows, one fixture per row, validator-first rows
    get their own 0010a fixtures; **P2-5:** `prompt` is the translator's 400 `unsupported_prompt` from the bridge
    policy; **P2-6:** `image-detail-original-400`; **P2-7:** missing response/stream kind rows and request
    validator-first rows added with updated counts; **P2-8:** Chat legacy upgrade belongs to 0010b's
    `OpenAiChatRequestDecoder`; **P2-9:** neutral sampling values are 0010b scope; **P2-10:** no bridge/strict mode in
    the wire adapters, Chat encoder driven by IR presence, request-dependent validation in the Responses encoder,
    refusal/phase emission and 0007a/0009 bytes stated; **P2-11:** design edit list completed (`Translation failure`
    carve-out, `deprecated-dropped`/canonical-ir carve-outs, overload delta); **P2-12:** one mutation per id.
  - **P3:** oracle comparator names `chat-token-field`; `output-char-limit` uses effective Chat tokens with the
    32000 -> 512,000 absent-key pin; refusal stop reason mapping belongs to 0010b; `OpenAiResponsesEcho` kept out of
    Kernel; `m014` cites one proof test; base is the 0009 merge SHA (PR #34 unmerged at authoring);
    `context-management-empty` wording fixed; absent/null -> `max_output_tokens: null` stated (0009 encoder); Host
    client-abort case added.
