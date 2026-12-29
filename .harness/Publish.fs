namespace Ghcp.Harness

module Publish =

    open System
    open System.IO

    type PublishArtifact =
        { Project: string
          Executable: string
          Bytes: int64
          IlWarnings: int }

    let outputDirectory (root: string) (rid: string) : string =
        Path.Combine(root, "artifacts", "publish", rid)

    let private executableName (project: string) : string =
        match Path.GetFileNameWithoutExtension project with
        | "Ghcp" -> "ghcp"
        | "Ghcp.MockUpstream" -> "ghcp-mock"
        | "Ghcp.LoadClient" -> "ghcp-load"
        | other -> other

    let private projectOutput (outputBase: string) root rid project =
        if executableName project = "ghcp" then
            Path.Combine(outputBase, rid)
        else
            Path.Combine(root, "artifacts", "publish-tools", rid, executableName project)

    let private assertDependencyFree root directory =
        let failures = DependencyGuard.binaryFindings root directory
        if not failures.IsEmpty then
            failwithf "dependency-guard: %s" (failures |> List.map (fun finding -> finding.Path) |> String.concat ", ")

    let private countIlWarnings (result: Proc.ProcessResult) : int =
        Output.nonEmptyLines (Output.combined result.Stdout result.Stderr)
        |> Array.filter (fun line ->
            line.Contains(": warning IL", StringComparison.Ordinal)
            || line.Contains(": error IL", StringComparison.Ordinal))
        |> Array.length

    let private publishProjectsInto
        (outputBase: string)
        (properties: string list)
        (root: string)
        (rid: string)
        (projects: string list)
        : PublishArtifact list =
        let restore = DotNet.restore root
        Proc.requireSuccess "restore" restore

        projects
        |> List.map (fun project ->
            let output = projectOutput outputBase root rid project
            let staging = output + ".staging-" + Guid.NewGuid().ToString("N")
            Directory.CreateDirectory staging |> ignore
            try
                let result = DotNet.publishWith properties root project rid staging
                Proc.requireSuccess (sprintf "publish %s" project) result

                let ilWarnings = countIlWarnings result
                if ilWarnings > 0 then
                    failwithf "publish %s reported %d IL warning(s)" project ilWarnings

                assertDependencyFree root staging
                let name = executableName project
                let file = name + Host.executableSuffix()
                if not (File.Exists(Path.Combine(staging, file))) then
                    failwithf "published executable missing: %s" file

                let allowed = set [ file; name + ".pdb" ]
                let sidecars = set [ name + ".staticwebassets.endpoints.json"; file + ".dbg" ]
                let unexpected =
                    Directory.EnumerateFileSystemEntries staging
                    |> Seq.map Path.GetFileName
                    |> Seq.filter (fun entry ->
                        not (allowed.Contains entry || sidecars.Contains entry || entry = file + ".dSYM"))
                    |> Seq.toList
                if not unexpected.IsEmpty then
                    failwithf "unexpected publish entries for %s: %s" project (String.concat ", " unexpected)

                // An older layout or build may have left entries here; the target must hold exactly
                // this publish's allowed files, so start it clean.
                if Directory.Exists output then
                    Directory.Delete(output, recursive = true)
                Directory.CreateDirectory output |> ignore
                for candidate in allowed do
                    let source = Path.Combine(staging, candidate)
                    if File.Exists source then
                        File.Move(source, Path.Combine(output, candidate), true)

                assertDependencyFree root output
                for entry in Directory.EnumerateFileSystemEntries output do
                    if not (allowed.Contains(Path.GetFileName entry)) then
                        failwithf "unexpected entry in publish directory: %s" entry

                let executable = Path.Combine(output, file)
                if not (File.Exists executable) then
                    failwithf "published executable missing: %s" executable

                { Project = project
                  Executable = executable
                  Bytes = FileInfo(executable).Length
                  IlWarnings = ilWarnings }
            finally
                Directory.Delete(staging, recursive = true))

    let publishProjectsWith
        (properties: string list)
        (root: string)
        (rid: string)
        (projects: string list)
        : PublishArtifact list =
        publishProjectsInto (Path.Combine(root, "artifacts", "publish")) properties root rid projects

    /// Like `publishProjectsWith`, but the executables land under `outputBase` so a flavored build
    /// (the ui-e2e M365 seam) never replaces the normal `artifacts/publish/<rid>` output.
    let publishProjectsFor
        (outputBase: string)
        (properties: string list)
        (root: string)
        (rid: string)
        (projects: string list)
        : PublishArtifact list =
        publishProjectsInto outputBase properties root rid projects

    let publishProjects (root: string) (rid: string) (projects: string list) : PublishArtifact list =
        publishProjectsWith [] root rid projects

    /// Reuses a previous `publish` output for the same RID instead of linking the AOT binaries again.
    let reusableArtifacts (root: string) (rid: string) (projects: string list) : PublishArtifact list =
        projects
        |> List.map (fun project ->
            let output = projectOutput (Path.Combine(root, "artifacts", "publish")) root rid project
            let executable = Path.Combine(output, executableName project + Host.executableSuffix())

            if not (File.Exists executable) then
                failwithf "published executable missing: %s; run `build.fsx publish` first" executable

            { Project = project
              Executable = executable
              Bytes = FileInfo(executable).Length
              IlWarnings = 0 })

    let allProjects : string list =
        [ "src/Ghcp/Ghcp.csproj"
          "tools/Ghcp.MockUpstream/Ghcp.MockUpstream.csproj"
          "tools/Ghcp.LoadClient/Ghcp.LoadClient.csproj" ]

    let versionExitCode (executable: string) : int =
        let result = Proc.runCaptureIn (Repo.parentDirectory executable) executable [ "--version" ]

        result.ExitCode

    let uiEmbedded (root: string) : bool =
        Directory.Exists(Path.Combine(root, "artifacts", "ui"))

    let megabytes (bytes: int64) : float = float bytes / (1024.0 * 1024.0)
