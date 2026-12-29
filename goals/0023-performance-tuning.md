# 0023 - Profiling pass first, then tuning toward the 100x targets

Status: Ready (2026-12-29 owner directive, decision item 78: profiling phase first; **no tuning
change until the owner has seen the ranked report and picked a target per metric**)
Activation: phase A (profiling) is the contract below. Phase B (tuning) stays blocked on the owner
gate and is refined only after the owner answers.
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
     p50, allocated bytes per request, GC count per 1k requests with gen0/1/2 and pause per 100k,
     idle/final RSS, overhead p50/p99 against `direct` with bootstrap CIs, ghcp/Node and ghcp/Bun
     ratio CIs, and a least-squares fixed-cost + µs-per-KB fit across scenarios.
   - It writes one JSON under `artifacts/bench-profile/` (git-ignored) plus a ranked printed summary.
     It never writes `bench/results`, so no headline row and no `bench report` change comes from it.
   - `bench cold-start --phases` additionally records spawn -> first accepted TCP connection per run,
     so the first-served-request number can be split into process/listen time and startup work
     (token exchange, model catalog, editor version) that the isolated TLS front forces.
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
   - The cold-start total split and the explanation of the 249 ms vs 844 ms difference.
   - An achievable target per metric M1-M7 with reasoning grounded in the measurements, and the
     physical floors (loopback hop, TLS front, Kestrel/HttpClient) that bound them.
   - Exact reproduction commands and every deviation (host load, reduced window, JIT component
     numbers, unavailable profiler).
4. **External profilers are documented, not bundled.** Where a host has `dotnet-trace` (needs a tool
   install) or an elevated Windows Performance Recorder, the report records the exact command used
   and the method-level table; the harness itself never depends on them. A host without them reports
   the boundary/ablation attribution and says so.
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

- `bench profile` with an unreachable target (unknown `--target`) and with `--queue-concurrency`
  below max concurrency exits non-zero with the named reason.
- A cell whose target measured zero requests or any error prints `BENCH-PROFILE: FAIL` and exits 1;
  a target with fewer than 20 requests is labeled insufficient rather than given a ratio.
- `bench cold-start --phases` without `--phases` output is unchanged (no new JSON field, no new line).

## Phase B (blocked; contract sketch only)

After the owner's target pick: close the chosen gap with micro benchmarks and profiles, keep parity,
and satisfy the original 0023 pass condition (a `bench compare` improvement whose 95% CI excludes
zero with an identified cause, or a measured physical floor). No benchmark-specific code path; no
weakening of fidelity, security or observability. Phase B is refined into its own contract (and its
own PR) once the target is picked; a split is expected if more than about three independent hot paths
need work.

## Out of scope

- Any tuning, default change, log-level change or product code in phase A.
- New benchmarks of Copilot behavior, new packages, new `bench/results` rows from profiling runs.
- Replacing 0022's headline matrix; profiling cells are diagnostic and never a ratio of record.

## Size

Phase A: ~7 h (band 6-9 h): `BenchProfile` command + `--phases` (+~5 h), the measured pass on the
headline host with ablations and component micro cases (+~2 h), report and docs (+~1 h). One PR with
one Opus review per the standing policy.
