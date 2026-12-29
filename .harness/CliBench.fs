namespace Ghcp.Harness

module CliBench =

    open System

    let private printOutcome (label: string) (passed: bool) (lines: string list) : int =
        for line in lines do
            Console.Out.WriteLine line

        Console.Out.WriteLine(if passed then label + ": PASS" else label + ": FAIL")
        if passed then 0 else 1

    let private guarded (label: string) (what: string) (run: unit -> bool * string list) : int =
        try
            let passed, lines = run ()
            printOutcome label passed lines
        with ex ->
            Console.Error.WriteLine(what + " failed: " + ex.Message)
            1

    let macro (root: string) options : int =
        guarded "BENCH" "bench macro" (fun () ->
            let outcome = BenchMacroRun.run root options
            outcome.Passed, outcome.Lines)

    let profile (root: string) options : int =
        guarded "BENCH-PROFILE" "bench profile" (fun () ->
            let outcome = BenchProfileRun.run root options
            outcome.Passed, outcome.Lines)

    let coldStart (root: string) options : int =
        guarded "BENCH-COLD-START" "bench cold-start" (fun () ->
            let outcome = BenchColdStart.run root options
            outcome.Passed, outcome.Lines)

    let size (root: string) options : int =
        guarded "BENCH-SIZE" "bench size" (fun () ->
            let outcome = BenchSize.run root options
            outcome.Passed, outcome.Lines)

    let equivalence (root: string) scenario json skipPublish : int =
        try
            BenchEquivalence.run root scenario json skipPublish
        with ex ->
            Console.Error.WriteLine("bench equivalence failed: " + ex.Message)
            1
