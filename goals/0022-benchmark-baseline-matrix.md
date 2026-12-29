# 0022 - Benchmark: ghc-proxy baseline, equivalence check, full metric matrix

Status: Done (2026-12-29 merged PR #65; 2026-12-28 owner directive: contract and implementation in ONE PR with one Opus 5.5
review; no committed `docs/evidence/**` mutation logs or generated evidence; owner waiver for the
single PR size, see Size and owner waiver below)

Activation: full contract body below. Base `origin/main 79ba81b0`; branch merged `origin/main
b0c4ee1a` on 2026-12-29 so PR CI includes the current base. All prerequisites merged.
Prerequisite: **0011a, 0011b, 0011c, 0012, 0016a** merged (plus 0016b/0016c/0019b on main).
Design: [performance](../docs/design/performance.md) (binding, all sections), [parity matrix](../docs/design/parity-matrix.md)
(`Bytes`-tagged delta rows), [harness-and-ci](../docs/design/harness-and-ci.md), [security](../docs/design/security.md)
(`runtimeStatsEndpoint`), [aot-and-dependencies](../docs/design/aot-and-dependencies.md) (M4 BCL counters).

## Size and owner waiver

**Honest size: ~24 h (band 22-27 h) for one PR: contract + implementation + first numbers.** This is
above the 12 h contract ceiling and at the owner standing-rule ceiling (<=24 h). **2026-12-28 owner
directive: contract and implementation stay in ONE PR for a goal not yet started; report the stated
waiver if the size exceeds one day.** The work does not split cleanly because the contract's
mechanical Done-when and the first-numbers report depend on the harness modules, the fixture
baseline, and the CI workflow landing together.

| Area | Work | Estimate |
|---|---|---|
| A | `bench/baseline` pin/install, `MockTlsFront`, mock event stamps/AUR route/capture, `LoadClient` duration/TTFB/event metrics, `--runtime-stats` endpoint, harness modules `BenchJson`, `BenchBaseline`, `BenchProcesses`, `BenchEquivalence`, scenario/known-deltas tests | 10 h |
| B | `BenchMacro` M1-M5, `BenchColdStart` M6, `BenchSize` M7, `BenchReport` measured-vs-predicted, `BenchMicro --aot`, `bench.yml`, first numbers run/report | 11 h |
| C | Ready contract + design/parity/harness docs + parity Entry clauses + 0011 manifests + guards/CI verification | 3 h |
| | **Total** | **~24 h (22-27 h; waived single PR)** |

## Dated decisions (resolved from "Refine before activation")

- **Pinned ghc-proxy: `0.12.6` (2026-12-28).** `bench/baseline/package.json` pins exact `0.12.6` and
  `package-lock.json` pins every transitive package at the npmjs registry. npm latest on the pin date
  is `0.14.4`; its wire changes are not in the parity audit. `0.12.6` is the released package whose
  source matches the parity oracle commit `ee0b3d56` (the 0.12.5 reference tree plus msc-auth/harness
  changes only). `engines` require Node `>=26` and Bun `>=1.4`.
- **Headline host:** owner Windows 11 workstation `cpc-lhan-awgglb` (`win-x64`), quiet at measurement
  time; Node `v26.15.1`, Bun `1.5.0`, .NET SDK `11.0.101`. `.github/workflows/bench.yml`
  (`workflow_dispatch`, `ubuntu-latest`) is reproducibility evidence only, not headlines.
- **TLS front is feasible and shipped; no patched-baseline fallback.** `MockTlsFront` accepts
  `CONNECT host:443`, terminates TLS with an SNI leaf signed by a throwaway harness CA (written to
  `--tls-dir/ca-a.pem`), and relays plaintext to the mock. Node uses `NODE_USE_ENV_PROXY=1` +
  `HTTPS_PROXY` + `NO_PROXY=127.0.0.1,localhost` + `NODE_EXTRA_CA_CERTS`; Bun uses `HTTPS_PROXY` +
  `NODE_EXTRA_CA_CERTS`; ghcp uses `GHCP_USE_ENV_PROXY=1` + `GHCP_EXTRA_CA_CERTS`. On Windows the
  leaf is round-tripped through PFX with a persisted key (SChannel requirement). The documented
  fallback (pinned-commit patched build) stays unused and labeled.
- **Bun:** host Bun `1.5.0` is used when present; its column is `n/a` with the observed reason when
  Bun is absent or rejects the TLS-front setup. `bench.yml` installs Bun with pinned
  `oven-sh/setup-bun` (`bun-version: "1.5.0"`) and Node `26.15.1` with pinned
  `actions/setup-node`.
- **M4 sources:** ghcp `GET /_ghcp/runtime-stats` (opt-in `--runtime-stats`, loopback-only):
  `{schema_version, allocated_bytes, gen0, gen1, gen2, gc_pause_ms, working_set_bytes}` from
  `GC.GetTotalAllocatedBytes(true)`, `GC.CollectionCount(0..2)`, `GC.GetTotalPauseDuration()` and
  `Environment.WorkingSet`; snapshots bracket the measured window in `LoadClient`. Node: `n/a` with
  the observed reason (`--trace-gc` writes to a pipe-buffered stdout; no file redirect in this
  slice, so no fabricated zero count) until a stable capture exists. Bun: `n/a` unless a stable
  source appears. Micro: BenchmarkDotNet `[MemoryDiagnoser]` bytes/op.
- **Micro NativeAOT:** `bench micro --aot` passes `--runtimes nativeaot10.0` to the net10.0
  BenchmarkDotNet project (BenchmarkDotNet 0.15.8 `NativeAot10` toolchain), alongside the JIT default.
- **Single-PR evidence policy (owner 2026-12-28):** mutation red/green logs and generated evidence
  are NOT committed under `docs/evidence/**`; CI produces/checks them as artifacts. Already merged
  frozen evidence is untouched. The goal file keeps mechanical Done-when only.

## Base facts and real anchors (verified on origin/main 79ba81b0)

- **Mock upstream:** `tools/Ghcp.MockUpstream/MockEndpointMap.cs` serves `/chat/completions`
  (`HandleChatAsync`: S1 non-stream, S2 stream, S5 via chat model `claude-sonnet-5`),
  `/v1/messages` (`HandleMessagesAsync`: S3 non-stream, S4 stream), `/responses`
  (`MockEndpointMap.Responses.cs`: S6 via `mock-responses-only`, S7 via streaming), token exchange
  (`HandleTokenAsync`) and the AUR `PKGBUILD` route (`AurPkgbuildPath`, line 34) for ghc-proxy's
  editor-version lookup. `MockCaptureWriter` records body, body SHA-256, sorted header names,
  selected header values and token validity as `requests-*.jsonl`. New in this goal:
  `MockTlsFront` (`MockTlsFront.cs:18`), `MockEventStamper` (`MockEventStamper.cs:13`, fixed-width
  `[[ghcp-send=<20 digits>]]` marker in a designated text field), `--tls-front/--tls-dir/--stamp-events`
  options in `MockUpstreamProgram.cs`.
- **Load client:** `tools/Ghcp.LoadClient/LoadClientProgram.cs` options include `--duration`,
  `--warmup-seconds`, `--result-file`; `LoadClientResult.cs` writes `samples_us`, `ttfb_us` /
  `ttfb_samples_us`, `events`, `event_latency_us` / `event_latency_samples_us`,
  `measured_requests`, `errors`, `elapsed_ms`, `requests_per_second`. M2(c) event latency is
  `(receive stamp - embedded send stamp)` on the same host monotonic clock.
- **Product runtime stats:** `src/Ghcp/Features/RuntimeStats/RuntimeStatsEndpoint.cs` (`Path =
  "/_ghcp/runtime-stats"`), `RuntimeStatsHandler.cs`, `GhcpRuntimeOptions.RuntimeStats`,
  `start --runtime-stats` in `StartCommand`; mapped only when enabled and loopback-only. Tests:
  `tests/Ghcp.HostTests/RuntimeStatsTests.cs` (2 cases) and
  `tests/Ghcp.HostTests/MockTlsFrontTests.cs` (2 cases, custom root trust with
  `RevocationMode.NoCheck` on Windows).
- **Harness modules (new unless named):** `.harness/BenchJson.fs` (canonical JSON/SSE/byte compare,
  stamp stripping), `.harness/BenchBaseline.fs` (pin/install/entry script),
  `.harness/BenchProcesses.fs` (isolation, mock/proxy processes, runtime versions, runtime-stats
  fetch, CPU/RSS, GC trace parser, affinity), `.harness/BenchEquivalence.fs` (known-deltas loader
  and validation, scenario runner, capture comparison), `.harness/BenchStatistics.fs` (existing
  bootstrap + `ratioIntervals`), `.harness/BenchMacro.fs` (rewritten M1-M5), `.harness/BenchColdStart.fs`,
  `.harness/BenchSize.fs`, `.harness/BenchReport.fs` (rewritten measured-vs-predicted), existing
  `.harness/BenchCompare.fs`, `.harness/BenchMicro.fs` (`--aot`), `.harness/Proc.fs`
  (`ProcessorAffinity` helpers), `.harness/Cli.fs`, `.harness/CliUsage.fs`, `.harness/SelfTest.fs`.
- **Fixtures:** `bench/scenarios/scenarios.json` S1-S7 (S3-S7 `stage: pre-parity` removed),
  `bench/scenarios/s{1..7}/request.json`, response fixtures, upstream oracles; S2 response 202 data
  lines (200 chunks + terminal frames), S4 200 named events, S5 response 201 data lines / client
  `client.messages.sse` 207 `data:` lines, S6 response 12 named events / client 14 `data:` lines, S7
  6 named events and 6 client `data:` lines; request sizes 964 B (S1), 386 B (S2), 204,801 B (S3/S4),
  204,800 B (S5), 204,804 B (S6), 20,481 B (S7). `bench/scenarios/known-deltas.json` is new.
  `bench/fixtures/compare/` and golden outputs are existing. `bench/baseline/package.json` +
  `package-lock.json` are new. Existing `bench/results/*.json` 0001 pre-parity rows stay readable.
- **Micro project:** `bench/Ghcp.Benchmarks/Ghcp.Benchmarks.csproj` targets `net10.0`;
  `JsonStreamRewriterBenchmarks` with `[MemoryDiagnoser]`, thresholds S1 <= 4,096 B / S2 <= 256 B.
- **Smoke and codec checks:** `.harness/Smoke.fs` checks `chat-non-stream /chat/completions|/v1/chat/completions`,
  `chat-stream ...`, `S1 upstream shape ...`; `.harness/SmokeChat.fs` checks `S3 upstream shape
  /v1/messages`, `S4 upstream shape /v1/messages`, `s5-messages-chat-only-client-events`,
  `s5-messages-chat-only-upstream-body`, S6 translated Responses checks, `responses-stream S7
  /v1/responses`, `S7 upstream shape /v1/responses`; `tests/Ghcp.CodecTests/MessagesToResponsesBenchTests.cs`
  has `ScenarioFixtureIsConsistent` and `SmokeRunsTheTranslatedResponsesCell`.

## 1. Fairness rules (binding; rules 1-6 of performance.md)

1. **Equivalent work, verified.** Mock captures every upstream request (body + headers). For each
   scenario the harness compares ghcp, node and bun: canonical JSON bodies (sorted keys, normalized
   numbers), upstream header-name sets and tracked values after removing per-request values
   (`x-request-id`, `x-interaction-id`, `x-client-*`, `editor-version` value) and HTTP-stack
   transport defaults (`accept`, `accept-encoding`, `accept-language`, `connection`,
   `content-length`, `host`, `sec-fetch-mode`, `transfer-encoding`, `user-agent`); client status and
   response bytes, canonicalized the same way (SSE parsed as event lists with stamp markers
   stripped). Only `bench/scenarios/known-deltas.json` adds normalizations: exactly one entry per
   parity-matrix delta row tagged `Bytes: upstream` or `client` (42 rows; ids equal; `self-test`
   fails on missing/extra/duplicate/wrong-kind entries). Every Chat scenario (S1, S2, S5) normalizes
   only `chat-token-field` (`max_completion_tokens` <-> `max_tokens` equal value); `exclude` entries
   are not applied; header drops are `anthropic-version` and `x-github-api-version`/`x-llm-api-version`.
2. **Normal configuration.** ghc-proxy runs unmodified: no `--proxy-env`; Node runs
   `node <pkg>/dist/main.mjs` with `NODE_USE_ENV_PROXY=1`, `HTTPS_PROXY`, `NO_PROXY=127.0.0.1,localhost`,
   `NODE_EXTRA_CA_CERTS`; Bun uses `HTTPS_PROXY` + `NODE_EXTRA_CA_CERTS` (no Node-only env needed).
   ghcp uses `GHCP_USE_ENV_PROXY=1` (never `--proxy-env`) + `GHCP_EXTRA_CA_CERTS`. Hot path stays
   loopback (NO_PROXY). Comparison runs never use `githubApiBaseUrl` override.
3. **Same startup work, isolated environment.** Per-run empty temp dirs for `HOME`, `USERPROFILE`,
   `LOCALAPPDATA`, `APPDATA`, `PROGRAMFILES`, `PROGRAMFILES(X86)`, `XDG_DATA_HOME`,
   `XDG_CONFIG_HOME`, `XDG_CACHE_HOME`, `TMPDIR`/`TEMP`/`TMP`; `PATH` scrubbed of directories with
   `code*` executables; `GHCP_HOME` and ghc-proxy app dir under temp `HOME`; `config.json` pins
   `upstreamQueueConcurrency`. Result JSON records redirected variable names, which absolute VS Code
   candidates exist, and `headline` (false if any candidate exists). The remote editor-version URL is
   served by the mock (AUR route).
4. **Same transport on every OS.** Startup calls on all three proxies go through the same TLS front
   with the harness CA; no `githubApiBaseUrl` override. `MockTlsFront` works on win-x64/linux-x64/
   osx-arm64; CI smoke exercises the front on the host OS.
5. **Same limits.** `upstreamQueueConcurrency` pinned to >= max client concurrency for both proxies
   (`--queue-concurrency`, default max of `--concurrency`; M3 sweep uses 512). Request logging/dashboard
   recording stay at defaults. All pinned settings and offsets go in result JSON.
6. **Same feature level.** Headline ratios only from a build with 0012 queue and 0016a observability;
   `bench/scenarios/scenarios.json` has no `stage: pre-parity` rows after 0022. Historical 0001 rows
   keep `run_kind: "ghcp-only"` / `stage: "pre-parity"` and are never compared.

## 2. Scenario acceptance (S1-S7)

`bench equivalence --scenario Sx` runs ghcp, node and, when installed, bun in isolated processes,
requires one token exchange plus exactly one generative upstream capture per target, status 200,
zero `deprecated-field-guard` findings on the ghcp capture, and zero compare failures. A mismatch
blocks that scenario's ratio (failure control). Counts are fixture-pinned and asserted by the
existing smoke/codec checks.

| Id | Wire path | Mode | Request / response fixture | Counts / checks | Equivalence command | Existing smoke / test checks |
|---|---|---|---|---|---|---|
| S1 | chat -> chat passthrough-patched | non-stream | `s1/request.json` 964 B (`max_tokens: 64` upgraded); `s1/response.json` 457 B | 1 upstream request, 1 client JSON response | `bench equivalence --scenario S1` | `chat-non-stream /chat/completions` and `/v1/chat/completions`; `S1 upstream shape ...` |
| S2 | chat -> chat passthrough-patched | stream | `s2/request.json` 386 B (`max_tokens: 200` upgraded); `s2/response.sse` 49,301 B | 202 `data:` lines (200 chunks + terminal frames), `[DONE]` | `bench equivalence --scenario S2` | `chat-stream /chat/completions` and `/v1/chat/completions`; held S2 drain check |
| S3 | messages -> messages passthrough-patched | non-stream | `s3/request.json` 204,801 B; `s3/response.json` 269 B | 1 upstream request, 1 client JSON response; 30 tools/40 turns | `bench equivalence --scenario S3` | `S3 upstream shape /v1/messages`; bytes equal response |
| S4 | messages -> messages passthrough-patched | stream | `s4/request.json` 204,801 B; `s4/response.sse` 26,757 B | 200 named events | `bench equivalence --scenario S4` | `S4 upstream shape /v1/messages`; SSE bytes equal |
| S5 | messages -> chat translated | stream | `s5/request.json` 204,800 B; `s5/response.sse` 32,985 B; `s5/client.messages.sse` | 201 upstream `data:` lines; 207 client `data:` lines | `bench equivalence --scenario S5` | `s5-messages-chat-only-client-events`; `s5-messages-chat-only-upstream-body` |
| S6 | messages -> responses translated | stream | `s6/request.json` 204,804 B; `s6/response.sse` 2,349 B; `s6/client.messages.sse` | 12 upstream named events; 14 client `data:` lines; reasoning carriers | `bench equivalence --scenario S6` | `MessagesToResponsesBenchTests.ScenarioFixtureIsConsistent`; translated Responses smoke cases (`messages-responses-only-translated`, `messages-chat-responses-translated` + `-upstream-body`) |
| S7 | responses -> responses passthrough-patched | stream | `s7/request.json` 20,481 B; `s7/response.sse` 1,199 B; `s7/response.client.sse` | 6 named events; 6 client `data:` lines; store false, ids stabilized | `bench equivalence --scenario S7` | `responses-stream S7 /v1/responses`; `S7 upstream shape /v1/responses` |

`bench equivalence --scenario all` covers all seven; any scenario fail exits non-zero. The
`known-deltas.json` validator runs on every invocation and in `self-test` (`bench.known-deltas`
positive + missing/extra/wrong-kind/duplicate negatives).

## 3. M1-M7 command matrix

| Metric | Command (binding defaults; `fsion build.fsx --` or `dotnet fsi build.fsx --`) | Pass / label rules |
|---|---|---|
| M1 overhead non-stream p50/p99 | `bench macro --scenario S1,S3 --target all --concurrency 1,32 --duration 30 --warmup-seconds 10 --repetitions 5 --queue-concurrency 32 --proxy-cores 2` | 5 interleaved repetitions; `direct` first each rotation; p50/p99 overhead CIs; ratio vs Node/Bun uses `ratioIntervals` with lower bound; target met only if lower bound >= 100x; floor-limited label when ghcp p50 CI upper < floor |
| M2 SSE TTFB/completion/per-event | `bench macro --scenario S2,S4,S5,S6,S7 --target all --concurrency 1,32 --duration 30 --warmup-seconds 10 --repetitions 5 --stamp-events --queue-concurrency 32 --proxy-cores 2`; M2(c): same with `--inter-event 5 --concurrency 1 --duration 30 --warmup-seconds 10 --repetitions 5 --stamp-events` | TTFB p50/p99 and completion (latency) intervals per target; event p99 interval when `--inter-event > 0`; mock `inter_event_ms` recorded; floor-limited rule applies |
| M3 throughput saturation | `bench macro --scenario S1 --target all --sweep --duration 30 --warmup-seconds 10 --repetitions 5 --queue-concurrency 512 --proxy-cores 2 --runtime-stats` | one result file per `c` in 1,2,4,8,16,32,64,128,256,512; error rate < 0.1%; report max sustained req/s and req/s per proxy CPU-second; proxy pinned to 2 cores (label unpinned on macOS or <4 logical cores) |
| M4 GC work | ghcp: `bench macro --scenario S1 --target direct,ghcp --concurrency 1 --duration 30 --warmup-seconds 10 --repetitions 5 --runtime-stats --label "M4 ghcp"`; Node: `bench macro --scenario S1 --target direct,node --concurrency 1 --duration 30 --warmup-seconds 10 --repetitions 5 --trace-gc --label "M4 node"`; micro: `bench micro --job short` and `bench micro --aot --job short` | ghcp `allocated_bytes_per_request`, GC count/pause per 100k from snapshots; Node `gc {status:"n/a", reason}` with the observed pipe-buffering reason (no fabricated zero; file redirect is required before claiming a count); Bun n/a; zero GC prints `0 GCs in N requests` and floor-limited ratio, never divides by zero; micro thresholds S1 <= 4,096 B, S2 <= 256 B |
| M5 steady-state RSS | `bench macro --scenario S1 --target all --concurrency 32 --duration 30 --warmup-seconds 10 --repetitions 5 --steady-seconds 60 --queue-concurrency 32 --label "M5 steady"` | `rss.idle_bytes` after startup before traffic, `rss.steady_bytes` after 60 s at c=32 on S1, `rss.final_bytes` after measured windows; report RSS ratio vs Node/Bun |
| M6 cold start | `bench cold-start --target all --runs 20 --timeout 30` | spawn -> first 200 of S1 with 1 ms connect polling; 20 runs each; fresh isolated HOME per run; includes credential load, token exchange through TLS front, model catalog and editor-version lookup; p50/p95/min/max/errors; target >= 100x vs Node; Bun n/a if absent |
| M7 binary / install size | `bench size [--rid <rid>] [--no-publish]` | ghcp published single-file bytes; ghc-proxy package = `node_modules` (dist + prod deps); with node; with bun; ratios; Bun n/a if absent |
| Report / compare | `bench report [--input <file>]`; `bench compare <before.json> <after.json>` | report deterministic, no timestamps/host paths, measured vs predicted M1-M7; compare is a valid input from any macro JSON (targets.direct/ghcp.repetitions, gc{count,requests}, baseline_overhead_us.p50) |

Macro defaults: `--scenario S1`, `--target ghcp,direct`, `--concurrency 1,32`, `--duration 30`,
`--warmup-seconds 10`, `--repetitions 5`, `--inter-event 0`, `--proxy-cores 2`, queue = max
concurrency. Reduced runs are allowed only with `--label` stating the reduced window (e.g.
`"first numbers (reduced window)"`) and the result JSON carries `label` and the actual pinned
settings; the report prints the label. Full headline runs use the matrix commands above.

## 4. Result JSON schema, fingerprint, statistics and data hygiene

Result files under `bench/results/<date>-<shortsha>[-dirty]-<host>-<scenario>-c<conc>[-events|-steady|-stats|-gc].json`
(macro; suffixes combine in order `events`, `steady`, `stats`, `gc` when inter-event/stamp, steady
phase, runtime-stats and trace-gc are on), `...-coldstart.json`, `...-size.json` are
`schema_version: 2`, `kind: "macro" | "cold-start" | "size"`.
Common fields: `fingerprint` (SHA-256 of schema kind, scenario, concurrency, duration/warmup,
repetitions, inter-event, stamp, runtime-stats trace-gc flags, steady seconds, proxy cores, source
commit/dirty, scenario request SHA-256 and runtimes), `source {commit, dirty}`, `runtime_identifier`,
`machine` (lower-case host label), `os`, `logical_cores`, `dotnet_version`, `runtimes {node?, bun?}`.
Macro also carries `scenario`, `concurrency`, `duration_seconds`, `warmup_seconds`, `repetitions`,
`inter_event_ms`, `stamp_events`, `label?`, `mock {ttfb_ms, inter_event_ms, stamp_events}`,
`settings {targets, upstream_queue_concurrency, runtime_stats, trace_gc, affinity {applied,
platform, reason, proxy_cores, mock_cores, client_cores}}`, `isolation {redirected_variables,
absolute_candidates [{path, exists}], path_removed_directories, headline}`, `floor_us`,
`steady? {seconds, requests, errors}`, `comparisons` per target, `targets` per target
(`repetitions`, `ttfb_repetitions`, `event_repetitions`, first-window `latency_us` / `ttfb_us` /
`event_latency_us` / `measured_requests`, totals `total_measured_requests`, `errors`, `events`,
`total_elapsed_ms`, `requests_per_second`, `cpu {cpu_ms, cpu_seconds, requests_per_cpu_second}`,
`rss {idle_bytes, final_bytes, steady_bytes}`, optional `gc {count, requests, pause_ms,
pause_ms_per_100k_requests, gen0..2, allocated_bytes, allocated_bytes_per_request, source}` or `gc
{status:"n/a", reason, source}`, and
`status:"n/a", reason` for unavailable Bun), top-level `overhead_us {p50, p99}`,
`baseline_overhead_us {p50, p99}` (ghcp vs direct, for `bench compare`), top-level
`gc {count, requests}` when ghcp stats exist. Cold-start and size carry their target sections as
defined by the commands. Comparison objects add `floor_limited_p50`, `floor_limited_ratio_p50`,
`target_met` (100x only on the lower CI bound; floor-limited uses `other_overhead / floor`),
`samples_insufficient`/`samples_reason` when either side has fewer than 20 measured requests, and
`event_p99_status:"n/a"`/`event_p99_reason` for insufficient or negative-lower-CI event intervals.
No timestamp fields, temp paths or host-absolute paths in JSON.

Statistics (binding): 10,000 bootstrap resamples, fixed seed `20260102`, 95% CIs, stratified by
repetition; point estimate is the raw pooled quantile difference; ratio CIs use the same resamples
(`BenchStatistics.ratioIntervals`). Floor = `3 x` direct p50 inter-repetition spread (max - min);
if ghcp p50 CI upper < floor, ratio is reported as `>= baseline_overhead / floor (floor-limited)`.
Zero GC: `0 GCs in N requests; ratio >= ghc-proxy_count_per_100k / (100000/N) (floor-limited)`.
Regression rule (`bench compare`): p50 overhead regression is `< max(5 us, 10%)`, or CIs overlap;
non-zero exit on regression. All samples are raw per-request values carried in the result files
and in `bench/fixtures/compare/` goldens.

## 5. Harness and CI implementation contract

- `.harness/BenchEquivalence.fs`: `known-deltas.json` loader/validation; scenario table from
  `bench/scenarios/scenarios.json`; isolated mock+proxy per target; `deprecated-field-guard` scan of
  ghcp captures; canonical comparison; `--json` report; exit 1 on any mismatch.
- `.harness/BenchMacro.fs`: cell runner with fresh mock/proxies per scenario+concurrency, interleaved
  rotation `[direct, ghcp, node, bun]`, separate warmup/measured `LoadClient` invocations so M4
  snapshots bracket the measured window, disabled mock capture during load, runtime-stats/GC-log
  deltas, CPU/RSS, optional steady phase, affinity plan, comparison/floor/ratio JSON, result file.
- `.harness/BenchColdStart.fs`: 20-run spawn-to-first-200 S1 poller, fresh isolation each run,
  deterministic cold-start JSON. `.harness/BenchSize.fs`: published ghcp single file, ghc-proxy
  package, node/bun executables, ratios, size JSON.
- `.harness/BenchReport.fs`: deterministic Markdown rendering with Provenance, Measured vs predicted
  M1-M7, Macro measurements, Overhead comparisons, Legacy rows, Cold start, Binary size; no host
  paths or timestamps. Existing legacy rows remain parseable.
- `.harness/BenchMicro.fs`: `--aot` passes `--runtimes nativeaot10.0`; JIT default unchanged.
- `.harness/Cli.fs`/`CliUsage.fs`: `bench baseline-setup | equivalence | macro | cold-start | size |
  micro [--aot] | compare | report` with the options in the matrix.
- `.github/workflows/bench.yml`: `workflow_dispatch` inputs scenario, target, concurrency, duration,
  warmup_seconds, repetitions, cold_runs; `ubuntu-latest`; pinned checkout/setup-dotnet(10.0.405)/
  setup-node(26.15.1)/setup-bun(1.5.0); runs baseline-setup, equivalence all, macro (inputs, `--no-publish`),
  cold-start (inputs, `--no-publish`), size, report; uploads `bench/results/*.json` and
  `docs/perf/report.md`; read-only permissions and telemetry opt-outs per `workflow-guard`.
- PR CI runs `bench micro --job dry` as before; bench.yml is dispatch-only.

## 6. First numbers runbook (implementation PR; exact commands)

Run from the repo root on the headline host with Node 26 (`node --version` >= 26) and optionally Bun.
Locally set `NuGetAudit=false` only if the audit feed is unreachable; never commit a feed workaround.

```text
dotnet fsi build.fsx -- bench baseline-setup
dotnet fsi build.fsx -- bench equivalence --scenario all --json artifacts/bench-equivalence.json
dotnet fsi build.fsx -- bench macro --scenario all --target all --concurrency 1,32 --duration 5 --warmup-seconds 2 --repetitions 2 --runtime-stats --trace-gc --label "first numbers (reduced window)" --no-publish
dotnet fsi build.fsx -- bench macro --scenario S2,S4,S5,S6,S7 --target all --concurrency 1 --duration 5 --warmup-seconds 2 --repetitions 2 --inter-event 5 --stamp-events --label "first numbers M2c (reduced window)" --no-publish
dotnet fsi build.fsx -- bench macro --scenario S1 --target all --concurrency 32 --duration 5 --warmup-seconds 2 --repetitions 1 --steady-seconds 60 --label "first numbers M5 (reduced window)" --no-publish
dotnet fsi build.fsx -- bench cold-start --target all --runs 20 --timeout 30 --no-publish
dotnet fsi build.fsx -- bench size
dotnet fsi build.fsx -- bench report
dotnet fsi build.fsx -- bench compare bench/fixtures/compare/before-stable.json bench/fixtures/compare/after-stable.json
```

Expected outputs: `bench/results/<date>-<sha>[-dirty]-<host>-S1..S7-c1|c32-stats-gc.json` (first
numbers M1/M2; streaming rows do not stamp unless `--stamp-events`/inter-event is set),
`...-S2,S4..S7-c1-events.json` (M2c), `...-S1-c32-steady.json` (M5),
`...-coldstart.json`, `...-size.json`, and
`docs/perf/report.md`; every result has `fingerprint`, source commit/dirty, pinned settings,
isolation block, target samples/CIs/floor labels; the report's Measured vs predicted table lists
ghcp vs Node/Bun ratios per scenario and labels reduced runs. Commit `bench/results/*.json` and
`docs/perf/report.md`; do not commit `artifacts/bench-equivalence.json` or any `docs/evidence/**`
mutation logs. Full headline commands are the M1-M7 matrix rows (30 s windows, 10 s warmup, 5 reps);
the reduced-window first numbers are labeled as such until 0023/0024 replace them.

## 7. Mutation plan (ids; no committed logs per owner 2026-12-28)

Each mutation is one line, run on the implementation PR as a CI artifact red/green log (not committed
under `docs/evidence/**`); the failing self-test/unit test is named and must fail in the red log and
pass after restore.

| Id | Mutation | Must fail |
|---|---|---|
| bench-m01 | Change `BenchBaseline.PinnedVersion` or `entryScript` path | `self-test --filter bench.baseline-pin` and `bench equivalence --scenario S1` |
| bench-m02 | Remove `chat-token-field` from `known-deltas.json` (or add a wrong id) | `self-test --filter bench.known-deltas` and `bench equivalence --scenario S1` |
| bench-m03 | Change `MockEventStamper` marker width / omit stamp in S2 | `Ghcp.HostTests.MockTlsFrontTests.StampEventsEmbedsAFixedWidthSendMarker` |
| bench-m04 | Break `BenchJson.stripStampMarker` fixed-width marker scan | `self-test --filter bench.stamp-marker` |
| bench-m05 | Corrupt `MockTlsFront` SNI leaf / CA path | `Ghcp.HostTests.MockTlsFrontTests.FrontTerminatesTlsForConnectAndServesMockEndpoints` |
| bench-m06 | Remove `--runtime-stats` mapping or make endpoint non-loopback | `Ghcp.HostTests.RuntimeStatsTests` (2 cases) |
| bench-m07 | Break `BenchProcesses.parseTraceGcText` GC keyword or pause parsing | `self-test --filter bench.gc-trace` |
| bench-m08 | Invert `ratioIntervals` denominator or drop stratified draw | `self-test --filter bench.ratio-interval` |
| bench-m09 | Break `BenchProcesses.sanitizePath` isolation marker removal | `self-test --filter bench.isolation-path` |
| bench-m10 | Emit a host path/timestamp or make `BenchReport` non-deterministic | `bench.report-v2-deterministic` |
| bench-m11 | Break `BenchCompare` floor/zero-GC handling | `bench.compare-*` golden cases |

Every named self-test case and TUnit method exists and is exercised by the Done-when or guard
commands; mutation logs are CI artifacts only (owner policy 2026-12-28).

## 8. Mechanical Done-when

Run from the repo root after the last edit; all must exit 0 (NuGetAudit=false only on hosts without
an audit feed):

```text
NuGetAudit=false dotnet build .harness/Ghcp.Harness.fsproj -warnaserror
NuGetAudit=false dotnet fsi build.fsx -- self-test --filter-prefix bench.
NuGetAudit=false dotnet fsi build.fsx -- gate --group guards
NuGetAudit=false dotnet fsi build.fsx -- gate --group build
NuGetAudit=false dotnet fsi build.fsx -- test --filter DeltaRegistryTests
NuGetAudit=false dotnet fsi build.fsx -- test --filter MessagesToResponsesBenchTests
dotnet fsi build.fsx -- bench baseline-setup
dotnet fsi build.fsx -- bench equivalence --scenario all --json artifacts/bench-equivalence.json
dotnet fsi build.fsx -- bench micro --job dry
dotnet fsi build.fsx -- bench report
```

Additional must-pass checks: `evidence-guard` returns `[]` against `origin/main 79ba81b0`;
`git diff --check` clean; `loc-guard`, `naming-guard`, `slice-deps-guard`, `workflow-guard`,
`scrape-guard` pass with no new waivers; `bench.yml` is valid and pinned; `bench/results/` contains
the first-numbers JSON and `docs/perf/report.md` renders measured vs predicted M1-M7; both
`tests/Ghcp.HostTests/RuntimeStatsTests` and `MockTlsFrontTests` pass (`test --filter RuntimeStatsTests`
/ `--filter MockTlsFrontTests`). No committed `docs/evidence/**` mutation logs or generated
evidence.

## 9. Failure control, out of scope, evidence

- **Failure control:** a scenario equivalence mismatch blocks that scenario's ratio; a metric that
  cannot be measured comparably (missing Bun, TLS rejection, missing trace source, insufficient
  samples) is `n/a` with the observed reason; errors or a missing measured window fail the command;
  no tuning in this goal.
- **Out of scope:** optimization toward 100x (0023); final owner-gated report (0024); merging the PR
  (only the owner merges).
- **Evidence plan:** checked-in first-numbers result JSON + `docs/perf/report.md` (measured on clean
  HEAD `d7b58adb`, reduced 5 s/2 s x2 windows, label `first numbers (reduced window)`); CI
  artifacts for equivalence JSON, bench.yml results, and mutation red/green logs; reproduction
  commands above; deviations (Windows headline host, Node 26, Bun availability, reduced-window
  label) listed in the report/PR.
- **First-numbers observations (reduced window, honest):** On clean `d7b58adb`, S1 c=1 overhead p50
  is 3.6 ms ghcp vs 7.4 ms Node vs 6.7 ms Bun; the floor is 10.8 ms, so ghcp's upper bound is below
  it and both ratios are reported floor-limited (`>= 0.69x` Node, `>= 0.62x` Bun), target not met.
  S1 c=32 overhead p50 is 6.5 ms ghcp vs 66.8 ms Node vs 10.7 ms Bun (10.3x / 1.6x, target not
  met); other c=32 ratios are 7.6x/7.5x (S2), 3.6x/1.1x (S3), 5.2x/2.5x (S4), 20.9x/20.7x (S5),
  2.1x/1.5x (S6), 16.0x/10.2x (S7), all below 100x. Translated c=1 runs are worse for ghcp (S3
  overhead 93.3 ms vs 10.2/6.8 ms; S5 101.6 ms vs 20.0/8.6 ms). M4 publishes ghcp snapshots
  (S1 c=1: 2 GC/919 req, pause 326.4 ms/100k, 25,672 B/req) and Node `gc n/a (pipe-buffered
  --trace-gc stdout; no fabricated zero)`. M2(c) reduced windows have 1-2 measured requests on
  S2/S4/S5, so event overhead is `n/a (insufficient samples)`; raw per-target event p99 values
  (e.g. S2 ghcp 67.3 ms vs Node 30.0 ms; S5 ghcp 75.2 ms vs Node 19.8 ms, first window) are not
  overhead estimates and are not pass/fail evidence, and S6/S7 unstable event intervals are `n/a
  (unstable interval)` where the lower CI crosses zero. M5 steady RSS (60 s, c=32) is ghcp 77.7 MB
  vs Node 145.0 MB vs Bun 75.2 MB. Cold-start p50 is ghcp 843.7 ms vs Node 824.8 ms vs Bun 722.4 ms
  (no speedup; TLS-front/token path dominates). M7 is 24.25 MB vs 33.1 MB package (1.36x) and
  127.4 MB with Node. These are reproduction evidence for 0023/0024, not acceptance of the 100x
  target.
- **Mergeable alone:** yes (one PR per owner directive).
