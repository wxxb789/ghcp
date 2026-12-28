# 0019c - M365 dashboard API, config persistence and account operations evidence

Goal: `goals/0019c-m365-dashboard-persistence.md`.

## Done when

- Codec 30 + Host 28 = 58 targeted cases pass on every tier-1 RID; the six rows in
  `docs/evidence/0019c-m365-dashboard-persistence/count-thresholds.json` match the contract
  R-COUNTS table (`probes/count-thresholds.oracle.json`): 25 `ConfigFileStoreTests`, 28
  `M365DashboardApiTests` and the five judgments in the four new 0019c Codec classes.
- Seven mutation proofs (`c01`, `c02`, `m01`, `m02`, `m03`, `d01`, `d02`) have schema-2
  descriptors and full raw red/green class-scoped TRX logs; every result is `caught`/`red`,
  no `not run`.
- Fixture and probe manifests claim every fixture, probe and evidence file; probes regenerate
  byte-identically; the smoke check `Goal 0019c m365 dashboard unregistered` is registered once
  in `Smoke.fs` and passes on every RID.
- The CI capture step runs after the last existing capture step on the implementation
  merge-base, and `evidence-guard --json` reports `findings: []`.

## Mutation proofs

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| c01 | `src/Ghcp/Features/GhcpConfiguration/ConfigFileStore.M365.cs:48` — seed the merged `m365` object from an empty object instead of the stored raw object | `Ghcp.CodecTests.ConfigFileStoreTests.M365UpdateMergesKnownPropertiesAndPreservesUnknownSubKey` | [red](0019c-m365-dashboard-persistence/mutations/c01.red.trx) | [green](0019c-m365-dashboard-persistence/mutations/c01.green.trx) | red |
| c02 | `src/Ghcp/Features/GhcpConfiguration/ConfigFileStore.M365.cs:61` — write JSON `null` instead of removing a cleared `m365` property | `Ghcp.CodecTests.ConfigFileStoreTests.M365UpdateClearsNullPropertyAndAbsentUpdateRemovesKey` | [red](0019c-m365-dashboard-persistence/mutations/c02.red.trx) | [green](0019c-m365-dashboard-persistence/mutations/c02.green.trx) | red |
| m01 | `src/Ghcp/Features/AccountRegistry/AccountRegistry.M365.cs:82` — use the update failure message for register failure | `Ghcp.HostTests.M365DashboardApiTests.RegisterFailureReportsCouldNotRegisterMessage` | [red](0019c-m365-dashboard-persistence/mutations/m01.red.trx) | [green](0019c-m365-dashboard-persistence/mutations/m01.green.trx) | red |
| m02 | `src/Ghcp/Features/AccountRegistry/AccountRegistry.M365.cs:309` — skip restoring the previous snapshot and table on configure failure | `Ghcp.HostTests.M365DashboardApiTests.ConfigureFailureRestoresSnapshotAndJournal` | [red](0019c-m365-dashboard-persistence/mutations/m02.red.trx) | [green](0019c-m365-dashboard-persistence/mutations/m02.green.trx) | red |
| m03 | `src/Ghcp/Features/AccountRegistry/AccountRegistry.M365.cs:355` — use the update failure message for remove failure | `Ghcp.HostTests.M365DashboardApiTests.RemoveFailureReportsCouldNotRemoveMessage` | [red](0019c-m365-dashboard-persistence/mutations/m03.red.trx) | [green](0019c-m365-dashboard-persistence/mutations/m03.green.trx) | red |
| d01 | `src/Ghcp/Features/DashboardM365/DashboardM365Projection.cs:188` — pick the first catalog model instead of the first Messages-capable model | `Ghcp.HostTests.M365DashboardApiTests.ClientModelPrefersMessagesCapableModel` | [red](0019c-m365-dashboard-persistence/mutations/d01.red.trx) | [green](0019c-m365-dashboard-persistence/mutations/d01.green.trx) | red |
| d02 | `src/Ghcp/Features/DashboardOverview/DashboardAccountHealthProjection.cs:128` — report `unavailable` instead of `not_applicable` for the M365 quota branch | `Ghcp.HostTests.M365DashboardApiTests.M365OverviewQuotaIsNotApplicable` | [red](0019c-m365-dashboard-persistence/mutations/d02.red.trx) | [green](0019c-m365-dashboard-persistence/mutations/d02.green.trx) | red |

## Base-red proofs

On implementation base `2796000f` (`origin/main` when this branch started; later merged
`79ba81b0` with Goal 0015 Responses emulator, and neither base contains 0019c code), every new 0019c Codec
and Host class filter matches zero tests (exit 8, zero-test TRX) and default smoke has no
`Goal 0019c` checks; the existing `ConfigFileStoreTests` has 22 rows and remains above its 0013b
threshold. At head the three new `ConfigFileStoreTests` rows pass (25 total), the four judging
Codec classes pass their thresholds, `M365DashboardApiTests` has 28 passed rows and the smoke check
passes on every RID.

## Head verification

| Class | Project | Passed | Threshold |
|---|---|---|---|
| `ConfigFileStoreTests` | `Ghcp.CodecTests` | 25 | 25 |
| `M365DashboardThresholdsTests` | `Ghcp.CodecTests` | 1 | 1 |
| `M365DashboardMutationPlanTests` | `Ghcp.CodecTests` | 1 | 1 |
| `M365DashboardProvenanceTests` | `Ghcp.CodecTests` | 2 | 2 |
| `M365DashboardMatrixCoverageTests` | `Ghcp.CodecTests` | 1 | 1 |
| `M365DashboardApiTests` | `Ghcp.HostTests` | 28 | 28 |

Targeted head runs: Codec 25 + 1 + 1 + 2 + 1 = 30, Host 28 (58 total). Adjacent 0019b, 0016a,
0016b, 0016c, 0013a and 0013b classes also ran green after the final change. `evidence-guard
--json` reports no findings, `git diff --check` is clean, and re-running
`parse-count-thresholds.ts`, `parse-mutation-plan.ts` and `check-generators.ts` reproduces the
generated probe outputs byte-identically.

## Probes and fixtures

`tests/Ghcp.CodecTests/Fixtures/DashboardM365/` holds `scope-coverage.json` and `manifest.json`,
pinned to ghc-proxy `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` with a clean checkout. `probes/`
holds `oracle-run.ts`, `parse-count-thresholds.ts`, `parse-mutation-plan.ts` and
`check-generators.ts`. Regenerate from the repository root:

- `bun docs/evidence/0019c-m365-dashboard-persistence/probes/parse-count-thresholds.ts`
- `bun docs/evidence/0019c-m365-dashboard-persistence/probes/parse-mutation-plan.ts`
- `GHCP_REPO_ROOT=<repo> GHCP_PROXY_ROOT=<clean ghc-proxy checkout at the pinned commit> NODE_PATH=<node_modules with typescript> bun docs/evidence/0019c-m365-dashboard-persistence/probes/check-generators.ts`

`oracle-run.ts` resolves `mdast-util-from-markdown`, `mdast-util-gfm` and `micromark-extension-gfm`
from `GHCP_PROXY_MODULES_ROOT` (default `Q:/repos/ghc-proxy`) when the pinned checkout has no
`node_modules`. The manifests and extracted JSON regenerate byte-identically.
