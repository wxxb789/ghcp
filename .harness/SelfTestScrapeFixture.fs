namespace Ghcp.Harness

/// Fixture plumbing shared by the scrape self-tests: one throwaway tree per case, scanned and removed.
module SelfTestScrapeFixture =

    open System
    open System.IO

    let makeRoot (root: string) (name: string) : string =
        let path = Path.Combine(root, ".harness", "fixtures", name + "-" + Guid.NewGuid().ToString("N"))
        Directory.CreateDirectory path |> ignore
        path

    let write (root: string) (relative: string) (content: string) : unit =
        let path = Path.Combine(root, relative)
        let directory = Path.GetDirectoryName path
        if not (String.IsNullOrEmpty directory) then Directory.CreateDirectory directory |> ignore
        File.WriteAllText(path, content)

    let read (root: string) (relative: string) : string = File.ReadAllText(Path.Combine(root, relative))

    let emptyConfigs (root: string) : unit =
        write root ".harness/parser-primitives.json" """{"schema":1,"primitives":[]}"""
        write root ".harness/parser-primitives-planned.json" """{"schema":1,"planned":[]}"""
        write root ".harness/scrape-waivers.json" """{"schema":1,"waivers":[]}"""

    let scan (path: string) : HostFinding list =
        try
            AnalyzerHost.scan path "scrape-guard"
        finally
            if Directory.Exists path then Directory.Delete(path, true)
