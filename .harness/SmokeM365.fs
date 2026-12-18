namespace Ghcp.Harness

module SmokeM365 =

    open System
    open System.IO
    open System.Text.Json
    open SmokeSupport

    let run (root: string) (rid: string) (executable: string) (add: string -> bool -> string -> unit) : unit =
        let scratch = Directory.CreateTempSubdirectory("ghcp-smoke-m365-")
        let home = Path.Combine(scratch.FullName, "home")
        let env = editorOffEnv @ [ "GHCP_HOME", Some home ]
        let invoke args = Proc.runCapture root env (Some(TimeSpan.FromSeconds 15.0)) executable args
        try
            Directory.CreateDirectory home |> ignore
            let duplicate = invoke [ "m365"; "status"; "--auth-backends"; "winrt,winrt" ]
            add "m365 duplicate backend" (duplicate.ExitCode = 2 && duplicate.Stderr.Contains("duplicate backend 'winrt'", StringComparison.Ordinal))
                (sprintf "exit %d, %s" duplicate.ExitCode (duplicate.Stderr.Trim()))

            let unknown = invoke [ "start"; "--msc-auth-exe"; "x" ]
            let normalUnknown = invoke [ "start"; "--unknown-x" ]
            add "m365 removed helper flag"
                (unknown.ExitCode = normalUnknown.ExitCode && unknown.ExitCode <> 0 && unknown.Stderr.Contains("--msc-auth-exe", StringComparison.Ordinal))
                (sprintf "exit %d, normal unknown-option exit %d" unknown.ExitCode normalUnknown.ExitCode)

            let status = invoke [ "m365"; "status"; "--json" ]
            let windows = rid.StartsWith("win-", StringComparison.Ordinal)
            let unsupported = "M365 requires the Windows token broker"
            let statusPassed =
                if status.ExitCode <> 0 then false
                else
                    try
                        use document = JsonDocument.Parse status.Stdout
                        let entries = document.RootElement.EnumerateArray() |> Seq.toArray
                        let backend (entry: JsonElement) = entry.GetProperty("backend").GetString()
                        let availability (entry: JsonElement) = entry.GetProperty("availability").GetString()
                        let cause (entry: JsonElement) = entry.GetProperty("cause").GetString()
                        let installKind (entry: JsonElement) =
                            entry.GetProperty("installState").GetProperty("kind").GetString()
                        entries.Length = 2 && backend entries.[0] = "winrt" && backend entries.[1] = "msal"
                        && (if windows then
                                availability entries.[1] = "Installable"
                                && installKind entries.[1] = "NotInstalled"
                                && not (Directory.Exists(Path.Combine(home, "native")))
                                && (availability entries.[0] = "Ready"
                                    || (availability entries.[0] = "Unavailable" && not (String.IsNullOrEmpty(cause entries.[0]))))
                            else availability entries.[0] = "Unavailable" && availability entries.[1] = "Unavailable"
                                 && (entries |> Array.forall (fun entry -> cause entry = unsupported)))
                    with
                    | :? JsonException | :? InvalidOperationException | :? Collections.Generic.KeyNotFoundException -> false
            add "m365 backend status" statusPassed (sprintf "exit %d, %s" status.ExitCode (status.Stdout.Trim()))

            if not windows then
                let token = invoke [ "m365"; "token" ]
                add "m365 token unavailable off Windows"
                    (token.ExitCode = 1 && token.Stderr.Contains("Unavailable (class 3)", StringComparison.Ordinal))
                    (sprintf "exit %d, %s" token.ExitCode (token.Stderr.Trim()))
                let install = invoke [ "m365"; "install"; "--json" ]
                let installPassed =
                    install.ExitCode = 1
                    && (try
                            use document = JsonDocument.Parse install.Stdout
                            document.RootElement.GetProperty("class").GetString() = "Unavailable"
                            && document.RootElement.GetProperty("cause").GetString().Contains(unsupported, StringComparison.Ordinal)
                        with
                        | :? JsonException | :? InvalidOperationException | :? Collections.Generic.KeyNotFoundException -> false)
                add "m365 install unavailable off Windows" installPassed
                    (sprintf "exit %d, %s" install.ExitCode (install.Stdout.Trim()))
        finally
            Directory.Delete(scratch.FullName, recursive = true)
