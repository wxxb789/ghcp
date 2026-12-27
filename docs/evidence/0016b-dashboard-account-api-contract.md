# 0016b - Dashboard account API, account mutations and device auth evidence

Goal: `goals/0016b-dashboard-account-api-contract.md`.

## Done when

- Codec 58 + Host 27 = 85 targeted cases pass and the `count-thresholds.json` rows match the
  contract R-COUNTS table (9 rows).
- Base-red on `888983b1` (the 0016a merge base; zero tests in every new class, exit 8),
  14 mutation proofs (`a01`-`s02`), probes regenerate byte-identically, and the two
  `SmokeDashboardAccounts.fs` checks pass on the published binary.

## Deviations and review resolutions

- **Bootstrap provider lifetime**: the live smoke checks exposed that `StartCommand` disposed the
  bootstrap DI provider (owner of `GitHubTokenStore`) before app startup, so registry mutations
  failed with `ObjectDisposedException` on the published binary while in-process Host tests passed.
  `StartCommand` now disposes that provider with `await using` at method scope, keeping the token
  store alive for the whole app lifetime; the smoke `DELETE` and device-auth session checks cover it.
- **LOC cap**: `StartCommand` is held at 795 lines (< 800) and the Host API test helpers moved to the
  partial aspect `DashboardAccountApiTests.Fixtures.cs`; the test class and its 18 methods are
  unchanged.
- **Mutation `g01` line**: `DashboardAccessGuardFilter` returns `requiresJsonBody` directly after the
  absent Content-Type check; the descriptor records the committed line `:89`.
- **Review round r3**: production refresh cleanups are derived from startup runtimes in
  `AccountRegistryFactory.Create` and `LegacyAccountMigration.BootstrapAsync`, and the registry
  derives them for every startup runtime by default; `RegisterRefreshCleanup`, `IsStopped` and
  `WaitForAuthenticationAsync` were removed. Dashboard persistence validates rebased routing against
  on-disk `credentials.json` account names (cross-process add/remove regression rows), wraps
  transaction-begin failures in the per-operation `AccountManagementException` messages, and uses a
  non-aborted token for journal, mutation, commit and rollback steps. The dashboard content-type
  guard compares paths case-insensitively.

## Mutation proofs

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| a01 | `src/Ghcp/Features/AccountRegistry/AccountRegistry.Persistence.cs:21` — skip the create-only credential write in the add journal | `Ghcp.CodecTests.DashboardAccountMutationTests.AddPersistsCredentialAndRoutingInJournal` | [red](0016b-dashboard-account-api-contract/mutations/a01.red.trx) | [green](0016b-dashboard-account-api-contract/mutations/a01.green.trx) | red |
| a02 | `src/Ghcp/Features/AccountRegistry/AccountRegistry.Persistence.cs:110` — skip the transaction rollback after a mutation failure | `Ghcp.CodecTests.DashboardAccountMutationTests.AddRoutingWriteFailureRestoresCredential` | [red](0016b-dashboard-account-api-contract/mutations/a02.red.trx) | [green](0016b-dashboard-account-api-contract/mutations/a02.green.trx) | red |
| a03 | `src/Ghcp/Features/AccountRegistry/AccountRegistry.Mutations.cs:342` — accept the reserved `m365` account name in add validation | `Ghcp.CodecTests.DashboardAccountMutationTests.AddReservedM365NameIs409` | [red](0016b-dashboard-account-api-contract/mutations/a03.red.trx) | [green](0016b-dashboard-account-api-contract/mutations/a03.green.trx) | red |
| a04 | `src/Ghcp/Features/AccountRegistry/AccountRegistry.Mutations.cs:208` — allow removing the default account | `Ghcp.CodecTests.DashboardAccountMutationTests.RemoveDefaultAccountIs409` | [red](0016b-dashboard-account-api-contract/mutations/a04.red.trx) | [green](0016b-dashboard-account-api-contract/mutations/a04.green.trx) | red |
| a05 | `src/Ghcp/Features/AccountRegistry/AccountRegistry.Mutations.cs:399` — keep hostname mappings for the removed account | `Ghcp.CodecTests.DashboardAccountMutationTests.RemovePersistsCredentialAndRoutingInJournal` | [red](0016b-dashboard-account-api-contract/mutations/a05.red.trx) | [green](0016b-dashboard-account-api-contract/mutations/a05.green.trx) | red |
| a06 | `src/Ghcp/Features/AccountRegistry/AccountRegistry.Mutations.cs:239` — stop refresh cleanup after remove commit | `Ghcp.CodecTests.DashboardAccountMutationTests.RemoveStopsRefreshCleanupAfterCommit` | [red](0016b-dashboard-account-api-contract/mutations/a06.red.trx) | [green](0016b-dashboard-account-api-contract/mutations/a06.green.trx) | red |
| a07 | `src/Ghcp/Features/AccountRouting/RebaseAccountRoutingUpdate.cs:35` — retain stored hostnames for removed targets | `Ghcp.CodecTests.DashboardAccountMutationTests.RebaseDropsRemovedTargetHostnames` | [red](0016b-dashboard-account-api-contract/mutations/a07.red.trx) | [green](0016b-dashboard-account-api-contract/mutations/a07.green.trx) | red |
| d01 | `src/Ghcp/Features/AccountRegistry/AccountRegistry.Persistence.cs:105` — skip `RepublishCommittedTable` after a failed in-journal publish | `Ghcp.CodecTests.DashboardAccountMutationTests.FailedPublishRepublishesPrevious` | [red](0016b-dashboard-account-api-contract/mutations/d01.red.trx) | [green](0016b-dashboard-account-api-contract/mutations/d01.green.trx) | red |
| g01 | `src/Ghcp/Features/DashboardAccessGuard/DashboardAccessGuardFilter.cs:89` — skip the JSON-body Content-Type requirement | `Ghcp.HostTests.DashboardAccountApiTests.JsonBodyRouteRequiresJsonContentType` | [red](0016b-dashboard-account-api-contract/mutations/g01.red.trx) | [green](0016b-dashboard-account-api-contract/mutations/g01.green.trx) | red |
| c01 | `src/Ghcp/Features/GitHubTokenStore/GitHubTokenStore.cs:181` — ignore create-only and overwrite an existing account | `Ghcp.CodecTests.GitHubTokenStoreMutationTests.CreateOnlyExistingAccountFailsLeavingFileUnchanged` | [red](0016b-dashboard-account-api-contract/mutations/c01.red.trx) | [green](0016b-dashboard-account-api-contract/mutations/c01.green.trx) | red |
| c02 | `src/Ghcp/Features/GitHubTokenStore/GitHubTokenStore.cs:277` — choose the last remaining name instead of the first sorted | `Ghcp.CodecTests.GitHubTokenStoreMutationTests.RemoveActiveSelectsFirstSortedRemaining` | [red](0016b-dashboard-account-api-contract/mutations/c02.red.trx) | [green](0016b-dashboard-account-api-contract/mutations/c02.green.trx) | red |
| c03 | `src/Ghcp/Features/GitHubTokenStore/GitHubTokenStore.cs:166` — accept an empty or whitespace token in create-only | `Ghcp.CodecTests.GitHubTokenStoreMutationTests.EmptyTokenRefusedLeavingFileUnchanged` | [red](0016b-dashboard-account-api-contract/mutations/c03.red.trx) | [green](0016b-dashboard-account-api-contract/mutations/c03.green.trx) | red |
| s01 | `src/Ghcp/Features/DashboardAccounts/AccountAuthenticationOrchestrator.cs:343` — allow 33 pending sessions (off-by-one cap) | `Ghcp.CodecTests.DashboardAccountSessionTests.ThirtyTwoPendingAllowedAndThirtyThirdIs429` | [red](0016b-dashboard-account-api-contract/mutations/s01.red.trx) | [green](0016b-dashboard-account-api-contract/mutations/s01.green.trx) | red |
| s02 | `src/Ghcp/Features/DashboardAccounts/AccountAuthenticationOrchestrator.cs:311` — skip reservation release in completion `finally` | `Ghcp.CodecTests.DashboardAccountSessionTests.FailedCompletionReleasesReservations` | [red](0016b-dashboard-account-api-contract/mutations/s02.red.trx) | [green](0016b-dashboard-account-api-contract/mutations/s02.green.trx) | red |

## Base-red proofs

On base `888983b1` (the 0016a merge commit), every new class filter ran with `--no-build` and exited
8 with a zero-test TRX (`Counters/@total = 0`) under `artifacts/0016b/base/`:
`base-DashboardAccountMutationTests.trx`, `base-GitHubTokenStoreMutationTests.trx`,
`base-DashboardAccountSessionTests.trx`, `base-DashboardAccountThresholdsTests.trx`,
`base-DashboardAccountMutationPlanTests.trx`, `base-DashboardAccountProvenanceTests.trx`,
`base-DashboardAccountApiTests.trx` and `base-DashboardAccountStartTests.trx` (8 files).
`dotnet fsi build.fsx smoke --json artifacts/0016b/base/smoke.json` on that base exits 0 with
`ok: true`, 61 checks and none of the two `Goal 0016b ...` check names.

## Head verification

| Class | Project | Passed | Threshold |
|---|---|---|---|
| `DashboardAccountMutationTests` | `Ghcp.CodecTests` | 32 | 32 |
| `DashboardAccountReviewTests` | `Ghcp.CodecTests` | 5 | 5 |
| `GitHubTokenStoreMutationTests` | `Ghcp.CodecTests` | 8 | 8 |
| `DashboardAccountSessionTests` | `Ghcp.CodecTests` | 10 | 10 |
| `DashboardAccountThresholdsTests` | `Ghcp.CodecTests` | 1 | 1 |
| `DashboardAccountMutationPlanTests` | `Ghcp.CodecTests` | 1 | 1 |
| `DashboardAccountProvenanceTests` | `Ghcp.CodecTests` | 1 | 1 |
| `DashboardAccountApiTests` | `Ghcp.HostTests` | 18 | 18 |
| `DashboardAccountStartTests` | `Ghcp.HostTests` | 9 | 9 |

Targeted head runs: Codec 32 + 5 + 8 + 10 + 1 + 1 + 1 = 58, Host 18 + 9 = 27 (85 total).
`dotnet fsi build.fsx smoke --json artifacts/0016b/smoke.json` exits 0 with `ok: true`, 63 checks,
both `Goal 0016b account API mutations` and `Goal 0016b dashboard device-auth session` pass.
`probes/count-thresholds.oracle.json`, `probes/mutation-plan.json`,
`probes/generators.check.json`, `probes/fixtures.manifest.json` and the probe manifests regenerate
byte-identically; `evidence-guard` reports no findings.
