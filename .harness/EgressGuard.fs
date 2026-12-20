namespace Ghcp.Harness

module EgressGuard =

    open System
    open System.Collections.Generic
    open System.IO
    open AnalyzerHostSupport

    type EgressFinding =
        { Rule: string
          Path: string
          Line: int
          Message: string }

    let private detectorProject = "tests/Ghcp.TestEgress/Ghcp.TestEgress.csproj"

    let scanMatrix (root: string) matrix : EgressFinding list =
        let root = Path.GetFullPath root
        // These are evaluation-only items: a missing lockfile must not hide a TUnit project.
        let pathComparer =
            if OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() then StringComparer.OrdinalIgnoreCase
            else StringComparer.Ordinal
        let detector = Path.GetFullPath(detectorProject, root)
        let detectorDirectory = Path.GetDirectoryName detector
        let targets = Path.Combine(root, "tests", "Directory.Build.targets")
        let fallbackApplies configuration rid (compile: MsBuildItem list) =
            if not (File.Exists targets && File.Exists detector) then
                Ok false
            else
                evaluateSecurityInputs root detectorProject configuration rid
                |> Result.map (fun evaluation ->
                    let required = evaluation.Items.["Compile"]
                    let actual = HashSet<string>(pathComparer)

                    for item in compile do
                        match item.FullPath, item.DefiningProjectFullPath with
                        | Some path, Some definingProject when pathComparer.Equals(definingProject, targets) ->
                            actual.Add path |> ignore
                        | _ -> ()

                    not required.IsEmpty
                    && (required |> List.forall (fun item ->
                        match item.FullPath with
                        | Some path ->
                            PathText.isUnder (RepoPath.wrap detectorDirectory) (RepoPath.wrap path)
                            && File.Exists path && actual.Contains path
                        | None -> false)))

        let projects = Repo.enumerateSourceFiles root [ "tests" ] [ ".csproj" ]

        [ for path in projects do
              if not (pathComparer.Equals(Path.GetFullPath(path, root), detector)) then
                  let errors = ResizeArray<string>()
                  let missing = ResizeArray<string>()

                  let evaluate (configuration, rid) =
                      (configuration, rid), evaluateSecurityInputs root path configuration rid
                  for (configuration, rid), inputs in parallelMap evaluate matrix do
                      let context = configuration + "/" + (if rid = "" then "neutral" else rid)
                      match inputs with
                      | Error reason -> errors.Add(context + ": " + reason)
                      | Ok evaluation ->
                          let isTUnit (item: MsBuildItem) = String.Equals(item.Identity, "TUnit", StringComparison.OrdinalIgnoreCase)
                          if evaluation.Items.["PackageReference"] |> List.exists isTUnit then
                              let hasReference =
                                  File.Exists detector
                                  && (evaluation.Items.["ProjectReference"] |> List.exists (fun item ->
                                      let buildsOutput =
                                          item.ReferenceOutputAssembly
                                          |> Option.forall (fun value -> not (String.Equals(value, "false", StringComparison.OrdinalIgnoreCase)))
                                      buildsOutput && (item.FullPath |> Option.exists (fun fullPath -> pathComparer.Equals(fullPath, detector)))))

                              if not hasReference then
                                  match fallbackApplies configuration rid evaluation.Items.["Compile"] with
                                  | Ok true -> ()
                                  | Ok false -> missing.Add context
                                  | Error reason -> errors.Add(context + ": " + reason)

                  if errors.Count > 0 then
                      yield { Rule = "SCAN.host"; Path = path; Line = 0; Message = String.Join("; ", errors) }
                  if missing.Count > 0 then
                      yield
                          { Rule = "EGRESS.detector-missing"; Path = path; Line = 0
                            Message = "TUnit project does not reference or compile the detector in " + String.Join(", ", missing) } ]

    let scan root = scanMatrix root MsBuild.securityMatrix
