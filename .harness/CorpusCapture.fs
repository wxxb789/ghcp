namespace Ghcp.Harness

/// The recorded-corpus driver: it refuses to run outside the enforced sandbox, drives the mock with
/// scripted `claude -p` prompts, redacts every recorded body inside the sandbox, and publishes only the
/// redacted tree plus `capture-record.json`.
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

    [<DllImport("libc", EntryPoint = "getuid")>]
    extern uint32 private getuid()

    [<Literal>]
    let EgressTarget = "192.0.2.1:9"

    [<Literal>]
    let FillerUnit = "ghcp-filler "

    type Enforcement =
        { Method: string
          Uid: uint32
          InterfacesUp: string list
          EgressResult: string
          EgressElapsedMs: int }

    type Prompt =
        { Name: string
          Text: string
          Args: string list
          Env: (string * string) list
          AttachedImage: string option }

    type Settings =
        { CliPrefix: string
          InstallPath: string
          OutDirectory: string
          Method: string
          Fixtures: string
          PromptTimeout: TimeSpan }

    let private error (message: string) =
        Console.Error.WriteLine("corpus-capture: " + message)

    // ---------------------------------------------------------------- options

    let private optionValue (name: string) (values: Map<string, string>) = Map.tryFind name values

    let private parseArguments (arguments: string list) : Result<Settings, string> =
        let rec loop values = function
            | [] -> Ok values
            | "--cli" :: value :: tail -> loop (Map.add "--cli" value values) tail
            | "--install" :: value :: tail -> loop (Map.add "--install" value values) tail
            | "--out" :: value :: tail -> loop (Map.add "--out" value values) tail
            | "--method" :: value :: tail -> loop (Map.add "--method" value values) tail
            | "--fixtures" :: value :: tail -> loop (Map.add "--fixtures" value values) tail
            | "--prompt-timeout" :: value :: tail -> loop (Map.add "--prompt-timeout" value values) tail
            | name :: _ when name.StartsWith("--", StringComparison.Ordinal) -> Error("unknown or incomplete option: " + name)
            | value :: _ -> Error("unexpected argument: " + value)

        match loop Map.empty arguments with
        | Error message -> Error message
        | Ok values ->
            match
                optionValue "--cli" values,
                optionValue "--install" values,
                optionValue "--out" values,
                optionValue "--method" values
            with
            | Some cli, Some install, Some outputDirectory, Some method ->
                let timeout =
                    match optionValue "--prompt-timeout" values with
                    | Some text ->
                        match Int32.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture) with
                        | true, seconds when seconds > 0 -> TimeSpan.FromSeconds(float seconds)
                        | _ -> TimeSpan.FromSeconds 180.0
                    | None -> TimeSpan.FromSeconds 180.0

                Ok
                    { CliPrefix = Path.GetFullPath cli
                      InstallPath = Path.GetFullPath install
                      OutDirectory = Path.GetFullPath outputDirectory
                      Method = method
                      Fixtures =
                        Path.GetFullPath(
                            defaultArg (optionValue "--fixtures" values) "tests/Ghcp.CodecTests/Fixtures/Corpus"
                        )
                      PromptTimeout = timeout }
            | _ -> Error "corpus-capture requires --cli <prefix> --install <cli-install.json> --out <dir> --method <m>"

    // ---------------------------------------------------------- preconditions

    let private egressProbe () : string * int64 =
        let watch = Stopwatch.StartNew()
        use client = new TcpClient()
        let target = IPAddress.Parse "192.0.2.1"

        try
            let connection = client.ConnectAsync(target, 9)

            if connection.Wait 500 then
                watch.Stop()
                if connection.Status = TaskStatus.RanToCompletion then
                    "connected", watch.ElapsedMilliseconds
                else
                    "refused", watch.ElapsedMilliseconds
            else
                watch.Stop()
                "timeout", watch.ElapsedMilliseconds
        with
        | :? AggregateException ->
            watch.Stop()
            "refused", watch.ElapsedMilliseconds
        | :? SocketException ->
            watch.Stop()
            "refused", watch.ElapsedMilliseconds

    /// Every precondition is checked through an API, never by parsing command output.
    let private preconditions (method: string) : Result<Enforcement, string list> =
        let findings = ResizeArray<string>()

        if not (OperatingSystem.IsLinux()) then
            findings.Add "corpus-capture must run on Linux"

        if Environment.IsPrivilegedProcess then
            findings.Add "corpus-capture must run as a non-root user"

        let up =
            NetworkInterface.GetAllNetworkInterfaces()
            |> Seq.filter (fun candidate -> candidate.OperationalStatus = OperationalStatus.Up)
            |> Seq.toList

        if up |> List.exists (fun candidate -> candidate.NetworkInterfaceType <> NetworkInterfaceType.Loopback) then
            findings.Add(sprintf "only loopback interfaces may be up; found %s" (String.Join(", ", up |> List.map _.Name)))

        let result, elapsed = egressProbe ()

        if result = "connected" then
            findings.Add "a TCP connect to 192.0.2.1:9 succeeded, so egress is not denied"

        if findings.Count > 0 then
            Error(List.ofSeq findings)
        else
            Ok
                { Method = method
                  Uid = getuid ()
                  InterfacesUp = up |> List.map _.Name |> List.sortWith (fun left right -> String.CompareOrdinal(left, right))
                  EgressResult = result
                  EgressElapsedMs = int elapsed }

    // ------------------------------------------------------------------ files

    let private readJson (path: string) : JsonDocument = JsonDocument.Parse(File.ReadAllBytes path)

    let private stringList (element: JsonElement) (name: string) : string list =
        match element.TryGetProperty name with
        | true, values when values.ValueKind = JsonValueKind.Array ->
            values.EnumerateArray()
            |> Seq.map _.GetString()
            |> Seq.filter (fun item -> not (isNull item))
            |> List.ofSeq
        | _ -> []

    let private requiredString (element: JsonElement) (name: string) (path: string) : string =
        match element.TryGetProperty name with
        | true, value when value.ValueKind = JsonValueKind.String ->
            value.GetString() |> Option.ofObj |> Option.defaultValue ""
        | _ -> failwithf "%s: missing string member %s" path name

    let private prompts (fixtures: string) : Prompt list =
        let path = Path.Combine(fixtures, "capture", "prompts.json")
        use document = readJson path
        let root = document.RootElement

        root.GetProperty("prompts").EnumerateArray()
        |> Seq.map (fun entry ->
            let env =
                match entry.TryGetProperty "env" with
                | true, memberEnv when memberEnv.ValueKind = JsonValueKind.Object ->
                    memberEnv.EnumerateObject() |> Seq.map (fun pair -> pair.Name, pair.Value.GetString() |> Option.ofObj |> Option.defaultValue "")
                    |> List.ofSeq
                | _ -> []

            { Name = requiredString entry "name" path
              Text = requiredString entry "text" path
              Args = stringList entry "args"
              Env = env
              AttachedImage =
                match entry.TryGetProperty "attachedImage" with
                | true, image when image.ValueKind = JsonValueKind.String -> image.GetString() |> Option.ofObj
                | _ -> None })
        |> List.ofSeq

    let private vocabulary (fixtures: string) : Set<string> * string * JsonElement =
        let path = Path.Combine(fixtures, "capture", "scratch-vocabulary.json")
        use document = readJson path
        let root = document.RootElement
        let words = stringList root "words" |> Set.ofList
        let image = root.GetProperty "image"
        words, requiredString image "base64" path, root.Clone()

    /// Writes the scratch project: synthetic text files, the large file, and the 1x1 PNG.
    let private writeScratch (project: string) (root: JsonElement) : unit =

        for file in root.GetProperty("files").EnumerateArray() do
            let relative = requiredString file "path" "scratch-vocabulary.json"
            let target = Path.Combine(project, relative.Replace('/', Path.DirectorySeparatorChar))
            Directory.CreateDirectory(Path.GetDirectoryName target) |> ignore
            File.WriteAllText(target, String.Join("\n", stringList file "lines") + "\n", UTF8Encoding(false))

        let large = root.GetProperty("largeFile")
        let largePath = requiredString large "path" "scratch-vocabulary.json"
        let lines = large.GetProperty("lines").GetInt32()
        let wordsPerLine = large.GetProperty("wordsPerLine").GetInt32()
        let largeTarget = Path.Combine(project, largePath.Replace('/', Path.DirectorySeparatorChar))
        Directory.CreateDirectory(Path.GetDirectoryName largeTarget) |> ignore

        let builder = StringBuilder()
        for index in 1..lines do
            for word in 1..wordsPerLine do
                builder.Append("line").Append(' ').Append(index).Append(' ').Append('w').Append(word).Append(' ') |> ignore
            builder.Append('\n') |> ignore

        File.WriteAllText(largeTarget, builder.ToString(), UTF8Encoding(false))

        let image = root.GetProperty("image")
        let imagePath = requiredString image "path" "scratch-vocabulary.json"
        let imageTarget = Path.Combine(project, imagePath.Replace('/', Path.DirectorySeparatorChar))
        Directory.CreateDirectory(Path.GetDirectoryName imageTarget) |> ignore
        File.WriteAllBytes(imageTarget, Convert.FromBase64String(requiredString image "base64" "scratch-vocabulary.json"))

    // ------------------------------------------------------------------- mock

    let private startMock (root: string) (project: string) (port: int) (script: string) (capture: string) : Process =
        let candidate =
            Directory.EnumerateFiles(Path.Combine(root, "tools", "Ghcp.MockUpstream", "bin", "Release"), "ghcp-mock.dll", SearchOption.AllDirectories)
            |> Seq.sortWith (fun left right -> String.CompareOrdinal(left, right))
            |> Seq.toList

        let mockLibrary =
            match candidate with
            | [] -> failwith "the capture mock has not been built: tools/Ghcp.MockUpstream/bin/Release/*/ghcp-mock.dll is missing"
            | first :: _ -> first

        let info = ProcessStartInfo "dotnet"
        info.UseShellExecute <- false
        info.WorkingDirectory <- root
        for argument in
            [ mockLibrary
              "--port"; string port
              "--messages-script"; script
              "--capture"; capture
              "--scenarios"; Path.Combine(root, "bench", "scenarios") ] do
            info.ArgumentList.Add argument
        info.Environment.["GHCP_MOCK_PROJECT_ROOT"] <- project
        let child = new Process()
        child.StartInfo <- info
        if not (child.Start()) then failwith "failed to start the capture mock"
        child

    let private freePort () : int =
        let listener = new TcpListener(IPAddress.Loopback, 0)
        listener.Start()
        let port = (listener.LocalEndpoint :?> IPEndPoint).Port
        listener.Stop()
        port

    let private waitForPort (port: int) : bool =
        let watch = Stopwatch.StartNew()
        let mutable connected = false

        while not connected && watch.Elapsed < TimeSpan.FromSeconds 30.0 do
            use client = new TcpClient()

            try
                client.Connect(IPAddress.Loopback, port)
                connected <- client.Connected
            with :? SocketException ->
                Threading.Thread.Sleep 100

        connected

    // ---------------------------------------------------------------- prompts

    let private git (workingDirectory: string) (arguments: string list) : string =
        let info = ProcessStartInfo "git"
        info.UseShellExecute <- false
        info.WorkingDirectory <- workingDirectory
        info.RedirectStandardOutput <- true
        info.RedirectStandardError <- true
        for argument in arguments do
            info.ArgumentList.Add argument
        use child = Process.Start info
        let stdout = child.StandardOutput.ReadToEnd()
        child.WaitForExit()
        stdout

    let private scratchShas (project: string) : string list =
        git project [ "init"; "-q" ] |> ignore
        git project [ "config"; "user.name"; UserName ] |> ignore
        git project [ "config"; "user.email"; "user@example.invalid" ] |> ignore
        git project [ "add"; "--all" ] |> ignore
        git project [ "commit"; "-q"; "--allow-empty"; "-m"; "scratch" ] |> ignore

        git project [ "rev-list"; "--all" ]
        |> fun text -> text.Split('\n', StringSplitOptions.RemoveEmptyEntries ||| StringSplitOptions.TrimEntries)
        |> Array.filter (fun line ->
            try
                (Convert.FromHexString line).Length = 20
            with :? FormatException ->
                false)
        |> List.ofArray

    type private PromptOutcome =
        { ExitCode: int
          Stdout: string
          Stderr: string
          TimedOut: bool }

    let private runPrompt
        (settings: Settings)
        (project: string)
        (home: string)
        (config: string)
        (temporary: string)
        (baseUrl: string)
        (apiKey: string)
        (prompt: Prompt)
        : PromptOutcome =
        let info = ProcessStartInfo(Path.Combine(settings.CliPrefix, "bin", "claude"))
        info.UseShellExecute <- false
        info.WorkingDirectory <- project
        info.RedirectStandardOutput <- true
        info.RedirectStandardError <- true
        info.RedirectStandardInput <- prompt.AttachedImage.IsSome
        info.Environment.Clear()

        let inherited (name: string) (fallback: string) =
            match Environment.GetEnvironmentVariable name with
            | null -> fallback
            | value -> value

        let environment =
            [ "PATH", inherited "PATH" "/usr/local/bin:/usr/bin:/bin"
              "HOME", home
              "USER", UserName
              "LOGNAME", UserName
              "TMPDIR", temporary
              "LANG", "C.UTF-8"
              "TERM", "dumb"
              "ANTHROPIC_BASE_URL", baseUrl
              "ANTHROPIC_API_KEY", apiKey
              "CLAUDE_CONFIG_DIR", config
              "CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC", "1"
              "DISABLE_TELEMETRY", "1"
              "DISABLE_AUTOUPDATER", "1"
              "DISABLE_ERROR_REPORTING", "1"
              "DISABLE_BUG_COMMAND", "1" ]
            @ prompt.Env

        for name, value in environment do
            info.Environment.[name] <- value

        if prompt.AttachedImage.IsSome then
            for argument in [ "-p"; "--verbose"; "--input-format"; "stream-json"; "--output-format"; "stream-json" ] do
                info.ArgumentList.Add argument
        else
            info.ArgumentList.Add "-p"
            info.ArgumentList.Add prompt.Text
            info.ArgumentList.Add "--output-format"
            info.ArgumentList.Add "json"

        info.ArgumentList.Add "--dangerously-skip-permissions"

        for argument in prompt.Args do
            info.ArgumentList.Add argument

        use child = new Process()
        child.StartInfo <- info
        if not (child.Start()) then failwithf "failed to start claude for prompt %s" prompt.Name

        if prompt.AttachedImage.IsSome then
            let imagePath = Path.Combine(project, prompt.AttachedImage.Value.Replace('/', Path.DirectorySeparatorChar))
            let image = Convert.ToBase64String(File.ReadAllBytes imagePath)

            let message =
                sprintf
                    """{"type":"user","message":{"role":"user","content":[{"type":"text","text":%s},{"type":"image","source":{"type":"base64","media_type":"image/png","data":%s}}]}}"""
                    (JsonSerializer.Serialize prompt.Text)
                    (JsonSerializer.Serialize image)

            child.StandardInput.WriteLine message
            child.StandardInput.Close()

        let stdoutTask = child.StandardOutput.ReadToEndAsync()
        let stderrTask = child.StandardError.ReadToEndAsync()
        let exited = child.WaitForExit(int settings.PromptTimeout.TotalMilliseconds)

        if not exited then
            try
                child.Kill true
            with _ ->
                ()

        { ExitCode = (if exited then child.ExitCode else -1)
          Stdout = stdoutTask.GetAwaiter().GetResult()
          Stderr = stderrTask.GetAwaiter().GetResult()
          TimedOut = not exited }

    // --------------------------------------------------------------- capturing

    type private CapturedBody =
        { Prompt: string
          Index: int
          Path: string
          Body: byte[] }

    let private readCaptureLines (captureDirectory: string) : JsonElement list =
        if not (Directory.Exists captureDirectory) then
            []
        else
            Directory.EnumerateFiles(captureDirectory, "*.jsonl")
            |> Seq.sortWith (fun left right -> String.CompareOrdinal(left, right))
            |> Seq.collect (fun path -> File.ReadAllLines path |> Array.filter (fun line -> line.Length > 0) |> Array.map JsonElement.Parse)
            |> List.ofSeq

    /// The driver's JSONL rule: every line with `served: false` aborts the run and is listed by method and path.
    let unlistedFromLines (lines: string list) : (string * string) list =
        lines
        |> List.filter (fun line -> line.Length > 0)
        |> List.choose (fun line ->
            let parsed = JsonElement.Parse line
            let served = parsed.GetProperty("served").GetBoolean()

            if served then
                None
            else
                Some(
                    parsed.GetProperty("method").GetString() |> Option.ofObj |> Option.defaultValue "",
                    parsed.GetProperty("path").GetString() |> Option.ofObj |> Option.defaultValue ""
                ))

    let private sha256 (bytes: byte[]) : string = Convert.ToHexStringLower(Security.Cryptography.SHA256.HashData bytes)

    let private writeEnforcement (path: string) (enforcement: Enforcement) : unit =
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

    let private writeCaptureRecord
        (outputDirectory: string)
        (enforcement: Enforcement)
        (prose: ProseEntry list)
        (proseBlocks: (string * int) list)
        (scratchDeleted: bool)
        : unit =
        let files =
            Directory.EnumerateFiles(outputDirectory, "*", SearchOption.AllDirectories)
            |> Seq.map (fun path -> Path.GetRelativePath(outputDirectory, path).Replace('\\', '/'))
            |> Seq.filter (fun path -> path <> "capture-record.json")
            |> Seq.sortWith (fun left right -> String.CompareOrdinal(left, right))
            |> Seq.map (fun path -> path, sha256 (File.ReadAllBytes(Path.Combine(outputDirectory, path.Replace('/', Path.DirectorySeparatorChar)))))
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

    let private copyFile (source: string) (destination: string) =
        Directory.CreateDirectory(Path.GetDirectoryName destination) |> ignore
        File.Copy(source, destination, overwrite = true)

    // -------------------------------------------------------------------- run

    let private installFacts (path: string) : Map<string, JsonElement> =
        use document = readJson path
        let root = document.RootElement

        [ "name"; "version"; "versionLine"; "installExit"; "versionExit" ]
        |> List.choose (fun name ->
            match root.TryGetProperty name with
            | true, value -> Some(name, value.Clone())
            | _ -> None)
        |> Map.ofList

    let private claudeVersionLine (settings: Settings) (project: string) (environment: (string * string) list) : string =
        let info = ProcessStartInfo(Path.Combine(settings.CliPrefix, "bin", "claude"))
        info.UseShellExecute <- false
        info.WorkingDirectory <- project
        info.RedirectStandardOutput <- true
        info.RedirectStandardError <- true
        info.Environment.Clear()

        for name, value in environment do
            info.Environment.[name] <- value

        info.ArgumentList.Add "--version"
        use child = Process.Start info
        let stdout = child.StandardOutput.ReadToEnd()
        let _ = child.StandardError.ReadToEnd()
        child.WaitForExit()
        stdout.Trim()

    let private longestFirst (values: (string * string) list) : (string * string) list =
        values
        |> List.filter (fun (search, _) -> search.Length > 0)
        |> List.distinctBy fst
        |> List.sortWith (fun (left, _) (right, _) -> right.Length.CompareTo left.Length)

    let private runCapture (root: string) (arguments: string list) : int =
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
                    Path.Combine(Path.GetTempPath(), "ghcp-corpus-" + Guid.NewGuid().ToString("N").Substring(0, 12))

                let project = Path.Combine(scratchRoot, "project")
                let home = Path.Combine(scratchRoot, "home")
                let config = Path.Combine(scratchRoot, "config")
                let temporary = Path.Combine(scratchRoot, "tmp")
                let captureDirectory = Path.Combine(scratchRoot, "capture")
                let outputDirectory = settings.OutDirectory
                let mutable mock: Process option = None
                let mutable exitCode = 1

                try
                    for directory in [ project; home; config; temporary; captureDirectory; outputDirectory ] do
                        Directory.CreateDirectory directory |> ignore

                    let facts = installFacts settings.InstallPath

                    let fail (message: string) =
                        error message
                        exitCode <- 1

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

                    if reportedVersion <> versionLine then
                        fail(sprintf "claude --version reported %s but the install job recorded %s" reportedVersion versionLine)

                    let words, pngBase64, scratchRootElement = vocabulary settings.Fixtures
                    writeScratch project scratchRootElement

                    let scratchCommits = scratchShas project

                    if scratchCommits.IsEmpty then
                        fail "the scratch repository has no commits"

                    let promptList = prompts settings.Fixtures
                    let apiKey = "sk-ant-capture-" + Guid.NewGuid().ToString("N")

                    let rules =
                        { Substitutions =
                            longestFirst
                                ([ project, ProjectRoot
                                   scratchRoot, HomeRoot
                                   Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar), HomeRoot
                                   (match Environment.GetEnvironmentVariable "HOME" with
                                    | null -> ""
                                    | value -> value),
                                   HomeRoot
                                   Environment.UserName, UserName
                                   Environment.MachineName, HostName
                                   apiKey, Redacted ]
                                 @ [ for sha in scratchCommits do
                                         sha, FixedSha ])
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

                            let lastStdout =
                                outcome.Stdout.Trim().Split('\n') |> Array.tryLast |> Option.defaultValue ""

                            printfn
                                "corpus-capture: prompt %s exit=%d timedOut=%b served=%d stdout=%s"
                                prompt.Name
                                outcome.ExitCode
                                outcome.TimedOut
                                served.Length
                                lastStdout

                            if outcome.ExitCode <> 0 then
                                printfn "corpus-capture: prompt %s stderr=%s" prompt.Name (outcome.Stderr.Trim())

                            for index, line in served |> List.indexed do
                                captured.Add
                                    { Prompt = prompt.Name
                                      Index = index + 1
                                      Path = line.GetProperty("path").GetString() |> Option.ofObj |> Option.defaultValue ""
                                      Body =
                                        Encoding.UTF8.GetBytes(
                                            line.GetProperty("body").GetString() |> Option.ofObj |> Option.defaultValue ""
                                        ) }

                        mock |> Option.iter (fun child ->
                            try
                                child.Kill true
                            with _ ->
                                ())

                        mock <- None

                        let unlisted =
                            Directory.EnumerateFiles(captureDirectory, "*.jsonl")
                            |> Seq.sortWith (fun left right -> String.CompareOrdinal(left, right))
                            |> Seq.collect File.ReadAllLines
                            |> List.ofSeq
                            |> unlistedFromLines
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
                                        let destination = Path.Combine(outputDirectory, file.Replace('/', Path.DirectorySeparatorChar))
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

                            Directory.Delete(scratchRoot, recursive = true)
                            let scratchDeleted = not (Directory.Exists scratchRoot)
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
                with ex ->
                    error ex.Message

                match mock with
                | Some child ->
                    try
                        child.Kill true
                    with _ ->
                        ()

                    child.Dispose()
                | None -> ()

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
