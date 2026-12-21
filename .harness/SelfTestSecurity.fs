namespace Ghcp.Harness

open System
open System.IO

module SelfTestSecurity =

    let private scan root guard fixture : GuardRegistry.GuardFinding list =
        GuardRegistry.scanTree (Path.Combine(root, ".harness", "fixtures", guard, fixture)) guard

    let private scanFailures =
        set [ "SCAN.host"; "SCAN.compilation-error"; "SCAN.inactive-code"; "SCAN.roslyn-behind"
              "SCAN.sdk-mismatch"; "SCAN.fixture-owner"; "SCAN.restore" ]

    let private isScanFailure (finding: GuardRegistry.GuardFinding) = scanFailures.Contains finding.Rule

    let private at name (findings: GuardRegistry.GuardFinding list) path line expected =
        let focal, others =
            findings |> List.partition (fun finding -> finding.Path = path && finding.Line = line)

        let actual = focal |> List.map _.Rule |> Set.ofList
        let failures = others |> List.filter isScanFailure
        let passed = actual = Set.ofList expected && failures.IsEmpty
        let detail =
            if passed then
                sprintf "%s:%d: %s" path line (if actual.IsEmpty then "no findings" else String.Join(", ", actual))
            else
                String.Join("; ", (sprintf "expected %s:%d: %A" path line expected) :: List.map GuardRegistry.format (focal @ failures))

        name, passed, detail

    let primitiveCaseNames = [ "scrape.parsedtext-tokens" ]

    let private checkHostConfigAlias () =
        if OperatingSystem.IsWindows() then true, "Unix directory-alias case"
        else
            let temp = Directory.CreateTempSubdirectory("ghcp-host-config-")
            try
                let checkout = Directory.CreateDirectory(Path.Combine(temp.FullName, "checkout")).FullName
                let host = Directory.CreateDirectory(Path.Combine(temp.FullName, "host")).FullName
                let writeConfig directory fileName endpoint =
                    File.WriteAllText(Path.Combine(directory, fileName),
                        sprintf "<configuration><packageSources><clear/><add key='nuget.org' value='%s'/></packageSources></configuration>" endpoint)
                writeConfig checkout "nuget.config" "https://api.nuget.org/v3/index.json"
                let hostName = "host.config"
                writeConfig host hostName "https://www.nuget.org/api/v2"
                writeConfig checkout hostName "https://www.nuget.org/api/v2"
                let hostAlias = Directory.CreateSymbolicLink(Path.Combine(temp.FullName, "host-alias"), host).FullName
                let repoAlias = Directory.CreateSymbolicLink(Path.Combine(temp.FullName, "checkout-alias"), checkout).FullName
                let fileAlias = File.CreateSymbolicLink(Path.Combine(temp.FullName, "file-alias.config"), Path.Combine(host, hostName)).FullName
                let check path = RestorePolicy.checkRepository checkout (Some path)
                let refused = function
                    | Error findings -> findings |> List.exists (fun (finding: RestorePolicy.Finding) -> finding.Rule = "LOCK.feed" && finding.Path = "--configfile")
                    | Ok _ -> false
                let hostAccepted = check (Path.Combine(hostAlias, hostName)) |> Result.isOk
                let repoRefused = check (Path.Combine(repoAlias, hostName)) |> refused
                let linkRefused = check fileAlias |> refused
                hostAccepted && repoRefused && linkRefused,
                sprintf "aliased host accepted=%b; aliased checkout and file link refused=%b,%b" hostAccepted repoRefused linkRefused
            finally
                temp.Delete(true)

    let private checkUnsafeSourceAttributes () =
        let temp = Directory.CreateTempSubdirectory("ghcp-source-attributes-")
        try
            let config = Path.Combine(temp.FullName, "nuget.config")
            let endpoint = "https://api.nuget.org/v3/index.json"
            let source attributes = sprintf "<clear/><add key='nuget.org' value='%s' %s/>" endpoint attributes
            let write sources audit =
                File.WriteAllText(config, sprintf "<configuration><packageSources>%s</packageSources><auditSources>%s</auditSources></configuration>" sources audit)
                RestorePolicy.checkRepository temp.FullName None
            let accepted = write (source "protocolVersion='3'") (source "") |> Result.isOk
            let rejected (result: Result<RestorePolicy.Config, RestorePolicy.Finding list>) =
                match result with
                | Error [ finding ] -> finding.Rule = "LOCK.feed" && finding.Path = "nuget.config" && finding.Line = 1
                | _ -> false
            // Only the XML validator sees this input; the test never restores from it.
            let tls = rejected (write (source "disableTLSCertificateValidation='true'") (source ""))
            let unknown = rejected (write (source "") (source "exampleAttribute='false'"))
            accepted && tls && unknown, sprintf "supported protocol accepted=%b; TLS opt-out and unknown audit attributes refused=%b,%b" accepted tls unknown
        finally
            temp.Delete(true)

    let private checkRestoreGraph root =
        let temp = Directory.CreateTempSubdirectory("ghcp-bound-restore-")
        try
            let checkout = Directory.CreateDirectory(Path.Combine(temp.FullName, "checkout")).FullName
            File.Copy(Path.Combine(root, "global.json"), Path.Combine(checkout, "global.json"))
            File.Copy(Path.Combine(root, "nuget.config"), Path.Combine(checkout, "nuget.config"))
            let target = "Probe.csproj"
            let input = "Probe.include"
            let import = Path.Combine(checkout, input)
            File.WriteAllText(Path.Combine(checkout, target), """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework><RestorePackagesWithLockFile>true</RestorePackagesWithLockFile></PropertyGroup><Import Project="Probe.include" /></Project>""")
            File.WriteAllText(Path.Combine(checkout, "packages.lock.json"), """{"version":1,"dependencies":{"net11.0":{}}}""")
            // Simulate the documented operator audit override in this package-free fixture only.
            let environment = DotNet.environment @ [ "NuGetAudit", Some "false"; "NUGET_PACKAGES", Some(Path.Combine(temp.FullName, "packages")) ]
            let describe findings = String.Join("; ", List.map RestorePolicy.format findings)
            let accept configPath =
                RestorePolicy.checkRepository checkout configPath
                |> Result.bind (RestorePolicy.checkGraph checkout environment target [] None None)
            File.WriteAllText(import, """<Project TreatAsLocalProperty="RestoreConfigFile" />""")
            let localRefused, detail =
                match accept None with
                | Error [ finding ] when finding.Rule = "LOCK.feed" && finding.Path = input && finding.Line = 1 -> true, RestorePolicy.format finding
                | Error findings -> false, describe findings
                | Ok _ -> false, "local declaration in evaluated import was accepted"
            let props = "Probe.props"
            let propsPath = Path.Combine(checkout, props)
            File.WriteAllText(propsPath, "<Project><PropertyGroup><RestoreSources /></PropertyGroup></Project>")
            let emptyRefused =
                match accept None with
                | Error [ finding ] when finding.Rule = "LOCK.feed" && finding.Path = props && finding.Line = 1 -> true, RestorePolicy.format finding
                | Error findings -> false, describe findings
                | Ok _ -> false, "empty source override was accepted"
            File.Delete propsPath
            File.WriteAllText(import, """<Project><Target Name="CustomAfterGraph" AfterTargets="GenerateRestoreGraphFile"><Message Text="Unexpected graph target" /></Target></Project>""")
            let customRefused =
                match accept None with
                | Error [ finding ] when finding.Rule = "SCAN.restore" && finding.Path = target
                                         && finding.Message = "restore graph was not produced solely by the approved SDK writer" ->
                    true, RestorePolicy.format finding
                | Error findings -> false, describe findings
                | Ok _ -> false, "checkout target executed during SDK graph generation was accepted"
            File.WriteAllText(import, "<Project />")
            let hostConfig = Path.Combine(temp.FullName, "operator.config")
            File.WriteAllText(hostConfig, """<configuration><packageSources><clear/><add key="nuget.org" value="https://www.nuget.org/api/v2/" protocolVersion="2"/></packageSources></configuration>""")
            let bound, restored =
                match accept (Some hostConfig) with
                | Error findings -> false, describe findings
                | Ok graph ->
                    // An ordinary build input disappears after graph capture. A second evaluation would fail.
                    File.Delete import
                    match RestorePolicy.restore checkout environment (TimeSpan.FromSeconds 30.0) graph with
                    | Ok result -> result.ExitCode = 0, result.Stdout + result.Stderr
                    | Error findings -> false, describe findings
            (localRefused, detail), emptyRefused, customRefused, (bound, restored)
        finally
            temp.Delete(true)

    let cases root : (string * string list * Lazy<bool * string>) list =
        let trust = lazy (scan root "trust-guard" "security-regressions")
        let operations = "src/Ghcp/Features/Probe/TrustOperations.cs"
        let anchors = "src/Ghcp/Features/UpstreamDispatch/UpstreamTrustAnchors.cs"
        let snapshot = "tests/Ghcp.HostTests/Platform/TrustStoreSnapshot.cs"
        let store = "TRUST.banned-store-access"
        let client = "TRUST.create-client-constant"

        let comment = lazy (scan root "trust-guard" "fail-allowlist-missing")
        let commentResult =
            "bypass.trust-guard/fail-allowlist-comment", [ "TRUST.allowlist-missing" ], lazy (
                match comment.Value with
                | [ finding ] when finding.Rule = "TRUST.allowlist-missing" && finding.Path = anchors && finding.Line = 0 ->
                    true, GuardRegistry.format finding
                | findings -> false, String.Join("; ", List.map GuardRegistry.format findings))

        let expect name (scan: Lazy<GuardRegistry.GuardFinding list>) path line rules =
            name, rules, lazy (let _, passed, detail = at name scan.Value path line rules in passed, detail)

        let platform = lazy (scan root "platform-guard" "security-regressions")
        let platformProbe = "src/Ghcp/Features/Probe/InteropAndBroker.cs"
        let dependency = lazy (scan root "dependency-guard" "security-regressions")
        let dependencyProbe = "src/Ghcp/DependencyReferences.cs"
        let usingDirective = lazy (scan root "dependency-guard" "fail-csharp")
        let secretProperty = lazy (scan root "secret-log-guard" "fail-property-projection")
        let secretSuppression = lazy (scan root "secret-log-guard" "fail-template-suppression")
        let secretProbe = "src/Ghcp/Features/Probe/Probe.cs"

        let secretCasing = lazy (scan root "secret-log-guard" "fail-template-casing")
        let legacyStore = lazy (scan root "trust-guard" "fail-ban-x509store")
        let dependencyTargets = "Directory.Build.targets"
        let restoreGraph = lazy (checkRestoreGraph root)

        [ commentResult
          "restore-policy.host-config-ancestor-alias", [ "LOCK.feed" ], lazy (checkHostConfigAlias ())
          "restore-policy.unsafe-source-attributes", [ "LOCK.feed" ], lazy (checkUnsafeSourceAttributes ())
          "restore-policy.evaluated-import-local-property", [ "LOCK.feed" ], lazy (let local, _, _, _ = restoreGraph.Value in local)
          "restore-policy.empty-source-override", [ "LOCK.feed" ], lazy (let _, empty, _, _ = restoreGraph.Value in empty)
          "restore-policy.custom-graph-target", [ "SCAN.restore" ], lazy (let _, _, custom, _ = restoreGraph.Value in custom)
          "restore-policy.bound-graph", [ "SCAN.restore" ], lazy (let _, _, _, bound = restoreGraph.Value in bound)
          "trust-guard.legacy-store-line-multiset", [ store ], lazy (
              let findings = legacyStore.Value
              let focal = findings |> List.filter (fun (f: GuardRegistry.GuardFinding) -> f.Path = "src/Ghcp/Features/Probe/Probe.cs" && f.Line = 7) |> List.map _.Rule
              focal = [ store; store ] && not (List.exists isScanFailure findings),
              String.Join("; ", List.map GuardRegistry.format findings))
          expect "trust-guard.fail-target-typed-store" trust operations 9 [ store ]
          expect "trust-guard.fail-target-typed-handler" trust operations 10 [ "TRUST.handler-factory-allowlist" ]
          expect "trust-guard.fail-policy-initializer" trust operations 11 [ store ]
          expect "trust-guard.fail-chain-policy-member" trust operations 12 [ store ]
          expect "trust-guard.fail-bound-policy-coalesce" trust operations 13 [ store ]
          expect "trust-guard.fail-default-create-client" trust operations 14 [ client ]
          expect "trust-guard.fail-named-literal-client" trust operations 15 [ client ]
          expect "trust-guard.pass-unrelated-create-client" trust operations 16 []
          expect "trust-guard.pass-converted-const-client" trust operations 18 []
          expect "trust-guard.fail-store-method-group" trust operations 20 [ store ]
          expect "trust-guard.fail-add-http-client-method-group" trust operations 21 [ "TRUST.handler-factory-allowlist" ]
          expect "trust-guard.fail-policy-collection-mutation" trust operations 22 [ store ]
          expect "trust-guard.fail-policy-deconstruction" trust operations 23 [ store ]
          expect "trust-guard.fail-chain-deconstruction" trust operations 24 [ store ]
          expect "trust-guard.fail-numeric-verification-flags" trust operations 25 [ "TRUST.banned-verification-flags" ]
          expect "trust-guard.pass-unrelated-collection" trust operations 26 []
          expect "trust-guard.fail-store-type-references" trust operations 27 [ store ]
          expect "trust-guard.fail-create-client-method-group" trust operations 28 [ client ]
          expect "trust-guard.fail-policy-collection-indexer" trust operations 29 [ store ]
          expect "trust-guard.fail-policy-collection-alias" trust operations 33 [ store ]
          expect "trust-guard.fail-policy-collection-escape" trust operations 37 [ store ]
          expect "trust-guard.pass-policy-collection-count" trust operations 38 []
          expect "trust-guard.fail-generic-factory-call" trust operations 39 [ client ]
          expect "trust-guard.fail-generic-factory-method-group" trust operations 40 [ client ]
          expect "trust-guard.pass-generic-factory-constant" trust operations 41 []
          expect "trust-guard.fail-inherited-factory-call" trust operations 42 [ client ]
          expect "trust-guard.fail-inherited-factory-method-group" trust operations 43 [ client ]
          expect "trust-guard.pass-unrelated-base-client" trust operations 44 []
          expect "trust-guard.fail-nonpublic-const-client" trust operations 45 [ client ]
          expect "trust-guard.fail-constrained-factory-call" trust operations 46 [ client ]
          expect "trust-guard.fail-constrained-factory-method-group" trust operations 47 [ client ]
          expect "trust-guard.pass-custom-root-policy" trust anchors 12 []
          expect "trust-guard.fail-other-allowlisted-file-policy" trust anchors 13 [ store ]
          expect "trust-guard.fail-snapshot-using-header" trust snapshot 9 [ "TRUST.snapshot-allowlist"; store ]
          expect "trust-guard.pass-snapshot-readonly-open" trust snapshot 14 []
          expect "trust-guard.fail-snapshot-if-header" trust snapshot 15 [ "TRUST.snapshot-allowlist" ]
          expect "trust-guard.pass-snapshot-foreach-header" trust snapshot 19 []
          expect "trust-guard.fail-snapshot-machine-key" trust snapshot 25 [ "TRUST.macos-key-storage" ]
          expect "platform-guard.fail-native-library-type-alias" platform platformProbe 9 [ "R9.interop-outside-platform" ]
          expect "platform-guard.fail-static-broker-member" platform platformProbe 10 [ "R9.broker-type" ]
          expect "platform-guard.fail-target-typed-broker" platform platformProbe 12 [ "R9.broker-type" ]
          expect "platform-guard.fail-inferred-broker-seam" platform platformProbe 13 [ "R9.broker-seam" ]
          expect "platform-guard.pass-lookalike-interop-attribute" platform platformProbe 15 []
          expect "dependency-guard.fail-bound-using" usingDirective "src/Ghcp/ProhibitedImport.cs" 1 [ "DEPEND.prohibited-source" ]
          expect "dependency-guard.fail-member-access" dependency dependencyProbe 7 [ "DEPEND.prohibited-source" ]
          expect "dependency-guard.fail-aliased-member-access" dependency dependencyProbe 8 [ "DEPEND.prohibited-source" ]
          expect "dependency-guard.fail-raw-literal-client-prefix" dependency dependencyProbe 9 [ "DEPEND.prohibited-source" ]
          expect "dependency-guard.pass-identity-model-literal" dependency dependencyProbe 10 []
          expect "dependency-guard.fail-project-xml" dependency "Fixture.proj" 3 [ "DEPEND.prohibited-source" ]
          expect "dependency-guard.fail-windows-hint-path" dependency "Fixture.proj" 5 [ "DEPEND.prohibited-source" ]
          expect "dependency-guard.fail-unix-assembly-path" dependency "Fixture.proj" 8 [ "DEPEND.prohibited-source" ]
          expect "dependency-guard.fail-display-name-identity" dependency "Fixture.proj" 10 [ "DEPEND.prohibited-source" ]
          expect "dependency-guard.pass-identity-model-path" dependency "Fixture.proj" 12 []
          "scrape.parsedtext-tokens", [ "DEPEND.prohibited-source" ], lazy (
              let findings = dependency.Value
              let targets = findings |> List.filter (fun finding -> finding.Path = dependencyTargets)
              (targets |> List.map (fun (f: GuardRegistry.GuardFinding) -> f.Rule, f.Line)) = [ ("DEPEND.prohibited-source", 3) ]
              && not (List.exists isScanFailure findings),
              String.Join("; ", List.map GuardRegistry.format targets))
          expect "secret-log-guard.fail-template-casing" secretCasing secretProbe 10 [ "SECRETLOG.banned-placeholder" ]
          expect "secret-log-guard.fail-template-casing-scope" secretCasing secretProbe 13 [ "SECRETLOG.banned-placeholder" ]
          expect "secret-log-guard.pass-escaped-template-key" secretCasing secretProbe 16 []
          expect "secret-log-guard.fail-template-destructure-sigil" secretCasing secretProbe 19 [ "SECRETLOG.banned-placeholder" ]
          expect "secret-log-guard.pass-template-sigil-counter" secretCasing secretProbe 22 []
          expect "secret-log-guard.fail-property-projection" secretProperty secretProbe 16 [ "SECRETLOG.banned-placeholder" ]
          expect "secret-log-guard.fail-template-suppression" secretSuppression secretProbe 3 [ "SCAN.compilation-error" ] ]
