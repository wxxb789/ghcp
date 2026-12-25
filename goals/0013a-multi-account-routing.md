# 0013a - Multi-account hostname routing and per-target isolation

Status: Ready (2026-12-26, contract lane r2 split from 0013)

**Split and ordering.** Split from the former 0013 (2026-12-26) under the 12 h ceiling with no waiver: 0013a is the
hostname-routing and per-target-isolation half (~8.0 h); [0013b](0013b-account-registry-ghe.md) holds
`ConfigFileStore`, the account registry/transaction journal, legacy single-account migration and GHE Cloud (~8.25 h).
Ordering: **0013a first, then 0013b**, because 0013b truly needs 0013a merged: its registry mutations, legacy
migration, journal publish hooks and GHE per-account runtime build all consume 0013a's `AccountRouting` types
(`CompiledAccountRouting`, `AccountRuntime`, `AccountRuntimeTable`, `AccountRuntimeAccessor`) and the routed startup
and hosting wiring. 0013a needs none of 0013b, is mergeable alone, and leaves no dead code or temporary pin: 0004's
`gheDomain` refusals and 0003's `GHE accounts need Goal 0013` credential refusal stay exactly as they are until 0013b
replaces them. Case split (former 214 = 149 Codec + 65 Host, exact sums): 0013a 32 Codec + 34 Host = 66; 0013b
117 Codec + 31 Host = 148; total 149 Codec + 65 Host = 214 (the former 6 evidence cases become 3 per half:
thresholds equality, mutation-plan judgment, and provenance plus smoke-check assertion).

**Prerequisites, stated as they are today.**

- **0012 merged** (`28eb2963`, PR #22): admission queue, cooldown scopes, recovery policy, `UpstreamDispatcher`
  exchange loop, `RequestGuardChain` (rate limiter + manual gate), `FakeTimeProvider` seams, `trx-counts`,
  `self-test --json`, `evidence-guard` and the 0012 evidence layout this goal extends.
- **0003 merged** (PR #8): `GitHubTokenStore` (canonical Base64 `credentials.json`, owner-only atomic writes,
  `gheDomain` kept per account), `GitHubDeviceFlow`, `CopilotTokenExchange`, `GhcProxyImport`. 0013a uses the existing
  read/active origin only; credential mutations are 0013b.
- **0004 merged** (PR #9): `GhcpConfiguration` reader (`ConfigFileReader`, `GhcpConfigFile`,
  `GhcpConfigKeyRegistry`, `AccountRoutingSchema`, `AccountRoutingConfig`, `DnsHostname`, `M365Config`,
  `M365EndpointSchema`, `GhcpOptionsResolver`), `ModelCatalog`, operator routes, env proxy. 0004 explicitly deferred
  the `config.json` writer (`ConfigFileStore`) to 0013; it is 0013b (`goals/0004-config-catalog-operator-routes.md:46,422`).
- **0019 and 0019a merged** (PR #13 for 0019a): `M365BrokerCredential`, `M365Command`, `IM365TokenBroker` and the
  M365 config-validation rules. 0019b (the M365 route target) is **not** merged; 0013a does not use the M365 runtime
  and only reserves the `m365` target name.
- **Not merged and not prerequisites:** PR #34 (Goal 0009 implementation), PR #28 (Goal 0007b), and the
  0010a/0010b split of Goal 0010. 0013a touches no translator, corpus, Messages/Responses or Chat cell, and no
  suite, fixture or probe name of 0007a/0007c/0007d/0009/0010a/0010b. Its new classes use the distinct prefixes
  `AccountHostnameRouting`, `AccountRoutingRuntimeTable`, `AccountRoutingThresholds`,
  `AccountRoutingMutationPlan`, `AccountRoutingProvenance`, `AccountRoutingRoute`, `MultiAccountIsolation`; its
  evidence stem and probe root are `0013a-multi-account-routing`.
- **Base:** `main` `758f4a12` ("feat: Goal 0007d count tokens, tokenizer and Chat SSE field rule (#33)").
  Worktree `Q:/repos/ghcp-wt/g0013`, branch `feat/0013-multi-account-routing`, no stacking.

**Pinned reference.** ghc-proxy at `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` (clean checkout at
`Q:/.tools/temp/ghc-proxy-ee0b3d56`, verified 2026-12-26). Every rule, message and threshold below cites that
commit. (The config-writer path correction, `src/lib/config.ts:241-310` with the `m365` merge at `:289-295`, belongs
to 0013b.)

## Why

ghcp serves exactly one GitHub account per process and refuses a valid `accountRouting`
(`StartCommand.RefuseUnsupportedSettings`). ghc-proxy serves several GitHub accounts side by side on one listener,
selected deterministically by hostname (CONCEPTS.md "Hostname account selection"), and partitions tokens, catalog,
throttling, cooldowns, queue slots and queue state per target. Without this goal, a ghc-proxy profile with
`accountRouting` cannot be served multi-account by ghcp: `start` refuses it (0013a) and later goals cannot bind a
second account to a runtime. (The `gheDomain`, `ConfigFileStore`, journal, legacy migration and registry surfaces are
0013b.)

## Starting point (`main` `758f4a12`, verified 2026-12-26)

- `src/Ghcp/Features/` has no `AccountRouting/` folder. The `GhcpConfiguration` slice holds
  `AccountRoutingConfig`, `AccountRoutingSchema`, `DnsHostname`, `AccountRoutingName`, `M365Config`; no
  `ConfigFileStore` exists anywhere (0013b).
- Valid `accountRouting` is refused by `start` with `accountRouting needs Goal 0013`
  (`StartCommand.cs:449-453`); `auth` and `check-usage` ignore it (0004 contract).
- GHE refusals stay as 0004/0003 left them for this half: a non-empty `gheDomain` is refused by `start`, `auth` and
  `check-usage` with `config.json gheDomain needs Goal 0013` (`StartCommand.cs:454-457`, `AuthCommand.cs:137-141`,
  `CheckUsageCommand.cs:84-88`); a stored credential with `gheDomain` is refused with `GHE accounts need Goal 0013`
  (`StartCommand.cs:509-512`). `--ghe-domain`/`--ghe` does not exist on any command. 0013b replaces these refusals.
- Every upstream client and state holder is a process singleton built in `GhcpApplication.CreateAsync`
  (`GhcpApplication.cs:51-127`): one `CopilotBearerSource`/`IUpstreamBearerSource`, one `ModelCatalog`, one
  `UpstreamAdmissionQueue`, one `UpstreamDispatcher`, one `RequestGuardChain`. `GenerativePipelineRunner`,
  `ModelsListHandler`, `HealthHandler`, `TokenStatusHandler`, `UsageStatusHandler` and `MessagesCountTokensHandler`
  capture those singletons at construction. Per-target partitioning (CONCEPTS.md "Hostname account selection") does
  not exist.
- `IOwnerOnlyFileStore` (`Platform/IOwnerOnlyFileStore.cs`) offers `ReadAllBytesAsync` and replace-only
  `WriteAtomicallyAsync`; it has no create-if-absent operation and there is no `IProcessLiveness`. Both seams land
  with the transaction journal in 0013b, where production uses them; 0013a adds no Platform seam.
- `StartCommand.ResolveOriginAsync` reads one active credential and one process-wide `--github-token`/
  `GHCP_GITHUB_TOKEN` origin; `CopilotBearerSource` takes one process-wide `GitHubApiBaseUrl` and one
  `CopilotAccountType`; `GitHubDeviceFlowClient`/`CopilotTokenExchanger` take URLs from resolvers, so GHE URLs can be
  supplied per account once 0013b lands and 0013a's per-account runtime exposes the per-account base URL.
- The published smoke's `MockUpstream` (`MockUpstreamOptions`) has one accepted GitHub token and one Copilot bearer;
  `HostMockServer.StartAsync(acceptedGitHubToken:)` can force one token. It cannot serve two accounts with distinct
  catalog rows, tokens, scripts or cooldowns.
- Existing tests pinning this half's refusals and to be rewritten in the implementation PR (mutable contract pins,
  never re-pinned): `ConfigCommandTests.StartRefusesValidAccountRoutingUntilGoal0013`, and `GhcpCliTests` (two
  `accountRouting needs Goal 0013` cases). `ConfigCommandTests.AuthIgnoresValidAccountRouting` stays as is (auth keeps
  ignoring routing). The GHE refusal pins (`ConfigCommandTests.StartAndAuthRefuseANonEmptyGheDomain`,
  `ConfigCommandTests.AnEmptyGheDomainIsAccepted`, `CheckUsageCommandTests.AConfigGheDomainExitsOne`,
  `CheckUsageCommandTests.AStoredGheAccountExitsOne`, `TokenOriginTests.ActiveAccountWithGheDomainIsRefused`, and
  `Smoke.fs`'s `Goal 0004 config hard failures` `gheDomain needs Goal 0013` arm) stay green in 0013a and are rewritten
  by 0013b.

## Scope

### A. Shared types, slice partition and runtime wiring

- **Ownership stays exactly one type one home; never duplicate a type across slices.**
  - `GhcpConfiguration` (0004) keeps `ConfigFileReader`, `GhcpConfigFile`, `GhcpConfigKeyRegistry`,
    `AccountRoutingConfig`, `AccountRoutingSchema`, `AccountRoutingName`, `DnsHostname`, `M365Config`,
    `M365EndpointSchema`, `GhcpOptions*`. 0013a does not edit 0004's reader behavior.
    `AccountRoutingConfig.Hostnames` must enumerate in config-file order (the existing `Dictionary` insertion order is
    the implementation; if the receiver replaces it, the order contract is preserved).
  - `GitHubTokenStore` (0003) is used as is; 0013a adds no credential mutation.
  - New `AccountRouting` slice: compiled routing, hostname resolution, the request-scoped account runtime, the
    runtime table, the accessor and the hostname rejection (421) middleware/filter: `CompiledAccountRouting`,
    `AccountTargetKind`, `AccountRoutingCompiler`, `AccountRuntime`, `AccountRuntimeTable`,
    `AccountRuntimeAccessor`, and the selection/rejection middleware/filter (e.g.
    `AccountRoutingSelectionMiddleware`; names indicative, no `Service`/`Manager`/`Util` suffix). `AccountRuntime` is
    the `RouteTarget` of `slice-map.md:172`; it owns the per-target state listed in section C.
  - `Hosting` is the only place that knows all slices: it installs the hostname-selection middleware first in the
    pipeline, owns the process-wide `AccountRuntimeTable`, and composes `StartCommand`'s runtimes.
  - `StartCommand` gains the routed-mode selection and runtime composition in section B; `AuthCommand` and
    `CheckUsageCommand` keep their current behavior (ignore a valid `accountRouting`; GHE refusals unchanged);
    `GhcProxyImport` is unchanged.
  - `AccountRegistry`, `AccountManagementTransaction`, `ConfigFileStore`, `GitHubEnterpriseDomain` and the Platform
    seams are 0013b; 0013a creates none of them.
- **Slice-dependency rows to add** in `.harness/slice-dependencies.txt` and describe in `slice-map.md`:
  - `AccountRouting -> GhcpConfiguration` (normalized `AccountRoutingConfig`, `DnsHostname`)
  - `AccountRouting -> CopilotTokenExchange` (creates one `CopilotBearerSource` per target)
  - `AccountRouting -> ModelCatalog` (one catalog per target)
  - `AccountRouting -> UpstreamDispatch` (one dispatcher per target)
  - `AccountRouting -> UpstreamAdmission` (one admission queue per target)
  - `AccountRouting -> RequestGuard` (one rate limiter chain per target; the manual gate is process-wide)
  - `Any -> AccountRouting` already exists in the table; `Hosting` is outside the table. Do not add edges for
    `Kernel` types (`IUpstreamBearerSource`, `UpstreamBearer`, `ProxyError`, `ErrorDialect`) or for `Platform`
    interfaces. 0013b later adds `AccountRouting -> GitHubEnterpriseDomain` and the `AccountRegistry` rows.

### B. Hostname account selection and 421

- **`compileAccountRouting`** ports `src/lib/account-routing.ts:169-235` exactly, including messages:
  - Inputs: normalized `AccountRoutingConfig` and the GitHub credential account names.
  - Rejects the reserved target name as a GitHub account: `The target name "m365" is reserved for the Microsoft 365
    gateway and may not be used by a GitHub account.` (`:180-184`). `m365` is still a known target for the `kinds`
    map (`:187, :217-227`); 0013a refuses a compiled routing that contains an `m365` target at startup (section F
    `m365-routing-pending`).
  - Rejects a missing default account: `accountRouting selects missing default account "x".` (`:188-191`).
  - Rejects a hostname selecting a missing account: `accountRouting hostname "h" selects missing account "a".`
    (`:193-199`).
  - Requires exactly one dedicated hostname for every routed account (default plus every `hostnames` target):
    `accountRouting requires exactly one dedicated hostname for account "a".` (`:202-218`). Accounts present in
    credentials but not referenced by the routing table are accepted and not routed.
  - `kinds` maps each routed target to `m365` when its name is `m365`, else `github`.
- **`resolveAccountName(compiled, requestHostname)`** ports `src/lib/account-routing.ts:237-255`:
  1. `requestHostname` exactly equal to `127.0.0.1` (no port; the loopback literal check is before normalization)
     selects the default account (`:241-242`). IPv6 `[::1]` and `::1` are not aliases.
  2. Otherwise normalize with `DnsHostname` (trim, one trailing dot dropped, ASCII lowercasing, label rules,
     no IP literal, ASCII-only fallback from delta `routing-idna-ascii`; `src/lib/account-routing.ts:48-65`).
     An unparsable hostname selects nothing.
  3. A hostname equal to `baseHostname` selects the default account; otherwise the dedicated `hostnames` lookup
     selects its account, or nothing (`:252-255`).
  4. Changing the default account moves only the base hostname and `127.0.0.1` aliases; every dedicated hostname
     stays on its own account (CONCEPTS.md "Hostname account selection").
- **Selection runs before everything else.** In a routed process (`accountRouting` present), every request on every
  path and method — `/`, `/health`, `/models`, `/token`, `/usage`, all generative and resource routes, `/dashboard*`,
  unknown paths and wrong methods — first resolves the hostname. The middleware/filter must run before the existing
  non-canonical-path 404/405 interceptor, the loopback-peer guards, dashboard guards, request-body read, request
  guard, auth and any upstream dispatch. This mirrors `accountRoutingWrapper` wrapping the whole app
  (`src/server.ts:30-41,243`). In a legacy process without routing, every hostname selects the one legacy runtime; no
  421 is emitted.
- **421 response.** Unknown or invalid hostname:
  - Status `421`.
  - Body `{"error":{"message":"No account is configured for hostname \"<hostname>\".","type":"invalid_request_error"}}`,
    or on the Messages family `{"type":"error","error":{"message":...,"type":"invalid_request_error"}}`.
    The Messages family is exactly normalized path `/v1/messages` or `/v1/messages/count_tokens`, where
    normalization drops one trailing slash (`src/lib/error-dialect.ts:12-31`). Every other path, including `/`,
    `/v1/messages//` and unknown paths, gets the OpenAI envelope.
  - `<hostname>` is the request authority host serialized as WHATWG `URL.hostname` (`src/server.ts:34-35`):
    the port is dropped, ASCII letters are lowercased, one trailing dot is preserved, and an IPv6 literal keeps
    its brackets (`[::1]`). The JSON string is quoted/escaped as JSON (`JSON.stringify`).
  - No `Retry-After`, no diagnostic headers, no upstream call, no guard slot spent, no prompt. Response headers are
    only the JSON content type (`Response.json` in `pathRefusalResponse`), not dashboard headers.
  - Precedence: dedicated hostnames are unique and never equal to the base; `127.0.0.1` is never a valid DNS
    hostname, so the alias cannot collide.
- **Forwarded host headers are ignored.** Only the request's `Host` authority participates. `X-Forwarded-Host`,
  `Forwarded`, `X-Original-Host`, `X-Host` and any other header never change selection or the 421 message.
  ASP.NET `ForwardedHeaders` middleware stays absent. This also defeats DNS rebinding: a request to a loopback
  socket with an unknown `Host` is 421 before work.
- **Request-lifetime binding.** The selected runtime is captured once at middleware entry and bound to the request
  (ambient accessor + `HttpContext` feature); no downstream code re-resolves the hostname. The 421 path never
  enters a runtime scope. Any later routing-table update applies to new requests only. This is CONCEPTS.md
  "Selection is fixed for the request lifetime" and `runWithAccountRuntime` (`src/server.ts:32-39`).
- **Startup routing selection** mirrors `src/start.ts:230-252` for explicit `accountRouting` (0013a has no
  `--upstream m365` flag (0019b), no `--ghe-domain`/`--ghe` flag (0013b) and no legacy migration (0013b)):
  1. `config.accountRouting` present: routed mode (§ `setupRoutedAccounts`, `src/start.ts:437-500`). A
     `--github-token` or `GHCP_GITHUB_TOKEN` flag/env fails startup before any runtime work:
     - `--github-token`: `--github-token cannot be used with accountRouting because it is not bound to a named account.`
       (exact, `src/start.ts:442-444`). Exit 1.
     - `GHCP_GITHUB_TOKEN` (ghcp-only origin): the same sentence with `GHCP_GITHUB_TOKEN` in place of
       `--github-token`; exit 1. It is not bound to a named account either.
     Then read `credentials.json`; compile with the stored account names; if any GitHub target is routed and
     `credentials.json` is absent, exit 1 with `accountRouting requires credentials.json with every referenced
     named account.` (`src/start.ts:464-466`). A compiled `m365` target is refused before any runtime is created with
     `accountRouting target "m365" is not available until Goal 0019b.` (exit 1). GHE `gheDomain` remains refused by
     0004/0003 in this half (`config.json gheDomain needs Goal 0013`; `GHE accounts need Goal 0013`). Build one
     runtime per routed GitHub target from its credential (per-account token; no GHE URL derivation yet), apply
     `-a`/`--account-type` to every runtime, initialize every runtime (token exchange + catalog load; section C).
     Any failure stops refresh loops, disposes runtimes and exits 1 (`src/start.ts:503-530`).
  2. No `accountRouting`: legacy single-account mode unchanged from today (one active credential origin; a
     process-wide `--github-token`/`GHCP_GITHUB_TOKEN` origin; every hostname selects the one legacy runtime; no 421;
     no file write; banner unchanged; GHE refusals unchanged). Legacy migration is 0013b.
  3. `auth` and `check-usage` keep ignoring a valid `accountRouting` (0004 contract; `src/auth.ts:30-45`,
     `src/check-usage.ts:20-32`); their GHE refusals are unchanged in 0013a.
- Startup banner: when routing is enabled, the banner's `Local Proxy` URL uses the compiled routing `baseHostname`
  with the bound port (ghc-proxy `serverHostname = getRoutingSummary().baseHostname`, `src/start.ts:261-264`);
  the listener still binds `--host`/127.0.0.1. The banner `Account` field shows the default account name (or the
  origin login in legacy mode). Existing banner pins that expect `127.0.0.1` in a routed startup are updated with the
  behavior. (The migrated single-account banner URL `http://localhost:<port>` is 0013b.)

### C. Per-account isolation and the runtime table

- **One `AccountRuntime` per route target.** For each compiled target 0013a creates an isolated runtime that owns:
  - `Name`, `TargetKind` (`Github`; `M365` is reserved for 0019b and never instantiated in 0013a), optional
    dedicated hostname, and whether it is the default;
  - its own `CopilotBearerSource` (exposed as `IUpstreamBearerSource`) holding that account's GitHub token, Copilot
    token lease, expiry, scheduled refresh loop, on-demand single flight and `ApiBase`, built with that account's
    GitHub API base URL (the resolved public default or ghcp process-wide base-URL override; 0013b adds per-account
    `gheDomain` URLs and individual->enterprise promotion) and the resolved `-a`/`--account-type`. A 401 refresh or
    scheduled refresh on one runtime must never read, replace, or schedule another runtime's token;
  - its own `ModelCatalog` (index, lazy single flight, loaded state) built with that runtime's dispatcher and
    bearer source;
  - its own `UpstreamAdmissionQueue` (active slots, waiters, account and model cooldowns) constructed with the
    resolved queue options (`upstreamQueueConcurrency`, depth 1000, injection of the shared `TimeProvider` and
    optional test observer; 0012's queue semantics unchanged);
  - its own `UpstreamDispatcher` bound to that queue (policy/timeouts are clones of the resolved options; no shared
    mutable state);
  - its own `RequestGuardChain` with a per-target `RequestRateLimiter` (state and FIFO waiters); the
    `ManualApprovalGate` and `IApprovalConsole` are process-wide and shared so prompts stay globally FIFO
    (`src/guard/approval.ts` has no per-account state; ghc-proxy's `rateLimiter` is per runtime via
    `src/state/account-runtime.ts:45-53,75-90`);
  - the per-target `ModelResolver` and `GenerativePipelineRunner` (or a runner/accessor that obtains exactly these
    per-runtime components at request start);
  - a slot for local Responses emulator state (0015; no local state exists in 0013a).
  - **Not per target (process-wide, stateless or config-only):** `IHttpClientFactory`, `TimeProvider`, editor
    version, resolved `GhcpOptions` and queue/recovery limits, `OverloadFallbackMap`, `ManualApprovalGate`,
    `IApprovalConsole`, static codecs/adapters, and the HTTP endpoint table.
- **Partitioning is asserted, not assumed** (section Done when): two mock accounts must show distinct Copilot
  tokens on the wire, distinct catalogs and model resolution, distinct account-cooldown state, distinct queue
  slots (concurrency 1 and a held stream on A leaves B's slot free), distinct rate-limit slots, distinct 401
  refresh state, and per-runtime admission observers/snapshots. `GET /health` (`copilotToken`, `modelsLoaded`),
  `GET /token`, `GET /usage` and `GET /models` all read the selected runtime's bearer/catalog/usage client.
- **No process singleton may hold per-account mutable state.** `CopilotBearerSource`, `ModelCatalog`,
  `UpstreamAdmissionQueue`, `UpstreamDispatcher`, `RequestGuardChain`/`RequestRateLimiter`, `ModelResolver`,
  `GenerativePipelineRunner` and the handlers must resolve the current runtime's instance per request through
  `AccountRuntimeAccessor` (or receive a per-request service built from it). A handler captures the runtime at
  entry; retries, overload fallback and body streaming stay on the same runtime and never re-resolve.
- **Runtime table.** `AccountRuntimeTable` holds the immutable current table: compiled routing, default runtime,
  runtimes by name, and the routing-enabled flag. `configure(routing, runtimes)` validates exactly ghc-proxy's
  `configureAccountRuntimes` (`src/state/account-runtime.ts:92-127`):
  - empty runtimes: `At least one account runtime is required.`;
  - missing default runtime: `No runtime exists for default account "x".`;
  - missing hostname runtime: `No runtime exists for account "x".`;
  - then publishes atomically (new requests use the new table; in-flight requests keep their captured runtime).
  `disableRouting()` returns to the single legacy runtime (`src/state/account-runtime.ts:153-158`). Unchanged
  runtimes keep their object identity across a table swap; removed runtimes stay alive for in-flight requests and
  their scheduled refresh is stopped when they leave the table (0013b's registry does this after the journal commit;
  0013a's table-swap tests assert the behavior directly).
- **Startup initialization.** `start` resolves the editor version once per process, then for each routed GitHub
  target builds its runtime and runs one token exchange plus one catalog load inside that runtime's context
  (`src/start.ts:484-520`). Startup fails (exit 1) if any GitHub runtime fails to initialize; all runtimes'
  refresh loops are stopped and bearer sources disposed before exit (`src/start.ts:503-530`). Routed accounts
  never print tokens even with `--show-token` (`serverAuthDefaults.showToken = false`, `src/start.ts:544-553`);
  legacy mode keeps 0003's `--show-token` behavior. `-a`/`--account-type` is applied to every runtime (0013b adds
  GHE promotion to `enterprise` when that account has a `gheDomain`).

### D. `m365` target reservation (pending 0019b)

- 0013a refuses a compiled routing that contains the reserved `m365` target at startup with
  `accountRouting target "m365" is not available until Goal 0019b.` (exit 1) before any runtime is created.
  ghc-proxy registers the M365 gateway as a route target; the refusal is a pending-feature delta
  (`m365-routing-pending`, removed by 0019b). A `m365` credential account name is already rejected
  (`GitHubAccountName`), and a config `m365` object stays validated/kept for 0019b.

### E. Deferred to 0013b (not in this goal)

- `ConfigFileStore` writer and its open items `config-write-lexemes` / `config-m365-merge`; account management
  transaction/journal; `AccountRegistry` mutations; legacy single-account migration; GHE Cloud
  (`GitHubEnterpriseDomain`, `--ghe-domain`/`--ghe`, `gheDomain` acceptance/refusal removal); `import-ghc-proxy`
  schema-compatibility regression; Platform seams `IProcessLiveness` and
  `IOwnerOnlyFileStore.TryWriteAtomicallyIfAbsentAsync` (production first uses them in the 0013b journal).

## Done when

**Shared clauses.**

> **Counts (R-COUNTS).** Counts come from TRX, never from console text.
> - One new `ci.yml` tier-1 step, after the 0007d step:
>   `dotnet fsi build.fsx trx-counts --capture --trx artifacts/counts/0013a --thresholds
>   docs/evidence/0013a-multi-account-routing/count-thresholds.json`.
>   The directory is per goal because `--capture` deletes and rewrites `<dir>/<project>/<rid>/`; the
>   `filtered-counts-*` upload takes all of `artifacts/counts/`. The step carries `GHCP_CI_CODE_COMMIT` like its
>   neighbours.
> - `--capture` runs every threshold filter itself with `/*/*/<class>*/*` and fails on: a missing TRX; a missing
>   `Counters` element; a non-integer attribute; `@failed` > 0; `ResultSummary/@outcome` not `Completed`;
>   `@executed` != `@passed`; `@passed` below the threshold; a filter that matches no test (TUnit exit code 8 and
>   `Total = 0`); an executed test class outside the requested filter. It writes `<class>.trx` and `ci-run.json`
>   per project and RID.
> - The step must exit 0 on **every tier-1 RID the `ci.yml` matrix runs on the head**: win-x64 and linux-x64 while
>   the macOS pause of PR #25 holds, and osx-arm64 once that leg is restored. There is no cross-RID `--out`
>   receipt.
> - Local iteration for one class reads `TestRun/ResultSummary/Counters/@passed` (and `@total`) from the TRX
>   written by `dotnet test tests/<Project>/<Project>.csproj -c Release -- --treenode-filter "/*/*/<Class>*/*"
>   --report-trx --report-trx-filename <Class>.trx --results-directory artifacts/counts/0013a/local`, parsed with
>   `XDocument` (namespace `http://microsoft.com/schemas/VisualStudio/TeamTest/2010`); the console is never
>   parsed.
> - **Thresholds are contract literals.** `probes/parse-count-thresholds.ts` (this goal's own probe root) parses
>   the one table under "Done when" whose header row is `Class | Project | Threshold | Composition`, fails unless
>   exactly one matches and the table is non-empty, and writes `probes/count-thresholds.oracle.json` as
>   `[{class, project, threshold}]`, listed in its manifest. `AccountRoutingThresholdsTests` (CodecTests, STJ, its
>   own `EvidenceRoot`) asserts that the committed
>   `docs/evidence/0013a-multi-account-routing/count-thresholds.json` — the file the CI step reads — equals that
>   oracle entry for entry, so a lowered threshold in the committed file fails that test rather than being
>   recorded as a mutation.
> - Every threshold equals the number of cases its row enumerates. Every suite is a new class with a unique name;
>   no class, fixture root or probe path collides with 0007a/0007c/0007d/0009/0010a/0010b (or an earlier goal) or
>   0013b: the pre-existing 0004 class `AccountRoutingTests` is left untouched and no new class starts with its exact
>   name plus extra characters (the filter's `classPattern` appends `*`). The new `AccountRouting*` classes
>   (`AccountRoutingRuntimeTableTests`, `AccountRoutingThresholdsTests`, `AccountRoutingMutationPlanTests`,
>   `AccountRoutingProvenanceTests`) are mutually distinct and no row's `Class` is a strict prefix of another row's
>   `Class`; `AccountHostnameRoutingTests`, `AccountRoutingRouteTests` and `MultiAccountIsolationTests` are distinct
>   too and collide with neither 0013b's classes nor another goal's.
>
> **Self-test results (R-SELFTEST).** For each named case `N`,
> `dotnet fsi build.fsx self-test --filter N --json <path>` exits 0 and the JSON parses (STJ) to
> `{schema:1, cases:[…]}` with exactly one case named `N` and `passed = true`. A filter matching zero cases exits
> 1 and writes `cases: []` (proved by `cli.zero-match-filter`). Console text is never parsed, and no
> `selftest-expected.json` is added for this goal. No new harness self-test case is added: 0013a adds no harness
> rule, and every listed case already carries its plant (below); the new CI step and the new test/harness data are
> covered by existing `workflow-guard`/`naming-guard`/`slice-deps-guard`/`evidence-guard` cases.
>
> **Behavior must-fail.** Against `main` `758f4a12`, as commands whose judgement is a TRX, a smoke JSON artifact
> or a self-test artifact read with `XDocument`/STJ — never a guard's findings-only console text, and never a
> docs-only change (every command compiles or runs product code):
> - `dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -c Release -- --treenode-filter
>   "/*/*/AccountHostnameRouting*/*" --report-trx --report-trx-filename base-routing.trx --results-directory
>   artifacts/0013a/base` exits 8 on `758f4a12` (verified 2026-12-26: `Zero tests ran`, TRX `Counters/@total = 0`
>   or no TRX); the same command on the head exits 0 with `@passed = 23`. `"/*/*/AccountRoutingRuntimeTable*/*"`
>   likewise exits 8 there and reaches 6 on the head; `"/*/*/AccountRoutingThresholds*/*"` reaches 1;
>   `"/*/*/AccountRoutingMutationPlan*/*"` reaches 1; `"/*/*/AccountRoutingProvenance*/*"` reaches 1.
> - `dotnet test tests/Ghcp.HostTests/Ghcp.HostTests.csproj -c Release -- --treenode-filter
>   "/*/*/AccountRoutingRoute*/*" --report-trx --report-trx-filename base-route.trx --results-directory
>   artifacts/0013a/base` exits 8 on `758f4a12` (`@total = 0`); the same command on the head exits 0 with
>   `@passed = 20`. `"/*/*/MultiAccountIsolation*/*"` likewise reaches 14 on the head.
> - **JSON artifact red:** `dotnet fsi build.fsx smoke --json artifacts/0013a/base/smoke.json` on `758f4a12`
>   produces `{schema_version:1, rid, ok, checks:[{name,status,detail}]}` with **no** check named
>   `Goal 0013a hostname routing and 421` or `Goal 0013a routing rejects process-wide credential overrides`; the
>   read assertion (STJ over `checks[]`, both present with `status == "pass"`) is red on the base artifact and
>   green on the head artifact. The producer command itself exits 0 on the base because the old smoke checks still
>   pass; the red judgement is the required check-name/status assertion over `artifacts/0013a/base/smoke.json`.
>   This is deliberately not a guard `--json` (which would print only unallowed findings and could look green on
>   the base).
> - The new self-test list cases (`evidence-guard.pass`, `evidence-guard.goal-status`, `trx-counts.provenance`,
>   `trx-counts.incomplete`, `trx-counts.zero-match`, `trx-counts.class-scope`, `trx-counts.threshold-shape`,
>   `cli.zero-match-filter`) pass on both base and head as harness invariants; they are not used as base-red
>   proofs. The red commands above are the behavioural must-fails.

1. **Gate and CI.**
   - `dotnet fsi build.fsx gate --json` exits 0 and every check in its JSON has `status` `pass`; `guards` includes
     `evidence-guard`, `loc-guard`, `naming-guard`, `slice-deps-guard`, `platform-guard`,
     `deprecated-field-guard`, `workflow-guard` and `source-literal-guard`; zero IL2xxx/IL3xxx warnings;
     hand-written files stay <= 1,000 lines and `.harness/loc-ratchet.txt` gains no path and no file grows past
     800. `test --aot` JIT and AOT CodecTests counts are equal on every tier-1 RID the matrix runs.
   - Every job `ci.yml` defines on the final head is `conclusion` `success`: `guards`, `tier1` win-x64 and
     linux-x64 (`gate --group build`, `scan-host`, `publish`, `dependency-guard --binaries`,
     `gate --group tests --no-publish`, the 0007a/0012/0007c/0007d/0013a capture steps, the two `self-test
     --filter` steps, `bench micro --job dry`, smoke), and `egress-deny`. `tier2` runs with
     `continue-on-error: true` and is not a pass condition. osx-arm64 joins the clause if that leg is back on
     `main` at merge time. Read with `gh run view <id> --json jobs,conclusion` and record; egress violations 0.
   - `gate --json` reports 0 failures for every existing guard; no new guard implementation; no new NuGet package
     (so `HarnessBaselineTests.AddedPackagesAreAllowedAndDocumented` short-circuits; no `allowed-packages.json`).
     `EvidenceResults.mutationPathAllowed` admits only `src/`, `tools/`, `tests/`, `.harness/`, `bench/`, so every
     mutation row targets one of those. Frozen evidence and constants are not edited: `docs/evidence/v1-manifest.json`,
     other goals' evidence trees, other goals' `count-thresholds.json`, `docs/evidence/0002e-*`/`.harness`
     fixed constants, and `.harness/evidence-frozen.txt` (this goal's stem is appended only by the merging PR).
     Harness data edits limited to `.harness/slice-dependencies.txt` (new rows of section A) and test-side
     `HostTestTimeoutPolicyTests`/`CodecTestTimeoutPolicyTests` `typeof` lists for the new test classes; no
     `TrxCounters.fs`/`EvidenceGuard.fs`/`CaseResults.fs` logic change.
2. **R-SELFTEST cases at `pass`** (the literal list; every name exists and is emitted by `self-test --filter N
   --json <path>`; each entry names its plant):
   - `evidence-guard.pass` — `evidence-guard` over the canonical pass fixtures; plant: the existing
     `evidence-guard.fail-*` fixtures (`fail-log-missing-green`, `fail-not-run-cites-log`,
     `fail-noncanonical-*`, `fail-format-*`, `fail-single-change-same`), so removing any `MUT.*` check turns a fail
     fixture green or a pass fixture red.
   - `evidence-guard.goal-status` — goal status/lifecycle read (Ready + non-Done cell today; Done + frozen stem at
     merge); plant: `fail-lifecycle-merged-not-done`, `fail-lifecycle-done-note`,
     `fail-lifecycle-0001-missing`.
   - `trx-counts.provenance` — TRX digests, CI origin/run/attempt/job/RID and substituted-report rejection; plant:
     `TrxCounters.proofs` `sidecarProofs` (mixed attempt, wrong job, wrong RID, duplicate digest, substituted
     bytes).
   - `trx-counts.incomplete`, `trx-counts.zero-match`, `trx-counts.class-scope`, `trx-counts.threshold-shape` —
     the completion/zero-match/class-scope/threshold-shape plants inside `TrxCounters.proofs` (incomplete
     counters, zero total, `OtherTests` class, duplicate and zero threshold rows); `trx-counts.failed`,
     `trx-counts.below-threshold` and `trx-counts.project-scope` are the other plants of the same proof block that
     kill a threshold lowering or a failed-test acceptance.
   - `cli.zero-match-filter` — zero-match `self-test`/`test`/`bench`/`test --aot` exit classification; plant:
     the `SelfTestCli.zeroMatch` subprocess cases (a stale bench report and an unmatched filter must still fail).
   The list is exactly these eight; `cli.zero-match-filter` is the product-process case run by the existing tier1
   `self-test --filter cli.zero-match-filter` step and by `self-test --filter N --json`; it is not in the guards
   `selftest.json` (the guards run filters product-process cases out).
3. **Filtered counts (R-COUNTS; each threshold equals the number of cases its row lists)** — the table
   `probes/parse-count-thresholds.ts` parses (0013a total: Codec 32, Host 34):

   | Class | Project | Threshold | Composition |
   |---|---|---|---|
   | `AccountHostnameRoutingTests` | `Ghcp.CodecTests` | 23 | 8 compile cases (`CompileNormalizesAndMarksOnlyGithubTargets`, `CompileRejectsReservedM365AccountName`, `CompileRejectsMissingDefaultAccount`, `CompileRejectsHostnameForMissingAccount`, `CompileRequiresOneDedicatedHostnameForDefaultAccount`, `CompileRejectsTwoHostnamesForOneAccount`, `CompileAcceptsUnreferencedCredentialAccounts`, `CompileMarksReservedM365TargetKind`) + 15 `ResolveMatchesRoutingOracle` rows from `Fixtures/AccountRouting/selection-oracle.json` (base, 127.0.0.1, dedicated, uppercase dedicated, trailing-dot dedicated, uppercase/trailing-dot base, localhost under non-localhost base, unknown, IPv4, IPv6, bad-label, ends-in-number, bücher.localhost delta, %41.localhost delta, empty) |
   | `AccountRoutingRuntimeTableTests` | `Ghcp.CodecTests` | 6 | configure empty, missing default runtime, missing hostname runtime, publish new default/hostname, disable returns legacy default, replacement reuses unchanged runtime identity |
   | `AccountRoutingThresholdsTests` | `Ghcp.CodecTests` | 1 | committed `docs/evidence/0013a-multi-account-routing/count-thresholds.json` equals parsed `count-thresholds.oracle.json` entry for entry |
   | `AccountRoutingMutationPlanTests` | `Ghcp.CodecTests` | 1 | every planned mutation id unique, `caught`, red+green logs exist (early return only while `mutation-plan.json` is absent) |
   | `AccountRoutingProvenanceTests` | `Ghcp.CodecTests` | 1 | routing fixture tree (`Fixtures/AccountRouting`) claimed exactly once with matching sha256; probe manifests list goal+evidence inputs, pinned commit/clean; generator closure reaches pinned ghc-proxy src and parser declares mdast/GFM inputs; the two 0013a smoke check names are `pass` in `artifacts/smoke.json`/`GHCP_SMOKE_RESULTS` (early return only while that artifact is absent) |
   | `AccountRoutingRouteTests` | `Ghcp.HostTests` | 20 | loopback alias default; base hostname default; dedicated hostname selects account; unknown hostname 421 OpenAI; unknown on `/v1/messages` Anthropic; unknown on `/v1/messages/count_tokens` Anthropic; trailing-slash Messages path Anthropic; unknown host on unknown path is 421 not 404; unknown host on health/models/token/usage all 421; forwarded host ignored for selection and rejection; Host case/trailing-dot/port normalized; default change moves base+loopback not dedicated; legacy no-routing accepts any hostname; rejection no Retry-After and zero upstream; IPv6 loopback not aliased 421; rejection message quotes hostname as JSON string; explicit routing requires credentials for referenced accounts; explicit routing refuses m365 target until 0019b; routing+github-token flag ghc-proxy message; routing+github-token env message |
   | `MultiAccountIsolationTests` | `Ghcp.HostTests` | 14 | each account exchanges+sends its own tokens; each account loads/serves its own catalog; model resolution follows selected catalog; account cooldown does not block the other; queue slots partitioned; rate limit partitioned; 401 refresh only selected account; startup initializes each token+catalog once; selection fixed for in-flight request across default change; health reflects selected token+catalog; token endpoint returns selected Copilot token; runtime table swap keeps in-flight on captured runtime without serving new requests; admission observers/snapshots per account; manual approval gate shared globally across runtimes |

   **AOT parity.** The CodecTests `@total` and `@passed` from the JIT TRX equal those from the TRX the AOT
   executable writes under `test --aot`, on every tier-1 RID the matrix runs. All suites above are
   platform-neutral (no Windows-only cases); every Codec suite is CodecTests and both route/isolation suites are
   HostTests. Codec total 32; Host total 34.
4. **Behavior checks behind the counts.**
   - Every routing selection row asserts the exact compiled `defaultAccount`/`account` identity; the delta rows
     assert `null` for the ASCII fallback while the fixture keeps `"delta": "routing-idna-ascii"`, and every
     other row equals ghc-proxy's result from the pinned probe.
   - 421 route tests assert status, exact body JSON (envelope and message), absence of `Retry-After`, zero mock
     upstream requests, no guard/approval prompt and the read-body-before-421 ordering (a body stream that would
     fail if read must not be read). Forwarded-host tests send both `Host` and `X-Forwarded-Host` (both
     directions). Anthropic envelope rows cover exact `/v1/messages`, `/v1/messages/`, `/v1/messages/count_tokens`;
     OpenAI covers `/`, `/v1/messages//`, unknown path and `/health` etc. The startup route tests assert the
     missing-`credentials.json` message, the `m365` pending-0019b refusal before any runtime work, and the
     `--github-token`/`GHCP_GITHUB_TOKEN` rejection messages and exit 1.
   - Per-account isolation asserts wire details: each account's Copilot bearer appears only on that account's
     upstream requests; mock token exchange counts per GitHub token; catalog body differs per `/models`; A's 429
     with `Retry-After` yields A's local 429 while B succeeds immediately; with `upstreamQueueConcurrency=1` and A's
     stream held, B completes and A's second request stays queued until release; per-account rate limiting with
     `--rate-limit`; A's 401 refreshes only A and B's bearer stays; a runtime-table swap keeps an in-flight A
     request on A's token while new requests use B; per-account admission observer logs are disjoint; the manual
     approval gate is shared across accounts (one global FIFO queue).
   - `ConfigFileStore`, transaction/journal, migration, registry-mutation and GHE tests belong to 0013b.
5. **Test quality (binding).** One mutation id per right-hand-column entry below, 10 in total, all `caught`
   (no `not run` row: every target is under `src/`/`tests/`, the only roots `EvidenceResults.mutationPathAllowed`
   admits). Ids are `r01`-`r05`, `i01`-`i05`.

   | Area | Proof tests (inputs) | Mutation each must catch |
   |---|---|---|
   | Selection and 421 | `AccountHostnameRoutingTests` oracle + compile cases; `AccountRoutingRouteTests` 421/dialect/forwarded/default-change cases | **r01** drop the `127.0.0.1` default alias in `resolveAccountName`; **r02** skip `DnsHostname` normalization in selection (lowercase/trailing-dot rows); **r03** return 404 instead of 421 in the rejection response; **r04** always emit the OpenAI envelope (no Anthropic path branch); **r05** use `X-Forwarded-Host` ahead of `Host` in the selection middleware |
   | Per-account isolation | `MultiAccountIsolationTests` token/catalog/cooldown/queue/rate-limit/refresh/in-flight selections; `AccountRoutingRuntimeTableTests` | **i01** share one `CopilotBearerSource` across runtimes in the runtime table; **i02** share one `ModelCatalog` across runtimes; **i03** share one `UpstreamAdmissionQueue` across runtimes; **i04** share one `RequestRateLimiter` across runtime guard chains; **i05** make `AccountRuntimeAccessor.Current` return the default runtime instead of the request-scoped one |

   **How the table is judged.** `probes/parse-mutation-plan.ts` parses this table and the evidence mutation table
   with mdast + GFM and writes `probes/mutation-plan.json` as `[{area, entry, id, result}]`; `result` is derived
   from the evidence row (`red` plus both logs => `caught`; `not run` only with a stated reason), never copied from
   a hardcoded value. `AccountRoutingMutationPlanTests` (STJ, its own `EvidenceRoot`) asserts every entry has an
   id, ids are unique, every result is `caught`, and both logs exist; it returns early only while the plan file is
   absent (non-final commits). Mutate the copy production executes (slice source files, `AccountRouting`
   middleware/table/compiler/accessor, `StartCommand` routed startup), never tests or fixtures. `not run` may not
   exceed 10% of the table.
6. **Evidence (0002c/0002e layout).** `docs/evidence/0013a-multi-account-routing.md` plus its directory
   `docs/evidence/0013a-multi-account-routing/`; `evidence-guard` passes over it. No `evidence-clauses` receipt is
   used by this goal, and no other goal's evidence tree is edited.
   - Mutations, one id per test-quality mutation: `<id>.json`
     (`{schema:2, commit, command, mutation:{path,line,old,new}, restored:{path,line}}`) and
     `<id>.{red,green}.trx` logs; recorded only on committed SHAs that are ancestors of `HEAD`
     (`git merge-base --is-ancestor`, exit code only), one mutation per run, the mutated line restored before the
     green run. The `Mutation` cell carries the exact `<path>:<line>` code span; the `Test` cell is the TRX class
     and display name. The evidence table is under `## Mutation proofs` with
     `| Id | Mutation | Test | Red log | Green log | Result |`; each result is `red` (the guard maps it to
     `caught` in the plan).
   - Judging artifacts: `gate.json`, `smoke.json` with the two 0013a checks, `count-thresholds.json` with its
     probe oracle, `filtered-counts-*` contents under `artifacts/counts/0013a/<project>/<rid>/`, the base-red
     outputs under `artifacts/0013a/base/` (TRX for the exit-8 commands and `smoke.json`), `mutations/`, and
     `probes/` with its manifests and extracted JSON. The base-red smoke artifact is cited with the check-name
     assertion; the base TRX commands record exit 8 / `@total = 0`.
   - Design edits of the implementation PR are committed before the evidence-only commits; no pass condition is
     satisfied by a docs-only commit.
   - **Merge.** Squash title `feat: Goal 0013a Multi-account hostname routing and per-target isolation (#N)`;
     `Done` becomes the first word of `Status:` and of the `docs/design.md` goal-table cell for 0013a;
     `0013a-multi-account-routing` is appended to `.harness/evidence-frozen.txt`.
7. **Constraints that must hold.** Legacy single-account behavior without `accountRouting` stays byte-identical
   (same origin precedence, banner, routes, smoke checks, 0001-0019a behavior); every existing smoke/unit/fixture
   result stays green or is updated only where this goal replaces a 0013a refusal pin (listed in Starting point).
   GHE refusals (`config.json gheDomain needs Goal 0013`, `GHE accounts need Goal 0013`) stay unchanged until 0013b.
   No second account-name/hostname normalizer; no second config reader/writer; no new HTTP routes; no
   `OperatingSystem.Is*` outside `Platform/`; no new package; no changes to `UpstreamAdmissionQueue`,
   `UpstreamDispatcher` recovery semantics, `RequestGuardChain` semantics or any translator/wire adapter beyond
   constructor/runtime access (0012's observers and schedules stay unchanged).
8. **Failure control.**
   - Stop and report before code if: the pinned ghc-proxy checkout cannot be pinned clean at `ee0b3d56`; a probe
     table cannot be regenerated; or the runtime isolation refactor would require changing 0012's
     admission/recovery behavior (it must only select the per-account queue/dispatcher).
   - Oracle/probe disagreement: the pinned oracle wins; where ghcp's recorded delta applies
     (`routing-idna-ascii`, `m365-routing-pending`), the delta row and test carry it; never loosen an assertion to
     fit.
   - Never leave loopback; no live probe; never log tokens, secrets or prompts.
   - Rows are never thinned to fit the window. If the run overruns, stop and report what is done and what is left.
9. **Size.** Estimate 8.0 h (<= 12 h rule, aim ~8 h). Components:

   | Work | Hours |
   |---|---|
   | A. `AccountRouting` compile/resolve, runtime table/accessor, startup selection (explicit routing, override rejections, m365 refusal), 421 middleware/dialects + 23+6 Codec + 20 Host route cases | 3.25 |
   | B. Per-account runtime partitioning (bearer, catalog, queue, dispatcher, rate limiter, handlers/runners through the accessor) + 14 Host isolation cases | 3.0 |
   | C. Probes/oracle generator/fixtures (`AccountRouting`), 3 evidence tests, count thresholds, multi-account mock extension | 0.5 |
   | D. Smoke checks, `ci.yml` step, timeout-policy/test list edits, design docs, gate/AOT, evidence assembly | 0.5 |
   | E. 10 mutation ids (`r01`-`r05`, `i01`-`i05`) with red/green TRX logs | 0.75 |
   | **Total** | **8.0** |

## Out of scope

- `ConfigFileStore`, account management transaction/journal, `AccountRegistry`, legacy single-account migration and
  GHE Cloud (0013b). 0013a leaves 0004's `gheDomain` refusals and 0003's credential `gheDomain` refusal unchanged;
  it lands no config/credential write, no journal and no migration.
- Dashboard account UI (0018) and the dashboard account HTTP API (0016); the device-auth add-account session
  orchestration (ghc-proxy `AccountManager.beginAddAccount`/`completeAuthenticationSession`).
- M365 goals 0019/0019a/0019b, `--upstream m365`, `--msc-auth-account`, `m365.*` binding, the M365 target runtime
  and its dashboard API; multi-account routing of the M365 target (0019b). 0013a only reserves the `m365` name and
  refuses a routing that selects it.
- Responses emulator local state (0015); per-account `RequestActivity`/dashboard projections (0016).
- Benchmark work (`bench macro`/`compare`/`report`, thresholds, 0022-0024); 0007b corpus and corpus guard; 0009/
  0010a/0010b translation cells.
- Changing 0012's admission/recovery/guard semantics, 0005/0006/0008 shaping, `ErrorDialect` (421 reuses its
  path rule), or the error dialect envelopes for existing routes.
- Any CLI subcommand or new flag in this half (`--ghe-domain`/`--ghe` are 0013b); `debug`/`selfcheck` (0021);
  release/distribution (0021); container image `GH_TOKEN`/entrypoint (P2).

## Design-doc edits the implementation PR makes (same PR)

This activation PR changes the goal files, design references and other goal prerequisites only; `docs/design.md`'s
goal-table cell for 0013a stays `Provisional` until merge so the lifecycle check sees a non-`Done` file and a
non-`Done` cell.

- **security.md**: token origins (per-account credential origin in routed mode; `GHCP_GITHUB_TOKEN` and
  `--github-token` rejected when `accountRouting` is configured; legacy precedence unchanged); hostname routing
  rejects unknown `Host` values with 421 before any route/guard/body read and ignores forwarded-host headers;
  routed accounts keep `--show-token` off. (Journal and GHE security edits are 0013b.)
- **parity-matrix.md**: rows 35 (unknown hostname 421) and 118 (hostname account selection,
  default/`127.0.0.1`/dedicated `*.localhost`) cite 0013a; status-code table gains a 421 row with both dialect
  envelopes and the exact message; delta `m365-routing-pending` (none; removed by 0019b); the existing
  `routing-idna-ascii` delta already covers selection (its goal citation gains 0013a). No `bench/scenarios/known-deltas.json`
  entry is due (the new delta is bytes `none`); no `DeltaIds` fixture allowlist change is needed unless a fixture
  carries a `deltas` entry (fixtures carry `delta` strings only).
- **slice-map.md + `.harness/slice-dependencies.txt`**: new slice `AccountRouting`; `Hosting` owns the selection
  middleware and the runtime table; the runtime types and the rows of section A; `slice-map.md:172` names
  `AccountRouting`'s `AccountRuntime`. (`AccountRegistry`, `GitHubEnterpriseDomain`, `ConfigFileStore` and the
  Platform seams land with 0013b.)
- **design.md** (implementation PR, at merge): goal-table cell for 0013a becomes `Done` with first word `Done`;
  D11 removes only the `accountRouting` "refused until" clause (the `gheDomain` refusal stays until 0013b). D9 token
  encoding unchanged.
- **harness-and-ci.md**: 0013a smoke cases, 0013a capture step, and the 0013a evidence layout
  (R-COUNTS/R-SELFTEST/no receipt); no new guard; no new Platform seam.
- No edit to merged Done `goals/0004` (frozen; its generic `0013` references stay); 0004's reader contract is
  unchanged.

## Change log

- **r2 (2026-12-26, contract lane).** Split the former `goals/0013-multi-account-routing.md` into 0013a and 0013b
  under the 12 h ceiling with no waiver. 0013a keeps hostname selection/421, per-account runtime partitioning, the
  runtime table and routed startup wiring; 0013b takes `ConfigFileStore`, the journal/registry, legacy migration,
  GHE Cloud, Platform seams and import/schema compatibility. Ordering is 0013a then 0013b because 0013b consumes
  0013a's routing types and runtime table; 0013a is independently mergeable and leaves no dead code or temporary
  pin. Case split keeps the former 149 Codec + 65 Host = 214: 32 Codec + 34 Host here, 117 Codec + 31 Host in
  0013b; the six evidence cases become three per half (thresholds, mutation plan, provenance+smoke). Size tables
  re-derived to sum correctly (0013a 8.0 h; 0013b 8.25 h; the combined r1 table's component rows summed to 17.5 h
  rather than its stated 16.25 h). All r1 decisions and messages for this half are retained verbatim.
