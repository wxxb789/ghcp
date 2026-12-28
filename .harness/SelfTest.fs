namespace Ghcp.Harness

module SelfTest =

    open System
    open System.Diagnostics
    open System.Globalization
    open System.IO
    open System.Text.Json
    open System.Text.RegularExpressions
    open CSharpDeclarations

    type SelfTestResult =
        { Case: string
          Passed: bool
          NotRun: bool
          Rules: string list
          Ms: int64
          Detail: string }

        member this.Rule = this.Rules |> List.tryHead |> Option.defaultValue ""

    let status (result: SelfTestResult) : string =
        if result.NotRun then "not run"
        elif result.Passed then "PASS"
        else "FAIL"
    let private fixtureRoot (root: string) (guard: string) (case: string) : string =
        Path.Combine(root, ".harness", "fixtures", guard, case)

    let private formatRules (rules: string list) : string =
        if rules.IsEmpty then
            "0 findings"
        else
            String.Join(", ", rules |> List.distinct)
    let private scannerCases (root: string) : (string * Lazy<bool * string>) list =
        [ ("scanner.fixtures", lazy (
              let directory = fixtureRoot root "scanner" ""
              let mismatches = ResizeArray<string>()
              let mutable files = 0
              for file in Directory.EnumerateFiles(directory, "*.cs") |> Seq.sortBy Path.GetFileName do
                  files <- files + 1
                  let expected = File.ReadAllLines(Path.ChangeExtension(file, ".expected")) |> List.ofArray
                  let actual = CSharpDeclarations.scanFile file |> describe

                  if actual <> expected then
                      mismatches.Add(Path.GetFileName file)

              files >= 9 && mismatches.Count = 0,
              sprintf "%d fixture files, %d mismatch(es): %s" files mismatches.Count (String.Join(", ", mismatches)))) ]

    let private harnessCompileCases (root: string) : (string * Lazy<bool * string>) list =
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

        let pinned = lazy (version pass)
        let selected = lazy (version mismatch)
        let pin = lazy (HarnessCompile.pinVersion root)

        let facts: HarnessCompile.SdkFacts =
            { Pin = Some "10.0.405"
              Ci = false
              SelectedVersion = Some "11.0.101"
              SelectedPack = Some "10.0.16"
              PackPresent = true
              PinnedInstalled = false
              PinnedPack = None }

        let judge (label: string) (input: HarnessCompile.SdkFacts) (expected: string) =
            label, lazy (
                let detail =
                    match HarnessCompile.precheck input with
                    | HarnessCompile.Blocked(blocked, _) -> blocked
                    | HarnessCompile.Ready ready -> ready
                detail.Contains(expected, StringComparison.Ordinal), detail)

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

        precheckCases
        @ [ "harness-compile.refpack-parse", lazy (pinned.Value = Some "10.0.16", sprintf "pass props -> %A" pinned.Value)
            "harness-compile.refpack-mismatch", lazy (
                pinned.Value <> selected.Value && selected.Value = Some "10.0.15",
                sprintf "pass %A vs mismatch %A" pinned.Value selected.Value)
            "harness-compile.refpack-download", lazy (
                let clean, restored = downloads pass, downloads download
                clean = [] && restored = [ "Microsoft.NETCore.App.Ref" ], sprintf "pass %A vs download %A" clean restored)
            "harness-compile.pin-format", lazy (
                pin.Value = Some((File.ReadAllText(HarnessCompile.pinPath root)).Trim()), sprintf "pin %A" pin.Value)
            "harness-compile.refpack-download-verdict", lazy (
                let downloadFailure = HarnessCompile.refPackDownloadFailure [ "Microsoft.NETCore.App.Ref" ]
                let downloadVerdict =
                    match downloadFailure with
                    | Some detail ->
                      String.Equals(
                          detail,
                          "the restore downloaded a targeting pack (Microsoft.NETCore.App.Ref)",
                          StringComparison.Ordinal)
                    | None -> false
                downloadVerdict && HarnessCompile.refPackDownloadFailure [] = None, sprintf "fixture download -> %A" downloadFailure)
            "harness-compile.manifest-drift", lazy (
                let drift (directory: string) =
                    HarnessCompile.manifestDrift
                        (File.ReadAllText(Path.Combine(directory, "all.fsx")))
                        (File.ReadAllText(Path.Combine(directory, "harness.fsproj")))
                let mismatch = drift manifest
                (drift pass).IsEmpty && not mismatch.IsEmpty, sprintf "%d drift line(s) in the mismatch fixture" mismatch.Length) ]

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

    let private benchCases (root: string) : (string * Lazy<bool * string>) list =
        let directory = Path.Combine(root, "bench", "fixtures", "compare")

        let compare (before: string) (after: string) =
            BenchCompare.run (Path.Combine(directory, before)) (Path.Combine(directory, after))

        let lastLine (lines: string list) = if lines.IsEmpty then "" else List.last lines

        let regression = lazy (compare "before-regression.json" "after-regression.json")
        let stable = lazy (compare "before-stable.json" "after-stable.json")
        let zeroGc = lazy (compare "before-zero-gc.json" "after-zero-gc.json")
        let overlap = lazy (compare "before-overlap.json" "after-overlap.json")

        let golden (label: string) (pair: string) (outcome: Lazy<BenchCompare.CompareOutcome>) =
            label, lazy (goldenCase directory pair outcome.Value)

        let p50Line (outcome: BenchCompare.CompareOutcome) =
            outcome.Lines
            |> List.tryFind (fun line -> line.Contains("p50:", StringComparison.Ordinal))
            |> Option.defaultValue ""

        let rows = lazy (
            Directory.EnumerateFiles(Path.Combine(root, "bench", "results"), "*.json")
            |> Seq.sortBy Path.GetFileName
            |> Seq.map (fun path -> Path.GetFileName path, File.ReadAllText path)
            |> List.ofSeq)

        let oversizedResult = lazy (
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
                    Directory.Delete(directory, recursive = true))

        [ "bench.compare-regression", lazy (
              let outcome = regression.Value
              let p50 = p50Line outcome
              outcome.Regression
              && lastLine outcome.Lines = "compare: regression"
              && (match ciBounds p50 with
                  | Some(_, beforeUpper, afterLower, _) -> beforeUpper < afterLower
                  | None -> false), p50)
          "bench.compare-stable", lazy (
              let outcome = stable.Value
              let last = lastLine outcome.Lines
              not outcome.Regression && last = "compare: no regression", last)
          "bench.compare-overlap", lazy (
              let outcome = overlap.Value
              let p50 = p50Line outcome
              not outcome.Regression
              && lastLine outcome.Lines = "compare: no regression"
              && p50.Contains("before 6.00 us, after 18.00 us, delta +12.00 us, threshold 5.00 us", StringComparison.Ordinal)
              && (match ciBounds p50 with
                  | Some(_, beforeUpper, afterLower, _) -> beforeUpper >= afterLower
                  | None -> false), p50)
          "bench.compare-zero-gc", lazy (
              let lines = zeroGc.Value.Lines
              (lines |> List.exists (fun line -> line = "p50 ratio >= 16.00x (floor-limited)"))
              && (lines |> List.exists (fun line -> line = "0 GCs in 20000 requests; ratio >= 40.00x (floor-limited)")),
              lines |> List.tryFind (fun line -> line.Contains("GC", StringComparison.Ordinal)) |> Option.defaultValue "(no GC line)")
          golden "bench.compare-golden-regression" "regression" regression
          golden "bench.compare-golden-stable" "stable" stable
          golden "bench.compare-golden-zero-gc" "zero-gc" zeroGc
          golden "bench.compare-golden-overlap" "overlap" overlap
          "bench.report-deterministic", lazy (
              let rendered = BenchReport.render rows.Value
              rendered = BenchReport.render rows.Value && rendered.Contains("bench/results/", StringComparison.Ordinal),
              sprintf "%d rows, %d chars" rows.Value.Length rendered.Length)
          "bench.known-deltas", lazy (
              match BenchEquivalence.loadEntries root, BenchEquivalence.loadParityRows root with
              | Ok entries, Ok parity ->
                  let clean = BenchEquivalence.validate entries parity
                  let missing = entries |> List.filter (fun entry -> entry.Id <> "chat-token-field")
                  let missingErrors = BenchEquivalence.validate missing parity
                  let wrongKind =
                      entries
                      |> List.map (fun entry ->
                          if entry.Id = "runtime-error-message" then { entry with Kind = BenchEquivalence.Exclude } else entry)
                  let kindErrors = BenchEquivalence.validate wrongKind parity
                  let duplicate =
                      entries @ [ (List.head entries) ]
                  let duplicateErrors = BenchEquivalence.validate duplicate parity
                  (clean.IsEmpty
                   && not missingErrors.IsEmpty
                   && not kindErrors.IsEmpty
                   && not duplicateErrors.IsEmpty
                   && entries.Length = 42),
                  sprintf
                      "entries=%d clean=%d missing=%d wrong-kind=%d duplicate=%d"
                      entries.Length
                      clean.Length
                      missingErrors.Length
                      kindErrors.Length
                      duplicateErrors.Length
              | Error message, _
              | _, Error message -> false, message)
          "bench.gc-trace", lazy (
              let text =
                  "[1234] 52 ms: Scavenge 5.5 (7.6) -> 5.0 (7.9) MB, pooled: 0.0 MB, 1.13 / 0.00 ms, unavailable\n"
                  + "[1234] 77 ms: Mark-Compact 10.1 (12.3) -> 8.4 (10.0) MB, pooled: 0.2 MB, 4.25 / 0.00 ms\n"
                  + "noise line\n"
                  + "[1234] 90 ms: Minor Mark-Sweep 9.0 (10.0) -> 8.0 (9.0) MB, pooled: 0.0 MB, 0.50 / 0.00 ms\n"
              let count, pause = BenchProcesses.parseTraceGcText text
              (count = 3 && Math.Abs(pause - 5.88) < 0.0001), sprintf "count=%d pause=%.2f" count pause)
          "bench.isolation-path", lazy (
              let directory = Path.Combine(Path.GetTempPath(), "ghcp-isolation-" + Guid.NewGuid().ToString("N"))
              let good = Path.Combine(directory, "good")
              let bad = Path.Combine(directory, "bad")
              Directory.CreateDirectory good |> ignore
              Directory.CreateDirectory bad |> ignore
              try
                  File.WriteAllText(Path.Combine(bad, "code"), "")
                  let raw = good + string Path.PathSeparator + bad + string Path.PathSeparator + good
                  let cleaned, removed = BenchProcesses.sanitizePath raw
                  let containsBad = BenchJson.containsOrdinal cleaned bad
                  let containsGood = BenchJson.containsOrdinal cleaned good
                  (removed = 1 && not containsBad && containsGood), sprintf "removed=%d good=%b bad=%b" removed containsGood containsBad
              finally
                  if Directory.Exists directory then Directory.Delete(directory, recursive = true))
          "bench.report-v2-deterministic", lazy (
              let macroJson =
                  """{"schema_version":2,"kind":"macro","source":{"commit":"abc123","dirty":false},"scenario":"S1","concurrency":1,"duration_seconds":1,"repetitions":1,"runtime_identifier":"win-x64","machine":"quiet-host","os":"Windows","logical_cores":8,"dotnet_version":"10.0","fingerprint":"fp","floor_us":3.0,"targets":{"direct":{"repetitions":[[1.0]],"measured_requests":1,"errors":0,"latency_us":{"p50":1.0,"p99":1.0},"requests_per_second":100.0,"cpu":{"cpu_ms":0.0,"requests_per_cpu_second":0.0},"rss":{"idle_bytes":1,"final_bytes":2}},"ghcp":{"repetitions":[[2.0]],"measured_requests":1,"errors":0,"latency_us":{"p50":2.0,"p99":2.0},"requests_per_second":100.0,"gc":{"count":0,"requests":1,"pause_ms":0.0,"pause_ms_per_100k_requests":0.0,"allocated_bytes_per_request":10.0}},"node":{"status":"n/a","reason":"bun not installed"}},"comparisons":{"ghcp":{"p50":{"estimate":1.0,"lower":0.5,"upper":1.5},"p99":{"estimate":1.0,"lower":0.5,"upper":1.5},"ratio_p50":{"estimate":10.0,"lower":5.0,"upper":15.0},"ratio_p99":{"estimate":10.0,"lower":5.0,"upper":15.0}},"node":{"ratio_p50":{"estimate":10.0,"lower":5.0,"upper":15.0}}},"gc":{"count":0,"requests":1}}"""
              let coldJson =
                  """{"schema_version":2,"kind":"cold-start","source":{"commit":"abc123","dirty":false},"scenario":"S1","runs":2,"runtime_identifier":"win-x64","machine":"quiet-host","os":"Windows","logical_cores":8,"dotnet_version":"10.0","fingerprint":"fp","targets":{"ghcp":{"runs":2,"errors":0,"samples_ms":[10.0,12.0],"p50_ms":11.0,"p95_ms":12.0,"min_ms":10.0,"max_ms":12.0},"node":{"status":"n/a","reason":"x"}}}"""
              let sizeJson =
                  """{"schema_version":2,"kind":"size","source":{"commit":"abc123","dirty":false},"runtime_identifier":"win-x64","machine":"quiet-host","os":"Windows","logical_cores":8,"dotnet_version":"10.0","fingerprint":"fp","ghcp":{"single_file_bytes":1000},"ghc_proxy":{"package_bytes":2000,"node_executable_bytes":500,"with_node_bytes":2500,"bun_executable_bytes":null,"bun_status":"n/a"},"ratios":{"package_over_ghcp":2.0}}"""
              let documents = [ "macro.json", macroJson; "cold.json", coldJson; "size.json", sizeJson ]
              let rendered = BenchReport.render documents
              let again = BenchReport.render documents
              let checks =
                  [ rendered = again
                    BenchJson.containsOrdinal rendered "## Measured vs predicted"
                    BenchJson.containsOrdinal rendered "M1 overhead"
                    BenchJson.containsOrdinal rendered "M7 binary"
                    BenchJson.containsOrdinal rendered "ratio p50 10.00x"
                    not (BenchJson.containsOrdinal rendered (Path.GetTempPath())) ]
              (checks |> List.forall id),
              sprintf "%d chars deterministic=%b checks=%A" rendered.Length (rendered = again) checks)
          "bench.ratio-interval", lazy (
              let direct = [| [| 1.0; 2.0; 3.0 |] |]
              let ghcp = [| [| 3.0; 4.0; 5.0 |] |]
              let node = [| [| 11.0; 12.0; 13.0 |] |]
              let interval = (BenchStatistics.ratioIntervals [| 0.5 |] 200 20260102 direct ghcp node)[0]
              (Math.Abs(interval.Estimate - 5.0) < 0.001
               && interval.Lower > 0.0
               && interval.Upper >= interval.Lower
               && interval.Lower <= interval.Estimate + 0.001
               && interval.Estimate <= interval.Upper + 0.001),
              sprintf "estimate=%.3f lower=%.3f upper=%.3f" interval.Estimate interval.Lower interval.Upper)
          "bench.load-result-file", oversizedResult ] @ SelfTestBench.extraCases root

    /// Each canned report must be rejected: missing, self-check failed, a violation, a pending connect,
    /// and two reports for one process.
    let private egressReportCases (root: string) : (string * Lazy<bool * string>) list =
        let directory = fixtureRoot root "egress-guard" "report"

        let rejects (caseName: string) (fixture: string) =
            caseName, lazy (
                match TestEgress.evaluateDirectory (Path.Combine(directory, fixture)) with
                | Error message -> true, message
                | Ok summary -> false, sprintf "accepted report %s" summary.File)

        [ rejects "egress-report.missing" "missing"
          rejects "egress-report.self-check-failed" "self-check-failed"
          rejects "egress-report.one-violation" "one-violation"
          rejects "egress-report.one-pending" "one-pending"
          rejects "egress-report.two-reports" "two-reports"
          "test-egress.report-fields", lazy (
              match TestEgress.evaluateDirectory (Path.Combine(directory, "fields")) with
              | Ok summary ->
                  let seals = summary.SealViolations |> List.map (fun value -> value.Test, value.Address, value.Completed)
                  summary.Blind
                  && seals = [ ("Ghcp.CodecTests.ExampleTests.Case", "192.0.2.1:9", true) ]
                  && summary.Printed = [ "EGRESS one" ]
                  && summary.Connects = 2,
                  sprintf "blind=%b seals=%A printed=%A connects=%d" summary.Blind seals summary.Printed summary.Connects
              | Error message -> false, message) ]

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
        writeFixtureFile root ".harness/evidence-legacy.json" "{\"schema\":1,\"entries\":[]}\n"
        runGit root [ "init"; "-q"; "-b"; "main" ] |> ignore

    let private initTempGitTree (root: string) (environment: (string * string option) list) =
        let timeout = Some(TimeSpan.FromMinutes 3.0)
        Proc.runCapture root environment timeout "git" [ "init"; "-q"; "-b"; "main" ] |> Proc.requireSuccess "git init (temporary fixture)"
        Proc.runCapture root environment timeout "git" [ "add"; "-A" ] |> Proc.requireSuccess "git add (temporary fixture)"

    let private commitAll (root: string) (subject: string) : string =
        runGit root [ "add"; "-A" ] |> ignore
        runGit root [ "-c"; "user.name=fixture"; "-c"; "user.email=fixture@example.invalid"; "commit"; "-q"; "-m"; subject ] |> ignore
        runGit root [ "rev-parse"; "HEAD" ]

    let private withEvidenceBase (value: string option) (action: unit -> 'a) : 'a =
        let previous = Environment.GetEnvironmentVariable "GHCP_EVIDENCE_BASE"
        let previousMutation = Environment.GetEnvironmentVariable "GHCP_MUTATION_EVIDENCE_BASE"
        Environment.SetEnvironmentVariable("GHCP_MUTATION_EVIDENCE_BASE", null)

        match value with
        | Some text -> Environment.SetEnvironmentVariable("GHCP_EVIDENCE_BASE", text)
        | None -> Environment.SetEnvironmentVariable("GHCP_EVIDENCE_BASE", null)

        try action()
        finally
            match previous with
            | null -> Environment.SetEnvironmentVariable("GHCP_EVIDENCE_BASE", null)
            | text -> Environment.SetEnvironmentVariable("GHCP_EVIDENCE_BASE", text)
            match previousMutation with
            | null -> Environment.SetEnvironmentVariable("GHCP_MUTATION_EVIDENCE_BASE", null)
            | text -> Environment.SetEnvironmentVariable("GHCP_MUTATION_EVIDENCE_BASE", text)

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
            let descriptorPath = Path.Combine(tree, "docs", "evidence", "fail-old-text", "mutations", "old.json")
            let descriptorText = File.ReadAllText descriptorPath
            File.Delete descriptorPath
            let sourceCommit = commitAll tree "chore: source"
            File.WriteAllText(descriptorPath, descriptorText.Replace("PLACEHOLDER_COMMIT", sourceCommit))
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
        | "fail-size" ->
            let tree = evidenceTempTree "fixture-size"
            try
                copyDirectory (fixtureRoot root "evidence-guard" caseName) tree
                writeFixtureFile tree "docs/evidence/fail-size/mutations/case.red.json"
                    ("{\"schema\":1,\"cases\":[{\"name\":\"fixture.case\",\"passed\":false,\"rule\":\"\",\"rules\":[],\"detail\":\""
                     + String.replicate 300000 "x"
                     + "\"}]}")
                withEvidenceBase None (fun () -> evidenceRulesAt tree)
            finally
                deleteTreeIfPresent tree
        | _ ->
            withEvidenceBase None (fun () -> evidenceRulesAt (fixtureRoot root "evidence-guard" caseName))

    let private frozenAtHeadRules () : string list =
        let tree = evidenceTempTree "frozen-head"
        try
            writeFixtureFile tree ".harness/Fixture.fs" "let value = 1\n"
            writeFixtureFile tree ".harness/evidence-frozen.txt" ""
            writeFixtureFile tree "goals/0044-frozen-head-fixture.md" "# 0044\n\nStatus: Done\n"
            writeFixtureFile tree "docs/design.md"
                "# design\n\n| Goal | Title | Status | Prerequisite |\n|---|---|---|---|\n| [0044](../goals/0044-frozen-head-fixture.md) | Fixture | Done | none |\n"
            initGitTree tree
            let baseCommit = commitAll tree "chore: base"
            writeFixtureFile tree ".harness/evidence-frozen.txt" "0044-frozen-head-fixture\n"
            writeFixtureFile tree "docs/evidence/0044-frozen-head-fixture.md"
                "## Mutation proofs\n\n| Id | Mutation | Test | Red log | Green log | Result |\n|---|---|---|---|---|---|\n| `case` | `.harness/Fixture.fs:1` changes the value | `harness:fixture.case` | [red](0044-frozen-head-fixture/mutations/case.red.json) | [green](0044-frozen-head-fixture/mutations/case.green.json) | red |\n"
            writeFixtureFile tree "docs/evidence/0044-frozen-head-fixture/mutations/case.json"
                (sprintf "{\n  \"schema\": 2,\n  \"commit\": \"%s\",\n  \"command\": \"dotnet fsi build.fsx self-test\",\n  \"mutation\": {\"path\": \".harness/Fixture.fs\", \"line\": 1, \"old\": \"let value = 2\", \"new\": \"let value = 3\"},\n  \"restored\": {\"path\": \".harness/Fixture.fs\", \"line\": 1}\n}\n" baseCommit)
            writeFixtureFile tree "docs/evidence/0044-frozen-head-fixture/mutations/case.red.json"
                "{\"schema\":1,\"cases\":[{\"name\":\"fixture.case\",\"passed\":false,\"rule\":\"\",\"rules\":[],\"detail\":\"detail\"}]}\n"
            writeFixtureFile tree "docs/evidence/0044-frozen-head-fixture/mutations/case.green.json"
                "{\"schema\":1,\"cases\":[{\"name\":\"fixture.case\",\"passed\":true,\"rule\":\"\",\"rules\":[],\"detail\":\"\"}]}\n"
            commitAll tree "chore: head" |> ignore
            withEvidenceBase (Some baseCommit) (fun () -> evidenceRulesAt tree)
        finally
            deleteTreeIfPresent tree

    let private squashHistory () : string list * string list =
        // A frozen goal keeps v1 logs; the same squashed history read at its parent makes the goal
        // non-frozen, so its v2 descriptor is checked against the branch log commit that the squash replaced.
        let scan (v2: bool) (squashBase: bool) =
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
                let extension = if v2 then "json" else "txt"
                writeFixtureFile tree "docs/evidence/0042-squash-goal.md"
                    (sprintf "## Mutation proofs\n\n| Id | Mutation | Test | Red log | Green log | Result |\n|---|---|---|---|---|---|\n| `case` | `.harness/Fixture.fs:1` changes the value | `harness:fixture.case` | [red](0042-squash-goal/mutations/case.red.%s) | [green](0042-squash-goal/mutations/case.green.%s) | red |\n" extension extension)
                let redRelative = "docs/evidence/0042-squash-goal/mutations/case.red." + extension
                let greenRelative = "docs/evidence/0042-squash-goal/mutations/case.green." + extension
                if v2 then
                    writeFixtureFile tree "docs/evidence/0042-squash-goal/mutations/case.json"
                        (sprintf "{\n  \"schema\": 2,\n  \"commit\": \"%s\",\n  \"command\": \"dotnet fsi build.fsx self-test\",\n  \"mutation\": {\"path\": \".harness/Fixture.fs\", \"line\": 1, \"old\": \"let value = 1\", \"new\": \"let value = 9\"},\n  \"restored\": {\"path\": \".harness/Fixture.fs\", \"line\": 1}\n}\n" logCommit)
                    writeFixtureFile tree redRelative
                        "{\"schema\":1,\"cases\":[{\"name\":\"fixture.case\",\"passed\":false,\"rule\":\"\",\"rules\":[],\"detail\":\"expected\"}]}\n"
                    writeFixtureFile tree greenRelative
                        "{\"schema\":1,\"cases\":[{\"name\":\"fixture.case\",\"passed\":true,\"rule\":\"\",\"rules\":[],\"detail\":\"\"}]}\n"
                else
                    writeFixtureFile tree redRelative
                        (sprintf "commit: %s\ncommand: dotnet fsi build.fsx self-test\nmutation: .harness/Fixture.fs:1\n- let value = 1\n+ let value = 9\nFAIL fixture.case\nSELF-TEST: FAIL\n" logCommit)
                    writeFixtureFile tree greenRelative
                        (sprintf "commit: %s\ncommand: dotnet fsi build.fsx self-test\nrestored: .harness/Fixture.fs:1\nPASS fixture.case\nSELF-TEST: PASS\n" logCommit)
                    let redHash = EvidenceResults.fileSha256 (Path.Combine(tree, redRelative)) |> Option.defaultValue ""
                    let greenHash = EvidenceResults.fileSha256 (Path.Combine(tree, greenRelative)) |> Option.defaultValue ""
                    writeFixtureFile tree "docs/evidence/v1-manifest.json"
                        (sprintf "{\n  \"schema\": 1,\n  \"files\": {\n    \"%s\": \"%s\",\n    \"%s\": \"%s\"\n  }\n}\n" redRelative redHash greenRelative greenHash)
                commitAll tree "chore: branch edit" |> ignore
                writeFixtureFile tree ".harness/evidence-frozen.txt" "0042-squash-goal\n"
                runGit tree [ "add"; "-A" ] |> ignore
                runGit tree [ "reset"; "--soft"; baseCommit ] |> ignore
                runGit tree [ "-c"; "user.name=fixture"; "-c"; "user.email=fixture@example.invalid"; "commit"; "-q"; "-m"; "feat: Goal 0042 squash goal (#9)" ] |> ignore
                let squashCommit = runGit tree [ "rev-parse"; "HEAD" ]
                let evidenceBase = if squashBase then squashCommit else baseCommit
                withEvidenceBase (Some evidenceBase) (fun () -> evidenceRulesAt tree)
            finally
                deleteTreeIfPresent tree

        scan false true, scan true false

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

    let private evidenceExtraCases (root: string) =
        let staticRules caseName =
            withEvidenceBase None (fun () -> evidenceRulesAt (fixtureRoot root "evidence-guard" caseName))

        let testNameCase caseName =
            caseName, [ "MUT.test-name" ], lazy (
                let rules = staticRules caseName
                List.contains "MUT.test-name" rules, formatRules rules)

        let lifecycle name rule readRules =
            name, [ rule ], lazy (
                let rules = readRules ()
                List.contains rule rules, formatRules rules)

        [ testNameCase "fail-test-name-no-args"
          testNameCase "fail-test-name-args-differ"
          testNameCase "fail-test-name-class-unconfirmed"
          "evidence-guard.fail-frozen-at-head-only", [ "MUT.old-text" ], lazy (
              let rules = frozenAtHeadRules ()
              List.contains "MUT.old-text" rules && not (List.contains "MUT.commit-unknown" rules), formatRules rules)
          "evidence-guard.squash-history", [ "MUT.commit-unknown" ], lazy (
              let squash, parent = squashHistory ()
              squash.IsEmpty && List.contains "MUT.commit-unknown" parent,
              sprintf "squash=[%s] parent=[%s]" (formatRules squash) (formatRules parent))
          lifecycle "evidence-guard.fail-lifecycle-merged-not-done" "MUT.lifecycle" (fun () ->
              scanEvidenceFixture root "fail-lifecycle-merged-not-done" "feat: Goal 0042 x (#9)")
          lifecycle "evidence-guard.fail-lifecycle-done-note" "MUT.lifecycle" (fun () -> staticRules "fail-lifecycle-done-note")
          lifecycle "evidence-guard.fail-lifecycle-0001-missing" "MUT.lifecycle" (fun () -> staticRules "fail-lifecycle-0001-missing")
          "evidence-guard.bootstrap", [], lazy (bootstrapCase ())
          "evidence-guard.goal-status", [ "MUT.lifecycle" ], lazy (
              let tree = evidenceTempTree "status"
              let stem = "0041-status"
              let goal = "goals/0041-status.md"
              try
                  let check text tableStatus frozen =
                      writeFixtureFile tree goal text
                      let entries =
                          match EvidenceResults.readMarkdown tree [ goal ] with
                          | Ok files -> EvidenceLifecycle.goalEntriesFrom files [ goal ]
                          | Error _ -> []
                      let findings = EvidenceLifecycle.lifecycleFindings tree [ (stem, tableStatus, 1) ] entries frozen []
                      findings |> List.map _.Rule
                  let doneWithSpaces = check "# Status\n\nStatus:  Done\n" "Done" [ stem ]
                  let unknown = check "# Status\n\nStatus: Finished\n" "Ready" []
                  let missing = check "# Status\n\nPriority: high\n" "Ready" []
                  doneWithSpaces.IsEmpty && unknown = [ "MUT.lifecycle" ] && missing = [ "MUT.lifecycle" ],
                  sprintf "Done=%A, unknown=%A, missing=%A" doneWithSpaces unknown missing
              finally
                  deleteTreeIfPresent tree) ]

    let private locCapName = "loc.cap"

    let private catalog =
        locCapName
        :: (SelfTestMore.primitiveCaseNames
            @ SelfTestScrape.primitiveCaseNames
            @ SelfTestSecurity.primitiveCaseNames
            @ SelfTestCli.caseNames
            @ SelfTestEvidence.primitiveCaseNames
            @ SelfTestCorpus.caseNames)

    let configureCatalog () = AnalyzerHost.setSelfTestCases catalog

    let private primaryCases root (locTree: Lazy<string>) evidenceCases =
        let locRules caseName =
            LocGuard.scan (Path.Combine(locTree.Value, caseName)) |> List.map _.Rule

        let namingRules caseName =
            NamingGuard.scan (fixtureRoot root "naming" caseName) |> List.map _.Rule

        let inspect name scan expected =
            name, Option.toList expected, lazy (
                let rules = scan ()
                let passed = match expected with Some rule -> List.contains rule rules | None -> rules.IsEmpty
                passed, formatRules rules)

        let location name fixture expected = inspect name (fun () -> locRules fixture) expected
        let naming name fixture expected = inspect ("naming." + name) (fun () -> namingRules fixture) expected

        [ yield location "loc.pass" "pass" None
          yield location locCapName "fail-cap" (Some "LOC.cap")
          yield location "loc.ratchet-grow" "fail-ratchet" (Some "LOC.ratchet-grow")
          yield naming "pass" "pass" None
          yield naming "duplicate-type" "fail-duplicate" (Some "R2.duplicate-type")
          yield naming "banned-suffix" "fail-suffix" (Some "R3.banned-suffix")
          yield naming "banned-folder" "fail-folder" (Some "R4.banned-folder")
          yield naming "file-type-mismatch" "fail-file-type" (Some "R1.file-type-mismatch")
          yield naming "top-level-statements" "fail-top-level" (Some "R1.top-level-statements")
          yield naming "test-class-name" "fail-test-class-name" (Some "R7.test-class-name")
          yield naming "fixture-mirror" "fail-fixture-mirror" (Some "R7.fixture-mirror")
          for guard, caseName, rule in
              SelfTestGuardCases.expectations @ SelfTestTrust.trustExpectations
              @ [ ("deprecated-field-guard", "fail-fixture", "DEPRECATED.listed-field") ] do
              let scan () =
                  if guard = "evidence-guard" then evidenceGuardCaseRules root caseName
                  else GuardRegistry.scanTree (fixtureRoot root guard caseName) guard |> List.map _.Rule
              yield inspect (sprintf "%s.%s" guard caseName) scan (Some rule)
          for guard in GuardRegistry.fixtureNames do
              if guard <> "loc-guard" && guard <> "naming-guard" then
                  yield guard + ".pass", [], lazy (
                      let findings =
                          if guard = "evidence-guard" then scanEvidenceFixture root "pass" "chore: evidence fixture"
                          else GuardRegistry.scanTree (fixtureRoot root guard "pass") guard |> List.map GuardRegistry.format
                      let errors =
                          [ if guard = "evidence-guard" then
                                for name, _, (check: Lazy<bool * string>) in evidenceCases do
                                    if SelfTestEvidence.provesPass name then
                                        let passed, detail = check.Value
                                        if not passed then yield name + ": " + detail ]
                      findings.IsEmpty && errors.IsEmpty, String.concat "; " (formatRules findings :: errors)) ]

    let private binaryCases root =
        [ for filename, prohibited in
              [ "msalruntime.dll", true; "MSALRUNTIME_ARM64.DLL", true
                "MSALRuntime.dll", true; "MsalRuntime.dll", true
                "Microsoft.Identity.Client.dll", true; "Microsoft.IdentityModel.Tokens.dll", false ] do
              let rules = if prohibited then [ "DEPEND.prohibited-binary" ] else []
              yield "dependency-guard.binaries." + filename, rules, lazy (
                  let directory = Directory.CreateTempSubdirectory("ghcp-selftest-binaries-")
                  try
                      File.WriteAllBytes(Path.Combine(directory.FullName, filename), [| 0uy |])
                      let findings = DependencyGuard.binaryFindings root directory.FullName
                      List.map (fun (finding: DependencyGuard.Finding) -> finding.Rule, finding.Path) findings = (rules |> List.map (fun rule -> rule, filename)),
                      sprintf "%d findings" findings.Length
                  finally
                      directory.Delete(true)) ]

    let private verdictCases root =
        [ "smoke.failed-case-detail", lazy (
              let detail = SmokeSupport.failedCaseDetail [ { Name = "ok"; Passed = true; Detail = "fine" }; { Name = "bad"; Passed = false; Detail = "boom" } ]
              detail = "bad (boom)", detail)
          "dotnet.telemetry-environment", lazy (
              List.contains ("TESTINGPLATFORM_TELEMETRY_OPTOUT", Some "1") DotNet.environment, sprintf "%A" DotNet.environment)
          "harness.dispatch-loc", lazy (
              let lines = Repo.lineCount (Path.Combine(root, "build.fsx"))
              lines <= 30, sprintf "build.fsx: %d lines (cap 30)" lines) ]

    let private runCases root splitList (filter: string option) (filterPrefix: string option) includeProductProcesses priorScrapeScan =
        configureCatalog ()
        let locTree = lazy (LocGuard.createSelfTestFixtures ())
        let evidenceCases = SelfTestEvidence.cases root
        let withoutRules cases = cases |> List.map (fun (name, check) -> name, [], check)
        let bannedCases, cleanBannedFixture = SelfTestBanned.cases root
        try
            let evidencePrimaryNames =
                "evidence-guard.pass" ::
                [ for guard, caseName, _ in SelfTestGuardCases.expectations do
                      if guard = "evidence-guard" then yield guard + "." + caseName ]
            let groups =
                [ yield! primaryCases root locTree evidenceCases |> List.chunkBySize 16 |> List.map (fun cases -> false, cases)
                  yield false, binaryCases root @ withoutRules (verdictCases root @ scannerCases root @ SelfTestTrust.lexerCases ()
                      @ harnessCompileCases root @ benchCases root @ egressReportCases root)
                  yield true, SelfTestEvidence.trackedDependencyCases locTree @ NativeInteropGuardCases.cases root locTree
                  yield false, withoutRules SelfTestBench.cases
                  yield false, withoutRules (SelfTestDeprecated.cases initTempGitTree root)
                  yield false, withoutRules (SelfTestTrx.cases () |> List.map (fun (name, passed, detail) -> name, lazy (passed, detail)))
                  yield false, withoutRules (TrxCounters.proofs locTree.Value |> List.map (fun (name, passed, detail) -> name, lazy (passed, detail)))
                  yield true, withoutRules (SourceLiteralGuard.selfTests root)
                  yield false, withoutRules [
                      "evidence-clauses.path-outside", lazy (let _, passed, detail = EvidenceClauses.pathProof () in passed, detail)
                      "evidence-clauses.regenerate", lazy (let _, passed, detail = EvidenceClauses.regenerateProof () in passed, detail)
                      "evidence-clauses.self-test-origin", lazy (let _, passed, detail = EvidenceClauses.selfTestOriginProof () in passed, detail)
                      "evidence-clauses.self-test-digest", lazy (let _, passed, detail = EvidenceClauses.selfTestDigestProof () in passed, detail)
                      "evidence-clauses.trx-provenance", lazy (let _, passed, detail = EvidenceClauses.reportMatrixProof () in passed, detail)
                      "evidence-clauses.receipt", lazy (let _, passed, detail = EvidenceClauses.receiptProof () in passed, detail) ]
                  yield true, evidenceExtraCases root
                  yield false, withoutRules (SelfTestCorpus.cases root)
                  yield false, SelfTestMore.cases root
                  yield false, SelfTestScrape.cases root priorScrapeScan
                  yield false, SelfTestHost.cases root
                  yield false, SelfTestSecurity.cases root
                  yield false, withoutRules (SelfTestParsersOnly.cases root)
                  yield false, bannedCases
                  yield false, withoutRules (SelfTestCli.cases root includeProductProcesses splitList)
                  yield false, withoutRules [ ("ui-contract.drift", lazy (UiContract.driftCase root)) ]
                  yield true, evidenceCases ]
            if filter.IsNone then
                let counts = groups |> List.collect snd |> List.countBy (fun (name, _, _) -> name) |> Map.ofList
                let required = if includeProductProcesses then catalog else List.except SelfTestCli.productCaseNames catalog
                let invalid = required |> List.filter (fun name -> counts.TryFind name <> Some 1)
                if not invalid.IsEmpty then
                    failwithf "self-test cases required by the primitive catalog must be registered exactly once: %A" invalid

            let execute (index, (name, rules, check: Lazy<bool * string>)) =
                let watch = Stopwatch.StartNew()
                let passed, detail = check.Value
                let notRun = detail = "not run (no cache)"
                index,
                { Case = name
                  Passed = passed && not notRun
                  NotRun = notRun
                  Rules = rules
                  Ms = watch.ElapsedMilliseconds
                  Detail = detail }
            let mutable index = 0
            let selected =
                [ for serial, group in groups ->
                      serial,
                      [ for ((name, _, _) as item) in group do
                            let selected =
                                match filter, filterPrefix with
                                | Some value, None -> String.Equals(value, name, StringComparison.Ordinal)
                                | None, Some value ->
                                    name.StartsWith(value, StringComparison.OrdinalIgnoreCase)
                                | _ -> true
                            if selected then
                                yield index, item
                                index <- index + 1 ] ]
            // Evidence fixtures change GHCP_EVIDENCE_BASE. Keep the real-source scrape, the
            // checkout-mutating fixture, and product builds away from concurrent fixture work too.
            let isolatedNames =
                [ "scrape.primitive-body-seed"; "scrape.unchecked-file"; "deprecated-field-guard.temp-tree-git-env-isolated"
                  "ui-contract.drift" ]
                @ evidencePrimaryNames @ SelfTestCli.productCaseNames
                |> Set.ofList
            let serialGroup, parallelGroups =
                selected
                |> List.map (fun (serial, items) ->
                    if serial then items, []
                    else List.partition (fun (_, (name, _, _)) -> isolatedNames.Contains name) items)
                |> List.unzip
            let concurrent =
                parallelGroups |> List.filter (List.isEmpty >> not)
                |> AnalyzerHostSupport.parallelMap (List.map execute) |> List.concat
            List.collect (List.map execute) serialGroup @ concurrent |> List.sortBy fst |> List.map snd
        finally
            cleanBannedFixture ()
            if locTree.IsValueCreated then
                for file in Directory.EnumerateFiles(locTree.Value, "*", SearchOption.AllDirectories) do
                    File.SetAttributes(file, FileAttributes.Normal)
                Directory.Delete(locTree.Value, recursive = true)

    let runFiltered (root: string) splitList (filter: string option) (filterPrefix: string option) =
        runCases root splitList filter filterPrefix true None

    let runGuards (root: string) splitList priorScrapeScan =
        runCases root splitList None None false priorScrapeScan

    let formatJson (results: SelfTestResult list) =
        HostJson.encode (fun writer ->
            writer.WriteStartObject()
            writer.WriteNumber("schema", 1)
            writer.WriteStartArray("cases")
            for result in results do
                writer.WriteStartObject()
                writer.WriteString("name", result.Case)
                writer.WriteBoolean("passed", result.Passed)
                writer.WriteBoolean("notRun", result.NotRun)
                writer.WriteString("rule", result.Rule)
                writer.WriteNumber("ms", result.Ms)
                writer.WriteStartArray("rules")
                for rule in result.Rules do writer.WriteStringValue rule
                writer.WriteEndArray()
                writer.WriteString("detail", result.Detail)
                writer.WriteEndObject()
            writer.WriteEndArray()
            writer.WriteEndObject())
