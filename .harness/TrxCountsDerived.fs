namespace Ghcp.Harness

module TrxCountsDerived =

    open System
    open System.Collections.Generic
    open System.IO
    open System.Xml

    let private invalid format = Printf.ksprintf (fun message -> raise (InvalidDataException message)) format

    let private thresholdProjects rows =
        rows |> Array.groupBy (fun (_, project, _) -> project)

    /// Selects the results a contract class filter matches from one full Gate test report. The class
    /// pattern, project ownership and counters follow the former filtered-run rules exactly.
    let filteredCounters (project: string) (name: string) (report: TrxCounters.Report) : Result<TrxCounters.ResultRecord array * TrxCounters.Counters, string> =
        try
            let pattern = TrxCounters.classPattern name
            let selected =
                report.Results
                |> Array.filter (fun result -> TrxCounters.matchesPattern pattern (TrxCounters.declaringClass result.ClassName).Name)

            for result in selected do
                TrxCounters.requireProject "gate TRX" project result

            let count outcome = selected |> Array.filter (fun result -> result.Outcome = outcome) |> Array.length

            let counters =
                { TrxCounters.Total = selected.Length
                  TrxCounters.Passed = count "Passed"
                  TrxCounters.Failed = count "Failed" }

            Ok(selected, counters)
        with :? InvalidDataException as error -> Error error.Message

    /// Writes a contract-filtered report from the matched results of the single Gate test run.
    let internal writeDerivedReport (path: string) (results: TrxCounters.ResultRecord array) : unit =
        let settings = XmlWriterSettings(Encoding = System.Text.UTF8Encoding(false), Indent = false)
        let trxNamespace = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"
        let total = string results.Length

        use writer = XmlWriter.Create(path, settings)
        writer.WriteStartDocument()
        writer.WriteStartElement("TestRun", trxNamespace)
        writer.WriteStartElement("TestDefinitions", trxNamespace)

        results
        |> Array.iteri (fun index result ->
            writer.WriteStartElement("UnitTest", trxNamespace)
            writer.WriteAttributeString("id", sprintf "t%d" index)
            writer.WriteStartElement("Execution", trxNamespace)
            writer.WriteAttributeString("id", sprintf "e%d" index)
            writer.WriteEndElement()
            writer.WriteStartElement("TestMethod", trxNamespace)
            writer.WriteAttributeString("codeBase", result.CodeBase)
            writer.WriteAttributeString("className", result.ClassName.FullName)
            writer.WriteAttributeString("name", result.MethodName)
            writer.WriteEndElement()
            writer.WriteEndElement())

        writer.WriteEndElement()
        writer.WriteStartElement("Results", trxNamespace)

        results
        |> Array.iteri (fun index result ->
            writer.WriteStartElement("UnitTestResult", trxNamespace)
            writer.WriteAttributeString("testId", sprintf "t%d" index)
            writer.WriteAttributeString("executionId", sprintf "e%d" index)
            writer.WriteAttributeString("outcome", result.Outcome)

            if not (String.IsNullOrEmpty result.TestName) then
                writer.WriteAttributeString("testName", result.TestName)

            writer.WriteEndElement())

        writer.WriteEndElement()
        writer.WriteStartElement("ResultSummary", trxNamespace)
        writer.WriteAttributeString("outcome", "Completed")
        writer.WriteStartElement("Counters", trxNamespace)
        writer.WriteAttributeString("total", total)
        writer.WriteAttributeString("executed", total)
        writer.WriteAttributeString("passed", total)
        writer.WriteAttributeString("failed", "0")
        writer.WriteEndElement()
        writer.WriteEndElement()
        writer.WriteEndElement()
        writer.WriteEndDocument()

    let private sourceReportPath (sourceDirectory: string) (project: string) : string =
        let suite =
            match project with
            | "Ghcp.CodecTests" -> "codec"
            | "Ghcp.HostTests" -> "host"
            | other -> invalid "no Gate test suite is mapped for project %s" other

        Path.Combine(sourceDirectory, suite, suite + ".trx")

    let private readGateReport (sourceDirectory: string) (project: string) : TrxCounters.Report * string =
        let path = sourceReportPath sourceDirectory project
        let report =
            match TrxCounters.readReport path with
            | Ok value -> value
            | Error message -> invalid "Gate test TRX for %s: %s" project message

        match TrxCounters.completionError path report with
        | Some reason -> invalid "Gate test TRX for %s: %s" project reason
        | None -> report, path

    let private goalOutputDirectory (rootOutput: string) (goalStem: string) : string =
        // 0007a is the canonical root used by evidence-clauses; every later goal keeps its short id.
        match goalStem with
        | "0007a-canonical-ir-chat-translation" -> rootOutput
        | "0007b-real-request-corpus" -> Path.Combine(rootOutput, "0007b")
        | "0007c-rewriter-number-hardening" -> Path.Combine(rootOutput, "0007c")
        | "0007d-count-tokens-tokenizer" -> Path.Combine(rootOutput, "0007d")
        | "0009-messages-responses-translation" -> Path.Combine(rootOutput, "0009")
        | "0010a-responses-chat-bridge" -> Path.Combine(rootOutput, "0010a")
        | "0010b-cross-wire-cells" -> Path.Combine(rootOutput, "0010b")
        | "0011a-model-routing-policy" -> Path.Combine(rootOutput, "0011a")
        | "0011b-request-policies" -> Path.Combine(rootOutput, "0011b")
        | "0011c-cross-wire-overload-fallback" -> Path.Combine(rootOutput, "0011c")
        | "0012-upstream-queue-recovery" -> Path.Combine(rootOutput, "0012")
        | "0013a-multi-account-routing" -> Path.Combine(rootOutput, "0013a")
        | "0013b-account-registry-ghe" -> Path.Combine(rootOutput, "0013b")
        | "0014a-embeddings-images" -> Path.Combine(rootOutput, "0014a")
        | "0014b-decisions-systemone" -> Path.Combine(rootOutput, "0014b")
        | "0015-responses-emulator" -> Path.Combine(rootOutput, "0015")
        | "0016a-observability-dashboard-api" -> Path.Combine(rootOutput, "0016a")
        | "0016b-dashboard-account-api-contract" -> Path.Combine(rootOutput, "0016b")
        | "0016c-dashboard-refresh-contract" -> Path.Combine(rootOutput, "0016c")
        | "0017a-dashboard-ui-shell-overview" -> Path.Combine(rootOutput, "0017a")
        | "0017b-dashboard-ui-requests-e2e" -> Path.Combine(rootOutput, "0017b")
        | "0018-dashboard-ui-configure-views" -> Path.Combine(rootOutput, "0018")
        | "0019b-m365-target" -> Path.Combine(rootOutput, "0019b")
        | "0019c-m365-dashboard-persistence" -> Path.Combine(rootOutput, "0019c")
        | "0020-m365-dashboard-panel" -> Path.Combine(rootOutput, "0020")
        | "0021a-cli-ops-diagnostics" -> Path.Combine(rootOutput, "0021a")
        | "0021b-claude-code-release" -> Path.Combine(rootOutput, "0021b")
        | other -> invalid "no filtered-count output directory mapping for goal %s" other

    let private getProjectReport
        (reports: Dictionary<string, TrxCounters.Report * string>)
        (sourceDirectory: string)
        (project: string)
        =
        match reports.TryGetValue project with
        | true, value -> value
        | false, _ ->
            let value = readGateReport sourceDirectory project
            reports.Add(project, value)
            value

    /// Derives every goal's filtered counts from the single Gate test run, never re-running a filter.
    let capture root (directory: string) thresholdPath sourceDirectory =
        let origin = TrxCounters.ciRun root
        let rid = Host.hostRuntimeIdentifier ()
        let job = Environment.GetEnvironmentVariable "GITHUB_JOB"
        if (job <> "tier1" && job <> "tier1-test" && job <> "tier1-test-tests")
           || not (List.contains rid TrxCounters.tier1Rids)
        then
            invalid "filtered counts require a tier1 test CI job; got %s/%s" job rid

        let fullDirectory = Path.GetFullPath(directory, root)
        let fullThresholds = Path.GetFullPath(thresholdPath, root)
        let source =
            sourceDirectory
            |> Option.map (fun path -> Path.GetFullPath(path, root))
            |> Option.defaultValue (Path.Combine(root, "artifacts", "test-results", "test"))

        let plans, flatOutput =
            if Directory.Exists fullThresholds then
                Directory.EnumerateFiles(fullThresholds, "count-thresholds.json", SearchOption.AllDirectories)
                |> Seq.sort
                |> Seq.toList
                |> fun files -> files, false
            else
                [ fullThresholds ], true

        if plans.IsEmpty then invalid "no count-thresholds.json found under %s" fullThresholds

        let reports = Dictionary<string, TrxCounters.Report * string>(StringComparer.Ordinal)

        for planPath in plans do
            let goalStem = Path.GetFileName(Path.GetDirectoryName planPath)
            let target = if flatOutput then fullDirectory else goalOutputDirectory fullDirectory goalStem
            let rules = TrxCounters.thresholds planPath

            for project, projectRules in thresholdProjects rules do
                let folder = Path.Combine(target, project, rid)
                Directory.CreateDirectory folder |> ignore
                File.Delete(Path.Combine(folder, TrxCounters.ciOriginFile))
                let projectReport, _ = getProjectReport reports source project

                let digests =
                    [ for name, _, threshold in projectRules do
                          let report = Path.Combine(folder, name + ".trx")
                          File.Delete report

                          let selected, counters =
                              match filteredCounters project name projectReport with
                              | Ok value -> value
                              | Error message -> invalid "filtered count for %s/%s: %s" project name message

                          match TrxCounters.failure threshold counters with
                          | None -> ()
                          | Some reason -> invalid "filtered count for %s/%s: %s" project name reason

                          if selected |> Array.exists (fun result -> result.Outcome <> "Passed") then
                              invalid "filtered count for %s/%s: not all tests completed with a passing result" project name

                          // writeDerivedReport below writes passed=total; the all-Passed check above keeps that honest.
                          if counters.Passed <> counters.Total || counters.Failed <> 0 then
                              invalid "filtered count for %s/%s: derived report requires every selected test to pass" project name

                          writeDerivedReport report selected

                          let parsed =
                              match TrxCounters.readReport report with
                              | Ok parsed -> parsed
                              | Error message -> invalid "filtered count for %s/%s: %s" project name message

                          TrxCounters.validateReport report project name parsed

                          if parsed.Counters <> counters then
                              invalid "filtered count for %s/%s: derived counters disagree" project name

                          yield name, TrxCounters.sha256File report ]

                TrxCounters.writeCountOrigin folder origin "tier1" rid project digests

        0
