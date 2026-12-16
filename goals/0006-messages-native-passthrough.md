# 0006 - Claude Code on Claude models: native Messages and error dialects

Status: Provisional
Activation: refine against accepted earlier goals first.
Prerequisite: 0005 accepted
Design: [canonical-ir sections 3-5](../docs/design/canonical-ir.md) (`CopilotMessagesWire` list, `ModelProfile`, ProxyError table), [parity-matrix](../docs/design/parity-matrix.md) (status table)
Parity rows: `POST /v1/messages` (native), native Messages shaping, error dialects, unknown-path 404 `not_found_error`,
header profile + markers (messages).
Reference: ghc-proxy `src/routes/messages/{handler,strategy-registry,strategies/native-messages}.ts`,
`src/transform/{sanitize,beta-headers}.ts`, `src/core/capi/subagent-marker.ts`, `src/clients/copilot-client.ts#createMessages`,
`src/state/model-cache.ts` (quirk sets), `src/lib/{error,error-dialect}.ts`,
`docs/messages-routing-and-translation.md` (Native Messages Path), `docs/design/error-handling.md`.

## Intended advance

Claude Code works through ghcp on every model whose `ModelProfile` allows native `/v1/messages`. All
native shaping is expressed as `CopilotMessagesWire` patch ops, and every route answers errors in its
own dialect. `count_tokens` moves to 0007, where it counts over the IR instead of a throwaway path.

## Provisional contract

1. **Observable pass condition.**
   - CodecTests (JIT and AOT) have one fixture per numbered op in the `CopilotMessagesWire` list,
     each citing the ghc-proxy lines it reproduces. The fixtures include:
     - `output_config` removed for `claude-sonnet-4.5`/`claude-haiku-4.5`;
     - `output_config.format.name` dropped;
     - adaptive-thinking conversion with the computed effort;
     - `cache_control` normalized on `system[*]`, `messages[*]`, `messages[*].content[*]` and
       `tools[*]`, but left unchanged inside `tool_result.content`;
     - a marker-emptied block and message removed;
     - legacy `output_format` upgraded to `output_config.format` (decision 15).
   - `.harness/deprecated-fields.json` gains the Messages list (after checking it against the
     current Anthropic reference), and `deprecated-field-guard` passes on every Messages fixture
     and capture.
   - Before activation, a dated probe against Copilot `/v1/messages` decides `anthropic-version`
     (candidate `2026-10-21`, fallback: no header) and records it in the canonical-ir.md version
     table. The candidate is adopted only if all three migration-2026-10-21 request-side changes
     are handled and probed (canonical-ir.md section 4): sampling params dropped and counted,
     user-turn text `citations` dropped and counted, and an assistant-turn `document` sent with the
     fallback version. Each has a fixture, and the `anthropic-version` delta row then applies.
   - A fixture shows ops 2-3 (effort, `format.name` strip) applied to the `output_config` written
     by op 0 (ops on producer output).
   - HostTests:
     - `X-Initiator: agent` is sent on every native request, including a first user-only turn;
     - native eligibility follows `ModelProfile`: a model lacking `structured_outputs`, in the
       blocking quirk set (`claude-opus-4.7`, `claude-sonnet-4.6`), or in
       `MODELS_REJECTING_OUTPUT_CONFIG` (`claude-sonnet-4.5`, `claude-haiku-4.5`) is not native for
       structured output (400 until 0009), so the schema is never silently removed;
     - a legacy `output_format` (with `name`) on `claude-sonnet-4.5` is not native either, and on
       an eligible model it reaches upstream as `output_config.format` without `name` (the upgrade
       runs before selection);
     - a client `anthropic-version` header is not forwarded;
     - a subagent marker sets `X-Interaction-Type`/`X-Agent-Task-Id`/`X-Client-Session-Id` as in
       0005;
     - S3/S4 requests get a `PassthroughDecision` of `passthrough-patched` (asserted directly).
   - Error-dialect tests cover every row of the canonical-ir.md ProxyError table, on a Messages
     route and on an OpenAI route. They include `translation_error` with `code`, 421 and 403 as
     `invalid_request_error`, and an upstream 401 passed through with fallback type
     `upstream_error`.
   - An unknown path returns `404 not_found_error` with ghc-proxy's message.
   - Models without native Messages get a 400 "not yet supported" until 0007 (removed there).
2. **Judging artifact.** `build.fsx gate`; fixture trees.
3. **Failure control.** A shaping rule the vocabulary cannot express is a design change in the same
   PR.
4. **Out of scope.** `count_tokens` (0007); translation to Chat/Responses; routing policies; queue.
5. **Evidence plan.** A ghc-proxy rule -> fixture table; error-dialect matrix.
6. **Mergeable alone.** Yes.

## Refine before activation

- Re-read the native sanitizer list and quirk sets at the reference commit; they move with upstream
  probes.
- If Copilot and M365 end up on different `anthropic-version` values, make the target addressable
  in fixture mode of `deprecated-field-guard` (for example `<case>.out.messages.<target>.json`, or
  the captured `anthropic-version` header in captures mode) before adding target-only entries.
