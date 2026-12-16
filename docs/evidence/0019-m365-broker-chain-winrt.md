# 0019 - M365 broker chain and WinRT backend evidence

Contract: [0019](../../goals/0019-m365-broker-chain-winrt.md). Worktree base:
`312312d1883a7b6f4d90371ce469baa4bbbeba13` (includes the accepted-for-authoring 0003 stack);
`origin/main` at the start was `bca78e3c225df5210038aa44e7b390db3abcac19`. Date: 2026-12-16.

## Implementation choices

- The accepted design is unchanged: CLI only, one ordered chain, no M365 route, config binding,
  backend A, or installer. The credential accepts options as a snapshot and resets the pin only
  for an effective selector change or a successful sign-in. Waiters share a flight without
  sharing caller cancellation; a last-waiter cancellation signals the flight.
- WAM results are value outcomes with static diagnostics and numeric codes, not OS exception
  messages. An absent or out-of-range expiry becomes `DateTimeOffset.MinValue` (not reusable).
  The CLI writes structured JSON without serializing the token object. It has no token-printing
  option; account identity is intentionally visible in `accounts` output only.
- B keeps the Windows SDK 10.0.26100 interop ABI and the B2 parameters. Its test replacement
  is below account selection/mapping, request construction, and operation ownership. The shared
  account cache supports retaining COM references or transferring a count-only handle, without
  implementing backend A.
- The product publish directory now excludes mock and load binaries and SDK sidecars. Auxiliaries
  go under `artifacts/publish-tools/<rid>/`; the guard runs on the staged output before anything
  is excluded. Existing local artifacts in the old layout are not a publish baseline for CI.
- The design updates describe exactly where account identifiers are displayed, the subcommand
  flags, expiry/cancellation behavior, and staged publish layout. The snapshot here does not
  archive a contract or mark it merged before final-head CI exists.

## Before the changes

Windows baseline `NuGetAudit=false dotnet fsi build.fsx gate`: exit **0**, 16 gates, 87 guard
cases, CodecTests JIT/AOT 63/63, HostTests 60, smoke 13. There was no broker product entry
point or WinRT product interop in the tree. Added `M365CommandTests.InvalidBackendsExitWithOptionError`
before the implementation: exit **1**, 6/7 tests failed because the parser returned 1 rather
than 2 for each supplied invalid list; the existing unknown-option comparison passed.
For behavior with no prior entry point, the replacement proof is the isolated product mutation
in the table below. All mutations were reverted; the proof tests were not modified to make a
mutation fail. Windows WinMetadata probes agreed with B2 before implementation; the product
constants are compared against WinMetadata again in CodecTests.

## Verification runs

Commands below ran from this worktree on Windows or from its source snapshot in the Linux
container; `NuGetAudit=false` is process-local. The Linux SDK image derives from
`mcr.microsoft.com/dotnet/sdk:11.0` with clang/zlib development files and the .NET 10 SDK
(`10.0.405`); container uid/gid are both 1654. The first Linux restore attempt exited **1**
with NU1301 (V3 TLS handshake, missing container .NET 10 targeting packs). The subsequent
run supplied the targeting packs and the host's untracked V2 NuGet configuration.

| RID / command | Exit | Observed |
|---|---:|---|
| win-x64 `dotnet fsi build.fsx gate --group guards` | 0 | 11 gates, 99 self-test cases, zero findings |
| win-x64 `dotnet fsi build.fsx gate` | 0 | 17 passed, 0 failed or skipped; CodecTests JIT/AOT 102/102, HostTests 133; smoke 16; winrt Ready |
| win-x64 `dotnet fsi build.fsx gate --json` | 0 | `ok: true`, 17 PASS, `partial: []`; full result in local `artifacts/0019-gate.json` |
| win-x64 final `dotnet fsi build.fsx publish`; `dependency-guard --binaries` | 0 each | 0 IL warnings; product directory held only ghcp.exe (13,790,720 bytes) and ghcp.pdb |
| win-x64 first `dotnet fsi build.fsx publish` | 0 | ghcp 14,762,496 bytes before the output/diagnostic footprint changes; 0 IL warnings; only exe and pdb |
| win-x64 first `dotnet fsi build.fsx smoke --no-publish` | 0 | 16 smoke checks; winrt Ready, msal Unavailable with the unbuilt cause |
| linux-x64 `dotnet fsi build.fsx test`; `test --aot` | 0 | Snapshot: CodecTests JIT/AOT 100/100, HostTests 133, 0 failed |
| linux-x64 `dotnet fsi build.fsx publish`; `dependency-guard --binaries`; `smoke --no-publish` | 0 | Snapshot: 0 IL warnings; only ghcp; 17 smoke checks |
| linux-x64 final `dotnet fsi build.fsx test` | 0 | CodecTests 102 discovered, 69 passed, 33 Windows-only skips, 0 failed; HostTests 133, 0 failed |
| linux-x64 final `dotnet fsi build.fsx test --aot` | 0 | CodecTests JIT/AOT 102/102, 0 failed |
| linux-x64 final `dotnet fsi build.fsx publish`; `dependency-guard --binaries`; `smoke --no-publish` | 0 each | 0 IL warnings; directory held only ghcp (14,036,432 bytes); 17 smoke checks |
| osx-arm64 CI | not run | Unix registration and code paths are tested on Linux; macOS test, AOT, publish, binary guard, smoke and bytes need CI |
| win-arm64 `dotnet build src/Ghcp/Ghcp.csproj -c Release -r win-arm64 --no-restore -warnaserror` | 0 | 0 warnings and 0 errors |
| win-arm64 `dotnet publish src/Ghcp/Ghcp.csproj -c Release -r win-arm64 --self-contained -warnaserror --no-restore` | 1 | Native link prerequisites missing: `Microsoft.VisualStudio.Component.VC.Tools.ARM64`. No AOT artifact or hardware smoke claimed |
| Final-head PR CI and `mut/0019` workflow dispatch | not run | This stage leaves edits uncommitted and does not push. Local mutation runs below are not a GitHub Actions run. |

Published Linux snapshot status: exit 0, ordered `[winrt, msal]`, both `Unavailable` with
`M365 requires the Windows token broker`. Unix `m365 token` exited 1, class `Unavailable`.
Both tested platforms' smoke runs rejected `winrt,winrt` with exit 2 and rejected
`start --msc-auth-exe x` with exit 1, the normal unknown-option exit. Windows smoke did
not enumerate accounts or acquire a token.

| Bytes | Before | After | Delta |
|---|---:|---:|---:|
| win-x64, stacked baseline | 13,490,688 | 13,790,720 | +300,032 |
| linux-x64, current `origin/main` | 13,471,968 | 14,036,432 | +564,464 (includes 0003, which is not merged on that main SHA) |
| linux-x64, stacked baseline | 13,850,816 | 14,036,432 | +185,616 (under 200,000 bytes) |
| osx-arm64 | pending CI | pending CI | pending CI |

## Contract proofs and red runs

Windows proof commands: `dotnet run --project tests/Ghcp.HostTests -c Release --no-restore --
--treenode-filter '/*/*/<class>/<method>*'` (H), the same command in
`tests/Ghcp.CodecTests` (C), or `dotnet fsi build.fsx self-test` (S). Line wrapping above
is for display; the arguments form one command. Greens run with the production source as in
the final gate. The 52 Windows mutation invocations exited **1** on a test assertion or
timeout, not a compile error. The Unix registration mutation used the compiled TUnit runner
directly and exited **2** on its one failing assertion. Its initial `dotnet run` wrapper
printed the same test failure but remained open and was stopped (container exit **137**).

| Contract row | Executable proof | Product mutation and observed red result |
|---|---|---|
| Order, one pass | H `M365BrokerChainTests.ConfiguredOrderNotRegistrationOrderAndHealthyFirstDoesNotInstall`, `ReverseOrderFallsThroughOnceWhenMsalCannotRun`, `AggregateReportsEachEntryAndUsesPrecedence` | Iterate registration order: 1/2 failed in `ConfiguredOrder...`. Repeat the backend list within the pass: 4/5 failed in `AggregateReports...` |
| Fall-through | H `StopSetDoesNotFallThrough` | Remove stop-set: 3/6 failed (each stopping class) |
| Installable | H `InstallableIsSkippedAndInstallationIsOneBackgroundFlight` (16 passes synchronized in the fake availability call) | Await install inline: 1/1 timed out; remove in-flight claim: 1/1 failed |
| Sign-in | H `OnceInteractiveIsCalledItsResultIsFinal`, `InteractiveArgumentsUseSelectedAccountOrOnlyAnAtHint`; C `InteractivePassesWindowAndAccountOrLoginHint` | Allow interactive fall-through: 3/4 failed |
| Health window | H `HealthSkipEndsAtSixtySecondsWithoutStickiness` | Bypass the skip window or start at the last serving backend: 2/2 failed for each |
| Aggregate | H `AggregateReportsEachEntryAndUsesPrecedence`, `OnlyInstallableBackendIsUnavailable` | Use last entry: 1/5 failed |
| Options | H `OptionsRejectOrdinallyInvalidOrRepeatedNames`, `InvalidBackendsExitWithOptionError`; platform smoke | Remove duplicate rejection, case-fold, or trim: 1/6 failed for each mutation |
| Selection | H `SelectorPrecedenceAndMatchKind`, `NoUniqueAccountDoesNotChooseAnArbitraryAccount` | Swap the first two selectors or remove tenant preference: 1/7 failed for each |
| Pin | H `FallbackMustUsePinnedIdentityEvenWithDivergingLists`, `OnlyAnEffectiveSelectorChangeOrSuccessfulSignInClearsPinAndCache` | Reselect on fallback: 2/2 failed. Retain the pin on options change: 1/1 failed |
| Token cache | H `CacheSkewAndThirtyTwoWaitersShareAFlight`, `OnlyAnEffectiveSelectorChangeOrSuccessfulSignInClearsPinAndCache`, `CancellingOneWaiterDoesNotCancelTheSharedOperation` | Remove skew, flight sharing, or sign-in invalidation: 1/1 failed in each targeted test |
| Interactive args | H `InteractiveArgumentsUseSelectedAccountOrOnlyAnAtHint`; C `InteractivePassesWindowAndAccountOrLoginHint` | Send a hint without `@`: 1/3 failed in H. Invert the HWND fallback or select the wrong desktop request overload: 2/2 failed for each in C |
| Deadlines / CL-6 | H `DeadlineCancelsExactlyOnceAndReleasesFlight`, `PassCapStopsFivePotentialTwentyNineSecondCallsAtNinety`; C `FourProviderDeadlinesDisableUntilRestartAndLateInvokeDoesCleanup` | Remove call deadline: 2/2 timed out. Remove pass cap: 1/1 timed out |
| Abandon | C `FourProviderDeadlinesDisableUntilRestartAndLateInvokeDoesCleanup` | Remove the count or close on the timeout path: 1/1 failed for each |
| Release gate / CL-2(B) | C `NativeCompletionMapsStatusAndReleasesAllOwnedResources` (synchronous Invoke); `InvokeDuringCancelCannotReleaseTheActiveCancelBorrow`, `CompletionBetweenCountReadAndCasMakesCancelAMiss`, all `BrokerAccountCacheTests` | Cancel without borrowing and borrow without CAS: 1/1 each. Skip the eviction recheck: 1/2. Remove by key alone, drop both concurrent cache references, or release a count-only borrow twice: 1/1 each |
| CL-10 | C `SynchronousStartFailuresReleaseInputsWithoutAbandoning` | Skip start-failure input release: 5/5 failed, including both desktop methods |
| B failure mapping | C `NativeCompletionMapsStatusAndReleasesAllOwnedResources`, `AvailabilityOnlyActivatesAndQueriesInterop`, `NullProviderIsUnavailableAtAcquireNotActivation` | Accept empty success: 1/10 failed in the status table at mutation time |
| B accounts and expiry | C `DuplicateWinRtAccountsKeepFirstHandleAndMissingIdentityIsCounted`, `ExpiryUsesSecondsFrom1601AndRejectsInvalidValues` | Remove identity collapse: 1/1; change expiry epoch to 1970: 1/5 |
| B ABI | C `ConstantsAgreeWithWinMetadataAndPinnedSdkInterop` | Change `put_Completed` ordinal or token-operation IID byte: 1/1 each. Metadata excludes `IWebAuthenticationCoreManagerInterop`; its constants use the Windows SDK header |
| B ownership | C `NativeCompletionMapsStatusAndReleasesAllOwnedResources`, `NativeHandlerSupportsAgileQueryInvokeAndDropsItsLastReference`, release gate tests | Skip HSTRING deletion: 10/10 failed in the status table at mutation time |
| Platform | C `RegistersNamedBackendsAndUnsupportedValuesOnEveryPlatform`; S interop, broker-name and broker-seam fixtures | Replace Windows B with unsupported: 1/1 failed. Register Windows B on Unix: Linux TUnit failed 1/1, exit 2. Disable interop or name check: directed self-test fixture failed (0 findings) |
| Dependency guard | S csproj, central props, targets, lockfile, and generated publish-name fixtures; explicit binary guard | Exact ID in lockfile scanner: `fail-lock` failed. Exact ID in XML scanner: `fail-central` and `fail-targets` failed. Ordinal file prefix: `MSALRUNTIME_ARM64.DLL` failed |
| Class hints | H `FailureHintsAreBoundedAndCarryExitClassInBothConsoleFormats` | Remove class 2 hint: 1/2 failed. Relax the bound to 900: 2/2 failed |
| CLI and secrets | H `StatusShowsConfiguredOrderWithoutTokenListOrInstallCalls`, `AccountsUsesFirstReadyBackendAndDeduplicatesIncludingEmptySuccess`, `TokenAndLoginPrintMetadataOnly`, `FullScenarioDoesNotEmitTokensOrAccountNamesToLogs`, parser cases | Start an install in status: 1/1 failed. Print token: 4/4 failed. Emit username at Trace: 1/1 failed with Trace-through-Critical capture |

## Fake CLI transcript and limits

`FullScenarioDoesNotEmitTokensOrAccountNamesToLogs` uses the real command, real
credential and fake broker. The asserted sequence is reproduced here in normalized form
(account-list output intentionally uses synthetic account data):

```text
accounts  -> 0  [{homeAccountId: first.tenant, username: first@example.test, environment: example.test}]
token     -> 0  {backend: winrt, tokenLength: 20, expiresAt: 2026-12-16T01:00:00+00:00}
token     -> 0  {backend: winrt, tokenLength: 20, expiresAt: 2026-12-16T01:55:01+00:00}
token     -> 1  {class: Timeout, exitClass: 3, entries: [{backend: winrt, class: Timeout}]}
login     -> 0  {backend: winrt, tokenLength: 20, expiresAt: 2026-12-16T02:50:32+00:00}
```

No test or smoke check called a real provider lookup, account enumeration, token request, or
Microsoft login endpoint. A real Windows desktop login is still an optional owner-run check
of the account picker and the WAM plugin property. Backend A and the M365 target are not in
this increment.
