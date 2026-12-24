# 0002g - Evidence guard and test-runner hardening (follow-up to 0002e)

Status: Provisional - refine before activation. Needs its own self-contained Done-when with a must-fail per item.
Prerequisite: 0002e. Independent of 0002f; whichever merges second rebases.

Recorded by the 0002e merge review (2026-12-24). None of these breaks a 0002e Done-when item; each is
secondary hardening found in the final audit and kept out of 0002e to bound its scope.

## Items

1. **Line readers in 0002e modules.** `EvidenceLifecycle.firstLine`/`parseStemList`, `EvidenceGuard.blameLineIs`
   and `SelfTestEvidence.git` still split captured stdout with `Output.nonEmptyLines`. Move them to
   `LineText.lines`/`LineText.single` (or `git -z`), and read the `TestEgress` detector stderr line through a
   reviewed `LineText` stderr entry point (0002d keeps `LineText` stdout-only, so this is a registry change).
2. **One byte line reader.** `EvidenceGuard.workingLineIs` and `DeprecatedFieldGuard.readUtf8PhysicalLines` each
   carry a `SequenceReader<byte>` line splitter with its own trailing-CR rule. Replace both with one typed
   primitive (one row in `parser-primitives.json`, one self-test for LF, CRLF, lone CR and a missing final LF).
3. **v1 manifest compare.** `MUT.v1-manifest` compares the manifest text with its base copy as a string. Compare
   the raw blob bytes (`git cat-file --batch`), as `MUT.v1-tampered` already does.
4. **Completion strictness everywhere.** `Gate` (`test`), `CliRuns` and `TestEgress` accept a TRX with
   `failed=0` and a zero exit code. Require the same completed-run rule as `test --aot` and evidence green logs
   (`ResultSummary outcome="Completed"`, `executed=passed` up to allowlisted skips).
5. **Exactly one cite result.** `harness-and-ci.md` says each cite needs exactly one failed (red) and one passed
   (green) result; the guard checks "at least one" outside shared-signature groups. Make it exact, or reword the
   rule.
6. **Guards wall time (D14).** The `guards` job runs about 450 to 560 s on hosted runners, above the 0002d P6
   cap of 391 s, on `main` as well as on PRs; most of the spread is `platform-guard`. Re-baseline the cap from
   recorded runs or cut the job's wall time.

## Out of scope

0002f items; product code.
