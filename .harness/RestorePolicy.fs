namespace Ghcp.Harness

module RestorePolicy =

    open System
    open System.Collections
    open System.Collections.Generic
    open System.IO
    open System.Runtime.InteropServices
    open System.Text.Json
    open System.Xml
    open System.Xml.Linq

    type Finding = { Rule: string; Path: string; Line: int; Message: string }

    type Config = private { Path: string; Source: string }

    type Graph = private { OfflineSources: string list }

    let private v3 = "https://api.nuget.org/v3/index.json"
    let private defaultFeeds = Set.singleton v3
    let private hostFeeds = Set.ofList [ v3; "https://www.nuget.org/api/v2"; "https://www.nuget.org/api/v2/" ]
    let private rootConfig = "nuget.config"
    let private name (value: string) = XName.Get value

    let private pathComparer =
        if OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() then StringComparer.OrdinalIgnoreCase
        else StringComparer.Ordinal

    let private pathEquals (left: string) (right: string) = pathComparer.Equals(left, right)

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
        let keys = HashSet<string>(StringComparer.OrdinalIgnoreCase)
        let mutable source = None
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
                        if sectionName = "packageSources" then
                            keys.Add key.Value |> ignore
                            source <- Some value.Value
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
        List.ofSeq findings, source

    let private ordinaryFile (root: string option) (path: string) =
        let rec noLinks root (directory: DirectoryInfo) =
            pathEquals root directory.FullName
            || (not (isNull directory.Parent)
                && not (directory.Attributes.HasFlag FileAttributes.ReparsePoint)
                && noLinks root directory.Parent)
        let file = FileInfo path
        not (Uri(path).IsUnc) && file.Exists && not (file.Attributes.HasFlag FileAttributes.ReparsePoint)
        && (root |> Option.forall (fun root -> noLinks root file.Directory))

    let private under root path = PathText.isUnder (RepoPath.wrap root) (RepoPath.wrap path)
    let private relative root path = PathText.relative (RepoPath.wrap root) (RepoPath.wrap path)

    let private hostPath root canonical path =
        let rec resolveDirectory (directory: DirectoryInfo) =
            match directory.Parent with
            | null -> directory.FullName
            | parent ->
                let entry = DirectoryInfo(Path.Combine(resolveDirectory parent, directory.Name))
                match entry.ResolveLinkTarget(returnFinalTarget = true) with
                | null -> entry.FullName
                | target -> resolveDirectory (DirectoryInfo target.FullName)

        if pathEquals canonical path then Some canonical
        elif not (ordinaryFile (if under root path then Some root else None) path) then None
        else
            // macOS /tmp and /var are aliases. Resolve the directory, not the file, and
            // classify the result against the physical checkout before trusting it as external.
            let resolvedRoot = resolveDirectory (DirectoryInfo root)
            let resolvedPath = Path.Combine(resolveDirectory (FileInfo(path).Directory), Path.GetFileName path)
            if Uri(resolvedPath).IsUnc then None
            elif pathEquals (Path.Combine(resolvedRoot, rootConfig)) resolvedPath then Some canonical
            elif not (under resolvedRoot resolvedPath) then Some resolvedPath
            else
                let result = Proc.runCaptureIn root "git" [ "check-ignore"; "--quiet"; "--"; relative resolvedRoot resolvedPath ]
                if result.ExitCode = 0 && not result.Truncated && not result.TimedOut then Some resolvedPath else None

    let private sourceProperties =
        HashSet<string>([ "RestoreConfigFile"; "RestoreSources"; "RestoreAdditionalProjectSources"; "_RestoreSourcesOverride" ],
                        StringComparer.OrdinalIgnoreCase)

    /// Check raw inputs before even generating the NuGet dependency graph. Always pass a checked
    /// config explicitly: no ancestor, user, machine-wide or nested config is silently inherited.
    let checkRepository (root: string) (explicitPath: string option) : Result<Config, Finding list> =
        let root = Path.GetFullPath root |> Path.TrimEndingDirectorySeparator
        let canonical = Path.Combine(root, rootConfig)
        let paths =
            Repo.enumerateSourceFiles root [] [ ".config" ]
            |> List.filter (fun path -> String.Equals(Path.GetFileName path, rootConfig, StringComparison.OrdinalIgnoreCase))
            |> List.map (fun path -> Path.Combine(root, path))
        let findings = ResizeArray<Finding>()
        let inspect path approved display =
            try
                let trustRoot = if under root path then Some root else None
                if ordinaryFile trustRoot path then
                    let errors, source = inspectConfig display approved (load path)
                    findings.AddRange errors
                    source
                else
                    findings.Add(feed display 0 "NuGet config must be an existing, ordinary local file without redirecting links")
                    None
            with :? XmlException | :? IOException | :? UnauthorizedAccessException ->
                findings.Add(feed display 0 "NuGet config could not be parsed")
                None
        inspect canonical defaultFeeds rootConfig |> ignore
        let canonicalConfig = { Path = canonical; Source = v3 }
        let selected, selectedAlias =
            match explicitPath with
            | None -> canonicalConfig, None
            | Some path ->
                try
                    let path = Path.GetFullPath path
                    match hostPath root canonical path with
                    | Some resolved when pathEquals canonical resolved -> canonicalConfig, None
                    | Some resolved ->
                        { Path = resolved; Source = inspect resolved hostFeeds "--configfile" |> Option.defaultValue v3 }, Some path
                    | None ->
                        findings.Add(feed "--configfile" 0 "override must be an ordinary local file outside the checkout or ignored by Git")
                        canonicalConfig, None
                with :? ArgumentException | :? IOException | :? UnauthorizedAccessException ->
                    findings.Add(feed "--configfile" 0 "override is not an authorized local path")
                    canonicalConfig, None
        for path in paths do
            if not (pathEquals canonical path || pathEquals selected.Path path || (selectedAlias |> Option.exists (pathEquals path))) then
                inspect path defaultFeeds (relative root path) |> ignore
        for entry in Environment.GetEnvironmentVariables() |> Seq.cast<DictionaryEntry> do
            let property = entry.Key :?> string
            if sourceProperties.Contains property && not (String.IsNullOrWhiteSpace(entry.Value :?> string)) then
                findings.Add(feed rootConfig 0 (property + " is set in the environment; select sources with --configfile"))

        for path in Repo.enumerateSourceFiles root [] [ ".props"; ".targets"; ".proj"; ".csproj"; ".fsproj" ] do
            try
                for element in (load (Path.Combine(root, path))).Descendants() do
                    if sourceProperties.Contains element.Name.LocalName && not (String.IsNullOrWhiteSpace element.Value) then
                        findings.Add(feed path (line element) (element.Name.LocalName + " must not override NuGet sources; use --configfile"))
            with :? XmlException | :? IOException | :? UnauthorizedAccessException ->
                findings.Add(graphError path "MSBuild XML could not be read before restore")

        if findings.Count = 0 then Ok selected else Error(List.ofSeq findings)

    let private properties (configuration: string option) =
        [ yield "-p:RestoreUseStaticGraphEvaluation=false"
          for value in Option.toList configuration do yield "-p:Configuration=" + value ]

    let private configProperty (config: Config) = "-p:RestoreConfigFile=" + Uri.EscapeDataString config.Path

    let private inspectGraph root target expected config toolsPath (document: JsonElement) =
        // The selected SDK contributes offline .NET and FSharp library packs as sources. Permit just
        // these two SDK locations, not arbitrary paths or additional local/remote feed sources.
        let dotnetRoot =
            RuntimeEnvironment.GetRuntimeDirectory() |> Path.TrimEndingDirectorySeparator
            |> Repo.parentDirectory |> Repo.parentDirectory |> Repo.parentDirectory
        let offline =
            [ yield Path.Combine(dotnetRoot, "library-packs")
              for path in Option.toList toolsPath do yield Path.Combine(path, "FSharp", "library-packs") ]
        let isOffline (source: string) =
            Path.IsPathFullyQualified source && List.exists (pathEquals (Path.GetFullPath source)) offline
        let usedOffline = HashSet<string>(pathComparer)
        let entries = document.GetProperty("restore").EnumerateObject() |> Seq.toArray
        let projects = document.GetProperty("projects")
        if entries.Length = 0 then
            Error [ graphError target "NuGet did not produce any restore entry points" ]
        else
            let findings =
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
                              if not (List.contains config.Source names)
                                 || not (List.forall (fun source -> source = config.Source || isOffline source) names) then
                                  yield feed path 0 "effective RestoreSources/RestoreAdditionalProjectSources must use only nuget.org"
                              else
                                  for source in names do
                                      if source <> config.Source then usedOffline.Add(Path.GetFullPath source) |> ignore
                          | _ -> yield feed path 0 "NuGet restore graph has no approved source" ]
            if findings.IsEmpty then Ok { OfflineSources = List.filter usedOffline.Contains offline } else Error findings

    let combineGraphs (graphs: Graph list) =
        { OfflineSources = graphs |> List.collect _.OfflineSources |> List.distinct }

    /// Real restore re-evaluates MSBuild. Pin the config and every source instead of relying
    /// on local properties to evaluate identically to the graph generation target.
    let restoreArguments target configuration (config: Config) (graph: Graph) =
        [ yield! [ "restore"; target; "--locked-mode"; configProperty config
                   "-p:RestoreAdditionalProjectSources="; "-p:DisableImplicitLibraryPacksFolder=true" ]
          for source in config.Source :: graph.OfflineSources do yield! [ "--source"; source ]
          yield! properties configuration ]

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
                let solution = String.Equals(Path.GetExtension fullPath, ".slnx", StringComparison.OrdinalIgnoreCase)
                let graphInputs = List.map (fun path -> Path.GetFullPath(path, root)) inputs
                let expected = if graphInputs.IsEmpty && not solution then [ fullPath ] else graphInputs
                let result =
                    Proc.runCapture root environment (Some(TimeSpan.FromMinutes 2.0)) "dotnet"
                        ([ yield! [ "msbuild"; fullPath; "-nologo"; "-nr:false"; "-t:GenerateRestoreGraphFile"; "-p:RestoreLockedMode=true" ]
                           if not solution then yield "-getProperty:MSBuildToolsPath,MSBuildVersion"
                           yield "-p:RestoreGraphOutputPath=" + Uri.EscapeDataString graphPath
                           yield configProperty config
                           if not graphInputs.IsEmpty then
                               // Quote MSBuild's list separator, not the individual argument to exec.
                               yield sprintf "-p:RestoreGraphProjectInput=\"%s\"" (String.Join(';', graphInputs |> List.map (fun (path: string) -> Uri.EscapeDataString path)))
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
                        inspectGraph root target expected config toolsPath graph.RootElement
                    with
                    | :? JsonException as error ->
                        failed (sprintf "invalid MSBuild/NuGet graph JSON at line %O, byte %O" error.LineNumber error.BytePositionInLine)
                    | :? InvalidOperationException -> failed "MSBuild/NuGet graph JSON contained a field of the wrong type"
                    | :? Collections.Generic.KeyNotFoundException -> failed "MSBuild/NuGet graph JSON omitted a required field"
                    | :? IOException -> failed "NuGet restore graph file could not be read"
                    | :? ArgumentException -> failed "MSBuild/NuGet graph JSON contained an invalid path"
            finally
                directory.Delete(true)
