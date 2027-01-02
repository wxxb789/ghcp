namespace Ghcp.Harness

module BenchCompare =

    open System.Globalization
    open System.IO
    open System.Text.Json

    type CompareOutcome =
        { Regression: bool
          Lines: string list }

    type private CompareInput =
        | Raw of direct: float[][] * proxied: float[][] * gc: (int * int) option * baseline: float option
        | Summary of
            p50: BenchStatistics.Interval *
            p99: BenchStatistics.Interval *
            floor: float option *
            gc: (int * int) option *
            baseline: float option

    [<Literal>]
    let private Resamples = 10000

    [<Literal>]
    let private Seed = 20260102

    let private invariant = CultureInfo.InvariantCulture

    let private fixed2 (value: float) : string = value.ToString("F2", invariant)

    let private tryProperty (name: string) (element: JsonElement) : JsonElement option =
        match element.TryGetProperty name with
        | true, value when value.ValueKind <> JsonValueKind.Undefined && value.ValueKind <> JsonValueKind.Null -> Some value
        | _ -> None

    let private tryChild (parent: JsonElement option) (name: string) : JsonElement option =
        parent |> Option.bind (tryProperty name)

    let private tryInteger (name: string) (element: JsonElement) : int option =
        match tryProperty name element with
        | Some value when value.ValueKind = JsonValueKind.Number -> Some(value.GetInt32())
        | _ -> None

    let private tryNumber (name: string) (element: JsonElement) : float option =
        match tryProperty name element with
        | Some value when value.ValueKind = JsonValueKind.Number -> Some(value.GetDouble())
        | _ -> None

    let private numberValue (element: JsonElement) : float option =
        if element.ValueKind = JsonValueKind.Number then Some(element.GetDouble()) else None

    let private repetitions (target: string) (root: JsonElement) : float[][] =
        match tryChild (tryProperty "targets" root) target |> Option.bind (tryProperty "repetitions") with
        | Some element when element.ValueKind = JsonValueKind.Array ->
            element.EnumerateArray()
            |> Seq.map (fun repetition -> repetition.EnumerateArray() |> Seq.map (fun sample -> sample.GetDouble()) |> Array.ofSeq)
            |> Seq.toArray
        | _ -> failwithf "compare input has no targets.%s.repetitions array" target

    let private intervalOf (element: JsonElement) : BenchStatistics.Interval option =
        match
            tryNumber "estimate" element, tryNumber "lower" element, tryNumber "upper" element
        with
        | Some estimate, Some lower, Some upper ->
            Some
                { Estimate = estimate
                  Lower = lower
                  Upper = upper }
        | _ -> None

    let private readGc (root: JsonElement) : (int * int) option =
        tryProperty "gc" root
        |> Option.bind (fun gc ->
            match tryInteger "count" gc, tryInteger "requests" gc with
            | Some count, Some requests -> Some(count, requests)
            | _ -> None)

    let private readInput (path: string) : CompareInput =
        use document = JsonDocument.Parse(File.ReadAllText path)
        let root = document.RootElement

        if root.ValueKind <> JsonValueKind.Object then
            failwithf "compare input is not a JSON object: %s" path

        let gc = readGc root

        let baseline =
            tryProperty "baseline_overhead_us" root
            |> Option.bind (tryNumber "p50")

        let hasRaw =
            tryChild (tryProperty "targets" root) "direct"
            |> Option.bind (tryProperty "repetitions")
            |> Option.isSome

        if hasRaw then
            Raw(repetitions "direct" root, repetitions "ghcp" root, gc, baseline)
        else
            let comparison = tryProperty "comparisons" root |> Option.bind (tryProperty "ghcp")

            let emitted (name: string) =
                comparison |> Option.bind (tryProperty name) |> Option.bind intervalOf

            match emitted "p50", emitted "p99" with
            | Some p50, Some p99 ->
                let floor = tryProperty "floor_us" root |> Option.bind numberValue
                Summary(p50, p99, floor, gc, baseline)
            | _ ->
                failwithf "compare input is neither a raw (schema v2) nor a complete summary (schema v3) row: %s" path

    let private intervalsOf (input: CompareInput) : BenchStatistics.Interval * BenchStatistics.Interval =
        match input with
        | Raw(direct, proxied, _, _) ->
            // One draw pass per file answers both quantiles: the same resamples feed p50 and p99.
            let intervals = BenchStatistics.overheadIntervals [| 0.5; 0.99 |] Resamples Seed direct proxied
            intervals[0], intervals[1]
        | Summary(p50, p99, _, _, _) -> p50, p99

    let private floorOf (input: CompareInput) : float =
        match input with
        | Raw(direct, _, _, _) -> BenchStatistics.resolutionFloor direct
        | Summary(_, _, floor, _, _) ->
            match floor with
            | Some value -> value
            | None -> failwith "summary compare input has no floor_us"

    let private gcOf (input: CompareInput) : (int * int) option =
        match input with
        | Raw(_, _, gc, _) -> gc
        | Summary(_, _, _, gc, _) -> gc

    let private baselineOf (input: CompareInput) : float option =
        match input with
        | Raw(_, _, _, baseline) -> baseline
        | Summary(_, _, _, _, baseline) -> baseline

    let private thresholdFor (before: BenchStatistics.Interval) : float = max 5.0 (0.10 * before.Estimate)

    let private regressed (before: BenchStatistics.Interval) (after: BenchStatistics.Interval) : bool =
        (after.Estimate - before.Estimate) >= thresholdFor before && before.Upper < after.Lower

    let private verdict (regression: bool) : string = if regression then "regression" else "no regression"

    let private intervalText (interval: BenchStatistics.Interval) : string =
        sprintf "[%s, %s]" (fixed2 interval.Lower) (fixed2 interval.Upper)

    let private deltaText (value: float) : string =
        if value >= 0.0 then "+" + fixed2 value else fixed2 value

    let private quantileLine (label: string) (before: BenchStatistics.Interval) (after: BenchStatistics.Interval) : string =
        sprintf
            "%s: before %s us, after %s us, delta %s us, threshold %s us, before 95%% CI %s, after 95%% CI %s: %s"
            label
            (fixed2 before.Estimate)
            (fixed2 after.Estimate)
            (deltaText (after.Estimate - before.Estimate))
            (fixed2 (thresholdFor before))
            (intervalText before)
            (intervalText after)
            (verdict (regressed before after))

    let private ratioLine (after: BenchStatistics.Interval) (floor: float) (baseline: float option) : string =
        if after.Upper < floor then
            match baseline with
            | Some value -> sprintf "p50 ratio >= %sx (floor-limited)" (fixed2 (BenchStatistics.ratio value floor))
            | None -> sprintf "p50 ratio: floor-limited (floor %s us; no baseline overhead in the input)" (fixed2 floor)
        else
            match baseline with
            | Some value -> sprintf "p50 ratio: %sx" (fixed2 (BenchStatistics.ratio value after.Estimate))
            | None -> "p50 ratio: n/a (no baseline overhead in the input)"

    let private gcLine (before: (int * int) option) (after: (int * int) option) : string =
        match before, after with
        | Some(beforeCount, beforeRequests), Some(afterCount, afterRequests) ->
            if afterCount = 0 then
                if afterRequests <= 0 then
                    failwith "compare input has gc.count 0 with non-positive gc.requests"

                let floorPerHundredThousand = 100000.0 / float afterRequests

                let value =
                    BenchStatistics.perHundredThousand beforeCount beforeRequests / floorPerHundredThousand

                sprintf "0 GCs in %d requests; ratio >= %sx (floor-limited)" afterRequests (fixed2 value)
            else
                let beforeRate = BenchStatistics.perHundredThousand beforeCount beforeRequests
                let afterRate = BenchStatistics.perHundredThousand afterCount afterRequests

                sprintf
                    "gc: %s per 100k requests before, %s per 100k after; ratio %sx"
                    (fixed2 beforeRate)
                    (fixed2 afterRate)
                    (fixed2 (BenchStatistics.ratio beforeRate afterRate))
        | _ -> "gc: - (not recorded in both inputs)"

    /// Applies the performance.md regression rule to one measured window pair.
    let run (beforePath: string) (afterPath: string) : CompareOutcome =
        let before = readInput beforePath
        let after = readInput afterPath

        let beforeP50, beforeP99 = intervalsOf before
        let afterP50, afterP99 = intervalsOf after

        let p50Regression = regressed beforeP50 afterP50
        let floor = floorOf after

        let lines =
            [ quantileLine "p50" beforeP50 afterP50
              quantileLine "p99" beforeP99 afterP99
              ratioLine afterP50 floor (baselineOf after)
              gcLine (gcOf before) (gcOf after)
              (if p50Regression then "compare: regression" else "compare: no regression") ]

        { Regression = p50Regression
          Lines = lines }
