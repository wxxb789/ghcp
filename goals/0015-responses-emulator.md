# 0015 - Responses official emulator

Status: Done (2026-12-27 owner waiver: 13.0 h, band 12-14.5 h; split analysis found no clean <=12 h split; approved under owner decision item 78 and the standing <=24 h no-clean-split rule)

Prerequisite: **0010a merged** (PR #39, `2de43cb9`), **0010b merged** (PR #45, `462beb2c`), **0008 merged**
(PR #20), **0005 merged** (PR #15), **0012 merged** (PR #22), **0013a/0013b merged** (PR #38/#41). **Verified on
`origin/main` `462beb2cbc61be596e4b50fa6eb1225ddc7d6138` (2026-12-27)**: every surface this contract consumes is present
and cited below. The contract branch merged `origin/main` through `7d7ea413` (PR #43 0019b/0019c contracts, #46 0014
contracts, #47 0011 contracts, #48 0016a, #50 0011a, #51 0011b, #52 0011c); design-doc anchors were re-verified on that
merged branch (`parity-matrix` `:20`/`:90`, `canonical-ir` `:127`, `design.md` 0015 row `:195`, `canonical-ir`
`:555-556`), while `src/`/`tests/` anchors not listed on the current-base repo map below remain base `462beb2c` facts.
0011a/0011b/0011c are Done (PR #50/#51/#52); 0016a is Done (PR #48); 0016b (PR #53, open) and 0016c are Ready;
0014a/0014b are Ready; 0019b/0019c contracts are merged (PR #43) with 0019b core implementation pending (PR #54, open);
none of these is a prerequisite.

Design: [canonical-ir section 5](../docs/design/canonical-ir.md) (stateful features force `translated`; the Responses
emulator is the named example at `:555-556`), [parity-matrix](../docs/design/parity-matrix.md) (ROUTES row `:20`, bridge
row `:90`, config/delta rows added by the implementation PR), [design.md](../docs/design.md) decisions 7, 8, 12, 14,
15, [security.md](../docs/design/security.md) (memory-only, no bodies in logs), [harness-and-ci.md](../docs/design/harness-and-ci.md)
(R-COUNTS, mutation evidence), [performance.md](../docs/design/performance.md) (no scenario change),
[slice-map.md](../docs/design/slice-map.md) (`ResponsesEmulator` folder already listed at `:117`),
[aot-and-dependencies.md](../docs/design/aot-and-dependencies.md) (tokenizer row already names `ResponsesEmulator` at `:29`).
Parity rows: `responsesOfficialEmulator`, `responsesOfficialEmulatorTtlSeconds`, local `previous_response_id`/`conversation`,
local retrieve/input_items/delete, local `input_tokens`, memory cap 10,000 entries + 60 s sweep, bridge `store=true`
acceptance with the emulator on.
Reference: ghc-proxy `ee0b3d56` (`ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f`, clean checkout at
`Q:/.tools/temp/ghc-proxy-ee0b3d56`): `src/routes/responses/emulator.ts`, `src/state/responses-emulator-state.ts`,
`src/routes/responses/{handler,route,resource-handler,resource-dispatcher,strategy,strategy-registry,chat-completions}.ts`,
`src/lib/config.ts`, `src/state/config-store.ts`, `src/state/account-runtime.ts`, `src/lib/tokenizer.ts`.

## Why

ghc-proxy's optional Responses official emulator (`responsesOfficialEmulator`, default **false**) lets Responses
clients that rely on server-side state work: create requests accept `store` (default true) and `previous_response_id` /
`conversation`, the upstream request is rewritten to a stateless expanded `input` with `store:false`, the response is
decorated with the stored-state fields, and `GET/DELETE /responses/:id`, `GET /responses/:id/input_items` and
`POST /responses/input_tokens` are served locally from a TTL-bound, capped in-memory store instead of being forwarded to
Copilot (`handler.ts:41-161`, `resource-dispatcher.ts:28-85`, `emulator.ts:55-194`). On `main` `462beb2c` ghcp ignores
both config keys (registered pending for `0015`, `AppliedInThisBuild: false`), has no emulator state, rejects
`store !== false` on the translated Responses cells (`ResponsesChatBridgeRequest.cs:37-45`,
`ResponsesMessagesRequest.cs:39-47`) and forwards every resource route upstream (`ResponsesResourcesHandler.cs:78-135`).
This goal closes that parity gap with bounded memory and `TimeProvider`-driven TTL/sweep, off by default so it is
mergeable alone.

## Starting point (verified on `main` `462beb2c`, 2026-12-27)

- **Routes.** `ResponsesEndpoint` maps `POST /responses` and `/v1/responses` (`ResponsesEndpoint.cs:7-9`) into
  `GenerativePipelineRunner.ExecuteAsync`; `ResponsesResourcesEndpoint` maps `input_tokens`, `input_items`, retrieve and
  delete at root and `/v1` (`ResponsesResourcesEndpoint.cs:7-14`). `ResponsesResourcesHandler` validates syntax, acquires
  the guard (`:49,81,103,125`), validates the schema/query, then always dispatches upstream (`:74,96,118,128`); it has no
  local state branch. `ResponsesResourceQuery` already owns the retrieve/input_items query grammar (`:35-222`) and path
  segment decode (`:317`).
- **Create pipeline.** `GenerativePipelineRunner.ExecuteWithLeaseAsync` (split across `.cs`/`.Planning.cs`/`.Streams.cs`;
  base `462beb2c` `:129-267`) captures the current
  `AccountRuntime`, guards, calls `ValidateRequest` (`:282-375`), resolves the source model, calls
  `Prepare` (`:378-526`) -> `WireSelector.Select` (`:387-392`), then encodes/dispatches (`:600-655`) and writes via
  `WriteGenerationJsonAsync`/`WriteGenerationStreamAsync` (`Streams.cs:23-317`). Responses branches:
  `Prepare` native passthrough (`:506-524`), Chat bridge (`:461-480`), Messages cell (`:485-503`);
  `GenerationPlan` (`:741-750`) has no emulator/state context; `GenerationOutput` (`:720-729`) has no emulator value.
  `ResponsesChatBridgeRequest.Encode` (`:22-68`) and `ResponsesMessagesRequest.Encode` (`:24-81`) both enforce
  `store === false` (`:37-45`, `:39-47`) and are called from `Prepare`.
- **Wire selection.** `WireSelector.SelectResponses` (`:76-102`) returns `PassthroughPatched` on `/responses` (`:80-87`),
  translated Chat bridge (`:89-93`), translated Messages (`:95-101`) or 400. `WireSelectionOptions` has two members
  (`WireSelectionOptions.cs:8-10`), both default-compatible with existing tests (`ThreeByThreeMatrixTests`,
  `CrossWireSelectionConfigTests`, `BridgeSelectionConfigTests`, `WireSelectorTests`).
- **Responses wire/frames.** `CopilotResponsesPatchPlan.Build` (`CopilotResponsesPatchPlan.cs:45-166`) runs ops 0-12 on
  the validated facts (`OpenAiResponsesRequestScanner.Scan`); facts `StoreChanged` is true when `store` is absent or not
  false (`Scanner:232`), so an emulator-expanded payload without `store` records `responses.store_disabled`. Native
  Responses response bytes are copied/observed in `WriteGenerationJsonAsync` (`Streams.cs:137-194`:
  `ResponsesTerminalObserver.ObserveNonStream`) and `WriteResponsesStreamAsync` (`Responses.cs:11-136`) through
  `ResponsesStreamFramePipeline` (`ResponsesStreamFramePipeline.cs:14-52`: sanitize -> identity patch -> terminal
  observer -> span writes). There is no response decoration/persistence hook.
- **Bridge response encoders.** `OpenAiResponsesResponseEncoder.Encode` (`:266-437`) and
  `OpenAiResponsesStreamEncoder.Write` (`:100-150`) write the six echo fields from `OpenAiResponsesEcho`
  (`OpenAiResponsesEcho.cs:40-61`: `previous_response_id`, `conversation`, `truncation`, `store`, `user`,
  `service_tier`), but the echo is built from the validated request root (`OpenAiResponsesRequestDecoder.cs:185-201`).
  Neither encoder accepts decoration values or a terminal-response callback.
- **Config/reference defaults.** `responsesOfficialEmulator` and `responsesOfficialEmulatorTtlSeconds` are parsed
  (`GhcpConfigKeyRegistry.cs:64,68`) and registered with owner `"0015"`, `AppliedInThisBuild: false`
  (`GhcpConfigKeyRegistry.cs:103,106`); `GhcpConfigFile` has nullable properties only (`:35,49`);
  `GhcpRuntimeOptions` has neither field; `StartCommand` maps only `UseFunctionApplyPatch`,
  `ResponsesChatCompletionsFallback`, `CrossWireReach` (`StartCommand.cs:473-475`); `ResponsesShapingOptions` has three
  switches (`Kernel/Wire/ResponsesShapingOptions.cs:4-7`); `GhcpApplication` builds it and the runner/resources handler
  (`Hosting/GhcpApplication.cs:87-90,97-112`). Defaults in the reference: emulator **false**, TTL **14,400 s** (4 h)
  (`src/lib/config.ts:91-92`; `config-store.ts:20-26`); no CLI flag and no env var exist for either key
  (`src/start.ts` has no emulator reference).
- **State ownership seam.** `AccountRuntime` already reserves `public object? ResponsesEmulator { get; init; }`
  (`AccountRuntime.cs:50`); `RoutedAccountStartup.BuildLegacyAsync` (`:86-124`) and `BuildRuntime` (`:189-218`) build
  runtimes without setting it. Per-runtime ownership matches the reference (`account-runtime.ts:27,37,67-69,82,92`).
- **Tokenizer reuse.** `MessagesCountTokens` owns the verified `TokenizerBackend` (`TokenizerBackend.cs`, o200k/cl100k,
  BOM-neutralized), `TokenizerEncoding`, and `TokenCounter.SelectEncoding` (`TokenCounter.cs:34-42`); `aot-and-dependencies.md:29`
  already lists `ResponsesEmulator` as a consumer of the tokenizer data packages. The reference emulator estimate is
  `encoder.encode(JSON.stringify(effectiveInputItems)).length` with the resolved model's tokenizer
  (`tokenizer.ts:330-333,157-159`).
- **Existing test/build pins.** `HostFixture` carries `responsesChatCompletionsFallback`/`crossWireReach` but no
  emulator/TTL parameters (`HostFixture.cs:85-129,177-237`); `HostTestTimeoutPolicyTests.OtherChangedTests`
  (`:19-47`) and `CodecTestTimeoutPolicyTests` (`Inspect` list, `:19-60`) enumerate changed suites;
  `.harness/NamingGuard.fs:245-255` lists cross-slice fixture roots (a new `Fixtures/ResponsesEmulator` root mirrors the
  new slice, so no allowlist entry is needed); on `462beb2c` `.github/workflows/ci.yml:203-206` is the last capture
  step (0013b) and `.harness/Smoke.fs:697` is the last smoke module call, with
  `.harness/All.fsx:73-74`/`.harness/Ghcp.Harness.fsproj:86-87` listing smoke modules. Both emulator config keys are
  already round-tripped by `GhcpConfigResilienceTests.EveryTypedKeyRoundTripsIntoItsProperty` (`:188-264`; base
  `:204,208,247,251`). On the current merged base `7d7ea413` the pending-key tests
  (`GhcpConfigResilienceTests.PendingKeysAreListedOnceWithTheirGoals` `:93-102`,
  `GhcpOptionsResolverTests.PendingKeysWarnOnce` `:217-224`, `HostTests/ConfigCommandTests.PendingKeysPrintOneWarningNamingAllOfThem`
  `:146-156`) already name `responsesOfficialEmulator (0015)` (0011b H6-H8 landed in #51), so Section H1's re-pin is
  mandatory on this base; on `462beb2c` they expected the 0011b key (history only).
- **Frozen earlier goals.** 0005/0006/0008/0009/0010a/0010b/0012/0013a/0013b fixtures, oracles, thresholds, mutation logs
  and smoke cases stay untouched: emulator defaults off, so every existing selection/resource/bridge test keeps its
  current behavior. No 0010a/0010b generator re-record is required (their store-rule fixtures are emulator-off).

## Reference map (pinned `462beb2c`; ghc-proxy `ee0b3d56`, `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f`)

Read-only checkout at `Q:/.tools/temp/ghc-proxy-ee0b3d56`, clean when read 2026-12-27 (`node_modules` present, `bun`
available for the reference oracle generator). Every probe runs against this commit and records
`ghcProxyCommit`/`ghcProxyClean`; re-pinning is an operator decision.

**ghc-proxy reference (`src/` unless noted):**

- `routes/responses/emulator.ts`:
  - `:45-53` `rejectUnsupportedBackground` (400 `invalid_request_error`, param `background`, code
    `unsupported_background_mode`, message `background mode is not supported by the responses official emulator.`);
  - `:55-85` `prepareEmulatorRequest`: background reject; input normalization (`:327-344`); continuation resolution
    (`:226-309`); fresh conversation via `createConversationRef` `:460-464` (`conv_` + UUID without dashes);
    `shouldStore = payload.store ?? true` (`:68`); upstream payload replaces
    `background`/`conversation`/`previous_response_id`/`store` with absent and sets
    `input = [...history, ...normalizedCurrentInput]` (`:70-77`);
  - `:87-101` `decorateStoredResponse`: clone upstream + `previous_response_id`, `conversation`, `truncation`,
    `store`, `user`, `service_tier`; handler wraps it with `model: selectedModel?.id ?? response.model`
    (`handler.ts:147-151`);
  - `:103-117` `persistEmulatorResponse`: `setResponse`, `setConversation`, `setConversationHead`, `setInputItems`;
  - `:118-129` `getStoredResponseOrThrow` (404 `invalid_request_error`, `No response found with id '<id>'.`);
  - `:131-183` `listStoredInputItemsOrThrow` (`:131-178`; `order=desc` reverse first, unknown `after` cursor -> empty page with
    `has_more:false`, `first_id`/`last_id`, `has_more`; 404 `No response input items found for id '<id>'.`) and
    `deleteStoredResponseOrThrow` (`:180-183`; `getStoredResponseOrThrow` then `deleteResponse`);
  - `:185-194` `estimateEmulatorInputTokens` (`{object:"response.input_tokens",input_tokens}`);
  - `:197-224` `resolveEffectiveInputForInputTokens` (normalize input, background reject, conversation reference,
    previous_response_id string, continuation history + input);
  - `:226-309` `resolveContinuation`/`resolvePreviousResponse`/`resolveConversation`/
    `resolveContinuationSourceResponseId`: 400 param `previous_response_id` `The selected previous_response_id could not be resolved.`;
    400 param `conversation` `The selected conversation could not be resolved.`; 400 param `previous_response_id`
    `The selected previous_response_id does not belong to the selected conversation.`; conversation head lookup;
  - `:311-325` `buildContinuationHistory` (stored input items must exist else 400 param `previous_response_id`
    `The selected previous_response_id is missing stored input items.`; head response fetched via
    `getStoredResponseOrThrow` -> 404 if vanished); `:346-439` output -> input conversion (message keeps
    role/status/phase and maps `output_text` to `{type:"output_text",text}`; `function_call` keeps call_id/name/
    namespace?/arguments/status; `custom_tool_call` cloned; `reasoning` only with `encrypted_content`, filters summary
    to string `text` as `summary_text`; `compaction` keeps id/encrypted_content; unknown output types omitted);
  - `:441-458` `normalizeNullableString`/`normalizeServiceTier` (`auto|default|flex|scale|priority` else null);
  - `:460-464` `createConversationRef`; `:466-496` `isConversationReference` (non-empty string or object with
    non-empty string `id`), `getConversationId` (`:477-`), `getInputItemId` (`:483-`; `id` string else `call_id` string).
- `state/responses-emulator-state.ts`: `:10-11` defaults `10_000` entries / `60_000` ms sweep; `:57-63` TTL resolution
  (`ttlSeconds ?? config`; non-finite or `<= 0` falls back to config; `Math.floor`); `:75-359` `createResponsesEmulatorState`:
  six maps (`responseRecords`, `conversationRecords`, `conversationHeadRecords`, `inputItemRecords`,
  `responseDeletionFlags`, `inputItemDeletionFlags`); `:96-110` lazy sweep timer started on first write, `unref()`,
  stopped on `clear()`; `:112-118` `totalEntries`; `:120-138` `pruneMap`/`readMap` (`expiresAt <= at` expires and read
  deletes); `:140-154` `writeMap` (cap enforcement only on a new key; clone on write), `:156-161` `deleteMapEntry`;
  `:163-197` deletion-flag helpers (`putDeletionFlag` `:163`, `readDeletionFlag` `:184`, `removeDeletionFlag` `:192`;
  `deletionMap` `:199-206`); `:208-253` `pruneExpiredRecords`, `evictOldestFromLargestMap` (largest map; earliest
  `expiresAt`, strictly less, insertion order tie), `enforceCapOnWrite` (prune, loop evict until below cap);
  `:255-359` returned API: `clear`, `pruneExpired`,
  `totalEntries`, `snapshot`, `setResponse` (removes response deletion flag; conversation/head writes when present),
  `getResponse` (deletion flag hides), `deleteResponse` (remove response + input items, write both deletion flags,
  clear conversation head when it equals the deleted id), `setConversation`, `getConversation`, `setConversationHead`,
  `getConversationHead`, `setInputItems` (removes input-items deletion flag), `getInputItems`, `getDeletionFlag`.
  Clone on read and write (`structuredClone`).
- `routes/responses/handler.ts`: `:41` emulator mode; `:54-55` `afterIngest` prepare substitution; `:60-66` bridge
  store rule only when emulator is off (`invalid_request_error` param `store` code `unsupported_responses_state`);
  `:128-161` effective input items = clone of the final post-transform `payload.input` when `shouldStore`
  (`Array.isArray ? structuredClone : []`), terminal observer then persist; `:139-151` decorate response with served
  model; `:172-361` 0008 transforms unchanged on the expanded payload.
- `routes/responses/resource-dispatcher.ts:28-85`: emulator dispatcher for retrieve/list/delete/input_tokens; input_tokens
  resolves the model with exact `resolveModelOrThrow(payload.model ?? '')` (`:37-41`; `lib/error.ts:142-148`) then
  `estimateEmulatorInputTokens`.
- `routes/responses/resource-handler.ts:37-191`: query validation always runs before dispatch (retrieve/list), including
  `stream=true` 400 `unsupported_streaming_retrieve`, `limit`/`order`; emulator dispatcher ignores retrieve params and
  delete query.
- `routes/responses/strategy.ts:40-177`: stream chunk parse: id stabilization first, then `mapResponse` on any object
  `response`, terminal response (completed/incomplete/failed) passed to `onTerminalResponse` after mapping;
  `:145-160` non-stream map then persist; `onStreamDone` does not persist.
- `routes/responses/chat-completions.ts:15-20` + `translator/responses/chat-to-responses.ts:728-735`: the Chat bridge
  applies `mapResponse` in `buildResponsesResult` and stream envelopes; `handler.ts:146-158` shares the same decoration
  and persistence for passthrough and bridge.
- `routes/responses/strategy-registry.ts:16-60`: passthrough vs chat-completions both consume `decorateResponse`,
  `onTerminalResponse`, `onStreamEndWithoutTerminal`.
- `state/account-runtime.ts:12-14,27,37,67-69,82,92,148`: per-account `responsesEmulator` state (legacy runtime shared by
  alias), cleared on runtime disposal.
- `lib/config.ts:46,49,91-92`: config keys/defaults; `state/config-store.ts:20-26`: `isEmulatorEnabled`/`getEmulatorTtlSeconds`;
  `lib/tokenizer.ts:157-159,330-333`: tokenizer from model capability (`|| 'o200k_base'`) and
  `JSON.stringify(effectiveInputItems)` count.
- Reference tests (`Q:/.tools/temp/ghc-proxy-ee0b3d56/tests/`): `responses-emulator.test.ts:56-430`
  (decorated/persisted create, filtered input items, streamed persistence and continuation, overload fallback target
  attempt input, store:false decorates but does not persist, exactly-once persistence, errors before upstream, delete,
  TTL, descending pagination, input_tokens continuation, state clone/head/expiry/cap/clear isolation),
  `responses-emulator-pagination-cursor.test.ts` (unknown vs known `after` cursor),
  `responses-emulator-state-clone.test.ts` (clone isolation both directions, setters return undefined).

**Repo map (base `462beb2c`; named anchors re-verified on merged branch `7d7ea413`):**

- `src/Ghcp/Features/WireSelection/WireSelector.cs:13-106`; `WireSelectionOptions.cs:8-10`.
- `src/Ghcp/Features/GhcpConfiguration/GhcpConfigKeyRegistry.cs:64,68,103,106`; `GhcpConfigFile.cs:55,71`
  (planned effective lines after each property: `:56`, `:73`);
  `GhcpRuntimeOptions.cs:59-95`; `StartCommand/StartCommand.cs:470-482`;
  `src/Ghcp/Hosting/GhcpApplication.cs:105-109,318-329`.
- `src/Ghcp/Kernel/Wire/ResponsesShapingOptions.cs:4-7`; `Kernel/ProxyErrors/ProxyErrorBody.cs:139-151`
  (`LocalRefusal` -> `invalid_request_error`; `InvalidRequest` 404 -> `not_found_error`).
- `src/Ghcp/Features/AccountRouting/AccountRuntime.cs:50`; `RoutedAccountStartup.cs:86-124,189-218`;
  `AccountRuntimeTable.cs:9-83`.
- `src/Ghcp/Features/GenerativePipeline/` (`GenerativePipelineRunner.cs` 459 lines, partial `.Planning.cs` 387,
  `.Streams.cs` 685, `.Fallback.cs` 121, `.Responses.cs` 136, `.Activity.cs` 161, `.Log.cs` 37, `.TranslatedChat.cs` 98;
  0015 adds a new `.Emulator.cs` partial rather than growing the main file);
  `ResponsesChatBridgeRequest.cs:22-86`;
  `ResponsesMessagesRequest.cs:24-130`; `ResponsesChatBridgeEncoded.cs`; `ResponsesMessagesEncoded.cs`.
- `src/Ghcp/Features/OpenAiResponsesProtocol/OpenAiResponsesAdapter.cs:9-66`;
  `OpenAiResponsesRequestValidator.Root.cs:20-96,173-182` (conversation schema, both-ids superRefine);
  `OpenAiResponsesRequestScanner.cs:20-260`; `OpenAiResponsesRequestDecoder.cs:12-60,180-270` (store rule is in the
  bridge request encoders, not the decoder; `item_reference` rejected at `Items.cs:321-326`; `background` bridge reject
  at `:230-237`); `OpenAiResponsesEcho.cs:8-62`; `OpenAiResponsesResponseEncoder.cs:266-437,451-475` (echo header);
  `OpenAiResponsesStreamEncoder.cs:77-100,147-150,460-580,726-770` (echo header, terminal envelope).
- `src/Ghcp/Features/CopilotResponsesWire/ResponsesStreamFramePipeline.cs:14-52`;
  `ResponsesStreamIdentityPatch.cs:14-104`; `ResponsesFrameScanner.cs:1-401`; `ResponsesTerminalObserver.cs:11-84`;
  `CopilotResponsesPatchPlan.cs:45-166`; `CopilotResponsesAdapter.cs`.
- `src/Ghcp/Features/ResponsesResources/ResponsesResourcesHandler.cs:22-398` (retrieve guard `:56`);
  `ResponsesResourceQuery.cs:35-222,317-366`.
- `src/Ghcp/Features/MessagesCountTokens/TokenizerBackend.cs`; `TokenizerEncoding.cs`; `TokenCounter.cs:34-42`;
  `MessagesCountTokensHandler.cs:170-190`.
- `src/Ghcp/Features/ModelResolution/ModelResolver.cs:23-59`; `ModelProfile.cs`; `CopilotModelCapabilities.cs:20-24`.
- `tests/Ghcp.CodecTests/`: `ResponsesTestKit.cs`, `WireSelectorTests.cs`, `ThreeByThreeMatrixTests.cs`,
  `CrossWireSelectionConfigTests.cs`, `BridgeSelectionConfigTests.cs`, `ResponsesConfigTests.cs`,
  `GhcpConfigResilienceTests.cs:93-102,188-264`, `GhcpOptionsResolverTests.cs:217-224`,
  `CrossWireThresholdsTests.cs`, `CrossWireProvenanceTests.cs`, `CrossWireMutationPlanTests.cs`,
  `CrossWireMatrixCoverageTests.cs`, `CodecTestTimeoutPolicyTests.cs:19-60`, `DeltaIds.cs`.
- `tests/Ghcp.HostTests/`: `HostFixture.cs:85-129,177-237`; `ResponsesParityTests.cs:22-735`;
  `ResponsesResourcesTests.cs`; `ResponsesChatBridgeParityTests.cs`; `ResponsesChatBridgeConfigTests.cs:184-216`;
  `RoutedHostApp.cs:56-83`; `MultiAccountIsolationTests.cs`; `HostTestTimeoutPolicyTests.cs:19-47`;
  `SecretHygieneTests.cs`.
- `tests/Ghcp.HostTests/Fixtures/ResponsesChatBridge/` (emulator-off store-rule fixtures stay byte-identical);
  `tests/Ghcp.HostTests/Fixtures/ResponsesResources/`; `tests/Ghcp.CodecTests/Fixtures/ResponsesChatBridge/`.
- `.harness/NamingGuard.fs:245-255`; `.harness/Smoke.fs:525-700`; `.harness/SmokeChat.fs:445-540`;
  `.harness/All.fsx:78`; `.harness/Ghcp.Harness.fsproj:91`; `.github/workflows/ci.yml:219-222` (0016a capture);
  `.harness/slice-dependencies.txt`; `.harness/loc-ratchet.txt` (empty; files > 800 must not be added or grown).

## Scope

### A. Config, options, slice and per-runtime state

**Config keys (both `config.json` only; no CLI flag and no env var, matching ghc-proxy).**
- `responsesOfficialEmulator`: boolean, **default false**. Change `GhcpConfigKeyRegistry.cs:103` to
  `AppliedInThisBuild: true` (owner stays `"0015"`); add
  `GhcpConfigFile.EffectiveResponsesOfficialEmulator => ResponsesOfficialEmulator ?? false` immediately after the
  `ResponsesOfficialEmulator` property at `GhcpConfigFile.cs:55` (new line `:56`; same patterned style as
  `EffectiveUseFunctionApplyPatch` at `:28`):
  `public bool EffectiveResponsesOfficialEmulator => ResponsesOfficialEmulator ?? false;` — the one production default line.
- `responsesOfficialEmulatorTtlSeconds`: positive integer (`ConfigJson.Number(value, 1, int.MaxValue, ...)` already at
  `GhcpConfigKeyRegistry.cs:106`), **default 14400** (4 h). Change its registry row to `AppliedInThisBuild: true`
  (owner stays `"0015"`); add
  `GhcpConfigFile.EffectiveResponsesOfficialEmulatorTtlSeconds => ResponsesOfficialEmulatorTtlSeconds ?? 14400`
  immediately after the `ResponsesOfficialEmulatorTtlSeconds` property (current base `GhcpConfigFile.cs:71`; shifts to
  `:72` after the boolean effective line is inserted at `:56`, so the new TTL effective line lands at `:73`) — the one
  production default line.
- `GhcpRuntimeOptions`: `public bool ResponsesOfficialEmulator { get; init; }` (default false) and
  `public int ResponsesOfficialEmulatorTtlSeconds { get; init; } = 14400;`. `StartCommand` maps both from
  `options.File.Effective...` alongside `:473-475`. `ResponsesShapingOptions` becomes
  `public sealed record ResponsesShapingOptions(bool UseFunctionApplyPatch, bool ResponsesChatCompletionsFallback = false,
  bool CrossWireReach = true, bool ResponsesOfficialEmulator = false);` existing 3-arg callers compile unchanged;
  `src/Ghcp/Hosting/GhcpApplication.cs:105-109` passes `options.ResponsesOfficialEmulator`. Config resilience/pending
  behavior is unchanged: invalid fields warn and use defaults; both keys disappear from pending warnings once applied.
  Current merged base `7d7ea413` already names `responsesOfficialEmulator (0015)` in all three pending-key tests
  (`GhcpConfigResilienceTests.PendingKeysAreListedOnceWithTheirGoals` `:93-102`,
  `GhcpOptionsResolverTests.PendingKeysWarnOnce` `:217-224`, `ConfigCommandTests.PendingKeysPrintOneWarningNamingAllOfThem`
  `:146-156`; 0011b H6-H8 landed in #51). Since both 0015 rows flip applied, apply the mandatory Section H1 re-pin
  (fixtures gain the `m365` object and expect `m365 (0019b)` while 0019b core PR #54 is unmerged) and record the chosen
  key in evidence.

**New slice `ResponsesEmulator` (`src/Ghcp/Features/ResponsesEmulator/`; the folder is already listed in
`slice-map.md:117` and the tokenizer consumer row in `aot-and-dependencies.md:29`).**
- `ResponsesEmulatorState` (one type in `ResponsesEmulatorState.cs`; per-runtime instance, thread-safe under one lock):
  six ordered maps mirroring the reference (`responses`, `conversations`, `conversationHeads`, `inputItems`,
  `responseDeletionFlags`, `inputItemDeletionFlags`), each entry `{ExpiresAtMs: long, Value: cloned JSON bytes/node}`.
  Settings: `MaxTotalEntries = 10_000` (overridable for tests), configured TTL seconds, 60 s sweep period, injected
  `TimeProvider`. Monotonic ordering semantics: every map preserves insertion order; updating an existing key keeps its
  position; delete + re-add appends. TTL: `resolveTtlSeconds(perWriteTtl)` = per-write value when finite numeric and
  > 0, else configured TTL, floored to whole seconds; `ExpiresAtMs = nowMs + ttlSeconds * 1000` where `nowMs =
  TimeProvider.GetUtcNow().ToUnixTimeMilliseconds()`. An entry is expired when `ExpiresAtMs <= nowMs`; `Read` returns
  undefined (deleting it); read/write paths and `Snapshot` prune every expired entry in all six maps. Cap enforcement runs before
  inserting a **new** key (never for an update to an existing key): if total entries >= cap, prune expired, then while
  total >= cap evict the entry with the smallest `ExpiresAtMs` from the currently largest map (ties: map declaration
  order above, then insertion order; strict `<` keeps the first encountered). Writes clone the value; reads return a deep
  clone; callers can never mutate stored state. `SetResponse(response)`: removes the response deletion flag; when
  `response.conversation` is present writes conversation and conversation head = response id; writes response.
  `DeleteResponse(id)`: removes response and input-items entries, adds both deletion flags, clears the conversation
  head only when it equals `id` (and returns `{id, object:"response.deleted", deleted:true}`). `GetResponse`/
  `GetInputItems` return undefined while the respective deletion flag is live. `SetInputItems` removes the input-items
  deletion flag. `Snapshot(now?)` prunes expired and returns the six counts (`responses`, `conversations`,
  `conversationHeads`, `inputItems`, `deletions` = both flag maps). `Clear()` empties all six maps and stops the sweep
  timer; the next write re-arms it. The sweep timer is created lazily on the first write (`writeMap`/`putDeletionFlag`
  path) with due time and period 60 s using `TimeProvider.CreateTimer`; it prunes expired entries under the lock; `Clear()`
  and `Dispose()` dispose it; no timer exists before the first write or while the emulator is disabled/state is null.
  `State` holds no logger and never writes to disk.
- `ResponsesEmulatorSettings` (record: `TtlSeconds`, `MaxTotalEntries`, `SweepInterval`, `TimeProvider`);
  `GhcpApplication`/`RoutedAccountStartup` build it from `GhcpRuntimeOptions`; state is created only when enabled
  (disabled -> `AccountRuntime.ResponsesEmulator` stays `null`).
- `ResponsesEmulatorRequests` (or equivalently named static seam; behavior pinned): prepare, continuation resolution,
  output→input conversion, decoration, effective-input extraction.
  - `Prepare(root, state)` -> `ResponsesEmulatorPreparedRequest`:
    - reject `background === true` (validated boolean; null/absent false) with 400 `invalid_request_error`, param
      `background`, code `unsupported_background_mode`, message
      `background mode is not supported by the responses official emulator.`;
    - normalize `input` (string -> `[{"type":"message","role":"user","content":<string>}]`; array -> deep clone;
      absent/null -> `[]`; deep clone preserves item key order and values);
    - resolve continuation: `previous_response_id` non-empty string looks up stored response else 400
      `invalid_request_error`, param `previous_response_id`, message `The selected previous_response_id could not be resolved.`
      (no code); `conversation` reference (non-empty string or object with non-empty string `id`) looks up stored
      conversation else 400 param `conversation` message `The selected conversation could not be resolved.`; when both
      a resolved previous response (with conversation) and a requested conversation exist with different ids -> 400
      param `previous_response_id` message `The selected previous_response_id does not belong to the selected
      conversation.` (validator rejects both truthy at HTTP before this; direct seam test covers it); no conversation
      reference -> previous response's conversation; continuation source id = previous response id else conversation
      head (missing head -> 400 param `conversation` message `The selected conversation could not be resolved.`);
      history = stored input items of the source response (missing -> 400 param `previous_response_id` message
      `The selected previous_response_id is missing stored input items.`; the source response itself fetched as a
      stored response -> 404 `invalid_request_error` `No response found with id '<id>'.` if it vanished) followed by
      the source response's output converted to input items; fresh conversation when none resolved:
      `{"id":"conv_<32 lowercase hex>"}`; `shouldStore = store ?? true` (absent or null -> true, only JSON false -> false);
      `previousResponseId = previousResponse?.id ?? null`;
    - build expanded upstream body: all original keys preserved except `background`, `conversation`,
      `previous_response_id`, `store` removed (keys absent, not null), and `input` replaced with
      `[...continuationHistory, ...normalizedCurrentInput]` (an array even when both are empty); capture decoration
      inputs from the original payload: `truncation` (original JSON value or null), `user` (string or null),
      `service_tier` (one of `auto|default|flex|scale|priority` else null), `store` = shouldStore,
      `previous_response_id` = previousResponseId, `conversation` = resolved or fresh conversation.
  - Output→input conversion (stored output item -> input item, order preserved, unknown output types omitted):
    `message` -> `{type:"message", role, status, phase? (only when present truthy), content: (content ?? []).map(c =>
    c.type === "output_text" && typeof c.text === "string" ? {type:"output_text",text:c.text} : clone(c))}`;
    `function_call` -> `{type:"function_call", call_id, name, namespace? (string), arguments, status?}`;
    `custom_tool_call` -> full clone; `reasoning` -> only when `encrypted_content` is truthy, then
    `{id?, type:"reasoning", summary:[{type:"summary_text", text} ... for summary entries with string text],
    encrypted_content}`; `compaction` -> `{id, type:"compaction", encrypted_content}`.
  - Decoration (`ResponsesResponseDecoration`, owned by `OpenAiResponsesProtocol` next to `OpenAiResponsesEcho` and
    consumed by `ResponsesEmulator`, `CopilotResponsesWire`, `GenerativePipeline`; fields: `Model` (served/resolved
    model id), `PreviousResponseId` (string or null), `Conversation` (`{id}` object), `Truncation` (raw JSON or null),
    `Store` (bool), `User` (string or null), `ServiceTier` (string or null)): applied to every Responses response object
    written to the client (non-stream body and every streamed frame carrying an object `response`): overwrite/add the
    seven fields while preserving all other response fields; `model` = served attempt's resolved model id (primary
    resolved model, or the fallback target's resolved model when overload fallback served); frames without an object
    `response` are untouched. Decoration values are sticky for the request (fresh conversation id generated once).
  - Effective input items: for the native Responses wire, the final `input` array of the upstream request body actually
    encoded/dispatched for the attempt that served (after 0008/0011 request ops; `[]` when absent/not an array); for
    the Chat/Messages translated cells, the emulator-expanded `input` after the 0008 op-1 marker-strip/emptied-removal
    rule only (no item filter, no phase strip — the reference returns before those policies; `item_reference` stays the
    bridge 400). Fallback attempts take the served attempt's own effective input.
  - Persistence (`Persist(state, decoratedResponse, effectiveInputItems)` when `shouldStore`): store the decorated
    response (with served model and stabilized id), conversation entry and conversation head = response id when the
    response carries `conversation`, and the effective input items under response id; exactly once per create request
    on the terminal response (non-stream 2xx JSON body after parse/decoration; stream terminal
    `response.completed|incomplete|failed` after decoration/id stabilization). Not persisted: upstream HTTP errors,
    non-JSON 2xx local 500, `stream:true` + JSON-body empty 200, stream EOF without terminal, client abort before a
    terminal, requests rejected before dispatch, `store:false` creates (decorated only), and any failed source attempt
    before an overload fallback.
- `ResponsesEmulatorResources` (static seam over state + query): local retrieve/input_items/delete/input_tokens.
  - Retrieve: return stored response as JSON (200, `application/json`); missing/expired/deleted -> 404
    `invalid_request_error` (no param/code) message `No response found with id '<id>'.` (use
    `ProxyErrorKind.LocalRefusal` with status 404 so `ProxyErrorBody.TypeFor` writes `invalid_request_error`, not
    `not_found_error`; do not add a new `ProxyErrorKind`). Retrieve ignores `include`/`starting_after`/
    `include_obfuscation`/`stream=false` after the existing query validation.
  - List input items: stored items (clone); `order=desc` reverses before cursor slicing; `after` finds the first item in
    the ordered list whose id (`item.id` string if present, else `item.call_id` string) equals the cursor — a known
    cursor slices after it, an unknown cursor returns `{object:"list",data:[],first_id:null,last_id:null,has_more:false}`;
    `limit` slices the first N (default all); envelope `{object:"list",data,first_id,last_id,has_more}` with ids from the
    same id-or-call_id rule and `has_more = limited.Count < ordered.Count` after cursor slicing; missing/expired/deleted
    -> 404 `invalid_request_error` message `No response input items found for id '<id>'.`; `include` ignored.
  - Delete: require stored response (404 as retrieve), delete state and return `{id, object:"response.deleted",
    deleted:true}` 200 `application/json`; query parameters ignored.
  - Input tokens: exact catalog model lookup by `payload.model ?? ""` through `runtime.Catalog.FindById(...)` in the
    `ResponsesEmulator` slice (`ModelCatalog.FindById`, which matches the exact catalog id only — no dash/dot
    normalization, no resolver/family fallback, no endpoint check; absent/unknown -> 400 `invalid_request_error`, param
    `model`, message
    `The selected model could not be resolved.`), then background reject (same 400 as prepare), continuation resolution
    on `previous_response_id`/`conversation` with the same errors, effective items = history + normalized current input,
    count = `TokenizerBackend.Count(JsJsonWriter.Stringify(effectiveItemsArray))` (property order preserved, JS escaping
    and number bytes via `Kernel/JsJson`); encoding = the found `CopilotModel`'s `capabilities.tokenizer` (`cl100k_base` ->
    cl100k; `o200k_base`, absent or unknown -> o200k; legacy `p50k_base`/`p50k_edit`/`r50k_base` -> o200k, delta
    `tokenizer`); return `{object:"response.input_tokens",input_tokens:N}` 200 `application/json`; no upstream call, no
    admission slot, no retry, no diagnostic headers; marker stripping is already part of the counted payload (the
    current input is marker-stripped before normalization, history is already stripped when stored).

**Config/runtime wiring.** One shared `RoutedAccountStartup.CreateEmulator(options, timeProvider)` builds
`new ResponsesEmulatorState(...)` per runtime when `options.ResponsesOfficialEmulator` is true and is assigned to
`AccountRuntime.ResponsesEmulator` (typed `ResponsesEmulatorState?`; slice edge `AccountRouting -> ResponsesEmulator`)
by startup (`BuildLegacyAsync`/`BuildRuntime`/`BuildM365Runtime`) and dashboard device authentication
(`DeviceAuthenticationFlow.BuildRuntime`). Disabled -> null. `GhcpApplication` registers the extended
`ResponsesShapingOptions` and, on application stop, calls `Dispose()`/`Clear()` on every runtime's emulator state so
sweep timers do not outlive the host. `AccountRegistry.RemoveAccountAsync` disposes the removed runtime's emulator
state after the removal commits (in cleanup), stopping its sweep timer and clearing its entries. Old runtime objects
stay alive for in-flight requests as 0013a requires. No emulator state is shared between accounts; replacing a runtime
does not leak old state to another account.

### B. Selection, create pipeline and resource integration

**Wire selection.** `WireSelectionOptions` becomes
`public readonly record struct WireSelectionOptions(bool ResponsesChatCompletionsFallback = false, bool DisableCrossWireReach = false, bool ResponsesEmulator = false);`
(trailing default member; existing positional/named 2- and 3-arg callers and `default(T)` keep the pre-0015 behavior).
`WireSelector.SelectResponses`: unresolved model 400; model advertising `/responses` -> `PassthroughDecision(Tier:
options.ResponsesEmulator ? Translated : PassthroughPatched, ClientProtocol.OpenAiResponses, UpstreamWire.CopilotResponses)`;
bridge (`ResponsesChatCompletionsFallback && /chat/completions`) and Messages (`!DisableCrossWireReach && /v1/messages`)
branches unchanged (already `Translated`); otherwise 400. So with the emulator on, every native Responses create is the
`translated` tier wire `CopilotResponses` (canonical-ir section 5), while a translated bridge/messages selection keeps
its wire/tier; with the emulator off every selection is byte-for-byte the current ladder. The runner builds
`new WireSelectionOptions(_responsesChatCompletionsFallback, DisableCrossWireReach: !_crossWireReach,
ResponsesEmulator: _responsesOfficialEmulator)` in `ValidateRequest`, `Prepare`, `FindFallbackTarget` and fallback
prepare (through the existing `Fallback.cs:44-45` options variable). `OverloadFallbackEligibility` wire checks are
unchanged (the emulator bit never changes the wire).

**Create flow (emulator on, Responses client).** Order after the existing syntax/guard/schema validation, mirroring
`handler.ts`:
1. Capture the current runtime and its `ResponsesEmulatorState?`. If enabled (state present and
   `_responsesOfficialEmulator`), call `Prepare` on the validated root **before model resolution** (so background and
   unknown continuation ids reject before the model/endpoint checks and send nothing upstream); a prepare error is a
   400/404 local error in the OpenAI envelope via the existing runner terminal mapping (no upstream call).
2. Rescan the expanded body without re-validation (`OpenAiResponsesAdapter` exposes a rescan/seam over
   `OpenAiResponsesRequestValidator.ParseSyntax`/`JsonRewriteParser` + `OpenAiResponsesRequestScanner.Scan`, hadBom
   false) and replace the request facts/body with the expanded facts/bytes (`GenerationRequest with { Facts =
   expandedFacts, ProtocolFacts = expandedFacts, Body = expandedBody }`); the original body stays in the lease and is
   not mutated. The scanner sees the expanded input, so marker strip (op 1), item filter (op 5), remote image (op 6),
   phase count (op 8), tool facts, `StoreChanged` (true because `store` is absent -> op 4 records
   `responses.store_disabled`) describe the request actually sent. The original payload values captured by `Prepare`
   feed decoration only.
3. Model resolution and selection as today with the emulator option; a translated bridge/Messages plan calls
   `ResponsesChatBridgeRequest.Encode` / `ResponsesMessagesRequest.Encode` with an `emulatorPrepared: true` flag that
   skips the stateless `store === false` 400 (store absent/null/true/false all accepted; emulator-prep already removed
   `conversation`, `previous_response_id`, `background` and `store`) while keeping the `item_reference` and other
   bridge rejections and all emulator-off behavior identical. A native Responses plan builds the normal 0008 ops on the
   expanded facts (marker strip/filter/phase/effort/etc.), and the emulator plan context (decoration, state, shouldStore,
   effective-input rule) is attached to the `GenerationPlan`.
4. Dispatch through the existing dispatcher/queue/timeout/retry path (unchanged). On a terminal 529 fallback, the
   target attempt is re-prepared with the same emulator context (same conversation/previous-response decoration),
   selection options with emulator on, and its own effective input; only the attempt that serves persists (target
   resolved model in decoration/storage).
5. Response writing:
   - Native `CopilotResponses` non-stream: parse the 2xx JSON body (existing parse); apply decoration to the response
     object (`model` = served resolved model + six fields); serialize the decorated body, write it with 200
     `application/json`; persist the decorated response + effective input when `shouldStore`; keep
     `ResponsibilitiesTerminalObserver.ObserveNonStream` (failed status still returns `PatchTerminal.ResponseFailed`).
   - Native `CopilotResponses` stream: extend `ResponsesStreamFramePipeline` with an optional decoration + terminal
     callback; after the existing single-parse identity patch, decorate any object `response` (including
     `response.created`/`in_progress`/item events/terminal); unchanged frames without `response` stay untouched; on a
     terminal event invoke the terminal callback with the decorated/stabilized terminal response to persist once;
     `Complete(...)` terminal observation unchanged (`response_failed` / `response_stream_eof`). Emulator-mode frames
     compare canonical JSON; the existing `responses-response-bytes` delta covers their serialization.
   - Chat bridge (`TranslatedResponsesBridge`) and Messages cell (`TranslatedResponsesMessages`): pass the decoration
     into `OpenAiResponsesResponseEncoder.Encode` / `OpenAiResponsesStreamEncoder` (new trailing optional decoration and
     terminal callback parameters; defaults keep every 0009/0010a/0010b byte identical). The encoders write the seven
     decoration fields on every response envelope instead of the echo values for those fields (the echoed request
     fields are empty because emulator prep removed them) and invoke the terminal callback with the finalized
     decorated response JSON bytes; the runner persists that response + effective input once when `shouldStore`.
     Non-stream and stream bridge responses carry the same decoration/continuation fields as native responses.
   - No emulator decoration/persistence when the emulator is off; all 0008/0010a/0010b paths keep their bytes/effects.

**Resource routes (emulator on).** `ResponsesResourcesHandler` reads the captured runtime's `ResponsesEmulator` state;
when present (emulator enabled):
- `POST /responses/input_tokens` and `/v1/...`: after syntax parse, guard acquire, and `input_tokens` schema validation
  (unchanged), call the local estimator and write 200 `application/json`; zero upstream dispatch (no admission slot,
  no retry, no diagnostic headers).
- `GET /responses/{id}` and `/v1/...`: guard, response-id resolution (`ResolveResponseId` unchanged, including raw
  percent-encoded id decode and 400 `Response id is required.`), existing retrieve query validation (unchanged 400s
  including `stream=true` `unsupported_streaming_retrieve`), then local retrieve; missing/expired -> local 404 body.
- `GET /responses/{id}/input_items` and `/v1/...`: same guard/id/query validation (`limit` 1..100, `order`
  asc|desc, `include`), then local list.
- `DELETE /responses/{id}` and `/v1/...`: guard, id resolution, local delete.
- Errors are written through the existing `OpenAiErrorEncoder` (OpenAI envelope, 404 type `invalid_request_error` as
  pinned above); success writes `application/json` and 200. Guard (`AcquireGuardAsync`) still runs for every resource
  route (0012's guarded-route rule; manual/rate-limit behavior unchanged). Emulator off: the current forwarding code
  path (`UpstreamRetryClass.EffectFree` for input_tokens/retrieve/input_items, `None` for delete, diagnostic header
  copying) is unchanged and no local state is read.

**Interactions pinned.**
- **0010a bridge:** emulator on accepts `store` absent/null/true/false and resolves `conversation`/`previous_response_id`
  before translation; emulator off keeps the 400 `store` rule and `unsupported_responses_state` for conversation/
  previous-response-id (`ResponsesChatBridge` fixtures `store-absent`, `store-null`, `store-true`, `conversation`,
  `previous-response-id` stay green unchanged).
- **0010b Responses -> Messages cell:** same store-rule/decoration/persistence behavior; `unsupported_background`/
  `item_reference`/other bridge rejections remain; the 0010b conditional note ("store:true accepted when the emulator is
  enabled; 400 only with the emulator absent") is now realized by the emulator-prepared path; `store-not-false-400`
  fixtures remain emulator-off and green.
- **0012 admission:** local resource routes do no admission/retry/cooldown work; create remains `Capacity` retries
  through the queue with the recovery budget, overload fallback and shared deadline; fallback persistence covers only
  the served attempt; local 529/504 errors produce no persistence; 0008's resource retry classes remain when emulator
  is off.
- **0013a/0013b:** emulator state lives on `AccountRuntime`, so routed accounts are isolated and runtime replacement
  does not share state; legacy mode owns one runtime.
- **0016a (merged PR #48, not a prerequisite):** the emulator create path is a translated-tier request and continues to
  publish `PatchOutcome.Terminal`; it adds no new request-activity fields and never puts prompts/bodies in activity or
  logs. Emulator state is separate in-memory state (see Security below).
- **0011a/0011b/0011c (merged #50/#51/#52, not prerequisites):** 0011a model routing runs before selection; 0011b
  parameter/context filters run over the expanded payload inside the existing op slots and effective input items are
  extracted from the final encoded body, so an input-removing filter is reflected automatically; 0011c cross-wire
  overload fallback composes with the served-attempt persistence rule (only the attempt that serves persists).
- **0007d tokenizer:** reuse `TokenizerBackend`/`TokenCounter.SelectEncoding` unchanged; legacy-encoding counts follow
  the `tokenizer` delta (o200k fallback). No edit to `MessagesCountTokens` sources.

**State/error/logging/security semantics.**
- Error/status table (OpenAI envelope, all emulator-local errors, no upstream call; 404 bodies carry no `param`/`code`):

| Situation | Status | `type` | `param` | `code` | Message |
|---|---|---|---|---|---|
| `background:true` (create or input_tokens, emulator on) | 400 | `invalid_request_error` | `background` | `unsupported_background_mode` | `background mode is not supported by the responses official emulator.` |
| unknown/expired `previous_response_id` | 400 | `invalid_request_error` | `previous_response_id` | - | `The selected previous_response_id could not be resolved.` |
| unknown/expired `conversation` or missing conversation head | 400 | `invalid_request_error` | `conversation` | - | `The selected conversation could not be resolved.` |
| previous response conversation differs from requested conversation | 400 | `invalid_request_error` | `previous_response_id` | - | `The selected previous_response_id does not belong to the selected conversation.` |
| continuation source response has no stored input items | 400 | `invalid_request_error` | `previous_response_id` | - | `The selected previous_response_id is missing stored input items.` |
| continuation source response vanished (inconsistent state) | 404 | `invalid_request_error` | - | - | `No response found with id '<id>'.` |
| retrieve/delete missing, expired or deleted id | 404 | `invalid_request_error` | - | - | `No response found with id '<id>'.` |
| list input items missing, expired or deleted id | 404 | `invalid_request_error` | - | - | `No response input items found for id '<id>'.` |
| input_tokens model absent/unknown (exact lookup only) | 400 | `invalid_request_error` | `model` | - | `The selected model could not be resolved.` |
| input_tokens background/continuation errors | as above | as above | as above | as above | as above |

- Existing 400s still win first: malformed/duplicate JSON, validation issues (`previous_response_id` + `conversation`
  superRefine, `top_k`, undeclared tool_choice, bad `conversation` shape, `model` rules), and resource query 400s.
- Memory: hard cap 10,000 total entries across the six maps (entry count, not bytes — same as the reference; request
  bodies are bounded by Kestrel's 32 MB JSON cap and stored input/response bodies by request/upstream size; TTL default
  14,400 s bounds age); 60 s lazy sweep plus write-time prune; per-runtime isolation; `Clear`/`Dispose` release all
  entries and stop the timer. No disk persistence (out of scope: state does not survive restart).
- Logging/metrics: emulator adds no log lines and no logger dependency; it never logs or stores tokens, prompts, tool
  arguments or bodies in logs/activity — the only place bodies live is the bounded in-memory emulator state (same
  process, loopback-bound routes, same trust boundary as the client's own requests). No new effect names; existing
  0008/0010a/0010b effects still apply (with emulator on, a create without `store` records
  `responses.store_disabled` because the expanded upstream payload has no `store` key; filtered inputs record
  `responses.input_items_filtered:<n>`; marker/phase/effort effects as scanned on the expanded payload).
- `store:false` response: decorated with a fresh `conversation` and `store:false`, but no state (response,
  conversation, head, items) is written; subsequent retrieve/input_items for that id return 404; a continuation using
  that unstored conversation id returns 400 `conversation` could not be resolved.
- Continuation across cells shares one per-runtime state: a response created via the native wire or a bridge cell can be
  continued with `previous_response_id`/`conversation` on another cell (the stored decorated response's output items
  are converted for history). Conversation head advances to the newest terminal response of that conversation.

### C. Codec fixtures, suites and tables (`tests/Ghcp.CodecTests/Fixtures/ResponsesEmulator/`)

Root `tests/Ghcp.CodecTests/Fixtures/ResponsesEmulator/` (mirrors the new slice; no NamingGuard allowlist entry).
Files: `prepare-cases.json` (24 input case rows), `decorate-cases.json` (14 rows), `resource-cases.json` (13 rows),
`input-tokens-cases.json` (12 rows), plus the generated `prepare.oracle.json`, `decorate.oracle.json`,
`resource.oracle.json`, `input-tokens.oracle.json`, and the probe manifests/oracles. The reference generator drives the
pinned ghc-proxy modules (`createResponsesEmulatorState`, `prepareEmulatorRequest`, `decorateStoredResponse`,
`persistEmulatorResponse`, `listStoredInputItemsOrThrow`, `deleteStoredResponseOrThrow`, `estimateEmulatorInputTokens`
with `setSystemTime` for TTL/clock cases) and records every expected output; conversation ids are asserted structurally
(`conv_` + 32 lowercase hex) where the reference generates a UUID. Each case row's expected output/error/state is
compared canonically; multi-subcase rows assert every subcase.

**Prepare rows (24; `ResponsesEmulatorPrepareTests.PrepareCaseMatchesReference(<case>)`)** — input normalization,
continuation, output conversion as history, upstream rewrite and error rows:

| # | Case | Expectation |
|---|---|---|
| 1 | `string-input-normalized` | string input -> `input:[{type:"message",role:"user",content:<string>}]` upstream; decoration inputs captured |
| 2 | `array-input-cloned` | array input cloned in order with keys/values intact |
| 3 | `absent-input-empty-array` | no `input` key -> upstream `input: []` |
| 4 | `null-input-empty-array` | `input: null` -> upstream `input: []` |
| 5 | `store-absent-defaults-true` | absent `store` -> `shouldStore:true`, upstream `store` absent |
| 6 | `store-false-keeps-false` | `store:false` -> `shouldStore:false`, upstream `store` absent, decoration `store:false` |
| 7 | `store-true-keeps-true` | `store:true` -> `shouldStore:true`, upstream `store` absent |
| 8 | `continuation-previous-response-id` | stored response + items seeded; `previous_response_id` -> upstream input = stored items + converted output + current; `previousResponseId` = source id; conversation reused; stored inputs must be in `input_items` order |
| 9 | `continuation-conversation-head` | `conversation` reference -> history from head response; `previousResponseId:null`; conversation reused |
| 10 | `history-preserves-message-phase` | stored output message with `phase:"commentary"` appears in expanded input with `phase` and `{type:"output_text",text}` content |
| 11 | `history-converts-function-call` | stored output `function_call` (call_id/name/namespace/arguments/status) -> input item with same fields (namespace only when string) |
| 12 | `history-converts-custom-tool-call` | stored output `custom_tool_call` cloned whole |
| 13 | `history-keeps-reasoning-with-encrypted-content` | stored reasoning with non-empty `encrypted_content` -> input reasoning with id, summary `summary_text` entries and encrypted_content |
| 14 | `history-drops-reasoning-without-encrypted-content` | reasoning without/empty `encrypted_content` omitted |
| 15 | `history-converts-compaction` | output compaction -> `{id,type:"compaction",encrypted_content}` |
| 16 | `history-omits-unknown-output-types` | other output item types omitted; order of known items preserved |
| 17 | `upstream-removes-state-fields` | original `background`/`conversation`/`previous_response_id`/`store` all absent in expanded upstream payload; other keys preserved |
| 18 | `error-background-true` | 400 `invalid_request_error`, `param:"background"`, `code:"unsupported_background_mode"`, message pinned |
| 19 | `error-unknown-previous-response-id` | 400 `invalid_request_error`, `param:"previous_response_id"`, message pinned, no code |
| 20 | `error-unknown-conversation` | 400 `invalid_request_error`, `param:"conversation"`, message pinned, no code |
| 21 | `error-conversation-without-head` | stored conversation with no head -> 400 `param:"conversation"` message pinned |
| 22 | `error-previous-not-in-conversation` | stored response conversation A + existing conversation B -> 400 `param:"previous_response_id"` message pinned |
| 23 | `error-missing-stored-input-items` | stored source response without items -> 400 `param:"previous_response_id"` message pinned |
| 24 | `conversation-empty-string-treated-absent` | `conversation:""` is not a reference: falls back to previous response's conversation or fresh conversation |

Additional method `FreshConversationIdHasConvPrefixAnd32Hex` (parameterless) asserts the generated conversation object is
`{"id":"conv_<32 lowercase hex>"}` and stable across the response decoration (class count 25).

**Decorate rows (14; `ResponsesEmulatorDecorateTests.CaseMatchesReference(<case>)`)** — decoration fields, output
conversion for persistence (via prepare + persist) and state effects:

| # | Case | Expectation |
|---|---|---|
| 1 | `decorate-all-fields` | response gets `model` = served resolved model, `previous_response_id`, `conversation`, `truncation`, `store`, `user`, normalized `service_tier`; other upstream fields preserved |
| 2 | `decorate-defaults-to-null` | absent previous/truncation/user/service_tier -> `null`; absent store -> `true`; conversation `{id}`; model set |
| 3 | `decorate-nonstring-user-becomes-null` | non-string `user` -> `null`; empty string preserved |
| 4 | `decorate-valid-service-tier` | `priority` (and the other four valid values) kept |
| 5 | `decorate-invalid-service-tier-becomes-null` | unknown/other value -> `null` |
| 6 | `decorate-preserves-other-fields-and-clones` | mutating the source response after decoration does not change the decorated copy; id/output/status/usage kept |
| 7 | `output-message-phase-and-output-text-conversion` | message output (role/status/phase, output_text + non-text content clone) converts as pinned |
| 8 | `output-function-call-namespace-conversion` | function_call keeps namespace string, drops non-string namespace, keeps arguments/status |
| 9 | `output-custom-tool-call-cloned` | custom_tool_call output cloned whole |
| 10 | `output-reasoning-encrypted-only` | reasoning summary filtered to string `text`, type forced `summary_text`, encrypted_content kept; summary-less entries filtered |
| 11 | `output-compaction-and-unknown-omitted` | compaction converted; unknown output types omitted |
| 12 | `persist-stores-response-conversation-head-and-input-items` | store true: response, conversation, conversation head = response id and input items stored; snapshot counts exact |
| 13 | `persist-same-id-replaces-and-clears-deletion-flags` | delete id then create same id: deletion flags cleared for response/input_items; new response/items visible; conversation head/latest |
| 14 | `persist-advances-conversation-head` | second response in same conversation updates head; deleting a non-head response leaves the head |

**Resource rows (13; `ResponsesEmulatorResourcesTests.CaseMatchesReference(<case>)`)** — state seeded, operation run,
response/error/state compared:

| # | Case | Expectation |
|---|---|---|
| 1 | `retrieve-stored-response` | stored response returned 200 `application/json`; deep clone |
| 2 | `retrieve-unknown-404-message` | 404 `invalid_request_error` message `No response found with id '<id>'.`, no param/code |
| 3 | `retrieve-expired-404-message` | after clock passes TTL+1 ms same 404; entry deleted |
| 4 | `input-items-default-envelope-and-ids` | default order lists all, `object:"list"`, `first_id`/`last_id` from item `id`/`call_id`, `has_more:false` |
| 5 | `input-items-desc-reverses-before-paging` | `order=desc` reverses before limit/cursor |
| 6 | `input-items-after-known-cursor` | cursor item found -> items after it |
| 7 | `input-items-after-unknown-cursor-empty-page` | unknown `after` -> empty data, `first_id`/`last_id` null, `has_more:false` (no repeat loop) |
| 8 | `input-items-after-matches-call-id` | item without `id` matches cursor by `call_id`; ids from `call_id` |
| 9 | `input-items-limit-and-has-more` | limit slices; `has_more` true when more remain; `limit` over remaining false |
| 10 | `input-items-missing-404-message` | 404 `invalid_request_error` `No response input items found for id '<id>'.` |
| 11 | `delete-returns-deleted-removes-state` | 200 `{id,object:"response.deleted",deleted:true}`; response/items gone; later 404s |
| 12 | `delete-unknown-404-message` | unknown id -> 404 `No response found with id '<id>'.`; no flags written |
| 13 | `delete-clears-head-and-flags-block-reads` | deleting head clears conversation head; both deletion flags hide reads and expire at TTL; conversation remains; non-head delete keeps head |

**Input-tokens rows (12; `ResponsesEmulatorInputTokensTests.CaseMatchesReference(<case>)`)** — expected
`{object:"response.input_tokens", input_tokens:N}` from the pinned reference tokenizer or exact error:

| # | Case | Expectation |
|---|---|---|
| 1 | `normalized-string-input` | string input normalized to the message item and counted as JS JSON array; exact N from oracle |
| 2 | `array-input-js-json` | array items counted with preserved key order/JS escaping/JS number bytes; exact N |
| 3 | `empty-input` | absent/null input -> `[]` counted; exact N |
| 4 | `continuation-previous-response-id` | history + converted output + current input counted; exact N > current-only |
| 5 | `continuation-conversation-head` | head history counted; exact N |
| 6 | `cl100k-tokenizer-selected` | catalog model with `capabilities.tokenizer:"cl100k_base"` counts with cl100k; exact N differs from o200k |
| 7 | `absent-or-unknown-tokenizer-defaults-o200k` | absent/unknown tokenizer uses o200k; exact N |
| 8 | `legacy-tokenizer-falls-back-o200k` | `p50k_base`/`r50k_base` fall back to o200k (`tokenizer` delta); exact N |
| 9 | `non-responses-endpoint-model-still-counts` | catalog model without `/responses` still counts (exact lookup only); exact N |
| 10 | `absent-unknown-or-dashdot-model-400-model` | multi-subcase: absent model, unknown model, and dash/dot spelling not in catalog (`gpt-4-1` vs `gpt-4.1`) -> 400 `invalid_request_error`, `param:"model"`, message `The selected model could not be resolved.` |
| 11 | `background-true-400` | 400 `invalid_request_error`, `param:"background"`, code `unsupported_background_mode`, message pinned |
| 12 | `unknown-previous-response-or-conversation-without-head-400` | multi-subcase: unknown `previous_response_id`, unknown `conversation`, conversation without head -> pinned 400s |

**Selection/config rows (8; `ResponsesEmulatorSelectionTests`, parameterless tests):**
1. `EmulatorOnNativeResponsesModelSelectsTranslatedTier` — `/responses` model with
   `new WireSelectionOptions(ResponsesEmulator: true)` -> `Tier=Translated`, wire `CopilotResponses`, client
   `OpenAiResponses`; emulator-on Chat bridge/Messages selections unchanged.
2. `EmulatorOffKeepsPassthroughPatched` — explicit false and 3-arg `Select` -> `PassthroughPatched`.
3. `DefaultOptionsKeepEmulatorOff` — `default(WireSelectionOptions)` and `new WireSelectionOptions()`.
4. `EmulatorOnUnresolvedModelStillRejected` — 400 model message unchanged.
5. `EmulatorOnBridgeAndMessagesSelectionsUnchanged` — fallback-on chat-only -> translated Chat; messages-only with
   reach on -> translated Messages; both under emulator on/off.
6. `ConfigDefaultsAreOffAndFourHourTtl` — absent keys -> `EffectiveResponsesOfficialEmulator == false`,
   `EffectiveResponsesOfficialEmulatorTtlSeconds == 14400`; explicit `true`/`5` resolve directly; invalid fields warn
   and fall back.
7. `RegistryKeysAreAppliedWithOwner0015AndNotPending` — both registry entries owner `"0015"`,
   `AppliedInThisBuild: true`; with a fixture carrying both 0015 keys plus the `m365` object, `DescribePendingKeys`
   excludes both 0015 keys and lists `m365 (0019b)` while 0019b core implementation (PR #54) is unmerged (else equals
   the registry-derived pending list); `EveryTypedKeyRoundTripsIntoItsProperty` remains green.
8. `RuntimeOptionsDefaultsMatchContract` — `GhcpRuntimeOptions` defaults false/14400 and carries explicit values.

**Evidence suites (7):** `ResponsesEmulatorProvenanceTests` (3: `FixtureManifestClaimsEveryFile`,
`ProbeManifestClaimsInputsOutputs`, `OracleAndThresholdShaClaims`), `ResponsesEmulatorThresholdsTests` (1:
`ThresholdsMatchContract`), `ResponsesEmulatorMutationPlanTests` (1: `EveryRowHasIdAndCaught`),
`ResponsesEmulatorMatrixCoverageTests` (2: `CodecRowTablesMatchFixtureCases`, `HostRowTableMatchesTestMethods`).
The matrix-coverage class parses the goal's row tables via `probes/parse-emulator-tables.ts` into
`probes/matrix-rows.oracle.json` and asserts the fixture case-name bijection for the prepare/decorate/resource/
input-tokens tables and the Host method-name match for the Host table (reflection over the public `[Test]` methods of
`ResponsesEmulatorParityTests`/`ResponsesEmulatorConfigTests`).

### D. Codec suite totals (`tests/Ghcp.CodecTests/`, all `[Timeout(10_000)]`)

| Class | Cases | Composition |
|---|---|---|
| `ResponsesEmulatorStateTests` | 16 | clone isolation; head tracking/delete-non-head; deletion flags + TTL; TTL boundary; per-write TTL floor/invalid fallback; prune-before-evict; oldest-expiry-from-largest-map; existing-key update skips cap; flags count toward cap; 20,000 inserts <= 10,000 entries; snapshot prunes/counts; clear stops sweep; lazy 60 s sweep; re-arm after clear/stop; per-instance isolation; delete unknown flags |
| `ResponsesEmulatorPrepareTests` | 25 | 24 fixture rows of C + `FreshConversationIdHasConvPrefixAnd32Hex` |
| `ResponsesEmulatorDecorateTests` | 14 | 14 fixture rows of C |
| `ResponsesEmulatorResourcesTests` | 13 | 13 fixture rows of C |
| `ResponsesEmulatorInputTokensTests` | 12 | 12 fixture rows of C |
| `ResponsesEmulatorSelectionTests` | 8 | 8 parameterless cases of C |
| `ResponsesEmulatorProvenanceTests` | 3 | fixture manifest; probe manifests/import closure; oracle/threshold/smoke sha claims |
| `ResponsesEmulatorThresholdsTests` | 1 | committed thresholds equal the parsed contract |
| `ResponsesEmulatorMutationPlanTests` | 1 | every mutation row id unique and `caught` |
| `ResponsesEmulatorMatrixCoverageTests` | 2 | codec fixture rows match parsed tables; Host method names match parsed Host table |

Exact state-test names: `ClonesStoredResponsesAndInputItemsOnReadAndWrite`,
`TracksConversationHeadsAndClearsThemWhenHeadIsDeleted`, `DeletingNonHeadResponseKeepsConversationHead`,
`DeletionFlagsHideEntriesAndExpireWithTtl`, `EntriesExpireAtTtlBoundaryAndReadDeletesThem`,
`PerWriteTtlOverrideFloorsAndFallsBackOnInvalidValue`, `CapPrunesExpiredEntriesBeforeEvicting`,
`CapEvictsOldestExpiryFromLargestMap`, `CapSkipsEnforcementForExistingKeyUpdates`,
`CapCountsDeletionFlagsAndEvicts`, `TwentyThousandInsertsStayWithinTenThousandEntries`,
`SnapshotPrunesExpiredAndSumsAllSixMaps`, `ClearEmptiesEveryMapAndStopsSweep`,
`SweepArmsLazilyOnFirstWriteAndPrunesEverySixtySeconds`, `SweepRearmsAfterClearAndStopsWhenCleared`,
`SeparateStateInstancesAreIsolated`. `TwentyThousandInsertsStayWithinTenThousandEntries` performs 20,000
`SetResponse` writes with distinct ids and conversations through the production default cap (10,000) under a
`FakeTimeProvider` and asserts `TotalEntries` and `Snapshot()` sums are `<= 10,000` **after every write** (tracking the
maximum over the run, which must never exceed 10,000); the implementation may keep O(1) counts/eviction bookkeeping as
long as exact eviction order is pinned by the smaller cases; the test stays within its 10 s timeout.

### E. Host parity classes and fixtures (`tests/Ghcp.HostTests/`)

Root `tests/Ghcp.HostTests/Fixtures/ResponsesEmulator/` (mirrors the slice): `models.json` (a `/responses`-capable
model, a chat-only bridge model, a messages-only model and a no-responses model), `response-completed.json`,
`response-incomplete.json`, `response-failed.json`, `stream-completed.sse`, `stream-incomplete.sse`,
`stream-failed.sse`, `stream-eof.sse`, `chat-response.json`, `messages-response.json`; all host cases carry
`[Timeout(10_000)]`. `HostFixture.StartAsync` gains trailing optional `bool responsesOfficialEmulator = false,
int responsesOfficialEmulatorTtlSeconds = 14400` (forwarded to `GhcpRuntimeOptions` via `BuildOptions`); `RoutedHostApp`
gains trailing optional `bool responsesOfficialEmulator = false` for the routed isolation case. Time is injected
(`FakeTimeProvider`) in the TTL case; all upstreams are the in-process mock/loopback wrappers (no egress).

**`ResponsesEmulatorParityTests` (25 methods):**

| # | Method | Case / assertion |
|---|---|---|
| 1 | `CreatePersistsAndRetrievesResponse` | emulator on; POST `/v1/responses` with input text, `store` absent; captured upstream `/responses` body has `input` array, `store:false`, no `conversation`/`previous_response_id`/`background`; response 200 decorated (`model`, `previous_response_id:null`, `conversation:{id:"conv_..."}`, `truncation:null`, `store:true`, `user:null`, `service_tier:null`); GET retrieve 200 JSON equal; GET input_items returns stored input array; create capture count 1, resource captures 0 |
| 2 | `CreateWithStoreFalseDecoratesAndDoesNotPersist` | `store:false`; response decorated with `store:false` and conversation; retrieve/input_items 404; no state entries (snapshot 0) |
| 3 | `PreviousResponseIdContinuationExpandsUpstreamInput` | two creates; second `previous_response_id` first.id; second upstream `input` = first effective input + assistant message (`status:"completed"`, `output_text` content) + second input; second response `previous_response_id = first.id` and same conversation; second input_items (asc) = expanded history; capture count 2 |
| 4 | `ConversationContinuationUsesHeadWithNullPreviousResponseId` | second `conversation` = first response conversation; upstream history from head; second response `previous_response_id:null`, same conversation; input_items match |
| 5 | `StreamCreatePersistsTerminalAndReusesConversation` | scripted stream `response.created` (in_progress) + `response.completed`; every response-bearing frame decorated with same conversation/store; `response.created` exposes conversation; retrieve 200 completed output; second stream-less create with that conversation + new input -> history includes assistant output; capture count 2 |
| 6 | `StreamIncompleteAndFailedTerminalsPersistDecoratedResponses` | scripted incomplete stream and failed stream (status failed); both terminal responses decorated and retrievable 200; terminal observation effects still reported (`response_failed` for failed) while persistence happens; capture count 2 |
| 7 | `StreamWithoutTerminalOrUpstreamErrorDoesNotPersist` | stream EOF without terminal and upstream 4xx/5xx error: retrieve 404, no state; `response_stream_eof` effect unchanged |
| 8 | `StreamClientAbortDoesNotPersist` | held stream + client abort before terminal: retrieve 404; no persistence |
| 9 | `BackgroundTrueRejectedBeforeUpstream` | `background:true` -> 400 `invalid_request_error`, `param:"background"`, code `unsupported_background_mode`, message pinned; capture count 0 |
| 10 | `UnknownPreviousResponseIdRejectedBeforeUpstream` | random id -> 400 param `previous_response_id` message pinned; capture count 0 |
| 11 | `UnknownConversationRejectedBeforeUpstream` | unknown conversation string/object -> 400 param `conversation` message pinned; capture count 0 |
| 12 | `PreviousResponseIdWithConversationRejectedByValidatorBeforeUpstream` | both fields -> existing validator 400 `invalid_request_error` custom message; capture count 0 |
| 13 | `FilteredInputItemsPersistedAndForwarded` | input with `item_reference`, orphan `function_call_output`, typed message carrying `__SUBAGENT_MARKER__` + `phase:"commentary"`; captured upstream input filtered/stripped; response 200; stored input_items equals the forwarded filtered input; effects include `responses.store_disabled` and `responses.input_items_filtered:<n>` |
| 14 | `DecoratesModelTruncationUserAndServiceTierFromOriginalPayload` | request `truncation:"auto"`, `user:"u1"`, `service_tier:"priority"`, model dash/dot alias; response `model` = resolved model id, `truncation:"auto"`, `user:"u1"`, `service_tier:"priority"`; stored/retrieved same |
| 15 | `DeleteRemovesStateAndLaterResourceRoutesReturn404` | create; DELETE `/v1/responses/{id}` 200 `{id,object:"response.deleted",deleted:true}`; GET retrieve 404 `invalid_request_error` message pinned; GET input_items 404 message pinned; second DELETE 404; all local (captures 0 after create) |
| 16 | `ResourceRoutesValidateQueryLocallyAndNeverCallUpstream` | GET retrieve `?stream=true` -> 400 `invalid_request_error` param `stream` code `unsupported_streaming_retrieve`; bad `starting_after`/`include_obfuscation`, input_items bad `limit`/`order` -> 400 messages; no upstream captures |
| 17 | `TtlExpiryHidesResponseAndInputItemsOnFakeClock` | `FakeTimeProvider` + TTL 5 s (via HostFixture); create; retrieve 200; advance exactly 5,000 ms (boundary: reference expiry is `ExpiresAt <= now`); retrieve and input_items 404 with pinned messages; state pruned |
| 18 | `InputTokensLocalCountsContinuationAndNeverCallsUpstream` | first create; POST `/v1/responses/input_tokens` with `previous_response_id` + input -> 200 `application/json` `{object:"response.input_tokens", input_tokens:N}` with N equal to the Codec oracle for that case; capture count stays 1 (no upstream for input_tokens); plain input counts too |
| 19 | `InputTokensRejectsAbsentOrUnknownModelAndBackgroundBeforeCounting` | absent model, unknown model, `background:true`, unknown previous_response_id -> pinned 400 bodies; no upstream captures; guard still assembled |
| 20 | `BridgeChatCellAcceptsStoreTrueDecoratesAndPersists` | emulator + `responsesChatCompletionsFallback:true` + chat-only model; store absent -> 200 from `/chat/completions`; captured Chat body has messages from expanded input and no `store`; response decorated (`store:true`, conversation, previous_response_id null) and retrievable; input_items stored marker-stripped expanded input; store:false decorated but not persisted (second request) |
| 21 | `BridgeChatCellContinuationSharesEmulatorState` | second bridge request with `previous_response_id` from first bridge response -> history includes first input + converted assistant output + new input in the Chat request; response.previous_response_id set; also native create continuing a bridge-created response and vice versa share state |
| 22 | `BridgeMessagesCellAcceptsStoreTrueDecoratesAndPersists` | emulator + messages-only model (reach on, fallback off); store absent -> 200 from `/v1/messages`; response decorated and retrievable; input_items stored; store:true accepted; capture `/v1/messages` |
| 23 | `FallbackPersistsServedTargetResponseAndInputItems` | scripted first `/responses` 529 then target 200 with `overloadFallbacks`; emulator on; response decorated with target resolved model and persisted once (retrieve 200 returns target model/output); stored input items = served attempt effective input; failed source not stored; capture count 2 |
| 24 | `RoutedAccountsHaveIsolatedEmulatorState` | `RoutedHostApp` with two accounts and `responsesOfficialEmulator:true`; create on `a.localhost` id X; retrieve X on `a.localhost` 200; retrieve X on `b.localhost` 404; create same upstream id on b then both accounts retrieve their own state; snapshot per runtime |
| 25 | `DashboardAddedAccountUsesEmulatorAndRemovalDisposesState` | `RoutedHostApp` with `responsesOfficialEmulator:true`; dashboard POST adds `work` via device token; runtime has emulator state; create prepares upstream (`input` array, `store:false`, no state keys), decorates/persists, retrieve 200; unknown retrieve is local 404 with no upstream capture; DELETE removes runtime, disposes state (snapshot 0) and its sweep timer |

**`ResponsesEmulatorConfigTests` (2):**
1. `ConfigFileEnablesEmulatorAndTtl` — child process with `config.json`
   `{"responsesOfficialEmulator":true,"responsesOfficialEmulatorTtlSeconds":600}`; POST `/responses` -> decorated
   response (`store:true`, `conversation` present); GET retrieve `/v1/responses/{id}` 200 local; mock counts: one
   `/responses` create, zero `/responses/{id}` (same harness as `ResponsesChatBridgeConfigTests:184-216`).
2. `DefaultConfigKeepsStatelessPassthrough` — child process with no emulator key; POST `/responses` -> response has no
   `conversation` key and no `store` key added (the passthrough response is the upstream mock body unchanged); the
   captured upstream `/responses` request carries `store:false` (0008 op 4 at `CopilotResponsesPatchPlan.cs:103`); GET
   `/v1/responses/resp_mock` forwards to the mock (mock retrieve path count 1) and returns the mock body.

Host total: 25 + 2 = 27.

### F. Mock, smoke, CI and evidence

- **Mock:** no mock code change is required (existing `/responses*`, `/chat/completions`, `/v1/messages` endpoints,
  0008/0010a/0010b catalog models and S1/S2/S3/S4/S7 responses serve the emulator tests; distinct ids in Host cases
  come from `app.Control.SetScript` / wrapped primary handlers; smoke uses the default non-stream body
  `resp_mock` and S7/S1/S3 streams).
- **Smoke (`SmokeResponsesEmulator.fs`):** new module called once from `.harness/Smoke.fs` after the last existing
  smoke module call on the branch base (on `462beb2c`: after `SmokeAccountRegistry.run` at `:697`), loaded in
  `.harness/All.fsx` after the last existing load on the branch base (on `462beb2c`: after `SmokeAccountRegistry.fs`
  at `:74`) and compiled in `.harness/Ghcp.Harness.fsproj` after the last existing compile include on the branch base
  (on `462beb2c`: after `SmokeAccountRegistry.fs` at `:87`). Three cases recorded in
  `docs/evidence/0015-responses-emulator/smoke-expected.json`:
  1. `emulator-create-continuation-local-resources` — published `ghcp start` with temp `GHCP_HOME` and
     `config.json` `{"responsesOfficialEmulator":true}` against the loopback mock; create, retrieve, input_items,
     `previous_response_id` continuation (captured second upstream input includes first input + assistant/empty output +
     new input), delete 200, retrieve 404, local `input_tokens` > 0; no upstream retrieve/input_items/delete/
     input_tokens captures.
  2. `emulator-stream-and-bridge-cells` — stream create persists and retrieve works, conversation from the streamed
     `response.created` continues; config `{"responsesOfficialEmulator":true,"responsesChatCompletionsFallback":true}`
     child serves the chat-only bridge with store absent and persists/retrieves the decorated response; messages-only
     model cell (`claude-sonnet-4.5`) accepts store absent and persists.
  3. `emulator-default-off-passthrough` — default config; the captured upstream `/responses` create request carries
     `store:false` (0008); the response is the upstream mock body with no `conversation` key and no `store` key added;
     resource routes forward to the mock (captured retrieve path).
- **CI:** add one tier-1 capture step immediately after the last existing capture step on the branch base (on
  `462beb2c`: after the 0013b step at `ci.yml:203-206`; on merged base `7d7ea413`: after the 0016a step at
  `ci.yml:219-222`; if 0016b (PR #53) or 0016c land first, after their step instead, 0016c after 0016b):
  `dotnet fsi build.fsx trx-counts --capture --trx artifacts/counts/0015 --thresholds
  docs/evidence/0015-responses-emulator/count-thresholds.json` with the same `GHCP_CI_CODE_COMMIT` env as neighbours;
  no other workflow edit.
- **Probes (`docs/evidence/0015-responses-emulator/probes/`):** `generate-emulator-oracles.ts` (Bun; pinned reference
  `ee0b3d56`; imports `src/state/responses-emulator-state.ts`, `src/routes/responses/emulator.ts`,
  `src/lib/tokenizer.ts`, drives clock/TTL/cap/continuation/pagination/token cases under `setSystemTime` and writes the
  `.oracle.json` files + manifest with `ghcProxyCommit`/`ghcProxyClean`/`bunVersion`/file sha256; no network, loopback
  not needed), `parse-emulator-tables.ts` (mdast + GFM; parses the one filtered-counts table, the prepare/decorate/
  resource/input-tokens/Host row tables into `matrix-rows.oracle.json` and `count-thresholds.oracle.json`; writes
  `count-thresholds.json`), `parse-mutation-plan.ts` (parses this goal's mutation table + evidence mutation table into
  `mutation-plan.json`), `claim-fixtures.ts` (sha256-claims every file under `Fixtures/ResponsesEmulator` in both test
  projects into `fixtures.manifest.json`, `oracleSource` recorded), `check-generators.ts` (import/call closure +
  `generators.check.json`). No `oracle-regen --check` (that hard-codes 0007a probes).
- **Evidence layout (`docs/evidence/0015-responses-emulator.md` + directory):** `count-thresholds.json`,
  `smoke-expected.json`, `probes/` (scripts, manifests, `.out.txt`, `count-thresholds.oracle.json`,
  `matrix-rows.oracle.json`, `mutation-plan.json`, `fixtures.manifest.json`, `generators.check.json`),
  `mutations/<id>.json` + `<id>.{red,green}.trx` for `e001`-`e019`, and judging artifacts under `artifacts/0015/`
  (`gate.json`, `selftest.json`, `counts/0015/<project>/<rid>/`, `smoke.json`, `base/` with base-red TRX and smoke).
  `evidence-guard` passes; no `evidence-clauses` receipt, no `--goal` parameter, no new guard/self-test case.

### G. Design-doc edits the implementation PR makes (same PR)

- **`docs/design.md`:** goal-table row 0015 is `Ready` with the 2026-12-27 owner waiver note and its prerequisite cell
  is the contract prerequisite set `0008, 0010a, 0010b, 0012, 0013a` (0005 and 0013b merge transitively through those
  rows); operator decision-log row D19 records the owner standing size rule and the 0015 waiver (item 78). The
  implementation PR keeps `Ready` and writes `Done` (first word) only at the merge PR; append
  `0015-responses-emulator` to `.harness/evidence-frozen.txt` only in the merging PR.
- **`docs/design/parity-matrix.md`:** ROUTES row `:20` wording names `responsesOfficialEmulator` and the local vs
  forwarded switch; protocol table gains the emulator create/continuation row (state decoration, `store:true` with the
  emulator on, `background` 400, local `previous_response_id`/`conversation` expansion, persistence on terminal, TTL
  and cap) and updates the 0010a bridge row `:90` note (store rule waived when emulator on); status-code table adds the
  emulator-local 400/404 rows and bridge emulator-on note; Config table gains the two config rows (boolean default false
  owner 0015; positive int default 14400 owner 0015; config.json only, no CLI/env); update existing delta rows
  `responses-response-bytes` (emulator-decorated responses re-serialized; canonical JSON equal) and `tokenizer`
  (emulator `input_tokens` uses the same o200k fallback for legacy encodings); no new delta id.
- **`docs/design/canonical-ir.md`:** section 5 tiers (`translated` now includes the emulator create path; describe
  `WireSelectionOptions.ResponsesEmulator` and the emulator state layer around the passthrough ops/reponses cell);
  section 2 adapter table note (no new adapter; `ResponsesResponseDecoration` lives in `OpenAiResponsesProtocol`);
  section 4 continuation note (`:127`): `previous_response_id`/`conversation` are resolved by the emulator when enabled
  and remain 400 on translated cells otherwise; section 7 test contract adds `Fixtures/ResponsesEmulator` roots, suites,
  smoke cases and evidence root.
- **`docs/design/slice-map.md` + `.harness/slice-dependencies.txt`:** materialize the `ResponsesEmulator` slice
  (`ResponsesEmulatorState`, `ResponsesEmulatorSettings`, `ResponsesEmulatorPreparedRequest`,
  `ResponsesEmulatorRequests`, `ResponsesEmulatorResources`, token estimator) and add exactly:
  `ResponsesEmulator -> MessagesCountTokens` (TokenizerBackend/SelectEncoding), `ResponsesEmulator -> OpenAiResponsesProtocol`
  (`ResponsesResponseDecoration`), `ResponsesEmulator -> ModelCatalog` (`ModelCatalog.FindById`, `CopilotModel`,
  `CopilotModelCapabilities.TokenizerName` — the exact-model `input_tokens` lookup happens here), `ResponsesResources ->
  ResponsesEmulator`, `ResponsesResources -> ModelCatalog` (`ResponsesResourcesHandler` passes `runtime.Catalog` to the
  local estimator), `GenerativePipeline -> ResponsesEmulator`, `AccountRouting -> ResponsesEmulator`
  (`AccountRuntime.ResponsesEmulator` type). `CopilotResponsesWire -> OpenAiResponsesProtocol` already exists. No
  `ResponsesEmulator -> ModelResolution` or `ResponsesResources -> ModelResolution` edge is added. No new Kernel type
  (only the `ResponsesShapingOptions` member), no new adapter pair (stays 3 + 3), no new slice outside
  `ResponsesEmulator`.
- **`docs/design/security.md`:** add the emulator state paragraph (memory-only, per runtime, 10,000 entry cap + 60 s
  sweep + TTL default 4 h, bodies in bounded process memory only, never logged/persisted/served cross-account; no
  tokens; rate-limit/manual guard applies to resource routes).
- **`docs/design/harness-and-ci.md`:** note the 0015 capture step after the last existing capture step on the branch
  base (after 0013b on `462beb2c`), `SmokeResponsesEmulator.fs`, the evidence root and that no new guard/self-test case
  exists.
- **`docs/design/aot-and-dependencies.md`:** tokenizer row already names `ResponsesEmulator`; no new package; mention
  the emulator uses `TimeProvider` timers for the sweep.
- **`docs/design/performance.md`:** unchanged (no new scenario; emulator default off; S7 stays passthrough without the
  emulator; state tests use `FakeTimeProvider` and no sleeps). State explicitly in the contract evidence note.

## Done when

**Shared clauses.**

> **Counts (R-COUNTS).** Counts come from TRX, never console text.
> - One `ci.yml` tier-1 step immediately after the last existing capture step on the branch base (on `462beb2c`:
>   after the 0013b step at `ci.yml:203-206`; on merged base `7d7ea413`: after the 0016a step at `ci.yml:219-222`;
>   if 0016b or 0016c land first, after their step instead):
>   `dotnet fsi build.fsx trx-counts --capture --trx artifacts/counts/0015 --thresholds
>   docs/evidence/0015-responses-emulator/count-thresholds.json` with `GHCP_CI_CODE_COMMIT` like its neighbours.
>   `--capture` runs every threshold filter with `/*/*/<Class>*/*` and fails on a missing TRX, missing `Counters`,
>   non-integer attributes, `@failed > 0`, `ResultSummary/@outcome` not `Completed`, `@executed != @passed`, `@passed`
>   below threshold, a filter matching no test, or an executed class outside the filter. It exits 0 on every tier-1 RID
>   the `ci.yml` matrix runs on the head (win-x64, linux-x64; osx-arm64 when restored). Local TRX reads use
>   `XDocument` with namespace `http://microsoft.com/schemas/VisualStudio/TeamTest/2010`.
> - **Thresholds are contract literals.** `parse-emulator-tables.ts` parses the one table under "Done when" whose
>   header is `Class | Project | Threshold | Composition`, fails unless exactly one matches and is non-empty, and
>   writes `probes/count-thresholds.oracle.json` as `[{class, project, threshold}]`.
>   `ResponsesEmulatorThresholdsTests` (Codec, STJ, own `EvidenceRoot`) asserts
>   `docs/evidence/0015-responses-emulator/count-thresholds.json` equals that oracle entry for entry.
>   `parse-emulator-tables.ts` also writes `probes/matrix-rows.oracle.json` from the scope C/D row tables and the Host
>   table; `ResponsesEmulatorMatrixCoverageTests` asserts the prepare/decorate/resource/input-token fixture case
>   bijections and the Host `[Test]` method-name match.
>
> **Self-test results (R-SELFTEST).** For each named existing case `N`, `dotnet fsi build.fsx self-test --filter N
> --json <path>` exits 0 and the JSON parses (STJ) to `{schema:1, cases:[...]}` with exactly one case named `N` and
> `passed = true`. No new or renamed self-test case is added (0015 adds no harness rule); the literal list is
> `evidence-guard.pass`, `evidence-guard.goal-status`, `trx-counts.provenance`, `trx-counts.incomplete`,
> `trx-counts.zero-match`, `trx-counts.class-scope`, `trx-counts.threshold-shape`, `cli.zero-match-filter`,
> `deprecated-field-guard.fail-fixture`. A zero-match filter exits 1 and writes `cases: []` (proved by
> `cli.zero-match-filter`); no `selftest-expected.json` is added.
>
> **Behavior must-fail (base `462beb2c`, 2026-12-27).** As commands whose judgement is a TRX (XDocument), smoke JSON
> artifact (STJ) or self-test artifact read with STJ — never console text and never a docs-only change (environment for
> every local run: `NuGetAudit=false`, `CI` unset, `DOTNET_CLI_TELEMETRY_OPTOUT=1`,
> `TESTINGPLATFORM_TELEMETRY_OPTOUT=1`):
> - **Codec zero-match/base-red commands** (`--results-directory artifacts/0015/base`, `--report-trx
>   --report-trx-filename base-<class>.trx`, project `tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -c Release --`):
>   each new Codec class filter exits 8 on `462beb2c` (`Zero tests ran`, no/zero TRX) and exits 0 on the head with the
>   threshold counts: `ResponsesEmulatorStateTests` (16), `ResponsesEmulatorPrepareTests` (25),
>   `ResponsesEmulatorDecorateTests` (14), `ResponsesEmulatorResourcesTests` (13),
>   `ResponsesEmulatorInputTokensTests` (12), `ResponsesEmulatorSelectionTests` (8),
>   `ResponsesEmulatorProvenanceTests` (3), `ResponsesEmulatorThresholdsTests` (1),
>   `ResponsesEmulatorMutationPlanTests` (1), `ResponsesEmulatorMatrixCoverageTests` (2). On the base only existing
>   classes pass: the base TRX for `Ghcp.CodecTests.WireSelectorTests`, `Ghcp.CodecTests.ResponsesConfigTests`,
>   `Ghcp.CodecTests.GhcpConfigResilienceTests`, `Ghcp.HostTests.ResponsesParityTests`,
>   `Ghcp.HostTests.ResponsesResourcesTests`, `Ghcp.HostTests.ResponsesChatBridgeParityTests`,
>   `Ghcp.HostTests.ResponsesChatBridgeConfigTests` is recorded under `artifacts/0015/base/` showing pass (unchanged
>   assertions); those classes stay green on the head.
> - **Host zero-match/base-red commands:** `ResponsesEmulatorParityTests` (25) and `ResponsesEmulatorConfigTests` (2)
>   filters exit 8 on `462beb2c` and exit 0 on the head with the values below (`dotnet test
>   tests/Ghcp.HostTests/Ghcp.HostTests.csproj -c Release -- --treenode-filter "/*/*/<Class>*/*" --report-trx
>   --report-trx-filename base-<class>.trx --results-directory artifacts/0015/base`). No copied-class base pin is
>   needed: these tests use head-only `HostFixture`/`RoutedHostApp` parameters and emulator behaviors, so the base
>   judgement is exit 8 / zero tests (real display name capture on the head is recorded in the evidence).
> - **Smoke JSON red.** `dotnet fsi build.fsx smoke --no-publish --json artifacts/0015/base/smoke.json` on `462beb2c`
>   (after publishing the base) yields a JSON artifact with none of `emulator-create-continuation-local-resources`,
>   `emulator-stream-and-bridge-cells`, `emulator-default-off-passthrough`; the head JSON has all three at
>   `status = "pass"` from `docs/evidence/0015-responses-emulator/smoke-expected.json` and no `fail` entry.
> - **Start check (failure control).** Before code, confirm on the branch base that no existing test or smoke case
>   depends on emulator behavior besides pending-key assertions; all Responses/resource/bridge tests use the default
>   off path. On current base `7d7ea413` all three pending-key tests already name `responsesOfficialEmulator (0015)`:
>   `GhcpConfigResilienceTests.PendingKeysAreListedOnceWithTheirGoals` `:93-102`,
>   `GhcpOptionsResolverTests.PendingKeysWarnOnce` `:217-224` and
>   `ConfigCommandTests.PendingKeysPrintOneWarningNamingAllOfThem` `:146-156` (0011b H6-H8 landed in #51). Apply the
>   mandatory Section H1 re-pin: both 0015 keys become applied, so switch those fixtures to `m365 (0019b)` using the
>   object shape `{"m365":{"endpoint":"https://delve.office.com/api"}}` combined with each test's other fixture fields
>   — e.g. `{"responsesOfficialEmulator":true,"upstreamQueueConcurrency":1,"m365":{"endpoint":"https://delve.office.com/api"}}`
>   for the Codec and ConfigCommand cases and `{"responsesOfficialEmulator":true,"m365":{"endpoint":"https://delve.office.com/api"}}`
>   for the options case; never `"m365":true`, which hard-fails `ConfigFileReader`/`EnsureObject` — expecting
>   `m365 (0019b)` while 0019b core implementation (PR #54) is unmerged, or the registry-derived pending list (empty)
>   if it has landed, recording the chosen key in evidence. Any other existing test or smoke case that would need an
>   assertion change stops the run and is reported rather than silently rewritten.

1. **Gate and CI.**
   - `dotnet fsi build.fsx gate --json artifacts/0015/gate.json` exits 0 and every `checks[].status` is `PASS`;
     `guards` includes `source-literal-guard`, `deprecated-field-guard`, `evidence-guard`, `loc-guard`, `naming-guard`,
     `slice-deps-guard`, `platform-guard`. Hand-written files stay <= 1,000 lines; no file crosses the 800-line ratchet
     and `.harness/loc-ratchet.txt` gains no row (`GenerativePipelineRunner.cs` 459 lines on merged base `7d7ea413`
     and `OpenAiResponsesStreamEncoder.cs` 783 lines on `462beb2c` stay <= 800; new runner and stream-encoder code goes in
     new partial files).
   - `artifacts/source-literal-guard.json` has `Rules[Id="adapter-count"].Matches = 0`, no `adapter-count` finding,
     `unbound` 0, `empty-scope` 0, generator diagnostics 0, and no new `test-timeout` finding (every new test carries
     `[Timeout(10_000)]`; timeout lists updated per Section H).
   - Zero IL2xxx/IL3xxx warnings on `publish` and `test --aot`; no new package, so
     `HarnessBaselineTests.AddedPackagesAreAllowedAndDocumented` short-circuits.
   - `deprecated-field-guard` passes over every new fixture/smoke capture: upstream `/responses` sends `store:false`
     and current field names only; no fixture or smoke capture carries a deprecated field; new fixture files add no
     `DEPRECATED.listed-field` finding.
   - `evidence-guard` passes over `docs/evidence/0015-responses-emulator.md` and its directory.
   - Every job `ci.yml` defines on the final head is `conclusion` `success`: `guards`, `tier1` win-x64 and linux-x64
     (`gate --group build`, `scan-host`, `publish`, `dependency-guard --binaries`, `gate --group tests --no-publish`,
     the existing capture steps plus the new 0015 step, the two `self-test --filter` steps, `bench micro --job dry`,
     smoke), `egress-deny`; `tier2` runs with `continue-on-error: true` and is not a pass condition.
2. **R-SELFTEST cases at `pass`** (literal list above; each registered, no new or renamed case).
3. **Filtered counts (R-COUNTS; every suite `Ghcp.CodecTests` unless marked)** — the table
   `parse-emulator-tables.ts` parses:

   | Class | Project | Threshold | Composition |
   |---|---|---|---|
   | `ResponsesEmulatorStateTests` | `Ghcp.CodecTests` | 16 | state store cases of C/D |
   | `ResponsesEmulatorPrepareTests` | `Ghcp.CodecTests` | 25 | 24 prepare rows + fresh conversation id structure |
   | `ResponsesEmulatorDecorateTests` | `Ghcp.CodecTests` | 14 | 14 decoration/persistence rows |
   | `ResponsesEmulatorResourcesTests` | `Ghcp.CodecTests` | 13 | 13 local resource rows |
   | `ResponsesEmulatorInputTokensTests` | `Ghcp.CodecTests` | 12 | 12 local input_tokens rows |
   | `ResponsesEmulatorSelectionTests` | `Ghcp.CodecTests` | 8 | 8 selection/config/runtime-options methods |
   | `ResponsesEmulatorProvenanceTests` | `Ghcp.CodecTests` | 3 | fixture manifest; probe manifests/import closure; oracle/threshold sha claims |
   | `ResponsesEmulatorThresholdsTests` | `Ghcp.CodecTests` | 1 | committed thresholds equal parsed contract |
   | `ResponsesEmulatorMutationPlanTests` | `Ghcp.CodecTests` | 1 | every mutation row has an id and `caught` |
   | `ResponsesEmulatorMatrixCoverageTests` | `Ghcp.CodecTests` | 2 | codec row tables match fixture cases; Host row table matches test methods |
   | `ResponsesEmulatorParityTests` | `Ghcp.HostTests` | 25 | methods 1-25 of scope E |
   | `ResponsesEmulatorConfigTests` | `Ghcp.HostTests` | 2 | child-process config on / default off |

   **AOT parity.** The CodecTests `@total` and `@passed` from the JIT TRX equal those from `test --aot` on every tier-1
   RID the matrix runs. Codec new-suite total: 16 + 25 + 14 + 13 + 12 + 8 + 3 + 1 + 1 + 2 = 95; Host new-suite total:
   25 + 2 = 27; total **122**.

4. **Behavior checks behind the counts.**
   - Prepare/decorate/resource/input-token fixture rows produce their oracle's canonical expected values (conversation
     ids structural where random): normalized input arrays, stripped state fields, error status/type/message/param/code,
     decoration fields, converted output→input items, persisted state counts/head/items, paginated envelopes,
     `input_tokens` counts. Multi-subcase fixtures assert every subcase.
   - State tests use `FakeTimeProvider` (no sleeps): lazy 60 s sweep timer (no write -> no timer; advance 60 s removes
     expired only), TTL boundary (`ExpiresAt <= now`), cap enforcement across all six maps (prune first; oldest expiry
     from largest map; tie insertion order; existing-key updates skip; deletion flags count; 20,000 inserts <= 10,000
     entries after every write, max over the run), clone isolation both directions, clear/dispose/re-arm, conversation
     head rules.
   - Host tests assert HTTP status/type/body, the captured upstream request body/headers (expanded input, `store:false`,
     no state fields; `/responses`, `/chat/completions`, `/v1/messages` paths), response decoration on non-stream and
     stream frames (same conversation across `response.created`/terminal), persistence/retrieval/input_items/deletion,
     local resource 404 messages and zero upstream captures on resource routes, query validation order, TTL expiry on
     fake time, continuation history across native and bridge cells, fallback target persistence, per-account isolation,
     and that emulator-off defaults match the 0008/0010a/0010b responses: the captured upstream `/responses` request
     carries `store:false` and the passthrough response body has no `conversation` or `store` key added. No test leaves
     loopback; no test logs or asserts prompt/body content in logs; `SecretHygieneTests` stays green (no new log output).
   - `ResponsesEmulatorSelectionTests` pins the translated-tier selection under emulator on and all existing selection
     ladders unchanged under emulator off; existing `WireSelectorTests`, `ThreeByThreeMatrixTests`,
     `CrossWireSelectionConfigTests`, `BridgeSelectionConfigTests`, `GhcpConfigResilienceTests`,
     `GhcpOptionsResolverTests` stay green with unchanged counts (pending-key assertions re-pinned per H1 on the
     current base; every other assertion unchanged).
   - `ResponsesEmulatorProvenanceTests` walks both `Fixtures/ResponsesEmulator` roots, claims every file exactly once
     with matching sha256, verifies probe manifests pin `ee0b3d56`/clean, and checks the threshold/mutation/smoke
     claims; all earlier provenance tests stay green.
5. **Test quality (binding).** One mutation id per row below, each `caught`; `not run` <= 10% (0 of 19). Every mutation
   is one physical line under `src/` (never tests/fixtures/docs) and is restored before the green run. Proof tests are
   fully qualified real display names (`Ghcp.CodecTests.<Class>.<Method>` with `(<case>)` for parameterized cases
   exactly as TUnit prints; `Ghcp.HostTests.<Class>.<Method>` for Host methods). Existing-file lines are `462beb2c`
   anchors; lines in new files and newly inserted lines are planned targets, and every `<id>.json` records the
   committed `<path>:<line>` and old/new line. No row is `not run`.

   | Area | Proof tests (display names, inputs) | Mutation (one physical line) |
   |---|---|---|
   | Config default off | `Ghcp.CodecTests.ResponsesEmulatorSelectionTests.ConfigDefaultsAreOffAndFourHourTtl`, `Ghcp.HostTests.ResponsesEmulatorConfigTests.DefaultConfigKeepsStatelessPassthrough` | **e001** `src/Ghcp/Features/GhcpConfiguration/GhcpConfigFile.cs:56` — `EffectiveResponsesOfficialEmulator => ResponsesOfficialEmulator ?? false` -> `?? true` (the line after the `:55` property) |
   | TTL default 14400 | `Ghcp.CodecTests.ResponsesEmulatorSelectionTests.ConfigDefaultsAreOffAndFourHourTtl` | **e002** `src/Ghcp/Features/GhcpConfiguration/GhcpConfigFile.cs:73` — `EffectiveResponsesOfficialEmulatorTtlSeconds => ResponsesOfficialEmulatorTtlSeconds ?? 14400` -> `?? 60` (the line after the TTL property, which shifts `:71` -> `:72` after the `:56` insert) |
   | Registry applied flag | `Ghcp.CodecTests.ResponsesEmulatorSelectionTests.RegistryKeysAreAppliedWithOwner0015AndNotPending` | **e003** `src/Ghcp/Features/GhcpConfiguration/GhcpConfigKeyRegistry.cs:103` — `AppliedInThisBuild` true -> false |
   | Emulator forces translated tier | `Ghcp.CodecTests.ResponsesEmulatorSelectionTests.EmulatorOnNativeResponsesModelSelectsTranslatedTier` | **e004** `src/Ghcp/Features/WireSelection/WireSelector.cs:86` — native `/responses` branch tier `options.ResponsesEmulator ? PassthroughTier.Translated : PassthroughTier.PassthroughPatched` -> `PassthroughTier.PassthroughPatched` (one physical line) |
   | Reject background | `Ghcp.CodecTests.ResponsesEmulatorPrepareTests.PrepareCaseMatchesReference(error-background-true)`, `Ghcp.HostTests.ResponsesEmulatorParityTests.BackgroundTrueRejectedBeforeUpstream` | **e005** `src/Ghcp/Features/ResponsesEmulator/ResponsesEmulatorRequests.cs:150` — remove the `background === true` throw (return normally) |
   | Unknown previous_response_id | `Ghcp.CodecTests.ResponsesEmulatorPrepareTests.PrepareCaseMatchesReference(error-unknown-previous-response-id)`, `Ghcp.HostTests.ResponsesEmulatorParityTests.UnknownPreviousResponseIdRejectedBeforeUpstream` | **e006** `src/Ghcp/Features/ResponsesEmulator/ResponsesEmulatorRequests.cs:224` — `resolvePreviousResponse` throw -> `return null` |
   | Unknown conversation | `Ghcp.CodecTests.ResponsesEmulatorPrepareTests.PrepareCaseMatchesReference(error-unknown-conversation)`, `Ghcp.HostTests.ResponsesEmulatorParityTests.UnknownConversationRejectedBeforeUpstream` | **e007** `src/Ghcp/Features/ResponsesEmulator/ResponsesEmulatorRequests.cs:235` — `resolveConversation` throw -> `return null` |
   | Continuation history conversion | `Ghcp.CodecTests.ResponsesEmulatorPrepareTests.PrepareCaseMatchesReference(continuation-previous-response-id)`, `Ghcp.HostTests.ResponsesEmulatorParityTests.PreviousResponseIdContinuationExpandsUpstreamInput` | **e008** `src/Ghcp/Features/ResponsesEmulator/ResponsesEmulatorRequests.cs:277` — drop the converted-output append in `buildContinuationHistory` (keep only stored input items) |
   | Upstream state-field strip | `Ghcp.CodecTests.ResponsesEmulatorPrepareTests.PrepareCaseMatchesReference(upstream-removes-state-fields)` | **e009** `src/Ghcp/Features/ResponsesEmulator/ResponsesEmulatorRequests.cs:176` — do not remove `store` from the expanded payload |
   | `store` default true | `Ghcp.CodecTests.ResponsesEmulatorPrepareTests.PrepareCaseMatchesReference(store-absent-defaults-true)`, `Ghcp.HostTests.ResponsesEmulatorParityTests.CreatePersistsAndRetrievesResponse` | **e010** `src/Ghcp/Features/ResponsesEmulator/ResponsesEmulatorRequests.cs:163` — `store ?? true` -> `store ?? false` |
   | Decoration `previous_response_id`/fields | `Ghcp.CodecTests.ResponsesEmulatorDecorateTests.CaseMatchesReference(decorate-all-fields)`, `Ghcp.HostTests.ResponsesEmulatorParityTests.PreviousResponseIdContinuationExpandsUpstreamInput` | **e011** `src/Ghcp/Features/ResponsesEmulator/ResponsesEmulatorRequests.cs:188` — decorate `previous_response_id` with `null` instead of `previousResponseId` |
   | Persist effective input items | `Ghcp.CodecTests.ResponsesEmulatorDecorateTests.CaseMatchesReference(persist-stores-response-conversation-head-and-input-items)`, `Ghcp.HostTests.ResponsesEmulatorParityTests.FilteredInputItemsPersistedAndForwarded` | **e012** `src/Ghcp/Features/ResponsesEmulator/ResponsesEmulatorRequests.cs:67` — skip `SetInputItems` in `Persist` |
   | TTL expiry boundary | `Ghcp.CodecTests.ResponsesEmulatorStateTests.EntriesExpireAtTtlBoundaryAndReadDeletesThem`, `Ghcp.HostTests.ResponsesEmulatorParityTests.TtlExpiryHidesResponseAndInputItemsOnFakeClock` | **e013** `src/Ghcp/Features/ResponsesEmulator/ResponsesEmulatorState.cs:442` — `ExpiresAtMs <= nowMs` -> `ExpiresAtMs < nowMs` |
   | Cap eviction order | `Ghcp.CodecTests.ResponsesEmulatorStateTests.CapEvictsOldestExpiryFromLargestMap`, `Ghcp.CodecTests.ResponsesEmulatorStateTests.TwentyThousandInsertsStayWithinTenThousandEntries` | **e014** `src/Ghcp/Features/ResponsesEmulator/ResponsesEmulatorState.cs:340` — `SumEntries() < _maxTotalEntries` -> `SumEntries() <= _maxTotalEntries` (allows cap + 1) |
   | 60 s sweep timer | `Ghcp.CodecTests.ResponsesEmulatorStateTests.SweepArmsLazilyOnFirstWriteAndPrunesEverySixtySeconds` | **e015** `src/Ghcp/Features/ResponsesEmulator/ResponsesEmulatorState.cs:38` — sweep period `TimeSpan.FromSeconds(60)` -> `TimeSpan.FromSeconds(600)` |
   | Bridge Chat store rule waived | `Ghcp.HostTests.ResponsesEmulatorParityTests.BridgeChatCellAcceptsStoreTrueDecoratesAndPersists` | **e016** `src/Ghcp/Features/GenerativePipeline/ResponsesChatBridgeRequest.cs:37` — skip check only when `emulatorPrepared` -> always enforce `store === false` |
   | Bridge Messages store rule waived | `Ghcp.HostTests.ResponsesEmulatorParityTests.BridgeMessagesCellAcceptsStoreTrueDecoratesAndPersists` | **e017** `src/Ghcp/Features/GenerativePipeline/ResponsesMessagesRequest.cs:39` — same `emulatorPrepared` bypass removed |
   | Local resource branch | `Ghcp.HostTests.ResponsesEmulatorParityTests.CreatePersistsAndRetrievesResponse`, `Ghcp.HostTests.ResponsesEmulatorParityTests.DeleteRemovesStateAndLaterResourceRoutesReturn404` | **e018** `src/Ghcp/Features/ResponsesResources/ResponsesResourcesHandler.cs:56` — disable emulator local branch (always dispatch upstream) |
   | input_tokens continuation history | `Ghcp.CodecTests.ResponsesEmulatorInputTokensTests.CaseMatchesReference(continuation-previous-response-id)`, `Ghcp.HostTests.ResponsesEmulatorParityTests.InputTokensLocalCountsContinuationAndNeverCallsUpstream` | **e019** `src/Ghcp/Features/ResponsesEmulator/ResponsesEmulatorRequests.cs:136` — drop continuation history in the effective-input helper |

   **How the table is judged.** `probes/parse-mutation-plan.ts` parses this table and the evidence mutation table with
   mdast + GFM and writes `probes/mutation-plan.json` as `[{area, entry, id, result}]`; `result` is derived from the
   evidence row (`red` + both logs -> `caught`; `not run` only with a stated reason and fails above 10%).
   `ResponsesEmulatorMutationPlanTests` asserts every entry has an id, ids are unique, every result is `caught` and
   both logs exist (early return only while `mutation-plan.json` is absent). There are **19 mutation ids across 19
   rows**, one mutation per run; `<id>.json` (`{schema:2, commit, command, mutation:{path,line,old,new},
   restored:{path,line}}`) and `<id>.{red,green}.trx` use `--output detailed` with a class-scoped `--treenode-filter`
   or `PASS|FAIL <case>` for harness checks; cite fully qualified display names character-for-character
   (parameterized names include `(<arg>)`); only tests that fail in that mutation's own red log are cited.
6. **Constraints that must hold.** No behavior change with the emulator off: all 0005/0006/0007a/0007d/0008/0009/0010a/
   0010b/0012/0013a/0013b fixtures, oracles, effects, thresholds, mutation logs, smoke cases and tests stay byte-identical
   (including every 0010a/0010b store-rule and conversation/previous_response_id 400 fixture); new `WireSelectionOptions`
   member defaults false; `ResponsesShapingOptions` 3-arg callers compile; `OpenAiResponsesResponseEncoder`/`StreamEncoder`
   additions are trailing defaults leaving 0009/0010a/0010b bytes identical; `ResponsesStreamFramePipeline` default path
   leaves 0008 bytes identical; no new package, slice guard, CLI flag, env var or config key; no dashboard/UI work; no
   disk persistence; no `OperatingSystem.Is*` outside `Platform/`; no file crosses 800 lines; stop and report before
   code if the pinned reference checkout is not clean at `ee0b3d56`, a named pinned behavior cannot be tested without
   leaving loopback, or an existing frozen goal's test would need an assertion change beyond Section H1's mandatory
   pending-key re-pin.
7. **Section H pins** are listed below; every existing file/test the implementation edits is named there with why.

8. **Size.** Honest estimate **13.0 h** (band **12-14.5 h**), over the 12 h rule. Component sum against the
   0010a/0010b/0013b/0016a yardsticks:

   | Work | Hours | Basis |
   |---|---|---|
   | A. `ResponsesEmulator` slice core (state store 6 maps/TTL/cap/eviction/sweep timer; settings/options; request prepare/continuation/output conversion/decoration/persistence; resource operations/pagination/errors; local `input_tokens` tokenizer reuse; config keys applied, `GhcpConfigFile`/`GhcpRuntimeOptions`/`StartCommand`/`ResponsesShapingOptions`/`GhcpApplication`/`AccountRouting` per-runtime state and shutdown cleanup; slice deps) + 80 Codec cases (state 16, prepare 25, decorate 14, resources 13, input-tokens 12) | 4.5 | ~1,400-1,900 new src lines (state ~400, requests/decoration/effective-input ~700-900, resources/pagination ~220, token estimator ~100, config/wiring ~120) + 80 cases; 0013b shipped ~128 cases/11 h across 3,000+ lines; the reference conversion/TTL/cap rules are exact-behavior ports; band 4.0-5.0 |
   | B. Pipeline and resource integration (selection tier; runner emulator prep/rescan/plan context; native non-stream/stream decoration + persistence hooks in `ResponsesStreamFramePipeline`; bridge/messages encoder decoration + terminal sink; effective-input capture per attempt; fallback served-attempt persistence; resources handler local branch with exact 404 `invalid_request_error`; 0010a/0010b store-rule bypass; 0012 untouched local routes) + 8 Codec selection/config cases + 24 Host parity cases | 4.25 | ~700-1,000 new src lines across runner partials/handler/encoders/frame pipeline + 8 Codec + 24 Host; 0016a instrumentation row B was 3.0 for 28 Host cases + saving; emulator adds three response paths (native JSON/SSE, Chat bridge, Messages cell), stream decoration, and fallback interaction; band 3.75-5.0 |
   | C. Fixtures, reference oracle generator, mdast table/mutation parsers, manifests, provenance/thresholds/mutation-plan/matrix-coverage classes (7 Codec cases) | 2.0 | 4 hand-authored case files (~63 rows) + `generate-emulator-oracles.ts` driving pinned reference modules (state/prepare/decorate/resources/tokenizer) + `parse-emulator-tables.ts`/`parse-mutation-plan.ts`/`claim-fixtures.ts`/`check-generators.ts` + 4 evidence classes; 0010a probe/generator work was 3.75 for ~1,000 files/294 cases; here ~63 rows + oracles; band 1.75-2.25 |
   | D. 19 mutations with red/green logs, base-red TRX artifacts, 3 smoke cases (`SmokeResponsesEmulator.fs` + `All.fsx`/fsproj/`Smoke.fs`), CI capture step, Section H edits, design-doc edits, gate/AOT/smoke/evidence assembly | 2.25 | 0010b row G 2.25 for 14 mutations + generator delta + design/CI/evidence; 0016a row E 2.5 for 17 mutations + 3 smoke + evidence; 0015 has 19 mutations, 3 smoke, no generator delta, no new self-test; band 2.0-2.75 |
   | **Total** | **13.0** | realistic band **12-14.5 h** (central 13 h; the translated bridge response decoration/stream sink and the expanded-input rescan/effective-input capture are the growth points to ~14.5 h) |

   **Skew analysis.** The positive skew is row B: the emulator state is shared by three client-output paths (native
   passthrough with JSON/SSE decoration and id-stabilized terminal persistence, Chat bridge, Responses -> Messages),
   and the expanded request must be rescanned before the 0008 ops so effects/filtered items describe the request actually
   sent. The negative skew is the state store: it is a direct port of a small pure module (~400 lines) with no network.
   C is smaller than 0010a's generator work because the reference modules are pure/deterministic under `setSystemTime`
   and the fixture count is ~63 rows rather than hundreds. `input_tokens` contributes little source but pins exact token
   numbers from the reference tokenizer.

   **Seam analysis (the 12 h rule is breached).**
   - *Seam (a): native emulator first (0015a) vs translated bridge cells second (0015b).* 0015a = A 4.5 + B_native ~3.0
     + C ~1.75-2.0 + D ~2.25 = **~11.5-12.75 h** (band, at/over 12); 0015b = bridge store-rule bypass + bridge response
     decoration/persistence stream+non-stream + bridge/continuation Host cases + its own goal/evidence/probe/CI/design
     overhead = **~4.5-5.5 h**; total **~16-18 h** (+3-5 h). 0015a is a coherent default-off native emulator, but it is
     still at the rule boundary, leaves the named bridge `store=true` acceptance and cross-cell continuation for a
     second evidence set, and doubles goal/evidence/CI/smoke scaffolding. Not clean.
   - *Seam (b): state store + local resource routes + local `input_tokens` first (0008 surfaces) vs create integration
     second.* Rejected: the state is never populated, so enabling the config key makes retrieve/input_items always
     404 while create still forwards statelessly — dead/partial behavior and a temporary pin; the create path and state
     are one feature.
   - *Seam (c): non-stream first vs stream second.* Rejected: the decoration/persistence hook is shared; 0015a would
     still be ~10.5-11.5 h, 0015b ~3-4 h + ~2 h goal overhead, and stream clients would see undecorated responses in
     the interim.
   - *Seam (d): local `input_tokens` as a separate goal.* Rejected: it depends on the state/continuation seam and
     removes ~0.5-1 h from 0015 while adding ~2.5-3 h of goal/evidence/probe overhead; 0015 remains near/over 12 h and
     the total grows.
   - *Seam (e): thin rows or drop stream/bridge/fallback/TTL.* Forbidden (parity rows; rows are never thinned).
   - **Conclusion:** no clean split yields two <= 12 h contracts without dead code, an intermediate broken parity state,
     double evidence/probe/CI/smoke churn, or thinning. 0015 stays one contract at **13.0 h** (band 12-14.5 h).
     **Owner waiver (2026-12-27, owner decision item 78):** the 12 h rule is waived for 0015 as one contract / one PR
     under the owner standing rule (>12 h goal review-confirmed not cleanly splittable, <=24 h approved without
     asking), on the 0009 (22.0 h) / 0010a (21.25 h) / 0010b (22.0 h) precedent; the 0015a/0015b split is not taken.
     Ready as one PR; counts unchanged (121 cases, 19 mutations, 3 smoke).

## Out of scope

- No persistence across process restarts (ghc-proxy emulator is memory-only); no disk/database/file state.
- No `item_reference` resolution by the emulator (ghc-proxy's emulator does not resolve it; native 0008 op 5 filters
  `item_reference`/orphan outputs, bridge cells keep the 0010a/0010b 400 `unsupported_responses_state`).
- No M365 target gating changes (0019b owns M365; emulator state is per runtime and M365 target routes are not in this
  goal), no dashboard/UI or `RequestActivity` changes (0016a/b/c), no new 0011 routing policy/parameter-filter work
  (the emulator composes with the landed 0011a/0011b/0011c behavior).
- No new CLI flag, env var, config key, package, guard, self-test case, `--goal` parameter or `evidence-clauses`
  receipt; no mock upstream scenario change; no benchmark scenario/threshold change (`0022`-`0024`); no change to
  0005/0006/0008/0009/0010a/0010b/0012/0013a/0013b frozen fixtures, oracles, thresholds, mutation logs or smoke cases.
- No CONCURRENT multi-process sharing of state; emulator state is process-local and per account runtime.

## Section H pins (every existing test/file the implementation edits, and why)

1. **Config registry/defaults:** `src/Ghcp/Features/GhcpConfiguration/GhcpConfigKeyRegistry.cs:103,106`
   `AppliedInThisBuild: false` -> `true` (owner `"0015"` unchanged); `GhcpConfigFile.cs:55,71` (current base
   `7d7ea413`) add the two `Effective...` production default lines: `EffectiveResponsesOfficialEmulator` at `:56`
   (after the `:55` property) and `EffectiveResponsesOfficialEmulatorTtlSeconds` at `:73` (the line after the TTL
   property, which shifts from `:71` to `:72` once the boolean effective line is inserted at `:56`) — false / 14400.
   `EveryTypedKeyRoundTripsIntoItsProperty` (`:188-264` already round-trips both emulator keys) and
   `EveryRegistryKeyHasAnOwnerAndTheNamesAreUnique` (`:105`) stay green; new
   `ResponsesEmulatorSelectionTests.RegistryKeysAreAppliedWithOwner0015AndNotPending` pins the flip.
   **Mandatory pending-key re-pin (current base `7d7ea413`):** all three pending-key fixtures already name
   `responsesOfficialEmulator (0015)` (0011b H6-H8 landed in #51):
   `GhcpConfigResilienceTests.PendingKeysAreListedOnceWithTheirGoals` `:93-102`,
   `GhcpOptionsResolverTests.PendingKeysWarnOnce` `:217-224`, `tests/Ghcp.HostTests/ConfigCommandTests.cs:146-156`
   `PendingKeysPrintOneWarningNamingAllOfThem`. Both 0015 keys become applied, so re-pin them per 0011b H6-H8's
   recorded fallback: use `m365 (0019b)` with the proven object shape
   `{"m365":{"endpoint":"https://delve.office.com/api"}}` combined with each test's other fixture fields (e.g.
   `{"responsesOfficialEmulator":true,"upstreamQueueConcurrency":1,"m365":{"endpoint":"https://delve.office.com/api"}}`
   for the Codec and ConfigCommand cases, and
   `{"responsesOfficialEmulator":true,"m365":{"endpoint":"https://delve.office.com/api"}}` for the options case; never
   `"m365":true`, which hard-fails `ConfigFileReader`/`EnsureObject`) while 0019b core implementation (PR #54) is
   unmerged; if no pending key remains, assert `DescribePendingKeys`/the command warning equals the registry-derived
   pending list (empty) and record the chosen key in evidence. The tests' executed counts do not change.
2. **Runtime options and mapping:** `src/Ghcp/Features/GhcpConfiguration/GhcpRuntimeOptions.cs` add
   `ResponsesOfficialEmulator` false and `ResponsesOfficialEmulatorTtlSeconds` 14400; `StartCommand.cs:470-482` map
   `options.File.EffectiveResponsesOfficialEmulator` / `...TtlSeconds` (alongside `:473-475`). No CLI flag/env.
3. **Shaping options and hosting:** `src/Ghcp/Kernel/Wire/ResponsesShapingOptions.cs:4-7` add trailing
   `bool ResponsesOfficialEmulator = false`; `src/Ghcp/Hosting/GhcpApplication.cs:105-109` passes
   `options.ResponsesOfficialEmulator`; application-stop cleanup disposes every runtime's emulator state
   (`src/Ghcp/Hosting/GhcpApplication.cs:318-329`). No new DI service beyond existing singleton options/accessor;
   `ResponsesResourcesHandler` constructor unchanged (reads runtime state).
4. **Wire selection:** `WireSelectionOptions.cs:8-10` add trailing `ResponsesEmulator = false`;
   `WireSelector.cs:76-102` SelectResponses native branch picks `Translated` when the option is true; existing
   `WireSelectorTests` (3-arg selectors), `ThreeByThreeMatrixTests` (`:77-82`), `CrossWireSelectionConfigTests`,
   `BridgeSelectionConfigTests`, `CopilotResponsesWireRequestTests.cs:53-56` stay green with no edit (default false).
5. **Per-runtime state and startup:** `AccountRuntime.cs:50` type `ResponsesEmulatorState?` (replace `object?`);
   `RoutedAccountStartup.cs:86-124,189-218` create a state when `options.ResponsesOfficialEmulator` else null; add
   exactly these seven rows to `.harness/slice-dependencies.txt` and `slice-map.md`:
   `ResponsesEmulator -> MessagesCountTokens`, `ResponsesEmulator -> OpenAiResponsesProtocol`,
   `ResponsesEmulator -> ModelCatalog` (exact `ModelCatalog.FindById` lookup + `CopilotModel.Capabilities.TokenizerName`
   for local `input_tokens`), `ResponsesResources -> ResponsesEmulator`, `ResponsesResources -> ModelCatalog`
   (`ResponsesResourcesHandler` passes `runtime.Catalog` to the local estimator), `GenerativePipeline ->
   ResponsesEmulator`, `AccountRouting -> ResponsesEmulator` (`AccountRuntime.ResponsesEmulator` type). No
   `ResponsesEmulator -> ModelResolution` or `ResponsesResources -> ModelResolution` row. Existing
   `AccountRoutingRouteTests`, `MultiAccountIsolationTests`, `AccountHostnameRoutingTests`,
   `AccountRoutingRuntimeTableTests` stay green (no state assertions change; new routed isolation case lives in
   `ResponsesEmulatorParityTests`).
6. **Runner integration:** `GenerativePipelineRunner.cs` (stay <= 800; new code in new partial
   `GenerativePipelineRunner.Emulator.cs`), `.Fallback.cs` (server-attempt emulator plan/effective input),
   `.Streams.cs` (decoration/persistence hooks), `.Responses.cs` (frame pipeline decoration/terminal callback);
   `GenerationPlan` gains emulator context, `GenerationOutput` gains `TranslatedResponsesEmulator`;
   `ResponsesChatBridgeRequest.cs:37-45` / `ResponsesMessagesRequest.cs:39-47` accept `emulatorPrepared: true` and skip
   the store-false 400 only then (default callers unchanged). All 0009/0010a/0010b/0012/0008 tests stay green; no
   existing test assertion changes.
7. **Responses encoders/echo and frame pipeline:** `OpenAiResponsesProtocol/OpenAiResponsesAdapter.cs` add a rescan seam
   (or expose scanner parse); new `OpenAiResponsesProtocol/ResponsesResponseDecoration.cs` (record + writer for the
   seven fields); `OpenAiResponsesResponseEncoder.cs:266-437` and `OpenAiResponsesStreamEncoder.cs:77-100,460-580`
   accept trailing optional decoration + terminal response callback (defaults keep every 0009/0010a/0010b byte and
   effect identical). `OpenAiResponsesStreamEncoder.cs` is **783 lines on base**, so it must be split into a partial
   (e.g. `OpenAiResponsesStreamEncoder.Decoration.cs`, stream-encoder declarations partial) before adding the
   decoration/terminal-callback code; the main file stays <= 800 and `.harness/loc-ratchet.txt` gains no row.
   `OpenAiResponsesEcho.cs` unchanged (echo still writes legacy fields when no decoration);
   `CopilotResponsesWire/ResponsesStreamFramePipeline.cs:14-52` accepts optional decoration/terminal callback after the
   identity patch (default null keeps every 0008 frame byte identical). No 0008/0009/0010a/0010b fixture/oracle edit.
8. **Resources handler local branch:** `ResponsesResourcesHandler.cs` keeps syntax/guard/schema/query validation and
   error envelope order; when the captured runtime's emulator state is non-null, retrieve/list/delete/input_tokens call
   the local seam instead of `DispatchAsync` (no admission/retry/diagnostic headers); local 404 uses
   `ProxyErrorKind.LocalRefusal` status 404 so the OpenAI envelope type is `invalid_request_error` (no new
   `ProxyErrorKind`, no edit to `ErrorDialectTests`/`ProxyErrorBody`). Existing `ResponsesResourcesTests`/
   `ResponsesResourcesEdgeTests` stay green (emulator default off, fixtures untouched).
9. **Test helpers/timeouts:** `tests/Ghcp.HostTests/HostFixture.cs:85-129,177-237` add trailing optional
   `responsesOfficialEmulator = false`, `responsesOfficialEmulatorTtlSeconds = 14400` to `BuildOptions`/`StartAsync`
   (forwarded to `GhcpRuntimeOptions`); `tests/Ghcp.HostTests/RoutedHostApp.cs:56-83` add trailing optional
   `responsesOfficialEmulator = false`; `tests/Ghcp.HostTests/HostTestTimeoutPolicyTests.cs:19-47` add
   `typeof(ResponsesEmulatorParityTests)` and `typeof(ResponsesEmulatorConfigTests)` to `OtherChangedTests` (not
   `NewRouteTests`; the TTL case injects `FakeTimeProvider` explicitly);
   `tests/Ghcp.CodecTests/CodecTestTimeoutPolicyTests.cs` add `typeof(ResponsesEmulatorStateTests)`,
   `PrepareTests`, `DecorateTests`, `ResourcesTests`, `InputTokensTests`, `SelectionTests`, `ProvenanceTests`,
   `ThresholdsTests`, `MutationPlanTests`, `MatrixCoverageTests` to the `Inspect` list.
10. **Naming/fixture roots:** `.harness/NamingGuard.fs:245-255` needs **no edit**: new roots
    `tests/Ghcp.CodecTests/Fixtures/ResponsesEmulator` and `tests/Ghcp.HostTests/Fixtures/ResponsesEmulator` mirror the
    new slice folder `ResponsesEmulator` (R5/R7) and do not enter `crossSliceFixtures`. New classes all end in `Tests`;
    existing class/method names unchanged.
11. **CI:** `.github/workflows/ci.yml` — add one capture step immediately after the last existing capture step on the
    branch base (on `462beb2c`: after the 0013b step at `:203-206`; on merged base `7d7ea413`: after the 0016a step at
    `:219-222`) with the R-COUNTS command and `GHCP_CI_CODE_COMMIT` env; no other workflow edit, no SHA pin change.
    If 0016b (PR #53) or 0016c land first, the 0015 step goes after their step instead (0016c after 0016b).
12. **Smoke:** new `.harness/SmokeResponsesEmulator.fs`; add one call in `.harness/Smoke.fs` after the last existing
    smoke module call on the branch base (on `462beb2c`: after `SmokeAccountRegistry.run` at `:697`), `#load
    "SmokeResponsesEmulator.fs"` in `.harness/All.fsx` after the last existing load (on `462beb2c`: after
    `SmokeAccountRegistry.fs` at `:74`) and before `Smoke.fs`, and the compile include in
    `.harness/Ghcp.Harness.fsproj` after the last existing include (on `462beb2c`: after `SmokeAccountRegistry.fs` at
    `:87`); new `docs/evidence/0015-responses-emulator/smoke-expected.json` (three names); no edit to any other goal's
    smoke-expected or existing smoke case. On merged base `7d7ea413` the last module is `SmokeObservability.run`
    (`.harness/Smoke.fs:701`, `All.fsx:78`, fsproj `:91`), so insert after those; if 0016b (`SmokeDashboardAccounts`)
    or 0016c (`SmokeDashboardRefresh`) land first, insert after their module/entries instead.
13. **Mock:** no `tools/Ghcp.MockUpstream` source edit required; existing endpoints/catalog/scripts cover the new Host
    and smoke cases (if a distinct response id is needed the test scripts it through `MockControlState.SetScript` or
    its own wrapper; no shared mock behavior change).
14. **Existing frozen suites stay untouched:** `ResponsesParityTests`, `ResponsesResourcesTests`,
    `ResponsesResourcesEdgeTests`, `ResponsesChatBridgeParityTests`, `ResponsesChatBridgeConfigTests`,
    `ResponsesChatBridge*Tests`, `CrossWire*Tests`, `ThreeByThreeMatrixTests`, `BridgeSelectionConfigTests`,
    `GhcpConfigResilienceTests`, `GhcpOptionsResolverTests`, `ConfigCommandTests`, 0008/0009/0010a/0010b/0012/0013a/
    0013b fixtures/oracles/thresholds/mutations/smoke-expected — except the mandatory H1 pending-key re-pin on the
    current base. No fixture file of another goal is edited or regenerated.
15. **Design docs (implementation PR):** `docs/design/parity-matrix.md` (ROUTES `:20`, bridge `:90`, new emulator
    protocol/status/config rows, delta wording for `responses-response-bytes` and `tokenizer`, no new delta id),
    `docs/design/canonical-ir.md` (section 2/4/5/7 notes listed in G), `docs/design/slice-map.md` + `.harness/slice-dependencies.txt`
    (new slice types and the seven dependency rows of G/H5), `docs/design/security.md` (emulator in-memory state/logging),
    `docs/design/harness-and-ci.md` (capture step/smoke/evidence root), `docs/design/aot-and-dependencies.md` (no new
    package; TimeProvider timer note), `docs/design.md` (row stays Ready; first word `Done` only at the merging PR),
    `.harness/evidence-frozen.txt` (append `0015-responses-emulator` at merge). `docs/design/performance.md` unchanged.
16. **Evidence/probes (new, own root):** `docs/evidence/0015-responses-emulator.md`,
    `docs/evidence/0015-responses-emulator/{count-thresholds.json,smoke-expected.json,probes/,mutations/}`; own
    `artifacts/counts/0015`, `artifacts/0015/base/`. No other goal's evidence tree or threshold/filter/self-test
    constant edited.
17. **No new guard/self-test:** `.harness/GuardRegistry.fs`, `.harness/Cli.fs`, `.harness/Gate.fs` unchanged; no
    `--goal`/`evidence-clauses` receipt; no `selftest-expected.json`.
18. **Locale/line limits:** new files <= 800 lines (hand-written <= 1,000; no ratchet row); partial splits required
    before adding lines to the two files near the cap — `GenerativePipelineRunner.cs` (459 lines on merged base;
    already split into partials, so add `GenerativePipelineRunner.Emulator.cs`) and
    `OpenAiResponsesStreamEncoder.cs` (783 lines on base); other runner/emulator seams also prefer partial files.
19. **Error dialect:** local 404 uses `LocalRefusal` -> `invalid_request_error` as pinned, no edit to
    `ProxyErrorBody.TypeFor`/`ErrorDialectTests`; all existing error fixtures stay byte-identical.
20. **Stop/report:** if a pinned existing test cannot stay green
    without an assertion change beyond Section H, stop and report instead of editing it.

## Change log

- **Activation (2026-12-27, contract lane, base `462beb2c`).** Replaced the 26-line Provisional stub with the full
  contract body:
  - Reference map re-pinned to `462beb2c` and ghc-proxy `ee0b3d56`; verified every consumed surface on current main
    (responses routes/handlers/resources, bridge request encoders and store rules, `WireSelectionOptions`/selector
    ladder, `GhcpConfigKeyRegistry`/`GhcpConfigFile`/`GhcpRuntimeOptions`/`StartCommand`/`GhcpApplication`,
    `AccountRuntime.ResponsesEmulator` slot and routed/legacy startup, `ResponsesStreamFramePipeline`/identity/terminal
    observer, `OpenAiResponsesResponseEncoder`/`StreamEncoder`/`Echo`, `CopilotResponsesPatchPlan` store effect,
    `MessagesCountTokens` tokenizer reuse, frozen 0010a/0010b store-rule fixtures, `HostFixture`/timeout lists/
    NamingGuard/ci.yml/smoke modules). Corrected the 0010a out-of-scope wording: the emulator does not resolve
    `item_reference` (native 0008 filters it; bridge cells keep the 400).
  - Scope pinned: A config/slice/state/prepare/decoration/persistence/resources/input_tokens; B selection tier
    `Translated` and create/resource integration with 0010a/0010b/0012/0013a interactions, error table, memory/logging/
    security; C five Codec fixture/behavior groups (24+1 prepare, 14 decorate, 13 resource, 12 input-tokens, 8
    selection/config, 7 evidence); D Codec totals **95** (state 16 + 25+14+13+12 + 8 + 7); E Host **24 parity + 2 config = 26**; F mock reuse, 3 smoke
    cases, CI step after the last capture step on the branch base, probes (reference generator + mdast table/mutation parsers + fixture claim + generator
    check) and evidence layout; G design-doc edits.
  - Mechanical Done-when: R-COUNTS table (12 rows; Codec 95 + Host 26 = 121; AOT parity), R-SELFTEST literal existing
    cases, base-red plan on `462beb2c` (zero-test TRX exit 8 for all 10 Codec + 2 Host new classes, real display names
    recorded on head, unchanged existing suites kept green, smoke JSON red for the three names, start check), 19
    mutations `e001`-`e019` with fully qualified proof display names and one physical line each (new-file lines are
    planned targets recorded in `<id>.json`), constraints, Section H pins (config/options/hosting/selection/startup/
    runner/encoders/frame pipeline/resources handler/test helpers/CI/smoke/design/evidence/no new guard/stop-report).
  - Size re-costed to **13.0 h** (band **12-14.5 h**) against 0009/0010a/0010b/0013b/0016a; seam analysis of five
    seams; no clean <= 12 h split; **owner decision needed**: waive 12 h for one 13.0 h contract (recommended) or
    split 0015a (~11.5-12.75 h) / 0015b (~4.5-5.5 h, total ~16-18 h). Status awaited the owner decision; the full body
    below was otherwise dispatch-ready.
- **Contract review r1 fixes (2026-12-27, PR #49 head `7ca246f3`, reviewer report
  `Q:/.tools/.temp/0015-contract-review-r1-7ca246f3.md`).** Docs-only contract corrections; no product code; status
  awaited the owner decision.
  - P1-1 mutation proof citations: e004 drops the Host citation (the Codec selection test fails; Host create flow does
    not gate on tier) and pins `WireSelector.cs:86`; e011 proof is now
    `ResponsesEmulatorParityTests.PreviousResponseIdContinuationExpandsUpstreamInput` (row 3 asserts
    `previous_response_id = first.id`); e013 Host row 17 now advances exactly 5,000 ms at the TTL boundary
    (`ExpiresAt <= now`); e014 pins `TwentyThousandInsertsStayWithinTenThousandEntries` to assert the <= 10,000 bound
    after every write (max over the run); e018 drops `ResourceRoutesValidateQueryLocallyAndNeverCallUpstream` (query
    400s precede the local/upstream branch) and keeps the two Host retrieves/delete tests.
  - P2-1 re-pinned ghc-proxy `ee0b3d56` anchors: `emulator.ts` reject 45-53, prepare 55-85 (`:327-344` input
    normalization, `:68` shouldStore, `:70-77` payload), decorate 87-101, persist 103-117, get 118-129, list/delete
    131-183, estimate 185-194, resolve effective input 197-224, continuation 226-309, build history 311-325, conversion
    346-439, normalize 441-458, `createConversationRef` 460-464, conversation reference/id helpers 466-496;
    `responses-emulator-state.ts` defaults 10-11; `config.ts` defaults 91-92; `resource-dispatcher.ts` 37-41; same in
    Why/Starting point (`emulator.ts:55-194`, `config.ts:91-92`).
  - P2-2 exact-model `input_tokens` lookup pinned in the `ResponsesEmulator` slice via
    `runtime.Catalog.FindById(payload.model ?? "")` (`ModelCatalog.FindById`) plus
    `CopilotModel.Capabilities.TokenizerName`; slice dependencies are now seven rows (adds `ResponsesEmulator ->
    ModelCatalog` and `ResponsesResources -> ModelCatalog`; no ModelResolution rows) in G and H5.
  - P2-3 default-off assertions corrected: the captured upstream `/responses` request carries `store:false`
    (`CopilotResponsesPatchPlan.cs:103`), and the passthrough response has no `conversation` or `store` key added
    (`ResponsesEmulatorConfigTests.DefaultConfigKeepsStatelessPassthrough`, smoke
    `emulator-default-off-passthrough`, Done-when behavior checks).
  - P2-4 sequencing with PR #47/#48: Section H1 adds the conditional pending-key re-pin for
    `GhcpConfigResilienceTests.PendingKeysAreListedOnceWithTheirGoals`, `GhcpOptionsResolverTests.PendingKeysWarnOnce`
    and `tests/Ghcp.HostTests/ConfigCommandTests.cs` (`PendingKeysPrintOneWarningNamingAllOfThem`) per 0011b H6-H8
    fallback; CI/smoke insertion is phrased after the last existing capture step / smoke module on the branch base
    (with 0016a merged first, after 0016a's step/module), keeping `462beb2c` line anchors as base facts only.
  - P3: scanner `StoreChanged` line `:232`; `src/Ghcp/Hosting/GhcpApplication.cs` explicit path; `EffectiveUseFunctionApplyPatch`
    at `:21` and `EffectiveResponsesOfficialEmulator`/`...TtlSeconds` at `GhcpConfigFile.cs:36`/`:51` (e001/e002
    updated); `OpenAiResponsesStreamEncoder.cs` (783 lines) named as requiring a partial split in Section H7/H18 and
    Done-when 1; seam (a) arithmetic A = 4.5 h (~11.5-12.75 h); TTL rule drops "(integer)"; design.md row
    prerequisite cell updated to `0008, 0010a, 0010b, 0012, 0013a` when the status changes.
- **Contract review r2 fixes (2026-12-27, PR #49 head `41cd1f39`, reviewer report
  `Q:/.tools/.temp/0015-contract-review-r2-41cd1f39.md`).** Docs-only; no product code; status awaited the owner
  decision at r2; counts unchanged (121 cases, 19 mutations).
  - N2-1: H1 and the Done-when Start check now use the proven object shape
    `{"m365":{"endpoint":"https://delve.office.com/api"}}` combined with each test's other fixture fields (e.g.
    `{"upstreamQueueConcurrency":1,"m365":{"endpoint":"https://delve.office.com/api"}}` for H6/H8) instead of the
    hard-failing `{"m365":true}`.
  - N2-2: merged current `origin/main` (includes PR #46 0014 contracts and PR #47 0011 contracts) into the branch so
    the CI merge-tree ancestor check passes and guards/tier-1/egress-deny run; the branch goal file stays the only
    0015 edit and design anchors (`parity-matrix` `:20`, `:90`, `canonical-ir` `:127`) are unchanged by the merge.
  - P3-1: residual `responses-emulator-state.ts` anchors re-pinned (`resolveTtlSeconds` 57-63, sweep 96-110,
    `totalEntries` 112-118, `pruneMap`/`readMap` 120-138, `writeMap` 140-154, `deleteMapEntry` 156-161,
    deletion-flag helpers 163-197/`deletionMap` 199-206, prune/evict/enforce 208-253, returned API 255-359).
  - P3-2: `EffectiveResponsesOfficialEmulatorTtlSeconds` lands at `GhcpConfigFile.cs:51` (the line after the TTL
    property, which shifts from base `:49` to `:50` after the `:36` insert); Scope A, H1, e002 and the P3 note updated.
- **Owner waiver (2026-12-27, PR #49, owner decision item 78).** Owner waived the 12 h rule for 0015 as one contract /
  one PR: 13.0 h honest size (band 12-14.5 h), split analysis found no clean <= 12 h split, approved under the owner
  standing rule (>12 h goal review-confirmed not cleanly splittable, <=24 h approved without asking). Status is `Ready`
  with the dated waiver text; Size conclusion, Section G/H15/20 updated; `docs/design.md` goal-table row 0015 is `Ready`
  with the waiver note and prerequisite set `0008, 0010a, 0010b, 0012, 0013a`, and operator decision-log row D19
  records the standing size rule and waiver. Merged `origin/main` `984df9ab` (PR #50 Goal 0011a) at the same time;
  counts unchanged (121 cases, 19 mutations, 3 smoke).
- **Contract review r4 fixes (2026-12-28, PR #49 head `a6378d50`, reviewer report
  `Q:/.tools/.temp/0015-contract-review-r4-a6378d50.md`).** Docs-only; no product code; counts unchanged (121 cases,
  19 mutations, 3 smoke); waiver/status text unchanged.
  - R4-1: merged-main state refreshed through `7d7ea413` (0011a/b/c Done #50/#51/#52, 0016a Done #48, 0016b PR #53 open,
    0016c Ready, 0014a/b Ready, 0019b/0019c contracts merged #43 with 0019b core implementation PR #54 pending);
    `design.md` 0015 row re-pinned `:194` -> `:195` and `canonical-ir` example `:553-554` -> `:555-556`; 0016a and
    0011a/b/c composition bullets reworded present-tense; out-of-scope 0011 wording updated.
  - R4-2: H1 re-pin is now mandatory on current base `7d7ea413` (three pending-key tests already name
    `responsesOfficialEmulator (0015)`): Scope A, repo map, Start check, H1, test 7, H14 and the Done-when pending
    assertion updated; test 7 asserts `DescribePendingKeys` excludes both 0015 keys and lists `m365 (0019b)` while
    0019b core implementation (PR #54) is unmerged; fixtures use the proven `m365` object shape combined with each
    test's other fields.
  - R4-3: CI/smoke ordering notes name current base (`ci.yml:219-222` 0016a capture; `Smoke.fs:701`, `All.fsx:78`,
    fsproj `:91` `SmokeObservability`) and add pending notes for 0016b (`SmokeDashboardAccounts`, PR #53) and 0016c
    (`SmokeDashboardRefresh`).
  - R4-4 (low-risk re-anchors only): `AccountRuntime.cs:50`; `GhcpApplication.cs:105-109,318-329`;
    `ResponsesResourcesHandler.cs:22-398`/retrieve guard `:56` and e018 target `:56`;
    `CopilotResponsesPatchPlan.cs:103`; `GhcpConfigFile.cs` current properties `:55`/`:71` with planned effective lines
    `:56`/`:73` (e001/e002 targets); `GenerativePipelineRunner` split partials named (main file 459 lines) in repo map,
    gate check and H18.
- **Implementation review r1 fixes (2026-12-28, PR #59 head `09ae862a`, reviewer report
  `Q:/.tools/.temp/pr59-opus-review-r1-09ae862a.md`).** P1: `DeviceAuthenticationFlow.BuildRuntime` now uses the shared
  `RoutedAccountStartup.CreateEmulator` factory so dashboard-added accounts with `responsesOfficialEmulator:true`
  attach emulator state, and `AccountRegistry.RemoveAccountAsync` disposes the removed runtime's emulator state after
  the removal commits. P2: removed dead `CurrentInputFromRoot`, `PruneExpired`, `Settings.Enabled` and the unused
  `Prepare` clock/ttl parameters; hoisted `ResponsesStreamFramePipeline` parse options; added the ResponsesEmulator
  `.sse` `.gitattributes` whitespace entry. Added Host regression method 25
  (`DashboardAddedAccountUsesEmulatorAndRemovalDisposesState`); current counts are Codec 95 + Host 27 = 122; 19
  mutations and 3 smoke cases unchanged.
