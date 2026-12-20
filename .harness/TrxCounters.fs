namespace Ghcp.Harness

module TrxCounters =

    open System
    open System.Collections.Generic
    open System.Globalization
    open System.IO
    open System.Text.Json
    open System.Xml
    open System.Xml.Linq

    let ns = XNamespace.Get "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"

    type Counters =
        { Total: int
          Passed: int
          Failed: int }

    let private invalid format = Printf.ksprintf (fun message -> raise (InvalidDataException message)) format

    let readTestRun (path: string) =
        use reader = XmlReader.Create(path, XmlReaderSettings(DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null))
        let root = XDocument.Load(reader).Root
        if isNull root || root.Name <> ns + "TestRun" then invalid "TRX has no TestRun root element: %s" path
        root

    let private requireChild path (element: XElement) name =
        match element.Elements(ns + name) |> Seq.truncate 2 |> Seq.toList with
        | [ child ] -> child
        | _ -> invalid "%s: expected one %s under %s" path name element.Name.LocalName

    let private readCounters path root =
        let counters = requireChild path root "ResultSummary" |> fun summary -> requireChild path summary "Counters"
        let count name =
            let attribute = counters.Attribute(XName.Get name)
            if isNull attribute then invalid "TRX Counters is missing @%s" name
            match Int32.TryParse(attribute.Value, NumberStyles.None, CultureInfo.InvariantCulture) with
            | true, value -> value
            | _ -> invalid "TRX Counters @%s is not an integer: %s" name attribute.Value

        let totals = { Total = count "total"; Passed = count "passed"; Failed = count "failed" }
        if int64 totals.Passed + int64 totals.Failed > int64 totals.Total then
            invalid "%s: passed and failed counts exceed total" path
        totals

    /// Reads TestRun/ResultSummary/Counters. Invalid input or a failed test is an Error.
    let read (path: string) : Result<Counters, string> =
        if not (File.Exists path) then
            Error(sprintf "TRX file not found: %s" path)
        else
            try
                let counters = readTestRun path |> readCounters path
                if counters.Failed > 0 then
                    Error(sprintf "TRX reports %d failed test(s): %s" counters.Failed path)
                else
                    Ok counters
            with
            | :? InvalidDataException as ex -> Error ex.Message
            | :? XmlException as ex -> Error(sprintf "TRX is not valid XML: %s: %s" path ex.Message)
            | :? IOException as ex -> Error(sprintf "TRX cannot be read: %s: %s" path ex.Message)

    let passed (path: string) : Result<int, string> =
        read path |> Result.map (fun counters -> counters.Passed)

    let failure threshold counters =
        if counters.Total = 0 then Some "no tests matched the filter"
        elif counters.Failed > 0 then Some(sprintf "%d tests failed" counters.Failed)
        elif counters.Passed < threshold then Some(sprintf "%d passed, expected at least %d" counters.Passed threshold)
        else None

    let private pathSegment (value: string) =
        not (String.IsNullOrWhiteSpace value) && value <> "." && value <> ".."
        && Seq.forall (fun c -> Char.IsAsciiLetterOrDigit c || c = '.' || c = '_' || c = '-') value

    let private thresholds (path: string) =
        use stream = File.OpenRead path
        use doc = JsonDocument.Parse stream
        let seen = HashSet<string * string>()
        let rows =
            [| for row in doc.RootElement.EnumerateArray() do
                   let name = row.GetProperty("class").GetString()
                   let project = row.GetProperty("project").GetString()
                   let threshold = row.GetProperty("threshold").GetInt32()
                   if not (pathSegment name && pathSegment project && threshold > 0 && seen.Add((project, name))) then
                       invalid "%s: invalid or duplicate threshold for %s/%s" path project name
                   yield name, project, threshold |]
        if rows.Length = 0 then invalid "%s: no threshold rows" path
        rows

    let private runWith reportError (directory: string) (thresholdPath: string) (outputPath: string) =
        try
            let rules = thresholds thresholdPath
            let rids =
                rules
                |> Seq.map (fun (_, project, _) -> Path.Combine(directory, project))
                |> Seq.distinct
                |> Seq.filter Directory.Exists
                |> Seq.collect (fun projectDirectory -> Directory.EnumerateDirectories projectDirectory)
                |> Seq.map (fun ridDirectory -> Path.GetFileName ridDirectory)
                |> Seq.distinct
                |> Seq.sort
                |> Seq.toArray
            if rids.Length = 0 then invalid "%s: no TRX RID directories" directory

            let rows =
                [| for name, project, threshold in rules do
                       for rid in rids do
                           let path = Path.Combine(directory, project, rid, name + ".trx")
                           let counts = readTestRun path |> readCounters path
                           yield {| ``class`` = name; project = project; rid = rid; total = counts.Total
                                    passed = counts.Passed; failed = counts.Failed; threshold = threshold |},
                                 failure threshold counts |]
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath outputPath)) |> ignore
            let options = JsonSerializerOptions(WriteIndented = true, NewLine = "\n")
            File.WriteAllText(outputPath, JsonSerializer.Serialize(Array.map fst rows, options) + "\n")

            for row, error in rows do
                match error with
                | Some reason -> reportError (sprintf "FAIL %s/%s/%s: %s" row.project row.rid row.``class`` reason)
                | None -> ()
            if Array.exists (snd >> Option.isSome) rows then 1 else 0
        with
        | error when (error :? InvalidDataException || error :? IOException || error :? XmlException || error :? JsonException
                      || error :? InvalidOperationException || error :? KeyNotFoundException || error :? FormatException) ->
            reportError (sprintf "FAIL trx-counts: %s" error.Message)
            1

    let run directory thresholdPath outputPath = runWith (eprintfn "%s") directory thresholdPath outputPath

    let proofs root =
        let directory = Path.Combine(root, "count-proof")
        let runs = Path.Combine(directory, "counts")
        let classDirectory = Path.Combine(runs, "Ghcp.CodecTests", "test-rid")
        Directory.CreateDirectory classDirectory |> ignore
        let thresholds = Path.Combine(directory, "thresholds.json")
        let output = Path.Combine(directory, "counts.json")
        let report = Path.Combine(classDirectory, "Sample.trx")
        File.WriteAllText(thresholds, """[{"class":"Sample","project":"Ghcp.CodecTests","threshold":2}]""")
        let plant total passed failed =
            let trx = sprintf """<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><ResultSummary><Counters total="%d" passed="%d" failed="%d"/></ResultSummary></TestRun>""" total passed failed
            File.WriteAllText(report, trx)
            runWith ignore runs thresholds output

        let clean = plant 2 2 0 = 0
        [ "trx-counts.below-threshold", clean && plant 1 1 0 = 1, "one pass is below the threshold of two"
          "trx-counts.failed", clean && plant 3 2 1 = 1, "one failure invalidates a run that meets its threshold"
          "trx-counts.zero-match", clean && plant 0 0 0 = 1, "zero total invalidates a filtered run" ]
