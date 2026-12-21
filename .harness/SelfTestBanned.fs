namespace Ghcp.Harness

open System
open System.IO
open System.Reflection
open System.Reflection.Metadata
open System.Reflection.Metadata.Ecma335
open System.Reflection.PortableExecutable
open System.Text.Json

module SelfTestBanned =

    let private prepareBuildFixture root directory =
        let copy fromRoot relative = File.Copy(Path.Combine(fromRoot, relative), Path.Combine(directory, relative))
        let run args = Proc.runCapture directory DotNet.environment (Some(TimeSpan.FromSeconds 45.0)) "dotnet" args
        match AnalyzerHostSupport.ensureRestored root "src/Ghcp/Ghcp.csproj" with
        | Error message -> failwith message
        | Ok () -> ()
        let fixture = Path.Combine(root, ".harness", "fixtures", "banned-api-build")
        Directory.CreateDirectory(Path.Combine(directory, ".harness")) |> ignore
        Directory.CreateDirectory(Path.Combine(directory, "tests")) |> ignore
        for path in [ "global.json"; "Directory.Build.props"; "Directory.Build.targets"; "Directory.Packages.props"
                      "BannedSymbols.txt"; "tests/BannedSymbols.txt"; ".harness/BannedApi.editorconfig"; ".harness/RidNeutralAssets.targets" ] do
            copy root path
        for path in Directory.EnumerateFiles fixture do copy fixture (Path.GetFileName path)
        let logger = Path.Combine(root, ".harness", "fixtures", "banned-api", "logger-generated", "src", "Ghcp", "Features", "Probe", "Probe.cs")
        File.Copy(logger, Path.Combine(directory, "Probe.cs"))

        // The real project restore hydrated the locked analyzer package; no fixture feed is needed.
        let source = Directory.CreateDirectory(Path.Combine(directory, "offline")).FullName
        let config = Path.Combine(directory, "NuGet.Config")
        File.WriteAllText(config, "<configuration><packageSources><clear /></packageSources></configuration>")
        run, config, source

    let private restoreFixture (run, config, source) =
        run [ "restore"; "Fixture.csproj"; "--locked-mode"; "--configfile"; config; "--source"; source ]

    let private checkBuild root =
        let directory = Directory.CreateTempSubdirectory("ghcp-banned-build-")
        try
            let output (result: ProcCapture) = Output.combined result.Stdout result.Stderr
            let (run, _, _) as fixture = prepareBuildFixture root directory.FullName
            let restored = restoreFixture fixture
            if restored.ExitCode <> 0 then false, output restored
            else
                let build = [ "build"; "Fixture.csproj"; "--no-restore" ]
                let clean = run build
                if clean.ExitCode <> 0 then false, output clean
                else
                    let sarif = Path.Combine(directory.FullName, "compiler.sarif")
                    let blocked = run (build @ [ "-p:IncludeHandwritten=true"; "-p:ErrorLog=" + sarif ])
                    if blocked.ExitCode = 0 || not (File.Exists sarif) then false, output blocked
                    else
                        use document = JsonDocument.Parse(File.ReadAllText sarif)
                        let errors =
                            [ for run in document.RootElement.GetProperty("runs").EnumerateArray() do
                                  for result in run.GetProperty("results").EnumerateArray() do
                                      if result.GetProperty("level").GetString() = "error" then
                                          let rule = result.GetProperty("ruleId").GetString()
                                          if rule = "RS0030" then
                                              let location = result.GetProperty("locations").[0].GetProperty("resultFile")
                                              let name = Path.GetFileName(location.GetProperty("uri").GetString())
                                              yield rule, name, location.GetProperty("region").GetProperty("startLine").GetInt32()
                                          else
                                              yield rule, "", 0 ]
                        List.sort errors =
                            [ "RS0030", "HandwrittenAttribute.cs", 8; "RS0030", "HandwrittenComment.cs", 9; "RS0030", "HandwrittenSuffix.g.cs", 5 ],
                        output blocked
        finally directory.Delete(true)

    let private query directory configuration rid =
        AnalyzerHostSupport.queryRestoredProject directory configuration rid (Path.Combine(directory, "Fixture.csproj"))

    let private requireQuery directory configuration rid =
        match query directory configuration rid with
        | Ok value -> value
        | Error message -> failwith message

    let private formatFindings (findings: HostFinding list) =
        findings |> List.map (fun f -> sprintf "%s %s:%d %s" f.Rule f.Path f.Line f.Message) |> String.concat "; "

    let private checkGeneratedConfigs root directory =
        let clean = requireQuery directory "Debug" ""
        let tampered = requireQuery directory "TamperFinal" ""
        let check project = AnalyzerHost.checkCSharpInputs root directory "banned" [ project ]
        let cleanFindings = check clean
        let finalFindings = check tampered
        let template = ".harness/BannedApi.editorconfig"
        // Keep the captured compiler config correct to test the template audit independently.
        let path = Path.Combine(directory, template)
        let original = File.ReadAllText path
        let templateFindings =
            try
                File.AppendAllText(path, "\n[*.cs]\ndotnet_banned_api_analyzer.exclude_generated_code = true\n")
                check clean
            finally File.WriteAllText(path, original)
        let result expected (findings: HostFinding list) =
            cleanFindings.IsEmpty && (findings |> List.map (fun f -> f.Rule, f.Path)) = [ ("BANNED.suppression", expected) ],
            formatFindings (cleanFindings @ findings)
        result "Fixture.csproj" finalFindings, result template templateFindings

    let private checkGeneratedTreeConfig root directory =
        let project = requireQuery directory "GeneratedTreeConfig" ""
        let generated = project.Properties.["GhcpCompilerGeneratedDirectory"]
        let intermediate = project.Properties.["GhcpCompilerIntermediateDirectory"]
        if not (Path.IsPathFullyQualified generated && Path.IsPathFullyQualified intermediate) then
            failwith "fixture did not report absolute compiler output directories"
        let config = Path.Combine(generated, "probe.editorconfig")
        // These inputs must come from the query snapshot, not mutable compiler output on disk.
        File.Delete config
        File.Delete(Path.Combine(generated, "ProbeInput.g.cs"))
        File.Delete(Path.Combine(intermediate, "probe.additional.txt"))
        let findings = AnalyzerHost.checkCSharpInputs root directory "banned" [ project ]
        (findings |> List.map (fun f -> f.Rule, f.Path, f.Line)) =
            [ ("BANNED.suppression", Path.GetRelativePath(directory, config), 0) ],
        formatFindings findings

    let private checkWarningWave root directory =
        let path = Path.Combine(directory, "lowercase.cs")
        File.WriteAllText(path, "internal sealed class lowercase { }\n")
        try
            let low = requireQuery directory "Wave4" ""
            let high = requireQuery directory "Wave7" ""
            let sameInputs =
                low.CompileFiles = high.CompileFiles && low.Analyzers = high.Analyzers
                && low.References = high.References && low.ReferenceIdentities = high.ReferenceIdentities
                && low.EditorConfigFiles = high.EditorConfigFiles && low.Snapshots = high.Snapshots
                && low.Properties.["DefineConstants"] = high.Properties.["DefineConstants"]
            let findings = AnalyzerHost.checkCSharpInputs root directory "scan-host" [ low; high ]
            sameInputs && (findings |> List.map (fun f -> f.Rule, f.Path, f.Line)) = [ ("SCAN.compilation-error", "lowercase.cs", 1) ],
            sprintf "otherwise identical compiler inputs: %b; %s" sameInputs (formatFindings findings)
        finally File.Delete path

    let private checkRidReferenceResolution root directory =
        let sdk =
            match AnalyzerHostSupport.analyzerSdk root with
            | Ok(roslyn, _, _, _) -> roslyn
            | Error message -> failwith message
        let name = "Microsoft.CodeAnalysis.dll"
        let copyReference subdirectory =
            let path = Directory.CreateDirectory(Path.Combine(directory, "refs", subdirectory)).FullName
            let target = Path.Combine(path, name)
            File.Copy(Path.Combine(sdk, "bincore", name), target)
            target
        let neutralPath = copyReference "neutral"
        let linuxPath = copyReference "Microsoft.Identity.Client.PathProbe"
        let resolved (project: ProjectQuery) =
            [ for path, _, _, _ in project.References do
                  if Path.GetFileName path = name then yield path ]
        let configuration = "ReferenceResolution"
        let neutral = requireQuery directory configuration "" |> resolved
        let linux = requireQuery directory configuration "linux-x64"
        let unresolved = query directory configuration "osx-arm64"
        let pathFindings = AnalyzerHost.checkCSharpInputs root directory "dependency-guard" [ linux ]
        neutral = [ neutralPath ] && resolved linux = [ linuxPath ] && Result.isError unresolved
        && (pathFindings |> List.map (fun f -> f.Rule, f.Path, f.Line)) = [ ("DEPEND.prohibited-source", "Fixture.csproj", 0) ],
        sprintf "neutral %A; linux-x64 %A; osx-arm64 resolution rejected: %b; %s"
            neutral (resolved linux) (Result.isError unresolved) (formatFindings pathFindings)

    let private writeEmptyAssembly path name mvid =
        // A metadata-only PE: neither the fixture source nor the file name needs to name the assembly.
        let metadata = MetadataBuilder()
        metadata.AddModule(0, metadata.GetOrAddString(Path.GetFileName(path: string)), metadata.GetOrAddGuid mvid,
                           GuidHandle(), GuidHandle()) |> ignore
        metadata.AddAssembly(metadata.GetOrAddString name, Version(1, 0, 0, 0), StringHandle(), BlobHandle(),
                             enum<AssemblyFlags> 0, AssemblyHashAlgorithm.None) |> ignore
        metadata.AddTypeDefinition(TypeAttributes.NotPublic, StringHandle(), metadata.GetOrAddString "<Module>", EntityHandle(),
                                   MetadataTokens.FieldDefinitionHandle 1, MetadataTokens.MethodDefinitionHandle 1) |> ignore
        let pe = ManagedPEBuilder(PEHeaderBuilder.CreateLibraryHeader(), MetadataRootBuilder(metadata), BlobBuilder())
        let bytes = BlobBuilder()
        pe.Serialize bytes |> ignore
        use stream = File.Create path
        bytes.WriteContentTo stream

    let private checkChangedReference root directory =
        let refs = Directory.CreateDirectory(Path.Combine(directory, "refs"))
        let path = Path.Combine(refs.FullName, "OpaqueProbe.dll")
        let check project = AnalyzerHost.checkCSharpInputs root directory "dependency-guard" [ project ]
        writeEmptyAssembly path "Microsoft.Identity.NotCli.Probe" (Guid "00000000-0000-0000-0000-000000000001")
        let size, time = FileInfo(path).Length, File.GetLastWriteTimeUtc path
        let before = requireQuery directory "ReferenceBefore" ""
        let clean = check before

        writeEmptyAssembly path "Microsoft.Identity.Client.Probe" (Guid "00000000-0000-0000-0000-000000000002")
        File.SetLastWriteTimeUtc(path, time)
        let stale = check before
        let after = requireQuery directory "ReferenceAfter" ""
        // Keep every other input identical, including the generated assembly configuration.
        let blocked = check { before with ReferenceIdentities = after.ReferenceIdentities }
        let sameFileAttributes = FileInfo(path).Length = size && File.GetLastWriteTimeUtc path = time
        let locations (findings: HostFinding list) = findings |> List.map (fun f -> f.Rule, f.Path, f.Line)
        clean.IsEmpty && sameFileAttributes
        && locations stale = [ ("SCAN.host", "Fixture.csproj", 0) ]
        && locations blocked = [ ("DEPEND.prohibited-source", "Fixture.csproj", 0) ],
        sprintf "same file size and mtime: %b; clean=[%s]; stale=[%s]; blocked=[%s]"
            sameFileAttributes (formatFindings clean) (formatFindings stale) (formatFindings blocked)

    let cases (root: string) =
        let scan guard fixture =
            let tree = Path.Combine(root, ".harness", "fixtures", guard, fixture)
            GuardRegistry.scanTree tree guard

        let expect name rule path line (scan: Lazy<GuardRegistry.GuardFinding list>) =
            name, [ rule ], lazy (
                let findings = scan.Value
                let atLocation (finding: GuardRegistry.GuardFinding) =
                    finding.Rule = rule && finding.Path = path && finding.Line = line
                let hasScanFailure = findings |> List.exists (fun f -> f.Rule = "SCAN.host" || f.Rule = "SCAN.compilation-error" || f.Rule = "SCAN.fixture-owner")
                not hasScanFailure && List.exists atLocation findings, String.Join("; ", List.map GuardRegistry.format findings))

        let logger = lazy (scan "banned-api" "logger-define")
        let regex = lazy (scan "banned-api" "regex-static")
        let inactive = lazy (scan "banned" "suppression-inactive-xml")
        let generated = lazy (scan "banned-api" "logger-generated")
        let attributes = lazy (scan "banned" "suppression-extra")
        let duplicateWaiver = lazy (scan "banned" "justification-duplicate")
        let category = lazy (scan "banned" "suppression-category-config")
        let overall = lazy (scan "banned" "suppression-global-config")
        let buildFiles = lazy (scan "banned" "suppression-build-files")
        let removedFromTests = lazy (scan "banned" "symbols-separated")
        let missing = lazy (scan "banned" "symbols-missing")

        let source name = "src/Ghcp/Features/Probe/" + name + ".cs"

        let testMember = "tests/Ghcp.CodecTests/Platform/WinRtAbiTests.cs"
        // These cases run serially with distinct configurations; share the locked assets, not a query.
        let directory = lazy (Directory.CreateTempSubdirectory("ghcp-banned-query-"))
        let ready = lazy (
            let path = directory.Value.FullName
            let restored = prepareBuildFixture root path |> restoreFixture
            if restored.ExitCode <> 0 then failwith (Output.combined restored.Stdout restored.Stderr)
            path)
        let configs = lazy (checkGeneratedConfigs root ready.Value)
        let cleanup () = if directory.IsValueCreated then directory.Value.Delete(true)

        [ expect "banned-api.logger-define" "RS0030" (source "Probe") 11 logger
          expect "banned-api.logger-define-scope" "RS0030" (source "Probe") 13 logger
          expect "banned-api.regex-enumerate-splits" "RS0030" (source "RegexStatic") 7 regex
          expect "banned-api.regex-type-only" "RS0030" (source "RegexStatic") 1 regex
          expect "banned-api.regex-aliased-type-only" "RS0030" (source "RegexStatic") 9 regex
          "banned-api.build-handwritten-generated-markers", [ "RS0030" ], lazy (checkBuild root)
          "banned.suppression-generated-config-tamper", [ "BANNED.suppression" ], lazy (fst configs.Value)
          "banned.suppression-generated-template-tamper", [ "BANNED.suppression" ], lazy (snd configs.Value)
          "banned.suppression-source-generator-tree", [ "BANNED.suppression" ], lazy (checkGeneratedTreeConfig root ready.Value)
          "scan.warning-wave-cs8981", [ "SCAN.compilation-error" ], lazy (checkWarningWave root ready.Value)
          "scan.rid-resolved-reference-paths", [ "SCAN.host"; "DEPEND.prohibited-source" ], lazy (checkRidReferenceResolution root ready.Value)
          "dependency-guard.fail-renamed-reference-identity", [ "SCAN.host"; "DEPEND.prohibited-source" ], lazy (checkChangedReference root ready.Value)
          expect "banned.suppression-inactive-xml" "BANNED.suppression" "Directory.Build.targets" 3 inactive
          "banned-api.logger-generated", [], lazy (generated.Value.IsEmpty, String.Join("; ", List.map GuardRegistry.format generated.Value))
          expect "banned.suppression-blanket" "BANNED.suppression" (source "Blanket") 1 attributes
          expect "banned.suppression-lowercase-pragma" "BANNED.suppression" (source "Lowercase") 1 attributes
          expect "banned.suppression-module-check-id" "BANNED.suppression" (source "Module") 2 attributes
          expect "banned.justification-production-waiver" "BANNED.justification" (source "ProductionWaiver") 7 attributes
          expect "banned.justification-whitespace" "BANNED.justification" testMember 5 attributes
          "banned.justification-duplicate", [ "BANNED.justification" ], lazy (
              (duplicateWaiver.Value |> List.map (fun f -> f.Rule, f.Path, f.Line)) = [ ("BANNED.justification", testMember, 8) ],
              String.Join("; ", List.map GuardRegistry.format duplicateWaiver.Value))
          expect "banned.suppression-category-config" "BANNED.suppression" ".editorconfig" 0 category
          expect "banned.suppression-global-config" "BANNED.suppression" ".globalconfig" 0 overall
          expect "banned.suppression-targets" "BANNED.suppression" "Directory.Build.targets" 3 buildFiles
          expect "banned.suppression-csproj" "BANNED.suppression" "Fixture.csproj" 3 buildFiles
          expect "banned.suppression-proj" "BANNED.suppression" "Fixture.proj" 3 buildFiles
          expect "banned.symbols-separated" "BANNED.symbols" "tests/BannedSymbols.txt" 0 removedFromTests
          expect "banned.symbols-test-line" "BANNED.symbols" "tests/BannedSymbols.txt" 2 removedFromTests
          expect "banned.symbols-empty" "BANNED.symbols" "BannedSymbols.txt" 0 missing
          expect "banned.symbols-missing" "BANNED.symbols" "tests/BannedSymbols.txt" 0 missing ], cleanup
