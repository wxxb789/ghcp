namespace Ghcp.Harness

module BenchSize =

    open System
    open System.Globalization
    open System.IO
    open System.Security.Cryptography
    open System.Text
    open System.Text.Json

    type SizeOptions =
        { Rid: string option
          SkipPublish: bool }

    type SizeOutcome =
        { Passed: bool
          Lines: string list }

    let private directoryBytes (path: string) : int64 =
        if not (Directory.Exists path) then
            0L
        else
            Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
            |> Seq.sumBy (fun file -> FileInfo(file).Length)

    let private resolvedPath (result: Proc.ProcessResult) : string option =
        if result.ExitCode <> 0 then None
        else
            let path = System.String.Concat(Output.nonEmptyLines result.Stdout)
            if File.Exists path then Some path else None

    let private nodeExecutablePath (root: string) : string option =
        try
            Proc.runCapture root [] (Some(TimeSpan.FromSeconds(20.0))) "node" [ "-p"; "process.execPath" ]
            |> resolvedPath
        with _ ->
            None

    let private bunExecutablePath (root: string) : string option =
        try
            Proc.runCapture root [] (Some(TimeSpan.FromSeconds(20.0))) "bun" [ "-e"; "console.log(process.execPath)" ]
            |> resolvedPath
        with _ ->
            None

    let private fingerprint (root: string) (rid: string) (runtimes: Map<string, string>) : string =
        let text =
            String.Join(
                "\n",
                [ "schema=2"
                  "kind=size"
                  "rid=" + rid
                  "source_commit=" + Repo.headSha root
                  "dirty=" + string (Repo.isDirty root)
                  "runtimes=" + String.Join(",", runtimes |> Map.toSeq |> Seq.map (fun (name, version) -> name + "=" + version)) ])
        SHA256.HashData(Encoding.UTF8.GetBytes text) |> Convert.ToHexStringLower

    let run (root: string) (options: SizeOptions) : SizeOutcome =
        let rid = defaultArg options.Rid (Host.hostRuntimeIdentifier ())
        if not (BenchBaseline.isInstalled root) then
            failwith "ghc-proxy baseline is not installed; run `build.fsx bench baseline-setup`"
        let artifacts =
            if options.SkipPublish then
                Publish.reusableArtifacts root rid [ "src/Ghcp/Ghcp.csproj" ]
            else
                Publish.publishProjects root rid [ "src/Ghcp/Ghcp.csproj" ]
        let ghcpBytes = artifacts.Head.Bytes
        let packageDirectory = Path.Combine(BenchBaseline.baselineDirectory root, "node_modules")
        let packageBytes = directoryBytes packageDirectory
        let runtimes = BenchProcesses.runtimeVersions root
        let nodePath = nodeExecutablePath root
        let bunPath =
            if Map.containsKey "bun" runtimes then
                bunExecutablePath root
            else
                None
        let nodeBytes =
            match nodePath with
            | Some path -> Some(FileInfo(path).Length)
            | None -> if Map.containsKey "node" runtimes then Some(0L) else None
        let bunBytes = bunPath |> Option.map (fun path -> FileInfo(path).Length)
        let ratio (value: int64) = if ghcpBytes > 0L then float ghcpBytes / float value else nan
        let lines = ResizeArray<string>()
        lines.Add(sprintf "ghcp: %s bytes (%d)" (ghcpBytes.ToString("N0", CultureInfo.InvariantCulture)) ghcpBytes)
        lines.Add(sprintf "ghc-proxy package: %d bytes" packageBytes)
        match nodeBytes with
        | Some bytes -> lines.Add(sprintf "node executable: %d bytes; with node: %d bytes" bytes (packageBytes + bytes))
        | None -> lines.Add "node: n/a (not installed)"
        match bunBytes with
        | Some bytes -> lines.Add(sprintf "bun executable: %d bytes; with bun: %d bytes" bytes (packageBytes + bytes))
        | None -> lines.Add "bun: n/a (not installed)"
        let directory = Path.Combine(root, "bench", "results")
        Directory.CreateDirectory directory |> ignore
        let dirty = Repo.isDirty root
        let fileName =
            sprintf
                "%s-%s%s-%s-size.json"
                (DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                (Repo.shortSha root)
                (if dirty then "-dirty" else "")
                (Host.machineLabel())
        let path = Path.Combine(directory, fileName)
        use stream = new MemoryStream()
        do
            let mutable writerOptions = JsonWriterOptions()
            writerOptions.Indented <- true
            use writer = new Utf8JsonWriter(stream, writerOptions)
            writer.WriteStartObject()
            writer.WriteNumber("schema_version", 2)
            writer.WriteString("kind", "size")
            writer.WriteString("fingerprint", fingerprint root rid runtimes)
            writer.WriteStartObject "source"
            writer.WriteString("commit", Repo.headSha root)
            writer.WriteBoolean("dirty", dirty)
            writer.WriteEndObject()
            writer.WriteString("runtime_identifier", rid)
            writer.WriteString("machine", Host.machineLabel())
            writer.WriteString("os", Host.osLabel())
            writer.WriteStartObject "runtimes"
            for pair in runtimes |> Map.toSeq |> Seq.sortBy fst do
                writer.WriteString(fst pair, snd pair)
            writer.WriteEndObject()
            writer.WriteStartObject "ghcp"
            writer.WriteNumber("single_file_bytes", ghcpBytes)
            writer.WriteEndObject()
            writer.WriteStartObject "ghc_proxy"
            writer.WriteNumber("package_bytes", packageBytes)
            match nodeBytes with
            | Some bytes ->
                writer.WriteNumber("node_executable_bytes", bytes)
                writer.WriteNumber("with_node_bytes", packageBytes + bytes)
            | None -> writer.WriteNull "node_executable_bytes"
            match bunBytes with
            | Some bytes ->
                writer.WriteNumber("bun_executable_bytes", bytes)
                writer.WriteNumber("with_bun_bytes", packageBytes + bytes)
            | None ->
                writer.WriteNull "bun_executable_bytes"
                writer.WriteString("bun_status", "n/a")
            writer.WriteEndObject()
            writer.WriteStartObject "ratios"
            if packageBytes > 0L then
                writer.WriteNumber("ghcp_over_package", Math.Round(ratio packageBytes, 4))
                writer.WriteNumber("package_over_ghcp", Math.Round(1.0 / ratio packageBytes, 4))
            else
                writer.WriteNull "ghcp_over_package"
                writer.WriteNull "package_over_ghcp"
            match nodeBytes with
            | Some bytes when packageBytes + bytes > 0L ->
                writer.WriteNumber("ghcp_over_with_node", Math.Round(ratio (packageBytes + bytes), 4))
                writer.WriteNumber("with_node_over_ghcp", Math.Round(1.0 / ratio (packageBytes + bytes), 4))
            | _ ->
                writer.WriteNull "ghcp_over_with_node"
                writer.WriteNull "with_node_over_ghcp"
            match bunBytes with
            | Some bytes when packageBytes + bytes > 0L ->
                writer.WriteNumber("ghcp_over_with_bun", Math.Round(ratio (packageBytes + bytes), 4))
                writer.WriteNumber("with_bun_over_ghcp", Math.Round(1.0 / ratio (packageBytes + bytes), 4))
            | _ ->
                writer.WriteNull "ghcp_over_with_bun"
                writer.WriteNull "with_bun_over_ghcp"
            writer.WriteEndObject()
            writer.WriteEndObject()
        File.WriteAllText(path, Encoding.UTF8.GetString(stream.ToArray()) + "\n")
        lines.Add(sprintf "result: bench/results/%s" (Path.GetFileName path))
        { Passed = ghcpBytes > 0L && packageBytes > 0L
          Lines = List.ofSeq lines }
