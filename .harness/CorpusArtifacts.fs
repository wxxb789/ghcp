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

    /// `gh` runs through `Proc`; text output comes back on stdout. The capture itself is returned so a caller
    /// that needs the text reads it through `LineText`, not a wrap.
    let private runGh (root: string) (arguments: string list) : Result<ProcCapture, string> =
        let result = Proc.runCaptureIn root "gh" arguments

        if result.ExitCode <> 0 then
            Error(sprintf "gh %s failed: %s" (String.Join(" ", arguments)) result.Stderr)
        else
            Ok result

    /// An artifact zip is binary: the child writes it on stdout and `Proc` streams that straight into the file.
    let runCommandToFile (executable: string) (root: string) (arguments: string list) (path: string) : Result<unit, string> =
        let result = Proc.runCaptureToFile root executable arguments path

        if result.ExitCode <> 0 then
            Error(sprintf "%s %s failed: %s" executable (String.Join(" ", arguments)) result.Stderr)
        elif not (File.Exists path) then
            Error(sprintf "%s %s wrote no file" executable (String.Join(" ", arguments)))
        else
            Ok()

    let private runGhToFile (root: string) (arguments: string list) (path: string) : Result<unit, string> =
        runCommandToFile "gh" root arguments path

    let private repository (root: string) : Result<string, string> =
        // The slug is a key for the api paths, so it comes out of `gh`'s JSON rather than a scanned token.
        match runGh root [ "repo"; "view"; "--json"; "nameWithOwner" ] with
        | Error message -> Error message
        | Ok capture ->
            let name =
                match ParsedText.ofCapturedLine capture |> List.tryHead with
                | None -> ""
                | Some line ->
                    try
                        use document = JsonDocument.Parse(ParsedText.toParserInput line)
                        document.RootElement.GetProperty("nameWithOwner").GetString()
                        |> Option.ofObj
                        |> Option.defaultValue ""
                    with _ ->
                        ""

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
            match runGh root [ "api"; sprintf "repos/%s/actions/runs/%s/artifacts" repo runId ] with
            | Error message -> Error message
            | Ok capture ->
                use document = JsonDocument.Parse(Encoding.UTF8.GetBytes capture.Stdout)
                let artifacts = document.RootElement.GetProperty "artifacts"

                let staged =
                    Path.Combine(Path.GetTempPath(), "ghcp-corpus-artifacts-" + Path.GetRandomFileName())
                Directory.CreateDirectory staged |> ignore

                try
                    let mutable failure = None

                    let collected =
                        [ for artifact in artifacts.EnumerateArray() do
                              let name = artifact.GetProperty("name").GetString() |> Option.ofObj |> Option.defaultValue ""
                              let id = artifact.GetProperty("id").GetInt64()
                              let archive = Path.Combine(staged, sprintf "%d.zip" id)

                              match runGhToFile root [ "api"; sprintf "repos/%s/actions/artifacts/%d/zip" repo id ] archive with
                              | Error message -> failure <- Some message
                              | Ok() -> yield name, entries archive, id ]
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
