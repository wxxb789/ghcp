namespace Ghcp.Harness

module Secrets =

    open System
    open System.IO

    type SecretsOutcome =
        { Available: bool
          ExitCode: int
          Lines: string list }

    let private probe (root: string) : bool =
        try
            (Proc.runCaptureIn root "gitleaks" [ "version" ]).ExitCode = 0
        with _ ->
            false

    /// Copies what a commit would contain into a scratch tree so the scan sees exactly that.
    /// Scanning the working tree instead walks `bin/`, `obj/` and `artifacts/` (177.95 MB on this host,
    /// where random bytes inside a NativeAOT `.obj` matched the `github-pat` rule on 2026-12-16).
    let private copyTrackedTree (root: string) : string =
        let target = Path.Combine(Path.GetTempPath(), "ghcp-secrets-" + Guid.NewGuid().ToString("N"))

        for relativePath in Repo.committableFiles root do
            let source = Path.Combine(root, relativePath)

            if File.Exists source then
                let destination = Path.Combine(target, relativePath)
                Directory.CreateDirectory(Repo.parentDirectory destination) |> ignore
                File.Copy(source, destination, overwrite = true)

        target

    let run (root: string) : SecretsOutcome =
        if not (probe root) then
            { Available = false
              ExitCode = -1
              Lines = [] }
        else
            let tree = copyTrackedTree root

            try
                let config = Path.Combine(root, ".gitleaks.toml")

                let arguments =
                    [ "dir"; tree; "--no-banner"; "--redact" ]
                    @ (if File.Exists config then [ "--config"; config ] else [])

                let result = Proc.runCaptureIn root "gitleaks" arguments

                { Available = true
                  ExitCode = result.ExitCode
                  Lines = Output.combined result.Stdout result.Stderr |> Output.failLines }
            finally
                if Directory.Exists tree then
                    Directory.Delete(tree, recursive = true)
