namespace Ghcp.Harness

module UiContract =

    open System
    open System.IO
    open System.Text.Json
    open System.Text.Json.Nodes

    let private toolProject = "tools/Ghcp.ContractExport/Ghcp.ContractExport.csproj"

    let execute (root: string) (check: bool) (directory: string option) : ProcCapture =
        let arguments =
            [ if check then yield "--check"
              match directory with
              | Some value ->
                  yield "--dir"
                  yield value
              | None -> () ]

        let result =
            Proc.runCapture root DotNet.environment (Some(TimeSpan.FromMinutes(10.0))) "dotnet"
                ([ "run"; "--project"; toolProject; "-c"; "Release"; "--no-restore"; "--" ] @ arguments)

        result

    let run (root: string) (check: bool) (directory: string option) : int =
        let result = execute root check directory
        if result.Stdout.Length > 0 then Console.Out.Write result.Stdout
        if result.Stderr.Length > 0 then Console.Error.Write result.Stderr
        result.ExitCode

    let driftCase (root: string) : bool * string =
        let directory = Directory.CreateTempSubdirectory("ghcp-ui-contract-drift-")

        try
            let contract = Path.Combine(root, "contract", "dashboard")
            let target = "dashboard-overview.schema.json"
            for file in Directory.EnumerateFiles(contract, "*.schema.json") do
                File.Copy(file, Path.Combine(directory.FullName, Path.GetFileName file))

            let targetPath = Path.Combine(directory.FullName, target)
            let original = File.ReadAllText targetPath
            let parsed = JsonNode.Parse original
            if isNull parsed then failwith "dashboard-overview schema did not parse"
            let node = parsed
            node.["title"] <- JsonValue.Create("dashboard-overview.drifted")
            let options = JsonSerializerOptions(WriteIndented = true)
            let mutated = node.ToJsonString(options)
            File.WriteAllText(targetPath, mutated)

            let drift = execute root true (Some directory.FullName)
            let located =
                drift.ExitCode <> 0
                && drift.Stdout = target + Environment.NewLine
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
