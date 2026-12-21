namespace Ghcp.Harness

open System
open System.IO
open System.Text.Json

module AnalyzerHostBaseline =

    let private scope (file: string) (binding: string option) =
        binding |> Option.map (fun name -> file + ":" + name) |> Option.defaultValue file

    let private scopeOf (entry: JsonElement) =
        if HostJson.stringProperty "channel" entry |> Option.isSome then None
        else HostJson.stringProperty "file" entry |> Option.map (fun file -> scope file (HostJson.stringProperty "binding" entry))

    let private schedule =
        [ "EvidenceGuard", "0002e"; "EvidenceLog", "0002e"; "EvidenceLifecycle", "0002e"; "DotNet", "0002e"
          "TestEgress", "0002e"; "AotTests", "0002e"; "SelfTestEvidence", "0002e"
          "NamingGuard", "0002f"; "SliceDepsGuard", "0002f"; "CSharpDeclarations", "0002f"; "WorkflowGuard", "0002f"
          "HarnessCompile", "0002f"; "Publish", "0002f"; "Smoke", "0002f"; "SmokeSupport", "0002f"; "SmokeChat", "0002f"
          "LocGuard", "0002f"; "Repo", "0002f"; "Output", "0002f"; "SelfTest", "0002f"; "FileTypeGuard", "0002f"
          "Cli", "0002f"; "BenchReport", "0002f"; "BenchMacro", "0002f"; "BenchMicro", "0002f"; "MsBuild", "0002f"
          "Proc", "0002f"; "LockfileGuard", "0002f" ]
        |> List.map (fun (name, goal) ->
            let file = ".harness/" + name + ".fs"
            let binding = if name = "LockfileGuard" then Some "LockfileGuard.uiNpmrcFindings" else None
            scope file binding, (file, binding, goal))
        |> Map.ofList

    let private writeUseCounts (writer: Utf8JsonWriter) (counts: Map<string, int>) =
        writer.WriteStartObject("uses")
        for KeyValue(api, count) in counts do writer.WriteNumber(api, count)
        writer.WriteEndObject()

    let private writeTemporary (writer: Utf8JsonWriter) (until: string) (reason: string) =
        writer.WriteString("kind", "temporary")
        writer.WriteString("until", until)
        writer.WriteString("reason", reason)
        writer.WriteString("decision", "waiver-schedule")

    let private existingWaivers (document: JsonDocument) =
        if document.RootElement.GetProperty("schema").GetInt32() <> 1 then failwith "unknown waiver schema"
        document.RootElement.GetProperty("waivers").EnumerateArray() |> Seq.toList

    let rewrite path baseExists (findings: HostFinding list) : Result<unit, string list> =
        let counts, scanFindings = findings |> List.partition (fun item -> item.Rule = "BASELINE")
        let errors = ResizeArray<string>()
        for item in scanFindings do errors.Add(sprintf "%s %s:%d %s" item.Rule item.Path item.Line item.Message)

        let actual =
            counts
            |> List.groupBy (fun item -> item.Path)
            |> List.map (fun (name, entries) ->
                let uses =
                    entries |> List.map (fun item ->
                        if item.Line <= 0 then errors.Add(sprintf "invalid count for %s / %s" name item.Message)
                        item.Message, item.Line) |> Map.ofList
                if uses.Count <> entries.Length then errors.Add(sprintf "duplicate baseline count for %s" name)
                name, uses)
            |> Map.ofList

        let exists = File.Exists path
        if baseExists && not exists then errors.Add "the baseline waiver file is missing from the head"
        use current = if exists then JsonDocument.Parse(File.ReadAllText path) else null
        let entries = if exists then existingWaivers current else []
        let recorded =
            entries |> List.choose (fun entry ->
                scopeOf entry |> Option.map (fun name ->
                    name, entry.GetProperty("uses").EnumerateObject()
                          |> Seq.map (fun item -> item.Name, item.Value.GetInt32()) |> Map.ofSeq))
            |> Map.ofList

        for KeyValue(name, uses) in actual do
            if not (schedule.ContainsKey name) then errors.Add(sprintf "unwaived source scope %s" name)
            if exists then
                for KeyValue(api, count) in uses do
                    let limit = recorded.TryFind name |> Option.bind (Map.tryFind api) |> Option.defaultValue 0
                    if count > limit then errors.Add(sprintf "baseline would grow %s / %s from %d to %d" name api limit count)

        if errors.Count > 0 then Error(List.ofSeq errors)
        else
            let json =
                HostJson.encode (fun writer ->
                    writer.WriteStartObject()
                    writer.WriteNumber("schema", 1)
                    writer.WriteStartArray("waivers")
                    if exists then
                        for entry in entries do
                            match scopeOf entry with
                            | None -> entry.WriteTo writer
                            | Some name ->
                                match actual.TryFind name with
                                | None -> ()
                                | Some uses ->
                                    writer.WriteStartObject()
                                    for property in entry.EnumerateObject() do
                                        if property.Name = "uses" then writeUseCounts writer uses
                                        else property.WriteTo writer
                                    writer.WriteEndObject()
                    else
                        for KeyValue(name, uses) in actual do
                            let file, binding, goal = schedule.[name]
                            writer.WriteStartObject()
                            writer.WriteString("file", file)
                            binding |> Option.iter (fun value -> writer.WriteString("binding", value))
                            writeTemporary writer goal "temporary parser-rule waiver until the scheduled migration goal"
                            writeUseCounts writer uses
                            writer.WriteEndObject()
                        writer.WriteStartObject()
                        writer.WriteString("channel", "rs0030")
                        writer.WriteString("member", "Ghcp.CodecTests.Platform.WinRtAbiTests.ReadInterop")
                        writeTemporary writer "0002f" "temporary parity waiver until WinRT interop header parsing moves to ast-grep"
                        writer.WriteEndObject()
                        for file in [ ".harness/loc-ratchet.txt"; ".harness/slice-dependencies.txt"; ".harness/evidence-legacy.txt" ] do
                            writer.WriteStartObject()
                            writer.WriteString("channel", "list-format")
                            writer.WriteString("file", file)
                            writeTemporary writer "0002f" "temporary parser-rule list-format waiver until the list moves to JSON"
                            writer.WriteEndObject()
                    writer.WriteEndArray()
                    writer.WriteEndObject())
            let temporary = Path.Combine(Path.GetDirectoryName path, Guid.NewGuid().ToString("N") + ".tmp")
            try
                File.WriteAllText(temporary, json + "\n")
                File.Move(temporary, path, true)
            finally
                File.Delete temporary
            Ok()
