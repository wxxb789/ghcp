namespace Ghcp.Harness

/// Self-test cases for the changed harness, test and tool sources: the hand-committed 0007b file list
/// carries one path per source file derived from the goal's
/// `git diff --name-only -z --diff-filter=AM <merge-base> HEAD` rule, and each case proves the file is
/// an enumerated parser-rule source so the typed guard scans cover it.
module SelfTestParsersOnly =

    open System
    open System.IO
    open System.Text.Json

    let private files (root: string) : string list =
        let path = Path.Combine(root, "docs", "evidence", "0007b-real-request-corpus", "selftest-parsers-only.json")

        if not (File.Exists path) then
            []
        else
            use document = JsonDocument.Parse(File.ReadAllBytes path)

            document.RootElement.EnumerateArray()
            |> Seq.choose (fun item -> item.GetString() |> Option.ofObj)
            |> Seq.sortWith (fun left right -> String.CompareOrdinal(left, right))
            |> List.ofSeq

    let cases (root: string) : (string * Lazy<bool * string>) list =
        let scanned =
            lazy (
                Repo.enumerateSourceFiles root [ ".harness"; "tests"; "tools" ] [ ".fs"; ".fsi"; ".fsx"; ".cs" ]
                |> Set.ofList)

        [ for file in files root ->
              "parsers-only." + file,
              lazy (
                  let listed = scanned.Value |> Set.contains file
                  let exists = File.Exists(Path.Combine(root, file))
                  exists && listed, if listed then "enumerated parser-rule source" else "not an enumerated parser-rule source: " + file) ]
