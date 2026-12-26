namespace Ghcp.Harness

module SourceRules =
    open System
    open System.Collections.Generic
    open System.IO
    open System.IO.Enumeration
    open System.Security.Cryptography
    open System.Text
    open System.Text.Json
    open Microsoft.CodeAnalysis
    open Microsoft.CodeAnalysis.CSharp
    open Microsoft.CodeAnalysis.CSharp.Syntax
    open Microsoft.CodeAnalysis.Operations

    type Finding =
        { Rule: string; Path: string; Line: int; Column: int; Member: string; Message: string; Allowed: bool }

    let private finding rule path line memberName message : Finding =
        { Rule = rule; Path = path; Line = line; Column = 0; Member = memberName; Message = message; Allowed = false }

    let private text (name: string) (node: JsonElement) = node.GetProperty(name).GetString()

    type Kind =
        | Literal of exact: bool * values: RuleText array
        | RemovedSymbol
        | IssuePath
        | NumberFormat
        | AdapterCount
        | TestTimeout

    type Scope = Product | ChatWire | OutsideChatSlices | Protocols | OutsideJsJson | AdapterSlices | Tests
    type Witness = Excluded | IgnoreCase

    type Rule =
        { Id: string
          Kind: Kind
          Scope: Scope
          Values: string array
          Allowed: Set<string>
          Witness: Witness option }

    let read root =
        use stream = File.OpenRead(Path.Combine(root, ".harness", "source-literal-rules.json"))
        use document = JsonDocument.Parse stream
        let goalExists (goalId: string) =
            not (String.IsNullOrWhiteSpace goalId)
            && SyntaxFacts.IsValidIdentifier("Goal" + goalId)
            && (let options = EnumerationOptions(MatchCasing = MatchCasing.CaseSensitive, IgnoreInaccessible = false, AttributesToSkip = enum<FileAttributes> 0)
                Directory.EnumerateFiles(Path.Combine(root, "goals"), goalId + "-*.md", options) |> Seq.isEmpty |> not)
        let parse rule =
            let id = text "id" rule
            let values = rule.GetProperty("value")
            let kind =
                match text "kind" rule with
                | "string-literal" ->
                    Literal(rule.GetProperty("exact").GetBoolean(), [| for element in values.EnumerateArray() -> RuleText.ofSourceLiteral element |])
                | "symbol" -> RemovedSymbol
                | "issue-path-root" -> IssuePath
                | "number-format" -> NumberFormat
                | "adapter-count" -> AdapterCount
                | "test-timeout" -> TestTimeout
                | value -> invalidOp (sprintf "%s: unknown kind %s" id value)
            let scope =
                match text "scope" rule with
                | "src" -> Product
                | "chat-wire" -> ChatWire
                | "outside-chat-slices" -> OutsideChatSlices
                | "protocols" -> Protocols
                | "outside-js-json" -> OutsideJsJson
                | "adapter-slices" -> AdapterSlices
                | "tests" -> Tests
                | value -> invalidOp (sprintf "%s: unknown scope %s" id value)
            let witness =
                match rule.TryGetProperty "witness" with
                | false, _ -> None
                | true, value ->
                    match value.GetString() with
                    | "excluded" -> Some Excluded
                    | "ignore-case" -> Some IgnoreCase
                    | other -> invalidOp (sprintf "%s: unknown witness %s" id other)
            let allowed =
                rule.GetProperty("allowed").EnumerateArray()
                |> Seq.map (fun entry ->
                    let reason = text "reason" entry
                    if String.IsNullOrWhiteSpace reason then invalidOp (id + ": missing allowlist reason")
                    if kind = TestTimeout then
                        let goal =
                            match entry.TryGetProperty "goal" with
                            | true, value when value.ValueKind = JsonValueKind.String -> value.GetString()
                            | _ -> ""
                        if not (goalExists goal) then
                            invalidOp (id + ": the allowlist entry must name an existing goal ID in 'goal', not pre-0007a")
                    text "member" entry)
                |> Set.ofSeq
            let symbolNames =
                match kind with
                | Literal _ -> [||]
                | _ -> [| for element in values.EnumerateArray() -> element.GetString() |]
            { Id = id; Kind = kind; Scope = scope; Witness = witness; Allowed = allowed; Values = symbolNames }

        let rules = document.RootElement.EnumerateArray() |> Seq.map parse |> Seq.toArray
        if rules.Length = 0 || (rules |> Array.distinctBy (fun rule -> rule.Id)).Length <> rules.Length then
            invalidOp "source-literal-rules.json must declare nonempty, unique rule IDs"
        rules

    let private directoryParts path =
        let rec ancestors (directory: string) names =
            if String.IsNullOrEmpty directory then names
            else ancestors (Path.GetDirectoryName directory) (Path.GetFileName directory :: names)
        ancestors (Path.GetDirectoryName(path: string)) []

    let private featureSlice path =
        match directoryParts path with
        | "src" :: "Ghcp" :: "Features" :: slice :: _ -> slice
        | _ -> ""

    let inTests path =
        match directoryParts path with
        | "tests" :: _ :: _ -> true
        | _ -> false

    let within scope path =
        let slice = featureSlice path
        match scope with
        | Product -> true
        | ChatWire -> slice = "CopilotChatWire"
        | OutsideChatSlices -> slice <> "CopilotChatWire" && slice <> "OpenAiChatProtocol"
        | Protocols -> FileSystemName.MatchesSimpleExpression("*Protocol".AsSpan(), slice.AsSpan(), ignoreCase = false)
        | OutsideJsJson ->
            match directoryParts path with
            | "src" :: "Ghcp" :: "Kernel" :: "JsJson" :: _ -> false
            | _ -> true
        | AdapterSlices ->
            FileSystemName.MatchesSimpleExpression("*Protocol".AsSpan(), slice.AsSpan(), ignoreCase = false)
            || FileSystemName.MatchesSimpleExpression("*Wire".AsSpan(), slice.AsSpan(), ignoreCase = false)
        | Tests -> inTests path

    let private memberName (model: SemanticModel) (node: SyntaxNode) =
        match model.GetEnclosingSymbol node.SpanStart with
        | null -> ""
        | symbol -> symbol.ToDisplayString()

    let at rule path (node: SyntaxNode) containing message =
        let start = node.GetLocation().GetLineSpan().StartLinePosition
        { finding rule path (start.Line + 1) containing message with Column = start.Character + 1 }

    let private valueOf (node: SyntaxNode) =
        match node with
        | :? LiteralExpressionSyntax as value when value.IsKind SyntaxKind.StringLiteralExpression || value.IsKind SyntaxKind.Utf8StringLiteralExpression ->
            ValueSome value.Token
        | :? InterpolatedStringTextSyntax as value -> ValueSome value.TextToken
        | _ -> ValueNone

    let private matches (values: RuleText array) ignoreCase exact (value: ParsedText) =
        match exact, ignoreCase with
        | true, false -> values |> Array.exists (fun text -> ParsedText.equals(value, text))
        | true, true -> values |> Array.exists (fun text -> ParsedText.equals(value, text, StringComparison.OrdinalIgnoreCase))
        | false, false -> values |> Array.exists (fun text -> ParsedText.contains(value, text))
        | false, true -> values |> Array.exists (fun text -> ParsedText.containsIgnoreCase(value, text))

    let rec private withoutParens (expression: ExpressionSyntax) =
        match expression with
        | :? ParenthesizedExpressionSyntax as parens -> withoutParens parens.Expression
        | _ -> expression

    let private singleCollectionElement argument =
        let singleInitializer (initializer: InitializerExpressionSyntax) =
            if not (isNull initializer) && initializer.Expressions.Count = 1 then ValueSome initializer.Expressions[0] else ValueNone

        match withoutParens argument with
        | :? CollectionExpressionSyntax as collection when collection.Elements.Count = 1 ->
            match collection.Elements[0] with
            | :? ExpressionElementSyntax as element -> ValueSome element.Expression
            | _ -> ValueNone
        | :? ArrayCreationExpressionSyntax as array -> singleInitializer array.Initializer
        | :? ImplicitArrayCreationExpressionSyntax as array -> singleInitializer array.Initializer
        | _ -> ValueNone

    let private issuePath (model: SemanticModel) path (argument: ArgumentSyntax) =
        match model.GetOperation argument with
        | :? IArgumentOperation as bound when not (isNull bound.Parameter) && bound.Parameter.Name = "path" ->
            match singleCollectionElement argument.Expression with
            | ValueSome expression ->
                let element = withoutParens expression
                if model.GetConstantValue(element).HasValue then ValueNone
                else
                    match model.GetSymbolInfo(element).Symbol with
                    | :? IParameterSymbol | :? ILocalSymbol ->
                        ValueSome(at "issue-path-root" path argument (memberName model argument) "append the element to the incoming issue path")
                    | null -> ValueSome(at "unbound" path element (memberName model element) "cannot bind the issue path element")
                    | _ -> ValueNone
            | ValueNone -> ValueNone
        | _ -> ValueNone

    let private simpleName (expression: ExpressionSyntax) =
        match withoutParens expression with
        | :? SimpleNameSyntax as name -> name.Identifier.ValueText
        | :? MemberAccessExpressionSyntax as access -> access.Name.Identifier.ValueText
        | :? MemberBindingExpressionSyntax as access -> access.Name.Identifier.ValueText
        | _ -> ""

    let private stringBuilderSinks = set [ "Append"; "AppendLine"; "AppendFormat"; "AppendJoin"; "Insert" ]
    let private writerSinks = set [ "Write"; "WriteLine"; "WriteAsync"; "WriteLineAsync"; "WriteLineNoTabs" ]
    let private jsonSinks = set [ "WriteNumber"; "WriteNumberValue"; "WriteRawValue" ]
    let private sinkNames =
        Set.unionMany [ stringBuilderSinks; writerSinks; jsonSinks
                        set [ "ToString"; "TryFormat"; "Format"; "Concat"; "Join"; "AppendFormatted" ] ]

    let private isSinkName name = sinkNames.Contains name

    let private fullName (t: ITypeSymbol) = if isNull t then "" else t.ToDisplayString()

    let private recFloatType (t: ITypeSymbol) =
        let t =
            match t with
            | :? INamedTypeSymbol as named when named.OriginalDefinition.SpecialType = SpecialType.System_Nullable_T -> named.TypeArguments[0]
            | _ -> t
        if isNull t then false
        else
            match t.SpecialType with
            | SpecialType.System_Double | SpecialType.System_Single | SpecialType.System_Decimal -> true
            | _ ->
                match fullName t with
                | "System.Half" | "System.Runtime.InteropServices.NFloat" -> true
                | _ -> false

    let rec private inheritsFrom name (t: INamedTypeSymbol) =
        not (isNull t) && (fullName t = name || inheritsFrom name t.BaseType)

    let private writesNumber name (method: IMethodSymbol) =
        match fullName method.ContainingType with
        | "System.Text.StringBuilder" -> stringBuilderSinks.Contains name
        | "string" -> name = "Concat" || name = "Format" || name = "Join"
        | "System.Convert" -> name = "ToString"
        | "System.Console" -> name = "Write" || name = "WriteLine"
        | "System.Buffers.Text.Utf8Formatter" -> name = "TryFormat"
        | "System.Text.Json.Utf8JsonWriter" -> jsonSinks.Contains name
        | "System.Runtime.CompilerServices.DefaultInterpolatedStringHandler" -> name = "AppendFormatted"
        | _ -> writerSinks.Contains name && inheritsFrom "System.IO.TextWriter" method.ContainingType

    let private conditionalReceiver (call: InvocationExpressionSyntax) =
        let mutable parent = call.Parent
        while not (isNull parent) && not (parent :? ConditionalAccessExpressionSyntax) do
            parent <- parent.Parent
        match parent with
        | :? ConditionalAccessExpressionSyntax as access -> access.Expression
        | _ -> null

    let private numberFindings (model: SemanticModel) path (node: SyntaxNode) =
        let floating (expression: ExpressionSyntax) = not (isNull expression) && recFloatType (model.GetTypeInfo(expression).Type)
        let here id form (site: SyntaxNode) = at id path site (memberName model site) form

        seq {
            match node with
            | :? InvocationExpressionSyntax as call ->
                let name = simpleName call.Expression
                if isSinkName name then
                    match model.GetSymbolInfo(call).Symbol with
                    | :? IMethodSymbol as method ->
                        let receiver =
                            match withoutParens call.Expression with
                            | :? MemberAccessExpressionSyntax as access -> access.Expression
                            | :? MemberBindingExpressionSyntax -> conditionalReceiver call
                            | _ -> null
                        if (name = "ToString" || name = "TryFormat") && floating receiver then
                            yield here "number-format" "floating-point receiver" call
                        if writesNumber name method then
                            for argument in call.ArgumentList.Arguments do
                                if floating argument.Expression then
                                    yield here "number-format" "floating-point argument to text sink" argument.Expression
                    | _ -> yield here "unbound" ("cannot bind invocation " + name) call
            | :? BinaryExpressionSyntax as binary when binary.IsKind SyntaxKind.AddExpression ->
                let result = model.GetTypeInfo(binary).Type
                if not (isNull result) && result.SpecialType = SpecialType.System_String && (floating binary.Left || floating binary.Right) then
                    yield here "number-format" "floating-point string concatenation" binary
            | :? InterpolationSyntax as interpolation when floating interpolation.Expression ->
                yield here "number-format" "floating-point interpolation" interpolation
            | _ -> ()

            match node with
            | :? ExpressionSyntax as expression ->
                let info = model.GetTypeInfo expression
                if recFloatType info.Type then
                    match fullName info.ConvertedType with
                    | "object" | "System.IFormattable" | "System.ISpanFormattable" | "System.IUtf8SpanFormattable" ->
                        let conversion = model.GetConversion expression
                        if conversion.IsImplicit && conversion.IsBoxing then
                            yield here "number-format" "implicit floating-point boxing" expression
                    | _ -> ()
            | _ -> ()
        }

    let private removedSymbols (model: SemanticModel) path (target: ISymbol array) (node: SyntaxNode) =
        let isTarget symbol = not (isNull symbol) && (target |> Array.exists (fun entry -> SymbolEqualityComparer.Default.Equals(entry, symbol)))
        match node with
        | :? SimpleNameSyntax as name when target |> Array.exists (fun t -> t.Name = name.Identifier.ValueText) ->
            if isTarget (model.GetSymbolInfo(name).Symbol) then ValueSome (at "removed-symbol" path node "" ("obsolete reference " + name.Identifier.ValueText))
            else ValueNone
        | _ -> ValueNone

    let private typeOfMember (compilation: CSharpCompilation) (target: string) =
        // The rule names a fully qualified member. Roslyn parses the qualified name and binds
        // its owning type; the terminal identifier is the exact metadata member name.
        match SyntaxFactory.ParseName target with
        | :? QualifiedNameSyntax as name when not name.ContainsDiagnostics ->
            match compilation.GetTypeByMetadataName(name.Left.ToString()) with
            | null -> [||]
            | owner -> owner.GetMembers(name.Right.Identifier.ValueText) |> Seq.toArray
        | _ -> invalidOp ("expected a qualified member name: " + target)

    let private checkAdapters (compilation: CSharpCompilation) (rule: Rule) trees =
        let bindings = ResizeArray<Finding>()
        let instances = Dictionary<string * string, HashSet<ISymbol>>()
        let seen = HashSet<ISymbol>(SymbolEqualityComparer.Default)
        let adapterTypes = rule.Values |> Array.map compilation.GetTypeByMetadataName

        for path, (tree: SyntaxTree) in trees do
            let model = compilation.GetSemanticModel(tree, ignoreAccessibility = false)
            for node in tree.GetRoot().DescendantNodes() do
                match node with
                | :? TypeDeclarationSyntax as declaration ->
                    if not (isNull declaration.BaseList) then
                        for item in declaration.BaseList.Types do
                            let bound = model.GetTypeInfo(item.Type).Type
                            if isNull bound || bound.TypeKind = TypeKind.Error then
                                bindings.Add(at "unbound" path item "" "cannot bind an adapter base type or interface")

                    let declared = model.GetDeclaredSymbol declaration
                    if not (isNull declared) && not declared.IsAbstract && declared.TypeKind <> TypeKind.Interface && seen.Add declared then
                        let slice = featureSlice path
                        for adapter in adapterTypes do
                            if not (isNull adapter) && declared.AllInterfaces |> Seq.exists (fun t -> SymbolEqualityComparer.Default.Equals(t.OriginalDefinition, adapter)) then
                                let key = adapter.Name, slice
                                match instances.TryGetValue key with
                                | true, types -> types.Add declared |> ignore
                                | false, _ ->
                                    let types = HashSet<ISymbol>(SymbolEqualityComparer.Default)
                                    types.Add declared |> ignore
                                    instances.Add(key, types)
                | _ -> ()

        let expected =
            [| "IInboundConversationAdapter", "OpenAiChatProtocol"; "IInboundConversationAdapter", "AnthropicMessagesProtocol"
               "IInboundConversationAdapter", "OpenAiResponsesProtocol"
               "IOutboundConversationWire", "CopilotChatWire"; "IOutboundConversationWire", "CopilotMessagesWire"
               "IOutboundConversationWire", "CopilotResponsesWire" |]
        [| yield! bindings
           for (contract, slice) as key in expected do
               let actual = match instances.TryGetValue key with true, types -> types.Count | _ -> 0
               if actual <> 1 then
                   yield finding rule.Id ("src/Ghcp/Features/" + slice) 0 "" (sprintf "expected one %s, found %d" contract actual)
           for KeyValue((contract, slice) as key, types) in instances do
               if not (Array.contains key expected) then
                   yield finding rule.Id ("src/Ghcp/Features/" + slice) 0 "" (sprintf "unexpected %s implementations: %d" contract types.Count) |]

    let private timeoutFindings (model: SemanticModel) path (node: SyntaxNode) =
        let rec hasAttribute name (symbol: INamedTypeSymbol) =
            not (isNull symbol) && (fullName symbol = name || hasAttribute name symbol.BaseType)
        let attributes name (symbol: ISymbol) =
            symbol.GetAttributes() |> Seq.filter (fun attribute -> hasAttribute name attribute.AttributeClass)
        let timeoutAttrs (symbol: ISymbol) = attributes "TUnit.Core.TimeoutAttribute" symbol
        let rec classTimeout (symbol: INamedTypeSymbol) =
            if isNull symbol then None
            else timeoutAttrs symbol |> Seq.tryHead |> Option.orElseWith (fun () -> classTimeout symbol.BaseType)

        match node with
        | :? MethodDeclarationSyntax as method ->
            let symbol = model.GetDeclaredSymbol method
            if isNull symbol || (attributes "TUnit.Core.TestAttribute" symbol |> Seq.isEmpty) then ValueNone
            else
                let here kind = ValueSome(at "test-timeout" path node (symbol.ToDisplayString()) kind)
                match timeoutAttrs symbol |> Seq.tryHead |> Option.orElseWith (fun () -> classTimeout symbol.ContainingType) with
                | None -> here "missing"
                | Some timeout ->
                    match timeout.ConstructorArguments |> Seq.tryHead with
                    | Some value when (match value.Value with :? int as ms -> ms > 10_000 | _ -> false) -> here "over"
                    | _ -> ValueNone
        | :? InvocationExpressionSyntax as call ->
            let name = simpleName call.Expression
            if name <> "Sleep" && name <> "Delay" then ValueNone
            else
                match model.GetOperation call with
                | :? IInvocationOperation as operation ->
                    let method = operation.TargetMethod
                    let parameterType (p: IParameterSymbol) = fullName p.Type
                    let sleep =
                        match fullName method.ContainingType, method.Name with
                        | "System.Threading.Thread", "Sleep" -> true
                        | "System.Threading.Tasks.Task", "Delay" ->
                            let parameters = method.Parameters
                            let infinite =
                                parameters.Length = 2 && parameters[0].Type.SpecialType = SpecialType.System_Int32
                                && parameterType parameters[1] = "System.Threading.CancellationToken"
                                && (operation.Arguments |> Seq.exists (fun arg ->
                                    arg.Parameter.Ordinal = 0 && arg.Value.ConstantValue.HasValue && Object.Equals(arg.Value.ConstantValue.Value, -1)))
                            not infinite && not (parameters |> Seq.exists (fun p -> parameterType p = "System.TimeProvider"))
                        | _ -> false
                    if sleep then ValueSome(at "test-timeout" path node (memberName model node) "sleep") else ValueNone
                | _ -> ValueNone
        | _ -> ValueNone

    type RuleCount = { Id: string; Files: int; Matches: int; Allowed: int; Witness: int }

    type Result = { Findings: Finding array; Counts: RuleCount array }

    let scopedDigest (trees: (string * SyntaxTree) array) =
        trees |> Seq.map fst |> Seq.distinct |> Seq.sort |> String.concat "\n" |> Encoding.UTF8.GetBytes |> SHA256.HashData |> Convert.ToHexStringLower

    let scanProjects (projects: (CSharpCompilation * (string * SyntaxTree) array) array) (rules: Rule array) =
        let paths =
            [| for compilation, trees in projects do
                   for path, tree in trees do
                       yield path, (compilation, tree) |]
            |> Array.sortBy fst
        let findings = ResizeArray<Finding>()
        let counts = ResizeArray<RuleCount>()

        for rule in rules do
            let scopedPaths = paths |> Array.filter (fst >> within rule.Scope)
            let matched = ResizeArray<Finding>()
            let mutable witness = 0
            if rule.Kind = AdapterCount then
                for compilation, candidates in scopedPaths |> Array.groupBy (snd >> fst) do
                    matched.AddRange(checkAdapters compilation rule (candidates |> Array.map (fun (path, (_, tree)) -> path, tree)))
            else
                let targets = Dictionary<CSharpCompilation, ISymbol array>()
                if rule.Kind = RemovedSymbol then
                    for compilation, trees in projects do
                        let symbols = typeOfMember compilation rule.Values[0]
                        targets.Add(compilation, symbols)
                        for symbol in symbols do
                            for declaration in symbol.DeclaringSyntaxReferences do
                                match trees |> Array.tryPick (fun (path, tree) -> if tree = declaration.SyntaxTree then Some path else None) with
                                | Some path when within rule.Scope path ->
                                    matched.Add(at rule.Id path (declaration.GetSyntax()) "" ("obsolete declaration " + symbol.Name))
                                | _ -> ()
                for path, (compilation, tree) in paths do
                    let inScope = within rule.Scope path
                    let scanWitness =
                        match rule.Witness with
                        | Some Excluded -> not inScope
                        | Some IgnoreCase -> inScope
                        | None -> false
                    if inScope || scanWitness then
                        let mutable model = Unchecked.defaultof<SemanticModel>
                        let semantic () =
                            if isNull model then model <- compilation.GetSemanticModel(tree, ignoreAccessibility = false)
                            model

                        for node in tree.GetRoot().DescendantNodes() do
                            match rule.Kind with
                            | Literal(exact, values) ->
                                match valueOf node with
                                | ValueSome token ->
                                    let value = ParsedText.ofSyntaxValueText token
                                    if scanWitness && matches values (rule.Witness = Some IgnoreCase) exact value then witness <- witness + 1
                                    if inScope && matches values false exact value then matched.Add(at rule.Id path node "" token.ValueText)
                                | _ -> ()
                            | IssuePath ->
                                match node with
                                | :? ArgumentSyntax as argument ->
                                    match issuePath (semantic ()) path argument with
                                    | ValueSome result -> matched.Add result
                                    | _ -> ()
                                | _ -> ()
                            | NumberFormat -> matched.AddRange(numberFindings (semantic ()) path node)
                            | TestTimeout when (node :? MethodDeclarationSyntax) || (node :? InvocationExpressionSyntax) ->
                                match timeoutFindings (semantic ()) path node with
                                | ValueSome result -> matched.Add result
                                | _ -> ()
                            | RemovedSymbol when targets[compilation].Length > 0 ->
                                match removedSymbols (semantic ()) path targets[compilation] node with
                                | ValueSome result -> matched.Add result
                                | _ -> ()
                            | _ -> ()

                if rule.Id = "gpt5-literal" then
                    for path, (_, tree) in scopedPaths do
                        for token in tree.GetRoot().DescendantTokens() do
                            if token.IsKind SyntaxKind.IdentifierToken && (token.ValueText = "gpt5" || token.ValueText = "gpt_5") then
                                let line = token.GetLocation().GetLineSpan().StartLinePosition.Line + 1
                                matched.Add(finding rule.Id path line "" ("forbidden identifier " + token.ValueText))

            if scopedPaths.Length = 0 || (rule.Witness.IsSome && witness = 0) then
                findings.Add(finding "empty-scope" "" 0 "" (sprintf "%s: %d scope files, %d reach witnesses" rule.Id scopedPaths.Length witness))

            let mutable allowed = 0
            let actual = matched |> Seq.distinct |> Seq.toArray
            for item in actual do
                let canAllow =
                    item.Rule = rule.Id && rule.Allowed.Contains item.Member
                    && (rule.Kind <> TestTimeout || item.Message = "over")
                    && (rule.Kind <> IssuePath || (actual |> Array.sumBy (fun other -> if other.Member = item.Member && other.Rule = item.Rule then 1 else 0)) = 1)
                let item = if canAllow then { item with Allowed = true } else item
                if item.Allowed then allowed <- allowed + 1
                findings.Add item
            counts.Add { Id = rule.Id; Files = scopedPaths |> Seq.distinctBy fst |> Seq.length; Matches = actual.Length; Allowed = allowed; Witness = witness }

        { Findings = findings.ToArray(); Counts = counts.ToArray() }

    let scan compilation trees rules = scanProjects [| compilation, trees |] rules
