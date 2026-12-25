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

/// A repository path (relative or absolute) from a checked producer or path adapter.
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

    let ofSourceLiteral (element: JsonElement) : RuleText = RuleText(element.GetString())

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
    let colon = entry ":"
    let semicolon = entry ";"
    let at = entry "@"
    let tilde = entry "~"
    let underscore = entry "_"
    let plus = entry "+"
    let minus = entry "-"
    let equalsSign = entry "="
    let arrow = entry "\u2192"
    let hyphenArrow = entry "->"
    let hashedTilde = entry "~0"
    let hashedSlash = entry "~1"
    let dashes = entry "--"
    let newline = entry "\n"
    let workspaceProjectRoot = entry "/workspace/project"
    let dataImagePrefix = entry "data:image/"
    let linuxPrefix = entry "linux-"
    let fillerToken = entry "ghcp-filler"
    let usersSegment = entry "Users"
    let homeSegment = entry "home"
    let userSegment = entry "user"
    let rootSegment = entry "root"
    let tldCom = entry "com"
    let tldOrg = entry "org"
    let tldNet = entry "net"
    let tldInvalid = entry "invalid"
    let tldIo = entry "io"
    let tldDev = entry "dev"
    let tldAi = entry "ai"
    let tldSh = entry "sh"
    let tldCo = entry "co"
    let tldUk = entry "uk"
    let tldDe = entry "de"
    let tldFr = entry "fr"
    let tldJp = entry "jp"
    let tldCn = entry "cn"
    let tldTest = entry "test"
    let tldExample = entry "example"
    let tldLocal = entry "local"
    let tldInternal = entry "internal"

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

    static member containsIgnoreCase (value: ParsedText, RuleText expected) : bool =
        value.Raw.Contains(expected, StringComparison.OrdinalIgnoreCase)

    static member tokens (value: ParsedText, RuleText separator) : ParsedText list =
        value.Raw.Split([| separator |], StringSplitOptions.None)
        |> Array.map ParsedText
        |> Array.toList

    static member tokens (value: ParsedText, MsBuildItemSeparators) : ParsedText list =
        value.Raw.Split(';', StringSplitOptions.RemoveEmptyEntries ||| StringSplitOptions.TrimEntries)
        |> Array.map ParsedText
        |> Array.toList

    /// How many characters the leaf holds. A count only: it says nothing about the content, so it is not a view.
    static member length (value: ParsedText) : int = value.Raw.Length

    /// The one unwrap the corpus guard may make, and only as the direct text argument of a parser: a URL, an
    /// address, a base64 blob or a JSON document. Anything else stays typed.
    static member toParserInput (value: ParsedText) : string = value.Raw

    /// The realized text of a leaf, for a guard message and nothing else: never a comparison, key, receiver or
    /// condition. `toParserInput` is the unwrap for parsers.
    static member display (value: ParsedText) : string = value.Raw

    /// The leaf cut at every separator a guard scans across, each piece trimmed of trailing sentence punctuation.
    /// The whitespace half of the class is every Unicode whitespace character, exactly the set the pre-migration
    /// `Rune.IsWhiteSpace` scanner split at (no whitespace rune lives above the BMP).
    static member scannedTokens (value: ParsedText) : ParsedText list =
        value.Raw.Split(
            [| '\t'; '\n'; '\v'; '\f'; '\r'; ' '; '\u0085'; '\u00A0'; '\u1680'; '\u2000'; '\u2001'; '\u2002'
               '\u2003'; '\u2004'; '\u2005'; '\u2006'; '\u2007'; '\u2008'; '\u2009'; '\u200A'; '\u2028'; '\u2029'
               '\u202F'; '\u205F'; '\u3000'
               '"'; '\''; '`'; '('; ')'; '<'; '>'; '['; ']'; '{'; '}'; ','; ';'; '='; '|' |],
            StringSplitOptions.RemoveEmptyEntries
        )
        |> Array.map (fun piece -> ParsedText(piece.TrimEnd('.', ':', '!', '?')))
        |> Array.filter (fun piece -> piece <> ParsedText(""))
        |> Array.toList

    /// True for a 32-character-or-longer token over the base64 alphabet (which contains every hex digit): the
    /// contract's "base64 or hex token" class, judged as characters so an odd-length or unpadded token still counts.
    static member isCredentialBlob (value: ParsedText) : bool =
        value.Raw.Length >= 32
        && value.Raw
           |> Seq.forall (fun character ->
               Char.IsAsciiLetterOrDigit character || character = '+' || character = '/' || character = '=')

    /// The leaf without its surrounding whitespace.
    static member trimmed (value: ParsedText) : ParsedText = ParsedText(value.Raw.Trim())

    /// Membership of a literal or run-time needle, for the personal-address scan only.
    static member containsNeedle (value: ParsedText, needle: string) : bool =
        value.Raw.Contains(needle, StringComparison.Ordinal)

    /// The leaf with each needle replaced, for a JSON pointer segment and the substitution list only.
    static member replacedNeedles (value: ParsedText, replacements: (string * string) list) : string =
        List.fold (fun text (search, replacement) -> text.Replace(search, replacement, StringComparison.Ordinal)) value.Raw replacements

    static member ofJsonString (element: JsonElement) : ParsedText =
        ParsedText(element.GetString() |> Option.ofObj |> Option.defaultValue "")

    static member ofJsonString (property: JsonProperty) : ParsedText = ParsedText property.Name

    /// A leaf the corpus parser read straight out of the document, so the caller never wraps a string it built
    /// itself. Only `CorpusJson` may call it, with the parser's own result.
    static member ofJsonLeaf (value: string) : ParsedText = ParsedText value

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
    /// The first word after the exact `Status:` field label, without punctuation stripping.
    let firstWord (ParsedText field) : string =
        let words = field.Split([| ' '; '\t' |], StringSplitOptions.RemoveEmptyEntries ||| StringSplitOptions.TrimEntries)
        if words.Length >= 2 && words.[0] = "Status:" then words.[1]
        else ""

    let isKnown = function
        | "Done" | "Ready" | "Blocked" | "Provisional" -> true
        | _ -> false

module SquashTitle =
    let private kinds = set [ "feat:"; "fix:"; "docs:"; "chore:"; "refactor:"; "test:"; "perf:" ]

    /// Parse `<type>: Goal <id> <title> (#N)` using exact conventional types and goal IDs.
    let parse (goalIds: string list) (ParsedText title) : string option =
        let pieces = title.Split(' ')

        if pieces.Length >= 4 && kinds.Contains pieces.[0] && pieces.[1] = "Goal" && List.contains pieces.[2] goalIds then
            Some pieces.[2]
        else
            None
