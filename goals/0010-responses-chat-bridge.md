# 0010 - Responses <-> Chat bridge and the full 3 x 3 combination table

Status: Provisional
Activation: refine against accepted earlier goals first.
Prerequisite: 0009 accepted
Design: [canonical-ir sections 2, 4](../docs/design/canonical-ir.md); D6 in [design.md](../docs/design.md)
Parity rows: Responses -> Chat create bridge (`responsesChatCompletionsFallback`, `store=false` rule),
Chat client -> Responses-only / Messages-only models (delta D6, on by default).
Reference: ghc-proxy `src/translator/responses/{chat-to-responses*,responses-to-chat*}.ts`, `src/routes/responses/handler.ts`.

## Intended advance

All nine client x wire combinations are either served or rejected with a fidelity reason, and the
two ghc-proxy gaps are closed: Chat clients can reach Responses-only models, and Responses clients
can reach Messages-only models.

## Provisional contract

1. **Observable pass condition.**
   - A 3 x 3 table test asserts, per cell, served (with path label) or rejected (with code), for
     both a minimal and a tool-calling request.
   - The bridge rejects `store` != `false` without the emulator, with ghc-proxy's 400 and code
     `unsupported_responses_state`.
   - Bridge streaming fixtures match ghc-proxy's Responses event contract for Chat-only models.
   - `max_output_tokens` reaches Chat as `max_completion_tokens` for every model (ghc-proxy's
     `applyChatCompletionsTokenParam` model list is a deleted shim, decision 16), and
     `deprecated-field-guard` passes on every bridge fixture and capture.
   - The new combinations are on by default, and a config switch disables them (tested).
2. **Judging artifact.** `build.fsx gate`.
3. **Failure control.** No new combination may weaken an existing ghc-proxy path's fixtures.
4. **Out of scope.** Emulator state (0015).
5. **Evidence plan.** The rendered 3 x 3 table in the PR.
6. **Mergeable alone.** Yes.
