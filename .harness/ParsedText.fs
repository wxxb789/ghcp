namespace Ghcp.Harness

open System
open System.Net.Http.Headers
open System.Net.ServerSentEvents
open System.Reflection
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
    let internal fromCapture (capture: ProcCapture) : GitZOutput = GitZOutput capture.Stdout

    let internal value (output: GitZOutput) : string =
        let (GitZOutput value) = output
        value

/// A lexical rule-table value accepted as the second operand of `ParsedText.*`.
[<Struct>]
type RuleText = private RuleText of string

/// An entry in the closed lexical rule table.
type RuleTableEntry =
    private RuleTableEntry of string

module RuleText =
    let ofRuleTable (RuleTableEntry value) : RuleText = RuleText value

module RuleTable =
    let private entry value = RuleText.ofRuleTable (RuleTableEntry value)

    let dot = entry "."
    let forwardSlash = entry "/"
    let backslash = entry "\\"
    let space = entry " "
    let microsoft = entry "Microsoft"
    let identity = entry "Identity"
    let client = entry "Client"
    let identityClientAssembly = entry "Microsoft.Identity.Client"
    let is = entry "Is"
    let trueValue = entry "true"
    let falseValue = entry "false"
    let enable = entry "enable"
    let warnings = entry "warnings"
    let annotations = entry "annotations"
    let one = entry "one"
    let two = entry "two"

    let trustBannedNames =
        [ "X509Store"; "SslStreamCertificateContext"; "X509VerificationFlags"
          "RemoteCertificateValidationCallback"; "ServerCertificateCustomValidationCallback"
          "DangerousAcceptAnyServerCertificateValidator"; "PersistKeySet"; "MachineKeySet" ]
        |> List.map (fun name -> name, entry name)

/// A secret planted by a smoke fixture, accepted as the second operand of `ParsedText.*`.
[<Struct>]
type SecretValue = private SecretValue of string

module SecretValue =
    let ofPlantedFixture (value: string) : SecretValue = SecretValue value

/// The separator grammar for MSBuild item lists (not the warning-ID list grammar).
type MsBuildItemSeparators = MsBuildItemSeparators

/// A parsed text leaf. Only the factories in this file and in the analyzer companion can construct it.
[<Struct>]
type ParsedText =
    private
    | ParsedText of string

    member private this.Raw = let (ParsedText value) = this in value

    static member equals (value: ParsedText, RuleText expected) : bool =
        String.Equals(value.Raw, expected, StringComparison.Ordinal)

    static member equals (value: ParsedText, RuleText expected, comparison: StringComparison) : bool =
        if comparison = StringComparison.OrdinalIgnoreCase then
            String.Equals(value.Raw, expected, StringComparison.OrdinalIgnoreCase)
        else
            String.Equals(value.Raw, expected, StringComparison.Ordinal)

    static member equals (value: ParsedText, SecretValue secret) : bool =
        String.Equals(value.Raw, secret, StringComparison.Ordinal)

    static member startsWith (value: ParsedText, RuleText expected) : bool =
        value.Raw.StartsWith(expected, StringComparison.Ordinal)

    static member startsWith (value: ParsedText, RuleText expected, comparison: StringComparison) : bool =
        if comparison = StringComparison.OrdinalIgnoreCase then
            value.Raw.StartsWith(expected, StringComparison.OrdinalIgnoreCase)
        else
            value.Raw.StartsWith(expected, StringComparison.Ordinal)

    static member startsWith (identity: AssemblyName, RuleText expected, comparison: StringComparison) : bool =
        if comparison = StringComparison.OrdinalIgnoreCase then
            identity.Name.StartsWith(expected, StringComparison.OrdinalIgnoreCase)
        else
            identity.Name.StartsWith(expected, StringComparison.Ordinal)

    static member startsWith (value: ParsedText, SecretValue secret) : bool =
        value.Raw.StartsWith(secret, StringComparison.Ordinal)

    static member contains (value: ParsedText, RuleText expected) : bool =
        value.Raw.Contains(expected, StringComparison.Ordinal)

    static member contains (value: ParsedText, SecretValue secret) : bool =
        value.Raw.Contains(secret, StringComparison.Ordinal)

    static member tokens (value: ParsedText, RuleText separator) : ParsedText list =
        value.Raw.Split([| separator |], StringSplitOptions.None)
        |> Array.map ParsedText
        |> Array.toList

    static member tokens (value: ParsedText, MsBuildItemSeparators) : ParsedText list =
        value.Raw.Split(';', StringSplitOptions.RemoveEmptyEntries ||| StringSplitOptions.TrimEntries)
        |> Array.map ParsedText
        |> Array.toList

    static member ofJsonString (element: JsonElement) : ParsedText =
        ParsedText(element.GetString() |> Option.ofObj |> Option.defaultValue "")

    static member ofJsonString (property: JsonProperty) : ParsedText = ParsedText property.Name

module ParsedText =
    /// The one string -> ParsedText entry point for package-typed analyzer factories.
    module Unsafe =
        let wrap (value: string) : ParsedText = ParsedText value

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
                Array.truncate (pieces.Length - 1) pieces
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
    let items (ParsedText value) : string list =
        value.Split(
            [| ';'; ','; ' '; '\t'; '\r'; '\n' |],
            StringSplitOptions.RemoveEmptyEntries ||| StringSplitOptions.TrimEntries
        )
        |> Array.toList

module GoalStatus =
    /// The first whitespace-separated word, without punctuation stripping.
    let firstWord (ParsedText status) : string =
        let words = status.Split([| ' '; '\t' |], StringSplitOptions.RemoveEmptyEntries ||| StringSplitOptions.TrimEntries)
        if words.Length = 0 then "" else words.[0]

    /// The canonical goal preamble is a title followed by a blank line and a Status field.
    let read (path: string) : Result<int * string, string> =
        if not (IO.File.Exists path) then Error "goal file is missing"
        else
            use parser = new Microsoft.VisualBasic.FileIO.TextFieldParser(path)
            parser.TrimWhiteSpace <- false
            parser.HasFieldsEnclosedInQuotes <- false
            parser.SetDelimiters(" ", "\t")
            let title = parser.ReadFields()
            if isNull title || title.Length < 2 || title.[0] <> "#" || parser.ReadLine() <> "" then
                Error "goal metadata must follow the title and a blank line"
            else
                parser.SetDelimiters(":")
                let line = parser.LineNumber
                match parser.ReadFields() with
                | fields when not (isNull fields) && fields.Length >= 2 && fields.[0] = "Status" ->
                    let value = if fields.Length = 2 then fields.[1] else String.Join(":", fields, 1, fields.Length - 1)
                    let status = firstWord (ParsedText value)
                    match status with
                    | "Done" | "Ready" | "Blocked" | "Provisional" -> Ok(int line, status)
                    | _ -> Error(sprintf "unrecognized goal status '%s'" status)
                | _ -> Error "goal metadata is missing a Status: field"

module SquashTitle =
    let private kinds = set [ "feat:"; "fix:"; "docs:"; "chore:"; "refactor:"; "test:"; "perf:" ]

    /// Parse `<type>: Goal <id> <title> (#N)` using exact conventional types and goal IDs.
    let parse (goalIds: string list) (ParsedText title) : string option =
        let pieces = title.Split(' ')

        if pieces.Length >= 4 && kinds.Contains pieces.[0] && pieces.[1] = "Goal" && List.contains pieces.[2] goalIds then
            Some pieces.[2]
        else
            None
