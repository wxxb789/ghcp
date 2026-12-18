namespace Ghcp.Harness

module DependencyGuard =

    open System
    open System.IO
    open System.Text.Json
    open System.Text.RegularExpressions
    open System.Xml
    open System.Xml.Linq

    type Finding = { Rule: string; Path: string; Line: int; Message: string }

    let private prohibited (prefix: string) (name: string) =
        name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)

    let private identityClient name = prohibited "Microsoft.Identity.Client" name

    let private identityClientPattern =
        Regex(@"(?<![\w.])Microsoft\.Identity\.Client[\w.-]*", RegexOptions.IgnoreCase ||| RegexOptions.CultureInvariant)

    let private sourceFinding path line name =
        { Rule = "DEPEND.prohibited-source"
          Path = path
          Line = line
          Message = sprintf "prohibited dependency %s" name }

    let scan root =
        Repo.enumerateSourceFiles root [] [ "proj"; ".props"; ".targets"; "packages.lock.json"; ".cs" ]
        |> List.collect (fun path ->
            let full = Path.Combine(root, path)
            if path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) then
                let code = File.ReadAllText full |> CSharpDeclarations.codeOnly
                identityClientPattern.Matches code
                |> Seq.cast<Match>
                |> Seq.map (fun m -> sourceFinding path (1 + (code.Substring(0, m.Index) |> Seq.filter ((=) '\n') |> Seq.length)) m.Value)
                |> Seq.toList
            elif String.Equals(Path.GetFileName path, "packages.lock.json", StringComparison.OrdinalIgnoreCase) then
                use stream = File.OpenRead full
                use json = JsonDocument.Parse stream

                let rec scanJson (value: JsonElement) =
                    seq {
                        if value.ValueKind = JsonValueKind.Object then
                            for property in value.EnumerateObject() do
                                if identityClient property.Name then
                                    yield sourceFinding path 0 property.Name
                                yield! scanJson property.Value
                        elif value.ValueKind = JsonValueKind.Array then
                            for item in value.EnumerateArray() do
                                yield! scanJson item
                    }

                scanJson json.RootElement |> Seq.toList
            else
                let document = XDocument.Load(full, LoadOptions.SetLineInfo)
                seq {
                    for element in document.Descendants() do
                        for attribute in element.Attributes() do
                            let matched = identityClientPattern.Match attribute.Value
                            if matched.Success then
                                yield sourceFinding path ((attribute :> IXmlLineInfo).LineNumber) matched.Value
                        if not element.HasElements then
                            let matched = identityClientPattern.Match element.Value
                            if matched.Success then
                                yield sourceFinding path ((element :> IXmlLineInfo).LineNumber) matched.Value
                } |> Seq.toList)

    let binaryFindings directory =
        Repo.treeFiles directory
        |> List.choose (fun path ->
            let file = Path.GetFileName path
            if prohibited "msalruntime" file || identityClient file then
                Some { Rule = "DEPEND.prohibited-binary"; Path = path; Line = 0; Message = "prohibited published file name" }
            else
                None)
