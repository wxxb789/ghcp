namespace Ghcp.Harness

module PathText =

    open System
    open System.IO

    /// True when `path` resolves at or below `root`. Both paths are repo-relative or absolute paths;
    /// the check is path algebra only (`Path.GetRelativePath` plus a first-segment `..` test).
    let isUnder (root: RepoPath) (path: RepoPath) : bool =
        let relative = Path.GetRelativePath(RepoPath.value root, RepoPath.value path)

        if Path.IsPathRooted relative then
            false
        else
            let pieces =
                relative.Split([| Path.DirectorySeparatorChar; Path.AltDirectorySeparatorChar |], StringSplitOptions.RemoveEmptyEntries)

            not (pieces.Length > 0 && String.Equals(pieces.[0], "..", StringComparison.Ordinal))

    /// The `/`-separated segments of a repository-relative path.
    let segments (path: RepoPath) : string list =
        (RepoPath.value path).Split([| '/' |], StringSplitOptions.RemoveEmptyEntries)
        |> Array.toList

    /// `Path.GetRelativePath` with both platform separators normalized to `/`.
    let relative (root: RepoPath) (path: RepoPath) : string =
        let relative = Path.GetRelativePath(RepoPath.value root, RepoPath.value path)

        let pieces =
            relative.Split([| Path.DirectorySeparatorChar; Path.AltDirectorySeparatorChar |], StringSplitOptions.RemoveEmptyEntries)

        String.Join('/', pieces)
