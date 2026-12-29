# 0017a - Dashboard UI shell and Overview (embedded serving and build pipeline)

Status: Done (2026-12-28, split from 0017 under D19: 0017a ~12.0 h band 11.0-13.0 h, 0017b ~7.0 h;
point estimates <= 12 h, no waiver)

Activation: full contract body below. Implement after **0016a**, **0016b** and **0016c** have merged; they are merged
on 2026-12-28. Re-pin every file:line anchor and base-red check on the implementation merge-base before dispatch.

Prerequisite: **0016a merged AND 0016b merged AND 0016c merged** (0016c implies 0016a/0016b).

Design: [docs/design.md](../docs/design.md) (decision 9, D7, D19), [aot-and-dependencies](../docs/design/aot-and-dependencies.md)
(embedded UI, frontend toolchain), [harness-and-ci](../docs/design/harness-and-ci.md) (`ui`, `ui-contract`, smoke
`--require-ui`, CI build order), [security](../docs/design/security.md) (dashboard base headers, CSP, compression),
[slice-map](../docs/design/slice-map.md) (`DashboardShell`, R8).

Parity rows: `GET /dashboard` + fixed asset paths + base headers/CSP, embedded UI build/contract/precompression, shell
(rail, top bar, hash router, live poll, issues, connection strip, shortcuts, dark/light theme, no-flash init), Overview,
startup banner `Dashboard` line.

Pinned reference: ghc-proxy `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` (short `ee0b3d56`, clean checkout at
`Q:/.tools/temp/ghc-proxy-ee0b3d56`, verified 2026-12-28). Every rule, string and budget below cites that commit.
Its design note `docs/design/dashboard-observability.md` (reference-only; not a ghcp file) is the behavioural spec.

## Split and ownership

Former `0017` was a Provisional stub bundling embedded serving, the complete UI toolchain, the shell, Overview,
Requests and Playwright e2e. Honest size is ~18.5 h, over the D19 ceiling. Split at the vertical view seam:

| Goal | Scope | Estimate |
|---|---|---|
| **0017a** (this file) | `DashboardShell` serving slice, embedded assets on every RID, `build.fsx ui`/`ui-contract` TS generation, shell + Overview views + shared component library, startup banner `Dashboard` line, tier-1/tier-2/egress-deny CI embedding, smoke `--require-ui` | ~12.0 h (band 11.0-13.0 h) |
| **0017b** | Requests view, Playwright e2e (`build.fsx ui-e2e`) in both themes, screenshot artifacts, Requests mutations/evidence | ~7.0 h (band 6.0-8.0 h) |

Ordering: **0017a -> 0017b**; 0018 and 0020 depend on 0017b (which transitively requires 0017a). Old
`goals/0017-dashboard-ui-foundation.md` is deleted by the activation PR; `docs/design.md` and
`docs/design/parity-matrix.md` carry split rows/tags. Each goal has its own contract, PR, evidence tree, mutation logs
and CI capture step. No fixed original case total is pinned; case counts are in the tables below.

## Why

The dashboard is the local operator surface for traffic, accounts, models, behavior and M365. Its APIs (0016a/0016b/
0016c) are complete and their JSON schemas are checked in, but the binary serves no UI and there is no UI source tree.
A source checkout must build the UI once, a clean `dotnet build` must still succeed, and every shipped RID must serve
the same embedded shell/assets loopback-only with the security headers already documented. The shell and Overview are
the first usable product surface and the contract seam for 0017b/0018/0020.

## Starting point (verified on `main` `79ba81b0`, 2026-12-28; activation base `2796000f` plus merged Goal 0015)

- **No UI source or toolchain.** No `ui/`, `package.json`, `pnpm-lock.yaml`, `artifacts/ui/`, Vite/Vitest/Playwright
  config, or generated contract TS exist. `docs/design/aot-and-dependencies.md:65-70` already pins the intended
  frontend stack (`svelte` 5.x, `vite`, `@sveltejs/vite-plugin-svelte`, `typescript`, `svelte-check`, `vitest`,
  `@testing-library/svelte`, `jsdom`, `json-schema-to-typescript`, `@playwright/test`); `theme-init.ts` is authored
  TS and emitted as `/dashboard/theme-init.js`, never tracked `.js`; all configs are `.ts`.
- **Embedded-UI rule already documented, not implemented.** `docs/design/aot-and-dependencies.md:13` pins no generated
  source: `Ghcp.csproj` includes `artifacts/ui/**` as `EmbeddedResource` (`LogicalName="dashboard/%(RecursiveDir)%(Filename)%(Extension)"`)
  conditioned on the folder existing; startup `DashboardAssetIndex` reads `dashboard/` resources plus a sibling
  `dashboard/manifest.json` (paths, content types, SHA-256 per file; integrity only, never HTTP caching). With no
  assets embedded the dashboard answers 503. `src/Ghcp/Features/DashboardShell/` does not exist;
  `docs/design/slice-map.md:166` lists `DashboardShell/` with `DashboardAssetEndpoint`/`DashboardAssetIndex` as planned
  (canonical implementation names `DashboardShellEndpoint`/`DashboardShellHandler` per R6; Section G updates the map).
- **Dashboard APIs and guard exist; no shell routes.** `src/Ghcp/Hosting/GhcpEndpointMap.cs:42-47` maps only
  `DashboardOverview/Requests/Models/Behavior/Accounts/Refresh` endpoints, no `/dashboard`. Guard pieces:
  `DashboardAccessGuard/DashboardBaseHeaders.cs:6-21` (five base headers), `DashboardAccessGuardFilter.cs:13-69`
  (peer/host/`Sec-Fetch-Site`/Origin + mutation Content-Type), `DashboardErrorResponses.cs:14-40` (forbidden/error/
  JSON helpers). `src/Ghcp/Features/LoopbackCors/LoopbackCorsPolicy.cs:23-24` protects `/dashboard*`;
  `src/Ghcp/Features/RequestActivity/RequestEndpointClassifier.cs:51` excludes dashboard routes from request
  activity/logging; unknown paths reach `UnknownRouteEndpoint` 404.
- **Contract export exists; TS generation does not.** 10 schema snapshots live in `contract/dashboard/*.schema.json`
  (account-authentication, account-routing, accounts, behavior, envelope, error, metadata-refresh, models, overview,
  requests). `tools/Ghcp.ContractExport` and `.harness/UiContract.fs` (`ui-contract [--check] [--dir <path>]`, 71
  lines) compare schemas byte-for-byte. `tests/Ghcp.CodecTests/DashboardContractExportTests.cs:372-459`
  (`CheckModeFailsOnDrift`) asserts `ui/` is absent and scans `UiContract.fs` for no `pnpm`/`node_modules`/`ui/`; that
  assertion is specific to 0016c and must be updated here.
- **Harness `ui`/`ui-e2e` are documented but absent.** `docs/design/harness-and-ci.md:29` (`smoke --require-ui`),
  `:63` (`ui [--check]`), `:64` (`ui-contract`; 0017a adds TS generation): no `Ui.fs`, no `ui` command in
  `.harness/Cli.fs`/`CliUsage.fs`, `Gate.fs:99-101,247-255` has `ui-contract` in the `guards` group, groups list at
  `Gate.fs:124` is `all|build|guards|tests`; no `ui` group. `SelfTest.fs:702` registers `ui-contract.drift`.
  `Publish.fs:127-128` reports `uiEmbedded = Directory.Exists(artifacts/ui)`; `CliRuns.fs:140` prints it.
- **Startup banner lacks `Dashboard`.** `Features/StartCommand/StartupBanner.cs:23-42` emits `ghcp vX`, Account,
  Endpoint, Local Proxy, Fallbacks; `StartupBannerInput.cs:5-10` has no dashboard URL; `StartCommand.cs:682-716`
  builds the input. Exact banner bytes are pinned in `tests/Ghcp.CodecTests/StartupBannerTests.cs:20-66`,
  `tests/Ghcp.HostTests/BannerDrainTests.cs:31-75`, and `.harness/SmokeSupport.fs:321-346`; all need the new line.
  Reference `src/cli/startup-banner.ts:18-23` inserts `Dashboard` between `Endpoint` and `Local Proxy` and forces
  host `127.0.0.1`.
- **Guard constraints on new files.** `.harness/FileTypeGuard.fs:14-65` bans `.sh/.ps1/.mjs/.cjs/.js`, bans tracked
  `ui/dist/`, ignores `node_modules`/`artifacts`; `.harness/LocGuard.fs:18-21` counts `.ts`/`.svelte`/`.css` (excluding
  `*.generated.ts`); `.harness/LockfileGuard.fs:427-434` requires `ui/pnpm-lock.yaml` when `ui/package.json` exists and
  has a temporary `.npmrc` waiver until 0002f; `.harness/NamingGuard.fs` has R1-R7 but no R8 `ui` pass (slice-map
  line 390 lists it). `.harness/UiContract.fs` has no pnpm; `ui-contract` capability classification is `guards`.
- **CI has no UI job or artifact.** `.github/workflows/ci.yml` jobs: `guards` (:24), `tier1` (:104, matrix
  win-x64/linux-x64), `egress-deny` (:289), `tier2` (:354, linux-arm64/win-arm64, `continue-on-error: true`);
  `tier1` publishes at :149, runs `gate --group tests` at :163, and adds evidence capture steps through :246 (last is
  0015); smoke is run through gate tests with no `--require-ui`. No `.github/workflows` step installs Node/pnpm.
  `docs/design/harness-and-ci.md:897-898,919,939-943,984` already describes the planned `ui` job, artifact download
  and `smoke --require-ui`.
- **Security pins.** `docs/design/security.md:189-205`: guarded loopback dashboard; five base headers on every
  dashboard response; CSP only on the two HTML responses (shell + 503 not-built page); assets/API carry no CSP; no
  ETag; precompressed variants chosen by `Accept-Encoding`.

## Reference map (pinned `ee0b3d56`; ghc-proxy reference only)

- `src/routes/dashboard/route.ts:33-45` — `DASHBOARD_CSP` exact join; `:47-53` — `BASE_HEADERS` five entries;
  `:146-152` — `GET /dashboard` shell with CSP; `:342-351` — exact asset routes
  `/dashboard/assets/app.js`, `/dashboard/assets/app.css`, `/dashboard/theme-init.js` (typos 404); `:356-425` —
  access guard; `:428-440` — asset response (base headers, content type, optional CSP; ghc-proxy serves identity
  only; ghcp adds precompression per security.md); `:442-455` — 503 not-built HTML (`Dashboard not built`, base+CSP);
  `:458-483` — API JSON envelope and error shape (asset 503 uses the JSON error envelope with base headers, no CSP).
- `src/routes/dashboard/embedded-ui.ts:1-59` — four logical paths (`/dashboard/index.html`, `/dashboard/assets/app.js`,
  `/dashboard/assets/app.css`, `/dashboard/theme-init.js`), content types (`text/html; charset=utf-8`,
  `text/javascript; charset=utf-8`, `text/css; charset=utf-8`, `text/javascript; charset=utf-8`),
  load-or-undefined semantics.
- `scripts/build-ui.ts:18-95` — content-type map; JS gzip budget soft `58_200` / hard `60_500` (app.js + theme-init.js),
  CSS soft `12_000` / hard `20_000`; output set check rejects missing/extra files; policy self-test; Vite build.
- `scripts/lib/ui-policy.ts` (507 lines) — CSP-compatible output checks using jsdom + TypeScript AST (no inline scripts,
  no inline styles, no `eval`/`new Function`, no external origins); ghcp implements the same checks in TS tooling.
- `ui/index.html` (36 lines) — loads `/dashboard/theme-init.js` synchronously in `<head>` before the module script;
  `ui/public/theme-init.js` (17 lines) — localStorage key `ghc-proxy-dashboard-theme` (ghcp key
  `ghcp-dashboard-theme`, delta), resolves `data-theme`/`data-theme-pref` before first paint, defaults dark.
- `ui/src/lib/router.svelte.ts` (147 lines) — `VIEWS`, `VIEW_LABEL`, `PARAM_RULES` (overview `section: quota`),
  `parseHash`/`buildHash`/`replaceParams`/`startRouter`, unknown-view replace without history entry, title
  `<Label> · ghc-proxy` (ghcp: `ghcp`), focus heading on view entry, one-shot `section` rewrite.
- `ui/src/lib/poller.svelte.ts` (290 lines) — `LIVE_INTERVAL_MS = 2000`; priority `selected > all > metadata`;
  single global lock + one pending slot; connection states `connecting|connected|reconnecting|lost|blocked`;
  403/421 blocked with server message; network failure or 2nd consecutive failure lost; live tick drops when
  Live off / tab hidden / lock held; initial load settles all scopes; metadata refresh bodyless POST then reload;
  restart detection clears samples. ghc-proxy scopes `overview|accounts|models|behavior|requests`; 0017a implements
  `overview|accounts` + `metadata`, 0017b adds `requests`, 0018 adds `models|behavior`.
- `ui/src/lib/store.svelte.ts` (169 lines) — `DataScope`, `SCOPE_LABEL`, `Fault`, connection state, `ThemePref`,
  last-known payloads, `faults`, sample ring (`first` + list), `announce` (250 ms coalescing), `metadataUnavailableReason`
  (`Needs named accounts` / `Account management is unavailable for this process`), `toggleLive`.
- `ui/src/lib/theme.ts` (41 lines) — reads `data-theme-pref` resolved by init, `setThemePref` (system removes key,
  light/dark store value), `followSystemTheme`; `shortcuts.ts` (58 lines) — `1-5` view keys, `/` filter, `l` live,
  `?` help; guards modifiers, editable targets and open dialogs; key `ghc-proxy-dashboard-shortcuts` (ghcp:
  `ghcp-dashboard-shortcuts`); `tone.ts` (54 lines) — tone whitelist, unknown -> hollow, `statusText` replaces `_`
  with space, `quotaTone` <=5 bad / <=20 warn / else ok, `httpTone`.
- `ui/src/lib/insights.ts` (335 lines) — connection issues C1/C2, scope faults F1 (`F1:<scope>`) / F2 metadata,
  health rules H1-H3, quota Q1-Q4, request rules R1-R5, account A1, restart P1, ordering bad -> warn -> info,
  `worstTone`, `summarySentence`; `samples.ts` — ring sample derivation/restart detection; `format.ts` — duration,
  number, percent, clock/date, relative time.
- `ui/src/views/Overview.svelte` (93 lines) + `ui/src/views/overview/{Cluster,QuotaPanel,AuthPanel}.svelte`
  (306 lines total for Overview): header/summary sentence, issues summary/popover trigger, Cluster 6 tiles (Uptime,
  Active, Completed, Failed, Aborted, Queue) + derived strip (Throughput, Failure rate, Premium used), Quota panel
  (3 pools, meters, stale/not-applicable/unavailable states), Authentication table (GitHub/Copilot or M365 rows,
  Accounts row), stale tags, skeleton/empty states; `#/requests?state=failed|active` links are rendered only once
  the Requests view exists (0017b; in 0017a those tiles render as non-link tiles; no dead route).
  `ui/src/shell/*` (746 lines production shell source) — rail, top bar, live toggle, theme switch, connection strip, issues
  button/popover, shortcuts dialog, announcer, context bar (account), refresh metadata button; `ui/src/components/*`
  (19 Svelte primitives, ~409 lines) shared design system.
- `ui/src/**/*.test.ts` (27 reference test files, ~4,062 lines total; 0017a implements the shell/Overview subset)
  are behavioural pins for formatting, router, poller, theme, shortcuts, insights, samples, components, shell and
  Overview; `docs/design/dashboard-observability.md:70-120`
  (browser state, theme), `:338-402` (serving, budgets, headers).

## Scope

### A. `DashboardShell` slice, embedding and startup banner (Host + Codec)

- New slice `src/Ghcp/Features/DashboardShell/`:
  - `DashboardShellEndpoint.cs`: `Map(IEndpointRouteBuilder)` registers `GET /dashboard`, `GET /dashboard/assets/app.js`,
    `GET /dashboard/assets/app.css`, `GET /dashboard/theme-init.js`, each with `DashboardAccessGuardFilter`; no
    wildcard (unknown `/dashboard/*` falls through to the existing 404). Wire into `GhcpEndpointMap.cs` after the API
    routes (guard/base-header order unchanged).
  - `DashboardShellHandler.cs`: loads index asset for `/dashboard`; returns HTML 200 with CSP + base headers; serves
    fixed assets 200 with base headers and precompressed variant selected from `Accept-Encoding` (`br` preferred,
    then `gzip`, else identity; `q=0` disables that coding); `Content-Encoding` set only for encoded variants;
    `Vary: Accept-Encoding` on the four built assets; no CSP/ETag/Last-Modified on assets; unknown/missing asset
    name within registered route impossible. When no UI is embedded: `/dashboard` returns 503 HTML
    `<!doctype html>…<title>Dashboard not built</title>…<h1>Dashboard not built</h1><p>Run <code>dotnet fsi build.fsx -- ui</code> to build the Dashboard in a source checkout.</p>…`
    with base headers + CSP; the three asset routes return 503 JSON error envelope
    `{"error":{"message":"Dashboard UI is not built.","type":"invalid_request_error"}}` with base headers only, matching
    ghc-proxy `route.ts:442-455,458-483`. Never writes files, never reflects request input into HTML.
  - `DashboardAssetIndex.cs`: accepts `Assembly` (enumerates manifest resource names under `dashboard/`) or an
    explicit resource-stream map for Host tests; loads sibling `dashboard/manifest.json` schema 1; validates exact
    four-file set, content types, declared lengths and SHA-256 of raw/br/gzip bytes at startup; mismatch or malformed
    manifest is a controlled startup `InvalidOperationException` (not a 500 per request); missing entire embedded set is
    `DashboardShellHandler`'s 503 path (not an index error). Manifest schema:
    `{ "schema": 1, "files": [ { "path": "/dashboard/index.html" | "/dashboard/assets/app.js" |
    "/dashboard/assets/app.css" | "/dashboard/theme-init.js", "contentType": "…", "rawSha256": "<64 lowercase hex>",
    "rawBytes": N, "brSha256": "…", "brBytes": N, "gzipSha256": "…", "gzipBytes": N } ] }` sorted in that fixed
    order; manifest is never served and never drives HTTP caching (`no-store`).
  - `DashboardShellAsset.cs`: immutable per-asset record; no mutable buffers; response writes the
    selected embedded `ReadOnlyMemory<byte>` (no per-request recompression, no allocation of the payload).
- `src/Ghcp/Hosting/GhcpApplication.cs`: register singleton `DashboardAssetIndex` built from the ghcp assembly
  resources; `DashboardShellHandler` takes it (and `DashboardShellEndpoint.Map` resolves via DI); Host tests can construct
  the handler with an injected index without touching shipped resources. `GhcpEndpointMap.cs` maps shell routes.
- `src/Ghcp/Ghcp.csproj`: conditional `EmbeddedResource Include="$(MSBuildThisFileDirectory)../../artifacts/ui/**/*"`
  (exact MSBuild item follows aot-and-dependencies line 13) with
  `LogicalName="dashboard/%(RecursiveDir)%(Filename)%(Extension)"` when `artifacts/ui/manifest.json` exists. A clean
  build with no `artifacts/ui` compiles and publishes (no-UI 503 path). Embedded bytes are RID-independent and included
  in every AOT publish (tier 1 + tier 2).
- Startup banner: `StartupBannerInput` gains `DashboardUrl`; `StartupBanner.Render` inserts `Info("Dashboard", input.DashboardUrl, color)`
  between Endpoint and Local Proxy; `StartCommand.WriteBanner` derives `new Uri(new Uri(localProxy), "/dashboard")`
  with host `127.0.0.1` (preserve port and scheme; reference `startup-banner.ts:18-23`). No other banner change.
- Config/env: **no new CLI flag, `config.json` key or `GHCP_*` environment variable**; UI presence is a build artifact
  property. Optional test injection is DI-only.

### B. Frontend toolchain, contract TS generation and `ui` harness

- `ui/` tree (TS/Svelte; F# owns orchestration):
  - `ui/package.json` (`packageManager` + exact versions per aot-and-dependencies: svelte 5.x, vite,
    `@sveltejs/vite-plugin-svelte`, typescript, svelte-check, vitest, `@testing-library/svelte`, `@testing-library/user-event`,
    jsdom, `json-schema-to-typescript`, `@types/node`, `@playwright/test`), `ui/pnpm-lock.yaml` committed, no `.npmrc` committed
    (if a local feed workaround is ever needed, it is git-ignored and uncommitted; `.npmrc` waiver in LockfileGuard
    stays until 0002f). No `.js/.mjs/.cjs/.sh/.ps1` files tracked; `ui/tsconfig.json`, `ui/vite.config.ts` (inline
    `svelte({ compilerOptions })`, no `svelte.config.js`), `ui/vitest.config.ts` (jsdom), `ui/playwright.config.ts`
    (0017b), `ui/tsconfig.e2e.json` if needed.
  - `ui/src/lib/contract.generated.ts`: generated **types only** by `ui/scripts/generate-contract.ts` from the 10
    frozen 0016c schemas (no schema or title edits), deterministic header
    `// Generated by build.fsx ui-contract. Do not edit.`, LF, schema files sorted by name. Root interface names come
    from a fixed file-stem-to-type table (programmatic `json-schema-to-typescript` `compile(schema, rootName)`):
    `dashboard-envelope` -> `DashboardEnvelope`, `dashboard-error` -> `DashboardErrorBody`, `dashboard-overview` ->
    `DashboardOverviewResponse`, `dashboard-requests` -> `RequestsResponse`, `dashboard-models` ->
    `DashboardModelsResponse`, `dashboard-behavior` -> `BehaviorResponse`, `dashboard-accounts` ->
    `DashboardAccountsResponse`, `dashboard-account-authentication` -> `DashboardAccountAuthenticationResponse`,
    `dashboard-account-routing` -> `DashboardRoutingSummaryResponse`, `dashboard-metadata-refresh` ->
    `MetadataRefreshResponse` (the same root names as `DashboardContractCatalog`). `$defs` request bodies from
    `dashboard-accounts` are emitted as `AddAccountBody`, `BootstrapRoutingBody`, `SetDefaultAccountBody`. The
    generator appends three derived aliases (generated, not hand-written API types) by indexed access:
    `export type DashboardQuota = DashboardOverviewResponse['quota']`,
    `export type DashboardQuotaDetail = NonNullable<DashboardQuota['chat']>`,
    `export type ObservedRequest = RequestsResponse['active'][number]`. `ui/tsconfig.json` path alias `@contract`
    -> this file. No hand-written API/response/request types anywhere in `ui/src`; only view-local UI state types.
  - `ui/src/lib/api.ts`: thin fetch client over generated types; 0017a exposes `overview()`, `accounts()`,
    `refreshMetadata()` (`POST /dashboard/api/refresh`, no `Content-Type` needed; `Accept: application/json`); parses
    the JSON error envelope into `ApiError { status, message }`; same-origin relative `/dashboard/api/...` only, no
    tokens/credentials, `cache: 'no-store'`. 0017b adds `requests()`; 0018/0020 add the remaining endpoints as their
    views land (no dead methods).
  - `ui/index.html` + `ui/src/theme-init.ts` (entry emitted at `/dashboard/theme-init.js`) + `ui/src/main.ts` entry;
    Vite output set must be exactly `ui/dist/{index.html,assets/app.js,assets/app.css,theme-init.js}` (no source maps,
    no extra chunks, no `.js` in src); build policy script checks HTML/JS/CSS with TypeScript AST/HTML+CSS parsers for
    CSP compatibility (external scripts/styles only, no `eval`/`new Function`, no inline handlers/styles, no external
    origins, `theme-init.js` referenced synchronously in `<head>` before CSS/module script).
  - `ui/scripts/build-policy.ts` (TS, invoked by `ui` harness before compression): runs the CSP policy self-test and
    policy checks on built output; fails with a named file/reason; no regex scraping of JS/HTML to decide policy.
- `ui-contract` extension: `ui-contract [--check] [--dir <path>] [--ts <path>]`:
  - `--dir` still targets the schema snapshot directory default `contract/dashboard`; `--ts` targets generated TS
    default `ui/src/lib/contract.generated.ts` (both paths relative to repo root; `--ts` is the drift-test seam).
  - `ui/scripts/generate-contract.ts` (Node 24 native TS stripping; no `.js`): accepts `--schema-dir <path> --out
    <path>`, reads exactly the 10 schema files, calls `json-schema-to-typescript`'s `compile(schema, rootName)` with
    the fixed table above, emits the derived aliases, and writes deterministic UTF-8/LF output. Programmatic
    invocation is required because the CLI derives root names from the frozen file-stem titles
    (`DashboardContractSchemaExporter.cs:65`), which do not carry the view type names.
  - Non-check mode writes schemas via `tools/Ghcp.ContractExport` (unchanged) and runs
    `pnpm --dir ui run contract:types -- --schema-dir <schema dir> --out <resolved --ts path>` (requires the standalone `pnpm` executable
    on PATH and installed `ui/node_modules`; controlled exit 1 with install guidance when absent, including when only
    the npm `pnpm.cmd` shim exists on Windows).
  - `--check` compares schemas byte-for-byte and regenerates TS into a temp file, comparing against `--ts`; failures
    name every drifted path (relative path per line). No writes under `--check`. Schema-only callers (`--dir` temp,
    canonical TS present/matching) keep the 0016c stdout contract (`<path>\n` per drifted schema) so
    `ui-contract.drift` can test schema drift and TS drift separately. Missing TS target in `--check` is reported as
    the TS path.
- `build.fsx ui [--check]` (`.harness/Ui.fs`, canonical row updated): invokes the standalone `pnpm` executable via
  `Proc` (`pnpm install --frozen-lockfile`), policy
  preflight, `pnpm build`, `pnpm test` (Vitest JSON reporter, fail on any failure), `pnpm exec svelte-check` (0 errors
  and 0 warnings), verifies exact four-file dist set, checks gzip budgets (JS hard `60_500`, soft `58_200` warning;
  CSS hard `20_000`, soft `12_000` warning), precompresses with BCL `BrotliStream` quality 11 and `GZipStream`
  optimal level 9 (no Node compression, no per-request work), writes `manifest.json` schema 1 and 13 files total
  under `artifacts/ui/`: 4 raw + 4 `.br` + 4 `.gz` + `manifest.json`, all SHA-256 precomputed. `ui` (no flag) writes
  `artifacts/ui/`; `ui --check` performs the same build/validation in a temp directory and writes neither
  `artifacts/ui/` nor tracked files (local/CI gate mode). Missing standalone `pnpm`/Node is a controlled non-zero
  failure naming the required toolchain; CI installs Node 24 LTS (exact version pinned in workflow + `ui/package.json`
  engines and recorded in aot-and-dependencies) and `pnpm` with `pnpm/action-setup` `standalone: true` (native
  `pnpm`/`pnpm.exe`; `Proc` is `UseShellExecute=false` and does not resolve Windows `.cmd` shims), tests never
  download packages.

### C. Shell and Overview UI (0017a view set)

- `ui/src/lib/router.svelte.ts`: `VIEWS = ['overview']` in 0017a (`requests` added 0017b, `accounts|models|behavior`
  0018); `VIEW_LABEL.overview = 'Overview'`; `PARAM_RULES.overview = { section: value => value === 'quota' }`;
  `parseHash` on `/dashboard` (empty or `#/` -> overview; unknown view -> replace `#/overview` without history entry;
  invalid params dropped); `buildHash` omits defaults/empty (`section=quota` kept; `section=other` dropped); title
  `Overview · ghcp`; view entry announces, focuses `#view-h1` (or section target `#quota-h` for `section=quota`);
  one-shot `section` drop via replaceState; `revisit` handles same-hash navigation; `replaceParams` merges without
  history or load.
- `ui/src/lib/store.svelte.ts`, `samples.ts`, `format.ts`, `tone.ts`, `insights.ts`, `shortcuts.ts`, `theme.ts`:
  state/helpers as reference, product strings `ghcp` (brand delta), storage keys `ghcp-dashboard-theme`,
  `ghcp-dashboard-shortcuts`; issue rules C1/C2, F1/F2, H1-H3, Q1-Q4, R1-R5, A1, P1 with M365 availability inputs
  absent until 0020 (m365 degraded falls back to generic body; "Open M365 settings" link deferred to 0020); live
  pause is memory-only; shortcut keys in 0017a: `1` -> overview, `/` -> focus Requests filter only when Requests
  exists (0017a returns filter action only when a filter target is rendered; `l`, `?` active; `2-5` ignored until
  their views exist); no shortcut refreshes/probes/mutates.
- `ui/src/lib/poller.svelte.ts`: `LIVE_INTERVAL_MS = 2000`; 0017a scopes `overview|accounts` + `metadata`;
  `LIVE_SCOPES` overview -> overview (accounts only when Accounts exists in 0018); initial `loadAllViews` settles
  overview + accounts; one lock + pending slot (`selected > all > metadata`); each scope commits independently and
  raises/clears `faults[scope]`; 403/421 from overview -> blocked with status/message; non-HTTP or 2nd consecutive
  overview failure -> lost; first transient -> reconnecting; restored announces; restart detection resets samples and
  sets `restartedAt`; `refreshMetadata` bodyless POST then reload all; `startPolling` initial load + interval +
  visibility listener; hidden tab skips live tick; no M365 call in 0017a (`loadAccounts` stops at accounts).
- Shell (`ui/src/shell/`): rail with Overview (and brand/theme/live controls), top bar (view title, context bar
  account name, refresh metadata button disabled with reason when unavailable, issues button/badge worst tone),
  connection strip (connecting/connected/reconnecting/lost/blocked + retry), issues popover (dismiss P1, retry
  actions per scope, refresh retry, links only to existing views), shortcuts dialog, theme switch
  (System/Light/Dark), live toggle, polite announcer region (`aria-live`), mobile/responsive rail behavior, keyboard
  focus order and reduced-motion handling. All UI strings use `ghcp`, no `ghc-proxy` product name.
- Overview (`ui/src/views/Overview.svelte` + `ui/src/views/overview/{Cluster,QuotaPanel,AuthPanel}.svelte`):
  summary sentence (`summarySentence`), issue summary/all-clear; Cluster 6 tiles and derived strip from samples
  (collecting/empty states, stale tag, live-paused note, non-link tiles in 0017a until Requests exists); Quota panel
  (Premium/Chat/Completions, unlimited/limited meters, not applicable/unavailable/no data/stale, reset/plan/fetched
  details); Authentication table (GitHub + Copilot rows or M365 row when overview reports `upstream: 'm365'`, Accounts
  summary row); loading skeletons, aria labels, `data-label` reflow.
- Shared components `ui/src/components/*.svelte` (19 primitives: CodeBlock, ConfirmDialog, EmptyState, FaultStrip,
  Icon, IssueRow, Kv, Lamp, Meter, MicroBars, Nil, Panel, ReasonButton, Segmented, Skeleton, Sparkline, StatusText, Tag,
  ViewHeader) and global CSS (`ui/src/styles.css` or `ui/src/styles/*.css` with tokens, dark/light variables, high
  contrast, focus-visible, reduced-motion; no inline styles, no external fonts/CDNs). `Icon.svelte` uses inline SVG
  markup (allowed by CSP, no external asset).
- No Accounts/Models/Behavior/Requests views or M365 panel in 0017a; no unimplemented rail entries or dead links.

### D. Harness `ui` group, smoke `--require-ui`, CI and Naming R8

- `.harness/Ghcp.Harness.fsproj` + `.harness/All.fsx`: add `Ui.fs` and `SmokeDashboardUi.fs`; `Smoke.fs` calls
  `SmokeDashboardUi.run root ghcp.Executable results` after `SmokeDashboardRefresh.run` (existing order kept).
- `.harness/Cli.fs`/`CliUsage.fs`: add `ui [--check]`; extend `ui-contract` args with `--ts`; update usage/help rows;
  add `--require-ui` to `parseSmoke`/`SmokeCommand` and its dispatch (`.harness/Cli.fs:169-180` rejects it with
  exit 2 today; `SmokeCommand` carries `RequireUi: bool` into `Smoke.run`/`Gate` smoke invocation); exit 2 on bad
  args; `build.fsx list` output updated.
- `.harness/Gate.fs`: add group `ui`; move `ui-contract` check from `guards` to `ui` with title covering schemas + TS
  and detail from its output; add `ui` check invoking `Ui.run root check=true` with detail reporting artifact-free
  validation of the exact 4 dist files, budgets and 13-file manifest in temp. Gate `ui` group contains exactly
  `ui` and `ui-contract`; `gate --group all` includes `ui`; `gate --group guards` runs `self-test` (including
  `ui-contract.drift`, which now needs Node/pnpm + installed `ui/node_modules`) but no longer runs `ui-contract`
  directly (0016c docs updated). `smoke` check in `Gate.fs`: pass `--require-ui` when `Publish.uiEmbedded root` is
  true (tier-1 and egress-deny gate-tests assert the embedded UI after downloading the artifact), unchanged without
  artifacts. `groups` list header/docs updated.
- `SmokeDashboardUi.fs` two checks, added only when `--require-ui` is set (without it existing smoke output/checks are
  unchanged; local unbuilt smokes still pass):
  1. `Goal 0017a dashboard UI shell and assets`: `GET /dashboard` and the three fixed assets with
     `Accept-Encoding: br, gzip`, `gzip`, and identity; compare response bytes to `artifacts/ui` (raw/br/gz) and
     SHA-256; check `Content-Encoding`, `Content-Type`, `Vary: Accept-Encoding` on assets, the five base headers on
     every response, exact CSP on HTML only (shell), no CSP on assets, no `ETag`/`Last-Modified`, `Cache-Control:
     no-store`; shell status 200. Unknown asset path `/dashboard/assets/nope.js` -> 404 without base headers (unknown
     route). (Manifest validation is covered by Codec/Host tests; smoke confirms binary bytes match built artifact.)
  2. `Goal 0017a dashboard access guard on shell and assets`: loopback GET succeeds; `Origin: http://evil.example`
     -> 403 JSON; `Sec-Fetch-Site: cross-site` -> 403 JSON; `Host: example.com` -> 403 JSON; each 403 carries the
     five base headers and no CSP; unknown asset path -> 404.
- `SmokeSupport.fs:331-337` banner array adds `"  Dashboard   http://127.0.0.1:<port>/dashboard"` between Endpoint and
  Local Proxy; `StartupBannerTests`/`BannerDrainTests` expectations updated identically; `complete()` marker stays
  claude-haiku line. Banner URL uses the actual bound port and always `127.0.0.1`.
- `.harness/NamingGuard.fs`: add R8 UI pass (slice-map R8): every `.svelte` file basename is PascalCase and unique
  across `ui/src`; one component per file; files under `ui/src/lib`, `ui/src/shell`, `ui/src/views`, `ui/scripts` are
  kebab/Pascal per their kind as pinned by the guard's own docs/tests; `ui/src/lib/contract.generated.ts` excluded as
  generated; `ui/src/theme-init.ts` allowed top-level entry. Guard passes on this tree; no waiver.
- CI `.github/workflows/ci.yml`:
  - New `ui` job (ubuntu, needs none): checkout, setup Node 24 LTS (pinned action SHA + exact version), setup
    standalone pnpm (pinned action SHA, `standalone: true`, version from `packageManager`), `dotnet fsi build.fsx ui`
    (writes `artifacts/ui`), `dotnet fsi build.fsx ui-contract
    --check` (schemas + generated TS), upload artifact `ui` (`artifacts/ui/`, retention 7 days,
    `if-no-files-found: error`). Assert `git status --porcelain` is clean after generation (checked by a harness
    command inside `ui`/`ui-contract --check`, not a shell scrape).
  - `guards` job gains Node 24 + standalone pnpm setup and `pnpm install --frozen-lockfile` in `ui/` before
    `Gate guards`, because `self-test` runs `ui-contract.drift` (schema + TS drift) and needs pnpm/`ui/node_modules`;
    this dependency is
    explicit in the workflow and documented in harness-and-ci.md. Local `gate --group guards`/`self-test` have the
    same prerequisite once `ui/` exists.
  - `tier1` (`needs: [guards, ui]`): download artifact `ui` to `artifacts` before `publish` (all matrix entries);
    `publish` embeds it; for the windows-only `Guard self-tests with pinned MSALRuntime` step add the same Node 24 +
    standalone pnpm setup + frozen install before `self-test` (the linux entry skips that step; standalone native
    `pnpm.exe` avoids the `UseShellExecute=false` `.cmd` shim failure); `gate --group tests --no-publish`
    smoke picks up `--require-ui` via `uiEmbedded` (no explicit flag needed in tier1).
  - `egress-deny` (`needs: [guards, ui]`): download artifact `ui` before `Publish with network`; network-namespace
    gate tests smoke sees embedded UI (`--require-ui`).
  - `tier2` (`needs: [ui]`): download artifact `ui` before `Publish AOT`; `smoke --no-publish --require-ui`.
    Tier2 stays `continue-on-error: true`; green tier2 proves embedding on arm64 too; no new blocking group.
  - `guards` job otherwise unchanged; workflow-guard rules updated for new pinned actions/jobs (exact pins, no write
    perms beyond existing; `ui` job `permissions: contents: read`).
  - Tier-1 capture step: `trx-counts --capture --trx artifacts/counts/0017a --thresholds
    docs/evidence/0017a-dashboard-ui-shell-overview/count-thresholds.json` after the 0015 capture step.
- `.harness/SelfTest.fs`: extend `ui-contract.drift` to test both schema drift (existing temp `--dir` copy; canonical
  TS untouched) and TS drift (copy canonical generated TS to temp, mutate, run `--check --ts <temp>`; expect non-zero
  naming temp path; repo `--check` stays 0); self-test case name/count unchanged (`ui-contract.drift` still one case).
  Both parts require the Node 24/standalone pnpm prerequisite stated in CI `guards`/windows self-test above.
- `.harness/analyzers/ScrapeBody.fs`, `.harness/SelfTestScrape.fs`: allow the literal executable `pnpm` only from
  `.harness/Ui.fs`, `.harness/UiContract.fs` and `.harness/UiE2e.fs` when passed to `Proc` capture/launch APIs
  (scoped like the `bun` forwarder; no shell/`cmd` allowlist, no `pnpm.cmd`). Add must-fail self-test fixtures:
  `scrape.process-pnpm-ui-harness` (allowed, no finding), `scrape.process-pnpm-outside-ui` and
  `scrape.process-pnpm-nonconstant` (both `SCRAPE.process`). Update docs parser-rule exception and any self-test
  count/probe manifest.

## Test cases and counts

### Codec (`tests/Ghcp.CodecTests/`, all `[Timeout(10_000)]`)

| Class | Cases | Pins |
|---|---:|---|
| `DashboardAssetIndexTests` | 8 | fixture manifest parses and validates raw/br/gzip SHA-256 and lengths; missing file; extra file; unsupported schema; content-type mismatch; hash mismatch (raw/br/gzip) fails controlled; resource path mapping (`dashboard/` prefix + `.br`/`.gz` suffix); manifest validated without serving it |
| `DashboardShellThresholdsTests` | 1 | `docs/evidence/0017a-dashboard-ui-shell-overview/count-thresholds.json` and `ui-counts.json` equal probe oracles entry-for-entry (TUnit classes + 15 Vitest suites) |
| `DashboardShellMutationPlanTests` | 1 | mutation descriptors `s01..s05` schema 2, unique ids, proof names/citations match red logs, red/green logs present and complete (early return only while mutation logs are being authored; none by merge) |
| `DashboardShellProvenanceTests` | 2 | fixtures/probes manifests claim every fixture/probe/evidence file with SHA-256; cited smoke check names and built asset table (`asset-size.json`) match committed evidence and probes `check-generators`; `ui/src/lib/contract.generated.ts` root names and derived aliases exactly match the fixed table and the 10 schema file stems, and no schema snapshot differs from 0016c |
| `DashboardShellMatrixCoverageTests` | 1 | `scope-coverage.json` maps every 0017a scope (serving, tooling/contract TS, shell/Overview, CI/evidence) to test classes/Vitest suites/mutations/smoke checks and every parity row tag owned by 0017a |

Codec total: **13 cases** (8 + 1 + 1 + 2 + 1). Existing `StartupBannerTests` (11 cases: 7 facts +
`NoColorAndForceColorDecide` x4) is updated in place for
the `Dashboard` line; `CodecTestTimeoutPolicyTests` adds the five new classes.

### Host (`tests/Ghcp.HostTests/`, `[Timeout(10_000)]`, no TestHost)

| Class | Cases | Pins |
|---|---:|---|
| `DashboardShellRouteTests` | 12 | shell 200 HTML/CSP/base headers; three fixed assets 200 with content types; br/gzip/identity selection + byte equality + `Content-Encoding`/`Vary`; `q=0`/wildcard/unsupported encoding fallback; no CSP/ETag on assets; no-UI shell 503 HTML with base+CSP; no-UI assets 503 JSON envelope base only; unknown `/dashboard/assets/nope.js` 404; guard rejects foreign Origin with base headers/no CSP; guard rejects cross-site `Sec-Fetch-Site`; guard rejects non-loopback Host; `/dashboard` requests excluded from RequestActivity/log capture |
| `DashboardStartupBannerTests` | 1 | real `StartCommand` bound banner contains `Dashboard   http://127.0.0.1:<bound-port>/dashboard` between Endpoint and Local Proxy even when `--host 0.0.0.0` (no IPv6 `::` bind in Host tests; environment-dependent under egress-deny); existing banner order/bytes otherwise unchanged |

Host total: **13 cases** (12 + 1). Existing `BannerDrainTests` (8 cases) updated in place; `HostTestTimeoutPolicyTests`
adds both new classes. Real UI embed is verified by smoke (`--require-ui`), not by a Host test forging assembly
resources; `DashboardShellRouteTests` injects an in-memory `DashboardAssetIndex` and a no-UI index.

### Vitest (`ui/`, counted in `ui-counts.json`; thresholds are minimums; total **15 suites / 102 cases**)

| Suite | Cases | Composition |
|---|---:|---|
| `ui/src/lib/router.test.ts` | 7 | empty/`#/` overview, unknown view replace, param keep/drop, buildHash defaults, title/announce/focus, one-shot section, revisit/replaceParams |
| `ui/src/lib/poller.test.ts` | 10 | initial load/faults, live interval 2000, lock coalescing + priority, live off/hidden/lock drop, retry scope, metadata refresh success/partial/unavailable/unavailable-reason, connection transitions (connected/reconnecting/lost/blocked 403/421/restored), restart sample reset, visibility/pause |
| `ui/src/lib/theme.test.ts` | 4 | init pref read, set system/light/dark key handling, data-theme apply, followSystem change when system only |
| `ui/src/theme-init.test.ts` | 3 | stored light/dark before first paint, system preference match, storage failure falls back to system |
| `ui/src/lib/shortcuts.test.ts` | 6 | key mapping active views, modifier/editable/dialog guards, `/` filter only when available, `l` toggle, `?` help, persisted off switch |
| `ui/src/lib/insights.test.ts` | 14 | C1/C2, F1 per scope + F2, H1/H2/H3 (GitHub/M365 degraded), Q1/Q2/Q3/Q4, R1/R2/R3/R4/R5, A1/P1/dismiss, ordering bad-warn-info, worstTone/summarySentence |
| `ui/src/shell/shell.test.ts` | 10 | rail active item/only Overview, top bar account/title, live toggle + paused, theme switch, connection strip states/retry, issues popover worst tone/dismiss/retry, refresh metadata disabled reason, shortcuts dialog+announcer, responsive/mobile controls, no dead links |
| `ui/src/views/overview/overview.test.ts` | 14 | summary/all-clear/issues, cluster tiles missing->collecting->values, non-link tiles 0017a, derived strip, stale tag/paused note, quota 3 pools/unlimited/limited/not-applicable/unavailable/stale/no-data/details, auth GitHub/Copilot/accounts, auth M365 upstream row, skeletons/aria/reflow |
| `ui/src/components/components.test.ts` | 5 | Tag/Tone, Meter/Tag aria, Panel/ViewHeader headings, FaultStrip/EmptyState/Nil, CodeBlock/Kv/Segmented/Icon render |
| `ui/src/lib/api.test.ts` | 4 | overview/accounts success typed, error envelope -> ApiError status/message, network error message, refresh POST bodyless/same-origin/no-store |
| `ui/scripts/build-policy.test.ts` | 6 | policy self-test positive, inline script rejected, inline style/handler rejected, eval/Function rejected, external origin rejected, theme-init order/CSP-compatible HTML accepted |
| `ui/src/lib/format.test.ts` | 6 | duration, number, percent, clock/date, relative time, unknown/zero boundaries |
| `ui/src/lib/samples.test.ts` | 5 | sampleFrom, pushSample ring cap, throughput/premium used, spark/buckets, isRestart |
| `ui/src/lib/tone.test.ts` | 3 | tone whitelist/unknown hollow, statusText, quotaTone/httpTone boundaries (5/20/400/500) |
| `ui/src/shell/nav.test.ts` | 5 | view label/title, active rail state, issue badge tone, context account fallback, hash link target validity |

### Evidence, probes and mutations (0017a)

- Evidence layout: `docs/evidence/0017a-dashboard-ui-shell-overview.md` plus
  `docs/evidence/0017a-dashboard-ui-shell-overview/` containing:
  - `count-thresholds.json` (TUnit rows for the 5 new Codec + 2 new Host + 2 updated banner classes) and
    `ui-counts.json` (15 Vitest suites above); `probes/parse-dashboard-tables.ts` (Bun TS with mdast + GFM, matching
    the 0015/0016c probe convention; no regex scraping of Markdown) writes `probes/count-thresholds.oracle.json` and
    `probes/ui-counts.oracle.json`; `probes/check-generators.ts` + manifests under `probes/`.
  - `mutations/s01.json .. s05.json` schema 2 descriptors plus the red/green logs are **local or CI artifacts, not
    committed** (owner policy 2026-12-28, AGENTS.md mutation evidence). The mechanical proofs are the five named
    must-fail tests recorded in `probes/mutation-plan.json` and the evidence document's `## Mutation proofs` table
    (`not run` log cells), and `count-thresholds.json` covers every cited TRX class. `s04` is the harness proof
    `ui-contract.drift` via `self-test --filter ui-contract.drift --json <path>`.
  - `asset-size.json` (`{files:[{path, contentType, rawBytes, brBytes, gzipBytes, rawSha256, brSha256, gzipSha256}],
    totals:{rawBytes, brBytes, gzipBytes}}`) from built `artifacts/ui`; `binary-size.json` rows per measured RID
    (`win-x64`, `linux-x64`; `osx-arm64`/tier2 if published) with `baseBytes` (base commit without UI),
    `headNoUiBytes` (same commit, no `artifacts/ui`) and `headBytes`, `delta` — isolates embedded payload while
    showing shipped growth; `e2e` deferred to 0017b.
  - `fixtures.manifest.json` (Codec `Fixtures/DashboardShell/*`), `probes.manifest.json` (goal-table parser, policy
    oracle, generator checker), `scope-coverage.json`.
  - `base-red.json`: commands/exit codes/zero-match evidence on the implementation base commit.
- Base-red proof (on the implementation base commit; no UI code exists): new TUnit classes are absent;
  `dotnet fsi build.fsx -- test --filter "/*/*/<NewClass>/*"` exits 1 printing `0 cases matched filter '<glob>'`
  (`FilterOutcome.fs:15-17`; raw `dotnet test --treenode-filter` exit 8 is not the harness contract); `dotnet fsi
  build.fsx -- ui` exits 2 (unknown command); `ui-contract --check` (schemas) passes on base but
  generated TS absent -> the extended check fails red; new Vitest suites absent; `smoke --require-ui` exits 2
  (`unknown option: --require-ui`, parser added by 0017a); existing 0016c
  `DashboardContractExportTests.CheckModeFailsOnDrift` fails
  after 0017a adds `ui/` unless updated — expected base red is only the new-contract surface, existing suites green
  on base.
- Mutations (one per run, complete raw logs, schema 2 descriptors; proofs must fail only in the mutated run and pass
  when restored; v2 logs as above; TUnit proofs cite fully qualified test names and TRX logs; harness proofs cite
  `harness:<case>` and JSON logs):
  - `s01` asset variant selection: in `DashboardShellHandler.cs` choose identity bytes regardless of
    `Accept-Encoding`; proof `Ghcp.HostTests.DashboardShellRouteTests.AssetsServeIdentityBrotliAndGzipVariants`.
  - `s02` CSP omission: in `DashboardShellHandler.cs` omit the CSP header on the shell HTML; proof
    `Ghcp.HostTests.DashboardShellRouteTests.ShellServesEmbeddedHtmlWithCspAndBaseHeaders`.
  - `s03` manifest hash validation: in `DashboardAssetIndex.cs` accept a declared raw/br/gzip hash without comparing
    computed SHA-256; proof `Ghcp.CodecTests.DashboardAssetIndexTests.ManifestHashMismatchFails`.
  - `s04` TS drift skip: in `.harness/UiContract.fs` skip the `--ts` comparison in `--check`; proof
    `harness:ui-contract.drift` (`self-test --filter ui-contract.drift --json <path>`; red JSON has
    `cases[0].name = "ui-contract.drift"`, `passed: false`; green JSON `passed: true`).
  - `s05` startup banner: in `StartupBanner.cs` drop the `Dashboard` line; proof
    `Ghcp.CodecTests.StartupBannerTests.ColouredBannerMatchesConsolaBytes`.
- Smoke checks: `Goal 0017a dashboard UI shell and assets`, `Goal 0017a dashboard access guard on shell and assets`
  (both only under `--require-ui`; all CI tier-1, egress-deny via gate-tests, and tier-2 smokes run with UI embedded
  and required).

## Base-red proof

Base-red (implementation base commit):
- `dotnet fsi build.fsx -- ui-contract --check` -> extended TS step fails (missing `ui/src/lib/contract.generated.ts`).
- `dotnet fsi build.fsx -- ui` -> exit 2 unknown command; `dotnet fsi build.fsx -- test --filter
  "/*/*/DashboardAssetIndexTests/*"` -> exit 1 and stdout `0 cases matched filter '/*/*/DashboardAssetIndexTests/*'`
  (zero matches; `--filter` is forwarded to TUnit `--treenode-filter`, never VSTest syntax; harness maps unmatched to
  exit 1 via `FilterOutcome.fs:15-17`, pinned by `cli.zero-match-filter`).
- `dotnet fsi build.fsx -- smoke --require-ui` -> exit 2 `unknown option: --require-ui` on base (parser added by
  0017a; `/dashboard` is not mapped yet, so after adding the flag the serving check fails too).
- Record commands/exit codes in `base-red.json`.

## Mechanical Done-when

Done when (implementation PR, after last edit):
1. `dotnet fsi build.fsx -- gate --group build` and `-- gate --group guards` pass (ui-contract now in `ui` group;
   Naming R8 passes; 0016c `CheckModeFailsOnDrift` updated).
2. `dotnet fsi build.fsx -- ui --check` passes from clean tree (no `artifacts/ui` writes), then
   `dotnet fsi build.fsx -- ui && dotnet fsi build.fsx -- ui-contract --check && git status --porcelain` is clean
   (only ignored `artifacts/`/`ui/node_modules` may exist); `artifacts/ui` has exactly 13 files; gzip budgets pass
   (hard fail, soft warnings recorded); `svelte-check` 0 warnings; Vitest >= 102 cases across 15 suites.
3. Targeted TUnit runs pass: `dotnet fsi build.fsx -- test --filter "/*/*/DashboardAssetIndexTests/*"` (8),
   `--filter "/*/*/DashboardShell*/*"` (4 Codec judging classes / 5 cases + 12 Host route), `--filter
   "/*/*/DashboardStartupBannerTests/*"` (1), `--filter "/*/*/StartupBannerTests/*"` and `--filter
   "/*/*/BannerDrainTests/*"` (updated banners, counts unchanged); `dotnet fsi build.fsx -- test` and `test --aot`
   are green at the join (new 13 Codec + 13 Host).
4. `dotnet fsi build.fsx -- self-test --filter ui-contract.drift` prints PASS (schema + TS drift); full self-test
   green; `naming-guard`, `filetype-guard`, `loc-guard`, `lockfile-guard` green.
5. `dotnet fsi build.fsx -- publish` (with `artifacts/ui`) reports `ui embedded: true` on the host RID and
   `dependency-guard --binaries` passes; `dotnet fsi build.fsx -- smoke --no-publish --require-ui` passes the two
   0017a checks; `dotnet fsi build.fsx -- smoke --no-publish` without UI built still passes (503 path; no UI checks).
   CI `ui` job, tier-1 win-x64/linux-x64, egress-deny and tier-2 jobs all green with `artifacts/ui` embedded.
6. Evidence: `docs/evidence/0017a-dashboard-ui-shell-overview.md` + folder complete; the five `s01..s05` must-fail
   proofs recorded with `not run` logs (owner policy: generated descriptors/logs are not committed);
   `evidence-guard --json` findings `[]`; `trx-counts --capture` for 0017a green in CI; asset-size + binary-size rows
   filled; `scope-coverage.json` covers every 0017a row; `docs/design/*` Section G edits in the same PR; the
   implementation PR makes `Done` the first word of Status and goal table and appends the goal stem to
   `.harness/evidence-frozen.txt`.
7. `dotnet fsi build.fsx -- gate --group all` green; CI all jobs green (`ui`, `guards`, `tier1` win-x64/linux-x64,
   `egress-deny`, `tier2` linux-arm64/win-arm64). The live ruleset requires four contexts (`guards`, `tier1`
   win-x64, `tier1` linux-x64, `egress-deny`); `ui` and tier2 are CI jobs, not ruleset-required checks (owner rule:
   all jobs green before merge). No merge by the implementation agent.

Out of scope: Requests view, router route `requests`, Playwright/e2e, `ui-e2e` (0017b); Accounts/Models/Behavior
(0018); M365 panel (0020); any new dashboard API, mutation, config key or env var; refactoring the 0016a/b/c guard and
API handlers beyond registering shell routes.

## Size

**Honest size: ~12.0 h (band 11.0-13.0 h; point <= 12 h, no D19 waiver; upper band flagged for owner).** Lower bound
assumes the reference component/lib split snapshots cleanly; upper bound includes integration friction with
pnpm/policy/svelte-check, the contract generator and CI artifact wiring. P1-A/P1-C review fixes are budgeted in B/D
(+0.5 h over the earlier 11.5 h point). Split from 0017 (~18.5 h) keeps the point estimate at <= 12 h.

| Area | Work | Estimate |
|---|---|---:|
| A | `DashboardShell` slice, manifest/hash validation, variant selection/headers/CSP/503, csproj embedding, DI, startup banner line + updated banner pins | 2.5 h |
| B | `ui` package/configs (Node 24, standalone pnpm), Vite multi-entry output, theme-init, `ui/scripts/generate-contract.ts` root naming/aliases, `ui-contract --ts`, `Ui.fs` build/policy/budgets/precompression/manifest | 2.25 h |
| C | Shell + Overview + 19 shared primitives + store/router/poller/theme/shortcuts/insights/samples/format/tone/styles (reference ~2,900 lines TS/Svelte/CSS adapted, ghcp product naming) | 3.5 h |
| D | Harness `ui` group, Gate regrouping, smoke `--require-ui` + guard check, scrape-guard pnpm scope/self-tests, Naming R8, CI `ui` job + artifact wiring + 0017a capture, self-test TS drift | 1.75 h |
| E | 13 Codec + 13 Host cases, 15 Vitest suites/102 cases, fixtures/probes/evidence, 5 mutation runs/logs, asset/binary-size tables, docs | 2.0 h |
| | **Total** | **~12.0 h (11.0-13.0 h)** |

## Section G - Design-doc edits the implementation PR makes (same PR)

- **`docs/design.md`**: goal-table row 0017a becomes `Done` at merge; D7 stays visual language + dark/light toggle.
- **`docs/design/slice-map.md` + `.harness/slice-dependencies.txt`**: `DashboardShell` slice materialized with
  `DashboardShellEndpoint`, `DashboardShellHandler`, `DashboardAssetIndex`, `DashboardShellAsset`; edge
  `DashboardShell -> DashboardAccessGuard` only (guard filter/base headers/error helpers); no `DashboardShell ->
  RequestActivity` (excluded from activity/logs); no mutual edges. Mark R8 implemented.
- **`docs/design/aot-and-dependencies.md`**: update `Embedded UI` row with implemented manifest schema 1, exact
  four public paths, 13-file `artifacts/ui` layout, precompression (BCL br q11/gzip 9), budgets, and no-compile-time
  generation note; add `ui` exact dependency versions/Node/pnpm pins and CI actions; no new NuGet package; frontend
  packages remain pnpm-lockfile-pinned and dev-only; record `@types/node` dev-only for `ui/scripts/*.ts` type
  checking, Node 24 LTS exact version, and standalone `pnpm` (`pnpm/action-setup` `standalone: true`; Windows
  `.cmd` shim unsupported by `Proc`).
- **`docs/design/security.md`**: confirm shell/assets/503 headers, CSP exact, `Vary: Accept-Encoding`, br/gzip
  identity variant selection, no CSP/ETag on assets, no secrets in UI assets, UI served loopback only under the guard.
- **`docs/design/harness-and-ci.md`**: canonical rows `ui [--check]`, `ui-contract [--check] [--dir] [--ts]`,
  `smoke --require-ui` (two 0017a checks); gate groups `ui` (ui, ui-contract) removed from `guards`; CI `ui` job,
  artifact download to tier1/egress-deny/tier2, publish embed, 0017a capture step, tier2 `--require-ui`; 0017a section
  with evidence layout; parser-rule exception for scoped `pnpm` in UI harness files (line 1082-1084) and worker
  guidance line 1219 plus standalone pnpm prerequisite; `ui-e2e` remains 0017b.
- **`docs/design/parity-matrix.md`**: tags and the four UI deltas were added by the activation PR:
  `dashboard-ui-tooling`, `dashboard-ui-embedded-build`, `dashboard-ui-brand`, `dashboard-ui-e2e-harness` (all
  `bytes: none`). The implementation PR keeps exactly these IDs (no new delta rows); if wording needs tightening it
  updates the existing rows and keeps the parity-matrix hash refreshed in the three `0011a/b/c` probe manifests.
- **`docs/design/dashboard-ui.md`** (new, implementation PR): durable architecture for 0017b/0018/0020 — serving
  contract and asset manifest, build/policy pipeline, TS contract generation, shell/router/hash params/poller/theme/
  shortcuts/insights issue ids, component vocabulary, view ownership (0017a shell+Overview; 0017b Requests; 0018
  configure views; 0020 M365 panel), accessibility/theming rules, and test commands.

## Section H pins (every existing file this implementation edits, and why)

1. **Frozen evidence/goals untouched:** no edits to 0001-0016c goal files, evidence trees, mutation logs, thresholds,
  fixtures, `smoke-expected.json`, or 0016a/b/c tests except `DashboardContractExportTests.CheckModeFailsOnDrift`
   (below); `ui-contract.drift` stays one case (extend its behavior only); new scrape-guard self-test case names are
   limited to H.12.
2. **`src/Ghcp/Ghcp.csproj`**: conditional `EmbeddedResource` include for `artifacts/ui/**/*` with the documented
   `LogicalName`; no change to publish RIDs, AOT flags, lock files or package refs.
3. **`src/Ghcp/Hosting/GhcpApplication.cs`**: register `DashboardAssetIndex` singleton and `DashboardShellHandler`;
   `src/Ghcp/Hosting/GhcpEndpointMap.cs`: map shell routes; no guard/CORS/exclusion behavior change.
4. **`src/Ghcp/Features/StartCommand/StartupBanner.cs`, `StartupBannerInput.cs`, `StartCommand.cs`**: add `Dashboard`
   line/URL; no other banner text/color change; no new option.
5. **`tests/Ghcp.CodecTests/StartupBannerTests.cs`, `tests/Ghcp.HostTests/BannerDrainTests.cs`,
   `.harness/SmokeSupport.fs`**: update exact expected banner arrays for the new line (case counts unchanged);
   `Complete()` marker unchanged. `tests/Ghcp.CodecTests/CodecTestTimeoutPolicyTests.cs` and
   `tests/Ghcp.HostTests/HostTestTimeoutPolicyTests.cs`: add the five Codec and two Host new classes.
6. **`tests/Ghcp.CodecTests/DashboardContractExportTests.cs:372-459`**: update `CheckModeFailsOnDrift` assertions
   that `ui/` is absent and that `UiContract.fs` names no pnpm/`ui/`/`node_modules`; keep the invariant that
   `DashboardContractSchemaExporter/Writer/Catalog` and `tools/Ghcp.ContractExport/*` contain no pnpm/Node/`ui/`
   references; allow `UiContract.fs` to invoke pnpm and reference `ui/src/lib/contract.generated.ts`. Keep all 8 rows
   and the schema drift matrix intact.
7. **`.harness/Ghcp.Harness.fsproj`, `.harness/All.fsx`, `.harness/Cli.fs`, `.harness/CliUsage.fs`, `.harness/Gate.fs`,
   `.harness/SelfTest.fs`, `.harness/Smoke.fs`, `.harness/NamingGuard.fs`, new `.harness/Ui.fs` +
   `.harness/SmokeDashboardUi.fs`**: add commands/groups/checks as above, including `parseSmoke`/`SmokeCommand`
   `--require-ui` parsing and plumbing; preserve existing command output where not changed; `ui-contract` removed
   from `guards` in Gate (docs row matches) while `self-test` still runs
   `ui-contract.drift` with its Node/pnpm prerequisite documented and installed in CI `guards` and windows
   `self-test` (standalone `pnpm` executable; no `.cmd` shim); no scrape/regex outside typed primitives (policy
   checks in TS use parser APIs; F# harness delegates
   parsing to TypeScript tool and reads JSON).
8. **`.harness/UiContract.fs`**: extend `execute`/`run`/`driftCase` for `--ts`; schema drift stdout/path semantics
   preserved; TS drift tested via temp path; `--check` never writes repo files.
9. **`.harness/LockfileGuard.fs`**: no rule weakening; `ui/pnpm-lock.yaml` required when `ui/package.json` exists;
   `.npmrc` stays uncommitted and the temporary waiver unchanged (0002f retires it). `.harness/FileTypeGuard.fs`:
   no changes needed (`.ts` allowed, `.js/.mjs/.cjs/.sh/.ps1` banned, `ui/dist`/`artifacts` not tracked,
   `node_modules` ignored); if `workflow-guard` needs to know about Node/pnpm action pins, add exact SHA-pin checks
   without broad regex scraping.
10. **`.github/workflows/ci.yml`**: add `ui` job; Node 24 + `pnpm/action-setup` with `standalone: true` + frozen
    `ui/` install before `Gate guards` (and before windows tier-1 `self-test`); `needs`/artifact download wiring for
    `tier1`, `egress-deny`, `tier2`;
    `smoke --require-ui` for tier2 and gate-tests when UI embedded; 0017a capture step after 0015 (the merged main
    capture tail); pinned action SHAs with version comments, `permissions: contents: read` where required, telemetry
    env unchanged; no changes to existing matrix RIDs or existing capture steps.
11. **`ui/` new files**: all automation is `.ts` (no `.js/.mjs/.cjs/.sh/.ps1` tracked); no tracked `ui/dist`,
    `node_modules`, or `.npmrc`; generated `contract.generated.ts` has the deterministic header and is regenerated by
    `ui-contract`; `ui/scripts/generate-contract.ts` emits only the fixed root-name table and three derived aliases
    from frozen schemas (no schema/title edits, no hand-written API types); components unique PascalCase (R8); no
    duplicate type names colliding with C# naming guard (UI TS names are separate tree, R8 scope only).
12. **`.harness/analyzers/ScrapeBody.fs`, `.harness/SelfTestScrape.fs`**: add scoped `pnpm` literal executable
    allowance for `.harness/Ui.fs`, `.harness/UiContract.fs`, `.harness/UiE2e.fs` only (constant executable via
    `Proc` capture/launch; no shell/`cmd`/`pnpm.cmd`), add self-test fixtures/cases `scrape.process-pnpm-ui-harness`
    (pass), `scrape.process-pnpm-outside-ui` and `scrape.process-pnpm-nonconstant` (`SCRAPE.process` fail), and
    update `harness-and-ci.md` parser-rule exception (lines 1082-1084), worker guidance (line 1219) and any self-test
    count/probe evidence.
13. **`docs/design/*` and `docs/design.md`**: Section G edits in implementation PR; activation PR already deleted
    the old stub and set 0017a/0017b rows/tags.

## Change log

- **Implementation (2026-12-29).** Delivered the `DashboardShell` slice, embedded bundle, `ui`/`ui-contract`
  tooling, shell + Overview, startup banner line, harness/CI wiring and evidence. `Status: Done`; goal-table row
  `Done`; goal stem appended to `.harness/evidence-frozen.txt`. Generated mutation descriptors and red/green logs
  stay local per owner policy 2026-12-28; the five must-fail proofs are named in the evidence document and
  `probes/mutation-plan.json`. The shell response now carries `Vary: Accept-Encoding` like the other three assets
  (still identity-only, no `Content-Encoding`).
- **Review fix r2 (2026-12-28).** Merged `origin/main` `79ba81b0` (Goal 0015) and refreshed the `0011a/b/c` probe
  manifest parity hashes; switched mutation evidence to v2 TRX/JSON logs (s04 via `self-test --json`); changed
  `test --filter` examples to TUnit `--treenode-filter` globs; contracted Node/pnpm setup in CI `guards` and windows
  tier-1 self-test for `ui-contract.drift`; reconciled delta IDs with the four activation rows; corrected anchors and
  harness tags on `79ba81b0` (slice-map 166/390, LoopbackCors path, StartupBannerInput, CI 0015 tail, reference
  embedded-ui 1-59); switched probes to mdast+GFM TS convention.
- **Review fix r3 (2026-12-28).** Contracted `parseSmoke --require-ui` parsing/plumbing and corrected base-red to
  exit 2 on the unknown option; updated `goals/0018` prerequisite to 0017b; rebalanced size (C 3.5 h, E 2.0 h;
  total unchanged 11.5 h).
- **Review fix r4 (2026-12-28).** Pinned generated contract TS root/alias naming from the fixed file-stem table via
  `ui/scripts/generate-contract.ts` (no schema edits); corrected harness zero-match base-red to exit 1 with the
  FilterOutcome message; pinned `ScrapeBody` scoped `pnpm` allowlist, standalone pnpm CI setup and self-test cases;
  updated StartupBannerTests to 11 cases, ruleset-required contexts to four, Host banner test to `--host 0.0.0.0`
  only, and size point to 12.0 h.
- **Activation r1 (2026-12-28, contract lane).** Split former 0017 stub at the Requests view seam under D19 into
  0017a (~11.5 h, band 10.5-12.5, <=12 no waiver) and 0017b (~7.0 h, band 6.0-8.0); 0017a owns embedded serving,
  build/contract TS pipeline, shell + Overview, banner line, harness/CI embedding, 13 Codec + 13 Host + 102 Vitest
  cases, 5 mutations, 2 smoke checks; aligned with existing aot-and-dependencies/slice-map/harness pins; re-verified
  anchors on main `2796000f` and reference `ee0b3d56`.
