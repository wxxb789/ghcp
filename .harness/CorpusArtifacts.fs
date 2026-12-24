namespace Ghcp.Harness

/// `corpus-capture --list-artifacts <runId>`: the capture run's artifact scopes, read through the GitHub
/// API and enumerated with ZipArchive, so the evidence pins what the run actually published.
module CorpusArtifacts =

    open System
    open System.Diagnostics
    open System.IO
    open System.IO.Compression
    open System.Text
    open System.Text.Json

    let private runGh (arguments: string list) (captureTo: string option) : Result<byte[], string> =
        let info = ProcessStartInfo "gh"
        info.UseShellExecute <- false
        info.RedirectStandardOutput <- captureTo.IsNone
        info.RedirectStandardError <- true

        for argument in arguments do
            info.ArgumentList.Add argument

        use process = Process.Start info

        match captureTo with
        | None ->
            use buffer = new MemoryStream()
            process.StandardOutput.BaseStream.CopyTo buffer
            let stderr = process.StandardError.ReadToEnd()
            process.WaitForExit()

            if process.ExitCode <> 0 then
                Error(sprintf "gh %s failed: %s" (String.Join(" ", arguments)) stderr)
            else
                Ok(buffer.ToArray())
        | Some path ->
            let stderr = process.StandardError.ReadToEnd()
            process.WaitForExit()

            if process.ExitCode <> 0 then
                Error(sprintf "gh %s failed: %s" (String.Join(" ", arguments)) stderr)
            else
                Ok(Array.empty<byte>)

    let private runGhToFile (arguments: string list) (path: string) : Result<unit, string> =
        let info = ProcessStartInfo "gh"
        info.UseShellExecute <- false
        info.RedirectStandardOutput <- true
        info.RedirectStandardError <- true

        for argument in arguments do
            info.ArgumentList.Add argument

        use process = Process.Start info
        use stream = File.Create path
        process.StandardOutput.BaseStream.CopyTo stream
        stream.Flush()
        let stderr = process.StandardError.ReadToEnd()
        process.WaitForExit()

        if process.ExitCode <> 0 then
            Error(sprintf "gh %s failed: %s" (String.Join(" ", arguments)) stderr)
        else
            Ok()

    let private repository (root: string) : Result<string, string> =
        match runGh [ "repo"; "view"; "--json"; "nameWithOwner"; "--jq"; ".nameWithOwner" ] None with
        | Error message -> Error message
        | Ok bytes ->
            let name = Encoding.UTF8.GetString(bytes).Trim()

            if String.IsNullOrEmpty name then
                Error "gh repo view returned no repository"
            else
                Ok name

    let private entries (archive: string) : string list =
        use stream = File.OpenRead archive
        use zip = new ZipArchive(stream, ZipArchiveMode.Read)
        zip.Entries
        |> Seq.filter (fun entry -> entry.Name <> "")
        |> Seq.map _.FullName
        |> Seq.sortWith (fun left right -> String.CompareOrdinal(left, right))
        |> List.ofSeq

    /// Writes the artifact listing and returns its path.
    let list (root: string) (runId: string) : Result<string, string> =
        match repository root with
        | Error message -> Error message
        | Ok repo ->
            match runGh [ "api"; sprintf "repos/%s/actions/runs/%s/artifacts" repo runId ] None with
            | Error message -> Error message
            | Ok bytes ->
                use document = JsonDocument.Parse(ReadOnlyMemory<byte> bytes)
                let artifacts = document.RootElement.GetProperty "artifacts"

                let staged =
                    Path.Combine(Path.GetTempPath(), "ghcp-corpus-artifacts-" + Guid.NewGuid().ToString("N").Substring(0, 8))
                Directory.CreateDirectory staged |> ignore

                try
                    let mutable failure = None

                    let collected =
                        [ for artifact in artifacts.EnumerateArray() do
                              let name = artifact.GetProperty("name").GetString() |> Option.ofObj |> Option.defaultValue ""
                              let id = artifact.GetProperty("id").GetInt64()
                              let archive = Path.Combine(staged, sprintf "%d.zip" id)

                              match runGhToFile [ "api"; sprintf "repos/%s/actions/artifacts/%d/zip" repo id ] archive with
                              | Error message -> failure <- Some message
                              | Ok() -> yield name, entries archive, int id ]
                        |> List.sortWith (fun (left, _, _) (right, _, _) -> String.CompareOrdinal(left, right))

                    match failure with
                    | Some message -> Error message
                    | None ->
                        let target =
                            Path.Combine(root, "docs", "evidence", "0007b-real-request-corpus", "artifact-listing.json")

                        Directory.CreateDirectory(Path.GetDirectoryName target) |> ignore
                        let buffer = new MemoryStream()

                        using (new Utf8JsonWriter(buffer)) (fun writer ->
                            writer.WriteStartObject()
                            writer.WriteNumber("schema", 1)
                            writer.WriteNumber("runId", Int64.Parse runId)
                            writer.WriteStartArray("artifacts")

                            for name, files, id in collected do
                                writer.WriteStartObject()
                                writer.WriteString("name", name)
                                writer.WriteNumber("id", id)
                                writer.WriteStartArray("entries")

                                for file in files do
                                    writer.WriteStringValue file

                                writer.WriteEndArray()
                                writer.WriteEndObject()

                            writer.WriteEndArray()
                            writer.WriteEndObject()
                            writer.Flush())

                        File.WriteAllBytes(target, buffer.ToArray())
                        Ok(Path.GetRelativePath(root, target))
                finally
                    try
                        Directory.Delete(staged, recursive = true)
                    with _ ->
                        ()
