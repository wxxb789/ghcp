namespace Ghcp.Harness

module SelfTest =

    open System
    open System.IO
    open CSharpDeclarations

    type SelfTestResult =
        { Case: string
          Passed: bool
          Detail: string }

    let private fixtureRoot (root: string) (guard: string) (case: string) : string =
        Path.Combine(root, ".harness", "fixtures", guard, case)

    /// LocGuard only needs line counts, so its size fixtures are generated instead of committed.
    let private createLocFixtures () : string =
        let tree = Path.Combine(Path.GetTempPath(), "ghcp-selftest-" + Guid.NewGuid().ToString("N"))

        let write (relative: string) (lines: int) (prefix: string) =
            let path = Path.Combine(tree, relative)
            Directory.CreateDirectory(Path.GetDirectoryName path) |> ignore
            File.WriteAllText(path, String.init lines (fun index -> sprintf "// %s line %04d\n" prefix (index + 1)))

        let ratchet (relative: string) (entries: string list) =
            let path = Path.Combine(tree, relative)
            Directory.CreateDirectory(Path.GetDirectoryName path) |> ignore
            File.WriteAllText(path, String.concat "" entries)

        write "pass/src/Big.cs" 1000 "loc-guard fixture big"
        write "pass/src/Ratcheted.cs" 840 "loc-guard fixture ratcheted"
        write "pass/src/Small.cs" 5 "loc-guard fixture small"
        ratchet "pass/.harness/loc-ratchet.txt" [ "src/Big.cs\t1000\n"; "src/Ratcheted.cs\t850\n" ]
        write "fail-cap/src/Cap.cs" 1001 "loc-guard fixture cap"
        write "fail-ratchet/src/Grow.cs" 821 "loc-guard fixture grow"
        ratchet "fail-ratchet/.harness/loc-ratchet.txt" [ "src/Grow.cs\t820\n" ]
        tree

    let private formatFindings (rules: string list) : string =
        if rules.IsEmpty then
            "0 findings"
        else
            String.Join(", ", rules |> List.distinct)

    let run (root: string) : SelfTestResult list =
        let results = ResizeArray<SelfTestResult>()
        let locTree = createLocFixtures ()

        let record case passed detail =
            results.Add
                { Case = case
                  Passed = passed
                  Detail = detail }

        try
            let locRules (caseName: string) =
                LocGuard.scan (Path.Combine(locTree, caseName)) |> List.map (fun finding -> finding.Rule)

            let namingRules (caseName: string) =
                NamingGuard.scan (fixtureRoot root "naming" caseName) |> List.map (fun finding -> finding.Rule)

            let locPass = locRules "pass"
            record "loc.pass" locPass.IsEmpty (formatFindings locPass)

            let locCap = locRules "fail-cap"
            record "loc.cap" (List.contains "LOC.cap" locCap) (formatFindings locCap)

            let locRatchet = locRules "fail-ratchet"
            record "loc.ratchet-grow" (List.contains "LOC.ratchet-grow" locRatchet) (formatFindings locRatchet)

            let namingPass = namingRules "pass"
            record "naming.pass" namingPass.IsEmpty (formatFindings namingPass)

            let duplicate = namingRules "fail-duplicate"
            record "naming.duplicate-type" (List.contains "R2.duplicate-type" duplicate) (formatFindings duplicate)

            let suffix = namingRules "fail-suffix"
            record "naming.banned-suffix" (List.contains "R3.banned-suffix" suffix) (formatFindings suffix)

            let folder = namingRules "fail-folder"
            record "naming.banned-folder" (List.contains "R4.banned-folder" folder) (formatFindings folder)

            let mismatch = namingRules "fail-file-type"
            record "naming.file-type-mismatch" (List.contains "R1.file-type-mismatch" mismatch) (formatFindings mismatch)

            let topLevel = namingRules "fail-top-level"
            record "naming.top-level-statements" (List.contains "R1.top-level-statements" topLevel) (formatFindings topLevel)

            let passRoot = fixtureRoot root "naming" "pass"

            let scan (relativePath: string) =
                CSharpDeclarations.scanFile (Path.Combine(passRoot, relativePath))

            let converter = scan "src/Ghcp/Features/Thing/ThingConverter.cs"
            let recordType = scan "src/Ghcp/Features/Thing/ThingRecord.cs"
            let point = scan "src/Ghcp/Kernel/Fidelity/Point.cs"
            let blockNamespace = scan "src/Ghcp/Kernel/Fidelity/FieldFidelity.cs"
            let partialMain = scan "src/Ghcp/Hosting/GhcpApplication.cs"
            let partialMap = scan "src/Ghcp/Hosting/GhcpApplication.Map.cs"

            let declares (declarations: FileDeclarations) (name: string) (kind: DeclarationKind) (nested: bool) =
                declarations.Declarations
                |> List.exists (fun declaration ->
                    declaration.Name = name && declaration.Kind = kind && declaration.IsNested = nested)

            let checks =
                [ "converter-class", declares converter "ThingConverter" Class false
                  "converter-nested-delegate", declares converter "Descriptor" Delegate true
                  "converter-nested-callback", declares converter "Callback" Delegate true
                  "converter-nested-class", declares converter "Inner" Class true
                  "converter-no-false-declarations",
                  not (
                      converter.Declarations
                      |> List.exists (fun declaration ->
                          List.contains declaration.Name [ "NotADeclaration"; "Fake"; "AlsoNot"; "AlsoCommented"; "TValue"; "TOut2" ]))
                  "converter-no-top-level-statements", converter.TopLevelStatements.IsEmpty
                  "record-kind", declares recordType "ThingRecord" Record false
                  "record-struct-kind", declares point "Point" RecordStruct false
                  "block-namespace", blockNamespace.Namespace = Some "Ghcp.Kernel.Fidelity"
                  "partial-main", declares partialMain "GhcpApplication" Class false && partialMain.Declarations |> List.exists (fun d -> d.IsPartial)
                  "partial-aspect", declares partialMap "GhcpApplication" Class false && partialMap.Declarations |> List.exists (fun d -> d.IsPartial) ]

            let failed = checks |> List.filter (fun (_, passed) -> not passed) |> List.map fst
            record "scanner.accuracy" failed.IsEmpty (if failed.IsEmpty then sprintf "%d assertions" checks.Length else "failed: " + String.Join(", ", failed))

            let lines = Repo.lineCount (Path.Combine(root, "build.fsx"))
            record "harness.dispatch-loc" (lines <= 30) (sprintf "build.fsx: %d lines (cap 30)" lines)
            List.ofSeq results
        finally
            if Directory.Exists locTree then
                Directory.Delete(locTree, recursive = true)
