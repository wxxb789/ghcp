# Goal 0005 oracle probes and fixture generators

- Reference tree: `Q:/repos/ghc-proxy` at commit `a2ace268cae2ffef08ea228d3b350da9bf089b71`
  (v0.12.6), read-only; `ghc-proxy-commit.txt`.
- Runtime: Bun `1.4.5` (`bun-version.txt`); scripts import the ghc-proxy TypeScript sources directly.
- Host: Windows 11, win-x64; run 2026-12-17.

## Fixture generators (committed fixtures were produced by these files)

```text
bun run generate-request-fixtures.ts Q:/repos/ghc-proxy Q:/repos/ghcp-wt/g0005
bun run generate-response-fixtures.ts Q:/repos/ghc-proxy Q:/repos/ghcp-wt/g0005
bun run generate-invalid-fixtures.ts Q:/repos/ghc-proxy Q:/repos/ghcp-wt/g0005
```

- `generate-request-fixtures.ts` imports `parseOpenAIChatPayload`,
  `normalizeChatRequestContext` and `OpenAIChatAdapter.toCapiPlan`; applies the handler's
  `max_output_tokens` default; emits `CopilotChatWire/<case>.{in,oracle,out.chat,meta}.json` (111
  cases, including the removal-before-indexed-op cases and the legacy reference additions
  `functions-tool-choice-named`, `functions-tool-choice-named-tools-null` and
  `functions-tool-choice-null-function-call`; `tools`/`tool_choice: null` count as absent per op 0)
  and
  `bench/scenarios/s1/upstream.chat.{json,oracle.json,meta.json}`. Oracle output and
  expected output differ only by the documented deltas in `meta.deltas` (RFC 6902 patches):
  `chat-token-field` and `legacy-upgrade`. The generator treats `functions[*]` items without
  `parameters` by deriving the expected upgraded `tools` entry from the oracle original plus the
  legacy-upgrade delta (the zod schema accepts optional `functions[*].parameters`). Output:
  `generated 111 request fixtures, failures=0` (including `lone-surrogate`).
- `generate-response-fixtures.ts` imports `OpenAIChatAdapter.fromCapiResponse`,
  `serializeStreamChunk`, `createChatCompletionsStrategy`, `runStrategy` and `sseAdapter`; emits
  `CopilotChatWire/response/<case>.{upstream,oracle,client}.{json,sse}` and `.meta.json` (35
  cases). `nonstream-nochoices` records oracle SSE `[]` and the `chat-response-no-choices` patch
  to the 500 error body. Output: `generated 35 response fixtures, failures=0`.
- `generate-invalid-fixtures.ts` emits 147 cases. It uses `parseOpenAIChatPayload` for validation
  and `OpenAIChatAdapter.toCapiPlan` for the 22 accepted requests, recording the shaped request with
  `oracleStatus: 200`. Malformed requests and Content-Type rejections use Elysia `app.handle`.
  The generated changes are property-level RFC 6902 patches, not root replacements.
  The legacy-reference additions (`tool-choice-only-in-functions-with-tools`,
  `tool-choice-undeclared-with-tools-and-functions`, `functions-tool-choice-undeclared`) pin the
  effective-declaration rejections where ghc-proxy also rejects.
  Output: `generated 147 invalid fixtures, failures=0`.

All oracle fixtures carry `meta.sources` with the ghc-proxy source lines reproduced and
`meta.deltas` with allowed delta ids only; the CodecTests integrity assertions apply the patches in
order and compare canonical JSON / SSE event lists.

## Q7 stream probe (`runStrategy` + chat strategy + `sseAdapter`)

```text
bun run stream-probe.ts Q:/repos/ghc-proxy > stream-probe.out.txt
```

Output (`stream-probe.out.txt`): `stream:true + JSON body` yields `SSE []`; `stream:false + SSE
body` throws `SyntaxError: JSON Parse error: Unexpected identifier "data"` (500 parity); a
`nonstream` body without `choices` is treated as a stream and yields `SSE []` (revised: delta
`chat-response-no-choices`); a non-JSON frame, a frame without `choices`, or `delta: null` ends the
stream silently after the prior frames (no `[DONE]`); `delta: 5` projects to `{}` and continues;
multi-`data:` events are joined and re-emitted as one line; `id:`/`event:` are preserved and
comments/`retry:`/empty data are dropped.

## Validation and Content-Type probes

```text
bun run validation-probe.ts Q:/repos/ghc-proxy  # normalized output: validation-probe.clean.txt
bun run validate-order-probe.ts Q:/repos/ghc-proxy
bun run order-probe2.ts Q:/repos/ghc-proxy
bun run ct-probe.ts Q:/repos/ghc-proxy > ct-probe.out.txt
bun run bom-probe.ts Q:/repos/ghc-proxy
```

- `validation-probe.clean.txt` records every zod rule, union flattening/dedup, `details` ordering
  and the integer domain (`2^53`, `2^53-1`, `1e20`, `1.0`, `-0`, `1.5`, `1e400`).
- The order probes record that object-level `superRefine` (`top_k`, undeclared `tool_choice`) runs
  after field/message issues unless a field issue is `invalid_type`/`invalid_value` (aborted);
  `too_small`/`too_big`/custom issues do not abort it.
- `ct-probe.out.txt` records ghc-proxy's Elysia body parser: missing Content-Type and `text/plain`
  give root `invalid_type`; `Application/JSON` is not parsed (`undefined`);
  `application/x-www-form-urlencoded` is parsed as a form (`model`/`messages` missing);
  `application/json; charset=utf-8` is parsed as JSON.
- `bom-probe.ts` reaches the empty-model `too_small` issue with a BOM-prefixed request, then
  shapes a valid BOM-prefixed request as `{"model":"m","messages":[{"role":"user","content":"x"}]}`
  without a BOM. The probe does not dispatch either request upstream.
