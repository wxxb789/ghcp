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

    let private qualifiedPattern = Regex(@"\bGhcp\.Features\.([A-Za-z0-9_]+)", RegexOptions.Compiled)

    let private globalUsingPattern =
        Regex(@"\bglobal\s+using(?:\s+static)?\s+Ghcp\.Features\.([A-Za-z0-9_]+)", RegexOptions.Compiled)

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

    /// Folder names under `src/Ghcp/Features`. Inside `namespace Ghcp.Features.X`, a sibling slice resolves
    /// through the enclosing namespace and is used as `Sibling.Type`, so the folder names are dependency tokens.
    let private sliceFolders (root: string) : string list =
        let directory = Path.Combine(root, "src", "Ghcp", "Features")

        if not (Directory.Exists directory) then
            []
        else
            Directory.EnumerateDirectories directory
            |> Seq.map Path.GetFileName
            |> Seq.filter (fun name -> Regex.IsMatch(name, "^[A-Za-z_][A-Za-z0-9_]*$"))
            |> Seq.sort
            |> Seq.toList

    /// `(target, offset)` pairs for one file, deduplicated because `Ghcp.Features.X.Y` also contains the
    /// unqualified `X.` token.
    let private references (folders: string list) (code: string) : (string * int) list =
        let found = ResizeArray<string * int>()

        let qualified = qualifiedPattern.Matches code

        for index in 0 .. qualified.Count - 1 do
            let matched = qualified.[index]
            found.Add(matched.Groups.[1].Value, matched.Index)

        for folder in folders do
            let token = Regex(@"(?<![A-Za-z0-9_.])" + Regex.Escape folder + @"\s*\.", RegexOptions.Compiled)
            let matched = token.Matches code

            for index in 0 .. matched.Count - 1 do
                found.Add(folder, matched.[index].Index)

        found |> Seq.distinct |> Seq.sortBy snd |> Seq.toList

    let scan (root: string) : SliceDepsFinding list =
        let rules = readRules root
        let folders = sliceFolders root
        let findings = ResizeArray<SliceDepsFinding>()

        let add path line message =
            findings.Add
                { Rule = RuleId
                  Path = path
                  Line = line
                  Message = message }

        let files = Repo.enumerateSourceFiles root [ "src" ] [ ".cs" ]

        // A `global using` hides the dependency at every use site and, outside a slice, has no consumer that an
        // allowlist row could name, so it is always a finding.
        for relativePath in files do
            let code = CSharpDeclarations.codeOnly (File.ReadAllText(Path.Combine(root, relativePath)))
            let matched = globalUsingPattern.Matches code

            for index in 0 .. matched.Count - 1 do
                let target = matched.[index].Groups.[1].Value

                add
                    relativePath
                    (lineOfIndex code matched.[index].Index)
                    (sprintf "global using Ghcp.Features.%s hides the cross-slice dependency" target)

        let slices =
            files
            |> List.filter (fun relativePath -> relativePath.StartsWith(FeaturesPrefix, StringComparison.Ordinal))

        for relativePath in slices do
            let segments = relativePath.Split('/')
            let consumer = if segments.Length > 4 then segments.[3] else ""

            if consumer.Length > 0 then
                let code = CSharpDeclarations.codeOnly (File.ReadAllText(Path.Combine(root, relativePath)))

                let globalLines =
                    let matched = globalUsingPattern.Matches code

                    [ for index in 0 .. matched.Count - 1 -> lineOfIndex code matched.[index].Index ] |> Set.ofList

                for target, index in references folders code do
                    if
                        not (String.Equals(target, consumer, StringComparison.Ordinal))
                        && not (exemptTargets.Contains target)
                        && not (isAllowed rules consumer target)
                        && not (globalLines.Contains(lineOfIndex code index))
                    then
                        add
                            relativePath
                            (lineOfIndex code index)
                            (sprintf
                                "%s references the %s slice without an allowed dependency row"
                                consumer
                                target)

        findings
        |> Seq.sortBy (fun finding -> finding.Path, finding.Line, finding.Rule)
        |> Seq.toList
