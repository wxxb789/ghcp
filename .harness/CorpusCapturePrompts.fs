namespace Ghcp.Harness

/// The capture driver's scripted `claude -p` runs inside the sandbox.
module CorpusCapturePrompts =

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

    /// The synthetic scratch repository's commit ids. Every git step is checked: a failed commit is not a
    /// repository with no commits, and reporting it as such would hide the failure.
    let scratchShas (project: string) : Result<CorpusRedaction.SubstitutionKey list, string> =
        // Each step is its own literal call: the executable and the fixed argument vectors are what the rule
        // approves, so no call may forward a variable vector.
        let steps =
            [ lazy (Proc.runCaptureIn project "git" [ "init"; "-q" ])
              lazy (Proc.runCaptureIn project "git" [ "config"; "user.name"; UserName ])
              lazy (Proc.runCaptureIn project "git" [ "config"; "user.email"; "user@example.invalid" ])
              lazy (Proc.runCaptureIn project "git" [ "add"; "--all" ])
              lazy (Proc.runCaptureIn project "git" [ "commit"; "-q"; "--allow-empty"; "-m"; "scratch" ]) ]

        let check (label: string) (result: Proc.ProcessResult) =
            if result.ExitCode <> 0 then
                Error(sprintf "git %s failed: %s" label result.Stderr)
            else
                Ok result

        let rec perform (labels: string list) (remaining: Lazy<Proc.ProcessResult> list) =
            match labels, remaining with
            | label :: restLabels, step :: restSteps ->
                match
                    try
                        check label step.Value
                    with ex ->
                        Error ex.Message
                with
                | Error message -> Error message
                | Ok _ -> perform restLabels restSteps
            | _ -> Ok()

        let labels = [ "init"; "config user.name"; "config user.email"; "add"; "commit" ]

        match perform labels steps with
        | Error message -> Error message
        | Ok() ->
            match (try check "rev-list --all" (Proc.runCaptureIn project "git" [ "rev-list"; "--all" ]) with ex -> Error ex.Message) with
            | Error message -> Error message
            | Ok capture ->
                ParsedText.ofCapturedLine capture
                |> List.filter (fun line ->
                    let leaf = ParsedText.trimmed line

                    try
                        let text = ParsedText.toParserInput leaf
                        (Convert.FromHexString text).Length = 20
                    with :? FormatException ->
                        false)
                |> List.map (fun line ->
                    CorpusRedaction.substitutionKey (ParsedText.toParserInput (ParsedText.trimmed line)))
                |> Ok

    type PromptOutcome =
        { ExitCode: int
          Capture: ProcCapture
          // Log only: stderr never feeds a text predicate. If it ever does it goes through a `ProcCapture` and
          // `ofCapturedLine`, not a new producer.
          Stderr: string
          TimedOut: bool }

    let runPrompt
        (settings: Settings)
        (project: string)
        (home: string)
        (config: string)
        (temporary: string)
        (baseUrl: string)
        (apiKey: string)
        (prompt: Prompt)
        : PromptOutcome =
        let inherited (name: string) (fallback: string) =
            match Environment.GetEnvironmentVariable name with
            | null -> fallback
            | value -> value

        let environment =
            [ "PATH", Some(Path.Combine(settings.CliPrefix, "bin") + ":" + inherited "PATH" "/usr/local/bin:/usr/bin:/bin")
              "HOME", Some home
              "USER", Some UserName
              "LOGNAME", Some UserName
              "TMPDIR", Some temporary
              "LANG", Some "C.UTF-8"
              "TERM", Some "dumb"
              "ANTHROPIC_BASE_URL", Some baseUrl
              "ANTHROPIC_API_KEY", Some apiKey
              "CLAUDE_CONFIG_DIR", Some config
              "CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC", Some "1"
              "DISABLE_TELEMETRY", Some "1"
              "DISABLE_AUTOUPDATER", Some "1"
              "DISABLE_ERROR_REPORTING", Some "1"
              "DISABLE_BUG_COMMAND", Some "1" ]
            @ (prompt.Env |> List.map (fun (name, value) -> name, Some value))

        let arguments =
            (if prompt.AttachedImage.IsSome then
                 [ "-p"; "--verbose"; "--input-format"; "stream-json"; "--output-format"; "stream-json" ]
             else
                 [ "-p"; prompt.Text; "--output-format"; "json" ])
            @ [ "--dangerously-skip-permissions" ]
            @ prompt.Args

        let payload =
            match prompt.AttachedImage with
            | Some image ->
                let imagePath = Path.Combine(project, image)
                let encoded = Convert.ToBase64String(File.ReadAllBytes imagePath)

                sprintf
                    """{"type":"user","message":{"role":"user","content":[{"type":"text","text":%s},{"type":"image","source":{"type":"base64","media_type":"image/png","data":%s}}]}}"""
                    (JsonSerializer.Serialize prompt.Text)
                    (JsonSerializer.Serialize encoded)
            | None -> ""

        let result =
            if prompt.AttachedImage.IsSome then
                Proc.tryRunCaptureBoundedWithStdin Proc.MaxCaptureBytes project environment (Some settings.PromptTimeout) "claude" arguments (payload + "\n")
            else
                Proc.tryRunCaptureBounded Proc.MaxCaptureBytes project environment (Some settings.PromptTimeout) "claude" arguments

        { ExitCode = result.ExitCode
          Capture = result
          Stderr = result.Stderr
          TimedOut = result.TimedOut }
