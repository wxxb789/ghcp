# 0013b - Account registry, ConfigFileStore, legacy migration and GHE Cloud

Status: Ready (2026-12-26, contract lane r5 after review r3)

Prerequisite: **0013a merged**, plus 0009 merged (`fa372972`) and the merged goals 0012, 0003, 0004 and 0019/0019a
listed below.

**Split and ordering.** Split from the former 0013 (2026-12-26) under the 12 h ceiling with no waiver: 0013a is the
hostname-routing and per-target-isolation half (~9.0 h); 0013b is this account-persistence and GHE half (~11.0 h;
the r3 estimate was 10.0 h).
Ordering: **0013a first, then 0013b**, because 0013b truly needs 0013a merged. Its `AccountRegistry` mutations,
legacy single-account migration and GHE per-account runtime build all
consume 0013a's `AccountRouting` types (`CompiledAccountRouting`, `AccountRoutingCompiler`, `AccountRuntime`,
`AccountRuntimeTable`, `AccountRuntimeAccessor`), the routed startup selection in `StartCommand` and the hosting
wiring. 0013a needs none of 0013b and merges alone; 0013b adds no dead code or temporary pin: the Platform seams
(`IProcessLiveness`, `IOwnerOnlyFileStore.TryWriteAtomicallyIfAbsentAsync`) land here where the journal and recovery
first use them, `ConfigFileStore` lands in `GhcpConfiguration` where 0004 deferred it, and `AccountRegistry` and
`GitHubEnterpriseDomain` are created where production uses them. Per the P2-1 owner ruling (Option A), the
`AccountRegistry` add/remove/default mutations (27 registry-mutation cases, now in 0016's
`DashboardAccountMutationTests`), their registry snapshot, the `GitHubTokenStore` create-only/remove-account
operations and their 400/500 messages move to 0016, along with the dashboard `bootstrapRouting` guard branches (the
three branches unreachable from 0013b's startup caller), the mutation serialization queue and the in-journal table
publish/republish; the
`ConfigFileStore` `m365` merge (3 `ConfigFileStoreTests` rows and the moved `m365`-merge mutation, r2's `c05`), the
M365 `persistOrFail` messages and the M365 target methods move to 0019b. 0013b ships only code with a production
caller: journal/registry
bootstrap and rollback used by migration, GHE used by `start`/`auth`/`check-usage`, `ConfigFileStore` used by
migration, `auth` and the legacy unnamed device-flow persistence (`start`/`check-usage` origin and `start`
domain-change re-auth), and the Platform seams used by the journal. 0013a's `m365-routing-pending` refusal stays
unchanged. Case split (former 214 = 149 Codec + 65 Host, exact sums): merged 0013a (PR #38) is 33 Codec + 37
Host = 70 (verified against `docs/evidence/0013a-multi-account-routing/count-thresholds.json`); 0013b 89 Codec +
39 Host = 128; total 122 Codec + 76 Host = 198 (the former 6 evidence cases become 3 per half:
thresholds equality, mutation-plan judgment, and provenance plus smoke-check assertion). Relative to r4 (0013b
91 Codec + 36 Host), r5 moved two Codec `AccountManagementMutationTests` rows to 0016 (`already enabled 409` and
`hostname equals base 400`, now in `DashboardAccountMutationTests`) and added three Host `GheCommandTests` rows for
legacy unnamed device-flow persistence (`start` origin with config `gheDomain`, `start` stored-domain-change
re-auth, `check-usage` origin), so 0013b is 89 Codec + 39 Host = 128 and the grand total is 198.

**Prerequisites, stated as they are today.**

- **0013a merged:** the `AccountRouting` slice and compiler/resolver, the hostname selection + 421 middleware, the
  request-scoped `AccountRuntime` with per-account bearer/catalog/queue/dispatcher/rate-limiter partitioning, the
  process-wide `AccountRuntimeTable`/`AccountRuntimeAccessor`, routed startup selection with the
  `--github-token`/`GHCP_GITHUB_TOKEN` rejections, the routed-credential `gheDomain` refusal and the `m365`
  pending-0019b refusal, the multi-account mock extension and the two 0013a smoke checks. 0013b extends that
  routed startup with `--ghe-domain` rejection, credential `gheDomain` URL/type handling (replacing 0013a's routed
  refusal), journal recovery and migration; it does not duplicate or redefine 0013a types.
- **0012 merged** (`28eb2963`, PR #22): admission queue, cooldown scopes, recovery policy, `UpstreamDispatcher`
  exchange loop, `RequestGuardChain` (rate limiter + manual gate), `FakeTimeProvider` seams, `trx-counts`,
  `self-test --json`, `evidence-guard` and the 0012 evidence layout this goal extends.
- **0003 merged** (PR #8): `GitHubTokenStore` (canonical Base64 `credentials.json`, owner-only atomic writes,
  `gheDomain` kept per account), `GitHubDeviceFlow`, `CopilotTokenExchange`, `GhcProxyImport`. 0013b adds no
  credential operation to that slice; the create-only and remove-account operations land in 0016 with their
  callers.
- **0004 merged** (PR #9): `GhcpConfiguration` reader (`ConfigFileReader`, `GhcpConfigFile`,
  `GhcpConfigKeyRegistry`, `AccountRoutingSchema`, `AccountRoutingConfig`, `DnsHostname`, `M365Config`,
  `M365EndpointSchema`, `GhcpOptionsResolver`), `ModelCatalog`, operator routes, env proxy. 0004 explicitly deferred
  the `config.json` writer (`ConfigFileStore`) to 0013 (`goals/0004-config-catalog-operator-routes.md:46,422`).
- **0019 and 0019a merged** (PR #13 for 0019a): `M365BrokerCredential`, `M365Command`, `IM365TokenBroker` and the
  M365 config-validation rules. 0019b (the M365 route target) is **not** merged; its `ConfigFileStore` `m365` merge,
  `persistOrFail` messages (`Could not update the M365 target.`, `Could not register the M365 target.`) and M365
  target methods stay in 0019b (moved out of 0013b by P2-1), so 0013b touches no M365 config write.
- **0009 merged** (`fa372972`, PR #34), not a dependency: 0013b touches no translator, corpus, Messages/Responses or
  Chat cell, and no suite, fixture or probe name of 0007a/0007c/0007d/0009/0010a/0010b.
- **Not merged and not prerequisites:** PR #28 (Goal 0007b) and the 0010a/0010b split of Goal 0010. Its new classes
  use the distinct prefixes
  `ConfigFileStore`, `AccountManagementTransaction`, `AccountManagementMutation`, `LegacyAccountMigration`,
  `GheDomain`, `AccountRegistryThresholds`, `AccountRegistryMutationPlan`, `AccountRegistryProvenance`,
  `AccountMigrationStart`, `GheCommand`, `OwnerOnlyCreateIfAbsent`, `ProcessLiveness`; its evidence stem and probe
  root are `0013b-account-registry-ghe`.
- **Base:** `main` `fa372972` ("feat: Goal 0009 Messages and Responses translation through the IR (#34)") or the
  0013a merge commit for the base-red proofs (both are red on every 0013b filter and smoke check below; 0013a adds
  no `0013b`-named class or smoke check); the evidence base is the actual merge-base. Worktree
  `Q:/repos/ghcp-wt/g0013b` (or a new worktree), branch `feat/0013b-account-registry-ghe`, cut from `main` after
  0013a merges; no stacking.

**Pinned reference.** ghc-proxy at `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` (clean checkout at
`Q:/.tools/temp/ghc-proxy-ee0b3d56`, verified 2026-12-26). Every rule, message and threshold below cites that
commit. Path correction against the Provisional stub: there is no `src/state/config.ts`; the config writer and the
`m365` merge live at `src/lib/config.ts:241-310` (merge at `:289-295`). The stub's line citation is therefore
`src/lib/config.ts:241-310`.

## Why

ghc-proxy serves several GitHub accounts side by side on one listener and persists account/routing changes only
through crash-safe account-management transactions with a journal, migrates a legacy single-account store
automatically, and supports GitHub Enterprise Cloud (`gheDomain`). On `main` `fa372972` (and after 0013a alone) ghcp
has no config writer, no transaction journal, no account registry and no legacy migration, and refuses a non-empty
`gheDomain` in config or a stored credential (0004/0003 refusals). Without this goal, `import-ghc-proxy` of a real
ghc-proxy profile can import `accountRouting`/`gheDomain` files that `ghcp start` then refuses, a legacy
single-account store cannot be migrated to named-account routing, and users cannot move to GHE. (The account
registry add/remove/default mutations and credential create/remove operations are 0016's; the `m365` config merge
is 0019b's.)

## Starting point (`main` `fa372972`, plus 0013a merged)

- After 0013a merged, explicit `accountRouting` serves multi-account on one listener with hostname selection and
  421, per-target runtimes and the process-wide `AccountRuntimeTable`/`AccountRuntimeAccessor`; legacy processes
  without `accountRouting` keep the single-account origin unchanged (no migration yet).
- A non-empty `gheDomain` is refused by `start`, `auth` and `check-usage` with `config.json gheDomain needs Goal 0013`
  (`StartCommand.cs:454-457`, `AuthCommand.cs:137-141`, `CheckUsageCommand.cs:84-88`); a stored credential with
  `gheDomain` is refused with `GHE accounts need Goal 0013` (`StartCommand.cs:509-512`, and on every routed
  credential per 0013a). `--ghe-domain`/`--ghe` does not exist on `start` or `auth`.
- `IOwnerOnlyFileStore` (`Platform/IOwnerOnlyFileStore.cs`) offers `ReadAllBytesAsync` and replace-only
  `WriteAtomicallyAsync`. It has no atomic create-if-absent operation, which transaction begin needs, and there is no
  `IProcessLiveness`.
- `GitHubTokenStore.SaveAccountAsync` writes `credentials.json` atomically with a 2-space indent, LF and a trailing
  newline (`GitHubTokenStore.cs:448-456`); it has no remove-account or create-only operation (those land in 0016).
  `GhcpConfigFile` is read-only; there is no config writer, no transaction journal, no recovery and no
  `AccountRegistry`.
- `GitHubDeviceFlowClient`/`CopilotTokenExchanger` take URLs from resolvers, so GHE URLs can be supplied per account
  once `GitHubEnterpriseDomain` exists; 0013a's `AccountRuntime` exposes the per-account GitHub API base and account
  type that 0013b extends with `gheDomain` derivation and promotion.
- `StartCommand.ResolveOriginAsync` reads one active credential and one process-wide `--github-token`/
  `GHCP_GITHUB_TOKEN` origin; 0013b adds `--ghe-domain`/`--ghe` precedence, domain-change re-authentication, journal
  recovery before reading config, and legacy migration.
- `GhcProxyImport` (`GhcProxyImporter.cs:55-112`) already copies `config.json` byte-identical and re-encodes each
  credential preserving `gheDomain` and unknown fields; 0013b adds **no importer code change** unless a divergence
  appears, and extends the existing `GhcProxyImportTests` source config with an `accountRouting` object to assert
  the copied bytes and that the imported store starts routed (no new suite). `ghcp` still never reads ghc-proxy's
  directory.
- Existing tests pinning 0013b refusals and to be rewritten in the implementation PR (mutable contract pins, never
  re-pinned): `ConfigCommandTests.StartAndAuthRefuseANonEmptyGheDomain`,
  `ConfigCommandTests.AnEmptyGheDomainIsAccepted` (now `start` proceeds with empty `gheDomain`), `CheckUsageCommandTests.AConfigGheDomainExitsOne`,
  `CheckUsageCommandTests.AStoredGheAccountExitsOne`, `TokenOriginTests.ActiveAccountWithGheDomainIsRefused`, and
  `Smoke.fs`'s `Goal 0004 config hard failures` `gheDomain needs Goal 0013` arm. `ConfigCommandTests.AuthIgnoresValidAccountRouting`
  keeps ignoring routing (now with GHE applied). 0013a already replaced the `accountRouting` refusal pins
  (`ConfigCommandTests.StartRefusesValidAccountRoutingUntilGoal0013`, `GhcpCliTests`).

## Scope

### A. Shared types, slice partition, `ConfigFileStore` move and Platform seams

- **Ownership stays exactly one type one home; never duplicate a type across slices.**
  - `GhcpConfiguration` (0004) keeps `ConfigFileReader`, `GhcpConfigFile`, `GhcpConfigKeyRegistry`,
    `AccountRoutingConfig`, `AccountRoutingSchema`, `AccountRoutingName`, `DnsHostname`, `M365Config`,
    `M365EndpointSchema`, `GhcpOptions*`. 0013b **moves the deferred writer into the same slice**: new
    `ConfigFileStore` and `ConfigFileStoreException` in `GhcpConfiguration` (the type `slice-map.md:140` already
    lists as `ConfigFileStore (writer, 0013b; m365 merge 0019b)`), plus its tests under
    `tests/Ghcp.CodecTests/Fixtures/GhcpConfiguration/`
    or inline. 0013b does not edit 0004's reader behavior except where this goal explicitly applies the keys.
    `AccountRoutingConfig.Hostnames` enumeration order is the 0013a contract.
  - `GitHubTokenStore` (0003) keeps `GitHubAccountName`, `GitHubTokenStore`, `GitHubCredentialSnapshot`,
    `GitHubTokenCodec`. 0013b adds no credential operation to that slice: create-only write and remove-account
    (with the `credentials.json` messages) are 0016's, and migration uses the existing read methods. It never adds
    a second account-name normalizer. (`AccountRoutingName` is the accountRouting schema's normalizer from 0004;
    reuse it for routing values and do not duplicate its regex/character logic.)
  - New `GitHubEnterpriseDomain` slice: `GheDomainNormalizer`, `GheDomainApplication`, `GitHubEnterpriseUrls`
    (names indicative; no `Service`/`Manager`/`Util` suffix). It owns `normalizeGheDomain`, `applyGheDomain` and
    `buildGitHubUrls` (`src/clients/ghe-domain.ts:14-89`). It has no dependency on `GhcpConfiguration` or any
    upstream slice.
  - New `AccountRegistry` slice: `AccountRegistry`, `AccountManagementTransaction`, `AccountManagementPaths`,
    `AccountManagementException`, `AccountRoutingUpdate`, `LegacyAccountMigration`. It owns crash-safe routing
    persistence for the migration bootstrap (`bootstrapRouting`, the journal, recovery and `writeAccountRouting`
    rebase), legacy migration and `GetRoutingSummary`. It depends on `GhcpConfiguration` (`ConfigFileStore`) and
    `GitHubTokenStore` (reading the current account names inside the routing journal) plus the existing
    `Any -> AccountRouting`/`Any -> Platform` rows; credential write operations and add/remove/default mutations
    are 0016's, and the `m365` methods are 0019b's.
  - 0013a's `AccountRouting` slice owns the compiled routing, hostname resolution, request-scoped `AccountRuntime`,
    runtime table and accessor, selection middleware and 421. 0013b extends its runtime build with per-account GHE
    URL derivation and account-type promotion; it does not change 0013a's selection/421/table contracts.
  - `Hosting` is the only place that knows all slices: 0013a installs the hostname-selection middleware first in
    the pipeline, owns the process-wide `AccountRuntimeTable` and passes the per-target dispatcher/limiter
    factories; 0013b wires the process-wide `AccountRegistry` into `StartCommand`'s migration bootstrap, which
    after the journal commits installs the routed table through `AccountRuntimeTable.configure` before binding.
    The in-journal publish and failure republish hooks are 0016's.
  - `StartCommand` gains journal recovery before config, GHE flag/precedence and migration; `AuthCommand` and
    `CheckUsageCommand` gain GHE flag/precedence (they still ignore a valid `accountRouting`); `GhcProxyImport` is
    unchanged unless section F finds a divergence. `StartCommand` keeps origin resolution (including the
    device-flow origin) and hands the prepared credential/account names to the `AccountRegistry` migration
    orchestration, so `AccountRegistry` needs no `GitHubDeviceFlow` edge.
- **`IOwnerOnlyFileStore` addition** (0013b; production first uses it in journal `begin`):
  `TryWriteAtomicallyIfAbsentAsync(string filePath, Func<Stream, CancellationToken, Task> writeContent,
  CancellationToken cancellationToken) -> Task<bool>` creates the file from a flushed temp file only if the target
  does not exist, returning `false` without modifying an existing file. It mirrors
  `writePrivateFileAtomicallyIfAbsent` (`src/lib/atomic-file.ts:28-48`, hard-link/exclusive create). Implement once
  per OS in `Platform/` (Unix/macOS and Windows) with owner-only protection; tests use a fake store and platform
  tests `OwnerOnlyCreateIfAbsentTests` cover the real implementation on every tier-1 RID (3 cases: creates an
  absent file and returns true with owner-only mode/DACL; leaves an existing file byte-identical and returns
  false; two concurrent creates yield exactly one true and the winner's content).
- **`IProcessLiveness` platform seam** (0013b; production first uses it in journal `recover`): `Probe(int pid)`
  returns `Exited`, `Running` or `Unavailable(cause)`, reproducing `process.kill(pid, 0)`
  (`src/lib/account-management-transaction.ts:204-223`: `ESRCH` = exited, success = running, any other error =
  cannot determine). One implementation per OS in `Platform/`, selected in `PlatformRegistration`; tests inject a
  fake and platform tests `ProcessLivenessTests` cover the real one on every tier-1 RID (3 cases: current
  process -> `Running`; a live child -> `Running`; a waited exited child -> `Exited`). `Environment.ProcessId` is
  the current process; no `OperatingSystem.Is*` outside `Platform/`.
- **Slice-dependency rows to add** in `.harness/slice-dependencies.txt` and describe in `slice-map.md` (the list is
  complete; no other row is added):
  - `AccountRouting -> GitHubEnterpriseDomain` (per-account GHE URLs/account-type promotion)
  - `AccountRegistry -> GhcpConfiguration`
  - `AccountRegistry -> GitHubTokenStore` (read current account names inside `writeAccountRouting`)
  - `StartCommand -> AccountRegistry` (journal recovery and migration bootstrap)
  - `StartCommand -> GitHubEnterpriseDomain`
  - `AuthCommand -> GitHubEnterpriseDomain`
  - `CheckUsageCommand -> GitHubEnterpriseDomain`
  - `AccountRegistry -> AccountRouting` is not added: the existing `Any -> AccountRouting` row already covers it.
    `AccountRegistry` no longer needs `GitHubEnterpriseDomain` after the P2-1 move. `Any -> AccountRouting` and
    0013a's five `AccountRouting -> ...` rows already exist; 0013b adds no `UpstreamRecovery` row (`Hosting`
    supplies the per-target dispatcher/limiter factories). Do not add edges for
    `Kernel` types (`IUpstreamBearerSource`, `UpstreamBearer`, `ProxyError`, `ErrorDialect`) or for `Platform`
    interfaces. `Platform` gains `IProcessLiveness` and one more `IOwnerOnlyFileStore` member, allowed to every
    slice by the existing `Any -> Platform` row.

### B. Account management transaction, journal and registry bootstrap

- **Paths.** App directory files: `config.json`, `credentials.json`, and
  `account-management-transaction.json` (`src/lib/paths.ts:9-13`). Every write is owner-only atomic through
  `IOwnerOnlyFileStore` (0600 on Unix, protected current-user DACL on Windows); directory creation/repair stays
  there. No other code calls raw file-write APIs for these files.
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
    `config`, `credentials`; exactly these keys); malformed JSON or schema ->
    `Could not safely read account management transaction journal at <journal>. Managed files were left unchanged.`
    (`:125-146,241-249`). A version 2 journal not owned by this process checks owner liveness first (`:111-116`):
    `Exited` proceeds; `Running` -> `Cannot recover account management transaction at <journal> because it is owned
    by live process <pid>. Managed files and journal were left unchanged.`; `Unavailable` -> `Could not safely
    determine whether account management transaction owner process <pid> is still running. Managed files and journal
    at <journal> were left unchanged.` (`:204-223`). Version 1 journals (no owner, the ghc-proxy v1 shape) are
    accepted for recovery only. Then restores the config snapshot, restores the credentials snapshot (exists:
    atomic owner-only write of the exact text; absent: delete, tolerating an absent file), removes the journal,
    clears ownership and returns `true` (`:118-122,167-176`). A failure mid-restore leaves the journal in place;
    retrying recovery is idempotent because both restores overwrite the same snapshots. Journal writes always use
    v2.
  - `start` calls `recover` before reading `config.json` (`src/start.ts:173-177`); a live-owner or unreadable
    journal fails startup before any config/routing decision. Other commands do not recover (ghc-proxy parity).
  - **Owner liveness via `Platform/IProcessLiveness`** and **exclusive create via
    `IOwnerOnlyFileStore.TryWriteAtomicallyIfAbsentAsync`** (section A). Recovery runs at `start` only.
- **`AccountManagementException`** carries `Message` and an integer `Status` (400/404/409/429/500/502/503),
  analogous to `AccountManagementError` (`src/accounts/persistence.ts:32-40`). The messages production reaches in
  0013b are exact:
  - `writeAccountRouting` conflict (`persistence.ts:144-170`): 409 `config.json accountRouting was changed by
    another ghcp process in a way that conflicts with this change. Restart ghcp to load the saved routing, then
    try again.`
  - `runPersistedAccountMutation` (`:172-199`): capture the in-process config snapshot; begin the journal; run the
    mutation steps; commit; on any error roll back and restore the in-process config snapshot, then rethrow the
    original error; if rollback itself fails, throw
    `Account management update failed and could not be rolled back. Restart ghcp to recover the transaction
    journal before retrying.` with the rollback failure as inner. In ghcp messages, `ghc-proxy` in the reference
    strings is replaced by `ghcp`; every other word is verbatim.
  - Moved to 0016 with the dashboard `POST .../accounts/bootstrap` route (`route.ts:296-305`): `parseHostname` 400
    `Invalid account hostname.` (`persistence.ts:240-246`), already-enabled 409 `Named-account routing is already
    enabled.` and hostname-equals-base 400 `A dedicated account hostname must differ from the base hostname.`
    (0013b's startup caller passes the constant `"default-account.localhost"` on the routing-disabled legacy state,
    `start.ts:413-421`, so those three branches are unreachable here).
  - `persistOrFail` (`:205-218`): `AccountManagementException` propagates unchanged; any other persistence error
    with a failure message becomes status 500 with that message. 0013b reaches only
    `Could not enable named-account routing.` (bootstrap). The other messages move with their operations:
    `Invalid account name.`, `Invalid GHE tenant.`, `Enable named-account routing before adding another account.`,
    `Account "x" already exists or is being authenticated.`, `Hostname "h" is already configured or reserved.`,
    `credentials.json at <path> already contains account "a". The file was left unchanged.`,
    `Account "x" does not exist.`, `Choose another default target before removing this account.`,
    `credentials.json at <path> does not contain account "a". The file was left unchanged.`,
    `Enable named-account routing before changing the default account.`, `Could not switch the default account.`
    and `Could not remove the account.` to 0016; `Invalid M365 target settings.` and the M365 persist messages
    (`Could not update the M365 target.`, `Could not register the M365 target.`, `Could not remove the M365
    target.`) to 0019b.
- **`AccountRegistry` checks and bootstrap** (ghc-proxy `src/accounts/manager.ts`):
  - **Summary:** `GetRoutingSummary()` returns `{BaseHostname, DefaultAccount, RoutingEnabled}`
    (`manager.ts:210-216`), consumed by the migrated startup banner URL
    (`serverHostname = getRoutingSummary().baseHostname`, `src/start.ts:261-264`). Every routed account has exactly
    one dedicated hostname (`assertManagedRoutingInvariant`, `manager.ts:808-816`), asserted at construction and
    after bootstrap. `GetSnapshot()` (the account list with `{Name, Hostname, IsDefault}`, sorted with
    `StringComparer.InvariantCulture` like `manager.ts:196-202`'s `localeCompare`) moves to 0016 with the account
    API; 0013b adds no HTTP route and no snapshot consumer.
  - **`bootstrapRouting(hostname)`** (`manager.ts:218-246`): 0013b ports the startup-migration path only. Its only
    caller is startup migration, which passes the constant `"default-account.localhost"` on a legacy-enabled
    registry (`routingEnabled = false`, base `localhost`; `start.ts:413-421`), so the dashboard-only guard branches
    are not ported here: `parseHostname` 400 `Invalid account hostname.`, already-enabled 409 `Named-account
    routing is already enabled.` and hostname-equals-base 400 `A dedicated account hostname must differ from the
    base hostname.` live in 0016 with the dashboard `POST .../accounts/bootstrap` route
    (`route.ts:296-305`; the manager defaults `routingEnabled = true`, `manager.ts:178`). 0013b's bootstrap takes
    the normalized constant hostname, builds next config `{baseHostname: current, defaultAccount: current,
    hostnames:{hostname: current.default}}`, compiles with current account names, persists and commits routing
    inside the journal, then sets `RoutingEnabled = true` and installs the routed table through
    `AccountRuntimeTable.configure` before binding (section C step 6). A failed persistence rolls config back and
    exits 1 without binding; 0013b has no in-journal table publish or failure republish (0016 owns them).
  - **Moved to 0016 — dashboard bootstrap guards and `addAccount` / `removeAccount` / `setDefaultAccount`:**
    ghc-proxy's
    `manager.ts:568-601,604-701` (add persistence), `:308-357` (remove, including active-account replacement and
    refresh cleanup after commit) and `:272-306` (default). 0013b implements none of them, their checks, the
    credential create-only/remove-account operations they drive (`credentials.json` messages above), their 27
    registry-mutation cases, `GetSnapshot()`, the `bootstrapAccountRouting` guard branches (`parseHostname` 400,
    already-enabled 409, hostname-equals-base 400) with their two rows, or the mutation serialization queue. 0016
    owns them
    (Provisional contract updated; 31 `DashboardAccountMutationTests` cases).
  - **`writeAccountRouting` conflict** (`persistence.ts:144-170`): inside the journal, reads the current
    credentials account names and updates `accountRouting` with `failOnReadError=true`; the update parses the raw
    stored value with `AccountRoutingSchema`, applies `rebaseAccountRoutingUpdate`, and compiles; any failure
    (including schema conflict or compile failure) throws 409 `config.json accountRouting was changed by another
    ghcp process in a way that conflicts with this change. Restart ghcp to load the saved routing, then try
    again.` The rebase algorithm is `src/lib/account-routing.ts:121-171`. It pins
    `previous = update.previous ?? { ...next, hostnames: {} }` (`account-routing.ts:129`): on 0013b's bootstrap
    call (`persistRouting({ next }, applyRuntime)`, `manager.ts:242`) `previous.hostnames` is empty and
    `previous.baseHostname`/`previous.defaultAccount` equal `next`'s, so an already-written stored `baseHostname`
    and `defaultAccount` win (`account-routing.ts:162-170`) and only the touched dedicated hostname is applied
    unless its stored mapping is now a third target, which throws
    `accountRouting hostname "h" was changed by another process.` (wrapped by the 409). The `removedTargets`
    branch (`account-routing.ts:130-140`) is always empty on bootstrap and is 0016's with the remove/default
    mutations that pass `previous`; 0013b ports the bootstrap-reachable rebase only (no stored table -> `next`;
    touched hostnames applied or conflict; stored base/default preserved when unchanged from `previous`).
  - **Table installation and mutation serialization:** 0013b's `bootstrapRouting` is the only production mutation,
    and its only caller is startup migration, so 0013b does not port ghc-proxy's `runMutation` serialization queue
    (`manager.ts:802-806`, arrival order one at a time); the queue lands with 0016's concurrent dashboard
    mutations and is tested there. 0013b persists and commits `accountRouting` inside the journal, then installs
    the routed table through `AccountRuntimeTable.configure` before binding; on failure it rolls config back and
    exits 1 without binding. 0013b therefore does not port ghc-proxy's in-journal table publish or failure
    republish
    (`manager.ts:754-794`, `republishCommittedTable` `:786-794`): the previous table on that path is the unrouted
    legacy table and the republished table is never served because the process exits. Both the publish/republish
    code and the `after-commit` publication are 0016's with the runtime dashboard mutation caller; the M365 target
    methods (`registerM365Target`, `removeM365Target`, `configureM365Target`, `persistM365Target`) are 0019b's,
    along with the `ConfigFileStore` `m365` merge (section E) and the M365 persist messages.
  - **`auth` CLI does not use the journal** (ghc-proxy `auth.ts` writes the credential/config directly with atomic
    owner-only writes); the journal wraps 0013b's legacy migration bootstrap (and 0016's future mutations).

### C. Legacy single-account migration

- **Conditions and algorithm** (`src/start.ts:237-252,363-435`):
  1. Only in `start` and only when `config.accountRouting` is absent. Three branches
     (`src/start.ts:237-252`):
     - No process-wide override: no non-whitespace `--github-token` or `GHCP_GITHUB_TOKEN` and no
       `--ghe-domain`/`--ghe` flag present. Run the migration in steps 2-6.
     - Override present: a non-whitespace `--github-token` or `GHCP_GITHUB_TOKEN`, or a `--ghe-domain`/`--ghe` flag
       (presence, even `""`). Print the exact warning `Dashboard named-account migration is unavailable while a
       process-wide GitHub token or GHE tenant override is active.` (`src/start.ts:243-252`, message `:246`), run
       legacy active-account mode with `cachedConfig.gheDomain` (`src/start.ts:250`; an explicit `--ghe-domain`
       still overrides it in `setupLegacyAccount`, `:342`), and write no routing state: no `accountRouting`, no
       journal. Only the config-routing and journal writes are absent: legacy credential and `config.json`
       `gheDomain` writes still happen where the run reaches a device-flow persistence (section D). With a
       non-whitespace `--github-token`/`GHCP_GITHUB_TOKEN` override `setupRuntimeOverrideTokens`
       (`start.ts:345-346`) writes neither; with only a `--ghe-domain`/`--ghe` flag `setupLegacyAccount` runs the
       normal legacy path, whose device-flow persistence writes the credential with the effective domain and
       `config.json` `gheDomain`.
       This is the warning branch for the two skip-migration start rows and mutation **m04**. Empty or
       whitespace-only `--github-token`/`GHCP_GITHUB_TOKEN` does not skip migration (ghc-proxy truthiness for an
       empty value; ghcp trims whitespace), while `--ghe-domain ""` does skip it because the flag is present.
     - `auth` and `check-usage` never migrate (they ignore `accountRouting`).
  2. Read `credentials.json` if present. If absent, treat the prospective store as one account named `default`
     (`prepareLegacySingleAccountRoutingMigration(storedCredentials?.activeAccount ?? 'default',
     storedCredentials ? Object.keys(storedCredentials.accounts) : ['default'])`, `src/start.ts:371-381`). The
     legacy setup then runs normally (including 0003's interactive device-flow origin, which persists the
     credential with the effective `gheDomain` and `config.json` `gheDomain` as section D specifies); after it
     completes, re-read `credentials.json` (`:401-404`).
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
     `config.json` through section B's journal (`persistRouting`, `updateConfigField('accountRouting', ...,
     failOnReadError: true)`) and commits the config before the server accepts requests. After the commit it sets
     routing enabled in-process and installs the routed table (base `localhost`, default account, dedicated
     `default-account.localhost`) through `AccountRuntimeTable.configure` before binding. The single legacy
     runtime is initialized once (one token exchange and catalog load) before the bootstrap; the routed table
     reuses that same runtime, mirroring ghc-proxy's `aliasLegacyAccountRuntime`
     (`src/state/account-runtime.ts:86-94`), so migration performs no second exchange or catalog fetch.
- **What migrates, what stays untouched.**
  - `config.json`: only `accountRouting` is added/updated by the migration (via `ConfigFileStore`, preserving
    every other key, including a legacy `gheDomain` and unknown keys). The journal is created atomically and
    removed on commit. (If step 2's device flow runs, section D's credential and `config.json` `gheDomain` writes
    happen before step 6.)
  - `credentials.json`: not rewritten by the migration itself (account names and canonical Base64/DPAPI values
    stay byte-identical; a step-2 device flow writes the credential as section D specifies). The migration does
    not invent a hostname; it uses the one active stored account.
  - `gheDomain`: a credential's `gheDomain` is the migrated account's effective GHE tenant (section D); migration
    does not copy a config `gheDomain` onto the credential. When `credentials.json` already exists, the
    credential's `gheDomain` is authoritative even when it is absent (then the account is public GitHub and the
    config value is ignored, section D), and migration leaves the config key's value unchanged.
  - The legacy `config.json` `githubToken` key is never a token origin (0003 delta `legacy-config-token-migration`);
    migration does not touch it (the 0004 reader still strips/warns about it).
- **Failure and rollback.** A journal/persist failure during `bootstrapRouting` rolls back both files to their
  pre-transaction contents (the config rollback assertion), removes the journal when rollback succeeds and fails
  startup with exit 1; no `accountRouting` is left in `config.json`, no routed table is installed, and the process
  does not bind. No previous-table republish is needed or tested here (0016 owns the in-journal republish). A failed
  device-flow origin exits 2 before migration (0003 contract), writing nothing. A crash after journal begin is
  recovered by the next `start` before `readConfig` (section B).

### D. GHE Cloud (`gheDomain`)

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
- **Effective domain precedence, per command** (matches `src/auth.ts:46-50`, `src/check-usage.ts:27-31`,
  `src/start.ts:237,250,342,371-374`):
  - CLI `--ghe-domain`/`--ghe` (present, even `""`) overrides the persisted value everywhere it is accepted; `""`
    clears it for this run.
  - `auth` (`src/auth.ts:39-50`): when `credentials.json` exists, use the selected `--account` credential's
    `gheDomain`, or the active credential's when `--account` is absent; a credential with no `gheDomain` means
    public GitHub even if `config.json` has one. `config.json` `gheDomain` is used only when the credential file is
    absent.
  - `check-usage` (`src/check-usage.ts:27-31`): when a stored active credential exists, use its `gheDomain`; absent
    means public GitHub even if `config.json` has one. `config.json` `gheDomain` is used only when no credential
    exists.
  - Legacy `start` with migration attempted or unavailable (no process-wide token or GHE flag override;
    `src/start.ts:363-399`): the same credential-first rule. If `credentials.json` exists, the active credential's
    `gheDomain` applies (`:372-374`, passed to `setupLegacyAccount` at `:390,399` and applied at `:342`); a
    credential without `gheDomain` means public GitHub and ignores config `gheDomain`. `config.json` `gheDomain` is
    used only when the credential file is absent.
  - Legacy `start` with a process-wide override (`--github-token` non-whitespace, `GHCP_GITHUB_TOKEN`
    non-whitespace, or `--ghe-domain` present; `src/start.ts:237-250`): use `config.json` `gheDomain` even when a
    credential file exists, then the `--ghe-domain` flag overrides/clears it (`:342`).
  - Routed mode (`accountRouting` present): only the per-account credential's `gheDomain` applies; `config.json`
    `gheDomain` is ignored. This replaces 0013a's refusal of a routed credential with non-empty `gheDomain` (its
    route case is rewritten to assert derivation).
- **Commands and persistence.**
  - `start` and `auth` gain `--ghe-domain` with alias `--ghe` (String option; empty string is a valid value that
    clears). `start` requires it rejected with `accountRouting` (section B of 0013a, extended here):
    - `--ghe-domain`/`--ghe` (including an empty value): `--ghe-domain cannot be used with accountRouting;
      configure the tenant on each named credential.` (exact, `src/start.ts:445-447`). Exit 1. This rejection
      runs before GHE normalization, so an invalid flag value with routing still reports the routing message.
    Without proper routing, it changes the legacy account's effective domain for the run. `auth` applies it to the
    selected `--account` or the active legacy account:
    - `auth --account <name> --ghe-domain <d>` (re)writes that account's credential with the normalized
      `gheDomain`; it does not touch `config.json` (`src/lib/token.ts:310-321`, `accountName` defined).
    - `auth` without `--account` writes the credential's default account and always updates
      `config.json gheDomain` through `ConfigFileStore` with `failOnReadError=false` (default): when the config
      file is absent it creates `{}` with the `gheDomain` field (or plain `{}` when there is no effective domain);
      a malformed config warns `Could not read existing config.json: <reason>. Starting fresh.` and replaces it
      with only the updated field; an absent effective domain removes the `gheDomain` key (`token.ts:317-322`).
      Only an absent `--account` does this (`options.accountName === undefined`): `auth --account default` names a
      credential explicitly and writes only that credential, never `config.json` `gheDomain`.
  - **Legacy unnamed device-flow persistence (shared write point).** `setupGitHubToken` is the single write point
    (`src/lib/token.ts:315,317-322`): every legacy device-flow persistence without an explicit account name
    (`options.accountName === undefined`) writes the credential with the effective `gheDomain`
    (`writeGitHubCredential(token, authStore.gheDomain, PATHS, undefined)`, `:315`) and also updates `config.json`
    `gheDomain` through `ConfigFileStore` with `failOnReadError=false` (default, `writeConfigField('gheDomain',
    authStore.gheDomain)`, `:317-322`): it creates `{}` when `config.json` is absent (with the `gheDomain` field,
    or plain `{}` when there is no effective domain), removes the key when the effective domain is absent, and on
    a malformed config warns `Could not read existing config.json: <reason>. Starting fresh.` and replaces the
    file with only the updated field. What reaches it:
    - legacy `start`'s no-credential device-flow origin (`src/start.ts:347` via `setupLegacyAccount` ->
      `setupAuthTokens`, `token.ts:43-46`), including the migration's step-2 legacy setup (section C);
    - legacy `start`'s stored-domain-change forced re-auth (`token.ts:224-235` -> `force: true` -> the same
      write): it persists the new domain on the credential and in `config.json`, so a later `start` with the same
      stored domain does not re-authenticate;
    - legacy `start`'s `--ghe-domain`-only override branch (`start.ts:237-250`, section C): `setupLegacyAccount`
      runs normally and reaches the same write; with a non-whitespace `--github-token`/`GHCP_GITHUB_TOKEN`
      override `setupRuntimeOverrideTokens` (`start.ts:345-346`) writes nothing;
    - `check-usage`'s device-flow origin (`src/check-usage.ts:33`, `setupGitHubToken()` with no options).
    Existing ghcp saves `gheDomain: null` in the device-flow origin shared by `start` and `check-usage`
    (`StartCommand.cs:542-556`, `CheckUsageCommand.cs:154-164`) and never touches `config.json`; writing the
    credential `gheDomain` and the config `gheDomain` is a deliberate parity change (the credential `gheDomain`
    is not optional). On a malformed `config.json` the 0004 reader first warns `Failed to parse config.json:
    <reason>. Using defaults.` (`ConfigFileReader.cs:190-202`, matching `config.ts:188-190`), then the writer
    warns `Could not read existing config.json: <reason>. Starting fresh.` and replaces the file.
  - `check-usage` accepts config `gheDomain` and credential `gheDomain`; no new flag (`src/check-usage.ts`), and its
    device-flow origin persists the credential and `config.json` `gheDomain` through the shared write point above.
  - `config.json` `gheDomain`: non-empty string accepted in every command (0004's refusals removed); empty string
    means no GHE; a wrong JSON type remains an ordinary invalid field (0004). An invalid non-empty value is
    normalized when URLs are built: `start`/`auth`/`check-usage` exit 1 with the `normalizeGheDomain` message.
  - Invalid `--ghe-domain` flag value on `start`/`auth` exits 2 with the `normalizeGheDomain` message (ghcp's
    `cli-usage-exit` delta; ghc-proxy throws and exits 1). The `accountRouting` rejection precedes validation.
  - **Domain change vs stored credential (warning scoped to `start`).** In legacy `start`, when an explicit
    `--ghe-domain` differs from the stored credential's domain, the cached GitHub token is not sent to the new
    host: `start` warns `GHE domain changed — cached token is for a different GitHub instance.
    Re-authenticating...` (`src/lib/token.ts:224-235`) and re-runs device flow (non-interactive -> 0003's exit 2
    usage message); the re-auth persists the new domain (credential and `config.json` `gheDomain`, above), so the
    next start with the same stored domain does not re-authenticate. The warning never fires on `auth`: `auth`
    calls `setupGitHubToken` with `force: true`
    (`src/auth.ts:53-60`, `src/lib/token.ts:224-227`), so it always authenticates anew without that warning.
- **Per-account URL derivation and account type.**
  - For an account with `gheDomain` `d`: GitHub web base `https://d`, GitHub API base `https://api.d`; device flow
    uses the web base (`/login/device/code`, `/login/oauth/access_token`), `/user` and the Copilot token exchange
    and `/copilot_internal/user` use the API base (`src/clients/github-client.ts:37-75`; `src/clients/ghe-domain.ts:43-51`).
  - The Copilot base URL comes from the token response `endpoints.api` when present; otherwise from the account
    type (`enterprise` after GHE promotion: `https://api.enterprise.githubcopilot.com`; `business`:
    `https://api.business.githubcopilot.com`; `individual`: `https://api.githubcopilot.com`,
    `src/clients/api-config.ts:36-45`). This matches ghcp's existing `CopilotTokenExchanger` fallback with the
    promoted account type.
  - **ghcp base-URL override precedence (delta `ghe-base-url-override`, Bytes: none).** ghcp's process-wide
    `githubBaseUrl`/`githubApiBaseUrl` (CLI flag, env or `config.json`; security.md "Upstream proxy and overrides")
    are explicit
    operator overrides and take precedence over both the public defaults and a per-account `gheDomain`; when no
    override is configured, an account's `gheDomain` derives the URLs above. Tests and smoke use the overrides to
    point a GHE-configured account at the loopback mock while unit tests assert the derived URLs directly. ghc-proxy
    has no override keys.
- **`accountRouting` rejection of GHE overrides:** exact messages and exit 1 from above. `--ghe-domain` with
  `--github-token` is allowed without `accountRouting` (both apply to the legacy single account).
- **`m365` target reservation:** the reserved target name and `accountRouting target "m365" is not available until
  Goal 0019b.` refusal and the `m365-routing-pending` delta already landed with 0013a and stay unchanged here.
  A config `m365` object stays validated/kept for 0019b.

### E. `ConfigFileStore` contract (moved from 0004; `src/lib/config.ts:241-310`)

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
  - **`m365` merge deferred to 0019b.** 0013b has no `m365` caller and implements no `m365` special case (P2-1
    Option A); the `m365` merge with unknown-sub-key preservation and delta `config-m365-merge` are 0019b's
    (Provisional contract updated). Every key 0013b uses (`accountRouting`, `gheDomain`, unknown keys) serializes
    the update result as-is (typed serializers in the caller produce normalized `accountRouting`/`gheDomain`
    values).
- **Write semantics.**
  - Every successful update writes through `IOwnerOnlyFileStore.WriteAtomicallyAsync` (temp file + fsync +
    owner-only rename/mode repair), never a direct file write. A failed write leaves the old file unchanged.
  - One write gate per resolved config path serializes the full read-modify-write of all in-process calls
    (including concurrent `UpdateFieldAsync` calls on the same path, whether through one store or two instances);
    a second update sees the first update's bytes. There is no cross-process lock; conflict detection is the
    account-routing rebase (section B), as in ghc-proxy. The concurrency test is deterministic: a gated fake
    `IOwnerOnlyFileStore` holds the first update's write until the second update has entered the gate, then
    releases both and asserts both fields are present with no lost write (no timing assumption).
  - On success, the store refreshes its in-process `GhcpConfigFile` snapshot from the merged document through
    the 0004 reader rules (validating/warning like a fresh read, never throwing for an invalid sibling) so
    subsequent operations of the process see the new file value. The registry also captures/restores its own
    previous snapshot on rollback (section B).
  - Failure logging uses the repo's structured logger: `Failed to write config.json: <reason>`
    (`config.ts:306-309`), then the exception is rethrown unchanged. Update-callback errors are also logged with
    that prefix (ghc-proxy wraps the whole try block) and propagated.

### F. Schema compatibility, import, probes, fixtures and mock

- **Schema compatibility (not file sharing).** Written `config.json` `accountRouting` validates under
  ghc-proxy's strict `accountRoutingSchema` (normalized hostnames/accounts, `hostnames` object, key order
  canonical); written `gheDomain` values are normalized when produced by CLI/registry and remain strings; written
  `credentials.json` keeps 0003's schema (`version:1`, `activeAccount`, `accounts[*].githubToken` canonical
  Base64/DPAPI envelope, optional non-empty `gheDomain`), 2-space indent, LF and trailing newline. The journal is
  ghcp-local (same v2/v1 shape as ghc-proxy, app dir file name). 0013b writes no `m365` object (the `m365` merge
  is 0019b's). `import-ghc-proxy` already copies `config.json`
  byte-identical and re-encodes each credential preserving `gheDomain` and unknown fields
  (`GhcProxyImporter.cs:55-112`); 0013b adds **no importer code change** unless a divergence appears, and extends
  the existing `GhcProxyImportTests` source config with an `accountRouting` object to assert the copied bytes and
  that the imported store starts routed (no new suite). `ghcp` still never reads ghc-proxy's directory.
- **Own probe root.** `docs/evidence/0013b-account-registry-ghe/probes/` (never another goal's directory):
  - `parse-count-thresholds.ts` (mdast + GFM, same shape as 0007d's parser, pointed at this goal file and probe
    root) parses this goal's one R-COUNTS table into `count-thresholds.oracle.json`.
  - `parse-mutation-plan.ts` parses this goal's test-quality table and the evidence mutation table into
    `mutation-plan.json` with derived `result` (`caught` only for a `red` evidence row with both logs).
  - `generate-ghe-oracle.ts` (Bun, pinned reference `ee0b3d56`, manifest records `ghcProxyCommit` and
    `ghcProxyClean`) drives ghc-proxy's `src/clients/ghe-domain.ts` to generate:
    - `tests/Ghcp.CodecTests/Fixtures/GitHubEnterpriseDomain/ghe-oracle.json` — the 18 `normalizeGheDomain` rows
      (16 parity rows plus the 2 `routing-idna-ascii` delta rows `bücher.ghe.com`, `a%41.ghe.com`, marked
      `"delta"` with the ghcp message).
    Fixture roots mirror slices (`GitHubEnterpriseDomain`); the `AccountRouting` fixture root and its generator are
    0013a's. No `NamingGuard` allowlist entry is needed; no fixture root collides with another goal's.
  - `check-generators.ts` and `generators.check.json` prove each generator reaches the pinned ghc-proxy `src/`
    tree and each parser declares its mdast/GFM inputs; each probe writes a `*.manifest.json` listing the goal
    file, evidence file, pinned commit/clean flag and generated file SHA-256s.
- **Mock reuse.** 0013b reuses 0013a's `MockUpstreamOptions` ordered account list (`MockAccount { Name,
  GitHubToken, CopilotToken, ModelsBody?, Script? }`) and `HostMockServer.StartAsync` account-list overload; no new
  mock API is required for the GHE/migration checks (per-account capture lines and scripted hold/429/401 gates are
  keyed by bearer; GHE URL derivation is asserted with a recording handler or the mock's per-account hosts).
- **Smoke cases** (published binary, every tier-1 RID, using the existing single-account mock). The two checks live
  in a new `.harness/SmokeAccountRegistry.fs` module (called once from `Smoke.fs` so both stay under the LOC
  ratchet) and are recorded by `dotnet fsi build.fsx smoke --json`:
  - `Goal 0013b single-account migration and GHE rejection`: start the existing mock with `--device-script token`;
    provision one legacy credential by running the published `ghcp auth` (no `--account`) with
    `GHCP_GITHUB_BASE_URL`/`GHCP_GITHUB_API_BASE_URL` set to the loopback mock URL; hash `credentials.json`; write
    a `config.json` with an unknown sibling key and no `accountRouting`; start `ghcp start`. Assert `config.json`
    now carries the exact `accountRouting` `{"baseHostname":"localhost","defaultAccount":"default","hostnames":
    {"default-account.localhost":"default"}}` beside the preserved keys, `credentials.json` bytes are unchanged,
    `Host: 127.0.0.1`, `Host: localhost` and `Host: default-account.localhost` serve 200 (`GET /models`), and an
    unknown `Host` both alone and with `X-Forwarded-Host: localhost` is 421 with the exact body
    `{"error":{"message":"No account is configured for hostname \"unknown.localhost\".","type":"invalid_request_error"}}`
    and zero new mock requests. With `accountRouting` present, `ghcp start --ghe-domain company.ghe.com` exits 1
    with `--ghe-domain cannot be used with accountRouting; configure the tenant on each named credential.`
  - `Goal 0013b GHE auth stores normalized domain`: `ghcp auth --account work --ghe-domain Company.GHE.com
    --github-base-url <mock> --github-api-base-url <mock>` exits 0 and writes `gheDomain: "company.ghe.com"` beside
    the `work` credential without adding a top-level `config.json` `gheDomain`. (The 0013a checks cover routing,
    421 and `--github-token`/`GHCP_GITHUB_TOKEN` rejections.)

## Done when

**Shared clauses.**

> **Counts (R-COUNTS).** Counts come from TRX, never from console text.
> - One new `ci.yml` tier-1 step, after the 0013a step (which follows the `Capture Goal 0009` step at
>   `ci.yml:183-186`):
>   `dotnet fsi build.fsx trx-counts --capture --trx artifacts/counts/0013b --thresholds
>   docs/evidence/0013b-account-registry-ghe/count-thresholds.json`.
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
>   --report-trx --report-trx-filename <Class>.trx --results-directory artifacts/counts/0013b/local`, parsed with
>   `XDocument` (namespace `http://microsoft.com/schemas/VisualStudio/TeamTest/2010`); the console is never
>   parsed.
> - **Thresholds are contract literals.** `probes/parse-count-thresholds.ts` (this goal's own probe root) parses
>   the one table under "Done when" whose header row is `Class | Project | Threshold | Composition`, fails unless
>   exactly one matches and the table is non-empty, and writes `probes/count-thresholds.oracle.json` as
>   `[{class, project, threshold}]`, listed in its manifest. `AccountRegistryThresholdsTests` (CodecTests, STJ,
>   its own `EvidenceRoot`) asserts that the committed
>   `docs/evidence/0013b-account-registry-ghe/count-thresholds.json` — the file the CI step reads — equals that
>   oracle entry for entry, so a lowered threshold in the committed file fails that test rather than being
>   recorded as a mutation.
> - Every threshold equals the number of cases its row enumerates. Every suite is a new class with a unique name;
>   no class, fixture root or probe path collides with 0007a/0007c/0007d/0009/0010a/0010b (or an earlier goal) or
>   0013a: the pre-existing 0004 class `AccountRoutingTests` is left untouched and no new class starts with its exact
>   name plus extra characters (the filter's `classPattern` appends `*`). The new `AccountRegistry*` classes
>   (`AccountRegistryThresholdsTests`, `AccountRegistryMutationPlanTests`, `AccountRegistryProvenanceTests`) are
>   mutually distinct and no row's `Class` is a strict prefix of another row's `Class`; `ConfigFileStoreTests`,
>   `AccountManagementTransactionTests`, `AccountManagementMutationTests`, `LegacyAccountMigrationTests`,
>   `GheDomainTests`, `OwnerOnlyCreateIfAbsentTests`, `ProcessLivenessTests`, `AccountMigrationStartTests` and
>   `GheCommandTests` are distinct too and collide with neither 0013a's classes nor another goal's.
>
> **Self-test results (R-SELFTEST).** For each named case `N`,
> `dotnet fsi build.fsx self-test --filter N --json <path>` exits 0 and the JSON parses (STJ) to
> `{schema:1, cases:[…]}` with exactly one case named `N` and `passed = true`. A filter matching zero cases exits
> 1 and writes `cases: []` (proved by `cli.zero-match-filter`). Console text is never parsed, and no
> `selftest-expected.json` is added for this goal. No new harness self-test case is added: 0013b adds no harness
> rule, and every listed case already carries its plant (below); the new CI step and the new test/harness data are
> covered by existing `workflow-guard`/`naming-guard`/`slice-deps-guard`/`evidence-guard` cases.
>
> **Behavior must-fail.** Against `main` `fa372972` or the 0013a merge commit (both red; evidence records the
> actual merge-base), as commands whose judgement is a TRX, a smoke JSON artifact
> or a self-test artifact read with `XDocument`/STJ — never a guard's findings-only console text, and never a
> docs-only change (every command compiles or runs product code):
> - `dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -c Release -- --treenode-filter
>   "/*/*/ConfigFileStore*/*" --report-trx --report-trx-filename base-config-store.trx --results-directory
>   artifacts/0013b/base` exits 8 on `fa372972` (`Zero tests ran`, TRX `Counters/@total = 0` or no TRX); the same
>   command on the head exits 0 with `@passed = 22`. `"/*/*/AccountManagementTransaction*/*"` likewise exits 8 there
>   and reaches 17 on the head; `"/*/*/AccountManagementMutation*/*"` reaches 9; `"/*/*/LegacyAccountMigration*/*"`
>   reaches 6; `"/*/*/GheDomain*/*"` reaches 26; `"/*/*/OwnerOnlyCreateIfAbsent*/*"` and
>   `"/*/*/ProcessLiveness*/*"` likewise exit 8 there and reach 3 each on the head;
>   `"/*/*/AccountRegistryThresholds*/*"` reaches 1;
>   `"/*/*/AccountRegistryMutationPlan*/*"` reaches 1; `"/*/*/AccountRegistryProvenance*/*"` reaches 1.
> - `dotnet test tests/Ghcp.HostTests/Ghcp.HostTests.csproj -c Release -- --treenode-filter
>   "/*/*/AccountMigrationStart*/*" --report-trx --report-trx-filename base-migration.trx --results-directory
>   artifacts/0013b/base` exits 8 on `fa372972` (`@total = 0`); the same command on the head exits 0 with
>   `@passed = 16`. `"/*/*/GheCommand*/*"` likewise reaches 23 on the head.
> - **JSON artifact red:** `dotnet fsi build.fsx smoke --json artifacts/0013b/base/smoke.json` on `fa372972`
>   produces `{schema_version:1, rid, ok, checks:[{name,status,detail}]}` with **no** check named
>   `Goal 0013b single-account migration and GHE rejection` or `Goal 0013b GHE auth stores normalized domain`; the
>   read assertion (STJ over `checks[]`, both present with `status == "pass"`) is red on the base artifact and
>   green on the head artifact. The producer command itself exits 0 on the base because the old smoke checks still
>   pass; the red judgement is the required check-name/status assertion over `artifacts/0013b/base/smoke.json`.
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
     `gate --group tests --no-publish`, the 0007a/0012/0007c/0007d/0009/0013a/0013b capture steps, the two `self-test
     --filter` steps, `bench micro --job dry`, smoke), and `egress-deny`. `tier2` runs with
     `continue-on-error: true` and is not a pass condition. osx-arm64 joins the clause if that leg is back on
     `main` at merge time. Read with `gh run view <id> --json jobs,conclusion` and record; egress violations 0.
   - `gate --json` reports 0 failures for every existing guard; no new guard implementation; no new NuGet package
     (so `HarnessBaselineTests.AddedPackagesAreAllowedAndDocumented` short-circuits; no `allowed-packages.json`).
     `EvidenceResults.mutationPathAllowed` admits only `src/`, `tools/`, `tests/`, `.harness/`, `bench/`, so every
     mutation row targets one of those. Frozen evidence and constants are not edited: `docs/evidence/v1-manifest.json`,
     other goals' evidence trees, other goals' `count-thresholds.json`, `docs/evidence/0002e-*`/`.harness`
     fixed constants, and `.harness/evidence-frozen.txt` (this goal's stem is appended only by the merging PR).
     Harness edits limited to `.harness/slice-dependencies.txt` (new rows of section A), the new
     `.harness/SmokeAccountRegistry.fs` with its one-call wiring in `Smoke.fs`/`All.fsx`, and test-side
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
   `probes/parse-count-thresholds.ts` parses (0013b total: Codec 89, Host 39):

   | Class | Project | Threshold | Composition |
   |---|---|---|---|
   | `ConfigFileStoreTests` | `Ghcp.CodecTests` | 22 | two-space/LF/no-trailing-newline; key order + append new; update in place; absent removes; `{}` after last removal; unknown lexemes/escapes preserved; integer-like key order preserved; duplicate collapse first-position-last-value; canonical `accountRouting` order; update exception leaves file; missing file fresh (no warning); empty/whitespace/BOM-only fresh; malformed JSON with failOnReadError throws; non-object with failOnReadError throws; unreadable with failOnReadError throws; malformed without failOnReadError warns+fresh; BOM stripped/not rewritten; invalid UTF-8 replaced; depth > 1024 read error; concurrent updates serialized through a gated fake store (deterministic); owner-only store + failed write leaves old bytes; update receives raw stored value/null |
   | `AccountManagementTransactionTests` | `Ghcp.CodecTests` | 17 | begin snapshots existing files; begin snapshots absent; begin refuses existing journal untouched; commit removes journal/clears ownership; commit without journal message; commit refuses foreign journal; rollback restores exact text/removes journal; rollback deletes absent files; rollback without journal message; recover restores exited owner; recover refuses live owner untouched; recover refuses unknown liveness; recover accepts v1 journal; recover false without journal; invalid journal JSON unchanged; invalid journal schema unchanged; partial-restore failure idempotent retry |
   | `AccountManagementMutationTests` | `Ghcp.CodecTests` | 9 | bootstrap: persists base localhost/dedicated hostname; persist failure rollback. rebase: applies local change preserving concurrent unrelated and stored base/default; conflict on touched hostname; routing write conflict 409 message. errors/install: unexpected wrapped 500 message; AccountManagementException propagates; failed mutation restores in-memory snapshot; migration installs routed table through configure after commit before binding |
   | `LegacyAccountMigrationTests` | `Ghcp.CodecTests` | 6 | prepare default account routing; prepare named account routing; prepare rejects zero/multiple accounts; prepare rejects incompatible account name; bootstrap persists accountRouting in journal + configures routed table; bootstrap failure rolls back config and exits 1 (no table installed) |
   | `GheDomainTests` | `Ghcp.CodecTests` | 26 | 18 `normalizeGheDomain` rows from `Fixtures/GitHubEnterpriseDomain/ghe-oracle.json` (company bare, https, https uppercase trailing slash, padded, http scheme, path+query, port, userinfo, ghe.com, github.com, evil suffix, trailing dot, empty, spaces, bad host parse, bücher delta, a%41 delta, [::1]) + 8 behavior cases: apply promotes individual to enterprise; apply keeps business/enterprise; apply override normalizes and empty clears; build public defaults; build company domain; build normalizes input; build rejects invalid with normalize message; build rejects empty/malformed |
   | `OwnerOnlyCreateIfAbsentTests` | `Ghcp.CodecTests` | 3 | creates an absent file with content, returns true and owner-only mode/DACL; existing file left byte-identical and returns false; two concurrent creates yield exactly one true and the winner's content |
   | `ProcessLivenessTests` | `Ghcp.CodecTests` | 3 | current process -> Running; live child -> Running; waited exited child -> Exited (real current-OS implementation on every tier-1 RID) |
   | `AccountRegistryThresholdsTests` | `Ghcp.CodecTests` | 1 | committed `docs/evidence/0013b-account-registry-ghe/count-thresholds.json` equals parsed `count-thresholds.oracle.json` entry for entry |
   | `AccountRegistryMutationPlanTests` | `Ghcp.CodecTests` | 1 | every planned mutation id unique, `caught`, red+green logs exist (early return only while `mutation-plan.json` is absent) |
   | `AccountRegistryProvenanceTests` | `Ghcp.CodecTests` | 1 | GHE fixture tree (`Fixtures/GitHubEnterpriseDomain`) claimed exactly once with matching sha256; probe manifests list goal+evidence inputs, pinned commit/clean; generator closure reaches pinned ghc-proxy src and parser declares mdast/GFM inputs; then the two 0013b smoke check names are `pass` in `artifacts/smoke.json`/`GHCP_SMOKE_RESULTS` (the smoke assertion is last; early return only while that artifact is absent after every other assertion passed) |
   | `AccountMigrationStartTests` | `Ghcp.HostTests` | 16 | single account migrates+writes accountRouting; preserves other config keys+credential bytes; uses active account name+credential gheDomain; device-flow then migration writes default routing; multi-account warns+stays legacy; incompatible name warns+stays legacy; github-token flag skips migration with the exact warning; github-token env skips migration with the exact warning; ghe flag skips migration with the exact warning (including empty `--ghe-domain ""`); empty/whitespace github-token does not skip migration; migration persistence failure exits 1+rolls back; startup recovers unfinished journal before config; refuses live-owner journal; recovers dead-owner journal then migrates; migrated single account serves loopback/base/dedicated; routing+ghe flag ghc-proxy message |
   | `GheCommandTests` | `Ghcp.HostTests` | 23 | start `--ghe-domain` derives URLs; start with `--github-token` uses config `gheDomain` over stored credential; start empty flag clears configured domain; start device flow with config `gheDomain` persists credential `gheDomain` and `config.json` `gheDomain`; GHE promotes individual to enterprise and keeps business; `--github-token`+`--ghe-domain` allowed without routing; auth account domain beside credential; auth without account writes config gheDomain; auth without account on absent config.json creates `{}` when no effective domain (no GHE); auth without account on malformed config.json warns `Failed to parse config.json: <reason>. Using defaults.` then `Could not read existing config.json: <reason>. Starting fresh.` and replaces it with only gheDomain; auth `--account default` writes credential only; auth empty clears stored domain+config; check-usage credential domain over config; check-usage device flow persists credential `gheDomain` and `config.json` `gheDomain`; legacy start/auth/check-usage credential without gheDomain plus config gheDomain gives public GitHub; check-usage config domain without credential; invalid `--ghe-domain` flag exits 2 with message; invalid config `gheDomain` exits 1 for start/auth/check-usage; start stored domain change reauthenticates with warning; start stored domain change re-auth persists the new domain (no second re-auth); non-interactive stored domain change exits 2; routed account uses credential domain and ignores config gheDomain; routed invalid credential domain fails start |

   **AOT parity.** The CodecTests `@total` and `@passed` from the JIT TRX equal those from the TRX the AOT
   executable writes under `test --aot`, on every tier-1 RID the matrix runs. All suites above are
   platform-neutral (no Windows-only test methods); `OwnerOnlyCreateIfAbsentTests` and `ProcessLivenessTests`
   run the current RID's real implementation, every other Codec suite is platform-neutral, and both migration/GHE
   suites are HostTests. Codec total 89; Host total 39.
4. **Behavior checks behind the counts.**
   - Transaction tests drive a fake `IOwnerOnlyFileStore` with scripted failures at each write/delete step and a
     fake `IProcessLiveness`; they assert exact bytes restored (including BOM and trailing newline of
     `credentials.json` vs none in `config.json`), journal absent/left in place per step, ownership map cleared,
     and exact exception messages/statuses. Registry bootstrap/rebase/error tests use a real temp directory behind
     the fake store and assert config bytes, journal presence during steps, rethrow/rollback, 409 conflict,
     in-memory snapshot restore, stored base/default preservation on bootstrap, and the routed table installed
     through `configure` after commit before binding; no in-journal publish or republish is exercised here (0016).
     Platform seam tests
     (`OwnerOnlyCreateIfAbsentTests`, `ProcessLivenessTests`) run the real per-OS implementations on every tier-1
     RID and assert exclusive create true/false without modifying an existing file, owner-only mode/DACL, and
     Running/Exited liveness.
   - Migration start tests run `StartCommand`/`GhcpCli` with a temp `GHCP_HOME`, fake environment and loopback mock;
     they assert the exact `config.json` bytes (other keys preserved), unchanged credential bytes, warnings on
     multi-account/override/incompatible-name paths (including the exact `Dashboard named-account migration is
     unavailable while a process-wide GitHub token or GHE tenant override is active.` sentence), empty/whitespace
     token not skipping, empty `--ghe-domain` skipping, no write on unavailable migration, recovery-before-read,
     and exit codes/messages.
   - GHE tests assert normalized rows/messages, `applyGheDomain` promotion (business unchanged), URL derivation,
     actual request hosts through a recording handler/mock (`https://api.company.ghe.com/...` and
     `https://company.ghe.com/...` when no override; override wins when configured), auth persistence,
     `--ghe-domain ""` clearing, `auth --account default` writing only the credential, credential-first domain
     precedence (credential without `gheDomain` plus config `gheDomain` gives public GitHub; `--github-token`
     legacy start uses config `gheDomain`), the stored-domain-change warning/re-auth on `start` only, legacy
     unnamed device-flow persistence on `start` (origin and re-auth) and `check-usage` writing credential
     `gheDomain` and `config.json` `gheDomain` (including the config-only `gheDomain` origin at `start`), and the
     malformed-config reader warning followed by the writer warning.
   - `ConfigFileStore` tests assert exact output bytes (not parsed equality) for indent, no trailing newline, key
     order, escapes/lexemes, duplicate collapse, `{}` on last removal, and unchanged file bytes on every error
     path; the concurrency test holds the first update's write behind a gated fake store until the second update
     is queued, releases it, and asserts both fields survive with no lost write.
   - Hostname selection/421 and per-account isolation behavior are 0013a's; 0013b's migration start tests assert
     the migrated routing serves loopback/base/dedicated with the existing 421 behavior.
5. **Test quality (binding).** One mutation id per right-hand-column entry below, 21 in total, all `caught`
   (no `not run` row: every target is under `src/`/`tests/`, the only roots `EvidenceResults.mutationPathAllowed`
   admits). Ids are `t01`-`t05`, `m01`-`m05`, `g01`-`g05`, `c01`-`c06`.

   | Area | Proof tests (inputs) | Mutation each must catch |
   |---|---|---|
   | Transaction and journal rollback | `AccountManagementTransactionTests` begin/commit/rollback/recover/fault cases; `AccountManagementMutationTests` rollback/failure cases | **t01** skip restoring the credentials snapshot in recovery/rollback; **t02** overwrite an existing journal instead of create-if-absent in `begin`; **t03** skip the ownership check in `commit`; **t04** skip `IProcessLiveness` in `recover` (allow live-owner recovery); **t05** swallow a rollback failure instead of throwing the recovery message |
   | Legacy migration | `LegacyAccountMigrationTests` prepare/bootstrap; `AccountMigrationStartTests` migration/warning/rollback cases | **m01** accept a multi-account store in `prepareLegacySingleAccountRoutingMigration`; **m02** set the migrated dedicated hostname to `default.localhost` instead of `default-account.localhost`; **m03** use the first sorted account instead of `activeAccount` as the migrated default; **m04** run migration when `--github-token`/`GHCP_GITHUB_TOKEN`/`--ghe-domain` is present; **m05** catch and continue after a bootstrap persistence failure instead of rolling back and failing startup |
   | GHE derivation and rejection | `GheDomainTests` normalize/apply/build cases; `GheCommandTests` rejection/derivation/persistence cases | **g01** drop the `domain == "ghe.com"` guard (accept bare `ghe.com`); **g02** derive `https://<domain>` as the API base instead of `https://api.<domain>`; **g03** omit individual->enterprise promotion in `applyGheDomain`; **g04** remove the `--ghe-domain`+`accountRouting` rejection; **g05** drop the ASCII fallback so a non-ASCII host is punycoded instead of rejected |
   | `ConfigFileStore` semantics | `ConfigFileStoreTests` exact-byte/order/error/gated-concurrency cases | **c01** append a trailing newline to the written config; **c02** append new keys at the start or reorder existing keys; **c03** write `null` for an absent update instead of removing the key; **c04** ignore `failOnReadError` and start fresh on every read error; **c05** re-serialize unknown top-level values through `JsonNode`/`JsJsonWriter`, normalizing lexemes/escapes; **c06** remove the per-path in-process write gate so concurrent updates lose writes |

   **How the table is judged.** `probes/parse-mutation-plan.ts` parses this table and the evidence mutation table
   with mdast + GFM and writes `probes/mutation-plan.json` as `[{area, entry, id, result}]`; `result` is derived
   from the evidence row (`red` plus both logs => `caught`; `not run` only with a stated reason), never copied from
   a hardcoded value. `AccountRegistryMutationPlanTests` (STJ, its own `EvidenceRoot`) asserts every entry has an
   id, ids are unique, every result is `caught`, and both logs exist; it returns early only while the plan file is
   absent (non-final commits). Mutate the copy production executes (`ConfigFileStore`,
   `AccountManagementTransaction`/`AccountRegistry`, `LegacyAccountMigration`, `GheDomainNormalizer`), never tests
   or fixtures. `not run` may not exceed 10% of the table.
6. **Evidence (0002c/0002e layout).** `docs/evidence/0013b-account-registry-ghe.md` plus its directory
   `docs/evidence/0013b-account-registry-ghe/`; `evidence-guard` passes over it. No `evidence-clauses` receipt is
   used by this goal, and no other goal's evidence tree is edited.
   - Mutations, one id per test-quality mutation: `<id>.json`
     (`{schema:2, commit, command, mutation:{path,line,old,new}, restored:{path,line}}`) and
     `<id>.{red,green}.trx` logs; recorded only on committed SHAs that are ancestors of `HEAD`
     (`git merge-base --is-ancestor`, exit code only), one mutation per run, the mutated line restored before the
     green run. The `Mutation` cell carries the exact `<path>:<line>` code span; the `Test` cell is the TRX class
     and display name. The evidence table is under `## Mutation proofs` with
     `| Id | Mutation | Test | Red log | Green log | Result |`; each result is `red` (the guard maps it to
     `caught` in the plan).
   - Judging artifacts: `gate.json`, `smoke.json` with the two 0013b checks, `count-thresholds.json` with its
     probe oracle, `filtered-counts-*` contents under `artifacts/counts/0013b/<project>/<rid>/`, the base-red
     outputs under `artifacts/0013b/base/` (TRX for the exit-8 commands and `smoke.json`), `mutations/`, and
     `probes/` with its manifests and extracted JSON. The base-red smoke artifact is cited with the check-name
     assertion; the base TRX commands record exit 8 / `@total = 0`.
     The moved `failed publish republishes previous` row belongs to 0016's evidence plan, not 0013b's.
   - Design edits of the implementation PR are committed before the evidence-only commits; no pass condition is
     satisfied by a docs-only commit.
   - **Merge.** Squash title `feat: Goal 0013b Account registry, legacy migration and GHE Cloud (#N)`;
     `Done` becomes the first word of `Status:` and of the `docs/design.md` goal-table cell for 0013b;
     `0013b-account-registry-ghe` is appended to `.harness/evidence-frozen.txt`.
7. **Constraints that must hold.** Legacy single-account behavior without `accountRouting`/`gheDomain` stays
   byte-identical (same origin precedence, banner, routes, smoke checks, 0001-0019a behavior) except the migrated
   single-account routing converting the store at startup as section C specifies, the banner URL using `localhost`,
   and the legacy unnamed device-flow persistence: `auth` without `--account`, `start`'s device-flow origin and
   stored-domain-change re-auth, and `check-usage`'s device-flow origin always write the credential with the
   effective `gheDomain` and write `config.json` `gheDomain` through `ConfigFileStore`
   (`token.ts:315,317-322`, `failOnReadError=false`). They create `{}` when `config.json` is absent (even with no
   GHE), remove the key when the effective domain is absent, warn `Could not read existing config.json: <reason>.
   Starting fresh.` and replace a malformed `config.json` (after the 0004 reader's own `Failed to parse
   config.json: <reason>. Using defaults.`, `ConfigFileReader.cs:190-202`); the covering `GheCommandTests` rows
   are the `auth` absent-file/no-GHE and malformed-config rows and the `start`/`check-usage` device-flow
   persistence rows. Existing ghcp saved `gheDomain: null` and never touched `config.json`
   (`StartCommand.cs:542-556`, `CheckUsageCommand.cs:154-164`); this is a deliberate parity change. Every existing
   smoke/unit/fixture result stays green or is updated only where this goal
   replaces a 0013b refusal pin (listed in Starting point). No second account-name/hostname normalizer; no second config
   reader/writer; no new HTTP routes; no `OperatingSystem.Is*` outside `Platform/`; no new package; `StartCommand`'s
   migration orchestration lives in the `AccountRegistry` slice and the smoke checks in the new
   `.harness/SmokeAccountRegistry.fs`, keeping `StartCommand.cs` and `.harness/Smoke.fs` under the 800-line
   ratchet; no changes to
   `UpstreamAdmissionQueue`, `UpstreamDispatcher` recovery semantics, `RequestGuardChain` semantics or any
   translator/wire adapter beyond constructor/runtime access (0012's observers and schedules stay unchanged).
8. **Failure control.**
   - Stop and report before code if: the pinned ghc-proxy checkout cannot be pinned clean at `ee0b3d56`; a probe
     table cannot be regenerated; a journal recovery/rollback case cannot be made deterministic without a real
     cross-process crash; a GHE `.ghe.com` URL cannot be tested without loopback; or the runtime integration would
     require changing 0012's admission/recovery behavior or 0013a's selection/421/table contracts.
   - Oracle/probe disagreement: the pinned oracle wins; where ghcp's recorded delta applies
     (`routing-idna-ascii`, `config-write-lexemes`, `ghe-base-url-override`, `cli-usage-exit`,
     `m365-routing-pending` stays from 0013a), the delta row and test carry it; never loosen an assertion to fit.
     `config-m365-merge` belongs to 0019b.
   - Never leave loopback; no live probe; never log tokens, secrets or prompts.
   - Rows are never thinned to fit the window. If the run overruns, stop and report what is done and what is left.
9. **Size.** Honest estimate 11.0 h (<= 12 h rule, no waiver; r3's 10.0 h estimate was thin in rows D and E).
   Components:

   | Work | Hours |
   |---|---|
   | A. `ConfigFileStore` writer (lexeme/order preservation, exact bytes, error paths, snapshot, deterministic gate) + 22 cases | 1.5 |
   | B. `GitHubEnterpriseDomain` slice + `start`/`auth`/`check-usage` GHE precedence, persistence, domain-change re-auth on `start` + 26 Codec + 23 Host cases | 3.0 |
   | C. `AccountManagementTransaction` journal, recovery, `IProcessLiveness`, `IOwnerOnlyFileStore` if-absent + Platform seam suites (6 cases) + 17 cases | 2.25 |
   | D. `AccountRegistry` bootstrap/rebase/errors/configure install + `LegacyAccountMigration` + 9+6 Codec + 16 Host cases | 2.0 |
   | E. Probes/GHE oracle/fixtures, 3 evidence tests, count thresholds, import regression/schema compatibility | 1.0 |
   | F. Smoke cases (new `.harness/SmokeAccountRegistry.fs`), `ci.yml` step, timeout-policy/test list edits, design docs, gate/AOT, evidence assembly | 0.5 |
   | G. 21 mutation ids (`t*`, `m01`-`m05`, `g*`, `c01`-`c06`) with red/green TRX logs | 0.75 |
   | **Total** | **11.0** |

## Out of scope

- Dashboard account UI (0018) and the dashboard account HTTP API (0016): the `AccountRegistry` add/remove/default
  mutations, `GetSnapshot()` (sorted with `StringComparer.InvariantCulture` like `manager.ts:196-202`'s
  `localeCompare`; active-account replacement after a remove sorts with `StringComparer.Ordinal`, matching
  `credentials.ts:182`'s code-unit `.sort()`), their 409/404/400/500 messages, the `GitHubTokenStore` create-only
  and remove-account operations, the dashboard `POST .../accounts/bootstrap` route and its guard branches/rows
  (`parseHostname` 400, already-enabled 409, hostname-equals-base 400), the mutation serialization queue and the
  in-journal table publish/republish are 0016's (31 `DashboardAccountMutationTests` cases). The
  device-auth add-account session orchestration (ghc-proxy
  `AccountManager.beginAddAccount`/`completeAuthenticationSession`) is 0016 as well. 0013b adds no HTTP route.
- M365 goals 0019/0019a/0019b, `--upstream m365`, `--msc-auth-account`, `m365.*` binding, the M365 target runtime
  and its dashboard API; multi-account routing of the M365 target (0019b). `ConfigFileStore`'s `m365` merge
  (delta `config-m365-merge`), the M365 `persistOrFail` messages and the M365 target methods are 0019b's; the
  `m365` name reservation and routing refusal stay 0013a's.
- Responses emulator local state (0015); per-account `RequestActivity`/dashboard projections (0016).
- Benchmark work (`bench macro`/`compare`/`report`, thresholds, 0022-0024); 0007b corpus and corpus guard; 0009/
  0010a/0010b translation cells.
- Changing 0012's admission/recovery/guard semantics, 0005/0006/0008 shaping, `ErrorDialect` (421 reuses its
  path rule), or the error dialect envelopes for existing routes.
- Any CLI subcommand other than adding `--ghe-domain`/`--ghe` to `start` and `auth`; `debug`/`selfcheck` (0021);
  release/distribution (0021); container image `GH_TOKEN`/entrypoint (P2).

## Design-doc edits the implementation PR makes (same PR)

This activation PR changes the goal files, design references and other goal prerequisites only; `docs/design.md`'s
goal-table cell for 0013b stays `Provisional` until merge so the lifecycle check sees a non-`Done` file and a
non-`Done` cell.

- **security.md**: owner-only `0600`/DACL journal `account-management-transaction.json` created atomically if
  absent, recovered at `start` before config, live/unknown owner refused, invalid journal fails closed; `gheDomain`
  per-credential storage and base-URL override precedence; every legacy unnamed device-flow persistence (`auth`
  without `--account`, `start` origin and stored-domain-change re-auth, `check-usage` origin) writes the credential
  `gheDomain` and `config.json` `gheDomain` through `ConfigFileStore` (`token.ts:315,317-322`,
  `failOnReadError=false`), creating `{}` when the file is absent, removing the key when the domain is absent, and
  warning + replacing a malformed file (the reader's `Failed to parse config.json: <reason>. Using defaults.` then
  the writer's `Could not read existing config.json: <reason>. Starting fresh.`). (Token origins, 421 and routed
  `--show-token` are 0013a.)
- **parity-matrix.md**:
  - rows: GHE Cloud domain (`--ghe-domain`/`--ghe`, `gheDomain`, per-account credentials, `start`/`auth` flags)
    → 0013b; account management transaction/journal + legacy single-account migration → 0013b; `config.json` row
    (writer landed, unknown keys preserved, `gheDomain` now applied and its refusal removed, `accountRouting`
    applied by 0013a, `m365` merge 0019b) → `0004 (reader), 0004c (upstream trust), 0013a (routing), 0013b
    (writer, gheDomain; `auth` without `--account`, `start`'s device-flow origin and domain-change re-auth, and
    `check-usage`'s device-flow origin write the credential `gheDomain` and `config.json` `gheDomain` through it,
    creating `{}`
    when absent and warning + replacing malformed content), 0019b (m365 merge)`; `start`
    flags row (`--ghe-domain/--ghe` 0013b, including legacy `start` device-flow and domain-change-re-auth
    persistence of credential + config `gheDomain`; `--upstream m365`/`--msc-auth-account` 0019b) →
    `0013b, 0019b`; `auth` row (`--ghe-domain`/`--ghe`, and the credential + `config.json` `gheDomain` write
    without `--account`); `check-usage` row (GHE `gheDomain` acceptance; device-flow origin persists credential +
    config `gheDomain`) → `0004b, 0013b`;
    `import-ghc-proxy` row (copies `accountRouting`/`gheDomain` unchanged) → 0013b;
    dashboard account API row `0016 (API, dashboard bootstrap route and its guards, add/remove/default mutations,
    mutation serialization queue, registry snapshot, credential create/remove on the 0013b transaction)`;
    account management row adds
    `0016 (dashboard bootstrap guards, mutation serialization queue, registry mutations/snapshot, in-journal
    publish/republish)`.
  - deltas: new `config-write-lexemes` (none) and `ghe-base-url-override` (none) here; `config-m365-merge` (none)
    is 0019b's; extend `routing-idna-ascii` to GHE
    hostname normalization (`bücher.ghe.com`, `a%41.ghe.com`); note `cli-usage-exit` covers invalid `--ghe-domain`
    exit 2. `m365-routing-pending` already landed with 0013a. No `bench/scenarios/known-deltas.json` entry is due
    (all new deltas are bytes `none`); no `DeltaIds` fixture allowlist change is needed unless a fixture carries a
    `deltas` entry (fixtures carry `delta` strings only).
- **slice-map.md + `.harness/slice-dependencies.txt`**: new slices `AccountRegistry`, `GitHubEnterpriseDomain`;
  `GhcpConfiguration` gains `ConfigFileStore` (m365 merge extension is 0019b's); `Platform` gains
  `IProcessLiveness` and
  `IOwnerOnlyFileStore.TryWriteAtomicallyIfAbsentAsync`; 0013b's rows of section A; `slice-map.md:173` already names
  `AccountRouting`'s `AccountRuntime` from 0013a.
- **design.md** (implementation PR, at merge): goal-table cell for 0013b becomes `Done` with first word `Done`;
  D11 removes the `gheDomain` "refused until" clause and records the per-account credential origin/GHE rule
  (0013a removed the `accountRouting` clause). D9 token encoding unchanged (journal text snapshot is not a token
  change).
- **harness-and-ci.md**: 0013b smoke cases (in `.harness/SmokeAccountRegistry.fs`), 0013b capture step, the new
  `IOwnerOnlyFileStore` create-if-absent and `IProcessLiveness` seams, and the 0013b evidence layout
  (R-COUNTS/R-SELFTEST/no receipt); no new guard.
- No edit to merged Done `goals/0004` (frozen; its generic `0013` references stay); 0004's reader contract is
  unchanged.

## Change log

- **r2 (2026-12-26, contract lane).** Split the former `goals/0013-multi-account-routing.md` into 0013a and 0013b
  under the 12 h ceiling with no waiver. 0013b holds `ConfigFileStore` (open items `config-write-lexemes` and
  `config-m365-merge` unchanged from r1 in that split), the account management transaction/journal with fault-injection
  rollback (v2/v1 text snapshots, exclusive create via `IOwnerOnlyFileStore.TryWriteAtomicallyIfAbsentAsync`, owner
  liveness via `Platform/IProcessLiveness`, recovery at `start` only), the `AccountRegistry` mutations, legacy
  single-account migration, GHE Cloud (`--ghe-domain`/`--ghe`, `gheDomain`, `.ghe.com`, routed/legacy precedence,
  `accountRouting` rejections, 0004/0003 refusals removed) and `import-ghc-proxy`/schema compatibility. Ordering is
  0013a then 0013b because 0013b consumes 0013a's routing types and runtime table; 0013a is independently
  mergeable. Case split keeps the former 149 Codec + 65 Host = 214: 117 Codec + 31 Host here, 32 Codec + 34 Host
  in 0013a; the six evidence cases become three per half (thresholds, mutation plan, provenance+smoke). Size
  tables re-derived to sum correctly (0013b 8.25 h; 0013a 8.0 h; the combined r1 table's component rows summed to
  17.5 h rather than its stated 16.25 h), including the corrected reference path `src/lib/config.ts:241-310`
  (m365 merge `:289-295`).
- **r3 (2026-12-26, contract-lane fix round 2 after review of `6148a933`).** Applied P2-1 Option A: moved the
  `AccountRegistry` add/remove/default mutations (27 cases), `GetSnapshot()`, the `GitHubTokenStore` create-only/
  remove-account operations and their 400/500 messages to 0016; moved the `ConfigFileStore` `m365` merge (3 cases,
  the moved `m365`-merge mutation, r2's `c05`), the M365 persist messages and M365 target methods to 0019b. 0013b now ships only
  production-called code (journal/bootstrap/rebase used by migration, GHE, ConfigFileStore writer, Platform seams
  used by the journal). Restored the migration-skip warning branch and message in section C; corrected GHE
  effective-domain precedence per command and added the credential-without-`gheDomain` case; resolved
  `auth --account default`; fixed empty-token vs `--ghe-domain` presence semantics; corrected the P2-8 reference
  lines and `GhcProxyImporter.cs`; added counted `OwnerOnlyCreateIfAbsentTests`/`ProcessLivenessTests` and made the
  ConfigFileStore concurrency test deterministic; scoped the domain-change warning to `start`; fixed one-choice
  mutation ids and provenance ordering; added `StartCommand -> AccountRegistry` and dropped redundant/obsolete
  AccountRegistry rows; replaced the hour table with the honest 10.0 h estimate; gave 0013b its own branch/worktree
  statement; moved smoke checks to `.harness/SmokeAccountRegistry.fs`; named delta `ghe-base-url-override`.
  Counts are now 93 Codec + 34 Host = 127 (0013a 29 + 35 = 64; total 191).
- **r4 (2026-12-26, contract-lane fix round 3 after review of `50532a42`; merged `origin/main` `fa372972`).**
  Merged Goal 0009's `origin/main` (`fa372972`) into `feat/0013-multi-account-routing` before this fix (merge commit
  `b312f642`), and restated 0009 as merged, not a dependency; placed the 0013b capture step after
  `Capture Goal 0009` (`ci.yml:183-186`) and added 0009 to the job list. Applied P1-A Option A consistently: 0013b's
  migration writes and commits `config.json` `accountRouting` through the journal first and installs the routed table
  through `AccountRuntimeTable.configure` before binding; `0013b`'s "bootstrap failure" row asserts config rollback
  and exit 1 only; the `failed publish republishes previous` row, the in-journal publish/republish code and mutation
  `m05` moved to 0016. Pinned the rebase default `previous = update.previous ?? { ...next, hostnames: {} }` (stored
  base/default win on bootstrap) and moved the `removedTargets` branch and `drops removed target hostnames` row to
  0016. Recorded `auth`'s unconditional `config.json` `gheDomain` write as a legacy-behavior exception with two
  `GheCommandTests` rows. Counts are now 91 Codec + 36 Host = 127 (0013a 29 + 35 = 64; total 191); mutations 20;
  honest estimate 11.0 h.
- **r5 (2026-12-26, contract-lane fix round 4 after review of `ae68f53c`).** Applied P1-B: every legacy unnamed
  device-flow persistence — `start`'s device-flow origin and stored-domain-change re-auth, `check-usage`'s
  device-flow origin, `auth` without `--account`, and `start`'s `--ghe-domain`-only override branch — writes the
  credential with the effective `gheDomain` and `config.json` `gheDomain` through `ConfigFileStore`
  (`failOnReadError=false`, `token.ts:315,317-322`), a deliberate parity change from ghcp's `gheDomain: null` /
  no config write (`StartCommand.cs:542-556`, `CheckUsageCommand.cs:154-164`); stated in section D, section C's
  override branch and migration notes, constraint 7, the security/parity edit bullets, and three added
  `GheCommandTests` rows (the malformed-config row now asserts the reader warning then the writer warning).
  Applied P2-A: restored `m05` ("catch and continue after a bootstrap persistence failure instead of rolling back
  and failing startup"), 21 mutation ids; deleted the bogus `m05` moved sentence; 0016's republish mutation is new
  id `d01`. Applied P2-C Option A: moved the two bootstrap guard rows (`already enabled 409`, `hostname equals
  base 400`) and the three `bootstrapRouting` guards (`parseHostname` 400, already-enabled 409,
  hostname-equals-base 400) to 0016 with the dashboard `POST .../accounts/bootstrap` route;
  `AccountManagementMutationTests` 11 -> 9. P3: 0013b does not port the mutation serialization queue (0016 owns
  it with the concurrent mutations); corrected the `ConfigFileStore` slice-map citation to `:140`; 0016's dead
  `disableAccountRouting()`
  requirement replaced (that branch is only in the startup-failure path, which exits); malformed-config row asserts
  both warnings. Counts are now 89 Codec + 39 Host = 128 (0013a 29 + 35 = 64; total 118 Codec + 74 Host = 192);
  mutations 21; honest estimate 11.0 h.
- **r6 (2026-12-26, implementation PR).** Fixed the stale case-split cross-reference: merged 0013a (PR #38) is
  33 Codec + 37 Host = 70, verified against its `count-thresholds.json` (27+3+1+1+1 = 33 Codec and 25+12 = 37
  Host), so 0013b 89 Codec + 39 Host = 128 plus 0013a 70 is 122 Codec + 76 Host = 198.
