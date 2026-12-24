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
    let private pointerMember (pointer: string) (name: string) : bool =
        match ParsedText.parts (ParsedText.Unsafe.wrap pointer, RuleTable.forwardSlash) |> List.tryLast with
        | Some last -> String.Equals(last, name, StringComparison.Ordinal)
        | None -> false

    /// True when the pointer ends with the given segment tail, in order.
    let private pointerAfter (pointer: string) (tail: string list) : bool =
        let segments =
            ParsedText.parts (ParsedText.Unsafe.wrap pointer, RuleTable.forwardSlash)
            |> List.filter (fun segment -> segment.Length > 0)
            |> List.rev

        if segments.Length < tail.Length then
            false
        else
            List.forall2 (fun actual expected -> String.Equals(actual, expected, StringComparison.Ordinal)) (List.take tail.Length segments) (List.rev tail)

    let private fileNamed (path: string) (name: string) : bool =
        String.Equals(Path.GetFileName path, name, StringComparison.Ordinal)

    let hostFindings (path: string) (pointer: string) (token: string) : Finding list =
        let findings = ResizeArray<Finding>()
        let text = ParsedText.Unsafe.wrap token

        let scpCandidate =
            match ParsedText.parts (text, RuleTable.colon) with
            | [ host; target ] when host.Length > 0 && target.Length > 0 -> Some("ssh://" + host + "/" + target)
            | _ -> None

        // A bare host, `host:port` and `host/path` are host-shaped too; a version number is not.
        let bareCandidate =
            let hasLetter = Enumerable.Any(token, Func<char, bool>(fun character -> Char.IsAsciiLetter character))

            if not (ParsedText.contains (text, RuleTable.dot))
               || not hasLetter
               || ParsedText.contains (text, RuleTable.forwardSlash)
               || ParsedText.contains (text, RuleTable.backslash) then
                None
            else
                let hostPart =
                    ParsedText.tokens (text, RuleTable.dot)
                    |> List.tryLast
                    |> Option.map (fun piece -> ParsedText.parts (piece, RuleTable.colon) |> List.tryHead)
                    |> Option.flatten
                    |> Option.defaultValue ""

                if topLevelDomains |> Set.exists (fun domain -> String.Equals(hostPart, domain, StringComparison.OrdinalIgnoreCase)) then
                    Some("http://" + token)
                else
                    None

        let candidates =
            [ yield token
              match scpCandidate with
              | Some value -> yield value
              | None -> ()
              match bareCandidate with
              | Some value -> yield value
              | None -> () ]

        let parsed =
            candidates
            |> List.tryPick (fun candidate ->
                match Uri.TryCreate(candidate, UriKind.Absolute) with
                | true, uri when uri.Host.Length > 0 -> Some uri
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

    let jwtFindings (path: string) (pointer: string) (token: string) : Finding list =
        let pieces = ParsedText.tokens (ParsedText.Unsafe.wrap token, RuleTable.dot)

        if pieces.Length <> 3 then
            []
        else
            let realized (piece: ParsedText) =
                match ParsedText.parts (piece, RuleTable.space) with
                | [ value ] -> value
                | _ -> ""

            let decode (piece: ParsedText) =
                let part = realized piece
                let padded =
                    match part.Length % 4 with
                    | 0 -> part
                    | 2 -> part + "=="
                    | 3 -> part + "="
                    | _ -> part

                let normalized =
                    ParsedText.parts (ParsedText.Unsafe.wrap padded, RuleTable.minus) |> String.concat "+"
                    |> ParsedText.Unsafe.wrap
                    |> fun text -> ParsedText.parts (text, RuleTable.underscore) |> String.concat "/"

                try
                    let bytes = Convert.FromBase64String normalized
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
        let unescape (value: string) : string option =
            if not (ParsedText.contains (ParsedText.Unsafe.wrap value, RuleTable.backslash)) then
                None
            else
                try
                    use document = JsonDocument.Parse("\"" + value + "\"")
                    document.RootElement.GetString() |> Option.ofObj
                with _ ->
                    None

        let rec walk (path: string) (prefix: string list) (node: Node) =
            match node with
            | Object properties ->
                for name, value in properties do
                    let pointer = pointer (prefix @ [ escapeSegment name ])

                    if
                        (String.Equals(name, "authorization", StringComparison.OrdinalIgnoreCase)
                         || String.Equals(name, "x-api-key", StringComparison.OrdinalIgnoreCase))
                        && (match value with
                            | String text -> text <> Redacted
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
                    && (pointerMember pointer "file"
                        || pointerMember pointer "pointer"
                        || pointerMember pointer "path")

                if
                    Environment.MachineName.Length > 2
                    && ParsedText.containsNeedle (ParsedText.Unsafe.wrap value, Environment.MachineName)
                then
                    findings.Add(finding "corpus-guard.machine-name" path pointer "a leaf carries the host machine name")

                for token in (if manifestPathMember then [] else tokens value) do
                    // An escaped leaf is checked both as written and after unescaping once.
                    let variants =
                        match unescape value with
                        | Some decoded when decoded <> value -> [ token; decoded ]
                        | _ -> [ token ]

                    for token in variants |> List.collect tokens |> List.distinct do
                        let addresses =
                            ParsedText.parts (ParsedText.Unsafe.wrap token, RuleTable.at)
                            |> List.collect (fun piece -> ParsedText.parts (ParsedText.Unsafe.wrap piece, RuleTable.colon))
                            |> List.filter (fun piece -> piece.Length > 0)

                        for part in addresses do
                            // `$schema` is the structural JSON Schema identifier the tools declare, not a host
                            // the client contacts.
                            let hostClass =
                                if pointerMember pointer "$schema" then
                                    []
                                else
                                    hostFindings path pointer part

                            for item in hostClass @ jwtFindings path pointer part do
                                findings.Add item

                            match MailAddress.TryCreate token with
                            | true, address ->
                                if address.Address <> "user@example.invalid" then
                                    findings.Add(finding "corpus-guard.email" path pointer (sprintf "email %s is not user@example.invalid" address.Address))
                            | _ -> ()

                            if keyPrefixes |> List.exists (fun prefix -> ParsedText.containsNeedle (ParsedText.Unsafe.wrap part, prefix)) then
                                findings.Add(finding "corpus-guard.key-prefix" path pointer "a credential prefix was found")

                            let segments =
                                ParsedText.parts (ParsedText.Unsafe.wrap part, RuleTable.forwardSlash)
                                |> List.collect (fun piece -> ParsedText.parts (ParsedText.Unsafe.wrap piece, RuleTable.backslash))
                                |> List.filter (fun piece -> piece.Length > 0)

                            let homePath =
                                match segments with
                                | _ :: "Users" :: _ -> true
                                | "Users" :: _ :: _ -> true
                                | "home" :: user :: _ -> not (String.Equals(user, UserName, StringComparison.Ordinal))
                                | "root" :: _ -> true
                                | _ -> false

                            if homePath then
                                findings.Add(finding "corpus-guard.home-path" path pointer (sprintf "home path %s was found" part))

                            let isHex =
                                part.Length >= 32
                                && Enumerable.All(part, Func<char, bool>(fun character -> Uri.IsHexDigit character))

                            let isBase64 =
                                part.Length >= 32
                                && Enumerable.All(
                                    part,
                                    Func<char, bool>(fun character ->
                                        Char.IsAsciiLetterOrDigit character
                                        || character = '+'
                                        || character = '/'
                                        || character = '=')
                                )

                            // The fixed 1x1 PNG is public: it is the redaction target and it is not a credential.
                            let pngExempt =
                                pointerAfter pointer [ "source"; "data" ]
                                || ParsedText.startsWith (ParsedText.Unsafe.wrap value, RuleTable.dataImagePrefix)
                                || (pointerAfter pointer [ "image"; "base64" ] && fileNamed path "scratch-vocabulary.json")

                            // A committed digest is a sha256 of redacted bytes, not a credential.
                            let digestExempt =
                                (fileNamed path "corpus-manifest.json" || fileNamed path "capture-record.json")
                                && (pointerMember pointer "sha256"
                                    || pointerMember pointer "originalSha256"
                                    || pointerMember pointer "promptsSha256"
                                    || pointerMember pointer "integrity")

                            if (isHex || isBase64) && not (pngExempt || digestExempt) then
                                findings.Add(finding "corpus-guard.blob" path pointer (sprintf "a %d-character blob was found" part.Length))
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
