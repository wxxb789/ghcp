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

    let private countIlWarnings (result: Proc.ProcessResult) : int =
        Output.nonEmptyLines (Output.combined result.Stdout result.Stderr)
        |> Array.filter (fun line ->
            line.Contains(": warning IL", StringComparison.Ordinal)
            || line.Contains(": error IL", StringComparison.Ordinal))
        |> Array.length

    let publishProjects (root: string) (rid: string) (projects: string list) : PublishArtifact list =
        let output = outputDirectory root rid
        Directory.CreateDirectory output |> ignore

        let restore = DotNet.restore root

        if restore.ExitCode <> 0 then
            failwithf
                "restore failed (%d):%s%s"
                restore.ExitCode
                Environment.NewLine
                (String.Join(Environment.NewLine, Output.failLines (Output.combined restore.Stdout restore.Stderr)))

        projects
        |> List.map (fun project ->
            let result = DotNet.publish root project rid output

            if result.ExitCode <> 0 then
                failwithf
                    "publish %s failed (%d):%s%s"
                    project
                    result.ExitCode
                    Environment.NewLine
                    (String.Join(Environment.NewLine, Output.failLines (Output.combined result.Stdout result.Stderr)))

            let ilWarnings = countIlWarnings result

            if ilWarnings > 0 then
                failwithf "publish %s reported %d IL warning(s)" project ilWarnings

            let executable = Path.Combine(output, executableName project + Host.executableSuffix())

            if not (File.Exists executable) then
                failwithf "published executable missing: %s" executable

            { Project = project
              Executable = executable
              Bytes = FileInfo(executable).Length
              IlWarnings = ilWarnings })

    /// Reuses a previous `publish` output for the same RID instead of linking the AOT binaries again.
    let reusableArtifacts (root: string) (rid: string) (projects: string list) : PublishArtifact list =
        let output = outputDirectory root rid

        projects
        |> List.map (fun project ->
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
        let result =
            Proc.runCaptureIn (Path.GetDirectoryName executable) executable [ "--version" ]

        result.ExitCode

    let uiEmbedded (root: string) : bool =
        Directory.Exists(Path.Combine(root, "artifacts", "ui"))

    let megabytes (bytes: int64) : float = float bytes / (1024.0 * 1024.0)
