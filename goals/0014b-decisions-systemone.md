# 0014b - Decisions and System One

Status: Done (PR #58; 2026-12-28, 2026-12-27 contract lane r2; second contract split from former 0014 under the 12 h
ceiling with no waiver: 0014a ~10.75 h, 0014b ~11.75 h; combined ~22.5 h, band 21-24 h)

Prerequisite: merged **0012** (`28eb2963`, PR #22), **0013a** (`66f342b1`, PR #38) and **0013b**
(`039b0e2f`, PR #41), plus **0016a merged (required; Ready contract at `docs/design.md:191`, not yet
implemented on `462beb2c`)** and **0014a merged (required; this goal consumes 0014a's shared pieces
unchanged)**. 0016a owns
`RequestActivityAccessor`/`RequestActivityRecorder`, the endpoint classifier entries for `/decisions` and
`/systemone`, and the shared upstream diagnostic capture. Implementation starts only after 0016a and 0014a
land. This goal is the second of the two contracts split from former 0014; ordering is binding
**0014a -> 0014b**. From 0014a's merged result this goal consumes unchanged: `RequestLimits` and the
bounded `RequestBufferLease` overload, the global Kestrel JSON cap and `413` mapping, the public
success-diagnostic helper, `UpstreamDispatcher` body content-type support, the shared delta ids
`auxiliary-json-safety`, `auxiliary-content-type` and `auxiliary-response-bytes`, and the mock
catalog/model scaffolding and smoke helpers. It adds no fallback copies of those pieces.

**Split and ordering.** Split the former 0014 (2026-12-27, no waiver; combined recost ~22.5 h > 12 h) at the
wire seam described in [0014a](0014a-embeddings-images.md). Ordering is binding: **0014a merges first**,
then 0014b starts from 0014a's merged result and consumes its shared pieces unchanged (no parallel/free
ordering; 0014b is costed at 11.75 h with zero shared-plumbing work). 0014b owns: `Kernel/Decisions/` (public
`DecisionQuestionSet`/typed decision IR + `IDecisionInboundAdapter`/`IDecisionOutboundWire`),
`Decisions`, `SystemOne`, `CopilotDecisionsWire`, `CopilotSystemOneWire`, the 4 decision adapters, strict
request validation, native placeholder handling, Decisions → System One request/response translation, the
System One request/response validators, upstream error normalization (status→type, message/detail bounds,
question/component path mapping, `retry-after`-only), model admission (native `/v1/decisions` preferred,
System One fallback requiring `/v1/systemone`, `400` messages), `/v1/decisions` + `/v1/systemone` upstream
dispatch and request activity metadata. It adds no new config key, CLI flag, package or shared type outside
`Kernel/Decisions/`. Case split (new, exact): 0014b **127 Codec + 34 Host = 161**; series with 0014a **206
Codec + 74 Host = 280**, 32 mutations (14 + 18), 4 smoke checks (2 + 2). The activation PR creates this file
and replaces the old `0014` goal-table row/parity tags; the implementation PR marks `Done` and appends its
stem to `.harness/evidence-frozen.txt`.

**Pinned reference.** ghc-proxy at `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` (clean checkout at
`Q:/.tools/temp/ghc-proxy-ee0b3d56`, verified 2026-12-26). Every rule, message and threshold below cites that
commit. `docs/design/decisions-api.md` in that checkout is reference documentation, not a ghcp design doc.

## Why

Copilot serves both a native Decisions endpoint and a System One endpoint. Public `/decisions` accepts the
OpenAI Decisions request shape; if the selected model advertises `/v1/decisions` the body goes upstream with
only model/placeholder changes and the response comes back with original names restored; otherwise it
requires `/v1/systemone`, translates predicates/choices/scores to System One and maps answers back to the
public Decisions response. Public `/systemone` accepts the System One keyed shape directly, requires
`/v1/systemone` on the model, forwards the body with the resolved model, and validates the upstream response.
Validation is strict (unknown fields are 400, never silently dropped; lossy translation is rejected before
dispatch with a `translation_error` code), upstream errors are normalized with bounded message/details and
mapped paths, and request activity records metadata only. None of these surfaces exists before 0014b;
without them clients cannot use Decisions models.

## Starting point (post-0016a+0014a merge-base; anchors verified against `main` `462beb2c` plus the Ready
0016a/0014a contracts on 2026-12-27; re-verify every line anchor on the actual merge-base at implementation
start)

- **No decisions slices/routes or IR.** `src/Ghcp/Features/` has no `Decisions`, `SystemOne`,
  `CopilotDecisionsWire` or `CopilotSystemOneWire`; `src/Ghcp/Kernel/` has no `Decisions/`.
  `docs/design/slice-map.md:94,115,131` and `docs/design/canonical-ir.md:35` already reserve those names
  (`DecisionQuestionSet`, "2 + 2 adapters"). `GhcpEndpointMap.Map` (`GhcpEndpointMap.cs:15-27`) has no
  `/decisions` or `/systemone`; `GhcpApplication` DI (`:79-145`) registers neither handler.
- **Reusable foundations.** `ModelCatalog.SupportsEndpoint` (`ModelCatalog.cs:119-123`),
  `ModelCatalog.GetModelsAsync` (`:48-100`), `ModelResolver.Resolve` exact/dash-dot (`ModelResolver.cs:24-56`),
  `UpstreamDispatcher` admission/retry/timeout/exchange lease (0012), `ProxyError`/`ProxyErrorMapping`/
  `OpenAiErrorEncoder`, `JsonRewriteParser` (duplicate-key/invalid-UTF-8 rejection, AST nodes), and
  `RequestBufferLease` are present. After 0016a, `UpstreamFailureException` captures and copies the
  post-0016a diagnostic set `retry-after`, `x-github-request-id`, `x-ratelimit-*` with **no `x-request-id`**
  (`UpstreamFailureException.cs:80-94,131-150`; `RequestCorrelationMiddleware` owns response `x-request-id`);
  the public success-diagnostic helper is the one 0014a added to `UpstreamFailureException`, consumed
  unchanged (the pipeline's private copy remains at `GenerativePipelineRunner.cs:690-718`).
- **Observability after 0016a.** On the merge-base, `RequestActivity` and its accessor/recorder exist
  (0016a Required prerequisite) and the endpoint classifier lists `/decisions` and `/systemone`.
- **M365 gate absent.** `M365Target`/`M365TargetGate` are specified by the still-Provisional 0019b goal and
  are not in `src/`. Former 0014's "refused on M365 targets" condition cannot be implemented or tested in
  0014b; it is owned by 0019b's path allowlist (which must refuse `/decisions` and `/systemone`). 0014b adds
  no dead M365 check and does not claim that coverage. See Scope J.
- **Phase-2 plan (implementation guidance, not current code).** Reference modules under
  `Q:/.tools/temp/ghc-proxy-ee0b3d56/src/` and the pinned probe results in Section "Reference map" define
  every message, path and code; no ghcp placeholder for decisions exists.

## Reference map (ghc-proxy `ee0b3d56` → ghcp landing)

| Reference (`file:line`) | Contract rule | ghcp landing |
|---|---|---|
| `src/ingest/validation/decisions.ts:7-278`; `src/ingest/validation/shared.ts:17-52,204-226` | Decisions request is strict at top level and on nested objects: `model` string 1..1,048,576; `input` string ≤10,485,760 or array ≤131,072 of union items: message (`type:"message"` optional, role user/developer/system/assistant, content string ≤10,485,760 or array ≤16,384 parts, `phase` commentary/final_answer/nullable optional), `function_call` (arguments ≤1,048,576, call_id 1..64, name regex `^[\w.-]+$` 1..128, id optional nullable ≤1,048,576, namespace regex `^[\w-]+$` 1..64 nullable optional, status in_progress/completed/incomplete nullable optional), `function_call_output` (output string ≤10MB or array ≤16,384 parts input_text/input_image, call_id, id, status), `custom_tool_call` (input ≤1MB, call_id, name regex `^[\w-]+$` 1..64, id, namespace, status), `custom_tool_call_output` (output, call_id, id, status); parts strict: `input_text` text ≤10MB + `prompt_cache_breakpoint` strict `{mode?: "explicit"}` nullable optional; `input_image` image_url 1..1,073,741,824, detail low/high/auto/original nullable optional + breakpoint; `input_json` data plain object or array of plain objects, ≤256 KiB compact UTF-8, ≤32 container levels, ≤10,000 values; `output_text` text ≤10MB; `refusal` refusal ≤10MB; questions 1..400 of strict predicate (`instructions` string ≤1,048,576 or nonempty array ≤16,384 of input_text/input_image/input_json, optional `name` ≤1,048,576), choice (`choices` 2..255 of strict `{value: string ≤1,048,576 \| boolean, description? ≤1,048,576}`), score (`levels` 2..10 of strict `{label ≤1,048,576, description? ≤1,048,576}`); `safety_identifier` ≤128 nullable optional; `prompt_cache_key` ≤64 nullable optional; `prompt_cache_options` strict `{mode?: implicit\|explicit nullable, ttl?: "30m"}` nullable optional. Failure: `400 Invalid request payload`, type `invalid_request_error`, param context `openai.decisions` for `/decisions` requests (validation here), details capped 200 with Zod path/message/code/expected | `DecisionsRequestValidator` + `Kernel/Decisions/` records; `Fixtures/Decisions/validation.json` |
| `src/ingest/validation/systemone.ts:7-96`; `src/ingest/validation/shared.ts` | System One request is a strict plain object: `model` string 1..1,048,576; `state` string/array/plain object bounded by ≤10,000 values, ≤32 container levels, strings ≤10,485,760, finite numbers only; `questions` plain object with 1..255 keys (arbitrary key names preserved); each question strict discriminated on `type`: `noul` with optional `instructions` ≤1,048,576 and optional nullable criteria strict `{true?: string, false?: string}`; `choice` with optional instructions and required criteria plain object, ≥1 entries, every value string or null; `score` with optional instructions and required criteria array of strings min 1. Failure: `400 Invalid request payload` param `systemone` (Zod messages; e.g. non-object root `Expected a plain JSON object`) | `SystemOneRequestValidator`; `Fixtures/SystemOne/validation.json` |
| `src/translator/decisions/policy.ts:1-158` | Translation policy runs only for the System One path of `/decisions`, after model admission and before any inference call. `400` type `translation_error`, code=`kind`, exact messages: >255 questions `unsupported_decisions_question_count` (`System One models accept at most 255 questions.`); non-null `safety_identifier` `unsupported_decisions_safety_identifier`; non-null `prompt_cache_key` `unsupported_decisions_prompt_cache_key`; non-null `prompt_cache_options` `unsupported_decisions_prompt_cache_options`; non-message input item `unsupported_decisions_tool_item`; `input_image` in message/instructions `unsupported_decisions_image`; `prompt_cache_breakpoint != null` on `input_text` `unsupported_decisions_prompt_cache_breakpoint`; `input_json` on non-user role `unsupported_decisions_json_role`; assistant `refusal` `unsupported_decisions_assistant_refusal`; assistant non-`output_text` `unsupported_decisions_assistant_content`; non-assistant `output_text`/`refusal` `unsupported_decisions_message_content`; non-null message `phase` `unsupported_decisions_message_phase`; duplicate typed choice values (`<typeof>:<String(value)>`) `invalid_decisions_choice` (`Duplicate choice values are not supported.`). Images in assistant/output parts fall under assistant content / message content codes as in reference `assertPartSupported` order | `CopilotSystemOneWire/DecisionRequestPolicy`; policy table tests in `DecisionsRequestTranslationTests` |
| `src/translator/decisions/mapping.ts:49-203` | Request mapping: question key `q0..q{n-1}` and choice key `c0..c{len-1}` (synthetic even for arbitrary/`__proto__` strings); choice criteria label = boolean `"true"`/`"false"` or `JSON.stringify(string)`, optional `description` appends `": " + description`; score criteria = label or `"label: description"`; instructions string kept, array parts join with `"\n\n"`, `input_text` contributes `text`, `input_json` contributes compact `JSON.stringify(data)`; state: string kept; message array maps each message `{role, content}` where string content is kept and each part becomes `{type:"input_text", text}` or `{type:"input_json", data}` (exact type preserved for `output_text` on assistant); upstream `{model, state, questions}` | `CopilotSystemOneWire/DecisionRequestMap`; `DecisionsRequestTranslationTests` |
| `src/translator/decisions/native.ts:33-99`; `src/routes/decisions/handler.ts` | Native path: resolve model, load catalog when absent, exact/dash-dot; native if model advertises `/v1/decisions`; request is public payload with `model = resolved.id` and question names kept when nonempty and unique, otherwise a placeholder `q{index}` prefixed with `_` until unique among kept names and assigned placeholders; placeholder → original name (or null when omitted). Response validation: `model` nonempty string, `usage` non-negative integer input/output tokens, `answers` array length = question count, each answer object has `type` in predicate/choice/score/refusal and optional nullable string `name`; failure `502` type `translation_error` code `invalid_upstream_decisions_response` (`Upstream decisions response has an invalid shape.` for shape; malformed JSON `Upstream decisions response was not valid JSON.`). Restore placeholder names on answers in order; unknown fields inside/outside answers preserved; no placeholders returns upstream body unchanged | `CopilotDecisionsWire/NativeDecisionPlaceholders`, `NativeDecisionResponseValidator`; `DecisionsHandler` |
| `src/translator/decisions/systemone-to-openai.ts:1-230` | Response mapping: validate upstream shape (model nonempty; answers object; usage input/output non-negative integers, optional cached/cache_write/reasoning non-negative; loose answer/usage/response objects) then require answer keys exactly question keys; answers in question order: predicate maps `noul` → `{type:"predicate", name, probability:noul}`; choice requires `type:"choice"`, probabilities keys exactly mapped choice keys, selected key maps to original value → `{type:"choice", name, choice: original, confidence, probabilities:[{value, probability}]}` in choice order; score requires `type:"score"`, probabilities keys `"0".."n-1"` exactly → `{type:"score", name, score, confidence, probabilities:[{value:index, label, probability}]}`; `refusal` → `{type:"refusal", name}`; wrong answer type or probability mismatch → `502 translation_error` `invalid_upstream_decisions_response` with exact reference messages; usage → `{input_tokens, input_tokens_details:{cached_tokens:cached??0, cache_write_tokens:cache_write??0}, output_tokens, output_tokens_details:{reasoning_tokens:reasoning??0}, total_tokens: input+output}`; response `{answers, model: upstream model, usage}` (unknown translated fields are dropped as the reference constructs the object) | `CopilotSystemOneWire/DecisionResponseMap` + `DecisionResponseValidator`; `DecisionsResponseTranslationTests` |
| `src/translator/decisions/errors.ts:1-338` | Upstream error normalizer (System One path of `/decisions` and `/systemone`): read error body up to 64,000 chars, oversize → fallback message; message bounded to 500 chars with `…` suffix, blank/whitespace falls back; `type` by status: 401 `authentication_error`, 403 `permission_error`, 404 `not_found_error`, 408 `timeout_error`, 429 `rate_limit_error`, 529 `overloaded_error`, ≥500 `server_error`, else `invalid_request_error`; structured `error.message`, `error.param` mapped (safe token `^[\w.:-]{1,64}$`; `state`→`input`; `questions.qN`→`questions[N]`; `criteria.cN`→`.choices[N]`; numeric criteria→`.levels[N]`; unmappable dropped; native paths allow only `questions.*`/`state.*` up to 20 segments); `error.code` kept only if safe token; string `detail`: strip `invalid TypeSafe request: ` → `invalid decisions request: `, map `question "qN"` to public `questions[N]` and param; array `detail`: first 20 items mapped to `{path, message, code?}` (path `questions[N]...`, fallback `body`; non-safe code omitted), param first non-body path, code `upstream_validation_error`; object `detail.message` bounded; response error body `{error:{message,type,param?,code?,details?}}`; copy only `retry-after` (no other diagnostics) | `CopilotSystemOneWire/DecisionErrorNormalizer`; `DecisionsErrorNormalizationTests`; `DecisionsHandler`/`SystemOneHandler` |
| `src/routes/decisions/handler.ts`; `src/routes/decisions/route.ts`; `src/clients/copilot-client.ts:358-419` | Routes root+v1 for `/decisions` and `/systemone`; JSON body; body cap 32 MiB; request guard after syntax parse before schema; errors `OpenAiErrorEncoder`/shared mapping; `/decisions` loads catalog when no models (`!modelCache.getModels()`), resolves model, missing resolved → `400 "The selected model could not be resolved."` param `model`; native when `/v1/decisions` advertised, else if `/v1/systemone` not advertised → `400 "The selected model does not support the decisions endpoint."` param `model`; native upstream path `/v1/decisions`, retry `Capacity` (`client.ts:404-419`), default error `Failed to create decisions response`, shared upstream error path (`throwUpstreamError`, diagnostics copied); translated path upstream `/v1/systemone`, retry `Capacity`, default error `Failed to create System One response`, normalized errors. `/systemone` loads catalog when `data.length` empty, resolves, requires `/v1/systemone` else `400 "The selected model does not support the systemone endpoint."` param `model`; sends `{...payload, model: resolved.id}` preserving other raw tokens; upstream path `/v1/systemone`, retry `Capacity`, default error `Failed to create System One response`, normalized errors; validates response (see next row) and echoes upstream model. Responses are JSON only (no SSE) | `DecisionsEndpoint`, `DecisionsHandler`, `DecisionModelAdmission`, `SystemOneEndpoint`, `SystemOneHandler`; `Fixtures/Decisions/route`, `Fixtures/SystemOne/route` |
| `src/routes/systemone/response.ts:1-46` | System One public response validation: strict shape `model` nonempty string, `usage` `{input_tokens, output_tokens}` non-negative integers, `answers` plain object; answer keys exactly question keys; each answer plain object with: `noul` `{type:"noul", noul: probability}`; `choice` `{type:"choice", choice:string, confidence: probability, probabilities: plain object of probabilities}`; `score` `{type:"score", score: finite, confidence: probability, legend: plain object, probabilities: plain object of probabilities}`; `box` `{type:"box", box:{top,bottom,left,right finite, top<=bottom && left<=right}, confidence: probability\|null}`; `refusal` `{type:"refusal"}`; probability 0..1 inclusive; invalid → `502 translation_error` code `invalid_upstream_systemone_response` (`Upstream System One response has an invalid shape.`, missing/extra answers, invalid answer; malformed JSON `Upstream System One response was not valid JSON.`); returns upstream raw shape preserving unknown fields raw | `SystemOneResponseValidator` + `SystemOneResponseWriter`; `SystemOneResponseTests`, `SystemOneRouteTests` |
| `src/routes/images/route.ts:14-70` pattern; `src/lib/error` | JSON syntax safety for `/decisions` and `/systemone`: malformed/empty/duplicate-key/invalid-UTF-8 body → exact `400 {"error":{"message":"Bad Request","type":"invalid_request_error"}}` (delta `auxiliary-json-safety`); missing/non-JSON content type → validation `invalid_type` with context `openai.decisions`/`systemone` (delta `auxiliary-content-type`) | `DecisionsEndpoint`/handler + `SystemOneEndpoint`/handler startup order |
| `src/routes/decisions/handler.ts:38-42`; `src/routes/systemone/handler.ts:27-39` | Request activity metadata: requested model, resolution mapping (dash/dot only; `modelRewrites` is 0011 and out of scope), completion/error/abort state, effects; no bodies, prompts, tokens, answers or headers; non-generative endpoints omit `path` tier per 0016a | 0016a `RequestActivityRecorder` wiring in both handlers |

## Scope

### A. `Kernel/Decisions/` — public decision IR and 2+2 adapter seams

Create one type per file (NamingGuard): `DecisionQuestionSet.cs` (ordered public questions + mapping keys
`q0..`, count), `DecisionQuestion.cs` (kind Predicate/Choice/Score, public name nullable, instructions
string or parts, choices, levels), `DecisionInstructionPart.cs`, `DecisionChoiceOption.cs` (string/boolean
value + optional description), `DecisionLevel.cs` (label + optional description), `DecisionRequest.cs`
(model, input, questions, safety_identifier, prompt_cache_key, prompt_cache_options),
`DecisionInputItem.cs` (message/tool-call/tool-output/custom-tool-call/custom-tool-output),
`DecisionContentPart.cs` (input_text/input_image/input_json/output_text/refusal + breakpoint),
`DecisionResponse.cs` (model, answers, usage), `DecisionAnswer.cs` (predicate/choice/score/box/refusal
with mapping fields), `DecisionChoiceProbability.cs`, `DecisionScoreProbability.cs`, `DecisionUsage.cs`
(input/output + cached/cache-write/reasoning), `DecisionProtocol.cs` (OpenAiDecisions, SystemOne),
`IDecisionInboundAdapter.cs` (protocol, decode validated request/encode public response for its protocol),
`IDecisionOutboundWire.cs` (wire name, build upstream request/validate+decode upstream response, error
normalizer). The four implementations are exactly: `DecisionsInboundAdapter` (`Features/Decisions/`),
`SystemOneInboundAdapter` (`Features/SystemOne/`), `CopilotDecisionsAdapter`
(`Features/CopilotDecisionsWire/`), `CopilotSystemOneAdapter` (`Features/CopilotSystemOneWire/`).
`DecisionsAdapterCountTests` asserts by reflection exactly 2 `IDecisionInboundAdapter` and 2
`IDecisionOutboundWire` non-abstract implementations in those slices. No conversation-IR types or existing
interfaces are reused or modified.

### B. `Features/Decisions/` — `/decisions`

Files: `DecisionsEndpoint.cs` (`POST /decisions`, `/v1/decisions`), `DecisionsHandler.cs`,
`DecisionsInboundAdapter.cs`, `DecisionsRequestValidator.cs`, `DecisionsResponseWriter.cs`,
`DecisionModelAdmission.cs`.

- Order: consume 0014a's global Kestrel 32 MiB cap, `413` mapping and bounded `RequestBufferLease`
  overload (declared `Content-Length` early check); JSON syntax parse (reject malformed/empty/duplicate/
  invalid-UTF-8 → exact `Bad Request` 400);
  `IRequestGuard`; validate strict request (reference-exact `Invalid request payload` param
  `openai.decisions`, details capped 200); record requested model; load catalog if absent; resolve
  exact/dash-dot; unresolved → `400 "The selected model could not be resolved."` param `model`; native
  admission (`/v1/decisions`) or fallback `/v1/systemone`; neither → `400 "The selected model does not
  support the decisions endpoint."` param `model`.
- Native path: build request preserving public fields/unknown? (schema strict, so no unknown) with
  `model = resolved.id` and placeholders per reference; forward to `/v1/decisions`, retry `Capacity`,
  `EffectiveModel = resolved.id`, default `Failed to create decisions response`, headers standard Copilot
  headers (no initiator override), body `application/json`. 2xx: parse JSON (malformed → 502
  `translation_error` code `invalid_upstream_decisions_response`, message `Upstream decisions response was
  not valid JSON.`); validate shape/answers length/types; restore placeholder names in answers; preserve
  upstream model, usage, answer order, unknown fields and untouched raw lexemes (delta
  `auxiliary-response-bytes` for model/fields not rewritten); write `application/json` with the post-0016a
  diagnostics copied (`retry-after`, `x-github-request-id`, `x-ratelimit-*`; no `x-request-id`; client
  `x-request-id` stays the `RequestCorrelation` id, never upstream `mock-correlation-0001`). Non-2xx: shared
  upstream failure path (`UpstreamFailureException`/`ProxyErrorMapping`, reference `Failed to create
  decisions response` fallback, same diagnostic set copied, 429/529 types per 0012/0006).
- Translated path: run policy (after admission, before inference; all codes/messages/order as reference
  table) then map request; validation/policy failures are `400 translation_error` code=`kind` before any
  upstream call. Upstream `/v1/systemone`, retry `Capacity`, `EffectiveModel = resolved.id`, default
  `Failed to create System One response`, `application/json`; upstream malformed JSON → 502
  `translation_error` code `invalid_upstream_decisions_response`, message `Upstream decisions response was
  not valid JSON.`; upstream non-2xx → `DecisionErrorNormalizer` with current mapping questions (body
  bounded, type by status, params mapped including choice/level paths, details capped 20, evidence/unknown
  fields dropped, retry-after only); 2xx shape/answer validation + mapping per reference (exact messages,
  order, choice typed values, score indices/labels, usage defaults/total); write JSON with post-0016a
  diagnostics copied from 2xx (no `x-request-id`).
- Activity metadata, client abort (cancel dispatch, 0016a aborted state, no response bytes), timeout (`504`
  from shared mapping) and guard (429 no upstream) per 0016a/0012. `DecisionsResponseWriter` serializes
  response with reference key order and preserves raw unknown tokens where required.

### C. `Features/SystemOne/` — `/systemone`

Files: `SystemOneEndpoint.cs` (`POST /systemone`, `/v1/systemone`), `SystemOneHandler.cs`,
`SystemOneInboundAdapter.cs`, `SystemOneRequestValidator.cs`, `SystemOneResponseValidator.cs`,
`SystemOneResponseWriter.cs`.

- Order: consume 0014a's 32 MiB cap and bounded lease overload; JSON syntax (same exact `Bad Request` 400 for malformed/empty/duplicate/invalid-UTF-8
  — delta `auxiliary-json-safety`; JSON-only content-type validation `invalid_type` context `systemone` —
  delta `auxiliary-content-type`); `IRequestGuard`; strict schema validation (reference-exact
  `Invalid request payload` param `systemone`, plain-object root message, bounded values/depth, 1..255
  arbitrary keyed questions); load catalog when `Models` null or empty; resolve exact/dash-dot; unresolved
  OR model does not advertise `/v1/systemone` → `400 "The selected model does not support the systemone
  endpoint."` param `model`; record requested/resolved model.
- Forward: validate then rewrite only the top-level `model` string in the caller's raw bytes to the
  resolved id (preserve all state/question/instruction/criteria fields, key order and lexemes; strict
  schema means no unknown fields). Upstream path `/v1/systemone`, method POST, `application/json`, retry
  `Capacity`, `EffectiveModel = resolved.id`, default `Failed to create System One response`, standard
  headers.
- Response: parse valid JSON else `502 translation_error` code `invalid_upstream_systemone_response`
  message `Upstream System One response was not valid JSON.`; validate shape (model nonempty string,
  usage input/output non-negative integers, answers plain object, exact answer keys, answer types
  noul/choice/score/box/refusal with probabilities 0..1 inclusive, finite values, box coordinates finite
  and ordered `top<=bottom`, `left<=right`, nullable confidence, score legend plain object; failures exact
  reference messages/types per reference map row); on success write the validated upstream JSON bytes
  unchanged (the upstream already received the resolved model and the reference echoes its response
  `model`; no response model rewrite), preserving unknown fields and raw lexemes, copy content type and
  post-0016a diagnostics (`retry-after`, `x-github-request-id`, `x-ratelimit-*`, no `x-request-id`).
  Non-2xx: `DecisionErrorNormalizer` with native path mapper (state/questions paths only,
  safe tokens, details capped 20, body 64k, message 500, type by status, retry-after only); malformed
  upstream error body → fallback `Failed to create System One response` with typed status. Timeout →
  `504 timeout_error`; client abort cancels and records aborted; guard 429 without upstream.
- Activity metadata via 0016a; no body/prompt/model output logged.

### D. `Features/CopilotDecisionsWire/` — native outbound wire

Files: `CopilotDecisionsAdapter.cs` implements `IDecisionOutboundWire` and delegates:
`NativeDecisionPlaceholders.cs` (keep unique nonempty names; placeholder `q{index}` with `_` prefix
until unique among kept+assigned; map placeholder → original name or null; build `{...payload, model,
questions}` and restore answer names in order while preserving unknown answer/response fields raw),
`NativeDecisionRequestBuilder.cs` (only model/name changes), `NativeDecisionResponseValidator.cs`
(model nonempty string, usage input/output non-negative integers, answers array exact length, each answer
object type predicate/choice/score/refusal, optional nullable name; schema exact). No other upstream route
or policy runs on the native path.

### E. `Features/CopilotSystemOneWire/` — System One outbound wire

Files: `CopilotSystemOneAdapter.cs` implements `IDecisionOutboundWire`; `DecisionRequestPolicy.cs`
(section B policy codes/messages/order); `DecisionRequestMap.cs` (keys, criteria, instructions, state
mapping); `DecisionResponseValidator.cs` (System One upstream shape validation for the translated
Decisions path, reference `systemone-to-openai` schema including loose objects); `DecisionResponseMap.cs`
(answers/usage mapping, exact errors); `DecisionErrorNormalizer.cs` (bounded body/message/details,
status→type, safe tokens, structured param mapping with mapping questions, string/array detail mapping,
native path mapper, retry-after only). It consumes `Kernel/Decisions/` types only.

### F. Shared behavior for `/decisions` and `/systemone`

- JSON routes use the same body cap 32 MiB, syntax safety, guard order, 0006 error envelope, timeout 504
  mapping, admission/recovery/retry `Capacity`, diagnostics rules and 0016a activity as 0014a Scope A.
  Body cap, `413`, bounded lease and public success-diagnostic helper are 0014a's merged pieces consumed
  unchanged. Success 2xx copies the post-0016a diagnostic set (`retry-after`, `x-github-request-id`,
  `x-ratelimit-*`; no `x-request-id`); decisions native errors copy that set via shared failure; normalized
  System One errors carry only `retry-after`. Client `x-request-id` equals the `RequestCorrelation` id,
  never upstream `mock-correlation-0001`.
- Decision model admission (`Decisions/DecisionModelAdmission.cs`) is pure/injectable and owns catalog
  load when needed, resolve, native preference, `/v1/systemone` fallback, messages and params; handlers do
  not duplicate checks.
- `modelRewrites` (0011) and `M365TargetGate` refusal (0019b) are out of scope; no config/CLI/env/package
  changes.

### G. Fixtures, probes, oracles and test infrastructure

- Fixture roots: `tests/Ghcp.CodecTests/Fixtures/Decisions/` (validation, request translation, native
  placeholders/restore, response translation, error normalization, model admission),
  `Fixtures/SystemOne/` (validation, response). The decision oracle generators write those two roots and
  route oracles under `Fixtures/Decisions/route/` and `Fixtures/SystemOne/route/`; manifests record every
  case, input, sha256 and oracle provenance.
- Own probe root `docs/evidence/0014b-decisions-systemone/probes/` (never another goal's directory):
  Bun generators against the pinned reference (`generate-decisions-validation.ts`,
  `generate-decisions-translation.ts`, `generate-decisions-errors.ts`, `generate-systemone.ts`,
  `generate-decisions-route.ts`, `generate-systemone-route.ts`), plus `parse-count-thresholds.ts` and
  `parse-mutation-plan.ts` (mdast+GFM), each with a manifest (`goal`, `evidence`, inputs, pinned commit
  `ee0b3d56…`, clean state, sha256) and `check-generators` compatibility. Oracle JSON/JSONL files under
  `tests/Ghcp.CodecTests/Fixtures/Decisions/` and `Fixtures/SystemOne/`.
- `docs/evidence/0014b-decisions-systemone/count-thresholds.json` exact rows below;
  `smoke-expected.json` lists the final two smoke names.
- Default mock `ModelsBody` 8-id list (`OperatorRoutesTests.cs:174-185`, `.harness/SmokeSupport.fs:296-305`)
  is unchanged. ghcp loads its catalog once at startup (`RoutedAccountStartup.cs:220-228`,
  `ModelCatalog.cs:45-51`), so catalog overrides are set **before ghcp starts** (reusing 0014a's
  scaffolding): Decision Host tests pass a per-test catalog only through
  `HostFixture.StartAsync(modelsBody: "<catalog JSON>")` (the existing path forwards to `StartMockAsync`,
  which calls `MockControlState.SetModelsBody` before `ghcp.StartAsync`; `HostFixture.cs:168-171,246`),
  never `MockControlState.SetModelsBody` after startup. `smoke-decisions-native` and `smoke-systemone`
  each start their own mock, post `POST /__mock/control {"modelsBody":"<catalog JSON string>"}` after mock
  readiness and before `startGhcp*`, then start ghcp; teardown stops both children, so no restore step is
  relied on. Mock routes/constants go in new `MockEndpointMap.Decisions.cs`; the only edit to
  `MockEndpointMap.cs` is one call line per new partial in `Map` (one line; 796 + 2 + 1 = 799 <= 800).

### H. Tests (R-COUNTS, exact)

All classes carry `[Timeout(10_000)]`; no sleeps; no new fixture root overlaps an existing or 0014a root.
`OracleProvenanceTests` stays green (unlisted roots), provenance is asserted by the 0014b provenance test.

| Class | Project | Threshold | Composition |
|---|---|---|---|
| `DecisionsValidationTests` | `Ghcp.CodecTests` | 28 | 20 fixture rows via `RequestCaseMatchesReference` from `Fixtures/Decisions/validation.json`: (1) minimal request accepted; (2) empty input/name/instructions accepted; (3) empty questions rejected; (4) 400 questions accepted; (5) choice 255 accepted; (6) choice 256 rejected; (7) choice 1 rejected; (8) score 10 levels accepted; (9) score 11 levels rejected; (10) score 1 level rejected; (11) stream field rejected; (12) nested unknown question field rejected; (13) box question rejected; (14) empty model rejected; (15) optional public fields accepted; (16) legal input_json evidence accepted; (17) input_json 10,001 values rejected; (18) input_json own `__proto__` accepted; (19) message parts/roles/phases accepted; (20) function_call, function_call_output and custom_tool items accepted + 8 named: `UnknownFieldRejected`, `InputJsonDepthRejected`, `ChoiceQuestionNeedsTwoChoices`, `QuestionCountAbove400Rejected`, `PromptCacheOptionsStrictRejected`, `SafetyIdentifierTooLongRejected`, `DuplicateKeysRejected`, `NonObjectRootRejected` |
| `DecisionsNativeTests` | `Ghcp.CodecTests` | 20 | placeholder/restore cases: `PlaceholderMissingNameAssignedQuestionIndex`, `PlaceholderEmptyNameAssigned`, `PlaceholderDuplicateNameAssignedUnique`, `PlaceholderCollisionPrefixesUnderscoreUntilUnique`, `PlaceholderNamesKeptUnchanged`, `PlaceholderRestoredInAnswers`, `OmittedNameRestoresNull`, `NativeResponsePreservesUnknownFieldsRaw`, `NativeResponseMissingAnswerRejected`, `NativeResponseExtraAnswerRejected`, `NativeResponseInvalidAnswerTypeRejected`, `NativeResponseMissingModelRejected`, `NativeResponseEmptyAnswersRejected`, `NativeResponseUsageInvalidRejected`, `NativeRequestRewritesModelOnly`, `NativeRequestPreservesPublicFields`, `NativeAnswerOrderPreserved`, `NativeRefusalAnswerRestored`, `NativeAnswerWithoutNameUntouched`, `NativeResponseMalformedJsonIs502` |
| `DecisionsRequestTranslationTests` | `Ghcp.CodecTests` | 16 | `InstructionsStringPreserved`, `InstructionPartsJoinWithBlankLine`, `JsonInstructionPartsSerializedCompact`, `StateAndMessagesTranslated`, `QuestionKeysFollowPublicIndex`, `PredicateMapsToNoul`, `ChoiceCriteriaQuotesStringsAndKeepsBooleans`, `ChoiceCriteriaAppendsDescription`, `ChoiceKeysSyntheticAndOrdered`, `ScoreCriteriaAndLabelsMapping`, `DuplicateChoiceValuesRejected`, `ImageEvidenceRejected`, `AssistantRefusalAndAssistantContentRejected`, `RolePhaseAndJsonPolicyRejected`, `ToolItemAndQuestionLimitRejected`, `UnsupportedTopLevelSafetyCacheRejected` |
| `DecisionsResponseTranslationTests` | `Ghcp.CodecTests` | 16 | `PredicateAnswerMapsProbability`, `ChoiceAnswerMapsValueAndOrderedProbabilities`, `ChoiceProbabilitiesMismatchRejected`, `ChoiceSelectedUnknownRejected`, `ScoreAnswerMapsValuesAndLabels`, `ScoreProbabilitiesMismatchRejected`, `RefusalAnswerMapsName`, `WrongAnswerTypeRejected`, `MissingAnswerRejected`, `ExtraAnswerRejected`, `AnswerOrderFollowsQuestions`, `UsageDetailsDefaultZeros`, `UsageDetailsFromUpstream`, `UsageTotalIsInputPlusOutput`, `UpstreamInvalidJsonOrShapeReturns502`, `UnknownTranslatedFieldsDroppedLikeReference` |
| `DecisionsErrorNormalizationTests` | `Ghcp.CodecTests` | 16 | `ErrorTypeByStatus`, `MessageBounded500`, `StateParamMapsToInput`, `QuestionParamMapsToIndex`, `ChoiceAndLevelPathsMapped`, `UnsafeParamAndCodeDropped`, `StringDetailQuestionRewritten`, `ArrayDetailMapsQuestionPathsOrdered`, `ArrayDetailCapped20`, `ArrayDetailUnknownEvidenceFieldsDropped`, `ArrayDetailCodeAndFirstPathParam`, `BodyOver64kBecomesFallback`, `NonJsonBodyFallbackMessage`, `DetailObjectMessageBounded`, `RetryAfterOnlyHeaderPreserved`, `NativePathMapperPreservesQuestionsState` |
| `SystemOneValidationTests` | `Ghcp.CodecTests` | 12 | `MinimalStringStateAccepted`, `ArrayAndObjectStateAccepted`, `NoulCriteriaBooleansAccepted`, `ChoiceCriteriaNullAndStringAccepted`, `ScoreCriteriaStringsAccepted`, `InstructionsOptionalAccepted`, `UnknownFieldRejected`, `EmptyOrTooManyQuestionsRejected`, `QuestionTypeUnknownRejected`, `StateValueLimitAndDepthRejected`, `ChoiceCriteriaEmptyOrArrayRejected`, `StateNonPlainAndLongStringRejected` |
| `SystemOneResponseTests` | `Ghcp.CodecTests` | 6 | `ValidResponsePreservesUnknownRaw`, `MissingAnswerRejected`, `ExtraAnswerRejected`, `InvalidAnswerShapeRejected`, `InvertedBoxRejected`, `ProbabilityOrConfidenceOutOfRangeRejected` |
| `DecisionsModelAdmissionTests` | `Ghcp.CodecTests` | 7 | `NativeEndpointPreferredWhenBothAdvertised`, `SystemOneFallbackWhenNativeMissing`, `NeitherEndpointRejectedMessage`, `MissingCatalogModelRejected`, `CatalogLoadsWhenCacheEmpty`, `NativeAllowsAboveSystemOneQuestionLimit`, `EndpointAdmissionUsesResolvedModelId` |
| `DecisionsAdapterCountTests` | `Ghcp.CodecTests` | 1 | reflection pins exactly 2 inbound + 2 outbound decision adapters in the four named slices |
| `DecisionsFixtureManifestTests` | `Ghcp.CodecTests` | 1 | manifest/provenance for `Fixtures/Decisions` and `Fixtures/SystemOne` |
| `DecisionsThresholdsTests` | `Ghcp.CodecTests` | 1 | committed thresholds equal parsed oracle entry for entry |
| `DecisionsMutationPlanTests` | `Ghcp.CodecTests` | 1 | mutation plan ids unique, all caught, red+green logs exist (early return only while plan absent) |
| `DecisionsProvenanceTests` | `Ghcp.CodecTests` | 1 | fixtures claimed once with sha256; probe manifests pin goal/evidence/commit/clean/closure/parser inputs; two 0014b smoke names pass in smoke artifact (asserted last) |
| `DecisionsMatrixCoverageTests` | `Ghcp.CodecTests` | 1 | parity rows `POST /decisions`, `POST /systemone` tagged `0014b`; shared delta ids `auxiliary-json-safety`, `auxiliary-content-type`, `auxiliary-response-bytes` exist once (registered by 0014a) and `diagnostic-headers` covers decisions; canonical-ir section 2 names 2+2 adapters via `DecisionQuestionSet`; class/fixture-root uniqueness |
| `DecisionsRouteTests` | `Ghcp.HostTests` | 18 | `NativeModelForwardsBodyWithPlaceholders`, `NativePlaceholderNamesRestored`, `SystemOneModelTranslatesAndMapsResponse`, `UnsupportedEndpointMessage`, `ValidationErrorContextAndDetails`, `PolicyErrorCodeOnSystemOneOnly`, `NativeModelSkipsSystemOnePolicy`, `UpstreamStructuredAndValidationErrorsNormalized`, `UpstreamErrorRetryAfterOnly`, `UpstreamInvalidJsonReturns502`, `UpstreamInvalidResponseReturns502`, `SuccessCopiesDiagnosticHeaders`, `CapacityRetryReplays`, `TimeoutReturns504`, `ClientAbortReleasesUpstream`, `RateLimitReturns429WithoutUpstream`, `RequestActivityRecordsModelAndEffects`, `BodyCapRejectsOver32Mb` |
| `SystemOneRouteTests` | `Ghcp.HostTests` | 16 | `DirectRequestForwardsModelRewritten`, `CatalogLoadsWhenEmpty`, `EndpointNotAdvertisedMessage`, `ValidationStrictUnknownRejected`, `StateAndQuestionsForwardedVerbatim`, `ResponseValidatedAndModelEchoed`, `ResponseUnknownFieldsPreservedRaw`, `InvalidBoxResponseReturns502`, `MissingAnswersReturns502`, `UpstreamErrorNormalizedNoEvidence`, `RetryAfterOnlyOnError`, `SuccessDiagnosticsCopied`, `TimeoutReturns504`, `RateLimitReturns429WithoutUpstream`, `RequestActivityRecordsSystemOne`, `BodyCapRejectsOver32Mb` |

Sums: Codec 28+20+16+16+16+12+6+7+1+1+1+1+1+1 = **127**; Host 18+16 = **34**; 0014b **161**.
Case display names are literal. Parameterized fixture oracle display names are recorded from TRX and not
cited in mutation proofs. The success-diagnostic cases
`DecisionsRouteTests.SuccessCopiesDiagnosticHeaders` and `SystemOneRouteTests.SuccessDiagnosticsCopied`
assert the client `x-request-id` equals the `RequestCorrelation` id (never the mock upstream
`mock-correlation-0001`) while copying `retry-after`, `x-github-request-id` and `x-ratelimit-*` (no
upstream `x-request-id`); both script `x-request-id: mock-correlation-0001` on the upstream 2xx so the
correlation assertion is non-vacuous.

## Done when

- **Base-red proof on the post-0016a+0014a merge-base** (record its 40-hex SHA in
  `artifacts/0014b/base/commit.txt`; artifacts under `artifacts/0014b/base/`; re-verify anchors and
  commands at implementation start): run each new Host class
  filter (`DecisionsRouteTests`, `SystemOneRouteTests`) and each new Codec class filter on base; every
  filter exits 8 with zero tests and `@total = 0` (e.g. `dotnet test tests/Ghcp.HostTests/Ghcp.HostTests.csproj
  -c Release --no-restore -- --treenode-filter "/*/*/DecisionsRouteTests/*" --output detailed --report-trx
  --report-trx-filename base-red.trx --results-directory artifacts/0014b/base`). Smoke checks
  `smoke-decisions-native`, `smoke-systemone` fail on base with 404. No existing class/threshold is copied.
- **Behavior checks:** `env -u CI -u GITHUB_ACTIONS -u GHCP_CI_CODE_COMMIT NuGetAudit=false dotnet fsi build.fsx gate`
  passes; all 14 Codec + 2 Host class filters meet the exact `docs/evidence/0014b-decisions-systemone/count-thresholds.json`
  thresholds; `build.fsx smoke` reports both smoke names `pass`; `build.fsx self-test` existing cases stay
  green (no harness module changes beyond smoke/CI registration).
- **R-COUNTS capture.** Add the CI step after the last capture step on the implementation merge-base (the
  merge-base includes 0014a's capture step; currently 0013b is at `.github/workflows/ci.yml:203-206` on
  `462beb2c`, re-verify the line at implementation start): name
  `Capture Goal 0014b filtered test counts`, env `GHCP_CI_CODE_COMMIT:
  ${{ github.event.pull_request.head.sha || github.sha }}`, run
  `dotnet fsi build.fsx trx-counts --capture --trx artifacts/counts/0014b --thresholds docs/evidence/0014b-decisions-systemone/count-thresholds.json`.
  The activation PR does not touch `ci.yml`; the implementation PR adds exactly one step and records it in
  `docs/design/harness-and-ci.md` goal list if that list enumerates capture steps.
- **Evidence layout.** `docs/evidence/0014b-decisions-systemone.md` with `## Mutation proofs` and canonical
  table `Id | Mutation | Test | Red log | Green log | Result`; logs under
  `docs/evidence/0014b-decisions-systemone/mutations/<id>.{red,green}.trx` and `<id>.json`; probes under
  `docs/evidence/0014b-decisions-systemone/probes/` as in Scope G; `smoke-expected.json` with the final two
  smoke names. Log constraints: <= 64 KiB/600 lines, no trimming, full raw output, one complete summary per
  `dotnet test` or `build.fsx` invocation, headers `commit: <40-hex>`, `command: <exact>`, red `mutation:
  <path>:<line>` with `- old`/`+ new`, green `restored: <path>:<line>`. All 18 rows are `red` with both logs
  existent (18/18; no `not run`).
- **Mutation plan (18 ids; production code only; one physical line each; exact old/new in `<id>.json`;
  numeric lines on new files are planned targets).** Proof tests are fully qualified display names; each
  must fail in its own red TRX and pass in green. `probes/parse-mutation-plan.ts` parses this table and the
  evidence table with mdast+GFM into `mutation-plan.json`; `DecisionsMutationPlanTests` asserts uniqueness,
  all `caught`, and logs exist.

  | Area | Proof test(s) | Mutation |
  |---|---|---|
  | Decisions validation | `Ghcp.CodecTests.DecisionsValidationTests.UnknownFieldRejected` | **d01** `src/Ghcp/Features/Decisions/DecisionsRequestValidator.cs:75` — accept an unknown top-level field |
  | Decisions JSON limits | `Ghcp.CodecTests.DecisionsValidationTests.InputJsonDepthRejected` | **d02** `src/Ghcp/Features/Decisions/DecisionsContentValidator.cs:224` — skip the `input_json` container-depth check |
  | Choice arity | `Ghcp.CodecTests.DecisionsValidationTests.ChoiceQuestionNeedsTwoChoices` | **d03** `src/Ghcp/Features/Decisions/DecisionsRequestValidator.cs:307` — allow a choice question with one choice |
  | Duplicate choice values | `Ghcp.CodecTests.DecisionsRequestTranslationTests.DuplicateChoiceValuesRejected` | **d04** `src/Ghcp/Features/CopilotSystemOneWire/DecisionRequestPolicy.cs:171` — skip duplicate typed choice-value rejection |
  | Choice criteria labels | `Ghcp.CodecTests.DecisionsRequestTranslationTests.ChoiceCriteriaQuotesStringsAndKeepsBooleans` | **d05** `src/Ghcp/Features/CopilotSystemOneWire/DecisionRequestMap.cs:94` — render string choice labels unquoted instead of `JSON.stringify` |
  | Instructions join | `Ghcp.CodecTests.DecisionsRequestTranslationTests.InstructionPartsJoinWithBlankLine` | **d06** `src/Ghcp/Features/CopilotSystemOneWire/DecisionRequestMap.cs:154` — join instruction parts with a single newline |
  | Image evidence | `Ghcp.CodecTests.DecisionsRequestTranslationTests.ImageEvidenceRejected` | **d07** `src/Ghcp/Features/CopilotSystemOneWire/DecisionRequestPolicy.cs:88` — allow `input_image` through |
  | Placeholder collisions | `Ghcp.CodecTests.DecisionsNativeTests.PlaceholderCollisionPrefixesUnderscoreUntilUnique` | **d08** `src/Ghcp/Features/CopilotDecisionsWire/NativeDecisionPlaceholders.cs:55` — assign `q{index}` without the collision prefix loop |
  | Placeholder restore | `Ghcp.CodecTests.DecisionsNativeTests.PlaceholderRestoredInAnswers` | **d09** `src/Ghcp/Features/CopilotDecisionsWire/NativeDecisionPlaceholders.cs:92` — skip restoring placeholder names in answers |
  | Native response answers | `Ghcp.CodecTests.DecisionsNativeTests.NativeResponseMissingAnswerRejected` | **d10** `src/Ghcp/Features/CopilotDecisionsWire/NativeDecisionResponseValidator.cs:33` — accept an answers array with wrong length |
  | Choice response mapping | `Ghcp.CodecTests.DecisionsResponseTranslationTests.ChoiceAnswerMapsValueAndOrderedProbabilities` | **d11** `src/Ghcp/Features/CopilotSystemOneWire/DecisionResponseMap.cs:109` — emit the raw synthetic choice key instead of the original boolean/string value |
  | Usage details | `Ghcp.CodecTests.DecisionsResponseTranslationTests.UsageDetailsDefaultZeros` | **d12** `src/Ghcp/Features/CopilotSystemOneWire/DecisionResponseMap.cs:162` — omit zero-default detail fields |
  | Error type by status | `Ghcp.CodecTests.DecisionsErrorNormalizationTests.ErrorTypeByStatus` | **d13** `src/Ghcp/Features/CopilotSystemOneWire/DecisionErrorNormalizer.cs:102` — map all statuses to `invalid_request_error` |
  | Error question paths | `Ghcp.CodecTests.DecisionsErrorNormalizationTests.ArrayDetailMapsQuestionPathsOrdered` | **d14** `src/Ghcp/Features/CopilotSystemOneWire/DecisionErrorNormalizer.cs:373` — keep internal `questions.qN` paths instead of `questions[N]` |
  | Error detail cap | `Ghcp.CodecTests.DecisionsErrorNormalizationTests.ArrayDetailCapped20` | **d15** `src/Ghcp/Features/CopilotSystemOneWire/DecisionErrorNormalizer.cs:146` — remove the 20-detail cap |
  | System One validation | `Ghcp.CodecTests.SystemOneValidationTests.UnknownFieldRejected` | **d16** `src/Ghcp/Features/SystemOne/SystemOneRequestValidator.cs:91` — accept an unknown top-level field |
  | System One box order | `Ghcp.CodecTests.SystemOneResponseTests.InvertedBoxRejected` | **d17** `src/Ghcp/Features/SystemOne/SystemOneResponseValidator.cs:116` — skip box coordinate ordering check |
  | Native model preference | `Ghcp.CodecTests.DecisionsModelAdmissionTests.NativeEndpointPreferredWhenBothAdvertised` | **d18** `src/Ghcp/Features/Decisions/DecisionModelAdmission.cs:77` — prefer System One before native when both endpoints are advertised |

- **Smoke checks (2):** extend `.harness/Smoke.fs` with `smoke-decisions-native` (mock `/v1/decisions`
  returns a native answer; client `/v1/decisions` gets restored name/model/answer, status 200) and
  `smoke-systemone` (mock `/v1/systemone` echoes validated answers; client `/v1/systemone` gets 200 and
  model rewritten; each owns its mock/ghcp pair and posts `modelsBody` to its own mock through
  `/__mock/control` before starting ghcp, per Scope G, then stops the pair). New file
  `.harness/SmokeDecisions.fs` (or split per goal; F# only), loaded at
  `.harness/All.fsx:74` and compiled in `.harness/Ghcp.Harness.fsproj:83-88`; mock endpoints under
  `tools/Ghcp.MockUpstream/` (`MockEndpointMap.Decisions.cs` holding all new constants/routes, one call
  line per new partial in `MockEndpointMap.cs` keeping it <= 800 lines, `MockControlState.cs` scripted
  decisions/systemone responses).
- **Design-doc edits (implementation PR).**
  - `docs/design.md`: 0014b cell first word `Done` with PR number; activation PR already splits rows.
  - `docs/design/parity-matrix.md`: rows `POST /decisions`, `POST /systemone` tagged `0014b`; consume the
    delta ids `auxiliary-json-safety`, `auxiliary-content-type` and `auxiliary-response-bytes` registered
    by 0014a unchanged (no duplicate registration), extend `diagnostic-headers` for decisions/systemone
    success and native error (post-0016a set, no `x-request-id`), add the
    `401/403/404/408/429/529/5xx` normalized System One error type note; status parity table:
    missing/extra model 400, policy/validation 400 `translation_error`, unresolved 400, unsupported
    endpoint 400, upstream 502 `translation_error` invalid responses, normalized errors status/type map.
  - `docs/design/canonical-ir.md`: section 2 Decisions row stays "4 via `DecisionQuestionSet`"; add the
    landing types/slices (`Kernel/Decisions`, 2 inbound + 2 outbound adapters, no conversation-IR reuse)
    and the 502 `translation_error` codes; section on embeddings/images/decisions/systemone says Decisions
    uses IR, System One public is keyed passthrough + validation; raw unknown-field preservation for native
    and System One responses; strict drop-rejection (no `lossy_field_ignored` in these paths).
  - `docs/design/slice-map.md` + `.harness/slice-dependencies.txt`: materialize `Kernel/Decisions`,
    `Decisions`, `SystemOne`, `CopilotDecisionsWire`, `CopilotSystemOneWire` and rows:
    `Decisions -> OpenAiChatProtocol`, `Decisions -> ModelCatalog`, `Decisions -> ModelResolution`,
    `Decisions -> CopilotDecisionsWire`, `Decisions -> CopilotSystemOneWire`, `Decisions -> RequestActivity`;
    `SystemOne -> OpenAiChatProtocol`, `SystemOne -> ModelCatalog`, `SystemOne -> ModelResolution`,
    `SystemOne -> CopilotSystemOneWire`, `SystemOne -> RequestActivity`; wire slices depend on Kernel only
    (+ `CopilotSystemOneWire -> Kernel/Decisions`; no `*Protocol`/Wire cross-edge needed). `Kernel/Decisions`
    is available to all slices like other Kernel folders. `IDecisionInboundAdapter`/`IDecisionOutboundWire`
    are not added to the Roslyn `adapter-count` rule (that rule pins the 3+3 conversation adapters; the
    decision adapter count is pinned by `DecisionsAdapterCountTests`); document this explicitly.
  - `docs/design/security.md`: M365 target gates paragraph stays 0019b-owned; add `/decisions` and
    `/systemone` to the 32 MiB JSON cap list (note the global cap is 33,554,432 raised by 0014a from
    Kestrel's 30,000,000 default) and note no prompt/body/token logging for decision metadata.
  - `docs/design/aot-and-dependencies.md`: no new package; note BCL-only JSON/multipart and no Math.random/
    Date.now in probes (pin names).
  - `docs/design/harness-and-ci.md`: add the 0014b capture step and two smoke names to the goal list
    (lines 120-142 style); `docs/design/performance.md` needs no edit (no limit table).
  - `.harness/evidence-frozen.txt`: append `0014b-decisions-systemone` at implementation merge; evidence
    status row and goal-table cell first word `Done`. No frozen 0008/0009/0010a/0010b/0012/0013a/0013b/0016a
    goal/evidence edits.
- **Section H pins (existing files the implementation edits).**
  - `src/Ghcp/Hosting/GhcpEndpointMap.cs:15-27` — map `DecisionsEndpoint`, `SystemOneEndpoint`.
  - `src/Ghcp/Hosting/GhcpApplication.cs:79-145` — register `DecisionsHandler`, `SystemOneHandler`,
    `DecisionsInboundAdapter`, `SystemOneInboundAdapter`, `CopilotDecisionsAdapter`,
    `CopilotSystemOneAdapter`, admission; consume 0014a `RequestLimits`/bounded lease/413 mapping.
  - `src/Ghcp/Features/UpstreamDispatch/UpstreamDispatcher.cs:705-710` (0014a change) and
    `UpstreamFailureException.cs:80-94,131-150` success diagnostic helper — consume unchanged, no duplicate
    helper (post-0016a set, no `x-request-id`).
  - `src/Ghcp/Features/ModelCatalog/ModelCatalog.cs` — no edit expected (use `GetModelsAsync`,
    `SupportsEndpoint`); `ModelResolver.cs` — no edit (exact/dash-dot only); if a signature changes, pin
    the diff in the PR.
  - `docs/design.md:190` (after split), `docs/design/parity-matrix.md:24-25,260` + delta table/new registry
    lines, `docs/design/canonical-ir.md:35,57`, `docs/design/slice-map.md:94,115,131`,
    `.harness/slice-dependencies.txt`, `docs/design/security.md:182-198`, `docs/design/aot-and-dependencies.md`,
    `docs/design/harness-and-ci.md:120-142`, `.harness/evidence-frozen.txt` (implementation only).
  - `.github/workflows/ci.yml:203-206` (insert capture step after the last capture step on the merge-base;
    0014a's step is already present because order is binding).
  - `tests/Ghcp.CodecTests/CodecTestTimeoutPolicyTests.cs:19-46` — add all 14 new Codec classes.
  - `tests/Ghcp.HostTests/HostTestTimeoutPolicyTests.cs:8-45` — add `DecisionsRouteTests`, `SystemOneRouteTests`.
  - `tools/Ghcp.MockUpstream/MockEndpointMap.cs` (one call line in `Map` per new partial; one line;
    796 + 2 + 1 = 799 <= 800), new `MockEndpointMap.Decisions.cs` holding all new constants/routes,
    `MockControlState.cs` — mock `/v1/decisions` and `/v1/systemone` scripted JSON/status/headers/error
    bodies; scripted 2xx success responses for the diagnostic cases carry
    `x-request-id: mock-correlation-0001`. Default `ModelsBody` 8-id list unchanged: Host tests pass a
    per-test catalog only via `HostFixture.StartAsync(modelsBody: ...)`; tests never call
    `MockControlState.SetModelsBody` after ghcp startup. Both smokes start their own mock, post
    `/__mock/control` `modelsBody` before starting ghcp, then start ghcp and stop the pair in teardown
    (no post-start catalog mutation or restore relied on). `OperatorRoutesTests.cs:174-185` and
    `.harness/SmokeSupport.fs:296-305` stay untouched. `tests/Ghcp.HostTests/HostFixture.cs` is unchanged:
    the existing `StartAsync(modelsBody:)` path sets the mock catalog before ghcp starts
    (`HostFixture.cs:168-171,246`).
  - `.harness/Smoke.fs:695-697`, new `.harness/SmokeDecisions.fs`, `.harness/All.fsx:74`,
    `.harness/Ghcp.Harness.fsproj:83-88` — two smoke checks.
  - `NamingGuard.fs`: no edit; all new fixture roots mirror slice names (`Fixtures/Decisions`,
    `Fixtures/SystemOne`) and every new class ends in `Tests`; new top-level names are unique.
  - `tests/Ghcp.CodecTests/DeltaIds.cs` and `DeltaRegistryTests.cs` need no edit for shared `auxiliary-*`
    ids (0014a registered them); `OracleProvenanceTests.cs` needs no edit; existing fixture roots untouched.

### J. M365 and dependency notes

- **M365 refusal is 0019b's.** On the implementation merge-base there is no M365 target runtime, so `/decisions` and `/systemone`
  behave as target-agnostic routes using the selected target's bearer/base (0013a/0013b). When 0019b's
  `M365TargetGate` lands, its path allowlist must refuse these paths (as former 0014's "refused on M365
  targets" intended); 0014b adds no dead check and does not test M365 refusal. Record this ownership in
  `docs/design/security.md`'s M365 gates bullet and in the 0014b completion evidence.
- **`modelRewrites` is 0011's.** 0014b resolves exact/dash-dot via `ModelResolver` only; when 0011 lands,
  its rewrite stage must apply ahead of this resolver for `/decisions`, `/systemone` and 0014a's
  embeddings/images (0011's contract owns the cross-route wiring); no config key is added here.
- **No silent drops.** Decisions request schemas are strict (400); System One schemas are strict (400);
  policy rejects untranslatable fields (400 `translation_error`); translated responses follow the
  reference's constructed fields (unknown upstream processed fields dropped only where the reference drops
  them, pinned by `UnknownTranslatedFieldsDroppedLikeReference`); native and System One public responses
  preserve unknown upstream members and raw lexemes; no `lossy_field_ignored` counter is expected on these
  paths (assert no lossy effect in activity tests).

## Size (honest recost, no waiver)

Yardsticks: 0009 171 cases (22 h, waived), 0013b 128 cases + 21 mutations (11 h), 0016a 151 cases + 17
mutations (11.75 h); 0014a 119 cases + 14 mutations (~10.75 h).

| Area | Estimate |
|---|---|
| A. `Kernel/Decisions` types/interfaces + 4 adapter skeletons + adapter-count test | 1.25 h |
| B. Decisions: strict validator (large schema, 28 cases), handler, native wire (placeholders/restore, 20 cases), translated wire (policy/map/response, 16+16 cases), model admission, error normalizer (16 cases), response writer/raw lexeme preservation | 5.0 h |
| C. System One: strict validator (12 cases), handler, response validator (6 cases), raw-preserving model rewrite/response, route tests 16 | 2.0 h |
| D. Shared route behavior in Host tests (18 decisions cases incl. retry/timeout/abort/activity/caps, mock scripted endpoints), fixtures/oracles (Bun probes, manifests), parse scripts, R-COUNTS/mutation-plan/provenance/matrix tests, 18 mutation runs red+green, base-red, 2 smoke checks, CI step, design docs | 3.5 h |
| **Total** | **11.75 h** (band 10.5-12 h) |

Skew analysis: 0014b starts from 0014a's merged result, so shared body-cap/diagnostic/mock/delta plumbing is
not costed here; the risk is schema/error-text exactness (Zod-shaped details, normalized error messages/paths,
translation error codes) and raw-token preservation; the 5 h decisions block is sized from 0010b/0013b's
per-case cost (~0.07-0.09 h/case) plus 18 mutation runs. Headroom under 12 h is ~0.25 h, tight; if the
implementation overshoots, the clean further split is `Decisions native` (~5 h) vs `Decisions translated +
System One` (~7 h), but it would duplicate model admission/error normalization or add a temporary seam, so
the contract keeps the single 11.75 h goal and asks the implementer to surface a >12 h recost to the owner
rather than silently thinning cases. Combined series 22.5 h; no owner waiver is requested for either half
(0014a 10.75 h, 0014b 11.75 h).

## Change log

- 2026-12-27 (contract lane r2): activated from the former Provisional 0014; split into 0014a/0014b with
  no waiver; pinned ghc-proxy `ee0b3d56`; recorded exact strict validation limits, translation policy
  codes/messages, native placeholder/restore rules, System One validators and response preservation,
  error normalization (status types, 500/20/64k bounds, state→input and `qN`→`[N]` mapping, retry-after-only),
  model admission (native preference, `/v1/systemone` fallback), 4 adapters via
  `DecisionQuestionSet`, `RequestActivity` prerequisite (0016a contract only on `462beb2c`), and explicit
  ownership of M365 refusal (0019b) and `modelRewrites` (0011).
- 2026-12-27 (review r1 fixes): made ordering binding 0014a -> 0014b (all shared pieces consumed unchanged;
  no fallback copies); post-0016a diagnostic set without `x-request-id` plus success correlation-id
  assertion; per-test catalogs and `MockEndpointMap` partials staying <= 800 lines; base-red on the
  post-0016a+0014a merge-base; enumerated the 20 validation rows; reference ranges and line anchors
  corrected.
- 2026-12-27 (review r2 fixes): catalog overrides set before ghcp starts (Host tests only via
  `HostFixture.StartAsync(modelsBody:)`; each smoke posts `/__mock/control` on its own mock before ghcp
  start and stops the pair); one `Map` call line per `MockEndpointMap` partial; success diagnostics script
  an upstream `x-request-id: mock-correlation-0001`.
