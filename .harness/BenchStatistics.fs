namespace Ghcp.Harness

module BenchStatistics =

    open System

    /// Linear-interpolated quantile over a sorted copy of the samples. `q` is in [0, 1].
    let quantile (q: float) (values: float[]) : float =
        if values.Length = 0 then
            invalidArg (nameof values) "quantile needs at least one value"

        if q < 0.0 || q > 1.0 then
            invalidArg (nameof q) "the quantile must be within [0, 1]"

        let sorted = Array.sort (Array.copy values)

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

    type Interval =
        { Estimate: float
          Lower: float
          Upper: float }

    /// 95% bootstrap CI of `Q(proxied) - Q(direct)`, stratified by repetition: each resample draws with
    /// replacement from every repetition of each target separately, then pools the draws per target.
    let overheadInterval
        (quantileValue: float)
        (resamples: int)
        (seed: int)
        (direct: float[][])
        (proxied: float[][])
        : Interval =
        if resamples <= 0 then
            invalidArg (nameof resamples) "resamples must be positive"

        if direct.Length = 0 || proxied.Length = 0 then
            invalidArg (nameof direct) "at least one repetition per target is required"

        if direct.Length <> proxied.Length then
            invalidArg (nameof proxied) "both targets need the same number of repetitions"

        for index in 0 .. direct.Length - 1 do
            if direct[index].Length = 0 || proxied[index].Length = 0 then
                invalidArg (nameof proxied) (sprintf "repetition %d has no samples" index)

        let pooledDirect = Array.concat direct
        let pooledProxied = Array.concat proxied
        let estimate = quantile quantileValue pooledProxied - quantile quantileValue pooledDirect
        let random = Random(seed)
        let estimates = Array.zeroCreate<float> resamples
        let directBuffer = Array.zeroCreate<float> pooledDirect.Length
        let proxiedBuffer = Array.zeroCreate<float> pooledProxied.Length

        for resample in 0 .. resamples - 1 do
            let mutable directOffset = 0

            for repetition in 0 .. direct.Length - 1 do
                let directSamples = direct[repetition]

                for _ in 1 .. directSamples.Length do
                    directBuffer[directOffset] <- directSamples[random.Next directSamples.Length]
                    directOffset <- directOffset + 1

            let mutable proxiedOffset = 0

            for repetition in 0 .. proxied.Length - 1 do
                let proxiedSamples = proxied[repetition]

                for _ in 1 .. proxiedSamples.Length do
                    proxiedBuffer[proxiedOffset] <- proxiedSamples[random.Next proxiedSamples.Length]
                    proxiedOffset <- proxiedOffset + 1

            estimates[resample] <-
                quantile quantileValue proxiedBuffer - quantile quantileValue directBuffer

        let ordered = Array.sort estimates

        { Estimate = estimate
          Lower = quantile 0.025 ordered
          Upper = quantile 0.975 ordered }

    /// `max - min` of one target's quantile across its repetitions.
    let directSpread (quantileValue: float) (direct: float[][]) : float =
        if direct.Length = 0 then
            invalidArg (nameof direct) "at least one repetition is required"

        let quantiles = direct |> Array.map (quantile quantileValue)
        Array.max quantiles - Array.min quantiles

    let resolutionFloor (direct: float[][]) : float = 3.0 * directSpread 0.5 direct

    let ratio (baseline: float) (value: float) : float = baseline / value

    let perHundredThousand (count: int) (requests: int) : float =
        if requests <= 0 then
            invalidArg (nameof requests) "requests must be positive"

        float count * 100000.0 / float requests
