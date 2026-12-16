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
| win-x64 final `dotnet fsi build.fsx publish`; `dependency-guard --binaries` | 0 each | 0 IL warnings; product directory held only ghcp.exe and ghcp.pdb |
| win-x64 first `dotnet fsi build.fsx publish` | 0 | ghcp 14,762,496 bytes before the output/diagnostic footprint changes; 0 IL warnings; only exe and pdb |
| win-x64 first `dotnet fsi build.fsx smoke --no-publish` | 0 | 16 smoke checks; winrt Ready, msal Unavailable with the unbuilt cause |
| linux-x64 `dotnet fsi build.fsx test`; `test --aot` | 0 | Snapshot: CodecTests JIT/AOT 100/100, HostTests 133, 0 failed |
| linux-x64 `dotnet fsi build.fsx publish`; `dependency-guard --binaries`; `smoke --no-publish` | 0 | Snapshot: 0 IL warnings; only ghcp; 17 smoke checks |
| linux-x64 final `dotnet fsi build.fsx test` | 0 | CodecTests 102 discovered, 69 passed, 33 Windows-only skips, 0 failed; HostTests 133, 0 failed |
| linux-x64 final `dotnet fsi build.fsx test --aot` | 0 | CodecTests JIT/AOT 102/102, 0 failed |
| linux-x64 final `dotnet fsi build.fsx publish`; `dependency-guard --binaries`; `smoke --no-publish` | 0 each | 0 IL warnings; directory held only ghcp; 17 smoke checks |
| CI dispatch [49827781254](https://github.com/wxxb789/ghcp/actions/runs/49827781254), `c75de93` | success | All six jobs passed, including osx-arm64 and both tier-2 jobs. Windows smoke reported `winrt: Ready` and `msal: Unavailable` (backend not built). This is the reviewed head, not post-fix PR CI. |
| win-arm64 `dotnet build src/Ghcp/Ghcp.csproj -c Release -r win-arm64 --no-restore -warnaserror` | 0 | 0 warnings and 0 errors |
| win-arm64 `dotnet publish src/Ghcp/Ghcp.csproj -c Release -r win-arm64 --self-contained -warnaserror --no-restore` | 1 | Native link prerequisites missing: `Microsoft.VisualStudio.Component.VC.Tools.ARM64`. No AOT artifact or hardware smoke claimed |
| PR #8 CI [49881521532](https://github.com/wxxb789/ghcp/actions/runs/49881521532), `675d4a8` | failure | Guards, win-x64, linux-x64, linux-arm64 and win-arm64 passed; the osx-arm64 job was cancelled. CI for the final head with the round-two fixes: **pending**. |
| win-x64 apply `NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx gate` | 0 | 17 passed, 0 failed, 0 skipped; 100 guard cases; CodecTests JIT/AOT 103/103, HostTests 146, 0 test failures; 16 smoke checks; winrt Ready |
| linux-x64 apply `dotnet fsi build.fsx test`; `test --aot` | 0 each | Non-root SDK container (uid/gid 1654); CodecTests JIT/AOT 103/103, HostTests 146, 0 test failures |
| linux-x64 apply `dotnet fsi build.fsx publish`; `dependency-guard --binaries`; `smoke --no-publish` | 0 each | 0 IL warnings, product directory held only ghcp, 17 smoke checks |

Published Linux snapshot status: exit 0, ordered `[winrt, msal]`, both `Unavailable` with
`M365 requires the Windows token broker`. Unix `m365 token` exited 1, class `Unavailable`.
Both tested platforms' smoke runs rejected `winrt,winrt` with exit 2 and rejected
`start --msc-auth-exe x` with exit 1, the normal unknown-option exit. Windows smoke did
not enumerate accounts or acquire a token.

Uncompressed executable bytes from Actions artifacts: main `bca78e3`
([49782113486](https://github.com/wxxb789/ghcp/actions/runs/49782113486)), stacked
0003 baseline `508b56f` ([49809310149](https://github.com/wxxb789/ghcp/actions/runs/49809310149)),
and the reviewed 0019 head `c75de93` above. Main `51d7b53` (run
[49826864026](https://github.com/wxxb789/ghcp/actions/runs/49826864026)) has identical
executable sizes to `bca78e3`. The stacked deltas isolate 0019 and the Unix
values are below 200,000 B; the direct main comparison includes 0003 and exceeds the Unix
threshold. Do not treat these as post-fix or post-rebase sizes.

| RID | Main | Stack | Reviewed head | Reviewed delta vs main | Reviewed delta vs stack | Post-fix local | Apply local |
|---|---:|---:|---:|---:|---:|---:|---:|
| win-x64 | 13,060,096 | 13,490,688 | 13,790,720 | +730,624 | +300,032 | 13,793,280 | 13,793,280 |
| linux-x64 | 13,471,968 | 13,850,816 | 14,036,432 | +564,464 | +185,616 | 14,036,496 | 14,036,496 |
| osx-arm64 | 12,308,056 | 12,691,544 | 12,857,368 | +549,312 | +165,824 | Pending final-head CI | Pending final-head CI |

### Apply-stage proofs

The operator's PD-1 precedence matched the existing silent chain, so its product logic did
not change. The fallback uses the same selector rules to pin an identity after a list failure
before a pin exists. The recovered first backend must use that pin whether it has the account
or not. The new C# dependency fixture exercises the source scan independently of XML and locks.

Logs are under `Q:/repos/ghcp-wt/g0019-mutation-logs/`. The table names the failing test or
self-test case as printed in each red log; the two chain runs cover all four argument pairs
in `{Backend, Timeout} x {False, True}`.

| Red / restored green log | Single mutation | Observed result |
|---|---|---|
| `apply-dependency-csharp.txt` / `apply-dependency-csharp.green.txt` | Remove `.cs` from the guard's source enumeration | Exit 1: `dependency-guard.fail-csharp`; restore exit 0, 100 cases passed |
| `apply-list-stop.txt` / `apply-list-stop.green.txt` | Return `NoUniqueAccount` for the first listing failure, stopping the pass | Exit 2: `ListingFailureBeforePinUsesFallbackSelectionAndRecoveredBackendHonorsPin` failed in all four cases; restore exit 0, 4 passed |
| `apply-list-pin.txt` / `apply-list-pin.green.txt` | Omit saving the selected identity | Exit 2: `ListingFailureBeforePinUsesFallbackSelectionAndRecoveredBackendHonorsPin` failed in all four cases; restore exit 0, 4 passed |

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
| B ABI | C `ConstantsAgreeWithWinMetadata`, `InteractiveAbiAgreesWithSdkHeader`, `InteractivePassesWindowAndAccountOrLoginHint` | Round-one SDK, vtable and mutation evidence below. |
| B ownership | C `NativeCompletionMapsStatusAndReleasesAllOwnedResources`, `NativeHandlerSupportsAgileQueryInvokeAndDropsItsLastReference`, release gate tests | Skip HSTRING deletion: 10/10 failed in the status table at mutation time |
| Platform | C `RegistersNamedBackendsAndUnsupportedValuesOnEveryPlatform`; S interop, broker-name and broker-seam fixtures | Replace Windows B with unsupported: 1/1 failed. Register Windows B on Unix: Linux TUnit failed 1/1, exit 2. Disable interop or name check: directed self-test fixture failed (0 findings) |
| Dependency guard | S csproj, central props, targets, lockfile, and generated publish-name fixtures; explicit binary guard | Exact ID in lockfile scanner: `fail-lock` failed. Exact ID in XML scanner: `fail-central` and `fail-targets` failed. Ordinal file prefix: `MSALRUNTIME_ARM64.DLL` failed |
| Class hints | H `FailureHintsAreBoundedAndCarryExitClassInBothConsoleFormats` | Remove class 2 hint: 1/2 failed. Relax the bound to 900: 2/2 failed |
| CLI and secrets | H `StatusShowsConfiguredOrderWithoutTokenListOrInstallCalls`, `AccountsUsesFirstReadyBackendAndDeduplicatesIncludingEmptySuccess`, `TokenAndLoginPrintMetadataOnly`, `FullScenarioDoesNotEmitTokensOrAccountNamesToLogs`, parser cases | Start an install in status: 1/1 failed. Print token: 4/4 failed. Emit username at Trace: 1/1 failed with Trace-through-Critical capture |

## Review round one: ABI audit

Source paths below are relative to Windows SDK `Include/10.0.26100.0`. The vtable
ordinals are zero-based. Runtime metadata validation still derives the other WinRT
IIDs and ordinals rather than reading product values to construct expectations.

| Product members | Verified value(s) | SDK source |
|---|---|---|
| `Interop`, `RequestForWindow`, `RequestWithAccountForWindow` | IID `f4b8e804-811e-4436-b69c-44cb67b72084`; 6, 7 | `um/WebAuthenticationCoreManagerInterop.idl:25`; `um/WebAuthenticationCoreManagerInterop.h:89-90,111-164` |
| `Statics`, `Statics4`, `RequestFactory` | IIDs match | `winrt/windows.security.authentication.web.core.h:1905,2067,2495` |
| `ProviderCompleted`, `AccountsCompleted`, `TokenCompleted`, `TokenOperation` | pinterface IIDs match | `winrt/windows.security.authentication.web.core.h:900,606,742,715` |
| `WebAccount2`, `AccountProperties` | IID matches; 7 | `winrt/windows.security.credentials.h:2294,6155` |
| `FindProvider`, `SilentWithAccount`, `FindAccounts`, `CreateRequest`, `RequestProperties` | 12, 7, 7, 6, 10 | `winrt/windows.security.authentication.web.core.h:5335,5317,5578,6298,6074` |
| `Accounts`, `AccountsStatus`, `AccountsError` | 6, 7, 8 | `winrt/windows.security.authentication.web.core.h:4771,4773,4775` |
| `TokenResponses`, `TokenStatus`, `TokenError`, `TokenValue`, `TokenProperties`, `ProviderErrorCode` | 6, 7, 8, 6, 9, 6 | `winrt/windows.security.authentication.web.core.h:6392,6394,6396,6476,6482,5916` |
| `VectorGetAt`, `VectorSize`, `MapLookup` (both map types), `MapInsert` | 6, 7, 6, 10 | `winrt/windows.foundation.collections.h:546-547,667,686,692` |
| `AsyncInfo`, `AsyncError`, `AsyncCancel`, `AsyncClose` | IID matches; 8, 9, 10 | `winrt/asyncinfo.h:114,182,187,191` |
| `PutCompleted`, `GetResults`, completion handler `Invoke` | 6, 8, 3 (handler derives from IUnknown) | `winrt/windows.foundation.collections.h:877,898,989,1010,1012` |
| `QueryInterface`, `AddRef`, `Release`, handler `IUnknown` and `IAgileObject` | 0, 1, 2; both IIDs match | `um/Unknwn.h:178,203,210,214`; `um/objidlbase.h:903` |

Baseline `p0-baseline.txt` (exit 2) shows `InteractiveAbiAgreesWithSdkHeader`
reading 6/7 against the old 3/4. The fake now supplies a native vtable and calls
the same slot lookup and function-pointer invocation as production. Its signature
guard makes an invalid ordinal a managed test failure instead of calling the wrong
signature. Neither the fake nor the ABI tests activate WAM.

On Windows, the review-round `NuGetAudit=false dotnet fsi build.fsx gate`
passed 17/17 (exit 0, log `fix-gate-final.txt`): 99 guard cases, JIT/AOT CodecTests
103/103, HostTests 142, and 16 smoke checks with `winrt: Ready`. The two earlier
attempts passed the other 16 checks but failed the fixture-mirror rule: first
the SDK excerpt was under `Fixtures/Platform`, then that directory remained empty
after the move. The final run removed the empty directory.

The Linux SDK container (uid/gid 1654, local V2 restore after V3 TLS failure)
passed `test`, `test --aot`, `publish`, `dependency-guard --binaries` and
`smoke --no-publish` (exit 0 each). The JIT/AOT CodecTests totals were 103/103
with 0 failures; HostTests ran 142 with 0 failures; smoke passed 17 checks.
The WinRT filter in both Linux JIT and AOT ran 33 green cases and skipped only
`ConstantsAgreeWithWinMetadata`. This snapshot contained the final product code
and the exact SDK excerpt before its directory was moved to satisfy the naming guard.

Raw console logs are in `Q:/repos/ghcp-wt/g0019-mutation-logs/`. Each red run
changes one product constant; the corresponding `.green.txt` reruns the same
34-case WinRT filter with that constant restored. All five red runs exited 2
and all five restores passed 34/34 (exit 0). The snapshot used the same
fixture contents before the fixture directory was aligned with the naming guard.

| Red log | Single change | Named failure(s) in that run |
|---|---|---|
| `p0-slot6.txt` | Without-account ordinal 6 -> 7 | `InteractiveAbiAgreesWithSdkHeader`, `SynchronousStartFailuresReleaseInputsWithoutAbandoning(True, False, False)`, `InteractivePassesWindowAndAccountOrLoginHint(False, True)` |
| `p0-slot7.txt` | With-account ordinal 7 -> 6 | `InteractiveAbiAgreesWithSdkHeader`, `SynchronousStartFailuresReleaseInputsWithoutAbandoning(True, True, True)`, `InteractivePassesWindowAndAccountOrLoginHint(True, False)`, `SynchronousStartFailuresReleaseInputsWithoutAbandoning(True, True, False)` |
| `p0-interop-iid.txt` | Change the interop IID by one byte | `InteractiveAbiAgreesWithSdkHeader` |
| `p0-riid.txt` | Change the token-operation IID by one byte | `SynchronousStartFailuresReleaseInputsWithoutAbandoning(True, True, False)`, `InteractivePassesWindowAndAccountOrLoginHint(False, True)`, `SynchronousStartFailuresReleaseInputsWithoutAbandoning(True, False, False)`, `ConstantsAgreeWithWinMetadata`, `SynchronousStartFailuresReleaseInputsWithoutAbandoning(True, True, True)`, `InteractivePassesWindowAndAccountOrLoginHint(True, False)` |
| `p0-put-completed.txt` | `put_Completed` ordinal 6 -> 7 | `ConstantsAgreeWithWinMetadata` |

### Operator-run mutation CI

On 2026-12-16, the operator dispatched each mutation independently from PR #8 head
`675d4a8` and deleted the temporary `mut/0019-*` branches after collecting the results.

| Mutation (log) | Run | windows-latest | ubuntu-latest | macos-latest | Named red tests in CI logs |
|---|---|---|---|---|---|
| `p0-slot6` | [49884699442](https://github.com/wxxb789/ghcp/actions/runs/49884699442) | failure | failure | cancelled | `InteractiveAbiAgreesWithSdkHeader`, `InteractivePassesWindowAndAccountOrLoginHint(False,...)`, `SynchronousStartFailuresReleaseInputsWithoutAbandoning` |
| `p0-slot7` | [49884714216](https://github.com/wxxb789/ghcp/actions/runs/49884714216) | failure | failure | failure | `InteractiveAbiAgreesWithSdkHeader`, `InteractivePassesWindowAndAccountOrLoginHint(True,...)`, `SynchronousStartFailuresReleaseInputsWithoutAbandoning` |
| `p0-interop-iid` | [49884726171](https://github.com/wxxb789/ghcp/actions/runs/49884726171) | failure | failure | cancelled | `InteractiveAbiAgreesWithSdkHeader` |
| `p0-riid` | [49884741389](https://github.com/wxxb789/ghcp/actions/runs/49884741389) | failure | failure | failure | `ConstantsAgreeWithWinMetadata`, `InteractivePassesWindowAndAccountOrLoginHint(False/True,...)`, `SynchronousStartFailuresReleaseInputsWithoutAbandoning` |
| `p0-put-completed` | [49884756471](https://github.com/wxxb789/ghcp/actions/runs/49884756471) | failure | success | success | `ConstantsAgreeWithWinMetadata` (Windows-only; Unix success is expected) |

The two macOS cancellations were fail-fast after another job failed, not observed red tests.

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

Residual risk (review P2-2): the unchanged Goal 0003 test
`SecretHygieneTests.FullLifecycleNeverLogsTokensAndConsoleOnlyPrintsWithShowToken` hit
its 10-second timeout in 2 of 20 Windows review runs under heavy build load, once per
`showToken` value. The baseline passed 20 of 20. Timeout or scheduling changes are
left to a follow-up.
