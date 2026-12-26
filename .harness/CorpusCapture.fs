namespace Ghcp.Harness

/// The recorded-corpus driver: it refuses to run outside the enforced sandbox, drives the mock with
/// scripted `claude -p` prompts, redacts every recorded body inside the sandbox, and publishes only the
/// redacted tree plus `capture-record.json`. Settings live in `CorpusCaptureModel.fs`, the inputs and mock
/// in `CorpusCaptureInputs.fs`, and the scripted runs in `CorpusCapturePrompts.fs`.
module CorpusCapture =

    open System
    open System.Collections.Generic
    open System.Diagnostics
    open System.Globalization
    open System.IO
    open System.Net
    open System.Net.NetworkInformation
    open System.Net.Sockets
    open System.Runtime.InteropServices
    open System.Text
    open System.Text.Json
    open System.Threading.Tasks
    open CorpusJson
    open CorpusRedaction
    open CorpusCaptureModel
    open CorpusCaptureInputs
    open CorpusCapturePrompts

    type private CapturedBody =
        { Prompt: string
          Index: int
          Path: string
          Body: byte[] }

    /// A precondition failed: the driver reports it and publishes nothing.
    exception private CaptureAborted of string

    let readCaptureLines (captureDirectory: string) : JsonElement list =
        if not (Directory.Exists captureDirectory) then
            []
        else
            // A capture file is a stream of top-level JSON values, so read it with Utf8JsonReader instead of
            // splitting raw lines: no line reader, no text splitting, and the same elements the mock wrote.
            Directory.EnumerateFiles(captureDirectory, "*.jsonl")
            |> Seq.sortWith (fun left right -> String.CompareOrdinal(left, right))
            |> Seq.collect (fun path ->
                let bytes = File.ReadAllBytes path
                // A capture file holds one JSON value per request, so the reader must accept a stream of them.
                let mutable reader = Utf8JsonReader(ReadOnlySpan bytes, JsonReaderOptions(AllowMultipleValues = true))
                let elements = ResizeArray<JsonElement>()

                while reader.Read() do
                    if reader.TokenType = JsonTokenType.StartObject then
                        use document = JsonDocument.ParseValue(&reader)
                        elements.Add(document.RootElement.Clone())

                elements |> List.ofSeq)
            |> List.ofSeq

    /// The driver's rule over parsed elements: every value with `served: false` aborts the run.
    let unlistedFromElements (elements: JsonElement list) : (string * string) list =
        elements
        |> List.choose (fun parsed ->
            let served = parsed.GetProperty("served").GetBoolean()

            if served then
                None
            else
                Some(
                    parsed.GetProperty("method").GetString() |> Option.ofObj |> Option.defaultValue "",
                    parsed.GetProperty("path").GetString() |> Option.ofObj |> Option.defaultValue ""
                ))

    /// The driver's JSONL rule: every line with `served: false` aborts the run and is listed by method and path.
    let unlistedFromLines (lines: string list) : (string * string) list =
        lines
        |> List.filter (fun line -> line.Length > 0)
        |> List.map JsonElement.Parse
        |> unlistedFromElements

    let sha256 (bytes: byte[]) : string = Convert.ToHexStringLower(Security.Cryptography.SHA256.HashData bytes)

    /// Deletes the scratch tree whether the run published or aborted, so raw capture JSONL never stays in temp.
    let deleteScratchRoot (path: string) : bool =
        if Directory.Exists path then
            try
                Directory.Delete(path, recursive = true)
            with _ ->
                ()

        not (Directory.Exists path)

    let writeEnforcement (path: string) (enforcement: Enforcement) : unit =
        let buffer = new MemoryStream()

        using (new Utf8JsonWriter(buffer, writerOptions)) (fun writer ->
            writer.WriteStartObject()
            writer.WriteString("method", enforcement.Method)
            writer.WriteNumber("uid", int enforcement.Uid)
            writer.WriteStartArray("interfacesUp")
            for name in enforcement.InterfacesUp do
                writer.WriteStringValue name
            writer.WriteEndArray()
            writer.WriteStartObject("egressProbe")
            writer.WriteString("target", EgressTarget)
            writer.WriteString("result", enforcement.EgressResult)
            writer.WriteNumber("elapsedMs", enforcement.EgressElapsedMs)
            writer.WriteEndObject()
            writer.WriteEndObject()
            writer.Flush())

        let directory = Path.GetDirectoryName path

        if not (String.IsNullOrEmpty directory) then
            Directory.CreateDirectory directory |> ignore

        File.WriteAllBytes(path, buffer.ToArray())
        printfn "corpus-capture: enforcement=%s" (Encoding.UTF8.GetString(buffer.ToArray()))

    let writeCaptureRecord
        (outputDirectory: string)
        (enforcement: Enforcement)
        (prose: ProseEntry list)
        (proseBlocks: (string * int) list)
        (scratchDeleted: bool)
        : unit =
        let files =
            Directory.EnumerateFiles(outputDirectory, "*", SearchOption.AllDirectories)
            |> Seq.map (CorpusGuardModel.relative outputDirectory)
            |> Seq.filter (fun path -> path <> "capture-record.json")
            |> Seq.sortWith (fun left right -> String.CompareOrdinal(left, right))
            |> Seq.map (fun path -> path, sha256 (File.ReadAllBytes(Path.Combine(outputDirectory, path))))
            |> Seq.toList

        let buffer = new MemoryStream()

        using (new Utf8JsonWriter(buffer, writerOptions)) (fun writer ->
            writer.WriteStartObject()
            writer.WriteNumber("schema", 1)
            writer.WriteBoolean("scratchDeleted", scratchDeleted)
            writer.WriteNumber("rawFilesWritten", 0)
            writer.WriteStartObject("enforcement")
            writer.WriteString("method", enforcement.Method)
            writer.WriteNumber("uid", int enforcement.Uid)
            writer.WriteStartArray("interfacesUp")
            for name in enforcement.InterfacesUp do
                writer.WriteStringValue name
            writer.WriteEndArray()
            writer.WriteStartObject("egressProbe")
            writer.WriteString("target", EgressTarget)
            writer.WriteString("result", enforcement.EgressResult)
            writer.WriteNumber("elapsedMs", enforcement.EgressElapsedMs)
            writer.WriteEndObject()
            writer.WriteEndObject()
            writer.WriteStartArray("prose")
            for entry in prose do
                writer.WriteStartObject()
                writer.WriteString("file", entry.File)
                writer.WriteString("pointer", entry.Pointer)
                writer.WriteString("originalSha256", entry.OriginalSha256)
                writer.WriteNumber("originalBytes", entry.OriginalBytes)
                writer.WriteEndObject()
            writer.WriteEndArray()
            writer.WriteStartObject("proseBlocksReplaced")
            for file, count in proseBlocks |> List.sortWith (fun (left, _) (right, _) -> String.CompareOrdinal(left, right)) do
                writer.WriteNumber(file, count)
            writer.WriteEndObject()
            writer.WriteStartArray("outFiles")
            for path, digest in files do
                writer.WriteStartObject()
                writer.WriteString("path", path)
                writer.WriteString("sha256", digest)
                writer.WriteEndObject()
            writer.WriteEndArray()
            writer.WriteEndObject()
            writer.Flush())

        File.WriteAllBytes(Path.Combine(outputDirectory, "capture-record.json"), buffer.ToArray())

    let copyFile (source: string) (destination: string) =
        Directory.CreateDirectory(Path.GetDirectoryName destination) |> ignore
        File.Copy(source, destination, overwrite = true)

    // -------------------------------------------------------------------- run

    let installFacts (path: string) : Map<string, JsonElement> =
        use document = readJson path
        let root = document.RootElement

        [ "name"; "version"; "versionLine"; "installExit"; "versionExit" ]
        |> List.choose (fun name ->
            match root.TryGetProperty name with
            | true, value -> Some(name, value.Clone())
            | _ -> None)
        |> Map.ofList

    /// The first line of `claude --version`, trimmed: the contract compares it to `versionLine` as one line.
    let claudeVersionLine (settings: Settings) (project: string) (environment: (string * string) list) : ParsedText option =
        let cliBin = Path.Combine(settings.CliPrefix, "bin")
        let inheritedPath = environment |> List.tryFind (fun (name, _) -> name = "PATH") |> Option.map snd |> Option.defaultValue ""
        let childEnvironment =
            ("PATH", Some(cliBin + string Path.PathSeparator + inheritedPath))
            :: (environment |> List.filter (fun (name, _) -> name <> "PATH") |> List.map (fun (name, value) -> name, Some value))
        let result = Proc.runCaptureInEnv project childEnvironment "claude" [ "--version" ]

        // A failed `claude --version` is not a version: an empty stdout would otherwise match an empty record.
        if result.ExitCode <> 0 then
            None
        else
            ParsedText.ofCapturedLine result
            |> List.tryHead
            |> Option.map ParsedText.trimmed

    let longestFirst (values: (string * string) list) : (string * string) list =
        values
        |> List.filter (fun (search, _) -> search.Length > 0)
        |> List.distinctBy fst
        |> List.sortWith (fun (left, _) (right, _) -> right.Length.CompareTo left.Length)

    let runCapture (root: string) (arguments: string list) : int =
        match parseArguments arguments with
        | Error message ->
            error message
            2
        | Ok settings ->
            match preconditions settings.Method with
            | Error findings ->
                for finding in findings do
                    error finding

                1
            | Ok enforcement ->
                let scratchRoot =
                    Path.Combine(Path.GetTempPath(), "ghcp-corpus-" + Path.GetRandomFileName())

                let project = Path.Combine(scratchRoot, "project")
                let home = Path.Combine(scratchRoot, "home")
                let config = Path.Combine(scratchRoot, "config")
                let temporary = Path.Combine(scratchRoot, "tmp")
                let captureDirectory = Path.Combine(scratchRoot, "capture")
                let outputDirectory = settings.OutDirectory
                let mutable mock: Proc.ChildProcess option = None
                let mutable exitCode = 1

                try
                    for directory in [ project; home; config; temporary; captureDirectory; outputDirectory ] do
                        Directory.CreateDirectory directory |> ignore

                    let facts = installFacts settings.InstallPath

                    // Every precondition is fatal: a run that cannot prove its inputs publishes nothing.
                    let fail (message: string) =
                        error message
                        exitCode <- 1
                        raise (CaptureAborted message)

                    let exitRecorded (name: string) =
                        match facts.TryFind name with
                        | Some value when value.ValueKind = JsonValueKind.Number -> value.GetInt32()
                        | _ -> -1

                    if exitRecorded "installExit" <> 0 || exitRecorded "versionExit" <> 0 then
                        fail "cli-install.json does not record installExit 0 and versionExit 0"

                    let installVersion =
                        match facts.TryFind "version" with
                        | Some value when value.ValueKind = JsonValueKind.String -> value.GetString() |> Option.ofObj |> Option.defaultValue ""
                        | _ -> ""

                    if installVersion = "" then
                        fail "cli-install.json does not record the installed version"

                    let pinPath = Path.Combine(settings.Fixtures, "capture", "cli-pin.json")

                    if not (File.Exists pinPath) then
                        fail(sprintf "the pinned CLI is missing: %s" pinPath)
                    else
                        use pin = readJson pinPath
                        let pinVersion = requiredString pin.RootElement "version" pinPath

                        if pinVersion <> installVersion then
                            fail(sprintf "cli-install.json version %s is not the pinned %s" installVersion pinVersion)

                    let versionLine =
                        match facts.TryFind "versionLine" with
                        | Some value when value.ValueKind = JsonValueKind.String -> value.GetString() |> Option.ofObj |> Option.defaultValue ""
                        | _ -> ""

                    let baseEnvironment =
                        [ "PATH",
                          (match Environment.GetEnvironmentVariable "PATH" with
                           | null -> "/usr/local/bin:/usr/bin:/bin"
                           | value -> value)
                          "HOME", home
                          "USER", UserName
                          "LOGNAME", UserName
                          "TMPDIR", temporary
                          "LANG", "C.UTF-8"
                          "TERM", "dumb"
                          "CLAUDE_CONFIG_DIR", config
                          "DISABLE_TELEMETRY", "1"
                          "DISABLE_AUTOUPDATER", "1" ]

                    let reportedVersion = claudeVersionLine settings project baseEnvironment

                    // Both sides are the same trimmed line: the contract compares the strings, never tokenizes.
                    let recordedVersion =
                        match facts.TryFind "versionLine" with
                        | Some value when value.ValueKind = JsonValueKind.String ->
                            Some(ParsedText.trimmed (ParsedText.ofJsonString value))
                        | _ -> None

                    if reportedVersion <> recordedVersion then
                        fail(
                            sprintf
                                "claude --version does not equal the install job's versionLine %s"
                                versionLine
                        )

                    let words, pngBase64, scratchRootElement = vocabulary settings.Fixtures
                    writeScratch project scratchRootElement

                    let scratchCommits =
                        match scratchShas project with
                        | Ok commits ->
                            if commits.IsEmpty then
                                fail "the scratch repository has no commits"

                            commits
                        | Error message -> fail message

                    let promptList = prompts settings.Fixtures
                    let apiKey = "sk-ant-capture-" + Guid.NewGuid().ToString("N")

                    let rules =
                        { Substitutions =
                            longestFirst
                                ([ project, ProjectRoot
                                   scratchRoot, HomeRoot
                                   Path.TrimEndingDirectorySeparator(Path.GetTempPath()), HomeRoot
                                   (match Environment.GetEnvironmentVariable "HOME" with
                                    | null -> ""
                                    | value -> value),
                                   HomeRoot
                                   Environment.UserName, UserName
                                   Environment.MachineName, HostName
                                   apiKey, Redacted ]
                                  @ CorpusRedaction.keyedSubstitutions scratchCommits)
                          Vocabulary = words
                          Prompts = promptList |> List.map _.Text
                          PngBase64 = pngBase64 }

                    let port = freePort ()
                    let script = Path.Combine(settings.Fixtures, "capture", "response-script.json")
                    mock <- Some(startMock root project port script captureDirectory)

                    if not (waitForPort port) then
                        fail(sprintf "the capture mock did not start on 127.0.0.1:%d" port)
                    else
                        let baseUrl = sprintf "http://127.0.0.1:%d" port
                        let captured = ResizeArray<CapturedBody>()
                        let mutable seen = 0

                        for prompt in promptList do
                            let outcome = runPrompt settings project home config temporary baseUrl apiKey prompt
                            let lines = readCaptureLines captureDirectory
                            let fresh = lines |> List.skip (min seen lines.Length)
                            seen <- lines.Length
                            let served = fresh |> List.filter (fun line -> line.GetProperty("served").GetBoolean())

                            let stdoutLines =
                                ParsedText.ofCapturedLine outcome.Capture |> List.length

                            printfn
                                "corpus-capture: prompt %s exit=%d timedOut=%b served=%d stdoutLines=%d"
                                prompt.Name
                                outcome.ExitCode
                                outcome.TimedOut
                                served.Length
                                stdoutLines

                            if outcome.ExitCode <> 0 then
                                printfn "corpus-capture: prompt %s stderr=%s" prompt.Name outcome.Stderr

                            // A prompt that failed, timed out or reached no request leaves a corpus that cannot
                            // claim the listed cases were run.
                            if outcome.ExitCode <> 0 || outcome.TimedOut || served.IsEmpty then
                                fail(
                                    sprintf
                                        "prompt %s produced no served request (exit=%d timedOut=%b)"
                                        prompt.Name
                                        outcome.ExitCode
                                        outcome.TimedOut
                                )

                            for index, line in served |> List.indexed do
                                captured.Add
                                    { Prompt = prompt.Name
                                      Index = index + 1
                                      Path = line.GetProperty("path").GetString() |> Option.ofObj |> Option.defaultValue ""
                                      Body =
                                        Encoding.UTF8.GetBytes(
                                            line.GetProperty("body").GetString() |> Option.ofObj |> Option.defaultValue ""
                                        ) }

                        mock |> Option.iter Proc.stopChild
                        mock <- None

                        let unlisted =
                            readCaptureLines captureDirectory
                            |> unlistedFromElements
                            |> List.map (fun (method, path) -> method + " " + path)

                        if not unlisted.IsEmpty then
                            for entry in unlisted do
                                error("unlisted request: " + entry)

                            error "the capture aborted: an unlisted request was served 404; nothing was published"
                        else
                            let written = HashSet<string>(StringComparer.Ordinal)
                            let prose = ResizeArray<ProseEntry>()
                            let blocks = Dictionary<string, int>(StringComparer.Ordinal)
                            let mutable messages = 0
                            let mutable countTokens = 0
                            let mutable findings = 0

                            for body in captured do
                                let folder =
                                    if String.Equals(body.Path, "/v1/messages", StringComparison.Ordinal) then
                                        "messages/claude-code"
                                    elif String.Equals(body.Path, "/v1/messages/count_tokens", StringComparison.Ordinal) then
                                        "count_tokens/claude-code"
                                    else
                                        ""

                                let digest = sha256 body.Body
                                let file = sprintf "%s/%s-%d.json" folder body.Prompt body.Index

                                if folder = "" then
                                    error(sprintf "a served request had an unexpected path %s" body.Path)
                                    findings <- findings + 1
                                elif written.Add digest then
                                    match redact rules file body.Body with
                                    | Ok redaction ->
                                        let destination = Path.Combine(outputDirectory, file)
                                        Directory.CreateDirectory(Path.GetDirectoryName destination) |> ignore
                                        File.WriteAllBytes(destination, redaction.Body)
                                        prose.AddRange redaction.Prose

                                        if redaction.ProseBlocks > 0 then
                                            let existing =
                                                match blocks.TryGetValue file with
                                                | true, count -> count
                                                | _ -> 0

                                            blocks.[file] <- existing + redaction.ProseBlocks

                                        if String.Equals(folder, "messages/claude-code", StringComparison.Ordinal) then
                                            messages <- messages + 1
                                        else
                                            countTokens <- countTokens + 1
                                    | Error errors ->
                                        for message in errors do
                                            error message

                                        findings <- findings + errors.Length

                            let ignoredPath = Path.Combine(captureDirectory, "ignored.json")

                            if File.Exists ignoredPath then
                                copyFile ignoredPath (Path.Combine(outputDirectory, "ignored.json"))

                            let scratchDeleted = deleteScratchRoot scratchRoot
                            writeCaptureRecord outputDirectory enforcement (List.ofSeq prose) (blocks |> Seq.map (fun pair -> pair.Key, pair.Value) |> List.ofSeq) scratchDeleted
                            writeEnforcement (Path.Combine(root, "artifacts", "logs", "corpus-enforcement.json")) enforcement

                            printfn
                                "corpus-capture: enforcement method=%s uid=%d interfaces=%d egress=%s"
                                enforcement.Method
                                (int enforcement.Uid)
                                enforcement.InterfacesUp.Length
                                enforcement.EgressResult

                            for pair in blocks |> Seq.sortWith (fun left right -> String.CompareOrdinal(left.Key, right.Key)) do
                                printfn "corpus-capture: prose %s=%d" pair.Key pair.Value

                            printfn
                                "corpus-capture: served=%d distinct=%d messages=%d count_tokens=%d proseEntries=%d findings=%d scratchDeleted=%b"
                                captured.Count
                                written.Count
                                messages
                                countTokens
                                prose.Count
                                findings
                                scratchDeleted

                            exitCode <- if findings = 0 && messages > 0 then 0 else 1
                with
                | CaptureAborted _ -> ()
                | ex ->
                    error ex.Message

                match mock with
                | Some child -> Proc.stopChild child
                | None -> ()

                deleteScratchRoot scratchRoot |> ignore
                exitCode

    let run (root: string) (arguments: string list) : int =
        match arguments with
        | "--list-artifacts" :: runId :: rest when List.isEmpty rest ->
            match CorpusArtifacts.list root runId with
            | Ok path ->
                printfn "corpus-capture: artifact listing written to %s" path
                0
            | Error message ->
                error message
                1
        | _ -> runCapture root arguments
