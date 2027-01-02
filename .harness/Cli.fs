namespace Ghcp.Harness

module Cli =

    open System
    open System.Globalization
    open System.IO
    open System.Text
    open CliCommand
    open CliOptions

    /// A comma-separated option list, trimmed with empty entries dropped.
    let splitList (text: string) : string list =
        text.Split([| ',' |], StringSplitOptions.RemoveEmptyEntries ||| StringSplitOptions.TrimEntries)
        |> Array.toList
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
        let parseCells (configurations: string list) (rids: string list) : Result<(string * string) list option, string> =
            if configurations.IsEmpty then
                // No selection: the whole matrix stays the default, and --cell-rids alone means nothing.
                Ok None
            elif List.contains "all" configurations then
                Ok None
            else
                let rids = if rids.IsEmpty then [ "no-rid" ] else rids
                Ok(
                    Some
                        [ for configuration in configurations do
                              for rid in rids -> configuration, (if rid = "no-rid" then "" else rid) ]
                )

        let known =
            [ "--group"; "-g"; "--no-publish"; "--skip-restore-preflight"; "--check"; "--skip"; "--json"; "--cells"; "--cell-rids" ]

        let rec options group checks skip json reuse skipRestorePreflight cells rids = function
            | ("--group" | "-g") :: value :: tail ->
                options (Some value) checks skip json reuse skipRestorePreflight cells rids tail
            | [ "--group" ] | [ "-g" ] -> Error "missing value for --group"
            | "--no-publish" :: tail -> options group checks skip json true skipRestorePreflight cells rids tail
            | "--skip-restore-preflight" :: tail -> options group checks skip json reuse true cells rids tail
            | "--cells" :: next :: _
                when List.contains next known -> Error "missing value for --cells"
            | [ "--cells" ] -> Error "missing value for --cells"
            | "--cells" :: value :: tail when not (String.IsNullOrWhiteSpace value) ->
                options group checks skip json reuse skipRestorePreflight (cells @ [ value ]) rids tail
            | "--cells" :: _ -> Error "missing value for --cells"
            | "--cell-rids" :: next :: _
                when List.contains next known -> Error "missing value for --cell-rids"
            | [ "--cell-rids" ] -> Error "missing value for --cell-rids"
            | "--cell-rids" :: value :: tail when not (String.IsNullOrWhiteSpace value) ->
                options group checks skip json reuse skipRestorePreflight cells (rids @ [ value ]) tail
            | "--cell-rids" :: _ -> Error "missing value for --cell-rids"
            | "--check" :: next :: _ when List.contains next known -> Error "missing value for --check"
            | [ "--check" ] -> Error "missing value for --check"
            | "--check" :: value :: tail when not (String.IsNullOrWhiteSpace value) ->
                options group (checks @ [ value ]) skip json reuse skipRestorePreflight cells rids tail
            | "--check" :: _ -> Error "missing value for --check"
            | "--skip" :: next :: _ when List.contains next known -> Error "missing value for --skip"
            | [ "--skip" ] -> Error "missing value for --skip"
            | "--skip" :: value :: tail when not (String.IsNullOrWhiteSpace value) ->
                options group checks (skip @ [ value ]) json reuse skipRestorePreflight cells rids tail
            | "--skip" :: _ -> Error "missing value for --skip"
            | "--json" :: _ when Option.isSome json -> Error "--json may only appear once"
            | "--json" :: next :: rest when List.contains next known ->
                options group checks skip (Some None) reuse skipRestorePreflight cells rids (next :: rest)
            | [ "--json" ] -> options group checks skip (Some None) reuse skipRestorePreflight cells rids []
            | "--json" :: value :: tail when not (String.IsNullOrWhiteSpace value) ->
                options group checks skip (Some(Some value)) reuse skipRestorePreflight cells rids tail
            | unknown :: _ -> Error("unknown option: " + unknown)
            | [] ->
                match parseCells cells rids with
                | Error message -> Error message
                | Ok selected -> Ok(GateCommand(group, checks, skip, json, reuse, skipRestorePreflight, selected))
        options None [] [] None false false [] [] arguments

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

    let private parseUi arguments =
        parseOptions [ ([ "--check" ], false) ] arguments
        |> Result.map (fun values -> UiCommand(flag "--check" values))

    let private parseUiE2e arguments =
        match arguments with
        | [] -> Ok(UiE2eCommand None)
        | [ "--json" ] -> Ok(UiE2eCommand(Some None))
        | [ "--json"; value ] when not (String.IsNullOrWhiteSpace value) -> Ok(UiE2eCommand(Some(Some value)))
        | _ -> Error "ui-e2e accepts only [--json [<path>]]"

    let private parseUiContract arguments =
        parseOptions [ [ "--check" ], false; [ "--dir" ], true; [ "--ts" ], true ] arguments
        |> Result.bind (fun values ->
            let directory, typeScript = find "--dir" values, find "--ts" values
            match directory, typeScript with
            | Some value, _ when String.IsNullOrWhiteSpace value -> Error "--dir must be nonblank"
            | _, Some value when String.IsNullOrWhiteSpace value -> Error "--ts must be nonblank"
            | Some ("--check" | "--dir" | "--ts"), _ -> Error "missing value for --dir"
            | _, Some ("--check" | "--dir" | "--ts") -> Error "missing value for --ts"
            | _ -> Ok(UiContractCommand(flag "--check" values, directory, typeScript)))

    let private parseCliContract arguments =
        parseOptions [ [ "--check" ], false; [ "--dir" ], true ] arguments
        |> Result.bind (fun values ->
            match find "--dir" values with
            | Some value when String.IsNullOrWhiteSpace value -> Error "--dir must be nonblank"
            | _ -> Ok(CliContractCommand(flag "--check" values, find "--dir" values)))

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
        let rec options rid json reuse requireUi = function
            | "--rid" :: value :: tail when not (String.IsNullOrWhiteSpace value) -> options (Some value) json reuse requireUi tail
            | ["--rid"] -> Error "missing value for --rid"
            | "--no-publish" :: tail -> options rid json true requireUi tail
            | "--require-ui" :: tail -> options rid json reuse true tail
            | "--json" :: _ when Option.isSome json -> Error "--json may only appear once"
            | "--json" :: ("--rid" | "--no-publish" | "--require-ui") :: _ as args -> options rid (Some None) reuse requireUi args.Tail
            | "--json" :: value :: tail when not (String.IsNullOrWhiteSpace value) -> options rid (Some(Some value)) reuse requireUi tail
            | ["--json"] -> options rid (Some None) reuse requireUi []
            | unknown :: _ -> Error("unknown option: " + unknown)
            | [] -> Ok(SmokeCommand(rid, reuse, json, requireUi))
        options None None false false arguments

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

    /// `bench report` takes repeated `--input` files, a selecting `--commit`, and the same pair for the
    /// operator re-run, so the release-candidate set and the re-run are named explicitly.
    let private parseBenchReport (arguments: string list) : Result<Command, string> =
        let rec collect
            (inputs: string list)
            (commit: string option)
            (reruns: string list)
            (rerunCommit: string option)
            (rest: string list)
            : Result<Command, string> =
            match rest with
            | [] ->
                Ok(
                    BenchReportCommand
                        { Inputs = List.rev inputs
                          Commit = commit
                          RerunInputs = List.rev reruns
                          RerunCommit = rerunCommit }
                )
            | "--input" :: value :: tail when not (String.IsNullOrWhiteSpace value) ->
                collect (value :: inputs) commit reruns rerunCommit tail
            | "--rerun" :: value :: tail when not (String.IsNullOrWhiteSpace value) ->
                collect inputs commit (value :: reruns) rerunCommit tail
            | "--commit" :: value :: tail when not (String.IsNullOrWhiteSpace value) -> collect inputs (Some value) reruns rerunCommit tail
            | "--rerun-commit" :: value :: tail when not (String.IsNullOrWhiteSpace value) -> collect inputs commit reruns (Some value) tail
            | name :: _ -> Error("unknown option or missing value: " + name)

        collect [] None [] None arguments

    let private parseBench (arguments: string list) : Result<Command, string> =
        match arguments with
        | "baseline-setup" :: [] -> Ok BenchBaselineSetupCommand
        | "profile" :: tail -> BenchProfileCli.parseBenchProfile tail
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
        | "report" :: tail -> parseBenchReport tail
        | "parity-completeness" :: tail ->
            match parseOptions [ ([ "--check" ], false) ] tail with
            | Error message -> Error message
            | Ok values -> Ok(BenchParityCommand(flag "--check" values))
        | other :: _ ->
            Error(
                "bench expects baseline-setup, equivalence, macro, profile, cold-start, size, micro, compare, report or parity-completeness, got "
                + other
            )
        | [] ->
            Error "bench expects baseline-setup, equivalence, macro, profile, cold-start, size, micro, compare, report or parity-completeness"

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

    let private runBenchReport (root: string) (options: BenchReport.ReportOptions) : int =
        try
            let path = BenchReportRender.write root options
            Console.Out.WriteLine("report: " + Path.GetRelativePath(root, path).Replace('\\', '/'))
            0
        with ex ->
            Console.Error.WriteLine("bench report failed: " + ex.Message)
            1

    let private runCommand (root: string) (command: Command) : int =
        match command with
        | ListCommand asJson ->
            Gate.writeList Console.Out asJson
            0
        | GateCommand(group, checks, skip, json, reusePublished, skipRestorePreflight, cells) ->
            Gate.runWithOptions
                root
                (Host.hostRuntimeIdentifier ())
                group
                checks
                skip
                json
                reusePublished
                skipRestorePreflight
                cells
                (SelfTest.runGuards root splitList)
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
        | ReleaseAssetsCommand(rid, tag, input, notices, output) -> ReleaseAssets.runArchive Console.Out Console.Error root rid tag input notices output
        | ReleaseChecksumsCommand(directory, output) -> ReleaseAssets.runChecksums Console.Error root directory output
        | SmokeCommand(rid, reusePublished, json, requireUi) -> CliRuns.runSmoke root rid reusePublished json requireUi
        | UiCommand check -> Ui.run root check
        | UiE2eCommand json -> UiE2e.run root json
        | UiContractCommand(check, directory, typeScript) -> UiContract.run root check directory typeScript
        | CliContractCommand(check, directory) -> CliContract.run root check directory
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
        | BenchMacroCommand options -> CliBench.macro root options
        | BenchBaselineSetupCommand -> BenchBaseline.setup root
        | BenchProfileCommand options -> CliBench.profile root options
        | BenchEquivalenceCommand(scenario, json, skipPublish) -> CliBench.equivalence root scenario json skipPublish
        | BenchColdStartCommand options -> CliBench.coldStart root options
        | BenchSizeCommand options -> CliBench.size root options
        | BenchCompareCommand(before, after) -> CliRuns.runBenchCompare before after
        | BenchReportCommand options -> runBenchReport root options
        | BenchParityCommand check -> BenchParity.run root check
        | BenchMicroCommand(filter, job, aot) -> BenchMicro.run root filter job aot

    let private usageExit () : int =
        CliUsage.usage Console.Error
        2

    let private reportArgumentError (message: string) : int =
        Console.Error.WriteLine("error: " + message)
        CliUsage.usage Console.Error
        2

    /// A command line before any invocation state is reset, so the self-test can dispatch one
    /// command inside the run it is already part of.
    type private ParsedInvocation =
        | NoCommand
        | Rejected of message: string
        | Invocation of configFile: string option * command: Command

    let private parseInvocation (argv: string array) : ParsedInvocation =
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

        let rec extractConfigFile (current: string option) remaining reversed =
            match remaining with
            | "--configfile" :: path :: tail when current.IsNone && not (String.IsNullOrWhiteSpace path) ->
                extractConfigFile (Some(Path.GetFullPath path)) tail reversed
            | "--configfile" :: _ -> Error "--configfile expects exactly one nonblank path"
            | argument :: tail -> extractConfigFile current tail (argument :: reversed)
            | [] -> Ok(current, List.rev reversed)

        match extractConfigFile None (Array.toList arguments) [] with
        | Error message -> Rejected message
        | Ok(_, []) -> NoCommand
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
                | "release-assets" ->
                    parseRequired [ "--rid"; "--tag"; "--input"; "--notices"; "--out" ] rest (fun get ->
                        ReleaseAssetsCommand(get "--rid", get "--tag", get "--input", get "--notices", get "--out"))
                | "release-checksums" ->
                    parseRequired [ "--dir"; "--out" ] rest (fun get -> ReleaseChecksumsCommand(get "--dir", get "--out"))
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
                | "ui" -> parseUi rest
                | "ui-e2e" -> parseUiE2e rest
                | "cli-contract" -> parseCliContract rest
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
            | Error message -> Rejected message
            | Ok command -> Invocation(configFile, command)

    /// Runs one command in this process against the tree it is told to read. The self-test uses it for
    /// cases that would otherwise re-enter the harness as a child `dotnet fsi` run, so they keep the
    /// invocation state the surrounding run already built and pay no second script compilation.
    let runInProcess (root: string) (arguments: string list) : int =
        match parseInvocation (Array.ofList arguments) with
        | NoCommand -> usageExit ()
        | Rejected message -> reportArgumentError message
        | Invocation(_, command) ->
            SelfTest.configureCatalog ()
            runCommand root command

    let main (argv: string array) : int =
        CliDispatch.install runInProcess

        match parseInvocation argv with
        | NoCommand -> usageExit ()
        | Rejected message -> reportArgumentError message
        | Invocation(configFile, command) ->
            let root = Repo.repoRoot ()
            AnalyzerHost.beginInvocation configFile
            FixtureFamilies.reset ()
            SelfTest.configureCatalog ()
            runCommand root command
