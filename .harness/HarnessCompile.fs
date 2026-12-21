namespace Ghcp.Harness

module HarnessCompile =

    open System
    open System.IO
    open System.Text.Json
    open System.Xml.Linq

    [<Literal>]
    let HarnessProject = ".harness/Ghcp.Harness.fsproj"

    [<Literal>]
    let Manifest = ".harness/All.fsx"

    [<Literal>]
    let private TargetFramework = "net10.0"

    type HarnessCompileOutcome =
        | Compiled of detail: string
        | Failed of detail: string * lines: string list

    /// Everything the compile proof needs to know about the host, gathered by `run` and judged by `precheck`.
    type SdkFacts =
        { Pin: string option
          Ci: bool
          SelectedVersion: string option
          SelectedPack: string option
          PackPresent: bool
          PinnedInstalled: bool
          PinnedPack: string option }

    type Precheck =
        | Ready of note: string
        | Blocked of detail: string * lines: string list

    let pinPath (root: string) : string = Path.Combine(root, ".harness", "dotnet10-sdk.txt")

    /// The exact .NET 10 SDK version that installs the net10.0 targeting pack the selected SDK expects.
    let pinVersion (root: string) : string option =
        let path = pinPath root

        if not (File.Exists path) then
            None
        else
            match HarnessList.read (HarnessList.file root ".harness/dotnet10-sdk.txt") with
            | [ version ] ->
                match Version.TryParse version with
                | true, parsed when parsed.Build >= 0 && parsed.Revision = -1 && parsed.ToString() = version -> Some version
                | _ -> None
            | _ -> None

    let isCi () : bool =
        match Environment.GetEnvironmentVariable "CI" with
        | null -> false
        | value -> value.Equals("true", StringComparison.OrdinalIgnoreCase)

    /// The `Microsoft.NETCore.App.Ref` version an SDK expects for a target framework, from its bundled
    /// `KnownFrameworkReference` table.
    let expectedRefPackVersion (bundledVersionsProps: string) (targetFramework: string) : string option =
        let document = XDocument.Parse bundledVersionsProps
        let attribute name (element: XElement) = element.Attribute(XName.Get name) |> Option.ofObj |> Option.map (fun value -> value.Value)
        document.Descendants(XName.Get "KnownFrameworkReference")
        |> Seq.filter (fun item -> attribute "Include" item = Some "Microsoft.NETCore.App" && attribute "TargetFramework" item = Some targetFramework)
        |> Seq.tryPick (attribute "TargetingPackVersion")

    /// Names of targeting packs the restore asked to download: ref packs are `PackageDownload`s and are
    /// never in the lock file, so a download means the pinned SDK does not match the selected one.
    let refPackDownloadsFrom (assetsJson: string) : string list =
        use document = JsonDocument.Parse assetsJson
        let found = ResizeArray<string>()

        let rec walk (element: JsonElement) =
            match element.ValueKind with
            | JsonValueKind.Object ->
                for property in element.EnumerateObject() do
                    if property.Name = "downloadDependencies" && property.Value.ValueKind = JsonValueKind.Array then
                        for entry in property.Value.EnumerateArray() do
                            match entry.TryGetProperty "name" with
                            | true, name when name.ValueKind = JsonValueKind.String ->
                                match name.GetString() with
                                | null -> ()
                                | value when String.Equals(value, "Microsoft.NETCore.App.Ref", StringComparison.OrdinalIgnoreCase) -> found.Add value
                                | _ -> ()
                            | _ -> ()
                    else
                        walk property.Value
            | JsonValueKind.Array ->
                for entry in element.EnumerateArray() do
                    walk entry
            | _ -> ()

        walk document.RootElement
        List.ofSeq found

    let private projectCompiles (project: string) : string list =
        [ for item in (XDocument.Parse project).Descendants(XName.Get "Compile") do
              match Option.ofObj(item.Attribute(XName.Get "Include")) with
              | Some attribute -> yield attribute.Value
              | None -> () ]

    let private loadDrift manifest project (loads: string list) (compiles: string list) =
        if loads = compiles then []
        else
            let missing =
                [ for file in loads do
                      if not (List.contains file compiles) then
                          yield sprintf "%s loads %s but %s does not compile it" manifest file project
                  for file in compiles do
                      if not (List.contains file loads) then
                          yield sprintf "%s compiles %s but %s does not load it" project file manifest ]
            if missing.IsEmpty then [ sprintf "%s and %s list files in a different order" manifest project ] else missing

    /// The manifest and the net10.0 project must carry the same files in the same order; either one
    /// alone would let the other drift out of the compile proof.
    let manifestDrift (manifest: string) (project: string) : string list =
        let directory = Directory.CreateTempSubdirectory("ghcp-manifest-")
        try
            let script = Path.Combine(directory.FullName, "All.fsx")
            File.WriteAllText(script, manifest)
            match AnalyzerHost.readManifestLoads (Repo.repoRoot ()) script with
            | Ok loaded -> loadDrift Manifest HarnessProject loaded (projectCompiles project)
            | Error message -> failwith message
        finally
            directory.Delete(true)

    let missingPackLines (pin: string) : string list =
        [ sprintf
              "install the .NET 10 SDK pinned in .harness/dotnet10-sdk.txt (%s) next to the global.json SDK; a global.json bump needs a matching pin in the same PR"
              pin ]

    let private pinLine = "the harness targets net10.0, so every CI job installs that SDK next to the global.json SDK"

    /// The judgement half of `harness-compile`: which host facts make the compile proof meaningful.
    let precheck (facts: SdkFacts) : Precheck =
        match facts.Pin with
        | None ->
            Blocked(
                "`.harness/dotnet10-sdk.txt` must hold exactly one `major.minor.patch` SDK version",
                [ pinLine ]
            )
        | Some pin ->
            match facts.SelectedVersion with
            | None -> Blocked("`dotnet --version` printed nothing", [ pinLine ])
            | Some selectedVersion ->
                match facts.SelectedPack with
                | None ->
                    Blocked(
                        "could not read the net10.0 TargetingPackVersion from the selected SDK's Microsoft.NETCoreSdk.BundledVersions.props",
                        []
                    )
                | Some expected ->
                    if not facts.PackPresent then
                        Blocked(
                            sprintf "the net10.0 targeting pack %s is missing" expected,
                            missingPackLines pin
                        )
                    else
                        match facts.PinnedInstalled, facts.PinnedPack with
                        | true, Some other when other <> expected ->
                            Blocked(
                                sprintf
                                    "the pinned SDK %s ships Microsoft.NETCore.App.Ref %s for net10.0 but the selected SDK %s expects %s"
                                    pin
                                    other
                                    selectedVersion
                                    expected,
                                [ "bump .harness/dotnet10-sdk.txt in the same PR as global.json" ]
                            )
                        | true, Some _ -> Ready(sprintf "SDK %s (pin %s installed)" selectedVersion pin)
                        | true, None ->
                            Blocked(
                                sprintf "could not read the net10.0 TargetingPackVersion from the installed pinned SDK %s" pin,
                                [ pinLine ]
                            )
                        | false, _ when facts.Ci ->
                            Blocked(
                                sprintf "the pinned .NET 10 SDK %s is not installed and CI=true requires it" pin,
                                missingPackLines pin
                            )
                        | false, _ ->
                            Ready(sprintf "SDK %s (pinned .NET 10 SDK %s is not installed on this host)" selectedVersion pin)

    /// A restore that had to download the net10.0 ref pack means the selected SDK is not the pinned one.
    let refPackDownloadFailure (downloads: string list) : string option =
        if downloads.IsEmpty then
            None
        else
            Some(
                sprintf "the restore downloaded a targeting pack (%s)" (String.Join(", ", downloads))
            )

    let private tryBuild (root: string) : HarnessCompileOutcome =
        let analyzerProject = AnalyzerHostSupport.AnalyzersProject
        let compilePaths project =
            match AnalyzerHostSupport.evaluateMsBuild root project [ ("Configuration", "Release") ] [] [ "Compile" ] with
            | Error message -> failwith message
            | Ok value ->
                value.Items.["Compile"] |> List.map (fun item ->
                    item.FullPath |> Option.defaultWith (fun () -> failwithf "Compile %s has no FullPath in %s" item.Identity project))
        let manifestPath = Path.Combine(root, Manifest)
        let loaded =
            match AnalyzerHost.readManifestLoads root manifestPath with
            | Ok loads -> loads |> List.map (AnalyzerHostSupport.normalizeMsBuildPath (Path.GetDirectoryName manifestPath))
            | Error message -> failwith message
        let loaderLoads =
            match AnalyzerHost.readLoaderLoads root with
            | Ok loads -> loads
            | Error message -> failwith message
        let mainDrift = loadDrift Manifest HarnessProject loaded (compilePaths HarnessProject)
        let loaderDrift = loadDrift "analyzer loader" analyzerProject loaderLoads (compilePaths analyzerProject)
        match mainDrift @ loaderDrift with
        | _ :: _ as drift -> Failed("harness compile and load lists differ", drift)
        | [] ->
            let buildProject project =
                let result = Proc.runCapture root DotNet.environment (Some(TimeSpan.FromMinutes 10.0)) "dotnet"
                                 [ "build"; project; "-c"; "Release"; "--no-restore"; "-warnaserror" ]
                if result.ExitCode = 0 then None
                else Some(Failed(sprintf "dotnet build %s exited %d" project result.ExitCode,
                                 Output.failLines (Output.combined result.Stdout result.Stderr)))

            match buildProject HarnessProject |> Option.orElseWith (fun () -> buildProject analyzerProject) with
            | Some failure -> failure
            | None ->
                let assets = Path.Combine(root, ".harness", "obj", "project.assets.json")

                if not (File.Exists assets) then
                    Failed("`.harness/obj/project.assets.json` is missing after the build", [])
                else
                    match refPackDownloadFailure (refPackDownloadsFrom (File.ReadAllText assets)) with
                    | None -> Compiled "net10.0 harness and net11.0 analyzer harness compiled with no net10.0 targeting-pack download"
                    | Some failure ->
                        Failed(
                            failure,
                            [ "the .NET 10 SDK pinned in .harness/dotnet10-sdk.txt must ship the ref pack the selected SDK expects" ]
                        )

    let run (root: string) : HarnessCompileOutcome =
        try
            match pinVersion root with
            | None ->
                match
                    precheck
                        { Pin = None
                          Ci = isCi ()
                          SelectedVersion = None
                          SelectedPack = None
                          PackPresent = false
                          PinnedInstalled = false
                          PinnedPack = None }
                with
                | Blocked(detail, lines) -> Failed(detail, lines)
                | Ready detail -> Compiled detail
            | Some pin ->
                let selectedVersion, selectedDirectory =
                    match AnalyzerHostSupport.dotnetSdk root with
                    | Ok(value, directory) when not (String.IsNullOrWhiteSpace value) && Directory.Exists directory -> value, directory
                    | Ok _ -> failwith "MSBuild did not report the selected SDK"
                    | Error message -> failwith message
                let packVersion directory =
                    expectedRefPackVersion
                        (File.ReadAllText(Path.Combine(directory, "Microsoft.NETCoreSdk.BundledVersions.props")))
                        TargetFramework
                let selectedPack = packVersion selectedDirectory
                let sdkRoot = Repo.parentDirectory selectedDirectory
                let packPresent =
                    match selectedPack with
                    | Some expected -> Directory.Exists(Path.Combine(Repo.parentDirectory sdkRoot, "packs", "Microsoft.NETCore.App.Ref", expected))
                    | _ -> false
                let pinnedDirectory = Path.Combine(sdkRoot, pin)
                let pinnedInstalled = Directory.Exists pinnedDirectory
                let pinnedPack = if pinnedInstalled then packVersion pinnedDirectory else None

                match
                    precheck
                        { Pin = Some pin
                          Ci = isCi ()
                          SelectedVersion = Some selectedVersion
                          SelectedPack = selectedPack
                          PackPresent = packPresent
                          PinnedInstalled = pinnedInstalled
                          PinnedPack = pinnedPack }
                with
                | Blocked(detail, lines) -> Failed(detail, lines)
                | Ready note ->
                    match tryBuild root with
                    | Compiled detail -> Compiled(sprintf "%s (%s; ref pack %s)" detail note (defaultArg selectedPack "-"))
                    | other -> other
        with ex ->
            Failed(ex.Message, [])
