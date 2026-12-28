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
| r01 | `src/Ghcp/Features/DashboardRefresh/DashboardMetadataRefresher.cs:170` — run per-account sources outside the account runtime bind | `Ghcp.CodecTests.DashboardMetadataRefreshTests.PerAccountRefreshBindsRuntime` | [red](0016c-dashboard-refresh-contract/mutations/r01.red.trx) | [green](0016c-dashboard-refresh-contract/mutations/r01.green.trx) | red |
| x01 | `src/Ghcp/Features/DashboardContract/DashboardContractSchemaWriter.cs:51` — `Check` reports no drift for differing schema bytes | `Ghcp.CodecTests.DashboardContractExportTests.CheckModeFailsOnDrift` | [red](0016c-dashboard-refresh-contract/mutations/x01.red.trx) | [green](0016c-dashboard-refresh-contract/mutations/x01.green.trx) | red |

## Base-red proofs

## Head verification

## Deviations and review resolutions
