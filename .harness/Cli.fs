namespace Ghcp.Harness

module Cli =

    open System
    open System.IO

    type Command =
        | BuildCommand of configuration: string
        | TestCommand of filter: string option
        | PublishCommand of rid: string option
        | SmokeCommand of rid: string option
        | MockCommand of arguments: string list
        | GateCommand of group: string option * asJson: bool
        | ListCommand of asJson: bool
        | LocGuardCommand
        | NamingGuardCommand
        | SelfTestCommand
        | BenchMacroCommand of options: BenchMacro.BenchMacroOptions

    let usage (writer: TextWriter) : unit =
        writer.WriteLine "Usage:"
        writer.WriteLine "  dotnet fsi build.fsx -- gate [--group build|guards|tests|all] [--json]"
        writer.WriteLine "  dotnet fsi build.fsx -- list [--json]"
        writer.WriteLine "  dotnet fsi build.fsx -- build [--configuration Release]"
        writer.WriteLine "  dotnet fsi build.fsx -- test [--filter <expr>]"
        writer.WriteLine "  dotnet fsi build.fsx -- publish [--rid <rid>]"
        writer.WriteLine "  dotnet fsi build.fsx -- smoke [--rid <rid>]"
        writer.WriteLine "  dotnet fsi build.fsx -- mock [mock options]"
        writer.WriteLine "  dotnet fsi build.fsx -- loc-guard | naming-guard | self-test"
        writer.WriteLine "  dotnet fsi build.fsx -- bench macro [--scenario S1] [--target ghcp,direct] [--concurrency 1] [--requests N] [--warmup N] [--no-publish]"

    let private validateRid (rid: string option) : Result<string, string> =
        let host = Host.hostRuntimeIdentifier ()

        match rid with
        | None -> Ok host
        | Some value ->
            if value = host then
                Ok value
            else
                Error(sprintf "--rid %s does not match the host RID %s; NativeAOT does not cross-compile" value host)

    let private parseList (arguments: string list) : Result<Command, string> =
        match arguments with
        | [] -> Ok(ListCommand false)
        | [ "--json" ] -> Ok(ListCommand true)
        | value :: _ -> Error("unknown option: " + value)

    let private parseGate (arguments: string list) : Result<Command, string> =
        let mutable group = None
        let mutable asJson = false
        let mutable rest = arguments
        let mutable problem = None

        while problem.IsNone && not rest.IsEmpty do
            match rest with
            | "--json" :: tail ->
                asJson <- true
                rest <- tail
            | ("--group" | "-g") :: value :: tail ->
                group <- Some value
                rest <- tail
            | value :: _ ->
                problem <- Some("unknown option: " + value)
                rest <- []
            | [] -> ()

        match problem with
        | Some message -> Error message
        | None ->
            match group with
            | Some name when not (List.contains name Gate.groups) ->
                Error(sprintf "unknown group: %s (expected one of: %s)" name (String.concat ", " Gate.groups))
            | _ -> Ok(GateCommand(group, asJson))

    let private parseBuild (arguments: string list) : Result<Command, string> =
        let mutable configuration = "Release"
        let mutable rest = arguments
        let mutable problem = None

        while problem.IsNone && not rest.IsEmpty do
            match rest with
            | ("--configuration" | "-c") :: value :: tail ->
                configuration <- value
                rest <- tail
            | value :: _ ->
                problem <- Some("unknown option: " + value)
                rest <- []
            | [] -> ()

        match problem with
        | Some message -> Error message
        | None -> Ok(BuildCommand configuration)

    let private parseTest (arguments: string list) : Result<Command, string> =
        let mutable testFilter = None
        let mutable rest = arguments
        let mutable problem = None

        while problem.IsNone && not rest.IsEmpty do
            match rest with
            | "--filter" :: value :: tail ->
                testFilter <- Some value
                rest <- tail
            | value :: _ ->
                problem <- Some("unknown option: " + value)
                rest <- []
            | [] -> ()

        match problem with
        | Some message -> Error message
        | None -> Ok(TestCommand testFilter)

    let private parseRidCommand
        (make: string option -> Command)
        (arguments: string list)
        : Result<Command, string> =
        let mutable rid = None
        let mutable rest = arguments
        let mutable problem = None

        while problem.IsNone && not rest.IsEmpty do
            match rest with
            | "--rid" :: value :: tail ->
                rid <- Some value
                rest <- tail
            | value :: _ ->
                problem <- Some("unknown option: " + value)
                rest <- []
            | [] -> ()

        match problem with
        | Some message -> Error message
        | None -> Ok(make rid)

    let private parseBench (arguments: string list) : Result<Command, string> =
        match arguments with
        | "macro" :: tail ->
            let mutable scenario = "S1"
            let mutable targets = [ "ghcp"; "direct" ]
            let mutable concurrency = 1
            let mutable requests = 10000
            let mutable warmup = 1000
            let mutable skipPublish = false
            let mutable rest = tail
            let mutable problem = None

            let parseNumber (name: string) (value: string) =
                match Int32.TryParse value with
                | true, parsed when parsed > 0 -> Ok parsed
                | _ -> Error(sprintf "invalid %s: %s" name value)

            while problem.IsNone && not rest.IsEmpty do
                match rest with
                | "--scenario" :: value :: tail' ->
                    scenario <- value
                    rest <- tail'
                | "--target" :: value :: tail' ->
                    targets <-
                        value.Split(',')
                        |> Array.map (fun item -> item.Trim())
                        |> Array.filter (fun item -> item <> "")
                        |> Array.toList

                    rest <- tail'
                | "--concurrency" :: value :: tail' ->
                    match parseNumber "--concurrency" value with
                    | Ok parsed ->
                        concurrency <- parsed
                        rest <- tail'
                    | Error message ->
                        problem <- Some message
                        rest <- []
                | "--requests" :: value :: tail' ->
                    match parseNumber "--requests" value with
                    | Ok parsed ->
                        requests <- parsed
                        rest <- tail'
                    | Error message ->
                        problem <- Some message
                        rest <- []
                | "--warmup" :: value :: tail' ->
                    match Int32.TryParse value with
                    | true, parsed when parsed >= 0 ->
                        warmup <- parsed
                        rest <- tail'
                    | _ ->
                        problem <- Some("invalid --warmup: " + value)
                        rest <- []
                | "--no-publish" :: tail' ->
                    skipPublish <- true
                    rest <- tail'
                | value :: _ ->
                    problem <- Some("unknown option: " + value)
                    rest <- []
                | [] -> ()

            match problem with
            | Some message -> Error message
            | None ->
                Ok(
                    BenchMacroCommand
                        { Scenario = scenario
                          Targets = targets
                          Concurrency = concurrency
                          Requests = requests
                          Warmup = warmup
                          SkipPublish = skipPublish }
                )
        | other :: _ -> Error("bench expects macro, got " + other)
        | [] -> Error "bench expects macro"

    let private reportFindings (label: string) (lines: string list) : int =
        for line in lines do
            Console.Out.WriteLine("  " + line)

        if lines.IsEmpty then
            Console.Out.WriteLine(label + ": PASS")
            0
        else
            Console.Out.WriteLine(label + ": FAIL")
            1

    let private runTests (root: string) (testFilter: string option) : int =
        let codec = DotNet.test root "tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj" testFilter
        let host = DotNet.test root "tests/Ghcp.HostTests/Ghcp.HostTests.csproj" testFilter

        let acceptable (result: Proc.ProcessResult) =
            result.ExitCode = 0 || (testFilter.IsSome && result.ExitCode = 8)

        let describe (result: Proc.ProcessResult) =
            if result.ExitCode = 8 then
                "no tests matched the filter"
            else
                DotNet.testCounts result

        Console.Out.WriteLine(sprintf "codec: %s" (describe codec))
        Console.Out.WriteLine(sprintf "host: %s" (describe host))

        if not (acceptable codec) then
            for line in Output.failLines (Output.combined codec.Stdout codec.Stderr) do
                Console.Error.WriteLine(line)

        if not (acceptable host) then
            for line in Output.failLines (Output.combined host.Stdout host.Stderr) do
                Console.Error.WriteLine(line)

        if acceptable codec && acceptable host then 0 else 1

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

    let private runSmoke (root: string) (rid: string option) : int =
        match validateRid rid with
        | Error message ->
            Console.Error.WriteLine("error: " + message)
            2
        | Ok resolvedRid ->
            try
                let cases = Smoke.run root resolvedRid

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

    let private runCommand (root: string) (command: Command) : int =
        match command with
        | ListCommand asJson ->
            Gate.writeList Console.Out asJson
            0
        | GateCommand(group, asJson) -> Gate.runWithOptions root (Host.hostRuntimeIdentifier ()) group asJson
        | BuildCommand configuration ->
            let result = DotNet.build root configuration

            if result.ExitCode = 0 then
                Console.Out.WriteLine(sprintf "build: PASS (%s)" configuration)
                0
            else
                for line in Output.failLines (Output.combined result.Stdout result.Stderr) do
                    Console.Error.WriteLine(line)

                1
        | TestCommand testFilter -> runTests root testFilter
        | PublishCommand rid -> runPublish root rid
        | SmokeCommand rid -> runSmoke root rid
        | MockCommand arguments -> runMock root arguments
        | LocGuardCommand ->
            let findings = LocGuard.scan root

            findings
            |> List.map (fun finding -> sprintf "%s %s:%d %s" finding.Rule finding.Path finding.Lines finding.Message)
            |> reportFindings "LOC-GUARD"
        | NamingGuardCommand ->
            let findings = NamingGuard.scan root

            findings
            |> List.map (fun finding -> sprintf "%s %s:%d %s" finding.Rule finding.Path finding.Line finding.Message)
            |> reportFindings "NAMING-GUARD"
        | SelfTestCommand ->
            let results = SelfTest.run root

            for result in results do
                Console.Out.WriteLine(
                    sprintf "%s %s (%s)" (if result.Passed then "PASS" else "FAIL") result.Case result.Detail
                )

            let failed = results |> List.filter (fun result -> not result.Passed) |> List.length
            Console.Out.WriteLine(if failed = 0 then sprintf "SELF-TEST: PASS (%d cases)" results.Length else "SELF-TEST: FAIL")
            if failed = 0 then 0 else 1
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

            let parsed =
                match name with
                | "list" -> parseList rest
                | "gate" -> parseGate rest
                | "build" -> parseBuild rest
                | "test" -> parseTest rest
                | "publish" -> parseRidCommand PublishCommand rest
                | "smoke" -> parseRidCommand SmokeCommand rest
                | "mock" -> Ok(MockCommand rest)
                | "loc-guard" -> if rest.IsEmpty then Ok LocGuardCommand else Error("unknown option: " + rest.Head)
                | "naming-guard" -> if rest.IsEmpty then Ok NamingGuardCommand else Error("unknown option: " + rest.Head)
                | "self-test" -> if rest.IsEmpty then Ok SelfTestCommand else Error("unknown option: " + rest.Head)
                | "bench" -> parseBench rest
                | _ -> Error("unknown command: " + name)

            match parsed with
            | Error message -> fail message
            | Ok command ->
                try
                    runCommand root command
                with ex ->
                    Console.Error.WriteLine("BUILD FAILED: " + ex.Message)
                    1
