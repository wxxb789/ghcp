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

    let private bannedWords =
        [ "token"; "authorization"; "bearer"; "password"; "prompt"; "body" ]

    let private loggerMessagePattern = Regex(@"\[LoggerMessage(?:Attribute)?\b", RegexOptions.Compiled)

    let private logCallPattern = Regex(@"\.Log[A-Za-z_][A-Za-z0-9_]*\s*\(", RegexOptions.Compiled)

    let private placeholderPattern = Regex(@"\{([^{}]*)\}", RegexOptions.Compiled)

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

    let scan (root: string) : SecretLogFinding list =
        let findings = ResizeArray<SecretLogFinding>()

        let inspect (relativePath: string) (text: string) (start: int) (finish: int) =
            let literals =
                CSharpDeclarations.stringLiterals text
                |> List.filter (fun literal -> literal.Start >= start && literal.Start + literal.Length <= finish)

            for literal in literals do
                for name in placeholders literal.Text do
                    let lower = name.ToLowerInvariant()

                    match bannedWords |> List.tryFind (fun word -> lower.Contains word) with
                    | Some word ->
                        findings.Add
                            { Rule = RuleId
                              Path = relativePath
                              Line = literal.Line
                              Message = sprintf "placeholder {%s} exposes the banned word '%s'" name word }
                    | None -> ()

        for relativePath in Repo.enumerateSourceFiles root [ "src"; "tools"; "tests"; "bench" ] [ ".cs" ] do
            let text = File.ReadAllText(Path.Combine(root, relativePath))
            let code = CSharpDeclarations.codeOnly text

            let attributes = loggerMessagePattern.Matches code

            for index in 0 .. attributes.Count - 1 do
                let start = attributes.[index].Index

                match balancedClose code start '[' ']' with
                | Some closeIndex -> inspect relativePath text start (closeIndex + 1)
                | None -> ()

            let calls = logCallPattern.Matches code

            for index in 0 .. calls.Count - 1 do
                let openIndex = calls.[index].Index + calls.[index].Length - 1

                match balancedClose code openIndex '(' ')' with
                | Some closeIndex -> inspect relativePath text openIndex (closeIndex + 1)
                | None -> ()

        findings
        |> Seq.sortBy (fun finding -> finding.Path, finding.Line, finding.Message)
        |> Seq.toList
