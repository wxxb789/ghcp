# 0008 - Responses passthrough: request shaping, stream identity, resources, built-in tools

Status: Provisional
Activation: refine against accepted earlier goals first.
Prerequisite: 0005 accepted (independent of 0006/0007)
Design: [canonical-ir section 5](../docs/design/canonical-ir.md) (`CopilotResponsesWire` list), [parity-matrix](../docs/design/parity-matrix.md)
Parity rows: `POST /responses` root+v1, `input_tokens`, resource GET/DELETE forwarding, Responses request shaping
(`store=false`, `item_reference`/orphan-output stripping, remote image reject), stream identity stabilization,
built-in tools (`web_search*`, `x_search`: the `ghc-search` surface), unknown-model 400.
Reference: ghc-proxy `src/routes/responses/{route,handler,strategy,resource-*}.ts`, `docs/responses-stream-compatibility.md`,
`docs/responses-upstream-notes.md`.

## Intended advance

Codex-style and `ghc-search` clients work through ghcp's `/v1/responses` on Responses-capable
models, via the passthrough-patched tier.

## Provisional contract

1. **Observable pass condition.**
   - Request fixtures cover: `store` forced `false`; `item_reference` and orphan
     `function_call_output` removed; remote image URL rejected with ghc-proxy's 400; unknown model
     `400 invalid_request_error`, `param: "model"`.
   - Stream fixtures with drifting upstream `response.id`/`item_id` come out stable.
   - Resource routes and `input_tokens` are forwarded with status pass-through.
   - A `ghc-search`-shaped request (web and x engines) passes built-in tools through untouched, and
     `web_search_call`, `custom_tool_call` and `url_citation` reach the client.
   - S7 runs as `passthrough-patched`.
2. **Judging artifact.** `build.fsx gate`; fixtures.
3. **Failure control.** Shaping that is not patch-expressible is a design change, not a special case.
4. **Out of scope.** Translation to or from Responses (0009-0010); request policies (0011); emulator
   (0015).
5. **Evidence plan.** A rule -> fixture table.
6. **Mergeable alone.** Yes.
