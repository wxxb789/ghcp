namespace Ghcp.Harness

module BenchReport =

    open System
    open System.Globalization
    open System.IO
    open System.Text
    open System.Text.Json

    /// What `bench report` reads: explicit result files, or `bench/results/*.json`; one release-candidate set
    /// is selected by commit, and the optional re-run set is selected the same way.
    type ReportOptions =
        { Inputs: string list
          Commit: string option
          RerunInputs: string list
          RerunCommit: string option }

    let DefaultOptions : ReportOptions =
        { Inputs = []
          Commit = None
          RerunInputs = []
          RerunCommit = None }

    let Scenarios = [ "S1"; "S2"; "S3"; "S4"; "S5"; "S6"; "S7" ]
    let Concurrencies = [ 1; 32 ]

    /// The M2(c) inter-event cells, the M3 saturation sweep concurrencies and the M5 steady window are cells the
    /// primary pass cannot stand in for; their settings name the variant.
    let InterEventScenarios = [ "S2"; "S4"; "S5"; "S6"; "S7" ]
    let SweepConcurrencies = [ 1; 2; 4; 8; 16; 32; 64; 128; 256; 512 ]
    let SweepQueueConcurrency = 512.0

    let missing = "-"
    let invariant = CultureInfo.InvariantCulture

    /// One parsed result row: the selecting provenance plus the document the renderer reads.
    type Row =
        { File: string
          Kind: string
          Commit: string
          Dirty: bool
          Scenario: string
          Mode: string
          Concurrency: string
          Label: string
          RuntimeIdentifier: string
          Machine: string
          Os: string
          LogicalCores: string
          DotnetVersion: string
          Fingerprint: string
          Json: JsonElement }

    let tryProperty (name: string) (element: JsonElement) : JsonElement option =
        match element.TryGetProperty name with
        | true, value when value.ValueKind <> JsonValueKind.Undefined && value.ValueKind <> JsonValueKind.Null -> Some value
        | _ -> None

    let tryChild (parent: JsonElement option) (name: string) : JsonElement option =
        parent |> Option.bind (tryProperty name)

    let text (element: JsonElement option) : string =
        match element with
        | Some value ->
            match value.ValueKind with
            | JsonValueKind.String -> Option.ofObj (value.GetString()) |> Option.defaultValue missing
            | JsonValueKind.Number -> value.GetRawText()
            | JsonValueKind.True -> "true"
            | JsonValueKind.False -> "false"
            | _ -> missing
        | None -> missing

    let private numberText (format: string) (element: JsonElement option) : string =
        match element with
        | Some value when value.ValueKind = JsonValueKind.Number -> value.GetDouble().ToString(format, invariant)
        | _ -> missing

    let fixed1 (element: JsonElement option) : string = numberText "F1" element
    let fixed2 (element: JsonElement option) : string = numberText "F2" element
    let fixed0 (element: JsonElement option) : string = numberText "F0" element

    let private megabytes (bytes: float) : string =
        (bytes / 1048576.0).ToString("F1", invariant)

    let private seconds (element: JsonElement option) : string =
        match element with
        | Some value when value.ValueKind = JsonValueKind.Number -> value.GetDouble().ToString("0.###", invariant)
        | _ -> missing

    /// Parses one result row; exposed so the self-tests can classify fixture rows.
    let parseRow (fileName: string) (json: string) : Row =
        use document = JsonDocument.Parse json
        let root = document.RootElement
        if root.ValueKind <> JsonValueKind.Object then
            failwithf "result JSON is not a JSON object: %s" fileName
        let source = tryProperty "source" root
        let kind =
            match text (tryProperty "kind" root) with
            | value when value <> missing -> value
            | _ -> text (tryProperty "run_kind" root)
        let commit = text (tryChild source "commit")
        { File = fileName
          Kind = kind
          Commit = commit
          Dirty = (match tryChild source "dirty" with Some value when value.ValueKind = JsonValueKind.True -> true | _ -> false)
          Scenario = text (tryProperty "scenario" root)
          Mode = text (tryProperty "mode" root)
          Concurrency = text (tryProperty "concurrency" root)
          Label = text (tryProperty "label" root)
          RuntimeIdentifier = text (tryProperty "runtime_identifier" root)
          Machine = text (tryProperty "machine" root)
          Os = text (tryProperty "os" root)
          LogicalCores = text (tryProperty "logical_cores" root)
          DotnetVersion = text (tryProperty "dotnet_version" root)
          Fingerprint = text (tryProperty "fingerprint" root)
          Json = root.Clone() }

    let private cell (value: string) : string =
        let builder = StringBuilder()
        use reader = new StringReader(value)
        let mutable code = reader.Read()
        while code >= 0 do
            let character = char code
            match character with
            | '|' -> builder.Append("\\|") |> ignore
            | '\r'
            | '\n' -> builder.Append(' ') |> ignore
            | _ -> builder.Append(character) |> ignore
            code <- reader.Read()
        builder.ToString()

    let appendLine (builder: StringBuilder) (value: string) : unit =
        builder.Append(value).Append('\n') |> ignore

    let appendTable (builder: StringBuilder) (headers: string list) (rows: string list list) : unit =
        appendLine builder ("| " + String.Join(" | ", headers) + " |")
        appendLine builder ("| " + String.Join(" | ", headers |> List.map (fun _ -> "---")) + " |")
        for row in rows do
            appendLine builder ("| " + String.Join(" | ", row |> List.map cell) + " |")

    let private targets (row: Row) : JsonElement option =
        match tryProperty "targets" row.Json with
        | Some element when element.ValueKind = JsonValueKind.Object -> Some element
        | _ -> None

    let targetEntries (row: Row) : (string * JsonElement) list =
        match targets row with
        | Some element ->
            element.EnumerateObject()
            |> Seq.map (fun property -> property.Name, property.Value)
            |> Seq.sortBy fst
            |> Seq.toList
        | None -> []

    let comparisons (row: Row) : (string * JsonElement) list =
        match tryProperty "comparisons" row.Json with
        | Some element when element.ValueKind = JsonValueKind.Object ->
            element.EnumerateObject()
            |> Seq.map (fun property -> property.Name, property.Value)
            |> Seq.sortBy fst
            |> Seq.toList
        | _ -> []

    let intervalCell (name: string) (comparison: JsonElement) : string =
        match tryProperty name comparison with
        | Some interval ->
            let read (field: string) =
                match tryProperty field interval with
                | Some value when value.ValueKind = JsonValueKind.Number -> Some(value.GetDouble())
                | _ -> None

            match read "estimate", read "lower", read "upper" with
            | Some estimate, Some lower, Some upper when Double.IsFinite estimate && Double.IsFinite lower && Double.IsFinite upper ->
                sprintf "%s [%s, %s]" (estimate.ToString("F2", invariant)) (lower.ToString("F2", invariant)) (upper.ToString("F2", invariant))
            | _ -> "n/a (interval not finite: the overhead estimate crosses zero)"
        | None -> "n/a (not measured)"

    let ratioCell (comparison: JsonElement) : string =
        match tryProperty "floor_limited_p50" comparison with
        | Some value when value.ValueKind = JsonValueKind.True ->
            sprintf ">= %sx (floor-limited)" (fixed2 (tryProperty "floor_limited_ratio_p50" comparison))
        | _ -> intervalCell "ratio_p50" comparison

    let targetCell (comparison: JsonElement) : string =
        match tryProperty "target_met" comparison with
        | Some value when value.ValueKind = JsonValueKind.True -> "met"
        | Some value when value.ValueKind = JsonValueKind.False -> "not met"
        | _ -> missing

    let insufficientReason (comparison: JsonElement) : string option =
        match tryProperty "samples_insufficient" comparison with
        | Some value when value.ValueKind = JsonValueKind.True ->
            let reason =
                match tryProperty "samples_reason" comparison with
                | Some value when value.ValueKind = JsonValueKind.String -> value.GetString()
                | _ -> "insufficient samples"
            Some reason
        | _ -> None

    let macroRows (rows: Row list) = rows |> List.filter (fun row -> row.Kind = "macro")

    let coldRows (rows: Row list) = rows |> List.filter (fun row -> row.Kind = "cold-start")

    let sizeRows (rows: Row list) = rows |> List.filter (fun row -> row.Kind = "size")

    let private repetitionArrays (element: JsonElement option) : float[][] option =
        match element with
        | Some value when value.ValueKind = JsonValueKind.Array ->
            let arrays = ResizeArray<float[]>()

            for repetition in value.EnumerateArray() do
                if repetition.ValueKind = JsonValueKind.Array then
                    let samples = ResizeArray<float>()

                    for sample in repetition.EnumerateArray() do
                        if sample.ValueKind = JsonValueKind.Number then
                            samples.Add(sample.GetDouble())

                    if samples.Count > 0 then
                        arrays.Add(samples.ToArray())

            if arrays.Count > 0 then Some(arrays.ToArray()) else None
        | _ -> None

    let private intervalText (intervals: BenchStatistics.Interval[]) : string =
        let interval = intervals.[0]

        if Double.IsNaN interval.Estimate || Double.IsNaN interval.Lower || Double.IsNaN interval.Upper then
            "n/a (no raw samples)"
        else
            sprintf "%s [%s, %s]" (interval.Estimate.ToString("F2", invariant)) (interval.Lower.ToString("F2", invariant)) (interval.Upper.ToString("F2", invariant))

    let private quantileSuffix (quantile: float) : string =
        sprintf "p%.0f" (quantile * 100.0)

    let private channelOf (field: string) : string =
        match field with
        | "repetitions" -> "latency"
        | "ttfb_repetitions" -> "ttfb"
        | "event_repetitions" -> "event"
        | other -> other

    /// The interval a schema v3 summary row carries for one channel and quantile, e.g. `intervals.latency_p50`.
    let private emittedInterval (name: string) (target: JsonElement) : BenchStatistics.Interval option =
        match tryChild (tryProperty "intervals" target) name with
        | Some value when value.ValueKind = JsonValueKind.Object ->
            let read (field: string) =
                match tryProperty field value with
                | Some number when number.ValueKind = JsonValueKind.Number -> Some(number.GetDouble())
                | _ -> None

            match read "estimate", read "lower", read "upper" with
            | Some estimate, Some lower, Some upper -> Some { Estimate = estimate; Lower = lower; Upper = upper }
            | _ -> None
        | _ -> None

    /// A per-target interval: the writer's emitted interval in a schema v3 summary row, else the raw repetition
    /// samples a v2 row carries; a target with neither is n/a with the reason.
    let sampleCell (quantile: float) (field: string) (target: JsonElement) : string =
        match emittedInterval (channelOf field + "_" + quantileSuffix quantile) target with
        | Some interval -> intervalText [| interval |]
        | None ->
            match repetitionArrays (tryProperty field target) with
            | Some samples -> intervalText (BenchStatistics.sampleIntervals [| quantile |] BenchHeadline.Resamples BenchHeadline.Seed samples)
            | None -> "n/a (no interval or samples in this row)"

    /// The same interval over a flat sample array (cold-start `samples_ms`), read as one stratum.
    let sampleFlatCell (quantile: float) (field: string) (target: JsonElement) : string =
        match tryProperty field target with
        | Some value when value.ValueKind = JsonValueKind.Array ->
            let samples = ResizeArray<float>()

            for sample in value.EnumerateArray() do
                if sample.ValueKind = JsonValueKind.Number then
                    samples.Add(sample.GetDouble())

            if samples.Count = 0 then
                "n/a (no samples in this row)"
            else
                intervalText (BenchStatistics.sampleIntervals [| quantile |] BenchHeadline.Resamples BenchHeadline.Seed [| samples.ToArray() |])
        | _ -> "n/a (no samples in this row)"

    let floorCell (row: Row) : string =
        match tryProperty "floor_us" row.Json with
        | Some value when value.ValueKind = JsonValueKind.Number ->
            let floor = value.GetDouble()
            sprintf "floor %s us" (floor.ToString("F2", invariant))
        | _ -> "floor n/a (resolution floor not measured)"

    let kindOfRow (row: Row) : string =
        match row.Kind with
        | "" -> "legacy"
        | value -> value

    /// Which pass a macro row belongs to: `steady` when it ran the 60 s steady window, `m2c` when it stamped
    /// inter-event 5, `sweep` when it ran the 512-queue saturation pass, else the primary M1/M2 cell.
    let variantOf (row: Row) : string =
        let settings = tryProperty "settings" row.Json

        let number (name: string) =
            tryChild settings name
            |> Option.bind (fun value -> if value.ValueKind = JsonValueKind.Number then Some(value.GetDouble()) else None)

        let steady =
            match tryProperty "steady" row.Json with
            | Some value when value.ValueKind = JsonValueKind.Object ->
                match tryChild (Some value) "seconds" with
                | Some seconds when seconds.ValueKind = JsonValueKind.Number -> seconds.GetDouble() > 0.0
                | _ -> false
            | _ -> false

        let interEvent =
            match tryProperty "inter_event_ms" row.Json with
            | Some value when value.ValueKind = JsonValueKind.Number -> value.GetDouble() > 0.0
            | _ -> false

        let queue = number "upstream_queue_concurrency" |> Option.defaultValue 0.0

        if steady then "steady"
        elif interEvent then "m2c"
        elif queue >= SweepQueueConcurrency then "sweep"
        else "primary"

    let private variantRows (variant: string) (rows: Row list) : Row list =
        rows |> List.filter (fun row -> row.Kind = "macro" && variantOf row = variant)

    let primaryRows (rows: Row list) = variantRows "primary" rows
    let sweepRows (rows: Row list) = variantRows "sweep" rows
    let steadyRows (rows: Row list) = variantRows "steady" rows

    let private isLegacy (row: Row) : bool =
        row.Kind <> "macro" && row.Kind <> "cold-start" && row.Kind <> "size"

    /// The selected release-candidate set: one clean commit, one row per required cell, legacy rows excluded.
    type RcSet =
        { Commit: string
          Rows: Row list
          Documents: (string * string) list
          Excluded: int }

    /// The 14 primary M1/M2 cells: what the operator re-run repeats, and the only cells a re-run set must carry.
    let requiredPrimaryCells (rows: Row list) : string list =
        let macro = macroRows rows

        let has (scenario: string) (concurrency: int) =
            macro
            |> List.exists (fun row ->
                row.Scenario = scenario && row.Concurrency = string concurrency && variantOf row = "primary")

        [ for scenario in Scenarios do
              for concurrency in Concurrencies do
                  if not (has scenario concurrency) then yield sprintf "%s c=%d primary macro" scenario concurrency ]

    /// Everything the release-candidate report needs: the primary pass plus M2(c), the M3 sweep, M5 and M6/M7.
    let requiredCells (rows: Row list) : string list =
        let macro = macroRows rows

        let cell (scenario: string) (concurrency: int) (variant: string) : Row option =
            macro
            |> List.tryFind (fun row ->
                row.Scenario = scenario && row.Concurrency = string concurrency && variantOf row = variant)

        let targetsOf (row: Row) : string list =
            match tryChild (tryProperty "settings" row.Json) "targets" with
            | Some value when value.ValueKind = JsonValueKind.Array ->
                value.EnumerateArray()
                |> Seq.choose (fun item -> if item.ValueKind = JsonValueKind.String then Some(item.GetString()) else None)
                |> Seq.toList
            | _ -> targetEntries row |> List.map fst

        /// M2(c) and M3 rows must carry the contract's four targets; a two-target row is a reduced set and the
        /// report fails closed instead of presenting it as the contract measurement.
        let targetGap (scenario: string) (concurrency: int) (variant: string) (cellLabel: string) : string list =
            match cell scenario concurrency variant with
            | Some row ->
                let targets = targetsOf row
                let missing = [ "node"; "bun" ] |> List.filter (fun target -> not (List.contains target targets))

                if missing.IsEmpty then
                    []
                else
                    [ sprintf
                          "%s lacks %s targets (settings.targets=[%s])"
                          cellLabel
                          (String.Join(" and ", missing))
                          (String.Join(",", targets)) ]
            | None -> []

        requiredPrimaryCells rows
        @ [ for scenario in InterEventScenarios do
                if (cell scenario 1 "m2c").IsNone then
                    yield sprintf "%s c=1 m2c macro (inter-event)" scenario
                else
                    yield! targetGap scenario 1 "m2c" (sprintf "%s c=1 m2c macro" scenario)
            for concurrency in SweepConcurrencies do
                if (cell "S1" concurrency "sweep").IsNone then
                    yield sprintf "S1 c=%d sweep macro (queue 512)" concurrency
                else
                    yield! targetGap "S1" concurrency "sweep" (sprintf "S1 c=%d sweep macro" concurrency)
            if (cell "S1" 32 "steady").IsNone then yield "S1 c=32 steady macro (60 s window)"
            if coldRows rows |> List.isEmpty then yield "M6 cold-start"
            if sizeRows rows |> List.isEmpty then yield "M7 size" ]

    /// Picks one row per (scenario, concurrency, kind, variant) cell: the row that measured the most requests,
    /// then a stamped row over an unstamped one, then file name. A repeat with different settings (an event tap,
    /// the sweep, the steady window) is its own cell; a duplicate of one cell never shadows it.
    let private dedupeCells (rows: Row list) : Row list =
        let measured (row: Row) : int =
            match targets row with
            | Some element ->
                element.EnumerateObject()
                |> Seq.sumBy (fun property ->
                    match tryChild (Some property.Value) "measured_requests" with
                    | Some value when value.ValueKind = JsonValueKind.Number -> int (value.GetDouble())
                    | _ -> 0)
            | None -> 0

        let stamped (row: Row) : bool =
            match tryProperty "stamp_events" row.Json with
            | Some value -> value.ValueKind = JsonValueKind.True
            | None -> false

        let keyed =
            rows
            |> List.groupBy (fun row -> row.Scenario, row.Concurrency, row.Kind, variantOf row)

        [ for (_, group) in keyed do
              yield
                  group
                  |> List.sortWith (fun left right ->
                      let byMeasured = compare (measured right) (measured left)

                      if byMeasured <> 0 then byMeasured
                      elif stamped left <> stamped right then (if stamped left then -1 else 1)
                      else String.CompareOrdinal(left.File, right.File))
                  |> List.head ]

    /// Selects one clean set; `required` names the cells the caller needs (all M1-M7 for the release candidate,
    /// the 14 primary cells for the operator re-run). Fails closed on mixed commits, a dirty row, a missing
    /// required cell, or more than one cold-start/size row.
    let selectSet
        (label: string)
        (commit: string option)
        (required: Row list -> string list)
        (documents: (string * string) list)
        : Result<RcSet, string> =
        let parsed =
            documents
            |> List.sortWith (fun (left, _) (right, _) -> String.CompareOrdinal(left, right))
            |> List.map (fun (fileName, json) -> parseRow fileName json)

        let legacy = parsed |> List.filter isLegacy

        let scoped =
            match commit with
            | None -> parsed |> List.filter (isLegacy >> not)
            | Some sha -> parsed |> List.filter (fun row -> not (isLegacy row) && BenchText.startsWithOrdinal sha row.Commit)

        if scoped.IsEmpty then
            let available =
                parsed
                |> List.filter (isLegacy >> not)
                |> List.map (fun row -> row.Commit)
                |> List.distinct
                |> List.sortWith (fun left right -> String.CompareOrdinal(left, right))

            Error(
                sprintf
                    "%s selected no clean %s rows under the given commit; commits present: %s"
                    label
                    (match commit with Some sha -> ("matching " + sha) | None -> "result")
                    (String.Join(", ", available))
            )
        else
            let dirty = scoped |> List.filter (fun row -> row.Dirty)

            let commits =
                scoped |> List.map (fun row -> row.Commit) |> List.distinct

            if commits.Length <> 1 then
                Error(
                    sprintf
                        "%s mixes commits (%s); one release-candidate commit selects the report"
                        label
                        (String.Join(", ", commits))
                )
            elif not dirty.IsEmpty then
                Error(
                    sprintf
                        "%s selects dirty rows (%s); a release-candidate set must be clean"
                        label
                        (String.Join(", ", dirty |> List.map (fun row -> row.File)))
                )
            elif (coldRows scoped |> List.length) > 1 || (sizeRows scoped |> List.length) > 1 then
                Error(sprintf "%s carries more than one cold-start or size row; one run of each belongs to a set" label)
            else
                let selected = dedupeCells scoped
                let missingCells = required selected

                if not missingCells.IsEmpty then
                    Error(
                        sprintf
                            "%s is missing required cells: %s"
                            label
                            (String.Join(", ", missingCells))
                    )
                else
                    let files = selected |> List.map (fun row -> row.File)
                    let kept = documents |> List.filter (fun (fileName, _) -> List.contains fileName files)
                    Ok
                        { Commit = List.head commits
                          Rows = selected |> List.sortWith (fun left right -> String.CompareOrdinal(left.File, right.File))
                          Documents = kept
                          Excluded = legacy.Length }

    let measuredM1 (rows: Row list) : string =
        let entries =
            macroRows rows
            |> List.filter (fun row -> variantOf row = "primary")
            |> List.collect (fun row ->
                comparisons row
                |> List.collect (fun (name, comparison) ->
                    if name = "ghcp" then
                        []
                    else
                        match tryProperty "ratio_p50" comparison with
                        | Some _ ->
                            [ sprintf "%s c=%s %s ratio p50 %s, target %s" row.Scenario row.Concurrency name (ratioCell comparison) (targetCell comparison) ]
                        | None -> []))
        if entries.IsEmpty then missing else String.Join("; ", entries)

    let measuredM2 (rows: Row list) : string =
        let entries =
            macroRows rows
            |> List.filter (fun row -> row.Mode = "stream" && (variantOf row = "primary" || variantOf row = "m2c"))
            |> List.collect (fun row ->
                let prefix = if variantOf row = "m2c" then "M2(c) " else ""

                comparisons row
                |> List.collect (fun (name, comparison) ->
                    match insufficientReason comparison with
                    | Some reason -> [ sprintf "%s%s c=%s %s n/a (%s)" prefix row.Scenario row.Concurrency name reason ]
                    | None ->
                        let parts = ResizeArray<string>()
                        match tryProperty "ttfb_p50" comparison with
                        | Some _ -> parts.Add("ttfb_p50 " + intervalCell "ttfb_p50" comparison)
                        | None -> ()
                        match tryProperty "event_p99" comparison with
                        | Some _ ->
                            match tryProperty "event_p99_status" comparison with
                            | Some status when text (Some status) = "n/a" ->
                                let reason =
                                    match tryProperty "event_p99_reason" comparison with
                                    | Some value when value.ValueKind = JsonValueKind.String -> value.GetString()
                                    | _ -> "not measurable"
                                parts.Add("event_p99 n/a (" + reason + ")")
                            | _ -> parts.Add("event_p99 " + intervalCell "event_p99" comparison)
                        | None -> ()
                        match tryProperty "p50" comparison with
                        | Some _ -> parts.Add("completion_p50 " + intervalCell "p50" comparison)
                        | None -> ()
                        if parts.Count = 0 then
                            []
                        else
                            [ sprintf "%s%s c=%s %s %s" prefix row.Scenario row.Concurrency name (String.Join(", ", parts)) ]))
        if entries.IsEmpty then missing else String.Join("; ", entries)

    let measuredM3 (rows: Row list) : string =
        let sweep = sweepRows rows

        if sweep.IsEmpty then
            missing
        else
            let number (element: JsonElement option) : int =
                match element with
                | Some value when value.ValueKind = JsonValueKind.Number -> int (value.GetDouble())
                | _ -> 0

            let perSecond (target: JsonElement) : string =
                match tryProperty "requests_per_second" target with
                | Some value when value.ValueKind = JsonValueKind.Number -> value.GetDouble().ToString("F1", invariant)
                | _ -> missing

            let perCpuSecond (target: JsonElement) : string =
                match tryChild (tryProperty "cpu" target) "requests_per_cpu_second" with
                | Some value when value.ValueKind = JsonValueKind.Number ->
                    value.GetDouble().ToString("F1", invariant) + " req/s/cpu-s"
                | _ -> "n/a (proxy CPU not measured)"

            let entries =
                [ for row in sweep do
                      for (name, target) in targetEntries row do
                          let requests = number (tryProperty "measured_requests" target)
                          let errors = number (tryProperty "errors" target)
                          let rate = if requests > 0 then 100.0 * float errors / float requests else nan
                          yield
                              sprintf
                                  "S1 c=%s %s %s (%d errors, %.2f %%), %s (n/a: single aggregate window)"
                                  row.Concurrency
                                  name
                                  (perSecond target + " req/s")
                                  errors
                                  rate
                                  (perCpuSecond target) ]

            let sustained =
                sweep
                |> List.choose (fun row ->
                    match tryChild (tryProperty "targets" row.Json) "ghcp" with
                    | Some ghcp ->
                        let requests = number (tryProperty "measured_requests" ghcp)
                        let errors = number (tryProperty "errors" ghcp)

                        match tryProperty "requests_per_second" ghcp with
                        | Some value when value.ValueKind = JsonValueKind.Number && requests > 0 ->
                            if (float errors / float requests) < 0.001 then
                                Some(row.Concurrency, value.GetDouble())
                            else
                                None
                        | _ -> None
                    | None -> None)

            let best = sustained |> List.sortBy snd |> List.tryLast

            let summary =
                match best with
                | Some(concurrency, value) ->
                    sprintf
                        "max sustained ghcp %s req/s at c=%s with every cell's error rate below 0.1 %% (reported cells: %d)"
                        (value.ToString("F1", invariant))
                        concurrency
                        sustained.Length
                | None -> "no sweep cell stayed below the 0.1 % error rate"

            summary + "; " + String.Join("; ", entries)

    let measuredM4 (rows: Row list) : string =
        let entries =
            macroRows rows
            |> List.filter (fun row -> variantOf row = "primary")
            |> List.choose (fun row ->
                let parts = ResizeArray<string>()
                let hasGc = targetEntries row |> List.exists (fun (_, target) -> tryProperty "gc" target |> Option.isSome)
                for (name, target) in targetEntries row do
                    match tryProperty "gc" target with
                    | Some gc when gc.ValueKind = JsonValueKind.Object ->
                        match tryProperty "status" gc with
                        | Some status when text (Some status) = "n/a" ->
                            let reason =
                                match tryProperty "reason" gc with
                                | Some value when value.ValueKind = JsonValueKind.String -> value.GetString()
                                | _ -> "not measurable"
                            parts.Add(sprintf "%s n/a (%s)" name reason)
                        | _ ->
                            let count = fixed0 (tryProperty "count" gc)
                            let requests = fixed0 (tryProperty "requests" gc)
                            let pause = fixed2 (tryProperty "pause_ms_per_100k_requests" gc)
                            let allocated = fixed1 (tryProperty "allocated_bytes_per_request" gc)
                            parts.Add(
                                sprintf
                                    "%s %s GC/%s req (pause %s ms/100k, alloc %s B/req; n/a interval: single counter snapshot)"
                                    name
                                    count
                                    requests
                                    pause
                                    allocated)
                    | _ when hasGc && name = "bun" ->
                        parts.Add("bun n/a (no stable GC source)")
                    | _ -> ()
                if parts.Count = 0 then None else Some(sprintf "%s c=%s %s" row.Scenario row.Concurrency (String.Join("; ", parts))))
        if entries.IsEmpty then missing else String.Join("; ", entries)

    let measuredM5 (rows: Row list) : string =
        let steady = steadyRows rows

        if steady.IsEmpty then
            missing
        else
            let bytes (target: JsonElement) (field: string) : float option =
                tryChild (tryProperty "rss" target) field
                |> Option.bind (fun value -> if value.ValueKind = JsonValueKind.Number then Some(value.GetDouble()) else None)

            let entries =
                [ for row in steady do
                      let targets = targetEntries row
                      let ghcpSteady = targets |> List.tryFind (fst >> (=) "ghcp") |> Option.bind (fun (_, target) -> bytes target "steady_bytes")

                      for (name, target) in targets do
                          let steadyBytes = bytes target "steady_bytes"
                          let idle = bytes target "idle_bytes"
                          let finalValue = bytes target "final_bytes"

                          let ratio =
                              match ghcpSteady, steadyBytes with
                              | Some ghcp, Some runtime when runtime > 0.0 -> sprintf "ghcp/runtime %sx" ((ghcp / runtime).ToString("F2", invariant))
                              | _ -> "ratio n/a (steady bytes missing)"

                          let steadyText =
                              match steadyBytes with
                              | Some value -> megabytes value + " MB steady"
                              | None -> "n/a (steady window not recorded)"

                          let idleText = idle |> Option.map (fun value -> megabytes value + " MB idle") |> Option.defaultValue "idle n/a"
                          let finalText = finalValue |> Option.map (fun value -> megabytes value + " MB final") |> Option.defaultValue "final n/a"

                          yield
                              sprintf
                                  "%s c=%s %s %s %s %s (%s; n/a interval: single RSS snapshot)"
                                  row.Scenario
                                  row.Concurrency
                                  name
                                  idleText
                                  steadyText
                                  finalText
                                  ratio ]

            String.Join("; ", entries)

    let measuredM6 (rows: Row list) : string =
        let entries =
            coldRows rows
            |> List.map (fun row ->
                let parts =
                    targetEntries row
                    |> List.choose (fun (name, target) ->
                        match tryProperty "p50_ms" target with
                        | Some _ -> Some(sprintf "%s p50 %s ms, p95 %s ms" name (sampleFlatCell 0.5 "samples_ms" target) (sampleFlatCell 0.95 "samples_ms" target))
                        | None ->
                            match tryProperty "status" target with
                            | Some status when text (Some status) = "n/a" -> Some(name + " n/a")
                            | _ -> None)
                sprintf "cold-start p50: %s" (String.Join("; ", parts)))
        if entries.IsEmpty then missing else String.Join("; ", entries)

    let measuredM7 (rows: Row list) : string =
        let entries =
            sizeRows rows
            |> List.map (fun row ->
                let ghcp = tryProperty "ghcp" row.Json
                let proxy = tryProperty "ghc_proxy" row.Json
                let ratios = tryProperty "ratios" row.Json
                let ghcpBytes = tryChild ghcp "single_file_bytes" |> Option.bind (fun value -> if value.ValueKind = JsonValueKind.Number then Some(value.GetDouble()) else None)
                let packageBytes = tryChild proxy "package_bytes" |> Option.bind (fun value -> if value.ValueKind = JsonValueKind.Number then Some(value.GetDouble()) else None)
                let ghcpText = ghcpBytes |> Option.map (fun value -> megabytes value + " MB") |> Option.defaultValue missing
                let packageText = packageBytes |> Option.map (fun value -> megabytes value + " MB") |> Option.defaultValue missing
                let withNode = tryChild proxy "with_node_bytes" |> Option.map (fun value -> megabytes (value.GetDouble()) + " MB") |> Option.defaultValue missing
                let withBun = tryChild proxy "with_bun_bytes" |> Option.map (fun value -> megabytes (value.GetDouble()) + " MB") |> Option.defaultValue missing
                let ratioText = tryChild ratios "package_over_ghcp" |> fixed2
                sprintf
                    "ghcp %s vs package %s (package/ghcp %sx), with node %s, with bun %s; n/a interval (deterministic file sizes)"
                    ghcpText
                    packageText
                    ratioText
                    withNode
                    withBun)
        if entries.IsEmpty then missing else String.Join("; ", entries)

    let commandFor (row: Row) : string =
        let json = row.Json
        let settings = tryProperty "settings" json

        let booleanSetting (name: string) : bool =
            let read (element: JsonElement option) : bool =
                match element with
                | Some value -> value.ValueKind = JsonValueKind.True
                | None -> false

            read (tryChild settings name) || read (tryProperty name json)

        let targetsText =
            match tryChild settings "targets" with
            | Some value when value.ValueKind = JsonValueKind.Array ->
                value.EnumerateArray()
                |> Seq.choose (fun item -> if item.ValueKind = JsonValueKind.String then Some(item.GetString()) else None)
                |> Seq.toList
                |> String.concat ","
            | _ ->
                targetEntries row
                |> List.map fst
                |> String.concat ","

        match row.Kind with
        | "macro" ->
            let flags = ResizeArray<string>()
            flags.Add(sprintf "bench macro --scenario %s --target %s --concurrency %s" row.Scenario targetsText row.Concurrency)
            flags.Add(sprintf "--duration %s --warmup-seconds %s" (seconds (tryProperty "duration_seconds" json)) (seconds (tryProperty "warmup_seconds" json)))
            flags.Add(sprintf "--repetitions %s" (text (tryProperty "repetitions" json)))
            match tryChild settings "upstream_queue_concurrency" with
            | Some _ -> flags.Add(sprintf "--queue-concurrency %s" (text (tryChild settings "upstream_queue_concurrency")))
            | None -> ()
            match tryChild (tryChild settings "affinity") "proxy_cores" with
            | Some cores when cores.ValueKind = JsonValueKind.Array -> flags.Add(sprintf "--proxy-cores %d" (cores.GetArrayLength()))
            | _ -> ()
            match tryProperty "inter_event_ms" json with
            | Some value when value.ValueKind = JsonValueKind.Number && value.GetDouble() > 0.0 -> flags.Add(sprintf "--inter-event %s" (seconds (Some value)))
            | _ -> ()
            if text (tryProperty "stamp_events" json) = "true" then flags.Add "--stamp-events"
            match tryProperty "steady" json |> Option.bind (tryProperty "seconds") with
            | Some value when value.ValueKind = JsonValueKind.Number && value.GetDouble() > 0.0 ->
                flags.Add(sprintf "--steady-seconds %s" (seconds (Some value)))
            | _ -> ()
            if booleanSetting "runtime_stats" then flags.Add "--runtime-stats"
            if booleanSetting "trace_gc" then flags.Add "--trace-gc"
            match tryProperty "label" json with
            | Some value when value.ValueKind = JsonValueKind.String ->
                let label = value.GetString()

                if not (String.IsNullOrWhiteSpace label) then
                    flags.Add("--label \"" + label.Replace("\"", "\\\"") + "\"")
            | _ -> ()
            flags.Add "--no-publish"
            String.Join(" ", flags)
        | "cold-start" ->
            let runs = text (tryProperty "runs" json)
            let timeout = text (tryChild settings "timeout_seconds")
            let phases = if booleanSetting "phases" then " --phases" else ""
            sprintf "bench cold-start --target %s --runs %s --timeout %s%s --no-publish" targetsText runs timeout phases
        | "size" -> sprintf "bench size --rid %s --no-publish" row.RuntimeIdentifier
        | _ -> "bench baseline-setup"

    let private runtimeVersions (row: Row) : (string * string) list =
        match tryProperty "runtimes" row.Json with
        | Some value when value.ValueKind = JsonValueKind.Object ->
            value.EnumerateObject()
            |> Seq.map (fun property -> property.Name, text (Some property.Value))
            |> Seq.sortBy fst
            |> Seq.toList
        | _ -> []

    let runtimeVersion (name: string) (row: Row) : string =
        runtimeVersions row |> List.tryFind (fun (runtime, _) -> String.Equals(runtime, name, StringComparison.Ordinal)) |> Option.map snd |> Option.defaultValue missing

    let fingerprintTable (rows: Row list) (commit: string) : string list list =
        let field (name: string) (value: string) : string list = [ name; value ]

        match rows |> List.tryHead with
        | None -> []
        | Some head ->
            let runtimes = runtimeVersions head

            [ field "commit" commit
              field "runtime_identifier" head.RuntimeIdentifier
              field "machine" head.Machine
              field "os" head.Os
              field "logical_cores" head.LogicalCores
              field "dotnet_version" head.DotnetVersion
              field "fingerprint" head.Fingerprint ]
            @ (runtimes |> List.map (fun (name, version) -> field (name + "_version") version))
