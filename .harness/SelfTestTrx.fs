namespace Ghcp.Harness

module SelfTestTrx =

    open System
    open System.IO
    open System.Text.Json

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

        let skippedReport (className: string) (methodName: string) =
            document
                (sprintf
                    """<TestDefinitions><UnitTest id="1"><Execution id="1" /><TestMethod className="Sample.Tests" codeBase="Sample.dll" name="Run" /></UnitTest><UnitTest id="2"><Execution id="2" /><TestMethod className="%s" codeBase="Sample.dll" name="%s" /></UnitTest></TestDefinitions><Results><UnitTestResult testId="1" executionId="1" outcome="Passed" /><UnitTestResult testId="2" executionId="2" outcome="NotExecuted" /></Results>"""
                    className
                    methodName)
                """<Counters total="2" executed="1" passed="1" failed="0" notExecuted="1" />"""

        /// A one-pass report whose ResultSummary declares the given run outcome.
        let summarised (summaryOutcome: string) (counters: string) =
            sprintf
                "<?xml version=\"1.0\" encoding=\"utf-8\"?><TestRun xmlns=\"http://microsoft.com/schemas/VisualStudio/TeamTest/2010\">%s<ResultSummary outcome=\"%s\">%s</ResultSummary></TestRun>"
                (sprintf
                    """<TestDefinitions><UnitTest id="1"><Execution id="1" /><TestMethod className="Sample.Tests" codeBase="Sample.dll" name="Run" /></UnitTest></TestDefinitions><Results><UnitTestResult testId="1" executionId="1" outcome="Passed" /></Results>""")
                summaryOutcome
                counters

        try
            let passing = write "passing.trx" (summary "<Counters total=\"5\" executed=\"5\" passed=\"5\" failed=\"0\" />")
            let failed = write "failed.trx" (summary "<Counters total=\"5\" executed=\"5\" passed=\"4\" failed=\"1\" />")
            let missingCounters = write "missing-counters.trx" (summary "")
            let nonInteger = write "non-integer.trx" (summary "<Counters total=\"5\" passed=\"many\" failed=\"0\" />")
            let failedNamesPath =
                write "failed-result.trx"
                    """<?xml version="1.0" encoding="utf-8"?><TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results><UnitTestResult testId="1" executionId="1" outcome="Failed" testName="Sample.FailedTest"><Output><ErrorInfo><Message>boom</Message></ErrorInfo></Output></UnitTestResult></Results></TestRun>"""
            let completed = write "completed.trx" (report "Passed" """<Counters total="1" executed="1" passed="1" failed="0" />""")
            let truncated = write "truncated.trx" (report "Passed" """<Counters total="2" executed="1" passed="1" failed="0" />""")
            let inflated = write "inflated.trx" (report "Passed" """<Counters total="2" executed="2" passed="2" failed="0" />""")
            let incomplete =
                write "incomplete.trx" (report "NotExecuted" """<Counters total="1" executed="0" passed="0" failed="0" notExecuted="1" />""")
            let aborted = write "aborted.trx" (summarised "Aborted" """<Counters total="1" executed="1" passed="1" failed="0" />""")
            let abortedCounters =
                write "aborted-counters.trx" (summarised "Completed" """<Counters total="1" executed="0" passed="1" failed="0" />""")
            let platformSkipped =
                write "platform-skipped.trx"
                    (skippedReport "Ghcp.CodecTests.Platform.WinRtAbiTests" "ConstantsAgreeWithWinMetadata")
            let parameterizedSkipped =
                write "parameterized-skipped.trx"
                    (document
                        """<TestDefinitions><UnitTest id="1"><Execution id="1" /><TestMethod className="Sample.Tests" codeBase="Sample.dll" name="Run" /></UnitTest><UnitTest id="2"><Execution id="2" /><TestMethod className="Ghcp.CodecTests.Platform.MsalRuntimeLoaderFailureTests" codeBase="Sample.dll" name="LoaderRejectsTamperedOrInvalidImages" /></UnitTest><UnitTest id="3"><Execution id="3" /><TestMethod className="Ghcp.CodecTests.Platform.MsalRuntimeLoaderFailureTests" codeBase="Sample.dll" name="LoaderRejectsTamperedOrInvalidImages" /></UnitTest></TestDefinitions><Results><UnitTestResult testId="1" executionId="1" outcome="Passed" /><UnitTestResult testId="2" executionId="2" outcome="NotExecuted" /><UnitTestResult testId="3" executionId="3" outcome="NotExecuted" /></Results>"""
                        """<Counters total="3" executed="1" passed="1" failed="0" notExecuted="2" />""")
            let unixOnlySkipped =
                write "unix-only-skipped.trx"
                    (skippedReport "Ghcp.HostTests.MsalRuntimeUnsupportedCliTests" "InstallOnUnsupportedPlatformExitsOneWithoutDownloading")
            let unexpectedSkipped = write "unexpected-skipped.trx" (skippedReport "Sample.Tests" "Other")
            let mixed =
                write "mixed.trx"
                    (document
                        """<TestDefinitions><UnitTest id="1"><Execution id="1" /><TestMethod className="Ghcp.CodecTests.SampleTests" codeBase="Ghcp.CodecTests.dll" name="A" /></UnitTest><UnitTest id="2"><Execution id="2" /><TestMethod className="Ghcp.CodecTests.SampleOtherTests" codeBase="Ghcp.CodecTests.dll" name="B" /></UnitTest><UnitTest id="3"><Execution id="3" /><TestMethod className="Ghcp.CodecTests.OtherTests" codeBase="Ghcp.CodecTests.dll" name="C" /></UnitTest><UnitTest id="4"><Execution id="4" /><TestMethod className="Ghcp.CodecTests.OtherTests" codeBase="Ghcp.CodecTests.dll" name="D" /></UnitTest></TestDefinitions><Results><UnitTestResult testId="1" executionId="1" outcome="Passed" /><UnitTestResult testId="2" executionId="2" outcome="Passed" /><UnitTestResult testId="3" executionId="3" outcome="Passed" /><UnitTestResult testId="4" executionId="4" outcome="Failed" /></Results>"""
                        """<Counters total="4" executed="4" passed="3" failed="1" />""")

            let detail (result: Result<TrxCounters.Counters, string>) =
                match result with
                | Ok counters -> sprintf "ok total=%d passed=%d failed=%d" counters.Total counters.Passed counters.Failed
                | Error message -> "error: " + message

            let completionDetail (result: Result<TrxCounters.Completion, string>) =
                match result with
                | Ok completion ->
                    sprintf "ok total=%d passed=%d failed=%d skipped=%s"
                        completion.Counters.Total completion.Counters.Passed completion.Counters.Failed
                        (completion.Skipped |> Map.toSeq |> Seq.map (fun (k, v) -> sprintf "%s=%d" k v) |> String.concat ", ")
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
            let missingCompleted = TrxCounters.readCompleted "win-x64" missing
            let completedResult = TrxCounters.readCompleted "win-x64" completed
            let truncatedResult = TrxCounters.readCompleted "win-x64" truncated
            let inflatedResult = TrxCounters.readCompleted "win-x64" inflated
            let incompleteResult = TrxCounters.readCompleted "win-x64" incomplete
            let abortedResult = TrxCounters.readCompleted "win-x64" aborted
            let abortedCountersResult = TrxCounters.readCompleted "win-x64" abortedCounters
            let platformSkipResult = TrxCounters.readCompleted "linux-x64" platformSkipped
            let parameterizedSkipResult = TrxCounters.readCompleted "linux-x64" parameterizedSkipped
            let unixOnlySkipOnWindows = TrxCounters.readCompleted "win-x64" unixOnlySkipped
            let platformSkipOnWindows = TrxCounters.readCompleted "win-x64" platformSkipped
            let unexpectedSkipResult = TrxCounters.readCompleted "linux-x64" unexpectedSkipped
            let failedNamesResult = TrxCounters.failedTestNames failedNamesPath
            let failedNamesOk =
                match failedNamesResult with
                | Ok [ "Sample.FailedTest", "boom" ] -> true
                | _ -> false
            let derived =
                match TrxCounters.readReport mixed with
                | Ok report ->
                    let sample = TrxCountsDerived.filteredCounters "Ghcp.CodecTests" "Sample" report
                    let other = TrxCountsDerived.filteredCounters "Ghcp.CodecTests" "Other" report
                    let absent = TrxCountsDerived.filteredCounters "Ghcp.CodecTests" "Absent" report
                    sample
                    |> Result.bind (fun (selected, counters) ->
                        if counters = { Total = 2; Passed = 2; Failed = 0 }
                           && (TrxCounters.failure 2 counters).IsNone
                           && (TrxCounters.failure 3 counters).IsSome then
                            let derivedPath = Path.Combine(directory, "derived.trx")
                            TrxCountsDerived.writeDerivedReport derivedPath selected

                            match TrxCounters.readReport derivedPath with
                            | Ok derivedReport
                                when derivedReport.Counters = counters
                                     && derivedReport.SummaryOutcome = "Completed"
                                     && derivedReport.Executed = counters.Passed
                                     && derivedReport.Results.Length = 2 ->
                                Ok()
                            | Ok _ -> Error "derived report counters"
                            | Error message -> Error message
                        else
                            Error "sample counters")
                    |> Result.bind (fun () ->
                        match other, absent with
                        | Ok(_, failed), Ok(_, empty) ->
                            if (TrxCounters.failure 1 failed).IsSome
                               && (TrxCounters.failure 1 empty).IsSome then
                                Ok()
                            else
                                Error "failed or empty counters"
                        | _ -> Error "unexpected result")
                    |> Result.isOk
                | Error _ -> false

            let namesDetail (result: Result<(string * string) list, string>) =
                match result with
                | Ok names -> "ok: " + (names |> List.map (fun (name, message) -> name + " " + message) |> String.concat ", ")
                | Error message -> "error: " + message

            // One plant per rejected shape: a duplicated (project, class) row and a non-positive threshold.
            let duplicateThresholds =
                write
                    "duplicate-thresholds.json"
                    """[{"class":"Sample","project":"Ghcp.CodecTests","threshold":2},{"class":"Sample","project":"Ghcp.CodecTests","threshold":2}]"""
            let zeroThresholds =
                write "zero-thresholds.json" """[{"class":"Sample","project":"Ghcp.CodecTests","threshold":0}]"""

            // The predicate itself: the message is deterministic, so the case compares it ordinally.
            let rejectedMessage (path: string) =
                use document = JsonDocument.Parse(File.ReadAllText path)
                try
                    TrxCounters.parseThresholds path document.RootElement |> ignore
                    None
                with :? InvalidDataException as error ->
                    Some error.Message

            let invalidShape path =
                sprintf "%s: invalid or duplicate threshold for %s/%s" path "Ghcp.CodecTests" "Sample"

            // The entry-point half is deliberately not called here: `TrxCounters.run` reports through
            // `eprintfn`, and `cli.blank-filter` builds this case list in an isolated tree that requires an
            // empty stderr for an unrelated filter. The predicate above is the kill either way, and the run's
            // exit-1/no-output shape is the `trx-counts` step's own contract.
            let shapeOk =
                rejectedMessage duplicateThresholds = Some(invalidShape duplicateThresholds)
                && rejectedMessage zeroThresholds = Some(invalidShape zeroThresholds)

            let shapeDetail =
                sprintf "duplicate=%A zero=%A" (rejectedMessage duplicateThresholds) (rejectedMessage zeroThresholds)

            [ ("trx-counters.pass", passOk, detail passResult)
              ("trx-counters.failed", Result.isError failedResult, detail failedResult)
              ("trx-counters.missing-counters", Result.isError missingResult, detail missingResult)
              ("trx-counters.non-integer", Result.isError nonIntegerResult, detail nonIntegerResult)
              ("trx-counters.missing-file", Result.isError missingFile, detail missingFile)
              ("trx-counters.completed-missing-file", Result.isError missingCompleted, completionDetail missingCompleted)
              ("trx-counters.completed",
               completedResult = Ok { Counters = { Total = 1; Passed = 1; Failed = 0 }; Skipped = Map.empty },
               completionDetail completedResult)
              ("trx-counters.truncated", Result.isError truncatedResult && Result.isError inflatedResult,
               completionDetail truncatedResult + "; " + completionDetail inflatedResult)
              ("trx-counters.incomplete", Result.isError incompleteResult, completionDetail incompleteResult)
              ("trx-counters.aborted-run", Result.isError abortedResult, completionDetail abortedResult)
              ("trx-counters.aborted-counters", Result.isError abortedCountersResult, completionDetail abortedCountersResult)
              ("trx-counters.allowed-skip",
               platformSkipResult = Ok { Counters = { Total = 2; Passed = 1; Failed = 0 }
                                         Skipped = Map.ofList [ ("Ghcp.CodecTests.Platform.WinRtAbiTests.ConstantsAgreeWithWinMetadata", 1) ] }
               && parameterizedSkipResult = Ok { Counters = { Total = 3; Passed = 1; Failed = 0 }
                                                 Skipped = Map.ofList [ ("Ghcp.CodecTests.Platform.MsalRuntimeLoaderFailureTests.LoaderRejectsTamperedOrInvalidImages", 2) ] }
               && unixOnlySkipOnWindows = Ok { Counters = { Total = 2; Passed = 1; Failed = 0 }
                                               Skipped = Map.ofList [ ("Ghcp.HostTests.MsalRuntimeUnsupportedCliTests.InstallOnUnsupportedPlatformExitsOneWithoutDownloading", 1) ] },
               sprintf "linux=%s; param=%s; win=%s"
                   (completionDetail platformSkipResult)
                   (completionDetail parameterizedSkipResult)
                   (completionDetail unixOnlySkipOnWindows))
              ("trx-counters.unexpected-skip",
               Result.isError platformSkipOnWindows && Result.isError unexpectedSkipResult,
               completionDetail platformSkipOnWindows + "; " + completionDetail unexpectedSkipResult)
              ("trx-counters.failed-names", failedNamesOk, namesDetail failedNamesResult)
              ("trx-counts.gate-trx-derived",
               derived,
               "one full-suite TRX yields class-prefix counters, and failed or zero-match subsets still fail")
              ("trx-counts.threshold-shape", shapeOk, shapeDetail) ]
        finally
            if Directory.Exists directory then
                Directory.Delete(directory, recursive = true)
