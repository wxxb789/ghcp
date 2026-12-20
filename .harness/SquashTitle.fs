namespace Ghcp.Harness

module SquashTitle =

    open System

    let private kinds = set [ "feat:"; "fix:"; "docs:"; "chore:"; "refactor:"; "test:"; "perf:" ]

    /// Parse `<type>: Goal <id> <title> (#N)`: piece 0 is a conventional type, piece 1 is exactly
    /// `Goal`, and piece 2 is one of the provided goal ids.
    let parse (goalIds: string list) (title: ParsedText) : string option =
        let pieces = title.Text.Split([| ' ' |])

        if pieces.Length < 4 then
            None
        elif not (kinds.Contains pieces.[0]) then
            None
        elif not (String.Equals(pieces.[1], "Goal", StringComparison.Ordinal)) then
            None
        elif not (List.contains pieces.[2] goalIds) then
            None
        else
            Some pieces.[2]
