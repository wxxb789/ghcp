namespace Ghcp.Harness

module SecretLogGuard =

    open System
    open System.IO
    open System.Text.RegularExpressions

    type SecretLogFinding =
        { Rule: string
          Path: string
          Line: int
          Message: string }

    [<Literal>]
    let private RuleId = "SECRETLOG.banned-placeholder"

    /// Whole placeholder words that name a credential or a payload, never a counter.
    let private bannedWords = set [ "token"; "authorization"; "bearer"; "password"; "prompt"; "body" ]

    /// Request logging needs counters beside the identifiers; `{InputTokens}`, `{PromptTokens}` and
    /// `{BodyBytes}` are numbers, so a counter-shaped name is not a secret.
    let private counterSuffixes = [ "tokens"; "count"; "bytes" ]

    let private loggerMessagePattern = Regex(@"\[LoggerMessage(?:Attribute)?\b", RegexOptions.Compiled)

    let private logCallPattern = Regex(@"\.Log[A-Za-z_][A-Za-z0-9_]*\s*\(", RegexOptions.Compiled)

    let private placeholderPattern = Regex(@"\{([^{}]*)\}", RegexOptions.Compiled)

    let private messageIdentifierPattern =
        Regex(@"\bMessage\s*=\s*(?<name>[A-Za-z_][A-Za-z0-9_]*)", RegexOptions.Compiled)

    let private balancedClose (code: string) (openIndex: int) (openCharacter: char) (closeCharacter: char) : int option =
        let mutable depth = 0
        let mutable index = openIndex
        let mutable result = None

        while result.IsNone && index < code.Length do
            if code.[index] = openCharacter then
                depth <- depth + 1
            elif code.[index] = closeCharacter then
                depth <- depth - 1

                if depth = 0 then
                    result <- Some index

            index <- index + 1

        result

    let private placeholders (literal: string) : string list =
        let text = literal.Replace("{{", "  ").Replace("}}", "  ")
        let matches = placeholderPattern.Matches text

        [ for index in 0 .. matches.Count - 1 ->
              let body = matches.[index].Groups.[1].Value
              let separator = body.IndexOfAny([| ':'; ',' |])
              let name = if separator >= 0 then body.Substring(0, separator) else body
              name.Trim() ]

    /// camelCase, PascalCase and `_` separated names split into words: `accessToken` -> access, token.
    let private words (name: string) : string list =
        let mutable current = Text.StringBuilder()
        let result = ResizeArray<string>()

        let flush () =
            if current.Length > 0 then
                result.Add(current.ToString().ToLowerInvariant())
                current <- Text.StringBuilder()

        for character in name do
            if Char.IsUpper character && current.Length > 0 then
                flush ()

            if Char.IsLetterOrDigit character then
                current.Append(Char.ToLowerInvariant character) |> ignore
            else
                flush ()

        flush ()
        List.ofSeq result

    /// The banned word a placeholder leaks, if any. A counter-shaped name (`*Tokens`, `*Count`, `*Bytes`) is
    /// never a leak, and a word must match whole so `{InputTokens}` and `{TokenCount}` stay usable.
    let private banned (name: string) : string option =
        let lower = name.ToLowerInvariant()

        if counterSuffixes |> List.exists (fun suffix -> lower.EndsWith(suffix, StringComparison.Ordinal)) then
            None
        else
            words name |> List.tryFind (fun word -> bannedWords.Contains word)

    let private constTemplateLiterals (text: string) (name: string) : CSharpDeclarations.StringLiteral list =
        let pattern = Regex(@"\bconst\s+string\s+" + Regex.Escape name + @"\s*=\s*", RegexOptions.Compiled)
        let matched = pattern.Match text

        if not matched.Success then
            [] // interpolated or empty templates carry their text inline
        else
            let start = matched.Index + matched.Length

            // A `const string` is one expression; the template literal starts at (or just after `$`/`@` of)
            // the declaration and the declaration ends at the first `;` at the same nesting level.
            let statementEnd =
                match text.IndexOf(';', start) with
                | -1 -> text.Length
                | index -> index

            CSharpDeclarations.stringLiterals text
            |> List.filter (fun literal -> literal.Start >= start && literal.Start < statementEnd)

    let scan (root: string) : SecretLogFinding list =
        let findings = ResizeArray<SecretLogFinding>()

        let report (relativePath: string) (line: int) (name: string) (word: string) =
            findings.Add
                { Rule = RuleId
                  Path = relativePath
                  Line = line
                  Message = sprintf "placeholder {%s} exposes the banned word '%s'" name word }

        let inspectLiterals (relativePath: string) (literals: CSharpDeclarations.StringLiteral list) =
            for literal in literals do
                for name in placeholders literal.Text do
                    match banned name with
                    | Some word -> report relativePath literal.Line name word
                    | None -> ()

        let inspect (relativePath: string) (text: string) (code: string) (start: int) (finish: int) =
            let literals =
                CSharpDeclarations.stringLiterals text
                |> List.filter (fun literal -> literal.Start >= start && literal.Start + literal.Length <= finish)

            inspectLiterals relativePath literals

            // `[LoggerMessage(Message = Template)]` with `const string Template = "...";` in the same file.
            let span = code.Substring(start, finish - start)
            let matched = messageIdentifierPattern.Matches span

            for index in 0 .. matched.Count - 1 do
                let name = matched.[index].Groups.["name"].Value
                constTemplateLiterals text name |> inspectLiterals relativePath

        for relativePath in Repo.enumerateSourceFiles root [ "src"; "tools"; "tests"; "bench" ] [ ".cs" ] do
            let text = File.ReadAllText(Path.Combine(root, relativePath))
            let code = CSharpDeclarations.codeOnly text

            let attributes = loggerMessagePattern.Matches code

            for index in 0 .. attributes.Count - 1 do
                let start = attributes.[index].Index

                match balancedClose code start '[' ']' with
                | Some closeIndex -> inspect relativePath text code start (closeIndex + 1)
                | None -> ()

            let calls = logCallPattern.Matches code

            for index in 0 .. calls.Count - 1 do
                let openIndex = calls.[index].Index + calls.[index].Length - 1

                match balancedClose code openIndex '(' ')' with
                | Some closeIndex -> inspect relativePath text code openIndex (closeIndex + 1)
                | None -> ()

        findings
        |> Seq.sortBy (fun finding -> finding.Path, finding.Line, finding.Message)
        |> Seq.toList
