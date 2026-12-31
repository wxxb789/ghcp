namespace Ghcp.Harness

/// The generated P0/P1 completeness view of `docs/design/parity-matrix.md`: every prioritized row with the
/// accepted goals that cover it, read through the Markdig analyzer child rather than by scanning text.
module BenchParity =

    open System
    open System.IO

    let MatrixPath = "docs/design/parity-matrix.md"
    let GoalsDirectory = "goals"

    type ParityGoal = { Id: string; Status: string }

    type ParityRow =
        { Line: int
          Surface: string
          Priority: string
          Goals: ParityGoal list }

    type ParityFinding =
        { Rule: string
          Line: int
          Message: string }

    type ParityTable =
        { Rows: ParityRow list
          Findings: ParityFinding list }

        member this.Accepted = this.Findings.IsEmpty

    /// Priority cells count as P0/P1 only by their first word: `P0`, `P1` or the `P0/P1` combination.
    let private prioritized (cell: EvidenceResults.MdCell) : bool =
        match BenchText.tokens cell.Text with
        | head :: _ -> head = "P0" || head = "P1" || head = "P0/P1"
        | [] -> false

    let private columns (table: EvidenceResults.MdTable) : (int * int * int) option =
        let column name =
            table.Header |> List.tryFindIndex (fun cell -> String.Equals(cell, name, StringComparison.Ordinal))

        match column "Surface", column "Pri", column "Goal" with
        | Some surface, Some priority, Some goal -> Some(surface, priority, goal)
        | _ -> None

    /// Every P0/P1 row of one parsed matrix against a map of goal id -> declared status word.
    let analyze (goals: Map<string, string>) (file: EvidenceResults.MdFile) : ParityTable =
        let findings = ResizeArray<ParityFinding>()
        let rows = ResizeArray<ParityRow>()

        let resolve (line: int) (text: string) : ParityGoal list =
            let tokens = BenchText.tokens text

            let known =
                tokens
                |> List.filter (fun token -> goals.ContainsKey token)
                |> List.distinct

            for token in tokens do
                if not (goals.ContainsKey token) && BenchText.isGoalIdShape token then
                    findings.Add
                        { Rule = "PARITY.goal-unresolved"
                          Line = line
                          Message = sprintf "goal id %s has no file under goals/" token }

            if known.IsEmpty then
                findings.Add
                    { Rule = "PARITY.row-without-goal"
                      Line = line
                      Message = "a P0/P1 row cites no goal that exists under goals/" }

            known
            |> List.map (fun id ->
                let status = goals.[id]

                if not (String.Equals(status, "Done", StringComparison.Ordinal)) then
                    findings.Add
                        { Rule = "PARITY.goal-not-accepted"
                          Line = line
                          Message = sprintf "goal %s covering this P0/P1 row has status '%s' (required: Done)" id status }

                { Id = id; Status = status })

        for table in file.Tables do
            match columns table with
            | Some(surfaceColumn, priorityColumn, goalColumn) ->
                for row in table.Rows do
                    let cells = List.toArray row.Cells

                    if cells.Length > max surfaceColumn (max priorityColumn goalColumn) && prioritized cells.[priorityColumn] then
                        rows.Add
                            { Line = row.Line
                              Surface = cells.[surfaceColumn].Text
                              Priority = cells.[priorityColumn].Text
                              Goals = resolve row.Line cells.[goalColumn].Text }
            | None -> ()

        { Rows = List.ofSeq rows
          Findings = List.ofSeq findings }

    let private goalId (relativePath: string) : string =
        BenchText.beforeFirst '-' (Path.GetFileNameWithoutExtension relativePath)

    /// Goal id -> status word, from the analyzer child's parse of every `goals/*.md` file.
    let private goalStatuses (root: string) : Result<Map<string, string>, string> =
        let relative =
            Repo.enumeratePaths root [ GoalsDirectory ] [ ".md" ]
            |> List.map RepoPath.value
            |> List.sortWith (fun left right -> String.CompareOrdinal(left, right))

        if relative.IsEmpty then
            Error "no goal files under goals/"
        else
            match EvidenceResults.readMarkdown root relative with
            | Error message -> Error message
            | Ok markdown ->
                Ok(
                    relative
                    |> List.choose (fun path ->
                        match markdown.TryFind path with
                        | Some file -> Some(goalId path, file.StatusWord)
                        | None -> None)
                    |> Map.ofList
                )

    /// Reads the matrix and every goal file through the analyzer child and checks the P0/P1 rows.
    let load (root: string) : Result<ParityTable, string> =
        match goalStatuses root with
        | Error message -> Error message
        | Ok goals ->
            match EvidenceResults.readMarkdown root [ MatrixPath ] with
            | Error message -> Error message
            | Ok markdown ->
                match markdown.TryFind MatrixPath with
                | None -> Error("the analyzer did not parse " + MatrixPath)
                | Some file ->
                    let tables = file.Tables |> List.filter (fun table -> columns table |> Option.isSome)

                    if tables.IsEmpty then
                        Error(MatrixPath + " has no table with Surface/Pri/Goal headers")
                    else
                        Ok(analyze goals file)

    /// One line per finding, for the `bench parity-completeness --check` command.
    let describe (finding: ParityFinding) : string =
        sprintf "PARITY %s:%d: %s" MatrixPath finding.Line finding.Message

    let summary (table: ParityTable) : string =
        let goals =
            table.Rows |> List.collect (fun row -> row.Goals) |> List.distinctBy (fun goal -> goal.Id)

        sprintf "%d P0/P1 rows, %d distinct goals, %d finding(s)" table.Rows.Length goals.Length table.Findings.Length

    /// Runs the check and prints the findings; the exit code is 0 only for a complete, accepted table.
    let run (root: string) (check: bool) : int =
        match load root with
        | Error message ->
            Console.Error.WriteLine("parity completeness failed: " + message)
            1
        | Ok table ->
            for line in table.Findings |> List.map describe do
                Console.Error.WriteLine line

            Console.Out.WriteLine("PARITY-COMPLETENESS: " + summary table)

            if check && not table.Accepted then 1 else 0
