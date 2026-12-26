# 0017 - Dashboard UI foundation: embedded on every RID, shell, Overview, Requests

Status: Provisional
Activation: refine against accepted earlier goals first.
Prerequisite: 0016a, 0016b and 0016c accepted
Design: [docs/design.md](../docs/design.md) (decision 9, D7), [aot-and-dependencies](../docs/design/aot-and-dependencies.md) (embedded UI),
[harness-and-ci](../docs/design/harness-and-ci.md) (`ui`, `ui-e2e`, CI build order)
Parity rows: `GET /dashboard` + fixed asset paths + CSP, shell (rail, top bar, hash router, live poll, issues, connection strip,
shortcuts, dark/light theme, no-flash init), Overview, Requests.
Reference: ghc-proxy `ui/`, `src/routes/dashboard/{route,embedded-ui}.ts`, `scripts/build-ui.ts`, `docs/design/dashboard-observability.md`.

## Intended advance

Every tier-1 (and green tier-2) binary serves the dashboard from inside itself, in ghc-proxy's
visual language with a dark/light toggle. Overview and Requests work against live traffic.

## Provisional contract

1. **Observable pass condition.**
   - The startup banner gains ghc-proxy's `Dashboard` line (`http://127.0.0.1:<port>/dashboard`,
     `startup-banner.ts:18-23`), left out by 0004.
   - `build.fsx ui` passes: frozen pnpm install, Vitest, `svelte-check` with 0 warnings,
     precompression, `manifest.json`. All UI configs are `.ts` (`vite.config.ts` with inline Svelte
     options, `vitest.config.ts`, `playwright.config.ts`), and `filetype-guard` passes with no
     waiver.
   - `ui-contract` now also generates `ui/src/lib/contract.generated.ts` from the 0016c schema
     snapshots via `json2ts`; `--check` fails on drift of either output.
   - CI's `ui` job uploads `artifacts/ui` and every publish job embeds it. `smoke --require-ui`
     passes on all three tier-1 RIDs, fetching `/dashboard`, `/dashboard/assets/app.js`,
     `app.css` and `/dashboard/theme-init.js` with `br`, `gzip` and identity, and checking
     byte-equal content, correct `Content-Encoding`, the five base headers (`Cache-Control:
     no-store`, CORP, Referrer-Policy, nosniff, `X-Frame-Options: DENY`) on every response, and
     the full CSP on the HTML shell only (security.md). No ETag is sent.
   - A build without `artifacts/ui` still succeeds and answers 503 with the base headers and CSP.
   - `build.fsx ui-e2e` (Playwright, TS) passes against the AOT binary + mock in both themes:
     - theme persisted with no flash (the computed background matches the stored theme before
       the bundle loads);
     - Overview shows live request counts;
     - Requests filters and the detail pane work.
   - Screenshots are attached as CI artifacts (informational).
2. **Judging artifact.** `build.fsx gate --group ui`; the PR CI run.
3. **Failure control.** Views use only the generated contract client. Hand-written API types fail
   review.
4. **Out of scope.** Accounts, Models, Behavior (0018); M365 panel (0020).
5. **Evidence plan.** Asset size table (raw/br/gz); binary size delta per RID; e2e results.
6. **Mergeable alone.** Yes.
