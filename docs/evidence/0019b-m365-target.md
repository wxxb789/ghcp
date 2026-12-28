# 0019b - M365 Copilot gateway route target core evidence

Goal: `goals/0019b-m365-target.md`.

## Done when

- Core 92 Codec + 76 Host = 168 targeted cases pass on every tier-1 RID; the 13 class rows in
  `docs/evidence/0019b-m365-target/count-thresholds.json` match the contract R-COUNTS table
  (`count-thresholds.oracle.json`), with no extra rows in an 0019b-owned class.
- Base `b8eb5c33` (implementation merge-base) has zero tests in every new Codec/Host class, 12
  `M365ConfigurationTests` rows and 25 `AccountRoutingRouteTests` rows; the old refusal test passes
  on base and the renamed `ExplicitRoutingAcceptsM365Target` passes at head.
- 15 mutation proofs (`a01`-`a04`, `b01`-`b04`, `g01`-`g05`, `r01`-`r02`) have schema-2
  descriptors and red/green class-scoped TRX logs; every result is `caught`/`red`, no `not run`.
- Fixture and probe generators regenerate byte-identically; the two `SmokeM365.fs` checks are
  registered once in `Smoke.fs` (`Goal 0019b m365 config validation` on every RID, `Goal 0019b m365
  routing gate and bind` on non-Windows RIDs) and the CI capture step runs after the 0016b capture.
- `gate --group all --json`, `evidence-guard --json` (`findings: []`) and `git diff --check` pass.

## Mutation proofs

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| a01 | `src/Ghcp/Features/CopilotRequestHeaders/M365Headers.cs:30` — send `2026-10-21` instead of `2023-06-01` | `Ghcp.CodecTests.M365HeaderTests.MessagesHeadersCarryAnthropicVersionFallback` | [red](0019b-m365-target/mutations/a01.red.trx) | [green](0019b-m365-target/mutations/a01.green.trx) | red |
| a02 | `src/Ghcp/Features/CopilotRequestHeaders/M365Headers.cs:35` — send `2025-10-16` instead of `2026-10-16` | `Ghcp.CodecTests.M365HeaderTests.CarriesXllmApiVersionFallback` | [red](0019b-m365-target/mutations/a02.red.trx) | [green](0019b-m365-target/mutations/a02.green.trx) | red |
| a03 | `src/Ghcp/Features/CopilotRequestHeaders/M365Headers.cs:47` — allow the `X-Initiator` overlay through | `Ghcp.CodecTests.M365HeaderTests.OnlyAnthropicBetaPlanHeaderIsOverlaid` | [red](0019b-m365-target/mutations/a03.red.trx) | [green](0019b-m365-target/mutations/a03.green.trx) | red |
| a04 | `src/Ghcp/Features/M365Target/M365Catalog.cs:142` — retain `/chat/completions` entries instead of dropping | `Ghcp.CodecTests.M365CatalogTests.DropsEntriesWithoutServedEndpoint` | [red](0019b-m365-target/mutations/a04.red.trx) | [green](0019b-m365-target/mutations/a04.green.trx) | red |
| b01 | `src/Ghcp/Features/M365BrokerCredential/M365BrokerCredential.cs:98` — truncate the unavailable cause to 300 characters | `Ghcp.HostTests.M365TargetCredentialAdapterTests.UnavailableCauseIsBoundedTo400KeepingFullHint` | [red](0019b-m365-target/mutations/b01.red.trx) | [green](0019b-m365-target/mutations/b01.green.trx) | red |
| b02 | `src/Ghcp/Features/M365BrokerCredential/M365BrokerCredential.cs:105` — return the cached bearer instead of null after 401 | `Ghcp.HostTests.M365TargetTrafficTests.M365Upstream401IsReturnedWithoutReacquireOrReplay` | [red](0019b-m365-target/mutations/b02.red.trx) | [green](0019b-m365-target/mutations/b02.green.trx) | red |
| b03 | `src/Ghcp/Features/M365BrokerCredential/M365BrokerCredential.cs:59` — expose the default endpoint instead of the selected endpoint | `Ghcp.HostTests.M365TargetCredentialAdapterTests.ApiBaseIsTheSelectedEndpoint` | [red](0019b-m365-target/mutations/b03.red.trx) | [green](0019b-m365-target/mutations/b03.green.trx) | red |
| b04 | `src/Ghcp/Features/M365BrokerCredential/M365BrokerCredential.cs:114` — negate the selector-change condition so identity/flight are not reset | `Ghcp.HostTests.M365TargetCredentialAdapterTests.SelectorChangeUpdatesOptionsAndRepins` | [red](0019b-m365-target/mutations/b04.red.trx) | [green](0019b-m365-target/mutations/b04.green.trx) | red |
| g01 | `src/Ghcp/Features/M365TargetGate/M365TargetGatePolicy.cs:29` — allow `/token` and `/usage` as non-inference paths | `Ghcp.CodecTests.M365TargetGateTests.RejectsTokenAndUsage` | [red](0019b-m365-target/mutations/g01.red.trx) | [green](0019b-m365-target/mutations/g01.green.trx) | red |
| g02 | `src/Ghcp/Features/M365TargetGate/M365TargetGatePolicy.cs:24` — accept `/responses/*` resource paths as inference | `Ghcp.CodecTests.M365TargetGateTests.RejectsResponsesResources` | [red](0019b-m365-target/mutations/g02.red.trx) | [green](0019b-m365-target/mutations/g02.green.trx) | red |
| g03 | `src/Ghcp/Features/M365TargetGate/M365TargetGateMiddleware.cs:42` — skip the loopback peer check | `Ghcp.HostTests.M365TargetGateRouteTests.NonLoopbackPeerGets403` | [red](0019b-m365-target/mutations/g03.red.trx) | [green](0019b-m365-target/mutations/g03.green.trx) | red |
| g04 | `src/Ghcp/Features/M365TargetGate/M365TargetGateMiddleware.cs:60` — return 503 without attempting target reinitialization | `Ghcp.HostTests.M365TargetGateRouteTests.UnavailableTargetReacquiresOnceThenServes` | [red](0019b-m365-target/mutations/g04.red.trx) | [green](0019b-m365-target/mutations/g04.green.trx) | red |
| g05 | `src/Ghcp/Features/M365TargetGate/M365TargetGateBind.cs:38` — bind the configured `--host` in M365-only mode | `Ghcp.HostTests.M365TargetStartTests.M365OnlyBindIgnoresNonLoopbackHostWithWarning` | [red](0019b-m365-target/mutations/g05.red.trx) | [green](0019b-m365-target/mutations/g05.green.trx) | red |
| r01 | `src/Ghcp/Features/AccountRouting/RoutedAccountStartup.cs:67` — restore the old m365 refusal in `Prepare` | `Ghcp.HostTests.AccountRoutingRouteTests.ExplicitRoutingAcceptsM365Target` | [red](0019b-m365-target/mutations/r01.red.trx) | [green](0019b-m365-target/mutations/r01.green.trx) | red |
| r02 | `src/Ghcp/Features/GhcpConfiguration/GhcpConfigKeyRegistry.cs:117` — set `m365` applied in this build back to false | `Ghcp.CodecTests.M365ConfigurationTests.ValidObjectKeepsUnknownSubKeysAndDeduplicatesEndpoints` | [red](0019b-m365-target/mutations/r02.red.trx) | [green](0019b-m365-target/mutations/r02.green.trx) | red |

## Base-red proofs

The implementation branch starts at `b8eb5c33` (contract prerequisites 0013a, 0013b, 0019 and 0019a
merged; no 0019b product or test code). Base evidence is recorded by the implementation PR's local
base-red runs: every new Codec and Host class filter exits 8 with a zero-test TRX under
`artifacts/0019b/base/`, `M365ConfigurationTests` has 12 rows (including
`ValidObjectKeepsUnknownSubKeysAndDeduplicatesEndpoints` and `GheDomainIsKeptForTheCommandRefusal`),
`AccountRoutingRouteTests` has 25 rows with the old refusal test passing, and default smoke has no
`Goal 0019b` checks. At head the renamed `ExplicitRoutingAcceptsM365Target` passes and all 13 class
thresholds pass.

## Head verification

| Class | Project | Passed | Threshold |
|---|---|---|---|
| `M365ConfigurationTests` | `Ghcp.CodecTests` | 22 | 22 |
| `M365CatalogTests` | `Ghcp.CodecTests` | 18 | 18 |
| `M365HeaderTests` | `Ghcp.CodecTests` | 12 | 12 |
| `M365ModelResolutionTests` | `Ghcp.CodecTests` | 10 | 10 |
| `M365TargetGateTests` | `Ghcp.CodecTests` | 24 | 24 |
| `M365TargetThresholdsTests` | `Ghcp.CodecTests` | 1 | 1 |
| `M365TargetMutationPlanTests` | `Ghcp.CodecTests` | 1 | 1 |
| `M365TargetProvenanceTests` | `Ghcp.CodecTests` | 2 | 2 |
| `M365TargetMatrixCoverageTests` | `Ghcp.CodecTests` | 2 | 2 |
| `M365TargetCredentialAdapterTests` | `Ghcp.HostTests` | 18 | 18 |
| `M365TargetTrafficTests` | `Ghcp.HostTests` | 20 | 20 |
| `M365TargetGateRouteTests` | `Ghcp.HostTests` | 18 | 18 |
| `M365TargetStartTests` | `Ghcp.HostTests` | 20 | 20 |

Sum: Codec 92 + Host 76 = 168. Targeted runs on win-x64: all rows pass; `gate --group all`,
`evidence-guard --json` and smoke registration are checked in the verification section of the
implementation PR.

## Probes and fixtures

`tests/Ghcp.CodecTests/Fixtures/M365Target/` holds `m365-oracle.json`, `scope-coverage.json` and
`manifest.json`, pinned to ghc-proxy `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f`. `probes/` holds
`oracle-run.ts`, `generate-m365-oracle.ts`, `parse-count-thresholds.ts`, `parse-mutation-plan.ts` and
`check-generators.ts`; their manifests and extracted JSON are regenerated byte-identically by the
recorded Bun commands.
