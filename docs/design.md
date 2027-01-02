# ghcp design (Phase 0)

`ghcp` is a from-scratch .NET 11 C# Native AOT rewrite of `ghc-proxy`: a local proxy that turns
the GitHub Copilot (and M365 Copilot gateway) upstream into OpenAI- and Anthropic-compatible
endpoints for Claude Code, Cursor, Codex-style clients and scripts such as `ghc-search`.
The TypeScript implementation (`ghc-proxy` 0.12.5, Bun/Node, Elysia, Svelte 5) is the behavioral
reference. ghcp keeps its compatibility contract, not its code: nothing is translated line by line.

This file is the index, the binding decisions, the operator decision log and the goal list.
Every goal in [`goals/`](../goals/) links here. Detail lives in `docs/design/`:

| Document | Contents |
|---|---|
| [design/parity-matrix.md](design/parity-matrix.md) | Every ghc-proxy feature surface -> ghcp slice, priority, goal; behavior deltas |
| [design/slice-map.md](design/slice-map.md) | Vertical-slice layout, platform seams, shared kernel, naming rules (checkable) |
| [design/canonical-ir.md](design/canonical-ir.md) | Canonical IR, adapter seams, M + N counts, fidelity, passthrough tiers, patch ops |
| [design/aot-and-dependencies.md](design/aot-and-dependencies.md) | AOT constraints, NuGet/npm choices, embedded UI, .NET practices, test strategy |
| [design/performance.md](design/performance.md) | The 100x target, metrics, fairness rules, statistics, methodology, predictions |
| [design/harness-and-ci.md](design/harness-and-ci.md) | Canonical `build.fsx` command list, `.harness/*.fs`, guards, platform tiers, CI |
| [design/security.md](design/security.md) | Token storage, logging hygiene, bind/guard policy, override rules |

## Binding decisions

1. **Runtime.** .NET 11 (`global.json` 11.0.100, `rollForward: latestFeature`), C# latest,
   `PublishAot=true`, `InvariantGlobalization=true`, `WebApplication.CreateSlimBuilder`,
   System.Text.Json source generation only (`JsonSerializerIsReflectionEnabledByDefault=false`).
   Every AOT/trim/single-file analyzer warning is an error and is never suppressed. Minimal API only.
2. **Platforms.** Tier 1: **win-x64 (Windows 11 only), linux-x64, osx-arm64**. Every PR builds,
   tests, AOT-publishes and smoke-tests all three on native runners, and every binary embeds the
   UI. No osx-x64. Tier 2: linux-arm64 and win-arm64 as best-effort, non-blocking CI publish +
   smoke jobs on free arm64 runners, kept only while they need no platform-specific code or
   design work.
3. **Platform seams.** OS-specific behavior (app data dir, credential protection, owner-only file
   permissions, browser/child-process launch, M365 token broker) lives only in `src/Ghcp/Platform/`: one interface per
   concern, one implementation per OS, selected once at startup. The single exception (D16) is the M365
   token broker: Windows registers two named implementations, and only `M365BrokerChain` orders them. `OperatingSystem.Is*` /
   `RuntimeInformation.IsOSPlatform` anywhere else fails `platform-guard`.
4. **Architecture.** Vertical slices under `src/Ghcp/Features/<Slice>/`; one feature = one folder;
   unique, greppable type names; tiny, specifically named shared kernel under `src/Ghcp/Kernel/`.
   No `Service`/`Helper`/`Manager`/`Utils` buckets. Enforced by `naming-guard`.
5. **No M x N.** Cross-protocol generative traffic flows client protocol -> inbound adapter ->
   canonical IR -> outbound wire adapter (3 + 3 adapters for 3 x 3 combinations); streams flow
   wire SSE decoder -> canonical events -> client encoder (3 + 3). Same rule for credential
   origins, config sources and dashboard views. Same-protocol traffic uses the explicit
   passthrough tiers, whose shaping is a closed set of patch operations.
6. **Copilot shaping lives once, in the outbound wire adapter**, as patch operations on wire bytes
   (request and per-frame response). Inbound adapters never know about Copilot.
7. **No unrecorded drops.** Semantic fields a wire cannot carry are `400` before dispatch; fields
   ghc-proxy ignores are ignored too, but each drop is counted as an effect (`lossy_field_ignored`).
8. **Compatibility.** Same routes, root and `/v1` aliases, status codes, error dialects, default
   port `4141`, CLI subcommands/flags/aliases, and `config.json`/`credentials.json` JSON schemas as
   ghc-proxy, including canonical Base64 token values in `credentials.json`. ghcp is
   **schema-compatible but not file-shared**: it uses its own app dir, and the one-shot
   `ghcp import-ghc-proxy` (Goal 0003) is the bridge. Config errors behave as in ghc-proxy: only
   invalid `accountRouting`, `m365` or `--port` fail startup, plus the ghcp-only GitHub base-URL keys
   (security.md, operator decision 2026-12-16) and a bad selected extra CA bundle; any other
   invalid value warns and falls back to its default. Intentional deltas are listed in
   parity-matrix.md and nowhere else.
9. **Frontend.** Svelte 5 + Vite (latest stable, pinned), pnpm, ghc-proxy's visual language,
   dark/light toggle; precompressed (br + gzip) assets embedded at build time from
   `artifacts/ui/` with no generated source files; typed client generated from the C# contracts.
10. **Automation is F# only**: thin `build.fsx` (<= 30 LOC) + `.harness/*.fs`. Runs under
    `fsion build.fsx -- <cmd>` (local) and `dotnet fsi build.fsx <cmd>` (CI). No `.sh`/`.mjs`/`.ps1`.
11. **Size limit.** Hand-written source files <= 1,000 lines (`loc-guard`, ratcheted).
12. **Tests.** TUnit; `Ghcp.CodecTests` (NativeAOT-published, no TestHost) + `Ghcp.HostTests`
    (JIT, in-memory host + in-process mock); AOT binary smoke per RID; table-driven fixtures.
    Every goal pass condition is a command with an explicit threshold.
13. **Performance.** 100x vs ghc-proxy applies to proxy-owned metrics measured against a
    deterministic local mock with verified-equivalent work on both sides, never to end-to-end
    wall clock. performance.md gives predictions, including where 100x is unreachable.
14. **Security.** Bind `127.0.0.1` by default; operator endpoints loopback-only; tokens stored
    per-user owner-only (Base64 like ghc-proxy; DPAPI envelope on Windows as a documented delta);
    no token, prompt or payload in logs.
15. **Latest protocol outbound, legacy inbound (owner rule).** Every upstream request uses the
    latest protocol version the target accepts (per wire and target, fixed by a dated probe;
    canonical-ir.md section 4 version table) and its current field names, and never carries a
    deprecated field for backward compatibility: Chat sends `max_completion_tokens` (never `max_tokens`), Responses
    `max_output_tokens`, Messages `max_tokens` (its current name). Inbound, older protocol versions
    and deprecated fields are upgraded to the current equivalent wherever one exists (Chat
    `max_tokens` -> IR `MaxOutputTokens` -> `max_completion_tokens`; `functions`/`function_call` ->
    `tools`/`tool_choice`), never rejected just for being old. The upgrade runs before wire
    selection. Every officially deprecated field is on the per-wire list (canonical-ir.md section
    4) with an action: `upgrade`, or for fields with no equivalent `drop+count` or `400` per
    decision 7. `deprecated-field-guard` enforces the list on every captured upstream request. The
    `max_tokens` -> `max_completion_tokens` rename changes the effective limit for reasoning and
    Gemini models (ghc-proxy `docs/research/sampling-parameters.md`); it is mandated and disclosed
    as delta `chat-token-field`.
16. **GPT-5 series retired (owner rule).** No shim that exists only for GPT-5 models is ported: the
    `gpt-5.4`/`gpt-5.4-*` `max_completion_tokens` rename list, the
    `chatCompletionsUseMaxCompletionTokens` config key (still parsed, then ignored with a warning),
    and the `*-codex` `top_p` parameter-filter exemption. Each deletion is listed with its reason in
    parity-matrix.md "Deleted shims".

## Operator decision log (2026-12-15, round 2 additions 2026-12-16)

| # | Question | Decision |
|---|---|---|
| D1 | Daemon/background mode | Drop (absent in ghc-proxy); P2 candidate, no goal |
| D2 | M365 `msc-auth` helper | Superseded by D15 (the earlier default kept the helper external) |
| D3 | Tokenizer AOT | Resolved in 0007d: `Microsoft.ML.Tokenizers` plus its two rank-data packages shipped (zero IL warnings, ids equal to `gpt-tokenizer@3.4.0` on every probed string, BOM-leading text included, because the ranks the reference cannot reach are neutralized at load), see the tokenizer row of `aot-and-dependencies.md` for the construction and the merge-time size delta |
| D4 | `--manual` approval | P1, kept (Goal 0012); redirected input and EOF reject (Q3), and prompts are FIFO and abortable (Q4) |
| D5 | Claude-family fallback | Unified across all generative paths; deliberate behavior delta (ghc-proxy applies it only where the chat adapter builds a plan) |
| D6 | Chat clients -> Responses-only models | On by default; capability delta |
| D7 | Dashboard visuals | Keep ghc-proxy's visual language; dark/light toggle required |
| D8 | Platform tiers and seams | Decisions 2 and 3 above (owner rule) |
| D9 | Token encoding | Canonical Base64 like ghc-proxy on all OSes; the Windows DPAPI envelope is a documented delta; import decodes first |
| D10 | ghc-proxy bugs found in audit | Device flow ignoring `slow_down`/`expired_token` is fixed as a deliberate delta (parity-matrix delta table). The former `max_tokens` rename-loss item is moot under decisions 15 and 16 |
| D11 | Config resilience | Match ghc-proxy: hard-fail only for `accountRouting`, `m365`, `--port`; the ghcp-only GitHub base-URL keys also hard-fail. `gheDomain` is applied and normalized at URL derivation (Goal 0013b): legacy mode is credential-first, routed mode uses each credential's domain and ignores config `gheDomain`, and `githubBaseUrl`/`githubApiBaseUrl` overrides win over derived GHE URLs (2026-12-16; `accountRouting` refusal removed by 0013a, `gheDomain` refusal removed by 0013b) |
| D12 | Dashboard headers | Match ghc-proxy exactly: CSP, base headers, `no-store` everywhere, bodyless-mutation rule |
| D13 | Harness TFM | `.harness` stays `net10.0` for fsion; CI installs the exact .NET 10 SDK pinned in `.harness/dotnet10-sdk.txt` next to the `global.json` SDK |
| D14 | Protocol versions and GPT-5 (round 3, 2026-12-16) | Owner rules recorded as decisions 15 and 16 |
| D15 | M365 credential in-process (owner rule, 2026-12-16; supersedes D2) | No `msc-auth` exe, no child process, no `GHC_MSC_AUTH_EXE` lookup. The M365 credential runs in-process behind one Platform seam, `IM365TokenBroker`: WAM on Windows, "unavailable" with a clear message on Linux and macOS. The `M365BrokerCredential` slice consumes it as one more `IUpstreamBearerSource`. The packaging choice (embedding `msalruntime.dll`) is superseded by D16 |
| D16 | M365 auth backends (owner rule, 2026-12-16; supersedes D15's embed) | ghcp never embeds or ships `msalruntime`. Two Windows backends behind `IM365TokenBroker`, in one ordered fallback chain (`M365BrokerChain`, `m365.authBackends`) with no per-backend branching elsewhere. Single `net11.0` TFM, unchanged RIDs, no Windows TFM (CsWinRT rejected). Backend A's MSAL.NET form and the A-first order are superseded by D17 |
| D17 | M365 backends, final (owner rule, 2026-12-16) | **Order** `["winrt", "msal"]` by default: **B** `WinRtM365TokenBroker` (WAM via hand-written WinRT ABI, `wam_compat=2.0`) is primary, and **A** `MsalRuntimeM365TokenBroker` runs only when B fails. The order is configurable. **A** calls the `msalruntime` C API through `LibraryImport`, with no MSAL.NET, `.Broker` or `.NativeInterop` package. Its DLL is fetched on demand (`ghcp m365 install` or fallback) from the pinned NativeInterop nupkg on nuget.org: only the DLL is extracted, the whole-nupkg SHA-256, file SHA-256, Authenticode and Microsoft Root CA 2011 chain are checked, the file sits in a per-user DACL'd cache, is held with `FileShare.Read` and is loaded by absolute path, and `MsalRuntimeSelfCheck` resolves its exports. ghcp ships **zero non-MIT code**; `dependency-guard` (0019 source and file names, 0019a binary content) fails on any `Microsoft.Identity.Client.NativeInterop`/`.Broker` (or any `Microsoft.Identity.Client*`) package, lock entry or published assembly. **win-arm64** M365 is tier-2 best effort, untested on hardware and non-blocking. **`--msc-auth-exe`** is not ported (intentional drop; normal unknown-option error). The C API is an undocumented ABI, contained by the pins and the self-check. **Provenance**: backend A's C declarations come from Microsoft's MIT-licensed `MSALRuntime*.h` headers in the `pymsalruntime` PyPI sdists; the earlier decode of the NativeInterop managed assembly is withdrawn as a source (evidence "Provenance"). Review r2 hardening: pinned `HomeAccountId` across backends, handle ownership moved to completions with an abandon cap, `Installable` state with background install, final-path compare, ancestor ACL rule, and `SetDefaultDllDirectories`. Review r1 hardening: one pass per call, no stickiness, and a 60 s skip for an unhealthy backend; 30 s / 120 s native deadlines with cancel+abandon; an error-class table; `oid.tid` account identity with WAM duplicate collapse; a load-time path walk (no reparse points, owner/DACL), post-load file-id check and a throwing resolver. Evidence: [m365-auth-aot-spike](evidence/m365-auth-aot-spike.md) (spikes B, A, C). No open owner questions |
| D18 | Goal 0019b scope and size (owner decision item 78, 2026-12-27) | Split 0019b at the F seam: 0019b is the M365 gateway route-target core (no 0016 dependency; ~16.5 h band 15-18 h; 12 h waiver approved under the owner standing rule <=24 h, review confirmed no clean smaller split); 0019c is the M365 dashboard API, config persistence and account operations (~8.0 h, <=12 h, no waiver; requires 0019b and 0016c). |
| D19 | Goal size rule and 0015 waiver (owner rule, 2026-12-27; decision item 78) | A goal whose honest estimate exceeds 12 h and which review confirms has no clean <= 12 h split is approved up to 24 h without asking the owner (standing rule). Goal 0015 is waived at 13.0 h (band 12-14.5 h) as one contract / one PR: five split seams were reviewed and no clean <= 12 h split exists (see goal 0015 Size); one evidence set, no split rows |
| D20 | Goal 0022 activation, size and evidence (owner directive, 2026-12-28) | Contract and implementation go in ONE PR for a not-yet-started goal with one Opus 5.5 review; 0022 is ~24 h (band 22-27 h), waived as one PR under the owner standing rule (<=24 h). Generated evidence and mutation red/green logs are not committed under `docs/evidence/**`; CI produces/checks them as artifacts and already merged frozen evidence stays untouched. Pinned benchmark baseline: `ghc-proxy` 0.12.6 (package source matches parity oracle `ee0b3d56`); headline host is the owner Windows 11 `cpc-lhan-awgglb` (`win-x64`), `bench.yml` ubuntu-latest is reproducibility only |
| D21 | Goal 0023 scoping (owner directive, 2026-12-29, decision item 78) | 0023 starts with a profiling/attribution pass, not tuning: per scenario, where ghcp's CPU, allocations/GC and latency go, the gap to Bun on S3/S4/S6, the worse S5/S7 event p99 against Node, and the cold-start split, reported with measured share and an achievable target per metric. **No tuning change until the owner sees the report and picks the target**; phase A changes no product file, adds no package and writes no `bench/results` row (profile JSON and reports live in `artifacts/bench-profile/` and the PR body). External profilers are documented per host, never a harness dependency |
| D22 | Goal 0023 phase B targets (owner decision, 2026-12-29, decision item 78) | **The 100x-vs-ghc-proxy target is dropped.** Phase B is measured on a quiet host against a same-run Node baseline and its Done-when is: (1) no scenario slower than Node (end-to-end scenario numbers decide), (2) small-request S1 added overhead p50 <= 250 us, (3) cold start to first served request <= 200 ms p50. Conditions (2) and (3) were amended by D23 on 2026-12-30: both are accepted unreachable at their measured floors, so only (1) remained binding, and D24 accepted it as missed on 2026-12-31. It also closes the four ranked phase-A bottlenecks (payload-scaled JSON pipeline, translated Responses S6, allocation amplification/GC, S4 SSE forwarding wait) with profile-targeted changes, each kept only if a BenchmarkDotNet row or the end-to-end profile shows a gain. No committed result dumps, no benchmark-specific product path. The goal closed Done on 2026-12-31 by D24 |
| D23 | Goal 0023 targets 2 and 3 accepted unreachable (owner decision, 2026-12-30, decision item 78) | Target 2 (small-request S1 added overhead p50 <= 250 us) is accepted unreachable at 446.6 us against Bun's own 418.8 us for the same hop on the quietest window (latest quiet window 501.1 us against Bun 676.1 and Node 685.2; about 30 us is product work, the rest Kestrel, HttpClient and GC). Target 3 (cold start <= 200 ms p50) is accepted unreachable at 207.05 ms p50 (spawn -> accept 196.83 ms), bound by the remote PKGBUILD probe that frozen Goal 0004b requires before the token exchange. Neither is tuned further; both floors stay recorded in `docs/design/performance.md` and `goals/0023-performance-tuning.md`, whose Phase B Done-when marks the two lines stuck. Only target 1 (no scenario slower than Node) remained binding; D24 accepted it as missed on 2026-12-31 at its measured quiet-window gap. |
| D24 | Goal 0023 target 1 accepted as missed, goal closed Done (owner decision, 2026-12-31, decision item 78) | The owner chose Option A: target 1 (no scenario slower than Node) is accepted as missed and the gap is recorded rather than tuned further. On the probe-quiet windows measured on 2026-12-30, S3 missed in all five by 248-412 us (7-11 % of p50; ghcp 3,619.6-3,755.1 us against Node 3,278.4-3,449.1) while ghcp's total process CPU per request was already below Node's, and S7 passed the first full window (1.16x) but missed the second (1,740.1 against 1,713.75 us, 0.981x [0.962, 0.998]) on a window whose own baseline moved; the other five scenarios beat Node in both windows. Targets 2 and 3 stay accepted unreachable (D23). The last Done-when cell, the S1 c=32 throughput cell, re-ran on 2026-12-31 at 3,774-3,907 requests/s against the phase-A cell's 2,155 (+75.1 % and +81.3 %) with 471.9-479.1 us CPU per request against 468 (+0.8 % and +2.4 %), still below the same host's c=1 cells, so the activity-store convoy did not return and the cell also beats the post-store-change cell it answered (2,457 at 445 us). Goal 0023 closes Done; nothing further is tuned for it, and a later goal that wants the S3 cell can pick the streaming validator (one parse instead of parse-then-validate) already attributed in `docs/design/performance.md`. |
| D25 | Performance tuning round, one goal (owner decisions, 2027-01-01) | One new goal, [0025](../goals/0025-blazingfast-performance-tuning.md), covers the round with mechanical Done-when and must-fail proofs per candidate; as an exception to one goal = one PR, Lane 0 and each implementation lane (C4 with M1 is one) are separate PRs and a closing PR delivers the goal; the round is ~44 h (amended to ~56 h below), over the 24 h goal ceiling by this decision. No local build, test or benchmark while the Goal 0024 matrix runs (it is the before baseline). Lane 0 (schema-only validator row, fresh S3 and S7 profiles) precedes code; then C1, C4 with M1, C3 after its profile, C2 last, C5 as a droppable A/B, C6 wording and timing marks only. The S1 250 us target stays accepted as missed unless profiling finds something large. x86-64-v3 is excluded without explicit owner approval, and no shipped build or benchmark number uses `IlcInstructionSet=native`. The 0024 matrix is re-run on the final code and its owner gate is unchanged. Amended 2027-01-01 after Lane 0 (PR #90): C7 (S3 request rewrite, ~8 h) is added and C3 is extended to cover the S7 subagent-marker rewrite (~10 h); C1 starts first, C7 in parallel once the amendment merges, then C4 with M1, C3, C2; the closing PR updates `docs/perf/report.md` on the final code before this goal closes |
| D26 | A-to-A carries no intermediate layer (owner decision, 2027-01-01) | The canonical IR and any other intermediate representation exist only for A-to-B translation between different wire formats. A-to-A (same wire in and out) has no IR and no full `JsonRewriteNode` object tree built only to feed validation and facts: it runs an allocation-free validation probe over the original bytes, the facts decide which patches apply, and it forwards the original bytes unchanged or runs one splice pass that edits only the patched ranges. The object tree may be built only lazily, to produce the 400 body of an invalid request. Binding in [canonical-ir](design/canonical-ir.md) section 5; delivered by [Goal 0025](../goals/0025-blazingfast-performance-tuning.md) C8a-C8e. Carve-out: same-wire Responses emulator requests are translated and use `facts.Root`/`JsonNode`; a C8 piece stops and reports before changing that classification. Recorded exceptions that no piece covers (owner decision: audit N8, not scheduled) are listed in that section 5 |
| D27 | No unnecessary encoding conversions (owner decision, 2027-01-01) | Every transcoding is a cost: UTF-8 bytes to a .NET UTF-16 `string`, UTF-16 back to UTF-8, and decoding JSON escapes. Data stays UTF-8 bytes from socket to socket and is converted only where the destination truly requires UTF-16: an API that takes `string` and has no byte overload, or error bodies and logs built off the success path. Binding in [canonical-ir](design/canonical-ir.md) section 5; [Goal 0025](../goals/0025-blazingfast-performance-tuning.md) audits the transcoding sites and guards the hot paths |
| D28 | Goal 0025 round amended (owner decisions, 2027-01-01) | Amends D25's order and total. Order: Lane 0; C1 and C7; C4 with M1; C3; C2. G1 (transcoding allocation guard) is dispatched as its own lane and merges before any C8 piece; N1 is the first new candidate after it, preferably before C8a. C8 is split, with no size waiver, into C8a (first), then C8b, C8c and C8e, with C8d1 after C8c and C8d2 after C8d1; N3 and C5 follow all C8 pieces; the TA audit is report only. The round is ~154-170 h by current estimates, over the 24 h goal ceiling by these owner decisions; no piece or candidate may exceed 24 h |

## Request flow (generative routes)

```text
Kestrel -> HostnameTargetSelector (account) -> slice endpoint (e.g. MessagesEndpoint)
  -> GenerativePipelineRunner (sole owner of RequestBufferLease on every tier, disposed at end of
     exchange; overload model fallback loop)
     -> JSON syntax check -> RequestGuard (rate limit, then approval, only when enabled)
     -> schema validation + RequestFactsScanner -> ModelResolver (rewrite/fallback/compact)
     -> WireSelector (feature x wire x ModelProfile) -> PassthroughDecision
          passthrough: JsonStreamRewriter(patch ops) -> UpstreamDispatcher -> frame copy (+ frame patches/observers)
          translate:   inbound decoder -> ConversationRequest -> outbound encoder (+ same patch ops)
                       -> UpstreamDispatcher -> wire SSE decoder -> ConversationStreamEvent -> client encoder
     UpstreamDispatcher -> UpstreamAdmissionQueue -> upstream attempt; recovery can re-enter admission
     <- terminal 529 before commit: re-run resolution/selection/encoding for the fallback model (one same-wire hop in 0012)
  -> RequestActivityRecorder (metadata only)
```

0001 staging: `ChatCompletionsHandler` rents and returns the request buffer, and the runner only
borrows the `ReadOnlyMemory<byte>`. Goal 0007 introduces `RequestBufferLease` and runner ownership:
rent once, dispose once after response commit and after the overload-fallback hop, if any. Goals
0007 and 0012 already rely on this invariant; only its landing goal changes.

`UpstreamDispatcher` coordinates the per-target admission queue, cooldowns, recovery budget,
same-model retries (replaying the encoded bytes), and 401 refresh-and-replay. An admission slot
stays with an exchange until the body ends or the exchange is aborted or disposed. The runner
owns the total upstream deadline across both models, including body streaming. Overload *model*
fallback re-encodes, so it lives one layer up in the runner (canonical-ir.md section 5).

## Glossary deltas vs ghc-proxy

- *Execution strategy* becomes a **wire selection** plus a **passthrough decision**; there is no
  per-route strategy registry.
- *Route target* (GitHub account or M365 gateway) is kept: base URL + credential source + catalog +
  queue + gates. Target is orthogonal to wire.
- *Translation policy* becomes **fidelity evaluation** over (IR feature, wire, `ModelProfile` =
  advertised capabilities + dated quirk sets).

## Goal series

One goal = one PR, sized for one ~12 h agent run. `Ready` goals can start once their prerequisite is
accepted; `Provisional` goals are refined against earlier results before activation.

| Goal | Title | Status | Prerequisite |
|---|---|---|---|
| [0001](../goals/0001-walking-skeleton.md) | Walking skeleton: AOT chat forwarding on 3 RIDs, core harness, first bench row | Done | none |
| [0002](../goals/0002-harness-completion.md) | Harness completion: all guards, AOT codec tests, bench report | Done (CI green on `b0e4b41`; done on merge) | 0001 |
| [0003](../goals/0003-github-auth-token-lifecycle.md) | Platform seams, device-flow auth, credential store, token lifecycle, import | Done | 0002 |
| [0002b](../goals/0002b-test-egress-guard.md) | Test egress guard: in-process detector, canary, offline CI job | Done (merges before the next feature goal) | 0003 |
| [0002c](../goals/0002c-mutation-evidence-guard.md) | Mutation evidence guard, goal lifecycle (Done + frozen evidence at merge) | Done | 0002b |
| [0002d](../goals/0002d-parser-rule-security-guards.md) | Parser rule: analyzer host, scrape meta-guard, security guards on Roslyn and XML, banned regex APIs | Done (PR #19) | 0002c, 0006 |
| [0002e](../goals/0002e-structured-test-output-evidence-v2.md) | Structured test output and evidence v2 (TRX, harness JSON, Markdig) | Done | 0002d |
| [0002f](../goals/0002f-remaining-guards-on-parsers.md) | Remaining guards and harness checks on parsers; waivers reach zero | Ready (not scheduled) | 0002d |
| [0002g](../goals/0002g-evidence-guard-hardening.md) | Evidence guard and test-runner hardening deferred from the 0002e review | Provisional (no Done-when yet) | 0002e |
| [0004](../goals/0004-config-catalog-operator-routes.md) | Config pipeline, model catalog, operator routes, env proxy, banner and drain | Done (merged in #9) | 0003 |
| [0004b](../goals/0004b-editor-version-check-usage.md) | Editor version header and `check-usage` (split from 0004; parallel lane with 0005) | Done (PR #10) | 0004 (and 0004c for the editor trust clause) |
| [0004c](../goals/0004c-upstream-trust-socks-proxy.md) | Upstream trust anchors (`extraCaCertsPath`) and SOCKS5 environment proxy (split from 0004) | Done (2026-12-18, PR #12) | 0004 |
| [0005](../goals/0005-chat-completions-parity.md) | Chat Completions parity: Copilot chat shaping via patch ops | Done (PR #15) | 0004 (and 0002b/0002c before merge) |
| [0005b](../goals/0005b-deprecated-field-guard-bench-micro.md) | Deprecated-field guard and chat wire micro benchmark (split from 0005) | Done (PR #17) | 0005 |
| [0006](../goals/0006-messages-native-passthrough.md) | Native Messages, error dialects | Done (PR pending) | 0005 |
| 0006c (version adoption; Goal 0006 Activation note Q1; goal not yet written) | Adopt `anthropic-version` 2026-10-21 after probes P-M/P-V and add the three request-side changes | Provisional | 0006 |
| [0007a](../goals/0007a-canonical-ir-chat-translation.md) | Canonical IR, Messages <-> Chat, wire selection, synthetic fixtures (split from 0007) | Done (PR #21) | 0006 |
| [0007b](../goals/0007b-real-request-corpus.md) | Recorded Claude Code request corpus, capture sandbox, corpus guard | Done (PR #28) | 0007a + precursor PR (`corpus-capture.yml`) |
| [0007c](../goals/0007c-rewriter-number-hardening.md) | Rewrite vocabulary, validator boundaries and existing number-path hardening | Done (PR #27) | 0007a |
| [0007d](../goals/0007d-count-tokens-tokenizer.md) | Count tokens, tokenizer and Chat SSE field rule (was the 0007b stub) | Done | 0007a, 0007c |
| [0008](../goals/0008-responses-passthrough.md) | Responses passthrough, resources, request shaping, built-in tools | Done (PR #20) | 0005 |
| [0009](../goals/0009-messages-responses-translation.md) | Messages <-> Responses via IR, carriers, stream guards | Done | 0007a, 0008 |
| [0010a](../goals/0010a-responses-chat-bridge.md) | Responses client to Chat wire: the Responses -> Chat create bridge (`responsesChatCompletionsFallback`) | Done (PR #39) | 0009 |
| [0010b](../goals/0010b-cross-wire-cells.md) | Cross-wire cells: Chat -> Responses/Messages, Responses -> Messages, Messages wire translated tier (`crossWireReach`, default true; false restores pre-0010b selection) | Done (PR #45) | 0009, 0010a |
| 0010c (round-trip suite; goal not yet written) | Round-trip property: per-protocol `encode_P(decode_P(x))` JSON equivalence over an "exact" fixture set with its case count | Provisional | 0010b |
| [0011a](../goals/0011a-model-routing-policy.md) | Model routing policy: `modelRewrites`, D5 family fallback on all scopes, compact small-model routing, model trace (split from 0011) | Done (PR #50) | 0010a, 0010b, 0012 |
| [0011b](../goals/0011b-request-policies.md) | Request policies: `modelReasoningEfforts`, `acceptToolReference`, Responses compaction, context management and parameter filters (split from 0011) | Done (PR #51) | 0011a |
| [0011c](../goals/0011c-cross-wire-overload-fallback.md) | Cross-wire overload fallback: selection-based eligibility, pristine re-encode, disclosure and trace (split from 0011) | Done (PR #52) | 0011a, 0010b, 0012 |
| [0012](../goals/0012-upstream-queue-recovery.md) | Upstream admission, same-model recovery, same-wire overload fallback, timeouts, throttling, manual approval | Done (PR #22) | 0006 |
| [0013a](../goals/0013a-multi-account-routing.md) | Multi-account hostname routing and per-target isolation (split from 0013) | Done (PR #38) | 0012 |
| [0013b](../goals/0013b-account-registry-ghe.md) | Account registry, ConfigFileStore, legacy migration and GHE Cloud (split from 0013) | Done (PR #41) | 0013a |
| [0014a](../goals/0014a-embeddings-images.md) | Embeddings and images passthrough (split from 0014) | Done (PR #55) | 0012, 0016a |
| [0014b](../goals/0014b-decisions-systemone.md) | Decisions and System One (split from 0014) | Done (PR #58) | 0012, 0016a, 0014a |
| [0015](../goals/0015-responses-emulator.md) | Responses official emulator | Done (2026-12-27 owner waiver: 13.0 h, band 12-14.5 h; no clean <= 12 h split, D19) | 0008, 0010a, 0010b, 0012, 0013a |
| [0016a](../goals/0016a-observability-dashboard-api.md) | Observability, correlation, CORS and dashboard monitor API (split from 0016) | Done (PR #48) | 0013a, 0013b |
| [0016b](../goals/0016b-dashboard-account-api-contract.md) | Dashboard account API, account mutations and device auth (split from 0016) | Done (2026-12-27) | 0016a |
| [0016c](../goals/0016c-dashboard-refresh-contract.md) | Dashboard metadata refresh and contract export (split from 0016) | Done (2026-12-28) | 0016a, 0016b |
| [0017a](../goals/0017a-dashboard-ui-shell-overview.md) | Dashboard UI shell and Overview: embedded serving on all RIDs, build/contract TS tooling, shell, startup banner line (split from 0017 at the view seam) | Done (2026-12-28 D19: ~12.0 h, band 11.0-13.0 h, point <= 12 h no waiver; 0017b ~7.0 h; split ~18.5 h) | 0016a, 0016b, 0016c |
| [0017b](../goals/0017b-dashboard-ui-requests-e2e.md) | Dashboard UI Requests view and Playwright e2e (split from 0017 at the view seam) | Done (2026-12-29; 0017a split under D19: ~7.0 h, band 6.0-8.0 h, <= 12 h no waiver) | 0017a |
| [0018](../goals/0018-dashboard-ui-configure-views.md) | Dashboard UI: Accounts, Models, Behavior (contract + implementation in one PR) | Done (2026-12-29; ~11.5 h, band 11-12 h, <= 12 h no waiver) | 0017b |
| [0019](../goals/0019-m365-broker-chain-winrt.md) | M365 broker chain, credential core, backend B (WinRT WAM), `ghcp m365` CLI ([evidence](evidence/0019-m365-broker-chain-winrt.md)) | Done | 0003 |
| [0019a](../goals/0019a-m365-broker-msalruntime.md) | M365 backend A (msalruntime C API, verified on-demand download), `m365 install` ([evidence](evidence/0019a-m365-broker-msalruntime.md)) | Done (PR #13) | 0019, 0004 |
| [0019b](../goals/0019b-m365-target.md) | M365 gateway route target core: gates, traffic, catalog, config (split at F seam) | Done (2026-12-27 item 78: split at F seam; 12 h waiver approved for core ~16.5 h band 15-18 h under owner standing rule <=24 h, review confirmed no clean smaller split) | 0013a, 0013b, 0019, 0019a |
| [0019c](../goals/0019c-m365-dashboard-persistence.md) | M365 dashboard API, config persistence and account operations (F scope moved from 0019b) | Done (2026-12-28; ~8.0 h, no waiver) | 0019b, 0016c |
| [0020](../goals/0020-m365-dashboard-panel.md) | M365 dashboard panel: broker probe, sign-in, register, endpoint picker, backend and install state, target removal | Done (2026-12-30; ~12.0 h, band 11-13 h, no waiver) | 0018, 0019a, 0019b, 0019c |
| [0021a](../goals/0021a-cli-ops-diagnostics.md) | CLI diagnostics: `debug`, `selfcheck` and failed-payload dumps (split from 0021) | Done (2026-12-28, split; ~11.5 h, band 11-12 h, no waiver) | 0013a, 0013b, 0019, 0019a, 0019b |
| [0021b](../goals/0021b-claude-code-release.md) | Claude Code launch line and release distribution (split from 0021) | Done (2026-12-29; ~10.0 h, band 9-11 h, no waiver) | 0013a, 0013b, 0019, 0019a, 0019b |
| [0022](../goals/0022-benchmark-baseline-matrix.md) | Benchmark: ghc-proxy baseline, equivalence check, full matrix | Done (2026-12-29, PR #65; 2026-12-28 owner directive: contract+implementation one PR; ~24 h waived single PR; no committed evidence logs) | 0011a, 0011b, 0011c, 0012, 0016a |
| [0023](../goals/0023-performance-tuning.md) | Profiling pass (phase A, PR #69), then tuning to the owner's measured targets (phase B) | Done (2026-12-31 D24: target 1 accepted as missed with the gap recorded (S3 short in all five quiet windows by 248-412 us, 7-11 %; S7 window 2 at 0.981x [0.962, 0.998], window 1 at 1.16x) and the last Done-when cell (S1 c=32) re-run at 3,774-3,907 requests/s against the phase-A cell's 2,155 (+75.1 % and +81.3 %). D21/D22 framing: 100x dropped; phase B target is Node parity, and the S1 overhead <= 250 us and cold-start <= 200 ms targets were accepted unreachable on 2026-12-30 by D23. Phase B parts 1-4 landed; the S3 element-preserving rewrite is BDN-measured at about 2.6-3.3x (drift-discounted; -137.65 KB exact). Target 1 was then measured on 2026-12-30 on a host confirmed quiet at each run's start: S1, S2, S4, S5 and S6 beat same-run Node in both windows, S7 passes the first (1.16x) and fails the literal condition in the second (1,740.1 against 1,713.8 us, 0.981x [0.962, 0.998]) on a window whose baseline moved, and S3 is short in all five (0.85x-0.91x, 248-412 us) at a lower total process CPU per request than Node; the goal closed Done on 2026-12-31 by D24 with target 1 accepted as missed and the c=32 cell re-run over the phase-A baseline) | 0022 |
| [0024](../goals/0024-benchmark-report.md) | Final benchmark report vs ghc-proxy (owner gate) | Ready (2026-12-31, refined against 0023 Done in PR #85 under D24 and every P0/P1 goal accepted: the report is rendered from one clean release-candidate commit, every metric cell carries a CI and its resolution floor or an explicit n/a reason, the P0/P1 parity-completeness table is generated and checked, and the operator re-run is compared cell by cell against the recorded intervals. Targets are D22/D23/D24; the 100x prediction is history only. macOS is stated as not covered while the tier-1 osx-arm64 leg stays paused. Owner gate retained: final acceptance is the owner review of the report, and the agent run ends at the verifiable handoff) | 0023, 0001-0021 (incl. 0019a, 0019b, 0019c, 0021a, 0021b) |
| [0025](../goals/0025-blazingfast-performance-tuning.md) | Performance tuning round: measurement lane, then one measured change per PR (D25) | Ready (2027-01-01; execution waits for the 0024 baseline matrix run) | 0023; 0024 baseline matrix run finished |
