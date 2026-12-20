namespace Ghcp.Harness

module SelfTestScrape =

    open System
    open System.IO

    let private makeRoot (root: string) : string =
        let path =
            Path.Combine(root, ".harness", "fixtures", "scrape-selftest-" + Guid.NewGuid().ToString("N"))

        Directory.CreateDirectory path |> ignore
        path

    let private write (root: string) (relative: string) (content: string) : unit =
        let path = Path.Combine(root, relative)
        let directory = Path.GetDirectoryName path
        if not (String.IsNullOrEmpty directory) then Directory.CreateDirectory directory |> ignore
        File.WriteAllText(path, content)

    let private emptyConfigs (root: string) : unit =
        write root ".harness/parser-primitives.json" """{"schema":1,"primitives":[]}"""
        write root ".harness/parser-primitives-planned.json" """{"schema":1,"planned":[]}"""
        write root ".harness/scrape-waivers.json" """{"schema":1,"waivers":[]}"""

    let private scan (path: string) : HostFinding list =
        try
            AnalyzerHost.scan path "scrape-guard"
        finally
            if Directory.Exists path then
                Directory.Delete(path, true)

    let private anyRule (findings: HostFinding list) (rule: string) : bool =
        findings |> List.exists (fun finding -> String.Equals(finding.Rule, rule, StringComparison.Ordinal))

    let private anyRuleFile (findings: HostFinding list) (file: string) (rule: string) : bool =
        findings
        |> List.exists (fun finding ->
            String.Equals(finding.Rule, rule, StringComparison.Ordinal)
            && String.Equals(Path.GetFileName finding.Path, file, StringComparison.Ordinal))

    let private mintCase = "scrape.parsedtext-mint"
    let private listCase = "scrape.list-format"
    let private gitZCaseName = "scrape.git-z-records"
    let primitiveCaseNames = [ mintCase; listCase; gitZCaseName ]

    let private cleanCheck findings =
        not (anyRule findings "SCAN.host" || anyRule findings "SCAN.compilation-error" || anyRule findings "SCRAPE.unchecked-file")

    let private useCases (root: string) : (string * bool * string) list =
        let path = makeRoot root
        emptyConfigs path
        let files =
            [ "regex_ctor.fs", """namespace ScrapeUse
open System.Text.RegularExpressions
module RegexCtor =
    let make () = Regex("x")
"""
              "regex_abbrev.fs", """namespace ScrapeUse
open System.Text.RegularExpressions
type Rx = Regex
module RegexAbbrev =
    let make () = Rx("x")
"""
              "string_contains.fs", """namespace ScrapeUse
module StringContains =
    let f (value: string) = value.Contains("x")
"""
              "string_index.fs", """namespace ScrapeUse
module StringIndex =
    let f (value: string) = value.IndexOf('x')
"""
              "string_char_index.fs", """namespace ScrapeUse
module StringCharIndex =
    let f (value: string) = value.[0]
"""
              "string_slice.fs", """namespace ScrapeUse
module StringSlice =
    let f (value: string) = value.[1..3]
"""
              "for_char.fs", """namespace ScrapeUse
module ForChar =
    let f (value: string) = for item in value do ignore item
"""
              "seq_filter_char.fs", """namespace ScrapeUse
module SeqFilterChar =
    let f (value: string) = value |> Seq.filter (fun item -> item = 'a') |> Seq.length
"""
              "tochararray.fs", """namespace ScrapeUse
module ToCharArray =
    let f (value: string) = value.ToCharArray()
"""
              "string_module_exists.fs", """namespace ScrapeUse
module StringModuleExists =
    let f (value: string) = String.exists (fun item -> item = 'a') value
"""
              "read_all_lines.fs", """namespace ScrapeUse
open System.IO
module ReadAllLines =
    let f () = File.ReadAllLines("x")
"""
              "sscanf.fs", """namespace ScrapeUse
module Printf =
    let sscanf (value: string) = value
module Sscanf =
    let f (value: string) = Printf.sscanf value
"""
              "span_endswith.fs", """namespace ScrapeUse
module SpanEndsWith =
    let f (value: string) =
        System.MemoryExtensions.EndsWith(System.MemoryExtensions.AsSpan(value), System.MemoryExtensions.AsSpan("a"))
"""
              "span_char_index.fs", """namespace ScrapeUse
module SpanCharIndex =
    let f (value: System.ReadOnlySpan<char>) = value.[0]
"""
              "reader_override.fs", """namespace ScrapeUse
module ReaderOverride =
    let f (value: System.IO.StringReader) = value.ReadLine()
"""
              "bytes_indexof.fs", """namespace ScrapeUse
module BytesIndexOf =
    let f (value: byte[]) (item: byte) = System.Array.IndexOf(value, item)
"""
              "bytes_source.fs", """namespace ScrapeUse
module BytesSource =
    let f path =
        let bytes = System.IO.File.ReadAllBytes path
        System.Array.IndexOf(bytes, 0uy)
"""
              "bytes_parser.fs", """namespace ScrapeUse
module BytesParser =
    let f path = System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes path)
"""
              "type_gettype.fs", """namespace ScrapeUse
module TypeGetType =
    let f (value: string) = System.Type.GetType(value)
"""
              "wrapper_function.fs", """namespace ScrapeUse
module WrapperFunction =
    let inner (value: string) = value.Contains("x")
    let wrap (value: string) = inner value
"""
              "tolower.fs", """namespace ScrapeUse
module ToLower =
    let f (value: string) = value.ToLowerInvariant()
"""
            ]

        for name, content in files do
            write path name content

        let findings = scan path

        let cases =
            [ "regex-ctor", "regex_ctor.fs"
              "regex-abbrev", "regex_abbrev.fs"
              "string-contains", "string_contains.fs"
              "string-index", "string_index.fs"
              "string-char-index", "string_char_index.fs"
              "string-slice", "string_slice.fs"
              "for-char", "for_char.fs"
              "seq-filter-char", "seq_filter_char.fs"
              "tochararray", "tochararray.fs"
              "string-module-exists", "string_module_exists.fs"
              "read-all-lines", "read_all_lines.fs"
              "sscanf", "sscanf.fs"
              "span-endswith", "span_endswith.fs"
              "span-char-index", "span_char_index.fs"
              "readline-override", "reader_override.fs"
              "bytes-indexof", "bytes_indexof.fs"
              "type-gettype", "type_gettype.fs"
              "wrapper-function", "wrapper_function.fs" ]

        [ for caseName, fileName in cases do
              yield "scrape.use." + caseName, cleanCheck findings && anyRuleFile findings fileName "SCRAPE.use", fileName
          yield "scrape.use-tolowerinvariant", cleanCheck findings && anyRuleFile findings "tolower.fs" "SCRAPE.use", "tolower.fs"
          let hasByteSource path = findings |> List.exists (fun f -> f.Rule = "SCRAPE.use" && f.Path = path && f.Message = "use of System.IO.File.ReadAllBytes is not approved")
          yield "scrape.use.byte-source-flow", cleanCheck findings && hasByteSource "bytes_source.fs" && not (hasByteSource "bytes_parser.fs"), "byte source counted only when it feeds a banned byte operation" ]

    let private processCases (root: string) : (string * bool * string) list =
        let path = makeRoot root
        emptyConfigs path

        write path "00_proc.fs" """namespace Ghcp.Harness
open System
module Proc =
    let runCaptureIn (_workingDirectory: string) (_executable: string) (_arguments: string list) : int = 0
    let runCapture (_workingDirectory: string) (_environment: (string * string option) list) (_timeout: TimeSpan option) (_executable: string) (_arguments: string list) : int = 0
    let runCaptureBounded (_limit: int) (_workingDirectory: string) (_environment: (string * string option) list) (_timeout: TimeSpan option) (_executable: string) (_arguments: string list) : int = 0
"""
        write path "proc_grep.fs" """namespace ScrapeProcess
module ProcGrep =
    let run (root: string) = Ghcp.Harness.Proc.runCaptureIn root "grep" [ "x" ]
"""
        write path "proc_nonconstant.fs" """namespace ScrapeProcess
module ProcNonconstant =
    let run (root: string) (executable: string) = Ghcp.Harness.Proc.runCaptureIn root executable []
"""
        write path "proc_git_grep.fs" """namespace ScrapeProcess
module ProcGitGrep =
    let run (root: string) = Ghcp.Harness.Proc.runCaptureIn root "git" [ "grep"; "x" ]
"""
        write path "proc_bounded.fs" """namespace ScrapeProcess
module ProcBounded =
    let run (root: string) executable = Ghcp.Harness.Proc.runCaptureBounded 1024 root [] None executable []
"""
        write path "proc_git_capture.fs" """namespace ScrapeProcess
module ProcGitCapture =
    let run (root: string) =
        let args = [ "log"; "-G"; "x" ]
        Ghcp.Harness.Proc.runCapture root [] None "git" args
"""
        let findings = scan path

        [ for name, file in ["scrape.process-grep", "proc_grep.fs"; "scrape.process-nonconstant", "proc_nonconstant.fs"
                             "scrape.process-git-grep", "proc_git_grep.fs"; "scrape.process-bounded", "proc_bounded.fs"
                             "scrape.process-git-capture", "proc_git_capture.fs" ] ->
              name, cleanCheck findings && anyRuleFile findings file "SCRAPE.process", file ]

    let private hashCases (root: string) : (string * bool * string) list =
        [ for caseName, directive in
              [ "scrape.hash-directive", "#r \"nuget: Unapproved.Reference\""
                "scrape.hash-directive-relative", "#r \"unapproved.dll\""
                "scrape.hash-directive-search-path", "#I \"outside\"" ] do
              let path = makeRoot root
              emptyConfigs path
              if caseName = "scrape.hash-directive-relative" then
                  File.Copy(typeof<string>.Assembly.Location, Path.Combine(path, "unapproved.dll"))
              write path "probe.fsx" (directive + "\nlet value = 1\n")
              let findings = scan path
              yield caseName, anyRuleFile findings "probe.fsx" "SCRAPE.hash-directive", "probe.fsx" ]

    let private scriptCase root =
        let path = makeRoot root
        emptyConfigs path
        write path "probe.fsx" "let inspect (value: string) = value.Contains(\"x\")\n"
        let findings = scan path
        "scrape.use.script", cleanCheck findings && anyRuleFile findings "probe.fsx" "SCRAPE.use", "typed script expression"

    let private bindErrorCase root =
        let path = makeRoot root
        emptyConfigs path
        write path "broken.fs" "module Broken\nlet value = missingBinding 1\n"
        let findings = scan path
        "scrape.fcs-bind-error", anyRuleFile findings "broken.fs" "SCAN.compilation-error", "unbound typed expression"

    let private primitiveCases (root: string) : (string * bool * string) list =
        let path = makeRoot root
        write path ".harness/parser-primitives.json" """{
  "schema": 1,
  "primitives": [
    {"binding":"PathText.badContains","signature":"string -> bool","callers":[],"kind":"exact","reason":"probe","decision":"parser-rule-parity","mustFail":"probe"},
    {"binding":"PathText.badSubstring","signature":"string -> string","callers":[],"kind":"exact","reason":"probe","decision":"parser-rule-parity","mustFail":"probe"},
    {"binding":"PathText.badRegex","signature":"string -> bool","callers":[],"kind":"exact","reason":"probe","decision":"parser-rule-parity","mustFail":"scrape.list-format"},
    {"binding":"PathText.commentRegex","signature":"string -> bool","callers":[],"kind":"exact","reason":"probe","decision":"parser-rule-parity","mustFail":"scrape.list-format"},
    {"binding":"PathText.badSplit","signature":"string -> string","callers":[],"kind":"exact","delimiters":[":"],"reason":"probe","decision":"parser-rule-parity","mustFail":"probe"},
    {"binding":"PathText.badDelimiters","signature":"string -> int","callers":[],"kind":"exact","delimiters":[":",";"],"reason":"probe","decision":"parser-rule-parity","mustFail":"probe"},
    {"binding":"OptionProbe.badOptions","signature":"RepoPath -> int","callers":[],"kind":"exact","delimiters":[":",";"],"reason":"probe","decision":"parser-rule-parity","mustFail":"scrape.primitive-body-split-options"},
    {"binding":"OptionProbe.goodOptions","signature":"RepoPath -> int","callers":[],"kind":"exact","delimiters":[":",";"],"reason":"probe","decision":"parser-rule-parity","mustFail":"scrape.primitive-body-split-options"},
    {"binding":"PathText.badJoin","signature":"string -> string","callers":[],"kind":"exact","delimiters":[":"],"reason":"probe","decision":"parser-rule-parity","mustFail":"probe"},
    {"binding":"PathText.signature","signature":"int -> string","callers":[],"kind":"exact","reason":"probe","decision":"parser-rule-parity","mustFail":"probe"},
    {"binding":"PathText.closure","signature":"unit -> string -> ParsedText","callers":[],"kind":"exact","reason":"probe","decision":"parser-rule-parity","mustFail":"probe"},
    {"binding":"PathText.newNoMustFail","signature":"unit -> unit","callers":[],"kind":"exact","reason":"probe","decision":"parser-rule-parity"},
    {"binding":"PathText.newBogusCase","signature":"unit -> unit","callers":[],"kind":"exact","reason":"probe","decision":"parser-rule-parity","mustFail":"scrape.case-does-not-exist"},
    {"binding":"PathText.newLane","signature":"unit -> unit","callers":[],"kind":"exact","reason":"probe","decision":"parser-rule-parity","mustFail":"scrape.list-format"},
    {"binding":"ParsedText.ofSyntaxValueText","signature":"SyntaxToken -> ParsedText","callers":[],"kind":"producer","reason":"probe","decision":"parser-rule-parity","mustFail":"probe"},
    {"binding":"ParsedText.Unsafe.wrap","signature":"string -> ParsedText","callers":["ParsedText.ofSyntaxValueText","TrustRules.scan","PathText.closure"],"kind":"producer","reason":"probe","decision":"parser-rule-parity","mustFail":"probe"}
  ]
}"""
        write path ".harness/parser-primitives-planned.json" """{"schema":1,"planned":[{"binding":"ParsedText.Unsafe.wrap","goal":"0002f","addCallers":["TrustRules.scan","PathText.closure"]},{"binding":"PathText.newBogusCase","goal":"0002f"}]}"""
        write path ".harness/base/parser-primitives-planned.json" """{"schema":1,"planned":[{"binding":"PathText.newBogusCase","goal":"0002f"}]}"""
        write path "goals/0002f-probe.md" "# Probe\n\nStatus: Ready\n"
        write path ".harness/scrape-waivers.json" """{"schema":1,"waivers":[]}"""
        write path ".harness/base/parser-primitives.json" """{
  "schema": 1,
  "primitives": [
    {"binding":"ParsedText.Unsafe.wrap","signature":"string -> ParsedText","callers":["ParsedText.ofSyntaxValueText"],"kind":"producer","reason":"base","decision":"parser-rule-parity","mustFail":"probe"}
  ]
}"""
        write path "00_ParsedText.fs" """namespace Ghcp.Harness
type ParsedText = private ParsedText of string
module ParsedText =
    module Unsafe =
        let wrap (value: string) = ParsedText value
[<AutoOpen>]
module Producers =
    type ParsedText with
        static member ofSyntaxValueText (token: Microsoft.CodeAnalysis.SyntaxToken) = ParsedText.Unsafe.wrap token.ValueText
"""
        write path "primitives.fs" """namespace Ghcp.Harness
module PathText =
    let badContains (value: string) = value.Contains("x")
    let badSubstring (value: string) = value.Substring(1)
    let badRegex (value: string) = System.Text.RegularExpressions.Regex("//").IsMatch(value)
    let commentRegex (value: string) =
        // A comment does not make a prohibited primitive operation acceptable.
        System.Text.RegularExpressions.Regex("x").IsMatch(value)
    let badSplit (value: string) = let pieces = value.Split(':') in pieces.[0].Length.ToString()
    let badDelimiters (value: string) = let sep = [| ':'; ';' |] in value.Split(sep, System.StringSplitOptions.RemoveEmptyEntries).Length
    let badJoin (value: string) = System.String.Join('/', value.Split(':'))
    let signature (value: int) = value
    let closure () = if System.DateTime.UtcNow.Ticks > 0L then ParsedText.Unsafe.wrap else (fun value -> ParsedText.Unsafe.wrap value)
    let newNoMustFail () = ()
    let newBogusCase () = ()
    let newLane () = ()
"""
        write path "split_options.fs" """namespace Ghcp.Harness
open System
type RepoPath = RepoPath of string
module OptionProbe =
    let badOptions (RepoPath value) = value.Split([| ':'; ';' |], StringSplitOptions.RemoveEmptyEntries).Length
    let goodOptions (RepoPath value) = value.Split([| ':'; ';' |], StringSplitOptions.RemoveEmptyEntries ||| StringSplitOptions.TrimEntries).Length
"""
        write path "mint.fs" """namespace Ghcp.Harness
module MintProbe =
    let mint () = ParsedText.Unsafe.wrap "x"
"""
        write path "firstclass.fs" """namespace Ghcp.Harness
module FirstClassProbe =
    let mintAll values = List.map ParsedText.Unsafe.wrap values
"""
        write path "extension.fs" """namespace Ghcp.Harness
module ExtensionProbe =
    let mint () = ParsedText.ofSyntaxValueText (Microsoft.CodeAnalysis.CSharp.SyntaxFactory.Identifier "value")
"""
        let findings = scan path

        let at rule line =
            cleanCheck findings && (findings |> List.exists (fun f -> f.Rule = rule && f.Path = "primitives.fs" && f.Line = line))
        let inFile rule file = cleanCheck findings && anyRuleFile findings file rule
        let body = at "SCRAPE.primitive-body"
        let noCommentOnValid = not (at "SCRAPE.regex-comment" 7 || at "SCRAPE.regex-comment" 8)
        let expected rule message = findings |> List.exists (fun finding -> finding.Rule = rule && finding.Message = message)
        let splitOptions =
            cleanCheck findings
            && (findings |> List.filter (fun f -> f.Rule = "SCRAPE.primitive-body" && f.Path = "split_options.fs")
                |> List.map (fun f -> f.Line, f.Message)) =
               [ (5, "primitive OptionProbe.badOptions: multi-delimiter char[] Split requires RemoveEmptyEntries ||| TrimEntries") ]
        [ "scrape.primitive-signature", at "SCRAPE.primitive-signature" 12, "wrong result type"
          "scrape.primitive-caller", inFile "SCRAPE.primitive-caller" "extension.fs", "extension member caller"
          "scrape.primitive-body-contains", body 3, "Contains"
          "scrape.primitive-body-substring", body 4, "Substring"
          "scrape.primitive-body-regex", body 5, "Regex"
          "scrape.primitive-body-split-interpret", body 9, "split piece length used as new data instead of exact equality"
          "scrape.primitive-body-split-literal", body 10, "delimiter alias is not a literal array"
          "scrape.primitive-body-split-options", splitOptions, "only the declared multi-character delimiter call with incorrect options is rejected"
          "scrape.primitive-body-join", body 11, "join outside path conversion"
          "scrape.primitive-body-closure", body 13, "returned function over nominal parser leaf"
          "scrape.regex-comment", at "SCRAPE.regex-comment" 5 && noCommentOnValid, "code trivia rather than a // inside a regex string"
          mintCase, inFile "SCRAPE.primitive-caller" "mint.fs", "direct mint"
          "scrape.parsedtext-mint-function-value", inFile "SCRAPE.primitive-caller" "firstclass.fs", "first-class mint"
          "scrape.primitive-widened-callers", expected "SCRAPE.primitive-widened" "primitive ParsedText.Unsafe.wrap widened beyond its reviewed base entry", "same-PR planned entry cannot authorize widened callers"
          "scrape.primitive-planned", expected "SCRAPE.primitive-planned" "planned entry for ParsedText.Unsafe.wrap grows beyond the reviewed base", "same-PR planned file growth"
          "scrape.primitive-new-no-mustfail", expected "SCRAPE.primitive-new" "primitive PathText.newNoMustFail names no registered mustFail self-test case", "missing mustFail"
          "scrape.primitive-new-lane", expected "SCRAPE.primitive-new" "primitive PathText.newLane has no reviewed planned addition, doc row or registered mustFail case", "unlisted primitive"
          "scrape.primitive-mustfail-unknown", expected "SCRAPE.primitive-new" "primitive PathText.newBogusCase names no registered mustFail self-test case", "planned binding names an unregistered mustFail case" ]

    let private docsCases (root: string) : (string * bool * string) list =
        let path = makeRoot root
        write path ".harness/parser-primitives.json" """{
  "schema": 1,
  "primitives": [
    {"binding":"PathText.docMissing","signature":"unit -> unit","callers":[],"kind":"exact","reason":"probe","decision":"primitive-PathText.docMissing","mustFail":"scrape.list-format"}
  ]
}"""
        write path ".harness/parser-primitives-planned.json" """{"schema":1,"planned":[]}"""
        write path ".harness/scrape-waivers.json" """{"schema":1,"waivers":[]}"""
        write path ".harness/rogue.txt" "not a supported list\n"
        write path ".harness/dotnet10-sdk.txt" "10.0.100\r\n# not an exact SDK version\r\n"
        write path "AGENTS.md" "# Fixture agents file\n\n<!-- [rule](docs/design/harness-and-ci.md#parser-rule) -->\n\n[other document](elsewhere/harness-and-ci.md#parser-rule)\n"
        write path "docs/design/harness-and-ci.md" """# Harness

## Parser rule (0002d)

<!-- <a id="primitive-PathText.docMissing"></a> -->

| Primitive | Kind | Why it is trivially complete |
|---|---|---|
| `PathText.orphan` | exact | fixture orphan row |

## Other section

| Primitive | Kind | Why it is trivially complete |
|---|---|---|
| `PathText.docMissing` <a id="primitive-PathText.docMissing"></a> | exact | row outside parser-rule |
"""
        let findings = scan path
        let has rule = anyRule findings rule
        [ "scrape.rule-doc", has "SCRAPE.rule-doc", "rule-doc"
          "scrape.primitive-doc", has "SCRAPE.primitive-doc", "primitive-doc"
          "scrape.primitive-removed-doc", has "SCRAPE.primitive-removed-doc", "orphan table row in parser-rule"
          "scrape.primitive-new-no-doc", findings |> List.exists (fun f -> f.Rule = "SCRAPE.primitive-new" && f.Path = "docs/design/harness-and-ci.md"), "no matching parser-rule row"
          listCase, anyRuleFile findings "rogue.txt" "SCRAPE.list-format" &&
                    (findings |> List.filter (fun f -> f.Rule = "SCRAPE.list-format" && f.Path = ".harness/dotnet10-sdk.txt") |> List.map _.Line) = [2], "unknown list and CRLF validity" ]

    let private waiverCases (root: string) : (string * bool * string) list =
        let path = makeRoot root
        write path ".harness/parser-primitives.json" """{"schema":1,"primitives":[]}"""
        write path ".harness/parser-primitives-planned.json" """{"schema":1,"planned":[]}"""
        write path ".harness/scrape-waivers.json" """{
  "schema": 1,
  "waivers": [
    {"module":"BadReason","kind":"temporary","until":"0002","reason":"","decision":"parser-rule-parity","uses":{"System.String.Contains":0}},
    {"module":"BadUntil","kind":"temporary","until":"9999","reason":"probe","decision":"parser-rule-parity","uses":{"System.String.Contains":0}},
    {"module":"DoneModule","kind":"temporary","until":"0001","reason":"probe","decision":"parser-rule-parity","uses":{"System.String.Contains":0}},
    {"module":"StaleModule","kind":"temporary","until":"0002","reason":"probe","decision":"parser-rule-parity","uses":{"System.String.Contains":1}},
    {"module":"Grown","kind":"temporary","until":"0002","reason":"probe","decision":"parser-rule-parity","uses":{"System.String.Contains":1,"System.String.Trim":0}}
  ]
}"""
        write path "goals/0001-done.md" "# Done\n\nStatus: Done\n"
        write path "goals/0002-open.md" "# Open\n\nStatus: Ready\n"
        write path ".harness/base/scrape-waivers.json" """{"schema":1,"waivers":[{"module":"Grown","kind":"temporary","until":"0002","reason":"probe","decision":"parser-rule-parity","uses":{"System.String.Contains":1}}]}"""
        write path "Grown.fs" """module Grown
let first (value: string) = value.Contains("a")
let second (value: string) = value.Contains("b")
"""
        let findings = scan path
        let has rule = anyRule findings rule
        [ "scrape.waiver-reason", has "SCRAPE.waiver-reason", "reason"
          "scrape.waiver-until", has "SCRAPE.waiver-until", "until"
          "scrape.waiver-expired", has "SCRAPE.waiver-expired", "expired"
          "scrape.waiver-stale", has "SCRAPE.waiver-stale", "stale"
          "scrape.waiver-grew", has "SCRAPE.waiver-grew", "grew"
          "scrape.waiver-new", has "SCRAPE.waiver-new", "new"
          "scrape.waiver-new-api", findings |> List.exists (fun f -> f.Rule = "SCRAPE.waiver-new" && f.Message = "waiver for Grown adds API System.String.Trim absent from the base"), "new API in an existing waiver"
          "scrape.waiver-slack", findings |> List.exists (fun f -> f.Rule = "SCRAPE.waiver-slack" && f.Message = "Grown uses System.String.Trim 0 times but waiver records 0"), "zero-count API is slack" ]

    let private seedCase root =
        let findings = AnalyzerHost.scan root "scrape-guard"
        let unexpected = findings |> List.filter (fun f -> f.Rule = "SCRAPE.primitive-body" || f.Rule = "SCRAPE.primitive-signature" || f.Rule = "SCAN.host" || f.Rule = "SCAN.compilation-error" || f.Rule = "SCRAPE.unchecked-file")
        "scrape.primitive-body-seed", unexpected.IsEmpty, String.Join("; ", unexpected |> List.map _.Message)

    let private gitZCase () =
        let capture = ProcCapture.create 0 "space file.fs\u0000line\nfile.fs\u0000" "" false false
        let records = GitZ.records (GitZOutput.fromCapture capture) |> List.map RepoPath.value
        gitZCaseName, records = ["space file.fs"; "line\nfile.fs"], "NUL records preserve both spaces and newlines in paths"

    let cases (root: string) : (string * bool * string) list =
        useCases root @ processCases root @ hashCases root @ primitiveCases root @ docsCases root @ waiverCases root
        @ [ scriptCase root; bindErrorCase root; seedCase root; gitZCase () ]
