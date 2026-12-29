# 0018 - Dashboard UI: Accounts, Models, Behavior evidence

Goal 0018 installs the three configure views over the generated client: Accounts (device authorization, default
switch, removal, list/status), Models (catalog, target picker, prices, copy endpoint) and Behavior (configuration,
strategy order, effect counters), plus the shell/router/poller/API/store extensions and the browser proof in both
themes. Behaviour is pinned to ghc-proxy `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f`; product strings, storage keys
and titles are `ghcp`.

Owner policy (2026-12-28/29): generated mutation descriptors and red/green logs are local or CI artifacts and are
**not** committed for this goal. The mutation table records the planned mechanical proofs with `not run` logs;
`count-thresholds.json`, `ui-counts.json`, the hand-written probes and this document are committed. The CI `ui-e2e`
job uploads `artifacts/ui-e2e/` (report + ten screenshots); the repository does not commit that output.

## Done when

1. `dotnet fsi build.fsx -- ui --check` is green: 26 Vitest suites (>= 272 cases, 46 new), svelte-check 0 warnings,
   gzip budgets under the 0017a limits (no budget bump), `artifacts/ui` still 13 files.
2. `dotnet fsi build.fsx -- test` and `-- test --aot` are green with the five new Codec cases; the targeted run
   `-- test --filter "/*/*/DashboardConfigure*/*"` passes 5 cases.
3. `dotnet fsi build.fsx -- ui-e2e` reports 6/6 logical cases in both themes and ten screenshots; CI's `ui-e2e` job
   is the authoritative browser run and uploads `artifacts/ui-e2e/`.
4. `evidence-guard --json` findings are `[]`; the guards group is green locally; CI keeps `guards`, `ui`,
   `ui-e2e`, `tier1` win-x64/linux-x64, `egress-deny` and `tier2` green.
5. The goal status and the goal table read `Done` first, the goal stem is appended to `.harness/evidence-frozen.txt`,
   and no generated mutation log is committed.

## Base-red proofs

Recorded on the implementation base `b3eb8a9e` (2026-12-29). Expected failures are listed for comparison; raw
results stay under `artifacts/0018/base/`.

| Command | Exit | Observed |
|---|---:|---|
| `dotnet fsi build.fsx -- test --filter "/*/*/DashboardConfigure*/*"` | 1 | `0 cases matched filter '/*/*/DashboardConfigure*/*'` (`FilterOutcome.fs:15-17`) |
| `cd ui && node node_modules/vitest/vitest.mjs run src/views/accounts-view.test.ts src/views/models-view.test.ts src/views/behavior-view.test.ts src/lib/accounts-mutations.test.ts src/lib/device-auth.test.ts src/lib/models-router.test.ts` | 1 | `No test files found, exiting with code 1` |
| `grep -c "accounts-add-default-remove" ui/e2e/dashboard.spec.ts` | 1 | `0` (the three configure cases are added by this goal) |

The base tree keeps the 0017a/0017b `ui`/`ui-e2e` files, shell views, generated contract client and smoke checks
green.

## Must-fail checks

Five mechanical browser mutations (`u01`..`u05`), one per run, each restored before the next. The plain `ui-e2e`
command rebuilds `ui` and republishes ghcp, so the mutated source is compiled and embedded; the cited case goes red
only in the mutated run. Each mutation also breaks the Vitest suite that pins the same behaviour, so a red proof sets
`GHCP_UI_E2E_BUILD_ONLY=1` (frozen install, policy self-test, Vite, built-output policy, budgets and the
`artifacts/ui` write still run; only the Vitest/svelte-check gate is skipped). Green runs, CI and normal local runs
never set it. Red command:
`GHCP_UI_E2E_BUILD_ONLY=1 dotnet fsi build.fsx -- ui-e2e --json <evidence>/mutations/<id>.red.json`; green the same
with `.green.json`.

## Mutation proofs

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| `u01` | `ui/src/lib/device-auth.svelte.ts:60` — the poll timer never schedules, so the session card never advances (label: `device auth completes`) | `Ghcp.CodecTests.DashboardConfigureMutationPlanTests.MutationsNameUiCoordinatesDistinctLabelsAndUncommittedProofs` | not run | not run | not run |
| `u02` | `ui/src/lib/account-actions.svelte.ts:35` — the default POST is skipped and the status still claims success (label: `default switches`) | `Ghcp.CodecTests.DashboardConfigureMutationPlanTests.MutationsNameUiCoordinatesDistinctLabelsAndUncommittedProofs` | not run | not run | not run |
| `u03` | `ui/src/lib/account-actions.svelte.ts:67` — the DELETE is skipped and the view reloads unchanged rows (label: `non-default removed`) | `Ghcp.CodecTests.DashboardConfigureMutationPlanTests.MutationsNameUiCoordinatesDistinctLabelsAndUncommittedProofs` | not run | not run | not run |
| `u04` | `ui/src/views/Models.svelte:99` — the target picker keeps the previous catalog and URL (label: `model picker per target`) | `Ghcp.CodecTests.DashboardConfigureMutationPlanTests.MutationsNameUiCoordinatesDistinctLabelsAndUncommittedProofs` | not run | not run | not run |
| `u05` | `ui/src/views/Behavior.svelte:118` — the count cell renders zero regardless of the snapshot (label: `behavior counters increase`) | `Ghcp.CodecTests.DashboardConfigureMutationPlanTests.MutationsNameUiCoordinatesDistinctLabelsAndUncommittedProofs` | not run | not run | not run |

Each red run must fail only its cited case with the pinned distinct Playwright assertion label
(`device auth completes`, `default switches`, `non-default removed`, `model picker per target`,
`behavior counters increase`), which Playwright prefixes to the failure message so the five red signatures differ.
`DashboardConfigureMutationPlanTests` parses `probes/mutation-plan.json` and
`Fixtures/DashboardConfigure/mutation-proofs.json` for ids, coordinates, proof names and labels, and validates the
JSON logs if a local run left them in the mutations directory.

## Counts

Threshold rows are minimums; the CI capture derives each class count from the single Gate TRX.

| Class | Project | Threshold | Composition |
|---|---|---:|---|
| `DashboardConfigureThresholdsTests` | `Ghcp.CodecTests` | 1 | `count-thresholds.json` and `ui-counts.json` equal the probe oracles entry-for-entry |
| `DashboardConfigureMutationPlanTests` | `Ghcp.CodecTests` | 1 | `u01`..`u05` are unique real `ui/` coordinates with the pinned harness proofs and distinct labels |
| `DashboardConfigureProvenanceTests` | `Ghcp.CodecTests` | 2 | fixture/probe manifests claim every file with SHA-256; cases/themes/screenshots/contract roots agree; published reports validated when present |
| `DashboardConfigureMatrixCoverageTests` | `Ghcp.CodecTests` | 1 | `scope-coverage.json` maps every 0018 scope to test classes, suites, mutations and screenshots |

## Vitest counts

| Suite | Cases | Composition |
|---|---:|---|
| `ui/src/views/accounts-view.test.ts` | 7 | list/identity/health/quota/base hostname, 409 unavailable, legacy bootstrap POST, device-auth add flow, default switch, removal reason/confirm removal, details URLs |
| `ui/src/views/models-view.test.ts` | 12 | catalog/count/target, per-target picker, filter and clear, Escape, group/sort, prices/limits/capabilities, selection and copies, select-all, other-target origin, empty catalog, fault retry, no-match |
| `ui/src/views/behavior-view.test.ts` | 8 | routing kv/fallbacks/chains, parameters/context/tools, effects sort and since-open, hide zero, raw JSON, stale tag, fault retry, loading skeleton |
| `ui/src/lib/accounts-mutations.test.ts` | 7 | default POST and reload, default failure, confirm removal, declined removal, self-removal redirect, bootstrap redirect, focus targets |
| `ui/src/lib/device-auth.test.ts` | 5 | body and pending/succeeded polls, failed session, poll error, stop during start, focus/link guards |
| `ui/src/lib/models-router.test.ts` | 7 | Models params, canonical hashes, `VIEWS`, titles, param merge/removal |
| `ui/e2e/dashboard.spec.ts` | 6 | `theme-persisted-no-flash`, `overview-live-counts`, `requests-filters-detail`, `accounts-add-default-remove`, `models-target-picker`, `behavior-effect-counters`; each runs in the `dark` and `light` projects |

## Browser cases

| Case | Themes | Pins |
|---|---|---|
| `theme-persisted-no-flash` | dark, light | stored theme painted before `app.js` runs (bundle held), token background, empty `#app`, persistence, theme control, no console errors |
| `overview-live-counts` | dark, light | Active/Completed/Failed/Queue tiles, one live request advances Completed, Live pause holds, resume advances |
| `requests-filters-detail` | dark, light | meta/capacity, Failed filter, query narrowing, detail callout, `id` deep link, Escape focus, cleared filter |
| `accounts-add-default-remove` | dark, light | seeded `work`/`personal` on a routed process; device add completes, default switches, non-default removal |
| `models-target-picker` | dark, light | catalog rows, picker per target, selection enables copy |
| `behavior-effect-counters` | dark, light | `strategy.chat_completions` count rises after scripted traffic and a reload |

Screenshots at 1280x900: `overview-{dark,light}.png`, `requests-{dark,light}.png`, `accounts-{dark,light}.png`,
`models-{dark,light}.png`, `behavior-{dark,light}.png`; informational only, no pixel assertions.

## Smoke checks

None are added by 0018: 0017a's `Goal 0017a dashboard UI shell and assets` and
`Goal 0017a dashboard access guard on shell and assets` remain the serving proof.

## Scope coverage

`scope-coverage.json` maps the four 0018 scopes - accounts view, models and behavior views, shell/router/poller/API,
browser and evidence - to Codec classes, Vitest suites, mutations and screenshots; the goal's
`#### Scope coverage surfaces` table names the same surfaces.

## Deviations

- No runtime dependency is added; Playwright stays dev/CI-only. `ui/package.json` and the lockfile are unchanged.
- The routed browser home is seeded with the published `ghcp auth` device flow against the mock (two named
  accounts) instead of hand-writing credentials, because the platform protects the credential file; the mock gains
  no new CLI option.
- Behavior/Metrics rendering and copy use `ui/src/lib/model-format.ts` and `ui/src/views/behavior/rows.ts` so the
  shared `ui/src/lib/format.ts` stays request-oriented.
- The three 0017b browser cases keep their names and labels; they now run against the routed process.
