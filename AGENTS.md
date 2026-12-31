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
- Every guard, checker and verification step uses a real parser or analyzer; no regex or string
  scraping outside the typed primitives list. `scrape-guard` enforces this; see
  [docs/design/harness-and-ci.md#parser-rule](docs/design/harness-and-ci.md#parser-rule).
- Automation is F# only (`build.fsx` <= 30 LOC + `.harness/*.fs` + `.harness/analyzers/*.fs`). No
  `.sh`, `.ps1`, `.mjs`, `.js`.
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
  not read; upstream proxy env only with `--proxy-env`/`GHCP_USE_ENV_PROXY=1`. Tests never leave loopback
  (see Egress below).
- Tests: TUnit. `tests/Ghcp.CodecTests` (also run NativeAOT via `test --aot`, no TestHost) and
  `tests/Ghcp.HostTests` (JIT, in-memory host + in-process mock); fixtures under `Fixtures/<Slice>/`;
  no sleeps (`FakeTimeProvider`). Goal pass conditions are commands with thresholds.
- Egress (0002b): every test project references `tests/Ghcp.TestEgress`. Allowed are loopback IP
  connects, `unix` sockets, and DNS for `localhost`, `*.localhost` and loopback literals. Anything else,
  failed attempts and never-completed connects included, fails the test and the run. There is no
  allowlist. CI also runs the suites with only loopback (`egress-deny`). Point every client at the
  in-process mock or a loopback stub through the options the product reads. The single carve-out is
  the `[Explicit]` canary's 500 ms TEST-NET-1 SYN (`192.0.2.1:9`). For a direct `dotnet test`, set
  `TESTINGPLATFORM_TELEMETRY_OPTOUT=1`.
- Mutation evidence (0002c, `evidence-guard`):
  - Generated mutation descriptors and red/green logs are local or CI artifacts, not committed,
    for new goals (owner decision 2026-12-28). Keep the mechanical goal Done-when with its command
    thresholds and must-fail test; commit the evidence document, `count-thresholds.json` and
    hand-written probes/oracles. Already-merged frozen evidence and its logs stay untouched; do not
    require an open PR to regenerate committed logs.
  - `evidence-guard` validates committed artifacts when present. A canonical row whose descriptor
    and both logs are all absent is an uncommitted plan entry before and after the goal freezes;
    once any of the three exists, the strict checks below apply. Frozen goals with existing logs
    stay checked as before. Uncommitted red rows must carry `MUT.mechanical-done-when`: evidence
    `## Done when` and `## Base-red proof`/`## Must-fail` headings, the goal file's mechanical
    Done-when heading, `probes/parse-mutation-plan.ts`, valid `count-thresholds.json` covering the
    cited TRX class, and a non-empty code-span mutation coordinate.
  - When artifacts are produced, one mutation per run uses `<id>.json` plus
    `<id>.{red,green}.{trx,json}` under `docs/evidence/<goal>/mutations/` (LF/UTF-8, at most 64 KiB
    / 600 lines, no trimming marker; each log has one complete run summary per invocation with no
    duplicated field). Logs carry the exact commit, command, one-line mutation/restored
    coordinates and full test display names; only tests that fail in that mutation's red run (and
    pass in the green run) may be cited. A row without logs says `not run` in both log cells and
    `Result`.
  - CI still uploads and checks its generated artifacts (test TRX with `ci-run.json`, filtered
    counts derived from the single Gate test TRX, self-test and smoke reports, and mock captures);
    it does not require committed mutation logs.

  The merging PR makes `Done` the first word of the goal file's `Status:` and of its goal-table
  cell, and appends the goal stem to `.harness/evidence-frozen.txt`.
- CI actions pinned by full SHA; `DOTNET_CLI_TELEMETRY_OPTOUT=1`; no secrets in the repo.

## Git

Conventional commits (`feat:`, `fix:`, `docs:`, `chore:`, `refactor:`, `test:`, `perf:`); feature
branches, squash-merged PRs; do not bypass hooks. Scratch files go to the OS temp dir.
A goal PR's squash title is `<type>: Goal NNNN <title> (#N)` (binding; `evidence-guard` reads it).
Only the PR that delivers goal NNNN uses `Goal NNNN` after the type; other PRs refer to goals in lower case (`docs: revise goal 0004 ...`). `NNNN` includes a letter suffix (`0002b`, `0019a`).

- Pre-merge review (owner, 2026-12-29): one independent Claude Opus 5.5 review per PR, with no
  re-review rounds. Fix every P0/P1 finding with a test that fails without the fix, get CI green,
  then merge.
- Exception for work started from the ghcp rewrite chat (owner, 2026-12-31): Sonnet workers
  implement, an Opus 5.5 high reviewer reviews, at most 2 review rounds, then escalate to the owner.
  For that work this replaces the single-review, no-re-review limit above; the P0/P1 test and
  green-CI requirements still apply.
