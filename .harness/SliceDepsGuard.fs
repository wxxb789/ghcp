namespace Ghcp.Harness

module SliceDepsGuard =

    open System
    open System.IO
    open System.Text.RegularExpressions

    type SliceDepsFinding =
        { Rule: string
          Path: string
          Line: int
          Message: string }

    type private DependencyRule =
        { Consumer: string
          Dependency: string }

    [<Literal>]
    let private RuleId = "SLICE.unlisted-dependency"

    [<Literal>]
    let private FeaturesPrefix = "src/Ghcp/Features/"

    let private referencePattern = Regex(@"\bGhcp\.Features\.([A-Za-z0-9_]+)", RegexOptions.Compiled)

    let private exemptTargets = set [ "Kernel"; "Hosting"; "Platform" ]

    let private lineOfIndex (text: string) (index: int) : int =
        let mutable line = 1

        for offset in 0 .. min (index - 1) (text.Length - 1) do
            if text.[offset] = '\n' then
                line <- line + 1

        line

    let private dependenciesPath (root: string) : string =
        Path.Combine(root, ".harness", "slice-dependencies.txt")

    let private parseRow (line: string) : DependencyRule option =
        match line.IndexOf("->", StringComparison.Ordinal) with
        | -1 -> None
        | index ->
            let consumer = line.Substring(0, index).Trim()
            let dependency = line.Substring(index + 2).Trim()

            if consumer.Length = 0 || dependency.Length = 0 then
                None
            else
                Some { Consumer = consumer; Dependency = dependency }

    let private readRules (root: string) : DependencyRule list =
        let path = dependenciesPath root

        if not (File.Exists path) then
            []
        else
            File.ReadAllLines path
            |> Array.choose (fun rawLine ->
                let line = rawLine.Trim()

                if line.Length = 0 || line.StartsWith("#", StringComparison.Ordinal) then
                    None
                else
                    parseRow line)
            |> Array.toList

    let private matchesFolder (pattern: string) (folder: string) : bool =
        match pattern.IndexOf '*' with
        | -1 -> String.Equals(pattern, folder, StringComparison.Ordinal)
        | index ->
            let prefix = pattern.Substring(0, index)
            let suffix = pattern.Substring(index + 1)

            folder.Length >= prefix.Length + suffix.Length
            && folder.StartsWith(prefix, StringComparison.Ordinal)
            && folder.EndsWith(suffix, StringComparison.Ordinal)

    let private isAllowed (rules: DependencyRule list) (consumer: string) (target: string) : bool =
        rules
        |> List.exists (fun rule ->
            (rule.Consumer = "Any" || String.Equals(rule.Consumer, consumer, StringComparison.Ordinal))
            && matchesFolder rule.Dependency target)

    let scan (root: string) : SliceDepsFinding list =
        let rules = readRules root
        let findings = ResizeArray<SliceDepsFinding>()

        let files =
            Repo.enumerateSourceFiles root [ "src" ] [ ".cs" ]
            |> List.filter (fun relativePath -> relativePath.StartsWith(FeaturesPrefix, StringComparison.Ordinal))

        for relativePath in files do
            let segments = relativePath.Split('/')
            let consumer = if segments.Length > 4 then segments.[3] else ""

            if consumer.Length > 0 then
                let text = File.ReadAllText(Path.Combine(root, relativePath))
                let code = CSharpDeclarations.codeOnly text
                let references = referencePattern.Matches code

                for index in 0 .. references.Count - 1 do
                    let matched = references.[index]
                    let target = matched.Groups.[1].Value

                    if
                        not (String.Equals(target, consumer, StringComparison.Ordinal))
                        && not (exemptTargets.Contains target)
                        && not (isAllowed rules consumer target)
                    then
                        findings.Add
                            { Rule = RuleId
                              Path = relativePath
                              Line = lineOfIndex code matched.Index
                              Message =
                                sprintf
                                    "%s references Ghcp.Features.%s without an allowed dependency row"
                                    consumer
                                    target }

        findings
        |> Seq.sortBy (fun finding -> finding.Path, finding.Line, finding.Rule)
        |> Seq.toList
