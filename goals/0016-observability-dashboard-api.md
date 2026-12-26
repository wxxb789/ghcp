# 0016 - Observability, dashboard API, CORS, correlation, contract export

Status: Provisional
Activation: refine against accepted earlier goals first.
Prerequisite: 0013a and 0013b accepted
Design: [canonical-ir section 2](../docs/design/canonical-ir.md) (dashboard N + M), [security](../docs/design/security.md),
[harness-and-ci](../docs/design/harness-and-ci.md) (`ui-contract`), [performance](../docs/design/performance.md) (regression rule)
Parity rows: request activity store, console request log, effect counters, quota projection, `x-request-id`, loopback CORS,
dashboard access guard, `GET /dashboard/api/{overview,requests,models,behavior}`, `POST /dashboard/api/refresh`, account API routes.
Reference: ghc-proxy `src/observability/*`, `src/lib/{request-logger,cors-policy}.ts`, `src/routes/dashboard/{route,handler,contract,metadata-refresh}.ts`,
`docs/design/dashboard-observability.md`.

## Intended advance

Every request is observable (metadata only), and the dashboard's server side is complete and
contract-typed. `tools/Ghcp.ContractExport` + `ui-contract` produce checked-in JSON Schema
snapshots (`contract/dashboard/*.schema.json`). The TS client is generated from them in 0017, once
`ui/` exists.

## Provisional contract

1. **Observable pass condition.**
   - Lifecycle records are complete for JSON, SSE, refused and aborted requests, including the
     `PassthroughDecision` path and the Responses terminal-observer outcomes (`response_failed`,
     `response_stream_eof`) from 0008. Preflights are not recorded, and the ring is bounded at 256.
   - The guard rejects each of: non-loopback peer, non-loopback host, cross-site `Sec-Fetch-Site`,
     foreign `Origin`, a mutation with a non-JSON `Content-Type`, and a JSON-body route without
     `Content-Type`. It accepts bodyless `refresh` and `DELETE accounts/:name` without one.
   - Every dashboard API response carries the five base headers, including `Cache-Control:
     no-store` (security.md).
   - CORS is loopback-only.
   - Account API mutations (`AccountRegistry.addAccount` / `removeAccount` / `setDefaultAccount`, moved from
     0013b by the P2-1 owner ruling) run through the 0013b transaction/journal with in-journal runtime-table
     publication and its rollback/republish rules; their 409/404/400/500 messages, the registry snapshot
     `GetSnapshot()` (sorted by name with `StringComparer.InvariantCulture`, matching ghc-proxy
     `manager.ts:196-202`'s `localeCompare`), the 27 moved `AccountManagementMutationTests` cases, and the
     `GitHubTokenStore` create-only and remove-account operations (including the
     `credentials.json at <path> ... . The file was left unchanged.` messages) land here. Active-account
     replacement picks the first remaining account name sorted with `StringComparer.Ordinal` (code-unit order,
     matching `credentials.ts:182`'s `.sort()`), and a removed account's refresh loop is stopped only after the
     journal commits.
   - A redaction test confirms no fixture token, prompt or body string appears in any projection
     or log line.
   - `ui-contract --check` (schema snapshots only) passes, and fails on an induced contract drift
     (self-test). No `ui/` or pnpm is involved.
   - `bench compare` of S1 before/after reports no regression.
2. **Judging artifact.** `build.fsx gate`; compare output.
3. **Failure control.** Recording must stay allocation-light. A regression is fixed, not waived.
4. **Out of scope.** Svelte views (0017-0018); M365 routes (0019b).
5. **Evidence plan.** A projection -> test table; redaction evidence; compare output.
6. **Mergeable alone.** Yes (API usable with curl).
