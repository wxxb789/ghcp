namespace Ghcp.Harness

open System
open System.Collections.Generic
open FSharp.Compiler.Symbols
open FSharp.Compiler.Symbols.FSharpExprPatterns
open FSharp.Compiler.Text
open ScrapeModel
open ScrapePrimitives

module ScrapeBody =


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

    let private isCharSpan (t: FSharpType) =
        let name = typeName t
        (name = "System.ReadOnlySpan`1" || name = "System.Span`1") && typeExists (fun entity -> entityName entity = "System.Char") t

    /// `AsSpan` or the implicit string -> char-span conversion of one whole string.
    let private textAdapter (m: MemberFacts) (args: FSharpExpr list) =
        let wholeString = match args with [value] -> typeName value.Type = "System.String" | _ -> false
        frameworkAssembly m.Symbol && wholeString
        && ((m.Owner = "System.MemoryExtensions" && m.IsNamed "AsSpan")
            || (m.Owner = "System.String" && m.IsNamed "op_Implicit" && isCharSpan m.Symbol.ReturnParameter.Type))

    /// `+` or `String.Concat` over whole strings: the one way a gated parser's text argument is assembled.
    let private textAssembly (m: MemberFacts) =
        (m.Owner = "System.String" && m.IsNamed "Concat")
        || (m.Owner = "Microsoft.FSharp.Core.Operators" && m.IsNamed "op_Addition" && isFSharpCore m.Symbol)

    /// Parsers that may receive the one parsed text unwrap as their text argument; every one takes it first.
    let private gatedParsers =
        set [ "System.Uri.TryCreate"; "System.Net.Mail.MailAddress.TryCreate"; "System.Convert.FromBase64String"
              "System.Convert.FromHexString"; "System.Convert.TryFromHexString"; "System.Convert.TryFromBase64String"
              "System.Buffers.Text.Base64Url.DecodeFromChars"; "System.Buffers.Text.Base64Url.TryDecodeFromChars"
              "System.Buffers.Text.Base64Url.IsValid"; "System.Version.TryParse"; "System.Double.TryParse"
              "System.Text.Json.JsonDocument.Parse" ]

    /// Message formatting: the only consumers of the displayed leaf.
    let private messageFormats =
        set [ "Microsoft.FSharp.Core.ExtraTopLevelOperators.PrintFormatToString"
              "Microsoft.FSharp.Core.ExtraTopLevelOperators.PrintFormatToStringThen"
              "Microsoft.FSharp.Core.ExtraTopLevelOperators.PrintFormatToStringThenFail"
              "Microsoft.FSharp.Core.PrintfModule.PrintFormatToStringThen"
              "Microsoft.FSharp.Core.PrintfModule.PrintFormatToStringThenFail"
              "System.String.Format"; "System.Text.StringBuilder.Append"; "System.Text.StringBuilder.AppendLine"
              "ScrapeModel.report" ]

    let private printfFormatTypes =
        set [ "Microsoft.FSharp.Core.PrintfFormat`4"; "Microsoft.FSharp.Core.PrintfFormat`5" ]

    let private isMessageFormat (info: MemberFacts) (args: FSharpExpr list) =
        let identity = if info.InHarness then bindingName info else info.Owner + "." + info.CompiledName
        messageFormats.Contains identity
        || printfFormatTypes.Contains info.Owner
        || args |> List.exists (fun arg -> printfFormatTypes.Contains(typeName arg.Type))

    /// A printf call whose format value is already built; the printer it returns is applied to the arguments.
    let rec private isPrintfCall (expr: FSharpExpr) =
        match expr with
        // The printer is bound to a local before it is applied, so look through the binding.
        | Let((_, assigned, _), _) -> isPrintfCall assigned
        | Call(None, _, _, _, args) | CallWithWitnesses(None, _, _, _, _, args) ->
            args |> List.exists (fun arg -> printfFormatTypes.Contains(typeName arg.Type))
        | _ -> false

    /// Which reviewed consumer an expression position admits: a gated parser's text, or a message format.
    [<Struct>]
    type private InputPosition =
        { Span: bool
          Unwrap: bool
          Display: bool }

    let private noPosition = { Span = false; Unwrap = false; Display = false }
    let private gatedPosition = { Span = true; Unwrap = true; Display = false }
    let private displayPosition = { Span = false; Unwrap = false; Display = true }

    let private inspectCall context caller inPrimitive (position: InputPosition) locals (m: MemberFacts) receiver types args (at: range) =
        let binding = if m.InHarness then bindingName m else ""
        if m.InHarness then
            match context.Primitives.TryFind binding with
            | Some entry when caller = "" || not (List.contains caller entry.Callers) ->
                if context.Goal0007bPrimitives
                   && goal0007bPrimitiveFiles.Contains context.FilePath
                   && goal0007bPrimitiveBindings.Contains binding then
                    ()
                elif binding = "ParsedText.length" && goal0007bPrimitiveFiles.Contains context.FilePath then
                    ()
                else
                    addFinding context "SCRAPE.primitive-caller" at.StartLine (sprintf "primitive %s called from unlisted caller %s" binding (if caller = "" then context.CurrentBinding else caller))
            | _ -> ()
            // The leaf's realized text leaves the typed world only through these two reviewed consumers.
            if binding = "ParsedText.toParserInput" && not position.Unwrap then
                addFinding context "SCRAPE.primitive-consumer" at.StartLine "the parsed text unwrap is accepted only as the text argument of a gated parser"
            elif binding = "ParsedText.display" && not position.Display then
                addFinding context "SCRAPE.primitive-consumer" at.StartLine "displayed parsed text is accepted only as a message-formatting argument"
            elif binding = "ParsedText.length" && not (goal0007bPrimitiveFiles.Contains context.FilePath) then
                addFinding context "SCRAPE.primitive-consumer" at.StartLine "the parsed text length is accepted only in the corpus harness files"
        checkProvenance context caller binding at m types
        checkProcess context locals m binding args at
        if inPrimitive || (position.Span && textAdapter m args) then None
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

    let private childInputs (expr: FSharpExpr) : struct (int * InputPosition * FSharpExpr list) =
        // These two static parsers take full text as span arguments. Scope the adapter to the
        // direct operand: a local, slice, or any transformation inside AsSpan remains audited.
        match expr with
        | Call(None, m, _, _, (_ :: _ :: _ as args))
            when calls m "System.Reflection.Metadata.TypeName" "TryParse" && m.Assembly.SimpleName = "System.Reflection.Metadata" ->
            struct (1, { noPosition with Span = true }, args)
        | Call(None, m, _, _, ([_; _; _] as args))
            when calls m "System.IO.Enumeration.FileSystemName" "MatchesSimpleExpression" && frameworkAssembly m ->
            struct (2, { noPosition with Span = true }, args)
        // A gated parser inspects the text it is given first; a message format realizes every argument it is given.
        | Call(None, m, _, _, (_ :: _ as args)) when gatedParsers.Contains(memberOwner m + "." + m.CompiledName) ->
            struct (1, gatedPosition, args)
        | Call(_, m, _, _, args) when isMessageFormat (memberFacts m) args ->
            struct (expr.ImmediateSubExpressions.Length, displayPosition, expr.ImmediateSubExpressions)
        | Application(fn, _, args) when not args.IsEmpty && isPrintfCall fn ->
            struct (args.Length, displayPosition, args)
        | NewObject(m, _, args) when printfFormatTypes.Contains(memberOwner m) ->
            struct (args.Length, displayPosition, args)
        | _ -> struct (0, noPosition, expr.ImmediateSubExpressions)

    let rec private walk context caller inPrimitive (locals: BodyLocals) hasByteAliases (position: InputPosition) (expr: FSharpExpr) : (string * range) list =
        match expr with
        | Let((v, assigned, _), result) ->
            let mutableBinding = v.IsMutable
            match assigned with
            // FCS creates an out slot before an omitted byref argument. It is not a source-level parser leaf.
            | DefaultValue t when mutableBinding && v.IsCompilerGenerated && typeName t = "System.Text.Json.JsonElement" ->
                walk context caller inPrimitive locals hasByteAliases noPosition result
            | _ ->
                let origins = walk context caller inPrimitive locals hasByteAliases noPosition assigned
                if not mutableBinding || not origins.IsEmpty then
                    locals.[v] <- struct ((if mutableBinding then ValueNone else ValueSome assigned), origins)
                    let output = walk context caller inPrimitive locals (hasByteAliases || not origins.IsEmpty) noPosition result
                    locals.Remove v |> ignore
                    output
                else walk context caller inPrimitive locals hasByteAliases noPosition result
        | Value v ->
            if v.IsModuleValueOrMember then
                inspectCall context caller inPrimitive position locals (memberFacts v) None [] [] expr.Range |> ignore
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
                    let banned = inspectCall context caller inPrimitive position locals info receiver types args expr.Range
                    let source = if inPrimitive then None else byteSource info
                    struct (source, banned)
                | _ ->
                    inspectExpression context caller inPrimitive expr
                    struct (None, None)
            // Walk the FCS children, not just call arguments: coercions, witnesses and other wrappers carry byte origins too.
            let struct (leading, childSlot, children) = childInputs expr
            // A span adapter or a string concatenation inside a gated text or format argument keeps the position:
            // the leaf is still headed for the same reviewed consumer.
            let carried, carriedSlot =
                // A coercion, address or debug point hands the value on unchanged: boxing a format argument is one.
                match expr with
                | Coerce(_, _) | AddressOf _ | DebugPoint(_, _) -> true, position
                | _ ->
                    match callShape expr with
                    | Some(_, m, _, args) ->
                        let info = memberFacts m
                        if position.Span && textAdapter info args then
                            true, { Span = false; Unwrap = position.Unwrap; Display = position.Display }
                        elif (position.Unwrap || position.Display) && textAssembly info then
                            true, { Span = false; Unwrap = position.Unwrap; Display = position.Display }
                        else
                            false, noPosition
                    | _ -> false, noPosition
            let mutable index = 0
            let mutable last = []
            let mutable earlier = []
            for child in children do
                let childPosition = if index < leading then childSlot elif carried then carriedSlot else noPosition
                index <- index + 1
                let origins = walk context caller inPrimitive locals hasByteAliases childPosition child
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
                walk inner (callerIdentity inner.FilePath info) primitive.IsSome (BodyLocals()) false noPosition body |> ignore
            | FSharpImplementationFileDeclaration.InitAction(action) ->
                walk context "" false (BodyLocals()) false noPosition action |> ignore
        for declaration in declarations do visit declaration
