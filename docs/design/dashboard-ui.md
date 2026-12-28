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
  only `section=quota`. After a quota jump, the router removes that parameter without adding history.
  On view entry it updates the title (`<View> · ghcp`), announces the view and focuses its heading.
- `poller.svelte.ts` initially loads Overview and Accounts, which keep independent last-good data
  and faults. Live ticks use `LIVE_INTERVAL_MS = 2000` and refresh Overview. Pausing Live, hiding the
  tab or holding the refresh lock drops a tick. Manual work has one pending slot with priority
  `selected > all > metadata`. Metadata refresh reloads both scopes after the POST; a process restart
  resets sampled counters rather than blending two processes' activity.
- The connection states are `connecting`, `connected`, `reconnecting`, `lost` and `blocked`. Overview
  403/421 means blocked with the server's message; a network failure or a second consecutive
  failure means lost. A first transient HTTP failure means reconnecting.
- Keyboard shortcuts are `1` for Overview, `l` for Live and `?` for help. `/` requires a rendered
  filter target; 0017a has none. Accept shortcuts only outside editable targets and open dialogs and
  ignore modified shortcuts that conflict with the browser. The user can disable them with the
  preference stored under `ghcp-dashboard-shortcuts`. They never refresh metadata or mutate accounts.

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
| 0017b | Requests view and dark/light Playwright coverage of the published AOT binary. |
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
