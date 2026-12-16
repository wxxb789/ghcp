# 0001 walking skeleton — evidence

Implementation date: 2026-12-16. Host: Windows 11, `win-x64`, .NET SDK 11.0.101, 16 logical
cores. Branch base `0736f66080e4cd415c3a04be276fc8b2faf5d22f`, HEAD
`466710cd18dd74de039d34ae74861b730dee5ece`; the review-round-1 fixes below are uncommitted, so the
tree is dirty (`source.dirty: true` in the bench row). `fsion` v0.2.0 is not installed on this host, so
every command below ran through `dotnet fsi build.fsx <cmd>`; the `fsion` path was not exercised.

## Gate results (final run, after the last source edit)

| Command | Exit | Key output |
|---|---|---|
| `dotnet fsi build.fsx gate` | 0 | 6 passed, 0 failed, 0 skipped; `GATE: PASS` |
| `dotnet fsi build.fsx publish` | 0 | `ghcp.exe: 12.45 MB, 0 IL warnings`; `ghcp-mock.exe: 9.00 MB, 0 IL warnings`; `ghcp-load.exe: 6.24 MB, 0 IL warnings`; `ghcp --version: exit 0`; `ui embedded: false` |
| `dotnet fsi build.fsx smoke` | 0 | 8 checks `PASS`, `SMOKE: PASS (8 checks)` |
| `dotnet fsi build.fsx self-test` | 0 | 10 cases `PASS`, `SELF-TEST: PASS (10 cases)` |
| `dotnet fsi build.fsx bench macro --scenario S1 --target ghcp,direct --concurrency 1` | 0 | 10,000 measured and 0 errors per target; `BENCH: PASS` |
| `CI=true dotnet restore Ghcp.slnx --locked-mode` | 0 | all five projects restored from the committed lock files |
| `CI=true dotnet restore Ghcp.slnx --locked-mode -p:NETCoreSdkPortableRuntimeIdentifier=<rid>` | 0 | win-x64, linux-x64, osx-arm64, linux-arm64, win-arm64 (one run each) |

`gate` check details from the final run: `build`; `loc-guard` 70 source files; `naming-guard` 54 C#
files; `self-test` 10 guard cases; `test` codec 7 tests / host 26 tests, 0 failed; `smoke` 8 checks.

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
| S1 macro row: >= 10,000 measured requests per target, 0 errors, p50/p99, label `pre-parity` | `bench macro --scenario S1 --target ghcp,direct --concurrency 1` | `direct`: 10,000, 0 errors, p50 314.8 µs, p99 699.0 µs; `ghcp`: 10,000, 0 errors, p50 625.7 µs, p99 1117.8 µs; overhead p50 310.9 µs, p99 418.8 µs; `label: "pre-parity"`, `comparison: "ghcp-only"`, `source{commit: 466710c…, dirty: true}` |
| Byte-equal forwarding and request bytes at the in-memory host | `dotnet test tests/Ghcp.HostTests` | 26/26 pass: S1/S2 on both paths, streaming first frame, request-body capture equality, one token exchange with the Copilot header set, status/body/header passthrough, refused connection, rejected and malformed exchange, bad request body, exposure warning, config validation |
| Forward-raw decision | `dotnet test tests/Ghcp.CodecTests` | 7/7 pass: forward-raw tier/wire, API base URL rules, trailing slash, no token in `ToString` |
| Lock files cover every shipped RID | the two `dotnet restore --locked-mode` rows above | five RID graphs in each AOT lock file; a Linux/macOS runner restores in locked mode |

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
- Review round 1, strict mock: with `MockExpectations` enforcing the GitHub `token` header, the first
  host-test run failed the exchange with `HTTP 401` until `HostFixture` used the mock's GitHub token;
  the `direct` bench target failed all 10,000 requests until `Ghcp.LoadClient --bearer` sent the mock
  Copilot credentials.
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
  empty `500` instead of `504 timeout_error`; the delta is recorded in `parity-matrix.md`.
- Linux-x64, osx-arm64 and the tier-2 arm64 RIDs were not built on this Windows host; NativeAOT does
  not cross-compile. `.github/workflows/ci.yml` builds, tests, publishes and smoke-tests win-x64,
  linux-x64 and osx-arm64 on native runners (tier 2 non-blocking). Those CI jobs are the
  cross-platform evidence; the first run failed at restore (`NU1004`, fixed in this round) and has not
  been re-run.

## Environment deviations recorded in the design docs

- `nuget.config` uses the nuget.org V3 endpoint with source mapping; `api.nuget.org` (V3) fails the TLS
  handshake from this host (2026-12-16), so the implementation host restores through a local,
  uncommitted V2 `--configfile` override. Same feed, same package hashes; see
  `docs/design/aot-and-dependencies.md`.
- `global.json` adds `"test": { "runner": "Microsoft.Testing.Platform" }`; without it the .NET 11 SDK
  refuses to run a TUnit/MTP project. SDK resolution is unchanged.
- No .NET 10 SDK is installed, so `harness-compile` (Goal 0002) is not part of this gate.

## Closure

This repository has no `goals/archive/` convention; the contract file stays at
`goals/0001-walking-skeleton.md` with `Status: Done`, and the goal index in `docs/design.md` says
`Done`. The generated `bench/results/<date>-<shortsha>[-dirty]-<host>.json` row is the evidence
artifact for the incremental S1 measurement and is left in the tree (it matches the
`bench/results/*.json` location named by performance.md; `.gitignore` only excludes `*.local.*`).
