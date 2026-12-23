namespace Ghcp.Harness

module TrxCounters =

    open System
    open System.Collections.Generic
    open System.Globalization
    open System.IO
    open System.IO.Enumeration
    open System.Reflection.Metadata
    open System.Security.Cryptography
    open System.Text.Json
    open System.Xml
    open System.Xml.Linq

    let private ns = XNamespace.Get "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"

    let tier1Rids = [ "win-x64"; "linux-x64"; "osx-arm64" ]

    let private matchesPattern (pattern: string) (name: string) =
        FileSystemName.MatchesSimpleExpression(pattern.AsSpan(), name.AsSpan(), ignoreCase = false)

    /// The one test a non-Windows host legitimately reports as skipped: it reads Windows metadata.
    let private nonWindowsSkipped = set [ "Ghcp.CodecTests.Platform.WinRtAbiTests.ConstantsAgreeWithWinMetadata" ]

    /// True only for that test on a non-Windows host; every other non-passing result is a failure.
    let allowsSkip (rid: string) (fqn: string) =
        not (matchesPattern "win-*" rid) && nonWindowsSkipped.Contains fqn

    type Counters =
        { Total: int
          Passed: int
          Failed: int }

    type Completion =
        { Counters: Counters
          Skipped: Set<string> }

    type ResultRecord =
        { ClassName: TypeName
          CodeBase: string
          MethodName: string
          Outcome: string }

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
        if not (File.Exists path) then
            Error(sprintf "TRX file not found: %s" path)
        else
            try
                use reader = XmlReader.Create(path, xmlSettings ())
                let _, _, counters = readTestRun path reader |> readCounterSummary path
                Ok counters
            with
            | :? InvalidDataException as ex -> Error ex.Message
            | :? XmlException as ex -> Error(sprintf "TRX is not valid XML: %s: %s" path ex.Message)
            | :? IOException as ex -> Error(sprintf "TRX cannot be read: %s: %s" path ex.Message)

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

    /// Reads the testName values of UnitTestResult elements whose outcome is Failed.
    let failedTestNames (path: string) : Result<string list, string> =
        if not (File.Exists path) then
            Error(sprintf "TRX file not found: %s" path)
        else
            try
                use reader = XmlReader.Create(path, xmlSettings ())
                let root = readTestRun path reader
                let results = requireChild path root "Results"
                Ok
                    [ for result in results.Elements(ns + "UnitTestResult") do
                          let outcome = attribute path result "outcome"
                          if outcome = "Failed" then
                              yield attribute path result "testName" ]
            with
            | :? InvalidDataException as ex -> Error ex.Message
            | :? XmlException as ex -> Error(sprintf "TRX is not valid XML: %s: %s" path ex.Message)
            | :? IOException as ex -> Error(sprintf "TRX cannot be read: %s: %s" path ex.Message)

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

                executed.Add({ ClassName = className; CodeBase = codeBase; MethodName = methodName; Outcome = outcome })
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

    let private readReport (path: string) =
        use reader = XmlReader.Create(path, xmlSettings ())
        readTestRun path reader |> parseReport path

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

    /// Requires a consistent report whose every result is a pass, or the one non-Windows platform
    /// skip. The skipped set is returned so a JIT and an AOT run must agree on both the passing count
    /// and exactly which tests they skipped.
    let readCompleted (rid: string) (path: string) : Result<Completion, string> =
        if not (File.Exists path) then
            Error(sprintf "TRX file not found: %s" path)
        else
            try
                let report = readReport path
                let counters = report.Counters
                let skipped = HashSet<string>(StringComparer.Ordinal)
                let mutable unexpected = completionError path report

                for result in report.Results do
                    let fqn = result.ClassName.FullName + "." + result.MethodName

                    match result.Outcome with
                    | "Passed" -> ()
                    | "NotExecuted" when allowsSkip rid fqn -> skipped.Add fqn |> ignore
                    | outcome ->
                        if unexpected.IsNone then
                            unexpected <- Some(sprintf "%s: %s is %s" path fqn outcome)

                match unexpected with
                | Some message -> Error message
                | None when counters.Total = 0 -> Error(sprintf "%s: no tests were executed" path)
                | None when counters.Failed > 0 ->
                    Printf.ksprintf Error "%s: %d tests failed" path counters.Failed
                | None when counters.Passed = 0 -> Error(sprintf "%s: no tests were executed" path)
                | None when counters.Passed + skipped.Count <> counters.Total ->
                    Printf.ksprintf Error "%s: %d tests did not complete" path (counters.Total - counters.Passed - skipped.Count)
                | None -> Ok { Counters = counters; Skipped = Set.ofSeq skipped }
            with
            | :? InvalidDataException as ex -> Error ex.Message
            | :? XmlException as ex -> Error(sprintf "TRX is not valid XML: %s: %s" path ex.Message)
            | :? IOException as ex -> Error(sprintf "TRX cannot be read: %s: %s" path ex.Message)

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

    /// Runs each contract filter directly so the existing class-named TRX paths are unchanged.
    let capture root (directory: string) thresholdPath checkEgress =
        let origin = ciRun root
        let rid = Host.hostRuntimeIdentifier ()
        let job = Environment.GetEnvironmentVariable "GITHUB_JOB"
        if job <> "tier1" || not (List.contains rid tier1Rids) then
            invalid "filtered counts require a tier1 CI job; got %s/%s" job rid

        let directory = Path.GetFullPath(directory, root)
        for project, rules in thresholdProjects (thresholds thresholdPath) do
            let folder = Path.Combine(directory, project, rid)
            Directory.CreateDirectory folder |> ignore
            File.Delete(countOriginPath folder)
            let reports =
                [ for name, _, threshold in rules do
                      let report = Path.Combine(folder, name + ".trx")
                      File.Delete report
                      let egressDirectory = Path.Combine(root, "artifacts", "test-egress", "counts", project, rid, name)
                      if Directory.Exists egressDirectory then Directory.Delete(egressDirectory, recursive = true)
                      Directory.CreateDirectory egressDirectory |> ignore
                      let projectFile = Path.Combine("tests", project, project + ".csproj")
                      let filter = sprintf "/*/*/%s/*" (classPattern name)
                      // The tier-1 test gate already built both projects from the approved locked restore.
                      let result =
                          Proc.runCapture root
                              [ "TESTINGPLATFORM_TELEMETRY_OPTOUT", Some "1"; "GHCP_TEST_EGRESS_DIR", Some egressDirectory ]
                              (Some(TimeSpan.FromMinutes 5.0)) "dotnet"
                              [ "test"; projectFile; "-c"; "Release"; "--no-build"; "--no-restore"; "--results-directory"; folder
                                "--no-artifact-post-processing"; "--"; "--treenode-filter"; filter; "--report-trx"; "--report-trx-filename"; name + ".trx" ]
                      Proc.requireSuccess (sprintf "filtered count for %s/%s" project name) result
                      match checkEgress egressDirectory with
                      | Ok _ -> ()
                      | Error reason -> invalid "filtered count for %s/%s: %s" project name reason
                      let parsed = readReport report
                      validateReport report project name parsed
                      match completionError report parsed with
                      | Some reason -> invalid "filtered count for %s/%s: %s" project name reason
                      | None -> ()
                      match failure threshold parsed.Counters with
                      | None -> ()
                      | Some reason -> invalid "filtered count for %s/%s: %s" project name reason
                      yield name, sha256File report ]

            writeCountOrigin folder origin job rid project reports

        0

    let private runWith reportError requireAncestor (directory: string) (thresholdPath: string) (expectedRids: string list) (outputPath: string) =
        let stripExtendedPrefix (path: string) =
            if not (OperatingSystem.IsWindows()) then path
            else
                // Reject Windows extended/device path prefixes (\\?\ or \\.\) outright so two spellings
                // of the same file (C:\foo vs \\?\C:\foo) can never alias past the overlap check.
                // On Windows, FileInfo.LinkTarget and ResolveLinkTarget return paths as stored, while
                // Uri.TryCreate(path, UriKind.Absolute) rejects \\?\ and \\.\ device prefixes (returning
                // false) and parses regular drive/UNC paths into a file URI whose LocalPath matches
                // Path.GetFullPath (after unescaping any %xx sequences if spaces exist).
                let full = Path.GetFullPath path
                match Uri.TryCreate(full, UriKind.Absolute) with
                | true, uri when uri.IsFile && String.Equals(Path.GetFullPath uri.LocalPath, full, StringComparison.OrdinalIgnoreCase) -> full
                | _ -> invalid "extended or device path %s is not supported" path
        let canonicalPath (value: string) =
            let full = stripExtendedPrefix (Path.GetFullPath value)
            // Count symlink hops separately from ordinary parent-directory depth so a legitimate deep
            // path never hits a link limit, and reject any path containing a reparse point / symlink
            // component inside the input tree (or exceeding 40 total link hops on --out/--thresholds).
            let rec resolve (linkHops: int) (current: string) =
                let trimmed = Path.TrimEndingDirectorySeparator current
                let parentResolved, hopsAfterParent =
                    match Path.GetDirectoryName trimmed with
                    | null | "" -> trimmed, linkHops
                    | parent when String.Equals(parent, trimmed, StringComparison.Ordinal) -> trimmed, linkHops
                    | parent ->
                        let resolvedParent, nextHops = resolve linkHops parent
                        Path.Combine(resolvedParent, Path.GetFileName trimmed), nextHops
                let target =
                    let root = Path.GetPathRoot parentResolved
                    if String.Equals(parentResolved, root, StringComparison.OrdinalIgnoreCase) then
                        // Drive/filesystem roots (e.g. C:\ or /) are never reparse points; calling
                        // DirectoryInfo("C:\\").ResolveLinkTarget on Windows throws DirectoryNotFoundException.
                        null
                    elif File.Exists parentResolved then
                        // Resolve ONE hop at a time (returnFinalTarget = false) so linkHops counts
                        // every symlink hop accurately and parent symlinks are expanded before `..`.
                        FileInfo(parentResolved).LinkTarget
                    elif Directory.Exists parentResolved then
                        DirectoryInfo(parentResolved).LinkTarget
                    else
                        null
                match target with
                | null -> parentResolved, hopsAfterParent
                | linkTarget ->
                    if hopsAfterParent >= 40 then
                        invalid "path %s exceeded symbolic link resolution depth" value
                    // Resolve linkTarget segment by segment without prematurely folding `..` over a
                    // symlink component: join relative targets against parentResolved's directory,
                    // and recurse component-by-component on the raw segments.
                    let baseDir =
                        if Path.IsPathRooted linkTarget then ""
                        else
                            match Path.GetDirectoryName parentResolved with
                            | null -> ""
                            | parent -> parent
                    let combined =
                        if String.IsNullOrEmpty baseDir then linkTarget
                        else Path.Combine(baseDir, linkTarget)
                    resolveRaw (hopsAfterParent + 1) combined
            and resolveRaw (linkHops: int) (rawPath: string) =
                // Walk rawPath left-to-right one segment at a time so `pivot/../reports` resolves
                // `pivot` BEFORE applying `..`, matching POSIX kernel path resolution exactly.
                let root = Path.GetPathRoot rawPath
                let normalizedRoot =
                    if String.IsNullOrEmpty root then ""
                    else stripExtendedPrefix (Path.GetFullPath root)
                if String.IsNullOrEmpty normalizedRoot then
                    resolve linkHops (stripExtendedPrefix (Path.GetFullPath rawPath))
                else
                    // Split rawPath after root without String.Split (keep scrape-guard clean) by
                    // walking Path.GetDirectoryName / Path.GetFileName on the raw path itself.
                    let rec collectSegments (p: string) (acc: string list) =
                        let t = Path.TrimEndingDirectorySeparator p
                        if String.Equals(t, Path.TrimEndingDirectorySeparator normalizedRoot, StringComparison.OrdinalIgnoreCase) then acc
                        else
                            match Path.GetDirectoryName t with
                            | null | "" -> Path.GetFileName t :: acc
                            | parent when String.Equals(parent, t, StringComparison.Ordinal) -> acc
                            | parent -> collectSegments parent (Path.GetFileName t :: acc)
                    let segments = collectSegments rawPath []
                    let mutable current = normalizedRoot
                    let mutable hops = linkHops
                    for segment in segments do
                        if segment = "" || segment = "." then ()
                        elif segment = ".." then
                            match Path.GetDirectoryName (Path.TrimEndingDirectorySeparator current) with
                            | null | "" -> ()
                            | up -> current <- up
                        else
                            let next, nextHops = resolve hops (Path.Combine(current, segment))
                            current <- next
                            hops <- nextHops
                    current, hops
            let resolved, _ = resolve 0 full
            Path.TrimEndingDirectorySeparator resolved
        let pathComparison =
            if OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() then StringComparison.OrdinalIgnoreCase
            else StringComparison.Ordinal
        let samePath (a: string) (b: string) = String.Equals(a, b, pathComparison)
        let insideDirectory (dir: string) (file: string) =
            let rec walk (current: string) =
                if samePath dir current then true
                else
                    match Path.GetDirectoryName current with
                    | null | "" -> false
                    | parent when String.Equals(parent, current, StringComparison.Ordinal) -> false
                    | parent -> walk (Path.TrimEndingDirectorySeparator parent)
            walk file
        let mutable safeToDeleteOutput = false
        let mutable rawOutput = ""
        let deleteStaleOutput () =
            try
                if safeToDeleteOutput && rawOutput <> "" && File.Exists rawOutput then
                    File.Delete rawOutput
            with _ -> ()

        try
            let fullRawOutput = Path.GetFullPath outputPath
            let _ = stripExtendedPrefix fullRawOutput
            let outputAttributes =
                try File.GetAttributes fullRawOutput
                with
                | :? FileNotFoundException | :? DirectoryNotFoundException -> enum<FileAttributes> 0
            if (outputAttributes &&& FileAttributes.ReparsePoint) <> enum<FileAttributes> 0 then
                invalid "output path %s must not be a symbolic link" outputPath

            let fullOutput = canonicalPath outputPath
            let fullThresholds = canonicalPath thresholdPath
            let fullDirectory = canonicalPath directory
            if samePath fullOutput fullThresholds || insideDirectory fullDirectory fullOutput then
                invalid "output path %s overlaps an input path (%s / %s)" outputPath thresholdPath directory

            let ensureInputWithinTree (inputPath: string) =
                let canonicalInput = canonicalPath inputPath
                if samePath fullOutput canonicalInput then
                    invalid "output path %s overlaps input %s" outputPath inputPath
                if not (insideDirectory fullDirectory canonicalInput) then
                    invalid "input path %s resolves outside %s" inputPath directory
                canonicalInput

            let rules = thresholds fullThresholds
            let expected = expectedRids |> List.distinct |> List.sort

            if expected.IsEmpty then invalid "expected RID set is empty"

            for rid in expected do
                pathSegment directory rid |> ignore

            // Verify every input path stays inside fullDirectory and never aliases fullOutput BEFORE
            // enabling stale-output deletion, so a symlinked input pointing at --out can never cause
            // the error handler to delete that input!
            let originPaths = Dictionary<string * string, string>()
            let reportPaths = Dictionary<string * string * string, string>()
            for project, projectRules in thresholdProjects rules do
                for rid in expected do
                    let rawOrigin = countOriginPath (Path.Combine(fullDirectory, project, rid))
                    originPaths[(project, rid)] <- ensureInputWithinTree rawOrigin
                    for name, _, _ in projectRules do
                        let rawReport = Path.Combine(fullDirectory, project, rid, name + ".trx")
                        reportPaths[(project, rid, name)] <- ensureInputWithinTree rawReport

            rawOutput <- fullRawOutput
            safeToDeleteOutput <- true

            let mutable commonOrigin = None
            let origins = Dictionary<string * string, Dictionary<string, string>>()
            let digests = HashSet<string>(StringComparer.Ordinal)
            for project, projectRules in thresholdProjects rules do
                let expectedSuites = [ for name, _, _ in projectRules -> name ]
                for rid in expected do
                    let path = originPaths[(project, rid)]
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
                           let path = reportPaths[(project, rid, name)]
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
                deleteStaleOutput ()
                1
            else
                let outputDir =
                    match Path.GetDirectoryName fullRawOutput with
                    | null | "" -> "."
                    | parent ->
                        Directory.CreateDirectory parent |> ignore
                        parent
                let options = JsonSerializerOptions(WriteIndented = true, NewLine = "\n")
                // Write to a sibling temp file and atomically replace the directory entry so if --out
                // happens to be a hard link to an input file, the shared inode is NEVER truncated in place.
                let tempOutput = Path.Combine(outputDir, ".trx-counts-" + Guid.NewGuid().ToString("N") + ".tmp")
                try
                    File.WriteAllText(tempOutput, JsonSerializer.Serialize(Array.map fst rows, options) + "\n")
                    File.Move(tempOutput, fullRawOutput, overwrite = true)
                finally
                    if File.Exists tempOutput then
                        try File.Delete tempOutput with _ -> ()
                0
        with
        | error when (error :? InvalidDataException || error :? IOException || error :? XmlException || error :? JsonException
                      || error :? InvalidOperationException || error :? KeyNotFoundException || error :? FormatException
                      || error :? UnauthorizedAccessException || error :? ArgumentException || error :? NotSupportedException) ->
            deleteStaleOutput ()
            reportError (sprintf "FAIL trx-counts: %s" error.Message)
            1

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
            let outcomes = List.replicate passed "Passed" @ List.replicate failed "Failed"
            File.WriteAllText(report, trxRun summaryOutcome executed codeBase className outcomes total passed failed 0)
            writeCountOrigin classDirectory origin "tier1" "win-x64" "Ghcp.CodecTests" [ ("Sample", sha256File report) ]
            runWith ignore ignore runs thresholds [ "win-x64" ] output

        let execute codeBase className total passed failed =
            executeRun "Completed" (passed + failed) codeBase className total passed failed

        let plant = execute windowsAssembly
        let rejects (text: string) =
            File.WriteAllText(report, text)
            try
                readReport report |> ignore
                false
            with :? InvalidDataException -> true

        let clean = plant sampleClass 2 2 0 = 0
        let mismatchedCounters = trx windowsAssembly sampleClass [ "Passed" ] 1 2 0 0
        let mismatchedOutcome = trx windowsAssembly sampleClass [ "Passed" ] 1 0 0 0
        let mismatchedExecution = trx windowsAssembly sampleClass [ "Passed" ] 1 1 0 1
        let checkCounts rids = runWith ignore ignore runs thresholds rids output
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
            && not (File.Exists output), "a missing tier-1 RID fails and deletes any stale counts.json"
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
            clean
            && runWith ignore ignore runs thresholds [ "win-x64" ] thresholds = 1
            && File.Exists thresholds
            && runWith ignore ignore runs thresholds [ "win-x64" ] (Path.Combine(runs, "counts.json")) = 1,
            "output overlapping thresholds or input directory is rejected without deleting inputs"
          "trx-counts.provenance", sidecarProofs (), "filtered reports reject mixed attempts, wrong jobs or RIDs, replayed digests and substituted bytes" ]