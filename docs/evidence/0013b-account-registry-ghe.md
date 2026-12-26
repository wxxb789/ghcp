# Goal 0013b — implementation evidence

Account registry, `ConfigFileStore`, legacy single-account migration and GHE Cloud, pinned to
ghc-proxy `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` (short `ee0b3d5`). Every manifest records the
pinned commit and clean checkout.

## Mutation proofs

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| t01 | `src/Ghcp/Features/AccountRegistry/AccountManagementTransaction.cs:1` — placeholder | `Ghcp.CodecTests.AccountManagementTransactionTests.RollbackRestoresExactTextAndRemovesJournal` | not run | not run | not run |
| t02 | `src/Ghcp/Features/AccountRegistry/AccountManagementTransaction.cs:1` — placeholder | `Ghcp.CodecTests.AccountManagementTransactionTests.BeginRefusesExistingJournalUntouched` | not run | not run | not run |
| t03 | `src/Ghcp/Features/AccountRegistry/AccountManagementTransaction.cs:1` — placeholder | `Ghcp.CodecTests.AccountManagementTransactionTests.CommitRefusesForeignJournal` | not run | not run | not run |
| t04 | `src/Ghcp/Features/AccountRegistry/AccountManagementTransaction.cs:1` — placeholder | `Ghcp.CodecTests.AccountManagementTransactionTests.RecoverRefusesLiveOwnerUntouched` | not run | not run | not run |
| t05 | `src/Ghcp/Features/AccountRegistry/AccountRegistry.cs:1` — placeholder | `Ghcp.CodecTests.AccountManagementMutationTests.FailedMutationRestoresInMemorySnapshot` | not run | not run | not run |
| m01 | `src/Ghcp/Features/AccountRegistry/LegacyAccountMigration.cs:1` — placeholder | `Ghcp.CodecTests.LegacyAccountMigrationTests.PrepareRejectsZeroAndMultipleAccounts` | not run | not run | not run |
| m02 | `src/Ghcp/Features/AccountRegistry/LegacyAccountMigration.cs:1` — placeholder | `Ghcp.CodecTests.LegacyAccountMigrationTests.PrepareDefaultAccountRouting` | not run | not run | not run |
| m03 | `src/Ghcp/Features/AccountRegistry/LegacyAccountMigration.cs:1` — placeholder | `Ghcp.CodecTests.LegacyAccountMigrationTests.PrepareRejectsIncompatibleAccountName` | not run | not run | not run |
| m04 | `src/Ghcp/Features/StartCommand/StartCommand.Legacy.cs:1` — placeholder | `Ghcp.HostTests.AccountMigrationStartTests.GithubTokenFlagSkipsMigrationWithWarning` | not run | not run | not run |
| m05 | `src/Ghcp/Features/AccountRegistry/AccountRegistry.cs:1` — placeholder | `Ghcp.CodecTests.LegacyAccountMigrationTests.BootstrapFailureRollsBackConfigAndLeavesLegacyTable` | not run | not run | not run |
| g01 | `src/Ghcp/Features/GitHubEnterpriseDomain/GheDomainNormalizer.cs:1` — placeholder | `Ghcp.CodecTests.GheDomainTests.NormalizeMatchesGheOracle(ghe-com)` | not run | not run | not run |
| g02 | `src/Ghcp/Features/GitHubEnterpriseDomain/GitHubEnterpriseUrls.cs:1` — placeholder | `Ghcp.CodecTests.GheDomainTests.BuildReturnsCompanyDomain` | not run | not run | not run |
| g03 | `src/Ghcp/Features/GitHubEnterpriseDomain/GheDomainApplication.cs:1` — placeholder | `Ghcp.CodecTests.GheDomainTests.ApplyPromotesIndividualToEnterprise` | not run | not run | not run |
| g04 | `src/Ghcp/Features/StartCommand/StartCommand.cs:1` — placeholder | `Ghcp.HostTests.GheCommandTests.RoutingPlusGheFlagIsRejected` | not run | not run | not run |
| g05 | `src/Ghcp/Features/GitHubEnterpriseDomain/GheDomainNormalizer.cs:1` — placeholder | `Ghcp.CodecTests.GheDomainTests.NormalizeMatchesGheOracle(bucher-delta)` | not run | not run | not run |
| c01 | `src/Ghcp/Features/GhcpConfiguration/ConfigFileStore.cs:1` — placeholder | `Ghcp.CodecTests.ConfigFileStoreTests.WritesTwoSpaceLfNoTrailingNewline` | not run | not run | not run |
| c02 | `src/Ghcp/Features/GhcpConfiguration/ConfigFileStore.cs:1` — placeholder | `Ghcp.CodecTests.ConfigFileStoreTests.NewKeyIsAppendedAfterExistingKeys` | not run | not run | not run |
| c03 | `src/Ghcp/Features/GhcpConfiguration/ConfigFileStore.cs:1` — placeholder | `Ghcp.CodecTests.ConfigFileStoreTests.AbsentUpdateRemovesKey` | not run | not run | not run |
| c04 | `src/Ghcp/Features/GhcpConfiguration/ConfigFileStore.cs:1` — placeholder | `Ghcp.CodecTests.ConfigFileStoreTests.MalformedJsonWithFailOnReadErrorThrows` | not run | not run | not run |
| c05 | `src/Ghcp/Features/GhcpConfiguration/ConfigFileStore.cs:1` — placeholder | `Ghcp.CodecTests.ConfigFileStoreTests.UnknownLexemesAndEscapesArePreserved` | not run | not run | not run |
| c06 | `src/Ghcp/Features/GhcpConfiguration/ConfigFileStore.cs:1` — placeholder | `Ghcp.CodecTests.ConfigFileStoreTests.ConcurrentUpdatesAreSerializedThroughTheGate` | not run | not run | not run |
