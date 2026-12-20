namespace Ghcp.Harness

module SelfTestHost =

    open System
    open System.IO
    open System.Text.Json

    let private inTemporaryDirectory run =
        let directory = Directory.CreateTempSubdirectory("ghcp-host-selftest-")
        try run directory.FullName
        finally directory.Delete(true)

    let private write (root: string) (relative: string) (content: string) =
        let path = Path.Combine(root, relative)
        Directory.CreateDirectory(Path.GetDirectoryName path) |> ignore
        File.WriteAllText(path, content)

    let private fixtureScan guard files =
        inTemporaryDirectory (fun path ->
            for relative, content in files do write path relative content
            AnalyzerHost.scan path guard)

    let private hasRule rule (findings: HostFinding list) =
        findings |> List.exists (fun finding -> finding.Rule = rule)

    let private findingAt rule path (findings: HostFinding list) =
        findings |> List.exists (fun finding -> finding.Rule = rule && finding.Path = path)

    let private formatFindings (findings: HostFinding list) =
        findings |> List.map (fun finding -> finding.Rule + " " + finding.Path + ": " + finding.Message) |> String.concat "; "

    let private checkMissingOutput root =
        inTemporaryDirectory (fun directory ->
            let script = Path.Combine(directory, "NoOutput.fsx")
            File.WriteAllText(script, "exit 0\n")
            let result = Proc.runCaptureIn root "dotnet" [ "fsi"; "--quiet"; script ]
            let path = Path.Combine(directory, "out.json")
            match AnalyzerHost.readChildOutput path result.ExitCode result.Stderr with
            | Error findings -> result.ExitCode = 0 && hasRule "SCAN.host" findings
            | Ok _ -> false)

    let private checkSdk root =
        let sdkRoot = Path.Combine(root, "sdk", "11.0.101")
        let roslyn = Path.Combine(sdkRoot, "Roslyn")
        let query : ProjectQuery =
            { FullPath = Path.Combine(root, "src", "Ghcp", "Ghcp.csproj")
              RelativePath = "src/Ghcp/Ghcp.csproj"
              Configuration = "Debug"; Rid = ""
              Properties = Map.ofList [ "RoslynTargetsPath", roslyn + string Path.DirectorySeparatorChar; "NETCoreSdkVersion", "11.0.101" ]
              CompileFiles = []; ProjectReferences = []; References = []; Analyzers = []; AdditionalFiles = []; EditorConfigFiles = [] }
        let host : HostIdentity =
            { Roslyn = "1.2.3"; RoslynPath = Path.Combine(roslyn, "bincore", "Microsoft.CodeAnalysis.dll")
              RoslynCSharp = "1.2.3"; RoslynCSharpPath = Path.Combine(roslyn, "bincore", "Microsoft.CodeAnalysis.CSharp.dll")
              Fcs = "1.2.3"; FcsPath = Path.Combine(sdkRoot, "FSharp", "FSharp.Compiler.Service.dll")
              Sdk = "11.0.101"; RuntimeDir = Path.Combine(root, "runtime") }
        let mismatch candidate identity = AnalyzerHost.checkHostIdentity root candidate identity |> hasRule "SCAN.sdk-mismatch"
        (AnalyzerHost.checkHostIdentity root (Some query) host).IsEmpty
        && mismatch None host
        && mismatch (Some { query with Properties = Map.empty }) host
        && mismatch (Some query) { host with RoslynCSharpPath = Path.Combine(roslyn, "Microsoft.CodeAnalysis.CSharp.dll") }
        && mismatch (Some query) { host with RoslynPath = Path.Combine(roslyn, "bincore", "Some.Other.dll") }
        && mismatch (Some query) { host with FcsPath = Path.Combine(roslyn, "FSharp.Compiler.Service.dll") }

    let private checkLowerOnly () =
        inTemporaryDirectory (fun directory ->
            let path = Path.Combine(directory, "scrape-waivers.json")
            let original = """{"schema":1,"waivers":[{"module":"Repo","kind":"temporary","until":"0002f","reason":"keep this reason","decision":"waiver-schedule","uses":{"System.String.Split":2}}]}"""
            File.WriteAllText(path, original)
            let count api value : HostFinding = { Rule = "BASELINE"; Path = "Repo"; Line = value; Message = api }
            let rejects findings =
                match AnalyzerHostBaseline.rewrite path true findings with
                | Error _ -> File.ReadAllText path = original
                | Ok() -> false
            let keepsCounts =
                rejects [ count "System.String.Split" 3 ]
                && rejects [ count "System.String.Trim" 1 ]
                && rejects [ count "System.String.Split" 1; { Rule = "SCAN.host"; Path = "Repo.fs"; Line = 0; Message = "typecheck failed" } ]
            let lowers =
                match AnalyzerHostBaseline.rewrite path true [ count "System.String.Split" 1 ] with
                | Error _ -> false
                | Ok() ->
                    use json = JsonDocument.Parse(File.ReadAllText path)
                    let entry = json.RootElement.GetProperty("waivers").[0]
                    entry.GetProperty("uses").GetProperty("System.String.Split").GetInt32() = 1
                    && entry.GetProperty("reason").GetString() = "keep this reason"
            keepsCounts && lowers)

    let private checkUncheckedFile root =
        let relative = ".harness/UncheckedProbe-" + Guid.NewGuid().ToString("N") + ".fs"
        let path = Path.Combine(root, relative)
        File.WriteAllText(path, "module UncheckedProbe\nlet value = 1\n")

        try
            let findings = AnalyzerHost.scan root "scrape-guard"
            findingAt "SCRAPE.unchecked-file" relative findings, formatFindings findings
        finally
            File.Delete path

    let private checkEvaluatedInputs root =
        inTemporaryDirectory (fun directory ->
            File.Copy(Path.Combine(root, "global.json"), Path.Combine(directory, "global.json"))
            let project = """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework><RestorePackagesWithLockFile>true</RestorePackagesWithLockFile></PropertyGroup></Project>"""
            let lockfile = """{"version":1,"dependencies":{"net11.0":{}}}"""
            write directory "Main/Probe.csproj" """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework><RestorePackagesWithLockFile>true</RestorePackagesWithLockFile><EnableDefaultCompileItems>false</EnableDefaultCompileItems><ImplicitUsings>enable</ImplicitUsings></PropertyGroup><Import Project="../Probe.targets" /></Project>"""
            write directory "Dependency/Dependency.csproj" project
            write directory "Dependency/packages.lock.json" lockfile
            // NuGet's lock is generated for the restored, default project graph; the import is active only in Release.
            write directory "Main/packages.lock.json" lockfile
            write directory "Main/ReleaseOnly.cs" "internal static class ReleaseOnly { }"
            write directory "Probe.targets" """<Project>
  <PropertyGroup><_ProbeReference>../Dependency/Dependency.csproj</_ProbeReference><_ProbeSuppression>RS0030</_ProbeSuppression></PropertyGroup>
  <PropertyGroup Condition="'$(Configuration)' == 'Debug' and '$(RuntimeIdentifier)' == 'win-x64'"><NoWarn>$(_ProbeSuppression)</NoWarn></PropertyGroup>
  <ItemGroup Condition="'$(Configuration)' == 'Release'"><Compile Include="ReleaseOnly.cs" /><ProjectReference Include="$(_ProbeReference)" /></ItemGroup>
</Project>"""
            let relative = "Main/Probe.csproj"
            let full = Path.Combine(directory, relative)
            let reference = Path.GetFullPath(Path.Combine(directory, "Dependency", "Dependency.csproj"))
            let matrix =
                [ for configuration, rid in AnalyzerHostSupport.tier1Matrix do
                      match AnalyzerHostSupport.evaluateSuppressionProperties directory relative configuration rid with
                      | Ok value when value.GetProperty("NoWarn").GetString() = "RS0030" -> yield configuration, rid
                      | Ok _ -> ()
                      | Error message -> failwith message ]
            match AnalyzerHostSupport.queryProject directory "Release" "" full with
            | Error message -> false, false, message
            | Ok query ->
                let seesSource = query.CompileFiles |> List.exists (fun (_, path, generated) -> path = "Main/ReleaseOnly.cs" && not generated)
                let hasReference = query.References |> List.exists (fun (_, path, kind, _) -> path = Some reference && kind = "ProjectReference")
                let generatedInput name =
                    query.CompileFiles |> List.exists (fun (fullPath, _, generated) ->
                        generated && Path.GetFileName fullPath = name && File.Exists fullPath)
                let hasGeneratedInputs = generatedInput "Probe.GlobalUsings.g.cs" && generatedInput "Probe.AssemblyInfo.cs"
                (matrix = [ ("Debug", "win-x64") ] && seesSource && hasReference), hasGeneratedInputs,
                sprintf "RS0030 matrix %A, source %b, in-memory reference %b, generated inputs %b" matrix seesSource hasReference hasGeneratedInputs)

    let private checkRidNeutralTestInputs root =
        let hostTests = Path.Combine(root, "tests", "Ghcp.HostTests", "Ghcp.HostTests.csproj")

        let results =
            [ for configuration, rid in AnalyzerHostSupport.tier1Matrix do
                  let detail = configuration + "/" + rid
                  match AnalyzerHostSupport.queryProject root configuration rid hostTests with
                  | Error message -> yield false, detail + ": " + message
                  | Ok query ->
                      let hasGeneratedEntryPoint =
                          query.CompileFiles
                          |> List.exists (fun (fullPath, _, generated) ->
                              generated && Path.GetFileName fullPath = "MicrosoftTestingPlatformEntryPoint.cs" && File.Exists fullPath)
                      yield hasGeneratedEntryPoint && not query.References.IsEmpty,
                            sprintf "%s: generated entry point %b, %d resolved references" detail hasGeneratedEntryPoint query.References.Length ]

        List.forall fst results, String.Join("; ", List.map snd results)

    let cases (root: string) : (string * bool * string) list =
        let probe = "src/Ghcp/Features/Probe/Probe.cs"
        let compilation = fixtureScan "platform-guard" [ (probe, "public sealed class Probe { public int Value() => \"not an integer\"; }") ]
        let inactive = fixtureScan "platform-guard" [ (probe, "#if false\npublic sealed class DisabledCode { }\n#endif\npublic sealed class Probe { }\n") ]
        let unknown = "tests/Unknown/Probe.cs"
        let owner = fixtureScan "platform-guard" [ (unknown, "public sealed class Probe { }") ]
        let testDependency = "tests/Ghcp.HostTests/Probe.cs"
        let reference = fixtureScan "platform-guard"
                            [ (testDependency, "public sealed class Probe { public string Encode() => Ghcp.Features.GitHubTokenStore.GitHubTokenCodec.EncodeCanonical(\"abc\"); }") ]
        let unchecked, uncheckedDetail = checkUncheckedFile root
        let restored =
            inTemporaryDirectory (fun directory ->
                match AnalyzerHostSupport.ensureRestored root (Path.Combine(directory, "Missing.csproj")) with
                | Error _ -> true
                | Ok() -> false)
        let inputOK, generatedOK, inputDetail = checkEvaluatedInputs root
        let ridNeutralOK, ridNeutralDetail = checkRidNeutralTestInputs root
        [ "scan.host-missing-out", checkMissingOutput root, "a child exiting successfully without out.json"
          "scan.sdk-mismatch", checkSdk root, "exact C#, Roslyn and FCS assembly paths and required SDK metadata"
          "scan.restore", restored, "locked restore of a missing project"
          "scan.roslyn-behind", RoslynSupport.behind (Version(13, 0)) (Version(14, 0)) && not (RoslynSupport.behind (Version(14, 0)) (Version(13, 0))), "latest below supported maximum"
          "scan.compilation-error", findingAt "SCAN.compilation-error" probe compilation, formatFindings compilation
          "scan.inactive-code", findingAt "SCAN.inactive-code" probe inactive, formatFindings inactive
          "scan.fixture-owner", findingAt "SCAN.fixture-owner" unknown owner, formatFindings owner
          "scan.fixture-project-reference", reference.IsEmpty, formatFindings reference
          "scan.evaluated-project-inputs", inputOK, inputDetail
          "scan.generated-compile-inputs", generatedOK, inputDetail
          "scan.rid-neutral-test-inputs", ridNeutralOK, ridNeutralDetail
          "scan.baseline-lower-only", checkLowerOnly (), "waiver output remains unchanged after growth or scan errors"
          "scrape.unchecked-file", unchecked, uncheckedDetail ]
