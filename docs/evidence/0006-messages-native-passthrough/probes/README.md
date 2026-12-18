# Goal 0006 oracle-fixture generators

- Reference tree: `Q:/repos/ghc-proxy` at commit `a2ace268cae2ffef08ea228d3b350da9bf089b71`
  (v0.12.6), read-only; `ghc-proxy-commit.txt`.
- Runtime: Bun `1.4.5` (`bun-version.txt`). The scripts import the ghc-proxy TypeScript sources via
  absolute `file:///Q:/repos/ghc-proxy/...` URLs and write into `Q:/repos/ghcp-wt/g0006`.
- Host: Windows 11, win-x64; run 2026-12-18.

## Generator scripts and exact commands

```text
cd Q:/repos/ghc-proxy
bun C:/Users/lhan/AppData/Local/Temp/g0006-gen-invalid.mjs
bun C:/Users/lhan/AppData/Local/Temp/g0006-gen-requests.mjs
bun C:/Users/lhan/AppData/Local/Temp/g0006-gen-responses.mjs
bun C:/Users/lhan/AppData/Local/Temp/g0006-gen-family.mjs
bun C:/Users/lhan/AppData/Local/Temp/g0006-gen-bench.mjs
bun C:/Users/lhan/AppData/Local/Temp/g0006-gen-errorroute.mjs
```

The scratch originals are copied verbatim here as `generate-invalid-fixtures.ts`,
`generate-request-fixtures.ts`, `generate-response-fixtures.ts`,
`generate-model-resolution-fixtures.ts`, `generate-bench-scenarios.ts` and
`generate-error-route-fixtures.ts` (the `.ts` extension matches the Goal 0005 probe archive;
`filetype-guard` forbids tracked `.mjs` files).

- `generate-invalid-fixtures.ts` imports ghc-proxy's Anthropic Messages zod schema and Elysia
  `app.handle` and writes 86 invalid fixture cases under
  `tests/Ghcp.CodecTests/Fixtures/AnthropicMessagesProtocol/invalid/`.
  Recorded output: `generate-invalid-fixtures.out.txt`.
- `generate-request-fixtures.ts` imports `normalizeAnthropicRequestContext`,
  `processAnthropicBetaHeader`, `rewriteModel`, the native sanitizer sequence,
  `clampMessagesOutputTokens` and `sanitizeNativeMessagesPayloadForCopilot`, and emits 72 request
  cases under `tests/Ghcp.CodecTests/Fixtures/CopilotMessagesWire/` plus their oracle/expected
  bodies and RFC 6902 deltas. Recorded output: `generate-request-fixtures.out.txt`.
- `generate-response-fixtures.ts` emits 31 response fixtures under
  `Fixtures/CopilotMessagesWire/response/` covering the `fetch-event-stream` field rule, Elysia
  `sse()` re-framing, multiline data, CR/CRLF, unterminated frames, non-stream JSON and
  `stream:true`/`false` response modes. Recorded output: `generate-response-fixtures.out.txt`.
- `generate-model-resolution-fixtures.ts` runs the ghc-proxy chain `rewriteModel` then
  `resolveModel(..., getModelFallbackConfig(...))` over catalogs A, B and C for 17 ids plus the
  `MODEL_FALLBACK_CLAUDE_HAIKU` env case (36 rows), writing
  `tests/Ghcp.CodecTests/Fixtures/ModelResolution/claude-family.oracle.json`. Recorded output:
  `generate-model-resolution-fixtures.out.txt`.
- `generate-bench-scenarios.ts` emits `bench/scenarios/s3` and `s4` (204800-byte Claude Code-shaped
  request, `response.json`, 200-event `response.sse`, `upstream.messages.{json,oracle.json,meta.json}`)
  and updates `scenarios.json` with S3/S4 `stage: "pre-parity"`. Recorded output:
  `generate-bench-scenarios.out.txt`.
- `generate-error-route-fixtures.ts` emits the 25 route-level fixtures under
  `tests/Ghcp.HostTests/Fixtures/ErrorDialect/` from the `throwUpstreamError` / `toErrorResponse`
  rules and the local error table; expected bodies apply the documented `runtime-error-message`,
  `messages-non-native-pending` and `chat-response-no-choices` deltas. Recorded output:
  `generate-error-route-fixtures.out.txt`.

## Anthropic citation for the Messages deprecated-field row

Fetched 2026-12-17: the Anthropic Messages API reference
(`platform.claude.com/docs/en/api/messages/create`) documents only `output_config.format`;
`output_format` is absent from the API and survives only as an SDK helper argument that sends it as
`output_config.format` (structured-outputs page). No request parameter is marked deprecated in that
reference. The guard itself (`deprecated-field-guard`) belongs to Goal 0005b per the stacking rule;
the Messages list `messages: ["output_format"]` is recorded in
`goals/0005b-deprecated-field-guard-bench-micro.md`.

## P-V / P-M deferral

Probes P-V (`X-GitHub-Api-Version`) and P-M (`anthropic-version`) are deferred (no live Copilot
call scheduled; operator Q2 rule). Fallback in effect: generative POSTs keep
`x-github-api-version: 2025-04-01`; Messages to Copilot sends no `anthropic-version`; no
`2026-10-21` request action runs. `docs/design/canonical-ir.md` section 4 records
"deferred (0006, 2026-12-17), fallback in effect" and `docs/design.md` lists Goal 0006c for later
adoption.
