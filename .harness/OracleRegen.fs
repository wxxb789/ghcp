namespace Ghcp.Harness

module OracleRegen =

    open System
    open System.Collections.Generic
    open System.IO
    open System.Security.Cryptography
    open System.Text.Json

    let private probes = "docs/evidence/0007a-canonical-ir-chat-translation/probes"

    let private sameBytes (left: string) (right: string) =
        File.Exists left
        && File.Exists right
        && ReadOnlySpan<byte>(File.ReadAllBytes left).SequenceEqual(ReadOnlySpan<byte>(File.ReadAllBytes right))

    let private sha256 path =
        use stream = File.OpenRead path
        Convert.ToHexStringLower(SHA256.HashData stream)

    let private outputPath tree relativePath =
        let output = Path.GetFullPath(relativePath, tree)
        let relative = Path.GetRelativePath(tree, output)
        let rec goesOutside path =
            let parent = Path.GetDirectoryName(path: string)
            Path.GetFileName path = ".." || (not (String.IsNullOrEmpty parent) && goesOutside parent)
        if relative.Replace('\\', '/') <> relativePath || Path.IsPathRooted relative || goesOutside relative then
            failwithf "invalid result path %s" relativePath
        output

    let private declarations tree =
        let directory = Path.Combine(tree, probes)
        let paths = HashSet<string>(StringComparer.Ordinal)
        let commits = HashSet<string>(StringComparer.Ordinal)
        for manifest in Directory.EnumerateFiles(directory, "*.manifest.json") do
            use stream = File.OpenRead manifest
            use document = JsonDocument.Parse stream
            let root = document.RootElement
            if not (root.GetProperty("ghcProxyClean").GetBoolean()) then
                failwithf "dirty ghc-proxy provenance in %s" manifest
            commits.Add(root.GetProperty("ghcProxyCommit").GetString()) |> ignore
            let manifestPath = Path.GetRelativePath(tree, manifest).Replace('\\', '/')
            paths.Add(manifestPath) |> ignore
            let stem = Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(manifestPath))
            let stdoutPath = Path.Combine(Path.GetDirectoryName(manifestPath), stem + ".out.txt").Replace('\\', '/')
            if not (File.Exists(outputPath tree stdoutPath)) then failwithf "missing output transcript %s" stdoutPath
            paths.Add(stdoutPath) |> ignore
            for claim in root.GetProperty("files").EnumerateArray() do
                let relativePath = claim.GetProperty("path").GetString()
                if not (paths.Add relativePath) then failwithf "duplicate result path %s" relativePath
                let path = outputPath tree relativePath
                if sha256 path <> claim.GetProperty("sha256").GetString() then
                    failwithf "manifest digest differs for %s" relativePath
        if commits.Count <> 1 then failwithf "expected one ghc-proxy commit in %s, found %d" directory commits.Count
        paths |> Set.ofSeq, Seq.exactlyOne commits

    let private generators root =
        let directory = Path.Combine(root, probes)
        let order (name: string) =
            match name with
            | "generate-synthetic-corpus.ts" -> 0
            | "generate-js-json.ts" | "generate-request.ts" | "generate-response.ts" | "generate-s5.ts" | "generate-selection.ts" -> 1
            | "parse-aot-rows.ts" | "parse-matrix-rows.ts" | "parse-mutation-plan.ts" -> 2
            | "check-generators.ts" -> 3
            | _ -> 4
        Directory.EnumerateFiles(directory, "*.ts")
        |> Seq.map Path.GetFileName
        |> Seq.filter (fun file -> order file < 4)
        |> Seq.sortBy (fun file -> order file, file)
        |> Seq.map (fun file -> probes + "/" + file)
        |> Seq.toArray

    let private regenerate root output scripts =
        for script in scripts do
            let command = Proc.runCapture root [ ("GHCP_ORACLE_OUTPUT", Some output) ] (Some(TimeSpan.FromSeconds 30.0)) "bun" [ script ]
            if command.ExitCode <> 0 then
                failwithf "bun %s failed (%d):\n%s\n%s" script command.ExitCode command.Stdout command.Stderr
        let paths, commit = declarations output
        if Set.ofList (Repo.treeFiles output) <> paths then
            failwithf "generated output tree and manifest claims differ at %s" output
        paths, commit

    let private isClean root =
        let result = Proc.runCaptureIn root "git" [ "status"; "--porcelain"; "-z" ]
        if result.ExitCode <> 0 || result.Truncated then failwith result.Stderr
        result.Stdout = ""

    let private writeReport (path: string) (head: string) (commit: string) committed (scripts: string array) (differences: string array) =
        use stream = File.Create path
        use writer = new Utf8JsonWriter(stream, JsonWriterOptions(Indented = true))
        writer.WriteStartObject()
        writer.WriteString("head", head)
        writer.WriteString("ghcProxyCommit", commit)
        writer.WriteBoolean("committed", committed)
        writer.WriteStartArray("commands")
        for script in scripts do writer.WriteStringValue("bun " + script)
        writer.WriteEndArray()
        writer.WriteStartArray("differences")
        for difference in differences do writer.WriteStringValue difference
        writer.WriteEndArray()
        writer.WriteEndObject()
        writer.Flush()
        stream.WriteByte 10uy

    let run (root: string) (args: string array) : int =
        if args <> [| "--check" |] then
            Console.Error.WriteLine("Usage: oracle-regen --check (set GHCP_PROXY_ROOT to the pinned reference checkout path)")
            2
        else
            try
                let scripts = generators root
                let head = Repo.headSha root
                let committed = isClean root
                let scratch = Directory.CreateTempSubdirectory("ghcp-oracle-regen-")
                try
                    let first = scratch.CreateSubdirectory("first").FullName
                    let second = scratch.CreateSubdirectory("second").FullName
                    let firstPaths, commit = regenerate root first scripts
                    let secondPaths, secondCommit = regenerate root second scripts
                    let repoPaths, repoCommit = declarations root
                    if secondCommit <> commit || repoCommit <> commit then failwith "ghc-proxy commit differs between manifests"
                    let differences =
                        Set.unionMany [ firstPaths; secondPaths; repoPaths ]
                        |> Seq.collect (fun file ->
                            let reference = outputPath first file
                            [ if not (sameBytes reference (outputPath second file)) then $"first/second: {file}"
                              if not (sameBytes reference (outputPath root file)) then $"generated/repository: {file}" ])
                        |> Seq.toArray
                    // A dirty tree can prove deterministic bytes, but cannot attest to a final committed head.
                    writeReport (Path.Combine(root, probes, "regenerate.json")) head commit committed scripts differences
                    for difference in differences do Console.Error.WriteLine difference
                    let outcome = if differences.Length = 0 then "PASS" else "FAIL"
                    let tree = if committed then "committed head" else "working tree (not committed-head evidence)"
                    Console.WriteLine($"ORACLE-REGEN: {outcome} ({firstPaths.Count} files, {tree})")
                    if differences.Length = 0 then 0 else 1
                finally
                    scratch.Delete(true)
            with error ->
                Console.Error.WriteLine("ORACLE-REGEN: FAIL (" + error.Message + ")")
                1
