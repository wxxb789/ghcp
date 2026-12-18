namespace Ghcp.Harness

module GuardRegistry =

    open System

    type GuardFinding =
        { Rule: string
          Path: string
          Line: int
          Message: string }

    /// Guards that share the `Rule -> Path -> Line` finding shape and can run against any tree root.
    let names : string list =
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
          "deprecated-field-guard" ]

    let private ofNaming (rule: string) (path: string) (line: int) (message: string) : GuardFinding =
        { Rule = rule
          Path = path
          Line = line
          Message = message }

    let scan (root: string) (guard: string) : GuardFinding list =
        match guard with
        | "loc-guard" ->
            LocGuard.scan root
            |> List.map (fun finding -> ofNaming finding.Rule finding.Path 0 (sprintf "%d lines: %s" finding.LineCount finding.Message))
        | "naming-guard" ->
            NamingGuard.scan root
            |> List.map (fun finding -> ofNaming finding.Rule finding.Path finding.Line finding.Message)
        | "platform-guard" ->
            PlatformGuard.scan root
            |> List.map (fun finding -> ofNaming finding.Rule finding.Path finding.Line finding.Message)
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
            DependencyGuard.scan root
            |> List.map (fun finding -> ofNaming finding.Rule finding.Path finding.Line finding.Message)
        | "secret-log-guard" ->
            SecretLogGuard.scan root
            |> List.map (fun finding -> ofNaming finding.Rule finding.Path finding.Line finding.Message)
        | "trust-guard" ->
            TrustGuard.scan root
            |> List.map (fun finding -> ofNaming finding.Rule finding.Path finding.Line finding.Message)
        | "egress-guard" ->
            EgressGuard.scan root
            |> List.map (fun finding -> ofNaming finding.Rule finding.Path finding.Line finding.Message)
        | "evidence-guard" ->
            EvidenceGuard.scan root
            |> List.map (fun finding -> ofNaming finding.Rule finding.Path finding.Line finding.Message)
        | "deprecated-field-guard" ->
            DeprecatedFieldGuard.scan root
            |> List.map (fun finding -> ofNaming finding.Rule finding.Path finding.Line finding.Message)
        | other -> failwithf "unknown guard: %s (expected one of: %s)" other (String.Join(", ", names))

    /// One-line scope note for the gate report, so a zero-finding pass still shows what was scanned.
    let summary (root: string) (guard: string) : string =
        match guard with
        | "loc-guard" -> sprintf "%d source files" (LocGuard.enumerateSourceFiles root |> List.length)
        | "naming-guard" -> sprintf "%d C# files" (NamingGuard.projectFiles root |> List.length)
        | "trust-guard" -> sprintf "%d C# files" (TrustGuard.sourceFiles root |> List.length)
        | "egress-guard" -> sprintf "%d files under tests/" (Repo.enumerateSourceFiles root [ "tests" ] [ ".csproj" ] |> List.length)
        | "evidence-guard" -> EvidenceGuard.summary root
        | "deprecated-field-guard" -> DeprecatedFieldGuard.summary root
        | _ -> ""

    let format (finding: GuardFinding) : string =
        sprintf "%s %s:%d %s" finding.Rule finding.Path finding.Line finding.Message

    /// Fixture trees are untracked, so `filetype-guard` scans the tree instead of `git ls-files` there.
    let scanTree (root: string) (guard: string) : GuardFinding list =
        if guard = "filetype-guard" then
            FileTypeGuard.scanPaths(Repo.treeFiles root)
            |> List.map (fun finding -> ofNaming finding.Rule finding.Path finding.Line finding.Message)
        else
            scan root guard
