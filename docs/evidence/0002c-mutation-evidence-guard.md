# Goal 0002c — mutation evidence guard — evidence

Contract: [goals/0002c-mutation-evidence-guard.md](../../goals/0002c-mutation-evidence-guard.md)
Design: [docs/design/harness-and-ci.md](../design/harness-and-ci.md)
Base commit is `ba31441e41ead35b6adda9fff621ba84ce5172cc` (`origin/main`; `.harness/evidence-frozen.txt`
is absent at the base, so the PR run reads the bootstrap intersection). The branch HEAD is the pushed
contract commit `090d7de746458a2328c85e1d769ca82cb766fd52`.
The original 20 pairs were re-recorded in clean detached worktrees on that pushed R1 input
`090d7de746458a2328c85e1d769ca82cb766fd52`, one replaced line per run. The five new proof
rows are not run against a pushed anchor containing those fixes: committing and pushing that
anchor are operator steps. Local review-stage mutation transcripts do not stand in for the
required anchored logs.

Host: Windows 11 `10.0.26300`, .NET SDK `11.0.101`, `win-x64`. Gates run with `env -u CI` because the host
exports `CI=true` while the pinned .NET 10 SDK `10.0.405` is not installed locally; `NuGetAudit=false` is
supplied only in the process environment for the restore/build commands, never in a repo file.

## Mutation proofs

One mutation per run. Each red log is the raw console output of the mutated working tree; each green log
is the restored re-run of the same command. The command is filtered to the cited self-test case with
`self-test --filter <case>` so the log prints the `FAIL`/`PASS <case>` result line and the harness summary
without unrelated case results. The original red bodies remain distinct; pending anchored pairs are
explicitly `not run`.

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| `log-missing` | `.harness/EvidenceGuard.fs:755` disables the log-missing check (`elif not (File.Exists fullPath)` -> `elif false`) | `harness:evidence-guard.fail-log-missing` | [red](0002c-mutation-evidence-guard/mutations/log-missing.red.txt) | [green](0002c-mutation-evidence-guard/mutations/log-missing.green.txt) | red |
| `log-name` | `.harness/EvidenceGuard.fs:752` disables the log-name check | `harness:evidence-guard.fail-log-name` | [red](0002c-mutation-evidence-guard/mutations/log-name.red.txt) | [green](0002c-mutation-evidence-guard/mutations/log-name.green.txt) | red |
| `not-run` | `.harness/EvidenceGuard.fs:732` disables the not-run check | `harness:evidence-guard.fail-not-run` | [red](0002c-mutation-evidence-guard/mutations/not-run.red.txt) | [green](0002c-mutation-evidence-guard/mutations/not-run.green.txt) | red |
| `orphan-log` | `.harness/EvidenceGuard.fs:932` disables the orphan-log check | `harness:evidence-guard.fail-orphan-log` | [red](0002c-mutation-evidence-guard/mutations/orphan-log.red.txt) | [green](0002c-mutation-evidence-guard/mutations/orphan-log.green.txt) | red |
| `format` | `.harness/EvidenceGuard.fs:763` disables the header-format check | `harness:evidence-guard.fail-format` | [red](0002c-mutation-evidence-guard/mutations/format.red.txt) | [green](0002c-mutation-evidence-guard/mutations/format.green.txt) | red |
| `single-change` | `.harness/EvidenceGuard.fs:791` disables the unsafe-path single-change check | `harness:evidence-guard.fail-single-change` | [red](0002c-mutation-evidence-guard/mutations/single-change.red.txt) | [green](0002c-mutation-evidence-guard/mutations/single-change.green.txt) | red |
| `mutation-cell` | `.harness/EvidenceGuard.fs:802` disables the Mutation-cell check | `harness:evidence-guard.fail-mutation-cell` | [red](0002c-mutation-evidence-guard/mutations/mutation-cell.red.txt) | [green](0002c-mutation-evidence-guard/mutations/mutation-cell.green.txt) | red |
| `commit-unknown` | `.harness/EvidenceGuard.fs:823` makes the non-ancestor comparison always equal `old` | `harness:evidence-guard.fail-commit-unknown` | [red](0002c-mutation-evidence-guard/mutations/commit-unknown.red.txt) | [green](0002c-mutation-evidence-guard/mutations/commit-unknown.green.txt) | red |
| `old-text` | `.harness/EvidenceGuard.fs:814` makes the `git show` comparison always equal `old` | `harness:evidence-guard.fail-old-text` | [red](0002c-mutation-evidence-guard/mutations/old-text.red.txt) | [green](0002c-mutation-evidence-guard/mutations/old-text.green.txt) | red |
| `header-mismatch` | `.harness/EvidenceGuard.fs:846` disables the red/green header mismatch check | `harness:evidence-guard.fail-header-mismatch` | [red](0002c-mutation-evidence-guard/mutations/header-mismatch.red.txt) | [green](0002c-mutation-evidence-guard/mutations/header-mismatch.green.txt) | red |
| `test-name` | `.harness/EvidenceGuard.fs:895` disables the filter/stack-frame class confirmation check | `harness:evidence-guard.fail-test-name` | [red](0002c-mutation-evidence-guard/mutations/test-name.red.txt) | [green](0002c-mutation-evidence-guard/mutations/test-name.green.txt) | red |
| `red-not-failed` | `.harness/EvidenceGuard.fs:899` disables the TUnit red `failed` line check | `harness:evidence-guard.fail-red-not-failed` | [red](0002c-mutation-evidence-guard/mutations/red-not-failed.red.txt) | [green](0002c-mutation-evidence-guard/mutations/red-not-failed.green.txt) | red |
| `green-not-passed` | `.harness/EvidenceGuard.fs:918` disables the green summary `failed > 0` check | `harness:evidence-guard.fail-green-not-passed` | [red](0002c-mutation-evidence-guard/mutations/green-not-passed.red.txt) | [green](0002c-mutation-evidence-guard/mutations/green-not-passed.green.txt) | red |
| `duplicate-output` | `.harness/EvidenceGuard.fs:968` suppresses `MUT.duplicate-output` findings | `harness:evidence-guard.fail-duplicate-output` | [red](0002c-mutation-evidence-guard/mutations/duplicate-output.red.txt) | [green](0002c-mutation-evidence-guard/mutations/duplicate-output.green.txt) | red |
| `size` | `.harness/EvidenceGuard.fs:770` suppresses `MUT.size` findings | `harness:evidence-guard.fail-size` | [red](0002c-mutation-evidence-guard/mutations/size.red.txt) | [green](0002c-mutation-evidence-guard/mutations/size.green.txt) | red |
| `noncanonical-table` | `.harness/EvidenceGuard.fs:294` disables the noncanonical-table check | `harness:evidence-guard.fail-noncanonical-table` | [red](0002c-mutation-evidence-guard/mutations/noncanonical-table.red.txt) | [green](0002c-mutation-evidence-guard/mutations/noncanonical-table.green.txt) | red |
| `lifecycle` | `.harness/EvidenceGuard.fs:644` disables the three-source lifecycle consistency check | `harness:evidence-guard.fail-lifecycle` | [red](0002c-mutation-evidence-guard/mutations/lifecycle.red.txt) | [green](0002c-mutation-evidence-guard/mutations/lifecycle.green.txt) | red |
| `base-unresolved` | `.harness/EvidenceGuard.fs:681` suppresses `MUT.base-unresolved` findings | `harness:evidence-guard.fail-base-unresolved` | [red](0002c-mutation-evidence-guard/mutations/base-unresolved.red.txt) | [green](0002c-mutation-evidence-guard/mutations/base-unresolved.green.txt) | red |
| `guards-full-history` | `.harness/WorkflowGuard.fs:511` disables the full-history checkout check | `harness:workflow-guard.fail-shallow-guards` | [red](0002c-mutation-evidence-guard/mutations/guards-full-history.red.txt) | [green](0002c-mutation-evidence-guard/mutations/guards-full-history.green.txt) | red |
| `frozen-at-head-only` | `.harness/EvidenceGuard.fs:165` replaces base freezing with head freezing | `harness:evidence-guard.fail-frozen-at-head-only` | [red](0002c-mutation-evidence-guard/mutations/frozen-at-head-only.red.txt) | [green](0002c-mutation-evidence-guard/mutations/frozen-at-head-only.green.txt) | red |
| `legacy-entry` | `.harness/EvidenceLifecycle.fs:282` admits entries absent from the base list | `harness:evidence-guard.fail-legacy-entry-appended` | not run | not run | not run |
| `red-harness` | `.harness/EvidenceGuard.fs:379` disables the harness red result check | `harness:evidence-guard.fail-red-not-failed-harness` | not run | not run | not run |
| `green-harness` | `.harness/EvidenceGuard.fs:385` disables the harness green result check | `harness:evidence-guard.fail-green-not-passed-harness` | not run | not run | not run |
| `result-column` | `.harness/EvidenceLog.fs:138` trims leading whitespace before recognizing a harness result | `harness:evidence-guard.fail-red-indented` | not run | not run | not run |
| `signature-assertion` | `.harness/EvidenceLog.fs:272` omits failure assertion text from the signature | `harness:evidence-guard.pass` | not run | not run | not run |

Observed red lines (excerpts; the logs are the authority):

- Every mutation makes its cited case `FAIL` and the filtered summary `SELF-TEST: FAIL`; the restored runs
  print `PASS <case> (MUT.<rule>)` or `PASS <case> (WF.guards-full-history)` and `SELF-TEST: PASS (1 cases)`.
- `frozen-at-head-only`: the head-frozen mutation makes the frozen-at-head fixture's stale `<old>` skip
  `MUT.old-text`, so `evidence-guard.fail-frozen-at-head-only` reports `0 findings` and fails; restoring the
  merge-base read gives `(MUT.old-text)`.

## Rejected 0004b batch (host-local judging artifact)

`Q:/repos/ghcp-wt/g0004b-mutation-logs-rejected/` was projected into a temporary canonical
table with 29 pairs and scanned with the r1 F# implementation. Raw result bodies were not edited.
The findings and signature groups, including the run with annotations, are in the
[calibration transcript](0002c-mutation-evidence-guard/rejected-0004b.txt).
The synthetic headers and citations are for judging the duplicate rule only, not evidence
that those mutations were run. The focused `fail-shared-signature-group` fixture separately
proves that annotations cannot admit a group run when its other checks pass.

## Clause fixtures

Fixture names are relative to `evidence-guard.` unless prefixed `workflow-guard.` or `evidence-base.`.
Generated fixtures live in `SelfTestEvidence.fs`; static fixtures are under
`.harness/fixtures/evidence-guard/`. Every clause in the contract's Scope table maps to a
fixture that produces its rule id through that clause; passing fixtures assert the positive
half of the clause.

| Rule | Clause | Fixture(s) |
|---|---|---|
| `MUT.log-missing` | cited red or green log absent | `fail-log-missing`, `fail-log-missing-green` |
| `MUT.log-name` | canonical link relative to the `.md` directory; r0, `./`, `..`, absolute, drive, URL, anchor, wrong color, wrong goal stem, invalid id rejected | `fail-log-name`, `fail-log-name-{r0-link,dot,parent,absolute,drive,url,anchor,wrong-color,goal,id}` |
| `MUT.not-run` | not-run row must say `not run` in both cells and Result | `fail-not-run`, `fail-not-run-missing-green` |
| `MUT.not-run` | not-run row cites a log; invalid Result | `fail-not-run-cites-log`, `fail-not-run-invalid-result` |
| `MUT.orphan-log` | uncited file under `mutations/`; legacy directories excluded | `fail-orphan-log`; `legacy-excluded-from-log-scans` |
| `MUT.format` | commit header malformed/non-40-hex | `fail-format`, `fail-format-sha` |
| `MUT.format` | command missing or empty | `fail-format-missing-command`, `fail-format-empty-command` |
| `MUT.format` | `mutation:`, `- `, `+ `, green `restored:` missing | `fail-format-missing-{mutation,old,new,restored}` |
| `MUT.format` | CR bytes or invalid UTF-8 | `fail-format-cr`, `fail-format-utf8` |
| `MUT.single-change` | more than one `path:line`; second `-`/`+` pair | `fail-single-change-two-specs`, `fail-single-change-second-pair` |
| `MUT.single-change` | `old == new`; absolute, `..`, outside allowed prefixes | `fail-single-change-same`, `fail-single-change-{absolute,parent}`, `fail-single-change` |
| `MUT.mutation-cell` | Mutation cell lacks line 3's `path:line` | `fail-mutation-cell` |
| `MUT.commit-unknown` | non-ancestor commit and HEAD line differs; frozen/base skip; HEAD-line fallback accepted | `fail-commit-unknown`; `fail-frozen-at-head-only`; `evidence-guard.pass` |
| `MUT.old-text` | `git show` line differs; frozen skip; base vs head freeze | `fail-old-text`; `evidence-guard.pass`; `fail-frozen-at-head-only`, `squash-history` |
| `MUT.header-mismatch` | green commit, command or restored differs | `fail-header-mismatch`, `fail-header-mismatch-{sha,command,restored}` |
| `MUT.test-name` | cite grammar; bare parameterized Method; args differ; class unconfirmed | `fail-test-name-grammar`, `fail-test-name-no-args`, `fail-test-name-args-differ`, `fail-test-name`, `fail-test-name-class-unconfirmed` |
| `MUT.test-name` | class confirmed by filter or stack frame; multiple cites; exact ANSI/duration display | `fail-red-not-failed` (filter), `class-confirmed-by-stack-frame`, `two-cites`, `exact-tunit-name-with-ansi` |
| `MUT.red-not-failed` | TUnit/harness result missing or wrong; contradictory/duplicate/indented; summary `failed: 0` | `fail-red-not-failed`, `fail-red-not-failed-harness`, `fail-red-{contradictory,duplicate-status,indented,indented-tunit,summary-zero}` |
| `MUT.green-not-passed` | TUnit/harness result missing or wrong; contradictory/skipped/indented; summary `failed > 0` | `fail-green-not-passed`, `fail-green-not-passed-harness`, `fail-green-{contradictory,skipped-and-passed,indented-harness,indented-tunit}` |
| `MUT.duplicate-output` | identical signature; reordered entries; GUID/hex/duration/stack/from normalization; assertions and paths separate | `fail-duplicate-output`, `fail-duplicate-output-{reordered,guids,hex,durations,stack,from}`, `distinct-assertions`, `distinct-paths` |
| `MUT.duplicate-output` | admissible shared signature and every admissibility condition | `shared-signature`, `fail-shared-signature-{group,same-mutation,self,unknown,same-change,tunit-summary}`; legacy directory excluded: `legacy-excluded-from-log-scans` |
| `MUT.legacy-entry` | missing reason; absent at base; unmerged goal; appended entry; removal allowed | `fail-legacy-entry`, `fail-legacy-entry-{new-file,unmerged-goal,appended}`, `legacy-removal` |
| `MUT.legacy-entry` | bootstrap exact list and 0004 fallback; unresolved-base existence and skipped checks | `legacy-bootstrap`, `fail-legacy-bootstrap-{missing,extra}`, `legacy-bootstrap-0004-fallback`, `fail-legacy-bootstrap-0004-reason`, `legacy-unresolved-existing`, `fail-legacy-unresolved-missing` |
| `MUT.size` | byte limit, line limit, malformed or adjacent trim marker | `fail-size-byte-limit`, `fail-size-line-limit`, `fail-size`, `fail-size-adjacent-markers` |
| `MUT.noncanonical-table` | noncanonical Mutation header; legacy canonical; heading without table; wrong section; renamed column; stray log links (prose, reference, Test cell, `/mutations/` target); legacy skip | `fail-noncanonical-table`, `fail-noncanonical-{legacy-canonical,heading-only,wrong-section,renamed-column,stray-log-link,reference-link,link-in-test-cell,mutations-link}`, `legacy-excluded-from-log-scans` |
| `MUT.lifecycle` | sources disagree; `done` case typo; merged not Done; first-word note; Done absent from frozen list; consistent notes; lowercase `goal` not merged | `fail-lifecycle`, `fail-lifecycle-{case,table-case,merged-not-done,done-note,0001-missing}`, `evidence-guard.pass`, `lowercase-goal-not-merged` |
| `MUT.base-unresolved` | env set unresolvable; no merge base; env wins; unset WARN | `fail-base-unresolved`, `fail-base-unrelated-history`, `evidence-base.env-wins`, `evidence-base.unset-warn` |
| `WF.guards-full-history` | `fetch-depth: 0`; PR base expression; four tokens in one `run:` block; no `${{` in that block | `workflow-guard.fail-shallow-guards`, `workflow-guard.fail-no-evidence-base`, `workflow-guard.fail-evidence-base-split`, `workflow-guard.fail-evidence-base-interpolated` |

## In-flight lanes

The calibration transcript lists both lane-owned and inherited findings in the temporary merges.
Goal 0004's follow-up after it merges is deferred by the operator for this round; no 0004 log
has been changed. Re-run `r4fix-01b` and `r5fix-01b` on the rebased main with per-case filters,
then record the new commit and reason for each row.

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

## Gate and self-test runs (fix round 1)

- `env -u CI NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1
  dotnet fsi build.fsx gate` — exit 0, `GATE: PASS`, **20 passed, 0 failed, 0 skipped**:
  build, format, harness-compile; all 13 guards 0 findings; `secrets`; `self-test` (237 cases);
  `test` (codec 131/0, host 146/0, egress clean); `test-aot` (JIT 131/0, AOT 131/0, 30.36 MB);
  `test-egress` (30 cases, default mode); `smoke` (16 checks). The LOC ratchet has no entries:
  `EvidenceGuard.fs` split into `EvidenceLog.fs` (290), `EvidenceLifecycle.fs` (294) and
  `EvidenceGuard.fs` (536), and `SelfTest.fs` shrank to 780.
- `env -u CI dotnet fsi build.fsx self-test` — exit 0, `SELF-TEST: PASS (237 cases)`.
  Relative to `ba31441` (112 cases) the tree adds 125 case lines: the 32 implementation cases,
  the 24 r1/r5 cases listed in the contract, and 69 extra clause fixtures mapped in the
  clause table above. Relative to `090d7de` (144 cases), the fix round adds 93 cases.
  Full output: [self-test.txt](0002c-mutation-evidence-guard/self-test.txt).
- `env -u CI dotnet fsi build.fsx evidence-guard` — exit 0, `EVIDENCE-GUARD: PASS`, 0 findings,
  `evidence base ba31441e41ead35b6adda9fff621ba84ce5172cc (source origin/main); 1 canonical
  table(s); 20 red row(s); INFO 0 rows accepted via HEAD-line fallback; WARN squash title does not
  mark goal 0002c-mutation-evidence-guard merged`; `MUT.lifecycle` 0 findings after the backfill.
  The 20 anchored rows are the original 20 pairs; the five clause rows remain `not run` pending a
  pushed commit containing the fix. Output:
  [evidence-guard.txt](0002c-mutation-evidence-guard/evidence-guard.txt).
- The PR and push CI run ids are not available in this local fix stage: the stage does not
  commit or push. The workflow changes (`fetch-depth: 0`, the `GHCP_EVIDENCE_BASE` resolve step,
  `REF` via `env:`) are in the tree, and `workflow-guard` reports 0 findings.

## Residual risks and limits

- Review-stage local mutations do not satisfy the five missing pushed-anchor pairs. The final
  PR and post-squash CI runs must be recorded by the operator.
- The PR and push CI run ids cannot be recorded before the branch is pushed (the implement stage is
  local-only); the workflow changes (`fetch-depth: 0`, `GHCP_EVIDENCE_BASE` per event) are in the tree and
  `workflow-guard` passes.
- As documented in harness-and-ci.md, the guard proves each log is consistent, unique, anchored to a real
  line/commit and matches its row; it cannot prove a run happened with only that change applied. Reviewers
  still spot-check a row by re-running its command.
