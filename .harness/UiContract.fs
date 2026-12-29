namespace Ghcp.Harness

/// The outcome of one `ui-contract` run (schema tool plus generated TypeScript comparison).
type UiContractResult =
    { ExitCode: int
      Stdout: string
      Stderr: string }

module UiContract =

    open System
    open System.IO
    open System.Text.Json
    open System.Text.Json.Nodes

    let private toolProject = "tools/Ghcp.ContractExport/Ghcp.ContractExport.csproj"
    let private defaultDirectory = "contract/dashboard"
    let private defaultTypeScript = "ui/src/lib/contract.generated.ts"

    // See Ui.fs: the version-check bypass and registry unsets are developer-host only.
    let private pnpmEnvironment =
        if not (String.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable "CI")) then
            []
        else
            [ "PNPM_CONFIG_PM_ON_FAIL", Some "ignore"
              "npm_config_registry", None
              "pnpm_config_registry", None ]

    let private schemaArguments (check: bool) (directory: string option) : string list =
        [ if check then yield "--check"
          match directory with
          | Some value ->
              yield "--dir"
              yield value
          | None -> () ]

    let private runSchemaTool (root: string) (arguments: string list) : ProcCapture =
        Proc.runCapture root DotNet.environment (Some(TimeSpan.FromMinutes(10.0))) "dotnet"
            ([ "run"; "--project"; toolProject; "-c"; "Release"; "--no-restore"; "--" ] @ arguments)

    /// Runs the programmatic generator; needs the standalone pnpm executable and `ui/node_modules`.
    let private generateTypeScript (root: string) (schemaDirectory: string) (output: string) : Result<string, string> =
        let uiDirectory = Path.Combine(root, "ui")

        if not (Directory.Exists(Path.Combine(uiDirectory, "node_modules"))) then
            Error "ui/node_modules is missing: run `dotnet fsi build.fsx -- ui` once (Node 24 LTS and standalone pnpm required)"
        else
            try
                let result =
                    Proc.runCapture
                        uiDirectory
                        pnpmEnvironment
                        (Some(TimeSpan.FromMinutes(5.0)))
                        "pnpm"
                        [ "run"; "contract:types"; "--schema-dir"; schemaDirectory; "--out"; output ]

                if result.ExitCode = 0 then
                    Ok result.Stdout
                else
                    Error(
                        sprintf
                            "contract:types exited %d: %s"
                            result.ExitCode
                            (Output.failLines (Output.combined result.Stdout result.Stderr) |> String.concat " | ")
                    )
            with ex ->
                Error ex.Message

    let private fullPath (root: string) (path: string) : string =
        if Path.IsPathRooted path then path else Path.GetFullPath(path, root)

    let private sameText (first: string) (second: string) : bool =
        File.Exists first
        && File.Exists second
        && String.Equals(File.ReadAllText first, File.ReadAllText second, StringComparison.Ordinal)

    /// `ui-contract [--check] [--dir <path>] [--ts <path>]`.
    ///
    /// Without `--check` it writes the schema snapshots with the C# exporter and then regenerates the
    /// TypeScript contract from those snapshots. With `--check` it compares both and prints one drifted
    /// path per line (schema names first, then the TypeScript path); it writes nothing in the repo.
    let execute (root: string) (check: bool) (directory: string option) (typeScript: string option) : UiContractResult =
        let tsPath = typeScript |> Option.defaultValue defaultTypeScript
        let resolvedSchema = fullPath root (directory |> Option.defaultValue defaultDirectory)
        let resolvedTs = fullPath root tsPath
        let schemaResult = runSchemaTool root (schemaArguments check directory)

        if not check then
            if schemaResult.ExitCode <> 0 then
                { ExitCode = schemaResult.ExitCode
                  Stdout = schemaResult.Stdout
                  Stderr = schemaResult.Stderr }
            else
                match generateTypeScript root resolvedSchema resolvedTs with
                | Error message ->
                    { ExitCode = 1
                      Stdout = schemaResult.Stdout
                      Stderr = schemaResult.Stderr + "ui-contract: " + message + Environment.NewLine }
                | Ok generationStdout ->
                    { ExitCode = 0
                      Stdout = schemaResult.Stdout + generationStdout
                      Stderr = schemaResult.Stderr }
        else
            let driftedSchemas = schemaResult.Stdout
            let temporary = Path.Combine(Path.GetTempPath(), sprintf "ghcp-ui-contract-%s.ts" (Guid.NewGuid().ToString("N")))

            try
                match generateTypeScript root resolvedSchema temporary with
                | Error message ->
                    { ExitCode = 1
                      Stdout = driftedSchemas
                      Stderr = schemaResult.Stderr + "ui-contract: " + message + Environment.NewLine }
                | Ok _ ->
                    let tsMatches = sameText resolvedTs temporary
                    let tsDrift = if tsMatches then "" else tsPath + Environment.NewLine
                    { ExitCode = (if driftedSchemas.Length > 0 || not tsMatches then 1 else 0)
                      Stdout = driftedSchemas + tsDrift
                      Stderr = schemaResult.Stderr }
            finally
                if File.Exists temporary then
                    File.Delete temporary

    let run (root: string) (check: bool) (directory: string option) (typeScript: string option) : int =
        let result = execute root check directory typeScript
        if result.Stdout.Length > 0 then Console.Out.Write result.Stdout
        if result.Stderr.Length > 0 then Console.Error.Write result.Stderr
        result.ExitCode

    /// `ui-contract.drift` self-test: schema drift (a temp snapshot copy) and TypeScript drift (a temp
    /// generated copy) are both reported, the temp copies stay untouched and the repo check stays green.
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
            node.["title"] <- JsonValue.Create("dashboard-overview.drifted") :> JsonNode
            let options = JsonSerializerOptions(WriteIndented = true)
            let mutated = node.ToJsonString(options)
            File.WriteAllText(targetPath, mutated)

            let schemaDrift = execute root true (Some directory.FullName) None
            let schemaLocated =
                schemaDrift.ExitCode <> 0
                && schemaDrift.Stdout = target + Environment.NewLine
            let schemaUnchanged = File.ReadAllText targetPath = mutated

            let canonicalTs = Path.Combine(root, "ui", "src", "lib", "contract.generated.ts")
            let temporaryTs = Path.Combine(directory.FullName, "contract.generated.ts")
            let tsDrift =
                if File.Exists canonicalTs then
                    File.Copy(canonicalTs, temporaryTs)
                    File.AppendAllText(temporaryTs, "// drifted" + Environment.NewLine)
                    let result = execute root true None (Some temporaryTs)
                    let located =
                        result.ExitCode <> 0
                        && result.Stdout = temporaryTs + Environment.NewLine
                    located, result
                else
                    false, { ExitCode = 1; Stdout = "missing " + canonicalTs; Stderr = "" }

            let tsLocated, tsResult = tsDrift
            let repo = execute root true None None
            let passed = schemaLocated && schemaUnchanged && tsLocated && repo.ExitCode = 0
            let detail =
                sprintf
                    "schema exit=%d named=%b unchanged=%b; ts exit=%d named=%b; repo exit=%d%s%s"
                    schemaDrift.ExitCode
                    schemaLocated
                    schemaUnchanged
                    tsResult.ExitCode
                    tsLocated
                    repo.ExitCode
                    (if String.IsNullOrWhiteSpace schemaDrift.Stdout then "" else "; schema drift " + schemaDrift.Stdout)
                    (if String.IsNullOrWhiteSpace repo.Stderr then "" else "; repo stderr " + repo.Stderr)
            passed, detail
        finally
            if Directory.Exists directory.FullName then
                Directory.Delete(directory.FullName, recursive = true)
