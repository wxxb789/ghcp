namespace Ghcp.Harness

module SmokeCliRelease =

    open System
    open System.IO
    open System.Text.Json
    open SmokeSupport

    let private claudeCode root executable mockExecutable scratch =
        let mockPort, mock = startMock root mockExecutable (Path.Combine(scratch, "capture")) []
        withChild mock (fun _ ->
            use client = createClient ()
            client.Timeout <- timeout
            let models = """{"data":[{"id":"model-a-picker","model_picker_enabled":true},{"id":"model-hidden","model_picker_enabled":false},{"id":"model-b-picker","model_picker_enabled":true}]}"""
            let control = sprintf """{"modelsBody":%s}""" (JsonSerializer.Serialize models)
            postControl client (localUrl mockPort + "/__mock/control") control
            let home = Directory.CreateDirectory(Path.Combine(scratch, "home"))
            let env =
                [ "GHCP_HOME", Some home.FullName
                  "SHELL", Some "/bin/bash"; "CODEX_SHELL", Some "bash"
                  "PSModulePath", None; "PSExecutionPolicyPreference", None; "POWERSHELL_DISTRIBUTION_CHANNEL", None ]
                @ clearedProxyEnv
            let args = [ "--host"; "127.0.0.1"; "--claude-code" ] @ mockStartArgs mockPort
            let stdout, stderr =
                withObservedGhcpStdin root executable env args "1\n2\n" (fun port child stdout stderr ->
                    awaitBanner child stdout
                    let lines = stdout.ToArray()
                    let command =
                        sprintf "export ANTHROPIC_BASE_URL=%s ANTHROPIC_AUTH_TOKEN=dummy ANTHROPIC_MODEL=model-a-picker ANTHROPIC_DEFAULT_SONNET_MODEL=model-a-picker ANTHROPIC_DEFAULT_HAIKU_MODEL=model-b-picker CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC=1 && claude" (localUrl port)
                    let expected =
                        [| "Select a model to use with Claude Code"; "  1) model-a-picker"; "  2) model-b-picker"
                           "> Select a small model to use with Claude Code"; "  1) model-a-picker"; "  2) model-b-picker"
                           "> Claude Code command:"; command |]
                    let start =
                        lines |> Array.tryFindIndex ((=) expected[0])
                        |> Option.defaultWith (fun () -> failwith "missing first Claude Code model prompt")
                    let banner =
                        lines |> Array.tryFindIndex (fun line -> ReleaseText.startsWith line "ghcp v")
                        |> Option.defaultWith (fun () -> failwith "missing startup banner")
                    require ((lines |> Array.skip start |> Array.truncate expected.Length) = expected)
                        "Claude Code prompt options or bound bash launch line differ"
                    require (start + expected.Length <= banner) "Claude Code launch line was printed after the startup banner"
                    require (Proc.waitForTcpUntilStopped "127.0.0.1" port timeout (fun () -> child.Process.HasExited)
                             && not child.Process.HasExited) "ghcp stopped listening after printing the launch line"
                    stdout, stderr)
            let tokenLeaked (line: string) =
                ReleaseText.contains line "mock-github-token" || ReleaseText.contains line "mock-copilot-token"
            require (not (Seq.append stdout stderr |> Seq.exists tokenLeaked)) "Claude Code startup printed a token"
            "Scripted picker prompts and exact bash launch line before the banner; server stayed listening")

    let private archives root (rid: string) scratch =
        let tag = "v0.0.0-smoke"
        let binary, extension = if ReleaseText.startsWith rid "win-" then "ghcp.exe", ".zip" else "ghcp", ".tar.gz"
        let name = sprintf "ghcp-%s-%s%s" tag rid extension
        let input = Publish.outputDirectory root rid
        let binaryPath = Path.Combine(input, binary)
        let notices = Path.Combine(root, "THIRD_PARTY_NOTICES.md")
        let build output =
            use stdout = new StringWriter()
            use stderr = new StringWriter()
            let status = ReleaseAssets.runArchive stdout stderr root rid tag input notices output
            require (status = 0 && stderr.ToString() = "") ("release-assets failed: " + stderr.ToString())
            let archive = Path.Combine(output, name)
            require (Directory.GetFileSystemEntries output = [| archive |]) "release-assets did not produce exactly the expected archive"
            let expected = ReleaseAssetChecks.hashLine archive
            require (stdout.ToString() = expected) "release-assets stdout does not match the archive SHA-256 line"
            archive, expected

        let output = Path.Combine(scratch, "release")
        let archive, expected = build output
        ReleaseAssetChecks.assertArchive archive binary binaryPath notices
        let findings = DependencyGuard.binaryFindings root input
        require findings.IsEmpty "the published binary fails dependency-guard --binaries"

        let checksums = Path.Combine(output, "SHA256SUMS")
        use stderr = new StringWriter()
        let status = ReleaseAssets.runChecksums stderr root output checksums
        require (status = 0 && stderr.ToString() = "") ("release-checksums failed: " + stderr.ToString())
        require (File.ReadAllText checksums = expected) "SHA256SUMS must contain the archive SHA-256 in exact release format"
        let again, secondHash = build (Path.Combine(scratch, "release-again"))
        require (secondHash = expected && ReleaseAssetChecks.sameBytes archive again) "second release archive build differs"
        sprintf "%s has exactly ghcp and notices, fixed metadata and reproducible SHA-256" name

    let run root rid executable mockExecutable results =
        let scratch = Directory.CreateTempSubdirectory("ghcp-smoke-cli-release-")
        try
            recordCase results "Goal 0021b claude code launch line" (fun () -> claudeCode root executable mockExecutable scratch.FullName)
            recordCase results "Goal 0021b release archive" (fun () -> archives root rid scratch.FullName)
        finally scratch.Delete(recursive = true)
