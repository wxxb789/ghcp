namespace Ghcp.Harness

open System
open System.Collections.Generic
open System.IO
open System.Text.Json
open Markdig
open Markdig.Syntax
open Markdig.Syntax.Inlines
open ScrapeModel

module ScrapeChecks =
    let checkListFormat (root: string) (waivers: WaiverEntry list) (findings: ResizeArray<RuleFinding>) : unit =
        let harness = Path.Combine(root, ".harness")

        if Directory.Exists harness then
            for file in Directory.EnumerateFiles(harness, "*.txt") do
                let name = Path.GetFileName file
                let relative = Path.Combine(".harness", name).Replace('\\', '/')
                let waived =
                    waivers
                    |> List.exists (fun item ->
                        item.Kind = "temporary"
                        && item.Channel = Some "list-format"
                        && item.File = Some relative)
                let lines = File.ReadAllText file |> fun text -> text.Split('\n')

                if waived then
                    ()
                elif String.Equals(name, "dotnet10-sdk.txt", StringComparison.Ordinal) then
                    for index, raw in Array.indexed lines do
                        let piece = raw.Trim()

                        if piece.Length > 0 then
                            match Version.TryParse(piece) with
                            | true, version when String.Equals(version.ToString(), piece, StringComparison.Ordinal) -> ()
                            | _ ->
                                findings.Add
                                    { Rule = "SCRAPE.list-format"
                                      Path = relative
                                      Line = index + 1
                                      Message = sprintf "invalid SDK version entry '%s'" piece }
                elif String.Equals(name, "evidence-frozen.txt", StringComparison.Ordinal) then
                    for index, raw in Array.indexed lines do
                        let piece = raw.Trim()

                        if piece.Length > 0 then
                            if piece.StartsWith("#", StringComparison.Ordinal) then
                                findings.Add
                                    { Rule = "SCRAPE.list-format"
                                      Path = relative
                                      Line = index + 1
                                      Message = "list files hold no comment lines" }
                            elif not (File.Exists(Path.Combine(root, "goals", piece + ".md"))) then
                                findings.Add
                                    { Rule = "SCRAPE.list-format"
                                      Path = relative
                                      Line = index + 1
                                      Message = sprintf "frozen goal '%s' has no goal file" piece }
                else
                    findings.Add
                        { Rule = "SCRAPE.list-format"
                          Path = relative
                          Line = 1
                          Message = "list file is not a supported exact list format and carries no waiver" }

    let checkRuleDocs (root: string) (primitives: PrimitiveEntry list) (findings: ResizeArray<RuleFinding>) : unit =
        let agentsPath = Path.Combine(root, "AGENTS.md")
        let designPath = Path.Combine(root, "docs", "design", "harness-and-ci.md")

        if File.Exists agentsPath then
            let text = File.ReadAllText agentsPath
            let pipeline = MarkdownPipelineBuilder().UsePipeTables().Build()
            let document = Markdown.Parse(text, pipeline)
            let root : MarkdownObject = document

            let hasLink =
                MarkdownObjectExtensions.Descendants<LinkInline>(root)
                |> Seq.exists (fun link ->
                    let url = link.Url
                    not (isNull url) && url.Contains("harness-and-ci.md#parser-rule", StringComparison.Ordinal))

            if not hasLink then
                findings.Add
                    { Rule = "SCRAPE.rule-doc"
                      Path = "AGENTS.md"
                      Line = 0
                      Message = "AGENTS.md must link docs/design/harness-and-ci.md#parser-rule" }

        if File.Exists designPath then
            let text = File.ReadAllText designPath
            let pipeline = MarkdownPipelineBuilder().UsePipeTables().Build()
            let document = Markdown.Parse(text, pipeline)
            let root : MarkdownObject = document
            let rows = HashSet<string>(StringComparer.Ordinal)
            let sectionStart = text.IndexOf("## Parser rule", StringComparison.Ordinal)
            let sectionEnd =
                if sectionStart < 0 then
                    -1
                else
                    let nextHeading = text.IndexOf("\n## ", sectionStart + 1, StringComparison.Ordinal)
                    if nextHeading < 0 then text.Length else nextHeading

            if sectionStart >= 0 then
                for row in MarkdownObjectExtensions.Descendants<Markdig.Extensions.Tables.TableRow>(root) do
                    let offset = row.Span.Start

                    if offset >= sectionStart && offset < sectionEnd then
                        let cells =
                            MarkdownObjectExtensions.Descendants<Markdig.Extensions.Tables.TableCell>(row :> MarkdownObject)
                            |> Seq.toList

                        match cells with
                        | cell :: _ ->
                            for code in MarkdownObjectExtensions.Descendants<CodeInline>(cell :> MarkdownObject) do
                                let name = code.Content

                                if
                                    name.Contains(".", StringComparison.Ordinal)
                                    && not (name.Contains("/", StringComparison.Ordinal))
                                    && not (name.EndsWith(".fs", StringComparison.Ordinal))
                                    && not (name.EndsWith(".fsx", StringComparison.Ordinal))
                                    && not (name.EndsWith(".md", StringComparison.Ordinal))
                                    && not (name.EndsWith(".json", StringComparison.Ordinal))
                                    && not (name.EndsWith(".txt", StringComparison.Ordinal))
                                then
                                    rows.Add name |> ignore
                        | [] -> ()

            for primitive in primitives do
                if not (rows.Contains primitive.Binding) then
                    findings.Add
                        { Rule = "SCRAPE.primitive-doc"
                          Path = "docs/design/harness-and-ci.md"
                          Line = 0
                          Message = sprintf "primitive %s has no parser-rule table row" primitive.Binding }

                    findings.Add
                        { Rule = "SCRAPE.primitive-new"
                          Path = "docs/design/harness-and-ci.md"
                          Line = 0
                          Message = sprintf "primitive %s has no documented parser-rule row" primitive.Binding }

            for row in rows do
                if not (primitives |> List.exists (fun primitive -> String.Equals(primitive.Binding, row, StringComparison.Ordinal))) then
                    findings.Add
                        { Rule = "SCRAPE.primitive-removed-doc"
                          Path = "docs/design/harness-and-ci.md"
                          Line = 0
                          Message = sprintf "parser-rule row %s has no primitive entry" row }

    let parsePrimitiveElement (root: JsonElement) : PrimitiveEntry list =
        [ for item in jsonArray "primitives" root do
              { Binding = JsonRead.stringOr "binding" "" item
                Signature = JsonRead.stringOr "signature" "" item
                Callers = JsonRead.stringArray "callers" item
                Kind = JsonRead.stringOr "kind" "" item
                Delimiters = JsonRead.stringArray "delimiters" item
                Reason = JsonRead.stringOr "reason" "" item
                Decision = JsonRead.stringOr "decision" "" item
                MustFail = JsonRead.stringProperty "mustFail" item } ]

    let parseWaiverElement (root: JsonElement) : WaiverEntry list =
        [ for item in jsonArray "waivers" root do
              let uses =
                  match JsonRead.tryProperty "uses" item with
                  | Some value when value.ValueKind = JsonValueKind.Object ->
                      [ for property in value.EnumerateObject() do
                            let count =
                                if property.Value.ValueKind = JsonValueKind.Number then
                                    match property.Value.TryGetInt32() with
                                    | true, parsed -> parsed
                                    | _ -> 0
                                else
                                    0

                            yield property.Name, count ]
                  | _ -> []

              { Module = JsonRead.stringOr "module" "" item
                Kind = JsonRead.stringOr "kind" "" item
                Channel = JsonRead.stringProperty "channel" item
                File = JsonRead.stringProperty "file" item
                Member = JsonRead.stringProperty "member" item
                Until = JsonRead.stringOr "until" "" item
                Reason = JsonRead.stringOr "reason" "" item
                Decision = JsonRead.stringOr "decision" "" item
                Uses = uses } ]

    let baseDocument (root: string) (name: string) : string option =
        let local = Path.Combine(root, ".harness", "base", name)

        if File.Exists local then
            Some(File.ReadAllText local)
        else
            match Environment.GetEnvironmentVariable "GHCP_EVIDENCE_BASE" with
            | null
            | "" -> None
            | baseRef ->
                try
                    let info = Diagnostics.ProcessStartInfo("git")
                    info.WorkingDirectory <- root
                    info.RedirectStandardOutput <- true
                    info.RedirectStandardError <- true
                    info.UseShellExecute <- false
                    info.ArgumentList.Add "show"
                    info.ArgumentList.Add(baseRef + ":.harness/" + name)
                    use child = Diagnostics.Process.Start info

                    if isNull child then
                        None
                    else
                        let text = child.StandardOutput.ReadToEnd()

                        if child.WaitForExit(5000) && child.ExitCode = 0 then Some text else None
                with _ ->
                    None

    let waiverKey (waiver: WaiverEntry) : string * string * string * string =
        waiver.Module,
        Option.defaultValue "" waiver.Channel,
        Option.defaultValue "" waiver.File,
        Option.defaultValue "" waiver.Member

    let runChecks
        (root: string)
        (plan: ScanPlan)
        (primitives: PrimitiveEntry list)
        (planned: (string * string * string list) list)
        (waivers: WaiverEntry list)
        (findings: ResizeArray<RuleFinding>)
        (uses: UseRecord list)
        : unit =
        let basePrimitives =
            baseDocument root "parser-primitives.json"
            |> Option.map (fun text ->
                use doc = JsonDocument.Parse text
                parsePrimitiveElement doc.RootElement)

        let baseWaivers =
            baseDocument root "scrape-waivers.json"
            |> Option.map (fun text ->
                use doc = JsonDocument.Parse text
                parseWaiverElement doc.RootElement)

        let plannedBindings = planned |> List.map (fun (binding, _, _) -> binding) |> Set.ofList
        let designPath = Path.Combine(root, "docs", "design", "harness-and-ci.md")
        let designText = if File.Exists designPath then File.ReadAllText designPath else ""

        let hasAnchor (anchor: string) =
            String.IsNullOrEmpty designText
            || designText.Contains("id=\"" + anchor + "\"", StringComparison.Ordinal)
            || designText.Contains("id='" + anchor + "'", StringComparison.Ordinal)

        for primitive in primitives do
            if String.IsNullOrWhiteSpace primitive.Reason || String.IsNullOrWhiteSpace primitive.Decision then
                findings.Add
                    { Rule = "SCRAPE.waiver-reason"
                      Path = primitivePath
                      Line = 0
                      Message = sprintf "primitive %s lacks a reason or decision anchor" primitive.Binding }
            elif not (hasAnchor primitive.Decision) then
                findings.Add
                    { Rule = "SCRAPE.waiver-reason"
                      Path = primitivePath
                      Line = 0
                      Message = sprintf "primitive %s decision '%s' names no parser-rule anchor" primitive.Binding primitive.Decision }

            if primitive.MustFail.IsNone || String.IsNullOrWhiteSpace (Option.defaultValue "" primitive.MustFail) then
                findings.Add
                    { Rule = "SCRAPE.primitive-new"
                      Path = primitivePath
                      Line = 0
                      Message = sprintf "primitive %s has no mustFail self-test case" primitive.Binding }

            match basePrimitives with
            | Some baseEntries ->
                if not (baseEntries |> List.exists (fun entry -> String.Equals(entry.Binding, primitive.Binding, StringComparison.Ordinal))) then
                    if not (plannedBindings.Contains primitive.Binding) then
                        findings.Add
                            { Rule = "SCRAPE.primitive-new"
                              Path = primitivePath
                              Line = 0
                              Message = sprintf "primitive %s is absent from the reviewed base and is not planned" primitive.Binding }

                    match planned |> List.tryFind (fun (binding, _, _) -> String.Equals(binding, primitive.Binding, StringComparison.Ordinal)) with
                    | Some(_, goal, _) when not (goal = "0002e" || goal = "0002f") || isGoalDone root goal ->
                        findings.Add
                            { Rule = "SCRAPE.primitive-new"
                              Path = plannedPath
                              Line = 0
                              Message = sprintf "primitive %s is planned for an invalid or completed lane %s" primitive.Binding goal }
                    | _ -> ()

                match baseEntries |> List.tryFind (fun entry -> String.Equals(entry.Binding, primitive.Binding, StringComparison.Ordinal)) with
                | Some baseEntry ->
                    let plannedCallers =
                        planned
                        |> List.tryFind (fun (binding, _, _) -> String.Equals(binding, primitive.Binding, StringComparison.Ordinal))
                        |> Option.map (fun (_, _, callers) -> callers)
                        |> Option.defaultValue []
                    let addedCallers =
                        primitive.Callers
                        |> List.filter (fun caller ->
                            not (List.contains caller baseEntry.Callers)
                            && not (List.contains caller plannedCallers))

                    if
                        not addedCallers.IsEmpty
                        || primitive.Signature <> baseEntry.Signature
                        || primitive.Kind <> baseEntry.Kind
                        || primitive.Delimiters <> baseEntry.Delimiters
                    then
                        findings.Add
                            { Rule = "SCRAPE.primitive-widened"
                              Path = primitivePath
                              Line = 0
                              Message = sprintf "primitive %s widened beyond its reviewed base entry" primitive.Binding }
                | None -> ()
            | None ->
                ()

        for binding, goal, _ in planned do
            if not (goalExists root goal) || isGoalDone root goal then
                findings.Add
                    { Rule = "SCRAPE.primitive-planned"
                      Path = plannedPath
                      Line = 0
                      Message = sprintf "planned primitive %s names an unknown or completed goal %s" binding goal }

        for waiver in waivers do
            if String.IsNullOrWhiteSpace waiver.Reason || String.IsNullOrWhiteSpace waiver.Decision then
                findings.Add
                    { Rule = "SCRAPE.waiver-reason"
                      Path = waiverPath
                      Line = 0
                      Message = "temporary waiver lacks a reason or decision anchor" }
            elif not (hasAnchor waiver.Decision) then
                findings.Add
                    { Rule = "SCRAPE.waiver-reason"
                      Path = waiverPath
                      Line = 0
                      Message = sprintf "waiver decision '%s' names no parser-rule anchor" waiver.Decision }

            if String.IsNullOrWhiteSpace waiver.Until || not (goalExists root waiver.Until) then
                findings.Add
                    { Rule = "SCRAPE.waiver-until"
                      Path = waiverPath
                      Line = 0
                      Message = sprintf "%s waiver names no existing goal %s" waiver.Module waiver.Until }
            elif isGoalDone root waiver.Until then
                findings.Add
                    { Rule = "SCRAPE.waiver-expired"
                      Path = waiverPath
                      Line = 0
                      Message = sprintf "%s waiver is expired because goal %s is Done" waiver.Module waiver.Until }

            match baseWaivers with
            | Some baseEntries ->
                let key = waiverKey waiver

                match baseEntries |> List.tryFind (fun entry -> waiverKey entry = key) with
                | None ->
                    findings.Add
                        { Rule = "SCRAPE.waiver-new"
                          Path = waiverPath
                          Line = 0
                          Message = sprintf "waiver for %s is absent from the base" waiver.Module }
                | Some baseEntry ->
                    if baseEntry.Until <> waiver.Until then
                        findings.Add
                            { Rule = "SCRAPE.waiver-until"
                              Path = waiverPath
                              Line = 0
                              Message = sprintf "waiver for %s retargets until %s from %s" waiver.Module waiver.Until baseEntry.Until }

                    for api, budget in waiver.Uses do
                        let baseBudget = baseEntry.Uses |> List.tryFind (fun (name, _) -> name = api) |> Option.map snd

                        if baseBudget.IsSome && budget > baseBudget.Value then
                            findings.Add
                                { Rule = "SCRAPE.waiver-grew"
                                  Path = waiverPath
                                  Line = 0
                                  Message = sprintf "waiver for %s raises %s from %d to %d" waiver.Module api baseBudget.Value budget }
            | None -> ()

            if waiver.Channel = Some "list-format" then
                match waiver.File with
                | Some file when not (File.Exists(Path.Combine(root, file))) ->
                    findings.Add
                        { Rule = "SCRAPE.waiver-stale"
                          Path = waiverPath
                          Line = 0
                          Message = sprintf "list-format waiver for %s names a missing file" file }
                | _ -> ()

        for record in uses do
            match record.Primitive, record.Range with
            | Some binding, Some(startLine, endLine) when record.Api.StartsWith("System.Text.RegularExpressions", StringComparison.Ordinal) ->
                let path = Path.Combine(root, record.Path)

                if File.Exists path then
                    let lines = File.ReadAllLines path
                    let hasComment =
                        [ max 0 (startLine - 1) .. min (lines.Length - 1) (endLine - 1) ]
                        |> List.exists (fun index -> lines.[index].Contains("//", StringComparison.Ordinal))

                    if not hasComment then
                        findings.Add
                            { Rule = "SCRAPE.regex-comment"
                              Path = record.Path
                              Line = record.Line
                              Message = sprintf "primitive %s uses regex without a comment explaining why" binding }
            | _ -> ()

