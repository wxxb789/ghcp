namespace Ghcp.Harness

module ScanParityRules =

    open System
    open System.IO
    open System.Text.Json
    open Microsoft.CodeAnalysis
    open Microsoft.CodeAnalysis.CSharp

    let private isComment (trivia: SyntaxTrivia) : bool =
        match trivia.Kind() with
        | SyntaxKind.SingleLineCommentTrivia
        | SyntaxKind.MultiLineCommentTrivia
        | SyntaxKind.SingleLineDocumentationCommentTrivia
        | SyntaxKind.MultiLineDocumentationCommentTrivia -> true
        | _ -> false

    let private isCommentLine (tree: SyntaxTree) (line: int) : bool =
        let source = tree.GetText()
        if line < 1 || line > source.Lines.Count then
            false
        else
            let span = source.Lines.[line - 1].Span
            let node = tree.GetRoot()
            let trivia = node.DescendantTrivia() |> Seq.filter (fun item -> item.Span.OverlapsWith span)
            let mutable hasComment = false

            let onlyCommentsAndWhitespace =
                trivia
                |> Seq.forall (fun item ->
                    if isComment item then
                        hasComment <- true
                        true
                    else
                        item.IsKind(SyntaxKind.WhitespaceTrivia) || item.IsKind(SyntaxKind.EndOfLineTrivia))

            // With only a line (no column) in the old finding, mixed code/comment lines cannot prove an exception.
            onlyCommentsAndWhitespace
            && hasComment
            && not (node.DescendantTokens() |> Seq.exists (fun token -> token.Span.OverlapsWith span))

    let private sourcePath (root: string) (path: string) : string option =
        let comparison =
            if OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() then StringComparison.OrdinalIgnoreCase
            else StringComparison.Ordinal

        let rec withinRoot (directory: DirectoryInfo) =
            not (isNull directory)
            && (String.Equals(root, directory.FullName, comparison) || withinRoot directory.Parent)

        if Path.IsPathRooted path || not (String.Equals(Path.GetExtension path, ".cs", comparison)) then
            None
        else
            let file = FileInfo(Path.GetFullPath(path, root))
            if file.Exists && withinRoot file.Directory then Some file.FullName else None

    let run (inputPath: string) (outputPath: string) : int =
        use input = File.OpenRead inputPath
        use document = JsonDocument.Parse input
        let root = document.RootElement
        let oldRoot = root.GetProperty("oldRoot").GetString() |> Path.TrimEndingDirectorySeparator
        let requests =
            [ for item in root.GetProperty("lines").EnumerateArray() ->
                  item.GetProperty("path").GetString(), item.GetProperty("line").GetInt32() ]

        use output = File.Create outputPath
        use writer = new Utf8JsonWriter(output)
        writer.WriteStartObject()
        writer.WriteStartArray("comments")

        for path, lines in List.groupBy fst requests do
            match sourcePath oldRoot path with
            | None -> ()
            | Some fullPath ->
                let tree = CSharpSyntaxTree.ParseText(File.ReadAllText fullPath, CSharpParseOptions(LanguageVersion.Preview), fullPath)
                for _, line in lines do
                    if isCommentLine tree line then
                        writer.WriteStartObject()
                        writer.WriteString("path", path)
                        writer.WriteNumber("line", line)
                        writer.WriteEndObject()

        writer.WriteEndArray()
        writer.WriteEndObject()
        0
