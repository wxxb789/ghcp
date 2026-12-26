namespace Ghcp.Harness

open System
open System.Collections.Generic
open System.IO
open System.Text.Json
open FSharp.Compiler.Symbols
open FSharp.Compiler.Symbols.FSharpExprPatterns
open FSharp.Compiler.Text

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

    type PlannedEntry =
        { Binding: string
          Goal: string
          AddCallers: string list
          Delimiters: string list option }

    type WaiverEntry =
        { Kind: string
          Channel: string option
          File: string option
          Binding: string option
          Member: string option
          Until: string
          Reason: string
          Decision: string
          Uses: Map<string, int> }

    type UseRecord =
        { Binding: string
          Api: string
          Path: string
          Range: range }

    type DetectionContext =
        { Findings: ResizeArray<RuleFinding>
          Uses: ResizeArray<UseRecord>
          Primitives: Map<string, PrimitiveEntry>
          SeenPrimitives: HashSet<string>
          FilePath: string
          CurrentBinding: string
          Parameters: FSharpMemberOrFunctionOrValue list
          CompilerGenerated: bool
          LineComments: range list
          Goal0007bPrimitives: bool }

    let primitivePath = ".harness/parser-primitives.json"
    let plannedPath = ".harness/parser-primitives-planned.json"
    let waiverPath = ".harness/scrape-waivers.json"

    let report (findings: ResizeArray<RuleFinding>) rule path line message =
        findings.Add { Rule = rule; Path = path; Line = line; Message = message }

    let addFinding context rule line message = report context.Findings rule context.FilePath line message

    let readRegistry (property: string) parser (text: string) =
        use document = JsonDocument.Parse text
        let root = document.RootElement
        if root.GetProperty("schema").GetInt32() <> 1 then invalidOp "unsupported registry schema"
        [ for item in root.GetProperty(property).EnumerateArray() -> parser item ]

    let parsePrimitive item : PrimitiveEntry =
        { Binding = JsonRead.stringOr "binding" "" item
          Signature = JsonRead.stringOr "signature" "" item
          Callers = JsonRead.stringArray "callers" item
          Kind = JsonRead.stringOr "kind" "" item
          Delimiters = JsonRead.stringArray "delimiters" item
          Reason = JsonRead.stringOr "reason" "" item
          Decision = JsonRead.stringOr "decision" "" item
          MustFail = JsonRead.stringProperty "mustFail" item }

    let parsePlanned item : PlannedEntry =
        { Binding = JsonRead.stringOr "binding" "" item
          Goal = JsonRead.stringOr "goal" "" item
          AddCallers = JsonRead.stringArray "addCallers" item
          Delimiters = JsonRead.tryProperty "delimiters" item |> Option.map (fun _ -> JsonRead.stringArray "delimiters" item) }

    let parseWaiver item : WaiverEntry =
        { Kind = JsonRead.stringOr "kind" "" item
          Channel = JsonRead.stringProperty "channel" item
          File = JsonRead.stringProperty "file" item
          Binding = JsonRead.stringProperty "binding" item
          Member = JsonRead.stringProperty "member" item
          Until = JsonRead.stringOr "until" "" item
          Reason = JsonRead.stringOr "reason" "" item
          Decision = JsonRead.stringOr "decision" "" item
          Uses = JsonRead.objectProperties "uses" item |> List.map (fun (name, value) -> name, value.GetInt32()) |> Map.ofList }

    let registry findings rule path property parser (text: string option) =
        match text with
        | None -> None
        | Some value ->
            try Some(readRegistry property parser value)
            with ex ->
                report findings rule path 0 ("invalid registry: " + ex.Message)
                None

    let entityName (entity: FSharpEntity) =
        match entity.TryFullName with Some name -> name | None -> entity.DisplayName

    let tryTypeEntity (value: FSharpType) =
        let t = value.StripAbbreviations()
        if t.HasTypeDefinition then Some t.TypeDefinition else None

    let private strippedTypeName (t: FSharpType) =
        if t.HasTypeDefinition then entityName t.TypeDefinition else ""

    let typeName (t: FSharpType) = strippedTypeName (t.StripAbbreviations())

    let rec typeExists predicate (value: FSharpType) =
        let t = value.StripAbbreviations()
        (t.HasTypeDefinition && predicate t.TypeDefinition) || (not t.IsGenericParameter && Seq.exists (typeExists predicate) t.GenericArguments)

    let rec derivesFrom expected (t: FSharpType) =
        typeName t = expected || (t.BaseType |> Option.exists (derivesFrom expected))

    let private ownerName = function
        | Some entity -> entityName entity
        | None -> ""

    let memberOwner (m: FSharpMemberOrFunctionOrValue) = ownerName m.DeclaringEntity

    let private harnessNamespace = "Ghcp.Harness"

    let rec private inHarness (entity: FSharpEntity) =
        entity.Namespace = Some harnessNamespace
        || entity.AccessPath = harnessNamespace
        || (entity.DeclaringEntity |> Option.exists inHarness)

    [<Struct>]
    type MemberFacts =
        { Symbol: FSharpMemberOrFunctionOrValue
          DeclaringEntity: FSharpEntity option
          Owner: string
          CompiledName: string
          LogicalName: string
          InHarness: bool }

        member m.IsNamed(name: string) = m.CompiledName = name || m.LogicalName = name

    let memberFacts (m: FSharpMemberOrFunctionOrValue) =
        let entity = m.DeclaringEntity
        { Symbol = m; DeclaringEntity = entity; Owner = ownerName entity
          CompiledName = m.CompiledName; LogicalName = m.LogicalName; InHarness = Option.exists inHarness entity }

    let declaredOnOrDerivedFrom expected (m: MemberFacts) =
        m.Owner = expected
        || (m.DeclaringEntity |> Option.exists (fun entity -> entity.BaseType |> Option.exists (derivesFrom expected)))

    let isFSharpCore (m: FSharpMemberOrFunctionOrValue) = m.Assembly.SimpleName = "FSharp.Core"

    let rec private relativeEntityName isHarness (entity: FSharpEntity) =
        if entity.IsNamespace && entityName entity = harnessNamespace then ""
        elif not isHarness then entity.AccessPath + "." + entity.DisplayName
        elif entity.AccessPath = harnessNamespace then
            entity.DisplayName
        else
            match entity.DeclaringEntity with
            | Some parent ->
                let prefix = relativeEntityName (inHarness parent) parent
                if prefix = "" then entity.DisplayName else prefix + "." + entity.DisplayName
            | None when entity.AccessPath = "Ghcp.Harness.ParsedText" -> "ParsedText." + entity.DisplayName
            | None -> entity.AccessPath + "." + entity.DisplayName

    let bindingName (m: MemberFacts) =
        let scope =
            if m.InHarness && m.Symbol.IsExtensionMember then
                match tryTypeEntity m.Symbol.ApparentEnclosingType with
                | Some entity -> relativeEntityName (inHarness entity) entity
                | None -> "<local>"
            else
                match m.DeclaringEntity with
                | Some entity -> relativeEntityName m.InHarness entity
                | None -> "<local>"
        scope + "." + m.LogicalName

    let private signatureNames =
        Map.ofList [ "System.Uri", "Uri"; "System.UriComponents", "UriComponents"; "System.StringComparison", "StringComparison"
                     "System.Reflection.AssemblyName", "AssemblyName"
                     "System.Text.Json.JsonElement", "JsonElement"; "System.Text.Json.JsonProperty", "JsonProperty"
                     "System.Xml.Linq.XObject", "XObject"; "System.Net.Http.Headers.HttpResponseHeaders", "HttpResponseHeaders"
                     "System.Net.ServerSentEvents.SseItem`1", "SseItem"; "Markdig.Syntax.Inlines.LiteralInline", "LiteralInline"
                     "Microsoft.CodeAnalysis.SyntaxToken", "SyntaxToken"; "Microsoft.CodeAnalysis.ISymbol", "ISymbol"
                     "Ghcp.Harness.ParsedText", "ParsedText"; "Ghcp.Harness.RuleText", "RuleText"; "Ghcp.Harness.SecretValue", "SecretValue"
                     "Ghcp.Harness.ProcCapture", "ProcCapture"; "Ghcp.Harness.RepoPath", "RepoPath"; "Ghcp.Harness.GitZOutput", "GitZOutput"
                     "Ghcp.Harness.HarnessListFile", "HarnessListFile"; "Ghcp.Harness.RuleTableEntry", "RuleTableEntry"
                     "Ghcp.Harness.MsBuildItemSeparators", "MsBuildItemSeparators" ]

    let rec private renderType (value: FSharpType) =
        let t = value.StripAbbreviations()
        let inner index = renderType t.GenericArguments.[index]
        if t.IsFunctionType then inner 0 + " -> " + inner 1
        elif t.IsTupleType then String.Join(" * ", t.GenericArguments |> Seq.map renderType)
        elif t.IsGenericParameter then t.GenericParameter.Name
        else
            match tryTypeEntity t with
            | None -> t.Format(FSharpDisplayContext.Empty.WithShortTypeNames(true))
            | Some entity ->
                match entityName entity with
                | "System.String" -> "string"
                | "System.Boolean" -> "bool"
                | "System.Int32" -> "int"
                | "System.Char" -> "char"
                | "System.Byte" -> "byte"
                | "Microsoft.FSharp.Core.Unit" -> "unit"
                | "Microsoft.FSharp.Collections.FSharpList`1" -> inner 0 + " list"
                | "Microsoft.FSharp.Core.FSharpOption`1" -> inner 0 + " option"
                | _ when entity.IsArrayType -> inner 0 + "[]"
                | name ->
                    let display = signatureNames.TryFind name |> Option.defaultValue name
                    if t.GenericArguments.Count > 0 then display + "<" + String.Join(", ", t.GenericArguments |> Seq.map renderType) + ">"
                    else display

    let signature (m: FSharpMemberOrFunctionOrValue) =
        let groups =
            [ for args in m.CurriedParameterGroups do
                  if args.Count = 0 then "unit"
                  else String.Join(" * ", args |> Seq.map (fun arg -> renderType arg.Type)) ]
        String.Join(" -> ", groups @ [renderType m.ReturnParameter.Type])

    let signatureMatches binding (actual: string) (entry: PrimitiveEntry) =
        entry.Signature = actual
        || (match binding, entry.Signature, actual with
            | ("ParsedText.equals" | "ParsedText.startsWith" | "ParsedText.contains"), "ParsedText * RuleText -> bool", "ParsedText * SecretValue -> bool"
            | ("ParsedText.equals" | "ParsedText.startsWith"), "ParsedText * RuleText -> bool", "ParsedText * RuleText * StringComparison -> bool"
            | "ParsedText.startsWith", "ParsedText * RuleText -> bool", "AssemblyName * RuleText * StringComparison -> bool"
            | "ParsedText.ofJsonString", "JsonElement -> ParsedText", "JsonProperty -> ParsedText"
            | "ParsedText.ofSyntaxValueText", "SyntaxToken -> ParsedText", "ISymbol -> ParsedText" -> true
            | "ParsedText.tokens", "ParsedText * RuleText -> ParsedText list", "ParsedText * MsBuildItemSeparators -> ParsedText list" -> true
            // The renderer flattens a nested tuple, so the declared `(string * string) list` prints unparenthesised.
            | "ParsedText.replacedNeedles", "ParsedText * (string * string) list -> string", "ParsedText * string * string list -> string" -> true
            | _ -> false)

    let primitiveTypes =
        set [ "Ghcp.Harness.ParsedText"; "Ghcp.Harness.RuleText"; "Ghcp.Harness.RuleTableEntry"; "Ghcp.Harness.SecretValue"
              "Ghcp.Harness.ProcCapture"; "Ghcp.Harness.RepoPath"; "Ghcp.Harness.HarnessListFile"; "Ghcp.Harness.GitZOutput" ]

    /// The corpus JSON parser's own leaf bridge: the one producer that reads the string the parser just decoded.
    let goal0007bJsonBridge = ".harness/CorpusJson.fs:Ghcp.Harness.CorpusJson.parseElement"

    /// The corpus guard's finding constructor: the only message sink the displayed leaf may reach. Its result is a
    /// record, and the field that stores the message is never read back from corpus code.
    let corpusMessageSinkOwner = "Ghcp.Harness.CorpusGuardModel"
    let corpusMessageSinkMember = "finding"
    let corpusMessageRecordType = "Ghcp.Harness.CorpusGuardModel.Finding"
    let corpusMessageField = "Message"

    /// The one reviewed consumer of the parsed text unwrap besides the gated parsers: the redaction substitution key
    /// constructor. The module is harness code declared once, so owner and member pin the file and the binding, and
    /// the realized text reaches it from one reviewed caller only, the scratch-SHA substitution list.
    let corpusSubstitutionKeyOwner = "Ghcp.Harness.CorpusRedaction"
    let corpusSubstitutionKeyMember = "substitutionKey"
    let corpusSubstitutionKeyFile = "CorpusRedaction.fs"
    let corpusSubstitutionKeyCaller = ".harness/CorpusCapturePrompts.fs:Ghcp.Harness.CorpusCapturePrompts.scratchShas"

    let private rawStringParams (m: FSharpMemberOrFunctionOrValue) =
        m.CurriedParameterGroups
        |> Seq.collect id
        |> Seq.forall (fun arg -> typeName arg.Type = "System.String")

    let hasNominalInput (entry: PrimitiveEntry) (m: FSharpMemberOrFunctionOrValue) =
        // These seed primitives adapt a conventional identifier, a command option or a filesystem path.
        if entry.Binding = "Identifier.words" || entry.Binding = "Identifier.hasSuffix" || entry.Binding = "Cli.splitList"
           || entry.Binding = "Repo.lineCount" || entry.Binding = "ParsedText.Unsafe.wrap" || entry.Binding = "SecretValue.ofPlantedFixture" then true
        // A producer may take the parser's own string when its sole declared call site is the named parser bridge.
        elif entry.Binding = "ParsedText.ofJsonLeaf" then
            entry.Kind = "producer" && entry.Callers = [goal0007bJsonBridge] && rawStringParams m
        else
            m.CurriedParameterGroups
            |> Seq.collect id
            |> Seq.exists (fun arg ->
                typeExists (fun entity ->
                    let name = entityName entity
                    if entry.Kind = "path" then name = "Ghcp.Harness.RepoPath"
                    else primitiveTypes.Contains name || (entry.Kind = "producer" && signatureNames.ContainsKey name)) arg.Type)

    let regexEntity (entity: FSharpEntity) =
        entity.Namespace = Some "System.Text.RegularExpressions" || entity.AccessPath = "System.Text.RegularExpressions"

    let private bannedStringMembers =
        set [ "Contains"; "StartsWith"; "EndsWith"; "IndexOf"; "IndexOfAny"; "LastIndexOf"; "LastIndexOfAny"
              "Split"; "Replace"; "ReplaceLineEndings"; "Trim"; "TrimStart"; "TrimEnd"; "Substring"; "Remove"
              "GetEnumerator"; "EnumerateRunes"; "ToCharArray"; "CopyTo"; "ToLower"; "ToUpper"; "ToLowerInvariant"
              "ToUpperInvariant"; "get_Chars" ]

    let private collectionModules =
        set [ "Microsoft.FSharp.Collections.SeqModule"; "Microsoft.FSharp.Collections.ArrayModule"
              "Microsoft.FSharp.Collections.ListModule"; "Microsoft.FSharp.Core.OptionModule"; "Microsoft.FSharp.Collections.MapModule" ]

    let private allowedStringModule = set [ "Concat"; "Length"; "Replicate"; "Initialize"; "concat"; "length"; "replicate"; "init" ]
    let private reflectionLoads = set [ "Load"; "LoadFrom"; "LoadFile"; "LoadWithPartialName"; "LoadModule"; "UnsafeLoadFrom" ]
    let private fileLineReaders = set [ "ReadAllLines"; "ReadLines"; "ReadAllLinesAsync"; "ReadLinesAsync" ]
    let private fsharpScanners = set [ "Scan"; "ScanFormat"; "ScanFormatToStringThen"; "Sscanf" ]
    let private runtimeLoads = set [ "Load"; "LoadFrom"; "LoadFromAssemblyName"; "LoadFromAssemblyPath"; "LoadFromStream"; "LoadFromNativeImagePath" ]

    let isRawElement (t: FSharpType) =
        let t = t.StripAbbreviations()
        match strippedTypeName t with
        | "System.Char" | "System.Byte" -> true
        | "System.ReadOnlyMemory`1" -> t.GenericArguments.Count = 1 && typeName t.GenericArguments.[0] = "System.Char"
        | _ -> false

    let private hasRawElement =
        typeExists (fun entity -> match entityName entity with "System.Char" | "System.Byte" -> true | _ -> false)

    let private memberArgs (m: FSharpMemberOrFunctionOrValue) = m.CurriedParameterGroups |> Seq.collect id

    let private signatureIsString m = memberArgs m |> Seq.exists (fun argument -> typeName argument.Type = "System.String")

    let private isSpanChar (t: FSharpType) =
        let t = t.StripAbbreviations()
        let name = strippedTypeName t
        (name = "System.Span`1" || name = "System.ReadOnlySpan`1")
        && t.GenericArguments.Count = 1 && typeName t.GenericArguments.[0] = "System.Char"

    /// Microsoft.VisualBasic is not a parser: its `FileIO.TextFieldParser` re-implements delimited text splitting
    /// behind an untyped reader, and reaching it would smuggle string work past the primitive list. Match by
    /// assembly identity so every namespace (`FileIO`, `Logging`, `CompilerServices`, ...) is covered.
    let private visualBasicAssemblies =
        set [ "Microsoft.VisualBasic"; "Microsoft.VisualBasic.Core"; "Microsoft.VisualBasic.Forms" ]

    let private isVisualBasic (entity: FSharpEntity) =
        visualBasicAssemblies.Contains entity.Assembly.SimpleName

    let classifyBanned (memberInfo: MemberFacts) (receiver: FSharpExpr option) types (args: FSharpExpr list) =
        let m = memberInfo.Symbol
        let owner = memberInfo.Owner
        let name = memberInfo.CompiledName
        let argumentHas predicate = args |> List.exists (fun expression -> predicate expression.Type)
        let rec tracksReceiver predicate (expression: FSharpExpr) =
            predicate expression.Type || (match expression with Coerce(_, value) -> tracksReceiver predicate value | _ -> false)
        let receiverHas predicate = receiver |> Option.exists (tracksReceiver predicate)
        let nameIs x = memberInfo.IsNamed x
        let sequenceOfRaw () = List.exists isRawElement types || argumentHas hasRawElement
        if memberInfo.DeclaringEntity |> Option.exists isVisualBasic then
            Some "Microsoft.VisualBasic"
        elif memberInfo.DeclaringEntity |> Option.exists regexEntity then
            Some "System.Text.RegularExpressions"
        elif owner = "Microsoft.FSharp.Core.LanguagePrimitives.IntrinsicFunctions" && nameIs "GetString" then
            Some "System.String.get_Chars"
        elif (owner = "System.String" && bannedStringMembers.Contains name) || ((nameIs "GetStringSlice" || nameIs "GetSubstring") && isFSharpCore m) then
            Some("System.String." + name)
        elif owner = "System.Globalization.CompareInfo" && (nameIs "IndexOf" || nameIs "LastIndexOf" || nameIs "IsPrefix" || nameIs "IsSuffix") then
            Some("System.Globalization.CompareInfo." + name)
        elif (owner = "System.MemoryExtensions" && (sequenceOfRaw () || ((nameIs "AsSpan" || nameIs "AsMemory") && signatureIsString m)))
             || (owner = "System.String" && name = "op_Implicit" && isSpanChar m.ReturnParameter.Type) then
            Some "System.MemoryExtensions"
        elif (owner = "System.Span`1" || owner = "System.ReadOnlySpan`1") && nameIs "get_Item" && (List.exists (fun t -> typeName t = "System.Char") types || receiverHas isSpanChar) then
            Some "System.MemoryExtensions"
        elif owner = "System.Text.StringBuilder" && (nameIs "get_Chars" || nameIs "GetEnumerator" || (nameIs "ToString" && (memberArgs m |> Seq.length) = 2)) then
            Some("System.Text.StringBuilder." + name)
        elif owner = "System.IO.File" && fileLineReaders.Contains name then
            Some("System.IO.File." + name)
        elif (nameIs "ReadLine" || nameIs "ReadLineAsync") && declaredOnOrDerivedFrom "System.IO.TextReader" memberInfo then
            Some("System.IO.TextReader." + name)
        elif owner = "System.String" && (nameIs "Compare" || nameIs "CompareOrdinal") && (memberArgs m |> Seq.exists (fun argument -> typeName argument.Type = "System.Int32")) then
            Some("System.String." + name)
        elif owner = "Microsoft.FSharp.Core.StringModule" && not (allowedStringModule.Contains name) && isFSharpCore m then
            Some("FSharp.Core.String." + name)
        elif memberInfo.LogicalName = "sscanf" || (fsharpScanners.Contains name && isFSharpCore m) then
            Some "FSharp.Core.Printf.scan"
        elif (collectionModules.Contains owner || nameIs "GetArray") && isFSharpCore m && sequenceOfRaw () then
            Some "FSharp.Core.collection"
        elif (owner = "System.Type" && nameIs "GetType" && signatureIsString m)
             || (owner = "System.Reflection.Assembly" && reflectionLoads.Contains name)
             || (owner = "System.Activator" && nameIs "CreateInstance" && signatureIsString m)
             || ((owner = "System.AppDomain" || owner = "System.Runtime.Loader.AssemblyLoadContext") && runtimeLoads.Contains name) then
            Some "reflection.load"
        elif owner = "System.Array" && (nameIs "IndexOf" || nameIs "LastIndexOf" || nameIs "GetValue") && (sequenceOfRaw () || receiverHas hasRawElement) then
            Some("System.Array." + name)
        elif owner = "System.Collections.Generic.IEnumerable`1" && nameIs "GetEnumerator" && (sequenceOfRaw () || receiverHas hasRawElement) then
            Some "FSharp.Core.collection"
        else None

    let isLoadException (context: DetectionContext) api =
        api = "reflection.load"
        && (match context.FilePath, context.CurrentBinding with
            | ".harness/analyzers/ProjectCompilation.fs", "ProjectCompilation.loadAnalyzerDirectory"
            | ".harness/AnalyzerHost.fs", "AnalyzerHost.writeLoader" -> true
            | _ -> false)

    let reportUse context api (at: range) =
        context.Uses.Add { Binding = context.CurrentBinding; Api = api; Path = context.FilePath; Range = at }

    let waiverLabel path binding =
        match binding with None -> path | Some name -> path + ":" + name

    let tryConstString (expression: FSharpExpr) =
        match expression with
        | Const((:? string as value), _) -> Some value
        | Value m -> match m.LiteralValue with Some(:? string as value) -> Some value | _ -> None
        | _ -> None

    /// Goal 0007b's evidence harness: while its plan matches the registry it was reviewed against, these
    /// primitives may be called from these files. Both lists are the reviewed unit; changing either needs a new plan.
    let goal0007bPrimitiveBindings =
        set [ "ParsedText.tokens"; "ParsedText.trimmed"; "ParsedText.scannedTokens"; "ParsedText.containsNeedle"
              "ParsedText.replacedNeedles"; "ParsedText.ofJsonString"; "ParsedText.ofCapturedLine"; "ParsedText.contains"
              "ParsedText.startsWith"; "ParsedText.containsIgnoreCase"; "ParsedText.equals"; "ParsedText.toParserInput"
              "ParsedText.display"; "ParsedText.isCredentialBlob"; "PathText.relative"; "PathText.segments" ]

    /// Narrower than the file set: goal 0007b's capture-line producer is called only where a CLI capture is read.
    let goal0007bBindingFiles =
        let captureFiles =
            set [ ".harness/CorpusCapture.fs"; ".harness/CorpusCapturePrompts.fs"
                  ".harness/CorpusCaptureModel.fs"; ".harness/CorpusArtifacts.fs" ]
        Map.empty |> Map.add "ParsedText.ofCapturedLine" captureFiles

    let goal0007bPrimitiveFiles =
        set [ ".harness/CorpusGuard.Content.fs"; ".harness/CorpusGuard.Manifest.fs"; ".harness/CorpusGuard.Prose.fs"
              ".harness/CorpusGuardModel.fs"; ".harness/CorpusJson.fs"; ".harness/CorpusManifest.fs"
              ".harness/CorpusRedaction.fs"; ".harness/CorpusRedact.fs"; ".harness/CorpusArtifacts.fs"
              ".harness/SelfTestCorpus.fs"; ".harness/CorpusCapture.fs"; ".harness/CorpusCaptureModel.fs"
              ".harness/CorpusCaptureInputs.fs"; ".harness/CorpusCapturePrompts.fs" ]
