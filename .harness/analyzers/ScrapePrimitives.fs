namespace Ghcp.Harness

open System
open System.Collections.Generic
open FSharp.Compiler.Symbols
open FSharp.Compiler.Symbols.FSharpExprPatterns
open FSharp.Compiler.Text
open ScrapeModel

/// Goal 0007b's primitive-body analysis and the shared expression helpers, split out of ScrapeBody.fs to keep
/// both files under the LOC limit; the members are internal to the analyzer assembly.
module ScrapePrimitives =
    let callShape (expr: FSharpExpr) =
        match expr with
        | Call(receiver, m, declaringTypes, methodTypes, args)
        | CallWithWitnesses(receiver, m, declaringTypes, methodTypes, _, args) -> Some(receiver, m, declaringTypes @ methodTypes, args)
        | NewObject(m, types, args) -> Some(None, m, types, args)
        | Value m when m.IsModuleValueOrMember -> Some(None, m, [], [])
        | _ -> None

    let named (memberInfo: FSharpMemberOrFunctionOrValue) (name: string) =
        memberInfo.CompiledName = name || memberInfo.LogicalName = name

    let calls m owner name = memberOwner m = owner && named m name

    let callerIdentity path (value: MemberFacts) =
        match value.DeclaringEntity with
        | Some entity ->
            let owner = entity.AccessPath + "." + entity.DisplayName
            // Extensions have a declaring module as well as an apparent target type.
            let scope = if value.Symbol.IsExtensionMember then owner + "::" + typeName value.Symbol.ApparentEnclosingType else owner
            path + ":" + scope + "." + value.LogicalName
        | None -> ""

    /// A short, stable description of one typed expression, for rule messages.
    let rec describe (expr: FSharpExpr) : string =
        match expr with
        | Call(Some receiver, m, _, _, args) -> "method " + memberOwner m + "." + m.CompiledName + "@" + describe receiver + "/" + string args.Length
        | Call(None, m, _, _, args) -> "static " + memberOwner m + "." + m.CompiledName + "/" + string args.Length + "(" + String.Join(",", args |> List.map describe) + ")"
        | Value v -> "value " + (memberFacts v).Owner + "." + v.CompiledName
        | Coerce(t, inner) -> "coerce " + typeName t + "(" + describe inner + ")"
        | DebugPoint(_, inner) -> "debug(" + describe inner + ")"
        | Let((v, assigned, _), result) -> "let " + v.CompiledName + "=" + describe assigned + " in " + describe result
        | Sequential(first, last) -> "seq(" + describe first + "," + describe last + ")"
        | Application(fn, _, args) -> "app(" + describe fn + "->" + String.Join(",", args |> List.map describe) + ")"
        | IfThenElse(condition, yes, no) -> "if(" + describe condition + "," + describe yes + "," + describe no + ")"
        | Const(c, _) -> "const " + string c
        | other -> other.GetType().Name
    let pathSeparators items =
        match items with
        | [first; second] ->
            match first, second with
            | Call(None, a, _, _, []), Call(None, b, _, _, []) ->
                calls a "System.IO.Path" "get_DirectorySeparatorChar" && calls b "System.IO.Path" "get_AltDirectorySeparatorChar"
            | ILFieldGet(None, a, "DirectorySeparatorChar"), ILFieldGet(None, b, "AltDirectorySeparatorChar") ->
                typeName a = "System.IO.Path" && typeName b = "System.IO.Path"
            | _ -> false
        | _ -> false

    let literalDelimiter expr =
        match expr with
        | Const((:? char as value), _) -> Some(string value)
        | _ -> tryConstString expr

    let rec splitOptions (expr: FSharpExpr) =
        match expr with
        | Const((:? int as value), t) when typeName t = "System.StringSplitOptions" -> Some value
        | ILFieldGet(None, t, field) when typeName t = "System.StringSplitOptions" ->
            match field with "None" -> Some 0 | "RemoveEmptyEntries" -> Some 1 | "TrimEntries" -> Some 2 | _ -> None
        | Call(None, m, _, _, [left; right]) when m.Assembly.SimpleName = "FSharp.Core" && named m "op_BitwiseOr" ->
            match splitOptions left, splitOptions right with Some a, Some b -> Some(a ||| b) | _ -> None
        | _ -> None

    let isRuleOperand (values: HashSet<FSharpMemberOrFunctionOrValue>) expr =
        match expr with
        | UnionCaseGet(_, t, _, _) -> typeName t = "Ghcp.Harness.RuleText" || typeName t = "Ghcp.Harness.SecretValue"
        | Value m -> values.Contains m
        | _ -> false

    let comparisonIs (expected: StringComparison) expr =
        match expr with
        | Const((:? int as comparison), t) -> typeName t = "System.StringComparison" && comparison = int expected
        | ILFieldGet(None, t, field) -> typeName t = "System.StringComparison" && field = string expected
        | _ -> false

    let ordinalComparison expr =
        comparisonIs StringComparison.Ordinal expr || comparisonIs StringComparison.OrdinalIgnoreCase expr

    type Flow = Independent | Piece | Pieces | PathPieces

    let isPiece = function Piece -> true | _ -> false
    let isPieces = function Pieces | PathPieces -> true | _ -> false

    let approvedParsers =
        set [ "System.Version"; "System.Int32"; "System.Int64"; "System.Guid"; "System.Double"
              "System.DateTimeOffset"; "System.Reflection.Metadata.TypeName" ]

    let primitiveMembers =
        // Adapters may only unwrap their own nominal inputs or forward to these exact parser operations.
        Map.ofList [
            "PathText.isUnder", set [ "RepoPath.value" ]
            "PathText.relative", set [ "RepoPath.value" ]
            "PathText.segments", set [ "RepoPath.value" ]
            "HarnessList.read", set [ "HarnessListFile.value"; "System.IO.File.ReadAllText" ]
            "GitZ.records", set [ "GitZOutput.value"; "RepoPath.wrap" ]
            "Repo.lineCount", set [ "System.IO.File.ReadAllText" ]
            "LineText.lines", set [ "ParsedText.ofCapturedLine" ]
            "LineText.single", set [ "LineText.lines"; "Microsoft.FSharp.Core.ExtraTopLevelOperators.PrintFormatToStringThenFail"
                                     "Microsoft.FSharp.Core.PrintfModule.PrintFormatToStringThenFail" ]
            "Identifier.words", set [ "System.Text.Json.JsonNamingPolicy.get_SnakeCaseLower"; "System.Text.Json.JsonNamingPolicy.ConvertName" ]
            "Identifier.hasSuffix", set [ "Identifier.words"; "Microsoft.FSharp.Collections.ListModule.TryLast" ]
            "EvidenceLifecycle.stemId", set [ "RepoPath.value" ]
            "SquashTitle.parse", set [ "SquashTitle.kinds"; "Microsoft.FSharp.Collections.FSharpSet`1.Contains"; "Microsoft.FSharp.Collections.ListModule.Contains" ]
            "ParsedText.ofJsonString", set [ "System.Text.Json.JsonElement.GetString"; "System.Text.Json.JsonProperty.get_Name"
                                             "Microsoft.FSharp.Core.OptionModule.OfObj"; "Microsoft.FSharp.Core.OptionModule.DefaultValue" ]
            "ParsedText.ofXmlValue", set [ "System.Xml.Linq.XAttribute.get_Value"; "System.Xml.Linq.XElement.get_Value" ]
            "ParsedText.ofUriComponent", set [ "System.Uri.GetComponents" ]
            "ParsedText.ofSseData", set [ "System.Net.ServerSentEvents.SseItem`1.get_Data" ]
            "ParsedText.ofHeaderValue", set [ "System.Net.Http.Headers.HttpHeaders.TryGetValues" ]
            "ParsedText.ofCapturedLine", set [ "ProcCapture.get_Stdout" ]
            "ParsedText.ofSyntaxValueText", set [ "Microsoft.CodeAnalysis.SyntaxToken.get_ValueText"; "Microsoft.CodeAnalysis.ISymbol.get_Name"; "ParsedText.Unsafe.wrap" ]
            "ParsedText.ofMarkdigLiteral", set [ "ParsedText.Unsafe.wrap" ]
            "RuleText.ofSourceLiteral", set [ "System.Text.Json.JsonElement.GetString" ]
            "ParsedText.ofYamlScalar", set [ "YamlDotNet.RepresentationModel.YamlScalarNode.get_Value"; "ParsedText.Unsafe.wrap" ]
            // Goal 0007b: trim one parsed leaf, and hand its realized text to the two reviewed consumers only: the
            // gated parsers (`toParserInput`) and the guard's own message formatting (`display`). `length` is a
            // character count, so it reads the raw value and nothing else.
            "ParsedText.trimmed", set [ "ParsedText.get_Raw" ]
            "ParsedText.toParserInput", set [ "ParsedText.get_Raw" ]
            "ParsedText.display", set [ "ParsedText.get_Raw" ]
            "ParsedText.length", set [ "ParsedText.get_Raw" ]
            // The credential class is a character-class test over the leaf, nothing else.
            "ParsedText.isCredentialBlob",
            set [ "ParsedText.get_Raw"; "System.String.get_Length"
                  "Microsoft.FSharp.Collections.SeqModule.ForAll"; "System.Char.IsAsciiLetterOrDigit" ]
            // The corpus guard's scanner: one character-class split, the declared punctuation trimmed off each
            // piece, emptied pieces dropped, and the pieces handed on as typed leaves.
            "ParsedText.scannedTokens",
            set [ "ParsedText.get_Raw"; "System.String.Split"; "System.String.TrimEnd"
                  "Microsoft.FSharp.Collections.ArrayModule.Map"; "Microsoft.FSharp.Collections.ArrayModule.Filter"
                  "Microsoft.FSharp.Collections.ArrayModule.ToList" ]
            "ParsedText.containsNeedle", set [ "ParsedText.get_Raw"; "System.String.Contains" ]
            "ParsedText.replacedNeedles",
            set [ "ParsedText.get_Raw"; "Microsoft.FSharp.Collections.ListModule.Fold"; "System.String.Replace" ] ]

    let analyzePrimitive context (entry: PrimitiveEntry) (body: FSharpExpr) =
        let fail (expr: FSharpExpr) reason = addFinding context "SCRAPE.primitive-body" expr.Range.StartLine (sprintf "primitive %s: %s" entry.Binding reason)
        let origins = Dictionary<FSharpMemberOrFunctionOrValue, Flow>()
        let locals = Dictionary<FSharpMemberOrFunctionOrValue, FSharpExpr>()
        let ruleOperands = HashSet<FSharpMemberOrFunctionOrValue>()
        let rec definition (expression: FSharpExpr) =
            match expression with
            | Value symbol -> match locals.TryGetValue symbol with true, assigned -> definition assigned | _ -> expression
            | _ -> expression
        let rec fromParameter (expression: FSharpExpr) =
            match definition expression with
            | Value symbol -> List.exists symbol.IsEffectivelySameAs context.Parameters
            | AddressOf parameter | Coerce(_, parameter) -> fromParameter parameter
            | _ -> false
        let rec markdigSlice (expression: FSharpExpr) =
            match definition expression with
            | ILFieldGet(Some node, t, "Content") -> typeName t = "Markdig.Syntax.Inlines.LiteralInline" && fromParameter node
            | AddressOf slice | Coerce(_, slice) -> markdigSlice slice
            | _ -> false
        // The two unwraps and the count have no other shape: exactly the raw-value call (the count: its length).
        let rec shape (expression: FSharpExpr) =
            match expression with
            | DebugPoint(_, inner) | Coerce(_, inner) | AddressOf inner -> shape inner
            | _ -> definition expression
        let rec rawValue (expression: FSharpExpr) =
            match shape expression with
            | Call(Some parsed, getter, _, _, getterArgs) ->
                calls getter "Ghcp.Harness.ParsedText" "get_Raw" && fromParameter parsed
                && getterArgs |> List.forall (fun argument -> typeName argument.Type = "Microsoft.FSharp.Core.Unit")
            | _ -> false
        let exactBody =
            match entry.Binding with
            | "ParsedText.toParserInput" | "ParsedText.display" -> rawValue body
            | "ParsedText.length" ->
                match shape body with
                | Call(Some value, getter, _, _, getterArgs) ->
                    calls getter "System.String" "get_Length" && rawValue value
                    && getterArgs |> List.forall (fun argument -> typeName argument.Type = "Microsoft.FSharp.Core.Unit")
                | _ -> false
            | _ -> true
        if not exactBody then
            fail body ("the body must be exactly the raw-value call (the count: its character length) [" + describe (shape body) + "]")

        let markdigToString m = calls m "Markdig.Helpers.StringSlice" "ToString" || calls m "System.Object" "ToString"
        let fromPackageParser (expression: FSharpExpr) =
            match entry.Binding, definition expression with
            | "ParsedText.ofSyntaxValueText", Call(Some node, getter, _, _, []) ->
                fromParameter node && (calls getter "Microsoft.CodeAnalysis.SyntaxToken" "get_ValueText" || calls getter "Microsoft.CodeAnalysis.ISymbol" "get_Name")
            | "ParsedText.ofMarkdigLiteral", Call(Some slice, toString, _, _, []) -> markdigToString toString && markdigSlice slice
            | "ParsedText.ofYamlScalar", Call(Some node, getter, _, _, []) ->
                fromParameter node && calls getter "YamlDotNet.RepresentationModel.YamlScalarNode" "get_Value"
            | _ -> false
        let rec visit (expr: FSharpExpr) : Flow =
            let checkSplit receiver (args: FSharpExpr list) =
                let validOptions tail =
                    match tail with
                    | [] -> true
                    | [options] ->
                        match splitOptions options with Some 0 | Some 1 | Some 3 -> true | _ -> false
                    | _ -> false
                match args with
                | NewArray(_, [item]) :: tail when entry.Binding = "ParsedText.tokens" && receiver
                                                       && isRuleOperand ruleOperands item && validOptions tail -> Pieces
                | _ when entry.Binding = "ParsedText.tokens" && not receiver ->
                    fail expr "tokens must split the typed ParsedText input"
                    Pieces
                // Goal 0007b's single corpus tokenizer: one literal character-class split with empty pieces removed.
                | NewArray(elementType, charItems) :: tail when entry.Binding = "ParsedText.scannedTokens" && receiver
                                                                 && typeName elementType = "System.Char" && not charItems.IsEmpty
                                                                 && (charItems |> List.forall (fun item -> (literalDelimiter item).IsSome))
                                                                 && (match tail with [ options ] -> splitOptions options = Some 1 | _ -> false) -> Pieces
                | NewArray(_, items) :: tail when entry.Kind = "path" && pathSeparators items && validOptions tail -> PathPieces
                | delimiter :: tail when validOptions tail ->
                    let items = match delimiter with NewArray(_, items) -> items | _ -> [delimiter]
                    let literals = List.choose literalDelimiter items
                    let fixedDelimiters =
                        literals.Length = items.Length && not literals.IsEmpty
                        && (literals.Length = 1 || entry.Kind = "exact" || entry.Binding = "ParsedText.ofCapturedLine")
                        && (entry.Delimiters = literals || (entry.Kind = "path" && entry.Delimiters.IsEmpty && literals = ["/"]))
                    if not fixedDelimiters then
                        fail expr "Split must use the fixed delimiters declared in the registry"
                    elif entry.Kind = "exact" then
                        match delimiter with
                        | NewArray(elementType, _ :: _ :: _) when typeName elementType = "System.Char" ->
                            let required = int (StringSplitOptions.RemoveEmptyEntries ||| StringSplitOptions.TrimEntries)
                            match tail with
                            | [options] when splitOptions options = Some required -> ()
                            | _ -> fail expr "multi-delimiter char[] Split requires RemoveEmptyEntries ||| TrimEntries"
                        | _ -> ()
                    Pieces
                | _ ->
                    fail expr "Split count and options must be a permitted constant form"
                    Pieces

            let evaluateCall receiver m types (args: FSharpExpr list) flows =
                let info = memberFacts m
                let owner = info.Owner
                let binding = if info.InHarness then bindingName info else ""
                let core = isFSharpCore m
                let isNamed name = info.IsNamed name
                let hasPiece = List.exists isPiece flows
                let hasPieces = List.exists isPieces flows
                let tracks = hasPiece || hasPieces
                let coreOperator = core && owner = "Microsoft.FSharp.Core.Operators"
                let isArrayOrList = core && (owner = "Microsoft.FSharp.Collections.ArrayModule" || owner = "Microsoft.FSharp.Collections.ListModule")
                let allowedMember = primitiveMembers.TryFind entry.Binding |> Option.exists (fun members ->
                    let identity = if info.InHarness then binding else owner + "." + info.CompiledName
                    members.Contains identity)
                let eq = (coreOperator && (isNamed "op_Equality" || isNamed "op_Inequality"))
                         || (entry.Binding = "SquashTitle.parse" && allowedMember && isNamed "Contains")
                let exact = owner = "System.String" && isNamed "Equals"
                let consumes = owner = "System.IO.Path"
                               || (owner = "System.String" && isNamed "IsNullOrEmpty")
                               || (isNamed "TryParse" && approvedParsers.Contains owner)
                               || (owner = "System.Convert" && isNamed "FromHexString")
                let projection = (core && owner = "Microsoft.FSharp.Core.LanguagePrimitives.IntrinsicFunctions" && isNamed "GetArray")
                                 || (isArrayOrList && (isNamed "Get" || isNamed "TryLast" || isNamed "Head"))
                let transparent = isArrayOrList && (isNamed "ToList" || isNamed "OfArray" || isNamed "Truncate")
                let count = (isNamed "get_Length" && (owner = "System.String" || owner = "System.Array" || owner = "Microsoft.FSharp.Collections.FSharpList`1"))
                            || (isArrayOrList && isNamed "Length")
                let rawParsedInput candidate =
                    match definition candidate with
                    | Call(Some parsed, getter, _, _, getterArgs) ->
                        calls getter "Ghcp.Harness.ParsedText" "get_Raw"
                        && typeExists (fun entity -> entityName entity = "Ghcp.Harness.ParsedText") parsed.Type
                        && (getterArgs |> List.forall (fun arg -> typeName arg.Type = "Microsoft.FSharp.Core.Unit"))
                    | _ -> false
                let assemblyNameInput candidate =
                    entry.Binding = "ParsedText.startsWith"
                    && (match definition candidate with
                        | Call(Some identity, getter, _, _, []) ->
                            calls getter "System.Reflection.AssemblyName" "get_Name" && fromParameter identity
                        | _ -> false)
                let typedLexical =
                    owner = "System.String"
                    && (match args with
                        | [operand; comparison] when isRuleOperand ruleOperands operand ->
                            match entry.Binding with
                            | "ParsedText.startsWith" -> isNamed "StartsWith" && ordinalComparison comparison
                            | "ParsedText.contains" -> isNamed "Contains" && comparisonIs StringComparison.Ordinal comparison
                            | "ParsedText.containsIgnoreCase" -> isNamed "Contains" && comparisonIs StringComparison.OrdinalIgnoreCase comparison
                            | _ -> false
                        | _ -> false)
                    && (receiver |> Option.exists (fun input -> rawParsedInput input || assemblyNameInput input))
                // Goal 0007b's dynamic needles: a substring search of one parsed leaf for one run-time value
                // (the machine name), and the in-leaf substitution the redactor applies before it writes.
                let plainString (expression: FSharpExpr) = typeName (definition expression).Type = "System.String"
                let parsedNeedle =
                    owner = "System.String"
                    && (match entry.Binding, args with
                        | "ParsedText.containsNeedle", [ needle; comparison ] ->
                            isNamed "Contains" && comparisonIs StringComparison.Ordinal comparison
                            && receiver |> Option.exists rawParsedInput && plainString needle
                        | "ParsedText.replacedNeedle", [ search; replacement; comparison ] ->
                            isNamed "Replace" && comparisonIs StringComparison.Ordinal comparison
                            && receiver |> Option.exists rawParsedInput && plainString search && plainString replacement
                        | _ -> false)
                let typedRaw = receiver |> Option.exists rawParsedInput
                let failureFormat = entry.Binding = "LineText.single" && core &&
                                    (owner = "Microsoft.FSharp.Core.PrintfFormat`4" || owner = "Microsoft.FSharp.Core.PrintfFormat`5")
                let numericOperator = coreOperator &&
                                      (isNamed "op_Subtraction" || isNamed "op_GreaterThan" || isNamed "op_GreaterThanOrEqual")
                                      && List.forall (fun (arg: FSharpExpr) -> typeName arg.Type = "System.Int32") args
                let parserDispatch =
                    assemblyNameInput expr
                    || (entry.Binding = "ParsedText.ofMarkdigLiteral" && (owner = "Markdig.Helpers.StringSlice" || owner = "System.Object")
                        && isNamed "ToString" && args.IsEmpty && Option.exists markdigSlice receiver)
                    || (entry.Binding = "ParsedText.ofXmlValue" && core && owner = "Microsoft.FSharp.Core.LanguagePrimitives.IntrinsicFunctions" && isNamed "UnboxFast"
                        && (typeName expr.Type = "System.Xml.Linq.XAttribute" || typeName expr.Type = "System.Xml.Linq.XElement"))
                if binding = "ParsedText.Unsafe.wrap" then
                    if not (allowedMember && (match args with [leaf] -> fromPackageParser leaf | _ -> false)) then
                        fail expr "parser bridge input must come from the declared parser-node parameter"
                    Independent
                elif typedLexical || parsedNeedle then Independent
                elif owner = "System.String" && isNamed "Trim" && args.IsEmpty && entry.Binding = "ParsedText.trimmed" then Independent
                elif owner = "System.String" && isNamed "Split" then
                    if tracks then fail expr "a split piece cannot be split again"
                    checkSplit typedRaw args
                elif owner = "System.String" && isNamed "Join" then
                    match args, flows with
                    | separator :: _, [Independent; PathPieces] when entry.Kind = "path" && literalDelimiter separator = Some "/" -> Independent
                    | _ when entry.Binding = "ParsedText.ofHeaderValue" && not tracks -> Independent
                    | _ -> fail expr "Join is allowed only for path separator conversion"; Independent
                elif owner = "System.String" && (isNamed "Concat" || isNamed "Format") then
                    fail expr "primitive bodies may not assemble a new string from pieces"
                    Independent
                elif exact then
                    let isString (arg: FSharpExpr) = typeName arg.Type = "System.String"
                    let validInput = receiver |> Option.forall isString
                    match args with
                    | [a] when not hasPieces && validInput && receiver.IsSome && isString a -> Independent
                    | [a; comparison] when not hasPieces && validInput && receiver.IsSome && isString a && ordinalComparison comparison -> Independent
                    | [a; b] when not hasPieces && receiver.IsNone && isString a && isString b -> Independent
                    | [a; b; comparison] when not hasPieces && receiver.IsNone && isString a && isString b && ordinalComparison comparison -> Independent
                    | _ -> fail expr "String.Equals requires whole strings and ordinal comparison"; Independent
                elif tracks then
                    if (eq || consumes) && not hasPieces then Independent
                    elif count && hasPieces && not hasPiece then Independent
                    elif transparent && hasPieces && not hasPiece then flows |> List.find isPieces
                    elif projection && hasPieces && not hasPiece then Piece
                    elif isArrayOrList && isNamed "Map" && hasPieces && not hasPiece &&
                         (entry.Binding = "ParsedText.tokens" || entry.Binding = "ParsedText.ofCapturedLine"
                          || entry.Binding = "GitZ.records" || entry.Binding = "ParsedText.scannedTokens") then
                        let target = if entry.Binding = "GitZ.records" then "RepoPath.wrap" else "ParsedText"
                        let rec validMapper (f: FSharpExpr) =
                            match definition f with
                            | Lambda(_, inner) | TypeLambda(_, inner) -> validMapper inner
                            | NewUnionCase(t, _, [Value _]) -> target = "ParsedText" && typeName t = "Ghcp.Harness.ParsedText"
                            // The corpus tokenizer trims the declared trailing punctuation off each piece before wrapping.
                            | NewUnionCase(t, _, [ Call(Some(Value _), trim, _, _, trimArgs) ]) ->
                                entry.Binding = "ParsedText.scannedTokens"
                                && typeName t = "Ghcp.Harness.ParsedText"
                                && calls trim "System.String" "TrimEnd"
                                && not trimArgs.IsEmpty
                                // The declared punctuation arrives either as the params array or spread.
                                && (trimArgs
                                    |> List.forall (fun item ->
                                        match item with
                                        | NewArray(_, items) -> not items.IsEmpty && (items |> List.forall (fun piece -> (literalDelimiter piece).IsSome))
                                        | piece -> (literalDelimiter piece).IsSome))
                            | Call(None, factory, _, _, [Value _]) | Value factory ->
                                let info = memberFacts factory
                                info.InHarness && bindingName info = target
                            | _ -> false
                        if List.tryHead args |> Option.exists validMapper then Independent
                        else fail expr "split pieces may only be wrapped without interpretation"; Independent
                    elif isArrayOrList && isNamed "Filter" && hasPieces && not hasPiece
                         && entry.Binding = "ParsedText.scannedTokens" then
                        // Emptied pieces are dropped with a length test on the wrapped piece, nothing else.
                        let rec validPredicate (f: FSharpExpr) =
                            match definition f with
                            | Lambda(_, inner) | TypeLambda(_, inner) -> validPredicate inner
                            | Call(None, m, _, _, _) -> m.Assembly.SimpleName = "FSharp.Core" && named m "op_Inequality"
                            | _ -> false
                        if List.tryHead args |> Option.exists validPredicate then Pieces
                        else fail expr "split pieces may only be dropped by an emptiness test"; Pieces
                    else
                        fail expr (sprintf "split piece passed to unsupported operation %s" (if info.InHarness then binding else bindingName info))
                        Independent
                else
                    let typedAccessor = binding = "ParsedText.get_Raw"
                                        && (entry.Binding = "ParsedText.equals" || entry.Binding = "ParsedText.startsWith"
                                            || entry.Binding = "ParsedText.contains" || entry.Binding = "ParsedText.containsIgnoreCase"
                                            || entry.Binding = "ParsedText.tokens" || entry.Binding = "ParsedText.replacedNeedles"
                                            || entry.Binding = "ParsedText.scannedTokens")
                    // The corpus redactor applies its whole substitution table in one reviewed fold, so no
                    // substituted leaf ever re-enters a primitive.
                    let replacedNeedles =
                        entry.Binding = "ParsedText.replacedNeedles" && core
                        && owner = "Microsoft.FSharp.Collections.ListModule" && isNamed "Fold"
                        && (match List.tryHead args with
                            | Some folder ->
                                let rec validFolder f =
                                    match definition f with
                                    | Lambda(_, inner) | TypeLambda(_, inner) -> validFolder inner
                                    | Call(Some _, replace, _, _, [ _; _; comparison ]) ->
                                        calls replace "System.String" "Replace" && ordinalComparison comparison
                                    | _ -> false
                                validFolder folder
                            | None -> false)
                    let wholeTruncate = entry.Binding = "Display.truncate" && isArrayOrList && isNamed "Truncate"
                    let typedListConversion = transparent && isNamed "ToList"
                                              && (entry.Binding = "ParsedText.tokens" || entry.Binding = "ParsedText.ofCapturedLine"
                                                  || entry.Binding = "ParsedText.scannedTokens" || entry.Binding = "GitZ.records")
                    if not (eq || consumes || count || allowedMember || typedAccessor || replacedNeedles || wholeTruncate || typedListConversion || failureFormat || numericOperator || parserDispatch
                            || (coreOperator && (isNamed "Not" || isNamed "op_BitwiseOr"))) then
                        let operation = classifyBanned info receiver types args |> Option.defaultWith (fun () -> owner + "." + info.CompiledName)
                        fail expr ("body uses unsupported API " + operation)
                    Independent

            let bind variable assigned next =
                origins.[variable] <- visit assigned
                locals.[variable] <- assigned
                if isRuleOperand ruleOperands assigned then ruleOperands.Add variable |> ignore
                let output = next ()
                origins.Remove variable |> ignore
                locals.Remove variable |> ignore
                ruleOperands.Remove variable |> ignore
                output

            let rec passFunction (argument: Flow) fn =
                match definition fn with
                | Let((variable, assigned, _), inner) -> bind variable assigned (fun () -> passFunction argument inner)
                | Lambda(parameter, inner) ->
                    origins.[parameter] <- argument
                    let result = visit inner
                    origins.Remove parameter |> ignore
                    result
                | _ ->
                    if argument <> Independent then fail expr "split value flows into an unverified function"
                    visit fn

            match expr with
            | Value v when not v.IsModuleValueOrMember -> match origins.TryGetValue v with true, flow -> flow | _ -> Independent
            | Let((v, assigned, _), result) -> bind v assigned (fun () -> visit result)
            | Sequential(first, last) -> visit first |> ignore; visit last
            | IfThenElse(condition, yes, no) ->
                visit condition |> ignore
                let a, b = visit yes, visit no
                if a = Independent then b elif b = Independent || a = b then a else Pieces
            | Coerce(_, inner) | DebugPoint(_, inner) | AddressOf inner -> visit inner
            | Call(None, m, _, _, [arg; func]) when m.Assembly.SimpleName = "FSharp.Core" && named m "op_PipeRight" -> passFunction (visit arg) func
            | Call(None, m, _, _, [func; arg]) when m.Assembly.SimpleName = "FSharp.Core" && named m "op_PipeLeft" -> passFunction (visit arg) func
            | Application(fn, _, [arg]) -> passFunction (visit arg) fn
            | NewUnionCase(t, _, [piece]) when entry.Binding = "SquashTitle.parse" && typeName t = "Microsoft.FSharp.Core.FSharpOption`1" -> visit piece
            | NewUnionCase(t, _, [leaf]) when entry.Binding = "RuleText.ofSourceLiteral" && typeName t = "Ghcp.Harness.RuleText" ->
                match definition leaf with
                | Call(Some node, getter, _, _, []) when fromParameter node && calls getter "System.Text.Json.JsonElement" "GetString" -> Independent
                | _ -> fail expr "rule text must come from the declared JSON string parameter"; Independent
            | Const((:? string as value), _) when entry.Kind = "producer" && value <> ""
                                                  && not (List.contains value entry.Delimiters)
                                                  && (entry.Binding <> "ParsedText.ofHeaderValue" || value <> ", ") ->
                fail expr "a producer may not introduce literal parser text"
                Independent
            | _ ->
                match callShape expr with
                | Some(receiver, m, types, args) ->
                    let inputs = List.map visit args
                    let flows = match receiver with Some r -> visit r :: inputs | None -> inputs
                    evaluateCall receiver m types args flows
                | _ ->
                    let derived = expr.ImmediateSubExpressions |> List.map visit
                    if derived |> List.exists ((<>) Independent) then
                        fail expr "split result escapes a checked consumption form"
                    match expr with
                    | ILFieldGet _ when entry.Binding = "ParsedText.ofMarkdigLiteral" && markdigSlice expr -> ()
                    | Const _ | NewArray _ | Lambda _ | TypeLambda _ | DecisionTree _ | DecisionTreeSuccess _
                    | UnionCaseTest _ | UnionCaseGet _ | TypeTest _ | FSharpFieldGet _ | TupleGet _ | NewTuple _ -> ()
                    | NewUnionCase(t, _, _) when typeName t = "Ghcp.Harness.ParsedText" || typeName t = "Ghcp.Harness.RuleText"
                                                 || typeName t = "Ghcp.Harness.SecretValue" || typeName t = "Microsoft.FSharp.Core.FSharpOption`1" -> ()
                    | ILFieldGet(None, t, _) when typeName t = "System.StringComparison" || typeName t = "System.StringSplitOptions"
                                                 || typeName t = "System.UriFormat" || typeName t = "System.IO.Path" -> ()
                    | DefaultValue _ when entry.Binding = "ParsedText.ofHeaderValue" -> ()
                    | _ -> fail expr "unsupported typed expression in primitive body"
                    Independent

        let result = visit body
        if result = Piece && entry.Binding <> "GoalStatus.firstWord" && entry.Binding <> "SquashTitle.parse" && entry.Binding <> "EvidenceLifecycle.stemId" then
            fail body "body returns an uninterpreted split piece instead of performing its declared operation"
        elif isPieces result && not (Set.contains entry.Binding (set ["PathText.segments"; "MsBuildList.items"; "HarnessList.read"; "Identifier.words"; "Cli.splitList"; "ParsedText.scannedTokens"])) then
            fail body "body returns a raw split array outside an approved list primitive"
