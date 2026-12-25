namespace Ghcp.Harness

open System
open System.Diagnostics
open System.IO
open System.Text
open System.Text.Json
open Microsoft.CodeAnalysis

type RuleFinding =
    { Rule: string
      Path: string
      Line: int
      Message: string }

type HostInfo =
    { Roslyn: string
      RoslynPath: string
      RoslynCSharp: string
      RoslynCSharpPath: string
      Fcs: string
      FcsPath: string
      Sdk: string
      RuntimeDir: string }

/// The server reports its own memory with each response: `dotnet fsi` launches the SDK host as a
/// grandchild, so a reading from the launcher's PID is the launcher's few MiB, never the scan's peak.
module HostMemory =

    let private gate = obj()
    let mutable private sampledWorkingSet = 0L
    let mutable private sampledPrivate = 0L

    /// Folds the current process reading into the high-water marks. Called after each project
    /// compilation and once per response, so a long scan reports what it reached, not what is left.
    let sample () =
        try
            use current = Process.GetCurrentProcess()
            let workingSet = current.WorkingSet64
            let privateBytes = current.PrivateMemorySize64
            lock gate (fun () ->
                sampledWorkingSet <- max sampledWorkingSet workingSet
                sampledPrivate <- max sampledPrivate privateBytes)
        with _ -> ()

    let private peakWorkingSet () =
        // Windows keeps a true peak; where the counter is absent the samples stand alone.
        try
            use current = Process.GetCurrentProcess()
            max sampledWorkingSet current.PeakWorkingSet64
        with _ -> sampledWorkingSet

    let writeJson (writer: Utf8JsonWriter) =
        sample ()
        writer.WriteStartObject("memory")
        writer.WriteNumber("peakWorkingSetBytes", peakWorkingSet ())
        writer.WriteNumber("peakPrivateBytes", sampledPrivate)
        writer.WriteEndObject()

    /// A fixture overlay is compiled once and never cached, so the warm server releases it before
    /// the next request: otherwise every fixture set's project graph waits on a later collection.
    let release () =
        GC.Collect(2, GCCollectionMode.Forced, true, true)

module JsonRead =

    let tryProperty (name: string) (element: JsonElement) : JsonElement option =
        match element.ValueKind with
        | JsonValueKind.Object ->
            match element.TryGetProperty(name) with
            | true, value -> Some value
            | _ -> None
        | _ -> None

    let stringProperty (name: string) (element: JsonElement) : string option =
        match tryProperty name element with
        | Some value when value.ValueKind = JsonValueKind.String -> Some(value.GetString())
        | _ -> None

    let stringOr (name: string) (fallback: string) (element: JsonElement) : string =
        stringProperty name element |> Option.defaultValue fallback

    let intOr (name: string) (fallback: int) (element: JsonElement) : int =
        match tryProperty name element with
        | Some value when value.ValueKind = JsonValueKind.Number ->
            match value.TryGetInt32() with
            | true, parsed -> parsed
            | _ -> fallback
        | _ -> fallback

    let boolOr (name: string) (fallback: bool) (element: JsonElement) : bool =
        match tryProperty name element with
        | Some value when value.ValueKind = JsonValueKind.True -> true
        | Some value when value.ValueKind = JsonValueKind.False -> false
        | _ -> fallback

    let arrayProperty (name: string) (element: JsonElement) : JsonElement list =
        match tryProperty name element with
        | Some value when value.ValueKind = JsonValueKind.Array ->
            [ for item in value.EnumerateArray() -> item ]
        | _ -> []

    let stringArray (name: string) (element: JsonElement) : string list =
        arrayProperty name element
        |> List.choose (fun item ->
            if item.ValueKind = JsonValueKind.String then Some(item.GetString()) else None)

    let objectProperties (name: string) (element: JsonElement) : (string * JsonElement) list =
        match tryProperty name element with
        | Some value when value.ValueKind = JsonValueKind.Object ->
            [ for property in value.EnumerateObject() -> property.Name, property.Value ]
        | _ -> []

module JsonWrite =

    let encode (write: Utf8JsonWriter -> unit) : string =
        use stream = new MemoryStream()
        use writer = new Utf8JsonWriter(stream)
        write writer
        writer.Flush()
        Encoding.UTF8.GetString(stream.ToArray())

    let writeHost (writer: Utf8JsonWriter) (host: HostInfo) : unit =
        writer.WriteStartObject("host")
        writer.WriteString("roslyn", host.Roslyn)
        writer.WriteString("roslynPath", host.RoslynPath)
        writer.WriteString("roslynCSharp", host.RoslynCSharp)
        writer.WriteString("roslynCSharpPath", host.RoslynCSharpPath)
        writer.WriteString("fcs", host.Fcs)
        writer.WriteString("fcsPath", host.FcsPath)
        writer.WriteString("sdk", host.Sdk)
        writer.WriteString("runtimeDir", host.RuntimeDir)
        writer.WriteEndObject()

    let responseWith (response: RuleFinding list) (host: HostInfo) (failure: string option) (writePayload: Utf8JsonWriter -> unit) : string =
        encode (fun writer ->
            writer.WriteStartObject()
            writer.WriteNumber("schema", 1)
            writer.WriteStartArray("findings")

            for finding in response do
                writer.WriteStartObject()
                writer.WriteString("rule", finding.Rule)
                writer.WriteString("path", finding.Path)
                writer.WriteNumber("line", finding.Line)
                writer.WriteString("message", finding.Message)
                writer.WriteEndObject()

            writer.WriteEndArray()
            writeHost writer host
            HostMemory.writeJson writer

            match failure with
            | Some message ->
                writer.WriteString("failure", message)
            | None -> ()

            writePayload writer
            writer.WriteEndObject())

    let response findings host failure = responseWith findings host failure ignore

module RuleLocation =

    let lineOfNode (node: SyntaxNode) : int =
        node.GetLocation().GetLineSpan().StartLinePosition.Line + 1

    let lineOfToken (token: SyntaxToken) : int =
        token.GetLocation().GetLineSpan().StartLinePosition.Line + 1

    let lineOfLocation (location: Location) : int =
        let span = location.GetLineSpan()

        if span.IsValid then
            span.StartLinePosition.Line + 1
        else
            0
