namespace Ghcp.Harness

module GitZ =

    open System

    /// NUL-separated `git ls-files -z` records as repository-relative paths.
    let records (output: GitZOutput) : RepoPath list =
        (GitZOutput.value output).Split([| '\000' |], StringSplitOptions.RemoveEmptyEntries)
        |> Array.map RepoPath.wrap
        |> Array.toList
