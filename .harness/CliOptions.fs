namespace Ghcp.Harness

/// Generic `--flag [value]` argument parsing shared by `Cli.fs` and `BenchProfileCli.fs`.
module CliOptions =

    open System
    open System.Globalization
    open System.Text
    open System.IO

    /// Comma-separated option list for the benchmark commands, trimmed with empty entries dropped.
    let splitCommaItems (text: string) : string list =
        let items = ResizeArray<string>()
        let builder = StringBuilder()
        let mutable pendingSpaces = 0
        let push () =
            let value = builder.ToString()
            if value.Length > 0 then
                items.Add value
            builder.Clear() |> ignore
            pendingSpaces <- 0
        use reader = new StringReader(text)
        let mutable code = reader.Read()
        while code >= 0 do
            let character = char code
            if character = ',' then
                push ()
            elif character = ' ' || character = '\t' || character = '\r' then
                if builder.Length > 0 then
                    pendingSpaces <- pendingSpaces + 1
            else
                while pendingSpaces > 0 do
                    builder.Append(' ') |> ignore
                    pendingSpaces <- pendingSpaces - 1
                builder.Append(character) |> ignore
            code <- reader.Read()
        push ()
        [ for item in items -> item ]

    /// Folds `--flag [value]` arguments into a map keyed by each option's canonical (first) name.
    let parseOptions
        (specs: (string list * bool) list)
        (arguments: string list)
        : Result<Map<string, string>, string> =
        let lookup =
            specs
            |> List.collect (fun (names, takesValue) -> names |> List.map (fun name -> name, (List.head names, takesValue)))
            |> Map.ofList

        let rec collect (values: Map<string, string>) (rest: string list) =
            match rest with
            | [] -> Ok values
            | name :: tail ->
                match Map.tryFind name lookup with
                | None -> Error("unknown option: " + name)
                | Some(canonical, false) -> collect (Map.add canonical "" values) tail
                | Some(canonical, true) ->
                    match tail with
                    | value :: _ when name = "--filter" && String.IsNullOrWhiteSpace value ->
                        Error "--filter must be nonblank"
                    | value :: tail' -> collect (Map.add canonical value values) tail'
                    | [] -> Error("missing value for " + name)

        collect Map.empty arguments

    let find (name: string) (values: Map<string, string>) : string option = Map.tryFind name values

    let flag (name: string) (values: Map<string, string>) : bool = Map.containsKey name values

    let parseRequired names arguments makeCommand =
        parseOptions [ for name in names -> [ name ], true ] arguments |> Result.bind (fun values ->
            match names |> List.tryFind (fun name -> find name values |> Option.forall String.IsNullOrWhiteSpace) with
            | Some name -> Error(name + " requires a nonblank value")
            | None -> Ok(makeCommand (fun name -> Map.find name values)))

    let parsePositive (name: string) (text: string) : Result<int, string> =
        match Int32.TryParse text with
        | true, parsed when parsed > 0 -> Ok parsed
        | _ -> Error(sprintf "invalid %s: %s" name text)

    let parseNonNegative (name: string) (text: string) : Result<int, string> =
        match Int32.TryParse text with
        | true, parsed when parsed >= 0 -> Ok parsed
        | _ -> Error(sprintf "invalid %s: %s" name text)

    let parseFloat (name: string) (allowed: float -> bool) (text: string) : Result<float, string> =
        let mutable parsed = 0.0
        let provider: IFormatProvider = CultureInfo.InvariantCulture
        if Double.TryParse(text, NumberStyles.Float, provider, &parsed) && allowed parsed then
            Ok parsed
        else
            Error(sprintf "invalid %s: %s" name text)

    let parsePositiveList (name: string) (text: string) : Result<int list, string> =
        let rec loop (accepted: int list) (items: string list) =
            match items with
            | [] -> Ok(List.rev accepted)
            | head :: tail ->
                let mutable value = 0
                if Int32.TryParse(head, &value) && value > 0 then
                    loop (value :: accepted) tail
                else
                    Error(sprintf "invalid %s: %s" name text)
        let items = splitCommaItems text
        if items.IsEmpty then Error(sprintf "invalid %s: %s" name text) else loop [] items
