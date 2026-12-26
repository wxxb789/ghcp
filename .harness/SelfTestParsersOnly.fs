namespace Ghcp.Harness

/// Self-test cases for the changed harness, test and tool sources: each file derived from the goal's
/// `git diff --name-only -z --diff-filter=AM <merge-base> HEAD` rule must be an enumerated parser-rule
/// source file, so the typed guard scans (`scrape-guard` for F#, `banned-api` for C#) cover it.
module SelfTestParsersOnly =

    open System
    open System.IO

    let private isSource (path: string) =
        let extension = Path.GetExtension path
        extension = ".fs" || extension = ".fsi" || extension = ".fsx" || extension = ".cs"

    let private changedSources (root: string) : string list =
        try
            let baseInfo = EvidenceLifecycle.resolveBase root

            match baseInfo.MergeBase with
            | Some baseCommit ->
                let result =
                    Proc.runCapture
                        root
                        Repo.cleanGitEnvironment
                        (Some(TimeSpan.FromSeconds 30.0))
                        "git"
                        [ "diff"; "--name-only"; "-z"; "--diff-filter=AM"; "--no-renames"; baseCommit; "HEAD"; "--"; ".harness"; "tests"; "tools" ]

                if result.ExitCode <> 0 then
                    []
                else
                    GitZ.records (GitZOutput.fromCapture result)
                    |> List.map RepoPath.value
                    |> List.filter isSource
                    |> List.sortWith (fun left right -> String.CompareOrdinal(left, right))
            | None -> []
        with _ -> []

    let cases (root: string) : (string * Lazy<bool * string>) list =
        let files = changedSources root
        let scanned =
            lazy (
                Repo.enumerateSourceFiles root [ ".harness"; "tests"; "tools" ] [ ".fs"; ".fsi"; ".fsx"; ".cs" ]
                |> Set.ofList)

        [ for file in files ->
              "parsers-only." + file,
              lazy (
                  let listed = scanned.Value |> Set.contains file
                  let exists = File.Exists(Path.Combine(root, file))
                  exists && listed, if listed then "enumerated parser-rule source" else "not an enumerated parser-rule source: " + file) ]
