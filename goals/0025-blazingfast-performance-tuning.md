# 0025 - Performance tuning round: measure first, then one measured change per PR

Status: Ready (2027-01-01 owner decision, design.md D25; execution waits for the Goal 0024 baseline
matrix run to finish)
Activation: full contract below.
Prerequisite: **0023** Done. No lane starts a local build, test or benchmark before the Goal 0024
baseline matrix run has finished. This goal does not depend on Goal 0024 being accepted.
Its closing report refresh uses Goal 0024's report harness (PR #89): that harness must be on main or
carried by the closing PR, and Goal 0024's owner gate is unchanged.
Design: [performance](../docs/design/performance.md) (binding: fairness rules, statistics, commands),
[canonical-ir](../docs/design/canonical-ir.md), [parity-matrix](../docs/design/parity-matrix.md),
[harness-and-ci](../docs/design/harness-and-ci.md), [design.md](../docs/design.md) D22-D28.

## Purpose

Re-attempt the targets Goal 0023 missed. The inspected candidates are estimated to cover only
80-200 us of the latest observed 408 us S3 gap, so the round measures before it changes product code.
Lane 0 then measured the before-baseline S3 gap at 283 us (ghcp 3,540.7 us vs Node 3,257.8 us) and
attributed 18 % of S3 CPU (about 577 us) to the request rewrite and about 156 KB of S7 allocation to
the subagent-marker rewrite. On 2027-01-01 the owner added C7 for the request rewrite and extended
C3 to cover the marker rewrite.

## One goal, several PRs (owner exception)

The owner opened one goal for the whole round (D25). This is an explicit exception to "one goal = one
PR": Lane 0 and every implementation lane land as their own PR, and one closing PR delivers the goal.
The lanes are Lane 0, C1, C7, C4 with M1 (one PR, as the owner ordered it), C3, C2, C5, C6, C8a,
C8b, C8c, C8d1, C8d2, C8e, G1, N1 and N3. The transcoding audit (TA) is its own PR, and so is G1, whose
dispatch the owner approved.

- Lane and candidate PRs write `goal 0025` in lower case after the type
  (for example `perf: goal 0025 messages validator valid path (#N)`).
- Only the closing PR uses `Goal 0025`, sets `Status:` and the goal-table cell to `Done`, and appends
  the stem to `.harness/evidence-frozen.txt`.
- One PR per lane. At most 5 lanes run in parallel.
- Each PR gets an independent Opus review at high effort, at most 2 rounds, and merges only with CI
  green and 0 open P0/P1.

## Baseline and sequencing (binding)

1. **Before baseline.** The Goal 0024 matrix that was running on 2027-01-01, called the
   **before-baseline** below. `<base>` is the commit named in its results. While it runs, no local
   build, test, benchmark, gate, publish or other CPU-heavy process runs on the benchmark host.
2. **Lane 0** runs first and merges first. No product code is changed before its report.
3. **Implementation.** C1 starts first. C7 starts in parallel as soon as this amendment and Lane 0
   merge. Merge/start order: C1, C7, C4 with M1 (starts after C1 and C7 have merged or been
   dropped), C3 (its S7 profile is Lane 0's), C2 (riskiest, last of C1-C7; C8 follows it).
   Lanes may be developed in parallel subject to shared files; only one benchmark measurement runs
   on the host at a time; a lane that shares a benchmark row or a kernel file with an earlier one
   rebases on it and re-measures.
4. **G1** is dispatched now as its own lane and merges before any C8 piece starts.
5. **N1** is the first new candidate after G1. It should merge before C8a, because both change the
   Messages facts and decoder; if C8a goes first, N1 rebases on it and re-measures.
6. **C8** is split into six pieces, each its own PR. C8a goes first: it starts after C1, C7, C4 with
   M1, C3 and C2 have merged or been dropped, and it delivers the shared probe. Once C8a merges,
   C8b, C8c and C8e may run in parallel. C8d1 follows C8c, and C8d2 follows C8d1. Each piece rebases
   on the earlier lanes and re-measures. 7. **N3** starts after every C8 piece has merged or been
   dropped. 8. **C5** runs after every C8 piece has merged or been dropped. It is not part of
   `<base>`, so the before-baseline stays free of it. 9. **C6** changes no product code and may run
   at any point after the before-baseline. 10. **Report refresh.** After the last tuning PR merges,
   the Goal 0024 matrix procedure is run on the final code (C5 included if kept): full four-target
   main matrix, operator re-run, cold-start with `--phases`, and size. `docs/perf/report.md` is
   regenerated on that final code with `bench report --commit <final> --rerun-commit <B>` (never
   hand-edited), including its measurement-scope statement, before this goal closes. Goal 0024's
   owner gate is unchanged.

## Targets

Reference values come from a 2026-12-31 window of unknown host load on product code identical to the
contract base `b144be33`. They rank the work; they are not the before-baseline. "Ratio" is Node's added
overhead p50 over `direct` divided by ghcp's (> 1 = ghcp faster).

Primary condition for every scenario: **ghcp end-to-end p50 <= same-run Node p50**, c=1, quiet host.

| Scenario | Reference ratio | Reference allocation | Primary target | Secondary target | Candidates |
|---|---|---|---|---|---|
| S1 | 1.308 | 26.5 KB | ghcp p50 <= Node p50 | none | C4, C5 |
| S2 | 3.049 | 25 KB | ghcp p50 <= Node p50 | none | C5 |
| S3 | 0.861 (ghcp 3,976.8 us, Node 3,568.6 us) | 476 KB | ghcp p50 <= Node p50 (Goal 0023 missed by 7-11 %) | none | C1, C4, M1, C5, C7, C8a |
| S4 | 1.435 | 486-487 KB | ghcp p50 <= Node p50 | none | C1, C4, M1, C7 |
| S5 | 4.79 | 977,633 B; 110 gen2 per 1k | ghcp p50 <= Node p50 | <= 600,000 B per request; gen2 per 1k at least 35 % below the before-baseline | C1, C2, C4, M1, C7 |
| S6 | 0.976 | 673 KB; 59 gen2 per 1k | ghcp p50 <= Node p50 | <= 500,000 B per request; gen2 per 1k at least 35 % below the before-baseline | C1, C2, C4, M1, C7 |
| S7 | 1.162 | 462,752 B for a 20 KB request | ghcp p50 <= Node p50 | <= 300,000 B per request | C3, C4, M1, C7, C8b, C8c |

The gen2 targets compare with the before-baseline c=1 cells of the same scenario; if that result has no
gen2 count, with the Lane 0 profile of `<base>`. The S6 allocation limit has little margin (C2's
estimated 206 KB leaves about 467 KB). The S7 limit depends on the subagent-marker rewrite (C7 or
C3): without it, expect S7 unmet.

The C8 pieces are cross-cutting: the regression rule covers every JSON scenario for each of them. C8a
carries the S3 allocation and S3 p50 targets in its section. C8b and C8c count toward the S7 targets
above and report the S7 numbers at their heads.

C8a's three targets are reported met or unmet in the closing target table: `S3RequestParse` allocation
at least 35 % below the C8a base, `S3` end-to-end allocation at least 20 % below it, and `S3` ghcp p50
<= same-run Node p50.

Overall targets:

- **Cold start** to first served request p50 <= 200 ms, 20 runs. C6 only corrects wording and adds
  temporary timing marks.
- **S1 added overhead p50 <= 250 us** stays accepted as missed (D23). It is not reopened unless
  profiling finds something large; such a finding goes to the owner, who decides.

Each target is reported **met** or **unmet** at the end, with its numbers. A target is never restated,
and an unmet target is not reclassified without an owner decision.

## Scope

Lane 0, candidates C1-C7, C8a-C8e (C8d as C8d1 and C8d2), M1, N1 and N3 below, the transcoding audit
and guard (TA, G1), and the closing PR. M1 ships inside the C4 lane. N5, N7 and N8 are recorded and
not scheduled.

Non-goals:

- x86-64-v3 or any other instruction-set change. It needs explicit owner approval and is not in this
  round. No shipped build and no benchmark number uses `IlcInstructionSet=native`.
- A streaming validator replacing parse-then-validate, except the A-to-A probe that D26 requires,
  delivered by C8a-C8e.
- Inline patch execution in the translated encoders and a pooled translated body buffer beyond C2
  (the review's finding 6). Owner decision (item 78): out of scope. The rule that one patch list runs
  in one place stays, and the S6 gap of 2-3 % against Node is accepted for now.
- Redesigning the rewrite engine's materialize-and-reparse steps (the review's finding 4); it is
  deferred and revisited with the C7 measurements.
- Replacing System.Text.Json as the JSON library. No new package without owner approval.
- Certificate validation changes, editor-version probe reordering (frozen Goal 0004b contract).
- GC knobs, logging provider removal, `RequestActivity` changes, SSE flush batching.
- Changes to Goal 0024 files other than the closing PR's final-code report refresh: the rerun result
  rows under `bench/results/` (including its cold-start and size rows), `docs/perf/report.md`, and
  the report renderer prose/format (for example `.harness/BenchReportProse.fs`) needed to state the
  final-code scope. Goal 0024's owner gate is unchanged.

## Common rules for every candidate

**A-to-A carries no intermediate layer (owner decision, design.md D26).** The canonical IR and any
other intermediate representation exist only for A-to-B translation between different wire formats.
An A-to-A request (same wire in and out) does only this: an allocation-free validation probe over the
original bytes, facts that decide which patches apply, and then either the original bytes forwarded
unchanged or one splice pass that edits only the patched ranges. The object tree may be built only
lazily, to produce the 400 body of an invalid request. C8a-C8e deliver and prove this; no candidate
adds an intermediate layer to an A-to-A path. Carve-out: same-wire Responses emulator requests are
translated today and use `facts.Root` and `JsonNode`; a C8 piece stops and reports before changing that
classification. Routes outside C8a-C8e are recorded exceptions (canonical-ir.md section 5).

**UTF-8 bytes from socket to socket (owner decision, design.md D27).** Every transcoding is a cost:
UTF-8 bytes to a UTF-16 `string`, UTF-16 back to UTF-8, and decoding JSON escapes. Convert only where
the destination truly requires UTF-16: an API that takes `string` and has no byte overload, or error
bodies and logs built off the success path.

**UTF-8 spans, no strings on hot paths (owner guidance).** Applies to C1, C3, C7, C8a-C8e, N1 and
N3. The data is UTF-8: use `ReadOnlySpan<byte>`/`ReadOnlyMemory<byte>` slices of the request buffer
(not `ReadOnlyMemory<char>`) instead of `string` objects on hot paths. Compare with
`ValueTextEquals` or `SequenceEqual` against `u8` literals, search with `IndexOf` on bytes, and
decode to `string` only where a string must leave the hot path (error bodies, logs). Property names,
marker checks, model names and type discriminators must never allocate a string on the success path.
Each affected lane's PR body shows the string allocation count per request before and after.

**String counts.** Count with test-only deterministic instrumentation over the measured stage where
possible, with no production hook. Where exact per-type counts cannot be had under AOT, report
allocation bytes (G1 is the authority) and sampled string counts marked as sampled. This applies to the
evidence of C1, C3, C7 and C8a-C8e; a C1 or C7 PR already in flight adds before and after counts where
it changes a hot path.

**Quiet host.** Before each end-to-end or BenchmarkDotNet window, a bounded probe (10 s per-process
CPU-time deltas) shows total CPU at most 5 %, no other process above 30 % of one core, and no compiler,
build, test or benchmark process. The PR body records the probe result.

**Base, branch, base.** Every benchmark row, `bench profile` scenario and cold-start figure is measured
in one session as base (B1), branch (A), base again (B2). The base is a detached worktree at the lane's
base head. A benchmark row that does not exist there is measured in that worktree carrying the same
benchmark file as the branch (the performance.md phase B procedure).

**Keep-or-drop.** Rows carry `[MemoryDiagnoser]` time and allocated bytes. A gain is measured when
either:

- allocation: A <= min(B1, B2) x 0.95, or
- time: A <= min(B1, B2) x 0.95 and min(B1, B2) - A > |B1 - B2|.

A change without a measured gain is dropped, and the PR records the numbers instead of the change.

**Regression.** For every other row, and for each scenario's ghcp p50 and CPU per request (and cold
start where measured), a regression is A > max(B1, B2) x 1.05 and A - max(B1, B2) > |B1 - B2|. A lane
with a regression does not merge.

**Allocation must-fail.** Where a candidate names an allocation test, let `base` and `branch` be the
values that test measures. Its limit is `min((base + branch) / 2, base x 0.95)` and must be at least
`branch`, so it follows the measured reduction instead of a fixed margin. The limit holds under both
`test` (JIT) and `test --aot`: it is below the base value and at or above the branch value in each. The
test fails on the base head and passes on the branch; the PR body records all values. A change kept for
a time gain alone (allocation reduced by less than 5 %) has no allocation test; its must-fail is the
keep-or-drop record itself: B2 judged against B1 with the same time rule reports no gain, A does.

**Native AOT.** `bench micro --aot` fails before the run with `NU1004` (Goal 0023), so AOT benchmark
evidence comes from `bench profile` on the published AOT binaries. BenchmarkDotNet rows are JIT.

**Files.** Temporary files and result JSON go under `$TEMP` (on a Dev Drive where the host has one).
`bench cold-start` and `bench size` have no `--json` option and always write a tracked
`bench/results/*.json`; delete those files and never commit them. No sleeps in tests or harness code.
No benchmark-specific product path, no committed result dumps.
Exception: the closing PR's final-code Goal 0024 report refresh commits its rerun `bench/results/*.json`
rows (including its cold-start and size rows) as Goal 0024 requires.

**Filtered tests.** A `test --filter` named by a candidate runs at least as many tests as at the base
head; the PR body states both counts.

**Verification commands** (every product PR; to be run after the before-baseline finishes):

```text
dotnet fsi build.fsx -- test                       # exit 0
dotnet fsi build.fsx -- test --aot                 # exit 0; total and passed equal to JIT
dotnet fsi build.fsx -- publish                    # exit 0; 0 IL2xxx/IL3xxx warnings
dotnet fsi build.fsx -- bench equivalence --scenario all        # PASS for S1-S7
dotnet fsi build.fsx -- bench micro --filter "<candidate rows>" --job default   # B1, A, B2
# B1 in the base worktree, A on the branch, B2 in the base worktree again (B2 may add --no-publish)
dotnet fsi build.fsx -- bench profile --scenario all --target direct,ghcp,node,bun --concurrency 1 \
    --duration 10 --warmup-seconds 5 --repetitions 2 --label "goal 0025 <candidate> <B1|A|B2>" \
    --json "<path under TEMP>"                     # "BENCH-PROFILE: PASS", no cell errors
dotnet fsi build.fsx -- gate --group all           # exit 0
```

## Lane 0 - measurement (no product change)

Contents:

1. Every new benchmark row the round needs, in `bench/Ghcp.Benchmarks`, so that later lanes find it on
   their base head:
   - `S3RequestParse` (the syntax parse alone) and `S3SchemaValidate` (`ValidateSchema` on a tree
     parsed in global setup). Setup throws when the parse or the validation of the fixture fails, and
     checks that validation leaves the tree unchanged. If it does not, the row parses per operation,
     the walk is reported as that row minus `S3RequestParse`, and the 5 % check below is not evidence.
   - S7 stage rows `S7RequestValidate`, `S7RequestScan`, `S7RequestPlan` and `S7RequestRewrite`.
   - `RequestLeaseRead200KB` (`RequestBufferLease.ReadAsync` of a 200 KB body).
2. Profiles of `<base>`: `bench profile --scenario all` on the AOT binaries (S5 and S6 allocation and
   gen2 included), and for S3 and S7 method-level attribution:
   - CPU: the sampling procedure in performance.md "Profiling pass";
   - allocation: an EventPipe session on the framework-dependent JIT build with provider
     `Microsoft-Windows-DotNETRuntime`, keyword GC (`0x1`), level Verbose, collecting
     `GC/AllocationTick` events with stacks, bytes attributed to the first `Ghcp.*` frame, shares
     scaled to the AOT allocated bytes per request from `bench profile`; stage rows are the cross-check.

   Unattributed time and bytes are reported as residual.

Done when:

```text
git diff --stat <base> HEAD -- src tools           # empty
dotnet fsi build.fsx -- bench micro --filter "*S3RequestParse*" --job default      # BENCH-MICRO: PASS
dotnet fsi build.fsx -- bench micro --filter "*S3SchemaValidate*" --job default    # BENCH-MICRO: PASS
dotnet fsi build.fsx -- bench micro --filter "*S3RequestValidate*" --job default   # BENCH-MICRO: PASS
# allocated(S3RequestParse) + allocated(S3SchemaValidate) is within 5 % of allocated(S3RequestValidate)
dotnet fsi build.fsx -- bench micro --filter "*S7Request*" --job default           # BENCH-MICRO: PASS, 4 rows
dotnet fsi build.fsx -- bench micro --filter "*RequestLeaseRead200KB*" --job default   # BENCH-MICRO: PASS
dotnet fsi build.fsx -- bench profile --scenario all --target direct,ghcp,node,bun --concurrency 1 \
    --duration 10 --warmup-seconds 5 --repetitions 2 --label "goal 0025 before-baseline" --json "<path under TEMP>"
# "BENCH-PROFILE: PASS"
```

The PR body holds, for S3 and S7, ranked CPU and allocation tables with code locations, the parse/walk
split, and for each of C1, C3, C4 and M1 the measured cost it can remove.

Must-fail: on the base head, `bench micro --filter "*S3SchemaValidate*" --job dry` exits non-zero with
`0 cases matched filter`. Control: rows whose parse-plus-walk allocation misses the 5 % bound do not
measure the split, and Lane 0 is not done.

## C1 - Messages validator: allocation-free, fail-fast valid path (S3-S6)

Contents: in `AnthropicMessagesProtocol`, a valid request no longer builds paths, closures, issue lists
or messages that are then discarded. Preferred shape: a fail-fast probe with a counting issue sink, and
the existing code rerun unchanged for the error body when the probe fails. Accept/reject stays
zod-parity and every 400 body stays byte-identical, including the `ValidateRoot` `Aborted` gate, the
`tool_choice.name` cross-check, and issue order, deduplication and truncation.

Done when (plus the common commands):

- A differential test over the Messages fixtures, the request corpus and the validator boundary cases:
  the new path accepts exactly when the previous validator accepts, in both `Normal` and
  `CountTokens` modes and with `acceptToolReference` on and off, and every rejected input yields the
  same error bytes. Its case count is stated and is greater than 0 for each of accept and reject.
- A schema-walk allocation test on a valid multi-turn request with `tool_use`, `tool_result` and
  `thinking` blocks, with the allocation must-fail limit.
- `S3SchemaValidate` and `S3RequestValidate` show a measured gain.
- `test --filter "/*/*/AnthropicMessagesRequestValidator*/*"` and
  `test --filter "/*/*/ValidatorBoundary*/*"` exit 0.

Must-fail: the common allocation rule. Control: planting a probe that accepts one
invalid branch (for example skipping the `tool_choice.name` check) turns the differential test red.

## C7 - S3 request rewrite (S3)

Starts in parallel with C1 as soon as this amendment and Lane 0 merge. Lane 0 attributes 18 % of S3
CPU (about 577 us per request) to `JsonStreamRewriter.RewriteInto` and about 58 KB of S3 allocation
to the same rewrite (mostly marker-string rewriting). Owner decision 2027-01-01: C1, C4 and M1
alone cannot close the before-baseline 283 us S3 gap, so C7 owns this cost.

Contents: reduce the cost of the S3 request rewrite path (`JsonStreamRewriter.RewriteInto` and the
marker/string rewrite work it performs) without changing output. The rewritten S3 body, its header
map, JSON escape and duplicate-key semantics, and error bytes stay byte-identical. This lane may
share `JsonRewriteStream`/`JsonWireString`/`SubagentMarkerText` with C3's extended marker rewrite;
whichever merges first owns the shared change and the later lane rebases and re-measures. The lane
that first changes marker-rewrite code carries the marker byte-equality test, its control and the
four marker/rewrite filters below.

Done when (plus the common commands):

- `S3RequestThroughFullPlan` shows a measured gain under the keep-or-drop rule, and
  `S3RequestValidate` does not regress.
- A committed byte-equality test compares the rewritten S3 request output against bytes captured
  from the base head (or the old path kept as a test reference) for the S3 fixture, including
  subagent-marker and escaped-string cases. `bench equivalence --scenario all` remains the semantic
  check against Node and passes; it is not the byte-level proof.
- Marker rewriting stays byte-identical: existing marker tests pass, and the byte-equality test
  covers marker text that is present, absent, repeated or escaped and newline collapse.
- If allocation is reduced by at least 5 % on `S3RequestThroughFullPlan`, an allocation test on the
  rewrite path uses the allocation must-fail limit. If the gain is time-only, the must-fail is the
  keep-or-drop record required by the common rule.
- Scenario target (S3): at the lane head rebased on current implementation main after C1 (if C1 is
  still open, rebase on the latest main and say so), measure the quiet-host `bench profile` S3 cell
  B1/A/B2 against the lane's pre-C7 base head. Record `ghcp p50 <= same-run Node p50` as met or
  unmet at the C7 head; the target is judged at closing over both final windows. C7 merges on its
  measured gain and no regression (or drops if it has none); an S3 gap still open at the C7 head
  does not block C4 with M1.
- `test --filter "/*/*/JsonStreamRewriterTests/*"`,
  `test --filter "/*/*/MessagesSubagentMarkerTests/*"`,
  `test --filter "/*/*/ResponsesMarkerStripTests/*"` and
  `test --filter "/*/*/SubagentMarkerTests/*"` exit 0.

Must-fail: the common allocation rule or time-only keep-or-drop record. Control: planting a rewrite
that changes one output byte (for example drops a marker or alters an escaped name) turns the
byte-equality test or `bench equivalence --scenario all` red; ignoring the optimization turns the
allocation test red when one exists, or makes the B2/B1 keep-or-drop record no-gain under the time
rule.

## C4 with M1 - JSON DOM parser allocations and request buffer pre-size (all JSON requests)

One lane, one PR. C4 and M1 are judged separately: each has its own rows, keep-or-drop verdict and
must-fail, and the one without a measured gain is removed from the PR.

**C4 contents:** in `JsonRewriteParser`, resolve common protocol property names from a fixed table
(unknown names still allocate; no unbounded interning), replace the per-object duplicate set with a
linear scan for small objects, and size property lists. Duplicate-key and escaped-name semantics are
unchanged.

C4 Done when (plus the common commands):

- `S3RequestParse` or `S3RequestValidate` shows a measured gain and neither regresses;
  `S1RequestThroughFullPlan` stays within its 4,096 B limit.
- A parse allocation test on the S3 fixture, with the allocation must-fail limit.
- Tests reject duplicate keys spelled literally and by escape (`a` and `\u0061`), both below and above
  the linear-scan size, and keep the decoded text of names that are escaped or not in the table.

C4 must-fail: the common allocation rule. Control: planting a comparison of raw spelling instead of
decoded names turns the escaped-duplicate test red.

**M1 contents:** `RequestBufferLease.ReadAsync` takes the declared `Content-Length` as a hint: initial
rent is the minimum of the declared length, the body limit and a fixed ceiling of at most 1 MiB, never
below the current initial size. Growth is unchanged, and `clearArray: true` is preserved. The reader
does not know the length, so the 6 call sites (`GenerativePipelineRunner`, which passes `ReadAsync` as a
delegate today, and the Decisions, Embeddings, Images, count-tokens and SystemOne handlers) pass it, or
the PR says why one does not.

M1 Done when (plus the common commands):

- A test observes exactly one rental for a 200 KB body with a correct declared length, and more than
  one without it. No seam for this exists: the lease rents from `ArrayPool<byte>.Shared`. The proposed
  seam is an internal overload taking the `ArrayPool<byte>`, with a counting pool in the test; another
  seam is acceptable if it counts rentals deterministically.
- Tests: a huge declared length with a tiny body rents no more than the ceiling; a declared length
  smaller than the body, or none, still reads every byte; an over-limit body still answers 413.
- `RequestLeaseRead200KB` shows a measured gain.

M1 must-fail: the one-rental test fails when the hint is ignored, which is the base behavior. Control:
removing the ceiling turns the huge-declared-length test red.

## C3 - Responses passthrough request amplification (S7)

Starts after Lane 0's S7 profile (now available) and after C4 with M1. Lane 0 attributes the largest
S7 allocator, about 156 KB of 463 KB, to the subagent-marker string rewrite; the other named costs
are `OpenAiResponsesRequestValidator` paths and unions, `OpenAiResponsesRequestScanner.Scan`, and
the `ReplaceSubtree` tool normalization.

Contents: fix what the profile ranks, parse once, and include the subagent-marker string rewrite
(`JsonRewriteStream.TryRewriteMarkerString`, `JsonWireString`, `SubagentMarkerText`) so the S7
<= 300,000 B target can be reached (owner decision 2027-01-01). Marker behavior stays byte-identical;
preserve JS UTF-16 and whitespace-trimming behavior, including unpaired surrogates and JS whitespace;
streaming rewrite output stays equal to the DOM rewrite output; Responses validator accept/reject and
error bytes are unchanged. If C7 already changed the shared marker-rewrite code, C3 rebases on it and
re-measures; the first marker-rewrite lane carries the marker byte-equality test and its control.

Done when (plus the common commands):

- The Lane 0 S7 stage rows are measured B1/A/B2; the changed stage or stages (including the marker
  rewrite where changed) show a measured gain.
- An allocation test for the changed stage, with the allocation must-fail limit.
- A differential test for Responses validator accept/reject and error bytes, and a stream == DOM test
  over the S7 fixture, the tool normalization cases and the marker cases.
- Marker rewriting stays byte-identical: a committed byte-equality test compares output against
  bytes captured from the base head (or the old path kept as a test reference) for marker text that
  is present, absent, repeated or escaped and newline collapse; existing marker tests pass.
  `bench equivalence --scenario all` remains the semantic check against Node and passes; it is not
  the byte-level proof.
- `test --filter "/*/*/OpenAiResponsesRequestValidator*/*"` and
  `test --filter "/*/*/JsonStreamRewriterTests/*"`,
  `test --filter "/*/*/MessagesSubagentMarkerTests/*"`,
  `test --filter "/*/*/ResponsesMarkerStripTests/*"` and
  `test --filter "/*/*/SubagentMarkerTests/*"` exit 0.

Must-fail: the common allocation rule. Control: planting a skipped normalization
(a function tool with `strict: null` left unchanged) turns the stream == DOM or differential test red.
Marker control: planting a marker rewrite that changes one output byte (for example keeps or drops
a marker, or changes newline collapse) turns the marker byte-equality test or
`bench equivalence --scenario all` red.
If the profile names no removable cost, C3 is dropped with that profile as the record.

## C2 - Pooled, caller-owned translated request body buffers (S5, S6)

Contents: `CopilotChatRequestEncoder` and `CopilotResponsesRequestEncoder` write into a pooled buffer
the caller owns, separate from the rewrite output buffer, and alive until the whole exchange ends (with
HTTP/2, response headers can arrive while the request body is still being sent). The existing
`JsonRewriteBuffer` `clearArray: false` convention is preserved unless decided separately.

Lifetimes to cover: all 5 encoder callers (`CopilotChatAdapter`, `ResponsesChatBridgeRequest`,
`MessagesCountTokensHandler`, and the two `GenerativePipelineRunner` paths into
`CopilotResponsesAdapter`), dispatcher retries, every fallback re-encode, `count_tokens`, the failed
payload dump and `AttachEmulatorEffectiveInput`.

Done when (plus the common commands):

- `ChatEncode` allocates at least 200,000 B less per operation than the base, and
  `S6RequestEncodeOnly` and `S6RequestEncodeOnlyMultiline` at least 150,000 B less, each with a
  measured gain under the keep-or-drop rule.
- An encoder allocation test per wire, with the allocation must-fail limit.
- Lifetime tests through the in-process mock, without sleeps, assert the exact upstream body bytes for:
  a send whose body is consumed after response headers, a retry, a fallback re-encode, `count_tokens`,
  the failed payload dump and the emulator effective input; and no buffer is returned twice.

Must-fail: the common allocation rule. Control: planting a buffer return right after
dispatch returns, with the rented array overwritten, turns the delayed-consumption test red.

## C8 - byte-level A-to-A paths, in six pieces

Owner decision 2027-01-01: no size waiver, so C8 is split into C8a, C8b, C8c, C8d1, C8d2 and C8e, each its
own PR. Source: an
independent Opus architecture review at `9507193f`, which found the heap `JsonRewriteNode` tree built
for every request to be the main cause of 8-23x allocation and of the GC share.

### Rules for every C8 piece

- No new package. Stay on System.Text.Json; the review found no library that does byte-preserving
  edits better.
- UTF-8 spans and no `string` on a hot path (the common rules above). The PR body shows the string
  allocation count per request before and after.
- Validation is never skipped. Accept/reject is identical to the piece's base and every error body is
  byte-identical, shown by a differential test over the affected fixtures, the request corpus and the
  boundary cases.
- Duplicate-key behavior is identical, covered by differential cases (root, nested, escaped and
  unicode-equivalent keys, and conflicts where first and last value differ).
- Rewritten stream == DOM, and output bytes are byte-identical to the base.
- The allocation must-fail rule, or the time-only keep-or-drop record, applies. A piece also meets the
  common commands, the regression rule, and the filtered-count rule for every test class it changes.
- A-to-A no-intermediate-layer Done-when: a test drives the piece's successful same-wire paths through
  the in-process mock (C8e drives the handler directly, because `count_tokens` dispatches nothing
  upstream) and observes zero full-document `JsonRewriteNode` trees and zero IR constructions. IR means
  the payload types of `Kernel/Conversation`: `ConversationRequest`, `ConversationResponse`,
  `ConversationTurn`, `ConversationPart`, `ConversationStreamEvent`, `ConversationText`,
  `ConversationJson`, the tool declaration and tool choice types and the other records they carry.
  `RequestBufferLease` (built for every request) with its generation stamp, and the adapter interfaces
  `IInboundConversationAdapter` and `IOutboundConversationWire`, are not IR. The observation is
  deterministic (no sampled allocation events), and a control request that does build them observes
  more than zero.
- Rewrite exemption (confirmed by the owner, finding 4): only the sub-document parses that the rewrite
  engine runs for an op predicate or producer. Examples are `EvaluatePlaceholderThinkingDom`,
  `EvaluateMarkerEmptiedDom`, `CollectResponsesCallIds`, `HasNestedOutputConfigFormat`,
  `IsMarkerEmptiedSystemRaw`, `TryApplyProducer` (`JsonRewriteStream.cs:348`) and the producer parses
  (`JsonRewriteMessagesProducers.cs:60-62`). `RewriteDocument` and any full-body parse are never
  exempt, including `OverloadFallbackModelDisclosure.RewriteJson` and
  `CopilotChatResponseShaper.TryShapeNonStream`.
- A no-patch request makes zero full-document `JsonRewriteParser.Parse` calls on an adopted path. From
  C8c onward it also constructs zero nodes of any size, because C8c removes its rewrite pass. Before
  C8c it may run exempt sub-document parses only: for example, the placeholder-thinking op is always in
  the Messages plan (`CopilotMessagesPatchPlan.cs:193`), so a thinking block reaches
  `EvaluatePlaceholderThinkingDom`.
- Counting seam: `JsonRewriteParser` is static and has no counter. C8a adds an observer whose calls are
  compiled only under a test-build symbol (`[Conditional]`), so published and benchmark binaries carry
  no production hook. It records full-document parses, exempt sub-document parses (the rewrite
  engine's call sites use their own entry point, which only they may call), node constructions and the
  decoder entry points that create IR.
- Must-fail controls, each planted alone: building the tree or any IR type on a successful A-to-A path
  turns the A-to-A test red; altering one error byte, one accept/reject result, one duplicate-key
  decision or one output byte turns the differential or byte-equality test itself red (`bench
  equivalence` going red is not enough); restoring the removed allocation turns the allocation test
  red.

JSON guidance: record edit offsets in one `Utf8JsonReader` scan (`TokenStartIndex`, `BytesConsumed`,
`Skip`) and copy untouched spans into a pooled `IBufferWriter<byte>`. Where a writer is needed on
already validated input, use `JsonMarshal.GetRawUtf8Value` with
`WriteRawValue(..., skipInputValidation: true)`. Use `ValueTextEquals` or `CopyString` instead of
`GetString` on large strings, and reuse the SSE writer and buffers (.NET 11 `Reset`). Test whether
`Utf8JsonReader` validates UTF-8 inside strings that it never decodes (consider `Utf8.IsValid` up
front). .NET 10 has `AllowDuplicateProperties = false`. A throwaway A/B of Evariops.Formats SimdJson
on the parse and validate walk is optional; it returns the first value of a duplicate key, rejects
numbers beyond `double` and needs input buffers of about 10x, so it cannot ship while those are
unresolved.

### C8a - shared validation probe and facts scanner, Messages requests (S3)

Contents: a byte-level validation probe and facts scanner that the other pieces reuse. It reads the
original bytes without allocating, records facts and token offsets, and builds the tree only lazily,
to produce a 400 body. The Messages request path adopts it, which replaces both the syntax parse and
the separate validate and facts walks (`AnthropicMessagesRequestFacts`). Facts are still taken before
the rewrite, and best-match union semantics are unchanged.

Folded from the audit's N2 (rows 9, 13 and 14): the Messages facts and request decoder compare
property names and discriminators with `ValueTextEquals` on the raw token, and build path strings only
when an extension or loss is recorded. Translated upstream bytes are identical to the base.

Also audit row 11 (the facts scan decodes `thinking` text and `signature`,
`AnthropicMessagesRequestFacts.cs:565-572`: decide from the raw bytes) and row 64
(`JsonRewriteNode` turns each number into a `string` before `double.TryParse`,
`JsonRewriteNode.cs:165-171,264`: the probe reads numbers from bytes with identical accept/reject,
overflow included).

Targets:

- `S3RequestParse` allocated bytes at least 35 % below the C8a base. On the branch the row measures
  what the request path runs in place of the parse.
- `S3` end-to-end allocated bytes per request at least 20 % below the C8a base.
- `S3` ghcp p50 <= same-run Node p50 in a quiet-host B1/A/B2 window, recorded as met or unmet at the
  C8a head; the target is judged at closing, as for C7.

All three targets are recorded as met or unmet. None gates the merge: C8a merges on a measured gain
and no regression, and the closing PR reports each target.

Done when (plus the C8 rules): facts and validator outputs are identical to the base; the A-to-A test
covers successful Messages passthrough requests, patched and unpatched, with the request guard on and
off (zero full-document parses; exempt sub-document parses are still allowed until C8c); parse and S3 validator allocation tests record base, branch and limit for JIT and AOT; B1/A/B2 of
`S3RequestParse`, `S3RequestValidate`, `S3RequestThroughFullPlan` and `bench profile` S1-S7; the S5 and
S6 request rows and profile cells show no regression, because a lazily built tree must not make a
translated request scan twice; `test --filter "/*/*/AnthropicMessagesRequestValidator*/*"` and
`test --filter "/*/*/ValidatorBoundary*/*"` exit 0.

Must-fail: the C8 rules. On the base head the A-to-A test is red, because a Messages passthrough
request builds the tree.

### C8b - the probe on Responses and guarded Chat requests (S7)

Contents: the Responses request path and the guarded Chat path (with a request guard, which today
validates a parsed tree) adopt the C8a probe and facts scanner.

Folded from the audit's N2 (rows 43-45): Chat validator discriminators compare on the raw token, and
the translated Chat and Responses request decoders keep borrowed tokens (`ConversationText.FromToken`)
where they now decode to `string`. Translated upstream bytes are identical to the base.

Done when (plus the C8 rules): facts and validator outputs are identical to the base; the A-to-A test
covers successful Responses passthrough and guarded Chat passthrough requests (zero full-document
parses; exempt sub-document parses are still allowed until C8c), with unguarded Chat passthrough, which
builds no tree on the base head, as a control; an allocation test per adopted path; B1/A/B2 of the S7 stage rows and `bench profile` S1-S7, with the S7 numbers stated;
`test --filter "/*/*/OpenAiResponsesRequestValidator*/*"`,
`test --filter "/*/*/OpenAiChatRequestValidator*/*"` and
`test --filter "/*/*/ValidatorBoundary*/*"` exit 0. If C8c has already merged, C8b also proves C8c's
fast-path and no-tree assertions on the Responses and guarded Chat paths.

Must-fail: the C8 rules. On the base head the A-to-A test is red on these paths.

### C8c - no-op bypass and range splicing for requests

Contents: for the Chat, Messages and Responses request encodings, a no-patch request forwards the
original bytes unchanged with no rewrite pass. Otherwise only the patched ranges are spliced. The
rewrite engine's materialize-and-reparse steps stay (finding 4).

**No-patch** means: the wire patch plan has no op that can change these bytes, as the facts prove.
Most ops are always in the plan, so the facts must prove that each of them changes nothing; C8c may
leave an op out of a plan only on that proof. Header ops do not change bytes. Same wire is required.
The byte-changing op families are:

- all wires: legacy upgrade, model write-back, marker strip and emptied-element removal;
- Chat: root allowlist, null removal, message and content-part projection and content normalization,
  `tool_calls` projection, stop-to-array, tool and `tool_choice` normalization, `response_format`
  projection, `stream_options` set or remove, cache checkpoint, `max_completion_tokens` default and
  reasoning effort (`CopilotChatPatchPlan.cs:221-313`);
- Responses: `store: false` (a body that does not already carry it is patched), phase strip (always in
  the plan), `max_output_tokens` floor of 16, `stream: null` removal, `reasoning.effort` clamp,
  `prompt_cache_retention` and `prompt` removal, tool normalization, unresolvable input items,
  compaction slicing, context management and the configured input and parameter filters;
- Messages: placeholder thinking, `cache_control` projection, citations, `search_result` flattening,
  thinking and `output_config` handling, `max_tokens` clamp and `top_p` removal.

Done when (plus the C8 rules):

- A no-patch request of each encoding reaches the mock with the original bytes and runs no rewrite
  pass; a request needing a patch and a different-wire request do not take the fast path.
- The A-to-A test covers the bypass and the splice paths of every encoding whose request path has
  adopted the probe at C8c's base head (Messages always). The later of C8b and C8c to merge adds the
  Responses and guarded Chat cases.
- The A-to-A test also covers unguarded Chat passthrough as a control, and asserts zero nodes of any
  size for no-patch requests.
- The PR body enumerates the fast-path conditions and states the coverage counts for each benchmark
  scenario and for the real request corpus. A zero count is stated as zero.
- B1/A/B2 of `S3RequestThroughFullPlan`, the S7 stage rows and `bench profile` S1-S7, with the S7
  numbers stated; `test --filter "/*/*/JsonStreamRewriterTests/*"` exits 0.

Must-fail: the C8 rules, and the fast-path test: for each op family, planting a predicate that wrongly
marks one request needing that patch as no-patch turns it red, and so does treating a different-wire
request as no-patch.

### C8d1 - same-wire response probe and Chat SSE projection splicing

Contents: same-wire non-stream responses are checked with a byte-level probe, and the Chat SSE
projection splices the original frame bytes instead of rebuilding them. This includes every remaining
full-document tree on a same-wire success path:

- the Chat non-stream projection (`CopilotChatResponseShaper.cs:40-58`, `Parse` plus
  `RewriteDocument(NonStreamOps)`);
- the Messages and Responses non-stream response parse (`GenerativePipelineRunner.Streams.cs:179`) and
  `ResponsesTerminalObserver.ObserveNonStream`;
- the overload-fallback model disclosure (`OverloadFallbackModelDisclosure.cs:21-37`), on bodies and
  stream frames.

Done when (plus the C8 rules): projected bodies and frames, response error bytes, terminal
observations and stream termination behavior are identical to the base over the response fixtures; the
A-to-A test covers successful same-wire non-stream responses of all three wires, Chat streams and an
overload-fallback response; an allocation or time gain is measured on rows that cover non-stream and
Chat stream paths, added with this piece; `bench profile` S1-S7.

Must-fail: the C8 rules, with response bytes as the output under test.

### C8d2 - SSE without a string per event

Contents, folded from the audit's N4 (rows 24-37): SSE readers, decoders, frame scanners and stream
encoders work on UTF-8 without a `string` per event (event names, types, ids and deltas), on same-wire
streams and on translated streams. Translated streams are A-to-B, so the no-IR rule does not apply to
them.

Done when (plus the C8 rules): client and upstream bytes and stream termination behavior are identical
to the base over the same-wire and translated stream fixtures; the A-to-A test covers successful
same-wire streams of all three wires; an allocation or time gain is measured on rows that cover a
same-wire and a translated stream, added with this piece; `bench profile` S1-S7.

Must-fail: the C8 rules, with stream bytes as the output under test.

### C8e - byte scanner for `count_tokens`

Contents: Messages `count_tokens` counts from a byte scanner, with no IR, no Chat request body and no
second parse.

Folded from the audit's N6 (rows 53 and 54): `TokenCounter` counts from pooled `char` spans (the
tokenizer takes `char`) instead of a `string` per text, call or schema. Also audit row 65:
`TiktokenPreTokenizer.PreTokenize(ReadOnlySpan<char>)` copies its span into a new `string`
(`TiktokenPreTokenizer.cs:33-34`); split on the span.

Done when (plus the C8 rules): token counts and error bodies are identical to the base over the
`count_tokens` fixtures and the corpus, including built-in tools, images and unresolved models; the
A-to-A test drives the handler directly for a successful `count_tokens` request, with the request
guard on and off and an A-to-B generation request as its control; an allocation or time gain is measured on a `count_tokens` row added with this piece.

Must-fail: the C8 rules; altering one token count turns the differential test red.

## N1 - Messages marker and prefix probes on raw bytes

Audit rows 1, 2 and 12 (`docs/perf/transcoding-audit.md`). A JSON escape anywhere in a text makes the
whole text decode: `StartsWithCompactPrefix` (`AnthropicMessagesRequestFacts.cs:336`), `ApplyMarker`
(`:524`, `:529`) and, if it shares the fix, `ReadPromptText`
(`AnthropicMessagesRequestDecoder.cs:431-432`). The audit estimates about 0.5 MB per request for an
escaped 128 KB system prompt; that is not measured, and today's S3-S6 fixtures have no escape there.

Contents, in this order:

1. Add a benchmark fixture and row with an escaped 128 KB system prompt, and measure it on the base
   head before changing product code.
2. Probe the raw token bytes: decode only the prefix that the compact-prompt check needs, and decode a
   whole text only when the raw bytes can hold a marker (the existing `\u` rule).

Done when (plus the common commands):

- The base-head measurement is in the PR body. If it shows no removable cost, N1 is dropped with it.
- The new row shows a measured gain, and an allocation test on that fixture uses the allocation
  must-fail limit.
- A differential test over the Messages fixtures, the corpus and escaped cases (escaped compact
  prefix, `\u` spellings of the marker, lone surrogates, JS whitespace) gives identical facts,
  decoder output, upstream bytes and error bytes.

Must-fail: the common allocation rule. Control: a probe that misses a `\u`-escaped marker turns the
differential test red.

## N3 - translated encoders without UTF-16 round trips (after C8)

Audit rows 15-19, 22, 23 and 46-50: JSON-in-string tool arguments and results, data URLs, reasoning
carriers and translated non-stream response encoders splice UTF-8 instead of going through `string`.
It needs a UTF-8 to JS-escaped writer.

Done when (plus the common commands): translated request and response bytes are identical to the
base over the translation fixtures, including lone surrogates and every JS escape spelling; an
allocation or time gain is measured on rows added with this candidate, including one image request,
with the allocation must-fail limit where allocation is reduced by at least 5 %.

Must-fail: the common allocation rule or the time-only keep-or-drop record. Control: altering one
escape in the new writer turns the byte-equality test red.

## Audit findings not scheduled

- **N5** (rows 51 and 52, the opt-in Responses emulator's `JsonNode` round trips) and **N8** (row 63,
  secondary endpoints) are recorded and not scheduled.
- **N7** (rows 56, 57 and 59, per-request header and model-id allocations) is scheduled only if a
  measurement shows it.
- Row 20 (`CopilotResponsesTranslatedScan` re-parses the encoded body on S6) has no owner candidate
  yet; the owner decides.

## C5 - `OptimizationPreference=Speed` (A/B only)

Contents: set the property for the publish of `src/Ghcp`. Portable; no instruction-set change. It can
change binary size (M7) and cold start.

Done when (plus the common commands):

- B1/A/B2 of `bench profile --scenario all`, `bench cold-start` and `bench size`.
- Keep only if at least one scenario's ghcp p50 or CPU per request meets the time gain rule, nothing
  regresses under the common rule, and the size change (M7) is stated. Otherwise the PR records the
  numbers and ships no setting.

Must-fail control: publish both binaries from the **same commit**, toggling only
`-p:OptimizationPreference=Speed` (binaries from different commits always differ, because the version
embeds the commit). The ILC response file (`*.ilc.rsp` under the native intermediate output) of the
Speed publish carries `--Ot` and that of the default publish does not. If it does not, the setting was
not applied and the A/B is invalid.

## C6 - Cold start: wording correction and timing marks

Contents: correct the benchmark description in performance.md: under `bench` isolation the
editor-version probe does not leave the host (it goes through the local mock TLS front), while real
users still pay a network request. Split the probe time (connect, handshake, certificate validation,
response) with temporary marks in a scratch copy only. Node and Bun keep the same front and trust
setup. No certificate validation change, no probe reordering, no committed env-gated timer.

Done when:

```text
git diff --name-only <base-of-PR> HEAD             # documentation files only
dotnet fsi build.fsx -- bench cold-start --target ghcp,node,bun --runs 20 --timeout 30 --phases
# publishes and measures the unmarked tree; delete the bench/results/*.json it writes
dotnet fsi build.fsx -- gate --group all           # exit 0
```

The PR body holds the phase split (20 runs), the unmarked total in the same window, and shows that the
mock served the probe request.

Must-fail control: the marked phases sum to within 10 % of the marked probe total, and the marked
build's cold-start p50 is within 10 % of the unmarked one. A split that fails either check is not
reported as attribution. Any file outside documentation in the diff fails the lane.

## Transcoding audit (TA) and hot-path allocation guard (G1)

Enforces D27. Neither deliverable benchmarks anything.

**TA - audit (report only, ~4 h).** Delivered and merged as `docs/perf/transcoding-audit.md` (PR #95): a static
reading at `ddec11e0` with no build, run or measurement, so its costs are estimates. Its findings feed
C1, C3, C7, C8a-C8e, N1 and N3.

**G1 - guard (~6 h, approved by the owner on 2027-01-01 as the report's Guard proposal).** An
allocation-budget test, `tests/Ghcp.CodecTests/TranscodingBudgetTests.cs`, with budgets in
`tests/Ghcp.CodecTests/Fixtures/TranscodingBudget/budgets.json`.

- Scenarios: S1-S7 requests, S2, S4, S5, S6 and S7 streams, `count_tokens` and one image request.
- Synchronous CPU stages only, on one thread: after warm-up, allocated bytes are averaged over N
  iterations with `GC.GetAllocatedBytesForCurrentThread`. No sleeps, sockets or host.
- Each scenario runs with its fixture and with a variant whose text is 4x longer and escaped (`\n`,
  `\"`, non-ASCII). The slope `(alloc_large - alloc_small) / added_utf8_bytes` must be at most `k`,
  and the absolute bytes at most the budget. A failure prints scenario, stage, bytes and slope.
- `budget = ceil(max(jit, aot) * 1.05)` and `k = measured_k + 0.25` per row, measured on the base
  head `ddec11e0`.
- Values only ratchet down. A lane that wins lowers its rows in the same PR; raising one needs a
  stated reason in the PR body.
- The report's optional analyzer ratchet is not part of G1. The guard does not see CPU-only
  transcoding or pooled `char` buffers.

Done when (plus the common commands): the test passes under `test` and `test --aot` with the committed
budgets, and covers every scenario above. Its build and test runs never overlap another lane's
measurement.

Must-fail (G1): a test-only stage wrapper that adds `Encoding.UTF8.GetString` to the S3 stage exceeds
both `k` and the budget, and the test asserts that the guard reports failure. The PR body also records
one red run with the decode planted in product code.

## Mechanical Done-when

The closing PR runs:

```text
git diff --stat <final product commit> HEAD -- src tools      # empty
dotnet fsi build.fsx -- bench profile --scenario all --target direct,ghcp,node,bun --concurrency 1 \
    --duration 10 --warmup-seconds 5 --repetitions 2 --label "goal 0025 final window 1" --json "<path under TEMP>"
# the same command with label "final window 2": a scenario is met only if ghcp p50 <= node p50 in both
dotnet fsi build.fsx -- bench cold-start --target ghcp,node,bun --runs 20 --timeout 30 --phases --no-publish
dotnet fsi build.fsx -- bench size
dotnet fsi build.fsx -- bench equivalence --scenario all      # PASS for S1-S7
dotnet fsi build.fsx -- test                                  # exit 0
dotnet fsi build.fsx -- test --aot                            # exit 0
dotnet fsi build.fsx -- gate --group all                      # exit 0
```

`bench cold-start` and `bench size` write tracked `bench/results/*.json` rows. For this closing report
refresh, commit the final-code rerun rows (four-target matrix, operator re-run, cold-start and size) as
Goal 0024 requires; other lanes still delete them.

And:

- Every item (Lane 0, C1, C2, C3, C4, M1, C5, C6, C7, C8a, C8b, C8c, C8d1, C8d2, C8e) is recorded
  as merged
  (with PR number) or dropped (with numbers).
- TA and G1 are recorded as merged (with PR number). N1 and N3 are recorded as merged (with PR
  number) or dropped (with numbers). N5, N7 and N8 are recorded as not scheduled, unless a measurement
  scheduled N7.
- Every primary, secondary, overall and C8a target is reported met or unmet; the owner has recorded a
  decision on each unmet primary or overall target.
- The Goal 0024 matrix procedure has been run on the final product commit: full four-target main
  matrix, operator re-run, cold-start with `--phases`, and size. The closing PR records that commit,
  the commands and the result file names, and regenerates `docs/perf/report.md` with
  `bench report --commit <final> --rerun-commit <B>` (never hand-edited), replacing the
  pre-Goal-0025 measurement-scope statement. The Goal 0024 report harness (PR #89 fixes) is on main
  or carried by the closing PR. The final-code report refresh is on main before this goal is marked
  Done. The only Goal 0024 files changed are the final-code rerun rows under `bench/results/`
  (including cold-start and size), `docs/perf/report.md`, and the report renderer prose/format
  needed for the final-code scope. Goal 0024's owner gate is unchanged.

Must-fail: the Lane 0 and per-candidate must-fail checks above. A closing report that omits a target
row, or a scenario met in only one window but reported met, fails this Done-when.

## Stop and report

Stop the lane and report to the coordinator when:

- parity cannot be kept without changing accept/reject, error bytes or upstream bytes;
- Lane 0 shows that a candidate cannot produce a measured gain, or that the S3 gap lies mainly outside
  C1, C4, M1 and C7 (the owner decides any new candidate);
- a C8 piece cannot keep its A-to-A path free of a tree or IR without the finding 4 redesign, or it
  would have to change how same-wire requests that go through translation are classified;
- a C8 piece or a new candidate is on course to exceed 24 h;
- no quiet window is available: report the loaded numbers as loaded, never as a target verdict;
- a change needs a new package, an instruction-set change or a non-goal above.

## Evidence plan

Numbers, commands, host probe results and both must-fail outputs go in each PR body; CI artifacts carry
the test TRX and reports. No mutation descriptors, logs or result dumps are committed. The closing PR
adds `docs/evidence/0025-blazingfast-performance-tuning.md` with `## Done when`, `## Base-red proof`,
the item outcomes and the target table. C1, C3, C7 and C8a-C8e PR bodies also hold the string
allocation counts under the String counts rule, and C8c's holds the fast-path coverage counts.

## Size

Estimates per PR, each within the 12 h goal size limit: Lane 0 ~5 h, C1 ~8 h, C7 ~8 h, C4 with M1
~6 h, C3 ~10 h (extended with the subagent-marker rewrite), C2 ~10 h, C5 ~2 h, C6 ~3 h, closing
~4 h (including the final-code report refresh), TA ~4 h (done, PR #95), G1 ~6 h, N1 ~10-12 h and
N3 ~10-12 h. The extended C3 (~10 h) and C7 (~8 h) are each within the owner's 24 h check. Without
the C8 pieces the round is ~86-90 h, over the 24 h goal ceiling; it is one contract by owner decision
(D25).

The C8 pieces are on top of that, re-estimated with the folded audit work and the review's response
sites: C8a ~14-16 h, C8b ~12-14 h, C8c ~12-14 h, C8d1 ~10-12 h, C8d2 ~10-12 h and C8e ~10-12 h,
~68-80 h together, for a round of ~154-170 h (D28). The owner gave no size waiver for C8. No piece or
new candidate may exceed 24 h. C8a, C8b and C8c pass 12 h and say so in their PRs.
