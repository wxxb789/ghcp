namespace Ghcp.Harness

module Repo =

    open System
    open System.IO
    open System.IO.Enumeration
    open System.Security.AccessControl
    open System.Security.Principal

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

    let private excludedDirectorySegments =
        [ "obj/"; "bin/"; "node_modules/"; ".git/"; "artifacts/"; "TestResults/"; "BenchmarkDotNet.Artifacts/"; "ui/dist/" ]
        |> List.map (fun prefix -> prefix, "/" + prefix)

    let private isExcluded (relativePath: string) : bool =
        excludedDirectorySegments
        |> List.exists (fun (prefix, segment) ->
            relativePath.StartsWith(prefix, StringComparison.Ordinal)
            || relativePath.Contains(segment, StringComparison.Ordinal))
        || relativePath.StartsWith("bench/scenarios/", StringComparison.Ordinal)
        || relativePath.StartsWith(".harness/fixtures/", StringComparison.Ordinal)
        || (relativePath.StartsWith("tests/", StringComparison.Ordinal)
            && relativePath.Contains("/Fixtures/", StringComparison.Ordinal))

    /// Shared source selection policy for the LOC and naming guards.
    let enumerateSourceFiles (root: string) (areas: string list) (extensions: string list) : string list =
        let directories =
            if areas.IsEmpty then
                [ root ]
            else
                areas |> List.map (fun area -> Path.Combine(root, area)) |> List.filter Directory.Exists

        let relativePath path = Path.GetRelativePath(root, path).Replace('\\', '/')
        let options = EnumerationOptions(RecurseSubdirectories = true, AttributesToSkip = enum 0, IgnoreInaccessible = false)
        let enumerate directory =
            let files = FileSystemEnumerable<string>(directory, (fun entry -> entry.ToFullPath()), options)
            files.ShouldIncludePredicate <- fun entry -> not entry.IsDirectory
            // Apply the existing exclusions before descending into build outputs and fixture trees.
            files.ShouldRecursePredicate <- fun entry -> not (isExcluded (relativePath (entry.ToFullPath()) + "/"))
            files :> seq<string>

        directories
        |> Seq.collect enumerate
        |> Seq.filter (fun path -> extensions |> List.exists (fun extension -> path.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))
        |> Seq.map relativePath
        |> Seq.filter (isExcluded >> not)
        |> Seq.sort
        |> Seq.toList

    /// The same selection as `enumerateSourceFiles`, as nominal repository paths for `PathText`.
    let enumeratePaths (root: string) (areas: string list) (extensions: string list) : RepoPath list =
        enumerateSourceFiles root areas extensions |> List.map RepoPath.wrap

    let lineCount (path: string) : int =
        let pieces = (File.ReadAllText path).Split([| '\n' |], StringSplitOptions.None)

        if pieces.Length > 0 && String.IsNullOrEmpty(pieces.[pieces.Length - 1]) then
            pieces.Length - 1
        else
            pieces.Length

    /// The directory containing a path. Fails for a filesystem root, where `Path.GetDirectoryName` is null.
    let parentDirectory (path: string) : string =
        match Path.GetDirectoryName path with
        | null -> failwithf "no parent directory for %s" path
        | directory -> directory

    /// Creates a directory readable and writable only by the current user (and SYSTEM on Windows), so
    /// scratch exports and temp copies under a shared temp or artifacts root stay private.
    let createPrivateDirectory (path: string) : unit =
        Directory.CreateDirectory path |> ignore

        if OperatingSystem.IsWindows() then
            use identity = WindowsIdentity.GetCurrent()
            let currentUser = identity.User
            let systemSid = SecurityIdentifier(WellKnownSidType.LocalSystemSid, null)
            let directorySecurity = DirectorySecurity()
            directorySecurity.SetAccessRuleProtection(true, false)
            let inheritance = InheritanceFlags.ContainerInherit ||| InheritanceFlags.ObjectInherit

            for sid in [ currentUser; systemSid ] do
                directorySecurity.AddAccessRule(
                    FileSystemAccessRule(
                        sid,
                        FileSystemRights.FullControl,
                        inheritance,
                        PropagationFlags.None,
                        AccessControlType.Allow
                    )
                )

            FileSystemAclExtensions.SetAccessControl(DirectoryInfo(path), directorySecurity)
        else
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead ||| UnixFileMode.UserWrite ||| UnixFileMode.UserExecute
            )

    /// Git environment overrides that would redirect worktree discovery away from the directory under test.
    let cleanGitEnvironment : (string * string option) list =
        [ "GIT_ALTERNATE_OBJECT_DIRECTORIES"
          "GIT_CONFIG"
          "GIT_CONFIG_PARAMETERS"
          "GIT_CONFIG_COUNT"
          "GIT_CONFIG_GLOBAL"
          "GIT_CONFIG_SYSTEM"
          "GIT_OBJECT_DIRECTORY"
          "GIT_DIR"
          "GIT_WORK_TREE"
          "GIT_IMPLICIT_WORK_TREE"
          "GIT_GRAFT_FILE"
          "GIT_INDEX_FILE"
          "GIT_NO_REPLACE_OBJECTS"
          "GIT_REPLACE_REF_BASE"
          "GIT_PREFIX"
          "GIT_SHALLOW_FILE"
          "GIT_COMMON_DIR" ]
        |> List.map (fun name -> name, None)

    /// The overrides for one `git` call at `root`: a separate temp or fixture repository must never
    /// inherit a `GIT_DIR`, `GIT_WORK_TREE` or `GIT_INDEX_FILE` that points into this repository, while
    /// the real repository keeps them so a hook running on a temporary index sees the staged index.
    let private gitEnvironmentFor (root: string) : (string * string option) list =
        if String.Equals(Path.GetFullPath root, repoRoot (), StringComparison.Ordinal) then
            []
        else
            cleanGitEnvironment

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

    let private lsFiles (root: string) (includeUntracked: bool) : string list =
        let result =
            // Path lists outgrow the generic 1 MiB capture cap once the repo carries many fixtures; the file
            // guard scans only need the complete list, never the elided-middle text.
            Proc.runCaptureBounded
                (2 * Proc.MaxCaptureBytes)
                root
                (gitEnvironmentFor root)
                (Some(TimeSpan.FromSeconds 120.0))
                "git"
                (if includeUntracked then
                     [ "ls-files"; "-z"; "--cached"; "--others"; "--exclude-standard" ]
                 else
                     [ "ls-files"; "-z" ])

        if result.ExitCode <> 0 then
            failwithf "git ls-files failed (%d): %s" result.ExitCode result.Stderr
        if result.Truncated then
            failwith "git ls-files output was truncated"

        result.Stdout.Split('\000', StringSplitOptions.RemoveEmptyEntries)
        |> Array.map (fun path -> path.Replace('\\', '/'))
        |> Array.sort
        |> Array.toList

    /// Tracked files as `git ls-files` reports them: repository-relative, forward slashes, sorted.
    let trackedFiles (root: string) : string list = lsFiles root false

    /// What a commit would contain: the index plus untracked files that are not ignored.
    let committableFiles (root: string) : string list = lsFiles root true

    /// Every file below a tree as a forward-slash relative path; used by guard self-test fixtures so the
    /// same rule sees fixture paths without depending on git state.
    let treeFiles (root: string) : string list =
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
        |> Seq.map (fun path -> Path.GetRelativePath(root, path).Replace('\\', '/'))
        |> Seq.sort
        |> Seq.toList
