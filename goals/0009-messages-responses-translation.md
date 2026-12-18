# 0009 - Messages <-> Responses through the IR: carriers, structured output, stream guards

Status: Provisional
Activation: refine against accepted earlier goals first.
Prerequisite: 0007a and 0008 accepted
Design: [canonical-ir sections 3-6](../docs/design/canonical-ir.md)
Parity rows: Messages -> Responses translation (+ stream, reasoning/compaction carriers), structured-output routing,
tool-argument whitespace guard, usage mapping (Responses).
Reference: ghc-proxy `src/translator/responses/{anthropic-to-responses,responses-to-anthropic,responses-stream-translator,signature-codec,function-call-stream-guard}.ts`,
`docs/messages-routing-and-translation.md` (Responses Translation Path).

## Intended advance

Messages clients reach Responses-only models, and structured output carrying `strict` or
`description` routes to Responses. Reasoning and compaction state round-trips through
`OpaqueCarrier`. The outbound Responses wire adapter and SSE decoder complete N = 3.

## Provisional contract

1. **Observable pass condition.**
   - Every mapping in the reference doc's tables (exact, policy, unsupported) has a fixture with
     the same outcome.
   - A carrier round trip (Responses reasoning -> Anthropic signature -> Responses item)
     reproduces the item id and encrypted content byte-equal.
   - Whitespace-guard fixtures trip at the documented thresholds (structural run > 20, in-string
     run > 256) and emit an Anthropic `error` event.
   - S6 runs as `translated`.
   - Adapter count assertion: exactly 3 inbound and 3 outbound generative adapters exist.
2. **Judging artifact.** `build.fsx gate` (JIT and AOT codec runs).
3. **Failure control.** Same as 0007.
4. **Out of scope.** Responses <-> Chat (0010).
5. **Evidence plan.** A mapping -> fixture table; carrier evidence.
6. **Mergeable alone.** Yes.
