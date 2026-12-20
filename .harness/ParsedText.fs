namespace Ghcp.Harness

open System
open System.Net.Http.Headers
open System.Net.ServerSentEvents
open System.Text.Json
open System.Xml.Linq

/// Result of a bounded child-process capture. Constructed only by `Proc.*` so a text primitive that
/// takes it cannot be fed arbitrary strings.
[<Struct>]
type ProcCapture =
    private
        { ExitCodeValue: int
          StdoutValue: string
          StderrValue: string
          TimedOutValue: bool
          TruncatedValue: bool }

    member this.ExitCode = this.ExitCodeValue

    member this.Stdout = this.StdoutValue

    member this.Stderr = this.StderrValue

    member this.TimedOut = this.TimedOutValue

    member this.Truncated = this.TruncatedValue

module ProcCapture =
    let internal create exitCode stdout stderr timedOut truncated =
        { ExitCodeValue = exitCode
          StdoutValue = stdout
          StderrValue = stderr
          TimedOutValue = timedOut
          TruncatedValue = truncated }

/// A repository-relative path produced by `Repo.enumeratePaths` or `GitZ.records`.
[<Struct>]
type RepoPath = private RepoPath of string

module RepoPath =
    let internal wrap (value: string) : RepoPath = RepoPath value

    let value (path: RepoPath) : string =
        let (RepoPath value) = path
        value

/// One `.harness/*.txt` list file opened by the harness.
[<Struct>]
type HarnessListFile = private HarnessListFile of string

module HarnessListFile =
    let internal wrap (path: string) : HarnessListFile = HarnessListFile path

    let value (file: HarnessListFile) : string =
        let (HarnessListFile value) = file
        value

/// Raw `git ls-files -z` (or `git ls-files --cached --others -z`) output.
[<Struct>]
type GitZOutput = private GitZOutput of string

module GitZOutput =
    let internal wrap (value: string) : GitZOutput = GitZOutput value

    let internal fromCapture (capture: ProcCapture) : GitZOutput = GitZOutput capture.Stdout

    let internal value (output: GitZOutput) : string =
        let (GitZOutput value) = output
        value

/// A lexical rule-table value accepted as the second operand of `ParsedText.*`.
[<Struct>]
type RuleText = private RuleText of string

/// One record of a typed rule table under `.harness/analyzers/Rules*.fs`.
type RuleTableEntry =
    { Rule: string
      Value: string }

module RuleText =
    let ofRuleTable (entry: RuleTableEntry) : RuleText = RuleText entry.Value

    let value (rule: RuleText) : string =
        let (RuleText value) = rule
        value

/// A secret planted by a smoke fixture, accepted as the second operand of `ParsedText.*`.
[<Struct>]
type SecretValue = private SecretValue of string

module SecretValue =
    let ofPlantedFixture (value: string) : SecretValue = SecretValue value

    let value (secret: SecretValue) : string =
        let (SecretValue value) = secret
        value

/// A parsed text leaf. Only the factories in this file and in the analyzer companion can construct it.
[<Struct>]
type ParsedText =
    private
    | ParsedText of string

    member private this.Raw = let (ParsedText value) = this in value

    static member equals (value: ParsedText, expected: RuleText) : bool =
        String.Equals(value.Raw, RuleText.value expected, StringComparison.Ordinal)

    static member equals (value: ParsedText, secret: SecretValue) : bool =
        String.Equals(value.Raw, SecretValue.value secret, StringComparison.Ordinal)

    static member startsWith (value: ParsedText, expected: RuleText) : bool =
        value.Raw.StartsWith(RuleText.value expected, StringComparison.Ordinal)

    static member startsWith (value: ParsedText, secret: SecretValue) : bool =
        value.Raw.StartsWith(SecretValue.value secret, StringComparison.Ordinal)

    static member contains (value: ParsedText, expected: RuleText) : bool =
        value.Raw.Contains(RuleText.value expected, StringComparison.Ordinal)

    static member contains (value: ParsedText, secret: SecretValue) : bool =
        value.Raw.Contains(SecretValue.value secret, StringComparison.Ordinal)

    static member tokens (value: ParsedText, separator: RuleText) : ParsedText list =
        value.Raw.Split([| RuleText.value separator |], StringSplitOptions.None)
        |> Array.map ParsedText
        |> Array.toList

    member internal this.Text = this.Raw

module ParsedText =
    /// The one string -> ParsedText entry point for package-typed analyzer factories.
    module Unsafe =
        let wrap (value: string) : ParsedText = ParsedText value

    let ofJsonString (element: JsonElement) : ParsedText = ParsedText(element.GetString() |> Option.ofObj |> Option.defaultValue "")

    let ofXmlValue (node: XObject) : ParsedText =
        let text =
            match node with
            | :? XAttribute as attribute -> attribute.Value
            | :? XElement as element -> element.Value
            | _ -> ""

        ParsedText text

    let ofUriComponent (uri: Uri) (components: UriComponents) : ParsedText =
        ParsedText(uri.GetComponents(components, UriFormat.UriEscaped))

    let ofSseData (item: SseItem<string>) : ParsedText = ParsedText item.Data

    let ofHeaderValue (headers: HttpResponseHeaders) (name: string) : ParsedText =
        let mutable values : Collections.Generic.IEnumerable<string> = null

        let text =
            if headers.TryGetValues(name, &values) then
                String.Join(", ", values)
            else
                ""

        ParsedText text

    let ofCapturedLine (capture: ProcCapture) : ParsedText list =
        let pieces = capture.Stdout.Split([| "\r\n"; "\n" |], StringSplitOptions.None)

        let pieces =
            if pieces.Length > 0 && String.IsNullOrEmpty(pieces.[pieces.Length - 1]) then
                pieces.[0 .. pieces.Length - 2]
            else
                pieces

        pieces |> Array.map ParsedText |> Array.toList

module Identifier =

    open System.Text.Json

    /// Split an identifier into lowercase snake_case words (`AccessTokens` -> `access`, `tokens`).
    let words (name: string) : string list =
        (JsonNamingPolicy.SnakeCaseLower.ConvertName(name)).Split([| '_' |], StringSplitOptions.RemoveEmptyEntries)
        |> Array.toList

    /// True when the last snake_case word equals `suffix`.
    let hasSuffix (name: string) (suffix: string) : bool =
        match List.tryLast (words name) with
        | Some word -> String.Equals(word, suffix, StringComparison.Ordinal)
        | None -> false

module MsBuildList =

    /// MSBuild item-list grammar from an evaluated or raw `NoWarn`/`WarningsNotAsErrors` value:
    /// `;`, `,`, space, tab, CR and LF separate items; empty pieces are dropped and each piece is trimmed.
    let items (value: ParsedText) : string list =
        value.Text.Split(
            [| ';'; ','; ' '; '\t'; '\r'; '\n' |],
            StringSplitOptions.RemoveEmptyEntries ||| StringSplitOptions.TrimEntries
        )
        |> Array.toList
