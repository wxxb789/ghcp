# 0001 walking skeleton — evidence

Implementation date: 2026-12-16. Host: Windows 11, `win-x64`, .NET SDK 11.0.101, 16 logical
cores. Branch base `08613dd28221d396b09f943f1b89666be1b7e12b`, HEAD
`32d1fecf0853275274cf14ac5710681ac7df10ec`; the round-2 review fixes recorded below are
uncommitted on top of HEAD, so the tree is dirty (`source.dirty: true` in the new bench row). The
CI run on the pushed final head is the judging artifact: `CI: see PR #2 checks on the final head`.
`fsion` v0.2.0 is not installed on this host, so every command below ran through
`dotnet fsi build.fsx <cmd>`; the `fsion` path was not exercised. This host cannot reach
`api.nuget.org` (V3) for the package audit, so every local command ran with `NuGetAudit=false`;
restores otherwise use the committed lock files in locked mode.

## Gate results (final run, after the last source edit)

| Command | Exit | Key output |
|---|---|---|
| `dotnet fsi build.fsx gate` | 0 | 6 passed, 0 failed, 0 skipped; `GATE: PASS` |
| `dotnet fsi build.fsx publish` | 0 | `ghcp.exe: 12.46 MB, 0 IL warnings`; `ghcp-mock.exe: 9.01 MB, 0 IL warnings`; `ghcp-load.exe: 6.24 MB, 0 IL warnings`; `ghcp --version: exit 0`; `ui embedded: false` |
| `dotnet fsi build.fsx smoke` | 0 | 9 checks `PASS`, `SMOKE: PASS (9 checks)` |
| `dotnet fsi build.fsx self-test` | 0 | 11 cases `PASS`, `SELF-TEST: PASS (11 cases)` |
| `dotnet fsi build.fsx bench macro --scenario S1 --target ghcp,direct --concurrency 1` | 0 | 10,000 measured and 0 errors per target; `BENCH: PASS`; row `bench/results/2026-12-16-32d1fec-dirty-<host>.json` |
| `CI=true dotnet restore Ghcp.slnx --locked-mode` | 0 | all five projects restored from the committed lock files (carried over unchanged: this round touched no package, RID or lock file) |
| `CI=true dotnet restore Ghcp.slnx --locked-mode -p:NETCoreSdkPortableRuntimeIdentifier=<rid>` | 0 | win-x64, linux-x64, osx-arm64, linux-arm64, win-arm64 (one run each; carried over unchanged) |

`gate` check details from the final run: `build`; `loc-guard` 71 source files; `naming-guard` 55 C#
files; `self-test` 11 guard cases; `test` codec 8 tests / host 30 tests, 0 failed; `smoke` 9 checks.
`build` and `test` now pass `-p:RestoreLockedMode=true` and `publish`'s restore passes
`--locked-mode`, so a local gate can no longer rewrite `packages.lock.json`.

## CI run 49718371591 (`32d1fec`, all six jobs green)

`gh run view 49718371591`: conclusion `success`, `headSha`
`32d1fecf0853275274cf14ac5710681ac7df10ec`, six jobs - `guards`, `windows-latest / win-x64`,
`ubuntu-latest / linux-x64`, `macos-latest / osx-arm64`, `tier2 ubuntu-24.04-arm / linux-arm64`,
`tier2 windows-11-arm / win-arm64`, all `success`. This run is on the head this evidence describes;
the goal's Done-when #2 judging artifact is the run on the pushed final head (the round-2 fixes below
are the only difference): `CI: see PR #2 checks on the final head`. Three tier-1 jobs (build, JIT
tests, AOT publish, smoke) ran green on native runners, with both tier-2 jobs green as well.
`guards` reported `loc-guard` 71 source files, `naming-guard` 55 C# files, `self-test` 11 guard
cases; the tier-1 jobs reported `GATE: PASS` twice each (build and tests, six times in total) and
smoke `SMOKE: PASS (8 checks)` - eight because the round-2 smoke case below does not exist in that
run. The previous run, 49712611126 on `502ee3b`, was green with 70/54/10 counts.

Per-RID binary sizes, printed by `publish` in that run (cross-platform evidence; NativeAOT does not
cross-compile, so each RID was linked on its own runner):

| RID | `ghcp` | `ghcp-mock` | `ghcp-load` | IL warnings |
|---|---|---|---|---|
| win-x64 | 12.46 MB | 9.01 MB | 6.24 MB | 0 |
| linux-x64 | 12.85 MB | 8.56 MB | 7.41 MB | 0 |
| osx-arm64 | 11.74 MB | 8.26 MB | 6.57 MB | 0 |
| linux-arm64 (tier 2) | 13.09 MB | 8.80 MB | 7.57 MB | 0 |
| win-arm64 (tier 2) | 12.65 MB | 9.21 MB | 6.35 MB | 0 |

The local win-x64 link on this tree is 12.46 MB, identical to the CI run on the same head.

## Contract clause -> proof

| Contract clause | Executable proof | Observed result |
|---|---|---|
| `gate` exits 0; `fsion` path when installed | `dotnet fsi build.fsx gate` | exit 0, `GATE: PASS`; `fsion` absent, verified only the `dotnet fsi` path |
| `publish` reports 0 IL warnings and a runnable `ghcp` | `dotnet fsi build.fsx publish` | 0 IL warnings on all three binaries; `ghcp --version` exit 0 |
| smoke (a) non-stream body byte-equal to S1 | `smoke` cases `chat-non-stream /chat/completions`, `/v1/chat/completions` | status 200, 457 bytes, byte-equal fixture, `application/json` |
| smoke (b) stream byte-equal to S2 through `data: [DONE]` | `smoke` cases `chat-stream ...` | status 200, 49,301 bytes, byte-equal fixture, `text/event-stream`, `[DONE] true` |
| smoke (c) both paths on root and `/v1` | the four smoke cases above | all four `PASS` |
| smoke (d) upstream 500 and 429 reach the client unchanged | `smoke` cases `upstream-500/429 passthrough` | status 500/429 with the mock body byte-for-byte |
| smoke (e) refused upstream connection -> `500`, `type: "error"` | smoke case `refused-upstream 500 error` | status 500, `type: "error"` |
| smoke (f) rejected token exchange exits non-zero without the token | smoke case `rejected-token-exchange exit` | `exit 1`, token leaked `false`, output `ghcp: token exchange failed: HTTP 401` |
| `self-test` rejects a 1,001-line file and a growing ratchet entry | `self-test` cases `loc.cap`, `loc.ratchet-grow` | both findings emitted; the 1,000-line file and the shrunk 840/850 ratchet entry pass |
| `self-test` rejects duplicate type, banned suffix, banned folder, file/type mismatch (incl. `record struct`), top-level statements | `self-test` cases `naming.*` | each case emits its rule; the pass tree emits 0 findings |
| scanner accuracy (records, `record struct`, generics, nested types, block namespace, partial aspects, tuple delegates, constraints, strings/comments) | `self-test` case `scanner.accuracy` | 11 assertions pass |
| `build.fsx` stays a thin dispatcher (<= 30 lines) | `self-test` case `harness.dispatch-loc` | `build.fsx: 29 lines (cap 30)` |
| the mock enforces its credential contract | HostTests `MockCredentialsTests` | a chat request without `Authorization` and one with a foreign `copilot-integration-id` both get `401` with the mock's rejection body |
| the token exchange uses the GitHub base and chat uses `endpoints.api` | HostTests `TokenExchangeTests.TokenExchangeOnTheCopilotBaseIsRejected` plus every in-memory chat test through `MockBaseGuard` | exchange addressed to `copilot.api.test` fails with `HTTP 400`; the chat tests fail the same way when the base is wrong |
| S1 macro row: >= 10,000 measured requests per target, 0 errors, p50/p99, `run_kind: "ghcp-only"`, `stage: "pre-parity"` | `bench macro --scenario S1 --target ghcp,direct --concurrency 1` | `direct`: 10,000, 0 errors, p50 240.4 µs, p99 398.1 µs; `ghcp`: 10,000, 0 errors, p50 564.8 µs, p99 901.6 µs; overhead p50 324.4 µs, p99 503.5 µs; row `bench/results/2026-12-16-32d1fec-dirty-<host>.json` with `run_kind: "ghcp-only"`, `stage: "pre-parity"`, `source{commit: 32d1fec…, dirty: true}` and the fingerprint `machine`, `os`, `logical_cores`, `dotnet_version: 11.0.1` |
| Byte-equal forwarding and request bytes at the in-memory host | `dotnet test tests/Ghcp.HostTests` | 30/30 pass: S1/S2 on both paths, streaming first frame, request-body capture equality, one token exchange with the Copilot header set, status/body/header passthrough, refused connection, rejected and malformed exchange, mock credential rejection, bad request body, exposure warning, config validation, option redaction |
| Forward-raw decision | `dotnet test tests/Ghcp.CodecTests` | 8/8 pass: forward-raw tier/wire, API base URL rules, one trailing slash (with and without a trailing slash in the input), no token in `ToString` |
| Lock files cover every shipped RID | the two `dotnet restore --locked-mode` rows above | five RID graphs in each AOT lock file; a Linux/macOS runner restores in locked mode |

Three S1 rows are in the tree: `bench/results/2026-12-16-466710c-dirty-<host>.json` (`direct` p50
314.8 µs, overhead p50 310.9 µs), `...-502ee3b-dirty-<host>.json` (`direct` p50 260.2 µs, overhead
p50 351.2 µs) and the final `...-32d1fec-dirty-<host>.json` above. They are not comparable with one
another: the load client changed (the mock's credential headers are built once before the measured
loop instead of per request) and the `direct` baseline moved between sessions, so only same-session
`overhead_us` is meaningful. The two older rows were written by a harness that named the same two
keys `label`/`comparison`; their keys were rewritten to `stage`/`run_kind` with the values untouched
so every committed row carries one schema. No ratio against ghc-proxy is computed from any row.

## Review round 1: red-before-green evidence

Each new test was run against a deliberate mutation of the feature it guards, then the feature was
restored:

| Guarding test | Mutation observed failing |
|---|---|
| `ExchangeRunsOnceAndEveryUpstreamCallCarriesTheCopilotHeaders`, byte-equality tests | `CopilotHeaders.Apply` call removed from `UpstreamDispatcher` -> mock `401`, 7 host tests failed |
| same | `CopilotHeaders.ApplyGitHubApi` removed -> exchange `HTTP 401`, every host-fixture test failed |
| `FirstStreamFrameIsForwardedBeforeTheUpstreamFinishes` | response copy replaced with `ReadAsByteArrayAsync` -> first-frame read timed out (only that test failed) |
| `BadRequestBodyKeepsItsStatusCode` | `catch (BadHttpRequestException)` removed -> test observed `500` |
| `UpstreamErrorStatusBodyAndDiagnosticsAreForwarded` | `CopyDiagnosticHeaders` call removed -> both status cases failed on `retry-after` |
| every in-memory chat test | `endpoints.api` ignored (upstream taken from the GitHub base) -> `MockBaseGuard` answered `400`, all chat tests failed |
| `PlainHttpCopilotBaseOutsideLoopbackIsRejected` | `endpoints.api` validation removed -> exchange succeeded, test failed |
| `NonLoopbackBindPrintsTheExposureWarning` | warning condition forced to `false` -> three cases failed |

## Simplify apply round 1: red-before-green for the new guards

Six findings asked for a test or a check that did not exist. Each new guard was run against a
mutation of the behavior it guards, then the mutation was reverted:

| Guard | Mutation performed | Observed result |
|---|---|---|
| `self-test` case `harness.dispatch-loc` (build.fsx <= 30 lines) | appended one comment line to `build.fsx` (31 lines) | `FAIL harness.dispatch-loc (build.fsx: 31 lines (cap 30))`, `SELF-TEST: FAIL` |
| `TokenExchangeTests.TokenExchangeOnTheCopilotBaseIsRejected` | `MockBaseGuard` removed from `HostFixture.GhcpOptions` | test failed (the exchange succeeded, so no `400`) |
| `CopilotUpstreamTests.ApiBaseWithATrailingSlashKeepsExactlyOne` | `EnsureTrailingSlash` made unconditional (`AbsoluteUri + "/"`) | test failed on `http://127.0.0.1:4141//` |
| `MockCredentialsTests` (both cases) | the `401` credentials branch removed from the mock's chat handler | both tests failed |
| `StartCommandTests.ToStringNeverCarriesTheGitHubToken` | `StartCommandOptions.ToString` override removed | test failed |
| `TokenExchangeTests.MalformedExchangeBodyFailsWithOneLineAndNoToken` | the not-valid-JSON message given an embedded `Environment.NewLine` | test failed on the new CR/LF assertion |

The first attempt at the base-guard case built its own `GhcpRuntimeOptions` instead of going through
`HostFixture.GhcpOptions`, so removing the guard did not turn it red; it now uses the fixture overload
and the mutation above is the one that was observed.

## Review round 2: red-before-green for the closed gaps

Round 2 named three gaps a mutation could expose without a red test: the client-identity header set
was asserted only in part, the exposure warning was tested as a function rather than at its call
site, and the bench row keys no longer matched the contract. Each was closed and then mutated:

| Guard | Mutation performed | Observed result |
|---|---|---|
| `ExchangeRunsOnceAndEveryUpstreamCallCarriesTheCopilotHeaders` now asserts all five client-identity header names on the token call and on every chat call, plus `openai-intent` and `x-request-id` on chat calls | `ApplyClientIdentity(headers);` deleted from `CopilotHeaders.ApplyGitHubApi` | targeted run `--treenode-filter '/*/*/ChatForwardingTests/ExchangeRunsOnceAndEveryUpstreamCallCarriesTheCopilotHeaders'` failed (1 failed, exit 2); restored, 1/1 pass |
| same | the `openai-intent` line deleted from `CopilotHeaders.Apply` | targeted run failed (1 failed, exit 2); restored, 1/1 pass |
| smoke case `non-loopback bind warning`: `ghcp start --host 0.0.0.0` against the `--token-status 401` mock, asserting the warning and the host on stderr | `WriteExposureWarningIfNeeded(resolved.Host, Console.Error);` deleted from `StartCommand.RunAsync` | `FAIL non-loopback bind warning (exit 1, stderr ghcp: token exchange failed: HTTP 401)`, `SMOKE: FAIL`, smoke exit 1 (all eight other cases still `PASS`); call restored, `SMOKE: PASS (9 checks)` |
| `BenchMacro.writeResult` writes `run_kind`/`stage` | none needed: the keys are the writer's output, checked by `jq -c '{run_kind,stage}'` on the three committed rows | all three rows report `ghcp-only`/`pre-parity`; `git ls-files --eol bench/results/` stays `i/lf w/lf` |

R13's "assert the shared subset for both roles" is therefore now enforced by the test, and the
exposure warning is proven at the call site rather than in isolation. The `--host 0.0.0.0` run never
binds: the rejected token exchange exits first, so the smoke case opens no listening socket.

Before-state, observed before the edits landed: with `ChatForwardingTests.cs` restored from `HEAD`,
deleting `ApplyClientIdentity(headers);` from `ApplyGitHubApi` still passed the targeted test
(1/1, exit 0) - the old assertions read only `authorization` on the token call and `authorization`,
`copilot-integration-id`, `editor-version` on chat calls. On the smoke side no case passed `--host`,
so the call site had no check at all.

## Failure-first observations (red before green)

- `Ghcp.HostTests` first run after the mock/host wiring landed: **9 of 15 failed** with
  `InvalidOperationException: NoServiceRegistered, Microsoft.AspNetCore.TestHost.TestServer`
  (`GetRequiredService<TestServer>()`); the server is registered as `IServer`. After resolving
  `IServer` and casting, 15/15 passed.
- `self-test` first run: `naming.pass` and `scanner.accuracy` **failed**. The scanner treated every
  declaration name and namespace segment as a top-level statement, and expected
  `Ghcp.Ghcp.HostTests` for project folders. After skipping declaration headers to the body opener and
  fixing the namespace base rule, 10/10 passed.
- `test --filter "FullyQualifiedName~..."` first attempt: MTP rejected the VSTest option (exit 5).
  The harness now forwards TUnit `--treenode-filter` globs after `--`; both directions were exercised
  (`codec: 4 tests` with the host project reporting "no tests matched the filter", and the reverse).
- `gate --json` first run: child mock/ghcp stdout polluted the JSON stream. Children now log to
  `artifacts/logs/*.log`; the final `gate --json` run parses as one JSON object.
- The first `gate` after capture was enabled failed `test` with `host exit 2`:
  `CopilotTokenExchangeException: token exchange failed: GitHub API unreachable`. Every in-process
  mock shared one capture file, and a concurrent `File.AppendAllText` made the token-exchange handler
  throw. Each mock instance now writes `artifacts/mock-captures/requests-<pid>-<guid>.jsonl`
  (BOM-free JSONL); `dotnet fsi build.fsx test` then passed three consecutive runs with 7 codec and
  15 host tests.
- Two single-element tuple lists in the harness emitted F# info `FS3886` on stdout, again polluting
  `gate --json`; explicit tuple parentheses removed the diagnostic and the JSON run starts with `{`.
- Review round 1, lock files: restoring with the Linux portable RID failed `NU1004` ("Project's
  runtime identifiers: linux-x64, lock file's runtime identifiers win-x64"). The three AOT projects
  now declare all five RIDs and the regenerated lock files carry all five graphs.
- Review round 1, strict mock: with the mock enforcing the GitHub `token` header, the first
  host-test run failed the exchange with `HTTP 401` until `HostFixture` used the mock's GitHub token;
  the `direct` bench target failed all 10,000 requests until `Ghcp.LoadClient --bearer` sent the mock
  Copilot credentials.
- Simplify round 1, `MsBuild.argumentsFor`: dropping the unreachable `| _, [] -> arguments` arm left
  F# unable to prove the match exhaustive (`FS0025`), so the match now tests the empty argument list
  first; behavior is unchanged and the script compiles without a warning.
- Guard negative controls: LOC size fixtures (`pass`, `fail-cap`, `fail-ratchet`) are generated into a
  temp directory by `self-test` and deleted afterwards; the naming fixtures stay committed as data.
  A guard that stops rejecting its `fail` tree fails `self-test`, which `gate --group guards` runs on
  every CI push.
- Mock request capture is exercised by `smoke` (three mock processes) and by the HostTests capture
  case, which asserts the captured `/chat/completions` body equals the S1 request bytes, that only one
  `/copilot_internal/v2/token` call is made, and that neither the GitHub token nor the Copilot bearer
  appears in the capture.

## Characterization / probe limits

- No real GitHub token or Copilot account was used. The Copilot header set is taken from ghc-proxy
  v0.12.5 `src/clients/api-config.ts` (read 2026-12-16); the dated Copilot probe that owns shaping and
  header parity lands with Goal 0005. Claims about Copilot acceptance are therefore not made.
- ghc-proxy itself was not run (Goal 0022 owns the baseline). The S1 row is `ghcp-only` and no ratio is
  computed from it.
- Upstream error `type` normalization (`upstreamErrorType` for bodies without a usable `type`) is not
  implemented; Goal 0006 owns error dialects. 0001 passes status and body through unchanged, which the
  smoke fixture (a body that already carries `type`) exercises. A connect timeout still surfaces as an
  empty `500` instead of `504 timeout_error`, and local 4xx answers carry `type: "error"` instead of
  ghc-proxy's `invalid_request_error`; both deltas are recorded as deferred notes in
  `parity-matrix.md`.
- Linux-x64, osx-arm64 and the tier-2 arm64 RIDs were not built on this Windows host; NativeAOT does
  not cross-compile. `.github/workflows/ci.yml` builds, tests, publishes and smoke-tests win-x64,
  linux-x64 and osx-arm64 on native runners (tier 2 non-blocking); CI run 49718371591 on `32d1fec` is
  green for all six jobs and its per-RID sizes are recorded above, and the operator's run on the
  pushed final head is the judging artifact. The 49712611126 run on `502ee3b` was also green; the
  first run failed at restore (`NU1004`, fixed in review round 1).
- The `bench macro` row measures the mock on loopback with `ttfb=0`/`inter_event=0`; it is a
  pre-parity floor, not a comparison.

## Environment deviations recorded in the design docs

- `nuget.config` uses the nuget.org V3 endpoint with source mapping; `api.nuget.org` (V3) fails the TLS
  handshake from this host (2026-12-16), so the implementation host restores through a local,
  uncommitted V2 `--configfile` override. Same feed, same package hashes; see
  `docs/design/aot-and-dependencies.md`. The package audit is off locally (`NuGetAudit=false`).
- `global.json` adds `"test": { "runner": "Microsoft.Testing.Platform" }`; without it the .NET 11 SDK
  refuses to run a TUnit/MTP project. SDK resolution is unchanged.
- No .NET 10 SDK is installed, so `harness-compile` (Goal 0002) is not part of this gate.

## Closure

This repository has no `goals/archive/` convention; the contract file stays at
`goals/0001-walking-skeleton.md` with `Status: Done`, and the goal index in `docs/design.md` says
`Done`. The generated `bench/results/<date>-<shortsha>[-dirty]-<host>.json` rows are the evidence
artifacts for the incremental S1 measurements and are left in the tree (they match the
`bench/results/*.json` location named by performance.md; `.gitignore` only excludes `*.local.*`).
