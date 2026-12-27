# 0011a - Model routing policy: modelRewrites, D5 family fallback on all scopes, compact small-model routing, model trace

Status: Done (PR #50, 2026-12-27; contract lane r2; split from former 0011 under the 12 h ceiling with no waiver:
0011a ~11.0 h, band 10.25-11.75 h; series 0011a + 0011b + 0011c ~29.25 h, band 26.75-32.5 h)

Prerequisite: **0010b merged** (`462beb2c`, PR #45), plus **0010a** (`2de43cb9`, PR #39), **0012**
(`28eb2963`, PR #22), **0006** (`a2763737`, PR #16) and **0005** (`a7a9701b`, PR #15). Base for
implementation: `main` at or after `462beb2c`. This is the first of three contracts split from former 0011
at the three clean seams recorded below; [0011b](0011b-request-policies.md)
and [0011c](0011c-cross-wire-overload-fallback.md) depend on this goal for the trace type and config
ownership. **Ordering:** 0011a -> 0011b and/or 0011c (0011b and 0011c are independent of each other).
Every contract is mergeable alone.

**Split and ordering.** Split former 0011 (2026-12-27, no waiver; combined estimate > 12 h) at three clean seams
with no dead code, no temporary pin and no thinned rows:

- **0011a (this goal):** model routing before wire selection - `modelRewrites` (glob first-match,
  target dash/dot normalization), D5 Claude family fallback on Chat/Messages/Responses scopes,
  `/v1/messages` compact small-model routing (`smallModel`, `compactUseSmallModel`), and the model
  trace (`ModelResolutionResult.Steps`, `PatchOutcome.ModelTrace`, `ModelTraceStep` tags including
  `MODEL_RESOLVE`). Conditional 0016a reconciliation (H27-H29) projects these steps once to request
  activity and the dashboard behavior input when 0016a is merged; cross-route `modelRewrites` wiring
  (images/decisions/systemone) is owned here (H30, conditional on those route handlers existing).
- **0011b:** request-shaping policies - `modelReasoningEfforts`, `acceptToolReference`, Responses
  compaction (`responsesApiAutoCompactInput`), context management (`responsesApiAutoContextManagement`,
  `responsesApiContextManagementModels`) and configured parameter filters (`responsesApiParameterFilters`,
  `responsesApiParameterFiltersReplaceDefault`). It consumes 0011a's model trace/config ownership; it adds no
  routing behavior.
- **0011c:** cross-wire overload fallback - selection-based eligibility, pristine re-resolution/re-selection/
  re-encode on the target wire, one dispatch, disclosure, lease, `OVERLOAD_FALLBACK` trace step, removal of the
  `overload-fallback-cross-wire-pending` delta.

Exact case split (new): 0011a **59 Codec + 12 Host = 71 cases**, 10 mutations, 3 smoke checks; 0011b **61 Codec
+ 12 Host = 73 cases**, 12 mutations, 3 smoke checks; 0011c **21 Codec + 12 Host = 33 cases**, 9 mutations,
2 smoke checks; series **141 Codec + 36 Host = 177 cases**, 31 mutations, 8 smoke checks.

**Pinned reference.** ghc-proxy at `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` (clean checkout at
`Q:/.tools/temp/ghc-proxy-ee0b3d56`, verified 2026-12-27). Every rule, message and threshold below cites that
commit. Repo base facts verified on `main` `462beb2c` (2026-12-27).

## Why

ghc-proxy rewrites the model id before any lookup (`model-rewrite.ts`), falls a non-catalog Claude family id back to
a configured default (`model-resolver.ts`), and routes Claude Code compact requests on `/v1/messages` to a configured
small model (`request-model-policy.ts`). On `main` `462beb2c` none of the three works: `modelRewrites`, `smallModel`
and `compactUseSmallModel` are pending config keys owned by `"0011"` (`GhcpConfigKeyRegistry.cs:93-95,108`);
`ModelResolver.Resolve` applies `ClaudeFamilyTable` only for `ModelResolutionScope.Messages`
(`ModelResolver.cs:47-53`), so Chat and Responses family ids stay unresolved; there is no compact routing, no
`ModelTraceStep`/`Steps`, and `PatchOutcome` (`PatchOutcome.cs:7-15`) carries no model trace. D5 in
[design.md](../docs/design.md) is a recorded deliberate delta: family fallback applies on every generative path.

## Starting point (verified on `main` `462beb2c`, 2026-12-27)

- **Config.** `GhcpConfigKeyRegistry.cs:93-95,108`: `modelFallback` owner `"0011"`, applied (`true`), parse
  `ParseModelFallback` (lines 134-145); `smallModel` (`ConfigJson.Text`), `compactUseSmallModel` (`ConfigJson.Bool`)
  and `modelRewrites` (`ParseModelRewrites`, lines 190-207) are owner `"0011"`, `AppliedInThisBuild = false`, so
  they are parse-only and warn once via `DescribePendingKeys`. `GhcpConfigFile` already has `ModelFallback`
  (`:12`), `SmallModel` (`:15`), `CompactUseSmallModel` (`:17`), `ModelRewrites` (`:53`); no effective accessors for
  the three routing keys. `GhcpRuntimeOptions.cs:62` carries `ModelFallback` only. `StartCommand.cs:461` maps
  `ModelFallback`; `GhcpApplication.cs` (`src/Ghcp/Hosting/GhcpApplication.cs:87-101`) registers
  `ModelFallbackSelection`, `ModelResolver`, `GenerativePipelineRunner` and `MessagesCountTokensHandler`; no
  `ModelRoutingOptions` exists. `GhcpConfigResilienceTests.cs:93-106`, `GhcpOptionsResolverTests.cs:217-224`,
  `ConfigCommandTests.cs:146-156` pin the current pending-key warning text (`... (0011)`).
- **Resolution.** `ModelResolver.Resolve` (`ModelResolver.cs:24-57`): exact catalog id (`:29-33`), dash/dot
  normalized (`:35-45`), then `scope == ModelResolutionScope.Messages && ClaudeFamilyTable.TryResolve(...)`
  (`:47-53`), else unchanged `Exact`. `ModelResolutionResult` (`ModelResolutionResult.cs:5-28`) has
  `RequestedModel`, `ResolvedModel`, `Model`, `Reason`, `Changed`; no steps. `ModelResolutionReason` is
  `Exact`/`Normalized`/`Family`. `ModelResolutionScope` (`ModelResolutionScope.cs`) is already
  `Chat`/`Messages`/`Responses`. `ClaudeFamilyResolutionTests.cs:64-77` pins `ChatScopeSkipsFamilyMapping`;
  `ClaudeFamilyRoutingPinTests.cs` pins Messages-scope routing only.
- **Runner.** `GenerativePipelineRunner.cs`: `ValidateRequest` (`:285-377`) resolves Chat inside the branch
  (`:307`, `:332`) to pick strict vs translated validation, Messages/Responses only return facts; `ExecuteWithLeaseAsync`
  (`:160-166`) then runs `active.ModelResolver.Resolve(request.Model, request.ResolutionScope)`. `Prepare`
  (`:378-...)` builds selection via `WireSelector.Select` and passes `resolution` to every
  `Copilot*PatchPlan.Build*`/encoder; all three wire patch plans write `model` back only when
  `resolution.Changed` (`CopilotChatPatchPlan.cs:145-147`, `CopilotMessagesPatchPlan.cs:160-163`,
  `CopilotResponsesPatchPlan.cs:74-76`). `GenerationPlan` (`:741-750`) and `PatchOutcome` (`PatchOutcome.cs:7-15`)
  carry no model trace. `MessagesCountTokensHandler.cs:159` resolves `ModelResolutionScope.Messages` directly, with
  no rewrite and no compact policy.
- **Messages facts.** `AnthropicMessagesRequestFacts` (`AnthropicMessagesRequestFacts.cs`) exposes `Model`,
  `System` scan (`ScanSystem` `:282`), `HasTools` (`:122`, internal), `ThinkingEnabled` (`:118`),
  `ThinkingAdaptive` (internal, `:125`), `FallbackVision` (`:124`, internal); no compact-system-prompt fact.
- **Wire selection.** `WireSelector.cs:13-105`: Chat cross-wire cells (`:34-50`) are on unless
  `DisableCrossWireReach`; Messages native (`CopilotFidelityTable.CanServeNativeMessages`) vs translated
  Responses unless `profile.ResolutionReason == Family` (`:60-66`) vs translated Chat; Responses native / Chat
  bridge / Messages. Family-mapped Chat and Responses ids therefore currently fail endpoint checks because the
  catalog model is null.
- **No existing policy slice.** `src/Ghcp/Features/ModelRoutingPolicy/` does not exist;
  `.harness/slice-dependencies.txt:32` already allows `GenerativePipeline -> ModelRoutingPolicy`, and
  `docs/design/slice-map.md:126,179` already lists the planned slice. `tests/Ghcp.CodecTests/Fixtures/` has no
  `ModelRoutingPolicy` root.

## Reference map (ghc-proxy `ee0b3d56`; repo anchors on `462beb2c`)

| ghc-proxy file:line | Behavior | Repo consumer |
|---|---|---|
| `src/transform/model-rewrite.ts:20-49` | `rewriteModel`: user rules first match wins, target normalized via `normalizeToKnownModel(rule.to) ?? rule.to` with `CONFIG_REWRITE`; then built-in dash/dot with `AUTO_CORRECT`; M365 branch at `:38-45`; pass-through | `ModelRewritePolicy` (0011a) |
| `src/transform/model-rewrite.ts:70-72` | `normalizeToKnownModel` = catalog dash/dot lookup | `ModelCatalog.FindByNormalizedId` |
| `src/transform/model-rewrite.ts:81-96` | `matchesGlob`: anchored, only `*` is a wildcard, all other regex metacharacters literal | `ModelGlob` (0011a; reused by 0011b parameter filters) |
| `src/transform/resolve-model.ts:23-82` | Order: rewrite -> compact policy (Messages only) -> lookup; trace steps `CONFIG_REWRITE`/`AUTO_CORRECT`/`COMPACT` | `ModelRoutingPolicy.Resolve`, `ModelResolutionResult.Steps` |
| `src/transform/request-model-policy.ts:15-46` | Compact policy: skip when `betaUpgraded`; require `smallModel` and `compactUseSmallModel` and compact request; route only if `canRouteToSmallModel` | `MessagesCompactPolicy` (0011a) |
| `src/transform/request-model-policy.ts:48-59` | `isCompactRequest`: `system` string or any block `text` starts with `You are a helpful AI assistant tasked with summarizing conversations` | `AnthropicMessagesRequestFacts.CompactSystemPromptStart` |
| `src/transform/request-model-policy.ts:61-91` | `canRouteToSmallModel`: original+small catalog models exist; small `supported_endpoints` is a superset of original's; tools require small `tool_calls`; thinking requires small `adaptive_thinking`; vision input requires small `vision` | `MessagesCompactPolicy` |
| `src/transform/constants.ts:1` | `CONTEXT_BETA_RE = /^context-\d+[km]-/` (beta header matching; implement as an ASCII parser, no regex) | `ContextBetaParser` (0011a) |
| `src/lib/model-resolver.ts:11-52,61-65` | Family defaults, legacy catalog fallback, env (`MODEL_FALLBACK_CLAUDE_*`) > file (`modelFallback`) > default; legacy current/legacy choice only when current id absent and legacy present; `getEffectiveModelFallbackConfig` | existing `ModelFallbackSelection` / `GhcpOptionsResolver` (0006), unchanged values, now used by all scopes |
| `src/lib/model-resolver.ts:67-82` | `resolveModel`: known id wins; else `claude-opus-`/`claude-sonnet-`/`claude-haiku-` maps to family default | `ModelResolver.Resolve` (D5: all scopes) |
| `src/routes/messages/count-tokens-handler.ts:52-57` | count_tokens applies `rewriteModel` only (no compact policy) | `MessagesCountTokensHandler` |
| `src/routes/messages/handler.ts:33` | `applyModelPolicy: true` only on `/v1/messages`; other routes pass `false` | `GenerativePipelineRunner` |

## Scope

### A. New slice `src/Ghcp/Features/ModelRoutingPolicy/` (0011a)

One top-level type per file; file name == type name (naming guard); no banned suffixes/folders.

- Rules: use the existing config DTO `GhcpConfiguration.ModelRewrite` (no duplicate record) and add the slice
  edge `ModelRoutingPolicy -> GhcpConfiguration` (same shape as `ModelResolution -> GhcpConfiguration`).
- `ModelRoutingOptions.cs` - `public sealed record ModelRoutingOptions(IReadOnlyList<ModelRewrite> Rewrites, string? SmallModel, bool CompactUseSmallModel)` with `Empty`. Built once in `GhcpApplication` from
  `GhcpRuntimeOptions` (not a per-request allocation).
- `ModelRewriteReason.cs` - `None`, `ConfigRewrite`, `AutoCorrect`.
- `ModelRewriteResult.cs` - `record ModelRewriteResult(string OriginalModel, string Model, ModelRewriteReason Reason, ModelTraceStep? Step)`.
- `ModelGlob.cs` - `public static bool Matches(string pattern, string value)`: no `*` -> ordinal equality; otherwise
  anchored wildcard match where only `*` is special, other pattern characters literal (ASCII/ordinal; escape
  semantics are literal, never regex). Reused by 0011b (adds `CopilotResponsesWire -> ModelRoutingPolicy` then).
- `ModelRewritePolicy.cs` - `Apply(string requestedModel, IReadOnlyList<ModelRewrite> rules, ModelCatalog catalog)`:
  1. first rule whose `From` glob matches `requestedModel` wins: `target = catalog.FindByNormalizedId(rule.To) ?? rule.To`; return `ConfigRewrite` with a `ModelTraceStep(ConfigRewrite, requestedModel, target)`;
  2. else if `catalog.FindByNormalizedId(requestedModel)` yields a different id, return `AutoCorrect` with `ModelTraceStep(AutoCorrect, requestedModel, normalized)`;
  3. else `None` with model = requested.
  Match order is JSON array order; no rule is skipped after a match.
- `MessagesRoutingFacts.cs` - `public sealed record MessagesRoutingFacts(bool CompactSystemPromptStart, bool HasTools, bool HasThinking, bool HasVision, bool BetaExtendsContext);`.
- `ContextBetaParser.cs` - `public static bool ExtendsContext(string? anthropicBetaHeader)`: split the header value on
  `,` (trimmed, ordinal), each token true iff it starts with `context-`, then has one or more ASCII digits, then
  `k` or `m`, then `-` (exact `^context-\d+[km]-` semantics, no regex, no allocation when the header is null/empty).
- `MessagesCompactPolicy.cs` - `TryRoute(string rewrittenModel, MessagesRoutingFacts facts, ModelRoutingOptions options, ModelCatalog catalog, out string smallModel)`:
  skip if `!options.CompactUseSmallModel`, `options.SmallModel` null/empty, `facts.BetaExtendsContext`,
  `!facts.CompactSystemPromptStart`; require catalog-exact `rewrittenModel` and catalog-exact `SmallModel`;
  require every endpoint of the original model to be present on the small model (`ModelCatalog.SupportsEndpoint`
  on each original `SupportedEndpoints` entry; empty original endpoint list is a superset of nothing -> pass);
  require `!facts.HasTools || small.Capabilities?.Supports?.ToolCalls == true`; require
  `!facts.HasThinking || small.Capabilities?.Supports?.AdaptiveThinking == true`; require
  `!facts.HasVision || small.Capabilities?.Supports?.Vision == true`. Returns the small model id or false.
  Only invoked for `ModelResolutionScope.Messages` requests from `/v1/messages`; `count_tokens` and Chat/Responses
  scopes pass no facts and never compact.
- `ModelRoutingResolver.cs` - `public static ModelResolutionResult Resolve(ModelResolver resolver, ModelCatalog catalog, ModelRoutingOptions options, string requestedModel, ModelResolutionScope scope, MessagesRoutingFacts? messagesFacts = null)`:
  1. `ModelRewriteResult rewrite = ModelRewritePolicy.Apply(requestedModel, options.Rewrites, catalog)`; keep its step if any;
  2. if `scope == Messages && messagesFacts is not null && MessagesCompactPolicy.TryRoute(rewrite.Model, messagesFacts, options, catalog, out string small)`: return `ModelResolutionResult(requestedModel, small, catalog.FindById(small), Exact, AddStep(rewrite.Step, new ModelTraceStep(Compact, rewrite.Model, small)))`; (compact uses the rewritten model as `From`; the resolved model is exact, so no family step);
  3. else call `resolver.Resolve(rewrite.Model, scope)` (D5 applies family in every scope); return `new ModelResolutionResult(requestedModel, resolution.ResolvedModel, resolution.Model, resolution.Reason, Combine(rewrite.Step, resolution.Steps))` (one `ModelResolutionResult` with original requested id, final resolved id and complete trace; steps chain `From`/`To` exactly).
- `ModelTraceStep.cs` / `ModelTraceTag.cs` live in **`src/Ghcp/Kernel/Wire/`** (exchanged across
  `ModelResolution`, `ModelRoutingPolicy`, `GenerativePipeline`, fallback and 0016a observability):
  `ModelTraceTag` = `ConfigRewrite`, `AutoCorrect`, `ModelResolve`, `Compact`, `OverloadFallback`;
  `ModelTraceStep` = `record ModelTraceStep(ModelTraceTag Tag, string From, string To)` with
  `public string TagText` mapping to `CONFIG_REWRITE`, `AUTO_CORRECT`, `MODEL_RESOLVE`, `COMPACT`,
  `OVERLOAD_FALLBACK`. All five match ghc-proxy's `ModelTransformTag`
  (`src/lib/request-logger.ts:8-13`); `MODEL_RESOLVE` is ghcp's D5 family step (no upstream bytes).

### B. Resolution and trace (0011a)

- `ModelResolutionResult` (`src/Ghcp/Features/ModelResolution/ModelResolutionResult.cs`): add
  `IReadOnlyList<ModelTraceStep> Steps { get; }` with a trailing optional constructor parameter
  `IReadOnlyList<ModelTraceStep>? steps = null` defaulting to `Array.Empty<ModelTraceStep>()`; `Changed` unchanged.
- `ModelResolver.Resolve` (`ModelResolver.cs:24-57`): D5 - remove the `scope == ModelResolutionScope.Messages &&`
  predicate from the `ClaudeFamilyTable.TryResolve` branch so Family resolution applies for Chat, Messages and
  Responses. Populate `Steps`: `Normalized` -> `[AutoCorrect(requested, resolved)]`; `Family` ->
  `[ModelResolve(requested, resolved)]` (TagText `MODEL_RESOLVE`); `Exact` -> `[]`. Exact/normalized always win before family; unknown non-family
  ids stay unchanged `Exact`.
- `AnthropicMessagesRequestFacts`: add `public bool CompactSystemPromptStart { get; private init; }` computed during
  `Create` from `system` (string starts with `You are a helpful AI assistant tasked with summarizing conversations`,
  or array containing an object whose `text` is a string starting with that exact prefix; ordinal, no trim, no
  case folding); add `public bool ThinkingPresent { get; private init; }` = `root.FindProperty("thinking")` present
  and non-null (ghc-proxy `payload.thinking` truthy). `HasTools`/`FallbackVision` keep their existing internal
  accessors (already read cross-slice by `OverloadFallbackEligibility`). The prefix constant is protocol-owned
  (`AnthropicMessagesProtocol` owns the Anthropic compact prompt); `MessagesRoutingFacts` receives the boolean,
  so there is no protocol -> policy constant dependency.
- `PatchOutcome` (`PatchOutcome.cs`): add `public IReadOnlyList<ModelTraceStep> ModelTrace { get; init; } = Array.Empty<ModelTraceStep>();`;
  `GenerationPlan` (`GenerativePipelineRunner.cs:741-750`) gains `IReadOnlyList<ModelTraceStep> ModelTrace`;
  `Patch()` (`:264`) sets it from `plan.ModelTrace`. `ExecuteWithLeaseAsync`/`ValidateRequest` pass the routing
  resolution into `Prepare`; no per-request catalog fetch (the loaded `ModelCatalog` comes from
  `_accessor.Current.Catalog`).
- **Single trace producer.** `ModelResolutionResult.Steps` (and, after 0011c, the fallback-composed
  `PatchOutcome.ModelTrace`) is the only producer of model transform steps. Observability never re-derives steps
  from `ModelResolutionReason`: when 0016a is merged, `GenerativePipelineRunner.Activity.cs` projects
  `source.Steps` 1:1 to `ObservedModelTransform(step.TagText, step.From, step.To)` (H27) and 0016a's
  `RequestActivityStore.RecordModelMapping` emits the model effects from those tags
  (`model.config_rewrite`, `model.auto_correct`, `model.compact_route`, `model.family_fallback`,
  `model.overload_fallback`). 0016a's `RecordFallbackActivity` keeps its single `OVERLOAD_FALLBACK` append only
  until 0011c replaces it with the composed trace (0011c H22); no second producer survives.

### C. Runner and count_tokens wiring (0011a)

- `GenerativePipelineRunner` constructor gains `ModelRoutingOptions modelRouting` (registered in
  `GhcpApplication.cs` from `GhcpRuntimeOptions`; `HostFixture.BuildOptions`/`StartAsync` gain `modelRewrites`,
  `smallModel`, `compactUseSmallModel` and map them).
- `ValidateRequest` (`:285-377`): Chat branch resolves the read model through `ModelRoutingResolver.Resolve(...,
  ModelResolutionScope.Chat, model, messagesFacts: null)` before strict-vs-translated validation and wire selection
  and stores it in `resolvedSource`; Messages branch resolves through `ModelRoutingResolver.Resolve(...,
  ModelResolutionScope.Messages, messagesFacts.Model, messagesFacts)` after validation (the only place compact can
  fire; `messagesFacts` built from `AnthropicMessagesRequestFacts` plus `ContextBetaParser.ExtendsContext(beta header)`
  where the beta value is the `anthropic-beta` request header); Responses branch resolves through
  `ModelRoutingResolver.Resolve(..., ModelResolutionScope.Responses, facts.Model, messagesFacts: null)`. The
  `resolvedSource ?? active.ModelResolver.Resolve(...)` at `:163` stays the fallback path.
- `Prepare` receives the final resolution (as today); every wire write-back uses `resolution.Changed` and
  `resolution.ResolvedModel`, and translated cells encode `resolution.ResolvedModel`; no second resolution.
- `MessagesCountTokensHandler` constructor gains `ModelRoutingOptions`; its model resolution becomes
  `ModelRoutingResolver.Resolve(_resolver, _accessor.Current.Catalog, _modelRouting, requestedModel,
  ModelResolutionScope.Messages, messagesFacts: null)` (rewrite + dash/dot + family; compact can never run because
  `messagesFacts` is null), keeping the existing `ModelResolutionResult.RequestedModel`/`ResolvedModel` contract
  used later in token counting. `requestedModel` is read from the count payload at the existing point
  (`MessagesCountTokensHandler.cs:159`).
- Fallback target lookup (`GenerativePipelineRunner.Fallback.cs:31`) stays `modelResolver.Resolve(targetId,
  request.ResolutionScope)` requiring `Exact`; `modelRewrites`, compact and family are **not** applied to the
  configured `overloadFallbacks` target id (ghc-proxy `validateFallback` uses `findById`).
- **Cross-route rewrite owner (0011a, H30).** `modelRewrites` applies on every route that resolves a model. When
  the `/v1/images/{generations,edits}`, `/decisions` and `/systemone` handlers exist on the implementation base
  (0014a/0014b merged), 0011a injects `ModelRoutingOptions` and calls `ModelRewritePolicy.Apply` ahead of their
  `ModelResolver.Resolve` (no compact; no family added beyond what their resolver already does), pinned by H30.
  If those handlers do not exist yet, 0011a lands the policy/config/API and records the pending wiring in its
  evidence; 0014a/0014b then call this same `ModelRewritePolicy.Apply` with `ModelRoutingOptions` when they land.
  One policy implementation, owner 0011a.

### D. Config ownership and composition (0011a)

- `GhcpConfigKeyRegistry.cs`: `modelFallback` owner `"0011a"` (stays `AppliedInThisBuild = true`); `smallModel`,
  `compactUseSmallModel`, `modelRewrites` owner `"0011a"`, `AppliedInThisBuild = true`. No key is removed and
  parsing stays as is. 0011a sets the remaining seven keys' owner to `"0011b"` with `AppliedInThisBuild = false`
  (still pending), so no dangling `"0011"` owner remains in shipped text and the pending warning names
  `(0011b)` until 0011b applies them.
- `GhcpConfigFile`: add `EffectiveModelRewrites => ModelRewrites ?? Array.Empty<ModelRewrite>()`,
  `EffectiveSmallModel => string.IsNullOrWhiteSpace(SmallModel) ? null : SmallModel!.Trim()`,
  `EffectiveCompactUseSmallModel => CompactUseSmallModel ?? false`.
- `GhcpRuntimeOptions`: add `IReadOnlyList<ModelRewrite> ModelRewrites { get; init; } = Array.Empty<ModelRewrite>()`,
  `string? SmallModel { get; init; }`, `bool CompactUseSmallModel { get; init; }`.
- `StartCommand.cs` (`:461-475` area): map the three fields from `options.File` effective accessors.
- `Hosting/GhcpApplication.cs`: register `ModelRoutingOptions` singleton built from `GhcpRuntimeOptions`; inject it
  into `GenerativePipelineRunner` and `MessagesCountTokensHandler` constructors.
- **Dashboard behavior projection (conditional on 0016a merged, H28).** Hosting's `DashboardBehaviorInput`
  initializer sets `Rewrites` from `ModelRoutingOptions.Rewrites` (array order, from/to), `CompactEnabled =
  CompactUseSmallModel`, `CompactSmallModel = SmallModel`; `DashboardBehaviorHandler` and the 0016a defaults
  (`[]`, `false`, `null`) are unchanged, so default-config fixtures stay byte-identical. If 0016a is not merged
  at implementation time, 0011a records this pending in its evidence and 0016a's implementation must project
  `ModelResolutionResult.Steps` and populate these fields when it lands.

### E. Behavior table (binding)

| Key / rule | Default | Behavior | Trace |
|---|---|---|---|
| `modelRewrites` | `[]` | First rule whose `from` glob matches the request model wins; target is `catalog.FindByNormalizedId(to) ?? to`; no later rule or built-in normalization runs after a rule match | `CONFIG_REWRITE` (`original -> target`) |
| built-in dash/dot | on | When no rule matched, `catalog.FindByNormalizedId(request)` maps to the canonical catalog id | `AUTO_CORRECT` (`original -> normalized`) |
| `modelFallback` / `MODEL_FALLBACK_CLAUDE_*` | existing defaults | Env > file > default; after exact and normalized resolution, any `claude-opus-`/`claude-sonnet-`/`claude-haiku-` non-catalog id maps to its family default in **Chat, Messages and Responses** scopes (D5) | `MODEL_RESOLVE` (`rewritten -> family default`) |
| `smallModel` + `compactUseSmallModel` | `null`, `false` | Only on `/v1/messages`: skip when either missing, `anthropic-beta` has `^context-\d+[km]-`, system prompt does not start with the compact prefix, source or small model is not catalog-exact, small endpoints are not a superset of the source's, tools present without small `tool_calls`, thinking present without small `adaptive_thinking`, or vision input without small `vision`; otherwise upstream model becomes `smallModel` | `COMPACT` (`rewritten -> smallModel`) |
| `count_tokens` | n/a | Applies `modelRewrites`, dash/dot and family resolution; never compacts | `CONFIG_REWRITE`/`AUTO_CORRECT`/`MODEL_RESOLVE` only |
| Fallback target | n/a | `overloadFallbacks` target id resolves exact only; no rewrite/compact/family | none added until 0011c |
| Trace | empty | `PatchOutcome.ModelTrace` is the ordered `ModelResolutionResult.Steps` for the served attempt; source and fallback attempts compose in 0011c | all tags above |

## R-COUNTS - 0011a total: Codec 59, Host 12 (71)

| Class | Project | Threshold | Composition |
|---|---|---|---|
| `ModelRewritePolicyTests` | `Ghcp.CodecTests` | 12 | exact rule match; glob suffix/prefix match; first match wins; no match passes through; rule target dash/dot normalized; unknown rule target kept verbatim; built-in dash/dot AUTO_CORRECT; rule match precedes built-in normalization; glob dot is literal; non-glob exact pattern; empty rules no-op; steps carry original/from/to and CONFIG_REWRITE vs AUTO_CORRECT tag |
| `ModelFamilyFallbackScopeTests` | `Ghcp.CodecTests` | 9 | Chat scope maps sonnet family; Responses scope maps family; Messages scope unchanged; env > file for Chat; file > default for Responses; unknown non-family id unchanged in all scopes; exact catalog id wins over family prefix; dash/dot normalized id wins over family; family resolution yields `Reason=Family`, changed true, mapped catalog model |
| `CompactModelRoutingTests` | `Ghcp.CodecTests` | 14 | string system prefix routes to small; array text block prefix routes to small; prefix mid-text does not route; no `smallModel` does not route; `compactUseSmallModel=false` does not route; `context-1m-` beta skips; `context-200k-` beta skips; unrelated beta does not skip; small endpoint subset rejected; small endpoint superset accepted; tools without small `tool_calls` rejected; thinking without small `adaptive_thinking` rejected; vision without small `vision` rejected; Chat/Responses scopes and count_tokens never route compact |
| `ModelRoutingTraceTests` | `Ghcp.CodecTests` | 6 | exact model has no steps; rewrite records CONFIG_REWRITE; dash/dot records AUTO_CORRECT; family records MODEL_RESOLVE on Chat and Responses; compact records COMPACT after rewrite; tag text mapping (`CONFIG_REWRITE`, `AUTO_CORRECT`, `MODEL_RESOLVE`, `COMPACT`, `OVERLOAD_FALLBACK`) and step order |
| `ModelRoutingConfigTests` | `Ghcp.CodecTests` | 10 | defaults for the three keys; effective trim/null for blank `smallModel`; `modelRewrites` order preserved; invalid `modelRewrites` warns and defaults; invalid `compactUseSmallModel` warns and defaults; invalid surrogate `smallModel` warns and defaults; `modelRewrites` applied (no pending entry); `modelFallback` env > file > default with catalog; four registry keys owned `0011a` and applied; pending list after 0011a names only the seven `0011b`-owned keys (e.g. `responsesApiAutoCompactInput (0011b)`) |
| `ModelRoutingThresholdsTests` | `Ghcp.CodecTests` | 1 | committed `count-thresholds.json` equals parsed oracle rows (Codec 59, Host 12) |
| `ModelRoutingMutationPlanTests` | `Ghcp.CodecTests` | 1 | planned mutation ids unique, `caught`, red+green logs exist (early return only while plan file absent) |
| `ModelRoutingProvenanceTests` | `Ghcp.CodecTests` | 3 | fixture files under `Fixtures/ModelRoutingPolicy/Routing` claimed exactly once with matching sha256; probe manifests/generators sha claims; then the three 0011a smoke names `pass` in the smoke artifact (early return only while smoke artifact absent after every other assertion) |
| `ModelRoutingMatrixCoverageTests` | `Ghcp.CodecTests` | 3 | every 0011a parity-matrix row and config-key row is mapped to a test class in the R-COUNTS table; every config key owned `0011a` appears in the config oracle and is applied; every 0011a behavior-table row maps to at least one class |
| `ModelRoutingPolicyParityTests` | `Ghcp.HostTests` | 12 | Chat config rewrite routes and captures target on `/chat/completions`; glob first match wins end-to-end; Chat family fallback on `/chat/completions`; Responses family fallback on `/responses`; `/v1/messages` compact routes to small and captures small model; `context-1m` beta skips compact; tools without small `tool_calls` skips compact; small endpoint subset skips compact; missing system prefix skips compact; count_tokens applies rewrite/dash-dot but never compact; `PatchOutcome.ModelTrace` reports steps and upstream body carries the final model; no-config exact model leaves bytes/trace unchanged |

## Fixtures, probes and oracles (0011a)

- New fixture root `tests/Ghcp.CodecTests/Fixtures/ModelRoutingPolicy/Routing/` (mirrors the new
  `src/Ghcp/Features/ModelRoutingPolicy/` slice; 0011b and 0011c own their own subfolders and never edit this one):
  `rewrites.cases.json` (rules/catalog/request/expected model+steps), `compact.cases.json`
  (source/small catalog capabilities, system shape, beta header, expected route), `family-scope.cases.json`
  (catalog rows, env/file config, expected per-scope resolution and reason), `config.cases.json`
  (raw config JSON, expected effective fields/pending list).
- `docs/evidence/0011a-model-routing-policy/probes/`:
  - `parse-routing-tables.ts` (mdast + GFM) parses this file's R-COUNTS and mutation tables into
    `probes/matrix-rows.oracle.json` and `probes/count-thresholds.oracle.json`;
  - `parse-reference-routing.ts` (TypeScript compiler API) reads ghc-proxy
    `src/transform/{model-rewrite,request-model-policy,resolve-model,constants}.ts` and
    `src/lib/model-resolver.ts`, checking the pinned hashes and emitting `probes/reference-routing.oracle.json`
    (glob/regex semantics, compact prefix, beta regex, endpoint/tool/thinking/vision check order, fallback env
    precedence);
  - `claim-fixtures.ts` hashes every file under `Fixtures/ModelRoutingPolicy/Routing` into
    `probes/fixtures.manifest.json` (`oracleSource: "hand-authored"`) and emits one `.manifest.json` per oracle;
  - `check-generators.ts` records every probe's import closure in `probes/generators.check.json`.
  These run from the pinned checkout with node/ts tooling as in 0010b; the repo has no `.ts` committed outside
  `docs/evidence/**/probes/` (existing evidence precedent).
- No edits to `tests/Ghcp.CodecTests/Fixtures/ModelResolution/**` (frozen 0006 oracle), `OpenAiResponsesProtocol`,
  `CopilotResponsesWire`, `MessagesToResponses`, `CrossWire` or `GenerativePipeline/OverloadFallback` roots.

## Smoke cases (published binary, every tier-1 RID; 0011a adds 3)

Registered in `.harness/SmokeModelRouting.fs` (`SmokeModelRouting.run root ghcp.Executable mock.Executable results`),
called from `.harness/Smoke.fs` after `SmokeAccountRegistry.run`; compiled after `SmokeAccountRegistry.fs` in
`.harness/Ghcp.Harness.fsproj:83-88`. Mock catalogue: `claude-opus-5.5` (chat+messages+responses),
`claude-sonnet-4.5` (messages only), `claude-haiku-4.5` (chat+messages), `gpt-4.1` (chat+responses).

| Smoke case name | Config | Request | Assertions |
|---|---|---|---|
| `model-rewrite-config` | `{"modelRewrites":[{"from":"legacy-*","to":"gpt-4.1"}]}` | Chat `/v1/chat/completions`, model `legacy-model` | status 200; one capture on `/chat/completions` with model `gpt-4.1` |
| `compact-small-model` | `{"smallModel":"claude-haiku-4.5","compactUseSmallModel":true}` | Messages `/v1/messages`, model `claude-sonnet-4.5`, system `You are a helpful AI assistant tasked with summarizing conversations.`, user `summarize this`, no tools/thinking/vision | status 200; one capture on `/v1/messages` with model `claude-haiku-4.5` (small endpoints `{chat,messages}` are a superset of source `{messages}`) |
| `family-fallback-chat` | `{}` | Chat `/v1/chat/completions`, model `claude-opus-4-1-20250805` | status 200; one capture on `/chat/completions` with model `claude-opus-5.5` (default Opus family) |

`docs/evidence/0011a-model-routing-policy/smoke-expected.json` lists those three exact names. The existing
`SmokeChat`/`SmokeRecovery`/`SmokeAccountRouting`/`SmokeAccountRegistry` cases stay unchanged.

## Section H pins (every existing test/file this implementation edits, and why)

| # | File / symbol | Pin and required change |
|---|---|---|
| H1 | `src/Ghcp/Features/GhcpConfiguration/GhcpConfigKeyRegistry.cs:93-95,108` | owners/applied for `modelFallback` (`"0011a"`, true), `smallModel`, `compactUseSmallModel`, `modelRewrites` (`"0011a"`, true); the seven 0011b keys become owner `"0011b"`, `AppliedInThisBuild = false` (still pending; no `"0011"` owner remains) |
| H2 | `src/Ghcp/Features/GhcpConfiguration/GhcpConfigFile.cs:12-53` | add `EffectiveModelRewrites`, `EffectiveSmallModel`, `EffectiveCompactUseSmallModel` beside the existing properties |
| H3 | `src/Ghcp/Features/GhcpConfiguration/GhcpRuntimeOptions.cs:62-68` | add `ModelRewrites`, `SmallModel`, `CompactUseSmallModel` init properties |
| H4 | `src/Ghcp/Features/StartCommand/StartCommand.cs:461-475` | map the three fields from `options.File` effective accessors |
| H5 | `src/Ghcp/Hosting/GhcpApplication.cs:87-101` | register `ModelRoutingOptions`; pass to `GenerativePipelineRunner` and `MessagesCountTokensHandler` |
| H6 | `src/Ghcp/Features/GenerativePipeline/GenerativePipelineRunner.cs` (`:35,:160-166,:264,:285-377,:378-441,:741-750`) and `PatchOutcome.cs:7-15` | route resolution through `ModelRoutingResolver`; add `GenerationPlan.ModelTrace` and `PatchOutcome.ModelTrace`; constructor param |
| H7 | `src/Ghcp/Features/GenerativePipeline/GenerativePipelineRunner.Fallback.cs:31` | product pin only: fallback target still resolves exact (no rewrite/compact/family); update call if `ModelResolutionResult` ctor signature is used |
| H8 | `src/Ghcp/Features/ModelResolution/ModelResolutionResult.cs:5-28`, `ModelResolver.cs:24-57` | `Steps` property/ctor; D5 family branch for all scopes; resolver-level steps |
| H9 | `src/Ghcp/Features/AnthropicMessagesProtocol/AnthropicMessagesRequestFacts.cs` (`:120-130,214-280`) and its scanner | add `CompactSystemPromptStart` and `ThinkingPresent` facts; no new protocol dependency on `ModelRoutingPolicy` |
| H10 | `src/Ghcp/Features/MessagesCountTokens/MessagesCountTokensHandler.cs:159` and constructor | constructor gets `ModelRoutingOptions` (after the existing parameters / any 0016a optional activity parameter); model resolution uses `ModelRoutingResolver.Resolve(_resolver, _accessor.Current.Catalog, _modelRouting, requestedModel, ModelResolutionScope.Messages, messagesFacts: null)`; rewrite+dash/dot+family; never compact |
| H11 | `tests/Ghcp.CodecTests/ClaudeFamilyResolutionTests.cs:64-77` | rename `ChatScopeSkipsFamilyMapping` to `ChatScopeMapsFamily` and assert the family default on Chat (`REASON=Family`, mapped catalog model, step tag `MODEL_RESOLVE`); use the existing oracle row `claude-opus-4-1-20250805`; the old name stays only in frozen 0006 evidence logs (intentional rename) |
| H12 | `tests/Ghcp.CodecTests/GhcpConfigResilienceTests.cs:93-106` | after 0011a the pending list for `{"modelRewrites":[],"upstreamQueueConcurrency":1,"responsesApiAutoCompactInput":true}` is exactly `["responsesApiAutoCompactInput (0011b)"]` (0011b later re-pins to `responsesOfficialEmulator (0015)`) |
| H13 | `tests/Ghcp.CodecTests/GhcpOptionsResolverTests.cs:217-224` | change fixture to `{"responsesApiAutoCompactInput":true,"upstreamQueueConcurrency":1}` and expect `config.json keys not applied yet: responsesApiAutoCompactInput (0011b)` (0011b re-pins to `responsesOfficialEmulator (0015)`) |
| H14 | `tests/Ghcp.HostTests/ConfigCommandTests.cs:146-156` | same fixture/expectation update as H13 |
| H15 | `tests/Ghcp.HostTests/HostFixture.cs:88-131,177-236` | add `IReadOnlyList<ModelRewrite>? modelRewrites = null`, `string? smallModel = null`, `bool compactUseSmallModel = false` to `BuildOptions`/`StartAsync` after the last existing optional parameters and map into `GhcpRuntimeOptions` |
| H16 | `tests/Ghcp.CodecTests/CodecTestTimeoutPolicyTests.cs` | add the nine new Codec classes to the timeout inspection list |
| H17 | `tests/Ghcp.HostTests/HostTestTimeoutPolicyTests.cs:17-47` | add `typeof(ModelRoutingPolicyParityTests)` to `OtherChangedTests` |
| H18 | `.harness/slice-dependencies.txt:32` and `docs/design/slice-map.md:126,174-185` | add `ModelRoutingPolicy -> GhcpConfiguration`, `ModelRoutingPolicy -> ModelCatalog`, `ModelRoutingPolicy -> ModelResolution`, `MessagesCountTokens -> ModelRoutingPolicy` after the last existing rows in each block; update the slice-map table rows |
| H19 | `.harness/Ghcp.Harness.fsproj:83-88` and `.harness/Smoke.fs:697` | compile/call `SmokeModelRouting` after the last existing smoke registration/call (currently `SmokeAccountRegistry` at `.harness/Ghcp.Harness.fsproj:87` / `Smoke.fs:697`; if 0016a is merged, after its `SmokeObservability` entry) |
| H20 | `.github/workflows/ci.yml:203-206` | add `Capture Goal 0011a filtered test counts` after the last existing capture step (currently 0013b at `:203-206`; after 0016a's capture if merged), before the self-test steps: `dotnet fsi build.fsx trx-counts --capture --trx artifacts/counts/0011a --thresholds docs/evidence/0011a-model-routing-policy/count-thresholds.json` |
| H21 | `docs/design/parity-matrix.md:100,134,186,291` (and goal-tag rows) | split/relabel the routing row to `0011a`; `MODEL_FALLBACK_CLAUDE_*` row tag `0011a`; `family-fallback` delta reason activated by 0011a; note at `:291` says all generative scopes after 0011a; add a config-key row for `modelRewrites`/`smallModel`/`compactUseSmallModel` owned `0011a` |
| H22 | `docs/design/canonical-ir.md:149,574,823` | `ModelResolver` row: all generative scopes after 0011a; add `ModelResolutionResult.Steps`/`PatchOutcome.ModelTrace`/`ModelTraceStep` to the model-resolution section; 0011b handles configurable ops and 0011c handles cross-wire fallback wording |
| H23 | `docs/design.md:185,201` | rows split at activation; implementation PR does not edit the rows except marking 0011a Done on merge; `0022` prerequisite lists `0011a, 0011b, 0011c` |
| H24 | `.harness/NamingGuard.fs:245-255` | no change required: `Fixtures/ModelRoutingPolicy` mirrors the new slice folder (R7); do not add it to `crossSliceFixtures` |
| H25 | `.harness/evidence-frozen.txt` | implementation/merge PR appends `0011a-model-routing-policy`; `docs/design.md` row and goal file `Status` become `Done` in the merging PR; no earlier goal's evidence is edited |
| H26 | `docs/design/aot-and-dependencies.md`, `security.md`, `performance.md`, `harness-and-ci.md` | no change: no new package, key, guard, CLI flag or command; only the existing capture command gains a new step (H20) |
| H27 | `src/Ghcp/Features/GenerativePipeline/GenerativePipelineRunner.Activity.cs` (0016a, conditional on merge) | replace `BuildSourceSteps`'s `ModelResolutionReason` derivation with a 1:1 projection of `ModelResolutionResult.Steps` -> `ObservedModelTransform(step.TagText, step.From, step.To)` (all five tags; `MODEL_RESOLVE` for family; `CONFIG_REWRITE`/`COMPACT` steps emit their catalogued model effects through `RecordModelMapping`); `RecordSourceActivity` uses it; leave `RecordFallbackActivity`'s append until 0011c replaces it (0011c H22). If 0016a is not merged at 0011a implementation, record this in 0011a evidence and 0016a's implementation must adopt the projection instead of re-deriving from `Reason` |
| H28 | `src/Ghcp/Hosting/GhcpApplication.cs` dashboard `DashboardBehaviorInput` initializer (0016a, conditional on merge) | populate `Rewrites` from `ModelRoutingOptions.Rewrites` in array order (`from`/`to`), `CompactEnabled = CompactUseSmallModel`, `CompactSmallModel = SmallModel`; no handler/schema change; default config keeps `[]`, `false`, `null` so 0016a fixtures stay byte-identical |
| H29 | `tests/Ghcp.HostTests/ModelRoutingPolicyParityTests.cs` (and 0016a `DashboardBehaviorProjectionTests` only if a case needs updating; conditional on merge) | add conditional assertions in existing 12 Host cases (no count change): configured `modelRewrites` and `smallModel`/`compactUseSmallModel=true` appear in `GET /dashboard/api/behavior` `modelRouting.rewrites`/`compact`, and the rewrite/compact requests increment `model.config_rewrite`/`model.compact_route` effect counts via the projected trace; if 0016a is not merged, record pending in evidence |
| H30 | `src/Ghcp/Features/{ImagesGenerations,ImagesEdits,Decisions,SystemOne}/` handlers (0014a/0014b, conditional on those slices existing at implementation) | inject `ModelRoutingOptions` and call `ModelRewritePolicy.Apply` ahead of their model resolution (`/v1/images/{generations,edits}`, `/decisions`, `/systemone`); no cross-route config duplication; if absent, record pending in evidence and 0014a/0014b consume this policy when they land |

## Mutation plan (0011a: 10 ids, `r01`-`r10`; one physical line each under `src/`, restored before green)

Proof tests are fully qualified TUnit display names; the planned line numbers are fixed when the files exist (the
`.json` descriptor records the committed line as in 0010b/0016a). Planned red/green logs:
`docs/evidence/0011a-model-routing-policy/mutations/<id>.{json,red.trx,green.trx}` under `## Mutation proofs`.

| Id | Planned mutation (`src/...:<line>`) | One-line change | Red proof test |
|---|---|---|---|
| `r01` | `src/Ghcp/Features/ModelRoutingPolicy/ModelRewritePolicy.cs:<line>` | `catalog.FindByNormalizedId(rule.To) ?? rule.To` -> `rule.To` | `Ghcp.CodecTests.ModelRewritePolicyTests.RuleTargetIsDashDotNormalized` |
| `r02` | `src/Ghcp/Features/ModelRoutingPolicy/ModelRewritePolicy.cs:<line>` | `break;` -> `continue;` in the rule loop | `Ghcp.CodecTests.ModelRewritePolicyTests.FirstMatchingRuleWins` |
| `r03` | `src/Ghcp/Features/ModelRoutingPolicy/ModelGlob.cs:<line>` | `pattern.IndexOf('*')` -> `-1` (treat `*` literally) | `Ghcp.CodecTests.ModelRewritePolicyTests.GlobStarMatchesSuffixAndPrefix` |
| `r04` | `src/Ghcp/Features/ModelResolution/ModelResolver.cs:47` | `if (ClaudeFamilyTable.TryResolve(...))` -> `if (scope == ModelResolutionScope.Messages && ClaudeFamilyTable.TryResolve(...))` | `Ghcp.CodecTests.ClaudeFamilyResolutionTests.ChatScopeMapsFamily` |
| `r05` | `src/Ghcp/Features/ModelResolution/ModelResolver.cs:47` | add `scope != ModelResolutionScope.Responses &&` to the family branch | `Ghcp.CodecTests.ModelFamilyFallbackScopeTests.ResponsesScopeMapsFamily` |
| `r06` | `src/Ghcp/Features/AnthropicMessagesProtocol/AnthropicMessagesRequestFacts.cs:<line>` | `text.StartsWith(CompactSystemPromptPrefix, StringComparison.Ordinal)` -> `text.Contains(CompactSystemPromptPrefix, StringComparison.Ordinal)` | `Ghcp.CodecTests.CompactModelRoutingTests.SystemPrefixMidTextDoesNotRoute` |
| `r07` | `src/Ghcp/Features/ModelRoutingPolicy/ContextBetaParser.cs:<line>` | final `return true;` in the context-token check -> `return false;` | `Ghcp.CodecTests.CompactModelRoutingTests.ContextBetaSkipsCompact` |
| `r08` | `src/Ghcp/Features/ModelRoutingPolicy/MessagesCompactPolicy.cs:<line>` | `if (!ModelCatalog.SupportsEndpoint(small, endpoint))` -> `if (endpoint.Length == 0)` | `Ghcp.CodecTests.CompactModelRoutingTests.SmallEndpointSubsetRejected` |
| `r09` | `src/Ghcp/Features/MessagesCountTokens/MessagesCountTokensHandler.cs:<line>` | in the `ModelRoutingResolver.Resolve(...)` call: `messagesFacts: null` -> `messagesFacts: new MessagesRoutingFacts(true, false, false, false, false)` | `Ghcp.CodecTests.CompactModelRoutingTests.NonMessagesScopesAndCountTokensNeverCompact` |
| `r10` | `src/Ghcp/Features/ModelRoutingPolicy/ModelRoutingResolver.cs:<line>` | `ModelTraceTag.Compact` -> `ModelTraceTag.AutoCorrect` in the compact trace step | `Ghcp.CodecTests.ModelRoutingTraceTests.CompactTraceComesAfterRewrite` |

All 10 are planned `caught` (0 `not run`). Mutate production code only; never tests/fixtures; one mutation per
run on committed SHAs that are ancestors of `HEAD`; red then restore then green; `ModelRoutingMutationPlanTests`
asserts unique ids, `caught`, and both logs.

## Done when

1. **Judging artifact.** `build.fsx gate --group all` green locally (with `env -u CI -u GITHUB_ACTIONS
   NuGetAudit=false`), and `git diff --check` clean.
2. **R-COUNTS.** `ModelRoutingThresholdsTests` passes; `count-thresholds.json` lists the 10 class rows above
   (Codec 9 rows sum 59, Host 1 row 12; total 71). The CI capture step (H20) passes for every tier-1 RID at or
   above each threshold; `trx-counts --capture --trx artifacts/counts/0011a` produces the filtered counts.
3. **Behavior must-fail (base `462beb2c`, 2026-12-27).** Commands are real TRX runs (never console-text guards):
   - for each new Codec class (`ModelRewritePolicyTests`, `ModelFamilyFallbackScopeTests`,
     `CompactModelRoutingTests`, `ModelRoutingTraceTests`, `ModelRoutingConfigTests`,
     `ModelRoutingThresholdsTests`, `ModelRoutingMutationPlanTests`, `ModelRoutingProvenanceTests`,
     `ModelRoutingMatrixCoverageTests`), `dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -c Release
     -- --treenode-filter "/*/*/<Class>/*" --report-trx --report-trx-filename base-<Class>.trx
     --results-directory artifacts/0011a/base` exits 8 on `462beb2c` with TRX `Counters/@total = 0`; on head the
     same command exits 0 with the counts above.
   - `ModelRoutingPolicyParityTests` (Host) exits 8 on base (`@total = 0`), exits 0 on head with 12 passed.
   - Existing updated tests are green on base and on head:
     `Ghcp.CodecTests.ClaudeFamilyResolutionTests.ChatScopeSkipsFamilyMapping` (renamed to `ChatScopeMapsFamily`
     on head), `Ghcp.CodecTests.GhcpConfigResilienceTests.PendingKeysAreListedOnceWithTheirGoals`,
     `Ghcp.CodecTests.GhcpOptionsResolverTests.PendingKeysWarnOnce`,
     `Ghcp.HostTests.ConfigCommandTests.PendingKeysPrintOneWarningNamingAllOfThem` (on head all three pending
     expectations name `responsesApiAutoCompactInput (0011b)`).
   - `build.fsx smoke --json artifacts/0011a/base/smoke.json` on base produces none of the three 0011a names;
     the STJ read assertion (all three present with `status == "pass"`) is red on the base artifact and green on
     the head artifact.
4. **Evidence.** `docs/evidence/0011a-model-routing-policy.md` plus its directory: `count-thresholds.json`,
   `smoke-expected.json`, `probes/{fixtures.manifest.json,generators.check.json,count-thresholds.oracle.json,
   matrix-rows.oracle.json,reference-routing.oracle.json,*.manifest.json}`, `mutations/` with `r01`-`r10`
   descriptors and red/green TRX, and `## Mutation proofs` table `| Id | Mutation | Test | Red log | Green log |
   Result |` all `red`. `env -u CI -u GITHUB_ACTIONS -u GHCP_CI_CODE_COMMIT NuGetAudit=false dotnet fsi build.fsx
   evidence-guard --json` findings `[]` (with implementation evidence present after merge; activation PR only
   passes the goal-status checks).
5. **Self-test.** No new harness rule and no new self-test case; the literal existing cases run green:
   `evidence-guard.pass`, `evidence-guard.goal-status`, `trx-counts.provenance`, `trx-counts.incomplete`,
   `trx-counts.zero-match`, `trx-counts.class-scope`, `trx-counts.threshold-shape`, `cli.zero-match-filter`
   (`dotnet fsi build.fsx self-test --filter <case> --json artifacts/0011a/base/<case>.json`).
6. **Smoke.** The three 0011a checks (`model-rewrite-config`, `compact-small-model`, `family-fallback-chat`)
   pass on every tier-1 RID; all earlier smoke cases stay green.
7. **Fixture / provenance.** `ModelRoutingProvenanceTests` passes: every file in
   `Fixtures/ModelRoutingPolicy/Routing` claimed exactly once with sha256; probe manifests/generators match;
   frozen 0006/0008/0009/0010a/0010b/0012 fixture trees untouched.
8. **Merge.** Squash title `feat: Goal 0011a Model routing policy, D5 family fallback and compact small-model routing (#N)`;
   merge PR makes `Done` the first word of `Status:` and of the `docs/design.md` cell, and appends
   `0011a-model-routing-policy` to `.harness/evidence-frozen.txt`. Do not merge; leave for the owner.
9. **Stop and report** before code if: the pinned ghc-proxy checkout is unclean or not at `ee0b3d56`; a required
   existing test name/fixture differs from the pins above; `CopilotResponsesRequestEncoder.cs` would exceed 800
   lines (not touched by 0011a); a guard would require editing a frozen Done goal; or 0016a is merged with a
   different `Activity.cs`/`DashboardBehaviorInput` shape than H27-H29 (reconcile, do not add a second producer).
   **0019b overlap:** if 0019b has merged, keep its M365 family branch in `ModelResolver` and remove only the
   Messages-only predicate (D5); whichever merges second keeps both.

## Out of scope (0011a)

`modelReasoningEfforts`, `acceptToolReference`, Responses compaction/context management/parameter filters
(0011b); cross-wire overload fallback, `overload-fallback-cross-wire-pending` removal, selection-based fallback
eligibility, `OVERLOAD_FALLBACK` trace (0011c); multi-account routing (0013a/0013b); dashboard observability
(0016a/b/c) except the conditional projection/input wiring in H27-H29; M365 family table overrides (0019b);
any change to `MODEL_FALLBACK_CLAUDE_*` values or `ModelFallbackSelection` precedence; any new CLI flag or HTTP
route. Cross-route `modelRewrites` wiring is 0011a-owned (H30; conditional on 0014a/0014b handlers existing).

## Design-doc edits the implementation PR makes (same PR; activation PR already splits rows/tags)

- `docs/design.md`: goal-table row 0011a status -> `Done` on merge; prerequisite list unchanged
  (`0010a, 0010b, 0012`).
- `docs/design/parity-matrix.md`: routing row row-split ownership (row 100 routing half `0011a`; the
  `modelReasoningEfforts`/`acceptToolReference` half is 0011b's row); `MODEL_FALLBACK_CLAUDE_*` env row goal tag
  `0011a`; `family-fallback` delta reason says "activated by 0011a"; note `:291` updated; new config-key row for
  `modelRewrites`/`smallModel`/`compactUseSmallModel` (owner `0011a`, applied, defaults); no new delta id (routing
  behavior is parity; D5 is the existing `family-fallback` delta).
- `docs/design/canonical-ir.md`: `ModelResolver` row all scopes after 0011a; model resolution section records
  `ModelTraceStep`, `ModelResolutionResult.Steps`, `PatchOutcome.ModelTrace`, `ModelRoutingPolicy` and the
  rewrite -> compact -> resolve order; replace "after 0011" references that belong to 0011a.
- `docs/design/slice-map.md` + `.harness/slice-dependencies.txt`: add the four edges in H18 and describe the
  `ModelRoutingPolicy` slice folder (types listed in A).
- `docs/design/aot-and-dependencies.md`, `security.md`, `performance.md`, `harness-and-ci.md`: no change (no new
  package, secret, benchmark or guard; CI only gains the H20 capture step).
- `.harness/evidence-frozen.txt`: append `0011a-model-routing-policy` at merge.

## Size (honest re-cost; no waiver)

| Item | Hours | Basis |
|---|---|---|
| A: config effective/runtime/DI + `ModelRoutingOptions` + `ModelRewritePolicy`/`ModelGlob`/`ContextBetaParser`/`MessagesCompactPolicy`/`ModelRoutingResolver` slice | 2.0 | new 10-file slice vs 0010b's 3.2-4.0k lines; policy logic is small |
| B: D5 family branch, resolver steps, facts (`CompactSystemPromptStart`, `ThinkingPresent`), `ModelTraceStep` Kernel types, `ModelResolutionResult.Steps` | 0.75 | one predicate + facts + 3 small types |
| C: runner integration (Chat/Messages/Responses paths), compact policy checks and beta parser, count_tokens wiring | 1.75 | 0010b runner edits were 1.5 h for ~6 branches; this is 4 branches |
| D: `PatchOutcome.ModelTrace`/`GenerationPlan` trace wiring and step composition | 1.0 | small, but touched by every prepare path |
| E: tests - 9 Codec classes (59 cases) + Host class (12 cases)
 + 4 fixture tables | 2.25 | 0010b 171 cases + 14 mutations across 22 h; 71 cases with 4 hand-authored fixture tables ~2.25 |
| F: evidence - probes, oracles, thresholds, 10 mutations (red/green TRX), 3 smoke checks, base-red artifacts, evidence md | 2.25 | 0010b 14 mutations + probes + smoke took ~4 h at 22 h total; 10 mutations ~2.25 |
| G: design-doc edits, PR, local gate and fix-ups | 0.5 | 0010b/0016a precedent |
| H: conditional 0016a reconciliation (H27-H29: Activity step projection, DashboardBehaviorInput fields, Host assertions) | 0.25 | three small edits, only when 0016a is merged |
| I: conditional cross-route `modelRewrites` wiring (H30: images/decisions/systemone call the shared policy) | 0.25 | three route call sites + tests, only when 0014a/0014b handlers exist at implementation |
| **Total** | **11.0 h** (band **10.25-11.75 h**) | 71 cases, 10 mutations, 3 smoke; under the 12 h ceiling, no waiver |

Yardstick (merged goals only; 0016a is still in flight and no observed actual is used): 0010b 22 h for 171 cases
+ 14 mutations + 2 new codecs + oracle re-record (waived); 0012 22 h for the queue/recovery/fallback subsystem
and 613+46 cases; 0011a has a smaller production surface (a routing slice and wiring, no new HTTP routes/F#
harness rules) and one new fixture root with four tables, so 11.0 h is honest. Seam check: the next seam is 0011b/0011c; splitting 0011a
further would split the trace type from the policy that produces it and require a second config-owner change, so
no further split. No owner waiver needed.

## Change log

- **2026-12-27 - activation round (contract lane r1).** Split provisional Goal 0011 into 0011a (this file),
  0011b and 0011c at the three clean seams recorded under "Split and ordering"; deleted the former single
  0011 contract file; updated `docs/design.md` rows and the 0022 prerequisite, parity-matrix
  goal tags/notes and canonical-ir references to the split ids. Wrote the Ready contract against `main`
  `462beb2c` and ghc-proxy `ee0b3d56`: scope A-C file/type enumeration, E behavior table, R-COUNTS (71 cases:
  59 Codec + 12 Host), three smoke names, Section H pins H1-H26, ten mutations `r01`-`r10` with named proof
  tests, base-red plan, design-doc edits and honest size **10.5 h (band 9.5-11.5 h, no waiver)**. No placeholder
  figures remain; no product code changed.
- **2026-12-27 - contract review r1 fixes (r2).** Adopted `MODEL_RESOLVE` (not `FAMILY`) and defined the single
  trace producer reconciled with 0016a (`ModelResolutionResult.Steps` -> `ObservedModelTransform` projection,
  H27-H29 conditional on 0016a merge, dashboard behavior rewrites/compact and `model.config_rewrite`/
  `model.compact_route` effects); owns cross-route `modelRewrites` wiring (H30, conditional on 0014a/0014b
  handlers existing); set the seven remaining config owners to `0011b` with `(0011b)` pending expectations;
  routed count_tokens through `ModelRoutingResolver` so `r09` matches the wiring; fixed reference/anchors,
  H11/r04, shared-file placement wording, 0019b overlap note and size (**11.0 h, band 10.25-11.75 h**).
- **2026-12-27 - implementation (PR #50).** Implemented the model routing policy slice, D5 family
  fallback on all scopes, compact small-model routing, model trace, config ownership, 71 tests,
  10 mutation proofs (`r01`-`r10`), probes, smoke registration and CI capture. 0016a and 0014a/0014b
  are not merged at base `29f9579d`, so H27-H30 remain pending and are recorded in
  `docs/evidence/0011a-model-routing-policy.md`.
