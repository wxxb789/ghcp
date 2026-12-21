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

                  match item.TryGetProperty("newLine"), item.TryGetProperty("reason"),
                        item.TryGetProperty("newPath"), item.TryGetProperty("newRule") with
                  | (true, line), (false, _), (hasNewPath, _), (hasNewRule, _) ->
                      let newLine = line.GetInt32()
                      let newPath = if hasNewPath then str "newPath" item else oldSite.Path
                      let newRule = if hasNewRule then str "newRule" item else oldSite.Rule
                      let newSite = { Rule = newRule; Path = newPath; Line = newLine }
                      if newLine < 0 || newSite = oldSite then
                          raise (JsonException "'newLine' must be nonnegative and the destination must differ from the old site")
                      yield Moved(oldSite, newSite)
                  | (false, _), (true, reason), (false, _), (false, _)
                      when reason.GetString() = "inside a comment" && oldSite.Line > 0 ->
                      yield Comment oldSite
                  | _ -> raise (JsonException "expected either 'newLine' with optional 'newPath' and 'newRule' or reason 'inside a comment'") ])

    let private approvedMove (item: Site) (target: Site) : bool =
        item.Rule = target.Rule
        // D11: the fail-prompt LoggerExtensions call moves from secret-log-guard to banned-api.
        || (item.Rule = "SECRETLOG.banned-placeholder"
            && item.Path = "src/Ghcp/Features/RequestActivity/RequestActivityLog.cs"
            && item.Line = 9
            && target = { item with Rule = "RS0030" })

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

    let private countAt (items: Dictionary<Site, int>) (item: Site) : int =
        match items.TryGetValue item with
        | true, count -> count
        | _ -> 0

    let private add (items: Dictionary<Site, int>) (item: Site) : unit =
        items.[item] <- countAt items item + 1

    let private counts (items: Site list) : Dictionary<Site, int> =
        let result = Dictionary<Site, int>()
        for item in items do add result item
        result

    let private take (items: Dictionary<Site, int>) (item: Site) : bool =
        match items.TryGetValue item with
        | true, count ->
            if count = 1 then items.Remove item |> ignore else items.[item] <- count - 1
            true
        | _ -> false

    let private hasMoveCycle (moves: ResizeArray<Reconciliation>) : bool =
        // A cycle can be replaced by one exact match at each site, even alongside a useful shift chain.
        let successors = Dictionary<Site, ResizeArray<Site>>()
        let incoming = Dictionary<Site, int>()

        for entry in moves do
            match entry with
            | Moved(item, target) ->
                match successors.TryGetValue item with
                | true, targets -> targets.Add target
                | _ -> successors.Add(item, ResizeArray([ target ]))
                add incoming target
            | Comment _ -> ()

        let ready = Queue<Site>(successors.Keys |> Seq.filter (incoming.ContainsKey >> not))
        while ready.Count > 0 do
            for target in successors.[ready.Dequeue()] do
                take incoming target |> ignore
                if not (incoming.ContainsKey target) && successors.ContainsKey target then ready.Enqueue target

        incoming.Count > 0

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
                    if target.Rule <> item.Rule then writer.WriteString("newRule", target.Rule)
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
            let unmatchedOld = counts oldFindings
            let entries = reconcilePath |> Option.map (resolve >> reconciliations) |> Option.defaultValue []
            let accepted = ResizeArray<Reconciliation>()
            let errors = ResizeArray<string>()

            // Reserve both ends of explicit moves before matching exact sites; adjacent shifts may overlap.
            for entry in entries do
                match entry with
                | Moved(item, target) ->
                    if not (approvedMove item target) then
                        errors.Add(sprintf "%s: unapproved rule migration to %s" (show item) (show target))
                    elif not (unmatchedOld.ContainsKey item) then
                        errors.Add(sprintf "%s has no remaining old finding to reconcile" (show item))
                    elif take unmatchedNew target then
                        take unmatchedOld item |> ignore
                        accepted.Add entry
                    else
                        errors.Add(sprintf "%s: no unmatched new finding at %s" (show item) (show target))
                | Comment _ -> ()

            let moveError =
                accepted
                |> Seq.tryPick (function
                    | Moved(item, _) when countAt unmatchedNew item > countAt unmatchedOld item ->
                        Some(sprintf "%s: move is unnecessary; a spare exact new finding remains" (show item))
                    | _ -> None)
                |> Option.orElseWith (fun () ->
                    if accepted.Count > 1 && hasMoveCycle accepted then
                        Some "moved reconciliations contain a redundant cycle"
                    else None)

            match moveError with
            | Some problem ->
                errors.Add problem
                for entry in accepted do
                    match entry with
                    | Moved(item, target) ->
                        add unmatchedOld item
                        add unmatchedNew target
                    | Comment _ -> ()
                accepted.Clear()
            | None -> ()

            let needsComment item = countAt unmatchedOld item > countAt unmatchedNew item
            let commentLines =
                entries
                |> List.choose (function
                    | Comment item when needsComment item -> Some(item.Path, item.Line)
                    | _ -> None)
                |> List.distinct

            let proofs =
                match commentLines, oldRoot with
                | [], _ -> Set.empty
                | _, Some sourceRoot -> commentProofs root (resolve sourceRoot) commentLines
                | _, None -> raise (JsonException "comment reconciliations require --old-root <old scan tree>")

            for entry in entries do
                match entry with
                | Comment item ->
                    if not (unmatchedOld.ContainsKey item) then
                        errors.Add(sprintf "%s has no remaining old finding to reconcile" (show item))
                    elif not (needsComment item) then
                        errors.Add(sprintf "%s: an exact new finding cannot be reconciled as a comment" (show item))
                    elif proofs.Contains((item.Path, item.Line)) then
                        take unmatchedOld item |> ignore
                        accepted.Add entry
                    else
                        errors.Add(sprintf "%s: old line is not wholly inside parsed C# comment trivia" (show item))
                | Moved _ -> ()

            let missing = oldFindings |> List.filter (fun item -> take unmatchedOld item && not (take unmatchedNew item))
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
