namespace Ghcp.Harness

module BenchBaseline =

    open System
    open System.IO
    open System.Text.Json

    /// Dated pin (2026-12-28): ghc-proxy 0.12.6 is the released package whose src matches the
    /// parity oracle commit ee0b3d56 (`v0.12.6-1-glyph`; only msc-auth/harness files differ).
    /// The npm latest on the pin date is 0.14.4, whose wire changes are not in the parity audit.
    [<Literal>]
    let PinnedVersion = "0.12.6"

    [<Literal>]
    let ManifestDirectory = "bench/baseline"

    [<Literal>]
    let BaselineRelativeDirectory = "artifacts/baseline"

    let baselineDirectory (root: string) : string =
        Path.Combine(root, "artifacts", "baseline")

    let packageDirectory (root: string) : string =
        Path.Combine(baselineDirectory root, "node_modules", "ghc-proxy")

    let entryScript (root: string) : string =
        Path.Combine(packageDirectory root, "dist", "main.mjs")

    let installedVersion (root: string) : string option =
        let packageJson = Path.Combine(packageDirectory root, "package.json")
        if not (File.Exists packageJson) then None
        else
            try
                use document = JsonDocument.Parse(File.ReadAllBytes packageJson)
                BenchJson.stringValue (BenchJson.tryProperty "version" document.RootElement)
            with :? JsonException ->
                None

    let isInstalled (root: string) : bool =
        installedVersion root = Some PinnedVersion && File.Exists(entryScript root)

    let ensureManifest (root: string) : unit =
        let manifestDirectory = Path.Combine(root, ManifestDirectory)
        let packageJson = Path.Combine(manifestDirectory, "package.json")
        let lockFile = Path.Combine(manifestDirectory, "package-lock.json")
        for file in [ packageJson; lockFile ] do
            if not (File.Exists file) then
                failwithf "bench baseline manifest is missing: %s" file

    /// Installs the pinned ghc-proxy package into artifacts/baseline/ from the committed
    /// package.json + package-lock.json. Already-installed matching trees are reused.
    let setup (root: string) : int =
        ensureManifest root
        if isInstalled root then
            Console.Out.WriteLine(sprintf "bench baseline: ghc-proxy %s already installed" PinnedVersion)
            0
        else
            let target = baselineDirectory root
            Directory.CreateDirectory target |> ignore
            let manifestDirectory = Path.Combine(root, ManifestDirectory)
            File.Copy(Path.Combine(manifestDirectory, "package.json"), Path.Combine(target, "package.json"), true)
            File.Copy(Path.Combine(manifestDirectory, "package-lock.json"), Path.Combine(target, "package-lock.json"), true)
            let result =
                Proc.runCapture
                    root
                    DotNet.environment
                    (Some(TimeSpan.FromMinutes(10.0)))
                    "npm"
                    [ "ci"; "--omit=dev"; "--no-audit"; "--no-fund"; "--prefix"; target ]
            if result.ExitCode <> 0 then
                Console.Error.Write result.Stderr
                Console.Out.Write result.Stdout
                Console.Error.WriteLine(sprintf "bench baseline: npm ci exited %d" result.ExitCode)
                1
            elif not (isInstalled root) then
                Console.Error.WriteLine(
                    sprintf "bench baseline: installed package is not ghc-proxy %s" PinnedVersion)
                1
            else
                Console.Out.WriteLine(sprintf "bench baseline: installed ghc-proxy %s" PinnedVersion)
                0
