# 0005 - Chat Completions parity: Copilot chat shaping through patch operations

Status: Provisional
Activation: refine against accepted earlier goals first.
Prerequisite: 0004 accepted
Design: [canonical-ir section 5](../docs/design/canonical-ir.md) (patch vocabulary, `CopilotChatWire` list), [parity-matrix](../docs/design/parity-matrix.md) (chat rows, status table, deltas `chat-token-field`, `legacy-upgrade`), [design.md](../docs/design.md) decisions 15, 16
Parity rows: chat request shaping, chat request defaults, chat response shaping, exact model lookup + dash/dot,
unknown-model forwarding, image-only reject, Copilot header profile + `X-Initiator` + subagent markers (chat),
legacy inbound fields (Chat).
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
   - One fixture per numbered op in the `CopilotChatWire` list (canonical-ir.md section 5), each
     citing the ghc-proxy lines it reproduces. Together they cover:
     - top-level, message and tool-call key allowlists;
     - null-valued optional keys removed while `temperature: null`/`top_p: null` are kept;
     - an assistant `tool_calls: []` removed;
     - content parts with extra keys projected to `type`/`text`/`image_url{url, detail}`;
     - content normalization (`""`/`[]` -> `null`, single text part -> string);
     - `stop` string -> array;
     - tool and `tool_choice` normalization;
     - `thinking_budget` -> `reasoning_effort` (Claude keeps `thinking_budget`);
     - `stream_options` only when streaming;
     - cache-checkpoint placement;
     - output-token defaulting, emitted as `max_completion_tokens`;
     - legacy upgrades (decision 15): `max_tokens` -> `max_completion_tokens` (and both present:
       `max_completion_tokens` wins), `functions`/`function_call` -> `tools`/`tool_choice`,
       assistant `function_call` + `role: "function"` -> `tool_calls` + `role: "tool"`,
       `prompt_cache_retention` dropped and counted; none is rejected. Each is built only from the
       named legacy producers and `RemoveAtPath ... when current_spelling_present`, and a
       fixture shows `chat_tool_normalize` applied to the `tools` that
       `chat_legacy_functions_to_tools` wrote (ops on producer output, canonical-ir.md section 5);
     - marker stripping, including a message emptied by it (removed unless it has `tool_calls`);
     - response/chunk projection with the `developer` role removed.
   - `deprecated-field-guard` exists with the Chat list in `.harness/deprecated-fields.json`, runs
     in both modes (fixtures, and mock captures after `test`/`smoke`), and its `self-test` `fail`
     fixture (a captured Chat request carrying `max_tokens`) is rejected.
   - No `gpt-5*`-specific rule or config key exists (decision 16); `chatCompletionsUseMaxCompletionTokens`
     in `config.json` loads with one warning and no effect.
   - Before activation, a dated probe fixes the `X-GitHub-Api-Version` value (canonical-ir.md
     section 4 version table: newest accepted, else `2025-04-01`) and records it there.
   - HostTests cover:
     - `X-Initiator` from `X-Interaction-Type` and from turns;
     - a plain first-turn Chat request (no interaction headers) carries
       `X-Interaction-Type: conversation-user` and a UUID `X-Interaction-Id`; a client
       `X-Interaction-Id` is forwarded unchanged;
     - a subagent marker in a first user turn yields `X-Initiator: agent`,
       `X-Interaction-Type: conversation-subagent`, and `X-Agent-Task-Id`/`X-Client-Session-Id`
       from the marker; the same with `X-Interaction-Type: conversation-user` sent;
     - `copilot-vision-request` on image input;
     - image-only 400;
     - an unknown model forwarded unchanged;
     - error statuses per the parity table.
   - `PassthroughDecision` is asserted directly: it is a pure function, so the tests call it with
     facts and a `ModelProfile` and check `passthrough-patched` for every chat case. No
     `RequestActivity` is needed.
   - `bench micro` (BenchmarkDotNet `[MemoryDiagnoser]`) on `JsonStreamRewriter` +
     `CopilotChatWire` for the S1 request and the S2 chunk projection reports <= 4 KB allocated per
     request and per chunk.
2. **Judging artifact.** `build.fsx gate`; fixture tree; `bench micro` output.
3. **Failure control.** A shaping rule that the vocabulary cannot express is a design change
   (canonical-ir.md) in the same PR, never an ad-hoc code path.
4. **Out of scope.** Model rewrite/fallback policies (0011); queue (0012).
5. **Evidence plan.** A ghc-proxy rule -> fixture -> test table.
6. **Mergeable alone.** Yes.
