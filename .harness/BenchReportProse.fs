namespace Ghcp.Harness

/// Static prose sections of `docs/perf/report.md`: owner targets, measured coverage, the contract commands and
/// the operator re-run rule. Text only, so the rendered report stays byte-identical for identical inputs.
module BenchReportProse =

    /// Scope statement every rendered report carries: this set is the pre-tuning baseline, and goal 0025 owns the
    /// post-tuning re-run of the same matrix.
    let measurementScope : string list =
        [ "**Measurement scope:** this result set measures the code at the reported release-candidate commit,"
          "before the Goal 0025 performance tuning. Goal 0025 ends by re-running this matrix and updating this"
          "report on the final tuned code; no number below measures post-tuning code." ]

    let targets : string list =
        [ "## Targets and acceptance"
          ""
          "The owner decisions are the acceptance record (`docs/design.md`): D22 set the phase-B targets and"
          "dropped the 100x prediction, D23 accepted targets 2 and 3 as unreachable, and D24 accepted target 1"
          "as missed at its measured gap. The original 100x prediction appears in the M1-M7 rows as history"
          "only; it is not an acceptance target."
          ""
          "| target | definition | decision | decision-record measurement |"
          "|---|---|---|---|"
          "| T1 | no scenario slower than the same-run Node baseline | accepted as missed (D24) | S3 short in all five D24 windows by 248-412 us (7-11 % of p50); S7 window 2 at 0.981x [0.962, 0.998], window 1 at 1.16x |"
          "| T2 | small-request S1 added overhead p50 <= 250 us | accepted unreachable (D23) | 446.6 us on the quietest D23 window against Bun's own 418.8 us for the same hop |"
          "| T3 | cold start to first served request <= 200 ms p50 | accepted unreachable (D23) | 207.05 ms p50 in the D23 window, bound by the remote editor-version probe |"
          ""
          "The `decision-record measurement` column is the accepted record. This result set's own measurement of"
          "the same targets is the M1/M2 headline table, the S1 c=1 ghcp added overhead quoted in the overhead"
          "section (the T2 quantity), and the M6 cold start and M7 size rows below." ]

    let coverage (rid: string) (os: string) (machine: string) (node: string) (bun: string) : string list =
        [ "## Measured host coverage"
          ""
          "| runtime_identifier | os | machine | node | bun |"
          "|---|---|---|---|---|"
          (sprintf "| %s | %s | %s | %s | %s |" rid os machine node bun)
          ""
          "Tier-1 platforms are win-x64, linux-x64 and osx-arm64 (all built, tested, AOT-published and"
          "smoke-tested per PR). This report covers the rows the result set names above and nothing else."
          ""
          "**macOS is not covered.** PR #25 paused the tier-1 osx-arm64 leg because GitHub-hosted macOS runner"
          "capacity was insufficient, and the owner keeps design decision 2 as the target. No claim of a"
          "verified macOS artifact may be made from this report: restoring the `ci.yml` tier-1 matrix line and"
          "the matching `WorkflowGuard` RID relaxation, then re-running this report on a head that includes the"
          "restored leg, is the precondition." ]

    let contractChecks : string list =
        [ "## Contract checks"
          ""
          "The report is one input of the goal's Done-when; these commands run beside it on the same commit:"
          ""
          "```text"
          "dotnet fsi build.fsx -- bench equivalence --scenario all --no-publish   # S1-S7 equivalent to ghc-proxy"
          "dotnet fsi build.fsx -- bench parity-completeness --check               # every P0/P1 row accepted"
          "dotnet fsi build.fsx -- gate --group all                                # full local gate"
          "```" ]

    let rerunRule : string list =
        [ "## Operator re-run"
          ""
          "Headline ratios are fixed by construction, so the 14 primary cells have something exact to reproduce."
          "The main set and the re-run set are selected by their own commits: `--commit <rc>` picks the 32-row"
          "main set, `--rerun-commit <rerun>` picks the 14 primary cells the operator re-ran at that clean"
          "commit. Rendering without `--rerun-commit` does not include the re-run comparison."
          ""
          "```text"
          "dotnet fsi build.fsx -- bench macro --scenario all --target direct,ghcp,node,bun --concurrency 1,32 \\"
          "    --duration 30 --warmup-seconds 10 --repetitions 5 --stamp-events --runtime-stats --trace-gc --no-publish"
          "dotnet fsi build.fsx -- bench report --commit <rc> --rerun-commit <rerun>"
          "```"
          ""
          "- M1 (non-stream cells): the overhead p50 ratio of each runtime against ghcp, i.e."
          "  `(runtime p50 - direct p50) / (ghcp p50 - direct p50)` with its bootstrap interval."
          "- M2 (SSE cells): the same construction on completion p50, plus the TTFB p50 ratio the writer emits"
          "  (`comparisons.<runtime>.ttfb_ratio_p50`)."
          "- The operator re-run is compared cell by cell against the intervals in this report: a re-run"
          "  estimate inside the interval confirms the number; one outside it is reported with both values."
          "- A floor-limited cell has only a lower-bound ratio because the direct path was saturated; it is"
          "  neither inside nor outside and is counted apart."
          "- The divergence is an open item in the PR that adds this report. Goal 0025's closing re-run"
          "  re-measures the same cells on the tuned code and updates this section; opening a separate"
          "  follow-up goal for it is the owner's decision, and no such goal exists yet." ]
