# 0017b - Dashboard Requests view and browser end-to-end proof

Status: Done (2026-12-29, split from 0017 under D19: 0017b ~7.0 h band 6.0-8.0 h, <= 12 h, no waiver;
0017a ~12.0 h)

Activation: full contract body below. Implement only after **0017a** has merged; re-pin every anchor and base-red
check on the implementation merge-base (after 0017a; currently expected after 0017a lands).

Prerequisite: **0017a merged** (which requires 0016a, 0016b and 0016c merged).

Design: [docs/design.md](../docs/design.md) (D7, D19), [docs/design/dashboard-ui.md](../docs/design/dashboard-ui.md)
(created by 0017a: shell/router/poller/component contract), [harness-and-ci](../docs/design/harness-and-ci.md)
(`ui-e2e`, CI `ui-e2e` job), [security](../docs/design/security.md) (dashboard headers/CSP, loopback serving),
[slice-map](../docs/design/slice-map.md).

Parity rows: Requests view (active + last 256, filters, detail pane), shell shortcuts/router/poller Requests scope,
`ui-e2e` command and browser proof of shell/Overview/Requests in both themes.

Pinned reference: ghc-proxy `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` (short `ee0b3d56`, clean checkout at
`Q:/.tools/temp/ghc-proxy-ee0b3d56`, verified 2026-12-28). `docs/design/dashboard-observability.md` @ `ee0b3d56`
is the reference behaviour spec.

## Split and ownership

Former 0017 was split 2026-12-28 under D19 at the Requests view seam. 0017a owns embedded serving,
build/contract TS tooling, shell, Overview, startup banner, smoke `--require-ui` and CI embedding. 0017b owns only
the **Requests view**, its router/poller/shortcut extensions, the Playwright e2e harness (`ui-e2e`) and its
evidence. Ordering: **0017a -> 0017b -> 0018/0020** (0018/0020 depend on 0017b; harness-and-ci/docs goal table updated
by activation). No backend/C# slice is added here: 0017b consumes 0016a's `GET /dashboard/api/requests` and the
0017a shell; its only C#-side changes are harness evidence plumbing and test guards.

## Why

Requests is the primary live-traffic view: active streams tick on a shared clock, the last 256 finished requests are
filterable by state and free-text query with a detail pane and insights. The shell, Overview and Requests must also
be proven in a real browser in both themes, with theme persistence before first paint and real live polling, not only
in jsdom. 0017a's smoke checks prove serving/headers; 0017b proves the actual UI works end to end.

## Starting point (verified on `main` `79ba81b0`, 2026-12-28; after 0017a re-verify on its merge)

- **DashboardRequests API and contract exist.** `DashboardRequestsEndpoint`/`Handler` (0016a) serve
  `GET /dashboard/api/requests`; `contract/dashboard/dashboard-requests.schema.json` is checked in; generated
  `RequestsResponse` (root) and derived `ObservedRequest = RequestsResponse['active'][number]`, states
  (`in_flight`, `streaming`, `completed`, `failed`, `aborted`) and `errorSummary` are in
  the generated contract types (0017a). No UI source exists on `79ba81b0`; after 0017a, `ui/` has shell/Overview,
  router with `VIEWS=['overview']`, poller scopes `overview|accounts`, `ui-contract` TS generation and `build.fsx ui`.
  There is no `Requests.svelte`, no Requests route/params, no `requests` poller scope, no Playwright config/spec, no
  `ui-e2e` command, and no `ui-e2e` CI job.
- **0017a harness state (assumed, re-pin after merge):** `.harness/Ui.fs` (`ui [--check]`), `.harness/UiContract.fs`
  (`--ts` drift), `Gate.fs` `ui` group, `.harness/SmokeDashboardUi.fs`, CI `ui` job/artifact download, Naming R8,
  `DashboardContractExportTests` updated; `.harness/EvidenceResults.fs:60-67` `mutationPathAllowed` currently allows
  only `src`, `tools`, `tests`, `.harness`, `bench` (not `ui`, so 0017b must add it for `u01..u03` descriptors).
  `.harness/Cli.fs`/`CliUsage.fs` have no `ui-e2e` parser; `.harness/Gate.fs` has no `ui-e2e` check (e2e is its own
  CI job, not part of the local `gate` groups unless explicitly added; harness-and-ci docs row 919 already lists
  the `ui-e2e` job).
- **CI state:** `.github/workflows/ci.yml` has `guards`, `tier1`, `egress-deny`, `tier2` and (after 0017a) `ui`;
  no `ui-e2e` job, no Playwright browser install. Existing browser-level evidence is none; jsdom Vitest suites do not
  paint themes or run the real bundle.
- **Reference behavior already verified on `ee0b3d56`:** `ui/src/views/Requests.svelte` (156 lines),
  `ui/src/views/requests/{RequestList,RequestDetail,RequestInsights}.svelte` (162/127/98), `helpers.ts` (40),
  `fitViewport.ts` (28); `Requests.test.ts` (403 lines, 17 reference tests); `ui/src/test/fixtures.ts`; router
  `PARAM_RULES.requests = { id: nonEmpty, state: /^(active|completed|failed|aborted|errors)$/, q: nonEmpty }`
  (missing `state` defaults to `all`; `state=all` is dropped) and `buildHash` dropping state `all`/empty `q`/`id`;
  `poller.ts` `LIVE_SCOPES.requests = 'requests'` and tick polls
  `overview` + `requests`; `RequestDetail.svelte:37-53` has `aside` with
  `aria-labelledby='request-detail-h'`, `No request selected`, and error callout `request.errorSummary`;
  `RequestList.svelte:80-121` table `role='grid'` `aria-label='Requests'`, `data-row`/`data-id`,
  `aria-selected`, empty states `No requests match this filter.` / `No requests yet.`; `Requests.svelte:58-94`
  selection mirrors `?id=`, active rows tick with `clock`, `fitViewport` observes height, Insights shown only when
  rows exist; `RequestInsights.svelte` renders `ringInsights` (finished, span, latency p50/p95/max, status mix,
  top models, strategies, accounts when >=2); no `ui-e2e` exists in ghc-proxy either (ghcp adds the browser harness;
  reference tests are jsdom).

## Reference map (pinned `ee0b3d56`)

- `ui/src/views/Requests.svelte` — header title `Requests`, meta `{active} active / {recent} finished · {capacity}
  finished max` + `· all accounts` when overview totalAccounts > 1 + paused note, state segmented filter
  (`All/Active/Completed/Failed/Aborted/Errors` with counts), search box (`Filter requests`, Escape clears then
  blurs, clear button), `FaultStrip scope='requests'`, Insights conditionally, two-column `.req-layout` list+detail
  (single column <=900px), selection falls back to first visible row (active first), mirrors `?id=` via
  `replaceParams`, deep link `?id=` wins, tick only while live and an active row is ticking.
- `ui/src/views/requests/RequestList.svelte` — row rendering: time, state/HTTP status tone, method+endpoint, model
  (effective/requested), strategy, account (when >=2), duration elapsed for ticking rows, selected row
  `aria-selected=true`, `→`/Enter pick with heading focus, `↑ N new requests` scroll indicator, keyboard grid
  navigation, column collapse <=640px, fit viewport height.
- `ui/src/views/requests/RequestDetail.svelte` — header `Request detail` h2 focus target; `No request selected` empty
  state; error callout with `errorSummary` first; identity/route/model/timing/status/account/strategy/effects/usage
  key-values (no prompts/bodies; only observed metadata); effect labels from behavior when loaded; summary/raw JSON
  toggle (`Raw JSON`) with copy; Escape returns focus to selected row; aria complementary label.
- `ui/src/views/requests/RequestInsights.svelte` — `Insights` section/popover toggle; finished count/span, latency
  p50/p95/max (below 5 completed -> `—`), status mix count/percent, top models (top 3 + `N others`), strategies,
  accounts only >=2; filtered note when state/query active.
- `ui/src/views/requests/helpers.ts` — `StateFilter = all|active|completed|failed|aborted|errors`, `STATE_LABEL`,
  `inState` (`all`, `active` by list origin, `errors` = failed or status >= 400, else exact state), `matchesQuery`
  (trim/lowercase substring over endpoint, method, effectiveModel, requestedModel, selectedStrategy, accountName,
  requestId, errorSummary, status string), `isTicking` (`in_flight`|`streaming`), `elapsed` (adds now-fetchedAt for
  ticking rows). `fitViewport.ts` keeps list height within viewport using ResizeObserver.
- `ui/src/lib/router.svelte.ts` — `requests` route/params rules (above) and title `Requests · ghcp`; `shortcuts.ts`
  key `2` -> requests; `poller.svelte.ts` requests loader/scope; `insights.ts` `latencyStats`/`ringInsights` helpers.
- `ui/src/views/Requests.test.ts` (403 lines) — selection fallback/deep-link/empty ring, capacity/all-accounts meta,
  filters and counts, search fields/clear/escape, selection mirroring, row click/Enter focus, ticking elapsed,
  raw JSON, header/effect labels, keyboard grid, responsive/fit viewport, insights toggle/content; ghcp pins the
  same behaviour in jsdom plus the Playwright e2e below for real browser paint/theme/timing.

## Scope

### A. Requests view (UI only; reuse 0017a shell/contracts)

- `ui/src/views/Requests.svelte` + `ui/src/views/requests/{RequestList,RequestDetail,RequestInsights}.svelte`,
  `helpers.ts`, `fitViewport.ts` ported behaviourally (not line-by-line) with product strings `ghcp`. Shared
  components come from 0017a (`CodeBlock`, `Kv`, `Segmented`, `ViewHeader`, `FaultStrip`, `Icon`, `EmptyState`,
  `Panel`, `Tag`, `Meter`, `Nil`, `Skeleton`, `Lamp`, etc.); no new third-party UI dependency.
- `ui/src/lib/api.ts`: add `requests(): Promise<RequestsResponse>` (GET `/dashboard/api/requests`, no-store,
  generated type); no hand-written response types.
- `ui/src/lib/store.svelte.ts`: 0017a defines `DataScope = 'overview' | 'accounts'` (+ `metadata` scope) and
  `ui/src/lib/poller.svelte.ts` scopes `overview|accounts`; 0017b adds `requests` to `DataScope`, `SCOPE_LABEL`,
  last-known `data.requests`, `loadedAt.requests`, `selection.requestId`; poller
  `ALL_SCOPES` includes `requests` for initial `loadAllViews` (so live counts exist before visiting Requests) and
  `LIVE_SCOPES.requests = 'requests'`; tick settles `['overview','requests']` under the same lock; view entry
  `refreshSelectedView('requests')`; faults `F1:requests`; request fault has Retry action via `retryScope`.
- `ui/src/lib/router.svelte.ts`: add `requests` to `VIEWS` after `overview` and `VIEW_LABEL`; params
  `id` non-empty, `state` one of the five explicit filter values `active|completed|failed|aborted|errors`, `q`
  non-empty (missing `state` means `all`; `state=all` is invalid and dropped); `buildHash` omits defaults/empty;
  unknown params dropped; title `Requests · ghcp`; section focus unchanged.
- `ui/src/lib/shortcuts.ts`: key `2` -> requests (active now that the view exists); `/` filter shortcut focuses the
  Requests search input on the Requests view and is a no-op elsewhere; `l`/`?`/guards unchanged; no shortcut
  refreshes/probes/mutates.
- `ui/src/lib/poller.svelte.ts`: initial `loadAllViews` includes `requests`; live tick adds requests scope on the
  requests view only; page hidden / Live off / lock held keeps existing drop/coalesce; requests only raised/cleared
  independently while overview drives connection state.
- Selection/URL semantics: active + recent concatenated; selected = matching `?id=` row if visible else first visible
  row (active first) else null; when non-null mirror to `?id=` via `replaceParams` (no history entry); deep-link id
  wins; empty ring clears id and param; when selected row disappears fall back per above; `data-row` rows expose
  `data-id` and `aria-selected`; clicking row selects, Enter/click heading focus, Escape returns focus to selected
  row; <=900px detail below list and heading scrolled into view; no requests bodies/prompts rendered (only observed
  metadata fields; raw JSON is the sanitized `ObservedRequest` object).
- `RequestInsights`: uses 0017a `latencyStats`/`ringInsights`; hidden until at least one row; filtered note when
  `state != all` or query non-empty; status mix counts `completed/ok`, 4xx `client`, 5xx `error`, aborted; top models
  top 3 + `N others`; accounts only when >=2.
- `ui/src/test/fixtures.ts`: 0017a creates overview/accounts/behavior/requests fixture builders as needed; 0017b
  adds `requests()`, `request(id, overrides)` with complete `ObservedRequest` fields (generated type safety, no
  `any`); reuse in new Vitest suites only.
- Styling: use 0017a tokens/classes; no inline styles/JS; responsive at 900px and 640px; `fitViewport` uses
  ResizeObserver guarded for jsdom; focus-visible/reduced-motion preserved; both themes legible.

### B. `ui-e2e` Playwright harness and CI

- `ui/playwright.config.ts`: Chromium only; baseURL from `GHCP_E2E_BASE_URL`; two projects named `dark` and `light`,
  each setting `use.colorScheme` to match; tests read `testInfo.project.name` and seed
  `ghcp-dashboard-theme` via per-test `page.addInitScript` (no shared storageState); no external network;
  `trace: 'retain-on-failure'`, screenshot off manual; screenshotDir from env `GHCP_E2E_SCREENSHOT_DIR`;
  `testDir: 'e2e'`; 0 retries, workers 1 for deterministic server state; timeout finite (60 s); no `test.only`.
- `ui/e2e/dashboard.spec.ts`: exactly **3 logical cases**, each run by both theme projects (6 browser executions;
  harness reports 3 case names and requires both theme executions to pass):
  1. `theme-persisted-no-flash`: with stored theme (dark or light per project) intercept/delay `/dashboard/assets/app.js`,
     navigate to `/dashboard`, assert before the bundle executes that `document.documentElement.dataset.theme`
     equals the stored theme and the computed page background matches the theme's token; then release bundle, reload
     without init script and assert theme persists and no console errors; switch theme control updates localStorage
     and data-theme; system preference path for the project default. Proves no flash before bundle.
  2. `overview-live-counts`: against live AOT ghcp + loopback mock, issue one chat completion through ghcp to seed
     traffic (or mock-controlled request); open `/dashboard#/overview`, assert Active/Completed/Failed/Queue tiles
     and summary reflect counts; issue another request; wait for the 2 s live poll (`expect` auto-retry) and assert
     counts advance without reload; pause Live and assert counters hold across >2 s; resume and assert advance.
  3. `requests-filters-detail`: seed completed, failed (mock error 502 with errorSummary), and a second model
     request; navigate `#/requests`, assert `1 active / N finished`-style meta/capacity; click Failed filter and
     `expect(rows, 'failed filter shows only failed rows')` (only failed rows) and `state=failed` param; type query
     matching one row and assert `expect(rows, 'query narrows rows')` and `q` param; click the failed row and assert
     detail heading, `expect(errorCallout, 'error summary callout')`, route/model fields and `id` param; reload deep
     link and assert selection preserved; Escape returns focus to row; clear filter shows all rows; (`Raw JSON`
     toggle optional assert). Both themes. The three assertion labels are fixed strings and distinct; Playwright
     prefixes the label into its failure message, so each mutation's red `detail` is deterministic and unique.
  - Screenshots: capture 4 PNGs at fixed viewport (1280x900): `overview-dark.png`, `overview-light.png`,
    `requests-dark.png`, `requests-light.png` into `GHCP_E2E_SCREENSHOT_DIR` (CI artifact; informational). No
    assertions on pixel diffs; non-empty PNG and expected dimensions recorded in evidence.
  - All URLs/hosts loopback `127.0.0.1`; Playwright never calls external origins; page CSP allows only self.
- `.harness/UiE2e.fs` + `.harness/Cli.fs`/`CliUsage.fs`/`Ghcp.Harness.fsproj`/`All.fsx`: command
  `ui-e2e [--json [<path>]]`.
  - Self-contained fresh build (no stale-bundle path): every `ui-e2e` invocation first runs the 0017a `ui` build
    (frozen install, policy, Vite build, Vitest, svelte-check, budgets, precompression, fresh
    `artifacts/ui/manifest.json`) and then publishes ghcp + mock for the host RID with those freshly embedded
    assets; it never reuses an existing `artifacts/publish/<rid>` binary or stale `artifacts/ui`. Preconditions:
    Node 24 / standalone `pnpm` executable / Playwright installed (controlled failure if browser missing, naming
    `pnpm exec playwright install chromium`); no pre-existing `artifacts/ui` required. `CliUsage`,
    harness-and-ci.md and mutation `command` fields state this build-then-e2e behavior.
    `UiE2e.fs` uses the `pnpm` literal executable already allowed by 0017a's scoped `ScrapeBody` rule (no new
    scrape-guard allowlist change).
  - Starts the freshly published ghcp (`--host 127.0.0.1`, ephemeral port, mock upstream) and mock on ephemeral
    loopback ports with temp `GHCP_HOME`, waits for banner/health, runs `pnpm exec playwright test --reporter=json`
    with env, always stops child processes and cleans temp dirs in `finally` (no orphans; egress safe loopback
    only). Does not contact non-loopback hosts; no token/prompt logging.
  - Verifies Playwright report has exactly the 3 logical cases, each with both `dark` and `light` project results
    passed, 0 skipped/flaky; requires the 4 screenshot files exist non-empty; copies screenshots to
    `artifacts/ui-e2e/screenshots/` and writes `artifacts/ui-e2e/results.json` schema 1:
    `{schema:1, ok, cases:[{name, passed:bool, detail:string, themes:{dark:bool, light:bool}}],
    screenshots:[{path,bytes,sha256}]}`. `passed` is required on every case (EvidenceResults.readHarnessLog
    contract); `detail` is the first Playwright failure message/assertion text on a failed case (unique per
    failure) and empty on pass; extra fields are ignored by the evidence reader.
  - Stdout in human mode prints one `PASS <case>` or `FAIL <case>` line per logical case plus a single summary
    line `ui-e2e: N/3 cases passed` and exits 0/1. `--json <path>` writes the schema-1 JSON report to that path and
    still prints the human lines to stdout; `--json` with no path prints only the JSON to stdout (machine mode).
    Mutation evidence always uses `--json <path>` logs (never stdout scraping). Exact CLI usage documented in
    `CliUsage.fs` and harness-and-ci.md; bad args exit 2.
- CI `.github/workflows/ci.yml`: new `ui-e2e` job on `ubuntu-latest`, `needs: [ui]`, `permissions: contents: read`,
  `timeout-minutes: 30`:
  checkout, setup dotnet (`global.json` + 10.0.405), setup Node 24 LTS + standalone pnpm pinned SHAs
  (`standalone: true`), `pnpm install --frozen-lockfile`
  and `pnpm exec playwright install --with-deps chromium` in `ui/` (cache optional),
  `dotnet fsi build.fsx ui-e2e --json artifacts/ui-e2e/results.json` (`ui-e2e` runs `ui` + `publish` itself; no
  artifact download needed), upload artifact `ui-e2e-main` `artifacts/ui-e2e/` (`if: always()`,
  `if-no-files-found: warn`), retention 7 days. The `ui-e2e` job has no `continue-on-error` (a failure marks the PR
  run red) but is not a ruleset-required check; the implementation PR cannot change repository rulesets. Required
  contexts remain four (`guards`, `tier1` win-x64, `tier1` linux-x64, `egress-deny`); owner merge rule requires all
  CI jobs green including `ui-e2e` and tier2. `ui-e2e` does not run inside `gate` groups (local `build.fsx ui-e2e`
  is the entry); harness-and-ci CI table updated.
- No backend changes, no new endpoints, no config/env, no new smoke checks (0017a smoke remains the serving proof;
  `ui-e2e` is the browser proof). `ui/playwright.config.ts` is `.ts`; `filetype-guard` passes; `ui/test-results`,
  `ui/playwright-report`, `artifacts/ui-e2e/screenshots` are generated/ignored (no tracked JS/config; Playwright TS
  only; if Playwright emits `.js` under generated output ensure ignored and not tracked).

## Test cases and counts

### Codec (`tests/Ghcp.CodecTests/`, `[Timeout(10_000)]`; Host new cases: 0)

| Class | Cases | Pins |
|---|---:|---|
| `DashboardRequestsThresholdsTests` | 1 | `docs/evidence/0017b-dashboard-ui-requests-e2e/count-thresholds.json` and `ui-counts.json` (5 Vitest suites 37 + Playwright 3) equal probe oracle entry-for-entry |
| `DashboardRequestsMutationPlanTests` | 1 | descriptors `u01..u03` schema 2, unique ids, mutation paths under `ui/`, proofs `harness:requests-filters-detail`; red/green logs complete; each red `detail` contains its pinned distinct label (`query narrows rows`, `error summary callout`, `failed filter shows only failed rows`), green `detail` empty, and the three red signatures differ |
| `DashboardRequestsProvenanceTests` | 2 | fixtures/probes/evidence manifests claim every file with SHA-256; `e2e-results.json` has the 3 cases x both themes passed and 4 screenshot records matching bytes/hashes; `scope-coverage.json` covers Requests view, helpers, router/poller/shortcuts, e2e, docs |
| `DashboardRequestsMatrixCoverageTests` | 1 | `scope-coverage.json` maps every 0017b parity row and scope (Requests UI, router/poller, e2e cases, mutations, screenshots) to suites/mutations/tests |

Codec total: **5 cases**; Host total: **0**. `CodecTestTimeoutPolicyTests` adds the four new classes;
`HostTestTimeoutPolicyTests` unchanged.

### Vitest (`ui/`, thresholds are minimums; **5 suites / 37 cases**)

| Suite | Cases | Composition |
|---|---:|---|
| `ui/src/views/Requests.test.ts` | 16 | empty ring/selection clear; capacity meta; all-accounts note; deep link `?id=`; fallback when selected disappears; filters All/Active/Completed/Failed/Aborted/Errors with counts; search over fields; Escape/clear; row click/Enter focus; ticking elapsed while live; paused freezes; raw JSON toggle/copy; detail order/errorSummary/effect labels; keyboard grid arrows; responsive/fitViewport; insights visibility/filtered note |
| `ui/src/views/requests/helpers.test.ts` | 8 | `inState` all/active/errors/failed/completed/aborted; errors includes status >=400; `matchesQuery` case/trim + each field; `isTicking`; `elapsed` frozen vs ticking; `STATE_LABEL` keys/order; `fitViewport` resize/cleanup; unknown/empty query/status handling |
| `ui/src/lib/requests-router.test.ts` | 4 | parse `#/requests?state=failed&q=opus&id=r1`; drop invalid state/empty params; buildHash omits defaults; deep-link/one-shot id mirroring semantics |
| `ui/src/lib/requests-poller.test.ts` | 5 | `requests` in `ALL_SCOPES`; live tick polls overview+requests on requests view; tick drops when hidden/live off/lock; view-entry refresh selected; requests fault independent + retry |
| `ui/src/shell/requests-shell.test.ts` | 4 | rail Requests item active; shortcut `2` navigates; `/` focuses search on requests only; connection strip still overview-driven with Requests fault surfaced |

Vitest total: **37 cases** across 5 suites; plus Playwright **3 logical cases x 2 themes = 6 runs**.

### Evidence, probes and mutations (0017b)

- Evidence layout: `docs/evidence/0017b-dashboard-ui-requests-e2e.md` plus directory
  `docs/evidence/0017b-dashboard-ui-requests-e2e/`:
  - `count-thresholds.json` (4 Codec classes), `ui-counts.json` (6 rows: 5 Vitest suites + Playwright suite 3),
    `probes/parse-requests-tables.ts` (Bun TS with mdast + GFM; no regex scraping of Markdown) writing
    `probes/count-thresholds.oracle.json` and `probes/ui-counts.oracle.json`, plus `probes/check-generators.ts`
    and its manifests.
  - `e2e-results.json` from the CI `ui-e2e` run (`{schema:1, commit, ok, cases:[{name, passed, verdict, themes:{dark,
    light}}], screenshots:[{path,bytes,sha256}]}` where `verdict` is the human status string and `passed` is the
    required boolean EvidenceResults reads); `screenshots.json` summary with the four expected names
    (`overview-dark.png`, `overview-light.png`, `requests-dark.png`, `requests-light.png`) and hashes/sizes;
    screenshot PNGs are CI artifacts, not committed. `e2e-results.json` `commit` is the PR **code commit** the CI
    run tested (matching the EvidenceClauses code-commit pattern); later evidence-only commits do not create a
    self-referential HEAD-hash cycle.
  - `mutations/u01.json .. u03.json` schema 2 descriptors plus **v2 harness JSON logs**
    `uNN.red.json`/`uNN.green.json` from `dotnet fsi build.fsx -- ui-e2e --json
    docs/evidence/0017b-dashboard-ui-requests-e2e/mutations/uNN.red.json` (green `.green.json`), each
    `{schema:1,cases:[{name, passed:bool, detail, ...}]}`. No `.txt` mutation logs.
  - `tests/Ghcp.CodecTests/Fixtures/DashboardRequests/` (mirrors the existing `DashboardRequests` slice): `e2e-cases.json`
    (the 3 case names, 2 theme projects, 4 screenshot names) and `mutation-proofs.json` (u01-u03 id/proof names plus
    the pinned distinct `detailSubstring` per mutation);
    `fixtures.manifest.json` claims these plus the UI test fixture files; `probes.manifest.json`;
    `scope-coverage.json`; `base-red.json`.
- Base-red (implementation base commit, after 0017a): new Codec classes absent;
  `dotnet fsi build.fsx -- test --filter "/*/*/DashboardRequests*/*"` exits 1 printing `0 cases matched filter
  '/*/*/DashboardRequests*/*'` (`FilterOutcome.fs:15-17`; TUnit treenode syntax, harness exit 1, not raw exit 8);
  `build.fsx ui-e2e` exits 2 (unknown command); new Vitest suites absent; Playwright spec/config absent; existing
  0017a suites/smoke green. Record commands/exit codes in `base-red.json`.
- Mutations (one per run, complete raw logs; descriptor `path` under `ui/`, line replaced one-for-one; proof
  `harness:requests-filters-detail`; command `dotnet fsi build.fsx -- ui-e2e --json <evidence>/mutations/<id>.red.json`
  and the same with `.green.json` after restore; because `ui-e2e` always rebuilds `ui` and republishes ghcp, this
  command compiles and embeds the mutated source, so u01-u03 genuinely go red; red JSON must have
  `requests-filters-detail` `passed:false` and the
  other two cases `passed:true`, green JSON all `passed:true`; each red `detail` carries its pinned distinct
  assertion label (`query narrows rows` / `error summary callout` / `failed filter shows only failed rows`), which
  Playwright prefixes to the failure message, so `EvidenceResults.harnessSignature` includes `detail` and
  `MUT.duplicate-output` does not fire — `DashboardRequestsMutationPlanTests` asserts each red `detail` contains its
  label and the three red signatures differ):
  - `u01` search filter inert: in `ui/src/views/requests/helpers.ts` `matchesQuery` returns `true` for any query;
    e2e assertion labelled `query narrows rows` fails.
  - `u02` detail error callout omitted: in `ui/src/views/requests/RequestDetail.svelte` the `{#if request.errorSummary}`
    block is skipped; e2e assertion labelled `error summary callout` fails.
  - `u03` Failed filter inert: in `ui/src/views/requests/helpers.ts` `inState` treats `failed` like `all`; e2e
    assertion labelled `failed filter shows only failed rows` fails.
  - `EvidenceResults.mutationPathAllowed` gains `"ui"` in the allowed top-level segments; descriptor schema 2
    unchanged; no proof path escapes repo (parent/absolute rejected).
- Smoke checks: none new in 0017b; 0017a's two `--require-ui` checks remain green. E2E harness results are not smoke
  JSON (separate schema 1 harness output documented).

## Base-red and Done-when commands

Base-red (after 0017a merge):
- `dotnet fsi build.fsx -- ui-e2e` -> exit 2 unknown command.
- `dotnet fsi build.fsx -- test --filter "/*/*/DashboardRequests*/*"` -> exit 1 and stdout
  `0 cases matched filter '/*/*/DashboardRequests*/*'` (TUnit `--treenode-filter` glob; never VSTest
  `FullyQualifiedName~` syntax; harness maps zero-match to exit 1 via `FilterOutcome.fs:15-17`).
- `cd ui && pnpm exec vitest run src/views/Requests.test.ts src/views/requests/helpers.test.ts src/lib/requests-router.test.ts src/lib/requests-poller.test.ts src/shell/requests-shell.test.ts` -> red (files absent).
- Record in `base-red.json`; existing `build.fsx ui --check` and 0017a smoke checks stay green on base.

## Mechanical Done-when

Done when (implementation PR, after last edit):
1. `dotnet fsi build.fsx -- ui --check` green (Vitest >= 139 cases across 20 suites = 102 + 37; svelte-check 0
   warnings; budgets unchanged); `dotnet fsi build.fsx -- ui && dotnet fsi build.fsx -- ui-contract --check` green;
   `artifacts/ui` still 13 files.
2. `dotnet fsi build.fsx -- test` and `-- test --aot` green with the 5 new Codec cases (existing 0017a cases
   unchanged except 0017a router/VIEWS expectations updated where they asserted only Overview); targeted
   `dotnet fsi build.fsx -- test --filter "/*/*/DashboardRequests*/*"` passes (5 cases).
3. `dotnet fsi build.fsx -- ui-e2e` passes on the host RID from any clean tree (it runs the `ui` build and
   publishes fresh ghcp + mock itself, never reusing an old `artifacts/ui` or published binary): 3/3 logical cases
   in both themes, 4 screenshots produced; `build.fsx ui-e2e --json artifacts/ui-e2e/results.json` writes schema-1
   JSON with boolean `passed` per case; a mutated source (u01 proof) rebuilds and fails the cited case through the
   plain `ui-e2e` command; repeated run leaves no ghcp/mock/chromium child processes.
4. CI `ui-e2e` job green and uploads `artifacts/ui-e2e/` (results + 4 screenshots); existing `guards`, `ui`,
   `tier1` win-x64/linux-x64, `egress-deny`, `tier2` jobs remain green (`ui-e2e` is not a ruleset-required context;
   all jobs green per owner rule); `gate --group all` green.
5. Evidence: `docs/evidence/0017b-dashboard-ui-requests-e2e.md` + folder complete; `u01..u03` red/green logs clean
   and one-for-one with the pinned distinct detail labels and distinct red signatures; `e2e-results.json` +
   `screenshots.json` from the CI run pinned to
   the PR code commit (`commit`, EvidenceClauses pattern); `evidence-guard --json` findings `[]`; `trx-counts
   --capture --trx artifacts/counts/0017b` step green; Section G docs edits in same PR; merging PR makes `Done`
   first word of Status/goal table and appends goal stem to `.harness/evidence-frozen.txt`.
6. No merge by the implementation agent; no scope outside Requests/e2e.

Out of scope: Accounts, Models, Behavior views (0018); M365 panel (0020); changes to dashboard API/C# serving
(0017a owns; any bug found is fixed in its slice without redesign); visual pixel-diff regression testing; mobile
native layouts beyond existing responsive CSS; benchmark/performance claims.

## Size

**Honest size: ~7.0 h (band 6.0-8.0 h; <= 12 h, no D19 waiver).** Requests UI + helpers/insights ~2.5 h;
router/poller/shortcuts/selection integration ~1.0 h; Vitest 37 cases/fixtures ~1.0 h; Playwright config/spec 3
cases both themes + screenshots ~1.5 h; `ui-e2e` harness + CI job + evidence/mutations/judging ~1.0 h. Combined with
0017a (~12.0 h) the original 0017 is ~18.5 h; split keeps both point estimates <= 12 h.

| Area | Work | Estimate |
|---|---|---:|
| A | Requests view (Requests/RequestList/RequestDetail/RequestInsights/helpers/fitViewport), api.requests, router params, poller/requests/shortcuts, styles | 3.5 h |
| B | Playwright config + 3-case spec both themes + 4 screenshots, `UiE2e` harness + CLI + JSON/PASS lines, CI `ui-e2e` job | 2.0 h |
| C | 5 Codec cases, 37 Vitest cases, fixtures/probes/evidence, 3 mutation logs, `mutationPathAllowed`, docs | 1.5 h |
| | **Total** | **~7.0 h (6.0-8.0 h)** |

## Section G - Design-doc edits the implementation PR makes (same PR)

- **`docs/design.md`**: goal-table row 0017b `Done` at merge; 0018 depends on 0017b (activation already updates).
- **`docs/design/dashboard-ui.md`**: Requests view architecture (state/filters/selection/URL mirroring, list/detail/
  insights, fitViewport, effects/raw JSON), keyboard/responsive behavior, `ui-e2e` command/case contract, screenshot
  artifacts, CI job and ownership boundary with 0018/0020.
- **`docs/design/harness-and-ci.md`**: canonical `ui-e2e [--json [<path>]]` row (runs `ui` + fresh `publish`
  itself before Playwright); CI `ui-e2e` job (no artifact download); evidence layout and mutation path rule (`ui`
  allowed for UI mutations); CI row 919 binary-source wording aligned (fresh linux-x64 publish, no tier1 artifact);
  e2e does not join `gate` groups.
- **`docs/design/parity-matrix.md`**: Requests row tag 0017b already set by activation; implementation records UI
  deltas if any (expected none beyond the activation rows `dashboard-ui-tooling`, `dashboard-ui-embedded-build`,
  `dashboard-ui-brand`, `dashboard-ui-e2e-harness`; no new delta IDs).
- **`docs/design/slice-map.md` / `.harness/slice-dependencies.txt`**: no new C# slice; no edges (UI consumes
  existing `DashboardRequests` API; `DashboardRequests -> DashboardAccessGuard` from 0016a unchanged).
- **`docs/design/aot-and-dependencies.md`**: no new runtime dependency; Playwright browser install is CI-only
  (devDependency already listed from 0017a); record browser install command and that screenshots/results are
  artifacts, never shipped.

## Section H pins (every existing file this implementation edits, and why)

1. **Frozen evidence/goals untouched:** no edits to 0016a/b/c or 0017a goal files/evidence/mutations/thresholds/
   fixtures; no new smoke checks or changes to `SmokeDashboardUi.fs`/`SmokeSupport.fs`; no new self-test case names.
2. **`ui/src/lib/router.svelte.ts`, `store.svelte.ts`, `poller.svelte.ts`, `shortcuts.ts`, `api.ts`**: extend 0017a
   files for `requests`; preserve Overview behaviour; 0017a router/shortcut/poller tests updated where they pinned
   only `overview`/`1` (new expectations, not weakened; existing case counts >= 0017a thresholds). Generated
   `contract.generated.ts` unchanged (requests types already generated by `ui-contract` in 0017a).
3. **`ui/src/views/Requests.svelte` + `ui/src/views/requests/*`**: new; reuse 0017a shell/components/styles; no new
   global CSS files duplicating tokens; `fitViewport.ts` guards ResizeObserver absence for jsdom.
4. **`ui/src/test/fixtures.ts`**: 0017a builders extended with typed `requests()`/`request()`; no `any`; no
   prompts/bodies in fixtures.
5. **`ui/playwright.config.ts`, `ui/e2e/dashboard.spec.ts`, `ui/package.json`, `ui/pnpm-lock.yaml`**: add Playwright
   config/spec/script if needed; dependency `@playwright/test` already pinned in 0017a; lockfile regenerated with
   `pnpm install --lockfile-only` and committed; no `.js` files; `filetype-guard` clean; e2e outputs ignored.
6. **`.harness/UiE2e.fs` (new), `.harness/Cli.fs`, `.harness/CliUsage.fs`, `.harness/Ghcp.Harness.fsproj`,
   `.harness/All.fsx`, `.harness/EvidenceResults.fs:60-67`**: add `ui-e2e` command/help/registration; `UiE2e.fs`
   spawns only the literal `pnpm` executable already allowed by 0017a's scoped `ScrapeBody` rule (no new allowlist
   change); add `"ui"` to
   `mutationPathAllowed`; preserve existing commands/args/exit codes; no regex/string scraping outside typed
   primitives (read Playwright JSON with typed/JsonDocument into records; JSON cases emit `passed: bool` and
   failure `detail`; human `PASS`/`FAIL` line formatting is harness-owned output, not evidence parsing).
7. **`.github/workflows/ci.yml`**: add `ui-e2e` job (pinned action SHAs + version comments, `contents: read`,
   Node 24 / standalone pnpm pinned, Playwright Chromium install, artifact upload only—no artifact download); do not
   alter existing jobs/matrix/
   capture steps; `workflow-guard` updated if it enumerates jobs/actions (exact pins, no waiver).
8. **`tests/Ghcp.CodecTests/CodecTestTimeoutPolicyTests.cs`**: add the four new judging classes.
   **`tests/Ghcp.CodecTests/Fixtures/DashboardRequests/`**: `e2e-cases.json` and `mutation-proofs.json` only
   (mirrors the existing `DashboardRequests` slice; NamingGuard R7 satisfied); UI test data stays in
   `ui/src/test/fixtures.ts`; evidence/probe JSON stays under `docs/evidence/0017b-...`.
9. **`ui/` LOC/naming:** every new file <= 1,000 lines (components split by view/part; likely `Requests.svelte` ~160
   lines, `RequestList` ~170, `RequestDetail` ~130, `Requests.test.ts` may approach 400; split helper suite if >800
   ratchet); R8 component names unique PascalCase; no new banned folder/type names; `.harness/LocGuard.fs` ratchet
   updated in implementation PR if any file crosses 800 (goal aims none >800 besides existing thresholds; tests
   >800 need ratchet or split).
10. **`docs/design/*` and `docs/design.md`**: Section G edits; activation PR already sets 0017b row/prereq/parity
    tags.

## Change log

- **Review fix r2 (2026-12-28).** Re-anchored starting point on `79ba81b0`; switched mutation evidence from
  `.txt`/PASS-line scraping to v2 `ui-e2e --json <path>` logs with required boolean `passed` and per-mutation
  distinct `detail`; made Playwright project/theme and CI job declarations non-conditional; changed `test --filter`
  examples to TUnit treenode globs; aligned probes with the mdast+GFM TS convention; pinned `e2e-results.json`
  commit to the PR code commit; reconciled Section G delta IDs with activation rows.
- **Review fix r3 (2026-12-28).** Made `ui-e2e` self-contained: every invocation runs the `ui` build and publishes
  fresh ghcp + mock with the fresh manifest, so the plain `ui-e2e --json` mutation command truly builds and embeds
  u01-u03 mutations; removed prebuilt-artifact reuse and artifact download from the CI job; aligned CliUsage,
  harness docs and Done-when 3.
- **Review fix r4 (2026-12-28).** Replaced mutation detail uniqueness dependency with pinned distinct Playwright
  assertion labels; corrected harness zero-match base-red to exit 1; pinned `ui-e2e` as non-ruleset-required CI
  job; aligned standalone pnpm/Node 24 setup and exact generated `RequestsResponse`/`ObservedRequest` names.
- **Activation r1 (2026-12-28, contract lane).** Split former 0017 stub into 0017b (~7.0 h, band 6.0-8.0, <=12 no
  waiver): Requests view, router/poller/shortcut integration, 3 Playwright e2e cases in both themes with 4
  screenshots, `ui-e2e` harness/CI job, 5 Codec cases + 37 Vitest cases, 3 mutations (`u01..u03`) proofed by
  `harness:requests-filters-detail`; anchors re-verified on main `2796000f` and reference `ee0b3d56`.
