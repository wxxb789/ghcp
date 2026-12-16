namespace Ghcp.Harness

module PlatformGuard =

    open System
    open System.IO
    open System.Text.RegularExpressions

    type PlatformFinding =
        { Rule: string
          Path: string
          Line: int
          Message: string }

    [<Literal>]
    let private OsCheckRule = "R9.os-check-outside-platform"

    [<Literal>]
    let private DirectiveRule = "R9.platform-directive"

    let private osCheckPattern =
        Regex(
            @"\bOperatingSystem\s*\.\s*Is[A-Za-z0-9_]*\b|\bRuntimeInformation\s*\.\s*(?:IsOSPlatform|OSDescription|OSArchitecture)\b",
            RegexOptions.Compiled
        )

    let private directivePattern =
        Regex(@"(?m)^[ \t]*#[ \t]*(?:if|elif)\b(?<condition>[^\r\n]*)", RegexOptions.Compiled)

    let private platformSymbolPattern =
        Regex(@"\b(?:WINDOWS_UWP|WINDOWS|LINUX|MACOS|OSX|ANDROID|IOS|TVOS)\b", RegexOptions.Compiled)

    let private lineOfIndex (text: string) (index: int) : int =
        let mutable line = 1

        for offset in 0 .. min (index - 1) (text.Length - 1) do
            if text.[offset] = '\n' then
                line <- line + 1

        line

    let private isPlatformFile (relativePath: string) : bool =
        relativePath.Split('/') |> Array.contains "Platform"

    let scan (root: string) : PlatformFinding list =
        let findings = ResizeArray<PlatformFinding>()

        for relativePath in Repo.enumerateSourceFiles root [ "src"; "tools"; "tests"; "bench" ] [ ".cs" ] do
            if not (isPlatformFile relativePath) then
                let text = File.ReadAllText(Path.Combine(root, relativePath))
                let code = CSharpDeclarations.codeOnly text

                let osChecks = osCheckPattern.Matches code

                for index in 0 .. osChecks.Count - 1 do
                    let matched = osChecks.[index]

                    findings.Add
                        { Rule = OsCheckRule
                          Path = relativePath
                          Line = lineOfIndex code matched.Index
                          Message = sprintf "%s is an OS check outside a Platform/ folder" (matched.Value.Trim()) }

                let directives = directivePattern.Matches code

                for index in 0 .. directives.Count - 1 do
                    let matched = directives.[index]
                    let condition = matched.Groups.["condition"].Value
                    let symbol = platformSymbolPattern.Match condition

                    if symbol.Success then
                        findings.Add
                            { Rule = DirectiveRule
                              Path = relativePath
                              Line = lineOfIndex code matched.Index
                              Message = sprintf "conditional compilation on %s outside a Platform/ folder" symbol.Value }

        findings
        |> Seq.sortBy (fun finding -> finding.Path, finding.Line, finding.Rule)
        |> Seq.toList
