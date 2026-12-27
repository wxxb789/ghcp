# 0011b - Request policies: modelReasoningEfforts, acceptToolReference, Responses compaction, context management and parameter filters

Status: Done (PR #51, 2026-12-27; contract lane r2; split from former 0011 under the 12 h ceiling with no waiver:
0011b ~11.0 h, band 10.25-11.75 h; series 0011a + 0011b + 0011c ~29.25 h, band 26.75-32.5 h)

Prerequisite: **0011a merged** (`goals/0011a-model-routing-policy.md`, Ready; base `main` at or after 0011a's
merge), plus **0010b** (`462beb2c`, PR #45), **0010a** (`2de43cb9`, PR #39), **0012** (`28eb2963`, PR #22),
**0009** (`fa372972`, PR #34), **0008** (merged) and **0006** (`a2763737`, PR #16). 0011b and 0011c are
independent of each other; both follow 0011a. This goal is mergeable alone.

**Split and ordering.** Second of three contracts split from former 0011 (2026-12-27, combined estimate > 12 h,
no waiver). 0011a owns model routing, D5 family fallback, compact routing and the model trace; **0011b (this
goal)** owns the request-shaping policies inside the protocol/wire layer (`modelReasoningEfforts`,
`acceptToolReference`, Responses compaction slicing, context management injection, configured parameter
filters); 0011c owns cross-wire overload fallback. No dead code, no temporary pin, no thinned rows: 0011b
starts from 0011a's `ModelRoutingPolicy` slice (for `ModelGlob`) and `RequestPolicyOptions` carries only 0011b's
seven keys. Exact case split (new): 0011b **61 Codec + 12 Host = 73 cases**, 12 mutations, 3 smoke checks;
series **141 Codec + 36 Host = 177 cases**, 31 mutations, 8 smoke checks.

**Pinned reference.** ghc-proxy at `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` (clean checkout at
`Q:/.tools/temp/ghc-proxy-ee0b3d56`, verified 2026-12-27). Repo base facts verified on `main` `462beb2c`
(2026-12-27) and stated against the 0011a starting point where 0011a changes a file.

## Why

ghc-proxy exposes five request-shaping policies that ghcp parses but ignores today: `acceptToolReference`
(opt-in `tool_reference` blocks in Anthropic `tool_result.content`, `anthropic-messages.ts:82-88`),
`modelReasoningEfforts` (per-model default when Messages `thinking.type == "enabled"` translates to Responses,
`anthropic-to-responses.ts:374-391`), and three configurable Responses shaping steps run in one fixed order
inside `shapeResponsesUpstreamPayload` (`responses-upstream.ts:33-62`): compaction slicing (latest `type:
"compaction"` input item), context management injection (`responsesApiAutoContextManagement` +
`responsesApiContextManagementModels`, threshold `floor(max_prompt_tokens * 0.9)` else 50000), and configured
parameter filters (`responsesApiParameterFilters` + `responsesApiParameterFiltersReplaceDefault`, default
`temperature`/`top_p` for reasoning models with no `*-codex` exemption by decision 16). On `462beb2c` all seven
keys are pending (`GhcpConfigKeyRegistry.cs:97-101,105,107`, owner `"0011"`, `AppliedInThisBuild = false`);
`CopilotResponsesPatchPlan.cs:122-123` carries reserved slots for the ops; `JsonPatchPredicate.
ResponsesBeforeLatestCompaction` exists but is unimplemented (`JsonRewritePredicates.cs:11-15`);
`CopilotResponsesRequestEncoder.Tools.cs:174-179` hardcodes `"high"` for `Enabled`; the Messages validator and
count_tokens handler both pass `acceptToolReference: false` (`GenerativePipelineRunner.cs:337-338`,
`MessagesCountTokensHandler.cs:109`); `CopilotModelLimits` has no `max_prompt_tokens`.

## Starting point (verified on `main` `462beb2c`, 2026-12-27; 0011a deltas noted)

- **Config.** Registry rows: `responsesApiAutoCompactInput` (`:97`), `responsesApiAutoContextManagement` (`:98`),
  `responsesApiContextManagementModels` (`:99`, `ConfigJson.TextArray`), `responsesApiParameterFilters` (`:100`,
  `ParseParameterFilters` `:167-189`: array of `{models:[>=1],params:[>=1]}`, both required),
  `responsesApiParameterFiltersReplaceDefault` (`:101`), `acceptToolReference` (`:105`, bool),
  `modelReasoningEfforts` (`:107`, object whose values must be one of `none,minimal,low,medium,high,xhigh,max`).
  `GhcpConfigFile.cs:22-53` already has the seven properties; no effective accessors. `GhcpRuntimeOptions.cs:60-69`
  carries none. `GhcpApplication.cs:87-101` does not register a policy options object. The config parser rejects
  empty `models`/`params` arrays and invalid effort levels with one warning and defaults only the bad key
  (`GhcpConfigResilienceTests.cs:88-106` pattern).
- **Messages validation and decode.** `AnthropicMessagesRequestValidator.Validate`/`ValidateSchema`
  (`AnthropicMessagesRequestValidator.cs:41-52`) already take `acceptToolReference`; `ValidateToolReferenceBlock`
  (`Blocks.cs:426-450`) emits `tool_reference blocks require acceptToolReference in config.json` when false. The
  runner passes `false` at `GenerativePipelineRunner.cs:337-338`; `MessagesCountTokensHandler.cs:109` passes
  `false`; `AnthropicMessagesAdapter.cs:16-17` defaults to false. The decoder already produces
  `ConversationPart.ToolReferencePart` (`AnthropicMessagesRequestDecoder.Parts.cs:197`) and the Chat/Responses
  encoders already flatten it to `[tool reference: <tool_name>]` with effect `lossy_tool_reference_flattened`
  (`CopilotChatRequestEncoder.Messages.cs:296-298`, `CopilotResponsesRequestEncoder.cs:503-505,631-634`,
  `ConversationFlattening.cs:61-65`); native Messages passthrough keeps the raw JSON block, so the only missing
  piece is the validator flag (plus count_tokens).
- **Reasoning effort (Messages -> Responses).** `CopilotResponsesRequestEncoder.WriteReasoning`
  (`Tools.cs:117-148`) resolves a candidate and clamps once via `CopilotResponsesPatchPlan.ClampEffort(candidate,
  profile, out clamped)`; `ResolveEffortCandidate` (`:157-181`) returns `none` for `Disabled`, explicit
  `reasoning.Effort` when present, `medium` for `Adaptive`, hardcoded `high` for `Enabled` (comment: no per-model
  overrides until 0011). `WriteReasoning` is called at `CopilotResponsesRequestEncoder.cs:105`; `Encode(request,
  profile)` is at `:26-40`; `CopilotResponsesAdapter.Encode` (`:32`), `BuildTranslated` (`:38`);
  `GenerativePipelineRunner.cs:576,590` and `TranslatedChat.cs:37-38` call them. The encoder file is **796 lines**
  (hard cap 800; loc-ratchet: files > 800 may not grow): policy additions must not grow it past 796 (see H11).
- **Responses patch plan order.** `CopilotResponsesPatchPlan.Build` (`:46-180`): op 0 legacy (`:62`), op 1 marker
  strip (`:65`), op 2 model write-back (`:68-77`), op 3 tools (`:79-91`), op 4 store (`:93-99`), op 5 unresolvable
  input filter (`:101-109`), op 6 remote image rejection (`:111-120`), op 7 model decision in runner (`:122`),
  reserved slots comment (`:122-124`), op 8 phase strip (`:126-131`), op 9 default reasoning filter
  temperature/top_p when `profile.IsReasoningModel` (`:134-152`), op 10 output-token floor (`:155-160`), op 11
  `stream:null` removal (`:162-166`), op 12 effort clamp (`:168-174`). `BuildTranslated` (`:218-286`) runs phase,
  default filter, floor, stream-null only (with comment that presence is key presence). `BuildInputTokens`
  (`:184-204`) runs only legacy, marker, store. `OpenAiResponsesRequestScanner.Scan` computes facts
  (`markerSurvivors`, `ApplyItemFilter` -> `finalItems`, `phaseCount = CountPhaseItems(finalItems)`,
  `TemperaturePresent`/`TopPPresent` from root key presence) and `OpenAiResponsesRequestFacts`
  (`OpenAiResponsesRequestFacts.cs:11-80`) exposes them. `CopilotResponsesTranslatedFacts`
  (`CopilotResponsesTranslatedFacts.cs:11-30`) has
  `PhaseCount`, `MaxOutputTokens`, `StreamNull`, `StreamTrue`, `TemperaturePresent` (always true), `TopPPresent`
  (always true), `HasAgentInitiator`, `Vision`, `Marker`; facts are assembled inline at
  `CopilotResponsesRequestEncoder.cs:109-121`.
- **JsonRewrite predicate.** `JsonPatchPredicate.ResponsesBeforeLatestCompaction` exists (`JsonPatchPredicate.cs:14`)
  and throws `Unsupported` because it is not in `JsonRewritePredicates.FactsMarked` (`JsonRewritePredicates.cs:11-15`).
  Both executors already evaluate facts-marked array predicates through
  `EvaluateFactsMarkedArrayElement`: DOM `JsonRewriteEngine.cs:304,652-653`, streaming
  `JsonRewriteStream.Arrays.cs:381-382`; `JsonRewriteStream.cs:213` rejects non-facts-marked `When` in stream
  headers only. `RequestFacts.MarkArrayElementRemoved`/`IsArrayElementRemoved` are the marks API.
- **Catalog limits.** On `462beb2c`, `CopilotModelLimits` (`ModelCatalog/CopilotModelLimits.cs`) has only
  `MaxOutputTokens` (`JsonElement`) and `ModelProfile` (`ModelResolution/ModelProfile.cs:44-55`) exposes
  `MaxOutputTokens` only. 0011b adds `MaxPromptTokens` **only if absent**: 0016a (in flight, PR #48) already
  adds `CopilotModelLimits.MaxPromptTokens` (`JsonElement`), so reuse that property when present and add only
  `ModelProfile.MaxPromptTokens` (numeric finite > 0 else null). `ModelCatalog` and mock catalogs do not send
  `max_prompt_tokens`; the default threshold 50000 applies there.
- **Config pending tests.** `GhcpConfigResilienceTests.cs:93-106`, `GhcpOptionsResolverTests.cs:217-224`,
  `ConfigCommandTests.cs:146-156` pin the pending warning; 0011a sets the seven keys to owner `"0011b"` with
  pending expectations `(0011b)`; 0011b applies them. 0011b is the goal that removes the last `0011*`-owned
  pending keys. On `462beb2c` the unapplied keys after 0011b are `m365 (0019b)` (`GhcpConfigKeyRegistry.cs:116`),
  `responsesOfficialEmulator (0015)` (`:103`) and `responsesOfficialEmulatorTtlSeconds (0015)` (`:106`); 0019b
  and 0015 will apply their own keys, so H6-H8 re-pin to the stable `responsesOfficialEmulator (0015)` (with the
  conditional fallback recorded in H6-H8).
- **Fixture roots.** `Fixtures/CopilotResponsesWire`, `Fixtures/OpenAiResponsesProtocol`,
  `Fixtures/MessagesToResponses`, `Fixtures/AnthropicMessagesProtocol`, `Fixtures/CrossWire` are frozen by
  count/provenance tests; 0011b's fixtures live under `Fixtures/ModelRoutingPolicy/RequestPolicies/` (the slice
  folder exists from 0011a, so naming guard R7 passes without a `crossSliceFixtures` entry).

## Reference map (ghc-proxy `ee0b3d56`; repo anchors on `462beb2c` + 0011a)

| ghc-proxy file:line | Behavior | Repo consumer |
|---|---|---|
| `src/ingest/validation/anthropic-messages.ts:82-88` | `tool_reference` schema requires `acceptToolReference === true`, exact message | `AnthropicMessagesRequestValidator` flag via runner + count_tokens |
| `src/routes/messages/count-tokens-handler.ts:40-57` | count_tokens ingests through the Anthropic count-tokens validator (same tool-reference rule) | `MessagesCountTokensHandler.cs:109` |
| `src/routes/messages/strategies/native-messages.ts:99`, `src/translator/anthropic/anthropic-normalizer.ts:77`, `src/translator/responses/response-items.ts:288-293` | flatten `tool_reference` to `[tool reference: <tool_name>]` on translated paths; native Messages keeps the block | existing `ConversationPart.ToolReferencePart` + `ConversationFlattening.ToolReference` + existing encoders (no new format string) |
| `src/translator/responses/anthropic-to-responses.ts:46-60,320-345,362-425` | effort candidate: `disabled -> none`; explicit `output_config.effort` wins; `adaptive -> medium`; `enabled -> reasoningEffortResolver(model) ?? medium`; clamp once to advertised levels; `summary = null` only for candidate `none` | `CopilotResponsesRequestEncoder.WriteReasoning`/`ResolveEffortCandidate` + `ClampEffort` |
| `src/routes/messages/strategy-registry.ts:148-153` | resolver = `configStore.getReasoningEffort(model)` (`model` = resolved payload model; default `high`, `config-store.ts:63-65`, `lib/config.ts:85`) | `RequestPolicyOptions.GetModelReasoningEffort(modelId)` |
| `src/transform/context-management.ts:74-92` | `compactInputByLatestCompaction`: only when `responsesApiAutoCompactInput`; array input non-empty; find last item with `type === "compaction"`; slice input at that index; removed count = index; effect only when > 0 | `OpenAiResponsesRequestScanner` (passthrough) + `CopilotResponsesTranslatedScan` (translated) + `CopilotResponsesPatchPlan` op slot before phase |
| `src/transform/context-management.ts:38-45,56-72` | `resolveResponsesCompactThreshold` + `applyContextManagement`: skip when `context_management !== undefined`; skip unless model is in `responsesApiContextManagementModels` (exact `includes`) and `responsesApiAutoContextManagement`; threshold `floor(max_prompt_tokens * 0.9)` when positive numeric else 50000; inject `[{"type":"compaction","compact_threshold":<n>}]`; effect `responses.context_management` | `ResponsesContextManagement` helper + `CopilotResponsesPatchPlan` |
| `src/transform/parameter-filter.ts:16-100,107-121` | default reasoning rule (`temperature`, `top_p`) unless `replaceDefault`; `*-codex` exemption exists in ghc-proxy but is a deleted GPT-5 shim in ghcp (decision 16, delta `gpt5-shims`); user rules add glob-matched `params`; union/dedupe; delete only keys present (`key in payload`); effect count = removed keys | `ResponsesParameterFilterResolver` + `ModelGlob` + `CopilotResponsesPatchPlan` root-key facts |
| `src/transform/responses-upstream.ts:20-61` | order: compaction -> phase -> context management -> parameter filters -> output floor -> `stream:null`; caller ops (tools/input policy/model) before it; effort clamp after in passthrough only | `CopilotResponsesPatchPlan.Build`/`BuildTranslated` op order in Scope C |
| `src/transform/responses-input.ts:25-45` | phase strip: only message items (`no type` or `type:message`) with `phase` | existing op 8, effect count adjusted after compaction |
| `src/state/config-store.ts:27-78` | defaults: `responsesApiAutoCompactInput=false`, `responsesApiAutoContextManagement=false`, `responsesApiParameterFiltersReplaceDefault=false`, `acceptToolReference=false`, `modelReasoningEfforts` absent -> `high`, model list exact `includes` | `GhcpConfigFile` effective accessors + `RequestPolicyOptions` |

## Scope

### A. Options, config and composition (0011b)

- New Kernel types (types exchanged across slices; no slice dependency on `GhcpConfiguration`):
  - `src/Ghcp/Kernel/Wire/ResponseParameterFilterRule.cs` - `public sealed record ResponseParameterFilterRule(IReadOnlyList<string> Models, IReadOnlyList<string> Params);`.
  - `src/Ghcp/Kernel/Wire/RequestPolicyOptions.cs` - immutable record/class carrying the seven configured
    settings: `bool AcceptToolReference`, `IReadOnlyDictionary<string,string> ModelReasoningEfforts`,
    `bool ResponsesApiAutoCompactInput`, `bool ResponsesApiAutoContextManagement`,
    `IReadOnlyList<string> ResponsesApiContextManagementModels`,
    `IReadOnlyList<ResponseParameterFilterRule> ResponsesApiParameterFilters`,
    `bool ResponsesApiParameterFiltersReplaceDefault`; `Default` (all off/empty; effort defaults to `high`) and
    `string GetModelReasoningEffort(string modelId)` (`TryGetValue` else `"high"`). Equality/ordinal comparisons
    for the model-id set.
- `GhcpConfigKeyRegistry.cs`: change owners to `"0011b"` and `AppliedInThisBuild = true` for
  `responsesApiAutoCompactInput`, `responsesApiAutoContextManagement`,
  `responsesApiContextManagementModels`, `responsesApiParameterFilters`,
  `responsesApiParameterFiltersReplaceDefault`, `acceptToolReference`, `modelReasoningEfforts` (no parser
  change). After 0011b no `0011a`/`0011b`-owned key is pending; `m365 (0019b)` and the two `0015` emulator keys
  remain pending until their own goals apply them.
- `GhcpConfigFile`: add `EffectiveAcceptToolReference => AcceptToolReference ?? false`,
  `EffectiveModelReasoningEfforts => ModelReasoningEfforts ?? EmptyMap`,
  `EffectiveResponsesApiAutoCompactInput => ResponsesApiAutoCompactInput ?? false`,
  `EffectiveResponsesApiAutoContextManagement => ResponsesApiAutoContextManagement ?? false`,
  `EffectiveResponsesApiContextManagementModels => ResponsesApiContextManagementModels ?? Array.Empty<string>()`,
  `EffectiveResponsesApiParameterFilters => ResponsesApiParameterFilters ?? Array.Empty<ResponsesApiParameterFilter>()`,
  `EffectiveResponsesApiParameterFiltersReplaceDefault => ResponsesApiParameterFiltersReplaceDefault ?? false`
  (read-only wrappers; no copies per request: the Hosting composition builds `RequestPolicyOptions` once).
- `GhcpRuntimeOptions`: add plain init properties for the seven raw settings (or a single config-file referenceless
  form); `StartCommand.cs` maps from `options.File` effective accessors; `Hosting/GhcpApplication.cs` constructs
  `RequestPolicyOptions` once (mapping `ResponsesApiParameterFilter` -> `ResponseParameterFilterRule`) and
  registers it as a singleton; inject it into `GenerativePipelineRunner` and `MessagesCountTokensHandler`.

### B. `acceptToolReference` (0011b)

- `GenerativePipelineRunner.ValidateRequest` Messages branch (`:337-338`): pass
  `_requestPolicies.AcceptToolReference` to both `AnthropicMessagesRequestValidator.Validate` and
  `ValidateSchema`. `MessagesCountTokensHandler.cs:109`: pass `_requestPolicies.AcceptToolReference`.
- Behavior: false -> existing 400 with exact message `tool_reference blocks require acceptToolReference in
  config.json` (no upstream call); true -> the block is accepted; decode keeps `ToolReferencePart`; native
  Messages passthrough forwards the raw block unchanged; translated Messages <-> Chat/Responses paths flatten it
  through existing kernels to `[tool reference: <tool_name>]` and keep the existing
  `lossy_tool_reference_flattened` effect (no new flattening format, no new effect name). Count tokens accepts
  the block when true and rejects when false.
- No change to `AnthropicMessagesAdapter.Validate` default parameter (test helper); production call sites pass the
  configured value.

### C. `modelReasoningEfforts` (0011b)

- `CopilotResponsesRequestEncoder.Encode(ConversationRequest request, ModelProfile profile, RequestPolicyOptions?
  policies = null)`; `policies ?? RequestPolicyOptions.Default` keeps existing test call sites and 0009/0010b
  fixture bytes identical. `CopilotResponsesAdapter.Encode` and `BuildTranslated` gain the same optional
  parameter; `GenerativePipelineRunner.cs:576,590` and `TranslatedChat.cs:37-38` pass `_requestPolicies`.
- `WriteReasoning` (`Tools.cs:117-148`) passes `request.ResolvedModel`, `profile` and `policies` to
  `ResolveEffortCandidate`; candidate resolution:
  1. `Disabled` -> `"none"` (explicit effort still ignored and counted `lossy_field_ignored:output_config.effort` as today);
  2. explicit `reasoning.Effort` -> that value;
  3. `Adaptive` -> `"medium"` (ignores `modelReasoningEfforts`; ghc-proxy hardcodes medium);
  4. `Enabled` -> `policies.GetModelReasoningEffort(request.ResolvedModel)` (configured else `"high"`; key is
     the resolved/rewritten model id, equal to `profile.ModelId` when catalog-resolved);
  5. unset mode/no effort -> `null` (no `reasoning` object).
  The single existing exit clamps via `CopilotResponsesPatchPlan.ClampEffort(candidate, profile, out clamped)` and
  writes `summary:null` iff the *candidate* (not clamped value) is `"none"`.
- No change to the passthrough Responses effort clamp (`CopilotResponsesPatchPlan` op 12); `modelReasoningEfforts`
  is only the Messages -> Responses translator default (ghc-proxy resolver is only passed by the Messages
  responses-api strategy, `strategy-registry.ts:148-153`).

### D. Responses compaction slicing (`responsesApiAutoCompactInput`)

- Predicate: add `JsonPatchPredicate.ResponsesBeforeLatestCompaction` to `JsonRewritePredicates.FactsMarked`
  (`JsonRewritePredicates.cs:11-15`). Both executors already call `EvaluateFactsMarkedArrayElement`; add a test
  through both DOM and streaming paths. No new op kind and no engine change beyond the set.
- **Passthrough facts** (`OpenAiResponsesRequestScanner`): after marker-emptied removal and the unresolvable-item
  filter (the `finalItems` list), if any surviving item has `type == "compaction"`, let `keepFrom` be the
  **index in `finalItems`** of the last such item. Mark every surviving original index at position `< keepFrom`
  with `RequestFacts.MarkArrayElementRemoved("input", JsonPatchPredicate.ResponsesBeforeLatestCompaction, index)`.
  `CompactionRemovedCount = keepFrom` (0 when no compaction item or when it is already first). The index is
  therefore computed after marker removal and after unresolvable-item filtering (the items ghc-proxy's
  `compactInputByLatestCompaction` sees after the caller's input policy).
- **Translated facts** (`CopilotResponsesTranslatedScan.Scan(encodedBody)`): the Messages -> Responses encoder can
  emit `type:"compaction"` input items (`CopilotResponsesRequestEncoder.cs:668-700`), so the translated path
  computes the same fact from the encoded `input` array (no marker/unresolvable items exist in that body):
  `keepFrom` = index of last compaction item; mark original indices `< keepFrom` on a `RequestFacts` object
  carried by `CopilotResponsesTranslatedFacts`; `CompactionRemovedCount = keepFrom`.
- **Patch plan**: `CopilotResponsesPatchPlan.Build`/`BuildTranslated` gain the policy input and, when
  `policies.ResponsesApiAutoCompactInput && compactionRemoved > 0`, add
  `JsonRewriteOp.RemoveArrayElementsWhere("input", JsonPatchPredicate.ResponsesBeforeLatestCompaction)` as the
  first policy op (after op 7 in `Build`, before the phase op), push effect
  `responses.input_compacted:<compactionRemoved>` (exactly once, before `responses.phase_filtered:<n>`), and use
  the post-compaction survivor phase count (`PhaseCountAfterCompaction`) for the phase effect. When compaction
  is off, the predicate is not in the op list and all existing facts/effects stay as today.
- Translated fact plumbing: `CopilotResponsesPatchPlan` gains `RequestFacts? PatchFacts` (null for passthrough
  - the runner already passes the scanner's `request.Facts`; set to `facts.CompactionFacts` for
  `BuildTranslated`); `GenerationPlan` gains `RequestFacts? RewriteFacts`; `Encode` (`Runner.cs:605-621`) passes
  `plan.RewriteFacts ?? request.Facts` to `JsonStreamRewriter.RewriteInto`. `PrepareTranslatedResponses`
  (`Runner.cs:563-601`) and translated Chat -> Responses branch set `RewriteFacts` from the plan. No change for
  `/responses/input_tokens`: `BuildInputTokens` (`:184-204`) runs legacy, marker, store only — compaction,
  context management and parameter filters never run there (pinned by test).
- No compaction in `BuildInputTokens`; no compaction in non-Responses wires; compaction effect only when
  `removed > 0` (ghc-proxy `if (compactedItems > 0)`).

### E. Responses context management (`responsesApiAutoContextManagement`, `responsesApiContextManagementModels`)

- Catalog: add `[JsonPropertyName("max_prompt_tokens")] public JsonElement MaxPromptTokens { get; set; }` to
  `CopilotModelLimits` **only if absent** (reuse 0016a's property when it is already there); add
  `public double? MaxPromptTokens` to `ModelProfile` (numeric finite > 0 else null; add only if absent).
  No STJ source-gen change (JsonElement property); `CopilotModelsJsonContext` already covers `CopilotModelLimits`.
- New helper `ResponsesContextManagement` (in `CopilotResponsesWire`):
  `const int DefaultCompactThreshold = 50_000; const double ThresholdRatio = 0.9;`
  `TryInject(bool enabled, IReadOnlyList<string> models, string resolvedModelId, double? maxPromptTokens, bool rootHasContextManagement, out string json)`:
  inject iff `enabled`, `models.Contains(resolvedModelId, Ordinal)` (exact string match, no globbing),
  `!rootHasContextManagement` (property presence, including `null`, counts as present); threshold =
  `(long)Math.Floor(maxPromptTokens.Value * ThresholdRatio)` when `maxPromptTokens is > 0`, else `50_000`; JSON
  bytes exact `[{"type":"compaction","compact_threshold":<threshold>}]` (integer). Effect
  `responses.context_management` (no numeric suffix), recorded when injected even if a later parameter filter
  removes the key (matching ghc-proxy's record order).
- Patch plan order: compaction, phase, **context management SetAtPath("context_management",
  JsonRewriteValue.FromRawJson(json))**, parameter filters, output floor, stream-null, effort clamp. The
  injection sees the root-key presence after compaction/phase (root keys unaffected by input slicing; use each
  path's root facts: passthrough scanner `RootKeys`; translated scanned root keys).
- `resolvedModelId` = final upstream model id used by the plan: passthrough `resolution.ResolvedModel`;
  translated `encoded body root "model"` (the encoder wrote `request.ResolvedModel`). `maxPromptTokens` =
  `profile.MaxPromptTokens` (catalog entry of the resolved model; null when unknown). Threshold is
  `(long)Math.Floor(maxPromptTokens.Value * 0.9)` for any finite `maxPromptTokens > 0`, including when the floor
  is 0 (e.g. `1 -> 0`), and `50_000` otherwise; the emitted JSON integer may be 0. Model missing from the
  catalog still matches the model list string and uses `50_000`.
- **Dashboard projections (conditional on 0016a merged, H26-H27).** Hosting's `DashboardBehaviorInput`
  initializer sets `ResponsesFiltersReplaceDefault`, `ResponsesFilters` (rules in config order, models/params
  copied), `ContextManagementEnabled`, `ContextManagementModels`, `AutoCompactInput` from
  `RequestPolicyOptions`; `DashboardBehaviorHandler` is unchanged. `DashboardModelsHandler` receives
  `RequestPolicyOptions`; `DashboardModelProjection.Project(model, responsesChatCompletionsFallback, policies)`
  computes `responsesParameterFilters` = `ResponsesParameterFilterResolver.Resolve(modelId,
  profile.IsReasoningModel, policies.ResponsesApiParameterFilters, policies.ResponsesApiParameterFiltersReplaceDefault)`
  as param names when the model's default Responses strategy is not `responses-chat-completions`, else `[]`
  (ghc-proxy `handler.ts:367`), and `contextManagement` = `!usesChatTranslation &&
  policies.ResponsesApiAutoContextManagement && policies.ResponsesApiContextManagementModels.Contains(modelId,
  Ordinal)` (`handler.ts:368`). Default policies keep 0016a's `[]`/`false` fixture bytes. If 0016a is not merged
  at implementation time, 0011b records this pending in its evidence; 0016a's implementation must follow the
  same projection.

### F. Configured Responses parameter filters (`responsesApiParameterFilters`, `responsesApiParameterFiltersReplaceDefault`)

- Reuse `ModelGlob.Matches` from 0011a (new edge `CopilotResponsesWire -> ModelRoutingPolicy`; no duplicate glob
  implementation).
- New helper `ResponsesParameterFilterResolver.Resolve(string? resolvedModelId, bool isReasoningModel,
  IReadOnlyList<ResponseParameterFilterRule> rules, bool replaceDefault)` (deterministic ordered list):
  1. when `!replaceDefault && isReasoningModel`: add `temperature` then `top_p` (**no `*-codex`/glob exemption**:
     the reference exemption is a deleted GPT-5 shim, decision 16; delta `gpt5-shims` wording updated);
  2. for each rule in array order, when `resolvedModelId` is non-null and any `rule.Models` glob matches it
     (`ModelGlob.Matches`), add each `rule.Params` entry in order;
  3. union preserving first occurrence (dedupe). When `resolvedModelId` is null no user rule matches; the default
     rule applies only when `isReasoningModel` is true (`ModelProfile.IsReasoningModel` is false for an
     unresolved model, so an unresolved profile strips nothing).
- Patch plan: for each param in resolved order, if it is present at the root of the payload about to dispatch
  (`RootKeys.Contains(param)`, including null-valued keys) or `param == "context_management"` when this plan
  injected it, add `JsonRewriteOp.RemoveAtPath(param)`; count the actually removed keys; push
  `responses.parameter_filter:<removedCount>` once when > 0 (before `responses.output_tokens_raised`). Keys are
  always deleted, never nulled.
- Facts: passthrough `OpenAiResponsesRequestFacts` gains `IReadOnlySet<string> RootKeys` (all top-level property
  names, scanner-computed) and `bool ContextManagementPresent`; translated `CopilotResponsesTranslatedFacts`
  gains `IReadOnlySet<string> RootKeys` and `string Model` from `CopilotResponsesTranslatedScan.Scan` (root
  keys include the always-written `temperature`/`top_p` null keys, so default reasoning strips both and counts
  2; a configured key the encoder never wrote is absent and not counted). Existing facts `TemperaturePresent`/
  `TopPPresent` remain for compatibility and stay consistent with `RootKeys`.
- Order of ops/effects (binding, ghc-proxy `shapeResponsesUpstreamPayload`):
  compaction -> phase -> context management -> parameter filters -> output floor -> stream-null -> effort clamp
  (passthrough only). Existing passthrough op numbers shift: compaction becomes op 7b, phase op 8, context
  management op 8b, parameter filters op 9 (default + configured union), floor op 10, stream-null op 11, effort
  clamp op 12. Existing tests that inspect the default op list without policies keep the same behavior because no
  extra op is added when disabled and the default filter produces the same `temperature`/`top_p` removals.

### G. Behavior table (binding)

| Key | Default | Behavior | Effect |
|---|---|---|---|
| `acceptToolReference` | false | Validator (Messages + count_tokens) accepts `tool_reference` blocks in `tool_result.content`; translated paths flatten to `[tool reference: <name>]`; native Messages forwards | existing `lossy_tool_reference_flattened` on translated paths |
| `modelReasoningEfforts` | `{}` | Messages -> Responses `thinking.enabled` default; explicit `output_config.effort` wins; `adaptive` = `medium`; `disabled` = `none`; single clamp to advertised levels | existing clamp effect `responses.reasoning_effort_lowered` (Build only) |
| `responsesApiAutoCompactInput` | false | Drop surviving input items before the latest `type:"compaction"` item; index after marker removal and unresolvable filter (passthrough) or in the encoded body (translated); op before phase; phase effect counts survivors | `responses.input_compacted:<n>` |
| `responsesApiAutoContextManagement` + `...Models` | false, `[]` | Inject `context_management:[{type:"compaction",compact_threshold:floor(max_prompt_tokens*0.9) or 50000}]` when enabled, exact model id in list, root lacks the key; runs after phase and before parameter filters | `responses.context_management` |
| `responsesApiParameterFilters` + `...ReplaceDefault` | `[]`, false | Default `temperature`/`top_p` for reasoning models unless replaceDefault; user glob rules union+dedupe; delete present root keys; no `*-codex` exemption; runs after context management and before output floor | `responses.parameter_filter:<n>` |
| `/responses` `input_tokens` | n/a | None of compaction/context/parameter filters run (`BuildInputTokens` unchanged) | none |

## R-COUNTS - 0011b total: Codec 61, Host 12 (73)

| Class | Project | Threshold | Composition |
|---|---|---|---|
| `ModelReasoningEffortPolicyTests` | `Ghcp.CodecTests` | 9 | enabled without config -> high; enabled configured low; enabled config keyed by other model ignored; adaptive stays medium despite config; explicit effort wins over config; disabled -> none + lossy effort; clamp configured level to advertised; clamp config above advertised max; no advertised list passes through |
| `AcceptToolReferencePolicyTests` | `Ghcp.CodecTests` | 6 | validator rejects block by default (exact message, 400); validator accepts with true; count_tokens validator rejects/accepts by flag; Messages -> Responses flatten text + effect; Messages -> Chat flatten text + effect; native Messages keeps the raw block |
| `ResponsesCompactionTests` | `Ghcp.CodecTests` | 8 | disabled leaves input; enabled drops before latest compaction; latest of several compactions wins; index after marker-removed item; index after unresolvable item filter; compaction first -> no op/effect; no compaction -> no op; effect count and phase effect counts survivors only |
| `ResponsesContextManagementTests` | `Ghcp.CodecTests` | 9 | disabled no inject; enabled+listed injects threshold 50000 exact JSON; max_prompt_tokens floor(0.9x); model not listed no inject; exact match (glob does not match); existing key preserved (including null); effect once; translated path injects too; context management runs before parameter filters and an injected key can be stripped by a user filter (both effects) |
| `ResponsesParameterFilterPolicyTests` | `Ghcp.CodecTests` | 11 | non-reasoning default no strip; reasoning default strips temperature/top_p; only present keys removed/counted; replaceDefault disables default; user glob strips params; all matching rules union; overlapping params dedupe and count once; `*-codex` reasoning model still strips top_p (no exemption); order: context management then filters then output floor; translated path uses root-key presence (null temp/top_p removed, absent configured key not counted); `BuildInputTokens` applies none of the policies |
| `RequestPolicyConfigTests` | `Ghcp.CodecTests` | 10 | defaults of all seven keys; acceptToolReference parse; modelReasoningEfforts valid map; invalid effort level warns/defaults; autoCompact bool; autoContext + models parse; parameterFilters parse; invalid parameterFilters shape warns/defaults; replaceDefault bool; all seven keys applied (owner `0011b`, no pending warning) |
| `RequestPolicyThresholdsTests` | `Ghcp.CodecTests` | 1 | committed `count-thresholds.json` equals parsed oracle rows (Codec 61, Host 12) |
| `RequestPolicyMutationPlanTests` | `Ghcp.CodecTests` | 1 | planned mutation ids unique, `caught`, red+green logs exist (early return only while plan file absent) |
| `RequestPolicyProvenanceTests` | `Ghcp.CodecTests` | 3 | fixture files under `Fixtures/ModelRoutingPolicy/RequestPolicies` claimed exactly once with matching sha256; probe manifests/generators sha claims; then the three 0011b smoke names `pass` in the smoke artifact (early return only while smoke artifact absent after every other assertion) |
| `RequestPolicyMatrixCoverageTests` | `Ghcp.CodecTests` | 3 | every 0011b parity-matrix row and config-key row maps to a test class in R-COUNTS; every config key owned `0011b` is applied and covered; every behavior-table row maps to at least one class |
| `RequestPolicyParityTests` | `Ghcp.HostTests` | 12 | default rejects tool_reference 400; acceptToolReference forwards native Messages block; translated Messages -> Responses flattens and declares tool; count_tokens accepts only when configured; Messages -> Responses thinking enabled uses configured effort; same without config uses high; adaptive stays medium despite config; explicit effort wins; compaction drops input before latest compaction upstream; context management injects threshold 50000 upstream; custom parameter filter strips configured params (plus default reasoning params); replaceDefault true keeps top_p while user removes temperature |

## Fixtures, probes and oracles (0011b)

- New fixture subfolder `tests/Ghcp.CodecTests/Fixtures/ModelRoutingPolicy/RequestPolicies/` (never edited by
  0011a/0011c): `reasoning-effort.cases.json`, `compaction.cases.json`,
  `context-management.cases.json`, `parameter-filters.cases.json`, `accept-tool-reference.cases.json`,
  `config.cases.json`. All table-driven tests read a named case and assert the exact expected JSON/effects; the
  fixtures carry no timestamps or environment-dependent values.
- `docs/evidence/0011b-request-policies/probes/`:
  - `parse-request-policy-tables.ts` (mdast + GFM) parses this file's R-COUNTS and mutation tables into
    `probes/matrix-rows.oracle.json` and `probes/count-thresholds.oracle.json`;
  - `parse-reference-request-policy.ts` (TypeScript compiler API) reads ghc-proxy
    `src/transform/{parameter-filter,context-management,responses-input,responses-upstream}.ts`,
    `src/translator/responses/anthropic-to-responses.ts`, `src/state/config-store.ts`,
    `src/ingest/validation/anthropic-messages.ts` and `src/routes/messages/count-tokens-handler.ts`, asserts the
    pinned hashes and emits `probes/reference-policy.oracle.json` (constants, order, defaults, message text);
  - `claim-fixtures.ts` hashes every file under `Fixtures/ModelRoutingPolicy/RequestPolicies` into
    `probes/fixtures.manifest.json` (`oracleSource: "hand-authored"`) and emits one manifest per oracle;
  - `check-generators.ts` records every probe's import closure in `probes/generators.check.json`.
- Frozen 0008/0009/0010a/0010b/0012 fixture trees and oracles stay byte-identical: default
  `RequestPolicyOptions` reproduces today's bytes/effects.

## Smoke cases (published binary, every tier-1 RID; 0011b adds 3)

`.harness/SmokeRequestPolicy.fs` (`SmokeRequestPolicy.run root ghcp.Executable mock.Executable results`) compiled
after `SmokeModelRouting.fs` in `.harness/Ghcp.Harness.fsproj` and called from `.harness/Smoke.fs` after
`SmokeModelRouting.run`. Mock catalogue as in 0011a (`gpt-4.1` chat+responses, reasoning_effort low/medium/high,
limits max_output_tokens 32000, no max_prompt_tokens).

| Smoke case name | Config | Request | Assertions |
|---|---|---|---|
| `responses-auto-compact-input` | `{"responsesApiAutoCompactInput":true}` | `POST /v1/responses`, model `gpt-4.1`, `store:false`, `input:[{message user pre},{type:"compaction",encrypted_content:"cipher"},{message user post}]` | status 200; capture `/responses` body `input` has 2 items (compaction then post message); pre message absent |
| `responses-context-management-config` | `{"responsesApiAutoContextManagement":true,"responsesApiContextManagementModels":["gpt-4.1"]}` | `POST /v1/responses`, model `gpt-4.1`, `store:false`, `input:"hi"` | status 200; capture `/responses` body has `context_management:[{"type":"compaction","compact_threshold":50000}]` |
| `accept-tool-reference-count` | `{"acceptToolReference":true}` | `POST /v1/messages/count_tokens`, model `claude-sonnet-4.5`, `tools:[{"name":"lookup","input_schema":{"type":"object"}}]`, user message content `[{"type":"tool_result","tool_use_id":"t1","content":[{"type":"tool_reference","tool_name":"lookup"}]}]` | status 200 with numeric `input_tokens` (no 400 validation error) |

`docs/evidence/0011b-request-policies/smoke-expected.json` lists those exact three names; earlier smoke cases
stay unchanged.

## Section H pins (every existing test/file this implementation edits, and why)

| # | File / symbol | Pin and required change |
|---|---|---|
| H1 | `src/Ghcp/Features/GhcpConfiguration/GhcpConfigKeyRegistry.cs:97-101,105,107` | owner `"0011b"`, `AppliedInThisBuild = true` for the seven keys; parsers unchanged |
| H2 | `src/Ghcp/Features/GhcpConfiguration/GhcpConfigFile.cs:22-53` | add the seven `Effective*` accessors; no change to parse results |
| H3 | `src/Ghcp/Features/GhcpConfiguration/GhcpRuntimeOptions.cs:60-69` | add the seven raw init properties |
| H4 | `src/Ghcp/Features/StartCommand/StartCommand.cs:461-475` | map the seven raw fields from `options.File` |
| H5 | `src/Ghcp/Hosting/GhcpApplication.cs:87-101` | build/register `RequestPolicyOptions`; pass to `GenerativePipelineRunner` and `MessagesCountTokensHandler` |
| H6 | `tests/Ghcp.CodecTests/GhcpConfigResilienceTests.cs:93-106` | re-pin to the no-0011/0011b-pending world: config `{"responsesOfficialEmulator":true,"upstreamQueueConcurrency":1}` -> pending exactly `["responsesOfficialEmulator (0015)"]`. Conditional fallback if 0015 has already applied that key: use `responsesOfficialEmulatorTtlSeconds (0015)` if still pending, else `m365 (0019b)` if 0019b has not merged; if none remains, assert `DescribePendingKeys` equals the registry-derived pending list and record the chosen key in evidence |
| H7 | `tests/Ghcp.CodecTests/GhcpOptionsResolverTests.cs:217-224` | re-pin fixture to `{"responsesOfficialEmulator":true}` and expected warning `config.json keys not applied yet: responsesOfficialEmulator (0015)`; same conditional fallback key as H6 if 0015 applied it |
| H8 | `tests/Ghcp.HostTests/ConfigCommandTests.cs:146-156` | re-pin fixture to `{"responsesOfficialEmulator":true,"upstreamQueueConcurrency":1}` and expected `config.json keys not applied yet: responsesOfficialEmulator (0015)`; same conditional fallback key as H6 if 0015 applied it |
| H9 | `src/Ghcp/Features/GenerativePipeline/GenerativePipelineRunner.cs` (`:34-36,:337-338,:506,:576,:590` and constructor), `GenerativePipelineRunner.TranslatedChat.cs:37-38` | ctor gets `RequestPolicyOptions`; Messages validator passes `AcceptToolReference`; Responses adapter calls pass policies; translated plan sets `RewriteFacts` from `plan.PatchFacts` |
| H10 | `src/Ghcp/Features/MessagesCountTokens/MessagesCountTokensHandler.cs:109,159` and constructor | ctor gets `RequestPolicyOptions` after existing parameters (after 0016a's optional `RequestActivityAccessor?` if merged); validator passes `AcceptToolReference` |
| H11 | `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesRequestEncoder.cs:105,109-121` (796 lines), `.Tools.cs:117-181`, `CopilotResponsesAdapter.cs:25-38`, `CopilotResponsesPatchPlan.cs:46-180,218-286`, `CopilotResponsesTranslatedFacts.cs`, new `CopilotResponsesPatchPlan.Policies.cs`, `CopilotResponsesTranslatedScan.cs`, `ResponsesContextManagement.cs`, `ResponsesParameterFilterResolver.cs` | optional `RequestPolicyOptions?` parameters (default `RequestPolicyOptions.Default`) on public encode/build entry points; **extract the translated-facts initializer (`CopilotResponsesRequestEncoder.cs:109-121`) into a new partial `CopilotResponsesRequestEncoder.Facts.cs`** so the main file stays <= 796 lines (never > 800); `GenerationPlan` (not `PatchOutcome`) carries `RequestFacts? RewriteFacts`, set from `plan.PatchFacts` on the translated paths |
| H12 | `src/Ghcp/Features/OpenAiResponsesProtocol/OpenAiResponsesRequestFacts.cs` + `OpenAiResponsesRequestScanner.cs` | add `RootKeys`, `ContextManagementPresent`, `CompactionRemovedCount`, `PhaseCountAfterCompaction`; compute compaction marks on `finalItems` (after marker + unresolvable filter); no validator change |
| H13 | `src/Ghcp/Kernel/JsonRewrite/JsonRewritePredicates.cs:11-15` | add `JsonPatchPredicate.ResponsesBeforeLatestCompaction` to `FactsMarked`; DOM/stream executors already dispatch it (`JsonRewriteEngine.cs:304,653`, `JsonRewriteStream.Arrays.cs:381`) |
| H14 | `src/Ghcp/Features/ModelCatalog/CopilotModelLimits.cs`, `src/Ghcp/Features/ModelResolution/ModelProfile.cs` | `MaxPromptTokens` `JsonElement` on limits **only if absent** (reuse 0016a's existing property when merged); numeric > 0 `ModelProfile.MaxPromptTokens` accessor (add only if absent) |
| H15 | `.harness/slice-dependencies.txt`, `docs/design/slice-map.md` | add `CopilotResponsesWire -> ModelRoutingPolicy` (for `ModelGlob`) after the last existing edge/row; update the `CopilotResponsesWire` slice-map row; `RequestPolicyOptions`/`ResponseParameterFilterRule` are Kernel/Wire types (no slice edge) |
| H16 | `tests/Ghcp.CodecTests/CodecTestTimeoutPolicyTests.cs`, `tests/Ghcp.HostTests/HostTestTimeoutPolicyTests.cs:17-47` | add the ten new Codec classes; add `typeof(RequestPolicyParityTests)` to `OtherChangedTests` |
| H17 | `tests/Ghcp.HostTests/HostFixture.cs:88-131,177-236` | add the seven policy params to `BuildOptions`/`StartAsync` after the last existing optional parameters and map to `GhcpRuntimeOptions` |
| H18 | `.github/workflows/ci.yml` (after the last existing capture step; currently 0011a when merged, else 0013b) | add `Capture Goal 0011b filtered test counts` with `--trx artifacts/counts/0011b --thresholds docs/evidence/0011b-request-policies/count-thresholds.json` |
| H19 | `.harness/Ghcp.Harness.fsproj`, `.harness/Smoke.fs` | compile/call `SmokeRequestPolicy` after the last existing smoke registration/call (after `SmokeModelRouting` when 0011a is merged, else after `SmokeAccountRegistry`/0016a's smoke) |
| H20 | `.harness/NamingGuard.fs:245-255` | no change: `Fixtures/ModelRoutingPolicy/RequestPolicies` sits under the mirrored slice folder (R7) |
| H21 | `docs/design/parity-matrix.md:97,100,220` and new config-key row | row 97 tag `0011b`; row 100 second half (`modelReasoningEfforts`, `acceptToolReference`) tag `0011b`; `gpt5-shims` delta reason mentions the deleted `*-codex` `top_p` exemption (0011b); add config-key row for the seven keys (owner `0011b`, applied, defaults) |
| H22 | `docs/design/canonical-ir.md:823-828` | configurable Responses ops: list compaction -> phase -> context management -> parameter filters -> output floor, predicate `ResponsesBeforeLatestCompaction` facts marks, root-key presence, and `/responses/input_tokens` exclusion; cite 0011b |
| H23 | `docs/design.md` row / `docs/design/aot-and-dependencies.md` / `security.md` / `performance.md` / `harness-and-ci.md` | row status Done on merge only; no new package, secret, benchmark, CLI flag or guard command |
| H24 | `.harness/evidence-frozen.txt` | append `0011b-request-policies` at merge |
| H25 | Frozen 0008/0009/0010a/0010b fixture tests (`CopilotResponsesWireRequestTests`, `MessagesToResponsesRequestTests`, `CrossWireFixture`, `ResponsesTestKit`) | compile unchanged because `RequestPolicyOptions?` is optional with `Default`; no fixture file edit; existing default behavior assertions stay green |
| H26 | `src/Ghcp/Hosting/GhcpApplication.cs` dashboard `DashboardBehaviorInput` initializer and `DashboardModelsHandler` registration (0016a, conditional on merge) | populate `ResponsesFiltersReplaceDefault`, `ResponsesFilters` (config order), `ContextManagementEnabled`, `ContextManagementModels`, `AutoCompactInput` from `RequestPolicyOptions`; pass `RequestPolicyOptions` into `DashboardModelsHandler`; no handler schema change; default policies keep 0016a fixture bytes |
| H27 | `src/Ghcp/Features/DashboardModels/DashboardModelsHandler.cs`, `DashboardModelProjection.cs` (0016a, conditional on merge) | add `RequestPolicyOptions` parameter; compute `responsesParameterFilters` (param names from `ResponsesParameterFilterResolver.Resolve` when default Responses strategy is not `responses-chat-completions`, else `[]`) and `contextManagement` (`!usesChatTranslation && policies.ResponsesApiAutoContextManagement && policies.ResponsesApiContextManagementModels.Contains(modelId, Ordinal)`); add conditional assertions in existing `RequestPolicyParityTests` cases (no count change); if 0016a not merged, record pending and 0016a's implementation follows this projection |

## Mutation plan (0011b: 12 ids, `p01`-`p12`; one physical line each under `src/`, restored before green)

| Id | Planned mutation (`src/...:<line>`) | One-line change | Red proof test |
|---|---|---|---|
| `p01` | `src/Ghcp/Features/GenerativePipeline/GenerativePipelineRunner.cs:337` | `acceptToolReference: _requestPolicies.AcceptToolReference` -> `acceptToolReference: false` | `Ghcp.HostTests.RequestPolicyParityTests.MessagesToolReferenceForwardedWhenAccepted` |
| `p02` | `src/Ghcp/Features/MessagesCountTokens/MessagesCountTokensHandler.cs:109` | `acceptToolReference: _requestPolicies.AcceptToolReference` -> `acceptToolReference: false` | `Ghcp.HostTests.RequestPolicyParityTests.CountTokensAcceptsToolReferenceOnlyWhenConfigured` |
| `p03` | `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesRequestEncoder.Tools.cs:<line>` | configured lookup in `Enabled` branch -> `return "high";` | `Ghcp.CodecTests.ModelReasoningEffortPolicyTests.EnabledUsesConfiguredEffort` |
| `p04` | `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesRequestEncoder.Tools.cs:<line>` | `return "medium";` (adaptive) -> `return policies.GetModelReasoningEffort(modelId);` | `Ghcp.CodecTests.ModelReasoningEffortPolicyTests.AdaptiveStaysMediumDespiteConfig` |
| `p05` | `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesPatchPlan.Policies.cs:<line>` | `if (compactionRemoved > 0)` -> `if (compactionRemoved < 0)` | `Ghcp.CodecTests.ResponsesCompactionTests.DropsItemsBeforeLatestCompaction` |
| `p06` | `src/Ghcp/Features/OpenAiResponsesProtocol/OpenAiResponsesRequestScanner.cs:<line>` | compaction scan over `finalItems` -> `markerSurvivors` | `Ghcp.CodecTests.ResponsesCompactionTests.IndexIsComputedAfterMarkerRemoval` |
| `p07` | `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesPatchPlan.Policies.cs:<line>` | drop `policies.ResponsesApiAutoContextManagement &&` from the context-management condition | `Ghcp.CodecTests.ResponsesContextManagementTests.DisabledDoesNotInject` |
| `p08` | `src/Ghcp/Features/CopilotResponsesWire/ResponsesContextManagement.cs:<line>` | `DefaultCompactThreshold = 50_000` -> `60_000` | `Ghcp.CodecTests.ResponsesContextManagementTests.DefaultThresholdIs50000` |
| `p09` | `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesPatchPlan.Policies.cs:<line>` | `!factsRootKeys.Contains("context_management")` -> `true` | `Ghcp.CodecTests.ResponsesContextManagementTests.ExistingContextManagementPreserved` |
| `p10` | `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesPatchPlan.Policies.cs:<line>` | `profile.IsReasoningModel` in the default-filter condition -> `false` | `Ghcp.CodecTests.ResponsesParameterFilterPolicyTests.DefaultStripsTemperatureAndTopPForReasoningModel` |
| `p11` | `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesPatchPlan.Policies.cs:<line>` | `!policies.ResponsesApiParameterFiltersReplaceDefault` in the condition -> `true` | `Ghcp.CodecTests.ResponsesParameterFilterPolicyTests.ReplaceDefaultDisablesDefaultWithoutRules` |
| `p12` | `src/Ghcp/Features/CopilotResponsesWire/ResponsesParameterFilterResolver.cs:<line>` | `if (ModelGlob.Matches(pattern, resolvedModelId))` -> `if (pattern.Length < 0)` | `Ghcp.CodecTests.ResponsesParameterFilterPolicyTests.UserGlobRuleStripsParams` |

All 12 are planned `caught` (0 `not run`); mutate production code only, one mutation per run, committed SHAs,
restore before green; `RequestPolicyMutationPlanTests` asserts uniqueness/caught/logs.

## Done when

1. **Judging artifact.** `build.fsx gate --group all` green locally (`env -u CI -u GITHUB_ACTIONS NuGetAudit=false`),
   `git diff --check` clean.
2. **R-COUNTS.** `RequestPolicyThresholdsTests` passes; `count-thresholds.json` has the 10 rows above (Codec 61 +
   Host 12 = 73); CI capture step (H18) passes on every tier-1 RID; `trx-counts --capture --trx
   artifacts/counts/0011b --thresholds docs/evidence/0011b-request-policies/count-thresholds.json`.
3. **Behavior must-fail (base: current `main` after 0011a; zero-match on `462beb2c` also valid since the classes
   do not exist there).** Real TRX commands:
   - each new Codec class (`ModelReasoningEffortPolicyTests`, `AcceptToolReferencePolicyTests`,
     `ResponsesCompactionTests`, `ResponsesContextManagementTests`, `ResponsesParameterFilterPolicyTests`,
     `RequestPolicyConfigTests`, `RequestPolicyThresholdsTests`, `RequestPolicyMutationPlanTests`,
     `RequestPolicyProvenanceTests`, `RequestPolicyMatrixCoverageTests`) with
     `dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -c Release -- --treenode-filter
     "/*/*/<Class>/*" --report-trx --report-trx-filename base-<Class>.trx --results-directory
     artifacts/0011b/base` exits 8 on the base (`@total = 0`) and exits 0 on head with the counts above.
   - `RequestPolicyParityTests` (Host) exits 8 on base (`@total = 0`), exits 0 on head with 12 passed.
   - Existing updated tests: base display names are the real ones from `462beb2c`
     (`Ghcp.CodecTests.GhcpConfigResilienceTests.PendingKeysAreListedOnceWithTheirGoals`,
     `Ghcp.CodecTests.GhcpOptionsResolverTests.PendingKeysWarnOnce`,
     `Ghcp.HostTests.ConfigCommandTests.PendingKeysPrintOneWarningNamingAllOfThem`); after 0011a they expect
     `(0011b)`, on head they expect the H6-H8 re-pin (`responsesOfficialEmulator (0015)` or its recorded
     conditional fallback key). New tests prove the applied keys; no frozen oracle changes.
   - `build.fsx smoke --json artifacts/0011b/base/smoke.json` lacks the three 0011b names; the STJ read assertion
     (all three `pass`) is red on base and green on head.
4. **Evidence.** `docs/evidence/0011b-request-policies.md` + directory: `count-thresholds.json`,
   `smoke-expected.json`, `probes/*` manifests/oracles/generators, `mutations/` with `p01`-`p12` descriptors and
   red/green TRX, `## Mutation proofs` table all `red`. `env -u CI -u GITHUB_ACTIONS -u GHCP_CI_CODE_COMMIT
   NuGetAudit=false dotnet fsi build.fsx evidence-guard --json` findings `[]`.
5. **Self-test.** No new harness rule/case; the existing eight cases (`evidence-guard.pass`,
   `evidence-guard.goal-status`, `trx-counts.provenance`, `trx-counts.incomplete`, `trx-counts.zero-match`,
   `trx-counts.class-scope`, `trx-counts.threshold-shape`, `cli.zero-match-filter`) run green.
6. **Smoke.** `responses-auto-compact-input`, `responses-context-management-config`,
   `accept-tool-reference-count` pass on every tier-1 RID; earlier smoke cases stay green.
7. **Frozen bytes.** No `tests/Ghcp.CodecTests/Fixtures/{OpenAiResponsesProtocol,CopilotResponsesWire,
   MessagesToResponses,CrossWire,AnthropicMessagesProtocol}` file changes; all existing protocol tests pass
   unchanged; `CopilotResponsesRequestEncoder.cs` line count <= 796 (never > 800).
8. **Merge.** Squash title `feat: Goal 0011b Request policies: effort, tool reference, Responses shaping (#N)`;
   merge PR marks `Done` in `Status:` and the `docs/design.md` cell and appends `0011b-request-policies` to
   `.harness/evidence-frozen.txt`. Do not merge.
9. **Stop and report** before code if: the pinned ghc-proxy checkout is unclean or not at `ee0b3d56`; an
   existing fixture/protocol test cannot stay byte-identical with default options; the 796-line encoder cannot
   be kept <= 796 with the partial extraction; no pending key remains for H6-H8; or a guard would require editing
   a frozen Done goal. If 0016a is merged with a different dashboard handler/projection shape than H26-H27,
   reconcile (reuse its fields and `MaxPromptTokens`), do not add a parallel field.

## Out of scope (0011b)

Model routing/D5/compact/trace (0011a); cross-wire overload fallback (0011c); multi-account routing;
dashboard observability (0016a/b/c) except the conditional projection/input wiring in H26-H27; M365 config;
any new HTTP route, CLI flag, package or guard; changing the
`responsesApiParameterFilters` parser rules (already validated) or the `Claude`/Chat wire shaping.

## Design-doc edits the implementation PR makes (same PR)

- `docs/design.md`: row 0011b status -> Done at merge.
- `docs/design/parity-matrix.md`: row 97 tag `0011b`; the `modelReasoningEfforts`/`acceptToolReference` row tag
  `0011b`; `gpt5-shims` delta text mentions deleting the `*-codex` `top_p` exemption; config-key row for the
  seven keys (owner `0011b`, applied, defaults, no CLI flag).
- `docs/design/canonical-ir.md`: configurable Responses ops section (order, predicate facts marks, root-key
  presence, translated root keys, `/responses/input_tokens` exclusion).
- `docs/design/slice-map.md` + `.harness/slice-dependencies.txt`: `CopilotResponsesWire -> ModelRoutingPolicy`.
- `aot-and-dependencies.md`, `security.md`, `performance.md`, `harness-and-ci.md`: no change.
- `.harness/evidence-frozen.txt`: append `0011b-request-policies` at merge.

## Size (honest re-cost; no waiver)

| Item | Hours | Basis |
|---|---|---|
| A: 7 config keys owners/effective/options/DI + `RequestPolicyOptions` + `ResponseParameterFilterRule` + Hosting mapping | 1.5 | seven additions but all linear; 0011a precedent for the same wiring |
| B: `acceptToolReference` runner + count_tokens validator flags + tests | 0.75 | two call sites + validator already exists |
| C: `modelReasoningEfforts` encoder wiring + partial extraction to protect the 796-line cap | 1.0 | small logic, careful LOC split |
| D: compaction facts (scanner + translated scan + predicate set + plan op/effects/order) | 1.25 | new scan/plumbing; one predicate set change |
| E: context management (catalog limit, profile accessor, helper, injection/filter interplay) | 1.0 | helper + catalog property |
| F: parameter filters (resolver, root-key facts, translated root keys, order, replaceDefault, no codex exemption) | 1.5 | largest logic piece, still one helper + plan ops |
| G: tests - 10 Codec classes (61 cases) + Host (12) + 6 fixture tables | 2.0 | 73 cases, mostly table-driven; 0010b 171 cases in 22 h as yardstick |
| H: evidence - probes, oracles, thresholds, 12 mutations (red/green TRX), 3 smoke, base-red, evidence md | 1.5 | 12 mutations ~1.5 h using the 0011a harness |
| I: design docs, PR, local gate and fix-ups | 0.25 | small |
| J: conditional 0016a dashboard projections (H26-H27: behavior input fields, model projection filters/context) | 0.25 | two small edits, only when 0016a is merged |
| **Total** | **11.0 h** (band **10.25-11.75 h**) | 73 cases, 12 mutations, 3 smoke; under 12 h, no waiver |

Yardstick (merged goals only; 0016a is still in flight and no observed actual is used): 0010b 22 h for 171
cases + 14 mutations + 2 new codecs (waived); 0012 22 h for the queue/recovery/fallback subsystem; 0011b has
73 cases, 12 mutations, no new HTTP route and no F# harness rule, but five distinct seam files in three slices
and the LOC-constrained encoder; 11.0 h is honest. Seam check: further splitting would separate the
Responses shaping trio from config/effort/acceptToolReference and duplicate the config-owner/test-pin churn
(config pending tests updated once more) without reducing total effort; no split, no waiver.

## Change log

- **2026-12-27 - activation round (contract lane r1).** Created from former 0011 by the 3-way split; contract
  pinned to `main` `462beb2c` + ghc-proxy `ee0b3d56`: config keys 7, scope A-G (options, acceptToolReference,
  modelReasoningEfforts, compaction with post-marker/unresolvable index, context management threshold/JSON,
  parameter filters union/dedupe/no `*-codex` exemption, fixed order), R-COUNTS (73 cases: 61 Codec + 12 Host),
  three smoke names, Section H pins H1-H25, twelve mutations `p01`-`p12` with named proof tests, base-red plan,
  design-doc edits and size **10.75 h (band 10.0-11.75 h, no waiver)**. No placeholder figures; no product code.
- **2026-12-27 - contract review r1 fixes (r2).** Corrected the pending-key world (three non-0011 keys remain on
  `462beb2c`; 0019b/0015 apply their own) and re-pinned H6-H8 to `responsesOfficialEmulator (0015)` with a
  recorded conditional fallback; made `MaxPromptTokens` add-only-if-absent and reused 0016a's limits property;
  assigned conditional 0016a dashboard projections (behavior input + model filters/context) to 0011b (H26-H27);
  aligned `RewriteFacts` to `GenerationPlan`; removed draft deliberation in E/F with single threshold/no-match
  rules; fixed context-management/responses-upstream anchors; pinned shared-file placement after the last
  existing item; size **11.0 h, band 10.25-11.75 h**.
- **2026-12-27 - implementation (PR #51).** Implemented the seven request-policy config keys, acceptToolReference
  validation/forwarding, modelReasoningEfforts, Responses compaction slicing, context management injection and
  configured parameter filters, with 61 Codec + 12 Host cases, 12 mutation proofs (`p01`-`p12`), probes, smoke
  registration and the CI capture step. 0016a is not merged at base `984df9ab`, so H26-H27 remain pending and
  are recorded in `docs/evidence/0011b-request-policies.md`.
