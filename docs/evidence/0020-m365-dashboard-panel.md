# 0020 - M365 dashboard panel evidence

The M365 Copilot panel of the Accounts view: it auto-probes the broker once per page, signs in and
registers the M365 target, picks or adds the upstream endpoint, removes the target, and shows the
serving backend with backend A's install state. The panel reads only the 0019c dashboard routes and
the 0016c/0017a contract client; the only product change is the test-only M365 seam the `ui-e2e`
binary is published with (`-p:GhcpE2eSeams=true`, absent from release builds).

Implementation base: `origin/main` `b8adc37e` (2026-12-30). Reference: ghc-proxy
`ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` (`ui/src/lib/m365-load.svelte.ts`,
`ui/src/lib/m365-actions.svelte.ts`, `ui/src/views/accounts/M365Panel.svelte`; behavioural only).

## Contract surface

- `ui/src/views/accounts/M365Panel.svelte` — the panel: probe, register, sign-in, broker account
  selection, hostname, endpoint picker and custom endpoint, backend and install state, models, client
  environment, target removal.
- `ui/src/lib/m365-load.svelte.ts` — `GET /dashboard/api/m365`, snapshot de-duplication, the
  once-per-page auto-probe on the first Accounts visit and the explicit probe flow. The M365 state is
  not a poller scope, so Live cannot probe again.
- `ui/src/lib/m365-actions.svelte.ts` — the seven 0019c mutations behind one shared status/refresh
  helper (`register`, `account`, `hostname`, `endpoint`, `sign-in`).
- `ui/src/lib/{api,store}.svelte.ts`, `ui/src/views/Accounts.svelte` — typed client methods, the M365
  panel state and drafts, and the view lifecycle hook.
- `contract/dashboard/dashboard-m365.schema.json` + `ui/src/lib/contract.generated.ts` — the eleventh
  snapshot (`DashboardM365Response`, with the probe and sign-in responses in its `$defs`).
- `src/Ghcp/Platform/E2eM365TokenBroker.cs`, `E2eM365CatalogHandler.cs`, `PlatformRegistration`,
  `CopilotHttpClientSetup`, `Ghcp.csproj`, `.harness/{DotNet,Publish,UiE2e}.fs` — the test-only seam
  and the harness that publishes and starts it with `GHCP_E2E_M365_FAKE=1`.

## Counts

| Class | Project | Threshold | Composition |
|---|---|---:|---|
| `DashboardM365PanelThresholdsTests` | Ghcp.CodecTests | 1 | `count-thresholds.json` (4 rows) and `ui-counts.json` (4 rows, 26 cases) equal the parsed oracles |
| `DashboardM365PanelMutationPlanTests` | Ghcp.CodecTests | 1 | `u01`..`u05` name unique `ui/` coordinates, distinct pinned labels and `not run` logs |
| `DashboardM365PanelProvenanceTests` | Ghcp.CodecTests | 2 | fixture/probe manifests claim every file; the case/theme/screenshot fixture, the generated client roots and any published `ui-e2e` report agree |
| `DashboardM365PanelMatrixCoverageTests` | Ghcp.CodecTests | 1 | `scope-coverage.json` maps every 0020 scope to existing Codec classes, Vitest suites, mutations and screenshots |

## Vitest counts

| Suite | Cases | Composition |
|---|---:|---|
| `ui/src/views/accounts-m365.test.ts` | 14 | probe once, register, backend/install/models, endpoint save, custom endpoint error, hostname, sign-in, removal, unavailable onboarding, three backend A install states, dirty hostname through a re-probe, state re-read on accounts reload |
| `ui/src/lib/m365-load.test.ts` | 5 | snapshot key, de-duplicated apply, resting status, once-per-page load and auto-probe, readiness and probe failure |
| `ui/src/lib/m365-actions.test.ts` | 5 | endpoint options/account candidates, register body, endpoint save, custom endpoint error, sign-in preselection |
| `ui/e2e/dashboard.spec.ts` | 7 | logical browser cases (each run by the dark and light projects) |

## Browser proof

The `accounts-m365-panel` case runs in both themes against the published binary started with
`GHCP_E2E_M365_FAKE=1`: the fake broker lists two accounts, its `winrt` backend reports unavailable so
the chain serves `msal`, and a fake catalog answers the gateway. It asserts the auto-probe fires
exactly once and never on a Live tick, the custom endpoint rejection, the broker sign-in, the
registration (backend `msal` and install `installed` shown without a reload), the endpoint save and
the removal. Screenshots `accounts-m365-{dark,light}.png` are informational.

## Mutation proofs

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| `u01` | `ui/src/lib/m365-load.svelte.ts:99` — the probe latch is ignored, so every load probes again (label: `m365 auto-probe once`) | `Ghcp.CodecTests.DashboardM365PanelMutationPlanTests.MutationsNameUiCoordinatesDistinctLabelsAndUncommittedProofs` | not run | not run | not run |
| `u02` | `ui/src/lib/m365-actions.svelte.ts:108` — the register POST is skipped, so no target appears (label: `m365 target registered`) | `Ghcp.CodecTests.DashboardM365PanelMutationPlanTests.MutationsNameUiCoordinatesDistinctLabelsAndUncommittedProofs` | not run | not run | not run |
| `u03` | `ui/src/views/accounts/M365Panel.svelte:111` — the backend line is dropped, so the serving backend is invisible (label: `m365 backend shown without reload`) | `Ghcp.CodecTests.DashboardM365PanelMutationPlanTests.MutationsNameUiCoordinatesDistinctLabelsAndUncommittedProofs` | not run | not run | not run |
| `u04` | `ui/src/lib/m365-actions.svelte.ts:91` — the endpoint error text is swallowed, so the rejection is silent (label: `m365 custom endpoint rejected`) | `Ghcp.CodecTests.DashboardM365PanelMutationPlanTests.MutationsNameUiCoordinatesDistinctLabelsAndUncommittedProofs` | not run | not run | not run |
| `u05` | `ui/src/views/accounts/M365Panel.svelte:73` — removal returns without the DELETE, so the target stays (label: `m365 target removed`) | `Ghcp.CodecTests.DashboardM365PanelMutationPlanTests.MutationsNameUiCoordinatesDistinctLabelsAndUncommittedProofs` | not run | not run | not run |

Each mutation also breaks the Vitest suite pinning the same behaviour, so its red run sets
`GHCP_UI_E2E_BUILD_ONLY=1` (the `ui` build still runs the frozen install, policy, Vite, built-output
policy, budgets and `artifacts/ui` write, and skips only ViTest/svelte-check). Generated descriptors
and logs stay local or CI-only (owner policy 2026-12-28).

#### Scope coverage surfaces

| Surface | Slices/paths | Mutations | Test classes |
|---|---|---|---|
| M365 panel view | `ui/src/views/accounts/M365Panel.svelte`, `ui/src/views/Accounts.svelte` | `u02-u05` | `DashboardM365PanelProvenanceTests` |
| Panel data and mutations | `ui/src/lib/m365-load.svelte.ts`, `ui/src/lib/m365-actions.svelte.ts`, `ui/src/lib/{api,store}.svelte.ts` | `u01` | `DashboardM365PanelProvenanceTests` |
| Contract and test seam | `contract/dashboard/dashboard-m365.schema.json`, `ui/src/lib/contract.generated.ts`, `src/Ghcp/Platform/E2e*` | none | `DashboardM365PanelMatrixCoverageTests` |
| Browser and evidence | `ui/e2e/dashboard.spec.ts`, `.harness/UiE2e.fs`, `docs/evidence/0020-m365-dashboard-panel/**` | `u01-u05` | `DashboardM365PanelThresholdsTests` |

## Base-red proofs

| Command | Exit | Observed |
|---|---:|---|
| `dotnet fsi build.fsx -- test --filter "/*/*/DashboardM365Panel*/*"` | 1 | `0 cases matched filter '/*/*/DashboardM365Panel*/*'` on `b8adc37e` |
| `cd ui && node node_modules/vitest/vitest.mjs run src/views/accounts-m365.test.ts src/lib/m365-load.test.ts src/lib/m365-actions.test.ts` | 1 | `No test files found, exiting with code 1` |
| `grep -c "accounts-m365-panel" ui/e2e/dashboard.spec.ts` | 1 | `0` |

## Provenance and mutations

- `fixtures.manifest.json` / `probes.manifest.json` claim every fixture and probe file with SHA-256.
- `probes/{oracle-run,parse-m365-panel-tables,parse-mutation-plan,check-generators}.ts` write the two
  oracles, `base-red.json`, `mutation-plan.json` and `generators.check.json`; the parsers read this
  document through mdast + GFM (no regex scraping).
- Generated mutation descriptors and red/green logs are not committed; the plan and refs live in
  `probes/mutation-plan.json`, `Fixtures/DashboardM365Panel/mutation-proofs.json` and the table above.
