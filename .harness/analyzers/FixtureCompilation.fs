namespace Ghcp.Harness

open System
open System.IO

module FixtureCompilation =

    let overrides (plan: ScanPlan) : FixtureOverride list =
        if not plan.FixtureMode then
            []
        else
            plan.Files
            |> List.choose (fun file ->
                match file.Owner with
                | Some owner when String.Equals(file.Kind, "cs", System.StringComparison.Ordinal) ->
                    Some
                        { ProjectRelativePath = owner
                          FullPath = file.FullPath
                          RelativePath = file.RelativePath
                          Text = File.ReadAllText file.FullPath }
                | _ -> None)

    let missingOwnerFindings (plan: ScanPlan) : RuleFinding list =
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
