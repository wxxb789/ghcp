namespace Ghcp.Harness

module SmokeChat =

    open System
    open System.IO
    open System.Text.Json

    let rec private canonicalJsonEqual (left: JsonElement) (right: JsonElement) : bool =
        if left.ValueKind <> right.ValueKind then
            false
        else
            match left.ValueKind with
            | JsonValueKind.Object ->
                let leftProperties =
                    left.EnumerateObject()
                    |> Seq.map (fun property -> property.Name, property.Value)
                    |> Map.ofSeq
                let rightProperties =
                    right.EnumerateObject()
                    |> Seq.map (fun property -> property.Name, property.Value)
                    |> Map.ofSeq

                leftProperties.Count = rightProperties.Count
                && leftProperties
                   |> Map.forall (fun name value ->
                       match Map.tryFind name rightProperties with
                       | Some other -> canonicalJsonEqual value other
                       | None -> false)
            | JsonValueKind.Array ->
                let leftItems = left.EnumerateArray() |> Seq.toArray
                let rightItems = right.EnumerateArray() |> Seq.toArray

                leftItems.Length = rightItems.Length
                && Array.forall2 canonicalJsonEqual leftItems rightItems
            | JsonValueKind.Number ->
                let leftNumber = left.GetDouble()
                let rightNumber = right.GetDouble()
                leftNumber = rightNumber
            | JsonValueKind.String -> left.GetString() = right.GetString()
            | JsonValueKind.True
            | JsonValueKind.False
            | JsonValueKind.Null -> true
            | _ -> false

    let private readCapturedChat (captureDirectory: string) : (string * Map<string, string>) option =
        if not (Directory.Exists captureDirectory) then
            None
        else
            Directory.GetFiles(captureDirectory, "requests-*.jsonl")
            |> Array.collect File.ReadAllLines
            |> Array.choose (fun line ->
                if String.IsNullOrWhiteSpace line then
                    None
                else
                    try
                        use document = JsonDocument.Parse line
                        let root = document.RootElement

                        if root.GetProperty("path").GetString() = "/chat/completions" then
                            let headerValues =
                                match root.TryGetProperty("headerValues") with
                                | true, values ->
                                    values.EnumerateObject()
                                    |> Seq.map (fun property -> property.Name, property.Value.GetString())
                                    |> Map.ofSeq
                                | _ -> Map.empty

                            Some(root.GetProperty("body").GetString(), headerValues)
                        else
                            None
                    with _ ->
                        None)
            |> Array.tryLast

    let s1UpstreamShape (root: string) (captureDirectory: string) : bool * string =
        let upstreamExpected = File.ReadAllText(Path.Combine(root, "bench", "scenarios", "s1", "upstream.chat.json"))

        match readCapturedChat captureDirectory with
        | None -> false, "no captured /chat/completions request"
        | Some(body, headers) ->
            try
                use actual = JsonDocument.Parse body
                use expected = JsonDocument.Parse upstreamExpected
                let initiator = Map.tryFind "x-initiator" headers
                let interactionType = Map.tryFind "x-interaction-type" headers
                let shaped = canonicalJsonEqual actual.RootElement expected.RootElement
                let headerOk = initiator = Some "agent" && interactionType = Some "conversation-agent"
                shaped && headerOk,
                sprintf
                    "shaped %b, x-initiator %A, x-interaction-type %A"
                    shaped
                    initiator
                    interactionType
            with ex ->
                false, ex.Message
