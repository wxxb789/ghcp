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
line.

## Gate runs

| Command | Exit | Result |
|---|---|---|
| `env -u CI NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx gate` (final code, human output) | 0 | `GATE: PASS`, 19 passed, 0 failed, 0 skipped (273.20 s): `build`, `format`, `harness-compile`, 10 guards 0 findings (`egress-guard` 4 test projects), `secrets` (`no leaks`), `self-test` (112 guard cases), `test` (codec 131/0, host 146/0, each `egress: 0 violations, 2 loopback connects, 0 pending, self-check passed`), `test-aot` (JIT 131/0, AOT 131/0, 30.34 MB, same egress detail), `test-egress` (20 cases, 0 failed (default mode) [79.58 s]), `smoke` (16 checks) |
| `env -u CI dotnet fsi build.fsx self-test` (inside the gate) | 0 | `SELF-TEST: PASS (112 cases)`; the 12 new 0002b cases are the `egress-guard.*`, `egress-report.*`, `workflow-guard.fail-egress-*` and `workflow-guard.fail-testingplatform-telemetry` lines (two of them back the `harness-ignores-violations` and `wf-setpriv` rows below) |
| `env -u CI dotnet fsi build.fsx test-egress` | 0 | 20 cases, 0 failed (default mode); green logs `recheck-removed.green.txt`, `late-guard-removed.green.txt`, `api-public.green.txt` |
| Linux `--network none`, non-root: `dotnet fsi build.fsx test-egress --expect-denied` | 0 | 24 cases, 0 failed (denied mode); log: `linux-x64-denied.txt` |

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
`Ghcp.TestEgress`.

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
still leaves its report (`report-on-failure` reports `[1,1,1,1]` in both modes; the tamper cases are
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
"/*/Ghcp.TestEgress.Canary/TestNetCanaryTests/*"` exits `2` with `total: 3`, `failed: 3`, and each
test's failure reason contains its own line, e.g.
`EGRESS Ghcp.TestEgress.Canary.TestNetCanaryTests.RawSocketConnectFails -> tcp 192.0.2.1:9 (_OTHER)`.
The test bodies catch their exceptions and pass, so only the `[AfterEvery(Test)]` hook can produce
those failures. The report is written under the OS temp directory when the variable is unset.

## Mutation proofs

One mutation per run; every file was restored verbatim and the green run re-executed. Logs are raw
stdout+stderr under `docs/evidence/0002b-test-egress-guard/mutations/`. TUnit prints a parameterized
argument's dots as `·` on the console, so the cited names below copy that rendering. Four of the
round-1 `test-egress` logs end at 14 cases because they predate the three tamper canaries;
`hook-noop` was regenerated after review r2 and ends at 20. Their red/green results are otherwise
unchanged, and the 20-case green run is the gate row above.

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| `classifier-ipv4` | `tests/Ghcp.TestEgress/EgressClassifier.cs:75` allows every IPv4 | `Ghcp.CodecTests.EgressClassifierTests.ConnectIsViolation(192·0·2·1)` | [red](mutations/classifier-ipv4.red.txt) | [green](mutations/classifier-ipv4.green.txt) | red |
| `classifier-dns-literal` | `tests/Ghcp.TestEgress/EgressClassifier.cs:87` widens the loopback-literal DNS check to every literal | `Ghcp.CodecTests.EgressClassifierTests.DnsIsViolation(8·8·8·8)` | [red](mutations/classifier-dns-literal.red.txt) | [green](mutations/classifier-dns-literal.green.txt) | red |
| `attribution-dropped` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:235` records `<no test context>` unconditionally | `harness:egress.jit.testnet-attributed` | [red](mutations/attribution-dropped.red.txt) | [green](mutations/attribution-dropped.green.txt) | red |
| `hook-noop` | `tests/Ghcp.TestEgress/TestEgressHooks.cs:20` makes the hook's throw condition false | `harness:egress.jit.testnet-test-failed` | [red](mutations/hook-noop.red.txt) | [green](mutations/hook-noop.green.txt) | red |
| `pending-removed` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:167` removes the pending rule | `harness:egress.jit.pending-flagged` | [red](mutations/pending-removed.red.txt) | [green](mutations/pending-removed.green.txt) | red |
| `tracker-bound` | `tests/Ghcp.TestEgress/InFlightTracker.cs:96` clears the in-flight set on timeout | `Ghcp.CodecTests.InFlightTrackerTests.StillInFlightAfterBoundIsPending` | [red](mutations/tracker-bound.red.txt) | [green](mutations/tracker-bound.green.txt) | red |
| `report-after-throw` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:202` writes the report only after the session checks that throw | `harness:egress.jit.report-on-failure` | [red](mutations/report-after-throw.red.txt) | [green](mutations/report-after-throw.green.txt) | red |
| `selfcheck-source` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:50` misspells the socket source name | `harness:egress.jit.self-check` | [red](mutations/selfcheck-source.red.txt) | [green](mutations/selfcheck-source.green.txt) | red |
| `harness-ignores-violations` | `.harness/TestEgress.fs:144` makes the report check ignore `violations` | `harness:egress-report.one-violation` | [red](mutations/harness-ignores-violations.red.txt) | [green](mutations/harness-ignores-violations.green.txt) | red |
| `wf-setpriv` | `.harness/WorkflowGuard.fs:475` removes the `setpriv --reuid` check | `harness:workflow-guard.fail-egress-no-setpriv` | [red](mutations/wf-setpriv.red.txt) | [green](mutations/wf-setpriv.green.txt) | red |
| `recheck-removed` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:194` skips the session-end re-check | `harness:egress.jit.tamper-blind-fails` | [red](mutations/recheck-removed.red.txt) | [green](mutations/recheck-removed.green.txt) | red |
| `late-guard-removed` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:173` disables the post-report violation guard | `harness:egress.jit.early-finish-flagged` | [red](mutations/late-guard-removed.red.txt) | [green](mutations/late-guard-removed.green.txt) | red |
| `api-public` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:160` makes `FinishSessionAsync` public | `harness:egress.jit.lifecycle-api-internal` | [red](mutations/api-public.red.txt) | [green](mutations/api-public.green.txt) | red |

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
| `classifier-ipv4` | `tests/Ghcp.TestEgress/EgressClassifier.cs:75` | `&& IPAddress.IsLoopback(peer)` | `&& peer.AddressFamily == AddressFamily.InterNetwork` |
| `classifier-dns-literal` | `tests/Ghcp.TestEgress/EgressClassifier.cs:87` | `if (IsLoopbackName(name))` | `if (IPAddress.TryParse(name, out _))` |
| `attribution-dropped` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:351` | `var test = CaptureTest();` | `var test = NoTestContext;` |
| `hook-noop` | `tests/Ghcp.TestEgress/TestEgressHooks.cs:20` | `if (violations.Count > 0)` | `if (violations.Count < 0)` |
| `pending-removed` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:165` | `var pending = Tracker.PendingViolations();` | `IReadOnlyList<EgressViolation> pending = [];` |
| `tracker-bound` | `tests/Ghcp.TestEgress/InFlightTracker.cs:96` | `catch (TimeoutException)` | `catch (TimeoutException) { lock (_gate) { _inFlight.Clear(); } }` |
| `report-after-throw` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:235` | `TestEgressReportWriter.Write(report);` | `if (blindDetail is null && unattributed.Length == 0) { TestEgressReportWriter.Write(report); }` |
| `selfcheck-source` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:60` | `source.Name == EgressClassifier.SocketsSource` | `source.Name == "Experimental.System.Net.Socket"` |
| `harness-ignores-violations` | `.harness/TestEgress.fs:153` | `elif not summary.Violations.IsEmpty then` | `elif summary.Violations.Length < 0 then` |
| `wf-setpriv` | `.harness/WorkflowGuard.fs:475` | `"setpriv --reuid"` | (removed) |
| `recheck-removed` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:194` | `var failure = await ObserveAsync(requireDns: true).ConfigureAwait(false);` | `string? failure = null;` |
| `late-guard-removed` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:173` | `if (late.Length > 0)` | `if (late.Length < 0)` |
| `api-public` | `tests/Ghcp.TestEgress/TestEgressDetector.cs:160` | `internal static async Task FinishSessionAsync()` | `public static async Task FinishSessionAsync()` |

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
- A violation recorded after the report was written (an early session end) fails the session through
  the exception and exit code. The report already written is the pre-guard snapshot and shows
  `violations: []` on that path, so the exit code is the authority; `early-finish-flagged` and
  `late-guard-removed` assert the failure.
- In-process tampering: a test that can run arbitrary code can dispose the listener by reflection,
  call internal members, or register an earlier listener that takes the sampling. The session-end
  re-check, the internal lifecycle surface and the three tamper canaries narrow it (a disposed
  listener, an early session end and a public lifecycle method all fail), but they are not a
  sandbox. `egress-deny`, where the kernel refuses every non-loopback connect, is the backstop.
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
