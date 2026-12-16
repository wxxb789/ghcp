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
| `env -u CI NuGetAudit=false dotnet fsi build.fsx gate --json` | 0 | `ok: true`, 16 passed, 0 failed, 0 skipped: `build` (Release, warnaserror, locked restore), `format` (no changes), `harness-compile`, 8 guards 0 findings, `secrets` (`no leaks`), `self-test` (87 cases), `test` (codec 62/0, host 60/0), `test-aot` (JIT 62/0; AOT 62/0, 28.98 MB), `smoke` (13 checks) |
| `dotnet fsi build.fsx self-test` | 0 | `SELF-TEST: PASS (87 cases)` |
| `env -u CI NuGetAudit=false dotnet fsi build.fsx smoke` | 0 | `SMOKE: PASS (13 checks)` — all 9 0001 cases plus `auth device-flow pending,token` (`dpapi:v1: true`), `start from store chat S1`, `revokeCopilotTokens replay S1` (`exchanges 2`), `import-ghc-proxy fixture` (`sourceUnchanged=true`) |
| Linux container (`mcr.microsoft.com/dotnet/sdk:11.0`, non-root `1000:1000`) | 0 | CodecTests 62/0, HostTests 60/0, Unix mutations U1/U3/U4/U6 all red |

Guard scope in the final gate: `loc-guard` 149 source files, `naming-guard` 118 C# files,
`platform-guard` 0 findings, `slice-deps-guard` 0 findings, `lockfile-guard` 0 findings,
`secret-log-guard` 0 findings, `secrets` `no leaks`.

## JIT vs AOT codec tests (win-x64)

| Runner | Command | Total | Failed | Binary |
|---|---|---|---|---|
| JIT (`win-x64`) | `gate` check `test` | 62 | 0 | - |
| NativeAOT (`win-x64`) | `gate` check `test-aot` (publish + run) | 62 | 0 | 28.98 MB |
| JIT (`linux-x64`, Docker non-root) | `dotnet test Ghcp.CodecTests` | 62 | 0 | - |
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

Unix platform mutations (U1, U3, U4, U6) were proven red locally in a non-root Linux container
(`mcr.microsoft.com/dotnet/sdk:11.0`, `-u 1000:1000`).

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
  `import-ghc-proxy`).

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
