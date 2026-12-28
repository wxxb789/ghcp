namespace Ghcp.Harness

module EvidenceMechanical =

    open System
    open System.IO

    type Claim =
        { GoalStem: string
          EvidencePath: string
          Line: int
          Test: string
          MutationCodes: string list }

    let private mechanicalRule = "MUT.mechanical-done-when"

    let private evidenceDoneWhenHeadings = [ "Done when"; "Done-when"; "Done when checks" ]

    let private evidenceMustFailHeadings =
        [ "Base-red proof"; "Base-red proofs"; "Base-red must-fail"; "Must-fail checks"; "Must-fail"; "Base-red" ]

    let private goalHeadings =
        [ "Verification and mechanical Done-when"; "Mechanical Done-when"; "Done when"; "Done-when" ]

    let private hasHeading (allowed: string list) (file: EvidenceResults.MdFile) =
        file.Headings
        |> List.exists (fun heading ->
            heading.Level = 2 && allowed |> List.exists (fun candidate -> String.Equals(heading.Text, candidate, StringComparison.OrdinalIgnoreCase)))

    let private thresholdClasses (root: string) (goalStem: string) (add: string -> int -> string -> unit) =
        let relative = EvidenceLifecycle.EvidenceDirectory + "/" + goalStem + "/count-thresholds.json"
        let full = Path.Combine(root, relative)

        if not (File.Exists full) then
            add relative 0 "missing count-thresholds.json for uncommitted mutation proofs"
            []
        else
            try
                TrxCounters.thresholds full |> Array.toList
            with ex ->
                add relative 0 (sprintf "count-thresholds.json is invalid: %s" ex.Message)
                []

    let private thresholdCovered (thresholds: (string * string * int) list) (test: string) =
        let withoutMethod = Path.GetFileNameWithoutExtension test
        let project = Path.GetFileNameWithoutExtension withoutMethod
        let className = Path.GetExtension withoutMethod

        thresholds
        |> List.exists (fun (name, thresholdProject, _) ->
            String.Equals(project, thresholdProject, StringComparison.Ordinal)
            && String.Equals(className, "." + name, StringComparison.Ordinal))

    /// A goal whose mutation proof rows have no committed descriptor/log triple must still carry its
    /// mechanical Done-when: exact Done-when and base-red/must-fail headings, the hand-written
    /// mutation-plan probe, valid count thresholds covering every cited TRX class, and a non-empty
    /// code-span mutation coordinate. This blocks unbacked red rows without requiring generated logs.
    let findings (root: string) (markdown: Map<string, EvidenceResults.MdFile>) (claims: Claim list) : EvidenceResults.EvidenceFinding list =
        let findings = ResizeArray<EvidenceResults.EvidenceFinding>()

        for goalStem, group in claims |> Seq.groupBy (fun claim -> claim.GoalStem) do
            let rows = List.ofSeq group
            let evidencePath = EvidenceLifecycle.EvidenceDirectory + "/" + goalStem + ".md"
            let goalPath = "goals/" + goalStem + ".md"
            let probeRelative = EvidenceLifecycle.EvidenceDirectory + "/" + goalStem + "/probes/parse-mutation-plan.ts"
            let add path line message = findings.Add(EvidenceResults.finding mechanicalRule path line message)

            match markdown.TryFind evidencePath with
            | None -> add evidencePath 0 "evidence document is missing its mechanical Done-when"
            | Some file when not (hasHeading evidenceDoneWhenHeadings file) ->
                add evidencePath 0 "evidence document has no Done-when heading"
            | Some file when not (hasHeading evidenceMustFailHeadings file) ->
                add evidencePath 0 "evidence document has no base-red/must-fail heading"
            | Some _ -> ()

            match markdown.TryFind goalPath with
            | None -> add goalPath 0 "goal file is missing its mechanical Done-when"
            | Some file when not (hasHeading goalHeadings file) ->
                add goalPath 0 "goal file has no mechanical Done-when heading"
            | Some _ -> ()

            if not (File.Exists(Path.Combine(root, probeRelative))) then
                add probeRelative 0 "missing hand-written parse-mutation-plan.ts probe for uncommitted mutation proofs"

            let thresholds = thresholdClasses root goalStem add

            for row in rows do
                if not (thresholdCovered thresholds row.Test) then
                    add row.EvidencePath row.Line
                        (sprintf "uncommitted red row test '%s' is not covered by count-thresholds.json" row.Test)

                if row.MutationCodes |> List.forall String.IsNullOrWhiteSpace then
                    add row.EvidencePath row.Line "uncommitted red row needs a code-span mutation coordinate"

        List.ofSeq findings
