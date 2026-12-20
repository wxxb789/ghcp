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
        | Const((:? int as value), _) -> Some value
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
        | Const((:? int as comparison), _) -> comparison = int StringComparison.Ordinal || comparison = int StringComparison.OrdinalIgnoreCase
        | ILFieldGet(None, t, field) -> typeName t = "System.StringComparison" && (field = "Ordinal" || field = "OrdinalIgnoreCase")
        | _ -> false

    type private Flow = Independent | Piece | Pieces | PathPieces

    let private isPiece = function Piece -> true | _ -> false
    let private isPieces = function Pieces | PathPieces -> true | _ -> false

    let private analyzePrimitive context (entry: PrimitiveEntry) (body: FSharpExpr) =
        let fail (expr: FSharpExpr) reason = addFinding context "SCRAPE.primitive-body" expr.Range.StartLine (sprintf "primitive %s: %s" entry.Binding reason)
        let origins = Dictionary<FSharpMemberOrFunctionOrValue, Flow>()
        let locals = Dictionary<FSharpMemberOrFunctionOrValue, FSharpExpr>()
        let ruleOperands = HashSet<FSharpMemberOrFunctionOrValue>()
        let rec definition (expression: FSharpExpr) =
            match expression with
            | Value symbol -> match locals.TryGetValue symbol with true, assigned -> definition assigned | _ -> expression
            | _ -> expression
        let rec visit (expr: FSharpExpr) : Flow =
            let checkSplit (args: FSharpExpr list) =
                let validOptions tail =
                    match tail with
                    | [] -> true
                    | [options] ->
                        match splitOptions options with Some 0 | Some 1 | Some 3 -> true | _ -> false
                    | _ -> false
                match args with
                | NewArray(_, [item]) :: tail when entry.Binding = "ParsedText.tokens" && isRuleOperand ruleOperands item && validOptions tail -> Pieces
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
                let eq = core && (named m "op_Equality" || named m "op_Inequality" || named m "Contains")
                let exact = owner = "System.String" && named m "Equals"
                let consumes = owner = "System.IO.Path"
                               || (owner = "System.String" && named m "IsNullOrEmpty")
                               || (named m "TryParse" && Set.contains owner (set [ "System.Version"; "System.Int32"; "System.Int64"; "System.Guid"; "System.Double"; "System.DateTimeOffset"; "System.Reflection.Metadata.TypeName" ]))
                               || (owner = "System.Convert" && named m "FromHexString")
                let projection = core && (named m "GetArray" || named m "Get" || named m "TryLast" || named m "Head")
                let transparent = core && (named m "ToList" || named m "OfArray" || named m "Truncate")
                let count = named m "get_Length" || (core && named m "Length")
                let rawParsedInput candidate =
                    match definition candidate with
                    | Call(Some parsed, getter, _, _, getterArgs) ->
                        memberOwner getter = "Ghcp.Harness.ParsedText" && named getter "get_Raw"
                        && typeExists (fun entity -> entityName entity = "Ghcp.Harness.ParsedText") parsed.Type
                        && (getterArgs |> List.forall (fun arg -> typeName arg.Type = "Microsoft.FSharp.Core.Unit"))
                    | _ -> false
                let typedLexical =
                    owner = "System.String" &&
                    ((named m "StartsWith" && entry.Binding = "ParsedText.startsWith")
                     || (named m "Contains" && entry.Binding = "ParsedText.contains"))
                    && (receiver |> Option.exists rawParsedInput)
                    && (match args with [operand; comparison] -> isRuleOperand ruleOperands operand && ordinalComparison comparison | _ -> false)
                match classifyBanned m receiver types args with
                | Some "System.String.Split" -> ()
                | Some _ when typedLexical -> ()
                | Some api -> fail expr ("body uses banned API " + api)
                | None -> ()
                if owner = "System.String" && named m "Split" then
                    if tracks then fail expr "a split piece cannot be split again"
                    checkSplit args
                elif owner = "System.String" && named m "Join" then
                    match args, flows with
                    | separator :: _, [Independent; PathPieces] when entry.Kind = "path" && literalDelimiter separator = Some "/" -> Independent
                    | _ when entry.Binding = "ParsedText.ofHeaderValue" && not tracks -> Independent
                    | _ -> fail expr "Join is allowed only for path separator conversion"; Independent
                elif owner = "System.String" && (named m "Concat" || named m "Format") then
                    fail expr "primitive bodies may not assemble a new string from pieces"
                    Independent
                elif exact then
                    match args with
                    | [_] | [_; _] when not hasPieces && (args |> List.forall (fun arg -> typeName arg.Type <> "System.StringComparison")) -> Independent
                    | _ when not hasPieces ->
                        if not (List.tryLast args |> Option.exists ordinalComparison) then fail expr "String.Equals comparison must be ordinal"
                        Independent
                    | _ -> fail expr "a split result must be consumed by exact piece equality"; Independent
                elif tracks then
                    if (eq || consumes) && not hasPieces then Independent
                    elif count && hasPieces && not hasPiece then Independent
                    elif transparent && hasPieces && not hasPiece then flows |> List.find isPieces
                    elif projection && hasPieces && not hasPiece then Piece
                    elif core && named m "Map" && hasPieces && not hasPiece &&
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
                else Independent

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
            | Value v -> match origins.TryGetValue v with true, flow -> flow | _ -> Independent
            | Let((v, assigned, _), result) -> bind v assigned (fun () -> visit result)
            | Sequential(first, last) -> visit first |> ignore; visit last
            | IfThenElse(condition, yes, no) ->
                visit condition |> ignore
                let a, b = visit yes, visit no
                if a = Independent then b elif b = Independent || a = b then a else Pieces
            | Coerce(_, inner) | DebugPoint(_, inner) -> visit inner
            | Call(None, m, _, _, [arg; func]) when m.Assembly.SimpleName = "FSharp.Core" && named m "op_PipeRight" -> passFunction (visit arg) func
            | Call(None, m, _, _, [func; arg]) when m.Assembly.SimpleName = "FSharp.Core" && named m "op_PipeLeft" -> passFunction (visit arg) func
            | Application(fn, _, [arg]) -> passFunction (visit arg) fn
            | NewUnionCase(t, _, [piece]) when entry.Binding = "SquashTitle.parse" && typeName t = "Microsoft.FSharp.Core.FSharpOption`1" -> visit piece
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
                    Independent

        let result = visit body
        if result = Piece && entry.Binding <> "GoalStatus.firstWord" && entry.Binding <> "SquashTitle.parse" then
            fail body "body returns an uninterpreted split piece instead of performing its declared operation"
        elif isPieces result && not (Set.contains entry.Binding (set ["PathText.segments"; "MsBuildList.items"; "HarnessList.read"; "Identifier.words"; "Cli.splitList"])) then
            fail body "body returns a raw split array outside an approved list primitive"

    let private forbiddenGitArguments = set [ "grep"; "-G"; "-S"; "--grep"; "--pickaxe-regex" ]
    let private executables = set [ "dotnet"; "git"; "gitleaks"; "ast-grep"; "ghcp"; "ghcp.exe"; "Ghcp.CodecTests"; "Ghcp.CodecTests.exe" ]

    let private checkProcess context (locals: Dictionary<FSharpMemberOrFunctionOrValue, FSharpExpr>) (m: FSharpMemberOrFunctionOrValue) (args: FSharpExpr list) (at: range) =
        let procOwner = isHarnessMember m && memberOwner m = "Ghcp.Harness.Proc"
        let index =
            match m.LogicalName with
            | "runCaptureIn" | "runStreaming" -> Some 1
            | "runCapture" | "startBackgroundObserved" | "startBackground" | "startBackgroundLogged" | "startReady" -> Some 3
            | "tryRunCaptureBounded" | "runCaptureBounded" -> Some 4
            | _ -> None
        let rec hasForbiddenArgument (expr: FSharpExpr) =
            (tryConstString expr |> Option.exists forbiddenGitArguments.Contains)
            || (match expr with
                | Value v -> match locals.TryGetValue v with true, arg -> hasForbiddenArgument arg | _ -> false
                | _ -> expr.ImmediateSubExpressions |> List.exists hasForbiddenArgument)
        if procOwner && index.IsSome && context.FilePath <> ".harness/Proc.fs" then
            match List.tryItem index.Value args with
            | Some(Call(None, factory, _, _, [_; _])) when isHarnessMember factory && memberOwner factory = "Ghcp.Harness.Proc"
                                                           && named factory "publishedExecutable" -> ()
            | Some expression ->
                match tryConstString expression with
                | Some "git" ->
                    if List.tryItem (index.Value + 1) args |> Option.exists hasForbiddenArgument then reportUse context "SCRAPE.process" at
                | Some exe when executables.Contains exe -> ()
                | _ -> reportUse context "SCRAPE.process" at
            | None -> reportUse context "SCRAPE.process" at
        elif (calls m "System.Diagnostics.Process" "Start" || calls m "System.Diagnostics.ProcessStartInfo" ".ctor"
              || calls m "System.Diagnostics.ProcessStartInfo" "set_FileName")
             && context.FilePath <> ".harness/Proc.fs" then
            addFinding context "SCRAPE.process" at.StartLine "child processes must be launched through Proc"

    let private checkProvenance context (expr: FSharpExpr) (m: FSharpMemberOrFunctionOrValue) =
        let binding = bindingName m
        let parsedTextFile = context.FilePath = ".harness/ParsedText.fs"
        let owner = memberOwner m
        let privateText = isHarnessMember m && Set.contains binding (set ["ParsedText.get_Raw"; "ParsedText.get_Text"; "RuleText.value"; "SecretValue.value"])
        if (privateText && not parsedTextFile)
           || (owner = "System.Text.Json.JsonSerializer" && named m "SerializeToElement") then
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

    let private permittedMint context (typeIdentity: string) =
        if context.FilePath <> ".harness/ParsedText.fs" then false
        else
            match typeIdentity, context.CurrentBinding with
            | "Ghcp.Harness.ParsedText", "ParsedText.tokens" -> true
            | "Ghcp.Harness.RuleTableEntry", "RuleTable.entry" -> true
            | "Ghcp.Harness.ParsedText", binding ->
                context.Primitives.TryFind binding |> Option.exists (fun entry -> entry.Kind = "producer")
            | "Ghcp.Harness.RuleText", "RuleText.ofRuleTable"
            | "Ghcp.Harness.SecretValue", "SecretValue.ofPlantedFixture" -> true
            | _ -> false

    let rec private walk context inPrimitive (locals: Dictionary<FSharpMemberOrFunctionOrValue, FSharpExpr>) (expr: FSharpExpr) =
        let at = expr.Range
        let parsedTextFile = context.FilePath = ".harness/ParsedText.fs"
        match expr with
        | NewRecord(t, _) | NewUnionCase(t, _, _) when Set.contains (typeName t) (set [ "Ghcp.Harness.ParsedText"; "Ghcp.Harness.RuleTableEntry"; "Ghcp.Harness.RuleText"; "Ghcp.Harness.SecretValue" ]) ->
            if not (permittedMint context (typeName t)) then addFinding context "SCRAPE.use" at.StartLine "private parser leaf or rule-table value constructed outside its producer"
        | UnionCaseGet(_, t, _, _) | FSharpFieldGet(_, t, _) when typeName t = "Ghcp.Harness.ParsedText" || typeName t = "Ghcp.Harness.RuleTableEntry" ->
            if not parsedTextFile then addFinding context "SCRAPE.use" at.StartLine "private parser leaf or rule-table value unwrapped outside its producer"
        | TypeTest(t, _) -> if not inPrimitive then inspectRegexType context t at
        | _ -> ()
        match callShape expr with
        | Some(receiver, m, types, args) ->
            let binding = bindingName m
            if isHarnessMember m then
                match context.Primitives.TryFind binding with
                | Some entry when not (List.contains context.CurrentBinding entry.Callers) ->
                    addFinding context "SCRAPE.primitive-caller" at.StartLine (sprintf "primitive %s called from unlisted caller %s" binding context.CurrentBinding)
                | _ -> ()
            checkProvenance context expr m
            checkProcess context locals m args at
            if not inPrimitive then
                match classifyBanned m receiver types args with
                | Some api when not (isLoadException context api) -> reportUse context api at
                | None when (m.Assembly.SimpleName = "FSharp.Core" && named m "TypeOf") ->
                    for t in types do inspectRegexType context t at
                | _ -> ()
        | _ -> ()
        match expr with
        | Let((v, assigned, _), result) when not v.IsMutable ->
            walk context inPrimitive locals assigned
            locals.[v] <- assigned
            walk context inPrimitive locals result
            locals.Remove v |> ignore
        | _ ->
            for child in expr.ImmediateSubExpressions do walk context inPrimitive locals child

    let walkDeclarations context declarations =
        let rec visit = function
            | FSharpImplementationFileDeclaration.Entity(entity, nested) ->
                if entity.IsFSharpAbbreviation && typeExists regexEntity entity.AbbreviatedType then
                    reportUse context "System.Text.RegularExpressions" entity.DeclarationLocation
                for item in nested do visit item
            | FSharpImplementationFileDeclaration.MemberOrFunctionOrValue(value, args, body) ->
                let binding = bindingName value
                let inner = { context with CurrentBinding = binding }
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
                walk inner primitive.IsSome (Dictionary()) body
                if primitive.IsNone then trackByteSources inner body
            | FSharpImplementationFileDeclaration.InitAction(action) ->
                walk context false (Dictionary()) action
                trackByteSources context action
        for declaration in declarations do visit declaration
