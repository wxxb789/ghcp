# Goal 0021a: CLI operations diagnostics evidence

Contract: [0021a CLI operations diagnostics](../../goals/0021a-cli-ops-diagnostics.md).
Reference: ghc-proxy `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` (`ee0b3d56`).

## Done when

Head verification ran on the implementation host (`win-x64`, non-elevated shell). Every target check
passes except two host-environment items recorded below: the known
`M365BrokerChainTests.PassCapFiringAfterACallCancelledItselfNeverClaimsThatCall` flake (41/41 green
on the immediate rerun) and the non-elevated skip that `test --aot` counts as `NotExecuted`.

| Check | Command or expected coverage | Status |
|---|---|---|
| Gate | `dotnet fsi build.fsx gate` | 28/30 checks pass. `test` failed only the known Host flake `M365BrokerChainTests.PassCapFiringAfterACallCancelledItselfNeverClaimsThatCall` (rerun: 41/41 pass); `test-aot` failed only because `Platform.MsalRuntimeLoaderDaclTests.NativeDirectoryOwnedByAnotherSidIsRefusedNeverAdopted` is `NotExecuted` in a non-elevated shell (JIT and AOT each 6801 passed, 1 skipped, 0 failed). All guards, format, build, harness-compile, smoke, evidence-guard and egress checks pass. |
| Codec AOT | `dotnet fsi build.fsx test --aot` | 6801 passed, 1 skipped (elevation-only DACL test), 0 failed in both JIT and NativeAOT runs; the harness reports the `NotExecuted` row instead of a clean comparison. |
| Checked-in CLI schemas | `dotnet fsi build.fsx cli-contract --check` | pass (2 schema files match) |
| Schema checks detect drift and accept clean snapshots | `dotnet fsi build.fsx self-test --filter cli-contract.drift`; `--filter cli-contract.clean` | both pass; drift names `debug.schema.json` and leaves the mutated directory unchanged |
| Class-scoped results | Ten class filters from [count-thresholds.json](0021a-cli-ops-diagnostics/count-thresholds.json) | 40 Codec + 39 Host = 79 passed, 0 failed, 0 skipped |
| Published smoke on the Tier-1 host | `dotnet fsi build.fsx gate` AOT smoke | `Goal 0021a debug and selfcheck json` and `Goal 0021a dump failed responses payload` pass; 80 smoke checks total |
| Evidence and whitespace | `dotnet fsi build.fsx evidence-guard --json`; `git diff --check` | `{"schema":1,"findings":[]}`; no whitespace errors |

To check regeneration against the clean pinned checkout, run
`bun docs/evidence/0021a-cli-ops-diagnostics/probes/check-generators.ts`. Set `GHCP_PROXY_ROOT`
and `GHCP_PROXY_MODULES_ROOT` if the checkout and locally installed parser dependencies are
outside their default locations. The check writes only to temporary directories.

## Base-red proofs

Run these on the implementation merge base. Expected failures are listed for comparison; no
base-red output has been recorded. Keep the raw results under `artifacts/0021a/base/`.

| Command | Expected on base | Status |
|---|---|---|
| `ghcp debug --json` | Unknown command, exit 2 | not run |
| `ghcp selfcheck --json` | Unknown command, exit 2 | not run |
| `ghcp start --dump-failed-payloads` | Unknown option, exit 2; `ghcp start --help` does not list `-D` | not run |
| `dotnet fsi build.fsx cli-contract --check` | Unknown command, exit 2 | not run |
| `dotnet fsi build.fsx self-test --filter cli-contract.drift` | No matching case, exit 1 | not run |

Also check that `src/` and `tests/` on the base have no definitions of the three new slices or
the ten new test classes.

## Mutation proofs

These rows document the [mutation plan](0021a-cli-ops-diagnostics/probes/mutation-plan.json).
No red/green TRX or schema-2 descriptors have been recorded for them.

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| d01 | `src/Ghcp/Features/DebugCommand/DebugCommandHandler.cs:98` — Report tokenExists as false despite a valid stored token. | `Ghcp.HostTests.DebugCommandTests.TokenExistsReportsStoredCredentialAndNeverToken` | not run | not run | not run |
| d02 | `src/Ghcp/Features/DebugCommand/DebugCommandHandler.cs:154` — Return backends in alphabetical order instead of configured order. | `Ghcp.HostTests.DebugCommandTests.M365BackendsFollowConfiguredOrder` | not run | not run | not run |
| d03 | `src/Ghcp/Features/DebugCommand/DebugCommandHandler.cs:75` — Use File.Exists alone as the config-exists test, accepting empty files. | `Ghcp.HostTests.DebugCommandTests.ConfigExistsRequiresNonWhitespaceRegularFile` | not run | not run | not run |
| d04 | `src/Ghcp/Features/DebugCommand/DebugCommandHandler.cs:106` — Drop credentialError on a credential read failure. | `Ghcp.HostTests.DebugCommandTests.CredentialErrorReportedAndSanitized` | not run | not run | not run |
| s01 | `src/Ghcp/Features/SelfcheckCommand/SelfcheckCommandHandler.cs:30` — Count failed token probes but not failed runtime probes. | `Ghcp.HostTests.SelfcheckCommandTests.RuntimeProbeFailureMakesExitOneAndFailedCount` | not run | not run | not run |
| s02 | `src/Ghcp/Features/SelfcheckCommand/SelfcheckProbes.cs:68` — Accept zero tokens from a nonempty input as a successful probe. | `Ghcp.CodecTests.SelfcheckProbeContractTests.TokenProbeZeroTokensFails` | not run | not run | not run |
| s03 | `src/Ghcp/Features/SelfcheckCommand/SelfcheckProbes.cs:444` — Ignore a dashboard resource SHA-256 mismatch. | `Ghcp.CodecTests.SelfcheckProbeContractTests.DashboardManifestHashMismatchFails` | not run | not run | not run |
| s04 | `src/Ghcp/Features/SelfcheckCommand/SelfcheckProbes.cs:526` — Accept an installed M365 runtime whose verification failed. | `Ghcp.CodecTests.SelfcheckProbeContractTests.M365VerifiedFalseFailsProbe` | not run | not run | not run |
| s05 | `src/Ghcp/Features/SelfcheckCommand/SelfcheckCommandHandler.cs:32` — Set ok to true despite failed probes. | `Ghcp.HostTests.SelfcheckCommandTests.JsonShapeMatchesReferenceWithFailures` | not run | not run | not run |
| f01 | `src/Ghcp/Features/FailedPayloadDump/FailedPayloadDumpWriter.cs:47` — Remove the status 400 check. | `Ghcp.CodecTests.FailedPayloadDumpTests.DumpWritesOnlyOnStatusCode400` | not run | not run | not run |
| f02 | `src/Ghcp/Features/FailedPayloadDump/FailedPayloadDumpWriter.cs:69` — Replace the timestamp and error wrapper with the provisional {payload,status,message} shape. | `Ghcp.CodecTests.FailedPayloadDumpTests.DumpFileShapeMatchesReference` | not run | not run | not run |
| f03 | `src/Ghcp/Features/FailedPayloadDump/FailedPayloadDumpWriter.cs:19` — Retain 21 files instead of the newest 20. | `Ghcp.CodecTests.FailedPayloadDumpTests.PruneKeepsNewestTwentyLexicographic` | not run | not run | not run |
| f04 | `src/Ghcp/Features/GenerativePipeline/GenerativePipelineRunner.cs:387` — Pass the enabled dump callback for every client and wire. | `Ghcp.HostTests.FailedPayloadDumpRouteTests.ChatAndTranslatedResponsesRequestsDoNotDump` | not run | not run | not run |
