namespace Ghcp.Harness

module EgressGuard =

    open System
    open System.IO
    open System.Text.RegularExpressions

    type EgressFinding =
        { Rule: string
          Path: string
          Line: int
          Message: string }

    let private tunitReference =
        Regex(@"<PackageReference\b[^>]*\bInclude\s*=\s*""TUnit""", RegexOptions.Compiled ||| RegexOptions.IgnoreCase)

    let private detectorReference =
        Regex(@"<ProjectReference\b[^>]*\bInclude\s*=\s*""[^""]*Ghcp\.TestEgress[^""]*""", RegexOptions.Compiled)

    [<Literal>]
    let private DetectorProject = "tests/Ghcp.TestEgress/Ghcp.TestEgress.csproj"

    [<Literal>]
    let private FallbackTargets = "tests/Directory.Build.targets"

    /// The hook-discovery fallback compiles the detector sources into every test project instead of
    /// referencing the project, so the reference is not required when that include is present.
    let private fallbackApplies (root: string) : bool =
        let path = Path.Combine(root, "tests", "Directory.Build.targets")

        File.Exists path
        && File.ReadAllText(path).Contains("Ghcp.TestEgress", StringComparison.Ordinal)

    let scan (root: string) : EgressFinding list =
        let findings = ResizeArray<EgressFinding>()
        let fallback = fallbackApplies root

        let projects = Repo.enumerateSourceFiles root [ "tests" ] [ ".csproj" ]

        for relativePath in projects do
            let segments = relativePath.Split('/')

            if segments.Length = 3 && relativePath <> DetectorProject then
                let text = File.ReadAllText(Path.Combine(root, relativePath))

                if tunitReference.IsMatch text && not fallback && not (detectorReference.IsMatch text) then
                    findings.Add
                        { Rule = "EGRESS.detector-missing"
                          Path = relativePath
                          Line = 0
                          Message = "test project references TUnit but not tests/Ghcp.TestEgress, so the detector hooks never load" }

        findings |> Seq.sortBy (fun finding -> finding.Path, finding.Line) |> Seq.toList
