# Goal 0002c — mutation evidence guard — evidence

Contract: [goals/0002c-mutation-evidence-guard.md](../../goals/0002c-mutation-evidence-guard.md)
Design: [docs/design/harness-and-ci.md](../design/harness-and-ci.md)
Base commit: `ba31441e41ead35b6adda9fff621ba84ce5172cc` (HEAD; `.harness/evidence-frozen.txt` absent at base,
so the PR run reads the bootstrap intersection).
Implementation: the uncommitted worktree at `ba31441` (the implement stage does not commit).
Mutation log headers name snapshot commit
`98974478ff2aeed0eb0ac589cc65d9635fbf7e7d`, a commit object built from the implementation worktree with
`git commit-tree`; it carries the exact `.harness/EvidenceGuard.fs` and `.harness/WorkflowGuard.fs` lines
the rows mutate. The snapshot is not an ancestor of `HEAD` in this stage, so `MUT.commit-unknown` accepts
each row through the specified "not an ancestor, line at HEAD equals old" path; the snapshot tree lets a
reviewer `git show <commit>:<path>` locally.

Host: Windows 11 `10.0.26300`, .NET SDK `11.0.101`, `win-x64`. Gates run with `env -u CI` because the host
exports `CI=true` while the pinned .NET 10 SDK `10.0.405` is not installed locally; `NuGetAudit=false` is
supplied only in the process environment for the restore/build commands, never in a repo file.

## Mutation proofs

One mutation per run. Each red log is the raw console output of the mutated working tree; each green log
is the restored re-run of the same command. The command is filtered to the cited self-test case with
`self-test --filter <case>` so the log prints the `FAIL`/`PASS <case>` result line and the harness summary
without 144 unrelated result lines. Red logs are distinct; all rows are `red`.

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| `log-missing` | `.harness/EvidenceGuard.fs:755` disables the log-missing check (`elif not (File.Exists fullPath)` -> `elif false`) | `harness:evidence-guard.fail-log-missing` | [red](mutations/log-missing.red.txt) | [green](mutations/log-missing.green.txt) | red |
| `log-name` | `.harness/EvidenceGuard.fs:752` disables the log-name check | `harness:evidence-guard.fail-log-name` | [red](mutations/log-name.red.txt) | [green](mutations/log-name.green.txt) | red |
| `not-run` | `.harness/EvidenceGuard.fs:732` disables the not-run check | `harness:evidence-guard.fail-not-run` | [red](mutations/not-run.red.txt) | [green](mutations/not-run.green.txt) | red |
| `orphan-log` | `.harness/EvidenceGuard.fs:932` disables the orphan-log check | `harness:evidence-guard.fail-orphan-log` | [red](mutations/orphan-log.red.txt) | [green](mutations/orphan-log.green.txt) | red |
| `format` | `.harness/EvidenceGuard.fs:763` disables the header-format check | `harness:evidence-guard.fail-format` | [red](mutations/format.red.txt) | [green](mutations/format.green.txt) | red |
| `single-change` | `.harness/EvidenceGuard.fs:791` disables the unsafe-path single-change check | `harness:evidence-guard.fail-single-change` | [red](mutations/single-change.red.txt) | [green](mutations/single-change.green.txt) | red |
| `mutation-cell` | `.harness/EvidenceGuard.fs:802` disables the Mutation-cell check | `harness:evidence-guard.fail-mutation-cell` | [red](mutations/mutation-cell.red.txt) | [green](mutations/mutation-cell.green.txt) | red |
| `commit-unknown` | `.harness/EvidenceGuard.fs:823` makes the non-ancestor comparison always equal `old` | `harness:evidence-guard.fail-commit-unknown` | [red](mutations/commit-unknown.red.txt) | [green](mutations/commit-unknown.green.txt) | red |
| `old-text` | `.harness/EvidenceGuard.fs:814` makes the `git show` comparison always equal `old` | `harness:evidence-guard.fail-old-text` | [red](mutations/old-text.red.txt) | [green](mutations/old-text.green.txt) | red |
| `header-mismatch` | `.harness/EvidenceGuard.fs:846` disables the red/green header mismatch check | `harness:evidence-guard.fail-header-mismatch` | [red](mutations/header-mismatch.red.txt) | [green](mutations/header-mismatch.green.txt) | red |
| `test-name` | `.harness/EvidenceGuard.fs:895` disables the filter/stack-frame class confirmation check | `harness:evidence-guard.fail-test-name` | [red](mutations/test-name.red.txt) | [green](mutations/test-name.green.txt) | red |
| `red-not-failed` | `.harness/EvidenceGuard.fs:899` disables the TUnit red `failed` line check | `harness:evidence-guard.fail-red-not-failed` | [red](mutations/red-not-failed.red.txt) | [green](mutations/red-not-failed.green.txt) | red |
| `green-not-passed` | `.harness/EvidenceGuard.fs:918` disables the green summary `failed > 0` check | `harness:evidence-guard.fail-green-not-passed` | [red](mutations/green-not-passed.red.txt) | [green](mutations/green-not-passed.green.txt) | red |
| `duplicate-output` | `.harness/EvidenceGuard.fs:968` suppresses `MUT.duplicate-output` findings | `harness:evidence-guard.fail-duplicate-output` | [red](mutations/duplicate-output.red.txt) | [green](mutations/duplicate-output.green.txt) | red |
| `size` | `.harness/EvidenceGuard.fs:770` suppresses `MUT.size` findings | `harness:evidence-guard.fail-size` | [red](mutations/size.red.txt) | [green](mutations/size.green.txt) | red |
| `noncanonical-table` | `.harness/EvidenceGuard.fs:294` disables the noncanonical-table check | `harness:evidence-guard.fail-noncanonical-table` | [red](mutations/noncanonical-table.red.txt) | [green](mutations/noncanonical-table.green.txt) | red |
| `lifecycle` | `.harness/EvidenceGuard.fs:644` disables the three-source lifecycle consistency check | `harness:evidence-guard.fail-lifecycle` | [red](mutations/lifecycle.red.txt) | [green](mutations/lifecycle.green.txt) | red |
| `base-unresolved` | `.harness/EvidenceGuard.fs:681` suppresses `MUT.base-unresolved` findings | `harness:evidence-guard.fail-base-unresolved` | [red](mutations/base-unresolved.red.txt) | [green](mutations/base-unresolved.green.txt) | red |
| `guards-full-history` | `.harness/WorkflowGuard.fs:511` disables the full-history checkout check | `harness:workflow-guard.fail-shallow-guards` | [red](mutations/guards-full-history.red.txt) | [green](mutations/guards-full-history.green.txt) | red |
| `frozen-at-head-only` | `.harness/EvidenceGuard.fs:165` replaces base freezing with head freezing | `harness:evidence-guard.fail-frozen-at-head-only` | [red](mutations/frozen-at-head-only.red.txt) | [green](mutations/frozen-at-head-only.green.txt) | red |

Observed red lines (excerpts; the logs are the authority):

- Every mutation makes its cited case `FAIL` and the filtered summary `SELF-TEST: FAIL`; the restored runs
  print `PASS <case> (MUT.<rule>)` or `PASS <case> (WF.guards-full-history)` and `SELF-TEST: PASS (1 cases)`.
- `frozen-at-head-only`: the head-frozen mutation makes the frozen-at-head fixture's stale `<old>` skip
  `MUT.old-text`, so `evidence-guard.fail-frozen-at-head-only` reports `0 findings` and fails; restoring the
  merge-base read gives `(MUT.old-text)`.

## Rejected 0004b batch (host-local judging artifact)

`Q:/repos/ghcp-wt/g0004b-mutation-logs-rejected/` was converted mechanically into the new header format in
a temporary tree (29 red logs, 29 green logs; never committed) and scanned with `EvidenceGuard.scan`.
The guard reported **74 findings**: **16 `MUT.duplicate-output`** and 58 `MUT.orphan-log` (the temp tree has
no evidence table). Transcript: [rejected-0004b.txt](0002c-mutation-evidence-guard/rejected-0004b.txt).
The duplicate rule groups the identical full-suite red outputs by their result/summary signature after
durations are stripped; this is the defect the goal exists to catch.

## 0002b legacy rename

The 0002b canonical table was rejected by the new guard with `MUT.format` (logs whose `commit:` line carries
` (dirty)` / a short SHA instead of a 40-hex SHA) and `MUT.commit-unknown` (pre-rebase SHAs not ancestors of
HEAD, with changed line content at HEAD). Per the contract's Legacy procedure, 0002b's mutations were not
re-run: its table header was renamed to
`| Id | Mutation | Test | Red log | Green log | Result (pre-0002c) |` and
`0002b-test-egress-guard.md` was added to `.harness/evidence-legacy.txt` with the rejecting rule ids in a
comment. No guard rule was weakened.

## Lifecycle backfill

Merged goals at base `ba31441`: `0001`, `0002`, `0003`, `0019`, `0002b` (from
`git log --first-parent ba31441 --format=%s` matching the squash-title regex; the local `main` and
`origin/main` refs both point at `ba31441`). Backfilled `Done` as the first word in both sources:
`0002-harness-completion` (table note kept after `Done`), `0003-github-auth-token-lifecycle`,
`0019-m365-broker-chain-winrt`, `0002b-test-egress-guard`, and `0002c-mutation-evidence-guard` (the merging PR
also appends its own stem). `.harness/evidence-frozen.txt` lists the five backfilled goals plus 0002c:
`0001-walking-skeleton`, `0002-harness-completion`, `0003-github-auth-token-lifecycle`,
`0002b-test-egress-guard`, `0002c-mutation-evidence-guard`, `0019-m365-broker-chain-winrt`.

- `git log --first-parent ba31441 --format=%s` produces:
  `feat: Goal 0002b test egress guard (#11)`, `feat: Goal 0019 ... (#8)`, `feat: Goal 0003 ... (#6)`,
  `feat: Goal 0002 ... (#4)`, `feat: Goal 0001 ... (#2)`.
- `MUT.lifecycle` reports 0 findings on the repo after the backfill.

## Gate and self-test runs

- `env -u CI NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1
  dotnet fsi build.fsx gate` — exit 0, `GATE: PASS`, **20 passed, 0 failed, 0 skipped** (349.46 s):
  build, format, harness-compile; all 13 guards 0 findings; `secrets`; `self-test` (144 cases);
  `test` (codec 131/0, host 146/0, egress clean); `test-aot` (JIT 131/0, AOT 131/0, 30.36 MB);
  `test-egress` (30 cases, default mode); `smoke` (16 checks).
- `env -u CI dotnet fsi build.fsx self-test` — exit 0, `SELF-TEST: PASS (144 cases)`; the 32 new
  cases are the 18 `evidence-guard.fail-<rule>`, `evidence-guard.pass`, the 9 extra
  `evidence-guard.*` cases (`fail-test-name-no-args`, `fail-test-name-args-differ`,
  `fail-test-name-class-unconfirmed`, `fail-frozen-at-head-only`, `squash-history`,
  `fail-lifecycle-merged-not-done`, `fail-lifecycle-done-note`, `fail-lifecycle-0001-missing`,
  `bootstrap`), the 2 `workflow-guard.fail-*` cases and the 2 `evidence-base.*` cases.
  Full output: [self-test.txt](0002c-mutation-evidence-guard/self-test.txt).
- `env -u CI dotnet fsi build.fsx evidence-guard` — exit 0, `EVIDENCE-GUARD: PASS`, 0 findings,
  `evidence base ba31441e41ead35b6adda9fff621ba84ce5172cc (source origin/main); 1 canonical
  table(s); 20 red row(s)`; `MUT.lifecycle` 0 findings after the backfill. Output:
  [evidence-guard.txt](0002c-mutation-evidence-guard/evidence-guard.txt).
- The PR and push CI run ids are not available in this local implement stage: the stage does not
  push or commit. The workflow changes (`fetch-depth: 0`, the `GHCP_EVIDENCE_BASE` resolve step and
  the `WF.guards-full-history` fixtures) are in the tree, and `workflow-guard` reports 0 findings.

## Residual risks and limits

- The implement stage leaves the tree uncommitted, so the mutation logs' snapshot commit is not an ancestor
  of `HEAD`; `MUT.commit-unknown` validates each old line against the working tree at `HEAD` instead of
  `git show <snapshot>:<path>`. The snapshot object is present in this local repository.
- The PR and push CI run ids cannot be recorded before the branch is pushed (the implement stage is
  local-only); the workflow changes (`fetch-depth: 0`, `GHCP_EVIDENCE_BASE` per event) are in the tree and
  `workflow-guard` passes.
- As documented in harness-and-ci.md, the guard proves each log is consistent, unique, anchored to a real
  line/commit and matches its row; it cannot prove a run happened with only that change applied. Reviewers
  still spot-check a row by re-running its command.
