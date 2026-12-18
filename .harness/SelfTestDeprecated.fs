namespace Ghcp.Harness

/// The two `deprecated-field-guard` self-test cases the shared fixture loops cannot reach: captures mode,
/// where the wire comes from the captured request path, and the zero-file finding. The fixture case and
/// the `pass` fixture come from `SelfTest.guardExpectations` and the shared pass loop.
module SelfTestDeprecated =

    open System
    open System.IO

    let private fixtureRoot (root: string) (case: string) : string =
        Path.Combine(root, ".harness", "fixtures", "deprecated-field-guard", case)

    let private describe (findings: DeprecatedFieldGuard.DeprecatedFinding list) : string =
        if findings.IsEmpty then
            "0 findings"
        else
            findings |> List.map (fun finding -> finding.Rule) |> List.distinct |> String.concat ", "

    let cases (root: string) : (string * bool * string) list =
        let captures = DeprecatedFieldGuard.scanCaptures (fixtureRoot root "fail-capture")

        let captureRules =
            captures.Findings |> List.map (fun finding -> finding.Rule)

        let empty =
            GuardRegistry.scanTree (fixtureRoot root "fail-empty") "deprecated-field-guard"
            |> List.map (fun finding -> finding.Rule)

        [ ("deprecated-field-guard.fail-capture",
           List.contains "DEPRECATED.listed-field" captureRules,
           sprintf "%d files, %d requests, %s" captures.Files captures.Requests (describe captures.Findings))
          ("deprecated-field-guard.fail-empty",
           List.contains "DEPRECATED.no-files" empty,
           (if empty.IsEmpty then "0 findings" else String.concat ", " (List.distinct empty))) ]
