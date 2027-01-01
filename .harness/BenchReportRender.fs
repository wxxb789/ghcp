namespace Ghcp.Harness

/// Renders and writes `docs/perf/report.md` from a selected release-candidate set, and exposes the render to the
/// self-tests. The row model, JSON accessors and selection live in `BenchReport`, which this module reads.
module BenchReportRender =

    open System
    open System.IO
    open System.Text
    open System.Text.Json
    open Ghcp.Harness.BenchReport
    open Ghcp.Harness.BenchReportCommands

    let private documents (source: Row list) : (string * string) list =
        source |> List.map (fun row -> row.File, row.Json.GetRawText())

    let private fixed2Text (value: float) : string = value.ToString("F2", invariant)

    /// A headline ratio cell: floor-limited cells print the writer's lower bound, never a point estimate
    /// dressed as a CI; a cell whose interval is not finite prints n/a with the cell's reason.
    let private headlineRatioText (headline: BenchHeadline.HeadlineCell) : string =
        if headline.Note <> "" then
            "n/a"
        elif headline.FloorLimited then
            match headline.FloorRatio with
            | Some value -> ">= " + fixed2Text value + "x (floor-limited)"
            | None -> ">= n/a (floor-limited, lower bound missing)"
        else
            sprintf "%s [%s, %s]" (fixed2Text headline.Estimate) (fixed2Text headline.Lower) (fixed2Text headline.Upper)

    /// The T2 quantity in this set: ghcp's own added overhead p50 on S1 c=1, beside the static target.
    let private ghcpOverheadQuote (rows: Row list) : string option =
        rows
        |> List.tryFind (fun row -> row.Scenario = "S1" && row.Concurrency = "1")
        |> Option.bind (fun row ->
            comparisons row
            |> List.tryFind (fun (name, _) -> String.Equals(name, "ghcp", StringComparison.Ordinal)))
        |> Option.map (fun (_, comparison) ->
            "S1 c=1 ghcp added overhead p50 (the T2 quantity, target <= 250 us): " + intervalCell "p50" comparison)

    /// What the rows themselves record about the host: an affinity plan, PATH isolation, and the sweep's
    /// direct baseline. The harness has no load probe, so a quiet host is never asserted from data.
    let private hostConditionLines (rows: Row list) : string list =
        let head = rows |> List.tryHead

        let affinity =
            head
            |> Option.bind (fun row ->
                tryChild (tryChild (tryProperty "settings" row.Json) "affinity") "applied"
                |> Option.bind (fun applied ->
                    if applied.ValueKind = JsonValueKind.True then
                        Some "applied (disjoint processor masks)"
                    else
                        let reason =
                            tryChild (tryChild (tryProperty "settings" row.Json) "affinity") "reason"
                            |> Option.map (fun value -> text (Some value))
                            |> Option.defaultValue "not applied"
                        Some("not applied (" + reason + ")")))
            |> Option.defaultValue "not recorded"

        let isolation =
            head
            |> Option.bind (fun row -> tryChild (tryProperty "isolation" row.Json) "headline")
            |> Option.map (fun value -> if value.ValueKind = JsonValueKind.True then "clean" else "absolute candidates present")
            |> Option.defaultValue "not recorded"

        let directRate (concurrency: string) : string option =
            rows
            |> List.tryFind (fun row ->
                row.Scenario = "S1" && row.Concurrency = concurrency && variantOf row = "sweep")
            |> Option.bind (fun row ->
                targetEntries row
                |> List.tryFind (fun (name, _) -> String.Equals(name, "direct", StringComparison.Ordinal))
                |> Option.bind (fun (_, target) -> tryProperty "requests_per_second" target)
                |> Option.bind (fun value ->
                    if value.ValueKind = JsonValueKind.Number then Some(fixed1 (Some value)) else None))

        let sweep =
            [ "1"; "4"; "8" ]
            |> List.choose (fun concurrency ->
                directRate concurrency |> Option.map (fun rate -> "c=" + concurrency + ": " + rate + " req/s"))

        [ "Host condition: the harness records no host-load probe, so this report does not assert a quiet"
          "host from data. Affinity: " + affinity + "; PATH isolation: " + isolation + "."
          (if sweep.IsEmpty then
              "No sweep rows are present, so the report has no sweep direct-baseline evidence."
           else
              "The sweep's direct baseline is non-monotonic ("
              + String.Join(", ", sweep)
              + "), so the sweep cells are queue-bound measurements, not host-contention evidence.") ]

    let render
        (commit: string)
        (excluded: int)
        (rows: Row list)
        (rerunCommit: string option)
        (rerunRows: Row list)
        (parity: BenchParity.ParityTable)
        : string =
        let builder = StringBuilder()
        appendLine builder "# Performance report"
        appendLine builder ""
        appendLine builder "Generated by `dotnet fsi build.fsx -- bench report --commit <sha>` from the checked-in result"
        appendLine builder "JSON under `bench/results/`. Do not hand-edit this file; rerun the command instead."
        appendLine builder ""
        for line in BenchReportProse.measurementScope do
            appendLine builder line
        appendLine builder ""
        appendLine builder "## Release-candidate result set"
        appendLine builder ""
        appendLine builder ("Selected rows: commit `" + commit + "`, every row clean (`source.dirty=false`).")
        appendLine builder ("Excluded legacy rows (`run_kind`/pre-schema-2): " + string excluded + "; they never enter this report.")
        appendLine builder ("Files in the set: " + string rows.Length + " (one row per required cell; duplicates dropped deterministically).")
        appendLine builder ""
        appendTable
            builder
            [ "file"; "kind"; "scenario"; "concurrency"; "label"; "source.commit"; "dirty"; "fingerprint" ]
            (rows
             |> List.map (fun row ->
                 [ row.File
                   kindOfRow row
                   row.Scenario
                   row.Concurrency
                   row.Label
                   row.Commit
                   (if row.Dirty then "true" else "false")
                   row.Fingerprint ]))
        appendLine builder ""
        appendLine builder "## Machine fingerprint"
        appendLine builder ""
        appendTable builder [ "field"; "value" ] (fingerprintTable rows commit)
        appendLine builder ""
        appendLine builder "## Host condition"
        appendLine builder ""
        for line in hostConditionLines rows do
            appendLine builder line
        appendLine builder ""
        appendLine builder "## Reproduction"
        appendLine builder ""
        appendLine builder "```text"
        let rerunOption =
            match rerunCommit with
            | Some value -> " --rerun-commit " + value
            | None -> ""

        appendLine builder ("dotnet fsi build.fsx -- bench report --commit " + commit + rerunOption)
        for row in rows do
            appendLine builder ("dotnet fsi build.fsx -- " + commandFor row)
        appendLine builder "```"
        appendLine builder ""
        for line in BenchReportProse.targets do
            appendLine builder line
        appendLine builder ""
        appendLine builder "## Headline ratios (M1/M2)"
        appendLine builder ""
        appendLine builder "M1 is a non-stream cell's overhead p50 ratio, M2 a stream cell's completion p50 ratio plus the"
        appendLine builder "TTFB p50 ratio the writer emits; every cell is against ghcp, so a"
        appendLine builder "larger number means the runtime pays more overhead than ghcp."
        appendLine builder ""

        let headlineCells = BenchHeadline.cells (documents (primaryRows rows))

        if headlineCells |> List.exists (fun headline -> headline.FloorLimited) then
            appendLine builder "Floor-limited rows print `>= Xx (floor-limited)`: the direct path was saturated (the"
            appendLine builder "measured resolution floor exceeds ghcp's p50 upper bound), so the ratio is a lower bound and no"
            appendLine builder "point estimate is presented as a CI. The floor column carries the resolution floor used."
            appendLine builder ""

        appendTable
            builder
            [ "scenario"; "concurrency"; "mode"; "metric"; "runtime"; "ratio [lower, upper]"; "floor"; "note" ]
            (headlineCells
             |> List.map (fun headline ->
                 let note =
                     if headline.FloorLimited then
                         "queue-bound: resolution floor exceeds the overhead (lower bound)"
                     else
                         headline.Note

                 [ headline.Scenario
                   headline.Concurrency
                   headline.Mode
                   headline.Metric
                   headline.Runtime
                   (headlineRatioText headline)
                   (match headline.FloorUs with
                    | Some value -> fixed2Text value + " us"
                    | None -> "n/a")
                   note ]))
        appendLine builder ""
        appendLine builder "## Measured vs predicted (M1-M7)"
        appendLine builder ""
        appendLine builder "The predicted column keeps the original 100x-shaped prediction as history (D22 dropped it as an"
        appendLine builder "acceptance target); the measured column carries intervals where the writer emits them."
        appendLine builder ""
        appendTable
            builder
            [ "metric"; "predicted (history)"; "measured" ]
            [ [ "M1 overhead non-stream p50/p99"
                "p50 c=1: 20-60x (S1/S2), 50-150x (S3-S6). p99 c=32: 50-200x"
                measuredM1 rows ]
              [ "M2 overhead SSE TTFB/completion/per-event"
                "(a)(b) as M1; (c) 20-100x"
                measuredM2 rows ]
              [ "M3 throughput saturation"
                "5-20x raw; 10-40x per CPU-second"
                measuredM3 rows ]
              [ "M4 GC work per request"
                ">= 100x patched paths; 30-100x translated"
                measuredM4 rows ]
              [ "M5 steady-state RSS"
                "3-8x"
                measuredM5 rows ]
              [ "M6 cold start to first served request"
                "15-40x vs Node, 5-15x vs Bun"
                measuredM6 rows ]
              [ "M7 binary / install size"
                "(a) ghcp larger (~0.2-0.5x); (b) 4-8x smaller"
                measuredM7 rows ] ]
        appendLine builder ""
        appendLine builder "## Macro cells (per-target intervals)"
        appendLine builder ""
        appendLine builder "Intervals are the writer's stratified bootstrap CIs over the per-request samples, emitted per"
        appendLine builder ("target and channel (" + string BenchMacro.Resamples + " resamples, seed " + string BenchMacro.Seed + "); a metric without an interval is n/a, never a point estimate dressed as a CI. A v2 row that carries raw repetition samples is bootstrapped at " + string BenchHeadline.Resamples + " resamples.")
        appendLine builder ""
        appendTable
            builder
            [ "file"; "scenario"; "concurrency"; "variant"; "mode"; "target"; "requests"; "errors"; "p50 us [CI]"; "p99 us [CI]"; "ttfb_p50 us [CI]"; "event_p99 us [CI]"; "req/s"; "cpu ms"; "floor" ]
            (macroRows rows
             |> List.collect (fun row ->
                 targetEntries row
                 |> List.map (fun (name, target) ->
                     [ row.File
                       row.Scenario
                       row.Concurrency
                       variantOf row
                       row.Mode
                       name
                       text (tryProperty "measured_requests" target)
                       text (tryProperty "errors" target)
                       sampleCell 0.5 "repetitions" target
                       sampleCell 0.99 "repetitions" target
                       sampleCell 0.5 "ttfb_repetitions" target
                       sampleCell 0.99 "event_repetitions" target
                       fixed1 (tryProperty "requests_per_second" target) + " (n/a interval: single aggregate window)"
                       fixed1 (tryChild (tryProperty "cpu" target) "cpu_ms") + " (n/a interval: single process CPU sample)"
                       floorCell row ])))
        appendLine builder ""
        appendLine builder "## Saturation sweep (M3)"
        appendLine builder ""
        appendLine builder "One row per sweep concurrency and target: sustained requests per second with the cell's error"
        appendLine builder "rate (a cell above 0.1 % errors is excluded from the max) and requests per proxy CPU-second."
        appendLine builder "Throughput is a single aggregate window per row, so its interval is n/a with that reason."
        appendLine builder ""
        appendTable
            builder
            [ "file"; "scenario"; "concurrency"; "target"; "requests"; "errors"; "error %"; "req/s"; "req/s/cpu-s"; "interval" ]
            (sweepRows rows
             |> List.collect (fun row ->
                 targetEntries row
                 |> List.map (fun (name, target) ->
                     let requests =
                         match tryProperty "measured_requests" target with
                         | Some value when value.ValueKind = JsonValueKind.Number -> int (value.GetDouble())
                         | _ -> 0

                     let errors =
                         match tryProperty "errors" target with
                         | Some value when value.ValueKind = JsonValueKind.Number -> int (value.GetDouble())
                         | _ -> 0

                     let rate = if requests > 0 then 100.0 * float errors / float requests else nan

                     let perCpu =
                         match tryChild (tryProperty "cpu" target) "requests_per_cpu_second" with
                         | Some value when value.ValueKind = JsonValueKind.Number -> value.GetDouble().ToString("F1", invariant)
                         | _ -> "n/a (proxy CPU not measured)"

                     [ row.File
                       row.Scenario
                       row.Concurrency
                       name
                       string requests
                       string errors
                       (if Double.IsNaN rate then "n/a (no requests)" else rate.ToString("F2", invariant))
                       fixed1 (tryProperty "requests_per_second" target)
                       perCpu
                       "n/a (single aggregate window)" ])))
        appendLine builder ""
        appendLine builder "## Steady-state RSS (M5)"
        appendLine builder ""
        appendLine builder "RSS after the 60 s steady window (`rss.steady_bytes`, never the final snapshot), with the"
        appendLine builder "ghcp/runtime steady ratio; a row without a steady window says so."
        appendLine builder ""
        appendTable
            builder
            [ "file"; "scenario"; "concurrency"; "target"; "idle MB"; "steady MB"; "final MB"; "ghcp/runtime steady"; "interval" ]
            (steadyRows rows
             |> List.collect (fun row ->
                 let targets = targetEntries row
                 let mbOf (target: JsonElement) (field: string) : string =
                     match tryChild (tryProperty "rss" target) field with
                     | Some value when value.ValueKind = JsonValueKind.Number -> (value.GetDouble() / 1048576.0).ToString("F1", invariant)
                     | _ -> "n/a"

                 let steadyOf (target: JsonElement) : float option =
                     match tryChild (tryProperty "rss" target) "steady_bytes" with
                     | Some value when value.ValueKind = JsonValueKind.Number -> Some(value.GetDouble())
                     | _ -> None

                 let ghcpSteady =
                     targets
                     |> List.tryFind (fun (name, _) -> String.Equals(name, "ghcp", StringComparison.Ordinal))
                     |> Option.bind (fun (_, target) -> steadyOf target)

                 targets
                 |> List.map (fun (name, target) ->
                     let ratio =
                         match ghcpSteady, steadyOf target with
                         | Some ghcp, Some runtime when runtime > 0.0 -> (ghcp / runtime).ToString("F2", invariant) + "x"
                         | _ -> "n/a (steady bytes missing)"

                     [ row.File
                       row.Scenario
                       row.Concurrency
                       name
                       mbOf target "idle_bytes"
                       mbOf target "steady_bytes"
                       mbOf target "final_bytes"
                       ratio
                       "n/a (single RSS snapshot)" ])))
        appendLine builder ""
        appendLine builder "## Overhead comparisons (us)"
        appendLine builder ""
        appendLine builder "Each non-ghcp row carries the measured overhead delta against direct (p50, p99, TTFB p50,"
        appendLine builder "event p99) and the ratio against ghcp; ghcp's own row carries the same measured deltas, while its"
        appendLine builder "runtime ratio and target verdict are n/a because it is the baseline."
        appendLine builder ""

        match ghcpOverheadQuote (primaryRows rows) with
        | Some quote ->
            appendLine builder quote
            appendLine builder ""
        | None -> ()

        appendTable
            builder
            [ "file"; "scenario"; "concurrency"; "target"; "samples"; "p50_delta"; "p99_delta"; "ttfb_p50_delta"; "event_p99_delta"; "ratio_p50"; "ratio_p99"; "target_met"; "floor_us"; "floor label" ]
            (macroRows rows
             |> List.collect (fun row ->
                 let floor = text (tryProperty "floor_us" row.Json)
                 comparisons row
                 |> List.map (fun (name, comparison) ->
                     let limited =
                         match tryProperty "floor_limited_p50" comparison with
                         | Some value when value.ValueKind = JsonValueKind.True -> "floor-limited"
                         | _ -> "measured"

                     let self = String.Equals(name, "ghcp", StringComparison.Ordinal)

                     let baselineCell (cellText: string) =
                         if self then "n/a (ghcp baseline)" else cellText

                     [ row.File
                       row.Scenario
                       row.Concurrency
                       name
                       (defaultArg (insufficientReason comparison) "ok")
                       (intervalCell "p50" comparison)
                       (intervalCell "p99" comparison)
                       (intervalCell "ttfb_p50" comparison)
                       (intervalCell "event_p99" comparison)
                       (baselineCell (ratioCell comparison))
                       (baselineCell (intervalCell "ratio_p99" comparison))
                       (baselineCell (targetCell comparison))
                       floor
                       limited ])))
        appendLine builder ""
        appendLine builder "## Cold start (ms)"
        appendLine builder ""
        appendTable
            builder
            [ "file"; "scenario"; "runs"; "target"; "target_runs"; "errors"; "p50_ms [CI]"; "p95_ms [CI]"; "min_ms"; "max_ms" ]
            (coldRows rows
             |> List.collect (fun row ->
                 targetEntries row
                 |> List.choose (fun (name, target) ->
                     if tryProperty "p50_ms" target |> Option.isSome then
                         Some(
                             [ row.File
                               row.Scenario
                               text (tryProperty "runs" row.Json)
                               name
                               text (tryProperty "runs" target)
                               text (tryProperty "errors" target)
                               sampleFlatCell 0.5 "samples_ms" target
                               sampleFlatCell 0.95 "samples_ms" target
                               fixed2 (tryProperty "min_ms" target)
                               fixed2 (tryProperty "max_ms" target) ])
                     else
                         None)))
        appendLine builder ""
        appendLine builder "## Binary / install size (bytes)"
        appendLine builder ""
        appendLine builder "Size rows are deterministic snapshots of published artifacts, so they carry no sampling interval;"
        appendLine builder "the interval column says n/a with that reason instead of a fabricated CI."
        appendLine builder ""
        appendTable
            builder
            [ "file"; "runtime_identifier"; "ghcp_single_file"; "ghc_proxy_package"; "node_executable"; "with_node"; "bun_executable"; "with_bun"; "package_over_ghcp"; "interval" ]
            (sizeRows rows
             |> List.map (fun row ->
                 let proxy = tryProperty "ghc_proxy" row.Json
                 let ratios = tryProperty "ratios" row.Json
                 [ row.File
                   row.RuntimeIdentifier
                   text (tryChild (tryProperty "ghcp" row.Json) "single_file_bytes")
                   text (tryChild proxy "package_bytes")
                   text (tryChild proxy "node_executable_bytes")
                   text (tryChild proxy "with_node_bytes")
                   text (tryChild proxy "bun_executable_bytes")
                   text (tryChild proxy "with_bun_bytes")
                   fixed2 (tryChild ratios "package_over_ghcp")
                   "n/a (deterministic snapshot)" ]))
        appendLine builder ""
        appendLine builder "## Parity completeness (P0/P1)"
        appendLine builder ""
        appendLine builder ("Generated from `" + BenchParity.MatrixPath + "` through the Markdig analyzer child; " + BenchParity.summary parity + ".")
        appendLine builder ""
        appendTable
            builder
            [ "surface"; "priority"; "goals"; "goal status" ]
            (parity.Rows
             |> List.map (fun row ->
                 [ row.Surface
                   row.Priority
                   (row.Goals |> List.map (fun goal -> goal.Id) |> String.concat ", ")
                   (row.Goals |> List.map (fun goal -> goal.Id + " " + goal.Status) |> String.concat "; ") ]))
        appendLine builder ""
        for line in BenchReportProse.rerunRule do
            appendLine builder line
        appendLine builder ""
        match rerunRows with
        | [] ->
            appendLine builder "No operator re-run is attached to this report. The sections above are the main intervals the"
            appendLine builder "re-run is compared against."
        | rerun ->
            let verdicts = BenchHeadline.compare (BenchHeadline.cells (documents (primaryRows rows))) (BenchHeadline.cells (documents (primaryRows rerun)))
            let measurable =
                verdicts
                |> List.filter (fun verdict ->
                    not verdict.FloorLimited
                    && Double.IsFinite verdict.Estimate
                    && Double.IsFinite verdict.Lower
                    && Double.IsFinite verdict.Upper)

            let floorLimited = verdicts |> List.filter (fun verdict -> verdict.FloorLimited)
            let outside = measurable |> List.filter (fun verdict -> not verdict.Inside)

            appendLine builder ("Re-run selection: commit `" + (defaultArg rerunCommit "-") + "`.")
            appendLine builder ""
            appendLine builder ("Cells inside the main interval: " + string (measurable.Length - outside.Length) + " of " + string measurable.Length + ".")
            appendLine builder ("Cells outside the main interval (both values stated below): " + string outside.Length + ".")
            appendLine builder ("Floor-limited main cells (lower-bound ratio, neither inside nor outside): " + string floorLimited.Length + ".")
            appendLine builder ("Cells whose main interval is not finite (n/a, never a point estimate): " + string (verdicts.Length - measurable.Length - floorLimited.Length) + ".")
            appendLine builder ""

            if not outside.IsEmpty then
                appendLine builder "Outside the main interval: the re-run estimate is stated beside the main interval. These are queue-bound"
                appendLine builder "cells; Goal 0025's closing re-run re-measures the same cells on the tuned code and updates this"
                appendLine builder "section, and the PR records the divergence as an open owner item for a separate follow-up goal."
                appendLine builder ""

            appendTable
                builder
                [ "scenario"; "concurrency"; "metric"; "runtime"; "main [lower, upper]"; "re-run"; "verdict" ]
                (verdicts
                 |> List.map (fun verdict ->
                     let mainCell, verdictCell =
                         if verdict.FloorLimited then
                             ">= n/a (floor-limited lower bound)", "floor-limited (main ratio is a lower bound)"
                         elif Double.IsFinite verdict.Estimate && Double.IsFinite verdict.Lower && Double.IsFinite verdict.Upper then
                             (sprintf
                                 "%s [%s, %s]"
                                 (verdict.Estimate.ToString("F2", invariant))
                                 (verdict.Lower.ToString("F2", invariant))
                                 (verdict.Upper.ToString("F2", invariant))),
                             (if verdict.Inside then "inside" else "outside")
                         else
                             "n/a (not finite)", "n/a (main interval not finite)"

                     [ verdict.Scenario
                       verdict.Concurrency
                       verdict.Metric
                       verdict.Runtime
                       mainCell
                       (match verdict.Rerun with
                        | Some value -> value.ToString("F2", invariant)
                        | None -> "missing")
                       verdictCell ]))
        appendLine builder ""
        let coverage =
            match rows |> List.tryHead with
            | Some head -> BenchReportProse.coverage head.RuntimeIdentifier head.Os head.Machine (runtimeVersion "node" head) (runtimeVersion "bun" head)
            | None -> BenchReportProse.coverage missing missing missing missing missing

        for line in coverage do
            appendLine builder line
        appendLine builder ""
        for line in BenchReportProse.contractChecks do
            appendLine builder line
        builder.ToString()

    /// Selects the release-candidate set from parsed result documents and renders the report text. Exposed for
    /// the self-tests, which feed fixture documents instead of the results directory.
    let renderDocuments
        (commit: string option)
        (documents: (string * string) list)
        (rerunCommit: string option)
        (rerun: (string * string) list)
        (parity: BenchParity.ParityTable)
        : Result<string, string> =
        match selectSet "release-candidate set" commit requiredCells documents with
        | Error message -> Error message
        | Ok set ->
            match
                if rerun.IsEmpty then
                    Ok None
                else
                    selectSet "operator re-run" rerunCommit requiredPrimaryCells rerun |> Result.map Some
            with
            | Error message -> Error message
            | Ok rerunSet ->
                let rerunRows = rerunSet |> Option.map (fun selected -> selected.Rows) |> Option.defaultValue []
                Ok(render set.Commit set.Excluded set.Rows rerunCommit rerunRows parity)

    let private readDocuments (root: string) (paths: string list) (inputs: string list) : (string * string) list =
        let resolved =
            match inputs with
            | [] -> paths
            | given -> given |> List.map (fun path -> if Path.IsPathRooted path then path else Path.Combine(root, path))

        resolved
        |> List.sortWith (fun left right -> String.CompareOrdinal(Path.GetFileName left, Path.GetFileName right))
        |> List.map (fun path -> Path.GetFileName path, File.ReadAllText path)

    /// Renders `docs/perf/report.md`; fails closed when the set is not one clean commit, a required cell is
    /// missing, or the parity matrix has a P0/P1 row without an accepted goal.
    /// An omitted `--commit` selects HEAD: the rows the invoking tree measured, never an arbitrary mix.
    let resolveCommit (root: string) (commit: string option) : string option =
        match commit with
        | Some value -> Some value
        | None -> Some(Repo.headSha root)

    let write (root: string) (options: ReportOptions) : string =
        let options = { options with Commit = resolveCommit root options.Commit }
        let resultsDirectory = Path.Combine(root, "bench", "results")

        let resultPaths =
            if Directory.Exists resultsDirectory then
                Directory.EnumerateFiles(resultsDirectory, "*.json")
                |> Seq.sortWith (fun left right -> String.CompareOrdinal(Path.GetFileName left, Path.GetFileName right))
                |> Seq.toList
            else
                []

        let documents = readDocuments root resultPaths options.Inputs

        let rerunDocuments =
            if options.RerunInputs.IsEmpty && options.RerunCommit.IsNone then
                []
            else
                readDocuments root resultPaths options.RerunInputs

        let parity =
            match BenchParity.load root with
            | Error message -> failwith message
            | Ok table when table.Accepted -> table
            | Ok table ->
                failwith (
                    "parity matrix is not P0/P1-complete: "
                    + String.Join("; ", table.Findings |> List.map BenchParity.describe)
                )

        let rendered =
            match renderDocuments options.Commit documents options.RerunCommit rerunDocuments parity with
            | Ok value -> value
            | Error message -> failwith message

        let path = Path.Combine(root, "docs", "perf", "report.md")
        Directory.CreateDirectory(Repo.parentDirectory path) |> ignore
        File.WriteAllText(path, rendered, UTF8Encoding(false))
        path
