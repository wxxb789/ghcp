# 0019c - M365 dashboard API, config persistence and account operations

Status: Ready (2026-12-27 owner decision (item 78): split at F seam; ready contract, implementation waits on 0019b and 0016c; ~8.0 h, <=12 h, no waiver)

Activation: full contract body below. Implement only after **0019b** and **0016c** have merged. Re-pin all anchors
and base-red checks on the actual implementation merge-base (after those merges; currently expected after 0019b and
0016c land).

Prerequisite: **0019b merged AND 0016c merged** (0016c implies 0016a and 0016b merged).

## Ownership and split

This goal carries the complete F scope moved from the former single 0019b by the 2026-12-27 owner decision (item 78:
split at the F seam), plus the 0013b items the P2-1 owner ruling (Option A) moved to the M365 goal:
`ConfigFileStore.UpdateM365Async` (delta `config-m365-merge`), the three moved `ConfigFileStoreTests` rows, the
moved `m365`-merge mutation `c01`, the `AccountRegistry` M365 register/configure/remove methods and their exact
`persistOrFail` messages, and the dashboard/API/refresh/schema work. 0019b is the M365 route-target core (A-E, no
0016 dependency).

Design: [canonical-ir section 2](../docs/design/canonical-ir.md), [security](../docs/design/security.md),
[slice-map](../docs/design/slice-map.md) (`DashboardM365`, `DashboardAccounts`, `DashboardModels`,
`DashboardOverview`, `DashboardRefresh`, `AccountRegistry`, `GhcpConfiguration`);
ghc-proxy `docs/design/m365-upstream.md` @ `ee0b3d56` (reference only; not a ghcp file).

Parity rows: dashboard `/dashboard/api/m365*`, account deletion of `m365`, accounts/models/overview M365 projection
fields, refresh M365 fields, `config.json` `m365.*` merge and unknown sub-key preservation.

Pinned reference: ghc-proxy `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` (short `ee0b3d56`, clean checkout at
`Q:/.tools/temp/ghc-proxy-ee0b3d56`). Behavioural reference only; never port line by line.

## Size

**Honest size: ~8.0 h (F 6.5 + ~1.5 evidence/judging overhead; band 7.0-9.0 h; <=12 h, no waiver).** The F
implementation is ~6.5 h; the separate evidence/provenance set, four judging Codec classes and CI step are ~1.5 h.
The 0019c R-COUNTS share is 58 cases (30 Codec + 28 Host): 25 moved `ConfigFileStoreTests`, 28
`M365DashboardApiTests` rows (27 moved + 1 new default-route row), and five judgments across four new Codec classes
(`M365DashboardThresholdsTests` 1, `M365DashboardMutationPlanTests` 1, `M365DashboardProvenanceTests` 2,
`M365DashboardMatrixCoverageTests` 1). The combined split is 168 + 58 = 226 cases (122 Codec + 104 Host); no fixed
original total is pinned.

| Area | Work | Estimate |
|---|---|---|
| F1 | `ConfigFileStore.UpdateM365Async` typed merge preserving unknown sub-keys; 3 moved `ConfigFileStoreTests` rows; mutation `c01`; delta `config-m365-merge` | 1.5 h |
| F2 | `AccountRegistry` M365 register/configure/remove methods, exact errors and `persistOrFail` messages; runtime effects; moved `m365` methods | 2.0 h |
| F3 | `DashboardM365` projection/routes, accounts/models/overview/refresh M365 branches, schema regeneration and 0020 handoff; 28 `M365DashboardApiTests` rows | 3.0 h |
| Evidence | 0019c probes/fixtures/evidence tree, four judging Codec classes, 7 mutation descriptors/logs, thresholds, CI capture step, Section H/docs/gate | 1.5 h |
| | **Total** | **~8.0 h (7.0-9.0 h)** |

## Base facts and starting point (base-relative; verified on activation main `984df9ab`)

Re-verify all line anchors and counts on the implementation merge-base (after 0019b and 0016c merge; 0010b/0011a
also merged there).

- **0019b core (prerequisite).** `M365Target`/`M365TargetState`, `M365Catalog`, `M365TargetGate`, `M365Headers`,
  `M365BrokerCredential` adapter, `M365Config.AuthBackends`, `GhcpConfigKeyRegistry` validation, `start --upstream
  m365`, `M365Command` composition, and the core `M365Target*` test classes are merged. `M365TargetState` carries
  availability/catalog snapshot only; 0019c adds the dashboard identity/tenant/token-expiry fields and read helpers.
- **0016c merged surface (prerequisite; implies 0016a/0016b).** 0016a owns `DashboardAccessGuard`, quota cache,
  overview/requests/models/behavior, `DashboardQuotaCache`, `DashboardQuotaProjection`, `DashboardAccountHealth`,
  `DashboardOverviewEndpoint`/`Handler`, `DashboardModelsHandler`/projection; 0016b owns `AccountRegistry`
  add/remove/default mutations, transaction/journal/publish/republish, `DashboardAccountsHandler` and
  `DELETE /dashboard/api/accounts/:name`; 0016c owns `POST /dashboard/api/refresh`, `DashboardMetadataRefresher`,
  `DashboardContract`/`Ghcp.ContractExport` and the exact 10-file `DashboardContractCatalog`. 0016a/0016b pin
  `auth.upstream`/models `upstream:"github"`, accounts `upstream:"github"` and GitHub health status
  `ok|unknown|missing` (0016a:345,369,372; 0016b:260), while ghc-proxy's contract carries
  `Upstream = 'github'|'m365'`, `DashboardQuotaStatus` including `not_applicable`, and
  `DashboardGithubHealth.status` including `not_applicable` (`contract.ts:9,28,41`). 0019c updates those M365 branches
  and regenerates the affected existing schemas.
- **Merged 0013b surface.** `ConfigFileStore` preserves unknown top-level lexemes; `AccountRegistry` owns the
  journal, transaction, snapshot and publish/republish; `ConfigFileStoreTests` has 22 cases. The `m365`-specific
  merge, the three moved `ConfigFileStoreTests` rows and the `m365` registry methods are not merged; they are this
  goal's F1/F2.

## Reference map (base-relative; ghc-proxy `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f`)

| Behaviour | ghc-proxy reference | ghcp starting point / change |
|---|---|---|
| `m365` config merge and unknown keys | `src/lib/config.ts:63-68,126-131,289-292` | `M365Config.cs:9-14`, `ConfigFileStore.cs:17-96`; `UpdateM365Async` here |
| Dashboard M365 projection | `src/routes/dashboard/m365.ts:42-154`, `src/routes/dashboard/handler.ts:280-303` | new `DashboardM365Endpoint`/`DashboardM365Handler`; 0016a overview/health types |
| Accounts/models/overview M365 projections | `src/routes/dashboard/handler.ts:138-142,178,184,254-256`, `src/routes/dashboard/contract.ts:9,28,41` | 0016b accounts branch + 0016a models/overview branches; regenerate affected schemas |
| Refresh M365 branch | `src/routes/dashboard/metadata-refresh.ts:142-153` | `DashboardMetadataRefresher` (0016c) |
| Dashboard M365 routes/schemas | `src/routes/dashboard/route.ts:97-107,178-262` | new `DashboardM365Endpoint`/`Handler` under 0016a/0016b guard |
| Registry M365 register/configure/remove | `src/accounts/manager.ts:367-523,560-568` | `AccountRegistry.cs` (0016b transaction/journal); M365 methods added here |
| Contract export pin | `DashboardContractCatalog` 10 files (0016c) | 0019c regenerates affected existing `dashboard-{accounts,models,overview}` schemas, catalog stays 10; 0020 adds `dashboard-m365.schema.json` and updates to 11 |
| Smoke/evidence conventions | n/a (reference only) | `harness-and-ci.md:129-145`, `0013b` evidence layout |

## Scope

### F. Config merge, account registry and dashboard API (requires 0016c; implies 0016a and 0016b)

These rows land only after 0016c's merge (implies 0016a and 0016b), using its dashboard guard, STJ projection
contracts, account mutation transaction/journal, snapshot and publish/republish, `DashboardMetadataRefresher` and
contract export. `DashboardM365` is the new slice; HTTP slice names follow NamingGuard R6:
`DashboardM365Endpoint` + `DashboardM365Handler` (path `src/Ghcp/Features/DashboardM365/`).

**F1. `ConfigFileStore.UpdateM365Async` (moved from 0013b; delta `config-m365-merge`, Bytes: none).**

- Signature: `UpdateM365Async(M365ConfigUpdate? update, bool failOnReadError, CancellationToken ct)` where
  `M365ConfigUpdate` carries optional `Account`/`Upn` (string, with null meaning clear), `Endpoint`/`Endpoints`
  (validated `M365EndpointSchema`) and `AuthBackends` (optional list). `update == null` removes the top-level `m365`
  key.
- Read the stored raw `m365` object; merge typed known properties (`account`, `upn`, `endpoint`, `endpoints`,
  `authBackends`) in place (replace an existing property without moving it), append a missing property, remove a
  stored property when the update value is JSON `null`; preserve all untouched known and **unknown** sub-keys (for
  example `futureKey` or a nested object) and all other top-level key lexemes/order. `authBackends` is a typed known
  field from 0019b section E, so it is **not** the dropped-unknown-sub-key example; unknown sub-keys such as
  `futureKey` are preserved. Serialize with the existing `ConfigFileStore` 2-space LF/no-trailing-newline writer.
- Validate the merged known fields, including the Microsoft-host endpoint allowlist and `authBackends` validation,
  before writing; an invalid merged object throws `ConfigFieldException` (`config.json m365 is invalid: ...`) and
  leaves the file byte-identical. Read errors obey `failOnReadError` as existing `UpdateFieldAsync`; no silent
  overwrite on a hard-fail read.
- The moved mutation (`c01`): mutating the stored-object raw seed so the merge starts from an empty typed object
  (reconstructing only known fields) drops unknown sub-key `futureKey` and must fail the preservation test.
  `M365UpdateMergesKnownPropertiesAndPreservesUnknownSubKey` includes a stored `futureKey` nested object and verifies
  it survives a known-field update.

**F2. `AccountRegistry` M365 mutation methods and persist messages (moved from 0013b).**

- Methods: `RegisterM365TargetAsync`, `RemoveM365TargetAsync`, `ConfigureM365TargetAsync`, `PersistM365TargetAsync`
  plus shared `M365TargetInput`/`M365TargetUpdate` parsing. Each runs through 0016b's existing mutation
  serialization/journal transaction; routing and `m365` settings persist atomically; publish/republish rules match
  0016b (register warms the new runtime after commit; configure restores the previous committed snapshot and table
  on failure; remove keeps in-flight requests on the old runtime; endpoint save while unregistered is allowed without
  adding a target, while account/hostname/register require registration where ghc-proxy does).
- Exact errors: `Invalid M365 target settings.` (400), `The M365 target is already registered.` (409),
  `The M365 target is not registered.` (404),
  `The M365 target is the only target and cannot be removed.` (409),
  `Choose another default target before removing the M365 target.` (409), `This process cannot persist target
  changes.` (409); hostname conflicts use the existing 409 hostname messages and `parseHostname` 400.
- Exact `persistOrFail` failure messages: `Could not update the M365 target.`, `Could not register the M365 target.`,
  `Could not remove the M365 target.` A failed publish restores the previous snapshot/journal exactly (tested).
- `DELETE /dashboard/api/accounts/:accountName` with `accountName == "m365"` routes to M365 removal (0016b's delete
  route); removing M365 never deletes a Windows/WAM account. Registering is reserved: GitHub credential/routing paths
  still reject the name `m365`.
- `POST /dashboard/api/accounts/default` with `accountName == "m365"` sets the M365 target as default through 0016b's
  existing route; the projection `routing` rows and `isDefault` reflect it; removing the default or only target uses
  the exact 409 errors above. Tested in `M365DashboardApiTests.DefaultViaAccountsRouteSetsM365Target` (row 28).
  Existing 0016b default-route tests stay green.
- Runtime effects: account/UPN/`authBackends` changes call `M365BrokerCredential.UpdateOptions` (selector change
  repins; `authBackends` changes apply to the next chain pass); endpoint changes rebuild the M365 runtime and catalog,
  leaving in-flight requests on the previous runtime; hostname change updates routing only. A blank account
  registration clears saved `m365.account` and returns to `--msc-auth-account`/`upn`; explicit `--msc-auth-account`
  is never written to `config.json`. Endpoint changes are applied by replacing the runtime
  (`DashboardM365`/`AccountRegistry` rebuild), leaving in-flight requests on the old runtime; persistent endpoint
  choices survive target removal and broker changes. This is the `AccountRegistry -> M365BrokerCredential` edge.
- Dashboard read helpers: 0019c extends `M365Target`/`M365TargetState` with selected account identity (`username`,
  `tenant`), token expiry, model snapshot exposure, serving backend (`LastServingBackend`) and install state
  (`M365BrokerCredential`/`GetInstallState` only, no token acquisition). No token is exposed.

**F3. Dashboard routes, projection, overview and refresh (`DashboardM365` + 0016a/0016b/0016c branches).**

- `GET /dashboard/api/m365` projection: `registered`, `endpoint`, `endpoints` (built-ins + saved + selected,
  deduplicated), optional `hostname`, `account`, `username`, `tenant`, `tokenExpiresAt`, `modelCount`, `models`,
  `availability` (`ready` or `unavailable` with bounded cause), `routing` rows (`target`, `hostname`, `kind`,
  `isDefault`), `client` (`baseUrl`, `model`), `onboarding` (`available` or `unavailable` with reason for a process
  without account management), plus ghcp-only `servingBackend` (`LastServingBackend`) and `installState`
  (`M365BrokerCredential`/`GetInstallState` only, no token acquisition). Both ghcp-only fields are a deliberate
  dashboard-API addition (delta `m365-dashboard-fields`, Bytes: none). `client.model` prefers the first
  `/v1/messages`-capable catalog model, then the first model, then `claude-opus-5.5`. Unregistered projection reports
  `registered:false`, defaults and `modelCount:0`, `models:[]`, routing table rows, and does not acquire a token.
- **Accounts list M365 row (0016b `DashboardAccountsHandler`).** `GET /dashboard/api/accounts` reports an M365 row
  with `upstream: "m365"`, `identity = mscAuthUsername ?? mscAuthUpn` (omitted when both are absent),
  `tenant = mscAuthTenant || "Microsoft 365"`, and health from the M365 health/quota branches (`handler.ts:138-142`;
  ghc-proxy `contract.ts:9,41,251-259`). Tested in
  `M365DashboardApiTests.AccountsRowProjectsM365UpstreamIdentityAndTenant`.
- **Models catalog M365 upstream (0016a `DashboardModelsHandler`/projection).** `GET /dashboard/api/models` reports
  `target.upstream: "m365"` for an M365 target and `upstream: "m365"` for each M365 entry in `targets[]`; GitHub
  targets stay `"github"` under mixed routing (`handler.ts:178,184`; `contract.ts:9,162-174`). Tested in
  `M365DashboardApiTests.ModelsTargetAndTargetsReportUpstreamM365`.
- `POST /dashboard/api/m365/probe` — readiness/platform/helper/account probe through the credential/broker (no WAM
  unless explicitly required; fake brokers in tests). `POST /dashboard/api/m365/sign-in` — body `{upn?: non-empty}`
  strict schema; invalid body 400 `Invalid M365 sign-in request.`; calls `SignInAsync` only on explicit action,
  returns identity fields without tokens, leaves selected account unchanged until configured; broker failure maps 502
  with the broker message. `POST /dashboard/api/m365/register` (body `{account?: string|null, hostname?: non-empty,
  endpoint?}`, strict) invalid -> 400 `Invalid M365 target payload.`; returns the updated projection.
  `POST /dashboard/api/m365/account` (same schema, `account` only; invalid -> 400 `Invalid account selection
  payload.`), `POST /dashboard/api/m365/hostname` (requires `hostname`; invalid -> 400 `Invalid hostname payload.`),
  `POST /dashboard/api/m365/endpoint` (body `{endpoint, endpoints?}`, strict; invalid -> 400 `Invalid M365 endpoint
  payload. Use an HTTPS URL on a Microsoft host without credentials, query, or fragment.`). All mutations use
  0016a/0016b dashboard guard/CORS/base headers and return the projection. Endpoint payload validation calls
  `M365EndpointSchema` directly from `DashboardM365` (the `DashboardM365 -> GhcpConfiguration` edge).
- **Overview M365 branch (0016a types).** `DashboardAccountHealth`/`DashboardOverviewEndpoint`: M365 target reports
  `auth.upstream = "m365"` and `auth.identity = mscAuthUsername ?? mscAuthUpn` (`handler.ts:254-256`),
  `quota.status = not_applicable` (no GitHub quota call), `github.status = not_applicable`, and `copilotHealthy`
  includes the availability-aware condition (`M365TargetState` is not `Unavailable`) so an unavailable target
  degrades copilot/overall health (`handler.ts:280-303`, specifically `:285-303`). Tokens are never exposed.
  Covered by `M365DashboardApiTests.OverviewAuthReportsM365UpstreamAndIdentity` plus
  `M365OverviewQuotaIsNotApplicable`/`M365OverviewUnavailableTargetDegradesCopilotHealth`.
- **Refresh M365 branch (0016c `DashboardMetadataRefresher`).** For an M365 account,
  `metadata-refresh.ts:142-153` skips `refreshGitHubIdentity`, sets `github.status = not_applicable` and
  `quota.status = not_applicable` (no quota cache refresh), while the model source still refreshes through the M365
  catalog. Aggregate status excludes `not_applicable`; a model failure follows the normal stale/unavailable rule.
  This row is implemented in 0016c's `DashboardMetadataRefresher` and tested in
  `M365DashboardApiTests.RefreshReportsM365GithubAndQuotaNotApplicable`.
- **Contract schema decision (pinned; schema consequence).** 0019c keeps 0016c's `DashboardContractCatalog` at
  exactly **10 files** and does not add `dashboard-m365.schema.json`, but M365 value sets are schema-visible:
  ghc-proxy has `Upstream = 'github' | 'm365'`, `DashboardQuotaStatus` including `not_applicable`, and
  `DashboardGithubHealth.status` `ok|unknown|missing|not_applicable` (`contract.ts:9,28,41`), while 0016a/0016b pin
  `upstream:"github"` and `ok|unknown|missing` (0016a:345,369,372; 0016b:260). Therefore 0019c updates the
  0016a/0016b DTOs (overview auth upstream/quota/github status, accounts upstream/quota/github status, models
  target/targets upstream) and regenerates the affected existing checked-in schemas
  `dashboard-overview.schema.json`, `dashboard-accounts.schema.json` and `dashboard-models.schema.json` through
  0016c's `Ghcp.ContractExport`; 0016c `DashboardContractExportTests`/fixtures are updated only where they pin the
  narrower value set, and `ui-contract --check` passes. `dashboard-metadata-refresh.schema.json` stays unchanged
  because 0016c's `DashboardMetadataStatus` already includes `not_applicable`. `0020` (M365 dashboard panel) depends
  on 0017 -> 0018 -> 0016a/b/c and is the sole UI consumer; 0020 adds `dashboard-m365.schema.json`, regenerates the
  TS client and updates 0016c's catalog count from 10 to 11 (handoff recorded in goal 0020 and updated to name
  0019c).

### G. Evidence, smoke, harness and fixtures (0019c)

- 0019c smoke check (1, name exact; `SmokeM365Dashboard.fs`, called once from `Smoke.fs`; recorded in
  `docs/evidence/0019c-m365-dashboard-persistence/smoke-expected.json`):
  1. `Goal 0019c m365 dashboard unregistered` — all RIDs: GitHub mock start in a temp home,
     `GET /dashboard/api/m365` -> 200 with `registered:false`, default endpoint/built-ins, `modelCount:0`, no broker
     token acquisition. The same behavior is covered by
     `M365DashboardApiTests.ProjectionUnregisteredReportsDefaults`.
  - **Judgment (0019c-owned Codec classes, not 0007a `SmokeExpectedTests`).**
    `M365DashboardProvenanceTests.SmokeChecks` reads
    `docs/evidence/0019c-m365-dashboard-persistence/smoke-expected.json` and requires
    `Goal 0019c m365 dashboard unregistered` pass on every RID; `SmokeExpectedTests.cs` and 0007a remain
    byte-identical. `M365DashboardProvenanceTests.FixtureAndProbeManifestsClaimEveryFile` checks the fixture/probe
    manifests claim every fixture, probe and evidence file.
  - **Thresholds/mutation/scope judgments.** `M365DashboardThresholdsTests.ThresholdsMatchContract` asserts
    `count-thresholds.json` equals `probes/count-thresholds.oracle.json` entry for entry;
    `M365DashboardMutationPlanTests.EveryRowHasIdAndCaught` parses the mutation table and evidence descriptors and
    requires unique ids, `caught`, and red/green logs; `M365DashboardMatrixCoverageTests.ScopeSurfacesMatchContract`
    checks `scope-coverage.json` covers F1-F3 once and each referenced class/smoke matches thresholds/smoke-expected.
- Harness placement/load order: `.harness/Ghcp.Harness.fsproj` and `.harness/All.fsx` add `SmokeM365Dashboard.fs`
  after `SmokeDashboardRefresh.fs` and after 0019b's `SmokeM365.fs`, before `Smoke.fs`; `Smoke.fs` calls
  `SmokeM365Dashboard.run` once. No new script type, no `.sh/.ps1/.mjs/.js`.
- Evidence layout (0002c/0002e):
  - `docs/evidence/0019c-m365-dashboard-persistence.md`;
  - `docs/evidence/0019c-m365-dashboard-persistence/count-thresholds.json` and `smoke-expected.json`;
  - `docs/evidence/0019c-m365-dashboard-persistence/mutations/<id>.{json,red.trx,green.trx}` (7 rows: `c01`,
    `c02`, `m01`, `m02`, `m03`, `d01`, `d02`; schema 2 descriptors, one physical line, restored byte-for-byte;
    red/green class-scoped TRX);
  - `docs/evidence/0019c-m365-dashboard-persistence/probes/`: `parse-count-thresholds.ts`,
    `parse-mutation-plan.ts`, `check-generators.ts`, manifests (`*.manifest.json`), extracted JSON
    (`count-thresholds.oracle.json`, `mutation-plan.json`, `generators.check.json`, `*.out.txt`);
  - local/CI judgment artifacts: `artifacts/counts/0019c/<project>/<rid>/`, `artifacts/0019c/gate.json`,
    `artifacts/0019c/smoke.json`, `artifacts/0019c/base/` (base-red TRX and smoke JSON);
  - fixtures: `tests/Ghcp.CodecTests/Fixtures/DashboardM365/{scope-coverage.json,manifest.json}` is required;
    Host fixtures, if any, live under `tests/Ghcp.HostTests/Fixtures/DashboardM365/` (mirrors the `DashboardM365`
    slice; no fixture root collision with 0019b's `Fixtures/M365Target`).
  - No receipt in `evidence-clauses`; no other goal's evidence tree is edited. 0019b evidence and frozen 0013a/0013b
    evidence remain byte-identical.
- Harness-restraint: no new package, no new guard, no `evidence-clauses` receipt, no `--goal` parameter, no `bench`
  scenario. No new NamingGuard roots.

### Scope coverage (0019c)

`tests/Ghcp.CodecTests/Fixtures/DashboardM365/scope-coverage.json` (mandatory) maps:

| Surface | Coverage |
|---|---|
| F1 `ConfigFileStore` merge/unknown preservation/validation | `ConfigFileStoreTests` (3 moved rows), mutation `c01` |
| F2 `AccountRegistry` register/configure/remove, persist messages, runtime effects, deletions, default route | `M365DashboardApiTests` register/account/hostname/endpoint/configure/remove/default rows (rows 10-21, 28); mutations `m01`-`m03` |
| F3 dashboard routes/projection/accounts/models/overview/refresh, schema regeneration, handoff | `M365DashboardApiTests` 1-28; smoke check `Goal 0019c m365 dashboard unregistered`; `ui-contract --check`; mutations `d01`, `d02` |
| Evidence/provenance (F1-F3) | `M365DashboardThresholdsTests`, `M365DashboardMutationPlanTests`, `M365DashboardProvenanceTests`, `M365DashboardMatrixCoverageTests`; `scope-coverage.json`; `smoke-expected.json` |

## Filtered counts (R-COUNTS)

Thresholds are exact case counts from TUnit TRX (method + parameterized argument rows). 0019c's share is **58
cases** (30 Codec + 28 Host); with 0019b core's 168 cases the combined split is **226 cases** (122 Codec + 104 Host).
No fixed base-total invariant is pinned.

| Class | Project | Threshold | Composition |
|---|---|---|---|
| `ConfigFileStoreTests` | `Ghcp.CodecTests` | 25 | existing 22 + 3 moved `m365` merge rows (`M365UpdateMergesKnownPropertiesAndPreservesUnknownSubKey`, `M365UpdateClearsNullPropertyAndAbsentUpdateRemovesKey`, `M365UpdateValidatesMergedConfigAndLeavesFileUnchanged`) |
| `M365DashboardThresholdsTests` | `Ghcp.CodecTests` | 1 | `ThresholdsMatchContract` |
| `M365DashboardMutationPlanTests` | `Ghcp.CodecTests` | 1 | `EveryRowHasIdAndCaught` |
| `M365DashboardProvenanceTests` | `Ghcp.CodecTests` | 2 | `FixtureAndProbeManifestsClaimEveryFile`, `SmokeChecks` |
| `M365DashboardMatrixCoverageTests` | `Ghcp.CodecTests` | 1 | `ScopeSurfacesMatchContract` |
| `M365DashboardApiTests` | `Ghcp.HostTests` | 28 | enumerated below |

Sum: Codec `25 + 1 + 1 + 2 + 1 = 30`; Host `28`; 0019c total `58`; combined split `168 + 58 = 226` cases. The four
new Codec judging classes (five rows) and the new Host default-route row are 0019c-owned; evidence is also judged by
`evidence-guard`, `trx-counts --capture`, and the smoke command.

**Host rows (case-by-case; threshold == row count).**

- `M365DashboardApiTests` (28): 1 `ProjectionUnregisteredReportsDefaults`;
  2 `ProjectionRegisteredReportsIdentityAndTokenExpiry`; 3 `ProjectionReportsServingBackendAndInstallState`;
  4 `ClientModelPrefersMessagesCapableModel`; 5 `ClientModelFallsBackToFirstModelThenDefault`;
  6 `ProjectionReadsInstallStateWithoutTokenAcquire`; 7 `ProbeReportsReadinessWithoutSignIn`;
  8 `SignInInvalidPayload400`; 9 `SignInReturnsIdentityWithoutTokenAndLeavesSelection`;
  10 `RegisterReturnsProjectionAndPersists`; 11 `RegisterInvalidPayload400`;
  12 `RegisterFailureReportsCouldNotRegisterMessage`; 13 `AccountChangeRepinsAndPersists`;
  14 `AccountInvalidPayload400`; 15 `HostnameChangeUpdatesRouting`; 16 `HostnameInvalidPayload400`;
  17 `EndpointChangeRebuildsRuntimeAndCatalog`; 18 `EndpointInvalidPayload400`;
  19 `ConfigureFailureRestoresSnapshotAndJournal`; 20 `RemoveFailureReportsCouldNotRemoveMessage`;
  21 `RemoveViaAccountsRouteRejectsOnlyAndDefaultTargets`; 22 `M365OverviewQuotaIsNotApplicable`;
  23 `M365OverviewUnavailableTargetDegradesCopilotHealth`;
  24 `RefreshReportsM365GithubAndQuotaNotApplicable`;
  25 `AccountsRowProjectsM365UpstreamIdentityAndTenant`;
  26 `ModelsTargetAndTargetsReportUpstreamM365`;
  27 `OverviewAuthReportsM365UpstreamAndIdentity`;
  28 `DefaultViaAccountsRouteSetsM365Target`.

`probes/parse-count-thresholds.ts` parses the table above (header exactly `Class | Project | Threshold |
Composition`) with mdast + GFM and writes `probes/count-thresholds.oracle.json` as
`[{class, project, threshold}]`; committed `count-thresholds.json` must equal it. `probes/parse-mutation-plan.ts`
parses the mutation table below and the evidence mutation table and records uniqueness/caught/log checks.
`M365DashboardThresholdsTests` asserts the equality; `M365DashboardMutationPlanTests` asserts the plan checks.

## Verification and mechanical Done-when

**Shared clauses.** Every item uses these clauses.

1. **Gate and CI.**
   `dotnet fsi build.fsx gate --group all --json` (local env `NuGetAudit=false`, `CI`/`GITHUB_ACTIONS` unset,
   `DOTNET_CLI_TELEMETRY_OPTOUT=1`, `TESTINGPLATFORM_TELEMETRY_OPTOUT=1`) passes on all tier-1 RIDs. `ci.yml` adds one
   step immediately after the **last existing capture step on the 0019c implementation merge-base** (base-relative;
   after 0019b and 0016c merge) and before any non-capture verification step:
   `dotnet fsi build.fsx trx-counts --capture --trx artifacts/counts/0019c --thresholds
   docs/evidence/0019c-m365-dashboard-persistence/count-thresholds.json` with `GHCP_CI_CODE_COMMIT` set. No existing
   capture step is reordered. The step fails on missing/malformed TRX, failed tests, missing threshold, or extra rows
   in a 0019c-owned class. Smoke: `.harness/Ghcp.Harness.fsproj` and `.harness/All.fsx` load `SmokeM365Dashboard.fs`
   after `SmokeDashboardRefresh.fs` and 0019b's `SmokeM365.fs` and before `Smoke.fs`; `Smoke.fs` calls
   `SmokeM365Dashboard.run` once.

2. **Filtered counts (R-COUNTS).** On the head, each class threshold in the table passes on win-x64, linux-x64 and
   osx-arm64 tier-1 (and tier-2 where built), with `@failed=0`, `@executed=@passed`. `ConfigFileStoreTests` stays
   above 0013b's >=22 threshold at head 25; `M365DashboardApiTests` is a new 0019c-owned class with exact threshold
   28; the four new 0019c Codec judging classes match their thresholds (`M365DashboardThresholdsTests` 1,
   `M365DashboardMutationPlanTests` 1, `M365DashboardProvenanceTests` 2, `M365DashboardMatrixCoverageTests` 1). No
   0019c threshold names a class outside this table; every 0019c-owned class appears here and 0019b core classes
   stay in 0019b. `M365DashboardThresholdsTests`, `M365DashboardMutationPlanTests`,
   `M365DashboardProvenanceTests` and `M365DashboardMatrixCoverageTests` are the judging artifacts; probes
   regenerate byte-identically with `check-generators.ts`; evidence uses STJ and `XDocument`, never console scraping.

3. **Base-red (base-relative; on the actual 0019c implementation merge-base after 0019b and 0016c merge).** Commands
   use the TRX/XDocument or smoke JSON judgment, not console text; environment as clause 1. On that merge-base:
   - `ConfigFileStoreTests` exists with `@total = 22`; the 3 new F row names
     (`M365UpdateMergesKnownProperties...`, `M365UpdateClearsNullProperty...`, `M365UpdateValidatesMerged...`) match
     zero tests on base (exit 8) and 3 passed on head.
   - New 0019c Codec classes (`M365DashboardThresholdsTests`, `M365DashboardMutationPlanTests`,
     `M365DashboardProvenanceTests`, `M365DashboardMatrixCoverageTests`) match zero tests on base (exit 8) and pass
     their thresholds on head.
   - `M365DashboardApiTests` matches zero tests on base (exit 8); on head it has 28 passed.
   - `Smoke.fs` on base reports no `Goal 0019c ...` checks; head carries
     `Goal 0019c m365 dashboard unregistered` with `status:"pass"` on every RID;
     `M365DashboardProvenanceTests.SmokeChecks` judges `0019c`'s own `smoke-expected.json`.
   - Existing 0016a/0016b/0016c, 0013a/0013b, 0019/0019a and 0019b tests/evidence keep their counts and remain
     green; base `evidence-guard --json` reports `findings: []`.

4. **Behavior checks behind the counts.**
   - F1: merge in place, append missing, JSON `null` removes stored property, `update == null` removes top-level
     key, unknown sub-keys (`futureKey`/nested object) preserved, invalid merged config leaves file unchanged,
     `failOnReadError` obeys existing behavior.
   - F2: register/configure/remove journal and rollback, exact `persistOrFail`/error messages, endpoint save while
     unregistered, deletion of `m365` never deletes WAM accounts, `POST /dashboard/api/accounts/default` with
     `m365` sets the default and projection reflects it, account/UPN/`authBackends` call `UpdateOptions`, endpoint
     change rebuilds runtime/catalog, hostname change updates routing only.
   - F3: projection fields, unregistered defaults, probe/sign-in/register/account/hostname/endpoint payloads/errors,
     client model preference, accounts `upstream:"m365"`/identity/tenant, models target/targets `upstream:"m365"`,
     overview auth `upstream`/identity, quota/github `not_applicable` + availability-aware health, refresh M365
     branch, `servingBackend`/`installState`; 0019c regenerates affected existing
     `dashboard-{accounts,models,overview}` schemas and adds no new schema file (0020 adds
     `dashboard-m365.schema.json`).
   - No token value appears in logs, errors, dashboard JSON, smoke stdout or evidence; dashboard guard/CORS/base
     headers and bodyless/JSON Content-Type rules come from 0016a/0016b.

5. **Smoke.** `dotnet fsi build.fsx smoke --json artifacts/0019c/smoke.json` on each tier-1 RID reports `ok:true` and
   `Goal 0019c m365 dashboard unregistered` with `status:"pass"`. No WAM or network beyond loopback/mock; egress
   denied passes.

6. **Test quality (binding).** One mutation id per row below, **7 total**, all `caught`/`red`; no `not run` row. Each
   mutation is one physical line under `src/`; placeholders `<...>` are resolved at implementation to the exact
   `<path>:<line>` of the change in that mutation's `<id>.json` (`mutation:{path,line,old,new}`), while numeric
   anchors on existing files are planned targets (the descriptor records the committed line). Proof tests are fully
   qualified TUnit display names, one proof per row, character-exact; simple methods have no parameter suffix. Mutate
   the production copy, never tests/fixtures.

   | Id | Area | Proof test (display name) | One-line mutation |
   |---|---|---|---|
   | c01 | Config merge (moved) | `Ghcp.CodecTests.ConfigFileStoreTests.M365UpdateMergesKnownPropertiesAndPreservesUnknownSubKey` | `src/Ghcp/Features/GhcpConfiguration/ConfigFileStore.cs:<m365 raw seed>` — seed the merged `m365` object from an empty object instead of the stored raw object, dropping unknown `futureKey` |
   | c02 | Config merge | `Ghcp.CodecTests.ConfigFileStoreTests.M365UpdateClearsNullPropertyAndAbsentUpdateRemovesKey` | `src/Ghcp/Features/GhcpConfiguration/ConfigFileStore.cs:<m365 null/absent>` — write `null` for an absent update instead of removing the key |
   | m01 | Registry register | `Ghcp.HostTests.M365DashboardApiTests.RegisterFailureReportsCouldNotRegisterMessage` | `src/Ghcp/Features/AccountRegistry/AccountRegistry.cs:<register failure>` — use `Could not update the M365 target.` for register failure |
   | m02 | Registry configure | `Ghcp.HostTests.M365DashboardApiTests.ConfigureFailureRestoresSnapshotAndJournal` | `src/Ghcp/Features/AccountRegistry/AccountRegistry.cs:<configure rollback>` — skip restoring the previous snapshot/table on configure failure |
   | m03 | Registry remove | `Ghcp.HostTests.M365DashboardApiTests.RemoveFailureReportsCouldNotRemoveMessage` | `src/Ghcp/Features/AccountRegistry/AccountRegistry.cs:<remove failure>` — use `Could not update the M365 target.` for remove failure |
   | d01 | Dashboard client model | `Ghcp.HostTests.M365DashboardApiTests.ClientModelPrefersMessagesCapableModel` | `src/Ghcp/Features/DashboardM365/DashboardM365Projection.cs:<client model>` — pick the first catalog model instead of the first Messages-capable model |
   | d02 | Overview quota | `Ghcp.HostTests.M365DashboardApiTests.M365OverviewQuotaIsNotApplicable` | `src/Ghcp/Features/DashboardOverview/DashboardAccountHealth.cs:<M365 quota branch>` — report `unavailable` instead of `not_applicable` for M365 |

   `c01` proof includes a stored `futureKey` nested object; `d02` targets 0016a's `DashboardAccountHealth` (no
   `DashboardOverviewProjection` exists in 0016a).

7. **Evidence (0002c/0002e).** `docs/evidence/0019c-m365-dashboard-persistence.md` plus the directory layout in
   section G; `evidence-guard` over the repo reports zero findings. Evidence base is recorded in the implementation
   PR and in every manifest; base/re-pin evidence uses the 0019c implementation merge-base (after 0019b and 0016c).
   The evidence commit records `gate.json`, `smoke.json`, filtered counts per RID/project/class, base-red zero-match
   TRX + default smoke, 7 mutation descriptors/logs, and probe outputs. No evidence-only commit satisfies a pass
   condition. No other goal's evidence is edited.

8. **Constraints that must hold.**
   - No new translator or wire; no OS check outside `src/Ghcp/Platform/` (`platform-guard`), no banned type/folder
     names (`naming-guard`), no regex/string scraping (`scrape-guard`), no dependencies
     (`aot-and-dependencies`), no `IL2xxx`/`IL3xxx`.
   - 0019b core behavior, headers, catalog, gates, config validation and CLI remain unchanged; 0016a/0016b/0016c
     behavior stays green except the M365 value-set branches named in F3; no token/auth header/prompt/body logged or
     persisted; no WAM/login in tests or smoke.
   - LOC limits: no file crosses the 800-line ratchet or 1,000-line cap; `AccountRegistry`/`DashboardM365`/overview
     growth uses partials where needed; `git diff --check` passes; `dotnet fsi build.fsx evidence-guard --json`
     returns `findings: []`.

9. **Out of scope.** M365 route-target core (0019b), broker chain/backends (0019/0019a), dashboard M365 UI panel and
   `dashboard-m365.schema.json` snapshot (0020), `debug` M365 tooling (0021), non-Windows M365 credentials, endpoint
   failover, M365 benchmark scenarios, and the 0016a/0016b/0016c contracts themselves (only the M365 branches/rows
   named in F).

10. **Design-doc edits the implementation PR makes (same PR, before evidence-only commits).**
    - `docs/design.md` goal row for 0019c (completion state at merge; prerequisite 0019b, 0016c).
    - `docs/design/parity-matrix.md`: tag dashboard `/dashboard/api/m365*`, account deletion, accounts/models/
      overview/refresh M365 rows and `config.json` m365 merge with 0019c; add/restore delta `config-m365-merge`
      (Bytes: none; moved from 0013b, unknown sub-key preservation), delta `m365-dashboard-fields` (Bytes: none;
      `servingBackend`/`installState` in `/dashboard/api/m365`), M365 overview/refresh `not_applicable` branches and
      M365 accounts/models/overview projection rows (`upstream`, identity, tenant); record that 0019c regenerates
      the existing accounts/models/overview schemas and 0020 adds the `dashboard-m365` schema export row.
    - `docs/design/slice-map.md`: `DashboardM365` (`DashboardM365Endpoint`/`DashboardM365Handler`) slice; the
      `DashboardAccounts`, `DashboardModels`, `DashboardOverview`, `DashboardRefresh`, `AccountRegistry` and
      `ConfigFileStore` M365 branch notes; `M365Target` read-helper/state additions.
    - `.harness/slice-dependencies.txt`:
      `AccountRegistry -> M365Target`, `AccountRegistry -> M365BrokerCredential`, `AccountRegistry -> GhcpConfiguration`,
      `AccountRegistry -> AccountRouting` (existing `Any` edges remain);
      `DashboardM365 -> M365Target`, `DashboardM365 -> M365BrokerCredential`, `DashboardM365 -> AccountRouting`,
      `DashboardM365 -> AccountRegistry`, `DashboardM365 -> DashboardAccessGuard`,
      `DashboardM365 -> GhcpConfiguration`;
      `DashboardAccounts -> M365Target`; `DashboardOverview -> M365Target`; `DashboardRefresh -> M365Target`;
      `ModelCatalog`/core edges are 0019b's. `M365BrokerCredential -> M365Target` is **not** an edge.
    - `docs/design/aot-and-dependencies.md`: no new package; note the M365 dashboard slice and schema regeneration.
    - `docs/design/security.md`: cite the M365 dashboard routes using 0016a/0016b guard/CORS/base headers and the
      no-token/no-log rules (no new policy); note 0019c config persistence preserves unknown sub-keys.
    - `docs/design/harness-and-ci.md`: add the 0019c CI count capture step after the last existing capture step on
       the 0019c implementation merge-base (base-relative), the `Goal 0019c m365 dashboard unregistered` smoke
       check and `SmokeM365Dashboard.fs` load order after `SmokeM365.fs`.
    - `contract/dashboard/*.schema.json`: 0019c regenerates the affected existing `dashboard-overview`,
      `dashboard-accounts` and `dashboard-models` schemas from the updated M365 value-set DTOs and updates 0016c
      `DashboardContractExportTests`/fixtures only where they pin the narrower value set; `DashboardContractCatalog`
      stays at 10 files (no `dashboard-m365.schema.json`); 0020 adds `dashboard-m365.schema.json`, regenerates the
      TS client and updates the pin to 11.
    - `.harness/evidence-frozen.txt`: append `0019c-m365-dashboard-persistence` only in the merging PR when `Done` is
      first word of the goal `Status:` and the goal-table cell.

## Section H pins (existing tests/files 0019c edits)

Every pin below is intentional; unlisted files must remain byte-identical. Re-verify line numbers on the 0019c
implementation merge-base (after 0019b and 0016c merge).

| File | Pin / reason |
|---|---|
| `src/Ghcp/Features/GhcpConfiguration/ConfigFileStore.cs` | Add `UpdateM365Async` + `M365ConfigUpdate` merge using typed known fields from 0019b + raw unknown preservation (`futureKey`), delta `config-m365-merge`. |
| `tests/Ghcp.CodecTests/ConfigFileStoreTests.cs` | Existing 22 rows unchanged; add 3 rows: `M365UpdateMergesKnownPropertiesAndPreservesUnknownSubKey` (with `futureKey` nested object; also typed `authBackends`), `M365UpdateClearsNullPropertyAndAbsentUpdateRemovesKey`, `M365UpdateValidatesMergedConfigAndLeavesFileUnchanged`. |
| `src/Ghcp/Features/GhcpConfiguration/M365Config.cs` | Reuse the 0019b typed `AuthBackends`; no shape change unless `M365ConfigUpdate` lives beside it; unknown `futureKey` stays in `Extensions`. |
| `src/Ghcp/Features/AccountRegistry/AccountRegistry.cs` | Add exact `RegisterM365TargetAsync`/`RemoveM365TargetAsync`/`ConfigureM365TargetAsync`/`PersistM365TargetAsync` + exact messages using 0016b transaction/publish; account/UPN/`authBackends` updates call `M365BrokerCredential.UpdateOptions` (`AccountRegistry -> M365BrokerCredential`); GitHub mutation behavior unchanged. |
| `src/Ghcp/Features/M365Target/M365Target.cs`, `M365TargetState.cs` (0019b) | Add 0019c dashboard read helpers (Models, model count, serving backend, install state via `GetInstallState` only) and selected account identity/tenant/token-expiry fields; no token exposure; core behavior unchanged. |
| `src/Ghcp/Features/DashboardM365/DashboardM365Endpoint.cs`, `DashboardM365Handler.cs`, `DashboardM365Projection.cs` (new) | HTTP slice names per R6; projection/routes use 0016a/0016b guard/CORS/base headers, no duplicate guard. |
| `src/Ghcp/Features/DashboardAccounts/DashboardAccountsHandler.cs` (0016b) | Add M365 account row branch (`upstream:"m365"`, identity, tenant from `M365TargetState`) for `GET /dashboard/api/accounts` (`handler.ts:138-142`); `DashboardAccounts -> M365Target` edge. |
| `src/Ghcp/Features/DashboardModels/DashboardModelsHandler.cs` / projection (0016a) | Add M365 `target.upstream`/`targets[].upstream:"m365"` branches (`handler.ts:178,184`). |
| `src/Ghcp/Kernel/DashboardWire/*` (0016a/0016b) | Widen upstream value sets to `github|m365`, quota status to include `not_applicable` (`contract.ts:28`), `DashboardGithubHealth.status` to include `not_applicable`, and accounts identity/tenant M365 values; regenerate affected schemas. |
| `src/Ghcp/Features/DashboardOverview/DashboardAccountHealth.cs`, `DashboardOverviewHandler.cs` (0016a) | Add M365 auth `upstream`/identity, quota status `not_applicable` (widened `DashboardQuotaStatus`) and github `not_applicable`, plus availability-aware `copilotHealthy` branches (d02 anchor). |
| `src/Ghcp/Features/DashboardRefresh/DashboardMetadataRefresher.cs` (0016c) | Add M365 refresh branch (`metadata-refresh.ts:142-153`): skip identity/quota, models still refresh. |
| `src/Ghcp/Features/DashboardAccessGuard/*` (0016a) | No new code; M365 routes consume existing guard/CORS/base headers. |
| `src/Ghcp/Features/Hosting/*` | Wire `DashboardM365Endpoint`, route table and the 0019c dashboard surfaces; default GitHub pipeline unchanged. |
| `tests/Ghcp.HostTests/HostFixture.cs` | Extend head-only M365/fake-broker hooks for dashboard API tests; default fixture unchanged. |
| `tests/Ghcp.CodecTests/CodecTestTimeoutPolicyTests.cs` | Add the four new 0019c Codec classes (`M365DashboardThresholdsTests`, `M365DashboardMutationPlanTests`, `M365DashboardProvenanceTests`, `M365DashboardMatrixCoverageTests`) to the timeout-policy scan (0019b core adds its own classes). |
| `tests/Ghcp.HostTests/HostTestTimeoutPolicyTests.cs` | Add `M365DashboardApiTests` to the timeout-policy scan (0019b core adds the four core Host classes). |
| `tests/Ghcp.HostTests/FakeM365Broker.cs` | Reuse/extend fake broker for M365 dashboard Host tests (no WAM). |
| `.harness/Smoke.fs`, `.harness/SmokeM365Dashboard.fs` (new), `.harness/Ghcp.Harness.fsproj`, `.harness/All.fsx` | Add `SmokeM365Dashboard.fs` after `SmokeDashboardRefresh.fs` and 0019b's `SmokeM365.fs`, before `Smoke.fs`; call `SmokeM365Dashboard.run` once; existing checks unchanged. |
| `tests/Ghcp.CodecTests/Fixtures/DashboardM365/{scope-coverage.json,manifest.json}` (new) | Mandatory F1-F3 scope map and fixture/probe manifest; no existing fixture edited. |
| `tests/Ghcp.HostTests/Fixtures/DashboardM365/*` (new, if any) | Host parity fixtures; no existing fixture edited. |
| `.github/workflows/ci.yml` | Insert the 0019c `trx-counts --capture` step after the last existing capture step on the 0019c implementation merge-base (base-relative); no other step edits. |
| `.harness/evidence-frozen.txt` | Append `0019c-m365-dashboard-persistence` only at merge. |
| `docs/design/{design,slice-map,canonical-ir,security,parity-matrix,aot-and-dependencies,harness-and-ci}` | Contract/design edits listed in clause 10; `docs/design.md` goal row 0019c is already Ready in the activation PR. |
| `contract/dashboard/*.schema.json` (0016c), `src/Ghcp/Features/DashboardContract/*` (0016c) | 0019c regenerates the affected existing `dashboard-overview`, `dashboard-accounts` and `dashboard-models` schemas through 0016c's exporter; `DashboardContractCatalog` stays at 10 files (no `dashboard-m365.schema.json`); update 0016c `DashboardContractExportTests`/fixtures only where they pin the narrower value set; 0020 adds `dashboard-m365.schema.json` and moves the pin to 11. |

No shipped/Ready/Done goal file other than `docs/design.md` and the design files above is edited; 0019b core
evidence and frozen 0013a/0013b remain unchanged. `NamingGuard` roots/rules are unchanged (new fixture root mirrors
`DashboardM365`; no cross-slice fixture root is added).

## Change log

- 2026-12-27 (activation r1, owner decision item 78): created by splitting the former single 0019b at the F seam;
  moved F1/F2/F3, the 7 mutations `c01`/`c02`/`m01`-`m03`/`d01`/`d02`, smoke check
  `Goal 0019c m365 dashboard unregistered`, 58 cases (30 Codec: 25 `ConfigFileStoreTests` + 5 judging rows in four
  new 0019c classes; 28 Host `M365DashboardApiTests`), Section H F pins, and the
  `config-m365-merge`/`m365-dashboard-fields` deltas here. Prerequisite 0019b and 0016c; ~8.0 h (F 6.5 + ~1.5
  evidence/judging overhead; <=12 h, no waiver); Status Ready, waits on prerequisites; no product code touched.
- 2026-12-27 (review r4 fixes): restored 0019c's judging artifacts
  (`M365DashboardThresholdsTests` 1, `M365DashboardMutationPlanTests` 1, `M365DashboardProvenanceTests` 2 reading
  `docs/evidence/0019c-m365-dashboard-persistence/smoke-expected.json`, `M365DashboardMatrixCoverageTests` 1 over
  mandatory `scope-coverage.json`), added
  `M365DashboardApiTests.DefaultViaAccountsRouteSetsM365Target` (row 28), refreshed 0016 anchors, made CI/smoke
  placement base-relative, removed the dead m365-upstream link and the fixed original-total invariant; 0019c is 58 cases
  (30 Codec + 28 Host), combined split 226 cases.
