namespace Ghcp.Harness

module FilterOutcome =
    type SuiteOutcome =
        | SuitePassed
        | SuiteUnmatched
        | SuiteFailed

    let suite (filter: string option) (capture: ProcCapture) : SuiteOutcome =
        match capture.ExitCode with
        | 0 -> SuitePassed
        | 8 when filter.IsSome -> SuiteUnmatched
        | _ -> SuiteFailed

    let unmatched (filter: string) : int =
        System.Console.Out.WriteLine(sprintf "0 cases matched filter '%s'" filter)
        1
