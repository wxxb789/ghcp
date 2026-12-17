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
          Message: string -> string }

    let private isSource (path: string) : bool = path.StartsWith("src/", StringComparison.Ordinal)

    let private isSnapshot (path: string) : bool = String.Equals(path, SnapshotPath, StringComparison.Ordinal)

    let private callbackPattern = Regex("RemoteCertificateValidationCallback", RegexOptions.Compiled)

    let private handlerFactoryPattern =
        Regex("new\\s+(SocketsHttpHandler|HttpClientHandler)\\b|AddHttpClient\\s*\\(", RegexOptions.Compiled)

    /// Mechanical half of the Goal 0004c trust-store rule. The patterns mirror the contract's
    /// `git grep` checks and run over raw source text, so a banned identifier is rejected even in
    /// a comment or string, matching `git grep`; allowlisted call sites are the only exceptions.
    let private rules : Rule list =
        [ { Id = "TRUST.banned-store-access"
            Pattern =
                Regex(
                    "X509Store|DangerousAcceptAnyServerCertificateValidator|ServerCertificateCustomValidationCallback|SslCertificateTrust|AllowUnknownCertificateAuthority|CertificateChainPolicy\\s*(?:\\?\\?|\\?)?=|ServerCertificateChain",
                    RegexOptions.Compiled)
            Applies = fun path -> not (isSnapshot path)
            Message = fun value -> sprintf "banned certificate-store or validation API '%s'" value }
          { Id = "TRUST.banned-certificate-context"
            Pattern = Regex("SslStreamCertificateContext", RegexOptions.Compiled)
            Applies = fun _ -> true
            Message = fun value -> sprintf "banned server certificate context type '%s'" value }
          { Id = "TRUST.banned-verification-flags"
            Pattern = Regex("X509VerificationFlags\\.", RegexOptions.Compiled)
            Applies = isSource
            Message = fun value -> sprintf "banned verification-flag override '%s'" value }
          { Id = "TRUST.snapshot-read-only"
            Pattern =
                Regex(
                    "OpenFlags\\.(ReadWrite|MaxAllowed)|\\bstore\\.(Add|AddRange|Remove|RemoveRange)\\(",
                    RegexOptions.Compiled)
            Applies = isSnapshot
            Message = fun value -> sprintf "trust-store snapshot may only open stores read-only and never mutate a store through '%s'" value }
          { Id = "TRUST.remote-callback-allowlist"
            Pattern = callbackPattern
            Applies = fun path -> isSource path && path <> TrustAnchorsPath
            Message = fun _ -> "RemoteCertificateValidationCallback belongs only in UpstreamTrustAnchors.cs" }
          { Id = "TRUST.handler-factory-allowlist"
            Pattern = handlerFactoryPattern
            Applies = fun path -> isSource path && path <> HttpClientSetupPath
            Message = fun _ -> "upstream handlers and AddHttpClient belong only in CopilotHttpClientSetup.cs" }
          { Id = "TRUST.macos-key-storage"
            Pattern = Regex("PersistKeySet|MachineKeySet", RegexOptions.Compiled)
            Applies = fun _ -> true
            Message = fun value -> sprintf "PKCS#12 persistence flag '%s' is banned; load with default flags" value } ]

    let private allowlistRequirements : (string * Regex) list =
        [ TrustAnchorsPath, callbackPattern
          HttpClientSetupPath, handlerFactoryPattern ]

    let sourceFiles (root: string) : string list =
        Repo.enumerateSourceFiles root [ "src"; "tools"; "tests" ] [ ".cs" ]

    let scan (root: string) : TrustFinding list =
        let findings = ResizeArray<TrustFinding>()

        for relativePath in sourceFiles root do
            let active = rules |> List.filter (fun rule -> rule.Applies relativePath)

            if not active.IsEmpty then
                let lines = File.ReadAllLines(Path.Combine(root, relativePath))

                for lineIndex in 0 .. lines.Length - 1 do
                    let line = lines.[lineIndex]

                    for rule in active do
                        for matched in rule.Pattern.Matches(line) do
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
