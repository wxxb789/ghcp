namespace Ghcp.Harness

module SelfTestTrx =

    open System
    open System.IO

    let cases () : (string * bool * string) list =
        let directory = Path.Combine(Path.GetTempPath(), "ghcp-selftest-trx-" + Guid.NewGuid().ToString("N"))
        Directory.CreateDirectory directory |> ignore

        let write (name: string) (content: string) : string =
            let path = Path.Combine(directory, name)
            File.WriteAllText(path, content)
            path

        let document (testElements: string) (counters: string) =
            sprintf
                "<?xml version=\"1.0\" encoding=\"utf-8\"?><TestRun xmlns=\"http://microsoft.com/schemas/VisualStudio/TeamTest/2010\">%s<ResultSummary outcome=\"Completed\">%s</ResultSummary></TestRun>"
                testElements
                counters

        let summary = document ""

        let report (outcome: string) =
            document
                (sprintf """<TestDefinitions><UnitTest id="1"><Execution id="1" /><TestMethod className="Sample.Tests" codeBase="Sample.dll" name="Run" /></UnitTest></TestDefinitions><Results><UnitTestResult testId="1" executionId="1" outcome="%s" /></Results>""" outcome)

        try
            let passing = write "passing.trx" (summary "<Counters total=\"5\" executed=\"5\" passed=\"5\" failed=\"0\" />")
            let failed = write "failed.trx" (summary "<Counters total=\"5\" executed=\"5\" passed=\"4\" failed=\"1\" />")
            let missingCounters = write "missing-counters.trx" (summary "")
            let nonInteger = write "non-integer.trx" (summary "<Counters total=\"5\" passed=\"many\" failed=\"0\" />")
            let failedNamesPath =
                write "failed-result.trx"
                    """<?xml version="1.0" encoding="utf-8"?><TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results><UnitTestResult testId="1" executionId="1" outcome="Failed" testName="Sample.FailedTest" /></Results></TestRun>"""
            let completed = write "completed.trx" (report "Passed" """<Counters total="1" passed="1" failed="0" />""")
            let truncated = write "truncated.trx" (report "Passed" """<Counters total="2" passed="1" failed="0" />""")
            let inflated = write "inflated.trx" (report "Passed" """<Counters total="2" passed="2" failed="0" />""")
            let incomplete = write "incomplete.trx" (report "NotExecuted" """<Counters total="1" passed="0" failed="0" notExecuted="1" />""")

            let detail (result: Result<TrxCounters.Counters, string>) =
                match result with
                | Ok counters -> sprintf "ok total=%d passed=%d failed=%d" counters.Total counters.Passed counters.Failed
                | Error message -> "error: " + message

            let passResult = TrxCounters.read passing
            let passOk =
                match passResult, TrxCounters.passed passing with
                | Ok counters, Ok passed -> counters = { Total = 5; Passed = 5; Failed = 0 } && passed = 5
                | _ -> false
            let failedResult = TrxCounters.read failed
            let missingResult = TrxCounters.read missingCounters
            let nonIntegerResult = TrxCounters.read nonInteger
            let missing = Path.Combine(directory, "missing.trx")
            let missingFile = TrxCounters.read missing
            let missingCompleted = TrxCounters.readCompleted missing
            let completedResult = TrxCounters.readCompleted completed
            let truncatedResult = TrxCounters.readCompleted truncated
            let inflatedResult = TrxCounters.readCompleted inflated
            let incompleteResult = TrxCounters.readCompleted incomplete
            let failedNamesResult = TrxCounters.failedTestNames failedNamesPath
            let failedNamesOk =
                match failedNamesResult with
                | Ok [ "Sample.FailedTest" ] -> true
                | _ -> false

            let namesDetail (result: Result<string list, string>) =
                match result with
                | Ok names -> "ok: " + String.concat ", " names
                | Error message -> "error: " + message

            [ ("trx-counters.pass", passOk, detail passResult)
              ("trx-counters.failed", Result.isError failedResult, detail failedResult)
              ("trx-counters.missing-counters", Result.isError missingResult, detail missingResult)
              ("trx-counters.non-integer", Result.isError nonIntegerResult, detail nonIntegerResult)
              ("trx-counters.missing-file", Result.isError missingFile, detail missingFile)
              ("trx-counters.completed-missing-file", Result.isError missingCompleted, detail missingCompleted)
              ("trx-counters.completed", completedResult = Ok { Total = 1; Passed = 1; Failed = 0 }, detail completedResult)
              ("trx-counters.truncated", Result.isError truncatedResult && Result.isError inflatedResult,
               detail truncatedResult + "; " + detail inflatedResult)
              ("trx-counters.incomplete", Result.isError incompleteResult, detail incompleteResult)
              ("trx-counters.failed-names", failedNamesOk, namesDetail failedNamesResult) ]
        finally
            if Directory.Exists directory then
                Directory.Delete(directory, recursive = true)
