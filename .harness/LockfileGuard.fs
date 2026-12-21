namespace Ghcp.Harness

module LockfileGuard =

    open System
    open System.Collections.Generic
    open System.IO
    open System.Text.Json
    open System.Xml
    open System.Xml.Linq

    type LockfileFinding =
        { Rule: string
          Path: string
          Line: int
          Message: string }

    [<Literal>]
    let private CodecProject = "tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj"

    [<Literal>]
    let private CodecLockfile = "tests/Ghcp.CodecTests/packages.lock.json"

    [<Literal>]
    let private CodecDirectory = "tests/Ghcp.CodecTests"

    [<Literal>]
    let private HostTestsProjectFile = "Ghcp.HostTests.csproj"

    [<Literal>]
    let private TestHostPackage = "Microsoft.AspNetCore.TestHost"

    let private pathComparison =
        if OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() then
            StringComparison.OrdinalIgnoreCase
        else
            StringComparison.Ordinal

    let private elementIs (name: string) (element: XElement) : bool =
        String.Equals(element.Name.LocalName, name, StringComparison.OrdinalIgnoreCase)

    let private attributeNamed (name: string) (element: XElement) : XAttribute option =
        element.Attributes()
        |> Seq.tryFind (fun attribute ->
            String.Equals(attribute.Name.LocalName, name, StringComparison.OrdinalIgnoreCase))

    let private attributeValue (element: XElement) (name: string) : string option =
        attributeNamed name element |> Option.map (fun attribute -> attribute.Value)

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

    let private ilWarningIds =
        let ids = HashSet<string>(StringComparer.OrdinalIgnoreCase)

        for number in 2000 .. 3999 do
            ids.Add(sprintf "IL%d" number) |> ignore

        ids

    let private isBareIlNumber (item: string) : bool =
        match Int32.TryParse item with
        | true, number -> number >= 2000 && number <= 3999
        | _ -> false

    let private isIlSuppressionItem (item: string) : bool =
        ilWarningIds.Contains item || isBareIlNumber item

    let private isIl2121Item (item: string) : bool =
        String.Equals(item, "IL2121", StringComparison.OrdinalIgnoreCase)
        || (match Int32.TryParse item with
            | true, number -> number = 2121
            | _ -> false)

    let private isNoWarnElement (element: XElement) : bool =
        elementIs "NoWarn" element || elementIs "WarningsNotAsErrors" element

    let private elementSingleItem (element: XElement) : string option =
        match MsBuildList.items (ParsedText.ofXmlValue element) with
        | [ value ] -> Some value
        | _ -> None

    let private inspectRawBuildDocument
        (relativePath: string)
        (document: XDocument)
        : LockfileFinding list * bool =
        let findings = ResizeArray<LockfileFinding>()
        let mutable hasIl2121 = false

        for element in document.Descendants() do
            if isNoWarnElement element then
                let items = MsBuildList.items (ParsedText.ofXmlValue element)

                for item in items do
                    if isIl2121Item item then
                        hasIl2121 <- true

                let hits = items |> List.filter isIlSuppressionItem

                if not hits.IsEmpty then
                    findings.Add
                        { Rule = "LOCK.il-nowarn"
                          Path = relativePath
                          Line = lineOf element
                          Message =
                            sprintf
                                "%s suppresses IL2/IL3 AOT warnings: %s"
                                element.Name.LocalName
                                (String.Join(", ", hits)) }
            elif elementIs "SuppressTrimAnalysisWarnings" element then
                match elementSingleItem element with
                | Some value when String.Equals(value, "true", StringComparison.OrdinalIgnoreCase) ->
                    findings.Add
                        { Rule = "LOCK.il-nowarn"
                          Path = relativePath
                          Line = lineOf element
                          Message = "SuppressTrimAnalysisWarnings=true disarms the AOT warning gate" }
                | _ -> ()
            elif elementIs "IlcTreatWarningsAsErrors" element then
                match elementSingleItem element with
                | Some value when String.Equals(value, "false", StringComparison.OrdinalIgnoreCase) ->
                    findings.Add
                        { Rule = "LOCK.il-nowarn"
                          Path = relativePath
                          Line = lineOf element
                          Message = "IlcTreatWarningsAsErrors=false disarms the AOT warning gate" }
                | _ -> ()

        findings |> Seq.toList, hasIl2121

    let private codecProjectTestHostFindings (relativePath: string) (document: XDocument) : LockfileFinding list =
        [ for element in document.Descendants() do
              if elementIs "PackageReference" element then
                  match attributeValue element "Include" with
                  | Some identity when String.Equals(identity, TestHostPackage, StringComparison.OrdinalIgnoreCase) ->
                      yield
                          { Rule = "LOCK.testhost-codec"
                            Path = relativePath
                            Line = lineOf element
                            Message = "Ghcp.CodecTests must not reference Microsoft.AspNetCore.TestHost (it runs under NativeAOT)" }
                  | _ -> () ]

    let private isDirectoryApplyingToCodec (root: string) (fullPath: string) : bool =
        let codecDirectory = Path.GetFullPath(Path.Combine(root, CodecDirectory))
        let directory = Path.GetFullPath(Repo.parentDirectory fullPath)
        PathText.isUnder (RepoPath.wrap directory) (RepoPath.wrap codecDirectory)

    let private testHostPropsFindings
        (root: string)
        (relativePath: string)
        (fullPath: string)
        (document: XDocument)
        : LockfileFinding list =
        let fileName = Path.GetFileName(relativePath)

        let isDirectoryBuild =
            String.Equals(fileName, "Directory.Build.props", StringComparison.Ordinal)
            || String.Equals(fileName, "Directory.Build.targets", StringComparison.Ordinal)

        if not isDirectoryBuild || not (isDirectoryApplyingToCodec root fullPath) then
            []
        else
            [ for element in document.Descendants() do
                  if elementIs "PackageReference" element then
                      match attributeValue element "Include" with
                      | Some identity when String.Equals(identity, TestHostPackage, StringComparison.OrdinalIgnoreCase) ->
                          yield
                              { Rule = "LOCK.testhost-codec"
                                Path = relativePath
                                Line = lineOf element
                                Message = "a Directory.Build file above Ghcp.CodecTests must not add TestHost" }
                      | _ -> () ]

    let private lockfileTestHostFindings (root: string) : LockfileFinding list =
        let path = Path.Combine(root, CodecLockfile)

        if not (File.Exists path) then
            []
        else
            try
                use document = JsonDocument.Parse(File.ReadAllText path)
                let found = ResizeArray<string>()

                let rec visit (element: JsonElement) =
                    if element.ValueKind = JsonValueKind.Object then
                        for property in element.EnumerateObject() do
                            if String.Equals(property.Name, TestHostPackage, StringComparison.OrdinalIgnoreCase) then
                                found.Add property.Name |> ignore

                            visit property.Value
                    elif element.ValueKind = JsonValueKind.Array then
                        for item in element.EnumerateArray() do
                            visit item

                visit document.RootElement

                if found.Count = 0 then
                    []
                else
                    [ { Rule = "LOCK.testhost-codec"
                        Path = CodecLockfile
                        Line = 0
                        Message = "Ghcp.CodecTests must not restore Microsoft.AspNetCore.TestHost (it runs under NativeAOT)" } ]
            with _ ->
                []

    let private propertyNames =
        [ "NoWarn"; "WarningsNotAsErrors"; "SuppressTrimAnalysisWarnings"; "IlcTreatWarningsAsErrors"
          "PublishTrimmed"; "_TrimmerShowRedundantSuppressions" ]

    let private canTestSdkAppend properties rawHasIl2121 =
        not rawHasIl2121
        && ParsedText.equals (Map.find "PublishTrimmed" properties, RuleTable.trueValue, StringComparison.OrdinalIgnoreCase)
        && not (ParsedText.equals (Map.find "_TrimmerShowRedundantSuppressions" properties, RuleTable.trueValue, StringComparison.OrdinalIgnoreCase))
        && ((MsBuildList.items (Map.find "NoWarn" properties) |> List.filter isIl2121Item) = [ "IL2121" ])

    let private classifyProperties properties rawHasIl2121 withoutSdk : string list =
        let isValue property expected =
            ParsedText.equals (Map.find property properties, expected, StringComparison.OrdinalIgnoreCase)
        let noWarn = MsBuildList.items (Map.find "NoWarn" properties)
        let attributedNoWarn =
            match withoutSdk with
            | Some comparison when canTestSdkAppend properties rawHasIl2121 ->
                let prior = MsBuildList.items (Map.find "NoWarn" comparison)
                // The SDK appends exactly this ordinal spelling; changing its switch must undo
                // that append and nothing else in NoWarn. A surviving item belongs to the build.
                if noWarn = prior @ [ "IL2121" ]
                   && ParsedText.equals (Map.find "PublishTrimmed" comparison, RuleTable.trueValue, StringComparison.OrdinalIgnoreCase)
                   && ParsedText.equals (Map.find "_TrimmerShowRedundantSuppressions" comparison, RuleTable.trueValue, StringComparison.OrdinalIgnoreCase) then prior
                else noWarn
            | _ -> noWarn

        [ for name, items in [ "NoWarn", attributedNoWarn; "WarningsNotAsErrors", MsBuildList.items (Map.find "WarningsNotAsErrors" properties) ] do
              for item in items do
                  if isIlSuppressionItem item then yield sprintf "%s contains %s" name item

          if isValue "SuppressTrimAnalysisWarnings" RuleTable.trueValue then
              yield "SuppressTrimAnalysisWarnings=true disarms the AOT warning gate"
          if isValue "IlcTreatWarningsAsErrors" RuleTable.falseValue then
              yield "IlcTreatWarningsAsErrors=false disarms the AOT warning gate" ]

    /// Classify a captured MSBuild property document using the same policy as live evaluation.
    let classifyEvaluatedProperties (json: string) (rawHasIl2121: bool) (withoutSdkJson: string option) : string list =
        let read (json: string) =
            use document = JsonDocument.Parse json
            let properties = document.RootElement.GetProperty "Properties"
            propertyNames
            |> List.map (fun name -> name, ParsedText.ofJsonString (properties.GetProperty name))
            |> Map.ofList
        try
            if (classifyProperties (read json) rawHasIl2121 (Option.map read withoutSdkJson)).IsEmpty then [] else [ "LOCK.il-nowarn" ]
        with :? JsonException | :? InvalidOperationException | :? KeyNotFoundException ->
            [ "LOCK.unrestored" ]

    let private emit path rule message = { Rule = rule; Path = path; Line = 0; Message = message }

    let private evaluateCell root rawHasIl2121 path ((configuration, rid) as cell) =
        let evaluation = AnalyzerHostSupport.evaluateRestoredSecurityInputs root path configuration rid
        let withoutSdk =
            match evaluation with
            | Ok value when canTestSdkAppend value.Properties rawHasIl2121 ->
                let globals = [ "_TrimmerShowRedundantSuppressions", "true"; "Configuration", configuration; "RuntimeIdentifier", rid ]
                AnalyzerHostSupport.evaluateMsBuild root path globals propertyNames []
                |> Result.map (fun comparison -> Some comparison.Properties)
            | _ -> Ok None
        cell, evaluation, withoutSdk

    let private evaluatedFindings (path: string) rawHasIl2121 evaluations : LockfileFinding list =
        let isCodec = String.Equals(path, CodecProject, pathComparison)
        let isHost = String.Equals(Path.GetFileName path, HostTestsProjectFile, StringComparison.OrdinalIgnoreCase)
        let hits = ResizeArray<string>()
        let failures = ResizeArray<string>()
        let references = HashSet<string>(StringComparer.OrdinalIgnoreCase)

        for (configuration, rid), (evaluation: Result<MsBuildEvaluation, string>), comparison in evaluations do
            match evaluation with
            | Error reason -> failures.Add(sprintf "%s/%s: %s" configuration rid reason)
            | Ok evaluation ->
                let withoutSdk =
                    match comparison with
                    | Ok properties -> properties
                    | Error reason ->
                        failures.Add(sprintf "%s/%s: SDK IL2121 comparison failed: %s" configuration rid reason)
                        None
                for hit in classifyProperties evaluation.Properties rawHasIl2121 withoutSdk do
                    hits.Add(sprintf "%s/%s: %s" configuration rid hit)

                if isCodec then
                    for package in evaluation.Items.["PackageReference"] do
                        if String.Equals(package.Identity, TestHostPackage, StringComparison.OrdinalIgnoreCase) then
                            references.Add package.Identity |> ignore

                if not isHost then
                    for project in evaluation.Items.["ProjectReference"] do
                        match project.FullPath with
                        | Some fullPath when String.Equals(Path.GetFileName fullPath, HostTestsProjectFile, StringComparison.OrdinalIgnoreCase) ->
                            references.Add fullPath |> ignore
                        | Some _ -> ()
                        | None -> failures.Add(sprintf "%s/%s: ProjectReference %s is missing FullPath" configuration rid project.Identity)

        [ if failures.Count > 0 then
              yield emit path "LOCK.unrestored" ("evaluated MSBuild query failed: " + String.Join("; ", failures))
          if hits.Count > 0 then
              yield emit path "LOCK.il-nowarn" ("evaluated properties suppress IL2/IL3 AOT warnings: " + String.Join("; ", hits))
          if references.Count > 0 then
              yield emit path "LOCK.testhost-codec" ("evaluated references include " + String.Join(", ", references)) ]

    let private evaluatedMatrixFindings root rawHasIl2121 matrix projects =
        let evaluate = evaluateCell root rawHasIl2121
        let restoreErrors path reason = [ emit path "LOCK.unrestored" reason; emit path "SCAN.restore" reason ]
        match projects with
        | first :: _ when matrix = MsBuild.securityMatrix && AnalyzerHostSupport.canBatchSecurityQueries root projects ->
            // All projects use the same completed restore. Keep one bounded queue across projects
            // so a slow cell does not stall the next project's read-only queries.
            match AnalyzerHostSupport.ensureRestored root first with
            | Error reason -> projects |> List.collect (fun path -> restoreErrors path reason)
            | Ok () ->
                [ for path in projects do
                      for cell in matrix do yield path, cell ]
                |> AnalyzerHostSupport.parallelMap (fun (path, cell) -> path, evaluate path cell)
                |> List.groupBy fst
                |> List.collect (fun (path, cells) -> evaluatedFindings path rawHasIl2121 (List.map snd cells))
        | _ ->
            [ for path in projects do
                  match AnalyzerHostSupport.ensureRestored root path with
                  | Error reason -> yield! restoreErrors path reason
                  | Ok () ->
                      let cells = AnalyzerHostSupport.parallelMap (evaluate path) matrix
                      yield! evaluatedFindings path rawHasIl2121 cells ]

    /// Temporary waiver (binding LockfileGuard.uiNpmrcFindings) until 0002f: `.npmrc` is not an XML/MSBuild
    /// input, so this isolated binding keeps the previous registry-line regex until the INI parser lands.
    /// No other binding uses Regex.
    let private uiNpmrcFindings (root: string) : LockfileFinding list =
        let npmRegistryPattern =
            System.Text.RegularExpressions.Regex(
                @"^registry\s*=\s*https?://registry\.npmjs\.org/?$",
                System.Text.RegularExpressions.RegexOptions.Compiled
            )

        let npmrc = Path.Combine(root, "ui", ".npmrc")
        let findings = ResizeArray<LockfileFinding>()
        let lines = File.ReadAllLines npmrc

        for index in 0 .. lines.Length - 1 do
            let line = lines.[index].Trim()

            if line.Length > 0 && not (line.StartsWith("#", StringComparison.Ordinal)) then
                if not (npmRegistryPattern.IsMatch line) then
                    findings.Add
                        { Rule = "LOCK.feed"
                          Path = "ui/.npmrc"
                          Line = index + 1
                          Message = sprintf "%s may only name registry.npmjs.org" line }

        findings |> Seq.toList

    let scanMatrix (root: string) matrix : LockfileFinding list =
        let root = Path.GetFullPath root
        let findings = ResizeArray<LockfileFinding>()

        let add rule (relativePath: string) line message =
            findings.Add
                { Rule = rule
                  Path = relativePath
                  Line = line
                  Message = message }

        let projects = Repo.enumerateSourceFiles root [] [ ".csproj"; ".fsproj" ]
        let projectsWithLockfile =
            projects |> List.filter (fun relativePath ->
                let directory = Repo.parentDirectory (Path.Combine(root, relativePath))
                if File.Exists(Path.Combine(directory, "packages.lock.json")) then
                    true
                else
                    add "LOCK.missing-lockfile" relativePath 0 "project has no sibling packages.lock.json"
                    false)

        let buildFiles = Repo.enumerateSourceFiles root [] [ ".props"; ".targets"; ".proj"; ".csproj"; ".fsproj" ]
        let mutable rawHasIl2121 = false
        let rawFindings = ResizeArray<LockfileFinding>()
        let parsedBuildFiles = ResizeArray<string * string * XDocument>()

        for relativePath in buildFiles do
            let fullPath = Path.Combine(root, relativePath)

            match loadXml fullPath with
            | Some document ->
                parsedBuildFiles.Add(relativePath, fullPath, document)
                let documentFindings, hasIl2121 = inspectRawBuildDocument relativePath document

                if hasIl2121 then
                    rawHasIl2121 <- true

                rawFindings.AddRange documentFindings
            | None -> add "LOCK.unrestored" relativePath 0 "MSBuild XML could not be parsed"

        let parsedByPath =
            parsedBuildFiles
            |> Seq.map (fun (relativePath, fullPath, document) -> relativePath, (fullPath, document))
            |> Map.ofSeq

        for relativePath in projects do
            match Map.tryFind relativePath parsedByPath with
            | Some(_, document) when String.Equals(relativePath, CodecProject, StringComparison.OrdinalIgnoreCase) ->
                findings.AddRange(codecProjectTestHostFindings relativePath document)
            | _ -> ()

        for relativePath, fullPath, document in parsedBuildFiles do
            findings.AddRange(testHostPropsFindings root relativePath fullPath document)

        findings.AddRange rawFindings

        let uiPackageJson = Path.Combine(root, "ui", "package.json")

        if File.Exists uiPackageJson then
            let pnpmLock = Path.Combine(root, "ui", "pnpm-lock.yaml")

            if not (File.Exists pnpmLock) then
                add "LOCK.ui-lockfile" "ui/pnpm-lock.yaml" 0 "ui/package.json exists without ui/pnpm-lock.yaml"

            let npmrc = Path.Combine(root, "ui", ".npmrc")

            if File.Exists npmrc then
                findings.AddRange(uiNpmrcFindings root)

        findings.AddRange(lockfileTestHostFindings root)

        let restoreFindings =
            if matrix = MsBuild.securityMatrix then DotNet.restorePolicyFindings root
            else DotNet.restorePolicyFindingsForMatrix root matrix
        for finding in restoreFindings do
            add finding.Rule finding.Path finding.Line finding.Message
            if finding.Rule = "SCAN.restore" then add "LOCK.unrestored" finding.Path finding.Line finding.Message

        if restoreFindings.IsEmpty && not (findings |> Seq.exists (fun finding -> finding.Rule = "LOCK.feed")) then
            if matrix <> MsBuild.securityMatrix && not projects.IsEmpty && projects = projectsWithLockfile then
                AnalyzerHostSupport.prepareFixtureRestore root matrix projects
            findings.AddRange(evaluatedMatrixFindings root rawHasIl2121 matrix projectsWithLockfile)

        findings
        |> Seq.sortBy (fun finding -> finding.Path, finding.Line, finding.Rule)
        |> Seq.toList

    let scan root = scanMatrix root MsBuild.securityMatrix
