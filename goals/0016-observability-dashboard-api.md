# 0016 - Observability, dashboard API, CORS, correlation, contract export

Status: Provisional
Activation: refine against accepted earlier goals first.
Prerequisite: 0013 accepted
Design: [canonical-ir section 2](../docs/design/canonical-ir.md) (dashboard N + M), [security](../docs/design/security.md),
[harness-and-ci](../docs/design/harness-and-ci.md) (`ui-contract`), [performance](../docs/design/performance.md) (regression rule)
Parity rows: request activity store, console request log, effect counters, quota projection, `x-request-id`, loopback CORS,
dashboard access guard, `GET /dashboard/api/{overview,requests,models,behavior}`, `POST /dashboard/api/refresh`, account API routes.
Reference: ghc-proxy `src/observability/*`, `src/lib/{request-logger,cors-policy}.ts`, `src/routes/dashboard/{route,handler,contract,metadata-refresh}.ts`,
`docs/design/dashboard-observability.md`.

## Intended advance

Every request is observable (metadata only), and the dashboard's server side is complete and
contract-typed. `tools/Ghcp.ContractExport` + `ui-contract` produce the TS client the UI goals
consume.

## Provisional contract

1. **Observable pass condition.**
   - Lifecycle records are complete for JSON, SSE, refused and aborted requests; preflights are not
     recorded; the ring is bounded at 256.
   - The guard rejects each of: non-loopback peer, non-loopback host, cross-site `Sec-Fetch-Site`,
     foreign `Origin`, non-JSON mutation.
   - CORS is loopback-only.
   - Account API mutations run through the 0013 transaction.
   - A redaction test confirms no fixture token, prompt or body string appears in any projection
     or log line.
   - `ui-contract --check` passes, and fails on an induced drift (self-test).
   - `bench compare` of S1 before/after reports no regression.
2. **Judging artifact.** `build.fsx gate`; compare output.
3. **Failure control.** Recording must stay allocation-light. A regression is fixed, not waived.
4. **Out of scope.** Svelte views (0017-0018); M365 routes (0019).
5. **Evidence plan.** A projection -> test table; redaction evidence; compare output.
6. **Mergeable alone.** Yes (API usable with curl).
