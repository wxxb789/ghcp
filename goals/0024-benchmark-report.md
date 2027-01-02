# 0024 - Final benchmark report vs ghc-proxy (owner gate)

Status: Ready (refined 2026-12-31 against accepted 0023, D24; the owner gate is retained: final
acceptance is the owner's review of the report, and the agent run ends at the verifiable handoff.
Not Done; `.harness/evidence-frozen.txt` untouched until the delivering PR marks it)
Activation: 0023 closed Done in PR #85 (2026-12-31, D24), and every P0/P1 goal is accepted; the owner
directive of 2026-12-31 unlocks 0024. Stage 1 refines this contract and lands the harness logic; the
release-candidate matrix run, the operator re-run and the owner review follow in the same PR (one
goal, one PR).
Prerequisite: 0023 accepted and every P0/P1 goal (0001-0021, including 0019a, 0019b and 0019c)
accepted
Tracking note (2026-12-24, owner decision): PR #25 paused the tier-1 `osx-arm64` leg because GitHub-hosted
macOS runner capacity is insufficient. The owner keeps `docs/design.md` decision 2 as the target, so this
goal's macOS coverage is unproven and the report says macOS is **not covered**. Before any verified
macOS artifact is claimed, revert the `ci.yml` tier-1 matrix line and the matching `WorkflowGuard` RID
relaxation, and re-run this report on a head that includes the restored leg.
Design: [performance](../docs/design/performance.md) (binding), [parity-matrix](../docs/design/parity-matrix.md)

## Intended advance

A publishable, reproducible comparison with ghc-proxy, measured on one clean release candidate and
judged against the owner's current targets. The report is generated, never hand-edited: it carries the
machine fingerprint and exact reproduction commands, a CI or an explicit n/a reason for every metric
cell, the measured resolution floor beside each ratio, the generated P0/P1 parity-completeness table,
and the operator re-run compared against the recorded intervals.

Target framing is D22/D23/D24, not the retired prediction: target 1 (no scenario slower than the
same-run Node baseline) was accepted as missed by the owner on 2026-12-31 (D24) at the recorded gap
(S3 short in all five quiet windows by 248-412 us, 7-11 % of p50; S7 window 2 at 0.981x
[0.962, 0.998], window 1 at 1.16x), targets 2 (S1 added overhead p50 <= 250 us) and 3 (cold start to
first served request <= 200 ms p50) were accepted unreachable on 2026-12-30 (D23). The original 100x
prediction appears only as history in the M1-M7 rows; it is not an acceptance target.

## Contract

1. **One clean release candidate.** `docs/perf/report.md` is rendered from one result set selected by
   commit: `bench report --commit <sha>` selects only rows whose `source.commit` matches and whose
   `source.dirty=false`, one row per required cell, with duplicate variants resolved deterministically,
   and legacy `run_kind` rows excluded. The required cells are the M1/M2 primary pass (S1-S7 at c=1
   and c=32), the M2(c) inter-event cells (S2, S4, S5, S6, S7 at c=1 with `--inter-event 5`), the M3
   saturation sweep (S1 at c=1,2,4,8,16,32,64,128,256,512 with `--queue-concurrency 512`), the M5
   steady window (S1 at c=32 with `--steady-seconds 60`), the M6 cold start and the M7 size row. A row
   is identified by its scenario, concurrency and the settings that name its variant, so a sweep or a
   steady row never stands in for a primary cell. The command fails closed on mixed commits, a dirty
   row, a missing required cell, or a broken parity table.
2. **Provenance and reproduction.** The report carries the machine fingerprint (RID, host, OS, logical
   cores, .NET, Node and Bun versions, per-row JSON fingerprints) and the exact reproduction command
   for every selected row, reconstructed from that row's own settings. Rendering is deterministic: no
   timestamps, no host paths, byte-identical on re-render.
3. **Interval or n/a, with the floor.** Every metric cell carries a 95 % CI `[lower, upper]` and its
   resolution-floor label, or says n/a with the reason (no interval for that metric in the row, deterministic size
   snapshot, single aggregate throughput window, single process-CPU sample, single RSS or GC counter
   snapshot, pipe-buffered GC source, insufficient samples). The writer emits every interval it
   reports (per-target latency/TTFB/event p50 and p99 and the TTFB ratio, 10,000 stratified resamples,
   seed 20260102) and the report reads those emitted intervals; it never bootstraps from raw arrays a
   schema v3 row does not carry, and a schema v2 row is read from its committed raw samples as before.
   No point estimate is dressed as a CI. The M2(c) cells
   render their event p99 intervals, the M3 table states each sweep cell's sustained requests per
   second with its error rate and requests per proxy CPU-second plus the max sustained cell under the
   0.1 % error rate, and the M5 table uses `rss.steady_bytes` (never the final snapshot) with the
   ghcp/runtime steady ratio.
4. **Equivalence.** `bench equivalence --scenario all` passes for S1-S7 on the same commit.
5. **Parity completeness.** A generated table from `docs/design/parity-matrix.md` (Markdig analyzer
   path, no regex scraping) lists every P0/P1 row with the accepted goal(s) that cover it;
   `bench parity-completeness --check` fails on a P0/P1 row with no goal, a goal id with no file, or a
   goal that is not `Done`. The matrix itself cites only existing goal ids.
6. **Operator re-run.** The headline ratios are fixed by construction: M1 is a non-stream cell's
   overhead p50 ratio `(runtime - direct) / (ghcp - direct)` and M2 is the same on SSE completion p50
   plus the TTFB p50 ratio, against Node and Bun, at c=1 and c=32 for S1-S7. The operator re-run is a
   second clean set rendered with `--rerun-commit <sha>`: it repeats exactly the 14 primary S1-S7
   c=1/c=32 cells, and those are the only cells a re-run set must carry (M2(c), M3, M5, cold start
   and size are not required there). The report compares it cell by cell against the main intervals
   and states both values when one falls outside. Numbers are never hand-edited.
7. **Coverage statement.** The report states the measured host coverage and that macOS is not covered
   while the tier-1 `osx-arm64` leg is paused (see the tracking note); no claim of a verified macOS
   artifact may be made from it.
8. **Failure control.** Outside-interval re-runs and parity or selection failures are reported, not
   suppressed; a follow-up goal investigates a real divergence.
9. **Out of scope.** Further optimization, new scenarios, and any change to product code. Evidence
   plan: the rendered report, the selected result JSON, the gate output, and the operator re-run
   comparison in the PR. **Mergeable alone:** yes. **Human gate:** final acceptance is the owner's
   review of the report; the agent ends at the verifiable handoff.

## Stages (one PR)

1. Contract refinement plus the harness logic and its self-tests (this commit): RC-set selection,
   per-cell CI/floor-or-n/a rendering, the parity-completeness generator and check command, the
   headline and re-run comparison, the targets/coverage/contract sections.
2. The release-candidate matrix on a quiet host at the PR head, then `bench report --commit <rc-sha>`
   committed together with the result JSON: the M1/M2 primary pass, the M2(c) inter-event pass, the M3
   sweep, the M5 steady window, `bench cold-start` and `bench size`.
3. The operator re-run from a second clean set, rendered with `--rerun-commit`, and the handoff.

`docs/perf/report.md` stays at its main-branch state until step 2: the 2026-12-28 reduced-window set
cannot satisfy the required cells (it has no M3 sweep, no M2(c) and no M5 steady row), so it is not a
report proof. The renderer is proven by the fixture self-tests instead, and step 2 regenerates the
file from the release-candidate set.

Ordering matters because `bench macro` names its file by date, short commit, host, scenario and
concurrency: the release-candidate pass runs at the clean candidate head and its rows are committed
as the set commit `<rc>`, the tree is clean again, and only then does the operator re-run run on that
set commit B (`source.commit = B`, distinct filenames). The report is rendered with
`--commit <rc> --rerun-commit <B>`: the main set is still selected by the candidate commit `<rc>`
and the re-run rows by B. Results are committed after each pass so progress survives.

## Done when

Mechanical, on one quiet host at the delivered head (`<rc>` is the release-candidate commit):

```text
dotnet fsi build.fsx -- bench parity-completeness --check
# exit 0; prints "PARITY-COMPLETENESS: <rows> P0/P1 rows, <goals> distinct goals, 0 finding(s)"
# a P0/P1 row without an accepted goal, a goal id without a file or a non-Done goal fails it

dotnet fsi build.fsx -- bench report --commit <rc>
# writes docs/perf/report.md; a second render of the same inputs is byte-identical (compare sha256)
# fails on mixed commits, a dirty row, a missing required cell or a parity finding

dotnet fsi build.fsx -- self-test --filter-prefix bench.
# all bench.* cases PASS, including bench.report-rc-rejects, bench.report-floor-limited,
# bench.parity-complete and bench.headline-rerun

dotnet fsi build.fsx -- bench equivalence --scenario all --no-publish
# S1-S7 still equivalent to ghc-proxy

dotnet fsi build.fsx -- gate --group all
# green, and CI green on the PR head
```

The staged commands for step 2 (duration estimates on the owner workstation; every result row must
land under `bench/results/` on `<rc>`):

```text
# M1/M2 primary: 14 cells
dotnet fsi build.fsx -- bench macro --scenario all --target direct,ghcp,node,bun --concurrency 1,32 \
    --duration 30 --warmup-seconds 10 --repetitions 5 --stamp-events --runtime-stats --trace-gc
# M2(c) inter-event 5: 5 cells
dotnet fsi build.fsx -- bench macro --scenario S2,S4,S5,S6,S7 --target direct,ghcp,node,bun \
    --concurrency 1 --duration 30 --warmup-seconds 10 --repetitions 5 --inter-event 5 \
    --stamp-events --queue-concurrency 32
# M3 saturation sweep: 10 cells (c=1,2,4,8,16,32,64,128,256,512)
dotnet fsi build.fsx -- bench macro --scenario S1 --target direct,ghcp,node,bun --sweep \
    --duration 30 --warmup-seconds 10 --repetitions 5 --queue-concurrency 512 --runtime-stats
# M5 steady window: 1 cell
dotnet fsi build.fsx -- bench macro --scenario S1 --target direct,ghcp,node,bun --concurrency 32 \
    --duration 30 --warmup-seconds 10 --repetitions 5 --steady-seconds 60 --queue-concurrency 32 \
    --label "M5 steady"
dotnet fsi build.fsx -- bench cold-start --target ghcp,node,bun --runs 20 --timeout 30 --phases
dotnet fsi build.fsx -- bench size
dotnet fsi build.fsx -- bench parity-completeness --check
dotnet fsi build.fsx -- bench report --commit <rc>
```

One macro cell is 5 repetitions × 4 targets × (10 s warmup + 30 s measured) = 13.3 min. The matrix is
14 primary + 5 M2(c) + 10 M3 + 1 M5 cells ≈ 6.7-6.8 hours (the M5 cell adds its 60 s steady window),
the cold start 3-5 minutes, the size row under a minute, and the report render 1-3 minutes including
its bootstrap intervals (plus about 2 minutes of FSI startup). The operator re-run repeats the 14-cell
primary pass once (3.1 hours) and renders with `--rerun-commit <rerun-sha>`; the whole run is about
10 hours on the host. A reduced 10 s / 5 s / 2-repetition pass over every variant is about an hour (30 macro cells)
and useful only to prove cell completeness before the headline run.

Pass conditions: the report contains no cell without an interval or an explicit n/a reason; the
selected set is one clean commit with every required cell; the parity table lists every P0/P1 row with
`Done` goals; the reproduction commands in the report reconstruct the selected rows; every headline
ratio in the re-run is inside its main interval, or the report states both values for each one outside
and names the follow-up.

## Out of scope

- Any tuning, default change, log-level change or product code.
- New benchmarks of Copilot behavior, new packages, new `bench/results` rows from profiling runs.
- Replacing 0022's headline matrix; profiling cells are diagnostic and never a ratio of record.
- A macOS claim while the tier-1 `osx-arm64` leg stays paused.
