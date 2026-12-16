# 0001 - Walking skeleton: AOT chat forwarding on three RIDs, core harness, first bench row

Status: Ready
Prerequisite: none
Design: [docs/design.md](../docs/design.md) (binding decisions 1-4, 10-12), [slice-map](../docs/design/slice-map.md),
[canonical-ir section 5](../docs/design/canonical-ir.md) (forward-raw tier), [aot-and-dependencies](../docs/design/aot-and-dependencies.md),
[harness-and-ci](../docs/design/harness-and-ci.md) (commands marked "0001", platform tiers), [performance](../docs/design/performance.md)
Parity rows: `POST /chat/completions` root+v1 (pre-parity forwarding only), `start --port/-p --host --github-token/-g`,
token exchange (once), connection-failure status.
Reference: ghc-proxy v0.12.5 (github.com/wxxb789/ghc-proxy; a read-only checkout may sit beside this repo):
`src/routes/chat-completions/`, `src/clients/{api-config,copilot-token}.ts`, `src/start.ts`, `src/server.ts#toErrorResponse`.

## Why

ghcp is a greenfield .NET 11 Native AOT rewrite of ghc-proxy. This goal proves the delivery chain in
one short loop: an AOT binary a client can point at, serving an OpenAI chat request end to end,
built and gated by the F# harness, published and smoke-tested by CI on all three tier-1 RIDs, and
measured by the benchmark harness. Chat here is a **pre-parity forwarding path** (forward-raw);
ghc-proxy's chat shaping (initiator header, cache checkpoints, field allowlists) is Goal 0005, and
this goal's bench row is never compared with ghc-proxy.

## Scope

- Solution skeleton per slice-map.md: `Ghcp.slnx`, `Directory.Build.props`,
  `Directory.Packages.props`, `nuget.config` (nuget.org only), `packages.lock.json` per project;
  projects `src/Ghcp`, `tools/Ghcp.MockUpstream`, `tools/Ghcp.LoadClient`, `tests/Ghcp.CodecTests`
  (JIT run for now; `IsAotCompatible`, no TestHost), `tests/Ghcp.HostTests` (TestHost). Keep the
  existing `global.json`. Entry points are explicit uniquely named classes (`GhcpProgram`,
  `MockUpstreamProgram`, `LoadClientProgram`); no top-level statements (naming rule R1).
- `ghcp start` with `--port/-p` (4141), `--host` (127.0.0.1), `--github-token/-g`, env
  `GHCP_GITHUB_TOKEN` (`GH_TOKEN` is deliberately not read), and the `githubApiBaseUrl` option
  (env `GHCP_GITHUB_API_BASE_URL`; `https` or loopback `http` only). At startup it exchanges the
  GitHub token once at `<githubApiBase>/copilot_internal/v2/token` and uses `endpoints.api` as the
  Copilot base. A failed exchange exits non-zero without printing the token.
- `POST /chat/completions` and `/v1/chat/completions`, non-stream and SSE, through the
  `PassthroughDecision` type (only the forward-raw branch implemented), using Pipelines for the
  response copy and the minimal Copilot header set (bearer, editor/integration headers).
- Errors: upstream HTTP errors pass through with their status and body; a connection failure
  returns `500` with `{"error":{"message":...,"type":"error"}}` (ghc-proxy parity).
- Mock upstream: token exchange, `/chat/completions` replaying `bench/scenarios` S1 (non-stream)
  and S2 (stream) fixtures, configurable TTFB/inter-event delay, error injection (status code,
  refused connection).
- Harness commands marked "0001" in harness-and-ci.md: `build`, `test`, `publish`, `smoke`,
  `mock`, `gate`, `list`, `loc-guard`, `naming-guard`, `self-test` (for those two guards),
  `bench macro` limited to S1, targets `ghcp` and `direct` (through `githubApiBaseUrl`,
  performance.md scope note).
- CI `ci.yml`: `guards` job (ubuntu, `gate --group guards`, which includes `self-test`); tier-1 matrix (windows-latest/win-x64, ubuntu-latest/linux-x64, macos-latest/osx-arm64)
  running `gate --group build`, `gate --group tests`, `publish`, `smoke`; tier-2 non-blocking
  publish + smoke (ubuntu-24.04-arm/linux-arm64, windows-11-arm/win-arm64) if runners are available
  to the repo, otherwise omitted with the reason recorded in harness-and-ci.md. Actions pinned by
  full SHA; telemetry opt-out set.

Constraints: no suppression of IL2xxx/IL3xxx; no reflection JSON; Minimal API only; no file > 1,000
lines; no `.sh/.ps1/.mjs/.js`; tests make no network calls outside loopback; no OS checks outside
`src/Ghcp/Platform/` (none should be needed yet).

## Done when

1. **Observable pass condition.** On a clean checkout:
   - `dotnet fsi build.fsx gate` exits 0, and `fsion build.fsx -- gate` exits 0 when fsion v0.2.0
     is installed.
   - `build.fsx publish` on the host reports 0 IL warnings and a runnable `ghcp`
     (`ghcp --version` exits 0).
   - `build.fsx smoke` passes all of:
     - (a) non-stream chat returns a body byte-equal to the S1 fixture;
     - (b) stream chat returns SSE frames byte-equal to the S2 fixture, through `data: [DONE]`;
     - (c) (a) and (b) pass on both `/chat/completions` and `/v1/chat/completions`;
     - (d) injected upstream 500 and 429 reach the client with the same status and body;
     - (e) a refused upstream connection yields `500` with `type: "error"`;
     - (f) a rejected token exchange makes `ghcp start` exit non-zero, and its output does not
       contain the token.
   - `build.fsx self-test` passes and shows `loc-guard` rejecting a 1,001-line file and a growing
     ratcheted file, and `naming-guard` rejecting each of: a duplicate type name, a banned suffix,
     a banned folder, a file/type mismatch (including a `record struct`), and a top-level-statements
     file.
   - `build.fsx bench macro --scenario S1 --target ghcp,direct --concurrency 1` writes
     `bench/results/*.json` with p50/p99 for both targets, >= 10,000 measured requests each, 0
     errors, with `run_kind: "ghcp-only"` and `stage: "pre-parity"`.
2. **Judging artifact.** The outputs of `gate --json`, `smoke` and `self-test`; the result JSON;
   the goal PR's CI run with all three tier-1 jobs green (tier-2 results reported, not required).
3. **Failure control.**
   - Stop and report at once if the .NET 11 SDK is unavailable.
   - If TUnit cannot run on .NET 11, fall back to xUnit v3 on Microsoft.Testing.Platform (as the
     design allows) and report why.
   - If fsion is absent, verify only the `dotnet fsi` path and say so.
   - Fix AOT warnings at the source. A tier-1 RID that cannot pass is a blocker to report, not
     something to skip.
4. **Out of scope.**
   - Chat parity shaping (0005).
   - Device flow, credential store, refresh, `config.json`, models (0003-0004).
   - The guards marked 0002, `test --aot`, `bench report`/`compare`/`micro` (0002).
   - Messages/Responses, queue, dashboard, UI, ghc-proxy baseline.
5. **Evidence plan.** The final report pairs each pass-condition item with the command run, its
   exit code and the key output lines. It also gives the binary size per tier-1 RID (from CI
   artifacts), the S1 row, tier-2 job outcomes, and any design-doc edits made with their reasons.
6. **Mergeable alone.** Yes. Main stays green on all tier-1 RIDs, ghcp forwards chat completions
   (against the mock, and against real Copilot when given a real token), and later goals build on
   this tree.
