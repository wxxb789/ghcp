namespace Ghcp.Harness

open System
open System.IO
open System.Text.Json

module FixtureCompilation =

    let private readOverrides (plan: ScanPlan) : FixtureOverride list =
        if not plan.FixtureMode then
            []
        else
            plan.Files
            |> List.choose (fun file ->
                match file.Owner with
                | Some owner when String.Equals(file.Kind, "cs", System.StringComparison.Ordinal) ->
                    if File.Exists file.FullPath then
                        Some
                            { ProjectRelativePath = owner
                              FullPath = file.FullPath
                              RelativePath = file.RelativePath
                              Text = File.ReadAllText file.FullPath }
                    else
                        None
                | _ -> None)

    let private ownerFindings (plan: ScanPlan) : RuleFinding list =
        if not plan.FixtureMode then
            []
        else
            plan.Files
            |> List.filter (fun file ->
                String.Equals(file.Kind, "cs", System.StringComparison.Ordinal) && file.Owner.IsNone)
            |> List.map (fun file ->
                { Rule = "SCAN.fixture-owner"
                  Path = file.RelativePath
                  Line = 0
                  Message = "fixture file has no owning project path" })

    let compile (plan: ScanPlan) : CompilationSet =
        let overrides = readOverrides plan
        let result = ProjectCompilation.buildCompilations plan overrides true
        let missingOwners = ownerFindings plan
        { result with Findings = missingOwners @ result.Findings }
