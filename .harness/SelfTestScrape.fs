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
              "string_slice.fs", """namespace ScrapeUse
module StringSlice =
    let f (value: string) = value.Substring(1)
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
              "bytes_indexof.fs", """namespace ScrapeUse
module BytesIndexOf =
    let f (value: byte[]) (item: byte) = System.Array.IndexOf(value, item)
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
              "string-slice", "string_slice.fs"
              "for-char", "for_char.fs"
              "seq-filter-char", "seq_filter_char.fs"
              "tochararray", "tochararray.fs"
              "string-module-exists", "string_module_exists.fs"
              "read-all-lines", "read_all_lines.fs"
              "sscanf", "sscanf.fs"
              "span-endswith", "span_endswith.fs"
              "bytes-indexof", "bytes_indexof.fs"
              "type-gettype", "type_gettype.fs"
              "wrapper-function", "wrapper_function.fs" ]

        [ for caseName, fileName in cases do
              yield "scrape.use." + caseName, anyRuleFile findings fileName "SCRAPE.use", fileName
          yield "scrape.use-tolowerinvariant", anyRuleFile findings "tolower.fs" "SCRAPE.use", "tolower.fs" ]

    let private processCases (root: string) : (string * bool * string) list =
        let path = makeRoot root
        emptyConfigs path

        write path "00_proc.fs" """namespace Ghcp.Harness
open System
module Proc =
    let runCaptureIn (_workingDirectory: string) (_executable: string) (_arguments: string list) : int = 0
    let runCapture (_workingDirectory: string) (_environment: (string * string option) list) (_timeout: TimeSpan option) (_executable: string) (_arguments: string list) : int = 0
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
        let findings = scan path

        [ "scrape.process-grep", anyRuleFile findings "proc_grep.fs" "SCRAPE.process", "proc_grep.fs"
          "scrape.process-nonconstant", anyRuleFile findings "proc_nonconstant.fs" "SCRAPE.process", "proc_nonconstant.fs"
          "scrape.process-git-grep", anyRuleFile findings "proc_git_grep.fs" "SCRAPE.process", "proc_git_grep.fs" ]

    let private hashCases (root: string) : (string * bool * string) list =
        let path = makeRoot root
        emptyConfigs path
        write path "hash_bad.fs" """#r "nuget: Evil"
namespace ScrapeHash
module HashBad =
    let x = 1
"""
        let findings = scan path
        [ ("scrape.hash-directive", anyRule findings "SCRAPE.hash-directive", "hash_bad.fs") ]

    let private primitiveCases (root: string) : (string * bool * string) list =
        let path = makeRoot root
        write path ".harness/parser-primitives.json" """{
  "schema": 1,
  "primitives": [
    {"binding":"PathText.badContains","signature":"string -> bool","callers":[],"kind":"exact","reason":"probe","decision":"parser-rule-parity","mustFail":"probe"},
    {"binding":"PathText.badSubstring","signature":"string -> string","callers":[],"kind":"exact","reason":"probe","decision":"parser-rule-parity","mustFail":"probe"},
    {"binding":"PathText.badRegex","signature":"string -> bool","callers":[],"kind":"exact","reason":"probe","decision":"parser-rule-parity","mustFail":"probe"},
    {"binding":"PathText.badSplit","signature":"string -> string","callers":[],"kind":"exact","delimiters":[":"],"reason":"probe","decision":"parser-rule-parity","mustFail":"probe"},
    {"binding":"PathText.signature","signature":"int -> string","callers":[],"kind":"exact","reason":"probe","decision":"parser-rule-parity","mustFail":"probe"},
    {"binding":"PathText.mint","signature":"unit -> string","callers":[],"kind":"exact","reason":"probe","decision":"parser-rule-parity","mustFail":"probe"},
    {"binding":"PathText.mintFunction","signature":"unit -> string -> string","callers":[],"kind":"exact","reason":"probe","decision":"parser-rule-parity","mustFail":"probe"},
    {"binding":"PathText.newNoMustFail","signature":"unit -> unit","callers":[],"kind":"exact","reason":"probe","decision":"parser-rule-parity"},
    {"binding":"PathText.widened","signature":"string -> string","callers":["Extra.caller"],"kind":"exact","reason":"probe","decision":"parser-rule-parity","mustFail":"probe"},
    {"binding":"ParsedText.Unsafe.wrap","signature":"string -> string","callers":[],"kind":"producer","reason":"probe","decision":"parser-rule-parity","mustFail":"probe"}
  ]
}"""
        write path ".harness/parser-primitives-planned.json" """{"schema":1,"planned":[]}"""
        write path ".harness/scrape-waivers.json" """{"schema":1,"waivers":[]}"""
        write path ".harness/base/parser-primitives.json" """{
  "schema": 1,
  "primitives": [
    {"binding":"PathText.widened","signature":"string -> string","callers":[],"kind":"exact","reason":"base","decision":"parser-rule-parity","mustFail":"probe"}
  ]
}"""
        write path "primitives.fs" """namespace Ghcp.Harness
module ParsedText =
    module Unsafe =
        let wrap (value: string) = value
module PathText =
    let badContains (value: string) = value.Contains("x")
    let badSubstring (value: string) = value.Substring(1)
    let badRegex (value: string) = System.Text.RegularExpressions.Regex("x").IsMatch(value)
    let badSplit (value: string) = value.Split([| ':' |]).[0].Trim()
    let signature (value: int) = value
    let mint () = ParsedText.Unsafe.wrap "x"
    let mintFunction () = ParsedText.Unsafe.wrap
    let newNoMustFail () = ()
    let widened (value: string) = value
"""
        let findings = scan path

        let has rule = anyRule findings rule
        [ "scrape.primitive-signature", has "SCRAPE.primitive-signature", "signature"
          "scrape.primitive-caller", has "SCRAPE.primitive-caller", "caller"
          "scrape.primitive-body-contains", has "SCRAPE.primitive-body", "contains/substring/regex/split"
          "scrape.primitive-body-substring", has "SCRAPE.primitive-body", "contains/substring/regex/split"
          "scrape.primitive-body-regex", has "SCRAPE.primitive-body", "contains/substring/regex/split"
          "scrape.primitive-body-split-interpret", has "SCRAPE.primitive-body", "contains/substring/regex/split"
          "scrape.regex-comment", has "SCRAPE.regex-comment", "regex comment"
          "scrape.parsedtext-mint", has "SCRAPE.primitive-caller", "mint"
          "scrape.parsedtext-mint-function-value", has "SCRAPE.primitive-caller", "mint-function"
          "scrape.primitive-widened-callers", has "SCRAPE.primitive-widened", "widened"
          "scrape.primitive-new-no-mustfail", has "SCRAPE.primitive-new", "no-mustfail"
          "scrape.primitive-new-lane", has "SCRAPE.primitive-new", "lane" ]

    let private docsCases (root: string) : (string * bool * string) list =
        let path = makeRoot root
        write path ".harness/parser-primitives.json" """{
  "schema": 1,
  "primitives": [
    {"binding":"PathText.docMissing","signature":"unit -> unit","callers":[],"kind":"exact","reason":"probe","decision":"parser-rule-parity","mustFail":"probe"}
  ]
}"""
        write path ".harness/parser-primitives-planned.json" """{"schema":1,"planned":[]}"""
        write path ".harness/scrape-waivers.json" """{"schema":1,"waivers":[]}"""
        write path ".harness/rogue.txt" "not a supported list\n"
        write path "AGENTS.md" "# Fixture agents file with no parser-rule link.\n"
        write path "docs/design/harness-and-ci.md" """# Harness

## Parser rule (0002d)

<a id="parser-rule-parity"></a>

| Primitive | Kind | Why it is trivially complete |
|---|---|---|
| `PathText.orphan` | exact | fixture orphan row |
"""
        let findings = scan path
        let has rule = anyRule findings rule
        [ "scrape.rule-doc", has "SCRAPE.rule-doc", "rule-doc"
          "scrape.primitive-doc", has "SCRAPE.primitive-doc", "primitive-doc"
          "scrape.primitive-new-no-doc", has "SCRAPE.primitive-new", "new-no-doc"
          "scrape.list-format", has "SCRAPE.list-format", "rogue.txt" ]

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
    {"module":"Grown","kind":"temporary","until":"0002","reason":"probe","decision":"parser-rule-parity","uses":{"System.String.Contains":1}}
  ]
}"""
        write path "goals/0001-done.md" "# Done\n\nStatus: Done\n"
        write path "goals/0002-open.md" "# Open\n\nStatus: Ready\n"
        write path ".harness/base/scrape-waivers.json" """{"schema":1,"waivers":[]}"""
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
          "scrape.waiver-new", has "SCRAPE.waiver-new", "new" ]

    let cases (root: string) : (string * bool * string) list =
        useCases root @ processCases root @ hashCases root @ primitiveCases root @ docsCases root @ waiverCases root
