namespace Ghcp.Harness

module BenchStatistics =

    open System
    open System.Buffers
    open System.Threading.Tasks

    /// Linear-interpolated quantile over an already sorted array. `q` is in [0, 1].
    let quantileSorted (q: float) (sorted: float[]) : float =
        if sorted.Length = 0 then
            invalidArg (nameof sorted) "quantile needs at least one value"

        if q < 0.0 || q > 1.0 then
            invalidArg (nameof q) "the quantile must be within [0, 1]"

        if sorted.Length = 1 then
            sorted[0]
        else
            let position = q * float (sorted.Length - 1)
            let lower = int (Math.Floor position)
            let upper = int (Math.Ceiling position)

            if lower = upper then
                sorted[lower]
            else
                sorted[lower] + (position - float lower) * (sorted[upper] - sorted[lower])

    /// Linear-interpolated quantile over a sorted copy of the samples. `q` is in [0, 1].
    let quantile (q: float) (values: float[]) : float = quantileSorted q (Array.sort (Array.copy values))

    type Interval =
        { Estimate: float
          Lower: float
          Upper: float }

    /// One target's pooled samples in sorted order plus the map from each repetition's local index into that
    /// order, so a resample draws per repetition (stratified) and still reads order statistics without a sort.
    type private DrawPool =
        { Sorted: float[]
          LocalLengths: int[]
          LocalToGlobal: int[][] }

    let private buildPool (repetitions: float[][]) : DrawPool =
        let lengths = repetitions |> Array.map Array.length
        let total = Array.sum lengths
        let values = Array.zeroCreate<float> total
        let repetitionOf = Array.zeroCreate<int> total
        let localOf = Array.zeroCreate<int> total
        let mutable offset = 0

        for repetition in 0 .. repetitions.Length - 1 do
            for local in 0 .. lengths[repetition] - 1 do
                values[offset] <- repetitions[repetition][local]
                repetitionOf[offset] <- repetition
                localOf[offset] <- local
                offset <- offset + 1

        let order = Array.zeroCreate<int> total

        for index in 0 .. total - 1 do
            order[index] <- index

        Array.Sort(values, order)

        let localToGlobal = lengths |> Array.map (fun length -> Array.zeroCreate<int> length)

        for sortedIndex in 0 .. total - 1 do
            let flat = order[sortedIndex]
            localToGlobal[repetitionOf[flat]][localOf[flat]] <- sortedIndex

        { Sorted = values
          LocalLengths = lengths
          LocalToGlobal = localToGlobal }

    /// The two ranks and the interpolation fraction a quantile reads from a sorted pool.
    let private ranksOf (q: float) (length: int) : int * int * float =
        if length = 1 then
            0, 0, 0.0
        else
            let position = q * float (length - 1)
            let lower = int (Math.Floor position)
            let upper = int (Math.Ceiling position)
            lower, upper, position - float lower

    /// `values[i]` is the sample at `ranks[i]` (ascending ranks) of one drawn resample.
    let private orderStatistics (sorted: float[]) (counts: int[]) (ranks: int[]) (values: float[]) : unit =
        let mutable cumulative = 0
        let mutable next = 0
        let mutable index = 0

        while next < ranks.Length && index < sorted.Length do
            if counts[index] > 0 then
                cumulative <- cumulative + counts[index]

                while next < ranks.Length && ranks[next] < cumulative do
                    values[next] <- sorted[index]
                    next <- next + 1

            index <- index + 1

    let private interpolate (values: float[]) (rankL: int) (rankU: int) (fraction: float) : float =
        let lower = values[rankL]
        let upper = values[rankU]

        if rankL = rankU then lower else lower + fraction * (upper - lower)

    /// Ranks one resample needs, deduplicated and ascending, plus where each quantile reads them.
    let private planRanks (quantiles: float[]) (length: int) : int[] * (int * int * float)[] =
        let triples = quantiles |> Array.map (fun q -> ranksOf q length)
        let distinct = triples |> Array.collect (fun (l, u, _) -> [| l; u |]) |> Array.distinct |> Array.sort
        let position = distinct |> Array.mapi (fun index rank -> rank, index) |> Map.ofArray

        let slots =
            triples
            |> Array.map (fun (l, u, fraction) -> position[l], position[u], fraction)

        distinct, slots

    let private nextRandom (state: uint32) : uint32 =
        let mutable x = state
        x <- x ^^^ (x <<< 13)
        x <- x ^^^ (x >>> 17)
        x <- x ^^^ (x <<< 5)
        x

    let private drawCounts (pool: DrawPool) (counts: int[]) (state: uint32) : uint32 =
        let mutable random = state

        for repetition in 0 .. pool.LocalLengths.Length - 1 do
            let length = pool.LocalLengths[repetition]
            let map = pool.LocalToGlobal[repetition]
            let mutable draw = 0

            while draw < length do
                random <- nextRandom random
                let local = int (random % uint32 length)
                let sortedIndex = map[local]
                counts[sortedIndex] <- counts[sortedIndex] + 1
                draw <- draw + 1

        random

    let private validate
        (quantiles: float[])
        (resamples: int)
        (direct: float[][])
        (proxied: float[][])
        : unit =
        if resamples <= 0 then
            invalidArg (nameof resamples) "resamples must be positive"

        if quantiles.Length = 0 then
            invalidArg (nameof quantiles) "at least one quantile is required"

        for quantile in quantiles do
            if quantile < 0.0 || quantile > 1.0 then
                invalidArg (nameof quantiles) "every quantile must be within [0, 1]"

        if direct.Length = 0 || proxied.Length = 0 then
            invalidArg (nameof direct) "at least one repetition per target is required"

        if direct.Length <> proxied.Length then
            invalidArg (nameof proxied) "both targets need the same number of repetitions"

        for index in 0 .. direct.Length - 1 do
            if direct[index].Length = 0 || proxied[index].Length = 0 then
                invalidArg (nameof proxied) (sprintf "repetition %d has no samples" index)

    /// 95% bootstrap CIs of `Q(proxied) - Q(direct)` for every requested quantile, stratified by repetition:
    /// each resample draws with replacement from every repetition of each target separately, then pools the
    /// draws per target. The sample pools are sorted once and the resample reads order statistics through draw
    /// counts, so a resample never sorts.
    let overheadIntervals
        (quantiles: float[])
        (resamples: int)
        (seed: int)
        (direct: float[][])
        (proxied: float[][])
        : Interval[] =
        validate quantiles resamples direct proxied

        let directPool = buildPool direct
        let proxiedPool = buildPool proxied

        let directRanks, directSlots = planRanks quantiles directPool.Sorted.Length
        let proxiedRanks, proxiedSlots = planRanks quantiles proxiedPool.Sorted.Length

        let estimates = quantiles |> Array.map (fun _ -> Array.zeroCreate<float> resamples)
        let chunkCount = Math.Min(resamples, Math.Max(1, Environment.ProcessorCount))

        let seedFor (resample: int) (target: uint32) : uint32 =
            let mixed = uint32 (resample + 1) * 2654435761u + uint32 (int seed) * 40503u + target
            if mixed = 0u then 0x9E3779B9u else mixed

        let worker (chunk: int) : unit =
            // Rented because a resample loop over a real window would otherwise churn tens of megabytes of
            // long-lived arrays, and the counts are cleared before every use anyway.
            let directCounts = ArrayPool<int>.Shared.Rent directPool.Sorted.Length
            let proxiedCounts = ArrayPool<int>.Shared.Rent proxiedPool.Sorted.Length
            let directValues = Array.zeroCreate<float> directRanks.Length
            let proxiedValues = Array.zeroCreate<float> proxiedRanks.Length

            try
                let mutable resample = chunk

                while resample < resamples do
                    Array.Clear(directCounts, 0, directPool.Sorted.Length)
                    Array.Clear(proxiedCounts, 0, proxiedPool.Sorted.Length)

                    drawCounts directPool directCounts (seedFor resample 1u) |> ignore
                    drawCounts proxiedPool proxiedCounts (seedFor resample 2u) |> ignore

                    orderStatistics directPool.Sorted directCounts directRanks directValues
                    orderStatistics proxiedPool.Sorted proxiedCounts proxiedRanks proxiedValues

                    for index in 0 .. quantiles.Length - 1 do
                        let directRankL, directRankU, directFraction = directSlots[index]
                        let proxiedRankL, proxiedRankU, proxiedFraction = proxiedSlots[index]

                        let directValue =
                            interpolate directValues directRankL directRankU directFraction

                        let proxiedValue =
                            interpolate proxiedValues proxiedRankL proxiedRankU proxiedFraction

                        estimates[index][resample] <- proxiedValue - directValue

                    resample <- resample + chunkCount
            finally
                ArrayPool<int>.Shared.Return directCounts
                ArrayPool<int>.Shared.Return proxiedCounts

        if chunkCount = 1 then
            worker 0
        else
            Parallel.For(0, chunkCount, fun chunk -> worker chunk) |> ignore

        quantiles
        |> Array.mapi (fun index quantile ->
            let ordered = Array.sort (Array.copy estimates[index])

            let estimate =
                quantileSorted quantile proxiedPool.Sorted - quantileSorted quantile directPool.Sorted

            { Estimate = estimate
              Lower = quantileSorted 0.025 ordered
              Upper = quantileSorted 0.975 ordered })

    /// 95% bootstrap CI of `Q(proxied) - Q(direct)` for one quantile.
    let overheadInterval
        (quantileValue: float)
        (resamples: int)
        (seed: int)
        (direct: float[][])
        (proxied: float[][])
        : Interval =
        (overheadIntervals [| quantileValue |] resamples seed direct proxied)[0]

    /// 95% bootstrap CIs of one target's own quantiles, stratified by repetition with the same draw scheme as
    /// `overheadIntervals`: each resample draws with replacement from every repetition and pools the draws. The
    /// report uses it for a per-cell interval where the JSON carries the raw repetition samples and nothing
    /// else; a metric with no samples keeps `nan` and is rendered n/a instead of inventing a CI.
    let sampleIntervals
        (quantiles: float[])
        (resamples: int)
        (seed: int)
        (samples: float[][])
        : Interval[] =
        if resamples <= 0 then invalidArg (nameof resamples) "resamples must be positive"

        if quantiles.Length = 0 then
            invalidArg (nameof quantiles) "at least one quantile is required"

        for quantile in quantiles do
            if quantile < 0.0 || quantile > 1.0 then
                invalidArg (nameof quantiles) "every quantile must be within [0, 1]"

        if samples.Length = 0 then
            invalidArg (nameof samples) "at least one repetition is required"

        for index in 0 .. samples.Length - 1 do
            if samples[index].Length = 0 then
                invalidArg (nameof samples) (sprintf "repetition %d has no samples" index)

        let pool = buildPool samples
        let ranks, slots = planRanks quantiles pool.Sorted.Length
        let estimates = quantiles |> Array.map (fun _ -> Array.zeroCreate<float> resamples)
        let chunkCount = Math.Min(resamples, Math.Max(1, Environment.ProcessorCount))

        let seedFor (resample: int) : uint32 =
            let mixed = uint32 (resample + 1) * 2654435761u + uint32 (int seed) * 40503u
            if mixed = 0u then 0x9E3779B9u else mixed

        let worker (chunk: int) : unit =
            let counts = ArrayPool<int>.Shared.Rent pool.Sorted.Length
            let values = Array.zeroCreate<float> ranks.Length

            try
                let mutable resample = chunk

                while resample < resamples do
                    Array.Clear(counts, 0, pool.Sorted.Length)
                    drawCounts pool counts (seedFor resample) |> ignore
                    orderStatistics pool.Sorted counts ranks values

                    for index in 0 .. quantiles.Length - 1 do
                        let rankL, rankU, fraction = slots[index]
                        estimates[index][resample] <- interpolate values rankL rankU fraction

                    resample <- resample + chunkCount
            finally
                ArrayPool<int>.Shared.Return counts

        if chunkCount = 1 then
            worker 0
        else
            Parallel.For(0, chunkCount, fun chunk -> worker chunk) |> ignore

        quantiles
        |> Array.mapi (fun index quantile ->
            let ordered = Array.sort (Array.copy estimates[index])

            { Estimate = quantileSorted quantile pool.Sorted
              Lower = quantileSorted 0.025 ordered
              Upper = quantileSorted 0.975 ordered })

    /// `max - min` of one target's quantile across its repetitions.
    let directSpread (quantileValue: float) (direct: float[][]) : float =
        if direct.Length = 0 then
            invalidArg (nameof direct) "at least one repetition is required"

        let quantiles = direct |> Array.map (quantile quantileValue)
        Array.max quantiles - Array.min quantiles

    let resolutionFloor (direct: float[][]) : float = 3.0 * directSpread 0.5 direct

    let ratio (baseline: float) (value: float) : float = baseline / value

    [<Literal>]
    let MinimumRequests = 20

    let private finite (value: float) : bool =
        not (Double.IsNaN value) && not (Double.IsInfinity value)

    /// True when the ghcp overhead CI upper bound is below the resolution floor.
    let floorLimited (ghcpOverheadUpper: float) (floor: float) : bool =
        floor > 0.0 && finite ghcpOverheadUpper && ghcpOverheadUpper < floor

    /// Lower-bound ratio when ghcp overhead is floor-limited: other overhead / floor.
    let floorLimitedRatio (otherOverhead: float) (floor: float) : float =
        if floor > 0.0 && finite otherOverhead then otherOverhead / floor else nan

    /// The 100x target is met only when the ratio CI lower bound reaches it.
    let meetsTarget (lowerBound: float) : bool = finite lowerBound && lowerBound >= 100.0

    let perHundredThousand (count: int) (requests: int) : float =
        if requests <= 0 then
            invalidArg (nameof requests) "requests must be positive"

        float count * 100000.0 / float requests

    /// 95% bootstrap CI of `(Q(other) - Q(direct)) / (Q(baseline) - Q(direct))`, stratified by
    /// repetition. Used for the M1-M2 ratio target (baseline = ghcp, other = ghc-proxy runtime).
    let ratioIntervals
        (quantiles: float[])
        (resamples: int)
        (seed: int)
        (direct: float[][])
        (baseline: float[][])
        (other: float[][])
        : Interval[] =
        if resamples <= 0 then
            invalidArg (nameof resamples) "resamples must be positive"

        if quantiles.Length = 0 then
            invalidArg (nameof quantiles) "at least one quantile is required"

        if direct.Length = 0 || baseline.Length <> direct.Length || other.Length <> direct.Length then
            invalidArg (nameof other) "all targets need the same number of repetitions"

        for index in 0 .. direct.Length - 1 do
            if direct[index].Length = 0 || baseline[index].Length = 0 || other[index].Length = 0 then
                invalidArg (nameof other) (sprintf "repetition %d has no samples" index)

        let directPool = buildPool direct
        let baselinePool = buildPool baseline
        let otherPool = buildPool other

        let directRanks, directSlots = planRanks quantiles directPool.Sorted.Length
        let baselineRanks, baselineSlots = planRanks quantiles baselinePool.Sorted.Length
        let otherRanks, otherSlots = planRanks quantiles otherPool.Sorted.Length

        let estimates = quantiles |> Array.map (fun _ -> Array.zeroCreate<float> resamples)
        let chunkCount = Math.Min(resamples, Math.Max(1, Environment.ProcessorCount))

        let seedFor (resample: int) (target: uint32) : uint32 =
            let mixed = uint32 (resample + 1) * 2654435761u + uint32 (int seed) * 40503u + target
            if mixed = 0u then 0x9E3779B9u else mixed

        let worker (chunk: int) : unit =
            let directCounts = ArrayPool<int>.Shared.Rent directPool.Sorted.Length
            let baselineCounts = ArrayPool<int>.Shared.Rent baselinePool.Sorted.Length
            let otherCounts = ArrayPool<int>.Shared.Rent otherPool.Sorted.Length
            let directValues = Array.zeroCreate<float> directRanks.Length
            let baselineValues = Array.zeroCreate<float> baselineRanks.Length
            let otherValues = Array.zeroCreate<float> otherRanks.Length

            try
                let mutable resample = chunk

                while resample < resamples do
                    Array.Clear(directCounts, 0, directPool.Sorted.Length)
                    Array.Clear(baselineCounts, 0, baselinePool.Sorted.Length)
                    Array.Clear(otherCounts, 0, otherPool.Sorted.Length)

                    drawCounts directPool directCounts (seedFor resample 1u) |> ignore
                    drawCounts baselinePool baselineCounts (seedFor resample 2u) |> ignore
                    drawCounts otherPool otherCounts (seedFor resample 3u) |> ignore

                    orderStatistics directPool.Sorted directCounts directRanks directValues
                    orderStatistics baselinePool.Sorted baselineCounts baselineRanks baselineValues
                    orderStatistics otherPool.Sorted otherCounts otherRanks otherValues

                    for index in 0 .. quantiles.Length - 1 do
                        let directRankL, directRankU, directFraction = directSlots[index]
                        let baselineRankL, baselineRankU, baselineFraction = baselineSlots[index]
                        let otherRankL, otherRankU, otherFraction = otherSlots[index]

                        let directValue = interpolate directValues directRankL directRankU directFraction
                        let baselineValue = interpolate baselineValues baselineRankL baselineRankU baselineFraction
                        let otherValue = interpolate otherValues otherRankL otherRankU otherFraction
                        let denominator = baselineValue - directValue

                        estimates[index][resample] <-
                            if denominator <= 0.0 then nan else (otherValue - directValue) / denominator

                    resample <- resample + chunkCount
            finally
                ArrayPool<int>.Shared.Return directCounts
                ArrayPool<int>.Shared.Return baselineCounts
                ArrayPool<int>.Shared.Return otherCounts

        if chunkCount = 1 then
            worker 0
        else
            Parallel.For(0, chunkCount, fun chunk -> worker chunk) |> ignore

        quantiles
        |> Array.mapi (fun index quantile ->
            let finite =
                estimates[index]
                |> Array.filter (fun value -> not (Double.IsNaN value) && not (Double.IsInfinity value))
                |> Array.sort

            let estimateDirect = quantileSorted quantile directPool.Sorted
            let estimateBaseline = quantileSorted quantile baselinePool.Sorted - estimateDirect
            let estimateOther = quantileSorted quantile otherPool.Sorted - estimateDirect

            let point =
                if estimateBaseline <= 0.0 then nan else estimateOther / estimateBaseline

            if finite.Length = 0 then
                { Estimate = point
                  Lower = nan
                  Upper = nan }
            else
                { Estimate = point
                  Lower = quantileSorted 0.025 finite
                  Upper = quantileSorted 0.975 finite })
