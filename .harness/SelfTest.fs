namespace Ghcp.Harness

module SelfTest =

    open System
    open System.Globalization
    open System.IO
    open System.Text.Json
    open System.Text.RegularExpressions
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
          "platform-guard", "fail-static-import", "R9.os-check-outside-platform"
          "platform-guard", "fail-using-alias", "R9.os-check-outside-platform"
          "platform-guard", "fail-nested-platform", "R9.os-check-outside-platform"
          "platform-guard", "fail-directive", "R9.platform-directive"
          "platform-guard", "fail-interop", "R9.interop-outside-platform"
          "platform-guard", "fail-broker-name", "R9.broker-type"
          "platform-guard", "fail-broker-seam", "R9.broker-seam"
          "dependency-guard", "fail-project", "DEPEND.prohibited-source"
          "dependency-guard", "fail-central", "DEPEND.prohibited-source"
          "dependency-guard", "fail-lock", "DEPEND.prohibited-source"
          "dependency-guard", "fail-targets", "DEPEND.prohibited-source"
          "dependency-guard", "fail-csharp", "DEPEND.prohibited-source"
          "slice-deps-guard", "fail-unlisted", "SLICE.unlisted-dependency"
          "slice-deps-guard", "fail-unqualified", "SLICE.unlisted-dependency"
          "slice-deps-guard", "fail-global-using", "SLICE.unlisted-dependency"
          "workflow-guard", "fail-unpinned", "WF.action-unpinned"
          "workflow-guard", "fail-quoted-uses", "WF.action-unpinned"
          "workflow-guard", "fail-yaml-unpinned", "WF.action-unpinned"
          "workflow-guard", "fail-permissions", "WF.permissions-missing"
          "workflow-guard", "fail-write-all", "WF.permissions-missing"
          "workflow-guard", "fail-contents-write", "WF.permissions-missing"
          "workflow-guard", "fail-job-permissions", "WF.permissions-missing"
          "workflow-guard", "fail-job-write-all", "WF.permissions-missing"
          "workflow-guard", "fail-telemetry", "WF.telemetry-env"
          "workflow-guard", "fail-job-telemetry", "WF.telemetry-env"
          "workflow-guard", "fail-flow-telemetry", "WF.telemetry-env"
          "workflow-guard", "fail-rids", "WF.tier1-rids"
          "workflow-guard", "fail-pin", "WF.setup-dotnet-pin"
          "workflow-guard", "fail-egress-missing", "WF.egress-deny-job"
          "workflow-guard", "fail-egress-continue", "WF.egress-deny-job"
          "workflow-guard", "fail-egress-no-unshare", "WF.egress-deny-job"
          "workflow-guard", "fail-egress-no-setpriv", "WF.egress-deny-job"
          "workflow-guard", "fail-testingplatform-telemetry", "WF.telemetry-env"
          "workflow-guard", "fail-shallow-guards", "WF.guards-full-history"
          "workflow-guard", "fail-no-evidence-base", "WF.guards-full-history"
          "egress-guard", "fail-detector-missing", "EGRESS.detector-missing"
          "evidence-guard", "fail-log-missing", "MUT.log-missing"
          "evidence-guard", "fail-log-name", "MUT.log-name"
          "evidence-guard", "fail-not-run", "MUT.not-run"
          "evidence-guard", "fail-orphan-log", "MUT.orphan-log"
          "evidence-guard", "fail-format", "MUT.format"
          "evidence-guard", "fail-single-change", "MUT.single-change"
          "evidence-guard", "fail-mutation-cell", "MUT.mutation-cell"
          "evidence-guard", "fail-commit-unknown", "MUT.commit-unknown"
          "evidence-guard", "fail-old-text", "MUT.old-text"
          "evidence-guard", "fail-header-mismatch", "MUT.header-mismatch"
          "evidence-guard", "fail-test-name", "MUT.test-name"
          "evidence-guard", "fail-red-not-failed", "MUT.red-not-failed"
          "evidence-guard", "fail-green-not-passed", "MUT.green-not-passed"
          "evidence-guard", "fail-duplicate-output", "MUT.duplicate-output"
          "evidence-guard", "fail-size", "MUT.size"
          "evidence-guard", "fail-noncanonical-table", "MUT.noncanonical-table"
          "evidence-guard", "fail-lifecycle", "MUT.lifecycle"
          "evidence-guard", "fail-base-unresolved", "MUT.base-unresolved"
          "filetype-guard", "fail-script", "FT.script"
          "filetype-guard", "fail-output", "FT.generated-directory"
          "lockfile-guard", "fail-missing-lock", "LOCK.missing-lockfile"
          "lockfile-guard", "fail-feed", "LOCK.feed"
          "lockfile-guard", "fail-il-nowarn", "LOCK.il-nowarn"
          "lockfile-guard", "fail-testhost", "LOCK.testhost-codec"
          "lockfile-guard", "fail-project-reference", "LOCK.testhost-codec"
          "lockfile-guard", "fail-testhost-lock", "LOCK.testhost-codec"
          "lockfile-guard", "fail-testhost-props", "LOCK.testhost-codec"
          "lockfile-guard", "fail-nested-feed", "LOCK.feed"
          "lockfile-guard", "fail-trim-suppression", "LOCK.il-nowarn"
          "lockfile-guard", "fail-ui-lock", "LOCK.ui-lockfile"
          "secret-log-guard", "fail-token", "SECRETLOG.banned-placeholder"
          "secret-log-guard", "fail-body", "SECRETLOG.banned-placeholder"
          "secret-log-guard", "fail-const-template", "SECRETLOG.banned-placeholder"
          "secret-log-guard", "fail-const-other-class", "SECRETLOG.banned-placeholder"
          "secret-log-guard", "fail-access-tokens", "SECRETLOG.banned-placeholder"
          "secret-log-guard", "fail-authorization-bytes", "SECRETLOG.banned-placeholder"
          "secret-log-guard", "fail-prompt", "SECRETLOG.banned-placeholder"
          "trust-guard", "fail-ban-x509store", "TRUST.banned-store-access"
          "trust-guard", "fail-ban-accept-any", "TRUST.banned-store-access"
          "trust-guard", "fail-ban-custom-validation", "TRUST.banned-store-access"
          "trust-guard", "fail-ban-certificate-trust", "TRUST.banned-store-access"
          "trust-guard", "fail-ban-allow-unknown", "TRUST.banned-store-access"
          "trust-guard", "fail-ban-chain-policy", "TRUST.banned-store-access"
          "trust-guard", "fail-ban-chain-policy-coalesce", "TRUST.banned-store-access"
          "trust-guard", "fail-ban-server-chain", "TRUST.banned-store-access"
          "trust-guard", "fail-certificate-context", "TRUST.banned-certificate-context"
          "trust-guard", "fail-verification-flags", "TRUST.banned-verification-flags"
          "trust-guard", "fail-snapshot-readwrite", "TRUST.snapshot-allowlist"
          "trust-guard", "fail-snapshot-mutation", "TRUST.snapshot-allowlist"
          "trust-guard", "fail-snapshot-other-receiver", "TRUST.snapshot-allowlist"
          "trust-guard", "fail-snapshot-openflag-cast", "TRUST.snapshot-allowlist"
          "trust-guard", "fail-snapshot-chained-call", "TRUST.snapshot-allowlist"
          "trust-guard", "fail-snapshot-three-args", "TRUST.snapshot-allowlist"
          "trust-guard", "fail-snapshot-openflag-add", "TRUST.snapshot-allowlist"
          "trust-guard", "fail-snapshot-openflag-complement", "TRUST.snapshot-allowlist"
          "trust-guard", "fail-snapshot-method-group", "TRUST.snapshot-allowlist"
          "trust-guard", "fail-snapshot-store-alias", "TRUST.snapshot-allowlist"
          "trust-guard", "fail-snapshot-multiline-ctor", "TRUST.snapshot-allowlist"
          "trust-guard", "fail-snapshot-interpolated-hole", "TRUST.snapshot-allowlist"
          "trust-guard", "fail-snapshot-verbatim-hole", "TRUST.snapshot-allowlist"
          "trust-guard", "fail-snapshot-raw-hole", "TRUST.snapshot-allowlist"
          "trust-guard", "fail-unicode-escape", "TRUST.unicode-escape"
          "trust-guard", "fail-unicode-escape-snapshot", "TRUST.unicode-escape"
          "trust-guard", "fail-unicode-escape-tests", "TRUST.unicode-escape"
          "trust-guard", "fail-unicode-escape-hole", "TRUST.unicode-escape"
          "trust-guard", "fail-unicode-escape-verbatim-quote", "TRUST.unicode-escape"
          "trust-guard", "fail-shadow-openflags", "TRUST.shadow-trust-type"
          "trust-guard", "fail-shadow-x509store", "TRUST.shadow-trust-type"
          "trust-guard", "fail-shadow-storename", "TRUST.shadow-trust-type"
          "trust-guard", "fail-shadow-storelocation", "TRUST.shadow-trust-type"
          "trust-guard", "fail-extension-open", "TRUST.shadow-trust-type"
          "trust-guard", "fail-callback-allowlist", "TRUST.remote-callback-allowlist"
          "trust-guard", "fail-allowlist-missing", "TRUST.allowlist-missing"
          "trust-guard", "fail-handler-factory-new", "TRUST.handler-factory-allowlist"
          "trust-guard", "fail-handler-factory-httpclienthandler", "TRUST.handler-factory-allowlist"
          "trust-guard", "fail-handler-factory-add", "TRUST.handler-factory-allowlist"
          "trust-guard", "fail-macos-persist-key", "TRUST.macos-key-storage"
          "trust-guard", "fail-macos-machine-key", "TRUST.macos-key-storage" ]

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

    let private lexerCases () : (string * bool * string) list =
        let squash (value: string) : string =
            String(value |> Seq.filter (fun character -> not (Char.IsWhiteSpace character)) |> Seq.toArray)

        let check (label: string) (source: string) (expected: string) : string * bool * string =
            let actual = CSharpDeclarations.codeOnly source |> squash
            let expected = squash expected
            label, actual = expected, sprintf "expected '%s' got '%s'" expected actual

        [ check
              "lexer.interpolated-regular"
              "$\"a {One} b {{Two}} c {Three:N2} d {Four,5} e\""
              "OneThreeFour,"
          check
              "lexer.interpolated-verbatim"
              "$@\"x {{A}} {One} \"\"{Two:N2}\"\" {Three,5} end\" + @$\"{Four} {{B}}\""
              "OneTwoThree,+Four"
          check
              "lexer.interpolated-raw"
              "$\"\"\"x {\"skip\"} {One} {\"nested\"} {Two:N2} end\"\"\""
              "OneTwo"
          check
              "lexer.interpolated-raw-multi-dollar"
              "$$\"\"\"{\"key\":\"{{path}}\"}\"\"\""
              "path"
          check
              "lexer.interpolated-format-alignment"
              "$\"{x:N2} {y,5} {z,-5} {w, 3:N2}\""
              "xy,z,-w,"
          check
              "lexer.nested-string-in-hole"
              "$\"a {Wrap(@\"{NoHole}\" + $\"{Inner}\")} b\""
              "Wrap(+Inner)"
          check
              "lexer.verbatim-quote-literal"
              "var q = @\"\"\"\"; Danger(); var r = 1;"
              "var q = ; Danger(); var r = ;"
          check
              "lexer.interpolated-verbatim-quote-literal"
              "var q = $@\"\"\"\"; Danger();"
              "var q = ; Danger();"
          check
              "lexer.interpolated-verbatim-quote-run-hole"
              "var q = @$\"\"\"{X}\"\" a\"; Danger();"
              "var q = X; Danger();"
          check
              "lexer.verbatim-quote-run"
              "var q = @\"\"\"a\"\" b\"; Danger(); var r = @\"\"\"\";"
              "var q = ; Danger(); var r = ;" ]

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

        let facts: HarnessCompile.SdkFacts =
            { Pin = Some "10.0.405"
              Ci = false
              SelectedVersion = Some "11.0.101"
              SelectedPack = Some "10.0.16"
              PackPresent = true
              PinnedInstalled = false
              PinnedPack = None }

        let judge (label: string) (input: HarnessCompile.SdkFacts) (expected: string) : string * bool * string =
            let detail =
                match HarnessCompile.precheck input with
                | HarnessCompile.Blocked(blocked, _) -> blocked
                | HarnessCompile.Ready ready -> ready

            label, detail.Contains(expected, StringComparison.Ordinal), detail

        let pinnedFacts =
            { facts with
                PinnedInstalled = true
                PinnedPack = Some "10.0.16" }

        let precheckCases =
            [ judge "harness-compile.precheck-pin" { facts with Pin = None } "dotnet10-sdk.txt"
              judge "harness-compile.precheck-version" { facts with SelectedVersion = None } "dotnet --version"
              judge "harness-compile.precheck-selected-pack" { facts with SelectedPack = None } "TargetingPackVersion"
              judge "harness-compile.precheck-missing-pack" { facts with PackPresent = false } "targeting pack 10.0.16 is missing"
              judge
                  "harness-compile.precheck-pin-mismatch"
                  { pinnedFacts with
                      PinnedPack = Some "10.0.15" }
                  "ships Microsoft.NETCore.App.Ref 10.0.15"
              judge "harness-compile.precheck-pin-installed" pinnedFacts "pin 10.0.405 installed"
              judge
                  "harness-compile.precheck-pin-unreadable"
                  { pinnedFacts with
                      PinnedPack = None }
                  "installed pinned SDK 10.0.405"
              judge "harness-compile.precheck-ci-requires-pin" { facts with Ci = true } "CI=true requires it"
              judge "harness-compile.precheck-local-without-pin" facts "is not installed on this host" ]

        let downloadFailure =
            HarnessCompile.refPackDownloadFailure [ "Microsoft.NETCore.App.Ref" ]

        let downloadVerdict =
            match downloadFailure with
            | Some detail -> detail.Contains("downloaded a targeting pack", StringComparison.Ordinal)
            | None -> false

        precheckCases
        @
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
          ("harness-compile.refpack-download-verdict",
           downloadVerdict && HarnessCompile.refPackDownloadFailure [] = None,
           sprintf "fixture download -> %A" downloadFailure)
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

    /// The p50 line's four CI bounds, so the regression rule is checked against the numbers it printed.
    let private ciBounds (line: string) : (float * float * float * float) option =
        let matched =
            Regex.Match(
                line,
                @"before 95% CI \[(?<bl>[-\d.]+), (?<bu>[-\d.]+)\], after 95% CI \[(?<al>[-\d.]+), (?<au>[-\d.]+)\]",
                RegexOptions.CultureInvariant
            )

        if not matched.Success then
            None
        else
            let read (name: string) =
                Double.Parse(matched.Groups.[name].Value, CultureInfo.InvariantCulture)

            Some(read "bl", read "bu", read "al", read "au")

    /// Whole-output comparison against a committed rendering for the fixed seed.
    let private goldenCase
        (directory: string)
        (pair: string)
        (outcome: BenchCompare.CompareOutcome)
        : bool * string =
        let path = Path.Combine(directory, pair + ".expected.txt")

        let expected =
            if not (File.Exists path) then
                [ "(missing " + pair + ".expected.txt)" ]
            else
                File.ReadAllText(path).Replace("\r\n", "\n").TrimEnd('\n').Split('\n')
                |> List.ofArray

        let actual = outcome.Lines
        let width = max expected.Length actual.Length

        let mismatch =
            [ 0 .. width - 1 ]
            |> List.tryPick (fun index ->
                let wanted = if index < expected.Length then expected[index] else "<missing>"
                let got = if index < actual.Length then actual[index] else "<missing>"
                if wanted = got then None else Some(sprintf "line %d expected '%s' got '%s'" (index + 1) wanted got))

        match mismatch with
        | None -> true, sprintf "%d lines match the golden rendering" actual.Length
        | Some detail -> false, detail

    let private benchCases (root: string) : (string * bool * string) list =
        let directory = Path.Combine(root, "bench", "fixtures", "compare")

        let compare (before: string) (after: string) =
            BenchCompare.run (Path.Combine(directory, before)) (Path.Combine(directory, after))

        let lastLine (lines: string list) = if lines.IsEmpty then "" else List.last lines

        let regression = compare "before-regression.json" "after-regression.json"
        let stable = compare "before-stable.json" "after-stable.json"
        let zeroGc = compare "before-zero-gc.json" "after-zero-gc.json"
        let overlap = compare "before-overlap.json" "after-overlap.json"

        let golden (label: string) (pair: string) (outcome: BenchCompare.CompareOutcome) : string * bool * string =
            let passed, detail = goldenCase directory pair outcome
            label, passed, detail

        let p50Line (outcome: BenchCompare.CompareOutcome) =
            outcome.Lines
            |> List.tryFind (fun line -> line.StartsWith("p50:", StringComparison.Ordinal))
            |> Option.defaultValue ""

        let rows =
            Directory.EnumerateFiles(Path.Combine(root, "bench", "results"), "*.json")
            |> Seq.sortBy Path.GetFileName
            |> Seq.map (fun path -> Path.GetFileName path, File.ReadAllText path)
            |> List.ofSeq

        let rendered = BenchReport.render rows

        let oversizedResult =
            let directory = Path.Combine(Path.GetTempPath(), "ghcp-selftest-load-" + Guid.NewGuid().ToString("N"))
            let path = Path.Combine(directory, "result.json")
            let samples = 200_000
            Directory.CreateDirectory directory |> ignore

            try
                do
                    use stream = new MemoryStream()

                    do
                        use writer = new Utf8JsonWriter(stream)
                        writer.WriteStartObject()
                        writer.WriteNumber("measured_requests", samples)
                        writer.WriteNumber("errors", 0)
                        writer.WriteStartObject("latency_us")
                        writer.WriteNumber("p50", 12.5)
                        writer.WriteNumber("p99", 41.0)
                        writer.WriteEndObject()
                        writer.WriteStartArray("samples_us")

                        for index in 0 .. samples - 1 do
                            writer.WriteNumberValue(float index / 1000.0)

                        writer.WriteEndArray()
                        writer.WriteEndObject()

                    File.WriteAllText(path, Text.Encoding.UTF8.GetString(stream.ToArray()))

                let size = FileInfo(path).Length
                use document = BenchMacro.readResultFile path
                let samplesRead = document.RootElement.GetProperty("samples_us").GetArrayLength()

                let measuredRead =
                    document.RootElement.GetProperty("measured_requests").GetInt32()

                (size > int64 Proc.MaxCaptureBytes
                 && samplesRead = samples
                 && measuredRead = samples,
                 sprintf "%d bytes (> %d capture limit), %d samples read back" size Proc.MaxCaptureBytes samplesRead)
            finally
                if Directory.Exists directory then
                    Directory.Delete(directory, recursive = true)

        [ ("bench.compare-regression",
           regression.Regression
           && lastLine regression.Lines = "compare: regression"
           && (match ciBounds (p50Line regression) with
               | Some(_, beforeUpper, afterLower, _) -> beforeUpper < afterLower
               | None -> false),
           p50Line regression)
          ("bench.compare-stable",
           (not stable.Regression) && lastLine stable.Lines = "compare: no regression",
           lastLine stable.Lines)
          ("bench.compare-overlap",
           (not overlap.Regression)
           && lastLine overlap.Lines = "compare: no regression"
           && (p50Line overlap)
               .Contains(
                   "before 6.00 us, after 18.00 us, delta +12.00 us, threshold 5.00 us",
                   StringComparison.Ordinal
               )
           && (match ciBounds (p50Line overlap) with
               | Some(_, beforeUpper, afterLower, _) -> beforeUpper >= afterLower
               | None -> false),
           p50Line overlap)
          ("bench.compare-zero-gc",
           zeroGc.Lines
           |> List.exists (fun line -> line = "p50 ratio >= 16.00x (floor-limited)")
           && (zeroGc.Lines
               |> List.exists (fun line -> line = "0 GCs in 20000 requests; ratio >= 40.00x (floor-limited)")),
           zeroGc.Lines
           |> List.tryFind (fun line -> line.Contains("GC", StringComparison.Ordinal))
           |> Option.defaultValue "(no GC line)")
          golden "bench.compare-golden-regression" "regression" regression
          golden "bench.compare-golden-stable" "stable" stable
          golden "bench.compare-golden-zero-gc" "zero-gc" zeroGc
          golden "bench.compare-golden-overlap" "overlap" overlap
          ("bench.report-deterministic",
           rendered = BenchReport.render rows
           && rendered.Contains("bench/results/", StringComparison.Ordinal),
           sprintf "%d rows, %d chars" rows.Length rendered.Length)
          ("bench.load-result-file", fst oversizedResult, snd oversizedResult) ]

    /// Each canned report must be rejected: missing, self-check failed, a violation, a pending connect,
    /// and two reports for one process.
    let private egressReportCases (root: string) : (string * bool * string) list =
        let directory = fixtureRoot root "egress-guard" "report"

        let rejects (caseName: string) (fixture: string) : string * bool * string =
            match TestEgress.evaluateDirectory (Path.Combine(directory, fixture)) with
            | Error message -> caseName, true, message
            | Ok summary -> caseName, false, sprintf "accepted report %s" summary.File

        [ rejects "egress-report.missing" "missing"
          rejects "egress-report.self-check-failed" "self-check-failed"
          rejects "egress-report.one-violation" "one-violation"
          rejects "egress-report.one-pending" "one-pending"
          rejects "egress-report.two-reports" "two-reports" ]

    let private writeFixtureFile (root: string) (relative: string) (content: string) : unit =
        let path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar))
        Directory.CreateDirectory(Repo.parentDirectory path) |> ignore
        File.WriteAllText(path, content)

    let private runGit (root: string) (arguments: string list) : string =
        let result = Proc.runCaptureIn root "git" arguments

        if result.ExitCode <> 0 then
            failwithf "git %s failed (%d): %s" (String.concat " " arguments) result.ExitCode (Output.combined result.Stdout result.Stderr)

        result.Stdout.Trim()

    let private copyDirectory (source: string) (destination: string) : unit =
        Directory.CreateDirectory destination |> ignore

        for file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories) do
            let target = Path.Combine(destination, Path.GetRelativePath(source, file))
            Directory.CreateDirectory(Repo.parentDirectory target) |> ignore
            File.Copy(file, target, true)

    let private evidenceTempTree (label: string) : string =
        Path.Combine(Path.GetTempPath(), "ghcp-evidence-" + label + "-" + Guid.NewGuid().ToString("N"))

    let private deleteTreeIfPresent (tree: string) : unit =
        if Directory.Exists tree then
            try
                for file in Directory.EnumerateFiles(tree, "*", SearchOption.AllDirectories) do
                    let attributes = File.GetAttributes file

                    if attributes.HasFlag FileAttributes.ReadOnly then
                        File.SetAttributes(file, attributes &&& ~~~FileAttributes.ReadOnly)

                Directory.Delete(tree, recursive = true)
            with _ ->
                ()

    let private initGitTree (root: string) : unit =
        writeFixtureFile root ".harness/evidence-legacy.txt" "# no legacy evidence in this history\n"
        runGit root [ "init"; "-q"; "-b"; "main" ] |> ignore

    let private commitAll (root: string) (subject: string) : string =
        runGit root [ "add"; "-A" ] |> ignore
        runGit root [ "-c"; "user.name=fixture"; "-c"; "user.email=fixture@example.invalid"; "commit"; "-q"; "-m"; subject ] |> ignore
        runGit root [ "rev-parse"; "HEAD" ]

    let private withEvidenceBase (value: string option) (action: unit -> 'a) : 'a =
        let previous = Environment.GetEnvironmentVariable "GHCP_EVIDENCE_BASE"

        match value with
        | Some text -> Environment.SetEnvironmentVariable("GHCP_EVIDENCE_BASE", text)
        | None -> Environment.SetEnvironmentVariable("GHCP_EVIDENCE_BASE", null)

        try action()
        finally
            match previous with
            | null -> Environment.SetEnvironmentVariable("GHCP_EVIDENCE_BASE", null)
            | text -> Environment.SetEnvironmentVariable("GHCP_EVIDENCE_BASE", text)

    let private evidenceRulesAt (tree: string) : string list =
        EvidenceGuard.scan tree |> List.map (fun finding -> finding.Rule)

    let private scanEvidenceFixture (root: string) (caseName: string) (subject: string) : string list =
        let tree = evidenceTempTree caseName
        try
            copyDirectory (fixtureRoot root "evidence-guard" caseName) tree
            initGitTree tree
            commitAll tree subject |> ignore
            withEvidenceBase None (fun () -> evidenceRulesAt tree)
        finally
            deleteTreeIfPresent tree

    let private scanOldTextFixture (root: string) : string list =
        let tree = evidenceTempTree "old-text"
        try
            copyDirectory (fixtureRoot root "evidence-guard" "fail-old-text") tree
            initGitTree tree
            let redPath = Path.Combine(tree, "docs", "evidence", "fail-old-text", "mutations", "old.red.txt")
            let greenPath = Path.Combine(tree, "docs", "evidence", "fail-old-text", "mutations", "old.green.txt")
            let redText = File.ReadAllText redPath
            let greenText = File.ReadAllText greenPath
            File.Delete redPath
            File.Delete greenPath
            let sourceCommit = commitAll tree "chore: source"
            File.WriteAllText(redPath, redText.Replace("PLACEHOLDER_COMMIT", sourceCommit))
            File.WriteAllText(greenPath, greenText.Replace("PLACEHOLDER_COMMIT", sourceCommit))
            commitAll tree "chore: logs" |> ignore
            withEvidenceBase None (fun () -> evidenceRulesAt tree)
        finally
            deleteTreeIfPresent tree

    let private evidenceGuardCaseRules (root: string) (caseName: string) : string list =
        match caseName with
        | "fail-base-unresolved" ->
            withEvidenceBase (Some "no-such-ref")
                (fun () -> evidenceRulesAt (fixtureRoot root "evidence-guard" caseName))
        | "fail-old-text" -> scanOldTextFixture root
        | _ ->
            withEvidenceBase None (fun () -> evidenceRulesAt (fixtureRoot root "evidence-guard" caseName))

    let private frozenAtHeadRules () : string list =
        let tree = evidenceTempTree "frozen-head"
        try
            writeFixtureFile tree ".harness/Fixture.fs" "let value = 1\n"
            writeFixtureFile tree ".harness/evidence-frozen.txt" "# base\n"
            writeFixtureFile tree "goals/0044-frozen-head-fixture.md" "# 0044\n\nStatus: Done\n"
            writeFixtureFile tree "docs/design.md"
                "# design\n\n| Goal | Title | Status | Prerequisite |\n|---|---|---|---|\n| [0044](../goals/0044-frozen-head-fixture.md) | Fixture | Done | none |\n"
            initGitTree tree
            let baseCommit = commitAll tree "chore: base"
            writeFixtureFile tree ".harness/evidence-frozen.txt" "0044-frozen-head-fixture\n"
            writeFixtureFile tree "docs/evidence/0044-frozen-head-fixture.md"
                "## Mutation proofs\n\n| Id | Mutation | Test | Red log | Green log | Result |\n|---|---|---|---|---|---|\n| `case` | `.harness/Fixture.fs:1` changes the value | `harness:fixture.case` | [red](0044-frozen-head-fixture/mutations/case.red.txt) | [green](0044-frozen-head-fixture/mutations/case.green.txt) | red |\n"
            writeFixtureFile tree "docs/evidence/0044-frozen-head-fixture/mutations/case.red.txt"
                (sprintf "commit: %s\ncommand: dotnet fsi build.fsx self-test\nmutation: .harness/Fixture.fs:1\n- let value = 2\n+ let value = 3\n\nFAIL fixture.case (detail)\nSELF-TEST: FAIL (1 cases)\n" baseCommit)
            writeFixtureFile tree "docs/evidence/0044-frozen-head-fixture/mutations/case.green.txt"
                (sprintf "commit: %s\ncommand: dotnet fsi build.fsx self-test\nrestored: .harness/Fixture.fs:1\n\nPASS fixture.case (detail)\nSELF-TEST: PASS (1 cases)\n" baseCommit)
            commitAll tree "chore: head" |> ignore
            withEvidenceBase (Some baseCommit) (fun () -> evidenceRulesAt tree)
        finally
            deleteTreeIfPresent tree

    let private squashHistory () : string list * string list =
        let tree = evidenceTempTree "squash"
        try
            writeFixtureFile tree "README.md" "fixture\n"
            initGitTree tree
            let baseCommit = commitAll tree "chore: base"
            writeFixtureFile tree ".harness/Fixture.fs" "let value = 1\n"
            let logCommit = commitAll tree "chore: branch log commit"
            writeFixtureFile tree ".harness/Fixture.fs" "let value = 2\n"
            writeFixtureFile tree "goals/0042-squash-goal.md" "# 0042\n\nStatus: Done\n"
            writeFixtureFile tree "docs/design.md"
                "# design\n\n| Goal | Title | Status | Prerequisite |\n|---|---|---|---|\n| [0042](../goals/0042-squash-goal.md) | Fixture | Done | none |\n"
            writeFixtureFile tree "docs/evidence/0042-squash-goal.md"
                "## Mutation proofs\n\n| Id | Mutation | Test | Red log | Green log | Result |\n|---|---|---|---|---|---|\n| `case` | `.harness/Fixture.fs:1` changes the value | `harness:fixture.case` | [red](0042-squash-goal/mutations/case.red.txt) | [green](0042-squash-goal/mutations/case.green.txt) | red |\n"
            writeFixtureFile tree "docs/evidence/0042-squash-goal/mutations/case.red.txt"
                (sprintf "commit: %s\ncommand: dotnet fsi build.fsx self-test\nmutation: .harness/Fixture.fs:1\n- let value = 1\n+ let value = 9\n\nFAIL fixture.case (detail)\nSELF-TEST: FAIL (1 cases)\n" logCommit)
            writeFixtureFile tree "docs/evidence/0042-squash-goal/mutations/case.green.txt"
                (sprintf "commit: %s\ncommand: dotnet fsi build.fsx self-test\nrestored: .harness/Fixture.fs:1\n\nPASS fixture.case (detail)\nSELF-TEST: PASS (1 cases)\n" logCommit)
            commitAll tree "chore: branch edit" |> ignore
            writeFixtureFile tree ".harness/evidence-frozen.txt" "0042-squash-goal\n"
            runGit tree [ "add"; "-A" ] |> ignore
            runGit tree [ "reset"; "--soft"; baseCommit ] |> ignore
            runGit tree [ "-c"; "user.name=fixture"; "-c"; "user.email=fixture@example.invalid"; "commit"; "-q"; "-m"; "feat: Goal 0042 squash goal (#9)" ] |> ignore
            let squashCommit = runGit tree [ "rev-parse"; "HEAD" ]
            let withSquash = withEvidenceBase (Some squashCommit) (fun () -> evidenceRulesAt tree)
            let withParent = withEvidenceBase (Some baseCommit) (fun () -> evidenceRulesAt tree)
            withSquash, withParent
        finally
            deleteTreeIfPresent tree

    let private bootstrapCase () : bool * string =
        let tree = evidenceTempTree "bootstrap"
        try
            writeFixtureFile tree "goals/0041-merged-goal.md" "# 0041\n\nStatus: Done\n"
            writeFixtureFile tree "goals/0042-unmerged-goal.md" "# 0042\n\nStatus: Done\n"
            writeFixtureFile tree "docs/design.md"
                "# design\n\n| Goal | Title | Status | Prerequisite |\n|---|---|---|---|\n| [0041](../goals/0041-merged-goal.md) | Merged | Done | none |\n| [0042](../goals/0042-unmerged-goal.md) | Unmerged | Done | none |\n"
            initGitTree tree
            let baseCommit = commitAll tree "feat: Goal 0041 merged goal (#8)"
            writeFixtureFile tree ".harness/evidence-frozen.txt" "0041-merged-goal\n0042-unmerged-goal\n"
            commitAll tree "docs: freeze list" |> ignore
            let baseInfo = withEvidenceBase (Some baseCommit) (fun () -> EvidenceLifecycle.resolveBase tree)
            let frozen, bootstrap = EvidenceLifecycle.frozenFor tree baseInfo
            let rules = withEvidenceBase (Some baseCommit) (fun () -> evidenceRulesAt tree)
            frozen = [ "0041-merged-goal" ] && bootstrap && rules.IsEmpty,
            sprintf "frozen=[%s] bootstrap=%b rules=[%s]" (String.concat ", " frozen) bootstrap (String.concat ", " rules)
        finally
            deleteTreeIfPresent tree

    let private evidenceExtraCases (root: string) : (string * bool * string) list =
        let staticRules caseName =
            withEvidenceBase None (fun () -> evidenceRulesAt (fixtureRoot root "evidence-guard" caseName))

        let testNameCase caseName =
            let rules = staticRules caseName
            caseName, List.contains "MUT.test-name" rules, formatRules rules

        let frozenRules = frozenAtHeadRules ()
        let squashSquash, squashParent = squashHistory ()
        let mergedRules = scanEvidenceFixture root "fail-lifecycle-merged-not-done" "feat: Goal 0042 x (#9)"
        let doneNoteRules = staticRules "fail-lifecycle-done-note"
        let missingRules = staticRules "fail-lifecycle-0001-missing"
        let bootstrapPassed, bootstrapDetail = bootstrapCase ()

        [ testNameCase "fail-test-name-no-args"
          testNameCase "fail-test-name-args-differ"
          testNameCase "fail-test-name-class-unconfirmed"
          ("evidence-guard.fail-frozen-at-head-only",
           List.contains "MUT.old-text" frozenRules && not (List.contains "MUT.commit-unknown" frozenRules),
           formatRules frozenRules)
          ("evidence-guard.squash-history",
           squashSquash.IsEmpty && List.contains "MUT.commit-unknown" squashParent,
           sprintf "squash=[%s] parent=[%s]" (formatRules squashSquash) (formatRules squashParent))
          ("evidence-guard.fail-lifecycle-merged-not-done",
           List.contains "MUT.lifecycle" mergedRules,
           formatRules mergedRules)
          ("evidence-guard.fail-lifecycle-done-note",
           List.contains "MUT.lifecycle" doneNoteRules,
           formatRules doneNoteRules)
          ("evidence-guard.fail-lifecycle-0001-missing",
           List.contains "MUT.lifecycle" missingRules,
           formatRules missingRules)
          ("evidence-guard.bootstrap", bootstrapPassed, bootstrapDetail) ]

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

            let evidenceCases = SelfTestEvidence.cases root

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
                let rules =
                    if guard = "evidence-guard" then
                        evidenceGuardCaseRules root caseName
                    else
                        GuardRegistry.scanTree (fixtureRoot root guard caseName) guard
                        |> List.map (fun finding -> finding.Rule)

                record (sprintf "%s.%s" guard caseName) (List.contains rule rules) (formatRules rules)

            for guard in GuardRegistry.names do
                if guard <> "loc-guard" && guard <> "naming-guard" then
                    let rules =
                        if guard = "evidence-guard" then
                            scanEvidenceFixture root "pass" "chore: evidence fixture"
                        else
                            GuardRegistry.scanTree (fixtureRoot root guard "pass") guard
                            |> List.map (fun finding -> finding.Rule)

                    let ownedPassCases =
                        if guard = "evidence-guard" then evidenceCases |> List.filter SelfTestEvidence.provesPass
                        else []
                    let errors =
                        ownedPassCases |> List.choose (fun (name, passed, detail) ->
                            if passed then None else Some(name + ": " + detail))
                    record (sprintf "%s.pass" guard) (rules.IsEmpty && errors.IsEmpty)
                        (String.concat "; " (formatRules rules :: errors))

            let binaries = Path.Combine(locTree, "dependency-binaries")
            Directory.CreateDirectory binaries |> ignore
            for filename, prohibited in
                [ "msalruntime.dll", true; "MSALRUNTIME_ARM64.DLL", true
                  "Microsoft.Identity.Client.dll", true; "Microsoft.IdentityModel.Tokens.dll", false ] do
                let path = Path.Combine(binaries, filename)
                File.WriteAllBytes(path, [| 0uy |])
                let findings = DependencyGuard.binaryFindings binaries
                record ("dependency-guard.binaries." + filename)
                    ((findings |> List.map (fun finding -> finding.Path)) = (if prohibited then [ filename ] else []))
                    (sprintf "%d findings" findings.Length)
                File.Delete path

            // Exactly the lines a GitHub runner prints: SGR colour plus a trailing cursor sequence.
            let coloured =
                [| "\u001b[m  total: 14"
                   "\u001b[31mfailed: 0\u001b[m"
                   "\u001b[?25h" |]

            let colouredTotals = DotNet.summaryTotals coloured
            record "dotnet.summary-ansi" (colouredTotals = Some(14, 0)) (sprintf "%A" colouredTotals)

            let plainTotals = DotNet.summaryTotals [| "  total: 21"; "failed: 1" |]
            record "dotnet.summary-plain" (plainTotals = Some(21, 1)) (sprintf "%A" plainTotals)

            // Half a summary must not be read as a total: the count check compares the pair.
            let partialTotals = DotNet.summaryTotals [| "\u001b[m  total: 14" |]
            record "dotnet.summary-incomplete" (partialTotals = None) (sprintf "%A" partialTotals)

            // Microsoft.Testing.Platform ships its own telemetry extension, so the CLI opt-out alone is not
            // enough for the harness's `dotnet test` child processes.
            let testingTelemetry =
                DotNet.environment
                |> List.exists (fun (name, value) ->
                    name = "TESTINGPLATFORM_TELEMETRY_OPTOUT" && value = Some "1")

            record "dotnet.telemetry-environment" testingTelemetry (sprintf "%A" DotNet.environment)

            for caseName, passed, detail in scannerCases root do
                record caseName passed detail

            for caseName, passed, detail in lexerCases () do
                record caseName passed detail

            for caseName, passed, detail in harnessCompileCases root do
                record caseName passed detail

            for caseName, passed, detail in benchCases root do
                record caseName passed detail

            for caseName, passed, detail in egressReportCases root do
                record caseName passed detail

            for caseName, passed, detail in evidenceExtraCases root do
                record caseName passed detail

            for caseName, passed, detail in evidenceCases do record caseName passed detail

            let lines = Repo.lineCount (Path.Combine(root, "build.fsx"))
            record "harness.dispatch-loc" (lines <= 30) (sprintf "build.fsx: %d lines (cap 30)" lines)
            List.ofSeq results
        finally
            if Directory.Exists locTree then
                Directory.Delete(locTree, recursive = true)
