namespace Ghcp.Harness

/// The capture driver's fixture inputs, scratch tree and mock process.
module CorpusCaptureInputs =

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

    let readJson (path: string) : JsonDocument = JsonDocument.Parse(File.ReadAllBytes path)

    let stringList (element: JsonElement) (name: string) : string list =
        match element.TryGetProperty name with
        | true, values when values.ValueKind = JsonValueKind.Array ->
            values.EnumerateArray()
            |> Seq.map _.GetString()
            |> Seq.filter (fun item -> not (isNull item))
            |> List.ofSeq
        | _ -> []

    let requiredString (element: JsonElement) (name: string) (path: string) : string =
        match element.TryGetProperty name with
        | true, value when value.ValueKind = JsonValueKind.String ->
            value.GetString() |> Option.ofObj |> Option.defaultValue ""
        | _ -> failwithf "%s: missing string member %s" path name

    let prompts (fixtures: string) : Prompt list =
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

    let vocabulary (fixtures: string) : Set<string> * string * JsonElement =
        let path = Path.Combine(fixtures, "capture", "scratch-vocabulary.json")
        use document = readJson path
        let root = document.RootElement
        let words = stringList root "words" |> Set.ofList
        let image = root.GetProperty "image"
        words, requiredString image "base64" path, root.Clone()

    /// Writes the scratch project: synthetic text files, the large file, and the 1x1 PNG.
    let writeScratch (project: string) (root: JsonElement) : unit =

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

    let startMock (root: string) (project: string) (port: int) (script: string) (capture: string) : Process =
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

    let freePort () : int =
        let listener = new TcpListener(IPAddress.Loopback, 0)
        listener.Start()
        let port = (listener.LocalEndpoint :?> IPEndPoint).Port
        listener.Stop()
        port

    let waitForPort (port: int) : bool =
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
