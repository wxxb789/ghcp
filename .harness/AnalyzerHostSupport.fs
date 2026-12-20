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

type ProjectQuery =
    { FullPath: string
      RelativePath: string
      Properties: Map<string, string>
      CompileFiles: (string * string * bool) list
      References: (string * string option * string) list
      Analyzers: string list
      EditorConfigFiles: string list }

type ProjectNode =
    { FullPath: string
      RelativePath: string
      DirectoryRelative: string
      References: string list }

type HostFilePlan =
    { FullPath: string
      RelativePath: string
      Area: string
      Kind: string
      Owner: string option
      IsPlatformFile: bool }

type HostFSharpProject =
    { RelativePath: string
      FullPath: string
      CompileFiles: string list
      References: string list
      Defines: string list }

type HostPlan =
    { RepoRoot: string
      ScanRoot: string
      Guard: string
      FixtureMode: bool
      Projects: ProjectQuery list
      Files: HostFilePlan list
      Evaluations: (string * string * string) list
      BannedBaseLines: string list
      FSharpProjects: HostFSharpProject list }

module AnalyzerHostSupport =

    [<Literal>]
    let AnalyzersProject = ".harness/analyzers/Ghcp.HarnessAnalyzers.fsproj"

    [<Literal>]
    let HarnessProject = ".harness/Ghcp.Harness.fsproj"

    [<Literal>]
    let MarkdigLibrary = "Markdig/0.41.3"

    let restored = Dictionary<string, Result<unit, string>>(StringComparer.Ordinal)
    let queries = Dictionary<string, Result<ProjectQuery, string>>(StringComparer.Ordinal)
    let projectNodesCache = Dictionary<string, ProjectNode list>(StringComparer.Ordinal)
    let harnessRestored = Dictionary<string, HostFinding list>(StringComparer.Ordinal)
    let evalCache = Dictionary<string, Result<Map<string, string>, string>>(StringComparer.Ordinal)
    let evalItemCache = Dictionary<string, Result<(string * string) list, string>>(StringComparer.Ordinal)
    let fsharpProjectCache = Dictionary<string, Result<HostFSharpProject, string>>(StringComparer.Ordinal)

    type ServerState =
        { Process: Process
          Writer: StreamWriter
          Reader: StreamReader
          Errors: StringBuilder
          ErrorTask: Task }

    let servers = Dictionary<string, ServerState>(StringComparer.Ordinal)

    let stopServer (root: string) =
        match servers.TryGetValue root with
        | true, state ->
            servers.Remove root |> ignore

            try
                if not state.Process.HasExited then
                    state.Process.Kill(true)

                state.Process.Dispose()
            with _ -> ()
        | _ -> ()

    do
        AppDomain.CurrentDomain.ProcessExit.Add(fun _ ->
            for key in List.ofSeq servers.Keys do
                stopServer key)

    let pathComparison =
        if OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() then
            StringComparison.OrdinalIgnoreCase
        else
            StringComparison.Ordinal

    let samePath (left: string) (right: string) : bool =
        String.Equals(Path.GetFullPath left, Path.GetFullPath right, pathComparison)

    let isScrapeGuard (guard: string) : bool =
        String.Equals(guard, "scrape-guard", StringComparison.Ordinal)
        || String.Equals(guard, "scrape-guard-baseline", StringComparison.Ordinal)

    let relativePath (root: string) (fullPath: string) : string =
        PathText.relative (RepoPath.wrap root) (RepoPath.wrap (Path.GetFullPath fullPath))

    let firstSegment (relativePath: string) : string =
        match PathText.segments (RepoPath.wrap relativePath) with
        | head :: _ -> head
        | [] -> ""

    let segments (relativePath: string) : string list =
        PathText.segments (RepoPath.wrap relativePath)

    let isPlatformFile (relativePath: string) : bool =
        let areas = set [ "src"; "tools"; "tests"; "bench" ]

        match segments relativePath with
        | area :: _project :: third :: _ ->
            areas.Contains area && String.Equals(third, "Platform", StringComparison.Ordinal)
        | _ -> false

    let isUnderSegments (directorySegments: string list) (fileSegments: string list) : bool =
        let rec prefix left right =
            match left, right with
            | [], _ -> true
            | x :: xs, y :: ys -> String.Equals(x, y, StringComparison.Ordinal) && prefix xs ys
            | _ -> false

        prefix directorySegments fileSegments

    let readRestoreResult (root: string) (relativePath: string) (fullPath: string) : Result<unit, string> =
        match restored.TryGetValue fullPath with
        | true, cached -> cached
        | _ ->
            let result =
                Proc.runCapture
                    root
                    DotNet.environment
                    (Some(TimeSpan.FromMinutes 10.0))
                    "dotnet"
                    [ "restore"; fullPath; "--locked-mode" ]

            let outcome =
                if result.ExitCode = 0 then
                    Ok()
                else
                    let detail = Output.combined result.Stdout result.Stderr
                    Error(sprintf "SCAN.restore %s exit %d: %s" relativePath result.ExitCode detail)

            restored.[fullPath] <- outcome
            outcome

    let ensureRestored (root: string) (relativePath: string) : Result<unit, string> =
        let fullPath = Path.GetFullPath(Path.Combine(root, relativePath))
        readRestoreResult root relativePath fullPath

    let ensureHarnessRestored (root: string) : HostFinding list =
        match harnessRestored.TryGetValue root with
        | true, cached -> cached
        | _ ->
            let findings = ResizeArray<HostFinding>()

            for relativePath in [ AnalyzersProject; HarnessProject ] do
                let fullPath = Path.GetFullPath(Path.Combine(root, relativePath))

                let outcome =
                    if not (File.Exists fullPath) then
                        Error(sprintf "SCAN.restore %s missing" relativePath)
                    else
                        readRestoreResult root relativePath fullPath

                match outcome with
                | Error message ->
                    findings.Add
                        { Rule = "SCAN.restore"
                          Path = relativePath
                          Line = 0
                          Message = message }
                | Ok() -> ()

            let cached = List.ofSeq findings
            harnessRestored.[root] <- cached
            cached

    let parseMsBuildJson (root: string) (projectFullPath: string) (json: string) : ProjectQuery =
        use document = JsonDocument.Parse json
        let rootElement = document.RootElement
        let relative = relativePath root projectFullPath

        let propertyMap =
            match rootElement.TryGetProperty "Properties" with
            | true, properties when properties.ValueKind = JsonValueKind.Object ->
                [ for property in properties.EnumerateObject() do
                      let value =
                          if property.Value.ValueKind = JsonValueKind.String then
                              property.Value.GetString()
                          else
                              ""

                      yield property.Name, value ]
                |> Map.ofList
            | _ -> Map.empty

        let items (name: string) : JsonElement list =
            match rootElement.TryGetProperty "Items" with
            | true, allItems when allItems.ValueKind = JsonValueKind.Object ->
                match allItems.TryGetProperty name with
                | true, values when values.ValueKind = JsonValueKind.Array ->
                    [ for value in values.EnumerateArray() -> value ]
                | _ -> []
            | _ -> []

        let stringOfItem (item: JsonElement) (name: string) : string =
            match item.TryGetProperty name with
            | true, value when value.ValueKind = JsonValueKind.String -> value.GetString()
            | _ -> ""

        let fullPathOfItem (item: JsonElement) : string =
            let full = stringOfItem item "FullPath"

            if String.IsNullOrEmpty full then
                stringOfItem item "Identity"
            else
                full

        let compileItems =
            items "Compile"
            |> List.choose (fun item ->
                let full = fullPathOfItem item

                if String.IsNullOrEmpty full then
                    None
                else
                    let relative = relativePath root full
                    let generated = PathText.segments (RepoPath.wrap relative) |> List.contains "obj"
                    Some(full, relative, generated))

        let references =
            items "ReferencePathWithRefAssemblies"
            |> List.map (fun item ->
                let path = fullPathOfItem item
                let sourceTarget = stringOfItem item "ReferenceSourceTarget"
                let projectPath = stringOfItem item "MSBuildSourceProjectFile"

                let projectReference =
                    if String.Equals(sourceTarget, "ProjectReference", StringComparison.Ordinal) && not (String.IsNullOrEmpty projectPath) then
                        Some(Path.GetFullPath projectPath)
                    else
                        None

                path, projectReference, sourceTarget)

        let analyzers =
            items "Analyzer"
            |> List.map fullPathOfItem
            |> List.filter (fun path -> not (String.IsNullOrEmpty path))

        let editorConfigs =
            items "EditorConfigFiles"
            |> List.map (fun item -> stringOfItem item "Identity")
            |> List.filter (fun path -> not (String.IsNullOrEmpty path))

        { FullPath = projectFullPath
          RelativePath = relative
          Properties = propertyMap
          CompileFiles = compileItems
          References = references
          Analyzers = analyzers
          EditorConfigFiles = editorConfigs }

    let queryArguments (projectFullPath: string) : string list =
        [ "msbuild"
          projectFullPath
          "-nologo"
          "-nr:false"
          "-t:GenerateAssemblyInfo;ResolveReferences;FindReferenceAssembliesForReferences;GenerateGlobalUsings;GenerateMSBuildEditorConfigFile"
          "-getItem:Compile,ReferencePathWithRefAssemblies,Analyzer,EditorConfigFiles"
          "-getProperty:DefineConstants,LangVersion,MaxSupportedLangVersion,Features,InterceptorsPreviewNamespaces,Nullable,AllowUnsafeBlocks,TreatWarningsAsErrors,WarningsAsErrors,NoWarn,RoslynTargetsPath,NETCoreSdkVersion"
          "-p:BuildProjectReferences=false" ]

    let runMsBuildQuery (root: string) (projectFullPath: string) : Result<string, string> =
        let result =
            Proc.runCapture
                root
                DotNet.environment
                (Some(TimeSpan.FromMinutes 5.0))
                "dotnet"
                (queryArguments projectFullPath)

        if result.ExitCode <> 0 then
            Error(sprintf "msbuild query exited %d: %s" result.ExitCode (Output.combined result.Stdout result.Stderr))
        else
            Ok result.Stdout

    let queryProject (root: string) (projectFullPath: string) : Result<ProjectQuery, string> =
        match queries.TryGetValue projectFullPath with
        | true, cached -> cached
        | _ ->
            let outcome =
                match ensureRestored root (relativePath root projectFullPath) with
                | Error message -> Error message
                | Ok() ->
                    match runMsBuildQuery root projectFullPath with
                    | Error message -> Error message
                    | Ok json ->
                        try
                            Ok(parseMsBuildJson root projectFullPath json)
                        with ex ->
                            Error(sprintf "msbuild JSON parse failed: %s" ex.Message)

            queries.[projectFullPath] <- outcome
            outcome

    let queryFSharpProject (root: string) (relativePath: string) : Result<HostFSharpProject, string> =
        let fullPath = Path.GetFullPath(Path.Combine(root, relativePath))

        match fsharpProjectCache.TryGetValue fullPath with
        | true, cached -> cached
        | _ ->
            let outcome =
                match ensureRestored root relativePath with
                | Error message -> Error message
                | Ok() ->
                    let result =
                        Proc.runCapture
                            root
                            DotNet.environment
                            (Some(TimeSpan.FromMinutes 5.0))
                            "dotnet"
                            [ "msbuild"
                              fullPath
                              "-nologo"
                              "-nr:false"
                              "-t:ResolveAssemblyReferences"
                              "-getItem:Compile,ReferencePath"
                              "-getProperty:DefineConstants" ]

                    if result.ExitCode <> 0 then
                        Error(sprintf "msbuild F# query exited %d: %s" result.ExitCode (Output.combined result.Stdout result.Stderr))
                    else
                        try
                            use document = JsonDocument.Parse result.Stdout
                            let rootElement = document.RootElement

                            let items (name: string) =
                                match rootElement.TryGetProperty "Items" with
                                | true, all when all.ValueKind = JsonValueKind.Object ->
                                    match all.TryGetProperty name with
                                    | true, values when values.ValueKind = JsonValueKind.Array ->
                                        [ for item in values.EnumerateArray() do
                                              if item.ValueKind = JsonValueKind.Object then
                                                  let full =
                                                      match item.TryGetProperty "FullPath" with
                                                      | true, value when value.ValueKind = JsonValueKind.String -> value.GetString()
                                                      | _ ->
                                                          match item.TryGetProperty "Identity" with
                                                          | true, value when value.ValueKind = JsonValueKind.String -> value.GetString()
                                                          | _ -> ""

                                                  if not (String.IsNullOrEmpty full) then
                                                      yield full ]
                                    | _ -> []
                                | _ -> []

                            let property (name: string) =
                                match rootElement.TryGetProperty "Properties" with
                                | true, props when props.ValueKind = JsonValueKind.Object ->
                                    match props.TryGetProperty name with
                                    | true, value when value.ValueKind = JsonValueKind.String -> value.GetString()
                                    | _ -> ""
                                | _ -> ""

                            let defines =
                                property "DefineConstants"
                                |> fun value -> MsBuildList.items (ParsedText.ofJsonString (JsonSerializer.SerializeToElement value))

                            Ok
                                { RelativePath = relativePath
                                  FullPath = fullPath
                                  CompileFiles = items "Compile"
                                  References = items "ReferencePath"
                                  Defines = defines }
                        with ex ->
                            Error(sprintf "msbuild F# JSON parse failed: %s" ex.Message)

            fsharpProjectCache.[fullPath] <- outcome
            outcome

    let loadProjectNodes (root: string) : ProjectNode list =
        match projectNodesCache.TryGetValue root with
        | true, cached -> cached
        | _ ->
            let propertyMarker =
                RuleText.ofRuleTable
                    { Rule = "msbuild-property"
                      Value = "$(" }

            let nodes =
                Repo.enumerateSourceFiles root [] [ ".csproj" ]
                |> List.choose (fun relative ->
                    let fullPath = Path.GetFullPath(Path.Combine(root, relative))

                    if not (File.Exists fullPath) then
                        None
                    else
                        let directory = Path.GetDirectoryName fullPath

                        let references =
                            try
                                let document = XDocument.Load(fullPath)

                                [ for element in document.Descendants() do
                                      if String.Equals(element.Name.LocalName, "ProjectReference", StringComparison.Ordinal) then
                                          match element.Attribute(XName.Get "Include") with
                                          | null -> ()
                                          | attribute ->
                                              let referencePath = attribute.Value

                                              if
                                                  not (String.IsNullOrEmpty referencePath)
                                                  && not (ParsedText.contains (ParsedText.ofXmlValue attribute, propertyMarker))
                                              then
                                                  yield Path.GetFullPath(Path.Combine(directory, referencePath)) ]
                            with _ ->
                                []

                        Some
                            { FullPath = fullPath
                              RelativePath = relative
                              DirectoryRelative = relativePath root directory
                              References = references })

            projectNodesCache.[root] <- nodes
            nodes

    let closureOf (nodes: ProjectNode list) (roots: string list) : ProjectNode list =
        let byPath = Dictionary<string, ProjectNode>(StringComparer.Ordinal)

        for node in nodes do
            byPath.[node.FullPath] <- node

        let visited = HashSet<string>(StringComparer.Ordinal)
        let result = ResizeArray<ProjectNode>()

        let rec visit (fullPath: string) =
            if visited.Add fullPath then
                match byPath.TryGetValue fullPath with
                | true, node ->
                    for reference in node.References do
                        visit reference

                    result.Add node
                | _ -> ()

        for root in roots do
            visit root

        List.ofSeq result

    let orderNodes (nodes: ProjectNode list) : ProjectNode list =
        let byPath = Dictionary<string, ProjectNode>(StringComparer.Ordinal)

        for node in nodes do
            byPath.[node.FullPath] <- node

        let visited = HashSet<string>(StringComparer.Ordinal)
        let result = ResizeArray<ProjectNode>()

        let rec visit (node: ProjectNode) =
            if visited.Add node.FullPath then
                for reference in node.References do
                    match byPath.TryGetValue reference with
                    | true, dependency -> visit dependency
                    | _ -> ()

                result.Add node

        for node in nodes do
            visit node

        List.ofSeq result

    let ownerOf (nodes: ProjectNode list) (relative: string) : ProjectNode option =
        let fileSegments = segments relative

        nodes
        |> List.filter (fun node -> isUnderSegments (segments node.DirectoryRelative) fileSegments)
        |> List.sortByDescending (fun node -> (segments node.DirectoryRelative).Length)
        |> List.tryHead

    let kindOf (relative: string) : string option =
        let extension = Path.GetExtension relative
        let fileName = Path.GetFileName relative

        if String.Equals(extension, ".cs", StringComparison.OrdinalIgnoreCase) then
            Some "cs"
        elif String.Equals(extension, ".fs", StringComparison.OrdinalIgnoreCase) then
            Some "fs"
        elif String.Equals(extension, ".fsx", StringComparison.OrdinalIgnoreCase) then
            Some "fsx"
        elif String.Equals(fileName, "packages.lock.json", StringComparison.OrdinalIgnoreCase) then
            Some "lock"
        elif
            String.Equals(extension, ".csproj", StringComparison.OrdinalIgnoreCase)
            || String.Equals(extension, ".fsproj", StringComparison.OrdinalIgnoreCase)
            || String.Equals(extension, ".props", StringComparison.OrdinalIgnoreCase)
            || String.Equals(extension, ".targets", StringComparison.OrdinalIgnoreCase)
        then
            Some "xml"
        else
            None

    let inAreas (areas: string list) (relative: string) : bool =
        let area = firstSegment relative
        areas |> List.exists (fun item -> String.Equals(item, area, StringComparison.Ordinal))

    let includeForGuard (guard: string) (relative: string) (kind: string) : bool =
        match guard with
        | "trust-guard" ->
            String.Equals(kind, "cs", StringComparison.Ordinal)
            && inAreas [ "src"; "tools"; "tests" ] relative
        | "platform-guard"
        | "secret-log-guard" ->
            String.Equals(kind, "cs", StringComparison.Ordinal)
            && inAreas [ "src"; "tools"; "tests"; "bench" ] relative
        | "dependency-guard" -> true
        | "banned"
        | "banned-api" -> String.Equals(kind, "cs", StringComparison.Ordinal)
        | guard when isScrapeGuard guard ->
            String.Equals(kind, "fs", StringComparison.Ordinal)
            || String.Equals(kind, "fsx", StringComparison.Ordinal)
        | "scan-host" ->
            isUnderSegments [ "src"; "Ghcp" ] (segments relative)
            && (String.Equals(kind, "cs", StringComparison.Ordinal) || String.Equals(kind, "xml", StringComparison.Ordinal) || String.Equals(kind, "lock", StringComparison.Ordinal))
        | _ -> false

    let readFilePlan (root: string) (scanRoot: string) (nodes: ProjectNode list) (relative: string) : HostFilePlan option =
        match kindOf relative with
        | None -> None
        | Some kind ->
            let fullPath = Path.Combine(scanRoot, relative)

            if not (File.Exists fullPath) then
                None
            else
                let owner =
                    if String.Equals(kind, "cs", StringComparison.Ordinal) then
                        ownerOf nodes relative |> Option.map (fun node -> node.RelativePath)
                    else
                        None

                Some
                    { FullPath = Path.GetFullPath fullPath
                      RelativePath = relative
                      Area = firstSegment relative
                      Kind = kind
                      Owner = owner
                      IsPlatformFile = isPlatformFile relative }

    let buildFilePlans
        (root: string)
        (scanRoot: string)
        (fixtureMode: bool)
        (nodes: ProjectNode list)
        (guard: string)
        : HostFilePlan list =
        let relatives =
            if fixtureMode then
                Repo.treeFiles scanRoot
            else
                let areas =
                    match guard with
                    | "trust-guard" -> [ "src"; "tools"; "tests" ]
                    | "platform-guard"
                    | "secret-log-guard"
                    | "banned"
                    | "banned-api" -> [ "src"; "tools"; "tests"; "bench" ]
                    | "dependency-guard" -> []
                    | "scan-host" -> [ "src/Ghcp" ]
                    | guard when isScrapeGuard guard -> []
                    | _ -> []

                Repo.enumerateSourceFiles
                    root
                    areas
                    [ ".cs"; ".fs"; ".fsx"; ".csproj"; ".fsproj"; ".props"; ".targets"; "packages.lock.json" ]

        relatives
        |> List.choose (fun relative ->
            match kindOf relative with
            | Some kind when includeForGuard guard relative kind -> readFilePlan root scanRoot nodes relative
            | _ -> None)

    let scopeRootsForGuard (guard: string) : string list =
        match guard with
        | "trust-guard" -> [ "src"; "tools"; "tests" ]
        | "dependency-guard" -> []
        | _ -> [ "src"; "tools"; "tests"; "bench" ]

    let ensureFiles (root: string) (guard: string) : HostFilePlan list =
        let nodes = loadProjectNodes root
        buildFilePlans root root false nodes guard

    let evaluatedProperties (root: string) (projectRelative: string) : Result<Map<string, string>, string> =
        let key = projectRelative + "|props"

        match evalCache.TryGetValue key with
        | true, cached -> cached
        | _ ->
            let projectFullPath = Path.GetFullPath(Path.Combine(root, projectRelative))

            let outcome =
                match ensureRestored root projectRelative with
                | Error message -> Error message
                | Ok() ->
                    let mutable merged = Map.empty
                    let mutable failure = None
                    let ridList = [ "win-x64"; "linux-x64"; "osx-arm64" ]
                    let configurations = [ "Debug"; "Release" ]

                    for configuration in configurations do
                        for rid in ridList do
                            let evalKey = sprintf "%s|props|%s|%s" projectRelative configuration rid

                            match evalCache.TryGetValue evalKey with
                            | true, cached ->
                                match cached with
                                | Ok values -> merged <- values
                                | Error message -> failure <- Some message
                            | _ ->
                                match ensureRestored root projectRelative with
                                | Error message -> failure <- Some message
                                | Ok() ->
                                    let result =
                                        Proc.runCapture
                                            root
                                            DotNet.environment
                                            (Some(TimeSpan.FromMinutes 5.0))
                                            "dotnet"
                                            [ "msbuild"
                                              projectFullPath
                                              "-nologo"
                                              "-nr:false"
                                              "-p:Configuration=" + configuration
                                              "-p:RuntimeIdentifier=" + rid
                                              "-getProperty:NoWarn,WarningsNotAsErrors,SuppressTrimAnalysisWarnings,IlcTreatWarningsAsErrors" ]

                                    if result.ExitCode <> 0 then
                                        failure <-
                                            Some(
                                                sprintf
                                                    "msbuild evaluation exited %d: %s"
                                                    result.ExitCode
                                                    (Output.combined result.Stdout result.Stderr)
                                            )
                                    else
                                        try
                                            use document = JsonDocument.Parse result.Stdout

                                            let values =
                                                match document.RootElement.TryGetProperty "Properties" with
                                                | true, properties when properties.ValueKind = JsonValueKind.Object ->
                                                    [ for property in properties.EnumerateObject() do
                                                          let value =
                                                              if property.Value.ValueKind = JsonValueKind.String then
                                                                  property.Value.GetString()
                                                              else
                                                                  ""

                                                          yield property.Name, value ]
                                                    |> Map.ofList
                                                | _ -> Map.empty

                                            evalCache.[evalKey] <- Ok values
                                            merged <- values
                                        with ex -> failure <- Some ex.Message

                    match failure with
                    | Some message -> Error message
                    | None ->
                        evalCache.[key] <- Ok merged
                        Ok merged

            match outcome with
            | Error message ->
                evalCache.[key] <- Error message
                Error message
            | Ok values ->
                evalCache.[key] <- Ok values
                Ok values

    let evaluatedItems
        (root: string)
        (projectRelative: string)
        : Result<(string * string) list, string> =
        let key = projectRelative + "|items"

        match evalItemCache.TryGetValue key with
        | true, cached -> cached
        | _ ->
            let projectFullPath = Path.GetFullPath(Path.Combine(root, projectRelative))

            let outcome =
                match ensureRestored root projectRelative with
                | Error message -> Error message
                | Ok() ->
                    let result =
                        Proc.runCapture
                            root
                            DotNet.environment
                            (Some(TimeSpan.FromMinutes 5.0))
                            "dotnet"
                            [ "msbuild"
                              projectFullPath
                              "-nologo"
                              "-nr:false"
                              "-getItem:PackageReference,ProjectReference,Compile" ]

                    if result.ExitCode <> 0 then
                        Error(sprintf "msbuild evaluation exited %d: %s" result.ExitCode (Output.combined result.Stdout result.Stderr))
                    else
                        try
                            use document = JsonDocument.Parse result.Stdout

                            let items =
                                match document.RootElement.TryGetProperty "Items" with
                                | true, allItems when allItems.ValueKind = JsonValueKind.Object ->
                                    [ for itemGroup in allItems.EnumerateObject() do
                                          if itemGroup.Value.ValueKind = JsonValueKind.Array then
                                              for item in itemGroup.Value.EnumerateArray() do
                                                  let identity =
                                                      match item.TryGetProperty "Identity" with
                                                      | true, value when value.ValueKind = JsonValueKind.String -> value.GetString()
                                                      | _ -> ""

                                                  let fullPath =
                                                      match item.TryGetProperty "FullPath" with
                                                      | true, value when value.ValueKind = JsonValueKind.String -> value.GetString()
                                                      | _ -> ""

                                                  if not (String.IsNullOrEmpty identity) then
                                                      yield itemGroup.Name, identity

                                                  if not (String.IsNullOrEmpty fullPath) then
                                                      yield itemGroup.Name, fullPath ]
                                | _ -> []

                            Ok items
                        with ex ->
                            Error ex.Message

            evalItemCache.[key] <- outcome
            outcome

