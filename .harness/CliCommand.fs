namespace Ghcp.Harness

/// The CLI command union, separate from its parsers so the benchmark argument parsing can live in
/// its own file (`BenchCli.fs`) without growing `Cli.fs` past the 800-line cap.
module CliCommand =

    type Command =
        | BuildCommand of configuration: string
        | RestoreCommand
        | TestCommand of filter: string option * aot: bool
        | TestEgressCommand of expectDenied: bool
        | PublishCommand of rid: string option
        | ReleaseAssetsCommand of rid: string * tag: string * input: string * notices: string * output: string
        | ReleaseChecksumsCommand of directory: string * output: string
        | SmokeCommand of rid: string option * reusePublished: bool * json: string option option * requireUi: bool
        | MockCommand of arguments: string list
        | GateCommand of
            group: string option *
            checks: string list *
            skip: string list *
            json: string option option *
            reusePublished: bool *
            skipRestorePreflight: bool *
            cells: (string * string) list option
        | ListCommand of asJson: bool
        | GuardCommand of name: string * json: string option option
        | DeprecatedFieldGuardCommand of captures: string option * json: string option
        | DependencyBinariesCommand of directory: string option
        | MsalRuntimeFetchCommand of feed: string option
        | FormatCommand
        | HarnessCompileCommand
        | SecretsCommand
        | SelfTestCommand of filter: string option * filterPrefix: string option * json: string option option
        | UiCommand of check: bool
        | UiE2eCommand of json: string option option
        | UiContractCommand of check: bool * directory: string option * typeScript: string option
        | CliContractCommand of check: bool * directory: string option
        | ListExpectedSelfTestsCommand
        | WriteIrUnionsCommand
        | OracleRegenCommand
        | CorpusCaptureCommand of arguments: string list
        | CorpusGuardCommand of json: string option
        | CorpusManifestCommand of arguments: string list
        | CorpusRedactCommand of arguments: string list
        | EvidenceClausesCommand of trxDirectory: string
        | VerifyEvidenceClausesCommand
        | TrxCountsCommand of trxDirectory: string * thresholdsPath: string * outputPath: string
        | CaptureTrxCountsCommand of trxDirectory: string * thresholdsPath: string * sourceDirectory: string option
        | ScanHostCommand of json: string option
        | ScrapeBaselineCommand
        | ScanParityCommand of oldPath: string * newPath: string * reconciliation: string option * oldRoot: string option * json: string option
        | BenchMacroCommand of options: BenchMacro.BenchMacroOptions
        | BenchProfileCommand of options: BenchProfile.ProfileOptions
        | BenchBaselineSetupCommand
        | BenchEquivalenceCommand of scenario: string option * json: string option * skipPublish: bool
        | BenchColdStartCommand of options: BenchColdStart.ColdStartOptions
        | BenchSizeCommand of options: BenchSize.SizeOptions
        | BenchCompareCommand of before: string * after: string
        | BenchReportCommand of options: BenchReport.ReportOptions
        | BenchParityCommand of check: bool
        | BenchMicroCommand of filter: string option * job: string option * aot: bool
