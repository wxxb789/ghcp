namespace Ghcp.Harness

module LockfileGuard =

    open System
    open System.IO
    open System.Text.RegularExpressions

    type LockfileFinding =
        { Rule: string
          Path: string
          Line: int
          Message: string }

    [<Literal>]
    let private ExpectedNugetFeed = "https://api.nuget.org/v3/index.json"

    let private packageSourcesPattern =
        Regex(@"(?is)<packageSources\b[^>]*>(?<body>.*?)</packageSources>", RegexOptions.Compiled)

    let private sourceValuePattern =
        Regex(@"(?is)<add\b[^>]*\bvalue\s*=\s*""(?<value>[^""]*)""", RegexOptions.Compiled)

    let private noWarnPattern =
        Regex(
            @"(?is)<(?<element>NoWarn|WarningsNotAsErrors)\b[^>]*>(?<body>.*?)</\k<element>\s*>",
            RegexOptions.Compiled
        )

    let private npmRegistryPattern =
        Regex(@"(?i)^registry\s*=\s*https?://registry\.npmjs\.org/?$", RegexOptions.Compiled)

    let private lineOfIndex (text: string) (index: int) : int =
        let mutable line = 1

        for offset in 0 .. min (index - 1) (text.Length - 1) do
            if text.[offset] = '\n' then
                line <- line + 1

        line

    let scan (root: string) : LockfileFinding list =
        let findings = ResizeArray<LockfileFinding>()

        let add rule (relativePath: string) line message =
            findings.Add
                { Rule = rule
                  Path = relativePath
                  Line = line
                  Message = message }

        let projects = Repo.enumerateSourceFiles root [] [ ".csproj"; ".fsproj" ]

        for relativePath in projects do
            let fullPath = Path.Combine(root, relativePath)
            let directory = Repo.parentDirectory fullPath
            let lockPath = Path.Combine(directory, "packages.lock.json")

            if not (File.Exists lockPath) then
                add "LOCK.missing-lockfile" relativePath 0 "project has no sibling packages.lock.json"

        let nugetConfigPath = Path.Combine(root, "nuget.config")

        if not (File.Exists nugetConfigPath) then
            add "LOCK.feed" "nuget.config" 0 "nuget.config is missing; package sources cannot be verified"
        else
            let text = File.ReadAllText nugetConfigPath
            let block = packageSourcesPattern.Match text

            let sources =
                if not block.Success then
                    []
                else
                    let matches = sourceValuePattern.Matches(block.Groups.["body"].Value)

                    [ for index in 0 .. matches.Count - 1 -> matches.[index].Groups.["value"].Value.Trim() ]

            let sourcesOk = sources.Length = 1 && List.head sources = ExpectedNugetFeed

            if not sourcesOk then
                add
                    "LOCK.feed"
                    "nuget.config"
                    0
                    (sprintf
                        "package sources must be exactly %s (found: [%s])"
                        ExpectedNugetFeed
                        (String.Join(", ", sources)))

        let uiPackageJson = Path.Combine(root, "ui", "package.json")

        if File.Exists uiPackageJson then
            let pnpmLock = Path.Combine(root, "ui", "pnpm-lock.yaml")

            if not (File.Exists pnpmLock) then
                add "LOCK.ui-lockfile" "ui/pnpm-lock.yaml" 0 "ui/package.json exists without ui/pnpm-lock.yaml"

            let npmrc = Path.Combine(root, "ui", ".npmrc")

            if File.Exists npmrc then
                let lines = File.ReadAllLines npmrc

                for index in 0 .. lines.Length - 1 do
                    let line = lines.[index].Trim()

                    if line.Length > 0 && not (line.StartsWith("#", StringComparison.Ordinal)) then
                        if not (npmRegistryPattern.IsMatch line) then
                            add
                                "LOCK.feed"
                                "ui/.npmrc"
                                (index + 1)
                                (sprintf "%s may only name registry.npmjs.org" line)

        let buildFiles =
            Repo.enumerateSourceFiles root [] [ ".props"; ".targets"; ".csproj"; ".fsproj" ]

        for relativePath in buildFiles do
            let text = File.ReadAllText(Path.Combine(root, relativePath))
            let matches = noWarnPattern.Matches text

            for index in 0 .. matches.Count - 1 do
                let matched = matches.[index]
                let body = matched.Groups.["body"].Value

                if Regex.IsMatch(body, "IL[23]") then
                    add
                        "LOCK.il-nowarn"
                        relativePath
                        (lineOfIndex text matched.Index)
                        (sprintf "%s suppresses IL2/IL3 AOT warnings" matched.Groups.["element"].Value)

        let codecProject = Path.Combine(root, "tests", "Ghcp.CodecTests", "Ghcp.CodecTests.csproj")

        if File.Exists codecProject then
            let text = File.ReadAllText codecProject
            let index = text.IndexOf("TestHost", StringComparison.OrdinalIgnoreCase)

            if index >= 0 then
                add
                    "LOCK.testhost-codec"
                    "tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj"
                    (lineOfIndex text index)
                    "Ghcp.CodecTests must not reference TestHost (it runs under NativeAOT)"

        findings
        |> Seq.sortBy (fun finding -> finding.Path, finding.Line, finding.Rule)
        |> Seq.toList
