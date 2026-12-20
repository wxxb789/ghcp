namespace Ghcp.Harness

open System
open System.IO
open System.Text.Json

module SelfTestBanned =

    let private checkBuild root =
        let directory = Directory.CreateTempSubdirectory("ghcp-banned-build-").FullName
        let copy fromRoot relative = File.Copy(Path.Combine(fromRoot, relative), Path.Combine(directory, relative))
        let run args = Proc.runCapture directory DotNet.environment (Some(TimeSpan.FromSeconds 45.0)) "dotnet" args
        let output (result: ProcCapture) = Output.combined result.Stdout result.Stderr
        try
            match AnalyzerHostSupport.ensureRestored root "src/Ghcp/Ghcp.csproj" with
            | Error message -> false, message
            | Ok () ->
                let fixture = Path.Combine(root, ".harness", "fixtures", "banned-api-build")
                Directory.CreateDirectory(Path.Combine(directory, ".harness")) |> ignore
                for path in [ "global.json"; "Directory.Build.props"; "Directory.Build.targets"; "Directory.Packages.props"; "BannedSymbols.txt"; ".harness/BannedApi.editorconfig" ] do
                    copy root path
                for path in Directory.EnumerateFiles fixture do copy fixture (Path.GetFileName path)
                let logger = Path.Combine(root, ".harness", "fixtures", "banned-api", "logger-generated", "src", "Ghcp", "Features", "Probe", "Probe.cs")
                File.Copy(logger, Path.Combine(directory, "Probe.cs"))

                // The real project restore hydrated the locked analyzer package; no fixture feed is needed.
                let source = Directory.CreateDirectory(Path.Combine(directory, "offline")).FullName
                let config = Path.Combine(directory, "NuGet.Config")
                File.WriteAllText(config, "<configuration><packageSources><clear /></packageSources></configuration>")
                let restored = run [ "restore"; "Fixture.csproj"; "--locked-mode"; "--configfile"; config; "--source"; source ]
                if restored.ExitCode <> 0 then false, output restored
                else
                    let build = [ "build"; "Fixture.csproj"; "--no-restore" ]
                    let clean = run build
                    if clean.ExitCode <> 0 then false, output clean
                    else
                        let sarif = Path.Combine(directory, "compiler.sarif")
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
        finally
            Directory.Delete(directory, true)

    let cases (root: string) : (string * Lazy<bool * string>) list =
        let scan guard fixture =
            let tree = Path.Combine(root, ".harness", "fixtures", guard, fixture)
            GuardRegistry.scanTree tree guard

        let expect name rule path line (scan: Lazy<GuardRegistry.GuardFinding list>) =
            name, lazy (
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

        [ expect "banned-api.logger-define" "RS0030" (source "Probe") 11 logger
          expect "banned-api.logger-define-scope" "RS0030" (source "Probe") 13 logger
          expect "banned-api.regex-enumerate-splits" "RS0030" (source "RegexStatic") 7 regex
          expect "banned-api.regex-type-only" "RS0030" (source "RegexStatic") 1 regex
          expect "banned-api.regex-aliased-type-only" "RS0030" (source "RegexStatic") 9 regex
          "banned-api.build-handwritten-generated-markers", lazy (checkBuild root)
          expect "banned.suppression-inactive-xml" "BANNED.suppression" "Directory.Build.targets" 3 inactive
          "banned-api.logger-generated", lazy (generated.Value.IsEmpty, String.Join("; ", List.map GuardRegistry.format generated.Value))
          expect "banned.suppression-blanket" "BANNED.suppression" (source "Blanket") 1 attributes
          expect "banned.suppression-lowercase-pragma" "BANNED.suppression" (source "Lowercase") 1 attributes
          expect "banned.suppression-module-check-id" "BANNED.suppression" (source "Module") 2 attributes
          expect "banned.justification-production-waiver" "BANNED.justification" (source "ProductionWaiver") 7 attributes
          expect "banned.justification-whitespace" "BANNED.justification" testMember 5 attributes
          "banned.justification-duplicate", lazy (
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
          expect "banned.symbols-missing" "BANNED.symbols" "tests/BannedSymbols.txt" 0 missing ]
