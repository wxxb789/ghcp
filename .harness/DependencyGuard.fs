namespace Ghcp.Harness

module DependencyGuard =

    open System.IO
    open System

    type Finding =
        { Rule: string
          Path: string
          Line: int
          Message: string }

    let binaryFindings (directory: string) : Finding list =
        let options = EnumerationOptions(RecurseSubdirectories = true, MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = enum<FileAttributes> 0)

        [ for pattern in [ "msalruntime*"; "microsoft.identity.client*" ] do
              for path in Directory.EnumerateFiles(directory, pattern, options) do
                  yield
                      { Rule = "DEPEND.prohibited-binary"
                        Path = PathText.relative (RepoPath.wrap directory) (RepoPath.wrap path)
                        Line = 0
                        Message = "prohibited published file name" } ]
        |> List.sortBy _.Path
