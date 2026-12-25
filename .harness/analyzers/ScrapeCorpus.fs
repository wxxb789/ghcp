namespace Ghcp.Harness

open System
open System.Collections.Generic
open FSharp.Compiler.Symbols
open FSharp.Compiler.Symbols.FSharpExprPatterns
open FSharp.Compiler.Text
open ScrapeModel
open ScrapePrimitives

/// The corpus harness's own gates, split out of ScrapeBody.fs to keep both files under the LOC bound: the message
/// formatter allowlist and the guard's terminal finding sink, the JSON leaf bridge's decoded-argument shape, and the
/// escaped-document re-read. The members are internal to the analyzer assembly.
module ScrapeCorpus =

    /// The framework assemblies that declare the gated parsers and the BCL message formatters. A harness file may
    /// take a `System.*` namespace, but its symbols then belong to the harness assembly and never match here.
    let frameworkAssemblies =
        set [ "System.Runtime"; "System.Private.CoreLib"; "System.Private.Uri"; "System.Net.Mail"; "System.Memory"
              "System.Text.Json"; "netstandard" ]
    let frameworkSymbol (m: MemberFacts) = frameworkAssemblies.Contains m.Symbol.Assembly.SimpleName

    /// Which reviewed consumer an expression position admits: a gated parser's text or the redaction substitution
    /// key, the message argument of the guard's finding constructor, the document that reassembles an escaped leaf,
    /// or an element of the findings list the guard's finding is added to.
    [<Struct>]
    type InputPosition =
        { Span: bool
          Unwrap: bool
          Display: bool
          Document: bool
          Finding: bool }
    let noPosition = { Span = false; Unwrap = false; Display = false; Document = false; Finding = false }
    let gatedPosition = { noPosition with Span = true; Unwrap = true }
    let displayPosition = { noPosition with Display = true }
    let findingPosition = { noPosition with Finding = true }
    /// The bridge's declared parser value: the one source of a decoded string.
    let elementParameter (context: DetectionContext) =
        context.Parameters |> List.tryFind (fun parameter -> typeName parameter.FullType = "System.Text.Json.JsonElement")
    /// The JSON leaf bridge wraps a string the parser itself decoded: the `GetString` value or `Name` property of the
    /// `JsonElement` parameter it was given, through `Option.ofObj` and `Option.defaultValue ""` only. A literal, an
    /// assembled argument, a call to another function, a foreign element or a foreign property all fail.
    let jsonLeafInput (context: DetectionContext) (lookup: FSharpExpr -> FSharpExpr) (expr: FSharpExpr) =
        let element = elementParameter context
        let bindings = Dictionary<FSharpMemberOrFunctionOrValue, FSharpExpr>()
        let decoded = ref false
        let accepted = ref true
        let isDeclared (value: FSharpExpr) =
            match value with
            | Value v -> element |> Option.exists (fun declared -> v.IsEffectivelySameAs declared)
            | _ -> false
        let fromParameter (value: FSharpExpr) = lookup value |> isDeclared
        // A `for` loop over `EnumerateObject()` binds its variable to the parser's own enumeration.
        let propertyOfParameter (value: FSharpExpr) =
            match lookup value with
            | Call(Some source, enumerate, _, _, _) when named enumerate "EnumerateObject" -> fromParameter source
            | _ -> false
        let rec constant (value: FSharpExpr) =
            match value with
            | Const((:? string as text), _) -> Some text
            | Value v -> match bindings.TryGetValue v with true, bound -> constant bound | _ -> None
            | Coerce(_, inner) | DebugPoint(_, inner) -> constant inner
            | _ -> None
        let appliedTo (applied: FSharpMemberOrFunctionOrValue) (value: FSharpExpr) =
            match value with
            | Value v -> v.IsEffectivelySameAs applied
            | _ -> false
        /// `x |> Option.ofObj` and `x |> Option.defaultValue ""` compile to a pipe whose function operand is the lambda
        /// the partial application expands to; anything else in that position is a call to user code.
        let rec optionApplication (fn: FSharpExpr) : bool option =
            match fn with
            | Let((v, assigned, _), rest) ->
                bindings.[v] <- assigned
                optionApplication rest
            | Lambda(applied, body) ->
                let rec strip (current: FSharpExpr) =
                    match current with
                    | Let((v, assigned, _), rest) ->
                        bindings.[v] <- assigned
                        strip rest
                    | _ -> current
                match strip body with
                | Call(None, m, _, _, [ value ]) when isFSharpCore m && named m "OfObj" -> Some(appliedTo applied value)
                | Call(None, m, _, _, [ fallback; value ]) when isFSharpCore m && named m "DefaultValue" ->
                    Some(appliedTo applied value && constant fallback = Some "")
                | _ -> None
            | _ -> None
        let rec audit (current: FSharpExpr) =
            match callShape current with
            | Some(Some source, m, _, _) when calls m "System.Text.Json.JsonElement" "GetString" && typeName source.Type = "System.Text.Json.JsonElement" ->
                if fromParameter source then decoded.Value <- true else accepted.Value <- false
            | Some(Some source, m, _, _) when calls m "System.Text.Json.JsonProperty" "get_Name" && typeName source.Type = "System.Text.Json.JsonProperty" ->
                if propertyOfParameter source then decoded.Value <- true else accepted.Value <- false
            | Some(None, m, _, args) when isFSharpCore m && named m "op_PipeRight" ->
                match args with
                | [ value; fn ] ->
                    match optionApplication fn with
                    | Some true -> audit value
                    | _ -> accepted.Value <- false
                | _ -> accepted.Value <- false
            | Some(None, m, _, args) when isFSharpCore m && named m "op_PipeLeft" ->
                match args with
                | [ fn; value ] ->
                    match optionApplication fn with
                    | Some true -> audit value
                    | _ -> accepted.Value <- false
                | _ -> accepted.Value <- false
            | Some _ -> accepted.Value <- false
            | None ->
                match current with
                | Coerce(_, inner) | DebugPoint(_, inner) -> audit inner
                | Const((:? string as value), _) when value <> "" -> accepted.Value <- false
                | _ -> current.ImmediateSubExpressions |> List.iter audit
        audit (lookup expr)
        decoded.Value && accepted.Value
    /// FCS appends a unit argument to property getters; it is not a source-level argument.
    let sourceArgs (args: FSharpExpr list) =
        args |> List.filter (fun argument -> typeName argument.Type <> "Microsoft.FSharp.Core.Unit")

    /// The framework's own `Dispose`, on the document itself: a harness function that happens to be called `Dispose`
    /// takes the document as an argument and says nothing about what it does with it.
    let isFrameworkDispose (m: MemberFacts) =
        frameworkSymbol m && (m.Owner = "System.IDisposable" || m.Owner = "System.Text.Json.JsonDocument") && m.IsNamed "Dispose"
    /// The variable a dispose call disposes, looked through the unboxing and the interface cast a `use` binding emits.
    let rec disposedVariable (expr: FSharpExpr) =
        match expr with
        | Coerce(_, inner) -> disposedVariable inner
        | Call(None, m, _, _, [ argument ]) when isFSharpCore m && named m "UnboxGeneric" -> disposedVariable argument
        | Value v -> Some v
        | _ -> None
    let disposes (variable: FSharpMemberOrFunctionOrValue) (expr: FSharpExpr) =
        match expr with
        | Call(Some receiver, m, _, _, []) when isFrameworkDispose (memberFacts m) ->
            disposedVariable receiver |> Option.exists (fun v -> v.IsEffectivelySameAs variable)
        | _ -> false
    /// The null check the compiler emits in front of a `use` binding's dispose call.
    let nullChecks (variable: FSharpMemberOrFunctionOrValue) (expr: FSharpExpr) =
        match expr with
        | TypeTest(_, operand) -> disposedVariable operand |> Option.exists (fun v -> v.IsEffectivelySameAs variable)
        | Call(None, m, _, _, args) when named m "isNull" || named m "op_Equality" || named m "op_Inequality" ->
            args |> List.exists (fun argument -> disposedVariable argument |> Option.exists (fun v -> v.IsEffectivelySameAs variable))
        | _ -> false
    /// The reassembled document reaches only `ParsedText.ofJsonString document.RootElement`, plus the null-guarded
    /// disposal its `use` binding emits. Any other read of the document, in the disposal's condition included, is a
    /// use that can carry the escaped text elsewhere.
    let reReadOnly (variable: FSharpMemberOrFunctionOrValue) (result: FSharpExpr) =
        let mutable approved = false
        let mutable other = 0
        let rec scan (expr: FSharpExpr) =
            match expr with
            | Call(None, m, _, _, args) when calls m "Ghcp.Harness.ParsedText" "ofJsonString" ->
                match sourceArgs args with
                | [ Call(Some(Value v), getter, _, _, rootArgs) ] when
                    named getter "get_RootElement" && typeName getter.ReturnParameter.Type = "System.Text.Json.JsonElement"
                    && (sourceArgs rootArgs).IsEmpty
                    && v.IsEffectivelySameAs variable -> approved <- true
                | _ -> expr.ImmediateSubExpressions |> List.iter scan
            // The `use` binding's disposal: the compiler's null check on the variable, then its dispose call.
            | IfThenElse(condition, yes, no) when nullChecks variable condition && (disposes variable yes || disposes variable no) ->
                scan (if disposes variable yes then no else yes)
            | Coerce(_, inner) | DebugPoint(_, inner) -> scan inner
            | Value v when v.IsEffectivelySameAs variable -> other <- other + 1
            | _ -> expr.ImmediateSubExpressions |> List.iter scan
        scan result
        approved && other = 0

    /// The sink's own body: a record construction that stores every parameter, and the message in the record's
    /// message field. A body that returns the message, concatenates it or stores it anywhere else leaves it readable.
    let checkSinkBody context (parameters: FSharpMemberOrFunctionOrValue list) (body: FSharpExpr) =
        let rec plain (expr: FSharpExpr) =
            match expr with
            | Coerce(_, inner) | DebugPoint(_, inner) -> plain inner
            | _ -> expr
        let stored =
            match plain body with
            | NewRecord(t, values) ->
                let fields = t.TypeDefinition.FSharpFields |> Seq.map (fun field -> field.Name) |> List.ofSeq
                let slots =
                    values
                    |> List.mapi (fun index value ->
                        match plain value with
                        | Value v -> parameters |> List.tryFind (v.IsEffectivelySameAs) |> Option.map (fun parameter -> index, parameter)
                        | _ -> None)
                if slots |> List.forall Option.isSome && slots.Length = fields.Length && slots.Length = parameters.Length then
                    Some(fields, slots |> List.choose id)
                else None
            | _ -> None
        let message =
            match stored with
            | Some(fields, slots) ->
                match List.tryLast parameters with
                | Some last ->
                    slots
                    |> List.tryFind (fun (_, parameter) -> parameter.IsEffectivelySameAs last)
                    |> Option.exists (fun (index, _) -> index < fields.Length && fields.[index] = corpusMessageField)
                | None -> false
            | None -> false
        if not message then
            addFinding context "SCRAPE.primitive-consumer" body.Range.StartLine
                "the guard's finding constructor must build its finding record with the message stored in the record's message field"
    /// The object enumeration of the bridge's own parser value: the only source a `for` loop's variable may have.
    let parserEnumeration (element: FSharpMemberOrFunctionOrValue option) (lookup: FSharpExpr -> FSharpExpr) (expr: FSharpExpr) : FSharpExpr option =
        let rec unwrap (value: FSharpExpr) =
            match value with
            | Coerce(_, inner) | DebugPoint(_, inner) -> unwrap inner
            | _ -> value
        match unwrap expr with
        | Call(Some source, enumerate, _, _, _) when named enumerate "EnumerateObject" ->
            match lookup source with
            | Value v when element |> Option.exists (fun declared -> v.IsEffectivelySameAs declared) -> Some(unwrap expr)
            | _ -> None
        | _ -> None
