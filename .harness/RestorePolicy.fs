namespace Ghcp.Harness

module RestorePolicy =

    open System
    open System.Collections
    open System.Collections.Concurrent
    open System.Collections.Generic
    open System.IO
    open System.Text.Json
    open System.Xml
    open System.Xml.Linq

    type Finding = { Rule: string; Path: string; Line: int; Message: string }

    type Config = private { Path: string; Source: string; Audit: bool; Mapping: string list }

    type private Project =
        { Path: string
          OutputPath: string
          Sources: Set<string>
          AuditEnabled: bool }

    type Graph =
        private
            { Root: string
              Target: string
              Sdk: string
              Config: Config
              PackagesPath: string
              Projects: Map<string, Project>
              Bytes: byte[] }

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

    let private inspectConfig path allowed (document: XDocument) =
        let findings = ResizeArray<Finding>()
        let add (element: XElement) message = findings.Add(feed path (line element) message)
        let root = document.Root
        let attribute (element: XElement) key =
            element.Attribute(name key) |> Option.ofObj |> Option.map _.Value
        let onlyAttributes (element: XElement) keys =
            element.Attributes() |> Seq.forall (fun attr -> List.exists (fun key -> attr.Name = name key) keys)
        let emptyElement (element: XElement) = not element.HasElements && String.IsNullOrWhiteSpace element.Value
        let clearElement (element: XElement) = element.Name = name "clear" && emptyElement element && onlyAttributes element []
        let sections sectionName = root.Elements(name sectionName) |> Seq.toList
        let inspectSources sectionName (destinations: Set<string>) required =
            match sections sectionName with
            | [] when not required -> None
            | [ section ] when onlyAttributes section [] && String.IsNullOrWhiteSpace section.Value ->
                match List.ofSeq (section.Elements()) with
                | [ clear; item ] when clearElement clear && item.Name = name "add" ->
                    match attribute item "key", attribute item "value" with
                    | Some key, Some value when not (String.IsNullOrWhiteSpace key) && destinations.Contains value ->
                        let version = if value = v3 then "3" else "2"
                        if emptyElement item && onlyAttributes item [ "key"; "value"; "protocolVersion" ]
                           && (attribute item "protocolVersion" |> Option.forall ((=) version)) then Some(key, value)
                        else
                            add item (sectionName + " contains unsafe or unsupported source attributes or content")
                            None
                    | _ ->
                        add item (sectionName + " must name an approved, exact nuget.org endpoint")
                        None
                | _ ->
                    add section (sectionName + " must contain <clear/> followed by exactly one nuget.org source")
                    None
            | _ ->
                findings.Add(feed path 0 ("configuration must directly contain exactly one " + sectionName + " block"))
                None

        if isNull root || root.Name <> name "configuration" || not (onlyAttributes root []) then
            findings.Add(feed path 0 "NuGet XML must have a configuration root")
            List.ofSeq findings, None
        else
            let allowedSections = [ "packageSources"; "auditSources"; "disabledPackageSources"; "packageSourceMapping" ] |> List.map name
            for section in root.Elements() do
                if not (List.contains section.Name allowedSections) then add section "unsupported NuGet configuration section"
            let source = inspectSources "packageSources" allowed true
            let audit = inspectSources "auditSources" defaultFeeds false
            let isSource entry =
                match attribute entry "key", source with
                | Some key, Some(expected, _) -> String.Equals(key, expected, StringComparison.OrdinalIgnoreCase)
                | _ -> false
            let sectionEntries sectionName =
                match sections sectionName with
                | [] -> []
                | [ section ] when onlyAttributes section [] && String.IsNullOrWhiteSpace section.Value ->
                    let entries = List.ofSeq (section.Elements())
                    match entries with
                    | clear :: tail when clearElement clear -> tail
                    | _ -> entries
                | section :: _ ->
                    add section ("unexpected " + sectionName + " section")
                    []
            for entry in sectionEntries "disabledPackageSources" do
                if entry.Name <> name "add" || not (isSource entry && emptyElement entry && onlyAttributes entry [ "key"; "value" ])
                   || attribute entry "value" <> Some "false" then
                    add entry "disabledPackageSources may not disable the approved source or name another feed"

            let mapping =
                match sectionEntries "packageSourceMapping" with
                | [] -> []
                | [ entry ] when entry.Name = name "packageSource" && isSource entry && entry.HasElements
                                 && String.IsNullOrWhiteSpace entry.Value && onlyAttributes entry [ "key" ] ->
                    [ for pattern in entry.Elements() do
                          match attribute pattern "pattern" with
                          | Some value when pattern.Name = name "package" && emptyElement pattern && onlyAttributes pattern [ "pattern" ]
                                            && not (String.IsNullOrWhiteSpace value) -> yield value
                          | _ -> add pattern "unexpected packageSourceMapping pattern" ]
                | entry :: _ ->
                    add entry "packageSourceMapping must name only the configured package source"
                    []
            List.ofSeq findings,
            source |> Option.map (fun (_, endpoint) -> { Path = path; Source = endpoint; Audit = audit.IsSome; Mapping = mapping })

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

    let rec private resolveDirectory (directory: DirectoryInfo) =
        match directory.Parent with
        | null -> directory.FullName
        | parent ->
            let entry = DirectoryInfo(Path.Combine(resolveDirectory parent, directory.Name))
            if not entry.Exists then entry.FullName
            else
                match entry.ResolveLinkTarget(returnFinalTarget = true) with
                | null -> entry.FullName
                | target -> resolveDirectory (DirectoryInfo target.FullName)

    let private hostPath root canonical path =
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
        HashSet<string>(
            [ "RestoreConfigFile"; "RestoreSources"; "RestoreAdditionalProjectSources"; "_RestoreSourcesOverride"
              "RestoreFallbackFolders"; "RestoreAdditionalProjectFallbackFolders"; "RestoreAdditionalProjectFallbackFoldersExcludes"
              "_RestoreFallbackFoldersOverride"; "RestorePackagesPath"; "_RestorePackagesPathOverride"
              "RestoreRepositoryPath"; "_RestoreRepositoryPathOverride"; "RestoreRootConfigDirectory"
              "RestoreTaskAssemblyFile"; "RestoreTargetsPath"; "NuGetRestoreTargets"; "RestorePackagesConfig"
              "NuGetAuditSources"; "NuGetAuditMode"; "NuGetAuditLevel"
              "NuGetLockFilePath"; "RestoreDoNotWriteDependencyGraphSpec" ], StringComparer.OrdinalIgnoreCase)

    let private inspectProject path evaluated (document: XDocument) =
        [ let project = document.Root
          if isNull project || project.Name.LocalName <> "Project" then
              yield graphError path "MSBuild input must have a Project root"
          else
              if evaluated then
                  for attribute in project.Attributes() do
                      if String.Equals(attribute.Name.LocalName, "TreatAsLocalProperty", StringComparison.OrdinalIgnoreCase)
                         && not (String.IsNullOrWhiteSpace attribute.Value) then
                          yield feed path (line project) "local MSBuild properties are not permitted in evaluated restore inputs"
              for element in project.Descendants() do
                  if (sourceProperties.Contains element.Name.LocalName || String.Equals(element.Name.LocalName, "NuGetAudit", StringComparison.OrdinalIgnoreCase))
                     && not (String.IsNullOrWhiteSpace element.Value) then
                      yield feed path (line element) (element.Name.LocalName + " must not override approved restore settings") ]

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
                    let errors, source = inspectConfig path approved (load path)
                    findings.AddRange(errors |> List.map (fun finding -> { finding with Path = display }))
                    source
                else
                    findings.Add(feed display 0 "NuGet config must be an existing, ordinary local file without redirecting links")
                    None
            with :? XmlException | :? IOException | :? UnauthorizedAccessException ->
                findings.Add(feed display 0 "NuGet config could not be parsed")
                None
        let canonicalConfig = inspect canonical defaultFeeds rootConfig
        let selected, selectedAlias =
            match explicitPath with
            | None -> canonicalConfig, None
            | Some path ->
                try
                    let path = Path.GetFullPath path
                    match hostPath root canonical path with
                    | Some resolved when pathEquals canonical resolved -> canonicalConfig, None
                    | Some resolved ->
                        inspect resolved hostFeeds "--configfile", Some path
                    | None ->
                        findings.Add(feed "--configfile" 0 "override must be an ordinary local file outside the checkout or ignored by Git")
                        canonicalConfig, None
                with :? ArgumentException | :? IOException | :? UnauthorizedAccessException ->
                    findings.Add(feed "--configfile" 0 "override is not an authorized local path")
                    canonicalConfig, None
        for path in paths do
            if not (pathEquals canonical path || (selected |> Option.exists (fun config -> pathEquals config.Path path))
                    || (selectedAlias |> Option.exists (pathEquals path))) then
                inspect path defaultFeeds (relative root path) |> ignore
        for entry in Environment.GetEnvironmentVariables() |> Seq.cast<DictionaryEntry> do
            let property = entry.Key :?> string
            if (sourceProperties.Contains property || String.Equals(property, "NUGET_FALLBACK_PACKAGES", StringComparison.OrdinalIgnoreCase))
               && not (String.IsNullOrWhiteSpace(entry.Value :?> string)) then
                findings.Add(feed rootConfig 0 (property + " is set in the environment; select sources with --configfile"))

        for path in Repo.enumerateSourceFiles root [] [ ".props"; ".targets"; ".proj"; ".csproj"; ".fsproj" ] do
            try
                findings.AddRange(inspectProject path false (load (Path.Combine(root, path))))
            with :? XmlException | :? IOException | :? UnauthorizedAccessException ->
                findings.Add(graphError path "MSBuild XML could not be read before restore")

        match selected with
        | Some config when findings.Count = 0 -> Ok config
        | _ -> Error(List.ofSeq findings)

    let private inTemporaryDirectory action =
        let directory = Directory.CreateTempSubdirectory("ghcp-restore-")
        try action directory.FullName
        finally directory.Delete(true)

    let private usingDocuments target action =
        try action ()
        with
        | :? JsonException as error ->
            Error [ graphError target (sprintf "invalid MSBuild/NuGet JSON at line %O, byte %O" error.LineNumber error.BytePositionInLine) ]
        | :? InvalidOperationException | :? KeyNotFoundException ->
            Error [ graphError target "MSBuild/NuGet JSON omitted a required field or used an invalid type" ]
        | :? IOException | :? UnauthorizedAccessException | :? XmlException | :? ArgumentException ->
            Error [ graphError target "MSBuild/NuGet input or output file is missing, unreadable or malformed" ]

    let private writeConfig directory (config: Config) =
        let path = Path.Combine(directory, "nuget.config")
        use stream = new FileStream(path, FileMode.CreateNew)
        use writer = XmlWriter.Create stream
        let clear () =
            writer.WriteStartElement "clear"
            writer.WriteEndElement()
        let source section endpoint =
            writer.WriteStartElement section
            clear ()
            writer.WriteStartElement "add"
            writer.WriteAttributeString("key", "nuget.org")
            writer.WriteAttributeString("value", endpoint)
            writer.WriteAttributeString("protocolVersion", if endpoint = v3 then "3" else "2")
            writer.WriteEndElement()
            writer.WriteEndElement()
        writer.WriteStartElement "configuration"
        source "packageSources" config.Source
        if config.Audit then source "auditSources" v3
        if not config.Mapping.IsEmpty then
            writer.WriteStartElement "packageSourceMapping"
            clear ()
            writer.WriteStartElement "packageSource"
            writer.WriteAttributeString("key", "nuget.org")
            for pattern in config.Mapping do
                writer.WriteStartElement "package"
                writer.WriteAttributeString("pattern", pattern)
                writer.WriteEndElement()
            writer.WriteEndElement()
            writer.WriteEndElement()
        writer.WriteEndElement()
        path

    let private msbuildTimeout = TimeSpan.FromMinutes 2.0
    let private sdkPaths = ConcurrentDictionary<string, Lazy<Result<string, Finding list>>>(pathComparer)
    let private str (json: JsonElement) key = json.GetProperty(key: string).GetString()
    let private failed target message = Error [ graphError target message ]

    let private resolveSdk root environment =
        sdkPaths.GetOrAdd(root, fun root -> lazy (
            usingDocuments rootConfig (fun () -> inTemporaryDirectory (fun directory ->
                let project = Path.Combine(directory, "sdk.proj")
                File.WriteAllText(project, "<Project/>")
                let queried = Proc.runCapture root environment (Some msbuildTimeout) "dotnet"
                                  [ "msbuild"; project; "-nologo"; "-nr:false"; "-noAutoResponse"; "-getProperty:MSBuildToolsPath,MSBuildVersion" ]
                if queried.ExitCode <> 0 || queried.TimedOut || queried.Truncated then
                    failed rootConfig "could not identify MSBuild's selected SDK"
                else
                    use document = JsonDocument.Parse queried.Stdout
                    let path = str (document.RootElement.GetProperty "Properties") "MSBuildToolsPath" |> Path.GetFullPath |> Path.TrimEndingDirectorySeparator
                    Ok path)))).Value

    // The child reads typed events using the same SDK that wrote the binlog. In particular,
    // ProjectImported events do not depend on extensions or on MSBuildAllProjects being complete.
    let private readImports = """
open System
open System.IO
open System.Collections.Generic
open System.Text.Json
open Microsoft.Build.Framework
open Microsoft.Build.Logging

let expectedTaskAssembly = fsi.CommandLineArgs.[1]
let comparison = if Boolean.Parse(fsi.CommandLineArgs.[2]) then StringComparison.OrdinalIgnoreCase else StringComparison.Ordinal
for pair in Array.chunkBySize 2 (Array.skip 3 fsi.CommandLineArgs) do
    let files = HashSet<string>(StringComparer.Ordinal)
    let mutable graphTask = false
    let mutable completed = false
    let replay = BinaryLogReplayEventSource()
    replay.AnyEventRaised.Add(fun args ->
        match args with
        | :? ProjectImportedEventArgs as import when not import.ImportIgnored && not (String.IsNullOrEmpty import.ImportedProjectFile) ->
            files.Add import.ImportedProjectFile |> ignore
        | :? ProjectEvaluationFinishedEventArgs as project when not (String.IsNullOrEmpty project.ProjectFile) ->
            files.Add project.ProjectFile |> ignore
        | :? TaskStartedEventArgs as task when task.TaskName = "WriteRestoreGraphTask" || task.TaskName = "NuGet.Build.Tasks.WriteRestoreGraphTask" ->
            graphTask <- graphTask || String.Equals(task.TaskAssemblyLocation, expectedTaskAssembly, comparison)
        | :? BuildFinishedEventArgs as build -> completed <- build.Succeeded
        | _ -> ())
    replay.Replay(pair.[0])
    if graphTask && completed && files.Count > 0 then
        File.WriteAllText(pair.[1], JsonSerializer.Serialize(files))
"""

    // This is the SDK's own graph consumer used by the MSBuild restore task. Once the
    // approved graph is loaded it does not open/evaluate any MSBuild project.
    let private executeRestore = """
open System
open System.Threading
open NuGet.Build.Tasks
open NuGet.Commands
open NuGet.Common
open NuGet.ProjectModel

type RestoreLogger() =
    inherit LoggerBase()
    override _.Log(message: ILogMessage) =
        if message.Level >= LogLevel.Warning then
            Console.Error.WriteLine(sprintf "%O %O: %s" message.Level message.Code message.Message)
        elif message.Level >= LogLevel.Minimal then Console.WriteLine(message.Message)
    override this.LogAsync(message: ILogMessage) =
        this.Log(message)
        System.Threading.Tasks.Task.CompletedTask

let graph = DependencyGraphSpec.Load(fsi.CommandLineArgs.[1])
// MSBuild normally establishes this context. NuGet uses it to find the SDK's certificate bundles.
AppContext.SetData("Microsoft.DotNet.Sdk.Root", fsi.CommandLineArgs.[3])
for project in graph.Projects do
    // Only the private, freshly written path changes. The approved XML is identical.
    project.RestoreMetadata.ConfigFilePaths <- [| fsi.CommandLineArgs.[2] |]
let results = BuildTasksUtility.RestoreAsync(graph, false, false, true, false, false, false, false, false, false, false,
                                            null, RestoreLogger(), CancellationToken.None).GetAwaiter().GetResult()
exit (if results.Count = graph.Restore.Count && Seq.forall (fun (result: RestoreSummary) -> result.Success) results then 0 else 1)
"""

    let private runSdk root environment timeout sdk directory assemblies body args =
        let script = Path.Combine(directory, "worker.fsx")
        use writer = new StreamWriter(script, append = false)
        writer.WriteLine("#I " + JsonSerializer.Serialize<string> sdk)
        for assembly in assemblies do
            writer.WriteLine("#r " + JsonSerializer.Serialize<string>(Path.Combine(sdk, assembly + ".dll")))
        writer.WriteLine(body: string)
        writer.Close()
        Proc.runCapture root environment (Some timeout) "dotnet"
            ([ "exec"; Path.Combine(sdk, "FSharp", "fsi.dll"); "--nologo"; "--noninteractive"; "--exec"; script ] @ args)

    let private noLinkedDirectories root path =
        let rec climb (directory: DirectoryInfo) =
            pathEquals root directory.FullName
            || (not (isNull directory.Parent)
                && (isNull directory.LinkTarget && (not directory.Exists || not (directory.Attributes.HasFlag FileAttributes.ReparsePoint)))
                && climb directory.Parent)
        climb (DirectoryInfo path)

    let private hostSetting environment variable =
        environment
        |> List.tryPick (fun (key, value) ->
            if String.Equals(key, variable, StringComparison.OrdinalIgnoreCase) then Some value else None)
        |> Option.defaultWith (fun () -> Environment.GetEnvironmentVariable variable |> Option.ofObj)
        |> Option.filter (String.IsNullOrWhiteSpace >> not)

    let private packageFolder root environment =
        let packages =
            match hostSetting environment "NUGET_PACKAGES" with
            | Some folder -> folder
            | None ->
                let home = hostSetting environment "DOTNET_CLI_HOME" |> Option.defaultWith (fun () -> Environment.GetFolderPath Environment.SpecialFolder.UserProfile)
                Path.Combine(home, ".nuget", "packages")
        if Path.IsPathFullyQualified packages && not (Uri(packages).IsUnc) then
            let folder = Path.GetFullPath packages |> Path.TrimEndingDirectorySeparator
            let physicalFolder = resolveDirectory (DirectoryInfo folder)
            let physicalRoot = resolveDirectory (DirectoryInfo root)
            if pathEquals physicalRoot physicalFolder || under physicalRoot physicalFolder || Uri(physicalFolder).IsUnc then
                Error [ feed rootConfig 0 "host global packages folder must not resolve inside the checkout or to a network share" ]
            else Ok folder
        else Error [ feed rootConfig 0 "host global packages folder must be an absolute local path outside the checkout" ]

    let private approvedPath (expected: string) (actual: string) =
        Path.IsPathFullyQualified actual && pathEquals expected (Path.GetFullPath actual |> Path.TrimEndingDirectorySeparator)

    let private auditEnabled (restore: JsonElement) =
        match restore.TryGetProperty "restoreAuditProperties" with
        | true, audit ->
            match audit.TryGetProperty "enableAudit" with
            | true, enabled -> not (String.Equals(enabled.GetString(), "false", StringComparison.OrdinalIgnoreCase))
            | _ -> true
        | _ -> true

    let private inspectMetadata root display configPath packages source allowedOffline (restore: JsonElement) =
        let path = str restore "projectPath"
        let output = str restore "outputPath" |> Path.TrimEndingDirectorySeparator
        let locks = restore.GetProperty "restoreLockProperties"
        let configPaths = restore.GetProperty "configFilePaths"
        let mutable sources = Set.empty
        let findings =
            [ if not (Path.IsPathFullyQualified path && under root path && ordinaryFile (Some root) path
                       && pathEquals path (str restore "projectUniqueName")) then
                  yield feed display 0 "restore graph must name an ordinary checkout project"
              if not (Path.IsPathFullyQualified output && under root output && noLinkedDirectories root output) then
                  yield feed display 0 "restore output directory must be local and inside the checkout"
              if str restore "projectStyle" <> "PackageReference" || not ((locks.GetProperty "restoreLockedMode").GetBoolean())
                 || (match locks.TryGetProperty "nuGetLockFilePath" with true, value -> not (String.IsNullOrEmpty(value.GetString())) | _ -> false) then
                  yield feed display 0 "restore must use locked PackageReference with the default lockfile path"
              if not (approvedPath packages (str restore "packagesPath")) then
                  yield feed display 0 "effective packages directory does not match the host's global packages folder"
              match restore.TryGetProperty "fallbackFolders" with
              | true, folders when folders.GetArrayLength() <> 0 -> yield feed display 0 "effective restore fallback folders are not permitted"
              | _ -> ()
              if configPaths.GetArrayLength() <> 1 || not (pathEquals configPath (configPaths.[0].GetString())) then
                  yield feed display 0 "effective RestoreConfigFile does not match the generated configuration"
              for entry in (restore.GetProperty "sources").EnumerateObject() do
                  if sources.Contains entry.Name || (not (entry.Name = source || List.exists (fun path -> approvedPath path entry.Name) allowedOffline))
                     || (entry.Value.EnumerateObject() |> Seq.isEmpty |> not) then
                      yield feed display 0 "effective restore source or its metadata is not approved"
                  sources <- sources.Add entry.Name
              if not (sources.Contains source) then yield feed display 0 "NuGet restore graph has no approved source" ]
        if findings.IsEmpty then Ok { Path = path; OutputPath = output; Sources = sources; AuditEnabled = auditEnabled restore }
        else Error findings

    let private inspectGraph root target expected (config: Config) configPath packages sdk audited (paths: string[]) (document: JsonElement) =
        let entries = HashSet<string>(pathComparer)
        let evaluated = HashSet<string>(paths, pathComparer)
        let projects = document.GetProperty("projects")
        let allowedOffline = [ Path.Combine(Repo.parentDirectory (Repo.parentDirectory sdk), "library-packs"); Path.Combine(sdk, "FSharp", "library-packs") ]
        let mutable approved = Map.empty
        let outputs = HashSet<string>(pathComparer)
        let findings =
            [ for entry in (document.GetProperty "restore").EnumerateObject() do
                  if not (entries.Add entry.Name && (projects.TryGetProperty(entry.Name) |> fst)) then
                      yield graphError target "NuGet restore entry point is duplicate or absent from its project graph"
              if entries.Count = 0 then yield graphError target "NuGet did not produce any restore entry points"
              for path in expected do
                  if not (entries.Contains path) then yield graphError (relative root path) "project was omitted from the NuGet restore graph"
              for project in projects.EnumerateObject() do
                  let path = relative root project.Name
                  match inspectMetadata root path configPath packages config.Source allowedOffline (project.Value.GetProperty "restore") with
                  | Error findings -> yield! findings
                  | Ok plan ->
                      if not (pathEquals plan.Path project.Name && evaluated.Contains plan.Path) then
                          yield graphError path "restore specification project was not evaluated by MSBuild"
                      elif not (entries.Contains project.Name && outputs.Add plan.OutputPath) then
                          yield graphError path "restore project is not an entry point or shares an output directory"
                      elif plan.AuditEnabled <> audited then
                          yield feed path 0 "effective NuGetAudit does not match host policy"
                      else approved <- Map.add plan.Path plan approved ]
        if findings.IsEmpty then Ok approved else Error findings

    let private inspectEvaluatedFiles root target sdk (paths: string[]) =
        let fullTarget = Path.GetFullPath(target, root)
        let dotnet = Repo.parentDirectory (Repo.parentDirectory sdk)
        let installed = [ sdk; Path.Combine(dotnet, "packs"); Path.Combine(dotnet, "sdk-manifests") ]
        [ for path in paths do
              if not (Path.IsPathFullyQualified path) then yield graphError target "MSBuild reported an invalid evaluated path"
              elif installed |> List.exists (fun sdkRoot -> under sdkRoot path && ordinaryFile (Some sdkRoot) path) then ()
              elif pathEquals path fullTarget && String.Equals(Path.GetExtension path, ".slnx", StringComparison.OrdinalIgnoreCase) then ()
              elif pathEquals path (fullTarget + ".metaproj") && not (File.Exists path) then ()
              elif not (under root path && ordinaryFile (Some root) path) then
                  yield feed (relative root path) 0 "evaluated MSBuild project or import is outside the checkout or redirects through a link"
              else yield! inspectProject (relative root path) true (load path) ]

    let private graphQuery root environment target fullPath (inputs: string list) (packages: string) (configPath: string) directory configuration rid =
        let graphPath = Path.Combine(directory, "graph.json")
        let logPath = Path.Combine(directory, "evaluation.binlog")
        let reportPath = Path.Combine(directory, "evaluated.json")
        let result =
            Proc.runCapture root environment (Some msbuildTimeout) "dotnet"
                [ yield! [ "msbuild"; fullPath; "-nologo"; "-nr:false"; "-noAutoResponse"; "-t:GenerateRestoreGraphFile"
                           "-p:RestoreUseStaticGraphEvaluation=false"; "-p:RestoreLockedMode=true"; "-p:ExcludeRestorePackageImports=true" ]
                  yield "-bl:" + logPath + ";ProjectImports=None"
                  yield "-p:RestoreGraphOutputPath=" + Uri.EscapeDataString graphPath
                  yield "-p:RestoreConfigFile=" + Uri.EscapeDataString configPath
                  yield "-p:RestorePackagesPath=" + Uri.EscapeDataString packages
                  if not (List.isEmpty inputs) then
                      yield sprintf "-p:RestoreGraphProjectInput=\"%s\"" (String.Join(';', inputs |> List.map (fun path -> Uri.EscapeDataString path)))
                  for value in Option.toList configuration do yield "-p:Configuration=" + value
                  for value in Option.toList rid do yield "-p:RuntimeIdentifier=" + value ]
        if result.TimedOut then failed target "NuGet restore graph query timed out"
        elif result.Truncated then failed target "NuGet restore graph query output exceeded the capture limit"
        elif result.ExitCode <> 0 then failed target (sprintf "NuGet restore graph query failed (exit %d)" result.ExitCode)
        elif not (ordinaryFile (Some directory) graphPath && ordinaryFile (Some directory) logPath) then
            failed target "NuGet restore graph query produced no graph or evaluation record"
        else Ok(graphPath, logPath, reportPath, configPath)

    let private collectGraphs root environment target inputs cells (config: Config) projectResult =
        let fullPath = Path.GetFullPath(target, root)
        if not (File.Exists fullPath) then failed target "restore input does not exist"
        else
            usingDocuments target (fun () ->
                resolveSdk root environment |> Result.bind (fun sdk ->
                packageFolder root environment |> Result.bind (fun packages ->
                inTemporaryDirectory (fun directory ->
                    let graphInputs = List.map (fun path -> Path.GetFullPath(path, root)) inputs
                    let expected =
                        if not graphInputs.IsEmpty then graphInputs
                        elif String.Equals(Path.GetExtension fullPath, ".slnx", StringComparison.OrdinalIgnoreCase) then
                            [ for project in (load fullPath).Descendants(name "Project") do
                                  let path = project.Attribute(name "Path")
                                  if isNull path then raise (XmlException "solution project is missing Path")
                                  yield Path.GetFullPath(path.Value, root) ]
                        else [ fullPath ]
                    let labelError (configuration, rid) findings =
                        match configuration, rid with
                        | Some configuration, Some rid ->
                            let label = configuration + "/" + (if rid = "" then "neutral" else rid)
                            findings |> List.map (fun finding -> { finding with Message = label + ": " + finding.Message })
                        | _ -> findings
                    let evaluate index (configuration, rid as cell) = async {
                        let dir = Directory.CreateDirectory(Path.Combine(directory, string index)).FullName
                        let configPath = writeConfig dir config
                        return cell,
                            graphQuery root environment target fullPath graphInputs packages configPath dir configuration rid
                            |> Result.mapError (labelError cell) }
                    let results = cells |> List.mapi evaluate |> fun work -> Async.Parallel(work, maxDegreeOfParallelism = min 4 Environment.ProcessorCount) |> Async.RunSynchronously
                    match results |> Array.tryPick (function _, Error findings -> Some findings | _ -> None) with
                    | Some findings -> Error findings
                    | None ->
                        let jobs = results |> Array.choose (function cell, Ok files -> Some(cell, files) | _ -> None)
                        let imports =
                            runSdk directory environment msbuildTimeout sdk directory [ "Microsoft.Build.Framework"; "Microsoft.Build" ] readImports
                                [ yield Path.Combine(sdk, "NuGet.Build.Tasks.dll")
                                  yield string (Object.ReferenceEquals(pathComparer, StringComparer.OrdinalIgnoreCase))
                                  for _, (_, logPath, reportPath, _) in jobs do yield! [ logPath; reportPath ] ]
                        if imports.ExitCode <> 0 || imports.TimedOut || imports.Truncated then
                            failed target ("MSBuild evaluation could not be verified: " + imports.Stderr)
                        else
                            let audited = hostSetting environment "NuGetAudit" |> Option.forall (fun value -> not (String.Equals(value, "false", StringComparison.OrdinalIgnoreCase)))
                            let inspect (cell, (graphPath, _, reportPath, configPath)) =
                                if not (File.Exists reportPath) then failed target "MSBuild did not record the SDK NuGet graph task and evaluated files"
                                else
                                    use report = File.OpenRead reportPath
                                    let paths = JsonSerializer.Deserialize<string[]>(report)
                                    match inspectEvaluatedFiles root target sdk paths with
                                    | _ :: _ as findings -> Error findings
                                    | [] ->
                                        let bytes = File.ReadAllBytes graphPath
                                        use graph = JsonDocument.Parse(ReadOnlyMemory bytes)
                                        inspectGraph root target expected config configPath packages sdk audited paths graph.RootElement
                                        |> Result.map (fun projects -> projectResult cell sdk packages projects bytes)
                            jobs |> Array.fold (fun result (cell, _ as job) ->
                                result |> Result.bind (fun values ->
                                    inspect job |> Result.map (fun value -> value :: values) |> Result.mapError (labelError cell))) (Ok [])))))

    let private approvedGraph root target config sdk packages projects bytes =
        { Root = root; Target = target; Sdk = sdk; Config = config; PackagesPath = packages; Projects = projects; Bytes = bytes }

    /// Approve the exact SDK dependency specification and every file MSBuild evaluated. The bytes,
    /// not the arguments that produced them, authorize the network-capable phase.
    let checkGraph root environment target inputs configuration rid (config: Config) =
        collectGraphs root environment target inputs [ (configuration, rid) ] config (fun _ -> approvedGraph root target config)
        |> Result.map List.exactlyOne

    let checkMatrix root environment target inputs matrix (config: Config) =
        let cells = matrix |> List.map (fun (configuration, rid) -> Some configuration, Some rid)
        // The same portable graph already contains the complete analyzer input set. Only this
        // exact cell is executable; the remaining matrix cells are policy checks, not restore plans.
        collectGraphs root environment target inputs cells config (fun cell sdk packages projects bytes ->
            if cell = (Some "Debug", Some "") then Some(approvedGraph root target config sdk packages projects bytes) else None)
        |> Result.map (List.tryPick id)

    let private readJson root path =
        if not (ordinaryFile (Some root) path) then raise (IOException "restore artifact is not an ordinary file")
        use stream = File.OpenRead path
        JsonDocument.Parse stream

    let private checkArtifacts (graph: Graph) configPath =
        [ for KeyValue(path, project) in graph.Projects do
              let display = relative graph.Root path
              let output file = Path.Combine(project.OutputPath, file)
              let sameMetadata metadata =
                  let offline = project.Sources |> Set.remove graph.Config.Source |> Set.toList
                  match inspectMetadata graph.Root display configPath graph.PackagesPath graph.Config.Source offline metadata with
                  | Ok actual when actual = project -> []
                  | Ok _ -> [ graphError display "restored project metadata differs from the approved graph" ]
                  | Error findings -> findings
              use assets = readJson graph.Root (output "project.assets.json")
              yield! sameMetadata (assets.RootElement.GetProperty("project").GetProperty "restore")
              let folders = assets.RootElement.GetProperty("packageFolders").EnumerateObject() |> Seq.toList
              match folders with
              | [ folder ] when approvedPath graph.PackagesPath folder.Name -> ()
              | _ -> yield feed display 0 "restored assets reference an unapproved package folder"
              use spec = readJson graph.Root (output (Path.GetFileName path + ".nuget.dgspec.json"))
              yield! sameMetadata (spec.RootElement.GetProperty("projects").GetProperty(path).GetProperty "restore")
              use cache = readJson graph.Root (output "project.nuget.cache")
              if not ((cache.RootElement.GetProperty "success").GetBoolean() && pathEquals path (str cache.RootElement "projectFilePath")) then
                  yield graphError display "restore cache did not record a successful restore of this project" ]

    let restore root environment timeout (graph: Graph) : Result<Proc.ProcessResult, Finding list> =
        if not (pathEquals root graph.Root) then invalidArg (nameof root) "restore graph belongs to another checkout"
        let findings =
            [ for KeyValue(path, project) in graph.Projects do
                  if not (noLinkedDirectories root project.OutputPath) then
                      yield graphError (relative root path) "approved restore output directory now redirects through a link"
                  let lockPath = Path.Combine(Path.GetDirectoryName path, "packages.lock.json")
                  if not (ordinaryFile (Some root) lockPath) then
                      yield graphError (relative root path) "locked restore requires an ordinary packages.lock.json" ]
        if not findings.IsEmpty then Error findings
        else
            usingDocuments graph.Target (fun () -> inTemporaryDirectory (fun directory ->
                let configPath = writeConfig directory graph.Config
                let graphPath = Path.Combine(directory, "graph.json")
                File.WriteAllBytes(graphPath, graph.Bytes)
                let result =
                    runSdk directory environment timeout graph.Sdk directory
                        [ "Microsoft.Build.Framework"; "Microsoft.Build.Utilities.Core"; "NuGet.Common"; "NuGet.Configuration"
                          "NuGet.Frameworks"; "NuGet.Versioning"; "NuGet.LibraryModel"; "NuGet.ProjectModel"; "NuGet.Commands"
                          "NuGet.Build.Tasks" ] executeRestore [ graphPath; configPath; graph.Sdk ]
                if result.ExitCode <> 0 then Ok result
                elif result.TimedOut || result.Truncated then failed graph.Target "restore timed out or its output was truncated"
                else
                    match checkArtifacts graph configPath with
                    | [] -> Ok result
                    | findings -> Error findings))
