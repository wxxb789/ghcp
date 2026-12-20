namespace Ghcp.Harness

module GoalStatus =

    open System

    /// The first space-separated word of a goal's `Status:` value; no punctuation stripping, so
    /// `Done,` is not `Done` and fails closed.
    let firstWord (status: ParsedText) : string =
        let pieces = status.Text.Split([| ' ' |])
        if pieces.Length = 0 then "" else pieces.[0]
