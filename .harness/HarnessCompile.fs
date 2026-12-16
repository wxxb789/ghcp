namespace Ghcp.Harness

module HarnessCompile =

    open System
    open System.IO
    open System.Text.Json
    open System.Text.RegularExpressions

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
            match
                File.ReadAllLines path
                |> Array.map (fun line -> line.Trim())
                |> Array.filter (fun line -> line <> "")
            with
            | [| version |] when Regex.IsMatch(version, @"^\d+\.\d+\.\d+$") -> Some version
            | _ -> None

    let isCi () : bool =
        match Environment.GetEnvironmentVariable "CI" with
        | null -> false
        | value -> value.Equals("true", StringComparison.OrdinalIgnoreCase)

    /// `dotnet --list-sdks` reports `<version> [<directory above sdk>]` per line.
    let installedSdks (root: string) : (string * string) list =
        let result = Proc.runCaptureIn root "dotnet" [ "--list-sdks" ]

        if result.ExitCode <> 0 then
            failwithf "dotnet --list-sdks exited %d: %s" result.ExitCode result.Stderr

        Output.nonEmptyLines result.Stdout
        |> Array.choose (fun line ->
            let trimmed = line.Trim()
            let openBracket = trimmed.IndexOf '['
            let closeBracket = trimmed.LastIndexOf ']'

            if openBracket <= 0 || closeBracket <= openBracket then
                None
            else
                let version = trimmed.Substring(0, openBracket).Trim()
                let sdkRoot = trimmed.Substring(openBracket + 1, closeBracket - openBracket - 1)
                Some(version, Path.Combine(sdkRoot, version)))
        |> Array.toList

    /// The `Microsoft.NETCore.App.Ref` version an SDK expects for a target framework, from its bundled
    /// `KnownFrameworkReference` table (attribute order is fixed by the SDK).
    let expectedRefPackVersion (bundledVersionsProps: string) (targetFramework: string) : string option =
        let pattern =
            sprintf
                "<KnownFrameworkReference[^>]*?Include=\"Microsoft\\.NETCore\\.App\"[^>]*?TargetFramework=\"%s\"[^>]*?TargetingPackVersion=\"([^\"]+)\""
                (Regex.Escape targetFramework)

        let matched = Regex.Match(bundledVersionsProps, pattern)

        if matched.Success then
            Some matched.Groups.[1].Value
        else
            None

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
                                | value when value.Contains("Microsoft.NETCore.App.Ref", StringComparison.Ordinal) -> found.Add value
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

    let private loadPattern = Regex(@"^#load ""(?<file>[^""]+)""", RegexOptions.Multiline)
    let private compilePattern = Regex(@"<Compile Include=""(?<file>[^""]+)""")

    let manifestLoads (manifest: string) : string list =
        [ for matched in loadPattern.Matches manifest -> matched.Groups.["file"].Value ]

    let projectCompiles (project: string) : string list =
        [ for matched in compilePattern.Matches project -> matched.Groups.["file"].Value ]

    /// The manifest and the net10.0 project must carry the same files in the same order; either one
    /// alone would let the other drift out of the compile proof.
    let manifestDrift (manifest: string) (project: string) : string list =
        let loads = manifestLoads manifest
        let compiles = projectCompiles project

        [ for file in loads do
              if not (List.contains file compiles) then
                  yield sprintf "%s loads %s but %s does not compile it" Manifest file HarnessProject

          for file in compiles do
              if not (List.contains file loads) then
                  yield sprintf "%s compiles %s but %s does not load it" HarnessProject file Manifest ]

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
        let drift =
            manifestDrift
                (File.ReadAllText(Path.Combine(root, Manifest)))
                (File.ReadAllText(Path.Combine(root, HarnessProject)))

        if not drift.IsEmpty then
            Failed(".harness/All.fsx and .harness/Ghcp.Harness.fsproj list different files", drift)
        else
            let build = DotNet.buildHarness root HarnessProject

            if build.ExitCode <> 0 then
                Failed(
                    sprintf "dotnet build %s exited %d" HarnessProject build.ExitCode,
                    Output.failLines (Output.combined build.Stdout build.Stderr)
                )
            else
                let assets = Path.Combine(root, ".harness", "obj", "project.assets.json")

                if not (File.Exists assets) then
                    Failed("`.harness/obj/project.assets.json` is missing after the build", [])
                else
                    match refPackDownloadFailure (refPackDownloadsFrom (File.ReadAllText assets)) with
                    | None -> Compiled "harness compiled for net10.0 with no targeting-pack download"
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
                let sdks = installedSdks root
                let selected = Proc.runCaptureIn root "dotnet" [ "--version" ]

                let selectedVersion =
                    if selected.ExitCode <> 0 || selected.Stdout.Trim() = "" then
                        None
                    else
                        Some(selected.Stdout.Trim())

                let selectedDirectory =
                    selectedVersion
                    |> Option.bind (fun version -> sdks |> List.tryFind (fun (candidate, _) -> candidate = version))
                    |> Option.map snd

                let selectedPack =
                    selectedDirectory
                    |> Option.bind (fun directory ->
                        expectedRefPackVersion
                            (File.ReadAllText(Path.Combine(directory, "Microsoft.NETCoreSdk.BundledVersions.props")))
                            TargetFramework)

                // `dotnet --list-sdks` prints `<version> [<dotnet root>/sdk]`, so the pack root is two
                // directories above the selected SDK directory.
                let packPresent =
                    match selectedDirectory, selectedPack with
                    | Some directory, Some expected ->
                        let dotnetRoot = Repo.parentDirectory(Repo.parentDirectory directory)
                        Directory.Exists(Path.Combine(dotnetRoot, "packs", "Microsoft.NETCore.App.Ref", expected))
                    | _ -> false

                let pinnedDirectory =
                    sdks |> List.tryFind (fun (version, _) -> version = pin) |> Option.map snd

                let pinnedPack =
                    pinnedDirectory
                    |> Option.bind (fun directory ->
                        expectedRefPackVersion
                            (File.ReadAllText(Path.Combine(directory, "Microsoft.NETCoreSdk.BundledVersions.props")))
                            TargetFramework)

                match
                    precheck
                        { Pin = Some pin
                          Ci = isCi ()
                          SelectedVersion = selectedVersion
                          SelectedPack = selectedPack
                          PackPresent = packPresent
                          PinnedInstalled = pinnedDirectory.IsSome
                          PinnedPack = pinnedPack }
                with
                | Blocked(detail, lines) -> Failed(detail, lines)
                | Ready note ->
                    match tryBuild root with
                    | Compiled detail -> Compiled(sprintf "%s (%s; ref pack %s)" detail note (defaultArg selectedPack "-"))
                    | other -> other
        with ex ->
            Failed(ex.Message, [])
