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
        | TestCommand of filter: string option * aot: bool
        | TestEgressCommand of expectDenied: bool
        | PublishCommand of rid: string option
        | SmokeCommand of rid: string option * reusePublished: bool
        | MockCommand of arguments: string list
        | GateCommand of group: string option * asJson: bool * reusePublished: bool
        | ListCommand of asJson: bool
        | GuardCommand of name: string
        | DependencyBinariesCommand of directory: string option
        | FormatCommand
        | HarnessCompileCommand
        | SecretsCommand
        | SelfTestCommand of filter: string option * json: string option
        | ScanHostCommand of json: string option
        | ScrapeGuardCommand of baseline: bool * asJson: bool
        | ScanParityCommand of oldPath: string * newPath: string
        | BenchMacroCommand of options: BenchMacro.BenchMacroOptions
        | BenchCompareCommand of before: string * after: string
        | BenchReportCommand of input: string option
        | BenchMicroCommand of filter: string option * job: string option
    let usage (writer: TextWriter) : unit =
        writer.WriteLine "Usage:"
        writer.WriteLine "  dotnet fsi build.fsx -- gate [--group build|guards|tests|all] [--json] [--no-publish]"
        writer.WriteLine "  dotnet fsi build.fsx -- list [--json]"
        writer.WriteLine "  dotnet fsi build.fsx -- build [--configuration Release]"
        writer.WriteLine "  dotnet fsi build.fsx -- test [--aot] [--filter <expr>]"
        writer.WriteLine "  dotnet fsi build.fsx -- test-egress [--expect-denied]"
        writer.WriteLine "  dotnet fsi build.fsx -- publish [--rid <rid>]"
        writer.WriteLine "  dotnet fsi build.fsx -- smoke [--rid <rid>] [--no-publish]"
        writer.WriteLine "  dotnet fsi build.fsx -- mock [mock options]"
        writer.WriteLine "  dotnet fsi build.fsx -- <guard>: loc-guard | naming-guard | platform-guard | slice-deps-guard |"
        writer.WriteLine "                          workflow-guard | filetype-guard | lockfile-guard | secret-log-guard | trust-guard"
        writer.WriteLine "  dotnet fsi build.fsx -- dependency-guard [--binaries [<dir>]]"
        writer.WriteLine "  dotnet fsi build.fsx -- scan-host [--json <path>]"
        writer.WriteLine "  dotnet fsi build.fsx -- scrape-guard [--baseline] [--json]"
        writer.WriteLine "  dotnet fsi build.fsx -- scan-parity --old <json> --new <json>"
        writer.WriteLine "  dotnet fsi build.fsx -- format | harness-compile | secrets | self-test [--filter <case>]"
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
        match parseOptions [ [ "--group"; "-g" ], true; [ "--json" ], false; [ "--no-publish" ], false ] arguments with
        | Error message -> Error message
        | Ok values -> Ok(GateCommand(find "--group" values, flag "--json" values, flag "--no-publish" values))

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
        match parseOptions [ [ "--rid" ], true; [ "--no-publish" ], false ] arguments with
        | Error message -> Error message
        | Ok values -> Ok(SmokeCommand(find "--rid" values, flag "--no-publish" values))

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
        let suites =
            [ "codec", "tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj"
              "host", "tests/Ghcp.HostTests/Ghcp.HostTests.csproj" ]

        let results =
            suites
            |> List.map (fun (name, project) ->
                let directory = Path.Combine(root, "artifacts", "test-egress", "cli", name)
                name, DotNet.test root project testFilter directory, TestEgress.checkSuiteReport directory)

        let acceptable (result: Proc.ProcessResult) =
            result.ExitCode = 0 || result.ExitCode = 8

        let describe (result: Proc.ProcessResult, egress: Result<string, string>) =
            if result.ExitCode = 8 then
                "no tests matched the filter"
            else
                match egress with
                | Ok detail -> sprintf "%s (%s)" (DotNet.testCounts result) detail
                | Error message -> sprintf "%s; %s" (DotNet.testCounts result) message

        for name, result, egress in results do
            Console.Out.WriteLine(sprintf "%s: %s" name (describe (result, egress)))

            if not (acceptable result) then
                for line in Output.failLines (Output.combined result.Stdout result.Stderr) do
                    Console.Error.WriteLine(line)
            elif result.ExitCode <> 8 then
                match egress with
                | Ok _ -> ()
                | Error message -> Console.Error.WriteLine(sprintf "%s egress: %s" name message)

        let passed =
            results
            |> List.forall (fun (_, result, egress) ->
                result.ExitCode = 0
                && (match egress with Ok _ -> true | Error _ -> false))

        let allUnmatched =
            testFilter.IsSome
            && results
               |> List.forall (fun (_, result, _) -> result.ExitCode = 8)

        if allUnmatched then
            Console.Out.WriteLine(FilterOutcome.line (Option.defaultValue "" testFilter))
            1
        else
            let mixedPassed =
                results
                |> List.forall (fun (_, result, egress) ->
                    (result.ExitCode = 0
                     && (match egress with Ok _ -> true | Error _ -> false))
                    || result.ExitCode = 8)

            if passed || mixedPassed then 0 else 1
    let private runTests (root: string) (testFilter: string option) (aot: bool) : int =
        if not aot then
            runJitTests root testFilter
        elif testFilter.IsSome then
            Console.Error.WriteLine("error: test --aot does not support --filter")
            2
        else
            let outcome = AotTests.run root (Host.hostRuntimeIdentifier ())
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

    let private runSmoke (root: string) (rid: string option) (reusePublished: bool) : int =
        match validateRid rid with
        | Error message ->
            Console.Error.WriteLine("error: " + message)
            2
        | Ok resolvedRid ->
            try
                let cases = Smoke.run root resolvedRid reusePublished

                for case in cases do
                    Console.Out.WriteLine(
                        sprintf "%s %s (%s)" (if case.Passed then "PASS" else "FAIL") case.Name case.Detail
                    )

                if cases |> List.forall (fun case -> case.Passed) then
                    Console.Out.WriteLine(sprintf "SMOKE: PASS (%d checks)" cases.Length)
                    0
                else
                    Console.Out.WriteLine("SMOKE: FAIL")
                    1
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

    let private writeSelfTestJson (path: string) (results: SelfTest.SelfTestResult list) : unit =
        let json =
            use stream = new MemoryStream()

            do
                use writer = new System.Text.Json.Utf8JsonWriter(stream)
                writer.WriteStartObject()
                writer.WriteNumber("schema", 1)
                writer.WriteStartArray("cases")

                for result in results do
                    writer.WriteStartObject()
                    writer.WriteString("name", result.Case)
                    writer.WriteBoolean("passed", result.Passed)
                    writer.WriteString("rule", "")
                    writer.WriteString("detail", result.Detail)
                    writer.WriteEndObject()

                writer.WriteEndArray()
                writer.WriteEndObject()

            System.Text.Encoding.UTF8.GetString(stream.ToArray())

        let fullPath = if Path.IsPathRooted path then path else Path.GetFullPath(path)
        Directory.CreateDirectory(Repo.parentDirectory fullPath) |> ignore
        File.WriteAllText(fullPath, json)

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
                    writer.WriteString("fcs", host.Fcs)
                    writer.WriteString("fcsPath", host.FcsPath)
                    writer.WriteString("sdk", host.Sdk)
                    writer.WriteString("runtimeDir", host.RuntimeDir)
                    writer.WriteEndObject()
                    writer.WriteStartArray("findings")

                    for finding in findings do
                        writer.WriteStartObject()
                        writer.WriteString("rule", finding.Rule)
                        writer.WriteString("path", finding.Path)
                        writer.WriteNumber("line", finding.Line)
                        writer.WriteString("message", finding.Message)
                        writer.WriteEndObject()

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

    let private runScanParity (root: string) (oldPath: string) (newPath: string) : int =
        let resolve (path: string) = if Path.IsPathRooted path then path else Path.Combine(root, path)

        let readFindings (path: string) =
            use document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(resolve path))
            let rootElement : System.Text.Json.JsonElement = document.RootElement
            let mutable wrong = None

            let findings =
                match rootElement.TryGetProperty "findings" with
                | true, value when value.ValueKind = System.Text.Json.JsonValueKind.Array ->
                    [ for (item: System.Text.Json.JsonElement) in value.EnumerateArray() do
                          let text (name: string) =
                              match item.TryGetProperty(name) with
                              | true, p when p.ValueKind = System.Text.Json.JsonValueKind.String -> p.GetString()
                              | _ -> ""

                          let line =
                              match item.TryGetProperty("line") with
                              | true, p when p.ValueKind = System.Text.Json.JsonValueKind.Number ->
                                  match p.TryGetInt32() with
                                  | true, v -> v
                                  | _ -> 0
                              | _ -> 0

                          yield (text "rule", text "path", line) ]
                | _ ->
                    wrong <- Some "missing findings array"
                    []

            findings, wrong

        let oldFindings, oldError = readFindings oldPath
        let newFindings, newError = readFindings newPath

        let multiset (items: (string * string * int) list) =
            items |> List.countBy id |> Map.ofList

        match oldError, newError with
        | Some message, _ ->
            Console.Error.WriteLine("scan-parity old: " + message)
            2
        | _, Some message ->
            Console.Error.WriteLine("scan-parity new: " + message)
            2
        | None, None ->
            let oldCounts = multiset oldFindings
            let newCounts = multiset newFindings
            let missing = ResizeArray<string>()

            for KeyValue(key, count) in oldCounts do
                let found = newCounts.TryFind key |> Option.defaultValue 0

                if found < count then
                    let rule, path, line = key
                    missing.Add(sprintf "%s %s:%d" rule path line)

            for item in missing do
                Console.Out.WriteLine("missing: " + item)

            if missing.Count = 0 then
                Console.Out.WriteLine("SCAN-PARITY: PASS")
                0
            else
                Console.Out.WriteLine("SCAN-PARITY: FAIL")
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
        | GateCommand(group, asJson, reusePublished) ->
            Gate.runWithOptions root (Host.hostRuntimeIdentifier ()) group asJson reusePublished
        | BuildCommand configuration ->
            let result = DotNet.build root configuration

            if result.ExitCode = 0 then
                Console.Out.WriteLine(sprintf "build: PASS (%s)" configuration)
                0
            else
                for line in Output.failLines (Output.combined result.Stdout result.Stderr) do
                    Console.Error.WriteLine(line)

                1
        | TestCommand(testFilter, aot) -> runTests root testFilter aot
        | TestEgressCommand expectDenied -> runTestEgress root expectDenied
        | PublishCommand rid -> runPublish root rid
        | SmokeCommand(rid, reusePublished) -> runSmoke root rid reusePublished
        | MockCommand arguments -> runMock root arguments
        | GuardCommand name ->
            let findings = GuardRegistry.scan root name
            let summary = GuardRegistry.summary root name
            let code = findings |> List.map GuardRegistry.format |> reportFindings (name.ToUpperInvariant ())
            if summary <> "" then Console.Out.WriteLine("  " + summary)
            code
        | DependencyBinariesCommand directory ->
            let path = directory |> Option.map (fun value -> Path.GetFullPath(value, root))
                                 |> Option.defaultValue (Publish.outputDirectory root (Host.hostRuntimeIdentifier ()))
            if not (Directory.Exists path) then
                Console.Error.WriteLine("dependency-guard: publish directory does not exist: " + path)
                1
            else
                DependencyGuard.binaryFindings path
                |> List.map (fun finding -> sprintf "%s %s: %s" finding.Rule finding.Path finding.Message)
                |> reportFindings "DEPENDENCY-GUARD (binaries)"
        | FormatCommand -> runFormat root
        | HarnessCompileCommand -> runHarnessCompile root
        | SecretsCommand -> runSecrets root
        | SelfTestCommand(filter, jsonPath) ->
            let all = SelfTest.run root

            let results =
                match filter with
                | Some value -> all |> List.filter (fun result -> result.Case = value)
                | None -> all

            match jsonPath with
            | Some path -> writeSelfTestJson path results
            | None -> ()

            if filter.IsSome && FilterOutcome.exitFor results.Length filter = Some 1 then
                Console.Out.WriteLine(FilterOutcome.line (Option.defaultValue "" filter))
                1
            else

                for result in results do
                    Console.Out.WriteLine(
                        sprintf "%s %s (%s)" (if result.Passed then "PASS" else "FAIL") result.Case result.Detail
                    )

                let failed = results |> List.filter (fun result -> not result.Passed) |> List.length

                Console.Out.WriteLine(
                    if failed = 0 then
                        sprintf "SELF-TEST: PASS (%d cases)" results.Length
                    else
                        "SELF-TEST: FAIL"
                )

                if failed = 0 then 0 else 1
        | ScanHostCommand jsonPath -> runScanHost root jsonPath
        | ScrapeGuardCommand(baseline, asJson) ->
            if baseline then
                AnalyzerHost.scrapeBaseline root
            else
                let findings = AnalyzerHost.scan root "scrape-guard"

                if asJson then
                    let json =
                        use stream = new MemoryStream()

                        do
                            use writer = new System.Text.Json.Utf8JsonWriter(stream)
                            writer.WriteStartObject()
                            writer.WriteNumber("schema", 1)
                            writer.WriteStartArray("findings")

                            for finding in findings do
                                writer.WriteStartObject()
                                writer.WriteString("rule", finding.Rule)
                                writer.WriteString("path", finding.Path)
                                writer.WriteNumber("line", finding.Line)
                                writer.WriteString("message", finding.Message)
                                writer.WriteEndObject()

                            writer.WriteEndArray()
                            writer.WriteEndObject()

                        System.Text.Encoding.UTF8.GetString(stream.ToArray())

                    Console.Out.WriteLine(json)
                else
                    for finding in findings do
                        Console.Out.WriteLine(sprintf "%s %s:%d %s" finding.Rule finding.Path finding.Line finding.Message)

                if findings.IsEmpty then
                    Console.Out.WriteLine("SCRAPE-GUARD: PASS")
                    0
                else
                    Console.Out.WriteLine("SCRAPE-GUARD: FAIL")
                    1
        | ScanParityCommand(oldPath, newPath) -> runScanParity root oldPath newPath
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
            if argv.Length > 0 && argv.[0].EndsWith(".fsx", StringComparison.OrdinalIgnoreCase) then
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

        if arguments.Length = 0 then
            usage Console.Error
            2
        else
            let name = arguments.[0].ToLowerInvariant()
            let rest = arguments.[1..] |> Array.toList

            let guardCommand guard =
                if rest.IsEmpty then
                    Ok(GuardCommand guard)
                else
                    Error("unknown option: " + rest.Head)

            let parsed =
                match name with
                | "list" -> parseList rest
                | "gate" -> parseGate rest
                | "build" -> parseBuild rest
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
                | "self-test" ->
                    match parseOptions [ [ "--filter" ], true; [ "--json" ], true ] rest with
                    | Error message -> Error message
                    | Ok values -> Ok(SelfTestCommand(find "--filter" values, find "--json" values))
                | "scan-host" ->
                    match parseOptions [ ([ "--json" ], true) ] rest with
                    | Error message -> Error message
                    | Ok values -> Ok(ScanHostCommand(find "--json" values))
                | "scrape-guard" ->
                    match parseOptions [ [ "--baseline" ], false; [ "--json" ], false ] rest with
                    | Error message -> Error message
                    | Ok values -> Ok(ScrapeGuardCommand(flag "--baseline" values, flag "--json" values))
                | "scan-parity" ->
                    match parseOptions [ [ "--old" ], true; [ "--new" ], true ] rest with
                    | Error message -> Error message
                    | Ok values ->
                        match find "--old" values, find "--new" values with
                        | Some oldPath, Some newPath -> Ok(ScanParityCommand(oldPath, newPath))
                        | _ -> Error "scan-parity requires --old <json> and --new <json>"
                | "dependency-guard" ->
                    match rest with
                    | [ "--binaries" ] -> Ok(DependencyBinariesCommand None)
                    | [ "--binaries"; directory ] -> Ok(DependencyBinariesCommand(Some directory))
                    | _ -> guardCommand name
                | guard when List.contains guard GuardRegistry.names -> guardCommand guard
                | "bench" -> parseBench rest
                | _ -> Error("unknown command: " + name)

            match parsed with
            | Error message -> fail message
            | Ok command -> runCommand root command
