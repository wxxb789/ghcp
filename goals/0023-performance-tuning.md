# 0023 - Profiling pass first, then tuning against the owner's measured targets

Status: Ready (2026-12-29 owner directive, decision item 78: phase A profiling merged in PR #69;
phase B targets chosen by the owner below. **Not Done**: none of the three end-to-end targets is
met yet; the activity-store lock is removed and measured, the S6 encoder allocation cut and the
cold-start editor probe overlapped with host construction, while the S1 overhead, cold-start time,
JSON validation tree and S4 items remain open with their measured floors in performance.md)
Activation: phase A (profiling) closed in PR #69. Phase B (tuning) is the contract in "Phase B
contract" below; its targets were chosen by the owner on 2026-12-29.
Prerequisite: 0022 accepted
Design: [performance](../docs/design/performance.md) (binding), [parity matrix](../docs/design/parity-matrix.md)

## Phase gate (binding)

Phase A **measures and attributes only**. If a change would alter product behavior, a default, a log
level, a harness threshold or a benchmark result row, it belongs to phase B and is out of scope here.
Phase B starts only when the owner replies to the phase-A report with a chosen target per metric
(M1-M7) or an explicit decision that a target stays unreachable. A phase-A PR that changes any file
under `src/`, `tools/` or `.github/` is invalid.

## Why profiling first

0022's reduced-window numbers say the proxy is far from the M1-M7 targets but cannot say where the
cost is: ghcp's S1 p50 overhead ranged from ~0.54 ms on a quiet clean HEAD to 3.4 ms in the recorded
first-numbers window, its per-request allocations are ~25.6 KB for a 964 B chat request, and the
cold-start p50 was 249 ms in the first recorded run and 844 ms in the reviewed run with no
cold-start code change between them (2026-12-29 finding; see the phase-A report). Tuning without an
attribution would optimize the wrong layer.

## Phase A contract

1. **Harness support (this PR).**
   - `bench profile [--scenario S1..S7|all] [--target direct|ghcp|node|bun|all]
     [--concurrency 1,32] [--duration 10] [--warmup-seconds 5] [--repetitions 2]
     [--inter-event 0] [--stamp-events] [--proxy-cores 2] [--queue-concurrency N]
     [--label <text>] [--json <path>] [--no-publish]`
     reuses the 0022 process, isolation, affinity and bootstrap primitives, runs the same
     closed-loop load as `bench macro`, and derives per-target attribution: latency mean/p50/p90/p99/
     p999, TTFB p50, per-event p99 and event-overhead p99, process CPU µs per request, CPU share of
     p50 (only at c=1; at c>1 it is reported n/a because it would mix CPU with queueing), allocated
     bytes per request, GC count per 1k requests with gen0/1/2 and pause per 100k, idle/final RSS,
     overhead p50/p99 against `direct` with bootstrap CIs, ghcp/Node and ghcp/Bun ratio CIs, a
     least-squares fixed-cost + µs-per-KB fit across scenarios, and a `DECOMP` fixed + per-byte split
     of CPU and allocations per scenario mode computed from the measured cells (never hand
     arithmetic).
   - It writes one JSON under `artifacts/bench-profile/` (git-ignored) plus a ranked printed summary.
     It never writes `bench/results`, so no headline row and no `bench report` change comes from it.
   - `bench cold-start --phases` additionally records spawn -> first accepted TCP connection per run.
     ghcp resolves the editor version and finishes token/catalog startup *before* Kestrel binds, so
     spawn->accept includes that startup work; accept->first 200 is the first request alone. The flag
     adds `settings.phases` and `targets.<t>.accept_*_ms` only when requested, so a run without it
     leaves the row unchanged.
   - `Ghcp.LoadClient --request-timeout-seconds` (default 60, 0 disables) bounds one request including
     its stream. A firing bound is counted in `errors` and `timeouts`, so a stuck response fails the
     cell instead of holding the measured window open (the c=32 S6 hang observed in this pass).
   - A comparison with fewer than `BenchStatistics.MinimumRequests` requests on either side gets no
     ratio and no overhead number: the console and JSON both say `n/a (insufficient samples)`, and
     repetitions with no samples are dropped before the bootstrap so one dead repetition cannot throw.
2. **Attribution rules.** A shipped number names its source: measured boundary value, measured
   ablation delta, measured component cost, or code fact. Unattributed residual is reported as
   residual, never redistributed by guess. Every cell reports its measured request count; a target
   with fewer than `BenchStatistics.MinimumRequests` requests is labeled insufficient, and a reduced
   window carries `--label`. CPU per request is `process CPU delta / measured requests` over the
   measured window only, so it includes every proxy thread and is an upper bound on the request
   thread's CPU.
3. **Report deliverables (PR body and the coordinator message; no committed evidence dumps).**
   - Ranked bottlenecks per scenario family with measured share of the ghcp CPU and latency budget.
   - What fixing each could gain, quantified against the measured budget, with the code location.
   - The gap to Bun on S3, S4 and S6 and the worse S5/S7 event p99 against Node, with the measured
     numbers and sample counts.
   - Method-level CPU attribution: top on-CPU methods and library buckets per scenario, each copy
     and lock sample attributed to the first ghcp frame in the stack, plus the fixed-path split.
   - The cold-start total split and the explanation of the 249 ms vs 844 ms difference.
   - An achievable target per metric M1-M7 with reasoning grounded in the measurements, and the
     physical floors (loopback hop, TLS front, Kestrel/HttpClient) that bound them.
   - Exact reproduction commands and every deviation (host load, reduced window, JIT component
     numbers, unavailable profiler).
4. **External profilers are documented, not bundled.** Where a host has `dotnet-trace` (needs a tool
   install) or an elevated Windows Performance Recorder, the report records the exact command used
   and the method-level table; the harness itself never depends on them. Where `dotnet-trace` cannot
   be installed (nuget.org unreachable) the same EventPipe sample session is collected with a local
   client over the cached `Microsoft.Diagnostics.NETCore.Client` / `TraceEvent` packages; where the
   published NativeAOT binary rejects an EventPipe session (observed: session start times out), the
   method shares come from the framework-dependent JIT build of the same sources and the AOT boundary
   totals from `bench profile`, with the difference stated.
5. **No product change, no new package, no threshold change.** `bench equivalence --scenario all`
   still passes, the full local gate is green, AOT warnings stay at 0, and `docs/perf/report.md` is
   byte-identical (no new `bench/results` row).

## Done when

Mechanical, in the phase-A PR:

```text
dotnet fsi build.fsx -- bench profile --scenario S1 --target direct,ghcp --concurrency 1 \
    --duration 5 --warmup-seconds 2 --repetitions 1
# publishes the three binaries on first use, prints "BENCH-PROFILE: PASS" with a per-target
# attribution block, and exits 0

dotnet fsi build.fsx -- bench profile --scenario all --target direct,ghcp,node,bun --concurrency 1 \
    --duration 10 --warmup-seconds 5 --repetitions 2 --label "<reduced window>" --no-publish
# one cell per scenario; every cell reports request counts, CPU/alloc/GC and overhead vs direct

dotnet fsi build.fsx -- bench cold-start --target all --runs 20 --timeout 30 --phases --no-publish
# prints p50/p95/min/max first-200 plus spawn->accept p50/p95 per target

dotnet fsi build.fsx -- bench report     # docs/perf/report.md unchanged (git diff empty)
dotnet fsi build.fsx -- gate --group all # green
```

The PR body carries the report named in contract item 3. Every ranked bottleneck states its measured
share; no metric target is called met; no product file is modified.

## Base-red proof (must-fail)

Each row is a self-test case, so it fails mechanically rather than by inspection:

- `self-test --filter-prefix bench.profile` covers the option rejections (unknown `--target`,
  `--queue-concurrency` below max concurrency), the exact-line/too-few/noisy fit behaviour, and the
  cell pass predicate that turns a zero-request or error cell into `BENCH-PROFILE: FAIL`.
- `self-test --filter bench.cold-start-phases` covers "no phase field and no extra line without
  `--phases`": `acceptFields false ...` is empty and `settings.phases` is only written when requested.
- The insufficient-sample rule is structural: `overheads` and `ratios` are only built for cells with
  at least `BenchStatistics.MinimumRequests` requests on both sides, and every omitted comparison is
  printed and serialized as `n/a (insufficient samples: N < 20)`.

## Phase B contract (owner target chosen 2026-12-29, item 78)

The owner dropped the 100x-vs-ghc-proxy target (recorded in
[performance.md](../docs/design/performance.md)). Phase B is measured on a quiet host against a
same-run Node baseline; end-to-end scenario numbers decide:

1. **No scenario slower than Node.** Every M1-M7 / S1-S7 cell where Node runs: ghcp end-to-end p50
   (or the row's own end-to-end number) is at most Node's in the same run.
2. **Small-request S1 added overhead p50 <= 250 us** (ghcp minus `direct`, c=1, quiet host).
3. **Cold start to first served request <= 200 ms p50** (`bench cold-start --phases`, 20 runs).

It also closes the four ranked phase-A bottlenecks: the payload-scaled JSON pipeline (65.6 % of S3
on-CPU), the translated Responses path S6 (37.3 % copy samples, +52 % CPU per payload byte over S3),
allocation amplification and gen2 GC (7.4 B per request byte + 18.4 KB per request), and the S4 SSE
forwarding wait (27.8 ms of 34.6 ms overhead over 200 events). Protocol equivalence S1-S7 stays
green and no baseline row is rewritten.

**Rules.** Profile-targeted only: every accepted change names the measured hot spot it moves and is
kept only if a BenchmarkDotNet row (`[MemoryDiagnoser]`, time and allocated bytes) or the end-to-end
profile shows a real gain; a change that does not measurably help is dropped rather than shipped.
Native AOT where the benchmark toolchain allows it (on this host `bench micro --aot` fails before
the run: the generated NativeAOT project restores with RID `win-x64` while the committed lock file
has no runtime identifiers, `NU1004`; the rows are JIT per the existing `bench micro` contract).
No benchmark-specific product path; no weakening of fidelity, security or observability; no
committed result dumps.

**Progress (2026-12-29, phase-B PR).** Landed and measured: the activity store's per-request slots
(`RequestActivityStoreBenchmarks`: 0.376 -> 0.064 ms per 32-request cycle; a fresh S1 c=32 cell at
445 us CPU per request, below c=1's 658 us, so no shared-monitor convoy is left) and the S6 request
encoder's pooled body buffer plus tool-schema annotation fast path (`S6RequestEncodeOnly`:
912 -> 787 us, 1.42 -> 0.98 MB, gen2 0.33 -> 0.25 per request; S6 c=1 CPU 10.2 -> 9.1 ms and
2.53 -> 2.05 MB per request). Measured and reverted: a custom append-only JSON emitter, a retained
materialize buffer, and an ops-by-depth index in `AnyBodyOpApplies` (all neutral or worse on
`S1/S3RequestThroughFullPlan`). The editor-version probe now starts with the bootstrap provider and
is awaited after `builder.Build()`, overlapping host construction: cold-start A/B 542 -> 403 ms and
389 -> 326 ms p50 over two interleaved 7-run rounds, with the remote PKGBUILD probe alone measured
at 200-320 ms here. Still open: S1 added overhead (250 us target vs 514-658 us measured CPU per
request, framework-bound), cold start (326-403 ms p50 vs 200 ms; the probe plus the serial token
exchange is the floor), S3 Node parity (ratio 0.79-0.95 across loaded windows), the second request
parse (validation 759 us / 954 KB + streaming rewrite 1,255 us / 518 KB; tree reuse measured at
-0.86 ms for +315 KB and unshipped), and the S4 event-overhead measurement (S4 CPU 6.9 ms vs
Node 11.0 ms).

## Phase B Done when

Mechanical, in the phase-B PR, all on one quiet host and one same-run baseline:

```text
dotnet fsi build.fsx -- bench profile --scenario all --target direct,ghcp,node,bun --concurrency 1 \
    --duration 10 --warmup-seconds 5 --repetitions 2 --label "phase B quiet" --no-publish
# every scenario cell: ghcp p50 <= node p50; S1 overhead_p50 <= 250 us

dotnet fsi build.fsx -- bench profile --scenario S1 --target direct,ghcp --concurrency 32 \
    --duration 10 --warmup-seconds 5 --repetitions 2 --label "phase B c=32" --no-publish
# the c=32 throughput cell improves over the phase-A c=32 cell (activity-store contention)

dotnet fsi build.fsx -- bench cold-start --target ghcp,node,bun --runs 20 --timeout 30 --phases --no-publish
# ghcp p50 spawn -> first 200 <= 200 ms

dotnet fsi build.fsx -- bench equivalence --scenario all   # S1-S7 still equivalent
dotnet fsi build.fsx -- bench micro --filter "*RequestActivityStoreBenchmarks*" --job short  # rows run
dotnet fsi build.fsx -- gate --group all                   # green
```

Until every target command meets its threshold, the goal stays `In Progress` and the PR says
plainly which target is unmet and why.

## Out of scope

- Any tuning, default change, log-level change or product code in phase A.
- New benchmarks of Copilot behavior, new packages, new `bench/results` rows from profiling runs.
- Replacing 0022's headline matrix; profiling cells are diagnostic and never a ratio of record.

## Size

Phase A: ~7 h (band 6-9 h): `BenchProfile` command + `--phases` (+~5 h), the measured pass on the
headline host with ablations and component micro cases (+~2 h), report and docs (+~1 h). One PR with
one Opus review per the standing policy.
