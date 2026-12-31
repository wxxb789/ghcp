# 0025 - Performance tuning round: measure first, then one measured change per PR

Status: Ready (2027-01-01 owner decision, design.md D25; execution waits for the Goal 0024 baseline
matrix run to finish)
Activation: full contract below.
Prerequisite: **0023** Done. No lane starts a local build, test or benchmark before the Goal 0024
baseline matrix run has finished. This goal does not depend on Goal 0024 being accepted.
Design: [performance](../docs/design/performance.md) (binding: fairness rules, statistics, commands),
[canonical-ir](../docs/design/canonical-ir.md), [parity-matrix](../docs/design/parity-matrix.md),
[harness-and-ci](../docs/design/harness-and-ci.md), [design.md](../docs/design.md) D22-D25.

## Purpose

Re-attempt the targets Goal 0023 missed. The inspected candidates are estimated to cover only
80-200 us of the latest observed 408 us S3 gap, so the round measures before it changes product code.

## One goal, several PRs (owner exception)

The owner opened one goal for the whole round (D25). This is an explicit exception to "one goal = one
PR": Lane 0 and every candidate land as their own PR, and one closing PR delivers the goal.

- Lane and candidate PRs write `goal 0025` in lower case after the type
  (for example `perf: goal 0025 messages validator valid path (#N)`).
- Only the closing PR uses `Goal 0025`, sets `Status:` and the goal-table cell to `Done`, and appends
  the stem to `.harness/evidence-frozen.txt`.
- One PR per independent change. At most 5 lanes run in parallel.
- Each PR gets an independent Opus review at high effort, at most 2 rounds, and merges only with CI
  green and 0 open P0/P1.

## Baseline and sequencing (binding)

1. **Before baseline.** The Goal 0024 matrix that was running on 2027-01-01. The commit named in its
   results is the baseline commit `<base>`. While it runs, no local build, test, benchmark, gate,
   publish or other CPU-heavy process runs on the benchmark host.
2. **Lane 0** runs first and merges first. No product code is changed before its report.
3. **Implementation**, in this merge order: C1, then C4 with M1, then C3 (after its S7 profile), then
   C2 (riskiest, last of the implementation lanes). Lanes may be developed in parallel; a lane that
   shares a benchmark row or a kernel file with an earlier one rebases on it and re-measures.
4. **C5** runs after C2 has merged or been dropped, outside the commit any Goal 0024 run measures.
5. **C6** changes no product code and may run at any point after the baseline matrix.
6. **Report refresh.** After the last tuning PR merges, the Goal 0024 matrix is run again on the final
   code, so the published report reflects the final code. Goal 0024's owner gate is unchanged.

## Targets

Reference values come from a 2026-12-31 window of unknown host load on product code identical to the
contract base `b144be33`. They rank the work; they are not the before baseline. "Ratio" is Node's added
overhead p50 over `direct` divided by ghcp's (> 1 = ghcp faster).

Primary condition for every scenario: **ghcp end-to-end p50 <= same-run Node p50**, c=1, quiet host.

| Scenario | Reference ratio | Reference allocation | Primary target | Secondary target | Candidates |
|---|---|---|---|---|---|
| S1 | 1.308 | 26.5 KB | ghcp p50 <= Node p50 | none | C4, C5 |
| S2 | 3.049 | 25 KB | ghcp p50 <= Node p50 | none | C5 |
| S3 | 0.861 (ghcp 3,976.8 us, Node 3,568.6 us) | 476 KB | ghcp p50 <= Node p50 (Goal 0023 missed by 7-11 %) | none | C1, C4, M1, C5 |
| S4 | 1.435 | 486-487 KB | ghcp p50 <= Node p50 | none | C1, C4, M1 |
| S5 | 4.79 | 977,633 B; 110 gen2 per 1k | ghcp p50 <= Node p50 | <= 600,000 B per request; gen2 per 1k at most half of baseline | C1, C2 |
| S6 | 0.976 | 673 KB; 59 gen2 per 1k | ghcp p50 <= Node p50 | <= 500,000 B per request; gen2 per 1k below baseline | C1, C2 |
| S7 | 1.162 | 462,752 B for a 20 KB request | ghcp p50 <= Node p50 | <= 300,000 B per request | C3, C4 |

Overall targets:

- **Cold start** to first served request p50 <= 200 ms, 20 runs. C6 only corrects wording and adds
  temporary timing marks.
- **S1 added overhead p50 <= 250 us** stays accepted as missed (D23). It is not reopened unless
  profiling finds something large; such a finding goes to the owner, who decides.

Each target is reported **met** or **unmet** at the end, with its numbers. A target is never restated,
and an unmet target is not reclassified without an owner decision.

## Scope

Lane 0, candidates C1-C6 and M1 below, and the closing PR.

Non-goals:

- x86-64-v3 or any other instruction-set change. It needs explicit owner approval and is not in this
  round. No shipped build and no benchmark number uses `IlcInstructionSet=native`.
- A streaming validator replacing parse-then-validate.
- Certificate validation changes, editor-version probe reordering (frozen Goal 0004b contract).
- GC knobs, logging provider removal, `RequestActivity` changes, SSE flush batching.
- Changes to Goal 0024 files.

## Common rules for every candidate

**Quiet host.** Before each end-to-end or BenchmarkDotNet window, a bounded probe (10 s per-process
CPU-time deltas) shows total CPU at most 5 % and no compiler, build, test or benchmark process. The PR
body records the probe result.

**Keep-or-drop.** Every row is measured in one session as base (B1), branch (A), base again (B2), with
`[MemoryDiagnoser]` time and allocated bytes. A gain is measured when either:

- allocation: A <= min(B1, B2) - 5 %, or
- time: A <= min(B1, B2) x 0.95 and min(B1, B2) - A > |B1 - B2|.

A change without a measured gain is dropped, and the PR records the numbers instead of the change.
No other row or scenario may regress by both more than 5 % and more than |B1 - B2|.

**Base-red threshold.** Where a candidate names an allocation test, its limit is at least 20 % below the
value measured at the candidate's base head (10 % for C4). The test fails on the base head and passes
on the branch; the PR body records both values.

**Native AOT.** `bench micro --aot` fails before the run with `NU1004` (Goal 0023), so AOT evidence
comes from `bench profile` on the published AOT binaries. BenchmarkDotNet rows are JIT.

**Files.** Temporary files and result JSON go under `$TEMP` (on a Dev Drive where the host has one).
No sleeps in tests or harness code. No benchmark-specific product path, no committed result dumps.

**Verification commands** (every product PR; to be run after the baseline matrix finishes):

```text
dotnet fsi build.fsx -- test                       # exit 0
dotnet fsi build.fsx -- test --aot                 # exit 0; total and passed equal to JIT
dotnet fsi build.fsx -- publish                    # exit 0; 0 IL2xxx/IL3xxx warnings
dotnet fsi build.fsx -- bench equivalence --scenario all        # PASS for S1-S7
dotnet fsi build.fsx -- bench micro --filter "<candidate rows>" --job default   # B1, A, B2
dotnet fsi build.fsx -- bench profile --scenario all --target direct,ghcp,node,bun --concurrency 1 \
    --duration 10 --warmup-seconds 5 --repetitions 2 --label "goal 0025 <candidate>" \
    --json "<path under TEMP>"                     # "BENCH-PROFILE: PASS", no cell errors
dotnet fsi build.fsx -- gate --group all           # exit 0
```

## Lane 0 - measurement (no product change)

Contents:

1. Benchmark rows in `bench/Ghcp.Benchmarks`: `S3RequestParse` (the syntax parse alone) and
   `S3SchemaValidate` (`ValidateSchema` on a tree parsed in global setup). Setup throws when the parse
   or the validation of the fixture fails.
2. Fresh S3 and S7 CPU and allocation profiles on the before baseline: `bench profile` on the AOT
   binaries, plus method-level CPU and allocation attribution by the procedure in performance.md
   "Profiling pass". Unattributed time and bytes are reported as residual.

Done when:

```text
git diff --stat <base> HEAD -- src tools           # empty
dotnet fsi build.fsx -- bench micro --filter "*S3RequestParse*" --job default      # BENCH-MICRO: PASS
dotnet fsi build.fsx -- bench micro --filter "*S3SchemaValidate*" --job default    # BENCH-MICRO: PASS
dotnet fsi build.fsx -- bench micro --filter "*S3RequestValidate*" --job default   # BENCH-MICRO: PASS
# allocated(S3RequestParse) + allocated(S3SchemaValidate) is within 5 % of allocated(S3RequestValidate)
dotnet fsi build.fsx -- bench profile --scenario S3 --target direct,ghcp,node,bun --concurrency 1 \
    --duration 10 --warmup-seconds 5 --repetitions 2 --label "goal 0025 baseline S3" --json "<path under TEMP>"
# the same command with --scenario S7; both print "BENCH-PROFILE: PASS"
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
  `thinking` blocks, under the base-red threshold.
- `S3SchemaValidate` and `S3RequestValidate` show a measured gain.
- `test --filter "/*/*/AnthropicMessagesRequestValidator*/*"` and
  `test --filter "/*/*/ValidatorBoundary*/*"` exit 0.

Must-fail: the allocation test fails at the base head. Control: planting a probe that accepts one
invalid branch (for example skipping the `tool_choice.name` check) turns the differential test red.

## C4 - JSON DOM parser allocations; M1 - request buffer pre-size (all JSON requests)

C4 and M1 share a slot in the merge order but are independent changes: two PRs.

**C4 contents:** in `JsonRewriteParser`, resolve common protocol property names from a fixed table
(unknown names still allocate; no unbounded interning), replace the per-object duplicate set with a
linear scan for small objects, and size property lists. Duplicate-key and escaped-name semantics are
unchanged.

C4 Done when (plus the common commands):

- `S3RequestParse` and `S3RequestValidate` show a measured gain; `S1RequestThroughFullPlan` stays
  within its 4,096 B limit.
- A parse allocation test on the S3 fixture, under the base-red threshold.
- Tests reject duplicate keys spelled literally and by escape (`a` and `\u0061`), both below and above
  the linear-scan size, and keep the decoded text of names that are escaped or not in the table.

C4 must-fail: the allocation test fails at the base head. Control: planting a comparison of raw
spelling instead of decoded names turns the escaped-duplicate test red.

**M1 contents:** `RequestBufferLease.ReadAsync` pre-sizes from `Content-Length`: initial rent is the
minimum of the declared length, the body limit and a fixed ceiling of at most 1 MiB, never below the
current initial size. `clearArray: true` is preserved.

M1 Done when (plus the common commands):

- A test observes exactly one rental for a 200 KB body with a correct declared length (several at the
  base head).
- Tests: a huge declared length with a tiny body rents no more than the ceiling; a declared length
  smaller than the body, or none, still reads every byte; an over-limit body still answers 413.
- A new lease-read benchmark row for a 200 KB body shows a measured gain.

M1 must-fail: the one-rental test fails at the base head. Control: removing the ceiling turns the
huge-declared-length test red.

## C3 - Responses passthrough request amplification (S7)

Starts only after Lane 0's S7 profile names the cost. Candidates, not yet attributed:
`OpenAiResponsesRequestValidator` paths and unions, `OpenAiResponsesRequestScanner.Scan`, and the
`ReplaceSubtree` tool normalization.

Contents: fix what the profile ranks, parse once. Streaming rewrite output stays equal to the DOM
rewrite output, and Responses validator accept/reject and error bytes are unchanged.

Done when (plus the common commands):

- S7 stage rows (validate, scan, plan, rewrite) exist before the change and are measured B1/A/B2; the
  changed stage shows a measured gain.
- An allocation test for the changed stage, under the base-red threshold.
- A differential test for Responses validator accept/reject and error bytes, and a stream == DOM test
  over the S7 fixture and the tool normalization cases.
- `test --filter "/*/*/OpenAiResponsesRequestValidator*/*"` and
  `test --filter "/*/*/JsonStreamRewriterTests/*"` exit 0.

Must-fail: the allocation test fails at the base head. Control: planting a skipped normalization
(a function tool with `strict: null` left unchanged) turns the stream == DOM or differential test red.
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
- An encoder allocation test per wire, under the base-red threshold.
- Lifetime tests through the in-process mock, without sleeps, assert the exact upstream body bytes for:
  a send whose body is consumed after response headers, a retry, a fallback re-encode, `count_tokens`,
  the failed payload dump and the emulator effective input; and no buffer is returned twice.

Must-fail: the allocation tests fail at the base head. Control: planting a buffer return right after
dispatch returns, with the rented array overwritten, turns the delayed-consumption test red.

## C5 - `OptimizationPreference=Speed` (A/B only)

Contents: set the property for the publish of `src/Ghcp`. Portable; no instruction-set change. It can
change binary size (M7) and cold start.

Done when (plus the common commands):

- Base, branch, base again on one head pair: `bench profile --scenario all`, `bench cold-start` and
  `bench size`.
- Keep only if at least one scenario's ghcp p50 or CPU per request meets the time gain rule, no
  scenario or the cold start regresses under the common rule, and the owner-visible size change is
  stated. Otherwise the PR records the numbers and ships no setting.

Must-fail control: the two published binaries differ in size or hash. Identical binaries mean the
setting was not applied, and the A/B is invalid.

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
# publishes and measures the unmarked tree
dotnet fsi build.fsx -- gate --group all           # exit 0
```

The PR body holds the phase split (20 runs), the unmarked total in the same window, and shows that the
mock served the probe request.

Must-fail control: the marked phases sum to within 10 % of the marked probe total, and the marked
build's cold-start p50 is within 10 % of the unmarked one. A split that fails either check is not
reported as attribution. Any file outside documentation in the diff fails the lane.

## Mechanical Done-when

The closing PR runs:

```text
git diff --stat <final product commit> HEAD -- src tools      # empty
dotnet fsi build.fsx -- bench profile --scenario all --target direct,ghcp,node,bun --concurrency 1 \
    --duration 10 --warmup-seconds 5 --repetitions 2 --label "goal 0025 final window 1" --json "<path under TEMP>"
# the same command with label "final window 2": a scenario is met only if ghcp p50 <= node p50 in both
dotnet fsi build.fsx -- bench cold-start --target ghcp,node,bun --runs 20 --timeout 30 --phases --no-publish
dotnet fsi build.fsx -- bench equivalence --scenario all      # PASS for S1-S7
dotnet fsi build.fsx -- test                                  # exit 0
dotnet fsi build.fsx -- test --aot                            # exit 0
dotnet fsi build.fsx -- gate --group all                      # exit 0
```

And:

- Every item (Lane 0, C1, C2, C3, C4, M1, C5, C6) is recorded as merged (with PR number) or dropped
  (with numbers).
- Every primary, secondary and overall target is reported met or unmet; the owner has recorded a
  decision on each unmet primary or overall target.
- The Goal 0024 matrix has been re-run on the final product commit and its report states that commit.

Must-fail: the Lane 0 and per-candidate base-red checks above. A closing report that omits a target
row, or a scenario met in only one window but reported met, fails this Done-when.

## Stop and report

Stop the lane and report to the coordinator when:

- parity cannot be kept without changing accept/reject, error bytes or upstream bytes;
- Lane 0 shows that a candidate cannot produce a measured gain, or that the S3 gap lies mainly outside
  C1, C4 and M1 (the owner decides any new candidate);
- no quiet window is available: report the loaded numbers as loaded, never as a target verdict;
- a change needs a new package, an instruction-set change or a non-goal above.

## Evidence plan

Numbers, commands, host probe results and both must-fail outputs go in each PR body; CI artifacts carry
the test TRX and reports. No mutation descriptors, logs or result dumps are committed. The closing PR
adds `docs/evidence/0025-blazingfast-performance-tuning.md` with `## Done when`, `## Base-red proof`,
the item outcomes and the target table.

## Size

Estimates per PR, each within the 12 h goal size limit: Lane 0 ~4 h, C1 ~8 h, C4 ~4 h, M1 ~2 h,
C3 ~8 h, C2 ~10 h, C5 ~2 h, C6 ~3 h, closing ~3 h. The round as a whole exceeds 24 h; it is one
contract by owner decision (D25).
