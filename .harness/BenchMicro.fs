namespace Ghcp.Harness

module BenchMicro =

    open System
    open System.IO

    let private project = "bench/Ghcp.Benchmarks/Ghcp.Benchmarks.csproj"

    let private jobParameter (job: string option) : Result<string option, string> =
        match job with
        | None -> Ok None
        | Some value ->
            match value.Trim().ToLowerInvariant() with
            | "dry" -> Ok(Some "Dry")
            | "short" -> Ok(Some "ShortRun")
            | "default" -> Ok None
            | other -> Error(sprintf "unknown --job '%s' (expected dry, short or default)" other)

    /// Runs the BenchmarkDotNet suite from the repo root and forwards its exit code.
    let run (root: string) (filter: string option) (job: string option) : int =
        match jobParameter job with
        | Error message ->
            Console.Error.WriteLine("bench micro: " + message)
            2
        | Ok jobName ->
            let artifacts = Path.Combine(root, "artifacts", "bench-micro", Guid.NewGuid().ToString("N"))

            let arguments =
                [ "run"
                  "--project"
                  project
                  "-c"
                  "Release"
                  "--"
                  "--artifacts"
                  artifacts
                  "--filter"
                  Option.defaultValue "*" filter ]
                @ (match jobName with
                   | Some name -> [ "--job"; name ]
                   | None -> [])

            // Inherits the parent environment unchanged. A benchmark host that cannot reach the audit feed
            // passes NuGetAudit=false itself; committing that workaround would switch the audit off in CI too.
            let result =
                DotNet.runWithRestore
                    root
                    []
                    (TimeSpan.FromMinutes 60.0)
                    project
                    "Release"
                    arguments

            if not (String.IsNullOrEmpty result.Stderr) then
                Console.Error.Write result.Stderr

            let resultsDirectory = Path.Combine(artifacts, "results")
            let hasReport () =
                Directory.Exists resultsDirectory
                && (Directory.EnumerateFiles(resultsDirectory, "*-report-full-compressed.json")
                    |> Seq.isEmpty
                    |> not)

            match filter with
            | Some value when result.ExitCode = 0 && not (hasReport ()) ->
                Console.Error.Write result.Stdout
                FilterOutcome.unmatched value
            | _ ->
                Console.Out.Write result.Stdout
                result.ExitCode
