namespace Ghcp.Harness

module RestorePolicy =

    open System
    open System.IO
    open System.Runtime.InteropServices
    open System.Text.Json
    open System.Xml
    open System.Xml.Linq

    type Finding = { Rule: string; Path: string; Line: int; Message: string }

    type Config = private { Path: string; Feeds: Set<string> }

    let private v3 = "https://api.nuget.org/v3/index.json"
    let private defaultFeeds = Set.singleton v3
    let private hostFeeds = Set.ofList [ v3; "https://www.nuget.org/api/v2"; "https://www.nuget.org/api/v2/" ]
    let private rootConfig = "nuget.config"
    let private name (value: string) = XName.Get value

    let private pathEquals (left: string) (right: string) =
        let comparison = if OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() then StringComparison.OrdinalIgnoreCase else StringComparison.Ordinal
        String.Equals(left, right, comparison)

    let private report rule path line message = { Rule = rule; Path = path; Line = line; Message = message }
    let private feed path line message = report "LOCK.feed" path line message
    let private graphError path message = report "SCAN.restore" path 0 message

    let format (finding: Finding) =
        sprintf "%s %s:%d %s" finding.Rule finding.Path finding.Line finding.Message

    let private line (xml: XElement) = (xml :> IXmlLineInfo).LineNumber

    let private load (path: string) =
        use reader = XmlReader.Create(path, XmlReaderSettings(DtdProcessing = DtdProcessing.Prohibit))
        XDocument.Load(reader, LoadOptions.SetLineInfo)

    let private sourceSection documentRoot (section: XElement) =
        Object.ReferenceEquals(section.Parent, documentRoot)

    let private inspectConfig path allowed (document: XDocument) =
        let findings = ResizeArray<Finding>()
        let add (element: XElement) message = findings.Add(feed path (line element) message)
        let root = document.Root
        let keys = Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase)
        let sections sectionName =
            document.Descendants()
            |> Seq.filter (fun element -> String.Equals(element.Name.LocalName, sectionName, StringComparison.OrdinalIgnoreCase))
            |> Seq.toList
        let inspectSources sectionName (destinations: Set<string>) required =
            let sections = sections sectionName
            match sections with
            | [] when not required -> ()
            | [ section ] when section.Name = name sectionName && sourceSection root section ->
                match List.ofSeq (section.Elements()) with
                | [ clear; item ] when clear.Name = name "clear" && item.Name = name "add" ->
                    match item.Attribute(name "key"), item.Attribute(name "value") with
                    | key, value when not (isNull key || isNull value) && not (String.IsNullOrWhiteSpace key.Value) && destinations.Contains value.Value ->
                        if sectionName = "packageSources" then keys.Add key.Value |> ignore
                    | _ -> add item (sectionName + " must name an approved, exact nuget.org endpoint")
                | _ -> add section (sectionName + " must contain <clear/> followed by exactly one nuget.org source")
            | _ -> findings.Add(feed path 0 ("configuration must directly contain exactly one " + sectionName + " block"))

        if isNull root || root.Name <> name "configuration" then
            findings.Add(feed path 0 "NuGet XML must have a configuration root")
        else
            inspectSources "packageSources" allowed true
            inspectSources "auditSources" defaultFeeds false
            for sectionName, entryName in [ "disabledPackageSources", "add"; "packageSourceMapping", "packageSource" ] do
                for section in sections sectionName do
                    if section.Name <> name sectionName || not (sourceSection root section) then
                        add section ("unexpected " + sectionName + " section")
                    for entry in section.Elements() do
                        if entry.Name = name entryName then
                            match entry.Attribute(name "key") with
                            | key when not (isNull key) && keys.Contains key.Value -> ()
                            | _ -> add entry (sectionName + " entry must name the configured package source")
                        elif entry.Name <> name "clear" then
                            add entry ("unexpected entry in " + sectionName)
        List.ofSeq findings

    let private ordinaryFile (root: string option) (path: string) =
        let rec noLinks (entry: FileSystemInfo) =
            if root |> Option.exists (pathEquals entry.FullName) then true
            else
                not (entry.Attributes.HasFlag FileAttributes.ReparsePoint)
                && (match entry with
                    | :? DirectoryInfo as directory -> isNull directory.Parent || noLinks directory.Parent
                    | _ -> noLinks ((FileInfo path).Directory))
        not (Uri(path).IsUnc) && File.Exists path && noLinks (FileInfo path)

    let private under root path = PathText.isUnder (RepoPath.wrap root) (RepoPath.wrap path)
    let private relative root path = PathText.relative (RepoPath.wrap root) (RepoPath.wrap path)

    let private hostPathAllowed root path =
        if not (under root path) then ordinaryFile None path
        elif not (ordinaryFile (Some root) path) then false
        else
            let result = Proc.runCaptureIn root "git" [ "check-ignore"; "--quiet"; "--"; relative root path ]
            result.ExitCode = 0 && not result.Truncated && not result.TimedOut

    /// Check raw inputs before even generating the NuGet dependency graph. Always pass a checked
    /// config explicitly: no ancestor, user, machine-wide or nested config is silently inherited.
    let checkRepository (root: string) (explicitPath: string option) : Result<Config, Finding list> =
        let root = Path.GetFullPath root
        let canonical = Path.Combine(root, rootConfig)
        let paths =
            Repo.enumerateSourceFiles root [] [ ".config" ]
            |> List.filter (fun path -> String.Equals(Path.GetFileName path, rootConfig, StringComparison.OrdinalIgnoreCase))
            |> List.map (fun path -> Path.Combine(root, path))
        let findings = ResizeArray<Finding>()
        let inspect path approved display =
            try
                let trustRoot = if under root path then Some root else None
                if ordinaryFile trustRoot path then findings.AddRange(inspectConfig display approved (load path))
                else findings.Add(feed display 0 "NuGet config must be an existing, ordinary local file without redirecting links")
            with :? XmlException | :? IOException | :? UnauthorizedAccessException ->
                findings.Add(feed display 0 "NuGet config could not be parsed")
        let selected =
            match explicitPath with
            | None -> { Path = canonical; Feeds = defaultFeeds }
            | Some path ->
                try
                    let path = Path.GetFullPath path
                    if pathEquals canonical path then { Path = canonical; Feeds = defaultFeeds }
                    elif hostPathAllowed root path then
                        inspect path hostFeeds "--configfile"
                        { Path = path; Feeds = hostFeeds }
                    else
                        findings.Add(feed "--configfile" 0 "override must be an ordinary local file outside the checkout or ignored by Git")
                        { Path = canonical; Feeds = defaultFeeds }
                with :? ArgumentException | :? IOException | :? UnauthorizedAccessException ->
                    findings.Add(feed "--configfile" 0 "override is not an authorized local path")
                    { Path = canonical; Feeds = defaultFeeds }
        inspect canonical defaultFeeds rootConfig
        for path in paths do
            if not (pathEquals canonical path || pathEquals selected.Path path) then
                inspect path defaultFeeds (relative root path)
        if not (String.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable "RestoreConfigFile")) then
            findings.Add(feed rootConfig 0 "RestoreConfigFile is set in the environment; use the explicit --configfile option")

        for path in Repo.enumerateSourceFiles root [] [ ".props"; ".targets"; ".proj"; ".csproj"; ".fsproj" ] do
            try
                for element in (load (Path.Combine(root, path))).Descendants() do
                    if String.Equals(element.Name.LocalName, "RestoreConfigFile", StringComparison.OrdinalIgnoreCase)
                       && not (String.IsNullOrWhiteSpace element.Value) then
                        findings.Add(feed path (line element) "MSBuild must not select a NuGet config; use the explicit --configfile option")
            with :? XmlException | :? IOException | :? UnauthorizedAccessException ->
                findings.Add(graphError path "MSBuild XML could not be read before restore")

        if findings.Count = 0 then Ok selected else Error(List.ofSeq findings)

    let configPath (config: Config) = config.Path

    let properties (configuration: string option) =
        [ yield "-p:RestoreUseStaticGraphEvaluation=false"
          for value in Option.toList configuration do yield "-p:Configuration=" + value ]

    let private inspectGraph root target expected config toolsPath (document: JsonElement) =
        // The selected SDK contributes offline .NET and FSharp library packs as sources. Permit just
        // these two SDK locations, not arbitrary paths or additional local/remote feed sources.
        let dotnetRoot =
            RuntimeEnvironment.GetRuntimeDirectory() |> Path.TrimEndingDirectorySeparator
            |> Repo.parentDirectory |> Repo.parentDirectory |> Repo.parentDirectory
        let offline =
            [ yield Path.Combine(dotnetRoot, "library-packs")
              for path in Option.toList toolsPath do yield Path.Combine(path, "FSharp", "library-packs") ]
        let approved source =
            config.Feeds.Contains source
            || (Path.IsPathFullyQualified source && List.exists (pathEquals (Path.GetFullPath source)) offline)
        let entries = document.GetProperty("restore").EnumerateObject() |> Seq.toArray
        let projects = document.GetProperty("projects")
        if entries.Length = 0 then
            [ graphError target "NuGet did not produce any restore entry points" ]
        else
            [ for path in expected do
                  if not (entries |> Array.exists (fun entry -> pathEquals entry.Name path)) then
                      yield graphError (relative root path) "project was omitted from the NuGet restore graph"
              for entry in entries do
                  if not (projects.TryGetProperty(entry.Name) |> fst) then
                      yield graphError target "NuGet restore entry point is absent from its project graph"
              for project in projects.EnumerateObject() do
                  let restore = project.Value.GetProperty "restore"
                  let path = Path.GetFullPath(restore.GetProperty("projectPath").GetString(), root)
                  if not (under root path) then
                      yield feed target 0 "NuGet restore graph references a project outside the checkout"
                  else
                      let path = relative root path
                      match restore.TryGetProperty "configFilePaths" with
                      | true, paths when paths.GetArrayLength() = 1 && pathEquals (paths.[0].GetString()) config.Path -> ()
                      | _ -> yield feed path 0 "effective RestoreConfigFile does not match the authorized configuration"
                      match restore.TryGetProperty "sources" with
                      | true, sources ->
                          let names = sources.EnumerateObject() |> Seq.map (fun source -> source.Name) |> Seq.toList
                          if not (List.exists config.Feeds.Contains names) || not (List.forall approved names) then
                              yield feed path 0 "effective RestoreSources/RestoreAdditionalProjectSources must use only nuget.org"
                      | _ -> yield feed path 0 "NuGet restore graph has no approved source" ]

    /// Generate NuGet's actual dependency graph without invoking the Restore target. This includes
    /// transitive references and each framework's RestoreAdditionalProjectSources.
    let checkGraph root (environment: (string * string option) list) target inputs configuration rid (config: Config) =
        let fullPath = Path.GetFullPath(target, root)
        if not (File.Exists fullPath) then
            Error [ graphError target "restore input does not exist" ]
        else
            let directory = Directory.CreateTempSubdirectory("ghcp-restore-")
            try
                let graphPath = Path.Combine(directory.FullName, "graph.json")
                let expected = List.map (fun path -> Path.GetFullPath(path, root)) inputs
                let solution = String.Equals(Path.GetExtension fullPath, ".slnx", StringComparison.OrdinalIgnoreCase)
                let result =
                    Proc.runCapture root environment (Some(TimeSpan.FromMinutes 2.0)) "dotnet"
                        ([ yield! [ "msbuild"; fullPath; "-nologo"; "-nr:false"; "-t:GenerateRestoreGraphFile"; "-p:RestoreLockedMode=true" ]
                           if not solution then yield "-getProperty:MSBuildToolsPath,MSBuildVersion"
                           yield sprintf "-p:RestoreGraphOutputPath=\"%s\"" graphPath
                           yield sprintf "-p:RestoreConfigFile=\"%s\"" config.Path
                           if not expected.IsEmpty then
                               yield sprintf "-p:RestoreGraphProjectInput=\"%s\"" (String.Join(';', expected))
                           for value in Option.toList rid do yield "-p:RuntimeIdentifier=" + value ] @ properties configuration)
                let failed message = Error [ graphError target message ]
                if result.TimedOut then failed "NuGet restore graph query timed out"
                elif result.Truncated then failed "NuGet restore graph query output exceeded the capture limit"
                elif result.ExitCode <> 0 then failed (sprintf "NuGet restore graph query failed (exit %d)" result.ExitCode)
                elif not (File.Exists graphPath) then failed "NuGet restore graph query produced no graph file"
                else
                    try
                        let toolsPath =
                            if solution then None
                            else
                                use msbuild = JsonDocument.Parse result.Stdout
                                Some(msbuild.RootElement.GetProperty("Properties").GetProperty("MSBuildToolsPath").GetString())
                        use stream = File.OpenRead graphPath
                        use graph = JsonDocument.Parse stream
                        match inspectGraph root target expected config toolsPath graph.RootElement with
                        | [] -> Ok()
                        | findings -> Error findings
                    with
                    | :? JsonException as error ->
                        failed (sprintf "invalid MSBuild/NuGet graph JSON at line %O, byte %O" error.LineNumber error.BytePositionInLine)
                    | :? InvalidOperationException -> failed "MSBuild/NuGet graph JSON contained a field of the wrong type"
                    | :? Collections.Generic.KeyNotFoundException -> failed "MSBuild/NuGet graph JSON omitted a required field"
                    | :? IOException -> failed "NuGet restore graph file could not be read"
                    | :? ArgumentException -> failed "MSBuild/NuGet graph JSON contained an invalid path"
            finally
                directory.Delete(true)
