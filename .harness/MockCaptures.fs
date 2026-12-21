namespace Ghcp.Harness

/// Mock capture layout shared by `test`, `smoke`, the gate scanner and the deprecated-field guard.
module MockCaptures =

    open System
    open System.IO

    let directory (root: string) : string = Path.Combine(root, "artifacts", "mock-captures")

    let runsDirectory (root: string) : string = Path.Combine(directory root, "runs")

    /// Allocates a fresh capture directory for one gate or CLI invocation so stale files from old or
    /// renamed suites can neither fail the scan nor mask missing coverage.
    let createRun (root: string) : string =
        let run = Path.Combine(runsDirectory root, Guid.NewGuid().ToString("N"))
        Directory.CreateDirectory run |> ignore
        run

    let testDirectory (run: string) : string = Path.Combine(run, "test")

    let suiteDirectory (run: string) (project: string) : string =
        Path.Combine(testDirectory run, Path.GetFileNameWithoutExtension project)

    let smokeDirectory (run: string) : string = Path.Combine(run, "smoke")

    let internal pathParts (path: string) : string * string list =
        let rec collect path parts =
            if String.IsNullOrEmpty path then
                "", parts
            else
                match Path.GetDirectoryName path with
                | null -> path, parts
                | parent -> collect parent (Path.GetFileName path :: parts)

        collect path []

    /// Diagnostic paths use forward slashes even when the captures are on Windows.
    let internal displayPath (path: string) : string =
        let root, parts = pathParts path

        let prefix =
            match root with
            | "\\" -> "/"
            | "" | "/" -> root
            | _ when Path.IsPathFullyQualified root ->
                let location = Uri root
                let localPath = Uri.UnescapeDataString location.AbsolutePath
                if location.IsUnc then "//" + location.Host + localPath else localPath
            | _ -> root

        let suffix = String.concat "/" parts

        if not parts.IsEmpty && prefix.Length > 0 && not (Path.EndsInDirectorySeparator prefix) then
            String.Concat(prefix, "/", suffix)
        else
            prefix + suffix
