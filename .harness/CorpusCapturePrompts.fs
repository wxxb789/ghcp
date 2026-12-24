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

    let git (workingDirectory: string) (arguments: string list) : string =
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

    let scratchShas (project: string) : string list =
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

    type PromptOutcome =
        { ExitCode: int
          Stdout: string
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
