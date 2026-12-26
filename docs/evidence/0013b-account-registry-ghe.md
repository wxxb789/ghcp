# Goal 0013b — implementation evidence

Account registry, `ConfigFileStore`, legacy single-account migration and GHE Cloud, pinned to
ghc-proxy `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` (short `ee0b3d5`). Every manifest records the
pinned commit and clean checkout.

## Mutation proofs

Each recorded pair is one changed physical line on implementation commit
`f67bc5d6e43ea5bf011b4a21f6794ee5339eb5f8`, restored byte-for-byte before the green run. Every row cites a
class-scoped TUnit TRX; red fails the cited test, green passes the same class cleanly, and all 21
planned mutations are `caught`.

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| t01 | `src/Ghcp/Features/AccountRegistry/AccountManagementTransaction.cs:141` — skip restoring the credentials snapshot in recovery/rollback | `Ghcp.CodecTests.AccountManagementTransactionTests.RollbackRestoresExactTextAndRemovesJournal` | [red](0013b-account-registry-ghe/mutations/t01.red.trx) | [green](0013b-account-registry-ghe/mutations/t01.green.trx) | red |
| t02 | `src/Ghcp/Features/AccountRegistry/AccountManagementTransaction.cs:59` — overwrite an existing journal instead of create-if-absent in begin | `Ghcp.CodecTests.AccountManagementTransactionTests.BeginRefusesExistingJournalUntouched` | [red](0013b-account-registry-ghe/mutations/t02.red.trx) | [green](0013b-account-registry-ghe/mutations/t02.green.trx) | red |
| t03 | `src/Ghcp/Features/AccountRegistry/AccountManagementTransaction.cs:88` — skip the ownership check in commit | `Ghcp.CodecTests.AccountManagementTransactionTests.CommitRefusesForeignJournal` | [red](0013b-account-registry-ghe/mutations/t03.red.trx) | [green](0013b-account-registry-ghe/mutations/t03.green.trx) | red |
| t04 | `src/Ghcp/Features/AccountRegistry/AccountManagementTransaction.cs:135` — skip IProcessLiveness in recover (allow live-owner recovery) | `Ghcp.CodecTests.AccountManagementTransactionTests.RecoverRefusesLiveOwnerUntouched` | [red](0013b-account-registry-ghe/mutations/t04.red.trx) | [green](0013b-account-registry-ghe/mutations/t04.green.trx) | red |
| t05 | `src/Ghcp/Features/AccountRegistry/AccountRegistry.cs:136` — swallow a rollback failure instead of throwing the recovery message | `Ghcp.CodecTests.AccountManagementMutationTests.FailedMutationRestoresInMemorySnapshot` | [red](0013b-account-registry-ghe/mutations/t05.red.trx) | [green](0013b-account-registry-ghe/mutations/t05.green.trx) | red |
| m01 | `src/Ghcp/Features/AccountRegistry/LegacyAccountMigration.cs:40` — accept a multi-account store in prepareLegacySingleAccountRoutingMigration | `Ghcp.CodecTests.LegacyAccountMigrationTests.PrepareRejectsZeroAndMultipleAccounts` | [red](0013b-account-registry-ghe/mutations/m01.red.trx) | [green](0013b-account-registry-ghe/mutations/m01.green.trx) | red |
| m02 | `src/Ghcp/Features/AccountRegistry/LegacyAccountMigration.cs:15` — set the migrated dedicated hostname to default.localhost | `Ghcp.CodecTests.LegacyAccountMigrationTests.PrepareDefaultAccountRouting` | [red](0013b-account-registry-ghe/mutations/m02.red.trx) | [green](0013b-account-registry-ghe/mutations/m02.green.trx) | red |
| m03 | `src/Ghcp/Features/AccountRegistry/LegacyAccountMigration.cs:52` — use the first sorted account instead of activeAccount as the migrated default | `Ghcp.CodecTests.LegacyAccountMigrationTests.PrepareRejectsIncompatibleAccountName` | [red](0013b-account-registry-ghe/mutations/m03.red.trx) | [green](0013b-account-registry-ghe/mutations/m03.green.trx) | red |
| m04 | `src/Ghcp/Features/StartCommand/StartCommand.Legacy.cs:51` — run migration when --github-token/GHCP_GITHUB_TOKEN/--ghe-domain is present | `Ghcp.HostTests.AccountMigrationStartTests.GithubTokenFlagSkipsMigrationWithWarning` | [red](0013b-account-registry-ghe/mutations/m04.red.trx) | [green](0013b-account-registry-ghe/mutations/m04.green.trx) | red |
| m05 | `src/Ghcp/Features/AccountRegistry/AccountRegistry.cs:114` — catch and continue after a bootstrap persistence failure instead of rolling back and failing startup | `Ghcp.CodecTests.LegacyAccountMigrationTests.BootstrapFailureRollsBackConfigAndLeavesLegacyTable` | [red](0013b-account-registry-ghe/mutations/m05.red.trx) | [green](0013b-account-registry-ghe/mutations/m05.green.trx) | red |
| g01 | `src/Ghcp/Features/GitHubEnterpriseDomain/GheDomainNormalizer.cs:34` — drop the bare ghe.com guard (accept bare ghe.com) | `Ghcp.CodecTests.GheDomainTests.NormalizeMatchesGheOracle(ghe-com)` | [red](0013b-account-registry-ghe/mutations/g01.red.trx) | [green](0013b-account-registry-ghe/mutations/g01.green.trx) | red |
| g02 | `src/Ghcp/Features/GitHubEnterpriseDomain/GitHubEnterpriseUrls.cs:23` — derive https://<domain> as the API base instead of https://api.<domain> | `Ghcp.CodecTests.GheDomainTests.BuildReturnsCompanyDomain` | [red](0013b-account-registry-ghe/mutations/g02.red.trx) | [green](0013b-account-registry-ghe/mutations/g02.green.trx) | red |
| g03 | `src/Ghcp/Features/GitHubEnterpriseDomain/GheDomainApplication.cs:22` — omit individual->enterprise promotion in applyGheDomain | `Ghcp.CodecTests.GheDomainTests.ApplyPromotesIndividualToEnterprise` | [red](0013b-account-registry-ghe/mutations/g03.red.trx) | [green](0013b-account-registry-ghe/mutations/g03.green.trx) | red |
| g04 | `src/Ghcp/Features/StartCommand/StartCommand.cs:288` — remove the --ghe-domain + accountRouting rejection | `Ghcp.HostTests.AccountMigrationStartTests.RoutingPlusGheFlagIsRejectedWithGhcProxyMessage` | [red](0013b-account-registry-ghe/mutations/g04.red.trx) | [green](0013b-account-registry-ghe/mutations/g04.green.trx) | red |
| g05 | `src/Ghcp/Features/GitHubEnterpriseDomain/GheDomainNormalizer.cs:77` — drop the ASCII fallback so a non-ASCII host is punycoded instead of rejected | `Ghcp.CodecTests.GheDomainTests.NormalizeMatchesGheOracle(bucher-delta)` | [red](0013b-account-registry-ghe/mutations/g05.red.trx) | [green](0013b-account-registry-ghe/mutations/g05.green.trx) | red |
| c01 | `src/Ghcp/Features/GhcpConfiguration/ConfigFileStore.cs:259` — append a trailing newline to the written config | `Ghcp.CodecTests.ConfigFileStoreTests.WritesTwoSpaceLfNoTrailingNewline` | [red](0013b-account-registry-ghe/mutations/c01.red.trx) | [green](0013b-account-registry-ghe/mutations/c01.green.trx) | red |
| c02 | `src/Ghcp/Features/GhcpConfiguration/ConfigFileStore.cs:234` — append new keys at the start or reorder existing keys | `Ghcp.CodecTests.ConfigFileStoreTests.NewKeyIsAppendedAfterExistingKeys` | [red](0013b-account-registry-ghe/mutations/c02.red.trx) | [green](0013b-account-registry-ghe/mutations/c02.green.trx) | red |
| c03 | `src/Ghcp/Features/GhcpConfiguration/ConfigFileStore.cs:222` — write null for an absent update instead of removing the key | `Ghcp.CodecTests.ConfigFileStoreTests.AbsentUpdateRemovesKey` | [red](0013b-account-registry-ghe/mutations/c03.red.trx) | [green](0013b-account-registry-ghe/mutations/c03.green.trx) | red |
| c04 | `src/Ghcp/Features/GhcpConfiguration/ConfigFileStore.cs:180` — ignore failOnReadError and start fresh on every read error | `Ghcp.CodecTests.ConfigFileStoreTests.MalformedJsonWithFailOnReadErrorThrows` | [red](0013b-account-registry-ghe/mutations/c04.red.trx) | [green](0013b-account-registry-ghe/mutations/c04.green.trx) | red |
| c05 | `src/Ghcp/Features/GhcpConfiguration/ConfigFileStore.cs:254` — re-serialize unknown top-level values through a normalizing writer | `Ghcp.CodecTests.ConfigFileStoreTests.UnknownLexemesAndEscapesArePreserved` | [red](0013b-account-registry-ghe/mutations/c05.red.trx) | [green](0013b-account-registry-ghe/mutations/c05.green.trx) | red |
| c06 | `src/Ghcp/Features/GhcpConfiguration/ConfigFileStore.cs:55` — remove the per-path in-process write gate so concurrent updates lose writes | `Ghcp.CodecTests.ConfigFileStoreTests.ConcurrentUpdatesAreSerializedThroughTheGate` | [red](0013b-account-registry-ghe/mutations/c06.red.trx) | [green](0013b-account-registry-ghe/mutations/c06.green.trx) | red |

## Base-red proofs

The evidence base is `66f342b1` (the merged 0013a commit, PR #38). Every base command below exits 8
with a zero-test TRX (`Counters/@total = 0`) under `artifacts/0013b/base/`:

- `base-config-store.trx`, `base-account-management-transaction.trx`,
  `base-account-management-mutation.trx`, `base-legacy-account-migration.trx`, `base-ghe-domain.trx`,
  `base-owner-only-create-if-absent.trx`, `base-process-liveness.trx`,
  `base-account-registry-thresholds.trx`, `base-account-registry-mutation-plan.trx`,
  `base-account-registry-provenance.trx` (Ghcp.CodecTests), and `base-migration.trx`,
  `base-ghe-command.trx` (Ghcp.HostTests).
- `artifacts/0013b/base/smoke.json` is the base `smoke --json` artifact (`ok: true`, 50 checks,
  neither `Goal 0013b …` check present); the head artifact carries both checks with `status: "pass"`.

## Head verification

Head filtered runs use class-scoped TUnit filters and read `Counters/@passed` from the TRX written
under `artifacts/0013b/head/`:

| Class | Project | Passed | Threshold |
|---|---|---|---|
| `ConfigFileStoreTests` | `Ghcp.CodecTests` | 22 | 22 |
| `AccountManagementTransactionTests` | `Ghcp.CodecTests` | 17 | 17 |
| `AccountManagementMutationTests` | `Ghcp.CodecTests` | 9 | 9 |
| `LegacyAccountMigrationTests` | `Ghcp.CodecTests` | 6 | 6 |
| `GheDomainTests` | `Ghcp.CodecTests` | 26 | 26 |
| `OwnerOnlyCreateIfAbsentTests` | `Ghcp.CodecTests` | 3 | 3 |
| `ProcessLivenessTests` | `Ghcp.CodecTests` | 3 | 3 |
| `AccountRegistryThresholdsTests` | `Ghcp.CodecTests` | 1 | 1 |
| `AccountRegistryMutationPlanTests` | `Ghcp.CodecTests` | 1 | 1 |
| `AccountRegistryProvenanceTests` | `Ghcp.CodecTests` | 1 | 1 |
| `AccountMigrationStartTests` | `Ghcp.HostTests` | 16 | 16 |
| `GheCommandTests` | `Ghcp.HostTests` | 23 | 23 |

Codec total 89, Host total 39 (128). The probes regenerate byte-identically
(`parse-count-thresholds.ts`, `parse-mutation-plan.ts`, `generate-ghe-oracle.ts`,
`check-generators.ts` with `GHCP_REPO_ROOT`/`NODE_PATH`); `evidence-guard --json` reports zero
findings; `smoke --json artifacts/0013b/smoke.json` reports `ok: true` with both Goal 0013b checks
`pass`.
