# Goal 0002b — test egress guard — evidence

Contract: [goals/0002b-test-egress-guard.md](../../goals/0002b-test-egress-guard.md)
Base commit: `f318c874794e2ddd0e1b08b5f3bef6b0ae6be80f` (goal authoring; the implementation is the
uncommitted worktree on top of it, as the implement stage must not commit).
Implementation date: 2026-12-16. Host: Windows 11 `10.0.26300`, .NET SDK `11.0.101`, `win-x64`.
Linux: `ghcp-0019-sdk:both` (SDK `11.0.101` plus the NativeAOT linker), non-root `app` (uid 1654),
Docker `--network none` (only `lo`), which is the local equivalent of the `egress-deny` namespace.

This host cannot reach `api.nuget.org` and exports `CI=true`. Local restores/builds therefore run
with `NuGetAudit=false` in the process environment only, and `gate` runs with `env -u CI` because
the pinned .NET 10 SDK `10.0.405` is not installed here (`harness-compile` blocks under `CI=true`
without it). CI installs the pin and keeps the audit on; no repo file sets either variable.

## Gate runs

| Command | Exit | Result |
|---|---|---|
| `env -u CI NuGetAudit=false dotnet fsi build.fsx gate` (final code, human output) | 0 | `GATE: PASS`, 19 passed, 0 failed, 0 skipped: `build`, `format`, `harness-compile`, 10 guards 0 findings (`egress-guard` 4 test projects), `secrets` (`no leaks`), `self-test` (112 cases), `test` (codec 131/0 [12.93 s], host 146/0, one clean egress report each), `test-aot` (JIT 131/0, AOT 131/0, 30.33 MB, clean reports), `test-egress` (14 cases [56.30 s]), `smoke` (16 checks) |
| `env -u CI NuGetAudit=false dotnet fsi build.fsx gate --json` (final code) | 0 | `GATE: PASS`, 19 passed, 0 failed, 0 skipped; `test` codec 131/0 and host 146/0 with one clean egress report each, `test-aot` 131/131, `test-egress` 14 cases, `smoke` 16 checks |
| `env -u CI dotnet fsi build.fsx test` | 0 | `codec: 131 tests, 0 failed (egress: …); host: 146 tests, 0 failed (egress: …)` |
| `env -u CI dotnet fsi build.fsx self-test` | 0 | `SELF-TEST: PASS (112 cases)`; the 12 new cases are listed in the mutation table |
| `env -u CI dotnet fsi build.fsx test-egress` | 0 | 14 cases, 0 failed (default mode), `[56.30s]` inside the final gate |
| Linux `--network none`, non-root: `dotnet fsi build.fsx test-egress --expect-denied` | 0 | 18 cases, 0 failed (denied mode); log: `linux-x64-denied.txt` |
| Linux `--network none`, non-root: `gate --group tests --no-publish --json` | 0 | `test` 131/146, `test-aot` JIT 131/AOT 131 (28.73 MB), `test-egress` 18 cases, `smoke` 17 checks |

The Linux gate ran as the non-root `app` user against the same mounted `~/.nuget` cache after a
pre-namespace restore and `publish`, mirroring the `egress-deny` job. The namespace had no network
(`--network none`), so DNS could not reach the `127.0.0.53` stub and every TEST-NET connect failed
with `ENETUNREACH`.

## Probe and detector behaviour

The goal's activation probe was re-run as the canary and from real test processes:

| Observation | win-x64 | linux-x64 (`--network none`) |
|---|---|---|
| connect stop tags | `network.transport=tcp`, `network.peer.address="::ffff:192.0.2.1"` (normalized to `192.0.2.1` in the report), `network.peer.port=9` (int) | same, address already `192.0.2.1` |
| TEST-NET failure class | 500 ms cancellation, `error.type=_OTHER` | immediate `ENETUNREACH`, `error.type=network_unreachable`, elapsed ≤ 0.4 ms |
| reverse DNS (`Dns.GetHostEntry("192.0.2.1")`) | not selected (would leave the box) | exactly 1 `dns` violation, name `192.0.2.1`, error `try_again`, elapsed 1.6-2.7 ms; no forward lookup followed |
| self-check | passed JIT and AOT | passed JIT and AOT (reports `self_check: passed`) |
| activity source present | yes | yes |

The detector is the `ActivityListener` on `Experimental.System.Net.Sockets` and
`Experimental.System.Net.NameResolution` with `AllDataAndRecorded`; the repo feature switches
(`EventSourceSupport=false`, `MetricsSupport=false`) do not affect it. Reports are
`$GHCP_TEST_EGRESS_DIR/<assembly>-<pid>.json`; under the reference mode `<assembly>` is
`Ghcp.TestEgress`.

Hook discovery: TUnit's source generator emits `TUnit_HookRegistration` into the referenced
`Ghcp.TestEgress` assembly and TUnit loads it under JIT and NativeAOT. The evidence is the
`self_check: passed` report written by every suite process under both runners (CodecTests JIT and
AOT, HostTests JIT, canary JIT and AOT). The `tests/Directory.Build.targets` fallback is not used;
`EGRESS.detector-missing` still accepts it.

## Test / test --aot report enforcement

Every suite process writes exactly one report, and the gate detail prints it:

```text
codec: 131 tests, 0 failed (egress: 0 violations, 1 loopback connects, 0 pending, self-check passed)
host: 146 tests, 0 failed (egress: 0 violations, 1 loopback connects, 0 pending, self-check passed)
test-aot: JIT 131 tests/0 failed; AOT 131 tests/0 failed (30.33 MB); jit egress: …; aot egress: …
```

A missing report, two reports, `self_check: failed` or any violation fails the check (fixtures and
the `egress-report.*` self-test cases below). The canary runs also prove that a failing invocation
still leaves its report (`report-on-failure` reports `[1,1]` default, `[1,1,1]` denied).

## Direct `dotnet test` of the canary TEST-NET class

`env -u GHCP_TEST_EGRESS_DIR dotnet test tests/Ghcp.TestEgress.Canary … --treenode-filter
"/*/Ghcp.TestEgress.Canary/TestNetCanaryTests/*"` exits `2` with `total: 3`, `failed: 3`, and each
test's failure reason contains its own line, e.g.
`EGRESS Ghcp.TestEgress.Canary.TestNetCanaryTests.RawSocketConnectFails -> tcp 192.0.2.1:9 (_OTHER)`.
The test bodies catch their exceptions and pass, so only the `[AfterEvery(Test)]` hook can produce
those failures. The report is written under the OS temp directory when the variable is unset.

## Mutation proofs

One mutation per run; every file was restored verbatim and the green run re-executed. Logs are raw
stdout+stderr under `docs/evidence/0002b-test-egress-guard/mutations/`. TUnit prints a parameterized
argument's dots as `·` on the console, so the cited names below copy that rendering.

| Id | Mutation | Red command | Test that fails in the red log | Red result |
|---|---|---|---|---|
| `classifier-ipv4` | `EgressClassifier` allows every IPv4 (`peer.AddressFamily == AddressFamily.InterNetwork` replaces `IPAddress.IsLoopback(peer)`) | CodecTests `EgressClassifierTests` | `Ghcp.CodecTests.EgressClassifierTests.ConnectIsViolation(192·0·2·1)` | 26 tests, 7 failed; green 26/0 |
| `classifier-dns-literal` | loopback-literal DNS check widened to every literal | CodecTests `EgressClassifierTests` | `Ghcp.CodecTests.EgressClassifierTests.DnsIsViolation(8·8·8·8)` | 26 tests, 5 failed; green 26/0 |
| `attribution-dropped` | `ActivityStarted` records `<no test context>` unconditionally | `build.fsx test-egress` | `harness:egress.jit.testnet-attributed` | `(0/3 attributed, 0/3 EGRESS lines)`; green 14/14 |
| `hook-noop` | `[AfterEvery(Test)]` body made a no-op | `build.fsx test-egress` | `harness:egress.jit.testnet-test-failed` | `summary Some (4, 1), 3/3 EGRESS lines`; green 14/14 |
| `pending-removed` | the pending rule removed (`pending = []`) | `build.fsx test-egress` | `harness:egress.jit.pending-flagged` | `exit 0, 0 pending, 0 attributed`; green 14/14 |
| `tracker-bound` | `InFlightTracker` treats a timeout as empty (`_inFlight.Clear()`) | CodecTests `InFlightTrackerTests` | `Ghcp.CodecTests.InFlightTrackerTests.StillInFlightAfterBoundIsPending` | 2 tests, 1 failed; green 2/0 |
| `report-after-throw` | the report is written only after the session checks that throw | `build.fsx test-egress` | `harness:egress.jit.report-on-failure` | `reports [1,0]`; green 14/14 |
| `selfcheck-source` | the socket source name misspelled in `ShouldListenTo` | `build.fsx test-egress` | `harness:egress.jit.self-check` | `0/3 reports passed, 3 reports`, 12/14 cases red; green 14/14 |
| `harness-ignores-violations` | `evaluateReports` ignores `violations` | `build.fsx self-test` | `harness:egress-report.one-violation` | `accepted report report.json`, `SELF-TEST: FAIL`; green 112/112 |
| `wf-setpriv` | `WF.egress-deny-job`'s `setpriv --reuid` check removed | `build.fsx self-test` | `harness:workflow-guard.fail-egress-no-setpriv` | `0 findings`, `SELF-TEST: FAIL`; green 112/112 |

## mut/0002b local equivalent

The contract's `mut/0002b` branch requires a push to run CI. This stage cannot push, so the same
failure control was reproduced locally: a temporary HostTests test calls
`http://192.0.2.1:9/` with a 500 ms `ConnectTimeout`, catches every exception, and the suite then
fails only through the hook. The log `mut-0002b-local.txt` shows exit `2`, `total: 147`,
`failed: 1`, and

```text
EGRESS Ghcp.HostTests.EgressViolationProbeTests.NonLoopbackCallIsFlagged -> tcp 192.0.2.1:9 (_OTHER)
```

The temporary file was removed; the final tree has no probe. The real `tier1` linux-x64 and
`egress-deny` run on the `mut/0002b` branch is the one remaining CI-only observation.

## Residual risks and limits

- Not seen by the detector (unchanged from the goal): native code (P/Invoke `connect`, WinHTTP, WAM,
  msalruntime), QUIC/HTTP3 (msquic), child processes, unconnected UDP `SendTo`, and sockets from a
  foreign `SafeSocketHandle`. The Linux `egress-deny` job backstops the first four on Linux;
  Windows-only native paths (0019/0019a) have no OS-level backstop and rely on their seams being
  faked.
- Attribution needs a flowing `ExecutionContext`; work queued with `Unsafe*` APIs or started from
  class/assembly hooks is `<no test context>` and still fails the session.
- `unshare --net`/`setpriv` availability on `ubuntu-24.04` is assumed by the job (the workflow guard
  enforces the commands, not the image contents). The local `--network none` run proves the
  namespace semantics and the offline restore/publish path, not the GitHub runner's `sudo`.
- One earlier JSON gate run hit the pre-existing HostTests 10 s-timeout flake (`host exit 2`, clean
  egress report); 10/10 isolated HostTests runs and the subsequent human and `--json` gates were
  green. No egress clause was involved. If it recurs in CI, the failing test name is in the job log
  (the gate's failure lines are printed for human output; `--json` omits them).
- The probe table's macOS row is CI-only; this stage ran win-x64 and linux-x64.
- Windows TEST-NET connects surface as `_OTHER` after the 500 ms cancellation; Linux inside the
  namespace surfaces `network_unreachable` in under 1 ms. `denied-fast` therefore asserts the Linux
  error class; the default case asserts only the count/attribution, which holds on both.
