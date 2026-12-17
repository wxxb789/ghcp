# 0002c - Mutation evidence guard

Status: Ready
Prerequisite: 0002b accepted
Merge order: merges to `main` after 0002b and before the next feature goal merges. Mergeable alone.
Design: [harness-and-ci](../docs/design/harness-and-ci.md) (command list, guard table, "Mutation evidence
guard", goal lifecycle)

## Why

One lane's mutation evidence cited 29 logs. Twenty of them were byte-identical group runs, and the
failing tests they cited were not caused by the single mutation each row listed. Reviewers had read
the summary table, not the logs. After this goal, `gate` mechanically checks that each committed log
is internally consistent, records exactly one change at a named commit, is unique, and shows the
cited test (fully qualified, arguments included) red with the mutation and green without it.

## Log format

Logs are LF and UTF-8, at `docs/evidence/<goal>/mutations/<id>.red.txt` and `<id>.green.txt`.
`<goal>` is the goal file stem (for example `0002b-test-egress-guard`) and `<id>` matches
`[A-Za-z0-9][A-Za-z0-9._-]{0,39}`.

| Line | Red log | Green log |
|---|---|---|
| 1 | `commit: <40-hex SHA>`, the HEAD the mutation was applied to, with a clean tree apart from the mutation | `commit: <same SHA>` |
| 2 | `command: <exact command, verbatim>` | `command: <identical>` |
| 3 | `mutation: <repo-relative path>:<line>` | `restored: <same path>:<same line>` |
| 4 | `- <old line, verbatim, full line>` | (output starts here) |
| 5 | `+ <new line, verbatim, full line>` | |
| 6+ | raw console output, ANSI stripped, trimmed only as below | |

- The diff is one physical line replaced by one physical line. `->`, `=>` and any other text inside
  `<old>`/`<new>` are content, not syntax, so F# match arms and C# lambdas are fine.
- The command must make the result lines visible:
  - TUnit runs use `--output detailed` and a `--treenode-filter` scoped to the class or narrower, so
    the log prints `failed <DisplayName>` / `passed <DisplayName>` per test plus the
    `total:`/`failed:` summary.
  - Harness runs (`self-test`, `test-egress`, other checks) print `PASS|FAIL <case>`.
- **Trimming and size**:
  - each log is at most 64 KiB and 600 lines;
  - a removed span is replaced by exactly one line `[... <n> lines trimmed ...]`;
  - the header lines, every per-test or per-case result line, a failed result's assertion block up to
    its first stack frame, and the summary block are never trimmed;
  - lines are removed, never edited.

## Test name grammar

A `Test` cell holds one or more cites separated by `; `. Each cite has one of these forms:

- `<Namespace>.<Class>.<Method>` for a non-parameterized TUnit test;
- `<Namespace>.<Class>.<Method>(<args>)` for a parameterized TUnit case;
- `harness:<case>` for a harness case.

For a parameterized case, `<Method>(<args>)` must equal the TUnit display text in the log character
for character (for example `CanonicalTokensRoundTrip(ghu_FAKE_0001\u0085)`). A bare `<Method>` for a
parameterized test is rejected: the whole display name must be cited, because other cases of the
same method may be green. The class is confirmed by one of two things:

- the `--treenode-filter` in the command, when it names exactly that class (`/*/<Namespace>/<Class>/*`
  or narrower);
- a stack frame `at <Namespace>.<Class>.<Method>(` inside that result's block in the red log.

## Table convention

`docs/evidence/<goal>.md` holds a section `## Mutation proofs` with exactly this header:

`| Id | Mutation | Test | Red log | Green log | Result |`

- `Mutation` contains the `path:line` from line 3.
- `Red log` and `Green log` are relative links to the two files, or the literal `not run`.
- `Result` is `red` or `not run`.
- A surviving mutation (no test went red) is described in prose and gets no table row.

## Freezing (goal lifecycle)

Evidence is checked against the commit recorded in its own log, so later changes on `main` never
make it fail.

- `MUT.old-text` compares against `git show <commit>:<path>`, line `<line>`, when `<commit>` is an
  ancestor of `HEAD`. After a pre-merge rebase the old SHAs are gone. A log whose commit is not an
  ancestor is accepted only when line `<line>` of `<path>` at `HEAD` equals `<old>`; otherwise
  `MUT.commit-unknown` fails and the author re-runs the mutation on the rebased head. CI checks out
  with full history.
- Once a goal is merged, its evidence is frozen. `.harness/evidence-frozen.txt` lists the frozen goal
  stems. The merging PR appends its own goal stem and sets the goal's `Status: Done` and the
  `docs/design.md` goal-table row to `Done`. This becomes a mandatory merge step in harness-and-ci.md
  ("Goal lifecycle").
- **The frozen set is read from the merge base, not the head.**
  - The guard reads `.harness/evidence-frozen.txt` at `git merge-base HEAD <base>`. `<base>` is
    `GHCP_EVIDENCE_BASE` when set, otherwise `origin/main`, otherwise `main`.
  - In CI, `GHCP_EVIDENCE_BASE` is set as follows:
    - on `pull_request`: the PR base SHA (`github.event.pull_request.base.sha`);
    - on push to `main`, and on `workflow_dispatch` on `main`: `HEAD`, the squash commit, which is
      the freeze point (`merge-base HEAD HEAD` = `HEAD`);
    - on `workflow_dispatch` of another ref (`mut/*`): `origin/main`.
  - A stem added by the current branch is therefore not frozen on its PR run. The judged head still
    runs `MUT.old-text` and `MUT.commit-unknown` on its own logs. After the squash, the push run reads
    the squash commit's list, which now contains the stem, so the goal is frozen exactly when its
    branch commits stop being ancestors.
  - **Bootstrap.** When the base has no `.harness/evidence-frozen.txt`, which happens only on 0002c's
    own PR, the frozen set is the head list intersected with the merged goals at the base. Merged
    goals are defined under "Backfill". 0002b and the other already-merged goals are therefore frozen
    on 0002c's PR, and 0002c itself is not.
  - **Unresolved base.**
    - `GHCP_EVIDENCE_BASE` set but not resolving to a commit, or with no merge base with `HEAD`: a
      finding (`MUT.base-unresolved`), because that is a CI misconfiguration.
    - Variable unset and neither `origin/main` nor `main` resolves (a local shallow or detached
      clone): nothing is frozen, and the detail prints `WARN evidence base unresolved; nothing
      frozen`. This is fail closed: every goal runs the stricter content rules, so the result can be
      a false red, never a false green.
  - The detail always names the base SHA used and its source (env, `origin/main`, `main`).
  - `MUT.lifecycle` reads the head.
- For a frozen goal, the guard still runs every structural rule. It skips only the `git show`
  content rules (`MUT.old-text`, `MUT.commit-unknown`), so a later history rewrite cannot break
  frozen evidence.
- **Status parsing (first word).** A goal's status is the first whitespace-delimited word, with
  trailing punctuation `(`, `;`, `,` and `.` stripped, of:
  - its `docs/design.md` goal-table Status cell (`Ready (CI green on ...)` -> `Ready`);
  - the value of its goal file's first line matching `^Status: `.

  A goal is `Done` when that word is exactly `Done`, case-sensitive. So `Done (merged 2026-12-20)`
  is `Done`, while `done`, `Done-ish` and `Ready (done on merge)` are not.
- `MUT.lifecycle` fails when, for any goal, the three sources disagree:
  - the goal-table first word is `Done`;
  - the goal-file first word is `Done`;
  - the goal stem is in the frozen list, read at the head.

  A first word that equals `done` case-insensitively but not exactly is also a finding, so a typo
  cannot silently mean "not Done".
- **Merged goals and backfill.** A goal is merged when its PR is squash-merged into `main`.
  - Mechanically, a goal id is merged when `git log --first-parent <mb>` contains a subject
    matching `^[a-z]+(\([^)]*\))?: Goal (\d{4}[a-z]?)\b.* \(#\d+\)$`. The `(#N)` suffix marks a squash
    PR, and a lowercase `goal` in prose does not match. `NNNN` includes a letter suffix (`0002b`,
    `0019a`). `<mb>` is `git merge-base HEAD <base>`, the same commit the frozen list (and the
    bootstrap intersection) is read at, so a goal merged after the branch point is not "merged" for
    a stale branch. The log is never read at the head, so a branch's own commits never count.
  - Only the PR that delivers goal NNNN uses `Goal NNNN` after the type. Other PRs refer to goals in
    lower case (`docs: revise goal 0004 ...`), as #7 already does. AGENTS.md "Git" states this.
  - When the head adds a stem to the frozen list and `HEAD`'s subject does not match the regex for
    that stem, the push run prints `WARN squash title does not mark goal <stem> merged`. The goal is
    still frozen through the list, but merged-not-done drift detection is lost for it.
  - Merged means `Done`. `MUT.lifecycle` also fails when a merged goal is not `Done` in both sources
    and in the head's frozen list. That catches drift like 0019, merged while its file and row still
    said `Ready`.
  - Today's result at `origin/main` `d0b7298` is 0001, 0002, 0003 and 0019, plus 0002b once it
    lands. That is the backfill. 0002c sets first word `Done` in both sources for each of them, and
    the existing notes may stay after the first word. The implementer recomputes the set at the final
    base and records the command output.
- **Legacy.** `.harness/evidence-legacy.txt` is a per-file list of evidence files written before
  this format: `0001-walking-skeleton.md`, `0002-harness-completion.md`,
  `0003-github-auth-token-lifecycle.md`, `0019-m365-broker-chain-winrt.md` (its
  `| Mutation (log) | Run | ... |` table is non-canonical) and `m365-auth-aot-spike.md`.
  - For a listed file, the guard checks only that no canonical `## Mutation proofs` table exists in
    it. Legacy tables use non-canonical headers and are skipped whole.
  - 0002b owns its own evidence. If 0002c's guard rejects a row of 0002b's canonical table, 0002c
    does not re-run 0002b's mutations. It renames that table's header to the legacy form
    (`| Id | Mutation | Test | Red log | Green log | Result (pre-0002c) |`), lists the file in
    `evidence-legacy.txt` with the rejecting rule ids in a comment, and records this in its evidence.
  - Rules are never weakened to admit a file.

## Scope

New guard `evidence-guard`, module `.harness/EvidenceGuard.fs`, registered in `GuardRegistry` and in
the gate group `guards`. Each rule has a `pass` fixture and a `fail-<rule>` fixture under
`.harness/fixtures/evidence-guard/`. Fixtures that need git history are generated by `self-test` in
the OS temp dir (`git init`, commit, then mutate), the same way `createLocFixtures` generates LOC
trees.

| Rule id | Fails when |
|---|---|
| `MUT.log-missing` | a cited log file does not exist |
| `MUT.log-name` | a cited file is not `<goal>/mutations/<Id>.red.txt` / `.green.txt` for the row's `Id` |
| `MUT.not-run` | a row without both logs does not say `not run` in both log cells and in `Result`, or a `not run` row cites a log |
| `MUT.orphan-log` | a file in `mutations/` is not cited by any row |
| `MUT.format` | the header lines do not match the format table (missing `commit:`, a non-40-hex SHA, missing `command:`, `mutation:`, `- `, `+ `, or green `restored:`) |
| `MUT.single-change` | line 3 names more than one `path:line`, lines 4-5 contain a newline or are followed by another `- `/`+ ` pair, `old == new`, or the path is absolute, contains `..`, or is outside `src/`, `tools/`, `tests/`, `.harness/`, `bench/` |
| `MUT.mutation-cell` | the `Mutation` cell does not contain line 3's `path:line` |
| `MUT.commit-unknown` | (not frozen) `commit` is not an ancestor of `HEAD`, and line `<line>` of `<path>` at `HEAD` is not `<old>` |
| `MUT.old-text` | (not frozen) line `<line>` of `git show <commit>:<path>` is not exactly `<old>` (the full line, trailing whitespace included) |
| `MUT.header-mismatch` | the green `commit:`/`command:` differ from the red ones, or `restored:` names a different `path:line` |
| `MUT.test-name` | a cite does not match the test name grammar, cites a bare `<Method>` when the log shows `<Method>(…)` results, has `(<args>)` that differ from every display name in the log, or its class is not confirmed by filter or stack frame |
| `MUT.red-not-failed` | the red log has no `failed <DisplayName>` (TUnit) or `FAIL <case>` (harness) line for a cite, or its summary shows `failed: 0` |
| `MUT.green-not-passed` | the green log has no `passed <DisplayName>` / `PASS <case>` line for a cite, or its summary shows `failed:` above 0 |
| `MUT.duplicate-output` | two red logs with different ids anywhere under `docs/evidence/` are byte-identical, or share a signature. The signature is computed over the never-trimmed result and summary lines only, after stripping ANSI, durations (`(<n>ms)`, `(<n>s)`, `[<n>s]`, `duration:` lines) and trim markers. If two genuine mutations in one class collide, the author narrows the filter |
| `MUT.size` | a log exceeds 64 KiB or 600 lines, or a trimmed span is not the exact marker |
| `MUT.noncanonical-table` | a markdown table under `docs/evidence/` has a header cell containing `Mutation` but is not the canonical header, and its file is not in `.harness/evidence-legacy.txt`; or a listed legacy file contains a canonical table |
| `MUT.lifecycle` | goal-table first word `Done`, goal-file first word `Done` and membership in the head's `.harness/evidence-frozen.txt` disagree for any goal; a first word is `done` in another case; or a goal merged at the base (see "Merged goals") is not `Done` in all three |
| `MUT.base-unresolved` | `GHCP_EVIDENCE_BASE` is set but does not resolve to a commit, or has no merge base with `HEAD` |

- **CI**: the `guards` job checks out with `fetch-depth: 0`, because `MUT.commit-unknown` and the
  merge base need history. It sets `GHCP_EVIDENCE_BASE` per event, as above, with an expression
  such as `${{ github.event_name == 'pull_request' && github.event.pull_request.base.sha || '' }}`.
  A small `run:` step then resolves `HEAD` or `origin/main` for the other events. `workflow-guard` gains
  `WF.guards-full-history`, which requires both (fixtures `fail-shallow-guards`,
  `fail-no-evidence-base`).
- **Docs**:
  - harness-and-ci.md: command list, guard table, `.harness/` modules, the "Mutation evidence guard"
    section, and a new "Goal lifecycle" section (the merge-PR flip and frozen-list append are
    mandatory);
  - `AGENTS.md`, "Tests": the format summary and the fully qualified name rule;
  - the `docs/design.md` goal table;
  - `build.fsx` is unchanged.
- **Stated limits**: the guard proves each log is consistent, unique, cites a real line at a real
  commit and matches its row. It cannot prove the run happened with only that change applied. The
  identical-command green re-run and the signature rule make batching and copy-paste visible, and
  reviewers spot-check one row by re-running the log's command at its commit.

## Done when

1. **Observable pass condition.**
   - `dotnet fsi build.fsx gate` exits 0 locally on win-x64, and the PR CI run is green on all
     tier-1 jobs, `guards` and `egress-deny`.
   - `build.fsx self-test` gains exactly 32 new `PASS` case lines, counted the way `SelfTest.fs`
     counts them: one per `guardExpectations` row, and one `<guard>.pass` per guard. Verdict modes:
     - a `fail-*` case passes when the fixture's findings include its rule id;
     - `evidence-guard.pass` passes on 0 findings;
     - `squash-history` asserts its two stated outcomes (0 findings with base = squash, and
       `MUT.commit-unknown` with base = parent);
     - `bootstrap` asserts the computed frozen set;
     - the `evidence-base.*` cases assert the resolved base, or the `WARN` line and an empty frozen
       set.
     - 18 `evidence-guard.fail-<rule>` cases, one per `MUT.*` rule (17 plus `MUT.base-unresolved`).
     - 9 extra cases:
       - `fail-test-name-no-args` (a parameterized test cited without args);
       - `fail-test-name-args-differ`;
       - `fail-test-name-class-unconfirmed`;
       - `fail-frozen-at-head-only`: a stem frozen only at the head of a generated git history with
         a wrong `<old>`. The logged commit is an ancestor of the generated head, so the finding is
         `MUT.old-text`, not `MUT.commit-unknown`;
       - `squash-history`: a generated history where goal X's branch edits a mutated line after
         its log was taken, then X is squash-merged and adds its stem to the frozen list. Run with
         base = the squash commit, it gives 0 findings (the push-run rule). Run with base = the
         squash parent, it gives `MUT.commit-unknown`, which documents why the push run uses `HEAD`.
         Both halves are asserted;
       - `fail-lifecycle-merged-not-done`: the generated history has a `feat: Goal 0042 x (#9)`
         first-parent commit, and goal 0042 is `Ready`. This reports `MUT.lifecycle`;
       - `fail-lifecycle-done-note`: the goal-table cell is `Done (note)`, the goal file says
         `Status: Ready`, and the stem is not frozen. The first-word rule reads the cell as `Done`,
         so the sources disagree;
       - `fail-lifecycle-0001-missing` (a goal `Done` in both sources but absent from the frozen
         list);
       - `bootstrap`: the base has no frozen file, and the head lists a merged and a non-merged
         stem. Only the merged stem is frozen.
     - `evidence-guard.pass`, whose tree must produce 0 findings. It includes:
       - an F# line containing ` -> ` in `-`/`+`;
       - a goal frozen at the base with a stale `<old>`;
       - a consistent `Done (merged)` goal;
       - a `Ready (done on merge)` row.
     - `workflow-guard.fail-shallow-guards` and `workflow-guard.fail-no-evidence-base` (rule
       `WF.guards-full-history`).
     - 2 `evidence-base.*` cases for base resolution:
       - `GHCP_EVIDENCE_BASE` wins;
       - with the variable unset and no `main`, nothing is frozen and the `WARN` line is printed.
   - `build.fsx evidence-guard` exits 0 on the repo and reports at least 20 `red` rows in 0002c's
     table. Its detail line names the merge base and the number of canonical tables scanned. 0002b's
     table counts as canonical or legacy, as recorded in the evidence.
   - `MUT.lifecycle` reports 0 findings on the repo after the backfill (0001, 0002, 0003, 0019 and
     0002b frozen and `Done` in both sources).
   - 0002c's own PR run is green against its base. Through the bootstrap rule, the backfilled goals
     are frozen and 0002c is not, so 0002c's logs run the content rules. The push run on `main` after
     the squash is also green, with base = `HEAD`. Both run ids are recorded.
   - The guard run on a copy of the rejected 0004b batch (`Q:/repos/ghcp-wt/g0004b-mutation-logs-rejected/`,
     converted mechanically into the new header format in a temp tree, never committed) reports at
     least one `MUT.duplicate-output`. The finding count is recorded in the evidence. This is a
     host-local judging artifact only: the path exists on the operator host, not in CI.
2. **Judging artifact.** The outputs of `self-test` and `evidence-guard`, the rejected-batch run
   transcript, the PR CI run, and `docs/evidence/0002c-mutation-evidence-guard.md` with its logs.
3. **Failure control.**
   - If TUnit's `--output detailed` display names cannot be matched reliably (for example truncated
     args): narrow `MUT.test-name` to what the log prints, document the narrowing, and never fall
     back to bare `Method`.
   - If 0002b's table is rejected: apply the "Legacy" procedure. Do not re-run 0002b's mutations,
     and do not weaken a rule.
   - If `git show` is too slow for the whole tree (gate budget over 10 s): cache by `(commit, path)`
     inside one run.
4. **Out of scope.** Egress (0002b); converting 0001-0003 evidence; mutation tooling that applies
   mutations automatically; product code.
5. **Evidence plan.** `docs/evidence/0002c-mutation-evidence-guard.md` in the format above, with logs
   under `docs/evidence/0002c-mutation-evidence-guard/mutations/`:
   - one row per `MUT.*` rule (18), each mutating that rule's check in `EvidenceGuard.fs` and citing
     `harness:evidence-guard.fail-<rule>`;
   - plus `WF.guards-full-history` disabled -> `harness:workflow-guard.fail-shallow-guards`;
   - plus merge-base freezing replaced by head freezing ->
     `harness:evidence-guard.fail-frozen-at-head-only`.

   That is at least 20 rows. Each cites a distinct case, so the red outputs differ; all are `red`, and
   the file passes its own guard. Also include the rejected
   0004b batch result and the lifecycle backfill diff.
6. **Mergeable alone.** Yes. It adds a guard, fixtures, a CI flag and docs. Expected run: about
   8-12 h, verified on all tier-1 RIDs (win-x64 local, linux-x64 non-root container plus CI,
   osx-arm64 CI). The guard is pure F# file and git processing.
