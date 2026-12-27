# Goal 0011a — Model routing policy implementation evidence

Goal 0011a implements config `modelRewrites`, D5 Claude family fallback on every generative
resolution scope, compact small-model routing for Anthropic Messages, and the model-resolution
trace (`ModelResolutionResult.Steps`, `PatchOutcome.ModelTrace`, `ModelTraceStep`). Base commit:
`29f9579d383847b2530aa226a736d43ad4fd6cb7` (activation PR; product code is the same as
`462beb2c`). The pinned ghc-proxy checkout is `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` at
`Q:/.tools/temp/ghc-proxy-ee0b3d56` (clean status verified by `parse-reference-routing.ts`).

## Regeneration

Probes under this directory use Bun 1.5.0 and the TypeScript compiler API from the pinned checkout;
no live upstream is contacted. Commands were run from the repository root with `NODE_PATH` pointing
at the pinned checkout's `node_modules` where needed (the scripts resolve `typescript` through the
pinned checkout's `package.json` as well):

```text
bun docs/evidence/0011a-model-routing-policy/probes/parse-routing-tables.ts
bun docs/evidence/0011a-model-routing-policy/probes/parse-reference-routing.ts
bun docs/evidence/0011a-model-routing-policy/probes/claim-fixtures.ts
bun docs/evidence/0011a-model-routing-policy/probes/check-generators.ts
```

`parse-routing-tables.ts` parses the contract's filtered-count, composition, E-row, mutation-plan
and parity rows into `probes/count-thresholds.oracle.json`, `probes/matrix-rows.oracle.json` and
`probes/mutation-plan.json`, and writes its own manifest. `parse-reference-routing.ts` reads the
five pinned ghc-proxy routing files with the TypeScript AST, verifies the pinned commit and file
hashes, and emits `probes/reference-routing.oracle.json` plus its manifest (including
`ghcProxyCommit`, `ghcProxyClean: true` and the five `pinned` entries). `claim-fixtures.ts` claims
all four files under `tests/Ghcp.CodecTests/Fixtures/ModelRoutingPolicy/Routing` with sha256 into
`probes/fixtures.manifest.json` (`oracleSource: "hand-authored"`) plus its manifest.
`check-generators.ts` records the import/call closure of all four probe scripts in
`probes/generators.check.json`.

## Filtered counts

Committed in `docs/evidence/0011a-model-routing-policy/count-thresholds.json` (10 class rows,
Codec 9 rows summing 59, Host 1 row of 12, total 71) and enforced by the
`Capture Goal 0011a filtered test counts` step in `.github/workflows/ci.yml` after the 0013b capture
step:

| Class | Project | Threshold |
|---|---|---:|
| `ModelRewritePolicyTests` | `Ghcp.CodecTests` | 12 |
| `ModelFamilyFallbackScopeTests` | `Ghcp.CodecTests` | 9 |
| `CompactModelRoutingTests` | `Ghcp.CodecTests` | 14 |
| `ModelRoutingTraceTests` | `Ghcp.CodecTests` | 6 |
| `ModelRoutingConfigTests` | `Ghcp.CodecTests` | 10 |
| `ModelRoutingThresholdsTests` | `Ghcp.CodecTests` | 1 |
| `ModelRoutingMutationPlanTests` | `Ghcp.CodecTests` | 1 |
| `ModelRoutingProvenanceTests` | `Ghcp.CodecTests` | 3 |
| `ModelRoutingMatrixCoverageTests` | `Ghcp.CodecTests` | 3 |
| `ModelRoutingPolicyParityTests` | `Ghcp.HostTests` | 12 |

Head filtered TRX runs on this branch (`artifacts/0011a/head/<Class>.trx`, Windows x64) passed:
Codec rows 12, 9, 14, 6, 10, 1, 1, 3, 3 (sum 59) and Host parity 12, all with `failed = 0`.

## Base-red must-fail

On base `29f9579d`, each new-class filter exits 8 with a zero-test TRX (`Counters/@total = 0`):
`ModelRewritePolicyTests`, `ModelFamilyFallbackScopeTests`, `CompactModelRoutingTests`,
`ModelRoutingTraceTests`, `ModelRoutingConfigTests`, `ModelRoutingThresholdsTests`,
`ModelRoutingMutationPlanTests`, `ModelRoutingProvenanceTests`, `ModelRoutingMatrixCoverageTests`
(Codec) and `ModelRoutingPolicyParityTests` (Host). Artifacts:
`artifacts/0011a/base/base-<Class>.trx` and the matching command logs in the local run directory.
On head the same filters exit 0 with the counts above.

Existing updated tests were green on base and on head:

| Test | Base artifact | Base result | Head result |
|---|---|---|---|
| `Ghcp.CodecTests.ClaudeFamilyResolutionTests.ChatScopeSkipsFamilyMapping` | `artifacts/0011a/base/base-ClaudeFamilyResolutionTests.ChatScopeSkipsFamilyMapping.trx` | 1 passed | renamed to `ChatScopeMapsFamily`; `ClaudeFamilyResolutionTests` 39 passed |
| `Ghcp.CodecTests.GhcpConfigResilienceTests.PendingKeysAreListedOnceWithTheirGoals` | `artifacts/0011a/base/base-GhcpConfigResilienceTests.PendingKeysAreListedOnceWithTheirGoals.trx` | 1 passed | `GhcpConfigResilienceTests` 28 passed |
| `Ghcp.CodecTests.GhcpOptionsResolverTests.PendingKeysWarnOnce` | `artifacts/0011a/base/base-GhcpOptionsResolverTests.PendingKeysWarnOnce.trx` | 1 passed | `GhcpOptionsResolverTests` 23 passed |
| `Ghcp.HostTests.ConfigCommandTests.PendingKeysPrintOneWarningNamingAllOfThem` | `artifacts/0011a/base/base-ConfigCommandTests.PendingKeysPrintOneWarningNamingAllOfThem.trx` | 1 passed | `ConfigCommandTests` pending expectation updated to `0011b` |

Base smoke (`build.fsx smoke --rid win-x64 --json artifacts/0011a/base/smoke.json` on the base
worktree, copied to `artifacts/0011a/base/base-smoke.json`) had 55 passing checks and none of
`model-rewrite-config`, `compact-small-model`, `family-fallback-chat`. Head smoke
(`artifacts/0011a/head/smoke.json`, copied to `artifacts/smoke.json`) has 58 passing checks, all
three 0011a checks at `status = "pass"` (`200`, one capture on the expected path with model
`gpt-4.1`, `claude-haiku-4.5`, `claude-opus-5.5`), and no non-passing check.

## Mutation proofs

One mutation per id, one physical line replaced by one, the mutated line restored before the green
run, both logs at the implementation commit recorded in each descriptor
(`eea4dbc5fa0b0a42d033c4f9a09fbd73791ce2f9`, ancestor of `HEAD`). TUnit runs use
`--output detailed` with a class-scoped `--treenode-filter`; red TRX fails the cited test, green TRX
is a completed clean run with the cited test passed. r03 uses the equivalent always-true condition
`pattern.IndexOf('*') < 0 || pattern.Length >= 0` because the literal `-1 < 0` replacement triggers
CS0162 (unreachable code) under warnings-as-errors; the `*` is still treated literally.

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| r01 | rule target dash/dot lookup removed `src/Ghcp/Features/ModelRoutingPolicy/ModelRewritePolicy.cs:28` | `Ghcp.CodecTests.ModelRewritePolicyTests.RuleTargetIsDashDotNormalized` | [red](0011a-model-routing-policy/mutations/r01.red.trx) | [green](0011a-model-routing-policy/mutations/r01.green.trx) | red |
| r02 | first-match `break` becomes `continue` `src/Ghcp/Features/ModelRoutingPolicy/ModelRewritePolicy.cs:34` | `Ghcp.CodecTests.ModelRewritePolicyTests.FirstMatchingRuleWins` | [red](0011a-model-routing-policy/mutations/r02.red.trx) | [green](0011a-model-routing-policy/mutations/r02.green.trx) | red |
| r03 | `*` treated literally in glob dispatch `src/Ghcp/Features/ModelRoutingPolicy/ModelGlob.cs:14` | `Ghcp.CodecTests.ModelRewritePolicyTests.GlobStarMatchesSuffixAndPrefix` | [red](0011a-model-routing-policy/mutations/r03.red.trx) | [green](0011a-model-routing-policy/mutations/r03.green.trx) | red |
| r04 | family stub restricted to Messages `src/Ghcp/Features/ModelResolution/ModelResolver.cs:49` | `Ghcp.CodecTests.ClaudeFamilyResolutionTests.ChatScopeMapsFamily` | [red](0011a-model-routing-policy/mutations/r04.red.trx) | [green](0011a-model-routing-policy/mutations/r04.green.trx) | red |
| r05 | family stub skips Responses `src/Ghcp/Features/ModelResolution/ModelResolver.cs:49` | `Ghcp.CodecTests.ModelFamilyFallbackScopeTests.ResponsesScopeMapsFamily` | [red](0011a-model-routing-policy/mutations/r05.red.trx) | [green](0011a-model-routing-policy/mutations/r05.green.trx) | red |
| r06 | compact system-prompt prefix check weakened to `Contains` `src/Ghcp/Features/AnthropicMessagesProtocol/AnthropicMessagesRequestFacts.cs:325` | `Ghcp.CodecTests.CompactModelRoutingTests.SystemPrefixMidTextDoesNotRoute` | [red](0011a-model-routing-policy/mutations/r06.red.trx) | [green](0011a-model-routing-policy/mutations/r06.green.trx) | red |
| r07 | context-token final decision inverted `src/Ghcp/Features/ModelRoutingPolicy/ContextBetaParser.cs:72` | `Ghcp.CodecTests.CompactModelRoutingTests.ContextBetaSkipsCompact` | [red](0011a-model-routing-policy/mutations/r07.red.trx) | [green](0011a-model-routing-policy/mutations/r07.green.trx) | red |
| r08 | small endpoint subset check replaced by length check `src/Ghcp/Features/ModelRoutingPolicy/MessagesCompactPolicy.cs:42` | `Ghcp.CodecTests.CompactModelRoutingTests.SmallEndpointSubsetRejected` | [red](0011a-model-routing-policy/mutations/r08.red.trx) | [green](0011a-model-routing-policy/mutations/r08.green.trx) | red |
| r09 | count_tokens path given compact facts `src/Ghcp/Features/MessagesCountTokens/MessagesCountTokensHandler.cs:172` | `Ghcp.CodecTests.CompactModelRoutingTests.NonMessagesScopesAndCountTokensNeverCompact` | [red](0011a-model-routing-policy/mutations/r09.red.trx) | [green](0011a-model-routing-policy/mutations/r09.green.trx) | red |
| r10 | compact trace tag replaced by autocorrect `src/Ghcp/Features/ModelRoutingPolicy/ModelRoutingResolver.cs:33` | `Ghcp.CodecTests.ModelRoutingTraceTests.CompactTraceComesAfterRewrite` | [red](0011a-model-routing-policy/mutations/r10.red.trx) | [green](0011a-model-routing-policy/mutations/r10.green.trx) | red |

## Design, constraints and pending coordination

- New slice `src/Ghcp/Features/ModelRoutingPolicy/`: `ModelRoutingOptions`, `ModelRewritePolicy`,
  `ModelGlob`, `ModelRewriteResult`, `ModelRewriteReason`, `ContextBetaParser`,
  `MessagesCompactPolicy`, `MessagesRoutingFacts`, `ModelRoutingResolver`. Cross-slice dependencies
  are `ModelRoutingPolicy -> GhcpConfiguration`, `ModelRoutingPolicy -> ModelCatalog`,
  `ModelRoutingPolicy -> ModelResolution`, `MessagesCountTokens -> ModelRoutingPolicy`.
- `ModelResolver` applies D5 family fallback on Chat, Messages, Responses and
  `count_tokens` (`ModelResolutionScope`), emitting `MODEL_RESOLVE` steps and `Reason = Family`.
  `ModelRoutingResolver` orders rewrite, compact, then resolver lookup; rewrite steps carry
  `CONFIG_REWRITE` or `AUTO_CORRECT`, compact steps carry `COMPACT`. `ModelTraceTag` also defines
  `OVERLOAD_FALLBACK` for 0011c.
- Config keys `modelRewrites`, `smallModel`, `compactUseSmallModel` are owned/applied by `0011a`;
  the seven 0011b keys remain owner `0011b` with `AppliedInThisBuild = false` and are still
  reported as pending. No new package, CLI flag, guard, command, or AOT dependency was added.
- `PatchOutcome.ModelTrace` and `ModelTraceStep` are the shared trace contract for 0011b/0011c;
  0011a leaves their policy scope untouched.
- **Pending conditional pins:** 0016a and 0014a/0014b are not merged at this base. H27
  (`GenerativePipelineRunner.Activity.BuildSourceSteps` trace projection into
  `ObservedModelTransform`), H28 (`DashboardBehaviorInput` rewrites/compact projection), H29
  (dashboard behavior assertions in `ModelRoutingPolicyParityTests`) and H30 (016a/0014 handlers
  calling `ModelRewritePolicy.Apply`) are recorded pending; their implementation must adopt
  `ModelResolutionResult.Steps` instead of re-deriving from `Reason`, and 0014a/0014b must consume
  this policy when they land.
- Design docs updated: `docs/design/parity-matrix.md` (routing row split/relabel 0011a, fallback env
  row tag, family-fallback delta activation, scope note, config-key row),
  `docs/design/canonical-ir.md` (`ModelResolver` all-scope row, model-resolution trace section),
  `docs/design/slice-map.md` plus `.harness/slice-dependencies.txt`.

## Verification

Run after the last code/harness edit on Windows x64 with `NuGetAudit=false`:

- `dotnet build Ghcp.slnx -c Release` — 0 warnings, 0 errors.
- `dotnet format Ghcp.slnx --verify-no-changes --no-restore` — exit 0 (IMPORTS clean).
- Filtered 0011a runs — Codec 59 passed across nine classes, Host `ModelRoutingPolicyParityTests`
  12 passed; base zero-match and base-green updated-test TRX recorded under `artifacts/0011a/base`.
- Adjacent regression runs (Claude family resolution 39, config resilience 28, options resolver 23,
  Host config command pending expectation, count-tokens and cross-wire suites) — green.
- Guards (`self-test`, `scrape-guard`, `platform-guard`, `naming-guard`, `slice-deps-guard`,
  `loc-guard`, `trust-guard`, `deprecated-field-guard`, `evidence-guard --json`) — see final report
  and the `artifacts/0011a` logs for exit codes and empty findings.
- Probe rerun — all four probes regenerated byte-identical outputs and manifests.
- `build.fsx smoke --rid win-x64` — 58 checks passed, including the three 0011a cases.
- `git diff --check` — clean.
