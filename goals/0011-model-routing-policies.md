# 0011 - Model routing, configurable request policies, cross-wire overload fallback

Status: Provisional
Activation: refine against accepted earlier goals first.
Prerequisite: 0010a, 0010b and 0012 accepted
Design: [canonical-ir sections 4-5](../docs/design/canonical-ir.md) (configurable Responses ops, retries vs overload fallback); D5 in [design.md](../docs/design.md)
Parity rows: `modelRewrites`, Claude family fallback (`modelFallback`, `MODEL_FALLBACK_CLAUDE_*`; unified across paths, D5),
small-model compact routing, `modelReasoningEfforts`, `acceptToolReference` (`chatCompletionsUseMaxCompletionTokens` is a
deleted shim, decision 16; handled in 0005), configurable Responses policies (compaction slicing, context management, configured
parameter filters), overload model fallback across wires.
Reference: ghc-proxy `src/transform/*`, `src/lib/model-resolver.ts`, `src/pipeline/{runner,fallback-eligibility}.ts`,
`docs/design/model-routing.md`, `docs/research/environment-variables.md`.

## Intended advance

Every ghc-proxy routing and request-shaping knob works from the same keys and env vars. Each is
applied in one place: before wire selection (policies) or in the wire patch lists (quirks), and
visible in the model trace. Overload fallback can move a request to a fallback model served on a
different wire, which needs all three wires from 0010a/0010b and the runner loop from 0012.

## Provisional contract

1. **Observable pass condition.**
   - A table-driven test per key reproduces ghc-proxy's documented behavior. It includes env >
     file > default for `MODEL_FALLBACK_*`, the compact-request safety checks, and ghc-proxy's
     shaping order (compaction -> phase -> context management -> parameter filters -> output
     floor). Compaction slicing uses `responses_before_latest_compaction`, with the index computed
     after marker removal.
   - Family fallback turns the 0006 Messages-scoped family step on for Chat and Responses paths
     (D5); the table and the Messages tests already exist, and a test per path records the delta.
   - Cross-wire overload fallback:
     - a native-Messages request whose source model hits a terminal 529 is re-resolved,
       re-selected onto the fallback model's wire (Responses or Chat), re-encoded from the
       pristine request and dispatched once with no new retry allowance;
     - the served model is disclosed;
     - the runner-owned lease stays valid through the hop and is disposed once at the end of the
       exchange (asserted).
   - The model trace lists each transform.
2. **Judging artifact.** `build.fsx gate`.
3. **Failure control.** Any other divergence from ghc-proxy's per-path behavior needs an entry in
   the parity-matrix delta list.
4. **Out of scope.** Multi-account (0013a, 0013b).
5. **Evidence plan.** A key -> test table; the fallback scenario transcript.
6. **Mergeable alone.** Yes.
