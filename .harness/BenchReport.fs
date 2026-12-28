namespace Ghcp.Harness

module BenchReport =

    open System
    open System.Globalization
    open System.IO
    open System.Text
    open System.Text.Json

    let private missing = "-"
    let private invariant = CultureInfo.InvariantCulture

    type private Row =
        { File: string
          Kind: string
          Commit: string
          Dirty: string
          Scenario: string
          Mode: string
          Concurrency: string
          Label: string
          RuntimeIdentifier: string
          Machine: string
          Os: string
          LogicalCores: string
          DotnetVersion: string
          Json: JsonElement }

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

    let private numberText (format: string) (element: JsonElement option) : string =
        match element with
        | Some value when value.ValueKind = JsonValueKind.Number -> value.GetDouble().ToString(format, invariant)
        | _ -> missing

    let private fixed1 (element: JsonElement option) : string = numberText "F1" element
    let private fixed2 (element: JsonElement option) : string = numberText "F2" element
    let private fixed0 (element: JsonElement option) : string = numberText "F0" element

    let private megabytes (bytes: float) : string =
        (bytes / 1048576.0).ToString("F1", invariant)

    let private parseRow (fileName: string) (json: string) : Row =
        use document = JsonDocument.Parse json
        let root = document.RootElement
        if root.ValueKind <> JsonValueKind.Object then
            failwithf "result JSON is not a JSON object: %s" fileName
        let source = tryProperty "source" root
        let kind =
            match text (tryProperty "kind" root) with
            | value when value <> missing -> value
            | _ -> text (tryProperty "run_kind" root)
        { File = fileName
          Kind = kind
          Commit = text (tryChild source "commit")
          Dirty = text (tryChild source "dirty")
          Scenario = text (tryProperty "scenario" root)
          Mode = text (tryProperty "mode" root)
          Concurrency = text (tryProperty "concurrency" root)
          Label = text (tryProperty "label" root)
          RuntimeIdentifier = text (tryProperty "runtime_identifier" root)
          Machine = text (tryProperty "machine" root)
          Os = text (tryProperty "os" root)
          LogicalCores = text (tryProperty "logical_cores" root)
          DotnetVersion = text (tryProperty "dotnet_version" root)
          Json = root.Clone() }

    let private cell (value: string) : string =
        let builder = StringBuilder()
        use reader = new StringReader(value)
        let mutable code = reader.Read()
        while code >= 0 do
            let character = char code
            match character with
            | '|' -> builder.Append("\\|") |> ignore
            | '\r'
            | '\n' -> builder.Append(' ') |> ignore
            | _ -> builder.Append(character) |> ignore
            code <- reader.Read()
        builder.ToString()

    let private appendLine (builder: StringBuilder) (value: string) : unit =
        builder.Append(value).Append('\n') |> ignore

    let private appendTable (builder: StringBuilder) (headers: string list) (rows: string list list) : unit =
        appendLine builder ("| " + String.Join(" | ", headers) + " |")
        appendLine builder ("| " + String.Join(" | ", headers |> List.map (fun _ -> "---")) + " |")
        for row in rows do
            appendLine builder ("| " + String.Join(" | ", row |> List.map cell) + " |")

    let private targets (row: Row) : JsonElement option =
        match tryProperty "targets" row.Json with
        | Some element when element.ValueKind = JsonValueKind.Object -> Some element
        | _ -> None

    let private targetEntries (row: Row) : (string * JsonElement) list =
        match targets row with
        | Some element ->
            element.EnumerateObject()
            |> Seq.map (fun property -> property.Name, property.Value)
            |> Seq.sortBy fst
            |> Seq.toList
        | None -> []

    let private targetValue (targetName: string) (row: Row) : JsonElement option =
        match tryProperty "targets" row.Json with
        | Some element -> tryProperty targetName element
        | None -> None

    let private comparisons (row: Row) : (string * JsonElement) list =
        match tryProperty "comparisons" row.Json with
        | Some element when element.ValueKind = JsonValueKind.Object ->
            element.EnumerateObject()
            |> Seq.map (fun property -> property.Name, property.Value)
            |> Seq.sortBy fst
            |> Seq.toList
        | _ -> []

    let private intervalCell (name: string) (comparison: JsonElement) : string =
        match tryProperty name comparison with
        | Some interval ->
            sprintf
                "%s [%s, %s]"
                (fixed2 (tryProperty "estimate" interval))
                (fixed2 (tryProperty "lower" interval))
                (fixed2 (tryProperty "upper" interval))
        | None -> missing

    let private ratioCell (comparison: JsonElement) : string =
        match tryProperty "floor_limited_p50" comparison with
        | Some value when value.ValueKind = JsonValueKind.True ->
            sprintf ">= %sx (floor-limited)" (fixed2 (tryProperty "floor_limited_ratio_p50" comparison))
        | _ -> intervalCell "ratio_p50" comparison

    let private targetCell (comparison: JsonElement) : string =
        match tryProperty "target_met" comparison with
        | Some value when value.ValueKind = JsonValueKind.True -> "met"
        | Some value when value.ValueKind = JsonValueKind.False -> "not met"
        | _ -> missing

    let private insufficientReason (comparison: JsonElement) : string option =
        match tryProperty "samples_insufficient" comparison with
        | Some value when value.ValueKind = JsonValueKind.True ->
            let reason =
                match tryProperty "samples_reason" comparison with
                | Some value when value.ValueKind = JsonValueKind.String -> value.GetString()
                | _ -> "insufficient samples"
            Some reason
        | _ -> None

    let private macroRows (rows: Row list) = rows |> List.filter (fun row -> row.Kind = "macro")

    let private legacyRows (rows: Row list) =
        rows |> List.filter (fun row -> row.Kind <> "macro" && row.Kind <> "cold-start" && row.Kind <> "size")

    let private coldRows (rows: Row list) = rows |> List.filter (fun row -> row.Kind = "cold-start")

    let private sizeRows (rows: Row list) = rows |> List.filter (fun row -> row.Kind = "size")

    let private measuredM1 (rows: Row list) : string =
        let entries =
            macroRows rows
            |> List.collect (fun row ->
                comparisons row
                |> List.collect (fun (name, comparison) ->
                    if name = "ghcp" then
                        []
                    else
                        match tryProperty "ratio_p50" comparison with
                        | Some interval ->
                            let ratio =
                                if (tryProperty "floor_limited_p50" comparison |> Option.exists (fun value -> value.ValueKind = JsonValueKind.True)) then
                                    sprintf ">= %sx (floor-limited)" (fixed2 (tryProperty "floor_limited_ratio_p50" comparison))
                                else
                                    sprintf
                                        "%sx [%s, %s]"
                                        (fixed2 (tryProperty "estimate" interval))
                                        (fixed2 (tryProperty "lower" interval))
                                        (fixed2 (tryProperty "upper" interval))
                            [ sprintf
                                  "%s c=%s %s ratio p50 %s, target %s"
                                  row.Scenario
                                  row.Concurrency
                                  name
                                  ratio
                                  (targetCell comparison) ]
                        | None -> []))
        if entries.IsEmpty then missing else String.Join("; ", entries)

    let private measuredM2 (rows: Row list) : string =
        let entries =
            macroRows rows
            |> List.filter (fun row -> row.Mode = "stream")
            |> List.collect (fun row ->
                comparisons row
                |> List.collect (fun (name, comparison) ->
                    match insufficientReason comparison with
                    | Some reason ->
                        [ sprintf "%s c=%s %s n/a (%s)" row.Scenario row.Concurrency name reason ]
                    | None ->
                        let parts = ResizeArray<string>()
                        match tryProperty "ttfb_p50" comparison with
                        | Some _ -> parts.Add("ttfb_p50 " + intervalCell "ttfb_p50" comparison)
                        | None -> ()
                        match tryProperty "event_p99" comparison with
                        | Some _ ->
                            match tryProperty "event_p99_status" comparison with
                            | Some status when text (Some status) = "n/a" ->
                                let reason =
                                    match tryProperty "event_p99_reason" comparison with
                                    | Some value when value.ValueKind = JsonValueKind.String -> value.GetString()
                                    | _ -> "not measurable"
                                parts.Add(
                                    "event_p99 n/a (" + reason + ")")
                            | _ -> parts.Add("event_p99 " + intervalCell "event_p99" comparison)
                        | None -> ()
                        match tryProperty "p50" comparison with
                        | Some _ -> parts.Add("completion_p50 " + intervalCell "p50" comparison)
                        | None -> ()
                        if parts.Count = 0 then [] else [ sprintf "%s c=%s %s %s" row.Scenario row.Concurrency name (String.Join(", ", parts)) ]))
        if entries.IsEmpty then missing else String.Join("; ", entries)

    let private measuredM3 (rows: Row list) : string =
        let entries =
            macroRows rows
            |> List.collect (fun row ->
                targetEntries row
                |> List.choose (fun (name, target) ->
                    if tryProperty "repetitions" target |> Option.isSome then
                        let rps = fixed1 (tryProperty "requests_per_second" target)
                        let cpu = tryChild (tryProperty "cpu" target) "requests_per_cpu_second" |> fixed1
                        Some(sprintf "%s c=%s %s %s req/s, %s req/s/cpu-s" row.Scenario row.Concurrency name rps cpu)
                    else
                        None))
        if entries.IsEmpty then missing else String.Join("; ", entries)

    let private measuredM4 (rows: Row list) : string =
        let entries =
            macroRows rows
            |> List.choose (fun row ->
                let parts = ResizeArray<string>()
                let hasGc = targetEntries row |> List.exists (fun (_, target) -> tryProperty "gc" target |> Option.isSome)
                for (name, target) in targetEntries row do
                    match tryProperty "gc" target with
                    | Some gc when gc.ValueKind = JsonValueKind.Object ->
                        match tryProperty "status" gc with
                        | Some status when text (Some status) = "n/a" ->
                            let reason =
                                match tryProperty "reason" gc with
                                | Some value when value.ValueKind = JsonValueKind.String -> value.GetString()
                                | _ -> "not measurable"
                            parts.Add(sprintf "%s n/a (%s)" name reason)
                        | _ ->
                            let count = fixed0 (tryProperty "count" gc)
                            let requests = fixed0 (tryProperty "requests" gc)
                            let pause = fixed2 (tryProperty "pause_ms_per_100k_requests" gc)
                            let allocated = fixed1 (tryProperty "allocated_bytes_per_request" gc)
                            parts.Add(sprintf "%s %s GC/%s req (pause %s ms/100k, alloc %s B/req)" name count requests pause allocated)
                    | _ when hasGc && name = "bun" ->
                        parts.Add("bun n/a (no stable GC source)")
                    | _ -> ()
                if parts.Count = 0 then None else Some(sprintf "%s c=%s %s" row.Scenario row.Concurrency (String.Join("; ", parts))))
        if entries.IsEmpty then missing else String.Join("; ", entries)

    let private measuredM5 (rows: Row list) : string =
        let entries =
            macroRows rows
            |> List.collect (fun row ->
                targetEntries row
                |> List.choose (fun (name, target) ->
                    match tryProperty "rss" target with
                    | Some rss when rss.ValueKind = JsonValueKind.Object ->
                        let idle = tryProperty "idle_bytes" rss |> Option.bind (fun value -> if value.ValueKind = JsonValueKind.Number then Some(value.GetDouble()) else None)
                        let steady = tryProperty "steady_bytes" rss |> Option.bind (fun value -> if value.ValueKind = JsonValueKind.Number then Some(value.GetDouble()) else None)
                        let finalValue = tryProperty "final_bytes" rss |> Option.bind (fun value -> if value.ValueKind = JsonValueKind.Number then Some(value.GetDouble()) else None)
                        let steadyText =
                            match steady with
                            | Some value -> megabytes value + " MB steady"
                            | None -> finalValue |> Option.map (fun value -> megabytes value + " MB final") |> Option.defaultValue missing
                        let idleText = idle |> Option.map (fun value -> megabytes value + " MB idle") |> Option.defaultValue missing
                        Some(sprintf "%s c=%s %s %s %s" row.Scenario row.Concurrency name idleText steadyText)
                    | _ -> None))
        if entries.IsEmpty then missing else String.Join("; ", entries)

    let private measuredM6 (rows: Row list) : string =
        let entries =
            coldRows rows
            |> List.map (fun row ->
                let parts =
                    targetEntries row
                    |> List.choose (fun (name, target) ->
                        match tryProperty "p50_ms" target with
                        | Some _ -> Some(sprintf "%s p50 %s ms, p95 %s ms" name (fixed2 (tryProperty "p50_ms" target)) (fixed2 (tryProperty "p95_ms" target)))
                        | None ->
                            match tryProperty "status" target with
                            | Some status when text (Some status) = "n/a" -> Some(name + " n/a")
                            | _ -> None)
                sprintf "cold-start p50: %s" (String.Join("; ", parts)))
        if entries.IsEmpty then missing else String.Join("; ", entries)

    let private measuredM7 (rows: Row list) : string =
        let entries =
            sizeRows rows
            |> List.map (fun row ->
                let ghcp = tryProperty "ghcp" row.Json
                let proxy = tryProperty "ghc_proxy" row.Json
                let ratios = tryProperty "ratios" row.Json
                let ghcpBytes = tryChild ghcp "single_file_bytes" |> Option.bind (fun value -> if value.ValueKind = JsonValueKind.Number then Some(value.GetDouble()) else None)
                let packageBytes = tryChild proxy "package_bytes" |> Option.bind (fun value -> if value.ValueKind = JsonValueKind.Number then Some(value.GetDouble()) else None)
                let ghcpText = ghcpBytes |> Option.map (fun value -> megabytes value + " MB") |> Option.defaultValue missing
                let packageText = packageBytes |> Option.map (fun value -> megabytes value + " MB") |> Option.defaultValue missing
                let withNode = tryChild proxy "with_node_bytes" |> Option.map (fun value -> megabytes (value.GetDouble()) + " MB") |> Option.defaultValue missing
                let withBun = tryChild proxy "with_bun_bytes" |> Option.map (fun value -> megabytes (value.GetDouble()) + " MB") |> Option.defaultValue missing
                let ratioText = tryChild ratios "package_over_ghcp" |> fixed2
                sprintf "ghcp %s vs package %s (package/ghcp %sx), with node %s, with bun %s" ghcpText packageText ratioText withNode withBun)
        if entries.IsEmpty then missing else String.Join("; ", entries)

    /// Renders result JSON as the deterministic `docs/perf/report.md` body. No timestamps, host paths or
    /// hand-edited numbers; identical inputs render byte-identical output.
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
            [ "file"; "kind"; "commit"; "dirty"; "scenario"; "concurrency"; "label"; "runtime_identifier"; "machine"; "os"; "logical_cores"; "dotnet_version" ]
            (rows |> List.map (fun row ->
                [ row.File
                  row.Kind
                  row.Commit
                  row.Dirty
                  row.Scenario
                  row.Concurrency
                  row.Label
                  row.RuntimeIdentifier
                  row.Machine
                  row.Os
                  row.LogicalCores
                  row.DotnetVersion ]))
        appendLine builder ""
        appendLine builder "## Measured vs predicted"
        appendLine builder ""
        appendTable
            builder
            [ "metric"; "predicted"; "measured" ]
            [ [ "M1 overhead non-stream p50/p99"
                "p50 c=1: 20-60x (S1/S2), 50-150x (S3-S6). p99 c=32: 50-200x"
                measuredM1 rows ]
              [ "M2 overhead SSE TTFB/completion/per-event"
                "(a)(b) as M1; (c) 20-100x"
                measuredM2 rows ]
              [ "M3 throughput saturation"
                "5-20x raw; 10-40x per CPU-second"
                measuredM3 rows ]
              [ "M4 GC work per request"
                ">= 100x patched paths; 30-100x translated"
                measuredM4 rows ]
              [ "M5 steady-state RSS"
                "3-8x"
                measuredM5 rows ]
              [ "M6 cold start to first served request"
                "15-40x vs Node, 5-15x vs Bun"
                measuredM6 rows ]
              [ "M7 binary / install size"
                "(a) ghcp larger (~0.2-0.5x); (b) 4-8x smaller"
                measuredM7 rows ] ]
        appendLine builder ""
        appendLine builder "## Macro measurements"
        appendLine builder ""
        appendTable
            builder
            [ "file"; "scenario"; "concurrency"; "duration_s"; "repetitions"; "target"; "requests"; "errors"; "p50_us"; "p99_us"; "ttfb_p50_us"; "requests_per_second"; "cpu_ms" ]
            (macroRows rows
             |> List.collect (fun row ->
                 let baseRow = [ row.File; row.Scenario; row.Concurrency; text (tryProperty "duration_seconds" row.Json); text (tryProperty "repetitions" row.Json) ]
                 targetEntries row
                 |> List.choose (fun (name, target) ->
                     if tryProperty "repetitions" target |> Option.isSome then
                         Some(
                             baseRow
                             @ [ name
                                 text (tryProperty "measured_requests" target)
                                 text (tryProperty "errors" target)
                                 fixed2 (tryChild (tryProperty "latency_us" target) "p50")
                                 fixed2 (tryChild (tryProperty "latency_us" target) "p99")
                                 fixed2 (tryChild (tryProperty "ttfb_us" target) "p50")
                                 fixed1 (tryProperty "requests_per_second" target)
                                 fixed1 (tryChild (tryProperty "cpu" target) "cpu_ms") ])
                     else
                         None)))
        appendLine builder ""
        appendLine builder "## Overhead comparisons (µs)"
        appendLine builder ""
        appendTable
            builder
            [ "file"; "scenario"; "concurrency"; "target"; "samples"; "p50"; "p99"; "ttfb_p50"; "event_p99"; "ratio_p50"; "ratio_p99"; "target"; "floor_us" ]
            (macroRows rows
             |> List.collect (fun row ->
                 let floor = text (tryProperty "floor_us" row.Json)
                 comparisons row
                 |> List.map (fun (name, comparison) ->
                     [ row.File
                       row.Scenario
                       row.Concurrency
                       name
                       (defaultArg (insufficientReason comparison) "ok")
                       intervalCell "p50" comparison
                       intervalCell "p99" comparison
                       intervalCell "ttfb_p50" comparison
                       intervalCell "event_p99" comparison
                       ratioCell comparison
                       intervalCell "ratio_p99" comparison
                       targetCell comparison
                       floor ])))
        appendLine builder ""
        appendLine builder "## Legacy rows"
        appendLine builder ""
        appendTable
            builder
            [ "file"; "kind"; "commit"; "dirty"; "scenario"; "concurrency"; "target"; "requests"; "errors"; "p50_us"; "p99_us" ]
            (legacyRows rows
             |> List.collect (fun row ->
                 targetEntries row
                 |> List.map (fun (name, target) ->
                     [ row.File
                       row.Kind
                       row.Commit
                       row.Dirty
                       row.Scenario
                       row.Concurrency
                       name
                       text (tryProperty "measured_requests" target)
                       text (tryProperty "errors" target)
                       fixed2 (tryChild (tryProperty "latency_us" target) "p50")
                       fixed2 (tryChild (tryProperty "latency_us" target) "p99") ])))
        appendLine builder ""
        appendLine builder "## Cold start (ms)"
        appendLine builder ""
        appendTable
            builder
            [ "file"; "scenario"; "runs"; "target"; "target_runs"; "errors"; "p50_ms"; "p95_ms"; "min_ms"; "max_ms" ]
            (coldRows rows
             |> List.collect (fun row ->
                 targetEntries row
                 |> List.choose (fun (name, target) ->
                     if tryProperty "p50_ms" target |> Option.isSome then
                         Some(
                             [ row.File
                               row.Scenario
                               text (tryProperty "runs" row.Json)
                               name
                               text (tryProperty "runs" target)
                               text (tryProperty "errors" target)
                               fixed2 (tryProperty "p50_ms" target)
                               fixed2 (tryProperty "p95_ms" target)
                               fixed2 (tryProperty "min_ms" target)
                               fixed2 (tryProperty "max_ms" target) ])
                     else
                         None)))
        appendLine builder ""
        appendLine builder "## Binary / install size (bytes)"
        appendLine builder ""
        appendTable
            builder
            [ "file"; "runtime_identifier"; "ghcp_single_file"; "ghc_proxy_package"; "node_executable"; "with_node"; "bun_executable"; "with_bun"; "package_over_ghcp" ]
            (sizeRows rows
             |> List.map (fun row ->
                 let proxy = tryProperty "ghc_proxy" row.Json
                 let ratios = tryProperty "ratios" row.Json
                 [ row.File
                   row.RuntimeIdentifier
                   text (tryChild (tryProperty "ghcp" row.Json) "single_file_bytes")
                   text (tryChild proxy "package_bytes")
                   text (tryChild proxy "node_executable_bytes")
                   text (tryChild proxy "with_node_bytes")
                   text (tryChild proxy "bun_executable_bytes")
                   text (tryChild proxy "with_bun_bytes")
                   fixed2 (tryChild ratios "package_over_ghcp") ]))
        builder.ToString()

    let write (root: string) (inputs: string list) : string =
        let paths =
            match inputs with
            | [] ->
                let directory = Path.Combine(root, "bench", "results")
                if Directory.Exists directory then
                    Directory.EnumerateFiles(directory, "*.json")
                    |> Seq.sortWith (fun left right -> String.CompareOrdinal(Path.GetFileName left, Path.GetFileName right))
                    |> Seq.toList
                else
                    []
            | paths ->
                paths |> List.map (fun path -> if Path.IsPathRooted path then path else Path.Combine(root, path))
        let documents = paths |> List.map (fun path -> Path.GetFileName path, File.ReadAllText path)
        let path = Path.Combine(root, "docs", "perf", "report.md")
        Directory.CreateDirectory(Repo.parentDirectory path) |> ignore
        File.WriteAllText(path, render documents, UTF8Encoding(false))
        path
