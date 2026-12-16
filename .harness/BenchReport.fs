namespace Ghcp.Harness

module BenchReport =

    open System
    open System.Globalization
    open System.IO
    open System.Text
    open System.Text.Json

    let private missing = "-"
    let private invariant = CultureInfo.InvariantCulture

    type private TargetRow =
        { Target: string
          MeasuredRequests: string
          Errors: string
          P50: string
          P99: string }

    type private ReportRow =
        { File: string
          Commit: string
          Dirty: string
          RunKind: string
          Stage: string
          Scenario: string
          Concurrency: string
          Requests: string
          RuntimeIdentifier: string
          Machine: string
          Os: string
          LogicalCores: string
          DotnetVersion: string
          Targets: TargetRow list
          OverheadP50: string option
          OverheadP99: string option }

    let private tryProperty (name: string) (element: JsonElement) : JsonElement option =
        match element.TryGetProperty name with
        | true, value when value.ValueKind <> JsonValueKind.Undefined && value.ValueKind <> JsonValueKind.Null -> Some value
        | _ -> None

    let private tryChild (parent: JsonElement option) (name: string) : JsonElement option =
        parent |> Option.bind (tryProperty name)

    let private text (element: JsonElement option) : string =
        match element with
        | Some value ->
            match value.ValueKind with
            | JsonValueKind.String -> Option.ofObj (value.GetString()) |> Option.defaultValue missing
            | JsonValueKind.Number -> value.GetRawText()
            | JsonValueKind.True -> "true"
            | JsonValueKind.False -> "false"
            | _ -> missing
        | None -> missing

    let private fixed1 (element: JsonElement option) : string =
        match element with
        | Some value when value.ValueKind = JsonValueKind.Number -> value.GetDouble().ToString("F1", invariant)
        | _ -> missing

    let private targetRows (targets: JsonElement option) : TargetRow list =
        match targets with
        | Some element when element.ValueKind = JsonValueKind.Object ->
            element.EnumerateObject()
            |> Seq.map (fun property ->
                let target = property.Value

                { Target = property.Name
                  MeasuredRequests = text (tryProperty "measured_requests" target)
                  Errors = text (tryProperty "errors" target)
                  P50 = fixed1 (tryChild (tryProperty "latency_us" target) "p50")
                  P99 = fixed1 (tryChild (tryProperty "latency_us" target) "p99") })
            |> Seq.sortBy (fun row -> row.Target)
            |> Seq.toList
        | _ -> []

    let private parseRow (fileName: string) (json: string) : ReportRow =
        use document = JsonDocument.Parse json
        let root = document.RootElement

        if root.ValueKind <> JsonValueKind.Object then
            failwithf "result JSON is not a JSON object: %s" fileName

        let source = tryProperty "source" root
        let overhead = tryProperty "overhead_us" root

        { File = fileName
          Commit = text (tryChild source "commit")
          Dirty = text (tryChild source "dirty")
          RunKind = text (tryProperty "run_kind" root)
          Stage = text (tryProperty "stage" root)
          Scenario = text (tryProperty "scenario" root)
          Concurrency = text (tryProperty "concurrency" root)
          Requests = text (tryProperty "requests" root)
          RuntimeIdentifier = text (tryProperty "runtime_identifier" root)
          Machine = text (tryProperty "machine" root)
          Os = text (tryProperty "os" root)
          LogicalCores = text (tryProperty "logical_cores" root)
          DotnetVersion = text (tryProperty "dotnet_version" root)
          Targets = targetRows (tryProperty "targets" root)
          OverheadP50 = Option.map (fun _ -> fixed1 (tryChild overhead "p50")) overhead
          OverheadP99 = Option.map (fun _ -> fixed1 (tryChild overhead "p99")) overhead }

    let private cell (value: string) : string =
        value.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ")

    let private appendLine (builder: StringBuilder) (value: string) : unit =
        builder.Append(value).Append('\n') |> ignore

    let private appendTable (builder: StringBuilder) (headers: string list) (rows: string list list) : unit =
        appendLine builder ("| " + String.Join(" | ", headers) + " |")
        appendLine builder ("| " + String.Join(" | ", headers |> List.map (fun _ -> "---")) + " |")

        for row in rows do
            appendLine builder ("| " + String.Join(" | ", row |> List.map cell) + " |")

    /// Renders checked-in result JSON as the deterministic `docs/perf/report.md` body.
    let render (documents: (string * string) list) : string =
        let rows =
            documents
            |> List.sortWith (fun (leftName, leftJson) (rightName, rightJson) ->
                let byName = String.CompareOrdinal(leftName, rightName)

                if byName <> 0 then byName else String.CompareOrdinal(leftJson, rightJson))
            |> List.map (fun (fileName, json) -> parseRow fileName json)

        let builder = StringBuilder()
        appendLine builder "# Performance report"
        appendLine builder ""
        appendLine builder "Generated by `dotnet fsi build.fsx bench report` from the checked-in result JSON under"
        appendLine builder "`bench/results/`. Do not hand-edit this file; rerun the command instead."
        appendLine builder ""
        appendLine builder "## Provenance"
        appendLine builder ""

        appendTable
            builder
            [ "file"
              "commit"
              "dirty"
              "run_kind"
              "stage"
              "scenario"
              "concurrency"
              "requests"
              "runtime_identifier"
              "machine"
              "os"
              "logical_cores"
              "dotnet_version" ]
            (rows
             |> List.map (fun row ->
                 [ row.File
                   row.Commit
                   row.Dirty
                   row.RunKind
                   row.Stage
                   row.Scenario
                   row.Concurrency
                   row.Requests
                   row.RuntimeIdentifier
                   row.Machine
                   row.Os
                   row.LogicalCores
                   row.DotnetVersion ]))

        appendLine builder ""
        appendLine builder "## Latency (µs)"
        appendLine builder ""

        appendTable
            builder
            [ "file"; "target"; "measured_requests"; "errors"; "p50"; "p99" ]
            (rows
             |> List.collect (fun row ->
                 row.Targets
                 |> List.map (fun target ->
                     [ row.File; target.Target; target.MeasuredRequests; target.Errors; target.P50; target.P99 ])))

        appendLine builder ""
        appendLine builder "## Overhead (µs)"
        appendLine builder ""

        appendTable
            builder
            [ "file"; "p50"; "p99" ]
            (rows
             |> List.choose (fun row ->
                 match row.OverheadP50, row.OverheadP99 with
                 | Some p50, Some p99 -> Some [ row.File; p50; p99 ]
                 | _ -> None))

        let content = builder.ToString()

        if content.EndsWith('\n') then content else content + "\n"

    /// Resolves the inputs (empty = every `bench/results/*.json`) and writes `<root>/docs/perf/report.md`.
    let write (root: string) (inputs: string list) : string =
        let paths =
            match inputs with
            | [] ->
                let directory = Path.Combine(root, "bench", "results")

                if Directory.Exists directory then
                    Directory.EnumerateFiles(directory, "*.json")
                    |> Seq.sortWith (fun left right ->
                        String.CompareOrdinal(Path.GetFileName left, Path.GetFileName right))
                    |> Seq.toList
                else
                    []
            | paths ->
                paths
                |> List.map (fun path -> if Path.IsPathRooted path then path else Path.Combine(root, path))

        let documents = paths |> List.map (fun path -> Path.GetFileName path, File.ReadAllText path)
        let path = Path.Combine(root, "docs", "perf", "report.md")
        Directory.CreateDirectory(Repo.parentDirectory path) |> ignore
        File.WriteAllText(path, render documents, UTF8Encoding(false))
        path
