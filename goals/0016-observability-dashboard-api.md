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

At activation this provisional scope combines dashboard observability/contract export with the device-auth
add-account session orchestration, the 27 moved registry-mutation cases and the credential create/remove
operations; expect to split it into separate goals under the 12 h ceiling before dispatch.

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
     0013b by the P2-1 owner ruling) and the dashboard `POST .../accounts/bootstrap` route
     (`src/routes/dashboard/route.ts:301`) run through the 0013b transaction/journal. They own the runtime-table
     publish/republish semantics: in-journal publish publishes the new runtime table before the journal commits and
     republishes the previous committed table on failure (`manager.ts:754-794`, `republishCommittedTable`
     `:786-794`); while routing has not been enabled yet (a bootstrap mutation), the previous committed table is
     the unrouted legacy table (`manager.ts:788-792`), so 0016 provides the table operation that restores it
     (0013a does not port `disableRouting()`). Their 409/404/400/500 messages, the registry snapshot
     `GetSnapshot()` (sorted by name with `StringComparer.InvariantCulture`, matching ghc-proxy
     `manager.ts:196-202`'s `localeCompare`), and the `GitHubTokenStore` create-only and remove-account operations
     (including the `credentials.json at <path> ... . The file was left unchanged.` messages) land here.
     Active-account replacement picks the first remaining account name sorted with `StringComparer.Ordinal`
     (code-unit order, matching `credentials.ts:182`'s `.sort()`).
   - The moved registry-mutation cases land in a distinct 0016 class `DashboardAccountMutationTests` (it does not
     start with `AccountManagementMutation`, so the trx-counts `classPattern` prefix rule cannot collide with
     0013b's class): the 27 add/remove/default rows from 0013b's old `AccountManagementMutationTests` (add: persists
     credential+routing in journal; publishes runtime table in journal; credential write failure rollback; routing
     write failure restores credential; commit failure rollback; rollback failure recovery message; existing
     account 409; existing hostname 409; base hostname 400; reserved m365 409; invalid name 400; invalid hostname
     400; invalid GHE tenant 400; routing disabled 409. remove: persists credential+routing; credential write
     failure rollback; routing write failure restores credential; last account deletes credentials; active-account
     replacement first sorted; default account 409; only account 409; missing 404; refresh cleanup stopped after
     commit. default: persists+publishes; same default no-op; missing 404; routing disabled 409), plus the moved
     `rebase: drops removed target hostnames` row (the `removedTargets` branch of `rebaseAccountRoutingUpdate`,
     `account-routing.ts:130-140`, reachable only from these remove/default mutations that pass `previous`) and
     `errors/publish: failed publish republishes previous` (29 cases in the class). Mutation **m05** (moved from
     0013b with the republish code and test row) skips republishing the previous committed table after a failed
     in-journal publish, leaving the new table live. The rebase `previous` default and bootstrap-reachable branch
     stay in 0013b; 0016 adds the `previous`-carrying mutations and the `removedTargets` branch.
   - Deferred from 0013a and verified here, where the production callers exist: in-flight requests keep their
     captured runtime across a runtime-table publish; unchanged runtimes keep their object identity across a
     publish; a default-account change moves only the base hostname and the `127.0.0.1` alias, leaving every
     dedicated hostname on its own account; and a removed account's refresh loop is stopped only after the journal
     commits.
   - A redaction test confirms no fixture token, prompt or body string appears in any projection
     or log line.
   - `ui-contract --check` (schema snapshots only) passes, and fails on an induced contract drift
     (self-test). No `ui/` or pnpm is involved.
   - `bench compare` of S1 before/after reports no regression.
2. **Judging artifact.** `build.fsx gate`; compare output.
3. **Failure control.** Recording must stay allocation-light. A regression is fixed, not waived.
4. **Out of scope.** Svelte views (0017-0018); M365 routes (0019b).
5. **Evidence plan.** A projection -> test table; the `DashboardAccountMutationTests` rows above with mutation
   `m05` (failed in-journal publish republish) red/green logs; redaction evidence; compare output.
6. **Mergeable alone.** Yes (API usable with curl).
