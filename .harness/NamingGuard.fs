namespace Ghcp.Harness

module NamingGuard =

    open System
    open System.IO
    open System.Linq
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
        Repo.enumerateSourceFiles root [ "src"; "tools"; "tests"; "bench" ] [ ".cs" ]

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

    /// R7: a file that declares a `[Test]` method holds a `<Subject>Tests` class, and a first-level
    /// fixture folder mirrors a slice folder under `src/Ghcp/Features` or `src/Ghcp/Kernel`.
    let private testNamingFindings (root: string) : NamingFinding list =
        let findings = ResizeArray<NamingFinding>()

        for relativePath in Repo.enumerateSourceFiles root [ "tests" ] [ ".cs" ] do
            let code = CSharpDeclarations.codeOnly (File.ReadAllText(Path.Combine(root, relativePath)))

            if Regex.IsMatch(code, @"\[Test\b") then
                let name = Path.GetFileNameWithoutExtension relativePath

                if not (name.EndsWith("Tests", StringComparison.Ordinal)) then
                    findings.Add
                        { Rule = "R7.test-class-name"
                          Path = relativePath
                          Line = 1
                          Message = sprintf "a test class file must be named <Subject>Tests, not %s" name }

        let slices =
            [ "Features"; "Kernel" ]
            |> List.collect (fun area ->
                let directory = Path.Combine(root, "src", "Ghcp", area)

                if Directory.Exists directory then
                    Directory.EnumerateDirectories directory |> Seq.map Path.GetFileName |> Seq.toList
                else
                    [])
            |> Set.ofList

        let testsDirectory = Path.Combine(root, "tests")

        if Directory.Exists testsDirectory then
            for projectDirectory in Directory.EnumerateDirectories testsDirectory |> Seq.sort do
                let fixtures = Path.Combine(projectDirectory, "Fixtures")

                if Directory.Exists fixtures then
                    for fixtureDirectory in Directory.EnumerateDirectories fixtures |> Seq.sort do
                        let name = Path.GetFileName fixtureDirectory

                        if not (slices.Contains name) then
                            findings.Add
                                { Rule = "R7.fixture-mirror"
                                  Path = Path.GetRelativePath(root, fixtureDirectory).Replace('\\', '/')
                                  Line = 0
                                  Message = sprintf "fixture folder %s does not mirror a slice folder" name }

        List.ofSeq findings

    let private isPascalCase (name: string) =
        name.Length > 0
        && Char.IsAsciiLetterUpper(Enumerable.First<char> name)
        && Enumerable.All<char>(name, fun character -> Char.IsAsciiLetterOrDigit character)

    let private isKebabCase (name: string) =
        let mutable needsWord = true
        Enumerable.All<char>(name, fun character ->
            if Char.IsAsciiLetterLower character || Char.IsAsciiDigit character then
                needsWord <- false
                true
            elif not needsWord && (character = '-' || character = '.') then
                needsWord <- true
                true
            else
                false)
        && not needsWord

    let private uiFindings (root: string) : NamingFinding list =
        let components =
            Repo.enumerateSourceFiles root [ "ui/src" ] [ ".svelte" ]
            |> List.map (fun path -> Path.GetFileNameWithoutExtension path, path)
        let finding path message =
            { Rule = "R8.ui-name"; Path = path; Line = 0; Message = message }

        [ // Svelte compiles each .svelte file to one component; validate the name of that file.
          for name, path in components do
              if not (isPascalCase name) then
                  yield finding path (sprintf "Svelte component name %s must be PascalCase" name)
          for name, duplicates in List.groupBy fst components do
              match duplicates with
              | (_, first) :: _ :: _ ->
                  let paths = duplicates |> List.map snd |> String.concat ", "
                  yield finding first (sprintf "Svelte component name %s is used in %s" name paths)
              | _ -> ()
          for path in Repo.enumerateSourceFiles root [ "ui/src/lib"; "ui/src/shell"; "ui/src/views"; "ui/scripts" ] [ ".ts" ] do
              if path <> "ui/src/lib/contract.generated.ts" then
                  let name = Path.GetFileNameWithoutExtension path
                  if not (isKebabCase name) then
                      yield finding path (sprintf "TypeScript file name %s must use lowercase kebab-case segments" name) ]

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

        // These synthetic fixture roots exercise a protocol pair or a set of views spanning slices
        // rather than a single slice (0018: Accounts/Models/Behavior browser cases).
        let crossSliceFixtures =
            set
                [ "tests/Ghcp.CodecTests/Fixtures/AnthropicToChat"
                  "tests/Ghcp.CodecTests/Fixtures/DashboardConfigure"
                  "tests/Ghcp.CodecTests/Fixtures/DashboardM365Panel"
                  "tests/Ghcp.CodecTests/Fixtures/Corpus"
                  "tests/Ghcp.CodecTests/Fixtures/ValidatorBoundaries"
                  "tests/Ghcp.CodecTests/Fixtures/MessagesToResponses"
                  "tests/Ghcp.HostTests/Fixtures/MessagesResponses"
                  "tests/Ghcp.CodecTests/Fixtures/ResponsesChatBridge"
                  "tests/Ghcp.HostTests/Fixtures/ResponsesChatBridge"
                  "tests/Ghcp.CodecTests/Fixtures/CrossWire"
                  "tests/Ghcp.CodecTests/Fixtures/TranscodingBudget"
                  "tests/Ghcp.HostTests/Fixtures/CrossWire" ]
        for finding in testNamingFindings root do
            if finding.Rule <> "R7.fixture-mirror" || not (crossSliceFixtures.Contains finding.Path) then
                findings.Add finding

        findings.AddRange(uiFindings root)

        let codecProject = Path.Combine(root, "tests", "Ghcp.CodecTests", "Ghcp.CodecTests.csproj")

        if
            File.Exists codecProject
            && (File.ReadAllText codecProject).Contains("TestHost", StringComparison.Ordinal)
        then
            add "R7.codec-testhost-reference" "tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj" 0 "Ghcp.CodecTests may not reference TestHost"

        findings
        |> Seq.sortBy (fun finding -> finding.Path, finding.Rule, finding.Line)
        |> Seq.toList
