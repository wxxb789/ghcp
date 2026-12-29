namespace Ghcp.Harness

/// `ui-e2e`: browser proof of the published Dashboard. Every invocation rebuilds `ui` (frozen
/// install, policy, Vite, Vitest, svelte-check, budgets, `artifacts/ui`), publishes ghcp and the
/// mock upstream for the host RID with those freshly embedded assets, publishes ghcp with the
/// test-only M365 seam (`-p:GhcpE2eSeams=true`, compiled out of release builds), seeds a routed home
/// through the published `ghcp auth` device flow against the mock, starts both on loopback
/// ephemeral ports with the fake M365 broker switch, and runs the Playwright suite in both themes.
module UiE2e =

    open System
    open System.IO
    open System.Security.Cryptography
    open System.Text
    open System.Text.Json

    /// One Playwright spec title per logical case; both theme projects must pass each one.
    let cases =
        [ "theme-persisted-no-flash"
          "overview-live-counts"
          "requests-filters-detail"
          "accounts-add-default-remove"
          "accounts-m365-panel"
          "models-target-picker"
          "behavior-effect-counters" ]

    let themes = [ "dark"; "light" ]

    let screenshots =
        [ "overview-dark.png"; "overview-light.png"; "requests-dark.png"; "requests-light.png"
          "accounts-dark.png"; "accounts-light.png"; "models-dark.png"; "models-light.png"
          "behavior-dark.png"; "behavior-light.png"
          "accounts-m365-dark.png"; "accounts-m365-light.png" ]

    let private requirement =
        "ui-e2e needs Node 24 LTS, the standalone pnpm executable on PATH and the Playwright Chromium build (pnpm exec playwright install chromium); it seeds two routed accounts through ghcp auth against the loopback mock"

    let private reportDirectory = "artifacts/ui-e2e"

    exception private UiE2eFailure of string

    type CaseResult =
        { Name: string
          Passed: bool
          Detail: string
          Themes: (string * bool) list }

    type ScreenshotResult =
        { Name: string
          Bytes: int64
          Sha256: string }

    let private sha256 (path: string) : string =
        use stream = File.OpenRead path
        Convert.ToHexStringLower(SHA256.HashData stream)

    /// A spec title from the Playwright JSON report: one test per theme project.
    type private SpecRun =
        { Title: string
          Project: string
          Ok: bool
          Detail: string }

    let private specRuns (document: JsonDocument) : SpecRun list =
        let runs = ResizeArray<SpecRun>()

        let readDetail (test: JsonElement) : string =
            let mutable detail = ""
            match test.TryGetProperty "results" with
            | true, results when results.ValueKind = JsonValueKind.Array ->
                for result in results.EnumerateArray() do
                    let status = result.GetProperty("status").GetString()

                    if detail = "" && status <> "passed" && status <> "skipped" then
                        match result.TryGetProperty "error" with
                        | true, error when error.ValueKind = JsonValueKind.Object ->
                            match error.TryGetProperty "message" with
                            | true, message when message.ValueKind = JsonValueKind.String -> detail <- message.GetString()
                            | _ -> ()
                        | _ -> ()
            | _ -> ()

            detail

        let rec walkSuite (suite: JsonElement) =
            match suite.TryGetProperty "specs" with
            | true, specs when specs.ValueKind = JsonValueKind.Array ->
                for spec in specs.EnumerateArray() do
                    let title = spec.GetProperty("title").GetString()

                    match spec.TryGetProperty "tests" with
                    | true, tests when tests.ValueKind = JsonValueKind.Array ->
                        for test in tests.EnumerateArray() do
                            runs.Add(
                                { Title = title
                                  Project = test.GetProperty("projectName").GetString()
                                  Ok = spec.GetProperty("ok").GetBoolean()
                                  Detail = readDetail test }
                            )
                    | _ -> ()
            | _ -> ()

            match suite.TryGetProperty "suites" with
            | true, children when children.ValueKind = JsonValueKind.Array ->
                for child in children.EnumerateArray() do
                    walkSuite child
            | _ -> ()

        match document.RootElement.TryGetProperty "suites" with
        | true, suites when suites.ValueKind = JsonValueKind.Array ->
            for suite in suites.EnumerateArray() do
                walkSuite suite
        | _ -> ()

        List.ofSeq runs

    let private caseResults (runs: SpecRun list) : CaseResult list =
        [ for name in cases ->
              let byTheme =
                  [ for theme in themes ->
                        match runs |> List.filter (fun run -> run.Title = name && run.Project = theme) with
                        | [] -> theme, false, sprintf "Playwright ran no '%s' case for the %s project" name theme
                        | found ->
                            match found |> List.filter (fun run -> not run.Ok) with
                            | [] -> theme, true, ""
                            | failed -> theme, false, failed.Head.Detail ]

              { Name = name
                Passed = byTheme |> List.forall (fun (_, passed, _) -> passed)
                Detail = byTheme |> List.tryPick (fun (_, _, detail) -> if detail = "" then None else Some detail) |> Option.defaultValue ""
                Themes = byTheme |> List.map (fun (theme, passed, _) -> theme, passed) } ]

    let private writeJson (path: string) (ok: bool) (results: CaseResult list) (shots: ScreenshotResult list) : unit =
        let directory = Path.GetDirectoryName(Path.GetFullPath path)

        if not (String.IsNullOrEmpty directory) then
            Directory.CreateDirectory directory |> ignore

        use stream = new MemoryStream()
        let writer = new Utf8JsonWriter(stream, JsonWriterOptions(Indented = true))
        writer.WriteStartObject()
        writer.WriteNumber("schema", 1)
        writer.WriteBoolean("ok", ok)
        writer.WriteStartArray("cases")

        for result in results do
            writer.WriteStartObject()
            writer.WriteString("name", result.Name)
            writer.WriteBoolean("passed", result.Passed)
            writer.WriteString("detail", result.Detail)
            writer.WriteStartObject("themes")

            for theme, passed in result.Themes do
                writer.WriteBoolean(theme, passed)

            writer.WriteEndObject()
            writer.WriteEndObject()

        writer.WriteEndArray()
        writer.WriteStartArray("screenshots")

        for shot in shots do
            writer.WriteStartObject()
            // Manifest-style slash path, identical on every RID.
            writer.WriteString("path", reportDirectory + "/screenshots/" + shot.Name)
            writer.WriteNumber("bytes", shot.Bytes)
            writer.WriteString("sha256", shot.Sha256)
            writer.WriteEndObject()

        writer.WriteEndArray()
        writer.WriteEndObject()
        writer.Flush()
        writer.Dispose()
        File.WriteAllText(path, Encoding.UTF8.GetString(stream.ToArray()), UTF8Encoding(false))

    /// Copies the screenshots the run produced; a passing run must produce all four non-empty files.
    let private collectScreenshots (root: string) (captured: string) (required: bool) : ScreenshotResult list =
        let target = Path.Combine(root, reportDirectory, "screenshots")

        if Directory.Exists target then
            Directory.Delete(target, recursive = true)

        Directory.CreateDirectory target |> ignore
        let collected = ResizeArray<ScreenshotResult>()

        for name in screenshots do
            let source = Path.Combine(captured, name)

            if not (File.Exists source) then
                if required then
                    raise (UiE2eFailure(sprintf "Playwright produced no screenshot %s" name))
            else
                let length = FileInfo(source).Length

                if length = 0L then
                    if required then
                        raise (UiE2eFailure(sprintf "Playwright screenshot %s is empty" name))
                else
                    File.Copy(source, Path.Combine(target, name), true)
                    collected.Add(
                        { Name = name
                          Bytes = length
                          Sha256 = sha256 source }
                    )

        List.ofSeq collected

    let private playwrightEnvironment (proxyUrl: string) (mockUrl: string) (screenshots: string) (report: string) : (string * string option) list =
        [ "GHCP_E2E_BASE_URL", Some proxyUrl
          "GHCP_E2E_MOCK_URL", Some mockUrl
          "GHCP_E2E_SCREENSHOT_DIR", Some screenshots
          "GHCP_E2E_REPORT_FILE", Some report
          "PLAYWRIGHT_SKIP_BROWSER_GC", Some "1" ]
        @ SmokeSupport.clearedProxyEnv

    let private publishProducts (root: string) : string * string =
        let artifacts =
            Publish.publishProjectsFor (Path.Combine(root, "artifacts", "ui-e2e", "publish")) [ "-p:GhcpE2eSeams=true" ] root (Host.hostRuntimeIdentifier ())
                [ "src/Ghcp/Ghcp.csproj"; "tools/Ghcp.MockUpstream/Ghcp.MockUpstream.csproj" ]

        let find (project: string) =
            artifacts
            |> List.tryFind (fun artifact -> artifact.Project = project)
            |> Option.map (fun artifact -> artifact.Executable)
            |> Option.defaultWith (fun () -> failwithf "publish produced no %s artifact" project)

        find "src/Ghcp/Ghcp.csproj", find "tools/Ghcp.MockUpstream/Ghcp.MockUpstream.csproj"

    /// The routed process points both GitHub bases at the mock; no process-wide token is passed.
    let private routingArguments (mockUrl: string) : string list =
        [ "--github-api-base-url"; mockUrl; "--github-base-url"; mockUrl ]

    /// Seeds two named accounts through the published device-flow command, then enables routing.
    /// `ghcp auth` writes credentials with the platform's owner-only protection, which is why the
    /// harness never hand-writes credentials.json.
    let private seedRoutedHome (root: string) (ghcp: string) (home: string) (mockUrl: string) : unit =
        let environment = [ ("GHCP_HOME", Some home) ] @ SmokeSupport.clearedProxyEnv

        for account in [ "work"; "personal" ] do
            let result =
                Proc.runCapture root environment (Some(TimeSpan.FromMinutes 3.0)) (Proc.publishedExecutable root ghcp)
                    ([ "auth"; "--account"; account ] @ routingArguments mockUrl)

            if result.ExitCode <> 0 then
                let detail = Output.failLines (Output.combined result.Stdout result.Stderr) |> String.concat " | "
                raise (UiE2eFailure(sprintf "seeding account %s failed (exit %d): %s" account result.ExitCode detail))

        let config =
            """{
  "accountRouting": {
    "baseHostname": "base.localhost",
    "defaultAccount": "work",
    "hostnames": {
      "work.localhost": "work",
      "personal.localhost": "personal"
    }
  }
}
"""
        File.WriteAllText(Path.Combine(home, "config.json"), config, UTF8Encoding(false))

    let private execute (root: string) : bool * CaseResult list * ScreenshotResult list =
        match Ui.run root false with
        | 0 -> ()
        | _ -> raise (UiE2eFailure "the ui build failed")

        match Proc.runCapture (Path.Combine(root, "ui")) [] (Some(TimeSpan.FromMinutes 2.0)) "pnpm" [ "--version" ] with
        | result when result.ExitCode = 0 -> ()
        | _ -> raise (UiE2eFailure requirement)

        let ghcp, mock = publishProducts root
        let temporary = Directory.CreateTempSubdirectory("ghcp-ui-e2e-")

        let home = Path.Combine(temporary.FullName, "home")
        let captures = Path.Combine(temporary.FullName, "captures")
        let shots = Path.Combine(temporary.FullName, "screenshots")
        let report = Path.Combine(temporary.FullName, "playwright-report.json")
        Directory.CreateDirectory home |> ignore
        Directory.CreateDirectory captures |> ignore
        Directory.CreateDirectory shots |> ignore

        let mutable mockChild = None
        let mutable ghcpChild = None

        try
            let mockPort, startedMock = SmokeSupport.startMock root mock captures [ "--device-interval"; "1" ]
            mockChild <- Some startedMock
            let mockUrl = SmokeSupport.localUrl mockPort
            seedRoutedHome root ghcp home mockUrl
            let proxyPort, startedGhcp =
                SmokeSupport.startGhcpWithEnv root ghcp
                    [ ("GHCP_HOME", Some home); ("GHCP_E2E_M365_FAKE", Some "1") ]
                    (routingArguments mockUrl)
            ghcpChild <- Some startedGhcp

            let total = TimeSpan.FromMinutes 20.0
            let run =
                Proc.runCapture (Path.Combine(root, "ui"))
                    (playwrightEnvironment (SmokeSupport.localUrl proxyPort) (SmokeSupport.localUrl mockPort) shots report)
                    (Some total) "pnpm" [ "exec"; "playwright"; "test" ]

            if not (File.Exists report) then
                let lines = Output.failLines (Output.combined run.Stdout run.Stderr) |> String.concat " | "
                raise (UiE2eFailure(sprintf "Playwright wrote no JSON report (exit %d): %s. %s" run.ExitCode lines requirement))

            use document = JsonDocument.Parse(File.ReadAllText report)
            let runs = specRuns document
            let unknown = runs |> List.map (fun spec -> spec.Title) |> List.distinct |> List.filter (fun title -> not (List.contains title cases))

            if not unknown.IsEmpty then
                raise (UiE2eFailure(sprintf "unexpected Playwright cases: %s" (String.concat ", " unknown)))

            let results = caseResults runs
            let collected = collectScreenshots root shots (results |> List.forall (fun result -> result.Passed))
            results |> List.forall (fun result -> result.Passed), results, collected
        finally
            ghcpChild |> Option.iter Proc.stopChild
            mockChild |> Option.iter Proc.stopChild

            if Directory.Exists temporary.FullName then
                Directory.Delete(temporary.FullName, recursive = true)

    let run (root: string) (json: string option option) : int =
        try
            let ok, results, shots = execute root
            let report = Path.Combine(root, reportDirectory, "results.json")
            writeJson report ok results shots

            let machine =
                match json with
                | Some None -> true
                | Some(Some _) -> false
                | None -> false

            match json with
            | Some(Some path) -> writeJson (Path.GetFullPath(path, root)) ok results shots
            | _ -> ()

            if machine then
                Console.Out.Write(File.ReadAllText report)
            else
                for result in results do
                    Console.Out.WriteLine(sprintf "%s %s" (if result.Passed then "PASS" else "FAIL") result.Name)

                Console.Out.WriteLine(sprintf "ui-e2e: %d/%d cases passed" (results |> List.filter (fun result -> result.Passed) |> List.length) cases.Length)

            if ok then 0 else 1
        with
        | UiE2eFailure message ->
            Console.Error.WriteLine("ui-e2e: " + message)
            1
        | ex ->
            Console.Error.WriteLine("ui-e2e failed: " + ex.Message)
            1
