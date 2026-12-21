namespace Ghcp.Harness

module TrxCounters =

    open System
    open System.Collections.Generic
    open System.Globalization
    open System.IO
    open System.IO.Enumeration
    open System.Reflection.Metadata
    open System.Text.Json
    open System.Xml
    open System.Xml.Linq

    let private ns = XNamespace.Get "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"

    let tier1Rids = [ "win-x64"; "linux-x64"; "osx-arm64" ]

    type Counters =
        { Total: int
          Passed: int
          Failed: int }

    type ResultRecord =
        { ClassName: TypeName
          CodeBase: string
          MethodName: string
          Outcome: string }

    type Report = { Counters: Counters; Executed: ResultRecord array }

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

    let private readTestRun (path: string) =
        use reader = XmlReader.Create(path, XmlReaderSettings(DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null))
        let root = XDocument.Load(reader).Root
        if isNull root || root.Name <> ns + "TestRun" then invalid "TRX has no TestRun root element: %s" path
        root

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

        counters, totals

    /// Reads TestRun/ResultSummary/Counters. Invalid input or a failed test is an Error.
    let read (path: string) : Result<Counters, string> =
        if not (File.Exists path) then
            Error(sprintf "TRX file not found: %s" path)
        else
            try
                let _, counters = readTestRun path |> readCounterSummary path
                if counters.Failed > 0 then
                    Error(sprintf "TRX reports %d failed test(s): %s" counters.Failed path)
                else
                    Ok counters
            with
            | :? InvalidDataException as ex -> Error ex.Message
            | :? XmlException as ex -> Error(sprintf "TRX is not valid XML: %s: %s" path ex.Message)
            | :? IOException as ex -> Error(sprintf "TRX cannot be read: %s: %s" path ex.Message)

    let passed (path: string) : Result<int, string> =
        read path |> Result.map (fun counters -> counters.Passed)

    let private parseClassName path (value: string) =
        let mutable name = Unchecked.defaultof<TypeName>
        if not (TypeName.TryParse(value.AsSpan(), &name)) || not name.IsSimple || not (isNull name.AssemblyName) then
            invalid "%s: invalid TRX test class name %s" path value
        name

    let readReport (path: string) : Report =
        let root = readTestRun path
        let countersElement, counters = readCounterSummary path root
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

        { Counters = counters; Executed = executed.ToArray() }

    let failure threshold counters =
        if counters.Total = 0 then Some "no tests matched the filter"
        elif counters.Failed > 0 then Some(sprintf "%d tests failed" counters.Failed)
        elif counters.Passed < threshold then Some(sprintf "%d passed, expected at least %d" counters.Passed threshold)
        else None

    let private pathSegment path (value: string) =
        if String.IsNullOrWhiteSpace value then invalid "%s has an empty path segment" path
        // An NCName permits the dots and hyphens used by project and RID names, but not traversal or separators.
        XmlConvert.VerifyNCName value

    let private thresholds (path: string) =
        use stream = File.OpenRead path
        use doc = JsonDocument.Parse stream
        let seen = HashSet<string * string>()
        let rows =
            [| for row in doc.RootElement.EnumerateArray() do
                   let name = pathSegment path (row.GetProperty("class").GetString())
                   let project = pathSegment path (row.GetProperty("project").GetString())
                   let threshold = row.GetProperty("threshold").GetInt32()
                   if not (threshold > 0 && seen.Add((project, name))) then
                       invalid "%s: invalid or duplicate threshold for %s/%s" path project name
                   yield name, project, threshold |]
        if rows.Length = 0 then invalid "%s: no threshold rows" path
        rows

    let private fileRoot = Uri("file:///")

    let private matchesPattern (pattern: string) (name: string) =
        FileSystemName.MatchesSimpleExpression(pattern.AsSpan(), name.AsSpan(), ignoreCase = false)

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

    let private validateReport path project (classNamePattern: string) (report: Report) =
        let pattern = classNamePattern + "*"
        for result in report.Executed do
            requireProject path project result
            if not (matchesPattern pattern (declaringClass result.ClassName).Name) then
                invalid "%s: executed test class %s is outside the requested filter %s" path result.ClassName.FullName pattern

    let private runWith reportError (directory: string) (thresholdPath: string) (expectedRids: string list) (outputPath: string) =
        try
            let rules = thresholds thresholdPath
            let expected = expectedRids |> List.distinct |> List.sort

            if expected.IsEmpty then invalid "expected RID set is empty"

            for rid in expected do
                pathSegment directory rid |> ignore

            let rows =
                [| for name, project, threshold in rules do
                       for rid in expected do
                           let path = Path.Combine(directory, project, rid, name + ".trx")
                           if not (File.Exists path) then invalid "missing TRX %s" path

                           let report = readReport path
                           validateReport path project name report

                           yield {| ``class`` = name; project = project; rid = rid; total = report.Counters.Total
                                    passed = report.Counters.Passed; failed = report.Counters.Failed; threshold = threshold |},
                                 failure threshold report.Counters |]

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath outputPath)) |> ignore
            let options = JsonSerializerOptions(WriteIndented = true, NewLine = "\n")
            File.WriteAllText(outputPath, JsonSerializer.Serialize(Array.map fst rows, options) + "\n")

            for row, error in rows do
                match error with
                | Some reason -> reportError (sprintf "FAIL %s/%s/%s: %s" row.project row.rid row.``class`` reason)
                | None -> ()

            if Array.exists (snd >> Option.isSome) rows then 1 else 0
        with
        | error when (error :? InvalidDataException || error :? IOException || error :? XmlException || error :? JsonException
                      || error :? InvalidOperationException || error :? KeyNotFoundException || error :? FormatException) ->
            reportError (sprintf "FAIL trx-counts: %s" error.Message)
            1

    let run directory thresholdPath outputPath = runWith (eprintfn "%s") directory thresholdPath tier1Rids outputPath

    let proofs root =
        let directory = Path.Combine(root, "count-proof")
        let runs = Path.Combine(directory, "counts")
        let classDirectory = Path.Combine(runs, "Ghcp.CodecTests", "win-x64")
        Directory.CreateDirectory classDirectory |> ignore
        let thresholds = Path.Combine(directory, "thresholds.json")
        let output = Path.Combine(directory, "counts.json")
        let report = Path.Combine(classDirectory, "Sample.trx")
        File.WriteAllText(thresholds, """[{"class":"Sample","project":"Ghcp.CodecTests","threshold":2}]""")

        let trx codeBase className outcomes total passed failed executionOffset =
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

            sprintf """<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><TestDefinitions>%s</TestDefinitions><Results>%s</Results><ResultSummary><Counters total="%d" passed="%d" failed="%d"/></ResultSummary></TestRun>""" definitions results total passed failed

        let windowsAssembly = @"C:\test\artifacts\Ghcp.CodecTests.dll"
        let sampleClass = "Ghcp.CodecTests.Platform.SampleTests"
        let execute codeBase className total passed failed =
            let outcomes = List.replicate passed "Passed" @ List.replicate failed "Failed"
            File.WriteAllText(report, trx codeBase className outcomes total passed failed 0)
            runWith ignore runs thresholds [ "win-x64" ] output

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
        [ "trx-counts.below-threshold", clean && plant sampleClass 1 1 0 = 1, "one pass is below the threshold of two"
          "trx-counts.failed", clean && plant sampleClass 3 2 1 = 1, "one failure invalidates a run that meets its threshold"
          "trx-counts.zero-match", clean && plant sampleClass 0 0 0 = 1, "zero total invalidates a filtered run"
          "trx-counts.missing-rid", clean && plant sampleClass 2 2 0 = 0
            && runWith ignore runs thresholds [ "win-x64"; "linux-x64" ] output = 1, "a missing tier-1 RID fails"
          "trx-counts.class-scope", clean && plant "Ghcp.CodecTests.SampleNamespace.OtherTests" 2 2 0 = 1,
            "the class (not its namespace) must match the filter"
          "trx-counts.project-scope", clean && plant "Ghcp.HostTests.SampleTests" 2 2 0 = 1
            && execute "/test/artifacts/Ghcp.HostTests.dll" sampleClass 2 2 0 = 1, "both the class and assembly must belong to the project"
          "trx-counts.counter-mismatch", clean && rejects mismatchedCounters && rejects mismatchedOutcome, "a forged Counters summary fails validation"
          "trx-counts.execution-mismatch", clean && rejects mismatchedExecution, "a result executionId must match its UnitTest Execution id" ]