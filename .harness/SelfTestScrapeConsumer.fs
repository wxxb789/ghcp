namespace Ghcp.Harness

/// Must-fail cases for the four parsed-text bindings goal 0007b's corpus harness consumes: the JSON leaf bridge,
/// the one parser unwrap, the displayed text of a message and the character count. Each case plants the reviewed
/// consumer form next to an unreviewed one, so removing or widening a gate makes the case fail.
module SelfTestScrapeConsumer =

    open System
    open System.IO

    let jsonLeafCase = "scrape.primitive-corpus-of-json-leaf"
    let unwrapCase = "scrape.primitive-corpus-to-parser-input"
    let displayCase = "scrape.primitive-corpus-display"
    let lengthCase = "scrape.primitive-corpus-length"

    let caseNames = [ jsonLeafCase; unwrapCase; displayCase; lengthCase ]

    let private makeRoot (root: string) : string =
        let path = Path.Combine(root, ".harness", "fixtures", "scrape-corpus-selftest-" + Guid.NewGuid().ToString("N"))
        Directory.CreateDirectory path |> ignore
        path

    let private write (root: string) (relative: string) (content: string) : unit =
        let path = Path.Combine(root, relative)
        let directory = Path.GetDirectoryName path
        if not (String.IsNullOrEmpty directory) then Directory.CreateDirectory directory |> ignore
        File.WriteAllText(path, content)

    let private scan (path: string) : HostFinding list =
        try
            AnalyzerHost.scan path "scrape-guard"
        finally
            if Directory.Exists path then Directory.Delete(path, true)

    let private findingsOf (findings: HostFinding list) (rule: string) (file: string) =
        findings
        |> List.choose (fun finding ->
            if finding.Rule = rule && Path.GetFileName finding.Path = file then Some(finding.Message, finding.Line) else None)

    let private lines (findings: HostFinding list) (rule: string) (message: string) =
        findings
        |> List.choose (fun finding -> if finding.Rule = rule && finding.Message = message then Some(finding.Line) else None)
        |> List.sort

    // The corpus guard's own file: one gated parser call in the reviewed form and the unreviewed ones next to it.
    let private corpusLeafSource = """namespace Ghcp.Harness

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
"""

    let private corpusJsonSource = """namespace Ghcp.Harness

module CorpusJson =
    let parseElement (value: string) : ParsedText = ParsedText.ofJsonLeaf value
"""

    let private corpusGuardSource = """namespace Ghcp.Harness

open System
open System.Collections.Generic
open System.Text

module CorpusGuardContent =
    let hostFindings (leaf: ParsedText) : obj =
        let parsed = Uri.TryCreate(ParsedText.toParserInput leaf, UriKind.Absolute)
        let spanned = System.Buffers.Text.Base64Url.IsValid(ParsedText.toParserInput leaf)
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
        ignore line
        ignore sized
        box (parsed, spanned, assembled, leaked, compared, appended, formatted, shown, branch, key)
"""

    let private outsideSource = """namespace Ghcp.Harness

module OutsideLength =
    let sized (leaf: ParsedText) : int = ParsedText.length leaf
"""

    let private jsonBridge = ".harness/CorpusJson.fs:Ghcp.Harness.CorpusJson.parseElement"

    let private registry (jsonLeafCallers: string) =
        sprintf
            """{
  "schema": 1,
  "primitives": [
    {"binding":"ParsedText.ofJsonLeaf","signature":"string -> ParsedText","callers":[%s],"kind":"producer","reason":"probe","decision":"primitive-ParsedText.ofJsonLeaf","mustFail":"scrape.primitive-corpus-of-json-leaf"},
    {"binding":"ParsedText.toParserInput","signature":"ParsedText -> string","callers":[".harness/CorpusGuard.Content.fs:Ghcp.Harness.CorpusGuardContent.hostFindings"],"kind":"exact","reason":"probe","decision":"primitive-ParsedText.toParserInput","mustFail":"scrape.primitive-corpus-to-parser-input"},
    {"binding":"ParsedText.display","signature":"ParsedText -> string","callers":[".harness/CorpusGuard.Content.fs:Ghcp.Harness.CorpusGuardContent.hostFindings"],"kind":"exact","reason":"probe","decision":"primitive-ParsedText.display","mustFail":"scrape.primitive-corpus-display"},
    {"binding":"ParsedText.length","signature":"ParsedText -> int","callers":[],"kind":"exact","reason":"probe","decision":"primitive-ParsedText.length","mustFail":"scrape.primitive-corpus-length"}
  ]
}"""
            jsonLeafCallers

    /// One fixture tree; the JSON leaf bridge's declared caller is the only thing the two variants change.
    let private tree root (jsonLeafCallers: string) =
        let path = makeRoot root
        let quoted value = "\"" + value + "\""
        write path ".harness/parser-primitives.json" (registry (quoted jsonLeafCallers))
        write path ".harness/parser-primitives-planned.json" """{"schema":1,"planned":[]}"""
        write path ".harness/scrape-waivers.json" """{"schema":1,"waivers":[]}"""
        // Fixture sources compile in path order, so the leaf type sits in a file that sorts first.
        write path ".harness/00_ParsedText.fs" corpusLeafSource
        write path ".harness/CorpusJson.fs" corpusJsonSource
        write path ".harness/CorpusGuard.Content.fs" corpusGuardSource
        write path "outside.fs" outsideSource
        scan path

    let cases (root: string) : (string * string list * Lazy<bool * string>) list =
        let reviewed = lazy (tree root jsonBridge)
        let planted =
            lazy (
                let findings = tree root ".harness/CorpusGuard.Content.fs:Ghcp.Harness.CorpusGuardContent.hostFindings"
                findingsOf findings "SCRAPE.primitive-signature" "00_ParsedText.fs")
        let signature = "SCRAPE.primitive-signature"
        let consumer = "SCRAPE.primitive-consumer"
        [ jsonLeafCase, [ signature ], lazy (
              let accepted = findingsOf reviewed.Value signature "00_ParsedText.fs"
              let rejected = planted.Value |> List.map fst
              accepted.IsEmpty && rejected = [ "primitive ParsedText.ofJsonLeaf takes no approved nominal input" ],
              sprintf "reviewed bridge %A, planted caller %A" accepted rejected)
          unwrapCase, [ consumer ], lazy (
              let message = "the parsed text unwrap is accepted only as the text argument of a gated parser"
              let found = lines reviewed.Value consumer message
              found = [ 12; 13 ], sprintf "unwrap consumer findings at %A" found)
          displayCase, [ consumer ], lazy (
              let message = "displayed parsed text is accepted only as a message-formatting argument"
              let found = lines reviewed.Value consumer message
              found = [ 18; 19; 20 ], sprintf "display consumer findings at %A" found)
          lengthCase, [ consumer ], lazy (
              let message = "the parsed text length is accepted only in the corpus harness files"
              let found = lines reviewed.Value consumer message
              let caller =
                  reviewed.Value
                  |> List.exists (fun finding -> finding.Rule = "SCRAPE.primitive-caller" && Path.GetFileName finding.Path = "outside.fs")
              found = [ 4 ] && caller,
              sprintf "length consumer findings at %A" found) ]
