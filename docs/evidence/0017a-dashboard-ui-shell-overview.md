# 0017a - Dashboard UI shell and Overview evidence

Goal 0017a ships the embedded Dashboard UI: the `DashboardShell` serving slice (shell + three exact
assets + 503 not-built paths + precompressed variants), the `ui/` Svelte/TypeScript tree with the
shell and Overview for the single `overview` view, `build.fsx ui` (Vite build, CSP policy, Vitest,
svelte-check, gzip budgets, BCL precompression, 13-file `artifacts/ui` manifest), the extended
`ui-contract [--ts]` TypeScript generation, the startup banner `Dashboard` line, and the CI/harness
wiring that embeds the bundle on every shipped RID. Behavior is pinned to ghc-proxy
`ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f`; the product name, storage keys and title are `ghcp`.

Owner policy (2026-12-28): generated mutation descriptors and red/green logs are local or CI
artifacts and are **not** committed for this goal. The mutation table below therefore records the
planned mechanical proofs with `not run` logs; `count-thresholds.json`, the hand-written probes and
this document are committed.

## Done when

1. `dotnet fsi build.fsx -- gate --group build` and `-- gate --group guards` pass (the contract check
   now lives in the `ui` group; Naming R8 passes; `DashboardContractExportTests.CheckModeFailsOnDrift`
   is updated for the `ui/` tree).
2. `dotnet fsi build.fsx -- ui --check` validates the four-file `ui/dist`, the CSP policy, the 15
   Vitest suites, `svelte-check --fail-on-warnings` and the gzip budgets without writing
   `artifacts/ui`; `dotnet fsi build.fsx -- ui` writes exactly 13 files under `artifacts/ui`.
3. Targeted TUnit runs pass: `DashboardAssetIndexTests` (8), the four `DashboardShell*` judging
   classes (5 cases), `DashboardShellRouteTests` (12), `DashboardStartupBannerTests` (1), and the
   updated `StartupBannerTests` (11) / `BannerDrainTests` (8); `test` and `test --aot` are green.
4. `dotnet fsi build.fsx -- self-test --filter ui-contract.drift` prints PASS for schema drift **and**
   TypeScript drift; `naming-guard`, `filetype-guard`, `loc-guard`, `lockfile-guard` are green.
5. `dotnet fsi build.fsx -- publish` reports `ui embedded: true` on the host RID;
   `dotnet fsi build.fsx -- smoke --no-publish --require-ui` passes the two 0017a checks, and
   `-- smoke --no-publish` without a built UI still passes through the 503 path.
6. `evidence-guard --json` reports no findings; CI captures the 0017a filtered counts from the Gate
   TRX; `asset-size.json`, `binary-size.json`, `fixtures.manifest.json`, `probes.manifest.json` and
   `scope-coverage.json` are complete.
7. `dotnet fsi build.fsx -- gate --group all` is green and every CI job is green with the UI embedded.

## Base-red proof

Recorded on the implementation base commit (`origin/main` `b40d8fee`, no 0017a code):

| Command | Exit | Observed |
|---|---:|---|
| `dotnet fsi build.fsx -- ui-contract --check` | 1 | the extended TypeScript step reports the missing `ui/src/lib/contract.generated.ts` |
| `dotnet fsi build.fsx -- ui` | 2 | `unknown command: ui` (the command is added by this goal) |
| `dotnet fsi build.fsx -- test --filter "/*/*/DashboardAssetIndexTests/*"` | 1 | `0 cases matched filter '/*/*/DashboardAssetIndexTests/*'` (`FilterOutcome.fs:15-17`) |
| `dotnet fsi build.fsx -- smoke --require-ui` | 2 | `unknown option: --require-ui` (the flag is added by this goal) |

The base tree has no `ui/`, no `DashboardShell/`, no `Dashboard` banner line and no `/dashboard`
route; the existing 0016a/b/c suites are green on base.

## Must-fail checks

Five mechanical mutations, each restored before the next run. Proofs fail only in the mutated run and
pass when restored; generated logs stay local (owner policy).

## Mutation proofs

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| s01 | `src/Ghcp/Features/DashboardShell/DashboardShellHandler.cs:63` — serve the identity bytes regardless of `Accept-Encoding` | `Ghcp.HostTests.DashboardShellRouteTests.AssetsServeIdentityBrotliAndGzipVariants` | not run | not run | not run |
| s02 | `src/Ghcp/Features/DashboardShell/DashboardShellHandler.cs:49` — omit the CSP header on the shell HTML | `Ghcp.HostTests.DashboardShellRouteTests.ShellServesEmbeddedHtmlWithCspAndBaseHeaders` | not run | not run | not run |
| s03 | `src/Ghcp/Features/DashboardShell/DashboardAssetIndex.cs:200` — accept a declared hash without comparing the computed SHA-256 | `Ghcp.CodecTests.DashboardAssetIndexTests.ManifestHashMismatchFails` | not run | not run | not run |
| s04 | `.harness/UiContract.fs:110` — skip the TypeScript comparison in `--check` | `harness:ui-contract.drift` | not run | not run | not run |
| s05 | `src/Ghcp/Features/StartCommand/StartupBanner.cs:33` — drop the `Dashboard` line | `Ghcp.CodecTests.StartupBannerTests.ColouredBannerMatchesConsolaBytes` | not run | not run | not run |

## Counts

Threshold rows are minimums; the CI capture derives each class count from the single Gate TRX.

| Class | Project | Threshold | Composition |
|---|---|---:|---|
| `DashboardAssetIndexTests` | `Ghcp.CodecTests` | 8 | manifest validation, missing/extra file, schema, content type, hash mismatch, resource mapping, manifest never served |
| `DashboardShellThresholdsTests` | `Ghcp.CodecTests` | 1 | `count-thresholds.json` and `ui-counts.json` equal the probe oracles entry-for-entry |
| `DashboardShellMutationPlanTests` | `Ghcp.CodecTests` | 1 | the five planned mutations carry unique ids, real source coordinates and the cited proof tests |
| `DashboardShellProvenanceTests` | `Ghcp.CodecTests` | 2 | fixture/probe manifests claim every file with SHA-256; generated TypeScript root names, aliases and schema stems match the fixed table |
| `DashboardShellMatrixCoverageTests` | `Ghcp.CodecTests` | 1 | `scope-coverage.json` maps every 0017a scope to tests, suites, mutations and smoke checks |
| `StartupBannerTests` | `Ghcp.CodecTests` | 11 | updated in place for the `Dashboard` line (case count unchanged) |
| `DashboardShellRouteTests` | `Ghcp.HostTests` | 12 | shell/assets/CSP/variants/503/404/guard/activity exclusion |
| `DashboardStartupBannerTests` | `Ghcp.HostTests` | 1 | wildcard bind still prints the loopback dashboard URL |
| `BannerDrainTests` | `Ghcp.HostTests` | 8 | updated in place for the `Dashboard` line (case count unchanged) |

## Vitest counts

| Suite | Cases | Composition |
|---|---:|---|
| `ui/src/lib/router.test.ts` | 7 | empty/`#/` overview, unknown view replace, param keep/drop, buildHash defaults, title/announce/focus, one-shot section, revisit/replaceParams |
| `ui/src/lib/poller.test.ts` | 10 | initial load/faults, 2000 ms interval, lock coalescing/priority, live off/hidden/lock drop, retry scope, metadata refresh states, connection transitions, restart reset, visibility |
| `ui/src/lib/theme.test.ts` | 4 | init pref, set system/light/dark, data-theme apply, followSystem |
| `ui/src/theme-init.test.ts` | 3 | stored light/dark before first paint, system preference, storage failure |
| `ui/src/lib/shortcuts.test.ts` | 6 | key mapping, modifier/editable/dialog guards, `/` no-op, `l`, `?`, persisted off switch |
| `ui/src/lib/insights.test.ts` | 14 | C1/C2, F1 per scope, F2, H1-H3, Q1-Q4, R1-R5, A1/P1/dismiss, ordering, worstTone/summarySentence |
| `ui/src/shell/shell.test.ts` | 10 | rail, top bar, live toggle, theme switch, connection strip, issues popover, refresh metadata, shortcuts dialog/announcer, responsive, no dead links |
| `ui/src/views/overview/overview.test.ts` | 14 | summary/issues, cluster tiles, non-link tiles, derived strip, stale/paused, quota states, auth rows, M365 upstream row, skeletons/aria |
| `ui/src/components/components.test.ts` | 5 | Tag/Tone, Meter/Tag aria, Panel/ViewHeader, FaultStrip/EmptyState/Nil, CodeBlock/Kv/Segmented/Icon |
| `ui/src/lib/api.test.ts` | 4 | overview/accounts success, error envelope, network error, refresh POST shape |
| `ui/scripts/build-policy.test.ts` | 6 | self-test positive, inline script, inline style/handler, eval/Function, external origin, theme-init order |
| `ui/src/lib/format.test.ts` | 6 | duration, number, percent, clock/date, relative time, boundaries |
| `ui/src/lib/samples.test.ts` | 5 | sampleFrom, ring cap, throughput/premium used, spark/buckets, isRestart |
| `ui/src/lib/tone.test.ts` | 3 | tone whitelist/unknown, statusText, quotaTone/httpTone boundaries |
| `ui/src/shell/nav.test.ts` | 5 | view label/title, active rail, issue badge tone, context account fallback, hash link validity |

## Smoke checks

Both run only under `--require-ui`; every CI tier-1 and egress-deny gate-tests smoke and the tier-2
smoke embed the bundle and require it.

- `Goal 0017a dashboard UI shell and assets` — shell HTML with exact CSP, the three assets with exact
  content types, `Vary: Accept-Encoding`, br/gzip/identity byte and SHA-256 equality with
  `artifacts/ui`, no CSP/ETag on assets, 404 for an unknown asset path.
- `Goal 0017a dashboard access guard on shell and assets` — loopback 200; foreign `Origin`,
  cross-site `Sec-Fetch-Site` and non-loopback `Host` all 403 with the base headers and no CSP;
  unknown asset path 404.

## Asset sizes

Committed in `asset-size.json` (generated from the built `artifacts/ui`).

## Binary sizes

`binary-size.json` records `baseBytes` (base commit without UI), `headNoUiBytes` (this commit, no
`artifacts/ui`) and `headBytes` per measured RID, isolating the embedded payload from the shipped
growth. Win-x64 is measured locally with three Release NativeAOT publishes on this host:

| RID | baseBytes | headNoUiBytes | headBytes | delta (embedded) | growthBytes |
|---|---:|---:|---:|---:|---:|
| `win-x64` | 24 724 480 | 24 788 480 | 24 987 136 | 198 656 | 262 656 |

`delta = headBytes - headNoUiBytes` is the embedded bundle cost; `growthBytes = headBytes -
baseBytes` is the shipped growth. The linux-x64 row is filled from the CI tier-1 artifact
(cross-RID NativeAOT publish needs the linux toolchain).

## Scope coverage

`scope-coverage.json` maps the four 0017a scopes — serving, tooling/contract TypeScript, shell and
Overview, CI/evidence — to their test classes, Vitest suites, mutations and smoke checks, and lists
every parity row tag owned by 0017a.

## Deviations

- `@playwright/test` is pinned in `ui/package.json` for 0017b; 0017a ships no `ui-e2e` command.
- The UI build rewrites gzip header byte 9 (OS) to 255 (`unknown`) so the precompressed bytes and
  their pinned SHA-256 match on every RID; `GZipStream` otherwise stamps the compressing platform
  into that header byte. The deflate payload is platform independent and byte-identical.
- The shell response is identity-only (`Vary: Accept-Encoding`, no `Content-Encoding`); the
  precompressed variant negotiation applies to the three fixed assets, matching the
  Host/smoke checks.
- Mutation descriptors and logs are not committed (owner policy 2026-12-28).
