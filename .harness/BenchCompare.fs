namespace Ghcp.Harness

module BenchCompare =

    open System.Globalization
    open System.IO
    open System.Text.Json

    type CompareOutcome =
        { Regression: bool
          Lines: string list }

    type private CompareInput =
        { Direct: float[][]
          Proxied: float[][]
          Gc: (int * int) option
          BaselineOverheadP50: float option }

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

    let private repetitions (target: string) (root: JsonElement) : float[][] =
        match tryChild (tryProperty "targets" root) target |> Option.bind (tryProperty "repetitions") with
        | Some element when element.ValueKind = JsonValueKind.Array ->
            element.EnumerateArray()
            |> Seq.map (fun repetition -> repetition.EnumerateArray() |> Seq.map (fun sample -> sample.GetDouble()) |> Array.ofSeq)
            |> Seq.toArray
        | _ -> failwithf "compare input has no targets.%s.repetitions array" target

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

        { Direct = repetitions "direct" root
          Proxied = repetitions "ghcp" root
          Gc = readGc root
          BaselineOverheadP50 =
            tryProperty "baseline_overhead_us" root
            |> Option.bind (tryNumber "p50") }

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

        // One draw pass per file answers both quantiles: the same resamples feed p50 and p99.
        let beforeIntervals =
            BenchStatistics.overheadIntervals [| 0.5; 0.99 |] Resamples Seed before.Direct before.Proxied

        let afterIntervals =
            BenchStatistics.overheadIntervals [| 0.5; 0.99 |] Resamples Seed after.Direct after.Proxied

        let beforeP50 = beforeIntervals[0]
        let beforeP99 = beforeIntervals[1]
        let afterP50 = afterIntervals[0]
        let afterP99 = afterIntervals[1]

        let p50Regression = regressed beforeP50 afterP50
        let floor = BenchStatistics.resolutionFloor after.Direct

        let lines =
            [ quantileLine "p50" beforeP50 afterP50
              quantileLine "p99" beforeP99 afterP99
              ratioLine afterP50 floor after.BaselineOverheadP50
              gcLine before.Gc after.Gc
              (if p50Regression then "compare: regression" else "compare: no regression") ]

        { Regression = p50Regression
          Lines = lines }
