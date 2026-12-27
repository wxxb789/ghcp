# 0014a - Embeddings and images passthrough

Status: Ready (2026-12-27, contract lane r2; first contract split from former 0014 under the 12 h
ceiling with no waiver: 0014a ~10.75 h, 0014b ~11.75 h; combined ~22.5 h, band 21-24 h)

Prerequisite: merged **0012** (`28eb2963`, PR #22), **0013a** (`66f342b1`, PR #38) and **0013b**
(`039b0e2f`, PR #41), plus **0016a merged (required; Ready contract at `docs/design.md:191`, not yet
implemented on `462beb2c`)**. 0016a owns
`RequestActivityAccessor`/`RequestActivityRecorder`, the endpoint classifier entries for `/embeddings`,
`/images/generations` and `/images/edits`, and the shared `UpstreamFailureException` diagnostic behavior this
goal instruments. Implementation starts only after 0016a lands. This goal is the first of the two contracts
split from former 0014; [0014b](0014b-decisions-systemone.md) (Decisions + System One) merges after 0014a
and consumes 0014a's shared pieces unchanged.

**Split and ordering.** Split the former 0014 (2026-12-27, no waiver; combined recost ~22.5 h > 12 h) at the
wire seam: embeddings and image generation/editing are same-shape upstream passthroughs (no IR, raw wire
reuse, multipart transport, SSE frames), while Decisions and System One form a separate 2+2-adapter
translation IR with its own model admission and error normalization. Ordering is binding: **0014a merges
first**, then 0014b starts from 0014a's merged result and consumes these pieces unchanged: `RequestLimits`,
the bounded `RequestBufferLease` overload, the global Kestrel JSON cap and `413` mapping, the public
success-diagnostic helper, `UpstreamDispatcher` body content-type support, the shared delta ids
(`auxiliary-json-safety`, `auxiliary-content-type`, `auxiliary-response-bytes`), mock catalog/model
scaffolding and smoke helpers. Both halves are <= 12 h alone. 0014a owns: `Embeddings`, `ImagesGenerations`, `ImagesEdits`, `Kernel/RequestBody/`
(`RequestLimits`), the bounded `RequestBufferLease` overload, multipart support in `UpstreamDispatcher`, the
32 MiB JSON / 64 MiB multipart body caps and `413` mapping, diagnostic-header copy on success/error, image SSE
frame and error forwarding, and embeddings/images model admission (including the edit-without-model skip).
0014b owns: `Kernel/Decisions/`, `Decisions`, `SystemOne`, `CopilotDecisionsWire`, `CopilotSystemOneWire`, the
4 decision adapters, their translation/policy/placeholder/normalization rules and their model admission.
Case split (new, exact): 0014a **79 Codec + 40 Host = 119**; 0014b **127 Codec + 34 Host = 161**; series
**206 Codec + 74 Host = 280**, 32 mutations (14 + 18), 4 smoke checks (2 + 2). The activation PR that creates
this file also replaces the old `0014` goal-table row and parity tags; the implementation PR marks `Done`
and appends its stem to `.harness/evidence-frozen.txt` (Section "Done when").

**Pinned reference.** ghc-proxy at `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` (clean checkout at
`Q:/.tools/temp/ghc-proxy-ee0b3d56`, verified 2026-12-26). Every rule, message and threshold below cites that
commit.

## Why

OpenAI-compatible clients call `/embeddings`, `/images/generations` and `/images/edits` on ghc-proxy today;
ghcp has no handler for any of them. They are explicit passthrough slices because client and upstream shapes
are the same: embeddings validate and normalize a string `input` into a one-element array; images validate
JSON or multipart input, resolve/rewrite an advertised model, stream SSE frames unchanged and turn upstream
stream failures into an OpenAI error event; image edits preserve multipart file bytes, repeated fields and
the caller's boundary exactly, with a 64 MiB cap. They need the dispatcher's admission/retry/timeout/lease
behavior, the 0006 error envelopes, and 0016a request-activity metadata without storing bodies or tokens.
The reference forwards image transport headers (`X-Initiator: user`) and retries images with capacity
semantics (`src/clients/copilot-client.ts:376-398` → `requestStreamable`, `:239-261`), not effect-free retry:
the earlier "images retry none" note is superseded by `retryable: 'capacity'` at `copilot-client.ts:239-261`
(0012's `UpstreamRetryClass.Capacity`).

## Starting point (post-0016a merge-base; anchors verified against `main` `462beb2c` plus the Ready 0016a
contract on 2026-12-27; re-verify every line anchor on the actual post-0016a merge-base at implementation
start)

- **No embeddings/images slices or routes.** `src/Ghcp/Features/` has no `Embeddings`, `ImagesGenerations`
  or `ImagesEdits`; `docs/design/slice-map.md:131` already names the planned folders. `GhcpEndpointMap.Map`
  (`src/Ghcp/Hosting/GhcpEndpointMap.cs:15-27`) lists only Chat, Messages, count tokens, Responses, Responses
  resources, models, health, token, usage and unknown. `GhcpApplication` DI (`:79-145`) registers the
  pipeline and non-generative handlers, not these three.
- **Transport today sends JSON only for a body.** `UpstreamAttempt` already carries
  `IReadOnlyDictionary<string,string>? Headers` (`src/Ghcp/Features/UpstreamDispatch/UpstreamAttempt.cs:6-20`)
  and `UpstreamRetryClass` (`Capacity`/`EffectFree`), but `SendOnceAsync`
  (`UpstreamDispatcher.cs:695-735`, `:705-710`) hardcodes `application/json` whenever `Body` is present;
  a multipart body cannot pass its boundary content type through. Bodyless attempts already honor an
  explicit `content-type` header. Dispatch itself provides admission (`UpstreamAdmissionQueue`), same-model
  recovery (`UpstreamRecoveryRecord`), capacity/effect-free replay, configurable timeouts and the
  `UpstreamExchange` response lease (`UpstreamDispatcher.cs:51-99`).
- **Request-body caps.** Kestrel's default `KestrelServerLimits.MaxRequestBodySize` is 30,000,000 bytes and
  is already active in published binaries and smoke runs (not under `TestServer`). `GhcpApplication`
  configures only the keep-alive timeout (`:57-66`), `docs/design/security.md:198` states Kestrel enforces
  JSON 32 MB and multipart images 64 MB caps, and `RequestBufferLease.ReadAsync`
  (`Kernel/Conversation/RequestBufferLease.cs:55-107`) buffers without a handler-level bound; no
  `MaxRequestBodySize` exists under `src/` or `tests/`. Setting the global cap to `RequestLimits.JsonBytes`
  (33,554,432) **raises** the cap for existing Chat/Messages/Responses JSON routes by ~3.55 MB; that
  existing-route behavior change is recorded under delta `request-body-caps`. Host tests run on
  `TestServer`, which ignores Kestrel's `MaxRequestBodySize`, so they prove only the handler-level bounded
  read and `Content-Length` early check. `ProxyErrorMapping.Map` already maps `BadHttpRequestException` to
  `ProxyError.InvalidRequest(status, message)` (`:59-62`) and
  `ChatCompletionsHandlerTests.BadRequestBodyKeepsItsStatusCode` pins type `invalid_request_error`.
- **Error and diagnostic primitives after 0016a.** `OpenAiErrorEncoder` writes the 0006 error envelope.
  `UpstreamFailureException.CopyDiagnosticHeaders` copies the post-0016a set `retry-after`,
  `x-github-request-id` and `x-ratelimit-*` from a failed upstream (`UpstreamFailureException.cs:80-94`);
  `GenerativePipelineRunner.CopyDiagnosticHeaders` copies the same set from a successful upstream
  (`:690-718`); 0016a removes `x-request-id` from `CaptureDiagnostics`, the runner copy and
  `ResponsesResourcesHandler.IsDiagnosticHeader`, and `RequestCorrelationMiddleware` writes the client
  response `x-request-id` (correlation id wins; upstream `x-request-id` never reaches the client).
  `ProxyErrorMapping` produces `504 timeout_error` and `500 Internal server error` for other failures.
  There is no public helper for copying success diagnostics; a caller-private copy exists only in the
  pipeline.
- **Model resolution and catalog.** `ModelCatalog.SupportsEndpoint(CopilotModel, string)` matches the
  catalog's `supported_endpoints` case-sensitively (`ModelCatalog.cs:119-123`); `ModelResolver.Resolve`
  looks up exact then dash/dot-normalized ids and otherwise returns the requested id with `Model == null`
  (`ModelResolver.cs:24-56`). `ModelResolver.IsImageOnly` already exists (`:58-70`). There is no
  `modelRewrites` config yet (0011).
- **Guard and SSE.** `IRequestGuard`/`RequestGuardChain` exist (0012); the JSON pipeline runs JSON syntax
  parsing first (duplicate keys/invalid UTF-8 → exact `400 Bad Request`), then request guard, then schema
  validation (`GenerativePipelineRunner.cs:136-180,221-226,271-348`). `SseFrameReader` reads upstream SSE
  frames with id/event/data and drops comments/retry parsing (`Kernel/Sse/SseFrameReader.cs`); no image
  frame writer exists.
- **Observability after 0016a.** On the post-0016a merge-base, `RequestActivity` and
  `RequestActivityAccessor`/`Recorder` exist and the endpoint classifier lists `/embeddings` and
  `/images/*`; 0016a is a Required prerequisite that is not yet implemented on `462beb2c`.

## Reference map (ghc-proxy `ee0b3d56` → ghcp landing)

| Reference (`file:line`) | Contract rule | ghcp landing |
|---|---|---|
| `src/ingest/validation/embeddings.ts:9-21`; `src/ingest/validation/shared.ts:17-52,204-226` | Embeddings schema is loose: `input` string or `string[]` (empty allowed), `model` nonempty string, optional non-negative integer `dimensions` (no upper bound), optional `encoding_format` `float`\|`base64`, optional nonempty `user`; unknown top-level fields pass through; failures are `400 {"error":{"message":"Invalid request payload","type":"invalid_request_error","param":"openai.embeddings","details":[...]}}` with Zod details capped at 200 | `EmbeddingsRequestValidator` + `EmbeddingsRequest`; fixture oracle rows in `Fixtures/Embeddings` |
| `src/routes/embeddings/handler.ts:9-43`; `src/clients/copilot-client.ts:341-356` | Handler normalizes string `input` to `[input]`, forwards to upstream `/embeddings` (no `/v1`), does **not** load models or gate the model/endpoint, sends standard Copilot headers, `DefaultError = "Failed to create embeddings"`, retryable `true` → `EffectFree`; response body is copied as JSON | `EmbeddingsHandler`; upstream path `embeddings`, `UpstreamRetryClass.EffectFree` |
| `src/routes/images/route.ts:14-70` | Image body reader splits `content-type` at `;`, trims/lowercases; generations requires `application/json` else `400` param `body` `"Content-Type must be application/json."`; edits accepts `application/json` or `multipart/form-data` else `"Content-Type must be application/json or multipart/form-data."`; malformed JSON → `"The request body must be valid JSON."`; malformed multipart → `"The multipart request body could not be parsed."`; all param `body`; `parse: 'none'` | `ImagesHandler`/`ImagesEndpoint` content-type gate; JSON parse via `JsonRewriteParser`; multipart via `ImagesMultipartCodec` |
| `src/ingest/validation/images.ts:9-53` | Generation JSON: `model` nonempty string, `prompt` nonempty string, optional nullable `stream`, other typed optional fields (`size`, `quality`, `n`, `background`, `output_format`, `output_compression`, `moderation`, `partial_images`, `response_format`, `user`), `.loose()`; context `openai.images.generations`. Edit JSON: `model` optional/nullable, `images` nonempty array of image refs, optional nullable `mask`; each ref `.loose()` with exactly one nonempty `image_url`/`file_id`; context `openai.images.edits` | `ImagesRequestValidator` + `ImageGenerationRequest`/`ImageEditRequest`/`ImageReference`; `Fixtures/ImagesGenerations` (generation rows) and `Fixtures/ImagesEdits` (edit rows) |
| `src/ingest/validation/images.ts:54-96` | Multipart edit validation: `image`/`image[]`/`mask` must be files; `prompt` nonempty string; `model`/`stream` at most once; model nonempty; stream exactly `true`\|`false`; other known text fields must be strings; at least one image and a prompt required; unknown fields, repeated fields and original file parts/order preserved | `ImagesMultipartCodec` + `ImagesMultipartForm`; exact reference messages/params |
| `src/routes/images/handler.ts:29-107`; `src/clients/copilot-client.ts:239-261,376-398` | Resolve only when the model is a string (edit omitted/null and multipart omitted skip catalog+gate); load catalog when missing, resolve exact/dash-dot, `resolvedModel == null` → `400 "The selected model could not be resolved."` param `model`; endpoint gate `/v1/images/generations` or `/v1/images/edits` → `"The selected model does not advertise <endpoint>."` param `model`; rewrite model (JSON field or multipart `model` field); upstream path `/v1/images/generations` \| `/v1/images/edits`; `X-Initiator: user`; retry class `Capacity`; SSE or JSON response; stream failure/timeout emits `event: error` with `data: {"error":{"type":"timeout_error"\|"server_error","message":"Upstream image request timed out."\|"Upstream image stream failed."}}` | `ImagesHandler`, `ImagesModelAdmission`, `ImagesStreamWriter`; `ImagesEdits` shares handler |
| `src/deliver/index.ts`; `src/lib/execution-strategy.ts` (`passthroughSSEChunk`, `onStreamError`) | Non-stream success returns JSON body; stream success forwards frames with `id`/`event`/`data`; upstream stream error/timeout produces one error event; the upstream lease stays held until the stream ends | `ImagesStreamWriter` + `ImagesHandler` stream path; `UpstreamExchange` lease disposal after last frame |
| `src/clients/copilot-client.ts:341-398`; `src/lib/error.ts` | Upstream failures keep status/body (structured body or fallback envelope); ghcp adds diagnostic-header copy of the post-0016a set `retry-after`, `x-github-request-id`, `x-ratelimit-*` (no `x-request-id`; correlation id wins; existing `diagnostic-headers` delta); timeout → `504 timeout_error`, client abort releases the lease without an error body | shared `ProxyErrorMapping` + `OpenAiErrorEncoder` + `UpstreamFailureException.CopyDiagnosticHeaders` |

## Scope

### A. Shared transport, body limits and observability (0014a owns)

- **Bounded request bodies.** Add `src/Ghcp/Kernel/RequestBody/RequestLimits.cs`:
  `JsonBytes = 32 * 1024 * 1024`, `MultipartImageBytes = 64 * 1024 * 1024`,
  `TooLargeMessage = "Request body too large."`. Add a bounded `RequestBufferLease.ReadAsync(PipeReader, long maxBytes,
  CancellationToken)` overload in `Kernel/Conversation/RequestBufferLease.cs`; reject immediately once
  `length + chunk > maxBytes` with `BadHttpRequestException("Request body too large.", 413)` before growing the
  pooled buffer (existing overload delegates with `long.MaxValue`; no behavior change for existing callers).
  `GhcpApplication` sets Kestrel `Limits.MaxRequestBodySize = RequestLimits.JsonBytes` (33,554,432, global;
  Kestrel's default was 30,000,000, so this raises the cap for every existing JSON route by ~3.55 MB, recorded
  under delta `request-body-caps`); only
  `/images/edits` and `/v1/images/edits` with multipart content type are allowed 64 MiB, applied through the
  endpoint before reading the body (`IHttpMaxRequestBodySizeFeature.MaxRequestBodySize`) and through the
  handler's `RequestBufferLease` call. Each 0014a endpoint also checks a declared `Content-Length` against its
  cap before reading and maps `BadHttpRequestException` 413 through `ProxyErrorMapping`/`OpenAiErrorEncoder` to
  `413 {"error":{"message":"Request body too large.","type":"invalid_request_error"}}`. Existing routes
  only see the global Kestrel cap raise; no handler behavior changes. `TestServer` (Host tests) ignores
  `MaxRequestBodySize`, so Host tests prove the handler-level bounded read and `Content-Length` check only;
  the Kestrel cap itself is not exercised by TestServer.
- **Transport content type.** `UpstreamDispatcher.SendOnceAsync` (`UpstreamDispatcher.cs:705-710`) uses
  `attempt.Headers["content-type"]` when a body is present and such a header exists, else
  `application/json` as today. Boundary parameters are forwarded verbatim. Existing callers do not set a
  body `content-type` except where they deliberately pass one.
- **Diagnostics helper.** Expose `UpstreamFailureException.CopyDiagnosticHeaders(HttpResponseMessage upstream,
  HttpResponse response)` (public static, post-0016a set: `retry-after`, `x-github-request-id`,
  `x-ratelimit-*`; **no `x-request-id`**) so success responses reuse one list. 0016a removes `x-request-id`
  from `CaptureDiagnostics`, the pipeline's private copy and `ResponsesResourcesHandler.IsDiagnosticHeader`,
  and `RequestCorrelationMiddleware` writes the client response `x-request-id`; the upstream diagnostic
  `x-request-id` never reaches the client. 0014a/0014b success responses copy those diagnostics from 2xx
  upstreams; embeddings/images failures copy them through the existing exception path. Decisions native
  failures copy them; System One normalized failures copy only `retry-after` (0014b).
- **Mock catalog and smoke schemas.** The default mock `ModelsBody` 8-id list is **not** grown:
  `tests/Ghcp.HostTests/OperatorRoutesTests.cs:174-185` and `.harness/SmokeSupport.fs:296-305` pin it and
  stay untouched. ghcp loads its catalog once at startup (`RoutedAccountStartup.cs:220-228`,
  `ModelCatalog.cs:45-51`), so catalog overrides are set **before ghcp starts**: Host tests pass a per-test
  catalog only through `HostFixture.StartAsync(modelsBody: "<catalog JSON>")` (the existing path forwards to
  `StartMockAsync`, which calls `MockControlState.SetModelsBody` before `ghcp.StartAsync`;
  `HostFixture.cs:168-171,246`), never `MockControlState.SetModelsBody` after startup. Each
  catalog-dependent smoke (`smoke-images`; `smoke-embeddings` has no catalog gate) starts its own mock,
  posts `POST /__mock/control {"modelsBody":"<catalog JSON string>"}` after mock readiness and before
  `startGhcp*`, then starts ghcp; teardown stops both children, so no restore step is relied on. Mock
  paths/constants live in new `MockEndpointMap.*.cs` partials with one call line per new partial in `Map`;
  `MockEndpointMap.cs` stays <= 800 lines (796 on `462beb2c`; +2 = 798 for 0014a).
- **Guard ordering and errors.** JSON routes: read capped body, parse JSON syntax (reject malformed, empty,
  duplicate keys, invalid UTF-8 as the reference-shaped `400`), then `IRequestGuard.AcquireAsync(ErrorDialect.OpenAi)`,
  then schema validation, then dispatch. Images routes (`parse: none`): `IRequestGuard` runs **before**
  content-type/body parsing; a guard rate-limit/manual error therefore wins over a bad image body. Local
  errors use `OpenAiErrorEncoder`; upstream failures use `ProxyErrorMapping`; no body/token/prompt is logged.
- **Request activity (0016a).** Use `RequestActivityAccessor`/`RequestActivityRecorder` as landed by 0016a:
  record the requested model, resolution mapping (`AUTO_CORRECT` for dash/dot, none for exact or omitted
  edit model), upstream effects/recovery through the recorder's recovery attribution, completion state
  (`completed`, `failed`, `aborted`, streaming until lease/stream end), and sanitized error summary. Do not
  record the body, prompt, file bytes, auth headers or tokens; non-generative endpoints omit the `path` tier
  value as 0016a requires. No new `RequestActivity` types are added here.
- **Routing/auth/M365.** Routes are loopback-host routed by the existing 0013a middleware; handlers use the
  dispatcher/bearer selected for the request target and add no auth or account logic. M365 target refusal for
  images is owned by 0019b's `M365TargetGate` (not implemented on main); 0014a adds no dead M365 check. No
  config key, CLI flag, env var or package is added.

### B. Embeddings slice (`src/Ghcp/Features/Embeddings/`)

Files: `EmbeddingsEndpoint.cs` (`POST /embeddings`, `POST /v1/embeddings`), `EmbeddingsHandler.cs`,
`EmbeddingsRequestValidator.cs`, `EmbeddingsRequest.cs`.

- Validation exactly matches reference map row 1 and messages/details cap 200, context `openai.embeddings`.
  JSON content type is `application/json` (media type case-insensitive, parameters ignored); missing/other
  yields `400 Invalid request payload` param `openai.embeddings` with root `invalid_type` expecting object
  and received `undefined` (missing) or `string` (other) — delta `auxiliary-content-type`. Malformed/empty/
  duplicate/invalid-UTF-8 JSON yields `400 {"error":{"message":"Bad Request","type":"invalid_request_error"}}`
  — delta `auxiliary-json-safety`.
- Normalization preserves all caller fields/lexemes and key order; only a string `input` is replaced by a
  one-element array carrying the exact JSON string value. An array input forwards the original request bytes
  unchanged (minus a UTF-8 BOM if present, matching existing routes). Unknown fields are forwarded, not
  dropped (no `lossy_field_ignored`).
- Dispatch: method POST, path `embeddings`, body `application/json`, retry class `EffectFree`,
  `EffectiveModel = request.Model`, `DefaultError = "Failed to create embeddings"`, no catalog load, no model
  existence/endpoint gate. `EffectFree` replays transient statuses 408/429/500/502/503/504/529 (matching the
  reference `retryable: true` → `isTransientUpstreamStatus`, which includes capacity 429/529). On 2xx: require
  the upstream content to parse as JSON (any valid JSON value; duplicate keys accepted) else
  `500 {"error":{"message":"upstream response body is not valid JSON","type":"error"}}`; then copy the raw
  upstream 2xx JSON bytes, content type and post-0016a diagnostic headers (`retry-after`,
  `x-github-request-id`, `x-ratelimit-*`, no `x-request-id`; delta `auxiliary-response-bytes`).
  Non-2xx/timeout/transport errors follow shared mapping and the same diagnostics.
- Client abort cancels the dispatch, releases the lease and records aborted; timeout answers `504 timeout_error`
  or the shared mapping.

### C. Images slices (`src/Ghcp/Features/ImagesGenerations/`, `src/Ghcp/Features/ImagesEdits/`)

`ImagesGenerations` files: `ImagesGenerationsEndpoint.cs` (`POST /images/generations`, `/v1/images/generations`),
`ImagesHandler.cs` (shared generation/edit handler), `ImagesRequestValidator.cs`,
`ImageGenerationRequest.cs`, `ImageEditRequest.cs`, `ImageReference.cs`,
`ImagesModelAdmission.cs`, `ImagesStreamWriter.cs`.
`ImagesEdits` files: `ImagesEditsEndpoint.cs` (`POST /images/edits`, `/v1/images/edits`),
`ImagesMultipartCodec.cs`, `ImagesMultipartForm.cs`, `ImagesMultipartPart.cs` (part record: name, text value
or file filename/content-type/bytes; ordered). `ImagesGenerations` exposes the shared 64 MiB constant via
`RequestLimits`; `ImagesEdits` depends on `ImagesGenerations`.

- **Content type and parsing.** Generations accept only JSON (`application/json` media type, params ignored,
  case-insensitive) else the exact reference generation message; edits with multipart media type parse
  multipart, JSON media type parse JSON, anything else gets the exact edit message. Missing content type
  produces the same content-type error (reference message, param `body`). Malformed/empty/duplicate/invalid-UTF-8
  JSON yields `400 {"error":{"message":"The request body must be valid JSON.","type":"invalid_request_error","param":"body"}}`
  (duplicate/invalid-UTF-8 part of delta `auxiliary-json-safety`). Malformed multipart yields the exact
  `"The multipart request body could not be parsed."` error. `MultipartReader` (BCL, AOT-clean) is used with a
  per-request 64 MiB byte cap; no packages added.
- **JSON validation** matches reference schema rows 3: exact `openai.images.generations` /
  `openai.images.edits` contexts, Zod-shaped details/messages, 200-detail cap. Unknown JSON fields preserved
  and forwarded. Reference Zod object key order is the wire order; ghcp rewrites only `model` in the original
  bytes via `JsonRewrite` (or emits the canonical reference-order object) and preserves unknown lexemes.
- **Multipart validation and forwarding.** Use the reference checks and exact messages (`image`/`image[]`/
  `mask` must be files, prompt nonempty, duplicate/nonboolean model/stream, at least one image, prompt
  required). Preserve all parts in order: repeated images, `image`+`image[]`, repeated unknown fields, each
  file's exact bytes including NUL/CRLF, filename, content type and the caller's boundary. Rewriting `model`
  replaces only that one text part's value in place; if omitted no rewrite occurs. Serialization produces a
  valid multipart body with the original boundary; no re-encoding of file bytes.
- **Model resolution and admission.** `ImagesModelAdmission` is the only gate: if the requested model is a
  string (generation always; edit JSON when present; multipart `model` present), load the catalog if `Models`
  is null/empty (`ModelCatalog.GetModelsAsync`), resolve with `ModelResolver.Resolve`, return
  `400 "The selected model could not be resolved."` param `model` when unresolved, then check
  `ModelCatalog.SupportsEndpoint(resolved, "/v1/images/generations"|"/v1/images/edits")`; failure returns
  `400 "The selected model does not advertise <endpoint>."` param `model`. If edit model is omitted or null
  (JSON) or absent (multipart), skip catalog load, resolution, gate and rewrite entirely. Resolved model is
  written back to the upstream payload. `ImagesModelAdmission` is pure/injectable and tested without HTTP.
- **Dispatch and response.** Upstream path `/v1/images/generations` or `/v1/images/edits`, method POST,
  JSON content type or multipart original boundary, headers include `X-Initiator: user`, retry class
  `Capacity`, `EffectiveModel` resolved/requested model (omitted edit: null), default error
  `"Failed to generate images"` / `"Failed to edit images"` (only fallback message; fixtures pin reference
  fallback body). Non-stream 2xx requires valid JSON (any valid JSON value) else 500
  `"upstream response body is not valid JSON"` with type `error`; copy raw 2xx JSON bytes + content type +
  post-0016a diagnostics (`retry-after`, `x-github-request-id`, `x-ratelimit-*`, no `x-request-id`; delta
  `auxiliary-response-bytes`).
- **SSE.** The `stream: true` request (JSON or multipart) or an upstream `text/event-stream` response writes
  `text/event-stream`; read frames with `SseFrameReader`, forward `id`, `event` and `data` in order, one `data:`
  line per original data line (multi-line data preserved), drop comments/retry/blank padding (reference
  `passthroughSSEChunk` emits `id`/`event`/`data` only). Hold the `UpstreamExchange`/recovery lease until the
  last byte is written or the client disconnects. On upstream read failure or timeout after the stream starts,
  emit exactly one `event: error` frame with `data: {"error":{"type":"timeout_error","message":"Upstream image
  request timed out."}}` for a timeout-like failure or `{"error":{"type":"server_error","message":"Upstream
  image stream failed."}}` otherwise, then end cleanly (HTTP 200 already committed). Before the stream starts,
  timeout maps to the normal `504` JSON envelope; client abort cancels upstream and releases the lease with no
  further bytes.
- **Shared behavior.** Guard order as A; body cap JSON 32 MiB (global Kestrel raise noted in A), multipart
  64 MiB; post-0016a diagnostics on success and failure (no `x-request-id`); request activity metadata for
  both operations and stream lifetime; no auth/M365/config changes.

## Tests (R-COUNTS, exact)

All new test classes carry `[Timeout(10_000)]` (class or method) and use `FakeTimeProvider` where time
matters; no sleeps. Fixture roots mirror the new slices: `tests/Ghcp.CodecTests/Fixtures/Embeddings/`,
`tests/Ghcp.CodecTests/Fixtures/ImagesGenerations/`, `tests/Ghcp.CodecTests/Fixtures/ImagesEdits/`. No
existing fixture root or frozen evidence is modified.
`OracleProvenanceTests` stays green (its scoped roots do not include the new roots; the new provenance test
covers them).

| Class | Project | Threshold | Composition |
|---|---|---|---|
| `EmbeddingsValidationTests` | `Ghcp.CodecTests` | 22 | 14 fixture rows via data source (`RequestCaseMatchesReference`) from `Fixtures/Embeddings/validation.json` (minimal string/model; empty string; array input; empty array; dimensions 0; dimensions 2048; large dimensions; encoding float; encoding base64; user; unknown field; dimensions null; encoding null; user null) + 8 named tests: `MissingModelRejected`, `EmptyModelRejected`, `NegativeDimensionsRejected`, `FractionalDimensionsRejected`, `EncodingFormatInvalidRejected`, `UserEmptyRejected`, `InputArrayNonStringRejected`, `NonObjectRootRejected` |
| `EmbeddingsRequestRewriteTests` | `Ghcp.CodecTests` | 8 | `StringInputBecomesSingleElementArray`, `ArrayInputBytesUnchanged`, `UnknownFieldsPreserved`, `DimensionsAndEncodingPreserved`, `UserPreserved`, `NumberLexemesPreservedOutsideInput`, `EscapedStringsPreserved`, `EmptyStringInputBecomesOneEmpty` |
| `ImagesValidationTests` | `Ghcp.CodecTests` | 20 | 18 fixture rows via `RequestCaseMatchesReference`: 11 from `Fixtures/ImagesGenerations/validation.json` (gen minimal; gen missing/empty model; gen missing/empty prompt; stream null/true/false and string reject; n integer valid and non-integer reject) + 7 from `Fixtures/ImagesEdits/validation.json` (edit omitted/null model valid; edit empty/missing images; empty image_url; empty file_id; mask both refs) + 2 named: `BothImageReferencesRejected`, `NeitherImageReferenceRejected` |
| `ImagesMultipartTests` | `Ghcp.CodecTests` | 10 | `FileBytesPreservedExactly`, `RepeatedImagesAndUnknownFieldsPreserveOrder`, `ImageAndImageArrayBothAccepted`, `ModelRewriteKeepsPartsAndBoundary`, `MissingImageRejected`, `ImageTextFieldRejected`, `EmptyPromptRejected`, `DuplicateModelRejected`, `DuplicateStreamRejected`, `StreamNotBooleanRejected` |
| `ImagesStreamTests` | `Ghcp.CodecTests` | 6 | `FramesPreserveIdEventDataInOrder`, `MultilineDataForwardedVerbatim`, `CommentsAndRetryDropped`, `DoneFrameForwardsWithoutData`, `ErrorEnvelopeSerializedForTimeout`, `UpstreamErrorFrameForwarded` |
| `ImageModelAdmissionTests` | `Ghcp.CodecTests` | 8 | `GenerationAdvertisedAccepted`, `GenerationMissingRejected`, `EditAdvertisedAccepted`, `EditMissingRejected`, `EditOmittedModelSkipsCatalog`, `EditNullModelSkipsCatalog`, `EndpointMissingMessageNamesRequestedEndpoint`, `DashDotAliasResolvesBeforeAdmission` |
| `EmbeddingsImageFixtureManifestTests` | `Ghcp.CodecTests` | 1 | `Fixtures/Embeddings`, `Fixtures/ImagesGenerations` and `Fixtures/ImagesEdits` manifests exist (`manifest.json`), list every case/probe input and sha256, and the oracle manifests record ghc-proxy `ee0b3d56…`, clean checkout and generator commands |
| `EmbeddingsImageThresholdsTests` | `Ghcp.CodecTests` | 1 | committed `docs/evidence/0014a-embeddings-images/count-thresholds.json` equals parsed `count-thresholds.oracle.json` entry for entry |
| `EmbeddingsImageMutationPlanTests` | `Ghcp.CodecTests` | 1 | parsed mutation plan matches evidence table; 14 unique ids, all `caught`, red+green logs exist (early return only while `mutation-plan.json` is absent) |
| `EmbeddingsImageProvenanceTests` | `Ghcp.CodecTests` | 1 | fixture roots claimed once with matching sha256; manifests list goal/evidence inputs, pinned commit/clean, generator closure reaches pinned ghc-proxy src, parser declares mdast/GFM inputs; then the two smoke names `pass` in `artifacts/smoke.json`/`GHCP_SMOKE_RESULTS` (smoke assertion last; early return only while absent after every other assertion passed) |
| `EmbeddingsImageMatrixCoverageTests` | `Ghcp.CodecTests` | 1 | parity-matrix rows `POST /embeddings`, `/images/generations`, `/images/edits` carry tag `0014a`; delta ids `auxiliary-json-safety`, `auxiliary-content-type`, `auxiliary-response-bytes`, `request-body-caps`, `diagnostic-headers` extension exist in `DeltaIds.All`; canonical-ir passthrough section names the three slices; new fixture root/test-class/fixture-root uniqueness |
| `EmbeddingsRouteTests` | `Ghcp.HostTests` | 10 | `ForwardPathAuthAndModel`, `StringInputNormalizesToArrayUpstream`, `UnknownFieldsDimensionsPreserved`, `EffectFreeReplaysTransientAndCapacity`, `UpstreamTimeoutMapsTo504`, `RateLimitReturns429WithoutUpstream`, `SuccessDiagnosticsForwarded`, `ErrorDiagnosticsAndStatusCopied`, `InvalidUpstreamJsonBecomesFiveHundred`, `RequestBodyCapRejectsOver32Mb` |
| `ImagesRouteTests` | `Ghcp.HostTests` | 20 | `GenerationResolvesAndRewritesModel`, `GenerationContentTypeErrorsMatchReference`, `GenerationContentTypeMissingExactError`, `GenerationMalformedJsonExactError`, `GenerationMinimalJsonForwardsFieldsPreserved`, `GenerationEndpointNotAdvertisedRejected`, `EditJsonResolvesAndRewritesModel`, `EditJsonOmittedModelSkipsCatalogAndGate`, `EditJsonNullModelSkipsCatalogAndGate`, `EditJsonMissingAdvertisedEndpointRejected`, `CapacityRetryReplaysButFiveHundredDoesNot`, `GenerationStreamForwardsFramesAndHoldsLease`, `GenerationStreamTimeoutEmitsTimeoutError`, `GenerationStreamFailureEmitsServerError`, `GenerationStreamClientAbortReleasesUpstream`, `SuccessCopiesDiagnosticHeaders`, `UpstreamErrorCopiesDiagnosticsAndStatus`, `InvalidUpstreamJsonBecomesFiveHundred`, `BodyCapsBoundJsonAndMultipart`, `GenerationJsonUnknownFieldsPreserved` |
| `ImagesMultipartRouteTests` | `Ghcp.HostTests` | 10 | `MultipartEditsForwardFileBytesAndBoundary`, `MultipartRepeatedImagesAndUnknownFieldsPreserved`, `MultipartModelRewrittenInPlace`, `MultipartOmittedModelSkipsCatalog`, `MultipartStreamTrueForwardsSse`, `MultipartStreamFalseReturnsJson`, `MultipartMissingImageRejected`, `MultipartImageTextFieldRejected`, `MultipartMalformedBodyRejected`, `MultipartPromptEmptyRejected` |

Sums: Codec 22+8+20+10+6+8+1+1+1+1+1 = **79**; Host 10+20+10 = **40**; 0014a **119**.
Case names are literal TUnit display names; data-source row display text is recorded from the TRX in the
fixture oracle and never cited in mutation proofs. `EmbeddingsRouteTests.EffectFreeReplaysTransientAndCapacity`
replays a 500→200 sequence (two upstream calls, final 200) and a 429 replay. The success-diagnostic cases
`EmbeddingsRouteTests.SuccessDiagnosticsForwarded` and `ImagesRouteTests.SuccessCopiesDiagnosticHeaders`
assert the client `x-request-id` equals the `RequestCorrelation` id (never the mock upstream
`mock-correlation-0001`) while copying `retry-after`, `x-github-request-id` and `x-ratelimit-*`; both
script `x-request-id: mock-correlation-0001` on the upstream 2xx so the correlation assertion is non-vacuous.

## Done when

- **Base-red proof on the post-0016a merge-base** (record its 40-hex SHA in
  `artifacts/0014a/base/commit.txt`; artifacts under `artifacts/0014a/base/`, described in the evidence
  file; re-verify anchors and commands at implementation start): for each new Host class run
  `dotnet test tests/Ghcp.HostTests/Ghcp.HostTests.csproj -c Release --no-restore -- --treenode-filter "/*/*/EmbeddingsRouteTests/*" --output detailed --report-trx --report-trx-filename base-red.trx --results-directory artifacts/0014a/base`
  (and `ImagesRouteTests`, `ImagesMultipartRouteTests`); on base the filter matches no tests, TUnit writes a
  zero-test TRX and exits 8 (not 0). For Codec classes run the same command with
  `tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj`; each new class filter exits 8 and produces `@total = 0` on
  base. The smoke checks fail on base (unknown route 404) with real names `smoke-embeddings`, `smoke-images`.
  Do not copy any existing class/threshold; base-red is the new classes/fixture roots/smoke names only.
- **Behavior checks:** `env -u CI -u GITHUB_ACTIONS -u GHCP_CI_CODE_COMMIT NuGetAudit=false dotnet fsi build.fsx gate`
  passes; specifically Codec/Host class filters above pass with the exact thresholds in
  `docs/evidence/0014a-embeddings-images/count-thresholds.json`; `build.fsx smoke` reports
  `smoke-embeddings` and `smoke-images` `pass`; `build.fsx self-test` stays green (existing 8 cases; no
  self-test edits unless a harness module changes, which it does not in 0014a).
- **R-COUNTS capture.** `docs/evidence/0014a-embeddings-images/count-thresholds.json` contains exactly the
  14 rows of the table (class/project/threshold), parsed by `docs/evidence/0014a-embeddings-images/probes/parse-count-thresholds.ts`
  (mdast+GFM) into `count-thresholds.oracle.json`. Add the CI capture step in `.github/workflows/ci.yml`
  immediately after the last capture step on the implementation merge-base (currently the 0013b step at
  `.github/workflows/ci.yml:203-206` on `462beb2c`; re-verify the line at implementation start): name
  `Capture Goal 0014a filtered test counts`, env `GHCP_CI_CODE_COMMIT:
  ${{ github.event.pull_request.head.sha || github.sha }}`, run
  `dotnet fsi build.fsx trx-counts --capture --trx artifacts/counts/0014a --thresholds docs/evidence/0014a-embeddings-images/count-thresholds.json`.
- **Evidence layout.** `docs/evidence/0014a-embeddings-images.md` with `## Mutation proofs` and the canonical
  6-column table (`Id | Mutation | Test | Red log | Green log | Result`); logs under
  `docs/evidence/0014a-embeddings-images/mutations/<id>.{red,green}.trx` and `<id>.json`; probes under
  `docs/evidence/0014a-embeddings-images/probes/` (`generate-embeddings-oracle.ts`,
  `generate-images-oracle.ts`, `generate-stream-oracle.ts`, `parse-count-thresholds.ts`,
  `parse-mutation-plan.ts`; Bun probes run only against the pinned reference, manifests list
  goal/evidence inputs, pinned commit, clean state and output sha256); oracle outputs under
  `tests/Ghcp.CodecTests/Fixtures/Embeddings/`, `Fixtures/ImagesGenerations/` and `Fixtures/ImagesEdits/`
  with `manifest.json` and `oracle` provenance. `docs/evidence/0014a-embeddings-images/smoke-expected.json`
  lists the two smoke names. Log size <= 64 KiB and <= 600 lines; no trimming; one complete summary per
  invocation; headers `commit: <40-hex>`, `command: <exact>`, red `mutation: <path>:<line>` with `- old`/`+ new`,
  green `restored: <path>:<line>`. Every mutation row is `red` with both logs existent (14/14; no `not run`).
- **Mutation plan (14 ids; mutates production code only; one physical line each; exact old/new recorded in
  `<id>.json`; numeric lines on new files are planned targets).** Proof tests are fully qualified display
  names; each listed test must fail in that mutation's own red TRX and pass in its green re-run. `probes/parse-mutation-plan.ts`
  parses this table and the evidence table with mdast+GFM into `mutation-plan.json`; `EmbeddingsImageMutationPlanTests`
  asserts ids unique/all caught/logs exist.

  | Area | Proof test(s) | Mutation |
  |---|---|---|
  | Embeddings validation | `Ghcp.CodecTests.EmbeddingsValidationTests.MissingModelRejected` | **e02** `src/Ghcp/Features/Embeddings/EmbeddingsRequestValidator.cs:61` — skip the required `model` presence check |
  | Embeddings normalization | `Ghcp.HostTests.EmbeddingsRouteTests.StringInputNormalizesToArrayUpstream` | **e01** `src/Ghcp/Features/Embeddings/EmbeddingsHandler.cs:48` — skip string→array `input` normalization |
  | Image JSON refs | `Ghcp.CodecTests.ImagesValidationTests.BothImageReferencesRejected` | **e03** `src/Ghcp/Features/ImagesGenerations/ImagesRequestValidator.cs:74` — accept both `image_url` and `file_id` |
  | Multipart bytes | `Ghcp.CodecTests.ImagesMultipartTests.FileBytesPreservedExactly` | **e04** `src/Ghcp/Features/ImagesEdits/ImagesMultipartCodec.cs:83` — flip the first copied file payload byte |
  | Multipart model rewrite | `Ghcp.CodecTests.ImagesMultipartTests.ModelRewriteKeepsPartsAndBoundary` | **e05** `src/Ghcp/Features/ImagesEdits/ImagesMultipartCodec.cs:112` — skip replacing the `model` text part |
  | Image endpoint gate | `Ghcp.CodecTests.ImageModelAdmissionTests.GenerationMissingRejected` | **e06** `src/Ghcp/Features/ImagesGenerations/ImagesModelAdmission.cs:34` — accept a model that does not advertise the endpoint |
  | Image model rewrite | `Ghcp.HostTests.ImagesRouteTests.GenerationResolvesAndRewritesModel` | **e07** `src/Ghcp/Features/ImagesGenerations/ImagesHandler.cs:118` — forward the requested model instead of the resolved id |
  | Image content type | `Ghcp.HostTests.ImagesRouteTests.GenerationContentTypeMissingExactError` | **e08** `src/Ghcp/Features/ImagesGenerations/ImagesHandler.cs:52` — treat missing content type as JSON |
  | Edit omitted model | `Ghcp.HostTests.ImagesRouteTests.EditJsonOmittedModelSkipsCatalogAndGate` | **e09** `src/Ghcp/Features/ImagesGenerations/ImagesHandler.cs:97` — resolve/catalog-gate an omitted edit model as empty instead of skipping |
  | Image stream timeout | `Ghcp.HostTests.ImagesRouteTests.GenerationStreamTimeoutEmitsTimeoutError` | **e10** `src/Ghcp/Features/ImagesGenerations/ImagesStreamWriter.cs:64` — emit server_error/server message for timeout |
  | Image SSE frames | `Ghcp.CodecTests.ImagesStreamTests.FramesPreserveIdEventDataInOrder` | **e11** `src/Ghcp/Features/ImagesGenerations/ImagesStreamWriter.cs:31` — drop frame `id`/`event` metadata |
  | Image retry class | `Ghcp.HostTests.ImagesRouteTests.CapacityRetryReplaysButFiveHundredDoesNot` | **e12** `src/Ghcp/Features/ImagesGenerations/ImagesHandler.cs:139` — dispatch images as `EffectFree` instead of `Capacity` |
  | Body caps | `Ghcp.HostTests.ImagesRouteTests.BodyCapsBoundJsonAndMultipart` | **e13** `src/Ghcp/Kernel/RequestBody/RequestLimits.cs:12` — set multipart cap to 32 MiB |
  | Upstream JSON check | `Ghcp.HostTests.ImagesRouteTests.InvalidUpstreamJsonBecomesFiveHundred` | **e14** `src/Ghcp/Features/ImagesGenerations/ImagesHandler.cs:171` — copy an invalid 2xx upstream body instead of answering 500 |

- **Design-doc edits (implementation PR).**
  - `docs/design.md`: 0014a row becomes `Done` with the PR number; no other row changes (the activation PR
    already split the goal rows).
  - `docs/design/parity-matrix.md`: rows `POST /embeddings`, `POST /images/generations`, `POST /images/edits`
    already tagged `0014a` by activation; add deltas `auxiliary-json-safety`, `auxiliary-content-type`,
    `auxiliary-response-bytes`, `request-body-caps` (record the global Kestrel cap raise from Kestrel's
    default 30,000,000 to 33,554,432 on all JSON routes, multipart image edits 64 MiB, handler bounded
    reads and 413 mapping), extend `diagnostic-headers` to include these routes (post-0016a set, no
    `x-request-id`), and add `auxiliary-*` ids to `DeltaIds.All` and the delta registry test fixture. Status
    parity table: image local guards 400, unresolved/unadvertised model 400, body cap 413, upstream failures
    as mapped, stream error event 200. Also record in the status/retry notes that images retry `Capacity`
    (superseding Goal 0012's "images (none)" note; evidence `copilot-client.ts:239-261,376-398`) and
    embeddings `EffectFree` replays transient statuses 408/429/500/502/503/504/529.
  - `docs/design/canonical-ir.md` section 2 passthrough paragraph: name `Embeddings`, `ImagesGenerations`,
    `ImagesEdits`, 64 MiB multipart cap, content-type/multipart transport; no IR/adapters added.
  - `docs/design/security.md:198`: state Kestrel's 30,000,000 default is raised to 33,554,432 for all JSON
    routes, add the 64 MiB multipart edit cap plus explicit bounded reads/413, and note Host tests prove the
    handler-level checks only; update section H pins if line moves.
  - `docs/design/slice-map.md` + `.harness/slice-dependencies.txt`: materialize `Embeddings`,
    `ImagesGenerations`, `ImagesEdits`, `Kernel/RequestBody` files and rows:
    `Embeddings -> OpenAiChatProtocol` (error encoder), `Embeddings -> RequestActivity` (activity
    accessor/recorder), `ImagesGenerations -> OpenAiChatProtocol`, `ImagesGenerations -> ModelCatalog`,
    `ImagesGenerations -> ModelResolution`, `ImagesGenerations -> RequestActivity`, `ImagesEdits ->
    ImagesGenerations`. No guard edge is needed: `IRequestGuard` is
    `Kernel/InboundGuard/IRequestGuard`, available to every slice. No wildcard edge is added.
  - `docs/design/harness-and-ci.md:120-142`: add the 0014a smoke and capture-step description beside the
    0013a/0013b goal entries. `docs/design/performance.md` has no request-limit or route table; no edit.
  - `.harness/evidence-frozen.txt`: append `0014a-embeddings-images` in the merging PR; evidence doc status
    row and goal-table cell first word `Done`. No change to frozen goal files/evidence of 0008/0009/0010a/
    0010b/0012/0013a/0013b/0016a.
- **Section H pins (existing files the implementation edits).**
  - `src/Ghcp/Hosting/GhcpEndpointMap.cs:15-27` — map the three endpoints.
  - `src/Ghcp/Hosting/GhcpApplication.cs:57-66,79-145` — Kestrel `MaxRequestBodySize =
    RequestLimits.JsonBytes`; register `EmbeddingsHandler`, `ImagesHandler`, `ImagesModelAdmission`.
  - `src/Ghcp/Kernel/Conversation/RequestBufferLease.cs:55-107` — bounded overload; existing signature
    unchanged.
  - `src/Ghcp/Features/UpstreamDispatch/UpstreamDispatcher.cs:705-710` — honor body `content-type` header.
  - `src/Ghcp/Features/UpstreamDispatch/UpstreamFailureException.cs:80-94,131-150` — public success
    diagnostic copy helper (or add it beside `CaptureDiagnostics`), post-0016a set with no `x-request-id`.
  - `docs/design.md:189`, `docs/design/parity-matrix.md:21-23,260` (already edited by activation for rows/tags;
    implementation edits deltas/row status), `docs/design/canonical-ir.md:57`, `docs/design/security.md:198`,
    `docs/design/slice-map.md:94,115,131`, `.harness/slice-dependencies.txt`,
    `docs/design/harness-and-ci.md:120-142`, `.harness/evidence-frozen.txt` (implementation only).
  - `.github/workflows/ci.yml:203-206` (capture step insertion after the last existing capture step).
  - `tests/Ghcp.CodecTests/CodecTestTimeoutPolicyTests.cs:19-46` — add all new Codec classes.
  - `tests/Ghcp.HostTests/HostTestTimeoutPolicyTests.cs:8-45` — add `EmbeddingsRouteTests`,
    `ImagesRouteTests`, `ImagesMultipartRouteTests` to `NewRouteTests`.
  - `tools/Ghcp.MockUpstream/MockEndpointMap.cs` (one call line in `Map` per new partial
    (`MockEndpointMap.Embeddings.cs`, `MockEndpointMap.Images.cs`; two lines total; 796 + 2 = 798 <= 800,
    796 on `462beb2c`), new partials holding all new constants and `Map` registrations,
    `MockControlState.cs` — mock paths `/embeddings`, `/v1/images/generations`, `/v1/images/edits`,
    scripted status/body/headers/SSE frames; scripted 2xx success responses for the diagnostic cases carry
    `x-request-id: mock-correlation-0001`. Default `ModelsBody` 8-id list unchanged: Host tests pass a
    per-test catalog only via `HostFixture.StartAsync(modelsBody: ...)`; tests never call
    `MockControlState.SetModelsBody` after ghcp startup. Catalog-dependent smokes start their own mock,
    post `/__mock/control` `modelsBody` before starting ghcp, then start ghcp and stop the pair in teardown
    (no post-start catalog mutation or restore relied on). `OperatorRoutesTests.cs:174-185` and
    `.harness/SmokeSupport.fs:296-305` stay untouched. `tests/Ghcp.HostTests/HostFixture.cs` is unchanged:
    the existing `StartAsync(modelsBody:)` path sets the mock catalog before ghcp starts
    (`HostFixture.cs:168-171,246`).
  - `.harness/Smoke.fs:695-697`, new `.harness/SmokeEmbeddingsImages.fs`, `.harness/All.fsx:74`,
    `.harness/Ghcp.Harness.fsproj:83-88` — add the two smoke checks (each smoke owns and stops its mock/ghcp
    pair; `smoke-images` sets its catalog on that mock before starting ghcp) and load/compile entries.
  - `tests/Ghcp.CodecTests/DeltaIds.cs` and `DeltaRegistryTests.cs` only for the new delta ids;
    `OracleProvenanceTests.cs` stays unedited and green; `NamingGuard` needs no edit (all new fixture roots
    mirror slice folders (`Embeddings`, `ImagesGenerations`, `ImagesEdits`); test classes are unique and
    carry the `Tests` suffix; no new top-level type reuses an existing name). New fixture-root class checks
    live in `EmbeddingsImageMatrixCoverageTests`.
- **No stale placeholders:** all counts above are concrete; activation round records no `0014` unsplit
  references outside the split rationale/history and existing frozen evidence.

## Size (honest recost, no waiver)

Yardsticks: 0009 171 cases (22 h, waived), 0010a 21.25 h (waived), 0010b 22 h (waived, 14 mutations),
0012/0013b 11 h with 128 cases + 21 mutations, 0016a 11.75 h with 151 cases + 17 mutations.
0014a volume itemization:

| Area | Estimate |
|---|---|
| A. Shared transport/body caps/diagnostics/guard/activity plumbing (new `RequestLimits`, lease overload, Kestrel cap, dispatcher content-type, success diagnostic helper, 4 existing test-policy/pin edits) | 2.25 h |
| B. Embeddings slice (validator + JSON rewrite preserving lexemes + handler + 22 Codec + 10 Host cases + fixtures) | 2.75 h |
| C. Images JSON validation/admission/handler/SSE writer + multipart codec preserving bytes/order/boundary + 20+10 Host and 20+10+6+8 Codec cases + fixtures/oracles | 4.5 h |
| D. Probes/fixtures/manifests (3 Bun generators, parse scripts, 3 oracle outputs), R-COUNTS/mutationplan/provenance/matrix tests, 14 mutation runs (`--output detailed` TRX red+green), base-red, smoke 2 checks, CI step, design docs | 1.25 h |
| **Total** | **10.75 h** (band 9.5-12 h) |

Skew analysis: the multipart byte/order preservation, 32/64 MiB bounded reads and SSE lease/error paths are
the only risky parts; the 2.75 h embeddings estimate is generous for a loose schema and one normalization. At
10.75 h there is ~1.25 h headroom under the 12 h ceiling; no owner waiver is required. A further split
(embeddings alone ~5.5 h; images ~8.5 h) would leave a tiny embeddings contract and duplicate the shared
body-cap/diagnostic plumbing, so it is not recommended. 0014b starts from this merged result and is costed
separately at 11.75 h (see its Size), consuming the shared pieces above unchanged.
Total series 22.5 h (band 21-24 h); combined former 0014 needed either a waiver (>12 h) or this two-contract
split; the split is chosen (no owner waiver requested).

## Change log

- 2026-12-27 (contract lane r2): activated from the Provisional 0014 stub; split former 0014 into 0014a
  (embeddings + images, 119 cases, 14 mutations, 2 smoke checks, ~10.75 h) and 0014b (decisions + System One,
  161 cases, 18 mutations, 2 smoke checks, ~11.75 h) after the combined recost (~22.5 h) exceeded 12 h; pinned
  ghc-proxy `ee0b3d56`; recorded reference-exact embeddings/images validation, content-type/body-cap deltas,
  model admission (including edit-without-model), multipart preservation, SSE error-event semantics,
  capacity retry for images (superseding the "retry none" note), 0016a as prerequisite, and M365 refusal as
  0019b's `M365TargetGate`.
- 2026-12-27 (review r1 fixes): made ordering binding 0014a -> 0014b (0014b consumes shared pieces
  unchanged); post-0016a diagnostic set without `x-request-id` plus success correlation-id assertion;
  `EffectFree` transient/capacity replay case; Kestrel 30,000,000 default and global cap raise under
  `request-body-caps`; per-test catalogs and `MockEndpointMap` partials staying <= 800 lines; fixture roots
  `ImagesGenerations`/`ImagesEdits`; line anchors and reference ranges corrected.
- 2026-12-27 (review r2 fixes): catalog overrides set before ghcp starts (Host tests only via
  `HostFixture.StartAsync(modelsBody:)`; each catalog-dependent smoke posts `/__mock/control` on its own
  mock before ghcp start and stops the pair); one `Map` call line per `MockEndpointMap` partial; success
  diagnostics script an upstream `x-request-id: mock-correlation-0001`.
