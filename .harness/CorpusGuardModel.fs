namespace Ghcp.Harness

/// The vocabulary `corpus-guard` shares across its four checks: the finding and report types, plus the path
/// helpers that decide what a request file is. Split from `CorpusGuard.fs` to keep every harness file under the
/// 800-line bound.
module CorpusGuardModel =

    open System
    open System.IO
    open CorpusJson
    open CorpusRedaction

    /// No generated equality or comparison: their synthesised members read every field back, and the guard's
    /// message is written once and never read in corpus code.
    [<NoEquality; NoComparison>]
    type Finding =
        { Rule: string
          Path: string
          Pointer: string
          Message: string }

    type Report =
        { RealUnique: int
          AllUnique: int
          Files: int
          Findings: Finding list }

    let corpusDirectory (root: string) =
        Path.Combine(root, "tests", "Ghcp.CodecTests", "Fixtures", "Corpus")

    let finding rule path pointer message =
        { Rule = rule
          Path = path
          Pointer = pointer
          Message = message }

    let relative (corpus: string) (path: string) =
        PathText.relative (RepoPath.wrap corpus) (RepoPath.wrap path)

    /// Sidecars are `x.meta.json`, `x.oracle.json` and `x.out.chat.json`: decide on the path extensions, which
    /// `System.IO.Path` reports, instead of scanning the file name for a suffix.
    let isSidecar (path: string) =
        let stem = Path.GetFileNameWithoutExtension path
        let outer = Path.GetExtension stem

        String.Equals(outer, ".meta", StringComparison.Ordinal)
        || String.Equals(outer, ".oracle", StringComparison.Ordinal)
        || (String.Equals(outer, ".chat", StringComparison.Ordinal)
            && String.Equals(Path.GetExtension(Path.GetFileNameWithoutExtension stem), ".out", StringComparison.Ordinal))

    let requestFiles (directory: string) =
        if Directory.Exists directory then
            Directory.EnumerateFiles(directory, "*.json", SearchOption.AllDirectories)
            |> Seq.filter (fun path -> not (isSidecar path))
            |> Seq.sortWith (fun left right -> String.CompareOrdinal(left, right))
            |> List.ofSeq
        else
            []

    let allCorpusFiles (corpus: string) =
        Directory.EnumerateFiles(corpus, "*", SearchOption.AllDirectories)
        |> Seq.map (relative corpus)
        |> Seq.sortWith (fun left right -> String.CompareOrdinal(left, right))
        |> List.ofSeq

    let distinctDigests (paths: string list) =
        paths |> List.map (fun path -> sha256 (File.ReadAllBytes path)) |> List.distinct |> List.length
