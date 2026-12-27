namespace Ghcp.Harness

open System
open System.IO
open System.Text
open System.Text.Json

type HostFinding =
    { Rule: string
      Path: string
      Line: int
      Message: string }

type HostIdentity =
    { Roslyn: string
      RoslynPath: string
      RoslynCSharp: string
      RoslynCSharpPath: string
      Fcs: string
      FcsPath: string
      Sdk: string
      RuntimeDir: string }

/// Memory the analyzer child had reached when it answered a request, measured inside the child.
type AnalyzerRequestMemory =
    { Label: string
      WallMs: int64
      PeakWorkingSetBytes: int64
      PeakPrivateBytes: int64 }

/// High-water memory a long-lived analyzer child reached while serving one scan root.
type AnalyzerServerMemory =
    { Root: string
      Kind: string
      Requests: AnalyzerRequestMemory list
      PeakWorkingSetBytes: int64
      PeakPrivateBytes: int64 }

/// The regression verdict over every analyzer child an invocation started.
type AnalyzerMemoryVerdict =
    { PeakWorkingSetBytes: int64
      PeakPrivateBytes: int64
      BudgetBytes: int64
      Servers: int
      Requests: int
      Ok: bool }

module HostJson =

    let writeFinding (writer: Utf8JsonWriter) (rule: string) (path: string) (line: int) (message: string) =
        writer.WriteStartObject()
        writer.WriteString("rule", rule)
        writer.WriteString("path", path)
        writer.WriteNumber("line", line)
        writer.WriteString("message", message)
        writer.WriteEndObject()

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

    let encode (write: Utf8JsonWriter -> unit) : string =
        use stream = new MemoryStream()
        use writer = new Utf8JsonWriter(stream)
        write writer
        writer.Flush()
        Encoding.UTF8.GetString(stream.ToArray())

