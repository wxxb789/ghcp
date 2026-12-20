namespace Ghcp.Harness

open System
open System.IO
open System.Runtime.InteropServices
open System.Text.Json
open Microsoft.CodeAnalysis
open Microsoft.CodeAnalysis.CSharp

module HostMain =

    open ProjectCompilation

    let private versionOf (assembly: Reflection.Assembly) : string =
        let name = assembly.GetName()

        match name.Version with
        | null -> ""
        | version -> version.ToString()

    let private hostInfo () : HostInfo =
        let roslyn = typeof<Compilation>.Assembly
        let csharp = typeof<CSharpCompilation>.Assembly
        let fcs = typeof<FSharp.Compiler.CodeAnalysis.FSharpChecker>.Assembly
        let fcsPath = fcs.Location
        let sdkDirectory = Path.GetDirectoryName(Path.GetDirectoryName fcsPath)

        { Roslyn = versionOf roslyn
          RoslynPath = roslyn.Location
          Fcs = versionOf fcs
          FcsPath = fcsPath
          Sdk = Path.GetFileName sdkDirectory
          RuntimeDir = RuntimeEnvironment.GetRuntimeDirectory() }

    let private validateHost () : string option =
        let roslyn = typeof<Compilation>.Assembly.Location
        let csharp = typeof<CSharpCompilation>.Assembly.Location

        if String.IsNullOrEmpty roslyn || String.IsNullOrEmpty csharp then
            Some "Roslyn assembly location is empty"
        elif not (String.Equals(Path.GetDirectoryName roslyn, Path.GetDirectoryName csharp, StringComparison.OrdinalIgnoreCase)) then
            Some "Microsoft.CodeAnalysis and Microsoft.CodeAnalysis.CSharp loaded from different directories"
        else
            None

    let private roslynBehindFindings (compiled: CompilationSet) (plan: ScanPlan) : RuleFinding list =
        let latest = LanguageVersionFacts.MapSpecifiedToEffectiveVersion LanguageVersion.Latest
        let latestText = LanguageVersionFacts.ToDisplayString latest
        let mutable latestVersion = Version(0, 0)
        let hasLatest = Version.TryParse(latestText, &latestVersion)

        [ for project, _, _ in compiled.Projects do
              match project.Properties.TryFind "MaxSupportedLangVersion" with
              | Some value when value.ValueKind = JsonValueKind.String ->
                  let mutable maxVersion = Version(0, 0)
                  let text = value.GetString()

                  if hasLatest && Version.TryParse(text, &maxVersion) && RoslynSupport.behind latestVersion maxVersion then
                      yield
                          { Rule = "SCAN.roslyn-behind"
                            Path = project.RelativePath
                            Line = 0
                            Message =
                              sprintf
                                  "Roslyn latest is C# %s but the project supports %s"
                                  latestText
                                  (maxVersion.ToString()) }
              | _ -> () ]

    let private inactiveCodeFindings (compiled: CompilationSet) : RuleFinding list =
        let areas = set [ "src"; "tools"; "tests"; "bench" ]

        [ for source in compiled.Sources do
              if areas.Contains source.File.Area then
                  let root = source.Tree.GetRoot()

                  for trivia in root.DescendantTrivia(descendIntoTrivia = true) do
                      if trivia.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.DisabledTextTrivia) then
                          let line = trivia.GetLocation().GetLineSpan().StartLinePosition.Line + 1

                          yield
                              { Rule = "SCAN.inactive-code"
                                Path = source.File.RelativePath
                                Line = line
                                Message = "disabled preprocessor text is not allowed" } ]

    let private compileSet (plan: ScanPlan) : CompilationSet =
        if plan.FixtureMode then
            FixtureCompilation.compile plan
        else
            ProjectCompilation.buildCompilations plan [] true

    let private scanCSharp (plan: ScanPlan) : RuleFinding list =
        let set = compileSet plan

        let ruleFindings =
            match plan.Guard with
            | "trust-guard" -> TrustRules.run set plan
            | "platform-guard" -> PlatformRules.run set plan
            | "secret-log-guard" -> SecretLogRules.run set plan
            | "dependency-guard" -> DependencyRules.run set plan
            | "banned" | "banned-api" -> BannedRules.run set plan
            | _ -> []

        set.Findings
        @ (roslynBehindFindings set plan)
        @ (inactiveCodeFindings set)
        @ ruleFindings
        |> List.sortBy (fun finding -> finding.Path, finding.Line, finding.Rule, finding.Message)

    let private dispatch (plan: ScanPlan) : RuleFinding list =
        if String.Equals(plan.Guard, "scrape-guard", StringComparison.Ordinal) then
            ScrapeRules.run plan
        elif String.Equals(plan.Guard, "scrape-guard-baseline", StringComparison.Ordinal) then
            ScrapeRules.baseline plan
        else
            scanCSharp plan

    let private respondTo (planJson: string) : string =
        let hostFailure = validateHost ()

        match hostFailure with
        | Some message -> JsonWrite.response [] (hostInfo ()) (Some message)
        | None ->
            try
                use document = JsonDocument.Parse planJson
                let plan = ProjectCompilation.parsePlan document.RootElement
                let findings = dispatch plan
                JsonWrite.response findings (hostInfo ()) None
            with ex ->
                JsonWrite.response [] (hostInfo ()) (Some(ex.ToString()))

    let private runServer () : int =
        Console.Out.WriteLine "READY"
        Console.Out.Flush()
        let mutable line = Console.In.ReadLine()

        while not (isNull line) do
            if not (String.IsNullOrWhiteSpace line) then
                let response = respondTo line
                Console.Out.WriteLine response
                Console.Out.Flush()

            line <- Console.In.ReadLine()

        0

    let run (argv: string array) : int =
        try
            match argv with
            | [| "--server" |] -> runServer ()
            | [| _repoRoot; msbuildPath; _rulesPath; outPath |] ->
                use document = JsonDocument.Parse(File.ReadAllText msbuildPath)
                let plan = ProjectCompilation.parsePlan document.RootElement

                let hostFailure = validateHost ()

                let findings, failure =
                    match hostFailure with
                    | Some message -> [], Some message
                    | None ->
                        try
                            dispatch plan, None
                        with ex ->
                            [], Some(ex.ToString())

                let json = JsonWrite.response findings (hostInfo ()) failure
                File.WriteAllText(outPath, json)

                match failure with
                | Some _ -> 1
                | None -> 0
            | _ ->
                Console.Error.WriteLine "usage: dotnet fsi <loader.fsx> <repo> <msbuild.json> <rules.json> <out.json>"
                2
        with ex ->
            Console.Error.WriteLine(ex.ToString())
            1
