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

        let document (counters: string) =
            sprintf
                "<?xml version=\"1.0\" encoding=\"utf-8\"?><TestRun xmlns=\"http://microsoft.com/schemas/VisualStudio/TeamTest/2010\"><ResultSummary outcome=\"Completed\">%s</ResultSummary></TestRun>"
                counters

        try
            let passing = write "passing.trx" (document "<Counters total=\"5\" executed=\"5\" passed=\"5\" failed=\"0\" />")
            let failed = write "failed.trx" (document "<Counters total=\"5\" executed=\"5\" passed=\"4\" failed=\"1\" />")
            let missingCounters = write "missing-counters.trx" (document "")
            let nonInteger = write "non-integer.trx" (document "<Counters total=\"5\" passed=\"many\" failed=\"0\" />")
            let failedNamesPath =
                write "failed-result.trx"
                    """<?xml version="1.0" encoding="utf-8"?><TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results><UnitTestResult testId="1" executionId="1" outcome="Failed" testName="Sample.FailedTest" /></Results></TestRun>"""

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
            let missingFile = TrxCounters.read (Path.Combine(directory, "missing.trx"))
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
              ("trx-counters.failed-names", failedNamesOk, namesDetail failedNamesResult) ]
        finally
            if Directory.Exists directory then
                Directory.Delete(directory, recursive = true)
