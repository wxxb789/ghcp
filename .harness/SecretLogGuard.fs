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

    /// Whole placeholder words that name a credential or a payload, never a counter. The plural `tokens`
    /// is listed too, so `{AccessTokens}` cannot pass as a count.
    let private bannedWords =
        set [ "token"; "tokens"; "authorization"; "bearer"; "password"; "prompt"; "body" ]

    /// Placeholders that are measurements rather than payloads. An explicit list, because no suffix rule
    /// separates `{InputTokens}` from `{AccessTokens}`: in the second, "access token" is the credential.
    let private counterPlaceholders =
        set [ "inputtokens"; "outputtokens"; "prompttokens"; "tokencount"; "bodybytes" ]

    let private loggerMessagePattern = Regex(@"\[LoggerMessage(?:Attribute)?\b", RegexOptions.Compiled)

    let private logCallPattern = Regex(@"\.Log[A-Za-z_][A-Za-z0-9_]*\s*\(", RegexOptions.Compiled)

    let private placeholderPattern = Regex(@"\{([^{}]*)\}", RegexOptions.Compiled)

    /// `Message = Template`, `Message = Templates.Template` and `Message = Templates.Nested.Template` all
    /// resolve to the template identifier; a string literal after `=` does not match.
    let private messageIdentifierPattern =
        Regex(
            @"\bMessage\s*=\s*(?:[A-Za-z_][A-Za-z0-9_]*\s*\.\s*)*(?<name>[A-Za-z_][A-Za-z0-9_]*)",
            RegexOptions.Compiled
        )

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

    /// The banned word a placeholder leaks, if any. Only the listed counter placeholders are exempt, and a
    /// word must match whole so `{statusCode}` stays usable.
    let private banned (name: string) : string option =
        if counterPlaceholders.Contains(name.ToLowerInvariant()) then
            None
        else
            words name |> List.tryFind (fun word -> bannedWords.Contains word)

    /// The nearest directory above the file that holds a `.csproj`, bounded by the scanned root.
    let private projectDirectory (root: string) (relativePath: string) : string =
        let stop = Path.GetFullPath root

        let rec walk (directory: string) =
            if not (Seq.isEmpty (Directory.EnumerateFiles(directory, "*.csproj"))) then
                directory
            else
                let parent = Path.GetDirectoryName directory

                if String.IsNullOrEmpty parent || parent = directory || directory = stop then
                    directory
                else
                    walk parent

        walk (Path.GetDirectoryName(Path.Combine(root, relativePath)))

    /// `const string Name = "...";` templates for one project: a template declared by a sibling class still
    /// resolves, so `Message = Template` is inspected instead of passing as an opaque identifier.
    let private templateIndex (sources: string list) : Map<string, CSharpDeclarations.StringLiteral list> =
        let declaration =
            Regex(@"\bconst\s+string\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*=", RegexOptions.Compiled)

        let index = Collections.Generic.Dictionary<string, CSharpDeclarations.StringLiteral list>()

        for text in sources do
            let literals = CSharpDeclarations.stringLiterals text
            let matched = declaration.Matches text

            for position in 0 .. matched.Count - 1 do
                let name = matched.[position].Groups.["name"].Value
                let start = matched.[position].Index + matched.[position].Length

                // A `const string` is one expression, so the template literal sits before the first `;`.
                let statementEnd =
                    match text.IndexOf(';', start) with
                    | -1 -> text.Length
                    | endIndex -> endIndex

                let template =
                    literals
                    |> List.filter (fun literal -> literal.Start >= start && literal.Start < statementEnd)

                let existing =
                    match index.TryGetValue name with
                    | true, found -> found
                    | _ -> []

                index.[name] <- existing @ template

        index |> Seq.map (fun entry -> entry.Key, entry.Value) |> Map.ofSeq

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

        let files = Repo.enumerateSourceFiles root [ "src"; "tools"; "tests"; "bench" ] [ ".cs" ]

        let texts =
            files
            |> List.map (fun relativePath -> relativePath, File.ReadAllText(Path.Combine(root, relativePath)))

        let templates =
            texts
            |> List.groupBy (fun (relativePath, _) -> projectDirectory root relativePath)
            |> List.map (fun (directory, sources) -> directory, templateIndex (sources |> List.map snd))
            |> Map.ofList

        let projectTemplates (relativePath: string) : Map<string, CSharpDeclarations.StringLiteral list> =
            match templates.TryFind(projectDirectory root relativePath) with
            | Some index -> index
            | None -> Map.empty

        let inspect (relativePath: string) (text: string) (code: string) (start: int) (finish: int) =
            let literals =
                CSharpDeclarations.stringLiterals text
                |> List.filter (fun literal -> literal.Start >= start && literal.Start + literal.Length <= finish)

            inspectLiterals relativePath literals

            // `[LoggerMessage(Message = Template)]` with `const string Template` anywhere in the project.
            let span = code.Substring(start, finish - start)
            let matched = messageIdentifierPattern.Matches span
            let projectIndex = projectTemplates relativePath

            for index in 0 .. matched.Count - 1 do
                let name = matched.[index].Groups.["name"].Value

                match projectIndex.TryFind name with
                | Some literals -> inspectLiterals relativePath literals
                | None -> ()

        for relativePath, text in texts do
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
