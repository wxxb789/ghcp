namespace Ghcp.Harness

/// `bench profile` argument parsing, kept out of `Cli.fs` so the file stays under the 800-line cap.
module BenchProfileCli =

    open System
    open CliCommand
    open CliOptions

    let parseBenchProfile (arguments: string list) : Result<Command, string> =
        let specs =
            [ [ "--scenario" ], true
              [ "--target" ], true
              [ "--concurrency" ], true
              [ "--duration" ], true
              [ "--warmup-seconds" ], true
              [ "--repetitions" ], true
              [ "--inter-event" ], true
              [ "--stamp-events" ], false
              [ "--proxy-cores" ], true
              [ "--queue-concurrency" ], true
              [ "--label" ], true
              [ "--json" ], true
              [ "--no-publish" ], false ]

        match parseOptions specs arguments with
        | Error message -> Error message
        | Ok values ->
            let scenarios =
                match find "--scenario" values with
                | None -> Ok [ "all" ]
                | Some text ->
                    if text = "all" then Ok [ "all" ]
                    else
                        let items = splitCommaItems text
                        if items.IsEmpty then Error "invalid --scenario: empty list" else Ok items
            let targets =
                match find "--target" values with
                | None -> Ok [ "direct"; "ghcp" ]
                | Some text ->
                    if text = "all" then Ok [ "all" ]
                    else
                        let items = splitCommaItems text
                        if items.IsEmpty then Error "invalid --target: empty list" else Ok items
            let concurrency =
                match find "--concurrency" values with
                | None -> Ok [ 1 ]
                | Some text -> parsePositiveList "--concurrency" text
            let duration =
                match find "--duration" values with
                | None -> Ok 10.0
                | Some text -> parseFloat "--duration" (fun value -> value > 0.0) text
            let warmup =
                match find "--warmup-seconds" values with
                | None -> Ok 5.0
                | Some text -> parseFloat "--warmup-seconds" (fun value -> value >= 0.0) text
            let repetitions =
                match find "--repetitions" values with
                | None -> Ok 2
                | Some text -> parsePositive "--repetitions" text
            let interEvent =
                match find "--inter-event" values with
                | None -> Ok 0
                | Some text -> parseNonNegative "--inter-event" text
            let proxyCores =
                match find "--proxy-cores" values with
                | None -> Ok 2
                | Some text -> parseNonNegative "--proxy-cores" text
            let queue =
                match find "--queue-concurrency" values with
                | None -> Ok None
                | Some text -> parsePositive "--queue-concurrency" text |> Result.map Some
            let label =
                match find "--label" values with
                | None -> Ok None
                | Some text when String.IsNullOrWhiteSpace text -> Error "--label must be nonblank"
                | Some text -> Ok(Some text)
            match scenarios, targets, concurrency, duration, warmup, repetitions, interEvent, proxyCores, queue, label with
            | Ok scenarioValues, Ok targetValues, Ok concurrencyValues, Ok durationValue, Ok warmupValue, Ok repetitionsValue, Ok interEventValue, Ok proxyCoresValue, Ok queueValue, Ok labelValue ->
                Ok(
                    BenchProfileCommand
                        { Scenarios = scenarioValues
                          Targets = targetValues
                          Concurrency = concurrencyValues
                          DurationSeconds = durationValue
                          WarmupSeconds = warmupValue
                          Repetitions = repetitionsValue
                          InterEventMs = interEventValue
                          StampEvents = flag "--stamp-events" values
                          ProxyCores = proxyCoresValue
                          QueueConcurrency = queueValue
                          SkipPublish = flag "--no-publish" values
                          Label = labelValue
                          Json = find "--json" values }
                )
            | Error message, _, _, _, _, _, _, _, _, _
            | _, Error message, _, _, _, _, _, _, _, _
            | _, _, Error message, _, _, _, _, _, _, _
            | _, _, _, Error message, _, _, _, _, _, _
            | _, _, _, _, Error message, _, _, _, _, _
            | _, _, _, _, _, Error message, _, _, _, _
            | _, _, _, _, _, _, Error message, _, _, _
            | _, _, _, _, _, _, _, Error message, _, _
            | _, _, _, _, _, _, _, _, Error message, _
            | _, _, _, _, _, _, _, _, _, Error message -> Error message
