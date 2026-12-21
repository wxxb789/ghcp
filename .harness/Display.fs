namespace Ghcp.Harness

module Display =

    /// Keep at most `count` whole lines; never truncates inside a line.
    let truncate (count: int) (lines: ParsedText list) : ParsedText list = List.truncate count lines
