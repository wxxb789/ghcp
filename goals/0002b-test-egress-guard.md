# 0002b - Test egress guard: in-process detector, canary, offline CI job

Status: Ready
Prerequisite: 0003 accepted (merged as `77be7bc`)
Merge order: 0002b and then [0002c](0002c-mutation-evidence-guard.md) both merge to `main` before the
next feature goal merges. 0004, 0004b, 0019a and every later lane rebase onto them and must pass their
checks. 0019 is already on `main` (`d0b7298`), so its tests (`M365*Tests`, `FakeM365Broker`) are
checked by this goal (failure control, "test already on `main`"). 0002b is mergeable alone.
Design: [harness-and-ci](../docs/design/harness-and-ci.md) (command list, guard table, "Test egress guard",
CI workflows), [aot-and-dependencies](../docs/design/aot-and-dependencies.md) (test strategy, package rows),
[security](../docs/design/security.md) ("tests never leave loopback" and its canary carve-out)

## Why

The owner's directive is to fix the class of failure, not individual cases. Two lanes (0004, 0004b)
shipped green tests that made real outbound connections: `api.github.com:443`, and
`aur.archlinux.org` with 9 GETs per HostTests run. `MockBaseGuard` only sees HttpClients built by
the fixture, so neither was caught.

After this goal:

- every connect and DNS lookup the test process makes is classified, and the offending test is named;
- the test run fails on the first non-loopback attempt;
- CI runs the suites in a network namespace that has only loopback.

The mutation-evidence half of the original contract moved to 0002c.

## Activation probe (2026-12-17, this host; reviewer re-run the same day)

Host: Windows 11 Enterprise 10.0.26300, SDK 11.0.101 (commit `d203efbcc9`), runtime
Microsoft.NETCore.App 11.0.1, win-x64. The probe was a throwaway console app in the OS temp dir. It
used the repo's feature switches (`EventSourceSupport=false`, `MetricsSupport=false`,
`HttpActivityPropagationSupport=false`, `UseSystemResourceKeys=true`, `InvariantGlobalization`) and
ran JIT and NativeAOT (`PublishAot`, 0 IL warnings).

| Mechanism | JIT | NativeAOT | Payload / finding |
|---|---|---|---|
| `EventListener` on `System.Net.Sockets` / `System.Net.Http` / `System.Net.NameResolution`, repo switches | **no events** (`EventSource.IsSupported` = False) | **no events** | n/a |
| Same listener with `EventSourceSupport=true` | events | events | `ConnectStart.address` is a serialized `SocketAddress` blob. There is no test identity, and the start and stop events can arrive on different threads |
| `ActivityListener` on `Experimental.System.Net.Sockets` (`...Sockets.Connect`) and `Experimental.System.Net.NameResolution` (`...DnsLookup`), repo switches | **fires** | **fires**, identical | Start tags are empty. On stop: `network.peer.address`, `network.peer.port`, `network.transport` (`tcp`/`udp`/`unix`), `network.type`, and `error.type` on failure (`connection_refused`, `_OTHER` for cancel). DNS stop: `dns.question.name`. An `AsyncLocal` set by the test is visible in `ActivityStarted`; `ActivityStopped` may lose it |
| Paths seen (author and reviewer) | TcpClient, including the sync ctor; raw `Socket` connect: sync, async, APM, SAEA, `DnsEndPoint`; SocketsHttpHandler, including HTTP/2 and a custom `ConnectCallback` socket; connected UDP; Unix socket; sync and async `Dns.*` | author's cases identical | |
| `Dns.GetHostEntry(IPAddress.Parse("8.8.8.8"))` | `DnsLookup` with `dns.question.name=8.8.8.8` (a PTR query that leaves the box), then a forward lookup | not probed | so an IP literal in `DnsLookup` is a reverse lookup |
| `Dns.GetHostAddresses("192.0.2.1")` | no activity (literal short-circuit) | not probed | |
| A `ConnectAsync` still in flight at process exit | start and no stop; the start callback sees no tags, but the runtime sets `network.peer.address`/`port`/`transport` (or `dns.question.name`) on the live activity right after it returns, and a `ProcessExit` sweep reads them (reviewer probe, JIT and AOT) | same | a start before the seal is the pending rule; a start after it is judged at exit (`after session seal, never completed`) |
| Unconnected `UdpClient.Send(dgram, endpoint)` | not seen | not seen | blind spot |
| QUIC / HTTP/3 (msquic) | not probed | not probed | assumed blind spot |

Decision: the detector is an `ActivityListener` on those two sources.

- The `EventListener` route would require turning `EventSourceSupport` on in the test projects. The
  suites would then diverge from the product's AOT configuration, and the route still yields a raw
  address blob with no test identity.
- A shared `SocketsHttpHandler.ConnectCallback` is rejected because a test that builds its own client
  or socket bypasses it. The activity already covers SocketsHttpHandler connects.
- The detector does detection only. Prevention belongs to the OS-level CI job.

The implementer re-runs the probe as the canary suite on linux-x64 (non-root container, JIT and AOT)
and on osx-arm64 (CI), covering the reverse-DNS and pending rows under AOT too. The observed tag sets
go into the evidence file.

## Scope

### A1. Detector library `tests/Ghcp.TestEgress/`

The project is a class library with `IsAotCompatible=true`, namespace `Ghcp.TestEgress`, and a
reference to `TUnit.Core` only. It is added to `Ghcp.slnx`, and `Ghcp.CodecTests` and
`Ghcp.HostTests` both reference it.

- **`TestEgressDetector`** is a process-wide `ActivityListener` restricted to the two runtime source
  names plus its own probe source, so another listener cannot switch it off.
  - `ActivityStarted` captures `TestContext.Current` into the activity's custom property and adds
    the activity to an in-flight set. The captured value is the fully qualified class, the method,
    and the arguments, or `<no test context>`. An activity that starts after the report was sealed is
    tracked too, flagged as post-seal: the pending rule never runs again, so that entry exists only
    for the stop path and the exit scan.
  - `ActivityStopped` removes the activity from the set, reads the tags and classifies them. A stop
    after the seal is classified outside the record: a loopback, unix or allowed-literal peer is
    ignored, and anything else prints the `EGRESS` line and calls `Environment.FailFast` with
    `after session seal`.
  - `AppDomain.ProcessExit` scans the still-running post-seal entries and classifies each from its
    live activity's tags: the same rule, plus an activity whose target tag has not landed yet is
    unknown and fails, with `after session seal, never completed`. So a start whose stop never
    arrives is judged at the last point the tags are readable. The scan also runs in the sealed
    branch of `FinishSessionAsync`.
  - The lifecycle entry points (`Start`, `SelfCheckAsync`, `DrainViolations`, `FinishSessionAsync`)
    are `internal`: only the TUnit hooks in the same assembly call them, so a test in another
    assembly cannot install the detector, drain a violation or end the session early.
- **`EgressClassifier`** is a pure function. There is no allowlist; a non-loopback host needs a
  contract change, not a config entry.
  - A connect is allowed only when `network.transport` is `unix`, or the peer address parses and
    `IPAddress.IsLoopback` is true (127/8, `::1`, `::ffff:127.x`). Everything else is a violation:
    `0.0.0.0`, `::`, link-local, private ranges, TEST-NET, any other address, and an unparsable
    address. A failed or cancelled connect still counts, because the detector judges attempts.
  - A DNS lookup is allowed only for `localhost`, `*.localhost`, and loopback IP literals (`127/8`,
    `::1`; observed only as reverse lookups).
  - Any other name is a violation. That covers a non-loopback IP literal (a PTR query) and a
    placeholder such as `github.api.test` resolved by a real handler.
- **Pending rule.** The in-flight bookkeeping lives in `InFlightTracker`, a pure type that takes a
  `TimeProvider`. The detector passes `TimeProvider.System`, and unit tests pass `FakeTimeProvider`.
  - At session end it awaits a `TaskCompletionSource` that is signalled when the in-flight set
    empties, bounded by `.WaitAsync(TimeSpan.FromMilliseconds(250), timeProvider)`.
  - Every connect or DNS activity still in flight after that becomes a violation with `kind:
    pending`, target `unknown, never completed`, and the test from its start context.
  - An activity that stops during the wait is classified normally.
  - The 250 ms bound and the 5 s self-check bound are fail-closed infrastructure limits, not test
    sleeps. Hitting either one is a violation or a failure, never a pass, so they cannot hide a slow
    connect. The only effect of a short bound is a false positive for a loopback activity that is
    still open at session end.
  - `InFlightTrackerTests` (CodecTests, JIT and AOT, `FakeTimeProvider`) prove two cases:
    - `StopDuringWaitIsClassified`: the activity stops after `Advance(100 ms)` and is classified as
      a `connect`;
    - `StillInFlightAfterBoundIsPending`: after `Advance(250 ms)` the activity is `pending`.

    Both register the wait before advancing.
- **Session-end re-check.** Before writing the report, `FinishSessionAsync` re-runs a self-check that
  cannot be satisfied by another listener: it starts and stops an activity on the detector's own
  probe source and requires this listener's stop callback, opens a real loopback connect, and
  resolves `localhost`. The report is still written first (`self_check: failed`), then the session
  fails with `egress detector blind`. A disposed listener, or a runtime regression part-way through
  a run, therefore fails the run instead of leaving it silently blind. A violation recorded after
  the report was written fails the session from the second call, so ending the session early cannot
  hide it.
- **`TestEgressHooks`** (TUnit):
  - `[Before(TestSession)]` runs a **self-check**. It opens a `TcpListener` on `127.0.0.1:0`,
    connects to it, requires the detector to observe that stop with the right port within 5 s (a
    TCS, not a sleep), and requires the listener to observe a stop on its probe source. If not, the
    session fails with `egress detector blind`. This catches a renamed or removed runtime source or
    a should-listen regression in a future .NET.
  - `[AfterEvery(Test)]` fails the current test when violations are attributed to it, with one line
    per violation:
    `EGRESS <Namespace.Class.Method(args)> -> <tcp|udp|dns|pending> <address>:<port>|<name>|unknown (<error.type>)`.
  - `[After(TestSession)]` runs the pending rule, writes and flushes the report **first**, then fails
    the session on every violation the session recorded, drained or not, so a result override or a
    test-owned after-hook cannot turn a violating test green. A failing session still leaves a
    report. The hook takes TUnit's `TestSessionContext` and refuses to run unless that context is
    the ambient one and no test is current, so a test that awaits the public method from its body
    cannot seal the session early.
- **Report**: one file per test process, `$GHCP_TEST_EGRESS_DIR/<assembly>-<pid>.json`, written with
  `Utf8JsonWriter` (no reflection). With the variable unset, it is written under the OS temp dir.
  Fields:
  - `schema_version: 1`, `assembly`, `detector: "activity"`, `self_check: "passed"|"failed"`;
  - `connects_total`, `loopback_connects`, `dns_lookups`, `pending_connects`;
  - `violations[]`, each with `test`, `kind` (`connect|dns|pending`), `transport`, `address`,
    `port`, `name`, `error`, `elapsed_ms`.
- **Telemetry.** Microsoft.Testing.Platform telemetry (`Microsoft.Testing.Extensions.Telemetry`,
  already in the lock files) runs inside the test process. With telemetry on, the detector correctly
  flags it as `<no test context>`.
  - `DotNet.fs` sets `TESTINGPLATFORM_TELEMETRY_OPTOUT=1` next to `DOTNET_CLI_TELEMETRY_OPTOUT=1`
    for every child `dotnet` and every AOT test executable.
  - `ci.yml`'s workflow `env` sets both.
  - `WF.telemetry-env` is extended to require `TESTINGPLATFORM_TELEMETRY_OPTOUT: 1` (fixture
    `fail-testingplatform-telemetry`).
  - harness-and-ci.md tells developers who run `dotnet test` directly to set it, and says this is
    the guard working, not a reason for an allowlist.
- **Hook discovery.** If TUnit does not run hooks from a referenced library that test code never
  touches, under JIT or AOT, the fallback compiles `tests/Ghcp.TestEgress/*.cs` into each test
  project through `tests/Directory.Build.targets` `<Compile Include>`, with the project itself kept
  for the canary.
  - The included files are linked, so naming-guard sees each type once, under
    `tests/Ghcp.TestEgress/`. The implementer verifies that R1/R2/R5 stay green.
  - No TestHost enters through the fallback, and `lockfile-guard` still holds.
  - The evidence records which path each mode uses.

### A2. Harness enforcement

- `test` and `test --aot` set `GHCP_TEST_EGRESS_DIR=artifacts/test-egress/<run>/` and clear it first.
  They then require, per suite process:
  - exactly one report;
  - `self_check: passed`;
  - `violations: []`.
- A missing report is a FAIL (`egress detector not loaded`), and two reports for one suite is a FAIL.
- The check detail prints `egress: 0 violations, <n> loopback connects, 0 pending, self-check passed`
  per suite.

### A3. Canary suite `tests/Ghcp.TestEgress.Canary/`

The canary is an AOT-publishable TUnit executable in `Ghcp.slnx`. It declares every shipped RID in
`RuntimeIdentifiers`, so a locked solution restore fetches its ILCompiler packs (needed offline in
`egress-deny`). Every test is `[Explicit]`, so a plain `dotnet test Ghcp.slnx` never runs them.

**Carve-out (the only allowed non-loopback attempt in the repo):** a TCP SYN to TEST-NET-1
`192.0.2.1:9` (RFC 5737, never routed) with a 500 ms cancellation or `ConnectTimeout`, and only in
this suite. AGENTS.md and security.md record it by name. The reverse-DNS case sends a query, so it
runs only inside `egress-deny`, where nothing can leave.

Every canary test passes on its own when no detector is present:

- each network call is wrapped in an assertion that it throws an exception assignable to one of
  `SocketException`, `OperationCanceledException` (this includes `TaskCanceledException`) or
  `HttpRequestException`. Derived types are accepted, never an exact type, because `ConnectTimeout`
  can surface as either a cancellation or an `HttpRequestException` depending on platform and timing;
- a loopback call asserts success.

A canary test can therefore fail only because of the detector. The `[AfterEvery(Test)]` hook is
what fails it, and the TUnit failure reason it produces contains the `EGRESS` line.

Classes:

- `LoopbackCanaryTests`: `TcpClient` and `HttpClient` against an in-test loopback listener.
- `TestNetCanaryTests`: three methods against `192.0.2.1:9` (raw `Socket`, `TcpClient`,
  `new HttpClient(new SocketsHttpHandler { ConnectTimeout = 500 ms })`), each asserting the
  expected exception.
- `PendingCanaryTests`: creates a test-owned `ActivitySource("Experimental.System.Net.Sockets")`,
  starts an `Experimental.System.Net.Sockets.Connect` activity, never stops it, restores
  `Activity.Current`, and returns.
  - The detector filters by source name only, so this proves "started, never stopped -> pending,
    attributed" without a packet.
  - It behaves the same on every RID and inside the namespace.
  - No real connect races the bound.
- `ReverseDnsCanaryTests`: `Dns.GetHostEntry(IPAddress.Parse("192.0.2.1"))`, asserting a
  `SocketException`. It is selected only in denied mode.
- `TamperBlindCanaryTests`: disposes the detector's listener through reflection. The end-of-session
  re-check must fail the run with `egress detector blind` and leave a `self_check: failed` report.
- `EarlyFinishCanaryTests`: ends the session early through reflection after starting a test-owned
  connect activity through the finalization gate, then calls the public `AfterTest` hook from the
  body and catches the throw, which is the review's bypass. The hook must refuse (its drain needs
  TUnit's after-test result), so the framework hook still throws the pending violation after the
  body returns and the run exits non-zero with the `EGRESS` line.
- `PostSealStartCanaryTests`: a foreground thread waits for the detector's one-shot seal signal (a
  canary-only `Action` field it installs by reflection; invoked right after the report is published,
  so no sleep and no filesystem change notification, which do not fire on every container mount)
  and then makes the carve-out attempt with the 500 ms timeout. The stop is after the seal and must
  print its `EGRESS` line to stderr and kill the process with `Environment.FailFast` (message names
  the endpoint and "after session seal").
- `PostSealLoopbackCanaryTests`: the same seal wait, then a loopback connect and accept. It must
  exit 0 with a clean report, and the marker the thread writes proves the connect ran.
- `PostSealInFlightCanaryTests`: the same seal wait, then a start on the runtime's connect source
  with the peer tags the runtime writes right after the start callback, never stopped, so it is
  still running when the process exits. No packet is sent, so the case is identical on every RID
  and inside the namespace. The exit scan must print its `EGRESS` line and kill the process with
  `after session seal, never completed`.
- `SessionSealCanaryTests`: awaits the public `AfterSession` hook from its body and catches the
  refusal, then starts a test-owned connect activity that never stops (no packet). The natural
  session end must still report it pending, so a test cannot seal the session before its own
  attempt starts.
- `ResultOverrideCanaryTests`: makes the carve-out attempt and then overrides its own result to
  passed with the supported `TestContext.Execution.OverrideResult` API. The session must still fail
  on the recorded violation in a direct run.
- `LifecycleApiCanaryTests`: requires the four lifecycle entry points not to be public, so a test
  in another assembly cannot end the session through the supported surface.

### A4. Gate check `test-egress [--expect-denied]`

This is new, in group `tests`, module `.harness/TestEgress.fs`. It runs the canary JIT, then
publishes it NativeAOT for the host RID and runs it again.

- **Publishing.** `test-egress` always publishes the canary itself, with `DotNet.publishAotTests ...
  --no-restore`, into `artifacts/test-egress-canary/<rid>/`, the same way `test --aot` publishes
  CodecTests. `build.fsx publish` does not publish the canary, and `--no-publish` does not apply to
  `test-egress` (it governs only `smoke`'s product binaries).
- This works offline because the earlier `dotnet restore Ghcp.slnx --locked-mode` ran with network.
  The canary declares every shipped RID, so that restore placed its ILCompiler and runtime packs in
  `~/.nuget/packages`. `egress-deny` therefore needs no network for the canary publish. If it does
  need network, that is a failure-control case: move the step before the namespace.

- Each class is its own invocation with `--treenode-filter /*/Ghcp.TestEgress.Canary/<Class>/*`.
  An explicit class filter is how TUnit selects `[Explicit]` tests; the implementer verifies this
  and records it.
- It prints one `PASS|FAIL <case>` line per case, with `<m>` = `jit|aot`:

| Case | Requires |
|---|---|
| `egress.<m>.loopback-clean` | exit 0, 0 violations, at least 2 loopback connects |
| `egress.<m>.testnet-flagged` | exit 10 (TUnit reports the test session failure); exactly 3 `connect` violations at `192.0.2.1:9` |
| `egress.<m>.testnet-attributed` | each names its own `Ghcp.TestEgress.Canary.TestNetCanaryTests.<Method>`, and stdout has the matching `EGRESS` line |
| `egress.<m>.testnet-test-failed` | TUnit's summary is `4 total, 4 failed` (the 3 tests plus the session-end failure), and each failure block contains its `EGRESS` line. Under a no-op hook mutation the tests report `passed` and the summary is `4 total, 1 failed`, so this case goes red |
| `egress.<m>.pending-flagged` | exit 10; exactly 1 `pending` violation, target `unknown, never completed`, attributed to `Ghcp.TestEgress.Canary.PendingCanaryTests.<Method>` |
| `egress.<m>.tamper-blind-fails` | exit non-zero, stdout contains `egress detector blind`, and the invocation left exactly one report with `self_check: failed` |
| `egress.<m>.early-finish-flagged` | exit 10, TUnit's summary is `2 total, 2 failed` (the failed `EarlyFinishCanaryTests.EndSessionEarlyCannotHideViolation` plus the session-end failure; a manual call to the public hook from its body must not drain the violation), stdout contains its `EGRESS` line for `pending unknown, never completed`, and the invocation left exactly one report carrying that pending violation |
| `egress.<m>.post-seal-start-fails` | exit non-zero, stdout contains the `EGRESS` line of `PostSealStartCanaryTests.ConnectAfterSealFailsTheProcess` at `tcp 192.0.2.1:9` and the fail-fast message `after session seal`, and the invocation left exactly one report |
| `egress.<m>.post-seal-loopback-clean` | exit 0, exactly one report with `self_check: passed` and 0 violations, and the marker the foreground thread writes after the loopback connect (`post-seal-loopback.txt`) says it ran |
| `egress.<m>.post-seal-inflight-fails` | exit non-zero, stdout contains the `EGRESS` line of `PostSealInFlightCanaryTests.ConnectAfterSealThatNeverStopsFailsTheProcess` at `tcp 192.0.2.1:9` and the fail-fast message `after session seal, never completed`, and the invocation left exactly one clean report with `self_check: passed` |
| `egress.<m>.session-seal-refused` | exit 10, stdout contains the `EGRESS` line of `SessionSealCanaryTests.AfterSessionRefusesToSealEarly` for `pending unknown, never completed`, the invocation's report carries exactly that pending violation, and TUnit's summary is `2 total, 1 failed` (the body passes; the session-end entry is the failure) |
| `egress.<m>.result-override-flagged` | exit 10, stdout contains the `EGRESS` line of `ResultOverrideCanaryTests.OverriddenResultCannotHideViolation` at `tcp 192.0.2.1:9`, the report carries that connect violation, and TUnit's summary is `2 total, 1 failed` (the override kept the test green; the session-end entry fails the run) |
| `egress.<m>.lifecycle-api-internal` | exit 0 and exactly one report with `self_check: passed`; a public lifecycle method makes the case red |
| `egress.<m>.report-on-failure` | every failing invocation (TEST-NET, pending, early finish, post-seal start, post-seal in-flight, session seal, result override) still left exactly one report |
| `egress.<m>.self-check` | `self_check: passed` in every healthy invocation's report (the tamper cases are judged by their own rows) |
| `egress.<m>.denied-fast` (denied mode only) | every TEST-NET violation has `error` `network_unreachable` (or the recorded platform equivalent) with `elapsed_ms < 1000`, which proves the namespace denied it rather than a timeout |
| `egress.<m>.reverse-dns-flagged` (denied mode only) | at least 1 `dns` violation with name `192.0.2.1`, attributed to `ReverseDnsCanaryTests.<Method>`, and no other `dns` violation except a forward lookup that the runtime issues for the PTR answer. The observed count per RID and mode is recorded in the evidence |

- Denied mode is selected by `--expect-denied`, or by `GHCP_TEST_EGRESS_EXPECT_DENIED=1`. The
  `egress-deny` step sets that variable, so `gate --group tests` runs `test-egress` once, in denied
  mode, and no second canary publish is needed.
- The default run has 30 cases (15 per mode) and denied mode has 34.
- Every default case holds inside the namespace too: TEST-NET connects fail fast but are still
  `connect` violations, and the pending proof sends no packet.

### A5. Static rule `egress-guard`

This is a new guard, module `.harness/EgressGuard.fs`, group `guards`. Rule
`EGRESS.detector-missing`: every `tests/*/*.csproj` that references `TUnit` has a
`ProjectReference` to `Ghcp.TestEgress`, or, under the hook-discovery fallback, the
`Directory.Build.targets` include applies to it.

Self-test fixtures:

- `pass`;
- `fail-detector-missing`;
- report-evaluation cases on canned report JSON, with case ids `egress-report.missing`,
  `egress-report.self-check-failed`, `egress-report.one-violation`, `egress-report.one-pending` and
  `egress-report.two-reports`.

### A6. CI job `egress-deny` (required)

- The job runs on `ubuntu-24.04`, pinned rather than `ubuntu-latest` because the mechanism depends on
  the image's sudo, util-linux and iproute2.
  - `timeout-minutes: 60`, job `permissions: contents: read`, no `continue-on-error`.
  - Actions pinned by full SHA: checkout; setup-dotnet with the D13 pin; upload-artifact of
    `artifacts/test-egress/` with `if: always()`.
- Steps, with network: checkout, setup-dotnet, `dotnet restore Ghcp.slnx --locked-mode` (audit on),
  then `dotnet fsi build.fsx publish`. Both run as the runner user with the runner's `HOME`. The later
  implicit locked restore inside `dotnet test` is then an offline no-op against the same
  `~/.nuget/packages`.
- Then, without network, in one `run:` step:

  ```text
  set -euo pipefail
  uid="$(id -u)"; gid="$(id -g)"; path="$PATH"; home="$HOME"; root="$DOTNET_ROOT"
  sudo unshare --net -- sh -c '
    ip link set lo up
    exec setpriv --reuid="$1" --regid="$2" --init-groups -- env -i \
      PATH="$3" HOME="$4" DOTNET_ROOT="$5" CI=true NuGetAudit=false \
      DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1 \
      DOTNET_NOLOGO=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 \
      GHCP_TEST_EGRESS_EXPECT_DENIED=1 \
      dotnet fsi build.fsx gate --group tests --no-publish --json
  ' sh "$uid" "$gid" "$path" "$home" "$root"
  ```

  The uid, gid, `PATH`, `HOME` and `DOTNET_ROOT` are captured before `sudo`, so `secure_path` and the
  root environment cannot replace them. `setpriv` makes the tests run as the runner user, never as
  root, so the file-permission tests keep their meaning.
- **Why a namespace and not iptables.**
  - A fresh network namespace has only `lo`, so every non-loopback connect fails at once with
    `ENETUNREACH` (fast and deterministic).
  - `/etc/resolv.conf` points at the `127.0.0.53` stub, which has no listener inside the namespace,
    so DNS cannot leak through `systemd-resolved` either.
  - Only the test process tree is affected. An iptables owner-match REJECT on the runner uid would
    also cut the runner agent's own connection to GitHub, which runs as the same user.
  - Root `unshare` is not affected by the AppArmor user-namespace restriction on 24.04.
- `NuGetAudit=false` appears only inside the namespace step, because nothing there can reach the
  audit feed. Audit stays on in the restore step and in every other job. harness-and-ci.md records
  this.
- `workflow-guard` gains `WF.egress-deny-job`. It requires that `ci.yml` has job `egress-deny` with
  `runs-on: ubuntu-24.04`, no `continue-on-error`, and a `run:` containing `unshare --net`,
  `setpriv --reuid`, `GHCP_TEST_EGRESS_EXPECT_DENIED=1`, and `build.fsx gate --group tests`. Fixtures: `fail-egress-missing`,
  `fail-egress-continue`, `fail-egress-no-unshare`, `fail-egress-no-setpriv`.
- The tier-1 jobs run `test-egress` (default mode) through `gate --group tests` on all three
  tier-1 RIDs.

### A7. Docs

- `docs/design/harness-and-ci.md`:
  - command list, guard table and `.harness/` modules;
  - the "Test egress guard" section: probe, classifier, pending rule, report, telemetry, limits,
    namespace rationale;
  - the CI workflows table;
  - `gate` groups.
- `docs/design/security.md`: the canary carve-out.
- `AGENTS.md`, "Tests":
  - every test project inherits `Ghcp.TestEgress`;
  - the exact allowed set (loopback IPs, `unix`, DNS `localhost`/`*.localhost`/loopback literals);
  - no allowlist;
  - the canary carve-out;
  - `TESTINGPLATFORM_TELEMETRY_OPTOUT=1` for direct `dotnet test`.
- `docs/design.md` goal table: add the 0002b and 0002c rows.
- `aot-and-dependencies.md`: a `TUnit.Core` row (central pin equal to `TUnit`). Lock files are
  regenerated with `dotnet restore --force-evaluate`.
- `build.fsx` is unchanged (at most 30 LOC).

### Limits (documented in harness-and-ci.md, and listed as residual risks in the evidence)

- **Not seen:**
  - native code (P/Invoke `connect`, WinHTTP, WinRT WAM, msalruntime);
  - QUIC/HTTP3 (`QuicConnection` via msquic);
  - child processes;
  - unconnected UDP `SendTo`;
  - sockets from a foreign `SafeSocketHandle`.
- **Attribution** needs an `ExecutionContext` that flows from the test. Work queued with `Unsafe*`
  APIs, or started from class or assembly hooks, is reported as `<no test context>` and still fails
  the session.
- **In-process tampering.** A test that can run arbitrary code can always subvert an in-process
  check: reflection can dispose the listener or call internal members, and a listener registered
  before the detector can steal the sampling of a source. The session-end re-check, the internal
  lifecycle surface and the tamper canaries narrow the gap (a disposed listener, an early session
  end and a public lifecycle method all fail), but they are not a sandbox. The OS-level
  `egress-deny` job, where the kernel refuses every non-loopback connect, is the backstop.
- **Backstops:** the Linux `egress-deny` job covers native code, QUIC and child processes on Linux.
  Windows-only native paths (0019/0019a WAM, msalruntime) have no OS-level backstop. Those lanes keep
  native calls behind the broker seam with fakes in tests (addendum brief).

## Done when

1. **Observable pass condition.**
   - `dotnet fsi build.fsx gate` exits 0 locally on win-x64, and the PR CI run is green on `guards`,
     all three `tier1` jobs, and `egress-deny`.
   - `build.fsx test-egress` prints 30 cases, all `PASS`, on each tier-1 RID in CI and locally on
     win-x64. Each TEST-NET JIT invocation finishes in under 30 s.
   - In `egress-deny`, `gate --group tests` exits 0 inside the namespace, and its `test-egress`
     detail shows 34 cases, all `PASS`.
   - `build.fsx test` and `test --aot` show, for every suite process, exactly one report with
     `self-check passed`, `0 violations` and `0 pending`.
   - A direct `dotnet test` of the canary's TEST-NET class without `GHCP_TEST_EGRESS_DIR` still
     exits non-zero, and each of the 3 tests' failure reasons contains its `EGRESS` line. Because the
     tests catch their own exceptions, only the hook can cause that.
   - `InFlightTrackerTests` (both cases) pass JIT and AOT.
   - `build.fsx self-test` gains exactly 12 new `PASS` case lines, counted the way `SelfTest.fs`
     counts them: one per fail fixture or report case, and one `<guard>.pass` per guard. They are:
     - `egress-guard.fail-detector-missing` (rule `EGRESS.detector-missing`);
     - `egress-guard.pass`;
     - the 5 `egress-report.*` cases;
     - `workflow-guard.fail-egress-missing`, `.fail-egress-continue`, `.fail-egress-no-unshare` and
       `.fail-egress-no-setpriv` (rule `WF.egress-deny-job`);
     - `workflow-guard.fail-testingplatform-telemetry` (rule `WF.telemetry-env`).

     The existing `workflow-guard.pass` stays green.
   - `EgressClassifierTests` (CodecTests, JIT and AOT) cover:
     - allowed connects: IPv4, IPv6 and mapped loopback, and `unix`;
     - violating connects: `0.0.0.0`, `::`, `192.0.2.1`, `10.0.0.1`, `fe80::1`, and an unparsable
       address;
     - allowed DNS: `localhost`, `a.localhost`, `127.0.0.1`, `::1`;
     - violating DNS: `8.8.8.8`, `192.0.2.1`, `github.api.test`, `aur.archlinux.org`.
   - A temporary `mut/0002b` branch where one HostTests test calls
     `new HttpClient().GetAsync("http://192.0.2.1:9/")` with a 500 ms timeout makes `tier1`
     linux-x64 and `egress-deny` red. Both logs show
     `EGRESS Ghcp.HostTests.<Class>.<Method> -> tcp 192.0.2.1:9`. The run ids are recorded and the
     branch is deleted.
2. **Judging artifact.**
   - The outputs of `gate --json`, `self-test` and `test-egress` (both modes).
   - The uploaded `artifacts/test-egress/**/*.json` from every CI job.
   - The `mut/0002b` run.
   - `docs/evidence/0002b-test-egress-guard.md` with its committed logs.
3. **Failure control.**
   - If the `Experimental.System.Net.Sockets` connect activity is missing or lacks the peer tags on
     linux-x64 or osx-arm64, JIT or AOT: stop and report. Do not fall back to a ConnectCallback-only
     detector.
   - If TUnit does not discover the library's hooks: use the `Directory.Build.targets` fallback
     (A1) and record it.
   - If TUnit does not select `[Explicit]` tests through the class filter: replace `[Explicit]` with
     a canary-only environment gate read by the canary tests, never by the detector, and record it.
   - If a throwing `[AfterEvery(Test)]` does not fail the test, or a throwing `[After(TestSession)]`
     does not make the exit code non-zero: record it. The harness report check stays the
     enforcement, and the direct-run pass condition is narrowed to the observed behaviour.
   - If `unshare --net` or `setpriv` is unavailable on the runner: use iptables/ip6tables
     owner-match REJECT for a dedicated `ghcp-egress` user (never the runner uid), with `lo` accepted
     and DNS to `127.0.0.53` rejected, and justify it in harness-and-ci.md. If neither works, stop
     and report. The job is never made optional.
   - If anything inside the namespace needs the network: move that step before the namespace. Never
     disable the namespace.
   - If a test already on `main` violates the guard: fix that test here, with injected options and
     an in-process mock or loopback stub, and record it. Never add an allowlist.
4. **Out of scope.**
   - The mutation evidence guard (0002c).
   - Any code from 0004, 0004b or 0019a; they rebase onto this goal and fix their own violations.
     0019's merged tests are in scope only as "tests already on `main`" (failure control).
   - A Windows or macOS OS-level deny job.
   - Product features.
5. **Evidence plan.** `docs/evidence/0002b-test-egress-guard.md`:
   - Logs go in `docs/evidence/0002b-test-egress-guard/mutations/<id>.red.txt` and
     `<id>.green.txt`, in the format defined by
     [0002c](0002c-mutation-evidence-guard.md#log-format) (commit, `mutation:` line, `-`/`+` lines,
     fully qualified test names). The table is `## Mutation proofs`, one mutation per run, and 0002b
     owns its own evidence: when 0002c lands, its guard runs the structural rules on this file. If it
     rejects a row, 0002c lists the file in `.harness/evidence-legacy.txt` with the rule ids and does
     not re-run anything (0002c, "Legacy").
   - Minimum mutation set: 17 rows, each citing a distinct target, so the red outputs differ. Every
     mutation is chosen so that it must go red. Moving attribution from start to stop is not in the
     set, because `ActivityStopped` may keep the context and the mutation can survive. If it is
     tried, a survivor goes in prose. The
     `(args)` texts are what TUnit displays, and the implementer copies them from the log:

     | Id | Mutation | Test |
     |---|---|---|
     | `classifier-ipv4` | `EgressClassifier` allows every IPv4 | `Ghcp.CodecTests.EgressClassifierTests.ConnectIsViolation(192.0.2.1)` |
     | `classifier-dns-literal` | the loopback-literal DNS check widened to all literals | `Ghcp.CodecTests.EgressClassifierTests.DnsIsViolation(8.8.8.8)` |
     | `attribution-dropped` | `ActivityStarted` records `<no test context>` unconditionally instead of `TestContext.Current` | `harness:egress.jit.testnet-attributed` |
     | `hook-noop` | `AfterEvery` hook made a no-op | `harness:egress.jit.testnet-test-failed` |
     | `pending-removed` | the pending rule removed | `harness:egress.jit.pending-flagged` |
     | `tracker-bound` | `InFlightTracker` treats a timeout as empty | `Ghcp.CodecTests.InFlightTrackerTests.StillInFlightAfterBoundIsPending` |
     | `report-after-throw` | the report is written after the session throw | `harness:egress.jit.report-on-failure` |
     | `selfcheck-source` | the self-check source name misspelled | `harness:egress.jit.self-check` |
     | `harness-ignores-violations` | the harness report check ignores `violations` | `harness:egress-report.one-violation` |
     | `wf-setpriv` | the `WF.egress-deny-job` setpriv check removed | `harness:workflow-guard.fail-egress-no-setpriv` |
     | `recheck-removed` | the session-end re-check skipped | `harness:egress.jit.tamper-blind-fails` |
     | `manual-hook-drains` | the after-test gate in the drain made unconditional, so a test body can consume its own violation | `harness:egress.jit.early-finish-flagged` |
     | `sealed-start-no-failfast` | the sealed-stop fail-fast replaced by a record | `harness:egress.jit.post-seal-start-fails` |
     | `api-public` | `FinishSessionAsync` made public | `harness:egress.jit.lifecycle-api-internal` |
     | `exit-scan-removed` | the `ProcessExit` scan of still-running post-seal starts removed | `harness:egress.jit.post-seal-inflight-fails` |
     | `aftersession-unguarded` | the session hook's framework-context guard made unconditional, so a test body can seal the session early | `harness:egress.jit.session-seal-refused` |
     | `session-end-unreported-only` | the session-end check reverted to the drained-record set, so a test result override hides its violation | `harness:egress.jit.result-override-flagged` |
   - Also:
     - the probe table re-run on linux-x64 (non-root container, JIT and AOT) and from osx-arm64 CI
       logs;
     - `test-egress` outputs per RID and mode;
     - the hook-discovery path per mode;
     - the `mut/0002b` run ids;
     - residual risks (limits above, the Windows native gap).
6. **Mergeable alone.** Yes. It adds a test library, a canary suite, a check, a guard and a CI job.
   Expected run: about 8-12 h, verified on all tier-1 RIDs (win-x64 local, linux-x64 in a non-root
   container plus CI, osx-arm64 in CI).
