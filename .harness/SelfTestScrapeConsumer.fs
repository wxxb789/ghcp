namespace Ghcp.Harness

/// Must-fail cases for the four parsed-text bindings goal 0007b's corpus harness consumes: the JSON leaf bridge,
/// the one parser unwrap, the displayed text of a guard message and the character count, plus the capture-line
/// producer's file scope and the production exemption path. Each case plants the reviewed form next to an
/// unreviewed one, so removing or widening a gate makes the case fail.
module SelfTestScrapeConsumer =

    open System
    open System.IO

    let jsonLeafCase = "scrape.primitive-corpus-of-json-leaf"
    let unwrapCase = "scrape.primitive-corpus-to-parser-input"
    let displayCase = "scrape.primitive-corpus-display"
    let lengthCase = "scrape.primitive-corpus-length"
    let capturedLineCase = "scrape.primitive-corpus-captured-line"
    let additionCase = "scrape.primitive-corpus-addition"
    let outsideCallerCase = "scrape.primitive-corpus-outside-caller"

    let caseNames =
        [ jsonLeafCase; unwrapCase; displayCase; lengthCase; capturedLineCase; additionCase; outsideCallerCase ]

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
    static member ofCapturedLine (capture: ProcCapture) : ParsedText list = [ ParsedText capture.Stdout ]
    static member ofJsonString (element: JsonElement) : ParsedText = ParsedText (element.GetString())
"""

    // The corpus guard's finding constructor: the only message sink the analyzer accepts.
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

    // Harness modules that take a framework namespace or module name: identity alone must not launder.
    let private spoofSource = """namespace System.Buffers.Text

module Base64Url =
    let IsValid (value: string) : string = value
"""

    let private fakeReportSource = """namespace Ghcp.Harness

module ScrapeModel =
    let report (findings: obj) (rule: string) (path: string) (line: int) (message: string) : string = message
"""

    let private corpusJsonSource = """namespace Ghcp.Harness

open System.Text.Json

module CorpusJson =
    let parseElement (element: JsonElement) : ParsedText =
        ParsedText.ofJsonLeaf (element.GetString() |> Option.ofObj |> Option.defaultValue "")

    let lines (capture: ProcCapture) : ParsedText list = ParsedText.ofCapturedLine capture
"""

    let private mintedJsonSource = """namespace Ghcp.Harness

open System.Text.Json

module CorpusJson =
    let parseElement (element: JsonElement) : ParsedText =
        let value = element.GetString() |> Option.ofObj |> Option.defaultValue ""
        let minted = ParsedText.ofJsonLeaf "minted literal"
        let assembled = ParsedText.ofJsonLeaf ("prefix-" + value)
        ignore minted
        ignore assembled
        ParsedText.ofJsonLeaf value
"""

    let private captureSource = """namespace Ghcp.Harness

module CorpusCapture =
    let lines (capture: ProcCapture) : ParsedText list = ParsedText.ofCapturedLine capture
"""

    let private guardSource = """namespace Ghcp.Harness

open System
open System.Collections.Generic
open System.Text
open System.Text.Json

module CorpusGuardContent =
    let launder (_: Microsoft.FSharp.Core.Printf.StringFormat<string -> string>) (value: string) : string = value

    let hostFindings (leaf: ParsedText) : obj =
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
        let message =
            CorpusGuardModel.finding "corpus-guard.home-path" "p" "q" (sprintf "home path %s was found" (ParsedText.display leaf))
        let printed = (sprintf "%s" (ParsedText.display leaf)) = "x"
        let built = StringBuilder().Append(ParsedText.display leaf).ToString() = "x"
        let formatCompare = String.Format("{0}", ParsedText.display leaf) = "x"
        let laundered = launder "%s" (ParsedText.display leaf) = "x"
        let keyed = Dictionary<string, int>().ContainsKey(sprintf "%s" (ParsedText.display leaf))
        let injected = (Microsoft.FSharp.Core.PrintfFormat<unit, unit, string, string>(ParsedText.display leaf)).Value = "x"
        let reported = ScrapeModel.report null "" "" 0 (ParsedText.display leaf) = "x"
        let unescape (value: ParsedText) : ParsedText option =
            try
                let body = "\"" + ParsedText.toParserInput value + "\""
                use document = JsonDocument.Parse body
                Some(ParsedText.ofJsonString document.RootElement)
            with _ ->
                None
        let reassemble (value: ParsedText) : string =
            let body = "\"" + ParsedText.toParserInput value + "\""
            use document = JsonDocument.Parse body
            document.RootElement.GetString()
        ignore (parsed, spoofed, assembled, leaked, compared, sized, line, appended, formatted)
        ignore (shown, branch, key, message, printed, built, formatCompare, laundered)
        ignore (keyed, injected, reported, unescape, reassemble)
        box null
"""

    let private outsideSource = """namespace Ghcp.Harness

module OutsideProbe =
    let sized (leaf: ParsedText) : int = ParsedText.length leaf
    let unwrapped (leaf: ParsedText) : string = ParsedText.toParserInput leaf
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
              captured ])
        |> fun body -> "{\n  \"schema\": 1,\n  \"primitives\": [\n    " + body + "\n  ]\n}"

    let private quoted value = "\"" + value + "\""

    let private callers value = "[" + quoted value + "]"

    /// One fixture tree; the registry's two caller lists and the bridge body are the only variant points.
    let private tree (root: string) (baseRegistry: string option) (registryText: string) (bridgeSource: string) =
        let path = SelfTestScrapeFixture.makeRoot root "scrape-corpus-selftest"
        SelfTestScrapeFixture.write path ".harness/parser-primitives.json" registryText
        SelfTestScrapeFixture.write path ".harness/parser-primitives-planned.json" """{"schema":1,"planned":[]}"""
        SelfTestScrapeFixture.write path ".harness/scrape-waivers.json" """{"schema":1,"waivers":[]}"""
        match baseRegistry with
        | Some text -> SelfTestScrapeFixture.write path ".harness/base/parser-primitives.json" text
        | None -> ()
        // Fixture sources compile in path order, so the leaf type sits in a file that sorts first.
        SelfTestScrapeFixture.write path ".harness/00_ParsedText.fs" parsedTextSource
        SelfTestScrapeFixture.write path ".harness/CorpusCapture.fs" captureSource
        SelfTestScrapeFixture.write path ".harness/02_Spoof.fs" (spoofSource + "\n" + fakeReportSource)
        SelfTestScrapeFixture.write path ".harness/00_CorpusGuardModel.fs" guardModelSource
        SelfTestScrapeFixture.write path ".harness/CorpusGuard.Content.fs" guardSource
        SelfTestScrapeFixture.write path ".harness/CorpusJson.fs" bridgeSource
        SelfTestScrapeFixture.write path "outside.fs" outsideSource
        SelfTestScrapeFixture.scan path

    let cases (root: string) : (string * string list * Lazy<bool * string>) list =
        // The frozen copy of the registry goal 0007b's plan landed on main: the base digest the exemption pins.
        // Read inside the cases, because an isolated CLI tree carries the harness sources without the fixtures.
        let mainRegistry = lazy (SelfTestScrapeFixture.read root ".harness/fixtures/scrape/parser-primitives-main.json")
        let reviewed = lazy (tree root (Some mainRegistry.Value) (registry (callers jsonBridge) "[]") corpusJsonSource)
        let planted = lazy (tree root (Some mainRegistry.Value) (registry (callers guardCaller) "[]") corpusJsonSource)
        let minted = lazy (tree root (Some mainRegistry.Value) (registry (callers jsonBridge) "[]") mintedJsonSource)
        let signature = "SCRAPE.primitive-signature"
        let consumer = "SCRAPE.primitive-consumer"
        let mintRule = "SCRAPE.use"
        let bridgeMessage = "the JSON leaf bridge wraps only a property name or string value the parser decoded"
        let unwrapMessage = "the parsed text unwrap is accepted only as the text argument of a gated parser"
        let displayMessage = "displayed parsed text is accepted only as the message argument of the guard's finding constructor"
        let documentMessage = "a parsed document that reassembles the parsed text is accepted only when ParsedText.ofJsonString re-reads it"
        let lengthMessage = "the parsed text length is accepted only in the corpus harness files"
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
              && mintedLines = [ 8; 9 ],
              sprintf "reviewed bridge %A, planted caller %A, minted arguments at %A" accepted rejected mintedLines)
          unwrapCase, [ consumer ], lazy (
              let found = lines reviewed.Value "CorpusGuard.Content.fs" consumer unwrapMessage
              found = [ 13; 15; 16 ],
              sprintf "unwrap consumer findings at %A (11 accepted, 12 direct parser call, 13 spoofed parser, 14 assembled argument, 15 unlisted, 16 compared)" found)
          displayCase, [ consumer ], lazy (
              let found = lines reviewed.Value "CorpusGuard.Content.fs" consumer displayMessage
              let documents = lines reviewed.Value "CorpusGuard.Content.fs" consumer documentMessage
              found = [ 18; 19; 20; 21; 22; 23; 26; 27; 28; 29; 30; 31; 32 ] && documents = [ 42 ],
              sprintf "display consumer findings at %A, reassembled documents at %A (25 accepted sink, 36 escaped-leaf re-read accepted)" found documents)
          lengthCase, [ consumer ], lazy (
              let found = lines reviewed.Value "outside.fs" consumer lengthMessage
              found = [ 4 ] && callerIn reviewed.Value "outside.fs", sprintf "length consumer findings at %A" found)
          capturedLineCase, [ "SCRAPE.primitive-caller" ], lazy (
              callerIn reviewed.Value "CorpusJson.fs" && not (callerIn reviewed.Value "CorpusCapture.fs"),
              "the capture-line producer is scoped to the four capture files")
          additionCase, [ "SCRAPE.primitive-new" ], lazy (
              let registryText = mainRegistry.Value
              let control = tree root (Some registryText) (registry (callers jsonBridge) "[]") corpusJsonSource
              let altered = tree root (Some registryText) (registry (callers jsonBridge) (callers guardCaller)) corpusJsonSource
              let drifted = tree root (Some(registryText + "\n")) (registry (callers jsonBridge) "[]") corpusJsonSource
              let accepted = not (control |> List.exists (fun f -> f.Rule = "SCRAPE.primitive-new"))
              let alteredFound = hasMessage altered "SCRAPE.primitive-new" addedMessage
              let driftedFound = hasMessage drifted "SCRAPE.primitive-new" addedMessage
              accepted && alteredFound && driftedFound,
              sprintf "control clean %b, altered entry rejected %b, drifted digest rejected %b" accepted alteredFound driftedFound)
          outsideCallerCase, [ "SCRAPE.primitive-caller" ], lazy (
              let baseRegistry = SelfTestScrapeFixture.read root ".harness/parser-primitives.json"
              let findings = tree root (Some baseRegistry) (registry (callers jsonBridge) "[]") corpusJsonSource
              callerIn findings "outside.fs" && not (callerIn findings "CorpusGuard.Content.fs"),
              "a corpus binding called from a non-corpus file needs the file set, not the caller list") ]
