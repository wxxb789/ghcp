# 0016c - Dashboard metadata refresh and contract export

Status: Done (2026-12-28, contract lane r2; third contract split from former 0016 under the 12 h ceiling with no
waiver: 0016a ~11.75 h, 0016b ~10.75 h, 0016c ~4.5 h; combined ~27.0 h, band 24-29 h after the r1/r2 review re-cost;
all three <= 12 h)

Prerequisite: **0016a merged** and **0016b merged** (`0016a-observability-dashboard-api`,
`0016b-dashboard-account-api-contract`), which require 0013a (`66f342b1`, PR #38), 0013b (`039b0e2f`, PR #41),
0012 (`28eb2963`, PR #22), 0009 (`fa372972`, PR #34), 0010a (`2de43cb9`, PR #39), 0003 and 0004.

**Split and ordering.** Former 0016 was split 2026-12-27 after the r1 contract review; 0016a owns observability,
correlation, CORS, the base dashboard access guard, the monitor GET API and the read snapshot; 0016b owns the
account mutation surface, device-auth sessions, account API routes and the deferred 0013a behaviors. This goal owns
the two remaining pieces: the registry-gated `POST /dashboard/api/refresh` metadata refresh (which needs 0016b's
account mutation/routing semantics and 0016a's quota cache/model projections) and the wire-contract export
(`DashboardContract` slice, `tools/Ghcp.ContractExport`, `ui-contract`, `contract/dashboard/*.schema.json`), which
needs every response type from both earlier halves. Ordering: **0016a -> 0016b -> 0016c**; 0017 consumes the monitor
API from 0016a and the refresh API + generated schema snapshots from 0016c; 0018 consumes the account API from 0016b
and the monitor/refresh APIs from 0016a/0016c (its 0017 prerequisite is transitively all three). Third split
justification: with 0016a at ~11.75 h after moving refresh out, keeping refresh (~1.5 h) and contract export
(~1.75 h) on 0016b would push it above 12 h (~12.75 h); a separate ~4.5 h contract goal keeps every goal <= 12 h
with a clean seam (contract export follows all response types) and no dead code or thinned rows. Case totals:
0016a **89 Codec + 62 Host = 151**, 0016b **53 Codec + 27 Host = 80**, 0016c **22 Codec + 4 Host = 26**; series
**164 Codec + 93 Host = 257**, 33 mutations, 6 smoke checks.

**Pinned reference.** ghc-proxy at `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` (clean checkout at
`Q:/.tools/temp/ghc-proxy-ee0b3d56`, verified 2026-12-26). Every rule, message and threshold below cites that commit.

## Why

`POST /dashboard/api/refresh` refreshes GitHub identity, quota and model metadata for every routed account from one
dashboard action; it must coalesce concurrent clicks, time out each account independently, bind each account's
runtime, and report `ok`/`partial`/`unavailable` without exposing tokens or raw errors. The dashboard JSON wire
contract must be exported as deterministic checked-in JSON Schema snapshots so the 0017 UI generates its TS client
from one source and drift fails CI, with no `ui/` or pnpm involvement in this goal.

## Starting point (verified on `main` `039b0e2f`, 2026-12-27; re-verify on the 0016a and 0016b merge commits before
dispatch — stop if their contract types or quota cache differ)

- **No refresh route or refresher.** `GhcpEndpointMap.cs:10-23` maps no `/dashboard*` route on `039b0e2f`;
  after 0016a/0016b only the monitor GETs and account API routes exist. There is no `DashboardRefresh` slice,
  `DashboardMetadataRefresher`, metadata refresh request/response contract, identity-refresh delegate, or
  `POST /dashboard/api/refresh` route. `DashboardQuotaCache`, `AccountRuntime` metadata fields and
  `AccountRegistryAccessor` exist from 0016a; account API routes exist from 0016b.
- **No contract export.** `tools/` has only `Ghcp.LoadClient` and `Ghcp.MockUpstream`; `contract/` does not exist;
  `.harness/UiContract.fs`/`ui-contract` do not exist; `docs/design/harness-and-ci.md:64` documents
  `ui-contract [--check]` as a planned command. The STJ dashboard contract types from 0016a/0016b are
  source-generated in the `Ghcp` assembly.
- **Guard/refresh relevant pins after 0016a/0016b.** `DashboardAccessGuard` from 0016a performs peer/hostname/
  `Sec-Fetch-Site`/Origin checks and base headers; 0016b adds the mutation Content-Type rule (present non-JSON on
  `POST/PUT/PATCH/DELETE` -> 403; JSON-body routes require JSON; bodyless mutations allowed). Refresh is a bodyless
  mutation: `Content-Type` may be omitted; a present non-JSON value is rejected 403 and JSON is accepted. Dashboard
  routes are excluded from activity/console logging.

## Reference map (pinned `039b0e2f`; ghc-proxy `ee0b3d56`)

**ghc-proxy reference (`src/`):**

- `routes/dashboard/metadata-refresh.ts:1-183` — `DEFAULT_METADATA_TIMEOUT_MS = 5_000`; `DashboardMetadataStatus =
  ok|stale|unavailable|not_applicable`; `DashboardAccountMetadataRefresh` `{github:{status}, models:{status},
  name, quota:{status}}`; `DashboardMetadataRefresh` `{accounts, status: ok|partial|unavailable}`;
  `DashboardMetadataRefreshDependencies` (`refreshGitHubIdentity(signal)`, `refreshModels(signal)`);
  `DashboardMetadataRefresher.refresh(accounts, quotaCache)`: fingerprint = `name\0hostname` sorted joined by
  `\u0001`; same fingerprint and every account runtime identical (`===`) returns the in-flight promise; if a
  pending refresh is queued, the newest accounts/fingerprint/quotaCache replace it and all callers share the
  pending promise; if in-flight, create one pending promise; `startRefresh` runs accounts in parallel, computes
  statuses excluding `not_applicable`, `ok` when every status is `ok`, `partial` when any `ok` or `stale`, else
  `unavailable`; on settle starts the pending snapshot; `refreshAccount` runs inside
  `runWithAccountRuntime(account.runtime)`, creates an `AbortController` with 5 s timer aborting
  `Dashboard metadata refresh timed out.` (TimeoutError), runs `Promise.allSettled([refreshGitHubIdentity,
  quotaCache.refresh(), refreshModels])`, clears timeout in `finally`, maps fulfilled -> `ok`, failed with prior
  value (github: `authStore.githubValidatedAt !== undefined`; models: `modelCache.getModels() !== undefined`) ->
  `stale`, failed without prior -> `unavailable`, quota failed -> `unavailable` (or cache's own status),
  github/models `not_applicable` for M365 (M365 itself is 0019c); `refreshStatus` helper; `accountFingerprint`;
  `dashboardMetadataRefresher` singleton (ghcp injects/owns one per Hosting application, no static global).
- `routes/dashboard/route.ts:276-283` (refresh route: requires accountManager, snapshot routingEnabled true else
  409 `Account management is unavailable for this process configuration.`, calls refresher with snapshot accounts
  and quota cache, returns `apiResponse(result)`); `:416-456` guard/base headers (0016a/0016b);
  `:457-483` `apiResponse`/`apiError` envelope.
- `routes/dashboard/contract.ts:1-350` — refresh response shape inside `MetadataRefreshResponse`; all other
  envelope/error/quota/health/queue/overview/models/behavior/observed-request/requests/account/session types used
  by the schema export.
- `lib/token.ts` `refreshGitHubIdentity` (uses runtime GitHub token/API base, `/user` login, sets
  `githubLogin`/`githubValidatedAt` on success); `clients/factory.ts` `cacheModels` (reloads that runtime's model
  catalog, preserves previous on failure).
- `routes/dashboard/route.ts:47-53` base headers; `routes/dashboard/contract.ts` request/response shapes;
  `tests/dashboard-metadata-refresh.test.ts` and `tests/dashboard-contract.test.ts` are the reference rows.

**Repo map pinned on `039b0e2f`:**

- `src/Ghcp/Hosting/GhcpApplication.cs:41-249` (CreateAsync `:41`, DI `:79-116`, routed/legacy startup `:183-210`,
  hostname selection `:225-226`, drain/non-canonical `:227-248`, endpoint map `:249`);
  `src/Ghcp/Hosting/GhcpEndpointMap.cs:10-23`.
- `src/Ghcp/Features/DashboardOverview/DashboardQuotaCache.cs` (0016a; TTL 60 s, timeout 5 s, per-runtime identity,
  `Get`/`Refresh`), `DashboardOverview` health/projection types (0016a);
  `DashboardAccessGuard`/`DashboardBaseHeaders`/error helper (0016a/0016b); `DashboardModels` model projection
  types (0016a); `DashboardAccounts`/`AccountRegistry` snapshot types (0016a/0016b);
  `AccountRegistryAccessor` (0016a).
- `src/Ghcp/Features/AccountRegistry/AccountRegistry.cs:16-281`; `AccountRegistryAccessor`; `AccountRuntime.cs`
  (0016a fields `GitHubLogin`, `GitHubValidatedAt`, `AccountType`); `ModelCatalog` (0016a raw fields);
  `GitHubDeviceFlowClient.GetUserAsync` (`GitHubDeviceFlowClient.cs:247`) for the identity-refresh delegate.
- `src/Ghcp/Kernel/DashboardWire/*` (0016a: shared envelope/error DTOs);
  `src/Ghcp/Features/DashboardContract/*` (new); `src/Ghcp/Features/DashboardRefresh/*` (new);
  `.harness/Ghcp.Harness.fsproj`, `.harness/All.fsx`, `.harness/Cli.fs`, `.harness/Gate.fs`, `.harness/SelfTest.fs`,
  `.harness/Smoke.fs:685-691`, `.harness/NamingGuard.fs:245-253`; `.github/workflows/ci.yml` (0016b capture step).
- `tools/Ghcp.MockUpstream/Ghcp.MockUpstream.csproj` (tool project pattern, lockfile, solution entry),
  `Ghcp.slnx:3`, `Directory.Packages.props` (no new package), `docs/design/harness-and-ci.md:64,844`.
- `tests/Ghcp.CodecTests/CodecTestTimeoutPolicyTests.cs`, `tests/Ghcp.HostTests/HostTestTimeoutPolicyTests.cs`,
  `RoutedHostApp.cs`, `HostFixture.cs`.

## Scope

### A. `DashboardRefresh` slice and `POST /dashboard/api/refresh` (0016c)

- **Slice `DashboardRefresh`** (`src/Ghcp/Features/DashboardRefresh/`; one top-level type per file):
  - `DashboardRefreshEndpoint`, `DashboardRefreshHandler` (`POST /dashboard/api/refresh`; no body; returns
    `MetadataRefreshResponse` envelope; 409 `Account management is unavailable for this process configuration.`
    when `AccountRegistryAccessor.Current` is null or `GetSnapshot().RoutingEnabled` is false; otherwise calls
    the application's `DashboardMetadataRefresher` with snapshot accounts and `DashboardQuotaCache`, returns 200
    envelope; account errors never surface raw; excluded from activity/console log through 0016a's classifier).
  - `DashboardMetadataRefresher` (`Refresh(accounts, quotaCache)` exact reference algorithm): per-account
    5 s timeout with `TimeProvider`-based timer (no `Date.Now`; tests use `FakeTimeProvider`); cancellation token
    source aborted with `OperationCanceledException("Dashboard metadata refresh timed out.")`; runs each source
    under the account's bound runtime (`AccountRuntimeAccessor.Bind(entry.Runtime, ...)`); sources:
    - identity: Hosting-supplied `IAccountIdentityRefresher` delegate wrapping
      `GitHubDeviceFlowClient.GetUserAsync` with that runtime's GitHub token/API base, updating
      `AccountRuntime.GitHubLogin`/`GitHubValidatedAt` atomically on success (never leaking token);
    - quota: 0016a `DashboardQuotaCache.Refresh()` inside the account bind;
    - models: Hosting-supplied `IAccountModelRefresher` delegate reloading that runtime's `ModelCatalog`, preserving
      the prior catalog on failure.
  - `DashboardMetadataRefreshDependencies`/interfaces (`IAccountIdentityRefresher`, `IAccountModelRefresher`),
    `DashboardMetadataStatus`, `DashboardMetadataRefreshAccount`, `DashboardMetadataRefreshResult`,
    `MetadataRefreshResponse` (envelope + `status: ok|partial|unavailable` + `accounts:[{name, github:{status},
    models:{status}, quota:{status}}]`), `DashboardRefreshRequest` marker (no body).
  - Coalescing exactly as reference: fingerprint `name\0hostname` sorted joined by `\u0001`; same fingerprint and
    every account runtime reference-equal -> return in-flight task; while in-flight, newest pending snapshot
    replaces queued pending (all its callers share its task); on settle start pending; a different runtime with
    same names is a different refresh (no cross-runtime coalescing); `not_applicable` excluded from aggregate;
    aggregate `ok` all ok, `partial` any ok/stale, else `unavailable`; statuses per source as reference.
  - Refresh never mutates routing/credentials and never stops/creates runtime tables; no M365 branch (0019c adds
    it); no account registry mutations; failed identity/model/quota keeps previous projection values.
- **Guard usage:** 0016a/0016b guard applies; refresh is a bodyless mutation: `Content-Type` may be omitted, a
  present non-JSON `Content-Type` is rejected 403 and JSON is accepted; correct `POST` with foreign
  `Origin`/cross-site rejected 403; all responses carry the five base headers.

### B. `DashboardContract` slice, `tools/Ghcp.ContractExport` and `ui-contract` (0016c)

- **Slice `DashboardContract`** (`src/Ghcp/Features/DashboardContract/`):
  - `DashboardContractSchemaExporter` (BCL `System.Text.Json.Schema.JsonSchemaExporter` over the source-generated
    STJ dashboard contract types; deterministic property order from STJ; `$schema`
    `https://json-schema.org/draft/2020-12/schema`, `title` = file stem; envelope/error DTOs from
    `Kernel/DashboardWire`; request body DTOs under `$defs` of the owning response schema) and
    `DashboardContractSchemaWriter` (`WriteAll(root, contractDir)` / `Check(contractDir)` returning drift relative
    paths; UTF-8 no BOM, 2-space indent, LF, trailing newline; byte-for-byte comparison; no writes in check mode).
  - `DashboardContractCatalog` pins **exactly 10** files (no extras): `dashboard-envelope.schema.json`
    (`DashboardEnvelope`), `dashboard-error.schema.json` (`DashboardErrorBody`),
    `dashboard-overview.schema.json` (`DashboardOverviewResponse`), `dashboard-requests.schema.json`
    (`RequestsResponse`, including the ghcp-only `path` field on `ObservedRequest`),
    `dashboard-models.schema.json` (`ModelsResponse`), `dashboard-behavior.schema.json` (`BehaviorResponse`),
    `dashboard-accounts.schema.json` (`AccountsResponse` + add/bootstrap/default request bodies),
    `dashboard-account-authentication.schema.json` (`AccountAuthenticationResponse`),
    `dashboard-account-routing.schema.json` (`RoutingSummaryResponse`),
    `dashboard-metadata-refresh.schema.json` (`MetadataRefreshResponse`). No M365 types (0019c), no UI assets
    (0017).
  - Shared envelope/error DTOs (0016a) live in `src/Ghcp/Kernel/DashboardWire/`; this slice references them plus
    the slices' response types (section E edges).
- **Tool `tools/Ghcp.ContractExport/`**: `Ghcp.ContractExport.csproj` (net11.0 Exe, `ProjectReference` to
  `src/Ghcp/Ghcp.csproj`, no `PublishAot`/RID — unshipped tool, lockfile committed via
  `dotnet restore --force-evaluate`, no new package), `Program.cs` (`[--check] [--dir <path>]`, default
  `contract/dashboard` relative to repo root; exit 0 ok, exit 1 on drift printing relative paths, no writes under
  `--check`), `DashboardContractCommand.cs` delegating to `DashboardContractSchemaWriter`; added to `Ghcp.slnx`.
- **Harness `.harness/UiContract.fs`**: command `ui-contract [--check] [--dir <path>]`; builds/runs the tool in
  Release (`dotnet run --project tools/Ghcp.ContractExport/Ghcp.ContractExport.csproj -c Release --no-restore --`);
  no pnpm/Node/`ui/`; writes snapshots without `--check`, compares and fails on drift with `--check`; registered in
  `.harness/Cli.fs` command dispatch, `.harness/Ghcp.Harness.fsproj` + `.harness/All.fsx`, `gate --group guards`
  (`.harness/Gate.fs` includes `ui-contract --check` in `gate.json`), `.harness/SelfTest.fs` case
  `ui-contract.drift` (plant: copy `contract/dashboard` to temp dir, mutate one field in one schema, run
  `ui-contract --check --dir <temp>` expecting exit nonzero naming the drift file, and `ui-contract --check` on
  the repo expecting exit 0); `docs/design/harness-and-ci.md` canonical command row updated.
- **Checked-in snapshots** `contract/dashboard/*.schema.json` — 10 files generated by the tool; canonical bytes,
  never hand-edited.

### C. Fixtures, probes and mock

- Own probe root `docs/evidence/0016c-dashboard-refresh-contract/probes/`:
  - `parse-count-thresholds.ts` (mdast + GFM) parses this goal's one R-COUNTS table into
    `probes/count-thresholds.oracle.json`.
  - `parse-mutation-plan.ts` parses the test-quality table and evidence mutation table into
    `probes/mutation-plan.json` with derived `result`.
  - `check-generators.ts` proves parser inputs (`goal`, `evidence`), fixture manifests pin
    `ghcProxyCommit=ee0b3d56...`/`ghcProxyClean=true`, and `schemas.manifest.json` lists the 10 schema files +
    SHA-256s + reference commit/clean.
  - `schemas.manifest.json` and `fixtures.manifest.json`.
- Hand-authored reference-derived fixtures (roots mirror new slices; no `NamingGuard` allowlist entry):
  - `tests/Ghcp.CodecTests/Fixtures/DashboardRefresh/refresh-cases.json` — refresher status/coalescing/timeout/
    aggregate cases derived from pinned `metadata-refresh.ts`.
  - `tests/Ghcp.CodecTests/Fixtures/DashboardContract/contract-cases.json` — expected schema names, root types,
    required fields (`schemaVersion const 1`, envelope/error/health/session/refresh fields) and drift cases.
- No new mock API: reuse the two-account `MockUpstream` and device-flow script from 0013a/0013b/0016b; Host rows
  point identity/model/quota loaders at the loopback mock.

### D. Smoke check (published binary, every tier-1 RID)

New `.harness/SmokeDashboardRefresh.fs` module called once from `Smoke.fs` after `SmokeDashboardAccounts.run`,
registered in `All.fsx`/`Ghcp.Harness.fsproj`; one check recorded by `dotnet fsi build.fsx smoke --json`:

- `Goal 0016c dashboard metadata refresh`: provision a routed two-account temp home with the published `ghcp auth
  --account a` / `--account b` against the loopback mock (`--device-script token`), write `config.json` routing
  `{baseHostname:"localhost", defaultAccount:"a", hostnames:{"a.localhost":"a","b.localhost":"b"}}`, start
  published `ghcp start` with `--github-base-url`/`--github-api-base-url` mock; `POST /dashboard/api/refresh`
  without a `Content-Type` returns 200 with `schemaVersion:1`, aggregate `status` in `{ok,partial,unavailable}`,
  two account entries `a`/`b` with `github`/`models`/`quota` statuses, five base headers and `x-request-id`, and
  no mock token or prompt string in the response; `POST /dashboard/api/refresh` with `Origin:
  http://evil.example` returns 403 with the five base headers; `POST /dashboard/api/refresh` with
  `Content-Type: text/plain` returns 403; `GET /dashboard/api/requests` does not contain the refresh calls.

## Done when

**Shared clauses.**

> **Counts (R-COUNTS).** Counts come from TRX, never from console text.
> - One new `ci.yml` tier-1 step, immediately after the 0016b capture step (which follows 0016a and 0013b):
>   `dotnet fsi build.fsx trx-counts --capture --trx artifacts/counts/0016c --thresholds
>   docs/evidence/0016c-dashboard-refresh-contract/count-thresholds.json`, with `GHCP_CI_CODE_COMMIT` like its
>   neighbours. `--capture` runs every threshold filter with `/*/*/<class>*/*` and fails on a missing TRX, missing
>   `Counters`, non-integer attribute, `@failed > 0`, outcome not `Completed`, `@executed != @passed`, `@passed`
>   below threshold, zero-match (exit 8/Total 0), or a class outside the filter; it must exit 0 on every tier-1
>   RID the matrix runs (win-x64, linux-x64; osx-arm64 when restored). Local iteration reads
>   `TestRun/ResultSummary/Counters/@passed` with `XDocument` (namespace
>   `http://microsoft.com/schemas/VisualStudio/TeamTest/2010`); console text is never parsed.
> - **Thresholds are contract literals.** `probes/parse-count-thresholds.ts` parses the one table under "Done when"
>   whose header is `Class | Project | Threshold | Composition`, fails unless exactly one matches and is non-empty,
>   writes `[{class, project, threshold}]` to `probes/count-thresholds.oracle.json`;
>   `DashboardContractThresholdsTests` asserts committed `docs/evidence/0016c-dashboard-refresh-contract/count-thresholds.json`
>   equals that oracle entry for entry.
> - Every threshold equals the cases its row enumerates; every suite is a new class with a unique name; no class,
>   fixture root or probe path collides with earlier goals, 0016a/0016b, or each other; no row's `Class` is a strict
>   prefix of another row's `Class`. `DashboardMetadataRefreshTests`, `DashboardContractExportTests`,
>   `DashboardContractThresholdsTests`, `DashboardContractMutationPlanTests`, `DashboardContractProvenanceTests`
>   and `DashboardRefreshRouteTests` are distinct.
>
> **Self-test results (R-SELFTEST).** For each named case `N`,
> `dotnet fsi build.fsx self-test --filter N --json <path>` exits 0 and parses to `{schema:1, cases:[…]}` with
> exactly one case named `N` and `passed = true`; zero-match exits 1 with `cases: []`. 0016c adds exactly one
> harness self-test case, `ui-contract.drift`; the literal list is the eight existing cases
> `evidence-guard.pass`, `evidence-guard.goal-status`, `trx-counts.provenance`, `trx-counts.incomplete`,
> `trx-counts.zero-match`, `trx-counts.class-scope`, `trx-counts.threshold-shape`, `cli.zero-match-filter`, plus
> `ui-contract.drift` (9). No `selftest-expected.json` is added.
>
> **Behavior must-fail (base before 0016c code; record the actual merge-base, at worst `039b0e2f`).** As commands
> whose judgement is a TRX, smoke JSON artifact, self-test artifact or tool exit code read with `XDocument`/STJ —
> never findings-only console text and never a docs-only change:
> - New Codec class filters exit 8 on the base (`Zero tests ran`, `@total = 0` or no TRX) under
>   `artifacts/0016c/base/`: `DashboardMetadataRefreshTests`, `DashboardContractExportTests`,
>   `DashboardContractThresholdsTests`, `DashboardContractMutationPlanTests`, `DashboardContractProvenanceTests`;
>   head reaches the `@passed` values below. `DashboardRefreshRouteTests` likewise exits 8 on the base and reaches
>   4 on the head.
> - **JSON artifact red:** `dotnet fsi build.fsx smoke --json artifacts/0016c/base/smoke.json` has no check named
>   `Goal 0016c dashboard metadata refresh`; the STJ assertion (present, `status == "pass"`) is red on base, green
>   on head.
> - **Command red:** on the base `dotnet fsi build.fsx ui-contract --check` exits nonzero (unknown command; no
>   `contract/dashboard`), and `self-test --filter ui-contract.drift --json artifacts/0016c/base/ui-contract-drift.json`
>   exits 1 writing `cases: []`; on head `ui-contract --check` exits 0 with the 10 schema files and
>   `ui-contract.drift` exits 0 with `passed = true`.
> - Existing suites (0016a/0016b, 0009/0010a/0012/0013a/0013b) stay green with unchanged counts/names/frozen
>   evidence.
>
> **R-COUNTS table — 0016c total: Codec 22, Host 4 (26).**

| Class | Project | Threshold | Composition |
|---|---|---|---|
| `DashboardMetadataRefreshTests` | `Ghcp.CodecTests` | 11 | single account all sources ok -> aggregate ok; github failure with prior validated -> stale; github failure without prior -> unavailable; models failure with prior catalog -> stale without prior unavailable; quota failure -> unavailable; mixed ok/stale/unavailable -> aggregate partial; not_applicable omitted from aggregate; 5 s per-account timeout aborts and clears in-flight; non-cooperative source timeout releases in-flight and allows a fresh refresh; same fingerprint+runtime coalesces while pending newest snapshot replaces queued and different runtime does not; per-account runtime bind isolation preserves account order/names |
| `DashboardContractExportTests` | `Ghcp.CodecTests` | 8 | exact 10-file checked-in set; deterministic formatted export; envelope/error schemas; overview/requests schemas including ghcp-only path; models/behavior schemas; accounts/auth/refresh/routing schemas; catalog covers every monitor/account/refresh response root; check mode fails on drift and never invokes ui/pnpm |
| `DashboardContractThresholdsTests` | `Ghcp.CodecTests` | 1 | committed count thresholds equal parsed oracle (6 rows) |
| `DashboardContractMutationPlanTests` | `Ghcp.CodecTests` | 1 | every planned mutation id unique, `caught`, red+green logs exist (early return only while plan file absent) |
| `DashboardContractProvenanceTests` | `Ghcp.CodecTests` | 1 | fixture roots + schema snapshots claimed exactly once with matching sha256; probe manifests list goal+evidence, pinned commit/clean, parser mdast/GFM inputs; then the 0016c smoke name `pass` in smoke artifact (early return only while smoke artifact absent after every other assertion) |
| `DashboardRefreshRouteTests` | `Ghcp.HostTests` | 4 | POST refresh 200 per-account statuses/envelope over two-account mock; refresh 409 when registry detached or routing disabled; concurrent HTTP refresh coalesces and hung source times out to stale/partial; dashboard refresh excluded from activity/log, base headers/redaction, bodyless without Content-Type allowed, JSON Content-Type accepted and non-JSON present 403 |

4. **Behavior checks behind the counts.**
   - Refresh tests use `FakeTimeProvider` and scripted fake identity/model/quota delegates (`TaskCompletionSource`
     gates; no sleeps) asserting exact status matrix, aggregate filter, coalescing/pending-newest behavior,
     timeout abort and cleanup, runtime bind per account, account order and no unhandled rejection; Host tests use
     `RoutedHostApp` + loopback mock with a real attached registry from 0016a/b and capture writers/activity.
   - Export tests run the exporter/writer in-process: exact file set, byte determinism, formatting and required
     contract properties (envelope `schemaVersion` const 1, error type `invalid_request_error`, refresh statuses,
     `not_applicable`, session states, ghcp-only `path`); `Check` on a temp mutated copy returns the drift path;
     no `ui/`/pnpm invocation (directory absence + source scan).
   - No request-path hot path changes; no bench compare required (0016a owns the S1 compare); no new package.
5. **Test quality (binding).** One mutation id per right-hand-column entry, **2 in total**, both `caught`; each
   mutates one physical line under `src/` or `tools/`, restored before green, proof tests fully qualified.

   | Area | Proof tests (inputs) | Mutation each must catch |
   |---|---|---|
   | Refresh runtime binding | `Ghcp.CodecTests.DashboardMetadataRefreshTests.PerAccountRefreshBindsRuntime` | **r01** `src/Ghcp/Features/DashboardRefresh/DashboardMetadataRefresher.cs:118` — run per-account sources outside the account runtime bind |
   | Contract schema drift | `Ghcp.CodecTests.DashboardContractExportTests.CheckModeFailsOnDrift` | **x01** `src/Ghcp/Features/DashboardContract/DashboardContractSchemaWriter.cs:82` — `Check` reports no drift for differing schema bytes |

   **How the table is judged.** `probes/parse-mutation-plan.ts` parses this table and the evidence mutation table
   with mdast + GFM into `probes/mutation-plan.json` as `[{area, entry, id, result}]`, deriving `result` (`caught`
   only for a `red` evidence row with both logs); `DashboardContractMutationPlanTests` asserts ids unique, every
   result `caught`, both logs exist, early return only while the plan file is absent. Mutate production code only.
6. **Evidence (0002c/0002e layout).** `docs/evidence/0016c-dashboard-refresh-contract.md` plus its directory
   `docs/evidence/0016c-dashboard-refresh-contract/`; `evidence-guard` passes. No other goal's evidence edited.
   - Mutations `r01`, `x01`: `<id>.json` (`{schema:2, commit, command, mutation:{path,line,old,new},
     restored:{path,line}}`) and `<id>.{red,green}.trx`; evidence table `| Id | Mutation | Test | Red log | Green
     log | Result |` under `## Mutation proofs`, every row `red`.
   - Judging artifacts: `gate.json`, `smoke.json` with the 0016c check, `count-thresholds.json` + oracle,
     filtered counts under `artifacts/counts/0016c/<project>/<rid>/`, base-red outputs under
     `artifacts/0016c/base/` (TRX exit 8, `smoke.json`, `ui-contract-drift.json`), `mutations/`, `probes/` with
     manifests, and `contract/dashboard/*.schema.json`.
   - **Merge.** Squash title `feat: Goal 0016c Dashboard metadata refresh and contract export (#N)`; `Done` becomes
     first word of `Status:` and the `docs/design.md` cell; `0016c-dashboard-refresh-contract` appended to
     `.harness/evidence-frozen.txt`.
7. **Constraints that must hold.** No pnpm/Node/`ui/`; no M365 types/routes (0019c); no new NuGet package (BCL
   `JsonSchemaExporter`); no new config key/CLI flag/guard; no `OperatingSystem.Is*` outside `Platform/`; files
   <=1,000 lines and no file crosses the 800-line ratchet; tests never leave loopback; frozen 0016a/0016b evidence
   and earlier goal evidence untouched (0016c appends its own stem at merge). Stop and report before code if the
   pinned reference checkout is not clean at `ee0b3d56`, the 0016a/0016b contract types/quota cache differ, or a
   named behavior cannot be tested without leaving loopback.
8. **Size.** Honest estimate **4.5 h** (<= 12 h, no waiver; band 4.0-5.5 h). Components:

   | Work | Hours |
   |---|---|
   | A. `DashboardRefresh` slice, POST refresh route, `DashboardMetadataRefresher`, identity/model delegates, coalescing/timeout/statuses + 10 Codec + 4 Host cases | 1.75 |
   | B. `DashboardContract` exporter/writer/catalog + `tools/Ghcp.ContractExport` + `UiContract.fs`/`ui-contract`/`ui-contract.drift` + 10 schema snapshots + 8 Codec cases | 1.75 |
   | C. Probes/fixtures/manifests, 3 evidence tests, 2 mutation logs, 1 smoke check, `ci.yml` capture step, timeout/list pins, design docs, gate/AOT | 1.0 |
   | **Total** | **4.5** |

## Design-doc edits the implementation PR makes (same PR)

- **`docs/design.md`**: goal-table row for 0016c becomes `Done` (first word) at merge.
- **`docs/design/security.md`**: note refresh is a bodyless guarded mutation, redacts tokens/raw errors, and
  contract schema snapshots contain no runtime secrets.
- **`docs/design/slice-map.md` + `.harness/slice-dependencies.txt`**: materialize `DashboardRefresh` and
  `DashboardContract` with section E rows (the 0016a/0016b rows are theirs).
- **`docs/design/harness-and-ci.md`**: `ui-contract [--check] [--dir <path>]` row, guards-group inclusion,
  `ui-contract.drift` self-test, 0016c capture step and `SmokeDashboardRefresh.fs`.
- **`docs/design/aot-and-dependencies.md`**: add `tools/Ghcp.ContractExport` row (unshipped net11 tool, BCL
  `JsonSchemaExporter`, no new package, lockfile committed).

## Slice dependencies (0016c; add to `.harness/slice-dependencies.txt` and `slice-map.md`)

- `DashboardRefresh -> AccountRegistry` (`AccountSnapshot`/`AccountSnapshotEntry`, runtime binding)
- `DashboardRefresh -> DashboardOverview` (`DashboardQuotaCache`/health projection)
- `DashboardRefresh -> ModelCatalog` (model reload delegate/status; runtime catalog)
- `DashboardRefresh -> DashboardAccessGuard` (response/error/base-header helpers)
- `DashboardContract -> DashboardOverview`
- `DashboardContract -> DashboardRequests`
- `DashboardContract -> DashboardModels`
- `DashboardContract -> DashboardBehavior`
- `DashboardContract -> DashboardAccounts`
- `DashboardContract -> DashboardRefresh`
- `DashboardContract -> DashboardAccessGuard` (error/base helper types)
- No `DashboardRefresh -> AccountRouting` row (runtime objects arrived through `AccountRegistry` snapshot types;
  `Any -> AccountRouting` covers runtime access); Hosting injects the identity/model reload delegates so no
  `DashboardRefresh -> GitHubDeviceFlow`/`CopilotTokenExchange` edge; no `DashboardRefresh -> RequestActivity`
  (dashboard excluded); no mutual edges.

## Section H pins (every existing test/file this implementation edits, and why)

1. **Frozen evidence/goals untouched:** no edits to 0013a/0013b/0016a/0016b goal files, evidence trees, mutation
   logs, count thresholds, or 0009/0010a/0012 fixtures/evidence.
2. **`src/Ghcp/Hosting/GhcpApplication.cs`**: register `DashboardRefreshHandler`, `DashboardMetadataRefresher`,
   identity-refresh delegate (using `GitHubDeviceFlowClient.GetUserAsync` and runtime GitHub token/API base) and
   model-reload delegate (using runtime `ModelCatalog`); keep 0016a/0016b middleware/order/startup behavior; no
   `StartCommand` change.
3. **`src/Ghcp/Hosting/GhcpEndpointMap.cs`**: map `POST /dashboard/api/refresh` through `DashboardRefreshEndpoint`;
   no M365/UI routes.
4. **`src/Ghcp/Features/AccountRouting/AccountRuntime.cs`**: no shape change in 0016c (identity fields exist from
   0016a); only assign `GitHubLogin`/`GitHubValidatedAt` through the identity delegate under runtime bind.
5. **`tests/Ghcp.CodecTests/CodecTestTimeoutPolicyTests.cs:19-46`**: add `DashboardMetadataRefreshTests`,
   `DashboardContractExportTests`, `DashboardContractThresholdsTests`, `DashboardContractMutationPlanTests`,
   `DashboardContractProvenanceTests`.
6. **`tests/Ghcp.HostTests/HostTestTimeoutPolicyTests.cs:19-47`**: add `DashboardRefreshRouteTests` (finite
   timeout; fake time injected explicitly).
7. **`tests/Ghcp.HostTests/HostFixture.cs` / `RoutedHostApp.cs`**: add optional identity/model refresh delegates and
   capture-writer hooks for refresh tests (defaults keep existing callers unchanged); `RoutedHostApp` keeps the
   real 0016a/b attached registry for refresh/account rows, `HostFixture` stays detached for legacy rows; no table
   fallback.
8. **`.harness/Ghcp.Harness.fsproj` + `.harness/All.fsx` + `.harness/Smoke.fs:685-691`**: add
   `SmokeDashboardRefresh.fs` after `SmokeDashboardAccounts.fs` with one call; add `UiContract.fs`; register
   `ui-contract` in `.harness/Cli.fs`, `ui-contract.drift` in `.harness/SelfTest.fs`, guards-group inclusion in
   `.harness/Gate.fs`; existing smoke/self-test cases unchanged (`docs/evidence/0007a.../smoke-expected.json`
   untouched).
9. **`.github/workflows/ci.yml`**: add the 0016c capture step immediately after the 0016b step; guards job already
   runs `gate --group guards` which now runs `ui-contract --check`/`ui-contract.drift`; no pin/matrix/telemetry
   change.
10. **`Ghcp.slnx:3`**: add `tools/Ghcp.ContractExport/Ghcp.ContractExport.csproj`; commit its
    `packages.lock.json` regenerated with `dotnet restore --force-evaluate`; no new package in
    `Directory.Packages.props`; no PublishAot/RID declarations (not a shipped executable).
11. **`.harness/NamingGuard.fs`**: no edit if fixture roots are `Fixtures/DashboardRefresh` and
    `Fixtures/DashboardContract` (mirror new slices); new tool follows naming rules.
12. **`docs/design/*` and `docs/design.md`**: edits listed above; activation PR already sets split rows/tags.

## Change log

- **Activation r2 (2026-12-27, contract lane).** Clarified accessor ownership (0016a) vs account API routes
  (0016b); corrected consumer mapping (0017 consumes monitor 0016a + refresh/schema 0016c; 0018 consumes account API
  0016b + monitor/refresh 0016a/0016c); unified refresh Content-Type rule (may be omitted, present non-JSON 403,
  JSON accepted) in starting point, scope and Host row; `RoutedHostApp` only attaches the real registry (HostFixture
  stays detached); refreshed split totals (0016a 151, 0016b 80, 0016c 25; series 256; hours 11.75 + 10.75 + 4.5 =
  27.0).
- **Activation r1 (2026-12-27, contract lane).** Created 0016c from former 0016b's contract-export scope plus
  `POST /dashboard/api/refresh`/`DashboardMetadataRefresher` moved out of 0016a after the r1 review re-cost; Ready,
  ~4.5 h, 21 Codec + 4 Host cases, 2 mutations (`r01`, `x01`), 1 smoke check, `ui-contract.drift` self-test and
  the 0016c capture step. Prerequisite: 0016a, 0016b.
- **Review fix (2026-12-28).** Raced refresh sources against the timeout token without awaiting a
  non-cooperative source, guarded timer cancellation against disposed sources, forwarded the timeout
  token to the quota cache, made Host coalescing deterministic with a handler barrier, and added the
  non-cooperative source timeout regression (0016c now 22 Codec + 4 Host = 26; series 257).
