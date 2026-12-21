# Goal 0008 oracle-fixture generators

- Reference tree: a read-only `ghc-proxy` checkout at
  `a2ace268cae2ffef08ea228d3b350da9bf089b71` (v0.12.6; `ghc-proxy-commit.txt`).
- Runtime: Bun `1.4.5` (`bun-version.txt`). Run from the OS temp dir. Set `NODE_PATH` to a
  directory containing the pinned checkout under the name `ghc-proxy` with its dependencies
  installed. `GHCP_REPO_ROOT` selects the fixture output root.
- Host: Windows 11, win-x64; run 2026-12-18.

## Generator scripts and exact commands

```text
cd "$TEMP"
export NODE_PATH=Q:/repos # if Q:/repos/ghc-proxy is the pinned checkout
export GHCP_REPO_ROOT=Q:/repos/ghcp-wt/g0008
bun Q:/repos/ghcp-wt/g0008/docs/evidence/0008-responses-passthrough/probes/generate-request-fixtures.ts
bun Q:/repos/ghcp-wt/g0008/docs/evidence/0008-responses-passthrough/probes/generate-validation-fixtures.ts
bun Q:/repos/ghcp-wt/g0008/docs/evidence/0008-responses-passthrough/probes/generate-response-fixtures.ts
bun Q:/repos/ghcp-wt/g0008/docs/evidence/0008-responses-passthrough/probes/generate-resource-fixtures.ts
bun Q:/repos/ghcp-wt/g0008/docs/evidence/0008-responses-passthrough/probes/generate-bench-scenarios.ts
bun Q:/repos/ghcp-wt/g0008/docs/evidence/0008-responses-passthrough/probes/p1-p8-probe.ts
```

Every generator imports ghc-proxy `src/` and executes `createServer`/the imported validator
against a stubbed `globalThis.fetch` (non-loopback throws; `configureUpstreamRequestQueue({
maxRetries: 0 })`; `authStore.copilotToken` set to a dummy; `useFunctionApplyPatch` toggled through
`configStore.isFunctionApplyPatchEnabled`). The raw stdout of each generator is committed as
`<script>.out.txt`; each line is `wrote <repo-relative path> sha256=<hex>`.

- `generate-request-fixtures.ts`: 89 cases under
  `tests/Ghcp.CodecTests/Fixtures/CopilotResponsesWire/`: 80 accepted cases
  (`.in/.oracle/.out.responses/.meta`) plus RFC 6902 `legacy-upgrade`, `deprecated-dropped`,
  `responses-schema-annotation-scope` deltas, and 9 rejected 400 cases
  (`.in/.oracle/.meta`, `.oracle.json` is the ghc-proxy error body, no upstream call).
- `generate-validation-fixtures.ts`: 111 invalid cases under
  `tests/Ghcp.CodecTests/Fixtures/OpenAiResponsesProtocol/invalid/`, driven by the ghc-proxy zod
  schema in both create and `input_tokens` modes, including superRefine union flattening and
  `tool_choice`/`apply_patch` toggles and raw-literal `±Infinity` overflow inputs.
- `generate-response-fixtures.ts`: 43 response cases under
  `Fixtures/CopilotResponsesWire/response/` covering stream framing, identity stabilization,
  terminal observation, non-stream JSON/201/failed/non-JSON, and `stream:true` + JSON.
- `generate-resource-fixtures.ts`: 52 resource cases under
  `tests/Ghcp.HostTests/Fixtures/ResponsesResources/` (`.request/.upstream/.oracle/.expected`)
  for `input_tokens`, retrieve query rebuild/400s/encoding (including `+` in ids and 2xx
  diagnostic headers, and `starting_after` hex rounding to the nearest IEEE-754 double), `input_items`
  bounds/order, DELETE, upstream errors
  404/empty/text/429/529/204/timeout/refused and header profiles.
- `generate-bench-scenarios.ts`: `bench/scenarios/s7/` with `request.json` (20480 bytes),
  `response.sse` (drifting ids), ghc-proxy `response.client.sse`, and
  `upstream.responses.{json,oracle.json,meta.json}`; updates `scenarios.json` S7
  (`stage: "pre-parity"`).
- `p1-p8-probe.ts`: route/body/order/schema/apply_patch/header/built-in-tool checks from the
  contract's Oracle findings; raw output is `p1-p8.out.txt`.

## Provenance and integrity

`ResponsesOracleProvenanceTests` (CodecTests) verifies that every fixture file under the three
`Fixtures/` trees and `bench/scenarios/s7/` is named in exactly one committed manifest with a
matching SHA-256, that every oracle/expected inventory is covered, and that each
`generate-*.ts` imports and calls an approved ghc-proxy `src/` oracle entrypoint by module and
original export name (TypeScript AST with lexical scope resolution; shadowed bindings and
non-entrypoint imports such as `configureUpstreamRequestQueue` do not count). Re-run proof: every
generator is re-run from the reviewed checkout into a clean scratch tree (only the committed
`scenarios.json` without S7 is seeded as input) with `set -eu`, and
`git diff --no-index --exit-code` against the committed trees, generator manifests and
`scenarios.json` prints nothing; the command and empty output are committed as
`probes/regenerate.txt`.

## Dated OpenAI citations (section G)

Fetched 2026-12-18 from `developers.openai.com/api/reference/resources/responses/methods/create`
(`platform.openai.com/docs/api-reference/responses/create` redirects there):

- MCP `connector_id`: "This field is deprecated for models released after September 1, 2026. Use
  `server_url` ... or `tunnel_id` ..."
- `prompt_cache_retention`: "Use `prompt_cache_options.ttl` instead."
- `prompt`: saved prompts shut down 2026-11-30.
- `reasoning.generate_summary`: no deprecation line found in the reference; action `upgrade` is the
  owner decision (operator Q2 2026-12-18) recorded under delta `legacy-upgrade`.

Goal 0008 extends the Goal 0005b guard with the Responses list in `.harness/deprecated-fields.json`.
The guard scans `*.out.responses.json`, S7 upstream and the two Responses POST capture paths.
