# 0017b - Dashboard Requests view and browser end-to-end proof evidence

Goal 0017b adds the Requests view (`ui/src/views/Requests.svelte` plus
`ui/src/views/requests/{RequestList,RequestDetail,RequestInsights}.svelte`, `helpers.ts`,
`fitViewport.ts`), the `requests` data scope in the router/poller/shortcuts/store/API client, and the
Playwright browser harness (`ui/playwright.config.ts`, `ui/e2e/dashboard.spec.ts`) driven by
`build.fsx ui-e2e`, which rebuilds `ui` and publishes fresh ghcp + mock before running the browser.
Behavior is pinned to ghc-proxy `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f`; the product name, storage
keys and titles are `ghcp`.

Owner policy (2026-12-28/29): generated mutation descriptors and red/green logs are local or CI
artifacts and are **not** committed for this goal. The mutation table below therefore records the
planned mechanical proofs with `not run` logs; `count-thresholds.json`, `ui-counts.json`, the
hand-written probes and this document are committed. `e2e-results.json`/`screenshots.json` are the
CI job's artifacts (the `ui-e2e` job uploads `artifacts/ui-e2e/`), not committed evidence.

## Done when

1. `dotnet fsi build.fsx -- ui --check` is green: 20 Vitest suites (>= 139 cases), svelte-check 0
   warnings, gzip budgets under the 0017a limits, `artifacts/ui` still 13 files.
2. `dotnet fsi build.fsx -- test` and `-- test --aot` are green with the five new Codec cases; the
   targeted run `-- test --filter "/*/*/DashboardRequests*/*"` passes 5 cases.
3. `dotnet fsi build.fsx -- ui-e2e` is green from any clean tree: it rebuilds `ui`, republishes ghcp +
   mock with the fresh manifest, and reports 3/3 logical cases in both themes plus four screenshots;
   `-- ui-e2e --json artifacts/ui-e2e/results.json` writes the schema-1 report.
4. CI `ui-e2e` is green and uploads `artifacts/ui-e2e/`; `guards`, `ui`, `tier1` win-x64/linux-x64,
   `egress-deny` and `tier2` stay green; `gate --group all` is green.
5. `evidence-guard --json` findings are `[]` and the 0017b filtered counts are captured from the Gate
   TRX into `artifacts/counts/0017b`.

## Base-red proof

Recorded on the implementation base commit (`origin/main` `bb33506e`, after 0017a; no Requests UI,
no `ui-e2e` command, no 0017b Codec/Vitest/Playwright files):

| Command | Exit | Observed |
|---|---:|---|
| `dotnet fsi build.fsx -- ui-e2e` | 2 | `error: unknown command: ui-e2e` (the command is added by this goal) |
| `dotnet fsi build.fsx -- test --filter "/*/*/DashboardRequests*/*"` | 1 | `0 cases matched filter '/*/*/DashboardRequests*/*'` (`FilterOutcome.fs:15-17`) |
| `cd ui && pnpm exec vitest run src/views/Requests.test.ts src/views/requests/helpers.test.ts src/lib/requests-router.test.ts src/lib/requests-poller.test.ts src/shell/requests-shell.test.ts` | 1 | `No test files found, exiting with code 1` (the suites are added by this goal) |

The base tree keeps the 0017a `ui`/`ui --check` build, shell, Overview and smoke checks green.

## Must-fail checks

Three mechanical browser mutations (`u01`..`u03`), one per run, each restored before the next. The
plain `ui-e2e` command rebuilds `ui` and republishes ghcp, so the mutated source is compiled and
embedded; the cited case goes red only in the mutated run and green when restored. Generated
descriptors and logs stay local (owner policy).

Every one of these mutations also breaks the Vitest suite that pins the same behavior (the search
fields, the detail callout and the state filters), so a red proof sets `GHCP_UI_E2E_BUILD_ONLY=1`:
`ui` still runs the frozen install, the policy self-test, Vite, the built-output policy, the budgets
and the `artifacts/ui` write, and skips only the Vitest/svelte-check gate that the mutation
deliberately fails. Green runs, CI and normal local runs never set it; the unit suites stay the
independent proof of the same behavior. Red command:
`GHCP_UI_E2E_BUILD_ONLY=1 dotnet fsi build.fsx -- ui-e2e --json <evidence>/mutations/<id>.red.json`.

## Mutation proofs

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| `u01` | `ui/src/views/requests/helpers.ts:28` — `matchesQuery` returns `true` for any query | `Ghcp.CodecTests.DashboardRequestsMutationPlanTests.MutationsNameUiCoordinatesDistinctLabelsAndUncommittedProofs` | not run | not run | not run |
| `u02` | `ui/src/views/requests/RequestDetail.svelte:51` — the `{#if request.errorSummary}` callout block is skipped | `Ghcp.CodecTests.DashboardRequestsMutationPlanTests.MutationsNameUiCoordinatesDistinctLabelsAndUncommittedProofs` | not run | not run | not run |
| `u03` | `ui/src/views/requests/helpers.ts:22` — `inState` returns `true` so `failed` behaves like `all` | `Ghcp.CodecTests.DashboardRequestsMutationPlanTests.MutationsNameUiCoordinatesDistinctLabelsAndUncommittedProofs` | not run | not run | not run |

Each red run must fail only `requests-filters-detail` with the pinned distinct Playwright assertion
label (`query narrows rows`, `error summary callout`, `failed filter shows only failed rows`), which
Playwright prefixes to its failure message so the three red signatures differ. `DashboardRequestsMutationPlanTests`
parses `probes/mutation-plan.json` and `Fixtures/DashboardRequests/mutation-proofs.json` for the ids,
coordinates, proof name and labels, and validates the JSON logs when a local run left them in the
mutations directory.

## Counts

Threshold rows are minimums; the CI capture derives each class count from the single Gate TRX.

| Class | Project | Threshold | Composition |
|---|---|---:|---|
| `DashboardRequestsThresholdsTests` | `Ghcp.CodecTests` | 1 | `count-thresholds.json` and `ui-counts.json` equal the probe oracles entry-for-entry |
| `DashboardRequestsMutationPlanTests` | `Ghcp.CodecTests` | 1 | `u01`..`u03` are unique real `ui/` coordinates with the pinned harness proof and distinct labels |
| `DashboardRequestsProvenanceTests` | `Ghcp.CodecTests` | 2 | fixture/probe manifests claim every file with SHA-256; e2e fixtures, contract roots and CI artifacts (when present) are consistent |
| `DashboardRequestsMatrixCoverageTests` | `Ghcp.CodecTests` | 1 | `scope-coverage.json` maps every 0017b scope to test classes, suites, mutations and screenshots |

## Vitest counts

| Suite | Cases | Composition |
|---|---:|---|
| `ui/src/views/requests-view.test.ts` | 16 | selection fallback/empty ring, capacity meta, all-accounts note, deep link, filters and counts, account column, search fields/clear/Escape, arrow/Home/End grid navigation, tab focus, error summary and effect ids, raw JSON/copy, ticking elapsed, paused freeze, fitViewport, Insights empty/filtered, shares and status mix |
| `ui/src/views/requests/helpers.test.ts` | 9 | `inState` all/active, errors by failed or status >= 400, exact completed/failed/aborted, `matchesQuery` fields/case/trim, empty and unknown query, `isTicking`, `elapsed` frozen/ticking/missing, `STATE_LABEL` order, `fitViewport` resize/cleanup |
| `ui/src/lib/requests-router.test.ts` | 4 | parse `#/requests?state=failed&q=opus&id=r1`, drop invalid state/empty params, canonical `buildHash`, deep-link mirroring and param removal without history |
| `ui/src/lib/requests-poller.test.ts` | 5 | `requests` in the initial load, live tick settles overview+requests, tick drops when paused/hidden/locked, view entry refreshes requests only, independent requests fault and retry |
| `ui/src/shell/requests-shell.test.ts` | 4 | rail Requests item active and titled, `2` shortcut navigates, `/` focuses the filter on Requests only, overview-driven connection strip with a Requests fault |
| `ui/e2e/dashboard.spec.ts` | 3 | `theme-persisted-no-flash`, `overview-live-counts`, `requests-filters-detail`; each runs in the `dark` and `light` Chromium projects |

## Browser cases

| Case | Themes | Pins |
|---|---|---|
| `theme-persisted-no-flash` | dark, light | stored theme painted before `app.js` runs (bundle held), token background, `#app` still empty, persistence in a fresh document, theme control updates storage and `data-theme`, no console errors |
| `overview-live-counts` | dark, light | Active/Completed/Failed/Queue tiles, one live request advances Completed through the 2 s poll, Live pause holds the counters across >2 s, resume advances again |
| `requests-filters-detail` | dark, light | meta/capacity, Failed filter only failed rows, `state=failed`, query narrows rows, `q` param, detail heading/error callout/route/model, `id` deep link survives reload, Escape returns focus, All clears the filter |

Screenshots: `overview-dark.png`, `overview-light.png`, `requests-dark.png`, `requests-light.png` at
1280x900, written to `GHCP_E2E_SCREENSHOT_DIR` and copied by the harness to
`artifacts/ui-e2e/screenshots/`; informational only, no pixel assertions.

## Smoke checks

None are added by 0017b: 0017a's `Goal 0017a dashboard UI shell and assets` and
`Goal 0017a dashboard access guard on shell and assets` remain the serving proof.

## Scope coverage

`scope-coverage.json` maps the four 0017b scopes - requests view, router/poller/shortcuts,
e2e browser harness, CI/evidence - to Codec classes, Vitest suites, mutations, screenshots and the
0017b parity rows.

## Deviations

- `@playwright/test` was pinned by 0017a; 0017b adds the config, spec and `ui-e2e` command only.
- Requests renders observed metadata only (no prompts or bodies). The Behavior effect catalog belongs
  to 0018, so the detail lists effect ids with counts instead of resolved labels.
- `e2e-results.json`/`screenshots.json` are produced by the CI `ui-e2e` job and uploaded as
  artifacts; the repository does not commit generated harness output (owner policy 2026-12-28).
- The Playwright projects are `dark` and `light`; `GitHub` runners use the bundled headless Chromium
  from `pnpm exec playwright install chromium` and never reach an external origin.
