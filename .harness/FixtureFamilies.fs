namespace Ghcp.Harness

open System
open System.Collections.Concurrent
open System.IO

/// Self-test fixture trees of one guard are one analyzer-host request: every plan lands in the same
/// evaluated cell, so the family's dependency compilations are built once instead of once per case.
/// Each tree keeps its own plan, its own cell visit and its own findings, so a case verdict is the
/// one a per-tree request produced.
module FixtureFamilies =

    let private pathComparison =
        if OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() then StringComparison.OrdinalIgnoreCase
        else StringComparison.Ordinal

    /// Guards whose fixture trees compile through the C# analyzer host, one plan per tree.
    let private hostGuards =
        set [ "platform-guard"; "dependency-guard"; "secret-log-guard"; "trust-guard"; "banned"; "banned-api" ]

    let private cache = ConcurrentDictionary<struct (string * string), Lazy<Map<string, HostFinding list>>>()

    /// Analyzer servers and restore caches belong to one invocation; a new one rescans the trees.
    let reset () = cache.Clear ()

    /// A member tree is keyed by its directory name, which is unique inside one family.
    let private key (directory: string) = Path.GetFileName(directory).ToLowerInvariant()

    /// The family's directory and one `(id, guard, scan root)` capture per member tree.
    let private family (repositoryRoot: string) (guard: string) =
        let directory = Path.Combine(repositoryRoot, ".harness", "fixtures", guard)

        if Directory.Exists directory then
            let captures =
                Directory.EnumerateDirectories directory
                |> Seq.sort
                |> Seq.map Path.GetFullPath
                |> Seq.map (fun tree -> key tree, guard, tree)
                |> Seq.toList

            Some(directory, captures)
        else
            None

    /// Findings for one fixture tree, or None when the tree is not a member of a batched family: the
    /// caller then falls back to the single-tree scan it used before batching.
    let scan (directory: string) (guard: string) : HostFinding list option =
        let directory = Path.GetFullPath directory

        if not (hostGuards.Contains guard) then
            None
        else
            match Repo.tryFindRootFrom directory with
            | None -> None
            | Some repositoryRoot ->
                match family repositoryRoot guard with
                | Some(familyDirectory, captures) when
                    String.Equals(Path.GetDirectoryName directory, familyDirectory, pathComparison)
                    ->
                    let trees =
                        cache.GetOrAdd(
                            struct (repositoryRoot, guard),
                            fun _ -> lazy (AnalyzerHost.scanPlans repositoryRoot ("fixture-batch:" + guard) captures)
                        ).Value

                    trees.TryFind (key directory)
                | _ -> None
