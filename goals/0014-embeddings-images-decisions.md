# 0014 - Embeddings, images, Decisions and System One

Status: Provisional
Activation: refine against accepted earlier goals first.
Prerequisite: 0012 accepted
Design: [canonical-ir section 2](../docs/design/canonical-ir.md) (passthrough slices; decisions 2 + 2 adapters)
Parity rows: `POST /embeddings`, `POST /images/generations`, `POST /images/edits`, `POST /decisions`, `POST /systemone`.
Reference: ghc-proxy `src/routes/{embeddings,images,decisions,systemone}/`, `src/ingest/validation/*`,
`src/translator/decisions/*`, `docs/design/decisions-api.md`.

## Intended advance

The remaining OpenAI-compatible surfaces work: explicit passthrough slices for embeddings and
images, and the `DecisionQuestionSet` IR (2 inbound + 2 outbound adapters) for decisions.

## Provisional contract

1. **Observable pass condition.** Fixture tests cover:
   - embeddings: a string input is normalized to an array;
   - images: admission only for models advertising the endpoint; unknown model -> 400; multipart
     with repeated fields and files preserved (byte-equal parts); SSE image streams; OpenAI error
     envelope on stream failure;
   - decisions: native vs System One per model; placeholder names restored; untranslatable fields
     -> 400;
   - System One: keyed shape validated; refused on M365 targets.
   - Request activity records metadata only (asserted).
2. **Judging artifact.** `build.fsx gate`.
3. **Failure control.** Multipart stays AOT-clean (`MultipartReader`); body caps enforced.
4. **Out of scope.** New features beyond ghc-proxy.
5. **Evidence plan.** A route -> fixture table.
6. **Mergeable alone.** Yes.
