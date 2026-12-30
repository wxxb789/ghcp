namespace Ghcp.Harness

open System
open System.IO
open System.IO.Pipes
open System.Runtime.InteropServices
open System.Text.Json
open FSharp.Compiler.CodeAnalysis
open FSharp.Compiler.Diagnostics
open FSharp.Compiler.Syntax
open Markdig
open Markdig.Extensions.Tables
open Markdig.Syntax
open Markdig.Syntax.Inlines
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

    let private csharpScan (plan: ScanPlan) =
        let findings = ResizeArray<RuleFinding>()
        let covered = Collections.Generic.HashSet<string>(ProjectCompilation.pathComparer)
        let mutable trust = TrustRules.empty
        let banned = plan.Guard = "banned" || plan.Guard = "banned-api"
        let symbols = if banned then Some(BannedRules.symbols plan) else None

        findings.AddRange(FixtureCompilation.missingOwnerFindings plan)
        if plan.Guard = "dependency-guard" then findings.AddRange(DependencyRules.runPlan plan)
        if banned then findings.AddRange(BannedRules.checkSuppressions plan)

        let visit (compiled: CompilationSet) =
            findings.AddRange compiled.Findings
            findings.AddRange(inactiveCodeFindings compiled)

            for source in compiled.Sources do
                covered.Add source.File.FullPath |> ignore

            match plan.Guard with
            | "trust-guard" ->
                let cell, facts = TrustRules.runCell compiled
                findings.AddRange cell
                trust <- TrustRules.merge trust facts
            | "platform-guard" -> findings.AddRange(PlatformRules.run compiled plan)
            | "secret-log-guard" -> findings.AddRange(SecretLogRules.run compiled plan)
            | "dependency-guard" -> findings.AddRange(DependencyRules.runCell compiled)
            | "banned" | "banned-api" -> findings.AddRange(BannedRules.runCell compiled plan symbols.Value)
            | _ -> ()
            HostMemory.sample ()

        let finish () =
            findings.AddRange(ProjectCompilation.roslynBehindFindings plan.Projects)
            for path in plan.MatrixSources do covered.Add path |> ignore
            findings.AddRange(ProjectCompilation.coverageFindings plan covered)

            if plan.Guard = "trust-guard" then
                findings.AddRange(TrustRules.allowlistFindings trust plan)

            match symbols with
            | Some facts -> findings.AddRange(BannedRules.manifestFindings facts plan)
            | None -> ()

            List.ofSeq findings
            |> List.distinct
            |> List.sortBy (fun finding -> finding.Path, finding.Line, finding.Rule, finding.Message)

        visit, finish

    let private scanCSharp plans =
        let states =
            [ for plan in plans do
                  try
                      let visit, finish = csharpScan plan
                      let mutable failure = None
                      let checkedVisit compiled =
                          if failure.IsNone then
                              try visit compiled
                              with ex -> failure <- Some ex
                      let checkedFinish () =
                          try
                              match failure with
                              | Some ex -> Error (ex.ToString())
                              | None -> Ok (finish ())
                          with ex -> Error (ex.ToString())
                      yield plan.Guard, Some (plan, FixtureCompilation.overrides plan, checkedVisit), checkedFinish
                  with ex ->
                      yield plan.Guard, None, fun () -> Error (ex.ToString()) ]
        states |> List.choose (fun (_, visit, _) -> visit) |> ProjectCompilation.visitCells
        [ for guard, _, finish in states -> guard, finish () ]

    let private isFSharp guard =
        guard = "scrape-guard" || guard = "scrape-guard-baseline" || guard = "scrape-inputs"

    let private scan (fsharp: bool option) (msbuildPath: string) (outPath: string) =
        let host = hostInfo ()
        let findings, failure =
            try
                use document = JsonDocument.Parse(File.ReadAllText msbuildPath)
                let plan = ProjectCompilation.parsePlan document.RootElement
                if fsharp |> Option.exists (fun expected -> expected <> isFSharp plan.Guard) then
                    failwithf "scan %s sent to the wrong analyzer server" plan.Guard
                match plan.Guard with
                | "scrape-guard" -> ScrapeRules.run plan, None
                | "scrape-guard-baseline" -> ScrapeRules.baseline plan, None
                | "scrape-inputs" -> ScrapeRules.sourceInputFindings plan, None
                | _ ->
                    match scanCSharp [ plan ] |> List.exactlyOne |> snd with
                    | Ok results -> results, None
                    | Error message -> [], Some message
            with ex -> [], Some(ex.ToString())
        HostMemory.collectGarbage ()
        File.WriteAllText(outPath, JsonWrite.response findings host failure)
        if failure.IsSome then 1 else 0

    let private scanBatch (msbuildPath: string) (outPath: string) =
        let host = hostInfo ()
        let results, failure =
            try
                use document = JsonDocument.Parse(File.ReadAllText msbuildPath)
                let plans = [ for element in document.RootElement.EnumerateArray() -> ProjectCompilation.parsePlan element ]
                if plans |> List.exists (fun plan -> isFSharp plan.Guard) then
                    failwith "a C# batch only accepts C# scans"
                scanCSharp plans, None
            with ex -> [], Some(ex.ToString())
        let output = JsonWrite.responseWith [] host failure (fun writer ->
            // Results are index-keyed and in plan order: a fixture family names its guard in every plan.
            writer.WriteStartArray("results")
            for _, result in results do
                writer.WriteStartObject()
                match result with
                | Ok findings -> JsonWrite.writeFindings writer findings
                | Error message -> writer.WriteString("failure", message)
                writer.WriteEndObject()
            writer.WriteEndArray())
        File.WriteAllText(outPath, output)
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
        HostMemory.collectGarbage ()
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

    let private markdownPipeline =
        MarkdownPipelineBuilder().UsePipeTables().UsePreciseSourceLocation().Build()

    let private markdownChildren (node: MarkdownObject) : seq<MarkdownObject> =
        seq {
            match node with
            | :? LeafBlock as leaf when not (isNull leaf.Inline) -> yield leaf.Inline :> MarkdownObject
            | _ ->
                match box node with
                | :? System.Collections.IEnumerable as items ->
                    for item in items do
                        match item with
                        | :? MarkdownObject as child -> yield child
                        | _ -> ()
                | _ -> ()
        }

    let rec private markdownDescendants (node: MarkdownObject) =
        seq {
            for child in markdownChildren node do
                yield child
                yield! markdownDescendants child
        }

    let private inlineText (node: MarkdownObject) =
        let builder = System.Text.StringBuilder()

        let rec visit (item: MarkdownObject) =
            match item with
            | :? LiteralInline as literal -> builder.Append(literal.Content.ToString()) |> ignore
            | :? CodeInline as code -> builder.Append(code.Content) |> ignore
            | :? LineBreakInline -> builder.Append(' ') |> ignore
            | :? AutolinkInline as link -> builder.Append(link.Url) |> ignore
            | :? LeafBlock as leaf when not (isNull leaf.Inline) -> visit leaf.Inline
            | _ ->
                for child in markdownChildren item do
                    visit child

        visit node
        builder.ToString()

    let private writeMarkdown (paths: string list) (outPath: string) =
        use stream = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.Read)
        use writer = new Utf8JsonWriter(stream, JsonWriterOptions(Indented = false))
        writer.WriteStartObject()
        writer.WriteNumber("schema", 1)
        writer.WriteStartArray("files")

        for path in paths do
            let sourceText = File.ReadAllText path
            let document = Markdown.Parse(sourceText, markdownPipeline)
            let headings = ResizeArray<HeadingBlock>()
            let paragraphs = ResizeArray<ParagraphBlock>()
            let tables = ResizeArray<Table>()
            let tableCellNodes = ResizeArray<MarkdownObject>()
            let linkPositions = ResizeArray<MarkdownObject * int * int>()

            for item in markdownDescendants document do
                match item with
                | :? HeadingBlock as heading -> headings.Add heading
                | :? Table as table -> tables.Add table
                | _ -> ()

            for table in tables do
                for row in markdownChildren table do
                    match row with
                    | :? TableRow as tableRow ->
                        let mutable column = 0

                        for cell in markdownChildren tableRow do
                            for node in markdownDescendants cell do
                                tableCellNodes.Add node

                                match node with
                                | :? LinkInline as link -> linkPositions.Add(link, column, tableRow.Line + 1)
                                | :? AutolinkInline as link -> linkPositions.Add(link, column, tableRow.Line + 1)
                                | _ -> ()

                            column <- column + 1
                    | _ -> ()

            for item in markdownDescendants document do
                match item with
                | :? ParagraphBlock as paragraph ->
                    if not (tableCellNodes |> Seq.exists (fun node -> obj.ReferenceEquals(node, paragraph))) then
                        paragraphs.Add paragraph
                | _ -> ()

            writer.WriteStartObject()
            writer.WriteString("path", path)

            let fileName = Path.GetFileName path
            let parentName = Path.GetFileName(Path.GetDirectoryName path)
            let isGoalFile = String.Equals(parentName, "goals", StringComparison.OrdinalIgnoreCase)
            let isDesignFile = String.Equals(fileName, "design.md", StringComparison.OrdinalIgnoreCase)

            let statusWord =
                if isGoalFile then
                    let _, rawWord, _ = ScrapeChecks.readGoalStatus path None
                    rawWord
                else ""

            let tableStatusWords =
                if isDesignFile then
                    let _, _, rows = ScrapeChecks.readGoalStatus path (Some(sourceText, document))
                    Map.ofList rows
                else Map.empty

            writer.WriteString("statusWord", statusWord)
            writer.WriteStartArray("headings")

            for heading in headings do
                writer.WriteStartObject()
                writer.WriteNumber("level", heading.Level)
                writer.WriteNumber("line", heading.Line + 1)
                writer.WriteString("text", inlineText heading)
                writer.WriteEndObject()

            writer.WriteEndArray()
            writer.WriteStartArray("paragraphs")

            for paragraph in paragraphs do
                writer.WriteStartObject()
                writer.WriteNumber("line", paragraph.Line + 1)
                writer.WriteString("text", inlineText paragraph)
                writer.WriteEndObject()

            writer.WriteEndArray()
            writer.WriteStartArray("tables")

            for table in tables do
                let section =
                    headings
                    |> Seq.filter (fun heading -> heading.Line < table.Line)
                    |> Seq.tryLast

                let rows =
                    markdownChildren table
                    |> Seq.choose (function
                        | :? TableRow as row -> Some row
                        | _ -> None)
                    |> Seq.toList

                let header = rows |> List.tryFind (fun row -> row.IsHeader) |> Option.defaultValue (if rows.IsEmpty then null else rows.Head)
                let bodyRows = rows |> List.filter (fun row -> not row.IsHeader)

                writer.WriteStartObject()
                writer.WriteNumber("line", table.Line + 1)
                writer.WriteString("section", section |> Option.map inlineText |> Option.defaultValue "")

                match section with
                | Some heading ->
                    writer.WriteNumber("sectionLevel", heading.Level)
                    writer.WriteNumber("sectionLine", heading.Line + 1)
                | None ->
                    writer.WriteNumber("sectionLevel", 0)
                    writer.WriteNumber("sectionLine", 0)

                writer.WriteNumber("headerLine", if isNull header then 0 else header.Line + 1)
                writer.WriteStartArray("header")

                if not (isNull header) then
                    for cell in markdownChildren header do
                        writer.WriteStringValue(inlineText cell)

                writer.WriteEndArray()
                writer.WriteStartArray("rows")

                for row in bodyRows do
                    writer.WriteStartObject()
                    writer.WriteNumber("line", row.Line + 1)
                    writer.WriteString("statusWord", (match tableStatusWords.TryFind(row.Line + 1) with Some word -> word | None -> ""))
                    writer.WriteStartArray("cells")

                    for cell in markdownChildren row do
                        writer.WriteStartObject()
                        writer.WriteString("text", inlineText cell)
                        writer.WriteStartArray("links")

                        for child in markdownDescendants cell do
                            match child with
                            | :? LinkInline as link -> writer.WriteStringValue(if isNull link.Url then "" else link.Url)
                            | :? AutolinkInline as link -> writer.WriteStringValue(link.Url)
                            | _ -> ()

                        writer.WriteEndArray()

                        writer.WriteStartArray("codes")

                        for child in markdownDescendants cell do
                            match child with
                            | :? CodeInline as code -> writer.WriteStringValue(code.Content)
                            | _ -> ()

                        writer.WriteEndArray()
                        writer.WriteEndObject()

                    writer.WriteEndArray()
                    writer.WriteEndObject()

                writer.WriteEndArray()
                writer.WriteEndObject()

            writer.WriteEndArray()
            writer.WriteStartArray("links")

            for item in markdownDescendants document do
                let addLink (url: string) (image: bool) (definition: bool) (line: int) =
                    let position =
                        linkPositions
                        |> Seq.tryFind (fun (node, _, _) -> obj.ReferenceEquals(node, item))
                        |> Option.map (fun (_, column, rowLine) -> column, rowLine)
                    writer.WriteStartObject()
                    writer.WriteNumber("line", line)
                    writer.WriteString("url", if isNull url then "" else url)
                    writer.WriteBoolean("image", image)
                    writer.WriteBoolean("definition", definition)

                    match position with
                    | Some(column, rowLine) ->
                        writer.WriteNumber("column", column)
                        writer.WriteNumber("rowLine", rowLine)
                    | None ->
                        writer.WriteNumber("column", -1)
                        writer.WriteNumber("rowLine", 0)

                    writer.WriteEndObject()

                match item with
                | :? LinkInline as link -> addLink link.Url link.IsImage false (link.Line + 1)
                | :? AutolinkInline as link -> addLink link.Url false false (link.Line + 1)
                | :? LinkReferenceDefinition as definition -> addLink definition.Url false true (definition.Line + 1)
                | _ -> ()

            writer.WriteEndArray()
            writer.WriteEndObject()

        writer.WriteEndArray()
        writer.WriteEndObject()
        writer.Flush()

    let private runServer directory pipeName fsharp =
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
                        | 1 -> scan (Some fsharp) (Path.Combine(directory, "msbuild.json")) outPath
                        | 2 when fsharp ->
                            writeLoadOrder (reader.ReadString()) outPath
                            0
                        | 3 when not fsharp -> ScanParityRules.run (reader.ReadString()) (reader.ReadString())
                        | 4 when not fsharp -> sourceLiteral (Path.Combine(directory, "msbuild.json")) outPath (reader.ReadBoolean())
                        | 5 when not fsharp ->
                            let count = reader.ReadInt32()
                            let paths = [ for _ in 1 .. count -> reader.ReadString() ]
                            writeMarkdown paths outPath
                            0
                        | 6 when not fsharp -> scanBatch (Path.Combine(directory, "msbuild.json")) outPath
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
            | [| "--server"; directory; pipeName; "csharp" |] -> runServer directory pipeName false
            | [| "--server"; directory; pipeName; "fsharp" |] -> runServer directory pipeName true
            | [| "--parity-comments"; inputPath; outputPath |] -> ScanParityRules.run inputPath outputPath
            | [| _repoRoot; msbuildPath; _rulesPath; outPath |] -> scan None msbuildPath outPath
            | _ ->
                Console.Error.WriteLine "usage: dotnet fsi <loader.fsx> <repo> <msbuild.json> <rules.json> <out.json>"
                2
        with ex ->
            Console.Error.WriteLine(ex.ToString())
            1
