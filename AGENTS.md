# AGENTS.md

`ghcp`: .NET 11 C# Native AOT rewrite of `ghc-proxy` (GitHub Copilot -> OpenAI/Anthropic-compatible
local proxy). The TypeScript ghc-proxy is the behavioral reference only; never port it line by line.

## Read first

- [docs/design.md](docs/design.md): binding decisions, operator decision log, request flow, goal list.
- [docs/design/parity-matrix.md](docs/design/parity-matrix.md): ghc-proxy surface -> slice/goal, status-code
  parity table, the complete list of intentional behavior deltas.
- [docs/design/canonical-ir.md](docs/design/canonical-ir.md): before touching protocol, stream, wire or patch code.
- `goals/NNNN-*.md`: the contract for the PR you are working on. One goal = one PR.
- Architectural change? Update the relevant `docs/design/*.md` in the same PR.

## Commands

Local fast path `fsion build.fsx -- <cmd>`; CI/fallback `dotnet fsi build.fsx <cmd>` (same args).
The canonical command list, with the goal each command lands in, is in
[docs/design/harness-and-ci.md](docs/design/harness-and-ci.md#canonical-command-list). Most used:

```text
gate [--group build|guards|tests|ui|all] [--json]   full local gate (run before every PR)
build | test [--aot] | publish [--rid <rid>] | smoke [--rid <rid>] [--require-ui]
self-test | list | mock
bench macro|compare|report|...                      see docs/design/performance.md
```

## Non-negotiable rules

- Native AOT: zero IL2xxx/IL3xxx warnings, never suppressed. STJ source generation only.
  `CreateSlimBuilder`, Minimal API only (no MVC). `InvariantGlobalization`.
- Platforms: tier 1 = win-x64 (Windows 11), linux-x64, osx-arm64, all built, tested, AOT-published
  and smoke-tested on every PR. Tier 2 = linux-arm64, win-arm64, best-effort and non-blocking. No osx-x64.
- OS-specific code only in `src/Ghcp/Platform/` (one interface per concern, one implementation per OS,
  selected once). `OperatingSystem.Is*` / `RuntimeInformation.IsOSPlatform` elsewhere fails `platform-guard`.
- Vertical slices: `src/Ghcp/Features/<Slice>/`, one feature = one folder; `src/Ghcp/Kernel/` only for
  types exchanged across slices.
- Naming (`naming-guard`): one top-level type per file, file name == type name (partial aspects as
  `Foo.Log.cs`); type names unique across the repo; banned suffixes `Service`, `Helper(s)`, `Manager`,
  `Util(s)`, `Utility`, `Utilities`, `Common`, `Misc`, `Base`; banned folders `Common`, `Shared`,
  `Helpers`, `Utils`, `Services`, `Managers`, `Misc`, `Core`. HTTP slices expose `<Slice>Endpoint`
  (+ `<Slice>Handler`). Cross-slice references only per `.harness/slice-dependencies.txt`.
- LOC: hand-written files <= 1,000 lines; files > 800 are ratcheted in `.harness/loc-ratchet.txt`
  and may not grow. Generated (`*.g.cs`, `*.generated.ts`) and fixture data are exempt.
- No M x N: cross-protocol traffic goes through the canonical IR (one inbound adapter per client
  protocol, one outbound per upstream wire). Same-protocol traffic uses the passthrough tiers. Copilot
  shaping lives once, as patch operations in the outbound wire adapter.
- Drops are never silent: semantic fields a wire cannot carry -> 400 before dispatch; fields ghc-proxy
  ignores are ignored and counted (`lossy_field_ignored`). Status codes follow the parity table.
  Claims about Copilot behavior cite a dated probe.
- Upstream requests use only the latest protocol field names (Chat `max_completion_tokens`, never
  `max_tokens`); deprecated inbound fields are upgraded, never rejected for being old
  (`deprecated-field-guard`). No GPT-5-only shims (design.md decisions 15, 16).
- Automation is F# only (`build.fsx` <= 30 LOC + `.harness/*.fs`). No `.sh`, `.ps1`, `.mjs`, `.js`.
- Packages: central versions in `Directory.Packages.props`, lockfiles committed, nuget.org only.
  Prefer BCL; new packages need a row in `docs/design/aot-and-dependencies.md`.
- A host that cannot reach `api.nuget.org` passes a local, git-ignored NuGet config with the V2 endpoint
  via `--configfile`; never commit a feed workaround. The three AOT executables declare every shipped
  RID in `RuntimeIdentifiers`, so regenerate lock files with `dotnet restore --force-evaluate` after
  adding one, and publish with `--no-restore`.
- The vulnerability audit (`NuGetAudit`) is a host problem too: a host without a reachable audit feed
  sets `NuGetAudit=false` in its own environment. No harness command sets it, so CI keeps the audit on.
- Time via `TimeProvider`; logging via `[LoggerMessage]`; HTTP via `IHttpClientFactory`.
- Security: bind 127.0.0.1 by default; never log tokens, auth headers, prompts or bodies; tokens
  stored owner-only as canonical Base64 like ghc-proxy (DPAPI envelope on Windows); `GH_TOKEN` is
  not read; upstream proxy env only with `--proxy-env`/`GHCP_USE_ENV_PROXY=1`. Tests never leave loopback.
- Tests: TUnit. `tests/Ghcp.CodecTests` (also run NativeAOT via `test --aot`, no TestHost) and
  `tests/Ghcp.HostTests` (JIT, in-memory host + in-process mock); fixtures under `Fixtures/<Slice>/`;
  no sleeps (`FakeTimeProvider`). Goal pass conditions are commands with thresholds.
- CI actions pinned by full SHA; `DOTNET_CLI_TELEMETRY_OPTOUT=1`; no secrets in the repo.

## Git

Conventional commits (`feat:`, `fix:`, `docs:`, `chore:`, `refactor:`, `test:`, `perf:`); feature
branches, squash-merged PRs; do not bypass hooks. Scratch files go to the OS temp dir.
