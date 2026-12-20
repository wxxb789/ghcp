namespace Ghcp.Harness

module SelfTestHost =

    open System
    open System.IO

    let private write (root: string) (relative: string) (content: string) : unit =
        let path = Path.Combine(root, relative)
        let directory = Path.GetDirectoryName path
        if not (String.IsNullOrEmpty directory) then Directory.CreateDirectory directory |> ignore
        File.WriteAllText(path, content)

    let private fixtureScan (root: string) (guard: string) (files: (string * string) list) : HostFinding list =
        let path =
            Path.Combine(root, ".harness", "fixtures", "host-selftest-" + Guid.NewGuid().ToString("N"))

        Directory.CreateDirectory path |> ignore

        try
            for relative, content in files do
                write path relative content

            GuardRegistry.scanTree path guard |> List.map (fun finding -> { Rule = finding.Rule; Path = finding.Path; Line = finding.Line; Message = finding.Message })
        finally
            if Directory.Exists path then Directory.Delete(path, true)

    let private hasRule (rule: string) (findings: HostFinding list) : bool =
        findings |> List.exists (fun finding -> String.Equals(finding.Rule, rule, StringComparison.Ordinal))

    let cases (root: string) : (string * bool * string) list =
        let hostMissing = AnalyzerHost.missingOutFinding 0 ""
        let hostMissingCase =
            "scan.host-missing-out", hasRule "SCAN.host" hostMissing, "missing out.json"

        let sdkRoot = Path.Combine(root, "sdk", "11.0.101")
        let query =
            { FullPath = Path.Combine(root, "src", "Ghcp", "Ghcp.csproj")
              RelativePath = "src/Ghcp/Ghcp.csproj"
              Properties =
                Map.ofList
                    [ "RoslynTargetsPath", Path.Combine(sdkRoot, "Roslyn", "bincore")
                      "NETCoreSdkVersion", "11.0.101" ]
              CompileFiles = []
              References = []
              Analyzers = []
              EditorConfigFiles = [] }
        let identity =
            { Roslyn = "0"
              RoslynPath = Path.Combine(root, "wrong", "Microsoft.CodeAnalysis.dll")
              Fcs = "0"
              FcsPath = Path.Combine(root, "wrong", "FSharp", "FSharp.Compiler.Service.dll")
              Sdk = "11.0.101"
              RuntimeDir = "" }
        let sdkFindings = AnalyzerHost.checkHostIdentity root (Some query) identity
        let sdkCase =
            "scan.sdk-mismatch", hasRule "SCAN.sdk-mismatch" sdkFindings, "sdk identity"

        let restoreCase =
            "scan.restore",
            (match AnalyzerHostSupport.ensureRestored root ".harness/fixtures/selftest-missing.csproj" with
             | Error _ -> true
             | Ok() -> false),
            "missing project restore"

        let behindCase =
            "scan.roslyn-behind",
            (RoslynSupport.behind (Version(13, 0)) (Version(14, 0))
             && not (RoslynSupport.behind (Version(14, 0)) (Version(13, 0)))),
            "latest below supported maximum"

        let compilationFindings =
            fixtureScan
                root
                "platform-guard"
                [ ("src/Ghcp/Features/Probe/Probe.cs",
                   """namespace Ghcp.Features.Probe;
public sealed class Probe
{
    public int Value() => "not an integer";
}
"""
                   ) ]
        let compilationCase =
            "scan.compilation-error", hasRule "SCAN.compilation-error" compilationFindings, "fixture compile error"

        let inactiveFindings =
            fixtureScan
                root
                "platform-guard"
                [ ("src/Ghcp/Features/Probe/Probe.cs",
                   """#if false
namespace Ghcp.Features.Probe;
public sealed class DisabledCode { }
#endif
namespace Ghcp.Features.Probe;
public sealed class Probe { }
"""
                   ) ]
        let inactiveCase =
            "scan.inactive-code", hasRule "SCAN.inactive-code" inactiveFindings, "disabled preprocessor text"

        let ownerFindings =
            fixtureScan
                root
                "platform-guard"
                [ ("tests/Unknown/Probe.cs",
                   """namespace Ghcp.CodecTests;
public sealed class Probe { }
"""
                   ) ]
        let ownerCase =
            "scan.fixture-owner", hasRule "SCAN.fixture-owner" ownerFindings, "fixture owner path"

        let temporaryRelative = ".harness/SelfTestUncheckedProbe.fs"
        let temporaryPath = Path.Combine(root, temporaryRelative)
        let uncheckedCase =
            try
                File.WriteAllText(temporaryPath, "module SelfTestUncheckedProbe\nlet value = 1\n")
                let findings = AnalyzerHost.scan root "scrape-guard"
                "scrape.unchecked-file",
                hasRule "SCRAPE.unchecked-file" findings,
                temporaryRelative
            finally
                if File.Exists temporaryPath then File.Delete temporaryPath

        [ hostMissingCase
          sdkCase
          restoreCase
          behindCase
          compilationCase
          inactiveCase
          ownerCase
          uncheckedCase ]
