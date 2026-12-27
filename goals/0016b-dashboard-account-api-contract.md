# 0016b - Dashboard account API, account mutations and device auth

Status: Done (2026-12-27, contract lane r2; split from former 0016 under the 12 h ceiling with no waiver: 0016a
~11.75 h, 0016b ~10.75 h, 0016c ~4.5 h; combined ~27.0 h, band 24-29 h)

Prerequisite: **0016a merged** (`0016a-observability-dashboard-api`), which itself requires 0013a (`66f342b1`, PR
#38), 0013b (`039b0e2f`, PR #41), 0012 (`28eb2963`, PR #22), 0009 (`fa372972`, PR #34), 0010a (`2de43cb9`, PR #39),
0003 and 0004. Re-verify the starting point on the 0016a merge commit before dispatch and stop if its contract
types/quota cache/accessor differ.

**Split and ordering.** This is the second of three contracts split from former 0016 (split 2026-12-27; r1 review
fixes 2026-12-27). 0016a owns the request observability store, correlation, loopback CORS, base dashboard access
guard/base headers, quota cache, monitor GETs (`overview`, `requests`, `models`, `behavior`), the read-only account
snapshot/accessor (and routed-start registry construction/attachment), and the catalog/usage fields those
projections read. 0016b owns the **account mutation surface**: `AccountRegistry`
`addAccount`/`removeAccount`/`setDefaultAccount` and `bootstrapAccountRouting` (guard prefix then delegate to 0013b's
unchanged `BootstrapRoutingAsync`) with the 0013b
transaction/journal and in-journal publish/republish (`d01`), the mutation serialization queue, `GitHubTokenStore`
create-only/remove-account operations, device-auth add-account session orchestration (32-session cap, shutdown), the
account API routes (`GET/POST /dashboard/api/accounts`, `POST /dashboard/api/accounts/bootstrap`,
`GET /dashboard/api/account-auth/:id`, `POST /dashboard/api/accounts/default`, `DELETE /dashboard/api/accounts/:name`),
the mutation half of the dashboard content-type guard, and the deferred 0013a mutation behaviors. 0016c owns
`POST /dashboard/api/refresh`/`DashboardMetadataRefresher` and the contract export (`DashboardContract`,
`tools/Ghcp.ContractExport`, `ui-contract`, `contract/dashboard/*.schema.json`). 0016b depends on 0016a only; it has
no dependency on 0016c and must land after 0016a. All three contracts are <= 12 h without dead code, a temporary pin
or thinned rows (see Size); no owner waiver is required. Case split (new, exact): 0016a **89 Codec + 62 Host = 151**;
0016b **58 Codec + 27 Host = 85**; 0016c **21 Codec + 4 Host = 25**; series **168 Codec + 93 Host = 261**, 33
mutations, 6 smoke checks.

**Pinned reference.** ghc-proxy at `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` (clean checkout at
`Q:/.tools/temp/ghc-proxy-ee0b3d56`, verified 2026-12-26). Every rule, message and threshold below cites that commit.

## Why

ghcp currently persists account routing only at startup migration (0013b); an authenticated process cannot add a
second account, remove one, or switch the default from the dashboard, and there is no device-auth session
orchestration or create-only/remove credential persistence. The dashboard account API is the only writer that needs
mutation serialization, runtime-table publish before journal commit with republish on failure, and refresh-loop
cleanup only after commit. The legacy unmigrated single-account process attaches no mutable registry and the
dashboard bootstrap route answers 409 unavailable; the routed/migrated process has routing enabled, so its dashboard
bootstrap route reaches the already-enabled 409 only (the hostname-equals-base guard stays testable at Codec level
against a routingEnabled:false registry; the startup migration keeps 0013b's after-commit Configure path).

## Starting point (verified on `main` `039b0e2f`, 2026-12-27, after 0013a/0013b merged; 0016a expected merged first)

- **No account mutations.** `AccountRegistry` (`AccountRegistry.cs:16-281`) exposes `GetRoutingSummary()` and
  `Compile`/`ConfigureRoutedTable`; its constructor and startup calls come from `LegacyAccountMigration` and
  routed startup (`RoutedAccountStartup.cs:86,134`). There is no `AddAccountAsync`, `RemoveAccountAsync`,
  `SetDefaultAccountAsync`, `BootstrapAccountRoutingAsync`, mutation queue, `GetSnapshot()` (added by 0016a) or
  in-journal publish/republish. `GhcpApplication` (`GhcpApplication.cs:41-249`) has no `AccountRegistryAccessor`
  until 0016a adds the accessor and routed-start registry factory; `StartCommand` (`StartCommand.cs:489-531`)
  attaches the 0013b migrated registry after its untouched after-commit bootstrap. The dashboard route does not exist (`GhcpEndpointMap.cs:10-23`);
  no `/dashboard/api/*` endpoint is mapped, so `POST .../accounts` is an unknown route today.
- **No credential mutation API.** `GitHubTokenStore` (`GitHubTokenStore.cs`) has `Load`/`SaveAccountAsync` (`:64`); it
  has no create-only write (reject existing account, left unchanged) or remove-account operation (delete entry,
  replace active with first remaining sorted code-unit, delete file on last). Its error paths do not carry the
  ghc-proxy `credentials.json at <path> ... The file was left unchanged.` messages.
- **No account API/device-auth sessions.** `GitHubDeviceFlowClient` (`GitHubDeviceFlowClient.cs:247`) has
  `GetUserAsync` for the standard auth flow; there is no `AccountAuthenticationOrchestrator`, session map, 32
  reservation cap, session public shape (`pending`/`succeeded`/`failed`, authorization code/verification URI/poll
  interval/expiry), abort-on-shutdown, or pending/completed pruning. No route or request schema for add/bootstrap/
  default/delete/account-auth exists.
- **No contract export in this goal.** `tools/` has only `Ghcp.LoadClient` and `Ghcp.MockUpstream`; `contract/`,
  `UiContract.fs`/`ui-contract` and `tools/Ghcp.ContractExport` are 0016c's.
- **Deferred 0013a behaviors not yet verifiable.** 0013a's contract deferred: in-flight requests keep their
  captured runtime across a runtime-table publish; unchanged runtimes keep object identity; a default-account change
  moves only the base hostname and `127.0.0.1` alias; a removed account's refresh loop stops only after the journal
  commits. They need the mutation callers here.
- **Pins on merged 0013b.** `AccountManagementMutationTests` stays **9 cases** untouched, including
  `MigrationInstallsRoutedTableThroughConfigureAfterCommit` (`AccountManagementMutationTests.cs:251`), which pins
  0013b's startup after-commit `Configure` path. `LegacyAccountMigrationTests` stays **6 cases** with
  `BootstrapFailure` (`:144`) untouched. Frozen 0013b evidence mutation `m05` mutates `AccountRegistry.cs:114` and
  cites only `Ghcp.CodecTests.LegacyAccountMigrationTests.BootstrapFailureRollsBackConfigAndLeavesLegacyTable`; no
  0016b mutation or test rewrites either 0013b suite. `RoutedHostApp`, `HostFixture`,
  `HostTestTimeoutPolicyTests` and `CodecTestTimeoutPolicyTests` pin class lists; `.github/workflows/ci.yml:199-202`
  is the 0013b capture step.

## Reference map (pinned `039b0e2f`; ghc-proxy `ee0b3d56`)

**ghc-proxy reference (`src/`):**

- `accounts/manager.ts:100` `MAX_AUTHENTICATION_SESSIONS = 32`; `:155-361` `AccountManager`:
  `shuttingDownError` (`:102-104`: `AccountManagementError('Account management is shutting down.', 503)` — the exact
  error for every shutdown path, including a session completing after stop and every mutation asserted before/inside
  the queue; no 409 fallback);
  `getAccountSnapshot` (`:192-206`, sorted `localeCompare`), `getRoutingSummary` (`:208-214`),
  `bootstrapAccountRouting` (`:218-246`; `assertRunning` before parse hostname, parse hostname, serialized, already-enabled 409
  `Named-account routing is already enabled.`, hostname-equals-base 400, persistRouting in-journal failure
  `Could not enable named-account routing.`, sets `routingEnabled = true` after commit); `beginAddAccount`/
  `getAuthenticationSession`/`waitForAuthentication` (`:249-270`), `setDefaultAccount` (`:272-305`: routing-disabled
  409, parse name, serialized, missing 404 `Account "<name>" does not exist.`, same-default no-op, persistRouting
  in-journal failure `Could not switch the default account.`); `removeAccount` (`:308-360`: reserved in-progress
  account 409, missing 404, only account or default 409 `Choose another default target before removing this
  account.`, removeAccount in-journal failure `Could not remove the account.`, delete known name, stop refresh
  cleanup after commit); `:568-817` authentication/session and commit machinery:
  `startAccountAuthentication` (`:568-650`: assertRunning, routing-disabled 409 `Enable named-account routing before
  adding another account.`, parse name/hostname/gheDomain, reserved m365 409 `The account name "m365" is reserved
  for the Microsoft 365 gateway.`, hostname===base 400 `A dedicated account hostname must differ from the base
  hostname.`, known/reserved account 409 `Account "<name>" already exists or is being authenticated.`, hostname
  409 `Hostname "<host>" is already configured or reserved.`, makeRoom, reserve sets, create AbortController,
  beginAuthentication failure 502 `Could not start account authentication.` with reservation release, stopped after
  begin abort/stopRefresh/429 bound; `completeAuthenticationSession` (`:652-708`: completion, stopped check
  stopRefresh+shutdown error, runMutation commit addAccount in-journal, failure stopRefresh, known name +
  refreshCleanups after commit, session succeeded/failed generic `Account authentication failed.` except 409
  persistence conflict message, finally controller delete + release reservations); `releaseReservation`
  (`:710-713`); `makeRoomForAuthenticationSession` (`:715-745`: pending reservations + non-pending sessions count
  <32 else prune non-pending in insertion order else 429 `Too many account authentication sessions are in
  progress.`); `commitTable` (`:751-794`: in-journal applies runtime inside journal, on error republishes previous
  if applied, then adopts routing/runtimes after persist; `republishCommittedTable` (`:786-794`) republishes
  `configureAccountRuntimes(this.routing, this.runtimes)` when `routingEnabled` and calls `disableAccountRouting()`
  otherwise; ghcp does not port `disableAccountRouting()` because 0013b's startup bootstrap stays on its after-commit
  `Configure` path and dashboard mutations run only with routing enabled, so ghcp's republish always
  `ConfigureRuntimes(this.routing, this.runtimes)`); `assertRunning`
  (`:796-800`); `runMutation`/`mutationTail` (`:802-806` arrival-order serialization); `assertManagedRoutingInvariant`
  (`:808-818`); `stop` (`:527-544`: abort pending controllers, await starts/settled sessions/mutation tail, stop
  all refresh cleanups and clear map).
- `accounts/persistence.ts:92-135` `createAccountManagerPersistence` (`runPersistedAccountMutation` begin journal,
  write credential if add, write routing with `previous`/`next`, `applyRuntime`, commit; rollback on failure);
  `:137-170` `writeAccountRouting` (read credentials account names, rebase `accountRouting`, compile with account
  names, conflict message 409 `config.json accountRouting was changed by another ghc-proxy process in a way that
  conflicts with this change. Restart ghc-proxy to load the saved routing, then try again.`, `failOnReadError:true`);
  `:172-199` `runPersistedAccountMutation`; `:240-246` bootstrap hostname parse 400 `Invalid account hostname.`.
- `accounts/device-auth.ts:69-136` — `beginAccountDeviceAuthentication` (normalize name, create GitHub runtime with
  GHE domain, prepare runtime, get device code, return authorization `{userCode, verificationUri, expiresAt =
  now + expires_in*1000 ISO, pollIntervalSeconds: interval}` and completion); `:108-136`
  `completeAccountDeviceAuthentication` (poll token, signal check, set githubToken, `getGitHubUser` login +
  validatedAt now, activateCopilot -> stopRefresh, signal check, loadModels with stopRefresh on error, return
  `{githubToken, runtime, stopRefresh}`).
- `lib/credentials.ts:148-168` `writeNewGitHubCredential` (createOnly true); `:170-198` `removeGitHubCredential`
  (missing account error `credentials.json at <path> does not contain account "<name>". The file was left
  unchanged.`; missing active error `credentials.json at <path> selects missing account "<active>". The file was
  left unchanged.`; delete entry; last account deletes file; activeAccount === removed -> first remaining `.sort()`
  code-unit; preserves surviving fields; 2-space LF); `:200-251` `writeGitHubCredentialEntry` (trim token, empty
  error `Refusing to persist an empty GitHub token.`; default selected account active or `default`; reserved m365
  error `The account name "m365" is reserved for the Microsoft 365 gateway and cannot hold a GitHub credential.`;
  createOnly existing error `credentials.json at <path> already contains account "<name>". The file was left
  unchanged.`; preserves unknown account fields, sets/clears `gheDomain`, Base64 UTF-8 token, 2-space LF trailing
  newline).
- `lib/account-management-transaction.ts:45-108` begin/commit/rollback/recover already ported by 0013b
  (`AccountManagementTransaction`); 0016b calls it from dashboard mutations (no new transaction format).
- `routes/dashboard/route.ts:282-355` route handlers and zod strict schemas
  (`addAccountSchema {accountName: string, hostname: string, gheDomain?: string}`, `bootstrapAccountRoutingSchema
  {hostname: string}`, `setDefaultAccountSchema {accountName: string}`; payload errors 400 exact messages
  `Invalid account authentication request.`, `Invalid account routing bootstrap request.`, `Invalid default account
  request.`; add returns 202 `{authentication: session}`; session poll 404 `Account authentication session was not
  found.`; bootstrap/default/delete return `getAccountSnapshot().routing` in envelope; unavailable 409
  `Account management is unavailable for this process configuration.`; `accountManagementError` maps
  `AccountManagementError` status/message, other errors 500 generic); `:457-483` `apiError`/`apiResponse`; guard/
  base headers from 0016a. On a routed process the dashboard bootstrap route reaches only the already-enabled 409;
  an unattached/legacy-unmigrated process has no manager and answers 409 unavailable; the hostname-equals-base 400
  is ported in the registry guard and tested at Codec level, not through a production route.
- `routes/dashboard/contract.ts:1-350` — all wire shapes and request bodies (envelope, error, quota, health, queue,
  overview, models, behavior, observed request/requests, routing summary, account, accounts, session, request
  bodies; 0016b implements the account/session subset, 0016c exports all schemas).
- `accounts/manager.ts` + `tests/dashboard-account-management.test.ts`,
  `tests/dashboard-authentication.test.ts`, `tests/accounts-persistence.test.ts`,
  `tests/credentials.test.ts` are the reference behavior rows.

**Repo map pinned on `039b0e2f`:**

- `src/Ghcp/Features/AccountRegistry/AccountRegistry.cs:16-281`, `AccountRoutingSummary.cs:4`,
  `LegacyAccountMigration.cs:129-141`; `AccountManagementTransaction.cs`; `AccountManagementMutation.cs`;
  `AccountManagementException.cs`; `ConfigFileStore.cs`; `AccountRouting/RebaseAccountRoutingUpdate` /
  `CompileAccountRouting` / `AccountRoutingSchema`; `AccountRegistryAccessor` (0016a).
- `src/Ghcp/Features/GitHubTokenStore/GitHubTokenStore.cs` (read/write/credential persistence, `SaveAccountAsync` `:64`),
  `CredentialFile`/`CredentialStore` types; `GitHubDeviceFlowClient.cs:247` `GetUserAsync`; `GitHubDeviceFlow` types.
- `src/Ghcp/Features/AccountRouting/RoutedAccountStartup.cs:86-134`, `AccountRuntimeTable.cs`,
  `AccountRuntimeAccessor.cs`, `AccountRuntime.cs`, `AccountRoutingSelectionMiddleware.cs`.
- `src/Ghcp/Hosting/GhcpApplication.cs:41-249`, `GhcpEndpointMap.cs:10-23`, `GhcpRuntimeOptions.cs`;
  `src/Ghcp/Features/StartCommand/StartCommand.cs:489-531`;
  `src/Ghcp/Features/DashboardAccessGuard/*`, `DashboardOverview/*`, `DashboardModels/*`, `DashboardBehavior/*`,
  `DashboardRequests/*`, `RequestActivity/*` (from 0016a); `DashboardOverviewEndpoint`/`Requests`/`Models`/
  `Behavior` route mapping.
- `src/Ghcp/Features/AccountRegistry/...` persistence methods; `GhcpDashboardJsonContext`/per-slice STJ contexts
  (0016a); JSON serializer options registration in `GhcpApplication`/`GhcpJson`.
- `.harness/Ghcp.Harness.fsproj`, `.harness/All.fsx` (SmokeObservability wiring), `.harness/Smoke.fs:685-691`,
  `.harness/NamingGuard.fs:140-180,245-253`, `.github/workflows/ci.yml:199-202`.
- `tests/Ghcp.CodecTests/AccountManagementMutationTests.cs:251` (`MigrationInstallsRoutedTableThroughConfigureAfterCommit`),
  `LegacyAccountMigrationTests.cs:144` (`BootstrapFailure`), `AccountRegistryProvenanceTests.cs`/`Evidence.cs`/
  `AccountRegistryThresholdsTests.cs` (0013b patterns), `CodecTestTimeoutPolicyTests.cs:19-46`;
  `tests/Ghcp.HostTests/RoutedHostApp.cs`, `HostFixture.cs`, `HostTestTimeoutPolicyTests.cs:19-47`.

## Scope

### A. Account mutations, persistence and credentials (0016b)

- **`AccountRegistry` (existing slice; new mutation surface):**
  - `AccountRegistryAddRequest` (`AccountName`, `Hostname`, `GheDomain?`, `GitHubToken`), `AccountRegistryRemoveRequest`
    (name), `AccountRegistryDefaultRequest` (name), `AccountBootstrapRequest` (hostname), and result/exception types
    (`AccountManagementException` already in repo).
  - `AddAccountAsync` / `RemoveAccountAsync` / `SetDefaultAccountAsync` / `BootstrapAccountRoutingAsync`:
    run **inside** `RunMutationAsync` (single `Task` tail, `ContinueWith`/async chain like `manager.ts:802-806`,
    arrival-order FIFO, a failed mutation never poisons the tail); `assertRunning` before and inside the mutation;
    parse account name (`AccountName` rules), hostname (`WhatwgHostname` + `AccountRoutingSchema` rules), GHE
    domain (`GheDomainNormalizer`), reserved m365 checks, routing-enabled checks, duplicate/hostname/base checks,
    missing/same-default no-op, last/default removal checks with exact reference messages/statuses (reference map).
    `BootstrapAccountRoutingAsync` keeps the reference guard order (`assertRunning` first, then parse hostname 400
    `Invalid account hostname.`, then serialized `assertRunning`, already-enabled 409 `Named-account routing is
    already enabled.`, hostname-equals-base 400 `A dedicated account hostname must differ from the base hostname.`);
    after the guards it delegates the validated hostname to 0013b's unchanged `BootstrapRoutingAsync(hostname, table,
    cancellationToken)` (journal persist + after-commit `Configure`, setting `routingEnabled = true`; no
    dashboard-specific in-journal publish/republish). The route is reachable in production only on a routed process
    (already-enabled 409) or detached/legacy-unmigrated (409 unavailable); Codec rows exercise the guard failures
    and the post-guard delegation success against a direct registry with `routingEnabled` true/false. 0013b's
    startup bootstrap path (after-commit `Configure`) and `BootstrapRoutingAsync` are untouched; 0016b does not add
    a dashboard bootstrap success response body.
    - **Persistence:** each add/remove/default mutation begins an `AccountManagementTransaction` (0013b) over `ConfigFileStore` and
      `GitHubTokenStore`; writes credential (add), `accountRouting` via `RebaseAccountRoutingUpdate(previous,
      next)` with `WriteAccountRouting` conflict message 409 and `failOnReadError` semantics; invokes `applyRuntime`
      inside the journal; commits; on any failure rolls back (0013b transaction) and restores in-memory/credential
      state; unexpected persistence failure maps 500 generic `Could not <verb> the account.` style failure message
      matching reference `persistOrFail` (`Could not add the account.`, `Could not remove the account.`, `Could
      not switch the default account.`, `Could not enable named-account routing.`; exact reference failure strings
      in fixtures); recovery/ownership errors keep 0013b messages.
    - **In-journal publish/republish (`d01`):** the runtime table is published (`AccountRuntimeTable` route table
      swap) before the journal commits; after any failure following publish, `RepublishCommittedTable()` restores
      the previously committed routing/runtimes (always `ConfigureRuntimes(this.routing, this.runtimes)` — no
      `disableAccountRouting()` port); `routing`/`runtimes` fields adopt the new table only after persist succeeds.
      `AccountRegistry` holds the current routing/runtimes state and `ApplyRuntime` callback; Hosting supplies the
      table swap callback that updates `AccountRuntimeTable` atomically while in-flight requests keep their captured
      runtime reference (`AccountRuntimeAccessor.Bind` captured object) and unchanged runtimes keep object identity.
    - **Rebase:** `removedTargets` branch (`RebaseAccountRoutingUpdate`): when `previous` removes a hostname target
      (remove/default mutation), rebasing onto stored config drops stored hostname entries whose target is in
      `removedTargets`; non-touched hostnames and stored default/base preserved; conflicts kill. 0013b has the
      `previous` default and bootstrap branch; 0016b adds the `removedTargets` handling and the `previous`-carrying
      add/remove/default callers.
    - **Bootstrap guards and post-guard tail:** `BootstrapAccountRoutingAsync(hostname)` calls `assertRunning`, then
      parses the hostname (`Invalid account hostname.` / 400), then runs serially: `assertRunning`, already-enabled
      409 `Named-account routing is already enabled.`, hostname-equals-base 400 `A dedicated account hostname must
      differ from the base hostname.`; if those guards pass, it delegates to 0013b's unchanged
      `BootstrapRoutingAsync(hostname, table, cancellationToken)` (journal persist, after-commit `Configure`, routing
      enabled) — no dead/undefined tail and no new in-journal publish branch. Codec rows cover both guard failures
      and delegation success (journal committed, after-commit `Configure`, `routingEnabled == true`). The route
      handler calls the method and maps its `AccountManagementException`.
    - **GetSnapshot consumer:** 0016a's `GetSnapshot()`/`AccountRegistryAccessor` is used by routes/handlers; 0016b
      adds no new snapshot shape but ensures the snapshot reflects committed state only after commit for attached
      routed/migrated registries; detached legacy has no registry snapshot (monitor GETs use 0016a's legacy rule,
      account routes answer 409 unavailable).
    - **Refresh cleanup after commit:** `RemoveAccountAsync` invokes the account's refresh cleanup callback only
      after the journal commits (and removes it from the cleanup map); failure leaves the loop running. Add/complete
      session registers the refresh cleanup after commit.
- **`GitHubTokenStore` (existing slice):**
  - `WriteNewAccountAsync` (create-only; reject existing account with exact reference message, empty token refused,
    reserved m365 refused, preserves unknown account fields, sets/clears `gheDomain`, Base64 canonical encoding,
    2-space LF trailing newline, owner-only atomic write, `activeAccount` existing/default, preserves other accounts)
    and `RemoveAccountAsync` (missing account and missing active errors with exact messages, preserve surviving
    fields, last account deletes file, active account replaced by first remaining sorted with
    `StringComparer.Ordinal` code-unit order); existing `SaveAccountAsync`/load behavior unchanged.
- **`DashboardAccounts` slice (account API routes + session orchestration):**
  - `DashboardAccountsEndpoint`, `DashboardAccountsHandler`, `DashboardAccountsRequestSchemas`
    (strict JSON validation matching zod: add requires string accountName/hostname and optional string gheDomain;
    bootstrap requires string hostname; default requires string accountName; extra keys rejected; `gheDomain`
    trimmed then empty -> omitted; payload errors exact 400 messages) and manual error mapping
    (`AccountManagementException` status/message -> envelope error; other exceptions -> 500 generic message; no
    stack traces/raw errors).
  - Routes (guard/base headers/correlation/excluded from activity come from 0016a; all require an attached
    mutable registry/routing or answer 409 `Account management is unavailable for this process configuration.`):
    - `GET /dashboard/api/accounts`: `AccountsResponse` envelope + `baseHostname`, `defaultAccount`,
      `routingEnabled`, `accounts:[DashboardAccount]` sorted by name (`InvariantCulture`), each with `name`,
      `hostname`, `isDefault`, `upstream:"github"`, `identity` (GitHub login when known), `tenant` (GHE domain or
      `github.com`), `github`/`copilot`/`quota` health from 0016a quota cache/account health projection (per-account
      runtime bind, no token/raw error). Requires an attached mutable registry; detached/legacy-unmigrated answers
      409 `Account management is unavailable for this process configuration.`.
    - `POST /dashboard/api/accounts`: strict body -> begin device-auth session -> 202 `{authentication: session}`.
    - `GET /dashboard/api/account-auth/:id`: 200 `{authentication: session}` or 404 exact message.
    - `POST /dashboard/api/accounts/bootstrap`: strict body -> `BootstrapAccountRoutingAsync` -> reachable 409
      `Named-account routing is already enabled.` on a routed process, 409 unavailable when detached; no success
      response is reachable in production (Codec guards cover the base-hostname 400 against routingEnabled:false).
    - `POST /dashboard/api/accounts/default`: strict body -> default mutation -> 200 `RoutingSummaryResponse`.
    - `DELETE /dashboard/api/accounts/:accountName`: remove mutation -> 200 `RoutingSummaryResponse`; invalid
      name -> 400 from parseAccountName exact reference message; missing 404; default/last 409.
  - **Session orchestration (`AccountAuthenticationOrchestrator`):** owns `sessions` map, `reservedAccountNames`,
    `reservedHostnames`, `authenticationControllers`, `authenticationStarts`/settled tasks, refresh cleanup map;
    delegates runtime creation/device flow/activate/load Models to Hosting-supplied
    `IDeviceAuthenticationFlow`/delegates (so `DashboardAccounts` has no `GitHubDeviceFlow`/`CopilotTokenExchange`
    edge); begin: assert running, routing-enabled 409 `Enable named-account routing before adding another
    account.`, validate/reserve, prune completed sessions if needed, 32 in-progress cap 429 `Too many account
    authentication sessions are in progress.`, start flow; start failure releases reservations and maps 502
    `Could not start account authentication.`; shutdown after flow begins aborts controller and throws
    `AccountManagementException("Account management is shutting down.", 503)`; completion: when stopped stops
    refresh and fails with the same 503 error, else serialized commit via
    `AccountRegistry.AddAccountAsync` (in-journal publish), stops refresh on failure, after commit records known
    account and refresh cleanup, session state `succeeded`; failure state `failed`, message = 409 persistence
    conflict message else generic `Account authentication failed.`; finally removes controller and reservations.
    Session IDs fresh UUIDs; public shape only (never token/controller/task/IDs internals). `StopAsync` aborts
    controllers, awaits starts/sessions/mutation tail, runs/clears refresh cleanups; new starts after stop throw
    `AccountManagementException("Account management is shutting down.", 503)`; every stopped operation returns that
    exact message/503; Hosting shutdown hook calls it before disposing the table/registry.
  - Error mapping: exact reference `Account management is unavailable for this process configuration.` / 409 only
    when no registry is attached; shutdown paths use `Account management is shutting down.` / 503; other errors
    500 generic; no deferral to implementation and no 409 fallback for shutdown. Codec fixtures pin both strings.

### B. Dashboard content-type guard additions (0016b)

- `DashboardAccessGuardFilter` (0016a slice/file) gains the mutation rule for the routes 0016b registers: for
  `POST`/`PUT`/`PATCH`/`DELETE` on `/dashboard/api/*`, any present `Content-Type` must have media type
  `application/json` (case-insensitive, parameters ignored) else 403; JSON-body routes (`accounts`,
  `accounts/bootstrap`, `accounts/default`) require `Content-Type` else 403; bodyless `DELETE accounts/:name` may
  omit it; `Content-Type: application/json; charset=utf-8` is accepted. Rejections use the 0016a exact 403 body and
  base headers. 0016c reuses this rule for bodyless refresh.

### C. Deferred 0013a mutation behaviors (verified here where callers exist)

- In-flight requests keep their captured runtime across a runtime-table publish (removed/modified account's
  in-flight stream still finishes on the old runtime and its captured auth/queue/catalog; new requests route to the
  new table).
- Unchanged runtimes keep object identity across a publish (`ReferenceEquals` for untouched accounts' runtime
  instances; only added/removed/changed accounts get new/missing runtimes; default change keeps all runtime
  instances).
- A default-account change moves only the base hostname and the `127.0.0.1` alias to the new default; every
  dedicated hostname stays on its account (Host selection assertions before/after).
- A removed account's refresh loop is stopped only after the journal commits (credential/routing write or commit
  failure leaves the cleanup loop running; success stops it and drops the entry).

### D. Fixtures, probes and mock

- Own probe root `docs/evidence/0016b-dashboard-account-api-contract/probes/`:
  - `parse-count-thresholds.ts` (mdast + GFM) parses this goal's one R-COUNTS table into
    `probes/count-thresholds.oracle.json`.
  - `parse-mutation-plan.ts` parses the test-quality table and evidence mutation table into
    `probes/mutation-plan.json` with derived `result` (`caught` only for `red` + both logs).
  - `check-generators.ts` proves parser inputs (`goal`, `evidence`), fixture manifests pin
    `ghcProxyCommit=ee0b3d56...`/`ghcProxyClean=true`, and `fixtures.manifest.json` lists each fixture root/file +
    SHA-256.
- Hand-authored reference-derived fixtures (each root mirrors a slice; no `NamingGuard` allowlist entry):
  - `tests/Ghcp.CodecTests/Fixtures/DashboardAccounts/account-cases.json` — account mutation/session/error rows
    (messages, statuses, rollback states, session public shapes, cap boundary) derived from pinned `manager.ts`/
    `persistence.ts`/`credentials.ts`/`route.ts`; `account-cases.json` rows drive the Codec tests.
  - No new mock API: reuse `MockUpstream` device-flow script (`--device-script token`) and account-list mock from
    0013a/0013b; Host rows point `GitHubDeviceFlow`/Copilot base URLs at the loopback mock. Add usage fields to
    mock usage body only if 0016a did not; no mock behavior changes for account rows.

### E. Smoke cases (published binary, every tier-1 RID)

New `.harness/SmokeDashboardAccounts.fs` module called once from `Smoke.fs` after `SmokeObservability.run` and
registered in `All.fsx`/`Ghcp.Harness.fsproj`; checks recorded by `dotnet fsi build.fsx smoke --json`:

- `Goal 0016b account API mutations`: start the loopback mock (`--device-script token`) and provision a routed
  two-account temp home with the published `ghcp auth --account a` / `--account b`; write `config.json`
  `{baseHostname:"localhost", defaultAccount:"a", hostnames:{"a.localhost":"a","b.localhost":"b"}}`; start
  published `ghcp start` with mock base URLs;
  `GET /dashboard/api/accounts` returns 200 with both accounts, routing summary, five base headers, `x-request-id`,
  no token/prompt strings; `POST /dashboard/api/accounts/default` switches default and returns routing; base host
  serves the new default while each dedicated host serves its own account; `DELETE /dashboard/api/accounts/<other>`
  returns routing, removes the credential entry, makes that dedicated Host 421; `POST /dashboard/api/accounts/bootstrap`
  on the routed process returns 409 `Named-account routing is already enabled.`; a cross-origin `Origin` request to
  an account mutation returns 403 with five base headers; a `POST /dashboard/api/accounts` body with non-JSON
  Content-Type returns 403.
- `Goal 0016b dashboard device-auth session`: start mock with device-flow script (`--device-script token`) and a
  routed single-account published `ghcp start`; `POST /dashboard/api/accounts` with `{accountName:"work", hostname:
  "work-account.localhost"}` returns 202 with `authentication.state == "pending"` and authorization code/URI;
  poll `GET /dashboard/api/account-auth/<id>` until `succeeded` (bounded loop in smoke, no fixed sleep: poll
  immediate then short bounded backoff); `GET /dashboard/api/accounts` lists `work`; `Host: work-account.localhost`
  serves `/models` 200; delete `work` restores 421; `GET /dashboard/api/account-auth/unknown` returns 404 exact
  message; no token appears in any response.

## Done when

**Shared clauses.**

> **Counts (R-COUNTS).** Counts come from TRX, never from console text.
> - One new `ci.yml` tier-1 step, immediately after the 0016a capture step (which follows the 0013b step at
>   `ci.yml:199-202`):
>   `dotnet fsi build.fsx trx-counts --capture --trx artifacts/counts/0016b --thresholds
>   docs/evidence/0016b-dashboard-account-api-contract/count-thresholds.json`, with `GHCP_CI_CODE_COMMIT` like its
>   neighbours. The directory is per goal; `--capture` runs every threshold filter with `/*/*/<class>*/*` and fails
>   on a missing TRX, missing `Counters`, non-integer attribute, `@failed > 0`, `ResultSummary/@outcome` not
>   `Completed`, `@executed != @passed`, `@passed` below threshold, a filter matching no test (exit 8/Total 0), or
>   an executed test class outside the filter. It must exit 0 on every tier-1 RID the `ci.yml` matrix runs on the
>   head (win-x64, linux-x64; osx-arm64 when restored). Local iteration reads
>   `TestRun/ResultSummary/Counters/@passed` with `XDocument` (namespace
>   `http://microsoft.com/schemas/VisualStudio/TeamTest/2010`); console text is never parsed.
> - **Thresholds are contract literals.** `probes/parse-count-thresholds.ts` parses the one table under "Done when"
>   whose header is `Class | Project | Threshold | Composition`, fails unless exactly one matches and is non-empty,
>   and writes `probes/count-thresholds.oracle.json` as `[{class, project, threshold}]`, listed in its manifest.
>   `DashboardAccountThresholdsTests` (Codec, STJ, own `EvidenceRoot`) asserts the committed
>   `docs/evidence/0016b-dashboard-account-api-contract/count-thresholds.json` equals that oracle entry for entry.
> - Every threshold equals the number of cases its row enumerates. Every suite is a new class with a unique name;
>   no class, fixture root or probe path collides with 0007a/0007c/0007d/0009/0010a/0010b/0012/0013a/0013b/0016a/0016c
>   or an earlier goal, and no row's `Class` is a strict prefix of another row's `Class`. In particular
>   `DashboardAccountMutationTests` does not start with `AccountManagementMutation` (0013b's filter prefix rule);
>   `DashboardAccountMutationTests`, `DashboardAccountSessionTests`, `DashboardAccountApiTests`,
>   `DashboardAccountStartTests`, `DashboardAccountThresholdsTests`, `DashboardAccountMutationPlanTests`,
>   `DashboardAccountProvenanceTests` and `GitHubTokenStoreMutationTests` are mutually distinct.
>
> **Self-test results (R-SELFTEST).** For each named case `N`,
> `dotnet fsi build.fsx self-test --filter N --json <path>` exits 0 and the JSON parses to
> `{schema:1, cases:[…]}` with exactly one case named `N` and `passed = true`; a zero-match filter exits 1 and writes
> `cases: []` (`cli.zero-match-filter`). No `selftest-expected.json` is added and no new harness self-test case is
> added: the literal list is the eight existing cases
> `evidence-guard.pass`, `evidence-guard.goal-status`, `trx-counts.provenance`, `trx-counts.incomplete`,
> `trx-counts.zero-match`, `trx-counts.class-scope`, `trx-counts.threshold-shape`, `cli.zero-match-filter`.
>
> **Behavior must-fail (base `039b0e2f`, 2026-12-27; 0016a may be merged first — the base-red evidence records the
> actual merge-base which must still lack 0016b code).** As commands whose judgement is a TRX or smoke JSON
> artifact read with `XDocument`/STJ — never a guard's findings-only console text and never a docs-only change:
> - Every new Codec class filter exits 8 on `039b0e2f` (`Zero tests ran`, TRX `Counters/@total = 0` or no TRX)
>   under `artifacts/0016b/base/`: `DashboardAccountMutationTests`, `GitHubTokenStoreMutationTests`,
>   `DashboardAccountSessionTests`, `DashboardAccountThresholdsTests`, `DashboardAccountMutationPlanTests`,
>   `DashboardAccountProvenanceTests`; on the head the same commands exit 0 with the `@passed` values below.
> - Every new Host class filter exits 8 on `039b0e2f` (`@total = 0`): `DashboardAccountApiTests`,
>   `DashboardAccountStartTests`; on the head the same commands exit 0 with the values below.
> - **JSON artifact red:** `dotnet fsi build.fsx smoke --json artifacts/0016b/base/smoke.json` on the base has none
>   of the two `Goal 0016b ...` check names; the STJ assertion (both present with `status == "pass"`) is red on the
>   base artifact and green on the head artifact.
> - Existing suites stay green with unchanged counts/names: `AccountManagementMutationTests` stays 9
>   (including `MigrationInstallsRoutedTableThroughConfigureAfterCommit`, no rewrite); `LegacyAccountMigrationTests`
>   stays 6; 0016a suites unchanged; 0009/0010a/0012 fixtures and frozen evidence untouched.
>
> **R-COUNTS table — 0016b total: Codec 58, Host 27 (85).**

| Class | Project | Threshold | Composition |
|---|---|---|---|
| `DashboardAccountMutationTests` | `Ghcp.CodecTests` | 32 | add: persists credential+routing in journal; publishes runtime table in journal; credential write failure rollback; routing write failure restores credential; commit failure rollback; rollback failure recovery message; existing account 409; existing hostname 409; base hostname 400; reserved m365 409; invalid name 400; invalid hostname 400; invalid GHE tenant 400; routing disabled 409. remove: persists credential+routing; credential write failure rollback; routing write failure restores credential; last account deletes credentials; active-account replacement first sorted; default account 409; only account 409; missing 404; refresh cleanup stopped after commit. default: persists+publishes; same default no-op; missing 404; routing disabled 409. recovery: rebase drops removed target hostnames; failed publish republishes previous; bootstrap already enabled 409; bootstrap hostname equals base 400; bootstrap guards delegate to 0013b after-commit Configure (journal committed, routingEnabled true) |
| `DashboardAccountReviewTests` | `Ghcp.CodecTests` | 5 | startup runtime bearers dispose only after remove commit and on stop; default rebases over account added by another process; default conflicts when credential removed by another process; begin journal failure maps to operation failure; cancelled request token does not cancel journaled mutations |
| `GitHubTokenStoreMutationTests` | `Ghcp.CodecTests` | 8 | create-only writes new credential preserving other accounts/active/unknown fields; create-only existing account error exact and file unchanged; empty/whitespace token refused exact unchanged; reserved m365 refused exact; gheDomain set/cleared + Base64 + 2-space LF trailing newline + owner-only; remove account deletes entry preserving survivors and active; remove active selects first remaining sorted code-unit; remove last deletes credentials file and missing active error leaves file unchanged |
| `DashboardAccountSessionTests` | `Ghcp.CodecTests` | 10 | begin returns pending public session with authorization fields; completion success commits in journal/publishes/registers cleanup and succeeds; completion auth failure generic message and releases reservations; completion 409 conflict exposes conflict message; completion persistence failure stops refresh and fails; completion after stop stops refresh and rejects; 32 pending allowed and 33rd 429; completed sessions pruned before 429; begin flow failure 502 releases reservations; stop aborts pending, awaits settled/tail, cleans refresh map, rejects new begin |
| `DashboardAccountThresholdsTests` | `Ghcp.CodecTests` | 1 | committed count thresholds equal parsed oracle (9 rows) |
| `DashboardAccountMutationPlanTests` | `Ghcp.CodecTests` | 1 | every planned mutation id unique, `caught`, red+green logs exist (early return only while plan file absent) |
| `DashboardAccountProvenanceTests` | `Ghcp.CodecTests` | 1 | fixture root `Fixtures/DashboardAccounts` claimed exactly once with matching sha256; probe manifests list goal+evidence, pinned commit/clean, parser mdast/GFM inputs; then the two 0016b smoke names `pass` in smoke artifact (early return only while smoke artifact absent after every other assertion) |
| `DashboardAccountApiTests` | `Ghcp.HostTests` | 18 | add account 202 pending then succeeded persists+publishes; add invalid payload 400 exact; add routing disabled 409; add duplicate account 409; add duplicate hostname 409; add reserved m365/base/invalid name/hostname/ghe errors; add auth failure failed session + 409 conflict exposed; add flow start failure 502 releases reservations; account-auth unknown 404 + pending/succeeded/failed visible; bootstrap route on routed process 409 already enabled and detached 409 unavailable; set default succeeds + invalid 400 + missing 404 + disabled 409; same default no-op; remove succeeds + missing 404 + invalid name 400; remove default/last 409 + reserved in-progress 409; remove active replacement first sorted code-unit; concurrent mutations serialize arrival order; JSON-body Content-Type guard (accounts/bootstrap/default without Content-Type 403, non-JSON present 403, JSON+charset accepted, bodyless DELETE allowed without); unavailable 409 + base headers/redaction on account routes |
| `DashboardAccountStartTests` | `Ghcp.HostTests` | 9 | in-flight request keeps captured runtime across publish; unchanged runtimes keep object identity; default change moves only base host and 127.0.0.1 alias; removed account refresh cleanup only after commit (failure keeps loop, success stops); add via API serves dedicated hostname; remove via API 421s dedicated host and base serves default; default change via API moves base without restart; shutdown aborts pending sessions and stops refresh cleanups; routed start (0016a-attached registry) wires mutation dependencies and serves account API mutations |

The exact display names cited in the test-quality table below (e.g.
`DashboardAccountMutationTests.AddPersistsCredentialAndRoutingInJournal`,
`GitHubTokenStoreMutationTests.CreateOnlyExistingAccountFailsLeavingFileUnchanged`,
`DashboardAccountSessionTests.ThirtyTwoPendingAllowedAndThirtyThirdIs429`,
`DashboardAccountApiTests.JsonBodyRouteRequiresJsonContentType`) are pinned test method names; every row above maps to one
test case.

4. **Behavior checks behind the counts.**
   - `DashboardAccountMutationTests` use a real temp `GHCP_HOME`/paths behind 0013b's fake `IOwnerOnlyFileStore`
     with scripted failures at each write/commit/rollback step and a fake `AccountRuntimeTable` publish callback
     recording publish/republish order and identity; they assert committed `config.json`/`credentials.json` bytes,
     journal absent/recovery, 409/400/404/500 exact messages, in-memory/routing restoration on failure,
     in-journal publish before commit, republish of the exact previous table on failure (`d01`), rebase
     `removedTargets`, runtime identity for unchanged accounts, and refresh cleanup callback ordering. No sleeps.
   - `GitHubTokenStoreMutationTests` assert exact bytes (indent/order/LF/Base64/DPAPI envelope per platform),
     unchanged file bytes on every error, owner-only store creation, and sorted code-unit active replacement with
     names where `InvariantCulture` and `Ordinal` orders differ.
   - `DashboardAccountSessionTests` drive an `AccountAuthenticationOrchestrator` with a scripted fake device flow
     (`TaskCompletionSource` gates/abort observation), fake `TimeProvider`, fake refresh cleanup callbacks and fake
     account registry mutations; they assert pending/succeeded/failed public shapes (no token/controller leaked),
     32/33 cap and pruning, reservation release on every path, serialization behind the mutation queue, stop/shutdown
     behavior. No fixed sleeps.
   - Host rows use `RoutedHostApp` for attached-registry account API/mutation rows and `HostFixture` only for
     detached legacy rows, plus loopback mock device-flow/copilot endpoints and `FakeTimeProvider`;
     they assert exact status/JSON/error message/base headers/redaction, `Host` selection before/after mutations,
     in-flight requests captured runtime via held mock gate, table identity via exposed test hooks, journal timing
     by failing the credential/routing write and observing refresh callback/cleanup, and shutdown. `MockUpstream`
     captures show no unexpected request.
   - No request-path hot-path change in this goal; 0016a owns the S1 bench compare.
5. **Test quality (binding).** One mutation id per right-hand-column entry below, **14 in total**, all `caught`
   (`not run` 0 of 14); every mutation is one physical line under `src/` (never docs/evidence/tests),
   one mutation per run, restored before the green run. Proof tests are fully qualified display names. Numeric lines
   on new files are planned targets; `<id>.json` records the committed line.

   | Area | Proof tests (inputs) | Mutation each must catch |
   |---|---|---|
   | Account registry add/remove/default | `Ghcp.CodecTests.DashboardAccountMutationTests.AddPersistsCredentialAndRoutingInJournal`; `Ghcp.CodecTests.DashboardAccountMutationTests.AddRoutingWriteFailureRestoresCredential`; `Ghcp.CodecTests.DashboardAccountMutationTests.AddReservedM365NameIs409`; `Ghcp.CodecTests.DashboardAccountMutationTests.RemoveDefaultAccountIs409`; `Ghcp.CodecTests.DashboardAccountMutationTests.RemovePersistsCredentialAndRoutingInJournal`; `Ghcp.CodecTests.DashboardAccountMutationTests.RemoveStopsRefreshCleanupAfterCommit`; `Ghcp.CodecTests.DashboardAccountMutationTests.RebaseDropsRemovedTargetHostnames` | **a01** `src/Ghcp/Features/AccountRegistry/AccountRegistry.Persistence.cs:70` — skip credential write in add journal; **a02** `src/Ghcp/Features/AccountRegistry/AccountRegistry.Persistence.cs:96` — skip credential rollback when routing write fails; **a03** `src/Ghcp/Features/AccountRegistry/AccountRegistry.Mutations.cs:44` — accept reserved `m365` in add validation; **a04** `src/Ghcp/Features/AccountRegistry/AccountRegistry.Mutations.cs:132` — allow removing the default account; **a05** `src/Ghcp/Features/AccountRegistry/AccountRegistry.Mutations.cs:118` — keep the removed account's hostname mapping in routing; **a06** `src/Ghcp/Features/AccountRegistry/AccountRegistry.Mutations.cs:158` — stop refresh cleanup before journal commit; **a07** `src/Ghcp/Features/AccountRouting/RebaseAccountRoutingUpdate.cs:64` — drop `removedTargets` hostname filtering |
   | In-journal publish/republish | `Ghcp.CodecTests.DashboardAccountMutationTests.FailedPublishRepublishesPrevious` | **d01** `src/Ghcp/Features/AccountRegistry/AccountRegistry.Persistence.cs:118` — skip `RepublishCommittedTable` after a failed in-journal publish |
   | Dashboard content-type guard | `Ghcp.HostTests.DashboardAccountApiTests.JsonBodyRouteRequiresJsonContentType` | **g01** `src/Ghcp/Features/DashboardAccessGuard/DashboardAccessGuardFilter.cs:112` — skip the JSON-body Content-Type requirement |
   | Credential create-only/remove | `Ghcp.CodecTests.GitHubTokenStoreMutationTests.CreateOnlyExistingAccountFailsLeavingFileUnchanged`; `Ghcp.CodecTests.GitHubTokenStoreMutationTests.RemoveActiveSelectsFirstSortedRemaining`; `Ghcp.CodecTests.GitHubTokenStoreMutationTests.EmptyTokenRefusedLeavingFileUnchanged` | **c01** `src/Ghcp/Features/GitHubTokenStore/GitHubTokenStore.cs:118` — ignore create-only and overwrite an existing account; **c02** `src/Ghcp/Features/GitHubTokenStore/GitHubTokenStore.cs:168` — choose last remaining name instead of first sorted; **c03** `src/Ghcp/Features/GitHubTokenStore/GitHubTokenStore.cs:102` — accept an empty/whitespace token |
   | Device-auth sessions | `Ghcp.CodecTests.DashboardAccountSessionTests.ThirtyTwoPendingAllowedAndThirtyThirdIs429`; `Ghcp.CodecTests.DashboardAccountSessionTests.FailedCompletionReleasesReservations`; `Ghcp.HostTests.DashboardAccountStartTests.ShutdownAbortsPendingSessions` | **s01** `src/Ghcp/Features/DashboardAccounts/AccountAuthenticationOrchestrator.cs:142` — allow 33 in-progress sessions (`<=` cap off-by-one); **s02** `src/Ghcp/Features/DashboardAccounts/AccountAuthenticationOrchestrator.cs:226` — skip reservation release in completion `finally` |
   **How the table is judged.** `probes/parse-mutation-plan.ts` parses this table and the evidence mutation table
   with mdast + GFM and writes `probes/mutation-plan.json` as `[{area, entry, id, result}]`; `result` derives from
   the evidence row (`red` plus both logs => `caught`), never hardcoded. `DashboardAccountMutationPlanTests` asserts
   every entry has an id, ids are unique, every result is `caught`, and both logs exist; it returns early only while
   the plan file is absent. Mutate the production copy (`AccountRegistry`, `RebaseAccountRoutingUpdate`,
   `GitHubTokenStore`, `AccountAuthenticationOrchestrator`, `DashboardAccessGuardFilter`), never tests/fixtures.
   `not run` <= 10% (0 planned).
6. **Evidence (0002c/0002e layout).** `docs/evidence/0016b-dashboard-account-api-contract.md` plus its directory
   `docs/evidence/0016b-dashboard-account-api-contract/`; `evidence-guard` passes. No `evidence-clauses` receipt; no
   other goal's evidence tree edited (0013a/0013b/0016a frozen evidence untouched).
   - Mutations: `<id>.json` (`{schema:2, commit, command, mutation:{path,line,old,new}, restored:{path,line}}`) and
     `<id>.{red,green}.trx`; one mutation per run on committed SHAs ancestors of `HEAD`, line restored before green;
     evidence table `| Id | Mutation | Test | Red log | Green log | Result |` under `## Mutation proofs`; every row
     `red` (guard maps to `caught`).
   - Judging artifacts: `gate.json`, `smoke.json` with the two 0016b checks, `count-thresholds.json` + oracle,
     `filtered-counts-*` under `artifacts/counts/0016b/<project>/<rid>/`, base-red outputs under
     `artifacts/0016b/base/` (TRX exits 8 and `smoke.json`), `mutations/`, and `probes/` with manifests/extracted
     JSON.
   - **Merge.** Squash title `feat: Goal 0016b Dashboard account API and mutations (#N)`; `Done` becomes the
     first word of `Status:` and of the `docs/design.md` goal-table cell for 0016b; append
     `0016b-dashboard-account-api-contract` to `.harness/evidence-frozen.txt`.
7. **Constraints that must hold.** No new config key, no new CLI flag on the product binary, no new guard
   implementation, no new NuGet package, no pnpm/Node/`ui/`; no M365 targets/
   routes (`m365` name reserved, M365 methods 0019c); no `disableAccountRouting()` port (only republish current
   routing/runtimes); product behavior without mutations unchanged (single-account legacy, 0013a/0013b smoke and
   0009/0010a/0012 fixtures unchanged); no `OperatingSystem.Is*` outside `Platform/`; files <=1,000 lines and no
   file crosses the 800-line ratchet (split `AccountRegistry` mutation partials as `AccountRegistry.Mutations.cs`/
   `.Persistence.cs`, and `DashboardAccountsHandler` schemas/errors into separate files); tests never leave loopback.
   Stop and report before code if the pinned reference checkout is not clean at `ee0b3d56`, the 0016a contract
   types/quota cache are absent or differ, or a named behavior cannot be tested without leaving loopback.
8. **Size.** Honest estimate **10.75 h** (<= 12 h, no waiver; band 10-11.5 h). Component sum:

   | Work | Hours |
   |---|---|
   | A. `AccountRegistry` add/remove/default/bootstrap guard + 0013b delegate, mutation queue, in-journal publish/republish, rebase `removedTargets`, `GitHubTokenStore` create-only/remove ops + 40 Codec cases | 3.5 |
   | B. Device-auth `AccountAuthenticationOrchestrator` (32 cap, reservations, shutdown, refresh cleanups) + 10 Codec cases | 1.5 |
   | C. `DashboardAccounts` routes/handlers/strict schemas/error mapping, mutation Content-Type guard + 18 Host API cases + 9 deferred 0013a Host cases | 3.5 |
   | D. Probes/manifests/fixtures, 3 evidence tests, 14 mutation logs, 2 smoke checks (`SmokeDashboardAccounts.fs`), `ci.yml` step, pins, design docs, gate/AOT | 2.25 |
   | **Total** | **10.75** |

## Design-doc edits the implementation PR makes (same PR)

- **`docs/design.md`**: goal-table row for 0016b becomes `Done` (first word) at merge; activation split rows and
  prerequisites are already in the activation PR; `0016b-dashboard-account-api-contract` appended to
  `.harness/evidence-frozen.txt` only in the merging PR.
- **`docs/design/security.md`**: record account credential create-only/remove semantics, strict account API bodies,
  session public shape/cap/shutdown abort (exact 503 message), in-journal publish/republish invariant and the
  mutation Content-Type guard.
- **`docs/design/parity-matrix.md`**: activation PR already tags account API/mutation/session/credential rows
  `0016b` and the guard row `0016a` + `0016b`; implementation notes `disableAccountRouting` branch not ported and
  M365 routes 0019c; no new behavior delta id.
- **`docs/design/slice-map.md` + `.harness/slice-dependencies.txt`**: materialize `DashboardAccounts` (routes,
  strict schemas, orchestrator); rows:
  `DashboardAccounts -> AccountRegistry`, `DashboardAccounts -> DashboardOverview` (account health/quota cache),
  `DashboardAccounts -> DashboardAccessGuard` (response/error/base-header helpers).
  `AccountRegistry -> GitHubEnterpriseDomain` (`GheDomainNormalizer` for GHE domain validation).
  `AccountRegistry -> GitHubTokenStore` already exists (now writes), `AccountRegistry -> GhcpConfiguration` exists,
  `AccountRegistry -> AccountRouting` through `Any -> AccountRouting`, `StartCommand -> AccountRegistry` exists.
  No `DashboardAccounts -> RequestActivity` row (dashboard excluded), no `DashboardAccounts -> GitHubDeviceFlow`
  edge (Hosting injects the flow/activate/load-model delegates); no mutual edges.
- **`docs/design/harness-and-ci.md`**: note the 0016b capture step and `SmokeDashboardAccounts.fs`; `ui-contract`
  belongs to 0016c; no new guard, no new harness command in this goal.

## Slice dependencies (0016b; add to `.harness/slice-dependencies.txt` and `slice-map.md`)

- `DashboardAccounts -> AccountRegistry`
- `DashboardAccounts -> DashboardOverview`
- `DashboardAccounts -> DashboardAccessGuard`
- `AccountRegistry -> GitHubEnterpriseDomain` (`GheDomainNormalizer`)
- Existing rows reused: `AccountRegistry -> GitHubTokenStore`, `AccountRegistry -> GhcpConfiguration`,
  `Any -> AccountRouting` (runtime/Whatwg/Dns), `StartCommand -> AccountRegistry`.
- No `DashboardAccounts -> RequestActivity` (dashboard excluded); no `DashboardAccounts -> GitHubDeviceFlow` or
  `DashboardAccounts -> CopilotTokenExchange` (Hosting injects the device-flow/activate/load-model delegates); no
  mutual edges.

## Section H pins (every existing test/file this implementation edits, and why)

1. **Frozen 0013a/0013b/0016a artifacts stay untouched:** no edits to 0013a/0013b/0016a goal files, evidence trees
   or mutation logs; `docs/evidence/0013b-account-registry-ghe/mutations/m05*` and `count-thresholds.json` stay
   unchanged; 0009/0010a/0012 fixtures/evidence stay unchanged.
2. **`tests/Ghcp.CodecTests/AccountManagementMutationTests.cs` (9 cases; method at `:251`) and
   `LegacyAccountMigrationTests.cs` (6 cases; `BootstrapFailure` `:144`) stay green unchanged with no rewrite and
   no count/name change.** Their `AccountRegistry` construction in helpers changes only if the constructor
   signature gains mutation dependencies (0016b supplies them through the 0016a factory; no test assertions edited).
3. **`src/Ghcp/Features/AccountRegistry/AccountRegistry.cs`** (and new partials `.Mutations.cs`/`.Persistence.cs`,
   each <= 800 lines): add the mutation methods/queue/publish/republish; keep `GetRoutingSummary`/`Compile` and
   0013b's startup bootstrap path untouched (after-commit `Configure`); `BootstrapAccountRoutingAsync` delegates
   post-guard to the existing `BootstrapRoutingAsync` unchanged; add `AccountManagementException`
   status/message mapping source (existing type reused; no second exception type).
4. **`src/Ghcp/Features/GitHubTokenStore/GitHubTokenStore.cs`** (+ new partial if needed): add create-only/
   remove-account operations and exact error messages; keep `SaveAccountAsync`/load/DPAPI envelope behavior and existing
   credential tests green (0013a/0013b/0003 suites).
5. **`src/Ghcp/Features/AccountRouting/RebaseAccountRoutingUpdate.cs`**: add `removedTargets` handling; keep
   0013b's `previous` default/bootstrap branch and existing `AccountManagementMutationTests`/`LegacyAccountMigrationTests`
   rows green.
6. **`src/Ghcp/Features/AccountRouting/RoutedAccountStartup.cs` + `AccountRuntimeTable.cs`** (only if the 0016a
   factory helper needs a table-swap/publish callback parameter): the table-swap callback updates
   `AccountRuntimeTable` atomically; preserve existing routed startup behavior and 0013a tests
   (`AccountRoutingRouteTests`, `MultiAccountIsolationTests`, `AccountHostnameRoutingTests`,
   `AccountRoutingRuntimeTableTests`); unchanged runtimes identity preserved. 0016a remains the single owner of
   registry construction/attachment.
7. **`src/Ghcp/Hosting/GhcpApplication.cs`**: register `DashboardAccountsHandler`, `AccountAuthenticationOrchestrator`,
   device-flow/activate/load-model delegates, shutdown hook; extend 0016a's registry factory registration with the
   mutation dependencies (no second construction path) and register the STJ source-generated context for account
   request/response types; preserve pipeline order from 0016a and 0016a's account endpoint mapping baseline.
8. **`src/Ghcp/Hosting/GhcpEndpointMap.cs`**: map account routes (`/dashboard/api/accounts`, `/accounts/bootstrap`,
   `/accounts/default`, `/account-auth/{id}`, `/accounts/{accountName}` with method fixes) and ensure each HTTP
   slice exposes `DashboardAccountsEndpoint`; do not map M365/UI routes (0019c/0017).
9. **`src/Ghcp/Features/DashboardAccessGuard/DashboardAccessGuardFilter.cs`**: add the mutation Content-Type rule of
   Scope B; keep 0016a's peer/hostname/fetch-metadata/Origin/base-header checks unchanged.
10. **`tests/Ghcp.CodecTests/CodecTestTimeoutPolicyTests.cs:19-46`**: add `typeof` entries for
    `DashboardAccountMutationTests`, `GitHubTokenStoreMutationTests`, `DashboardAccountSessionTests`,
    `DashboardAccountThresholdsTests`, `DashboardAccountMutationPlanTests`,
    `DashboardAccountProvenanceTests`.
11. **`tests/Ghcp.HostTests/HostTestTimeoutPolicyTests.cs:19-47`**: add `DashboardAccountApiTests`,
    `DashboardAccountStartTests` (finite-timeout `OtherChangedTests`; tests inject `FakeTimeProvider` explicitly
    where needed).
12. **`tests/Ghcp.HostTests/HostFixture.cs` and `RoutedHostApp.cs`**: `RoutedHostApp` attaches a real registry
    through 0016a's factory (no table fallback); `HostFixture` remains the detached legacy single-account host and
    gains only optional device-flow script/capture hooks (defaults keep every existing caller unchanged; legacy
    projection/detached 409 rows use it). Existing 0013a/0013b Host tests stay green; no test-only route.
13. **`.harness/NamingGuard.fs`**: no edit needed (`Fixtures/DashboardAccounts` mirrors the new slice); if any
    cross-slice fixture root is added, list it in `crossSliceFixtures` (`:245-253`) with the reason.
14. **`.harness/Ghcp.Harness.fsproj` + `.harness/All.fsx` + `.harness/Smoke.fs:685-691`**: add `SmokeDashboardAccounts.fs`
    after `SmokeObservability.fs` and one call after `SmokeObservability.run`; existing smoke/self-test cases
    unchanged (`docs/evidence/0007a.../smoke-expected.json` untouched). No `UiContract.fs`/Cli/Gate/SelfTest changes.
15. **`.github/workflows/ci.yml:199-202` area**: add the 0016b capture step immediately after the 0016a step (0016a
    step after 0013b); no workflow pin/matrix/telemetry change.
16. **`docs/design/*` + `docs/design.md` + `docs/design/harness-and-ci.md` + `docs/design/parity-matrix.md`**: edits
    listed above; activation PR only sets the split rows/prerequisites/goal tags; no edit to frozen goals.

## Change log

- **Activation r2 (2026-12-27, contract lane; r2 review fixes folded into this contract).** Defined
  `BootstrapAccountRoutingAsync` post-guard tail as delegation to 0013b's unchanged `BootstrapRoutingAsync`
  (after-commit `Configure`), corrected guard order (`assertRunning` before parseHostname), added Codec delegation
  case (`DashboardAccountMutationTests` 31 -> 32); added final slice-dependency section including
  `AccountRegistry -> GitHubEnterpriseDomain`; `RoutedHostApp` only attaches real registry, `HostFixture` stays
  detached; Size 10.5 -> 10.75 h; counts 53 Codec + 27 Host (80).
- **Activation r1 (2026-12-27, contract lane, base `039b0e2f`; r1 review fixes folded into this contract).**
  Removed contract export and
  refresh (to 0016c), removed unreachable bootstrap success/base-400 Host rows and StartCommand pin, kept 0013b
  startup bootstrap and `AccountManagementMutationTests`/`LegacyAccountMigrationTests` untouched (m05 corrected);
  added reachable bootstrap 409 Host row, Codec guard rows retain both bootstrap guards; moved the mutation
  Content-Type guard here (`g01`), fixed shutdown to `Account management is shutting down.`/503, resolved all
  hedged clauses and final slice edges, removed table fallback, fixed anchors; counts now **52 Codec + 27 Host =
  79**, 14 mutations (`a01`-`a07`, `d01`, `g01`, `c01`-`c03`, `s01`-`s02`), 2 smoke checks, Size 10.5 h. Replaces
  the Provisional stub's unsplit scope.
