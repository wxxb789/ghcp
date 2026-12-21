namespace Ghcp.Harness

open System
open System.IO
open System.IO.Pipes
open System.Security.Cryptography
open System.Text
open System.Text.Json
open System.Threading.Tasks

module internal RestoreSdkWorker =

    let private server = """
open System
open System.IO
open System.IO.Pipes
open System.Text

use pipe = new NamedPipeClientStream(".", fsi.CommandLineArgs.[1], PipeDirection.InOut)
pipe.Connect(120000)
use reader = new BinaryReader(pipe)
use writer = new BinaryWriter(pipe)
let limit = Int32.Parse fsi.CommandLineArgs.[2]
let rec serve () =
    let command = try Some(reader.ReadInt32()) with :? EndOfStreamException -> None
    match command with
    | None -> ()
    | Some command ->
        let args = Array.init (reader.ReadInt32()) (fun _ -> reader.ReadString())
        let exitCode, stdout, stderr =
            use output = new StringWriter()
            use error = new StringWriter()
            let previousOut, previousError = Console.Out, Console.Error
            Console.SetOut output
            Console.SetError error
            let status =
                try
                    try
                        match command with
                        | 1 -> readImports args
                        | 2 -> executeRestore args
                        | _ -> invalidOp "unknown SDK worker request"
                    with ex ->
                        error.WriteLine(ex.ToString())
                        1
                finally
                    Console.SetOut previousOut
                    Console.SetError previousError
            status, output.ToString(), error.ToString()
        let truncated = Encoding.UTF8.GetByteCount stdout > limit || Encoding.UTF8.GetByteCount stderr > limit
        writer.Write exitCode
        writer.Write truncated
        writer.Write(if truncated then "" else stdout)
        writer.Write(if truncated then "SDK worker output exceeded the capture limit" else stderr)
        writer.Flush()
        serve ()
serve ()
"""

    type private Worker =
        { Sdk: string
          Environment: (string * string option) list
          Directory: string
          Child: Proc.ChildProcess
          Pipe: NamedPipeServerStream }

    let private gate = obj()
    let mutable private current: Worker option = None

    let private stop () =
        for worker in Option.toList current do
            current <- None
            worker.Pipe.Dispose()
            Proc.stopChild worker.Child
            Directory.Delete(worker.Directory, true)

    let reset () = lock gate stop

    do AppDomain.CurrentDomain.ProcessExit.Add(fun _ -> reset ())

    let private start sdk environment assemblies (body: string) =
        let directory = Directory.CreateTempSubdirectory("ghcp-nuget-").FullName
        let pipeName = "n-" + Convert.ToHexString(RandomNumberGenerator.GetBytes 6)
        let pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous ||| PipeOptions.CurrentUserOnly)
        let mutable child = None
        try
            let script = Path.Combine(directory, "worker.fsx")
            let code =
                [ yield "#I " + JsonSerializer.Serialize<string> sdk
                  for assembly in assemblies do yield "#r " + JsonSerializer.Serialize<string>(Path.Combine(sdk, assembly + ".dll"))
                  yield body
                  yield server ]
            File.WriteAllLines(script, code)
            let proc =
                Proc.startBackgroundLogged directory "restore-sdk" environment "dotnet"
                    [ "exec"; Path.Combine(sdk, "FSharp", "fsi.dll"); "--nologo"; "--noninteractive"; "--exec"; script
                      pipeName; string Proc.MaxCaptureBytes ]
            child <- Some proc
            let connected = pipe.WaitForConnectionAsync()
            let exited = proc.Process.WaitForExitAsync()
            Task.WhenAny(connected, exited).WaitAsync(TimeSpan.FromMinutes 2.0).GetAwaiter().GetResult() |> ignore
            if not pipe.IsConnected then
                Proc.stopChild proc
                child <- None
                raise (IOException("SDK worker failed to start: " + File.ReadAllText proc.LogPath))
            { Sdk = sdk; Environment = environment; Directory = directory; Child = proc; Pipe = pipe }
        with _ ->
            pipe.Dispose()
            for proc in Option.toList child do Proc.stopChild proc
            Directory.Delete(directory, true)
            reraise ()

    // Each request keeps its own verified graph and config. Only the SDK runtime is reused.
    let run sdk environment (timeout: TimeSpan) assemblies body (command: int) (args: string list) =
        lock gate (fun () ->
            try
                let worker =
                    match current with
                    | Some worker when worker.Sdk = sdk && worker.Environment = environment && not worker.Child.Process.HasExited -> worker
                    | _ ->
                        stop ()
                        let worker = start sdk environment assemblies body
                        current <- Some worker
                        worker
                let reply = Task.Run(fun () ->
                    use input = new BinaryReader(worker.Pipe, Encoding.UTF8, true)
                    use output = new BinaryWriter(worker.Pipe, Encoding.UTF8, true)
                    output.Write command
                    output.Write args.Length
                    for arg in args do output.Write arg
                    output.Flush()
                    let exitCode = input.ReadInt32()
                    let truncated = input.ReadBoolean()
                    let stdout = input.ReadString()
                    let stderr = input.ReadString()
                    ProcCapture.create exitCode stdout stderr false truncated)
                reply.WaitAsync(timeout).GetAwaiter().GetResult()
            with
            | :? TimeoutException | :? IOException as failure ->
                stop ()
                ProcCapture.create -1 "" failure.Message (failure :? TimeoutException) false)
