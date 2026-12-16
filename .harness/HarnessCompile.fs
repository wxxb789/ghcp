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
                    let downloads = refPackDownloadsFrom (File.ReadAllText assets)

                    if downloads.IsEmpty then
                        Compiled "harness compiled for net10.0 with no targeting-pack download"
                    else
                        Failed(
                            sprintf "the restore downloaded a targeting pack (%s)" (String.Join(", ", downloads)),
                            [ "the .NET 10 SDK pinned in .harness/dotnet10-sdk.txt must ship the ref pack the selected SDK expects" ]
                        )

    let run (root: string) : HarnessCompileOutcome =
        try
            match pinVersion root with
            | None ->
                Failed(
                    "`.harness/dotnet10-sdk.txt` must hold exactly one `major.minor.patch` SDK version",
                    [ "the harness targets net10.0, so every CI job installs that SDK next to the global.json SDK" ]
                )
            | Some pin ->
                let sdks = installedSdks root
                let selected = Proc.runCaptureIn root "dotnet" [ "--version" ]
                let selectedVersion = selected.Stdout.Trim()

                if selected.ExitCode <> 0 || selectedVersion = "" then
                    Failed(
                        sprintf "`dotnet --version` exited %d" selected.ExitCode,
                        Output.failLines (Output.combined selected.Stdout selected.Stderr)
                    )
                else
                    match sdks |> List.tryFind (fun (version, _) -> version = selectedVersion) with
                    | None -> Failed(sprintf "`dotnet --version` resolved %s, which is not listed by `dotnet --list-sdks`" selectedVersion, [])
                    | Some(_, selectedDirectory) ->
                        // `dotnet --list-sdks` prints `<version> [<dotnet root>/sdk]`, so the pack root is two
                        // directories above the selected SDK directory.
                        let dotnetRoot = Repo.parentDirectory(Repo.parentDirectory selectedDirectory)

                        let selectedPack =
                            expectedRefPackVersion
                                (File.ReadAllText(Path.Combine(selectedDirectory, "Microsoft.NETCoreSdk.BundledVersions.props")))
                                TargetFramework

                        match selectedPack with
                        | None ->
                            Failed(
                                "could not read the net10.0 TargetingPackVersion from the selected SDK's Microsoft.NETCoreSdk.BundledVersions.props",
                                []
                            )
                        | Some expected ->
                            let refPack = Path.Combine(dotnetRoot, "packs", "Microsoft.NETCore.App.Ref", expected)

                            if not (Directory.Exists refPack) then
                                Failed(
                                    sprintf "the net10.0 targeting pack %s is missing at %s" expected refPack,
                                    [ sprintf
                                          "install the .NET 10 SDK pinned in .harness/dotnet10-sdk.txt (%s) next to the global.json SDK; a global.json bump needs a matching pin in the same PR"
                                          pin ]
                                )
                            else
                                let pinnedPack =
                                    sdks
                                    |> List.tryFind (fun (version, _) -> version = pin)
                                    |> Option.bind (fun (_, pinnedDirectory) ->
                                        expectedRefPackVersion
                                            (File.ReadAllText(Path.Combine(pinnedDirectory, "Microsoft.NETCoreSdk.BundledVersions.props")))
                                            TargetFramework)

                                let finish (note: string) =
                                    match tryBuild root with
                                    | Compiled detail ->
                                        Compiled(sprintf "%s (%s; ref pack %s)" detail note expected)
                                    | other -> other

                                match pinnedPack with
                                | Some other when other <> expected ->
                                    Failed(
                                        sprintf
                                            "the pinned SDK %s ships Microsoft.NETCore.App.Ref %s for net10.0 but the selected SDK %s expects %s"
                                            pin
                                            other
                                            selectedVersion
                                            expected,
                                        [ "bump .harness/dotnet10-sdk.txt in the same PR as global.json" ]
                                    )
                                | Some _ -> finish (sprintf "SDK %s (pin %s installed)" selectedVersion pin)
                                | None ->
                                    finish (
                                        sprintf
                                            "SDK %s (pinned .NET 10 SDK %s is not installed on this host)"
                                            selectedVersion
                                            pin
                                    )
        with ex ->
            Failed(ex.Message, [])
