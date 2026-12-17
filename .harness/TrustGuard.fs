namespace Ghcp.Harness

module TrustGuard =

    open System
    open System.IO
    open System.Text.RegularExpressions

    type TrustFinding =
        { Rule: string
          Path: string
          Line: int
          Message: string }

    [<Literal>]
    let private SnapshotPath = "tests/Ghcp.HostTests/Platform/TrustStoreSnapshot.cs"

    [<Literal>]
    let private TrustAnchorsPath = "src/Ghcp/Features/UpstreamDispatch/UpstreamTrustAnchors.cs"

    [<Literal>]
    let private HttpClientSetupPath = "src/Ghcp/Features/UpstreamDispatch/CopilotHttpClientSetup.cs"

    type private Rule =
        { Id: string
          Pattern: Regex
          Applies: string -> bool
          CodeOnly: bool
          Report: string -> Match -> bool
          Message: string -> string }

    let private isSource (path: string) : bool = path.StartsWith("src/", StringComparison.Ordinal)

    let private isSnapshot (path: string) : bool = String.Equals(path, SnapshotPath, StringComparison.Ordinal)

    let private callbackPattern = Regex("RemoteCertificateValidationCallback", RegexOptions.Compiled)

    let private handlerFactoryPattern =
        Regex("new\\s+(SocketsHttpHandler|HttpClientHandler)\\b|AddHttpClient\\s*\\(", RegexOptions.Compiled)

    let private unicodeEscapePattern =
        Regex(@"\\u[0-9A-Fa-f]{4}|\\U[0-9A-Fa-f]{8}", RegexOptions.Compiled)

    let private snapshotMutationPattern =
        Regex(@"\??\.\s*(?:AddRange|Add|RemoveRange|Remove|Import)\s*\(", RegexOptions.Compiled)

    let private snapshotAllowedReceivers =
        set [ "thumbprints"; "_testCertificates"; "result._testCertificates" ]

    let private everyMatch (_: string) (_: Match) : bool = true

    let private receiverBefore (line: string) (matchIndex: int) (matchText: string) : string =
        let dotOffset = matchText.IndexOf('.')
        let mutable index = matchIndex + dotOffset - 1

        while index >= 0 && Char.IsWhiteSpace line.[index] do
            index <- index - 1

        let endIndex = index

        while index >= 0 && (Char.IsLetterOrDigit line.[index] || line.[index] = '_' || line.[index] = '.') do
            index <- index - 1

        if endIndex < index + 1 then
            ""
        else
            line.Substring(index + 1, endIndex - index)

    /// Mechanical half of the Goal 0004c trust-store rule. The patterns mirror the contract's
    /// `git grep` checks and run over raw source text, so a banned identifier is rejected even in
    /// a comment or string, matching `git grep`; allowlisted call sites are the only exceptions.
    /// The snapshot rules key on syntax shape, never on a receiver identifier name; the unicode
    /// escape rule runs on `CSharpDeclarations.codeOnly` so literal escapes stay legal.
    let private rules : Rule list =
        [ { Id = "TRUST.banned-store-access"
            Pattern =
                Regex(
                    "X509Store|DangerousAcceptAnyServerCertificateValidator|ServerCertificateCustomValidationCallback|SslCertificateTrust|AllowUnknownCertificateAuthority|CertificateChainPolicy\\s*(?:\\?\\?|\\?)?=|ServerCertificateChain",
                    RegexOptions.Compiled)
            Applies = fun path -> not (isSnapshot path)
            CodeOnly = false
            Report = everyMatch
            Message = fun value -> sprintf "banned certificate-store or validation API '%s'" value }
          { Id = "TRUST.banned-certificate-context"
            Pattern = Regex("SslStreamCertificateContext", RegexOptions.Compiled)
            Applies = fun _ -> true
            CodeOnly = false
            Report = everyMatch
            Message = fun value -> sprintf "banned server certificate context type '%s'" value }
          { Id = "TRUST.banned-verification-flags"
            Pattern = Regex("X509VerificationFlags\\.", RegexOptions.Compiled)
            Applies = isSource
            CodeOnly = false
            Report = everyMatch
            Message = fun value -> sprintf "banned verification-flag override '%s'" value }
          { Id = "TRUST.snapshot-read-only"
            Pattern = Regex("\\bOpenFlags\\b(?!\\.ReadOnly\\b)", RegexOptions.Compiled)
            Applies = isSnapshot
            CodeOnly = false
            Report = everyMatch
            Message = fun _ -> "trust-store snapshot may only use OpenFlags.ReadOnly" }
          { Id = "TRUST.snapshot-store-shape"
            Pattern =
                Regex(
                    "(?<!using var store = new )\\bX509Store\\b|\\bX509Store\\s*\\([^;]*,[^;]*,",
                    RegexOptions.Compiled)
            Applies = isSnapshot
            CodeOnly = false
            Report = everyMatch
            Message =
                fun value ->
                    sprintf
                        "trust-store snapshot may only bind a store as using var store = new X509Store(name, location) without an OpenFlags constructor, not '%s'"
                        value }
          { Id = "TRUST.snapshot-store-mutation"
            Pattern = snapshotMutationPattern
            Applies = isSnapshot
            CodeOnly = false
            Report =
                fun line matched ->
                    let receiver = receiverBefore line matched.Index matched.Value
                    not (snapshotAllowedReceivers.Contains receiver)
            Message =
                fun value ->
                    sprintf
                        "trust-store snapshot may not call a store-mutating method on a non-allowlisted receiver through '%s'"
                        value }
          { Id = "TRUST.remote-callback-allowlist"
            Pattern = callbackPattern
            Applies = fun path -> isSource path && path <> TrustAnchorsPath
            CodeOnly = false
            Report = everyMatch
            Message = fun _ -> "RemoteCertificateValidationCallback belongs only in UpstreamTrustAnchors.cs" }
          { Id = "TRUST.handler-factory-allowlist"
            Pattern = handlerFactoryPattern
            Applies = fun path -> isSource path && path <> HttpClientSetupPath
            CodeOnly = false
            Report = everyMatch
            Message = fun _ -> "upstream handlers and AddHttpClient belong only in CopilotHttpClientSetup.cs" }
          { Id = "TRUST.macos-key-storage"
            Pattern = Regex("PersistKeySet|MachineKeySet", RegexOptions.Compiled)
            Applies = fun _ -> true
            CodeOnly = false
            Report = everyMatch
            Message = fun value -> sprintf "PKCS#12 persistence flag '%s' is banned; load with default flags" value }
          { Id = "TRUST.unicode-escape"
            Pattern = unicodeEscapePattern
            Applies = fun path -> isSource path || isSnapshot path
            CodeOnly = true
            Report = everyMatch
            Message =
                fun value ->
                    sprintf "unicode escape sequence '%s' obfuscates code; write the identifier literally" value } ]

    let private allowlistRequirements : (string * Regex) list =
        [ TrustAnchorsPath, callbackPattern
          HttpClientSetupPath, handlerFactoryPattern ]

    let sourceFiles (root: string) : string list =
        Repo.enumerateSourceFiles root [ "src"; "tools"; "tests" ] [ ".cs" ]

    let private splitLines (text: string) : string[] =
        text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')

    let scan (root: string) : TrustFinding list =
        let findings = ResizeArray<TrustFinding>()

        for relativePath in sourceFiles root do
            let active = rules |> List.filter (fun rule -> rule.Applies relativePath)

            if not active.IsEmpty then
                let text = File.ReadAllText(Path.Combine(root, relativePath))
                let mutable rawLines : string[] option = None
                let mutable codeLines : string[] option = None

                let linesFor (codeOnly: bool) : string[] =
                    if codeOnly then
                        match codeLines with
                        | Some lines -> lines
                        | None ->
                            let lines =
                                if unicodeEscapePattern.IsMatch text then
                                    CSharpDeclarations.codeOnly text |> splitLines
                                else
                                    [||]

                            codeLines <- Some lines
                            lines
                    else
                        match rawLines with
                        | Some lines -> lines
                        | None ->
                            let lines = splitLines text
                            rawLines <- Some lines
                            lines

                for rule in active do
                    let lines = linesFor rule.CodeOnly

                    for lineIndex in 0 .. lines.Length - 1 do
                        let line = lines.[lineIndex]

                        for matched in rule.Pattern.Matches(line) do
                            if rule.Report line matched then
                                findings.Add
                                    { Rule = rule.Id
                                      Path = relativePath
                                      Line = lineIndex + 1
                                      Message = rule.Message matched.Value }

        if Directory.Exists(Path.Combine(root, "src")) then
            for relativePath, pattern in allowlistRequirements do
                let path = Path.Combine(root, relativePath)

                let present =
                    File.Exists path
                    && File.ReadLines path |> Seq.exists (fun line -> pattern.IsMatch line)

                if not present then
                    findings.Add
                        { Rule = "TRUST.allowlist-missing"
                          Path = relativePath
                          Line = 0
                          Message = sprintf "allowlisted file no longer matches '%s'" (pattern.ToString()) }

        findings
        |> Seq.sortBy (fun finding -> finding.Path, finding.Line, finding.Rule)
        |> Seq.toList
