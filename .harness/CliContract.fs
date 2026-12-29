namespace Ghcp.Harness

module CliContract =

    open System
    open System.IO
    open System.Text.Json
    open System.Text.Json.Nodes

    let private toolProject = "tools/Ghcp.ContractExport/Ghcp.ContractExport.csproj"

    let execute (root: string) (check: bool) (directory: string option) : ProcCapture =
        let arguments =
            [ yield "--cli"
              if check then yield "--check"
              match directory with
              | Some value ->
                  yield "--dir"
                  yield value
              | None -> () ]

        Proc.runCapture root DotNet.environment (Some(TimeSpan.FromMinutes(10.0))) "dotnet"
            ([ "run"; "--project"; toolProject; "-c"; "Release"; "--no-restore"; "--" ] @ arguments)

    let run (root: string) (check: bool) (directory: string option) : int =
        let result = execute root check directory
        if result.Stdout.Length > 0 then Console.Out.Write result.Stdout
        if result.Stderr.Length > 0 then Console.Error.Write result.Stderr
        result.ExitCode

    let cleanCase (root: string) : bool * string =
        let result = execute root true None
        let passed = result.ExitCode = 0 && String.IsNullOrWhiteSpace result.Stdout
        let detail =
            sprintf "repo exit=%d%s" result.ExitCode (if String.IsNullOrWhiteSpace result.Stderr then "" else "; " + result.Stderr)
        passed, detail

    let driftCase (root: string) : bool * string =
        let directory = Directory.CreateTempSubdirectory("ghcp-cli-contract-drift-")

        try
            let contract = Path.Combine(root, "contract", "cli")
            let target = "debug.schema.json"
            for file in Directory.EnumerateFiles(contract, "*.schema.json") do
                File.Copy(file, Path.Combine(directory.FullName, Path.GetFileName file))

            let targetPath = Path.Combine(directory.FullName, target)
            let parsed = JsonNode.Parse(File.ReadAllText targetPath)
            if isNull parsed then failwith "debug schema did not parse"
            let node = parsed
            node.["title"] <- JsonValue.Create("debug.drifted")
            let options = JsonSerializerOptions(WriteIndented = true)
            let mutated = node.ToJsonString(options)
            File.WriteAllText(targetPath, mutated)

            let drift = execute root true (Some directory.FullName)
            let located =
                drift.ExitCode <> 0
                && (drift.Stdout = target || drift.Stdout = target + Environment.NewLine)
            let unchanged = File.ReadAllText targetPath = mutated
            let repo = execute root true None
            let passed = located && unchanged && repo.ExitCode = 0
            let detail =
                sprintf
                    "drift exit=%d named=%b unchanged=%b; repo exit=%d%s%s"
                    drift.ExitCode
                    located
                    unchanged
                    repo.ExitCode
                    (if String.IsNullOrWhiteSpace drift.Stdout then "" else "; drift " + drift.Stdout)
                    (if String.IsNullOrWhiteSpace repo.Stderr then "" else "; repo stderr " + repo.Stderr)
            passed, detail
        finally
            if Directory.Exists directory.FullName then
                Directory.Delete(directory.FullName, recursive = true)
