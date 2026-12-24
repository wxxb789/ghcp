namespace Ghcp.Harness

open System
open System.Collections.Generic
open FSharp.Compiler.Symbols
open FSharp.Compiler.Symbols.FSharpExprPatterns
open FSharp.Compiler.Text
open ScrapeModel

module ScrapeBody =
    let private callShape (expr: FSharpExpr) =
        match expr with
        | Call(receiver, m, declaringTypes, methodTypes, args)
        | CallWithWitnesses(receiver, m, declaringTypes, methodTypes, _, args) -> Some(receiver, m, declaringTypes @ methodTypes, args)
        | NewObject(m, types, args) -> Some(None, m, types, args)
        | Value m when m.IsModuleValueOrMember -> Some(None, m, [], [])
        | _ -> None

    let private named (memberInfo: FSharpMemberOrFunctionOrValue) (name: string) =
        memberInfo.CompiledName = name || memberInfo.LogicalName = name

    let private calls m owner name = memberOwner m = owner && named m name

    let private callerIdentity path (value: MemberFacts) =
        match value.DeclaringEntity with
        | Some entity ->
            let owner = entity.AccessPath + "." + entity.DisplayName
            // Extensions have a declaring module as well as an apparent target type.
            let scope = if value.Symbol.IsExtensionMember then owner + "::" + typeName value.Symbol.ApparentEnclosingType else owner
            path + ":" + scope + "." + value.LogicalName
        | None -> ""

    let private pathSeparators items =
        match items with
        | [first; second] ->
            match first, second with
            | Call(None, a, _, _, []), Call(None, b, _, _, []) ->
                calls a "System.IO.Path" "get_DirectorySeparatorChar" && calls b "System.IO.Path" "get_AltDirectorySeparatorChar"
            | ILFieldGet(None, a, "DirectorySeparatorChar"), ILFieldGet(None, b, "AltDirectorySeparatorChar") ->
                typeName a = "System.IO.Path" && typeName b = "System.IO.Path"
            | _ -> false
        | _ -> false

    let private literalDelimiter expr =
        match expr with
        | Const((:? char as value), _) -> Some(string value)
        | _ -> tryConstString expr

    let rec private splitOptions (expr: FSharpExpr) =
        match expr with
        | Const((:? int as value), t) when typeName t = "System.StringSplitOptions" -> Some value
        | ILFieldGet(None, t, field) when typeName t = "System.StringSplitOptions" ->
            match field with "None" -> Some 0 | "RemoveEmptyEntries" -> Some 1 | "TrimEntries" -> Some 2 | _ -> None
        | Call(None, m, _, _, [left; right]) when m.Assembly.SimpleName = "FSharp.Core" && named m "op_BitwiseOr" ->
            match splitOptions left, splitOptions right with Some a, Some b -> Some(a ||| b) | _ -> None
        | _ -> None

    let private isRuleOperand (values: HashSet<FSharpMemberOrFunctionOrValue>) expr =
        match expr with
        | UnionCaseGet(_, t, _, _) -> typeName t = "Ghcp.Harness.RuleText" || typeName t = "Ghcp.Harness.SecretValue"
        | Value m -> values.Contains m
        | _ -> false

    let private comparisonIs (expected: StringComparison) expr =
        match expr with
        | Const((:? int as comparison), t) -> typeName t = "System.StringComparison" && comparison = int expected
        | ILFieldGet(None, t, field) -> typeName t = "System.StringComparison" && field = string expected
        | _ -> false

    let private ordinalComparison expr =
        comparisonIs StringComparison.Ordinal expr || comparisonIs StringComparison.OrdinalIgnoreCase expr

    type private Flow = Independent | Piece | Pieces | PathPieces

    let private isPiece = function Piece -> true | _ -> false
    let private isPieces = function Pieces | PathPieces -> true | _ -> false

    let private approvedParsers =
        set [ "System.Version"; "System.Int32"; "System.Int64"; "System.Guid"; "System.Double"
              "System.DateTimeOffset"; "System.Reflection.Metadata.TypeName" ]

    let private primitiveMembers =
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
            // Goal 0007b: trim one parsed leaf, and split a parsed leaf on a rule-table operand for the corpus
            // guard's host and SCP token scanners, which hand each slice to Uri/MailAddress.
            "ParsedText.trimmed", set [ "Ghcp.Harness.ParsedText.get_Raw" ]
            "ParsedText.parts", set [ "Ghcp.Harness.ParsedText.get_Raw" ] ]

    let private analyzePrimitive context (entry: PrimitiveEntry) (body: FSharpExpr) =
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
                | NewArray(_, [item]) :: tail when entry.Binding = "ParsedText.parts" && receiver
                                                       && isRuleOperand ruleOperands item && validOptions tail -> Pieces
                | _ when entry.Binding = "ParsedText.tokens" && not receiver ->
                    fail expr "tokens must split the typed ParsedText input"
                    Pieces
                | _ when entry.Binding = "ParsedText.parts" && not receiver ->
                    fail expr "parts must split the typed ParsedText input"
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
                                && (trimArgs |> List.forall (fun item -> (literalDelimiter item).IsSome))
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
                                            || entry.Binding = "ParsedText.tokens" || entry.Binding = "ParsedText.replacedNeedles")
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
                                              && (entry.Binding = "ParsedText.tokens" || entry.Binding = "ParsedText.ofCapturedLine" || entry.Binding = "GitZ.records")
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
        elif isPieces result && not (Set.contains entry.Binding (set ["PathText.segments"; "MsBuildList.items"; "HarnessList.read"; "Identifier.words"; "Cli.splitList"; "ParsedText.parts"; "ParsedText.scannedTokens"])) then
            fail body "body returns a raw split array outside an approved list primitive"

    // `gh` runs the artifact listing of Goal 0007b's capture run; `claude` is the pinned CLI the capture driver
    // launches headless inside the sandbox.
    let private executables = set [ "dotnet"; "git"; "gitleaks"; "ast-grep"; "ghcp"; "ghcp.exe"; "Ghcp.CodecTests"; "Ghcp.CodecTests.exe"; "gh"; "claude" ]

    let private gitForwarders =
        Map.ofList [ "Repo.gitLines", ".harness/Repo.fs"
                     "EvidenceLifecycle.gitCaptureCached", ".harness/EvidenceLifecycle.fs"
                     "EvidenceLifecycle.gitRaw", ".harness/EvidenceLifecycle.fs"
                     "SelfTest.runGit", ".harness/SelfTest.fs"; "SelfTestEvidence.git", ".harness/SelfTestEvidence.fs" ]

    type private CommandArgument = Literal of string | Operand | UnresolvedTail

    let private argumentVectors lookup args =
        let argument (expr: FSharpExpr) =
            match lookup expr |> tryConstString with Some literal -> Literal literal | None -> Operand

        let rec vectors (expr: FSharpExpr) =
            match lookup expr with
            | NewUnionCase(t, _, []) when typeName t = "Microsoft.FSharp.Collections.FSharpList`1" -> [[]]
            | NewUnionCase(t, _, [head; tail]) when typeName t = "Microsoft.FSharp.Collections.FSharpList`1" ->
                vectors tail |> List.map (fun rest -> argument head :: rest)
            | IfThenElse(_, yes, no) -> vectors yes @ vectors no
            | Call(None, m, _, _, [left; right]) when m.Assembly.SimpleName = "FSharp.Core" && named m "op_Append" ->
                [ for prefix in vectors left do for suffix in vectors right do yield prefix @ suffix ]
            | _ -> [[UnresolvedTail]]

        vectors args

    let private oracleFile = ".harness/OracleRegen.fs"
    let private oracleBunForwarder = "OracleRegen.runGenerator"

    let private oracleScripts =
        set [ "generate-synthetic-corpus.ts"; "generate-js-json.ts"; "generate-request.ts"; "generate-response.ts"
              "generate-s5.ts"; "generate-selection.ts"; "parse-aot-rows.ts"; "parse-matrix-rows.ts"
              "parse-mutation-plan.ts"; "check-generators.ts" ]

    let private safeBunArgs lookup args =
        argumentVectors lookup args
        |> List.forall (function
            | [Literal script] ->
                let file = IO.Path.GetFileName script
                script = "docs/evidence/0007a-canonical-ir-chat-translation/probes/" + file && oracleScripts.Contains file
            | _ -> false)

    let private safeGitArgs lookup context args =
        let evidencePaths = context.FilePath = ".harness/EvidenceClauses.fs"
        let fixtureGit = context.FilePath = ".harness/SelfTest.fs" || context.FilePath = ".harness/SelfTestEvidence.fs"
                         || (evidencePaths && context.CurrentBinding = "EvidenceClauses.pathProof")
        let timeoutBaseline binding = context.FilePath = ".harness/SourceLiteralGuard.fs" && context.CurrentBinding = binding
        let operand = function UnresolvedTail -> false | _ -> true
        let approved = function
            | [Literal "ls-files"; Literal "-z"]
            | [Literal "ls-files"; Literal "-z"; Literal "--cached"; Literal "--others"; Literal "--exclude-standard"]
            | [Literal "rev-parse"; Literal "HEAD"]
            | [Literal "rev-parse"; Literal "--short"; Literal "HEAD"]
            | [Literal "rev-parse"; Literal "--show-toplevel"]
            | [Literal "status"; Literal "--porcelain"; Literal "--untracked-files=no"] -> true
            | [Literal "status"; Literal "--porcelain"; Literal "-z"] ->
                context.FilePath = ".harness/OracleRegen.fs" && context.CurrentBinding = "OracleRegen.isClean"
            | [Literal "check-ignore"; Literal "--quiet"; Literal "--"; path] -> operand path
            | [Literal "rev-parse"; Literal "--verify"; Literal "--end-of-options"; rev]
            | [Literal "merge-base"; Literal "--end-of-options"; Literal "HEAD"; rev]
            | [Literal "merge-base"; Literal "--is-ancestor"; Literal "--end-of-options"; rev; Literal "HEAD"]
            | [Literal "show"; Literal "--end-of-options"; rev]
            | [Literal "cat-file"; Literal "-e"; Literal "--end-of-options"; rev] -> operand rev
            | [Literal "blame"; Literal "--porcelain"; Literal "-L"; Operand; rev; Literal "--"; path] -> operand rev && operand path
            | [Literal "log"; Literal "--first-parent"; Literal "--format=%s"; Literal "--end-of-options"; rev]
            | [Literal "log"; Literal "--first-parent"; Literal "-z"; Literal "--format=%s"; Literal "--end-of-options"; rev] -> operand rev
            | [Literal "ls-tree"; Literal "-r"; Literal "-z"; Literal "--name-only"; Literal "--end-of-options"; rev] -> operand rev
            | [Literal "log"; Literal "--full-history"; Literal "--topo-order"; Literal "--reverse"; Literal "--diff-filter=A"
               Literal "--format=%H"; Literal "-z"; Literal "HEAD"; Literal "--"; Literal "docs/evidence/0007a-canonical-ir-chat-translation/test-timeout-baseline.json"] ->
                timeoutBaseline "SourceLiteralGuard.baselineAdditions"
            | [Literal "worktree"; Literal "add"; Literal "--detach"; tree; Literal "a2763737eb3eae0fd5d37dea5a2f3daf9fe44102"]
            | [Literal "worktree"; Literal "remove"; Literal "--force"; tree] -> timeoutBaseline "SourceLiteralGuard.withBootstrap" && operand tree
            | [Literal "diff"; Literal "--quiet"; Literal "--no-renames"; Literal "--ignore-submodules=none"; Literal "--end-of-options"
               commit; head; Literal "--"; Literal "."; Literal ":(top,exclude,glob)goals/0007a-canonical-ir-chat-translation.m[d]"
               Literal ":(top,exclude,glob)docs/design.m[d]"; Literal ":(top,exclude,glob).harness/evidence-frozen.tx[t]"
               Literal ":(top,exclude,glob)docs/evidence/**"] -> evidencePaths && context.CurrentBinding = "EvidenceClauses.requireEvidencePaths" && operand commit && operand head
            | [Literal "init"; Literal "-q"; Literal "-b"; Literal "main"]
            | [Literal "add"; Literal "-A"]
            | [Literal "switch"; Literal "--orphan"; Literal "unrelated"]
            | [Literal "branch"; Literal "-M"; Literal "trunk"] -> fixtureGit
            | [Literal "reset"; Literal "--soft"; revision]
            | [Literal "update-ref"; Literal "refs/remotes/origin/main"; revision] -> fixtureGit && operand revision
            | [Literal "-c"; Literal "user.name=fixture"; Literal "-c"; Literal "user.email=fixture@example.invalid"; Literal "commit"; Literal "-qm"; message]
            | [Literal "-c"; Literal "user.name=fixture"; Literal "-c"; Literal "user.email=fixture@example.invalid"; Literal "commit"; Literal "-q"; Literal "-m"; message] -> fixtureGit && operand message
            // Goal 0007b's capture driver builds its synthetic scratch repository with fixed vectors only.
            | [Literal "init"; Literal "-q"]
            | [Literal "config"; Literal "user.name"; Literal "user"]
            | [Literal "config"; Literal "user.email"; Literal "user@example.invalid"]
            | [Literal "add"; Literal "--all"]
            | [Literal "commit"; Literal "-q"; Literal "--allow-empty"; Literal "-m"; Literal "scratch"]
            | [Literal "rev-list"; Literal "--all"] -> context.FilePath = ".harness/CorpusCapturePrompts.fs"
            | _ -> false
        argumentVectors lookup args |> List.forall approved

    // Process resolution follows only immutable aliases; byte flow also tracks mutable let initializers.
    type private BodyLocals = Dictionary<FSharpMemberOrFunctionOrValue, struct (FSharpExpr voption * (string * range) list)>

    let rec private lookupLocal (locals: BodyLocals) (expr: FSharpExpr) =
        match expr with
        | Value v ->
            match locals.TryGetValue v with
            | true, struct (ValueSome assigned, _) -> lookupLocal locals assigned
            | _ -> expr
        | _ -> expr

    let private checkProcess context locals (m: MemberFacts) binding args (at: range) =
        let inProcFile = context.FilePath = ".harness/Proc.fs"
        let index =
            if not inProcFile && m.Owner = "Ghcp.Harness.Proc" && m.InHarness then
                match m.LogicalName with
                | "runCaptureIn" | "runStreaming" -> ValueSome 1
                | "runCaptureInEnv" -> ValueSome 2
                | "runCapture" | "startBackgroundObserved" | "startBackground" | "startBackgroundLogged" | "startReady" -> ValueSome 3
                | "tryRunCaptureBounded" | "runCaptureBounded" | "tryRunCaptureBoundedWithStdin" -> ValueSome 4
                | _ -> ValueNone
            else ValueNone
        let lookup = lookupLocal locals
        let forwardsArgument expression =
            match lookup expression, List.tryLast context.Parameters with
            | Value value, Some parameter -> value.IsEffectivelySameAs parameter
            | _ -> false
        let checkGit argumentIndex allowForward =
            let forwarded = allowForward && gitForwarders.TryFind context.CurrentBinding = Some context.FilePath
            let allowed =
                List.tryItem argumentIndex args
                |> Option.exists (fun expression -> (forwarded && forwardsArgument expression) || safeGitArgs lookup context expression)
            if not allowed then reportUse context "SCRAPE.process" at
        match index with
        | ValueSome i ->
            let isPublishedExecutable factory =
                let info = memberFacts factory
                info.Owner = "Ghcp.Harness.Proc" && info.InHarness && info.IsNamed "publishedExecutable"
            match List.tryItem i args with
            | Some(Call(None, factory, _, _, [_; _])) when isPublishedExecutable factory -> ()
            | Some expression ->
                match tryConstString (lookupLocal locals expression) with
                | Some "git" -> checkGit (i + 1) true
                | Some "bun" when m.IsNamed "runCapture" && context.FilePath = oracleFile && context.CurrentBinding = oracleBunForwarder
                                  && (List.tryItem (i + 1) args |> Option.exists forwardsArgument) -> ()
                | Some exe when executables.Contains exe -> ()
                | _ -> reportUse context "SCRAPE.process" at
            | None -> reportUse context "SCRAPE.process" at
        | ValueNone when m.Owner = "Ghcp.Harness.OracleRegen" && m.InHarness && binding = oracleBunForwarder ->
            if context.FilePath <> oracleFile || context.CurrentBinding <> "OracleRegen.regenerate"
               || not (List.tryItem 2 args |> Option.exists (safeBunArgs lookup)) then
                reportUse context "SCRAPE.process" at
        | ValueNone when m.InHarness && gitForwarders.ContainsKey binding -> checkGit 1 false
        | ValueNone when not inProcFile
                         && ((m.Owner = "System.Diagnostics.Process" && m.IsNamed "Start")
                             || (m.Owner = "System.Diagnostics.ProcessStartInfo" && (m.IsNamed ".ctor" || m.IsNamed "set_FileName"))) ->
            addFinding context "SCRAPE.process" at.StartLine "child processes must be launched through Proc"
        | ValueNone -> ()

    let private wrapperConstructors =
        Map.ofList [ "Ghcp.Harness.ProcCapture", ".harness/ParsedText.fs:Ghcp.Harness.ProcCapture.create"
                     "Ghcp.Harness.GitZOutput", ".harness/ParsedText.fs:Ghcp.Harness.GitZOutput.fromCapture"
                     "Ghcp.Harness.RepoPath", ".harness/ParsedText.fs:Ghcp.Harness.RepoPath.wrap"
                     "Ghcp.Harness.HarnessListFile", ".harness/ParsedText.fs:Ghcp.Harness.HarnessListFile.wrap" ]

    let private wrapperFactories =
        Map.ofList [
            "ProcCapture.create",
                set [ ".harness/Proc.fs:Ghcp.Harness.Proc.tryRunCaptureBounded"
                      ".harness/Proc.fs:Ghcp.Harness.Proc.tryRunCaptureBoundedWithStdin"
                      ".harness/DotNet.fs:Ghcp.Harness.DotNet.rejected"
                      ".harness/RestoreSdkWorker.fs:Ghcp.Harness.RestoreSdkWorker.run"
                      ".harness/SelfTestMore.fs:Ghcp.Harness.SelfTestMore.lineCase"
                      ".harness/SelfTestScrape.fs:Ghcp.Harness.SelfTestScrape.gitZCase" ]
            "GitZOutput.fromCapture",
                set [ ".harness/AnalyzerHost.fs:Ghcp.Harness.AnalyzerHost.readBase"
                      ".harness/EvidenceLifecycle.fs:Ghcp.Harness.EvidenceLifecycle.mergedGoalStemsAt"
                      ".harness/SourceLiteralGuard.fs:Ghcp.Harness.SourceLiteralGuard.baselineAdditions"
                      ".harness/SelfTestScrape.fs:Ghcp.Harness.SelfTestScrape.gitZCase" ]
            "RepoPath.wrap",
                set [ ".harness/GitZ.fs:Ghcp.Harness.GitZ.records"
                      ".harness/Repo.fs:Ghcp.Harness.Repo.enumeratePaths"
                      ".harness/AnalyzerHostSupport.fs:Ghcp.Harness.AnalyzerHostSupport.relativePath"
                      ".harness/AnalyzerHostSupport.fs:Ghcp.Harness.AnalyzerHostSupport.segments"
                      ".harness/AnalyzerHostSupport.fs:Ghcp.Harness.AnalyzerHostSupport.readInputs"
                      ".harness/AnalyzerHostSupport.fs:Ghcp.Harness.AnalyzerHostSupport.captureGeneratedInputs"
                      ".harness/DependencyGuard.fs:Ghcp.Harness.DependencyGuard.binaryFindings"
                      ".harness/EgressGuard.fs:Ghcp.Harness.EgressGuard.scanMatrix"
                      ".harness/LockfileGuard.fs:Ghcp.Harness.LockfileGuard.isDirectoryApplyingToCodec"
                      ".harness/RestorePolicy.fs:Ghcp.Harness.RestorePolicy.under"
                      ".harness/RestorePolicy.fs:Ghcp.Harness.RestorePolicy.relative"
                      ".harness/analyzers/ScrapeRules.fs:Ghcp.Harness.ScrapeRules.parseFile"
                      ".harness/analyzers/ScrapeRules.fs:Ghcp.Harness.ScrapeRules.filesAndUses"
                      // Goal 0007b's corpus guard and manifest resolve corpus paths from parsed leaves.
                      ".harness/CorpusGuardModel.fs:Ghcp.Harness.CorpusGuardModel.relative"
                      ".harness/CorpusManifest.fs:Ghcp.Harness.CorpusManifest.run"
                      ".harness/SelfTestMore.fs:Ghcp.Harness.SelfTestMore.cases" ]
            "HarnessListFile.wrap", Set.singleton ".harness/HarnessList.fs:Ghcp.Harness.HarnessList.file"
            "HarnessList.file",
                set [ ".harness/HarnessCompile.fs:Ghcp.Harness.HarnessCompile.pinVersion"
                      ".harness/EvidenceLifecycle.fs:Ghcp.Harness.EvidenceLifecycle.headFrozenStems"
                      ".harness/analyzers/ScrapeChecks.fs:Ghcp.Harness.ScrapeChecks.checkListFormat" ] ]

    let private producerNodeTypes =
        set [ "System.Text.Json.JsonElement"; "System.Text.Json.JsonProperty"
              "System.Xml.Linq.XAttribute"; "System.Xml.Linq.XElement"; "Microsoft.CodeAnalysis.SyntaxToken"
              "Markdig.Syntax.Inlines.LiteralInline"; "System.Net.ServerSentEvents.SseItem`1" ]

    let private syntaxParsers =
        set [ "ParseToken"; "ParseTokens"; "ParseExpression"; "ParseStatement"; "ParseName"; "ParseTypeName"
              "ParseCompilationUnit"; "ParseLeadingTrivia"; "ParseTrailingTrivia" ]

    let private checkProvenance context caller binding (at: range) (m: MemberFacts) memberTypes =
        let privateText =
            match binding with "ParsedText.get_Raw" | "ParsedText.get_Text" | "RuleText.value" | "SecretValue.value" -> true | _ -> false
        // Reflection construction cannot promise that a Type/MemberInfo obtained elsewhere is not a private leaf.
        let reflectionConstruction =
            match m.Owner with
            | "System.Activator" -> m.IsNamed "CreateInstance" || m.IsNamed "CreateInstanceFrom"
            | "System.Type" -> m.IsNamed "GetConstructor" || m.IsNamed "GetConstructors" || m.IsNamed "InvokeMember"
            | "System.Reflection.ConstructorInfo" | "System.Reflection.MethodInfo" | "System.Reflection.MethodBase" -> m.IsNamed "Invoke"
            | "System.Reflection.FieldInfo" -> m.IsNamed "SetValue"
            | "System.Runtime.CompilerServices.RuntimeHelpers" | "System.Runtime.Serialization.FormatterServices" -> m.IsNamed "GetUninitializedObject"
            | "Microsoft.FSharp.Reflection.FSharpValue" ->
                m.IsNamed "MakeUnion" || m.IsNamed "MakeRecord" || m.IsNamed "PreComputeUnionConstructor" || m.IsNamed "PreComputeRecordConstructor"
            | "System.Runtime.CompilerServices.Unsafe" ->
                memberTypes |> List.exists (typeExists (fun entity -> primitiveTypes.Contains(entityName entity)))
            | _ -> false
        let manufacture =
            (m.IsNamed ".ctor" && producerNodeTypes.Contains m.Owner)
            || (match m.Owner with
                | "System.Text.Json.JsonSerializer" -> m.IsNamed "SerializeToElement" || m.IsNamed "SerializeToDocument"
                | "Markdig.Syntax.Inlines.LiteralInline" -> m.IsNamed "set_Content"
                | "System.Xml.Linq.XAttribute" -> m.IsNamed "set_Value"
                | "System.Xml.Linq.XElement" ->
                    m.IsNamed "set_Value" || m.IsNamed "SetValue" || m.IsNamed "SetAttributeValue" || m.IsNamed "SetElementValue" || m.IsNamed "ReplaceNodes"
                | "Microsoft.CodeAnalysis.CSharp.SyntaxFactory" -> not (syntaxParsers.Contains m.LogicalName || m.IsNamed "AreEquivalent")
                | "Microsoft.CodeAnalysis.SyntaxToken" -> m.IsNamed "WithLeadingTrivia" || m.IsNamed "WithTrailingTrivia" || m.IsNamed "WithAdditionalAnnotations"
                | _ -> false)
        let unapprovedWrapper =
            (m.IsNamed ".ctor" && (wrapperConstructors.TryFind m.Owner |> Option.exists ((<>) caller)))
            || (m.InHarness && (wrapperFactories.TryFind binding |> Option.exists (fun callers -> not (callers.Contains caller))))
        if (privateText && context.FilePath <> ".harness/ParsedText.fs") || reflectionConstruction || manufacture || unapprovedWrapper then
            let operation = if m.InHarness then binding else bindingName m
            addFinding context "SCRAPE.use" at.StartLine (sprintf "unapproved parsed text provenance operation %s" operation)

    let private inspectRegexType context (t: FSharpType) at =
        if typeExists regexEntity t then reportUse context "System.Text.RegularExpressions" at

    let private byteSource (m: MemberFacts) =
        if m.Owner = "System.IO.File" && (m.IsNamed "ReadAllBytes" || m.IsNamed "ReadAllBytesAsync") then
            Some("System.IO.File." + m.CompiledName)
        elif m.IsNamed "GetBytes" && declaredOnOrDerivedFrom "System.Text.Encoding" m then
            Some "System.Text.Encoding.GetBytes"
        else None

    let private byteSink = function
        | Some ("System.MemoryExtensions" | "FSharp.Core.collection" | "System.Array.GetValue" | "System.Array.IndexOf" | "System.Array.LastIndexOf") -> true
        | _ -> false

    let private permittedMint context caller (typeIdentity: string) =
        match wrapperConstructors.TryFind typeIdentity with
        | Some producer -> caller = producer
        | None when context.FilePath = ".harness/ParsedText.fs" ->
            match typeIdentity, context.CurrentBinding with
            | "Ghcp.Harness.ParsedText", "ParsedText.tokens" -> true
            | "Ghcp.Harness.RuleTableEntry", "RuleTable.entry" -> true
            | "Ghcp.Harness.ParsedText", binding ->
                context.Primitives.TryFind binding |> Option.exists (fun entry -> entry.Kind = "producer")
            | "Ghcp.Harness.RuleText", "RuleText.ofSourceLiteral" ->
                context.Primitives.TryFind "RuleText.ofSourceLiteral" |> Option.exists (fun entry -> entry.Kind = "producer")
            | "Ghcp.Harness.RuleText", "RuleText.ofRuleTable"
            | "Ghcp.Harness.SecretValue", "SecretValue.ofPlantedFixture" -> true
            | _ -> false
        | None -> false

    let private frameworkAssembly (symbol: FSharpMemberOrFunctionOrValue) =
        match symbol.Assembly.SimpleName with
        | "System.Runtime" | "System.Private.CoreLib" | "System.Memory" | "System.IO.FileSystem" | "netstandard" -> true
        | _ -> false

    let private wholeStringSpan (m: MemberFacts) (args: FSharpExpr list) =
        m.Owner = "System.MemoryExtensions" && m.IsNamed "AsSpan" && frameworkAssembly m.Symbol
        && (match args with [value] -> typeName value.Type = "System.String" | _ -> false)

    let private inspectCall context caller inPrimitive parserInput locals (m: MemberFacts) receiver types args (at: range) =
        let binding = if m.InHarness then bindingName m else ""
        if m.InHarness then
            match context.Primitives.TryFind binding with
            | Some entry when caller = "" || not (List.contains caller entry.Callers) ->
                if context.Goal0007bPrimitives
                   && goal0007bPrimitiveFiles.Contains context.FilePath
                   && goal0007bPrimitiveBindings.Contains binding then
                    ()
                else
                    addFinding context "SCRAPE.primitive-caller" at.StartLine (sprintf "primitive %s called from unlisted caller %s" binding (if caller = "" then context.CurrentBinding else caller))
            | _ -> ()
        checkProvenance context caller binding at m types
        checkProcess context locals m binding args at
        if inPrimitive || (parserInput && wholeStringSpan m args) then None
        else
            let banned = classifyBanned m receiver types args

            match banned with
            | Some api when not (isLoadException context api) -> reportUse context api at
            | None when m.IsNamed "TypeOf" && isFSharpCore m.Symbol ->
                for t in types do inspectRegexType context t at
            | _ -> ()
            banned

    let private inspectExpression context caller inPrimitive (expr: FSharpExpr) =
        match expr with
        | NewRecord(t, _) | NewUnionCase(t, _, _) ->
            let identity = typeName t
            if primitiveTypes.Contains identity && not (permittedMint context caller identity) then
                addFinding context "SCRAPE.use" expr.Range.StartLine (sprintf "%s constructed outside its producer" identity)
        | DefaultValue t when not context.CompilerGenerated ->
            let identity = typeName t
            if primitiveTypes.Contains identity || producerNodeTypes.Contains identity then
                addFinding context "SCRAPE.use" expr.Range.StartLine "default value has no parsed text provenance"
        | ILFieldSet(_, t, _, _) when producerNodeTypes.Contains(typeName t) ->
            addFinding context "SCRAPE.use" expr.Range.StartLine "parser leaf mutated outside its parser"
        | UnionCaseGet(_, t, _, _) | FSharpFieldGet(_, t, _) when context.FilePath <> ".harness/ParsedText.fs" ->
            match typeName t with
            | "Ghcp.Harness.ParsedText" | "Ghcp.Harness.RuleTableEntry" ->
                addFinding context "SCRAPE.use" expr.Range.StartLine "private parser leaf or rule-table value unwrapped outside its producer"
            | _ -> ()
        | TypeTest(t, _) when not inPrimitive -> inspectRegexType context t expr.Range
        | _ -> ()

    let private childInputs (expr: FSharpExpr) =
        // These two static parsers take full text as span arguments. Scope the adapter to the
        // direct operand: a local, slice, or any transformation inside AsSpan remains audited.
        match expr with
        | Call(None, m, _, _, (_ :: _ :: _ as args))
            when calls m "System.Reflection.Metadata.TypeName" "TryParse" && m.Assembly.SimpleName = "System.Reflection.Metadata" ->
            struct (1, args)
        | Call(None, m, _, _, ([_; _; _] as args))
            when calls m "System.IO.Enumeration.FileSystemName" "MatchesSimpleExpression" && frameworkAssembly m ->
            struct (2, args)
        | _ -> struct (0, expr.ImmediateSubExpressions)

    let rec private walk context caller inPrimitive (locals: BodyLocals) hasByteAliases parserInput (expr: FSharpExpr) : (string * range) list =
        match expr with
        | Let((v, assigned, _), result) ->
            let mutableBinding = v.IsMutable
            match assigned with
            // FCS creates an out slot before an omitted byref argument. It is not a source-level parser leaf.
            | DefaultValue t when mutableBinding && v.IsCompilerGenerated && typeName t = "System.Text.Json.JsonElement" ->
                walk context caller inPrimitive locals hasByteAliases false result
            | _ ->
                let origins = walk context caller inPrimitive locals hasByteAliases false assigned
                if not mutableBinding || not origins.IsEmpty then
                    locals.[v] <- struct ((if mutableBinding then ValueNone else ValueSome assigned), origins)
                    let output = walk context caller inPrimitive locals (hasByteAliases || not origins.IsEmpty) false result
                    locals.Remove v |> ignore
                    output
                else walk context caller inPrimitive locals hasByteAliases false result
        | Value v ->
            if v.IsModuleValueOrMember then
                inspectCall context caller inPrimitive false locals (memberFacts v) None [] [] expr.Range |> ignore
            if not hasByteAliases then []
            else
                match locals.TryGetValue v with
                | true, struct (_, origins) -> origins
                | _ -> []
        | _ ->
            let struct (source, banned) =
                match callShape expr with
                | Some(receiver, m, types, args) ->
                    let info = memberFacts m
                    let banned = inspectCall context caller inPrimitive parserInput locals info receiver types args expr.Range
                    let source = if inPrimitive then None else byteSource info
                    struct (source, banned)
                | _ ->
                    inspectExpression context caller inPrimitive expr
                    struct (None, None)
            // Walk the FCS children, not just call arguments: coercions, witnesses and other wrappers carry byte origins too.
            let struct (adapterCount, children) = childInputs expr
            let mutable adapters = adapterCount
            let mutable last = []
            let mutable earlier = []
            for child in children do
                let origins = walk context caller inPrimitive locals hasByteAliases (adapters > 0) child
                adapters <- adapters - 1
                if not origins.IsEmpty then
                    if not last.IsEmpty then earlier <- last :: earlier
                    last <- origins
            let inputs = List.fold (fun suffix prefix -> prefix @ suffix) last earlier
            if not inputs.IsEmpty && byteSink banned then
                for api, at in inputs do reportUse context api at
            match source with
            | Some api -> (api, expr.Range) :: inputs
            | None -> inputs

    let walkDeclarations context declarations =
        let rec visit = function
            | FSharpImplementationFileDeclaration.Entity(entity, nested) ->
                if entity.IsFSharpAbbreviation && typeExists regexEntity entity.AbbreviatedType then
                    reportUse context "System.Text.RegularExpressions" entity.DeclarationLocation
                for item in nested do visit item
            | FSharpImplementationFileDeclaration.MemberOrFunctionOrValue(value, args, body) ->
                let info = memberFacts value
                let binding = bindingName info
                let inner = { context with CurrentBinding = binding; Parameters = List.concat args; CompilerGenerated = value.IsCompilerGenerated }
                let primitive = if info.InHarness then inner.Primitives.TryFind binding else None
                match primitive with
                | Some entry ->
                    inner.SeenPrimitives.Add binding |> ignore
                    let actual = signature value
                    if not (signatureMatches binding actual entry) then
                        addFinding inner "SCRAPE.primitive-signature" body.Range.StartLine (sprintf "primitive %s signature '%s' does not match '%s'" binding actual entry.Signature)
                    elif not (hasNominalInput entry value) then
                        addFinding inner "SCRAPE.primitive-signature" body.Range.StartLine (sprintf "primitive %s takes no approved nominal input" binding)
                    // FCS normally supplies declared parameters separately; strip only matching outer lambdas if present.
                    let rec result (expression: FSharpExpr) =
                        match expression with
                        | TypeLambda(_, next) -> result next
                        | Lambda(parameter, next) when args |> List.exists (List.exists (parameter.IsEffectivelySameAs)) -> result next
                        | _ -> expression
                    let returned = result body
                    if returned.Type.IsFunctionType && typeExists (fun entity -> primitiveTypes.Contains(entityName entity)) returned.Type then
                        addFinding inner "SCRAPE.primitive-body" returned.Range.StartLine (sprintf "primitive %s returns a closure over a primitive type" binding)
                    analyzePrimitive inner entry returned
                    let rec regexUse (expr: FSharpExpr) =
                        match callShape expr with
                        | Some(_, m, _, _) when m.DeclaringEntity |> Option.exists regexEntity -> true
                        | _ -> List.exists regexUse expr.ImmediateSubExpressions
                    let declaration = value.DeclarationLocation
                    let hasComment =
                        inner.LineComments
                        |> List.exists (fun comment ->
                            (comment.StartLine, comment.StartColumn) >= (declaration.StartLine, declaration.StartColumn)
                            && (comment.EndLine, comment.EndColumn) <= (body.Range.EndLine, body.Range.EndColumn))
                    if regexUse body && not hasComment then
                        addFinding inner "SCRAPE.regex-comment" body.Range.StartLine (sprintf "primitive %s uses regex without a line comment explaining why" binding)
                | _ -> ()
                walk inner (callerIdentity inner.FilePath info) primitive.IsSome (BodyLocals()) false false body |> ignore
            | FSharpImplementationFileDeclaration.InitAction(action) ->
                walk context "" false (BodyLocals()) false false action |> ignore
        for declaration in declarations do visit declaration
