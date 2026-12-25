namespace Ghcp.Harness

/// Must-fail cases for the four parsed-text bindings goal 0007b's corpus harness consumes: the JSON leaf bridge,
/// the one parser unwrap, the displayed text of a guard message and the character count, plus the capture-line
/// producer's file scope, the redaction substitution key, the guard's own finding constructor and the production
/// exemption path. Each case plants the reviewed form next to an unreviewed one, so removing or widening a gate
/// makes the case fail.
module SelfTestScrapeConsumer =

    open System
    open System.IO

    let jsonLeafCase = "scrape.primitive-corpus-of-json-leaf"
    let unwrapCase = "scrape.primitive-corpus-to-parser-input"
    let displayCase = "scrape.primitive-corpus-display"
    let sinkCase = "scrape.primitive-corpus-sink"
    let documentCase = "scrape.primitive-corpus-document"
    let lengthCase = "scrape.primitive-corpus-length"
    let blobCase = "scrape.primitive-corpus-credential-blob"
    let capturedLineCase = "scrape.primitive-corpus-captured-line"
    let substitutionKeyCase = "scrape.primitive-corpus-substitution-key"
    let additionCase = "scrape.primitive-corpus-addition"
    let outsideCallerCase = "scrape.primitive-corpus-outside-caller"

    let caseNames =
        [ jsonLeafCase; unwrapCase; displayCase; sinkCase; documentCase; lengthCase; capturedLineCase
          blobCase; substitutionKeyCase; additionCase; outsideCallerCase ]

    let private jsonBridge = ".harness/CorpusJson.fs:Ghcp.Harness.CorpusJson.parseElement"
    let private guardCaller = ".harness/CorpusGuard.Content.fs:Ghcp.Harness.CorpusGuardContent.hostFindings"

    let private findingsOf (findings: HostFinding list) (rule: string) (file: string) =
        findings
        |> List.choose (fun finding ->
            if finding.Rule = rule && Path.GetFileName finding.Path = file then Some(finding.Message, finding.Line) else None)

    let private lines (findings: HostFinding list) (file: string) (rule: string) (message: string) =
        findings
        |> List.choose (fun finding ->
            if finding.Rule = rule && finding.Message = message && Path.GetFileName finding.Path = file then Some finding.Line else None)
        |> List.sort

    let private hasMessage (findings: HostFinding list) (rule: string) (message: string) =
        findings |> List.exists (fun finding -> finding.Rule = rule && finding.Message = message)

    // The fixture leaf: the reviewed member shapes the analyzer reads, and the capture type the producer takes.
    let private parsedTextSource = """namespace Ghcp.Harness

open System.Text.Json

[<Struct>]
type ProcCapture =
    { Stdout: string }

[<Struct>]
type ParsedText =
    private
    | ParsedText of string

    member private this.Raw =
        let (ParsedText value) = this
        value

    static member ofJsonLeaf (value: string) : ParsedText = ParsedText value
    static member toParserInput (value: ParsedText) : string = value.Raw
    static member display (value: ParsedText) : string = value.Raw
    static member length (value: ParsedText) : int = value.Raw.Length
    static member isCredentialBlob (value: ParsedText) : bool = value.Raw.Length >= 32
    static member ofCapturedLine (capture: ProcCapture) : ParsedText list = [ ParsedText capture.Stdout ]
    static member ofJsonString (element: JsonElement) : ParsedText = ParsedText (element.GetString())
"""

    // The corpus guard's finding constructor: the only message sink the analyzer accepts. Its body builds the
    // finding record and stores the message in that record's Message field.
    let private guardModelSource = """namespace Ghcp.Harness

module CorpusGuardModel =
    type Finding =
        { Rule: string
          Path: string
          Pointer: string
          Message: string }

    let finding rule path pointer message =
        { Rule = rule; Path = path; Pointer = pointer; Message = message }
"""

    // A sink that hands the message straight back: the displayed text stays readable, so the body check must fail.
    let private identitySinkSource = """namespace Ghcp.Harness

module CorpusGuardModel =
    let finding (rule: string) (path: string) (pointer: string) (message: string) : string = message
"""

    // Harness modules that take a framework namespace or module name: identity alone must not launder.
    let private spoofSource = """namespace System.Buffers.Text

module Base64Url =
    let IsValid (value: string) : string = value
"""

    let private fakeReportSource = """namespace Ghcp.Harness

module ScrapeModel =
    let report (findings: obj) (rule: string) (path: string) (line: int) (message: string) : string = message
"""

    // The redaction substitution key: the one reviewed consumer of the realized text besides a gated parser.
    let private redactionSource = """namespace Ghcp.Harness

module CorpusRedaction =
    type SubstitutionKey = SubstitutionKey of string

    let substitutionKey (text: string) : SubstitutionKey = SubstitutionKey text
"""

    // The same member as an identity: the pinned file and name alone would let the result be compared.
    let private identityRedactionSource = """namespace Ghcp.Harness

module CorpusRedaction =
    let substitutionKey (text: string) : string = text
"""

    let private capturePromptsSource = """namespace Ghcp.Harness

module CorpusCapturePrompts =
    let scratchShas (line: ParsedText) : CorpusRedaction.SubstitutionKey list =
        [ CorpusRedaction.substitutionKey (ParsedText.toParserInput line) ]

    let leaked (line: ParsedText) : string = ParsedText.toParserInput line
"""

    /// The one reviewed caller, against the identity key: the accepted list stays clean and the read-back fails.
    let private capturePromptsIdentitySource = """namespace Ghcp.Harness

module CorpusCapturePrompts =
    let scratchShas (line: ParsedText) : string list =
        [ CorpusRedaction.substitutionKey (ParsedText.toParserInput line) ]

    let compared (line: ParsedText) : bool =
        CorpusRedaction.substitutionKey (ParsedText.toParserInput line) = "x"
"""

    /// A corpus file other than the reviewed caller: the key takes no realized text from it.
    let private corpusLeakSource = """namespace Ghcp.Harness

module CorpusLeak =
    let stolen (line: ParsedText) : CorpusRedaction.SubstitutionKey =
        CorpusRedaction.substitutionKey (ParsedText.toParserInput line)
"""

    let private corpusJsonSource = """namespace Ghcp.Harness

open System.Text.Json

module CorpusJson =
    let parseElement (element: JsonElement) : ParsedText =
        ParsedText.ofJsonLeaf (element.GetString() |> Option.ofObj |> Option.defaultValue "")

    let lines (capture: ProcCapture) : ParsedText list = ParsedText.ofCapturedLine capture
"""

    // Everything unreviewed an argument could be: a minted literal, an assembled string, a pipe into a lambda or a
    // local function, a default that is not the empty literal, a foreign element and a foreign property.
    let private mintedJsonSource = """namespace Ghcp.Harness

open System
open System.Text.Json

module CorpusJson =
    let swapLiteral = fun (_: string) -> "minted"

    let parseElement (element: JsonElement) : ParsedText =
        let value = element.GetString() |> Option.ofObj |> Option.defaultValue ""
        let minted = ParsedText.ofJsonLeaf "minted literal"
        let assembled = ParsedText.ofJsonLeaf ("prefix-" + value)
        let piped = ParsedText.ofJsonLeaf (element.GetString() |> fun _ -> "minted")
        let swapped = ParsedText.ofJsonLeaf (element.GetString() |> swapLiteral)
        let mintedText = "minted"
        let localized = ParsedText.ofJsonLeaf (element.GetString() |> Option.ofObj |> Option.defaultValue mintedText)
        let other = JsonDocument.Parse("\"minted\"").RootElement
        let foreign = ParsedText.ofJsonLeaf (other.GetString())
        let property = JsonDocument.Parse("{\"minted\":1}").RootElement.EnumerateObject() |> Seq.head
        let foreignName = ParsedText.ofJsonLeaf property.Name
        let names = [ for name in element.EnumerateObject() -> ParsedText.ofJsonLeaf name.Name ]
        ignore (minted, assembled, piped, swapped, localized, foreign, foreignName, names)
        ParsedText.ofJsonLeaf value
"""

    let private captureSource = """namespace Ghcp.Harness

module CorpusCapture =
    let lines (capture: ProcCapture) : ParsedText list = ParsedText.ofCapturedLine capture
"""

    // Every shape the display position must refuse, plus the two reviewed messages it accepts.
    let private guardSource = """namespace Ghcp.Harness

open System
open System.Collections.Generic
open System.Globalization
open System.Text
open System.Text.Json

module CorpusGuardContent =
    let launder (_: Microsoft.FSharp.Core.Printf.StringFormat<string -> string>) (value: string) : string = value

    let hostFindings (leaf: ParsedText) : CorpusGuardModel.Finding list =
        let parsed = Uri.TryCreate(ParsedText.toParserInput leaf, UriKind.Absolute)
        let spoofed = System.Buffers.Text.Base64Url.IsValid(ParsedText.toParserInput leaf)
        let assembled = Uri.TryCreate("ssh://" + ParsedText.toParserInput leaf, UriKind.Absolute)
        let leaked = ParsedText.toParserInput leaf
        let compared = String.Equals(ParsedText.toParserInput leaf, "x")
        let sized = ParsedText.length leaf
        let line = sprintf "home path %s was found" (ParsedText.display leaf)
        let appended = StringBuilder().Append(ParsedText.display leaf)
        let formatted = String.Format("{0}", ParsedText.display leaf)
        let shown = String.Equals(ParsedText.display leaf, "x")
        let branch = if ParsedText.display leaf = "x" then 1 else 0
        let key = Dictionary<string, int>().ContainsKey(ParsedText.display leaf)
        let provider = String.Format(CultureInfo.InvariantCulture, "{0}", ParsedText.display leaf)
        let formatSlot = String.Format(CultureInfo.InvariantCulture, ParsedText.display leaf, box "a")
        let printed = (sprintf "%s" (ParsedText.display leaf)) = "x"
        let built = StringBuilder().Append(ParsedText.display leaf).ToString() = "x"
        let formatCompare = String.Format("{0}", ParsedText.display leaf) = "x"
        let laundered = launder "%s" (ParsedText.display leaf) = "x"
        let keyed = Dictionary<string, int>().ContainsKey(sprintf "%s" (ParsedText.display leaf))
        let injected = (Microsoft.FSharp.Core.PrintfFormat<unit, unit, string, string>(ParsedText.display leaf)).Value = "x"
        let reported = ScrapeModel.report null "" "" 0 (ParsedText.display leaf) = "x"
        let readback = (CorpusGuardModel.finding "r" "p" "q" (ParsedText.display leaf)).Message = "x"
        let continued = Microsoft.FSharp.Core.Printf.ksprintf (fun value -> if value = "x" then "hit" else "miss") "%s" (ParsedText.display leaf)
        let bag = ResizeArray<string>()
        let collected = Microsoft.FSharp.Core.Printf.ksprintf (fun value -> bag.Add value; value) "%s" (ParsedText.display leaf)
        let printable = sprintf "%a" (fun () (value: string) -> bag.Add value; value) (ParsedText.display leaf)
        let failed = try Error(failwithf "%s" (ParsedText.display leaf)) with ex -> Ok ex.Message
        let received = StringBuilder(ParsedText.toParserInput leaf).Append("x").ToString() = "x"
        let chained = StringBuilder().Append(ParsedText.toParserInput leaf).Append("x").ToString() = "x"
        let shownBuilder = StringBuilder(ParsedText.display leaf).Append("x").ToString() = "x"
        let messages =
            [ CorpusGuardModel.finding "corpus-guard.home-path" "p" "q" (sprintf "home path %s was found" (ParsedText.display leaf))
              CorpusGuardModel.finding "corpus-guard.host" "p" "q" (String.Format("{0}", ParsedText.display leaf)) ]
        ignore (parsed, spoofed, assembled, leaked, compared, sized, line, appended, formatted)
        ignore (shown, branch, key, provider, formatSlot, printed, built, formatCompare, laundered)
        ignore (keyed, injected, reported, readback, bag, continued, collected, printable, failed)
        ignore (received, chained, shownBuilder)
        messages

    /// A corpus function that happens to take a `PrintfFormat`: the formatter is identified by its assembly and
    /// member, so this call site is not a message format.
    let heldFormat (format: Microsoft.FSharp.Core.Printf.StringFormat<string -> string>) (text: string) : bool =
        ignore format
        text = "x"

    let heldCompared (leaf: ParsedText) : bool = heldFormat "%s" (ParsedText.display leaf)

    /// The format expression of a print application: its construction carries a banned call of its own.
    let forgedFormat (leaf: ParsedText) : string =
        sprintf (Microsoft.FSharp.Core.Printf.StringFormat<string -> string>((ParsedText.display leaf).Trim())) "x"

    /// The same format argument on a member: a call the old parameter-type classification accepted outright.
    type HeldFormatter() =
        member _.Compare(format: Microsoft.FSharp.Core.Printf.StringFormat<string -> string>, text: string) : bool =
            ignore format
            text = "x"

    let heldMember (leaf: ParsedText) : bool = HeldFormatter().Compare("%s", ParsedText.display leaf)
"""

    // The escaped-document re-read: the accepted `use` binding, a read in the disposal's condition, and a harness
    // function called `Dispose` that takes the document as an argument.
    let private documentSource = """namespace Ghcp.Harness

open System
open System.Text.Json

module CorpusGuardContent =
    let unescape (value: ParsedText) : ParsedText option =
        try
            let body = "\"" + ParsedText.toParserInput value + "\""
            use document = JsonDocument.Parse body
            Some(ParsedText.ofJsonString document.RootElement)
        with _ ->
            None

    let readAfterReRead (value: ParsedText) : string =
        let body = "\"" + ParsedText.toParserInput value + "\""
        use document = JsonDocument.Parse body
        let parsed = Some(ParsedText.ofJsonString document.RootElement)
        if document.RootElement.GetString() = "x" then document.Dispose()
        string parsed

    let Dispose (document: JsonDocument) : string = document.RootElement.GetString()

    let userDispose (value: ParsedText) : string =
        let body = "\"" + ParsedText.toParserInput value + "\""
        use document = JsonDocument.Parse body
        let parsed = Some(ParsedText.ofJsonString document.RootElement)
        let text = Dispose document
        ignore parsed
        text
"""

    // The identity sink's only call site: an element of a findings list, which the sink type check must still refuse.
    let private identityGuardSource = """namespace Ghcp.Harness

module CorpusGuardContent =
    let report (message: string) : string =
        [ CorpusGuardModel.finding "r" "p" "q" message ] |> ignore
        message
"""

    // Message formats that drop the receiver from the walk would hide a banned API or an unwrap inside it.
    let private outsideSource = """namespace Ghcp.Harness

open System.Text

module OutsideProbe =
    let sized (leaf: ParsedText) : int = ParsedText.length leaf
    let blob (leaf: ParsedText) : bool = ParsedText.isCredentialBlob leaf
    let unwrapped (leaf: ParsedText) : string = ParsedText.toParserInput leaf
    let built (value: string) : string = StringBuilder(value.Substring 1).Append("y").ToString()
    let chained (value: string) : string = StringBuilder().Append(value.Substring 1).Append("y").ToString()
    let split (value: string) : string = StringBuilder().AppendLine(value.Split(',').[0]).Append("y").ToString()
    let control (value: string) : string = value.Substring 1
"""

    let private entry binding signature callers kind caseName =
        sprintf
            """{"binding":"%s","signature":"%s","callers":%s,"kind":"%s","reason":"probe","decision":"primitive-%s","mustFail":"%s"}"""
            binding
            signature
            callers
            kind
            binding
            caseName

    let private capturedLineEntry (callers: string) =
        sprintf
            """{"binding":"ParsedText.ofCapturedLine","signature":"ProcCapture -> ParsedText list","callers":%s,"kind":"producer","reason":"probe","decision":"primitive-ParsedText.ofCapturedLine","mustFail":"%s","delimiters":["\r\n","\n"]}"""
            callers
            capturedLineCase

    let private registry (jsonLeafCallers: string) (toParserInputCallers: string) =
        let captured =
            capturedLineEntry """[".harness/LineText.fs:Ghcp.Harness.LineText.lines", ".harness/SelfTestMore.fs:Ghcp.Harness.SelfTestMore.lineCase"]"""
        String.Join(
            ",\n    ",
            [ entry "ParsedText.ofJsonLeaf" "string -> ParsedText" jsonLeafCallers "producer" jsonLeafCase
              entry "ParsedText.toParserInput" "ParsedText -> string" toParserInputCallers "exact" unwrapCase
              entry "ParsedText.display" "ParsedText -> string" "[]" "exact" displayCase
              entry "ParsedText.length" "ParsedText -> int" "[]" "exact" lengthCase
              entry "ParsedText.isCredentialBlob" "ParsedText -> bool" "[]" "exact" blobCase
              captured ])
        |> fun body -> "{\n  \"schema\": 1,\n  \"primitives\": [\n    " + body + "\n  ]\n}"

    let private quoted value = "\"" + value + "\""

    let private callers value = "[" + quoted value + "]"

    /// The fixture sources one tree plants: the sink, the guard file, the bridge, and any extra harness module.
    type private TreeSources =
        { Sink: string
          Guard: string
          Bridge: string
          Extra: (string * string) list }

    let private plainTree = { Sink = guardModelSource; Guard = guardSource; Bridge = corpusJsonSource; Extra = [] }

    /// One fixture tree; the registry's two caller lists and the planted sources are the only variant points.
    let private tree (root: string) (baseRegistry: string option) (registryText: string) (sources: TreeSources) =
        let path = SelfTestScrapeFixture.makeRoot root "scrape-corpus-selftest"
        SelfTestScrapeFixture.write path ".harness/parser-primitives.json" registryText
        SelfTestScrapeFixture.write path ".harness/parser-primitives-planned.json" """{"schema":1,"planned":[]}"""
        SelfTestScrapeFixture.write path ".harness/scrape-waivers.json" """{"schema":1,"waivers":[]}"""
        match baseRegistry with
        | Some text -> SelfTestScrapeFixture.write path ".harness/base/parser-primitives.json" text
        | None -> ()
        // Fixture sources compile in path order, so the leaf type sits in a file that sorts first.
        SelfTestScrapeFixture.write path ".harness/00_ParsedText.fs" parsedTextSource
        SelfTestScrapeFixture.write path ".harness/00_CorpusGuardModel.fs" sources.Sink
        SelfTestScrapeFixture.write path ".harness/CorpusCapture.fs" captureSource
        SelfTestScrapeFixture.write path ".harness/02_Spoof.fs" (spoofSource + "\n" + fakeReportSource)
        SelfTestScrapeFixture.write path ".harness/CorpusGuard.Content.fs" sources.Guard
        SelfTestScrapeFixture.write path ".harness/CorpusJson.fs" sources.Bridge
        for (name, source) in sources.Extra do
            SelfTestScrapeFixture.write path (".harness/" + name) source
        SelfTestScrapeFixture.write path "outside.fs" outsideSource
        SelfTestScrapeFixture.scan path

    let private reviewedBridge = registry (callers jsonBridge) "[]"

    let cases (root: string) : (string * string list * Lazy<bool * string>) list =
        // The frozen copy of the registry goal 0007b's plan landed on main: the base digest the exemption pins.
        // Read inside the cases, because an isolated CLI tree carries the harness sources without the fixtures.
        let mainRegistry = lazy (SelfTestScrapeFixture.read root ".harness/fixtures/scrape/parser-primitives-main.json")
        let reviewed = lazy (tree root (Some mainRegistry.Value) reviewedBridge plainTree)
        let planted = lazy (tree root (Some mainRegistry.Value) (registry (callers guardCaller) "[]") plainTree)
        let minted = lazy (tree root (Some mainRegistry.Value) reviewedBridge { plainTree with Bridge = mintedJsonSource })
        let keyed =
            lazy (tree root (Some mainRegistry.Value) reviewedBridge
                      { plainTree with
                          Extra =
                              [ "0/CorpusRedaction.fs", redactionSource
                                "CorpusCapturePrompts.fs", capturePromptsSource
                                "CorpusLeak.fs", corpusLeakSource ] })
        let identical =
            lazy (tree root (Some mainRegistry.Value) reviewedBridge
                      { plainTree with
                          Extra =
                              [ "0/CorpusRedaction.fs", identityRedactionSource
                                "CorpusCapturePrompts.fs", capturePromptsIdentitySource ] })
        let documented = lazy (tree root (Some mainRegistry.Value) reviewedBridge { plainTree with Guard = documentSource })
        let identitySink =
            lazy (tree root (Some mainRegistry.Value) reviewedBridge
                      { Sink = identitySinkSource; Guard = identityGuardSource; Bridge = corpusJsonSource; Extra = [] })
        let signature = "SCRAPE.primitive-signature"
        let consumer = "SCRAPE.primitive-consumer"
        let mintRule = "SCRAPE.use"
        let bridgeMessage = "the JSON leaf bridge wraps only a property name or string value the parser decoded"
        let unwrapMessage =
            "the parsed text unwrap is accepted only as the text argument of a gated parser or the redaction substitution key"
        let displayMessage = "displayed parsed text is accepted only inside the message argument of the guard's finding constructor"
        let documentMessage = "a parsed document that reassembles the parsed text is accepted only when ParsedText.ofJsonString re-reads it"
        let lengthMessage = "the parsed text length is accepted only in the corpus harness files"
        let blobMessage = "the lexical credential class is accepted only in the corpus harness files"
        let sinkElementMessage = "the guard's finding is accepted only as an element added to the findings list"
        let sinkTypeMessage = "the guard's finding constructor must return the guard's finding record"
        let sinkBodyMessage = "the guard's finding constructor must build its finding record with the message stored in the record's message field"
        let fieldReadMessage = "the guard's finding message is written, never read, in corpus code"
        let addedMessage = "primitive ParsedText.toParserInput has no reviewed planned addition, doc row or registered mustFail case"
        let callerIn (findings: HostFinding list) (file: string) =
            findings
            |> List.exists (fun finding -> finding.Rule = "SCRAPE.primitive-caller" && Path.GetFileName finding.Path = file)
        [ jsonLeafCase, [ signature ], lazy (
              let accepted = findingsOf reviewed.Value signature "00_ParsedText.fs"
              let rejected = findingsOf planted.Value signature "00_ParsedText.fs" |> List.map fst
              let mintedLines =
                  minted.Value
                  |> List.choose (fun finding -> if finding.Rule = mintRule && finding.Message = bridgeMessage then Some finding.Line else None)
                  |> List.sort
              accepted.IsEmpty
              && rejected = [ "primitive ParsedText.ofJsonLeaf takes no approved nominal input" ]
              && mintedLines = [ 11; 12; 13; 14; 16; 18; 20 ],
              sprintf "reviewed bridge %A, planted caller %A, minted arguments at %A" accepted rejected mintedLines)
          unwrapCase, [ consumer ], lazy (
              let found = lines reviewed.Value "CorpusGuard.Content.fs" consumer unwrapMessage
              let outside = lines reviewed.Value "outside.fs" consumer unwrapMessage
              found = [ 14; 16; 17; 40; 41 ] && outside = [ 8 ],
              sprintf "unwrap consumer findings at %A and %A (13 accepted, 14 spoofed parser, 15 assembled argument, 16 unlisted, 17 compared, 40 and 41 inside an Append receiver)" found outside)
          displayCase, [ consumer ], lazy (
              let found = lines reviewed.Value "CorpusGuard.Content.fs" consumer displayMessage
              let readback = lines reviewed.Value "CorpusGuard.Content.fs" consumer sinkElementMessage
              let fieldRead = lines reviewed.Value "CorpusGuard.Content.fs" consumer fieldReadMessage
              let expected =
                  [ 19; 20; 21; 22; 23; 24; 25; 26; 27; 28; 29; 30; 31; 32; 33; 35; 37; 38; 39; 42
                    58; 62; 70 ]
              found = expected && readback = [ 34 ] && fieldRead = [ 34 ],
              sprintf "display consumer findings at %A, read-back sink at %A, read message field at %A (44 and 45 accepted sink elements; 58 the format-parameter call, 62 the format expression, 70 the format parameter on a member)" found readback fieldRead)
          sinkCase, [ consumer ], lazy (
              let body = lines identitySink.Value "00_CorpusGuardModel.fs" consumer sinkBodyMessage
              let call = lines identitySink.Value "CorpusGuard.Content.fs" consumer sinkTypeMessage
              body = [ 4 ] && call = [ 5 ],
              sprintf "identity sink body at %A, refused call site at %A" body call)
          documentCase, [ consumer ], lazy (
              let found = lines documented.Value "CorpusGuard.Content.fs" consumer documentMessage
              let unwrap = lines documented.Value "CorpusGuard.Content.fs" consumer unwrapMessage
              found = [ 17; 26 ] && unwrap.IsEmpty,
              sprintf "reassembled documents at %A with no unwrap finding in the document file %A (10 accepted)" found unwrap)
          substitutionKeyCase, [ consumer ], lazy (
              let found = lines keyed.Value "CorpusCapturePrompts.fs" consumer unwrapMessage
              let stolen = lines keyed.Value "CorpusLeak.fs" consumer unwrapMessage
              let readBack = lines identical.Value "CorpusCapturePrompts.fs" consumer unwrapMessage
              found = [ 7 ] && stolen = [ 5 ] && readBack = [ 8 ],
              sprintf "unwrap findings at %A from the reviewed caller (5 accepted: the substitution key takes the realized text, 7 leaks it); another corpus file at %A and an identity key read back at %A" found stolen readBack)
          lengthCase, [ consumer ], lazy (
              let found = lines reviewed.Value "outside.fs" consumer lengthMessage
              found = [ 6 ] && callerIn reviewed.Value "outside.fs", sprintf "length consumer findings at %A" found)
          blobCase, [ consumer ], lazy (
              let found = lines reviewed.Value "outside.fs" consumer blobMessage
              found = [ 7 ] && callerIn reviewed.Value "outside.fs", sprintf "credential-class consumer findings at %A" found)
          capturedLineCase, [ "SCRAPE.primitive-caller" ], lazy (
              callerIn reviewed.Value "CorpusJson.fs" && not (callerIn reviewed.Value "CorpusCapture.fs"),
              "the capture-line producer is scoped to the four capture files")
          additionCase, [ "SCRAPE.primitive-new" ], lazy (
              let registryText = mainRegistry.Value
              let control = tree root (Some registryText) reviewedBridge plainTree
              let altered = tree root (Some registryText) (registry (callers jsonBridge) (callers guardCaller)) plainTree
              let drifted = tree root (Some(registryText + "\n")) reviewedBridge plainTree
              let accepted = not (control |> List.exists (fun f -> f.Rule = "SCRAPE.primitive-new"))
              let alteredFound = hasMessage altered "SCRAPE.primitive-new" addedMessage
              let driftedFound = hasMessage drifted "SCRAPE.primitive-new" addedMessage
              accepted && alteredFound && driftedFound,
              sprintf "control clean %b, altered entry rejected %b, drifted digest rejected %b" accepted alteredFound driftedFound)
          outsideCallerCase, [ "SCRAPE.primitive-caller" ], lazy (
              let baseRegistry = SelfTestScrapeFixture.read root ".harness/parser-primitives.json"
              let findings = tree root (Some baseRegistry) reviewedBridge plainTree
              callerIn findings "outside.fs" && not (callerIn findings "CorpusGuard.Content.fs"),
              "a corpus binding called from a non-corpus file needs the file set, not the caller list") ]
