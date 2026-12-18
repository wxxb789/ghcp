namespace Ghcp.Harness

module SelfTestDependency =

    open System
    open System.IO

    let cases root locTree (record: string -> bool -> string -> unit) =
        let binaries = Path.Combine(locTree, "dependency-binaries")
        let tracked = Path.Combine(locTree, "dependency-tracked")
        Directory.CreateDirectory tracked |> ignore
        Repo.gitLines tracked [ "init"; "--quiet" ] |> ignore
        let trackedCases =
            [ "msalruntime.dll", true, true
              "microsoft.identity.client.nativeinterop.0.20.7.nupkg", true, true
              "MsalRuntimeNative.cs", true, false
              "msalruntime-notes.md", true, false
              "msalruntime-untracked.dll", false, false ]
        for filename, stage, _ in trackedCases do
            File.WriteAllBytes(Path.Combine(tracked, filename), [| 0uy |])
            if stage then Repo.gitLines tracked [ "add"; "--force"; "--"; filename ] |> ignore
        let flagged =
            GuardRegistry.scan tracked "dependency-guard"
            |> List.filter (fun finding -> finding.Rule = "DEPEND.tracked-native")
            |> List.map (fun finding -> finding.Path)
        for filename, _, expected in trackedCases do
            record ("dependency-guard.tracked." + filename)
                (List.contains filename flagged = expected)
                (String.concat ", " flagged)

        Directory.CreateDirectory binaries |> ignore
        for filename, prohibited in
            [ "msalruntime.dll", true; "MSALRUNTIME_ARM64.DLL", true
              "Microsoft.Identity.Client.dll", true; "Microsoft.IdentityModel.Tokens.dll", false ] do
            let path = Path.Combine(binaries, filename)
            File.WriteAllBytes(path, [| 0uy |])
            let findings = DependencyGuard.binaryFindings root binaries
            record ("dependency-guard.binaries." + filename)
                ((findings |> List.map (fun finding -> finding.Path)) = (if prohibited then [ filename ] else []))
                (sprintf "%d findings" findings.Length)
            File.Delete path
