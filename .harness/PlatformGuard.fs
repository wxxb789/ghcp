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

    let private interopPattern =
        Regex(@"\b(?:LibraryImport|DllImport|NativeLibrary|UnmanagedCallersOnly)(?:Attribute)?\b|\bdelegate\s*\*", RegexOptions.Compiled)

    let private nativeLoadPattern =
        Regex(@"\bNativeLibrary\s*\.\s*(?:Try)?Load\s*\(|\busing\s+static\s+(?:global::\s*)?System\s*\.\s*Runtime\s*\.\s*InteropServices\s*\.\s*NativeLibrary\s*;", RegexOptions.Compiled)

    let private concreteBrokerPattern =
        Regex(@"\b(?:WinRtM365TokenBroker|MsalRuntimeM365TokenBroker)\b", RegexOptions.Compiled)

    let private brokerInterfacePattern = Regex(@"\bIM365TokenBroker\b", RegexOptions.Compiled)

    /// `using static System.OperatingSystem;` turns `IsWindows()` into an OS check the call pattern cannot
    /// see, and `using Os = System.OperatingSystem;` hides the same call behind an alias, so both import
    /// forms are rejected outside the platform folder.
    let private importPattern =
        Regex(
            @"\busing\s+(?:static\s+[A-Za-z0-9_.]*|(?:global::)?[A-Za-z_][A-Za-z0-9_]*\s*=\s*[A-Za-z0-9_.]*)\b(?:OperatingSystem|RuntimeInformation)\b",
            RegexOptions.Compiled
        )

    [<Literal>]
    let private PlatformFolder = "Platform"

    /// `src/<Project>/Platform/...` and the same shape at the other project roots. Only a segment directly
    /// below the project is the seam; a `Platform/` folder nested inside a feature is not.
    let private projectRoots = set [ "src"; "tools"; "tests"; "bench" ]

    let private lineOfIndex (text: string) (index: int) : int =
        let mutable line = 1

        for offset in 0 .. min (index - 1) (text.Length - 1) do
            if text.[offset] = '\n' then
                line <- line + 1

        line

    let private isPlatformFile (relativePath: string) : bool =
        let segments = relativePath.Split('/')
        segments.Length >= 3 && projectRoots.Contains segments.[0] && segments.[2] = PlatformFolder

    let scan (root: string) : PlatformFinding list =
        let findings = ResizeArray<PlatformFinding>()

        for relativePath in Repo.enumerateSourceFiles root [ "src"; "tools"; "tests"; "bench" ] [ ".cs" ] do
            let code = File.ReadAllText(Path.Combine(root, relativePath)) |> CSharpDeclarations.codeOnly

            let check (pattern: Regex) rule message =
                for matched in pattern.Matches code do
                    findings.Add
                        { Rule = rule
                          Path = relativePath
                          Line = lineOfIndex code matched.Index
                          Message = message }

            let test = relativePath.StartsWith("tests/", StringComparison.Ordinal)
            let filename = Path.GetFileNameWithoutExtension relativePath
            if relativePath.StartsWith("src/", StringComparison.Ordinal) then
                check nativeLoadPattern "R9.native-library-load" "Native loads must use an explicit platform loader with pinned search flags"

            if not test && relativePath <> "src/Ghcp/Platform/PlatformRegistration.cs"
               && not (isPlatformFile relativePath && concreteBrokerPattern.IsMatch filename) then
                check concreteBrokerPattern "R9.broker-type" "Concrete token broker names belong in PlatformRegistration"

            if not (isPlatformFile relativePath) then
                check interopPattern "R9.interop-outside-platform" "Native interop belongs under Platform/"

                if not test && relativePath <> "src/Ghcp/Features/M365BrokerCredential/M365BrokerChain.cs"
                   && relativePath <> "src/Ghcp/Features/M365BrokerCredential/M365BrokerCredential.cs" then
                    check brokerInterfacePattern "R9.broker-seam" "Only the M365 credential slice consumes token brokers"

                let osChecks = osCheckPattern.Matches code

                for index in 0 .. osChecks.Count - 1 do
                    let matched = osChecks.[index]

                    findings.Add
                        { Rule = OsCheckRule
                          Path = relativePath
                          Line = lineOfIndex code matched.Index
                          Message = sprintf "%s is an OS check outside a Platform/ folder" (matched.Value.Trim()) }

                let imports = importPattern.Matches code

                for index in 0 .. imports.Count - 1 do
                    let matched = imports.[index]

                    findings.Add
                        { Rule = OsCheckRule
                          Path = relativePath
                          Line = lineOfIndex code matched.Index
                          Message =
                            sprintf
                                "%s makes an OS check unscannable outside a Platform/ folder"
                                (matched.Value.Trim()) }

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
