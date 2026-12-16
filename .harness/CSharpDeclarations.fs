namespace Ghcp.Harness

module CSharpDeclarations =

    open System
    open System.IO

    type DeclarationKind =
        | Class
        | Struct
        | Interface
        | Enum
        | Record
        | RecordClass
        | RecordStruct
        | Delegate

    type TypeDeclaration =
        { Name: string
          Kind: DeclarationKind
          IsPartial: bool
          IsNested: bool
          Line: int }

    type FileDeclarations =
        { Namespace: string option
          Declarations: TypeDeclaration list
          TopLevelStatements: string list }

    type private TokenKind =
        | Word
        | Symbol
        | Literal

    type private Token =
        { Kind: TokenKind
          Text: string
          Line: int
          Start: int
          Length: int }

    let private isIdentifier (text: string) : bool =
        text.Length > 0
        && (Char.IsLetter text.[0] || text.[0] = '_')
        && not (
            List.contains
                text
                [ "class"
                  "struct"
                  "interface"
                  "enum"
                  "record"
                  "delegate"
                  "where"
                  "new"
                  "default"
                  "public"
                  "private"
                  "protected"
                  "internal"
                  "static"
                  "sealed"
                  "abstract"
                  "partial"
                  "readonly"
                  "ref"
                  "unsafe"
                  "file"
                  "required"
                  "using"
                  "namespace"
                  "global"
                  "extern"
                  "return"
                  "void"
                  "object" ]
        )

    let private lex (text: string) : Token list =
        let tokens = ResizeArray<Token>()
        let length = text.Length
        let mutable index = 0
        let mutable line = 1

        let isIdentifierStart character = Char.IsLetter character || character = '_'

        let isIdentifierPart character =
            Char.IsLetterOrDigit character || character = '_'

        let skipRegularString start =
            let mutable i = start + 1
            let mutable finished = false

            while not finished && i < length do
                if text.[i] = '\\' then
                    i <- i + 2
                elif text.[i] = '"' then
                    i <- i + 1
                    finished <- true
                else
                    if text.[i] = '\n' then
                        line <- line + 1

                    i <- i + 1

            i

        let skipVerbatimString start =
            let mutable i = start + 1
            let mutable finished = false

            while not finished && i < length do
                if text.[i] = '\n' then
                    line <- line + 1

                if text.[i] = '"' then
                    if i + 1 < length && text.[i + 1] = '"' then
                        i <- i + 2
                    else
                        i <- i + 1
                        finished <- true
                else
                    i <- i + 1

            i

        let skipRawString start =
            let mutable quotes = 0

            while start + quotes < length && text.[start + quotes] = '"' do
                quotes <- quotes + 1

            let mutable i = start + quotes
            let mutable finished = false

            while not finished && i < length do
                if text.[i] = '\n' then
                    line <- line + 1

                if text.[i] = '"' then
                    let mutable run = 0

                    while i + run < length && text.[i + run] = '"' do
                        run <- run + 1

                    if run >= quotes then
                        i <- i + quotes
                        finished <- true
                    else
                        i <- i + run
                else
                    i <- i + 1

            i

        let quoteCount start =
            let mutable count = 0

            while start + count < length && text.[start + count] = '"' do
                count <- count + 1

            count

        while index < length do
            let character = text.[index]

            let literal start startLine =
                tokens.Add
                    { Kind = Literal
                      Text = ""
                      Line = startLine
                      Start = start
                      Length = index - start }

            if character = '\n' then
                line <- line + 1
                index <- index + 1
            elif Char.IsWhiteSpace character then
                index <- index + 1
            elif character = '/' && index + 1 < length && text.[index + 1] = '/' then
                while index < length && text.[index] <> '\n' do
                    index <- index + 1
            elif character = '/' && index + 1 < length && text.[index + 1] = '*' then
                index <- index + 2

                while index + 1 < length && not (text.[index] = '*' && text.[index + 1] = '/') do
                    if text.[index] = '\n' then
                        line <- line + 1

                    index <- index + 1

                index <- index + 2
            elif character = '@' && index + 1 < length && text.[index + 1] = '"' then
                let start = index
                let startLine = line
                index <- skipVerbatimString (index + 1)
                literal start startLine
            elif character = '@' && index + 2 < length && text.[index + 1] = '$' && text.[index + 2] = '"' then
                let start = index
                let startLine = line
                index <- skipVerbatimString (index + 2)
                literal start startLine
            elif character = '$' && index + 1 < length && text.[index + 1] = '"' then
                let start = index
                let startLine = line

                if quoteCount (index + 1) >= 3 then
                    index <- skipRawString (index + 1)
                else
                    index <- skipRegularString (index + 1)

                literal start startLine
            elif character = '$' && index + 2 < length && text.[index + 1] = '@' && text.[index + 2] = '"' then
                let start = index
                let startLine = line
                index <- skipVerbatimString (index + 2)
                literal start startLine
            elif character = '"' then
                let start = index
                let startLine = line

                if quoteCount index >= 3 then
                    index <- skipRawString index
                else
                    index <- skipRegularString index

                literal start startLine
            elif character = '\'' then
                index <- index + 1
                let mutable finished = false

                while not finished && index < length do
                    if text.[index] = '\\' then
                        index <- index + 2
                    elif text.[index] = '\'' then
                        index <- index + 1
                        finished <- true
                    else
                        if text.[index] = '\n' then
                            finished <- true
                        else
                            index <- index + 1
            elif character = '@' && index + 1 < length && isIdentifierStart text.[index + 1] then
                let start = index + 1
                let mutable i = start

                while i < length && isIdentifierPart text.[i] do
                    i <- i + 1

                tokens.Add
                    { Kind = Word
                      Text = text.Substring(start, i - start)
                      Line = line
                      Start = start
                      Length = i - start }

                index <- i
            elif isIdentifierStart character then
                let start = index
                let mutable i = start

                while i < length && isIdentifierPart text.[i] do
                    i <- i + 1

                tokens.Add
                    { Kind = Word
                      Text = text.Substring(start, i - start)
                      Line = line
                      Start = start
                      Length = i - start }

                index <- i
            elif Char.IsDigit character then
                let mutable i = index

                while i < length
                      && (Char.IsLetterOrDigit text.[i] || text.[i] = '_' || text.[i] = '.') do
                    i <- i + 1

                index <- i
            else
                tokens.Add
                    { Kind = Symbol
                      Text = string character
                      Line = line
                      Start = index
                      Length = 1 }

                index <- index + 1

        List.ofSeq tokens

    let private findParameterListStart (tokens: Token array) (start: int) : int option =
        let mutable i = start
        let mutable angle = 0
        let mutable result = None

        while result.IsNone && i < tokens.Length do
            match tokens.[i].Text with
            | "<" ->
                angle <- angle + 1
                i <- i + 1
            | ">" ->
                angle <- max 0 (angle - 1)
                i <- i + 1
            | "(" when angle = 0 ->
                let mutable close = i
                let mutable depth = 0
                let mutable finished = false

                while not finished && close < tokens.Length do
                    if tokens.[close].Text = "(" then
                        depth <- depth + 1
                    elif tokens.[close].Text = ")" then
                        depth <- depth - 1

                        if depth = 0 then
                            finished <- true

                    close <- close + 1

                if close < tokens.Length then
                    match tokens.[close].Text with
                    | "{" | ";" | "where" -> result <- Some i
                    | _ -> i <- close
                else
                    result <- Some i
            | ";" | "{" ->
                i <- tokens.Length
            | _ ->
                i <- i + 1

        result

    let private lastIdentifierBefore (tokens: Token array) (start: int) (limit: int) : Token option =
        let mutable i = limit - 1

        if i >= start && tokens.[i].Text = ">" then
            let mutable depth = 0
            let mutable finished = false

            while not finished && i >= start do
                if tokens.[i].Text = ">" then
                    depth <- depth + 1
                elif tokens.[i].Text = "<" then
                    depth <- depth - 1

                    if depth = 0 then
                        finished <- true

                i <- i - 1

        while i >= start && (tokens.[i].Text = "?" || tokens.[i].Text = "]") do
            i <- i - 1

        if i >= start && isIdentifier tokens.[i].Text then
            Some tokens.[i]
        else
            None

    /// Identifier and punctuation tokens only: comments, whitespace and literals are dropped.
    let private codeTokens (text: string) : Token list =
        lex text |> List.filter (fun token -> token.Kind = Word || token.Kind = Symbol)

    let scanText (text: string) : FileDeclarations =
        let tokens = codeTokens text |> Array.ofList
        let declarations = ResizeArray<TypeDeclaration>()
        let topLevelStatements = ResizeArray<string>()
        let scopes = ResizeArray<string>()
        let mutable namespaceName = None
        let mutable pendingType = false
        let mutable index = 0

        let currentScope () =
            if scopes.Count = 0 then
                None
            else
                Some scopes.[scopes.Count - 1]

        let atDeclarationDepth () =
            match currentScope () with
            | None
            | Some "namespace"
            | Some "type" -> true
            | _ -> false

        let isConstraintContext () =
            let previous = if index > 0 then tokens.[index - 1].Text else ""

            List.contains previous [ ":"; ","; "("; "<"; "?"; "["; "where"; "record" ]

        let declarationModifiers =
            Set.ofList
                [ "public"
                  "private"
                  "protected"
                  "internal"
                  "static"
                  "sealed"
                  "abstract"
                  "partial"
                  "readonly"
                  "ref"
                  "unsafe"
                  "new"
                  "file"
                  "required" ]

        let isPartialDeclaration (declarationIndex: int) =
            let mutable j = declarationIndex - 1
            let mutable found = false
            let mutable running = true

            while running && j >= 0 do
                let value = tokens.[j].Text

                if declarationModifiers.Contains value then
                    if value = "partial" then
                        found <- true

                    j <- j - 1
                else
                    running <- false

            found

        let addDeclaration (name: string) (kind: DeclarationKind) (line: int) =
            let nested =
                match currentScope () with
                | Some "type" -> true
                | _ -> false

            declarations.Add
                { Name = name
                  Kind = kind
                  IsPartial = isPartialDeclaration index
                  IsNested = nested
                  Line = line }

            pendingType <- true

        while index < tokens.Length do
            let token = tokens.[index]

            if token.Text = "namespace" && scopes.Count = 0 then
                let parts = ResizeArray<string>()
                let mutable j = index + 1
                let mutable terminator = ""

                while j < tokens.Length && terminator = "" do
                    match tokens.[j].Text with
                    | ";" -> terminator <- ";"
                    | "{" -> terminator <- "{"
                    | value -> parts.Add value

                    j <- j + 1

                if namespaceName.IsNone then
                    namespaceName <- Some(String.concat "" (Seq.toList parts))

                if terminator = "{" then
                    scopes.Add "namespace"

                index <- j
            elif
                (token.Text = "using" || token.Text = "global" || token.Text = "extern")
                && (scopes.Count = 0 || currentScope () = Some "namespace")
            then
                let mutable j = index + 1

                while j < tokens.Length && tokens.[j].Text <> ";" do
                    j <- j + 1

                index <- j + 1
            elif token.Text = "[" && (scopes.Count = 0 || currentScope () = Some "namespace") then
                let mutable depth = 0
                let mutable j = index
                let mutable finished = false

                while not finished && j < tokens.Length do
                    if tokens.[j].Text = "[" then
                        depth <- depth + 1
                    elif tokens.[j].Text = "]" then
                        depth <- depth - 1

                        if depth = 0 then
                            finished <- true

                    j <- j + 1

                index <- j
            elif token.Text = "#" then
                let directiveLine = token.Line

                while index < tokens.Length && tokens.[index].Line = directiveLine do
                    index <- index + 1
            elif
                List.contains token.Text [ "class"; "struct"; "interface"; "enum"; "record"; "delegate" ]
                && atDeclarationDepth ()
                && not (isConstraintContext ())
            then
                let mutable kind =
                    match token.Text with
                    | "struct" -> Struct
                    | "interface" -> Interface
                    | "enum" -> Enum
                    | "record" -> Record
                    | "delegate" -> Delegate
                    | _ -> Class

                let mutable nameIndex = index + 1

                if token.Text = "record" && nameIndex < tokens.Length then
                    match tokens.[nameIndex].Text with
                    | "class" ->
                        kind <- RecordClass
                        nameIndex <- nameIndex + 1
                    | "struct" ->
                        kind <- RecordStruct
                        nameIndex <- nameIndex + 1
                    | _ -> ()

                if token.Text = "delegate" then
                    match findParameterListStart tokens nameIndex with
                    | Some parameterList ->
                        match lastIdentifierBefore tokens nameIndex parameterList with
                        | Some candidate -> addDeclaration candidate.Text kind candidate.Line
                        | None -> ()
                    | None -> ()
                elif nameIndex < tokens.Length && isIdentifier tokens.[nameIndex].Text then
                    addDeclaration tokens.[nameIndex].Text kind tokens.[nameIndex].Line

                let mutable j = index + 1
                let mutable angle = 0
                let mutable paren = 0
                let mutable finished = false

                while not finished && j < tokens.Length do
                    match tokens.[j].Text with
                    | "<" ->
                        angle <- angle + 1
                        j <- j + 1
                    | ">" ->
                        angle <- max 0 (angle - 1)
                        j <- j + 1
                    | "(" ->
                        paren <- paren + 1
                        j <- j + 1
                    | ")" ->
                        paren <- max 0 (paren - 1)
                        j <- j + 1
                    | "{" when angle = 0 && paren = 0 -> finished <- true
                    | ";" when paren = 0 -> finished <- true
                    | _ -> j <- j + 1

                index <- j
            elif token.Text = "{" then
                if pendingType then
                    scopes.Add "type"
                else
                    scopes.Add "block"

                pendingType <- false
                index <- index + 1
            elif token.Text = "}" then
                if scopes.Count > 0 then
                    scopes.RemoveAt(scopes.Count - 1)

                pendingType <- false
                index <- index + 1
            elif token.Text = ";" then
                pendingType <- false
                index <- index + 1
            elif
                scopes.Count = 0
                && not (declarationModifiers.Contains token.Text)
                && not (List.contains token.Text [ "["; "]"; "("; ")" ])
            then
                topLevelStatements.Add token.Text
                index <- index + 1
            else
                index <- index + 1

        { Namespace = namespaceName
          Declarations = List.ofSeq declarations
          TopLevelStatements = List.ofSeq topLevelStatements }

    let scanFile (path: string) : FileDeclarations = scanText (File.ReadAllText path)

    type StringLiteral =
        { Line: int
          Start: int
          Length: int
          Text: string }

    /// The source with comments, whitespace and literal contents blanked out. Line breaks and byte
    /// offsets are preserved, so a guard can report original line numbers and re-read the raw text.
    let codeOnly (text: string) : string =
        let characters = text.ToCharArray()

        for offset in 0 .. characters.Length - 1 do
            if characters.[offset] <> '\n' && characters.[offset] <> '\r' then
                characters.[offset] <- ' '

        for token in codeTokens text do
            for offset in token.Start .. token.Start + token.Length - 1 do
                characters.[offset] <- text.[offset]

        System.String characters

    /// Every string literal with its raw source text (quotes and prefix included).
    let stringLiterals (text: string) : StringLiteral list =
        lex text
        |> List.filter (fun token -> token.Kind = Literal)
        |> List.map (fun token ->
            { Line = token.Line
              Start = token.Start
              Length = token.Length
              Text = text.Substring(token.Start, token.Length) })
