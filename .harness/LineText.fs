namespace Ghcp.Harness

module LineText =

    /// Captured stdout split into text leaves on CRLF or LF; a trailing empty piece is dropped.
    let lines (capture: ProcCapture) : ParsedText list = ParsedText.ofCapturedLine capture

    /// The one line of a capture; fails closed when the capture did not yield exactly one line.
    let single (capture: ProcCapture) : ParsedText =
        match lines capture with
        | [ line ] -> line
        | found -> failwithf "expected exactly one captured line, found %d" found.Length
