# 0005 - Chat Completions parity: Copilot chat shaping through patch operations

Status: Provisional
Activation: refine against accepted earlier goals first.
Prerequisite: 0004 accepted
Design: [canonical-ir section 5](../docs/design/canonical-ir.md) (patch vocabulary, `CopilotChatWire` list), [parity-matrix](../docs/design/parity-matrix.md) (chat rows, status table)
Parity rows: chat request shaping, chat request defaults, chat response shaping, exact model lookup + dash/dot,
unknown-model forwarding, image-only reject, Copilot header profile + `X-Initiator` + subagent markers (chat).
Reference: ghc-proxy `src/adapters/openai-chat-adapter.ts`, `src/core/capi/*`, `src/routes/chat-completions/*`,
`src/transform/{resolve-model,model-rewrite}.ts`, `tests/model-routing.test.ts`.

## Intended advance

Chat clients get exactly ghc-proxy's upstream behavior (including premium-request accounting via
`X-Initiator` and cache checkpoints) through the passthrough-patched tier. The patch vocabulary
and `JsonStreamRewriter` exist and are reused by every later wire.

## Provisional contract

1. **Observable pass condition.**
   - CodecTests (JIT and `--aot`) cover every op in the vocabulary, plus the `CopilotChatWire`
     request list and frame projection. Expected upstream bodies come from fixtures derived from
     ghc-proxy source and tests (each fixture cites the source), compared as canonicalized JSON.
   - HostTests cover:
     - initiator `user` vs `agent`;
     - checkpoint placement for system/developer, last tool and last non-user message;
     - forced `include_usage` per profile;
     - `max_tokens` defaulting and `max_completion_tokens` renaming;
     - image-only 400;
     - unknown model forwarded unchanged;
     - response/chunk allowlist with `developer` role removed.
   - The request activity reports `passthrough-patched` for these requests.
   - `bench macro` S1/S2 rows are re-recorded and show no allocation per request above 4 KB on S1.
2. **Judging artifact.** `build.fsx gate`; fixture tree; result JSON.
3. **Failure control.** A shaping rule that the vocabulary cannot express is a design change
   (canonical-ir.md) in the same PR, never an ad-hoc code path.
4. **Out of scope.** Model rewrite/fallback policies (0011); queue (0012).
5. **Evidence plan.** A ghc-proxy rule -> fixture -> test table.
6. **Mergeable alone.** Yes.
