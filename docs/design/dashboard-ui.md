# Dashboard UI

The dashboard is the local operator UI for the APIs under `/dashboard/api/`. The AOT binary serves
the UI itself. It has no runtime dependency on Node, a frontend server or an external asset host.

## Serving and manifest

`DashboardShellEndpoint` registers four exact GET routes, all under `DashboardAccessGuard`:

| GET route | Manifest path | Content type |
|---|---|---|
| `/dashboard` | `/dashboard/index.html` | `text/html; charset=utf-8` |
| `/dashboard/assets/app.js` | `/dashboard/assets/app.js` | `text/javascript; charset=utf-8` |
| `/dashboard/assets/app.css` | `/dashboard/assets/app.css` | `text/css; charset=utf-8` |
| `/dashboard/theme-init.js` | `/dashboard/theme-init.js` | `text/javascript; charset=utf-8` |

There is no static-file fallback. `/dashboard/index.html`, the manifest and unknown asset paths are
not routes. The startup banner advertises `http://127.0.0.1:<port>/dashboard`. A build without the UI
returns a 503 HTML page pointing to `dotnet fsi build.fsx -- ui` for `/dashboard`, and a 503 JSON
`invalid_request_error` with message `Dashboard UI is not built.` for each fixed asset. See
[security.md](security.md#network-exposure) for the access, headers and encoding contract.

`DashboardAssetIndex` validates the embedded `dashboard/manifest.json` at startup. Schema 1 contains a
`files` array in the table's order. Each entry has `path`, `contentType`, and `rawBytes`, `brBytes`,
`gzipBytes`, `rawSha256`, `brSha256`, `gzipSha256` for the three variants. An absent bundle yields an
empty index; a present but malformed bundle fails startup. The manifest is for integrity, never
HTTP caching. `DashboardShellHandler` writes the selected bytes directly from the index.

## Build and policy

The F# harness runs frozen pnpm install, the policy self-test, Vite, policy validation of the built
output, Vitest and svelte-check. Vite emits exactly `index.html`, `assets/app.js`, `assets/app.css`
and `theme-init.js`, with no extra chunks or source maps. The main build emits external CSS;
`theme-init.config.ts` emits a separate classic script. The HTML, CSS and TypeScript AST checks in
`ui/scripts/build-policy.ts` reject inline scripts, handlers and styles, dynamic code evaluation,
external origins and a missing or out-of-order theme initializer.

The harness checks gzip budgets and packages the raw, Brotli and gzip files with the manifest in
`artifacts/ui/`. `Ghcp.csproj` embeds those existing files; compilation never invokes the UI build.
See [aot-and-dependencies.md](aot-and-dependencies.md) for toolchain pins and budgets, and
[harness-and-ci.md](harness-and-ci.md#0017a-dashboard-ui-build-and-evidence) for artifact wiring.

## API types

`ui-contract` exports the C# contract schemas and invokes `ui/scripts/generate-contract.ts`.
The generator compiles the ten snapshots in fixed order with programmatic
`json-schema-to-typescript`. The file stem selects the root interface; changing a root name does
not require changing the snapshot's title.

| `dashboard-` schema stem suffix | Generated root |
|---|---|
| `account-authentication` | `DashboardAccountAuthenticationResponse` |
| `account-routing` | `DashboardRoutingSummaryResponse` |
| `accounts` | `DashboardAccountsResponse` |
| `behavior` | `BehaviorResponse` |
| `envelope` | `DashboardEnvelope` |
| `error` | `DashboardErrorBody` |
| `metadata-refresh` | `MetadataRefreshResponse` |
| `models` | `DashboardModelsResponse` |
| `overview` | `DashboardOverviewResponse` |
| `requests` | `RequestsResponse` |

The generated file has types only. Its three derived aliases are `DashboardQuota` from
`DashboardOverviewResponse['quota']`, `DashboardQuotaDetail` from `NonNullable<DashboardQuota['chat']>`,
and `ObservedRequest` from `RequestsResponse['active'][number]`. Import API types from `@contract`,
not from hand-maintained copies. The API client uses same-origin relative URLs, `cache: 'no-store'`
and the JSON error envelope. It sends the metadata-refresh POST without a body or `Content-Type`.

## Shell, navigation and polling

The shell owns the rail, top bar, account context, refresh and Live controls, theme switch, connection
strip, issues popover, shortcuts dialog and screen-reader announcer. A view owns its content and
scope, not another router or a polling loop.

- `router.svelte.ts` owns hash links and parameter validation. An empty hash or `#/` selects
  Overview; an unknown view is replaced with `#/overview` without adding history. Overview accepts
  only `section=quota`; Requests accepts `id` (non-empty), `state`
  (`active|completed|failed|aborted|errors`) and `q` (non-empty), and drops everything else, so
  `state=all` never appears in the URL. After a quota jump, the router removes that parameter without
  adding history. On view entry it updates the title (`<View> · ghcp`), announces the view and focuses
  its heading.
- `poller.svelte.ts` initially loads Overview and Accounts, which keep independent last-good data
  and faults; from 0017b it also loads Requests (the ring spans every account and never drives the
  connection state). Live ticks use `LIVE_INTERVAL_MS = 2000` and refresh Overview, plus the Requests
  scope while the Requests view is active. Pausing Live, hiding the tab or holding the refresh lock
  drops a tick. Manual work has one pending slot with priority
  `selected > all > metadata`. Metadata refresh reloads every data scope after the POST; a process
  restart resets sampled counters rather than blending two processes' activity.
- The connection states are `connecting`, `connected`, `reconnecting`, `lost` and `blocked`. Overview
  403/421 means blocked with the server's message; a network failure or a second consecutive
  failure means lost. A first transient HTTP failure means reconnecting.
- Keyboard shortcuts are `1` for Overview, `2` for Requests, `l` for Live and `?` for help. `/`
  focuses the Requests filter when that view renders one and is a no-op elsewhere. Accept shortcuts
  only outside editable targets and open dialogs and ignore modified shortcuts that conflict with the
  browser. The user can disable them with the preference stored under `ghcp-dashboard-shortcuts`.
  They never refresh metadata or mutate accounts.

`insights.ts` derives issues in bad/warn/info order from current snapshots, faults and samples.
Use stable rule IDs and only link to installed views.

| IDs | Signals |
|---|---|
| `C1`, `C2` | Lost connection, blocked access. |
| `F1:<scope>`, `F2` | Scope load fault, incomplete metadata refresh. |
| `H1`–`H3` | Missing GitHub sign-in, missing Copilot connection, degraded Copilot. |
| `Q1`–`Q4` | Premium quota exhausted, low premium quota, unavailable quota, stale quota. |
| `R1`–`R5` | Recent request failure rate, sustained queueing, full queue, account cooldown, model cooldowns. |
| `A1` | Another account needs attention. |
| `P1:<restart timestamp>` | Recent ghcp restart; dismissible per restart. |

## Requests view

`Requests.svelte` concatenates `active` and `recent`, filters with `helpers.ts` (`inState` for
All/Active/Completed/Failed/Aborted/Errors where Errors means failed or status >= 400, `matchesQuery`
over endpoint, method, effective/requested model, strategy, account, request id, error summary and
status) and renders the segmented counts from the searched rows. The detail pane, list and Insights
consume those shown rows only. The list is a `role=grid` table of `data-row`/`data-id` rows with
roving focus, click selection and Enter/arrow/Home/End navigation; `fitViewport` caps its height below
whatever sits above it and degrades to the resize listener without `ResizeObserver`.

Selection is observable state, not a second router: the selected row is the visible row matching
`?id=`, else the first visible row (active first), else null, and the view mirrors it with
`replaceParams` (no history entry). A deep link wins and an empty ring clears the id. Running rows
tick on the shared clock only while Live is on; with Live off their duration freezes and is announced
as paused. `RequestDetail` shows observed metadata only (no prompts or bodies): state/status/duration,
`errorSummary` callout first, request id, route, model transform chain, effect ids with counts,
start time and the raw `ObservedRequest` JSON behind a summary toggle. Escape returns focus to the
selected row. `RequestInsights` reports finished count/span, latency p50/p95/max (nothing below 5
completed rows), status mix, top models (top 3 + `N others`), strategies and accounts only when at
least two accounts appear, with a `filtered` note while a filter or query is active. Both themes and
the 900 px/640 px breakpoints use the existing tokens and classes.

## Browser end-to-end (`ui-e2e`)

`ui/playwright.config.ts` runs Chromium only, workers 1, 0 retries, `testDir: 'e2e'` and one project
per theme (`dark`, `light`) setting `use.colorScheme`; the base URL and screenshot/report paths come
from `GHCP_E2E_BASE_URL`, `GHCP_E2E_MOCK_URL`, `GHCP_E2E_SCREENSHOT_DIR` and `GHCP_E2E_REPORT_FILE`.
`ui/e2e/dashboard.spec.ts` holds exactly three logical cases, each executed by both projects:

- `theme-persisted-no-flash` seeds `ghcp-dashboard-theme` before load, holds `app.js` so the first
  paint happens without it, asserts `data-theme`, the token background and an empty `#app`, then
  releases the bundle, checks persistence in a document with no init script, the theme control's
  storage update and that no console error fired.
- `overview-live-counts` seeds traffic through ghcp, asserts the Active/Completed/Failed/Queue tiles,
  waits for the 2 s poll to advance Completed, pauses Live and holds the counters across a tick,
  then resumes.
- `requests-filters-detail` seeds completed, failed (mock `502`) and second-model requests, then
  pins the meta/capacity line, the Failed filter (`failed filter shows only failed rows`), the query
  narrowing (`query narrows rows`), the detail error callout (`error summary callout`), the `id`
  deep link across a reload, Escape focus return and the cleared filter. Those three labels are the
  fixed mutation red signatures.

Screenshots (`overview-dark.png`, `overview-light.png`, `requests-dark.png`, `requests-light.png` at
1280x900) are informational; no pixel assertions. `build.fsx ui-e2e` rebuilds `ui`, republishes ghcp
and the mock with the fresh manifest, starts both on loopback ephemeral ports with a temp `GHCP_HOME`, runs
the suite, verifies the 3 cases x 2 themes with 4 screenshots, and writes
`artifacts/ui-e2e/results.json`. CI runs the same command in the `ui-e2e` job (needs `ui`, uploads
`ui-e2e-main`) without downloading artifacts.

## Components, accessibility and themes

Reuse the 19 primitives in `ui/src/components/` rather than reproducing their semantics in views:

| Purpose | Components |
|---|---|
| Structure and empty/loading states | `Panel`, `ViewHeader`, `EmptyState`, `Nil`, `Skeleton`, `Kv` |
| Status and data | `Tag`, `Lamp`, `StatusText`, `Meter`, `Sparkline`, `MicroBars`, `Icon` |
| Feedback and controls | `FaultStrip`, `IssueRow`, `CodeBlock`, `ReasonButton`, `Segmented`, `ConfirmDialog` |

Use labelled controls and dialogs, focusable view headings, visible focus and the shell's polite live
region. Pair status color with text or an accessible label. Respect `prefers-reduced-motion` in CSS.
Style through external CSS and classes, not inline script or styles. Verify every view in both
themes. The blocking `/dashboard/theme-init.js` in `<head>` sets `data-theme` and `data-theme-pref`
before CSS and the app module load. Light/Dark store `ghcp-dashboard-theme` in local storage; System
removes the key and follows `prefers-color-scheme`. The stylesheet defaults to dark if the initializer
does not run.

## View ownership

| Goal | Owns |
|---|---|
| 0017a | Serving, build, API types, shell and Overview: cluster and sampled metrics, three quota pools, authentication and account summary. Request tiles do not link to a view that is not yet installed. |
| 0017b | Requests view (list, detail, insights, filters, selection and URL mirroring) and the `ui-e2e` Playwright harness proving shell, Overview and Requests in both themes against the published AOT binary. |
| 0018 | Accounts, Models and Behavior configure views. |
| 0020 | M365 panel. |

## Checks

From the repository root, build and test the bundle, run a focused Vitest suite, or check contract
drift without rewriting the generated files:

```text
dotnet fsi build.fsx -- ui
pnpm --dir ui exec vitest run src/lib/router.test.ts
dotnet fsi build.fsx -- ui-contract --check
```

Install the pinned standalone toolchain before these commands. The initial `ui` run installs
dependencies for the targeted commands.
