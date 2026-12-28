namespace Ghcp.Harness

module UiContract =

    open System
    open System.IO
    open System.Text.Json
    open System.Text.Json.Nodes

    let private toolProject = "tools/Ghcp.ContractExport/Ghcp.ContractExport.csproj"

    let execute (root: string) (check: bool) (directory: string option) : int * string * string =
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

        result.ExitCode, result.Stdout, result.Stderr

    let run (root: string) (check: bool) (directory: string option) : int =
        let code, stdout, stderr = execute root check directory
        if stdout.Length > 0 then Console.Out.Write stdout
        if stderr.Length > 0 then Console.Error.Write stderr
        code

    let driftCase (root: string) : bool * string =
        let directory = Directory.CreateTempSubdirectory("ghcp-ui-contract-drift-")

        try
            let contract = Path.Combine(root, "contract", "dashboard")
            let target = "dashboard-overview.schema.json"
            for file in Directory.EnumerateFiles(contract, "*.schema.json") do
                File.Copy(file, Path.Combine(directory.FullName, Path.GetFileName file))

            let targetPath = Path.Combine(directory.FullName, target)
            let parsed = JsonNode.Parse(File.ReadAllText targetPath)
            if isNull parsed then failwith "dashboard-overview schema did not parse"
            let node = parsed
            node.["title"] <- JsonValue.Create("dashboard-overview.drifted")
            let options = JsonSerializerOptions(WriteIndented = true)
            File.WriteAllText(targetPath, node.ToJsonString(options))
            let mutated = File.ReadAllBytes targetPath

            let driftCode, driftOut, driftErr = execute root true (Some directory.FullName)
            let driftText = driftOut + driftErr
            let located = driftCode <> 0 && driftText.Contains(target, StringComparison.Ordinal)
            let unchanged = (File.ReadAllBytes(targetPath)).AsSpan().SequenceEqual(mutated.AsSpan())
            let repoCode, repoOut, repoErr = execute root true None
            let passed = located && unchanged && repoCode = 0
            let detail =
                sprintf
                    "drift exit=%d named=%b unchanged=%b; repo exit=%d%s%s"
                    driftCode
                    (driftText.Contains(target, StringComparison.Ordinal))
                    unchanged
                    repoCode
                    (if String.IsNullOrWhiteSpace(driftText) then "" else "; drift " + driftText.Trim())
                    (if String.IsNullOrWhiteSpace(repoErr) then "" else "; repo stderr " + repoErr.Trim())
            passed, detail
        finally
            if Directory.Exists directory.FullName then
                Directory.Delete(directory.FullName, recursive = true)
