namespace Ghcp.Harness

module SelfTestGuardCases =

    open System
    open System.IO

    let formatRules (rules: string list) : string =
        if rules.IsEmpty then
            "0 findings"
        else
            String.Join(", ", rules |> List.distinct)

    let private fixtureRoot (root: string) (guard: string) (case: string) : string =
        Path.Combine(root, ".harness", "fixtures", guard, case)

    /// Guard -> failing fixture case -> the rule id that case must produce.
    let private expectations : (string * string * string) list =
        [ "platform-guard", "fail-os-check", "R9.os-check-outside-platform"
          "platform-guard", "fail-static-import", "R9.os-check-outside-platform"
          "platform-guard", "fail-using-alias", "R9.os-check-outside-platform"
          "platform-guard", "fail-nested-platform", "R9.os-check-outside-platform"
          "platform-guard", "fail-directive", "R9.platform-directive"
          "platform-guard", "fail-interop", "R9.interop-outside-platform"
          "platform-guard", "fail-broker-name", "R9.broker-type"
          "platform-guard", "fail-broker-seam", "R9.broker-seam"
          "dependency-guard", "fail-project", "DEPEND.prohibited-source"
          "dependency-guard", "fail-central", "DEPEND.prohibited-source"
          "dependency-guard", "fail-lock", "DEPEND.prohibited-source"
          "dependency-guard", "fail-targets", "DEPEND.prohibited-source"
          "dependency-guard", "fail-csharp", "DEPEND.prohibited-source"
          "slice-deps-guard", "fail-unlisted", "SLICE.unlisted-dependency"
          "slice-deps-guard", "fail-unqualified", "SLICE.unlisted-dependency"
          "slice-deps-guard", "fail-global-using", "SLICE.unlisted-dependency"
          "workflow-guard", "fail-unpinned", "WF.action-unpinned"
          "workflow-guard", "fail-quoted-uses", "WF.action-unpinned"
          "workflow-guard", "fail-yaml-unpinned", "WF.action-unpinned"
          "workflow-guard", "fail-permissions", "WF.permissions-missing"
          "workflow-guard", "fail-write-all", "WF.permissions-missing"
          "workflow-guard", "fail-contents-write", "WF.permissions-missing"
          "workflow-guard", "fail-job-permissions", "WF.permissions-missing"
          "workflow-guard", "fail-job-write-all", "WF.permissions-missing"
          "workflow-guard", "fail-telemetry", "WF.telemetry-env"
          "workflow-guard", "fail-job-telemetry", "WF.telemetry-env"
          "workflow-guard", "fail-flow-telemetry", "WF.telemetry-env"
          "workflow-guard", "fail-rids", "WF.tier1-rids"
          "workflow-guard", "fail-pin", "WF.setup-dotnet-pin"
          "workflow-guard", "fail-egress-missing", "WF.egress-deny-job"
          "workflow-guard", "fail-egress-continue", "WF.egress-deny-job"
          "workflow-guard", "fail-egress-no-unshare", "WF.egress-deny-job"
          "workflow-guard", "fail-egress-no-setpriv", "WF.egress-deny-job"
          "workflow-guard", "fail-testingplatform-telemetry", "WF.telemetry-env"
          "workflow-guard", "fail-shallow-guards", "WF.guards-full-history"
          "workflow-guard", "fail-no-evidence-base", "WF.guards-full-history"
          "egress-guard", "fail-detector-missing", "EGRESS.detector-missing"
          "evidence-guard", "fail-log-missing", "MUT.log-missing"
          "evidence-guard", "fail-log-name", "MUT.log-name"
          "evidence-guard", "fail-not-run", "MUT.not-run"
          "evidence-guard", "fail-orphan-log", "MUT.orphan-log"
          "evidence-guard", "fail-format", "MUT.format"
          "evidence-guard", "fail-single-change", "MUT.single-change"
          "evidence-guard", "fail-mutation-cell", "MUT.mutation-cell"
          "evidence-guard", "fail-commit-unknown", "MUT.commit-unknown"
          "evidence-guard", "fail-old-text", "MUT.old-text"
          "evidence-guard", "fail-header-mismatch", "MUT.header-mismatch"
          "evidence-guard", "fail-test-name", "MUT.test-name"
          "evidence-guard", "fail-red-not-failed", "MUT.red-not-failed"
          "evidence-guard", "fail-green-not-passed", "MUT.green-not-passed"
          "evidence-guard", "fail-duplicate-output", "MUT.duplicate-output"
          "evidence-guard", "fail-size", "MUT.size"
          "evidence-guard", "fail-noncanonical-table", "MUT.noncanonical-table"
          "evidence-guard", "fail-lifecycle", "MUT.lifecycle"
          "evidence-guard", "fail-base-unresolved", "MUT.base-unresolved"
          "filetype-guard", "fail-script", "FT.script"
          "filetype-guard", "fail-output", "FT.generated-directory"
          "lockfile-guard", "fail-missing-lock", "LOCK.missing-lockfile"
          "lockfile-guard", "fail-feed", "LOCK.feed"
          "lockfile-guard", "fail-il-nowarn", "LOCK.il-nowarn"
          "lockfile-guard", "fail-testhost", "LOCK.testhost-codec"
          "lockfile-guard", "fail-project-reference", "LOCK.testhost-codec"
          "lockfile-guard", "fail-testhost-lock", "LOCK.testhost-codec"
          "lockfile-guard", "fail-testhost-props", "LOCK.testhost-codec"
          "lockfile-guard", "fail-nested-feed", "LOCK.feed"
          "lockfile-guard", "fail-trim-suppression", "LOCK.il-nowarn"
          "lockfile-guard", "fail-ui-lock", "LOCK.ui-lockfile"
          "secret-log-guard", "fail-token", "SECRETLOG.banned-placeholder"
          "secret-log-guard", "fail-body", "SECRETLOG.banned-placeholder"
          "secret-log-guard", "fail-const-template", "SECRETLOG.banned-placeholder"
          "secret-log-guard", "fail-const-other-class", "SECRETLOG.banned-placeholder"
          "secret-log-guard", "fail-access-tokens", "SECRETLOG.banned-placeholder"
          "secret-log-guard", "fail-authorization-bytes", "SECRETLOG.banned-placeholder"
          "secret-log-guard", "fail-prompt", "SECRETLOG.banned-placeholder" ]

    /// Records one case per failing fixture. Evidence-guard fixtures need a git tree, so the caller
    /// supplies that scan; every other guard is scanned from its static fixture.
    let recordCases
        (root: string)
        (evidenceRules: string -> string list)
        (record: string -> bool -> string -> unit) : unit =
        for guard, caseName, rule in
            expectations @ NativeInteropGuardCases.expectations @ SelfTestTrust.trustExpectations do
            let rules =
                if guard = "evidence-guard" then
                    evidenceRules caseName
                else
                    GuardRegistry.scanTree (fixtureRoot root guard caseName) guard
                    |> List.map (fun finding -> finding.Rule)

            record (sprintf "%s.%s" guard caseName) (List.contains rule rules) (formatRules rules)
