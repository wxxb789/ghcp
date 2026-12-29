namespace Ghcp.Harness

module Cli =

    open System
    open System.Globalization
    open System.IO
    open System.Text

    /// A comma-separated option list, trimmed with empty entries dropped.
    let splitList (text: string) : string list =
        text.Split([| ',' |], StringSplitOptions.RemoveEmptyEntries ||| StringSplitOptions.TrimEntries)
        |> Array.toList

    /// Comma-separated option list for the benchmark commands, trimmed with empty entries dropped.
    let private splitCommaItems (text: string) : string list =
        let items = ResizeArray<string>()
        let builder = StringBuilder()
        let mutable pendingSpaces = 0
        let push () =
            let value = builder.ToString()
            if value.Length > 0 then
                items.Add value
            builder.Clear() |> ignore
            pendingSpaces <- 0
        use reader = new StringReader(text)
        let mutable code = reader.Read()
        while code >= 0 do
            let character = char code
            if character = ',' then
                push ()
            elif character = ' ' || character = '\t' || character = '\r' then
                if builder.Length > 0 then
                    pendingSpaces <- pendingSpaces + 1
            else
                while pendingSpaces > 0 do
                    builder.Append(' ') |> ignore
                    pendingSpaces <- pendingSpaces - 1
                builder.Append(character) |> ignore
            code <- reader.Read()
        push ()
        [ for item in items -> item ]

    type Command =
        | BuildCommand of configuration: string
        | RestoreCommand
        | TestCommand of filter: string option * aot: bool
        | TestEgressCommand of expectDenied: bool
        | PublishCommand of rid: string option
        | SmokeCommand of rid: string option * reusePublished: bool * json: string option option
        | MockCommand of arguments: string list
        | GateCommand of group: string option * checks: string list * skip: string list * json: string option option * reusePublished: bool * skipRestorePreflight: bool
        | ListCommand of asJson: bool
        | GuardCommand of name: string * json: string option option
        | DeprecatedFieldGuardCommand of captures: string option * json: string option
        | DependencyBinariesCommand of directory: string option
        | MsalRuntimeFetchCommand of feed: string option
        | FormatCommand
        | HarnessCompileCommand
        | SecretsCommand
        | SelfTestCommand of filter: string option * filterPrefix: string option * json: string option option
        | UiContractCommand of check: bool * directory: string option
        | ListExpectedSelfTestsCommand
        | WriteIrUnionsCommand
        | OracleRegenCommand
        | CorpusCaptureCommand of arguments: string list
        | CorpusGuardCommand of json: string option
        | CorpusManifestCommand of arguments: string list
        | CorpusRedactCommand of arguments: string list
        | EvidenceClausesCommand of trxDirectory: string
        | VerifyEvidenceClausesCommand
        | TrxCountsCommand of trxDirectory: string * thresholdsPath: string * outputPath: string
        | CaptureTrxCountsCommand of trxDirectory: string * thresholdsPath: string * sourceDirectory: string option
        | ScanHostCommand of json: string option
        | ScrapeBaselineCommand
        | ScanParityCommand of oldPath: string * newPath: string * reconciliation: string option * oldRoot: string option * json: string option
        | BenchMacroCommand of options: BenchMacro.BenchMacroOptions
        | BenchProfileCommand of options: BenchProfile.ProfileOptions
        | BenchBaselineSetupCommand
        | BenchEquivalenceCommand of scenario: string option * json: string option * skipPublish: bool
        | BenchColdStartCommand of options: BenchColdStart.ColdStartOptions
        | BenchSizeCommand of options: BenchSize.SizeOptions
        | BenchCompareCommand of before: string * after: string
        | BenchReportCommand of input: string option
        | BenchMicroCommand of filter: string option * job: string option * aot: bool

    /// Folds `--flag [value]` arguments into a map keyed by each option's canonical (first) name.
    let private parseOptions
        (specs: (string list * bool) list)
        (arguments: string list)
        : Result<Map<string, string>, string> =
        let lookup =
            specs
            |> List.collect (fun (names, takesValue) -> names |> List.map (fun name -> name, (List.head names, takesValue)))
            |> Map.ofList

        let rec collect (values: Map<string, string>) (rest: string list) =
            match rest with
            | [] -> Ok values
            | name :: tail ->
                match Map.tryFind name lookup with
                | None -> Error("unknown option: " + name)
                | Some(canonical, false) -> collect (Map.add canonical "" values) tail
                | Some(canonical, true) ->
                    match tail with
                    | value :: _ when name = "--filter" && String.IsNullOrWhiteSpace value ->
                        Error "--filter must be nonblank"
                    | value :: tail' -> collect (Map.add canonical value values) tail'
                    | [] -> Error("missing value for " + name)

        collect Map.empty arguments

    let private find (name: string) (values: Map<string, string>) : string option = Map.tryFind name values

    let private flag (name: string) (values: Map<string, string>) : bool = Map.containsKey name values

    let private parsePositive (name: string) (text: string) : Result<int, string> =
        match Int32.TryParse text with
        | true, parsed when parsed > 0 -> Ok parsed
        | _ -> Error(sprintf "invalid %s: %s" name text)

    let private parseNonNegative (name: string) (text: string) : Result<int, string> =
        match Int32.TryParse text with
        | true, parsed when parsed >= 0 -> Ok parsed
        | _ -> Error(sprintf "invalid %s: %s" name text)

    let private parseFloat (name: string) (allowed: float -> bool) (text: string) : Result<float, string> =
        let mutable parsed = 0.0
        let provider: IFormatProvider = CultureInfo.InvariantCulture
        if Double.TryParse(text, NumberStyles.Float, provider, &parsed) && allowed parsed then
            Ok parsed
        else
            Error(sprintf "invalid %s: %s" name text)

    let private parsePositiveList (name: string) (text: string) : Result<int list, string> =
        let rec loop (accepted: int list) (items: string list) =
            match items with
            | [] -> Ok(List.rev accepted)
            | head :: tail ->
                let mutable value = 0
                if Int32.TryParse(head, &value) && value > 0 then
                    loop (value :: accepted) tail
                else
                    Error(sprintf "invalid %s: %s" name text)
        let items = splitCommaItems text
        if items.IsEmpty then Error(sprintf "invalid %s: %s" name text) else loop [] items

    let private number
        (parse: string -> string -> Result<int, string>)
        (name: string)
        (fallback: int)
        (values: Map<string, string>)
        : Result<int, string> =
        match find name values with
        | None -> Ok fallback
        | Some text -> parse name text

    let private parseList (arguments: string list) : Result<Command, string> =
        match parseOptions [ ([ "--json" ], false) ] arguments with
        | Error message -> Error message
        | Ok values -> Ok(ListCommand(flag "--json" values))

    let private parseGate (arguments: string list) : Result<Command, string> =
        let rec options group checks skip json reuse skipRestorePreflight = function
            | ("--group" | "-g") :: value :: tail -> options (Some value) checks skip json reuse skipRestorePreflight tail
            | ["--group"] | ["-g"] -> Error "missing value for --group"
            | "--no-publish" :: tail -> options group checks skip json true skipRestorePreflight tail
            | "--skip-restore-preflight" :: tail -> options group checks skip json reuse true tail
            | "--check" :: ("--group" | "-g" | "--no-publish" | "--skip-restore-preflight" | "--check" | "--skip" | "--json") :: _
            | [ "--check" ] -> Error "missing value for --check"
            | "--check" :: value :: tail when not (String.IsNullOrWhiteSpace value) ->
                options group (checks @ [ value ]) skip json reuse skipRestorePreflight tail
            | "--check" :: _ -> Error "missing value for --check"
            | "--skip" :: ("--group" | "-g" | "--no-publish" | "--skip-restore-preflight" | "--check" | "--skip" | "--json") :: _
            | [ "--skip" ] -> Error "missing value for --skip"
            | "--skip" :: value :: tail when not (String.IsNullOrWhiteSpace value) ->
                options group checks (skip @ [ value ]) json reuse skipRestorePreflight tail
            | "--skip" :: _ -> Error "missing value for --skip"
            | "--json" :: _ when Option.isSome json -> Error "--json may only appear once"
            | "--json" :: ("--group" | "-g" | "--no-publish" | "--skip-restore-preflight" | "--check" | "--skip") :: _ as args ->
                options group checks skip (Some None) reuse skipRestorePreflight args.Tail
            | "--json" :: value :: tail when not (String.IsNullOrWhiteSpace value) ->
                options group checks skip (Some(Some value)) reuse skipRestorePreflight tail
            | ["--json"] -> options group checks skip (Some None) reuse skipRestorePreflight []
            | unknown :: _ -> Error("unknown option: " + unknown)
            | [] -> Ok(GateCommand(group, checks, skip, json, reuse, skipRestorePreflight))
        options None [] [] None false false arguments

    let private parseSelfTest arguments =
        let rec options filter filterPrefix json = function
            | "--filter" :: ("--filter" | "--filter-prefix" | "--json") :: _ | [ "--filter" ] -> Error "missing value for --filter"
            | "--filter" :: value :: _ when String.IsNullOrWhiteSpace value -> Error "--filter must be nonblank"
            | "--filter" :: value :: tail when Option.isNone filter && Option.isNone filterPrefix ->
                options (Some value) filterPrefix json tail
            | "--filter" :: _ -> Error "--filter may only appear once and not with --filter-prefix"
            | "--filter-prefix" :: ("--filter" | "--filter-prefix" | "--json") :: _ | [ "--filter-prefix" ] ->
                Error "missing value for --filter-prefix"
            | "--filter-prefix" :: value :: _ when String.IsNullOrWhiteSpace value -> Error "--filter-prefix must be nonblank"
            | "--filter-prefix" :: value :: tail when Option.isNone filter && Option.isNone filterPrefix ->
                options filter (Some value) json tail
            | "--filter-prefix" :: _ -> Error "--filter-prefix may only appear once and not with --filter"
            | "--json" :: _ when Option.isSome json -> Error "--json may only appear once"
            | "--json" :: ("--filter" | "--filter-prefix" | "--json") :: _ as args ->
                options filter filterPrefix (Some None) args.Tail
            | "--json" :: value :: _ when String.IsNullOrWhiteSpace value -> Error "--json path must be nonblank"
            | "--json" :: value :: tail -> options filter filterPrefix (Some(Some value)) tail
            | [ "--json" ] -> options filter filterPrefix (Some None) []
            | unknown :: _ -> Error("unknown option: " + unknown)
            | [] -> Ok(SelfTestCommand(filter, filterPrefix, json))
        options None None None arguments

    let private parseUiContract arguments =
        parseOptions [ [ "--check" ], false; [ "--dir" ], true ] arguments
        |> Result.bind (fun values ->
            match find "--dir" values with
            | Some value when String.IsNullOrWhiteSpace value -> Error "--dir must be nonblank"
            | _ -> Ok(UiContractCommand(flag "--check" values, find "--dir" values)))

    let private parseBuild (arguments: string list) : Result<Command, string> =
        match parseOptions [ ([ "--configuration"; "-c" ], true) ] arguments with
        | Error message -> Error message
        | Ok values -> Ok(BuildCommand(Option.defaultValue "Release" (find "--configuration" values)))

    let private parseTest (arguments: string list) : Result<Command, string> =
        match parseOptions [ [ "--filter" ], true; [ "--aot" ], false ] arguments with
        | Error message -> Error message
        | Ok values -> Ok(TestCommand(find "--filter" values, flag "--aot" values))

    let private parsePublish (arguments: string list) : Result<Command, string> =
        match parseOptions [ ([ "--rid" ], true) ] arguments with
        | Error message -> Error message
        | Ok values -> Ok(PublishCommand(find "--rid" values))

    let private parseTestEgress (arguments: string list) : Result<Command, string> =
        match parseOptions [ ([ "--expect-denied" ], false) ] arguments with
        | Error message -> Error message
        | Ok values -> Ok(TestEgressCommand(flag "--expect-denied" values))

    let private parseSmoke (arguments: string list) : Result<Command, string> =
        let rec options rid json reuse = function
            | "--rid" :: value :: tail when not (String.IsNullOrWhiteSpace value) -> options (Some value) json reuse tail
            | ["--rid"] -> Error "missing value for --rid"
            | "--no-publish" :: tail -> options rid json true tail
            | "--json" :: _ when Option.isSome json -> Error "--json may only appear once"
            | "--json" :: ("--rid" | "--no-publish") :: _ as args -> options rid (Some None) reuse args.Tail
            | "--json" :: value :: tail when not (String.IsNullOrWhiteSpace value) -> options rid (Some(Some value)) reuse tail
            | ["--json"] -> options rid (Some None) reuse []
            | unknown :: _ -> Error("unknown option: " + unknown)
            | [] -> Ok(SmokeCommand(rid, reuse, json))
        options None None false arguments

    let private parseTrxCounts arguments =
        parseOptions
            [ [ "--trx" ], true
              [ "--thresholds" ], true
              [ "--out" ], true
              [ "--source" ], true
              [ "--capture" ], false ]
            arguments
        |> Result.bind (fun values ->
            match
                find "--trx" values,
                find "--thresholds" values,
                find "--out" values,
                find "--source" values,
                flag "--capture" values
            with
            | Some directory, Some thresholds, Some output, None, false ->
                Ok(TrxCountsCommand(directory, thresholds, output))
            | Some directory, Some thresholds, None, source, true ->
                Ok(CaptureTrxCountsCommand(directory, thresholds, source))
            | _ ->
                Error "trx-counts requires --trx <dir>, --thresholds <path> and either --out <path> or --capture [--source <dir>]")

    let private parseBenchMacro (arguments: string list) : Result<Command, string> =
        let specs =
            [ [ "--scenario" ], true
              [ "--target" ], true
              [ "--concurrency" ], true
              [ "--duration" ], true
              [ "--warmup-seconds" ], true
              [ "--repetitions" ], true
              [ "--inter-event" ], true
              [ "--stamp-events" ], false
              [ "--runtime-stats" ], false
              [ "--trace-gc" ], false
              [ "--steady-seconds" ], true
              [ "--proxy-cores" ], true
              [ "--queue-concurrency" ], true
              [ "--sweep" ], false
              [ "--label" ], true
              [ "--no-publish" ], false ]

        match parseOptions specs arguments with
        | Error message -> Error message
        | Ok values ->
            let scenarios =
                match find "--scenario" values with
                | None -> Ok [ "S1" ]
                | Some text ->
                    if text = "all" then Ok [ "all" ]
                    else
                        let items = splitCommaItems text
                        if items.IsEmpty then Error "invalid --scenario: empty list" else Ok items
            let targets =
                match find "--target" values with
                | None -> Ok [ "ghcp"; "direct" ]
                | Some text ->
                    if text = "all" then Ok [ "all" ]
                    else
                        let items = splitCommaItems text
                        if items.IsEmpty then Error "invalid --target: empty list" else Ok items
            let concurrency =
                if flag "--sweep" values then
                    Ok [ 1; 2; 4; 8; 16; 32; 64; 128; 256; 512 ]
                else
                    match find "--concurrency" values with
                    | None -> Ok [ 1; 32 ]
                    | Some text -> parsePositiveList "--concurrency" text
            let duration =
                match find "--duration" values with
                | None -> Ok 30.0
                | Some text -> parseFloat "--duration" (fun value -> value > 0.0) text
            let warmup =
                match find "--warmup-seconds" values with
                | None -> Ok 10.0
                | Some text -> parseFloat "--warmup-seconds" (fun value -> value >= 0.0) text
            let repetitions =
                match find "--repetitions" values with
                | None -> Ok 5
                | Some text -> parsePositive "--repetitions" text
            let interEvent =
                match find "--inter-event" values with
                | None -> Ok 0
                | Some text -> parseNonNegative "--inter-event" text
            let steady =
                match find "--steady-seconds" values with
                | None -> Ok 0
                | Some text -> parseNonNegative "--steady-seconds" text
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
            match scenarios, targets, concurrency, duration, warmup, repetitions, interEvent, steady, proxyCores, queue, label with
            | Ok scenarioValues, Ok targetValues, Ok concurrencyValues, Ok durationValue, Ok warmupValue, Ok repetitionsValue, Ok interEventValue, Ok steadyValue, Ok proxyCoresValue, Ok queueValue, Ok labelValue ->
                Ok(
                    BenchMacroCommand
                        { Scenarios = scenarioValues
                          Targets = targetValues
                          Concurrency = concurrencyValues
                          DurationSeconds = durationValue
                          WarmupSeconds = warmupValue
                          Repetitions = repetitionsValue
                          InterEventMs = interEventValue
                          StampEvents = flag "--stamp-events" values
                          RuntimeStats = flag "--runtime-stats" values
                          TraceGc = flag "--trace-gc" values
                          SteadySeconds = steadyValue
                          ProxyCores = proxyCoresValue
                          QueueConcurrency = queueValue
                          SkipPublish = flag "--no-publish" values
                          Label = labelValue }
                )
            | Error message, _, _, _, _, _, _, _, _, _, _
            | _, Error message, _, _, _, _, _, _, _, _, _
            | _, _, Error message, _, _, _, _, _, _, _, _
            | _, _, _, Error message, _, _, _, _, _, _, _
            | _, _, _, _, Error message, _, _, _, _, _, _
            | _, _, _, _, _, Error message, _, _, _, _, _
            | _, _, _, _, _, _, Error message, _, _, _, _
            | _, _, _, _, _, _, _, Error message, _, _, _
            | _, _, _, _, _, _, _, _, Error message, _, _
            | _, _, _, _, _, _, _, _, _, Error message, _
            | _, _, _, _, _, _, _, _, _, _, Error message -> Error message

    let private parseBenchColdStart (arguments: string list) : Result<Command, string> =
        let specs =
            [ [ "--target" ], true
              [ "--runs" ], true
              [ "--timeout" ], true
              [ "--phases" ], false
              [ "--no-publish" ], false ]
        match parseOptions specs arguments with
        | Error message -> Error message
        | Ok values ->
            let targets =
                match find "--target" values with
                | None -> Ok [ "all" ]
                | Some text ->
                    if text = "all" then Ok [ "all" ]
                    else
                        let items = splitCommaItems text
                        if items.IsEmpty then Error "invalid --target: empty list" else Ok items
            let runs =
                match find "--runs" values with
                | None -> Ok 20
                | Some text -> parsePositive "--runs" text
            let timeout =
                match find "--timeout" values with
                | None -> Ok 30
                | Some text -> parsePositive "--timeout" text
            match targets, runs, timeout with
            | Ok targetValues, Ok runValues, Ok timeoutValue ->
                Ok(
                    BenchColdStartCommand
                        { Targets = targetValues
                          Runs = runValues
                          SkipPublish = flag "--no-publish" values
                          TimeoutSeconds = timeoutValue
                          Phases = flag "--phases" values }
                )
            | Error message, _, _
            | _, Error message, _
            | _, _, Error message -> Error message

    let private parseBench (arguments: string list) : Result<Command, string> =
        match arguments with
        | "baseline-setup" :: [] -> Ok BenchBaselineSetupCommand
        | "profile" :: tail ->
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

            match parseOptions specs tail with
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
        | "equivalence" :: tail ->
            match parseOptions [ [ "--scenario" ], true; [ "--json" ], true; [ "--no-publish" ], false ] tail with
            | Error message -> Error message
            | Ok values ->
                Ok(BenchEquivalenceCommand(find "--scenario" values, find "--json" values, flag "--no-publish" values))
        | "cold-start" :: tail -> parseBenchColdStart tail
        | "size" :: tail ->
            match parseOptions [ [ "--rid" ], true; [ "--no-publish" ], false ] tail with
            | Error message -> Error message
            | Ok values -> Ok(BenchSizeCommand { Rid = find "--rid" values; SkipPublish = flag "--no-publish" values })
        | "macro" :: tail -> parseBenchMacro tail
        | "micro" :: tail ->
            match parseOptions [ [ "--filter" ], true; [ "--job" ], true; [ "--aot" ], false ] tail with
            | Error message -> Error message
            | Ok values ->
                match find "--job" values with
                | Some job when not (List.contains job [ "dry"; "short"; "default" ]) ->
                    Error(sprintf "invalid --job: %s (expected dry, short or default)" job)
                | _ -> Ok(BenchMicroCommand(find "--filter" values, find "--job" values, flag "--aot" values))
        | "compare" :: tail ->
            match tail with
            | [ before; after ] -> Ok(BenchCompareCommand(before, after))
            | _ -> Error "bench compare expects exactly two result files: <before.json> <after.json>"
        | "report" :: tail ->
            match parseOptions [ ([ "--input" ], true) ] tail with
            | Error message -> Error message
            | Ok values -> Ok(BenchReportCommand(find "--input" values))
        | other :: _ -> Error("bench expects baseline-setup, equivalence, macro, profile, cold-start, size, micro, compare or report, got " + other)
        | [] -> Error "bench expects baseline-setup, equivalence, macro, profile, cold-start, size, micro, compare or report"

    let private runMock (root: string) (arguments: string list) : int =
        let rid = Host.hostRuntimeIdentifier ()

        try
            let artifacts =
                Publish.publishProjects root rid [ "tools/Ghcp.MockUpstream/Ghcp.MockUpstream.csproj" ]

            let executable = artifacts.Head.Executable
            Proc.runStreaming root executable arguments
        with ex ->
            Console.Error.WriteLine("mock failed: " + ex.Message)
            1

    let private runBenchReport (root: string) (input: string option) : int =
        try
            let path = BenchReport.write root (input |> Option.toList)
            Console.Out.WriteLine("report: " + Path.GetRelativePath(root, path).Replace('\\', '/'))
            0
        with ex ->
            Console.Error.WriteLine("bench report failed: " + ex.Message)
            1

    let private printBenchOutcome (label: string) (passed: bool) (lines: string list) : int =
        for line in lines do
            Console.Out.WriteLine line
        Console.Out.WriteLine(if passed then label + ": PASS" else label + ": FAIL")
        if passed then 0 else 1

    let private runCommand (root: string) (command: Command) : int =
        match command with
        | ListCommand asJson ->
            Gate.writeList Console.Out asJson
            0
        | GateCommand(group, checks, skip, json, reusePublished, skipRestorePreflight) ->
            Gate.runWithOptions root (Host.hostRuntimeIdentifier ()) group checks skip json reusePublished skipRestorePreflight (SelfTest.runGuards root splitList)
        | BuildCommand configuration ->
            let result = DotNet.build root configuration

            if result.ExitCode = 0 then
                Console.Out.WriteLine(sprintf "build: PASS (%s)" configuration)
                0
            else
                for line in Output.failLines (Output.combined result.Stdout result.Stderr) do
                    Console.Error.WriteLine(line)

                1
        | RestoreCommand ->
            let result = DotNet.restore root
            if result.ExitCode = 0 then
                Console.Out.WriteLine("restore: PASS (locked mode)")
                0
            else
                Console.Error.WriteLine(Output.combined result.Stdout result.Stderr)
                1
        | TestCommand(testFilter, aot) -> CliRuns.runTests root testFilter aot
        | TestEgressCommand expectDenied -> CliRuns.runTestEgress root expectDenied
        | PublishCommand rid -> CliRuns.runPublish root rid
        | SmokeCommand(rid, reusePublished, json) -> CliRuns.runSmoke root rid reusePublished json
        | MockCommand arguments -> runMock root arguments
        | GuardCommand(name, json) ->
            let findings, summary = GuardRegistry.evaluate root name
            match json with
            | Some path ->
                GuardRegistry.writeJson root path (GuardRegistry.formatJson findings)
                if findings.IsEmpty then 0 else 1
            | None ->
                let code = findings |> List.map GuardRegistry.format |> CliRuns.reportFindings (name.ToUpperInvariant ())
                if summary <> "" then Console.Out.WriteLine("  " + summary)
                code
        | DeprecatedFieldGuardCommand(captures, json) ->
            let writeJson (scanned: int) (findings: DeprecatedFieldGuard.DeprecatedFinding list) =
                match json with
                | Some path -> DeprecatedFieldGuard.writeJson (Path.GetFullPath(path, root)) scanned findings
                | None -> ()

            match captures with
            | None ->
                let scan = DeprecatedFieldGuard.scan root
                writeJson scan.Files scan.Findings

                let code =
                    scan.Findings
                    |> List.map DeprecatedFieldGuard.format
                    |> CliRuns.reportFindings "DEPRECATED-FIELD-GUARD"

                Console.Out.WriteLine(sprintf "  %d expected-upstream files" scan.Files)
                code
            | Some directory ->
                let scan = DeprecatedFieldGuard.scanCaptures (Path.GetFullPath(directory, root))
                writeJson scan.Files scan.Findings
                let code =
                    scan.Findings
                    |> List.map DeprecatedFieldGuard.format
                    |> CliRuns.reportFindings "DEPRECATED-FIELD-GUARD (captures)"
                Console.Out.WriteLine(sprintf "  %d capture files, %d upstream requests" scan.Files scan.Requests)
                code
        | DependencyBinariesCommand directory ->
            let path = directory |> Option.map (fun value -> Path.GetFullPath(value, root))
                                 |> Option.defaultValue (Publish.outputDirectory root (Host.hostRuntimeIdentifier ()))
            if not (Directory.Exists path) then
                Console.Error.WriteLine("dependency-guard: publish directory does not exist: " + path)
                1
            else
                DependencyGuard.binaryFindings root path
                |> List.map (fun finding -> sprintf "%s %s: %s" finding.Rule finding.Path finding.Message)
                |> CliRuns.reportFindings "DEPENDENCY-GUARD (binaries)"
        | MsalRuntimeFetchCommand feed ->
            try
                NativeInteropFetch.run root feed
                0
            with ex ->
                Console.Error.WriteLine("msalruntime-fetch: " + ex.Message)
                1
        | FormatCommand -> CliRuns.runFormat root
        | HarnessCompileCommand -> CliRuns.runHarnessCompile root
        | SecretsCommand -> CliRuns.runSecrets root
        | SelfTestCommand(filter, filterPrefix, jsonPath) ->
            let results = SelfTest.runFiltered root splitList filter filterPrefix

            jsonPath |> Option.iter (fun path -> GuardRegistry.writeJson root path (SelfTest.formatJson results))

            let failed = results |> List.filter (fun result -> not result.Passed && not result.NotRun) |> List.length
            let notRun = results |> List.filter (fun result -> result.NotRun) |> List.length
            let selectedFilter = filter |> Option.orElse filterPrefix
            match jsonPath, selectedFilter with
            | Some None, Some _ when results.Length - notRun = 0 -> 1
            | Some None, _ -> if failed > 0 || results.IsEmpty then 1 else 0
            // A filter that matched zero cases is a typo/unmatched filter; a filter that matched only
            // NotRun cases prints those cases and fails closed instead of misreporting them as unmatched.
            | _, Some value when results.IsEmpty -> FilterOutcome.unmatched value
            | _, Some _ when results.Length - notRun = 0 ->
                for result in results do
                    Console.Out.WriteLine(
                        sprintf "%s %s (%s)" (SelfTest.status result) result.Case result.Detail
                    )

                Console.Out.WriteLine(sprintf "  %d case(s) not run" notRun)
                Console.Out.WriteLine("SELF-TEST: FAIL (selected cases did not run)")
                1
            | _ ->
                for result in results do
                    Console.Out.WriteLine(
                        sprintf "%s %s (%s)" (SelfTest.status result) result.Case result.Detail
                    )

                if notRun > 0 then
                    Console.Out.WriteLine(sprintf "  %d case(s) not run" notRun)

                Console.Out.WriteLine(
                    if failed = 0 then
                        if notRun > 0 then
                            sprintf "SELF-TEST: PASS (%d passed, %d not run)" (results.Length - notRun) notRun
                        else
                            sprintf "SELF-TEST: PASS (%d cases)" results.Length
                    else
                        "SELF-TEST: FAIL"
                )

                if failed = 0 then 0 else 1
        | UiContractCommand(check, directory) -> UiContract.run root check directory
        | ListExpectedSelfTestsCommand ->
            CaseResults.listExpectedSelfTests root
            0
        | WriteIrUnionsCommand ->
            let report = SourceLiteralGuard.writeUnions root
            report.Findings
            |> Array.map (fun item -> sprintf "%s %s:%d %s" item.Rule item.Path item.Line item.Message)
            |> Array.toList
            |> CliRuns.reportFindings "SOURCE-LITERAL-GUARD (IR unions)"
        | OracleRegenCommand -> OracleRegen.run root [| "--check" |]
        | CorpusCaptureCommand arguments -> CorpusCapture.run root arguments
        | CorpusManifestCommand arguments -> CorpusManifest.run root arguments
        | CorpusRedactCommand arguments -> CorpusRedact.run root arguments
        | CorpusGuardCommand json ->
            let report = CorpusGuard.inspect root
            json |> Option.iter (fun path -> CorpusGuard.writeJson (Path.GetFullPath(path, root)) report)

            let code =
                report.Findings
                |> List.map CorpusGuard.format
                |> CliRuns.reportFindings "CORPUS-GUARD"

            Console.Out.WriteLine("  " + CorpusGuard.summary report)
            code
        | EvidenceClausesCommand directory -> EvidenceClauses.run root directory
        | VerifyEvidenceClausesCommand -> EvidenceClauses.verify root
        | TrxCountsCommand(directory, thresholds, output) -> TrxCounters.run root directory thresholds output
        | CaptureTrxCountsCommand(directory, thresholds, source) -> TrxCountsDerived.capture root directory thresholds source
        | ScanHostCommand jsonPath -> CliRuns.runScanHost root jsonPath
        | ScrapeBaselineCommand -> AnalyzerHost.scrapeBaseline root
        | ScanParityCommand(oldPath, newPath, reconciliation, oldRoot, jsonPath) ->
            ScanParity.run Console.Out Console.Error root oldPath newPath reconciliation oldRoot jsonPath
        | BenchMacroCommand options ->
            try
                let outcome = BenchMacroRun.run root options
                printBenchOutcome "BENCH" outcome.Passed outcome.Lines
            with ex ->
                Console.Error.WriteLine("bench macro failed: " + ex.Message)
                1
        | BenchBaselineSetupCommand -> BenchBaseline.setup root
        | BenchProfileCommand options ->
            try
                let outcome = BenchProfile.run root options
                printBenchOutcome "BENCH-PROFILE" outcome.Passed outcome.Lines
            with ex ->
                Console.Error.WriteLine("bench profile failed: " + ex.Message)
                1
        | BenchEquivalenceCommand(scenario, json, skipPublish) ->
            try
                BenchEquivalence.run root scenario json skipPublish
            with ex ->
                Console.Error.WriteLine("bench equivalence failed: " + ex.Message)
                1
        | BenchColdStartCommand options ->
            try
                let outcome = BenchColdStart.run root options
                printBenchOutcome "BENCH-COLD-START" outcome.Passed outcome.Lines
            with ex ->
                Console.Error.WriteLine("bench cold-start failed: " + ex.Message)
                1
        | BenchSizeCommand options ->
            try
                let outcome = BenchSize.run root options
                printBenchOutcome "BENCH-SIZE" outcome.Passed outcome.Lines
            with ex ->
                Console.Error.WriteLine("bench size failed: " + ex.Message)
                1
        | BenchCompareCommand(before, after) -> CliRuns.runBenchCompare before after
        | BenchReportCommand input -> runBenchReport root input
        | BenchMicroCommand(filter, job, aot) -> BenchMicro.run root filter job aot

    let main (argv: string array) : int =
        let withoutScript =
            if argv.Length > 0 && String.Equals(Path.GetExtension argv.[0], ".fsx", StringComparison.OrdinalIgnoreCase) then
                argv.[1..]
            else
                argv

        let arguments =
            if withoutScript.Length > 0 && withoutScript.[0] = "--" then
                withoutScript.[1..]
            else
                withoutScript

        let root = Repo.repoRoot ()

        let fail message =
            Console.Error.WriteLine("error: " + message)
            CliUsage.usage Console.Error
            2

        let rec extractConfigFile (current: string option) remaining reversed =
            match remaining with
            | "--configfile" :: path :: tail when current.IsNone && not (String.IsNullOrWhiteSpace path) ->
                extractConfigFile (Some(Path.GetFullPath path)) tail reversed
            | "--configfile" :: _ -> Error "--configfile expects exactly one nonblank path"
            | argument :: tail -> extractConfigFile current tail (argument :: reversed)
            | [] -> Ok(current, List.rev reversed)

        match extractConfigFile None (Array.toList arguments) [] with
        | Error message -> fail message
        | Ok(_, []) ->
            CliUsage.usage Console.Error
            2
        | Ok(configFile, commandName :: rest) ->
            let name = commandName.ToLowerInvariant()

            let guardCommand guard =
                match rest with
                | [] -> Ok(GuardCommand(guard, None))
                | [ "--json" ] -> Ok(GuardCommand(guard, Some None))
                | [ "--json"; path ] when not (String.IsNullOrWhiteSpace path) -> Ok(GuardCommand(guard, Some(Some path)))
                | argument :: _ -> Error("unknown option: " + argument)

            let deprecatedFieldGuardCommand =
                match parseOptions [ [ "--captures" ], true; [ "--json" ], true ] rest with
                | Error message -> Error message
                | Ok values ->
                    Ok(DeprecatedFieldGuardCommand(find "--captures" values, find "--json" values))

            let parsed =
                match name with
                | "list" -> parseList rest
                | "gate" -> parseGate rest
                | "build" -> parseBuild rest
                | "restore" -> if rest.IsEmpty then Ok RestoreCommand else Error("unknown option: " + rest.Head)
                | "test" -> parseTest rest
                | "test-egress" -> parseTestEgress rest
                | "publish" -> parsePublish rest
                | "smoke" -> parseSmoke rest
                | "mock" -> Ok(MockCommand rest)
                | "format" -> if rest.IsEmpty then Ok FormatCommand else Error("unknown option: " + rest.Head)
                | "harness-compile" ->
                    if rest.IsEmpty then
                        Ok HarnessCompileCommand
                    else
                        Error("unknown option: " + rest.Head)
                | "secrets" -> if rest.IsEmpty then Ok SecretsCommand else Error("unknown option: " + rest.Head)
                | "self-test" when rest = [ "--list-expected" ] -> Ok ListExpectedSelfTestsCommand
                | "self-test" -> parseSelfTest rest
                | "ui-contract" -> parseUiContract rest
                | "source-literal-guard" when rest = [ "--write-unions" ] -> Ok WriteIrUnionsCommand
                | "oracle-regen" when rest = [ "--check" ] -> Ok OracleRegenCommand
                | "corpus-capture" -> Ok(CorpusCaptureCommand rest)
                | "corpus-manifest" -> Ok(CorpusManifestCommand rest)
                | "corpus-redact" -> Ok(CorpusRedactCommand rest)
                | "corpus-guard" ->
                    match parseOptions [ ([ "--json" ], true) ] rest with
                    | Error message -> Error message
                    | Ok values -> Ok(CorpusGuardCommand(find "--json" values))
                | "evidence-clauses" ->
                    match rest with
                    | [ "--trx"; directory ] -> Ok(EvidenceClausesCommand directory)
                    | [ "--verify" ] -> Ok VerifyEvidenceClausesCommand
                    | _ -> Error "evidence-clauses requires --trx <dir> or --verify"
                | "trx-counts" -> parseTrxCounts rest
                | "scan-host" ->
                    match parseOptions [ ([ "--json" ], true) ] rest with
                    | Error message -> Error message
                    | Ok values -> Ok(ScanHostCommand(find "--json" values))
                | "scrape-guard" when rest = [ "--baseline" ] -> Ok ScrapeBaselineCommand
                | "scan-parity" ->
                    match parseOptions [ [ "--old" ], true; [ "--new" ], true; [ "--reconcile" ], true; [ "--old-root" ], true; [ "--json" ], true ] rest with
                    | Error message -> Error message
                    | Ok values ->
                        match find "--old" values, find "--new" values with
                        | Some oldPath, Some newPath ->
                            Ok(ScanParityCommand(oldPath, newPath, find "--reconcile" values, find "--old-root" values, find "--json" values))
                        | _ -> Error "scan-parity requires --old <json> and --new <json>"
                | "dependency-guard" ->
                    match rest with
                    | [ "--binaries" ] -> Ok(DependencyBinariesCommand None)
                    | [ "--binaries"; directory ] -> Ok(DependencyBinariesCommand(Some directory))
                    | _ -> guardCommand name
                | "msalruntime-fetch" ->
                    match rest with
                    | [] -> Ok(MsalRuntimeFetchCommand None)
                    | [ "--feed"; url ] -> Ok(MsalRuntimeFetchCommand(Some url))
                    | _ -> Error("expected msalruntime-fetch [--feed <url>]")
                | "deprecated-field-guard" -> deprecatedFieldGuardCommand
                | guard when List.contains guard GuardRegistry.names -> guardCommand guard
                | "bench" -> parseBench rest
                | _ -> Error("unknown command: " + name)

            match parsed with
            | Error message -> fail message
            | Ok command ->
                AnalyzerHost.beginInvocation configFile
                SelfTest.configureCatalog ()
                runCommand root command
