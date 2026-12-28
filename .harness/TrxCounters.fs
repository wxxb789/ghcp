namespace Ghcp.Harness

module TrxCounters =

    open System
    open System.Collections.Generic
    open System.Globalization
    open System.IO
    open System.IO.Enumeration
    open System.Reflection.Metadata
    open System.Runtime.InteropServices
    open System.Security.Cryptography
    open System.Text.Json
    open System.Xml
    open System.Xml.Linq

    [<DllImport("libc", EntryPoint = "link", SetLastError = true)>]
    extern int private posixLink([<MarshalAs(UnmanagedType.LPUTF8Str)>] string oldPath, [<MarshalAs(UnmanagedType.LPUTF8Str)>] string newPath)

    [<DllImport("libc", EntryPoint = "renameat2", SetLastError = true)>]
    extern int private linuxRenameAt2(int oldDirFd, [<MarshalAs(UnmanagedType.LPUTF8Str)>] string oldPath, int newDirFd, [<MarshalAs(UnmanagedType.LPUTF8Str)>] string newPath, uint32 flags)

    [<DllImport("libc", EntryPoint = "renamex_np", SetLastError = true)>]
    extern int private macRenameEx([<MarshalAs(UnmanagedType.LPUTF8Str)>] string oldPath, [<MarshalAs(UnmanagedType.LPUTF8Str)>] string newPath, uint32 flags)

    let private ns = XNamespace.Get "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"

    let tier1Rids = [ "win-x64"; "linux-x64"; "osx-arm64" ]

    /// CI job ids belong to one evidence role even when the workflow splits a role into parallel jobs.
    let logicalCiJob (raw: string) : string option =
        match raw with
        | "guards"
        | "guards-selftest" -> Some "guards"
        | "tier1"
        | "tier1-test"
        | "tier1-aot" -> Some "tier1"
        | "egress-deny" -> Some "egress-deny"
        | _ -> None

    let private matchesPattern (pattern: string) (name: string) =
        FileSystemName.MatchesSimpleExpression(pattern.AsSpan(), name.AsSpan(), ignoreCase = false)

    /// Classes whose every [Test] carries [RunOn(OS.Windows)].
    let private windowsOnlyClasses =
        [ "Ghcp.CodecTests.Platform.",
          [ "AuthenticodeTests"; "MsalRuntimeAbiTests"; "MsalRuntimeChildProcessTests"; "MsalRuntimeHandleSharingTests"
            "MsalRuntimeLoaderDaclTests"; "MsalRuntimeLoaderFailureTests"; "MsalRuntimeLoaderTests"; "MsalRuntimeLoaderWalkTests"
            "MsalRuntimePathPolicyTests"; "MsalRuntimeProvisionerInstallTests"; "MsalRuntimeProvisionerPublishTests"
            "MsalRuntimeProvisionerWalkTests" ]
          "Ghcp.HostTests.",
          [ "MsalRuntimeInstallPolicyTests"; "MsalRuntimeInstallTests"; "MsalRuntimeProvisionerBackoffTests"
            "MsalRuntimeProvisionerDisposeTests"; "MsalRuntimeProvisionerTests" ] ]
        |> Seq.collect (fun (prefix, classes) -> classes |> Seq.map (fun cls -> prefix + cls))
        |> Set.ofSeq

    /// Individual [RunOn(OS.Windows)] tests in mixed-platform classes.
    let private windowsOnlyMethods =
        [ "MsalRuntimeOperationTests",
          [ "StartErrorReleasesOnceImmediatelyForBothAsyncHandleShapes"; "InlineCallbackThenStartErrorReturnsStartErrorAndNeverDropsBelowZero"
            "CallbackInvokedSynchronouslyInsideStartReleasesOnceAfterStartReturns"; "CallbackConcurrentWithBlockedCancelReleasesOnceByTimeoutPath"
            "TimeoutSkipsCancelWhenPublishedHandleIsZeroAndReleasesLateOnce"; "CancelErrorHandleIsReleasedExactlyOnceAndCancelNeverSeesZero"
            "TimeoutAfterBothReferencesAreGoneNeverCallsCancel"; "DeadlineInAdmissionWindowReturnsCallbackSuccessAndNeverCountsAbandonment"
            "DeadlineInAdmissionWindowReturnsDiscoverBatchInsteadOfLeakingIt"; "DeadlineIsArmedAfterTheStartCallReturns"
            "UnverifiedStartErrorKeepsCookieUntilLateCallbackFreesIt"; "OperationDeadlineCoversSignInSilentlyAsync"
            "CancellationDuringBlockedStartCountsAbandonmentAndCancelsTheLateHandle"; "RepeatedCancelledStartErrorsReleaseBothReferencesAndNeverDisableMsal"
            "CancellationBeforeTheStartCallNeverInvokesTheNativeExport"; "CancellationBeforeAdmissionNeverSpendsAnAbandonmentSlot"
            "CancelledDiscoveryStartErrorsKeepTheRetainedCookieButNeverDisableMsal"; "ThrowingReadErrorStillDropsBothReferencesAndReleasesAdmission"
            "ThrowingReleaseInputsStillReleasesAdmissionAndFreesCookie" ]
          "MsalRuntimePackageTests", [ "ExtractsBothPinnedImagesFromFetchedPackage" ]
          "WinRtAbiTests", [ "ConstantsAgreeWithWinMetadata" ] ]
        |> Seq.collect (fun (cls, methods) -> methods |> Seq.map (fun m -> "Ghcp.CodecTests.Platform." + cls + "." + m))
        |> Set.ofSeq

    /// Individual [RunOn(OS.Linux | OS.MacOS)] tests skipped on Windows.
    let private nonWindowsOnlyMethods =
        set [ "Ghcp.HostTests.MsalRuntimeUnsupportedCliTests.InstallOnUnsupportedPlatformExitsOneWithoutDownloading" ]

    /// True only for tests whose [RunOn(...)] excludes the given RID; every other non-passing result fails.
    let allowsSkip (rid: string) (className: string) (methodName: string) =
        let fqn = className + "." + methodName
        if matchesPattern "win-*" rid then
            nonWindowsOnlyMethods.Contains fqn
        else
            windowsOnlyClasses.Contains className || windowsOnlyMethods.Contains fqn

    type Counters =
        { Total: int
          Passed: int
          Failed: int }

    type Completion =
        { Counters: Counters
          Skipped: Map<string, int> }

    type ResultRecord =
        { ClassName: TypeName
          CodeBase: string
          MethodName: string
          Outcome: string
          TestName: string
          Message: string
          TestId: string }

    type Report = { Counters: Counters; SummaryOutcome: string; Executed: int; Results: ResultRecord array }

    let private outcomeCounters =
        [ "Passed", "passed"
          "Failed", "failed"
          "Error", "error"
          "Timeout", "timeout"
          "Aborted", "aborted"
          "Inconclusive", "inconclusive"
          "PassedButRunAborted", "passedButRunAborted"
          "NotRunnable", "notRunnable"
          "NotExecuted", "notExecuted"
          "Disconnected", "disconnected"
          "Warning", "warning" ]

    let private invalid format = Printf.ksprintf (fun message -> raise (InvalidDataException message)) format

    let private xmlSettings () = XmlReaderSettings(DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null)

    let private readTestRun path (reader: XmlReader) =
        let root = XDocument.Load(reader).Root
        if isNull root || root.Name <> ns + "TestRun" then invalid "TRX has no TestRun root element: %s" path
        root

    let private readFile (path: string) parse =
        if not (File.Exists path) then
            Error(sprintf "TRX file not found: %s" path)
        else
            try
                use reader = XmlReader.Create(path, xmlSettings ())
                readTestRun path reader |> parse path |> Ok
            with
            | :? InvalidDataException as ex -> Error ex.Message
            | :? XmlException as ex -> Error(sprintf "TRX is not valid XML: %s: %s" path ex.Message)
            | :? IOException as ex -> Error(sprintf "TRX cannot be read: %s: %s" path ex.Message)
            | :? UnauthorizedAccessException as ex -> Error(sprintf "TRX cannot be read: %s: %s" path ex.Message)

    let ciOriginFile = "ci-run.json"

    let private jsonOptions = JsonDocumentOptions(AllowDuplicateProperties = false)

    let readJson (path: string) parse =
        use stream = File.OpenRead path
        use document = JsonDocument.Parse(stream, jsonOptions)
        parse document.RootElement

    let requiredString (row: JsonElement) name =
        let value = row.GetProperty(name: string).GetString()
        if String.IsNullOrWhiteSpace value then invalid "%s must be a non-empty JSON string" name
        value

    let private isLowerHex length (value: string) =
        if isNull value || value.Length <> length then false
        else
            try Convert.ToHexStringLower(Convert.FromHexString value) = value
            with :? FormatException -> false

    let isCommitSha value = isLowerHex 40 value

    type RunOrigin = { Commit: string; RunId: int64; Attempt: int64 }

    let private requireRun path origin =
        if not (isCommitSha origin.Commit) || origin.RunId <= 0L || origin.Attempt <= 0L then
            invalid "%s has invalid CI commit, runId or runAttempt" path
        origin

    let parseRun path (row: JsonElement) =
        { Commit = requiredString row "commit"
          RunId = row.GetProperty("runId").GetInt64()
          Attempt = row.GetProperty("runAttempt").GetInt64() }
        |> requireRun path

    let ciRun root =
        if Environment.GetEnvironmentVariable "GITHUB_ACTIONS" <> "true" then
            invalid "CI provenance can only be recorded in GitHub Actions"

        let positiveNumber name =
            match Int64.TryParse(Environment.GetEnvironmentVariable name, NumberStyles.None, CultureInfo.InvariantCulture) with
            | true, value when value > 0L -> value
            | _ -> invalid "missing or invalid %s" name

        let origin =
            { Commit = Environment.GetEnvironmentVariable "GHCP_CI_CODE_COMMIT"
              RunId = positiveNumber "GITHUB_RUN_ID"
              Attempt = positiveNumber "GITHUB_RUN_ATTEMPT" }
            |> requireRun "GitHub Actions environment"

        if Repo.headSha root <> origin.Commit then invalid "checkout does not match CI code commit %s" origin.Commit
        origin

    let parseDigest row =
        let digest = requiredString row "sha256"
        if not (isLowerHex 64 digest) then invalid "sha256 must be a lowercase SHA-256 digest"
        digest

    let sha256File path =
        use stream = File.OpenRead path
        SHA256.HashData stream |> Convert.ToHexStringLower

    let writeJson path value =
        File.WriteAllText(path, JsonSerializer.Serialize(value, JsonSerializerOptions(WriteIndented = true, NewLine = "\n")) + "\n")

    let private requireChild path (element: XElement) name =
        match element.Elements(ns + name) |> Seq.truncate 2 |> Seq.toList with
        | [ child ] -> child
        | _ -> invalid "%s: expected one %s under %s" path name element.Name.LocalName

    let private attribute path (element: XElement) name =
        let value = element.Attribute(XName.Get name)
        if isNull value || String.IsNullOrWhiteSpace value.Value then
            invalid "%s: TRX %s has no %s attribute" path element.Name.LocalName name
        value.Value

    let private counterValue path (counters: XElement) name =
        let value = counters.Attribute(XName.Get name)
        if isNull value then None
        else
            match Int32.TryParse(value.Value, NumberStyles.None, CultureInfo.InvariantCulture) with
            | true, parsed -> Some parsed
            | _ -> invalid "%s: TRX Counters @%s is not an integer: %s" path name value.Value

    let private requireCounter path counters name =
        match counterValue path counters name with
        | Some value -> value
        | None -> invalid "%s: TRX Counters is missing @%s" path name

    let private readCounterSummary path root =
        let summary = requireChild path root "ResultSummary"
        let counters = requireChild path summary "Counters"
        let totals =
            { Total = requireCounter path counters "total"
              Passed = requireCounter path counters "passed"
              Failed = requireCounter path counters "failed" }

        if int64 totals.Passed + int64 totals.Failed > int64 totals.Total then
            invalid "%s: passed and failed counts exceed total" path

        summary, counters, totals

    /// Reads TestRun/ResultSummary/Counters. Invalid input is an Error; failed tests stay in the counters.
    let readSummary (path: string) : Result<Counters, string> =
        readFile path (fun path root ->
            let _, _, counters = readCounterSummary path root
            counters)

    /// Reads TestRun/ResultSummary/Counters. Invalid input or a failed test is an Error.
    let read (path: string) : Result<Counters, string> =
        readSummary path
        |> Result.bind (fun counters ->
            if counters.Failed > 0 then
                Error(sprintf "TRX reports %d failed test(s): %s" counters.Failed path)
            else
                Ok counters)

    let passed (path: string) : Result<int, string> =
        read path |> Result.map (fun counters -> counters.Passed)

    let private errorMessage (result: XElement) =
        let output = result.Element(ns + "Output")
        if isNull output then ""
        else
            let info = output.Element(ns + "ErrorInfo")
            if isNull info then ""
            else
                let message = info.Element(ns + "Message")
                if isNull message then "" else message.Value

    /// Reads the testName and `ErrorInfo/Message` of UnitTestResult elements whose outcome is Failed. Only
    /// `Results` is required, so a report whose summary is inconsistent still names its failures.
    let failedTestNames (path: string) : Result<(string * string) list, string> =
        readFile path (fun path root ->
            let results = requireChild path root "Results"
            [ for result in results.Elements(ns + "UnitTestResult") do
                  if attribute path result "outcome" = "Failed" then
                      yield attribute path result "testName", errorMessage result ])

    let private parseClassName path (value: string) =
        let mutable name = Unchecked.defaultof<TypeName>
        if not (TypeName.TryParse(value.AsSpan(), &name)) || not name.IsSimple || not (isNull name.AssemblyName) then
            invalid "%s: invalid TRX test class name %s" path value
        name

    let private parseReport path root : Report =
        let summaryElement, countersElement, counters = readCounterSummary path root
        let definitionsElement = requireChild path root "TestDefinitions"
        let resultsElement = requireChild path root "Results"
        let definitions = Dictionary<string, TypeName * string * string * string>(StringComparer.Ordinal)

        for definition in definitionsElement.Elements(ns + "UnitTest") do
            let id = attribute path definition "id"
            let methodElement = requireChild path definition "TestMethod"
            let className = attribute path methodElement "className" |> parseClassName path
            let codeBase = attribute path methodElement "codeBase"
            let methodName = attribute path methodElement "name"
            let executionId = attribute path (requireChild path definition "Execution") "id"

            if not (definitions.TryAdd(id, (className, codeBase, methodName, executionId))) then
                invalid "%s has duplicate UnitTest ids" path

        let executed = ResizeArray<ResultRecord>()
        let executionIds = HashSet<string>(StringComparer.Ordinal)
        let outcomes = Dictionary<string, int>(StringComparer.Ordinal)

        for result in resultsElement.Elements(ns + "UnitTestResult") do
            let testId = attribute path result "testId"
            let executionId = attribute path result "executionId"
            let outcome = attribute path result "outcome"

            match definitions.TryGetValue testId with
            | true, (className, codeBase, methodName, definitionExecutionId) ->
                if executionId <> definitionExecutionId then
                    invalid "%s result %s executionId %s does not match UnitTest Execution id %s" path testId executionId definitionExecutionId

                if not (executionIds.Add executionId) then
                    invalid "%s has duplicate executionId %s" path executionId

                outcomes[outcome] <-
                    match outcomes.TryGetValue outcome with
                    | true, count -> count + 1
                    | _ -> 1

                let testName = result.Attribute(XName.Get "testName")
                executed.Add
                    { ClassName = className; CodeBase = codeBase; MethodName = methodName; Outcome = outcome
                      TestName = if isNull testName then "" else testName.Value
                      Message = errorMessage result; TestId = testId }
            | _ -> invalid "%s has a result without a matching UnitTest definition: %s" path testId

        if executed.Count <> counters.Total then
            invalid "%s: Counters total=%d does not match %d UnitTestResult elements" path counters.Total executed.Count

        for outcome, counterName in outcomeCounters do
            let actual =
                match outcomes.TryGetValue outcome with
                | true, count -> count
                | _ -> 0

            match counterValue path countersElement counterName with
            | Some declared when declared <> actual ->
                invalid "%s: Counters %s=%d does not match %d %s UnitTestResult elements" path counterName declared actual outcome
            | None when actual > 0 ->
                invalid "%s: missing Counters/@%s for %d %s UnitTestResult elements" path counterName actual outcome
            | _ -> ()

        { Counters = counters
          SummaryOutcome = attribute path summaryElement "outcome"
          Executed = requireCounter path countersElement "executed"
          Results = executed.ToArray() }

    /// Reads and validates a report without requiring the run to pass or complete.
    let readReport (path: string) : Result<Report, string> = readFile path parseReport

    /// The run-completeness rule every acceptance path shares: a report the runner aborted, or whose
    /// execution count disagrees with its pass count, cannot prove anything however the counters add up.
    let completionError (path: string) (report: Report) : string option =
        if report.SummaryOutcome <> "Completed" then
            Some(sprintf "%s: ResultSummary outcome is %s, not Completed" path report.SummaryOutcome)
        elif report.Executed <> report.Counters.Passed then
            Some(
                sprintf "%s: Counters executed=%d does not match passed=%d, so the run was aborted"
                    path report.Executed report.Counters.Passed)
        else
            None

    /// Requires a consistent report whose every result is a pass, or an allowlisted platform skip for
    /// the given RID. The skipped method-count map is returned so a JIT and an AOT run must agree on
    /// both the passing count and the skipped count per method.
    let readCompleted (rid: string) (path: string) : Result<Completion, string> =
        readReport path
        |> Result.bind (fun report ->
            let counters = report.Counters
            let skipped = Dictionary<string, int>(StringComparer.Ordinal)
            let mutable skippedTotal = 0
            let mutable unexpected = completionError path report

            for result in report.Results do
                match result.Outcome with
                | "Passed" -> ()
                | "NotExecuted" when allowsSkip rid result.ClassName.FullName result.MethodName ->
                    let fqn = result.ClassName.FullName + "." + result.MethodName
                    skippedTotal <- skippedTotal + 1
                    skipped[fqn] <-
                        match skipped.TryGetValue fqn with
                        | true, count -> count + 1
                        | _ -> 1
                | outcome when unexpected.IsNone ->
                    unexpected <- Some(sprintf "%s: %s.%s is %s" path result.ClassName.FullName result.MethodName outcome)
                | _ -> ()

            match unexpected with
            | Some message -> Error message
            | None when counters.Failed > 0 -> Error(sprintf "%s: %d tests failed" path counters.Failed)
            | None when counters.Passed = 0 -> Error(sprintf "%s: no tests were executed" path)
            | None when counters.Passed + skippedTotal <> counters.Total ->
                Printf.ksprintf Error "%s: %d tests did not complete" path (counters.Total - counters.Passed - skippedTotal)
            | None ->
                let skippedMap = skipped |> Seq.map (fun kv -> kv.Key, kv.Value) |> Map.ofSeq
                Ok { Counters = counters; Skipped = skippedMap })

    let readAttestedReport path digest =
        let bytes = File.ReadAllBytes path
        if (SHA256.HashData bytes |> Convert.ToHexStringLower) <> digest then
            invalid "%s does not match its CI SHA-256 digest" path

        use stream = new MemoryStream(bytes, writable = false)
        use reader = XmlReader.Create(stream, xmlSettings ())
        readTestRun path reader |> parseReport path

    let failure threshold counters =
        if counters.Total = 0 then Some "no tests matched the filter"
        elif counters.Failed > 0 then Some(sprintf "%d tests failed" counters.Failed)
        elif counters.Passed + counters.Failed <> counters.Total then Some "not all tests completed with a passing or failing result"
        elif counters.Passed < threshold then Some(sprintf "%d passed, expected at least %d" counters.Passed threshold)
        else None

    let private pathSegment path (value: string) =
        if String.IsNullOrWhiteSpace value then invalid "%s has an empty path segment" path
        // An NCName permits the dots and hyphens used by project and RID names, but not traversal or separators.
        XmlConvert.VerifyNCName value

    let parseThresholds path (root: JsonElement) =
        let seen = HashSet<string * string>()
        let rows =
            [| for row in root.EnumerateArray() do
                   let name = pathSegment path (row.GetProperty("class").GetString())
                   let project = pathSegment path (row.GetProperty("project").GetString())
                   let threshold = row.GetProperty("threshold").GetInt32()
                   if not (threshold > 0 && seen.Add((project, name))) then
                       invalid "%s: invalid or duplicate threshold for %s/%s" path project name
                   yield name, project, threshold |]
        if rows.Length = 0 then invalid "%s: no threshold rows" path
        rows

    let private thresholds path = readJson path (parseThresholds path)

    let private fileRoot = Uri("file:///")

    let rec private declaringClass (name: TypeName) =
        if name.IsNested then declaringClass name.DeclaringType else name

    let requireProject path project (result: ResultRecord) =
        let projectNamespace = (declaringClass result.ClassName).Namespace
        if projectNamespace <> project && not (matchesPattern (project + ".*") projectNamespace) then
            invalid "%s: TRX class %s does not belong to project %s" path result.ClassName.FullName project

        // Evidence is collected across hosts: Uri parses both Windows and Unix report paths.
        let codeFile =
            match Uri.TryCreate(fileRoot, result.CodeBase) with
            | true, uri when uri.IsFile -> Path.GetFileName uri.AbsolutePath
            | _ -> invalid "%s: invalid TRX codeBase %s" path result.CodeBase

        let matchesFile name = String.Equals(codeFile, name, StringComparison.OrdinalIgnoreCase)
        if not (matchesFile project || matchesFile (project + ".dll") || matchesFile (project + ".exe")) then
            invalid "%s: TRX codeBase %s does not belong to project %s" path result.CodeBase project

    let private classPattern name =
        // Goal 0007a specifies this class exactly; its other filters are prefixes.
        if name = "CorpusTests" then name else name + "*"

    let private validateReport path project name (report: Report) =
        let pattern = classPattern name
        for result in report.Results do
            requireProject path project result
            if not (matchesPattern pattern (declaringClass result.ClassName).Name) then
                invalid "%s: executed test class %s is outside the requested filter %s" path result.ClassName.FullName pattern

    let private countOriginPath (directory: string) = Path.Combine(directory, ciOriginFile)

    let private writeCountOrigin directory (origin: RunOrigin) job rid project reports =
        writeJson (countOriginPath directory)
            {| commit = origin.Commit; runId = origin.RunId; runAttempt = origin.Attempt
               job = job; rid = rid; project = project
               reports = [| for suite, digest in reports -> {| suite = suite; sha256 = digest |} |] |}

    let private readCountOrigin path rid project expectedSuites =
        readJson path (fun row ->
            if (requiredString row "job", requiredString row "rid", requiredString row "project") <> ("tier1", rid, project) then
                invalid "%s must attest tier1/%s/%s" path rid project

            let reports = Dictionary<string, string>(StringComparer.Ordinal)
            for report in row.GetProperty("reports").EnumerateArray() do
                let suite = requiredString report "suite"
                if not (reports.TryAdd(suite, parseDigest report)) then
                    invalid "%s contains duplicate filtered suite %s" path suite

            if reports.Count <> List.length expectedSuites || not (List.forall reports.ContainsKey expectedSuites) then
                invalid "%s filtered suites do not match the requested thresholds" path

            parseRun path row, reports)

    let private thresholdProjects rows =
        rows |> Array.groupBy (fun (_, project, _) -> project)

    /// Selects the results a contract class filter matches from one full Gate test report. The class
    /// pattern, project ownership and counters follow the former filtered-run rules exactly.
    let filteredCounters (project: string) (name: string) (report: Report) : Result<ResultRecord array * Counters, string> =
        try
            let pattern = classPattern name
            let selected =
                report.Results
                |> Array.filter (fun result -> matchesPattern pattern (declaringClass result.ClassName).Name)

            for result in selected do
                requireProject "gate TRX" project result

            let count outcome = selected |> Array.filter (fun result -> result.Outcome = outcome) |> Array.length

            let counters =
                { Total = selected.Length
                  Passed = count "Passed"
                  Failed = count "Failed" }

            Ok(selected, counters)
        with :? InvalidDataException as error -> Error error.Message

    /// Writes a contract-filtered report from the matched results of the single Gate test run.
    let internal writeDerivedReport (path: string) (results: ResultRecord array) : unit =
        let settings = XmlWriterSettings(Encoding = System.Text.UTF8Encoding(false), Indent = false)
        let trxNamespace = ns.NamespaceName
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

    let private readGateReport (sourceDirectory: string) (project: string) : Report * string =
        let path = sourceReportPath sourceDirectory project
        let report =
            match readReport path with
            | Ok value -> value
            | Error message -> invalid "Gate test TRX for %s: %s" project message

        match completionError path report with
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
        | "0019b-m365-target" -> Path.Combine(rootOutput, "0019b")
        | other -> invalid "no filtered-count output directory mapping for goal %s" other

    let private getProjectReport
        (reports: Dictionary<string, Report * string>)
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
        let origin = ciRun root
        let rid = Host.hostRuntimeIdentifier ()
        let job = Environment.GetEnvironmentVariable "GITHUB_JOB"
        if (job <> "tier1" && job <> "tier1-test") || not (List.contains rid tier1Rids) then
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

        let reports = Dictionary<string, Report * string>(StringComparer.Ordinal)

        for planPath in plans do
            let goalStem = Path.GetFileName(Path.GetDirectoryName planPath)
            let target = if flatOutput then fullDirectory else goalOutputDirectory fullDirectory goalStem
            let rules = thresholds planPath

            for project, projectRules in thresholdProjects rules do
                let folder = Path.Combine(target, project, rid)
                Directory.CreateDirectory folder |> ignore
                File.Delete(countOriginPath folder)
                let projectReport, _ = getProjectReport reports source project

                let digests =
                    [ for name, _, threshold in projectRules do
                          let report = Path.Combine(folder, name + ".trx")
                          File.Delete report

                          let selected, counters =
                              match filteredCounters project name projectReport with
                              | Ok value -> value
                              | Error message -> invalid "filtered count for %s/%s: %s" project name message

                          match failure threshold counters with
                          | None -> ()
                          | Some reason -> invalid "filtered count for %s/%s: %s" project name reason

                          if selected |> Array.exists (fun result -> result.Outcome <> "Passed") then
                              invalid "filtered count for %s/%s: not all tests completed with a passing result" project name

                          writeDerivedReport report selected

                          let parsed =
                              match readReport report with
                              | Ok parsed -> parsed
                              | Error message -> invalid "filtered count for %s/%s: %s" project name message

                          validateReport report project name parsed

                          if parsed.Counters <> counters then
                              invalid "filtered count for %s/%s: derived counters disagree" project name

                          yield name, sha256File report ]

                writeCountOrigin folder origin "tier1" rid project digests

        0

    /// Publishes `payloadBytes` to `fullOutput` via flushed sibling temp + kernel no-replace move/link.
    let private publishNewFileWithHook (beforePublish: string -> unit) (fullOutput: string) (payloadBytes: byte[]) =
        let outputDir =
            match Path.GetDirectoryName fullOutput with
            | null | "" -> "."
            | parent -> Directory.CreateDirectory parent |> ignore; parent
        let tempOutput = Path.Combine(outputDir, ".trx-counts-" + Guid.NewGuid().ToString("N") + ".tmp")
        let mutable moved = false
        let linkOrThrow () =
            if posixLink(tempOutput, fullOutput) <> 0 then
                raise (IOException(sprintf "cannot publish %s without overwriting; target volume must support exclusive rename or hard links (errno %d)" fullOutput (Marshal.GetLastPInvokeError())))
        let tryUnixNoReplace (renameFn: unit -> int) (fallbackErrnos: int list) =
            let rc = try renameFn () with :? EntryPointNotFoundException -> -2
            if rc = 0 then moved <- true
            elif rc = -2 then linkOrThrow ()
            else
                let errno = Marshal.GetLastPInvokeError()
                if List.contains errno fallbackErrnos then linkOrThrow ()
                else raise (IOException(sprintf "cannot publish %s without overwriting (errno %d)" fullOutput errno))
        try
            use tempStream = new FileStream(tempOutput, FileMode.CreateNew, FileAccess.Write, FileShare.None)
            tempStream.Write(payloadBytes, 0, payloadBytes.Length)
            tempStream.Flush(flushToDisk = true)
            tempStream.Dispose()
            beforePublish tempOutput
            if OperatingSystem.IsWindows() then
                File.Move(tempOutput, fullOutput, overwrite = false)
                moved <- true
            elif OperatingSystem.IsLinux() then
                // AT_FDCWD=-100, RENAME_NOREPLACE=1u; fallback on ENOSYS(38)/EINVAL(22)/EOPNOTSUPP(95).
                tryUnixNoReplace (fun () -> linuxRenameAt2(-100, tempOutput, -100, fullOutput, 1u)) [ 38; 22; 95 ]
            elif OperatingSystem.IsMacOS() then
                // RENAME_EXCL=4u; fallback on ENOTSUP(45)/ENOSYS(78)/EINVAL(22).
                tryUnixNoReplace (fun () -> macRenameEx(tempOutput, fullOutput, 4u)) [ 45; 78; 22 ]
            else linkOrThrow ()
        finally
            if not moved && File.Exists tempOutput then
                try File.Delete tempOutput with _ -> ()

    let private publishNewFile fullOutput payloadBytes = publishNewFileWithHook ignore fullOutput payloadBytes

    let private runWithBeforePublish reportError requireAncestor beforePublish (directory: string) (thresholdPath: string) (expectedRids: string list) (outputPath: string) =
        try
            let fullOutput = Path.GetFullPath outputPath
            let fullThresholds = Path.GetFullPath thresholdPath
            let fullDirectory = Path.GetFullPath directory
            let outputEntryExists =
                try File.GetAttributes fullOutput |> ignore; true
                with :? FileNotFoundException | :? DirectoryNotFoundException -> false
            if outputEntryExists then
                invalid "output path %s already exists; pass a fresh non-existent --out path" outputPath

            let rules = thresholds fullThresholds
            let expected = expectedRids |> List.distinct |> List.sort

            if expected.IsEmpty then invalid "expected RID set is empty"

            for rid in expected do
                pathSegment directory rid |> ignore

            let mutable commonOrigin = None
            let origins = Dictionary<string * string, Dictionary<string, string>>()
            let digests = HashSet<string>(StringComparer.Ordinal)
            for project, projectRules in thresholdProjects rules do
                let expectedSuites = [ for name, _, _ in projectRules -> name ]
                for rid in expected do
                    let path = countOriginPath (Path.Combine(fullDirectory, project, rid))
                    let origin, reports = readCountOrigin path rid project expectedSuites
                    match commonOrigin with
                    | None -> commonOrigin <- Some origin
                    | Some expected when expected <> origin -> invalid "%s belongs to a different CI commit, run or attempt" path
                    | _ -> ()

                    for KeyValue (suite, digest) in reports do
                        if not (digests.Add digest) then invalid "%s repeats a CI report digest for %s" path suite

                    origins.Add((project, rid), reports)

            let origin = Option.get commonOrigin
            requireAncestor origin.Commit
            let rows =
                [| for name, project, threshold in rules do
                       for rid in expected do
                           let path = Path.Combine(fullDirectory, project, rid, name + ".trx")
                           if not (File.Exists path) then invalid "missing TRX %s" path

                           let provenance = origins[(project, rid)]
                           let report = readAttestedReport path provenance[name]
                           validateReport path project name report
                           let error =
                               match completionError path report with
                               | Some reason -> Some reason
                               | None -> failure threshold report.Counters

                           yield {| ``class`` = name; project = project; rid = rid; commit = origin.Commit; runId = origin.RunId
                                    runAttempt = origin.Attempt; total = report.Counters.Total
                                    passed = report.Counters.Passed; failed = report.Counters.Failed; threshold = threshold |},
                                 error |]

            for row, error in rows do
                match error with
                | Some reason -> reportError (sprintf "FAIL %s/%s/%s: %s" row.project row.rid row.``class`` reason)
                | None -> ()

            if Array.exists (snd >> Option.isSome) rows then
                1
            else
                let options = JsonSerializerOptions(WriteIndented = true, NewLine = "\n")
                let payload = JsonSerializer.Serialize(Array.map fst rows, options) + "\n"
                let payloadBytes = System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier = false).GetBytes(payload)
                publishNewFileWithHook beforePublish fullOutput payloadBytes
                0
        with
        | error when (error :? InvalidDataException || error :? IOException || error :? XmlException || error :? JsonException
                      || error :? InvalidOperationException || error :? KeyNotFoundException || error :? FormatException
                      || error :? UnauthorizedAccessException || error :? ArgumentException || error :? NotSupportedException) ->
            reportError (sprintf "FAIL trx-counts: %s" error.Message)
            1

    let private runWith reportError requireAncestor directory thresholdPath expectedRids outputPath =
        runWithBeforePublish reportError requireAncestor ignore directory thresholdPath expectedRids outputPath

    let run root directory thresholdPath outputPath =
        let requireAncestor commit =
            if (Proc.runCaptureIn root "git" [ "merge-base"; "--is-ancestor"; "--end-of-options"; commit; "HEAD" ]).ExitCode <> 0 then
                invalid "CI code commit %s is not an ancestor of HEAD" commit
        runWith (eprintfn "%s") requireAncestor directory thresholdPath tier1Rids outputPath

    let proofs root =
        let directory = Path.Combine(root, "count-proof")
        let runs = Path.Combine(directory, "counts")
        let classDirectory = Path.Combine(runs, "Ghcp.CodecTests", "win-x64")
        Directory.CreateDirectory classDirectory |> ignore
        let thresholds = Path.Combine(directory, "thresholds.json")
        let output = Path.Combine(directory, "counts.json")
        let report = Path.Combine(classDirectory, "Sample.trx")
        let origin = { Commit = "1111111111111111111111111111111111111111"; RunId = 7L; Attempt = 2L }
        File.WriteAllText(thresholds, """[{"class":"Sample","project":"Ghcp.CodecTests","threshold":2}]""")

        let trxRun summaryOutcome executed codeBase className outcomes total passed failed executionOffset =
            let definitions =
                outcomes
                |> List.mapi (fun index _ ->
                    sprintf """<UnitTest id="t%d"><Execution id="e%d"/><TestMethod codeBase="%s" className="%s" name="Sample"/></UnitTest>""" (index + 1) (index + 1 + executionOffset) codeBase className)
                |> String.concat ""

            let results =
                outcomes
                |> List.mapi (fun index outcome ->
                    sprintf """<UnitTestResult testId="t%d" executionId="e%d" outcome="%s"/>""" (index + 1) (index + 1) outcome)
                |> String.concat ""

            sprintf """<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><TestDefinitions>%s</TestDefinitions><Results>%s</Results><ResultSummary outcome="%s"><Counters total="%d" executed="%d" passed="%d" failed="%d"/></ResultSummary></TestRun>""" definitions results summaryOutcome total executed passed failed

        let trx codeBase className outcomes total passed failed executionOffset =
            trxRun "Completed" (passed + failed) codeBase className outcomes total passed failed executionOffset

        let windowsAssembly = @"C:\test\artifacts\Ghcp.CodecTests.dll"
        let sampleClass = "Ghcp.CodecTests.Platform.SampleTests"
        let executeRun summaryOutcome executed codeBase className total passed failed =
            if File.Exists output then File.Delete output
            let outcomes = List.replicate passed "Passed" @ List.replicate failed "Failed"
            File.WriteAllText(report, trxRun summaryOutcome executed codeBase className outcomes total passed failed 0)
            writeCountOrigin classDirectory origin "tier1" "win-x64" "Ghcp.CodecTests" [ ("Sample", sha256File report) ]
            runWith ignore ignore runs thresholds [ "win-x64" ] output

        let execute codeBase className total passed failed =
            executeRun "Completed" (passed + failed) codeBase className total passed failed

        let plant = execute windowsAssembly
        let rejects (text: string) =
            File.WriteAllText(report, text)
            readReport report |> Result.isError

        let clean = plant sampleClass 2 2 0 = 0
        let mismatchedCounters = trx windowsAssembly sampleClass [ "Passed" ] 1 2 0 0
        let mismatchedOutcome = trx windowsAssembly sampleClass [ "Passed" ] 1 0 0 0
        let mismatchedExecution = trx windowsAssembly sampleClass [ "Passed" ] 1 1 0 1
        let checkCounts rids =
            if File.Exists output then File.Delete output
            runWith ignore ignore runs thresholds rids output
        let linuxDirectory = Path.Combine(runs, "Ghcp.CodecTests", "linux-x64")
        Directory.CreateDirectory linuxDirectory |> ignore
        let linuxReport = Path.Combine(linuxDirectory, "Sample.trx")

        let sidecarProofs () =
            plant sampleClass 2 2 0 |> ignore
            let winDigest = sha256File report
            File.WriteAllText(linuxReport, trx "/test/Ghcp.CodecTests.dll" sampleClass [ "Passed"; "Passed" ] 2 2 0 0)
            let linuxDigest = sha256File linuxReport
            let check () = checkCounts [ "win-x64"; "linux-x64" ]
            let linux run job rid digest = writeCountOrigin linuxDirectory run job rid "Ghcp.CodecTests" [ ("Sample", digest) ]
            linux origin "tier1" "linux-x64" linuxDigest
            let control = check () = 0
            linux { origin with Attempt = 3L } "tier1" "linux-x64" linuxDigest
            let mixed = check () = 1
            linux origin "egress-deny" "linux-x64" linuxDigest
            let wrongJob = check () = 1
            linux origin "tier1" "win-x64" linuxDigest
            let wrongRid = check () = 1
            File.Copy(report, linuxReport, overwrite = true)
            linux origin "tier1" "linux-x64" winDigest
            let duplicateDigest = check () = 1
            linux origin "tier1" "linux-x64" linuxDigest
            let substituted = check () = 1
            control && mixed && wrongJob && wrongRid && duplicateDigest && substituted

        [ "trx-counts.below-threshold", clean && plant sampleClass 1 1 0 = 1, "one pass is below the threshold of two"
          "trx-counts.failed", clean && plant sampleClass 3 2 1 = 1, "one failure invalidates a run that meets its threshold"
          "trx-counts.incomplete", (failure 2 { Total = 3; Passed = 2; Failed = 0 }).IsSome, "a non-completing result invalidates a run that meets its threshold"
          "trx-counts.zero-match", clean && plant sampleClass 0 0 0 = 1, "zero total invalidates a filtered run"
          "trx-counts.missing-rid", clean && plant sampleClass 2 2 0 = 0
            && checkCounts [ "win-x64"; "linux-x64" ] = 1
            && not (File.Exists output), "a missing tier-1 RID fails without writing counts.json"
          "trx-counts.class-scope", clean && plant "Ghcp.CodecTests.SampleNamespace.OtherTests" 2 2 0 = 1,
            "the class (not its namespace) must match the filter"
          "trx-counts.project-scope", clean && plant "Ghcp.HostTests.SampleTests" 2 2 0 = 1
            && execute "/test/artifacts/Ghcp.HostTests.dll" sampleClass 2 2 0 = 1, "both the class and assembly must belong to the project"
          "trx-counts.counter-mismatch", clean && rejects mismatchedCounters && rejects mismatchedOutcome, "a forged Counters summary fails validation"
          "trx-counts.execution-mismatch", clean && rejects mismatchedExecution, "a result executionId must match its UnitTest Execution id"
          "trx-counts.aborted-run", clean && executeRun "Aborted" 2 windowsAssembly sampleClass 2 2 0 = 1
            && not (File.Exists output),
            "a report the runner aborted is rejected even when its counters meet the threshold"
          "trx-counts.executed-mismatch", clean && executeRun "Completed" 1 windowsAssembly sampleClass 2 2 0 = 1
            && not (File.Exists output),
            "an executed count below the pass count is rejected even when its counters meet the threshold"
          "trx-counts.output-overlap",
            (let thresholdsHash = sha256File thresholds
             let reportHash = sha256File report
             let overlapThresholds =
                 runWith ignore ignore runs thresholds [ "win-x64" ] thresholds = 1
                 && File.Exists thresholds
                 && sha256File thresholds = thresholdsHash
             let overlapReport =
                 runWith ignore ignore runs thresholds [ "win-x64" ] report = 1
                 && File.Exists report
                 && sha256File report = reportHash
             let created = plant sampleClass 2 2 0 = 0
             let outputHash = if created && File.Exists output then sha256File output else ""
             let overlapOutput =
                 created
                 && runWith ignore ignore runs thresholds [ "win-x64" ] output = 1
                 && File.Exists output
                 && sha256File output = outputHash
             let raceOutput = Path.Combine(directory, "race-counts.json")
             if File.Exists raceOutput then File.Delete raceOutput
             let mutable stagedReady = false
             let stagedExit =
                 runWithBeforePublish ignore ignore (fun temp -> stagedReady <- not (File.Exists raceOutput) && File.Exists temp && sha256File temp = outputHash) runs thresholds [ "win-x64" ] raceOutput
             let stagedClean = stagedExit = 0 && stagedReady && File.Exists raceOutput && sha256File raceOutput = outputHash
             if File.Exists raceOutput then File.Delete raceOutput
             let winnerPayload = System.Text.UTF8Encoding(false).GetBytes("""[{"winner":true}]""" + "\n")
             let winnerHash = SHA256.HashData winnerPayload |> Convert.ToHexStringLower
             let loserExit =
                 runWithBeforePublish ignore ignore (fun _ -> publishNewFile raceOutput winnerPayload) runs thresholds [ "win-x64" ] raceOutput
             let concurrentExclusive =
                 loserExit = 1
                 && File.Exists raceOutput
                 && sha256File raceOutput = winnerHash
             clean && overlapThresholds && overlapReport && overlapOutput && stagedClean && concurrentExclusive),
            "existing output, input path, or concurrent publisher is refused without modifying or deleting existing files"
          "trx-counts.provenance", sidecarProofs (), "filtered reports reject mixed attempts, wrong jobs or RIDs, replayed digests and substituted bytes" ]