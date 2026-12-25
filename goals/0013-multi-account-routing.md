# 0013 - Multi-account hostname routing, GHE Cloud, account registry

Status: Ready (2026-12-26, contract lane)

**Prerequisites, stated as they are today.**

- **0012 merged** (`28eb2963`, PR #22): admission queue, cooldown scopes, recovery policy, `UpstreamDispatcher`
  exchange loop, `RequestGuardChain` (rate limiter + manual gate), `FakeTimeProvider` seams, `trx-counts`,
  `self-test --json`, `evidence-guard` and the 0012 evidence layout this goal extends.
- **0003 merged** (PR #8): `GitHubTokenStore` (canonical Base64 `credentials.json`, owner-only atomic writes,
  `gheDomain` kept per account), `GitHubDeviceFlow`, `CopilotTokenExchange`, `GhcProxyImport`.
- **0004 merged** (PR #9): `GhcpConfiguration` reader (`ConfigFileReader`, `GhcpConfigFile`,
  `GhcpConfigKeyRegistry`, `AccountRoutingSchema`, `AccountRoutingConfig`, `DnsHostname`, `M365Config`,
  `M365EndpointSchema`, `GhcpOptionsResolver`), `ModelCatalog`, operator routes, env proxy. 0004 explicitly
  deferred the `config.json` writer (`ConfigFileStore`) to 0013 (`goals/0004-config-catalog-operator-routes.md:46,422`).
- **0019 and 0019a merged** (PR #13 for 0019a): `M365BrokerCredential`, `M365Command`, `IM365TokenBroker` and the
  M365 config-validation rules. 0019b (the M365 route target) is **not** merged.
- **Not merged and not prerequisites:** PR #34 (Goal 0009 implementation), PR #28 (Goal 0007b), and the
  0010a/0010b split of Goal 0010. 0013 touches no translator, corpus, Messages/Responses or Chat cell, and no
  suite, fixture or probe name of 0007a/0007c/0007d/0009/0010a/0010b. Its new classes use the distinct prefixes
  `AccountHostnameRouting`, `AccountRoutingRuntimeTable`, `AccountRoutingRoute`, `MultiAccountIsolation`,
  `AccountManagement`, `LegacyAccountMigration`, `AccountMigrationStart`, `ConfigFileStore`, `GheDomain`,
  `GheCommand`, `AccountRoutingProbes`.
- **Base:** `main` `758f4a12` ("feat: Goal 0007d count tokens, tokenizer and Chat SSE field rule (#33)").
  Worktree `Q:/repos/ghcp-wt/g0013`, branch `feat/0013-multi-account-routing`, no stacking.

**Pinned reference.** ghc-proxy at `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` (clean checkout at
`Q:/.tools/temp/ghc-proxy-ee0b3d56`, verified 2026-12-26). Every rule, message and threshold below cites that
commit. Two path corrections against the Provisional stub: there is no `src/state/config.ts`; the config writer
and the `m365` merge live at `src/lib/config.ts:241-310` (merge at `:289-295`). The stub's line citation is
therefore `src/lib/config.ts:241-310`.

## Why

ghcp serves exactly one GitHub account per process and refuses a valid `accountRouting` or a non-empty
`gheDomain` (`StartCommand.RefuseUnsupportedSettings`, `AuthCommand.cs:137-141`, `CheckUsageCommand.cs:84-88`).
ghc-proxy serves several GitHub accounts side by side on one listener, selected deterministically by hostname
(CONCEPTS.md "Hostname account selection"), partitions tokens, catalog, throttling, cooldowns, queue slots and
queue state per target, writes config/credentials only through crash-safe account-management transactions with a
journal, migrates a legacy single-account store automatically, and supports GitHub Enterprise Cloud (`gheDomain`).
Without this goal, `import-ghc-proxy` of a real ghc-proxy profile can import `accountRouting`/`gheDomain` files that
`ghcp start` then refuses, and multi-account ghc-proxy users cannot move to ghcp.

## Starting point (`main` `758f4a12`, verified 2026-12-26)

- `src/Ghcp/Features/` has no `AccountRouting/`, `AccountRegistry/` or `GitHubEnterpriseDomain/` folder. The
  `GhcpConfiguration` slice holds `AccountRoutingConfig`, `AccountRoutingSchema`, `DnsHostname`,
  `AccountRoutingName`, `M365Config`; no `ConfigFileStore` exists.
- Valid `accountRouting` is refused by `start` with `accountRouting needs Goal 0013`
  (`StartCommand.cs:449-453`); `auth` and `check-usage` ignore it (0004 contract).
- A non-empty `gheDomain` is refused by `start`, `auth` and `check-usage` with
  `config.json gheDomain needs Goal 0013` (`StartCommand.cs:454-457`, `AuthCommand.cs:137-141`,
  `CheckUsageCommand.cs:84-88`); a stored credential with `gheDomain` is refused with `GHE accounts need Goal 0013`
  (`StartCommand.cs:509-512`). `--ghe-domain`/`--ghe` does not exist on `start` or `auth`.
- Every upstream client and state holder is a process singleton built in `GhcpApplication.CreateAsync`
  (`GhcpApplication.cs:51-127`): one `CopilotBearerSource`/`IUpstreamBearerSource`, one `ModelCatalog`, one
  `UpstreamAdmissionQueue`, one `UpstreamDispatcher`, one `RequestGuardChain`. `GenerativePipelineRunner`,
  `ModelsListHandler`, `HealthHandler`, `TokenStatusHandler`, `UsageStatusHandler` and `MessagesCountTokensHandler`
  capture those singletons at construction. Per-target partitioning (CONCEPTS.md "Hostname account selection")
  does not exist.
- `IOwnerOnlyFileStore` (`Platform/IOwnerOnlyFileStore.cs`) offers `ReadAllBytesAsync` and replace-only
  `WriteAtomicallyAsync`. It has no atomic create-if-absent operation, which transaction begin needs.
- `GitHubTokenStore.SaveAccountAsync` writes `credentials.json` atomically with a 2-space indent, LF and a trailing
  newline (`GitHubTokenStore.cs:448-456`); it has no remove-account or create-only operation. `GhcpConfigFile` is
  read-only; there is no config writer, no transaction journal, no recovery and no `AccountRegistry`.
- `StartCommand.ResolveOriginAsync` reads one active credential and one process-wide `--github-token`/
  `GHCP_GITHUB_TOKEN` origin; `CopilotBearerSource` takes one process-wide `GitHubApiBaseUrl` and one
  `CopilotAccountType`; `GitHubDeviceFlowClient`/`CopilotTokenExchanger` take URLs from resolvers, so GHE URLs can
  be supplied per account once the runtime type exists.
- The published smoke's `MockUpstream` (`MockUpstreamOptions`) has one accepted GitHub token and one Copilot bearer;
  `HostMockServer.StartAsync(acceptedGitHubToken:)` can force one token. It cannot serve two accounts with distinct
  catalog rows, tokens, scripts or cooldowns.
- Existing tests pin the 0013 refusals and must be rewritten in the implementation PR (mutable contract pins, never
  re-pinned): `ConfigCommandTests.StartAndAuthRefuseANonEmptyGheDomain`,
  `ConfigCommandTests.StartRefusesValidAccountRoutingUntilGoal0013`,
  `ConfigCommandTests.AuthIgnoresValidAccountRouting` (keeps ignoring routing, now with GHE applied),
  `CheckUsageCommandTests.AConfigGheDomainExitsOne`, `CheckUsageCommandTests.AStoredGheAccountExitsOne`,
  `TokenOriginTests.ActiveAccountWithGheDomainIsRefused`, `GhcpCliTests` (two `accountRouting needs Goal 0013`
  cases), and `Smoke.fs`'s `Goal 0004 config hard failures` `gheDomain needs Goal 0013` arm.

## Scope

### A. Shared types, slice partition and the `ConfigFileStore` move

- **Ownership stays exactly one type one home; never duplicate a type across slices.**
  - `GhcpConfiguration` (0004) keeps `ConfigFileReader`, `GhcpConfigFile`, `GhcpConfigKeyRegistry`,
    `AccountRoutingConfig`, `AccountRoutingSchema`, `AccountRoutingName`, `DnsHostname`, `M365Config`,
    `M365EndpointSchema`, `GhcpOptions*`. 0013 **moves the deferred writer into the same slice**: new
    `ConfigFileStore` and `ConfigFileStoreException` in `GhcpConfiguration` (the type `slice-map.md:139` already
    lists as `ConfigFileStore (writer, 0013)`), plus its tests under `tests/Ghcp.CodecTests/Fixtures/GhcpConfiguration/`
    or inline. 0013 does not edit 0004's reader behavior except where this goal explicitly applies the keys.
    `AccountRoutingConfig.Hostnames` must enumerate in config-file order (the existing `Dictionary` insertion order is
    the implementation; if the receiver replaces it, the order contract is preserved).
  - `GitHubTokenStore` (0003) keeps `GitHubAccountName`, `GitHubTokenStore`, `GitHubCredentialSnapshot`,
    `GitHubTokenCodec`. 0013 adds the credential mutations the registry needs (remove account, create-only write,
    read active/by-name) to that slice and reuses `GitHubAccountName`; it never adds a second account-name
    normalizer. (`AccountRoutingName` is the accountRouting schema's normalizer from 0004; reuse it for routing
    values and do not duplicate its regex/character logic.)
  - New `GitHubEnterpriseDomain` slice: `GheDomainNormalizer`, `GheDomainApplication`, `GitHubEnterpriseUrls`
    (names indicative; no `Service`/`Manager`/`Util` suffix). It owns `normalizeGheDomain`, `applyGheDomain` and
    `buildGitHubUrls` (`src/clients/ghe-domain.ts:14-89`). It has no dependency on `GhcpConfiguration` or any
    upstream slice.
  - New `AccountRouting` slice: compiled routing, hostname resolution, the request-scoped account runtime,
    the runtime table, the accessor and the hostname rejection (421) middleware/filter:
    `CompiledAccountRouting`, `AccountTargetKind`, `AccountRoutingCompiler`, `AccountRuntime`,
    `AccountRuntimeTable`, `AccountRuntimeAccessor`. `AccountRuntime` is the `RouteTarget` of
    `slice-map.md:172`; it owns the per-target state listed in section C.
  - New `AccountRegistry` slice: `AccountRegistry`, `AccountManagementTransaction`, `AccountManagementPaths`,
    `AccountManagementException`, `AccountRoutingUpdate`, `LegacyAccountMigration`. It owns crash-safe routing
    table and credential mutations, the journal, recovery, rebase and the registry snapshot. It depends on
    `AccountRouting` (compile + runtime table), `GhcpConfiguration` (`ConfigFileStore`), `GitHubTokenStore`,
    `GitHubEnterpriseDomain`.
  - `Hosting` is the only place that knows all slices: it installs the hostname-selection middleware first in the
    pipeline, owns the process-wide `AccountRuntimeTable`, and composes `StartCommand`'s runtimes.
  - `StartCommand`, `AuthCommand`, `CheckUsageCommand` gain only what their sections state; `GhcProxyImport` is
    unchanged unless section H finds a divergence.
- **Slice-dependency rows to add** in `.harness/slice-dependencies.txt` and describe in `slice-map.md`:
  - `AccountRouting -> GhcpConfiguration` (normalized `AccountRoutingConfig`, `DnsHostname`)
  - `AccountRouting -> GitHubEnterpriseDomain` (per-account GHE URLs/account-type promotion)
  - `AccountRouting -> CopilotTokenExchange` (creates one `CopilotBearerSource` per target)
  - `AccountRouting -> ModelCatalog` (one catalog per target)
  - `AccountRouting -> UpstreamDispatch` (one dispatcher per target)
  - `AccountRouting -> UpstreamAdmission` (one admission queue per target)
  - `AccountRouting -> RequestGuard` (one rate limiter chain per target; the manual gate is process-wide)
  - `AccountRegistry -> AccountRouting`
  - `AccountRegistry -> GhcpConfiguration`
  - `AccountRegistry -> GitHubTokenStore`
  - `AccountRegistry -> GitHubEnterpriseDomain`
  - `Any -> AccountRouting` already exists in the table; `Hosting` is outside the table. Do not add edges for
    `Kernel` types (`IUpstreamBearerSource`, `UpstreamBearer`, `ProxyError`, `ErrorDialect`) or for `Platform`
    interfaces. `Platform` gains `IProcessLiveness` and one more `IOwnerOnlyFileStore` member (section D), which is
    allowed to every slice by the existing `Any -> Platform` row.

### B. Hostname account selection and 421

- **`compileAccountRouting`** ports `src/lib/account-routing.ts:169-235` exactly, including messages:
  - Inputs: normalized `AccountRoutingConfig` and the GitHub credential account names.
  - Rejects the reserved target name as a GitHub account: `The target name "m365" is reserved for the Microsoft 365
    gateway and may not be used by a GitHub account.` (`:180-184`). `m365` is still a known target for the `kinds`
    map (`:187, :217-227`); 0013 refuses a compiled routing that contains an `m365` target at startup (section F).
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
- **Selection runs before everything else.** In a routed process (`accountRouting` present, or the migrated
  single-account routing of section E), every request on every path and method — `/`, `/health`, `/models`,
  `/token`, `/usage`, all generative and resource routes, `/dashboard*`, unknown paths and wrong methods —
  first resolves the hostname. The middleware/filter must run before the existing non-canonical-path 404/405
  interceptor, the loopback-peer guards, dashboard guards, request-body read, request guard, auth and any upstream
  dispatch. This mirrors `accountRoutingWrapper` wrapping the whole app (`src/server.ts:30-41,243`).
  In a legacy process without routing, every hostname selects the one legacy runtime; no 421 is emitted
  (`src/state/account-runtime.ts:206-216` returns the default runtime when `routing` is undefined).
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
- **Startup routing selection** mirrors `src/start.ts:230-252` (0013 has no `--upstream m365`; that flag is 0019b):
  1. `config.accountRouting` present: routed mode (§ `setupRoutedAccounts`, `src/start.ts:437-500`). A
     `--github-token`, `GHCP_GITHUB_TOKEN` or `--ghe-domain`/`--ghe` flag fails startup before any runtime work:
     - `--github-token`: `--github-token cannot be used with accountRouting because it is not bound to a named account.`
       (exact, `src/start.ts:442-444`). Exit 1.
     - `GHCP_GITHUB_TOKEN` (ghcp-only origin): the same sentence with `GHCP_GITHUB_TOKEN` in place of
       `--github-token`; exit 1. It is not bound to a named account either.
     - `--ghe-domain`/`--ghe` (including an empty value): `--ghe-domain cannot be used with accountRouting;
       configure the tenant on each named credential.` (exact, `src/start.ts:445-447`). Exit 1. This rejection
       runs before GHE normalization, so an invalid flag value with routing still reports the routing message.
     Then read `credentials.json`; compile with the stored account names; if any GitHub target is routed and
     `credentials.json` is absent, exit 1 with `accountRouting requires credentials.json with every referenced
     named account.` (`src/start.ts:464-466`). A compiled `m365` target is refused as section F states. Build one
     runtime per routed GitHub target from its credential (per-account token and optional `gheDomain`), apply
     `-a`/`--account-type` then GHE promotion (section F), initialize every runtime (token exchange + catalog
     load; section C). Any failure stops refresh loops, disposes runtimes and exits 1 (`src/start.ts:503-530`).
  2. No `accountRouting`, no `--github-token`/`GHCP_GITHUB_TOKEN`, `--ghe-domain` absent: legacy
     single-account migration (section E).
  3. No `accountRouting`, but `--github-token`/`GHCP_GITHUB_TOKEN` or `--ghe-domain` present: warn
     `Dashboard named-account migration is unavailable while a process-wide GitHub token or GHE tenant override is
     active.` (`src/start.ts:245-247`) and run legacy single-account mode; do not write `accountRouting`.
  4. `auth` and `check-usage` keep ignoring a valid `accountRouting` (0004 contract; `src/auth.ts:30-45`,
     `src/check-usage.ts:20-32`). Both apply GHE (section F).
- Startup banner: when routing is enabled, the banner's `Local Proxy` URL uses the compiled routing `baseHostname`
  with the bound port (ghc-proxy `serverHostname = getRoutingSummary().baseHostname`, `src/start.ts:261-264`);
  the listener still binds `--host`/127.0.0.1. A migrated single-account process therefore prints
  `http://localhost:<port>`. The banner `Account` field shows the default account name (or the origin login in
  legacy mode). Existing banner pins that expect `127.0.0.1` in a routed startup are updated with the behavior.

### C. Per-account isolation and the runtime table

- **One `AccountRuntime` per route target.** For each compiled target 0013 creates an isolated runtime that owns:
  - `Name`, `TargetKind` (`Github`; `M365` is reserved for 0019b and never instantiated in 0013), optional
    dedicated hostname, and whether it is the default;
  - its own `CopilotBearerSource` (exposed as `IUpstreamBearerSource`) holding that account's GitHub token, Copilot
    token lease, expiry, scheduled refresh loop, on-demand single flight and `ApiBase`, built with that account's
    GitHub API base URL and promoted account type (section F). A 401 refresh or scheduled refresh on one runtime
    must never read, replace, or schedule another runtime's token;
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
  - a slot for local Responses emulator state (0015; no local state exists in 0013).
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
  runtimes keep their object identity across a table swap; removed runtimes stay alive for in-flight requests but
  their scheduled refresh is stopped after the mutation commits.
- **Startup initialization.** `start` resolves the editor version once per process, then for each routed GitHub
  target builds its runtime and runs one token exchange plus one catalog load inside that runtime's context
  (`src/start.ts:484-520`). Startup fails (exit 1) if any GitHub runtime fails to initialize; all runtimes'
  refresh loops are stopped and bearer sources disposed before exit (`src/start.ts:503-530`). Routed accounts
  never print tokens even with `--show-token` (`serverAuthDefaults.showToken = false`, `src/start.ts:544-553`);
  legacy mode keeps 0003's `--show-token` behavior. `-a`/`--account-type` is applied to every runtime, then
  promoted to `enterprise` when that account has a `gheDomain` (section F).

### D. Account management transaction, journal and registry mutations

- **Paths.** App directory files: `config.json`, `credentials.json`, and
  `account-management-transaction.json` (`src/lib/paths.ts:9-13`). Every write is owner-only atomic through
  `IOwnerOnlyFileStore` (0600 on Unix, protected current-user DACL on Windows); directory creation/repair stays
  there. No other code calls raw file-write APIs for these files.
- **`IOwnerOnlyFileStore` addition.** `TryWriteAtomicallyIfAbsentAsync(string filePath, Func<Stream,
  CancellationToken, Task> writeContent, CancellationToken cancellationToken) -> Task<bool>` creates the file
  from a flushed temp file only if the target does not exist, returning `false` without modifying an existing
  file. It mirrors `writePrivateFileAtomicallyIfAbsent` (`src/lib/atomic-file.ts:28-48`, hard-link/exclusive
  create). Implement once per OS in `Platform/` (Unix/macOS and Windows) with owner-only protection; tests use a
  fake store and platform tests cover the real one.
- **`IProcessLiveness` platform seam.** `Probe(int pid)` returns `Exited`, `Running` or `Unavailable(cause)`,
  reproducing `process.kill(pid, 0)` (`src/lib/account-management-transaction.ts:204-223`: `ESRCH` = exited,
  success = running, any other error = cannot determine). One implementation per OS in `Platform/`, selected in
  `PlatformRegistration`; tests inject a fake. `Environment.ProcessId` is the current process; no
  `OperatingSystem.Is*` outside `Platform/`.
- **Journal (`AccountManagementTransaction`)** ports `src/lib/account-management-transaction.ts:47-249`:
  - `begin`: captures `config` and `credentials` snapshots (`{exists:false}` or `{exists:true, content}` where
    `content` is the file's text decoded as UTF-8 with replacement, matching Node's `readFile(..., 'utf8')`; a
    missing file is not an error; other read errors propagate), records
    `{version:2, owner:{pid:<current>, token:<new GUID>}, config, credentials}`, serializes with a 2-space indent,
    LF and one trailing newline (`:51-62`) and creates the journal exclusively with
    `TryWriteAtomicallyIfAbsentAsync`. If it already exists: `Cannot start account management update while an
    unfinished account management transaction exists at <journal>.` (`:64-68`), leaving it untouched. Records
    ownership for the resolved journal path in a process-local map.
  - `commit`: missing journal -> `No unfinished account management transaction exists to commit.` (`:75-78`);
    journal not owned by this process (must be version 2, owner pid = current, owner token = this process's map
    entry) -> `Cannot commit account management transaction at <journal> because it is not owned by this process.`
    (`:178-191`). Removes the journal, then clears the ownership entry (`:79-81`).
  - `rollback`: recovers with this process's ownership token; no journal -> `No unfinished account management
    transaction exists to roll back.` (`:84-91`).
  - `recover`: no journal -> `false`. Reads and strictly validates the journal (`version`, `owner{pid,token}`,
    `config`, `credentials`; exactly these keys); malformed JSON or schema -> `Could not safely read account
    management transaction journal at <journal>. Managed files were left unchanged.` (`:125-146,241-249`). A
    version 2 journal not owned by this process checks owner liveness first (`:111-116`): `Exited` proceeds;
    `Running` -> `Cannot recover account management transaction at <journal> because it is owned by live process
    <pid>. Managed files and journal were left unchanged.`; `Unavailable` -> `Could not safely determine whether
    account management transaction owner process <pid> is still running. Managed files and journal at <journal>
    were left unchanged.` (`:204-223`). Version 1 journals (no owner, the ghc-proxy v1 shape) are accepted for
    recovery only. Then restores the config snapshot, restores the credentials snapshot (exists: atomic
    owner-only write of the exact text; absent: delete, tolerating an absent file), removes the journal, clears
    ownership and returns `true` (`:118-122,167-176`). A failure mid-restore leaves the journal in place; retrying
    recovery is idempotent because both restores overwrite the same snapshots. Journal writes always use v2.
  - `start` calls `recover` before reading `config.json` (`src/start.ts:173-177`); a live-owner or unreadable
    journal fails startup before any config/routing decision. Other commands do not recover (ghc-proxy parity).
- **`AccountManagementException`** carries `Message` and an integer `Status` (400/404/409/429/500/502/503),
  analogous to `AccountManagementError` (`src/accounts/persistence.ts:22-30`). These are the exact messages and
  statuses:
  - `parseAccountName` failure -> 400 `Invalid account name.`; `parseHostname` -> 400 `Invalid account hostname.`;
    `parseGheDomain` -> 400 `Invalid GHE tenant.`; malformed M365 input -> 400 `Invalid M365 target settings.`
    (`:231-256,220-229`).
  - `runPersistedAccountMutation` (`:172-199`): capture the in-process config snapshot; begin the journal; run the
    mutation steps; commit; on any error roll back and restore the in-process config snapshot, then rethrow the
    original error; if rollback itself fails, throw
    `Account management update failed and could not be rolled back. Restart ghcp to recover the transaction
    journal before retrying.` with the rollback failure as inner. In ghcp messages, `ghc-proxy` in the reference
    strings is replaced by `ghcp`; every other word is verbatim.
  - `persistOrFail` (`:205-218`): `AccountManagementException` propagates unchanged; any other persistence error
    with a failure message becomes status 500 with that message:
    `Could not enable named-account routing.`, `Could not switch the default account.`,
    `Could not remove the account.`, `Could not update the M365 target.`, `Could not register the M365 target.`
- **`AccountRegistry` mutations and checks** (ghc-proxy `src/accounts/manager.ts`):
  - **Snapshot/summary:** `GetSnapshot()` returns accounts sorted by name with `{Name, Hostname, IsDefault}` and
    `GetRoutingSummary()` returns `{BaseHostname, DefaultAccount, RoutingEnabled}`; every routed account has
    exactly one dedicated hostname (`manager.ts:193-205`, `:196-202`). The dashboard HTTP API that consumes this
    snapshot is 0016; 0013 adds no HTTP route.
  - **`bootstrapRouting(hostname)`** (`manager.ts:218-246`): parse hostname; routing already enabled -> 409
    `Named-account routing is already enabled.`; hostname equal to base -> 400 `A dedicated account hostname must
    differ from the base hostname.`; next config `{baseHostname: current, defaultAccount: current,
    hostnames:{hostname: current.default}}`, compile with current account names, persist routing inside the
    journal with `publish: in-journal`, then set `RoutingEnabled = true`.
  - **`addAccount(accountName, hostname, gheDomain, githubToken)`** (`manager.ts:568-601`, `:604-701`): this is the
    persistence half of ghc-proxy's device-auth add flow, called after the credential is obtained; the device-auth
    session orchestration and dashboard routes are 0016. Checks in order: routing disabled -> 409 `Enable
    named-account routing before adding another account.`; parse account (400), hostname (400), GHE tenant (400);
    account name `m365` -> 409 `The account name "m365" is reserved for the Microsoft 365 gateway.`; hostname
    equal to base -> 400 `A dedicated account hostname must differ from the base hostname.`; account already
    known (or reserved by a session in 0016) -> 409 `Account "x" already exists or is being authenticated.`;
    hostname already configured or reserved -> 409 `Hostname "h" is already configured or reserved.`; then in
    one journal: create-only write the credential (rejects an existing account:
    `credentials.json at <path> already contains account "a". The file was left unchanged.`), write routing
    (`rebaseAccountRoutingUpdate` + compile + `ConfigFileStore.UpdateFieldAsync("accountRouting", ..., true)`),
    publish the runtime table inside the journal (`manager.ts:723-746`), commit; record the new account name and
    its refresh cleanup.
  - **`removeAccount(accountName)`** (`manager.ts:308-357`): parse name; missing -> 404
    `Account "x" does not exist.`; only account or default account -> 409 `Choose another default target before
    removing this account.`; next routing drops the target's hostname; next runtimes drop the runtime; inside one
    journal remove the credential (`credentials.json at <path> does not contain account "a". The file was left
    unchanged.`; if no accounts remain delete `credentials.json`; when the removed account was `activeAccount`,
    the active account becomes the first remaining account name in sorted order), write routing, publish runtime
    table in journal; after commit stop that account's refresh cleanup and drop it from known names. In-flight
    requests keep the old runtime.
  - **`setDefaultAccount(accountName)`** (`manager.ts:272-306`): routing disabled -> 409 `Enable named-account
    routing before changing the default account.`; missing -> 404 `Account "x" does not exist.`; equal to current
    default -> no-op success with no file write; otherwise rebase + compile + persist routing in the journal,
    publish in journal.
  - **`writeAccountRouting` conflict** (`persistence.ts:144-170`): inside the journal, reads the current
    credentials account names and updates `accountRouting` with `failOnReadError=true`; the update parses the raw
    stored value with `AccountRoutingSchema`, applies `rebaseAccountRoutingUpdate`, and compiles; any failure
    (including schema conflict or compile failure) throws 409 `config.json accountRouting was changed by another
    ghcp process in a way that conflicts with this change. Restart ghcp to load the saved routing, then try
    again.` The rebase algorithm is `src/lib/account-routing.ts:121-167`: with no stored table use `next`; drop
    stored hostnames of targets removed by this update; for every hostname whose previous and next mappings differ,
    apply it unless the stored mapping is now a third target, which throws
    `accountRouting hostname "h" was changed by another process.` (wrapped by the 409); baseHostname and
    defaultAccount follow `next` only where they changed from `previous`.
  - **Mutation serialization and publication:** registry mutations run one at a time in arrival order
    (`manager.ts:748-752`); `publish: in-journal` publishes the new runtime table before commit and republishes the
    previous table if the journal/persistence fails (`manager.ts:723-746`). `after-commit` publication (M365 target,
    0019b) is out of scope but the registry's publish hooks keep that shape.
  - **M365 target methods** (`registerM365Target`, `removeM365Target`, `configureM365Target`, `persistM365Target`):
    out of scope in 0013; `ConfigFileStore`'s `m365` merge behavior (section G) and the `persistOrFail` message are
    landed now so 0019b adds only the M365 runtime and methods.
  - **`auth` CLI does not use the journal** (ghc-proxy `auth.ts` writes the credential/config directly with atomic
    owner-only writes); the journal wraps registry mutations and legacy migration bootstrap only.

### E. Legacy single-account migration

- **Conditions and algorithm** (`src/start.ts:237-252,363-435`):
  1. Only in `start`, only when `config.accountRouting` is absent, and only when no `--github-token`,
     `GHCP_GITHUB_TOKEN`, or `--ghe-domain`/`--ghe` flag is present (flag presence, even an empty value, skips
     migration with the warning in section B).
  2. Read `credentials.json` if present. If absent, treat the prospective store as one account named `default`
     (`prepareLegacySingleAccountRoutingMigration(storedCredentials?.activeAccount ?? 'default',
     storedCredentials ? Object.keys(storedCredentials.accounts) : ['default'])`, `src/start.ts:371-381`). The
     legacy setup then runs normally (including 0003's interactive device-flow origin, which persists the
     credential); after it completes, re-read `credentials.json` (`:401-404`).
  3. `prepareLegacySingleAccountRoutingMigration(activeAccount, accountNames)` (`start.ts:81-98`) requires exactly
     one stored account (`accountNames.length === 1`); otherwise throws
     `Legacy Dashboard migration requires exactly one stored GitHub account.` (`:85-87`). It normalizes the active
     account name with ghc-proxy's account-name rule (`normalizeAccountName`, `:89`; may throw its
     `Expected an account name containing only letters, numbers, dot, underscore, or hyphen, received "...".`
     message) and compiles `{baseHostname: "localhost", defaultAccount: accountName,
     hostnames: {"default-account.localhost": accountName}}` (`:92-96`; `DEFAULT_ACCOUNT_HOSTNAME` at `:74`).
  4. **Unavailable migration is a warning, not a failure.** A store with more than one account or an incompatible
     active account name warns and runs legacy active-account mode
     (no routing, all hostnames accepted, only the active account served, no files written):
     - multiple accounts: `Dashboard named-account migration is unavailable because credentials.json contains
       multiple accounts without accountRouting. Configure accountRouting explicitly before enabling hostname
       routing.` (`start.ts:384-386`);
     - incompatible account name: `Dashboard named-account migration is unavailable because the active legacy
       account name is not routing-compatible.` (`start.ts:386`).
     CONCEPTS.md: "A multi-account credential store without routing remains in legacy active-account mode until
     routing is configured explicitly, so no account is silently omitted."
  5. If credentials are still absent after legacy setup (for example a custom origin check), throw
     `Legacy account migration requires a persisted GitHub credential.` (`start.ts:402-403`), exit 1. If the active
     account or account set changed between preparation and the post-setup re-read, throw
     `The active legacy account changed while Dashboard migration was being prepared.` (`start.ts:405-411`), exit 1.
  6. Otherwise build an `AccountRegistry` in legacy-enabled mode with the one runtime, call
     `bootstrapRouting("default-account.localhost")` (`start.ts:413-424`): this writes `accountRouting` to
     `config.json` through section D's journal (`persistRouting`, `updateConfigField('accountRouting', ...,
     failOnReadError: true)`), commits before the server accepts requests, and enables routing in-process.
     Startup continues with the routed table (base `localhost`, default account, dedicated
     `default-account.localhost`). The single legacy runtime is initialized once (one token exchange and catalog
     load) before the bootstrap; the routed table reuses that same runtime, mirroring ghc-proxy's
     `aliasLegacyAccountRuntime` (`src/state/account-runtime.ts:75-84`), so migration performs no second exchange
     or catalog fetch.
- **What migrates, what stays untouched.**
  - `config.json`: only `accountRouting` is added/updated (via `ConfigFileStore`, preserving every other key,
    including a legacy `gheDomain` and unknown keys). The journal is created atomically and removed on commit.
  - `credentials.json`: not rewritten by the migration (account names and canonical Base64/DPAPI values stay
    byte-identical). The migration does not invent a hostname; it uses the one active stored account.
  - `gheDomain`: a credential's `gheDomain` is the migrated account's effective GHE tenant (section F); a config
    `gheDomain` remains in the file untouched and is not copied onto the credential.
  - The legacy `config.json` `githubToken` key is never a token origin (0003 delta `legacy-config-token-migration`);
    migration does not touch it (the 0004 reader still strips/warns about it).
- **Failure and rollback.** A journal/persist failure during `bootstrapRouting` rolls back both files to their
  pre-transaction contents, removes the journal when rollback succeeds and fails startup with exit 1; no
  `accountRouting` is left in `config.json` and the process does not bind. A failed device-flow origin exits 2
  before migration (0003 contract), writing nothing. A crash after journal begin is recovered by the next
  `start` before `readConfig` (section D).

### F. GHE Cloud (`gheDomain`)

- **`GitHubEnterpriseDomain` slice** ports `src/clients/ghe-domain.ts` exactly:
  - `normalizeGheDomain(input)` (`:14-35`): ECMAScript trim; empty -> `GHE domain must not be empty`; if the
    trimmed text contains `://`, parse it as a WHATWG URL, else parse `https://<trimmed>`; take `hostname`
    lowercased; parse failure -> `Invalid GHE domain: <trimmed>`. The scheme of an explicit URL is not restricted
    (`http://company.ghe.com` normalizes to `company.ghe.com`; `buildGitHubUrls` always produces `https://`).
    Then require the host to end with `.ghe.com` and not equal `ghe.com`:
    `GHE domain must end with .ghe.com (got "<domain>")` (`:30-32`). A port, path, query or userinfo is parsed and
    discarded (only the hostname is kept). One trailing dot is preserved by URL parsing and therefore fails the
    suffix check (`got "company.ghe.com."`).
    - ASCII fallback (delta `routing-idna-ascii`, extended to GHE): a host containing a non-ASCII code point or
      `%` is rejected with `Invalid GHE domain: <trimmed>`; ghc-proxy punycodes/percent-decodes it and accepts
      `bücher.ghe.com` -> `xn--bcher-kva.ghe.com` / `a%41.ghe.com` -> `aa.ghe.com`. This keeps validation
      RID-independent under `InvariantGlobalization`.
  - `applyGheDomain(target, configuredDomain, overrideDomain)` (`:59-73`): sets the effective domain to the
    configured value; when `overrideDomain` is provided, `overrideDomain` non-empty stores
    `normalizeGheDomain(overrideDomain)` and an empty string clears it to absent; when the effective domain is
    non-empty and the account type is `individual`, promote it to `enterprise`; `business`/`enterprise` stay as
    resolved. Configured values are kept as supplied until URL derivation normalizes them (`:64-68`).
  - `buildGitHubUrls(gheDomain)` (`:79-88`): absent/empty -> `https://github.com` and `https://api.github.com`;
    otherwise normalize and return `https://<domain>` and `https://api.<domain>`.
- **Effective domain precedence** (mirrors `src/start.ts:342-343,371-374`, `src/auth.ts:41-48`,
  `src/check-usage.ts:22-26`):
  - CLI `--ghe-domain`/`--ghe` (present, even `""`) overrides the persisted value; `""` clears it for this run.
  - Otherwise a stored credential's `gheDomain` (the selected/active account) wins over `config.json` `gheDomain`.
  - Otherwise `config.json` `gheDomain`.
  - In routed mode, only the per-account credential's `gheDomain` applies; `config.json` `gheDomain` is ignored.
- **Commands and persistence.**
  - `start` and `auth` gain `--ghe-domain` with alias `--ghe` (String option; empty string is a valid value that
    clears). `start` requires it rejected with `accountRouting` (section B). Without proper routing, it changes the
    legacy account's effective domain for the run. `auth` applies it to the selected `--account` or the active
    legacy account:
    - `auth --account <name> --ghe-domain <d>` (re)writes that account's credential with the normalized
      `gheDomain`; it does not touch `config.json` (`src/lib/token.ts:310-321`, `accountName` defined).
    - `auth` without `--account` (or with the `default` account? ghc-proxy's condition is
      `options.accountName === undefined`) writes the credential's default account and updates
      `config.json gheDomain` through `ConfigFileStore` with `failOnReadError=false` (default): a missing config
      starts fresh; a malformed config warns `Could not read existing config.json: <reason>. Starting fresh.` and
      writes only the new field; an absent effective domain removes the `gheDomain` key (`token.ts:317-322`).
  - `check-usage` accepts config `gheDomain` and credential `gheDomain`; no new flag (`src/check-usage.ts`).
  - `config.json` `gheDomain`: non-empty string accepted in every command (0004's refusals removed); empty string
    means no GHE; a wrong JSON type remains an ordinary invalid field (0004). An invalid non-empty value is
    normalized when URLs are built: `start`/`auth`/`check-usage` exit 1 with the `normalizeGheDomain` message.
  - Invalid `--ghe-domain` flag value on `start`/`auth` exits 2 with the `normalizeGheDomain` message (ghcp's
    `cli-usage-exit` delta; ghc-proxy throws and exits 1). The `accountRouting` rejection precedes validation.
  - **Domain change vs stored credential.** In legacy mode, when an explicit `--ghe-domain` differs from the
    stored credential's domain, the cached GitHub token is not sent to the new host: `start`/`auth` warn
    `GHE domain changed — cached token is for a different GitHub instance. Re-authenticating...`
    (`src/lib/token.ts:220-231`) and re-run device flow (non-interactive -> 0003's exit 2 usage message).
- **Per-account URL derivation and account type.**
  - For an account with `gheDomain` `d`: GitHub web base `https://d`, GitHub API base `https://api.d`; device flow
    uses the web base (`/login/device/code`, `/login/oauth/access_token`), `/user` and the Copilot token exchange
    and `/copilot_internal/user` use the API base (`src/clients/github-client.ts:37-75`; `src/clients/ghe-domain.ts:43-51`).
  - The Copilot base URL comes from the token response `endpoints.api` when present; otherwise from the account
    type (`enterprise` after GHE promotion: `https://api.enterprise.githubcopilot.com`; `business`:
    `https://api.business.githubcopilot.com`; `individual`: `https://api.githubcopilot.com`,
    `src/clients/api-config.ts:36-45`). This matches ghcp's existing `CopilotTokenExchanger` fallback with the
    promoted account type.
  - **ghcp base-URL override precedence (recorded delta).** ghcp's process-wide `githubBaseUrl` /
    `githubApiBaseUrl` (CLI flag, env or `config.json`; security.md "Upstream proxy and overrides") are explicit
    operator overrides and take precedence over both the public defaults and a per-account `gheDomain`; when no
    override is configured, an account's `gheDomain` derives the URLs above. Tests and smoke use the overrides to
    point a GHE-configured account at the loopback mock while unit tests assert the derived URLs directly. ghc-proxy
    has no override keys.
- **`accountRouting` rejection of GHE overrides:** exact messages and exit 1 from section B.
  `--ghe-domain` with `--github-token` is allowed without `accountRouting` (both apply to the legacy single
  account).
- **`m365` target reservation:** 0013 refuses a compiled routing that contains the reserved `m365` target at
  startup with `accountRouting target "m365" is not available until Goal 0019b.` (exit 1) before any runtime is
  created. ghc-proxy registers the M365 gateway as a route target; the refusal is a pending-feature delta
  (`m365-routing-pending`, removed by 0019b). A `m365` credential account name is already rejected (
  `GitHubAccountName`), and a config `m365` object stays validated/kept for 0019b.

### G. `ConfigFileStore` contract (moved from 0004; `src/lib/config.ts:241-310`)

- **API.** `ConfigFileStore` is constructed for one config path and one `IOwnerOnlyFileStore`, plus a warning sink
  and logger. It exposes `UpdateFieldAsync(string key, Func<JsonElement?, JsonValue?> update, bool failOnReadError,
  CancellationToken cancellationToken)` (and the convenience `WriteFieldAsync(key, value, failOnReadError, ct)`
  calling `UpdateFieldAsync(key, _ => value, ...)`, like `writeConfigField`, `config.ts:241-247`). The update
  callback receives the raw stored value for `key` (`JsonElement?`, null when absent/invalid-typed) and returns
  the new value or null/absent. The callback executes after the existing file is read and before any write; an
  exception it throws leaves the file unchanged and propagates (`config.ts:252,288`).
- **Read rules.**
  - Missing file (`ENOENT`): start from `{}` with no error/warning, regardless of `failOnReadError`
    (`config.ts:272-286`).
  - Empty or whitespace-only file: start from `{}` with no error/warning.
  - Otherwise read bytes through `IOwnerOnlyFileStore` (repair warnings flow there), decode UTF-8 with U+FFFD
    replacement, strip one leading BOM, parse JSON with depth limit 1024 (same as `ConfigFileReader`,
    `ConfigFileReader.cs:33-70`). A non-object top level (array, null, scalar) is a read error (`config.json is not
    a JSON object`, `config.ts:266-268`).
  - Any read error other than `ENOENT` (I/O failure, malformed JSON, non-object, depth exceeded):
    - `failOnReadError = true`: throw `ConfigFileStoreException("Could not read existing config.json: <reason>.")`
      (`config.ts:274-278`); the file is untouched.
    - `failOnReadError = false`: warn `Could not read existing config.json: <reason>. Starting fresh.`
      (`config.ts:280-284`) and write a fresh object containing only the updated field.
- **Merge and serialization.**
  - Existing top-level keys keep their document order; the updated key stays in its original position; a new key
    is appended at the end (`{...existing, [field]: fieldValue}`, `config.ts:295`). Because top-level keys are
    deduplicated last-wins by JSON parsing, a duplicate key collapses to one entry at its first position with the
    last value (matching JS object key order).
  - An absent update result (null) removes the key from the output (JS `JSON.stringify` omits an `undefined`
    property, `config.ts:288-299`). If the last key is removed, the file is `{}` (the file is not deleted).
  - Output bytes: UTF-8 without BOM, LF newlines, 2-space indent, **no trailing newline** (`JSON.stringify(merged,
    null, 2)`, `config.ts:297-300`), matching `JSON.stringify` string escaping (non-ASCII unescaped, control
    characters/quote/backslash escaped) for the serialized updated value.
  - **Open item (a) resolved — preserve unknown values.** Every key not being updated is copied with its original
    JSON lexemes: numbers (`1.0`, `1e2`, `1E+2`, `12345678901234567890`), string escapes (`\u00e9`, `\/`, raw UTF-8),
    nested boolean/null/array/object formatting and member order are unchanged. Only the updated key's value is
    re-serialized, and nested values inside it (for example `accountRouting.hostnames`) are written in the order the
    update callback constructed them (`hostnames` entries in stored order then appended order; keys
    `baseHostname`, `defaultAccount`, `hostnames`). This is a deliberate delta `config-write-lexemes` (Bytes:
    none): ghc-proxy re-serializes the whole tree with `JSON.stringify(JSON.parse(...))`, which normalizes numbers,
    rounds integers beyond 2^53, re-encodes string escapes and hoists integer-like object keys. A file with invalid
    UTF-8 is decoded with replacement and written back with replacement characters, the same observable result as
    Node's `readFile(..., 'utf8')` + `JSON.stringify`.
  - **Open item (b) resolved — `m365` merge keeps unknown sub-keys.** When `key == "m365"` and the update result is
    a non-null object, merge it over the raw stored `m365` object as follows: start from the stored object's
    members in stored order (empty when stored is absent or not an object); for each property present in the
    update object: replace an existing stored property in place, append a new property at the end, and when the
    update property's value is JSON `null` remove that stored property (ghc-proxy's `account: null` clears
    `m365.account`, `persistence.ts:121-135`). Properties not mentioned (including `upn` and ghcp-only
    `authBackends`) are preserved untouched. The merged known fields are validated with the 0004 `m365` parser
    (including the Microsoft-host endpoint allowlist); an invalid merged object throws and leaves the file
    unchanged. An absent update removes the whole `m365` key. This is delta `config-m365-merge` (Bytes: none):
    ghc-proxy parses both sides through its zod `m365` schema (`config.ts:289-294`), which strips sub-keys outside
    that schema (`authBackends`).
  - All other keys (including `accountRouting`, `gheDomain`, unknown keys): the update result is serialized as-is
    (typed serializers in the caller produce normalized `accountRouting`/`gheDomain` values).
- **Write semantics.**
  - Every successful update writes through `IOwnerOnlyFileStore.WriteAtomicallyAsync` (temp file + fsync +
    owner-only rename/mode repair), never a direct file write. A failed write leaves the old file unchanged.
  - One write gate per resolved config path serializes the full read-modify-write of all in-process calls
    (including concurrent `UpdateFieldAsync` calls on the same path, whether through one store or two instances);
    a second update sees the first update's bytes. There is no cross-process lock; conflict detection is the
    account-routing rebase (section D), as in ghc-proxy.
  - On success, the store refreshes its in-process `GhcpConfigFile` snapshot from the merged document through
    the 0004 reader rules (validating/warning like a fresh read, never throwing for an invalid sibling) so
    subsequent operations of the process see the new file value. The registry also captures/restores its own
    previous snapshot on rollback (section D).
  - Failure logging uses the repo's structured logger: `Failed to write config.json: <reason>`
    (`config.ts:306-309`), then the exception is rethrown unchanged. Update-callback errors are also logged with
    that prefix (ghc-proxy wraps the whole try block) and propagated.

### H. Schema compatibility, import, probes, fixtures and mock

- **Schema compatibility (not file sharing).** Written `config.json` `accountRouting` validates under
  ghc-proxy's strict `accountRoutingSchema` (normalized hostnames/accounts, `hostnames` object, key order
  canonical); written `gheDomain` values are normalized when produced by CLI/registry and remain strings; written
  `credentials.json` keeps 0003's schema (`version:1`, `activeAccount`, `accounts[*].githubToken` canonical
  Base64/DPAPI envelope, optional non-empty `gheDomain`), 2-space indent, LF and trailing newline. The journal is
  ghcp-local (same v2/v1 shape as ghc-proxy, app dir file name). `import-ghc-proxy` already copies `config.json`
  byte-identical and re-encodes each credential preserving `gheDomain` and unknown fields
  (`GhcProxyImporter.cs:77-112`); 0013 adds **no importer code change** unless a divergence appears, and extends
  the existing `GhcProxyImportTests` source config with an `accountRouting` object to assert the copied bytes and
  that the imported store starts routed (no new suite). `ghcp` still never reads ghc-proxy's directory.
- **Own probe root.** `docs/evidence/0013-multi-account-routing/probes/` (never another goal's directory):
  - `parse-count-thresholds.ts` (mdast + GFM, same shape as 0007d's parser, pointed at this goal file and probe
    root) parses this goal's one R-COUNTS table into `count-thresholds.oracle.json`.
  - `parse-mutation-plan.ts` parses this goal's test-quality table and the evidence mutation table into
    `mutation-plan.json` with derived `result` (`caught` only for a `red` evidence row with both logs).
  - `generate-account-routing-oracle.ts` (Bun, pinned reference `ee0b3d56`, manifest records `ghcProxyCommit` and
    `ghcProxyClean`) drives ghc-proxy's `src/lib/account-routing.ts` and `src/clients/ghe-domain.ts` to generate:
    - `tests/Ghcp.CodecTests/Fixtures/AccountRouting/selection-oracle.json` — the 15 selection rows (13 parity rows
      plus the 2 `routing-idna-ascii` delta rows `bücher.localhost`, `%41.localhost`, marked `"delta"`);
    - `tests/Ghcp.CodecTests/Fixtures/GitHubEnterpriseDomain/ghe-oracle.json` — the 18 `normalizeGheDomain` rows
      (16 parity rows plus the 2 `routing-idna-ascii` delta rows `bücher.ghe.com`, `a%41.ghe.com`, marked
      `"delta"` with the ghcp message). Fixture roots mirror slices (`AccountRouting`, `GitHubEnterpriseDomain`);
      no `NamingGuard` allowlist entry is needed. No fixture root collides with another goal's.
  - `check-generators.ts` and `generators.check.json` prove each generator reaches the pinned ghc-proxy `src/`
    tree and each parser declares its mdast/GFM inputs; each probe writes a `*.manifest.json` listing the goal
    file, evidence file, pinned commit/clean flag and generated file SHA-256s.
- **Mock extension for isolation tests.** `MockUpstreamOptions` gains an optional ordered account list
  (`MockAccount { Name, GitHubToken, CopilotToken, ModelsBody?, Script? }`), empty by default so every existing
  mock test is byte-identical. With accounts configured, `/copilot_internal/v2/token` maps the request's
  `authorization: token <GitHubToken>` to that account's Copilot token and fails unknown GitHub tokens;
  every Copilot route validates the bearer against the account's Copilot token; `/models` serves that account's
  catalog (or `--models-body` when set); per-account scripted responses/hold gates are keyed by bearer so one
  account can 429/401/hold while the other succeeds; capture lines record the account name. `HostMockServer.StartAsync`
  accepts the account list; no CLI flag is required for the published smoke.
- **Smoke cases** (published binary, every tier-1 RID, using the existing single-account mock): three new checks
  named `Goal 0013 single-account migration and 421`,
  `Goal 0013 routing rejects process-wide credential overrides`, and
  `Goal 0013 GHE auth stores normalized domain`. They assert: migration writes the exact `accountRouting`
  object and leaves credential bytes unchanged; `Host: 127.0.0.1`, `Host: localhost`,
  `Host: default-account.localhost` serve 200 while an unknown `Host` (with and without `X-Forwarded-Host`) is 421
  with the exact body and no upstream call; routing plus `--github-token`/`--ghe-domain` exits 1 with ghc-proxy's
  messages; `auth --account work --ghe-domain Company.GHE.com --github-base-url <mock> --github-api-base-url <mock>`
  stores `gheDomain: "company.ghe.com"` beside the credential.

## Done when

**Shared clauses.**

> **Counts (R-COUNTS).** Counts come from TRX, never from console text.
> - One new `ci.yml` tier-1 step, after the 0007d step:
>   `dotnet fsi build.fsx trx-counts --capture --trx artifacts/counts/0013 --thresholds
>   docs/evidence/0013-multi-account-routing/count-thresholds.json`.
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
>   --report-trx --report-trx-filename <Class>.trx --results-directory artifacts/counts/0013/local`, parsed with
>   `XDocument` (namespace `http://microsoft.com/schemas/VisualStudio/TeamTest/2010`); the console is never
>   parsed.
> - **Thresholds are contract literals.** `probes/parse-count-thresholds.ts` (this goal's own probe root) parses
>   the one table under "Done when" whose header row is `Class | Project | Threshold | Composition`, fails unless
>   exactly one matches and the table is non-empty, and writes `probes/count-thresholds.oracle.json` as
>   `[{class, project, threshold}]`, listed in its manifest. `AccountRoutingThresholdsTests` (CodecTests, STJ, its
>   own `EvidenceRoot`) asserts that the committed
>   `docs/evidence/0013-multi-account-routing/count-thresholds.json` — the file the CI step reads — equals that
>   oracle entry for entry, so a lowered threshold in the committed file fails that test rather than being
>   recorded as a mutation.
> - Every threshold equals the number of cases its row enumerates. Every suite is a new class with a unique name;
>   no class, fixture root or probe path collides with 0007a/0007c/0007d/0009/0010a/0010b (or an earlier goal):
>   the pre-existing 0004 class `AccountRoutingTests` is left untouched and no new class starts with its exact
>   name plus extra characters (the filter's `classPattern` appends `*`). The six new `AccountRouting*` classes
>   (`AccountRoutingRuntimeTableTests`, `AccountRoutingRouteTests`, `AccountRoutingThresholdsTests`,
>   `AccountRoutingMutationPlanTests`, `AccountRoutingProvenanceTests`, `AccountRoutingSmokeExpectedTests`) are
>   mutually distinct and no row's `Class` is a strict prefix of another row's `Class`.
>
> **Self-test results (R-SELFTEST).** For each named case `N`,
> `dotnet fsi build.fsx self-test --filter N --json <path>` exits 0 and the JSON parses (STJ) to
> `{schema:1, cases:[…]}` with exactly one case named `N` and `passed = true`. A filter matching zero cases exits
> 1 and writes `cases: []` (proved by `cli.zero-match-filter`). Console text is never parsed, and no
> `selftest-expected.json` is added for this goal. No new harness self-test case is added: 0013 adds no harness
> rule, and every listed case already carries its plant (below); the new CI step and the new test/harness data are
> covered by existing `workflow-guard`/`naming-guard`/`slice-deps-guard`/`evidence-guard` cases.
>
> **Behavior must-fail.** Against `main` `758f4a12`, as commands whose judgement is a TRX, a smoke JSON artifact
> or a self-test artifact read with `XDocument`/STJ — never a guard's findings-only console text, and never a
> docs-only change (every command compiles or runs product code):
> - `dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -c Release -- --treenode-filter
>   "/*/*/AccountHostnameRouting*/*" --report-trx --report-trx-filename base-routing.trx --results-directory
>   artifacts/0013/base` exits 8 on `758f4a12` (verified 2026-12-26: `Zero tests ran`, TRX `Counters/@total = 0`
>   or no TRX); the same command on the head exits 0 with `@passed = 23`. `"/*/*/ConfigFileStore*/*"` likewise exits
>   8 there and reaches 25 on the head; `"/*/*/GheDomain*/*"` reaches 26; `"/*/*/AccountManagementTransaction*/*"`
>   reaches 17; `"/*/*/AccountManagementMutation*/*"` reaches 40.
> - `dotnet test tests/Ghcp.HostTests/Ghcp.HostTests.csproj -c Release -- --treenode-filter
>   "/*/*/AccountRoutingRoute*/*" --report-trx --report-trx-filename base-route.trx --results-directory
>   artifacts/0013/base` exits 8 on `758f4a12` (`@total = 0`); the same command on the head exits 0 with
>   `@passed = 17`. `"/*/*/MultiAccountIsolation*/*"`, `"/*/*/AccountMigrationStart*/*"` and `"/*/*/GheCommand*/*"`
>   likewise reach 14, 18 and 16 on the head.
> - **JSON artifact red:** `dotnet fsi build.fsx smoke --json artifacts/0013/base/smoke.json` on `758f4a12`
>   produces `{schema_version:1, rid, ok, checks:[{name,status,detail}]}` with **no** check named
>   `Goal 0013 single-account migration and 421`, `Goal 0013 routing rejects process-wide credential overrides` or
>   `Goal 0013 GHE auth stores normalized domain`; the read assertion (STJ over `checks[]`, all three present with
>   `status == "pass"`) is red on the base artifact and green on the head artifact. The producer command itself
>   exits 0 on the base because the old smoke checks still pass; the red judgement is the required check-name/status
>   assertion over `artifacts/0013/base/smoke.json`. This is deliberately not a guard `--json` (which would print
>   only unallowed findings and could look green on the base).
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
     `gate --group tests --no-publish`, the 0007a/0012/0007c/0007d/0013 capture steps, the two `self-test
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
   `probes/parse-count-thresholds.ts` parses:

   | Class | Project | Threshold | Composition |
   |---|---|---|---|
   | `AccountHostnameRoutingTests` | `Ghcp.CodecTests` | 23 | 8 compile cases (`CompileNormalizesAndMarksOnlyGithubTargets`, `CompileRejectsReservedM365AccountName`, `CompileRejectsMissingDefaultAccount`, `CompileRejectsHostnameForMissingAccount`, `CompileRequiresOneDedicatedHostnameForDefaultAccount`, `CompileRejectsTwoHostnamesForOneAccount`, `CompileAcceptsUnreferencedCredentialAccounts`, `CompileMarksReservedM365TargetKind`) + 15 `ResolveMatchesRoutingOracle` rows from `Fixtures/AccountRouting/selection-oracle.json` (base, 127.0.0.1, dedicated, uppercase dedicated, trailing-dot dedicated, uppercase/trailing-dot base, localhost under non-localhost base, unknown, IPv4, IPv6, bad-label, ends-in-number, bücher.localhost delta, %41.localhost delta, empty) |
   | `AccountRoutingRuntimeTableTests` | `Ghcp.CodecTests` | 6 | configure empty, missing default runtime, missing hostname runtime, publish new default/hostname, disable returns legacy default, replacement reuses unchanged runtime identity |
   | `ConfigFileStoreTests` | `Ghcp.CodecTests` | 25 | two-space/LF/no-trailing-newline; key order + append new; update in place; absent removes; `{}` after last removal; unknown lexemes/escapes preserved; integer-like key order preserved; duplicate collapse first-position-last-value; canonical `accountRouting` order; `m365` merge preserves unknown/untouched subkeys; `m365` null clears subkey; invalid `m365` merge leaves file; update exception leaves file; missing file fresh (no warning); empty/whitespace/BOM-only fresh; malformed JSON with failOnReadError throws; non-object with failOnReadError throws; unreadable with failOnReadError throws; malformed without failOnReadError warns+fresh; BOM stripped/not rewritten; invalid UTF-8 replaced; depth > 1024 read error; concurrent updates serialized; owner-only store + failed write leaves old bytes; update receives raw stored value/null |
   | `AccountManagementTransactionTests` | `Ghcp.CodecTests` | 17 | begin snapshots existing files; begin snapshots absent; begin refuses existing journal untouched; commit removes journal/clears ownership; commit without journal message; commit refuses foreign journal; rollback restores exact text/removes journal; rollback deletes absent files; rollback without journal message; recover restores exited owner; recover refuses live owner untouched; recover refuses unknown liveness; recover accepts v1 journal; recover false without journal; invalid journal JSON unchanged; invalid journal schema unchanged; partial-restore failure idempotent retry |
   | `AccountManagementMutationTests` | `Ghcp.CodecTests` | 40 | add: persists credential+routing in journal; publishes runtime table in journal; credential write failure rollback; routing write failure restores credential; commit failure rollback; rollback failure recovery message; existing account 409; existing hostname 409; base hostname 400; reserved m365 409; invalid name 400; invalid hostname 400; invalid GHE tenant 400; routing disabled 409. remove: persists credential+routing; credential write failure rollback; routing write failure restores credential; last account deletes credentials; active-account replacement first sorted; default account 409; only account 409; missing 404; refresh cleanup stopped after commit. default: persists+publishes; same default no-op; missing 404; routing disabled 409. bootstrap: persists base localhost/dedicated hostname; already enabled 409; hostname equals base 400; persist failure rollback. rebase: applies local change preserving concurrent unrelated; drops removed target hostnames; conflict on touched hostname; routing write conflict 409 message. errors/publish: unexpected wrapped 500 message; AccountManagementException propagates; failed mutation restores in-memory snapshot; in-journal publish replaces table; failed publish republishes previous |
   | `LegacyAccountMigrationTests` | `Ghcp.CodecTests` | 6 | prepare default account routing; prepare named account routing; prepare rejects zero/multiple accounts; prepare rejects incompatible account name; bootstrap persists accountRouting in journal + enables routing; bootstrap failure rolls back and keeps legacy mode |
   | `GheDomainTests` | `Ghcp.CodecTests` | 26 | 18 `normalizeGheDomain` rows from `Fixtures/GitHubEnterpriseDomain/ghe-oracle.json` (company bare, https, https uppercase trailing slash, padded, http scheme, path+query, port, userinfo, ghe.com, github.com, evil suffix, trailing dot, empty, spaces, bad host parse, bücher delta, a%41 delta, [::1]) + 8 behavior cases: apply promotes individual to enterprise; apply keeps business/enterprise; apply override normalizes and empty clears; build public defaults; build company domain; build normalizes input; build rejects invalid with normalize message; build rejects empty/malformed |
   | `AccountRoutingThresholdsTests` | `Ghcp.CodecTests` | 1 | committed `count-thresholds.json` equals parsed `count-thresholds.oracle.json` entry for entry |
   | `AccountRoutingMutationPlanTests` | `Ghcp.CodecTests` | 1 | every planned mutation id unique, `caught`, red+green logs exist (early return only while `mutation-plan.json` is absent) |
   | `AccountRoutingProvenanceTests` | `Ghcp.CodecTests` | 3 | fixture trees claimed exactly once with matching sha256; probe manifests list goal+evidence inputs, pinned commit/clean; generator closure reaches pinned ghc-proxy src and parsers declare mdast/GFM inputs |
   | `AccountRoutingSmokeExpectedTests` | `Ghcp.CodecTests` | 1 | the three 0013 smoke check names at `pass` (early return when `artifacts/smoke.json`/`GHCP_SMOKE_RESULTS` absent) |
   | `AccountRoutingRouteTests` | `Ghcp.HostTests` | 17 | loopback alias default; base hostname default; dedicated hostname selects account; unknown hostname 421 OpenAI; unknown on `/v1/messages` Anthropic; unknown on `/v1/messages/count_tokens` Anthropic; trailing-slash Messages path Anthropic; unknown host on unknown path is 421 not 404; unknown host on health/models/token/usage all 421; forwarded host ignored for selection and rejection; Host case/trailing-dot/port normalized; default change moves base+loopback not dedicated; legacy no-routing accepts any hostname; migrated single account serves loopback/base/dedicated; rejection no Retry-After and zero upstream; IPv6 loopback not aliased 421; rejection message quotes hostname as JSON string |
   | `MultiAccountIsolationTests` | `Ghcp.HostTests` | 14 | each account exchanges+sends its own tokens; each account loads/serves its own catalog; model resolution follows selected catalog; account cooldown does not block the other; queue slots partitioned; rate limit partitioned; 401 refresh only selected account; startup initializes each token+catalog once; selection fixed for in-flight request across default change; health reflects selected token+catalog; token endpoint returns selected Copilot token; removing account stops refresh keeps in-flight runtime; admission observers/snapshots per account; per-account GHE domain uses its own GitHub hosts |
   | `AccountMigrationStartTests` | `Ghcp.HostTests` | 18 | single account migrates+writes accountRouting; preserves other config keys+credential bytes; uses active account name+credential gheDomain; device-flow then migration writes default routing; multi-account warns+stays legacy; incompatible name warns+stays legacy; github-token flag skips migration with warning; github-token env skips migration with warning; ghe flag skips migration with warning; migration persistence failure exits 1+rolls back; startup recovers unfinished journal before config; refuses live-owner journal; recovers dead-owner journal then migrates; explicit routing requires credentials for referenced accounts; explicit routing refuses m365 target until 0019b; routing+github-token flag ghc-proxy message; routing+github-token env message; routing+ghe flag ghc-proxy message |
   | `GheCommandTests` | `Ghcp.HostTests` | 16 | start `--ghe-domain` derives URLs; start config `gheDomain` applies without flag; start empty flag clears configured domain; GHE promotes individual to enterprise and keeps business; `--github-token`+`--ghe-domain` allowed without routing; auth account domain beside credential; auth without account writes config gheDomain; auth empty clears stored domain+config; check-usage credential domain over config; check-usage config domain without credential; invalid `--ghe-domain` flag exits 2 with message; invalid config `gheDomain` exits 1 for start/auth/check-usage; stored domain change reauthenticates with warning; non-interactive stored domain change exits 2; routed account uses credential domain and ignores config gheDomain; routed invalid credential domain fails start |

   **AOT parity.** The CodecTests `@total` and `@passed` from the JIT TRX equal those from the TRX the AOT
   executable writes under `test --aot`, on every tier-1 RID the matrix runs. All suites above are platform-neutral
   (no Windows-only cases); every Codec suite is CodecTests and the four route/isolation/migration/GHE suites are
   HostTests. Codec total 149; Host total 65.
4. **Behavior checks behind the counts.**
   - Every routing selection row asserts the exact compiled `defaultAccount`/`account` identity; the delta rows
     assert `null` for the ASCII fallback while the fixture keeps `"delta": "routing-idna-ascii"`, and every
     other row equals ghc-proxy's result from the pinned probe.
   - 421 route tests assert status, exact body JSON (envelope and message), absence of `Retry-After`, zero mock
     upstream requests, no guard/approval prompt and the read-body-before-421 ordering (a body stream that would
     fail if read must not be read). Forwarded-host tests send both `Host` and `X-Forwarded-Host` (both
     directions). Anthropic envelope rows cover exact `/v1/messages`, `/v1/messages/`, `/v1/messages/count_tokens`;
     OpenAI covers `/`, `/v1/messages//`, unknown path and `/health` etc.
   - Per-account isolation asserts wire details: each account's Copilot bearer appears only on that account's
     upstream requests; mock token exchange counts per GitHub token; catalog body differs per `/models`; A's 429
     with `Retry-After` yields A's local 429 while B succeeds immediately; with `upstreamQueueConcurrency=1` and A's
     stream held, B completes and A's second request stays queued until release; per-account rate limiting with
     `--rate-limit`; A's 401 refreshes only A and B's bearer stays; removing A keeps an in-flight A request on A's
     token while new default requests use B; per-account admission observer logs are disjoint.
   - Transaction tests drive a fake `IOwnerOnlyFileStore` with scripted failures at each write/delete step and a
     fake `IProcessLiveness`; they assert exact bytes restored (including BOM and trailing newline of
     `credentials.json` vs none in `config.json`), journal absent/left in place per step, ownership map cleared,
     and exact exception messages/statuses. Registry mutation tests use a real temp directory behind the fake
     store and assert config/credentials bytes, journal presence during steps, rethrow/rollback, 409 conflict,
     in-memory snapshot restore and runtime table publication.
   - Migration start tests run `StartCommand`/`GhcpCli` with a temp `GHCP_HOME`, fake environment and loopback mock;
     they assert the exact `config.json` bytes (other keys preserved), unchanged credential bytes, warnings on
     multi-account/override/incompatible-name paths, no write on unavailable migration, recovery-before-read, and
     exit codes/messages.
   - GHE tests assert normalized rows/messages, `applyGheDomain` promotion (business unchanged), URL derivation,
     actual request hosts through a recording handler/mock (`https://api.company.ghe.com/...` and
     `https://company.ghe.com/...` when no override; override wins when configured), auth persistence,
     `--ghe-domain ""` clearing, and the stored-domain-change warning/re-auth.
   - `ConfigFileStore` tests assert exact output bytes (not parsed equality) for indent, no trailing newline, key
     order, escapes/lexemes, duplicate collapse, `{}` on last removal, m365 merge order/property removal, and
     unchanged file bytes on every error path; the concurrency test launches overlapping updates and asserts no
     lost write.
5. **Test quality (binding).** One mutation id per right-hand-column entry below, 32 in total, all `caught`
   (no `not run` row: every target is under `src/`/`tests/`, the only roots `EvidenceResults.mutationPathAllowed`
   admits). Ids are `r01`-`r05`, `i01`-`i05`, `t01`-`t05`, `m01`-`m05`, `g01`-`g05`, `c01`-`c07`.

   | Area | Proof tests (inputs) | Mutation each must catch |
   |---|---|---|
   | Selection and 421 | `AccountHostnameRoutingTests` oracle + compile cases; `AccountRoutingRouteTests` 421/dialect/forwarded/default-change cases | **r01** drop the `127.0.0.1` default alias in `resolveAccountName`; **r02** skip `DnsHostname` normalization in selection (lowercase/trailing-dot rows); **r03** return 404 instead of 421 in the rejection response; **r04** always emit the OpenAI envelope (no Anthropic path branch); **r05** use `X-Forwarded-Host` ahead of `Host` in the selection middleware |
   | Per-account isolation | `MultiAccountIsolationTests` token/catalog/cooldown/queue/rate-limit/refresh/in-flight selections; `AccountRoutingRuntimeTableTests` | **i01** share one `CopilotBearerSource` across runtimes in the runtime table; **i02** share one `ModelCatalog` across runtimes; **i03** share one `UpstreamAdmissionQueue` across runtimes; **i04** share one `RequestRateLimiter` across runtime guard chains; **i05** make `AccountRuntimeAccessor.Current` return the default runtime instead of the request-scoped one |
   | Transaction and journal rollback | `AccountManagementTransactionTests` begin/commit/rollback/recover/fault cases; `AccountManagementMutationTests` rollback/failure cases | **t01** skip restoring the credentials snapshot in recovery/rollback; **t02** overwrite an existing journal instead of create-if-absent in `begin`; **t03** skip the ownership check in `commit`; **t04** skip `IProcessLiveness` in `recover` (allow live-owner recovery); **t05** swallow a rollback failure instead of throwing the recovery message |
   | Legacy migration | `LegacyAccountMigrationTests` prepare/bootstrap; `AccountMigrationStartTests` migration/warning/rollback cases | **m01** accept a multi-account store in `prepareLegacySingleAccountRoutingMigration`; **m02** use `default.localhost` (or `127.0.0.1`) instead of `default-account.localhost`/`localhost` in the migration plan; **m03** use the first sorted account instead of `activeAccount` as the migrated default; **m04** run migration when `--github-token`/`GHCP_GITHUB_TOKEN`/`--ghe-domain` is present; **m05** catch and continue after a bootstrap persistence failure instead of rolling back and failing startup |
   | GHE derivation and rejection | `GheDomainTests` normalize/apply/build cases; `GheCommandTests` rejection/derivation/persistence cases | **g01** drop the `domain == "ghe.com"` guard (accept bare `ghe.com`); **g02** derive `https://<domain>` as the API base instead of `https://api.<domain>`; **g03** omit individual->enterprise promotion in `applyGheDomain`; **g04** remove the `--ghe-domain`+`accountRouting` rejection (or change its message); **g05** drop the ASCII fallback (accept `bücher.ghe.com`/`a%41.ghe.com`) or change the invalid-domain message |
   | `ConfigFileStore` semantics | `ConfigFileStoreTests` exact-byte/order/merge/error/concurrency cases; `AccountManagementMutationTests` m365/routing persistence | **c01** append a trailing newline to the written config; **c02** append new keys at the start or reorder existing keys; **c03** write `null` for an absent update instead of removing the key; **c04** ignore `failOnReadError` and start fresh on every read error; **c05** parse the stored `m365` object through the typed schema so unknown sub-keys (`authBackends`) are dropped on merge; **c06** re-serialize unknown top-level values through `JsonNode`/`JsJsonWriter`, normalizing lexemes/escapes; **c07** remove the per-path in-process write gate so concurrent updates lose writes |

   **How the table is judged.** `probes/parse-mutation-plan.ts` parses this table and the evidence mutation table
   with mdast + GFM and writes `probes/mutation-plan.json` as `[{area, entry, id, result}]`; `result` is derived
   from the evidence row (`red` plus both logs => `caught`; `not run` only with a stated reason), never copied from
   a hardcoded value. `AccountRoutingMutationPlanTests` (STJ, its own `EvidenceRoot`) asserts every entry has an
   id, ids are unique, every result is `caught`, and both logs exist; it returns early only while the plan file is
   absent (non-final commits). Mutate the copy production executes (slice source files, `ConfigFileStore`,
   `AccountRouting` middleware/table, `AccountManagementTransaction`/registry, `GheDomainNormalizer`), never tests
   or fixtures. `not run` may not exceed 10% of the table.
6. **Evidence (0002c/0002e layout).** `docs/evidence/0013-multi-account-routing.md` plus its directory
   `docs/evidence/0013-multi-account-routing/`; `evidence-guard` passes over it. No `evidence-clauses` receipt is
   used by this goal, and no other goal's evidence tree is edited.
   - Mutations, one id per test-quality mutation: `<id>.json`
     (`{schema:2, commit, command, mutation:{path,line,old,new}, restored:{path,line}}`) and
     `<id>.{red,green}.trx` logs; recorded only on committed SHAs that are ancestors of `HEAD`
     (`git merge-base --is-ancestor`, exit code only), one mutation per run, the mutated line restored before the
     green run. The `Mutation` cell carries the exact `<path>:<line>` code span; the `Test` cell is the TRX class
     and display name. The evidence table is under `## Mutation proofs` with
     `| Id | Mutation | Test | Red log | Green log | Result |`; each result is `red` (the guard maps it to
     `caught` in the plan).
   - Judging artifacts: `gate.json`, `smoke.json` with the three 0013 checks, `count-thresholds.json` with its
     probe oracle, `filtered-counts-*` contents under `artifacts/counts/0013/<project>/<rid>/`, the base-red
     outputs under `artifacts/0013/base/` (TRX for the exit-8 commands and `smoke.json`), `mutations/`, and
     `probes/` with its manifests and extracted JSON. The base-red smoke artifact is cited with the check-name
     assertion; the base TRX commands record exit 8 / `@total = 0`.
   - Design edits of the implementation PR are committed before the evidence-only commits; no pass condition is
     satisfied by a docs-only commit.
   - **Merge.** Squash title `feat: Goal 0013 Multi-account hostname routing, GHE Cloud and account registry (#N)`;
     `Done` becomes the first word of `Status:` and of the `docs/design.md` goal-table cell for 0013;
     `0013-multi-account-routing` is appended to `.harness/evidence-frozen.txt`.
7. **Constraints that must hold.** Legacy single-account behavior without `accountRouting`/`gheDomain` stays
   byte-identical (same origin precedence, banner, routes, smoke checks, 0001-0019a behavior) except the migrated
   single-account routing converting the store at startup as section E specifies and the banner URL using
   `localhost`; every existing smoke/unit/fixture result stays green or is updated only where this goal replaces a
   0013 refusal pin (listed in Starting point). No second account-name/hostname normalizer; no second config
   reader/writer; no new HTTP routes; no `OperatingSystem.Is*` outside `Platform/`; no new package; no changes to
   `UpstreamAdmissionQueue`, `UpstreamDispatcher` recovery semantics, `RequestGuardChain` semantics or any
   translator/wire adapter beyond constructor/runtime access (0012's observers and schedules stay unchanged).
8. **Failure control.**
   - Stop and report before code if: the pinned ghc-proxy checkout cannot be pinned clean at `ee0b3d56`; a probe
     table cannot be regenerated; a journal recovery/rollback case cannot be made deterministic without a real
     cross-process crash; a GHE `.ghe.com` URL cannot be tested without loopback; or the runtime isolation
     refactor would require changing 0012's admission/recovery behavior (it must only select the per-account
     queue/dispatcher).
   - Oracle/probe disagreement: the pinned oracle wins; where ghcp's recorded delta applies
     (`routing-idna-ascii`, `config-write-lexemes`, `config-m365-merge`, `cli-usage-exit`, `m365-routing-pending`),
     the delta row and test carry it; never loosen an assertion to fit.
   - Never leave loopback; no live probe; never log tokens, secrets or prompts.
   - Rows are never thinned to fit the window. If the run overruns, stop and report what is done and what is left.
9. **Size.** **Honest single-goal estimate: 16.25 h, which exceeds the ~12 h rule. No waiver is assumed.**
   Components:

   | Work | Hours |
   |---|---|
   | A. `ConfigFileStore` writer (lexeme/order preservation, m365 raw merge, exact bytes, error paths, snapshot) + 25 cases | 2.0 |
   | B. `GitHubEnterpriseDomain` slice + `start`/`auth`/`check-usage` GHE precedence, persistence, domain-change re-auth + 26 Codec + 16 Host cases | 3.25 |
   | C. `AccountRouting` compile/resolve, runtime table/accessor, startup selection, 421 middleware/dialects + 23+6 Codec + 17 Host cases | 2.75 |
   | D. Per-account runtime partitioning (bearer, catalog, queue, dispatcher, rate limiter, handlers/runners through the accessor) + 14 Host cases | 3.0 |
   | E. `AccountManagementTransaction` journal, recovery, liveness seam, `IOwnerOnlyFileStore` if-absent + 17 cases | 2.0 |
   | F. `AccountRegistry` mutations/rebase/errors/publish + `LegacyAccountMigration` + 40+6 Codec + 18 Host cases | 2.25 |
   | G. Probes/oracle generator/fixtures, 4 evidence tests, count thresholds, smoke mock helpers | 0.75 |
   | H. Smoke cases, `ci.yml` step, timeout-policy/test list edits, import regression, design docs, gate/AOT, evidence assembly | 0.75 |
   | I. 32 mutation ids with red/green TRX logs | 0.75 |
   | **Total** | **16.25** |

   **Proposed split seam (natural and self-contained; no waiver).** Split at the boundary between explicit
   hostname routing/partitioning and account persistence/GHE:
   - **`0013a` — Multi-account hostname routing and per-target isolation (~8.0 h).** Sections A's new slice
     types (except `ConfigFileStore`), C, B, plus scope H's mock extension/smoke routing check, probes for the
     routing oracle, its mutation rows (`r*`, `i*`), design edits for routing/421/slice-map and parity rows. No
     file writes, no journal, no migration, no GHE; keeps 0004's `gheDomain` refusal and refuses a credential with
     `gheDomain` (`GHE accounts need Goal 0013b`); explicit `accountRouting` config is required, `--github-token`/
     `GHCP_GITHUB_TOKEN` with it rejected. Ends with `accountRouting` multi-account serving, 421, and isolation
     green on every tier-1 RID.
   - **`0013b` — Account registry, legacy migration and GHE Cloud (~8.25 h; prerequisite 0013a).** Sections A's
     `ConfigFileStore`, D, E, F, G's config/GHE fixtures, mock account persistence needs, and the remaining smoke
     checks, mutation rows (`t*`, `m*`, `g*`, `c*`), design edits for security/config/parity/slice-map. Ends with
     migration, journal recovery/rollback, GHE accepted and 0004's refusals removed.
   Each half is <= 12 h (8.0 + 8.25 = 16.25), leaves no dead code, and has its own behavioral must-fail
   (`0013a`: routing/isolation filters + routing smoke check; `0013b`: ConfigFileStore/journal/migration/GHE
   filters + GHE smoke check). Because this stage may change only `goals/0013-multi-account-routing.md`, the
   contract keeps the combined Done when above; if the coordinator accepts the split, the next stage splits this
   file into `goals/0013a-*.md` and `goals/0013b-*.md` with the same tables partitioned. Forcing one 16.25 h goal
   requires an explicit owner waiver.

## Out of scope

- Dashboard account UI (0018) and the dashboard account HTTP API (0016): 0013 lands the registry mutations and
  snapshot they consume, no HTTP route. The device-auth add-account session orchestration (ghc-proxy
  `AccountManager.beginAddAccount`/`completeAuthenticationSession`) is 0016 as well.
- M365 goals 0019/0019a/0019b, `--upstream m365`, `--msc-auth-account`, `m365.*` binding, the M365 target runtime
  and its dashboard API; multi-account routing of the M365 target (0019b). 0013 only reserves the `m365` name and
  refuses a routing that selects it.
- Responses emulator local state (0015); per-account `RequestActivity`/dashboard projections (0016).
- Benchmark work (`bench macro`/`compare`/`report`, thresholds, 0022-0024); 0007b corpus and corpus guard; 0009/
  0010a/0010b translation cells.
- Changing 0012's admission/recovery/guard semantics, 0005/0006/0008 shaping, `ErrorDialect` (421 reuses its
  path rule), or the error dialect envelopes for existing routes.
- Any CLI subcommand other than adding `--ghe-domain/--ghe` to `start` and `auth`; `debug`/`selfcheck` (0021);
  release/distribution (0021); container image `GH_TOKEN`/entrypoint (P2).

## Design-doc edits the implementation PR makes (same PR)

This activation PR changes only `goals/0013-multi-account-routing.md`; `docs/design.md`'s goal-table cell stays
`Provisional` until merge so the lifecycle check sees a non-`Done` file and a non-`Done` cell.

- **security.md**: token origins (per-account credential origin; `GHCP_GITHUB_TOKEN` and `--github-token` rejected
  when `accountRouting` is configured; legacy precedence unchanged); hostname routing rejects unknown `Host` values
  with 421 before any route/guard/body read and ignores forwarded-host headers; owner-only `0600`/DACL journal
  `account-management-transaction.json` created atomically if absent, recovered at `start` before config, live/
  unknown owner refused, invalid journal fails closed; `gheDomain` per-credential storage and base-URL override
  precedence; routed accounts keep `--show-token` off.
- **parity-matrix.md**:
  - rows: unknown hostname 421 (status 0013); hostname account selection, default/`127.0.0.1`/dedicated `*.localhost`
    (0013); account management transaction/journal + legacy single-account migration (0013); GHE Cloud domain
    (`--ghe-domain`/`--ghe`, `gheDomain`, per-account credentials, `start`/`auth` flags) (0013); `config.json` row
    (writer landed, unknown keys preserved, `accountRouting`/`gheDomain` now applied, refusals removed);
    `start` flags row (`--ghe-domain/--ghe` split from 0019b); `auth` row (`--ghe-domain/--ghe`); `import-ghc-proxy`
    row (copies `accountRouting`/`gheDomain` unchanged); status-code table gains a 421 row with both dialect
    envelopes and the exact message.
  - deltas: new `config-write-lexemes` (none), `config-m365-merge` (none), `m365-routing-pending` (none; removed by
    0019b); extend `routing-idna-ascii` to GHE hostname normalization; note `cli-usage-exit` covers invalid
    `--ghe-domain` exit 2. No `bench/scenarios/known-deltas.json` entry is due (all new deltas are bytes `none`);
    no `DeltaIds` fixture allowlist change is needed unless a fixture carries a `deltas` entry (fixtures carry
    `delta` strings only).
- **slice-map.md + `.harness/slice-dependencies.txt`**: new slices `AccountRouting`, `AccountRegistry`,
  `GitHubEnterpriseDomain`; `GhcpConfiguration` gains `ConfigFileStore`; `Platform` gains `IProcessLiveness` and
  `IOwnerOnlyFileStore.TryWriteAtomicallyIfAbsentAsync`; `Hosting` owns the selection middleware and the runtime
  table; the runtime types and the rows of section A; `slice-map.md:172` names `AccountRouting`'s `AccountRuntime`.
- **design.md** (implementation PR, at merge): goal-table cell for 0013 becomes `Done` with first word `Done`; D11
  removes the "refused until Goal 0013" clause for `accountRouting`/`gheDomain` and records the per-account
  credential origin/GHE rule. D9 token encoding unchanged (journal text snapshot is not a token change).
- **harness-and-ci.md**: 0013 smoke cases, 0013 capture step, the new `IOwnerOnlyFileStore` create-if-absent and
  `IProcessLiveness` seams, and the 0013 evidence layout (R-COUNTS/R-SELFTEST/no receipt); no new guard.
- **goals/0004**: only the out-of-scope writer line and the "refused until 0013" wording are superseded by this
  goal in the same implementation PR; 0004's reader contract is unchanged.

## Change log

- **r1 (2026-12-26, contract lane).** Replaces the 43-line Provisional stub with a self-contained activatable
  contract. Reference path corrected to `src/lib/config.ts:241-310` (no `src/state/config.ts`; m365 merge
  `:289-295`). Decisions where the stub/docs/reference were ambiguous:
  1. **Open item (a):** unknown/unmodified config values keep raw JSON lexemes, escapes and member order; only the
     updated key is re-serialized (2-space, LF, no trailing newline). New delta `config-write-lexemes`.
     Duplicate top-level keys collapse last-wins at first position. Invalid UTF-8 follows Node's replacement
     decode (same observable result).
  2. **Open item (b):** `m365` updates merge over the raw stored object, preserving unknown sub-keys
     (`authBackends`) and untouched known keys (`upn`); a `null` property removes that sub-key (ghc-proxy's
     `account: null` clear); known fields validate with the 0004 parser; absent removes the whole key. New delta
     `config-m365-merge`.
  3. **Journal schema:** kept ghc-proxy's v2/v1 text snapshot shape (2-space + trailing newline for the journal,
     no trailing newline for config, trailing newline for credentials); owner liveness behind a `Platform`
     `IProcessLiveness` seam; exclusive journal create added to `IOwnerOnlyFileStore`; recovery at `start` only.
  4. **Process-wide token origins with routing:** `--github-token` uses ghc-proxy's exact rejection; ghcp-only
     `GHCP_GITHUB_TOKEN` gets the same rejection/migration-skip with its name substituted.
  5. **GHE:** URL scheme ignored (hostname parsed, `.ghe.com` suffix required, `ghe.com` rejected); non-ASCII/
     percent host fails under the ASCII fallback with `Invalid GHE domain: <trimmed>` (delta
     `routing-idna-ascii` extended); invalid CLI flag exits 2 (`cli-usage-exit`), invalid config value exits 1;
     ghcp's process-wide base-URL overrides take precedence over derived GHE URLs (documented in scope and
     security.md); GHE promotes only `individual` to `enterprise`; routed accounts ignore config `gheDomain` and
     keep `showToken` off.
  6. **Startup/registry boundary:** `AccountRegistry` lands routing/credential mutations and the journal now; the
     device-auth session and dashboard HTTP routes are 0016; `auth` CLI does not use the journal (ghc-proxy
     parity); `m365` target routing is refused until 0019b (`m365-routing-pending`).
  7. **Per-account isolation architecture:** request-scoped `AccountRuntime` through an accessor; per-runtime
     bearer source, catalog, admission queue, dispatcher, rate limiter, resolver/runner; shared manual gate and
     stateless config; runtime table swap keeps in-flight requests and stops removed refresh loops.
  8. **R-SELFTEST:** no new harness rule/case is added; the literal eight-case list and its plants are given,
     checked per name via `self-test --filter N --json`; the JSON must-fail uses the smoke JSON artifact (the
     producer exits 0 on base; the required check-name/status assertion is red), while the TRX commands exit 8 on
     `758f4a12` (verified on this worktree for `AccountHostnameRouting*`).
  9. **Size:** honest single-goal estimate is 16.25 h (> 12 h, no waiver assumed); a two-goal seam
     (`0013a` ~8.0 h routing/isolation, `0013b` ~8.25 h persistence/migration/GHE) is proposed in section 9.
