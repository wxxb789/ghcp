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
            let filterArgument =
                filter
                |> Option.filter (fun value -> not (String.IsNullOrWhiteSpace value))
                |> Option.defaultValue "*"

            let arguments =
                [ "run"
                  "--project"
                  project
                  "-c"
                  "Release"
                  "--"
                  "--filter"
                  filterArgument ]
                @ (match jobName with
                   | Some name -> [ "--job"; name ]
                   | None -> [])

            // Inherits the parent environment unchanged. A benchmark host that cannot reach the audit feed
            // passes NuGetAudit=false itself; committing that workaround would switch the audit off in CI too.
            let result =
                Proc.runCapture
                    root
                    []
                    (Some(TimeSpan.FromMinutes 60.0))
                    "dotnet"
                    arguments

            if not (String.IsNullOrEmpty result.Stdout) then
                Console.Out.Write result.Stdout

            if not (String.IsNullOrEmpty result.Stderr) then
                Console.Error.Write result.Stderr

            if
                result.ExitCode = 0
                && filter.IsSome
                && not (String.IsNullOrWhiteSpace filter.Value)
            then
                let resultsDirectory = Path.Combine(root, "BenchmarkDotNet.Artifacts", "results")
                let hasReport =
                    Directory.Exists resultsDirectory
                    && (Directory.EnumerateFiles(resultsDirectory, "*-report-full-compressed.json", SearchOption.AllDirectories)
                        |> Seq.isEmpty
                        |> not)

                if not hasReport then
                    Console.Out.WriteLine(sprintf "0 cases matched filter '%s'" filter.Value)
                    1
                else
                    result.ExitCode
            else
                result.ExitCode
