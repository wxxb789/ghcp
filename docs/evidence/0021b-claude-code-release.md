# Goal 0021b: Claude Code launch line and release distribution evidence

Contract: [0021b Claude Code launch line and release distribution](../../goals/0021b-claude-code-release.md).
Reference: ghc-proxy `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` (`ee0b3d56`).

## Done when

Head verification runs on the implementation host. The table records the contract's mechanical
Done-when commands, their exit status and the decisive output; `not run` marks a host-blocked item.

| Check | Command | Result |
|---|---|---|
| Full gate | `dotnet fsi build.fsx gate` | pending |
| Codec NativeAOT suite | `dotnet fsi build.fsx test --aot` | pending |
| Archive self-test | `dotnet fsi build.fsx self-test --filter release-assets.archive` | pending |
| Checksums self-test | `dotnet fsi build.fsx self-test --filter release-assets.checksums` | pending |
| Launch-line cases | `dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -- --treenode-filter "/*/*/ClaudeCodeLaunchLineTests/*"` | 12 passed |
| Shell-detection cases | `dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -- --treenode-filter "/*/*/ClaudeCodeShellDetectionTests/*"` | 10 passed |
| Model-choice cases | `dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -- --treenode-filter "/*/*/ClaudeCodeModelChoiceTests/*"` | 6 passed |
| Count thresholds | `dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -- --treenode-filter "/*/*/CliReleaseThresholdsTests/*"` | pending |
| Mutation plan | `dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -- --treenode-filter "/*/*/CliReleaseMutationPlanTests/*"` | pending |
| Provenance | `dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -- --treenode-filter "/*/*/CliReleaseProvenanceTests/*"` | pending |
| Matrix coverage | `dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -- --treenode-filter "/*/*/CliReleaseMatrixCoverageTests/*"` | pending |
| Start integration | `dotnet test tests/Ghcp.HostTests/Ghcp.HostTests.csproj -- --treenode-filter "/*/*/ClaudeCodeStartTests/*"` | 12 passed |
| Release workflow shape | `dotnet test tests/Ghcp.HostTests/Ghcp.HostTests.csproj -- --treenode-filter "/*/*/ReleaseWorkflowTests/*"` | 8 passed |
| Published smoke | `dotnet fsi build.fsx smoke --rid win-x64` | pending |
| Evidence guard | `dotnet fsi build.fsx evidence-guard --json` | pending |
| Whitespace | `git diff --check` | pending |

Class-scoped counts match [count-thresholds.json](0021b-claude-code-release/count-thresholds.json):
33 Codec cases across seven classes and 20 Host cases across two classes, 53 total.

## Smoke checks

Both published-binary checks run on every enabled tier-1 RID (`win-x64`, `linux-x64`):

- `Goal 0021b claude code launch line`
- `Goal 0021b release archive`

## Base-red proofs

Run on the implementation merge base `ae33a5a3`. No generated base-red logs are committed; the
simple absence checks below were re-run against `ae33a5a3`.

| Command | Expected on base | Status |
|---|---|---|
| `ghcp start --claude-code --help` | Unknown option, exit 2 | not run |
| `ghcp start -c ...` | Unknown option, exit 2 | not run |
| `dotnet fsi build.fsx release-assets ...` | Unknown command, exit 2 | not run |
| `dotnet fsi build.fsx release-checksums ...` | Unknown command, exit 2 | not run |
| `dotnet fsi build.fsx self-test --filter release-assets.archive` | No matching case, exit 1 | not run |
| `git cat-file -e ae33a5a3:.github/workflows/release.yml` | Path absent | pass (`release.yml` absent on the base) |
| `git grep -l 'ICommandShellDetector\|ClaudeCodeLaunchLine\|ReleaseAssets' ae33a5a3 -- src .harness tests` | No hits | pass (no hits) |

## Mutation proofs

The rows document the hand-written [mutation plan](0021b-claude-code-release/probes/mutation-plan.json).
Per the 0002c owner decision, mutation descriptors and red/green logs are produced as local/CI
artifacts, not committed; every row is therefore `not run` here and `evidence-guard` applies the
`MUT.mechanical-done-when` checks to these uncommitted rows.

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| c01 | `src/Ghcp/Features/ClaudeCodeLaunchLine/ClaudeCodeLaunchLine.cs:46` — fish arm formats `export` instead of `set -gx` | `Ghcp.CodecTests.ClaudeCodeLaunchLineTests.FishLineUsesSetGxAndAmpersand` | not run | not run | not run |
| c02 | `src/Ghcp/Features/ClaudeCodeLaunchLine/ClaudeCodeLaunchLine.cs:17` — cmd separator uses ` && ` instead of ` & ` | `Ghcp.CodecTests.ClaudeCodeLaunchLineTests.CmdLineUsesSetAndSingleAmpersand` | not run | not run | not run |
| c03 | `src/Ghcp/Features/ClaudeCodeLaunchLine/ClaudeCodeLaunchLine.cs:31` — `ANTHROPIC_DEFAULT_HAIKU_MODEL` uses the selected model instead of the small model | `Ghcp.CodecTests.ClaudeCodeLaunchLineTests.EnvOrderAndModelPlacementMatchReference` | not run | not run | not run |
| c04 | `src/Ghcp/Platform/CommandShellResolver.cs:41` — check shell hints before the PowerShell environment hints | `Ghcp.CodecTests.ClaudeCodeShellDetectionTests.PowerShellModuleEnvWinsOverHints` | not run | not run | not run |
| c05 | `src/Ghcp/Features/ClaudeCodeLaunchLine/ClaudeCodeEscaping.cs:5` — PowerShell escape returns the value unchanged (no `'` doubling) | `Ghcp.CodecTests.ClaudeCodeLaunchLineTests.PowerShellSingleQuotesAreDoubled` | not run | not run | not run |
| c06 | `src/Ghcp/Features/ClaudeCodeLaunchLine/ClaudeCodeModelChoice.cs:19` — ignore `PickerEnabled` and always use every model | `Ghcp.CodecTests.ClaudeCodeModelChoiceTests.PickerEnabledModelsPreferred` | not run | not run | not run |
| c07 | `src/Ghcp/Features/ClaudeCodeLaunchLine/ClaudeCodePrompt.cs:40` — invalid selection returns the first option instead of reprompting | `Ghcp.CodecTests.ClaudeCodeModelChoiceTests.PromptRepromptsInvalidAndCancelsOnEof` | not run | not run | not run |
| r01 | `.harness/ReleaseAssets.fs:107` — omit `THIRD_PARTY_NOTICES.md` from the archive | `harness:release-assets.archive` | not run | not run | not run |
| r02 | `.harness/ReleaseAssets.fs:85` — checksum line uses one space instead of two | `harness:release-assets.checksums` | not run | not run | not run |
| r03 | `.harness/ReleaseAssets.fs:12` — archive mtime uses `DateTimeOffset.UtcNow` instead of the fixed epoch `2020-01-01T00:00:00Z` | `harness:release-assets.archive` | not run | not run | not run |

r01 and r03 share `harness:release-assets.archive`; their first-failing assertion details differ
(missing `THIRD_PARTY_NOTICES.md` entry versus archive mtime not equal to the fixed epoch).

## Reference deltas

The launch line is byte-identical to `generateEnvScript` for the six shells. The intentional
ordering delta is prompt placement: ghc-proxy prompts and prints before creating its server, while
ghcp prompts after bind and before the banner so the printed URL carries the exact bound port and
routing base hostname. The prompt protocol is also line-oriented (numbered options plus a `> `
prompt) instead of `consola.prompt`. No delta id was added; both are recorded here as implementation
notes without changing the client-facing wire contract.

## Regeneration

`bun docs/evidence/0021b-claude-code-release/probes/check-generators.ts` reruns the three
generators twice, compares bytes, and validates the pinned-reference provenance manifest and the
committed fixtures. Set `GHCP_PROXY_ROOT` when the pinned checkout is not at
`Q:/.tools/temp/ghc-proxy-ee0b3d56`.
