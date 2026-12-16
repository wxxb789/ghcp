# Goal 0004b evidence - editor version header and `check-usage`

Branch: `feat/0004b-editor-version-check-usage`, stacked on the unmerged 0004 branch (base `973b4ae`).
Implementation host: Windows 11 (`win-x64`), .NET SDK 11.0.101; Node v26.15.0 and Bun 1.4.5 present.
Because the PR CI run on the final pushed head does not exist in the implement stage (no push), the
contract file and `docs/design.md` stay `Ready (implemented ...; done on merge with PR CI green)`.

## Scope decisions

- **Editor-client trust is deferred to 0004c.** `extraCaCertsPath` trust on the editor-version client and
  its proof rows are not implemented here; the client uses the same primary handler and
  `UpstreamProxyMode` as the other named clients, and 0004c adds the trust anchors to that handler.
  Rows: `Remote - extraCaCertsPath` and the 0004c portion of `docs/design/security.md` - **deferred to 0004c**.
- Everything else in the contract is implemented.

## Commands and results

| Check | Command | Exit | Result |
|---|---|---|---|
| Build | `env -u CI NuGetAudit=false dotnet build Ghcp.slnx -c Release` | 0 | 0 warnings, 0 errors |
| JIT CodecTests | `env -u CI NuGetAudit=false dotnet test tests/Ghcp.CodecTests -c Release` | 0 | 229 tests, 0 failed |
| JIT HostTests | `env -u CI NuGetAudit=false dotnet test tests/Ghcp.HostTests -c Release` | 0 | 135 tests, 0 failed |
| Format | `env -u CI NuGetAudit=false dotnet format Ghcp.slnx --verify-no-changes` | 0 | no changes |
| Full gate | `env -u CI NuGetAudit=false dotnet fsi build.fsx gate --json` | 0 | `ok: true`, 16/16 checks PASS |
| Smoke | `env -u CI NuGetAudit=false dotnet fsi build.fsx smoke --no-publish` | 0 | 20 checks PASS |

`CI` is unset only for the local harness compile (this host lacks the pinned .NET 10 SDK and exports
`CI=true`); `NuGetAudit=false` is only in the process environment. No repo file sets either.

## Gate (`gate --json`, exit 0, `ok: true`)

```text
PASS build            Release, warnaserror, locked restore
PASS format           no formatting changes
PASS harness-compile  harness compiled for net10.0 (SDK 11.0.101; pinned .NET 10 SDK absent)
PASS loc-guard        0 findings, 255 source files
PASS naming-guard     0 findings, 224 C# files
PASS platform-guard   0 findings
PASS slice-deps-guard 0 findings
PASS workflow-guard   0 findings
PASS filetype-guard   0 findings
PASS lockfile-guard   0 findings
PASS secret-log-guard 0 findings
PASS secrets          no leaks
PASS self-test        87 guard cases
PASS test             codec: 229 tests, 0 failed; host: 135 tests, 0 failed
PASS test-aot         JIT 229/0 failed; AOT 229/0 failed (30.78 MB) -> equal counts
PASS smoke            20 smoke checks
```

JIT/AOT CodecTests counts are equal (229). `build` is `warnaserror`, so there is no IL2xxx/IL3xxx
warning; no package was added (`Directory.Packages.props` unchanged).

## JIT/AOT counts per RID

| Runner | RID | Codec tests | Failed | Host tests | Failed |
|---|---|---|---|---|---|
| JIT | win-x64 | 229 | 0 | 135 | 0 |
| NativeAOT | win-x64 | 229 | 0 (binary 30.78 MB) | - (HostTests is JIT only by design) | - |
| linux-x64 JIT | linux-x64 | not run locally: see residual risks | - | - | - |
| linux-x64 AOT, osx-arm64 JIT/AOT/smoke | - | CI | CI | CI | CI |

## Proof: contract clause -> test -> observed red under mutation

Each row's red and green runs are saved under `Q:/repos/ghcp-wt/g0004b-mutation-logs/`: `<id>.txt`
starts with the exact command and mutation, then the raw run; `<id>.green.txt` is the restored green
re-run. Test names are copied from those logs.

| Area / clause | Green proof (test) | Mutation (log id) | Observed red |
|---|---|---|---|
| Precedence: remote over local | `EditorVersionResolverTests.RemoteWinsOverLocal` | `A1-precedence-swap`: `values[0] ?? values[1]` -> `values[1] ?? values[0]` | `failed RemoteWinsOverLocal` (also `TheRemoteProbeStartsBeforeTheLocalProbeFinishes`, `TenConcurrentFirstRequestsResolveOnce`) |
| Precedence: constant `1.104.3` | `EveryProbeFailsGivesTheConstant`, `BothOffGivesTheConstant` | `A2-constant`: `FallbackEditorVersion` `1.104.3` -> `1.104.4` | both failed |
| Remote: body read whatever the status | `TheRemoteBodyIsUsedWhateverTheHttpStatus`, `EditorVersionHeaderTests.TheMockEditorVersionBodyIsUsedWhateverTheHttpStatus` | `A3-status-check`: added `if (!response.IsSuccessStatusCode) return null;` | `failed TheRemoteBodyIsUsedWhateverTheHttpStatus` |
| Local: trim each line | `ABannerLineBeforeTheVersionIsSkippedAndTheLineIsTrimmed` | `A4-trim-removed`: `line.Trim()` -> `line` | `failed ABannerLineBeforeTheVersionIsSkippedAndTheLineIsTrimmed` |
| Local: scan every stdout line | `ANonSemverLineIsSkipped` | `A5-first-line-only`: `Split('\n')` -> `Split('\n').Take(1)` | `failed ANonSemverLineIsSkipped` |
| Remote: 5 s deadline | `TheRemoteDeadlineAtFiveSecondsFallsBackToTheLocalProbe` | `B1-deadline-50s`: `RemoteDeadline` 5 s -> 50 s | `failed ... (10s 009ms)` |
| Remote: 1 MiB read cap | `ATwoMebibyteBodyIsReadOnlyUpToTheCap` | `B2-no-read-cap`: loop bound `maximumBytes * 1024`, per-read clamp `buffer.Length` | `failed ATwoMebibyteBodyIsReadOnlyUpToTheCap` |
| Concurrency: probes start together | `TheRemoteProbeStartsBeforeTheLocalProbeFinishes` | `B3-sequential`: `await remote; await local;` (local starts after remote) | `failed ... (10s 008ms)` |
| Concurrency: one resolution | `TenConcurrentFirstRequestsResolveOnce` | `B4-no-single-flight`: start `ResolveCoreAsync` on every call | `failed TenConcurrentFirstRequestsResolveOnce` |
| `editorVersionLocalProbe=false` | `LocalProbeOffKeepsTheRemoteValue` | `B5-local-off-ignored`: `_localProbeEnabled = true` | `failed LocalProbeOffKeepsTheRemoteValue` |
| Windows: no version command | `EditorInstallProbeTests.VersionCommands...`, `EditorVersionPlatformTests.ResolutionTakesTheOperatingSystemsLocalProbe` | `C1-windows-code-cmd`: Windows `VersionCommands` -> `["code.cmd"]` | both failed on win-x64 |
| Windows: `.cmd` refused | `ABatchFileNameIsRefusedOnWindowsAndRunsOnUnix` | `C2-batch-refusal-off`: Windows launcher `refuseBatchFiles: false` | `failed ABatchFileNameIsRefusedOnWindowsAndRunsOnUnix` |
| Child killed at the deadline | `AChildThatNeverExitsIsKilledAtTheDeadline` | `C3-no-tree-kill`: removed `KillTree(process)` | `failed ... (11s 029ms)` |
| Stdout cap 64 KiB | `StdoutOverSixtyFourKiBIsCapped` | `C4-cap-doubled`: `MaximumStdoutBytes` 64 KiB -> 128 KiB | `failed StdoutOverSixtyFourKiBIsCapped` |
| Windows roots incl. `PROGRAMFILES(X86)` | `EditorInstallProbeTests` candidate list | `C5-drop-x86-root`: removed the `PROGRAMFILES(X86)` root | `failed VersionCommandsAndCandidatesFollowTheOsBranchAndTheInjectedEnvironment` |
| Header carries the resolved value | `EditorVersionHeaderTests.TheTokenExchangeUsageAndChatCarryTheResolvedEditorVersion` | `D1-header-unknown`: `"vscode/" + editorVersion` -> `"vscode/unknown"` | `failed TheTokenExchange...` |
| Header: value injected, not captured early | same header test | `G1-value-before-resolution`: `UpstreamDispatcher(..., "1.104.3")` | `failed TheTokenExchange...` |
| Loopback only: fixture URL | `TheFixtureEditorUrlHitsTheGuardAndNeverTheNetwork` | `D2-fixture-aur-default`: fixture URL -> the AUR default | `failed TheFixtureEditorUrl...` |
| Loopback only: guard on the editor client | same loopback test | `D3-guard-editor-unmapped`: `EditorPaths` emptied | `failed TheFixtureEditorUrl...` |
| `check-usage` failure exit 1 | `CheckUsageCommandTests.AnUpstream500ExitsOneWithTheFailurePrefixAndNoSecret` | `D4-failure-exit-0`: `return 1` -> `return 0` | `failed AnUpstream500...` |
| Percent used from used/total | `CheckUsageReportTests.TheFullFixturePrintsGhcpProxysLinesInOrder` | `E1-percent-wrong-field`: `percentUsed = snapshot.PercentRemaining` | `failed TheFullFixture...`, `AZeroEntitlement...` |
| Invariant percentages | `CheckUsageReportTests.PercentagesIgnoreACommaDecimalCurrentCulture` | `E2-culture-sensitive`: `ToString("F1", CurrentCulture)` | `failed PercentagesIgnoreACommaDecimalCurrentCulture` |
| `toFixed(1)` midpoints | `ToFixedOneMatchesTheProbedJavaScriptStrings` | `E3-rounding`: `ToString("F1")` without `AwayFromZero` | `failed ToFixedOneMatches...(1.25, 1.3)` only |
| Env URL honoured | `GhcpOptionsResolverTests.EditorVersionUrlAcceptsOffHttpsAndLoopbackHttpFromEitherSource` | `E4-env-ignored`: env branch `&& false` | `failed EditorVersionUrlAccepts...`, `EditorVersionUrlAndProbeFollowTheirSources`, the four invalid-env cases |
| User info never printed | `AnInvalidEnvironmentEditorVersionUrlExitsTwoNamingTheVariable` | `E5-user-info-echoed`: message appends the raw value | all four `failed AnInvalidEnvironment...` |
| Secrets | `AnUpstream500ExitsOneWithTheFailurePrefixAndNoSecret` | `F1-token-logged`: failure message logs `origin.Token` | `failed AnUpstream500...` (token found) |
| Device flow persists | `CheckUsageCommandTests.DeviceFlowPersistsTheCredential` | `F2-no-persist`: removed `SaveAccountAsync` | `failed DeviceFlowPersistsTheCredential` |
| Invalid `accountRouting` exits 1 | `CheckUsageCommandTests.AnInvalidAccountRoutingExitsOne` | `F3-account-routing-warns`: removed the hard-fail validation | `failed AnInvalidAccountRoutingExitsOne` |
| `package.json` candidate order | `EditorVersionResolverTests.PackageJsonCandidatesAreReadInOrder` | `G2-candidate-order`: candidates reversed | `failed PackageJsonCandidatesAreReadInOrder` |

29 mutations, 29 red logs and 29 restored green logs. Two mutations (`D2`, `D3`) target the same test
and were run one at a time to attribute the failure; `C3`/`B1`/`B3` are `[Timeout(10_000)]` failures, so
their red runs take 10-11 s.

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
PASS Goal 0004 BOM config, operator routes and banner (one config warning, operator routes OK, TCP connected after banner)
PASS Goal 0004 config hard failures (accountRouting exit 1; gheDomain exit 1)
PASS Goal 0004 env proxy and NO_PROXY (S1 200 via the stub / 0 entries with NO_PROXY)
PASS Goal 0004 held S2 graceful drain (CTRL_BREAK; S2 [DONE]; exit 0)
PASS Goal 0004b editor version from the mock (exchange and chat carry vscode/1.999.888)
PASS Goal 0004b editor version from the local probe (chat carries vscode/9.8.7)
PASS Goal 0004b check-usage prints the quota lines (exit 0, 6 quota lines)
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

## Design-doc edits

- `parity-matrix.md`: the `noninteractive-start` delta extended to `check-usage`; new delta
  `usage-plain-lines` (plain stdout lines instead of `consola.box`, bytes `none`).
- `slice-map.md`: `Platform` launcher/probe descriptions, `CopilotRequestHeaders` (`EditorVersionResolver`),
  `UsageStatus` (`CopilotUsageClient`) and the `CheckUsageCommand` dependency row.
- `.harness/slice-dependencies.txt`: `CheckUsageCommand -> {GhcpConfiguration, GitHubTokenStore,
  GitHubDeviceFlow, StartCommand, UpstreamProxyFromEnv, UsageStatus}` and
  `CopilotRequestHeaders -> GhcpConfiguration`.
- `harness-and-ci.md`: "0004b smoke and mock coverage" (mock endpoint, `editorVersionStatus`, the
  `editorVersion` capture field, the three cases).
- `security.md`: `editorVersionUrl` acceptance, exit-2/resilient handling and the no-echo rule.
- `docs/design.md` and the goal file: status `Ready (implemented on feat/0004b; done on merge with PR CI green)`.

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

## Residual risks and limits

- **Linux/macOS were not executed on this host.** The Docker SDK 11 image cannot reach nuget.org
  (TLS handshake failure) and the Windows package cache lacks the linux-x64 ASP.NET/ILCompiler runtime
  packs; a local Linux run would need a reachable feed. The JIT/AOT tests and smoke run in CI on
  linux-x64 and osx-arm64. This is the same limit as 0004.
- **The `mut/0004b` CI mutation branch is not created** because the implement stage does not push. The
  Windows-only platform mutations (`C1`, `C2`, `C5`) are proven on win-x64; their Unix counterparts are
  covered by the green Unix tests in CI, and the goal's temporary-branch run remains for the merge step.
- The real AUR fetch and a real VS Code install are external manual checks, never required or in CI.
- The `toFixed` implementation matches the six probed inputs and JS semantics for non-negative values;
  quota values are small and non-negative, and JS `toFixed`'s exponent switch at 1e21 is not replicated.
- `IExternalProcessLauncher.RunAsync` resolves bare names against `PATH` without `PATHEXT` expansion.
  That is sufficient because Windows runs no version command; an absolute `.cmd`/`.bat` is refused.
- A `package.json` value is used verbatim (non-empty string, no control characters), not semver-checked,
  matching ghc-proxy; only command stdout is semver-filtered.
