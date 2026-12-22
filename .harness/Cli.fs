namespace Ghcp.Harness

module Cli =

    open System
    open System.IO

    /// A comma-separated option list, trimmed with empty entries dropped.
    let splitList (text: string) : string list =
        text.Split([| ',' |], StringSplitOptions.RemoveEmptyEntries ||| StringSplitOptions.TrimEntries)
        |> Array.toList

    type Command =
        | BuildCommand of configuration: string
        | RestoreCommand
        | TestCommand of filter: string option * aot: bool
        | TestEgressCommand of expectDenied: bool
        | PublishCommand of rid: string option
        | SmokeCommand of rid: string option * reusePublished: bool * json: string option option
        | MockCommand of arguments: string list
        | GateCommand of group: string option * json: string option option * reusePublished: bool
        | ListCommand of asJson: bool
        | GuardCommand of name: string * json: string option option
        | DeprecatedFieldGuardCommand of captures: string option * json: string option
        | DependencyBinariesCommand of directory: string option
        | MsalRuntimeFetchCommand of feed: string option
        | FormatCommand
        | HarnessCompileCommand
        | SecretsCommand
        | SelfTestCommand of filter: string option * filterPrefix: string option * json: string option option
        | ListExpectedSelfTestsCommand
        | WriteIrUnionsCommand
        | OracleRegenCommand
        | EvidenceClausesCommand of trxDirectory: string
        | VerifyEvidenceClausesCommand
        | TrxCountsCommand of trxDirectory: string * thresholdsPath: string * outputPath: string
        | CaptureTrxCountsCommand of trxDirectory: string * thresholdsPath: string
        | ScanHostCommand of json: string option
        | ScrapeBaselineCommand
        | ScanParityCommand of oldPath: string * newPath: string * reconciliation: string option * oldRoot: string option * json: string option
        | BenchMacroCommand of options: BenchMacro.BenchMacroOptions
        | BenchCompareCommand of before: string * after: string
        | BenchReportCommand of input: string option
        | BenchMicroCommand of filter: string option * job: string option
    let usage (writer: TextWriter) : unit =
        writer.WriteLine "Usage:"
        writer.WriteLine "  dotnet fsi build.fsx -- gate [--group build|guards|tests|all] [--json [<path>]] [--no-publish]"
        writer.WriteLine "  dotnet fsi build.fsx -- list [--json]"
        writer.WriteLine "  dotnet fsi build.fsx -- build [--configuration Release]"
        writer.WriteLine "  dotnet fsi build.fsx -- restore [--configfile <path>]"
        writer.WriteLine "  dotnet fsi build.fsx -- test [--aot] [--filter <expr>]"
        writer.WriteLine "  dotnet fsi build.fsx -- test-egress [--expect-denied]"
        writer.WriteLine "  dotnet fsi build.fsx -- publish [--rid <rid>]"
        writer.WriteLine "  dotnet fsi build.fsx -- smoke [--rid <rid>] [--no-publish] [--json [<path>]]"
        writer.WriteLine "  dotnet fsi build.fsx -- mock [mock options]"
        writer.WriteLine "  dotnet fsi build.fsx -- <guard>: loc-guard | naming-guard | platform-guard | slice-deps-guard |"
        writer.WriteLine "                          workflow-guard | filetype-guard | lockfile-guard | secret-log-guard | trust-guard"
        writer.WriteLine "                          these guards accept [--json [<path>]]"
        writer.WriteLine "  dotnet fsi build.fsx -- deprecated-field-guard [--captures <dir>] [--json <path>]"
        writer.WriteLine "  dotnet fsi build.fsx -- dependency-guard [--binaries [<dir>]]"
        writer.WriteLine "  dotnet fsi build.fsx -- msalruntime-fetch [--feed <url>]"
        writer.WriteLine "  dotnet fsi build.fsx -- scan-host [--json <path>] [--configfile <path>]"
        writer.WriteLine "  dotnet fsi build.fsx -- scrape-guard [--baseline | --json [<path>]]"
        writer.WriteLine "  dotnet fsi build.fsx -- scan-parity --old <json> --new <json> [--reconcile <json>] [--old-root <dir>] [--json <path>]"
        writer.WriteLine "  dotnet fsi build.fsx -- format | harness-compile | secrets | self-test [--filter <case> | --filter-prefix <prefix>] [--json [<path>]]"
        writer.WriteLine "  dotnet fsi build.fsx -- self-test --list-expected | source-literal-guard [--write-unions]"
        writer.WriteLine "  dotnet fsi build.fsx -- oracle-regen --check | evidence-clauses (--trx <dir> | --verify)"
        writer.WriteLine "  dotnet fsi build.fsx -- trx-counts --trx <dir> --thresholds <path> --out <path>"
        writer.WriteLine "  dotnet fsi build.fsx -- trx-counts --capture --trx <dir> --thresholds <path> (tier-1 CI only)"
        writer.WriteLine "  dotnet fsi build.fsx -- bench macro [--scenario S1] [--target ghcp,direct] [--concurrency 1] [--requests N] [--warmup N] [--repetitions N] [--no-publish]"
        writer.WriteLine "  dotnet fsi build.fsx -- bench micro [--filter <glob>] [--job dry|short|default]"
        writer.WriteLine "  dotnet fsi build.fsx -- bench compare <before.json> <after.json>"
        writer.WriteLine "  dotnet fsi build.fsx -- bench report [--input <file>]"
    let private validateRid (rid: string option) : Result<string, string> =
        let host = Host.hostRuntimeIdentifier ()

        match rid with
        | None -> Ok host
        | Some value ->
            if value = host then
                Ok value
            else
                Error(sprintf "--rid %s does not match the host RID %s; NativeAOT does not cross-compile" value host)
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
        let rec options group json reuse = function
            | ("--group" | "-g") :: value :: tail -> options (Some value) json reuse tail
            | ["--group"] | ["-g"] -> Error "missing value for --group"
            | "--no-publish" :: tail -> options group json true tail
            | "--json" :: _ when Option.isSome json -> Error "--json may only appear once"
            | "--json" :: ("--group" | "-g" | "--no-publish") :: _ as args -> options group (Some None) reuse args.Tail
            | "--json" :: value :: tail when not (String.IsNullOrWhiteSpace value) -> options group (Some(Some value)) reuse tail
            | ["--json"] -> options group (Some None) reuse []
            | unknown :: _ -> Error("unknown option: " + unknown)
            | [] -> Ok(GateCommand(group, json, reuse))
        options None None false arguments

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
        parseOptions [ [ "--trx" ], true; [ "--thresholds" ], true; [ "--out" ], true; [ "--capture" ], false ] arguments
        |> Result.bind (fun values ->
            match find "--trx" values, find "--thresholds" values, find "--out" values, flag "--capture" values with
            | Some directory, Some thresholds, Some output, false -> Ok(TrxCountsCommand(directory, thresholds, output))
            | Some directory, Some thresholds, None, true -> Ok(CaptureTrxCountsCommand(directory, thresholds))
            | _ -> Error "trx-counts requires --trx <dir>, --thresholds <path> and either --out <path> or --capture")

    let private parseBenchMacro (arguments: string list) : Result<Command, string> =
        let specs =
            [ [ "--scenario" ], true
              [ "--target" ], true
              [ "--concurrency" ], true
              [ "--requests" ], true
              [ "--warmup" ], true
              [ "--repetitions" ], true
              [ "--no-publish" ], false ]

        match parseOptions specs arguments with
        | Error message -> Error message
        | Ok values ->
            match
                number parsePositive "--concurrency" 1 values,
                number parsePositive "--requests" 10000 values,
                number parseNonNegative "--warmup" 1000 values,
                number parsePositive "--repetitions" 3 values
            with
            | Ok concurrency, Ok requests, Ok warmup, Ok repetitions ->
                let targets =
                    match find "--target" values with
                    | None -> [ "ghcp"; "direct" ]
                    | Some text ->
                        text.Split(',')
                        |> Array.map (fun item -> item.Trim())
                        |> Array.filter (fun item -> item <> "")
                        |> Array.toList

                Ok(
                    BenchMacroCommand
                        { Scenario = Option.defaultValue "S1" (find "--scenario" values)
                          Targets = targets
                          Concurrency = concurrency
                          Requests = requests
                          Warmup = warmup
                          Repetitions = repetitions
                          SkipPublish = flag "--no-publish" values }
                )
            | Error message, _, _, _ -> Error message
            | _, Error message, _, _ -> Error message
            | _, _, Error message, _ -> Error message
            | _, _, _, Error message -> Error message

    let private parseBench (arguments: string list) : Result<Command, string> =
        match arguments with
        | "macro" :: tail -> parseBenchMacro tail
        | "micro" :: tail ->
            match parseOptions [ [ "--filter" ], true; [ "--job" ], true ] tail with
            | Error message -> Error message
            | Ok values ->
                match find "--job" values with
                | Some job when not (List.contains job [ "dry"; "short"; "default" ]) ->
                    Error(sprintf "invalid --job: %s (expected dry, short or default)" job)
                | _ -> Ok(BenchMicroCommand(find "--filter" values, find "--job" values))
        | "compare" :: tail ->
            match tail with
            | [ before; after ] -> Ok(BenchCompareCommand(before, after))
            | _ -> Error "bench compare expects exactly two result files: <before.json> <after.json>"
        | "report" :: tail ->
            match parseOptions [ ([ "--input" ], true) ] tail with
            | Error message -> Error message
            | Ok values -> Ok(BenchReportCommand(find "--input" values))
        | other :: _ -> Error("bench expects macro, micro, compare or report, got " + other)
        | [] -> Error "bench expects macro, micro, compare or report"

    let private reportFindings (label: string) (lines: string list) : int =
        for line in lines do
            Console.Out.WriteLine("  " + line)

        if lines.IsEmpty then
            Console.Out.WriteLine(label + ": PASS")
            0
        else
            Console.Out.WriteLine(label + ": FAIL")
            1

    let private runJitTests (root: string) (testFilter: string option) : int =
        let captureRun = MockCaptures.createRun root

        let suites =
            [ "codec", "tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj"
              "host", "tests/Ghcp.HostTests/Ghcp.HostTests.csproj" ]
        let egressRoot = Path.Combine(root, "artifacts", "test-egress", "cli", Guid.NewGuid().ToString("N"))

        let results =
            suites
            |> List.map (fun (name, project) ->
                let directory = Path.Combine(egressRoot, name)
                let captureDirectory = MockCaptures.suiteDirectory captureRun project
                let result = DotNet.test root project testFilter directory captureDirectory
                name, directory, result, FilterOutcome.suite testFilter result)

        match testFilter with
        | Some value when results |> List.forall (fun (_, _, _, outcome) -> outcome = FilterOutcome.SuiteUnmatched) ->
            for name, _, _, _ in results do
                Console.Error.WriteLine(sprintf "%s: no tests matched the filter" name)
            FilterOutcome.unmatched value
        | _ ->
            let mutable passed = true

            for name, directory, result, outcome in results do
                if outcome = FilterOutcome.SuiteUnmatched then
                    Console.Out.WriteLine(sprintf "%s: no tests matched the filter" name)
                else
                    match TestEgress.checkSuiteReport directory with
                    | Ok detail -> Console.Out.WriteLine(sprintf "%s: %s (%s)" name (DotNet.testCounts result) detail)
                    | Error message ->
                        passed <- false
                        Console.Out.WriteLine(sprintf "%s: %s; %s" name (DotNet.testCounts result) message)
                        if outcome = FilterOutcome.SuitePassed then Console.Error.WriteLine(sprintf "%s egress: %s" name message)

                    if outcome = FilterOutcome.SuiteFailed then
                        passed <- false
                        for line in Output.failLines (Output.combined result.Stdout result.Stderr) do
                            Console.Error.WriteLine(line)

            if passed then 0 else 1
    let private runTests (root: string) (testFilter: string option) (aot: bool) : int =
        if not aot then
            runJitTests root testFilter
        elif testFilter.IsSome then
            Console.Error.WriteLine("error: test --aot does not support --filter")
            2
        else
            let captureRun = MockCaptures.createRun root
            let outcome = AotTests.run root (Host.hostRuntimeIdentifier ()) captureRun
            Console.Out.WriteLine(outcome.Detail)

            for line in outcome.Lines do
                Console.Error.WriteLine(line)

            if outcome.Passed then 0 else 1

    let private runTestEgress (root: string) (expectDenied: bool) : int =
        let outcome = TestEgress.run root (Host.hostRuntimeIdentifier ()) (expectDenied || TestEgress.isDeniedMode ())

        for line in outcome.Lines do
            Console.Out.WriteLine(line)

        Console.Out.WriteLine(
            (if outcome.Passed then "TEST-EGRESS: PASS (" else "TEST-EGRESS: FAIL (") + outcome.Detail + ")"
        )

        if outcome.Passed then 0 else 1

    let private runPublish (root: string) (rid: string option) : int =
        match validateRid rid with
        | Error message ->
            Console.Error.WriteLine("error: " + message)
            2
        | Ok resolvedRid ->
            try
                let artifacts = Publish.publishProjects root resolvedRid Publish.allProjects

                for artifact in artifacts do
                    Console.Out.WriteLine(
                        sprintf
                            "%s: %.2f MB, %d IL warnings"
                            (Path.GetFileName artifact.Executable)
                            (Publish.megabytes artifact.Bytes)
                            artifact.IlWarnings
                    )

                let ghcp = artifacts |> List.find (fun artifact -> artifact.Project = "src/Ghcp/Ghcp.csproj")
                let versionExit = Publish.versionExitCode ghcp.Executable
                Console.Out.WriteLine(sprintf "ghcp --version: exit %d" versionExit)
                Console.Out.WriteLine(sprintf "ui embedded: %b" (Publish.uiEmbedded root))
                if versionExit = 0 then 0 else 1
            with ex ->
                Console.Error.WriteLine("publish failed: " + ex.Message)
                1

    let private runSmoke (root: string) (rid: string option) (reusePublished: bool) json : int =
        match validateRid rid with
        | Error message ->
            Console.Error.WriteLine("error: " + message)
            2
        | Ok resolvedRid ->
            try
                let captureRun = MockCaptures.createRun root
                let cases = Smoke.run root resolvedRid reusePublished (MockCaptures.smokeDirectory captureRun)

                match json with
                | Some path -> GuardRegistry.writeJson root path (SmokeSupport.formatJson cases)
                | None ->
                    for case in cases do
                        Console.Out.WriteLine(
                            sprintf "%s %s (%s)" (if case.Passed then "PASS" else "FAIL") case.Name case.Detail
                        )

                    if cases |> List.forall (fun case -> case.Passed) then
                        Console.Out.WriteLine(sprintf "SMOKE: PASS (%d checks)" cases.Length)
                    else
                        Console.Out.WriteLine("SMOKE: FAIL")

                if cases |> List.forall (fun case -> case.Passed) then 0 else 1
            with ex ->
                Console.Error.WriteLine("smoke failed: " + ex.Message)
                1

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

    let private runFormat (root: string) : int =
        let result = DotNet.format root

        if result.ExitCode = 0 then
            Console.Out.WriteLine("FORMAT: PASS")
            0
        else
            for line in Output.failLines (Output.combined result.Stdout result.Stderr) do
                Console.Error.WriteLine(line)

            Console.Out.WriteLine("FORMAT: FAIL")
            1

    let private runHarnessCompile (root: string) : int =
        match HarnessCompile.run root with
        | HarnessCompile.Compiled detail ->
            Console.Out.WriteLine("HARNESS-COMPILE: PASS (" + detail + ")")
            0
        | HarnessCompile.Failed(detail, lines) ->
            for line in lines do
                Console.Error.WriteLine(line)

            Console.Out.WriteLine("HARNESS-COMPILE: FAIL (" + detail + ")")
            1

    let private runSecrets (root: string) : int =
        let outcome = Secrets.run root

        if not outcome.Available then
            if HarnessCompile.isCi () then
                Console.Error.WriteLine("SECRETS: FAIL (gitleaks is not installed and CI=true requires it)")
                1
            else
                Console.Out.WriteLine("SECRETS: SKIP (gitleaks is not installed)")
                0
        else
            for line in outcome.Lines do
                Console.Out.WriteLine("  " + line)

            if outcome.ExitCode = 0 then
                Console.Out.WriteLine("SECRETS: PASS")
                0
            else
                Console.Out.WriteLine(sprintf "SECRETS: FAIL (gitleaks exited %d)" outcome.ExitCode)
                1

    let private runBenchCompare (before: string) (after: string) : int =
        try
            let outcome = BenchCompare.run before after

            for line in outcome.Lines do
                Console.Out.WriteLine(line)

            if outcome.Regression then 1 else 0
        with ex ->
            Console.Error.WriteLine("bench compare failed: " + ex.Message)
            2

    let private runScanHost (root: string) (jsonPath: string option) : int =
        let findings, host = AnalyzerHost.scanHost root

        match jsonPath with
        | Some path ->
            let fullPath = if Path.IsPathRooted path then path else Path.Combine(root, path)
            Directory.CreateDirectory(Repo.parentDirectory fullPath) |> ignore

            let json =
                use stream = new MemoryStream()

                do
                    use writer = new System.Text.Json.Utf8JsonWriter(stream)
                    writer.WriteStartObject()
                    writer.WriteNumber("schema", 1)
                    writer.WriteString("rid", Host.hostRuntimeIdentifier ())
                    writer.WriteStartObject("host")
                    writer.WriteString("roslyn", host.Roslyn)
                    writer.WriteString("roslynPath", host.RoslynPath)
                    writer.WriteString("roslynCSharp", host.RoslynCSharp)
                    writer.WriteString("roslynCSharpPath", host.RoslynCSharpPath)
                    writer.WriteString("fcs", host.Fcs)
                    writer.WriteString("fcsPath", host.FcsPath)
                    writer.WriteString("sdk", host.Sdk)
                    writer.WriteString("runtimeDir", host.RuntimeDir)
                    writer.WriteEndObject()
                    writer.WriteStartArray("findings")
                    for finding in findings do
                        HostJson.writeFinding writer finding.Rule finding.Path finding.Line finding.Message

                    writer.WriteEndArray()
                    writer.WriteEndObject()

                System.Text.Encoding.UTF8.GetString(stream.ToArray())

            File.WriteAllText(fullPath, json)
        | None -> ()

        for finding in findings do
            Console.Out.WriteLine(sprintf "%s %s:%d %s" finding.Rule finding.Path finding.Line finding.Message)

        if findings.IsEmpty then
            Console.Out.WriteLine("SCAN-HOST: PASS")
            0
        else
            Console.Out.WriteLine("SCAN-HOST: FAIL")
            1

    let private runBenchReport (root: string) (input: string option) : int =
        try
            let path = BenchReport.write root (input |> Option.toList)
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
        | GateCommand(group, json, reusePublished) ->
            Gate.runWithOptions root (Host.hostRuntimeIdentifier ()) group json reusePublished (SelfTest.runGuards root splitList)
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
        | TestCommand(testFilter, aot) -> runTests root testFilter aot
        | TestEgressCommand expectDenied -> runTestEgress root expectDenied
        | PublishCommand rid -> runPublish root rid
        | SmokeCommand(rid, reusePublished, json) -> runSmoke root rid reusePublished json
        | MockCommand arguments -> runMock root arguments
        | GuardCommand(name, json) ->
            let findings, summary = GuardRegistry.evaluate root name
            match json with
            | Some path ->
                GuardRegistry.writeJson root path (GuardRegistry.formatJson findings)
                if findings.IsEmpty then 0 else 1
            | None ->
                let code = findings |> List.map GuardRegistry.format |> reportFindings (name.ToUpperInvariant ())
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
                    |> reportFindings "DEPRECATED-FIELD-GUARD"

                Console.Out.WriteLine(sprintf "  %d expected-upstream files" scan.Files)
                code
            | Some directory ->
                let scan = DeprecatedFieldGuard.scanCaptures (Path.GetFullPath(directory, root))
                writeJson scan.Files scan.Findings
                let code =
                    scan.Findings
                    |> List.map DeprecatedFieldGuard.format
                    |> reportFindings "DEPRECATED-FIELD-GUARD (captures)"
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
                |> reportFindings "DEPENDENCY-GUARD (binaries)"
        | MsalRuntimeFetchCommand feed ->
            try
                NativeInteropFetch.run root feed
                0
            with ex ->
                Console.Error.WriteLine("msalruntime-fetch: " + ex.Message)
                1
        | FormatCommand -> runFormat root
        | HarnessCompileCommand -> runHarnessCompile root
        | SecretsCommand -> runSecrets root
        | SelfTestCommand(filter, filterPrefix, jsonPath) ->
            let results = SelfTest.runFiltered root splitList filter filterPrefix

            jsonPath |> Option.iter (fun path -> GuardRegistry.writeJson root path (SelfTest.formatJson results))

            let failed = results |> List.filter (fun result -> not result.Passed && not result.NotRun) |> List.length
            let notRun = results |> List.filter (fun result -> result.NotRun) |> List.length
            let selectedFilter = filter |> Option.orElse filterPrefix
            match jsonPath, selectedFilter with
            | Some None, _ -> if failed > 0 || results.IsEmpty then 1 else 0
            | _, Some value when results.IsEmpty -> FilterOutcome.unmatched value
            | _ ->
                for result in results do
                    Console.Out.WriteLine(
                        sprintf "%s %s (%s)" (SelfTest.status result) result.Case result.Detail
                    )

                if notRun > 0 then
                    Console.Out.WriteLine(sprintf "  %d case(s) not run" notRun)

                Console.Out.WriteLine(
                    if failed = 0 then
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
            |> reportFindings "SOURCE-LITERAL-GUARD (IR unions)"
        | OracleRegenCommand -> OracleRegen.run root [| "--check" |]
        | EvidenceClausesCommand directory -> EvidenceClauses.run root directory
        | VerifyEvidenceClausesCommand -> EvidenceClauses.verify root
        | TrxCountsCommand(directory, thresholds, output) -> TrxCounters.run root directory thresholds output
        | CaptureTrxCountsCommand(directory, thresholds) -> TrxCounters.capture root directory thresholds TestEgress.checkSuiteReport
        | ScanHostCommand jsonPath -> runScanHost root jsonPath
        | ScrapeBaselineCommand -> AnalyzerHost.scrapeBaseline root
        | ScanParityCommand(oldPath, newPath, reconciliation, oldRoot, jsonPath) ->
            ScanParity.run Console.Out Console.Error root oldPath newPath reconciliation oldRoot jsonPath
        | BenchMacroCommand options ->
            try
                let outcome = BenchMacro.run root options

                for line in outcome.Lines do
                    Console.Out.WriteLine(line)

                Console.Out.WriteLine(if outcome.Passed then "BENCH: PASS" else "BENCH: FAIL")
                if outcome.Passed then 0 else 1
            with ex ->
                Console.Error.WriteLine("bench macro failed: " + ex.Message)
                1
        | BenchCompareCommand(before, after) -> runBenchCompare before after
        | BenchReportCommand input -> runBenchReport root input
        | BenchMicroCommand(filter, job) -> BenchMicro.run root filter job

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
            usage Console.Error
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
            usage Console.Error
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
                | "source-literal-guard" when rest = [ "--write-unions" ] -> Ok WriteIrUnionsCommand
                | "oracle-regen" when rest = [ "--check" ] -> Ok OracleRegenCommand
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
