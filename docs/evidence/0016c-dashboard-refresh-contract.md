# 0016c - Dashboard metadata refresh and contract export evidence

Goal: `goals/0016c-dashboard-refresh-contract.md`.

## Done when

- Codec 21 + Host 4 = 25 targeted cases pass and `count-thresholds.json` matches the contract
  R-COUNTS table (6 rows).
- Mutations `r01` and `x01` are caught with full raw red/green TRX logs.
- Base-red outputs under `artifacts/0016c/base/` show the new class filters exit 8, the smoke check
  is absent and `ui-contract`/`ui-contract.drift` are red on the base.
- Probes regenerate byte-identically and the `Goal 0016c dashboard metadata refresh` smoke check
  passes on the published binary.

## Mutation proofs

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| r01 | `src/Ghcp/Features/DashboardRefresh/DashboardMetadataRefresher.cs:201` — run per-account sources outside the account runtime bind | `Ghcp.CodecTests.DashboardMetadataRefreshTests.PerAccountRefreshBindsRuntime` | [red](0016c-dashboard-refresh-contract/mutations/r01.red.trx) | [green](0016c-dashboard-refresh-contract/mutations/r01.green.trx) | red |
| x01 | `src/Ghcp/Features/DashboardContract/DashboardContractSchemaWriter.cs:51` — `Check` reports no drift for differing schema bytes | `Ghcp.CodecTests.DashboardContractExportTests.CheckModeFailsOnDrift` | [red](0016c-dashboard-refresh-contract/mutations/x01.red.trx) | [green](0016c-dashboard-refresh-contract/mutations/x01.green.trx) | red |

## Base-red proofs

On base `880d6d8e` (`origin/main` at implementation start, after the 0019b merge with 0016a/0016b
already merged; the branch was later rebased onto `54fa10a3` after the 0014a merge and neither base
contains 0016c code), every new class filter ran with
`--no-build --no-restore` and exited 8 with a zero-test TRX (`Counters/@total = 0`) under
`artifacts/0016c/base/`: `base-DashboardMetadataRefreshTests.trx`,
`base-DashboardContractExportTests.trx`, `base-DashboardContractThresholdsTests.trx`,
`base-DashboardContractMutationPlanTests.trx`, `base-DashboardContractProvenanceTests.trx` and
`base-DashboardRefreshRouteTests.trx` (6 files). On the same base, `dotnet fsi build.fsx ui-contract
--check` exited 2 with `unknown command: ui-contract` and no `contract/dashboard`, and
`dotnet fsi build.fsx self-test --filter ui-contract.drift --json artifacts/0016c/base/ui-contract-drift.json`
exited 1 writing `{"schema":1,"cases":[]}`. `dotnet fsi build.fsx smoke --json
artifacts/0016c/base/smoke.json` on that base exited 0 with `ok: true`, 69 checks and none named
`Goal 0016c dashboard metadata refresh`.

## Head verification

| Class | Project | Passed | Threshold |
|---|---|---|---|
| `DashboardMetadataRefreshTests` | `Ghcp.CodecTests` | 10 | 10 |
| `DashboardContractExportTests` | `Ghcp.CodecTests` | 8 | 8 |
| `DashboardContractThresholdsTests` | `Ghcp.CodecTests` | 1 | 1 |
| `DashboardContractMutationPlanTests` | `Ghcp.CodecTests` | 1 | 1 |
| `DashboardContractProvenanceTests` | `Ghcp.CodecTests` | 1 | 1 |
| `DashboardRefreshRouteTests` | `Ghcp.HostTests` | 4 | 4 |

Targeted head runs: Codec 10 + 8 + 1 + 1 + 1 = 21, Host 4 (25 total). Adjacent 0016a/0016b
dashboard classes also ran green after the final change (Codec `Dashboard*Tests` 104 total, Host
`Dashboard*Tests` 56 total), together with `Request*Tests` (Codec 102, Host 68),
`GitHubTokenStoreMutationTests` (8) and `CorsRouteTests` (9).

`dotnet fsi build.fsx smoke --json artifacts/smoke.json` exits 0 with `ok: true`, 70 checks, and
`Goal 0016c dashboard metadata refresh` passes. `dotnet fsi build.fsx ui-contract --check` exits 0
with 10 schema files matching; `dotnet fsi build.fsx self-test --filter ui-contract.drift --json
artifacts/0016c/ui-contract-drift.json` exits 0 with `passed: true`. Re-running
`parse-count-thresholds.ts`, `parse-mutation-plan.ts` and `check-generators.ts` reproduces
`count-thresholds.oracle.json`, `mutation-plan.json`, `fixtures.manifest.json`,
`schemas.manifest.json`, `generators.check.json`, their manifests and out files byte-identically.
`evidence-guard` reports no findings.

## Deviations and review resolutions

- **Mutation lines.** The goal's test-quality table cites pre-implementation slice-map lines
  (`DashboardMetadataRefresher.cs:118`, `DashboardContractSchemaWriter.cs:82`). The committed
  descriptors and evidence table cite the actual committed lines: `DashboardMetadataRefresher.cs:201`
  (the `_runtimes.Bind(account.Runtime)` line) and `DashboardContractSchemaWriter.cs:51` (the
  byte-comparison branch).
- **Refresh settlement.** The per-account timeout awaits the aborted source task's settlement
  before mapping the failed source, and a completed in-flight refresh is settled synchronously in
  `Refresh` before a new request can join it, so timeout cleanup and post-completion recovery are
  deterministic under parallel test execution (the 0016c fixture contract requires both).
- **Request schema annotations.** `DashboardAccountsRequestSchemas` records gained explicit
  `JsonPropertyName` attributes and a default-null `GheDomain` parameter so the exported
  `dashboard-accounts.schema.json` `$defs` use the wire names and optional `gheDomain`; the 0016b
  strict request parser and validation behavior are unchanged.
- **Unique test helpers.** The Host route test delegates are named `RouteIdentityRefresher` /
  `RouteModelRefresher` to keep top-level/nested type names unique across the repository
  (`naming-guard`).
