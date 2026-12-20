namespace Ghcp.Harness

open System
open System.IO

module SelfTestBanned =

    let cases (root: string) : (string * bool * string) list =
        let scan guard fixture =
            let tree = Path.Combine(root, ".harness", "fixtures", guard, fixture)
            GuardRegistry.scanTree tree guard

        let expect name rule path line (findings: GuardRegistry.GuardFinding list) =
            let atLocation (finding: GuardRegistry.GuardFinding) =
                finding.Rule = rule && finding.Path = path && finding.Line = line

            let hasScanFailure = findings |> List.exists (fun f -> f.Rule = "SCAN.host" || f.Rule = "SCAN.compilation-error" || f.Rule = "SCAN.fixture-owner")
            name, not hasScanFailure && List.exists atLocation findings, String.Join("; ", List.map GuardRegistry.format findings)

        let logger = scan "banned-api" "logger-define"
        let generated = scan "banned-api" "logger-generated"
        let attributes = scan "banned" "suppression-extra"
        let duplicateWaiver = scan "banned" "justification-duplicate"
        let category = scan "banned" "suppression-category-config"
        let overall = scan "banned" "suppression-global-config"
        let buildFiles = scan "banned" "suppression-build-files"
        let removedFromTests = scan "banned" "symbols-separated"
        let missing = scan "banned" "symbols-missing"

        let source name = "src/Ghcp/Features/Probe/" + name + ".cs"

        let testMember = "tests/Ghcp.CodecTests/Platform/WinRtAbiTests.cs"

        [ expect "banned-api.logger-define" "RS0030" (source "Probe") 11 logger
          expect "banned-api.logger-define-scope" "RS0030" (source "Probe") 13 logger
          "banned-api.logger-generated", generated.IsEmpty, String.Join("; ", List.map GuardRegistry.format generated)
          expect "banned.suppression-blanket" "BANNED.suppression" (source "Blanket") 1 attributes
          expect "banned.suppression-lowercase-pragma" "BANNED.suppression" (source "Lowercase") 1 attributes
          expect "banned.suppression-module-check-id" "BANNED.suppression" (source "Module") 2 attributes
          expect "banned.justification-production-waiver" "BANNED.justification" (source "ProductionWaiver") 7 attributes
          expect "banned.justification-whitespace" "BANNED.justification" testMember 5 attributes
          "banned.justification-duplicate",
          (duplicateWaiver |> List.map (fun f -> f.Rule, f.Path, f.Line)) = [ ("BANNED.justification", testMember, 8) ],
          String.Join("; ", List.map GuardRegistry.format duplicateWaiver)
          expect "banned.suppression-category-config" "BANNED.suppression" ".editorconfig" 0 category
          expect "banned.suppression-global-config" "BANNED.suppression" ".globalconfig" 0 overall
          expect "banned.suppression-targets" "BANNED.suppression" "Directory.Build.targets" 3 buildFiles
          expect "banned.suppression-csproj" "BANNED.suppression" "Fixture.csproj" 3 buildFiles
          expect "banned.symbols-separated" "BANNED.symbols" "tests/BannedSymbols.txt" 0 removedFromTests
          expect "banned.symbols-test-line" "BANNED.symbols" "tests/BannedSymbols.txt" 2 removedFromTests
          expect "banned.symbols-empty" "BANNED.symbols" "BannedSymbols.txt" 0 missing
          expect "banned.symbols-missing" "BANNED.symbols" "tests/BannedSymbols.txt" 0 missing ]
