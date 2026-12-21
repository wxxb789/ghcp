namespace Ghcp.Harness

module TrxCounters =

    open System
    open System.Globalization
    open System.IO
    open System.Xml
    open System.Xml.Linq

    type Counters =
        { Total: int
          Passed: int
          Failed: int }

    [<Literal>]
    let private TrxNamespace = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"

    let private parseAttribute (element: XElement) (name: string) : Result<int, string> =
        match element.Attribute(XName.Get name) |> Option.ofObj with
        | None -> Error(sprintf "TRX Counters is missing @%s" name)
        | Some attribute ->
            let text = attribute.Value

            match Int32.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture) with
            | true, value -> Ok value
            | _ -> Error(sprintf "TRX Counters @%s is not an integer: %s" name text)

    let private readCounters (path: string) : Result<Counters, string> =
        use reader = XmlReader.Create(path, XmlReaderSettings(DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null))
        let document = XDocument.Load(reader)
        let ns = XNamespace.Get TrxNamespace
        let root = document.Root

        if isNull root || root.Name <> (ns + "TestRun") then
            Error(sprintf "TRX has no TestRun root element: %s" path)
        else
            match root.Element(ns + "ResultSummary") |> Option.ofObj with
            | None -> Error(sprintf "TRX has no TestRun/ResultSummary element: %s" path)
            | Some summary ->
                match summary.Element(ns + "Counters") |> Option.ofObj with
                | None -> Error(sprintf "TRX has no TestRun/ResultSummary/Counters element: %s" path)
                | Some counters ->
                    match parseAttribute counters "total", parseAttribute counters "passed", parseAttribute counters "failed" with
                    | Ok total, Ok passed, Ok failed ->
                        if failed > 0 then
                            Error(sprintf "TRX reports %d failed test(s): %s" failed path)
                        else
                            Ok { Total = total; Passed = passed; Failed = failed }
                    | Error message, _, _
                    | _, Error message, _
                    | _, _, Error message -> Error message

    /// Reads TestRun/ResultSummary/Counters with XDocument. A missing file, a missing element, a non-integer
    /// attribute or any failed test is an Error, so a passing count never comes from a red run.
    let read (path: string) : Result<Counters, string> =
        if not (File.Exists path) then
            Error(sprintf "TRX file not found: %s" path)
        else
            try
                readCounters path
            with
            | :? XmlException as ex -> Error(sprintf "TRX is not valid XML: %s: %s" path ex.Message)
            | :? IOException as ex -> Error(sprintf "TRX cannot be read: %s: %s" path ex.Message)

    let passed (path: string) : Result<int, string> =
        read path |> Result.map (fun counters -> counters.Passed)
