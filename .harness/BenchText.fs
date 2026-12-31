namespace Ghcp.Harness

/// Words of text the Markdown analyzer already parsed into a structural cell, cut for exact-token matching.
/// The scan reads characters through `StringReader` because harness code may not call the banned `String`
/// members (the same technique `BenchJson.containsOrdinal` uses), and the separator class plus the
/// trailing-punctuation rule mirror `ParsedText.scannedTokens` so one split definition governs every guard.
module BenchText =

    open System
    open System.IO
    open System.Text

    let private isSeparator (character: char) =
        Char.IsWhiteSpace character
        || character = '"' || character = '\'' || character = '`'
        || character = '(' || character = ')' || character = '<' || character = '>'
        || character = '[' || character = ']' || character = '{' || character = '}'
        || character = ',' || character = ';' || character = '=' || character = '|'

    let private isTrailingPunctuation (character: char) =
        character = '.' || character = ':' || character = '!' || character = '?'

    /// The text cut at the separator class, each piece trimmed of trailing sentence punctuation, empties dropped.
    let tokens (text: string) : string list =
        let pieces = ResizeArray<string>()
        let current = ResizeArray<char>()

        let push () =
            let mutable length = current.Count

            while length > 0 && isTrailingPunctuation current.[length - 1] do
                length <- length - 1

            if length > 0 then
                pieces.Add(String(current.GetRange(0, length).ToArray()))

            current.Clear()

        use reader = new StringReader(text)
        let mutable code = reader.Read()

        while code >= 0 do
            let character = char code

            if isSeparator character then push () else current.Add character

            code <- reader.Read()

        push ()
        List.ofSeq pieces

    /// Ordinal prefix test; a prefix longer than the text does not match.
    let startsWithOrdinal (prefix: string) (text: string) : bool =
        if prefix.Length > text.Length then
            false
        else
            use reader = new StringReader(text)
            use expected = new StringReader(prefix)
            let mutable matched = true
            let mutable remaining = prefix.Length

            while matched && remaining > 0 do
                let actual = reader.Read()
                let wanted = expected.Read()

                if actual < 0 || actual <> wanted then
                    matched <- false

                remaining <- remaining - 1

            matched

    /// The text before the first occurrence of `delimiter`, or all of it when the delimiter is absent.
    let beforeFirst (delimiter: char) (text: string) : string =
        use reader = new StringReader(text)
        use builder = new StringWriter()
        let mutable code = reader.Read()

        while code >= 0 && char code <> delimiter do
            builder.Write(char code)
            code <- reader.Read()

        builder.ToString()

    /// True for a goal id: four ASCII digits, optionally followed by one lowercase ASCII letter (`0007a`).
    let isGoalIdShape (text: string) : bool =
        use reader = new StringReader(text)
        let mutable code = reader.Read()
        let mutable position = 0
        let mutable shaped = true

        while code >= 0 do
            let character = char code

            if position < 4 then
                if not (Char.IsAsciiDigit character) then
                    shaped <- false
            elif position = 4 then
                if not (Char.IsAsciiLetterLower character) then
                    shaped <- false
            else
                shaped <- false

            position <- position + 1
            code <- reader.Read()

        shaped && position >= 4
