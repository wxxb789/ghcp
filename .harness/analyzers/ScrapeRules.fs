namespace Ghcp.Harness

open System
open System.Collections.Generic
open System.IO
open System.Runtime.InteropServices
open FSharp.Compiler.CodeAnalysis
open FSharp.Compiler.Diagnostics
open FSharp.Compiler.Syntax
open FSharp.Compiler.SyntaxTrivia
open FSharp.Compiler.Text
open ScrapeModel

module ScrapeRules =
    let private pathComparer =
        if OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() then StringComparer.OrdinalIgnoreCase
        else StringComparer.Ordinal

    let private sdk = Path.GetDirectoryName(Path.GetDirectoryName(typeof<FSharpChecker>.Assembly.Location))
    let private runtime = RuntimeEnvironment.GetRuntimeDirectory()
    let private referencePacks = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName sdk), "packs", "Microsoft.NETCore.App.Ref")
    let private knownSimpleReferences = set [ "System.Net.ServerSentEvents"; "System.IO.FileSystem.AccessControl"; "System.Security.AccessControl"; "System.Security.Principal.Windows"; "System.Formats.Tar" ]

    let private resolvePath directory path =
        try Some(Path.GetFullPath(path, directory))
        with :? ArgumentException -> None

    let directives (tree: ParsedInput) =
        let rec moduleDirectives (SynModuleOrNamespace(decls = declarations)) = List.collect nestedDirectives declarations
        and nestedDirectives = function
            | SynModuleDecl.HashDirective(directive, _) -> [directive]
            | SynModuleDecl.NestedModule(decls = nested) -> List.collect nestedDirectives nested
            | SynModuleDecl.NamespaceFragment nested -> moduleDirectives nested
            | _ -> []
        match tree with
        | ParsedInput.ImplFile input -> input.HashDirectives @ List.collect moduleDirectives input.Contents
        | ParsedInput.SigFile input -> input.HashDirectives

    let private parseFile
        (checker: FSharpChecker)
        (file: FilePlan)
        (options: FSharpParsingOptions)
        (source: ISourceText)
        (allowedSources: HashSet<string>)
        (plan: ScanPlan)
        findings =
        let parsed = checker.ParseFile(file.FullPath, source, options) |> Async.RunSynchronously
        let mutable safe = true
        let path = file.RelativePath
        let error line message =
            safe <- false
            report findings "SCRAPE.hash-directive" path line message
        for diagnostic in parsed.Diagnostics do
            if diagnostic.Severity = FSharpDiagnosticSeverity.Error then
                report findings "SCAN.compilation-error" path diagnostic.StartLine (sprintf "FCS %s: %s" diagnostic.ErrorNumberText diagnostic.Message)
                safe <- false

        let directory = Path.GetDirectoryName file.FullPath
        let sdkPath = RepoPath.wrap sdk
        let referenceAllowed value =
            (file.RelativePath = ".harness/All.fsx" && not plan.FixtureMode && knownSimpleReferences.Contains value
             && not (File.Exists(Path.Combine(directory, value)) || File.Exists(Path.Combine(directory, value + ".dll"))))
            || (file.FullPath = plan.LoaderPath && List.contains value plan.LoaderReferences)
            || (resolvePath directory value |> Option.exists (fun full ->
                File.Exists full
                && (List.exists (fun candidate -> pathComparer.Equals(full, candidate)) plan.LoaderReferences
                    || (Path.GetExtension full = ".dll" && PathText.isUnder sdkPath (RepoPath.wrap full)))))
        let loadAllowed value = resolvePath directory value |> Option.exists allowedSources.Contains
        for ParsedHashDirective(ident, args, range) in directives parsed.ParseTree do
            let allowed =
                match ident with
                | "r" -> Some referenceAllowed
                | "load" -> Some loadAllowed
                | _ -> None
            match allowed with
            | Some test ->
                if args.IsEmpty then error range.StartLine (sprintf "#%s requires a path or approved assembly reference" ident)
                for arg in args do
                    match arg with
                    | ParsedHashDirectiveArgument.String(value, _, _) | ParsedHashDirectiveArgument.SourceIdentifier(_, value, _) ->
                        if not (test value) then error range.StartLine (sprintf "#%s reference '%s' is not an approved SDK, asset or source path" ident value)
                    | _ -> error range.StartLine (sprintf "#%s requires a literal path or assembly name" ident)
            | None when ident = "I" || ident = "cd" || ident = "silentCd" ->
                error range.StartLine (sprintf "#%s may not change FCS reference resolution" ident)
            | None -> ()

        let comments =
            match parsed.ParseTree with
            | ParsedInput.ImplFile input -> input.Trivia.CodeComments
            | ParsedInput.SigFile input -> input.Trivia.CodeComments
            |> List.choose (function CommentTrivia.LineComment area -> Some area | _ -> None)
        safe, comments

    let private projectOptions (checker: FSharpChecker) project (references: string list) (defines: string list) otherOptions files =
        let flags =
            [| yield "--noframework"
               yield "--target:library"
               yield "--targetprofile:netcore"
               yield "--simpleresolution"
               yield! otherOptions
               for reference in references do yield "-r:" + reference
               for define in defines do yield "--define:" + define |]
        { checker.GetProjectOptionsFromCommandLineArgs(project, flags) with SourceFiles = Array.ofList files }

    let sourceInputFindings (plan: ScanPlan) : RuleFinding list =
        let enumerated = HashSet<string>(pathComparer)
        let compiled = HashSet<string>(pathComparer)
        for file in plan.Files do
            if file.Kind = "fs" || file.Kind = "fsx" then enumerated.Add(Path.GetFullPath file.FullPath) |> ignore
        [ for project in plan.FSharpProjects do
              for path in project.CompileFiles do
                  let full = Path.GetFullPath path
                  compiled.Add full |> ignore
                  if not (enumerated.Contains full) then
                      yield { Rule = "SCRAPE.unchecked-file"; Path = project.RelativePath; Line = 0
                              Message = sprintf "FCS input is not an enumerated F# source: %s" full }
          for file in plan.Files do
              if file.Kind = "fs" && not (compiled.Contains(Path.GetFullPath file.FullPath)) then
                  yield { Rule = "SCRAPE.unchecked-file"; Path = file.RelativePath; Line = 0
                          Message = "F# file has no checked implementation in either allowed project or script" } ]

    let private filesAndUses (plan: ScanPlan) (primitives: PrimitiveEntry list) (findings: ResizeArray<RuleFinding>) =
        if not plan.FixtureMode then findings.AddRange(sourceInputFindings plan)
        // Only project diagnostics, references and typed implementations are consumed, not editor data.
        let checker = FSharpChecker.Create(keepAssemblyContents = true, keepAllBackgroundResolutions = false, keepAllBackgroundSymbolUses = false)
        let uses = ResizeArray<UseRecord>()
        let primitiveMap = primitives |> List.map (fun entry -> entry.Binding, entry) |> Map.ofList
        let seenPrimitives = HashSet<string>(StringComparer.Ordinal)
        let files = Dictionary<string, FilePlan>(pathComparer)
        let allowedSources = HashSet<string>(pathComparer)
        let loaderPath = Path.GetFullPath plan.LoaderPath
        let isEntryScript (file: FilePlan) = plan.FixtureMode || file.RelativePath = "build.fsx" || file.RelativePath = ".harness/All.fsx" || pathComparer.Equals(file.FullPath, loaderPath)
        let compiledSources = HashSet<string>(pathComparer)
        for project in plan.FSharpProjects do
            for path in project.CompileFiles do compiledSources.Add(Path.GetFullPath path) |> ignore
        for file in plan.Files do
            if file.Kind = "fs" || file.Kind = "fsx" then
                let full = Path.GetFullPath file.FullPath
                files.[full] <- { file with FullPath = full }
                if plan.FixtureMode || compiledSources.Contains full || (file.Kind = "fsx" && isEntryScript file) then
                    allowedSources.Add full |> ignore
        if not plan.FixtureMode then
            files.[loaderPath] <- { FullPath = loaderPath; RelativePath = "<analyzer loader>"; Area = ""; Kind = "fsx"; Owner = None; IsPlatformFile = false }

        let checkedPaths = HashSet<string>(pathComparer)
        let actualPath fallback (filename: string) =
            if Path.IsPathFullyQualified filename then
                match files.TryGetValue(Path.GetFullPath filename) with true, f -> f.RelativePath | _ -> fallback
            else fallback
        let diagnostics project (items: seq<FSharpDiagnostic>) =
            for item in items do
                if item.Severity = FSharpDiagnosticSeverity.Error then
                    report findings "SCAN.compilation-error" (actualPath project item.FileName) item.StartLine (sprintf "FCS %s: %s" item.ErrorNumberText item.Message)
        let loadSource filename = File.ReadAllText(filename: string) |> SourceText.ofString
        let checkProject relative parseOptions (options: FSharpProjectOptions) =
            let commentsByPath = Dictionary<string, range list>(pathComparer)
            let mutable safe = true
            for sourcePath in options.SourceFiles do
                let full = Path.GetFullPath sourcePath
                match files.TryGetValue full with
                | true, file ->
                    let allowed, comments = parseFile checker file parseOptions (loadSource full) allowedSources plan findings
                    commentsByPath.[full] <- comments
                    safe <- safe && allowed
                | _ ->
                    if plan.FixtureMode || options.UseScriptResolutionRules then
                        report findings "SCRAPE.unchecked-file" relative 0 (sprintf "FCS input is not an enumerated F# source: %s" full)
                    safe <- false
            if safe then
                let result = checker.ParseAndCheckProject options |> Async.RunSynchronously
                HostMemory.sample ()
                diagnostics relative result.Diagnostics
                if options.UseScriptResolutionRules then
                    for assembly in result.ProjectContext.GetReferencedAssemblies() do
                        if knownSimpleReferences.Contains assembly.SimpleName then
                            let trusted =
                                assembly.FileName
                                |> Option.exists (fun path ->
                                    let candidate = RepoPath.wrap (Path.GetFullPath path)
                                    PathText.isUnder (RepoPath.wrap sdk) candidate
                                    || PathText.isUnder (RepoPath.wrap runtime) candidate
                                    || PathText.isUnder (RepoPath.wrap referencePacks) candidate)
                            if not trusted then report findings "SCRAPE.hash-directive" relative 0 (sprintf "#r %s resolved outside the selected SDK or runtime reference packs" assembly.SimpleName)
                let walked = HashSet<string>(pathComparer)
                for content in result.AssemblyContents.ImplementationFiles do
                    let full = Path.GetFullPath content.FileName
                    match files.TryGetValue full, commentsByPath.TryGetValue full with
                    | (true, file), (true, comments) ->
                        walked.Add full |> ignore
                        checkedPaths.Add full |> ignore
                        let context =
                            { Findings = findings; Uses = uses; Primitives = primitiveMap; SeenPrimitives = seenPrimitives
                              FilePath = file.RelativePath; CurrentBinding = "<initialization>"; Parameters = []
                              CompilerGenerated = false; LineComments = comments
                              Goal0007bPrimitives = plan.Goal0007bPrimitives }
                        ScrapeBody.walkDeclarations context content.Declarations
                    | _ -> report findings "SCRAPE.unchecked-file" relative 0 (sprintf "FCS returned an unclassified typed implementation: %s" full)
                for full in commentsByPath.Keys do
                    if not (walked.Contains full) then
                        report findings "SCRAPE.unchecked-file" files.[full].RelativePath 0 (sprintf "no typed implementation was checked for FCS input to %s" relative)
                HostMemory.sample ()
            // Parse/hash rejection is already a failed scan; do not issue an unrelated unchecked-file error too.
            else
                for full in commentsByPath.Keys do checkedPaths.Add full |> ignore

        let checkOptions relative (options: FSharpProjectOptions) =
            let parseOptions, errors = checker.GetParsingOptionsFromProjectOptions options
            diagnostics relative errors
            try
                checkProject relative parseOptions options
            finally
                // The typed implementation has been reduced to findings and use records.
                checker.ClearCache [ options ]
                if not plan.FixtureMode then HostMemory.collectGarbage ()

        let scripts =
            files.Values
            |> Seq.filter (fun file -> file.Kind = "fsx" && isEntryScript file)
            |> Seq.sortBy (fun file -> if file.RelativePath = "build.fsx" then "" else file.RelativePath)
            |> Seq.toList

        // Preflight every potential script and #load source before the FCS resolver can resolve references.
        let rejected = HashSet<string>(pathComparer)
        let scriptParseOptions (file: FilePlan) =
            checker.GetParsingOptionsFromCommandLineArgs([file.FullPath], ["--targetprofile:netcore"], isInteractive = true) |> fst
        for file in files.Values do
            if file.Kind = "fsx" || not plan.FixtureMode then
                try
                    let allowed, _ = parseFile checker file (scriptParseOptions file) (loadSource file.FullPath) allowedSources plan findings
                    if not allowed then rejected.Add file.FullPath |> ignore
                with ex ->
                    report findings "SCAN.host" file.RelativePath 0 ("FCS preflight failed: " + ex.Message)
                    rejected.Add file.FullPath |> ignore

        if plan.FixtureMode then
            let filesToCheck = files.Values |> Seq.filter (fun file -> file.Kind = "fs") |> Seq.map _.FullPath |> Seq.sort |> Seq.toList
            if not filesToCheck.IsEmpty then
                match plan.FSharpProjects |> List.tryFind (fun project -> project.RelativePath = ".harness/analyzers/Ghcp.HarnessAnalyzers.fsproj") with
                | Some project ->
                    checkOptions "<scrape fixture>" (projectOptions checker (Path.Combine(plan.ScanRoot, "fixture.fsproj")) project.References [] [] filesToCheck)
                | None -> report findings "SCAN.host" "<scrape fixture>" 0 "FCS fixture requires the resolved analyzer project references"
        else
            for project in plan.FSharpProjects do
                try
                    checkOptions project.RelativePath (projectOptions checker project.FullPath project.References project.Defines project.OtherOptions project.CompileFiles)
                with ex -> report findings "SCAN.host" project.RelativePath 0 ("FCS project check failed: " + ex.Message)

        // build.fsx loads All.fsx. The latter is separately checked if it is no longer in that closure.
        if rejected.Count = 0 then
            for script in scripts do
                if not (checkedPaths.Contains script.FullPath) then
                    try
                        let options, errors =
                            checker.GetProjectOptionsFromScript(script.FullPath, loadSource script.FullPath, useFsiAuxLib = true, useSdkRefs = true, assumeDotNetFramework = false, sdkDirOverride = sdk)
                            |> Async.RunSynchronously
                        diagnostics script.RelativePath errors
                        checkOptions script.RelativePath options
                    with ex -> report findings "SCAN.host" script.RelativePath 0 ("FCS script check failed: " + ex.Message)

        for file in files.Values do
            let supported = (file.Kind = "fsx" && isEntryScript file) || (file.Kind = "fs" && (plan.FixtureMode || compiledSources.Contains file.FullPath))
            if (not supported && file.Kind <> "fs")
               || (supported && not (checkedPaths.Contains file.FullPath || rejected.Contains file.FullPath)) then
                report findings "SCRAPE.unchecked-file" file.RelativePath 0 "F# file has no checked implementation in either allowed project or script"
        for primitive in primitives do
            if not (seenPrimitives.Contains primitive.Binding) then
                report findings "SCRAPE.primitive-signature" primitivePath 0 (sprintf "primitive %s does not resolve to a checked F# binding" primitive.Binding)
        HostMemory.sample ()
        uses |> Seq.distinctBy (fun occurrence -> occurrence.Path, occurrence.Binding, occurrence.Range.StartLine, occurrence.Range.StartColumn, occurrence.Range.EndLine, occurrence.Range.EndColumn, occurrence.Api) |> Seq.toList

    let private analyze baseline (plan: ScanPlan) : RuleFinding list =
        let root = if plan.FixtureMode then plan.ScanRoot else plan.RepoRoot
        let findings = ResizeArray<RuleFinding>()
        let read file rule property parser =
            let path = Path.Combine(root, file)
            if not (File.Exists path) then
                if not plan.FixtureMode then report findings rule file 0 "required scrape registry is missing"
                []
            else registry findings rule file property parser (Some(File.ReadAllText path)) |> Option.defaultValue []
        let primitives = read primitivePath "SCRAPE.primitive-new" "primitives" parsePrimitive
        let planned = read plannedPath "SCRAPE.primitive-planned" "planned" parsePlanned
        let waivers = read waiverPath "SCRAPE.waiver-reason" "waivers" parseWaiver
        let uses = filesAndUses plan primitives findings
        ScrapeChecks.checkListFormat root waivers findings
        ScrapeChecks.runChecks root plan primitives planned waivers findings

        let scopedWaivers =
            waivers |> List.choose (fun item ->
                if item.Kind = "temporary" && item.Channel.IsNone then
                    item.File |> Option.map (fun file -> (file, item.Binding), item.Uses)
                else None) |> Map.ofList
        let scope (occurrence: UseRecord) =
            let bound = occurrence.Path, Some occurrence.Binding
            if scopedWaivers.ContainsKey bound then bound else occurrence.Path, None
        let counts = uses |> List.countBy (fun occurrence -> scope occurrence, occurrence.Api) |> Map.ofList
        if baseline then
            for KeyValue(((file, binding), api), count) in counts do report findings "BASELINE" (waiverLabel file binding) count api
        else
            for KeyValue(((file, binding), api), actual) in counts do
                match scopedWaivers.TryFind(file, binding) with
                | Some budget ->
                    let allowed = budget.TryFind api |> Option.defaultValue 0
                    if actual > allowed then report findings "SCRAPE.waiver-grew" waiverPath 0 (sprintf "%s uses %s %d times but waiver allows %d" (waiverLabel file binding) api actual allowed)
                | None ->
                    let rule = if api = "SCRAPE.process" then api else "SCRAPE.use"
                    for occurrence in uses do
                        if scope occurrence = (file, binding) && occurrence.Api = api then
                            report findings rule occurrence.Path occurrence.Range.StartLine (sprintf "use of %s is not approved" api)

            for KeyValue((file, binding), budget) in scopedWaivers do
                let label = waiverLabel file binding
                if not (counts |> Map.exists (fun (name, _) _ -> name = (file, binding))) then
                    report findings "SCRAPE.waiver-stale" waiverPath 0 (sprintf "waiver for %s has zero banned uses" label)
                for KeyValue(api, claimed) in budget do
                    let actual = counts.TryFind((file, binding), api) |> Option.defaultValue 0
                    if claimed <= 0 || actual < claimed then
                        report findings "SCRAPE.waiver-slack" waiverPath 0 (sprintf "%s uses %s %d times but waiver records %d" label api actual claimed)
        findings |> Seq.distinctBy (fun f -> f.Rule, f.Path, f.Line, f.Message) |> Seq.sortBy (fun f -> f.Path, f.Line, f.Rule, f.Message) |> Seq.toList

    let run (plan: ScanPlan) = analyze false plan
    let baseline (plan: ScanPlan) = analyze true plan
