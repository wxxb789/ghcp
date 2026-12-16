namespace Ghcp.Harness

module NamingGuard =

    open System
    open System.IO
    open System.Text.RegularExpressions
    open CSharpDeclarations

    type NamingFinding =
        { Rule: string
          Path: string
          Line: int
          Message: string }

    let private bannedSuffixes =
        [ "Service"
          "Services"
          "Helper"
          "Helpers"
          "Manager"
          "Util"
          "Utils"
          "Utility"
          "Utilities"
          "Common"
          "Misc"
          "Base" ]

    let private bannedFolders =
        [ "Common"; "Shared"; "Helpers"; "Utils"; "Services"; "Managers"; "Misc"; "Core" ]

    let private exemptFileNames = [ "GlobalUsings.cs"; "AssemblyInfo.cs" ]

    let projectFiles (root: string) : string list =
        [ "src"; "tools"; "tests"; "bench" ]
        |> List.collect (fun area ->
            let directory = Path.Combine(root, area)

            if not (Directory.Exists directory) then
                []
            else
                Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
                |> Seq.map (fun fullPath -> Path.GetRelativePath(root, fullPath).Replace('\\', '/'))
                |> Seq.filter (fun relativePath ->
                    not (relativePath.Contains("/obj/", StringComparison.Ordinal))
                    && not (relativePath.Contains("/bin/", StringComparison.Ordinal)))
                |> Seq.toList)
        |> List.sort

    let private expectedNamespace (relativePath: string) : string option =
        let segments = relativePath.Split('/')

        if segments.Length < 3 then
            None
        else
            let area = segments.[0]
            let projectDirectory = segments.[1]

            let baseNamespace =
                if area = "src" && projectDirectory = "Ghcp" then
                    "Ghcp"
                elif projectDirectory.StartsWith("Ghcp.", StringComparison.Ordinal) then
                    projectDirectory
                elif projectDirectory.StartsWith("Ghcp", StringComparison.Ordinal) then
                    projectDirectory
                else
                    ""

            if baseNamespace = "" then
                None
            else
                let subDirectories = segments.[2 .. segments.Length - 2]

                let parts =
                    if subDirectories.Length = 0 then
                        [ baseNamespace ]
                    else
                        baseNamespace :: List.ofArray subDirectories

                Some(String.concat "." parts)

    let private bannedFolderIn (relativePath: string) : string option =
        relativePath.Split('/')
        |> Array.skip 2
        |> Array.tryFind (fun segment -> List.contains segment bannedFolders)

    let private endpointFindings (root: string) : NamingFinding list =
        let mapPath = Path.Combine(root, "src", "Ghcp", "Hosting", "GhcpEndpointMap.cs")

        if not (File.Exists mapPath) then
            []
        else
            Regex.Matches(File.ReadAllText mapPath, @"Ghcp\.Features\.([A-Za-z0-9_]+)")
            |> Seq.map (fun matched -> matched.Groups.[1].Value)
            |> Seq.distinct
            |> Seq.choose (fun slice ->
                let endpointFile = Path.Combine(root, "src", "Ghcp", "Features", slice, slice + "Endpoint.cs")

                if File.Exists endpointFile then
                    None
                else
                    Some
                        { Rule = "R6.endpoint-missing"
                          Path = "src/Ghcp/Features/" + slice
                          Line = 0
                          Message = sprintf "endpoint map references %s but %sEndpoint.cs is missing" slice slice })
            |> Seq.toList

    let scan (root: string) : NamingFinding list =
        let findings = ResizeArray<NamingFinding>()

        let add rule relativePath line message =
            findings.Add
                { Rule = rule
                  Path = relativePath
                  Line = line
                  Message = message }

        let scanned =
            projectFiles root
            |> List.map (fun relativePath -> relativePath, CSharpDeclarations.scanFile (Path.Combine(root, relativePath)))

        for relativePath, fileDeclarations in scanned do
            let fileName = Path.GetFileName relativePath
            let exempt = List.contains fileName exemptFileNames
            let topLevel = fileDeclarations.Declarations |> List.filter (fun declaration -> not declaration.IsNested)

            if not exempt then
                if topLevel.Length > 1 then
                    add
                        "R1.multiple-types"
                        relativePath
                        topLevel.Head.Line
                        (sprintf "file declares %d top-level types: %s" topLevel.Length (String.Join(", ", topLevel |> List.map (fun d -> d.Name))))

                if fileDeclarations.TopLevelStatements.Length > 0 then
                    add
                        "R1.top-level-statements"
                        relativePath
                        1
                        "top-level statements generate a shared Program type; use an explicit <Project>Program class"

                if topLevel.Length = 1 then
                    let declared = topLevel.Head

                    let expectedName =
                        fileName.Substring(0, fileName.Length - 3).Split('.') |> Array.head

                    if declared.Name <> expectedName then
                        add
                            "R1.file-type-mismatch"
                            relativePath
                            declared.Line
                            (sprintf "%s declares %s" fileName declared.Name)

                match expectedNamespace relativePath, fileDeclarations.Namespace with
                | Some expected, Some actual when actual <> expected ->
                    add "R5.namespace" relativePath 1 (sprintf "namespace %s does not match %s" actual expected)
                | Some expected, None ->
                    add "R5.namespace" relativePath 1 (sprintf "missing namespace %s" expected)
                | _ ->
                    ()

            for declaration in fileDeclarations.Declarations do
                match
                    bannedSuffixes
                    |> List.tryFind (fun suffix -> declaration.Name.EndsWith(suffix, StringComparison.Ordinal))
                with
                | Some suffix ->
                    add
                        "R3.banned-suffix"
                        relativePath
                        declaration.Line
                        (sprintf "%s ends with the banned suffix %s" declaration.Name suffix)
                | None ->
                    ()

            match bannedFolderIn relativePath with
            | Some folder ->
                add "R4.banned-folder" relativePath 0 (sprintf "banned folder %s" folder)
            | None ->
                ()

        let allDeclarations =
            scanned
            |> List.collect (fun (relativePath, fileDeclarations) ->
                fileDeclarations.Declarations |> List.map (fun declaration -> relativePath, declaration))

        allDeclarations
        |> List.groupBy (fun (_, declaration) -> declaration.Name)
        |> List.filter (fun (_, group) -> group.Length > 1)
        |> List.iter (fun (name, group) ->
            let files = group |> List.map fst |> List.distinct

            let directories =
                group |> List.map (fun (relativePath, _) -> Path.GetDirectoryName relativePath) |> List.distinct

            let allPartial = group |> List.forall (fun (_, declaration) -> declaration.IsPartial)

            if not (allPartial && directories.Length = 1) then
                add
                    "R2.duplicate-type"
                    files.Head
                    0
                    (sprintf "type name %s is declared in %s" name (String.Join(", ", files))))

        for finding in endpointFindings root do
            findings.Add finding

        let codecProject = Path.Combine(root, "tests", "Ghcp.CodecTests", "Ghcp.CodecTests.csproj")

        if
            File.Exists codecProject
            && (File.ReadAllText codecProject).Contains("TestHost", StringComparison.Ordinal)
        then
            add "R7.codec-testhost-reference" "tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj" 0 "Ghcp.CodecTests may not reference TestHost"

        findings
        |> Seq.sortBy (fun finding -> finding.Path, finding.Rule, finding.Line)
        |> Seq.toList
