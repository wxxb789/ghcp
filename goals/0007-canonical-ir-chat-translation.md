# 0007 - Canonical IR: Messages <-> Chat translation, wire selection, ignored-field corpus

Status: Provisional
Activation: refine against accepted earlier goals first.
Prerequisite: 0006 accepted
Design: [canonical-ir](../docs/design/canonical-ir.md) (all sections, especially 4 and 7)
Parity rows: Messages -> Chat translation (+ stream), path selection (native > chat, unknown model -> chat), usage mapping.
Reference: ghc-proxy `src/translator/anthropic/*`, `src/adapters/*`, `src/core/*`, `src/routes/messages/strategy-registry.ts`,
`docs/anthropic-translation-matrix.md`, `docs/design/streaming.md`.

## Intended advance

The canonical IR carries real traffic. Messages clients reach chat-only and unknown models through
`AnthropicMessagesProtocol` -> IR -> `CopilotChatWire`, including streaming. `WireSelector`
implements fidelity rules 1-6, with the `SemanticFieldList` and ignored-field corpus seeded. This
goal proves M + N.

## Provisional contract

1. **Observable pass condition.**
   - Every row of ghc-proxy's Anthropic translation matrix has a fixture with the same
     Exact/Lossy/Unsupported outcome (Lossy increments its effect counter; Unsupported returns 400
     before dispatch).
   - Streaming fixtures cover text, tool-argument fragments, thinking, usage-only trailing chunks,
     and a mid-stream upstream failure (Anthropic `error` event).
   - Selector tests: native preferred; chat for chat-only, unknown and unadvertised models;
     strict structured output rejected when only chat exists.
   - Corpus test: >= 50 captured real client requests (Claude Code, Cursor, Codex, `ghc-search`;
     tokens and text scrubbed) produce 0 unexpected 400s, and every dropped field shows up as
     `lossy_field_ignored:<path>`.
   - Round-trip properties pass for the Chat and Messages adapters under JIT and `test --aot`.
2. **Judging artifact.** `build.fsx gate`; fixture and corpus trees; micro-benchmark numbers for
   S3 decode/encode (recorded, no threshold).
3. **Failure control.** If the IR outline cannot express a matrix row without loss that ghc-proxy
   avoids, change canonical-ir.md in the same PR and say why.
4. **Out of scope.** Responses wire (0008-0010); routing policies (0011).
5. **Evidence plan.** A matrix row -> fixture table; corpus summary; adapter count check (one
   inbound per protocol and one outbound per wire implemented so far).
6. **Mergeable alone.** Yes.

## Refine before activation

- Source of the real-client corpus (owner-provided captures vs synthetic from client docs).
