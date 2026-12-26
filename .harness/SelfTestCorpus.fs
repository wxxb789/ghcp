namespace Ghcp.Harness

/// Self-test cases for the recorded corpus: the guard's minimum rule, manifest plants, prose plants,
/// content-class plants, and the capture driver's unlisted-request rule.
module SelfTestCorpus =

    open System
    open System.IO
    open System.Text
    open System.Text.Json
    open CorpusJson
    open CorpusGuard
    open CorpusGuardModel

    let private promptText = "plain prompt"

    let private promptsJson = """{"schema":1,"prompts":[{"name":"plain","text":"plain prompt","args":[]}]}"""

    /// The run's own counter file. The manifest copies its `ignored` array, so a fixture that plants one must plant
    /// the other: a guard finding then means the planted rule fired, never a fixture mismatch.
    let private ignoredJson (defect: string option) : string =
        let entry method path count =
            sprintf """{"method":"%s","path":"%s","count":%d}""" method path count

        let entries =
            match defect with
            | Some "ignoredRequests" -> [ entry "HEAD" "/x" 3 ]
            | Some "ignoredRequestsRootProbes" -> [ entry "HEAD" "/" 3 ]
            | Some "ignoredRequestsMethod" -> [ entry "POST" "/" 3 ]
            | Some "ignoredRequestsCount" -> [ entry "GET" "/" 0 ]
            | Some "ignoredRequestsDuplicate" -> [ entry "GET" "/" 3; entry "GET" "/" 1 ]
            | _ -> [ entry "GET" "/" 3 ]

        """{"schema":1,"ignored":[""" + String.Join(",", entries) + "]}"

    let private pinJson = """{"name":"@anthropic-ai/claude-code","version":"2.1.100"}"""

    let private mismatchedPinJson = """{"name":"@anthropic-ai/claude-code","version":"2.1.101"}"""

    let private vocabularyJson =
        """{"schema":1,"words":["plain","prompt","filler"],"files":[],"largeFile":{"path":"big/large.txt","lines":1,"wordsPerLine":1},"image":{"path":"assets/pixel.png","base64":"AA=="}}"""

    let private body (n: int) =
        sprintf
            """{"model":"claude-sonnet-5","max_tokens":%d,"messages":[{"role":"user","content":[{"type":"text","text":"%s"}]}]}"""
            (16 + n)
            promptText

    let private fillerText = filler 300

    let private proseBody (systemText: string) =
        sprintf
            """{"model":"claude-sonnet-5","max_tokens":32,"system":[{"type":"text","text":"%s"}],"messages":[{"role":"user","content":[{"type":"text","text":"%s"}]}]}"""
            systemText
            promptText

    let private temporaryRoot () =
        Path.Combine(Path.GetTempPath(), "ghcp-selftest-corpus-" + Path.GetRandomFileName())

    /// The digests are taken where the bytes are written, so the manifest never has to index a byte-bearing
    /// collection back.
    let private writeManifest (corpus: string) (recorded: (string * string)[]) (defect: string option) (prose: (string * string * int) list) =
        let promptsDigest = sha256 (File.ReadAllBytes(Path.Combine(corpus, "capture", "prompts.json")))
        let buffer = new MemoryStream()

        using (new Utf8JsonWriter(buffer)) (fun writer ->
            let planted name plantedValue current = if defect = Some name then plantedValue else current

            writer.WriteStartObject()

            writer.WriteString(
                "producer",
                match defect with
                | Some "producer" -> "someone-else@9.9.9"
                | _ -> "@anthropic-ai/claude-code@2.1.100"
            )

            writer.WriteStartObject("cliPackage")
            writer.WriteString("name", "@anthropic-ai/claude-code")
            writer.WriteString("version", "2.1.100")
            writer.WriteString("integrity", "sha512-plant")
            writer.WriteEndObject()
            writer.WriteString("captureDate", "2026-12-24")
            writer.WriteString("os", (planted "os" "windows" "linux"))
            writer.WriteString("rid", "linux-x64")
            writer.WriteStartObject("enforcement")
            writer.WriteString("method", (planted "method" "env-flags" "unshare-net"))
            writer.WriteNumber("uid", (if defect = Some "uid" then 0 else 1001))
            writer.WriteStartArray("interfacesUp")

            match defect with
            | Some "interfacesUp" -> writer.WriteStringValue "eth0"
            | _ -> writer.WriteStringValue "lo"

            writer.WriteEndArray()
            writer.WriteStartObject("egressProbe")
            writer.WriteString("target", "192.0.2.1:9")
            writer.WriteString("result", "refused")
            writer.WriteNumber("elapsedMs", 501)
            writer.WriteEndObject()
            writer.WriteEndObject()

            match defect with
            | Some "workflowRunId" -> writer.WriteNull "workflowRunId"
            | _ -> writer.WriteNumber("workflowRunId", 51567098688L)

            writer.WriteString("promptsSha256", promptsDigest)
            writer.WriteStartArray("redactionRules")
            writer.WriteEndArray()
            writer.WriteStartArray("prose")

            for file, pointer, originalBytes in prose do
                writer.WriteStartObject()
                writer.WriteString("file", file)
                writer.WriteString("pointer", pointer)
                writer.WriteString("originalSha256", sha256OfString fillerText)
                writer.WriteNumber("originalBytes", originalBytes)
                writer.WriteEndObject()

            writer.WriteEndArray()
            writer.WriteStartObject("proseBlocksReplaced")
            writer.WriteEndObject()
            writer.WriteStartArray("ignoredRequests")
            writer.WriteStartObject()
            writer.WriteString(
                "method",
                (planted "ignoredRequestsMethod" "POST" (planted "ignoredRequests" "HEAD" (planted "ignoredRequestsRootProbes" "HEAD" "GET")))
            )
            writer.WriteString("path", (planted "ignoredRequests" "/x" "/"))
            writer.WriteNumber("count", (planted "ignoredRequestsCount" 0 3))
            writer.WriteEndObject()
            // A second member proves the root-probe class is a set: another listed method is allowed, a
            // duplicate of the same method is not.
            if defect = Some "ignoredRequestsDuplicate" then
                writer.WriteStartObject()
                writer.WriteString("method", "GET")
                writer.WriteString("path", "/")
                writer.WriteNumber("count", 1)
                writer.WriteEndObject()
            writer.WriteEndArray()
            writer.WriteStartObject("counts")
            writer.WriteNumber("messages/claude-code", recorded.Length)
            writer.WriteNumber("count_tokens/claude-code", 0)
            writer.WriteEndObject()
            writer.WriteStartArray("files")

            for path, digest in recorded do
                writer.WriteStartObject()
                writer.WriteString("path", path)
                writer.WriteString("sha256", digest)
                writer.WriteEndObject()

            writer.WriteEndArray()
            writer.WriteBoolean("scratchDeleted", defect <> Some "scratchDeleted")
            writer.WriteEndObject())

        File.WriteAllBytes(Path.Combine(corpus, "corpus-manifest.json"), buffer.ToArray())

    /// Builds a temporary repository whose corpus tree holds the given recorded bodies.
    let private build
        (recorded: string list)
        (synthetic: int)
        (defect: string option)
        (prose: (string * string * int) list)
        (mutate: string -> unit)
        : string =
        let root = temporaryRoot ()

        try
            let corpus = Path.Combine(root, "tests", "Ghcp.CodecTests", "Fixtures", "Corpus")
            let capture = Path.Combine(corpus, "capture")
            Directory.CreateDirectory capture |> ignore
            File.WriteAllText(Path.Combine(capture, "prompts.json"), promptsJson)
            File.WriteAllText(
                Path.Combine(capture, "cli-pin.json"),
                (if defect = Some "cliPinMismatch" then mismatchedPinJson else pinJson)
            )
            File.WriteAllText(Path.Combine(capture, "scratch-vocabulary.json"), vocabularyJson)

            let written = ResizeArray<string * string>()

            if not recorded.IsEmpty then
                let messages = Path.Combine(corpus, "messages", "claude-code")
                Directory.CreateDirectory messages |> ignore

                // A plain index loop: the bodies are byte arrays, and no F# collection module may touch them.
                for index in 0 .. recorded.Length - 1 do
                    let name = sprintf "case-%02d.json" (index + 1)
                    let bytes = Encoding.UTF8.GetBytes recorded.[index]
                    File.WriteAllBytes(Path.Combine(messages, name), bytes)
                    written.Add("messages/claude-code/" + name, sha256 bytes)

            if synthetic > 0 then
                let messages = Path.Combine(corpus, "messages", "synthetic")
                Directory.CreateDirectory messages |> ignore

                for index in 1..synthetic do
                    File.WriteAllText(
                        Path.Combine(messages, sprintf "syn-%02d.json" index),
                        body (1000 + index),
                        UTF8Encoding(false)
                    )

            if defect <> Some "no-manifest" then
                writeManifest corpus (written.ToArray()) defect prose
                File.WriteAllText(
                    Path.Combine(corpus, "ignored.json"),
                    (if defect = Some "ignoredMalformed" then "{ not json" else ignoredJson defect),
                    UTF8Encoding(false)
                )

            mutate corpus
            root
        with _ ->
            try
                Directory.Delete(root, recursive = true)
            with _ ->
                ()

            reraise ()

    let private inspect (root: string) = CorpusGuard.inspect root

    let private rules (report: Report) = report.Findings |> List.map _.Rule |> List.distinct

    let private guardCase (name: string) (expectedRule: string) (buildTree: unit -> string) : string * Lazy<bool * string> =
        name,
        lazy (
            let root = buildTree ()

            try
                let report = inspect root
                let found = rules report
                let passed = List.contains expectedRule found

                passed,
                sprintf "%s (real %d, all %d) %s" (String.Join(", ", found)) report.RealUnique report.AllUnique (if passed then "ok" else "missing " + expectedRule)
            finally
                try
                    Directory.Delete(root, recursive = true)
                with _ ->
                    ())

    let private minimumCase
        (name: string)
        (expectedReal: int)
        (expectedAll: int)
        (buildTree: unit -> string)
        : string * Lazy<bool * string> =
        name,
        lazy (
            let root = buildTree ()

            try
                let report = inspect root
                let found = rules report

                let passed =
                    List.contains "corpus-guard.minimum" found
                    && report.RealUnique = expectedReal
                    && report.AllUnique = expectedAll

                passed, sprintf "real %d, all %d, %s" report.RealUnique report.AllUnique (String.Join(", ", found))
            finally
                try
                    Directory.Delete(root, recursive = true)
                with _ ->
                    ())

    let private cleanCase (name: string) (buildTree: unit -> string) : string * Lazy<bool * string> =
        name,
        lazy (
            let root = buildTree ()

            try
                let report = inspect root
                let found = rules report
                found.IsEmpty, sprintf "%s (real %d, all %d)" (String.Join(", ", found)) report.RealUnique report.AllUnique
            finally
                try
                    Directory.Delete(root, recursive = true)
                with _ ->
                    ())

    /// The threshold case must pass: no `minimum` finding and the exact unique counts.
    let private thresholdCase
        (name: string)
        (expectedReal: int)
        (expectedAll: int)
        (buildTree: unit -> string)
        : string * Lazy<bool * string> =
        name,
        lazy (
            let root = buildTree ()

            try
                let report = inspect root
                let found = rules report

                let passed =
                    not (List.contains "corpus-guard.minimum" found)
                    && report.RealUnique = expectedReal
                    && report.AllUnique = expectedAll

                passed, sprintf "real %d, all %d, %s" report.RealUnique report.AllUnique (String.Join(", ", found))
            finally
                try
                    Directory.Delete(root, recursive = true)
                with _ ->
                    ())

    let private captureCase (name: string) (lines: string list) (expected: (string * string) list) : string * Lazy<bool * string> =
        name,
        lazy (
            let unlisted = CorpusCapture.unlistedFromLines lines

            unlisted = expected, sprintf "%A" unlisted)

    let private unlistedLine (method: string) (path: string) =
        sprintf """{"method":"%s","path":"%s","served":false}""" method path

    let private servedLine =
        """{"method":"POST","path":"/v1/messages","served":true,"body":"{}","bodySha256":"00"}"""

    let private cleanBuild = (fun () -> build (List.init 40 body) 10 None [] ignore)

    let private proseBuild (systemText: string) (originalBytes: int) (proseFile: string) =
        fun () ->
            build
                [ proseBody systemText; body 1 ]
                10
                None
                [ (proseFile, "/system/0/text", originalBytes) ]
                ignore

    let private classPlant (payload: string) =
        fun () ->
            build
                (List.init 40 body)
                10
                None
                []
                (fun corpus ->
                    File.WriteAllText(Path.Combine(corpus, "messages", "claude-code", "plant.json"), payload, UTF8Encoding(false)))

    let caseNames =
        [ "corpus-guard.minimum.synthetic-only"
          "corpus-guard.minimum.39-real"
          "corpus-guard.minimum.40-real-49-unique"
          "corpus-guard.minimum.duplicates"
          "corpus-guard.minimum.at-threshold"
          "corpus-guard.clean"
          "corpus-guard.filler-long"
          "corpus-guard.non-json"
          "corpus-guard.host"
          "corpus-guard.email"
          "corpus-guard.home-path"
          "corpus-guard.key-prefix"
          "corpus-guard.jwt"
          "corpus-guard.auth-header"
          "corpus-guard.blob"
          "corpus-guard.email-escaped"
          "corpus-guard.home-path-escaped"
          "corpus-guard.home-path.not-user"
          "corpus-guard.home-path.nbsp"
          "corpus-guard.blob.odd-hex"
          "corpus-guard.blob.unpadded"
          "corpus-guard.host.uppercase"
          "corpus-guard.host-separator"
          "corpus-guard.host-url-separator"
          "corpus-guard.email-separator"
          "corpus-guard.scp-separator"
          "corpus-guard.email-escaped-nested"
          "corpus-guard.manifest.enforcement.method"
          "corpus-guard.manifest.os"
          "corpus-guard.manifest.uid"
          "corpus-guard.manifest.interfacesUp"
          "corpus-guard.manifest.producer"
          "corpus-guard.manifest.scratchDeleted"
          "corpus-guard.manifest.workflowRunId"
          "corpus-guard.manifest.ignoredRequests"
          "corpus-guard.manifest.ignoredRequests-duplicate"
          "corpus-guard.manifest.ignoredRequests-count"
          "corpus-guard.manifest.ignoredRequests-method"
          "corpus-guard.manifest.root-probes"
          "corpus-guard.manifest.files"
          "corpus-guard.manifest.capture-byte"
          "corpus-guard.manifest.cliPackage.version"
          "corpus-guard.manifest.ignored-malformed"
          "corpus-guard.scratch-deleted"
          "corpus-guard.machine-name"
          "corpus-guard.prose"
          "corpus-guard.prose-unlisted"
          "corpus-guard.prose-user-text"
          "corpus-guard.prose-tool-result"
          "corpus-guard.prose-user-text-40"
          "corpus-guard.prose-tool-result-40"
          "corpus-capture.unlisted.head-subpath"
          "corpus-capture.unlisted.get-subpath"
          "corpus-capture.unlisted.post-root"
          "corpus-capture.unlisted.get-root-query"
          "corpus-capture.unlisted.head-root-query"
          "corpus-capture.unlisted.double-slash"
          "corpus-capture.unlisted.lowercase-get"
          "corpus-capture.unlisted.lowercase-head"
          "corpus-capture.unlisted.models"
          "corpus-capture.unlisted.put-messages"
          "corpus-capture.unlisted.dot-segment"
          "corpus-capture.unlisted.dot-dot-segment"
          "corpus-capture.only-get-root"
          "corpus-capture.multi-object-file"
          "corpus-capture.scratch-git-failure"
          "corpus-capture.scratch-abort-cleanup"
          "corpus-capture.stdout-to-file"
          "corpus-json.pointer-escapes"
          "corpus-manifest.missing-outfile" ]

    let cases (root: string) : (string * Lazy<bool * string>) list =
        let _ = root

        let manifestPlant (name: string) (defect: string) (rule: string) =
            guardCase name rule (fun () ->
                build (List.init 40 body) 10 (Some defect) [] (fun corpus -> File.WriteAllText(Path.Combine(corpus, "messages", "claude-code", "edited.json"), body 500, UTF8Encoding(false))))

        [ minimumCase "corpus-guard.minimum.synthetic-only" 0 28 (fun () -> build [] 28 (Some "no-manifest") [] ignore)
          minimumCase "corpus-guard.minimum.39-real" 39 67 (fun () -> build (List.init 39 body) 28 None [] ignore)
          minimumCase "corpus-guard.minimum.40-real-49-unique" 40 49 (fun () -> build (List.init 40 body) 9 None [] ignore)
          minimumCase "corpus-guard.minimum.duplicates" 39 67 (fun () ->
              build (List.init 39 body @ [ body 0; body 1 ]) 28 None [] ignore)
          cleanCase "corpus-guard.clean" cleanBuild
          cleanCase
              "corpus-guard.filler-long"
              (fun () ->
                  build
                      // A >200-byte pure filler leaf outside every prose pointer: the 200-byte branch must skip it.
                      (List.init 40 (fun n ->
                          sprintf
                              """{"note":"%s","model":"claude-sonnet-5","max_tokens":%d,"messages":[{"role":"user","content":[{"type":"text","text":"%s"}]}]}"""
                              (filler 240)
                              (16 + n)
                              promptText))
                      10
                      None
                      []
                      ignore)
          thresholdCase "corpus-guard.minimum.at-threshold" 40 50 cleanBuild
          guardCase "corpus-guard.non-json" "corpus-guard.non-json" (fun () ->
              build (List.init 40 body) 10 None [] (fun corpus ->
                  File.WriteAllText(Path.Combine(corpus, "messages", "claude-code", "plant.json"), "{ not json", UTF8Encoding(false))))
          guardCase "corpus-guard.host" "corpus-guard.host" (classPlant """{"note":"see http://evil.example.net/path"}""")
          guardCase "corpus-guard.email" "corpus-guard.email" (classPlant """{"note":"mail someone@elsewhere.com"}""")
          guardCase "corpus-guard.home-path" "corpus-guard.home-path" (classPlant """{"note":"/home/runner/notes.txt"}""")
          guardCase "corpus-guard.key-prefix" "corpus-guard.key-prefix" (classPlant(sprintf """{"note":"%s plant"}""" ("sk" + "-ant-api03-plant")))
          guardCase
              "corpus-guard.jwt"
              "corpus-guard.jwt"
              (classPlant(sprintf """{"note":"%s"}""" ("eyJhbGciOiJIUzI1NiJ9" + "." + "eyJzdWIiOiIxMjM0NTY3ODkwIn0" + "." + "c2lnbmF0dXJl")))
          guardCase "corpus-guard.auth-header" "corpus-guard.auth-header" (classPlant """{"headers":{"authorization":"Bearer plant"}}""")
          guardCase "corpus-guard.blob" "corpus-guard.blob" (classPlant """{"note":"QUJDREVGR0hJSktMTU5PUFFSU1RVVldYWVphYmNkZWZnaGlq"}""")
          guardCase "corpus-guard.email-escaped" "corpus-guard.email" (classPlant """{"note":"mail escaped\u0040example.org"}""")
          guardCase "corpus-guard.home-path-escaped" "corpus-guard.home-path" (classPlant """{"note":"C:\\\\Users\\\\runner\\\\notes.txt"}""")
          // The contract's `home <x>` is equality with `user`, not containment: a sibling account still names a
          // home directory, and the tokenizer splits at Unicode whitespace exactly as the old scanner did.
          guardCase "corpus-guard.home-path.not-user" "corpus-guard.home-path" (classPlant """{"note":"/home/user1/.ssh/id_rsa"}""")
          guardCase "corpus-guard.home-path.nbsp" "corpus-guard.home-path" (classPlant """{"note":"see\u00A0/home/alice/notes.txt"}""")
          // The blob class is lexical: an odd-length hex token and an unpadded base64 token still count.
          guardCase "corpus-guard.blob.odd-hex" "corpus-guard.blob" (classPlant(sprintf """{"note":"%s"}""" (String.replicate 33 "a")))
          guardCase "corpus-guard.blob.unpadded" "corpus-guard.blob" (classPlant(sprintf """{"note":"%s"}""" (String.replicate 41 "A")))
          // A bare host is matched case-insensitively, as the top-level-domain table always was.
          guardCase "corpus-guard.host.uppercase" "corpus-guard.host" (classPlant """{"note":"EVIL.COM"}""")
          guardCase "corpus-guard.host-separator" "corpus-guard.host" (classPlant """{"note":"`evil.example.org`"}""")
          guardCase "corpus-guard.host-url-separator" "corpus-guard.host" (classPlant """{"note":"url=https://evil.example.net/x"}""")
          guardCase "corpus-guard.email-separator" "corpus-guard.email" (classPlant """{"note":"someone@elsewhere.com."}""")
          guardCase "corpus-guard.scp-separator" "corpus-guard.host" (classPlant """{"note":"git@evil.example.net:repo.git"}""")
          guardCase "corpus-guard.email-escaped-nested" "corpus-guard.email" (classPlant """{"outer":{"inner":{"note":"nested\\u0040example.org"}}}""")
          manifestPlant "corpus-guard.manifest.enforcement.method" "method" "corpus-guard.manifest.enforcement.method"
          manifestPlant "corpus-guard.manifest.os" "os" "corpus-guard.manifest.os"
          manifestPlant "corpus-guard.manifest.uid" "uid" "corpus-guard.manifest.enforcement.uid"
          manifestPlant "corpus-guard.manifest.interfacesUp" "interfacesUp" "corpus-guard.manifest.enforcement.interfacesUp"
          manifestPlant "corpus-guard.manifest.producer" "producer" "corpus-guard.manifest.producer"
          manifestPlant "corpus-guard.manifest.scratchDeleted" "scratchDeleted" "corpus-guard.manifest.scratchDeleted"
          manifestPlant "corpus-guard.manifest.workflowRunId" "workflowRunId" "corpus-guard.manifest.workflowRunId"
          manifestPlant "corpus-guard.manifest.ignoredRequests" "ignoredRequests" "corpus-guard.manifest.ignoredRequests"
          manifestPlant
              "corpus-guard.manifest.ignoredRequests-duplicate"
              "ignoredRequestsDuplicate"
              "corpus-guard.manifest.ignoredRequests"
          manifestPlant
              "corpus-guard.manifest.ignoredRequests-count"
              "ignoredRequestsCount"
              "corpus-guard.manifest.ignoredRequests"
          manifestPlant
              "corpus-guard.manifest.ignoredRequests-method"
              "ignoredRequestsMethod"
              "corpus-guard.manifest.ignoredRequests"
          guardCase "corpus-guard.manifest.cliPackage.version" "corpus-guard.manifest.cliPackage.version" (fun () ->
              build (List.init 40 body) 10 (Some "cliPinMismatch") [] ignore)
          guardCase "corpus-guard.manifest.ignored-malformed" "corpus-guard.manifest.ignoredRequests" (fun () ->
              build (List.init 40 body) 10 (Some "ignoredMalformed") [] ignore)
          cleanCase "corpus-guard.manifest.root-probes" (fun () -> build (List.init 40 body) 10 (Some "ignoredRequestsRootProbes") [] ignore)
          "corpus-json.pointer-escapes",
          lazy (
              // RFC 6901: a `~` in a key becomes `~0` and a `/` becomes `~1`, and the tree still round-trips byte
              // for byte, so the pointers a prose entry names stay valid for keys that are paths.
              let bytes = Encoding.UTF8.GetBytes """{"a~b/c":"v","deep":{"x/y~z":"w"}}"""
              let parsed = parse bytes
              let pointers = strings [] parsed |> List.map (fun (segments, _) -> pointer segments)
              let expected = [ "/a~0b~1c"; "/deep/x~1y~0z" ]
              let missing = expected |> List.filter (fun pointer -> not (List.contains pointer pointers))

              missing.IsEmpty && structurallyEqual parsed (parse (encode parsed)) && encode parsed = bytes,
              if missing.IsEmpty then
                  "escaped pointers and a byte-identical round trip"
              else
                  sprintf "pointers missing %s" (String.Join(", ", missing)))
          guardCase "corpus-guard.manifest.files" "corpus-guard.manifest.files" (fun () ->
              build (List.init 40 body) 10 None [] (fun corpus ->
                  let target = Path.Combine(corpus, "messages", "claude-code", "case-01.json")
                  File.WriteAllText(target, body 400, UTF8Encoding(false))))
          // A recorded request byte edited after the manifest was written, named as the goal names it.
          guardCase "corpus-guard.manifest.capture-byte" "corpus-guard.manifest.files" (fun () ->
              build (List.init 40 body) 10 None [] (fun corpus ->
                  let target = Path.Combine(corpus, "messages", "claude-code", "case-02.json")
                  File.WriteAllText(target, body 401, UTF8Encoding(false))))
          guardCase "corpus-guard.scratch-deleted" "corpus-guard.manifest.scratchDeleted" (fun () ->
              build (List.init 40 body) 10 (Some "scratchDeleted") [] ignore)
          guardCase "corpus-guard.machine-name" "corpus-guard.machine-name" (classPlant(sprintf """{"note":"%s"}""" Environment.MachineName))
          guardCase "corpus-guard.prose" "corpus-guard.prose" (fun () ->
              build [ proseBody ("x" + filler 299); body 1 ] 10 None [ ("messages/claude-code/case-01.json", "/system/0/text", 300) ] ignore)
          // A 201-byte non-filler leaf outside every prose pointer, so the >200-byte unlisted-leaf branch
          // (not the missing-prose-entry branch) is the proof that must fail when the threshold check goes.
          guardCase "corpus-guard.prose-unlisted" "corpus-guard.prose-unlisted" (classPlant (sprintf """{"note":"unlisted prose leaf %s"}""" (System.String('x', 181))))
          guardCase "corpus-guard.prose-user-text" "corpus-guard.prose-user-text" (fun () ->
              build [ sprintf """{"model":"claude-sonnet-5","max_tokens":32,"messages":[{"role":"user","content":[{"type":"text","text":"unlisted user text that is far longer than forty bytes"}]}]}""" ] 10 None [] ignore)
          guardCase "corpus-guard.prose-tool-result" "corpus-guard.prose-tool-result" (fun () ->
              build
                  [ """{"model":"claude-sonnet-5","max_tokens":32,"messages":[{"role":"user","content":[{"type":"tool_result","tool_use_id":"toolu_1","content":[{"type":"text","text":"unlisted tool result text that is far longer than forty bytes"}]}]}]}""" ]
                  10
                  None
                  []
                  ignore)
          guardCase "corpus-guard.prose-user-text-40" "corpus-guard.prose-user-text" (fun () ->
              build [ sprintf """{"model":"claude-sonnet-5","max_tokens":32,"messages":[{"role":"user","content":[{"type":"text","text":"%s"}]}]}""" (System.String('x', 40)) ] 10 None [] ignore)
          guardCase "corpus-guard.prose-tool-result-40" "corpus-guard.prose-tool-result" (fun () ->
              build
                  [ sprintf """{"model":"claude-sonnet-5","max_tokens":32,"messages":[{"role":"user","content":[{"type":"tool_result","tool_use_id":"toolu_1","content":[{"type":"text","text":"%s"}]}]}]}""" (System.String('x', 40)) ]
                  10
                  None
                  []
                  ignore)
          captureCase "corpus-capture.unlisted.head-subpath" [ (unlistedLine "HEAD" "/x") ] [ ("HEAD", "/x") ]
          captureCase "corpus-capture.unlisted.get-subpath" [ (unlistedLine "GET" "/x") ] [ ("GET", "/x") ]
          captureCase "corpus-capture.unlisted.post-root" [ (unlistedLine "POST" "/") ] [ ("POST", "/") ]
          captureCase "corpus-capture.unlisted.get-root-query" [ (unlistedLine "GET" "/?x=1") ] [ ("GET", "/?x=1") ]
          captureCase "corpus-capture.unlisted.head-root-query" [ (unlistedLine "HEAD" "/?x=1") ] [ ("HEAD", "/?x=1") ]
          captureCase "corpus-capture.unlisted.double-slash" [ (unlistedLine "GET" "//") ] [ ("GET", "//") ]
          captureCase "corpus-capture.unlisted.lowercase-get" [ (unlistedLine "get" "/") ] [ ("get", "/") ]
          captureCase "corpus-capture.unlisted.lowercase-head" [ (unlistedLine "head" "/") ] [ ("head", "/") ]
          captureCase "corpus-capture.unlisted.models" [ (unlistedLine "GET" "/v1/models") ] [ ("GET", "/v1/models") ]
          captureCase "corpus-capture.unlisted.put-messages" [ (unlistedLine "PUT" "/v1/messages") ] [ ("PUT", "/v1/messages") ]
          captureCase "corpus-capture.unlisted.dot-segment" [ (unlistedLine "GET" "/./") ] [ ("GET", "/./") ]
          captureCase "corpus-capture.unlisted.dot-dot-segment" [ (unlistedLine "HEAD" "/x/..") ] [ ("HEAD", "/x/..") ]
          captureCase "corpus-capture.only-get-root" [ servedLine; servedLine ] [] ]

        @ [ "corpus-capture.multi-object-file",
            lazy (
                // One capture file is a stream of JSON values, one per request: the second object must not be an
                // "invalid after a single JSON value" reader error.
                let directory = temporaryRoot ()

                try
                    Directory.CreateDirectory directory |> ignore
                    File.WriteAllText(Path.Combine(directory, "capture.jsonl"), servedLine + "\n" + unlistedLine "GET" "/x" + "\n")
                    let lines = CorpusCapture.readCaptureLines directory
                    let unlisted = CorpusCapture.unlistedFromElements lines
                    lines.Length = 2 && unlisted = [ ("GET", "/x") ], sprintf "%d element(s), %A" lines.Length unlisted
                finally
                    try
                        Directory.Delete(directory, recursive = true)
                    with _ ->
                        ());
            "corpus-capture.scratch-git-failure",
            lazy (
                // A git step that fails is an error, not a scratch repository with no commits.
                let missing = Path.Combine(Path.GetTempPath(), "ghcp-scratch-missing-" + Path.GetRandomFileName())

                match CorpusCapturePrompts.scratchShas missing with
                | Ok keys -> false, sprintf "%d key(s) from a missing directory" keys.Length
                | Error message -> not (String.IsNullOrEmpty message), message);
            "corpus-capture.scratch-abort-cleanup",
            lazy (
                // An aborted run removes the scratch tree as well, so raw capture JSONL never stays in temp.
                let directory = temporaryRoot ()
                Directory.CreateDirectory(Path.Combine(directory, "capture")) |> ignore
                File.WriteAllText(Path.Combine(directory, "capture", "requests.jsonl"), servedLine + "\n")
                let gone = CorpusCapture.deleteScratchRoot directory
                gone && not (Directory.Exists directory) && CorpusCapture.deleteScratchRoot directory,
                sprintf "deleted=%b exists=%b" gone (Directory.Exists directory));
            "corpus-capture.stdout-to-file",
            lazy (
                // Binary stdout is streamed straight into a file: the text path is never involved.
                let directory = temporaryRoot ()
                let target = Path.Combine(directory, "out.bin")

                try
                    Directory.CreateDirectory directory |> ignore
                    let executable, arguments, expected =
                        if OperatingSystem.IsWindows() then
                            "cmd", [ "/c"; "echo hello" ], "hello\r\n"
                        else
                            "sh", [ "-c"; "printf 'hello\\n'" ], "hello\n"

                    let ok = CorpusArtifacts.runCommandToFile executable directory arguments target
                    let bytes = Encoding.UTF8.GetString(File.ReadAllBytes target)
                    let failingArguments =
                        if OperatingSystem.IsWindows() then [ "/c"; "exit 3" ] else [ "-c"; "exit 3" ]
                    let missing = CorpusArtifacts.runCommandToFile executable directory failingArguments (Path.Combine(directory, "missing.bin"))

                    match ok, missing with
                    | Ok(), Error _ -> bytes = expected, sprintf "captured %d bytes" bytes.Length
                    | _ -> false, sprintf "ok=%A missing=%A" ok missing
                finally
                    try
                        Directory.Delete(directory, recursive = true)
                    with _ ->
                        ());
            "corpus-manifest.missing-outfile",
            lazy (
                // A file the capture record lists but the artifact tree lacks makes the import fail; the manifest may
                // only describe bodies that were copied and verified.
                let root = temporaryRoot ()

                try
                    let from = Path.Combine(root, "from")
                    let corpus = Path.Combine(root, "corpus")
                    let record = Path.Combine(root, "capture-record.json")
                    Directory.CreateDirectory from |> ignore
                    Directory.CreateDirectory corpus |> ignore
                    let digest = sha256 (Encoding.UTF8.GetBytes "{}")

                    File.WriteAllText(
                        record,
                        sprintf
                            """{"outFiles":[{"path":"messages/claude-code/case-01.json","sha256":"%s"}]}"""
                            digest,
                        UTF8Encoding(false)
                    )

                    let install = Path.Combine(root, "cli-install.json")
                    File.WriteAllText(install, """{"name":"@anthropic-ai/claude-code","version":"2.1.100","integrity":"sha512-x"}""", UTF8Encoding(false))

                    let exitCode =
                        CorpusManifest.run
                            root
                            [ "--capture-record"; record
                              "--install"; install
                              "--from"; from
                              "--run-id"; "1"
                              "--capture-date"; "2026-12-24"
                              "--corpus"; corpus ]

                    exitCode <> 0, sprintf "corpus-manifest exit %d" exitCode
                finally
                    try
                        Directory.Delete(root, recursive = true)
                    with _ ->
                        ())
          ]
