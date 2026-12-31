# 0023 - Profiling pass first, then tuning against the owner's measured targets

Status: Done (2026-12-31 owner decision, item 78, design.md D24: target 1 is accepted as missed at its
measured gap - S3 missed all five quiet windows by 248-412 us (7-11 % of p50) and S7 missed window 2 at
0.981x [0.962, 0.998] - while targets 2 (S1 added overhead, below the fastest runtime's own floor on
this host) and 3 (cold start, bound by the remote editor-version probe) stay accepted unreachable per
D23. Phase A (profiling, PR #69) and phase B parts 1-4 landed; the last Done-when cell, the S1 c=32
throughput cell, re-ran on a probe-quiet host on 2026-12-31 at 3,774-3,907 requests/s against the
phase-A cell's 2,155 with 471.9-479.1 us CPU per request against 468, still below the same host's c=1
cells. Evidence frozen under 0023-performance-tuning)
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

**Progress (2026-12-30, phase-B part 2 PR).** Landed and measured: the S3/S6 request path answers the
marker/emptiness questions on raw bytes when the JSON string has no escape:
`AnthropicMessagesRequestFacts.ApplyMarker` and
`StartsWithCompactPrefix` skip materializing text, and `JsonRewriteNode.IsEmptyString` replaces the
decoding `IsNullOrEmpty` predicates (marker-emptied removal and its Responses arm, plus JS
falsiness/truthiness). Measured `bench micro --filter "*S3*" --job short`, HEAD `cd230242` ->
branch: `S3RequestValidate` 773.3 -> 361.0 us, 952.33 -> 384.56 KB, gen2 153.3 -> 0 per 1k;
`S3RequestThroughFullPlan` 1,357.8 -> 1,256.7 us, 517.71 -> 196.30 KB, gen2 76.2 -> 0;
`S3RewriteDocumentTotal` 944.7 -> 415.5 us, 1,789.95 -> 1,152.47 KB. End-to-end S3 c=1 moved
1,536,160 -> 620,085 B per request with gen2 47 -> 0 per 1k, GC pause 124,569 -> 9,738 ms/100k and
7,325 -> 5,164 us CPU per request; S6 2,049,727 -> 1,496,771 B and 8,540 -> 7,813 us.
Measured and reverted: a second editor-version overlap (delegate-read version, probe published on
resolution, awaited only before the bind). It sent the fallback `vscode/1.104.3` on the token
exchange before the probe resolved, contradicting the frozen Goal 0004b contract and its must-fail
case, needed a `drop-header` known-delta instead of a value normalization, and had no same-window
A/B gain (cold-start windows 204.74 ms p50 against Node 359.71 on a ~90 % loaded host, 271.60 vs
491.58 in another, 207.93 ms on the reverted build in the next window, against 207.05 ms for the
pre-change binary on a quieter window). Nothing of it is shipped.
Still open: the S1 250 us target (measured *below* the fastest runtime on this host: same-run Bun
pays 418.8 us of added overhead for the same hop, ghcp 446.6 us, Node 685.2 us), the cold-start total
(the remote probe is the floor; see below), the validator walk (200 KB) and the rewrite's array
materialization (200 KB), and S4 (no change preserves streaming latency).

Final same-run-profile status on this host (every measured window carried heavy unrelated CPU load;
direct S1 p50 293.8 us vs 213.9 us on the phase-B baseline window, so absolute numbers are not
comparable to the baseline): target 1 holds for S1 1.81x, S2 3.15x, S4 1.54x, S5 1.64x and S7 1.28x
(ghcp/Node overhead ratio, >1 = ghcp faster); S3 0.82x and S6 0.96x [0.93, 1.01] remain short, while
their process CPU per request is now at Node's level (S3 4,162 vs 4,036 us, S6 7,708 vs 4,948 us)
instead of the pre-change 1.95x S3 gap, and S3 gen2 fell from 47 to 1 per 1k requests. Target 3:
unmet and probe-bound: 207.05 ms p50 (12 runs, spawn -> accept 196.83) on the quieter baseline
window, 326-403 ms p50 on the loaded phase-B window; the remote PKGBUILD GET is awaited before the
bind because the first Copilot request must carry the resolved version, and the measured
remove-the-wait candidate was reverted (above). Target 2 is reported below the fastest runtime's own
floor on this host (Bun 418.8 us).

**Progress (2026-12-30, phase-B part 3 PR).** Landed and measured: the translated Responses
`instructions` value is joined from the source tokens instead of transcode-build-escape
(`ConversationText.TryGetJsEscapedContent` plus `CopilotResponsesRequestEncoder.TryWriteRawInstructions`;
non-canonical escape spellings, invalid UTF-8 and synthesized blocks keep the old path, and an
all-empty prompt still writes
`null`). Measured with `bench micro --filter "*S6*" --job short`, before -> after in one session:
`S6RequestEncodeOnly` 482.7 -> 155.4 us and 1,000,511 -> 208,841 B, `S6RequestTranslate` 575.1 ->
281.8 us and 1,042,369 -> 250,641 B, `S6RequestPipeline` 741.9 -> 350.0 us and 1,045,537 ->
253,632 B, gen2 per 1k operations 249 -> 56 on the encoder row. The end-to-end S6 c=1 cell follows the
allocation: 1,462,607 -> 673,090 B per request, gen2 77 -> 59 per 1k requests, GC pause 118,308 ->
9,691 ms per 100k, process CPU 6,978.7 -> 3,908.9 us per request, and the ghcp/Node p50 overhead
ratio 0.85x [0.84, 0.86] -> 1.02x [1.00, 1.04]. Three permanent attribution rows were added
(`S6RequestPlan`, `S6RequestRewrite`, `S6RequestPipeline`), and `ResponsesInstructionsTests` pins both
spellings plus the emptied-prompt `null`; `bench equivalence --scenario all` stays PASS (S1-S7).
A final-tree re-run of the same rows measures the encoder at 166.6 us / 208,839 B and the whole
request pipeline at 390.7 us / 253,631 B, and the S6 c=1 cell re-measures 3,798.4 us process CPU with
a ghcp/Node p50 ratio of 1.01x [1.00, 1.03] (allocations near-identical at 673,098 B).

**Review fix (2026-12-30, same PR).** The first landing accepted only escape-free tokens, so a real
multi-line system prompt (a `\n` escape every few dozen characters) still took the ~1 MB transcode
path; the S6 e2e cell and the BDN rows used the escape-free fixture and could not show it. The fast
path now accepts a token whose escapes are already in the JS escaper's spelling, rejects every other
spelling, and `S6RequestEncodeOnlyMultiline` is a permanent row.
`ResponsesInstructionsTests.MultiLineSystemPromptKeepsJsSpellingWithoutTranscoding` failed at
910,851 B per encode before the widening (threshold 300,000 B) and passes after; the same class also
pins `\/`, `\u0061`, uppercase hex, an escaped surrogate pair and an empty borrowed token. Two runs
(`bench micro --filter "*S6*" --job short`; a detached worktree at the first landing `88921856` with
the same benchmark file, then this tree): `S6RequestEncodeOnlyMultiline` 872.7 -> 201.2 us, 990,778
-> 208,834 B, gen2 248.0 -> 55.7 per 1k, against `S6RequestEncodeOnly` 260.3 -> 182.6 us / 208,859
-> 208,821 B. The two runs differ by ~1.4x on near-identical code (window drift), so only allocation
and the within-run ratios are comparable: the multi-line prompt cost 3.35x the escape-free one before
and 1.10x after, the remaining 19 us being the escape scan. The "S6 at Node parity" statement above
therefore covers the fixture prompt the e2e scenario sends; the allocation path now also covers a
real multi-line prompt at the same 208.8 KB per encode.

The joined system prompt is no longer the largest allocation in the S6 request; what remains on that path
is the 206 KB body copy of the plan's `phase` strip (`S6RequestRewrite` 103.9 us / 240 B) and the
encoder's final `ToArray`. Measured and not shipped: an op-family ablation of the S3 rewrite pass
(scratch JIT probe, not committed) shows `RemoveArrayElementsWhere` x4 ~990 us / ~129 KB and
`ProjectObject` x4 ~930 us dominating `S3RequestThroughFullPlan` (1,256.7 us / 196.3 KB), while the
copy with no ops at all is ~76 us; closing S3 therefore needs an element-preserving predicate and
projection pass rather than another named fast path, which is not in this PR. No candidate was
reverted for failing its measurement in this part: nothing else was implemented.

Final same-run window on this host (`bench profile --scenario all --target direct,ghcp,node,bun
--concurrency 1 --duration 10 --warmup-seconds 5 --repetitions 2 --label "phase B part 3 final"`,
direct S1 p50 240.2 us): target 1 holds for S1 1.47x [1.45, 1.48], S2 2.35x, S4 1.22x, S5 1.31x,
S6 1.02x [1.00, 1.04] and S7 1.24x (ghcp p50 over Node p50, >1 = ghcp faster), and **fails for S3
0.73x [0.72, 0.73]** (ghcp 4,106.0 us against Node 3,239.3; process CPU 3,889.0 against 3,444.4 and
619,993 B per request). Target 2: unmet at 501.1 us added overhead p50 (Node 735.1, Bun 676.1 in
the same window; Bun 418.8 and ghcp 446.6 on the quietest window this host produced), i.e. below the
fastest runtime's own floor for the same hop. Target 3: unmet and probe-bound, 301.79 ms p50
(spawn -> accept 289.82, accept -> first 200 11.96; Node 438.72, Bun 303.69) in this window against
207.05 ms on the quietest one; the remote PKGBUILD GET is still awaited before the listener binds
because the first Copilot request must carry the resolved editor version (0004b), and the measured
overlap candidate was reverted in part 2. S4 keeps its no-change decision (1.22x in this window).

**Progress (2026-12-30, phase-B part 4 PR).** Landed and measured: the streaming rewriter now proves, on
a container's own raw bytes, that no remaining op can change a byte inside it, and copies that container
from the source instead of re-emitting every frame the op paths pass through.
`JsonRewriteStream.SubtreeCannotChange` states one necessity condition per op family (a marker text or a
`\u` escape, the final segment's property name, `""`/`null`/an empty array for a marker-emptied element,
`"thinking"` for the placeholder filter, `"search_result"` for the flatten); `SetAtPath` keeps the walk
because it can insert. The same probe gates `Materialize`, so a removal predicate no longer copies an
element that cannot change, and the emptied-element fast path answers on the same test instead of
decoding. Measured with `bench micro --filter "*S3*" --job short`, base `1d7a94dd` and this branch in
one session on a ~100 % loaded host: `S3RequestThroughFullPlan` 1,358.3 -> 411.8 us and 196.30 ->
58.65 KB. The base row re-measured 1,188.8 us / 196.30 KB after the branch run, and the two untouched
rows (`S3RequestValidate`, `S3RewriteDocumentTotal`) moved 21-25 % in time between windows while their
allocation columns moved one pool bucket. Discounting that drift floor puts the rewrite at about
2.6x faster (3.3x against the re-run base window) and its allocation drop at exactly 137.65 KB
(196.30 -> 58.65, 70.1 %), which the drift does not touch; the tree path and the validation walk are
not affected by the change and keep their rows.

End-to-end S3 c=1 had no quiet window on this host during this lane, so the verdict rests on five
loaded windows, each with its own same-run Node: allocated bytes per request 619,993 ->
479,041-479,122 (stable in all five), and process CPU per request 3,332.1 / 3,683.9 / 3,700.7 /
4,384.7 / 4,693.3 against Node's 3,897.8 / 4,502.1 / 4,387.1 / 5,572.2 / 5,518.1, i.e. ghcp is now
*below* Node's CPU where part 3 measured it 13 % above (3,889.0 against 3,444.4). The added-overhead
p50 ratio, (Node p50 - direct) / (ghcp p50 - direct) with > 1 meaning ghcp is faster, is 1.00x
[0.98, 1.02] (direct p50 1,081.1 us), 1.14x [1.10, 1.17] (direct 1,354.6), 1.18x [1.13, 1.22]
(direct 1,382.0), 2.06x [1.90, 2.19] (direct 3,279.8) and 0.99x [0.93, 1.05] (direct 1,882.2); the
literal "ghcp p50 at most Node's" holds in three of the five windows and the other two sit on parity,
so target 1 for S3 is **at parity, not proven**, and the goal stays open.
`bench equivalence --scenario all` stays PASS for S1-S7 against Node and Bun; S1
(`S1RequestThroughFullPlan` 23.12 -> 22.60 us, 472 B in both) and S6 (rewrite 106.6 -> 92.5 us, every
allocation column within 40 B) show no regression.

**Owner acceptance (2026-12-30, item 78).** Targets 2 and 3 are accepted as unreachable at their
measured floors: target 2 is 446.6 us of added overhead on the quietest window (Bun pays 418.8 us for
the same hop) against the 250 us target, i.e. below the fastest runtime's own floor on this host, and
target 3 is 207.05 ms p50 (spawn -> accept 196.83 ms) bound by the remote PKGBUILD probe that frozen
Goal 0004b requires before the token exchange. Neither is tuned further; only target 1 stays open.

**Review fix (2026-12-30, PR #79 Opus review).** The review's P1 was a real kernel regression outside
the new probe: `ShouldRemoveArrayElement` answered a removal predicate on the element's *source*
bytes before the earlier ops in `[StartOp, opIndex)` were applied, so a `SetAtPath` (or a producer)
that wrote an empty string, `null`, an empty array, a marker or a `type: thinking` value could empty
an element that the stream then kept while the DOM removed it (stream == DOM is the kernel contract).
The raw pre-check now only answers when no earlier op reaching the element can introduce the token
the predicate scans for: a set is judged by the bytes it writes, a nested removal only counts where
the element's own token already decides the match, and a marker strip, a named-property removal, a
projection and a clamp never introduce one. When an earlier op can introduce it, the predicate is
answered on the applied bytes, written into a pooled buffer and copied out only if the element is
removed (a surviving element is emitted again by the array frame, so the decision needs no copy).
`MayContainProperty` also stopped building literal tokens from arbitrary ASCII: a name outside
`[A-Za-z0-9_-]` (a configured Responses parameter like `b/c`, spelled `b\/c` by the client) took a
false "not present" and silently skipped the removal; it now walks. Three permanent must-fail tests
pin both shapes (`MarkerEmptiedRemovalSeesAnEarlierSetInsideTheElement`,
`PlaceholderThinkingRemovalSeesAnEarlierSetInsideTheElement`,
`RemoveAtPathFindsAPropertyNameTheSourceSpellsWithASlashEscape`): each fails on the review head and
passes after the fix, and the whole `JsonStreamRewriterTests` class is 57/57. Cost, measured with
`bench micro --filter "*S3*" --job default` in adjacent windows on a quieter host, review head ->
fixed: `S3RequestThroughFullPlan` 288.7 -> 297.5 us (58.65 -> 55.83 KB), against untouched
`S3RequestValidate` 215.7 -> 228.5 us and `S3RewriteDocumentTotal` 263.3 -> 272.0 us, i.e. inside
the same 3-6 % window drift while allocating one pool bucket less. The guard costs nothing on the S1
request path either: a local probe over the same fixture measures 2,888 -> 3,560 B per request (the
pooled `JsonRewriteBuffer`/`Utf8JsonWriter` objects of the four predicate evaluations) and
`S1RequestPathAllocatesUnderFourKilobytes` stays green, where the first fix attempt (copying the
applied element) measured 4,136 B and failed it. Binding docs follow D23 below.

**Quiet-window target 1 measurement (2026-12-30).** The host was confirmed quiet by a bounded probe
rather than by inspection: 10 s windows sampled per-process CPU-time deltas (no sleeps between
rounds), and the bench started only from a window with 1.7-2.8 % total system CPU on 16 logical cores
and no process outside the probe above 2.5 % of a core. The probe gates the start of a run, not the
run itself, and window 2 measured higher than window 1 on the same scenarios (S5 `direct` p50
1,664.3 -> 2,619.4 us; S7 below). Two full windows ran on `bb4678ae` with the published binary set
(0 IL warnings) and direct S1 p50 209.5 us / 219.3 us, i.e. the 240.2 us band of
the quiet part-3 window; three S3-only windows ran in the same band (direct p50 893.8 / 924.2 /
953.9 us). The ratio column is Node's added overhead over `direct` divided by ghcp's (> 1 = ghcp
faster):

| Scenario | window 1: ghcp / Node p50 | ratio | window 2: ghcp / Node p50 | ratio |
|---|---|---|---|---|
| S1 | 671.0 / 798.5 us | 1.28x [1.27, 1.28] | 746.1 / 864.3 us | 1.22x [1.22, 1.23] |
| S2 | 2,153.7 / 3,715.7 us | 2.21x [2.20, 2.21] | 2,170.3 / 3,711.8 us | 2.17x [2.16, 2.18] |
| S3 | 3,716.1 / 3,371.5 us | 0.87x [0.86, 0.88] | 3,619.6 / 3,371.4 us | 0.91x [0.90, 0.91] |
| S4 | 4,255.6 / 6,887.0 us | 1.93x [1.89, 1.98] | 4,094.8 / 5,281.8 us | 1.44x [1.43, 1.45] |
| S5 | 5,390.7 / 6,492.2 us | 1.30x [1.27, 1.32] | 8,271.0 / 13,949.1 us | 2.00x [1.88, 2.13] |
| S6 | 3,881.3 / 4,285.3 us | 1.15x [1.13, 1.17] | 4,014.4 / 4,255.4 us | 1.09x [1.07, 1.12] |
| S7 | 1,300.6 / 1,461.0 us | 1.16x [1.16, 1.17] | 1,740.1 / 1,713.8 us | 0.981x [0.962, 0.998] |

Target 1 is **unmet on a quiet host, for S3 in all five windows and for S7 in the second one**. The
literal "ghcp p50 at most Node's" holds for six of seven scenarios in the first window (S7 1.16x) and
for five of seven in the second, where S7 measures 26 us slower at 0.981x [0.962, 0.998] - an
interval wholly below 1.0, so the table's earlier "0.98x [0.96, 1.00]" was rounding - on a window
that also moved its own baseline: direct S7 311.0 -> 352.4 us and ghcp 1,300.6 -> 1,740.1 us (+34 %)
between the two windows. Whether that cell is in-run noise or a real regression is the owner's call;
the Done-when is literal, so this record counts it as a failure. S3 stays short in every quiet
window measured: 0.85x [0.85, 0.86], 0.87x [0.87, 0.88], 0.89x [0.88, 0.90] in the three S3-only
windows and 0.87x / 0.91x in the two full ones, 248-412 us (7-11 %) of ghcp p50.
ghcp's total process CPU per request is below Node's in all five quiet windows (3,373.8-3,596.6 us
against 3,571.6-3,683.9 us) at a flat 476.1-476.2 KB allocated per request and at most one gen2
collection per 1k requests, where part 3 measured 619,993 B and 13 % above Node's CPU; it cannot
overlap that CPU the way Node does, since ghcp's p50 is 92.6-96.9 % of its own per-request CPU
across the five windows while Node's p50 is 103.6-109.9 % of a larger, multi-threaded CPU - the
explanation consistent with both shares (a request that one thread serves cannot hide its CPU under
its own latency). Matching Node's p50 therefore needs less CPU than Node spends: about 250-410 us
for the measured five-window shortfall (about 350 us on the median window), which the phase-B
allocation attribution suggests sits in the ~200 KB validation walk and the rewrite's remaining
materialization - an attribution in bytes, not a measured CPU split; the unshipped path is a
streaming validator, one parse instead of parse plus validate. Next to Node, Bun remains the
faster runtime on this scenario (2,660.2 / 2,661.9 us, ghcp/Bun 0.61-0.64x). Reproduction:

```text
dotnet fsi build.fsx -- bench profile --scenario S3 --target direct,ghcp,node,bun --concurrency 1 \
    --duration 10 --warmup-seconds 5 --repetitions 2 --label "<say which window>" --no-publish
dotnet fsi build.fsx -- bench profile --scenario all --target direct,ghcp,node,bun --concurrency 1 \
    --duration 10 --warmup-seconds 5 --repetitions 2 --label "<say which window>" --no-publish
```

Every request count is at or above the harness minimum (20 per cell): ghcp/Node 3,398-3,539 for S3,
2,867-3,230 for S6 and 987-28,241 elsewhere in the full windows, 85,158 at most in any target once
`direct` and Bun are counted, and no cell reported an error.
`bench equivalence --scenario all --no-publish` stays PASS for S1-S7 against Node and Bun on the same
tree. The remaining Done-when cells close below: the c=32 throughput cell was re-run in the closing PR
(2026-12-31) and the cold-start command stays STUCK by D23.

**Closure (2026-12-31, owner decision item 78, design.md D24).** The owner chose Option A for target 1:
accepted as missed, with the gap recorded rather than tuned further. Target 1 fails on S3 in all five
quiet windows - 248-412 us, 7-11 % of p50 (ghcp p50 3,619.6-3,755.1 us against Node 3,278.4-3,449.1) -
and on S7 in the second full window (1,740.1 against 1,713.75 us, 0.981x [0.962, 0.998], 26 us slower
on a window whose own baseline moved); S7 passes the first window at 1.16x, and the other five
scenarios pass both. ghcp's total process CPU per request is below Node's on S3 in every one of those
windows, so what remains is the single-threaded p50 shape (92.6-96.9 % of its own CPU against Node's
103.6-109.9 %), not untuned CPU volume: closing S3 would need roughly 250-410 us less request CPU, and
the unshipped path for a later goal is the streaming validator (one parse instead of
parse-then-validate). Targets 2 (S1 added overhead <= 250 us) and 3 (cold start <= 200 ms) stay
accepted unreachable at their measured floors (D23). Nothing further is tuned for 0023.

**c=32 Done-when cell (2026-12-31).** Ran the contracted command - `bench profile --scenario S1
--target direct,ghcp --concurrency 32 --duration 10 --warmup-seconds 5 --repetitions 2 --label
"phase B c=32"` - on `4747fdcf` with the published binary set (0 IL warnings); window 2 adds `node` to
`--target` for the same-run baseline, window 3 is the literal command. Each run was gated by the
bounded quiet probe (10 s per-process CPU-time deltas, no sleeps between rounds; qualifying windows at
2.7-3.2 % total system CPU on 16 logical cores, no process above 30 % of a core, and no compiler,
build or test process running). Two clean windows:

| Window | ghcp requests | req/s | CPU/req | alloc/req | gen2/1k | ghcp p50 | direct p50 |
|---|---|---|---|---|---|---|---|
| 2 (with Node same-run) | 78,137 | 3,906.9 | 479.1 us | 26,442 B | 1 | 4,700.2 us | 771.8 us |
| 3 | 75,487 | 3,774.4 | 471.9 us | 26,462 B | 1 | 4,766.5 us | 754.1 us |

The phase-A c=32 cell (PR #69's report, 10 s) was 2,155 requests/s at 32 connections with 468 us CPU per
request and `direct` at 5,434; the phase-B part 1 cell that backed the activity-store change (PR #73,
5 s, Node 989 us in the same cell) was 2,457 requests/s at 445 us. The cell therefore improves on the
throughput the Done-when names: +81.3 % and +75.1 % (+1,752 and +1,619 requests/s) over the phase-A cell
in windows 2 and 3, and +59.0 % and +53.6 % (+1,450 and +1,317) over the post-store-change cell, with
CPU per request +2.4 % and +0.8 % above phase A's 468 us (+7.7 % and +6.1 % above the post-store
445 us) and still below the same host's c=1 cells (521.7 / 554.3 us on the 2026-12-30 quiet windows), so
the shared-monitor convoy the activity-store change removed has not returned; same-run Node measured
756.9 us CPU per request at 1,552.3 requests/s in window 2. A first window taken while the probe was
still sampling the host is excluded from this record (3,432.1 requests/s, 504.9 us CPU per request).

## Phase B Done when

Mechanical, in the phase-B PR, all on one quiet host and one same-run baseline:

```text
dotnet fsi build.fsx -- bench profile --scenario all --target direct,ghcp,node,bun --concurrency 1 \
    --duration 10 --warmup-seconds 5 --repetitions 2 --label "phase B quiet" --no-publish
# every scenario cell: ghcp p50 <= node p50
# RUN TWICE 2026-12-30 (labels "phase B quiet full window 1|2 (bb4678ae)"): S1, S2, S4, S5 and S6
# pass in both windows; S7 passes in the first (1.16x) and fails the literal condition in the second
# (0.981x [0.962, 0.998]) on a window whose own baseline moved; S3 fails in both full windows and in
# all three S3-only ones (0.85x-0.91x, 248-412 us).
# TARGET 1 ACCEPTED AS MISSED 2026-12-31 (owner decision, item 78, design.md D24) at that recorded
# gap; see the quiet-window measurement and the closure above for the numbers and the floor.
# STUCK 2026-12-30 (owner decision, item 78, design.md D23): "S1 overhead_p50 <= 250 us" is
# accepted unreachable at its measured floor (446.6 us against Bun's own 418.8 us for the hop)
# and is no longer a Done-when condition.

dotnet fsi build.fsx -- bench profile --scenario S1 --target direct,ghcp --concurrency 32 \
    --duration 10 --warmup-seconds 5 --repetitions 2 --label "phase B c=32" --no-publish
# the c=32 throughput cell improves over the phase-A c=32 cell (activity-store contention)
# RUN 2026-12-31 on a probe-quiet host: 3,906.9 and 3,774.4 requests/s against the phase-A cell's
# 2,155 (+81.3 % and +75.1 %) and the post-store-change cell's 2,457 (+59.0 % and +53.6 %), 479.1
# and 471.9 us CPU per request against phase A's 468 (+2.4 % and +0.8 %) and still below the same
# host's c=1 cells at 521.7 / 554.3 us; full table in "c=32 Done-when cell" above.

dotnet fsi build.fsx -- bench cold-start --target ghcp,node,bun --runs 20 --timeout 30 --phases --no-publish
# STUCK 2026-12-30 (owner decision, item 78, design.md D23): "ghcp p50 spawn -> first 200 <= 200 ms"
# is accepted unreachable at its measured floor (207.05 ms p50, probe-bound) and is no longer a
# Done-when condition.

dotnet fsi build.fsx -- bench equivalence --scenario all   # S1-S7 still equivalent
dotnet fsi build.fsx -- bench micro --filter "*RequestActivityStoreBenchmarks*" --job short  # rows run
dotnet fsi build.fsx -- gate --group all                   # green
```

Every remaining row is resolved: the throughput cell improved as measured above, `bench equivalence`
stays PASS for S1-S7, the activity-store micro rows cover unchanged code, and `gate --group all` is
green in the closing PR's CI. Target 1 is accepted as missed (D24) and targets 2 and 3 keep their
measured floors as the record (D23), so the goal closes `Done`.

## Out of scope

- Any tuning, default change, log-level change or product code in phase A.
- New benchmarks of Copilot behavior, new packages, new `bench/results` rows from profiling runs.
- Replacing 0022's headline matrix; profiling cells are diagnostic and never a ratio of record.

## Size

Phase A: ~7 h (band 6-9 h): `BenchProfile` command + `--phases` (+~5 h), the measured pass on the
headline host with ablations and component micro cases (+~2 h), report and docs (+~1 h). One PR with
one Opus review per the standing policy.
