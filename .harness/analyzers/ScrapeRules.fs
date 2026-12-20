namespace Ghcp.Harness

open System
open System.Collections.Generic
open System.IO
open System.Reflection
open System.Runtime.InteropServices
open System.Text.Json
open Microsoft.FSharp.Reflection
open FSharp.Compiler.CodeAnalysis
open FSharp.Compiler.Diagnostics
open FSharp.Compiler.Symbols
open FSharp.Compiler.Symbols.FSharpExprPatterns
open FSharp.Compiler.Text
open FSharp.Compiler.Syntax
open Markdig
open Markdig.Syntax
open Markdig.Syntax.Inlines
open ScrapeModel
open ScrapeChecks

module ScrapeRules =
    let private checkHashDirectives (context: DetectionContext) (parseResults: FSharpParseFileResults) (_text: string) : unit =
        let directives =
            match parseResults.ParseTree with
            | ParsedInput.ImplFile(ParsedImplFileInput(_, _, _, directives, _, _, _, _)) -> directives
            | _ -> []

        let sdkDirectory = Path.GetDirectoryName(typeof<FSharpChecker>.Assembly.Location)

        for directive in directives do
            match directive with
            | ParsedHashDirective(ident, args, range) ->
                match ident with
                | "r" ->
                    for argument in args do
                        let arg =
                            match argument with
                            | ParsedHashDirectiveArgument.String(value, _, _) -> value.Trim()
                            | ParsedHashDirectiveArgument.SourceIdentifier(_, value, _) -> value.Trim()
                            | _ -> ""

                        let isSdk =
                            arg.Length > 0
                            && Path.IsPathRooted arg
                            && (arg.StartsWith(sdkDirectory, StringComparison.OrdinalIgnoreCase)
                                || arg.Contains(".nuget/packages", StringComparison.OrdinalIgnoreCase))

                        if
                            arg.StartsWith("nuget:", StringComparison.OrdinalIgnoreCase)
                            || (arg.Length > 0 && Path.IsPathRooted arg && not isSdk)
                        then
                            addFinding
                                context
                                "SCRAPE.hash-directive"
                                range.StartLine
                                (sprintf "hash reference '%s' is outside the analyzer asset allowlist" arg)
                | "load" ->
                    for argument in args do
                        let arg =
                            match argument with
                            | ParsedHashDirectiveArgument.String(value, _, _) -> value.Trim()
                            | ParsedHashDirectiveArgument.SourceIdentifier(_, value, _) -> value.Trim()
                            | _ -> ""

                        if arg.Length > 0 && Path.IsPathRooted arg && not (arg.StartsWith(sdkDirectory, StringComparison.OrdinalIgnoreCase)) then
                            addFinding
                                context
                                "SCRAPE.hash-directive"
                                range.StartLine
                                (sprintf "hash load '%s' is outside the SDK" arg)
                | _ -> ()

    let private fsharpReferences () : string list =
        let runtime = RuntimeEnvironment.GetRuntimeDirectory()

        let runtimeRefs =
            Directory.EnumerateFiles(runtime, "*.dll")
            |> Seq.choose (fun path ->
                try
                    let name = AssemblyName.GetAssemblyName path
                    if isNull name then None else Some(Path.GetFullPath path)
                with _ ->
                    None)
            |> Seq.toList

        let fsharpCore = Path.Combine(Path.GetDirectoryName(typeof<FSharpChecker>.Assembly.Location), "FSharp.Core.dll")
        fsharpCore :: runtimeRefs |> List.distinct

    let private createProjectOptions
        (checker: FSharpChecker)
        (projectPath: string)
        (references: string list)
        (defines: string list)
        (files: string list) : FSharpProjectOptions =
        let arguments =
            [| "--noframework"
               "--target:library"
               "--targetprofile:netcore"
               "--simpleresolution"
               for reference in references do
                   "-r:" + reference
               for define in defines do
                   "--define:" + define
               for file in files do
                   file |]

        checker.GetProjectOptionsFromCommandLineArgs(projectPath, arguments)

    let private compilePlanProjects
        (checker: FSharpChecker)
        (plan: ScanPlan)
        (findings: ResizeArray<RuleFinding>)
        : (FSharpImplementationFileContents list) =
        let contents = ResizeArray<FSharpImplementationFileContents>()

        if plan.FixtureMode then
            let files =
                plan.Files
                |> List.filter (fun file -> String.Equals(file.Kind, "fs", StringComparison.Ordinal) || String.Equals(file.Kind, "fsx", StringComparison.Ordinal))
                |> List.map (fun file -> file.FullPath)

            if not files.IsEmpty then
                try
                    let options =
                        createProjectOptions
                            checker
                            (Path.Combine(plan.ScanRoot, "fixture.fsproj"))
                            (fsharpReferences ())
                            []
                            files

                    let result = checker.ParseAndCheckProject(options) |> Async.RunSynchronously
                    for file in result.AssemblyContents.ImplementationFiles do
                        contents.Add file
                with ex ->
                    findings.Add
                        { Rule = "SCAN.host"
                          Path = "fixture"
                          Line = 0
                          Message = "FCS fixture compilation failed: " + ex.Message }
        else
            for project in plan.FSharpProjects do
                try
                    let references = fsharpReferences () @ project.References |> List.distinct
                    let options = createProjectOptions checker project.FullPath references project.Defines project.CompileFiles
                    let result = checker.ParseAndCheckProject(options) |> Async.RunSynchronously
                    for file in result.AssemblyContents.ImplementationFiles do
                        contents.Add file
                with ex ->
                    findings.Add
                        { Rule = "SCAN.host"
                          Path = project.RelativePath
                          Line = 0
                          Message = "FCS project check failed: " + ex.Message }

            let allowedFiles = set [ "build.fsx"; ".harness/All.fsx" ]

            let orphanFiles =
                plan.Files
                |> List.filter (fun file ->
                    (String.Equals(file.Kind, "fs", StringComparison.Ordinal) || String.Equals(file.Kind, "fsx", StringComparison.Ordinal))
                    && not (allowedFiles.Contains file.RelativePath))

            let compiledPaths =
                contents
                |> Seq.map (fun file -> Path.GetFullPath file.FileName)
                |> Seq.filter (fun path -> not (String.IsNullOrEmpty path))
                |> Set.ofSeq

            let projectCompilePaths =
                plan.FSharpProjects
                |> List.collect (fun project -> project.CompileFiles)
                |> List.map Path.GetFullPath
                |> Set.ofSeq

            for file in orphanFiles do
                let full = Path.GetFullPath file.FullPath

                if not (compiledPaths.Contains full) && not (projectCompilePaths.Contains full) then
                    findings.Add
                        { Rule = "SCRAPE.unchecked-file"
                          Path = file.RelativePath
                          Line = 0
                          Message = "F# file is not a Compile item of either harness project" }

        List.ofSeq contents

    let private checkTestsNames (path: string) : unit = ()

    let private runFiles
        (plan: ScanPlan)
        (primitives: PrimitiveEntry list)
        (findings: ResizeArray<RuleFinding>)
        : UseRecord list =
        let checker = FSharpChecker.Create(keepAssemblyContents = true, keepAllBackgroundResolutions = true)
        let primitiveMap = primitives |> List.map (fun entry -> entry.Binding, entry) |> Map.ofList
        let uses = ResizeArray<UseRecord>()

        let contents = compilePlanProjects checker plan findings
        let contentByPath = Dictionary<string, FSharpImplementationFileContents>(StringComparer.OrdinalIgnoreCase)

        for content in contents do
            if not (String.IsNullOrEmpty content.FileName) then
                contentByPath.[Path.GetFullPath content.FileName] <- content

        let allowedSourceFiles =
            plan.Files
            |> List.filter (fun file ->
                (String.Equals(file.Kind, "fs", StringComparison.Ordinal) || String.Equals(file.Kind, "fsx", StringComparison.Ordinal))
                && not (String.Equals(file.RelativePath, ".harness/analyzers/ScrapeRules.fs", StringComparison.Ordinal))
                && not (String.Equals(file.RelativePath, ".harness/analyzers/ScrapeModel.fs", StringComparison.Ordinal))
                && not (String.Equals(file.RelativePath, ".harness/analyzers/ScrapeChecks.fs", StringComparison.Ordinal)))

        for file in allowedSourceFiles do
            let full = Path.GetFullPath file.FullPath
            let text = if File.Exists full then File.ReadAllText full else ""
            let parsingOptions, _ =
                checker.GetParsingOptionsFromCommandLineArgs([ "--noframework"; "--targetprofile:netcore"; full ], false)

            let parseResults =
                try
                    Some(checker.ParseFile(full, SourceText.ofString text, parsingOptions) |> Async.RunSynchronously)
                with _ ->
                    None

            let context =
                { Findings = findings
                  Uses = uses
                  Module = moduleName file.RelativePath
                  FilePath = file.RelativePath
                  Primitives = primitiveMap
                  CurrentBinding = ""
                  CurrentRange = None
                  SourceLine = 0 }

            match parseResults with
            | Some parsed -> checkHashDirectives context parsed text
            | None -> ()

            match contentByPath.TryGetValue full with
            | true, content ->
                walkDeclarations context (List.ofSeq content.Declarations)
            | _ ->
                if
                    not plan.FixtureMode
                    && not (String.Equals(file.RelativePath, "build.fsx", StringComparison.Ordinal))
                    && not (String.Equals(file.RelativePath, ".harness/All.fsx", StringComparison.Ordinal))
                then
                    findings.Add
                        { Rule = "SCRAPE.unchecked-file"
                          Path = file.RelativePath
                          Line = 0
                          Message = "F# file was not compiled by an allowlisted project" }

        List.ofSeq uses

    let run (plan: ScanPlan) : RuleFinding list =
        let root = if plan.FixtureMode then plan.ScanRoot else plan.RepoRoot
        let findings = ResizeArray<RuleFinding>()
        let primitives = readPrimitives root findings
        let planned = readPlanned root findings
        let waivers = readWaivers root findings

        ScrapeChecks.checkListFormat root waivers findings
        ScrapeChecks.checkRuleDocs root primitives findings

        let uses = runFiles plan primitives findings
        ScrapeChecks.runChecks root plan primitives planned waivers findings uses

        // Fold uses into module/API counts and enforce the temporary ratchet.
        let countedUses =
            uses
            |> List.filter (fun record ->
                not (isHostProtocolUse record)
                && not (isLoaderExceptionUse record)
                && record.Primitive.IsNone)

        let byModuleApi = countedUses |> Seq.groupBy (fun record -> record.Module, record.Api) |> Seq.map (fun (key, items) -> key, Seq.length items) |> Map.ofSeq
        let byModule = countedUses |> Seq.groupBy (fun record -> record.Module) |> Seq.map (fun (key, items) -> key, Seq.length items) |> Map.ofSeq

        for record in uses do
            if isHostProtocolUse record || isLoaderExceptionUse record then
                ()
            elif record.Primitive.IsSome then
                let binding = record.Primitive.Value
                let entry = primitives |> List.tryFind (fun item -> String.Equals(item.Binding, binding, StringComparison.Ordinal))
                let allowed =
                    match entry with
                    | Some primitive ->
                        match record.Api with
                        | "System.String.Split" ->
                            primitive.Kind = "exact"
                            || primitive.Kind = "path"
                            || not primitive.Delimiters.IsEmpty
                            || String.Equals(binding, "ParsedText.ofCapturedLine", StringComparison.Ordinal)
                            || String.Equals(binding, "ParsedText.tokens", StringComparison.Ordinal)
                        | "System.String.StartsWith" ->
                            String.Equals(binding, "ParsedText.startsWith", StringComparison.Ordinal)
                        | "System.String.Contains" ->
                            String.Equals(binding, "ParsedText.contains", StringComparison.Ordinal)
                        | _ -> false
                    | None -> false

                if not allowed then
                    findings.Add
                        { Rule = "SCRAPE.primitive-body"
                          Path = record.Path
                          Line = record.Line
                          Message = sprintf "primitive %s body uses banned API %s" binding record.Api }
            else
                let rule =
                    if String.Equals(record.Api, "SCRAPE.process", StringComparison.Ordinal) then
                        "SCRAPE.process"
                    else
                        "SCRAPE.use"

                let waiver =
                    waivers
                    |> List.tryFind (fun item ->
                        String.Equals(item.Module, record.Module, StringComparison.Ordinal)
                        && item.Kind = "temporary"
                        && item.Channel.IsNone)

                match waiver with
                | None ->
                    findings.Add
                        { Rule = rule
                          Path = record.Path
                          Line = record.Line
                          Message = record.Message }
                | Some entry ->
                    let budget = entry.Uses |> List.tryFind (fun (api, _) -> String.Equals(api, record.Api, StringComparison.Ordinal)) |> Option.map snd |> Option.defaultValue 0
                    let actual = byModuleApi |> Map.tryFind (record.Module, record.Api) |> Option.defaultValue 0

                    if actual > budget then
                        findings.Add
                            { Rule = "SCRAPE.waiver-grew"
                              Path = waiverPath
                              Line = 0
                              Message = sprintf "%s uses %s %d times but waiver allows %d" record.Module record.Api actual budget }

        for waiver in waivers do
            if waiver.Kind = "temporary" && waiver.Channel.IsNone then
                match byModule.TryFind waiver.Module with
                | Some count when count = 0 ->
                    findings.Add
                        { Rule = "SCRAPE.waiver-stale"
                          Path = waiverPath
                          Line = 0
                          Message = sprintf "waiver for %s has zero banned uses" waiver.Module }
                | None ->
                    findings.Add
                        { Rule = "SCRAPE.waiver-stale"
                          Path = waiverPath
                          Line = 0
                          Message = sprintf "waiver for %s has zero banned uses" waiver.Module }
                | _ -> ()

                for api, budget in waiver.Uses do
                    let actual = byModuleApi |> Map.tryFind (waiver.Module, api) |> Option.defaultValue 0

                    if actual < budget then
                        findings.Add
                            { Rule = "SCRAPE.waiver-slack"
                              Path = waiverPath
                              Line = 0
                              Message = sprintf "%s uses %s %d times but waiver records %d" waiver.Module api actual budget }

        findings |> Seq.sortBy (fun finding -> finding.Path, finding.Line, finding.Rule) |> Seq.toList

    let baseline (plan: ScanPlan) : RuleFinding list =
        let root = if plan.FixtureMode then plan.ScanRoot else plan.RepoRoot
        let findings = ResizeArray<RuleFinding>()
        let primitives = readPrimitives root findings
        let uses =
            runFiles plan primitives findings
            |> List.filter (fun record ->
                not (isHostProtocolUse record)
                && not (isLoaderExceptionUse record)
                && record.Primitive.IsNone)

        uses
        |> Seq.countBy (fun record -> record.Module, record.Api)
        |> Seq.map (fun ((moduleName, api), count) ->
            { Rule = "BASELINE"
              Path = moduleName
              Line = count
              Message = api })
        |> Seq.sortBy (fun finding -> finding.Path, finding.Message)
        |> Seq.toList
