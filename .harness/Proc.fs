namespace Ghcp.Harness

module Proc =

    open System
    open System.Diagnostics
    open System.IO
    open System.Net
    open System.Net.Sockets
    open System.Text
    open System.Threading
    open System.Threading.Tasks

    [<Literal>]
    let MaxCaptureBytes = 1048576

    let private defaultCaptureTimeout = TimeSpan.FromSeconds 120.0
    let private pipeDrainTimeout = TimeSpan.FromSeconds 5.0
    let private utf8 = UTF8Encoding(false)

    type ProcessResult =
        { ExitCode: int
          Stdout: string
          Stderr: string
          TimedOut: bool
          Truncated: bool }

    type ChildProcess =
        { Name: string
          Process: Process
          LogPath: string
          DrainTasks: Task list
          Writer: StreamWriter }

    let combined (result: ProcessResult) : string = Output.combined result.Stdout result.Stderr

    let private readBoundedStreamAsync (maxBytes: int) (stream: Stream) : Task<string * bool> =
        if maxBytes <= 0 then
            invalidArg (nameof maxBytes) "maxBytes must be positive"

        task {
            let headBudget = maxBytes / 2
            let tailBudget = maxBytes - headBudget
            use headStream = new MemoryStream(min headBudget 4096)
            let tailRing = Array.zeroCreate<byte> tailBudget
            let mutable tailPos = 0
            let mutable tailCount = 0
            let mutable totalBytes = 0L
            let buffer = Array.zeroCreate<byte> 8192
            let mutable keepReading = true

            while keepReading do
                let! read = stream.ReadAsync(buffer, 0, buffer.Length)

                if read = 0 then
                    keepReading <- false
                else
                    totalBytes <- totalBytes + int64 read
                    let mutable offset = 0

                    if headStream.Length < int64 headBudget then
                        let take = min read (headBudget - int headStream.Length)
                        headStream.Write(buffer, 0, take)
                        offset <- take

                    let remaining = read - offset

                    if remaining > 0 && tailBudget > 0 then
                        if remaining >= tailBudget then
                            Buffer.BlockCopy(buffer, offset + remaining - tailBudget, tailRing, 0, tailBudget)
                            tailPos <- 0
                            tailCount <- tailBudget
                        else
                            let firstPart = min remaining (tailBudget - tailPos)
                            Buffer.BlockCopy(buffer, offset, tailRing, tailPos, firstPart)

                            if remaining > firstPart then
                                Buffer.BlockCopy(buffer, offset + firstPart, tailRing, 0, remaining - firstPart)

                            tailPos <- (tailPos + remaining) % tailBudget
                            tailCount <- min tailBudget (tailCount + remaining)

            if totalBytes <= int64 maxBytes then
                let total = int totalBytes
                let combinedBytes = Array.zeroCreate<byte> total
                let headBytes = headStream.ToArray()
                Buffer.BlockCopy(headBytes, 0, combinedBytes, 0, headBytes.Length)

                if tailCount > 0 then
                    let start = (tailPos - tailCount + tailBudget) % tailBudget
                    let firstLen = min tailCount (tailBudget - start)
                    Buffer.BlockCopy(tailRing, start, combinedBytes, headBytes.Length, firstLen)

                    if tailCount > firstLen then
                        Buffer.BlockCopy(tailRing, 0, combinedBytes, headBytes.Length + firstLen, tailCount - firstLen)

                return utf8.GetString(combinedBytes), false
            else
                let tailBytes = Array.zeroCreate<byte> tailCount

                if tailCount > 0 then
                    let start = (tailPos - tailCount + tailBudget) % tailBudget
                    let firstLen = min tailCount (tailBudget - start)
                    Buffer.BlockCopy(tailRing, start, tailBytes, 0, firstLen)

                    if tailCount > firstLen then
                        Buffer.BlockCopy(tailRing, 0, tailBytes, firstLen, tailCount - firstLen)

                let headText = utf8.GetString(headStream.ToArray())
                let tailText = utf8.GetString(tailBytes)
                let elided = totalBytes - int64 headStream.Length - int64 tailCount
                let marker = sprintf "\n[... %d bytes elided ...]\n" elided
                return headText + marker + tailText, true
        }

    let private startInfo
        (executable: string)
        (arguments: string list)
        (workingDirectory: string)
        (redirect: bool)
        (environment: (string * string option) list)
        : ProcessStartInfo =
        let guarded = MsBuild.argumentsFor executable arguments
        let info = ProcessStartInfo executable
        info.UseShellExecute <- false
        info.WorkingDirectory <- workingDirectory

        if redirect then
            info.RedirectStandardOutput <- true
            info.RedirectStandardError <- true

        for argument in guarded do
            info.ArgumentList.Add argument

        for key, value in environment do
            match value with
            | Some text -> info.Environment.[key] <- text
            | None -> info.Environment.Remove key |> ignore

        for key, value in MsBuild.listEnvironmentFor executable guarded [] do
            info.Environment.[key] <- value

        info

    let runStreaming (workingDirectory: string) (executable: string) (arguments: string list) : int =
        let info = startInfo executable arguments workingDirectory false []
        use proc = new Process()
        proc.StartInfo <- info
        if not (proc.Start()) then failwithf "failed to start %s" executable
        proc.WaitForExit()
        proc.ExitCode

    let startBackgroundLogged
        (root: string)
        (name: string)
        (environment: (string * string) list)
        (executable: string)
        (arguments: string list)
        : ChildProcess =
        let logDirectory = Path.Combine(root, "artifacts", "logs")
        Directory.CreateDirectory logDirectory |> ignore

        let logPath =
            Path.Combine(logDirectory, sprintf "%s-%s.log" name (Guid.NewGuid().ToString("N").Substring(0, 8)))

        let writer = new StreamWriter(new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
        writer.AutoFlush <- true

        let info =
            startInfo executable arguments root true (environment |> List.map (fun (key, value) -> key, Some value))

        let proc = new Process()
        proc.StartInfo <- info

        if not (proc.Start()) then
            writer.Dispose()
            failwithf "failed to start %s" executable

        let gate = obj()

        let drain (reader: StreamReader) =
            Task.Run(fun () ->
                let mutable line = reader.ReadLine()

                while not (isNull line) do
                    lock gate (fun () -> writer.WriteLine line)
                    line <- reader.ReadLine())

        { Name = name
          Process = proc
          LogPath = logPath
          DrainTasks = [ drain proc.StandardOutput; drain proc.StandardError ]
          Writer = writer }

    let stopChild (child: ChildProcess) : unit =
        try
            if not child.Process.HasExited then
                child.Process.Kill(true)
        with _ ->
            ()

        try
            child.Process.WaitForExit 5000 |> ignore
        with _ ->
            ()

        try
            Task.WaitAll(child.DrainTasks |> List.toArray, 5000) |> ignore
        with _ ->
            ()

        try
            child.Writer.Dispose()
        with _ ->
            ()

        child.Process.Dispose()

    let private waitForExitResponsive (proc: Process) (timeout: TimeSpan option) : bool =
        match timeout with
        | None ->
            proc.WaitForExitAsync().GetAwaiter().GetResult()
            true
        | Some limit ->
            let effective = if limit <= TimeSpan.Zero then TimeSpan.FromMilliseconds 1.0 else limit
            use cts = new CancellationTokenSource(effective)

            try
                proc.WaitForExitAsync(cts.Token).GetAwaiter().GetResult()
                true
            with
            | :? OperationCanceledException -> proc.HasExited

    let private drainCaptured (task: Task<string * bool>) : string * bool =
        if task.IsCompletedSuccessfully then
            task.GetAwaiter().GetResult()
        else
            "", false

    let tryRunCaptureBounded
        (maxCaptureBytes: int)
        (workingDirectory: string)
        (environment: (string * string option) list)
        (timeout: TimeSpan option)
        (executable: string)
        (arguments: string list)
        : ProcessResult =
        let info = startInfo executable arguments workingDirectory true environment
        use proc = new Process()
        proc.StartInfo <- info
        if not (proc.Start()) then failwithf "failed to start %s" executable
        let stdoutTask = readBoundedStreamAsync maxCaptureBytes proc.StandardOutput.BaseStream
        let stderrTask = readBoundedStreamAsync maxCaptureBytes proc.StandardError.BaseStream
        let exitedInTime = waitForExitResponsive proc timeout

        if not exitedInTime then
            try
                proc.Kill true
            with _ ->
                ()

            try
                Task.WaitAll([| stdoutTask :> Task; stderrTask :> Task |], pipeDrainTimeout) |> ignore
            with _ ->
                ()

            try
                proc.WaitForExit 5000 |> ignore
            with _ ->
                ()

            let stdout, outTrunc = drainCaptured stdoutTask
            let stderr, errTrunc = drainCaptured stderrTask

            { ExitCode = -1
              Stdout = stdout
              Stderr = stderr
              TimedOut = true
              Truncated = outTrunc || errTrunc }
        else
            let drained =
                try
                    Task.WaitAll([| stdoutTask :> Task; stderrTask :> Task |], pipeDrainTimeout)
                with _ ->
                    false

            if not drained then
                try
                    proc.Kill true
                with _ ->
                    ()

            let stdout, outTrunc = drainCaptured stdoutTask
            let stderr, errTrunc = drainCaptured stderrTask

            { ExitCode = proc.ExitCode
              Stdout = stdout
              Stderr = stderr
              TimedOut = false
              Truncated = outTrunc || errTrunc }

    let runCaptureBounded
        (maxCaptureBytes: int)
        (workingDirectory: string)
        (environment: (string * string option) list)
        (timeout: TimeSpan option)
        (executable: string)
        (arguments: string list)
        : ProcessResult =
        let result = tryRunCaptureBounded maxCaptureBytes workingDirectory environment timeout executable arguments

        if result.TimedOut then
            let secs = timeout |> Option.map (fun t -> t.TotalSeconds) |> Option.defaultValue 0.0
            let partial = result.Stdout.Trim()
            let suffix = if String.IsNullOrEmpty partial then "" else ": " + partial
            failwithf "%s timed out after %.1f seconds%s" executable secs suffix
        else
            result

    let runCapture
        (workingDirectory: string)
        (environment: (string * string option) list)
        (timeout: TimeSpan option)
        (executable: string)
        (arguments: string list)
        : ProcessResult =
        runCaptureBounded MaxCaptureBytes workingDirectory environment timeout executable arguments

    let runCaptureIn (workingDirectory: string) (executable: string) (arguments: string list) : ProcessResult =
        runCapture workingDirectory [] (Some defaultCaptureTimeout) executable arguments

    let runChecked (label: string) (workingDirectory: string) (executable: string) (arguments: string list) : unit =
        printfn ""
        printfn "==> %s" label
        let exitCode = runStreaming workingDirectory executable arguments

        if exitCode <> 0 then
            failwithf "%s exited with code %d" label exitCode

    let findFreePort () : int =
        let listener = new TcpListener(IPAddress.Loopback, 0)
        listener.Start()

        try
            (listener.LocalEndpoint :?> IPEndPoint).Port
        finally
            listener.Stop()

    let waitForTcp (host: string) (port: int) (timeout: TimeSpan) : bool =
        let deadline = DateTime.UtcNow + timeout
        let mutable ready = false

        while not ready && DateTime.UtcNow < deadline do
            try
                use client = new TcpClient()
                let connect = client.ConnectAsync(host, port)

                if connect.Wait 250 && client.Connected then
                    ready <- true
            with _ ->
                ()

            if not ready then
                Thread.Sleep 50

        ready
