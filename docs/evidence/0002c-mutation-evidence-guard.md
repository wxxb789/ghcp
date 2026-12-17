# Goal 0002c — mutation evidence guard — evidence

Contract: [goals/0002c-mutation-evidence-guard.md](../../goals/0002c-mutation-evidence-guard.md)
Design: [docs/design/harness-and-ci.md](../design/harness-and-ci.md)
Base commit is `4c61a977519d301471a1dbcb45864339dbe42506` (`origin/main`; `.harness/evidence-frozen.txt`
is absent at the base, so the PR run reads the bootstrap intersection). The merged head is
`6ebaddb007d879fd65dfc1907f6d66ec7c8e7878`, the merge of `origin/main` (`4c61a97`) into the branch tip
`1221ec8e7c2fd083ffd9b876a5f510bad8bc1b3a`.
The original 20 pairs were re-recorded in clean detached worktrees on the pushed R1 input
`090d7de746458a2328c85e1d769ca82cb766fd52`; the five clause pairs were recorded in a clean detached
worktree on the pushed commit `1221ec8e7c2fd083ffd9b876a5f510bad8bc1b3a`, whose touched lines equal
the merged head. One replaced line per run.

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
| `legacy-entry` | `.harness/EvidenceLifecycle.fs:282` admits entries absent from the base list | `harness:evidence-guard.fail-legacy-entry-appended` | [red](0002c-mutation-evidence-guard/mutations/legacy-entry.red.txt) | [green](0002c-mutation-evidence-guard/mutations/legacy-entry.green.txt) | red |
| `red-harness` | `.harness/EvidenceGuard.fs:379` disables the harness red result check | `harness:evidence-guard.fail-red-not-failed-harness` | [red](0002c-mutation-evidence-guard/mutations/red-harness.red.txt) | [green](0002c-mutation-evidence-guard/mutations/red-harness.green.txt) | red |
| `green-harness` | `.harness/EvidenceGuard.fs:385` disables the harness green result check | `harness:evidence-guard.fail-green-not-passed-harness` | [red](0002c-mutation-evidence-guard/mutations/green-harness.red.txt) | [green](0002c-mutation-evidence-guard/mutations/green-harness.green.txt) | red |
| `result-column` | `.harness/EvidenceLog.fs:138` trims leading whitespace before recognizing a harness result | `harness:evidence-guard.fail-red-indented` | [red](0002c-mutation-evidence-guard/mutations/result-column.red.txt) | [green](0002c-mutation-evidence-guard/mutations/result-column.green.txt) | red |
| `signature-assertion` | `.harness/EvidenceLog.fs:272` omits failure assertion text from the signature | `harness:evidence-guard.pass` | [red](0002c-mutation-evidence-guard/mutations/signature-assertion.red.txt) | [green](0002c-mutation-evidence-guard/mutations/signature-assertion.green.txt) | red |
| `shared-signature-cross-file` | `.harness/EvidenceGuard.fs:486` neuters the same-evidence-file admissibility check (`= 1` -> `>= 1`) | `harness:evidence-guard.fail-shared-signature-cross-file` | [red](0002c-mutation-evidence-guard/mutations/shared-signature-cross-file.red.txt) | [green](0002c-mutation-evidence-guard/mutations/shared-signature-cross-file.green.txt) | red |
| `shared-signature-other-rule` | `.harness/EvidenceGuard.fs:443` admits rows with other-rule findings into the clean-row set (`findings.Count = before` -> `true`) | `harness:evidence-guard.fail-shared-signature-other-rule` | [red](0002c-mutation-evidence-guard/mutations/shared-signature-other-rule.red.txt) | [green](0002c-mutation-evidence-guard/mutations/shared-signature-other-rule.green.txt) | red |
| `shared-signature-multi-cite` | `.harness/EvidenceGuard.fs:494` admits a multi-cite row (`[ cite ]` -> `cites`) | `harness:evidence-guard.fail-shared-signature-multi-cite` | [red](0002c-mutation-evidence-guard/mutations/shared-signature-multi-cite.red.txt) | [green](0002c-mutation-evidence-guard/mutations/shared-signature-multi-cite.green.txt) | red |
| `trim-marker-rejection` | `.harness/EvidenceLog.fs:313` disables the trim-marker detector (`let markerLike ...` -> `let markerLike (_: string) = false`) | `harness:evidence-guard.fail-trim-anywhere` | [red](0002c-mutation-evidence-guard/mutations/trim-marker-rejection.red.txt) | [green](0002c-mutation-evidence-guard/mutations/trim-marker-rejection.green.txt) | red |
| `duplicate-field-check` | `.harness/EvidenceLog.fs:248` bypasses the summary block completeness/duplicate check (`match blocks \|> List.tryFind ...` -> `match None with`) | `harness:evidence-guard.fail-duplicate-summary-field` | [red](0002c-mutation-evidence-guard/mutations/duplicate-field-check.red.txt) | [green](0002c-mutation-evidence-guard/mutations/duplicate-field-check.green.txt) | red |
| `summary-count-check` | `.harness/EvidenceLog.fs:269` removes all summary count/status findings (`problem` -> `None`) | `harness:evidence-guard.fail-summary-count-mismatch` | [red](0002c-mutation-evidence-guard/mutations/summary-count-check.red.txt) | [green](0002c-mutation-evidence-guard/mutations/summary-count-check.green.txt) | red |
| `mixed-runner-count-check` | `.harness/EvidenceLog.fs:265` gates the harness summary check on harness output again (`(buildScriptInvocations command > 0 \|\| hasHarness \|\| not report.Harness.IsEmpty)` -> `(hasHarness \|\| not report.Harness.IsEmpty)`) | `harness:evidence-guard.fail-mixed-runner-missing-harness` | [red](0002c-mutation-evidence-guard/mutations/mixed-runner-count-check.red.txt) | [green](0002c-mutation-evidence-guard/mutations/mixed-runner-count-check.green.txt) | red |

Observed red lines (excerpts; the logs are the authority):

- Every mutation makes its cited case `FAIL` and prints `SELF-TEST: FAIL`; the restored runs print
  `PASS <case> (...)` and `SELF-TEST: PASS (1 cases)`. The guard-expectation cases print the finding list
  (`(MUT.<rule>)` or `(WF.guards-full-history)`); the self-test evidence cases print their detail
  (`(expected [...]; got [...])`), except `evidence-guard.pass` which prints `(0 findings)`.
- The five r2 clause pairs: `legacy-entry` (`fail-legacy-entry-appended` red `expected ["MUT.legacy-entry"]; got []`),
  `red-harness` (`fail-red-not-failed-harness` red `expected ["MUT.red-not-failed"]; got []`), `green-harness`
  (`fail-green-not-passed-harness` red `expected ["MUT.green-not-passed"]; got []`), `result-column`
  (`fail-red-indented` red `expected ["MUT.red-not-failed"]; got []`), and `signature-assertion` (`pass` red
  `0 findings; evidence-guard.distinct-assertions: expected []; got ["MUT.duplicate-output"; "MUT.duplicate-output"]`).
- The three shared-signature clause pairs: `fail-shared-signature-cross-file` red
  `expected ["MUT.duplicate-output"; "MUT.duplicate-output"]; got []`, `fail-shared-signature-other-rule` red
  `expected ["MUT.duplicate-output"; "MUT.duplicate-output"; "MUT.green-not-passed"]; got ["MUT.green-not-passed"]`,
  and `fail-shared-signature-multi-cite` red `expected ["MUT.duplicate-output"; "MUT.duplicate-output"]; got []`.
- `trim-marker-rejection`: disabling the detector accepts markers anywhere, so
  `evidence-guard.fail-trim-anywhere` red reports `expected ["MUT.size"; "MUT.size"]; got []` and fails;
  restoring it prints `expected ["MUT.size"; "MUT.size"]; got ["MUT.size"; "MUT.size"]`.
- `duplicate-field-check`: bypassing the block completeness/duplicate check lets the repeated `failed:`
  field last-win, so `evidence-guard.fail-duplicate-summary-field` red reports
  `expected ["MUT.green-not-passed"]; got []` and fails; restoring it prints
  `expected ["MUT.green-not-passed"]; got ["MUT.green-not-passed"]`.
- `summary-count-check`: returning `None` silently accepts a summary count mismatch, so
  `evidence-guard.fail-summary-count-mismatch` red reports `expected ["MUT.red-not-failed"]; got []` and fails;
  restoring it prints `expected ["MUT.red-not-failed"]; got ["MUT.red-not-failed"]`.
- `mixed-runner-count-check`: gating the harness summary check on harness output again accepts a
  mixed-runner red log that omits the failing `build.fsx` output, so
  `evidence-guard.fail-mixed-runner-missing-harness` red reports
  `expected ["MUT.red-not-failed"]; got []` and fails; restoring it prints
  `expected ["MUT.red-not-failed"]; got ["MUT.red-not-failed"]`.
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
| `MUT.red-not-failed` | missing or partial red run summary (TUnit fields or harness `SELF-TEST` line; TUnit `failed: 0`; duplicated summary field) | `fail-missing-summary`, `fail-missing-selftest`, `fail-duplicate-summary-field` |
| `MUT.green-not-passed` | missing or partial green run summary (TUnit fields or harness `SELF-TEST` line; duplicated summary field) | `fail-partial-summary`, `fail-duplicate-summary-field` |
| `MUT.red-not-failed` | one complete summary per invocation: TUnit/harness summary count mismatch | `fail-summary-count-mismatch`, `fail-selftest-count-mismatch` |
| `MUT.green-not-passed` | one complete summary per invocation: hidden multi-run (Opus H1) | `fail-multirun-hidden-run`; `pass-multirun-complete` |
| `MUT.red-not-failed` | one complete summary per invocation: mixed-runner command omits all harness output (Codex P2) | `fail-mixed-runner-missing-harness` |
| `MUT.green-not-passed` | one complete summary per invocation: mixed-runner command omits all TUnit output (Codex P2) | `fail-mixed-runner-missing-tunit`; `pass-mixed-runner-complete` |
| `MUT.size` | byte limit, line limit, malformed trim marker | `fail-size-byte-limit`, `fail-size-line-limit`, `fail-size` |
| `MUT.size` | trim marker anywhere: ANSI-wrapped in assertion block, passing noise, indented after summary, summary block, header | `fail-trim-anywhere`, `fail-trim-anywhere-indented`, `fail-trim-anywhere-summary`, `fail-trim-anywhere-header` |
| `MUT.duplicate-output` | identical signature; reordered entries; GUID/hex/duration/stack/from normalization; assertions and paths separate | `fail-duplicate-output`, `fail-duplicate-output-{reordered,guids,hex,durations,stack,from}`, `distinct-assertions`, `distinct-paths` |
| `MUT.duplicate-output` | admissible shared signature positive case; legacy directory excluded from log scans | `shared-signature`; `legacy-excluded-from-log-scans` |
| `MUT.duplicate-output` | admissible shared signature: every member's row is in the same evidence file | `fail-shared-signature-cross-file` |
| `MUT.duplicate-output` | admissible shared signature: `Result` cell is `red; shared-signature: <Id>` naming another member of the group | `shared-signature`, `fail-shared-signature-{self,unknown}` |
| `MUT.duplicate-output` | admissible shared signature: pairwise different `mutation:` `path:line` values and pairwise different `- `/`+ ` lines | `fail-shared-signature-{same-mutation,same-change}` |
| `MUT.duplicate-output` | admissible shared signature: exactly one failed result line (`failed`/`FAIL`), TUnit summary `failed: 1`, and that failed line is the row's single cite (name match enforced by `MUT.red-not-failed`) | `fail-shared-signature-{group,tunit-summary,multi-cite}`; `fail-red-not-failed-harness` |
| `MUT.duplicate-output` | admissible shared signature: each member passes every other rule | `fail-shared-signature-other-rule` (member with `MUT.green-not-passed`: `fail-green-not-passed-harness`) |
| `MUT.legacy-entry` | missing reason; absent at base; unmerged goal; appended entry; removal allowed | `fail-legacy-entry`, `fail-legacy-entry-{new-file,unmerged-goal,appended}`, `legacy-removal` |
| `MUT.legacy-entry` | bootstrap exact list and 0004 fallback; unresolved-base existence and skipped checks | `legacy-bootstrap`, `fail-legacy-bootstrap-{missing,extra}`, `legacy-bootstrap-0004-fallback`, `fail-legacy-bootstrap-0004-reason`, `legacy-unresolved-existing`, `fail-legacy-unresolved-missing` |
| `MUT.noncanonical-table` | noncanonical Mutation header; legacy canonical; heading without table; wrong section; renamed column; stray log links (prose, reference, Test cell, `/mutations/` target); legacy skip | `fail-noncanonical-table`, `fail-noncanonical-{legacy-canonical,heading-only,wrong-section,renamed-column,stray-log-link,reference-link,link-in-test-cell,mutations-link}`, `legacy-excluded-from-log-scans` |
| `MUT.lifecycle` | sources disagree; `done` case typo; merged not Done; first-word note; Done absent from frozen list; consistent notes; lowercase `goal` not merged | `fail-lifecycle`, `fail-lifecycle-{case,table-case,merged-not-done,done-note,0001-missing}`, `evidence-guard.pass`, `lowercase-goal-not-merged` |
| `MUT.base-unresolved` | env set unresolvable; no merge base; env wins; unset WARN | `fail-base-unresolved`, `fail-base-unrelated-history`, `evidence-base.env-wins`, `evidence-base.unset-warn` |
| `WF.guards-full-history` | `fetch-depth: 0`; PR base expression; four tokens in one `run:` block; no `${{` in that block | `workflow-guard.fail-shallow-guards`, `workflow-guard.fail-no-evidence-base`, `workflow-guard.fail-evidence-base-split`, `workflow-guard.fail-evidence-base-interpolated` |

## In-flight lanes

The calibration transcript lists both lane-owned and inherited findings in the temporary merges.
Goal 0004 merged to `main` as `4c61a97` (PR #9); this branch merged `origin/main` into
`feat/0002c-mutation-evidence-guard` at `6ebaddb0` (merge, not rebase). The guard on the merged tree
reported 84 findings against 0004's 84-row table (83 red, 1 not run): 13 `MUT.test-name` (prose or comma-separated Test
cells), 32 `MUT.log-name` and 32 `MUT.orphan-log` (16 `r11fix-*`/`r12fix-01` rows whose log files carried
descriptive names different from the row Id), 4 `MUT.format` and 1 `MUT.single-change` (`catalog-utf16`
had a three-line mutation, and `null-entry.green`/`proxy-credential-key.green` carried red headers), and
2 `MUT.green-not-passed` (`r4fix-01b`/`r5fix-01b` green logs lacked per-test result lines).

Migration kept 0004 canonical:

- Renamed the 16 suffixed log pairs to `<Id>.{red,green}.txt` and rewrote their links, and replaced every
  prose/comma Test cell with the exact display-name cites from the logs (no log body edited).
- Re-ran the 5 rows whose logs failed the guard on the merged head `6ebaddb0` (one mutation per run,
  fresh raw logs). TUnit 1.94.1's `--treenode-filter` path is `/Assembly/Namespace/Class/Method` and
  cannot select one `[Arguments]` row (an arguments filter runs zero tests), so the two
  `VerboseDumpMasksEditorVersionUrlUserInfoOnBothStreams` rows select their cited row with
  `--filter-uid` because a class/method filter runs all 15 parameter rows and its output exceeds the
  cap. After trimming was removed (fix round 6), all ten logs of these five pairs were re-run raw
  and complete on `7a914dd`; every log keeps every result line, failed assertion block, stack frame
  and summary. All ten logs are within 64 KiB and 600 lines.

| Re-run row | Previous `commit:` | New `commit:` | Reason |
|---|---|---|---|
| `r4fix-01b` | `6ebaddb007d879fd65dfc1907f6d66ec7c8e7878` | `7a914dd7b57e66035c0f7489ac2fbfbfd9a7e375` | trim markers removed; single cited row selected with `--filter-uid` |
| `r5fix-01b` | `6ebaddb007d879fd65dfc1907f6d66ec7c8e7878` | `7a914dd7b57e66035c0f7489ac2fbfbfd9a7e375` | trim markers removed; single cited row selected with `--filter-uid` |
| `catalog-utf16` | `6ebaddb007d879fd65dfc1907f6d66ec7c8e7878` | `7a914dd7b57e66035c0f7489ac2fbfbfd9a7e375` | trim markers removed; complete raw output re-run |
| `null-entry` | `6ebaddb007d879fd65dfc1907f6d66ec7c8e7878` | `7a914dd7b57e66035c0f7489ac2fbfbfd9a7e375` | trim markers removed; complete raw output re-run |
| `proxy-credential-key` | `6ebaddb007d879fd65dfc1907f6d66ec7c8e7878` | `7a914dd7b57e66035c0f7489ac2fbfbfd9a7e375` | trim markers removed; complete raw output re-run |

`evidence-guard` then reports 0 findings over both canonical tables (0004 and 0002c).

## 0002b legacy rename

The 0002b canonical table was rejected by the new guard with `MUT.format` (logs whose `commit:` line carries
` (dirty)` / a short SHA instead of a 40-hex SHA) and `MUT.commit-unknown` (pre-rebase SHAs not ancestors of
HEAD, with changed line content at HEAD). Per the contract's Legacy procedure, 0002b's mutations were not
re-run: its table header was renamed to
`| Id | Mutation | Test | Red log | Green log | Result (pre-0002c) |` and
`0002b-test-egress-guard.md` was added to `.harness/evidence-legacy.txt` with the rejecting rule ids in a
comment. No guard rule was weakened.

## Lifecycle backfill

Base commit `4c61a977519d301471a1dbcb45864339dbe42506` (`origin/main`). `git log --first-parent
4c61a977519d301471a1dbcb45864339dbe42506 --format=%s` matches the squash-title regex for `0001`,
`0002`, `0003`, `0019`, `0002b` and `0004` (`feat: Goal 0004 config pipeline, model catalog, operator
routes, env proxy, banner and drain (#9)`); other subjects (`docs: ...`, `chore: ...`) do not match.
Backfilled the first word `Done` in both sources for 0002, 0003, 0019, 0002b, 0004 and 0002c (existing
table notes kept after `Done`; `0004` goal file is `Status: Done (merged in #9)` and its table cell is
`Done (merged in #9)`).
`.harness/evidence-frozen.txt` lists the merged goals plus 0002c:
`0001-walking-skeleton`, `0002-harness-completion`, `0003-github-auth-token-lifecycle`,
`0002b-test-egress-guard`, `0002c-mutation-evidence-guard`, `0004-config-catalog-operator-routes`,
`0019-m365-broker-chain-winrt`.
On 0002c's PR the base has no frozen list, so the bootstrap frozen set is the head list intersected
with merged goals at the base: the six merged goals; 0002c is not frozen and its own logs run the
content rules.

- `git log --first-parent 4c61a97 --format=%s` produces:
  `feat: Goal 0004 ... (#9)`, `feat: Goal 0002b test egress guard (#11)`, `feat: Goal 0019 M365 broker
  chain and WinRT backend (#8)`, `feat: Goal 0003 auth, credential store, token lifecycle, import (#6)`,
  `feat: Goal 0002 harness completion (guards, AOT codec tests, bench stats/report) (#4)`,
  `feat: Goal 0001 walking skeleton (AOT chat forward, F# harness, CI, first bench row) (#2)`.
- `MUT.lifecycle` reports 0 findings on the repo after the backfill.

## Gate and self-test runs (fix round 6, no trimming and per-invocation summaries)

- Removed log trimming entirely: any `[... <n> lines trimmed ...]`-like marker anywhere
  (headers, output, ANSI-wrapped or indented
  included) is `MUT.size`. Summary parsing now rejects duplicated fields, requires one complete
  `Test run summary:` block per `dotnet test` invocation and one harness verdict line per
  `build.fsx` invocation. Fixtures replaced the deleted allowlist cases with `fail-trim-anywhere`,
  `fail-trim-anywhere-indented`, `fail-trim-anywhere-summary`, `fail-trim-anywhere-header`,
  `fail-multirun-hidden-run`, `fail-summary-count-mismatch`, `fail-selftest-count-mismatch`,
  `fail-duplicate-summary-field` and `pass-multirun-complete`.
- All ten 0004 logs that contained trim markers (`catalog-utf16`, `null-entry`,
  `proxy-credential-key`, `r4fix-01b`, `r5fix-01b`) were re-run raw and complete on `7a914dd`;
  red exits were 2, green exits 0, and every log is within 64 KiB and 600 lines. The two
  `VerboseDumpMasksEditorVersionUrlUserInfoOnBothStreams` rows use `--filter-uid` to select their
  cited parameterized row (15-row output exceeds the cap).
- The three deleted mutation rows were replaced by `trim-marker-rejection`
  (`.harness/EvidenceLog.fs:315`, `markerLike` disabled -> `fail-trim-anywhere` red
  `expected ["MUT.size"; "MUT.size"]; got []`), `duplicate-field-check`
  (`.harness/EvidenceLog.fs:250`, block completeness/duplicate match bypassed ->
  `fail-duplicate-summary-field` red `expected ["MUT.green-not-passed"]; got []`) and
  `summary-count-check` (`.harness/EvidenceLog.fs:271`, `problem` -> `None` ->
  `fail-summary-count-mismatch` red `expected ["MUT.red-not-failed"]; got []`), all initially with
  `commit: 7a914dd7b57e66035c0f7489ac2fbfbfd9a7e375` and green re-runs printing `PASS` /
  `SELF-TEST: PASS (1 cases)`. Fix round 7 re-recorded all three and added the
  `mixed-runner-count-check` row on the committed guard+fixture tree (see below); the 0002c table
  now has 32 red rows and 0004 keeps 83 red rows plus 1 `not run`.
- `env -u CI NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1
  dotnet fsi build.fsx self-test` — exit 0, `SELF-TEST: PASS (252 cases)`.
- `env -u CI NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1
  dotnet fsi build.fsx evidence-guard` — exit 0, `EVIDENCE-GUARD: PASS`, 0 findings,
  `evidence base 4c61a977519d301471a1dbcb45864339dbe42506 (source origin/main); 2 canonical
  table(s); 114 red row(s); INFO 0 rows accepted via HEAD-line fallback; WARN squash title does not
  mark goal 0002c-mutation-evidence-guard merged`.
- `git add -A` on the fix tree, then `CI=false NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1
  TESTINGPLATFORM_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx gate` — exit 0, `GATE: PASS`,
  **20 passed, 0 failed, 0 skipped**: build, format, harness-compile; all 13 guards 0 findings
  (`evidence-guard`: 2 canonical tables, 114 red rows, 0 findings, `INFO 0 rows accepted via
  HEAD-line fallback`); `secrets`; `self-test` (252 guard cases); `test` (codec 288/0, host 281/0,
  egress clean); `test-aot` (JIT 288/0, AOT 288/0); `test-egress` (30 cases, default mode); `smoke`
  (20 checks). `loc-guard`: 0 findings, 329 source files.

## Gate and self-test runs (fix round 3, merged with 0004)

- `env -u CI NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1
  dotnet fsi build.fsx gate` — exit 0, `GATE: PASS`, **20 passed, 0 failed, 0 skipped**:
  build, format, harness-compile; all 13 guards 0 findings (`evidence-guard`: 2 canonical tables,
  111 red rows, 0 findings, `INFO 0 rows accepted via HEAD-line fallback`); `secrets`; `self-test`
  (241 guard cases); `test` (codec 288/0, host 281/0, egress clean); `test-aot` (JIT 288/0,
  AOT 288/0, 31.90 MB); `test-egress` (30 cases, default mode); `smoke` (20 checks). The LOC ratchet
  has no entries (`loc-guard`: 0 findings, 329 source files).
- Test counts: the merge with `origin/main` (`4c61a97`) adds 0004's suites (branch r1 had codec 131,
  host 146 and 237 guard cases; the merged tree had codec 288, host 281 and 238 guard cases — main
  adds `dotnet.telemetry-environment`). This fix round adds three shared-signature clause fixtures
  (`fail-shared-signature-{cross-file,other-rule,multi-cite}`), so the counts are 241 guard cases,
  288 codec, 281 host, 288 AOT codec, 30 canary cases, 20 smoke checks.
- `env -u CI dotnet fsi build.fsx self-test` — exit 0, `SELF-TEST: PASS (241 cases)`. Relative to
  `ba31441` (112 cases) the tree adds 129 case lines; relative to `090d7de` (144 cases), 97.
  Full output: [self-test.txt](0002c-mutation-evidence-guard/self-test.txt).
- `env -u CI dotnet fsi build.fsx evidence-guard` — exit 0, `EVIDENCE-GUARD: PASS`, 0 findings,
  `evidence base 4c61a977519d301471a1dbcb45864339dbe42506 (source origin/main); 2 canonical
  table(s); 111 red row(s); INFO 0 rows accepted via HEAD-line fallback; WARN squash title does not
  mark goal 0002c-mutation-evidence-guard merged`; `MUT.lifecycle` 0 findings after the backfill.
  0002c's table has 28 red rows (20 at `090d7de`, 5 at `1221ec8`, 3 at `285a8c5`); 0004's canonical table has 83
  red rows + 1 `not run` (`m35`). Output:
  [evidence-guard.txt](0002c-mutation-evidence-guard/evidence-guard.txt).
- The PR and push CI run ids are not available in this local fix stage: the stage does not commit or
  push the merge/fix. The workflow changes (`fetch-depth: 0`, the `GHCP_EVIDENCE_BASE` resolve step,
  `REF` via `env:`) are in the tree, and `workflow-guard` reports 0 findings.

## Gate and self-test runs (fix round 7, mixed-runner summary counts)

- Summary checks are now driven by the command's runner invocation counts for both runners
  (`dotnetTestInvocations command > 0 || hasTunit || not report.Tunit.IsEmpty` and
  `buildScriptInvocations command > 0 || hasHarness || not report.Harness.IsEmpty`), so a
  mixed-runner command reports a missing summary even when one runner produced no result or
  summary lines. New cases: `fail-mixed-runner-missing-harness` (red log omits all harness
  output -> `MUT.red-not-failed`), `fail-mixed-runner-missing-tunit` (green log omits all TUnit
  output -> `MUT.green-not-passed`) and `pass-mixed-runner-complete`. Before the fix the two
  failure cases reported `got []`; after it `self-test` reports `SELF-TEST: PASS (255 cases)`.
- The four 0002c pairs `trim-marker-rejection` (line 313), `duplicate-field-check` (line 248),
  `summary-count-check` (line 269) and `mixed-runner-count-check` (line 265) were recorded on
  commit `789ae32c119241088623272776d176589de1748d`, which contains the guard change and the
  cited fixtures; each red run had a clean tree apart from the one-line mutation (exit 1), and
  each green run restored it (exit 0). Full self-test output:
  [self-test.txt](0002c-mutation-evidence-guard/self-test.txt).
- `CI=false NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1
  dotnet fsi build.fsx evidence-guard` — exit 0, `EVIDENCE-GUARD: PASS`, 0 findings, 115 red
  rows, `INFO 0 rows accepted via HEAD-line fallback`; output:
  [evidence-guard.txt](0002c-mutation-evidence-guard/evidence-guard.txt).
- `git add -A` on the fix tree, then `CI=false NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1
  TESTINGPLATFORM_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx gate` — exit 0, `GATE: PASS`,
  **20 passed, 0 failed, 0 skipped**: build, format, harness-compile; all 13 guards 0 findings
  (`evidence-guard`: 2 canonical tables, 115 red rows, 0 findings, `INFO 0 rows accepted via
  HEAD-line fallback`); `secrets`; `self-test` (255 guard cases); `test` (codec 288/0, host
  281/0, egress clean); `test-aot` (JIT 288/0, AOT 288/0); `test-egress` (30 cases, default
  mode); `smoke` (20 checks). `loc-guard`: 0 findings, 329 source files.

## Residual risks and limits

- The fix-round-7 commits are local and must be pushed by the operator. The four 0002c logs
  (`trim-marker-rejection`, `duplicate-field-check`, `summary-count-check`,
  `mixed-runner-count-check`) cite `789ae32c119241088623272776d176589de1748d`, the committed tree
  that contains the guard change and the cited fixtures; each was recorded on that commit with a
  clean tree apart from the one-line mutation, and lines 313, 248, 269 and 265 match its
  `.harness/EvidenceLog.fs`. The ten 0004 re-run logs cite
  `7a914dd7b57e66035c0f7489ac2fbfbfd9a7e375`, which contains the 0004 code unchanged and whose
  lines equal the mutated lines. The five r2 clause rows cite the already-pushed `1221ec8`, whose
  touched lines equal the merged tree; the three shared-signature clause rows cite the pushed
  head `285a8c5` and ran on the fix-round-3 tree (HEAD `285a8c5` plus the uncommitted fixture and
  evidence edits), so their `-` lines equal `285a8c5`.
- The PR and push CI run ids cannot be recorded before the branch is pushed; the workflow changes
  (`fetch-depth: 0`, `GHCP_EVIDENCE_BASE` per event) are in the tree and `workflow-guard` passes.
- As documented in harness-and-ci.md, the guard proves each log is consistent, unique, anchored to a real
  line/commit and matches its row; it cannot prove the log came from the stated command or that a run
  happened with only that change applied. Reviewers still spot-check a row by re-running its command.
