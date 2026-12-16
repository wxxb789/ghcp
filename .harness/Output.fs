namespace Ghcp.Harness

module Output =

    open System

    let nonEmptyLines (text: string) : string array =
        text.Split([| '\r'; '\n' |], StringSplitOptions.RemoveEmptyEntries)

    let combined (stdout: string) (stderr: string) : string =
        match stdout.TrimEnd(), stderr.TrimEnd() with
        | "", err -> err
        | out, "" -> out
        | out, err -> out + Environment.NewLine + err

    let failLines (text: string) : string list =
        nonEmptyLines text |> Array.truncate 25 |> Array.toList
