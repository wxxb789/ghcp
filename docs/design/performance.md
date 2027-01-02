# Performance: Goal 0023 phase B targets

## Interpretation (binding)

**The owner dropped the 100x-vs-ghc-proxy target on 2026-12-29 (decision item 78).** It is recorded
here as history because the M1-M7 table below, Goal 0022's measured-vs-predicted rows and the
`bench report` "predicted" column were built against it; it is no longer an acceptance target.

Goal 0023 phase B (binding, owner decision 2026-12-29):

1. **No scenario slower than Node.** Measured on a quiet host against a same-run Node baseline;
   end-to-end scenario numbers (M1-M7 / S1-S7 as applicable) decide.
2. **Small-request S1 added overhead p50 <= 250 us** (`ghcp - direct`, c=1, quiet host).
3. **Cold start to first served request <= 200 ms p50** (spawn -> first served S1 200, 20 runs).

Phase B also closes the four ranked phase-A bottlenecks (payload-scaled JSON pipeline, translated
Responses S6, allocation amplification/GC, S4 SSE forwarding wait) when a profile-targeted change
measures a gain; a change that does not measurably help is dropped. Goal 0024's final report states
the phase-B measurements against these three targets and the recorded physical floors.

The historical 100x interpretation, still used by the M1-M7 *predicted* column: end-to-end latency of
a real request is dominated by the Copilot round trip, so the ratio applied to **proxy-owned costs**
against a deterministic local mock upstream, reported as `ghc-proxy value / ghcp value` (inverse for
throughput), with an achievable-ratio prediction where 100x is physically unreachable.

## Fairness rules (a comparison run violating any rule is invalid)

Rules 1-6 govern runs that compare ghcp with ghc-proxy (`bench compare`, Goals 0022-0024).
ghcp-only regression and pre-parity runs (Goals 0001, 0012, 0016a) reach the mock token
exchange through the `githubApiBaseUrl` test override instead of the TLS front, follow rules 5-6
only, and carry `run_kind: "ghcp-only"` in their result JSON, plus `stage: "pre-parity"` for
builds before 0012 and 0016a are both in place (rule 6). No ratio against ghc-proxy is ever computed
from them.

1. **Equivalent work, verified.** The mock records every upstream request it receives (body and
   headers). For each scenario, the harness compares what ghcp and ghc-proxy sent: canonicalized
   JSON bodies (sorted keys, normalized numbers) must be equal, and header sets must be equal
   after removing per-request values (`x-request-id`, `X-Interaction-Id`, `X-Client-*` ids,
   `editor-version` value) and HTTP-stack transport defaults that no proxy controls (`accept`,
   `accept-encoding`, `accept-language`, `connection`, `content-length`, `host`, `sec-fetch-mode`,
   `transfer-encoding`, `user-agent`).
   The mock also replays the same response bytes to both, and the harness checks that the bytes
   each proxy returned to the load client are equal after the same canonicalization. The only
   normalizations beyond canonicalization are the entries in `bench/scenarios/known-deltas.json`:
   one per parity-matrix delta row tagged `bytes: upstream` or `client` (parity-matrix.md). Every
   Chat scenario normalizes `chat-token-field` (ghcp sends `max_completion_tokens`, ghc-proxy
   `max_tokens`, with equal value); `normalize-json` and `compare-event-lists` entries name the
   canonical JSON / SSE event-list comparison already used for response bytes; `exact` entries
   require strict field equality inside that comparison; `drop-header` entries remove the listed
   upstream header names; `exclude` entries are not applied and no headline scenario triggers
   them. Any other mismatch fails the scenario.
2. **Normal configuration.** ghc-proxy runs the way users run it: no `--proxy-env` (its per-URL
   undici dispatcher adds per-request work). Startup calls are routed through the mock's TLS front
   with Node's built-in `NODE_USE_ENV_PROXY=1` + `HTTPS_PROXY` + `NO_PROXY=127.0.0.1,localhost`
   (Node >= 24; ghc-proxy requires >= 26) and natively by Bun. ghcp uses its mirror switch
   `GHCP_USE_ENV_PROXY=1` (never `--proxy-env`; both set the same `UpstreamProxyMode`, see
   security.md). The hot path bypasses the proxy env on both sides because `endpoints.api` points
   at plain loopback and `NO_PROXY` covers it.
3. **Same startup work, isolated environment.** Both proxies run with the same isolated
   environment:
   - `HOME`, `USERPROFILE`, `LOCALAPPDATA`, `APPDATA`, `PROGRAMFILES`, `PROGRAMFILES(X86)`,
     `XDG_DATA_HOME`, `XDG_CONFIG_HOME`, `XDG_CACHE_HOME` and `TMPDIR`/`TEMP`/`TMP` point at
     per-run empty temp dirs;
   - `PATH` contains no `code*` executable;
   - `GHCP_HOME` and ghc-proxy's app dir live under the temp `HOME`.

   This makes inert the parts of the local VS Code probe that are rooted in those variables: the
   `code --version` exec and the `%LOCALAPPDATA%`/`%PROGRAMFILES%`/`~/Applications` `package.json`
   candidates. The absolute candidates (`/usr/share/code*`, flatpak, `/Applications/...`) cannot be
   redirected. ghcp implements the identical candidate list (parity row), so both sides do the same
   reads. The harness records which absolute candidates exist on the host in the result JSON, and
   headline hosts must report none. The remote URL is served by the mock for both sides.
4. **Same transport on every OS.** ghcp also routes startup calls through `HTTPS_PROXY` to the same
   TLS front (via `GHCP_USE_ENV_PROXY=1`) and trusts the harness CA through `GHCP_EXTRA_CA_CERTS`
   (aot-and-dependencies.md), so neither side has a TLS handshake the other skips. Comparison runs
   never use the `githubApiBaseUrl` override (see the scope note above).
5. **Same limits.** Upstream queue concurrency is pinned to >= the scenario's max client concurrency
   for both proxies (`upstreamQueueConcurrency` in each config); request logging and dashboard
   activity recording stay at defaults (on) for both. All pinned settings are written into the
   result JSON.
6. **Same feature level.** Headline ratios are measured only on a ghcp build with observability
   (0016a) and queue (0012) in place. Earlier rows carry `stage: "pre-parity"` and are not compared with
   ghc-proxy.

## Metrics

| Id | Metric | Definition | Target | Predicted | Why |
|---|---|---|---|---|---|
| M1 | Overhead, non-stream, p50/p99 | `Q(t_proxied) - Q(t_direct)` for quantile Q; same payload, mock and load client; `t` = request start to last body byte. c=1 and c=32 (below queue limit) | >= 100x | p50 c=1: 20-60x (S1/S2), 50-150x (S3-S6). p99 c=32: 50-200x | ghcp adds a second loopback hop (~15-40 us) no implementation avoids; ghc-proxy rebuilds and re-serializes every chat request/chunk (~0.5-2 ms). Translated paths add ms of JS mapping vs tens of us of span codecs. p99 is driven by event-loop queueing and GC in ghc-proxy. |
| M2 | Overhead, SSE | (a) TTFB overhead; (b) completion overhead; (c) per-event forwarding latency p99 = client receive stamp - mock send stamp embedded in the event (same-host monotonic clock), proxied minus direct | >= 100x | (a)(b) as M1; (c) 20-100x | Per-event cost is one frame patch/copy or one decode/encode; floor is the loopback hop + flush. |
| M3 | Throughput at saturation | max sustained req/s with error rate < 0.1%, concurrency sweep 1..512 (queue limit raised to 512 for both); proxy pinned to the same 2 cores; also req/s per proxy CPU-second | report | 5-20x raw; 10-40x per CPU-second | Bounded by loopback syscalls for two hops and mock/client CPU on the same host; ghc-proxy is single event loop. |
| M4 | GC work per request | ghcp: allocated bytes/request, GC count and pause per 100k requests, from two snapshots of `GET /_ghcp/runtime-stats` (opt-in `--runtime-stats`, loopback-only; BCL `GC.GetTotalAllocatedBytes(true)`, `GC.CollectionCount(0..2)`, `GC.GetTotalPauseDuration()`; no EventSource) taken at the start and end of the measured window. ghc-proxy (Node): n/a with the observed reason (`--trace-gc` writes to a pipe-buffered stdout; no file redirect in this slice, so no fabricated zero count) until a stable capture exists. Bun: n/a unless a stable source exists. Micro: BenchmarkDotNet `[MemoryDiagnoser]` bytes/op on hot-path components | >= 100x on GC pause per 100k req | >= 100x patched paths; 30-100x translated | ghcp targets <= 4 KB/request on patched paths. Bytes/request is ghcp-only (not comparable across runtimes). |
| M5 | Steady-state RSS | RSS after 60 s at c=32 on S1; idle RSS after startup | report | 3-8x | Floor: AOT image + Kestrel + thread stacks + GC regions ~15-25 MB vs Node/Bun ~60-150 MB. 100x would need < 1.5 MB: impossible for any managed HTTP server. |
| M6 | Cold start to first served request | spawn -> first `200` of S1 (client polls connect every 1 ms); includes credential load, token exchange through the TLS front, model catalog and editor-version lookup against the mock; 20 runs | >= 100x vs Node | 15-40x vs Node, 5-15x vs Bun | AOT start ~10-30 ms incl. mock round trips; Node module graph ~300-800 ms; Bun ~80-200 ms. |
| M7 | Binary / install size | ghcp: published single file per RID (incl. embedded UI). ghc-proxy: (a) package = `dist/` + production `node_modules`; (b) (a) + `node` or `bun` executable | report | (a) ghcp larger (~0.2-0.5x); (b) 4-8x smaller | AOT includes runtime + Kestrel (~12-20 MB) + tokenizer data; npm excludes its runtime. Both reported. |

## Statistics (binding)

- **Repetitions.** For each scenario rotate `direct, ghcp, node, bun` 5 times (interleaved);
  warmup 10 s, measured window 30 s per repetition.
- **Confidence intervals.** Quantile overheads come with 95% bootstrap CIs (10,000 resamples over
  per-request samples pooled across repetitions, stratified by repetition). A target counts as
  met only if the **lower** CI bound of the ratio meets it.
- **Resolution floor.** `floor = 3 x` the direct baseline's inter-repetition spread (max - min of
  the quantile across repetitions). If ghcp's overhead CI upper bound is below the floor, the ratio
  is reported as `>= baseline_overhead / floor (floor-limited)` rather than a point value.
- **Zero events.** If ghcp records 0 GCs in N requests, report "0 GCs in N requests" and
  `>= ghc-proxy_count_per_100k / (100k / N)` (floor-limited), never a division by zero.
- **Insufficient samples.** A comparison with fewer than 20 measured requests on either side is
  `n/a (insufficient samples: ...)` in results and the report; a per-event interval with a negative
  lower CI bound is `n/a (unstable interval)`.
- **Regression threshold** (used by goals as "no regression"): p50 overhead regression is
  `< max(5 us, 10%)`, or the 95% bootstrap CIs of before and after overlap. `bench compare
  <before.json> <after.json>` applies the rule and exits non-zero on regression.

### Compare and report inputs (0002)

`bench compare <before.json> <after.json>` reads one measured window per file:

```json
{"schema_version":1,"kind":"compare-input","scenario":"S1","metric":"M1",
 "targets":{"direct":{"repetitions":[[/* per-request us */]]},
            "ghcp":{"repetitions":[[/* per-request us */]]}},
 "gc":{"count":0,"requests":20000},
 "baseline_overhead_us":{"p50":11.0}}
```

- Bootstrap: 10,000 resamples, 95% interval, fixed seed `20260102`. One resample draws
  `n_r` samples with replacement per repetition from the direct and the proxied arrays, pools the
  drawn direct samples across repetitions and the drawn proxied samples across repetitions, and
  takes `Q(pooled_proxied) - Q(pooled_direct)`. Repetitions are never mixed inside a draw
  (stratified). The point estimate is the same formula on the raw samples.
- `bench macro --repetitions N` is the producer: it runs the measured window N times per target, keeps
  the `LoadClient` `samples_us` arrays in memory, and writes each target's summary (schema v3 below):
  the p50/p99 interval of every channel, its sample counts and a digest. A macro row is a valid
  `bench compare` input unchanged, because the summary carries `comparisons.ghcp.p50`/`p99` (the
  overhead interval) and `floor_us`. The summary fields (`latency_us`, `measured_requests`) come from
  the first window; every window must still meet the measured-request and zero-error thresholds. Each
  window arrives through the load client's `--result-file` path, because raw samples for a
  200,000-request window exceed the harness's 1 MiB capture limit; stdout carries only the diagnostics
  line.
- The p50 verdict decides the exit code and follows the regression threshold above; p99 is reported
  with the same rule. The floor is `3 x` the direct p50's inter-repetition spread of the after file,
  or that file's recorded `floor_us` when it is a schema v3 summary row; when the after overhead's
  interval upper bound is below it, the ratio is printed in the floor-limited form. A zero GC count
  prints `0 GCs in N requests; ratio >= X (floor-limited)` and never divides by zero.
- The pools are sorted once per file; each resample reads order statistics through per-value draw
  counts instead of copying and sorting the samples again, which is what makes a 5 x 30 s window
  (5 x 20,000 samples per target) compare in seconds rather than tens of minutes.
- Synthetic inputs live in `bench/fixtures/compare/`; self-test runs the regression, stable and
  zero-GC pairs plus an overlap pair (delta above the threshold, CIs still overlapping, so the
  verdict stays `no regression`) and compares the whole rendering against a committed golden per
  pair for the fixed seed.
- The same 10,000-resample bootstrap produces the ratio CI for each runtime in a macro result:
  `(Q(node) - Q(direct)) / (Q(ghcp) - Q(direct))` (and likewise Bun), stratified by repetition and
  seeded `20260102`; the lower CI bound decides the >=100x target and floor-limited labels use the
  direct p50 spread as above. `bench macro` writes schema_version 3 `kind: "macro"` summary rows with
  a deterministic `fingerprint` (source commit/dirty, scenario request SHA-256, pinned settings,
  runtimes), `source`, `isolation`, `settings`, `mock`, first-window summary fields, `cpu`, `rss`,
  optional `gc`, `comparisons` (overhead `p50`/`p99`, `ttfb_p50`/`p99`, `event_p50`/`p99`,
  `ratio_p50`/`p99` and the TTFB `ttfb_ratio_p50`), `floor_us`, top-level `overhead_us` and
  `baseline_overhead_us`, and `gc {count, requests}` when M4 ran. Each target carries
  `intervals.latency_p50`/`latency_p99`, `intervals.ttfb_p50`/`ttfb_p99`,
  `intervals.event_p50`/`event_p99` (10,000 stratified resamples, seed `20260102`, the same scheme as
  the report) and a `samples` block with per-channel counts, the repetition count and one SHA-256
  digest over the raw samples; the raw arrays are not written, so a row stays well under 1 MB. A
  committed row's digest is reproducible from its raw capture, which stays a CI artifact. Schema v2
  rows (previous releases and fixtures) remain readable by `bench report` and
  `bench compare`, which bootstrap their committed raw samples exactly as before. Cold-start and size
  results keep schema_version 2 with `kind: "cold-start"` / `"size"`; no result carries a timestamp,
  temp path or host-absolute path.
- `bench report [--commit <sha>] [--input <file>]... [--rerun-commit <sha> | --rerun <file>]...`
  renders `docs/perf/report.md` from one clean release-candidate result set: rows with
  `source.commit` matching `--commit` (or `HEAD` when the flag is omitted)
  and `source.dirty=false`, one row per required cell, and legacy `run_kind` rows excluded. The
  required cells are the M1/M2 primary pass (S1-S7 at c=1 and c=32), the M2(c) inter-event cells
  (S2,S4,S5,S6,S7 at c=1 with `--inter-event 5`), the M3 sweep (S1 at c=1,2,4,8,16,32,64,128,256,512
  with `--queue-concurrency 512`), the M5 steady window (S1 c=32 with `--steady-seconds 60`), the M6
  cold start and the M7 size row. A row's cell is (scenario, concurrency, kind, variant), where the
  variant is `steady`, `m2c`, `sweep` or `primary` from its settings, and a duplicate of one cell is
  resolved by most measured requests, then a stamped row, then file name. It fails closed on mixed
  commits, a dirty row, a missing required cell, an M2(c)/M3 row whose `settings.targets` lacks
  `node` or `bun`, or a P0/P1 parity row without an accepted goal. The reproduction command of every
  row is rebuilt from that row's own settings (targets, queue concurrency, inter-event, steady
  seconds, runtime-stats, trace-gc, label, cold-start phases). With
  invariant formatting, no timestamps and no host paths, two renders are byte-identical. It renders
  the selected set and machine fingerprint (RID, host, OS, cores, .NET, Node, Bun, JSON fingerprints),
  the exact reproduction command per row, the owner targets (D22/D23/D24), headline M1/M2 ratios with
  intervals (a floor-limited cell prints `>= Xx (floor-limited)` and its resolution floor, never a
  point estimate), ghcp's own measured overhead deltas beside its n/a baseline ratio, the recorded
  host condition (affinity, PATH isolation, the sweep's direct baseline; the harness has no load
  probe, so no quiet host is asserted), Measured vs predicted M1-M7, per-target macro cells with a
  bootstrap CI or an explicit n/a
  reason, the M3 sweep table (sustained req/s, error rate, req/s per proxy CPU-second, max sustained
  cell under the 0.1 % error rate), the M5 steady table (`rss.steady_bytes` with the ghcp/runtime
  ratio, never the final snapshot), the overhead comparison intervals with their resolution floor,
  cold start with CIs, deterministic size rows (n/a interval), the generated P0/P1 parity-completeness
  table, the operator re-run comparison (inside/outside each main interval) and the measured host
  coverage, which says macOS is not covered while the tier-1 `osx-arm64` leg stays paused. The
  report reads every per-target and TTFB interval the schema v3 writer emits; only a schema v2 row is
  bootstrapped from its committed raw samples at 400 resamples with the same seed and stratification,
  and no interval is invented for a row that carries neither. A single aggregate window,
  process-CPU sample, RSS or GC snapshot says n/a with that reason. Numbers are never hand-edited.

`bench micro` drives `bench/Ghcp.Benchmarks` through BenchmarkDotNet. That project targets
**net10.0** and compiles the product sources each row drives directly. The shared source set
includes the Chat patch plan and protocol, Messages codecs, canonical IR, JSON rewriter and SSE
reader. It excludes the host terminal `ProxyErrorMapping.cs` and the Chat stream driver that
calls it; the translation micro-benchmarks use the frame decoder directly. A `ProjectReference` to `src/Ghcp` is not available: BenchmarkDotNet 0.15.8 (the latest
release) has no .NET 11 runtime moniker (`RuntimeMoniker` stops at `Net10_0`), so a benchmark host on
.NET 11 dies in its SDK validator with `GetRuntimeVersion not implemented for NotRecognized`; a
net10.0 project cannot reference the net11.0 product (`NU1201`); and multi-targeting the product at
net10.0 would put that constraint on host code (ASP.NET 11 hosting, the Windows WinRT broker) and
refetch its NuGet graph for a target nothing ships.
The pinned .NET 10 SDK supplies the same runtime and ref pack in CI. The compiled set is therefore the
contract: every file it picks up must be net10-safe and host-free — nothing it compiles may reach
`Platform`, `GhcpConfiguration` or `UpstreamDispatch`. Host probing that feeds a measured slice stays
in the command slice that runs it (`EditorVersionResolver` in `StartCommand`), so a change to the
probe cannot break the benchmark. `bench micro --aot` passes `--runtimes nativeaot10.0` to
BenchmarkDotNet (the `NativeAot10` toolchain) alongside the default JIT run.
The goal 0025 stage rows split request-side work so that a tuning change is judged on the stage it
touches. `S3RequestParse` is the Messages syntax parse alone and `S3SchemaValidate` is
`ValidateSchema` (walk and facts) on a tree parsed once in setup; setup fails when the fixture does
not parse or validate, or when validation changes the tree. `S7RequestValidate` is the whole
Responses validation entry (parse, walk, scan), `S7RequestScan` the facts scan alone,
`S7RequestPlan` the patch plan and `S7RequestRewrite` the plan's ops over the S7 body.
`RequestLeaseRead200KB` is `RequestBufferLease.ReadAsync` of the 200 KB S3 body.
`JsonStreamRewriterBenchmarks` (Goal 0005b) measures the two passthrough-patched Chat work units with
`[MemoryDiagnoser]`: the S1 request through the whole `CopilotChatPatchPlan` op list (charging a
fresh pooled buffer per request, as the runner does) and one S2 chunk through
`CopilotChatStreamProjection`, whose projection check compares decoded JSON string content with
`Utf8JsonReader.ValueTextEquals` over a sample containing escaped characters. `bench micro` enforces <= 4,096 B allocated per S1 request and
<= 256 B per S2 chunk from BenchmarkDotNet's own `BytesAllocatedPerOperation`, printed as
`micro.s1-request-allocation` / `micro.s2-chunk-allocation`; a negative allocation reading, a
missing row, or a benchmark that throws instead of running the rewriter fails the command. Each run
keeps its BenchmarkDotNet JSON export in its own owner-only `artifacts/bench-micro/<run-id>/`
directory and prints the path, so the raw export survives the process. A `--job dry` run reports the
numbers without enforcing the allocation thresholds, because the single cold invocation pays
first-call costs, but a selected benchmark failure, a missing threshold row or a non-zero
BenchmarkDotNet exit still fails the command. A `--filter` that matches no benchmark at all (an
empty report) fails with `micro.filter-empty`; a filter that selects only benchmarks without
thresholds passes with `SKIP <case> (filtered out)` for both threshold rows unless a selected
benchmark fails, and a partial filter prints `SKIP <case> (filtered out)` for the omitted threshold
row while judging the selected one.

Goal 0007a adds `AnthropicDecode` on the S3 request, `ChatEncode` on the S5 request, and
`ChatSseDecode` and `AnthropicStreamEncode` on the S5 Chat stream. Setup loads and frames the
fixtures outside measurement. Record time and allocations for each codec; there is no pass/fail
performance threshold for these four cases.

## Scenarios (`bench/scenarios/scenarios.json`)

| Id | Client -> wire (ghcp path) | Payload | Mode |
|---|---|---|---|
| S1 | chat -> chat (passthrough-patched: chat shaping + response projection) | 1 KB request, 0.5 KB response | non-stream |
| S2 | chat -> chat (passthrough-patched) | 1 KB request, 200 chunks x 20 B | stream |
| S3 | messages -> messages (passthrough-patched: native sanitizers) | 200 KB (30 tools, 40 turns, cache_control, thinking) | non-stream |
| S4 | messages -> messages | as S3 | stream, 200 events |
| S5 | messages -> chat (translated) | as S3 | stream |
| S6 | messages -> responses (translated, landed in 0009) | as S3, with reasoning carriers | stream |
| S7 | responses -> responses (passthrough-patched: store, item stripping, id stabilization) | 20 KB | stream |

S3 and S4 fixtures land with Goal 0006: each directory has `request.json` (200 KB Claude
Code-shaped), `response.json` (S3) / `response.sse` (S4, 200 events), and
`upstream.messages.{json,oracle.json,meta.json}` under the section 7 integrity rule. Both rows in
`scenarios.json` carry `stage: "pre-parity"` until 0022; Messages on a native model is
passthrough-patched (the `CopilotMessagesWire` plan plus frame re-framing).

Goal 0007a adds S5 as `stage: "pre-parity"`. Its `request.json` uses the S3 payload with a chat-only
model, `response.sse` contains 200 Chat chunks with tool-argument fragments and a usage trailer,
and `upstream.chat.{json,oracle.json,meta.json}` and `client.messages.sse` pin the translated
request and response. `smoke` compares the captured upstream JSON and the ordered Anthropic
SSE events. Since Goal 0009 a model that advertises `/responses` and not `/v1/messages` is
dispatched through the translated Responses cell (no pending 400 exists any more); the S6 row
below covers that cell.

S7 fixtures land with Goal 0008 under `bench/scenarios/s7/`: `request.json` (20 KB Codex-shaped:
annotated function tools, a custom `apply_patch`, `item_reference` + orphan output, a subagent
marker, `store:true`), `response.sse` with drifting `response.id`/`item_id`, the ghc-proxy
`response.client.sse` expected stream, and `upstream.responses.{json,oracle.json,meta.json}`
under the section 7 integrity rule; the S7 row carries `stage: "pre-parity"` until 0022 and is
asserted passthrough-patched (upstream shaping, ids stabilized, mock-captured body equals
`upstream.responses.json`).

Goal 0009 adds S6 under `bench/scenarios/s6/`: `request.json` is the S3 payload with reasoning
carriers, `response.sse` carries the Copilot Responses events, `client.messages.sse` is the
ghc-proxy expected Anthropic stream, and `upstream.responses.{json,oracle.json,meta.json}` pin the
translated body. `smoke` asserts each of the two S6 cases twice — the client surface (status,
`text/event-stream`, the ordered events) and that the captured `/responses` body matches
`upstream.responses.json` structurally (canonical JSON, ignoring only `model`) — so a shaping drift
on the translated cell fails the smoke run, not only the codec fixtures.

Mock settings: `ttfb=0ms, interEvent=0ms` for overhead; `interEvent=5ms` for M2(c). The mock stamps
a monotonic send timestamp into a designated text field of each event for M2(c); the field is
excluded from the equivalence comparison.

## Phase B implementation decisions (binding)

**Request activity store (Goal 0023 phase B, owner-directed).** The store keeps one mutable slot per
request. Every request-scoped mutation takes that slot's lock only, so concurrent requests never
serialize on a store-wide monitor; totals are interlocked counters; effect totals are a concurrent
map whose dynamic-id cap is decided under one short admission lock (the admission path reserves the
id, so two requests cannot both pass the cap); the 256-entry newest-first ring has its own lock and
is touched only at completion, abort and snapshot. `Start` still refuses a duplicate id and the
public string-keyed API is unchanged, so the recorder, middleware, dashboard and tests keep their
read-after-write semantics.

A `System.Threading.Channels` consumer was rejected rather than tried: a bounded channel write
contends on the same shared head/tail state the phase-A lock contended on, the consumer adds a hop
to every read-after-write (dashboard `Snapshot`/`Summary`), and the store has no single mutator to
give the consumer (each request owns its own slot). Sharded dictionaries are coarser than per-slot
state for the same reason: every mutation of one request would still take a shard lock. The
measured evidence is the `RequestActivityStoreBenchmarks` row (single and 32-request cycles,
`[MemoryDiagnoser]`) plus the S1 c=32 profile cell; neither a channel nor a shard design has a
measured reason to exist until a slot design stops winning.

The fresh c=32 profile backs the store change: S1 ran 2,457 requests/s at 32 connections with
445 us CPU per request, below the c=1 cell's 658 us CPU per request, so concurrent requests no longer
pay a shared-monitor convoy (Node: 989 us CPU per request in the same cell).

Re-measured in the goal-closing PR on 2026-12-31 on a probe-quiet host (two windows, published binaries
from `4747fdcf`): 3,906.9 and 3,774.4 requests/s at 32 connections, i.e. +81.3 % and +75.1 % over the
phase-A c=32 cell's 2,155 requests/s (PR #69, 468 us CPU per request) and +59.0 % and +53.6 % over the
post-store-change cell above (2,457), with 479.1 and 471.9 us CPU per request, +2.4 % and +0.8 % above
phase A's 468 us (+7.7 % and +6.1 % above the post-store 445 us) and still below this host's c=1 cells
(521.7 / 554.3 us on the 2026-12-30 quiet windows), so the convoy has not returned; same-run Node
measured 756.9 us CPU per request at 1,552.3 requests/s.

**Cold-start editor-version overlap (M6, owner-directed).** Temporary env-gated timing marks on the
published win-x64 binary under the bench isolation measured, per run: options+trust 25-35 ms; the
editor-version probe 200-320 ms (the remote PKGBUILD GET; the local `code --version` probe finished
in 8 ms with no value on this host); host construction plus DI `Build` 30-40 ms; token exchange
48-58 ms; model catalog 6-20 ms; Kestrel bind 17-21 ms. The probe dominates the pre-listen block and
is serial with the token exchange because `CopilotHeaders.ApplyGitHubApi` sends
`editor-version: vscode/<version>` on the token request, and ghc-proxy parity resolves it before the
first GitHub API call.

The first change (PR #73) starts the probe right after the bootstrap provider exists and awaits it
after `builder.Build()`, so host construction overlaps the probe. A/B on the same host, 7 runs per
command in two interleaved rounds (`bench cold-start --target ghcp --phases`, `--no-publish`):
round 1 542 -> 403 ms p50, round 2 (reversed order) 389 -> 326 ms; spawn -> accept moved with the
total and accept -> first 200 stayed 14-16 ms. That still serialized the token exchange behind the
probe because `CopilotHeaders.ApplyGitHubApi` sends `editor-version: vscode/<version>` on the token
request.

**Editor-version overlap beyond host construction, measured and reverted (M6).** A candidate removed
the probe from startup's critical path as well: an `EditorVersionSource` delegate read when each
upstream header was built, with `CreateAsync` publishing the probe result the moment it resolved and
awaiting it only after account startup, before the bind. Cold start would then be
`max(credential + build + account startup, probe)`, and requests issued before the probe resolved
(the Copilot token exchange, early GitHub API calls) would carry
`CopilotHeaders.FallbackEditorVersion`. It was reverted rather than shipped:

- It contradicts the frozen Goal 0004b contract that the token exchange, usage and chat calls carry
  the probed editor version, and its must-fail case ("value captured before resolution") — the
  reviewer's P1 on PR #76. Making the mock-probe smoke case pass would only make that check racy.
- It needed a new `drop-header` known-delta entry for `editor-version`, which removes the header
  from the parity comparison instead of normalizing its value.
- The gain is not demonstrable on this host: the cold-start windows measured around it varied with
  unrelated CPU load (204.74 ms p50 against Node 359.71 on a ~90 % loaded window, 271.60 vs 491.58 in
  another), the pre-change binary measured 207.05 ms p50 (12 runs, spawn -> accept 196.83) on a
  quieter window, and the reverted build measures 207.93 ms p50 (20 runs, spawn -> accept 199.01) in
  the next window: the 3.2 ms difference is inside the run-to-run spread and no same-window A/B
  separates the change.

Target 3 (<= 200 ms) therefore remains unmet and **probe-bound**: the remote PKGBUILD GET is awaited
before the listener binds because the first Copilot request must carry the resolved version. The
measured pre-change figures are 326-403 ms p50 on the loaded phase-B window and 207.05 ms p50 on the
quieter baseline window, against Node 847/344 ms and Bun 506/296 ms in those windows.

**Owner decision (2026-12-30, item 78): target 2 and target 3 are accepted as unreachable at these
floors and are no longer tuned.** Only target 1 stayed open, and the S1 and cold-start numbers above
stay recorded as measured; target 1 was accepted as missed on 2026-12-31 (owner decision, item 78,
design.md D24) and goal 0023 closed `Done` at that recorded gap.

**Translated Responses request encode (S6, owner-directed).** `CopilotResponsesRequestEncoder` builds
its body into a pooled `JsonRewriteBuffer` and copies the final bytes once, instead of an
`ArrayBufferWriter` that allocated every doubling (about 2x the body per request). A function tool's
`parameters` schema is copied verbatim when `JsonRewriteResponsesProducers.ContainsSchemaAnnotation`
finds no schema annotation property name; parsing it into a `JsonRewriteNode` tree and normalizing it
is only needed when something can be removed. Both are measured by the `S6RequestEncodeOnly` /
`S6RequestTranslate` BenchmarkDotNet rows.

**Translated Responses instructions join (S6, shipped in phase B part 3).** `JoinInstructions`
decoded every system block to a UTF-16 `string`, appended it to a `StringBuilder` and re-escaped the
whole prompt with the JavaScript escaper. For the 204 KB S3/S6 request (two system blocks, 128,931
characters) a differential encode (`encode` minus the same request with no instructions) attributed
918,800 B and about 400 us to it — the largest single allocation in the S6 request, and the reason
the encoder allocated ~1 MB per request. `ConversationText.TryGetJsEscapedContent` now exposes a
borrowed token's content bytes when those bytes are already the ECMAScript spelling of the decoded
text: raw bytes for every character that needs no escape, plus exactly the escapes
`JsJsonString.WriteQuoted` spells — `\"`, `\\`, `\b`, `\t`, `\n`, `\f`, `\r`, lowercase `\u00xx` for
the other C0 controls and lowercase `\udXXX` only for a lone surrogate. Because a raw JSON string
token cannot carry a quote, a backslash, a control character or an encoded surrogate, that check is
one scan over the token and needs no transcoding. Alternate spellings (`\/`, `\u0061`, uppercase hex,
an escaped surrogate pair), invalid UTF-8 and synthesized (owned) text are rejected and keep the
previous transcode path. `TryWriteRawInstructions` joins the accepted parts into one pooled buffer in
one pass (capacity from `ConversationText.TokenLength`, one quote pair, one separator only once the
joined text is non-empty — the join rule the builder had) and writes it as one raw value; a prompt
whose borrowed blocks are all empty still writes `null`.

The first landing of this change only accepted escape-free tokens, which is exactly the shape of the
bench fixture (`PADxxxx…`) and not the shape of a real Claude Code prompt (its token carries `\n`
every few dozen characters). Review measured the same S3 request with a multi-line system block at
989,704 B per encode, i.e. the pre-change cost: the win did not reach production traffic. The rule
above (canonical escape spellings, not only no escapes) closes that; `S6RequestEncodeOnlyMultiline`
is the permanent row for it.

Measured with `bench micro --filter "*S6*" --job short` on the first landing, before -> after (same
host, same session, HEAD `62bed023` + the new rows, then the change; `[MemoryDiagnoser]`, Gen2 per
1000 operations):

| Row | Mean | Allocated | Gen2 |
|---|---|---|---|
| `S6RequestEncodeOnly` | 482.7 -> 155.4 us | 1,000,511 -> 208,841 B | 249.0 -> 55.7 |
| `S6RequestTranslate` | 575.1 -> 281.8 us | 1,042,369 -> 250,641 B | 249.0 -> 54.7 |
| `S6RequestRewrite` | 127.1 -> 103.9 us | 240 -> 240 B | 0 -> 0 |
| `S6RequestPipeline` | 741.9 -> 350.0 us | 1,045,537 -> 253,632 B | 248.0 -> 57.6 |

`S6RequestRewrite` runs unchanged code in both windows yet moved -18 % (127.1 -> 103.9 us). That is
larger than the ~+-10 % spread seen between iterations inside one window, so the two windows drifted
by roughly that much on the short rows: their time columns are comparable only to about +-20 %,
while the encoder delta (482.7 -> 155.4 us) and every allocation column are far outside it. The
allocation columns are near-identical where the code is unchanged, not identical (208,841 vs 208,839
B, 250,641 vs 250,610 B, 253,632 vs 253,631 B). The three new
rows split the translated request the way the runner charges it: `S6RequestPlan` (1.0 us / 2,768 B),
`S6RequestRewrite` (the plan's ops over the encoded body) and `S6RequestPipeline` (decode + encode +
plan + rewrite, everything outside Kestrel and the upstream send). The end-to-end S6 c=1 cell moved
with the allocation, not just with the encoder time: allocated bytes per request 1,462,607 ->
673,090, gen2 collections 77 -> 59 per 1k requests, GC pause 118,308 -> 9,691 ms per 100k requests,
process CPU per request 6,978.7 -> 3,908.9 us, and the ghcp/Node p50 overhead ratio 0.85x [0.84,
0.86] -> 1.02x [1.00, 1.04]. The scenario's own system prompt is escape-free, so that end-to-end cell
proves the path for the fixture prompt; `S6RequestEncodeOnlyMultiline` (below) proves the same
allocation path now covers a real multi-line prompt, whose token carries `\n` escapes.
`ResponsesInstructionsTests` pins the spellings (escape-free and JS-canonical blocks emit their own
bytes; `\/`, `\u0061`, uppercase hex and an escaped surrogate pair are rewritten in JS spelling; a
multi-line prompt encodes within 300,000 B) and the emptied-prompt `null`; `bench equivalence
--scenario all` stays `PASS` for S1-S7, so the wire bytes match ghc-proxy.
A final-tree re-run of the same rows (after the encoder's instruction code moved to its own partial
file, identical code) measures `S6RequestEncodeOnly` 166.6 us / 208,839 B, `S6RequestTranslate`
256.9 us / 250,610 B, `S6RequestRewrite` 105.5 us / 240 B and `S6RequestPipeline` 390.7 us /
253,631 B; the short-row spread is about +-20 % on time and the allocation columns are
near-identical, and the S6 c=1 cell re-measures 3,798.4 us process CPU, 673,098 B per request, gen2
59 per 1k and a ghcp/Node p50 ratio of 1.01x [1.00, 1.03].

Review-fix re-measure with `bench micro --filter "*S6*" --job short` in two runs on this host (a
detached worktree at the first landing `88921856` carrying the same benchmark file, then the widened
tree; `[MemoryDiagnoser]`, Gen2 per 1000 operations):

| Row | Mean | Allocated | Gen2 |
|---|---|---|---|
| `S6RequestEncodeOnly` (escape-free fixture) | 260.3 -> 182.6 us | 208,859 -> 208,821 B | 57.1 -> 55.7 |
| `S6RequestEncodeOnlyMultiline` (same prompt, `\n` for every 80th pair) | 872.7 -> 201.2 us | 990,778 -> 208,834 B | 248.0 -> 55.7 |
| `S6RequestTranslate` | 282.5 -> 273.7 us | 250,602 -> 250,626 B | 56.6 -> 55.7 |
| `S6RequestRewrite` (unchanged code) | 107.4 -> 133.4 us | 240 -> 240 B | - |
| `S6RequestPipeline` | 355.2 -> 338.4 us | 253,595 -> 253,579 B | 59.6 -> 58.6 |

The two runs again differ by ~1.4x on the escape-free row (260.3 vs 182.6 us for near-identical
code), so only allocation and the within-run ratios are comparable. Within the before run the
multi-line prompt cost 3.35x the escape-free one (872.7 vs 260.3 us); in the after run 1.10x (201.2
vs 182.6 us), the remaining 19 us being the escape scan (`IndexOf` jumps plus `Utf8.IsValid` over
129 KB). A multi-line prompt now allocates the same 208.8 KB as an escape-free one, so the phase-A
"translated Responses" allocation amplification is closed for real prompts too; gen2 per 1k
operations on that row falls 248.0 -> 55.7.

**Remaining S3 gap, measured and not closed in part 3.** The same window measures S3 c=1 at 3,889.0
us process CPU per request and 4,106.0 us p50 against Node's 3,444.4 and 3,239.3, i.e. ratio 0.73x
[0.72, 0.73] and still short of target 1. A scratch JIT ablation of `S3RequestThroughFullPlan` (not
committed; the row itself is 1,256.7 us / 196.3 KB) splits the one rewrite pass by op family:
`RemoveArrayElementsWhere` x4 ~990 us / ~129 KB, `ProjectObject` x4 ~930 us, `RewriteString` x4
~610 us, `ReplaceSubtree` x1 ~460 us, `RemoveAtPath` x1 ~100 us, `ClampNumber` x1 ~85 us and ~76 us
for the copy with no ops at all, against ~2,980 us for the whole list. Both large families reserialize
each array element (`Materialize` copies a changed element into a fresh array for the predicate, and
the projection rebuilds every object), so closing S3 needs an element-preserving predicate/projection
pass rather than another named fast path; that work is not in this PR. The validation walk
(`S3RequestValidate` 361.0 us / 384.6 KB after phase B part 2) and the tree-reuse trade below are
unchanged.

**S3 element-preserving rewrite (phase B part 4, shipped).** The streaming rewriter walked every
container an op's path passed through and re-emitted it frame by frame, so an unchanged 200 KB Messages
request paid a full tokenize-and-write pass over the whole document: 1,256-1,358 us and 196.3 KB on
`S3RequestThroughFullPlan`, for a plan whose only changes are three `cache_control` projections, one
marker text and two placeholder-thinking blocks. `JsonRewriteStream.SubtreeCannotChange` now proves, on
a container's own raw span, that no remaining op can change a byte inside it, and the value is copied
from the source instead. Every op family states a necessity condition for its own change, so a missing
token is a proof and a present one falls back to the walk:

| Op family | Necessary condition inside the container |
|---|---|
| `RewriteString` (marker strip) | the literal `__SUBAGENT_MARKER__`, or a `\u` escape |
| `ProjectObject`, `RemoveAtPath`, `RenameKey`, `ClampNumber` | the final segment's property name |
| `RemoveArrayElementsWhere` (marker emptied) | that property name, and `""`, `null`, an empty array or a marker |
| `RemoveArrayElementsWhere` (placeholder thinking) | that property name, and `"thinking"` |
| `ReplaceSubtree` (search-result flatten) | the `"search_result"` type value |
| `SetAtPath` | none: a set can insert the property, so the walk stays |

No other JSON escape spells an ASCII letter, digit or underscore, so "literal token or `\u`" is exact:
a `\uXXXX` spelling of the token is the only one a literal scan cannot see. `Materialize` (the copy an
array-removal predicate makes so that it sees earlier ops) uses the same probe, so an element that
cannot change is never copied, and the emptied-element fast path decides on the same test instead of
decoding every element. Containers under 256 bytes are walked rather than probed, because scanning six
candidate tokens costs about what their frame walk does. Skipping a frame copies its original bytes, so
an op-matched container that does not change keeps the source's whitespace instead of being re-spaced;
every shipped fixture is compact, `bench equivalence` still passes for S1-S7, and the bytes of a changed
document are otherwise unchanged.

Measured with `bench micro --filter "*S3*" --job short`, base `1d7a94dd` and the branch in the same
session on this host (~100 % total CPU from other lanes, so only allocation and within-row ratios are
comparable; the base row ran before and after the branch run):

| Row | Mean | Allocated |
|---|---|---|
| `S3RequestThroughFullPlan` | 1,358.3 -> 411.8 us | 196.30 -> 58.65 KB |
| `S3RequestThroughFullPlan` (second base window) | 1,188.8 us | 196.30 KB |
| `S3RequestValidate` (unchanged code) | 400.3 -> 318.5 us | 384.56 -> 380.81 KB |
| `S3RewriteDocumentTotal` (unchanged code) | 444.6 -> 355.0 us | 1,152.47 -> 1,152.47 KB |

The two unchanged rows bound the window drift at 21-25 % on time and one pool bucket (3.75 KB) on
allocation; discounting that floor the rewrite's own row is about 2.6x faster (3.3x against the
re-run base window) and drops exactly 137.65 KB of allocation (70.1 %), which the drift does not
touch. End-to-end S3 c=1 keeps the same allocation movement: 619,993 -> 479,122 B per request. The
validation walk and the tree path are untouched by this change, so they keep their rows for the next
pass.

End-to-end S3 c=1 in six windows on this host (`bench profile --scenario S3 --target
direct,ghcp,node,bun --concurrency 1 --duration 10 --warmup-seconds 5 --repetitions 2`, label recorded;
no quiet window was available, so each window carries its own same-run Node):

| Window (direct p50) | ghcp p50 | Node p50 | Node/ghcp overhead p50 (> 1 = ghcp faster) | ghcp CPU/req | Node CPU/req | ghcp alloc/req |
|---|---|---|---|---|---|---|
| part 3, quiet (240.2 us) | 4,106.0 us | 3,239.3 us | 0.78x (raw p50 ratio 0.73x [0.72, 0.73], the interval quoted for the raw ratio) | 3,889.0 us | 3,444.4 us | 619,993 B |
| part 4 window 1 (1,882.2 us) | 6,709.0 us | 6,662.9 us | 0.99x [0.93, 1.05] | 4,693.3 us | 5,518.1 us | 479,122 B |
| part 4 window 2 (3,279.8 us) | 5,543.1 us | 7,939.4 us | 2.06x [1.90, 2.19] | 4,384.7 us | 5,572.2 us | 479,042 B |
| part 4 window 3 (1,081.1 us) | 3,724.7 us | 3,714.1 us | 1.00x [0.98, 1.02] | 3,332.1 us | 3,897.8 us | 479,060 B |
| part 4 window 4 (1,382.0 us) | 4,804.0 us | 5,408.1 us | 1.18x [1.13, 1.22] | 3,683.9 us | 4,502.1 us | 479,047 B |
| part 4 window 5 (1,354.6 us) | 4,467.6 us | 4,892.2 us | 1.14x [1.10, 1.17] | 3,700.7 us | 4,387.1 us | 479,041 B |

Target 1 for S3 is **at parity, not proven**: ghcp's process CPU per request is now below Node's in
every window (it was 13 % above in the quiet part-3 window), and the literal "ghcp p50 at most Node's"
holds in three of the five part-4 windows (1.14x, 1.18x and 2.06x, each with a CI lower bound above 1.0 —
and Bun is 1.10x behind ghcp in the last one), while the other two sit on parity (0.99x and 1.00x, ghcp
10-46 us slower). Contention moves the ratio in both directions, so a quiet window on this host is
needed to close it. That quiet window was measured on 2026-12-30 and does close the question, against
the target: see "Quiet-window target 1 verdict" below.

**Quiet-window target 1 verdict (2026-12-30).** The host was confirmed quiet by a bounded probe, not
by inspection: 10 s windows sampled per-process CPU-time deltas with no sleeps between rounds, and the
bench started only from a window at 1.7-2.8 % total system CPU on 16 logical cores with no process
outside the probe above 2.5 % of a core. The probe gates the start of a run, not the run itself, and
the second full window measured higher than the first on the same scenarios (S5 `direct` p50
1,664.3 -> 2,619.4 us; S7 below). Five windows were taken on `bb4678ae` with the published binary
set (0 IL warnings): three S3-only (direct p50 893.8 / 924.2 / 953.9 us) and two full
`--scenario all` (direct S1 p50 209.5 / 219.3 us, the quiet part-3 band). The ratio is Node's added
overhead over `direct` divided by ghcp's (> 1 = ghcp faster):

| Scenario | window 1: ghcp / Node p50 | ratio | window 2: ghcp / Node p50 | ratio |
|---|---|---|---|---|
| S1 | 671.0 / 798.5 us | 1.28x | 746.1 / 864.3 us | 1.22x |
| S2 | 2,153.7 / 3,715.7 us | 2.21x | 2,170.3 / 3,711.8 us | 2.17x |
| S3 | 3,716.1 / 3,371.5 us | 0.87x [0.86, 0.88] | 3,619.6 / 3,371.4 us | 0.91x [0.90, 0.91] |
| S4 | 4,255.6 / 6,887.0 us | 1.93x | 4,094.8 / 5,281.8 us | 1.44x |
| S5 | 5,390.7 / 6,492.2 us | 1.30x | 8,271.0 / 13,949.1 us | 2.00x |
| S6 | 3,881.3 / 4,285.3 us | 1.15x | 4,014.4 / 4,255.4 us | 1.09x |
| S7 | 1,300.6 / 1,461.0 us | 1.16x | 1,740.1 / 1,713.8 us | 0.981x [0.962, 0.998] |

Target 1 is unmet for S3 in all five windows and for S7 in the second full window. Six of seven
scenarios beat same-run Node in the first window (S7 1.16x) and five in the second, where S7 measures
26 us slower at 0.981x [0.962, 0.998] — an interval wholly below 1.0, so the table's earlier
"0.98x [0.96, 1.00]" was rounding — on a window that also moved its own baseline (direct S7 311.0 ->
352.4 us, ghcp 1,300.6 -> 1,740.1 us). Whether that cell is in-run noise or a regression is the
owner's call; the Done-when is literal, so the record counts it as a failure. S3 is slower in every
quiet window measured — 0.85x [0.85, 0.86], 0.87x [0.87, 0.88], 0.89x [0.88, 0.90] in the S3-only
windows and 0.87x / 0.91x in the full ones, 248-412 us (7-11 %) of ghcp p50 — although ghcp's total
process CPU per request is now below Node's in all five (3,373.8-3,596.6 us against 3,571.6-3,683.9
us) at 476.1-476.2 KB allocated per request and at most one gen2 collection per 1k requests. The
mechanism the shares are consistent with is the single-threaded shape: S3's p50 is 92.6-96.9 % of its
own per-request CPU across the five windows, while Node's p50 is 103.6-109.9 % of a larger CPU spread
over async and GC threads, so matching Node's p50 needs less CPU than Node spends rather than CPU
parity. Closing the cell needs about 250-410 us less S3 request CPU (about 350 us on the median
window), which the phase-B allocation attribution suggests sits in the ~200 KB validation walk and
the rewrite's remaining materialization — an attribution in bytes, not a measured CPU split; the
unshipped path is a streaming validator that parses once instead of parse-then-validate. Bun stays
the fastest runtime on the scenario (2,660.2 / 2,661.9 us, ghcp/Bun 0.61-0.64x). The goal therefore
stayed open on that window's evidence; its Status line and its `Phase B Done when` block carry these
numbers as the floor. Owner decision (2026-12-31, item 78, design.md D24): target 1 is accepted as
missed at this gap, not tuned further, and goal 0023 closed `Done`.

**Review fix: the raw removal pre-check (PR #79 Opus review).** The probe itself was sound, but the
emptied-element fast path answered a removal predicate on the element's *source* bytes before the
earlier ops in `[StartOp, opIndex)` were applied, so a `SetAtPath` or a producer that wrote an empty
string, `null`, an empty array, a marker or a `type: thinking` value could empty an element the stream
then kept while the DOM removed it — a stream != DOM divergence in the kernel contract, unreachable
from today's plans but one plan away. The pre-check now answers only when no earlier op reaching the
element can introduce the token: a set is judged by the bytes it writes, a nested array removal only
counts where the element's own token already decides the match (a marker-emptied removal can only
remove parts that carry the marker or an emptiness token inside the element, and the placeholder
filter needs a written `type` value), and a marker strip, named-property removal, projection and
clamp never introduce one. When an earlier op can introduce it, the predicate is answered on the
applied bytes written into a pooled `JsonRewriteBuffer`, copied out only if the element is removed:
a surviving element is emitted again by the array frame, so the decision itself needs no copy.
`MayContainProperty` also restricts literal tokens to `[A-Za-z0-9_-]`: a name outside that set (`/`,
`"`, `\`, controls) is escaped in the source, so a literal scan is no necessity condition and the
op walks — a configured Responses parameter such as `b/c`, which a PHP-style client spells `b\/c`,
used to be silently kept. Three must-fail tests pin the shapes and fail on the review head:
`MarkerEmptiedRemovalSeesAnEarlierSetInsideTheElement`,
`PlaceholderThinkingRemovalSeesAnEarlierSetInsideTheElement` and
`RemoveAtPathFindsAPropertyNameTheSourceSpellsWithASlashEscape`.

Cost of the fix, `bench micro --filter "*S3*" --job default`, review head `ea77f1e5` -> fixed, two
adjacent runs on the quieter host: `S3RequestThroughFullPlan` 288.7 -> 297.5 us and 58.65 -> 55.83 KB
(the copied predicate input of the first attempt is gone, so one pool bucket less), against untouched
`S3RequestValidate` 215.7 -> 228.5 us and `S3RewriteDocumentTotal` 263.3 -> 272.0 us, i.e. the time
difference sits inside the same 3-6 % window drift. On the S1 request path a local probe over the
same fixture measures 2,888 -> 3,560 B per request (the pooled buffer and writer objects of the four
predicate evaluations); `S1RequestPathAllocatesUnderFourKilobytes` stays green, where the first
attempt, which copied the applied element out to reuse it, measured 4,136 B and failed that budget.

**JSON rewriter experiments that did not survive measurement.** A custom append-only emitter
replacing `Utf8JsonWriter`, a per-materialize retained pooled buffer, and an ops-by-depth index in
`AnyBodyOpApplies` were each implemented and measured with the `S1RequestThroughFullPlan` /
`S3RequestThroughFullPlan` rows; each was neutral or worse (the custom emitter -23 % time regression
because `Utf8JsonWriter` is better optimized than a per-token `GetSpan` loop; the other two inside
noise) and was reverted. The rows stay as the phase-B measurement harness. The S3 breakdown they
produced also bounds the pipeline: request rewrite ≈ 1.0 ms / 518 KB and request validation ≈ 0.7 ms
/ 952 KB of S3's measured CPU and allocations; the remaining S3 cost is outside the JSON rewriter.

**S3 tree-reuse trade, measured and not shipped.** The current short-job rows are
`S3RequestValidate` 759 us / 954 KB, `S3RequestThroughFullPlan` (streaming rewrite) 1,255 us /
518 KB, and `S3RewriteDocumentTotal` (its own parse + tree apply + serialize) 999 us / 1,790 KB.
Subtracting the parse from the last row implies the tree rewrite itself is several hundred
microseconds, so reusing the tree validation already built would save roughly 0.9 ms of S3 CPU but
raise allocations by about 315 KB (the measured `+315 KB / -0.86 ms`), and it re-serializes untouched
subtrees instead of copying their original bytes. Allocation is a listed bottleneck and the
streaming path keeps byte fidelity, so the trade stays unshipped; removing the full validation tree
from passthrough requests (a streaming validator) is the path that would cut both.

**Validation facts and rewrite predicates on raw bytes (S3/S6, shipped).** The phase-B profile
attributed S3's 1.54 MB per request to three layers, and the largest one was not the JSON tree: the
tree parse is 200 KB, the zod-parity validation walk 200 KB, and the *facts scan plus the rewrite's
emptiness predicates* the rest. Two of those layers decoded request text into UTF-16 only to answer
byte questions, so both now answer them on the raw JSON token when the token has no escape:

- `AnthropicMessagesRequestFacts.ApplyMarker` skips materializing a text block when its raw content
  does not contain `__SUBAGENT_MARKER__`; without escapes the decoded text is a byte-for-byte mapping,
  so the strip result is the text itself and "survives" is "content is non-empty". Escaped tokens
  keep the decoded path, and `StartsWithCompactPrefix` compares the 61-byte compact-system prefix
  against the raw content the same way.
- `JsonRewriteNode.IsEmptyString()` answers the "emptied by the marker strip" predicates
  (`IsEmptyTextPart`, `IsMarkerEmptiedMessage`, `IsMarkerEmptiedSystemProperty`,
  `IsEmptyResponsesTextPart`, `IsResponsesMarkerEmptiedItem`, JS falsiness/truthiness) from the raw
  token: a source string is empty exactly when only its two quotes remain.

Measured with `bench micro --filter "*S3*" --job short`, before -> after (HEAD `cd230242` vs this
branch, same host, same session; `[MemoryDiagnoser]`, Gen2 per 1000 operations):

| Row | Mean | Allocated | Gen2 |
|---|---|---|---|
| `S3RequestValidate` | 773.3 -> 361.0 us | 952.33 -> 384.56 KB | 153.3 -> 0 |
| `S3RequestThroughFullPlan` | 1,357.8 -> 1,256.7 us | 517.71 -> 196.30 KB | 76.2 -> 0 |
| `S3RewriteDocumentTotal` | 944.7 -> 415.5 us | 1,789.95 -> 1,152.47 KB | 416.0 -> 250.0 |

The end-to-end effect is larger than the time columns suggest because gen2 collections disappear
from the request path: in the same-run S3 c=1 profile cell, ghcp allocated 1,536,160 -> 620,085 B
per request, gen2 collections fell from 47 to 0 per 1k requests, GC pause from 124,569 to 9,738 ms
per 100k requests, and process CPU per request from 7,325 to 5,164 us. The S6 cell (same validation
input) moved 2,049,727 -> 1,496,771 B per request and 8,540 -> 7,813 us CPU per request.

**S1 target evidence and floor.** On the quietest same-run window this host produced (the phase B
baseline: direct p50 213.9 us, ghcp 660.5 us, Node 899.1 us, Bun 632.7 us, c=1), the added overhead
was ghcp 446.6 us, Node 685.2 us and **Bun 418.8 us**, with process CPU per request at 495.1 us,
965.5 us and 487.2 us respectively; ghcp allocated 25.8 KB per request and the c=32 cell measured
445 us CPU per request. Product-owned request work is small (`S1RequestThroughFullPlan` ≈ 27 us; the
store ≈ 2 us), so the residual is the second loopback leg (Kestrel ingress/egress + `HttpClient`),
the activity middleware's fixed work and GC. The 250 us target is **below the floor of this host**:
the fastest server runtime measured here (Bun, a single event loop with no allocation-visible proxy
layer) pays 418.8 us of added overhead for the same extra hop and 964 B body, i.e. 1.68x the target,
and ghcp is 6.6 % slower than Bun on the same cell. No .NET-side change can remove a loopback HTTP
transaction; starting a request on the same thread that already owns the client connection is the
only path below it and would delete Kestrel from the architecture. The target stays unmet and is
reported with this floor.

**S4 SSE forwarding.** The phase-B c=1 profile measured S4 at 8.9 ms p50 and 6.9 ms CPU per request
against Node's 11.0 ms CPU, ratio 1.58x in ghcp's favor; the forwarding loop already writes through
`response.BodyWriter` with a `PipeWriter` flush per event and no extra buffer copy. No change was
made because none of the candidate adjustments (batching flushes, skipping per-event flushes)
preserves streaming latency; the phase-A 27.8 ms non-CPU cell is an event-latency measurement below
this host's timer-tick resolution.

The S4 SSE forwarding wait above, allocation amplification outside these rows and the three
end-to-end targets remain open; targets 2 and 3 carry the measured floors above.

## Harness components

- `tools/Ghcp.MockUpstream` (AOT): serves `bench/scenarios` fixtures for `/chat/completions`,
  `/responses`, `/v1/messages`, `/models`; GitHub API endpoints (`copilot_internal/v2/token`,
  `copilot_internal/user`, `user`); GitHub web device-flow endpoints; the VS Code version URL.
  Token exchange returns `endpoints.api = http://127.0.0.1:<mockPort>`. Request capture for the
  equivalence rule. **CONNECT TLS front** (`--tls-front <port>`): accepts `CONNECT host:443`,
  terminates TLS with a leaf certificate for the requested SNI issued by a harness-generated
  throwaway CA, pipes plaintext to the mock. On Windows, leaf certificates are round-tripped through
  PFX export/import with a persisted key (SChannel cannot use ephemeral `CertificateRequest` keys).
  Unmatched paths are logged and fail the run.
- `tools/Ghcp.LoadClient` (AOT): closed-loop fixed concurrency or sweep, warmup then measured
  window (`--duration`, `--warmup-seconds`), SSE-aware (TTFB samples, first/last event and per-event
  receive stamps matched against the mock's `[[ghcp-send=<20 digits>]]` marker), log-linear
  histogram (1 us resolution, in-repo), raw per-request samples for bootstrap (`samples_us`,
  `ttfb_samples_us`, `event_latency_samples_us`), JSON output to `--result-file`. In-repo because
  no common tool measures per-event SSE latency. `--request-timeout-seconds` (default 60, 0
  disables) bounds one request including its stream and reports a firing bound as `errors` +
  `timeouts`: the closed loop only re-checks the window deadline between requests, so without the
  bound one hung SSE response would keep a duration window open indefinitely.
- `bench/Ghcp.Benchmarks` (BenchmarkDotNet): codecs, `JsonStreamRewriter`, patch lists,
  `SseFrameReader`, wire selection, token counting; `[MemoryDiagnoser]`; JIT and NativeAOT toolchains.
- `.harness/Bench*.fs`: `BenchBaseline.fs` (pin/install), `BenchJson.fs` (canonical JSON/SSE/bytes,
  stamp stripping), `BenchProcesses.fs` (rule-3 isolation, process startup, runtime versions,
  runtime-stats fetch, CPU/RSS, Node trace-GC parser, affinity), `BenchEquivalence.fs`
  (known-deltas validation and capture compare), `BenchStatistics.fs` (bootstrap CIs, ratio CIs),
  `BenchMacro.fs` (M1-M5, interleaved repetitions, floor/ratio labels, result JSON),
  `BenchProfile.fs` (Goal 0023 phase A attribution: CPU/alloc/GC/latency per request, overhead and
  ratio CIs, fixed + µs/KB fit, diagnostic JSON only), `BenchColdStart.fs` (M6, plus the optional
  spawn -> accept phase split), `BenchSize.fs` (M7), `BenchReport.fs` (measured vs predicted),
  `BenchCompare.fs`, `BenchMicro.fs`. CPU affinity uses `Process.ProcessorAffinity` on **Linux and
  Windows only**: the proxy is pinned to the same 2 cores (`--proxy-cores 2`), the mock to the next
  core and the load client to the remaining cores, when at least 4 logical cores exist; macOS or a
  smaller host runs unpinned and the result's `settings.affinity` labels `applied: false` with the
  reason.

## Running the ghc-proxy baseline

ghc-proxy has no upstream base-URL override: `GITHUB_API_BASE_URL` is a constant in
`src/clients/api-config.ts`, the Copilot base comes from the token-exchange `endpoints.api`
(`src/clients/copilot-token.ts`), and GHE/M365 endpoints are restricted to real domains. The
baseline therefore runs **unmodified**:

1. `bench/baseline/package.json` pins `ghc-proxy` to exact **0.12.6** (dated choice 2026-12-28:
   the released package whose source matches the parity oracle commit `ee0b3d56`; npm latest
   `0.14.4` is not in the parity audit) with a committed lockfile; `build.fsx bench baseline-setup`
   installs it into `artifacts/baseline/` (`npm ci --omit=dev`). The package `engines` require
   Node >=26 and Bun >=1.4; `bench.yml` pins those runtimes.
2. Node: `node <pkg>/dist/main.mjs start --github-token <fake> --port <p>` with
   `NODE_USE_ENV_PROXY=1`, `HTTPS_PROXY=http://127.0.0.1:<tlsFront>`, `NO_PROXY=127.0.0.1,localhost`,
   `NODE_EXTRA_CA_CERTS=<harness CA>`, the isolated environment from rule 3 (with a config under the
   temp `HOME` pinning `upstreamQueueConcurrency`), and `--trace-gc` when M4 is being measured.
3. Bun: same env (Bun honors `HTTPS_PROXY` and `NODE_EXTRA_CA_CERTS`). If Bun rejects the setup,
   the Bun column is n/a with the observed error.
4. ghcp: `GHCP_USE_ENV_PROXY=1`, same `HTTPS_PROXY`, `NO_PROXY`, `GHCP_EXTRA_CA_CERTS`, the same
   isolated environment (rule 3), pinned queue concurrency, and `--runtime-stats` when M4 is being
   measured (the endpoint is idle otherwise, so other metrics run without it).

Fallback if the TLS front proves infeasible on a platform: a pinned-commit ghc-proxy build with a
documented one-line `GITHUB_API_BASE_URL` env override patch, labeled as a deviation in the report.

## Where runs happen

- Results are JSON under `bench/results/<date>-<shortsha>[-dirty]-<host>-<scenario>-c<conc>[-events|-steady|-stats|-gc].json`
  (macro; option suffixes keep M1/M2, M2(c), M3/M4 and M5 runs distinct), `...-coldstart.json` and
  `...-size.json`; legacy 0001 rows use
  `<date>-<shortsha>[-dirty]-<host>.json`. `source{commit,dirty}` records the measured HEAD and
  whether tracked files had uncommitted changes. 0001 rows record
  `machine` (lower-case host name), `os` (`RuntimeInformation.OSDescription`), `logical_cores` and
  `dotnet_version` (`Environment.Version` for the harness runtime). CPU model, kernel build,
  Node/Bun versions, power plan and pinned settings are in the Goal 0022 result JSON (`runtimes`,
  `settings`). Headline numbers come from the owner Windows 11 workstation `cpc-lhan-awgglb`
  (`win-x64`, Node `v26.15.1`, Bun `1.5.0`, .NET SDK `11.0.101`).
  `docs/perf/report.md` is rendered from one clean release-candidate result set by
  `bench report --commit <sha>`; numbers are never hand-edited.
- `.github/workflows/bench.yml` (`workflow_dispatch`, ubuntu-latest, Node 26, Bun latest, .NET
  10.0.405) runs the same commands and uploads `bench/results/*.json` + `docs/perf/report.md` for
  reproducibility, not headlines.
- PR CI runs only `bench micro --job dry` (BenchmarkDotNet `Dry` job: one invocation per benchmark,
  no allocation-threshold assertions; a failed benchmark or missing row still fails) to keep the
  suite compiling and runnable.

## Commands

```text
fsion build.fsx -- bench micro [--filter <glob>] [--aot] [--job dry|short|default]
fsion build.fsx -- bench baseline-setup
fsion build.fsx -- bench equivalence [--scenario S1..S7|all] [--json <path>]   (fairness rule 1 alone)
fsion build.fsx -- bench macro [--target direct|ghcp|node|bun|all] [--scenario S1..S7|all]
    [--concurrency 1,32 | --sweep] [--duration 30] [--warmup-seconds 10] [--repetitions 5]
    [--inter-event 0] [--stamp-events] [--runtime-stats] [--trace-gc] [--steady-seconds 0]
    [--proxy-cores 2] [--queue-concurrency N] [--label <text>] [--no-publish]
fsion build.fsx -- bench profile [--target direct|ghcp|node|bun|all] [--scenario S1..S7|all]
    [--concurrency 1,32] [--duration 10] [--warmup-seconds 5] [--repetitions 2]
    [--inter-event 0] [--stamp-events] [--proxy-cores 2] [--queue-concurrency N]
    [--label <text>] [--json <path>] [--no-publish]
fsion build.fsx -- bench cold-start [--target ghcp,node,bun|all] [--runs 20] [--timeout 30] [--phases] [--no-publish]
fsion build.fsx -- bench size [--rid <rid>] [--no-publish]
fsion build.fsx -- bench report [--commit <sha>] [--input <file>]... [--rerun-commit <sha> | --rerun <file>]...
fsion build.fsx -- bench parity-completeness [--check]  |  bench compare <before.json> <after.json>
```
(`dotnet fsi build.fsx bench ...` is equivalent.)

### Profiling pass (Goal 0023 phase A)

`bench profile` is the attributing command; it is not a ratio of record. It reuses the rule-1..6
process, isolation, affinity and bootstrap primitives of `bench macro` (same closed-loop load, same
mock), but derives a diagnostic view instead of a metric verdict:

- per target: request count, mean, p50, p90, p99, p999, TTFB p50, event p99 and event-overhead p99
  (when stamped), process CPU microseconds per request, CPU share of p50 (c=1 only; at c>1 the ratio
  would mix CPU with queueing, so it is written as null), allocated bytes per request, GCs per 1k
  requests with gen0/1/2 counts, GC pause per 100k requests, idle and final RSS;
- per non-direct target: overhead p50/p99 against `direct` with the Goal 0022 bootstrap CIs, and
  ghcp/Node and ghcp/Bun ratio CIs (lower bound only; no target verdict);
- per concurrency: a least-squares fit `overhead_p50 = fixed + slope x request bytes`, printed as
  fixed microseconds and microseconds per KB with its r2 and point count, plus a `DECOMP` line per
  scenario mode: the fixed + per-byte split of CPU (`us` + `ns/B`) and of allocations (`B` + `B/B`)
  fitted from that mode's measured cells, so the report never hand-computes those numbers.

Rules that keep it honest: CPU per request is `process CPU delta / measured requests` over the
measured window only, so it counts every proxy thread (a request-thread upper bound, not a per-thread
number); the overhead fit needs at least three scenarios and refuses to extrapolate; a target with
fewer than `BenchStatistics.MinimumRequests` requests on either side gets no overhead number and no
ratio — both the console and the JSON say `n/a (insufficient samples: N < 20)` — and repetitions
with no samples are dropped before the bootstrap so a dead repetition cannot throw; reduced windows
carry `--label`. The JSON goes to
`artifacts/bench-profile/<date>-<sha>[-dirty]-<host>-profile.json` (git-ignored) or `--json <path>`;
no file under `bench/results` is written and `bench report` output never changes.

`bench cold-start --phases` records, per run, spawn -> first accepted TCP connection in addition to
spawn -> first `200`. ghcp resolves the editor version and finishes token exchange and model-catalog
startup before Kestrel binds, so spawn -> accept already contains that work and accept -> first `200`
is the first request alone. The extra `settings.phases` and `targets.<t>.accept_{p50,p95,min}_ms`
fields appear only with the flag; a run without it writes an unchanged row.

Method-level CPU attribution is host-provided, not bundled: `dotnet-trace collect --profile
cpu-sampling --process-id <pid> --duration <ts> --output <file>` (needs `dotnet tool install
dotnet-trace`) or Windows Performance Recorder `wpr -start CPU -filemode ... -stop <etl>` plus
`wpaexporter` (needs elevation). Two host facts bound it. The published NativeAOT binary rejects an
EventPipe session (`StartEventPipeSession` times out; NativeAOT has no diagnostics IPC endpoint), so
method shares are taken from the framework-dependent JIT build of the same sources and scaled against
the AOT boundary totals. Where nuget.org is unreachable the same EventPipe session is collected by a
local client over the cached `Microsoft.Diagnostics.NETCore.Client` / `TraceEvent` packages, and the
analysis reports, per scenario: sample counts, on-CPU samples (idle waits excluded), library buckets,
exclusive and inclusive method tables, and for copy/lock leaves the first ghcp frame in the stack, so
each library bucket is charged to product code.

The line the analysis draws, so a rerun matches: providers
`Microsoft-DotNETCore-SampleProfiler` (Informational) and `Microsoft-Windows-DotNETRuntime`
(Informational, keywords `0x4C14FCCBD`, `requestRundown: true`); events named `Thread/Sample`; idle
leaves dropped (`LowLevelLifoSemaphore.Block`, `WaitForMultipleObjects*`, `IOCompletionPoller.Poll`,
`LowLevelThreadBlocker.TimedWait`, `Kernel32.Sleep`, `Monitor.Wait`); leaf and inclusive tables over
the remaining samples; copies (`System.Buffer*`, `System.Array*`, `System.SpanHelpers*`) and lock
leaves (`*Lock.TryEnterSlow*`, spin waits) attributed to the first `Ghcp.*` frame in the stack.

### First numbers (Goal 0022)

The exact reduced-window first-numbers runbook (S1-S7 ghcp vs Node/Bun, M2c, M5, M6, M7, report) is
the command block in [Goal 0022 section 6](../goals/0022-benchmark-baseline-matrix.md).
Every reduced run carries `--label` and the actual pinned settings; full headline runs use the M1-M7
matrix in that goal. `bench macro` uses `direct` = the same `Ghcp.LoadClient` posting the scenario's
upstream request fixture to the mock (or the scenario request for S2, which has no separate upstream
fixture) with no proxy, so the proxied and direct paths time the same mock response work; startup is
outside the measured window. The mock capture writer is off during load windows (equivalence runs
capture separately).

### Pre-parity rows (Goal 0001, legacy)

The 0001 rows already under `bench/results/` keep `run_kind: "ghcp-only"`, `stage: "pre-parity"`,
`run_kind`/`stage` provenance and `targets.<t>.repetitions`. `bench report` selects one clean
release-candidate commit and excludes them, so a legacy row never enters the report and no ghc-proxy
ratio is ever computed from one; the files stay on disk as history. Since Goal 0022, `bench macro` writes
`kind: "macro"` rows only (schema_version 2 until Goal 0024, schema_version 3 summary rows after it);
no new pre-parity row is produced.
The 0001 build set the minimum log level to `Warning` in ghcp and the mock, filtering out
`Information` logs from ASP.NET Core request logging and `HttpClient` to keep host-level logging
noise out of the measured overhead. Goal 0023 phase A measured that default path: a successful
request writes no console access line (2xx lines are verbose-only, `RequestConsoleLogWriter`) and no
`ILogger` event above `Warning`, so logged output contributes nothing measurable per request and
enabling verbose logging stays an operator choice, not a tuning target.
