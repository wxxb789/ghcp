namespace Ghcp.Harness

open System
open System.IO
open System.Text.Json
open System.Xml
open System.Xml.Linq
open Microsoft.CodeAnalysis
open Microsoft.CodeAnalysis.CSharp
open Microsoft.CodeAnalysis.CSharp.Syntax

module DependencyRules =

    [<Literal>]
    let private RuleId = "DEPEND.prohibited-source"

    let private dotRule = RuleText.ofRuleTable { Rule = "dependency"; Value = "." }

    let private isClientPrefix (value: string) : bool =
        match Identifier.words value with
        | head :: _ -> String.Equals(head, "client", StringComparison.Ordinal)
        | [] -> false

    let private hasProhibitedSegments (segments: string list) : bool =
        let rec walk values =
            match values with
            | first :: second :: third :: rest ->
                if
                    String.Equals(first, "Microsoft", StringComparison.OrdinalIgnoreCase)
                    && String.Equals(second, "Identity", StringComparison.OrdinalIgnoreCase)
                    && isClientPrefix third
                then
                    true
                else
                    walk (second :: third :: rest)
            | _ -> false

        walk segments

    let rec private simpleNameTokens (name: NameSyntax) : SyntaxToken list =
        match name with
        | :? QualifiedNameSyntax as qualified -> simpleNameTokens qualified.Left @ [ qualified.Right.Identifier ]
        | :? AliasQualifiedNameSyntax as alias -> [ alias.Name.Identifier ]
        | :? SimpleNameSyntax as simple -> [ simple.Identifier ]
        | _ -> []

    let private tokensAreProhibited (tokens: SyntaxToken list) : bool =
        let segments = tokens |> List.map (fun token -> token.ValueText)
        hasProhibitedSegments segments

    let private textSegments (text: ParsedText) : string list =
        ParsedText.tokens (text, dotRule) |> List.map (fun segment -> segment.Text)

    let private checkCSharp (source: ScanSource) (findings: ResizeArray<RuleFinding>) : unit =
        let root = source.Tree.GetRoot()

        for node in root.DescendantNodes() do
            match node with
            | :? UsingDirectiveSyntax as usingDirective ->
                match usingDirective.Name with
                | null -> ()
                | name ->
                    if tokensAreProhibited (simpleNameTokens name) then
                        findings.Add
                            { Rule = RuleId
                              Path = source.File.RelativePath
                              Line = RuleLocation.lineOfNode usingDirective
                              Message = "prohibited Microsoft.Identity.Client* using directive" }
            | :? QualifiedNameSyntax as qualified ->
                match qualified.Parent with
                | :? QualifiedNameSyntax -> ()
                | :? UsingDirectiveSyntax -> ()
                | _ ->
                    if tokensAreProhibited (simpleNameTokens qualified) then
                        findings.Add
                            { Rule = RuleId
                              Path = source.File.RelativePath
                              Line = RuleLocation.lineOfNode qualified
                              Message = "prohibited Microsoft.Identity.Client* reference" }
            | :? AliasQualifiedNameSyntax as alias ->
                match alias.Parent with
                | :? QualifiedNameSyntax -> ()
                | _ ->
                    if tokensAreProhibited (simpleNameTokens alias) then
                        findings.Add
                            { Rule = RuleId
                              Path = source.File.RelativePath
                              Line = RuleLocation.lineOfNode alias
                              Message = "prohibited Microsoft.Identity.Client* reference" }
            | _ -> ()

        for token in root.DescendantTokens() do
            let isStringLiteral =
                token.IsKind(SyntaxKind.StringLiteralToken)
                || token.IsKind(SyntaxKind.Utf8StringLiteralToken)
                || token.IsKind(SyntaxKind.InterpolatedStringTextToken)

            if isStringLiteral then
                let segments = textSegments (ParsedText.ofSyntaxValueText token)

                if hasProhibitedSegments segments then
                    findings.Add
                        { Rule = RuleId
                          Path = source.File.RelativePath
                          Line = RuleLocation.lineOfToken token
                          Message = "prohibited Microsoft.Identity.Client* literal" }

    let private checkXml (file: FilePlan) (findings: ResizeArray<RuleFinding>) : unit =
        if File.Exists file.FullPath then
            let document = XDocument.Load(file.FullPath, LoadOptions.SetLineInfo)

            let checkValue (node: XObject) =
                let segments = textSegments (ParsedText.ofXmlValue node)

                if hasProhibitedSegments segments then
                    let line =
                        match box node with
                        | :? IXmlLineInfo as info when info.HasLineInfo() -> info.LineNumber
                        | _ -> 0

                    findings.Add
                        { Rule = RuleId
                          Path = file.RelativePath
                          Line = line
                          Message = "prohibited Microsoft.Identity.Client* XML value" }

            for element in document.Descendants() do
                for attribute in element.Attributes() do
                    checkValue attribute

                if not element.HasElements then
                    checkValue element

    let private checkLock (file: FilePlan) (findings: ResizeArray<RuleFinding>) : unit =
        if File.Exists file.FullPath then
            use stream = File.OpenRead file.FullPath
            use document = JsonDocument.Parse stream

            let rec walk (element: JsonElement) =
                match element.ValueKind with
                | JsonValueKind.Object ->
                    for property in element.EnumerateObject() do
                        let segments =
                            JsonSerializer.SerializeToElement(property.Name)
                            |> ParsedText.ofJsonString
                            |> textSegments

                        if hasProhibitedSegments segments then
                            findings.Add
                                { Rule = RuleId
                                  Path = file.RelativePath
                                  Line = 0
                                  Message = sprintf "prohibited lock id '%s'" property.Name }

                        walk property.Value
                | JsonValueKind.Array ->
                    for item in element.EnumerateArray() do
                        walk item
                | _ -> ()

            walk document.RootElement

    let run (set: CompilationSet) (plan: ScanPlan) : RuleFinding list =
        let findings = ResizeArray<RuleFinding>()

        for source in set.Sources do
            if String.Equals(source.File.Kind, "cs", StringComparison.Ordinal) then
                checkCSharp source findings

        for file in plan.Files do
            if String.Equals(file.Kind, "xml", StringComparison.Ordinal) then
                checkXml file findings
            elif String.Equals(file.Kind, "lock", StringComparison.Ordinal) then
                checkLock file findings

        findings |> Seq.sortBy (fun finding -> finding.Path, finding.Line, finding.Rule) |> Seq.toList
