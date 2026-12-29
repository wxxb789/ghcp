namespace Ghcp.Harness

module Proc =

    open System
    open System.Buffers
    open System.Diagnostics
    open System.IO
    open System.Net
    open System.Net.Sockets
    open System.Runtime.InteropServices
    open System.Security.Cryptography
    open System.Text
    open System.Threading
    open System.Threading.Tasks

    [<Literal>]
    let MaxCaptureBytes = 1048576

    /// Repository-wide git listings grow with the tracked tree and need more room than ordinary output.
    [<Literal>]
    let RepoListingCaptureBytes = 8 * 1024 * 1024

    let private defaultCaptureTimeout = TimeSpan.FromSeconds 120.0
    let private pipeDrainTimeout = TimeSpan.FromSeconds 5.0
    let private utf8 = UTF8Encoding(false)

    type ProcessResult = ProcCapture

    type ChildProcess =
        { Name: string
          Process: Process
          LogPath: string
          DrainTasks: Task list
          Writer: StreamWriter }

    type ShutdownSignal = CtrlBreak | Interrupt | Terminate

    [<DllImport("kernel32.dll", SetLastError = true)>]
    extern bool private AllocConsole()

    [<DllImport("kernel32.dll", SetLastError = true)>]
    extern bool private FreeConsole()

    [<DllImport("kernel32.dll", SetLastError = true)>]
    extern uint32 private GetConsoleProcessList(uint32[] processes, uint32 count)

    [<DllImport("kernel32.dll", SetLastError = true)>]
    extern bool private GenerateConsoleCtrlEvent(uint32 eventCode, uint32 processGroupId)

    [<DllImport("libc", SetLastError = true)>]
    extern int private kill(int pid, int signal)

    let withSignalConsole (action: unit -> 'T) : 'T =
        // A headless runner has no console to share with its new process group.
        let needsConsole = OperatingSystem.IsWindows() && GetConsoleProcessList(Array.zeroCreate 1, 1u) = 0u

        if needsConsole && not (AllocConsole()) then
            failwithf "AllocConsole failed (Win32 error %d)" (Marshal.GetLastPInvokeError())

        try
            action ()
        finally
            if needsConsole then
                FreeConsole() |> ignore

    let sendShutdownSignal (signal: ShutdownSignal) (child: ChildProcess) : bool * string =
        let pid = child.Process.Id
        let sent, attempt =
            match signal with
            | CtrlBreak -> GenerateConsoleCtrlEvent(1u, uint32 pid), sprintf "GenerateConsoleCtrlEvent(1, %d)" pid
            | Interrupt -> kill(pid, 2) = 0, sprintf "kill(%d, SIGINT)" pid
            | Terminate -> kill(pid, 15) = 0, sprintf "kill(%d, SIGTERM)" pid

        if sent then
            true, attempt + " succeeded"
        else
            false, sprintf "%s failed (OS error %d)" attempt (Marshal.GetLastPInvokeError())

    let private readBoundedStreamAsync (maxBytes: int) (stream: Stream) : Task<string * bool> =
        if maxBytes <= 0 then
            invalidArg (nameof maxBytes) "maxBytes must be positive"

        task {
            let headBudget = maxBytes / 2
            let tailBudget = maxBytes - headBudget
            let head = StringBuilder()
            let tail = StringBuilder()
            let decoder = utf8.GetDecoder()
            let bytes = Array.zeroCreate<byte> 8192
            let chars = Array.zeroCreate<char> 8192
            let mutable totalBytes = 0L
            let mutable truncating = false

            let trimTail () =
                if tail.Length > tailBudget then
                    tail.Remove(0, tail.Length - tailBudget) |> ignore

            let mutable keepReading = true

            while keepReading do
                let! read = stream.ReadAsync(bytes, 0, bytes.Length)

                if read = 0 then
                    keepReading <- false
                else
                    totalBytes <- totalBytes + int64 read
                    let charCount = decoder.GetChars(bytes, 0, read, chars, 0)
                    let text = String(chars, 0, charCount)

                    if truncating then
                        tail.Append text |> ignore
                        trimTail ()
                    else
                        head.Append text |> ignore

                        if head.Length > maxBytes then
                            truncating <- true
                            tail.Append(head.ToString(headBudget, head.Length - headBudget)) |> ignore
                            head.Length <- headBudget
                            trimTail ()

            if not truncating then
                return head.ToString(), false
            else
                let elided = totalBytes - int64 head.Length - int64 tail.Length
                return head.ToString() + sprintf "\n[... %d bytes elided ...]\n" elided + tail.ToString(), true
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

        for key, value in MsBuild.listEnvironmentFor executable guarded do
            info.Environment.[key] <- value

        info

    let runStreaming (workingDirectory: string) (executable: string) (arguments: string list) : int =
        let info = startInfo executable arguments workingDirectory false []
        use proc = new Process()
        proc.StartInfo <- info
        if not (proc.Start()) then failwithf "failed to start %s" executable
        proc.WaitForExit()
        proc.ExitCode

    let private shippedRids = set [ "win-x64"; "linux-x64"; "osx-arm64"; "win-arm64"; "linux-arm64" ]

    /// Validates a runtime-selected product path before forwarding it to a launcher.
    let publishedExecutable (root: string) (executable: string) : string =
        let root = Path.GetFullPath root
        let path = Path.GetFullPath(executable, root)
        let parent = Directory.GetParent path
        let suffix = if OperatingSystem.IsWindows() then ".exe" else ""
        let comparison =
            if OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() then StringComparison.OrdinalIgnoreCase
            else StringComparison.Ordinal

        let isExpected expected = String.Equals(path, expected, comparison)
        let valid =
            not (isNull parent)
            && (if shippedRids.Contains parent.Name && not (isNull parent.Parent) && parent.Parent.Name = "publish" then
                    // The ui-e2e harness publishes its seam-flavored product to its own base so it
                    // never replaces `artifacts/publish/<rid>`; both bases are product outputs.
                    [ Path.Combine(root, "artifacts", "publish")
                      Path.Combine(root, "artifacts", "ui-e2e", "publish") ]
                    |> List.exists (fun outputBase -> isExpected (Path.Combine(outputBase, parent.Name, "ghcp" + suffix)))
                elif not (isNull parent.Parent) && parent.Parent.Name = "aot-tests" && shippedRids.Contains parent.Name then
                    isExpected (Path.Combine(root, "artifacts", "aot-tests", parent.Name, "Ghcp.CodecTests" + suffix))
                elif not (isNull parent.Parent) && parent.Parent.Name = "test-egress-canary" && shippedRids.Contains parent.Name then
                    isExpected (Path.Combine(root, "artifacts", "test-egress-canary", parent.Name, "Ghcp.TestEgress.Canary" + suffix))
                elif not (isNull parent.Parent) && shippedRids.Contains parent.Parent.Name then
                    [ "ghcp-mock"; "ghcp-load" ]
                    |> List.exists (fun name ->
                        isExpected (Path.Combine(root, "artifacts", "publish-tools", parent.Parent.Name, name, name + suffix)))
                else false)

        if valid then path else invalidArg (nameof executable) "expected a published ghcp product or tool under artifacts"

    let private startBackground
        (root: string)
        (name: string)
        (environment: (string * string option) list)
        (executable: string)
        (arguments: string list)
        (newProcessGroup: bool)
        (redirectStdin: bool)
        (observe: bool -> string -> unit)
        : ChildProcess =
        let logDirectory = Path.Combine(root, "artifacts", "logs")
        Directory.CreateDirectory logDirectory |> ignore

        let logPath =
            Path.Combine(logDirectory, sprintf "%s-%s.log" name (Guid.NewGuid().ToString("N").Substring(0, 8)))

        let writer = new StreamWriter(new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
        writer.AutoFlush <- true

        let info = startInfo executable arguments root true environment
        if redirectStdin then
            info.RedirectStandardInput <- true
            info.StandardInputEncoding <- utf8
        if newProcessGroup then
            info.CreateNewProcessGroup <- true

        let proc = new Process()
        proc.StartInfo <- info

        if not (proc.Start()) then
            writer.Dispose()
            failwithf "failed to start %s" executable

        let gate = obj()

        let drain isStdout (reader: StreamReader) : Task =
            task {
                let! first = reader.ReadLineAsync()
                let mutable line = first

                while not (isNull line) do
                    lock gate (fun () -> writer.WriteLine line)
                    observe isStdout line
                    let! next = reader.ReadLineAsync()
                    line <- next
            }

        { Name = name
          Process = proc
          LogPath = logPath
          DrainTasks = [ drain true proc.StandardOutput; drain false proc.StandardError ]
          Writer = writer }

    let startBackgroundObserved root name environment executable arguments newProcessGroup observe =
        startBackground root name environment executable arguments newProcessGroup false observe

    let startBackgroundLogged root name environment executable arguments =
        startBackgroundObserved root name environment executable arguments false (fun _ _ -> ())

    /// Restricts a running child to a processor mask. Windows and Linux only; returns false when the
    /// platform or the process rejects the mask.
    let setAffinity (child: ChildProcess) (mask: nativeint) : bool =
        try
            child.Process.ProcessorAffinity <- mask
            true
        with _ ->
            false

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

    let startBackgroundWithStdin root name environment executable arguments (payload: string) observe =
        let child = startBackground root name environment executable arguments false true observe
        try
            use stdin = child.Process.StandardInput
            stdin.Write payload
            child
        with _ ->
            stopChild child
            reraise ()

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

    /// Waits for a background child and returns its exit code, or -1 on timeout.
    let waitForExitCode (child: ChildProcess) (timeout: TimeSpan) : int =
        let exited = waitForExitResponsive child.Process (Some timeout)
        if exited then
            try
                child.Process.ExitCode
            with _ ->
                -1
        else
            -1

    let private drainCaptured (task: Task<string * bool>) : string * bool =
        if task.IsCompletedSuccessfully then
            task.GetAwaiter().GetResult()
        else
            "", false

    let private runBoundedCore
        (maxCaptureBytes: int)
        (workingDirectory: string)
        (environment: (string * string option) list)
        (timeout: TimeSpan option)
        (executable: string)
        (arguments: string list)
        (affinity: nativeint option)
        : ProcessResult =
        let info = startInfo executable arguments workingDirectory true environment
        use proc = new Process()
        proc.StartInfo <- info
        if not (proc.Start()) then failwithf "failed to start %s" executable
        match affinity with
        | Some mask ->
            try
                proc.ProcessorAffinity <- mask
            with _ ->
                ()
        | None -> ()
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

            ProcCapture.create -1 stdout stderr true (outTrunc || errTrunc)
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

            ProcCapture.create proc.ExitCode stdout stderr false (outTrunc || errTrunc)

    /// Bounded capture for a child that reads one stdin payload, e.g. the CLI's stream-json image prompt.
    let tryRunCaptureBoundedWithStdin
        (maxCaptureBytes: int)
        (workingDirectory: string)
        (environment: (string * string option) list)
        (timeout: TimeSpan option)
        (executable: string)
        (arguments: string list)
        (payload: string)
        : ProcessResult =
        let info = startInfo executable arguments workingDirectory true environment
        info.RedirectStandardInput <- true
        use proc = new Process()
        proc.StartInfo <- info
        if not (proc.Start()) then failwithf "failed to start %s" executable
        use stdin = proc.StandardInput
        stdin.Write payload
        stdin.Flush()
        stdin.Close()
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

        if not exitedInTime then
            try
                proc.WaitForExit 5000 |> ignore
            with _ ->
                ()

        let stdout, outTrunc = drainCaptured stdoutTask
        let stderr, errTrunc = drainCaptured stderrTask
        let exitCode = if exitedInTime then proc.ExitCode else -1
        ProcCapture.create exitCode stdout stderr (not exitedInTime) (outTrunc || errTrunc)

    let tryRunCaptureBounded
        (maxCaptureBytes: int)
        (workingDirectory: string)
        (environment: (string * string option) list)
        (timeout: TimeSpan option)
        (executable: string)
        (arguments: string list)
        : ProcessResult =
        runBoundedCore maxCaptureBytes workingDirectory environment timeout executable arguments None

    /// Runs a captured child pinned to a processor mask (Windows and Linux).
    let runCaptureWithAffinity
        (workingDirectory: string)
        (environment: (string * string option) list)
        (timeout: TimeSpan option)
        (executable: string)
        (arguments: string list)
        (mask: nativeint)
        : ProcessResult =
        let result =
            runBoundedCore MaxCaptureBytes workingDirectory environment timeout executable arguments (Some mask)

        if result.TimedOut then
            let secs = timeout |> Option.map (fun t -> t.TotalSeconds) |> Option.defaultValue 0.0
            failwithf "%s timed out after %.1f seconds" executable secs
        else
            result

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

    let runCaptureInEnv
        (workingDirectory: string)
        (environment: (string * string option) list)
        (executable: string)
        (arguments: string list)
        : ProcessResult =
        runCapture workingDirectory environment (Some defaultCaptureTimeout) executable arguments

    /// Runs a child whose stdout is a file, not text: the bytes are streamed straight into `path` so a binary
    /// download (an artifact zip) is never decoded. stderr stays text, for the failure message.
    let runCaptureToFile
        (workingDirectory: string)
        (executable: string)
        (arguments: string list)
        (path: string)
        : ProcessResult =
        let info = startInfo executable arguments workingDirectory true []
        use proc = new Process()
        proc.StartInfo <- info
        if not (proc.Start()) then failwithf "failed to start %s" executable
        let directory = Path.GetDirectoryName path

        if not (String.IsNullOrEmpty directory) then
            Directory.CreateDirectory directory |> ignore

        let stderrTask = readBoundedStreamAsync MaxCaptureBytes proc.StandardError.BaseStream

        use stream = File.Create path
        let copyTask = proc.StandardOutput.BaseStream.CopyToAsync stream
        let exitedInTime = waitForExitResponsive proc (Some defaultCaptureTimeout)

        if not exitedInTime then
            try
                proc.Kill true
            with _ ->
                ()

        try
            Task.WaitAll([| copyTask; stderrTask :> Task |], pipeDrainTimeout) |> ignore
        with _ ->
            ()

        if not exitedInTime then
            try
                proc.WaitForExit 5000 |> ignore
            with _ ->
                ()

        let stderr, errTrunc = drainCaptured stderrTask
        let exitCode = if exitedInTime then proc.ExitCode else -1
        ProcCapture.create exitCode "" stderr (not exitedInTime) errTrunc

    /// SHA-256 of each `git cat-file --batch` blob, read as raw bytes: the reply header `<oid> <type> <size>` is
    /// parsed as bytes and exactly the blob's `<size>` bytes are hashed, so an invalid or truncated UTF-8 encoding
    /// can never change a digest. A missing object maps to "". The git arguments are constant; only the revspecs
    /// travel on stdin.
    let gitBlobSha256 (workingDirectory: string) (revspecs: string list) : (string * string) list =
        if revspecs.IsEmpty then []
        else
            let info = startInfo "git" [ "cat-file"; "--batch" ] workingDirectory true []
            info.RedirectStandardInput <- true
            use proc = new Process()
            proc.StartInfo <- info
            if not (proc.Start()) then failwith "failed to start git cat-file --batch"

            let writer = new StreamWriter(proc.StandardInput.BaseStream, utf8, 1024, true)

            try
                let stream = proc.StandardOutput.BaseStream

                let readHeader () =
                    // Header ends at LF: `<oid> <type> <size>` or `<revspec> missing`. Parse from the end
                    // after the last space so a revspec containing spaces cannot shift fields, and match
                    // `missing` on the exact token bytes rather than a single byte.
                    let tail = ResizeArray<byte>(16)
                    let mutable ended = false
                    let mutable b = stream.ReadByte()

                    while not ended && b >= 0 do
                        if b = 10 then ended <- true
                        elif b = 32 then tail.Clear()
                        else
                            tail.Add(byte b)

                        if not ended then
                            b <- stream.ReadByte()

                    if not ended then None
                    else
                        let token = Encoding.ASCII.GetString(tail.ToArray())
                        if String.Equals(token, "missing", StringComparison.Ordinal) then
                            Some(true, 0)
                        else
                            match Int32.TryParse(token, Globalization.NumberStyles.None, Globalization.CultureInfo.InvariantCulture) with
                            | true, size when size >= 0 && size <= 16 * 1024 * 1024 -> Some(false, size)
                            | _ -> failwithf "git cat-file header tail '%s' is invalid" token

                let readBlobDigest size =
                    // Hash while reading: no full-blob buffer, so the exact bytes are consumed once.
                    use hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256)
                    let buffer = ArrayPool<byte>.Shared.Rent 65536

                    try
                        let mutable remaining = size

                        while remaining > 0 do
                            let count = stream.Read(buffer, 0, Math.Min(buffer.Length, remaining))
                            if count <= 0 then failwith "git cat-file truncated a blob"
                            hash.AppendData(buffer, 0, count)
                            remaining <- remaining - count

                        stream.ReadByte() |> ignore
                        hash.GetHashAndReset() |> Convert.ToHexString
                    finally
                        ArrayPool<byte>.Shared.Return buffer

                let answers = ResizeArray<string * string>()

                for request in revspecs do
                    writer.WriteLine request
                    writer.Flush()

                    match readHeader () with
                    | Some(true, _) -> answers.Add(request, "")
                    | Some(false, size) -> answers.Add(request, readBlobDigest size)
                    | None -> failwithf "git cat-file ended before answering %s" request

                List.ofSeq answers
            finally
                try
                    writer.Dispose()
                with _ ->
                    ()

                try
                    proc.Kill true
                with _ ->
                    ()

                try
                    proc.WaitForExit 5000 |> ignore
                with _ ->
                    ()

    let requireSuccess (label: string) (result: ProcessResult) : unit =
        if result.ExitCode <> 0 then
            failwithf
                "%s failed (%d):%s%s"
                label
                result.ExitCode
                Environment.NewLine
                (String.Join(Environment.NewLine, Output.failLines (Output.combined result.Stdout result.Stderr)))

    let findFreePort () : int =
        let listener = new TcpListener(IPAddress.Loopback, 0)
        listener.Start()

        try
            (listener.LocalEndpoint :?> IPEndPoint).Port
        finally
            listener.Stop()

    let waitForTcpUntilStopped
        (host: string)
        (port: int)
        (timeout: TimeSpan)
        (stopped: unit -> bool)
        : bool =
        let deadline = DateTime.UtcNow + timeout
        let mutable ready = false

        while not ready && DateTime.UtcNow < deadline && not (stopped ()) do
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

    let waitForTcp (host: string) (port: int) (timeout: TimeSpan) : bool =
        waitForTcpUntilStopped host port timeout (fun () -> false)

    let startReady
        (root: string)
        (name: string)
        (environment: (string * string option) list)
        (executable: string)
        (arguments: string list)
        (port: int)
        : ChildProcess =
        let child = startBackgroundLogged root name environment executable arguments

        if not (waitForTcpUntilStopped "127.0.0.1" port (TimeSpan.FromSeconds 30.0) (fun () -> child.Process.HasExited)) then
            let exited = child.Process.HasExited
            let exitCode = if exited then child.Process.ExitCode else 0
            stopChild child
            let status = if exited then sprintf " (exited %d)" exitCode else ""
            failwithf "process did not become ready: %s on port %d%s (log %s)" executable port status child.LogPath

        child
