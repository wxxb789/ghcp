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
    let private statusName = "scrape.goal-status-punctuation"
    let private markdigLiteralName = "prim.of-markdig-literal"
    let primitiveCaseNames =
        [ mintCase; listCase; gitZCaseName; statusName; markdigLiteralName
          "scrape.primitive-corpus-trimmed"
          "scrape.primitive-corpus-parts"
          "scrape.primitive-corpus-tokens"
          "scrape.primitive-corpus-contains-needle"
          "scrape.primitive-corpus-replaced-needle"
          "source-literal-guard.chatwire-max-tokens"; "source-literal-guard.gpt5-literal" ]

    let private markdigLiteralCase root =
        let path = makeRoot root
        write path "goals/0002f-fixture.md" "# Fixture\n\nStatus: Done, pending review\n"
        write path ".harness/parser-primitives-planned.json" """{"schema":1,"planned":[{"binding":"Fixture.leaf","goal":"0002f"}]}"""
        let findings = scan path
        let expected = "planned primitive Fixture.leaf has invalid goal 0002f: unrecognized goal status 'Done,'"
        let messages = findings |> List.map (fun finding -> finding.Rule, finding.Message)
        messages = [ ("SCRAPE.primitive-planned", expected) ], sprintf "%A" messages

    let private cleanCheck findings =
        not (anyRule findings "SCAN.host" || anyRule findings "SCAN.compilation-error" || anyRule findings "SCRAPE.unchecked-file")

    let private useCases (root: string) : (string * string list * Lazy<bool * string>) list =
        let findings = lazy (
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
                  "compare_info.fs", """namespace ScrapeUse
open System.Globalization
module TextSearch =
    let first (value: string) = CultureInfo.InvariantCulture.CompareInfo.IndexOf(value, "x", CompareOptions.Ordinal)
    let last (info: CompareInfo) (value: string) = info.LastIndexOf(value, "x", CompareOptions.OrdinalIgnoreCase)
    let prefix (info: CompareInfo) (value: string) = info.IsPrefix(value, "x", CompareOptions.Ordinal)
    let suffix (info: CompareInfo) (value: string) = info.IsSuffix(value, "x", CompareOptions.OrdinalIgnoreCase)
    let compare (info: CompareInfo) (value: string) = info.Compare(value, "x", CompareOptions.Ordinal)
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
                  "parser_span.fs", """namespace ScrapeUse
open System
open System.IO.Enumeration
open System.Reflection.Metadata
module ParserSpan =
    let parse (value: string) =
        let mutable name = null
        TypeName.TryParse(value.AsSpan(), &name)
    let matches (pattern: string) (value: string) =
        FileSystemName.MatchesSimpleExpression(pattern.AsSpan(), value.AsSpan(), false)
    let sliced (pattern: string) (value: string) =
        FileSystemName.MatchesSimpleExpression(pattern.AsSpan(), value.AsSpan(1), false)
    let transformed (pattern: string) (value: string) =
        FileSystemName.MatchesSimpleExpression(pattern.AsSpan(), value.Trim().AsSpan(), false)
    let stored (pattern: string) (value: string) =
        let span = value.AsSpan()
        FileSystemName.MatchesSimpleExpression(pattern.AsSpan(), span, false)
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
                  "visualbasic.fs", """namespace ScrapeUse
module VisualBasic =
    let f (text: string) =
        use reader = new System.IO.StringReader(text)
        use parser = new Microsoft.VisualBasic.FileIO.TextFieldParser(reader)
        parser.EndOfData
"""
                ]

            for name, content in files do
                write path name content

            scan path)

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
              "wrapper-function", "wrapper_function.fs"
              "visualbasic", "visualbasic.fs" ]

        [ for caseName, fileName in cases do
              yield "scrape.use." + caseName, [ "SCRAPE.use" ], lazy (cleanCheck findings.Value && anyRuleFile findings.Value fileName "SCRAPE.use", fileName)
          yield "scrape.use.compare-info", [ "SCRAPE.use" ], lazy (
              let uses =
                  findings.Value
                  |> List.choose (fun finding ->
                      if finding.Rule = "SCRAPE.use" && finding.Path = "compare_info.fs" then Some (finding.Line, finding.Message) else None)
                  |> List.sort
              let expected =
                  [ 4, "use of System.Globalization.CompareInfo.IndexOf is not approved"
                    5, "use of System.Globalization.CompareInfo.LastIndexOf is not approved"
                    6, "use of System.Globalization.CompareInfo.IsPrefix is not approved"
                    7, "use of System.Globalization.CompareInfo.IsSuffix is not approved" ]
              cleanCheck findings.Value && uses = expected, sprintf "%A" uses)
          yield "scrape.use.parser-span", [ "SCRAPE.use" ], lazy (
              let uses =
                  findings.Value
                  |> List.choose (fun finding ->
                      if finding.Rule = "SCRAPE.use" && finding.Path = "parser_span.fs" then Some (finding.Line, finding.Message) else None)
                  |> List.sort
              let expected =
                  [ 12, "use of System.MemoryExtensions is not approved"
                    14, "use of System.String.Trim is not approved"
                    16, "use of System.MemoryExtensions is not approved" ]
              cleanCheck findings.Value && uses = expected, sprintf "%A" uses)
          yield "scrape.use-tolowerinvariant", [ "SCRAPE.use" ], lazy (cleanCheck findings.Value && anyRuleFile findings.Value "tolower.fs" "SCRAPE.use", "tolower.fs")
          yield "scrape.use.byte-source-flow", [ "SCRAPE.use" ], lazy (
              let hasByteSource path = findings.Value |> List.exists (fun f -> f.Rule = "SCRAPE.use" && f.Path = path && f.Message = "use of System.IO.File.ReadAllBytes is not approved")
              cleanCheck findings.Value && hasByteSource "bytes_source.fs" && not (hasByteSource "bytes_parser.fs"), "byte source counted only when it feeds a banned byte operation") ]

    let private processCases (root: string) : (string * string list * Lazy<bool * string>) list =
        let findings = lazy (
            let path = makeRoot root
            emptyConfigs path

            write path "00_proc.fs" """namespace Ghcp.Harness
open System
module Proc =
    let runCaptureIn (_workingDirectory: string) (_executable: string) (_arguments: string list) : int = 0
    let runCaptureInEnv (_workingDirectory: string) (_environment: (string * string option) list) (_executable: string) (_arguments: string list) : int = 0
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
            write path "proc_git_equals.fs" """namespace ScrapeProcess
module ProcGitEquals =
    let run (root: string) = Ghcp.Harness.Proc.runCaptureIn root "git" [ "log"; "--grep=sample" ]
"""
            write path "proc_git_indirect.fs" """namespace ScrapeProcess
module ProcGitIndirect =
    let run (root: string) args = Ghcp.Harness.Proc.runCaptureIn root "git" args
"""
            write path "proc_env_git.fs" """namespace ScrapeProcess
module ProcEnvGit =
    let run (root: string) =
        Ghcp.Harness.Proc.runCaptureInEnv root [ "GIT_DIR", None ] "git" [ "ls-files"; "-z" ]
"""
            write path "proc_env_grep.fs" """namespace ScrapeProcess
module ProcEnvGrep =
    let run (root: string) =
        Ghcp.Harness.Proc.runCaptureInEnv root [] "grep" [ "x" ]
"""
            write path "proc_env_git_grep.fs" """namespace ScrapeProcess
module ProcEnvGitGrep =
    let run (root: string) =
        Ghcp.Harness.Proc.runCaptureInEnv root [] "git" [ "grep"; "x" ]
"""
            scan path)

        let flagged =
            [ "scrape.process-grep", "proc_grep.fs"
              "scrape.process-nonconstant", "proc_nonconstant.fs"
              "scrape.process-git-grep", "proc_git_grep.fs"
              "scrape.process-bounded", "proc_bounded.fs"
              "scrape.process-git-capture", "proc_git_capture.fs"
              "scrape.process-git-equals-option", "proc_git_equals.fs"
              "scrape.process-git-unresolved-args", "proc_git_indirect.fs"
              "scrape.process-env-grep", "proc_env_grep.fs"
              "scrape.process-env-git-grep", "proc_env_git_grep.fs" ]

        [ for name, file in flagged do
              yield
                  name,
                  [ "SCRAPE.process" ],
                  lazy (cleanCheck findings.Value && anyRuleFile findings.Value file "SCRAPE.process", file)

          yield
              "scrape.process-env-git",
              [ "SCRAPE.process" ],
              lazy (
                  cleanCheck findings.Value && not (anyRuleFile findings.Value "proc_env_git.fs" "SCRAPE.process"),
                  "environment forwarder with approved git arguments stays clean") ]

    let private hashCases (root: string) : (string * string list * Lazy<bool * string>) list =
        [ for caseName, directive in
              [ "scrape.hash-directive", "#r \"nuget: Unapproved.Reference\""
                "scrape.hash-directive-relative", "#r \"unapproved.dll\""
                "scrape.hash-directive-search-path", "#I \"outside\"" ] do
              yield caseName, [ "SCRAPE.hash-directive" ], lazy (
                  let path = makeRoot root
                  emptyConfigs path
                  if caseName = "scrape.hash-directive-relative" then
                      File.Copy(typeof<string>.Assembly.Location, Path.Combine(path, "unapproved.dll"))
                  write path "probe.fsx" (directive + "\nlet value = 1\n")
                  let findings = scan path
                  anyRuleFile findings "probe.fsx" "SCRAPE.hash-directive", "probe.fsx") ]

    let private scriptCase root =
        let path = makeRoot root
        emptyConfigs path
        write path "probe.fsx" "let inspect (value: string) = value.Contains(\"x\")\n"
        let findings = scan path
        cleanCheck findings && anyRuleFile findings "probe.fsx" "SCRAPE.use", "typed script expression"

    let private bindErrorCase root =
        let path = makeRoot root
        emptyConfigs path
        write path "broken.fs" "module Broken\nlet value = missingBinding 1\n"
        let findings = scan path
        anyRuleFile findings "broken.fs" "SCAN.compilation-error", "unbound typed expression"

    let private primitiveCases (root: string) : (string * string list * Lazy<bool * string>) list =
        let findings = lazy (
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
    {"binding":"OptionProbe.badCount","signature":"RepoPath -> int","callers":[],"kind":"exact","delimiters":[":"],"reason":"probe","decision":"parser-rule-parity","mustFail":"scrape.primitive-body-split-count"},
    {"binding":"OptionProbe.badLinq","signature":"RepoPath -> int","callers":[],"kind":"exact","reason":"probe","decision":"parser-rule-parity","mustFail":"scrape.primitive-body-linq"},
    {"binding":"OptionProbe.badOptions","signature":"RepoPath -> int","callers":[],"kind":"exact","delimiters":[":",";"],"reason":"probe","decision":"parser-rule-parity","mustFail":"scrape.primitive-body-split-options"},
    {"binding":"OptionProbe.goodOptions","signature":"RepoPath -> int","callers":[],"kind":"exact","delimiters":[":",";"],"reason":"probe","decision":"parser-rule-parity","mustFail":"scrape.primitive-body-split-options"},
    {"binding":"PathText.badJoin","signature":"string -> string","callers":[],"kind":"exact","delimiters":[":"],"reason":"probe","decision":"parser-rule-parity","mustFail":"probe"},
    {"binding":"PathText.signature","signature":"int -> string","callers":[],"kind":"exact","reason":"probe","decision":"parser-rule-parity","mustFail":"probe"},
    {"binding":"PathText.closure","signature":"unit -> string -> ParsedText","callers":[],"kind":"exact","reason":"probe","decision":"parser-rule-parity","mustFail":"probe"},
    {"binding":"PathText.newNoMustFail","signature":"unit -> unit","callers":[],"kind":"exact","reason":"probe","decision":"parser-rule-parity"},
    {"binding":"PathText.newBogusCase","signature":"unit -> unit","callers":[],"kind":"exact","reason":"probe","decision":"parser-rule-parity","mustFail":"scrape.case-does-not-exist"},
    {"binding":"PathText.newLane","signature":"unit -> unit","callers":[],"kind":"exact","reason":"probe","decision":"parser-rule-parity","mustFail":"scrape.list-format"},
    {"binding":"ParsedText.ofSyntaxValueText","signature":"SyntaxToken -> ParsedText","callers":["manufactured.fs:Ghcp.Harness.LeafProbe.mint"],"kind":"producer","reason":"probe","decision":"parser-rule-parity","mustFail":"probe"},
    {"binding":"RuleText.ofSourceLiteral","signature":"JsonElement -> RuleText","callers":[".harness/analyzers/SourceRules.fs:Ghcp.Harness.SourceRules.read"],"kind":"producer","reason":"probe","decision":"primitive-RuleText.ofSourceLiteral","mustFail":"source-literal-guard.chatwire-max-tokens"},
    {"binding":"ParsedText.Unsafe.wrap","signature":"string -> ParsedText","callers":[".harness/ParsedText.fs:Ghcp.Harness.Producers::Ghcp.Harness.ParsedText.ofSyntaxValueText","global_spoof.fs:Ghcp.Harness.TrustRules.scan","primitives.fs:Ghcp.Harness.PathText.closure","approved_file.fs:Ghcp.Harness.FileScopeProbe.mint"],"kind":"producer","reason":"probe","decision":"parser-rule-parity","mustFail":"probe"}
  ]
}"""
            write path ".harness/parser-primitives-planned.json" """{"schema":1,"planned":[{"binding":"ParsedText.Unsafe.wrap","goal":"0002f","addCallers":["global_spoof.fs:Ghcp.Harness.TrustRules.scan","primitives.fs:Ghcp.Harness.PathText.closure","approved_file.fs:Ghcp.Harness.FileScopeProbe.mint"]},{"binding":"PathText.newBogusCase","goal":"0002f"}]}"""
            write path ".harness/base/parser-primitives-planned.json" """{"schema":1,"planned":[{"binding":"PathText.newBogusCase","goal":"0002f"}]}"""
            write path "goals/0002f-probe.md" "# Probe\n\nStatus: Ready\n"
            write path ".harness/scrape-waivers.json" """{"schema":1,"waivers":[]}"""
            write path ".harness/base/parser-primitives.json" """{
  "schema": 1,
  "primitives": [
    {"binding":"ParsedText.Unsafe.wrap","signature":"string -> ParsedText","callers":[".harness/ParsedText.fs:Ghcp.Harness.Producers::Ghcp.Harness.ParsedText.ofSyntaxValueText"],"kind":"producer","reason":"base","decision":"parser-rule-parity","mustFail":"probe"}
  ]
}"""
            write path ".harness/ParsedText.fs" """namespace Ghcp.Harness
type ParsedText = private ParsedText of string
module ParsedText =
    module Unsafe =
        let wrap (value: string) = ParsedText value
[<AutoOpen>]
module Producers =
    type ParsedText with
        static member ofSyntaxValueText (token: Microsoft.CodeAnalysis.SyntaxToken) = ParsedText.Unsafe.wrap token.ValueText
module UnlistedProducers =
    type ParsedText with
        static member ofSyntaxValueText (symbol: Microsoft.CodeAnalysis.ISymbol) = ParsedText.Unsafe.wrap symbol.Name

[<Struct>]
type RuleText = private RuleText of string
module RuleText =
    let ofSourceLiteral (element: System.Text.Json.JsonElement) : RuleText = RuleText(element.GetString())

type ProcCapture = private { StdoutValue: string }
module ProcCapture =
    let create stdout = { StdoutValue = stdout }
type GitZOutput = private GitZOutput of string
module GitZOutput =
    let fromCapture (capture: ProcCapture) = GitZOutput capture.StdoutValue
type RepoPath = RepoPath of string
module RepoPath =
    let wrap value = RepoPath value
type HarnessListFile = private HarnessListFile of string
module HarnessListFile =
    let wrap value = HarnessListFile value
module UnlistedWrapperProducer =
    let record stdout = { StdoutValue = stdout }
    let union stdout = GitZOutput stdout
    let repoPath text = RepoPath text
    let listFile text = HarnessListFile text
module GoalStatus =
    let read value = ParsedText value
"""
            write path "unapproved_file.fs" """namespace Ghcp.Harness
module FileScopeProbe =
    let mint value = ParsedText.Unsafe.wrap value
"""
            write path "unlisted_capture.fs" """namespace Ghcp.Harness
module UnlistedCapture =
    let recordFromValue value = ProcCapture.create value
    let unionFromCapture = GitZOutput.fromCapture
"""
            write path "unlisted_path_wrapper.fs" """namespace Ghcp.Harness
module HarnessList =
    let file = HarnessListFile.wrap
module UnlistedPath =
    let path value = RepoPath.wrap value
    let listFile value = HarnessList.file value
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

module OptionProbe =
    let badOptions (RepoPath value) = value.Split([| ':'; ';' |], StringSplitOptions.RemoveEmptyEntries).Length
    let goodOptions (RepoPath value) = value.Split([| ':'; ';' |], StringSplitOptions.RemoveEmptyEntries ||| StringSplitOptions.TrimEntries).Length
    let badCount (RepoPath value) = value.Split(':', 3).Length
    let badLinq (RepoPath value) = System.Linq.Enumerable.Count<char>(value)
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
            write path "manufactured.fs" """namespace Ghcp.Harness
module LeafProbe =
    let mint () = ParsedText.ofSyntaxValueText (Microsoft.CodeAnalysis.CSharp.SyntaxFactory.Identifier "value")
"""
            write path "global_spoof.fs" """module TrustRules
let scan () = Ghcp.Harness.ParsedText.Unsafe.wrap "value"
"""
            write path "reflection.fs" """namespace Ghcp.Harness
module ReflectionProbe =
    let metadata () = typeof<ParsedText>.GetConstructor([| typeof<string> |])
"""
            scan path)

        let at rule line =
            cleanCheck findings.Value && (findings.Value |> List.exists (fun f -> f.Rule = rule && f.Path = "primitives.fs" && f.Line = line))
        let inFile rule file = cleanCheck findings.Value && anyRuleFile findings.Value file rule
        let body = at "SCRAPE.primitive-body"
        let noCommentOnValid () = not (at "SCRAPE.regex-comment" 7 || at "SCRAPE.regex-comment" 8)
        let expected rule message = findings.Value |> List.exists (fun finding -> finding.Rule = rule && finding.Message = message)
        let messages rule path =
            findings.Value |> List.choose (fun f -> if f.Rule = rule && f.Path = path then Some f.Message else None)
        let splitOptions () =
            cleanCheck findings.Value
            && (findings.Value |> List.filter (fun f -> f.Rule = "SCRAPE.primitive-body" && f.Path = "split_options.fs" && f.Line <= 6)
                |> List.map (fun f -> f.Line, f.Message)) =
               [ (5, "primitive OptionProbe.badOptions: multi-delimiter char[] Split requires RemoveEmptyEntries ||| TrimEntries") ]
        [ "scrape.primitive-signature", [ "SCRAPE.primitive-signature" ], lazy (at "SCRAPE.primitive-signature" 12, "wrong result type")
          "scrape.primitive-caller", [ "SCRAPE.primitive-caller" ], lazy (inFile "SCRAPE.primitive-caller" "extension.fs", "extension member caller")
          "scrape.primitive-body-contains", [ "SCRAPE.primitive-body" ], lazy (body 3, "Contains")
          "scrape.primitive-body-substring", [ "SCRAPE.primitive-body" ], lazy (body 4, "Substring")
          "scrape.primitive-body-regex", [ "SCRAPE.primitive-body" ], lazy (body 5, "Regex")
          "scrape.primitive-body-split-interpret", [ "SCRAPE.primitive-body" ], lazy (body 9, "split piece length used as new data instead of exact equality")
          "scrape.primitive-body-split-literal", [ "SCRAPE.primitive-body" ], lazy (body 10, "delimiter alias is not a literal array")
          "scrape.primitive-body-split-options", [ "SCRAPE.primitive-body" ], lazy (splitOptions (), "only the declared multi-character delimiter call with incorrect options is rejected")
          "scrape.primitive-body-split-count", [ "SCRAPE.primitive-body" ], lazy (cleanCheck findings.Value && (findings.Value |> List.exists (fun f -> f.Rule = "SCRAPE.primitive-body" && f.Path = "split_options.fs" && f.Line = 7)), "count overload is not a complete split")
          "scrape.primitive-body-linq", [ "SCRAPE.primitive-body" ], lazy (cleanCheck findings.Value && (findings.Value |> List.exists (fun f -> f.Rule = "SCRAPE.primitive-body" && f.Path = "split_options.fs" && f.Line = 8)), "arbitrary text enumeration is not a primitive operation")
          "scrape.primitive-body-join", [ "SCRAPE.primitive-body" ], lazy (body 11, "join outside path conversion")
          "scrape.primitive-body-closure", [ "SCRAPE.primitive-body" ], lazy (body 13, "returned function over nominal parser leaf")
          "scrape.regex-comment", [ "SCRAPE.regex-comment" ], lazy (at "SCRAPE.regex-comment" 5 && noCommentOnValid (), "code trivia rather than a // inside a regex string")
          mintCase, [ "SCRAPE.primitive-caller" ], lazy (inFile "SCRAPE.primitive-caller" "mint.fs", "direct mint")
          "scrape.parsedtext-mint-function-value", [ "SCRAPE.primitive-caller" ], lazy (inFile "SCRAPE.primitive-caller" "firstclass.fs", "first-class mint")
          "scrape.parsedtext-mint-global-caller", [ "SCRAPE.primitive-caller" ], lazy (inFile "SCRAPE.primitive-caller" "global_spoof.fs", "global module cannot impersonate a Ghcp.Harness caller")
          "scrape.primitive-caller-file-scope", [ "SCRAPE.primitive-caller" ], lazy (inFile "SCRAPE.primitive-caller" "unapproved_file.fs", "the same module and binding in a different file are not authorized")
          "scrape.primitive-caller-module-scope", [ "SCRAPE.primitive-caller" ], lazy (
              cleanCheck findings.Value && messages "SCRAPE.primitive-caller" ".harness/ParsedText.fs" =
                  [ "primitive ParsedText.Unsafe.wrap called from unlisted caller .harness/ParsedText.fs:Ghcp.Harness.UnlistedProducers::Ghcp.Harness.ParsedText.ofSyntaxValueText" ],
              "only the approved extension module may call the bridge, even when file and apparent target agree")
          "scrape.capture-wrapper-constructors", [ "SCRAPE.use" ], lazy (
              cleanCheck findings.Value
              && (messages "SCRAPE.use" ".harness/ParsedText.fs" |> List.sort) =
                  [ "Ghcp.Harness.GitZOutput constructed outside its producer"
                    "Ghcp.Harness.HarnessListFile constructed outside its producer"
                    "Ghcp.Harness.ParsedText constructed outside its producer"
                    "Ghcp.Harness.ProcCapture constructed outside its producer"
                    "Ghcp.Harness.RepoPath constructed outside its producer" ],
              "only the producer in the defining file may construct the private record or union")
          "scrape.capture-wrapper-factories", [ "SCRAPE.use" ], lazy (
              cleanCheck findings.Value && (messages "SCRAPE.use" "unlisted_capture.fs" |> List.sort) =
                  [ "unapproved parsed text provenance operation GitZOutput.fromCapture"; "unapproved parsed text provenance operation ProcCapture.create" ],
              "untrusted factory references cannot create capture wrappers")
          "scrape.path-wrapper-factories", [ "SCRAPE.use" ], lazy (
              cleanCheck findings.Value
              && (messages "SCRAPE.use" "unlisted_path_wrapper.fs" |> List.sort) =
                  [ "unapproved parsed text provenance operation HarnessList.file"
                    "unapproved parsed text provenance operation HarnessListFile.wrap"
                    "unapproved parsed text provenance operation RepoPath.wrap" ],
              "a direct mint or a function reference from a spoofed producer file must fail")
          "scrape.parsedtext-mint-reflection", [ "SCRAPE.use" ], lazy (inFile "SCRAPE.use" "reflection.fs", "protected parser leaf constructor metadata")
          "scrape.parsedtext-mint-manufactured-leaf", [ "SCRAPE.use" ], lazy (inFile "SCRAPE.use" "manufactured.fs" && not (anyRuleFile findings.Value "manufactured.fs" "SCRAPE.primitive-caller"), "approved caller must not pass a program-created leaf")
          "scrape.primitive-widened-callers", [ "SCRAPE.primitive-widened" ], lazy (expected "SCRAPE.primitive-widened" "primitive ParsedText.Unsafe.wrap widened beyond its reviewed base entry", "same-PR planned entry cannot authorize widened callers")
          "scrape.primitive-planned", [ "SCRAPE.primitive-planned" ], lazy (expected "SCRAPE.primitive-planned" "planned entry for ParsedText.Unsafe.wrap grows beyond the reviewed base", "same-PR planned file growth")
          "scrape.primitive-new-no-mustfail", [ "SCRAPE.primitive-new" ], lazy (expected "SCRAPE.primitive-new" "primitive PathText.newNoMustFail names no registered mustFail self-test case", "missing mustFail")
          "scrape.primitive-new-lane", [ "SCRAPE.primitive-new" ], lazy (expected "SCRAPE.primitive-new" "primitive PathText.newLane has no reviewed planned addition, doc row or registered mustFail case", "unlisted primitive")
          "scrape.primitive-source-literal-base", [ "SCRAPE.primitive-new" ], lazy (
              expected "SCRAPE.primitive-new" "primitive RuleText.ofSourceLiteral has no reviewed planned addition, doc row or registered mustFail case", "the exact 0007a addition is not authorized against another base")
          "scrape.primitive-mustfail-unknown", [ "SCRAPE.primitive-new" ], lazy (expected "SCRAPE.primitive-new" "primitive PathText.newBogusCase names no registered mustFail self-test case", "planned binding names an unregistered mustFail case") ]

    let private plannedCase root =
        let path = makeRoot root
        let widened = "FutureProbe.widened"
        let added = "FutureProbe.added"
        let caller = "future.fs:Ghcp.Harness.FutureProbe.consume"
        let primitive binding callers =
            sprintf """{"binding":"%s","signature":"RepoPath -> bool","callers":%s,"kind":"exact","reason":"probe","decision":"primitive-%s","mustFail":"scrape.list-format"}""" binding callers binding
        let callers = sprintf """["%s"]""" caller
        write path ".harness/base/parser-primitives.json" (sprintf """{"schema":1,"primitives":[%s]}""" (primitive widened "[]"))
        write path ".harness/parser-primitives.json" (sprintf """{"schema":1,"primitives":[%s,%s]}""" (primitive widened callers) (primitive added callers))
        let lingering = """{"binding":"FutureProbe.lingering","goal":"0002e"}"""
        write path ".harness/base/parser-primitives-planned.json" (sprintf """{"schema":1,"planned":[{"binding":"%s","goal":"0002e","addCallers":%s},{"binding":"%s","goal":"0002e"},%s]}""" widened callers added lingering)
        write path ".harness/parser-primitives-planned.json" (sprintf """{"schema":1,"planned":[%s]}""" lingering)
        write path ".harness/scrape-waivers.json" """{"schema":1,"waivers":[]}"""
        write path "goals/0002e-probe.md" "Probe\n=====\n\nStatus: Done (with a `Markdown` note)\n"
        write path "docs/design/harness-and-ci.md" """# Harness

## Parser rule (0002d)

<a id="parser-rule"></a>

| Primitive | Kind | Why it is trivially complete |
|---|---|---|
| `FutureProbe.widened` <a id="primitive-FutureProbe.widened"></a> | exact | exact path comparison |
| `FutureProbe.added` <a id="primitive-FutureProbe.added"></a> | exact | exact path comparison |
"""
        write path "future.fs" """namespace Ghcp.Harness
type RepoPath = private RepoPath of string
module FutureProbe =
    let widened (RepoPath path) = path = "src"
    let added (RepoPath path) = path = "tests"
    let consume path = widened path || added path
"""
        let findings = scan path |> List.map (fun f -> f.Rule, f.Message)
        findings = [ ("SCRAPE.primitive-planned", "planned primitive FutureProbe.lingering names completed goal 0002e") ],
        sprintf "findings: %A" findings

    let private docsCases (root: string) : (string * string list * Lazy<bool * string>) list =
        let findings = lazy (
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
            scan path)
        let has rule = anyRule findings.Value rule
        [ "scrape.rule-doc", [ "SCRAPE.rule-doc" ], lazy (has "SCRAPE.rule-doc", "rule-doc")
          "scrape.primitive-doc", [ "SCRAPE.primitive-doc" ], lazy (has "SCRAPE.primitive-doc", "primitive-doc")
          "scrape.primitive-removed-doc", [ "SCRAPE.primitive-removed-doc" ], lazy (has "SCRAPE.primitive-removed-doc", "orphan table row in parser-rule")
          "scrape.primitive-new-no-doc", [ "SCRAPE.primitive-new" ], lazy (findings.Value |> List.exists (fun f -> f.Rule = "SCRAPE.primitive-new" && f.Path = "docs/design/harness-and-ci.md"), "no matching parser-rule row")
          listCase, [ "SCRAPE.list-format" ], lazy (anyRuleFile findings.Value "rogue.txt" "SCRAPE.list-format" &&
                    (findings.Value |> List.filter (fun f -> f.Rule = "SCRAPE.list-format" && f.Path = ".harness/dotnet10-sdk.txt") |> List.map _.Line) = [2], "unknown list and CRLF validity") ]

    let private waiverCases (root: string) : (string * string list * Lazy<bool * string>) list =
        let findings = lazy (
            let path = makeRoot root
            write path ".harness/parser-primitives.json" """{"schema":1,"primitives":[]}"""
            write path ".harness/parser-primitives-planned.json" """{"schema":1,"planned":[]}"""
            write path ".harness/scrape-waivers.json" """{
  "schema": 1,
  "waivers": [
    {"file":"BadReason.fs","kind":"temporary","until":"0002","reason":"","decision":"parser-rule-parity","uses":{"System.String.Contains":0}},
    {"file":"BadUntil.fs","kind":"temporary","until":"9999","reason":"probe","decision":"parser-rule-parity","uses":{"System.String.Contains":0}},
    {"file":"DoneModule.fs","kind":"temporary","until":"0001","reason":"probe","decision":"parser-rule-parity","uses":{"System.String.Contains":0}},
    {"file":"UnknownStatus.fs","kind":"temporary","until":"0003","reason":"probe","decision":"parser-rule-parity","uses":{"System.String.Contains":0}},
    {"file":"Punctuation.fs","kind":"temporary","until":"0004","reason":"probe","decision":"parser-rule-parity","uses":{"System.String.Contains":0}},
    {"file":"NestedStatus.fs","kind":"temporary","until":"0005","reason":"probe","decision":"parser-rule-parity","uses":{"System.String.Contains":0}},
    {"file":"NonH1.fs","kind":"temporary","until":"0006","reason":"probe","decision":"parser-rule-parity","uses":{"System.String.Contains":0}},
    {"file":"NonexactLabel.fs","kind":"temporary","until":"0007","reason":"probe","decision":"parser-rule-parity","uses":{"System.String.Contains":0}},
    {"file":"InlineEntity.fs","kind":"temporary","until":"0008","reason":"probe","decision":"parser-rule-parity","uses":{"System.String.Contains":0}},
    {"file":"StaleModule.fs","kind":"temporary","until":"0002","reason":"probe","decision":"parser-rule-parity","uses":{"System.String.Contains":1}},
    {"file":"Grown.fs","kind":"temporary","until":"0002","reason":"probe","decision":"parser-rule-parity","uses":{"System.String.Contains":1,"System.String.Trim":0}},
    {"file":"a/Same.fs","kind":"temporary","until":"0002","reason":"probe","decision":"parser-rule-parity","uses":{"System.String.Contains":1}},
    {"file":"Scoped.fs","binding":"Scoped.first","kind":"temporary","until":"0002","reason":"probe","decision":"parser-rule-parity","uses":{"System.String.Contains":1}}
  ]
}"""
            write path "goals/0001-done.md" "# Done\n\nStatus:  Done\n"
            write path "goals/0002-open.md" "# Open\n\nStatus: Ready\n"
            write path "goals/0003-invalid.md" "# Invalid\n\nStatus: Finished\n"
            write path "goals/0004-punctuation.md" "# Invalid\n\nStatus: Done, awaiting review\n"
            write path "goals/0005-nested.md" "# Invalid\n\n> Status: Ready\n"
            write path "goals/0006-not-h1.md" "Invalid\n-------\n\nStatus: Ready\n"
            write path "goals/0007-label.md" "# Invalid\n\n**Status:** Ready\n"
            write path "goals/0008-entity.md" "# Invalid\n\nStatus: Ready&#44; pending review\n"
            write path ".harness/base/scrape-waivers.json" """{"schema":1,"waivers":[{"file":"Grown.fs","kind":"temporary","until":"0002","reason":"probe","decision":"parser-rule-parity","uses":{"System.String.Contains":1}}]}"""
            write path "Grown.fs" """module Grown
let first (value: string) = value.Contains("a")
let second (value: string) = value.Contains("b")
"""
            write path "a/Same.fs" """module First
let check (value: string) = value.Contains("a")
"""
            write path "b/Same.fs" """module Second
let check (value: string) = value.Contains("b")
"""
            write path "Scoped.fs" """namespace Ghcp.Harness
module Scoped =
    let first (value: string) = value.Contains("a")
    let second (value: string) = value.Contains("b")
"""
            scan path)
        let has rule = anyRule findings.Value rule
        let invalidGoal file id reason =
            findings.Value |> List.exists (fun f -> f.Rule = "SCRAPE.waiver-until" && f.Message = sprintf "waiver for %s has invalid goal %s: %s" file id reason)
        [ "scrape.waiver-reason", [ "SCRAPE.waiver-reason" ], lazy (has "SCRAPE.waiver-reason", "reason")
          "scrape.waiver-until", [ "SCRAPE.waiver-until" ], lazy (has "SCRAPE.waiver-until", "until")
          "scrape.waiver-unknown-status", [ "SCRAPE.waiver-until" ], lazy (
              invalidGoal "UnknownStatus.fs" "0003" "unrecognized goal status 'Finished'",
              "a waiver cannot rely on an unrecognized goal status")
          statusName, [ "SCRAPE.waiver-until" ], lazy (
              invalidGoal "Punctuation.fs" "0004" "unrecognized goal status 'Done,'",
              "attached punctuation is part of the status word")
          "scrape.goal-status-markdown", [ "SCRAPE.waiver-until" ], lazy (
              let structural = "goal metadata must be a top-level paragraph after the H1 title"
              invalidGoal "NestedStatus.fs" "0005" structural
              && invalidGoal "NonH1.fs" "0006" structural
              && invalidGoal "NonexactLabel.fs" "0007" "goal metadata is missing a Status: field"
              && invalidGoal "InlineEntity.fs" "0008" "unrecognized goal status 'Ready&#44;'",
              "H1, top-level paragraph and literal status required")
          "scrape.waiver-expired", [ "SCRAPE.waiver-expired" ], lazy (has "SCRAPE.waiver-expired", "expired")
          "scrape.waiver-stale", [ "SCRAPE.waiver-stale" ], lazy (has "SCRAPE.waiver-stale", "stale")
          "scrape.waiver-grew", [ "SCRAPE.waiver-grew" ], lazy (has "SCRAPE.waiver-grew", "grew")
          "scrape.waiver-new", [ "SCRAPE.waiver-new" ], lazy (has "SCRAPE.waiver-new", "new")
          "scrape.waiver-new-api", [ "SCRAPE.waiver-new" ], lazy (findings.Value |> List.exists (fun f -> f.Rule = "SCRAPE.waiver-new" && f.Message = "waiver for Grown.fs adds API System.String.Trim absent from the base"), "new API in an existing waiver")
          "scrape.waiver-file-scope", [ "SCRAPE.use" ], lazy (
              let hasUse path = findings.Value |> List.exists (fun f -> f.Rule = "SCRAPE.use" && f.Path = path)
              cleanCheck findings.Value && hasUse "b/Same.fs" && not (hasUse "a/Same.fs"), "waiver must not apply to a different same-named file")
          "scrape.waiver-binding-scope", [ "SCRAPE.use" ], lazy (
              let lines = findings.Value |> List.choose (fun f -> if f.Rule = "SCRAPE.use" && f.Path = "Scoped.fs" then Some f.Line else None)
              cleanCheck findings.Value && lines = [ 4 ], "use outside the approved binding must fail in the same file")
          "scrape.waiver-slack", [ "SCRAPE.waiver-slack" ], lazy (findings.Value |> List.exists (fun f -> f.Rule = "SCRAPE.waiver-slack" && f.Message = "Grown.fs uses System.String.Trim 0 times but waiver records 0"), "zero-count API is slack") ]

    let private seedCase root priorScan =
        let findings = priorScan |> Option.defaultWith (fun () -> GuardRegistry.scan root "scrape-guard")
        let unexpected = findings |> List.filter (fun (f: GuardRegistry.GuardFinding) -> f.Rule = "SCRAPE.primitive-body" || f.Rule = "SCRAPE.primitive-signature" || f.Rule = "SCAN.host" || f.Rule = "SCAN.compilation-error" || f.Rule = "SCRAPE.unchecked-file")
        unexpected.IsEmpty, String.Join("; ", unexpected |> List.map _.Message)

    let private gitZCase () =
        let capture = ProcCapture.create 0 "space file.fs\u0000line\nfile.fs\u0000" "" false false
        let records = GitZ.records (GitZOutput.fromCapture capture) |> List.map RepoPath.value
        records = ["space file.fs"; "line\nfile.fs"], "NUL records preserve both spaces and newlines in paths"

    /// A corpus text primitive is only safe while its caller list is enforced: the fixture registers the binding,
    /// declares it in a stub, calls it from a file the registry does not list, and expects the caller finding. The
    /// caller file sits at the fixture root so the project compiles the stub first.
    let private primitiveCallerCase (root: string) (caseId: string) (binding: string) (signature: string) (memberDecl: string) (call: string) : bool * string =
        let path = makeRoot root
        let name = "useCase"

        write path "goals/0007b-probe.md" "# Probe\n\nStatus: Ready\n"
        write path ".harness/scrape-waivers.json" """{"schema":1,"waivers":[]}"""
        write path ".harness/parser-primitives-planned.json" """{"schema":1,"planned":[]}"""
        write path ".harness/parser-primitives.json" (sprintf """{"schema":1,"primitives":[{"binding":"%s","signature":"%s","callers":[],"kind":"exact","reason":"probe","decision":"primitive-%s","mustFail":"%s"}]}""" binding signature binding caseId)
        write path ".harness/ParsedText.fs" (sprintf """namespace Ghcp.Harness
type ParsedText = private ParsedText of string
[<Struct>]
type RuleText = RuleText of string
[<AutoOpen>]
module Producers =
    type ParsedText with
        %s
""" memberDecl)
        write path "unlisted_corpus.fs" (sprintf """namespace Ghcp.Harness
module UnlistedCorpusCaller =
    let %s (leaf: ParsedText) (separator: RuleText) (needle: string) = %s
""" name call)
        let findings = scan path
        let expected = sprintf "primitive %s called from unlisted caller unlisted_corpus.fs:Ghcp.Harness.UnlistedCorpusCaller.%s" binding name
        let messages = findings |> List.map (fun finding -> finding.Rule, finding.Message)

        // The fixture registry is not the branch registry, so body and planned-entry notes are expected here; the
        // case is about the caller gate only.
        let cited =
            messages
            |> List.filter (fun (rule, _) -> rule = "SCRAPE.primitive-caller")

        cited = [ ("SCRAPE.primitive-caller", expected) ], sprintf "%A" messages

    let cases (root: string) priorScan : (string * string list * Lazy<bool * string>) list =
        useCases root @ processCases root @ hashCases root @ primitiveCases root @ docsCases root @ waiverCases root
        @ [ "scrape.use.script", [ "SCRAPE.use" ], lazy (scriptCase root)
            "scrape.fcs-bind-error", [ "SCAN.compilation-error" ], lazy (bindErrorCase root)
            "scrape.primitive-planned-done", [ "SCRAPE.primitive-planned" ], lazy (plannedCase root)
            "scrape.primitive-body-seed", [], lazy (seedCase root priorScan)
            markdigLiteralName, [ "SCRAPE.primitive-planned" ], lazy (markdigLiteralCase root)
            gitZCaseName, [], lazy (gitZCase ())
            "scrape.primitive-corpus-trimmed", [ "SCRAPE.primitive-caller" ],
            lazy (
                primitiveCallerCase
                    root
                    "scrape.primitive-corpus-trimmed"
                    "ParsedText.trimmed"
                    "ParsedText -> ParsedText"
                    "static member trimmed (value: ParsedText) : ParsedText = value"
                    "ParsedText.trimmed leaf")
            "scrape.primitive-corpus-parts", [ "SCRAPE.primitive-caller" ],
            lazy (
                primitiveCallerCase
                    root
                    "scrape.primitive-corpus-parts"
                    "ParsedText.parts"
                    "ParsedText * RuleText -> string list"
                    "static member parts (value: ParsedText, separator: RuleText) : string list = failwith \"probe\""
                    "ParsedText.parts (leaf, separator)")
            "scrape.primitive-corpus-tokens", [ "SCRAPE.primitive-caller" ],
            lazy (
                primitiveCallerCase
                    root
                    "scrape.primitive-corpus-tokens"
                    "ParsedText.scannedTokens"
                    "ParsedText -> ParsedText list"
                    "static member scannedTokens (value: ParsedText) : ParsedText list = failwith \"probe\""
                    "ParsedText.scannedTokens leaf")
            "scrape.primitive-corpus-contains-needle", [ "SCRAPE.primitive-caller" ],
            lazy (
                primitiveCallerCase
                    root
                    "scrape.primitive-corpus-contains-needle"
                    "ParsedText.containsNeedle"
                    "ParsedText * string -> bool"
                    "static member containsNeedle (value: ParsedText, needle: string) : bool = false"
                    "ParsedText.containsNeedle (leaf, needle)")
            "scrape.primitive-corpus-replaced-needle", [ "SCRAPE.primitive-caller" ],
            lazy (
                primitiveCallerCase
                    root
                    "scrape.primitive-corpus-replaced-needle"
                    "ParsedText.replacedNeedles"
                    "ParsedText * (string * string) list -> string"
                    "static member replacedNeedles (value: ParsedText, replacements: (string * string) list) : string = replacements.Length |> string"
                    "ParsedText.replacedNeedles (leaf, [ needle, needle ])") ]
