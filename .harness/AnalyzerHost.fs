namespace Ghcp.Harness

open System
open System.Collections.Generic
open System.Diagnostics
open System.IO
open System.Runtime.InteropServices
open System.Text
open System.Text.Json
open System.Threading.Tasks
open System.Xml.Linq
open AnalyzerHostSupport

module AnalyzerHost =
    let private writePlanJson (plan: HostPlan) : string =
        HostJson.encode (fun writer ->
            writer.WriteStartObject()
            writer.WriteString("repoRoot", plan.RepoRoot)
            writer.WriteString("scanRoot", plan.ScanRoot)
            writer.WriteString("guard", plan.Guard)
            writer.WriteBoolean("fixtureMode", plan.FixtureMode)
            writer.WriteStartArray("projects")

            for project in plan.Projects do
                writer.WriteStartObject()
                writer.WriteString("relativePath", project.RelativePath)
                writer.WriteString("fullPath", project.FullPath)
                writer.WriteStartObject("properties")

                for KeyValue(name, value) in project.Properties do
                    writer.WriteString(name, value)

                writer.WriteEndObject()
                writer.WriteStartArray("compile")

                for fullPath, relative, generated in project.CompileFiles do
                    writer.WriteStartObject()
                    writer.WriteString("fullPath", fullPath)
                    writer.WriteString("relativePath", relative)
                    writer.WriteBoolean("generated", generated)
                    writer.WriteEndObject()

                writer.WriteEndArray()
                writer.WriteStartArray("references")

                for path, projectReference, sourceTarget in project.References do
                    writer.WriteStartObject()
                    writer.WriteString("path", path)
                    writer.WriteString("referenceSourceTarget", sourceTarget)

                    match projectReference with
                    | Some value -> writer.WriteString("project", value)
                    | None -> ()

                    writer.WriteEndObject()

                writer.WriteEndArray()
                writer.WriteStartArray("analyzers")

                for analyzer in project.Analyzers do
                    writer.WriteStringValue analyzer

                writer.WriteEndArray()
                writer.WriteStartArray("editorConfigFiles")

                for editorConfig in project.EditorConfigFiles do
                    writer.WriteStringValue editorConfig

                writer.WriteEndArray()
                writer.WriteEndObject()

            writer.WriteEndArray()
            writer.WriteStartArray("files")

            for file in plan.Files do
                writer.WriteStartObject()
                writer.WriteString("fullPath", file.FullPath)
                writer.WriteString("relativePath", file.RelativePath)
                writer.WriteString("area", file.Area)
                writer.WriteString("kind", file.Kind)
                writer.WriteBoolean("isPlatformFile", file.IsPlatformFile)

                match file.Owner with
                | Some owner -> writer.WriteString("owner", owner)
                | None -> ()

                writer.WriteEndObject()

            writer.WriteEndArray()
            writer.WriteStartArray("evaluations")

            for project, noWarn, warningsNotAsErrors in plan.Evaluations do
                writer.WriteStartObject()
                writer.WriteString("project", project)
                writer.WriteString("NoWarn", noWarn)
                writer.WriteString("WarningsNotAsErrors", warningsNotAsErrors)
                writer.WriteEndObject()

            writer.WriteEndArray()
            writer.WriteStartArray("bannedBaseLines")

            for line in plan.BannedBaseLines do
                writer.WriteStringValue line

            writer.WriteEndArray()
            writer.WriteStartArray("fsharpProjects")

            for project in plan.FSharpProjects do
                writer.WriteStartObject()
                writer.WriteString("relativePath", project.RelativePath)
                writer.WriteString("fullPath", project.FullPath)
                writer.WriteStartArray("compileFiles")

                for file in project.CompileFiles do
                    writer.WriteStringValue file

                writer.WriteEndArray()
                writer.WriteStartArray("references")

                for reference in project.References do
                    writer.WriteStringValue reference

                writer.WriteEndArray()
                writer.WriteStartArray("defines")

                for define in project.Defines do
                    writer.WriteStringValue define

                writer.WriteEndArray()
                writer.WriteEndObject()

            writer.WriteEndArray()
            writer.WriteEndObject())

    let private loaderSourceFiles (root: string) : string list =
        let projectPath = Path.Combine(root, AnalyzersProject)
        let projectDirectory = Path.GetDirectoryName projectPath
        let document = XDocument.Load(projectPath)

        [ for element in document.Descendants() do
              if String.Equals(element.Name.LocalName, "Compile", StringComparison.Ordinal) then
                  match element.Attribute(XName.Get "Include") with
                  | null -> ()
                  | attribute ->
                      let compilePath = attribute.Value

                      if not (String.IsNullOrEmpty compilePath) then
                          yield Path.GetFullPath(Path.Combine(projectDirectory, compilePath)) ]

    let writeLoader (root: string) (roslynTargetsPath: string) : string =
        let sdkDirectory = Path.GetDirectoryName(Path.GetFullPath roslynTargetsPath)
        let roslynDirectory = Path.GetFullPath(roslynTargetsPath)
        let roslynCore = Path.Combine(roslynDirectory, "bincore", "Microsoft.CodeAnalysis.dll")
        let roslynCSharp = Path.Combine(roslynDirectory, "bincore", "Microsoft.CodeAnalysis.CSharp.dll")
        let fcsPath = Path.Combine(sdkDirectory, "FSharp", "FSharp.Compiler.Service.dll")
        let assetsPath = Path.Combine(root, ".harness", "analyzers", "obj", "project.assets.json")

        let markdigPath =
            use document = JsonDocument.Parse(File.ReadAllText assetsPath)
            let rootElement = document.RootElement
            let folders = ResizeArray<string>()

            match rootElement.TryGetProperty "packageFolders" with
            | true, folderElement when folderElement.ValueKind = JsonValueKind.Object ->
                for property in folderElement.EnumerateObject() do
                    folders.Add property.Name
            | _ -> ()

            let mutable libraryPath = ""

            match rootElement.TryGetProperty "libraries" with
            | true, libraries when libraries.ValueKind = JsonValueKind.Object ->
                match libraries.TryGetProperty MarkdigLibrary with
                | true, library ->
                    match library.TryGetProperty "path" with
                    | true, value when value.ValueKind = JsonValueKind.String -> libraryPath <- value.GetString()
                    | _ -> ()
                | _ -> ()
            | _ -> ()

            let mutable compileRelative = ""

            match rootElement.TryGetProperty "targets" with
            | true, targets when targets.ValueKind = JsonValueKind.Object ->
                for target in targets.EnumerateObject() do
                    if String.IsNullOrEmpty compileRelative then
                        match target.Value.TryGetProperty MarkdigLibrary with
                        | true, library ->
                            match library.TryGetProperty "compile" with
                            | true, compile when compile.ValueKind = JsonValueKind.Object ->
                                for asset in compile.EnumerateObject() do
                                    if String.IsNullOrEmpty compileRelative then
                                        compileRelative <- asset.Name
                            | _ -> ()
                        | _ -> ()
            | _ -> ()

            folders
            |> Seq.map (fun folder -> Path.GetFullPath(Path.Combine(folder, libraryPath, compileRelative)))
            |> Seq.tryFind (fun candidate -> File.Exists candidate)
            |> Option.defaultValue (Path.Combine(Path.GetTempPath(), libraryPath, compileRelative))

        let loadFiles = loaderSourceFiles root

        let lines =
            [ yield "#r \"System.Net.ServerSentEvents\""
              yield sprintf "#r %s" (JsonSerializer.Serialize(roslynCore))
              yield sprintf "#r %s" (JsonSerializer.Serialize(roslynCSharp))
              yield sprintf "#r %s" (JsonSerializer.Serialize(fcsPath))
              yield "#r \"FSharp.Compiler.Service\""
              yield sprintf "#r %s" (JsonSerializer.Serialize(markdigPath))
              for file in loadFiles do
                  yield sprintf "#load %s" (JsonSerializer.Serialize(file))
              yield "open System"
              yield "let exitCode = Ghcp.Harness.HostMain.run (fsi.CommandLineArgs |> Array.skip 1)"
              yield "exit exitCode" ]

        String.Join("\n", lines) + "\n"

    let private expectedSdkFromQuery (query: ProjectQuery) : (string * string) option =
        match query.Properties.TryFind "RoslynTargetsPath", query.Properties.TryFind "NETCoreSdkVersion" with
        | Some roslynPath, Some sdkVersion when not (String.IsNullOrEmpty roslynPath) && not (String.IsNullOrEmpty sdkVersion) ->
            let normalized = Path.GetFullPath roslynPath
            let sdkDirectory = Path.GetDirectoryName normalized
            Some(sdkDirectory, sdkVersion)
        | _ -> None

    let checkHostIdentity (root: string) (query: ProjectQuery option) (identity: HostIdentity) : HostFinding list =
        let expected =
            match query with
            | Some value -> expectedSdkFromQuery value
            | None -> None

        match expected with
        | None -> []
        | Some(sdkDirectory, sdkVersion) ->
            let problems = ResizeArray<HostFinding>()

            if
                not (
                    String.Equals(Path.GetFileName sdkDirectory, sdkVersion, StringComparison.Ordinal)
                    && String.Equals(Path.GetFileName(Path.GetDirectoryName identity.FcsPath), "FSharp", StringComparison.Ordinal)
                    && String.Equals(
                        Path.GetFullPath identity.FcsPath,
                        Path.GetFullPath(Path.Combine(sdkDirectory, "FSharp", "FSharp.Compiler.Service.dll")),
                        pathComparison
                    )
                    && String.Equals(
                        Path.GetFullPath(Path.GetDirectoryName identity.RoslynPath),
                        Path.GetFullPath(Path.Combine(sdkDirectory, "Roslyn", "bincore")),
                        pathComparison
                    )
                    && String.Equals(identity.Sdk, sdkVersion, StringComparison.Ordinal)
                )
            then
                problems.Add
                    { Rule = "SCAN.sdk-mismatch"
                      Path = ".harness/analyzers"
                      Line = 0
                      Message =
                        sprintf
                            "child host sdk=%s roslyn=%s fcs=%s expected sdk=%s"
                            identity.Sdk
                            identity.RoslynPath
                            identity.FcsPath
                            sdkVersion }

            List.ofSeq problems

    let private parseResponse (json: string) : HostFinding list * HostIdentity * string option =
        use document = JsonDocument.Parse json
        let root = document.RootElement

        let findings =
            match HostJson.tryProperty "findings" root with
            | Some value when value.ValueKind = JsonValueKind.Array ->
                [ for item in value.EnumerateArray() do
                      yield
                          { Rule = HostJson.stringOr "rule" "" item
                            Path = HostJson.stringOr "path" "" item
                            Line = HostJson.intOr "line" 0 item
                            Message = HostJson.stringOr "message" "" item } ]
            | _ -> []

        let host = HostJson.tryProperty "host" root

        let identity =
            match host with
            | Some value ->
                { Roslyn = HostJson.stringOr "roslyn" "" value
                  RoslynPath = HostJson.stringOr "roslynPath" "" value
                  Fcs = HostJson.stringOr "fcs" "" value
                  FcsPath = HostJson.stringOr "fcsPath" "" value
                  Sdk = HostJson.stringOr "sdk" "" value
                  RuntimeDir = HostJson.stringOr "runtimeDir" "" value }
            | None ->
                { Roslyn = ""
                  RoslynPath = ""
                  Fcs = ""
                  FcsPath = ""
                  Sdk = ""
                  RuntimeDir = "" }

        findings, identity, HostJson.stringProperty "failure" root

    let missingOutFinding (exitCode: int) (output: string) : HostFinding list =
        [ { Rule = "SCAN.host"
            Path = ".harness/analyzers"
            Line = 0
            Message = sprintf "analyzer host produced no out.json (exit %d): %s" exitCode output } ]

    let private runChild
        (root: string)
        (guard: string)
        (planJson: string)
        (roslynTargetsPath: string)
        : Result<HostFinding list * HostIdentity, HostFinding list> =
        let tempDirectory = Directory.CreateTempSubdirectory("ghcp-scan-").FullName

        try
            let loaderPath = Path.Combine(tempDirectory, "loader.fsx")
            let msbuildPath = Path.Combine(tempDirectory, "msbuild.json")
            let rulesPath = Path.Combine(tempDirectory, "rules.json")
            let outPath = Path.Combine(tempDirectory, "out.json")

            File.WriteAllText(loaderPath, writeLoader root roslynTargetsPath)
            File.WriteAllText(msbuildPath, planJson)

            File.WriteAllText(
                rulesPath,
                HostJson.encode (fun writer ->
                    writer.WriteStartObject()
                    writer.WriteString("guard", guard)
                    writer.WriteEndObject())
            )

            let result =
                Proc.runCapture
                    root
                    DotNet.environment
                    (Some(TimeSpan.FromMinutes 5.0))
                    "dotnet"
                    [ "fsi"; loaderPath; root; msbuildPath; rulesPath; outPath ]

            if not (File.Exists outPath) then
                Error(missingOutFinding result.ExitCode (Output.combined result.Stdout result.Stderr))
            else
                try
                    let findings, identity, failure = parseResponse (File.ReadAllText outPath)

                    match failure with
                    | Some message ->
                        Error(
                            { Rule = "SCAN.host"
                              Path = ".harness/analyzers"
                              Line = 0
                              Message = message }
                            :: findings
                        )
                    | None when result.ExitCode <> 0 ->
                        Error(
                            { Rule = "SCAN.host"
                              Path = ".harness/analyzers"
                              Line = 0
                              Message = sprintf "analyzer host exited %d" result.ExitCode }
                            :: findings
                        )
                    | None -> Ok(findings, identity)
                with ex ->
                    Error
                        [ { Rule = "SCAN.host"
                            Path = ".harness/analyzers"
                            Line = 0
                            Message = sprintf "analyzer host output parse failed: %s" ex.Message } ]
        finally
            try
                Directory.Delete(tempDirectory, recursive = true)
            with _ ->
                ()

    let private startServer (root: string) (roslynTargetsPath: string) : Result<ServerState, string> =
        let tempDirectory = Directory.CreateTempSubdirectory("ghcp-scan-").FullName
        let loaderPath = Path.Combine(tempDirectory, "loader.fsx")

        try
            File.WriteAllText(loaderPath, writeLoader root roslynTargetsPath)
            let info = ProcessStartInfo "dotnet"
            info.WorkingDirectory <- root
            info.UseShellExecute <- false
            info.RedirectStandardInput <- true
            info.RedirectStandardOutput <- true
            info.RedirectStandardError <- true
            info.ArgumentList.Add "fsi"
            info.ArgumentList.Add loaderPath
            info.ArgumentList.Add "--server"

            for key, value in DotNet.environment do
                match value with
                | Some text -> info.Environment.[key] <- text
                | None -> info.Environment.Remove key |> ignore

            let proc = new Process()
            proc.StartInfo <- info

            if not (proc.Start()) then
                Error "failed to start analyzer host"
            else
                let errors = StringBuilder()
                let errorReader = proc.StandardError

                let errorTask =
                    Task.Run(fun () ->
                        let mutable line = errorReader.ReadLine()

                        while not (isNull line) do
                            lock errors (fun () -> errors.AppendLine line |> ignore)
                            line <- errorReader.ReadLine())

                let reader = proc.StandardOutput
                let readyTask : Task<string> = reader.ReadLineAsync()

                let ready =
                    try
                        readyTask.Wait(TimeSpan.FromMinutes 3.0)
                    with _ ->
                        false

                let readyLine = if ready then readyTask.Result else null

                if not (String.Equals(readyLine, "READY", StringComparison.Ordinal)) then
                    let stderr = lock errors (fun () -> errors.ToString())

                    try
                        proc.Kill(true)
                        proc.Dispose()
                    with _ ->
                        ()

                    Error(sprintf "analyzer host did not start: %s" stderr)
                else
                    let state =
                        { Process = proc
                          Writer = proc.StandardInput
                          Reader = reader
                          Errors = errors
                          ErrorTask = errorTask }

                    servers.[root] <- state
                    Ok state
        finally
            try
                Directory.Delete(tempDirectory, recursive = true)
            with _ ->
                ()

    let private ensureServer (root: string) (roslynTargetsPath: string) : Result<ServerState, string> =
        match servers.TryGetValue root with
        | true, state when not state.Process.HasExited -> Ok state
        | true, _ ->
            stopServer root
            startServer root roslynTargetsPath
        | _ -> startServer root roslynTargetsPath

    let private runServerRequest
        (root: string)
        (planJson: string)
        (roslynTargetsPath: string)
        : Result<HostFinding list * HostIdentity, HostFinding list> =
        match ensureServer root roslynTargetsPath with
        | Error message ->
            Error
                [ { Rule = "SCAN.host"
                    Path = ".harness/analyzers"
                    Line = 0
                    Message = message } ]
        | Ok state ->
            try
                state.Writer.WriteLine planJson
                state.Writer.Flush()
                let responseTask : Task<string> = state.Reader.ReadLineAsync()
                let completed = responseTask.Wait(TimeSpan.FromMinutes 5.0)
                let line = if completed then responseTask.Result else null

                if isNull line then
                    let stderr = lock state.Errors (fun () -> state.Errors.ToString())
                    stopServer root

                    Error
                        [ { Rule = "SCAN.host"
                            Path = ".harness/analyzers"
                            Line = 0
                            Message = sprintf "analyzer host closed stdout: %s" stderr } ]
                else
                    let findings, identity, failure = parseResponse line

                    match failure with
                    | Some message ->
                        Error(
                            { Rule = "SCAN.host"
                              Path = ".harness/analyzers"
                              Line = 0
                              Message = message }
                            :: findings
                        )
                    | None -> Ok(findings, identity)
            with ex ->
                stopServer root

                Error
                    [ { Rule = "SCAN.host"
                        Path = ".harness/analyzers"
                        Line = 0
                        Message = sprintf "analyzer host request failed: %s" ex.Message } ]

    let private runScanWithIdentity (root: string) (guard: string) : HostFinding list * HostIdentity option =
        let resolvedRoot = Path.GetFullPath root
        let repoRoot =
            match Repo.tryFindRootFrom resolvedRoot with
            | Some value -> value
            | None -> resolvedRoot

        let fixtureRoot =
            if samePath repoRoot resolvedRoot then
                repoRoot
            else
                resolvedRoot

        let fixtureMode = not (samePath repoRoot fixtureRoot)
        let harnessFindings = ensureHarnessRestored repoRoot
        let nodes = loadProjectNodes repoRoot
        let files = buildFilePlans repoRoot fixtureRoot fixtureMode nodes guard

        let ownerPaths =
            if guard = "banned" || guard = "banned-api" || (not fixtureMode && (guard = "dependency-guard")) then
                nodes |> List.map (fun node -> node.FullPath)
            else
                files
                |> List.choose (fun file -> file.Owner)
                |> List.choose (fun ownerRelative ->
                    nodes
                    |> List.tryFind (fun node -> String.Equals(node.RelativePath, ownerRelative, StringComparison.Ordinal)))
                |> List.map (fun node -> node.FullPath)
                |> List.distinct

        let ownerPaths =
            if not ownerPaths.IsEmpty then
                ownerPaths
            elif isScrapeGuard guard then
                nodes
                |> List.filter (fun node -> String.Equals(node.RelativePath, "src/Ghcp/Ghcp.csproj", StringComparison.Ordinal))
                |> List.map (fun node -> node.FullPath)
            elif not fixtureMode then
                ownerPaths
            else
                nodes
                |> List.filter (fun node -> String.Equals(node.RelativePath, "src/Ghcp/Ghcp.csproj", StringComparison.Ordinal))
                |> List.map (fun node -> node.FullPath)

        let orderedNodes = closureOf nodes ownerPaths |> orderNodes

        let restoreFindings = ResizeArray<HostFinding>()
        let queryResults = ResizeArray<ProjectQuery>()

        for node in orderedNodes do
            match ensureRestored repoRoot node.RelativePath with
            | Error message ->
                restoreFindings.Add
                    { Rule = "SCAN.restore"
                      Path = node.RelativePath
                      Line = 0
                      Message = message }
            | Ok() ->
                match queryProject repoRoot node.FullPath with
                | Error message ->
                    restoreFindings.Add
                        { Rule = "SCAN.host"
                          Path = node.RelativePath
                          Line = 0
                          Message = message }
                | Ok query -> queryResults.Add query

        let evaluations =
            if guard = "banned" || guard = "banned-api" then
                [ for query in queryResults do
                      match evaluatedProperties repoRoot query.RelativePath with
                      | Ok values ->
                          let noWarn = values |> Map.tryFind "NoWarn" |> Option.defaultValue ""
                          let warnings = values |> Map.tryFind "WarningsNotAsErrors" |> Option.defaultValue ""
                          yield query.RelativePath, noWarn, warnings
                      | Error _ -> () ]
            else
                []

        let bannedBaseLines : string list =
            if fixtureMode then
                let relative = ".harness/banned-base-lines.txt"

                if File.Exists(Path.Combine(fixtureRoot, relative)) then
                    HarnessList.read (HarnessList.file fixtureRoot relative)
                else
                    []
            else
                []

        let fsharpProjects = ResizeArray<HostFSharpProject>()

        if isScrapeGuard guard then
            for relative in [ ".harness/Ghcp.Harness.fsproj"; ".harness/analyzers/Ghcp.HarnessAnalyzers.fsproj" ] do
                match queryFSharpProject repoRoot relative with
                | Ok project -> fsharpProjects.Add project
                | Error message ->
                    restoreFindings.Add
                        { Rule = "SCAN.host"
                          Path = relative
                          Line = 0
                          Message = message }

        let plan : HostPlan =
            { RepoRoot = repoRoot
              ScanRoot = fixtureRoot
              Guard = guard
              FixtureMode = fixtureMode
              Projects = List.ofSeq queryResults
              Files = files
              Evaluations = evaluations
              BannedBaseLines = bannedBaseLines
              FSharpProjects = List.ofSeq fsharpProjects }

        let firstQuery = queryResults |> Seq.tryHead

        let roslynTargets =
            firstQuery
            |> Option.bind (fun query -> query.Properties.TryFind "RoslynTargetsPath")

        match roslynTargets with
        | None ->
            let existing = harnessFindings @ List.ofSeq restoreFindings

            let withError =
                existing
                @ [ { Rule = "SCAN.host"
                      Path = if existing.IsEmpty then ".harness/analyzers" else existing.Head.Path
                      Line = 0
                      Message = "no MSBuild query supplied RoslynTargetsPath" } ]

            withError, None
        | Some roslynPath ->
            let planJson = writePlanJson plan

            match runServerRequest repoRoot planJson roslynPath with
            | Error findings -> (harnessFindings @ List.ofSeq restoreFindings @ findings), None
            | Ok(findings, identity) ->
                let sdkFindings = checkHostIdentity repoRoot firstQuery identity
                (harnessFindings @ List.ofSeq restoreFindings @ sdkFindings @ findings), Some identity

    let private runScan (root: string) (guard: string) : HostFinding list =
        runScanWithIdentity root guard |> fst

    let scan (root: string) (guard: string) : HostFinding list =
        match guard with
        | "trust-guard"
        | "platform-guard"
        | "secret-log-guard"
        | "dependency-guard"
        | "banned"
        | "banned-api" -> runScan root guard
        | "scrape-guard" -> runScan root guard
        | "scan-host" -> runScan root guard
        | _ -> []

    let scanHost (root: string) : HostFinding list * HostIdentity =
        let findings, identity = runScanWithIdentity root "scan-host"

        let fallback =
            { Roslyn = ""
              RoslynPath = ""
              Fcs = ""
              FcsPath = ""
              Sdk = ""
              RuntimeDir = "" }

        findings, Option.defaultValue fallback identity

    let scrapeBaseline (root: string) : int =
        let findings, _ = runScanWithIdentity root "scrape-guard-baseline"
        let baselines =
            findings
            |> List.filter (fun finding -> String.Equals(finding.Rule, "BASELINE", StringComparison.Ordinal))

        let schedule =
            [ "EvidenceGuard", "0002e"
              "EvidenceLog", "0002e"
              "EvidenceLifecycle", "0002e"
              "DotNet", "0002e"
              "TestEgress", "0002e"
              "AotTests", "0002e"
              "SelfTestEvidence", "0002e"
              "NamingGuard", "0002f"
              "SliceDepsGuard", "0002f"
              "CSharpDeclarations", "0002f"
              "WorkflowGuard", "0002f"
              "HarnessCompile", "0002f"
              "Publish", "0002f"
              "Smoke", "0002f"
              "SmokeSupport", "0002f"
              "SmokeChat", "0002f"
              "LocGuard", "0002f"
              "Repo", "0002f"
              "Output", "0002f"
              "SelfTest", "0002f"
              "FileTypeGuard", "0002f"
              "Cli", "0002f"
              "BenchReport", "0002f"
              "BenchMacro", "0002f"
              "BenchMicro", "0002f"
              "MsBuild", "0002f"
              "Proc", "0002f"
              "LockfileGuard", "0002f" ]
            |> Map.ofList

        let byModule =
            baselines
            |> List.groupBy (fun finding -> finding.Path)
            |> List.sortBy fst

        let json =
            HostJson.encode (fun writer ->
                writer.WriteStartObject()
                writer.WriteNumber("schema", 1)
                writer.WriteStartArray("waivers")

                for moduleName, items in byModule do
                    match schedule.TryFind moduleName with
                    | Some until ->
                        writer.WriteStartObject()
                        writer.WriteString("module", moduleName)
                        writer.WriteString("kind", "temporary")
                        writer.WriteString("until", until)
                        writer.WriteString("reason", "temporary parser-rule waiver until the scheduled migration goal")
                        writer.WriteString("decision", "waiver-schedule")
                        writer.WriteStartObject("uses")

                        for item in items |> List.sortBy (fun finding -> finding.Message) do
                            writer.WriteNumber(item.Message, item.Line)

                        writer.WriteEndObject()
                        writer.WriteEndObject()
                    | None -> ()
                writer.WriteStartObject()
                writer.WriteString("kind", "temporary")
                writer.WriteString("channel", "rs0030")
                writer.WriteString("member", "Ghcp.CodecTests.Platform.WinRtAbiTests.ReadInterop")
                writer.WriteString("until", "0002f")
                writer.WriteString("reason", "temporary parity waiver until WinRT interop header parsing moves to ast-grep")
                writer.WriteString("decision", "waiver-schedule")
                writer.WriteEndObject()
                for file in
                    [ ".harness/loc-ratchet.txt"
                      ".harness/slice-dependencies.txt"
                      ".harness/evidence-legacy.txt" ] do
                    writer.WriteStartObject()
                    writer.WriteString("kind", "temporary")
                    writer.WriteString("channel", "list-format")
                    writer.WriteString("file", file)
                    writer.WriteString("until", "0002f")
                    writer.WriteString("reason", "temporary parser-rule list-format waiver until the list moves to JSON")
                    writer.WriteString("decision", "waiver-schedule")
                    writer.WriteEndObject()
                writer.WriteEndArray()
                writer.WriteEndObject())

        let path = Path.Combine(root, ".harness", "scrape-waivers.json")
        Directory.CreateDirectory(Path.GetDirectoryName path) |> ignore
        File.WriteAllText(path, json)

        let unscheduled =
            byModule
            |> List.filter (fun (moduleName, _) -> not (schedule.ContainsKey moduleName))

        for moduleName, items in unscheduled do
            Console.Out.WriteLine(
                sprintf
                    "unwaived module %s: %d banned-use record(s)"
                    moduleName
                    items.Length
            )

        if unscheduled.IsEmpty then 0 else 1

    let summary (root: string) (guard: string) : string =
        match guard with
        | "trust-guard" ->
            let count = ensureFiles root guard |> List.filter (fun file -> String.Equals(file.Kind, "cs", StringComparison.Ordinal)) |> List.length
            sprintf "%d C# files" count
        | "platform-guard"
        | "secret-log-guard" ->
            let count = ensureFiles root guard |> List.filter (fun file -> String.Equals(file.Kind, "cs", StringComparison.Ordinal)) |> List.length
            sprintf "%d C# files" count
        | "dependency-guard" -> "source half: C#, XML and lock files"
        | _ -> ""
