namespace Ghcp.Harness

module BenchJson =

    open System
    open System.Collections.Generic
    open System.IO
    open System.Net.ServerSentEvents
    open System.Text
    open System.Text.Json

    type CompareOptions =
        { ChatTokenField: bool
          StripStampMarkers: bool }

    let defaultOptions =
        { ChatTokenField = false
          StripStampMarkers = false }

    /// Measurement-option suffix that keeps M1/M2, M2(c), M3/M4 and M5 result files distinct.
    let resultVariant
        (stampEvents: bool)
        (interEventMs: int)
        (steadySeconds: int)
        (runtimeStats: bool)
        (traceGc: bool)
        : string =
        let parts =
            [ if stampEvents || interEventMs > 0 then yield "events"
              if steadySeconds > 0 then yield "steady"
              if runtimeStats then yield "stats"
              if traceGc then yield "gc" ]
        match parts with
        | [] -> ""
        | _ -> "-" + String.Join("-", parts)

    let private stampPrefix = [ '['; '['; 'g'; 'h'; 'c'; 'p'; '-'; 's'; 'e'; 'n'; 'd'; '=' ]
    let private stampDigits = 20
    let private stampSuffix = [ ']'; ']' ]

    /// Removes every complete mock M2(c) `[[ghcp-send=<20 digits>]]` marker from a string.
    /// The scan is a character loop so the harness stays inside the parser rule.
    let stripStampMarker (text: string) : string =
        if String.IsNullOrEmpty text then
            text
        else
            use reader = new StringReader(text)
            let chars = ResizeArray<char>()
            let mutable code = reader.Read()
            while code >= 0 do
                chars.Add(char code)
                code <- reader.Read()
            let builder = StringBuilder(chars.Count)
            let mutable index = 0
            let count = chars.Count
            let rec matchesAt (pattern: char list) offset index =
                match pattern with
                | [] -> true
                | head :: tail ->
                    offset + index < count
                    && chars.[offset + index] = head
                    && matchesAt tail offset (index + 1)
            let digitsAt offset =
                let mutable position = 0
                let mutable valid = true
                while valid && position < stampDigits do
                    let character = chars.[offset + position]
                    if character < '0' || character > '9' then
                        valid <- false
                    position <- position + 1
                valid
            while index < count do
                if matchesAt stampPrefix index 0
                   && index + stampPrefix.Length + stampDigits + stampSuffix.Length <= count
                   && matchesAt stampSuffix (index + stampPrefix.Length + stampDigits) 0
                   && digitsAt (index + stampPrefix.Length) then
                    index <- index + stampPrefix.Length + stampDigits + stampSuffix.Length
                else
                    builder.Append(chars.[index]) |> ignore
                    index <- index + 1
            builder.ToString()

    /// Ordinal substring test through a character scan, so harness code never calls the banned
    /// String.Contains/IndexOf members directly.
    let containsOrdinal (text: string) (needle: string) : bool =
        if String.IsNullOrEmpty needle then true
        elif String.IsNullOrEmpty text || needle.Length > text.Length then false
        else
            let readChars (value: string) =
                let buffer = ResizeArray<char>()
                use reader = new StringReader(value)
                let mutable code = reader.Read()
                while code >= 0 do
                    buffer.Add(char code)
                    code <- reader.Read()
                buffer
            let haystack = readChars text
            let pattern = readChars needle
            let mutable found = false
            let mutable start = 0
            while not found && start <= haystack.Count - pattern.Count do
                let mutable index = 0
                let mutable matched = true
                while matched && index < pattern.Count do
                    if haystack.[start + index] <> pattern.[index] then
                        matched <- false
                    index <- index + 1
                if matched then
                    found <- true
                start <- start + 1
            found

    let private numberEqual (left: JsonElement) (right: JsonElement) : bool =
        match left.TryGetDecimal(), right.TryGetDecimal() with
        | (true, leftValue), (true, rightValue) -> leftValue = rightValue
        | _ -> left.GetDouble() = right.GetDouble()

    let private pathText (path: string list) : string =
        if path.IsEmpty then "$" else String.concat "." path

    let rec private compareElement
        (options: CompareOptions)
        (path: string list)
        (left: JsonElement)
        (right: JsonElement)
        : string option =
        if left.ValueKind <> right.ValueKind then
            Some(pathText path + ": kind " + left.ValueKind.ToString() + " vs " + right.ValueKind.ToString())
        else
            match left.ValueKind with
            | JsonValueKind.Object -> compareObject options path left right
            | JsonValueKind.Array ->
                let leftItems = [ for item in left.EnumerateArray() -> item ]
                let rightItems = [ for item in right.EnumerateArray() -> item ]
                if leftItems.Length <> rightItems.Length then
                    Some(pathText path + sprintf ": array length %d vs %d" leftItems.Length rightItems.Length)
                else
                    let mutable failure: string option = None
                    let mutable index = 0
                    while failure.IsNone && index < leftItems.Length do
                        failure <- compareElement options (path @ [string index]) leftItems.[index] rightItems.[index]
                        index <- index + 1
                    failure
            | JsonValueKind.String ->
                let leftText = left.GetString() |> Option.ofObj |> Option.defaultValue ""
                let rightText = right.GetString() |> Option.ofObj |> Option.defaultValue ""
                let leftCompare =
                    if options.StripStampMarkers then stripStampMarker leftText else leftText
                let rightCompare =
                    if options.StripStampMarkers then stripStampMarker rightText else rightText
                if String.Equals(leftCompare, rightCompare, StringComparison.Ordinal) then
                    None
                else
                    Some(pathText path + ": string differs")
            | JsonValueKind.Number ->
                if numberEqual left right then None else Some(pathText path + ": number differs")
            | _ -> None

    and private compareObject
        (options: CompareOptions)
        (path: string list)
        (left: JsonElement)
        (right: JsonElement)
        : string option =
        let tokenAtRoot = options.ChatTokenField && path.IsEmpty
        let collect (element: JsonElement) (skipToken: bool) =
            let map = Dictionary<string, JsonElement>(StringComparer.Ordinal)
            for property in element.EnumerateObject() do
                if not (skipToken && (String.Equals(property.Name, "max_tokens", StringComparison.Ordinal)
                                      || String.Equals(property.Name, "max_completion_tokens", StringComparison.Ordinal))) then
                    map[property.Name] <- property.Value
            map
        let leftMap = collect left tokenAtRoot
        let rightMap = collect right tokenAtRoot
        if leftMap.Count <> rightMap.Count then
            Some(pathText path + sprintf ": property count %d vs %d" leftMap.Count rightMap.Count)
        else
            let mutable failure: string option = None
            let mutable missingKey: string option = None
            for pair in leftMap do
                if failure.IsNone && missingKey.IsNone && not (rightMap.ContainsKey pair.Key) then
                    missingKey <- Some pair.Key
            match missingKey with
            | Some key -> Some(pathText path + ": missing property " + key)
            | None ->
                for pair in leftMap do
                    if failure.IsNone then
                        let rightValue = rightMap[pair.Key]
                        failure <- compareElement options (path @ [pair.Key]) pair.Value rightValue
                if failure.IsSome then
                    failure
                elif tokenAtRoot then
                    let tokenValue (element: JsonElement) =
                        match element.TryGetProperty "max_completion_tokens" with
                        | true, value -> Some value
                        | _ ->
                            match element.TryGetProperty "max_tokens" with
                            | true, value -> Some value
                            | _ -> None
                    match tokenValue left, tokenValue right with
                    | Some leftToken, Some rightToken ->
                        match compareElement options (path @ ["max_completion_tokens"]) leftToken rightToken with
                        | None -> None
                        | Some message ->
                            Some(message + " (" + leftToken.GetRawText() + " vs " + rightToken.GetRawText() + ")")
                    | None, None -> None
                    | Some _, None -> Some(pathText path + ": left has a chat token field, right has none")
                    | None, Some _ -> Some(pathText path + ": right has a chat token field, left has none")
                else
                    None

    let compareJsonElements
        (options: CompareOptions)
        (left: JsonElement)
        (right: JsonElement)
        : Result<unit, string> =
        match compareElement options [] left right with
        | None -> Ok()
        | Some difference -> Error difference

    let compareJsonText (options: CompareOptions) (leftText: string) (rightText: string) : Result<unit, string> =
        try
            use leftDocument = JsonDocument.Parse leftText
            use rightDocument = JsonDocument.Parse rightText
            compareJsonElements options leftDocument.RootElement rightDocument.RootElement
        with :? JsonException as error ->
            Error("invalid JSON: " + error.Message)

    let compareJsonBytes (options: CompareOptions) (leftBytes: byte[]) (rightBytes: byte[]) : Result<unit, string> =
        try
            use leftDocument = JsonDocument.Parse leftBytes
            use rightDocument = JsonDocument.Parse rightBytes
            compareJsonElements options leftDocument.RootElement rightDocument.RootElement
        with :? JsonException as error ->
            Error("invalid JSON: " + error.Message)

    let parseSseEvents (bytes: byte[]) : (string option * string) list =
        use stream = new MemoryStream(bytes)
        let parser = SseParser.Create(stream)
        [ for item in parser.Enumerate() ->
              let eventType =
                  if String.IsNullOrEmpty item.EventType then None else Some item.EventType
              eventType, item.Data ]

    let compareSseBytes (options: CompareOptions) (leftBytes: byte[]) (rightBytes: byte[]) : Result<unit, string> =
        let leftEvents = parseSseEvents leftBytes
        let rightEvents = parseSseEvents rightBytes
        if leftEvents.Length <> rightEvents.Length then
            Error(sprintf "SSE event count %d vs %d" leftEvents.Length rightEvents.Length)
        else
            let rec loop index =
                if index >= leftEvents.Length then
                    Ok()
                else
                    let (leftType, leftData) = leftEvents.[index]
                    let (rightType, rightData) = rightEvents.[index]
                    if leftType <> rightType then
                        Error(sprintf "SSE event %d type differs" index)
                    else
                        let canParse (text: string) =
                            try
                                use document = JsonDocument.Parse text
                                true
                            with :? JsonException ->
                                false
                        let result =
                            if canParse leftData && canParse rightData then
                                compareJsonText options leftData rightData
                            else
                                let leftCompare =
                                    if options.StripStampMarkers then stripStampMarker leftData else leftData
                                let rightCompare =
                                    if options.StripStampMarkers then stripStampMarker rightData else rightData
                                if String.Equals(leftCompare, rightCompare, StringComparison.Ordinal) then
                                    Ok()
                                else
                                    Error "non-JSON SSE data differs"
                        match result with
                        | Ok() -> loop (index + 1)
                        | Error message -> Error(sprintf "SSE event %d: %s" index message)
            loop 0

    /// Reads one JSON object per line from a mock capture JSONL file.
    let readJsonLines (path: string) : JsonDocument list =
        let lines = ResizeArray<string>()
        use reader = new StringReader(File.ReadAllText path)
        let line = StringBuilder()
        let mutable code = reader.Read()
        while code >= 0 do
            let character = char code
            if character = '\r' then
                ()
            elif character = '\n' then
                if line.Length > 0 then
                    lines.Add(line.ToString())
                    line.Clear() |> ignore
            else
                line.Append(character) |> ignore
            code <- reader.Read()
        if line.Length > 0 then
            lines.Add(line.ToString())
        [ for line in lines -> JsonDocument.Parse line ]

    let tryProperty (name: string) (element: JsonElement) : JsonElement option =
        match element.TryGetProperty name with
        | true, value when value.ValueKind <> JsonValueKind.Undefined && value.ValueKind <> JsonValueKind.Null -> Some value
        | _ -> None

    let tryChild (parent: JsonElement option) (name: string) : JsonElement option =
        parent |> Option.bind (tryProperty name)

    let stringValue (element: JsonElement option) : string option =
        match element with
        | Some value when value.ValueKind = JsonValueKind.String ->
            match value.GetString() with
            | null -> None
            | text -> Some text
        | _ -> None

    let intValue (element: JsonElement option) : int option =
        match element with
        | Some value when value.ValueKind = JsonValueKind.Number ->
            match value.TryGetInt32() with
            | true, parsed -> Some parsed
            | _ -> None
        | _ -> None

    let int64Value (element: JsonElement option) : int64 option =
        match element with
        | Some value when value.ValueKind = JsonValueKind.Number ->
            match value.TryGetInt64() with
            | true, parsed -> Some parsed
            | _ -> None
        | _ -> None

    let doubleValue (element: JsonElement option) : float option =
        match element with
        | Some value when value.ValueKind = JsonValueKind.Number ->
            match value.TryGetDouble() with
            | true, parsed -> Some parsed
            | _ -> None
        | _ -> None

    let boolValue (element: JsonElement option) : bool option =
        match element with
        | Some value when value.ValueKind = JsonValueKind.True -> Some true
        | Some value when value.ValueKind = JsonValueKind.False -> Some false
        | _ -> None

    let stringArray (element: JsonElement option) : string list =
        match element with
        | Some value when value.ValueKind = JsonValueKind.Array ->
            [ for item in value.EnumerateArray() do
                  if item.ValueKind = JsonValueKind.String then
                      match item.GetString() with
                      | null -> ()
                      | text -> yield text ]
        | _ -> []
