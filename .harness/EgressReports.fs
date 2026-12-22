namespace Ghcp.Harness

module EgressReports =

    open System
    open System.IO
    open System.Text.Json

    type ReportViolation =
        { Test: string
          Kind: string
          Transport: string
          Address: string
          Port: int
          Name: string
          Error: string
          ElapsedMs: float }

    type SealViolation =
        { Test: string
          Address: string
          Completed: bool }

    type ReportSummary =
        { File: string
          Assembly: string
          SelfCheck: string
          Blind: bool
          Connects: int
          Loopbacks: int
          Dns: int
          Pending: int
          Violations: ReportViolation list
          SealViolations: SealViolation list
          Printed: string list }

    let private stringOf (element: JsonElement) (name: string) : string =
        match element.TryGetProperty name with
        | true, value when value.ValueKind = JsonValueKind.String -> Option.ofObj (value.GetString()) |> Option.defaultValue ""
        | _ -> ""

    let private intOf (element: JsonElement) (name: string) : int =
        match element.TryGetProperty name with
        | true, value when value.ValueKind = JsonValueKind.Number ->
            let ok, parsed = value.TryGetInt32()
            if ok then parsed else 0
        | _ -> 0

    let private boolOf (element: JsonElement) (name: string) : bool =
        match element.TryGetProperty name with
        | true, value when value.ValueKind = JsonValueKind.True -> true
        | _ -> false

    let private stringsOf (element: JsonElement) (name: string) : string list =
        match element.TryGetProperty name with
        | true, array when array.ValueKind = JsonValueKind.Array ->
            [ for item in array.EnumerateArray() do
                  if item.ValueKind = JsonValueKind.String then
                      match item.GetString() with
                      | null -> ()
                      | value -> yield value ]
        | _ -> []

    let private floatOf (element: JsonElement) (name: string) : float =
        match element.TryGetProperty name with
        | true, value when value.ValueKind = JsonValueKind.Number ->
            let ok, parsed = value.TryGetDouble()
            if ok then parsed else 0.0
        | _ -> 0.0

    let private violationOf (element: JsonElement) : ReportViolation =
        { Test = stringOf element "test"
          Kind = stringOf element "kind"
          Transport = stringOf element "transport"
          Address = stringOf element "address"
          Port = intOf element "port"
          Name = stringOf element "name"
          Error = stringOf element "error"
          ElapsedMs = floatOf element "elapsed_ms" }

    let private sealViolationOf (element: JsonElement) : SealViolation =
        { Test = stringOf element "test"
          Address = stringOf element "address"
          Completed = boolOf element "completed" }

    let private summaryOf (path: string) (root: JsonElement) : ReportSummary =
        { File = Path.GetFileName path
          Assembly = stringOf root "assembly"
          SelfCheck = stringOf root "self_check"
          Blind = boolOf root "blind"
          Connects = intOf root "connects_total"
          Loopbacks = intOf root "loopback_connects"
          Dns = intOf root "dns_lookups"
          Pending = intOf root "pending_connects"
          Violations =
            match root.TryGetProperty "violations" with
            | true, array when array.ValueKind = JsonValueKind.Array ->
                [ for item in array.EnumerateArray() -> violationOf item ]
            | _ -> []
          SealViolations =
            match root.TryGetProperty "sealViolations" with
            | true, array when array.ValueKind = JsonValueKind.Array ->
                [ for item in array.EnumerateArray() -> sealViolationOf item ]
            | _ -> []
          Printed = stringsOf root "printed" }

    let violationLine (violation: ReportViolation) : string =
        let target =
            match violation.Kind with
            | "pending" -> "unknown, never completed"
            | "dns" -> "dns " + violation.Name
            | _ -> violation.Transport + " " + violation.Address + ":" + string violation.Port

        let suffix = if violation.Error = "" then "" else " (" + violation.Error + ")"
        sprintf "EGRESS %s -> %s%s" violation.Test target suffix

    let private parseReport (path: string) (text: string) : Result<ReportSummary, string> =
        try
            use document = JsonDocument.Parse text
            Ok(summaryOf path document.RootElement)
        with ex ->
            Error(sprintf "%s: %s" (Path.GetFileName path) ex.Message)

    /// Exactly one report; a missing report is "the detector did not load". Violations fail the evaluation.
    let evaluateReports (files: (string * string) list) : Result<ReportSummary, string> =
        match files with
        | [] -> Error "egress detector not loaded: no report"
        | [ (path, text) ] ->
            match parseReport path text with
            | Error message -> Error message
            | Ok summary ->
                if summary.SelfCheck <> "passed" then
                    Error(sprintf "%s: self_check %s" summary.File summary.SelfCheck)
                elif not summary.Violations.IsEmpty then
                    Error(sprintf "%s: %s" summary.File (summary.Violations |> List.map violationLine |> String.concat "; "))
                else
                    Ok summary
        | files ->
            Error(
                sprintf
                    "egress reports: expected exactly one, found %d (%s)"
                    files.Length
                    (files |> List.map (fun (path, _) -> Path.GetFileName path) |> String.concat ", ")
            )

    let private reportTexts (directory: string) : (string * string) list =
        if not (Directory.Exists directory) then
            []
        else
            Directory.EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly)
            |> Seq.sort
            |> Seq.map (fun path -> path, File.ReadAllText path)
            |> Seq.toList

    let readReports (directory: string) : int * Result<ReportSummary list, string> =
        let files = reportTexts directory

        let parsed =
            try
                files
                |> List.map (fun (path, text) ->
                    use document = JsonDocument.Parse text
                    summaryOf path document.RootElement)
                |> Ok
            with ex ->
                Error ex.Message

        files.Length, parsed

    let evaluateDirectory (directory: string) : Result<ReportSummary, string> =
        evaluateReports (reportTexts directory)

    /// The per-suite line `test` and `test --aot` print for every suite process.
    let checkSuiteReport (directory: string) : Result<string, string> =
        evaluateDirectory directory
        |> Result.map (fun summary ->
            sprintf
                "egress: %d violations, %d loopback connects, %d pending, self-check passed"
                summary.Violations.Length
                summary.Loopbacks
                summary.Pending)
