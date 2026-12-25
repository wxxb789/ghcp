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

    let private checkMissingOutput () =
        inTemporaryDirectory (fun directory ->
            let path = Path.Combine(directory, "out.json")
            match AnalyzerHost.readChildOutput path 0 "" with
            | Error findings -> hasRule "SCAN.host" findings
            | Ok _ -> false)

    let private checkSdk root =
        let sdkRoot = Path.Combine(root, "sdk", "11.0.101")
        let roslyn = Path.Combine(sdkRoot, "Roslyn")
        let query : ProjectQuery =
            { FullPath = Path.Combine(root, "src", "Ghcp", "Ghcp.csproj")
              RelativePath = "src/Ghcp/Ghcp.csproj"
              Configuration = "Debug"; Rid = ""
              Properties = Map.ofList [ "RoslynTargetsPath", roslyn + string Path.DirectorySeparatorChar; "NETCoreSdkVersion", "11.0.101" ]
              CompileFiles = []; ProjectReferences = []; References = []; ReferenceIdentities = Map.empty
              Analyzers = []; AdditionalFiles = []; EditorConfigFiles = []; Snapshots = Map.empty }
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
            let original = """{"schema":1,"waivers":[{"file":".harness/Repo.fs","kind":"temporary","until":"0002f","reason":"keep this reason","decision":"waiver-schedule","uses":{"System.String.Split":2}}]}"""
            File.WriteAllText(path, original)
            let count api value : HostFinding = { Rule = "BASELINE"; Path = ".harness/Repo.fs"; Line = value; Message = api }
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
            let files = AnalyzerHostSupport.ensureFiles root "scrape-guard" |> List.filter (fun file -> file.RelativePath = relative)
            let findings = AnalyzerHost.checkFSharpInputs root files []
            findingAt "SCRAPE.unchecked-file" relative findings, formatFindings findings
        finally
            File.Delete path

    let private checkReleaseOnlyInput root =
        inTemporaryDirectory (fun directory ->
            let probe = Path.Combine(directory, "ReleaseOnly.fs")
            let targets = Path.Combine(directory, "ReleaseOnly.targets")
            File.WriteAllText(probe, "module ReleaseOnly\nlet value = 1\n")
            let document =
                sprintf """<Project><ItemGroup Condition="'$(MSBuildProjectName)' == 'Ghcp.Harness' And '$(Configuration)' == 'Release'"><Compile Include="%s" /></ItemGroup></Project>"""
                    (System.Security.SecurityElement.Escape probe)
            File.WriteAllText(targets, document)
            let project = AnalyzerHostSupport.HarnessProject
            let globals = [ ("CustomAfterMicrosoftCommonTargets", targets) ]
            let query configuration = AnalyzerHostSupport.queryFSharpProject root project configuration globals
            match query "Debug", query "Release" with
            | Ok debug, Ok release ->
                let inputFiles =
                    AnalyzerHostSupport.ensureFiles root "scrape-guard"
                    |> List.filter (fun file -> List.contains file.FullPath release.CompileFiles)
                let sdkFiles : HostFilePlan list =
                    release.SdkGeneratedFiles |> List.map (fun path ->
                        { FullPath = path; RelativePath = AnalyzerHostSupport.relativePath root path
                          Kind = "fs"; Area = ""; Owner = None; IsPlatformFile = false })
                let findings = AnalyzerHost.checkFSharpInputs root (inputFiles @ sdkFiles) [ release ]
                let matched =
                    not (List.contains probe debug.CompileFiles)
                    && (findings |> List.exists (fun finding ->
                        finding.Rule = "SCRAPE.unchecked-file" && finding.Path = project
                        && finding.Message = "FCS input is not an enumerated F# source: " + probe))
                matched, formatFindings findings
            | Error message, _ | _, Error message -> false, message)

    let private checkEvaluatedInputs root =
        inTemporaryDirectory (fun directory ->
            File.Copy(Path.Combine(root, "global.json"), Path.Combine(directory, "global.json"))
            File.Copy(Path.Combine(root, "nuget.config"), Path.Combine(directory, "nuget.config"))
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
                      match AnalyzerHostSupport.evaluatedBannedSuppressions directory relative configuration rid with
                      | Ok (_ :: _) -> yield configuration, rid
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
            [ for configuration in [ "Debug"; "Release" ] do
                  let detail = configuration + "/neutral"
                  match AnalyzerHostSupport.queryProject root configuration "" hostTests with
                  | Error message -> yield false, detail + ": " + message
                  | Ok query ->
                      let hasGeneratedEntryPoint =
                          query.CompileFiles
                          |> List.exists (fun (fullPath, _, generated) ->
                              generated && Path.GetFileName fullPath = "MicrosoftTestingPlatformEntryPoint.cs" && File.Exists fullPath)
                      yield hasGeneratedEntryPoint && not query.References.IsEmpty,
                            sprintf "%s: generated entry point %b, %d resolved references" detail hasGeneratedEntryPoint query.References.Length ]

        List.forall fst results, String.Join("; ", List.map snd results)

    let cases (root: string) : (string * string list * Lazy<bool * string>) list =
        let probe = "src/Ghcp/Features/Probe/Probe.cs"
        let unknown = "tests/Unknown/Probe.cs"
        let testDependency = "tests/Ghcp.HostTests/Probe.cs"
        let fixture name path content expected =
            name, Option.toList expected, lazy (
                let findings = fixtureScan "platform-guard" [ (path, content) ]
                let passed =
                    match expected with
                    | Some rule -> findingAt rule path findings
                    | None -> findings.IsEmpty
                passed, formatFindings findings)

        let evaluatedInputs = lazy (checkEvaluatedInputs root)
        [ "scan.host-missing-out", [ "SCAN.host" ], lazy (checkMissingOutput (), "a successful exit without out.json")
          "scan.sdk-mismatch", [ "SCAN.sdk-mismatch" ], lazy (checkSdk root, "exact C#, Roslyn and FCS assembly paths and required SDK metadata")
          "scan.restore", [ "SCAN.restore" ], lazy (
              let missing = inTemporaryDirectory (fun directory ->
                  match AnalyzerHostSupport.ensureRestored root (Path.Combine(directory, "Missing.csproj")) with
                  | Error _ -> true
                  | Ok() -> false)
              missing, "locked restore of a missing project")
          "scan.roslyn-behind", [ "SCAN.roslyn-behind" ], lazy (
              RoslynSupport.behind (Version(13, 0)) (Version(14, 0)) && not (RoslynSupport.behind (Version(14, 0)) (Version(13, 0))),
              "latest below supported maximum")
          fixture "scan.compilation-error" probe "public sealed class Probe { public int Value() => \"not an integer\"; }" (Some "SCAN.compilation-error")
          fixture "native-library-alias-allowed" "src/Ghcp/Platform/Windows/Probe.cs"
              "using NL = System.Runtime.InteropServices.NativeLibrary;\nclass Probe { bool Has(nint module) => NL.TryGetExport(module, \"x\", out _); }" None
          fixture "native-library-alias-load" "src/Ghcp/Platform/Windows/Probe.cs"
              "using NL = System.Runtime.InteropServices.NativeLibrary;\nclass Probe { nint Load(string path) => NL.Load(path); }" (Some "R9.native-library-load")
          fixture "scan.inactive-code" probe "#if false\npublic sealed class DisabledCode { }\n#endif\npublic sealed class Probe { }\n" (Some "SCAN.inactive-code")
          fixture "scan.fixture-owner" unknown "public sealed class Probe { }" (Some "SCAN.fixture-owner")
          fixture "scan.fixture-project-reference" testDependency
              "public sealed class Probe { public string Encode() => Ghcp.Features.GitHubTokenStore.GitHubTokenCodec.EncodeCanonical(\"abc\"); }" None
          "scan.evaluated-project-inputs", [ "BANNED.suppression" ], lazy (let inputs, _, detail = evaluatedInputs.Value in inputs, detail)
          "scan.generated-compile-inputs", [], lazy (let _, generated, detail = evaluatedInputs.Value in generated, detail)
          "scan.rid-neutral-test-inputs", [], lazy (checkRidNeutralTestInputs root)
          "scan.baseline-lower-only", [], lazy (checkLowerOnly (), "waiver output remains unchanged after growth or scan errors")
          "scan.analyzer-memory-budget", [], lazy (AnalyzerHostMemory.selfTest ())
          "scrape.unchecked-file", [ "SCRAPE.unchecked-file" ], lazy (checkUncheckedFile root)
          "scrape.release-only-compile-input", [ "SCRAPE.unchecked-file" ], lazy (checkReleaseOnlyInput root) ]
