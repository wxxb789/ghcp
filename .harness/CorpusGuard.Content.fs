namespace Ghcp.Harness

/// `corpus-guard` check 3: credential, address, host and blob classes over the corpus tree.
module CorpusGuardContent =

    open System
    open System.Collections.Generic
    open System.Globalization
    open System.IO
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

    let hostFindings (path: string) (pointer: string) (token: string) : Finding list =
        let findings = ResizeArray<Finding>()

        let scpCandidate =
            match token.IndexOf ':' with
            | -1 -> None
            | index -> Some("ssh://" + token.Substring(0, index) + "/" + token.Substring(index + 1))

        // A bare host, `host:port` and `host/path` are host-shaped too; a version number is not.
        let bareCandidate =
            if not (token.Contains('.', StringComparison.Ordinal))
               || not (token |> Seq.exists Char.IsAsciiLetter)
               || token.Contains('/', StringComparison.Ordinal)
               || token.Contains('\\', StringComparison.Ordinal) then
                None
            else
                let last = token.Split('.') |> Array.last
                let hostPart = last.Split(':').[0]

                if topLevelDomains.Contains(hostPart.ToLowerInvariant()) then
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
        let parts = token.Split('.')

        if parts.Length <> 3 then
            []
        else
            let decode (part: string) =
                let padded =
                    match part.Length % 4 with
                    | 0 -> part
                    | 2 -> part + "=="
                    | 3 -> part + "="
                    | _ -> part

                try
                    let bytes = Convert.FromBase64String(padded.Replace('-', '+').Replace('_', '/'))
                    Some(Encoding.UTF8.GetString bytes)
                with _ ->
                    None

            match decode parts.[0] with
            | Some header when (hasAlgorithm header) ->
                [ finding "corpus-guard.jwt" path pointer "a JWT header was found" ]
            | _ -> []

    let findings (corpus: string) : Finding list =
        let findings = ResizeArray<Finding>()
        let files = allCorpusFiles corpus

        /// Reads a leaf that was escaped once more: its characters are re-read as a JSON string body.
        let unescape (value: string) : string option =
            if not (value.Contains("\\", StringComparison.Ordinal)) then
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
                    (path.EndsWith("corpus-manifest.json", StringComparison.Ordinal)
                     || path.EndsWith("capture-record.json", StringComparison.Ordinal))
                    && (pointer.EndsWith("/file", StringComparison.Ordinal)
                        || pointer.EndsWith("/pointer", StringComparison.Ordinal)
                        || pointer.EndsWith("/path", StringComparison.Ordinal))

                if
                    Environment.MachineName.Length > 2
                    && value.Contains(Environment.MachineName, StringComparison.Ordinal)
                then
                    findings.Add(finding "corpus-guard.machine-name" path pointer "a leaf carries the host machine name")

                for token in (if manifestPathMember then [] else tokens value) do
                    // An escaped leaf is checked both as written and after unescaping once.
                    let variants =
                        match unescape value with
                        | Some decoded when decoded <> value -> [ token; decoded ]
                        | _ -> [ token ]

                    for token in variants |> List.collect tokens |> List.distinct do
                        for part in token.Split([| '@'; ':' |], StringSplitOptions.RemoveEmptyEntries) do
                            // `$schema` is the structural JSON Schema identifier the tools declare, not a host
                            // the client contacts.
                            let hostClass =
                                if pointer.EndsWith("/$schema", StringComparison.Ordinal) then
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

                            if keyPrefixes |> List.exists (fun prefix -> part.StartsWith(prefix, StringComparison.Ordinal)) then
                                findings.Add(finding "corpus-guard.key-prefix" path pointer "a credential prefix was found")

                            let segments = part.Split([| '/'; '\\' |], StringSplitOptions.RemoveEmptyEntries) |> Array.toList

                            let homePath =
                                match segments with
                                | _ :: "Users" :: _ -> true
                                | "Users" :: _ :: _ -> true
                                | "home" :: user :: _ -> not (String.Equals(user, UserName, StringComparison.Ordinal))
                                | "root" :: _ -> true
                                | _ -> false

                            if homePath then
                                findings.Add(finding "corpus-guard.home-path" path pointer (sprintf "home path %s was found" part))

                            let isHex = part.Length >= 32 && part |> Seq.forall (fun character -> Uri.IsHexDigit character)
                            let isBase64 =
                                part.Length >= 32
                                && part |> Seq.forall (fun character ->
                                    Char.IsAsciiLetterOrDigit character || character = '+' || character = '/' || character = '=')

                            // The fixed 1x1 PNG is public: it is the redaction target and it is not a credential.
                            let pngExempt =
                                pointer.EndsWith("/source/data", StringComparison.Ordinal)
                                || value.StartsWith("data:image/", StringComparison.Ordinal)
                                || (pointer.EndsWith("/image/base64", StringComparison.Ordinal)
                                    && path.EndsWith("scratch-vocabulary.json", StringComparison.Ordinal))

                            // A committed digest is a sha256 of redacted bytes, not a credential.
                            let digestExempt =
                                (path.EndsWith("corpus-manifest.json", StringComparison.Ordinal)
                                 || path.EndsWith("capture-record.json", StringComparison.Ordinal))
                                && (pointer.EndsWith("/sha256", StringComparison.Ordinal)
                                    || pointer.EndsWith("/originalSha256", StringComparison.Ordinal)
                                    || pointer.EndsWith("/promptsSha256", StringComparison.Ordinal)
                                    || pointer.EndsWith("/integrity", StringComparison.Ordinal))

                            if (isHex || isBase64) && not (pngExempt || digestExempt) then
                                findings.Add(finding "corpus-guard.blob" path pointer (sprintf "a %d-character blob was found" part.Length))
            | _ -> ()

        for path in files do
            let absolute = Path.Combine(corpus, path.Replace('/', Path.DirectorySeparatorChar))

            match
                try
                    Some(parse (File.ReadAllBytes absolute))
                with _ ->
                    None
            with
            | None -> findings.Add(finding "corpus-guard.non-json" path "" "the file is not JSON")
            | Some node -> walk path [] node

        List.ofSeq findings
