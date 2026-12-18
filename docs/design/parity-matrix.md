# Parity matrix

Reference: ghc-proxy 0.12.5 (github.com/wxxb789/ghc-proxy; read-only). Paths are relative to that repo.
Priority: **P0** required for drop-in parity, **P1** expected before 1.0, **P2** backlog (no goal),
**Drop** not carried over (reason given). Slices: [slice-map.md](slice-map.md). "root+v1" = served at
`/x` and `/v1/x` from one registration. Goal numbers refer to [design.md](../design.md#goal-series).

## HTTP routes

| Surface | ghc-proxy source | ghcp slice | Pri | Goal |
|---|---|---|---|---|
| `GET /` liveness text | `src/server.ts` | `Health` | P0 | 0004 |
| `GET /health` (`status`, `copilotToken`, `modelsLoaded`, `version`) | `src/server.ts` | `Health` | P0 | 0004 |
| `POST /chat/completions` root+v1, JSON + SSE | `src/routes/chat-completions/*` | `ChatCompletions` | P0 | 0001 (pre-parity forwarding), 0005 (parity) |
| `POST /v1/messages` (v1 only), JSON + SSE | `src/routes/messages/*` | `Messages` | P0 | 0006 (native), 0007 (-> chat), 0009 (-> responses) |
| `POST /v1/messages/count_tokens` (Anthropic payload -> Chat-shaped token formula; counted over `ConversationRequest`) | `src/routes/messages/count-tokens-handler.ts`, `src/lib/tokenizer.ts` | `MessagesCountTokens` | P0 | 0007 |
| `POST /responses` root+v1, JSON + SSE | `src/routes/responses/{route,handler,strategy}.ts` | `Responses` | P0 | 0008 |
| `POST /responses/input_tokens` root+v1 (forwarded with `store: false` injected) | `src/routes/responses/{route,resource-dispatcher}.ts` | `ResponsesResources` | P0 | 0008 |
| `GET /responses/:id`, `GET /responses/:id/input_items`, `DELETE /responses/:id` root+v1 (forwarded) | `src/routes/responses/resource-*.ts` | `ResponsesResources` | P0 | 0008 |
| Same resource routes + local `input_tokens` from emulator state | `src/routes/responses/emulator.ts`, `src/state/responses-emulator-state.ts` | `ResponsesEmulator` | P1 | 0015 |
| `POST /embeddings` root+v1 (string input -> array) | `src/routes/embeddings/*` | `Embeddings` | P0 | 0014 |
| `POST /images/generations` root+v1, JSON or SSE out | `src/routes/images/*` | `ImagesGenerations` | P1 | 0014 |
| `POST /images/edits` root+v1, JSON refs or multipart in, JSON or SSE out | `src/routes/images/*`, `src/ingest/validation/images.ts` | `ImagesEdits` | P1 | 0014 |
| `POST /decisions` root+v1 (native or via System One) | `src/routes/decisions/*`, `src/translator/decisions/*` | `Decisions` | P1 | 0014 |
| `POST /systemone` root+v1 | `src/routes/systemone/*` | `SystemOne` | P1 | 0014 |
| `GET /models` root+v1: each entry has OpenAI (`object:"model"`, `created:0`, `owned_by`) and Anthropic (`type:"model"`, `created_at` epoch ISO, `display_name`) fields; top level `object:"list"`, `data`, `has_more:false`; catalog lazy-loaded on cache miss | `src/routes/models/handler.ts` | `ModelsList` | P0 | 0004 |
| `GET /token` (loopback peer only) | `src/routes/token/*` | `TokenStatus` | P1 | 0004 |
| `GET /usage` (loopback peer only) | `src/routes/usage/*` | `UsageStatus` | P1 | 0004 |
| `GET /dashboard`, fixed paths `/dashboard/assets/{app.js,app.css}`, `/dashboard/theme-init.js`; base headers (`no-store` etc.) on every response, CSP on HTML (security.md) | `src/routes/dashboard/{route,embedded-ui}.ts` | `DashboardShell` | P0 | 0017 |
| `GET /dashboard/api/{overview,requests,models?target=,behavior}` | `src/routes/dashboard/handler.ts` | `DashboardOverview` ... `DashboardBehavior` | P0/P1 | 0016 |
| `POST /dashboard/api/refresh` (metadata refresh) | `src/routes/dashboard/metadata-refresh.ts` | `DashboardModels` | P1 | 0016 |
| `GET/POST /dashboard/api/accounts`, `POST .../accounts/bootstrap`, `GET .../account-auth/:id`, `POST .../accounts/default`, `DELETE .../accounts/:name` | `src/routes/dashboard/route.ts`, `src/accounts/*` | `DashboardAccounts` | P1 | 0016 (API on the 0013 registry) |
| `GET /dashboard/api/m365`, `POST .../m365/{probe,sign-in,register,account,hostname,endpoint}` | `src/routes/dashboard/m365.ts` | `DashboardM365` | P1 | 0019b |
| Unknown path -> `404 not_found_error` ("Unknown endpoint. Check the request path.") in the route's dialect | `src/server.ts` (`localErrorType`, `NOT_FOUND_MESSAGE`) | `Hosting` | P0 | 0006 |
| Unknown hostname with routing -> `421` `invalid_request_error` in the route's dialect, before any route | `src/server.ts` (`accountRoutingWrapper`) | `AccountRouting` | P1 | 0013 |

## Status-code parity (binding)

| Situation | ghc-proxy behavior | ghcp |
|---|---|---|
| Unknown model on Chat Completions | forwarded upstream unchanged (`src/transform/model-rewrite.ts` "4. Pass-through"); upstream answers | same |
| Unknown model on Messages | resolves to the chat path (`resolveMessagesStrategyName` -> `chat-completions`), forwarded | same (legacy default wire, canonical-ir.md section 4) |
| Unknown model on Responses, `count_tokens`, images, decisions | `400 invalid_request_error`, `param: "model"`, "The selected model could not be resolved." (`src/lib/error.ts#resolveModelOrThrow`) | same |
| Model without `supported_endpoints` | treated as not advertising any endpoint; chat still forwarded, Messages falls to chat | same |
| Image-only model on chat or messages | `400 invalid_request_error` (`chat-completions/handler.ts`; messages `'unavailable'`) | same |
| Upstream connection failure after queue retries | `500`, `type: "error"` (`claimedErrorStatus ?? 500`) | same |
| Upstream timeout | `504 timeout_error` | same |
| Translation failure | `400`/`502`, `type: "translation_error"`, `code: <kind>` (`src/lib/error.ts`) | same |
| Upstream HTTP error | status and body passed through, error `type` normalized (`upstreamErrorType`) | same |
| Upstream 200 body the proxy cannot index (e.g. a catalog whose `data` is not an array or has an entry without a string `id`) | the `TypeError` maps to `500`, `type: "error"` (`server.ts#toErrorResponse`); at startup the process exits 1 | same status and type; the message names the reason |
| Queue full | `503 overloaded_error` | same |

0001 note (deferred, not a delta): the forward-raw path has no terminal error mapping yet, so a
`ConnectTimeout` on the Copilot client surfaces as an empty `500` instead of the `504 timeout_error`
above. Goal 0006 (`Kernel/ProxyErrors` terminal mapping) implements the row; until then no timeout
scenario is benchmarked or compared.

0001 error-type note (resolved for chat in 0005): `ChatCompletionsErrorEncoder` now follows
ghc-proxy's `localErrorType` (`src/server.ts`): 404 -> `not_found_error`, other local 4xx ->
`invalid_request_error`, else `error`; `ProxyError` carries `param`, `code` and `details`.
`ChatCompletionsHandlerTests` pins the 413 response as `invalid_request_error`. Goal 0006
generalizes the terminal mapping and error dialects for every protocol.

## Protocol behavior

| Surface | ghc-proxy source | ghcp slice | Pri | Goal |
|---|---|---|---|---|
| **Chat request shaping**: rebuild through `OpenAIChatAdapter` + `buildCapiExecutionPlan`, specified op by op in canonical-ir.md section 5 (`CopilotChatWire`): top-level/message/tool-call key allowlists, content normalization (`""`/`[]` -> `null`, single text part -> string), `stop` -> array, tool and `tool_choice` normalization, `thinking_budget` -> `reasoning_effort` (Claude profile keeps `thinking_budget`), `stream_options.include_usage` only when `stream`, null-valued optional keys dropped (`temperature`/`top_p` keep `null`), empty `tool_calls` dropped, content parts projected to `type`/`text`/`image_url{url, detail}`, cache checkpoints, `X-Initiator` (subagent marker > `X-Interaction-Type` > turns), `copilot-vision-request` | `src/adapters/openai-chat-adapter.ts`, `src/core/capi/{plan-builder,request-context,profile}.ts` | `CopilotChatWire` (request patch ops) | P0 | 0005 |
| **Chat request defaults**: output-token limit defaulted from catalog `max_output_tokens`; always sent as `max_completion_tokens` (decision 15; ghc-proxy sends `max_tokens`: delta); image-only reject | `src/routes/chat-completions/handler.ts` | `CopilotChatWire` + `ChatCompletions` | P0 | 0005 |
| **Chat ingest validation and Content-Type** (ghcp slice `OpenAiChatProtocol`): zod schema rule by rule (`Invalid request payload`, `param: "openai.chat"`, ordered zod details with dedup and 200-entry truncation, `top_k` rejected, undeclared `tool_choice`, legacy `role:"function"` accepted and orphan rejected with the custom message under decision 7), malformed/duplicate/invalid-UTF-8 exact `Bad Request` body, media type `application/json` matched case-insensitively with parameters ignored | `src/ingest/validation/openai-chat.ts`, `src/ingest/validation/shared.ts`, Elysia `compose.mjs:436-444` | `OpenAiChatProtocol` | P0 | 0005 |
| **Chat response shaping**: every response/chunk rebuilt to an allowlist (`id, object, created, model, system_fingerprint, usage, choices[index, finish_reason, logprobs, message/delta{role (not developer), content, reasoning_text, tool_calls}]`); request stream mode selects SSE, Elysia framing, multi-`data:` joining, unprojectable frames end silently; non-stream without `choices` is `500` (delta `chat-response-no-choices`) | `src/adapters/openai-chat-adapter.ts#sanitizeResponse/sanitizeChunk`, `src/lib/execution-strategy.ts`, `src/lib/sse-adapter.ts` | `CopilotChatWire` (`CopilotChatFrameProjection`, `CopilotChatResponseShaper`) | P0 | 0005 |
| Error dialects (OpenAI envelope vs Anthropic `type:error`) | `src/server.ts#toErrorResponse`, `src/lib/error.ts` | `Kernel/ProxyErrors` + per-protocol error encoders | P0 | 0006 |
| Native Messages shaping (canonical-ir.md section 5 `CopilotMessagesWire`): thinking-block filter, enabled->adaptive thinking (+ computed effort), `output_config` (removed for the rejecting quirk set, effort normalized, `format.name` dropped), exclusive temperature/top_p, max_tokens clamp, `citations` strip, mixed `search_result` flatten, cache_control normalization, beta-header strip, `X-Initiator: agent` always; native eligibility for structured output gated by `structured_outputs`, the blocking quirk set and `MODELS_REJECTING_OUTPUT_CONFIG` (`supportsOutputConfig`) | `src/transform/{sanitize,beta-headers}.ts`, `src/routes/messages/strategies/native-messages.ts` | `CopilotMessagesWire` (patch ops) | P0 | 0006 |
| Copilot header profile (`X-Initiator` with marker > header > per-wire inference; Chat always sends `X-Interaction-Type` (defaulted from the initiator) and `X-Interaction-Id` (header or new UUID), interaction/session/agent-task ids from header or marker, `x-session-id` alias, vision flag) and subagent-marker stripping (string rewrite, then removal of emptied messages/parts/blocks/input items and empty `system`) | `src/core/capi/*`, `src/clients/api-config.ts`, `src/transform/context-management.ts#hasAgentInitiator` | `CopilotRequestHeaders`, `InitiatorResolution` | P0 | 0005 (chat), 0006 (messages), 0008 (responses, incl. `input_tokens`) |
| Legacy inbound fields upgraded to current names, never sent upstream (decision 15; list in canonical-ir.md section 4): Chat `max_tokens`, `functions`/`function_call`, function messages, `prompt_cache_retention`; Responses `reasoning.generate_summary`, `prompt_cache_retention`, `prompt`; Messages `output_format` (and sampling params on a `2026-10-21` target); per-wire/target protocol version (`anthropic-version`, `X-GitHub-Api-Version`) | `src/ingest/validation/*` (`.loose()` forward or drop) | inbound decoders + wire op 0 "legacy upgrade" | P0 | 0005, 0006, 0008, 0019b (M365 version) |
| **Chat legacy inbound fields (implemented in 0005)**: `max_tokens` -> `max_completion_tokens`, `prompt_cache_retention` drop+count, `functions` -> `tools`, `function_call` -> `tool_choice`, assistant `function_call` + following `role:"function"` messages -> `tool_calls` / `tool` with `call_fn_<turn>` ids (LIFO pairing); current spelling wins when non-null; an orphan `function` message is `400 invalid_request_error`, `param:"openai.chat"`, custom message `function messages require a preceding assistant function_call` at `["messages", i]` (decision 7); effects `deprecated_field_upgraded:<field>` | `src/core/capi/subagent-marker.ts`, `src/core/capi/plan-builder.ts`, `src/adapters/openai-chat-adapter.ts`, `src/routes/chat-completions/handler.ts` | `OpenAiChatProtocol` + `CopilotChatWire` op 0 | P0 | 0005 |
| Messages -> Chat translation (+ stream transducer, tool-arg buffering) | `src/translator/anthropic/*`, `src/adapters/*`, `src/core/*` | `AnthropicMessagesProtocol` + `CopilotChatWire` via IR | P0 | 0007 |
| Messages -> Responses translation (+ stream, reasoning/compaction carriers) | `src/translator/responses/{anthropic-to-responses,responses-to-anthropic,responses-stream-translator,signature-codec}.ts` | `AnthropicMessagesProtocol` + `CopilotResponsesWire` via IR | P0 | 0009 |
| Tool-argument whitespace runaway guard on translated streams | `src/translator/responses/function-call-stream-guard.ts` | `Kernel/Conversation` stream guard used by wire decoders | P0 | 0009 |
| Per-model, payload-aware path selection (native > responses > chat; structured-output rule; unknown model -> chat) | `src/routes/messages/strategy-registry.ts`, `docs/design/model-routing.md` | `WireSelection` | P0 | 0007, 0009 |
| Responses -> Chat create bridge (`responsesChatCompletionsFallback`; requires `store=false` unless emulator) | `src/translator/responses/{chat-to-responses*,responses-to-chat*}.ts`, `src/routes/responses/handler.ts` | `OpenAiResponsesProtocol` + `CopilotChatWire` via IR | P1 | 0010 |
| Chat client -> Responses-only / Messages-only models | not in ghc-proxy | `WireSelection` | P1 (delta D6, on by default) | 0010 |
| **Responses request shaping, unconditional**: function-tool schema normalization (13 annotations, `strict: null` omitted), `apply_patch` shim when enabled, `store` forced `false`, `item_reference`/orphan `function_call_output` stripped, remote image URLs rejected, `phase` strip, default reasoning-model `temperature`/`top_p` filter, `max_output_tokens >= 16`, `stream: null` removed, effort clamp | `src/routes/responses/handler.ts`, `src/translator/responses/function-schema.ts`, `src/transform/{responses-upstream,responses-input,parameter-filter}.ts` | `CopilotResponsesWire` (patch ops) | P0 | 0008 |
| Responses terminal observation: HTTP 200 with terminal `failed`/`error` -> `response_failed`; EOF without terminal (no client abort) -> `response_stream_eof` | `src/transform/responses-upstream.ts#createResponsesTerminalObservers` | `ResponsesTerminalObserver` (frame observer) | P0 | 0008 (observer), 0016 (activity record) |
| Responses stream identity stabilization (`response.id`, `item_id`) | `src/routes/responses/strategy.ts` | `CopilotResponsesWire` (frame patch) | P0 | 0008 |
| Built-in tools forwarded on `/responses` (`web_search*`, `x_search`): the `ghc-search` surface | `src/ingest/validation/responses.ts` | `OpenAiResponsesProtocol` (opaque builtin tool) | P0 | 0008 |
| Responses request policies, configurable: compaction slicing (`responsesApiAutoCompactInput`), context management (`responsesApiAutoContextManagement`, `...Models`), configured parameter filters (`responsesApiParameterFilters`, `...ReplaceDefault`) | `src/transform/{parameter-filter,context-management,responses-upstream,responses-input}.ts` | `CopilotResponsesWire` + `ModelRoutingPolicy` | P0 | 0011 |
| Usage mapping (cache read/write, reasoning tokens) per protocol | `src/translator/*` usage mappers | IR `TokenUsage` + encoders | P0 | 0007, 0009 |
| Exact model lookup + dash/dot correction | `src/transform/resolve-model.ts`, `src/lib/model-resolver.ts` | `ModelResolution` | P0 | 0005 |
| `modelRewrites`, Claude family fallback (`modelFallback`, `MODEL_FALLBACK_CLAUDE_*`; unified across paths, delta D5), small-model compact routing, `modelReasoningEfforts`, `acceptToolReference`, `useFunctionApplyPatch` (`chatCompletionsUseMaxCompletionTokens` is a deleted shim) | `src/transform/*`, `src/lib/model-resolver.ts`, `src/state/config-store.ts` | `ModelRoutingPolicy` | P0 | 0011 |
| Overload model fallback (`overloadFallbacks`, one hop after terminal 529; re-resolves, re-selects wire and re-encodes in `GenerativePipelineRunner`) | `src/pipeline/runner.ts`, `src/pipeline/fallback-eligibility.ts` | `GenerativePipeline` | P1 | 0012 (same wire), 0011 (cross wire) |
| Upstream queue: concurrency (default 10), FIFO, depth 1000 -> 503, 429 account / 529 model cooldowns, retries 0..2, recovery budget, backoff | `src/clients/upstream-queue*.ts`, `docs/design/upstream-request-queue.md` | `UpstreamAdmission`, `UpstreamRecovery` | P0 | 0012 |
| Timeouts (`--upstream-timeout`, `--idle-timeout`), client-abort propagation | `src/lib/request-timeout.ts`, `src/lib/upstream-signal.ts` | `UpstreamDispatch`, `Hosting` | P0 | 0012 |
| Local rate limit (`--rate-limit/-r`, `--wait/-w`) | `src/state/rate-limiter.ts` | `RequestRateLimit` | P1 | 0012 |
| Manual approval (`--manual`) | `src/guard/approval.ts` | `ManualApproval` | P1 (D4) | 0012 |
| CORS (loopback origins only, no credentials; operator routes excluded) | `src/lib/cors-policy.ts` | `LoopbackCors` | P0 | 0016 |
| `x-request-id` correlation (preserve or generate) | `src/lib/request-logger.ts` | `RequestCorrelation` | P0 | 0016 |

## Auth, accounts, upstream targets

| Surface | ghc-proxy source | ghcp slice | Pri | Goal |
|---|---|---|---|---|
| GitHub device flow (`auth`), endpoints on the GitHub *web* base (`/login/device/code`, `/login/oauth/access_token`); RFC 8628 `slow_down` (+5 s) and `expired_token` handling (delta D10: ghc-proxy polls 60 times at `interval+1` s and ignores both) | `src/auth.ts`, `src/accounts/device-auth.ts`, `src/clients/github-client.ts` | `GitHubDeviceFlow` | P0 | 0003 |
| GitHub token origins: credentials file, `--github-token/-g` (rejected when `accountRouting` is configured), legacy `config.json` migration. `GH_TOKEN` is honored **only** by the Docker entrypoint | `src/lib/credentials.ts`, `src/start.ts`, `entrypoint.sh` | `GitHubTokenStore` | P0 | 0001 (flag + `GHCP_GITHUB_TOKEN`), 0003 (store) |
| GitHub token -> Copilot token exchange, `endpoints.api` base, scheduled refresh | `src/clients/copilot-token.ts`, `src/lib/token.ts` | `CopilotTokenExchange` | P0 | 0001 (once), 0003 |
| On-demand refresh: already-expired token refreshed before dispatch; 401 -> single-flight refresh + one retry | `src/clients/copilot-client.ts`, `src/clients/copilot-token.ts` | `CopilotTokenExchange` + `UpstreamDispatch` | P0 | 0003 |
| Account type `individual`/`business`/`enterprise` (`-a`) | `src/clients/api-config.ts` | `CopilotTokenExchange` | P0 | 0003 |
| GHE Cloud domain (`--ghe-domain`/`--ghe` on `start` and `auth`, `gheDomain`; rejected with `accountRouting`) | `src/clients/ghe-domain.ts`, `src/start.ts` | `GitHubEnterpriseDomain` | P1 | 0013 |
| VS Code version header: remote PKGBUILD in parallel with the local probe (`code`/`code-insiders --version`, then the VS Code `package.json` candidate paths under `/usr/share`, flatpak, `/Applications`, `~/Applications`, `%LOCALAPPDATA%`, `%PROGRAMFILES%`, `%PROGRAMFILES(X86)%`), constant fallback | `src/clients/vscode-client.ts` | `CopilotRequestHeaders` (+ `Platform` process launcher; Windows runs no version command, matching ghc-proxy under Node, which refuses `code.cmd`) | P1 | 0004b |
| Multi-account hostname routing, default alias, `127.0.0.1` alias, dedicated `*.localhost` names | `src/lib/account-routing.ts`, `src/state/account-runtime.ts` | `AccountRouting` | P1 | 0013 |
| Account management transaction (journal, rollback), legacy single-account migration | `src/lib/account-management-transaction.ts`, `src/accounts/{manager,persistence}.ts` | `AccountRegistry` | P1 | 0013 |
| Per-target model catalog cache, capabilities, endpoint map | `src/state/model-cache.ts` | `ModelCatalog` | P0 | 0004 |
| M365 gateway target (endpoint allowlist, Messages + Responses wires, catalog at `<endpoint>/models`) | `src/clients/m365-*.ts`, `docs/design/m365-upstream.md` | `M365Target` | P1 | 0019b |
| M365 broker credential, in-process (D15-D17). Two Windows backends in one ordered chain (`m365.authBackends`, default `["winrt","msal"]`): B = WinRT `WebAuthenticationCoreManager` (primary); A = `msalruntime` C API with the DLL fetched and verified on demand (fallback). Shared parameters: client `0ec893e0-...`, scope `api://42c8f7bd-.../.default`, tenant `72f988bf-...`. Behavior: WAM silent token per account; account listing (deduplicated by `oid.tid`, `environment` from the authority host on B); interactive sign-in with the selected account or an `@` login hint, clearing the token cache; selector precedence, matching `Username` or home account id, with the selected home account id pinned across backends; 5-min refresh skew; single flight; 30 s / 120 s call deadlines (msc-auth's process timeouts); error classes 2/3. Non-Windows: unavailable with a clear message. win-arm64: tier-2 best effort | `src/clients/{msc-auth,m365-credential}.ts`, `msc-auth/Program.cs` | `M365BrokerCredential` (`M365BrokerChain`) + `Platform` `IM365TokenBroker` | P1 | 0019 (chain, B), 0019a (A) |
| `ghcp m365 install [--json]`: fetch and verify backend A's `msalruntime` (ghcp-only; replaces building or staging the helper) | n/a | `M365Command` -> `M365BrokerCredential` | P1 | Done (0019a) |
| `ghcp m365 status\|accounts\|token\|login [--auth-backends <list>] [--json]`: chain state, account list, one silent pass (backend, token length and expiry only) and interactive sign-in from the CLI (ghcp-only; ghc-proxy only signs in from the dashboard). `--account <sel>` applies to `accounts`, `token` and `login` only; `status` never acquires or installs | n/a | `M365Command` -> `M365BrokerCredential` | P1 | 0019 |
| **M365 target gates**: loopback peer only (403); path allowlist (Messages family, Responses create, `/`, `/health`, `/models`, `/dashboard*`; others 400, `/token`, `/usage`, Responses resources refused); unavailable target re-acquired once (single flight) then 503; M365 target never binds non-loopback | `src/lib/target-gates.ts`, `src/start.ts` | `M365TargetGate` | P1 | 0019b |

## Config and CLI

| Surface | ghc-proxy source | ghcp slice | Pri | Goal |
|---|---|---|---|---|
| `config.json` (all keys in `configFileSchema`), atomic writes, unknown keys preserved on writes; resilience: invalid `accountRouting`/`m365` and `--port` fail startup. Ghcp's GitHub base-URL file keys also hard-fail on a wrong JSON type or an invalid URL (exit 1, never fall back). Until 0013, `start` refuses valid `accountRouting` and `start` and `auth` refuse a non-empty `gheDomain`. Ordinary invalid fields warn and use defaults while valid siblings are kept. `extraCaCertsPath` configures upstream trust (see `extra-ca-strict`) | `src/lib/config.ts`, `src/lib/atomic-file.ts` | `GhcpConfiguration` | P0 | 0004 (reader), 0004c (upstream trust), 0013 (writer); other keys land with their feature goal |
| Env vars: `MODEL_FALLBACK_CLAUDE_*`, `DUMP_FAILED_PAYLOADS`, `HTTP(S)_PROXY`/`NO_PROXY` (with `--proxy-env`). `GHC_MSC_AUTH_EXE` is not read (delta `m365-in-process`) | `docs/research/environment-variables.md` | `GhcpConfiguration` (env source) | P0 | 0004, 0011, 0021 |
| `start` flags: `--port/-p`, `--host`, `--github-token/-g` | `src/start.ts` | `StartCommand` | P0 | 0001 |
| `start` flags: `--verbose/-v`, `--account-type/-a`, `--show-token` | `src/start.ts` | `StartCommand` | P0 | 0003, 0004 |
| `start` flags: `--upstream-timeout`, `--idle-timeout`, `--upstream-queue-*`, `--upstream-recovery-budget`, `--rate-limit/-r`, `--wait/-w`, `--manual` | `src/start.ts` | `StartCommand` | P0/P1 | 0012 |
| `start` flags: `--ghe-domain/--ghe`, `--upstream github\|m365`, `--msc-auth-account` | `src/start.ts` | `StartCommand` | P1 | 0013, 0019b |
| `start --claude-code/-c`: two interactive model `select` prompts, then a shell-aware env/launch line | `src/start.ts`, `src/cli/shell.ts` | `ClaudeCodeLaunchLine` | P1 | 0021 |
| `start --proxy-env` / `GHCP_USE_ENV_PROXY=1` (per-URL proxy from env; `UpstreamProxyMode`) | `src/cli/proxy.ts` | `UpstreamProxyFromEnv` | P1 | 0004 (`http`/`https`), 0004c (SOCKS5 via `socks5`/`socks`) |
| `start --dump-failed-payloads/-D`, `DUMP_FAILED_PAYLOADS`: on a `/responses` upstream 400, write `{payload, status, message}` to `<app dir>/dumps/<status>-<ts>.json`, keep newest 20 | `src/start.ts`, `src/routes/responses/strategy.ts` | `FailedPayloadDump` | P1 | 0021 |
| Startup banner after bind; graceful SIGINT/SIGTERM drain | `src/cli/startup-banner.ts`, `src/start.ts` | `StartCommand`, `Hosting` | P0 | 0004 |
| `auth` (`--account`, `--ghe-domain/--ghe`, `--show-token`, `--verbose`) | `src/auth.ts` | `AuthCommand` | P0 | 0003 |
| `check-usage` | `src/check-usage.ts` | `CheckUsageCommand` | P1 | 0004b |
| `debug [--json]` | `src/debug.ts` | `DebugCommand` | P1 | 0021 |
| `selfcheck [--json]` (runtime contract probes; re-designed probe set) | `src/selfcheck.ts`, `src/selfcheck/*` | `SelfcheckCommand` | P1 | 0021 |
| `import-ghc-proxy`: copy `config.json`; decode each canonical-Base64 `githubToken`, then re-encode through ghcp's protector (ghcp-only migration aid) | n/a | `GhcProxyImport` | P1 | 0003 |
| Daemon/background mode | not present in ghc-proxy | - | Drop (D1); P2 candidate | - |
| Docker image (`Dockerfile`, `entrypoint.sh`, `GH_TOKEN` -> `--github-token`, default `--host 0.0.0.0` in-container) | repo root | `ContainerImage` | P2 | - |

## Dashboard UI (`ui/`)

| Surface | ghc-proxy source | ghcp slice | Pri | Goal |
|---|---|---|---|---|
| Shell: rail, top bar, hash router, live poll toggle, issues popover, connection strip, shortcuts dialog, dark/light theme switch, no-flash theme init | `ui/src/shell/*`, `ui/src/lib/{router,poller,theme,shortcuts}*`, `ui/public/theme-init.js` | `ui/src/shell` | P0 | 0017 |
| Overview view | `ui/src/views/Overview.svelte` | `ui/src/views/overview` | P0 | 0017 |
| Requests view (active + last 256, filters, detail pane) | `ui/src/views/Requests.svelte` | `ui/src/views/requests` | P0 | 0017 |
| Accounts view (device auth, default, remove) | `ui/src/views/Accounts.svelte` | `ui/src/views/accounts` | P1 | 0018 |
| Models view (catalog, routing decisions, prices, target picker, copy endpoint) | `ui/src/views/Models.svelte` | `ui/src/views/models` | P1 | 0018 |
| Behavior view (config, strategy order, effect counters) | `ui/src/views/Behavior.svelte` | `ui/src/views/behavior` | P1 | 0018 |
| Accounts -> M365 panel (probe, sign-in, endpoint picker) | `ui/src/lib/m365-*.svelte.ts` | `ui/src/views/accounts/m365` | P1 | 0020 |
| Loopback-guarded serving (peer, host, `Sec-Fetch-Site`, Origin; non-JSON `Content-Type` rejected on every mutation, JSON required only on JSON-body routes, bodyless mutations allowed) | `src/routes/dashboard/route.ts` | `DashboardAccessGuard` | P0 | 0016 |

## Observability

| Surface | ghc-proxy source | ghcp slice | Pri | Goal |
|---|---|---|---|---|
| Request activity store: active + 256-entry ring; requested/effective model, transform trace, selected path, effects, sanitized error, status, duration | `src/observability/*` | `RequestActivity` | P0 | 0016 |
| Console request log (`logRequests`), recovery summaries | `src/lib/request-logger.ts` | `RequestConsoleLog` | P0 | 0016 |
| Effect counters (lossy translations, ignored fields, recovery events) | `src/observability/effects.ts` | `RequestActivity` | P1 | 0016 |
| Quota projection with cache | `src/routes/dashboard/handler.ts` | `DashboardOverview` | P1 | 0016 |

## Intentional behavior deltas (complete list)

Every row carries a `Bytes` tag: `upstream` (changes the request ghcp sends upstream), `client`
(changes bytes returned to the client) or `none`. `bench/scenarios/known-deltas.json` has exactly
one entry per row tagged `upstream` or `client`, keyed by the row id, and each entry is either a
normalization or `exclude` (scenarios that trigger it are not compared). `bench equivalence` applies
those entries and nothing else, and `self-test` fails if the entry ids and the tagged row ids differ.

| Id | Delta | Bytes | Reason |
|---|---|---|---|
| `family-fallback` | Claude-family fallback applies on every generative path, not only where the chat adapter plans (D5), so the upstream `model` can differ | upstream | IR makes model resolution path-independent. Entry: `exclude` (bench models are exact catalog hits) |
| `cross-wire-reach` | Chat clients can reach Responses-only and Messages-only models, on by default (D6) | upstream | 3 x 3 combinations come free with the IR. Entry: `exclude` |
| `app-dir` | Separate app dir; schema-compatible files (canonical Base64 tokens); wider-than-owner permissions on any app-dir file (`credentials.json`, `config.json`) are repaired on load with a warning. On Windows the token value is a `dpapi:v1:` envelope that ghc-proxy cannot read (D9) | none | Security (security.md); `import-ghc-proxy` bridges one way |
| `chat-token-field` | Chat always sends `max_completion_tokens`, including a client-sent `max_completion_tokens` forwarded where ghc-proxy writes the catalog default as `max_tokens`, the catalog default itself, and the Messages -> Chat mapping; ghc-proxy sends `max_tokens` (and for its `gpt-5.4` set renames it, then loses the value). The two are not synonyms: `max_tokens` counts thinking tokens on reasoning models, and on Gemini `max_tokens=16` truncated (`length`) where `max_completion_tokens=16` returned `stop` (ghc-proxy `docs/research/sampling-parameters.md`, probed 2026-07-26), so the effective limit changes | upstream | Decision 15 mandates the rename; this row is the disclosure. Entry: normalize key `max_tokens` <-> `max_completion_tokens` with equal value (the mock replays fixed bytes, so the semantic difference does not show in bench) |
| `legacy-upgrade` | Deprecated inbound fields are upgraded (canonical-ir.md section 4): Chat `max_tokens`, `functions`/`function_call`, assistant `function_call`, `role:"function"` messages (orphan `function` message is `400` under decision 7), `prompt_cache_retention`; ghc-proxy forwards, drops or rejects them | upstream, client | Decision 15. Entry: `exclude` (scenarios send current fields only, apart from Chat `max_tokens`, covered by `chat-token-field`) |
| `deprecated-dropped` | Deprecated fields with no equivalent are not forwarded: Responses `prompt_cache_retention` dropped and counted, Responses `prompt` and MCP `connector_id` rejected 400, and on a `2026-10-21` Messages target `temperature`/`top_p`/`top_k` and user-turn text `citations` dropped and counted (an assistant-turn `document` keeps the fallback version) (canonical-ir.md section 4); ghc-proxy forwards all of them | upstream, client | Decision 15. Entry: `exclude` (no scenario sends them) |
| `anthropic-version` | When the 0006/0019b probe adopts a newer `anthropic-version` than ghc-proxy's (candidate `2026-10-21`; ghc-proxy sends none to Copilot and `2023-06-01` to M365), Messages targets get it | upstream | Decision 15; probed in 0006/0019b. Entry: drop the `anthropic-version` header from the header-set comparison |
| `github-api-version` | Reserved: when the 0006 activation probe (P-V, deferred by operator Q2 on 2026-12-17) adopts an `X-GitHub-Api-Version` newer than ghc-proxy's `2025-04-01` (and likewise `X-Llm-Api-Version` on M365 in 0019b), every upstream request carries it; Goal 0005 keeps generative POSTs on `2025-04-01` | upstream | Decision 15. Entry: drop those headers from the header-set comparison |
| `gpt5-shims` | GPT-5-only shims deleted (see "Deleted shims") | upstream | Decision 16. Entry: `exclude` (no GPT-5 model in any scenario) |
| `device-flow` | Device flow honors `slow_down` (+5 s cumulative interval), stops on `expired_token`/`access_denied`/malformed 200 bodies/passing `expires_in` deadline, and adds `--open-browser` (off by default) (D10) | none | ghc-proxy ignores `slow_down`/`expired_token` (`github-client.ts#pollAccessToken`) and polls a fixed 60 times; RFC 8628 behavior plus opt-in browser open |
| `noninteractive-start` | `start` and `check-usage` with no credential in a non-interactive terminal exit 2 with a usage message pointing at `--github-token`, `GHCP_GITHUB_TOKEN`, and `ghcp auth`; ghc-proxy always starts the device flow. Non-interactive means stdin **and** stderr are both redirected, so `ghcp start` with stdout piped to `tee` stays interactive (the prompt goes to stderr) | none | Device flow needs a human at the verification URL and browser; scripts fail instead of hanging |
| `legacy-config-token-migration` | ghcp does not port ghc-proxy's legacy `config.json` `githubToken` migration; `import-ghc-proxy` refuses a source `config.json` containing `githubToken` or a `config.json.github-token-migration.bak` file | none | ghcp's own app dir never held a legacy `config.json` token; operator finishes ghc-proxy's migration once before importing |
| `token-env` | `GHCP_GITHUB_TOKEN` env origin added; `GH_TOKEN` not read outside the container image | none | Avoid silently picking up the `gh` CLI's token |
| `credentials-duplicate-keys` | Duplicate object keys in `credentials.json` are rejected as `is not valid JSON` and the file is left unchanged; ghc-proxy's `JSON.parse` is last-wins | none | Same handling as other malformed JSON; a duplicate key makes the stored token ambiguous |
| `token-clamp` | Out-of-range `expires_at`/`refresh_in` from the Copilot token exchange are clamped to [30 s, 24 h] with a warning (the warning never contains the token); ghc-proxy accepts the raw values | none | Keeps expiry and refresh scheduling in range instead of throwing or spinning |
| `token-lease-reschedule` | Every successful Copilot token lease (scheduled or on-demand, including a 401 refresh) resets the scheduled refresh wait to that lease's `refresh_in`; ghc-proxy's on-demand refresh updates the stored token but leaves the timer created by `setupCopilotToken` on the previous lease (`src/clients/copilot-token.ts:104-141`, `src/lib/token.ts:118-128`) | none | A shorter replacement lease must not let the token expire before the old timer fires |
| `tokenizer` | Tokenizer embeds o200k_base and cl100k_base only; other encodings fall back to o200k_base with an effect counter (ghc-proxy also bundles p50k/r50k/p50k_edit), so `count_tokens` can differ | client | Binary size and cold start (M6/M7); Copilot catalogs report o200k/cl100k. Entry: `exclude` (scenario models use o200k/cl100k) |
| `m365-in-process` | The M365 broker runs inside ghcp (D15-D17): no `msc-auth.exe`, no helper staging or build, `GHC_MSC_AUTH_EXE` not read. Two backends (WinRT WAM first, `msalruntime` C API as fallback) in a configurable chain (`m365.authBackends`, a ghcp-only key), plus `ghcp m365 install` and the `ghcp m365 status\|accounts\|token\|login` CLI. The class 2 hint names `ghcp m365 accounts`/`login` instead of msc-auth's flags. Token, account selection, error classes and gates are unchanged | none | Owner rules D15-D17: single binary, no process spawn, zero non-MIT code shipped |
| `m365-install-transport` | `ghcp m365 install` honors `GHCP_USE_ENV_PROXY=1`/`UpstreamProxyMode` and `extraCaCertsPath`/`GHCP_EXTRA_CA_CERTS` through the shared handler factory; it has no `--proxy-env` flag, no ghc-proxy equivalent, prints the one-line license notice to stderr before the first download, and exits 0 installed, 1 install/config/I/O failure, 2 usage/app-dir error | none | Goal 0019a (Q3) |
| `proxy-env-strict` | With `UpstreamProxyMode=Environment` (Node baseline; under Bun `--proxy-env` is a no-op, `src/cli/proxy.ts:6-7`), an unparsable proxy variable or an unsupported scheme fails startup naming the variable (never its user info). The supported schemes are `http`, `https`, `socks5` and `socks`. For unparsable values and schemes undici does not support, ghc-proxy silently connects direct: `new ProxyAgent(...)` throws (`TypeError: Invalid URL`, or undici 7.30.1 `InvalidArgumentError: Invalid URL protocol`, probed 2026-12-16) inside `dispatch`, and `src/cli/proxy.ts:55-57` falls back to the direct agent | none | Never bypass a configured proxy silently (Goals 0004, 0004c) |
| `auth-env-proxy` | `auth` applies the resolved upstream mode to its GitHub client, so `GHCP_USE_ENV_PROXY=1` routes the device code, the poll and `/user` through the environment proxy; ghc-proxy's `auth` never installs the env dispatcher (`initProxyFromEnv` is called only from `runServer`, `src/start.ts:159-161`) and always connects direct | none | One resolved upstream mode for every named GitHub client (Goal 0004); on a network that requires the proxy, standalone authentication would fail while `start` succeeds |
| `extra-ca-strict` | An invalid configured extra CA bundle exits 1 before upstream dispatch. Node v26.15.0 warned and continued with a missing `NODE_EXTRA_CA_CERTS` bundle (probe 2026-12-16) | none | Do not silently ignore explicit trust configuration (Goal 0004c) |
| `node-extra-ca-env` | Use `GHCP_EXTRA_CA_CERTS` or `extraCaCertsPath` instead of `NODE_EXTRA_CA_CERTS`; ghcp only reads its own settings. Both add extra roots, but ghcp starts with the OS store and Node starts with its Mozilla bundle unless configured to also use system CAs | none | Keep trust scoped to ghcp's upstream clients (Goal 0004c) |
| `socks-userinfo-decoded` | ghcp percent-decodes SOCKS5 user info and enforces the 255-byte UTF-8 limit at startup on the decoded user and password. undici 7.30.1 passes the encoded pair to SOCKS5 (`proxy-agent.js:143-144`, `socks5-proxy-agent.js:61-62`) and checks the encoded length per request | none | Use the same credential decoding as HTTP proxies (Goal 0004c) |
| `socks-auth-method-order` | With credentials .NET 11 offers `05 02 00 02`, while undici 7.30.1 offers `05 02 02 00` (loopback probe 2026-12-16). A server that selects the first offered method chooses no-auth with ghcp; a peer that requires username/password can still select method 2 | none | Retain the BCL SOCKS5 client (Goal 0004c) |
| `config-depth` | `config.json` nesting deeper than 1024 takes the parse-failure path (warn and use defaults unless the text contains `"accountRouting"` or `"m365"`, which fail with exit 1); `JSON.parse` has no practical limit | none | Bounded parser depth (Goal 0004) |
| `cli-usage-exit` | Every CLI parse or usage error (unknown option or command, a missing or unparsable value, handler-validated values such as `--port`, `--account`, `GHCP_HOME`, base-URL flags/env) exits 2, mapped once in `GhcpCli` (Goal 0004). ghc-proxy's citty `runMain` exits 1 on every thrown error (`node_modules/citty/dist/index.mjs:395-400`), and citty silently ignores unknown flags (`--bogus` runs the command), where ghcp rejects them | none | One exit-code convention (0 ok, 1 failure, 2 usage); typos must not be ignored |
| `usage-json-lexemes` | `GET /usage` relays the upstream 2xx JSON bytes verbatim (after a validity check) with the upstream `Content-Type`; ghc-proxy re-serializes the parsed value compactly (number lexemes normalized, `1.0` -> `1`, large integers lose precision, integer-like keys reordered, whitespace dropped) | client | No lossy re-serialization (Goal 0004). Entry: `exclude` (not benchmarked) |
| `usage-plain-lines` | `ghcp check-usage` prints the quota summary as plain stdout lines where ghc-proxy wraps the same content in `consola.box` (box drawing and padding). Content, labels, order and `toFixed(1)` percentages are unchanged | none | Plain lines survive piping and CI logs (Goal 0004b) |
| `catalog-invalid-utf16` | A catalog string that carries a lone UTF-16 surrogate (`id`, or any string under the raw `vendor`/`name` the projection echoes) is a controlled catalog error: startup exits 1 with the reason, a lazily loaded `/models` returns the 500 error envelope, and the bad catalog is never cached. ghc-proxy's `JSON.parse` accepts a lone surrogate and `JSON.stringify` re-escapes it, so ghc-proxy serves 200. STJ refuses to transcode it, so the only choices are a controlled error or a permanently poisoned cache | client | Same controlled failure class as an unindexable body (Goal 0004); a half-unescaped catalog must not escape as `InvalidOperationException`. Entry: `exclude` (not benchmarked) |
| `config-invalid-utf16` | A `config.json` string or object key that carries a lone UTF-16 surrogate is a controlled failure: a plain key becomes an invalid field (one warning, that key's default, valid siblings kept), `accountRouting`, `m365`, `githubApiBaseUrl` and `githubBaseUrl` take their existing exit-1 refusal, and an unreadable top-level key is warned and ignored. ghc-proxy's `JSON.parse` accepts the escape and `z.string()` keeps it, so ghc-proxy starts. STJ refuses to transcode it | none | Same class as `catalog-invalid-utf16` (Goal 0004); a config that cannot be unescaped must not kill `start`/`auth` with an `InvalidOperationException` |
| `upstream-invalid-utf16` | A lone-surrogate string value or escaped property name in the Copilot token exchange body (`token`, `expires_at`, `refresh_in`, `endpoints`, nested `api`) or a GitHub device-flow body (`device_code`, `user_code`, `verification_uri`, `expires_in`, `interval`, `access_token`, `error`, `login`) maps to that flow's existing controlled parse error (exit 1, nothing written). ghc-proxy's `JSON.parse` accepts the escape | none | Same class (Goal 0004); .NET cannot represent the value, and such a token could not be sent upstream |
| `credentials-invalid-utf16` | A lone-surrogate name or string anywhere in `credentials.json` is reported as text that is not valid UTF-16 and the file is left unchanged; ghc-proxy's `JSON.parse` accepts the escape | none | Same class as `credentials-duplicate-keys` (Goal 0004); the stored value cannot be represented |
| `drain-cap` | Graceful SIGINT/SIGTERM drain is capped at 30 s, then remaining requests are aborted with a warning (exit 0); ghc-proxy waits with no cap (`src/start.ts:295-303`) | none | A hung stream must not block shutdown (operator decision 2026-12-16, Goal 0004) |
| `config-bom` | A leading UTF-8 BOM in `config.json` is stripped and the file parsed normally; ghc-proxy's `JSON.parse` rejects it and uses all defaults | none | Windows (tier 1) editors write BOMs (operator decision 2026-12-16, Goal 0004) |
| `routing-idna-ascii` | With `InvariantGlobalization`, `IdnMapping` maps fullwidth `ＡＢＣ.com` to `xn--ph7ccd.com` and accepts `-a.localhost`. ghcp therefore uses the ASCII-only fallback for routing hostnames: a hostname with non-ASCII characters or `%` is invalid. The deviations from Node are `a%41.localhost`, `ＡＢＣ.com` and `bücher.ch`, which Node normalizes to `aa.localhost`, `abc.com` and `xn--bcher-kva.ch` | none | No RID-dependent validation (Goal 0004) |
| `lossy-counted` | Dropped unknown fields are counted (`lossy_field_ignored:<path>`) and visible in the dashboard | none | Observability only; wire behavior unchanged |
| `chat-validation-details` | Chat validation `details` are compared as ordered `(path, code)` plus the verbatim `custom` message; non-custom zod message text and `expected` are not asserted (recommended to follow zod) | client | Zod's internal message wording is not part of the wire contract; paths, codes, order and custom messages are (Goal 0005) |
| `chat-validation-current-fields` | ghcp validates `max_completion_tokens` with the `max_tokens` rule (non-negative safe integer or null); ghc-proxy drops it unvalidated | client | Current field names are validated, not ignored (decision 15; Goal 0005) |
| `chat-duplicate-keys` | Duplicate object keys anywhere in a chat request get the exact malformed-JSON body `400 {"error":{"message":"Bad Request","type":"invalid_request_error"}}`; ghc-proxy's `JSON.parse` is last-wins | client | Ambiguous request bodies are rejected, matching credentials.json (Goal 0005) |
| `chat-invalid-utf8` | Invalid UTF-8 in a chat request gets the exact `Bad Request` body; ghc-proxy's parser replaces invalid bytes and continues | client | Invalid bytes are not silently altered before validation (Goal 0005) |
| `chat-content-type` | Chat parses JSON only for media type `application/json` (case-insensitive per RFC 9110, parameters ignored); missing/other types get `400 Invalid request payload` with root `invalid_type`. ghc-proxy parses some types as forms/byte arrays and treats only lowercase `application/j*` as JSON | client | RFC 9110 media type matching; Elysia's character-12 parser is framework-specific (Goal 0005) |
| `chat-response-no-choices` | A 2xx non-stream body without a `choices` key gives `500 {"error":{"message":...,"type":"error"}}`; ghc-proxy treats it as a stream and answers `200` with an empty body | client | A body the proxy cannot index is an upstream failure, not an empty success (Goal 0005) |
| `chat-diagnostic-headers` | ghcp copies `retry-after`, `x-request-id`, `x-github-request-id` and `x-ratelimit-*` on every response; ghc-proxy copies only `retry-after` on errors and sets its own `x-request-id` on every response (`src/server.ts:295`) | client | Preserve upstream diagnostics (Goal 0005; notes Q11) |

## Deleted shims (GPT-5 series retired, decision 16)

| ghc-proxy shim | Source | Reason |
|---|---|---|
| `DEFAULT_MAX_COMPLETION_TOKENS_MODELS = ['gpt-5.4', 'gpt-5.4-*']` and the `max_tokens` -> `max_completion_tokens` rename (`applyChatCompletionsTokenParam`, also used by the Responses -> Chat bridge) | `src/transform/parameter-filter.ts:147-190`, `src/routes/chat-completions/handler.ts`, `src/translator/responses/responses-to-chat.ts:270` | Only GPT-5 models needed it; decision 15 sends `max_completion_tokens` for every model |
| `chatCompletionsUseMaxCompletionTokens` config key | `src/state/config-store.ts:82` | Extended the list above. ghcp still parses it (config resilience) and ignores it with a one-line warning |
| `REASONING_PARAM_EXEMPTIONS` (`*-codex`, `*-codex-*` keep `top_p`) | `src/transform/parameter-filter.ts:20-32` | Probed only on `gpt-5.3-codex`; every reasoning model now gets the default `temperature`/`top_p` strip |

## Dropped or replaced

| ghc-proxy surface | Decision |
|---|---|
| Dual Bun/Node runtime, `server-runtime.ts`, runtime-isolation smoke | Drop: one AOT binary per RID. |
| npm package distribution (`dist/main.mjs`) | Replaced by per-RID release binaries (0021). |
| `scripts/matrix/live-compat-matrix.ts`, `scripts/probes/*` | P2: possible manual F# `probe` command; probe *results* are consumed as dated constants with citations. |
| `scripts/benchmarks/tokenizer-cost.ts` | Replaced by the BenchmarkDotNet micro suite (0002, 0022). |
| `msc-auth/` helper exe, its build script (`build-msc-auth.mjs`), staging cache and `MSC_AUTH_DIR` | Drop (D15-D17): the broker is in-process (`IM365TokenBroker`). Backend B needs no native file, and fallback A fetches the pinned `msalruntime` from nuget.org on demand (`ghcp m365 install`). |
| `start --msc-auth-exe <path>` / `--msc-auth-exe=<path>` | Drop (D17): there is no helper to locate. Not parsed, so it gets the normal unknown-option error. |
| Legacy `shouldUse*()` helpers, Elysia/undici workarounds | Drop: framework-specific. |

## Notes

- `docs/TODO.md` items and `docs/plans/*` are not parity surfaces.
- `x_search` yields a Copilot-specific `custom_tool_call` (`x_keyword_search`); ghcp forwards it
  opaquely on `/responses` passthrough. On translated paths it is a builtin tool, so it is
  `Unsupported` (400), as Anthropic built-ins are in ghc-proxy.
