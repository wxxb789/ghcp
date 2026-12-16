# 0003 platform seams, device-flow auth, credential store, token lifecycle, ghc-proxy import — evidence

Implementation date: 2026-12-16. Host: Windows 11, `win-x64`, .NET SDK 11.0.101, 16 logical cores,
gitleaks 8.30.1 on `PATH`. Base `02b462b` (`origin/main`), contract head `c4aa172`. Because the PR
CI run on the final pushed head has not yet been executed (no push in the implement stage), the goal
contract `goals/0003-github-auth-token-lifecycle.md` and `docs/design.md` stay **Ready** until PR CI
is green on all three tier-1 runners (`win-x64`, `linux-x64`, `osx-arm64`) and the cross-OS Unix
mutation proof runs on `mut/0003`.

This host cannot reach `api.nuget.org` and exports `CI=true`:

- `NuGetAudit=false` is passed **in the environment only** for local restores/builds; no harness
  command or repo file sets it.
- Local `gate` runs with `CI` unset (`env -u CI NuGetAudit=false dotnet fsi build.fsx gate --json`)
  because this host does not have the pinned .NET 10 SDK (`10.0.405`) that `CI=true` requires for
  `harness-compile`.
- New package lock files were regenerated once via `--configfile` pointing at a local, git-ignored V2
  override, then verified in locked mode per RID.

## Gate results (final run, after the last source edit)

| Command | Exit | Key output |
|---|---|---|
| `env -u CI NuGetAudit=false dotnet fsi build.fsx gate` | 0 | `GATE: PASS`, 16 passed, 0 failed, 0 skipped: `build` (Release, warnaserror, locked restore), `format` (no changes), `harness-compile`, 8 guards 0 findings, `secrets` (`no leaks`), `self-test` (87 cases), `test` (codec 63/0, host 63/0), `test-aot` (JIT 63/0; AOT 63/0, 29.04 MB), `smoke` (13 checks) |
| `dotnet fsi build.fsx self-test` | 0 | `SELF-TEST: PASS (87 cases)` |
| `env -u CI NuGetAudit=false dotnet fsi build.fsx smoke` | 0 | `SMOKE: PASS (13 checks)` — all 9 0001 cases plus `auth device-flow pending,token` (`dpapi:v1: true`), `start from store chat S1`, `revokeCopilotTokens replay S1` (`exchanges 2`), `import-ghc-proxy fixture` (`sourceUnchanged=true`) |
| Linux container (`mcr.microsoft.com/dotnet/sdk:11.0`, non-root `1000:1000`) | 0 | Final tree: CodecTests 63/0, HostTests 63/0; earlier Unix mutations U1/U3/U4/U6 all red; round-2 umask and repair-message mutations red (exit 2) |

Guard scope in the final gate: `loc-guard` 151 source files, `naming-guard` 120 C# files,
`platform-guard` 0 findings, `slice-deps-guard` 0 findings, `lockfile-guard` 0 findings,
`secret-log-guard` 0 findings, `secrets` `no leaks`.

## JIT vs AOT codec tests (win-x64)

| Runner | Command | Total | Failed | Binary |
|---|---|---|---|---|
| JIT (`win-x64`) | `gate` check `test` | 63 | 0 | - |
| NativeAOT (`win-x64`) | `gate` check `test-aot` (publish + run) | 63 | 0 | 29.04 MB |
| JIT (`linux-x64`, Docker non-root) | `dotnet test Ghcp.CodecTests` | 63 | 0 | - |
| `linux-x64` AOT, `osx-arm64` | PR CI run (pending push) | pending CI | pending CI | pending CI |

`tests/Ghcp.CodecTests/Platform/PlatformSeamTests.cs` runs inside `Ghcp.CodecTests` (both JIT and
NativeAOT), asserting `WindowsCredentialProtector` DPAPI round-trip, plain-value read + re-wrap on
next write, tampered envelope error naming the account, `WindowsOwnerOnlyFileStore` protected DACL
(current user + SYSTEM, no inheritance) and repair warning, `PlatformRegistration` OS selection,
app-dir paths for Linux/macOS/Windows, and `OpenUrl` scheme validation/start info with 0 IL2xxx/IL3xxx
warnings.

## Smoke checks (win-x64)

All 13 smoke checks passed (`SMOKE: PASS (13 checks)`):
- 9 existing 0001 checks (`chat-non-stream` and `chat-stream` on `/chat/completions` and `/v1/chat/completions`, `upstream-500`, `upstream-429`, `refused-upstream 500`, `rejected-token-exchange`, `non-loopback bind warning`).
- `auth device-flow pending,token`: exit 0, `credentials.json` created with `dpapi:v1:` envelope on Windows (Unix branch checks mode `0600` in a `0700` dir).
- `start from store chat S1`: exit 0 (no `--github-token` or env token), chat S1 returns 200 byte-identical.
- `revokeCopilotTokens replay S1`: after `POST /__mock/control {"revokeCopilotTokens":true}`, chat S1 returns 200 byte-identical with `exchanges = 2` captured.
- `import-ghc-proxy fixture`: exit 0, source `credentials.json` and `config.json` SHA-256 hashes unchanged, destination files written.

## Mutation proofs (local win-x64)

Each mutation was applied directly to the implementation source, the corresponding test suite was run,
the named test failure was observed, and the file was restored verbatim before running the final gate.

| Area | Mutation | Observed red test(s) |
|---|---|---|
| Encoding | Trim reverted to .NET `string.Trim()` instead of ECMAScript trim | `GitHubTokenCodecTests.CanonicalTokensRoundTrip(ghu_FAKE_0001\u0085)`, `NonCanonicalOrInvalidInputsAreRejected(77u/Z2h1X0ZBS0VfMDAwMQ==)`, `EncodeCanonicalTrimsEcmaScriptWhitespaceIncludingBomButNotNel` failed (3/19 red) |
| Encoding | Trailing-newline / non-canonical input (`\A...\z` + `Convert.FromBase64String` rejects `Z2h1X0ZBS0VfMDAwMR==` directly in .NET 11) | `GitHubTokenCodecTests.NonCanonicalOrInvalidInputsAreRejected` failed on `Z2h1X0ZBS0VfMDAwMQ==\n` before `\A...\z` anchor fix; `Convert.FromBase64String` also enforces RFC 4648 zero pad bits in .NET 11 |
| Store reads | Invalid JSON error swallowed in `GitHubTokenStore.ParseAndValidateDocument` | `GitHubTokenStoreTests.CorruptStoreGivesExactMessageAndLeavesFileByteIdentical({not json, ...)` failed (`Expected to not be null`) |
| Store reads | Duplicate-key validation removed (`EnsureNoDuplicateKeys`) | `GitHubTokenStoreTests.CorruptStoreGivesExactMessageAndLeavesFileByteIdentical(<duplicate default>)` failed (uncaught `ArgumentException`) |
| Store writes | `_writeGate` semaphore removed in `SaveAccountAsync` | `GitHubTokenStoreTests.SixteenConcurrentSavesPreserveAllSixteenAccounts` failed (exit 2) |
| Store writes (Windows W6) | `WindowsOwnerOnlyFileStore` writes target directly (no temp, no rename) | `GitHubTokenStoreTests.WriterFailureMidWriteLeavesTargetIntactWithNoTempFiles` failed |
| Store writes (Windows W6b) | `WindowsOwnerOnlyFileStore` uses `File.Copy` instead of `File.Move` | `PlatformSeamTests.OwnerOnlyFileStoreAtomicallyReplacesTargetAndHandlesRenameContention` failed |
| Store writes (Unix U4) | `UnixOwnerOnlyFileStore` uses `File.Copy` instead of `File.Move` (Linux container) | `PlatformSeamTests.OwnerOnlyFileStoreAtomicallyReplacesTargetAndHandlesRenameContention` failed |
| Store writes (Unix U6) | `UnixOwnerOnlyFileStore` writes target directly (Linux container) | `GitHubTokenStoreTests.WriterFailureMidWriteLeavesTargetIntactWithNoTempFiles` failed |
| Platform (Windows) | `WindowsCredentialProtector.Protect` returns `canonicalBase64` (identity) | `PlatformSeamTests.CredentialProtectorEnforcesCurrentOsContract` AND `GhcProxyImportTests.ImportDecodesReprotectsPreservesUnknownFieldsAndKeepsSourceHashesUnchanged` both failed |
| Platform (Windows) | `WindowsOwnerOnlyFileStore` sets `isProtected: false, preserveInheritance: true` | `PlatformSeamTests.OwnerOnlyFileStoreEnforcesAndRepairsCurrentOsPermissions` failed (`Expected to be true`) |
| Platform (Windows W7) | Windows directory DACL repair-on-read removed | `PlatformSeamTests.OwnerOnlyFileStoreEnforcesAndRepairsCurrentOsPermissions` failed |
| Platform (Windows) | Windows sharing-violation retry disabled (`attempt < 0`) | `PlatformSeamTests.OwnerOnlyFileStoreAtomicallyReplacesTargetAndHandlesRenameContention` failed |
| Platform (Unix U1) | `UnixCreateMode = FileMode` removed (Linux container, non-root) | `PlatformSeamTests.OwnerOnlyFileStoreEnforcesAndRepairsCurrentOsPermissions` failed |
| Platform (Unix U3) | `Directory.CreateDirectory(directoryPath)` without `DirectoryMode` (Linux container, non-root) | `PlatformSeamTests.OwnerOnlyFileStoreEnforcesAndRepairsCurrentOsPermissions` failed |
| Platform (all OS) | `OpenUrlValidation.Validate` scheme check disabled | `PlatformSeamTests.OpenUrlStartInfoAndSchemeValidationWorkOnEveryOs` failed (`Expected to throw ArgumentException`) |
| Device flow | `slow_down` adds `0` instead of `5` s | `DeviceFlowTests.PendingPollsAtIntervalPlusOneAndSlowDownAddsFiveSecondsCumulatively` failed (`Expected to be 2`) |
| Device flow | `expires_in` deadline branch disabled | `DeviceFlowTests.PollPassingExpiresInDeadlineStopsWithExpiredErrorAndWritesNothing` failed (`TimeoutException` at 10 s) |
| Device flow | Per-request poll timeout removed (`requestTimeout.Token` -> `cancellationToken`) | `DeviceFlowTests.HangingPollTimesOutPerRequestAndDeadlineStillEndsFlow` failed (`TimeoutException` at 10 s) |
| Origins | `StartCommand.ResolveOriginAsync` falls back to `GH_TOKEN` | `TokenOriginTests.PrecedenceTableFlagOverEnvOverStoreAndGhTokenIgnored` failed |
| Refresh | `RefreshSkewSeconds` removed from `ComputeRefreshDelay` | `CopilotTokenLifecycleTests.ScheduledRefreshRespectsSkewFloorAndReschedulesFromNewRefreshIn` failed (`Expected to be greater than or equal to 2`) |
| Refresh | `expires_at` / `refresh_in` clamping removed | `CopilotTokenLifecycleTests.OutOfRangeExpiresAtAndRefreshInAreClampedWarnWithoutTokensAndKeepLoopAlive` failed |
| Refresh | Pre-dispatch `now >= current.ExpiresAt` check disabled | `CopilotTokenLifecycleTests.ClockJumpPastExpiresAtRefreshesBeforeDispatch` failed (`Expected to be 2`) |
| Refresh | HTTP 401 added to `IsTransientStatus` | `CopilotTokenLifecycleTests.ScheduledRefreshFailureKeepsOldTokenAndRetriesAt45SecondsAnd503BackoffAnd401NotRetried` failed (`Expected to be 7`) |
| Refresh (R4) | 5 s on-demand cooldown disabled | `CopilotTokenLifecycleTests.OnDemandRefreshReusesResultWithinFiveSecondCooldownAndRefreshesAtFiveSeconds` failed |
| 401 | `UpstreamDispatcher.PostAsync` 401 refresh/replay disabled | `CopilotTokenLifecycleTests.UnauthorizedTriggersOneRefreshAndOneReplayAndReplay401IsFinal` failed (`Expected to be 200`) |
| 401 | `_inFlightRefresh` single-flight check disabled | `CopilotTokenLifecycleTests.TenConcurrent401sShareOneRefreshAndReplayOnceEach` failed (`Expected to be 2`) |
| Import | `DecodeCanonical` skipped during import preparation | `GhcProxyImportTests.ImportRefusesInvalidBase64LegacyConfigBackupAndExistingDestWithoutCreatingDestDir` failed (`Expected to be 1`) |
| Secrets | Token logged via non-banned `[LoggerMessage]` placeholder `{OpaqueValue}` | `SecretHygieneTests.FullLifecycleNeverLogsTokensAndConsoleOnlyPrintsWithShowToken(False)` failed (`Expected to be false`) |
| Platform (Unix explicit modes, round 2) | `UnixOwnerOnlyFileStore` drops `DirectoryMode` from `Directory.CreateDirectory` and `UnixCreateMode = FileMode` from `FileStreamOptions` (Linux container, non-root) | `PlatformSeamTests.OwnerOnlyFileStoreEnforcesAndRepairsCurrentOsPermissions` failed with exit 2 under both `umask 077` and `umask 000` (`Expected to be equal to UserExecute, UserWrite, UserRead`, received `0777` directory mode) |
| Platform (Unix repair message, round 2) | `TryDescribePermissionProblem` reports missing owner bits as `"overly permissive"` (Linux container, non-root) | `PlatformSeamTests.OwnerOnlyFileStoreEnforcesAndRepairsCurrentOsPermissions` failed with exit 2 (`Expected to be equal to "Repaired missing owner directory permissions..."`) |

Unix platform mutations (U1, U3, U4, U6) were proven red locally in a non-root Linux container
(`mcr.microsoft.com/dotnet/sdk:11.0`, `-u 1000:1000`).

## Review round 2 fixes and proofs (2026-12-16)

- **N1 (rename-retry hook race).** `WindowsOwnerOnlyFileStore.MoveWithRetryAsync` creates the
  `Task.Delay(..., _timeProvider, ...)` before invoking `_onRenameRetry` in both the sharing-violation
  and access-denied catch blocks, so the timer is registered before the test can advance the fake clock.
  Proof: full `tests/Ghcp.CodecTests` suite ran **20/20** times on Windows (`win-x64`, Release, `--no-build`),
  each run 63 tests / 0 failed, 0 failed runs (the pre-fix evidence was 7/24 failing full runs; 20/20 here).
- **N2 (signal-before-timer fake-clock tests).** Added a shared `ObservingFakeTimeProvider` (tracks timer
  creation sequences and waits for a due-time created after a captured sequence) and converted the
  affected `DeviceFlowTests` and `CopilotTokenLifecycleTests` to await timer registration before each
  `Advance`. Mutation proof: `DelegateHttpHandler.SendAsync` was changed to `await Task.Yield()` before
  invoking the handler (asynchronous mock completion); `DeviceFlowTests` passed 9/9 and
  `CopilotTokenLifecycleTests` passed 12/12 at that round (14 current cases) with the waits in place.
  No real-time sleeps were added.
- **N3 (parity-matrix deltas).** Added delta rows `noninteractive-start`, `credentials-duplicate-keys`,
  and `token-clamp` to `docs/design/parity-matrix.md` (all `Bytes: none`). `goals/0003` and
  `docs/design/security.md` were aligned on the interactive-terminal definition and repair-message rule.
- **N4 (interactive-terminal heuristic and seam).** `ProcessPlatformEnvironment.IsInteractiveTerminal` is
  non-interactive only when stdin **and** stderr are both redirected (`IsInteractive(input, error)`);
  `IPlatformEnvironment.IsInteractiveTerminal` is now an abstract member with no default. Added
  `PlatformSeamTests.ProcessPlatformEnvironmentIsNonInteractiveOnlyWhenInputAndErrorAreRedirected`
  covering all four redirection combinations (CodecTests 62 -> 63, JIT/AOT). The exit-2 message names
  the redirected stdin/stderr condition.
- **N5 (Unix creation modes and repair message).** `UnixOwnerOnlyFileStore` already passed explicit
  `DirectoryMode` (`0700`) and `UnixCreateMode = FileMode` (`0600`) at creation; round 2 retained both,
  added Linux-only in-test umask proofs for `umask 000` and `umask 077`, and changed the repair message
  to distinguish `overly permissive`, `missing owner`, and both, for directories and files. Exact-message
  assertions cover all three cases. Linux non-root container baseline: CodecTests 63/0. Mutation proofs:
  removing the explicit modes failed the new mode assertion with exit 2 under both outer `umask 077` and
  `umask 000`; changing the missing-owner message to `overly permissive` failed with exit 2.

## Design-doc updates

- `.harness/slice-dependencies.txt` & `docs/design/slice-map.md`: added `Hosting/GhcpCli.cs`,
  `Platform/Unix/`, `Kernel/UpstreamCredentials/`, and allowed cross-slice rows for `StartCommand`,
  `AuthCommand`, and `GhcProxyImport`.
- `docs/design/security.md`: recorded Windows protected DACL (current user + `SYSTEM`, no inheritance),
  Windows reader plain canonical Base64 acceptance with re-wrap on next write, Unix `dpapi:v1:` rejection,
  and repair-with-warning behavior on both OS families (operator decision #1).
- `docs/design/aot-and-dependencies.md`: added test-only `Microsoft.Extensions.TimeProvider.Testing`
  row (operator decision #4).
- `docs/design/parity-matrix.md`: updated `device-flow` delta with deadline and `--open-browser`
  (operator decision #2) and added `legacy-config-token-migration` delta (not ported; refused by
  `import-ghc-proxy`); round 2 added `noninteractive-start`, `credentials-duplicate-keys`, and
  `token-clamp`.

## Residual risks and limits

- **PR CI pending:** Tier-1 `linux-x64` and `osx-arm64` NativeAOT builds, `test --aot`, Unix `0600`/`0700`
  platform assertions, extended `smoke`, and the temporary `mut/0003` Unix mutation CI run have not yet
  run because the implement stage does not push. `goals/0003-github-auth-token-lifecycle.md` therefore
  remains `Status: Ready` until PR CI is green on the final head.
- **Host workarounds:** `NuGetAudit=false` and `env -u CI` are local host environment requirements only;
  CI runs with `NuGetAudit` enabled and `CI=true` with the pinned .NET 10 SDK (`10.0.405`).
- **Mutation refinement caught real bugs:** the initial mutation pass caught two real subtleties that
  were fixed immediately: (1) `$` in `GitHubTokenCodec` regex matched before a trailing `\n` — fixed
  to `\A...\z`; (2) `TenConcurrent401sShareOneRefreshAndReplayOnceEach` needed a refresh gate so all 10
  callers genuinely overlap inside `_inFlightRefresh` rather than hitting the 5 s cooldown sequentially.

## Apply-stage simplifications and proofs (2026-12-16)

- Accepted simplify findings 1-11, 14-16, 18-29 and PD-1..PD-4 were applied from
  `Q:/repos/ghcp-wt/g0003-apply-findings.md`. Rejected findings 12, 13, and 17 were left unchanged.
- **PD-1..PD-4 red/green proofs.** Before the fixes, `NuGetAudit=false dotnet fsi build.fsx test` exited 1
  with CodecTests 63 tests / 1 failed (`OwnerOnlyFileStoreEnforcesAndRepairsCurrentOsPermissions`,
  missing-SYSTEM repair expected 2 warnings, found 0) and HostTests 63 tests / 3 failed:
  `FailedOnDemandRefreshIsNotReusedAsSuccessAfterScheduledRefreshWithinCooldown` (second 401 returned 200),
  `DispatcherDisposesOriginal401WhenRefreshThrows` (`IsDisposed` false), and
  `ImportRemovesFirstWrittenFileWhenSecondWriteIsCanceled` (`credentials.json` remained). After the fixes
  the same command exited 0 with CodecTests 63/0 and HostTests 63/0.
- **r3 P2-1 mutation proof.** Replacing the production `IsInteractiveTerminal` error probe with
  `Console.IsOutputRedirected` made `CodecTests` fail 1/63 in
  `ProcessPlatformEnvironmentIsNonInteractiveOnlyWhenInputAndErrorAreRedirected`; the restored wiring
  passed 63/63.
- **r3 P2-2.** The two 30 s scheduled-delay waits in `CopilotTokenLifecycleTests` capture `TimerSequence`
  inside the exchange handler after the per-request timeout timer is registered, so the wait selects the
  scheduled-delay timer created by the new lease rather than any 30 s timer. Current
  `CopilotTokenLifecycleTests` cases: 14 (12 before the two PD proof tests).
- **Stability on Windows.** `tests/Ghcp.CodecTests` (Release, `--no-build --no-restore`) ran 10/10 times
  green, 63 tests / 0 failed each run. The final Linux non-root container run (`mcr.microsoft.com/dotnet/sdk:11.0`,
  `-u 1000:1000`) passed CodecTests 63/0 and HostTests 63/0.
- **r3 P2-3 (record only).** `ghcp start 2>log` on a TTY stays interactive by operator decision: stdin is
  not redirected, so the device-code prompt goes to stderr (the log file) instead of exiting 2.
