namespace Ghcp.Harness

/// Headline ratios of the release-candidate result set and the operator re-run comparison against them.
/// M1 is a non-stream cell's overhead p50 ratio; M2 is a stream cell's completion p50 ratio plus the TTFB p50
/// ratio, which the writer emits as `comparisons.<runtime>.ttfb_ratio_p50` (schema v3) and a v2 row carries only
/// as raw samples, bootstrapped here then.
module BenchHeadline =

    open System
    open System.Text.Json

    /// Fewer resamples than the benchmark writer's 10000 because the report recomputes intervals per cell on
    /// one machine; the seed is the writer's, so the recomputation is deterministic and reproducible.
    let Resamples = 400
    let Seed = 20260102

    type HeadlineCell =
        { Scenario: string
          Concurrency: string
          Mode: string
          Metric: string
          Runtime: string
          Estimate: float
          Lower: float
          Upper: float
          FloorLimited: bool
          /// The writer's lower-bound ratio for a floor-limited cell (estimate / resolution floor).
          FloorRatio: float option
          /// The cell's measured resolution floor in microseconds, when the row carries one.
          FloorUs: float option
          Note: string }

    type RerunVerdict =
        { Scenario: string
          Concurrency: string
          Metric: string
          Runtime: string
          Estimate: float
          Lower: float
          Upper: float
          Rerun: float option
          FloorLimited: bool
          Inside: bool }

    let private finite (value: float) = not (Double.IsNaN value) && not (Double.IsInfinity value)

    let private repetitions (element: JsonElement option) : float[][] option =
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

    let private targetRepetitions (rows: JsonElement) (target: string) (field: string) : float[][] option =
        repetitions (BenchJson.tryChild (BenchJson.tryChild (BenchJson.tryProperty "targets" rows) target) field)

    let private interval (element: JsonElement option) : (float * float * float) option =
        match element with
        | Some value when value.ValueKind = JsonValueKind.Object ->
            match
                BenchJson.doubleValue (BenchJson.tryProperty "estimate" value),
                BenchJson.doubleValue (BenchJson.tryProperty "lower" value),
                BenchJson.doubleValue (BenchJson.tryProperty "upper" value)
            with
            | Some estimate, Some lower, Some upper when finite estimate && finite lower && finite upper ->
                Some(estimate, lower, upper)
            | _ -> None
        | _ -> None

    let private floorOf (rows: JsonElement) : float option =
        match BenchJson.doubleValue (BenchJson.tryProperty "floor_us" rows) with
        | Some value when finite value && value > 0.0 -> Some value
        | _ -> None

    let private comparisonOf (rows: JsonElement) (target: string) : JsonElement option =
        BenchJson.tryChild (BenchJson.tryProperty "comparisons" rows) target

    let private upperOf (comparison: JsonElement option) (name: string) : float option =
        comparison
        |> Option.bind (BenchJson.tryProperty name)
        |> Option.bind (fun value -> BenchJson.doubleValue (BenchJson.tryProperty "upper" value))
        |> Option.filter finite

    let private estimateOf (comparison: JsonElement option) (name: string) : float option =
        comparison
        |> Option.bind (BenchJson.tryProperty name)
        |> Option.bind (fun value -> BenchJson.doubleValue (BenchJson.tryProperty "estimate" value))
        |> Option.filter finite

    let private ttfbRatioFromSamples (rows: JsonElement) (target: string) : Result<(float * float * float), string> =
        let direct = targetRepetitions rows "direct" "ttfb_repetitions"
        let ghcp = targetRepetitions rows "ghcp" "ttfb_repetitions"
        let other = targetRepetitions rows target "ttfb_repetitions"

        match direct, ghcp, other with
        | Some directSamples, Some ghcpSamples, Some otherSamples when directSamples.Length = ghcpSamples.Length
                                                                        && directSamples.Length = otherSamples.Length ->
            let interval = (BenchStatistics.ratioIntervals [| 0.5 |] Resamples Seed directSamples ghcpSamples otherSamples).[0]

            if finite interval.Estimate && finite interval.Lower && finite interval.Upper then
                Ok(interval.Estimate, interval.Lower, interval.Upper)
            else
                Error "TTFB ratio interval is not finite"
        | Some _, Some _, Some _ -> Error "TTFB repetitions differ in count between targets"
        | _ -> Error "no TTFB ratio interval in this row"

    /// The writer emits the TTFB p50 ratio interval (schema v3); a v2 row without it is bootstrapped from its
    /// committed raw TTFB samples.
    let private ttfbRatio (rows: JsonElement) (target: string) : Result<(float * float * float), string> =
        let emittedElement =
            match BenchJson.tryChild (BenchJson.tryProperty "comparisons" rows) target with
            | Some comparison -> BenchJson.tryProperty "ttfb_ratio_p50" comparison
            | None -> None

        match interval emittedElement with
        | Some value -> Ok value
        | None ->
            match emittedElement with
            | Some _ -> Error "TTFB ratio interval not finite (overhead crosses zero)"
            | None -> ttfbRatioFromSamples rows target

    /// Headline cells of one result set, sorted for deterministic rendering.
    let cells (documents: (string * string) list) : HeadlineCell list =
        let found = ResizeArray<HeadlineCell>()

        for (_, json) in documents do
            use document = JsonDocument.Parse json
            let rows = document.RootElement
            let kind =
                match BenchJson.stringValue (BenchJson.tryProperty "kind" rows) with
                | Some value -> value
                | None -> ""

            if kind = "macro" then
                let scenario = defaultArg (BenchJson.stringValue (BenchJson.tryProperty "scenario" rows)) ""
                let concurrency = defaultArg (BenchJson.intValue (BenchJson.tryProperty "concurrency" rows) |> Option.map string) ""
                let mode = defaultArg (BenchJson.stringValue (BenchJson.tryProperty "mode" rows)) ""
                let floor = floorOf rows
                let ghcp = comparisonOf rows "ghcp"

                for target in [ "node"; "bun" ] do
                    let comparison = comparisonOf rows target

                    let ratio =
                        match comparison with
                        | Some value -> interval (BenchJson.tryProperty "ratio_p50" value)
                        | None -> None

                    match ratio with
                    | Some(estimate, lower, upper) ->
                        let floorLimited =
                            match comparison with
                            | Some value -> BenchJson.boolValue (BenchJson.tryProperty "floor_limited_p50" value) = Some true
                            | None -> false

                        let floorRatio =
                            if floorLimited then
                                comparison
                                |> Option.bind (BenchJson.tryProperty "floor_limited_ratio_p50")
                                |> BenchJson.doubleValue
                                |> Option.filter finite
                            else
                                None

                        found.Add
                            { Scenario = scenario
                              Concurrency = concurrency
                              Mode = mode
                              Metric = "completion p50"
                              Runtime = target
                              Estimate = estimate
                              Lower = lower
                              Upper = upper
                              FloorLimited = floorLimited
                              FloorRatio = floorRatio
                              FloorUs = floor
                              Note = "" }
                    | None ->
                        let note =
                            match comparison with
                            | Some value when (BenchJson.tryProperty "ratio_p50" value).IsSome ->
                                "ratio interval not finite (overhead crosses zero)"
                            | _ -> "ratio_p50 interval missing"

                        found.Add
                            { Scenario = scenario
                              Concurrency = concurrency
                              Mode = mode
                              Metric = "completion p50"
                              Runtime = target
                              Estimate = nan
                              Lower = nan
                              Upper = nan
                              FloorLimited = false
                              FloorRatio = None
                              FloorUs = floor
                              Note = note }

                    if mode = "stream" then
                        // The writer flags floor limiting on the completion ratio; the TTFB ratio is marked the
                        // same way when the direct path's resolution floor exceeds ghcp's TTFB p50 upper bound.
                        let ttfbLimited =
                            match floor, upperOf ghcp "ttfb_p50" with
                            | Some value, Some upper -> value > upper
                            | _ -> false

                        let ttfbFloorRatio =
                            match ttfbLimited, floor, estimateOf (comparisonOf rows target) "ttfb_p50" with
                            | true, Some resolution, Some estimate -> Some(estimate / resolution)
                            | _ -> None

                        match ttfbRatio rows target with
                        | Ok(estimate, lower, upper) ->
                            found.Add
                                { Scenario = scenario
                                  Concurrency = concurrency
                                  Mode = mode
                                  Metric = "TTFB p50"
                                  Runtime = target
                                  Estimate = estimate
                                  Lower = lower
                                  Upper = upper
                                  FloorLimited = ttfbLimited
                                  FloorRatio = ttfbFloorRatio
                                  FloorUs = floor
                                  Note = "" }
                        | Error reason ->
                            found.Add
                                { Scenario = scenario
                                  Concurrency = concurrency
                                  Mode = mode
                                  Metric = "TTFB p50"
                                  Runtime = target
                                  Estimate = nan
                                  Lower = nan
                                  Upper = nan
                                  FloorLimited = false
                                  FloorRatio = None
                                  FloorUs = floor
                                  Note = reason }

        found
        |> List.ofSeq
        |> List.sortWith (fun left right ->
            let order =
                [ left.Scenario, right.Scenario
                  left.Concurrency, right.Concurrency
                  left.Metric, right.Metric
                  left.Runtime, right.Runtime ]
                |> List.tryFind (fun (a, b) -> not (String.Equals(a, b, StringComparison.Ordinal)))

            match order with
            | Some(a, b) -> String.CompareOrdinal(a, b)
            | None -> 0)

    /// Compares a re-run set with the main set on each headline cell: inside when the re-run estimate falls in
    /// the main interval, otherwise both numbers are reported and a follow-up goal investigates.
    let compare (main: HeadlineCell list) (rerun: HeadlineCell list) : RerunVerdict list =
        [ for cell in main do
              let match_ =
                  rerun
                  |> List.tryFind (fun candidate ->
                      String.Equals(candidate.Scenario, cell.Scenario, StringComparison.Ordinal)
                      && String.Equals(candidate.Concurrency, cell.Concurrency, StringComparison.Ordinal)
                      && String.Equals(candidate.Metric, cell.Metric, StringComparison.Ordinal)
                      && String.Equals(candidate.Runtime, cell.Runtime, StringComparison.Ordinal))

              let inside =
                  match match_ with
                  | Some candidate when not cell.FloorLimited
                                        && finite candidate.Estimate
                                        && finite cell.Lower
                                        && finite cell.Upper ->
                      candidate.Estimate >= cell.Lower && candidate.Estimate <= cell.Upper
                  | _ -> false

              { Scenario = cell.Scenario
                Concurrency = cell.Concurrency
                Metric = cell.Metric
                Runtime = cell.Runtime
                Estimate = cell.Estimate
                Lower = cell.Lower
                Upper = cell.Upper
                Rerun = match_ |> Option.map (fun candidate -> candidate.Estimate)
                FloorLimited = cell.FloorLimited
                Inside = inside } ]
