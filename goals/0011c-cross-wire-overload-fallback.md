# 0011c - Cross-wire overload fallback: selection-based eligibility, pristine re-encode on the target wire, disclosure and lease

Status: Done (PR #52, 2026-12-27; contract lane r2; split from former 0011 under the 12 h ceiling with no waiver:
0011c ~7.25 h, band 6.5-8.5 h; series 0011a + 0011b + 0011c ~29.25 h, band 26.75-32.5 h)

Prerequisite: **0011a merged** (`goals/0011a-model-routing-policy.md`, Ready; provides `ModelTraceStep` and
`PatchOutcome.ModelTrace`), plus **0010b** (`462beb2c`, PR #45), **0012** (`28eb2963`, PR #22), **0010a**
(`2de43cb9`, PR #39), **0009** (`fa372972`, PR #34) and **0008** (merged). 0011b is independent of this goal.
Base for implementation: `main` after 0011a (and after 0011b if it has already merged). Mergeable alone.

**Split and ordering.** Third of three contracts split from former 0011 (2026-12-27, combined estimate > 12 h,
no waiver). 0011a owns model routing/D5/compact/trace; 0011b owns request-shaping policies; **0011c (this goal)**
owns overload fallback across wires: eligibility becomes a pure target-selection decision per client protocol,
the runner drops the 0012 reach-off override for passthrough Chat sources, and the fallback hop re-resolves,
re-selects and re-encodes the target from the pristine request on the target wire. The temporary delta
`overload-fallback-cross-wire-pending` is removed; no dead code, no temporary pin, no thinned rows. Exact case
split (new): 0011c **21 Codec + 12 Host = 33 cases**, 9 mutations, 2 smoke checks; series **141 Codec + 36 Host =
177 cases**, 31 mutations, 8 smoke checks.

**Pinned reference.** ghc-proxy at `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` (clean checkout at
`Q:/.tools/temp/ghc-proxy-ee0b3d56`, verified 2026-12-27). Repo base facts verified on `main` `462beb2c`
(2026-12-27).

## Why

On `462beb2c` overload fallback is same-wire only for translated sources: `OverloadFallbackEligibility`
(`OverloadFallbackEligibility.cs:35-64,73-119`) rejects any target whose `WireSelector` wire differs from the
source selection with `"cross-wire-pending"`, the codec/host test pins that delta
(`docs/design/parity-matrix.md:212`, `OverloadFallbackEligibilityTests.cs:30-35,74-90`,
`OverloadFallbackRouteTests.Rejections()` rows at `:115-116`), and `GenerativePipelineRunner.Fallback.cs:68-80`
forces reach off when preparing a passthrough Chat source's fallback hop. ghc-proxy's `checkMessagesFallbackTarget`
(`messages/fallback-eligibility.ts:14-49`) and `checkResponsesFallbackTarget` (`responses/fallback-eligibility.ts:14-46`)
decide eligibility per target from that target's strategy: they judge whether the target can serve the request,
not whether the target lands on the source's wire. 0010b made all three client protocols able to reach all three
wires; 0011c completes the fallback behavior by selecting the target wire from the target model and
re-encoding the pristine request for it.

## Starting point (verified on `main` `462beb2c`, 2026-12-27)

- **Eligibility.** `OverloadFallbackEligibility` (`OverloadFallbackEligibility.cs`):
  - Chat `Rejection(OpenAiChatRequestFacts, ModelProfile)` (`:12-21`): capability checks (tools, parallel,
    stream, vision, reasoning, thinking) + `CheckStructuredOutput(request.StructuredOutputRequested, target)`;
    endpoint-agnostic (no target endpoint check; 0010b delta D6).
  - Chat `Rejection(chat, target, WireSelectionOptions, sourceWire)` (`:26-48`): translated Chat sources require
    `WireSelector.Select(Chat, ...)` not rejected and same wire, else `"cross-wire-pending"`, then capabilities +
    structured output.
  - Messages `Rejection(messages, target)` -> older 3-arg with `UpstreamWire.CopilotMessages` (`:54-90`):
    image-only -> `unsupported-endpoint`; capability checks with `parallelTools: request.HasTools`; `WireSelector.
    Select(Messages, request.GenericFacts, target)` rejection -> `request.EffectiveFormatPresent &&
    !target.SupportsEndpoint("/responses") ? "unsupported-structured-output" : "cross-wire-pending"`; wire must
    equal `sourceWire` (`:88-89`) else `"cross-wire-pending"`.
  - Responses `Rejection(responses, target)` (`:92-103`): requires `/responses` else `unsupported-endpoint`; then
    capabilities + structured output. Responses overload `Rejection(responses, target, options, sourceWire)`
    (`:107-134`): translated Chat-bridge or Messages sources call `Select(Responses, ..., options)` and require
    same wire, with the `json_object` exemption only when `sourceWire == CopilotChat`; else `cross-wire-pending`.
- **Runner.** `GenerativePipelineRunner.Fallback.cs`: `FindFallbackTarget(modelResolver, sourceModel, request,
  selection)` (`:18-68`) requires exact target resolution, `!RejectsImageOnlyModel`, builds
  `WireSelectionOptions(_responsesChatCompletionsFallback, DisableCrossWireReach: !_crossWireReach)` (`:44-46`),
  and dispatches on protocol facts (`:47-65`) passing `selection.Decision.Tier`/`Wire` into the translated
  overloads. `TryDispatchFallbackAsync(active, sourceSelection, request, target, ...)` (`:70-122`) computes
  `reachOff = request.ProtocolFacts is OpenAiChatRequestFacts && sourceSelection.Decision.Tier ==
  PassthroughTier.PassthroughPatched` (`:88-89`) and calls `Prepare(..., enableCrossWireReach: !reachOff)` (`:90-96`);
  re-encodes via `Encode` (`:97`), sets `recovery.RetryLimit = recovery.RetryCount` (`:98`), dispatches once with
  `fallbackAttempt: true` and the same `timeout` (`:99-108`); catches pre-fetch failures only (`:111-122`).
  Call sites: `GenerativePipelineRunner.cs:167-168` (offer local cooldown; passes `plan.Selection`) and `:184-205`
  (terminal 529 hop; passes `plan.Selection`). `GenerationPlan`/`PatchOutcome` trace is 0011a's `ModelTrace`;
  `TryDispatchFallbackAsync` currently replaces `plan` with the target's plan, so source trace would be lost
  without an explicit append. `OverloadFallbackModelDisclosure` (`OverloadFallbackModelDisclosure.cs:5-50`) replaces
  `model` (and `message.model` / `response.model`) in JSON and SSE frames; the runner constructs one when
  `fallback` is non-null (`GenerativePipelineRunner.cs:234`), used by `WriteGenerationJsonAsync`/
  `WriteGenerationStreamAsync`. Lease: `ExecuteWithLeaseAsync` disposes `lease` once in `finally`
  (`GenerativePipelineRunner.cs:121-126`).
- **Config/selection.** `GhcpRuntimeOptions.cs:66-68` carries `ResponsesChatCompletionsFallback` and
  `CrossWireReach` (default true); `WireSelector.Select` (`WireSelector.cs:13-105`) implements the 0010b cells:
  Chat cross-wire (`:34-50`), Messages native/translated Responses/translated Chat (`:55-74`), Responses native/
  Chat bridge/Messages (`:76-103`). `WireSelectionOptions` (`WireSelectionOptions.cs:5-10`) is a record with
  `ResponsesChatCompletionsFallback = false, DisableCrossWireReach = false`; `default(T)` is reach on.
- **Tests/oracle.** `tests/Ghcp.CodecTests/OverloadFallbackEligibilityTests.cs`: oracle driven
  (`Fixtures/GenerativePipeline/OverloadFallback/eligibility.oracle.json`, frozen 0012; do not edit) with the
  temporary messages override at `:30-35` and `TranslatedMessagesSourceFallsBackOnlyWithinChatWire` at `:74-90`.
  `tests/Ghcp.HostTests/OverloadFallbackRouteTests.cs` (564 lines; 0012 count threshold 46):
  `Rejections()` (`:101-127`) yields 24 rows, including `(MessagesPath, MessagesSource, "chat-only", "")` (`:115`)
  and `(MessagesPath, MessagesSource, "unroutable", "")` (`:116`); `RejectedCandidateDoesNotReplaceSourceError`
  (`:129-136`) runs the 24 rows; `DashSpelledRequestUsesResolvedKeyAndChatDoesNotCheckEndpoints` (`:142-156`)
  scripts `/chat/completions` for source `gpt-4.1` -> target `thin-responses` and expects two calls on
  `/chat/completions`; `TranslatedMessagesFallbackDisclosesTargetAndKeepsLeaseAlive` (`:414-484`) covers the
  translated Messages source -> Chat target (unchanged same-wire Chat); `OverloadFallbackEligibilityTests` count
  threshold 613 and `OverloadFallbackRouteTests` threshold 46 live in
  `docs/evidence/0012-upstream-queue-recovery/count-thresholds.json` and must stay satisfied (thresholds are
  minimums).

## Reference map (ghc-proxy `ee0b3d56`; repo anchors on `462beb2c`)

| ghc-proxy file:line | Behavior | Repo consumer |
|---|---|---|
| `src/pipeline/fallback-eligibility.ts:8-50` | `checkFallbackRequirements`: tools, parallel tools, streaming, vision, reasoning effort (anything but `none`), thinking (adaptive or reasoning) -> exact reasons `unsupported-tools`, `unsupported-parallel-tools`, `unsupported-streaming`, `unsupported-vision`, `unsupported-reasoning`, `unsupported-thinking` | existing `OverloadFallbackEligibility.CheckCapabilities` (unchanged) |
| `src/routes/chat-completions/fallback-eligibility.ts:12-37` | Chat target: capability checks; `response_format.type` non-`text`/absent requires `structured_outputs`; no endpoint check | Chat eligibility variant (unchanged) |
| `src/routes/messages/fallback-eligibility.ts:14-43` | Messages target: strategy `unavailable` -> `unsupported-endpoint`; capabilities with `parallelToolCalls = hasTools`; `hasOutputConfigFormat && strategy == chat-completions` -> `unsupported-structured-output`; otherwise eligible | Messages eligibility via `WireSelector.Select(Messages, ...)` |
| `src/routes/messages/strategy-registry.ts:64-75` | `resolveMessagesStrategyName`: image-only unavailable; native when endpoint + output-format gates; responses-api when `/responses`; else chat-completions | `WireSelector.cs:55-75` (same order) |
| `src/routes/responses/fallback-eligibility.ts:12-44` | Responses target: strategy absent -> `unsupported-endpoint`; capabilities; format non-`text`/absent requires `structured_outputs` except `json_object` on the chat bridge (`strategy == responses-chat-completions`) | Responses eligibility via `WireSelector.Select(Responses, ..., options)` + structured rule |
| `src/routes/responses/capabilities.ts:4-12` | `resolveResponsesStrategyName`: `/responses` passthrough; else chat bridge only when `responsesChatCompletionsFallback` and `/chat/completions`; ghcp adds the reach-on `/v1/messages` Messages cell (D6) | `WireSelector.cs:76-103` |
| `src/pipeline/runner.ts:140-240` | On terminal 529: `validateFallback` from the pristine payload, prepare a fallback attempt with the target model, re-resolve strategy/transform, force `retryLimit = retryCount`, single fallback fetch, no second hop, disclose served model in JSON/SSE, keep the original deadline | `GenerativePipelineRunner.Fallback.cs` + `OverloadFallbackModelDisclosure` |
| `src/pipeline/runner.ts:410-425` | `validateFallback`: target id trimmed, not same as source, `findById` exact catalog hit, endpoint/eligibility decision | `FindFallbackTarget` (exact target resolution unchanged) |
| `src/pipeline/runner.ts:427-490` | `discloseActualModel` replaces `model`, `message.model`, `response.model` in JSON and SSE data frames | existing `OverloadFallbackModelDisclosure` (unchanged; covered cross-wire) |
| `src/lib/request-logger.ts` (`ModelTransformTag`) | fallback appends an `OVERLOAD_FALLBACK` trace entry to the source steps | `ModelTraceStep(ModelTraceTag.OverloadFallback, ...)` appended in 0011c |

## Scope

### A. Selection-based eligibility (`OverloadFallbackEligibility`, 0011c)

Replace the source-wire overloads; keep one public entry point per client protocol, each taking the runtime
`WireSelectionOptions`:

- `Rejection(OpenAiChatRequestFacts request, ModelProfile target)` - **unchanged**: endpoint-agnostic capability
  check + `CheckStructuredOutput(request.StructuredOutputRequested, target)`. Chat never rejects on target
  endpoints (delta D6); the runner's wire selection for the hop decides passthrough Chat vs translated
  Responses/Messages via `Prepare`.
- `Rejection(AnthropicMessagesRequestFacts request, ModelProfile target, WireSelectionOptions options)`:
  1. `ModelResolver.IsImageOnly(target.Model)` -> `"unsupported-endpoint"`;
  2. capability checks (`tools: request.HasTools`, `parallelTools: request.HasTools`, `stream`, `vision`,
     `reasoning: request.EffortPresent && request.Effort != "none"`, `thinking: request.ThinkingEnabled ||
     request.ThinkingAdaptive`) -> existing reason strings;
  3. `WireSelection.Select(ClientProtocol.AnthropicMessages, request.GenericFacts, target, options)`; if
     `selection.Rejection is not null` -> `"unsupported-structured-output"` (the selector rejects only
     format-on-chat, `WireSelector.Select` returns `SemanticFieldList.OutputFormatError`); otherwise `null`
     (native Messages, translated Responses and translated Chat are all eligible). No source-wire comparison.
- `Rejection(OpenAiResponsesRequestFacts request, ModelProfile target, WireSelectionOptions options)`:
  1. `WireSelection.Select(ClientProtocol.OpenAiResponses, request.GenericFacts, target, options)`; if
     `selection.Rejection is not null` -> `"unsupported-endpoint"`;
  2. capability checks (`tools`, `parallelTools: request.ParallelToolCalls`, `stream`, `vision`,
     `reasoning: request.ReasoningEffortRequested`, `thinking: false`) -> existing reason strings;
  3. structured output: `request.StructuredOutputRequested` (true for any `text.format.type != "text"`, including
     `json_object` and `json_schema`) requires `target.Capabilities.Supports.StructuredOutputs == true`, **except**
     when `selection.Decision.Wire == UpstreamWire.CopilotChat && request.JsonObjectFormat` (the Chat bridge
     serves JSON mode as CAPI `json_object`). The exemption applies only on the Chat bridge wire; a translated
     Messages target (`/v1/messages` reach-on) with `json_object` and no `structured_outputs` ->
     `"unsupported-structured-output"`.
- Delete the 0012 overloads carrying `UpstreamWire sourceWire` (`:26-48, :56-90, :107-134`) and every
  `"cross-wire-pending"` literal in `src/` and `tests/`. `Chat endpoint-agnostic` is unchanged (0012 oracle rows
  continue to pass); `Messages` now matches the ghc-proxy oracle rows for translated targets (native, responses-api,
  chat-completions all eligible unless capabilities/format reject); `Responses` has the reach-on Messages delta
  recorded by the test override in Section H3.
- No change to `CheckCapabilities`, `CheckStructuredOutput`, or `RejectsImageOnlyModel` in the runner (image-only
  still rejected for Chat and Messages before eligibility; Responses eligibility handles it via the selector's
  `profile.Model is null` rejection at `WireSelector.cs:78-81` -> `unsupported-endpoint`; the runner's
  `RejectsImageOnlyModel` returns false for Responses as today).

### B. Runner fallback hop (`GenerativePipelineRunner.Fallback.cs`, 0011c)

- `FindFallbackTarget(modelResolver, sourceModel, request)` - drop the `SelectedWire selection` parameter and the
  source-wire branch. Build one `WireSelectionOptions(_responsesChatCompletionsFallback, DisableCrossWireReach:
  !_crossWireReach)` and call:
  - Chat facts: `Rejection(chat, profile)`;
  - Messages facts: `Rejection(messages, profile, options)`;
  - Responses facts: `Rejection(responses, profile, options)`.
  Exact target resolution and `RejectsImageOnlyModel` stay before this switch. Update both call sites in
  `GenerativePipelineRunner.cs` (`:167-168`, `:184-185`) to drop `plan.Selection`.
- `TryDispatchFallbackAsync`: keep the parameter list (source selection no longer needed; either drop
  `sourceSelection` or keep only `sourceModel`/`sourceTrace` - **binding:** replace `SelectedWire sourceSelection`
  with `IReadOnlyList<ModelTraceStep> sourceTrace` and `string sourceModel` so the append is local and no dead
  parameter remains). Remove the `reachOff` calculation and pass no reach override: `Prepare(request,
  targetResolution, context, clientContext, lease)` uses `_crossWireReach` exactly as the source request did.
  `Prepare`'s `bool enableCrossWireReach = true` parameter is removed (clean cutover; `WireSelector` gets
  `DisableCrossWireReach: !_crossWireReach` only). The hop still:
  - re-resolves the target from the configured id (exact catalog hit) and re-selects/re-encodes from the pristine
    `request` via `Prepare` + `Encode`, using the same `lease` and `output` buffer (bytes are not borrowed from the
    source attempt);
  - sets `recovery.RetryLimit = recovery.RetryCount` (one dispatch, no new retry allowance) and dispatches once
    with `fallbackAttempt: true` and the same `timeout` (same upstream deadline);
  - catches only `FallbackCooldownException` / `!recovery.FallbackFetchStarted` pre-fetch failures (existing);
  - returns the target plan with `ModelTrace = [.. sourceTrace, new ModelTraceStep(ModelTraceTag.OverloadFallback,
    sourceModel, target.ResolvedModel)]`; the source trace's steps are preserved and the target plan's own steps
    are not concatenated after `OVERLOAD_FALLBACK` (ghc-proxy appends one step to the source mapping). If
    `sourceTrace` is empty the trace is the single `OVERLOAD_FALLBACK` step.
- Caller (`GenerativePipelineRunner.cs:184-215`): the fallback block passes `source.ResolvedModel` and
  `plan.ModelTrace` into `TryDispatchFallbackAsync`, assigns `(exchange, plan) = hop`, and keeps `fallback = new
  OverloadFallback(sourceId, target.ResolvedModel)`. `Patch()` sets `PatchOutcome.ModelTrace = plan.ModelTrace`
  (0011a property). `PatchOutcome.OverloadFallback` is unchanged.
- **Single trace producer reconciliation (0016a).** `PatchOutcome.ModelTrace` (the composed trace returned above)
  is the only fallback trace producer. On the merged 0016a base, `GenerativePipelineRunner.Activity.cs`
  `RecordFallbackActivity` records `ObservedModelMapping(source.RequestedModel, ProjectSteps(plan.ModelTrace))`
  from this composed trace (same 1:1 projection as 0011a H27: `RecordSourceActivity` projects
  `source.Steps`, `RecordFallbackActivity` projects the hop's composed `plan.ModelTrace`), so 0016a does not
  append its own `OVERLOAD_FALLBACK` step and `model.overload_fallback` is emitted once from the step tag
  (H22).
- Lease: no change to `ExecuteWithLeaseAsync`; the single `lease` stays valid during the fallback dispatch (its
  buffer is read only by `Encode` from `request.Body` which wraps `lease.TransportMemory`) and is disposed once in
  `finally` after the client response is written. The hop must not dispose or re-lease it.
- Disclosure: `OverloadFallbackModelDisclosure` and the two `WriteGeneration*Async` call sites are unchanged;
  cross-wire responses are encoded by the target's response/stream encoder into the client's protocol, so the
  disclosure replaces the client-visible model identity with the target id in JSON and SSE (`message_start`,
  `response.created`/`completed`, Chat chunk frames with a `model` field). Chat non-stream responses whose body
  has no `model` field are passed through (existing behavior).

### C. Trace, disclosure, lease and error semantics (binding)

| Source protocol | Target wire selected by `WireSelector` | Hopped request | Client-visible response | Disclosure |
|---|---|---|---|---|
| Chat (passthrough or translated) | `CopilotResponses` when reach on and target lacks `/chat/completions` but has `/responses`; `CopilotMessages` when lacks `/chat/completions` and `/responses` but has `/v1/messages`; else `CopilotChat` passthrough | `CopilotResponsesRequestEncoder` / `CopilotMessagesRequestEncoder` from decoded Chat request; passthrough Chat patch plan from pristine bytes | target response decoded into Chat by `OpenAiChatResponseEncoder` / `OpenAiChatStreamEncoder` | model -> target id |
| Messages (native or translated Chat/Responses) | native when `CanServeNativeMessages`; translated Responses when supports `/responses` and not family; translated Chat when format absent/`OutputFormatError` absent | target encoder/passthrough patch plan from pristine Messages request | target response decoded into Messages by `CopilotMessagesResponseDecoder`/`SseDecoder` or the Messages->Chat/Responses decoders | model -> target id |
| Responses (native or bridge/translated) | native when `/responses`; Chat bridge when `responsesChatCompletionsFallback` and `/chat/completions`; Messages when reach on and `/v1/messages`; else 400 selection rejected -> ineligible `unsupported-endpoint` (source 529 returned) | target encoder/passthrough patch plan from pristine Responses request | target response decoded into Responses by `OpenAiResponsesResponseEncoder`/`StreamEncoder` | model -> target id |

- Errors: an ineligible target, a cooled target, a target resolution/re-prepare failure before the fallback fetch
  starts, or `crossWireReach=false` selection rejection leaves the source error untouched (status 529, source body,
  diagnostic headers/synthesized `Retry-After`). A target that actually starts a fetch and fails returns the target
  error (terminal; no second hop, no new retry allowance). Account-scoped 429 never falls back (unchanged).
- Order of checks for the hop: image-only reject -> target exact resolution -> eligibility (selection/capability/
  structured output) -> `Prepare` (target selector with runtime reach) -> `Encode` -> one dispatch.

## R-COUNTS - 0011c total: Codec 21, Host 12 (33)

| Class | Project | Threshold | Composition |
|---|---|---|---|
| `CrossWireOverloadEligibilityTests` | `Ghcp.CodecTests` | 10 | `MessagesChatOnlyTargetEligible`; `MessagesUnroutableTargetEligible`; `MessagesResponsesOnlyTargetEligible`; `MessagesFormatOnChatTargetRejected`; `MessagesFormatOnResponsesTargetEligible`; `MessagesImageOnlyTargetRejected`; `ResponsesMessagesOnlyTargetEligibleWithReachOn`; `ResponsesMessagesOnlyTargetRejectedWithReachOff`; `ResponsesChatBridgeJsonObjectExemptWithoutStructuredOutputs` (also asserts json_schema is rejected without structured outputs on that bridge); `ResponsesMessagesJsonObjectRequiresStructuredOutputs` |
| `CrossWireOverloadTraceTests` | `Ghcp.CodecTests` | 3 | `SourceTracePreservedAndOverloadStepAppended` (rewrite/family source steps kept, single OVERLOAD_FALLBACK from source resolved id to target resolved id, target steps not appended); `EmptySourceTraceYieldsSingleOverloadStep`; `OverloadTagTextIsOverloadFallback` (`TagText == "OVERLOAD_FALLBACK"`) |
| `CrossWireOverloadThresholdsTests` | `Ghcp.CodecTests` | 1 | committed `count-thresholds.json` equals parsed oracle rows (Codec 21, Host 12) |
| `CrossWireOverloadMutationPlanTests` | `Ghcp.CodecTests` | 1 | planned mutation ids unique, `caught`, red+green logs exist (early return only while plan file absent) |
| `CrossWireOverloadProvenanceTests` | `Ghcp.CodecTests` | 3 | fixture files under `Fixtures/GenerativePipeline/CrossWireFallback` claimed exactly once with matching sha256; probe manifests/generators sha claims; frozen 0012 oracle sha unchanged, threshold/oracle sha claims and the two 0011c smoke names `pass` (early return only while smoke artifact absent after every other assertion) |
| `CrossWireOverloadMatrixCoverageTests` | `Ghcp.CodecTests` | 3 | every 0011c parity row and delta-removal row maps to a class in R-COUNTS; no `cross-wire-pending` string remains in `src/` or `tests/`; frozen 0012 oracle file is unchanged and every reach-on row has an eligibility case |
| `CrossWireOverloadFallbackTests` | `Ghcp.HostTests` | 12 | `ChatSourceFallsBackToResponsesTarget` (gpt-4.1 -> thin-responses, script `/chat/completions` 529, `/responses` 200; capture `/responses` body model thin-responses, Chat JSON response model thin-responses); `ChatSourceFallsBackToMessagesTarget` (gpt-4.1 -> claude-sonnet-4.5, `/v1/messages` capture); `ChatToResponsesStreamingDisclosesAndCompletes`; `MessagesSourceFallsBackToResponsesTarget` (claude-opus-5.5 -> thin-responses, `/responses` capture, Messages JSON model); `MessagesToResponsesStreamingDisclosesAndCompletes`; `TranslatedMessagesSourceFallsBackToResponsesTarget` (claude-sonnet-5 chat-only source -> thin-responses); `MessagesToChatStreamingDisclosesAndCompletes`; `ResponsesSourceFallsBackToMessagesTarget` (gpt-4.1 -> claude-sonnet-4.5, reach on, `/v1/messages` capture); `ResponsesSourceFallsBackToChatBridge` (`responsesChatCompletionsFallback=true`, gpt-4.1 -> claude-sonnet-5, `/chat/completions` capture); `ReachOffKeepsChatSourceOnChatPassthrough` (`crossWireReach=false`, gpt-4.1 -> thin-responses, two `/chat/completions` calls); `ReachOffRejectsResponsesToMessagesTarget` (`crossWireReach=false`, gpt-4.1 -> claude-sonnet-4.5, source 529 returned, zero `/v1/messages` calls); `CrossWireFallbackUsesSingleDispatchWithoutNewRetryAllowance` (hold target gate, assert lease valid/pristine during hop, one target call under retries=2, lease disposed once after, outcome `OverloadFallback` and `ModelTrace` ends with `OVERLOAD_FALLBACK`) |

All Host method names above are distinct `[Test]` methods (12). The mutation proof for `x07` is the Codec trace
test `SourceTracePreservedAndOverloadStepAppended`; the proof for `x08` is `ChatSourceFallsBackToResponsesTarget`
(its Chat JSON response `model == "thin-responses"` assertion).

## Fixtures, probes and oracles (0011c)

- New fixture subfolder `tests/Ghcp.CodecTests/Fixtures/GenerativePipeline/CrossWireFallback/` (under the existing
  `GenerativePipeline` slice root, not the frozen `OverloadFallback` subfolder):
  `eligibility-cases.json` (client protocol, target catalog shape, options, request shape, expected reason for
  the reach-on/reach-off/chat-bridge delta rows) and `trace-cases.json` (source steps, source/target ids,
  expected trace). Hand-authored; one manifest (`oracleSource: "hand-authored"`).
- `docs/evidence/0011c-cross-wire-overload-fallback/probes/`:
  - `parse-cross-wire-fallback-tables.ts` (mdast + GFM): R-COUNTS and mutation tables ->
    `probes/matrix-rows.oracle.json`, `probes/count-thresholds.oracle.json`;
  - `parse-reference-fallback.ts` (TypeScript compiler API): reads ghc-proxy
    `src/pipeline/{runner,fallback-eligibility}.ts`,
    `src/routes/{chat-completions,messages,responses}/{fallback-eligibility,capabilities,strategy-registry}.ts`
    as available, asserts pinned hashes and emits `probes/reference-fallback.oracle.json` (eligibility reasons,
    json_object bridge exemption, single-dispatch/disclosure rules);
  - `claim-fixtures.ts`: hashes the fixture subfolder into `probes/fixtures.manifest.json` and emits one manifest
    per oracle; also records the sha256 of the frozen
    `tests/Ghcp.CodecTests/Fixtures/GenerativePipeline/OverloadFallback/eligibility.oracle.json` (unchanged);
  - `check-generators.ts`: probe import closure in `probes/generators.check.json`.
- No file under `Fixtures/GenerativePipeline/OverloadFallback` is added or edited; the 0012 oracle and its
  `probes/` remain frozen.

## Smoke cases (published binary, every tier-1 RID; 0011c adds 2)

`.harness/SmokeCrossWireFallback.fs` (`SmokeCrossWireFallback.run root ghcp.Executable mock.Executable results`)
compiled after `SmokeRequestPolicy.fs` in `.harness/Ghcp.Harness.fsproj` and called from `.harness/Smoke.fs`
after `SmokeRequestPolicy.run`. Mock catalogue (see `MockEndpointMap.ModelsBody`): `gpt-4.1`
(chat+responses, reasoning_effort low/medium/high, limits.max_output_tokens 32000), `claude-sonnet-4.5`
(messages only, structured_outputs true, no max_output_tokens limit).

| Smoke case name | Config | Scripts | Request | Assertions |
|---|---|---|---|---|
| `cross-wire-overload-fallback` | `{"overloadFallbacks":{"gpt-4.1":"claude-sonnet-4.5"},"upstreamQueueMaxRetries":0}` | `{"/chat/completions":[{"status":529}], "/v1/messages":[{"status":200}]}` | Chat `POST /v1/chat/completions`, model `gpt-4.1`, messages user `hi`, `max_completion_tokens:128` | status 200; **total 2 captures**: `/chat/completions` exactly once with model `gpt-4.1` (source 529, no same-model retry) and `/v1/messages` exactly once with model `claude-sonnet-4.5` and `max_tokens:128`; Chat response JSON `model == "claude-sonnet-4.5"` (disclosed) |
| `cross-wire-overload-reach-off` | `{"overloadFallbacks":{"gpt-4.1":"claude-sonnet-4.5"},"crossWireReach":false,"upstreamQueueMaxRetries":0}` | `{"/chat/completions":[{"status":529},{"status":200}]}` | Chat `POST /v1/chat/completions`, model `gpt-4.1`, messages user `hi` | status 200; **total 2 captures**, both `/chat/completions`: models `gpt-4.1` then `claude-sonnet-4.5` (first step is the source 529 with no same-model retry; second is the fallback target staying Chat passthrough with reach off); zero `/v1/messages` captures; response JSON `model == "claude-sonnet-4.5"` |

`docs/evidence/0011c-cross-wire-overload-fallback/smoke-expected.json` lists those two exact names; earlier smoke
cases stay unchanged. Both configs set `upstreamQueueMaxRetries:0` because the runtime default is 1
(`GhcpRuntimeOptions.DefaultUpstreamQueueMaxRetries = 1`); without it a terminal 529 is first retried on the source
model and the capture counts above would not hold.

## Section H pins (every existing test/file this implementation edits, and why)

| # | File / symbol | Pin and required change |
|---|---|---|
| H1 | `src/Ghcp/Features/GenerativePipeline/OverloadFallbackEligibility.cs:12-134` | replace source-wire overloads with the three selection-based signatures in Scope A; delete all `"cross-wire-pending"` literals; keep `CheckCapabilities`/`CheckStructuredOutput` behavior |
| H2 | `src/Ghcp/Features/GenerativePipeline/GenerativePipelineRunner.Fallback.cs:18-122` and `GenerativePipelineRunner.cs:167-168,184-215,378-395,741-750` | drop the `selection` arg from `FindFallbackTarget`; replace `TryDispatchFallbackAsync`'s source selection arg with `sourceTrace` + `sourceModel`; remove `reachOff` (`:88-89`) and `Prepare`'s `enableCrossWireReach` parameter; append `OVERLOAD_FALLBACK` step; keep exact target resolve, one dispatch, retry-limit pin, deadline, pre-fetch catch; source selection in `Prepare` becomes `DisableCrossWireReach: !_crossWireReach` only |
| H3 | `tests/Ghcp.CodecTests/OverloadFallbackEligibilityTests.cs:26-48` (oracle row test), `:74-90` | delete the temporary messages override (`expected = "cross-wire-pending"` for non-native Messages rows); add the reach-on responses delta override: for `protocol == "responses"`, oracle `expected == "unsupported-endpoint"`, target not image-only and target advertises `/v1/messages`, expected becomes `request structured output requested && target structured_outputs != true ? "unsupported-structured-output" : null`; replace `TranslatedMessagesSourceFallsBackOnlyWithinChatWire` with `TranslatedMessagesSourceFallsBackAcrossWires` calling the new Messages overload with `new WireSelectionOptions()` and asserting null for `chatOnly`, `messagesOnly`, `responsesOnly`; oracle file bytes unchanged; class count remains 613 cases |
| H4 | `tests/Ghcp.HostTests/OverloadFallbackRouteTests.cs:101-127` | remove the two eligible rows `(MessagesPath, MessagesSource, "chat-only", "")` and `(MessagesPath, MessagesSource, "unroutable", "")` from `Rejections()`; add two named positive `[Test]` methods (`MessagesChatOnlyTargetFallsBackToTranslatedChat`, `MessagesUnroutableTargetFallsBackToTranslatedChat`) so the class keeps **46** passing cases and the frozen 0012 threshold stays satisfied |
| H5 | `tests/Ghcp.HostTests/OverloadFallbackRouteTests.cs:142-156` | `DashSpelledRequestUsesResolvedKeyAndChatDoesNotCheckEndpoints`: keep the method name; script target `thin-responses` success on `/responses` (`ResponsesJson`) instead of `/chat/completions`; assert one `/chat/completions` capture (source `gpt-4.1`) and one `/responses` capture (target `thin-responses`, translated Responses body), 200 Chat JSON model `thin-responses`; proves Chat eligibility is endpoint-agnostic while the hop selects the target's wire |
| H6 | `tests/Ghcp.HostTests/OverloadFallbackRouteTests.cs:30-99,414-484` | `RetryThenFallbackReencodesAndDisclosesServedModel` (same-wire rows) and `TranslatedMessagesFallbackDisclosesTargetAndKeepsLeaseAlive` (translated Messages -> Chat) stay green unchanged; `FallbackFailureIsTerminalAndDoesNotHopAgain`, `LocalBackoff*`, `Cooled*`, `AccountRateLimit*`, `FallbackFetchSharesOriginalDeadline`, `HandlerCanPoisonPristineBytes*`, `RateLimitAndManualGuard*` stay green |
| H7 | `docs/design/canonical-ir.md:334-338,568-575` | update the overload-fallback paragraph: target eligibility is selection-based per protocol (Chat endpoint-agnostic; Messages `WireSelector` + format-on-chat reject; Responses selector rejection -> `unsupported-endpoint` with `json_object` exempt only on the Chat bridge wire); drop the same-wire/`cross-wire-pending` and reach-off sentences; cite 0011c; keep one dispatch/no new retry/same deadline/disclosure |
| H8 | `docs/design/parity-matrix.md:101,212` | row 101 tag `0012 (same wire), 0011c (cross wire)`; delete the `overload-fallback-cross-wire-pending` delta row (its Reason cell says `0011c removes this restriction`; `Bytes` is `client`). `DeltaIds`/`DeltaRegistryTests` do not reference this id (verified: `grep overload-fallback tests/Ghcp.CodecTests/DeltaIds.cs` is empty), and no `bench/scenarios/known-deltas.json` exists in the repo; no test or JSON edit follows the row removal |
| H9 | `.github/workflows/ci.yml` (after the last existing capture step; currently 0011b/0011a when merged, else 0013b) | add `Capture Goal 0011c filtered test counts` with `--trx artifacts/counts/0011c --thresholds docs/evidence/0011c-cross-wire-overload-fallback/count-thresholds.json` |
| H10 | `.harness/Ghcp.Harness.fsproj`, `.harness/Smoke.fs` | compile/call `SmokeCrossWireFallback` after the last existing smoke registration/call (after `SmokeRequestPolicy` when 0011b is merged, else after the last existing smoke, currently `SmokeAccountRegistry` / 0016a's smoke) |
| H11 | `tests/Ghcp.CodecTests/CodecTestTimeoutPolicyTests.cs`, `tests/Ghcp.HostTests/HostTestTimeoutPolicyTests.cs:17-47` | add the six new Codec classes; add `typeof(CrossWireOverloadFallbackTests)` to `NewRouteTests` (not `OtherChangedTests`), because `CrossWireOverloadFallbackTests` uses `Clock()`/`FakeTimeProvider` and the route harness and `MustInjectTimeProvider` requires source-file name match |
| H12 | `tests/Ghcp.HostTests/HostFixture.cs` | no new option parameters needed (uses existing `overloadFallbacks`, `crossWireReach`, `responsesChatCompletionsFallback`); confirm `responsesChatCompletionsFallback` is exposed on `StartAsync` (it is, `:200`) |
| H13 | `.harness/slice-dependencies.txt`, `docs/design/slice-map.md` | no new edge: `GenerativePipeline` already depends on `WireSelection`, `ModelRoutingPolicy`, `UpstreamRecovery`; `OverloadFallbackEligibility` stays in `GenerativePipeline` and uses `WireSelection`/`ModelResolution` (already allowed) |
| H14 | `.harness/NamingGuard.fs:245-255` | no change: new fixture subfolder `Fixtures/GenerativePipeline/CrossWireFallback` sits under the existing `GenerativePipeline` slice root (`Fixtures/GenerativePipeline/OverloadFallback` stays frozen and disjoint) |
| H15 | `docs/evidence/0012-upstream-queue-recovery/count-thresholds.json` | **leave unchanged**: `OverloadFallbackEligibilityTests` stays 613 and `OverloadFallbackRouteTests` stays 46 (H4) |
| H16 | `.harness/evidence-frozen.txt` | append `0011c-cross-wire-overload-fallback` at merge; implementation/merge PR marks 0011c Done in `Status:` and `docs/design.md` |
| H17 | `docs/design/aot-and-dependencies.md`, `security.md`, `performance.md`, `harness-and-ci.md` | no change: no new package, config key, CLI flag or guard; only the H9 capture step |
| H18 | `tests/Ghcp.HostTests/OverloadFallbackRouteTests.cs:90-100,300-460` | `PatchOutcome.OverloadFallback` and disclosure/lease assertions unchanged; `PatchOutcome.ModelTrace` exists from 0011a and is asserted only in the new Host class (and 0011a tests) |
| H19 | `tests/Ghcp.HostTests/CrossWireParityTests.cs:507-508` (class count 11) | rename `FallbackToDifferentWireRejected` to `FallbackToDifferentWireSucceeds` and rewrite inline (do not call `RunCaseAsync("Parity","fallback-different-wire")`): start with `overloadFallbacks: {mock-responses-only -> mock-chat-responses}` and `upstreamQueueMaxRetries:0`, script `/responses` 529, POST `/chat/completions` with the fixture request bytes; assert status 200, total 2 captures in order `/responses` (model `mock-responses-only`) then `/chat/completions` (model `mock-chat-responses`), and Chat response JSON `model == "mock-chat-responses"`. **Frozen 0010b decision (option b):** the three `Fixtures/CrossWire/Parity/fallback-different-wire.*` files and the 0010b `probes/fixtures.manifest.json` hashes stay byte-identical (no owner carve-out); the method no longer reads the triple, but all three files remain claimed by the frozen 0010b manifest as the historical record of the removed delta (deleting them would break `CrossWireProvenanceTests.FixtureManifestClaimsEveryFile` and edit frozen evidence). Class remains 11 tests (0010b threshold 11) |
| H20 | `tests/Ghcp.HostTests/ResponsesChatBridgeParityTests.cs:483-499` | rename `BridgeFallbackToDifferentWireRejected` to `BridgeFallbackToDifferentWireSucceeds`: keep `Fallback("claude-sonnet-5","mock-chat-responses")`, `upstreamQueueMaxRetries:0`, script `/chat/completions` 529; extend the local capture (or inline handler) to record both `/chat/completions` and `/responses` bodies; POST `/responses` `claude-sonnet-5`; assert status 200 Responses JSON `model == "mock-chat-responses"`, total 2 captures: `/chat/completions` once (bridge source, model `claude-sonnet-5`) and `/responses` once (native target, model `mock-chat-responses`, `store:false`). Frozen 0010a fixtures unchanged; class count unchanged |
| H21 | `tests/Ghcp.HostTests/MessagesResponsesParityTests.cs:334-377` | update `OverloadRetryStaysOnCopilotResponses` (rename to `OverloadRetryFallsBackOnCopilotResponsesAndTranslatedChat`): first half stays green (same-wire Responses target); second half, Messages source `mock-responses-only` -> `chat-only` target is now eligible (Messages -> translated Chat): assert status 200 Messages JSON `model == "chat-only"`, total captures `/responses` once (source `mock-responses-only`), `/chat/completions` once (target `chat-only`), no second `/responses`; frozen 0009/0010a fixtures unchanged, class count unchanged |
| H22 | `src/Ghcp/Features/GenerativePipeline/GenerativePipelineRunner.Activity.cs` (0016a, reconciled at merge) | replace `RecordFallbackActivity`'s own `BuildSourceSteps` + `new ObservedModelTransform("OVERLOAD_FALLBACK", ...)` append with `ObservedModelMapping(source.RequestedModel, ProjectSteps(plan.ModelTrace))` from this goal's composed `PatchOutcome.ModelTrace` (same 1:1 `ModelTraceStep.TagText` projection as 0011a H27); `RecordSourceActivity` also projects `source.Steps` through the same `ProjectSteps`; no second `OVERLOAD_FALLBACK` producer; `RequestActivityRouteTests.CrossWireFallbackRecordsComposedTraceOnce` pins the composed trace and the single `model.overload_fallback` effect |

## Mutation plan (0011c: 9 ids, `x01`-`x09`; one physical line each under `src/`, restored before green)

| Id | Planned mutation (`src/...:<line>`) | One-line change | Red proof test |
|---|---|---|---|
| `x01` | `src/Ghcp/Features/GenerativePipeline/OverloadFallbackEligibility.cs:<line>` | Messages selection rejection: `return "unsupported-structured-output";` -> `return null;` | `Ghcp.CodecTests.CrossWireOverloadEligibilityTests.MessagesFormatOnChatTargetRejected` |
| `x02` | `src/Ghcp/Features/GenerativePipeline/OverloadFallbackEligibility.cs:<line>` | Responses selection rejection: `return "unsupported-endpoint";` -> `return null;` | `Ghcp.CodecTests.CrossWireOverloadEligibilityTests.ResponsesMessagesOnlyTargetRejectedWithReachOff` |
| `x03` | `src/Ghcp/Features/GenerativePipeline/OverloadFallbackEligibility.cs:<line>` | Responses exemption `selection.Decision.Wire == UpstreamWire.CopilotChat && request.JsonObjectFormat` -> `false` | `Ghcp.CodecTests.CrossWireOverloadEligibilityTests.ResponsesChatBridgeJsonObjectExemptWithoutStructuredOutputs` |
| `x04` | `src/Ghcp/Features/GenerativePipeline/OverloadFallbackEligibility.cs:<line>` | Responses exemption -> `request.JsonObjectFormat` (exempts Messages wire too) | `Ghcp.CodecTests.CrossWireOverloadEligibilityTests.ResponsesMessagesJsonObjectRequiresStructuredOutputs` |
| `x05` | `src/Ghcp/Features/GenerativePipeline/GenerativePipelineRunner.cs:393` (WireSelectionOptions line in `Prepare`) | `DisableCrossWireReach: !_crossWireReach` -> `DisableCrossWireReach: true` | `Ghcp.HostTests.CrossWireOverloadFallbackTests.ChatSourceFallsBackToResponsesTarget` |
| `x06` | `src/Ghcp/Features/GenerativePipeline/OverloadFallbackEligibility.cs:<line>` | Messages selection reject condition -> `selection.Rejection is not null || selection.Decision.Wire != UpstreamWire.CopilotMessages` (same-wire guard reintroduced) | `Ghcp.CodecTests.CrossWireOverloadEligibilityTests.MessagesChatOnlyTargetEligible` |
| `x07` | `src/Ghcp/Features/GenerativePipeline/GenerativePipelineRunner.Fallback.cs:<line>` | trace composition line `[.. sourceTrace, new ModelTraceStep(...)]` -> `sourceTrace` | `Ghcp.CodecTests.CrossWireOverloadTraceTests.SourceTracePreservedAndOverloadStepAppended` |
| `x08` | `src/Ghcp/Features/GenerativePipeline/GenerativePipelineRunner.cs:234` | `new(fallback.Target)` -> `null` (no disclosure) | `Ghcp.HostTests.CrossWireOverloadFallbackTests.ChatSourceFallsBackToResponsesTarget` (JSON model assertion) |
| `x09` | `src/Ghcp/Features/GenerativePipeline/GenerativePipelineRunner.Fallback.cs:<line>` | `recovery.RetryLimit = recovery.RetryCount;` -> `recovery.RetryLimit = recovery.RetryCount + 1;` | `Ghcp.HostTests.CrossWireOverloadFallbackTests.CrossWireFallbackUsesSingleDispatchWithoutNewRetryAllowance` |

All 9 are planned `caught` (0 `not run`); mutate production code only, one mutation per run, committed SHAs,
restore before green; `CrossWireOverloadMutationPlanTests` asserts uniqueness/caught/logs. Proof test names are
exactly the method names in R-COUNTS (no parameterized display names in this table).

## Done when

1. **Judging artifact.** `build.fsx gate --group all` green locally (`env -u CI -u GITHUB_ACTIONS NuGetAudit=false`),
   `git diff --check` clean.
2. **R-COUNTS.** `CrossWireOverloadThresholdsTests` passes; `count-thresholds.json` has the 7 rows above
   (Codec 21 + Host 12 = 33); CI capture step (H9) passes on every tier-1 RID; 0012 capture still passes
   (613 / 46 thresholds satisfied); existing thresholds stay satisfied because each edited class keeps its
   count: `CrossWireParityTests` remains 11 methods (the 0010b class threshold is 11; H19 renames/rewrites the
   method in place), and `ResponsesChatBridgeParityTests`/`MessagesResponsesParityTests` keep their counts
   (H20/H21 rename/update one method in place).
3. **Behavior must-fail (base: current `main` after 0011a, or `462beb2c` for zero-match since the classes are
   new).** Real TRX commands:
   - each new Codec class (`CrossWireOverloadEligibilityTests`, `CrossWireOverloadTraceTests`,
     `CrossWireOverloadThresholdsTests`, `CrossWireOverloadMutationPlanTests`,
     `CrossWireOverloadProvenanceTests`, `CrossWireOverloadMatrixCoverageTests`) via
     `dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -c Release -- --treenode-filter "/*/*/<Class>/*"
     --report-trx --report-trx-filename base-<Class>.trx --results-directory artifacts/0011c/base` exits 8 on base
     (`@total = 0`) and exits 0 on head with the counts above;
   - `CrossWireOverloadFallbackTests` (Host) exits 8 on base (`@total = 0`), exits 0 on head with 12 passed;
   - existing updated tests: `Ghcp.CodecTests.OverloadFallbackEligibilityTests.
     TranslatedMessagesSourceFallsBackOnlyWithinChatWire` (renamed `TranslatedMessagesSourceFallsBackAcrossWires`
     on head) and the oracle row test `AdvertisedModelCapabilitiesGateRequestedFeatures` (613 cases), plus
     `Ghcp.HostTests.OverloadFallbackRouteTests.RejectedCandidateDoesNotReplaceSourceError` (22 rows),
     `Ghcp.HostTests.OverloadFallbackRouteTests.DashSpelledRequestUsesResolvedKeyAndChatDoesNotCheckEndpoints`,
     and the two added positive methods; all are green on base and head, class counts 613/46. The three
     cross-wire-delta Host tests whose old expectation flips are green on base and head after the H19-H21
     rewrites: `Ghcp.HostTests.CrossWireParityTests.FallbackToDifferentWireSucceeds` (old
     `FallbackToDifferentWireRejected`, H19), `Ghcp.HostTests.ResponsesChatBridgeParityTests.
     BridgeFallbackToDifferentWireSucceeds` (old `BridgeFallbackToDifferentWireRejected`, H20), and
     `Ghcp.HostTests.MessagesResponsesParityTests.OverloadRetryFallsBackOnCopilotResponsesAndTranslatedChat`
     (old `OverloadRetryStaysOnCopilotResponses`, H21);
   - `build.fsx smoke --json artifacts/0011c/base/smoke.json` lacks the two 0011c names; the STJ read assertion is
     red on base and green on head.
4. **Evidence.** `docs/evidence/0011c-cross-wire-overload-fallback.md` + directory: `count-thresholds.json`,
   `smoke-expected.json`, `probes/*`, `mutations/` with `x01`-`x09` descriptors and red/green TRX, `## Mutation
   proofs` table all `red`. `env -u CI -u GITHUB_ACTIONS -u GHCP_CI_CODE_COMMIT NuGetAudit=false dotnet fsi
   build.fsx evidence-guard --json` findings `[]`.
5. **Self-test.** No new harness rule/case; the eight existing cases (`evidence-guard.pass`,
   `evidence-guard.goal-status`, `trx-counts.provenance`, `trx-counts.incomplete`, `trx-counts.zero-match`,
   `trx-counts.class-scope`, `trx-counts.threshold-shape`, `cli.zero-match-filter`) run green.
6. **Smoke.** `cross-wire-overload-fallback` and `cross-wire-overload-reach-off` pass on every tier-1 RID; all
   earlier smoke cases stay green.
7. **Frozen bytes.** `tests/Ghcp.CodecTests/Fixtures/GenerativePipeline/OverloadFallback/eligibility.oracle.json`
   and the 0012 evidence/thresholds are unchanged; `OverloadFallbackRouteTests` count stays 46; no 0012 oracle
   re-record. Frozen 0010b `tests/Ghcp.HostTests/Fixtures/CrossWire/Parity/fallback-different-wire.*` files and
   `docs/evidence/0010b-cross-wire-cells/probes/fixtures.manifest.json` stay byte-identical (H19 option b);
   frozen 0010a `Fixtures/ResponsesChatBridge` and 0009 `Fixtures/MessagesResponses` (if present) stay
   byte-identical; no fixture file is added or removed under Host `Fixtures/CrossWire`.
8. **Merge.** Squash title `feat: Goal 0011c Cross-wire overload fallback (#N)`; merge PR marks `Done` in
   `Status:` and the `docs/design.md` cell and appends `0011c-cross-wire-overload-fallback` to
   `.harness/evidence-frozen.txt`. Do not merge.
9. **Stop and report** before code if: a frozen 0012 test/threshold would need an edit (H4 keeps 46/613 without
   it); a frozen 0010a/0010b fixture or its manifest would need an edit (H19-H21 keep the bytes); the pinned
   ghc-proxy checkout is unclean or not at `ee0b3d56`; `CrossWireOverloadFallbackTests` cannot be written
   without sequential await/sleep (it must use `FakeTimeProvider`/script gates); `GenerativePipelineRunner.cs`
   would exceed the 800-line limit (currently 763; the hop change is net ~neutral, keep it <= 800 and move any
   growth into `GenerativePipelineRunner.Fallback.cs`); or 0016a is merged with a different `Activity.cs` shape
   than H22 (reconcile, do not add a second overload-step producer).

## Out of scope (0011c)

Model routing/D5/compact/trace production (0011a; only the `OVERLOAD_FALLBACK` step append is here); request
policies (0011b); multi-account routing or account cooldown behavior (0013a/0013b); observability projections
(0016a consumes `PatchOutcome.ModelTrace`/`OverloadFallback`, not implemented here except the conditional H22
trace-consumer reconciliation); M365 fallback table (0019b);
new config keys, CLI flags or routes.

## Design-doc edits the implementation PR makes (same PR)

- `docs/design.md`: row 0011c status -> Done at merge.
- `docs/design/parity-matrix.md`: row 101 tag `0011c`; delete the `overload-fallback-cross-wire-pending` delta
  row (H8).
- `docs/design/canonical-ir.md`: overload fallback paragraph (`:568-575`) and the Responses selector paragraph
  (`:334-338`): selection-based eligibility, no same-wire reject, no reach-off Chat override, `OVERLOAD_FALLBACK`
  trace step; remove `cross-wire-pending`.
- `docs/design/slice-map.md` / `.harness/slice-dependencies.txt`: no change.
- `aot-and-dependencies.md`, `security.md`, `performance.md`, `harness-and-ci.md`: no change.
- `.harness/evidence-frozen.txt`: append `0011c-cross-wire-overload-fallback` at merge.

## Size (honest re-cost; no waiver)

| Item | Hours | Basis |
|---|---|---|
| A: selection-based eligibility rewrite (3 signatures, remove 3 source-wire overloads and `cross-wire-pending`) | 1.5 | small file (185 lines) but exact reason/structured rules across 3 protocols |
| B: runner hop (drop reach-off, `FindFallbackTarget` signature, trace append, `Prepare` parameter removal, call sites) | 1.5 | touches runner + fallback partial; must preserve 0012 retry/lease/deadline semantics |
| C: tests - 6 Codec classes (21 cases) + Host class (12 cases) + existing test updates (eligibility override, 2 rows, DashSpelled, +2 positive methods, H19-H21 three cross-wire parity tests) + 2 fixture tables | 1.75 | 33 cases, 8 reach-on Host routes; 0010b 38 cases took ~2.5 h including new codecs, none here |
| D: evidence - probes, oracles, thresholds, 9 mutations (red/green TRX), 2 smoke checks, base-red artifacts, evidence md | 2.0 | 9 mutations + 2 smoke; 0010b 14 mutations took ~4 h with oracle re-record |
| E: design docs, PR, local gate and fix-ups | 0.5 | 0010b/0012 precedent |
| **Total** | **7.25 h** (band **6.5-8.5 h**) | 33 cases, 9 mutations, 2 smoke; under 12 h, no waiver |

Yardstick: 0012 (22 h for the whole queue/recovery/fallback subsystem, 613+46 existing cases) and 0010b (22 h for
171 cases + 14 mutations + 3 new codecs); 0011c changes eligibility/runner only, reuses all codecs from 0010a/
0010b/0012, and adds 33 cases + 9 mutations + 2 smoke: 7.25 h is honest. Seam check: no smaller clean split exists
(eligibility and the hop must land together or cross-wire tests pin dead code); no waiver.

## Change log

- **2026-12-27 - activation round (contract lane r1).** Created from former 0011 by the 3-way split; contract
  pinned to `main` `462beb2c` + ghc-proxy `ee0b3d56`: scope A-C (selection-based eligibility for Chat/Messages/
  Responses, runner hop removing reach-off and appending `OVERLOAD_FALLBACK`, disclosure/lease/single-dispatch
  table), R-COUNTS (33 cases: 21 Codec + 12 Host), two smoke names, Section H pins H1-H18 (incl. keeping 0012
  thresholds 46/613 without edits), nine mutations `x01`-`x09` with named proof tests, base-red plan, design-doc
  edits and size **7.25 h (band 6.5-8.5 h, no waiver)**. No placeholder figures; no product code.
- **2026-12-27 - contract review r1 fixes (r2).** Added H19-H21 for the three existing Host tests the
  cross-wire hop flips (`CrossWireParityTests`, `ResponsesChatBridgeParityTests`, `MessagesResponsesParityTests`)
  with the explicit frozen-0010b decision (option b: keep `fallback-different-wire.*` and manifest bytes,
  rewrite the method inline, rationale recorded); fixed both smoke configs with `upstreamQueueMaxRetries:0` and
  restated capture counts; added H22 consuming `PatchOutcome.ModelTrace` in 0016a `RecordFallbackActivity` (one
  producer); moved fixtures to `Fixtures/GenerativePipeline/CrossWireFallback`; resolved H11 (`NewRouteTests`),
  single-cited `x07`, fixed anchors/ranges and `x05`/`x08` lines; Done-when §3/§7 updated.
- **2026-12-27 - implementation (PR #52).** Selection-based eligibility per client protocol, runner hop
  without reach-off override, pristine target-wire re-encode, `OVERLOAD_FALLBACK` trace step,
  disclosure/lease retention, delta removal, 33 cases (21 Codec + 12 Host), 9 mutation proofs,
  2 smoke checks, probes/evidence and CI capture step. The 0011a probe manifest's parity-matrix
  input hash was refreshed after the delta-row removal.
