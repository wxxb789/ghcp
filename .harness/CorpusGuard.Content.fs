namespace Ghcp.Harness

/// `corpus-guard` check 3: credential, address, host and blob classes over the corpus tree.
module CorpusGuardContent =

    open System
    open System.Collections.Generic
    open System.Globalization
    open System.IO
    open System.Linq
    open System.Net
    open System.Net.Mail
    open System.Text
    open System.Text.Json
    open CorpusJson
    open CorpusRedaction
    open CorpusGuardModel

    // -------------------------------------------------------------- content

    /// Built by concatenation on purpose: no credential-shaped literal is committed.
    let keyPrefixes =
        [ "sk" + "-ant-api"
          "sk" + "-ant-"
          "gh" + "p_"
          "gh" + "o_"
          "gh" + "u_"
          "github" + "_pat_"
          "AK" + "IA"
          "xo" + "xb-"
          "AI" + "za" ]

    let allowedHosts =
        set [ "localhost"; "host.invalid"; "example.com"; "example.org"; "example.net"; "example.invalid" ]

    /// A bare token is treated as a host only when its last dot-segment is a plausible top-level domain; this
    /// keeps identifiers such as `output_config.format` or `readme.md` out of the host class.
    let topLevelDomains =
        set [ "com"; "org"; "net"; "invalid"; "io"; "dev"; "ai"; "sh"; "co"; "uk"; "de"; "fr"; "jp"; "cn"
              "test"; "example"; "local"; "internal" ]

    let isLoopbackLiteral (host: string) =
        match IPAddress.TryParse host with
        | true, address -> IPAddress.IsLoopback address
        | _ -> false

    /// True when the last JSON-pointer segment names the given member.
    let private pointerMember (segments: string list) (name: string) : bool =
        match List.tryLast segments with
        | Some last -> String.Equals(last, name, StringComparison.Ordinal)
        | None -> false

    /// True when the pointer ends with the given segment tail, in order.
    let private pointerAfter (segments: string list) (tail: string list) : bool =
        let segments = segments |> List.filter (fun segment -> segment.Length > 0) |> List.rev

        if segments.Length < tail.Length then
            false
        else
            List.forall2 (fun actual expected -> String.Equals(actual, expected, StringComparison.Ordinal)) (List.take tail.Length segments) (List.rev tail)

    let private fileNamed (path: string) (name: string) : bool =
        String.Equals(Path.GetFileName path, name, StringComparison.Ordinal)

    let hostFindings (path: string) (pointer: string) (token: ParsedText) : Finding list =
        let findings = ResizeArray<Finding>()

        let scpCandidate =
            match ParsedText.tokens (token, RuleTable.colon) with
            | [ host; target ] when ParsedText.length host > 0 && ParsedText.length target > 0 ->
                Some(
                    String.Concat(
                        [ "ssh://"
                          ParsedText.toParserInput host
                          "/"
                          ParsedText.toParserInput target ]
                    )
                )
            | _ -> None

        // A bare host and `host:port` are host-shaped too; a version number is rejected by the parser itself.
        let bareCandidate =
            if not (ParsedText.contains (token, RuleTable.dot))
               || ParsedText.contains (token, RuleTable.forwardSlash)
               || ParsedText.contains (token, RuleTable.backslash) then
                None
            else
                Some("http://" + ParsedText.toParserInput token)

        // The bare candidate only counts when the parsed host really ends in a known top-level domain.
        let endsInTopLevelDomain (uri: Uri) =
            topLevelDomains |> Set.exists (fun domain -> uri.Host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase))

        let candidates =
            [ yield ParsedText.toParserInput token, false
              match scpCandidate with
              | Some value -> yield value, false
              | None -> ()
              match bareCandidate with
              | Some value -> yield value, true
              | None -> () ]

        let parsed =
            candidates
            |> List.tryPick (fun (candidate, requiresTopLevelDomain) ->
                match Uri.TryCreate(candidate, UriKind.Absolute) with
                | true, uri when uri.Host.Length > 0 && (not requiresTopLevelDomain || endsInTopLevelDomain uri) ->
                    Some uri
                | _ -> None)

        match parsed with
        | None -> ()
        | Some uri ->
            let host = uri.Host
            let allowed = allowedHosts.Contains host || isLoopbackLiteral host

            if not allowed then
                findings.Add(finding "corpus-guard.host" path pointer (sprintf "host %s is not on the allowlist" host))

            let userInfo = uri.UserInfo

            if userInfo <> "" && userInfo <> "user" && userInfo <> "git" then
                findings.Add(finding "corpus-guard.host" path pointer (sprintf "userinfo %s is not allowed" userInfo))

        List.ofSeq findings

    let hasAlgorithm (header: string) : bool =
        try
            use document = JsonDocument.Parse header
            document.RootElement.TryGetProperty "alg" |> fst
        with _ ->
            false

    let jwtFindings (path: string) (pointer: string) (token: ParsedText) : Finding list =
        let pieces = ParsedText.tokens (token, RuleTable.dot)

        if pieces.Length <> 3 then
            []
        else
            let decode (piece: ParsedText) =
                try
                    // Base64url decodes the JWT alphabet directly: no `-`/`_` substitution and no padding.
                    let bytes = System.Buffers.Text.Base64Url.DecodeFromChars(ParsedText.toParserInput piece)
                    Some(Encoding.UTF8.GetString bytes)
                with _ ->
                    None

            match decode pieces.[0] with
            | Some header when (hasAlgorithm header) ->
                [ finding "corpus-guard.jwt" path pointer "a JWT header was found" ]
            | _ -> []

    let findings (corpus: string) : Finding list =
        let findings = ResizeArray<Finding>()
        let files = allCorpusFiles corpus

        /// Reads a leaf that was escaped once more: its characters are re-read as a JSON string body.
        let unescape (value: ParsedText) : ParsedText option =
            if not (ParsedText.contains (value, RuleTable.backslash)) then
                None
            else
                try
                    let body = "\"" + ParsedText.toParserInput value + "\""
                    use document = JsonDocument.Parse body
                    Some(ParsedText.ofJsonString document.RootElement)
                with _ ->
                    None

        let rec walk (path: string) (prefix: string list) (node: Node) =
            match node with
            | Object properties ->
                for name, value in properties do
                    let pointer = pointer (prefix @ [ escapeSegment name ])

                    if
                        (String.Equals(name.Raw, "authorization", StringComparison.OrdinalIgnoreCase)
                         || String.Equals(name.Raw, "x-api-key", StringComparison.OrdinalIgnoreCase))
                        && (match value with
                            | String text -> text.Raw <> Redacted
                            | _ -> false)
                    then
                        findings.Add(finding "corpus-guard.auth-header" path pointer "an auth header carries a value other than REDACTED")

                    walk path (prefix @ [ escapeSegment name ]) value
            | Array items -> items |> List.iteri (fun index item -> walk path (prefix @ [ string index ]) item)
            | String value ->
                let pointer = pointer prefix

                // A manifest's `file`/`pointer` members are corpus paths, not data: they carry no token class.
                let manifestPathMember =
                    (fileNamed path "corpus-manifest.json" || fileNamed path "capture-record.json")
                    && (pointerMember prefix "file" || pointerMember prefix "pointer" || pointerMember prefix "path")

                if
                    Environment.MachineName.Length > 2
                    && ParsedText.containsNeedle (value.Text, Environment.MachineName)
                then
                    findings.Add(finding "corpus-guard.machine-name" path pointer "a leaf carries the host machine name")

                for token in (if manifestPathMember then [] else ParsedText.scannedTokens value.Text) do
                    // An escaped leaf is checked both as written and after unescaping once.
                    let variants =
                        match unescape value.Text with
                        | Some decoded -> [ token; decoded ]
                        | _ -> [ token ]

                    for token in variants |> List.collect ParsedText.scannedTokens |> List.distinct do
                        let addresses =
                            ParsedText.tokens (token, RuleTable.at)
                            |> List.collect (fun piece -> ParsedText.tokens (piece, RuleTable.colon))
                            |> List.filter (fun piece -> ParsedText.length piece > 0)

                        for part in addresses do
                            // `$schema` is the structural JSON Schema identifier the tools declare, not a host
                            // the client contacts.
                            let hostClass =
                                if pointerMember prefix "$schema" then
                                    []
                                else
                                    hostFindings path pointer part

                            for item in hostClass @ jwtFindings path pointer part do
                                findings.Add item

                            match MailAddress.TryCreate(ParsedText.toParserInput token) with
                            | true, address ->
                                if address.Address <> "user@example.invalid" then
                                    findings.Add(finding "corpus-guard.email" path pointer (sprintf "email %s is not user@example.invalid" address.Address))
                            | _ -> ()

                            if keyPrefixes |> List.exists (fun prefix -> ParsedText.containsNeedle (part, prefix)) then
                                findings.Add(finding "corpus-guard.key-prefix" path pointer "a credential prefix was found")

                            let segments =
                                ParsedText.tokens (part, RuleTable.forwardSlash)
                                |> List.collect (fun piece -> ParsedText.tokens (piece, RuleTable.backslash))
                                |> List.filter (fun piece -> ParsedText.length piece > 0)

                            let homePath =
                                match segments with
                                | _ :: second :: _ when ParsedText.equals (second, RuleTable.usersSegment) -> true
                                | first :: _ :: _ when ParsedText.equals (first, RuleTable.usersSegment) -> true
                                | first :: user :: _ when ParsedText.equals (first, RuleTable.homeSegment) ->
                                    not (ParsedText.containsNeedle (user, UserName))
                                | first :: _ when ParsedText.equals (first, RuleTable.rootSegment) -> true
                                | _ -> false

                            if homePath then
                                findings.Add(
                                    finding
                                        "corpus-guard.home-path"
                                        path
                                        pointer
                                        (sprintf "home path %s was found" (ParsedText.display part))
                                )

                            let isHex =
                                ParsedText.length part >= 32
                                && (try
                                        Convert.FromHexString(ParsedText.toParserInput part) |> ignore
                                        true
                                    with :? FormatException ->
                                        false)

                            let isBase64 =
                                let buffer = Array.zeroCreate<byte> (ParsedText.length part)
                                let mutable written = 0

                                ParsedText.length part >= 32
                                && Convert.TryFromBase64String(ParsedText.toParserInput part, Span<byte> buffer, &written)

                            // The fixed 1x1 PNG is public: it is the redaction target and it is not a credential.
                            let pngExempt =
                                pointerAfter prefix [ "source"; "data" ]
                                || ParsedText.startsWith (value.Text, RuleTable.dataImagePrefix)
                                || (pointerAfter prefix [ "image"; "base64" ] && fileNamed path "scratch-vocabulary.json")

                            // A committed digest is a sha256 of redacted bytes, not a credential.
                            let digestExempt =
                                (fileNamed path "corpus-manifest.json" || fileNamed path "capture-record.json")
                                && (pointerMember prefix "sha256"
                                    || pointerMember prefix "originalSha256"
                                    || pointerMember prefix "promptsSha256"
                                    || pointerMember prefix "integrity")

                            if (isHex || isBase64) && not (pngExempt || digestExempt) then
                                findings.Add(
                                    finding
                                        "corpus-guard.blob"
                                        path
                                        pointer
                                        (sprintf "a %d-character blob was found" (ParsedText.length part))
                                )
            | _ -> ()

        for path in files do
            let absolute = Path.Combine(corpus, path)

            match
                try
                    Some(parse (File.ReadAllBytes absolute))
                with _ ->
                    None
            with
            | None -> findings.Add(finding "corpus-guard.non-json" path "" "the file is not JSON")
            | Some node -> walk path [] node

        List.ofSeq findings
