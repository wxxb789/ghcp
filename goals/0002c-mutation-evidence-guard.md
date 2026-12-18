# 0002c - Mutation evidence guard

Status: Done
Prerequisite: 0002b accepted
Merge order: merges to `main` after 0002b and after 0004 (#9); before 0004b (#10), 0004c (#12) and
0019a (#13). See "Migrating in-flight goals". Mergeable alone.
Amended: r1 (2026-12-17), after review `g0002c-review-r1` (H1 link base, H2 migration, H3 signature);
r5 (2026-12-17), after contract review r5 (0004 re-runs per operator Q1, closed legacy list, log links
only in canonical tables, D2/D3 limit per Q2); r6 (2026-12-18), after review `g0002c-findings-r4`
(P2 trim marker position inside a failed result's assertion block); r7 (2026-12-18), after review
`g0002c-findings-r5` (superseded in r8).
Amended: r8 (2026-12-18), after review `g0002c-findings-r6` (no trimming at all; one complete run
summary per invocation; duplicate summary fields rejected; "Stated limits" section).
Amended: r9 (2026-12-18), after review `g0002c-findings-r7` (summary counts driven by command
invocations even when a runner has no output; stated limits for invocation parsing, trim-marker
spelling and summary title/duration fields).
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
`[A-Za-z0-9][A-Za-z0-9._-]{0,39}`. Logs live in the repo; a log outside `docs/evidence/` is never
cited.

| Line | Red log | Green log |
|---|---|---|
| 1 | `commit: <40-hex SHA>`, the HEAD the mutation was applied to, with a clean tree apart from the mutation | `commit: <same SHA>` |
| 2 | `command: <exact command, verbatim>` | `command: <identical>` |
| 3 | `mutation: <repo-relative path>:<line>` | `restored: <same path>:<same line>` |
| 4 | `- <old line, verbatim, full line>` | (output starts here) |
| 5 | `+ <new line, verbatim, full line>` | |
| 6+ | raw console output, ANSI stripped, complete (never trimmed) | |

- The diff is one physical line replaced by one physical line. `->`, `=>` and any other text inside
  `<old>`/`<new>` are content, not syntax, so F# match arms and C# lambdas are fine.
- The command must make the result lines visible:
  - TUnit runs use `--output detailed` and a `--treenode-filter` scoped to the class or narrower
    (or `--filter-uid` for one parameterized row when a class or method filter would exceed the
    log cap), so the log prints `failed <DisplayName>` / `passed <DisplayName>` per test plus
    the `total:`/`failed:` summary.
  - Harness runs (`self-test`, `test-egress`, other checks) print `PASS|FAIL <case>`.
- **Result lines** start at column 0 after ANSI stripping: `failed <DisplayName>`,
  `passed <DisplayName>`, `skipped <DisplayName>`, `FAIL <case>`, `PASS <case>`. An indented line is
  never a result line, whatever it contains (assertion messages, comments, echoed output).
- **Assertion block** of a failed result: the lines after a `failed`/`FAIL` result line, up to but
  excluding the first of: a stack frame (`^\s+at .+ in .+:\d+$`), a `^\s+from ` line, the next result
  line, or the summary block (a `Test run summary:` header, a summary field matching
  `^\s*(?:total|failed|succeeded|passed|skipped):`, or a harness verdict line matching
  `^[A-Z][A-Z0-9-]*: (PASS|FAIL)( \(\d+ cases\))?$`, such as `SELF-TEST: PASS (1 cases)` or `GATE: PASS`).
  TUnit's column-0 `at Assert.That(...)` expression line is not a stack frame and belongs to the block.
- **Run summary.** Red and green logs must contain one complete run summary per runner invocation
  in the `command:` line; a missing, partial, duplicated or mismatched summary is a finding
  (`MUT.red-not-failed` for the red log, `MUT.green-not-passed` for the green log), never treated
  as zero or last-wins:
  - TUnit logs: the number of complete `Test run summary: Passed!` / `Failed!` blocks equals the
    number of `dotnet test` invocations in `command:`. Each block has integer `total:`, `failed:`,
    `succeeded:` (or `passed:`) and `skipped:` fields, each field at most once (a duplicated
    field such as two `failed:` lines is a finding); every red block shows `failed:` above 0 and
    every green block shows `failed: 0`;
  - harness logs: the number of harness verdict lines (`SELF-TEST`/guard verdict lines) equals
    the number of `build.fsx` invocations in `command:`; every red verdict must say `FAIL` and
    every green verdict `PASS`.
- **Size.** Each log is at most 64 KiB and 600 lines. Logs are complete raw output: no trimming
  is allowed, and any `[... <n> lines trimmed ...]`-like marker (ANSI-wrapped or indented
  included), in headers or output, is `MUT.size`. If a run's output exceeds the cap, narrow the
  filter (or use `--filter-uid` for one parameterized TUnit row) and update the command; never
  trim.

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
- `Red log` and `Green log` are markdown links to the two files, or the literal `not run`.
  - **Link resolution.** A link target resolves relative to the directory of the evidence `.md`
    file that contains it, exactly as a markdown renderer resolves it (`docs/evidence/`). Absolute
    paths, `..` segments, URLs and anchors are rejected (`MUT.log-name`). A `./`-prefixed target is
    not normalized: it is not the canonical form and is rejected (`MUT.log-name`).
  - **Canonical link form.** From `docs/evidence/<goal>.md` the cells are
    `[red](<goal>/mutations/<Id>.red.txt)` and `[green](<goal>/mutations/<Id>.green.txt)`, so the
    resolved files are `docs/evidence/<goal>/mutations/<Id>.{red,green}.txt`. The r0 form
    `mutations/<Id>.red.txt` resolves to `docs/evidence/mutations/...` and is rejected.
- `Result` is `red`, `red; shared-signature: <Id>` (see `MUT.duplicate-output`), or `not run`.
  `red; shared-signature: <Id>` counts as `red` for `MUT.not-run` and for every `red` row count.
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
  - Today's result at `origin/main` `ba31441` is 0001, 0002, 0002b, 0003 and 0019, plus 0004 once it
    lands. That is the backfill. 0002c sets first word `Done` in both sources for each of them, and
    the existing notes may stay after the first word. The implementer recomputes the set at the final
    base and records the command output.
- **Legacy.** `.harness/evidence-legacy.txt` is the one machine-readable list of grandfathered
  evidence files. Each entry is one line `<file name under docs/evidence/> # <reason>`; the reason
  names the rejecting rule ids when a canonical table was demoted. The list 0002c commits is exactly
  the table below, plus `0004-config-catalog-operator-routes.md` only under the 0004 fallback in
  "Migrating in-flight goals". From then on the list is closed: an entry may be removed (its file
  then runs every rule), but an entry absent from the list at the merge base is a finding
  (`MUT.legacy-entry`), so no later PR can grandfather a file:

  | Entry | Reason |
  |---|---|
  | `0001-walking-skeleton.md` | pre-format, merged |
  | `0002-harness-completion.md` | pre-format, merged |
  | `0003-github-auth-token-lifecycle.md` | pre-format, merged (#6) |
  | `0019-m365-broker-chain-winrt.md` | pre-format `\| Mutation (log) \| Run \| ... \|` table, merged (#8) |
  | `m365-auth-aot-spike.md` | pre-format spike notes, merged |
  | `0002b-test-egress-guard.md` | merged (#11); canonical table rejected: `MUT.format`, `MUT.commit-unknown` |

  - For a listed file, the guard checks only that no canonical `## Mutation proofs` table exists in
    it. Legacy tables use non-canonical headers and are skipped whole; their mutation directories
    are excluded from the orphan and duplicate-output scans.
  - **An entry is admissible only for evidence that is already on `main`.** `MUT.legacy-entry` fails
    when an entry has no `# <reason>` comment, or when the named file does not exist at
    `git merge-base HEAD <base>` (so a branch cannot grandfather evidence it is adding), or when the
    file name starts with a goal id (`\d{4}[a-z]?-`) that is not merged at that merge base (a
    non-goal file such as the spike notes skips the merged check), or when the entry is absent from
    the list at that merge base (closed list; on the bootstrap run, where the base has no list, the
    head list must equal the table above, plus the 0004 entry only under the Q1 fallback). With the
    base unresolved (the `WARN` case) the existence check runs against `HEAD` and the merged and
    append checks are skipped.
  - 0002b owns its own evidence. 0002c does not re-run 0002b's mutations. The demoted header stays
    `| Id | Mutation | Test | Red log | Green log | Result (pre-0002c) |`. 0002c rewrites only the
    link targets in that table to the canonical `0002b-test-egress-guard/mutations/...` form so they
    render; the logs are untouched.
  - Goals open when 0002c merges are never added here; see "Migrating in-flight goals".
  - Rules are never weakened to admit a file.

## Migrating in-flight goals

The goals whose PRs are open on 2026-12-17 are 0004 (#9), 0004b (#10), 0004c (#12) and 0019a (#13).
None of them is grandfathered by default: `MUT.legacy-entry` admits only files already on `main`
at the merge base, so a goal that merges after 0002c must carry a canonical table.

- **0004 merges before 0002c with its current evidence (operator Q1).** Its 65 in-repo pairs already
  use the 0002c header lines and the canonical link form. Against the r1 rules at `5142f9d`, the r1
  link base removes the 128 `MUT.log-name` and 128 `MUT.orphan-log` findings, and the r1 signature
  leaves 0 collisions among its 65 red logs (m31/m32, m44/m45, m20/m51 separate on their assertion
  text). After 0004 merges it is frozen at 0002c's base, so `auth-env-proxy` (`MUT.old-text`) is no
  longer checked and needs no re-run. The structural findings that remain are
  `MUT.green-not-passed` on `r4fix-01b` and `r5fix-01b`.
  - 0002c's fix round rebases onto `main` (with 0004). It re-runs those two pairs on `main` with a
    `--treenode-filter` scoped to the one cited parameterized case, so the green log prints
    `passed <DisplayName>` within the size cap, and replaces their logs in
    `docs/evidence/0004-config-catalog-operator-routes/mutations/`. Any other 0004 row the guard
    still rejects is re-run the same way. 0004's table stays canonical. 0002c's evidence lists each
    re-run row, its new `commit:` and the reason. This is the one allowed exception to "0002c does
    not re-run a merged goal's mutations".
  - Fallback, only if a re-run is impossible: demote 0004's header to `Result (pre-0002c)` and add a
    legacy entry naming the rejecting rule ids and the reason the re-run was impossible, exactly as
    for 0002b.
  - Either way 0004 is merged at 0002c's base, so the backfill freezes it and sets it `Done`.
- **0004b, 0004c, 0019a merge after 0002c and convert at their next fix round.** Each rebases onto
  the `main` that contains 0002c and:
  1. moves its logs into `docs/evidence/<goal>/mutations/<Id>.{red,green}.txt` and writes a
     canonical `## Mutation proofs` table with canonical links;
  2. removes the `Mutation` header cell from, or folds into the canonical table, every other table
     that cites logs (for example 0004c's `Mutation (file:line old -> new)` and 0019a's two tables);
     a renamed table that still links logs fails `MUT.noncanonical-table`;
  3. runs `build.fsx evidence-guard`, and **re-runs only the rows whose logs fail it**. A log may be
     converted mechanically (header lines prepended, body untouched) only when its commit, full old
     line and verbatim command are known; `MUT.old-text` then checks the commit. Logs that lack
     `commit:` or a full old line, or whose command lacks `--output detailed` / a class-scoped filter
     (the 0004c and 0019a green logs print no `passed` lines), are re-run;
  4. instead of re-running, may turn a row into `not run` with a one-line prose reason when the
     goal's own "Done when" does not require that row.

  Expected scale: 0004b about 50 pairs, 0004c 53, 0019a 66, mostly re-runs.
- The 0002c evidence records, per in-flight goal, the guard's finding count on that goal's head
  merged with 0002c's head (temp worktree, never committed), so each lane starts its round with
  a known list.

## Scope

New guard `evidence-guard`, registered in `GuardRegistry` and in
the gate group `guards`. Each rule has a `pass` fixture and a `fail-<rule>` fixture under
`.harness/fixtures/evidence-guard/`. Fixtures that need git history are generated by `self-test` in
the OS temp dir (`git init`, commit, then mutate), the same way `createLocFixtures` generates LOC
trees.

| Rule id | Fails when |
|---|---|
| `MUT.log-missing` | a cited log file does not exist |
| `MUT.log-name` | a cited link, resolved relative to the evidence `.md` file's directory, is not `docs/evidence/<goal>/mutations/<Id>.red.txt` / `.green.txt` for the row's `Id` and the file's own stem; or the target is absolute, contains `..`, is a URL or has an anchor |
| `MUT.not-run` | a row without both logs does not say `not run` in both log cells and in `Result`, or a `not run` row cites a log |
| `MUT.orphan-log` | a file in `mutations/` is not cited by any row |
| `MUT.format` | the header lines do not match the format table (missing `commit:`, a non-40-hex SHA, missing `command:`, `mutation:`, `- `, `+ `, or green `restored:`) |
| `MUT.single-change` | line 3 names more than one `path:line`, lines 4-5 contain a newline or are followed by another `- `/`+ ` pair, `old == new`, or the path is absolute, contains `..`, or is outside `src/`, `tools/`, `tests/`, `.harness/`, `bench/` |
| `MUT.mutation-cell` | the `Mutation` cell does not contain line 3's `path:line` |
| `MUT.commit-unknown` | (not frozen) `commit` is not an ancestor of `HEAD`, and line `<line>` of `<path>` at `HEAD` is not `<old>` |
| `MUT.old-text` | (not frozen) line `<line>` of `git show <commit>:<path>` is not exactly `<old>` (the full line, trailing whitespace included) |
| `MUT.header-mismatch` | the green `commit:`/`command:` differ from the red ones, or `restored:` names a different `path:line` |
| `MUT.test-name` | a cite does not match the test name grammar, cites a bare `<Method>` when the log shows `<Method>(…)` results, has `(<args>)` that differ from every display name in the log, or its class is not confirmed by filter or stack frame |
| `MUT.red-not-failed` | for a cite, the red log does not have exactly one column-0 result line for that name, or that line is not `failed <DisplayName>` (TUnit) / `FAIL <case>` (harness); or its run summary is missing, partial, duplicated, not equal to the command's runner invocation count, or shows `failed: 0` (TUnit) / `PASS` (harness) |
| `MUT.green-not-passed` | for a cite, the green log does not have exactly one column-0 result line for that name, or that line is not `passed <DisplayName>` / `PASS <case>`; or its run summary is missing, partial, duplicated, not equal to the command's runner invocation count, or shows `failed:` above 0 (TUnit) / `FAIL` (harness) |
| `MUT.duplicate-output` | two red logs with different ids anywhere under `docs/evidence/` (legacy directories excluded) are byte-identical, or share a signature, and the pair is not an admissible shared signature (below) |
| `MUT.legacy-entry` | a `.harness/evidence-legacy.txt` entry has no `# <reason>`, names a file absent at the merge base, or names a goal not merged at the merge base; or an entry is absent from the list at the merge base (the list is closed from 0002c on; on the bootstrap run, where the base has no list, the head list must equal the table in "Legacy", plus `0004-config-catalog-operator-routes.md` only under the Q1 fallback) |
| `MUT.size` | a log exceeds 64 KiB or 600 lines, or contains a `[... <n> lines trimmed ...]`-like marker anywhere (headers, output, ANSI-wrapped or indented included) |
| `MUT.noncanonical-table` | a markdown table under `docs/evidence/` has a header cell containing `Mutation` but is not the canonical header, and its file is not in `.harness/evidence-legacy.txt`; or a listed legacy file contains a canonical table; or a markdown link in any file under `docs/evidence/` that is not in `.harness/evidence-legacy.txt` has a target ending in `.red.txt`/`.green.txt` or containing `/mutations/`, and does not sit in a `Red log`/`Green log` cell of a canonical `## Mutation proofs` table (whatever the other table's header or column names); or such a file has a `## Mutation proofs` heading with no canonical table under it. Other tables in the file (key -> test, inventories) must not use `Mutation` in a header cell and must not link logs |
| `MUT.lifecycle` | goal-table first word `Done`, goal-file first word `Done` and membership in the head's `.harness/evidence-frozen.txt` disagree for any goal; a first word is `done` in another case; or a goal merged at the base (see "Merged goals") is not `Done` in all three |
| `MUT.base-unresolved` | `GHCP_EVIDENCE_BASE` is set but does not resolve to a commit, or has no merge base with `HEAD` |

**Duplicate signature (r1).** The signature of a red log is built from per-result entries and the
summary block. An entry is one column-0 result line followed, for a failed result, by its assertion
block (see "Log format"). The summary block is the `total:`, `failed:`, `succeeded:`/`passed:` and
`skipped:` lines, compared with leading whitespace trimmed, and a harness verdict line
(`^[A-Z][A-Z0-9-]*: (PASS|FAIL)( \(\d+ cases\))?$`). The entries are sorted ordinally (TUnit runs tests in parallel,
so their order is not stable and reordering must not escape), and the summary block is appended.
Before hashing, the guard strips ANSI, removes header lines 1-5 and `duration:` lines,
deletes duration tokens (`(<d>ms)`, `(<d>s)`, `(<d>m <d>s)`, `(<d>s <d>ms)`, `[<d>s]`, where `<d>`
is `\d+(\.\d+)?`), and replaces each GUID and each run of 32 or more hex digits with `<hex>`.
Paths are not stripped, because they often carry the distinguishing value (for example `fake.com` vs `fake.cmd::$DATA`). Stack frames, `from` lines and
build noise are not in the signature.

**Admissible shared signature.** Two genuine mutations can make one test fail with the same
assertion text; no filter can separate them. Such logs are accepted when all of these hold for every
member of the colliding group:
- every member's row is in the same evidence file and its `Result` cell is
  `red; shared-signature: <Id>`, naming another member of the group;
- the members' `mutation:` `path:line` values are pairwise different, and so are their `- `/`+ ` lines;
- each member's red log has exactly one failed result line (`failed`/`FAIL`), a complete run summary,
  and, for TUnit, that summary has `failed: 1`, and that failed line is the row's single cite;
- each member passes every other rule.

A group run fails the single-failure condition, so annotating it never admits it. The remedy for a
group that cannot be annotated is a distinguishing assertion in the test (a `.Because(...)` message
or a narrower assertion that names the mutated behavior), then a re-run. The guard prints each
admitted group as `INFO shared-signature <ids>` so reviewers can spot-check it.

- **CI**: the `guards` job checks out with `fetch-depth: 0`, because `MUT.commit-unknown` and the
  merge base need history. It sets `GHCP_EVIDENCE_BASE` per event, as above, with an expression
  such as `${{ github.event_name == 'pull_request' && github.event.pull_request.base.sha || '' }}`.
  A small `run:` step then resolves `HEAD` or `origin/main` for the other events. That step receives
  the ref only through `env:` (`REF: ${{ github.ref }}`) and tests `"$REF"`; no `${{ }}` expression
  is interpolated inside `run:`. `workflow-guard` gains `WF.guards-full-history`, which requires
  `fetch-depth: 0` on the job's checkout, and requires `GHCP_EVIDENCE_BASE`, `GITHUB_ENV`,
  `origin/main` and `HEAD` inside **one** step's `run:` block (not anywhere in the job), with no
  `${{` inside that block (fixtures `fail-shallow-guards`, `fail-no-evidence-base`,
  `fail-evidence-base-split`, `fail-evidence-base-interpolated`).
- **Module layout (r1).** `EvidenceGuard.fs` is at 998 lines, so the fix round splits it before
  adding code, into three modules in dependency order in `All.fsx` and `Ghcp.Harness.fsproj`:
  - `EvidenceLog.fs`: log parsing, result lines, assertion blocks, signature, size;
  - `EvidenceLifecycle.fs`: base resolution, frozen set, bootstrap, merged goals, `MUT.lifecycle`,
    `MUT.legacy-entry`;
  - `EvidenceGuard.fs`: table parsing, link resolution, row rules and the scan entry point.

  Each is at most 800 lines, so none enters `.harness/loc-ratchet.txt`; the `EvidenceGuard.fs` row
  is removed. The dead `EvidenceState.Warnings` field is dropped (`summary` computes warnings). New
  self-test cases go in a new module (for example `SelfTestEvidence.fs`) so `SelfTest.fs` (812,
  ratcheted) does not grow.
- **Own evidence (r1).** Every 0002c log is re-captured at a commit that is an ancestor of the PR
  head, and that commit is pushed, so a reviewer can re-run any row at its commit. The guard always
  prints `INFO <n> rows accepted via HEAD-line fallback`, the number of rows `MUT.commit-unknown`'s
  fallback admitted (0 included); 0002c's own run must print `n = 0`.
- **Docs**:
  - harness-and-ci.md: command list, guard table, `.harness/` modules, the "Mutation evidence guard"
    section (link base relative to the `.md`, the r1 signature, shared-signature annotation, legacy
    admission, "Migrating in-flight goals"), and a new "Goal lifecycle" section (the merge-PR flip
    and frozen-list append are mandatory);
  - `AGENTS.md`, "Tests": the format summary and the fully qualified name rule;
  - the `docs/design.md` goal table;
  - `build.fsx` is unchanged.

## Stated limits

The guard proves each log is self-consistent, unique, cites a real line at a real commit and
matches its row. It cannot prove the log came from the stated command or that the command was
executed as written; it only checks that the header, output, summaries and counts are internally
consistent. It cannot prove the run happened with only that change applied. The identical-command
green re-run and the signature rule make batching and copy-paste visible, and reviewers spot-check
one row by re-running the log's command at its commit.

- The `shared-signature` annotation admits any two single-failure logs of one test with different
  mutation lines, whether or not each mutation is what the test guards. The rejected 0004b pair
  D2/D3 is this case: both are red only because the test reads the same constant (review
  0004b-r1), and annotating them passes the guard. Annotated groups are printed as
  `INFO shared-signature` precisely so a reviewer checks that the test asserts each mutated
  behavior. The guard cannot. (Accepted by operator decision Q2, 2026-12-17.)
- Invocation counts are parsed from the `command:` text: a loop, `dotnet.exe`, or `$VAR test`
  undercounts.
- The trim-marker check detects only the canonical `[... <n> lines trimmed ...]` spelling.
- Summary parsing does not read fields after a `duration:` line, and does not cross-check the
  `Passed!`/`Failed!` title against `failed:`.

## Done when

1. **Observable pass condition.**
   - `dotnet fsi build.fsx gate` exits 0 locally on win-x64, and the PR CI run is green on all
     tier-1 jobs, `guards` and `egress-deny`.
   - `build.fsx self-test` gains at least 56 new `PASS` case lines relative to `ba31441`: the 32
     below, the 24 r1/r5 cases listed after them, and any extra clause fixtures that clause coverage
     requires (each counted and listed in the evidence). Cases are counted the way `SelfTest.fs`
     counts them: one per `guardExpectations` row, and one `<guard>.pass` per guard. Verdict modes:
     - a `fail-*` case passes when the fixture's findings include its rule id;
     - `evidence-guard.pass` passes on 0 findings;
     - `squash-history` asserts its two stated outcomes (0 findings with base = squash, and
       `MUT.commit-unknown` with base = parent);
     - `bootstrap` asserts the computed frozen set;
     - the `evidence-base.*` cases assert the resolved base, or the `WARN evidence base unresolved`
       line and an empty frozen set.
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
     - **r1/r5 cases (24).**
       - `evidence-guard.fail-legacy-entry` (rule 19: an entry without `# <reason>`),
         `fail-legacy-entry-new-file` (generated history: the entry names a file added on the
         branch, absent at the base), `fail-legacy-entry-unmerged-goal` (generated history: the base
         contains `0042-x.md`, but no `feat: Goal 0042 ... (#N)` commit is on the base's first-parent
         line), and `fail-legacy-entry-appended` (generated history: a file present and merged at the
         base is listed at the head but not in the base's list);
       - P1-3 (r5): `fail-noncanonical-renamed-column` (a second table whose log-linking column is
         renamed from `Mutation` to `Change`) and `fail-noncanonical-stray-log-link` (a prose link to
         a `.red.txt` outside the canonical table);
       - P2-3 (r5): `fail-duplicate-output-reordered` (a copied group run with its result blocks
         reordered still shares the signature);
       - M1: `fail-red-contradictory` (the red log has both `FAIL x` and `PASS x`),
         `fail-green-contradictory` (the green log has both `passed x` and `failed x`),
         `fail-red-indented` (the cite appears only on indented lines);
       - M2, one per clause that self-test could not see: `fail-red-not-failed-harness`,
         `fail-green-not-passed-harness`, `fail-red-summary-zero`, `fail-single-change-same`,
         `fail-single-change-second-pair`, `fail-noncanonical-legacy-canonical`,
         `fail-lifecycle-case`, `fail-format-cr`, `fail-not-run-cites-log`;
       - H1: `fail-log-name-r0-link` (the r0 `mutations/<Id>.red.txt` form is rejected);
       - H3: `fail-shared-signature-group` (two annotated logs with 3 failures each and one
         signature report `MUT.duplicate-output`) and `fail-shared-signature-same-mutation`
         (annotated pair with the same `path:line`);
       - L1: `workflow-guard.fail-evidence-base-split` (the four tokens spread over two steps) and
         `workflow-guard.fail-evidence-base-interpolated` (`${{ github.ref }}` inside `run:`).
     - The `evidence-guard.pass` tree additionally contains: canonical links in the r1 form; two
       rows where different mutations fail one test with different assertion text (no annotation,
       no finding); an annotated shared-signature pair (no finding, one `INFO` line); a legacy entry
       for a file present and merged at the generated base.
     - **Clause coverage.** Every clause of every rule in the Scope table has a fixture that
       produces that rule's id through that clause alone; one fixture may serve several clauses only
       when it is a separate self-test case per clause. The evidence lists clause -> fixture. A
       clause with no fixture blocks merge.
   - `build.fsx evidence-guard` exits 0 on the repo and reports at least 25 `red` rows in 0002c's
     table, and `INFO 0 rows accepted via HEAD-line fallback`. Its detail line names the merge base
     and the number of canonical tables scanned. 0002b's table is legacy.
   - `MUT.lifecycle` reports 0 findings on the repo after the backfill (0001, 0002, 0003, 0004, 0019
     and 0002b frozen and `Done` in both sources; 0004 because it merges first).
   - **Signature calibration (recorded in the evidence, measured 2026-12-17 by the r1 author with
     a shell model of the r1 signature; the F# guard must reproduce these counts):**
     - rejected 0004b batch (29 red logs): collision groups A1-A5, B1-B5, C1-C5, E1/E2/E4, D1/D4
       (the 20 group-run fakes, 3 to 9 failures each, so no annotation can admit them) and D2/D3
       (two single-failure runs of one test with distinct timings, admissible only when annotated; a
       false claim the annotation would admit, see "Stated limits");
     - honest 0004b re-runs (50 red logs): 3 pairs, C2/I1, C3/I3, D2/D6, each a single failure with
       different mutation lines, admissible by annotation;
     - 0004 at `5142f9d` (65 red logs): 0 collisions; 0002c's own logs and 0002b's: 0 collisions.
   - 0002c's own PR run is green against its base. Through the bootstrap rule, the backfilled goals
     are frozen and 0002c is not, so 0002c's logs run the content rules. The push run on `main` after
     the squash is also green, with base = `HEAD`. Both run ids are recorded.
   - The guard run on a copy of the rejected 0004b batch (`Q:/repos/ghcp-wt/g0004b-mutation-logs-rejected/`,
     converted mechanically into the new header format in a temp tree, never committed) reports
     `MUT.duplicate-output` for every one of the 20 group-run logs, before and after adding
     `shared-signature` annotations to all of them. The finding count is recorded in the evidence.
     This is a host-local judging artifact only: the path exists on the operator host, not in CI.
   - The in-flight report: guard findings per rule for 0004b, 0004c and 0019a heads merged with
     0002c's head in temp worktrees, recorded in the evidence (see "Migrating in-flight goals").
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
4. **Out of scope.** Egress (0002b); converting 0001-0003 evidence; re-running 0004's rows beyond
   the guard's findings (the re-runs it does require are listed under "Migrating in-flight goals"); mutation tooling that applies
   mutations automatically; product code.
5. **Evidence plan.** `docs/evidence/0002c-mutation-evidence-guard.md` in the format above, with logs
   under `docs/evidence/0002c-mutation-evidence-guard/mutations/`:
   - one row per `MUT.*` rule (19), each mutating that rule's check in its module and citing
     `harness:evidence-guard.fail-<rule>`;
   - plus the two harness result branches (`MUT.red-not-failed`, `MUT.green-not-passed` harness
     clauses), the column-0 result-line rule, and the assertion block's inclusion in the signature
     (cites `harness:evidence-guard.pass`, which then reports the honest-collision pair);
   - plus `WF.guards-full-history` disabled -> `harness:workflow-guard.fail-shallow-guards`;
   - plus merge-base freezing replaced by head freezing ->
     `harness:evidence-guard.fail-frozen-at-head-only`.

   That is at least 25 rows. Links use the r1 form. Each cites a distinct case, so the red outputs
   differ; all are `red`, and the file passes its own guard. Also include the rejected 0004b batch
   result, the signature calibration, the clause -> fixture list, the in-flight report, the 0004
   re-run list (row, new `commit:`, reason) and the lifecycle backfill diff.
6. **Mergeable alone.** Yes. It adds a guard, fixtures, a CI flag and docs. Expected run: about
   8-12 h, verified on all tier-1 RIDs (win-x64 local, linux-x64 non-root container plus CI,
   osx-arm64 CI). The guard is pure F# file and git processing.
