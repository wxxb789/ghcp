# 0001 walking skeleton — evidence

Implementation date: 2026-12-16. Host: Windows 11, `win-x64`, .NET SDK 11.0.101, 16 logical
cores. Branch base/HEAD: `0736f66080e4cd415c3a04be276fc8b2faf5d22f` (no commit made in the
implementation stage). `fsion` v0.2.0 is not installed on this host, so every command below ran
through `dotnet fsi build.fsx <cmd>`; the `fsion` path was not exercised.

## Gate results (final run, after the last source edit)

| Command | Exit | Key output |
|---|---|---|
| `dotnet fsi build.fsx gate` | 0 | 6 passed, 0 failed, 0 skipped; `GATE: PASS` |
| `dotnet fsi build.fsx gate --json` | 0 | `{"schema_version":1,"ok":true,"partial":[],...}` with all six checks `PASS` |
| `dotnet fsi build.fsx publish` | 0 | `ghcp.exe: 12.45 MB, 0 IL warnings`; `ghcp-mock.exe: 8.98 MB, 0 IL warnings`; `ghcp-load.exe: 6.24 MB, 0 IL warnings`; `ghcp --version: exit 0`; `ui embedded: false` |
| `dotnet fsi build.fsx smoke` | 0 | 8 checks `PASS`, `SMOKE: PASS (8 checks)` |
| `dotnet fsi build.fsx self-test` | 0 | 10 cases `PASS`, `SELF-TEST: PASS (10 cases)` |
| `dotnet fsi build.fsx bench macro --scenario S1 --target ghcp,direct --concurrency 1` | 0 | 10,000 measured and 0 errors per target; `BENCH: PASS` |

`gate` check details from the final run: `build`; `loc-guard` 64 source files; `naming-guard` 48 C#
files; `self-test` 10 guard cases; `test` codec 7 tests / host 15 tests, 0 failed; `smoke` 8 checks.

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
| S1 macro row: >= 10,000 measured requests per target, 0 errors, p50/p99, label `pre-parity` | `bench macro --scenario S1 --target ghcp,direct --concurrency 1` | `direct`: 10,000, 0 errors, p50 228.4 µs, p99 393.0 µs; `ghcp`: 10,000, 0 errors, p50 575.2 µs, p99 879.4 µs; overhead p50 346.8 µs, p99 486.4 µs; `label: "pre-parity"`, `comparison: "ghcp-only"` |
| Byte-equal forwarding and request bytes at the in-memory host | `dotnet test tests/Ghcp.HostTests` | 15/15 pass: S1/S2 on both paths, request body capture equality, status passthrough, refused connection, rejected exchange, config validation |
| Forward-raw decision | `dotnet test tests/Ghcp.CodecTests` | 7/7 pass: forward-raw tier/wire, API base URL rules, trailing slash, no token in `ToString` |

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
- Guard negative controls are committed fixtures: `.harness/fixtures/loc/{pass,fail-cap,fail-ratchet}`
  and `.harness/fixtures/naming/{pass,fail-*}`; a guard that stops rejecting its `fail` tree fails
  `self-test`, which `gate --group guards` runs on every CI push.
- Mock request capture is exercised by `smoke` (three mock processes) and by the HostTests capture
  case (`RequestBytesReachTheUpstreamUnchanged`), which asserts the captured `/chat/completions` body
  equals the S1 request bytes.

## Characterization / probe limits

- No real GitHub token or Copilot account was used. The Copilot header set is taken from ghc-proxy
  v0.12.5 `src/clients/api-config.ts` (read 2026-12-16); the dated Copilot probe that owns shaping and
  header parity lands with Goal 0005. Claims about Copilot acceptance are therefore not made.
- ghc-proxy itself was not run (Goal 0022 owns the baseline). The S1 row is `ghcp-only` and no ratio is
  computed from it.
- Upstream error `type` normalization (`upstreamErrorType` for bodies without a usable `type`) is not
  implemented; Goal 0006 owns error dialects. 0001 passes status and body through unchanged, which the
  smoke fixture (a body that already carries `type`) exercises.
- Linux-x64, osx-arm64 and the tier-2 arm64 RIDs were not built on this Windows host; NativeAOT does
  not cross-compile. `.github/workflows/ci.yml` builds, tests, publishes and smoke-tests win-x64,
  linux-x64 and osx-arm64 on native runners (tier 2 non-blocking). Those CI jobs are the
  cross-platform evidence and had not run at implementation time.

## Environment deviations recorded in the design docs

- `nuget.config` uses the nuget.org V2 endpoint (`https://www.nuget.org/api/v2/`) with source mapping;
  `api.nuget.org` (V3) fails the TLS handshake from this host (2026-12-16). Same feed, same package
  hashes; see `docs/design/aot-and-dependencies.md`.
- `global.json` adds `"test": { "runner": "Microsoft.Testing.Platform" }`; without it the .NET 11 SDK
  refuses to run a TUnit/MTP project. SDK resolution is unchanged.
- No .NET 10 SDK is installed, so `harness-compile` (Goal 0002) is not part of this gate.

## Closure

This repository has no `goals/archive/` convention; the contract file stays at
`goals/0001-walking-skeleton.md` with `Status: Done`, and the goal index in `docs/design.md` says
`Done`. The generated `bench/results/<date>-<shortsha>-<host>.json` row is the evidence artifact for
the incremental S1 measurement and is left in the tree (it matches the `bench/results/*.json`
location named by performance.md; `.gitignore` only excludes `*.local.*`).
