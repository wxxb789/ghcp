namespace Ghcp.Harness

module EgressGuard =

    open System
    open System.IO
    open System.Xml
    open System.Xml.Linq

    type EgressFinding =
        { Rule: string
          Path: string
          Line: int
          Message: string }

    [<Literal>]
    let private DetectorProject = "tests/Ghcp.TestEgress/Ghcp.TestEgress.csproj"

    [<Literal>]
    let private TUnitPackage = "TUnit"

    let private pathComparison =
        if OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() then
            StringComparison.OrdinalIgnoreCase
        else
            StringComparison.Ordinal

    let private elementIs (name: string) (element: XElement) : bool =
        String.Equals(element.Name.LocalName, name, StringComparison.OrdinalIgnoreCase)

    let private attributeValue (element: XElement) (name: string) : string option =
        element.Attributes()
        |> Seq.tryFind (fun attribute ->
            String.Equals(attribute.Name.LocalName, name, StringComparison.OrdinalIgnoreCase))
        |> Option.map (fun attribute -> attribute.Value)

    let private lineOf (node: XObject) : int =
        match node with
        | :? XElement as element ->
            let info = element :> IXmlLineInfo
            if info.HasLineInfo() then info.LineNumber else 0
        | :? XAttribute as attribute ->
            let info = attribute :> IXmlLineInfo
            if info.HasLineInfo() then info.LineNumber else 0
        | _ -> 0

    let private loadXml (path: string) : XDocument option =
        try
            Some(XDocument.Load(path, LoadOptions.SetLineInfo))
        with _ ->
            None

    let private resolvePath (baseDirectory: string) (includeValue: string) : string option =
        try
            Some(Path.GetFullPath(Path.Combine(baseDirectory, includeValue)))
        with _ ->
            None

    /// The hook-discovery fallback compiles the detector sources into every test project instead of
    /// referencing the project: a `Compile` item in `tests/Directory.Build.targets` resolving under
    /// `tests/Ghcp.TestEgress/` satisfies the rule.
    let private fallbackApplies (root: string) : bool =
        let path = Path.Combine(root, "tests", "Directory.Build.targets")

        if not (File.Exists path) then
            false
        else
            match loadXml path with
            | None -> false
            | Some document ->
                let targetsDirectory = Path.GetFullPath(Path.Combine(root, "tests"))
                let detectorDirectory = Path.GetFullPath(Path.Combine(root, "tests", "Ghcp.TestEgress"))

                document.Descendants()
                |> Seq.exists (fun element ->
                    elementIs "Compile" element
                    && match attributeValue element "Include" with
                       | Some includeValue ->
                           match resolvePath targetsDirectory includeValue with
                           | Some resolved ->
                               PathText.isUnder (RepoPath.wrap detectorDirectory) (RepoPath.wrap resolved)
                           | None -> false
                       | None -> false)

    let private referencesDetector (root: string) (document: XDocument) (projectDirectory: string) : bool =
        let detectorFull = Path.GetFullPath(Path.Combine(root, "tests", "Ghcp.TestEgress", "Ghcp.TestEgress.csproj"))

        document.Descendants()
        |> Seq.exists (fun element ->
            elementIs "ProjectReference" element
            && match attributeValue element "Include" with
               | Some includeValue ->
                   match resolvePath projectDirectory includeValue with
                   | Some resolved -> String.Equals(resolved, detectorFull, pathComparison)
                   | None -> false
               | None -> false)

    let private tunitReference (document: XDocument) : XElement option =
        document.Descendants()
        |> Seq.tryFind (fun element ->
            elementIs "PackageReference" element
            && match attributeValue element "Include" with
               | Some identity -> String.Equals(identity, TUnitPackage, StringComparison.OrdinalIgnoreCase)
               | None -> false)

    let scan (root: string) : EgressFinding list =
        let root = Path.GetFullPath root
        let findings = ResizeArray<EgressFinding>()
        let fallback = fallbackApplies root
        let projects = Repo.enumerateSourceFiles root [ "tests" ] [ ".csproj" ]

        for relativePath in projects do
            if not (String.Equals(relativePath, DetectorProject, StringComparison.OrdinalIgnoreCase)) then
                let fullPath = Path.Combine(root, relativePath)

                match loadXml fullPath with
                | None -> ()
                | Some document ->
                    match tunitReference document with
                    | Some element ->
                        let projectDirectory = Repo.parentDirectory fullPath

                        if not fallback && not (referencesDetector root document projectDirectory) then
                            findings.Add
                                { Rule = "EGRESS.detector-missing"
                                  Path = relativePath
                                  Line = lineOf element
                                  Message =
                                    "test project references TUnit but not tests/Ghcp.TestEgress, so the detector hooks never load" }
                    | None -> ()

        findings
        |> Seq.sortBy (fun finding -> finding.Path, finding.Line)
        |> Seq.toList
