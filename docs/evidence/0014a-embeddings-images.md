# 0014a - Embeddings and images passthrough evidence

Goal: `goals/0014a-embeddings-images.md`.

## Done when

- Codec 79 + Host 40 = 119 targeted cases pass and the `count-thresholds.json` rows match the
  contract R-COUNTS table (14 rows).
- Base-red on `7d7ea413` (the post-0016a merge-base; every new class filter has zero tests and exits 8),
  14 mutation proofs (`e01`-`e14`), probes regenerate byte-identically, and the two smoke checks
  `smoke-embeddings` and `smoke-images` pass on the published binary.

## Base-red proof

On merge-base `7d7ea413b0b0067a2aa5fa6ad805321005ffa9e0` the artifacts under `artifacts/0014a/base/`
record: `commit.txt`; one `base-red-<Class>.trx` for each new Codec and Host class, where the
class-scoped filter matches zero tests and `dotnet test` exits 8 with `@total = 0`; and
`smoke-base.txt`, where `/embeddings`, `/v1/images/generations` and `/v1/images/edits` answer 404 on
the base binary, so `smoke-embeddings` and `smoke-images` fail with their real names.

## Mutation proofs

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| e01 | `src/Ghcp/Features/Embeddings/EmbeddingsHandler.cs:32` — skip string input normalization | `Ghcp.HostTests.EmbeddingsRouteTests.StringInputNormalizesToArrayUpstream` | [red](0014a-embeddings-images/mutations/e01.red.trx) | [green](0014a-embeddings-images/mutations/e01.green.trx) | red |
| e02 | `src/Ghcp/Features/Embeddings/EmbeddingsRequestValidator.cs:61` — skip the required model presence check | `Ghcp.CodecTests.EmbeddingsValidationTests.MissingModelRejected` | [red](0014a-embeddings-images/mutations/e02.red.trx) | [green](0014a-embeddings-images/mutations/e02.green.trx) | red |
| e03 | `src/Ghcp/Features/ImagesGenerations/ImagesRequestValidator.cs:135` — accept both image_url and file_id | `Ghcp.CodecTests.ImagesValidationTests.BothImageReferencesRejected` | [red](0014a-embeddings-images/mutations/e03.red.trx) | [green](0014a-embeddings-images/mutations/e03.green.trx) | red |
| e04 | `src/Ghcp/Features/ImagesEdits/ImagesMultipartCodec.cs:127` — flip the first copied file payload byte | `Ghcp.CodecTests.ImagesMultipartTests.FileBytesPreservedExactly` | [red](0014a-embeddings-images/mutations/e04.red.trx) | [green](0014a-embeddings-images/mutations/e04.green.trx) | red |
| e05 | `src/Ghcp/Features/ImagesEdits/ImagesMultipartCodec.cs:88` — skip replacing the model text part | `Ghcp.CodecTests.ImagesMultipartTests.ModelRewriteKeepsPartsAndBoundary` | [red](0014a-embeddings-images/mutations/e05.red.trx) | [green](0014a-embeddings-images/mutations/e05.green.trx) | red |
| e06 | `src/Ghcp/Features/ImagesGenerations/ImagesModelAdmission.cs:76` — accept a model that does not advertise the endpoint | `Ghcp.CodecTests.ImageModelAdmissionTests.GenerationMissingRejected` | [red](0014a-embeddings-images/mutations/e06.red.trx) | [green](0014a-embeddings-images/mutations/e06.green.trx) | red |
| e07 | `src/Ghcp/Features/ImagesGenerations/ImagesHandler.cs:143` — forward the requested model instead of the resolved id | `Ghcp.HostTests.ImagesRouteTests.GenerationResolvesAndRewritesModel` | [red](0014a-embeddings-images/mutations/e07.red.trx) | [green](0014a-embeddings-images/mutations/e07.green.trx) | red |
| e08 | `src/Ghcp/Features/ImagesGenerations/ImagesHandler.cs:79` — treat missing content type as JSON | `Ghcp.HostTests.ImagesRouteTests.GenerationContentTypeMissingExactError` | [red](0014a-embeddings-images/mutations/e08.red.trx) | [green](0014a-embeddings-images/mutations/e08.green.trx) | red |
| e09 | `src/Ghcp/Features/ImagesGenerations/ImagesHandler.cs:132` — resolve an omitted edit model as empty instead of skipping | `Ghcp.HostTests.ImagesRouteTests.EditJsonOmittedModelSkipsCatalogAndGate` | [red](0014a-embeddings-images/mutations/e09.red.trx) | [green](0014a-embeddings-images/mutations/e09.green.trx) | red |
| e10 | `src/Ghcp/Features/ImagesGenerations/ImagesStreamWriter.cs:43` — emit server_error for a stream timeout | `Ghcp.HostTests.ImagesRouteTests.GenerationStreamTimeoutEmitsTimeoutError` | [red](0014a-embeddings-images/mutations/e10.red.trx) | [green](0014a-embeddings-images/mutations/e10.green.trx) | red |
| e11 | `src/Ghcp/Features/ImagesGenerations/ImagesStreamWriter.cs:36` — drop frame id/event metadata | `Ghcp.CodecTests.ImagesStreamTests.FramesPreserveIdEventDataInOrder` | [red](0014a-embeddings-images/mutations/e11.red.trx) | [green](0014a-embeddings-images/mutations/e11.green.trx) | red |
| e12 | `src/Ghcp/Features/ImagesGenerations/ImagesHandler.cs:180` — dispatch images as EffectFree | `Ghcp.HostTests.ImagesRouteTests.CapacityRetryReplaysButFiveHundredDoesNot` | [red](0014a-embeddings-images/mutations/e12.red.trx) | [green](0014a-embeddings-images/mutations/e12.green.trx) | red |
| e13 | `src/Ghcp/Kernel/RequestBody/RequestLimits.cs:12` — set multipart cap to 32 MiB | `Ghcp.HostTests.ImagesRouteTests.BodyCapsBoundJsonAndMultipart` | [red](0014a-embeddings-images/mutations/e13.red.trx) | [green](0014a-embeddings-images/mutations/e13.green.trx) | red |
| e14 | `src/Ghcp/Features/ImagesGenerations/ImagesHandler.cs:200` — copy an invalid 2xx upstream body instead of answering 500 | `Ghcp.HostTests.ImagesRouteTests.InvalidUpstreamJsonBecomesFiveHundred` | [red](0014a-embeddings-images/mutations/e14.red.trx) | [green](0014a-embeddings-images/mutations/e14.green.trx) | red |

## Review follow-up

Review r1 fixes applied:

- P1 (`RequestBufferLease.ReadAsync` overflow double `AdvanceTo`): one `AdvanceTo` per completed
  read attempt. `EmbeddingsRouteTests.RequestBodyCapRejectsOver32Mb` now also drives a direct `Pipe`
  overflow (more than `maxBytes`, no `Content-Length`) and asserts the `BadHttpRequestException` with
  status 413, exact message and `ProxyErrorMapping` result.
- P2 413 message: `ProxyErrorMapping` normalizes any 413 `BadHttpRequestException` (including
  Kestrel's max-body-size detail) to `RequestLimits.TooLargeMessage`; `ProxyErrorMappingTests` and
  `ChatCompletionsHandlerTests` assert the exact message.
- P2 duplicate pump: removed the production-uncalled `CopyFramesAsync` and the 4-argument test-only
  `PumpAsync`; `ImagesStreamTests` drives the single production `PumpAsync` loop.

Remaining non-blocking P2 notes (recorded, not changed):

- Forwarding the raw multipart `Content-Type` can be rejected by `System.Net.Http.Headers.MediaTypeHeaderValue.Parse`
  when the inbound parser accepted a trailing semicolon; reconstructing `multipart/form-data; boundary=...`
  would align both parsers (Neon F2.1).
- `ImagesMultipartCodec.Serialize` writes decoded `filename*` values without escaping quotes or CR/LF
  (Neon F2.2); text-part `Content-Type` and non-UTF-8 text bytes are not preserved (Opus P2 #6).
- `ImagesHandler` has a mutation-only `requestedModel ?? string.Empty` inside the non-null branch and
  `ImagesModelAdmission` repeats the null guard (Neon F2.4 / Opus P2 #5).
- Some request/form properties have no production readers: `ImageEditRequest.Images`, `.Mask`,
  `.Prompt` (test only), `ImageReference.ImageUrl`, `.FileId`, `ImagesMultipartForm.ContentType`
  (Opus P2 #4).
- Multipart handling holds the lease and copies parts and the serialized payload, peaking at about
  three times the 64 MiB edit cap (Opus P2 #7).
