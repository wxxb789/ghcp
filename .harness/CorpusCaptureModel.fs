namespace Ghcp.Harness

/// The capture driver's settings, sandbox preconditions and argument parsing. Split from `CorpusCapture.fs`
/// to keep every harness file under the 800-line bound.
module CorpusCaptureModel =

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

    let error (message: string) =
        Console.Error.WriteLine("corpus-capture: " + message)

    // ---------------------------------------------------------------- options

    /// The closed option set this entry point accepts; anything else is not an option at all.
    type private Option =
        | Cli
        | Install
        | Out
        | Method
        | Fixtures
        | PromptTimeout

    let private optionOf (name: string) : Option option =
        match name with
        | "--cli" -> Some Cli
        | "--install" -> Some Install
        | "--out" -> Some Out
        | "--method" -> Some Method
        | "--fixtures" -> Some Fixtures
        | "--prompt-timeout" -> Some PromptTimeout
        | _ -> None

    let parseArguments (arguments: string list) : Result<Settings, string> =
        let rec loop (values: Map<Option, string>) (remaining: string list) : Result<Map<Option, string>, string> =
            match remaining with
            | [] -> Ok values
            | name :: value :: tail ->
                match optionOf name with
                | Some option -> loop (Map.add option value values) tail
                | None -> Error("unexpected argument: " + name)
            | [ name ] ->
                match optionOf name with
                | Some _ -> Error("unknown or incomplete option: " + name)
                | None -> Error("unexpected argument: " + name)

        let optionValue (name: Option) (values: Map<Option, string>) = Map.tryFind name values

        match loop Map.empty arguments with
        | Error message -> Error message
        | Ok values ->
            match
                optionValue Cli values,
                optionValue Install values,
                optionValue Out values,
                optionValue Method values
            with
            | Some cli, Some install, Some outputDirectory, Some method ->
                let timeout =
                    match optionValue PromptTimeout values with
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
                            defaultArg (optionValue Fixtures values) "tests/Ghcp.CodecTests/Fixtures/Corpus"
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
    let preconditions (method: string) : Result<Enforcement, string list> =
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
