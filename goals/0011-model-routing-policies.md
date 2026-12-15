# 0011 - Model routing and request policies

Status: Provisional
Activation: refine against accepted earlier goals first.
Prerequisite: 0010 accepted
Design: [canonical-ir section 4](../docs/design/canonical-ir.md); D5 in [design.md](../docs/design.md)
Parity rows: `modelRewrites`, Claude family fallback (`modelFallback`, `MODEL_FALLBACK_CLAUDE_*`; unified across paths, D5),
small-model compact routing, `modelReasoningEfforts`, `chatCompletionsUseMaxCompletionTokens`, `acceptToolReference`,
`useFunctionApplyPatch`, Responses request policies (parameter filters, context management, compaction slicing,
`phase` strip, `max_output_tokens >= 16`, effort clamp).
Reference: ghc-proxy `src/transform/*`, `src/lib/model-resolver.ts`, `docs/design/model-routing.md`, `docs/research/environment-variables.md`.

## Intended advance

Every ghc-proxy routing and request-shaping knob works from the same keys and env vars, applied in
one place before wire selection (policies) or in the wire patch lists (quirks), and visible in the
model trace.

## Provisional contract

1. **Observable pass condition.**
   - A table-driven test per key reproduces ghc-proxy's documented behavior, including env > file >
     default for `MODEL_FALLBACK_*` and compact-request safety checks.
   - Family fallback applies on Chat, native Messages and Responses paths (D5); a test per path
     records the delta.
   - The model trace lists each transform.
2. **Judging artifact.** `build.fsx gate`.
3. **Failure control.** Any other divergence from ghc-proxy's per-path behavior needs an entry in
   parity-matrix.md deltas.
4. **Out of scope.** Overload fallback (0012); multi-account (0013).
5. **Evidence plan.** A key -> test table.
6. **Mergeable alone.** Yes.
