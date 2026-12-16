# 0008 - Responses passthrough: unconditional shaping, stream identity, terminal observation, resources, built-in tools

Status: Provisional
Activation: refine against accepted earlier goals first.
Prerequisite: 0005 accepted (independent of 0006/0007)
Design: [canonical-ir section 5](../docs/design/canonical-ir.md) (`CopilotResponsesWire` unconditional list, frame observers), [parity-matrix](../docs/design/parity-matrix.md)
Parity rows: `POST /responses` root+v1; `input_tokens` (with `store:false`); resource GET/DELETE forwarding; unconditional
Responses shaping; Responses terminal observation; stream identity stabilization; built-in tools (`web_search*`,
`x_search`: the `ghc-search` surface); unknown-model 400; `useFunctionApplyPatch` shim; Copilot header profile and
subagent markers (responses); legacy inbound fields (Responses).
Reference: ghc-proxy `src/routes/responses/{route,handler,strategy,resource-dispatcher}.ts`, `src/translator/responses/function-schema.ts`,
`src/transform/{responses-upstream,responses-input,parameter-filter}.ts`, `docs/responses-stream-compatibility.md`, `docs/responses-upstream-notes.md`.

## Intended advance

Codex-style and `ghc-search` clients work through ghcp's `/v1/responses` against real Copilot on
Responses-capable models, via the passthrough-patched tier. Every unconditional ghc-proxy sanitizer
is in place, so this goal does not depend on the configurable policies in 0011.

## Provisional contract

1. **Observable pass condition.**
   - One CodecTests fixture per numbered unconditional op in the `CopilotResponsesWire` list:
     - `responses_tool_normalize`: all 13 annotations removed at any depth; `strict: null`
       omitted; `true`/`false` kept; `apply_patch` shim when enabled;
     - `store=false`;
     - `item_reference`/orphan `function_call_output` stripping;
     - remote image URL -> ghc-proxy's 400;
     - `phase` strip;
     - default reasoning-model `temperature`/`top_p` filter, with no model exemption (the
       `*-codex` `top_p` exemption is a deleted GPT-5 shim, decision 16);
     - `max_output_tokens` floor 16;
     - `stream: null` removed;
     - effort clamp;
     - marker stripping on `instructions` and `input`, with an emptied input item removed (also on
       `input_tokens`);
     - legacy upgrade first (decision 15): `reasoning.generate_summary` -> `reasoning.summary`
       (unconfirmed: cite a dated deprecation line, or take the owner decision recorded in
       canonical-ir.md section 4), `prompt_cache_retention` dropped and counted, `prompt` and MCP
       `connector_id` rejected 400 with `param` by this goal's local pre-dispatch check (it does
       not depend on 0007's `SemanticFieldList`).
   - `.harness/deprecated-fields.json` gains the Responses list (checked against the current OpenAI
     reference), and `deprecated-field-guard` passes on every Responses fixture and capture.
   - HostTests for headers:
     - `X-Initiator` from the last `input` item (no role or `assistant` -> `agent`, else `user`);
     - `X-Interaction-Type` overriding that inference;
     - a subagent marker yielding `agent` + `conversation-subagent` + marker-derived ids;
     - `copilot-vision-request` when `input` has an image.
   - Unknown model returns `400 invalid_request_error`, `param: "model"`.
   - Stream fixtures with drifting upstream `response.id`/`item_id` come out stable.
   - `ResponsesTerminalObserver`:
     - a 200 stream ending in `response.failed` yields outcome `response_failed`;
     - a 200 stream ending without a terminal event yields `response_stream_eof`;
     - a client abort yields neither;
     - a non-stream JSON body with `status:"failed"` yields `response_failed`.
     These are asserted on the outcome object the passthrough returns. `RequestActivity` wiring is
     0016.
   - Resource routes are forwarded with status pass-through; `input_tokens` is forwarded with
     `store: false` injected (mock request log asserts it).
   - A `ghc-search`-shaped request (web and x engines) passes built-in tools through untouched, and
     `web_search_call`, `custom_tool_call` and `url_citation` reach the client.
   - S7 requests get a `PassthroughDecision` of `passthrough-patched` (asserted directly).
2. **Judging artifact.** `build.fsx gate`; fixtures.
3. **Failure control.** Shaping that is not patch-expressible is a design change, not a special case.
4. **Out of scope.** Translation to or from Responses (0009-0010); configurable policies
   (compaction, context management, configured filters: 0011); emulator (0015).
5. **Evidence plan.** A ghc-proxy rule -> fixture table.
6. **Mergeable alone.** Yes.
