namespace Ghcp.Harness

module Ui =

    open System
    open System.IO
    open System.IO.Compression
    open System.Security.Cryptography
    open System.Text
    open System.Text.Json

    // The 0017a embedded set, in the fixed order the manifest and the C# index use.
    // Public path, relative segments (combined with the host separator) and content type.
    let private files: (string * string list * string) list =
        [ "/dashboard/index.html", [ "index.html" ], "text/html; charset=utf-8"
          "/dashboard/assets/app.js", [ "assets"; "app.js" ], "text/javascript; charset=utf-8"
          "/dashboard/assets/app.css", [ "assets"; "app.css" ], "text/css; charset=utf-8"
          "/dashboard/theme-init.js", [ "theme-init.js" ], "text/javascript; charset=utf-8" ]

    let private relativePath (segments: string list) : string = Path.Combine(Array.ofList segments)

    let jsSoftLimit = 58_200
    let jsHardLimit = 60_500
    let cssSoftLimit = 12_000
    let cssHardLimit = 20_000

    let private requirement =
        "the ui command needs Node 24 LTS and the standalone pnpm executable on PATH (pnpm.cmd is not supported; CI installs pnpm with standalone: true)"

    /// A controlled failure of one `ui` step; `run` prints it and returns 1.
    exception private UiFailure of string

    let private uiDirectory (root: string) : string = Path.Combine(root, "ui")
    let private distDirectory (root: string) : string = Path.Combine(root, "ui", "dist")
    let private artifactDirectory (root: string) : string = Path.Combine(root, "artifacts", "ui")

    // A developer host may run a newer pnpm than the packageManager pin and may point the registry
    // variables at a local mirror; CI installs the pinned pnpm and uses the default registry.
    let private pnpmEnvironment: (string * string option) list =
        if not (String.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable "CI")) then
            []
        else
            [ "PNPM_CONFIG_PM_ON_FAIL", Some "ignore"
              "npm_config_registry", None
              "pnpm_config_registry", None ]

    let private fail (message: string) : int =
        Console.Error.WriteLine("ui: " + message)
        1

    /// Mutation evidence only: `ui-e2e` proofs need the mutated source compiled and embedded, and a
    /// mutated view legitimately fails the unit suites it also covers. The plain command never sets
    /// this; CI never sets it.
    let private unitGateSkipped () : bool =
        not (String.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable "GHCP_UI_E2E_BUILD_ONLY"))

    let private runPnpm (root: string) (arguments: string list) : ProcCapture =
        Proc.runCapture (uiDirectory root) pnpmEnvironment (Some(TimeSpan.FromMinutes 15.0)) "pnpm" arguments

    let private expectPnpm (root: string) (label: string) (arguments: string list) : unit =
        let result = runPnpm root arguments
        if result.ExitCode <> 0 then
            let detail = Output.failLines (Output.combined result.Stdout result.Stderr) |> String.concat " | "
            raise (UiFailure(sprintf "%s exited %d: %s" label result.ExitCode detail))

    let private toolchainVersion (root: string) : Result<string, string> =
        try
            let result = Proc.runCapture (uiDirectory root) pnpmEnvironment (Some(TimeSpan.FromMinutes 2.0)) "pnpm" [ "--version" ]
            if result.ExitCode = 0 then Ok result.Stdout else Error result.Stderr
        with ex ->
            Error ex.Message

    /// Reads the Vitest JSON reporter's totals; a missing or malformed report fails the command.
    let private vitestTotals (path: string) : Result<int * int, string> =
        if not (File.Exists path) then
            Error "vitest wrote no JSON report"
        else
            try
                use document = JsonDocument.Parse(File.ReadAllText path)
                let root = document.RootElement
                let mutable total = Unchecked.defaultof<JsonElement>
                let mutable failed = Unchecked.defaultof<JsonElement>
                if root.TryGetProperty("numTotalTests", &total) && root.TryGetProperty("numFailedTests", &failed) then
                    Ok(total.GetInt32(), failed.GetInt32())
                else
                    Error "vitest JSON report has no numTotalTests/numFailedTests"
            with ex ->
                Error ex.Message

    let private distFiles (root: string) : string list =
        let dist = distDirectory root
        if not (Directory.Exists dist) then
            raise (UiFailure "vite build produced no ui/dist directory")

        Directory.EnumerateFiles(dist, "*", SearchOption.AllDirectories)
        |> Seq.map (fun path -> Path.GetRelativePath(dist, path))
        |> Seq.sort
        |> List.ofSeq

    let private sha256 (bytes: byte[]) : string = Convert.ToHexStringLower(SHA256.HashData bytes)

    let private compress (create: Stream -> Stream) (bytes: byte[]) : byte[] =
        use output = new MemoryStream()
        let compressor = create output
        compressor.Write(bytes, 0, bytes.Length)
        compressor.Dispose()
        output.ToArray()

    let private brotli (bytes: byte[]) : byte[] =
        compress (fun output -> new BrotliStream(output, CompressionLevel.SmallestSize, true) :> Stream) bytes

    // GZipStream stamps header byte 9 (OS) from the platform that compressed; normalize it to 255
    // ("unknown") so the precompressed bytes, the manifest and the evidence hashes are identical on
    // every RID. The deflate payload itself is platform independent.
    let private normalizeGzip (bytes: byte[]) : byte[] =
        if bytes.Length > 9 then
            bytes.[9] <- 255uy

        bytes

    let private gzip (bytes: byte[]) : byte[] =
        normalizeGzip (compress (fun output -> new GZipStream(output, CompressionLevel.SmallestSize, true) :> Stream) bytes)

    let private writeManifest (path: string) (entries: ResizeArray<string * string * byte[] * byte[] * byte[]>) : unit =
        let text = StringBuilder()
        text.Append("{\n  \"schema\": 1,\n  \"files\": [\n") |> ignore
        let last = entries.Count - 1
        for index in 0 .. last do
            let publicPath, contentType, raw, brotliBytes, gzipBytes = entries.[index]
            let separator = if index = last then "" else ","
            text.Append("    {\n") |> ignore
            text.Append(sprintf "      \"path\": \"%s\",\n" publicPath) |> ignore
            text.Append(sprintf "      \"contentType\": \"%s\",\n" contentType) |> ignore
            text.Append(sprintf "      \"rawSha256\": \"%s\",\n" (sha256 raw)) |> ignore
            text.Append(sprintf "      \"rawBytes\": %d,\n" raw.Length) |> ignore
            text.Append(sprintf "      \"brSha256\": \"%s\",\n" (sha256 brotliBytes)) |> ignore
            text.Append(sprintf "      \"brBytes\": %d,\n" brotliBytes.Length) |> ignore
            text.Append(sprintf "      \"gzipSha256\": \"%s\",\n" (sha256 gzipBytes)) |> ignore
            text.Append(sprintf "      \"gzipBytes\": %d\n" gzipBytes.Length) |> ignore
            text.Append(sprintf "    }%s\n" separator) |> ignore
        text.Append("  ]\n}\n") |> ignore
        File.WriteAllText(path, text.ToString(), UTF8Encoding(false))

    let private writeBundle (root: string) (output: string) : unit =
        if Directory.Exists output then
            Directory.Delete(output, recursive = true)

        let dist = distDirectory root
        let entries = ResizeArray<string * string * byte[] * byte[] * byte[]>()
        for publicPath, segments, contentType in files do
            let relative = relativePath segments
            let source = Path.Combine(dist, relative)
            let bytes = File.ReadAllBytes source
            let brotliBytes = brotli bytes
            let gzipBytes = gzip bytes
            let target = Path.Combine(output, relative)
            Directory.CreateDirectory(Path.GetDirectoryName target) |> ignore
            File.WriteAllBytes(target, bytes)
            File.WriteAllBytes(target + ".br", brotliBytes)
            File.WriteAllBytes(target + ".gz", gzipBytes)
            entries.Add((publicPath, contentType, bytes, brotliBytes, gzipBytes))

        writeManifest (Path.Combine(output, "manifest.json")) entries
        let count = Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories) |> Seq.length
        Console.Out.WriteLine(
            sprintf "ui: %d files (4 assets, 8 precompressed variants, manifest) in %s" count (Path.GetRelativePath(root, output)))

    let private assertCleanTree (root: string) : unit =
        let result = Proc.runCapture root [] (Some(TimeSpan.FromMinutes 2.0)) "git" [ "status"; "--porcelain"; "--untracked-files=no" ]
        if result.ExitCode <> 0 then
            raise (UiFailure("git status failed: " + result.Stderr))
        if not (String.IsNullOrWhiteSpace result.Stdout) then
            raise (UiFailure("the ui build modified tracked files: " + result.Stdout))

    let private checkBudgets (root: string) : int * int =
        let dist = distDirectory root
        let read (segments: string list) : byte[] =
            File.ReadAllBytes(Path.Combine(dist, relativePath segments))

        let jsGzip = (gzip (read [ "assets"; "app.js" ])).Length + (gzip (read [ "theme-init.js" ])).Length
        let cssGzip = (gzip (read [ "assets"; "app.css" ])).Length
        if jsGzip > jsSoftLimit then
            Console.Out.WriteLine(sprintf "ui: warning: js gzip %d exceeds the soft limit %d" jsGzip jsSoftLimit)
        if cssGzip > cssSoftLimit then
            Console.Out.WriteLine(sprintf "ui: warning: css gzip %d exceeds the soft limit %d" cssGzip cssSoftLimit)
        if jsGzip > jsHardLimit then
            raise (UiFailure(sprintf "js gzip %d exceeds the hard limit %d" jsGzip jsHardLimit))
        if cssGzip > cssHardLimit then
            raise (UiFailure(sprintf "css gzip %d exceeds the hard limit %d" cssGzip cssHardLimit))
        jsGzip, cssGzip

    let private execute (root: string) (check: bool) : unit =
        expectPnpm root "pnpm install --frozen-lockfile" [ "install"; "--frozen-lockfile" ]
        expectPnpm root "build-policy self-test" [ "run"; "policy"; "--self-test" ]
        expectPnpm root "pnpm build" [ "run"; "build" ]
        expectPnpm root "build-policy" [ "run"; "policy"; distDirectory root ]

        let expected = files |> List.map (fun (_, segments, _) -> relativePath segments) |> List.sort
        let actual = distFiles root
        if actual <> expected then
            raise (
                UiFailure(
                    sprintf
                        "ui/dist must contain exactly [%s], found [%s]"
                        (String.concat ", " expected)
                        (String.concat ", " actual)
                )
            )

        let unit =
            if unitGateSkipped () then
                Console.Out.WriteLine("ui: unit gate skipped for a mutation proof (GHCP_UI_E2E_BUILD_ONLY=1)")
                ""
            else
                let testResults = Path.Combine(uiDirectory root, "ui-test-results.json")
                if File.Exists testResults then
                    File.Delete testResults
                expectPnpm root "pnpm test" [ "run"; "test"; "--reporter=json"; "--outputFile=" + testResults ]
                let total =
                    match vitestTotals testResults with
                    | Error message -> raise (UiFailure("vitest report: " + message))
                    | Ok(total, failed) ->
                        if failed > 0 then
                            raise (UiFailure(sprintf "vitest reported %d failing of %d tests" failed total))
                        total
                if File.Exists testResults then
                    File.Delete testResults

                expectPnpm root "svelte-check" [ "exec"; "svelte-check"; "--fail-on-warnings" ]
                sprintf ", %d vitest cases, svelte-check" total

        let jsGzip, cssGzip = checkBudgets root
        Console.Out.WriteLine(
            sprintf "ui: vite build, policy%s and gzip budgets (%d js, %d css) passed" unit jsGzip cssGzip)

        // The tracked-tree assertion is a CI invariant: CI runs both `ui` (artifact job) and
        // `ui --check`, and a developer tree is routinely dirty while the PR is being written.
        if not (String.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable "CI")) then
            assertCleanTree root

        if check then
            let temporary = Directory.CreateTempSubdirectory("ghcp-ui-check-")
            try
                writeBundle root temporary.FullName
            finally
                if Directory.Exists temporary.FullName then
                    Directory.Delete(temporary.FullName, recursive = true)
        else
            writeBundle root (artifactDirectory root)

    let run (root: string) (check: bool) : int =
        match toolchainVersion root with
        | Error message -> fail (sprintf "pnpm is not runnable (%s). %s" message requirement)
        | Ok _ ->
            try
                execute root check
                0
            with
            | UiFailure message -> fail message
            | ex -> fail ex.Message
