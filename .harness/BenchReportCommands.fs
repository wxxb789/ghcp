namespace Ghcp.Harness

/// Reproduction command and provenance table for `docs/perf/report.md`. Each command is rebuilt from the row's
/// own settings, so a committed row reproduces the flags it was measured with (schema v3 settings, with the
/// schema v2 root-level flags still mirrored).
module BenchReportCommands =

    open System
    open System.Text.Json
    open Ghcp.Harness.BenchReport

    let commandFor (row: Row) : string =
        let json = row.Json
        let settings = tryProperty "settings" json

        let booleanSetting (name: string) : bool =
            let read (element: JsonElement option) : bool =
                match element with
                | Some value -> value.ValueKind = JsonValueKind.True
                | None -> false

            read (tryChild settings name) || read (tryProperty name json)

        let targetsText =
            match tryChild settings "targets" with
            | Some value when value.ValueKind = JsonValueKind.Array ->
                value.EnumerateArray()
                |> Seq.choose (fun item -> if item.ValueKind = JsonValueKind.String then Some(item.GetString()) else None)
                |> Seq.toList
                |> String.concat ","
            | _ ->
                targetEntries row
                |> List.map fst
                |> String.concat ","

        match row.Kind with
        | "macro" ->
            let flags = ResizeArray<string>()
            flags.Add(sprintf "bench macro --scenario %s --target %s --concurrency %s" row.Scenario targetsText row.Concurrency)
            flags.Add(sprintf "--duration %s --warmup-seconds %s" (seconds (tryProperty "duration_seconds" json)) (seconds (tryProperty "warmup_seconds" json)))
            flags.Add(sprintf "--repetitions %s" (text (tryProperty "repetitions" json)))
            match tryChild settings "upstream_queue_concurrency" with
            | Some _ -> flags.Add(sprintf "--queue-concurrency %s" (text (tryChild settings "upstream_queue_concurrency")))
            | None -> ()
            match tryChild (tryChild settings "affinity") "proxy_cores" with
            | Some cores when cores.ValueKind = JsonValueKind.Array -> flags.Add(sprintf "--proxy-cores %d" (cores.GetArrayLength()))
            | _ -> ()
            match tryProperty "inter_event_ms" json with
            | Some value when value.ValueKind = JsonValueKind.Number && value.GetDouble() > 0.0 -> flags.Add(sprintf "--inter-event %s" (seconds (Some value)))
            | _ -> ()
            if text (tryProperty "stamp_events" json) = "true" then flags.Add "--stamp-events"
            match tryProperty "steady" json |> Option.bind (tryProperty "seconds") with
            | Some value when value.ValueKind = JsonValueKind.Number && value.GetDouble() > 0.0 ->
                flags.Add(sprintf "--steady-seconds %s" (seconds (Some value)))
            | _ -> ()
            if booleanSetting "runtime_stats" then flags.Add "--runtime-stats"
            if booleanSetting "trace_gc" then flags.Add "--trace-gc"
            match tryProperty "label" json with
            | Some value when value.ValueKind = JsonValueKind.String ->
                let label = value.GetString()

                if not (String.IsNullOrWhiteSpace label) then
                    flags.Add(sprintf "--label \"%s\"" label)
            | _ -> ()
            flags.Add "--no-publish"
            String.Join(" ", flags)
        | "cold-start" ->
            let runs = text (tryProperty "runs" json)
            let timeout = text (tryChild settings "timeout_seconds")
            let phases = if booleanSetting "phases" then " --phases" else ""
            sprintf "bench cold-start --target %s --runs %s --timeout %s%s --no-publish" targetsText runs timeout phases
        | "size" -> sprintf "bench size --rid %s --no-publish" row.RuntimeIdentifier
        | _ -> "bench baseline-setup"

    let private runtimeVersions (row: Row) : (string * string) list =
        match tryProperty "runtimes" row.Json with
        | Some value when value.ValueKind = JsonValueKind.Object ->
            value.EnumerateObject()
            |> Seq.map (fun property -> property.Name, text (Some property.Value))
            |> Seq.sortBy fst
            |> Seq.toList
        | _ -> []

    let runtimeVersion (name: string) (row: Row) : string =
        runtimeVersions row |> List.tryFind (fun (runtime, _) -> String.Equals(runtime, name, StringComparison.Ordinal)) |> Option.map snd |> Option.defaultValue missing

    let fingerprintTable (rows: Row list) (commit: string) : string list list =
        let field (name: string) (value: string) : string list = [ name; value ]

        match rows |> List.tryHead with
        | None -> []
        | Some head ->
            let runtimes = runtimeVersions head

            [ field "commit" commit
              field "runtime_identifier" head.RuntimeIdentifier
              field "machine" head.Machine
              field "os" head.Os
              field "logical_cores" head.LogicalCores
              field "dotnet_version" head.DotnetVersion
              field "fingerprint" head.Fingerprint ]
            @ (runtimes |> List.map (fun (name, version) -> field (name + "_version") version))
