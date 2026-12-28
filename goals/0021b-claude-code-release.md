# 0021b - Claude Code launch line and release distribution

Status: Ready (2026-12-28, split from 0021 under the 12 h ceiling: ~10.0 h, band 9-11 h, no waiver)

Prerequisite: **0013a, 0013b, 0019, 0019a and 0019b merged** (verified on initial activation base
`3489c1e8`, merged main `79ba81b0`, 2026-12-28). 0016c is merged. May run in parallel
with the UI goals (0017/0018) and with
[0021a](0021a-cli-ops-diagnostics.md). 0017 (`ui/`, embedded UI build) is **not** a prerequisite:
release packaging and smoke tests work without embedded UI and automatically carry `artifacts/ui`
when the implementation merge-base has 0017's `ui` job/`--require-ui` flag.

Activation: full contract below; the former provisional 0021 was split at the diagnostic/release
seam (0021a = `debug`, `selfcheck`, failed-payload dumps; 0021b = `start --claude-code` and release
distribution). Each half is <= 12 h and standalone. This activation PR creates this file and
[0021a](0021a-cli-ops-diagnostics.md), replaces the 0021 goal-table row and updates the design
rows, parity tags and slice map; no product code.

Design: [parity-matrix](../docs/design/parity-matrix.md) rows `start --claude-code/-c`, env vars
(`ANTHROPIC_*`, `CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC`), npm package distribution;
[harness-and-ci](../docs/design/harness-and-ci.md) (`release.yml`, `release-assets`,
`release-checksums`, canonical command list); [security](../docs/design/security.md)
(no token/payload logging, single-binary rule); [slice-map](../docs/design/slice-map.md)
(`ClaudeCodeLaunchLine`, `Platform/ICommandShellDetector`); [aot-and-dependencies](../docs/design/aot-and-dependencies.md)
(release archives pack `THIRD_PARTY_NOTICES.md`, no `msalruntime`/MSAL.NET shipped; no new package);
[design.md](../docs/design.md) decisions 16, 17, D16/D17 and D19/item 78.

Pinned reference: ghc-proxy `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` (short `ee0b3d56`, clean
checkout at `Q:/.tools/temp/ghc-proxy-ee0b3d56`, verified 2026-12-28). The TypeScript reference
has no `release.yml`; `.github/workflows/release.yml` and the tier model are ghcp contracts from
`docs/design/harness-and-ci.md` and `AGENTS.md`.

## Why

Users running Claude Code against ghcp need the same copy-paste launch line ghc-proxy prints:
`ghcp start --claude-code` selects two models from the default target's catalog and prints a
shell-specific `ANTHROPIC_*` environment block followed by `claude`. ghcp currently has no
`--claude-code` flag and no shell-aware formatter.

Separately, ghcp is distributed as Native AOT binaries, not npm. A tagged `v*` release must
rebuild and gate from the tagged commit, embed the same dashboard artifact (when 0017 exists) on
every RID, publish + verify + smoke every tier-1 RID (and green tier-2 RIDs), package each binary
with `THIRD_PARTY_NOTICES.md`, write a sorted `SHA256SUMS`, and create a GitHub release whose assets
pass `dependency-guard --binaries` (single-binary rule, D16/D17). None of this exists on `main`
`79ba81b0`: no `.github/workflows/release.yml`, no `release-assets`/`release-checksums` harness
commands, no tests for a release workflow.

## Starting point (verified on `origin/main` `79ba81b0`, 2026-12-28)

All anchors are base-relative; re-verify on the actual implementation merge-base. No symbol named
below exists on `79ba81b0` unless cited as existing.

- **Start command.** `StartCommand.Create` builds `start` options/flags
  (`StartCommand.cs:40-178`) and its action maps them into `StartCommandOptions`
  (`StartCommandOptions.cs:6-59`, positional flags + init properties + test seams
  `ConfigureServices`, `PrimaryHandlerFactory`, `ShutdownTimeout`, `BindEphemeralPort`).
  `StartCommand.RunAsync` resolves config/runtime (`:236-343`, runtime options `:482-532`), builds the app
  (`:537-544`), calls `await app.StartAsync(cancellationToken)` (`:589`), computes `localProxy`
  (including routing base hostname and ephemeral port, `:590-609`), writes the banner
  (`WriteBanner`, `:611`, `:684-714`), then awaits `app.WaitForShutdownAsync(cancellationToken)`
  (`:612`). The catch block at `:615-624` prints `ghcp: <message>` for
  `InvalidOperationException` and returns 1; cancellation returns 0 (`:615-617`). There is no
  `--claude-code` option and no stdin prompt.
- **Models and runtime table.** `AccountRuntimeTable.DefaultRuntime`/`RoutingEnabled`
  (`AccountRuntimeTable.cs:13-17`) and `AccountRuntime.Catalog` (`AccountRuntime.cs:40`) hold the
  default target's `ModelCatalog`; `ModelCatalog.Models`/`IsLoaded`/`ModelIdSet`
  (`ModelCatalog.cs:40-44`) expose the loaded catalog; `CopilotModel.Id` and
  `CopilotModel.PickerEnabled` are `JsonElement` (`CopilotModel.cs:11-29`; strict boolean `true`
  means picker-enabled). `GhcpApplication.CreateAsync` initializes legacy/routed runtimes before
  returning (`GhcpApplication.cs:340-368`); `RoutedAccountStartup.InitializeAsync`
  (`RoutedAccountStartup.cs:271-289`) initializes bearer and catalog (or M365 target fallback).
  `StartCommand` already computes local `m365Only` at `:368-371` and `routedInput` from
  `accountRouting`; routing-enabled means `table.RoutingEnabled`.
- **Platform.** `IPlatformEnvironment` (`IPlatformEnvironment.cs:3-16`) exposes `GetVariable`,
  `GetHomeDirectory`, `GetLocalAppDataDirectory`, terminal flags and `IsWindowsHost`;
  `PlatformRegistration.AddGhcpPlatform` (`PlatformRegistration.cs:19-82`) registers one
  implementation per concern, selected once; `ProcessPlatformEnvironment` is the process default
  (`ProcessPlatformEnvironment.cs:3-48`). There is no `ICommandShellDetector` or shell enum.
  `OperatingSystem.Is*` outside `Platform/` fails `platform-guard`.
- **CLI seams.** `GhcpCli.InvokeAsync` (`GhcpCli.cs:16-40`) accepts output/error writers,
  environment, sockets handler and service configuration; there is no console-input reader or
  launcher seam.
- **Release harness.** `build.fsx` is a thin dispatcher; `.harness/Cli.fs` parses
  `publish`, `smoke [--rid <rid>] [--no-publish] [--json]`, `dependency-guard [--binaries
  [<dir>]]`, etc. (`Cli.fs:165-219,342,506-507`); `dependency-guard --binaries` scans a publish
  directory for prohibited names/embedded pinned images/unsigned images (harness-and-ci row
  `:40`). `Smoke.run` (`Smoke.fs`) runs checks from modules compiled before it (current last:
  `SmokeResponsesEmulator.fs`); `SmokeSupport.fs` has process/HTTP helpers but **no stdin-writing start
  helper**. `.harness/SelfTest.fs` registers self-test cases from modules (`:582-587,667-705`);
  no `release-assets` or `release-checksums` command exists.
- **Workflows.** `.github/workflows/ci.yml` (verified):
  - top `permissions: contents: read`; top env `DOTNET_CLI_TELEMETRY_OPTOUT: 1`,
    `TESTINGPLATFORM_TELEMETRY_OPTOUT: 1`, `DOTNET_NOLOGO: 1`,
    `DOTNET_SKIP_FIRST_TIME_EXPERIENCE: 1` (`ci.yml:1-23`);
  - actions pinned to full SHAs: `actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1` (v7.0.1),
    `actions/setup-dotnet@0f4a354dd5547a28c70b7853dbd95d5b67886e73` (v6.1.0) with
    `global-json-file: global.json` and `dotnet-version: 10.0.405`,
    `actions/upload-artifact@cf430e030ddbb5b0abf93d22962f4752f3646cd9` (v7.0.2),
    `actions/download-artifact@3e5f45b2cfb9172054b4087a40e8e0b5a5461e7c` (v8.0.1);
  - `guards` job runs `gate --group guards --json` on `ubuntu-latest`
    (`ci.yml:26-102`);
  - `tier1` matrix (`ci.yml:104-125`) currently has `windows-latest/win-x64` and
    `ubuntu-latest/linux-x64`, with the comment `# macOS CI disabled 2026-12-24: GitHub-hosted
    macOS runner capacity; restore by reverting this line.`; steps: checkout, setup-dotnet,
    `egress-guard`, `gate --group build`, `scan-host`, `publish`, `dependency-guard --binaries`,
    `msalruntime-fetch` (windows), `self-test` (windows), download `self-test`, `gate --group
    tests --no-publish`, capture steps, smoke, upload `ghcp-<rid>` (`ci.yml:127-280`);
  - `tier2` matrix (`ci.yml:354-376` on `79ba81b0`):
    `ubuntu-24.04-arm/linux-arm64`,
    `windows-11-arm/win-arm64`, `continue-on-error: true`, `publish` + `smoke --no-publish`;
  - there is **no** `ui` job, no `release.yml`, no `--require-ui` smoke flag on `79ba81b0` (0017
    adds those; contract accommodates it when merged).
- **Notices.** `THIRD_PARTY_NOTICES.md` exists at repo root with the MIT notice for transcribed
  `MSALRuntime*.h` declarations (`THIRD_PARTY_NOTICES.md:1-25`); it is a text notice, not code.
- **Docs (base `79ba81b0`; this activation updates the tags/rows).** `harness-and-ci.md:921`
  describes `release.yml` as `(0021)` (this activation changes it to `(0021b)` at `:924`); `:63`
  has the `ui` row; `:40` has `dependency-guard`; `aot-and-dependencies.md:205-209` says
  `release.yml` packs notices next to `ghcp[.exe]`; `security.md` single-binary/D17 rules;
  `slice-map.md:169-170` lists `ClaudeCodeLaunchLine`; `parity-matrix.md:154,290,142`.
- **Reference behaviour (pinned).** `src/start.ts:100-145`:
  `maybeCopyClaudeCodeCommand(serverUrl)` reads `modelCache.getModels()`; returns when falsy;
  selects `models.data.filter(m => m.model_picker_enabled)`, falling back to all `models.data`
  when none; prompts twice with `consola.prompt(..., {type:'select', options: model ids})`
  (`'Select a model to use with Claude Code'`, `'Select a small model to use with Claude Code'`);
  builds env map in order `ANTHROPIC_BASE_URL`, `ANTHROPIC_AUTH_TOKEN: 'dummy'`,
  `ANTHROPIC_MODEL`, `ANTHROPIC_DEFAULT_SONNET_MODEL`, `ANTHROPIC_DEFAULT_HAIKU_MODEL`
  (`selectedSmallModel`), `CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC: '1'`; calls
  `generateEnvScript(env, 'claude')`; `consola.info('Claude Code command:\n' + command)`.
  `src/start.ts:267-279`: when `--claude-code`, if `!modelCache.getModels()`: if M365-only or
  `cachedConfig.accountRouting !== undefined` warn
  `Skipping the Claude Code command: the default target has no models yet.`, else throw
  `Models should be loaded by now`; if models exist, call the prompt helper. Flag definition
  `src/start.ts:674-680` (`--claude-code`, alias `-c`, boolean, default false, description
  `Generate a command to launch Claude Code with Copilot API config`), mapped at `:758`.
  `src/cli/shell.ts:1-180`: normalization (basename after path, lowercase, strip trailing
  `.exe`; `pwsh|powershell -> powershell`, `cmd`, `bash`, `zsh`, `fish`, `sh`, else null);
  Windows env hints: `PSModulePath`/`PSExecutionPolicyPreference`/
  `POWERSHELL_DISTRIBUTION_CHANNEL` truthy -> powershell; then `CODEX_SHELL`,
  `npm_config_script_shell`, `SHELL`, `ComSpec` in order; then parent process name; fallback
  `cmd`. Unix: `SHELL` normalized, accepted unless `cmd`/`powershell`, else fallback `sh`.
  Formatting: powershell `$env:K = '<v>'` single quotes doubled, joined `; `; cmd
  `set "K=v"` double quotes doubled, joined ` & `; fish `set -gx K v` joined `; `; bash/zsh/sh
  `export K1=v1 K2=v2 ...` (raw values); append ` && claude` except cmd uses ` & claude`.

## Scope

### A. Shell-aware Claude Code launch line (`src/Ghcp/Features/ClaudeCodeLaunchLine/` + Platform)

- **Platform seam** (`src/Ghcp/Platform/`, only place branching on OS):
  - `CommandShell` enum: `Bash`, `Zsh`, `Fish`, `PowerShell`, `Cmd`, `Sh`.
  - `ICommandShellDetector`: `CommandShell Detect();`.
  - `CommandShellResolver` internal static pure functions:
    `CommandShell? Normalize(string? raw)` and
    `CommandShell Resolve(bool isWindows, Func<string, string?> getEnvironmentVariable,
    Func<string?> getParentProcessName)`; exact reference rules above. Normalization: strip
    everything through the last `/` or `\`, lowercase invariant, strip a trailing `.exe`
    (case-insensitive, only when length > 4); do not trim (reference does not); empty/unknown
    -> null; map `pwsh`/`powershell`/`cmd`/`bash`/`zsh`/`fish`/`sh`.
    Windows truthy check = non-null and non-empty for the three PowerShell variables; hint order
    `CODEX_SHELL`, `npm_config_script_shell`, `SHELL`, `ComSpec`; then parent process name;
    fallback `Cmd`. Unix accepts only `Bash`/`Zsh`/`Fish`/`Sh`, else `Sh`; never calls parent.
  - `UnixCommandShellDetector` (Linux/macOS): uses the injected `IPlatformEnvironment` `SHELL`
    (`Resolve(isWindows:false, env, parent:null)`).
  - `WindowsCommandShellDetector`: uses `IPlatformEnvironment` env vars and
    `WindowsParentProcessName.Read()` (Toolhelp32 snapshot `CreateToolhelp32Snapshot`/
    `Process32FirstW`/`Process32NextW` over `PROCESSENTRY32W` to find the current PID's parent
    image name; no child process/shell spawn; any error -> null). `CommandShellResolver` receives
    the name for normalization. Platform guard: all P/Invoke and `OperatingSystem.IsWindows`
    selection live in `Platform/`; `PlatformRegistration.AddGhcpPlatform` registers the detector
    for the selected OS (`services.AddSingleton<ICommandShellDetector>(...)`).
- **Launch line** (`ClaudeCodeLaunchLine.cs`):
  `public static string Build(CommandShell shell, string serverUrl, string selectedModel,
  string selectedSmallModel, string commandToRun = "claude")` emits exactly the reference
  format for the six shells:
  - env order fixed: `ANTHROPIC_BASE_URL=<serverUrl>`, `ANTHROPIC_AUTH_TOKEN=dummy`,
    `ANTHROPIC_MODEL=<selectedModel>`,
    `ANTHROPIC_DEFAULT_SONNET_MODEL=<selectedModel>`,
    `ANTHROPIC_DEFAULT_HAIKU_MODEL=<selectedSmallModel>`,
    `CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC=1`.
  - bash/zsh/sh: `export KEY1=v1 KEY2=v2 ... && claude` (values raw, no quoting; reference).
  - fish: `set -gx KEY1 v1; set -gx KEY2 v2; ... && claude` (semicolon join, ` && ` before
    command; reference).
  - powershell: `$env:KEY1 = 'v1'; $env:KEY2 = 'v2'; ... && claude`; values single-quoted with
    every `'` doubled (`''`).
  - cmd: `set "KEY1=v1" & set "KEY2=v2" & ... & claude`; values double quotes doubled (`""`).
  - If `serverUrl`/model ids contain spaces or special shell characters other than the escaping
    rules above, they are emitted as the reference does (no extra escaping); cmd separator is a
    single ` & `, never `&&`; fish/powershell use ` && `.
- **Model selection** (`ClaudeCodeModelChoice.cs`):
  `SelectableModelIds(IReadOnlyList<CopilotModel>? models)` returns the ordered ids:
  if `models` is null -> empty; `selectable = models where PickerEnabled.ValueKind ==
  JsonValueKind.True` and `Id` is a non-empty string (skip non-string/missing/empty ids); if
  selectable is non-empty use its ids in catalog order, otherwise use all models' valid string
  ids in catalog order. Empty result means "no models yet" (same skip/throw rule).
  `ClaudeCodePrompt` performs two numbered line prompts using an injected `TextReader`/`TextWriter`:
  - for each question in order (`Select a model to use with Claude Code`, then
    `Select a small model to use with Claude Code`): write the question line, then one
    `  <1-based index>) <modelId>` line per option, then `> ` (no newline), flush; read one line.
    - `null` (EOF) -> throw `ClaudeCodeCancelledException` (caller prints
      `ghcp: Claude Code model selection was cancelled.` to stderr and exits 2).
    - trimmed value: if it parses as base-10 integer `n` with `1 <= n <= option count` -> that
      option; else if it equals an option id ordinal -> that option; else (including empty)
      write `Invalid selection.` line and repeat the same question/options.
  - Return `(SelectedModel, SelectedSmallModel)`; no cancellation token needed inside (stdin
    EOF handles cancellation; orchestration checks caller token).
- **Start integration** (`StartCommand`, not in this slice):
  - Add `--claude-code` with alias `-c` (boolean, default false, description
    `Generate a command to launch Claude Code with Copilot API config`) to `StartCommand.Create`
    and `bool ClaudeCode` to `StartCommandOptions` (default false). CLI-only: no env/config key,
    not in `GhcpOptions`/`GhcpOptionsDump`.
  - Add optional test seams to `StartCommand.RunAsync`/`GhcpCli.InvokeAsync`: `TextReader?
    consoleIn = null` (default `Console.In`) and optional `ICommandShellDetector` service
    override; keep existing optional parameters source-compatible (append).
  - Execution order in `RunAsync` after `await app.StartAsync(cancellationToken)` and after
    `localProxy` is computed (including routing hostname and `BindEphemeralPort` callback), and
    **before** `WriteBanner`:
    - if `!requested.ClaudeCode`: unchanged.
    - if requested: resolve `AccountRuntimeTable` from `app.Services`; get
      `models = table.DefaultRuntime.Catalog.Models`; `ids = SelectableModelIds(models)`;
      if `models is null || ids.Count == 0`:
      - if `m365Only || table.RoutingEnabled` -> write to stderr
        `ghcp: warning: Skipping the Claude Code command: the default target has no models yet.`
        and continue to banner (server stays up).
      - else -> stop/dispose app (using scope exit) and exit 1 with stderr
        `ghcp: Models should be loaded by now` (no banner, no prompt, no command line).
    - else resolve `ICommandShellDetector` from `app.Services`; run the two prompts with
      `consoleIn`/`consoleOut`; on `ClaudeCodeCancelledException` write stderr
      `ghcp: Claude Code model selection was cancelled.` and return 2 (app disposed, no banner).
    - build line with `Build(detector.Detect(), localProxy, selected, small)`; write to
      `consoleOut`:
      `Claude Code command:` newline, `<launch line>` newline; then continue to
      `WriteBanner` and `WaitForShutdownAsync` (server remains running; Ctrl+C/termination exits
      0 as today).
    - Never print tokens, request headers or payloads. Model ids are ordinary strings; prompt
      output includes only model ids.
  - Intentional ordering delta: reference prompts/prints before creating the server; ghcp prints
    after bind and before the banner so the URL/port (including routing hostname/ephemeral test
    bind) is exact. Record in the implementation PR's parity notes (no new delta id in this
    activation PR; if a delta id is added, update `DeltaIds`/registry tests in that PR).
- **Files/slice edges**: `ClaudeCodeLaunchLine.cs`, `ClaudeCodeEscaping.cs`, `ClaudeCodeModelChoice.cs`,
  `ClaudeCodePrompt.cs`, `ClaudeCodeCancelledException.cs` (or equivalent names; `CommandShell`
  types live in `Platform/`). Slice dependencies: `StartCommand -> ClaudeCodeLaunchLine` (new),
  `ClaudeCodeLaunchLine -> ModelCatalog` (new; `CopilotModel` picker/id), `Any -> Platform`
  covers `Platform`. `.harness/slice-dependencies.txt` gets these rows.

### B. Release workflow (`.github/workflows/release.yml`)

- Trigger: `on: push: tags: ["v*"]` only. No `pull_request`, no `pull_request_target`, no branch
  push. Top `permissions: contents: read`; top env identical to `ci.yml`: `DOTNET_CLI_TELEMETRY_OPTOUT: 1`,
  `TESTINGPLATFORM_TELEMETRY_OPTOUT: 1`, `DOTNET_NOLOGO: 1`,
  `DOTNET_SKIP_FIRST_TIME_EXPERIENCE: 1`. Add `concurrency` keyed by `github.ref` with
  `cancel-in-progress: false` (a tag release is never cancelled mid-upload). All `uses:` actions
  pinned to full 40-hex SHAs with a trailing `# vX.Y.Z` comment (WorkflowGuard `WF.action-unpinned`,
  `WorkflowGuard.fs:238-245`, same form as `ci.yml`; reuse the same pinned actions; any new
  action — e.g. `pnpm/action-setup`/`actions/setup-node` when `ui/` exists — also full SHA,
  matching what 0017 pins in `ci.yml`; no floating tags).
- Jobs:
  1. `guards` (`ubuntu-latest`, `timeout-minutes: 30`): checkout with `fetch-depth: 0`;
     setup-dotnet (`global-json-file: global.json`, `dotnet-version: 10.0.405`, exact pinned
     action as `ci.yml`); `dotnet fsi build.fsx gate --group guards --json`. No write permission.
  2. `ui` (`ubuntu-latest`): exists so publish jobs can need it uniformly; all build/upload
     steps are conditioned on `hashFiles('ui/package.json') != ''` (the job itself always
     succeeds, uploading no `ui` artifact when `ui/` is absent):
     - when `ui/package.json` exists and 0017 is merged: mirror `ci.yml`'s `ui` job (pnpm setup,
       `dotnet fsi build.fsx ui`, `ui-contract --check`, upload `artifacts/ui` as artifact `ui`);
     - before 0017: only the conditional steps present on the base (`build.fsx ui` if the command
       exists; otherwise the conditional step is a no-op/absent and publish jobs skip the UI
       download via the same `hashFiles('ui/package.json') != ''` condition). No step fails on a
       repo without `ui/`.
  3. `tier1` (`needs: [guards, ui]`, `fail-fast: false`, `timeout-minutes: 90`): matrix
     `include` exactly the **enabled** tier-1 RIDs of `ci.yml` on the implementation merge-base:
     `windows-latest`/`win-x64`, `ubuntu-latest`/`linux-x64` (currently matching `ci.yml:111-118`;
     keep the same `# macOS CI disabled 2026-12-24 ...` comment/absence if `osx-arm64` remains
     disabled in `ci.yml`; if the base enables `macos-*/osx-arm64`, add it in the same order).
     Steps, in order:
     - checkout (`fetch-depth: 0`); setup-dotnet (pinned, `global.json`, `10.0.405`);
     - conditional download `ui` artifact to `artifacts/ui` (`if:
       hashFiles('ui/package.json') != ''`, artifact `ui`);
     - `dotnet fsi build.fsx gate --group build`;
     - `dotnet fsi build.fsx publish` (rebuilds AOT from the tag commit);
     - `dotnet fsi build.fsx dependency-guard --binaries` (publish directory);
     - smoke: when `ci.yml` has `--require-ui` (0017) and `ui/package.json` exists, run
       `dotnet fsi build.fsx smoke --no-publish --require-ui`; otherwise run
       `dotnet fsi build.fsx smoke --no-publish`;
     - package: `dotnet fsi build.fsx release-assets --rid ${{ matrix.rid }} --tag ${{
       github.ref_name }} --input artifacts/publish/${{ matrix.rid }} --notices
       THIRD_PARTY_NOTICES.md --out artifacts/release/${{ matrix.rid }}`;
     - staged verification: extract the produced archive into
       `artifacts/release-staged/${{ matrix.rid }}` (zip for `win-*`, tar.gz otherwise) and run
       `dotnet fsi build.fsx dependency-guard --binaries artifacts/release-staged/${{ matrix.rid }}`;
     - upload artifact `release-${{ matrix.rid }}` (path
       `artifacts/release/${{ matrix.rid }}/*`, `if-no-files-found: error`, retention 7).
  4. `tier2` (`needs: [guards, ui]`, `fail-fast: false`, `continue-on-error: true`,
     `timeout-minutes: 90`): matrix `ubuntu-24.04-arm`/`linux-arm64`,
     `windows-11-arm`/`win-arm64`; steps mirror tier1 minus the tests/gate build (per `ci.yml`
     tier2: checkout, setup-dotnet, conditional ui download, `publish`,
     `dependency-guard --binaries`, smoke (`smoke --no-publish` plus `--require-ui` when
     applicable), `release-assets`, staged extract + `dependency-guard --binaries`, upload
     `release-${{ matrix.rid }}`). Failures are non-blocking for the release job.
  5. `release` (`needs: [guards, tier1, tier2]`, `runs-on: ubuntu-latest`,
     `if: ${{ !cancelled() && needs.guards.result == 'success' && needs.tier1.result ==
     'success' }}`, `permissions: contents: write` — the only job with write):
     - checkout (for `THIRD_PARTY_NOTICES.md`/scripts if needed);
     - setup-dotnet (pinned `actions/setup-dotnet`, `global-json-file: global.json`,
       `dotnet-version: 10.0.405`) so the harness commands run on the pinned SDK;
     - download all `release-*` artifacts (`actions/download-artifact` with `pattern:
       release-*`, `merge-multiple: true`, path `release-download`);
     - for every downloaded archive: extract into `release-staged/<rid>` and run
       `dotnet fsi build.fsx dependency-guard --binaries release-staged/<rid>` (release assets
       verify again after download);
     - `dotnet fsi build.fsx release-checksums --dir release-download --out
       release-upload/SHA256SUMS`; copy the archive files into `release-upload/` (assets are
       exactly the archives + `SHA256SUMS`; notices stay inside each archive);
     - `gh release create "${{ github.ref_name }}" release-upload/* --verify-tag --title "${{
       github.ref_name }}" --generate-notes` with `GH_TOKEN: ${{ secrets.GITHUB_TOKEN }}` (not
       `--draft`, not `--prerelease`); create/upload only from this job; no npm/pnpm/container
       publish step anywhere.
- No secret except `secrets.GITHUB_TOKEN` in the `release` job; no token/payload logging; no
  `NUGET_AUDIT` override (host audit handled by host env only, per AGENTS.md).

### C. Release archive and checksum harness commands

- `.harness/ReleaseAssets.fs` (new; F# only; BCL `System.IO.Compression`,
  `System.Formats.Tar`, `System.Security.Cryptography`, STJ if needed; no new package):
  - `release-assets --rid <rid> --tag <tag> --input <dir> --notices <path> --out <dir>`:
    - validate `rid`/`tag` safe tokens (non-empty ASCII `[A-Za-z0-9._-]`; no `/`, `\`, `..`,
      whitespace); the harness accepts any safe tag (the workflow triggers `v*`);
    - binary name: `win-*` prefix -> `ghcp.exe`; otherwise `ghcp`; `input` must contain exactly
      that binary and may contain symbol files (`*.pdb`, `*.dbg`, `*.dSYM` directories) only;
      any other file/subdirectory (for example `msalruntime*.dll`, `Microsoft.Identity.*`,
      `msc-auth*`, `*.so`, `*.dylib`) fails with `release-assets: unexpected input file ...`;
      binary must be non-empty;
    - `notices` must exist, be non-empty UTF-8, and contain the Microsoft MIT notice markers
      `Copyright (c) Microsoft Corporation` and `Licensed under the MIT License` (checked with
      ordinal `Contains`, no regex); missing/empty/unmarked fails;
    - create `<out>/ghcp-<tag>-<rid>.zip` for `win-*`, `.tar.gz` otherwise; entries exactly two,
      in order: binary (name `ghcp.exe`/`ghcp`, mode 0755, mtime `2020-01-01T00:00:00Z`) then
      `THIRD_PARTY_NOTICES.md` (mode 0644, same mtime, bytes of notices); no directory entries;
      tar uid/gid 0, empty uname/gname; zip uses explicit entry metadata (mode in external
      attributes) and fixed timestamps; deterministic bytes for identical inputs (calling twice
      yields identical SHA-256 and identical bytes); output directory created; existing target
      overwritten atomically (temp + move);
    - stdout: one line `<sha256>  <archive filename>\n` (lowercase hex, two spaces, just the
      filename, matching `SHA256SUMS` format); exit 0; errors exit 1 with stderr
      `release-assets: <reason>`.
  - `release-checksums --dir <dir> --out <file>`:
    - enumerate regular files in `<dir>` ending `.zip` or `.tar.gz`; refuse zero matches
      (`release-checksums: no archives found in <dir>`); ignore all other files (including
      `SHA256SUMS`); sort filenames ordinal ascending (`StringComparer.Ordinal`);
    - write UTF-8 no BOM, LF lines `<64 lowercase hex>  <filename>\n` (two spaces) to `<file>`
      (create parent directory; overwrite existing; atomic temp+move); stdout none or summary
      `release-checksums: <n> archives -> <file>`; exit 0; errors exit 1 with prefix.
  - Wire into `.harness/Cli.fs` (`ReleaseAssetsCommand` DU variants parsed with `--rid`, `--tag`,
    `--input`, `--notices`, `--out`, `--dir`, required args validated -> usage exit 2),
    `.harness/CliUsage.fs`, `.harness/Ghcp.Harness.fsproj` and `.harness/All.fsx` (compile
    `ReleaseAssets.fs` before `Cli.fs`/`SelfTest.fs`; register self-test cases).
- Self-test cases (add to both the runtime registry and the expected name list the base uses):
  - `release-assets.archive`: temp dirs; valid `ghcp.exe` + notices for `win-x64` -> zip contains
    exactly `ghcp.exe` and `THIRD_PARTY_NOTICES.md` (order, fixed mtime, zip modes), second
    build byte-identical; valid `ghcp` + notices for `linux-x64` -> tar.gz entries/order/modes/
    mtime, byte-identical second build; rejects missing binary, missing notices, empty notices,
    notices without MIT markers, and unexpected `msalruntime.dll` in input (detail names the
    rule); prints SHA-256 line matching file hash. The case reports a distinct first-failing
    assertion `detail` for each failure (for example missing `THIRD_PARTY_NOTICES.md` entry vs
    archive mtime not equal to `2020-01-01T00:00:00Z`), so r01 and r03 red JSON logs have
    different signatures.
  - `release-assets.checksums`: temp dir with `ghcp-v1-linux-x64.tar.gz`,
    `ghcp-v1-win-x64.zip`, plus ignored `notes.txt`/`SHA256SUMS`; output lines sorted ordinal,
    exact format/two spaces/lowercase hash/LF no BOM, hashes equal `SHA256.HashData`; empty dir
    and only-ignored-files fail; exit prefixes.
- CI/guards: `release-assets`/`release-checksums` are not in `gate` groups (release-only
  commands) but their self-test cases run under `self-test` in `guards` on every PR.

### D. Tests and fixtures

#### Scope coverage surfaces

| Surface | Slice / seam owner | Mutation ids | Test classes / smoke |
|---|---|---|---|
| `start --claude-code/-c` prompts, picker-enabled model choice, 6-shell launch lines, StartCommand ordering/errors | `ClaudeCodeLaunchLine`, `StartCommand` | c01, c02, c03, c05, c06, c07 | `ClaudeCodeLaunchLineTests`, `ClaudeCodeModelChoiceTests`, `ClaudeCodeStartTests`, smoke `Goal 0021b claude code launch line` |
| Shell detection across Windows env hints/parent and Unix `SHELL` | `Platform/ICommandShellDetector`, `CommandShellResolver` | c04 | `ClaudeCodeShellDetectionTests` |
| Release workflow trigger, permissions, tiers, UI condition, artifacts, checksums, GitHub release | `.github/workflows/release.yml` | none (YAML outside evidence mutation roots; covered by `ReleaseWorkflowTests` in green gate) | `ReleaseWorkflowTests` |
| Deterministic archive + `SHA256SUMS` generation | `.harness/ReleaseAssets.fs` | r01-r03 | self-tests `release-assets.archive`, `release-assets.checksums`, smoke `Goal 0021b release archive` |

#### Filtered counts (R-COUNTS, exact)

| Project | Class | Cases | Focus |
|---|---|---|---|
| Codec (`tests/Ghcp.CodecTests/`) | `ClaudeCodeLaunchLineTests` | 12 | Bash/zsh/sh exact reference lines; fish `set -gx` + ` && `; powershell `$env:` single quotes; cmd `set "..."` single ` & `; env order/values incl. sonnet selected + haiku small; PowerShell `'` doubling; cmd `"` doubling; raw values unquoted in bash/zsh/fish; punctuation/empty command handling (`commandToRun=""` returns env block only per reference, or omitted command); URL with port; model ids with hyphens/dots; line has no trailing newline (printing adds it); oracle table equality for all 6 shells. |
| | `ClaudeCodeShellDetectionTests` | 10 | `Normalize` basename/lowercase/strip `.exe`/unknown/empty; pwsh aliases; Windows `PSModulePath`/`PSExecutionPolicyPreference`/`POWERSHELL_DISTRIBUTION_CHANNEL` precedence over hints; Windows hint order (`CODEX_SHELL` > `npm_config_script_shell` > `SHELL` > `ComSpec`); ComSpec `C:\Windows\System32\cmd.exe` -> cmd; unknown/empty hints fall to parent name; parent name `powershell.exe` -> powershell / unknown -> cmd; Unix `SHELL` bash/zsh/fish/sh; Unix ignores cmd/powershell/unknown/absent -> sh; paths with `/usr/bin/`, `\` and `.EXE` case-insensitive. |
| | `ClaudeCodeModelChoiceTests` | 6 | Picker-enabled models preferred in catalog order (`model_picker_enabled:true` only); fallback to all models when none enabled (`false`/missing/non-bool); non-string/empty ids skipped; empty list -> empty selectable; prompt accepts 1-based index and rejects 0/out-of-range/blank with reprompt; prompt accepts exact model id and EOF -> `ClaudeCodeCancelledException` after invalid input. |
| | `CliReleaseThresholdsTests` | 1 | Reads `docs/evidence/0021b-claude-code-release/count-thresholds.oracle.json` and `count-thresholds.json` with `JsonDocument` (same pattern as `M365TargetThresholdsTests`; both files are generated by a Bun `parse-count-thresholds.ts` probe from this goal's R-COUNTS table) and asserts each class's threshold equals the listed count and >= contract minimum. Codec does not reference Markdig. |
| | `CliReleaseMutationPlanTests` | 1 | Reads `probes/mutation-plan.json` plus each `<id>.json` descriptor/red/green log path (v2 format); checks c01-c07 TUnit rows and r01-r03 harness rows have unique `(path, line)` pairs, each TUnit proof is a fully qualified test name, and each harness proof is `harness:<case>` matching the self-test registry; follows `M365TargetMutationPlanTests.cs:16-36`. |
| | `CliReleaseProvenanceTests` | 2 | Pinned `ee0b3d56` reference manifest + launch/shell oracle hashes; evidence/smoke/goal names consistent. |
| | `CliReleaseMatrixCoverageTests` | 1 | Maps parity rows 142/154/290 + release tiers/notices/single-binary -> slice/smoke tests; every `Scope coverage surfaces` row has an owner, mutation id(s), or the explicit YAML/guard exception. |
| **Codec total** | **7 classes** | **33** | |
| Host (`tests/Ghcp.HostTests/`) | `ClaudeCodeStartTests` | 12 | `--claude-code`/`-c` starts server and prompts two questions in order, printing numbered options; scripted `1\n2\n` prints exact bash launch line using chosen ids and local bound URL; distinct choices fill SONNET/HAIKU correctly; options list uses picker-enabled models in catalog order; no picker-enabled falls back to all; no models + m365-only/routed warns exact line and still prints banner; no models non-routed exits 1 `ghcp: Models should be loaded by now` without banner; URL uses routed base hostname / ephemeral bound port; shell detection via injected detector selects cmd/powershell/fish/zsh lines (two cases or parameterized); invalid input reprompts then accepts; EOF during prompt exits 2 `cancelled` without banner/command; without flag no prompt/command; command printed before banner and after listen. |
| | `ReleaseWorkflowTests` | 8 | YamlDotNet representation model parse of `.github/workflows/release.yml` (and `ci.yml` comparison): tag-only trigger + top read permissions + telemetry env; all actions full SHA + setup-dotnet pin/global.json (including the final `release` job); guards job gate guards; ui job conditional build/upload; tier1 matrix matches ci enabled RIDs; tier1 steps order gate/publish/guard/smoke/release-assets/staged guard/upload; tier2 matrix/continue-on-error; release job needs/if/permissions/setup-dotnet/download/extract+guard/checksums/gh release create + GH_TOKEN + no package publish. |
| **Host total** | **2 classes** | **20** | |
| **0021b total** | **9 classes** | **53** | 33 Codec + 20 Host |

`ClaudeCodeStartTests` runs in-process with `StartCommand.RunAsync` (`BindEphemeralPort`,
injected `TextReader`/`TextWriter`, scripted settings/mocks as existing `StartCommand` Host tests
do) or loopback TestHost; no sleeps; no external `claude` process. `ReleaseWorkflowTests` uses
YamlDotNet (already test-only in HostTests; `CaptureWorkflowTests` precedent
`CaptureWorkflowTests.cs:1-80`) and reads repo files relative to the checkout root; no regex
workflow scraping (YamlDotNet representation model only).

#### Mutations (10; full red/green logs)

| Id | Mutation (allowed roots only) | Proof test(s) |
|---|---|---|
| c01 | `src/Ghcp/Features/ClaudeCodeLaunchLine/ClaudeCodeLaunchLine.cs`: fish arm formats `export` instead of `set -gx` | `Ghcp.CodecTests.ClaudeCodeLaunchLineTests.FishLineUsesSetGxAndAmpersand` |
| c02 | `src/Ghcp/Features/ClaudeCodeLaunchLine/ClaudeCodeLaunchLine.cs`: cmd separator uses ` && ` instead of ` & ` | `Ghcp.CodecTests.ClaudeCodeLaunchLineTests.CmdLineUsesSetAndSingleAmpersand` |
| c03 | `src/Ghcp/Features/ClaudeCodeLaunchLine/ClaudeCodeLaunchLine.cs`: `ANTHROPIC_DEFAULT_HAIKU_MODEL` uses selectedModel | `Ghcp.CodecTests.ClaudeCodeLaunchLineTests.EnvOrderAndModelPlacementMatchReference` |
| c04 | `src/Ghcp/Platform/CommandShellResolver.cs`: check shell hints before the PowerShell env hints (Windows) | `Ghcp.CodecTests.ClaudeCodeShellDetectionTests.PowerShellModuleEnvWinsOverHints` |
| c05 | `src/Ghcp/Features/ClaudeCodeLaunchLine/ClaudeCodeEscaping.cs`: PowerShell escape returns value unchanged (no `'` doubling) | `Ghcp.CodecTests.ClaudeCodeLaunchLineTests.PowerShellSingleQuotesAreDoubled` |
| c06 | `src/Ghcp/Features/ClaudeCodeLaunchLine/ClaudeCodeModelChoice.cs`: ignore `PickerEnabled` (always all models) | `Ghcp.CodecTests.ClaudeCodeModelChoiceTests.PickerEnabledModelsPreferred` |
| c07 | `src/Ghcp/Features/ClaudeCodeLaunchLine/ClaudeCodePrompt.cs`: invalid selection returns first option instead of reprompting | `Ghcp.CodecTests.ClaudeCodeModelChoiceTests.PromptRepromptsInvalidAndCancelsOnEof` |
| r01 | `.harness/ReleaseAssets.fs`: omit `THIRD_PARTY_NOTICES.md` from the archive | `harness:release-assets.archive` |
| r02 | `.harness/ReleaseAssets.fs`: checksum line uses one space instead of two | `harness:release-assets.checksums` |
| r03 | `.harness/ReleaseAssets.fs`: archive mtime uses `DateTimeOffset.UtcNow` instead of the fixed epoch | `harness:release-assets.archive` |

All 10 mutations are v2 evidence (0002e/EvidenceGuard): `mutations/<id>.json` is a schema-2
descriptor `{schema:2, commit:<40-hex>, command:<exact command>, mutation:{path,line,old,new},
restored:{path,line}}`. c01-c07 use TUnit red/green `.trx` logs (`dotnet test ... --output
detailed --treenode-filter ... --report-trx --report-trx-filename <id>.red.trx
--results-directory docs/evidence/0021b-claude-code-release/mutations`) with fully qualified
`Namespace.Class.Method` proof names. r01-r03 use harness self-test JSON logs
(`mutations/<id>.red.json`, `<id>.green.json`; command `dotnet fsi build.fsx self-test --filter
<case> --json docs/evidence/0021b-claude-code-release/mutations/<id>.red.json`; each log is
`{schema:1,cases:[{name,passed,...}]}` with the named case `passed:false` on red and `passed:true`
on green, <= 262,144 bytes) and are cited as `harness:<case>`. The evidence doc's canonical
`Mutation proofs` table (`Id | Mutation | Test | Red log | Green log | Result`) links the log
files with relative paths. No v1 `.txt` logs, no trimmed logs.
Because r01 and r03 both cite `harness:release-assets.archive`, their first-failing-assertion
`detail` strings must differ (r01: missing `THIRD_PARTY_NOTICES.md` entry; r03: archive mtime is
not the fixed epoch `2020-01-01T00:00:00Z`) so EvidenceGuard's log signature differs and
`MUT.duplicate-output` cannot fire.

Note: workflow YAML under `.github/` is outside the evidence-guard mutation allowed roots
(`src/`, `tools/`, `tests/`, `.harness/`, `bench/`), so workflow assertions are covered by
`ReleaseWorkflowTests` in the green gate rather than a mutation row; the packaging logic that
feeds the workflow (`ReleaseAssets.fs`) is mutated in r01-r03.

#### Smoke checks (2)

1. `Goal 0021b claude code launch line` (`SmokeCliRelease.fs`): mock configured (control script)
   with `/models` returning at least two picker-enabled models (`model-a-picker`,
   `model-b-picker`) and one non-picker model; start published `ghcp` with temp `GHCP_HOME`,
   `--claude-code`, loopback mock args, environment forcing bash detection on every RID
   (`SHELL=/bin/bash`, `CODEX_SHELL=bash`, unset `PSModulePath`, `PSExecutionPolicyPreference`,
   `POWERSHELL_DISTRIBUTION_CHANNEL`), stdin `1\n2\n`; assert exit not before output; stdout
   contains the two prompt questions and numbered options listing only picker-enabled ids;
   stdout contains `Claude Code command:` followed by exact line
   `export ANTHROPIC_BASE_URL=http://127.0.0.1:<port> ANTHROPIC_AUTH_TOKEN=dummy
   ANTHROPIC_MODEL=model-a-picker ANTHROPIC_DEFAULT_SONNET_MODEL=model-a-picker
   ANTHROPIC_DEFAULT_HAIKU_MODEL=model-b-picker
   CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC=1 && claude` (one line); command line appears
   before the startup banner; server remains listening until stopped; stop server; assert
   `mock-github-token`/GitHub token not in stdout/stderr. No
   `claude` binary executed.
2. `Goal 0021b release archive` (`SmokeCliRelease.fs`): for the published binary in
   `artifacts/publish/<rid>` (reuse or publish), run `release-assets --rid <rid> --tag v0.0.0-smoke
   --input <publish-dir> --notices THIRD_PARTY_NOTICES.md --out <temp>`; assert one archive
   `ghcp-v0.0.0-smoke-<rid>.zip|tar.gz`, exactly two entries `ghcp[.exe]` and
   `THIRD_PARTY_NOTICES.md`, fixed mtime/modes, notices content equals repo file and contains
   the MIT notice (the notices text itself includes the MSALRuntime attribution). Smoke asserts
   archive entry names are exactly those two with no extra `.dll`/`msalruntime`/`msc-auth` entry;
   the extracted `ghcp[.exe]` bytes contain no UTF-8 `Microsoft.Identity.Client.NativeInterop.dll`
   identifier, and `dependency-guard --binaries` runs separately on publish and staged archives.
   Run `release-checksums` on the output dir and assert its line equals the archive SHA-256 and
   format `<64hex>  <filename>\n`; a second `release-assets` run yields identical bytes/hash.

#### Fixtures and probes

- `tests/Ghcp.CodecTests/Fixtures/ClaudeCodeLaunchLine/`: `launch-oracle.json` (6 shells exact
  lines for fixed server URL/model ids, escaping cases), `shell-detect-cases.json` (Windows/Unix
  env hints/parent cases), `model-choice-cases.json` (picker-enabled/fallback/non-string/empty
  models).
- Reference generator in `docs/evidence/0021b-claude-code-release/probes/`:
  `generate-claude-code-oracle.ts` (Bun; loads pinned `src/start.ts` env map and
  `src/cli/shell.ts` with documented fixed env/platform shims, emits `launch-oracle.json` +
  provenance manifest `{commit, clean, files:{path:{sha256}}}`), `parse-count-thresholds.ts`
  (mdast + GFM; parses this goal's R-COUNTS table into `count-thresholds.oracle.json` and
  `docs/evidence/0021b-claude-code-release/count-thresholds.json`), `parse-mutation-plan.ts`
  (parses the mutation table/evidence into `probes/mutation-plan.json`), `check-generators.ts` (reruns
  twice, verifies provenance and bytes), `release-workflow.manifest.json` (pins allowed actions
  and expected job/step facts; `ReleaseWorkflowTests` reads the YAML, not this manifest).
- Evidence layout: `docs/evidence/0021b-claude-code-release.md` +
  `docs/evidence/0021b-claude-code-release/{count-thresholds.json,smoke-expected.json,
  mutations/<id>.json, mutations/<id>.red.{trx|json}, mutations/<id>.green.{trx|json},
  probes/...}`: c01-c07 use `.trx` logs, r01-r03 use `.json` self-test logs; mutation descriptors
  and logs follow 0002e/EvidenceGuard v2 (complete raw output, no trimming, one run summary,
  UTF-8/LF; harness JSON <= 262,144 bytes and `harness:<case>` citations in the canonical
  `Mutation proofs` table). `.harness/evidence-frozen.txt` append `0021b-claude-code-release`
  only at merge.

#### CI and base-red

- Add 0021b `trx-counts --capture` step to `ci.yml` immediately after the last existing capture
  step on the implementation merge-base (or immediately after the 0021a step if 0021a merged
  first), threshold file `docs/evidence/0021b-claude-code-release/count-thresholds.json`; no
  other CI changes. `release.yml` is new.
- Base-red on the implementation merge-base (record raw output under `artifacts/0021b/base/` and
  summary in the evidence doc):

```text
ghcp start --claude-code --help         # base: --claude-code unknown (exit 2)
ghcp start -c ...                       # base: -c unknown (exit 2)
dotnet fsi build.fsx release-assets ... # base: unknown command, exit 2
dotnet fsi build.fsx release-checksums ... # base: unknown command, exit 2
dotnet fsi build.fsx self-test --filter release-assets.archive  # base: no case, exit 1
test -f .github/workflows/release.yml   # base: absent
```

  Confirm zero hits for `ClaudeCodeLaunchLine`, `ICommandShellDetector`, `ReleaseAssets` and
  `release.yml` under `src/`, `tests/`, `.harness/`, `.github/` on the base (except the old
  provisional goal/design references updated by this activation PR).

## Done when

Run on the implementation merge-base after all edits; record commands, exit codes and outputs in
the evidence doc. CI tier-1 capture includes the 0021b threshold file; `release.yml` passes a
real tag run in a fork (or an equivalent local workflow validation plus the `ReleaseWorkflowTests`
matrix) with tier-1 artifacts, checksums and a published GitHub release; operator decision:
**no real release tag is pushed in the implementation PR** (the owner creates the release tag /
forks). Tests cover the workflow shape mechanically.

```text
dotnet fsi build.fsx gate
dotnet fsi build.fsx test --aot
dotnet fsi build.fsx self-test --filter release-assets.archive
dotnet fsi build.fsx self-test --filter release-assets.checksums
dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj --output detailed -- --treenode-filter "/*/*/ClaudeCodeLaunchLineTests/*"
dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj --output detailed -- --treenode-filter "/*/*/ClaudeCodeShellDetectionTests/*"
dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj --output detailed -- --treenode-filter "/*/*/ClaudeCodeModelChoiceTests/*"
dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj --output detailed -- --treenode-filter "/*/*/CliReleaseThresholdsTests/*"
dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj --output detailed -- --treenode-filter "/*/*/CliReleaseMutationPlanTests/*"
dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj --output detailed -- --treenode-filter "/*/*/CliReleaseProvenanceTests/*"
dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj --output detailed -- --treenode-filter "/*/*/CliReleaseMatrixCoverageTests/*"
dotnet test tests/Ghcp.HostTests/Ghcp.HostTests.csproj --output detailed -- --treenode-filter "/*/*/ClaudeCodeStartTests/*"
dotnet test tests/Ghcp.HostTests/Ghcp.HostTests.csproj --output detailed -- --treenode-filter "/*/*/ReleaseWorkflowTests/*"
dotnet fsi build.fsx smoke --rid win-x64
dotnet fsi build.fsx evidence-guard --json
git diff --check
```

(Smoke names: `Goal 0021b claude code launch line` and `Goal 0021b release archive`; run on each
enabled tier-1 RID on its host. On a release branch, the implementation PR also confirms the
release workflow YAML parses and has no unpinned actions via `ReleaseWorkflowTests`.)

Additional pass conditions:

- Counts: `ClaudeCodeLaunchLineTests` 12, `ClaudeCodeShellDetectionTests` 10,
  `ClaudeCodeModelChoiceTests` 6, `CliReleaseThresholdsTests` 1,
  `CliReleaseMutationPlanTests` 1, `CliReleaseProvenanceTests` 2,
  `CliReleaseMatrixCoverageTests` 1 (Codec 33); `ClaudeCodeStartTests` 12,
  `ReleaseWorkflowTests` 8 (Host 20); total 53. All new test classes added to the respective
  timeout-policy scans; `[Timeout(10_000)]` except workflow tests may need the existing Host
  timeout convention (10 s is enough for YAML parsing).
- `--claude-code`/`-c` prints prompt questions and launch line only for the six shells in the
  oracle table; exact env order/escaping/separators; scripted stdin; EOF exits 2; no models
  routed/m365 warns and continues; no models otherwise exits 1 with
  `Models should be loaded by now`; no tokens leaked; command printed after bind and before
  banner; server continues running.
- `release.yml`: tag-only trigger, pinned actions, read-only top permissions, write only in the
  release job, tier-1 matrix equals enabled CI RIDs, tier-2 continues on error and is included
  when green, per-RID rebuild/gate/publish/guard/smoke/package/staged-guard/upload, final job
  re-verifies binaries, writes sorted `SHA256SUMS`, creates a published GitHub release with
  `GITHUB_TOKEN`; archives contain exactly `ghcp[.exe]` and `THIRD_PARTY_NOTICES.md`; no
  `msalruntime`/`msc-auth`/MSAL.NET shipped.
- `release-assets`/`release-checksums` deterministic, exact output format, self-test cases
  `release-assets.archive` and `release-assets.checksums` green and included in the expected
  self-test name list; `dependency-guard --binaries` green on publish and staged release
  directories; `gate` succeeds including `platform-guard` (new Platform detector), `naming-guard`,
  `loc-guard` (<= 800 new files), `slice-dependency-guard` (new rows), `scrape-guard`,
  `evidence-guard` findings `[]`.
- Evidence doc has 10 mutation rows (c01-c07, r01-r03) with matching red/green logs; goal `Status:`
  first word `Done` and table cell `Done` at merge; append `0021b-claude-code-release` to
  `.harness/evidence-frozen.txt`; squash title `feat: Goal 0021b ...`.

## Size (honest, no waiver)

**Honest size: 10.0 h, band 9-11 h (<= 12 h ceiling, no waiver).**

| Area | Work | Estimate |
|---|---|---|
| A | Platform `CommandShell`/`ICommandShellDetector`/resolver + Unix/Windows detectors (parent-name snapshot) + 6-shell `ClaudeCodeLaunchLine` + escaping + model choice/prompt + StartCommand flag/order/seams + tests (12 Codec + 10 Codec + 6 Codec + 12 Host) | 4.0 h |
| B | `.github/workflows/release.yml` jobs/triggers/permissions/artifacts/checksums/release + `ReleaseWorkflowTests` (8 Host) | 1.75 h |
| C | `.harness/ReleaseAssets.fs` deterministic zip/tar.gz + checksums + CLI/usage/wiring + self-tests + threshold/mutation/provenance/matrix tests (4 Codec) | 2.5 h |
| D | Smoke helper for stdin-backed start + `SmokeCliRelease.fs` (2 checks), fixtures/oracle generator, base-red, evidence doc, 10 mutations, CI capture step | 1.75 h |
| | **Total** | **10.0 h (9-11 h)** |

Split rationale: see 0021a. 0021b owns no diagnostic command, no dump path and no shared config
with 0021a; the only shared files are the release/diagnostic-agnostic harness registries
(`Cli.fs`, `All.fsx`, `Ghcp.Harness.fsproj`) and `ci.yml` capture-step positioning, which each
implementation PR inserts base-relative (order after the sibling step if already merged). Both
halves are <= 12 h; no waiver.

## Section H pins (files the implementation edits, and why)

Re-verify line numbers on the actual implementation merge-base; unlisted files stay
byte-identical.

| File | Pin / reason |
|---|---|
| `src/Ghcp/Platform/CommandShell.cs`, `ICommandShellDetector.cs`, `CommandShellResolver.cs`, `Unix/UnixCommandShellDetector.cs`, `Windows/WindowsCommandShellDetector.cs`, `Windows/WindowsParentProcessName.cs` (new) | OS-specific shell detection only in `Platform/`; pure resolver testable; no shell/powershell child process spawn. |
| `src/Ghcp/Platform/PlatformRegistration.cs:19-82` | Register `ICommandShellDetector` for Windows/Unix in the single selection block; existing registrations unchanged. |
| `src/Ghcp/Features/ClaudeCodeLaunchLine/*` (new) | Launch line + escaping + model choice + prompt + cancellation exception; uses `ModelCatalog` types, `Platform` only; no reflection/serializer. |
| `src/Ghcp/Features/StartCommand/StartCommand.cs:40-178,180-215,482-535,589-624` | Add `--claude-code`/`-c`, option mapping, post-start pre-banner prompt/print, no-model warn/throw, consoleIn seam; keep existing flags/order/exit codes; existing tests unchanged except new cases. |
| `src/Ghcp/Features/StartCommand/StartCommandOptions.cs:6-59` | Add `bool ClaudeCode` (default false). |
| `src/Ghcp/Hosting/GhcpCli.cs:16-56` | Pass optional console input/service seams if needed for CLI tests; start command registration only; existing subcommands unchanged. |
| `tests/Ghcp.CodecTests/{ClaudeCodeLaunchLineTests,ClaudeCodeShellDetectionTests,ClaudeCodeModelChoiceTests,CliReleaseThresholdsTests,CliReleaseMutationPlanTests,CliReleaseProvenanceTests,CliReleaseMatrixCoverageTests}.cs` + `CodecTestTimeoutPolicyTests.cs` | New classes; add all seven to timeout-policy scan; existing tests unchanged. |
| `tests/Ghcp.HostTests/{ClaudeCodeStartTests,ReleaseWorkflowTests}.cs` + `HostTestTimeoutPolicyTests.cs` | New classes; add both to timeout-policy scan; `ReleaseWorkflowTests` reads YAML via YamlDotNet representation model (existing test-only package; no new package). |
| `tests/Ghcp.HostTests/HostFixture.cs` / start fixtures | Add scripted stdin/shell-detector fake/seams for start tests; default fixture behavior unchanged. |
| `tests/Ghcp.CodecTests/Fixtures/ClaudeCodeLaunchLine/*` (new) | Oracle/provenance fixtures only; no existing fixture edited. |
| `.harness/ReleaseAssets.fs` (new), `.harness/Cli.fs`, `.harness/CliUsage.fs`, `.harness/HarnessList.fs`, `.harness/Ghcp.Harness.fsproj`, `.harness/All.fsx` | Add both commands, parse/usage, compile order before `Cli`/`SelfTest`; self-test cases `release-assets.archive`, `release-assets.checksums` in runtime registry and expected name list. |
| `.harness/SelfTest*.fs` (registry/expected list as on the implementation base) | Add the two release self-test names in both places (base-relative; follow 0002e/0016c convention). |
| `.harness/SmokeSupport.fs`, `.harness/SmokeCliRelease.fs` (new), `.harness/Smoke.fs`, `.harness/Ghcp.Harness.fsproj`, `.harness/All.fsx` | Add a stdin-writing start helper (pipe scripted input, capture stdout/stderr, wait ready) in `SmokeSupport.fs` without changing existing helpers; add `SmokeCliRelease.fs` after the last existing `Smoke*.fs` module on the implementation base and before `Smoke.fs`; call once; existing checks unchanged. Existing mock scripted control (`MockEndpointMap` `TryWriteScriptAsync`) provides `/models` and `/responses` 400 scripts; no mock product change required unless a missing control capability is discovered (then add a mock-only script case with tests, no new default behavior). |
| `.github/workflows/release.yml` (new) | Tag-only release workflow per section B; pinned actions; read/write permissions split; `guards`, tier1/tier2 and the final `release` job each have pinned `setup-dotnet` with `global.json` and `10.0.405`. |
| `.github/workflows/ci.yml` | Insert 0021b `trx-counts --capture` step after the last existing capture step on the implementation base (or after 0021a's if merged); no other step edits. |
| `docs/design/{design,parity-matrix,slice-map,harness-and-ci,security,aot-and-dependencies}.md` | Implementation updates parity tags/shape notes (142/154/290), slice map rows (`StartCommand -> ClaudeCodeLaunchLine`, `ClaudeCodeLaunchLine -> ModelCatalog`, Platform detector, release commands/tier behavior, `release.yml` row), harness canonical command list (`release-assets`, `release-checksums`), aot notice/release note; this activation PR updates goal table/parity tags and the `release.yml` goal tag. |
| `docs/design/parity-matrix.md` delta table | No new delta id in this activation PR; implementation PR may record the prompt-order/numbered-prompt delta only together with `DeltaIds`/registry test updates. |
| `.harness/evidence-frozen.txt` | Append `0021b-claude-code-release` only in the merging PR. |
| `THIRD_PARTY_NOTICES.md` | Read-only input to packaging; not edited by this goal (MIT notice already present). |

## Change log

- 2026-12-28: review fix: re-anchor to `79ba81b0`, base-red unknown harness commands exit 2,
  add pinned `setup-dotnet` to the final `release` job, require distinct first-failing `detail`
  for r01/r03 on shared `harness:release-assets.archive`; 0021a re-estimated to 11.5 h.
- 2026-12-28: activation split from provisional 0021 into
  [0021a](0021a-cli-ops-diagnostics.md) (~11.5 h) and 0021b (this file, ~10.0 h); full contract
  written from pinned reference `ee0b3d56` and base `3489c1e8`. Covers `start
  --claude-code/-c` two prompts + 6-shell launch lines, Platform shell detector, numbered
  scripted stdin protocol, release workflow tiers/permissions/artifacts, deterministic
  `release-assets`/`release-checksums` harness commands, 53 cases (33 Codec + 20 Host), 10
  mutations (c01-c07, r01-r03), 2 smoke checks and 2 self-test cases. Status Ready; no product
  code touched.
