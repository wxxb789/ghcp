namespace Ghcp.Harness

module Repo =

    open System
    open System.IO

    [<Literal>]
    let SolutionFileName = "Ghcp.slnx"

    let harnessLocation () : string =
        let sourceDirectory = Path.GetFullPath __SOURCE_DIRECTORY__

        if Directory.Exists sourceDirectory then
            sourceDirectory
        else
            Path.GetFullPath AppContext.BaseDirectory

    let tryFindRootFrom (startDirectory: string) : string option =
        let rec walk (directory: string) =
            if File.Exists(Path.Combine(directory, SolutionFileName)) then
                Some(Path.GetFullPath directory)
            else
                match Directory.GetParent directory with
                | null -> None
                | parent -> walk parent.FullName

        walk (Path.GetFullPath startDirectory)

    let tryFindRoot () : string option =
        match tryFindRootFrom (harnessLocation ()) with
        | Some root -> Some root
        | None -> tryFindRootFrom Environment.CurrentDirectory

    let repoRoot () : string =
        match tryFindRoot () with
        | Some root -> root
        | None -> failwithf "could not locate '%s' above '%s'" SolutionFileName (harnessLocation ())

    let lineCount (path: string) : int =
        let text = File.ReadAllText path
        let mutable count = 0

        for character in text do
            if character = '\n' then
                count <- count + 1

        if text.Length > 0 && not (text.EndsWith('\n')) then
            count + 1
        else
            count

    let gitLines (root: string) (arguments: string list) : string list =
        let result = Proc.runCaptureIn root "git" arguments

        if result.ExitCode <> 0 then
            failwithf "git %s failed (%d): %s" (String.concat " " arguments) result.ExitCode (Output.combined result.Stdout result.Stderr)

        Output.nonEmptyLines result.Stdout |> Array.toList

    let headSha (root: string) : string =
        gitLines root [ "rev-parse"; "HEAD" ]
        |> List.tryHead
        |> Option.defaultValue "unknown"

    let isDirty (root: string) : bool =
        not (gitLines root [ "status"; "--porcelain"; "--untracked-files=no" ]).IsEmpty

    let shortSha (root: string) : string =
        gitLines root [ "rev-parse"; "--short"; "HEAD" ]
        |> List.tryHead
        |> Option.defaultValue "unknown"
