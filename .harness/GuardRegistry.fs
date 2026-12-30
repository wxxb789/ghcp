namespace Ghcp.Harness

module GuardRegistry =

    open System

    type GuardFinding =
        { Rule: string
          Path: string
          Line: int
          Message: string }

    /// Guards that share the `Rule -> Path -> Line` finding shape and can run against any tree root.
    let fixtureNames : string list =
        [ "loc-guard"
          "naming-guard"
          "platform-guard"
          "slice-deps-guard"
          "workflow-guard"
          "filetype-guard"
          "lockfile-guard"
          "dependency-guard"
          "secret-log-guard"
          "trust-guard"
          "egress-guard"
          "evidence-guard"
          "deprecated-field-guard"
          "scrape-guard"
          "banned-api" ]

    let names = fixtureNames @ [ "source-literal-guard" ]

    let private ofNaming (rule: string) (path: string) (line: int) (message: string) : GuardFinding =
        { Rule = rule
          Path = path
          Line = line
          Message = message }

    let private ofHost (finding: HostFinding) : GuardFinding =
        { Rule = finding.Rule
          Path = finding.Path
          Line = finding.Line
          Message = finding.Message }

    let deprecatedFindings (findings: DeprecatedFieldGuard.DeprecatedFinding list) : GuardFinding list =
        findings |> List.map (fun finding -> ofNaming finding.Rule finding.Path finding.Line finding.Message)

    let private scanCore (root: string) (guard: string) includeTracked (batch: Map<string, HostFinding list>) : GuardFinding list =
        let scanHost () =
            match batch.TryFind guard with
            | Some findings -> findings |> List.map ofHost
            | None -> AnalyzerHost.scan root guard |> List.map ofHost
        match guard with
        | "loc-guard" ->
            LocGuard.scan root
            |> List.map (fun finding -> ofNaming finding.Rule finding.Path 0 (sprintf "%d lines: %s" finding.LineCount finding.Message))
        | "naming-guard" ->
            NamingGuard.scan root
            |> List.map (fun finding -> ofNaming finding.Rule finding.Path finding.Line finding.Message)
        | "platform-guard" -> scanHost ()
        | "slice-deps-guard" ->
            SliceDepsGuard.scan root
            |> List.map (fun finding -> ofNaming finding.Rule finding.Path finding.Line finding.Message)
        | "workflow-guard" ->
            WorkflowGuard.scan root
            |> List.map (fun finding -> ofNaming finding.Rule finding.Path finding.Line finding.Message)
        | "filetype-guard" ->
            FileTypeGuard.scan root
            |> List.map (fun finding -> ofNaming finding.Rule finding.Path finding.Line finding.Message)
        | "lockfile-guard" ->
            LockfileGuard.scan root
            |> List.map (fun finding -> ofNaming finding.Rule finding.Path finding.Line finding.Message)
        | "dependency-guard" ->
            scanHost ()
            @ (if includeTracked then
                   DependencyGuard.trackedFindings root
                   |> List.map (fun finding -> ofNaming finding.Rule finding.Path finding.Line finding.Message)
               else [])
        | "secret-log-guard"
        | "trust-guard" -> scanHost ()
        | "egress-guard" ->
            EgressGuard.scan root
            |> List.map (fun finding -> ofNaming finding.Rule finding.Path finding.Line finding.Message)
        | "scrape-guard" ->
            AnalyzerHost.scan root "scrape-guard" |> List.map ofHost
        | "banned"
        | "banned-api" -> scanHost ()
        | "evidence-guard" ->
            EvidenceGuard.scan root
            |> List.map (fun finding -> ofNaming finding.Rule finding.Path finding.Line finding.Message)
        | "deprecated-field-guard" ->
            (DeprecatedFieldGuard.scan root).Findings |> deprecatedFindings
        | other -> failwithf "unknown guard: %s (expected one of: %s)" other (String.Join(", ", names))

    let scan root guard = scanCore root guard true Map.empty

    /// One-line scope note for the gate report, so a zero-finding pass still shows what was scanned.
    let private summary (root: string) (guard: string) : string =
        match guard with
        | "loc-guard" -> sprintf "%d source files" (LocGuard.enumerateSourceFiles root |> List.length)
        | "naming-guard" -> sprintf "%d C# files" (NamingGuard.projectFiles root |> List.length)
        | "trust-guard" -> AnalyzerHost.summary root "trust-guard"
        | "platform-guard" -> AnalyzerHost.summary root "platform-guard"
        | "secret-log-guard" -> AnalyzerHost.summary root "secret-log-guard"
        | "dependency-guard" -> AnalyzerHost.summary root "dependency-guard"
        | "egress-guard" -> sprintf "%d files under tests/" (Repo.enumerateSourceFiles root [ "tests" ] [ ".csproj" ] |> List.length)
        | "scrape-guard" -> "F# harness sources"
        | "banned"
        | "banned-api" -> "banned API suppressions and symbols"
        | "evidence-guard" -> EvidenceGuard.summary root
        | "deprecated-field-guard" -> DeprecatedFieldGuard.summary root
        | _ -> ""

    let evaluateBatch batch root guard : GuardFinding list * string =
        match guard with
        | "source-literal-guard" ->
            let report = SourceLiteralGuard.inspect root
            (report.Findings |> Array.toList |> List.map (fun finding -> ofNaming finding.Rule finding.Path finding.Line finding.Message)),
            SourceLiteralGuard.summary report
        | _ -> scanCore root guard true batch, summary root guard

    let evaluate root guard = evaluateBatch Map.empty root guard

    let format (finding: GuardFinding) : string =
        sprintf "%s %s:%d %s" finding.Rule finding.Path finding.Line finding.Message

    let writeFindings (writer: Text.Json.Utf8JsonWriter) (findings: GuardFinding seq) =
        writer.WriteStartArray("findings")
        for finding in findings do
            HostJson.writeFinding writer finding.Rule finding.Path finding.Line finding.Message
        writer.WriteEndArray()

    let formatJson findings =
        HostJson.encode (fun writer ->
            writer.WriteStartObject()
            writer.WriteNumber("schema", 1)
            writeFindings writer findings
            writer.WriteEndObject())

    let writeJson (root: string) path (json: string) =
        match path with
        | None -> Console.Out.WriteLine json
        | Some value ->
            let fullPath = IO.Path.GetFullPath(value, root)
            IO.Directory.CreateDirectory(Repo.parentDirectory fullPath) |> ignore
            IO.File.WriteAllText(fullPath, json + "\n")

    /// Fixture trees are untracked, so `filetype-guard` scans the tree instead of `git ls-files` there.
    let scanTree (root: string) (guard: string) : GuardFinding list =
        if guard = "filetype-guard" then
            FileTypeGuard.scanPaths(Repo.treeFiles root)
            |> List.map (fun finding -> ofNaming finding.Rule finding.Path finding.Line finding.Message)
        elif guard = "deprecated-field-guard" then
            (DeprecatedFieldGuard.scanWith root (Repo.treeFiles root)).Findings |> deprecatedFindings
        elif guard = "lockfile-guard" then
            // Restore must not create assets inside the committed input tree. The isolated tree uses
            // the same SDK pin as the real gate, not whichever SDK happens to be installed globally.
            let temp = IO.Directory.CreateTempSubdirectory("ghcp-lockfile-fixture-").FullName

            try
                for path in Repo.treeFiles root do
                    let target = IO.Path.Combine(temp, path)
                    IO.Directory.CreateDirectory(Repo.parentDirectory target) |> ignore
                    IO.File.Copy(IO.Path.Combine(root, path), target)

                let sdk = IO.Path.Combine(temp, "global.json")
                if not (IO.File.Exists sdk) then
                    IO.File.Copy(IO.Path.Combine(Repo.repoRoot (), "global.json"), sdk)

                // Only these fixed, RID-independent self-test overlays need representative cells.
                // Any new fixture (including a RID-dependent one) defaults to the full matrix.
                let neutralOnly =
                    [ "pass"; "fail-il-nowarn"; "fail-missing-lock"; "fail-nowarn-entity"
                      "fail-nowarn-il2121-raw"; "fail-nowarn-indirection"; "fail-nowarn-lowercase"
                      "fail-nowarn-multiline"; "fail-project-reference"; "fail-testhost-lock"
                      "fail-testhost-props"; "fail-testhost"; "fail-trim-suppression" ]
                let matrix =
                    if List.contains (IO.Path.GetFileName root) neutralOnly then [ "Debug", ""; "Release", "" ]
                    else MsBuild.securityMatrix
                LockfileGuard.scanMatrix temp matrix
                |> List.map (fun finding -> ofNaming finding.Rule finding.Path finding.Line finding.Message)
            finally
                IO.Directory.Delete(temp, recursive = true)
        else
            match FixtureFamilies.scan root guard with
            | Some findings -> findings |> List.map ofHost
            | None -> scanCore root guard false Map.empty
