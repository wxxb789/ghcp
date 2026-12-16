namespace Ghcp.Harness

module BenchMicro =

    open System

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

            // Inherits the parent environment; the audit needs a reachable vulnerability feed, which
            // benchmark hosts may lack (0001 evidence), so keep the restore off that feed.
            let result =
                Proc.runCapture
                    root
                    [ ("NuGetAudit", Some "false") ]
                    (Some(TimeSpan.FromMinutes 60.0))
                    "dotnet"
                    arguments

            if not (String.IsNullOrEmpty result.Stdout) then
                Console.Out.Write result.Stdout

            if not (String.IsNullOrEmpty result.Stderr) then
                Console.Error.Write result.Stderr

            result.ExitCode
