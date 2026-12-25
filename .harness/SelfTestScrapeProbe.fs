namespace Ghcp.Harness

/// The scrape self-test's planted-tree cases that do not need the scanner's own helpers: the seed scan and the
/// corpus caller gate. They live here to keep `SelfTestScrape.fs` inside the LOC budget.
module SelfTestScrapeProbe =

    open System
    open System.IO

    let private makeRoot (root: string) : string = SelfTestScrapeFixture.makeRoot root "scrape-selftest"
    let private write = SelfTestScrapeFixture.write
    let private scan = SelfTestScrapeFixture.scan

    let seedCase root priorScan =
        let findings = priorScan |> Option.defaultWith (fun () -> GuardRegistry.scan root "scrape-guard")
        let unexpected = findings |> List.filter (fun (f: GuardRegistry.GuardFinding) -> f.Rule = "SCRAPE.primitive-body" || f.Rule = "SCRAPE.primitive-signature" || f.Rule = "SCAN.host" || f.Rule = "SCAN.compilation-error" || f.Rule = "SCRAPE.unchecked-file")
        unexpected.IsEmpty, String.Join("; ", unexpected |> List.map _.Message)

    /// A corpus text primitive is only safe while its caller list is enforced: the fixture registers the binding,
    /// declares it in a stub, calls it from a file the registry does not list, and expects the caller finding. The
    /// caller file sits at the fixture root so the project compiles the stub first.
    let primitiveCallerCase (root: string) (caseId: string) (binding: string) (signature: string) (memberDecl: string) (call: string) : bool * string =
        let path = makeRoot root
        let name = "useCase"

        write path "goals/0007b-probe.md" "# Probe\n\nStatus: Ready\n"
        write path ".harness/scrape-waivers.json" """{"schema":1,"waivers":[]}"""
        write path ".harness/parser-primitives-planned.json" """{"schema":1,"planned":[]}"""
        write path ".harness/parser-primitives.json" (sprintf """{"schema":1,"primitives":[{"binding":"%s","signature":"%s","callers":[],"kind":"exact","reason":"probe","decision":"primitive-%s","mustFail":"%s"}]}""" binding signature binding caseId)
        write path ".harness/ParsedText.fs" (sprintf """namespace Ghcp.Harness
type ParsedText = private ParsedText of string
[<Struct>]
type RuleText = RuleText of string
[<AutoOpen>]
module Producers =
    type ParsedText with
        %s
""" memberDecl)
        write path "unlisted_corpus.fs" (sprintf """namespace Ghcp.Harness
module UnlistedCorpusCaller =
    let %s (leaf: ParsedText) (separator: RuleText) (needle: string) = %s
""" name call)
        let findings = scan path
        let expected = sprintf "primitive %s called from unlisted caller unlisted_corpus.fs:Ghcp.Harness.UnlistedCorpusCaller.%s" binding name
        let messages = findings |> List.map (fun finding -> finding.Rule, finding.Message)

        // The fixture registry is not the branch registry, so body and planned-entry notes are expected here; the
        // case is about the caller gate only.
        let cited =
            messages
            |> List.filter (fun (rule, _) -> rule = "SCRAPE.primitive-caller")

        cited = [ ("SCRAPE.primitive-caller", expected) ], sprintf "%A" messages
