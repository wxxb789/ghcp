namespace Ghcp.Harness

module FileTypeGuard =

    open System
    open System.IO

    type FileTypeFinding =
        { Rule: string
          Path: string
          Line: int
          Message: string }

    let private scriptExtensions = [ ".sh"; ".ps1"; ".mjs"; ".cjs"; ".js" ]

    let private generatedDirectories = [ "bin"; "obj"; "node_modules"; "artifacts" ]

    /// Fixture trees deliberately contain rejected shapes (a script, a generated `bin/` file) and are
    /// exercised through their own root, so their relative paths never carry this prefix.
    let private isFixtureData (normalized: string) : bool =
        normalized.StartsWith(".harness/fixtures/", StringComparison.OrdinalIgnoreCase)

    let scanPaths (paths: string list) : FileTypeFinding list =
        let findings = ResizeArray<FileTypeFinding>()

        for path in paths do
            let normalized = path.Replace('\\', '/')

            if not (isFixtureData normalized) then
                let segments = normalized.Split('/')
                let extension = Path.GetExtension normalized

                if
                    not (String.IsNullOrEmpty extension)
                    && scriptExtensions
                       |> List.exists (fun candidate -> String.Equals(candidate, extension, StringComparison.OrdinalIgnoreCase))
                then
                    findings.Add
                        { Rule = "FT.script"
                          Path = normalized
                          Line = 0
                          Message = sprintf "%s scripts are not allowed; automation is F#" extension }

                let directories = if segments.Length > 1 then segments.[0 .. segments.Length - 2] else [||]

                let generatedDirectory =
                    directories
                    |> Array.tryFind (fun segment ->
                        generatedDirectories
                        |> List.exists (fun candidate -> String.Equals(candidate, segment, StringComparison.OrdinalIgnoreCase)))

                match generatedDirectory with
                | Some segment ->
                    findings.Add
                        { Rule = "FT.generated-directory"
                          Path = normalized
                          Line = 0
                          Message = sprintf "generated directory %s must not be tracked" segment }
                | None ->
                    if normalized.StartsWith("ui/dist/", StringComparison.OrdinalIgnoreCase) then
                        findings.Add
                            { Rule = "FT.generated-directory"
                              Path = normalized
                              Line = 0
                              Message = "ui/dist is generated output and must not be tracked" }

        findings
        |> Seq.sortBy (fun finding -> finding.Path, finding.Rule)
        |> Seq.toList

    let scan (root: string) : FileTypeFinding list =
        scanPaths (Repo.trackedFiles root)
