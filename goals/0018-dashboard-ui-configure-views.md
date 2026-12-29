# 0018 - Dashboard UI: Accounts, Models, Behavior

Status: Done (2026-12-29, contract lane r1 + implementation in one PR under the owner policy of 2026-12-28/29;
~11.5 h, band 11-12 h, <= 12 h, no D19 waiver)

Activation: full contract body below; the provisional stub is replaced in the same PR that implements it (owner
policy 2026-12-28/29: new goals carry contract + implementation in one PR with one Opus 5.5 review). Every anchor,
count and command is re-pinned on the implementation base `origin/main` `b3eb8a9e` (2026-12-29).

Prerequisite: **0017b merged** (`Dashboard Requests view and browser end-to-end proof`), which requires 0017a,
0016a, 0016b, 0016c. Verified on `b3eb8a9e`: the dashboard shell, Overview, Requests, `ui-e2e`, the generated
contract client and the account/model/behavior APIs are all present. M365 panel is 0020 and stays out of scope.

Design: [design.md](../docs/design.md) (D7 dashboard, D19 goal sizing), [dashboard-ui.md](../docs/design/dashboard-ui.md)
(shell/router/poller/component contract and the view-ownership table), [harness-and-ci](../docs/design/harness-and-ci.md)
(`ui`, `ui-e2e`), [security](../docs/design/security.md) (loopback dashboard, CSP), [slice-map](../docs/design/slice-map.md),
[parity-matrix](../docs/design/parity-matrix.md) rows `Accounts view`, `Models view`, `Behavior view`.

Parity rows: Accounts view (GitHub device auth, default switch, remove non-default, list/status), Models view
(catalog, routing decisions, prices, target picker, copy endpoint), Behavior view (config, strategy order, effect
counters), plus the shell/router/poller extensions that install them (`1`-`5` shortcuts, entry refresh, faults) and the
browser proof of each view in both themes.

Pinned reference: ghc-proxy `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` (short `ee0b3d56`, clean checkout at
`Q:/.tools/temp/ghc-proxy-ee0b3d56`, verified 2026-12-29). Behavioural reference only; the product strings and storage
keys are `ghcp`.

## Why

After 0017b the dashboard can show Overview and Requests but cannot configure anything: no account can be added
through the UI, the default target cannot be switched, a stale account cannot be removed, a target's model catalog
cannot be inspected or copied, and the process's routing/parameter configuration and effect counters are invisible.
ghc-proxy exposes those three configure views; this goal reaches parity over the generated client and only the
0016b/0016c endpoints, and proves each view in a real browser in both themes.

## Starting point (verified on `b3eb8a9e`; rebased onto `5219f215` before merge, 2026-12-29)

All anchors are base-relative; line numbers can shift with merges. No symbol in this goal's UI scope exists on
`b3eb8a9e`.

- **Shell/router/poller scope.** `Darwin`-independent UI shell from 0017a/0017b: `ui/src/App.svelte:17` maps exactly
  `{ overview: Overview, requests: Requests }`; `ui/src/lib/router.svelte.ts:4` has
  `VIEWS = ['overview', 'requests']` with param rules for `section`, `id`, `state`, `q`;
  `ui/src/lib/store.svelte.ts:4` has `DataScope = 'overview' | 'accounts' | 'requests'`;
  `ui/src/lib/poller.svelte.ts:13` loads those three scopes initially, `:15` Live-polls `requests` on its view and
  Overview always; `ui/src/lib/shortcuts.ts:48` maps only `1`/`2` to views; `ui/src/shell/Rail.svelte` renders
  `VIEWS` with numeric key hints. `ui/src/lib/api.ts:39-40` has `requests()` and a body-less `refreshMetadata()` only;
  there is no `models`, `behavior`, account-mutation or session call.
- **Contract client.** `ui/src/lib/contract.generated.ts` (0016c `ui-contract`) already contains
  `DashboardAccountAuthenticationResponse:3`, `DashboardRoutingSummaryResponse:20`, `DashboardAccountsResponse:27`,
  `BehaviorResponse:82`, `DashboardModelsResponse:166` and the derived `DashboardQuota*`/`ObservedRequest` aliases.
  No generated change is required by this goal.
- **Server surface (0016a/0016b).** `DashboardModelsEndpoint.Map` serves `GET /dashboard/api/models?target=<name>`
  (404 `Unknown target "<name>".`, `DashboardModelsHandler.Build`), `DashboardBehaviorEndpoint` serves
  `GET /dashboard/api/behavior`, and `DashboardAccountsEndpoint` serves `GET/POST /dashboard/api/accounts`,
  `GET /dashboard/api/account-auth/{id}`, `POST /dashboard/api/accounts/default`,
  `POST /dashboard/api/accounts/bootstrap` and `DELETE /dashboard/api/accounts/{accountName}` over
  `AccountRegistry`/`AccountAuthenticationOrchestrator` with `AccountManagementException` statuses. No backend change
  is needed or allowed by this goal.
- **Fixtures.** `ui/src/test/fixtures.ts` (0017a/b) has `overview`, `account`, `accountsRouting`, `accountsLegacy`,
  `authenticationSession`, `refreshResult`, `request`, `requests`, `dashboardRoutes` and `clearFaults`; there is no
  model catalog or behavior fixture.
- **Browser harness.** `build.fsx ui-e2e` (`.harness/UiE2e.fs:16-19`) pins exactly three Playwright cases
  (`theme-persisted-no-flash`, `overview-live-counts`, `requests-filters-detail`) and four screenshots;
  `ui/e2e/dashboard.spec.ts:67,111,141` implements them; `ui/playwright.config.ts` runs the `dark` and `light`
  Chromium projects. The harness publishes ghcp + mock, starts ghcp with the mock-token arguments
  (`SmokeSupport.mockStartArgs`), so account management is **unavailable** (409) in the browser run today.
- **Evidence tooling.** `docs/evidence/0017b-dashboard-ui-requests-e2e/` has the probe/`count-thresholds.json`/
  `ui-counts.json`/`scope-coverage.json` shape this goal copies; `.harness/EvidenceMechanical.fs` requires a
  mechanical Done-when heading, a base-red/must-fail heading, `probes/parse-mutation-plan.ts` and
  `count-thresholds.json` coverage for every cited TRX class when mutation logs are uncommitted.
- **Parity rows tagged for this goal:** `parity-matrix.md:187-189` (`Accounts/Models/Behavior view`) and
  `dashboard-ui-e2e-harness`:288 (`3 logical cases, 4 screenshots` — this goal grows both).

## Reference map (pinned `ee0b3d56`)

- `ui/src/views/Accounts.svelte` (33 lines) — `ViewHeader` summary `Base hostname <host>` only in routing mode;
  `Targets` + routing `AddAccount` or legacy `Bootstrap`; M365 panel slot is out of scope (0020).
- `ui/src/views/accounts/Targets.svelte` — table Target/Identity/Health/Quota/Actions; `#target-<name>` focus target,
  `default` outline tag, hostname line, Details disclosure; identity = GitHub login or M365 identity + tenant;
  health tags; premium meter + chat/completions pools + reset date; `Set default` for non-default rows; `Remove`
  with `ReasonButton` reason (`only target`, `choose another default`); details row shows client/OpenAI base URLs
  with copy blocks and an open-dashboard link for loopback hosts; failure status line `#accounts-status`.
- `ui/src/views/accounts/AddAccount.svelte` — `#account-add-form`, Name mirrors `<name>.localhost` into Hostname
  until edited, optional GHE tenant, `Authenticate with GitHub`, `#account-add-status`, device card below.
- `ui/src/views/accounts/DeviceCode.svelte` — `#account-auth` section, user code + copy, https-only verification
  link, `pending` tag, expiry countdown from the shared clock, no device code, no secrets.
- `ui/src/views/accounts/Bootstrap.svelte` — legacy-only "Enable named accounts" form prefilled with the default
  account hostname without overwriting a user edit; `#account-bootstrap-hostname`, `#account-bootstrap-status`.
- `ui/src/lib/account-actions.svelte.ts` — `setDefault` (POST, reload accounts, status `Default account is now X.`),
  `removeTarget` (confirm dialog, DELETE, redirect when the removed hostname serves the page else reload every view,
  status `Removed X.`), `bootstrapRouting` (POST then reopen the base hostname), `clientBaseUrl`, `focusTargets`.
- `ui/src/lib/device-auth.svelte.ts` — module-level `addForm`/session lock, `startDeviceAuth` posts the body exactly,
  `poll` every second until `succeeded`/`failed`, on success reload accounts + focus the new target, on failure raise
  the `accounts` fault; `claimCardFocus`, `safeVerificationUri`, `resetAddForm`.
- `ui/src/views/Models.svelte` (370 lines) — header count/loaded/stale; target `<select>` when more than one target;
  filter (`q`), vendor grouping (`group=0` off), name order (`sort=desc`), all in the URL; selection pruned to the
  server ids and cleared on target switch; `Copy endpoint`, `Copy ID`, `Copy selected (n)` TSV whose first line is
  `Endpoint: <origin>/v1` where the origin is the loaded catalog's target; table columns Model/Messages
  route/Upstream endpoints/Limits/Price/Capabilities/Proxy compatibility; empty/no-match/loading states.
- `ui/src/lib/format.ts` reference helpers `modelPriceGroups`, `modelCapabilities`, `modelCompatibilityLines`,
  `modelsTsv` (ghcp keeps its own `ui/src/lib/model-format.ts` so the shared `format.ts` stays request-oriented).
- `ui/src/views/Behavior.svelte` (231 lines) + `views/behavior/rows.ts` — two kv panels (`Model routing`,
  `Parameters and context`) with per-panel `Raw JSON` toggle, group subheads `Strategies`/`Native Responses`;
  `Effects since startup` table (category/effect/count/since open) sorted by count with a relative meter, hide-zero
  toggle, `N of M active`; `sinceOpen` delta from the first load after page open or restart.
- `ui/src/lib/store.svelte.ts` reference state: `accountBusy`, `deviceAuth`, `effectsBaseline`,
  `selection.models/modelsTarget`, `ui.behaviorRaw/hideZeroEffects`; the `poller` reference loads all five data
  scopes at startup, Live-polls the active `requests`/`behavior`/`accounts` scope and never polls models.

## Scope

### A. Accounts view (UI only; 0016b endpoints)

`ui/src/views/Accounts.svelte`, `ui/src/views/accounts/{Targets,AddAccount,DeviceCode,Bootstrap}.svelte` and
`ui/src/lib/{account-actions,device-auth,redirect}.svelte.ts`/`.ts`, behaviourally ported with `ghcp` strings and the
0017a primitives (`Panel`, `ViewHeader`, `Tag`, `Meter`, `Kv`, `CodeBlock`, `EmptyState`, `Nil`, `Skeleton`,
`StatusText`, `ReasonButton`, `Icon`, `ConfirmDialog`). Routes reached: `POST /dashboard/api/accounts` (202 session),
`GET /dashboard/api/account-auth/{id}`, `POST /dashboard/api/accounts/default`, `DELETE /dashboard/api/accounts/{name}`,
`POST /dashboard/api/accounts/bootstrap`; list comes from the existing `accounts` scope. 409 means account management
is unavailable (empty state, no forms); legacy mode (409 avoided, `routingEnabled:false`) shows Bootstrap instead of
AddAccount. Removal is only offered when the server rule allows it (not the only target, not the default); the
confirmation dialog names the account, and a successful removal reloads every scope (or leaves for the base
hostname when the removed hostname served the page). The device card never renders a token; the verification link
must be `https:`.

### B. Models view

`ui/src/views/Models.svelte` + `ui/src/lib/model-format.ts`, reading `GET /dashboard/api/models[?target=]` through the
generated `DashboardModelsResponse`. Local `DashboardModel` alias from the generated root (no hand-written wire
types). URL params `target` (non-empty), `q` (non-empty), `group` (`0`|`1`, `1` is the default and omitted), `sort`
(`asc`|`desc`, `asc` omitted). Target picker clears the selection, sets `target`, and re-enters the `models` scope;
the view is never Live-polled. Prices render the default and long-context tiers, limits/ capabilities/compatibility
come from the wire fields, and the copy endpoint uses the loaded catalog's target host, not the picker.

### C. Behavior view

`ui/src/views/Behavior.svelte` + `ui/src/views/behavior/rows.ts`, reading `GET /dashboard/api/behavior` through the
generated `BehaviorResponse`. Structured kv values with per-panel `Raw JSON` toggles, group subheads, strategy
chains, muted off-state words; effects table sorted by count with relative meters, `Hide zero`, `N of M active`, and
the `Since open` delta captured at the first behavior load after page open or a detected restart
(`app.effectsBaseline`). Stale tag when a fault exists and a snapshot was loaded; the fault strip retries the
`behavior` scope.

### D. Shell, router, poller, API and store (extend 0017a/0017b files)

- `ui/src/lib/api.ts`: add `models(target?)`, `behavior()` and the JSON-body mutations `addAccount`, `accountAuth`,
  `setDefault`, `removeAccount`, `bootstrap`; body-less `refreshMetadata` keeps no content type; all use
  `cache:'no-store'` and the error envelope.
- `ui/src/lib/store.svelte.ts`: `DataScope` gains `models`/`behavior`; last-known payloads and `loadedAt` entries;
  `accountBusy`, `busy.bootstrap`, `deviceAuth`, `effectsBaseline`, `selection.models/modelsTarget`,
  `ui.targetsOpen`, `ui.behaviorRaw`, `ui.hideZeroEffects`, `timers.deviceAuth`.
- `ui/src/lib/router.svelte.ts`: `VIEWS`/`VIEW_LABEL` gain `accounts`, `models`, `behavior` after `requests`; Models
  param rules above; per-view titles `<View> · ghcp`; unknown views still replaced without history.
- `ui/src/lib/poller.svelte.ts`: loaders for `models` (with `?target=`) and `behavior` (capturing the effects
  baseline on first load and after a restart); the initial load covers all five data scopes; Live polls Overview plus
  the active `accounts`/`behavior`/`requests` scope (models stays request-driven); view entry refreshes only the
  entered scope; faults/retry per scope.
- `ui/src/lib/shortcuts.ts`: `3`/`4`/`5` navigate Accounts/Models/Behavior; `/` stays Requests-only; `1`/`2`/`l`/`?`
  unchanged.
- `ui/src/App.svelte` view map, `Icon.svelte` icon names + `index.html` symbols, no new third-party dependency.

### E. Tests and browser proof

- Six new Vitest suites (46 cases) below; existing suites updated where they pinned the two-view rail/shortcut set
  (new expectations, not weakened).
- `ui/e2e/dashboard.spec.ts`: three new logical cases, each run by both theme projects:
  `accounts-add-default-remove` (device auth completes, default switches, non-default removed),
  `models-target-picker` (catalog rows, picker per target, selection enables copy), `behavior-effect-counters`
  (counter increases after scripted traffic). Three fixed assertion labels are the mutation red signatures:
  `device auth completes`, `default switches`, `non-default removed`, `model picker per target`,
  `behavior counters increase`.
- `.harness/UiE2e.fs`: six cases, ten screenshots; the harness seeds a routed home (`ghcp auth --account work`,
  `ghcp auth --account personal` against the mock with `--device-interval 1`, then `config.json` `accountRouting`
  with `work.localhost`/`personal.localhost`) and starts ghcp with `--github-base-url`/`--github-api-base-url`
  pointing at the mock, so the browser exercises the real account API without a process-wide token. No artifact
  download, same publish-then-run guarantees as 0017b.
- `ui/src/test/fixtures.ts`: `model()`/`models()`/`behavior()` builders and models/behavior routes in
  `dashboardRoutes`; no `any`; no prompts/bodies.

### F. Evidence and contract

`docs/evidence/0018-dashboard-ui-configure-views.md` + directory with `count-thresholds.json`, `ui-counts.json`,
`scope-coverage.json`, `fixtures.manifest.json`, `probes.manifest.json` and `probes/{oracle-run,parse-configure-tables,
parse-mutation-plan,check-generators}.ts`, `probes/{count-thresholds,ui-counts}.oracle.json`,
`probes/mutation-plan.json`, `probes/generators.check.json`, `base-red.json`; fixtures
`tests/Ghcp.CodecTests/Fixtures/DashboardConfigure/{e2e-cases,mutation-proofs}.json`. Generated mutation descriptors
and red/green logs are **not** committed (owner policy 2026-12-28/29); CI produces the artifacts.

## Test cases and counts

### Codec (`tests/Ghcp.CodecTests/`, `[Timeout(10_000)]`; Host new cases: 0)

| Class | Cases | Pins |
|---|---:|---|
| `DashboardConfigureThresholdsTests` | 1 | `count-thresholds.json` (4 rows) and `ui-counts.json` (7 rows, 52 cases) equal the probe oracles entry-for-entry; the browser row equals the harness case count |
| `DashboardConfigureMutationPlanTests` | 1 | `u01`..`u05` are unique `ui/` coordinates, each cites the plan test, the harness proof and a distinct pinned label; `not run` logs; optional local JSON logs validated when present |
| `DashboardConfigureProvenanceTests` | 2 | fixture/probe manifests claim every file with SHA-256; the case/theme/screenshot fixture agrees with the Codec constants, the generated contract roots and any published `ui-e2e` report |
| `DashboardConfigureMatrixCoverageTests` | 1 | `scope-coverage.json` maps every 0018 scope to existing Codec classes, Vitest suites, mutation ids and screenshots, and the goal's scope table names the same surfaces |

Codec total: **5 cases**; Host total: **0**. `CodecTestTimeoutPolicyTests` adds the four new classes.

### Vitest (`ui/`, thresholds are minimums; **6 suites / 46 cases** new, 272 cases / 26 suites total)

| Suite | Cases | Composition |
|---|---:|---|
| `ui/src/views/accounts-view.test.ts` | 7 | list/identity/health/quota/base hostname, 409 unavailable, legacy bootstrap POST, device-auth add flow (mirrored hostname, code card, success reload), default switch re-tags rows, default/last removal reason + confirm removal, details URLs |
| `ui/src/views/models-view.test.ts` | 12 | catalog/count/target/load time, target picker per target (`?target=`, selection cleared), filter + `q` + clear, Escape clear/blur, group/sort params and defaults dropped, prices/limits/capabilities/compatibility, selection + copy endpoint/ID/selected, select-all, other-target endpoint origin, empty catalog + refresh, fault retry, no-match state |
| `ui/src/views/behavior-view.test.ts` | 8 | routing kv/fallbacks/strategy chains, parameters/context/tools, effects sort + since-open delta, hide zero, raw JSON both panels, stale tag, fault retry, loading skeleton |
| `ui/src/lib/accounts-mutations.test.ts` | 7 | setDefault POST body/content type + reload + status, failure fault/status, confirm removal + reload all, declined removal sends nothing, self-hostname removal redirects to base, bootstrap POST + redirect, focus targets |
| `ui/src/lib/device-auth.test.ts` | 5 | exact body + pending/succeeded polls + reload + reset, failed session locks off without reload, poll error fault + stop, stop during start cancels the chain, focus claim/`https:`-only links |
| `ui/src/lib/models-router.test.ts` | 7 | Models params parsed/dropped, canonical hashes, `VIEWS` order, per-view titles, param merge/removal without history, deep-link configure scope load, untouched configure scope |

### Browser cases (`ui/e2e/dashboard.spec.ts`, 6 logical cases x 2 themes)

| Case | Themes | Pins |
|---|---|---|
| `theme-persisted-no-flash` | dark, light | unchanged 0017b proof |
| `overview-live-counts` | dark, light | unchanged 0017b proof, now on a routed process |
| `requests-filters-detail` | dark, light | unchanged 0017b proof, now on a routed process |
| `accounts-add-default-remove` | dark, light | seeded `work`/`personal`; theme-specific account added through the device card (`device auth completes`), made default (`default switches`), a non-default account removed (`non-default removed`) with the confirm dialog |
| `models-target-picker` | dark, light | catalog rows, per-target picker (`model picker per target`), selection enables `Copy selected` |
| `behavior-effect-counters` | dark, light | `strategy.chat_completions` visible, scripted traffic then reload raises the count (`behavior counters increase`) |

Screenshots (1280x900, informational, no pixel assertions): `overview-{dark,light}`, `requests-{dark,light}`,
`accounts-{dark,light}`, `models-{dark,light}`, `behavior-{dark,light}` at 1280x900.

### Evidence, probes and mutations (0018)

- `count-thresholds.json` (4 Codec classes), `ui-counts.json` (6 Vitest suites + `ui/e2e/dashboard.spec.ts` 6),
  `probes/parse-configure-tables.ts` (Bun TS with mdast + GFM; no regex scraping of Markdown) writes both oracle
  files and `base-red.json`; `probes/parse-mutation-plan.ts` writes `mutation-plan.json`;
  `probes/check-generators.ts` validates the manifests, coverage matrix and fixture/case agreement and writes
  `generators.check.json`. Manifests pin every file with SHA-256 and the reference commit.
- Mutations (one per run, restored before the next; red command
  `GHCP_UI_E2E_BUILD_ONLY=1 dotnet fsi build.fsx -- ui-e2e --json <evidence>/mutations/<id>.red.json`, green the same
  with `.green.json`; generated logs stay local/CI only):

| Id | Mutation | Harness proof |
|---|---|---|
| `u01` | `ui/src/lib/device-auth.svelte.ts:60` — the poll timer never schedules, so the session card never advances | `device auth completes` |
| `u02` | `ui/src/lib/account-actions.svelte.ts:35` — the default POST is skipped and the status still claims success | `default switches` |
| `u03` | `ui/src/lib/account-actions.svelte.ts:67` — the DELETE is skipped and the view reloads unchanged rows | `non-default removed` |
| `u04` | `ui/src/views/Models.svelte:99` — the target picker keeps the previous catalog and URL | `model picker per target` |
| `u05` | `ui/src/views/Behavior.svelte:118` — the count cell renders zero regardless of the snapshot | `behavior counters increase` |

Each mutation also breaks the Vitest suite pinning the same behaviour (device poll, default mutation, remove
mutation, picker, counters), so a red proof sets `GHCP_UI_E2E_BUILD_ONLY=1`: `ui` still runs the frozen install, the
policy self-test, Vite, the built-output policy, the budgets and the `artifacts/ui` write, and skips only the
Vitest/svelte-check gate the mutation deliberately fails. Green runs, CI and normal local runs never set it.

## Base-red and Done-when commands

Base-red (on `b3eb8a9e`, before the UI/Codec/Vitest changes of this PR):

| Command | Exit | Observed |
|---|---:|---|
| `dotnet fsi build.fsx -- test --filter "/*/*/DashboardConfigure*/*"` | 1 | `0 cases matched filter '/*/*/DashboardConfigure*/*'` (`FilterOutcome.fs:15-17`) |
| `cd ui && node node_modules/vitest/vitest.mjs run src/views/accounts-view.test.ts src/views/models-view.test.ts src/views/behavior-view.test.ts src/lib/accounts-mutations.test.ts src/lib/device-auth.test.ts src/lib/models-router.test.ts` | 1 | `No test files found, exiting with code 1` (the suites are added by this goal) |
| `ui/e2e/dashboard.spec.ts` grep for the three configure cases | — | absent; `.harness/UiE2e.fs:16` pins three cases and four screenshots |

The base tree keeps the 0017a/0017b `ui`/`ui-e2e` files, shell views, contract client and smoke checks green.

## Verification and mechanical Done-when

Done when (implementation PR, after the last edit):

1. `dotnet fsi build.fsx -- ui --check` is green: 26 Vitest suites (>= 272 cases, 46 new), svelte-check 0 warnings,
   gzip budgets under the 0017a limits (`ui` reports the js/css gzip totals; no budget bump), `artifacts/ui` still
   13 files; `dotnet fsi build.fsx -- ui && dotnet fsi build.fsx -- ui-contract --check` green (no generated change).
2. `dotnet fsi build.fsx -- test` and `-- test --aot` are green with the five new Codec cases; the targeted run
   `dotnet fsi build.fsx -- test --filter "/*/*/DashboardConfigure*/*"` passes 5 cases; existing 0017a/0017b suites
   unchanged except the two-view rail/shortcut expectations updated for five views.
3. `dotnet fsi build.fsx -- evidence-guard --json` findings are `[]`; `dotnet fsi build.fsx -- guard` groups green
   locally, and the filtered count capture maps `0018-dashboard-ui-configure-views` (see
   [harness-and-ci](../docs/design/harness-and-ci.md)).
4. `dotnet fsi build.fsx -- ui-e2e` from a clean tree reports 6/6 logical cases in both themes and 10 screenshots
   (CI is the authoritative browser run: it installs Chromium and uploads `artifacts/ui-e2e/`; the local harness
   still rebuilds `ui`, republishes ghcp + mock, seeds the routed home and must not reuse stale artifacts).
5. CI `guards`, `ui`, `ui-e2e`, `tier1` win-x64/linux-x64, `egress-deny` and `tier2` are green (owner merge rule);
   `gate --group all` green; no merge by the implementation agent.

Out of scope: M365 panel (0020); backend/C# product changes (0016b/0016c endpoints are consumed as shipped; any bug
found is fixed in its slice); M365 account identity rendering beyond the generic upstream tag; visual pixel-diff
regression testing; new runtime dependencies; mobile-native layouts beyond the existing responsive CSS.

## Base-red proof

Recorded on the implementation base `b3eb8a9e` (2026-12-29, this PR's first commit; no configure views, no
`DashboardConfigure` classes, no configure Vitest suites, three browser cases):

| Command | Exit | Observed |
|---|---:|---|
| `dotnet fsi build.fsx -- test --filter "/*/*/DashboardConfigure*/*"` | 1 | `0 cases matched filter '/*/*/DashboardConfigure*/*'` |
| `cd ui && node node_modules/vitest/vitest.mjs run src/views/accounts-view.test.ts src/views/models-view.test.ts src/views/behavior-view.test.ts src/lib/accounts-mutations.test.ts src/lib/device-auth.test.ts src/lib/models-router.test.ts` | 1 | `No test files found, exiting with code 1` |
| `grep -c "accounts-add-default-remove" ui/e2e/dashboard.spec.ts` | 1 | `0` occurrences |
| `dotnet fsi build.fsx -- evidence-guard --json` | 0 | `{"schema":1,"findings":[]}` before the evidence row exists (this goal adds the evidence document) |

## Must-fail checks

Five mechanical browser mutations (`u01`..`u05`), one per run, each restored before the next; the plain `ui-e2e`
command rebuilds `ui` and republishes ghcp, so the mutated source is compiled and embedded, and the cited case goes
red only in the mutated run. Generated descriptors and logs stay local (owner policy); the committed plan is
`probes/mutation-plan.json` + `Fixtures/DashboardConfigure/mutation-proofs.json` and each red run must carry the
pinned distinct Playwright assertion label above so the red signatures differ.

## Mutation proofs

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| `u01` | `ui/src/lib/device-auth.svelte.ts:60` — the poll timer never schedules | `Ghcp.CodecTests.DashboardConfigureMutationPlanTests.MutationsNameUiCoordinatesDistinctLabelsAndUncommittedProofs` | not run | not run | not run |
| `u02` | `ui/src/lib/account-actions.svelte.ts:35` — the default POST is skipped | `Ghcp.CodecTests.DashboardConfigureMutationPlanTests.MutationsNameUiCoordinatesDistinctLabelsAndUncommittedProofs` | not run | not run | not run |
| `u03` | `ui/src/lib/account-actions.svelte.ts:67` — the DELETE is skipped | `Ghcp.CodecTests.DashboardConfigureMutationPlanTests.MutationsNameUiCoordinatesDistinctLabelsAndUncommittedProofs` | not run | not run | not run |
| `u04` | `ui/src/views/Models.svelte:99` — the picker keeps the previous catalog and URL | `Ghcp.CodecTests.DashboardConfigureMutationPlanTests.MutationsNameUiCoordinatesDistinctLabelsAndUncommittedProofs` | not run | not run | not run |
| `u05` | `ui/src/views/Behavior.svelte:118` — the count cell renders zero | `Ghcp.CodecTests.DashboardConfigureMutationPlanTests.MutationsNameUiCoordinatesDistinctLabelsAndUncommittedProofs` | not run | not run | not run |

#### Scope coverage surfaces

| Surface | Slices/paths | Mutations | Test classes |
|---|---|---|---|
| Accounts view | `ui/src/views/Accounts.svelte`, `ui/src/views/accounts/*`, `ui/src/lib/{account-actions,device-auth,redirect}.svelte.ts`/`.ts` | `u01-u03` | `DashboardConfigureProvenanceTests`, `DashboardConfigureMutationPlanTests` |
| Models and Behavior views | `ui/src/views/{Models,Behavior}.svelte`, `ui/src/views/behavior/rows.ts`, `ui/src/lib/model-format.ts` | `u04-u05` | `DashboardConfigureProvenanceTests`, `DashboardConfigureMutationPlanTests` |
| Shell, router, poller, API | `ui/src/{App.svelte,lib/{api,store,router,poller,shortcuts}.svelte.ts}`, `ui/index.html`, `ui/src/components/Icon.svelte` | `u04` | `DashboardConfigureMatrixCoverageTests` |
| Browser and evidence | `ui/e2e/dashboard.spec.ts`, `.harness/UiE2e.fs`, `docs/evidence/0018-dashboard-ui-configure-views/**` | `u01-u05` | `DashboardConfigureThresholdsTests`, `DashboardConfigureProvenanceTests` |

## Size

**Honest size: ~11.5 h (band 11-12 h; <= 12 h, no D19 waiver).** Accounts view + device auth + mutations ~3.5 h;
Models view + formatting/copy ~2.0 h; Behavior view + rows/baseline ~1.5 h; shell/router/poller/API/store + tests
~1.5 h; six Vitest suites (46 cases) + fixture builders ~1.5 h; Playwright cases + routed-home harness ~1.0 h; Codec
evidence/probes/mutations + docs ~1.0 h.

| Area | Work | Estimate |
|---|---|---:|
| A | Accounts view, device auth, account mutations, redirect/focus helpers | 3.5 h |
| B | Models view, model formatting, picker, copy endpoint | 2.0 h |
| C | Behavior view, kv rows, effects baseline | 1.5 h |
| D | API/store/router/poller/shortcuts/App/Icon | 1.5 h |
| E | Vitest 46 cases + fixtures + three browser cases + routed seeding | 2.0 h |
| F | Codec cases, probes, evidence, contract/docs | 1.0 h |
| | **Total** | **~11.5 h (11-12 h)** |

## Section G - Design-doc edits the implementation PR makes (same PR)

- **`docs/design.md`**: goal-table row 0018 `Done` (first word), prerequisite/prerequisite row unchanged otherwise.
- **`docs/design/dashboard-ui.md`**: Accounts/Models/Behavior architecture (routes reached, URL params, selection and
  baseline rules, copy endpoint origin), the routed `ui-e2e` seeding contract, six cases/ten screenshots, view
  ownership moves to 0018.
- **`docs/design/harness-and-ci.md`**: canonical `ui-e2e` row now seeds a routed home through `ghcp auth` and runs
  six cases; `TrxCountsDerived` mapping for `0018-dashboard-ui-configure-views`; mutation path rule (`ui` allowed).
- **`docs/design/parity-matrix.md`**: unchanged. The three view rows already name a 0018 slice and the closure of
  this goal needs no new delta id; the file is hashed by the frozen 0011a/0011b/0011c probe manifests, so editing it
  would break their provenance tests. The six-case/ten-screenshot harness delta is recorded in
  `harness-and-ci.md`, `dashboard-ui.md` and `aot-and-dependencies.md` instead.
- **`docs/design/slice-map.md` / `.harness/slice-dependencies.txt`**: no new C# slice and no new edge; UI consumes the
  existing `DashboardModels`, `DashboardBehavior`, `DashboardAccounts` APIs.
- **`docs/design/aot-and-dependencies.md`**: no new runtime dependency; Playwright stays dev/CI-only.

## Section H pins (every existing file this implementation edits, and why)

1. **Frozen evidence/goals untouched:** no edits to 0016a/b/c, 0017a/0017b goal files, evidence, mutations,
   thresholds or fixtures; no smoke-check changes (0017a's two `--require-ui` checks stay the serving proof).
2. **`ui/src/lib/{api,store,router,poller,shortcuts}.svelte.ts`, `ui/src/App.svelte`, `ui/src/components/Icon.svelte`,
   `ui/index.html`:** extend the 0017a/0017b files; Overview/Requests behaviour preserved; existing tests updated
   only where they pinned the two-view set (new expectations; counts grow).
3. **`ui/src/test/fixtures.ts`:** additive builders/routes only; no `any`, no prompts/bodies.
4. **`ui/e2e/dashboard.spec.ts`, `.harness/UiE2e.fs`:** three new cases + routed seeding; the three 0017b cases keep
   their names, labels and screenshots; `ui/playwright.config.ts`, `ui/package.json` and `ui/pnpm-lock.yaml` are
   unchanged (no new dependency).
5. **`tests/Ghcp.CodecTests/CodecTestTimeoutPolicyTests.cs`:** add the four new judging classes; new
   `Fixtures/DashboardConfigure/` files only; `.harness/NamingGuard.fs` lists that root in `crossSliceFixtures`
   (the browser/evidence fixtures span the Accounts/Models/Behavior views, not one slice) with the allowlist
   comment updated; UI test data stays in `ui/src/test`.
6. **LOC/naming:** every new hand-written file <= 1,000 lines and under the 800 ratchet (`Models.svelte` ~320,
   `Behavior.svelte` ~211, `accounts-view.test.ts` ~170); one type per file, unique type names, no banned suffix or
   folder.
7. **Docs:** Section G edits only; no new parity delta ids.

## Change log

- **Activation r1 (2026-12-29, contract + implementation).** Replaced the provisional stub with the full contract on
  `b3eb8a9e`; implemented Accounts/Models/Behavior, the shell/router/poller/store/API extensions, six Vitest suites
  (46 cases), three browser cases on a routed harness home, five uncommitted mutation proofs and the evidence/probe
  layout; added the cross-view `Fixtures/DashboardConfigure` root to `NamingGuard.crossSliceFixtures` (spans three
  views); flipped this status and the goal table to `Done` in the same PR per owner policy.
- **Review r2 (2026-12-29, PR #72 Opus review).** Closed the parity gap against the reference poller instead of adding
  a delta: startup loads all five data scopes, Live also polls the active `behavior`/`accounts` scope, and a metadata
  refresh reloads every scope (so Models and Behavior are no longer stale after it); 0017b's published-report test now
  requires its own three cases and four screenshots as a subset of the shared report; the Accounts browser case adds,
  switches and removes its own two accounts per theme instead of depending on the other theme's run.
