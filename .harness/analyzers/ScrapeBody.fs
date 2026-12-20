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

    let private callerIdentity path (value: FSharpMemberOrFunctionOrValue) =
        match value.DeclaringEntity with
        | Some entity ->
            let owner = entity.AccessPath + "." + entity.DisplayName
            // Extensions have a declaring module as well as an apparent target type.
            let scope = if value.IsExtensionMember then owner + "::" + typeName value.ApparentEnclosingType else owner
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

    let private ordinalComparison expr =
        match expr with
        | Const((:? int as comparison), t) when typeName t = "System.StringComparison" ->
            comparison = int StringComparison.Ordinal || comparison = int StringComparison.OrdinalIgnoreCase
        | ILFieldGet(None, t, field) -> typeName t = "System.StringComparison" && (field = "Ordinal" || field = "OrdinalIgnoreCase")
        | _ -> false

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
            "ParsedText.ofYamlScalar", set [ "YamlDotNet.RepresentationModel.YamlScalarNode.get_Value"; "ParsedText.Unsafe.wrap" ] ]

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
                | _ when entry.Binding = "ParsedText.tokens" && not receiver ->
                    fail expr "tokens must split the typed ParsedText input"
                    Pieces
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

            let evaluateCall receiver (m: FSharpMemberOrFunctionOrValue) types (args: FSharpExpr list) flows =
                let owner = memberOwner m
                let binding = bindingName m
                let core = m.Assembly.SimpleName = "FSharp.Core"
                let hasPiece = List.exists isPiece flows
                let hasPieces = List.exists isPieces flows
                let tracks = hasPiece || hasPieces
                let coreOperator = core && owner = "Microsoft.FSharp.Core.Operators"
                let isArrayOrList = core && (owner = "Microsoft.FSharp.Collections.ArrayModule" || owner = "Microsoft.FSharp.Collections.ListModule")
                let allowedMember = primitiveMembers.TryFind entry.Binding |> Option.exists (fun members ->
                    let identity = if isHarnessMember m then binding else owner + "." + m.CompiledName
                    members.Contains identity)
                let eq = (coreOperator && (named m "op_Equality" || named m "op_Inequality"))
                         || (entry.Binding = "SquashTitle.parse" && allowedMember && named m "Contains")
                let exact = owner = "System.String" && named m "Equals"
                let consumes = owner = "System.IO.Path"
                               || (owner = "System.String" && named m "IsNullOrEmpty")
                               || (named m "TryParse" && approvedParsers.Contains owner)
                               || (owner = "System.Convert" && named m "FromHexString")
                let projection = (core && owner = "Microsoft.FSharp.Core.LanguagePrimitives.IntrinsicFunctions" && named m "GetArray")
                                 || (isArrayOrList && (named m "Get" || named m "TryLast" || named m "Head"))
                let transparent = isArrayOrList && (named m "ToList" || named m "OfArray" || named m "Truncate")
                let count = (named m "get_Length" && (owner = "System.String" || owner = "System.Array" || owner = "Microsoft.FSharp.Collections.FSharpList`1"))
                            || (isArrayOrList && named m "Length")
                let rawParsedInput candidate =
                    match definition candidate with
                    | Call(Some parsed, getter, _, _, getterArgs) ->
                        memberOwner getter = "Ghcp.Harness.ParsedText" && named getter "get_Raw"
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
                    owner = "System.String" &&
                    ((named m "StartsWith" && entry.Binding = "ParsedText.startsWith")
                     || (named m "Contains" && entry.Binding = "ParsedText.contains"))
                    && (receiver |> Option.exists (fun input -> rawParsedInput input || assemblyNameInput input))
                    && (match args with [operand; comparison] -> isRuleOperand ruleOperands operand && ordinalComparison comparison | _ -> false)
                let typedRaw = receiver |> Option.exists rawParsedInput
                let failureFormat = entry.Binding = "LineText.single" && core &&
                                    (owner = "Microsoft.FSharp.Core.PrintfFormat`4" || owner = "Microsoft.FSharp.Core.PrintfFormat`5")
                let numericOperator = coreOperator &&
                                      (named m "op_Subtraction" || named m "op_GreaterThan" || named m "op_GreaterThanOrEqual")
                                      && List.forall (fun (arg: FSharpExpr) -> typeName arg.Type = "System.Int32") args
                let parserDispatch =
                    assemblyNameInput expr
                    || (entry.Binding = "ParsedText.ofMarkdigLiteral" && markdigToString m && args.IsEmpty && Option.exists markdigSlice receiver)
                    || (entry.Binding = "ParsedText.ofXmlValue" && core && calls m "Microsoft.FSharp.Core.LanguagePrimitives.IntrinsicFunctions" "UnboxFast"
                        && (typeName expr.Type = "System.Xml.Linq.XAttribute" || typeName expr.Type = "System.Xml.Linq.XElement"))
                if isHarnessMember m && binding = "ParsedText.Unsafe.wrap" then
                    if not (allowedMember && (match args with [leaf] -> fromPackageParser leaf | _ -> false)) then
                        fail expr "parser bridge input must come from the declared parser-node parameter"
                    Independent
                elif typedLexical then Independent
                elif owner = "System.String" && named m "Split" then
                    if tracks then fail expr "a split piece cannot be split again"
                    checkSplit typedRaw args
                elif owner = "System.String" && named m "Join" then
                    match args, flows with
                    | separator :: _, [Independent; PathPieces] when entry.Kind = "path" && literalDelimiter separator = Some "/" -> Independent
                    | _ when entry.Binding = "ParsedText.ofHeaderValue" && not tracks -> Independent
                    | _ -> fail expr "Join is allowed only for path separator conversion"; Independent
                elif owner = "System.String" && (named m "Concat" || named m "Format") then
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
                    elif isArrayOrList && named m "Map" && hasPieces && not hasPiece &&
                         (entry.Binding = "ParsedText.tokens" || entry.Binding = "ParsedText.ofCapturedLine" || entry.Binding = "GitZ.records") then
                        let target = if entry.Binding = "GitZ.records" then "RepoPath.wrap" else "ParsedText"
                        let rec validMapper (f: FSharpExpr) =
                            match definition f with
                            | Lambda(_, inner) | TypeLambda(_, inner) -> validMapper inner
                            | NewUnionCase(t, _, [Value _]) -> target = "ParsedText" && typeName t = "Ghcp.Harness.ParsedText"
                            | Call(None, factory, _, _, [Value _]) | Value factory -> isHarnessMember factory && bindingName factory = target
                            | _ -> false
                        if List.tryHead args |> Option.exists validMapper then Independent
                        else fail expr "split pieces may only be wrapped without interpretation"; Independent
                    else
                        fail expr (sprintf "split piece passed to unsupported operation %s" binding)
                        Independent
                else
                    let typedAccessor = isHarnessMember m && binding = "ParsedText.get_Raw"
                                        && (entry.Binding = "ParsedText.equals" || entry.Binding = "ParsedText.startsWith"
                                            || entry.Binding = "ParsedText.contains" || entry.Binding = "ParsedText.tokens")
                    let wholeTruncate = entry.Binding = "Display.truncate" && isArrayOrList && named m "Truncate"
                    let typedListConversion = transparent && named m "ToList"
                                              && (entry.Binding = "ParsedText.tokens" || entry.Binding = "ParsedText.ofCapturedLine" || entry.Binding = "GitZ.records")
                    if not (eq || consumes || count || allowedMember || typedAccessor || wholeTruncate || typedListConversion || failureFormat || numericOperator || parserDispatch
                            || (coreOperator && (named m "Not" || named m "op_BitwiseOr"))) then
                        let operation = classifyBanned m receiver types args |> Option.defaultValue (owner + "." + m.CompiledName)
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
        elif isPieces result && not (Set.contains entry.Binding (set ["PathText.segments"; "MsBuildList.items"; "HarnessList.read"; "Identifier.words"; "Cli.splitList"])) then
            fail body "body returns a raw split array outside an approved list primitive"

    let private executables = set [ "dotnet"; "git"; "gitleaks"; "ast-grep"; "ghcp"; "ghcp.exe"; "Ghcp.CodecTests"; "Ghcp.CodecTests.exe" ]

    let private gitForwarders =
        Map.ofList [ "Repo.gitLines", ".harness/Repo.fs"; "EvidenceLifecycle.gitRaw", ".harness/EvidenceLifecycle.fs"
                     "SelfTest.runGit", ".harness/SelfTest.fs"; "SelfTestEvidence.git", ".harness/SelfTestEvidence.fs" ]

    type private GitArgument = Literal of string | Operand | UnresolvedTail

    let private safeGitArgs lookup context args =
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

        let fixtureGit = context.FilePath = ".harness/SelfTest.fs" || context.FilePath = ".harness/SelfTestEvidence.fs"
        let operand = function UnresolvedTail -> false | _ -> true
        let approved = function
            | [Literal "ls-files"; Literal "-z"]
            | [Literal "ls-files"; Literal "-z"; Literal "--cached"; Literal "--others"; Literal "--exclude-standard"]
            | [Literal "rev-parse"; Literal "HEAD"]
            | [Literal "rev-parse"; Literal "--short"; Literal "HEAD"]
            | [Literal "rev-parse"; Literal "--show-toplevel"]
            | [Literal "status"; Literal "--porcelain"; Literal "--untracked-files=no"] -> true
            | [Literal "check-ignore"; Literal "--quiet"; Literal "--"; path] -> operand path
            | [Literal "rev-parse"; Literal "--verify"; Literal "--end-of-options"; rev]
            | [Literal "merge-base"; Literal "--end-of-options"; Literal "HEAD"; rev]
            | [Literal "merge-base"; Literal "--is-ancestor"; Literal "--end-of-options"; rev; Literal "HEAD"]
            | [Literal "show"; Literal "--end-of-options"; rev]
            | [Literal "cat-file"; Literal "-e"; Literal "--end-of-options"; rev]
            | [Literal "log"; Literal "--first-parent"; Literal "--format=%s"; Literal "--end-of-options"; rev]
            | [Literal "log"; Literal "--first-parent"; Literal "-z"; Literal "--format=%s"; Literal "--end-of-options"; rev] -> operand rev
            | [Literal "log"; Literal "-1"; Literal "--format=%s"; Literal "HEAD"] -> true
            | [Literal "ls-tree"; Literal "-r"; Literal "-z"; Literal "--name-only"; Literal "--end-of-options"; rev] -> operand rev
            | [Literal "init"; Literal "-q"; Literal "-b"; Literal "main"]
            | [Literal "add"; Literal "-A"]
            | [Literal "switch"; Literal "--orphan"; Literal "unrelated"]
            | [Literal "branch"; Literal "-M"; Literal "trunk"] -> fixtureGit
            | [Literal "reset"; Literal "--soft"; revision]
            | [Literal "update-ref"; Literal "refs/remotes/origin/main"; revision] -> fixtureGit && operand revision
            | [Literal "-c"; Literal "user.name=fixture"; Literal "-c"; Literal "user.email=fixture@example.invalid"; Literal "commit"; Literal "-qm"; message]
            | [Literal "-c"; Literal "user.name=fixture"; Literal "-c"; Literal "user.email=fixture@example.invalid"; Literal "commit"; Literal "-q"; Literal "-m"; message] -> fixtureGit && operand message
            | _ -> false
        vectors args |> List.forall approved

    let private checkProcess context (locals: Dictionary<FSharpMemberOrFunctionOrValue, FSharpExpr>) (m: FSharpMemberOrFunctionOrValue) (args: FSharpExpr list) (at: range) =
        let procOwner = isHarnessMember m && memberOwner m = "Ghcp.Harness.Proc"
        let index =
            match m.LogicalName with
            | "runCaptureIn" | "runStreaming" -> Some 1
            | "runCapture" | "startBackgroundObserved" | "startBackground" | "startBackgroundLogged" | "startReady" -> Some 3
            | "tryRunCaptureBounded" | "runCaptureBounded" -> Some 4
            | _ -> None
        let rec lookup (expr: FSharpExpr) =
            match expr with
            | Value v -> match locals.TryGetValue v with true, arg -> lookup arg | _ -> expr
            | _ -> expr
        let forwarder = if isHarnessMember m then gitForwarders.TryFind(bindingName m) else None
        let forwarded = gitForwarders.TryFind context.CurrentBinding = Some context.FilePath
        let hasForwardedArgument (expression: FSharpExpr) =
            forwarded &&
            (match lookup expression, List.tryLast context.Parameters with
             | Value value, Some parameter -> value.IsEffectivelySameAs parameter
             | _ -> false)
        let checkGit argumentIndex allowForward =
            let allowed =
                List.tryItem argumentIndex args
                |> Option.exists (fun expression -> (allowForward && hasForwardedArgument expression) || safeGitArgs lookup context expression)
            if not allowed then reportUse context "SCRAPE.process" at
        if procOwner && index.IsSome && context.FilePath <> ".harness/Proc.fs" then
            match List.tryItem index.Value args with
            | Some(Call(None, factory, _, _, [_; _])) when isHarnessMember factory && memberOwner factory = "Ghcp.Harness.Proc"
                                                           && named factory "publishedExecutable" -> ()
            | Some expression ->
                match tryConstString (lookup expression) with
                | Some "git" -> checkGit (index.Value + 1) true
                | Some exe when executables.Contains exe -> ()
                | _ -> reportUse context "SCRAPE.process" at
            | None -> reportUse context "SCRAPE.process" at
        elif forwarder.IsSome then checkGit 1 false
        elif (calls m "System.Diagnostics.Process" "Start" || calls m "System.Diagnostics.ProcessStartInfo" ".ctor"
              || calls m "System.Diagnostics.ProcessStartInfo" "set_FileName")
             && context.FilePath <> ".harness/Proc.fs" then
            addFinding context "SCRAPE.process" at.StartLine "child processes must be launched through Proc"

    let private captureConstructors =
        Map.ofList [ "Ghcp.Harness.ProcCapture", ".harness/ParsedText.fs:Ghcp.Harness.ProcCapture.create"
                     "Ghcp.Harness.GitZOutput", ".harness/ParsedText.fs:Ghcp.Harness.GitZOutput.fromCapture" ]

    let private captureFactories =
        Map.ofList [
            "ProcCapture.create",
                set [ ".harness/Proc.fs:Ghcp.Harness.Proc.tryRunCaptureBounded"
                      ".harness/DotNet.fs:Ghcp.Harness.DotNet.rejected"
                      ".harness/SelfTestMore.fs:Ghcp.Harness.SelfTestMore.lineCase"
                      ".harness/SelfTestScrape.fs:Ghcp.Harness.SelfTestScrape.gitZCase" ]
            "GitZOutput.fromCapture",
                set [ ".harness/AnalyzerHost.fs:Ghcp.Harness.AnalyzerHost.readBase"
                      ".harness/SelfTestScrape.fs:Ghcp.Harness.SelfTestScrape.gitZCase" ] ]

    let private privateLeaves =
        set [ "Ghcp.Harness.ParsedText"; "Ghcp.Harness.RuleTableEntry"; "Ghcp.Harness.RuleText"; "Ghcp.Harness.SecretValue"
              "Ghcp.Harness.ProcCapture"; "Ghcp.Harness.GitZOutput" ]

    let private producerNodeTypes =
        set [ "System.Text.Json.JsonElement"; "System.Text.Json.JsonProperty"
              "System.Xml.Linq.XAttribute"; "System.Xml.Linq.XElement"; "Microsoft.CodeAnalysis.SyntaxToken"
              "Markdig.Syntax.Inlines.LiteralInline"; "System.Net.ServerSentEvents.SseItem`1" ]

    let private syntaxParsers =
        set [ "ParseToken"; "ParseTokens"; "ParseExpression"; "ParseStatement"; "ParseName"; "ParseTypeName"
              "ParseCompilationUnit"; "ParseLeadingTrivia"; "ParseTrailingTrivia" ]

    let private checkProvenance context caller binding (expr: FSharpExpr) (m: FSharpMemberOrFunctionOrValue) memberTypes =
        let parsedTextFile = context.FilePath = ".harness/ParsedText.fs"
        let owner = memberOwner m
        let privateText = isHarnessMember m && Set.contains binding (set ["ParsedText.get_Raw"; "ParsedText.get_Text"; "RuleText.value"; "SecretValue.value"])
        let nameIsAny names = List.exists (named m) names
        // Reflection construction cannot promise that a Type/MemberInfo obtained elsewhere is not a private leaf.
        let reflectionConstruction =
            (owner = "System.Activator" && nameIsAny ["CreateInstance"; "CreateInstanceFrom"])
            || (owner = "System.Type" && nameIsAny ["GetConstructor"; "GetConstructors"; "InvokeMember"])
            || ((owner = "System.Reflection.ConstructorInfo" || owner = "System.Reflection.MethodInfo" || owner = "System.Reflection.MethodBase") && named m "Invoke")
            || (owner = "System.Reflection.FieldInfo" && named m "SetValue")
            || ((owner = "System.Runtime.CompilerServices.RuntimeHelpers" || owner = "System.Runtime.Serialization.FormatterServices")
                && named m "GetUninitializedObject")
            || (owner = "Microsoft.FSharp.Reflection.FSharpValue" && nameIsAny ["MakeUnion"; "MakeRecord"; "PreComputeUnionConstructor"; "PreComputeRecordConstructor"])
            || (owner = "System.Runtime.CompilerServices.Unsafe"
                && (memberTypes |> List.exists (typeExists (fun entity -> privateLeaves.Contains(entityName entity)))))
        let manufacture =
            (named m ".ctor" && producerNodeTypes.Contains owner)
            || (owner = "System.Text.Json.JsonSerializer" && nameIsAny ["SerializeToElement"; "SerializeToDocument"])
            || (owner = "Markdig.Syntax.Inlines.LiteralInline" && nameIsAny ["set_Content"])
            || (owner = "System.Xml.Linq.XAttribute" && named m "set_Value")
            || (owner = "System.Xml.Linq.XElement" && nameIsAny ["set_Value"; "SetValue"; "SetAttributeValue"; "SetElementValue"; "ReplaceNodes"])
            || (owner = "Microsoft.CodeAnalysis.CSharp.SyntaxFactory" && not (syntaxParsers.Contains m.LogicalName || named m "AreEquivalent"))
            || (owner = "Microsoft.CodeAnalysis.SyntaxToken" && nameIsAny ["WithLeadingTrivia"; "WithTrailingTrivia"; "WithAdditionalAnnotations"])
        let unapprovedCapture =
            (named m ".ctor" && (captureConstructors.TryFind owner |> Option.exists ((<>) caller)))
            || (captureFactories.TryFind binding |> Option.exists (fun callers -> isHarnessMember m && not (callers.Contains caller)))
        if (privateText && not parsedTextFile) || reflectionConstruction || manufacture || unapprovedCapture then
            addFinding context "SCRAPE.use" expr.Range.StartLine (sprintf "unapproved parsed text provenance operation %s" binding)

    let private inspectRegexType context (t: FSharpType) at =
        if typeExists regexEntity t then reportUse context "System.Text.RegularExpressions" at

    let private trackByteSources context (body: FSharpExpr) =
        let locals = Dictionary<FSharpMemberOrFunctionOrValue, (string * range) list>()
        let source (m: FSharpMemberOrFunctionOrValue) =
            if calls m "System.IO.File" "ReadAllBytes" || calls m "System.IO.File" "ReadAllBytesAsync" then
                Some("System.IO.File." + m.CompiledName)
            elif named m "GetBytes" && (m.DeclaringEntity |> Option.exists (fun entity ->
                entityName entity = "System.Text.Encoding" || (entity.BaseType |> Option.exists (derivesFrom "System.Text.Encoding")))) then
                Some "System.Text.Encoding.GetBytes"
            else None
        let sink = function
            | "System.MemoryExtensions" | "FSharp.Core.collection" | "System.Array.GetValue" | "System.Array.IndexOf" | "System.Array.LastIndexOf" -> true
            | _ -> false
        let rec taint (expr: FSharpExpr) =
            match expr with
            | Value v -> match locals.TryGetValue v with true, origins -> origins | _ -> []
            | Let((v, assigned, _), result) ->
                let origins = taint assigned
                if not origins.IsEmpty then locals.[v] <- origins
                let output = taint result
                locals.Remove v |> ignore
                output
            | _ ->
                let inputs = List.collect taint expr.ImmediateSubExpressions
                match callShape expr with
                | Some(receiver, m, types, args) ->
                    if not inputs.IsEmpty && (classifyBanned m receiver types args |> Option.exists sink) then
                        for api, at in inputs do reportUse context api at
                    match source m with
                    | Some api -> (api, expr.Range) :: inputs
                    | None -> inputs
                | _ -> inputs
        taint body |> ignore

    let private permittedMint context caller (typeIdentity: string) =
        match captureConstructors.TryFind typeIdentity with
        | Some producer -> caller = producer
        | None when context.FilePath = ".harness/ParsedText.fs" ->
            match typeIdentity, context.CurrentBinding with
            | "Ghcp.Harness.ParsedText", "ParsedText.tokens" -> true
            | "Ghcp.Harness.RuleTableEntry", "RuleTable.entry" -> true
            | "Ghcp.Harness.ParsedText", "GoalStatus.read" -> caller = ".harness/ParsedText.fs:Ghcp.Harness.GoalStatus.read"
            | "Ghcp.Harness.ParsedText", binding ->
                context.Primitives.TryFind binding |> Option.exists (fun entry -> entry.Kind = "producer")
            | "Ghcp.Harness.RuleText", "RuleText.ofRuleTable"
            | "Ghcp.Harness.SecretValue", "SecretValue.ofPlantedFixture" -> true
            | _ -> false
        | None -> false

    let rec private walk context caller inPrimitive (locals: Dictionary<FSharpMemberOrFunctionOrValue, FSharpExpr>) (expr: FSharpExpr) =
        let at = expr.Range
        let parsedTextFile = context.FilePath = ".harness/ParsedText.fs"
        match expr with
        | NewRecord(t, _) | NewUnionCase(t, _, _) ->
            let identity = typeName t
            if privateLeaves.Contains identity && not (permittedMint context caller identity) then
                addFinding context "SCRAPE.use" at.StartLine (sprintf "%s constructed outside its producer" identity)
        | DefaultValue t when not context.CompilerGenerated && (privateLeaves.Contains(typeName t) || producerNodeTypes.Contains(typeName t)) ->
            addFinding context "SCRAPE.use" at.StartLine "default value has no parsed text provenance"
        | ILFieldSet(_, t, _, _) when producerNodeTypes.Contains(typeName t) ->
            addFinding context "SCRAPE.use" at.StartLine "parser leaf mutated outside its parser"
        | UnionCaseGet(_, t, _, _) | FSharpFieldGet(_, t, _) when typeName t = "Ghcp.Harness.ParsedText" || typeName t = "Ghcp.Harness.RuleTableEntry" ->
            if not parsedTextFile then addFinding context "SCRAPE.use" at.StartLine "private parser leaf or rule-table value unwrapped outside its producer"
        | TypeTest(t, _) -> if not inPrimitive then inspectRegexType context t at
        | _ -> ()
        match callShape expr with
        | Some(receiver, m, types, args) ->
            let binding = bindingName m
            if isHarnessMember m then
                match context.Primitives.TryFind binding with
                | Some entry when caller = "" || not (List.contains caller entry.Callers) ->
                    addFinding context "SCRAPE.primitive-caller" at.StartLine (sprintf "primitive %s called from unlisted caller %s" binding (if caller = "" then context.CurrentBinding else caller))
                | _ -> ()
            checkProvenance context caller binding expr m types
            checkProcess context locals m args at
            if not inPrimitive then
                match classifyBanned m receiver types args with
                | Some api when not (isLoadException context api) -> reportUse context api at
                | None when (m.Assembly.SimpleName = "FSharp.Core" && named m "TypeOf") ->
                    for t in types do inspectRegexType context t at
                | _ -> ()
        | _ -> ()
        match expr with
        // FCS creates an out slot before an omitted byref argument. It is not a source-level parser leaf.
        | Let((v, DefaultValue t, _), result) when v.IsCompilerGenerated && v.IsMutable && typeName t = "System.Text.Json.JsonElement" ->
            walk context caller inPrimitive locals result
        | Let((v, assigned, _), result) when not v.IsMutable ->
            walk context caller inPrimitive locals assigned
            locals.[v] <- assigned
            walk context caller inPrimitive locals result
            locals.Remove v |> ignore
        | _ ->
            for child in expr.ImmediateSubExpressions do walk context caller inPrimitive locals child

    let walkDeclarations context declarations =
        let rec visit = function
            | FSharpImplementationFileDeclaration.Entity(entity, nested) ->
                if entity.IsFSharpAbbreviation && typeExists regexEntity entity.AbbreviatedType then
                    reportUse context "System.Text.RegularExpressions" entity.DeclarationLocation
                for item in nested do visit item
            | FSharpImplementationFileDeclaration.MemberOrFunctionOrValue(value, args, body) ->
                let binding = bindingName value
                let inner = { context with CurrentBinding = binding; Parameters = List.concat args; CompilerGenerated = value.IsCompilerGenerated }
                let primitive = if isHarnessMember value then inner.Primitives.TryFind binding else None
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
                walk inner (callerIdentity inner.FilePath value) primitive.IsSome (Dictionary()) body
                if primitive.IsNone then trackByteSources inner body
            | FSharpImplementationFileDeclaration.InitAction(action) ->
                walk context "" false (Dictionary()) action
                trackByteSources context action
        for declaration in declarations do visit declaration
