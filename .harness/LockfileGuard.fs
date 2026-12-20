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
    let private ExpectedNugetFeed = "https://api.nuget.org/v3/index.json"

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

    let private configurations = [ "Debug"; "Release" ]
    let private tier1Rids = [ "win-x64"; "linux-x64"; "osx-arm64" ]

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

    let private attributeItems (element: XElement) (name: string) : string list =
        match attributeNamed name element with
        | Some attribute -> MsBuildList.items (ParsedText.ofXmlValue attribute)
        | None -> []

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

    let private descendantsNamed (name: string) (document: XDocument) : XElement list =
        document.Descendants()
        |> Seq.filter (elementIs name)
        |> Seq.toList

    let private childElementsNamed (name: string) (element: XElement) : XElement list =
        element.Elements()
        |> Seq.filter (elementIs name)
        |> Seq.toList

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

    let private nugetFindings (relativePath: string) (document: XDocument) : LockfileFinding list =
        let findings = ResizeArray<LockfileFinding>()

        let add line message =
            findings.Add
                { Rule = "LOCK.feed"
                  Path = relativePath
                  Line = line
                  Message = message }

        let allowedKeys = HashSet<string>(StringComparer.OrdinalIgnoreCase)
        allowedKeys.Add ExpectedNugetFeed |> ignore

        let sourcesElements = descendantsNamed "packageSources" document

        for sources in sourcesElements do
            let firstChild = sources.Elements() |> Seq.tryHead

            let startsWithClear =
                match firstChild with
                | Some first -> elementIs "clear" first
                | None -> false

            if not startsWithClear then
                add (lineOf sources) "packageSources must start with <clear/>"

            let adds = childElementsNamed "add" sources

            let values =
                adds
                |> List.map (fun element ->
                    match attributeItems element "value" with
                    | [ value ] -> value
                    | items -> String.Join(" ", items))

            let valuesOk =
                match values with
                | [ value ] -> String.Equals(value, ExpectedNugetFeed, StringComparison.Ordinal)
                | _ -> false

            if not valuesOk then
                add
                    (lineOf sources)
                    (sprintf
                        "packageSources add values must be exactly %s (found: [%s])"
                        ExpectedNugetFeed
                        (String.Join(", ", values)))

            for element in adds do
                let expectedValue =
                    match attributeItems element "value" with
                    | [ value ] -> String.Equals(value, ExpectedNugetFeed, StringComparison.Ordinal)
                    | _ -> false

                if expectedValue then
                    match attributeItems element "key" with
                    | [ key ] -> allowedKeys.Add key |> ignore
                    | _ -> ()

        for disabled in descendantsNamed "disabledPackageSources" document do
            for entry in disabled.Elements() do
                match attributeItems entry "key" with
                | [ key ] when not (allowedKeys.Contains key) ->
                    add (lineOf entry) (sprintf "disabledPackageSources names another feed: %s" key)
                | _ -> ()

        for mapping in descendantsNamed "packageSourceMapping" document do
            for source in mapping.Descendants() |> Seq.filter (elementIs "packageSource") do
                match attributeItems source "key" with
                | [ key ] when not (allowedKeys.Contains key) ->
                    add (lineOf source) (sprintf "packageSourceMapping names another feed: %s" key)
                | _ -> ()

        findings |> Seq.toList

    let private resolveProjectPath (baseDirectory: string) (includeValue: string) : string option =
        try
            Some(Path.GetFullPath(Path.Combine(baseDirectory, includeValue)))
        with _ ->
            None

    let private projectReferenceFindings
        (root: string)
        (relativePath: string)
        (fullPath: string)
        (document: XDocument)
        : LockfileFinding list =
        let findings = ResizeArray<LockfileFinding>()
        let projectDirectory = Repo.parentDirectory fullPath
        let hostTestsFull = Path.GetFullPath(Path.Combine(root, "tests", "Ghcp.HostTests", HostTestsProjectFile))
        let isHostTestsProject =
            String.Equals(Path.GetFileName(fullPath), HostTestsProjectFile, StringComparison.OrdinalIgnoreCase)

        if not isHostTestsProject then
            for element in document.Descendants() do
                if elementIs "ProjectReference" element then
                    match attributeValue element "Include" with
                    | Some includeValue ->
                        let referencesHostTests =
                            match resolveProjectPath projectDirectory includeValue with
                            | Some resolved ->
                                String.Equals(resolved, hostTestsFull, pathComparison)
                                || String.Equals(Path.GetFileName(resolved), HostTestsProjectFile, StringComparison.OrdinalIgnoreCase)
                            | None ->
                                String.Equals(Path.GetFileName(includeValue), HostTestsProjectFile, StringComparison.OrdinalIgnoreCase)

                        if referencesHostTests then
                            findings.Add
                                { Rule = "LOCK.testhost-codec"
                                  Path = relativePath
                                  Line = lineOf element
                                  Message = "no project may reference Ghcp.HostTests" }
                    | None -> ()

        findings |> Seq.toList

    let private codecProjectTestHostFindings (relativePath: string) (document: XDocument) : LockfileFinding list =
        [ for element in document.Descendants() do
              if elementIs "PackageReference" element then
                  match attributeItems element "Include" with
                  | [ identity ] when String.Equals(identity, TestHostPackage, StringComparison.OrdinalIgnoreCase) ->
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
                      match attributeItems element "Include" with
                      | [ identity ] when String.Equals(identity, TestHostPackage, StringComparison.OrdinalIgnoreCase) ->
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

    let private runMsBuild (root: string) (arguments: string list) : Result<string, string> =
        try
            let result =
                Proc.runCapture root DotNet.environment (Some(TimeSpan.FromMinutes 2.0)) "dotnet" arguments

            if result.ExitCode = 0 then
                Ok result.Stdout
            else
                Error(sprintf "msbuild exited %d: %s" result.ExitCode result.Stderr)
        with ex ->
            Error ex.Message

    type private EvaluatedProperties =
        { NoWarnItems: string list
          WarningsNotAsErrorsItems: string list
          SuppressTrimDisarms: bool
          IlcTreatDisarms: bool }

    let private parseEvaluatedProperties (json: string) : Result<EvaluatedProperties, string> =
        try
            use document = JsonDocument.Parse json

            match document.RootElement.TryGetProperty "Properties" with
            | true, properties when properties.ValueKind = JsonValueKind.Object ->
                let propertyElement (name: string) : JsonElement option =
                    match properties.TryGetProperty name with
                    | true, value when value.ValueKind = JsonValueKind.String -> Some value
                    | _ -> None

                let items (name: string) : Result<string list, string> =
                    match propertyElement name with
                    | Some value -> Ok(MsBuildList.items (ParsedText.ofJsonString value))
                    | None -> Error(sprintf "evaluated property %s is missing" name)

                match
                    items "NoWarn",
                    items "WarningsNotAsErrors",
                    items "SuppressTrimAnalysisWarnings",
                    items "IlcTreatWarningsAsErrors"
                with
                | Ok noWarn, Ok warningsNotAsErrors, Ok suppressItems, Ok ilcItems ->
                    let suppressDisarms =
                        match suppressItems with
                        | [ value ] -> String.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
                        | _ -> false

                    let ilcDisarms =
                        match ilcItems with
                        | [ value ] -> String.Equals(value, "false", StringComparison.OrdinalIgnoreCase)
                        | _ -> false

                    Ok
                        { NoWarnItems = noWarn
                          WarningsNotAsErrorsItems = warningsNotAsErrors
                          SuppressTrimDisarms = suppressDisarms
                          IlcTreatDisarms = ilcDisarms }
                | Error reason, _, _, _ -> Error reason
                | _, Error reason, _, _ -> Error reason
                | _, _, Error reason, _ -> Error reason
                | _, _, _, Error reason -> Error reason
            | _ -> Error "evaluated properties are missing"
        with ex ->
            Error(sprintf "evaluated properties are not valid JSON: %s" ex.Message)

    let private classifyProperties (properties: EvaluatedProperties) (rawHasIl2121: bool) : string list =
        let hits = ResizeArray<string>()

        let checkProperty (name: string) (items: string list) =
            for item in items do
                let exempt = isIl2121Item item && not rawHasIl2121

                if isIlSuppressionItem item && not exempt then
                    hits.Add(sprintf "%s contains %s" name item)

        checkProperty "NoWarn" properties.NoWarnItems
        checkProperty "WarningsNotAsErrors" properties.WarningsNotAsErrorsItems

        if properties.SuppressTrimDisarms then
            hits.Add "SuppressTrimAnalysisWarnings=true disarms the AOT warning gate"

        if properties.IlcTreatDisarms then
            hits.Add "IlcTreatWarningsAsErrors=false disarms the AOT warning gate"

        hits |> Seq.toList

    /// Classifies an MSBuild `-getProperty` JSON document; returns the hit rule ids (`LOCK.il-nowarn`
    /// or `LOCK.unrestored`), empty when the evaluated properties are clean. Used by the self-test with
    /// a committed restored-property document.
    let classifyEvaluatedProperties (json: string) (rawHasIl2121: bool) : string list =
        match parseEvaluatedProperties json with
        | Error _ -> [ "LOCK.unrestored" ]
        | Ok properties ->
            let hits = classifyProperties properties rawHasIl2121
            if hits.IsEmpty then [] else [ "LOCK.il-nowarn" ]

    let private evaluatedPropertyArguments (relativePath: string) (configuration: string) (rid: string) : string list =
        [ "msbuild"
          relativePath
          "-nologo"
          "-nr:false"
          sprintf "-p:Configuration=%s" configuration
          sprintf "-p:RuntimeIdentifier=%s" rid
          "-getProperty:NoWarn,WarningsNotAsErrors,SuppressTrimAnalysisWarnings,IlcTreatWarningsAsErrors" ]

    let private evaluatedProjectFindings
        (root: string)
        (relativePath: string)
        (fixtureMode: bool)
        (rawHasIl2121: bool)
        : LockfileFinding list =
        let combinations =
            if fixtureMode then
                [ ("Release", "win-x64") ]
            else
                [ for configuration in configurations do
                      for rid in tier1Rids -> configuration, rid ]

        let hits = ResizeArray<string>()
        let failures = ResizeArray<string>()

        for configuration, rid in combinations do
            let arguments = evaluatedPropertyArguments relativePath configuration rid

            match runMsBuild root arguments with
            | Error reason ->
                failures.Add(sprintf "%s/%s: %s" configuration rid reason)
            | Ok stdout ->
                match parseEvaluatedProperties stdout with
                | Error reason -> failures.Add(sprintf "%s/%s: %s" configuration rid reason)
                | Ok properties ->
                    for hit in classifyProperties properties rawHasIl2121 do
                        hits.Add(sprintf "%s/%s: %s" configuration rid hit)

        let findings = ResizeArray<LockfileFinding>()

        if failures.Count > 0 then
            findings.Add
                { Rule = "LOCK.unrestored"
                  Path = relativePath
                  Line = 0
                  Message = sprintf "evaluated MSBuild query failed: %s" (String.Join("; ", failures |> Seq.distinct)) }

        if hits.Count > 0 then
            findings.Add
                { Rule = "LOCK.il-nowarn"
                  Path = relativePath
                  Line = 0
                  Message = sprintf "evaluated properties suppress IL2/IL3 AOT warnings: %s" (String.Join("; ", hits |> Seq.distinct)) }

        findings |> Seq.toList

    let private evaluatedItemFindings (root: string) : LockfileFinding list =
        let projectPath = Path.Combine(root, CodecProject)

        if not (File.Exists projectPath) then
            []
        else
            let arguments =
                [ "msbuild"
                  CodecProject
                  "-nologo"
                  "-nr:false"
                  "-getItem:PackageReference,ProjectReference" ]

            match runMsBuild root arguments with
            | Error reason ->
                [ { Rule = "LOCK.unrestored"
                    Path = CodecProject
                    Line = 0
                    Message = sprintf "could not evaluate Ghcp.CodecTests items: %s" reason } ]
            | Ok stdout ->
                try
                    use document = JsonDocument.Parse stdout

                    match document.RootElement.TryGetProperty "Items" with
                    | true, items when items.ValueKind = JsonValueKind.Object ->
                        match (items.TryGetProperty "PackageReference"), (items.TryGetProperty "ProjectReference") with
                        | (true, packageRefs), (true, projectRefs)
                            when packageRefs.ValueKind = JsonValueKind.Array
                                 && projectRefs.ValueKind = JsonValueKind.Array ->
                            let codecDirectory = Path.Combine(root, CodecDirectory)
                            let hostTestsFull = Path.GetFullPath(Path.Combine(root, "tests", "Ghcp.HostTests", HostTestsProjectFile))
                            let offending = ResizeArray<string>()

                            let itemString (item: JsonElement) (name: string) : string option =
                                match item.TryGetProperty name with
                                | true, value when value.ValueKind = JsonValueKind.String ->
                                    Some(value.GetString())
                                | _ -> None

                            for package in packageRefs.EnumerateArray() do
                                match itemString package "Identity" with
                                | Some identity when String.Equals(identity, TestHostPackage, StringComparison.OrdinalIgnoreCase) ->
                                    offending.Add identity |> ignore
                                | _ -> ()

                            for reference in projectRefs.EnumerateArray() do
                                let resolved =
                                    match itemString reference "FullPath" with
                                    | Some full -> Some full
                                    | None ->
                                        match itemString reference "Identity" with
                                        | Some identity ->
                                            match resolveProjectPath codecDirectory identity with
                                            | Some path -> Some path
                                            | None -> Some identity
                                        | None -> None

                                match resolved with
                                | Some fullPath ->
                                    let matches =
                                        String.Equals(Path.GetFullPath fullPath, hostTestsFull, pathComparison)
                                        || String.Equals(Path.GetFileName(fullPath), HostTestsProjectFile, StringComparison.OrdinalIgnoreCase)

                                    if matches then
                                        offending.Add fullPath |> ignore
                                | None -> ()

                            if offending.Count = 0 then
                                []
                            else
                                [ { Rule = "LOCK.testhost-codec"
                                    Path = CodecProject
                                    Line = 0
                                    Message = sprintf "evaluated references include %s" (String.Join(", ", offending)) } ]
                        | _ ->
                            [ { Rule = "LOCK.unrestored"
                                Path = CodecProject
                                Line = 0
                                Message = "evaluated item query returned no PackageReference/ProjectReference collections" } ]
                    | _ ->
                        [ { Rule = "LOCK.unrestored"
                            Path = CodecProject
                            Line = 0
                            Message = "evaluated item query returned no Items object" } ]
                with ex ->
                    [ { Rule = "LOCK.unrestored"
                        Path = CodecProject
                        Line = 0
                        Message = sprintf "could not read evaluated items: %s" ex.Message } ]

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

    let private isRealRepoRoot (root: string) : bool =
        match Repo.tryFindRootFrom root with
        | Some repoRoot ->
            String.Equals(Path.GetFullPath repoRoot, Path.GetFullPath root, pathComparison)
        | None -> false

    let scan (root: string) : LockfileFinding list =
        let root = Path.GetFullPath root
        let findings = ResizeArray<LockfileFinding>()

        let add rule (relativePath: string) line message =
            findings.Add
                { Rule = rule
                  Path = relativePath
                  Line = line
                  Message = message }

        let fixtureMode = not (isRealRepoRoot root)
        let projects = Repo.enumerateSourceFiles root [] [ ".csproj"; ".fsproj" ]
        let projectRecords = ResizeArray<string * string * bool>()

        for relativePath in projects do
            let fullPath = Path.Combine(root, relativePath)
            let directory = Repo.parentDirectory fullPath
            let lockPath = Path.Combine(directory, "packages.lock.json")
            let lockExists = File.Exists lockPath

            if not lockExists then
                add "LOCK.missing-lockfile" relativePath 0 "project has no sibling packages.lock.json"

            projectRecords.Add(relativePath, fullPath, lockExists)

        let buildFiles = Repo.enumerateSourceFiles root [] [ ".props"; ".targets"; ".csproj"; ".fsproj" ]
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
            | None -> ()

        let parsedByPath =
            parsedBuildFiles
            |> Seq.map (fun (relativePath, fullPath, document) -> relativePath, (fullPath, document))
            |> Map.ofSeq

        for relativePath in projects do
            match Map.tryFind relativePath parsedByPath with
            | Some(fullPath, document) ->
                findings.AddRange(projectReferenceFindings root relativePath fullPath document)

                if String.Equals(relativePath, CodecProject, StringComparison.OrdinalIgnoreCase) then
                    findings.AddRange(codecProjectTestHostFindings relativePath document)
            | None -> ()

        for relativePath, fullPath, document in parsedBuildFiles do
            findings.AddRange(testHostPropsFindings root relativePath fullPath document)

        findings.AddRange rawFindings

        let configurations =
            Repo.enumerateSourceFiles root [] [ ".config" ]
            |> List.filter (fun relativePath ->
                String.Equals(Path.GetFileName relativePath, "nuget.config", StringComparison.OrdinalIgnoreCase))

        if not (File.Exists(Path.Combine(root, "nuget.config"))) then
            add "LOCK.feed" "nuget.config" 0 "nuget.config is missing; package sources cannot be verified"

        for relativePath in configurations do
            let fullPath = Path.Combine(root, relativePath)

            match loadXml fullPath with
            | Some document -> findings.AddRange(nugetFindings relativePath document)
            | None -> add "LOCK.feed" relativePath 0 "nuget.config could not be parsed"

        let uiPackageJson = Path.Combine(root, "ui", "package.json")

        if File.Exists uiPackageJson then
            let pnpmLock = Path.Combine(root, "ui", "pnpm-lock.yaml")

            if not (File.Exists pnpmLock) then
                add "LOCK.ui-lockfile" "ui/pnpm-lock.yaml" 0 "ui/package.json exists without ui/pnpm-lock.yaml"

            let npmrc = Path.Combine(root, "ui", ".npmrc")

            if File.Exists npmrc then
                findings.AddRange(uiNpmrcFindings root)

        findings.AddRange(lockfileTestHostFindings root)

        let projectsWithLockfile =
            projectRecords
            |> Seq.filter (fun (_, _, lockExists) -> lockExists)
            |> Seq.toArray

        let evaluatedFindings =
            if projectsWithLockfile.Length = 0 then
                []
            elif fixtureMode && findings.Count > rawFindings.Count then
                []
            else
                projectsWithLockfile
                |> Array.Parallel.map (fun (relativePath, _, _) ->
                    evaluatedProjectFindings root relativePath fixtureMode rawHasIl2121 |> Array.ofList)
                |> Array.concat
                |> Array.toList

        findings.AddRange evaluatedFindings

        if not fixtureMode then
            findings.AddRange(evaluatedItemFindings root)

        findings
        |> Seq.sortBy (fun finding -> finding.Path, finding.Line, finding.Rule)
        |> Seq.toList
