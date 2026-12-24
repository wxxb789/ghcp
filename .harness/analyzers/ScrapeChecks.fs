namespace Ghcp.Harness

open System
open System.Collections.Generic
open System.IO
open System.Security.Cryptography
open System.Text
open System.Xml
open Markdig
open Markdig.Extensions.Tables
open Markdig.Parsers.Inlines
open Markdig.Syntax
open Markdig.Syntax.Inlines
open ScrapeModel

module ScrapeChecks =
    let private designPath = "docs/design/harness-and-ci.md"
    let private pipeline = MarkdownPipelineBuilder().UsePipeTables().Build()

    let private fromMarkdown path = Markdown.Parse(File.ReadAllText path, pipeline)

    let private descendants<'T when 'T :> MarkdownObject> (node: MarkdownObject) = MarkdownObjectExtensions.Descendants<'T>(node)

    let private headingIsParserRule (heading: HeadingBlock) =
        heading.Level = 2 && not (isNull heading.Inline)
        && (match heading.Inline.FirstChild with
            | :? LiteralInline as literal -> isNull literal.NextSibling && literal.Content.ToString() = "Parser rule (0002d)"
            | _ -> false)

    // Markdig separates raw HTML from text, code and comments. Only an actual parsed anchor's id counts.
    let private readAnchor (html: string) =
        try
            use source = new StringReader(html)
            use reader = XmlReader.Create(source, XmlReaderSettings(ConformanceLevel = ConformanceLevel.Fragment, DtdProcessing = DtdProcessing.Prohibit))
            if reader.MoveToContent() = XmlNodeType.Element && reader.Name = "a" then
                reader.GetAttribute "id" |> Option.ofObj
            else None
        with :? XmlException -> None

    let private blockAnchors (block: MarkdownObject) =
        seq {
            match block with
            | :? HtmlBlock as html ->
                let ids = ResizeArray<string>()
                try
                    use source = new StringReader(html.Lines.ToString())
                    use reader = XmlReader.Create(source, XmlReaderSettings(ConformanceLevel = ConformanceLevel.Fragment, DtdProcessing = DtdProcessing.Prohibit))
                    while reader.Read() do
                        if reader.NodeType = XmlNodeType.Element && reader.Name = "a" then
                            reader.GetAttribute "id" |> Option.ofObj |> Option.iter ids.Add
                with :? XmlException -> ids.Clear()
                yield! ids
            | _ -> ()
            let inlineRoot =
                match block with
                | :? LeafBlock as leaf when not (isNull leaf.Inline) -> leaf.Inline :> MarkdownObject
                | _ -> block
            for html in descendants<HtmlInline> inlineRoot do
                yield! Option.toList (readAnchor html.Tag)
        }

    let private goalPipeline =
        let builder = MarkdownPipelineBuilder()
        // Retain block structure and line breaks, but don't let Markdown styling or entities split
        // or rewrite the exact status word before the lexical primitive sees it.
        builder.InlineParsers.Clear()
        builder.InlineParsers.Add(LineBreakInlineParser())
        builder.Build()

    /// Read a goal file's `Status:` word (and, when given a parsed `design.md` table document, each goal-table
    /// `Status` cell's first word). This is the one binding that calls `GoalStatus.firstWord` and
    /// `ParsedText.ofMarkdigLiteral`. Goal files require an H1 title followed by a top-level `Status:` paragraph;
    /// design.md tables read each `Status` cell's exact Markdig `SourceSpan` (`StringSlice`) from the source text
    /// and feed `"Status: " + raw` through the inline-free `goalPipeline` so Markdown punctuation/entities cannot
    /// split or strip characters while keeping `GoalStatus.firstWord` strict on the `Status:` label.
    let readGoalStatus (path: string) (tableDoc: (string * MarkdownDocument) option) : Result<string, string> * string * (int * string) list =
        let statusResult, rawWord =
            match tableDoc with
            | Some _ -> Ok "", ""
            | None ->
                let document = Markdown.Parse(File.ReadAllText path, goalPipeline)
                if document.Count < 2 then Error "goal metadata must follow a top-level H1 title", ""
                else
                    match document.[0], document.[1] with
                    | (:? HeadingBlock as heading), (:? ParagraphBlock as paragraph) when heading.Level = 1 && not (isNull paragraph.Inline) ->
                        match paragraph.Inline.FirstChild with
                        | :? LiteralInline as literal ->
                            let status = GoalStatus.firstWord (ParsedText.ofMarkdigLiteral literal)
                            if GoalStatus.isKnown status then Ok status, status
                            elif status = "" then Error "goal metadata is missing a Status: field", ""
                            else Error(sprintf "unrecognized goal status '%s'" status), status
                        | _ -> Error "goal metadata is missing a Status: field", ""
                    | _ -> Error "goal metadata must be a top-level paragraph after the H1 title", ""

        let tableWords =
            match tableDoc with
            | None -> []
            | Some(sourceText, document) ->
                let cellLiteral (cell: MarkdownObject) =
                    descendants<LeafBlock> cell
                    |> Seq.tryPick (fun leaf ->
                        if isNull leaf.Inline then None
                        else
                            match leaf.Inline.FirstChild with
                            | :? LiteralInline as literal -> Some(literal.Content.ToString())
                            | _ -> None)
                    |> Option.defaultValue ""

                let cellRaw (cell: MarkdownObject) =
                    let span = cell.Span
                    if span.Start >= 0 && span.Length > 0 && span.End < sourceText.Length then
                        Markdig.Helpers.StringSlice(sourceText, span.Start, span.End).ToString()
                    else ""

                let parseCellWord (raw: string) =
                    if String.IsNullOrEmpty raw then ""
                    else
                        let doc = Markdown.Parse("Status: " + raw, goalPipeline)
                        if doc.Count = 0 then ""
                        else
                            match doc.[0] with
                            | :? ParagraphBlock as p when not (isNull p.Inline) ->
                                match p.Inline.FirstChild with
                                | :? LiteralInline as literal -> GoalStatus.firstWord (ParsedText.ofMarkdigLiteral literal)
                                | _ -> ""
                            | _ -> ""

                [ for table in descendants<Table> document do
                      let rows = [ for row in descendants<TableRow> table -> row ]
                      let header = rows |> List.tryFind (fun row -> row.IsHeader)

                      let statusColumn =
                          header
                          |> Option.map (fun row ->
                              row
                              |> Seq.indexed
                              |> Seq.tryPick (fun (index, cell) -> if cellLiteral cell = "Status" then Some index else None))

                      match statusColumn |> Option.flatten with
                      | None -> ()
                      | Some column ->
                          for row in rows |> List.filter (fun row -> not row.IsHeader) do
                              match row |> Seq.tryItem column with
                              | Some cell ->
                                  yield row.Line + 1, parseCellWord (cellRaw cell)
                              | None -> () ]

        statusResult, rawWord, tableWords

    let private goalStatus root goalId =
        if goalId = "" || not (Microsoft.CodeAnalysis.CSharp.SyntaxFacts.IsValidIdentifier("Goal" + goalId)) then Error "invalid goal ID"
        else
            try
                let options = EnumerationOptions(MatchCasing = MatchCasing.CaseSensitive, IgnoreInaccessible = false, AttributesToSkip = enum<FileAttributes> 0)
                use files = Directory.EnumerateFiles(Path.Combine(root, "goals"), goalId + "-*.md", options).GetEnumerator()
                if not (files.MoveNext()) then Error "goal does not exist"
                else
                    let file = files.Current
                    if files.MoveNext() then Error "goal ID is ambiguous"
                    else
                        let result, _, _ = readGoalStatus file None
                        result
            with
            | :? IOException as ex -> Error("cannot read goal metadata: " + ex.Message)
            | :? UnauthorizedAccessException as ex -> Error("cannot read goal metadata: " + ex.Message)

    let checkListFormat (root: string) (waivers: WaiverEntry list) (findings: ResizeArray<RuleFinding>) =
        let harness = Path.Combine(root, ".harness")
        if Directory.Exists harness then
            for file in Directory.EnumerateFiles(harness, "*.txt") do
                let name = Path.GetFileName file
                let relative = ".harness/" + name
                let waived = waivers |> List.exists (fun item -> item.Kind = "temporary" && item.Channel = Some "list-format" && item.File = Some relative)
                let validEntry =
                    match name with
                    | "dotnet10-sdk.txt" -> Some(fun (piece: string) -> match Version.TryParse piece with true, version -> version.ToString() = piece | _ -> false)
                    | "evidence-frozen.txt" -> Some(fun piece -> Path.GetFileName(piece) = piece && File.Exists(Path.Combine(root, "goals", piece + ".md")))
                    | _ -> None
                if not waived then
                    match validEntry with
                    | None -> report findings "SCRAPE.list-format" relative 1 "file is not a supported exact list format and carries no waiver"
                    | Some valid ->
                        for number, piece in HarnessList.read (HarnessList.file root relative) |> List.indexed do
                            if not (valid piece) then report findings "SCRAPE.list-format" relative (number + 1) (sprintf "invalid exact list entry '%s'" piece)

    type private DocRows =
        { Rows: Map<string, (int * Set<string>) list>
          Anchors: Set<string> }

    let private readRuleDocs (root: string) (fixture: bool) findings =
        let agentsPath = Path.Combine(root, "AGENTS.md")
        let fullDesignPath = Path.Combine(root, designPath)
        if File.Exists agentsPath || not fixture then
            let hasLink =
                File.Exists agentsPath
                && (fromMarkdown agentsPath |> descendants<LinkInline> |> Seq.exists (fun link -> not link.IsImage && link.Url = "docs/design/harness-and-ci.md#parser-rule"))
            if not hasLink then report findings "SCRAPE.rule-doc" "AGENTS.md" 0 "AGENTS.md must link docs/design/harness-and-ci.md#parser-rule"

        if not (File.Exists fullDesignPath) then
            if not fixture then report findings "SCRAPE.rule-doc" designPath 0 "parser-rule design document is missing"
            None
        else
            let section =
                fromMarkdown fullDesignPath
                |> Seq.skipWhile (function :? HeadingBlock as heading -> not (headingIsParserRule heading) | _ -> true)
                |> Seq.indexed
                |> Seq.takeWhile (function 0, _ -> true | _, (:? HeadingBlock as heading) -> heading.Level > 2 | _ -> true)
                |> Seq.map snd
                |> Seq.toList
            if section.IsEmpty then report findings "SCRAPE.rule-doc" designPath 0 "parser-rule heading is missing"

            let rows =
                [ for block in section do
                      match block with
                      | :? Table as table when table.Count > 0 ->
                          match table.[0] with
                          | :? TableRow as header when header.IsHeader && header.Count > 0 &&
                                                         (descendants<LiteralInline> header.[0] |> Seq.map (fun text -> text.Content.ToString()) |> Seq.toList) = ["Primitive"] ->
                              for row in table |> descendants<TableRow> do
                                  if not row.IsHeader && row.Count > 0 then
                                      match descendants<CodeInline> row.[0] |> Seq.toList with
                                      | [code] -> yield code.Content, (row.Line + 1, blockAnchors row |> Set.ofSeq)
                                      | _ -> report findings "SCRAPE.primitive-doc" designPath (row.Line + 1) "primitive row must name exactly one binding in its first cell"
                          | _ -> ()
                      | _ -> () ]
                |> List.groupBy fst
                |> List.map (fun (name, entries) -> name, List.map snd entries)
                |> Map.ofList
            let anchors = section |> Seq.collect blockAnchors |> Seq.toList
            if not section.IsEmpty && not (List.contains "parser-rule" anchors) then
                report findings "SCRAPE.rule-doc" designPath 0 "parser-rule heading has no parser-rule anchor"
            for anchor, count in List.countBy id anchors do
                if count > 1 then report findings "SCRAPE.primitive-doc" designPath 0 (sprintf "parser-rule section repeats anchor %s" anchor)
            Some { Rows = rows; Anchors = Set.ofList anchors }

    let private waiverKey (waiver: WaiverEntry) = waiver.Channel, waiver.File, waiver.Binding, waiver.Member

    let private sourceRulesCaller binding = ".harness/analyzers/SourceRules.fs:Ghcp.Harness.SourceRules." + binding

    let private sourceLiteralCaller = function
        | "ParsedText.equals" | "ParsedText.contains" -> Some (sourceRulesCaller "matches")
        | "ParsedText.ofSyntaxValueText" -> Some (sourceRulesCaller "scanProjects")
        | _ -> None

    let private isSourceLiteralAddition (entry: PrimitiveEntry) =
        let matches signature kind caller caseName =
            entry.Signature = signature && entry.Kind = kind && entry.Delimiters.IsEmpty
            && entry.Callers = [sourceRulesCaller caller] && entry.Decision = "primitive-" + entry.Binding
            && entry.MustFail = Some caseName
        match entry.Binding with
        | "ParsedText.containsIgnoreCase" -> matches "ParsedText * RuleText -> bool" "exact" "matches" "source-literal-guard.gpt5-literal"
        | "RuleText.ofSourceLiteral" -> matches "JsonElement -> RuleText" "producer" "read" "source-literal-guard.chatwire-max-tokens"
        | _ -> false

    let private goal0002eCaller = function
        | "LineText.lines" -> [ ".harness/EvidenceLifecycle.fs:Ghcp.Harness.EvidenceLifecycle.mergedGoalStemsAt" ]
        | "GitZ.records" ->
            [ ".harness/EvidenceLifecycle.fs:Ghcp.Harness.EvidenceLifecycle.mergedGoalStemsAt"
              ".harness/SourceLiteralGuard.fs:Ghcp.Harness.SourceLiteralGuard.baselineAdditions" ]
        | "EvidenceLifecycle.stemId" -> [ ".harness/EvidenceLifecycle.fs:Ghcp.Harness.EvidenceLifecycle.mergedGoalStemsAt" ]
        | "SquashTitle.parse" -> [ ".harness/EvidenceLifecycle.fs:Ghcp.Harness.EvidenceLifecycle.mergedGoalStemsAt" ]
        | _ -> []

    let runChecks root (plan: ScanPlan) (primitives: PrimitiveEntry list) (planned: PlannedEntry list) (waivers: WaiverEntry list) findings =
        let emit rule path message = report findings rule path 0 message
        let readBase path property parser = registry findings "SCAN.host" path property parser (Map.tryFind (Path.GetFileName path) plan.ScrapeBase)
        let basePrimitives = readBase primitivePath "primitives" parsePrimitive
        let basePlanned = readBase plannedPath "planned" parsePlanned
        let baseWaivers = readBase waiverPath "waivers" parseWaiver
        // Goal 0007a's reviewed migration is valid only against the pre-migration registry.
        let sourceLiteralMigration =
            plan.ScrapeBase.TryFind (Path.GetFileName primitivePath)
            |> Option.exists (fun original ->
                let digest = original |> Encoding.UTF8.GetBytes |> SHA256.HashData |> Convert.ToHexStringLower
                digest = "68e6d19b9ee234d28e8280323bd3ff787fc216fbf72160355380d1b617f5bce2")
        // Goal 0002e's reviewed migration (LineText.lines for git log --first-parent --format=%s and
        // mergedGoalStemsAt rename) is valid only against its base registry.
        let goal0002eMigration =
            plan.ScrapeBase.TryFind (Path.GetFileName primitivePath)
            |> Option.exists (fun original ->
                let digest = original |> Encoding.UTF8.GetBytes |> SHA256.HashData |> Convert.ToHexStringLower
                digest = "71a22d09fb88a35811e73448a0964d9b64a37e09eaf5e8c2af579aab26992a2a")
        // Goal 0007b plans its evidence-harness text primitives before the code that uses them lands: the planned
        // entries arrive on main, the applied entries and their mustFail cases arrive on the goal branch. The
        // exemption is valid only against the registry this plan was reviewed against.
        let goal0007bMigration =
            plan.ScrapeBase.TryFind (Path.GetFileName primitivePath)
            |> Option.exists (fun original ->
                let digest = original |> Encoding.UTF8.GetBytes |> SHA256.HashData |> Convert.ToHexStringLower
                digest = "d56a37a8452c5410345558f30ed8b895f450e7ecf9ac4b9acf1e138fe1dcba4e")
        let docs = readRuleDocs root plan.FixtureMode findings
        let caseNames = Set.ofList plan.SelfTestCases
        let isPlannedGoal goal = goal = "0002e" || goal = "0002f" || goal = "0007b"
        let goalStatuses = Dictionary<string, Result<string, string>>(StringComparer.Ordinal)
        let headStatus goal =
            match goalStatuses.TryGetValue goal with
            | true, status -> status
            | _ ->
                let status = goalStatus root goal
                goalStatuses.Add(goal, status)
                status
        // Goal 0007b's evidence harness is reviewed as a unit: while the goal is in flight and its plan matches the
        // registry it was reviewed against, the shared text primitives may gain callers from these files only.
        let goal0007bCallerFiles =
            set [ ".harness/CorpusGuard.Content.fs"; ".harness/CorpusGuard.Manifest.fs"; ".harness/CorpusGuard.Prose.fs"
                  ".harness/CorpusGuardModel.fs"; ".harness/CorpusJson.fs"; ".harness/CorpusManifest.fs"
                  ".harness/CorpusRedaction.fs"; ".harness/CorpusRedact.fs"; ".harness/CorpusArtifacts.fs"
                  ".harness/SelfTestCorpus.fs"; ".harness/CorpusCapture.fs"; ".harness/CorpusCaptureModel.fs"
                  ".harness/CorpusCaptureInputs.fs"; ".harness/CorpusCapturePrompts.fs" ]
        let goal0007bCallerAuthorized (addedCallers: Set<string>) =
            goal0007bMigration
            && not addedCallers.IsEmpty
            && (match headStatus "0007b" with
                | Ok "Done" -> false
                | _ -> true)
            && addedCallers
               |> Set.forall (fun caller ->
                   match caller.IndexOf(':') with
                   | -1 -> false
                   | index -> goal0007bCallerFiles.Contains(caller.Substring(0, index)))

        let anchors = docs |> Option.map (fun doc -> doc.Anchors)
        let validReason reason decision =
            not (String.IsNullOrWhiteSpace reason || String.IsNullOrWhiteSpace decision)
            && (anchors |> Option.forall (Set.contains decision))

        let rejectDuplicate rule path key items =
            for name, count in List.countBy key items do
                if count > 1 then emit rule path (sprintf "duplicate registry entry %A" name)
        rejectDuplicate "SCRAPE.primitive-new" primitivePath (fun (e: PrimitiveEntry) -> e.Binding) primitives
        rejectDuplicate "SCRAPE.primitive-planned" plannedPath (fun (e: PlannedEntry) -> e.Binding, e.Goal) planned
        rejectDuplicate "SCRAPE.waiver-new" waiverPath waiverKey waivers

        if basePrimitives.IsNone && not plan.FixtureMode then
            let producers, exact = primitives |> List.partition (fun p -> p.Kind = "producer")
            if producers.Length > 11 || exact.Length > 19 then
                emit "SCRAPE.primitive-new" primitivePath "initial producer or exact/path primitive cap exceeded"

        let documented (entry: PrimitiveEntry) =
            match docs with
            | None when plan.FixtureMode -> true
            | None -> false
            | Some doc ->
                match doc.Rows.TryFind entry.Binding with
                | Some [_, rowAnchors] -> rowAnchors.Contains entry.Decision
                | _ -> false

        for entry in primitives do
            let binding = entry.Binding
            let previous = basePrimitives |> Option.bind (List.tryFind (fun previous -> previous.Binding = binding))
            // Only the reviewed base can authorize a change. The head goal may finish in this PR.
            let authorized =
                basePlanned |> Option.defaultValue [] |> List.filter (fun candidate ->
                    candidate.Binding = binding && isPlannedGoal candidate.Goal)
            let requireRemoved applied =
                for appliedEntry in List.filter applied authorized do
                    if List.contains appliedEntry planned then
                        emit "SCRAPE.primitive-planned" plannedPath (sprintf "applied planned entry for %s must be removed" binding)
            let hasCase = entry.MustFail |> Option.exists caseNames.Contains
            let hasRow = documented entry
            if entry.Kind <> "exact" && entry.Kind <> "path" && entry.Kind <> "producer" then
                emit "SCRAPE.primitive-new" primitivePath (sprintf "primitive %s names an unknown kind" binding)
            if not (validReason entry.Reason entry.Decision) || not hasRow then
                emit "SCRAPE.waiver-reason" primitivePath (sprintf "primitive %s lacks a reason or its decision names no parser-rule row anchor" binding)
            if not hasRow then emit "SCRAPE.primitive-doc" designPath (sprintf "primitive %s must have exactly one parser-rule row with its decision anchor" binding)
            if not hasCase then emit "SCRAPE.primitive-new" primitivePath (sprintf "primitive %s names no registered mustFail self-test case" binding)
            match previous with
            | Some old ->
                let addedCallers = Set.difference (Set.ofList entry.Callers) (Set.ofList old.Callers)
                let allowedCallers = authorized |> List.collect _.AddCallers |> Set.ofList
                let allowedCallers =
                    match sourceLiteralCaller binding with
                    | Some caller when sourceLiteralMigration -> Set.add caller allowedCallers
                    | _ -> allowedCallers
                let allowedCallers =
                    if goal0002eMigration then
                        List.fold (fun set caller -> Set.add caller set) allowedCallers (goal0002eCaller binding)
                    else allowedCallers
                let changedDelimiters = entry.Delimiters <> old.Delimiters
                let allowedDelimiters = authorized |> List.exists (fun x -> x.Delimiters = Some entry.Delimiters)
                let callersAuthorized =
                    Set.isSubset addedCallers allowedCallers || goal0007bCallerAuthorized addedCallers
                if not callersAuthorized || (changedDelimiters && not allowedDelimiters)
                   || entry.Signature <> old.Signature || entry.Kind <> old.Kind then
                    emit "SCRAPE.primitive-widened" primitivePath (sprintf "primitive %s widened beyond its reviewed base entry" binding)
                else requireRemoved (fun p -> (changedDelimiters && p.Delimiters = Some entry.Delimiters)
                                              || (p.AddCallers |> List.exists addedCallers.Contains))
            | None when basePrimitives.IsSome ->
                let approvesNew p = p.AddCallers.IsEmpty && p.Delimiters = (if entry.Delimiters.IsEmpty then None else Some entry.Delimiters)
                let permitted = List.exists approvesNew authorized || (sourceLiteralMigration && isSourceLiteralAddition entry)
                if not permitted || not hasRow || not hasCase then
                    emit "SCRAPE.primitive-new" primitivePath (sprintf "primitive %s has no reviewed planned addition, doc row or registered mustFail case" binding)
                else requireRemoved approvesNew
            | None when not hasRow -> emit "SCRAPE.primitive-new" designPath (sprintf "primitive %s has no documented parser-rule row" binding)
            | None -> ()

        match docs with
        | Some doc ->
            for KeyValue(binding, rows) in doc.Rows do
                if not (primitives |> List.exists (fun entry -> entry.Binding = binding)) then
                    for line, _ in rows do report findings "SCRAPE.primitive-removed-doc" designPath line (sprintf "parser-rule row %s has no primitive entry" binding)
        | None -> ()

        for entry in planned do
            let plannedByThisGoalMigration = goal0007bMigration && entry.Goal = "0007b"
            if not (isPlannedGoal entry.Goal) then
                emit "SCRAPE.primitive-planned" plannedPath (sprintf "planned primitive %s names an unapproved goal %s" entry.Binding entry.Goal)
            else
                match headStatus entry.Goal with
                | Ok "Done" -> emit "SCRAPE.primitive-planned" plannedPath (sprintf "planned primitive %s names completed goal %s" entry.Binding entry.Goal)
                | Ok _ -> ()
                | Error message -> emit "SCRAPE.primitive-planned" plannedPath (sprintf "planned primitive %s has invalid goal %s: %s" entry.Binding entry.Goal message)
            if (basePrimitives.IsSome || basePlanned.IsSome) && not (basePlanned |> Option.exists (List.contains entry)) then
                if not plannedByThisGoalMigration then
                    emit "SCRAPE.primitive-planned" plannedPath (sprintf "planned entry for %s grows beyond the reviewed base" entry.Binding)

        for waiver in waivers do
            let label =
                match waiver.Channel with
                | Some "list-format" -> defaultArg waiver.File "list-format"
                | Some "rs0030" -> defaultArg waiver.Member "rs0030"
                | _ -> waiverLabel (defaultArg waiver.File "<missing file>") waiver.Binding
            let validKey =
                match waiver.Channel with
                | None ->
                    waiver.Member.IsNone && (waiver.Binding |> Option.forall (String.IsNullOrWhiteSpace >> not))
                    && (waiver.File |> Option.exists (fun f ->
                        Path.GetExtension f = ".fs" && not (Path.IsPathRooted f)
                        && (f <> ".harness/LockfileGuard.fs" || waiver.Binding = Some "LockfileGuard.uiNpmrcFindings")))
                | Some "list-format" -> (waiver.File |> Option.exists (fun f -> f = ".harness/" + Path.GetFileName f)) && waiver.Binding.IsNone && waiver.Member.IsNone && waiver.Uses.IsEmpty
                | Some "rs0030" -> waiver.File.IsNone && waiver.Binding.IsNone && (waiver.Member |> Option.exists (String.IsNullOrWhiteSpace >> not)) && waiver.Uses.IsEmpty
                | _ -> false
            if waiver.Kind <> "temporary" || not validKey || not (validReason waiver.Reason waiver.Decision) then
                emit "SCRAPE.waiver-reason" waiverPath (sprintf "waiver for %s lacks a valid entry, reason or parser-rule decision anchor" label)
            match headStatus waiver.Until with
            | Error message -> emit "SCRAPE.waiver-until" waiverPath (sprintf "waiver for %s has invalid goal %s: %s" label waiver.Until message)
            | Ok "Done" -> emit "SCRAPE.waiver-expired" waiverPath (sprintf "waiver for %s is expired because goal %s is Done" label waiver.Until)
            | Ok _ -> ()
            match baseWaivers with
            | Some previous ->
                match previous |> List.tryFind (fun entry -> waiverKey entry = waiverKey waiver) with
                | None -> emit "SCRAPE.waiver-new" waiverPath (sprintf "waiver for %s is absent from the base" label)
                | Some old ->
                    if old.Until <> waiver.Until then emit "SCRAPE.waiver-until" waiverPath (sprintf "waiver for %s retargets until %s from %s" label waiver.Until old.Until)
                    for KeyValue(api, budget) in waiver.Uses do
                        match old.Uses.TryFind api with
                        | None -> emit "SCRAPE.waiver-new" waiverPath (sprintf "waiver for %s adds API %s absent from the base" label api)
                        | Some previousBudget when budget > previousBudget ->
                            emit "SCRAPE.waiver-grew" waiverPath (sprintf "waiver for %s raises %s from %d to %d" label api previousBudget budget)
                        | _ -> ()
            | None -> ()
            if waiver.Channel = Some "list-format" && not (waiver.File |> Option.exists (fun file -> File.Exists(Path.Combine(root, file)))) then
                emit "SCRAPE.waiver-stale" waiverPath (sprintf "list-format waiver for %s names a missing file" label)
