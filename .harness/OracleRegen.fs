namespace Ghcp.Harness

module OracleRegen =

    open System
    open System.Collections.Generic
    open System.IO
    open System.Security.Cryptography
    open System.Text.Json

    let private probes = "docs/evidence/0007a-canonical-ir-chat-translation/probes"

    let private sha256 path =
        use stream = File.OpenRead path
        Convert.ToHexStringLower(SHA256.HashData stream)

    let private outputPath tree relativePath =
        let output = Path.GetFullPath(relativePath, tree)
        let relative = Path.GetRelativePath(tree, output)
        let rec repoRelative (path: string) suffix =
            let name = Path.GetFileName path
            if name = ".." then failwithf "invalid result path %s" relativePath
            let key = if suffix = "" then name else name + "/" + suffix
            let parent = Path.GetDirectoryName path
            if String.IsNullOrEmpty parent then key else repoRelative parent key
        if Path.IsPathRooted relative || repoRelative relative "" <> relativePath then
            failwithf "invalid result path %s" relativePath
        output

    let private declarations tree =
        let directory = Path.Combine(tree, probes)
        let files = Dictionary<string, string>(StringComparer.Ordinal)
        let commits = HashSet<string>(StringComparer.Ordinal)
        let addResult path =
            let digest = sha256 (outputPath tree path)
            if not (files.TryAdd(path, digest)) then failwithf "duplicate result path %s" path
            digest
        for manifest in Directory.EnumerateFiles(directory, "*.manifest.json") do
            use stream = File.OpenRead manifest
            use document = JsonDocument.Parse stream
            let root = document.RootElement
            if not (root.GetProperty("ghcProxyClean").GetBoolean()) then
                failwithf "dirty ghc-proxy provenance in %s" manifest
            commits.Add(root.GetProperty("ghcProxyCommit").GetString()) |> ignore
            let name = Path.GetFileName manifest
            addResult (probes + "/" + name) |> ignore
            let stem = Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(name))
            let stdoutPath = probes + "/" + stem + ".out.txt"
            if not (File.Exists(outputPath tree stdoutPath)) then failwithf "missing output transcript %s" stdoutPath
            addResult stdoutPath |> ignore
            for claim in root.GetProperty("files").EnumerateArray() do
                let relativePath = claim.GetProperty("path").GetString()
                if addResult relativePath <> claim.GetProperty("sha256").GetString() then
                    failwithf "manifest digest differs for %s" relativePath
        if commits.Count <> 1 then failwithf "expected one ghc-proxy commit in %s, found %d" directory commits.Count
        files, Seq.exactlyOne commits

    let private runGenerator root output argv =
        let command = Proc.runCapture root [ ("GHCP_ORACLE_OUTPUT", Some output) ] (Some(TimeSpan.FromSeconds 30.0)) "bun" argv
        let script = List.exactlyOne argv
        if command.ExitCode <> 0 then
            failwithf "bun %s failed (%d):\n%s\n%s" script command.ExitCode command.Stdout command.Stderr
        script

    let private regenerate root output =
        let scripts =
            [| runGenerator root output [ "docs/evidence/0007a-canonical-ir-chat-translation/probes/generate-synthetic-corpus.ts" ]
               runGenerator root output [ "docs/evidence/0007a-canonical-ir-chat-translation/probes/generate-js-json.ts" ]
               runGenerator root output [ "docs/evidence/0007a-canonical-ir-chat-translation/probes/generate-request.ts" ]
               runGenerator root output [ "docs/evidence/0007a-canonical-ir-chat-translation/probes/generate-response.ts" ]
               runGenerator root output [ "docs/evidence/0007a-canonical-ir-chat-translation/probes/generate-s5.ts" ]
               runGenerator root output [ "docs/evidence/0007a-canonical-ir-chat-translation/probes/generate-selection.ts" ]
               runGenerator root output [ "docs/evidence/0007a-canonical-ir-chat-translation/probes/parse-aot-rows.ts" ]
               runGenerator root output [ "docs/evidence/0007a-canonical-ir-chat-translation/probes/parse-matrix-rows.ts" ]
               runGenerator root output [ "docs/evidence/0007a-canonical-ir-chat-translation/probes/parse-mutation-plan.ts" ]
               runGenerator root output [ "docs/evidence/0007a-canonical-ir-chat-translation/probes/check-generators.ts" ] |]
        let files, commit = declarations output
        if not (HashSet<string>(Repo.treeFiles output, StringComparer.Ordinal).SetEquals files.Keys) then
            failwithf "generated output tree and manifest claims differ at %s" output
        files, commit, scripts

    let private isClean root =
        let result = Proc.runCaptureIn root "git" [ "status"; "--porcelain"; "-z" ]
        if result.ExitCode <> 0 || result.Truncated then failwith result.Stderr
        result.Stdout = ""

    let private writeReport (path: string) (head: string) (commit: string) committed (scripts: string array) (differences: string array) =
        use stream = File.Create path
        use writer = new Utf8JsonWriter(stream, JsonWriterOptions(Indented = true, NewLine = "\n"))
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
                let head = Repo.headSha root
                let committed = isClean root
                let scratch = Directory.CreateTempSubdirectory("ghcp-oracle-regen-")
                try
                    let first = scratch.CreateSubdirectory("first").FullName
                    let second = scratch.CreateSubdirectory("second").FullName
                    let firstFiles, commit, scripts = regenerate root first
                    let secondFiles, secondCommit, _ = regenerate root second
                    let repoFiles, repoCommit = declarations root
                    if secondCommit <> commit || repoCommit <> commit then failwith "ghc-proxy commit differs between manifests"
                    let digest (files: Dictionary<string, string>) file =
                        match files.TryGetValue file with
                        | true, value -> Some value
                        | _ -> None
                    let differences =
                        seq { yield! firstFiles.Keys; yield! secondFiles.Keys; yield! repoFiles.Keys }
                        |> Set.ofSeq
                        |> Seq.collect (fun file ->
                            let reference = digest firstFiles file
                            [ if reference <> digest secondFiles file then $"first/second: {file}"
                              if reference <> digest repoFiles file then $"generated/repository: {file}" ])
                        |> Seq.toArray
                    // A dirty tree can prove deterministic bytes, but cannot attest to a final committed head.
                    writeReport (Path.Combine(root, probes, "regenerate.json")) head commit committed scripts differences
                    for difference in differences do Console.Error.WriteLine difference
                    let outcome = if differences.Length = 0 then "PASS" else "FAIL"
                    let tree = if committed then "committed head" else "working tree (not committed-head evidence)"
                    Console.WriteLine($"ORACLE-REGEN: {outcome} ({firstFiles.Count} files, {tree})")
                    if differences.Length = 0 then 0 else 1
                finally
                    scratch.Delete(true)
            with error ->
                Console.Error.WriteLine("ORACLE-REGEN: FAIL (" + error.Message + ")")
                1
