# Goal 0004b evidence - editor version header and `check-usage`

Branch: `feat/0004b-editor-version-check-usage`, local merge commit
`3a67088b9372bcbbba5644bd8185126e860c0829` (merges `origin/main` `73a0fd6` into the 0004b lane).
Implementation host: Windows 11 (`win-x64`), .NET SDK 11.0.101; Node v26.15.0 and Bun 1.4.5 present.
Linux x64 was also run locally in `mcr.microsoft.com/dotnet/sdk:11.0` as a non-root user (below).

## Scope decisions

- **Editor-client trust is deferred to 0004c.** `extraCaCertsPath` trust on the editor-version client and
  its proof rows are not implemented here; the client uses the same primary handler and
  `UpstreamProxyMode` as the other named clients, and 0004c adds the trust anchors to that handler.
  Rows: `Remote - extraCaCertsPath` and the 0004c portion of `docs/design/security.md` - **deferred to 0004c**.
- Everything else in the contract is implemented.

## Fix rounds r1-r3 (accepted dispositions)

- **r1 P0-1 loopback only:** `HostFixture` no longer writes process env; every `TestHostEnvironment`
  defaults `GHCP_EDITOR_VERSION_URL` to the fixture mock (a case that must not probe sets `off`);
  `StartCommand.RunAsync` takes `bootstrapPrimaryHandlerFactory` and wires it into the editor-version
  and GitHub bootstrap clients; `AStartWithoutAnExplicitEditorUrlResolvesThroughTheGuardAndNeverASocket`
  starts with a bare env and a `MockBaseGuard`. A test-wide recording probe (temporary, not committed)
  showed zero non-loopback requests over the whole HostTests suite after the fix; before it, the same
  probe recorded three real `editor.api.test` GETs from the `ConfigCommandTests` helper.
- **r1 P1-1 mutation logs:** all previous grouped logs were deleted; each mutation is one run with one
  red and one green log in the canonical layout below.
- **r1 P1-3 / P2-1 / P2-2 / P2-3 / P2-5:** `check-usage` header capture, grandchild tree kill,
  real non-zero child exit, invalid usage body exit, and non-ASCII `package.json` skipping each have
  a dedicated test and a mutation row below.
- **r1 P2-4 Unix PATH execute bit:** `ChildProcessRunner` keeps Unix `PATH` resolution with the
  execute-bit requirement; I6 runs in the linux-x64 SDK container as non-root.
- **r1 P2-6 global process state:** the `HostFixture` static constructor is gone (part of P0-1);
  `SetEnvironmentVariable` has no source occurrence under `tests/`.
- **r2 P1-A batch refusal:** the r2 `.exe` suffix allowlist and `ChildProcessRules.cs` were deleted
  in r3. The r2 mutation ids `P1A-denylist-reverted`, `P1A-com-allowed`, `P1A-ads-allowed`,
  `P1A-extensionless-allowed` and `P1A-case-sensitive-suffix` target that deleted code and are
  superseded by the r3 pre-launch policy and its `R3*` rows; their old external logs are not cited.
  Likewise `C2-batch-refusal-off` and `I1-batch-normalization-removed` target the deleted batch
  denylist/normalization path and are superseded by `R3A`-`R3D`; no log pair is kept for them.
- **r2 P2-A bootstrap GitHub half:** `AStoredTokenStartSendsItsIdentityCheckThroughTheBootstrapHandler`
  proves a `null` GitHub bootstrap handler cannot pass (`P2A-github-handler-null`).
- **r2 P3-A telemetry opt-out:** `.harness/DotNet.fs` and `.github/workflows/ci.yml` set
  `TESTINGPLATFORM_TELEMETRY_OPTOUT=1`; `P3A-harness-optout-removed` proves the harness self-test
  fails when the `DotNet.environment` row is removed.
- **r3 pre-launch policy:** Windows `IExternalProcessLauncher.RunAsync` validates in order:
  (a) no `"`, no character `< 0x20`, no U+007F, and no `%`, `^`, `&`, `|`, `<` or `>`;
  (b) `Path.IsPathFullyQualified` and a drive-qualified path outside UNC/`\\?\`/`\\.\`/root-relative
  names; (c) `File.Exists` (a regular file, not a directory), extension `.exe` ordinal-ignore-case,
  no trailing dot/space and no `:` after the drive letter; (d) `UseShellExecute=false` and arguments
  only in `ProcessStartInfo.ArgumentList`. Every refusal is the existing
  `ArgumentException("refusing to start a target that is not a literal .exe on Windows", "fileName")`
  and happens before `Process.Start`. Windows never resolves bare names on `PATH`;
  `WindowsExternalProcessLauncher` no longer takes `IPlatformEnvironment`. `ChildProcessRunner` keeps
  Unix `PATH` resolution with the execute bit (`RunFromPathAsync`) and owns the shared
  `BuildStartInfo`/`RunAsync` (`ArgumentList`, no shell). Six tests were added and the old PATH test
  is renamed `BareNamesAreResolvedOnlyOnUnixAndWindowsRequireAFullyQualifiedPath`. The trailing
  dot/space and post-drive colon guards are defense-in-depth (`Path.GetExtension`/`File.Exists`
  already refuse those spellings), so mutating only those lines stays green and is not claimed.

## Mutation proofs

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| `A1-precedence-swap` | `src/Ghcp/Features/CopilotRequestHeaders/EditorVersionResolver.cs:91` precedence swapped (`values[1] ?? values[0]`) | `Ghcp.CodecTests.EditorVersionResolverTests.RemoteWinsOverLocal` | [red](0004b-editor-version-check-usage/mutations/A1-precedence-swap.red.txt) | [green](0004b-editor-version-check-usage/mutations/A1-precedence-swap.green.txt) | red |
| `A2-constant` | `src/Ghcp/Features/CopilotRequestHeaders/CopilotHeaders.cs:8` fallback constant `1.104.3` -> `1.104.4` | `Ghcp.CodecTests.EditorVersionResolverTests.EveryProbeFailsGivesTheConstant` | [red](0004b-editor-version-check-usage/mutations/A2-constant.red.txt) | [green](0004b-editor-version-check-usage/mutations/A2-constant.green.txt) | red |
| `A3-status-check` | `src/Ghcp/Features/CopilotRequestHeaders/EditorVersionResolver.cs:106` added `if (!response.IsSuccessStatusCode) return null;` | `Ghcp.CodecTests.EditorVersionResolverTests.TheRemoteBodyIsUsedWhateverTheHttpStatus` | [red](0004b-editor-version-check-usage/mutations/A3-status-check.red.txt) | [green](0004b-editor-version-check-usage/mutations/A3-status-check.green.txt) | red |
| `A4-trim-removed` | `src/Ghcp/Features/CopilotRequestHeaders/EditorVersionResolver.cs:75` `line.Trim()` -> `line` | `Ghcp.CodecTests.EditorVersionResolverTests.ABannerLineBeforeTheVersionIsSkippedAndTheLineIsTrimmed` | [red](0004b-editor-version-check-usage/mutations/A4-trim-removed.red.txt) | [green](0004b-editor-version-check-usage/mutations/A4-trim-removed.green.txt) | red |
| `A5-first-line-only` | `src/Ghcp/Features/CopilotRequestHeaders/EditorVersionResolver.cs:73` `Split('\n')` -> `Split('\n').Take(1)` | `Ghcp.CodecTests.EditorVersionResolverTests.ANonSemverLineIsSkipped` | [red](0004b-editor-version-check-usage/mutations/A5-first-line-only.red.txt) | [green](0004b-editor-version-check-usage/mutations/A5-first-line-only.green.txt) | red |
| `B1-deadline-50s` | `src/Ghcp/Features/CopilotRequestHeaders/EditorVersionResolver.cs:18` remote deadline 5 s -> 50 s | `Ghcp.CodecTests.EditorVersionResolverTests.TheRemoteDeadlineAtFiveSecondsFallsBackToTheLocalProbe` | [red](0004b-editor-version-check-usage/mutations/B1-deadline-50s.red.txt) | [green](0004b-editor-version-check-usage/mutations/B1-deadline-50s.green.txt) | red |
| `B2-no-read-cap` | `src/Ghcp/Features/CopilotRequestHeaders/EditorVersionResolver.cs:107` read cap `MaximumRemoteBodyBytes` -> `MaximumRemoteBodyBytes + 1` | `Ghcp.CodecTests.EditorVersionResolverTests.ATwoMebibyteBodyIsReadOnlyUpToTheCap` | [red](0004b-editor-version-check-usage/mutations/B2-no-read-cap.red.txt) | [green](0004b-editor-version-check-usage/mutations/B2-no-read-cap.green.txt) | red |
| `B3-sequential` | `src/Ghcp/Features/CopilotRequestHeaders/EditorVersionResolver.cs:88` local probe waits for the remote probe before starting | `Ghcp.CodecTests.EditorVersionResolverTests.TheRemoteProbeStartsBeforeTheLocalProbeFinishes` | [red](0004b-editor-version-check-usage/mutations/B3-sequential.red.txt) | [green](0004b-editor-version-check-usage/mutations/B3-sequential.green.txt) | red |
| `B4-no-single-flight` | `src/Ghcp/Features/CopilotRequestHeaders/EditorVersionResolver.cs:61` `_resolution ??=` -> `_resolution =` | `Ghcp.CodecTests.EditorVersionResolverTests.TenConcurrentFirstRequestsResolveOnce` | [red](0004b-editor-version-check-usage/mutations/B4-no-single-flight.red.txt) | [green](0004b-editor-version-check-usage/mutations/B4-no-single-flight.green.txt) | red |
| `B5-local-off-ignored` | `src/Ghcp/Features/CopilotRequestHeaders/EditorVersionResolver.cs:49` `_localProbeEnabled = localProbeEnabled` -> `true` | `Ghcp.CodecTests.EditorVersionResolverTests.LocalProbeOffKeepsTheRemoteValue` | [red](0004b-editor-version-check-usage/mutations/B5-local-off-ignored.red.txt) | [green](0004b-editor-version-check-usage/mutations/B5-local-off-ignored.green.txt) | red |
| `C1-windows-code-cmd` | `src/Ghcp/Platform/Windows/WindowsEditorInstallProbe.cs:16` Windows version commands `[]` -> `["code.cmd"]` | `Ghcp.CodecTests.Platform.EditorInstallProbeTests.VersionCommandsAndCandidatesFollowTheOsBranchAndTheInjectedEnvironment` | [red](0004b-editor-version-check-usage/mutations/C1-windows-code-cmd.red.txt) | [green](0004b-editor-version-check-usage/mutations/C1-windows-code-cmd.green.txt) | red |
| `C1-drains-outside-deadline` | `src/Ghcp/Platform/ChildProcessRunner.cs:87` `.WaitAsync(linked.Token)` -> `.WaitAsync(CancellationToken.None)` | `Ghcp.CodecTests.Platform.ExternalProcessLauncherTests.ABackgroundDescendantHoldingThePipesIsBoundedByTheDeadline` | [red](0004b-editor-version-check-usage/mutations/C1-drains-outside-deadline.red.txt) | [green](0004b-editor-version-check-usage/mutations/C1-drains-outside-deadline.green.txt) | red |
| `C2-trailing-check-removed` | `src/Ghcp/Features/UsageStatus/CopilotUsage.cs:97` trailing `reader.Read())` check -> `false` | `Ghcp.CodecTests.CheckUsageReportTests.TrailingGarbageOrASecondValueIsRejected` | [red](0004b-editor-version-check-usage/mutations/C2-trailing-check-removed.red.txt) | [green](0004b-editor-version-check-usage/mutations/C2-trailing-check-removed.green.txt) | red |
| `C3-no-tree-kill` | `src/Ghcp/Platform/ChildProcessRunner.cs:86` `KillTree(process);` commented out | `Ghcp.CodecTests.Platform.ExternalProcessLauncherTests.AChildThatNeverExitsIsKilledAtTheDeadline` | [red](0004b-editor-version-check-usage/mutations/C3-no-tree-kill.red.txt) | [green](0004b-editor-version-check-usage/mutations/C3-no-tree-kill.green.txt) | red; shared-signature: I3-parent-only-kill |
| `C3-math-round-restored` | `src/Ghcp/Features/CheckUsageCommand/CheckUsageReport.cs:51` `ToFixed1` body -> `Math.Round(value, 1, MidpointRounding.AwayFromZero).ToString("F1", CultureInfo.InvariantCulture)` | `Ghcp.CodecTests.CheckUsageReportTests.ToFixedOneMatchesTheGeneratedBunOracles` | [red](0004b-editor-version-check-usage/mutations/C3-math-round-restored.red.txt) | [green](0004b-editor-version-check-usage/mutations/C3-math-round-restored.green.txt) | red |
| `C4-cap-doubled` | `src/Ghcp/Platform/ChildProcessRunner.cs:15` stdout cap 64 KiB -> 128 KiB | `Ghcp.CodecTests.Platform.ExternalProcessLauncherTests.StdoutOverSixtyFourKiBIsCapped` | [red](0004b-editor-version-check-usage/mutations/C4-cap-doubled.red.txt) | [green](0004b-editor-version-check-usage/mutations/C4-cap-doubled.green.txt) | red |
| `C5-drop-x86-root` | `src/Ghcp/Platform/EditorInstallCandidates.cs:15` `PROGRAMFILES(X86)` root removed | `Ghcp.CodecTests.Platform.EditorInstallProbeTests.VersionCommandsAndCandidatesFollowTheOsBranchAndTheInjectedEnvironment` | [red](0004b-editor-version-check-usage/mutations/C5-drop-x86-root.red.txt) | [green](0004b-editor-version-check-usage/mutations/C5-drop-x86-root.green.txt) | red |
| `D1-header-unknown` | `src/Ghcp/Features/CopilotRequestHeaders/CopilotHeaders.cs:58` header value -> `vscode/unknown` | `Ghcp.HostTests.CheckUsageCommandTests.TheUsageRequestCarriesTheResolvedEditorVersion` | [red](0004b-editor-version-check-usage/mutations/D1-header-unknown.red.txt) | [green](0004b-editor-version-check-usage/mutations/D1-header-unknown.green.txt) | red |
| `D2-fixture-aur-default` | `tests/Ghcp.HostTests/TestHostEnvironment.cs:26` fixture default URL -> AUR URL | `Ghcp.HostTests.EditorVersionHeaderTests.AStartWithoutAnExplicitEditorUrlResolvesThroughTheGuardAndNeverASocket` | [red](0004b-editor-version-check-usage/mutations/D2-fixture-aur-default.red.txt) | [green](0004b-editor-version-check-usage/mutations/D2-fixture-aur-default.green.txt) | red |
| `D3-guard-editor-unmapped` | `tests/Ghcp.HostTests/MockBaseGuard.cs:24` `/__mock/editor-version` guard mapping removed | `Ghcp.HostTests.EditorVersionHeaderTests.TheFixtureEditorUrlHitsTheGuardAndNeverTheNetwork` | [red](0004b-editor-version-check-usage/mutations/D3-guard-editor-unmapped.red.txt) | [green](0004b-editor-version-check-usage/mutations/D3-guard-editor-unmapped.green.txt) | red |
| `D4-failure-exit-0` | `src/Ghcp/Features/CheckUsageCommand/CheckUsageCommand.cs:190` failure `return 1` -> `return 0` | `Ghcp.HostTests.CheckUsageCommandTests.AnUpstream500ExitsOneWithTheFailurePrefixAndNoSecret` | [red](0004b-editor-version-check-usage/mutations/D4-failure-exit-0.red.txt) | [green](0004b-editor-version-check-usage/mutations/D4-failure-exit-0.green.txt) | red |
| `D6-bootstrap-editor-unguarded` | `src/Ghcp/Features/StartCommand/StartCommand.cs:310` bootstrap editor handler factory -> `null` | `Ghcp.HostTests.EditorVersionHeaderTests.AStartWithoutAnExplicitEditorUrlResolvesThroughTheGuardAndNeverASocket` | [red](0004b-editor-version-check-usage/mutations/D6-bootstrap-editor-unguarded.red.txt) | [green](0004b-editor-version-check-usage/mutations/D6-bootstrap-editor-unguarded.green.txt) | red |
| `E1-percent-wrong-field` | `src/Ghcp/Features/CheckUsageCommand/CheckUsageReport.cs:39` `percentUsed = used / total * 100` -> `snapshot.PercentRemaining` | `Ghcp.CodecTests.CheckUsageReportTests.AZeroEntitlementGivesZeroPointZeroPercentUsed` | [red](0004b-editor-version-check-usage/mutations/E1-percent-wrong-field.red.txt) | [green](0004b-editor-version-check-usage/mutations/E1-percent-wrong-field.green.txt) | red |
| `E2-culture-sensitive` | `src/Ghcp/Features/CheckUsageCommand/CheckUsageReport.cs:50` `InvariantCulture` -> `CurrentCulture` | `Ghcp.CodecTests.CheckUsageReportTests.PercentagesIgnoreACommaDecimalCurrentCulture` | [red](0004b-editor-version-check-usage/mutations/E2-culture-sensitive.red.txt) | [green](0004b-editor-version-check-usage/mutations/E2-culture-sensitive.green.txt) | red |
| `E3-rounding` | `src/Ghcp/Features/CheckUsageCommand/CheckUsageReport.cs:50` `MidpointRounding.AwayFromZero` removed | `Ghcp.CodecTests.CheckUsageReportTests.ToFixedOneMatchesTheProbedJavaScriptStrings(1.25, 1·3)` | [red](0004b-editor-version-check-usage/mutations/E3-rounding.red.txt) | [green](0004b-editor-version-check-usage/mutations/E3-rounding.green.txt) | red |
| `E4-env-ignored` | `src/Ghcp/Features/GhcpConfiguration/GhcpOptionsResolver.cs:194` environment branch disabled with `&& false` | `Ghcp.CodecTests.GhcpOptionsResolverTests.EditorVersionUrlAndProbeFollowTheirSources` | [red](0004b-editor-version-check-usage/mutations/E4-env-ignored.red.txt) | [green](0004b-editor-version-check-usage/mutations/E4-env-ignored.green.txt) | red |
| `E5-user-info-echoed` | `src/Ghcp/Features/GhcpConfiguration/GhcpOptionsResolver.cs:198` usage error appends the raw environment value | `Ghcp.CodecTests.GhcpOptionsResolverTests.AnInvalidEnvironmentEditorVersionUrlExitsTwoNamingTheVariable(http://example·test/)` | [red](0004b-editor-version-check-usage/mutations/E5-user-info-echoed.red.txt) | [green](0004b-editor-version-check-usage/mutations/E5-user-info-echoed.green.txt) | red |
| `F1-token-logged` | `src/Ghcp/Features/CheckUsageCommand/CheckUsageCommand.cs:189` failure message appends `origin.Token` | `Ghcp.HostTests.CheckUsageCommandTests.AnUpstream500ExitsOneWithTheFailurePrefixAndNoSecret` | [red](0004b-editor-version-check-usage/mutations/F1-token-logged.red.txt) | [green](0004b-editor-version-check-usage/mutations/F1-token-logged.green.txt) | red |
| `F2-no-persist` | `src/Ghcp/Features/StartCommand/StartCommand.cs:449` `credentialsPath` -> `credentialsPath + ".unused"` | `Ghcp.HostTests.CheckUsageCommandTests.DeviceFlowPersistsTheCredential` | [red](0004b-editor-version-check-usage/mutations/F2-no-persist.red.txt) | [green](0004b-editor-version-check-usage/mutations/F2-no-persist.green.txt) | red |
| `F3-account-routing-warns` | `src/Ghcp/Features/GhcpConfiguration/ConfigFileReader.cs:93` `ParseHardFailKey(raw, "accountRouting", ...)` commented out | `Ghcp.HostTests.ConfigCommandTests.AuthRefusesInvalidAccountRoutingAndFileBaseUrls` | [red](0004b-editor-version-check-usage/mutations/F3-account-routing-warns.red.txt) | [green](0004b-editor-version-check-usage/mutations/F3-account-routing-warns.green.txt) | red |
| `G1-value-before-resolution` | `src/Ghcp/Hosting/GhcpApplication.cs:61` dispatcher gets literal `"1.104.3"` instead of `options.EditorVersion` | `Ghcp.HostTests.EditorVersionHeaderTests.TheTokenExchangeUsageAndChatCarryTheResolvedEditorVersion` | [red](0004b-editor-version-check-usage/mutations/G1-value-before-resolution.red.txt) | [green](0004b-editor-version-check-usage/mutations/G1-value-before-resolution.green.txt) | red |
| `G2-candidate-order` | `src/Ghcp/Features/CopilotRequestHeaders/EditorVersionResolver.cs:152` `PackageJsonCandidates` reversed | `Ghcp.CodecTests.EditorVersionResolverTests.PackageJsonCandidatesAreReadInOrder` | [red](0004b-editor-version-check-usage/mutations/G2-candidate-order.red.txt) | [green](0004b-editor-version-check-usage/mutations/G2-candidate-order.green.txt) | red |
| `I2-check-usage-constant` | `src/Ghcp/Features/CheckUsageCommand/CheckUsageCommand.cs:181` check-usage dispatcher gets literal `"1.104.3"` | `Ghcp.HostTests.CheckUsageCommandTests.TheUsageRequestCarriesTheResolvedEditorVersion` | [red](0004b-editor-version-check-usage/mutations/I2-check-usage-constant.red.txt) | [green](0004b-editor-version-check-usage/mutations/I2-check-usage-constant.green.txt) | red |
| `I3-parent-only-kill` | `src/Ghcp/Platform/ChildProcessRunner.cs:195` `entireProcessTree: false` | `Ghcp.CodecTests.Platform.ExternalProcessLauncherTests.AChildThatNeverExitsIsKilledAtTheDeadline` | [red](0004b-editor-version-check-usage/mutations/I3-parent-only-kill.red.txt) | [green](0004b-editor-version-check-usage/mutations/I3-parent-only-kill.green.txt) | red; shared-signature: C3-no-tree-kill |
| `I4-exit-code-zero` | `src/Ghcp/Platform/ChildProcessRunner.cs:102` process result exit code forced to `0` | `Ghcp.CodecTests.Platform.ExternalProcessLauncherTests.ARealChildExitCodeIsReported` | [red](0004b-editor-version-check-usage/mutations/I4-exit-code-zero.red.txt) | [green](0004b-editor-version-check-usage/mutations/I4-exit-code-zero.green.txt) | red |
| `I5-invalid-body-exit-zero` | `src/Ghcp/Features/CheckUsageCommand/CheckUsageCommand.cs:197` invalid usage body `return 1` -> `return 0` | `Ghcp.HostTests.CheckUsageCommandTests.AnInvalidUsageBodyExitsOneWithoutPrintingQuotas` | [red](0004b-editor-version-check-usage/mutations/I5-invalid-body-exit-zero.red.txt) | [green](0004b-editor-version-check-usage/mutations/I5-invalid-body-exit-zero.green.txt) | red |
| `I6-no-execute-bit` | `src/Ghcp/Platform/ChildProcessRunner.cs:128` execute-bit predicate removed from Unix PATH hit (linux-x64 docker, non-root) | `Ghcp.CodecTests.Platform.ExternalProcessLauncherTests.BareNamesAreResolvedOnlyOnUnixAndWindowsRequireAFullyQualifiedPath` | [red](0004b-editor-version-check-usage/mutations/I6-no-execute-bit.red.txt) | [green](0004b-editor-version-check-usage/mutations/I6-no-execute-bit.green.txt) | red |
| `I7-non-ascii-accepted` | `src/Ghcp/Features/CopilotRequestHeaders/EditorVersionResolver.cs:208` printable-ASCII check -> `char.IsControl(c)` only | `Ghcp.CodecTests.EditorVersionResolverTests.APackageJsonVersionWithANonAsciiCharacterIsSkipped("1·2·3é")` | [red](0004b-editor-version-check-usage/mutations/I7-non-ascii-accepted.red.txt) | [green](0004b-editor-version-check-usage/mutations/I7-non-ascii-accepted.green.txt) | red |
| `P2A-github-handler-null` | `src/Ghcp/Features/StartCommand/StartCommand.cs:310` bootstrap GitHub handler factory -> `null` | `Ghcp.HostTests.TokenOriginTests.AStoredTokenStartSendsItsIdentityCheckThroughTheBootstrapHandler` | [red](0004b-editor-version-check-usage/mutations/P2A-github-handler-null.red.txt) | [green](0004b-editor-version-check-usage/mutations/P2A-github-handler-null.green.txt) | red |
| `P3A-harness-optout-removed` | `.harness/DotNet.fs:11` `DotNet.fs` `TESTINGPLATFORM_TELEMETRY_OPTOUT` row commented out | `harness:dotnet.telemetry-environment` | [red](0004b-editor-version-check-usage/mutations/P3A-harness-optout-removed.red.txt) | [green](0004b-editor-version-check-usage/mutations/P3A-harness-optout-removed.green.txt) | red |
| `R3A-char-check-disabled` | `src/Ghcp/Platform/Windows/WindowsExternalProcessLauncher.cs:50` rule (a) condition -> `character == '\uFFFF'` | `Ghcp.CodecTests.Platform.ExternalProcessLauncherTests.WindowsRefusesUnsafeFileNameCharactersBeforeStartingAnything` | [red](0004b-editor-version-check-usage/mutations/R3A-char-check-disabled.red.txt) | [green](0004b-editor-version-check-usage/mutations/R3A-char-check-disabled.green.txt) | red |
| `R3B-path-check-removed` | `src/Ghcp/Platform/Windows/WindowsExternalProcessLauncher.cs:64` rule (b) `throw RefusedTarget()` -> `_ = fileName;` | `Ghcp.CodecTests.Platform.ExternalProcessLauncherTests.WindowsRequiresAFullyQualifiedDrivePathAndNeverSearchesPath` | [red](0004b-editor-version-check-usage/mutations/R3B-path-check-removed.red.txt) | [green](0004b-editor-version-check-usage/mutations/R3B-path-check-removed.green.txt) | red |
| `R3C-directory-accepted` | `src/Ghcp/Platform/Windows/WindowsExternalProcessLauncher.cs:69` rule (c) refuses only when neither file nor directory exists | `Ghcp.CodecTests.Platform.ExternalProcessLauncherTests.WindowsRequiresAnExistingRegularExeWithoutStreamsOrTrailingCharacters` | [red](0004b-editor-version-check-usage/mutations/R3C-directory-accepted.red.txt) | [green](0004b-editor-version-check-usage/mutations/R3C-directory-accepted.green.txt) | red |
| `R3C-extension-disabled` | `src/Ghcp/Platform/Windows/WindowsExternalProcessLauncher.cs:70` rule (c) also accepts `.cmd` | `Ghcp.CodecTests.Platform.ExternalProcessLauncherTests.WindowsRequiresAnExistingRegularExeWithoutStreamsOrTrailingCharacters` | [red](0004b-editor-version-check-usage/mutations/R3C-extension-disabled.red.txt) | [green](0004b-editor-version-check-usage/mutations/R3C-extension-disabled.green.txt) | red |
| `R3D-argument-list-combined` | `src/Ghcp/Platform/ChildProcessRunner.cs:51` `ArgumentList` loop -> `Arguments = string.Join(' ', arguments)` | `Ghcp.CodecTests.Platform.ExternalProcessLauncherTests.TheLauncherPassesArgumentsOnlyThroughArgumentListWithoutAShell` | [red](0004b-editor-version-check-usage/mutations/R3D-argument-list-combined.red.txt) | [green](0004b-editor-version-check-usage/mutations/R3D-argument-list-combined.green.txt) | red |
| `R3D-shell-execute-enabled` | `src/Ghcp/Platform/ChildProcessRunner.cs:42` `UseShellExecute = false` -> `true` | `Ghcp.CodecTests.Platform.ExternalProcessLauncherTests.TheLauncherPassesArgumentsOnlyThroughArgumentListWithoutAShell` | [red](0004b-editor-version-check-usage/mutations/R3D-shell-execute-enabled.red.txt) | [green](0004b-editor-version-check-usage/mutations/R3D-shell-execute-enabled.green.txt) | red |

## Commands and results

| Check | Command | Exit | Result |
|---|---|---|---|
| Mutation evidence guard | `env -u CI NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx evidence-guard` | 0 | 0 findings; 5 canonical tables, 300 red rows |
| Full gate | `CI=false NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx gate` | 0 | 21/21 checks PASS, `GATE: PASS` |
| JIT tests (inside full gate) | gate `dotnet test` steps | 0 | CodecTests 867 tests, 0 failed; HostTests 379 tests, 0 failed |
| NativeAOT tests (inside full gate) | gate AOT step | 0 | 867 tests, 0 failed (35.65 MB) |
| Smoke (inside full gate) | gate `smoke` step | 0 | 27 smoke checks PASS |
| Linux x64 I6, non-root | `MSYS_NO_PATHCONV=1 docker run --user 1000:1000 ... mcr.microsoft.com/dotnet/sdk:11.0` | 0 (green) | red exits 2, 1 failed; green passes 1 |

`CI` is unset only for the local harness compile: this host exports `CI=true` while the pinned .NET 10
SDK 10.0.405 is not installed, so `harness-compile` refuses by design; no repo file sets or unsets `CI`.
`NuGetAudit=false` is only in the process environment. No repo file sets either. The historical r1
numbers were 233/138 before the 0004 merge; r2 was 240/155; the current merge tree is 867/379.

## Gate (`CI=false ... gate`, exit 0, `GATE: PASS`)

```text
PASS  Build solution (Release, warnaserror) (Release, warnaserror, locked restore)
PASS  dotnet format --verify-no-changes (no formatting changes)
PASS  Harness compiles for net10.0 without a ref-pack download (SDK 11.0.101; ref pack 10.0.16)
PASS  LOC cap and ratchet (0 findings, 452 source files)
PASS  Naming rules R1-R7 (0 findings, 400 C# files)
PASS  Platform boundaries (R9) (0 findings)
PASS  Cross-slice references allowlisted (0 findings)
PASS  CI workflows: SHA pins, permissions, telemetry, RID set, SDK pin (0 findings)
PASS  No scripts or build output tracked (0 findings)
PASS  Lock files, feeds, no IL suppression, no TestHost in codec tests (0 findings)
PASS  No Microsoft.Identity.Client dependencies (0 findings)
PASS  No secret words in log templates (0 findings)
PASS  Upstream trust bans and allowlists (0 findings, 398 C# files)
PASS  Every TUnit test project references the egress detector (0 findings, 4 files under tests/)
PASS  Mutation evidence guard and goal lifecycle (0 findings; 5 canonical tables; 300 red rows; shared-signature C3-no-tree-kill, I3-parent-only-kill)
PASS  gitleaks over the tracked tree (no leaks)
PASS  Guard self-tests (fixtures, scanner, bench compare/report) (307 guard cases)
PASS  JIT tests (CodecTests, HostTests) (codec: 867 tests, 0 failed; host: 379 tests, 0 failed; egress 0 violations)
PASS  NativeAOT codec tests (same count as JIT) (JIT 867/0 failed; AOT 867/0 failed (35.65 MB); egress 0 violations)
PASS  Test egress canary (JIT and NativeAOT) (30 cases, 0 failed (default mode))
PASS  AOT smoke (publish, forwards, errors) (27 smoke checks)
21 passed, 0 failed, 0 skipped
GATE: PASS
```

## JIT/AOT counts per RID

| Runner | RID | Codec tests | Failed | Host tests | Failed |
|---|---|---|---|---|---|
| JIT | win-x64 | 867 | 0 | 379 | 0 |
| NativeAOT | win-x64 | 867 | 0 (35.65 MB) | - (HostTests is JIT only by design) | - |
| JIT (docker, non-root) | linux-x64 | I6 single test: 1 red / 1 green | 0 after restore | not rerun this round (r3 was 155) | - |
| AOT/smoke, osx-arm64 | - | CI | CI | CI | CI |

## Smoke (published AOT binary, win-x64, 27 checks)

The gate's smoke run has 27 checks, including:

```text
PASS Goal 0004b editor version from the mock (exchange and chat carry vscode/1.999.888)
PASS Goal 0004b editor version from the local probe (chat carries vscode/9.8.7)
PASS Goal 0004b check-usage prints the quota lines (exit 0, 6 quota lines, usage carries vscode/1.999.888)
```

The remaining checks cover the existing chat, passthrough, auth, config, proxy, drain, 0004 and
0004c cases. Every ghcp process the smoke starts carries
`GHCP_EDITOR_VERSION_URL=off` unless the case probes the mock; the 0004b cases run on the mock's
`GET /__mock/editor-version` (`pkgver=1.999.888`) and on an injected `LOCALAPPDATA`
(`{"version":"9.8.7"}`) or a `0755` `code` script on an injected `PATH`.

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
  `CheckUsageReport.ToFixed1` implements ECMA-262 `Number.prototype.toFixed(1)` from the exact IEEE-754
  mantissa/exponent (`BigInteger`). A Bun 1.4.5 oracle fixture (`tests/Ghcp.CodecTests/Fixtures/CheckUsageCommand/to-fixed-1.tsv`)
  with 3,246 values (0.05..99.95 step 0.05, negatives, `-0`, 0, 100, tiny and `>= 1e21`) matches byte-for-byte.
  `Math.Round(value, 1, AwayFromZero)` matched the six probed inputs and the sub-1e21 rows, but differed on `-0`
  and the `1e21` exponent switch; it is no longer used.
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
- `docs/design.md` and the goal file: status `Done (PR #10)`; the goal's platform, loopback and ASCII
  clauses state the implemented behavior.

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
  x64 runs locally in the SDK container as a non-root user for I6 (red failed, green passed); the
  full Linux suites were last run on the pre-merge r3 tree (CodecTests 246, HostTests 155) and run in
  CI on the merge result.
- **A load-sensitive 0004 HostTests flake.** `EnvProxyTests.UserInfoReachesTheStubAsBasicProxyAuthorization`
  failed four times while sibling worktrees ran their own gates/publishes on this host; the same test
  then passed 5/5 alone and the full HostTests suite passed 8 consecutive runs on an idle host. It is
  0004's real-proxy stub test; this round does not modify it.
- The `mut/0004b` CI mutation branch is not created because the implement stage does not push. The
  Windows-only platform mutations (C1, C5, R3*) are proven on win-x64; I6 is proven on linux-x64; the
  macOS branch is covered by the same tests in CI.
- The real AUR fetch and a real VS Code install are external manual checks, never required or in CI.
- `CheckUsageReport.ToFixed1` implements ECMA-262 `Number.prototype.toFixed(1)` from the exact IEEE-754
  mantissa/exponent, including negatives, `-0`, non-finite inputs and the exponent switch at `1e21`, with
  invariant formatting; its 3,246-row Bun oracle fixture matches byte-for-byte and no known divergence remains.
- On Unix, `IExternalProcessLauncher.RunAsync` resolves bare names against `PATH` without `PATHEXT`
  expansion. On Windows it never searches `PATH` and accepts only a fully qualified existing regular
  `.exe` drive path with no command-metacharacter/control character, trailing dot/space or stream
  colon, so a `.cmd`/`.bat`/`.com`/extensionless/ADS spelling never reaches `Process.Start`.
- A `package.json` value is used verbatim when it is printable ASCII, not semver-checked, matching
  ghc-proxy; only command stdout is semver-filtered.
