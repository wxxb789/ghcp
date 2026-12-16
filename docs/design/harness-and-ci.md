# Harness and CI

All automation is F#: `build.fsx` (<= 30 LOC, dispatch only) `#load`s `.harness/*.fs` modules,
following fsion v0.2.0's layout. No `.sh`, `.mjs`, `.ps1` or hand-written `.js` files are tracked
(`filetype-guard`). Scripts contain no `#r "nuget:"` references, so the script session resolves
nothing at run time and runs identically under:

- `fsion build.fsx -- <cmd> [args]`: local fast path (fsion v0.2.0 thin client + warm `fsiond`).
  Release bundles target `net10.0`, so harness code must compile on both the .NET 10 FSI and the
  .NET 11 `dotnet fsi`: no .NET 11-only APIs in `.harness/`, and no loading of ghcp's net11
  assemblies into the script session. Anything that needs ghcp types runs as a child process
  (`tools/Ghcp.ContractExport`, the published binaries).
- `dotnet fsi build.fsx <cmd> [args]`: CI and fallback.

`Cli.parse` drops a leading script path and an optional leading `--`, so both argv shapes parse
the same. Exit codes: `0` pass, `1` check failure, `2` usage error.

## Canonical command list

This table is the single source; `AGENTS.md` links here and goals name the subset they deliver.

| Command | Does | Lands in |
|---|---|---|
| `build [--configuration Release]` | `dotnet build Ghcp.slnx` (locked restore, `-warnaserror`) | 0001 |
| `test [--filter <expr>]` | JIT run of `Ghcp.CodecTests` and `Ghcp.HostTests` | 0001 |
| `test --aot` | publishes `Ghcp.CodecTests` NativeAOT for the host RID and runs it | 0002 |
| `publish [--rid <rid>]` | `dotnet publish src/Ghcp -c Release -r <rid>` (default host RID); fails on any IL2xxx/IL3xxx; prints size and whether UI assets are embedded | 0001 |
| `smoke [--rid <rid>] [--no-publish] [--require-ui]` | publishes ghcp + mock, runs the AOT smoke script; `--no-publish` reuses `artifacts/publish/<rid>`; `--require-ui` asserts `/dashboard` is 200 | 0001 (`--require-ui` from 0017) |
| `mock [--port <p>] [--connect-proxy <p>] [--tls-front <p>]` | runs `Ghcp.MockUpstream`. `--connect-proxy` is a plain HTTP `CONNECT` stub that records each tunnel's target (used to prove `UpstreamProxyMode` routing); `--tls-front` adds the TLS-terminating front with the throwaway CA. With `GHCP_MOCK_CAPTURE_DIR` set (by `test` and `smoke`), every received upstream request is appended to `<dir>/*.jsonl` | 0001 (`--connect-proxy` 0004, `--tls-front` 0022) |
| `gate [--group build\|guards\|tests\|ui\|all] [--json] [--no-publish]` | runs the check registry; `--no-publish` makes its `smoke` check reuse the published binaries; prints `GATE: PASS\|FAIL` | 0001 |
| `list [--json]` | lists checks and groups | 0001 |
| `loc-guard` | LOC cap + ratchet (below) | 0001 |
| `naming-guard` | rules R1-R7 and the R8 ui pass (slice-map.md) | 0001 (R1-R7), 0017 (R8) |
| `platform-guard` | rule R9: OS checks only under a `Platform/` folder | 0002 |
| `slice-deps-guard` | cross-slice reference allowlist (`.harness/slice-dependencies.txt`) | 0002 |
| `workflow-guard` | every `uses:` pinned to a 40-hex SHA with a `# vX.Y.Z` comment; `permissions:` declared; `DOTNET_CLI_TELEMETRY_OPTOUT=1` set; tier-1 publish matrix contains exactly win-x64, linux-x64, osx-arm64; every `actions/setup-dotnet` step sets both `global-json-file: global.json` and `dotnet-version` equal to the exact .NET 10 SDK version in `.harness/dotnet10-sdk.txt` (D13; no wildcard) | 0002 |
| `filetype-guard` | rejects tracked `*.sh`, `*.ps1`, `*.mjs`, `*.cjs`, `*.js`; rejects tracked `bin/`, `obj/`, `node_modules/`, `artifacts/` | 0002 |
| `lockfile-guard` | every project has `packages.lock.json`; `pnpm-lock.yaml` present when `ui/` exists; only nuget.org / registry.npmjs.org; no `IL2`/`IL3` in `NoWarn`/`WarningsNotAsErrors`; `Ghcp.CodecTests` has no TestHost reference | 0002 |
| `dependency-guard [--binaries <dir>]` | D17 (aot-and-dependencies.md "Guards"), module `.harness/DependencyGuard.fs`. Source half: no `Microsoft.Identity.Client*` id in any project, props, targets or lock file. Binary half (`--binaries`, default `artifacts/publish/<rid>`): no `msalruntime*` / `Microsoft.Identity.Client*` file, no embedded pinned `msalruntime` (4 KiB prefix or unsigned-image hash), and no UTF-8 `Microsoft.Identity.Client.NativeInterop.dll` module name (fail fixture: a real NativeAOT binary that references NativeInterop, built from a project that `self-test` generates in a temp dir and restores from the `msalruntime-fetch` cache, so the source half and `lockfile-guard` never see it). Self-test fixtures per case, including a pass fixture with the UTF-16 URL/notice | 0019 |
| `msalruntime-fetch` | downloads the pinned NativeInterop nupkg once into git-ignored `artifacts/msalruntime/` (honors `--configfile`-style feed override), verifies `MsalRuntimePins` (nupkg, file and unsigned-image hashes), and extracts only the pinned entries. Windows only; required by the Windows CodecTests and by `dependency-guard`'s binary half | 0019 |
| `secret-log-guard` | `[LoggerMessage]` templates and `Log*` calls contain no `token`, `authorization`, `bearer`, `password`, `prompt`, `body` placeholders | 0002 |
| `secrets` | `gitleaks dir` over tracked files; `SKIP` locally if gitleaks is absent, required when `CI=true` | 0002 |
| `format` | `dotnet format --verify-no-changes` | 0002 |
| `deprecated-field-guard [--captures <dir>]` | decision 15: fails if any captured upstream request contains a field on its wire's (and target version's) list in `.harness/deprecated-fields.json` (canonical-ir.md section 4). Default mode scans checked-in expected-upstream fixtures, which declare their upstream wire in the file name: `tests/**/Fixtures/**/<case>.out.<wire>.json` and `bench/scenarios/**/upstream.<wire>.json`, `<wire>` = `chat`, `responses` or `messages` (a translated Messages -> Chat case is `.out.chat.json`). `--captures` scans mock capture files, taking the wire from the captured request path (`/chat/completions`, `/responses`, `/v1/messages`). Zero scanned files is a failure, and `self-test` asserts a non-zero count | 0005 (Chat list, both modes), 0006 (Messages list), 0008 (Responses list) |
| `self-test` | each guard against `.harness/fixtures/<guard>/{pass,fail}/` trees | 0001 (loc, naming), 0002 (rest) |
| `ui [--check]` | `pnpm install --frozen-lockfile`, `pnpm build`, `pnpm test`, `svelte-check` (0 warnings); precompresses `ui/dist` (Brotli q11 + gzip 9, BCL) into `artifacts/ui/` with `manifest.json` (paths, content types, SHA-256 per file for `selfcheck` integrity; not used for HTTP caching) | 0017 |
| `ui-contract [--check]` | runs `tools/Ghcp.ContractExport` (net11 child process, `JsonSchemaExporter` over the STJ contexts). It writes the checked-in schema snapshots `contract/dashboard/*.schema.json`, and once `ui/` exists it also runs `pnpm exec json2ts` into `ui/src/lib/contract.generated.ts`. `--check` fails on drift of either output | 0016 (schema snapshots only), 0017 (TS generation) |
| `ui-e2e` | Playwright (TS in `ui/e2e`, run via pnpm) against the published ghcp + mock, both themes, screenshots as artifacts | 0017 |
| `bench micro\|baseline-setup\|macro\|equivalence\|cold-start\|size\|report\|compare` | performance.md | 0001 (`macro` S1 ghcp vs direct only), 0002 (`report`, `compare`, `micro`), 0022 (rest) |

`gate` groups: `build` (build, format, harness-compile), `guards` (all guards, including
`deprecated-field-guard` in fixture mode, plus `self-test`), `tests` (test, test --aot, smoke, then
`deprecated-field-guard --captures artifacts/mock-captures`), `ui` (ui, ui-contract --check,
ui-e2e; only when `ui/` exists). Default `all`. The ubuntu `guards` CI job runs the `guards` group,
so a guard that stops rejecting its `fail` fixture fails the PR.

## 0001 delivery notes

- Registered checks are `build`, `loc-guard`, `naming-guard`, `self-test`, `test`, `smoke`; groups are
  `build`, `guards`, `tests`, `all`. `format`, `test --aot`, `platform-guard`, `slice-deps-guard`,
  `workflow-guard`, `filetype-guard`, `lockfile-guard`, `secret-log-guard`, `secrets`, `harness-compile`
  and the `.harness/Ghcp.Harness.fsproj` land in 0002.
- `naming-guard` checks R1 (at most one top-level type matching the file name, no top-level
  statements), R2 (duplicate type names), R3 (banned type suffixes), R4 (banned folder names),
  R5 (namespace matches the folder path), R6 (endpoint file for each slice in `GhcpEndpointMap`)
  and R7 only for `codec-testhost-reference` (no TestHost reference in `Ghcp.CodecTests`).
  `<Subject>Tests` naming and fixture mirroring land with `harness-compile` in 0002.
- `test [--filter <expr>]` forwards the expression to TUnit as `-- --treenode-filter <expr>`
  (for example `/*/*/GhcpApiBaseUrlTests/*`). A project with no matching tests exits 8 and is reported
  as "no tests matched the filter"; only a project that fails for another reason fails `test`.
- `publish` publishes `ghcp`, `ghcp-mock` and `ghcp-load` for the host RID into
  `artifacts/publish/<rid>/`, fails on any IL2xxx/IL3xxx line, and prints each binary's size, the
  `ghcp --version` exit code and whether UI assets are embedded.
- `smoke` publishes `ghcp` and `ghcp-mock` (or, with `--no-publish`, reuses them from
  `artifacts/publish/<rid>/`), starts both on ephemeral loopback ports and asserts the Goal 0001 cases
  (a)-(f). Mock error injection uses `POST /__mock/control` with `{"errorStatus": <code>|null}`,
  `--token-status` for a rejected exchange and `--api-base` for a refused upstream. The mock rejects a
  token exchange without `authorization: token mock-github-token` and a chat request without
  `Authorization: Bearer mock-copilot-token-0001` plus `copilot-integration-id: vscode-chat`.
- `bench macro --scenario S1 --target ghcp,direct [--concurrency N]` publishes all three binaries,
  runs `Ghcp.LoadClient` (warmup then measured window) against the mock and through ghcp, and writes
  `bench/results/<date>-<shortsha>[-dirty]-<host>.json` with `run_kind: "ghcp-only"`,
  `stage: "pre-parity"`, `source{commit,dirty}` naming the measured HEAD (and whether the worktree
  was uncommitted), the mock settings, per-target `measured_requests` (successful samples only),
  `errors`, `latency_us{min,mean,p50,p99,max}` and `overhead_us{p50,p99}`. Both targets send the
  mock's Copilot bearer (the mock enforces it). It fails if a target reports fewer than 10,000 measured
  requests or any error.
- `smoke` runs nine cases: the Goal 0001 (a)-(f) cases plus a `ghcp start --host 0.0.0.0` run against
  the `--token-status 401` mock, which asserts the non-loopback exposure warning on stderr (the call
  site in `StartCommand.RunAsync`, not the warning function in isolation).
- `mock` publishes the mock binary and runs it with the remaining arguments in the foreground.
- fsion v0.2.0 is not installed on the implementation host, so only the `dotnet fsi build.fsx` path
  was exercised.
- `.harness/dotnet10-sdk.txt` is not in the 0001 tree: Goal 0002 owns it together with the
  `workflow-guard` that compares every `setup-dotnet` step against it, so 0001's `ci.yml` still
  installs `10.0.x`. The pin and the workflow edit land in one 0002 PR.

## `.harness/` modules

| Module | Role |
|---|---|
| `Output.fs` | human + `--json` (`schema_version: 1`) result rendering |
| `Proc.fs` | argv-only child processes, bounded output capture, timeout + tree kill |
| `Repo.fs` | repo root discovery from `__SOURCE_DIRECTORY__`, HEAD/short SHA/dirty state, line counting, `git` query helper |
| `Host.fs` | host RID, executable suffix |
| `DotNet.fs` | build/test/publish/format with `-nr:false`, locked restore, telemetry off |
| `Ui.fs`, `UiContract.fs`, `UiE2e.fs` | pnpm orchestration, precompression + manifest, contract export + TS generation, Playwright run |
| `CSharpDeclarations.fs` | minimal C# lexer + brace-depth-aware declaration extraction shared by naming/platform/slice-deps guards (slice-map.md) |
| `LocGuard.fs`, `NamingGuard.fs`, `PlatformGuard.fs`, `SliceDepsGuard.fs`, `WorkflowGuard.fs`, `FileTypeGuard.fs`, `LockfileGuard.fs`, `SecretLogGuard.fs`, `Secrets.fs`, `DeprecatedFieldGuard.fs` | guards (one file each) |
| `Smoke.fs` | AOT binary smoke runner |
| `BenchProcesses.fs`, `BenchStatistics.fs`, `BenchEquivalence.fs`, `BenchBaseline.fs`, `BenchReport.fs`, `TlsFrontCa.fs` | orchestration + affinity, bootstrap CIs and floors, upstream-capture diff, ghc-proxy baseline, report rendering, throwaway CA (PFX round trip on Windows) |
| `Gate.fs` | check registry, groups, statuses `PASS/FAIL/SKIP` |
| `Cli.fs` | argument parsing and dispatch |

`.harness/Ghcp.Harness.fsproj` targets **net10.0** (D13), so harness code provably compiles for
fsion's net10.0 daemon. It lists the same files, and the gate compiles it with
`TreatWarningsAsErrors`. The .NET 11 SDK pinned by `global.json` builds it using the .NET 10
targeting pack installed next to it. Every CI job therefore runs `actions/setup-dotnet` with both
`global-json-file: global.json` and `dotnet-version: <exact 10.0.Nxx>`, which installs both SDKs
into the same root. The exact version lives in `.harness/dotnet10-sdk.txt` and is chosen so its
`Microsoft.NETCore.App.Ref` patch is the one the pinned .NET 11 SDK expects for `net10.0`, so no
ref-pack download happens (ref packs are `PackageDownload`s and are not in lockfiles, which is why
the SDK is pinned instead). Bumping `global.json` bumps this file in the same PR. The project still
restores `FSharp.Core` from nuget.org (explicit `PackageReference` with
`DisableImplicitFSharpCoreReference=true`, version pinned in `Directory.Packages.props`). It
inherits the root
`Directory.Build.props`/`Directory.Packages.props` (central versions, `RestorePackagesWithLockFile`,
locked restore in CI) but overrides `TargetFramework` and sets `IsAotCompatible=false`. Its
`.harness/packages.lock.json` is committed and covered by `lockfile-guard`, so a surprise restore
fails `harness-compile` with a lockfile diff rather than drifting. Locally, the
`net10.0` build likewise needs a .NET 10 SDK/runtime, which fsion requires anyway. Without it,
`gate` reports `harness-compile` as SKIP locally; with `CI=true` it fails.

## LOC ratchet (`loc-guard`)

- Scope: `Repo.enumerateSourceFiles` walks the working tree for `*.cs`, `*.fs`, `*.fsx`, `*.ts`,
  `*.svelte`, `*.css` files. Untracked files count too, deliberately stricter than a tracked-only
  check.
- Exempt: `*.g.cs`, `*.generated.ts`, `**/obj/**`, `**/bin/**`, `node_modules`, lockfiles,
  `bench/scenarios/**` and `tests/**/Fixtures/**` (data), `ui/dist/**`.
- Rule 1: no hand-written file exceeds **1,000** lines (hard cap, no waivers).
- Rule 2 (ratchet): files above 800 lines are recorded in `.harness/loc-ratchet.txt`
  (`path<TAB>lines`); a listed file may shrink but not grow; a file newly crossing 800 fails until
  added in the same PR; stale entries fail.

## Platform tiers

| Tier | RID | Runner | Per-PR CI | Blocking |
|---|---|---|---|---|
| 1 | win-x64 (Windows 11 target; CI on windows-latest, same NT 10 family) | `windows-latest` | build, test (JIT + `--aot`), publish, smoke `--require-ui` | yes |
| 1 | linux-x64 | `ubuntu-latest` | build, test (JIT + `--aot`), publish, smoke `--require-ui`, full guards | yes |
| 1 | osx-arm64 | `macos-latest` (arm64) | build, test (JIT + `--aot`), publish, smoke `--require-ui` | yes |
| 2 | linux-arm64 | `ubuntu-24.04-arm` | publish + smoke | no (`continue-on-error`) |
| 2 | win-arm64 | `windows-11-arm` | publish + smoke | no (`continue-on-error`) |

No osx-x64. Tier 2 stays only while it is free: same code, no platform branches, no design work. If
a tier-2 job needs real effort (a runner unavailable to the repo's plan, a toolchain gap), it is
removed and the reason recorded here. NativeAOT does not cross-OS compile, so every RID publishes on
its own OS runner.

## CI workflows

All workflows: `permissions: contents: read` (release adds `contents: write`), env
`DOTNET_CLI_TELEMETRY_OPTOUT=1`, `DOTNET_NOLOGO=1`, `DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1`,
actions pinned by full SHA (`actions/checkout`, `actions/setup-dotnet` reading `global.json` plus the exact .NET 10 SDK from `.harness/dotnet10-sdk.txt` for the harness,
`pnpm/action-setup`, `actions/setup-node`, `actions/upload-artifact`, `actions/download-artifact`,
`actions/cache`), no secrets except `GITHUB_TOKEN` in release, `concurrency` cancels superseded runs.

| Workflow | Trigger | Jobs |
|---|---|---|
| `ci.yml` | push to `main`, PRs | `ui` (ubuntu: `build.fsx ui` + `ui-contract --check`, uploads `artifacts/ui`; from 0017) -> `tier1` matrix {windows-latest/win-x64, ubuntu-latest/linux-x64, macos-latest/osx-arm64}: download `artifacts/ui` (once it exists), `gate --group build`, `gate --group tests`, `publish`, `dependency-guard --binaries` (from 0019; the windows job runs `msalruntime-fetch` before `gate --group tests` and before it), `smoke --require-ui` (from 0017), upload binary; `guards` (ubuntu: `gate --group guards`, including `dependency-guard`'s source half; from 0019); `tier2` matrix {ubuntu-24.04-arm/linux-arm64, windows-11-arm/win-arm64}: publish + smoke, `continue-on-error: true`; `ui-e2e` (ubuntu, from 0017) on the linux-x64 binary |
| `bench.yml` | `workflow_dispatch` (scenarios, targets, duration) | ubuntu-latest: baseline-setup, macro, equivalence, cold-start, size, report; uploads `bench/results` JSON |
| `release.yml` (0021) | tag `v*` | rebuild + gate, `ui` once, publish tier-1 (and tier-2 if green) with the same `artifacts/ui`, `dependency-guard --binaries` on every release artifact, smoke each, checksums, GitHub release |

In 0001 `ci.yml` contains `guards`, `tier1` and `tier2` only. `tier1` runs `gate --group build`,
`publish` once, then `gate --group tests --no-publish` (JIT tests plus the smoke check on the binaries
`publish` just linked), and uploads `artifacts/publish/<rid>/ghcp*`. `tier2` runs `publish` and
`smoke --no-publish` with `continue-on-error: true`. Each job therefore AOT-links once and smokes once.
`test --aot`, `smoke --require-ui`, the `ui`/`ui-e2e` jobs and `bench.yml` arrive with the goals that
own them.

Embedded-UI build order: `ui` runs once per workflow, and every publish job consumes the same
artifact, so all RIDs embed byte-identical assets. Before 0017 no UI exists and `smoke` does not
pass `--require-ui`.
