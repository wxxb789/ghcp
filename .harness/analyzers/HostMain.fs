namespace Ghcp.Harness

open System
open System.IO
open System.IO.Pipes
open System.Runtime.InteropServices
open System.Text.Json
open FSharp.Compiler.CodeAnalysis
open FSharp.Compiler.Diagnostics
open FSharp.Compiler.Syntax
open Microsoft.CodeAnalysis
open Microsoft.CodeAnalysis.CSharp

module HostMain =

    let private versionOf (assembly: Reflection.Assembly) = assembly.GetName().Version.ToString()

    let private hostInfo () : HostInfo =
        let roslyn = typeof<Compilation>.Assembly
        let csharp = typeof<CSharpCompilation>.Assembly
        let fcs = typeof<FSharpChecker>.Assembly
        let fcsPath = fcs.Location
        { Roslyn = versionOf roslyn
          RoslynPath = roslyn.Location
          RoslynCSharp = versionOf csharp
          RoslynCSharpPath = csharp.Location
          Fcs = versionOf fcs
          FcsPath = fcsPath
          Sdk = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName fcsPath))
          RuntimeDir = RuntimeEnvironment.GetRuntimeDirectory() }

    let private inactiveCodeFindings (compiled: CompilationSet) =
        let areas = set [ "src"; "tools"; "tests"; "bench" ]
        [ for source in compiled.Sources do
              if areas.Contains source.File.Area then
                  for trivia in source.Tree.GetRoot().DescendantTrivia(descendIntoTrivia = true) do
                      if trivia.IsKind(SyntaxKind.DisabledTextTrivia) then
                          yield
                              { Rule = "SCAN.inactive-code"; Path = source.File.RelativePath
                                Line = RuleLocation.lineOfLocation (trivia.GetLocation())
                                Message = "disabled preprocessor text is not allowed" } ]

    let private scanCSharp (plan: ScanPlan) =
        let compiled =
            if plan.FixtureMode then FixtureCompilation.compile plan
            else ProjectCompilation.buildCompilations plan []
        let ruleFindings =
            match plan.Guard with
            | "trust-guard" -> TrustRules.run compiled plan
            | "platform-guard" -> PlatformRules.run compiled plan
            | "secret-log-guard" -> SecretLogRules.run compiled plan
            | "dependency-guard" -> DependencyRules.run compiled plan
            | "banned" | "banned-api" -> BannedRules.run compiled plan
            | _ -> []
        compiled.Findings @ ProjectCompilation.roslynBehindFindings plan.Projects @ inactiveCodeFindings compiled @ ruleFindings
        |> List.distinct
        |> List.sortBy (fun finding -> finding.Path, finding.Line, finding.Rule, finding.Message)

    let private dispatch (plan: ScanPlan) =
        match plan.Guard with
        | "scrape-guard" -> ScrapeRules.run plan
        | "scrape-guard-baseline" -> ScrapeRules.baseline plan
        | "scrape-inputs" -> ScrapeRules.sourceInputFindings plan
        | _ -> scanCSharp plan

    let private scan (msbuildPath: string) (outPath: string) =
        let host = hostInfo ()
        let findings, failure =
            try
                use document = JsonDocument.Parse(File.ReadAllText msbuildPath)
                dispatch (ProjectCompilation.parsePlan document.RootElement), None
            with ex -> [], Some(ex.ToString())
        File.WriteAllText(outPath, JsonWrite.response findings host failure)
        if failure.IsSome then 1 else 0

    let private sourceLiteral (msbuildPath: string) (outPath: string) plants =
        let host = hostInfo ()
        let findings, failure, report =
            try
                use document = JsonDocument.Parse(File.ReadAllText msbuildPath)
                let plan = ProjectCompilation.parsePlan document.RootElement
                match ProjectCompilation.roslynBehindFindings plan.Projects with
                | _ :: _ as findings -> findings, None, None
                | [] ->
                    let compiled = ProjectCompilation.buildCompilations plan []
                    match compiled.Findings with
                    | _ :: _ as findings -> findings, None, None
                    | [] -> [], None, Some(SourceLiteralReport.run plan compiled host plants)
            with ex -> [], Some(ex.ToString()), None
        let output = JsonWrite.responseWith findings host failure (fun writer ->
            for payload in Option.toList report do
                writer.WritePropertyName "sourceLiteral"
                JsonSerializer.Serialize(writer, payload))
        File.WriteAllText(outPath, output)
        if failure.IsSome then 1 else 0

    let private writeLoadOrder (script: string) (outPath: string) =
        let checker = FSharpChecker.Create()
        let options = { FSharpParsingOptions.Default with SourceFiles = [| script |]; IsInteractive = true; ConditionalDefines = [ "INTERACTIVE" ] }
        let source = FSharp.Compiler.Text.SourceText.ofString (File.ReadAllText script)
        let parsed = checker.ParseFile(script, source, options) |> Async.RunSynchronously
        for diagnostic in parsed.Diagnostics do
            if diagnostic.Severity = FSharpDiagnosticSeverity.Error then failwith diagnostic.Message
        let loads =
            let ordered = ScrapeRules.directives parsed.ParseTree |> List.sortBy (fun (ParsedHashDirective(_, _, range)) -> range.StartLine, range.StartColumn)
            [ for ParsedHashDirective(ident, arguments, _) in ordered do
                  if ident = "load" then
                      for argument in arguments do
                          match argument with
                          | ParsedHashDirectiveArgument.String(path, _, _) -> yield path
                          | _ -> failwith "a #load must name a literal path" ]
        File.WriteAllText(outPath, JsonSerializer.Serialize loads)

    let private runServer directory pipeName =
        use pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut)
        pipe.Connect(120000)
        use reader = new BinaryReader(pipe)
        use writer = new BinaryWriter(pipe)
        let outPath = Path.Combine(directory, "out.json")
        let rec serve () =
            let command =
                try Some(reader.ReadInt32())
                with :? EndOfStreamException -> None
            match command with
            | None -> 0
            | Some value ->
                let status =
                    try
                        match value with
                        | 1 -> scan (Path.Combine(directory, "msbuild.json")) outPath
                        | 2 ->
                            writeLoadOrder (reader.ReadString()) outPath
                            0
                        | 3 -> ScanParityRules.run (reader.ReadString()) (reader.ReadString())
                        | 4 -> sourceLiteral (Path.Combine(directory, "msbuild.json")) outPath (reader.ReadBoolean())
                        | _ -> failwithf "unknown analyzer host request %d" value
                    with ex ->
                        Console.Error.WriteLine(ex.ToString())
                        1
                writer.Write status
                writer.Flush()
                serve ()
        serve ()

    let run (argv: string array) =
        try
            match argv with
            | [| "--server"; directory; pipeName |] -> runServer directory pipeName
            | [| "--parity-comments"; inputPath; outputPath |] -> ScanParityRules.run inputPath outputPath
            | [| _repoRoot; msbuildPath; _rulesPath; outPath |] -> scan msbuildPath outPath
            | _ ->
                Console.Error.WriteLine "usage: dotnet fsi <loader.fsx> <repo> <msbuild.json> <rules.json> <out.json>"
                2
        with ex ->
            Console.Error.WriteLine(ex.ToString())
            1
