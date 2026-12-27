# Goal 0011b — Request policies implementation evidence

Goal 0011b implements the seven request-policy config keys (`modelReasoningEfforts`,
`acceptToolReference`, `responsesApiAutoCompactInput`, `responsesApiAutoContextManagement`,
`responsesApiContextManagementModels`, `responsesApiParameterFilters`,
`responsesApiParameterFiltersReplaceDefault`). Base commit:
`984df9ab88aca67e01b161b67c0d37f661e83bb0` (Goal 0011a merged). The pinned ghc-proxy checkout
is `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` at `Q:/.tools/temp/ghc-proxy-ee0b3d56` (clean
status verified by `parse-reference-request-policy.ts`).

## Regeneration

Probes under this directory use Bun 1.5.0 and the TypeScript compiler API from the pinned checkout;
no live upstream is contacted. Commands were run from the repository root:

```text
bun docs/evidence/0011b-request-policies/probes/parse-request-policy-tables.ts
bun docs/evidence/0011b-request-policies/probes/parse-reference-request-policy.ts
bun docs/evidence/0011b-request-policies/probes/claim-fixtures.ts
bun docs/evidence/0011b-request-policies/probes/check-generators.ts
```

`parse-request-policy-tables.ts` (mdast + GFM) parses the contract's R-COUNTS, behavior and
mutation-plan tables plus the four `0011b`-tagged parity-matrix rows into
`probes/count-thresholds.oracle.json`, `probes/matrix-rows.oracle.json` and
`probes/mutation-plan.json`, and writes `docs/evidence/0011b-request-policies/count-thresholds.json`
plus its manifest. `parse-reference-request-policy.ts` (TypeScript compiler API) verifies the
commit and sha256 of the eight pinned ghc-proxy files and emits `probes/reference-policy.oracle.json`
and its manifest (`ghcProxyCommit`, `ghcProxyClean: true`, eight `pinned` entries).
`claim-fixtures.ts` claims all six files under
`tests/Ghcp.CodecTests/Fixtures/ModelRoutingPolicy/RequestPolicies` with sha256 into
`probes/fixtures.manifest.json` (`oracleSource: "hand-authored"`) plus its manifest.
`check-generators.ts` records the import/call closure of all four probe scripts in
`probes/generators.check.json`.

## Filtered counts

Committed in `docs/evidence/0011b-request-policies/count-thresholds.json`: 11 class rows
(10 Codec classes summing 61, 1 Host class of 12, total 73), matching the contract's R-COUNTS table
(the Done-when prose says "10 rows"; the table itself has 11 class rows). The CI capture step
`Capture Goal 0011b filtered test counts` runs
`dotnet fsi build.fsx trx-counts --capture --trx artifacts/counts/0011b --thresholds docs/evidence/0011b-request-policies/count-thresholds.json`
after the 0011a capture step.

| Class | Project | Threshold |
|---|---|---:|
| `ModelReasoningEffortPolicyTests` | `Ghcp.CodecTests` | 9 |
| `AcceptToolReferencePolicyTests` | `Ghcp.CodecTests` | 6 |
| `ResponsesCompactionTests` | `Ghcp.CodecTests` | 8 |
| `ResponsesContextManagementTests` | `Ghcp.CodecTests` | 9 |
| `ResponsesParameterFilterPolicyTests` | `Ghcp.CodecTests` | 11 |
| `RequestPolicyConfigTests` | `Ghcp.CodecTests` | 10 |
| `RequestPolicyThresholdsTests` | `Ghcp.CodecTests` | 1 |
| `RequestPolicyMutationPlanTests` | `Ghcp.CodecTests` | 1 |
| `RequestPolicyProvenanceTests` | `Ghcp.CodecTests` | 3 |
| `RequestPolicyMatrixCoverageTests` | `Ghcp.CodecTests` | 3 |
| `RequestPolicyParityTests` | `Ghcp.HostTests` | 12 |

Head filtered runs on this branch (Windows x64) passed with `failed = 0`: Codec rows 9, 6, 8, 9,
11, 10, 1, 1, 3, 3 (sum 61) and Host parity 12.

Goal 0011a's `tests/Ghcp.CodecTests/Fixtures/ModelRoutingPolicy/Routing/config.cases.json` and its
probe manifests were refreshed from pending to applied because 0011b applies the seven keys;
re-running 0011a's `parse-routing-tables.ts` and `claim-fixtures.ts` reproduces them byte-identically.

## Base-red must-fail

On base `984df9ab`, each new-class filter exits 8 with a zero-test TRX (`Counters/@total = 0`):
`ModelReasoningEffortPolicyTests`, `AcceptToolReferencePolicyTests`, `ResponsesCompactionTests`,
`ResponsesContextManagementTests`, `ResponsesParameterFilterPolicyTests`,
`RequestPolicyConfigTests`, `RequestPolicyThresholdsTests`, `RequestPolicyMutationPlanTests`,
`RequestPolicyProvenanceTests`, `RequestPolicyMatrixCoverageTests` (Codec) and
`RequestPolicyParityTests` (Host). Artifacts:
`artifacts/0011b/base/base-<Class>.trx`.
On head the same filters exit 0 with the counts above.

Existing updated tests were green on base and on head:

| Test | Base artifact | Base result | Head result |
|---|---|---|---|
| `Ghcp.CodecTests.GhcpConfigResilienceTests.PendingKeysAreListedOnceWithTheirGoals` | `artifacts/0011b/base/base-GhcpConfigResilienceTests.PendingKeysAreListedOnceWithTheirGoals.trx` | 1 passed | H6 re-pinned to `responsesOfficialEmulator (0015)` |
| `Ghcp.CodecTests.GhcpOptionsResolverTests.PendingKeysWarnOnce` | `artifacts/0011b/base/base-GhcpOptionsResolverTests.PendingKeysWarnOnce.trx` | 1 passed | H7 re-pinned to `responsesOfficialEmulator (0015)` |
| `Ghcp.HostTests.ConfigCommandTests.PendingKeysPrintOneWarningNamingAllOfThem` | `artifacts/0011b/base/base-ConfigCommandTests.PendingKeysPrintOneWarningNamingAllOfThem.trx` | 1 passed | H8 re-pinned to `responsesOfficialEmulator (0015)` |

Base smoke (`build.fsx smoke --rid win-x64 --json artifacts/0011b/base/smoke.json` on the base
worktree) has 58 passing checks and contains none of `responses-auto-compact-input`,
`responses-context-management-config`, `accept-tool-reference-count` (copied to
`artifacts/0011b/base/base-smoke.json`). Head smoke (`artifacts/smoke.json`) has 61 passing
checks, no non-passing check, and the three 0011b cases at `status = "pass"`
(`responses-auto-compact-input`: 2 input items, pre absent; `responses-context-management-config`:
threshold 50000; `accept-tool-reference-count`: numeric `input_tokens`).

## Mutation proofs

One mutation per id, one physical line replaced by one, the mutated line restored before the green
run, both logs at implementation commit
`203d129d0f268e10fe308013f57c49a1c34e7974` (ancestor of `HEAD`). TUnit runs use
`--output detailed` with a class-scoped `--treenode-filter`; red TRX fails the cited test, green
TRX is a completed clean run with the cited test passed. `p06` mutates the marker-removal decision
(`markerRemovals.Add` -> `markerSurvivors.Add`) rather than the planned
`finalItems -> markerSurvivors` scan swap: the scan swap fails `IndexIsComputedAfterUnresolvableFilter`
but does not fail the contract-named proof test `IndexIsComputedAfterMarkerRemoval`, because
`markerSurvivors` is already after marker removal; keeping the empty marker message as a survivor
does fail the named proof test while still proving compaction index computation runs after marker
removal.

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| p01 | Messages validator ignores `acceptToolReference` `src/Ghcp/Features/GenerativePipeline/GenerativePipelineRunner.cs:356` | `Ghcp.HostTests.RequestPolicyParityTests.MessagesToolReferenceForwardedWhenAccepted` | [red](0011b-request-policies/mutations/p01.red.trx) | [green](0011b-request-policies/mutations/p01.green.trx) | red |
| p02 | count_tokens validator ignores `acceptToolReference` `src/Ghcp/Features/MessagesCountTokens/MessagesCountTokensHandler.cs:119` | `Ghcp.HostTests.RequestPolicyParityTests.CountTokensAcceptsToolReferenceOnlyWhenConfigured` | [red](0011b-request-policies/mutations/p02.red.trx) | [green](0011b-request-policies/mutations/p02.green.trx) | red |
| p03 | enabled effort replaced by `high` `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesRequestEncoder.Tools.cs:183` | `Ghcp.CodecTests.ModelReasoningEffortPolicyTests.EnabledUsesConfiguredEffort` | [red](0011b-request-policies/mutations/p03.red.trx) | [green](0011b-request-policies/mutations/p03.green.trx) | red |
| p04 | adaptive effort replaced by configured lookup `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesRequestEncoder.Tools.cs:176` | `Ghcp.CodecTests.ModelReasoningEffortPolicyTests.AdaptiveStaysMediumDespiteConfig` | [red](0011b-request-policies/mutations/p04.red.trx) | [green](0011b-request-policies/mutations/p04.green.trx) | red |
| p05 | compaction guard inverted `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesPatchPlan.Policies.cs:16` | `Ghcp.CodecTests.ResponsesCompactionTests.DropsItemsBeforeLatestCompaction` | [red](0011b-request-policies/mutations/p05.red.trx) | [green](0011b-request-policies/mutations/p05.green.trx) | red |
| p06 | marker-only message kept as survivor `src/Ghcp/Features/OpenAiResponsesProtocol/OpenAiResponsesRequestScanner.cs:72` | `Ghcp.CodecTests.ResponsesCompactionTests.IndexIsComputedAfterMarkerRemoval` | [red](0011b-request-policies/mutations/p06.red.trx) | [green](0011b-request-policies/mutations/p06.green.trx) | red |
| p07 | context management enabled flag forced true `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesPatchPlan.Policies.cs:34` | `Ghcp.CodecTests.ResponsesContextManagementTests.DisabledDoesNotInject` | [red](0011b-request-policies/mutations/p07.red.trx) | [green](0011b-request-policies/mutations/p07.green.trx) | red |
| p08 | default threshold raised to 60000 `src/Ghcp/Features/CopilotResponsesWire/ResponsesContextManagement.cs:6` | `Ghcp.CodecTests.ResponsesContextManagementTests.DefaultThresholdIs50000` | [red](0011b-request-policies/mutations/p08.red.trx) | [green](0011b-request-policies/mutations/p08.green.trx) | red |
| p09 | existing `context_management` root key ignored `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesPatchPlan.Policies.cs:38` | `Ghcp.CodecTests.ResponsesContextManagementTests.ExistingContextManagementPreserved` | [red](0011b-request-policies/mutations/p09.red.trx) | [green](0011b-request-policies/mutations/p09.green.trx) | red |
| p10 | reasoning default filter disabled `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesPatchPlan.Policies.cs:85` | `Ghcp.CodecTests.ResponsesParameterFilterPolicyTests.DefaultStripsTemperatureAndTopPForReasoningModel` | [red](0011b-request-policies/mutations/p10.red.trx) | [green](0011b-request-policies/mutations/p10.green.trx) | red |
| p11 | `replaceDefault` ignored `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesPatchPlan.Policies.cs:86` | `Ghcp.CodecTests.ResponsesParameterFilterPolicyTests.ReplaceDefaultDisablesDefaultWithoutRules` | [red](0011b-request-policies/mutations/p11.red.trx) | [green](0011b-request-policies/mutations/p11.green.trx) | red |
| p12 | model glob match replaced by always-false `src/Ghcp/Features/CopilotResponsesWire/ResponsesParameterFilterResolver.cs:34` | `Ghcp.CodecTests.ResponsesParameterFilterPolicyTests.UserGlobRuleStripsParams` | [red](0011b-request-policies/mutations/p12.red.trx) | [green](0011b-request-policies/mutations/p12.green.trx) | red |

## Design, constraints and pending coordination

- New Kernel/Wire types: `RequestPolicyOptions` (defaults, ordinal model map,
  `GetModelReasoningEffort` fallback `high`) and `ResponseParameterFilterRule`. Config keys are owned
  by `0011b` with `AppliedInThisBuild = true`; effective accessors, runtime options, start mapping
  and `GhcpApplication` DI wiring follow H1-H5.
- `CopilotResponsesWire` gains `ResponsesContextManagement`, `ResponsesParameterFilterResolver`,
  `CopilotResponsesPatchPlan.Policies.cs`, `CopilotResponsesPatchPlan.Base.cs`, and the
  `CopilotResponsesRequestEncoder.Facts.cs` partial extraction (main encoder stays <= 796 lines).
  Fixed order: compaction -> phase -> context management -> parameter filters -> output floor ->
  stream-null -> effort clamp. `ResponsesBeforeLatestCompaction` is facts-marked and scanner
  compaction marks use `finalItems`; translated facts carry root keys/compaction facts via
  `CopilotResponsesTranslatedFacts` and `GenerationPlan.RewriteFacts`.
- Parameter filters reuse `ModelGlob.Matches` (`CopilotResponsesWire -> ModelRoutingPolicy`);
  the reference `*-codex` `top_p` exemption is deleted (decision 16), recorded in the `gpt5-shims`
  parity delta.
- **Pending conditional pins:** 0016a is not merged at this base. H26-H27 (dashboard behavior input
  and model projection `responsesParameterFilters`/`contextManagement`) are recorded pending;
  their implementation must consume `RequestPolicyOptions` and
  `ResponsesParameterFilterResolver.Resolve` as specified in the contract.
- Design docs updated: `docs/design/parity-matrix.md` (0011b config-key row, `gpt5-shims` delta),
  `docs/design/canonical-ir.md` (configurable Responses ops), `docs/design/slice-map.md` and
  `.harness/slice-dependencies.txt` (`CopilotResponsesWire -> ModelRoutingPolicy`).

## Smoke

`docs/evidence/0011b-request-policies/smoke-expected.json` lists the three 0011b cases.
`.harness/SmokeRequestPolicy.fs` is compiled after `SmokeModelRouting.fs` and called after
`SmokeModelRouting.run`. The compaction smoke request carries the required compaction item `id`
(the Responses validator requires it; the contract's smoke table omitted it).

## Verification

Run after the last code/harness edit on Windows x64:

- Full `build.fsx gate --group all` result and per-check summary are recorded in the PR report.
- `git diff --check` clean.
- `evidence-guard --json` findings `[]`.
- Probe rerun produces byte-identical outputs/manifests.
- `build.fsx smoke --rid win-x64` includes the three 0011b cases passing.
