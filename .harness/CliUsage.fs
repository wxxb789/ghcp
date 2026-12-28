namespace Ghcp.Harness

module CliUsage =

    open System.IO

    let usage (writer: TextWriter) : unit =
        writer.WriteLine "Usage:"
        writer.WriteLine "  dotnet fsi build.fsx -- gate [--group build|guards|tests|ui|all] [--check <id>]... [--skip <id>]... [--json [<path>]] [--no-publish] [--skip-restore-preflight]"
        writer.WriteLine "  dotnet fsi build.fsx -- list [--json]"
        writer.WriteLine "  dotnet fsi build.fsx -- build [--configuration Release]"
        writer.WriteLine "  dotnet fsi build.fsx -- restore [--configfile <path>]"
        writer.WriteLine "  dotnet fsi build.fsx -- test [--aot] [--filter <expr>]"
        writer.WriteLine "  dotnet fsi build.fsx -- test-egress [--expect-denied]"
        writer.WriteLine "  dotnet fsi build.fsx -- publish [--rid <rid>]"
        writer.WriteLine "  dotnet fsi build.fsx -- smoke [--rid <rid>] [--no-publish] [--require-ui] [--json [<path>]]"
        writer.WriteLine "  dotnet fsi build.fsx -- mock [mock options]"
        writer.WriteLine "  dotnet fsi build.fsx -- <guard>: loc-guard | naming-guard | platform-guard | slice-deps-guard |"
        writer.WriteLine "                          workflow-guard | filetype-guard | lockfile-guard | secret-log-guard | trust-guard"
        writer.WriteLine "                          these guards accept [--json [<path>]]"
        writer.WriteLine "  dotnet fsi build.fsx -- deprecated-field-guard [--captures <dir>] [--json <path>]"
        writer.WriteLine "  dotnet fsi build.fsx -- dependency-guard [--binaries [<dir>]]"
        writer.WriteLine "  dotnet fsi build.fsx -- msalruntime-fetch [--feed <url>]"
        writer.WriteLine "  dotnet fsi build.fsx -- scan-host [--json <path>] [--configfile <path>]"
        writer.WriteLine "  dotnet fsi build.fsx -- scrape-guard [--baseline | --json [<path>]]"
        writer.WriteLine "  dotnet fsi build.fsx -- scan-parity --old <json> --new <json> [--reconcile <json>] [--old-root <dir>] [--json <path>]"
        writer.WriteLine "  dotnet fsi build.fsx -- format | harness-compile | secrets | self-test [--filter <case> | --filter-prefix <prefix>] [--json [<path>]]"
        writer.WriteLine "  dotnet fsi build.fsx -- self-test --list-expected | source-literal-guard [--write-unions]"
        writer.WriteLine "  dotnet fsi build.fsx -- ui [--check]"
        writer.WriteLine "  dotnet fsi build.fsx -- ui-contract [--check] [--dir <path>] [--ts <path>]"
        writer.WriteLine "  dotnet fsi build.fsx -- oracle-regen --check | evidence-clauses (--trx <dir> | --verify)"
        writer.WriteLine "  dotnet fsi build.fsx -- trx-counts --trx <dir> --thresholds <path> --out <path>"
        writer.WriteLine "  dotnet fsi build.fsx -- trx-counts --capture --trx <dir> --thresholds <file|dir> [--source <gate-trx-dir>] (tier-1 CI only)"
        writer.WriteLine "  dotnet fsi build.fsx -- bench macro [--scenario S1] [--target ghcp,direct] [--concurrency 1] [--requests N] [--warmup N] [--repetitions N] [--no-publish]"
        writer.WriteLine "  dotnet fsi build.fsx -- bench micro [--filter <glob>] [--job dry|short|default]"
        writer.WriteLine "  dotnet fsi build.fsx -- bench compare <before.json> <after.json>"
        writer.WriteLine "  dotnet fsi build.fsx -- bench report [--input <file>]"
