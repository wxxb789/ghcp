# 0020 - M365 dashboard panel

Status: Done (2026-12-30; contract activation + implementation in one PR under the owner policy of
2026-12-27/28; ~12.0 h, band 11-13 h, <= 12 h no D19 waiver)

Activation: full contract body below; the provisional stub is replaced in the same PR that implements it. Every
anchor, count and command is re-pinned on the implementation base `origin/main` `b8adc37e` (2026-12-30).

Prerequisite: **0018** (Accounts, Models and Behavior views) merged, which requires 0017a/0017b, 0016a/b/c and the
`ui-e2e` harness; **0019a/0019b/0019c** merged (in-process M365 broker, M365 target gates and the dashboard M365 API
with the ghcp-only `servingBackend`/`installState` fields).

Design: [design.md](../docs/design.md) (D7 dashboard, D15-D17 in-process M365 broker),
[dashboard-ui.md](../docs/design/dashboard-ui.md) (view ownership, contract client, browser harness and the M365
panel section), [harness-and-ci](../docs/design/harness-and-ci.md) (`ui`, `ui-e2e`), [security](../docs/design/security.md)
(loopback dashboard, CSP, the test-only seam), [slice-map](../docs/design/slice-map.md),
[parity-matrix](../docs/design/parity-matrix.md) rows `Accounts -> M365 panel`, `m365-dashboard-fields`,
`m365-in-process`, `dashboard-ui-e2e-harness`.

Parity rows: Accounts -> M365 panel (probe once per page load on the first Accounts visit, broker sign-in, register,
endpoint picker and custom HTTPS endpoint validation, hostname, target removal, serving backend and backend A install
state), plus the contract handoff that adds `dashboard-m365.schema.json` and updates the catalog pin from 10 to 11.

Pinned reference: ghc-proxy `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` (short `ee0b3d56`, clean checkout at
`Q:/.tools/temp/ghc-proxy-ee0b3d56`, verified 2026-12-30). Behavioural reference only; the product is in-process
(no `msc-auth` helper) and the strings and storage keys are `ghcp`.

## Why

0018 shipped the Accounts view but its M365 slot says "managed by the M365 panel", and that panel does not exist:
the M365 target cannot be onboarded, signed in, registered, re-pointed at another gateway endpoint or removed from
the dashboard, and the serving backend and the `msalruntime` install state the 0019c API already exposes are invisible.
ghc-proxy drives all of it from `ui/src/lib/m365-*.svelte.ts` and `ui/src/views/accounts/M365Panel.svelte`; this goal
reaches that parity over the 0019c routes only, proves it in a real browser in both themes, and hands the M365 schema
to the generated contract client.

## Starting point (verified on `b8adc37e`)

- **Server surface (0019c, consumed as shipped).** `DashboardM365Endpoint` serves `GET /dashboard/api/m365` and the
  `probe`, `sign-in`, `register`, `account`, `hostname` and `endpoint` POSTs behind the 0016a `DashboardAccessGuard`;
  strict bodies, `400` messages (`Invalid M365 endpoint payload. ...`), `409` when account management is unavailable.
  The state carries `registered`, `endpoint`/`endpoints`, `hostname`, `account`/`username`/`tenant`/`tokenExpiresAt`,
  `modelCount`/`models`, `availability`, `routing`, `client`, `onboarding` and the ghcp-only `servingBackend` and
  `installState` (`not_applicable|not_installed|installing|installed|failed` with cause).
- **Contract client (0016c/0017a).** `DashboardContractCatalog` pins ten snapshots; `ui-contract` exports them,
  `ui/scripts/generate-contract.ts` maps file stems to root interfaces and emits `ui/src/lib/contract.generated.ts`.
  There is no `dashboard-m365` snapshot and the generator rejects an unknown stem, so the panel's wire types cannot be
  imported today.
- **Accounts view (0018).** `ui/src/views/Accounts.svelte` renders `Targets` plus one form slot; `Targets` shows the
  M365 row through the generic upstream tag and points its details at an M365 panel that does not exist. No
  `m365` state, client method, suite or browser case exists.
- **Broker (0019a/b).** `IM365TokenBroker` backends are registered per platform in `PlatformRegistration`; the chain
  tries `m365.authBackends` in order and falls back on an unavailable backend, recording the serving backend. The
  Windows chain cannot run on the Linux `ui-e2e` host and the catalog GET would leave loopback, so the browser proof
  needs a hermetic seam.
- **Browser harness (0017b/0018).** `.harness/UiE2e.fs` pins six cases and ten screenshots, publishes ghcp and the
  mock, seeds a routed home through `ghcp auth` and starts both on loopback; it passes only `GHCP_HOME` to ghcp.

## Scope

### A. M365 panel (UI only; 0019c endpoints)

`ui/src/views/accounts/M365Panel.svelte` under `Accounts.svelte`, ported behaviourally from the reference with `ghcp`
wording and the 0017a primitives (`Panel`, `Tag`, `Lamp`, `CodeBlock`, `StatusText`, `ReasonButton`). Header tag from
`availability`/`onboarding`; `#m365-status` line; registered view with the summary, `#m365-backend` (serving backend)
and `#m365-install` (backend A install state with version/cause), the unavailable callout, broker-account selection
(`Use this account`, `Refresh broker accounts`), hostname save, model tags with a link to Models, the client
environment block and `Remove M365 target`; not-added view with the prerequisite step, the broker accounts from the
probe, `Add M365 target` and the Microsoft sign-in section; the endpoint section with the server picker, the token
warning, the custom HTTPS endpoint form and `#m365-endpoint-status`. Removal goes through the existing confirmed
`removeTarget` flow, is offered only when the routing rules allow it, and reloads the panel state. The device-free
sign-in is the only path that opens the Windows account picker (`POST /dashboard/api/m365/sign-in` →
`IM365TokenBroker.SignInAsync`; 0019c Host cases already assert no other route calls it).

### B. Panel data, mutations and view lifecycle

- `ui/src/lib/m365-load.svelte.ts`: `GET /dashboard/api/m365`, a snapshot key for de-duplicated applies, dirty-draft
  preservation, the `#m365-status` resting text, the shared probe flow and the **once-per-page** auto-probe that runs
  only on the first Accounts visit and only when onboarding is available. The M365 state is deliberately not a poller
  scope, so Live polls cannot probe the broker again.
- `ui/src/lib/m365-actions.svelte.ts`: `postM365` (Working… → POST → forced apply → reload accounts → Saved.), the
  endpoint/custom-endpoint save with the merged endpoint list, register, account selection, hostname and sign-in; all
  errors stay in the panel's status lines and never enter the fault store.
- `ui/src/lib/api.ts`: the typed `m365()`, `m365Probe()`, `m365SignIn()`, `m365Register()`, `m365Account()`,
  `m365Hostname()` and `m365Endpoint()` calls; `ui/src/lib/store.svelte.ts`: `app.m365` (view, snapshot key, status,
  probe, readiness, drafts, dirty) and the five `m365*` busy flags; `ui/src/views/Accounts.svelte`: one `$effect`
  that calls `loadM365Once()`.

### C. Contract handoff and the test-only seam

- `DashboardContractCatalog` gains `dashboard-m365.schema.json` as the eleventh snapshot (`DashboardM365Response`,
  envelope-required, with `DashboardM365ProbeResponse` and `DashboardM365SignInResponse` in `$defs`);
  `DashboardContractJsonContext` declares the three types; `generate-contract.ts` maps the stem and emits unreachable
  definitions, so the panel imports `DashboardM365Response`/`DashboardM365ProbeResponse`/`DashboardM365SignInResponse`
  from `@contract` and derives the broker-account type from the probe response. The 0016c/0017a consumer tests and the
  contract docs move to eleven; 0016c's frozen schema manifest keeps its own ten-schema record.
- The **only** product change: `Ghcp.csproj` keeps the seam sources out of compilation unless published with
  `-p:GhcpE2eSeams=true` (or built in `Debug`, so the host scan owns and audits them; no preprocessor directive),
  `PlatformRegistration` then replaces the platform `IM365TokenBroker` chain with
  `E2eM365TokenBroker` fakes (a `winrt` backend that reports unavailable so the chain serves `msal`, which lists two
  accounts, signs in and reports `installed` `msalruntime` 1.2.3) when `GHCP_E2E_M365_FAKE=1`, and
  `CopilotHttpClientSetup` adds `E2eM365CatalogHandler`, which answers the three built-in M365 gateway GETs with a
  canonical catalog. Release builds drop both types; every other request passes through. `.harness/{DotNet,Publish}.fs` gain the property plumbing and `.harness/UiE2e.fs` publishes
  the binary with the seam and starts it with the switch.

### D. Tests and browser proof

- Three new Vitest suites (19 cases): `ui/src/views/accounts-m365.test.ts` (9), `ui/src/lib/m365-load.test.ts` (5) and
  `ui/src/lib/m365-actions.test.ts` (5); `ui/src/views/accounts-view.test.ts` scopes its Hostname lookup to the add
  form and filters requests by path, because the panel now renders its own Hostname field and fires the auto-probe.
- `ui/e2e/dashboard.spec.ts` gains the `accounts-m365-panel` case (both themes): it counts the probe POSTs (one on the
  first visit, none on a Live tick, one more for the explicit sign-in), asserts the custom-endpoint rejection, the
  broker sign-in, the registration with backend `msal` and install `installed` shown without a reload, the endpoint
  save and the confirmed removal; `accounts-m365-{dark,light}.png` are the screenshots.
- `.harness/UiE2e.fs`: seven cases, twelve screenshots.

### E. Evidence and contract

`docs/evidence/0020-m365-dashboard-panel.md` + directory with `count-thresholds.json`, `ui-counts.json`,
`scope-coverage.json`, `fixtures.manifest.json`, `probes.manifest.json`, `base-red.json` and
`probes/{oracle-run,parse-m365-panel-tables,parse-mutation-plan,check-generators}.ts`,
`probes/{count-thresholds,ui-counts}.oracle.json`, `probes/mutation-plan.json`, `probes/generators.check.json`;
fixtures `tests/Ghcp.CodecTests/Fixtures/DashboardM365Panel/{e2e-cases,mutation-proofs}.json`. Generated mutation
descriptors and red/green logs are **not** committed (owner policy 2026-12-28).

## Test cases and counts

### Codec (`tests/Ghcp.CodecTests/`, `[Timeout(10_000)]`; Host new cases: 0)

| Class | Cases | Pins |
|---|---:|---|
| `DashboardM365PanelThresholdsTests` | 1 | `count-thresholds.json` (4 rows) and `ui-counts.json` (4 rows, 26 cases) equal the probe oracles entry-for-entry; the browser row equals the harness case count |
| `DashboardM365PanelMutationPlanTests` | 1 | `u01`..`u05` are unique `ui/` coordinates, each cites the plan test, the harness proof and a distinct pinned label; `not run` logs; optional local JSON logs validated when present |
| `DashboardM365PanelProvenanceTests` | 2 | fixture/probe manifests claim every file with SHA-256; the case/theme/screenshot fixture agrees with the Codec constants, the generated M365 contract roots and any published `ui-e2e` report (subset) |
| `DashboardM365PanelMatrixCoverageTests` | 1 | `scope-coverage.json` maps every 0020 scope to existing Codec classes, Vitest suites, mutation ids and screenshots, and the goal's scope table names the same surfaces |

Codec total: **5 cases**; Host total: **0**. `CodecTestTimeoutPolicyTests` lists the four new classes.

### Vitest (`ui/`, thresholds are minimums; **3 suites / 19 cases** new)

| Suite | Cases | Composition |
|---|---:|---|
| `ui/src/views/accounts-m365.test.ts` | 9 | probe once and the register form, registration, backend/install/models/client environment, endpoint save, custom-endpoint error, hostname save, sign-in, confirmed removal, unavailable onboarding |
| `ui/src/lib/m365-load.test.ts` | 5 | snapshot key (backend/install sensitive, `generatedAt`-insensitive), de-duplicated apply with dirty drafts, resting status text, once-per-page load and exactly-one auto-probe, readiness lines and probe failure |
| `ui/src/lib/m365-actions.test.ts` | 5 | endpoint options and account candidates, register body, endpoint save status, custom-endpoint error locality and merged list, sign-in preselection after a re-probe |

### Browser cases (`ui/e2e/dashboard.spec.ts`, 7 logical cases x 2 themes)

| Case | Themes | Pins |
|---|---|---|
| `theme-persisted-no-flash`, `overview-live-counts`, `requests-filters-detail` | dark, light | unchanged 0017b proofs |
| `accounts-add-default-remove`, `models-target-picker`, `behavior-effect-counters` | dark, light | unchanged 0018 proofs |
| `accounts-m365-panel` | dark, light | `m365 auto-probe once`, `m365 custom endpoint rejected`, `m365 sign-in completes`, `m365 target registered`, `m365 backend shown without reload`, endpoint saved, `m365 target removed` |

Screenshots (1280x900, informational): the ten 0017b/0018 files plus `accounts-m365-{dark,light}.png`.

## Evidence, probes and mutations (0020)

- `count-thresholds.json` (4 Codec classes), `ui-counts.json` (3 Vitest suites + `ui/e2e/dashboard.spec.ts` 7),
  `probes/parse-m365-panel-tables.ts` (Bun TS with mdast + GFM; no regex scraping of Markdown) writes both oracle
  files and `base-red.json`; `probes/parse-mutation-plan.ts` writes `mutation-plan.json`;
  `probes/check-generators.ts` validates the manifests, the coverage matrix and the fixture/case agreement and writes
  `generators.check.json`. Manifests pin every file with SHA-256 and the reference commit.
- Mutations (one per run, restored before the next; red command
  `GHCP_UI_E2E_BUILD_ONLY=1 dotnet fsi build.fsx -- ui-e2e --json <evidence>/mutations/<id>.red.json`, green the same
  with `.green.json`; generated logs stay local/CI only):

| Id | Mutation | Harness proof |
|---|---|---|
| `u01` | `ui/src/lib/m365-load.svelte.ts:99` — the probe latch is ignored, so every load probes again | `m365 auto-probe once` |
| `u02` | `ui/src/lib/m365-actions.svelte.ts:108` — the register POST is skipped | `m365 target registered` |
| `u03` | `ui/src/views/accounts/M365Panel.svelte:111` — the backend line is dropped | `m365 backend shown without reload` |
| `u04` | `ui/src/lib/m365-actions.svelte.ts:91` — the endpoint error text is swallowed | `m365 custom endpoint rejected` |
| `u05` | `ui/src/views/accounts/M365Panel.svelte:73` — removal returns without the DELETE | `m365 target removed` |

Each mutation also breaks the Vitest suite pinning the same behaviour, so a red proof sets
`GHCP_UI_E2E_BUILD_ONLY=1`: `ui` still runs the frozen install, the policy self-test, Vite, the built-output policy,
the budgets and the `artifacts/ui` write, and skips only the Vitest/svelte-check gate the mutation deliberately
fails. Green runs, CI and normal local runs never set it.

## Base-red and Done-when commands

Base-red (on `b8adc37e`, before the UI/Codec/Vitest changes of this PR):

| Command | Exit | Observed |
|---|---:|---|
| `dotnet fsi build.fsx -- test --filter "/*/*/DashboardM365Panel*/*"` | 1 | `0 cases matched filter '/*/*/DashboardM365Panel*/*'` |
| `cd ui && node node_modules/vitest/vitest.mjs run src/views/accounts-m365.test.ts src/lib/m365-load.test.ts src/lib/m365-actions.test.ts` | 1 | `No test files found, exiting with code 1` |
| `grep -c "accounts-m365-panel" ui/e2e/dashboard.spec.ts` | 1 | `0` occurrences |

The base tree keeps the 0017a/0017b/0018 `ui`/`ui-e2e` files, shell views, contract client and smoke checks green.

## Verification and mechanical Done-when

Done when (implementation PR, after the last edit):

1. `dotnet fsi build.fsx -- ui --check` is green: 29 Vitest suites (>= 298 cases, 24 new), svelte-check 0 warnings,
   js gzip inside the 0017a hard limit (58276 of the 58200 soft / 60500 hard budget; the panel's own code adds the
   overage) and css under its limit, `artifacts/ui` still 13 files;
   `dotnet fsi build.fsx -- ui && dotnet fsi build.fsx -- ui-contract --check` green with the eleventh schema and the
   regenerated client.
2. `dotnet fsi build.fsx -- test` and `-- test --aot` are green with the five new Codec cases; the targeted run
   `dotnet fsi build.fsx -- test --filter "/*/*/DashboardM365Panel*/*"` passes 5 cases; the 0016c/0017a/0018 contract
   tests pass with the eleven-snapshot catalog, and the 0018 browser-report assertions accept the grown report.
3. `dotnet fsi build.fsx -- evidence-guard --json` findings are `[]`; the targeted guard groups are green locally,
   and the filtered count capture maps `0020-m365-dashboard-panel` (see
   [harness-and-ci](../docs/design/harness-and-ci.md)).
4. `dotnet fsi build.fsx -- ui-e2e` reports 7/7 logical cases in both themes and 12 screenshots; CI is the
   authoritative browser run (it installs Chromium and uploads `artifacts/ui-e2e/`). The published binary carries
   the M365 seam only because the harness passes `-p:GhcpE2eSeams=true`; a plain `publish` has no fake broker or
   catalog, which the release and tier-1 publishes prove by shipping without the switch.
5. CI `guards`, `ui`, `ui-e2e`, `tier1` win-x64/linux-x64, `egress-deny` and `tier2` are green (owner merge rule);
   `gate --group all` green; no merge by the implementation agent.

Out of scope: backend changes beyond the compiled-out test seam; new dashboard routes; a real WAM picker in the
browser proof; pixel-diff regression testing; new runtime dependencies.

## Base-red proof

Recorded on the implementation base `b8adc37e` (2026-12-30, this PR's first commit; no panel, no
`DashboardM365Panel` classes, no M365 Vitest suites, six browser cases):

| Command | Exit | Observed |
|---|---:|---|
| `dotnet fsi build.fsx -- test --filter "/*/*/DashboardM365Panel*/*"` | 1 | `0 cases matched filter '/*/*/DashboardM365Panel*/*'` |
| `cd ui && node node_modules/vitest/vitest.mjs run src/views/accounts-m365.test.ts src/lib/m365-load.test.ts src/lib/m365-actions.test.ts` | 1 | `No test files found, exiting with code 1` |
| `grep -c "accounts-m365-panel" ui/e2e/dashboard.spec.ts` | 1 | `0` occurrences |
| `dotnet fsi build.fsx -- evidence-guard --json` | 0 | `{"schema":1,"findings":[]}` before the evidence row exists (this goal adds the evidence document) |

## Must-fail checks

Five mechanical browser mutations (`u01`..`u05`), one per run, each restored before the next; the plain `ui-e2e`
command rebuilds `ui` and republishes ghcp, so the mutated source is compiled and embedded, and the cited case goes
red only in the mutated run. Generated descriptors and logs stay local (owner policy); the committed plan is
`probes/mutation-plan.json` + `Fixtures/DashboardM365Panel/mutation-proofs.json` and each red run must carry the
pinned distinct Playwright assertion label above so the red signatures differ.

## Mutation proofs

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| `u01` | `ui/src/lib/m365-load.svelte.ts:99` — the probe latch is ignored, so every load probes again (label: `m365 auto-probe once`) | `Ghcp.CodecTests.DashboardM365PanelMutationPlanTests.MutationsNameUiCoordinatesDistinctLabelsAndUncommittedProofs` | not run | not run | not run |
| `u02` | `ui/src/lib/m365-actions.svelte.ts:108` — the register POST is skipped, so no target appears (label: `m365 target registered`) | `Ghcp.CodecTests.DashboardM365PanelMutationPlanTests.MutationsNameUiCoordinatesDistinctLabelsAndUncommittedProofs` | not run | not run | not run |
| `u03` | `ui/src/views/accounts/M365Panel.svelte:111` — the backend line is dropped, so the serving backend is invisible (label: `m365 backend shown without reload`) | `Ghcp.CodecTests.DashboardM365PanelMutationPlanTests.MutationsNameUiCoordinatesDistinctLabelsAndUncommittedProofs` | not run | not run | not run |
| `u04` | `ui/src/lib/m365-actions.svelte.ts:91` — the endpoint error text is swallowed, so the rejection is silent (label: `m365 custom endpoint rejected`) | `Ghcp.CodecTests.DashboardM365PanelMutationPlanTests.MutationsNameUiCoordinatesDistinctLabelsAndUncommittedProofs` | not run | not run | not run |
| `u05` | `ui/src/views/accounts/M365Panel.svelte:73` — removal returns without the DELETE, so the target stays (label: `m365 target removed`) | `Ghcp.CodecTests.DashboardM365PanelMutationPlanTests.MutationsNameUiCoordinatesDistinctLabelsAndUncommittedProofs` | not run | not run | not run |

#### Scope coverage surfaces

| Surface | Slices/paths | Mutations | Test classes |
|---|---|---|---|
| M365 panel view | `ui/src/views/accounts/M365Panel.svelte`, `ui/src/views/Accounts.svelte` | `u02-u05` | `DashboardM365PanelProvenanceTests` |
| Panel data and mutations | `ui/src/lib/m365-load.svelte.ts`, `ui/src/lib/m365-actions.svelte.ts`, `ui/src/lib/{api,store}.svelte.ts` | `u01` | `DashboardM365PanelProvenanceTests` |
| Contract and test seam | `contract/dashboard/dashboard-m365.schema.json`, `ui/src/lib/contract.generated.ts`, `src/Ghcp/Platform/E2e*` | none | `DashboardM365PanelMatrixCoverageTests` |
| Browser and evidence | `ui/e2e/dashboard.spec.ts`, `.harness/UiE2e.fs`, `docs/evidence/0020-m365-dashboard-panel/**` | `u01-u05` | `DashboardM365PanelThresholdsTests` |

## Size

**Honest size: ~12.0 h (band 11-13 h; <= 12 h, no D19 waiver).** Panel view + data/mutations ~4.0 h; contract
handoff (schema, catalog, generated client, downstream pins) ~1.5 h; test seam + publish plumbing ~2.0 h; three
Vitest suites (19 cases) + fixture builders ~1.5 h; Playwright case and harness ~1.5 h; Codec classes, probes,
evidence and docs ~1.5 h.

| Area | Work | Estimate |
|---|---|---:|
| A | M365 panel view, endpoints, backend/install state, removal | 2.5 h |
| B | Data loading, auto-probe, mutations, API/store/lifecycle | 1.5 h |
| C | `dashboard-m365` schema, catalog 11, generated client, 0016c/0017a pins; test-only seam and harness publish | 3.5 h |
| D | Vitest 19 cases + fixtures + the browser case and harness counts | 3.0 h |
| E | Codec classes, probes, evidence, docs and Done markers | 1.5 h |
| | **Total** | **~12.0 h (11-13 h)** |

## Section G - Design-doc edits the implementation PR makes (same PR)

- **`docs/design.md`**: goal-table row 0020 `Done` (first word); no other row changes.
- **`docs/design/dashboard-ui.md`**: eleven schema snapshots and the new table row; the M365 panel section (routes
  reached, auto-probe-once rule, backend/install display, endpoint validation, removal); the `ui-e2e` seven-case /
  twelve-screenshot contract and the test-only seam note; view ownership moves to 0020.
- **`docs/design/harness-and-ci.md`**: the `ui-e2e` row names seven cases, the M365 seam publish property and the
  seed switch; `TrxCountsDerived` maps `0020-m365-dashboard-panel`; the mutation path rule.
- **`docs/design/security.md`**: the compiled-out seam sources and their single env switch, absent from release
  builds; the panel never renders tokens (only expiry) and the endpoint warning.
- **`docs/design/parity-matrix.md`**: unchanged; row `Accounts -> M365 panel` already names the 0020 slice and the
  `m365-dashboard-fields`/`m365-in-process` deltas describe the fields the panel renders.
- **`docs/design/slice-map.md` / `.harness/slice-dependencies.txt`**: no new C# slice; `DashboardContractCatalog`
  now names the existing `DashboardM365` types, so the allowlist gains one `DashboardContract -> DashboardM365` row.
  The seam lives in `src/Ghcp/Platform/` and the UI consumes the existing `DashboardM365` API.
- **`docs/design/aot-and-dependencies.md`**: no new runtime dependency; Playwright stays dev/CI-only.

## Section H pins (every existing file this implementation edits, and why)

1. **Frozen evidence/goals untouched:** no edits to 0016a/b/c, 0017a/0017b, 0018 or 0019a/b/c goal files, evidence,
   mutations or fixtures. 0016c's `schemas.manifest.json` keeps its ten-schema record; its Codec tests move to the
   eleven-entry catalog and a literal ten-file manifest list.
2. **`ui/src/lib/{api,store}.svelte.ts`, `ui/src/lib/tone.ts`, `ui/src/views/Accounts.svelte`:** extend the
   0017a/0017b/0018 files; Overview/Requests/Models/Behavior behaviour preserved; `accounts-view.test.ts` narrows its
   Hostname lookup and request filters only because the panel adds a Hostname field and the auto-probe request.
3. **`ui/src/test/fixtures.ts`:** additive `m365*` builders and routes only; no `any`, no prompts/bodies.
4. **`ui/e2e/dashboard.spec.ts`, `.harness/UiE2e.fs`:** one new case + two screenshots and the seam publish; the
   existing six cases keep their names, labels and screenshots; `ui/playwright.config.ts`, `ui/package.json` and
   `ui/pnpm-lock.yaml` are unchanged (no new dependency).
5. **`tests/Ghcp.CodecTests/{CodecTestTimeoutPolicyTests,DashboardContractExportTests,DashboardContractEvidence,DashboardContractProvenanceTests,DashboardShellEvidence,DashboardShellProvenanceTests,DashboardConfigureProvenanceTests,DashboardConfigureEvidence}.cs`:**
   the eleven-snapshot catalog, the frozen-manifest literal, the M365 generated roots and the subset semantics for the
   grown shared `ui-e2e` report; new `Fixtures/DashboardM365Panel/` files only; `.harness/NamingGuard.fs` lists that
   root in `crossSliceFixtures` (the panel spans the Accounts view and the contract).
6. **LOC/naming:** every new hand-written file <= 1,000 lines and under the 800 ratchet (`M365Panel.svelte` ~360,
   `m365-actions.svelte.ts` ~210, `accounts-m365.test.ts` ~240); one type per file, unique type names, no banned
   suffix or folder.
7. **Docs:** Section G edits only; no new parity delta ids.

## Change log

- **Activation r1 (2026-12-30, contract + implementation).** Replaced the provisional stub with the full contract on
  `b8adc37e`; implemented the M365 panel, the panel data/actions and the lifecycle hook, added the eleventh
  `dashboard-m365` snapshot and regenerated the client, added the compiled-out M365 test seam with its publish
  plumbing, the three Vitest suites, the `accounts-m365-panel` browser case, the four Codec classes and the evidence
  tree; flipped this status and the goal table to `Done` in the same PR per owner policy.
