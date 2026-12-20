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

