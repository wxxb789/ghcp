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

    let private formatRules (rules: string list) : string =
        if rules.IsEmpty then
            "0 findings"
        else
            String.Join(", ", rules |> List.distinct)

    /// LocGuard only needs line counts, so its size fixtures are generated instead of committed.
    let private createLocFixtures () : string =
        let tree = Path.Combine(Path.GetTempPath(), "ghcp-selftest-" + Guid.NewGuid().ToString("N"))

        let write (relative: string) (lines: int) (prefix: string) =
            let path = Path.Combine(tree, relative)
            Directory.CreateDirectory(Repo.parentDirectory path) |> ignore
            File.WriteAllText(path, String.init lines (fun index -> sprintf "// %s line %04d\n" prefix (index + 1)))

        let ratchet (relative: string) (entries: string list) =
            let path = Path.Combine(tree, relative)
            Directory.CreateDirectory(Repo.parentDirectory path) |> ignore
            File.WriteAllText(path, String.concat "" entries)

        write "pass/src/Big.cs" 1000 "loc-guard fixture big"
        write "pass/src/Ratcheted.cs" 840 "loc-guard fixture ratcheted"
        write "pass/src/Small.cs" 5 "loc-guard fixture small"
        ratchet "pass/.harness/loc-ratchet.txt" [ "src/Big.cs\t1000\n"; "src/Ratcheted.cs\t850\n" ]
        write "fail-cap/src/Cap.cs" 1001 "loc-guard fixture cap"
        write "fail-ratchet/src/Grow.cs" 821 "loc-guard fixture grow"
        ratchet "fail-ratchet/.harness/loc-ratchet.txt" [ "src/Grow.cs\t820\n" ]
        tree

    /// Guard -> failing fixture case -> the rule id that case must produce.
    let private guardExpectations : (string * string * string) list =
        [ "platform-guard", "fail-os-check", "R9.os-check-outside-platform"
          "platform-guard", "fail-directive", "R9.platform-directive"
          "slice-deps-guard", "fail-unlisted", "SLICE.unlisted-dependency"
          "workflow-guard", "fail-unpinned", "WF.action-unpinned"
          "workflow-guard", "fail-permissions", "WF.permissions-missing"
          "workflow-guard", "fail-telemetry", "WF.telemetry-env"
          "workflow-guard", "fail-rids", "WF.tier1-rids"
          "workflow-guard", "fail-pin", "WF.setup-dotnet-pin"
          "filetype-guard", "fail-script", "FT.script"
          "filetype-guard", "fail-output", "FT.generated-directory"
          "lockfile-guard", "fail-missing-lock", "LOCK.missing-lockfile"
          "lockfile-guard", "fail-feed", "LOCK.feed"
          "lockfile-guard", "fail-il-nowarn", "LOCK.il-nowarn"
          "lockfile-guard", "fail-testhost", "LOCK.testhost-codec"
          "lockfile-guard", "fail-ui-lock", "LOCK.ui-lockfile"
          "secret-log-guard", "fail-token", "SECRETLOG.banned-placeholder"
          "secret-log-guard", "fail-body", "SECRETLOG.banned-placeholder"
          "secret-log-guard", "fail-prompt", "SECRETLOG.banned-placeholder" ]

    let private kindName (kind: DeclarationKind) : string =
        match kind with
        | Class -> "class"
        | Struct -> "struct"
        | Interface -> "interface"
        | Enum -> "enum"
        | Record -> "record"
        | RecordClass -> "record-class"
        | RecordStruct -> "record-struct"
        | Delegate -> "delegate"

    /// `namespace <name>` plus one `Name<TAB>kind<TAB>top|nested<TAB>partial|plain` line per declaration.
    let private describe (declarations: FileDeclarations) : string list =
        [ yield "namespace " + defaultArg declarations.Namespace "-"
          for declaration in declarations.Declarations do
              yield
                  String.Join(
                      "\t",
                      [ declaration.Name
                        kindName declaration.Kind
                        (if declaration.IsNested then "nested" else "top")
                        (if declaration.IsPartial then "partial" else "plain") ]
                  ) ]

    let private scannerCases (root: string) : (string * bool * string) list =
        let directory = fixtureRoot root "scanner" ""
        let mismatches = ResizeArray<string>()
        let mutable files = 0

        for file in Directory.EnumerateFiles(directory, "*.cs") |> Seq.sortBy Path.GetFileName do
            files <- files + 1
            let expected = File.ReadAllLines(Path.ChangeExtension(file, ".expected")) |> List.ofArray
            let actual = CSharpDeclarations.scanFile file |> describe

            if actual <> expected then
                mismatches.Add(Path.GetFileName file)

        [ ("scanner.fixtures",
           files >= 9 && mismatches.Count = 0,
           sprintf "%d fixture files, %d mismatch(es): %s" files mismatches.Count (String.Join(", ", mismatches))) ]

    let private harnessCompileCases (root: string) : (string * bool * string) list =
        let pass = fixtureRoot root "harness-compile" "pass"
        let mismatch = fixtureRoot root "harness-compile" "fail-refpack-mismatch"
        let download = fixtureRoot root "harness-compile" "fail-refpack-download"
        let manifest = fixtureRoot root "harness-compile" "fail-manifest"

        let version (directory: string) =
            HarnessCompile.expectedRefPackVersion
                (File.ReadAllText(Path.Combine(directory, "bundled-versions.props")))
                "net10.0"

        let downloads (directory: string) =
            HarnessCompile.refPackDownloadsFrom (File.ReadAllText(Path.Combine(directory, "project.assets.json")))

        let pinned = version pass
        let selected = version mismatch
        let pin = HarnessCompile.pinVersion root

        [ ("harness-compile.refpack-parse", pinned = Some "10.0.16", sprintf "pass props -> %A" pinned)
          ("harness-compile.refpack-mismatch",
           pinned <> selected && selected = Some "10.0.15",
           sprintf "pass %A vs mismatch %A" pinned selected)
          ("harness-compile.refpack-download",
           downloads pass = [] && downloads download = [ "Microsoft.NETCore.App.Ref" ],
           sprintf "pass %A vs download %A" (downloads pass) (downloads download))
          ("harness-compile.pin-format",
           pin = Some((File.ReadAllText(HarnessCompile.pinPath root)).Trim()),
           sprintf "pin %A" pin)
          ("harness-compile.manifest-drift",
           HarnessCompile.manifestDrift
               (File.ReadAllText(Path.Combine(pass, "all.fsx")))
               (File.ReadAllText(Path.Combine(pass, "harness.fsproj")))
           |> List.isEmpty
           && not (
               HarnessCompile.manifestDrift
                   (File.ReadAllText(Path.Combine(manifest, "all.fsx")))
                   (File.ReadAllText(Path.Combine(manifest, "harness.fsproj")))
               |> List.isEmpty
           ),
           sprintf
               "%d drift line(s) in the mismatch fixture"
               (HarnessCompile.manifestDrift
                   (File.ReadAllText(Path.Combine(manifest, "all.fsx")))
                   (File.ReadAllText(Path.Combine(manifest, "harness.fsproj")))
               |> List.length)) ]

    let private benchCases (root: string) : (string * bool * string) list =
        let directory = Path.Combine(root, "bench", "fixtures", "compare")

        let compare (before: string) (after: string) =
            BenchCompare.run (Path.Combine(directory, before)) (Path.Combine(directory, after))

        let lastLine (lines: string list) = if lines.IsEmpty then "" else List.last lines

        let regression = compare "before-regression.json" "after-regression.json"
        let stable = compare "before-stable.json" "after-stable.json"
        let zeroGc = compare "before-zero-gc.json" "after-zero-gc.json"

        let rows =
            Directory.EnumerateFiles(Path.Combine(root, "bench", "results"), "*.json")
            |> Seq.sortBy Path.GetFileName
            |> Seq.map (fun path -> Path.GetFileName path, File.ReadAllText path)
            |> List.ofSeq

        let rendered = BenchReport.render rows

        [ ("bench.compare-regression",
           regression.Regression && lastLine regression.Lines = "compare: regression",
           lastLine regression.Lines)
          ("bench.compare-stable",
           (not stable.Regression) && lastLine stable.Lines = "compare: no regression",
           lastLine stable.Lines)
          ("bench.compare-zero-gc",
           zeroGc.Lines
           |> List.exists (fun line ->
               line.Contains("0 GCs in", StringComparison.Ordinal)
               && line.Contains("(floor-limited)", StringComparison.Ordinal)),
           zeroGc.Lines
           |> List.tryFind (fun line -> line.Contains("GC", StringComparison.Ordinal))
           |> Option.defaultValue "(no GC line)")
          ("bench.report-deterministic",
           rendered = BenchReport.render rows
           && rendered.Contains("bench/results/", StringComparison.Ordinal),
           sprintf "%d rows, %d chars" rows.Length rendered.Length) ]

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
            record "loc.pass" locPass.IsEmpty (formatRules locPass)

            let locCap = locRules "fail-cap"
            record "loc.cap" (List.contains "LOC.cap" locCap) (formatRules locCap)

            let locRatchet = locRules "fail-ratchet"
            record "loc.ratchet-grow" (List.contains "LOC.ratchet-grow" locRatchet) (formatRules locRatchet)

            let namingPass = namingRules "pass"
            record "naming.pass" namingPass.IsEmpty (formatRules namingPass)

            let duplicate = namingRules "fail-duplicate"
            record "naming.duplicate-type" (List.contains "R2.duplicate-type" duplicate) (formatRules duplicate)

            let suffix = namingRules "fail-suffix"
            record "naming.banned-suffix" (List.contains "R3.banned-suffix" suffix) (formatRules suffix)

            let folder = namingRules "fail-folder"
            record "naming.banned-folder" (List.contains "R4.banned-folder" folder) (formatRules folder)

            let mismatch = namingRules "fail-file-type"
            record "naming.file-type-mismatch" (List.contains "R1.file-type-mismatch" mismatch) (formatRules mismatch)

            let topLevel = namingRules "fail-top-level"
            record "naming.top-level-statements" (List.contains "R1.top-level-statements" topLevel) (formatRules topLevel)

            let testClassName = namingRules "fail-test-class-name"
            record "naming.test-class-name" (List.contains "R7.test-class-name" testClassName) (formatRules testClassName)

            let fixtureMirror = namingRules "fail-fixture-mirror"
            record "naming.fixture-mirror" (List.contains "R7.fixture-mirror" fixtureMirror) (formatRules fixtureMirror)

            for guard, caseName, rule in guardExpectations do
                let rules = GuardRegistry.scanTree (fixtureRoot root guard caseName) guard |> List.map (fun finding -> finding.Rule)
                record (sprintf "%s.%s" guard caseName) (List.contains rule rules) (formatRules rules)

            for guard in GuardRegistry.names do
                if guard <> "loc-guard" && guard <> "naming-guard" then
                    let rules = GuardRegistry.scanTree (fixtureRoot root guard "pass") guard |> List.map (fun finding -> finding.Rule)
                    record (sprintf "%s.pass" guard) rules.IsEmpty (formatRules rules)

            for caseName, passed, detail in scannerCases root do
                record caseName passed detail

            for caseName, passed, detail in harnessCompileCases root do
                record caseName passed detail

            for caseName, passed, detail in benchCases root do
                record caseName passed detail

            let lines = Repo.lineCount (Path.Combine(root, "build.fsx"))
            record "harness.dispatch-loc" (lines <= 30) (sprintf "build.fsx: %d lines (cap 30)" lines)
            List.ofSeq results
        finally
            if Directory.Exists locTree then
                Directory.Delete(locTree, recursive = true)
