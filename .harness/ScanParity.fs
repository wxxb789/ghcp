namespace Ghcp.Harness

module ScanParity =

    open System
    open System.Collections.Generic
    open System.IO
    open System.Text.Json

    type private Site =
        { Rule: string
          Path: string
          Line: int }

    type private Reconciliation =
        | Moved of oldSite: Site * newSite: Site
        | Comment of Site

    let private readJson (path: string) (read: JsonElement -> 'a) : 'a =
        use stream = File.OpenRead path
        use document = JsonDocument.Parse stream
        read document.RootElement

    let private str (name: string) (element: JsonElement) : string =
        let value = element.GetProperty(name).GetString()
        if String.IsNullOrWhiteSpace value then raise (JsonException(sprintf "'%s' must be nonblank" name))
        value

    let private site (element: JsonElement) : Site =
        let line = element.GetProperty("line").GetInt32()
        if line < 0 then raise (JsonException "'line' must be nonnegative")

        { Rule = str "rule" element
          Path = str "path" element
          Line = line }

    let private findings (path: string) : Site list =
        readJson path (fun root ->
            // Base captures may predate the schema field. Gate and standalone exports both use schema 1.
            match HostJson.tryProperty "schema" root with
            | Some version when version.GetInt32() <> 1 -> raise (JsonException "scan findings must use schema 1")
            | _ -> [ for item in root.GetProperty("findings").EnumerateArray() -> site item ])

    let private reconciliations (path: string) : Reconciliation list =
        readJson path (fun root ->
            if root.GetProperty("schema").GetInt32() <> 1 then
                raise (JsonException "reconciliation file must use schema 1")

            [ for item in root.GetProperty("reconciliations").EnumerateArray() do
                  let oldSite = site item

                  match item.TryGetProperty("newLine"), item.TryGetProperty("reason"), item.TryGetProperty("newPath") with
                  | (true, line), (false, _), (hasNewPath, _) ->
                      let newLine = line.GetInt32()
                      let newPath = if hasNewPath then str "newPath" item else oldSite.Path
                      let newSite = { oldSite with Path = newPath; Line = newLine }
                      if newLine <= 0 || newSite = oldSite then
                          raise (JsonException "'newLine' must be positive and the destination must differ from the old site")
                      yield Moved(oldSite, newSite)
                  | (false, _), (true, reason), (false, _) when reason.GetString() = "inside a comment" && oldSite.Line > 0 ->
                      yield Comment oldSite
                  | _ -> raise (JsonException "expected either 'newLine' with optional 'newPath' or reason 'inside a comment'") ])

    let private writeSite (writer: Utf8JsonWriter) (item: Site) : unit =
        writer.WriteString("rule", item.Rule)
        writer.WriteString("path", item.Path)
        writer.WriteNumber("line", item.Line)

    let private commentProofs (root: string) (oldRoot: string) (items: (string * int) list) : Set<string * int> =
        let directory = Directory.CreateTempSubdirectory("ghcp-parity-").FullName

        try
            let inputPath = Path.Combine(directory, "comments.json")
            let outputPath = Path.Combine(directory, "proofs.json")

            HostJson.encode (fun writer ->
                writer.WriteStartObject()
                writer.WriteString("oldRoot", oldRoot)
                writer.WriteStartArray("lines")
                for path, line in items do
                    writer.WriteStartObject()
                    writer.WriteString("path", path)
                    writer.WriteNumber("line", line)
                    writer.WriteEndObject()
                writer.WriteEndArray()
                writer.WriteEndObject())
            |> fun json -> File.WriteAllText(inputPath, json)

            match AnalyzerHost.checkParityComments root inputPath outputPath with
            | Error message -> raise (IOException("could not verify old comments: " + message))
            | Ok () ->
                readJson outputPath (fun output ->
                    [ for item in output.GetProperty("comments").EnumerateArray() ->
                          str "path" item, item.GetProperty("line").GetInt32() ]
                    |> Set.ofList)
        finally
            Directory.Delete(directory, recursive = true)

    let private counts (items: Site list) : Dictionary<Site, int> =
        let result = Dictionary<Site, int>()
        for item in items do
            match result.TryGetValue item with
            | true, count -> result.[item] <- count + 1
            | _ -> result.Add(item, 1)
        result

    let private take (items: Dictionary<Site, int>) (item: Site) : bool =
        match items.TryGetValue item with
        | true, count ->
            if count = 1 then items.Remove item |> ignore else items.[item] <- count - 1
            true
        | _ -> false

    let private show (item: Site) : string = sprintf "%s %s:%d" item.Rule item.Path item.Line

    let private isInputError (error: exn) : bool =
        match error with
        | :? JsonException
        | :? IOException
        | :? UnauthorizedAccessException
        | :? InvalidOperationException
        | :? KeyNotFoundException
        | :? ArgumentException
        | :? FormatException -> true
        | _ -> false

    let private writeReport (path: string) (accepted: Reconciliation list) (missing: Site list) (errors: string list) : unit =
        Directory.CreateDirectory(Repo.parentDirectory path) |> ignore

        HostJson.encode (fun writer ->
            writer.WriteStartObject()
            writer.WriteNumber("schema", 1)
            writer.WriteStartArray("reconciliations")
            for entry in accepted do
                writer.WriteStartObject()
                match entry with
                | Moved(item, target) ->
                    writeSite writer item
                    if target.Path <> item.Path then writer.WriteString("newPath", target.Path)
                    writer.WriteNumber("newLine", target.Line)
                | Comment item ->
                    writeSite writer item
                    writer.WriteString("reason", "inside a comment")
                writer.WriteEndObject()
            writer.WriteEndArray()
            writer.WriteStartArray("missing")
            for item in missing do
                writer.WriteStartObject()
                writeSite writer item
                writer.WriteEndObject()
            writer.WriteEndArray()
            writer.WriteStartArray("errors")
            for error in errors do writer.WriteStringValue error
            writer.WriteEndArray()
            writer.WriteEndObject())
        |> fun json -> File.WriteAllText(path, json)

    let run
        (output: TextWriter)
        (error: TextWriter)
        (root: string)
        (oldPath: string)
        (newPath: string)
        (reconcilePath: string option)
        (oldRoot: string option)
        (jsonPath: string option)
        : int =
        let resolve (path: string) = Path.GetFullPath(path, root)

        try
            let oldFindings = findings (resolve oldPath)
            let unmatchedNew = counts (findings (resolve newPath))
            let oldGaps = oldFindings |> List.filter (take unmatchedNew >> not)
            let unmatchedOld = counts oldGaps
            let entries = reconcilePath |> Option.map (resolve >> reconciliations) |> Option.defaultValue []
            let commentLines =
                entries
                |> List.choose (function
                    | Comment item when unmatchedOld.ContainsKey item -> Some(item.Path, item.Line)
                    | _ -> None)
                |> List.distinct

            let proofs =
                match commentLines, oldRoot with
                | [], _ -> Set.empty
                | _, Some sourceRoot -> commentProofs root (resolve sourceRoot) commentLines
                | _, None -> raise (JsonException "comment reconciliations require --old-root <old scan tree>")

            let accepted = ResizeArray<Reconciliation>()
            let errors = ResizeArray<string>()

            for entry in entries do
                let item = match entry with Moved(item, _) | Comment item -> item
                if not (unmatchedOld.ContainsKey item) then
                    errors.Add(sprintf "%s has no remaining old finding to reconcile" (show item))
                else
                    let valid =
                        match entry with
                        | Moved(_, target) -> take unmatchedNew target
                        | Comment _ -> proofs.Contains((item.Path, item.Line))

                    if valid then
                        take unmatchedOld item |> ignore
                        accepted.Add entry
                    else
                        match entry with
                        | Moved(_, target) -> errors.Add(sprintf "%s: no unmatched new finding at %s" (show item) (show target))
                        | Comment _ -> errors.Add(sprintf "%s: old line is not wholly inside parsed C# comment trivia" (show item))

            let missing = oldGaps |> List.filter (take unmatchedOld)
            let accepted = List.ofSeq accepted
            let errors = List.ofSeq errors
            jsonPath |> Option.iter (fun path -> writeReport (resolve path) accepted missing errors)

            for entry in accepted do
                match entry with
                | Moved(item, target) -> output.WriteLine(sprintf "moved: %s -> %s" (show item) (show target))
                | Comment item -> output.WriteLine(sprintf "inside a comment: %s" (show item))
            for item in missing do output.WriteLine("missing: " + show item)
            for problem in errors do error.WriteLine("scan-parity: " + problem)

            if missing.IsEmpty && errors.IsEmpty then
                output.WriteLine("SCAN-PARITY: PASS")
                0
            else
                output.WriteLine("SCAN-PARITY: FAIL")
                1
        with
        | ex when isInputError ex ->
            error.WriteLine("scan-parity: " + ex.Message)
            2
