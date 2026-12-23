namespace Ghcp.Harness

module TestTrx =

    open System

    type TrxResult =
        { ClassName: string
          TestName: string
          MethodName: string
          Outcome: string
          Message: string
          TestId: string }

    type TrxSummary =
        { Total: int
          Executed: int
          Passed: int
          Failed: int
          Results: TrxResult list }

    let read (path: string) : Result<TrxSummary, string> =
        TrxCounters.readReport path
        |> Result.map (fun report ->
            { Total = report.Counters.Total
              Executed = report.Executed
              Passed = report.Counters.Passed
              Failed = report.Counters.Failed
              Results =
                [ for result in report.Results ->
                      { ClassName = result.ClassName.FullName
                        TestName = result.TestName
                        MethodName = result.MethodName
                        Outcome = result.Outcome
                        Message = result.Message
                        TestId = result.TestId } ] })

    let fullName (result: TrxResult) : string =
        if String.IsNullOrEmpty result.ClassName then result.TestName
        else result.ClassName + "." + result.TestName

    let failedNames (summary: TrxSummary) : string list =
        [ for result in summary.Results do
              if String.Equals(result.Outcome, "Failed", StringComparison.Ordinal) then
                  yield fullName result ]

    let passedNames (summary: TrxSummary) : string list =
        [ for result in summary.Results do
              if String.Equals(result.Outcome, "Passed", StringComparison.Ordinal) then
                  yield fullName result ]

    let hasFailed (summary: TrxSummary) (name: string) : bool =
        summary.Results
        |> List.exists (fun result ->
            String.Equals(result.Outcome, "Failed", StringComparison.Ordinal)
            && String.Equals(fullName result, name, StringComparison.Ordinal))

    let hasPassed (summary: TrxSummary) (name: string) : bool =
        summary.Results
        |> List.exists (fun result ->
            String.Equals(result.Outcome, "Passed", StringComparison.Ordinal)
            && String.Equals(fullName result, name, StringComparison.Ordinal))

    let hasName (summary: TrxSummary) (name: string) : bool =
        summary.Results
        |> List.exists (fun result -> String.Equals(fullName result, name, StringComparison.Ordinal))

    /// Per-result signature inputs sorted as required for duplicate-output comparison.
    let signature (summary: TrxSummary) : string =
        summary.Results
        |> List.map (fun result -> result.ClassName, result.TestName, result.Outcome, result.Message)
        |> List.sortWith (fun left right -> compare left right)
        |> List.map (fun (className, testName, outcome, message) ->
            String.Join("\u001f", [| className; testName; outcome; message |]))
        |> fun parts -> String.Join("\u001e", parts)
