# Goal 0002e — structured test output and evidence v2 (TRX, harness JSON, Markdig) — evidence

Contract: [Goal 0002e](../../goals/0002e-structured-test-output-evidence-v2.md)\
Design: [Harness and CI](../design/harness-and-ci.md), [Design decisions](../design.md)\
Base: `c126f7fd2515e6405b469f5fc3a675e19512c215`\
Code under test: `a6bbfe0c23b0690843c9fdf3646e42e42ea71ce2` (mutation descriptors recorded at ancestor `a44d70e8e83b60b919a2887b7140008fe304186c`)

## What changed

- **Test runners.** `DotNet.test`, `AotTests`, `Gate` (`test`) and `TestEgress` pass
  `--report-trx --report-trx-filename <suite>.trx --results-directory artifacts/test-results/<check>/<suite>`.
  Totals and per-test outcomes are read from TRX through `XDocument` (`TestTrx`, `TrxCounters`); the console text
  helpers `DotNet.summaryTotals`, `DotNet.failedTestNamesFromText` and `DotNet.stripAnsi` are gone. JIT/AOT
  equality compares `total` from the two TRX files.
- **Egress canary.** `TestEgressReportWriter` (STJ) carries `blind`, `sealViolations` and `printed`;
  `TestEgress.fs` compares those fields instead of the stderr layout.
- **Evidence v2.** A mutation is a descriptor (`<id>.json`, `schema:2`, commit, command, one-line mutation,
  restored coordinate) plus a red and a green log: TRX for TUnit cases, `self-test --filter <case> --json` for
  harness cases. `EvidenceLog.fs` became `EvidenceResults.fs`; `EvidenceGuard` reads descriptors, TRX and harness
  JSON as data.
- **Markdown.** Evidence tables, log links, the `docs/design.md` goal table and goal `Status:` paragraphs are
  parsed by Markdig in the analyzer child (`UsePipeTables`, `UsePreciseSourceLocation`); the first status word goes
  through `GoalStatus.firstWord` and squash titles through `SquashTitle.parse`.
- **Git and ids.** `git log --first-parent --format=%s` records titles through `LineText.lines`;
  `SquashTitle.parse` accepts only an exact goal id from the base (`0002d-1` is rejected); `stemId` is piece 0 of
  the stem split on `-`.
- **v1 freeze.** `docs/evidence/v1-manifest.json` pins the SHA-256 of every v1 mutation log; a working-tree edit,
  a HEAD edit, an unlisted new log and a changed manifest are `MUT.v1-tampered`, `MUT.v1-new` and
  `MUT.v1-manifest`.
- **Final audit (PR #24).** Harness JSON logs need a unique nonempty `name` and a boolean `passed`, and a
  `notRun` case proves neither outcome; a green TRX must be a completed clean run; log links are admitted per
  evidence file. A failing `test --aot` prints the first TRX `ErrorInfo/Message` values, and CI uploads the TRX
  directories unless the run was cancelled. Win-x64 run `51457471188` attempt 1 lost its assertion text because
  the upload was skipped after the failed step; the same commit passed on attempt 2.
- **Known residuals.** Secondary hardening found in the final audit, none of it a Done-when gap, is recorded as
  Provisional goal [0002g](../../goals/0002g-evidence-guard-hardening.md).

## Probe P2 — NativeAOT TRX carries TUnit display names

The NativeAOT `Ghcp.CodecTests` binary writes TRX through `Microsoft.Testing.Extensions.TrxReport`. The JIT and
AOT receipts on `win-x64` agree on the totals, and parameterized `testName` values are the TUnit display names in
both files.

| Suite | total | executed | passed | failed | parameterized `testName` values |
|---|---|---|---|---|---|
| JIT (`artifacts/test-results/test-aot/jit/jit.trx`) | 3602 | 3601 | 3601 | 0 | 2737 |
| AOT (`artifacts/test-results/test-aot/aot/aot.trx`) | 3602 | 3601 | 3601 | 0 | 2737 |

Receipt: [p2-aot-trx.json](0002e-structured-test-output-evidence-v2/probes/p2-aot-trx.json) (three sampled
parameterized display names match character for character between the two files; 1 Windows DACL ownership test
requires elevation and skips identically in both local non-elevated runs).

## Done-when checks

| Id | Command | Observed | Evidence |
|---|---|---|---|
| E1 | `dotnet fsi build.fsx gate --group build --json`; `GHCP_EVIDENCE_BASE=<base> dotnet fsi build.fsx gate --group guards --json` | Both gates passed on `a6bbfe0c` against base `c126f7fd`: build, format, harness-compile and all 18 guards, including `self-test` (752 guard cases). `evidence-guard` also passes with `GHCP_EVIDENCE_BASE=HEAD`. | [guards.json](0002e-structured-test-output-evidence-v2/probes/guards.json) |
| E2 | PR run on the final head | Recorded on the PR: `guards`, tier-1 `win-x64` and `linux-x64` (`osx-arm64` is paused on `main` by #25), `egress-deny` and tier 2 must pass on the final head. | PR #24 checks |
| E3 | `.harness/scrape-waivers.json`; `dotnet fsi build.fsx scrape-guard --json` | 0 waivers with `until:"0002e"`; the goal file and the design table start with `Done`, so `SCRAPE.waiver-expired` has nothing to expire; `scrape-guard` passed. | [waivers.json](0002e-structured-test-output-evidence-v2/probes/waivers.json), [scrape-guard.json](0002e-structured-test-output-evidence-v2/probes/scrape-guard.json) |
| E4 | `gate --group tests` (`test-aot` on `win-x64`) | One TRX per suite run under `artifacts/test-results/**`; every parsed TRX has `failed=0`; AOT `total` equals JIT `total` (3602). No product or test-project source changed after this receipt; the other tier-1 RID and `egress-deny` run on the PR. | [p2-aot-trx.json](0002e-structured-test-output-evidence-v2/probes/p2-aot-trx.json) |
| E5 | `dotnet fsi build.fsx scrape-guard --json` | 0 banned uses in `DotNet`, `AotTests`, `TestEgress`, `EvidenceResults`, `EvidenceGuard`, `EvidenceLifecycle`, `SelfTestEvidence`. | [scrape-guard.json](0002e-structured-test-output-evidence-v2/probes/scrape-guard.json) |
| E6 | `dotnet fsi build.fsx self-test --json <path>` | Every `evidence-guard.fail-*` case keeps its rule id and passes. | [self-test.json](0002e-structured-test-output-evidence-v2/probes/self-test.json) |
| E7 | `dotnet fsi build.fsx self-test --json <path>` | `evidence-guard.fail-v1-tampered`, `evidence-guard.fail-v1-new`, `evidence-guard.fail-v1-manifest`, `evidence-guard.fail-trx-missing`, `evidence-guard.fail-trx-test-name`, `squash-title.rejects-hyphen-suffix`, `squash-title.accepts-letter-suffix` and `test-egress.report-fields` all pass. | [self-test.json](0002e-structured-test-output-evidence-v2/probes/self-test.json) |
| E8 | `dotnet fsi build.fsx test-egress` | `TEST-EGRESS: PASS (30 cases, 0 failed (default mode))` with the structured report fields. | [test-egress.json](0002e-structured-test-output-evidence-v2/probes/test-egress.json) |
| E9 | `dotnet fsi build.fsx evidence-guard --json <path>` | This goal's own 31 rows are `.json` descriptors plus `.red.json`/`.green.json` logs; `evidence-guard` reports 0 findings. | [evidence-guard.json](0002e-structured-test-output-evidence-v2/probes/evidence-guard.json) |

## Must-fail checks

| Id | Overlay | Command | Observed | Evidence |
|---|---|---|---|---|
| M1 | Append `tampered` to `docs/evidence/0006-messages-native-passthrough/mutations/c-case-insensitive-prefix.red.txt` | `GHCP_EVIDENCE_BASE=c126f7fd2515e6405b469f5fc3a675e19512c215 dotnet fsi build.fsx evidence-guard --json <path>` | Exit 1 with `MUT.v1-tampered docs/evidence/0006-messages-native-passthrough/mutations/c-case-insensitive-prefix.red.txt`; the file was restored byte for byte immediately afterwards. | [m1-head.json](0002e-structured-test-output-evidence-v2/probes/m1-head.json) |
| M2 | In a temporary clone at the code head, a commit titled `feat: Goal 0099z-1 Parser rule (#17)` that adds `goals/0099z-2-x.md` containing `# 0099z-2` and `Status: Ready` | `GHCP_EVIDENCE_BASE=HEAD dotnet fsi build.fsx evidence-guard --json <path>` | Exit 0, `EVIDENCE-GUARD: PASS`: `0099z-1` is not a goal id at the base, so no merge is recorded; `0099z-2-x` is Ready in file and table-free, so the goal states agree. | [m2-head.json](0002e-structured-test-output-evidence-v2/probes/m2-head.json) |

## Mutation proofs

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| `mut-log-missing` | `.harness/EvidenceGuard.fs:489` stops checking that a cited log exists | `harness:evidence-guard.fail-log-missing` | [red](0002e-structured-test-output-evidence-v2/mutations/mut-log-missing.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/mut-log-missing.green.json) | red |
| `mut-log-name` | `.harness/EvidenceGuard.fs:208` accepts a link that is not the expected log name | `harness:evidence-guard.fail-log-name-wrong-color` | [red](0002e-structured-test-output-evidence-v2/mutations/mut-log-name.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/mut-log-name.green.json) | red |
| `mut-not-run` | `.harness/EvidenceGuard.fs:418` drops the not-run cell check | `harness:evidence-guard.fail-not-run-cites-log` | [red](0002e-structured-test-output-evidence-v2/mutations/mut-not-run.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/mut-not-run.green.json) | red |
| `mut-orphan-log` | `.harness/EvidenceGuard.fs:722` drops the uncited mutation file check | `harness:evidence-guard.fail-orphan-log` | [red](0002e-structured-test-output-evidence-v2/mutations/mut-orphan-log.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/mut-orphan-log.green.json) | red |
| `mut-format` | `.harness/EvidenceResults.fs:337` accepts an empty descriptor command | `harness:evidence-guard.fail-format-command` | [red](0002e-structured-test-output-evidence-v2/mutations/mut-format.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/mut-format.green.json) | red |
| `mut-single-change` | `.harness/EvidenceGuard.fs:519` accepts old and new lines that are equal | `harness:evidence-guard.fail-single-change-same` | [red](0002e-structured-test-output-evidence-v2/mutations/mut-single-change.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/mut-single-change.green.json) | red |
| `mut-mutation-cell` | `.harness/EvidenceGuard.fs:507` stops requiring the path:line token | `harness:evidence-guard.fail-mutation-cell` | [red](0002e-structured-test-output-evidence-v2/mutations/mut-mutation-cell.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/mut-mutation-cell.green.json) | red |
| `mut-commit-unknown` | `.harness/EvidenceGuard.fs:530` treats every descriptor commit as an ancestor | `harness:evidence-guard.fail-commit-unknown` | [red](0002e-structured-test-output-evidence-v2/mutations/mut-commit-unknown.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/mut-commit-unknown.green.json) | red |
| `mut-old-text` | `.harness/EvidenceGuard.fs:531` accepts an old line that differs from the commit line | `harness:evidence-guard.fail-old-text` | [red](0002e-structured-test-output-evidence-v2/mutations/mut-old-text.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/mut-old-text.green.json) | red |
| `mut-header-mismatch` | `.harness/EvidenceGuard.fs:522` accepts a restored header that differs from the mutation | `harness:evidence-guard.fail-header-mismatch-restored-path` | [red](0002e-structured-test-output-evidence-v2/mutations/mut-header-mismatch.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/mut-header-mismatch.green.json) | red |
| `mut-test-name` | `.harness/EvidenceGuard.fs:581` skips the cite-versus-log test name check | `harness:evidence-guard.fail-test-name-harness` | [red](0002e-structured-test-output-evidence-v2/mutations/mut-test-name.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/mut-test-name.green.json) | red |
| `mut-red-not-failed` | `.harness/EvidenceGuard.fs:599` skips the red-log failed case check | `harness:evidence-guard.fail-red-not-failed-harness` | [red](0002e-structured-test-output-evidence-v2/mutations/mut-red-not-failed.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/mut-red-not-failed.green.json) | red |
| `mut-green-not-passed` | `.harness/EvidenceGuard.fs:616` skips the green-log passed case check | `harness:evidence-guard.fail-green-not-passed-harness` | [red](0002e-structured-test-output-evidence-v2/mutations/mut-green-not-passed.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/mut-green-not-passed.green.json) | red |
| `mut-duplicate-output` | `.harness/EvidenceGuard.fs:699` stops grouping colliding red signatures | `harness:evidence-guard.fail-duplicate-output` | [red](0002e-structured-test-output-evidence-v2/mutations/mut-duplicate-output.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/mut-duplicate-output.green.json) | red |
| `mut-size` | `.harness/EvidenceGuard.fs:193` raises the log size limit tenfold | `harness:evidence-guard.fail-size` | [red](0002e-structured-test-output-evidence-v2/mutations/mut-size.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/mut-size.green.json) | red |
| `mut-noncanonical-table` | `.harness/EvidenceGuard.fs:99` accepts a canonical table outside the Mutation proofs section | `harness:evidence-guard.fail-noncanonical-wrong-section` | [red](0002e-structured-test-output-evidence-v2/mutations/mut-noncanonical-table.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/mut-noncanonical-table.green.json) | red |
| `mut-lifecycle` | `.harness/EvidenceLifecycle.fs:513` skips goal-table, goal-file and frozen agreement | `harness:evidence-guard.fail-lifecycle` | [red](0002e-structured-test-output-evidence-v2/mutations/mut-lifecycle.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/mut-lifecycle.green.json) | red |
| `mut-legacy-entry` | `.harness/EvidenceLifecycle.fs:394` accepts a legacy entry without a reason | `harness:evidence-guard.fail-legacy-entry` | [red](0002e-structured-test-output-evidence-v2/mutations/mut-legacy-entry.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/mut-legacy-entry.green.json) | red |
| `mut-base-unresolved` | `.harness/EvidenceLifecycle.fs:217` drops the unresolved evidence base diagnostic | `harness:evidence-guard.fail-base-unresolved` | [red](0002e-structured-test-output-evidence-v2/mutations/mut-base-unresolved.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/mut-base-unresolved.green.json) | red |
| `mut-frozen-v2-descriptor` | `.harness/EvidenceGuard.fs:470` stops checking that a frozen v2 row's descriptor exists | `harness:evidence-guard.fail-frozen-v2-missing-descriptor` | [red](0002e-structured-test-output-evidence-v2/mutations/mut-frozen-v2-descriptor.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/mut-frozen-v2-descriptor.green.json) | red |
| `trx-counter-parse` | `.harness/TrxCounters.fs:225` reads the passed counter from the failed attribute | `harness:trx-counters.pass` | [red](0002e-structured-test-output-evidence-v2/mutations/trx-counter-parse.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/trx-counter-parse.green.json) | red |
| `trx-failed-check` | `.harness/TrxCounters.fs:243` ignores a single failed test | `harness:trx-counters.failed` | [red](0002e-structured-test-output-evidence-v2/mutations/trx-failed-check.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/trx-failed-check.green.json) | red |
| `trx-display-name` | `.harness/TestTrx.fs:40` drops the class name from a TRX test's full name | `harness:evidence-guard.pass-trx-display-name` | [red](0002e-structured-test-output-evidence-v2/mutations/trx-display-name.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/trx-display-name.green.json) | red |
| `egress-blind` | `.harness/EgressReports.fs:90` reads `blind` from a wrong property | `harness:test-egress.report-fields` | [red](0002e-structured-test-output-evidence-v2/mutations/egress-blind.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/egress-blind.green.json) | red |
| `egress-seal` | `.harness/EgressReports.fs:101` reads `sealViolations` from a wrong property | `harness:test-egress.report-fields` | [red](0002e-structured-test-output-evidence-v2/mutations/egress-seal.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/egress-seal.green.json) | red |
| `egress-printed` | `.harness/EgressReports.fs:105` reads `printed` from a wrong property | `harness:test-egress.report-fields` | [red](0002e-structured-test-output-evidence-v2/mutations/egress-printed.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/egress-printed.green.json) | red |
| `v1-tampered` | `.harness/EvidenceGuard.fs:316` stops comparing frozen v1 file bytes | `harness:evidence-guard.fail-v1-tampered` | [red](0002e-structured-test-output-evidence-v2/mutations/v1-tampered.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/v1-tampered.green.json) | red |
| `v1-new` | `.harness/EvidenceGuard.fs:323` stops reporting an unlisted v1 log | `harness:evidence-guard.fail-v1-new` | [red](0002e-structured-test-output-evidence-v2/mutations/v1-new.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/v1-new.green.json) | red |
| `v1-manifest` | `.harness/EvidenceGuard.fs:294` accepts a v1 manifest that differs from its base copy | `harness:evidence-guard.fail-v1-manifest` | [red](0002e-structured-test-output-evidence-v2/mutations/v1-manifest.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/v1-manifest.green.json) | red |
| `squash-title-reject` | `.harness/ParsedText.fs:270` accepts any title piece as a goal id | `harness:squash-title.rejects-hyphen-suffix` | [red](0002e-structured-test-output-evidence-v2/mutations/squash-title-reject.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/squash-title-reject.green.json) | red |
| `squash-title-accept` | `.harness/ParsedText.fs:271` returns no goal id for a valid title | `harness:squash-title.accepts-letter-suffix` | [red](0002e-structured-test-output-evidence-v2/mutations/squash-title-accept.red.json) | [green](0002e-structured-test-output-evidence-v2/mutations/squash-title-accept.green.json) | red |

## Mutation method

Each of the 31 pairs is recorded at `a44d70e8`: one physical line of a `.harness` source was replaced with the
descriptor's `new` text, the exact `dotnet fsi build.fsx self-test --filter <case> --json <red path>` command ran
(exit 1, the cited case `passed:false`), the file was restored with `git checkout` to the byte-identical commit
line, and the same command ran again (exit 0, every case `passed:true`). The runs executed in detached worktrees
at `a44d70e8` and wrote their logs into this tree; no worktree keeps a modified source file. Every pair uses a
distinct red signature (distinct case or distinct failure detail), so no row needs `shared-signature`.

| Surface | Pairs |
|---|---|
| MUT rules on v2 (including frozen v2) | 20 |
| TRX count and display-name paths | 3 |
| Egress report fields | 3 |
| v1 freeze rules | 3 |
| Squash title and goal id | 2 |
| Total | 31 |
