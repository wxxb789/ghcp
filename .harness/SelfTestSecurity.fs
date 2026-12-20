namespace Ghcp.Harness

open System
open System.IO

module SelfTestSecurity =

    let private scan root guard fixture =
        GuardRegistry.scanTree (Path.Combine(root, ".harness", "fixtures", guard, fixture)) guard

    let private scanFailures =
        set [ "SCAN.host"; "SCAN.compilation-error"; "SCAN.inactive-code"; "SCAN.roslyn-behind"
              "SCAN.sdk-mismatch"; "SCAN.fixture-owner"; "SCAN.restore" ]

    let private at name (findings: GuardRegistry.GuardFinding list) path line expected =
        let focal, others =
            findings |> List.partition (fun finding -> finding.Path = path && finding.Line = line)

        let actual = focal |> List.map _.Rule |> Set.ofList
        let failures = others |> List.filter (fun finding -> scanFailures.Contains finding.Rule)
        let passed = actual = Set.ofList expected && failures.IsEmpty
        let detail =
            if passed then
                sprintf "%s:%d: %s" path line (if actual.IsEmpty then "no findings" else String.Join(", ", actual))
            else
                String.Join("; ", (sprintf "expected %s:%d: %A" path line expected) :: List.map GuardRegistry.format (focal @ failures))

        name, passed, detail

    let cases root : (string * bool * string) list =
        let trust = scan root "trust-guard" "security-regressions"
        let operations = "src/Ghcp/Features/Probe/TrustOperations.cs"
        let anchors = "src/Ghcp/Features/UpstreamDispatch/UpstreamTrustAnchors.cs"
        let snapshot = "tests/Ghcp.HostTests/Platform/TrustStoreSnapshot.cs"
        let store = "TRUST.banned-store-access"
        let client = "TRUST.create-client-constant"

        let comment = scan root "trust-guard" "fail-allowlist-missing"
        let commentResult =
            let name = "bypass.trust-guard/fail-allowlist-comment"

            match comment with
            | [ finding ] when finding.Rule = "TRUST.allowlist-missing" && finding.Path = anchors && finding.Line = 0 ->
                name, true, GuardRegistry.format finding
            | _ -> name, false, String.Join("; ", List.map GuardRegistry.format comment)

        let platform = scan root "platform-guard" "security-regressions"
        let platformProbe = "src/Ghcp/Features/Probe/InteropAndBroker.cs"
        let dependency = scan root "dependency-guard" "security-regressions"
        let dependencyProbe = "src/Ghcp/DependencyReferences.cs"
        let usingDirective = scan root "dependency-guard" "fail-csharp"
        let secretProperty = scan root "secret-log-guard" "fail-property-projection"
        let secretSuppression = scan root "secret-log-guard" "fail-template-suppression"
        let secretProbe = "src/Ghcp/Features/Probe/Probe.cs"

        [ commentResult
          at "trust-guard.fail-target-typed-store" trust operations 9 [ store ]
          at "trust-guard.fail-target-typed-handler" trust operations 10 [ "TRUST.handler-factory-allowlist" ]
          at "trust-guard.fail-policy-initializer" trust operations 11 [ store ]
          at "trust-guard.fail-chain-policy-member" trust operations 12 [ store ]
          at "trust-guard.fail-bound-policy-coalesce" trust operations 13 [ store ]
          at "trust-guard.fail-default-create-client" trust operations 14 [ client ]
          at "trust-guard.fail-named-literal-client" trust operations 15 [ client ]
          at "trust-guard.pass-unrelated-create-client" trust operations 16 []
          at "trust-guard.pass-converted-const-client" trust operations 18 []
          at "trust-guard.pass-custom-root-policy" trust anchors 12 []
          at "trust-guard.fail-other-allowlisted-file-policy" trust anchors 13 [ store ]
          at "trust-guard.fail-snapshot-using-header" trust snapshot 9 [ "TRUST.snapshot-allowlist"; store ]
          at "trust-guard.pass-snapshot-readonly-open" trust snapshot 14 []
          at "trust-guard.fail-snapshot-if-header" trust snapshot 15 [ "TRUST.snapshot-allowlist" ]
          at "trust-guard.pass-snapshot-foreach-header" trust snapshot 19 []
          at "trust-guard.fail-snapshot-machine-key" trust snapshot 25 [ "TRUST.macos-key-storage" ]
          at "platform-guard.fail-native-library-type-alias" platform platformProbe 9 [ "R9.interop-outside-platform" ]
          at "platform-guard.fail-static-broker-member" platform platformProbe 10 [ "R9.broker-type" ]
          at "platform-guard.fail-target-typed-broker" platform platformProbe 12 [ "R9.broker-type" ]
          at "platform-guard.fail-inferred-broker-seam" platform platformProbe 13 [ "R9.broker-seam" ]
          at "platform-guard.pass-lookalike-interop-attribute" platform platformProbe 15 []
          at "dependency-guard.fail-bound-using" usingDirective "src/Ghcp/ProhibitedImport.cs" 1 [ "DEPEND.prohibited-source" ]
          at "dependency-guard.fail-member-access" dependency dependencyProbe 7 [ "DEPEND.prohibited-source" ]
          at "dependency-guard.fail-aliased-member-access" dependency dependencyProbe 8 [ "DEPEND.prohibited-source" ]
          at "dependency-guard.fail-raw-literal-client-prefix" dependency dependencyProbe 9 [ "DEPEND.prohibited-source" ]
          at "dependency-guard.pass-identity-model-literal" dependency dependencyProbe 10 []
          at "secret-log-guard.fail-property-projection" secretProperty secretProbe 16 [ "SECRETLOG.banned-placeholder" ]
          at "secret-log-guard.fail-template-suppression" secretSuppression secretProbe 3 [ "SCAN.compilation-error" ] ]
