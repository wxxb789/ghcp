# Goal 0002b — test egress guard — evidence

Contract: [goals/0002b-test-egress-guard.md](../../goals/0002b-test-egress-guard.md)
Base commit: `f318c874794e2ddd0e1b08b5f3bef6b0ae6be80f` (goal authoring).
Implementation: **the commit that adds this file** (the operator fills the SHA after the fix commit;
the implement stage does not commit).
Implementation date: 2026-12-16 (round 1), 2026-12-17 (review-r1 fixes). Host: Windows 11
`10.0.26300`, .NET SDK `11.0.101`, `win-x64`. Linux: `ghcp-0019-sdk:both` (SDK `11.0.101` plus the
NativeAOT linker), non-root `app` (uid 1654), Docker `--network none` (only `lo`), which is the local
equivalent of the `egress-deny` namespace.

This host cannot reach `api.nuget.org` and exports `CI=true`. Local restores/builds therefore run
with `NuGetAudit=false` in the process environment only, and `gate` runs with `env -u CI` because
the pinned .NET 10 SDK `10.0.405` is not installed here (`harness-compile` blocks under `CI=true`
without it). CI installs the pin and keeps the audit on; no repo file sets either variable.

**Commit headers.** Every log's `commit:` line names the commit whose tree carries the mutated code.
The round-1 logs (the implementation, generated while it was uncommitted at `f318c87`) record
`9f160ca`; the round-2 logs (the r1 hardening, generated while it was uncommitted at `9f160ca`)
record `6e12ef2`; the regenerated `hook-noop` and `tracker-bound` logs ran against `6e12ef2`. Every
`MUT.old-text` comparison therefore resolves against a commit that exists and carries the logged
line. The two review-r3 logs (`seal-pending-dropped`, `sealed-start-dropped`) were generated with
the r3 fix uncommitted at `9b16185`, so their header reads `9b16185… (dirty)`; as in round 1, the
operator replaces ` (dirty)` with the SHA of the fix commit that carries the logged line.
The two review-r5 logs (`sealed-start-no-failfast`, `manual-hook-drains`) were generated with the r5
fix uncommitted at `71f8df0`, so their header names that SHA and their `mutation:` line numbers are
the working-tree lines; the operator replaces the SHA with the fix commit that carries those lines.

## Gate runs

| Command | Exit | Result |
|---|---|---|
| `env -u CI NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx gate` (review-r3 final code, human output) | 0 | `GATE: PASS`, 19 passed, 0 failed, 0 skipped (187.98 s): `build`, `format`, `harness-compile`, 10 guards 0 findings (`egress-guard` 4 test projects), `secrets` (`no leaks`), `self-test` (112 guard cases), `test` (codec 131/0, host 146/0, each `egress: 0 violations, 2 loopback connects, 0 pending, self-check passed` [12.06 s]), `test-aot` (JIT 131/0, AOT 131/0, 30.34 MB, same egress detail [59.83 s]), `test-egress` (20 cases, 0 failed (default mode) [65.93 s]; `early-finish-flagged` has 1 pending in the report and the after-seal line), `smoke` (16 checks) |
| `env -u CI dotnet fsi build.fsx self-test` (inside the gate) | 0 | `SELF-TEST: PASS (112 cases)`; the 12 new 0002b cases are the `egress-guard.*`, `egress-report.*`, `workflow-guard.fail-egress-*` and `workflow-guard.fail-testingplatform-telemetry` lines (two of them back the `harness-ignores-violations` and `wf-setpriv` rows below) |
| `env -u CI dotnet fsi build.fsx test-egress` | 0 | 20 cases, 0 failed (default mode); green logs `seal-pending-dropped.green.txt`, `sealed-start-dropped.green.txt`, plus the round-2 `recheck-removed.green.txt`, `late-guard-removed.green.txt`, `api-public.green.txt` |
| Linux `--network none`, non-root: `dotnet fsi build.fsx test-egress --expect-denied` (review r3) | 0 | 24 cases, 0 failed (denied mode), JIT and AOT; log: `linux-x64-denied-r3.txt` (the round-1 log is `linux-x64-denied.txt`) |
| Linux `--network none`, non-root: `dotnet fsi build.fsx test-egress --expect-denied` (review r6) | 0 | 34 cases, 0 failed (denied mode), JIT and AOT; log: `linux-x64-denied-r6.txt`. The post-seal fail-fasts exit `134` (SIGABRT); every other case holds inside the namespace, including the packet-free never-stops and session-seal proofs |
| `env -u CI NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx gate` (review-r5 final code, human output; full log `Q:\.tools\.temp\gate-final.txt` on the host, not committed) | 0 | `GATE: PASS`, 19 passed, 0 failed, 0 skipped: `build` (8.38 s), `format` (24.54 s), `harness-compile` (2.50 s), 10 guards 0 findings (`egress-guard` 4 test projects), `secrets`, `self-test` (112 guard cases), `test` (codec 131/0, host 146/0, each `egress: 0 violations, 2 loopback connects, 0 pending, self-check passed`; 14.57 s), `test-aot` (JIT/AOT 131/0, 30.34 MB, 88.02 s), `test-egress` (24 cases, 0 failed; 99.20 s), `smoke` (16 checks, 12.75 s) |
| `env -u CI NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx gate` (review-r6 final code, human output; full log `C:\Users\lhan\AppData\Local\Temp\gate-r6c.txt` on the host, not committed) | 0 | `GATE: PASS`, 19 passed, 0 failed, 0 skipped: `build` (11.58 s), `format` (19.21 s), `harness-compile` (1.80 s), 10 guards 0 findings (`egress-guard` 4 test projects), `secrets`, `self-test` (112 guard cases), `test` (codec 131/0, host 146/0, each `egress: 0 violations, 2 loopback connects, 0 pending, self-check passed`; 11.99 s), `test-aot` (JIT/AOT 131/0, 30.36 MB, 63.38 s), `test-egress` (30 cases, 0 failed; 102.62 s), `smoke` (16 checks, 12.95 s) |

The Linux run is the non-root `app` user against the same mounted `~/.nuget` cache, in a container
with no network (only `lo`), so DNS cannot reach the `127.0.0.53` stub and every TEST-NET connect
fails with `ENETUNREACH`. It exercises the detector, the session-end re-check (including the
`localhost` lookup) and the canary JIT and AOT in denied mode.

## Review-r1 hardening (P1-1, P1-2)

- The detector's lifecycle entry points (`Start`, `SelfCheckAsync`, `DrainViolations`,
  `FinishSessionAsync`) are `internal`; only `TestEgressHooks`, in the same assembly, calls them.
  `LifecycleApiCanaryTests.LifecycleMethodsAreNotPublic` fails if any becomes public
  (`api-public` red log), so the review's direct early-session call cannot compile.
- The session-end re-check runs before the report is written and cannot be satisfied by another
  listener: the detector starts and stops an activity on its own probe source and requires its own
  stop callback (an `ActivitySource.HasListeners`-style check that a spoofing listener cannot make
  pass), opens a real loopback connect and resolves `localhost`. A disposed listener fails at once
  with `the activity listener is no longer registered`; the report is still written with
  `self_check: failed`, then the session throws `egress detector blind`.
  `TamperBlindCanaryTests.ListenerDisposalBlindsSession` disposes the listener by reflection; the
  `recheck-removed` red log shows the case going red when the re-check is skipped.
- A violation recorded after the report was written is kept in `LateViolations`; the real
  session-end call throws on it. `EarlyFinishCanaryTests.EndSessionEarlyCannotHideViolation` ends
  the session through reflection, makes the TEST-NET attempt and drains its own violation (the
  review's bypass); the run still fails with the `EGRESS` line. The `late-guard-removed` red log
  shows the case going red without that guard.
- In-process tampering is a documented limit (AGENTS.md points at harness-and-ci.md): a test that
  can run arbitrary code can always subvert an in-process check; the tamper canaries narrow the
  obvious paths and `egress-deny` is the kernel-level backstop.

## Review-r3 hardening (P1: finalization window)

Kept as the r3 record; review r5 below replaces the start-after-seal half (the start-time record and
`ThrowIfLate` are gone).

- The finalization order is now: await the session-end self-check, then, inside the lock that seals
  the report, read the in-flight set. `OnStarted` and `OnStopped` take the same lock, so a start
  before the seal is completed or recorded `pending`, and a start after it records a `pending`
  violation at start (`error: started_after_report`) and keeps the activity tracked so a stop is
  classified as a late violation too. A violation that lands while the report is being written fails
  the same call (`ThrowIfLate` after the write); later ones fail the next session-end call. Before
  this change the snapshot was taken before the awaited self-check, so an attempt that started in
  that await and never stopped was absent from the snapshot and the session exited clean.
- The re-check's own loopback connect and `localhost` lookup are excluded by identity: `ObserveAsync`
  sets an `AsyncLocal` marker around them and `ActivityStarted` returns on it, so they never enter
  the in-flight set (counters are unchanged). Snapshot order no longer hides them, and the pending
  rule can never attribute them to the test whose flow ran the early session end.
  Because the re-check awaits both activities' stops, neither is in flight when the seal reads the
  set, so the marker's positive effect is not separately observable on this runtime; it removes the
  multi-activity case (a second lookup, or a stop delivered after the snapshot) from the pending
  rule, and a marker left set would drop the gate activity, which is the red condition the pending
  proof asserts.
- Deterministic proof, no sleeps: `EarlyFinishCanaryTests.EndSessionEarlyCannotHideViolation`
  installs the detector's one-shot `_finalizeGate` through reflection, the finalization self-check
  awaits it, and the test starts a test-owned connect on the socket source and releases the gate.
  The pending rule must record it in the report this call writes; after the seal the test starts a
  second activity and the next `FinishSessionAsync` call must throw the `started_after_report` line.
  `early-finish-flagged` now also requires that report entry and that line, so both halves are judged
  by the gate and not only by the canary's own assertions.

## Review-r5 hardening (P1: post-seal start; P2: manual hook)

- The r3 reading was wrong for the natural session end: nothing calls `FinishSessionAsync` after the
  last real hook, so a start after the seal was recorded and then thrown away. The runtime reports
  the peer only on stop (the start tags are empty, which the goal's probe and a re-check on this
  build both show), so the start callback cannot classify an endpoint. `OnStopped` now classifies a
  stop that lands after the seal from its own tags: a loopback, unix or allowed-literal peer is
  ignored (no false positive from host teardown), and a non-loopback peer writes the `EGRESS` line
  to stderr and calls `Environment.FailFast` with the line plus `after session seal`. The process
  dies whatever the session-end path is doing; `ThrowIfLate`, `LateViolations` and
  `StartedAfterReport` are gone.
  - The remaining blind spot was a start after the seal that never stops. The r5 wording was wrong:
    the peer tags are absent only inside the `ActivityStarted` callback, and the runtime writes them
    on the live activity right after it returns (review r6 probe, JIT and AOT). What was missing was
    a reader at exit. Review r6 adds one; see "Review-r6 hardening" below.
  - `PostSealStartCanaryTests.ConnectAfterSealFailsTheProcess` starts a foreground thread that waits
    on a `FileSystemWatcher` for the report file (`$GHCP_TEST_EGRESS_DIR/Ghcp.TestEgress-<pid>.json`,
    the seal's observable, no sleep, 30 s bound; review r6 replaces the watcher with the detector's
    one-shot seal signal, because change notifications do not fire on every container mount) and then
    makes the 500 ms TEST-NET attempt. The
    natural session end writes the report, the thread wakes, the stop fails fast, and the process
    exits non-zero with the `EGRESS` line and the fail-fast message. JIT exits
    `-2146232797`, AOT `-1073740791`, both non-zero.
  - `PostSealLoopbackCanaryTests.LoopbackConnectAfterSealIsAllowed` is the same thread connecting to
    a loopback listener it creates; the process exits 0 with a clean report and the thread's marker
    (`post-seal-loopback.txt` = `ran`) proves the connect happened after the seal.
- The public `TestEgressHooks.AfterTest(TestContext)` could be called from a test body to drain the
  test's own violation and swallow the throw, after which the framework hook found nothing and the
  session exited 0. TUnit's `[AfterEvery(Test)]` runs while `TestContext.Current.Execution.Result`
  is still null in the body and held the body's result in the hook, so `DrainViolations` now
  requires that result (and the matching test identity) before it removes anything. A body call
  throws and leaves the record in place; the framework hook reports it, the test fails, and
  `FinishSessionAsync` fails on every violation no hook reported (it used to trust `FlaggedTests`).
  `EarlyFinishCanaryTests.EndSessionEarlyCannotHideViolation` makes the manual call and catches it,
  and `early-finish-flagged` required TUnit's summary to be exactly `1 total, 1 failed`; the
  `manual-hook-drains` mutation removes the gate and that case goes red with `1 total, 0 failed`.
  (Review r6 makes the session fail on every recorded violation, so the current expectation is
  `2 total, 2 failed`: the failed test plus the session-end entry.)
  - A test-owned `[After(Test)]` hook runs in the framework phase and can still call the public
    after-test hook; that remains in-process tampering (a test that can run arbitrary code), listed
    with the other limits. Review r6 closes the session-end variant of it, which the next section
    records.

## Review-r6 hardening (P1: post-seal never-stops; P2: early seal, result override)

- **A post-seal start that never stops.** `ActivityStarted` now tracks a start that lands after the
  seal too, flagged as post-seal, and `AppDomain.CurrentDomain.ProcessExit` scans the still-running
  flagged entries (`InFlightTracker.SealedActivities`). `EgressClassifier.InFlight` classifies each
  from its live activity's tags; an activity whose target tag has not landed yet is unknown and
  fails. A non-loopback or unknown target writes its `EGRESS` line to stderr and calls
  `Environment.FailFast` with `after session seal, never completed`; loopback, unix and
  allowed-literal targets are ignored, so host teardown cannot produce a false positive. The same
  scan runs in the sealed branch of `FinishSessionAsync`. The r5 wording is corrected in the goal
  probe table, harness-and-ci.md and the `FailAfterSeal` comment: the tags are empty inside the
  start callback, not on the live activity.
  - `PostSealInFlightCanaryTests.ConnectAfterSealThatNeverStopsFailsTheProcess` is the proof: the
    thread waits for the detector's one-shot seal signal and starts a connect activity on the
    runtime's source with the peer tags the runtime writes right after the start callback, and never
    stops it. No packet is sent, so the case holds inside the denied namespace too. JIT exits
    `-2146232797`, AOT `-1073740791`; stderr carries `EGRESS
    Ghcp.TestEgress.Canary.PostSealInFlightCanaryTests.ConnectAfterSealThatNeverStopsFailsTheProcess
    -> tcp 192.0.2.1:9 (after session seal, never completed)`, and the report written at the seal
    is clean with `self_check: passed` because that start was never in the snapshot.
    `exit-scan-removed` is its red log.
- **An early seal through the public session hook.** `TestEgressHooks.AfterSession` takes TUnit's
  `TestSessionContext` and refuses unless that instance is the ambient `TestSessionContext.Current`
  and `TestContext.Current` is null, which is the state TUnit produces for `[After(TestSession)]`
  (probed on this build: body `test=set session=set`, session hook `test=null session=set
  same=True`). A body call, or one from a test-owned hook, throws before anything is sealed, so the
  later attempt is still judged by the natural session end. The canary starts a test-owned connect
  activity that never stops (no packet), so the case is identical inside the denied namespace;
  `session-seal-refused` requires the pending violation in the report and TUnit's `2 total, 1
  failed`; `aftersession-unguarded` (the context check made unconditional) turns it red with `0
  pending in report`: the report is sealed clean first and the attempt lands after it, where only
  the exit scan sees it.
- **Every recorded violation fails the session.** `Recorded()` is `[.. Violations]`, not the drained
  per-test map, so a drain only fails its own test and cannot hide the record. That closes
  `Execution.OverrideResult(TestState.Passed)` (the supported TUnit API) and a test-owned
  `[After(Test)]` hook that drains and swallows. `ResultOverrideCanaryTests.
  OverriddenResultCannotHideViolation` makes the attempt and overrides itself to passed: TUnit keeps
  the test green (the summary's `2 total, 1 failed` counts only the session entry) and the run
  exits 10 with the violation in the report; `session-end-unreported-only` turns it red with
  `exit 0, summary (1, 0)`, which is the pre-fix behavior. Because the session now fails on the same
  record, the expected exit code of every canary invocation whose tests already failed moved from 2
  to 10, and `testnet-test-failed`/`early-finish-flagged` expect the session entry in the summary
  (`4 total, 4 failed` / `2 total, 2 failed`).
- Verified on win-x64 (JIT and AOT, `gate` and `test-egress`) and on linux-x64 inside
  `docker --network none` as a non-root user (JIT and AOT, 34 denied-mode cases, log
  `linux-x64-denied-r6.txt`). The post-seal fail-fasts exit `134` on Linux, which is the SIGABRT
  the runtime raises for `Environment.FailFast`; the harness asserts the message and a non-zero
  exit, not the platform code.
- The three r6 logs were generated with the fix uncommitted at `a50a561`, so their `commit:` header
  names that SHA with `(dirty)` and their `mutation:` lines are the working-tree lines. The operator
  replaces the SHA with the fix commit that carries them, as for the r3 and r5 logs.

## Probe and detector behaviour

The goal's activation probe was re-run as the canary and from real test processes:

| Observation | win-x64 | linux-x64 (`--network none`) |
|---|---|---|
| connect stop tags | `network.transport=tcp`, `network.peer.address="::ffff:192.0.2.1"` (normalized to `192.0.2.1` in the report), `network.peer.port=9` (int) | same, address already `192.0.2.1` |
| TEST-NET failure class | 500 ms cancellation, `error.type=_OTHER` | immediate `ENETUNREACH`, `error.type=network_unreachable`, elapsed ≤ 0.4 ms |
| reverse DNS (`Dns.GetHostEntry("192.0.2.1")`) | not selected (would leave the box) | exactly 1 `dns` violation, name `192.0.2.1`, error `try_again`, elapsed 1.6-2.7 ms; no forward lookup followed |
| session self-check | passed JIT and AOT | passed JIT and AOT (reports `self_check: passed`) |
| session-end re-check | listener probe, loopback connect and `localhost` lookup observed JIT and AOT; every clean `test`/`test --aot` report shows `2 loopback connects` and `1 dns lookup` | same, including inside the namespace (the log reports `self_check: passed`) |
| activity source present | yes | yes |

The detector is the `ActivityListener` on `Experimental.System.Net.Sockets`,
`Experimental.System.Net.NameResolution` and its own `Ghcp.TestEgress.Probe` source, with
`AllDataAndRecorded`; the repo feature switches (`EventSourceSupport=false`,
`MetricsSupport=false`) do not affect it. Reports are
`$GHCP_TEST_EGRESS_DIR/<assembly>-<pid>.json`; under the reference mode `<assembly>` is
`Ghcp.TestEgress`. The finalization self-check's own connect and lookup are identified by the
`AsyncLocal` marker in `ActivityStarted` and stay out of the in-flight set; the in-flight snapshot
is read after that self-check, inside the seal lock.

Hook discovery: TUnit's source generator emits `TUnit_HookRegistration` into the referenced
`Ghcp.TestEgress` assembly and TUnit loads it under JIT and NativeAOT. The evidence is the
`self_check: passed` report written by every suite process under both runners (CodecTests JIT and
AOT, HostTests JIT, canary JIT and AOT). The `tests/Directory.Build.targets` fallback is not used;
`EGRESS.detector-missing` still accepts it.

## Test / test --aot report enforcement

Every suite process writes exactly one report, and the gate detail prints it:

```text
codec: 131 tests, 0 failed (egress: 0 violations, 2 loopback connects, 0 pending, self-check passed)
host: 146 tests, 0 failed (egress: 0 violations, 2 loopback connects, 0 pending, self-check passed)
test-aot: JIT 131 tests/0 failed; AOT 131 tests/0 failed (30.34 MB); jit egress: …; aot egress: …
```

A missing report, two reports, `self_check: failed` or any violation fails the check (fixtures and
the `egress-report.*` self-test cases below). The canary runs also prove that a failing invocation
still leaves its report (`report-on-failure` reports `[1,1,1,1,1]` in both modes; the tamper cases are
in that list).

## Telemetry (P2 observation)

`DotNet.fs` and `ci.yml` set `TESTINGPLATFORM_TELEMETRY_OPTOUT=1` next to `DOTNET_CLI_TELEMETRY_OPTOUT=1`,
and the canary environment sets both. With both unset on this host, the MTP diagnostic log shows

```text
TestApplicationOptions.EnableTelemetry: True
TESTINGPLATFORM_TELEMETRY_OPTOUT environment variable: ''
DOTNET_CLI_TELEMETRY_OPTOUT environment variable: ''
Telemetry is 'ENABLED'
Telemetry collector provider: 'Microsoft.Testing.Platform.Telemetry.NopTelemetryService'
```

and the report still shows `violations: []`, `connects_total: 2`, `dns_lookups: 1`. **Not observed
on this build: the elided telemetry clause — no telemetry connect happened, because the collector
is `NopTelemetryService`.** The opt-outs are wired and required by `WF.telemetry-env`; the
"detector flags telemetry" behaviour is a statement about a build whose collector is not a no-op,
and is recorded as not exercised here, not as observed.

## Direct `dotnet test` of the canary TEST-NET class

`env -u GHCP_TEST_EGRESS_DIR dotnet test tests/Ghcp.TestEgress.Canary … --treenode-filter
"/*/Ghcp.TestEgress.Canary/TestNetCanaryTests/*"` exits `10` with `total: 4`, `failed: 4` (the three
tests plus the session-end failure the guard now raises on every recorded violation), and each
test's failure reason contains its own line, e.g.
`EGRESS Ghcp.TestEgress.Canary.TestNetCanaryTests.RawSocketConnectFails -> tcp 192.0.2.1:9 (_OTHER)`.
The test bodies catch their exceptions and pass, so only the hooks can produce those failures. The
report is written under the OS temp directory when the variable is unset.

## Mutation proofs

One mutation per run; every file was restored verbatim and the green run re-executed. Logs are raw
stdout+stderr under `docs/evidence/0002b-test-egress-guard/mutations/`. TUnit prints a parameterized
argument's dots as `·` on the console, so the cited names below copy that rendering. Four of the
round-1 `test-egress` logs end at 14 cases because they predate the three tamper canaries;
`hook-noop` was regenerated after review r2 and ends at 20. The `late-guard-removed` and
`sealed-start-dropped` rows record runs against the pre-r5 code (`ThrowIfLate` and
`StartedAfterReport`, both removed by review r5); their logs stay as history, and the r5 rows below
are the r5 behaviour. The r5 green run is 24 cases; the three r6 rows are the current behaviour and
their green run is 30 cases. The earlier logs keep the detail of the run they recorded.

| Id | Mutation | Test | Red log | Green log | Result (pre-0002c) |
|---|---|---|---|---|---|
| `classifier-ipv4` | `tests/Ghcp.TestEgress/EgressClassifier.cs:75` allows every IPv4 | `Ghcp.CodecTests.EgressClassifierTests.ConnectIsViolation(192·0·2·1)` | [red](0002b-test-egress-guard/mutations/classifier-ipv4.red.txt) | [green](0002b-test-egress-guard/mutations/classifier-ipv4.green.txt) | red |
| `classifier-dns-literal` | `tests/Ghcp.TestEgress/EgressClassifier.cs:87` widens the loopback-literal DNS check to every literal | `Ghcp.CodecTests.EgressClassifierTests.DnsIsViolation(8·8·8·8)` | [red](0002b-test-egress-guard/mutations/classifier-dns-literal.red.txt) | [green](0002b-test-egress-guard/mutations/classifier-dns-literal.green.txt) | red |
| `attribution-dropped` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:235` records `<no test context>` unconditionally | `harness:egress.jit.testnet-attributed` | [red](0002b-test-egress-guard/mutations/attribution-dropped.red.txt) | [green](0002b-test-egress-guard/mutations/attribution-dropped.green.txt) | red |
| `hook-noop` | `tests/Ghcp.TestEgress/TestEgressHooks.cs:20` makes the hook's throw condition false | `harness:egress.jit.testnet-test-failed` | [red](0002b-test-egress-guard/mutations/hook-noop.red.txt) | [green](0002b-test-egress-guard/mutations/hook-noop.green.txt) | red |
| `pending-removed` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:167` removes the pending rule | `harness:egress.jit.pending-flagged` | [red](0002b-test-egress-guard/mutations/pending-removed.red.txt) | [green](0002b-test-egress-guard/mutations/pending-removed.green.txt) | red |
| `tracker-bound` | `tests/Ghcp.TestEgress/InFlightTracker.cs:96` clears the in-flight set on timeout | `Ghcp.CodecTests.InFlightTrackerTests.StillInFlightAfterBoundIsPending` | [red](0002b-test-egress-guard/mutations/tracker-bound.red.txt) | [green](0002b-test-egress-guard/mutations/tracker-bound.green.txt) | red |
| `report-after-throw` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:202` writes the report only after the session checks that throw | `harness:egress.jit.report-on-failure` | [red](0002b-test-egress-guard/mutations/report-after-throw.red.txt) | [green](0002b-test-egress-guard/mutations/report-after-throw.green.txt) | red |
| `selfcheck-source` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:50` misspells the socket source name | `harness:egress.jit.self-check` | [red](0002b-test-egress-guard/mutations/selfcheck-source.red.txt) | [green](0002b-test-egress-guard/mutations/selfcheck-source.green.txt) | red |
| `harness-ignores-violations` | `.harness/TestEgress.fs:144` makes the report check ignore `violations` | `harness:egress-report.one-violation` | [red](0002b-test-egress-guard/mutations/harness-ignores-violations.red.txt) | [green](0002b-test-egress-guard/mutations/harness-ignores-violations.green.txt) | red |
| `wf-setpriv` | `.harness/WorkflowGuard.fs:475` removes the `setpriv --reuid` check | `harness:workflow-guard.fail-egress-no-setpriv` | [red](0002b-test-egress-guard/mutations/wf-setpriv.red.txt) | [green](0002b-test-egress-guard/mutations/wf-setpriv.green.txt) | red |
| `recheck-removed` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:194` skips the session-end re-check | `harness:egress.jit.tamper-blind-fails` | [red](0002b-test-egress-guard/mutations/recheck-removed.red.txt) | [green](0002b-test-egress-guard/mutations/recheck-removed.green.txt) | red |
| `late-guard-removed` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:173` disables the post-report violation guard | `harness:egress.jit.early-finish-flagged` | [red](0002b-test-egress-guard/mutations/late-guard-removed.red.txt) | [green](0002b-test-egress-guard/mutations/late-guard-removed.green.txt) | red |
| `api-public` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:160` makes `FinishSessionAsync` public | `harness:egress.jit.lifecycle-api-internal` | [red](0002b-test-egress-guard/mutations/api-public.red.txt) | [green](0002b-test-egress-guard/mutations/api-public.green.txt) | red |
| `seal-pending-dropped` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:210` makes the seal read an empty in-flight set (the pre-fix outcome for the window's activity) | `harness:egress.jit.early-finish-flagged` | [red](0002b-test-egress-guard/mutations/seal-pending-dropped.red.txt) | [green](0002b-test-egress-guard/mutations/seal-pending-dropped.green.txt) | red |
| `sealed-start-dropped` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:441` discards the start-after-seal violation | `harness:egress.aot.early-finish-flagged` | [red](0002b-test-egress-guard/mutations/sealed-start-dropped.red.txt) | [green](0002b-test-egress-guard/mutations/sealed-start-dropped.green.txt) | red |
| `sealed-start-no-failfast` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:556` records a sealed-stop violation instead of failing the process | `harness:egress.jit.post-seal-start-fails` | [red](0002b-test-egress-guard/mutations/sealed-start-no-failfast.red.txt) | [green](0002b-test-egress-guard/mutations/sealed-start-no-failfast.green.txt) | red |
| `manual-hook-drains` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:185` makes the drain's after-test gate unconditional, so a test body consumes its own violation | `harness:egress.jit.early-finish-flagged` | [red](0002b-test-egress-guard/mutations/manual-hook-drains.red.txt) | [green](0002b-test-egress-guard/mutations/manual-hook-drains.green.txt) | red |
| `exit-scan-removed` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:97` removes the `ProcessExit` registration, so a post-seal start whose stop never arrives is never read | `harness:egress.jit.post-seal-inflight-fails` | [red](0002b-test-egress-guard/mutations/exit-scan-removed.red.txt) | [green](0002b-test-egress-guard/mutations/exit-scan-removed.green.txt) | red |
| `aftersession-unguarded` | `tests/Ghcp.TestEgress/TestEgressHooks.cs:41` makes the session hook's current-test check unconditional, so a test body seals the session early | `harness:egress.jit.session-seal-refused` | [red](0002b-test-egress-guard/mutations/aftersession-unguarded.red.txt) | [green](0002b-test-egress-guard/mutations/aftersession-unguarded.green.txt) | red |
| `session-end-unreported-only` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:306` makes the session-end check read only the drained record, so a test result override hides its violation | `harness:egress.jit.result-override-flagged` | [red](0002b-test-egress-guard/mutations/session-end-unreported-only.red.txt) | [green](0002b-test-egress-guard/mutations/session-end-unreported-only.green.txt) | red |

Observed red lines (excerpts from the logs; the logs are the authority):

- `classifier-ipv4`: `failed ConnectIsViolation(192·0·2·1)` … `total: 26`, `failed: 7`; green `passed
  [+26/x0/?0]`.
- `classifier-dns-literal`: `failed DnsIsViolation(8·8·8·8)` … `total: 27`, `failed: 6` (the five
  parameterized cases plus the session-end `EGRESS <no test context> -> dns localhost` the widened
  classifier produces); green `passed [+26/x0/?0]`.
- `hook-noop`: `FAIL egress.jit.testnet-flagged (exit 0, 3 connect violations at 192.0.2.1:9)`,
  `FAIL egress.jit.testnet-attributed (3/3 attributed, 0/3 EGRESS lines)` and `FAIL
  egress.jit.testnet-test-failed (summary Some (3, 0), 0/3 EGRESS lines)`, same for AOT;
  `TEST-EGRESS: FAIL (20 cases, 6 failed (default mode))`; green `TEST-EGRESS: PASS (20 cases, 0
  failed (default mode))`.
- `tracker-bound`: `failed StillInFlightAfterBoundIsPending`, `total: 2`, `failed: 1`; green
  `passed [+2/x0/?0]`, `total: 2`, `failed: 0`.
- `recheck-removed`: `FAIL egress.jit.tamper-blind-fails (exit 0, blind message false, self_check
  failed false, 1 reports)`, same for AOT; `TEST-EGRESS: FAIL (20 cases, 2 failed)`.
- `late-guard-removed`: `FAIL egress.jit.early-finish-flagged (exit 0, EGRESS line false, 1
  reports)`, same for AOT; `TEST-EGRESS: FAIL (20 cases, 2 failed)`.
- `api-public`: `FAIL egress.jit.lifecycle-api-internal (exit 2, 1 reports)`, same for AOT;
  `TEST-EGRESS: FAIL (20 cases, 2 failed)`.
- `seal-pending-dropped`: `FAIL egress.jit.pending-flagged (exit 0, 0 pending, 0 attributed)` and
  `FAIL egress.jit.early-finish-flagged (exit 2, EGRESS line false, 0 pending in report, after-seal
  line false, 1 reports)`, same for AOT; `TEST-EGRESS: FAIL (20 cases, 4 failed (default mode))`;
  green `TEST-EGRESS: PASS (20 cases, 0 failed (default mode))`. The window's activity is dropped by
  the seal and the report is clean for it, which is the pre-fix outcome for that path.
- `sealed-start-dropped`: `FAIL egress.jit.early-finish-flagged (exit 2, EGRESS line false, 1 pending
  in report, after-seal line false, 1 reports)`, same for AOT, so the pending half still passes and
  only the start-after-seal half goes red; `TEST-EGRESS: FAIL (20 cases, 2 failed (default mode))`;
  green `TEST-EGRESS: PASS (20 cases, 0 failed (default mode))`.
- `sealed-start-no-failfast`: only `FAIL egress.{jit,aot}.post-seal-start-fails (exit 0, EGRESS line
  false, after-seal message false, 1 reports)`; `TEST-EGRESS: FAIL (24 cases, 2 failed (default
  mode))`; green `TEST-EGRESS: PASS (24 cases, 0 failed (default mode))` with
  `post-seal-start-fails (exit -2146232797, …)` in JIT and `(exit -1073740791, …)` in AOT.
- `manual-hook-drains`: only `FAIL egress.{jit,aot}.early-finish-flagged (exit 0, EGRESS line false,
  1 pending in report, summary Some (1, 0), 1 reports)` — the body's manual call consumed the
  violation, the test passed, and nothing was left to fail the session; `TEST-EGRESS: FAIL (24
  cases, 2 failed (default mode))`; green `TEST-EGRESS: PASS (24 cases, 0 failed (default mode))`.
- `exit-scan-removed`: only `FAIL egress.{jit,aot}.post-seal-inflight-fails (exit 0, EGRESS line
  false, never-completed message false, 1 reports)` — the process exits normally over the
  still-running TEST-NET connect; `TEST-EGRESS: FAIL (30 cases, 2 failed (default mode))`; green
  `TEST-EGRESS: PASS (30 cases, 0 failed (default mode))`.
- `aftersession-unguarded`: only `FAIL egress.jit.session-seal-refused (exit -2146232797, EGRESS
  line true, 0 pending in report, summary Some (1, 0), 1 reports)` and the AOT line with
  `(exit -1073740791, …, summary None, 1 reports)` — the body's manual call sealed a clean report,
  the activity landed after it, and the exit scan printed the unknown-target line, so the run fails
  but the report no longer carries the pending violation; `TEST-EGRESS: FAIL (30 cases, 2 failed
  (default mode))`; green `TEST-EGRESS: PASS (30 cases, 0 failed (default mode))`.
- `session-end-unreported-only`: `FAIL egress.{jit,aot}.result-override-flagged (exit 0, 1
  violations, summary Some (1, 0), 1 reports)` — the override drained the only violation and the
  session exited clean, which is the pre-fix bypass. The same mutation reverts the other exit
  codes the r6 fix changed: `testnet-flagged (exit 2, …)`, `testnet-test-failed (summary Some (3,
  3), …)`, `early-finish-flagged (exit 2, …, summary Some (1, 1), …)`; `TEST-EGRESS: FAIL (30
  cases, 8 failed (default mode))`; green `TEST-EGRESS: PASS (30 cases, 0 failed (default mode))`.

**Log-name note (P1-3).** TUnit 1.94.1 has no console mode that prints
`Namespace.Class.Method(args)` as one string: `--output detailed`, `--log-level Trace`, the
`--diagnostic` log and `--report-trx` were each checked while regenerating these logs. A failed
`ConnectIsViolation(192·0·2·1)` block prints the display text `failed ConnectIsViolation(192·0·2·1)`
and the fully qualified stack frame
`at Ghcp.CodecTests.EgressClassifierTests.ConnectIsViolation(String address)`. The cites above use
the 0002c grammar — the display text character-for-character and the class confirmed by that stack
frame inside the same failure block.

## CI mutation list for `mut/0002b`

The operator applies one block per branch, pushes, records the `tier1` linux-x64 and `egress-deny`
run ids, and restores the line before the next branch. Each block is the log's `mutation:` line and
its single `-`/`+` pair. The coordinates below are the **current tree** (the round-1 logs keep the
coordinates they ran at; the detector file was hardened after them, so four round-1 rows moved):

| Id | Current line | Old | New |
|---|---|---|---|
| `classifier-ipv4` | `tests/Ghcp.TestEgress/EgressClassifier.cs:90` | `&& IPAddress.IsLoopback(peer)` | `&& peer.AddressFamily == AddressFamily.InterNetwork` |
| `classifier-dns-literal` | `tests/Ghcp.TestEgress/EgressClassifier.cs:102` | `if (IsLoopbackName(name))` | `if (IPAddress.TryParse(name, out _))` |
| `attribution-dropped` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:514` | `var test = CaptureTest();` | `var test = NoTestContext;` |
| `hook-noop` | `tests/Ghcp.TestEgress/TestEgressHooks.cs:21` | `if (violations.Count > 0)` | `if (violations.Count < 0)` |
| `pending-removed` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:242` | `var pending = Tracker.PendingViolations();` | `IReadOnlyList<EgressViolation> pending = [];` |
| `tracker-bound` | `tests/Ghcp.TestEgress/InFlightTracker.cs:100` | `catch (TimeoutException)` | `catch (TimeoutException) { lock (_gate) { _inFlight.Clear(); } }` |
| `report-after-throw` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:279` | `TestEgressReportWriter.Write(report);` | `if (blindDetail is null && recorded.Length == 0) { TestEgressReportWriter.Write(report); }` |
| `selfcheck-source` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:73` | `source.Name == EgressClassifier.SocketsSource` | `source.Name == "Experimental.System.Net.Socket"` |
| `harness-ignores-violations` | `.harness/TestEgress.fs:169` | `elif not summary.Violations.IsEmpty then` | `elif summary.Violations.Length < 0 then` |
| `wf-setpriv` | `.harness/WorkflowGuard.fs:475` | `"setpriv --reuid"` | (removed) |
| `recheck-removed` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:223` | `var failure = await ObserveAsync(requireDns: true, finalizing: true).ConfigureAwait(false);` | `string? failure = null;` |
| `api-public` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:203` | `internal static async Task FinishSessionAsync()` | `public static async Task FinishSessionAsync()` |
| `sealed-start-no-failfast` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:589` | `FailAfterSeal(late, neverCompleted: false);` | `_ = late;` |
| `manual-hook-drains` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:191` | `private static bool AfterTestBody(TestContext context) => context.Execution.Result is not null;` | `private static bool AfterTestBody(TestContext context) => true;` |
| `exit-scan-removed` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:97` | `AppDomain.CurrentDomain.ProcessExit += OnProcessExit;` | `// mutation: AppDomain.CurrentDomain.ProcessExit += OnProcessExit;` |
| `aftersession-unguarded` | `tests/Ghcp.TestEgress/TestEgressHooks.cs:41` | `TestContext.Current is not null` | `false` |
| `session-end-unreported-only` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:306` | `private static EgressViolation[] Recorded() => [.. Violations];` | `private static EgressViolation[] Recorded() => [.. ViolationsByTest.Values.SelectMany(list => list)];` |

The `seal-pending-dropped` proof row is the `pending-removed` block (it was run locally for the seal
assertion, so the operator does not repeat it as a separate branch).

The contract's `mut/0002b` failure control is one of these blocks on a pushed branch: it must turn
`tier1` linux-x64 and `egress-deny` red. Operator run `49941090496` applied the `classifier-ipv4`
block and turned `tier1` linux-x64 and `egress-deny` red. Two round-2 operator branches on
`43398ca` plus one line were also run:

- `49952520257` (`ba8b11e`, `hook-noop`): linux-x64, win-x64, osx-arm64 and `egress-deny` red with
  `FAIL egress.{jit,aot}.testnet-{flagged,attributed,test-failed}`; the `egress-deny` JSON reads
  `24 cases, 8 failed (denied mode)`; `test` and `test-aot` green.
- `49952530472` (`3fa9583`, `tracker-bound`): the same four jobs red with `JIT 131 tests/1 failed;
  AOT 131 tests/1 failed` and `egress.{jit,aot}.pending-flagged (exit 0, 0 pending)`.

The earlier `hook-noop` run `49941080294` proves nothing: its mutation did not compile (it edited
only line 18 and left `violations` undefined), and is superseded by `49952520257`.

## mut/0002b local equivalent

The local stand-in for the contract's branch: a temporary HostTests test calls
`http://192.0.2.1:9/` with a 500 ms `ConnectTimeout`, catches every exception, and the suite then
fails only through the hook. The log `mut-0002b-local.txt` shows exit `2`, `total: 147`,
`failed: 1`, and

```text
EGRESS Ghcp.HostTests.EgressViolationProbeTests.NonLoopbackCallIsFlagged -> tcp 192.0.2.1:9 (_OTHER)
```

The temporary file was removed; the final tree has no probe. The real `tier1` linux-x64 and
`egress-deny` runs on the `mut/0002b` branch are the operator's CI checks: run `49941090496` for
`classifier-ipv4`, run `49952520257` for `hook-noop` and run `49952530472` for `tracker-bound`.

## Residual risks and limits

- Not seen by the detector: native code (P/Invoke `connect`, WinHTTP, WAM, msalruntime), QUIC/HTTP3
  (msquic), child processes, unconnected UDP `SendTo`, and sockets from a foreign
  `SafeSocketHandle`. The Linux `egress-deny` job backstops the first four on Linux; Windows-only
  native paths (0019/0019a) have no OS-level backstop and rely on their seams being faked.
- Attribution needs a flowing `ExecutionContext`; work queued with `Unsafe*` APIs or started from
  class/assembly hooks is `<no test context>` and still fails the session.
- A non-loopback attempt that *stops* after the report was written (an early session end, or an
  activity started after the seal) prints its `EGRESS` line and calls `Environment.FailFast` with
  `after session seal`, so the exit code is the authority and the already-written report is the
  pre-seal snapshot. `post-seal-start-fails` asserts the fail-fast (`sealed-start-no-failfast` is its
  red log), `early-finish-flagged` asserts that a violation recorded before the seal is reported
  even when the test body called the hook and caught the throw (`manual-hook-drains` is its red
  log), and `post-seal-loopback-clean` asserts the loopback control.
- A start after the seal whose stop never arrives is judged by the `ProcessExit` scan from the live
  activity's tags, with "after session seal, never completed" (`post-seal-inflight-fails`,
  `exit-scan-removed`). An entry whose target tag has not landed by the scan is treated as unknown
  and fails, so the scan is fail-closed; it can name only a peer the runtime has tagged. A process
  that dies in a way that skips `ProcessExit` handlers (a hard kill, a native crash) still leaves
  no exit judgement, which is the remaining gap for that case.
- In-process tampering: a test that can run arbitrary code can dispose the listener by reflection,
  call internal members, register an earlier listener that takes the sampling, or call the public
  hook from a test-owned after-test hook (a finished phase). The supported surfaces no longer
  bypass it: the drain refuses a body call, the session hook refuses unless TUnit's own hook runs
  it, and the session fails on every recorded violation, so `Execution.OverrideResult` cannot hide
  one. The session-end re-check, the internal lifecycle surface and the four tamper canaries narrow
  reflection too (a disposed listener, an early session end, an early seal and a public lifecycle
  method all fail), but they are not a sandbox. `egress-deny`, where the kernel refuses every
  non-loopback connect, is the backstop.
- `egress-deny` is **not yet a required check**: `main` has no branch protection
  (`GET .../branches/main/protection` returns 404). **The repository owner must make `egress-deny`
  a required check**; until then "required" is a convention, and the job is only as binding as the
  branch rules.
- The telemetry clause is not exercised on this build (`NopTelemetryService`, see above); the
  opt-out wiring is what is verified.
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
