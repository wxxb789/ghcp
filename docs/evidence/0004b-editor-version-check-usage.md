# Goal 0004b evidence - editor version header and `check-usage`

Branch: `feat/0004b-editor-version-check-usage`, stacked on the unmerged 0004 branch (base `973b4ae`).
Fix round r2 merged 0004 head `1f63992` (which contains main `77be7bc`) into the worktree; the merge is
staged, not committed. Implementation host: Windows 11 (`win-x64`), .NET SDK 11.0.101; Node v26.15.0 and
Bun 1.4.5 present.
Linux x64 was also run locally in `mcr.microsoft.com/dotnet/sdk:11.0` as a non-root user (below).
Because the PR CI run on the final pushed head does not exist in the implement stage (no push), the
contract file and `docs/design.md` stay `Ready (implemented ...; done on merge with PR CI green)`.

## Scope decisions

- **Editor-client trust is deferred to 0004c.** `extraCaCertsPath` trust on the editor-version client and
  its proof rows are not implemented here; the client uses the same primary handler and
  `UpstreamProxyMode` as the other named clients, and 0004c adds the trust anchors to that handler.
  Rows: `Remote - extraCaCertsPath` and the 0004c portion of `docs/design/security.md` - **deferred to 0004c**.
- Everything else in the contract is implemented.

## Fix round r1 (accepted dispositions from `g0004b-findings-r1.md`)

| Finding | Change | Proof |
|---|---|---|
| P0-1 HostTests reached `aur.archlinux.org` | `HostFixture` no longer writes process env; every `TestHostEnvironment` defaults `GHCP_EDITOR_VERSION_URL` to the fixture mock (a case that must not probe sets `off`); `StartCommand.RunAsync` takes `bootstrapPrimaryHandlerFactory` and wires it into the editor-version and GitHub bootstrap clients; new `AStartWithoutAnExplicitEditorUrlResolvesThroughTheGuardAndNeverASocket` starts with a bare env and a `MockBaseGuard` | D2/D3/D6 red logs; a test-wide recording probe (temporary, not committed) showed **zero** non-loopback requests over the whole HostTests suite. Before that gap was closed, the same probe recorded three real `editor.api.test` GETs from the `ConfigCommandTests` helper, and a detailed run of the same tests showed a real `api.github.com` token exchange |
| P1-1 grouped mutation logs | all previous logs deleted, one mutation per run, one red and one green log per mutation, 37 mutations | this document's table + `Q:/repos/ghcp-wt/g0004b-mutation-logs/` (74 files at r1, 88 after the 7 r2 pairs) |
| P1-2 batch refusal bypassed by a trailing dot | `IsBatchFile` normalizes the file name first (Win32 trailing dots/spaces, `::$DATA`, case) | I1 red log; C2 red log |
| P1-3 `check-usage` header unproven | new `TheUsageRequestCarriesTheResolvedEditorVersion` (mock editor URL, captured `/copilot_internal/user`), and the smoke case now asserts the captured header | I2 red log; smoke line `usage carries vscode/1.999.888` |
| P2-1 tree kill unproven | the test script starts a grandchild that inherits stdout and writes a marker; the test advances the fake clock only after the marker exists | I3 red log (`entireProcessTree: false` hangs the read) |
| P2-2 real non-zero exit unproven | `ARealChildExitCodeIsReported` runs `cmd /d /c exit 3` / `sh -c 'exit 3'` | I4 red log |
| P2-3 invalid usage body exit unproven | `AnInvalidUsageBodyExitsOneWithoutPrintingQuotas` with the mock's `usageBody` control | I5 red log |
| P2-4 Unix PATH ignored the execute bit | `ChildProcessRunner` takes `ChildProcessRules`; the Unix rule requires an execute bit and skips a non-executable PATH hit | I6 red log on linux-x64 (docker, non-root); 233/233 green there after restore |
| P2-5 non-ASCII `package.json` version threw per request | the value must be printable ASCII, otherwise the file is skipped and the next candidate or the constant wins | I7 red log |
| P2-6 global process state | the `HostFixture` static constructor is gone (part of P0-1) | `SetEnvironmentVariable` has no source occurrence under `tests/`; the recording probe is clean |

A FIX finding the tree already satisfies: none. No finding was judged invalid.

## Fix round r2 (accepted dispositions from `g0004b-findings-r2.md`)

Integration first: `git merge --no-commit feat/0004-config-catalog-operator-routes` (`1f63992`) is staged in the
worktree. Conflicts in `GhcpConfigKeyRegistry`, `StartCommand`, `UsageStatusHandler`, `GhcpCli`,
`GhcpOptionsResolverTests`, `OperatorRoutesTests` and `TokenOriginTests`, plus a compile-only gap in
`EditorVersionUrlSetting` (0004 moved `OpenUrlValidation.IsLoopbackHost` to `LoopbackHost.IsLoopback`), were
resolved by keeping 0004's semantics and re-applying 0004b's additions:

- 0004's `ConfigureSocketsHandler` (the loopback `OutboundGuard` seam) now also reaches the editor-version client
  and `ghcp check-usage`; `AddEditorVersionClient` and `CheckUsageCommand.Create/RunAsync` take the parameter.
- 0004's transport-failure envelope and body-read guard in `UsageStatusHandler` wrap 0004b's `CopilotUsageClient`.
- 0004's exit-2 CLI mapping, `GhcpApiBaseUrl`/`LoopbackHost` validation, `extraCaCertsPath` pending row (0004c),
  the new 0004 smoke cases, and the `Smoke.fs`/`All.fsx` harness additions are kept.
- `.harness/Smoke.fs` is 816 lines after both branches' smoke additions landed together (its parents were 662 and
  791); `.harness/loc-ratchet.txt` now ratchets it at 816, which is the guard's designed mechanism.
- Integration-only test adaptations: 0004's token tests pass `CopilotHeaders.FallbackEditorVersion` and
  `OutboundGuard.Configure`; `ConfigCommandTests` keeps one `--github-api-base-url` per invocation (the merge had
  concatenated both branches' occurrences, which System.CommandLine rejects as a duplicate); 0004's operator-route
  tests construct `UpstreamDispatcher` with the editor version and `UsageStatusHandler` with `CopilotUsageClient`.

| Finding | Change | Proof |
|---|---|---|
| P1-A batch refusal still bypassable with other trailing characters | Windows is now an allowlist (`ChildProcessRules.RequireExeSuffix`): a target starts only when its file name literally ends in `.exe` (ordinal, case-insensitive, nothing after it), checked on the requested and the resolved path; the denylist and its Win32 trimming are gone. `ANonExeTargetIsRefusedOnWindowsAndRunsOnUnix` covers `.cmd`/`.bat`/`.com`, no extension, `fake.cmd::$DATA`/`fake.exe::$DATA`, trailing `\t \n \r \v U+00A0 "`, `fake.cmd .\t`, upper-case `FAKE.CMD`, and runs the upper-case `CMD.EXE` spelling to prove acceptance is case-insensitive | `P1A-denylist-reverted` red: `'…\fake.cmd<TAB>' must be refused, observed a started process`; `P1A-com-allowed`, `P1A-ads-allowed`, `P1A-extensionless-allowed`, `P1A-case-sensitive-suffix` red on their named input |
| P2-A GitHub half of the bootstrap seam unproven | new `AStoredTokenStartSendsItsIdentityCheckThroughTheBootstrapHandler`: a stored-token start with `MockBaseGuard` gets a 401 from `/user` and exits 2; the test asserts the mock saw exactly one `GET https://github.api.test/user` with the stored token, so a `null` bootstrap GitHub handler cannot pass | `P2A-github-handler-null` red: `failed AStoredTokenStartSendsItsIdentityCheckThroughTheBootstrapHandler`, exit 1 instead of 2 (1/155) |
| P3-A test-platform telemetry leaves loopback | `.harness/DotNet.fs` and `.github/workflows/ci.yml` set `TESTINGPLATFORM_TELEMETRY_OPTOUT=1`; `harness-and-ci.md` documents it; every command line 1 in this round's logs carries `DOTNET_CLI_TELEMETRY_OPTOUT=1` | `P3A-harness-optout-removed` red: a child started through `Proc.runCapture` with `DotNet.environment` (the list `DotNet.test` uses) sees `%TESTINGPLATFORM_TELEMETRY_OPTOUT%` and the probe exits 1 |

The requested-path and resolved-path allowlist checks share one predicate. With today's resolver
(`Path.Join` on a literal `PATH` hit, or a rooted name returned verbatim) both always see the same suffix, so the
requested check observes every refused input; the resolved check is kept because the launcher contract names the
resolved target too. A mutation that removed only the resolved check survives, and is not claimed as red.

### r2 mutation logs

Each pair is `Q:/repos/ghcp-wt/g0004b-mutation-logs/<id>.red.txt` / `.green.txt` (line 1: the exact command,
line 2: the single mutation). The P3-A probe was a temporary F# script in the OS temp directory (deleted after
the runs) that starts a child through the harness's own `Proc.runCapture`; it is not committed.

| Log id | Mutation | Observed red (copied from the log) |
|---|---|---|
| `P1A-denylist-reverted` | allowlist -> batch denylist (trailing dots/spaces trimmed; only `.cmd`/`.bat` refused) | `failed ANonExeTargetIsRefusedOnWindowsAndRunsOnUnix (190ms)`; `'…\fake.cmd<TAB>' must be refused, observed a started process` (1/240) |
| `P1A-com-allowed` | allowlist extended with `.com` | same test; `'…\fake.com' must be refused, observed Win32Exception` |
| `P1A-ads-allowed` | allowlist extended with `::$DATA` | same test; `'…\fake.cmd::$DATA' must be refused, observed Win32Exception` |
| `P1A-extensionless-allowed` | allowlist extended with a dotted-less name | same test; `'…\fake' must be refused, observed Win32Exception` |
| `P1A-case-sensitive-suffix` | `OrdinalIgnoreCase` -> `Ordinal` | same test; the `CMD.EXE` run throws `ArgumentException` (test line 116) |
| `P2A-github-handler-null` | `AddGitHubClient` bootstrap handler -> `null` | `failed AStoredTokenStartSendsItsIdentityCheckThroughTheBootstrapHandler (84ms)`; `Expected to be 2 but found 1` (1/155) |
| `P3A-harness-optout-removed` | removed the `DotNet.environment` row | `child TESTINGPLATFORM_TELEMETRY_OPTOUT='%TESTINGPLATFORM_TELEMETRY_OPTOUT%'`, exit 1 |

Batch names are refused before resolution, so a `.com`, `::$DATA` or extensionless mutation surfaces as the
`Process.Start` failure (`Win32Exception` / `FileNotFoundException`) instead of the product's `ArgumentException`;
the test's `Because` message names the input either way.

## Fix round r3 (accepted dispositions from `g0004b-findings-r3.md`)

The r3 operator disposition replaced the `.exe` suffix allowlist with a pre-launch policy. The r2 suffix
allowlist, its resolved-path check and `ChildProcessRules.cs` are deleted.

- Windows `IExternalProcessLauncher.RunAsync` validates in order: (a) no `"`, no character `< 0x20`, no U+007F,
  and no `%`, `^`, `&`, `|`, `<` or `>`; (b) `Path.IsPathFullyQualified` and a drive-qualified path outside
  UNC/`\\?\`/`\\.\`/root-relative names; (c) `File.Exists` (a regular file, not a directory), extension `.exe`
  ordinal-ignore-case, no trailing dot/space and no `:` after the drive letter; (d) `UseShellExecute=false` and
  arguments only in `ProcessStartInfo.ArgumentList`. Every refusal is the existing
  `ArgumentException("refusing to start a target that is not a literal .exe on Windows", "fileName")` and
  happens before `Process.Start`. Windows never resolves bare names on `PATH`; `WindowsExternalProcessLauncher`
  no longer takes `IPlatformEnvironment`. `ChildProcessRunner` keeps Unix `PATH` resolution with the execute
  bit (`RunFromPathAsync`) and owns the shared `BuildStartInfo`/`RunAsync` (`ArgumentList`, no shell).
- **R3-2 resolved by removal:** Windows no longer has a resolved-path check because it never resolves a path.
  Rules (b)-(c) validate the exact path string handed to `ProcessStartInfo`, so a post-resolution suffix check
  would be redundant and is removed with `ChildProcessRules`. Unix has no suffix rule; it only requires the
  execute bit for `PATH` hits.
- Six tests added (each runs on every RID and asserts its OS branch):
  `WindowsRefusesUnsafeFileNameCharactersBeforeStartingAnything` (the reviewer input `<dir>\fake.cmd" x.exe`
  plus its double-quote variant with marker assertion, existing files named `name%.exe`/`name^.exe`/`name&.exe`/
  `name\x7f.exe`, `%COMSPEC%`, `| < >`, NUL/TAB/LF, root-relative; Unix runs a `0755` script whose name and
  arguments contain shell metacharacters without expansion),
  `WindowsRequiresAFullyQualifiedDrivePathAndNeverSearchesPath` (bare `cmd.exe` with `PATH` set, relative,
  drive-relative, root-relative, `\\?\`, `\\.\`, UNC; Unix resolves a bare `code` via injected `PATH`),
  `WindowsRequiresAnExistingRegularExeWithoutStreamsOrTrailingCharacters` (`folder.exe` directory, missing
  file, `.cmd`, trailing dot/space, `:s.exe` ADS, `::$DATA`, uppercase `REGULAR.EXE` accepted; Unix runs an
  extensionless script), `WindowsNeverExecutesBatchContentRenamedToExe` (renamed batch `x.exe` exits through
  `Win32Exception` 193/216 with no marker file; Unix runs a shebang script named `x.exe`),
  `TheLauncherPassesArgumentsOnlyThroughArgumentListWithoutAShell` (`BuildRunStartInfo` tuple asserts empty
  `Arguments`, populated `ArgumentList`, `UseShellExecute=false`, `CreateNoWindow`, all three redirects; Unix
  runs a script proving spaces and `$HOME`/`&|<>^` are separate literal arguments) and
  `AQualifiedExistingExeTargetRunsWithCapturedStdout` (positive test runs `Environment.ProcessPath` with
  `--help` on every OS). The existing `ANonExeTargetIsRefusedOnWindowsAndRunsOnUnix` list remains valid under
  the new rules, and `ThePathSearchRequiresTheExecuteBitOnUnixAndOnlyARealImageOnWindows` is renamed
  `BareNamesAreResolvedOnlyOnUnixAndWindowsRequireAFullyQualifiedPath` and now asserts Windows refuses bare
  `cmd.exe`.
- Before-state proof: with these tests added on `338fa49` (before the production edit) CodecTests ran 245
  tests with 4 failures — `WindowsRefusesUnsafeFileNameCharactersBeforeStartingAnything` (the reviewer input
  started `fake.cmd`), `WindowsRequiresAFullyQualifiedDrivePathAndNeverSearchesPath` (`cmd.exe` observed a
  started process; the rule-b mutation later also observed `Ghcp.CodecTests.exe` starting),
  `WindowsRequiresAnExistingRegularExeWithoutStreamsOrTrailingCharacters` (`folder.exe` observed a
  `Win32Exception`) and the renamed PATH test. `AQualifiedExistingExeTargetRunsWithCapturedStdout` and
  `WindowsNeverExecutesBatchContentRenamedToExe` passed before the fix as characterization guards.

### r3 mutation logs

Each pair is `Q:/repos/ghcp-wt/g0004b-mutation-logs/<id>.red.txt` / `.green.txt` (line 1: the exact command
`NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1 dotnet test tests/Ghcp.CodecTests -c Release`;
line 2: the single mutation). All six mutations run alone; no combined mutation is claimed.

| Log id | Mutation | Observed red (copied from the log) |
|---|---|---|
| `R3A-char-check-disabled` | rule (a) condition -> `character == '\uFFFF'` | `failed WindowsRefusesUnsafeFileNameCharactersBeforeStartingAnything`; `'…\name%.exe' must be refused, observed Win32Exception` (1/246) |
| `R3B-path-check-removed` | rule (b) if-block removed | `failed WindowsRequiresAFullyQualifiedDrivePathAndNeverSearchesPath`; `'Ghcp.CodecTests.exe' must be refused, observed a started process` (1/246) |
| `R3C-directory-accepted` | rule (c) `!File.Exists` weakened to accept directories | `failed WindowsRequiresAnExistingRegularExeWithoutStreamsOrTrailingCharacters`; `'…\folder.exe' must be refused, observed Win32Exception` (1/246) |
| `R3C-extension-disabled` | rule (c) extension also allows `.cmd` | same test + `ANonExeTargetIsRefusedOnWindowsAndRunsOnUnix`; `'…\regular.cmd' must be refused, observed a started process` (2/246) |
| `R3D-argument-list-combined` | `ArgumentList` loop -> combined `Arguments` string | `failed TheLauncherPassesArgumentsOnlyThroughArgumentListWithoutAShell`; expected `""` but found the joined argument string (1/246) |
| `R3D-shell-execute-enabled` | `UseShellExecute = false` -> `true` | same test; `differs at member Item3: expected False but found True`; 8/246 total (`CantRedirectStreams` in the other process runs) |

The trailing dot/space and post-drive colon guards are defense-in-depth: `Path.GetExtension` already refuses
the first and `File.Exists` already refuses ADS spellings, so mutating those two lines alone stays green and is
not claimed as red. The rule (a) quote spelling is likewise also refused by `File.Exists` under rule (c); the
rule (a) mutation is proven by the existing `%`/`^`/`&`/U+007F files, while the quote case remains an explicit
test assertion and the pre-fix bypass proof.

## Commands and results

| Check | Command | Exit | Result |
|---|---|---|---|
| Build | `NuGetAudit=false dotnet build Ghcp.slnx -c Release` | 0 | 0 warnings, 0 errors |
| JIT CodecTests | `NuGetAudit=false dotnet test tests/Ghcp.CodecTests -c Release` | 0 | 246 tests, 0 failed |
| JIT HostTests | `NuGetAudit=false dotnet test tests/Ghcp.HostTests -c Release` | 0 | 155 tests, 0 failed |
| HostTests repeat | the same command, 3 consecutive runs | 0 | 155 tests, 0 failed each run |
| Full gate | `env -u CI NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx gate` | 0 | 16/16 checks PASS, `GATE: PASS` |
| Plain gate (host `CI=true`) | `NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx gate` | 1 | `harness-compile` needs the pinned .NET 10 SDK under `CI=true` (host limitation, see below) |
| Linux x64 JIT, non-root | docker `mcr.microsoft.com/dotnet/sdk:11.0`, both test projects | 0 | CodecTests 246, HostTests 155, 0 failed |
| Smoke | inside the gate | 0 | 20 checks PASS |

`CI` is unset only for the local harness compile: this host exports `CI=true` while the pinned .NET 10
SDK 10.0.405 is not installed, so `harness-compile` refuses by design; no repo file sets or unsets `CI`.
`NuGetAudit=false` is only in the process environment. No repo file sets either. The r1 numbers were 233/138
before the 0004 merge; r2 was 240/155; the current tree is 246/155.

In r1, the first gate run also hit a HostTests flake in `EnvProxyTests.UserInfoReachesTheStubAsBasicProxyAuthorization`
(`net_io_readfailure, An existing connection was forcibly closed by the remote host` at product startup),
while a sibling worktree ran its own gate/publish on the same host. That test is 0004's real-proxy stub
test and passes 5/5 alone and in 8 consecutive full HostTests runs on an idle host; it is recorded as a
pre-existing load-sensitive flake, not a 0004b change.

## Gate (`env -u CI ... gate`, r3 run, exit 0, `GATE: PASS`)

```text
PASS  Build solution (Release, warnaserror) (Release, warnaserror, locked restore) [22.16s]
PASS  dotnet format --verify-no-changes (no formatting changes) [21.35s]
PASS  Harness compiles for net10.0 without a ref-pack download (harness compiled for net10.0 with no targeting-pack download (SDK 11.0.101 (pinned .NET 10 SDK 10.0.405 is not installed on this host); ref pack 10.0.16)) [2.06s]
PASS  LOC cap and ratchet (0 findings, 265 source files) [0.13s]
PASS  Naming rules R1-R7 (0 findings, 234 C# files) [0.23s]
PASS  OS checks only under Platform/ (R9) (0 findings) [0.09s]
PASS  Cross-slice references allowlisted (0 findings) [1.32s]
PASS  CI workflows: SHA pins, permissions, telemetry, RID set, SDK pin (0 findings) [0.03s]
PASS  No scripts or build output tracked (0 findings) [0.04s]
PASS  Lock files, feeds, no IL suppression, no TestHost in codec tests (0 findings) [0.09s]
PASS  No secret words in log templates (0 findings) [0.14s]
PASS  gitleaks over the tracked tree (no leaks) [2.37s]
PASS  Guard self-tests (fixtures, scanner, bench compare/report) (87 guard cases) [0.41s]
PASS  JIT tests (CodecTests, HostTests) (codec: 246 tests, 0 failed; host: 155 tests, 0 failed) [22.36s]
PASS  NativeAOT codec tests (same count as JIT) (JIT 246 tests/0 failed; AOT 246 tests/0 failed (31.14 MB)) [75.65s]
PASS  AOT smoke (publish, forwards, errors) (20 smoke checks) [53.29s]
16 passed, 0 failed, 0 skipped
```

`build` is `warnaserror`, so there is no IL2xxx/IL3xxx warning; no package was added
(`Directory.Packages.props` unchanged).

## JIT/AOT counts per RID

| Runner | RID | Codec tests | Failed | Host tests | Failed |
|---|---|---|---|---|---|
| JIT | win-x64 | 246 | 0 | 155 | 0 |
| NativeAOT | win-x64 | 246 | 0 (binary 31.14 MB) | - (HostTests is JIT only by design) | - |
| JIT (docker, non-root) | linux-x64 | 246 | 0 | 155 | 0 |
| AOT/smoke, osx-arm64 | - | CI | CI | CI | CI |

## Proof: contract clause -> test -> observed red under one mutation

Every row is one mutation in one run. Each log is `Q:/repos/ghcp-wt/g0004b-mutation-logs/<id>.red.txt`
(line 1: the exact command; line 2: the single mutation) and `<id>.green.txt` (the restored re-run).
Test names below are copied from the red log. There are 37 mutations: 26 CodecTests runs, 10 HostTests
runs and 1 linux-x64 docker CodecTests run (I6); none combines mutations. The previous 29-log set was
discarded because 20 of its logs were copies of combined runs. The r2 section adds 7 more mutations with
their own logs; the r3 section adds 6 more (50 pairs, 100 files).

The Windows refusal test was renamed to `ANonExeTargetIsRefusedOnWindowsAndRunsOnUnix` in r2; since r3 it
proves the ordered pre-launch policy (not a batch denylist or the r2 suffix allowlist); the r1 logs cited
below keep the old name.

| Area / clause | Green proof (test) | Mutation (log id) | Observed red (from that log) |
|---|---|---|---|
| Precedence: remote over local | `RemoteWinsOverLocal` | `A1-precedence-swap`: `values[0] ?? values[1]` -> `values[1] ?? values[0]` | `failed RemoteWinsOverLocal`, `TheRemoteBodyIsUsedWhateverTheHttpStatus`, `TheRemoteProbeStartsBeforeTheLocalProbeFinishes`, `TenConcurrentFirstRequestsResolveOnce` (4) |
| Precedence: constant `1.104.3` | `EveryProbeFailsGivesTheConstant`, `BothOffGivesTheConstant` | `A2-constant`: `1.104.3` -> `1.104.4` | `failed EveryProbeFailsGivesTheConstant`, `BothOffGivesTheConstant` (2) |
| Remote: body read whatever the status | `TheRemoteBodyIsUsedWhateverTheHttpStatus` | `A3-status-check`: added `if (!response.IsSuccessStatusCode) return null;` | `failed TheRemoteBodyIsUsedWhateverTheHttpStatus` (1) |
| Local: trim each line | `ABannerLineBeforeTheVersionIsSkippedAndTheLineIsTrimmed` | `A4-trim-removed`: `line.Trim()` -> `line` | `failed ABannerLineBeforeTheVersionIsSkippedAndTheLineIsTrimmed` (1) |
| Local: scan every stdout line | `ANonSemverLineIsSkipped` | `A5-first-line-only`: `Split('\n')` -> `Split('\n').Take(1)` | `failed ANonSemverLineIsSkipped`, `ABannerLineBefore...` (2) |
| Remote: 5 s deadline | `TheRemoteDeadlineAtFiveSecondsFallsBackToTheLocalProbe` | `B1-deadline-50s`: 5 s -> 50 s | `failed TheRemoteDeadlineAtFiveSecondsFallsBackToTheLocalProbe` (1) |
| Remote: 1 MiB read cap | `ATwoMebibyteBodyIsReadOnlyUpToTheCap` | `B2-no-read-cap`: loop bound and per-read clamp removed | `failed ATwoMebibyteBodyIsReadOnlyUpToTheCap` (1) |
| Concurrency: probes start together | `TheRemoteProbeStartsBeforeTheLocalProbeFinishes` | `B3-sequential`: remote awaited before local starts | `failed TheRemoteProbeStartsBeforeTheLocalProbeFinishes` (1) |
| Concurrency: one resolution | `TenConcurrentFirstRequestsResolveOnce` | `B4-no-single-flight`: `??=` -> `=` | `failed TenConcurrentFirstRequestsResolveOnce` (1) |
| `editorVersionLocalProbe=false` | `LocalProbeOffKeepsTheRemoteValue` | `B5-local-off-ignored`: `_localProbeEnabled = true` | `failed LocalProbeOffKeepsTheRemoteValue` (1) |
| Windows: no version command | `VersionCommandsAndCandidatesFollowTheOsBranchAndTheInjectedEnvironment`, `ResolutionTakesTheOperatingSystemsLocalProbe` | `C1-windows-code-cmd`: Windows list -> `["code.cmd"]` | both failed (2) |
| Windows: `.cmd` refused | `ABatchFileNameIsRefusedOnWindowsAndRunsOnUnix` | `C2-batch-refusal-off`: Windows rules with `RefuseBatchFiles: false` | `failed ABatchFileNameIsRefusedOnWindowsAndRunsOnUnix` (1) |
| Child killed at the deadline | `AChildThatNeverExitsIsKilledAtTheDeadline` | `C3-no-tree-kill`: removed `KillTree(process)` | `failed AChildThatNeverExitsIsKilledAtTheDeadline` (1) |
| Stdout cap 64 KiB | `StdoutOverSixtyFourKiBIsCapped` | `C4-cap-doubled`: 64 KiB -> 128 KiB | `failed StdoutOverSixtyFourKiBIsCapped` (1) |
| Windows roots incl. `PROGRAMFILES(X86)` | `VersionCommandsAndCandidatesFollowTheOsBranchAndTheInjectedEnvironment` | `C5-drop-x86-root`: root removed | `failed VersionCommandsAndCandidatesFollow...` (1) |
| Header carries the resolved value | `TheTokenExchangeUsageAndChatCarryTheResolvedEditorVersion` | `D1-header-unknown`: `vscode/<resolved>` -> `vscode/unknown` | `failed TheUsageRequestCarriesTheResolvedEditorVersion`, `TheTokenExchange...` (2) |
| Loopback only: fixture has no AUR default | `AStartWithoutAnExplicitEditorUrlResolvesThroughTheGuardAndNeverASocket` | `D2-fixture-aur-default`: env default -> the AUR URL | `failed AStartWithoutAnExplicitEditorUrl...` (guard saw 0 requests) (1) |
| Loopback only: guard classifies the editor host | `TheFixtureEditorUrlHitsTheGuardAndNeverTheNetwork` | `D3-guard-editor-unmapped`: `EditorPaths` emptied | `failed AStartWithout...`, `TheFixtureEditorUrl...`, `TheMockEditorVersionBodyIsUsedWhateverTheHttpStatus`, `TheUsageRequestCarries...` (4) |
| Loopback only: bootstrap seam wired | `AStartWithoutAnExplicitEditorUrlResolvesThroughTheGuardAndNeverASocket` | `D6-bootstrap-editor-unguarded`: editor client factory -> `null` | `failed AStartWithoutAnExplicitEditorUrl...` (1) |
| `check-usage` failure exit 1 | `AnUpstream500ExitsOneWithTheFailurePrefixAndNoSecret` | `D4-failure-exit-0`: `return 1` -> `return 0` | `failed AnUpstream500ExitsOne...` (1) |
| Percent used from used/total | `TheFullFixturePrintsGhcpProxysLinesInOrder` | `E1-percent-wrong-field`: `percentUsed = snapshot.PercentRemaining` | `failed AZeroEntitlementGivesZeroPointZeroPercentUsed`, `PercentagesIgnoreACommaDecimalCurrentCulture`, `TheFullFixturePrints...` (3) |
| Invariant percentages | `PercentagesIgnoreACommaDecimalCurrentCulture` | `E2-culture-sensitive`: `CurrentCulture` | `failed PercentagesIgnoreACommaDecimalCurrentCulture` (1) |
| `toFixed(1)` midpoints | `ToFixedOneMatchesTheProbedJavaScriptStrings` | `E3-rounding`: `ToString("F1")` without `AwayFromZero` | `failed ToFixedOneMatchesTheProbedJavaScriptStrings(1.25, 1·3)` (1) |
| Env URL honoured | `EditorVersionUrlAcceptsOffHttpsAndLoopbackHttpFromEitherSource` | `E4-env-ignored`: env branch disabled | 6 failed, incl. `EditorVersionUrlAccepts...` and all four invalid-env cases |
| User info never printed | `AnInvalidEnvironmentEditorVersionUrlExitsTwoNamingTheVariable` | `E5-user-info-echoed`: message appends the raw value | 4 failed, all `AnInvalidEnvironment...` cases |
| Secrets | `AnUpstream500ExitsOneWithTheFailurePrefixAndNoSecret` | `F1-token-logged`: failure message logs `origin.Token` | `failed AnUpstream500ExitsOne...` (1) |
| Device flow persists | `DeviceFlowPersistsTheCredential` | `F2-no-persist`: `SaveAccountAsync` removed | `failed DeviceFlowPersistsTheCredential`, `NoCredentialOrUser401RunsDeviceFlowAndPersists` (2) |
| Invalid `accountRouting` exits 1 | `AnInvalidAccountRoutingExitsOne` | `F3-account-routing-warns`: hard-fail validation removed (0004 file) | `failed AnInvalidAccountRoutingExitsOne`, `AuthRefusesInvalidAccountRoutingAndFileBaseUrls` (2) |
| Header: value injected, not captured early | `TheTokenExchangeUsageAndChatCarryTheResolvedEditorVersion` | `G1-value-before-resolution`: `UpstreamDispatcher(..., "1.104.3")` | `failed TheTokenExchange...` (1) |
| `package.json` candidate order | `PackageJsonCandidatesAreReadInOrder` | `G2-candidate-order`: candidates reversed | `failed PackageJsonCandidatesAreReadInOrder` (1) |
| Windows batch name normalization | `ABatchFileNameIsRefusedOnWindowsAndRunsOnUnix` (trailing dot, trailing space, upper case, `::$DATA`) | `I1-batch-normalization-removed`: `Path.GetExtension(path)` on the raw path | `failed ABatchFileNameIsRefusedOnWindowsAndRunsOnUnix` (1) |
| `check-usage` sends the resolved version | `TheUsageRequestCarriesTheResolvedEditorVersion` | `I2-check-usage-constant`: dispatcher gets `"1.104.3"` | `failed TheUsageRequestCarriesTheResolvedEditorVersion` (1) |
| Process-tree kill | `AChildThatNeverExitsIsKilledAtTheDeadline` | `I3-parent-only-kill`: `entireProcessTree: false` | `failed AChildThatNeverExitsIsKilledAtTheDeadline` (1) |
| Real non-zero exit code | `ARealChildExitCodeIsReported` | `I4-exit-code-zero`: result exit code -> `0` | `failed ARealChildExitCodeIsReported` (1) |
| Invalid usage body exits 1 | `AnInvalidUsageBodyExitsOneWithoutPrintingQuotas` | `I5-invalid-body-exit-zero`: parse failure `return 1` -> `0` | `failed AnInvalidUsageBodyExitsOneWithoutPrintingQuotas` (1) |
| Unix PATH execute bit | `ThePathSearchRequiresTheExecuteBitOnUnixAndOnlyARealImageOnWindows` (linux-x64 docker) | `I6-no-execute-bit`: execute-bit check removed | `failed ThePathSearchRequiresTheExecuteBitOnUnixAndOnlyARealImageOnWindows` (1), 233/233 green after restore |
| Non-ASCII `package.json` version skipped | `APackageJsonVersionWithANonAsciiCharacterIsSkipped` | `I7-non-ascii-accepted`: control-character check only | `failed APackageJsonVersionWithANonAsciiCharacterIsSkipped("1·2·3é")` and `("1·2·3 ")` (2) |

## Smoke (published AOT binary, win-x64, 20 checks)

```text
PASS chat-non-stream /chat/completions (status 200, 457 bytes)
PASS chat-stream /chat/completions (status 200, 49301 bytes, [DONE] true)
PASS chat-non-stream /v1/chat/completions (status 200, 457 bytes)
PASS chat-stream /v1/chat/completions (status 200, 49301 bytes, [DONE] true)
PASS upstream-500 passthrough
PASS upstream-429 passthrough
PASS refused-upstream 500 error
PASS rejected-token-exchange exit (exit 1, token leaked false)
PASS non-loopback bind warning (exit 1)
PASS auth device-flow pending,token (exit 0, dpapi:v1: true)
PASS start from store chat S1 (status 200, 457 bytes)
PASS revokeCopilotTokens replay S1 (status 200, exchanges 2)
PASS import-ghc-proxy fixture (exit 0, sourceUnchanged=true)
PASS Goal 0004 BOM config, operator routes and banner
PASS Goal 0004 config hard failures (accountRouting exit 1; gheDomain exit 1)
PASS Goal 0004 env proxy and NO_PROXY
PASS Goal 0004 held S2 graceful drain (CTRL_BREAK; S2 [DONE]; exit 0)
PASS Goal 0004b editor version from the mock (exchange and chat carry vscode/1.999.888)
PASS Goal 0004b editor version from the local probe (chat carries vscode/9.8.7)
PASS Goal 0004b check-usage prints the quota lines (exit 0, 6 quota lines, usage carries vscode/1.999.888)
SMOKE: PASS (20 checks)
```

The 0004b cases run on the mock's `GET /__mock/editor-version` (`pkgver=1.999.888`) and on an injected
`LOCALAPPDATA` (`{"version":"9.8.7"}`) or a `0755` `code` script on an injected `PATH`. Every ghcp
process the smoke starts carries `GHCP_EDITOR_VERSION_URL=off` unless the case probes the mock.

## Dated probes (2026-12-16, this host)

- **Node v26.15.0 vs Bun 1.4.5, ghc-proxy's exact `execFile` calls** (`ghcp-editor-probe.mjs`):
  Node: `code.cmd` EINVAL, `code-insiders.cmd` EINVAL, `code` ENOENT. Bun: the same first two EINVAL,
  `code` -> `1.149.1`. This re-confirms the operator decision that ghcp's Windows command list is empty.
- **VS Code 1.149.1 install layout**: `where code` -> `C:\Program Files\Microsoft VS Code\bin\code`;
  the install has no `resources\app\package.json`, and the package.json lives under
  `C:\Program Files\Microsoft VS Code\b26542a094\resources\app\package.json`. That `<commit>` path is
  outside ghc-proxy's candidate list, which the goal keeps unchanged (out of scope); on this host the
  package.json probe therefore yields nothing and the remote probe or the constant wins, as intended.
- **`toFixed(1)` vs `ToString("F1")`**: a net11.0 console with `InvariantGlobalization=true` gave
  `1.25 -> "1.2"`, `0.05 -> "0.1"`, `0.15 -> "0.1"`, `0.35 -> "0.3"`, `2.45 -> "2.5"`,
  `99.95 -> "100.0"`, `0.25 -> "0.2"`. JavaScript gives `"1.3"` and `"0.3"` for the two midpoints, so
  `CheckUsageReport.ToFixed1` rounds the double half away from zero first; all six probed inputs match.
- **Invariant globalization**: `CultureInfo.GetCultureInfo("de-DE")` throws `CultureNotFoundException`
  in this repo (Directory.Build.props sets `InvariantGlobalization=true`), so the culture test uses a
  comma-decimal `NumberFormatInfo` clone of the invariant culture when de-DE is unavailable.
- **Windows name normalization**: r2's review probed eight more spellings of a real `fake.cmd` through
  `CreateProcess` (`\t`, `\n`, `\r`, `\v`, U+00A0, `"`, `.cmd .\t`, and `.exe::$DATA`); every one started under
  the r1 denylist, because Win32 drops those trailing characters before it reaches the batch launcher. The r2 fix
  was an allowlist on the literal `.exe` suffix; r3 replaced that allowlist with the ordered pre-launch policy
  above, and `ANonExeTargetIsRefusedOnWindowsAndRunsOnUnix` covers each of those inputs plus
  `.cmd`/`.bat`/`.com`, no extension and `::$DATA`.

## Design-doc edits

- `parity-matrix.md`: the `noninteractive-start` delta extended to `check-usage`; new delta
  `usage-plain-lines` (plain stdout lines instead of `consola.box`, bytes `none`).
- `slice-map.md`: `Platform` launcher/probe descriptions (Unix execute bit and PATH resolution; Windows
  validated fully qualified regular `.exe` path with no PATH search and `ArgumentList` only),
  `CopilotRequestHeaders` (`EditorVersionResolver`), `UsageStatus` (`CopilotUsageClient`) and the
  `CheckUsageCommand` dependency row.
- `.harness/slice-dependencies.txt`: `CheckUsageCommand -> {GhcpConfiguration, GitHubTokenStore,
  GitHubDeviceFlow, StartCommand, UpstreamProxyFromEnv, UsageStatus}` and
  `CopilotRequestHeaders -> GhcpConfiguration`.
- `harness-and-ci.md`: "0004b smoke and mock coverage" (mock endpoint, `editorVersionStatus`, the
  `editorVersion` capture field, the three cases; the check-usage case asserts its own header) and the
  `TESTINGPLATFORM_TELEMETRY_OPTOUT=1` workflow/test-harness environment row.
- `security.md`: `editorVersionUrl` acceptance, exit-2/resilient handling, the no-echo rule, and the
  printable-ASCII `package.json` value rule.
- `docs/design.md` and the goal file: status `Ready (implemented on feat/0004b; done on merge with PR CI green)`;
  the goal's platform, loopback and ASCII clauses state the implemented behavior.

## Implementation decisions the accepted plan left open

1. **Blank line in `check-usage` output.** ghc-proxy's box string has an empty line between
   `Quota resets:` and `Quotas:`; the contract says "the content is the same", so the plain output keeps
   that empty line. The "Output lines" list names the non-blank lines.
2. **"Any failure prints `Failed to fetch Copilot usage: ...` and exits 1"** is scoped to the usage
   fetch and parse block (ghc-proxy's `try/catch` around `getCopilotUsage`). Config and origin failures
   keep 0004's conventions: invalid file keys exit 1 with `ghcp: ...`, usage errors (including the
   non-interactive origin) exit 2. The contract's own rows require exit 2 there.
3. **`editorVersionUrl` validation.** A query is allowed because the default AUR URL carries
   `?h=visual-studio-code-bin`; user info and fragments are rejected. An invalid env value exits 2
   naming `GHCP_EDITOR_VERSION_URL`; an invalid file value warns and keeps the default, like other
   resilient keys. No message repeats the value, so user info cannot leak.
4. **Stdout cap unit.** `ChildProcessRunner` caps the decoded stdout at 64 Ki characters; the probe's
   output (`code --version`, PKGBUILD) is ASCII, so this equals 64 KiB for every realistic input.
5. **Non-zero exit code contributes no version**, matching `execFile`'s rejection (the resolver checks
   `ExitCode == 0` before parsing).
6. **`check-usage` lines are LF-terminated on every OS** so the exact-line tests and smoke compare the
   same bytes on Windows, Linux and macOS.
7. **`check-usage` has no flags.** ghc-proxy's command has none; unknown arguments are parse errors and
   go through `GhcpCli`'s exit 2.
8. **HostTests environment default.** `TestHostEnvironment` copies the caller's dictionary and adds
   `GHCP_EDITOR_VERSION_URL = <fixture mock>` when absent; a case that must not probe sets `off`. The
   Bootstrap editor and GitHub clients take the test's handler factory through an optional
   `StartCommand.RunAsync` parameter, so a guard can fail any unexpected host before a socket opens.

## Residual risks and limits

- **macOS was not executed on this host.** The JIT/AOT tests and smoke run in CI on osx-arm64. Linux
  x64 ran locally in the SDK container as a non-root user (r3: CodecTests 246/246; HostTests 155/155).
  One combined-container HostTests run first hit a 10s timeout in
  `SecretHygieneTests.FullLifecycleNeverLogsTokensAndConsoleOnlyPrintsWithShowToken`; the standalone
  HostTests re-run passed 155/155.
- **A load-sensitive 0004 HostTests flake.** `EnvProxyTests.UserInfoReachesTheStubAsBasicProxyAuthorization`
  failed four times while sibling worktrees ran their own gates/publishes on this host; the same test
  then passed 5/5 alone and the full HostTests suite passed 8 consecutive runs on an idle host. It is
  0004's real-proxy stub test; this round does not modify it.
- **The 0004 Windows smoke ACL defect** seen in CI (`Repaired overly permissive Windows ACL ...` on
  stdout) is 0004's and is fixed in the 0004 fix round; all three 0004b smoke cases passed on both
  Windows jobs.
- The `mut/0004b` CI mutation branch is not created because the implement stage does not push. The
  Windows-only platform mutations (C1, C2, C5) are proven on win-x64; I6 is proven on linux-x64; the
  macOS branch is covered by the same tests in CI.
- The real AUR fetch and a real VS Code install are external manual checks, never required or in CI.
- The `toFixed` implementation matches the six probed inputs and JS semantics for non-negative values;
  quota values are small and non-negative, and JS `toFixed`'s exponent switch at 1e21 is not replicated.
- On Unix, `IExternalProcessLauncher.RunAsync` resolves bare names against `PATH` without `PATHEXT`
  expansion. On Windows it never searches `PATH` and accepts only a fully qualified existing regular
  `.exe` drive path with no command-metacharacter/control character, trailing dot/space or stream
  colon, so a `.cmd`/`.bat`/`.com`/extensionless/ADS spelling never reaches `Process.Start`.
- A `package.json` value is used verbatim when it is printable ASCII, not semver-checked, matching
  ghc-proxy; only command stdout is semver-filtered.
