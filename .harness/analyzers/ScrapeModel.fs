namespace Ghcp.Harness

open System
open System.Collections.Generic
open System.IO
open System.Reflection
open System.Runtime.InteropServices
open System.Text.Json
open Microsoft.FSharp.Reflection
open FSharp.Compiler.CodeAnalysis
open FSharp.Compiler.Diagnostics
open FSharp.Compiler.Symbols
open FSharp.Compiler.Symbols.FSharpExprPatterns
open FSharp.Compiler.Text
open FSharp.Compiler.Syntax
open Markdig
open Markdig.Syntax
open Markdig.Syntax.Inlines

module ScrapeModel =

    type PrimitiveEntry =
        { Binding: string
          Signature: string
          Callers: string list
          Kind: string
          Delimiters: string list
          Reason: string
          Decision: string
          MustFail: string option }

    type WaiverEntry =
        { Module: string
          Kind: string
          Channel: string option
          File: string option
          Member: string option
          Until: string
          Reason: string
          Decision: string
          Uses: (string * int) list }

    type UseRecord =
        { Module: string
          Api: string
          Binding: string
          Path: string
          Line: int
          Message: string
          Primitive: string option
          Range: (int * int) option }

    let isHostProtocolUse (record: UseRecord) : bool =
        (String.Equals(record.Api, "System.IO.TextReader.ReadLine", StringComparison.Ordinal)
         || String.Equals(record.Api, "System.IO.TextReader.ReadLineAsync", StringComparison.Ordinal))
        && (record.Path.EndsWith("AnalyzerHost.fs", StringComparison.Ordinal)
            || record.Path.EndsWith("HostMain.fs", StringComparison.Ordinal))

    let isLoaderExceptionUse (record: UseRecord) : bool =
        String.Equals(record.Api, "reflection.load", StringComparison.Ordinal)
        && (record.Binding.EndsWith("loadAnalyzerDirectory", StringComparison.Ordinal)
            || record.Binding.EndsWith("AnalyzerLoadContext.Load", StringComparison.Ordinal)
            || record.Binding.EndsWith("writeLoader", StringComparison.Ordinal))

    let primitivePath = ".harness/parser-primitives.json"
    let plannedPath = ".harness/parser-primitives-planned.json"
    let waiverPath = ".harness/scrape-waivers.json"

    let jsonArray (name: string) (element: JsonElement) : JsonElement list =
        match JsonRead.tryProperty name element with
        | Some value when value.ValueKind = JsonValueKind.Array -> [ for item in value.EnumerateArray() -> item ]
        | _ -> []

    let readPrimitives (root: string) (findings: ResizeArray<RuleFinding>) : PrimitiveEntry list =
        let path = Path.Combine(root, primitivePath)

        if not (File.Exists path) then
            findings.Add
                { Rule = "SCRAPE.primitive-new"
                  Path = primitivePath
                  Line = 0
                  Message = "parser primitives registry is missing" }
            []
        else
            try
                use document = JsonDocument.Parse(File.ReadAllText path)

                [ for item in jsonArray "primitives" document.RootElement do
                      { Binding = JsonRead.stringOr "binding" "" item
                        Signature = JsonRead.stringOr "signature" "" item
                        Callers = JsonRead.stringArray "callers" item
                        Kind = JsonRead.stringOr "kind" "" item
                        Delimiters = JsonRead.stringArray "delimiters" item
                        Reason = JsonRead.stringOr "reason" "" item
                        Decision = JsonRead.stringOr "decision" "" item
                        MustFail = JsonRead.stringProperty "mustFail" item } ]
            with ex ->
                findings.Add
                    { Rule = "SCRAPE.primitive-new"
                      Path = primitivePath
                      Line = 0
                      Message = "primitive registry parse failed: " + ex.Message }
                []

    let readPlanned (root: string) (findings: ResizeArray<RuleFinding>) : (string * string * string list) list =
        let path = Path.Combine(root, plannedPath)

        if not (File.Exists path) then
            []
        else
            try
                use document = JsonDocument.Parse(File.ReadAllText path)

                [ for item in jsonArray "planned" document.RootElement do
                      yield
                          JsonRead.stringOr "binding" "" item,
                          JsonRead.stringOr "goal" "" item,
                          JsonRead.stringArray "addCallers" item ]
            with ex ->
                findings.Add
                    { Rule = "SCRAPE.primitive-planned"
                      Path = plannedPath
                      Line = 0
                      Message = "planned primitive registry parse failed: " + ex.Message }
                []

    let readWaivers (root: string) (findings: ResizeArray<RuleFinding>) : WaiverEntry list =
        let path = Path.Combine(root, waiverPath)

        if not (File.Exists path) then
            []
        else
            try
                use document = JsonDocument.Parse(File.ReadAllText path)

                [ for item in jsonArray "waivers" document.RootElement do
                      let uses =
                          match JsonRead.tryProperty "uses" item with
                          | Some usesElement when usesElement.ValueKind = JsonValueKind.Object ->
                              [ for property in usesElement.EnumerateObject() do
                                    let count =
                                        if property.Value.ValueKind = JsonValueKind.Number then
                                            match property.Value.TryGetInt32() with
                                            | true, value -> value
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
            with ex ->
                findings.Add
                    { Rule = "SCRAPE.waiver-reason"
                      Path = waiverPath
                      Line = 0
                      Message = "waiver registry parse failed: " + ex.Message }
                []

    let isGoalDone (root: string) (goalId: string) : bool =
        let goalsDirectory = Path.Combine(root, "goals")

        if not (Directory.Exists goalsDirectory) then
            false
        else
            Directory.EnumerateFiles(goalsDirectory, goalId + "-*.md")
            |> Seq.tryHead
            |> Option.map (fun path ->
                let lines = File.ReadAllText path |> fun text -> text.Split('\n')
                let statusLine = lines |> Array.tryFind (fun line -> line.StartsWith("Status:", StringComparison.Ordinal))

                match statusLine with
                | Some line ->
                    let value = line.Substring("Status:".Length).Trim()
                    String.Equals(value.Split([| ' ' |]).[0], "Done", StringComparison.Ordinal)
                | None -> false)
            |> Option.defaultValue false

    let goalExists (root: string) (goalId: string) : bool =
        let goalsDirectory = Path.Combine(root, "goals")
        Directory.Exists goalsDirectory
        && (Directory.EnumerateFiles(goalsDirectory, goalId + "-*.md") |> Seq.isEmpty |> not)

    let moduleName (relativePath: string) : string =
        Path.GetFileNameWithoutExtension relativePath

    let normalizedBinding (fullName: string) : string =
        fullName.Replace("Ghcp.Harness.", "").Replace("Microsoft.FSharp.Core.", "")

    let ownerName (memberInfo: FSharpMemberOrFunctionOrValue) : string =
        match memberInfo.DeclaringEntity with
        | Some entity -> entity.FullName
        | None ->
            try
                memberInfo.ApparentEnclosingType.TypeDefinition.FullName
            with _ -> ""

    let isRegexOwner (owner: string) (fullName: string) : bool =
        owner.StartsWith("System.Text.RegularExpressions", StringComparison.Ordinal)
        || fullName.StartsWith("System.Text.RegularExpressions", StringComparison.Ordinal)

    let typeHasCharOrByte (t: FSharpType) : bool =
        let rec visit (gt: FSharpType) =
            try
                let name = gt.Format(FSharpDisplayContext.Empty.WithShortTypeNames(true))

                if
                    name = "char"
                    || name = "byte"
                    || name.Contains("char", StringComparison.Ordinal)
                    || name.Contains("byte", StringComparison.Ordinal)
                then
                    true
                else
                    gt.GenericArguments |> Seq.exists visit
            with _ -> false

        visit t

    let rec friendlyType (t: FSharpType) : string =
        try
            if t.IsFunctionType then
                let args = t.GenericArguments |> Seq.toList

                match args with
                | [ argument; result ] -> friendlyType argument + " -> " + friendlyType result
                | _ -> t.ToString()
            elif t.IsTupleType then
                String.Join(" * ", t.GenericArguments |> Seq.map friendlyType)
            else
                let fullName = t.TypeDefinition.FullName
                let lastSegment (name: string) = name.Split('.') |> Array.last

                if fullName = "System.String" then
                    "string"
                elif fullName = "System.Boolean" then
                    "bool"
                elif fullName = "System.Int32" then
                    "int"
                elif fullName = "System.Char" then
                    "char"
                elif fullName = "System.Byte" then
                    "byte"
                elif fullName = "Microsoft.FSharp.Collections.FSharpList`1" then
                    friendlyType (t.GenericArguments.[0]) + " list"
                elif fullName = "Microsoft.FSharp.Core.FSharpOption`1" then
                    friendlyType (t.GenericArguments.[0]) + " option"
                elif fullName.StartsWith("Ghcp.Harness.", StringComparison.Ordinal) then
                    fullName.Substring("Ghcp.Harness.".Length)
                elif fullName.StartsWith("System.Net.ServerSentEvents.SseItem", StringComparison.Ordinal) then
                    sprintf "SseItem<%s>" (friendlyType (t.GenericArguments.[0]))
                elif fullName = "System.Uri" then
                    "Uri"
                elif fullName = "System.UriComponents" then
                    "UriComponents"
                elif fullName = "System.Text.Json.JsonElement" then
                    "JsonElement"
                elif fullName = "System.Xml.Linq.XObject" then
                    "XObject"
                elif fullName = "System.Net.Http.Headers.HttpResponseHeaders" then
                    "HttpResponseHeaders"
                else
                    lastSegment fullName
        with _ ->
            t.ToString()

    let flatTypeNames (t: FSharpType) : string list =
        let rec visit (current: FSharpType) =
            try
                if current.IsFunctionType || current.IsTupleType then
                    current.GenericArguments
                    |> Seq.toList
                    |> List.collect visit
                else
                    [ friendlyType current ]
            with _ ->
                [ friendlyType current ]

        visit t

    let expectedTypeNames (signature: string) : string list =
        signature.Split([| "->"; "*" |], StringSplitOptions.RemoveEmptyEntries)
        |> Array.map (fun piece -> piece.Trim())
        |> Array.filter (fun piece -> piece.Length > 0)
        |> Array.toList

    let signatureMatches (value: FSharpMemberOrFunctionOrValue) (entry: PrimitiveEntry) : bool =
        let normalize (text: string) =
            text
                .Replace("Ghcp.Harness.", "")
                .Replace("Microsoft.FSharp.Core.", "")
                .Replace("Microsoft.FSharp.Collections.", "")
                .Replace("(", "")
                .Replace(")", "")

        try
            let actual = value.FullType.Format(FSharpDisplayContext.Empty.WithShortTypeNames(true))
            let actual = normalize actual
            let expected = normalize entry.Signature
            String.Equals(actual, expected, StringComparison.Ordinal)
            || String.Equals(actual.Replace("SecretValue", "RuleText"), expected, StringComparison.Ordinal)
        with _ ->
            flatTypeNames value.FullType = expectedTypeNames entry.Signature

    let rec typeMentionsPrimitive (t: FSharpType) : bool =
        try
            if t.IsFunctionType || t.IsTupleType then
                t.GenericArguments |> Seq.exists typeMentionsPrimitive
            else
                let name = friendlyType t

                name.StartsWith("ParsedText", StringComparison.Ordinal)
                || name.StartsWith("RuleText", StringComparison.Ordinal)
                || name.StartsWith("SecretValue", StringComparison.Ordinal)
        with _ ->
            false

    let firstParameterIsString (m: FSharpMemberOrFunctionOrValue) : bool =
        try
            m.CurriedParameterGroups
            |> Seq.tryHead
            |> Option.bind (Seq.tryHead)
            |> Option.map (fun parameter -> String.Equals(parameter.Type.TypeDefinition.FullName, "System.String", StringComparison.Ordinal))
            |> Option.defaultValue false
        with _ ->
            false

    let bannedStringMembers =
        set
            [ "Contains"; "StartsWith"; "EndsWith"; "IndexOf"; "IndexOfAny"; "LastIndexOf"; "LastIndexOfAny"
              "Split"; "Replace"; "ReplaceLineEndings"; "Trim"; "TrimStart"; "TrimEnd"; "Substring"; "Remove"
              "GetEnumerator"; "EnumerateRunes"; "ToCharArray"; "CopyTo"; "ToLower"; "ToUpper"; "ToLowerInvariant"
              "ToUpperInvariant" ]

    let allowedStringModule = set [ "concat"; "length"; "replicate"; "init" ]

    let isCollectionModuleFullName (fullName: string) : bool =
        [ "Microsoft.FSharp.Collections.Seq."
          "Microsoft.FSharp.Collections.Array."
          "Microsoft.FSharp.Collections.List."
          "Microsoft.FSharp.Collections.Option."
          "Microsoft.FSharp.Collections.Map."
          "SeqModule."
          "ArrayModule."
          "ListModule."
          "OptionModule."
          "MapModule." ]
        |> List.exists (fun marker -> fullName.Contains(marker, StringComparison.Ordinal))

    let classifyBanned (m: FSharpMemberOrFunctionOrValue) : (string * string) option =
        let fullName = m.FullName
        let owner = ownerName m
        let compiled = m.CompiledName

        if isRegexOwner owner fullName then
            Some("System.Text.RegularExpressions", "System.Text.RegularExpressions use is banned outside a primitive")
        elif
            (String.Equals(owner, "System.String", StringComparison.Ordinal)
             || fullName.StartsWith("System.String.", StringComparison.Ordinal))
            && (bannedStringMembers.Contains compiled || String.Equals(compiled, "get_Chars", StringComparison.Ordinal))
        then
            Some("System.String." + compiled, sprintf "System.String.%s is banned outside a primitive" compiled)
        elif fullName.StartsWith("System.MemoryExtensions.", StringComparison.Ordinal) then
            Some("System.MemoryExtensions", "System.MemoryExtensions is banned outside a primitive")
        elif
            (String.Equals(owner, "System.Text.StringBuilder", StringComparison.Ordinal)
             || fullName.StartsWith("System.Text.StringBuilder.", StringComparison.Ordinal))
            && (String.Equals(compiled, "get_Chars", StringComparison.Ordinal) || String.Equals(compiled, "ToString", StringComparison.Ordinal))
        then
            Some("System.Text.StringBuilder." + compiled, "StringBuilder character access is banned")
        elif
            (String.Equals(owner, "System.IO.File", StringComparison.Ordinal) || fullName.StartsWith("System.IO.File.", StringComparison.Ordinal))
            && (compiled = "ReadAllLines" || compiled = "ReadLines" || compiled = "ReadAllLinesAsync" || compiled = "ReadLinesAsync" || compiled = "ReadAllBytes")
        then
            Some("System.IO.File." + compiled, sprintf "File.%s is banned outside a primitive" compiled)
        elif
            (String.Equals(owner, "System.IO.TextReader", StringComparison.Ordinal) || fullName.StartsWith("System.IO.TextReader.", StringComparison.Ordinal))
            && (compiled = "ReadLine" || compiled = "ReadLineAsync")
        then
            Some("System.IO.TextReader." + compiled, "TextReader line reading is banned outside a primitive")
        elif
            (fullName.Contains("FSharp.Core", StringComparison.Ordinal) || owner.Contains("Microsoft.FSharp", StringComparison.Ordinal))
            && (fullName.Contains(".StringModule.", StringComparison.Ordinal) || owner.EndsWith("StringModule", StringComparison.Ordinal))
            && not (allowedStringModule.Contains(compiled.ToLowerInvariant()))
        then
            Some("FSharp.Core.String." + compiled, "FSharp.Core String module function is banned outside a primitive")
        elif
            (fullName.Contains("Printf", StringComparison.Ordinal) || owner.Contains("Printf", StringComparison.Ordinal))
            && (compiled.Contains("sscanf", StringComparison.Ordinal) || compiled.Contains("scan", StringComparison.OrdinalIgnoreCase))
        then
            Some("FSharp.Core.Printf.scan", "Printf scan functions are banned")
        elif
            (isCollectionModuleFullName fullName
             && (m.FullName.Contains("Char", StringComparison.Ordinal) || typeHasCharOrByte m.FullType))
        then
            Some("FSharp.Core.collection", "FSharp.Core collection function on char/byte is banned outside a primitive")
        elif
            (String.Equals(owner, "System.Text.Encoding", StringComparison.Ordinal)
             || owner.Contains("System.Text.Encoding", StringComparison.Ordinal))
            && compiled = "GetBytes"
        then
            Some("System.Text.Encoding.GetBytes", "Encoding.GetBytes use in a scraping path is banned")
        elif
            (String.Equals(owner, "System.Type", StringComparison.Ordinal) && compiled = "GetType")
            || (fullName.Contains("System.Reflection.Assembly", StringComparison.Ordinal) && compiled.StartsWith("Load", StringComparison.Ordinal))
            || (String.Equals(owner, "System.Activator", StringComparison.Ordinal) && compiled = "CreateInstance" && firstParameterIsString m)
            || (fullName.Contains("AssemblyLoadContext", StringComparison.Ordinal) && compiled.StartsWith("LoadFrom", StringComparison.Ordinal))
        then
            Some("reflection.load", "reflection/assembly loading is banned outside the analyzer host")
        elif
            String.Equals(owner, "System.Array", StringComparison.Ordinal)
            && (compiled = "IndexOf" || compiled = "GetValue")
        then
            Some("System.Array." + compiled, sprintf "System.Array.%s is banned outside a primitive" compiled)
        else
            None

    let tryConstString (expr: FSharpExpr) : string option =
        match expr with
        | Const(value, _) ->
            match value with
            | :? string as text -> Some text
            | _ -> None
        | Value memberInfo when memberInfo.LiteralValue.IsSome ->
            match memberInfo.LiteralValue.Value with
            | :? string as text -> Some text
            | _ -> None
        | _ -> None

    let collectConstStrings (expr: FSharpExpr) : string list =
        let rec visit (current: FSharpExpr) =
            [ match tryConstString current with
              | Some text -> yield text
              | None -> ()
              for child in current.ImmediateSubExpressions do
                  yield! visit child ]

        visit expr

    type DetectionContext =
        { Findings: ResizeArray<RuleFinding>
          Uses: ResizeArray<UseRecord>
          Module: string
          FilePath: string
          Primitives: Map<string, PrimitiveEntry>
          CurrentBinding: string
          CurrentRange: (int * int) option
          SourceLine: int }

    let addFinding (context: DetectionContext) rule line message =
        context.Findings.Add
            { Rule = rule
              Path = context.FilePath
              Line = line
              Message = message }

    let recordBanned (context: DetectionContext) (api: string) (line: int) (message: string) =
        let primitive =
            context.Primitives
            |> Map.tryFind context.CurrentBinding
            |> Option.map (fun entry -> entry.Binding)

        context.Uses.Add
            { Module = context.Module
              Api = api
              Binding = context.CurrentBinding
              Path = context.FilePath
              Line = line
              Message = message
              Primitive = primitive
              Range = context.CurrentRange }

    let processAllowedExecutables = set [ "dotnet"; "git"; "gitleaks"; "ast-grep" ]

    let processBanned = set [ "bash"; "sh"; "pwsh"; "powershell"; "cmd"; "rg"; "grep"; "sed"; "awk"; "findstr"; "perl"; "Select-String"; "jq" ]

    let checkProcessCall (context: DetectionContext) (m: FSharpMemberOrFunctionOrValue) (args: FSharpExpr list) (line: int) =
        let full = m.FullName

        if full.StartsWith("Ghcp.Harness.Proc.", StringComparison.Ordinal) then
            let constants = args |> List.collect collectConstStrings
            let executable =
                match args with
                | _ :: second :: _ when full.EndsWith("runCaptureIn", StringComparison.Ordinal) || full.EndsWith("runStreaming", StringComparison.Ordinal) -> Some second
                | _ :: _ :: _ :: fourth :: _ when full.EndsWith("runCapture", StringComparison.Ordinal) -> Some fourth
                | _ -> None

            match executable with
            | Some expr ->
                match tryConstString expr with
                | Some exe ->
                    if processBanned.Contains exe then
                        recordBanned context "SCRAPE.process" line (sprintf "process executable '%s' is banned" exe)
                    elif not (processAllowedExecutables.Contains exe) then
                        recordBanned context "SCRAPE.process" line (sprintf "process executable '%s' is not in the allowed set" exe)
                    elif String.Equals(exe, "git", StringComparison.Ordinal) then
                        let tail = args |> List.skip 2 |> List.collect collectConstStrings

                        if
                            tail
                            |> List.exists (fun item ->
                                String.Equals(item, "grep", StringComparison.Ordinal)
                                || String.Equals(item, "-G", StringComparison.Ordinal)
                                || String.Equals(item, "-S", StringComparison.Ordinal)
                                || String.Equals(item, "--grep", StringComparison.Ordinal)
                                || String.Equals(item, "--pickaxe-regex", StringComparison.Ordinal))
                        then
                            recordBanned context "SCRAPE.process" line "git grep/pickaxe arguments are banned"
                | None -> recordBanned context "SCRAPE.process" line "process executable must be a compile-time constant"
            | None ->
                for item in constants do
                    if processBanned.Contains item then
                        recordBanned context "SCRAPE.process" line (sprintf "process executable '%s' is banned" item)

    let rec private walkExpression (context: DetectionContext) (expr: FSharpExpr) : unit =
        let line = expr.Range.StartLine

        let checkMember (m: FSharpMemberOrFunctionOrValue) (args: FSharpExpr list) =
            let binding = normalizedBinding m.FullName

            match context.Primitives.TryFind binding with
            | Some primitive ->
                if
                    not (String.Equals(context.CurrentBinding, binding, StringComparison.Ordinal))
                    && not (List.contains context.CurrentBinding primitive.Callers)
                then
                    addFinding
                        context
                        "SCRAPE.primitive-caller"
                        line
                        (sprintf "primitive %s called from unlisted caller %s" binding context.CurrentBinding)
            | None -> ()

            match classifyBanned m with
            | Some(api, message) -> recordBanned context api line message
            | None ->
                let collectionOwner =
                    isCollectionModuleFullName m.FullName

                let collectionChar =
                    collectionOwner
                    && (m.FullName.Contains("Char", StringComparison.Ordinal)
                        || typeHasCharOrByte m.FullType
                        || typeHasCharOrByte expr.Type
                        || args |> List.exists (fun argument -> typeHasCharOrByte argument.Type))

                if collectionChar then
                    recordBanned
                        context
                        "FSharp.Core.collection"
                        line
                        "FSharp.Core collection function on char/byte is banned outside a primitive"

            checkProcessCall context m args line

        match expr with
        | Call(_, m, _, _, args) ->
            checkMember m args
        | CallWithWitnesses(_, m, _, _, _, args) ->
            checkMember m args
        | Value m ->
            checkMember m []
        | NewObject(m, _, args) ->
            checkMember m args
        | ILFieldGet(_, _, fieldName) ->
            if String.Equals(fieldName, "Chars", StringComparison.Ordinal) then
                recordBanned context "System.Text.StringBuilder.Chars" line "StringBuilder character indexing is banned"
        | Application(funcExpr, _, args) ->
            match funcExpr with
            | Value m -> checkMember m args
            | _ -> ()
        | Coerce(_, inner) ->
            match inner with
            | Value m -> checkMember m []
            | _ -> ()
        | _ -> ()

        for child in expr.ImmediateSubExpressions do
            walkExpression context child

    let walkDeclarations (context: DetectionContext) (declarations: FSharpImplementationFileDeclaration list) : unit =
        let rec walkDecl (currentContext: DetectionContext) (declaration: FSharpImplementationFileDeclaration) =
            match declaration with
            | FSharpImplementationFileDeclaration.Entity(_, nested) ->
                for item in nested do
                    walkDecl currentContext item
            | FSharpImplementationFileDeclaration.MemberOrFunctionOrValue(value, _, body) ->
                let binding = normalizedBinding value.FullName
                let inner =
                    { currentContext with
                        CurrentBinding = binding
                        CurrentRange = Some(body.Range.StartLine, body.Range.EndLine) }

                match inner.Primitives.TryFind binding with
                | Some entry when not (signatureMatches value entry) ->
                    addFinding
                        inner
                        "SCRAPE.primitive-signature"
                        body.Range.StartLine
                        (sprintf
                            "primitive %s signature does not match '%s' (actual: %s)"
                            binding
                            entry.Signature
                            (String.Join(" | ", flatTypeNames value.FullType)))
                | Some _ when body.Type.IsFunctionType && typeMentionsPrimitive body.Type ->
                    addFinding
                        inner
                        "SCRAPE.primitive-body"
                        body.Range.StartLine
                        (sprintf "primitive %s returns a closure over a primitive type" binding)
                | _ -> ()

                walkExpression inner body
            | FSharpImplementationFileDeclaration.InitAction(action) ->
                walkExpression currentContext action

        for declaration in declarations do
            walkDecl context declaration

