namespace Ghcp.Harness

module TestTrx =

    open System
    open System.IO
    open System.Xml.Linq

    type TrxResult =
        { ClassName: string
          TestName: string
          MethodName: string
          Outcome: string
          Message: string
          TestId: string }

    type TrxSummary =
        { Total: int
          Executed: int
          Passed: int
          Failed: int
          Results: TrxResult list }

    let private localName (element: XElement) (name: string) = String.Equals(element.Name.LocalName, name, StringComparison.Ordinal)

    let private attribute (element: XElement) (name: string) =
        match Option.ofObj (element.Attribute(XName.Get name)) with
        | None -> ""
        | Some value -> value.Value

    let private firstDescendant (root: XElement) (name: string) =
        root.Descendants() |> Seq.tryFind (fun element -> localName element name)

    let private child (element: XElement) (name: string) =
        element.Elements() |> Seq.tryFind (fun item -> localName item name)

    let private descendant (element: XElement) (name: string) =
        element.Descendants() |> Seq.tryFind (fun item -> localName item name)

    let private readInt (element: XElement) (name: string) : int option =
        match Int32.TryParse(attribute element name) with
        | true, value -> Some value
        | _ -> None

    let private errorMessage (result: XElement) =
        match child result "Output" with
        | Some output ->
            match descendant output "ErrorInfo" with
            | Some info ->
                match child info "Message" with
                | Some message -> message.Value
                | None -> ""
            | None -> ""
        | None -> ""

    let private parseDocument (path: string) (document: XDocument) : Result<TrxSummary, string> =
        try
            let counters =
                document.Descendants()
                |> Seq.tryFind (fun element -> localName element "Counters")

            match counters with
            | None -> Error "TRX has no ResultSummary/Counters"
            | Some element ->
                match readInt element "total", readInt element "executed", readInt element "passed", readInt element "failed" with
                | Some total, Some executed, Some passed, Some failed ->
                    let tests = System.Collections.Generic.Dictionary<string, string * string>(StringComparer.Ordinal)

                    for item in document.Descendants() do
                        if localName item "UnitTest" then
                            let id = attribute item "id"

                            match descendant item "TestMethod" with
                            | Some methodElement ->
                                tests.[id] <- (attribute methodElement "className", attribute methodElement "name")
                            | None -> tests.[id] <- ("", "")

                    let results =
                        [ for item in document.Descendants() do
                              if localName item "UnitTestResult" then
                                  let testId = attribute item "testId"
                                  let className, methodName =
                                      match tests.TryGetValue testId with
                                      | true, value -> value
                                      | _ -> "", ""
                                  yield
                                      { ClassName = className
                                        TestName = attribute item "testName"
                                        MethodName = methodName
                                        Outcome = attribute item "outcome"
                                        Message = errorMessage item
                                        TestId = testId } ]

                    Ok { Total = total; Executed = executed; Passed = passed; Failed = failed; Results = results }
                | _ -> Error "TRX Counters must carry integer total/executed/passed/failed attributes"
        with ex -> Error ex.Message

    /// Reads a TRX report with XDocument. A missing or unparsable report is an error, never zero counts.
    let read (path: string) : Result<TrxSummary, string> =
        if not (File.Exists path) then
            Error(sprintf "TRX report is missing: %s" path)
        else
            try
                parseDocument path (XDocument.Load path)
            with ex -> Error(sprintf "TRX report could not be parsed (%s): %s" path ex.Message)

    let fullName (result: TrxResult) : string =
        if String.IsNullOrEmpty result.ClassName then result.TestName
        else result.ClassName + "." + result.TestName

    let failedNames (summary: TrxSummary) : string list =
        [ for result in summary.Results do
              if String.Equals(result.Outcome, "Failed", StringComparison.Ordinal) then
                  yield fullName result ]

    let passedNames (summary: TrxSummary) : string list =
        [ for result in summary.Results do
              if String.Equals(result.Outcome, "Passed", StringComparison.Ordinal) then
                  yield fullName result ]

    let hasFailed (summary: TrxSummary) (name: string) : bool =
        summary.Results
        |> List.exists (fun result ->
            String.Equals(result.Outcome, "Failed", StringComparison.Ordinal)
            && String.Equals(fullName result, name, StringComparison.Ordinal))

    let hasPassed (summary: TrxSummary) (name: string) : bool =
        summary.Results
        |> List.exists (fun result ->
            String.Equals(result.Outcome, "Passed", StringComparison.Ordinal)
            && String.Equals(fullName result, name, StringComparison.Ordinal))

    let hasName (summary: TrxSummary) (name: string) : bool =
        summary.Results
        |> List.exists (fun result -> String.Equals(fullName result, name, StringComparison.Ordinal))

    /// Per-result signature inputs sorted as required for duplicate-output comparison.
    let signature (summary: TrxSummary) : string =
        summary.Results
        |> List.map (fun result -> result.ClassName, result.TestName, result.Outcome, result.Message)
        |> List.sortWith (fun left right -> compare left right)
        |> List.map (fun (className, testName, outcome, message) ->
            String.Join("\u001f", [| className; testName; outcome; message |]))
        |> fun parts -> String.Join("\u001e", parts)
