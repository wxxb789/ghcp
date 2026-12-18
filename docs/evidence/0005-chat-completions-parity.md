# Goal 0005 evidence - Chat Completions parity (Part A)

Branch: `feat/0005-chat-completions-parity`, base `de74e8ba95e7e058e2b1f8b4f965bbda5baa5c8d`; Part A is
committed at `00871c06a77a0de530330089ff67d4fb29bd640c` with review round 1 at
`be99f9578707de4a18b2bd01f335455c47b92f60` and the single-pass streaming request path at
`29dd83603c82b2480b84c24d8e557d6b9613b36c`. Host: Windows 11 (win-x64), .NET SDK 11.0.101; Bun 1.4.5; ghc-proxy v0.12.6 at
`a2ace268cae2ffef08ea228d3b350da9bf089b71` (read-only reference at `Q:/repos/ghc-proxy`).

## Cut line (pre-agreed, exercised)

Part B (`deprecated-field-guard` B2 and `bench micro` B3, with their proof rows, `harness-and-ci.md` guard row,
`performance.md` micro entry and the dated OpenAI deprecation citation) moved whole to
[`goals/0005b-deprecated-field-guard-bench-micro.md`](../../goals/0005b-deprecated-field-guard-bench-micro.md)
(Ready, prerequisite 0005). Every Part A clause and proof row shipped; no Part A row was thinned. The temporary
guard/micro work is not present in this tree.

## P-V deferral

Probe P-V (`X-GitHub-Api-Version`) is deferred to 0006 activation per operator Q2 (2026-12-17). Neither the
implementer nor any test contacts Copilot; generative POSTs keep `x-github-api-version: 2025-04-01` and the
catalog GET keeps `2026-08-01`.

## Part A commands and results (fix round 2 final gate)

| Check | Command | Exit |
|---|---|---|
| Full gate | `env -u CI NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx gate --json` | 0 |
| Build (Release, warnaserror, locked restore) | same gate, `build` check | 0 |
| Format | same gate, `format` check | 0, no formatting changes |
| JIT CodecTests | same gate, `test` check | 0, 802/802 |
| JIT HostTests | same gate, `test` check | 0, 362/362 |
| JIT vs AOT CodecTests | same gate, `test-aot` check | 0, JIT 802 / AOT 802, both 0 failed, 802 equal |
| Egress | gate `test`, `test-aot`, `test-egress` | 0 violations (codec 2 loopback connects, host 173, AOT 2); self-check passed |
| Smoke (published win-x64 binary) | same gate, `smoke` check | 0, 24 checks |
| Guards | gate `guards` | 0 findings each; `self-test` 307 cases; secrets no leaks |

### Filtered counts (JIT, release, `--no-build`)

All commands exited 0. Thresholds are from `goals/0005-chat-completions-parity.md`.

| Filter | Project | Passed | Minimum |
|---|---|---:|---:|
| `/*/*/JsonStreamRewriter*/*` | `Ghcp.CodecTests` | 47 | 30 |
| `/*/*/CopilotChatWire*/*` | `Ghcp.CodecTests` | 114 | 70 |
| `/*/*/CopilotChatFrame*/*` | `Ghcp.CodecTests` | 46 | 20 |
| `/*/*/OpenAiChatRequestValidator*/*` | `Ghcp.CodecTests` | 152 | 50 |
| `/*/*/ChatLegacyUpgrade*/*` | `Ghcp.CodecTests` | 25 | 12 |
| `/*/*/SubagentMarker*/*` | `Ghcp.CodecTests` | 24 | 18 |
| `/*/*/InitiatorResolution*/*` | `Ghcp.CodecTests` | 26 | 18 |
| `/*/*/ModelResolution*/*` | `Ghcp.CodecTests` | 14 | 8 |
| `/*/*/PassthroughDecision*/*` | `Ghcp.CodecTests` | 8 | 4 |
| `/*/*/ChatParity*/*` | `Ghcp.HostTests` | 46 | 24 |

JIT/AOT per RID on this host: win-x64, JIT 802/0 failed, AOT 802/0 failed (34.81 MB). Tier-1 linux-x64/osx-arm64
and Linux/macOS smoke are verified by PR CI on the pushed head (not run on this Windows host).

### Gate block (`gate --json`, exit 0)

```text
PASS build            Release, warnaserror, locked restore
PASS format           no formatting changes
PASS harness-compile  harness compiled for net10.0 with no targeting-pack download (SDK 11.0.101 (pinned .NET 10 SDK 10.0.405 is not installed on this host); ref pack 10.0.16)
PASS loc-guard        0 findings, 425 source files
PASS naming-guard     0 findings, 374 C# files
PASS platform-guard   0 findings
PASS slice-deps-guard 0 findings
PASS workflow-guard   0 findings
PASS filetype-guard   0 findings
PASS lockfile-guard   0 findings
PASS dependency-guard 0 findings
PASS secret-log-guard 0 findings
PASS egress-guard     0 findings, 4 files under tests/
PASS secrets          no leaks
PASS self-test        307 guard cases
PASS test             codec: 802 tests, 0 failed (egress: 0 violations, 2 loopback connects, 0 pending, self-check passed); host: 362 tests, 0 failed (egress: 0 violations, 173 loopback connects, 0 pending, self-check passed)
PASS test-aot         JIT 802 tests/0 failed; AOT 802 tests/0 failed (34.81 MB); jit egress: 0 violations, 2 loopback connects, 0 pending, self-check passed; aot egress: 0 violations, 2 loopback connects, 0 pending, self-check passed
PASS test-egress      30 cases, 0 failed (default mode)
PASS smoke            24 smoke checks
```

`CI` is unset only for the local harness precheck (the host exports `CI=true`, which demands the pinned .NET 10
SDK); `NuGetAudit=false` is only a host environment setting (nuget.org is not reachable from this host). No
harness command sets either. The smoke binary was published by the gate at the final source tree.

### Smoke output (`smoke --no-publish`, exit 0, 24 checks)

```text
PASS m365 duplicate backend (exit 2, ghcp: --auth-backends contains duplicate backend 'winrt'.)
PASS m365 removed helper flag (exit 2, normal unknown-option exit 2)
PASS m365 backend status (exit 0, [{"backend":"winrt",...},{"backend":"msal",...}])
PASS chat-non-stream /chat/completions (status 200, 457 bytes)
PASS S1 upstream shape /chat/completions (shaped true, x-initiator Some "agent", x-interaction-type Some "conversation-agent")
PASS chat-stream /chat/completions (status 200, 49301 bytes, [DONE] true)
PASS chat-non-stream /v1/chat/completions (status 200, 457 bytes)
PASS S1 upstream shape /v1/chat/completions (shaped true, x-initiator Some "agent", x-interaction-type Some "conversation-agent")
PASS chat-stream /v1/chat/completions (status 200, 49301 bytes, [DONE] true)
PASS upstream-500 passthrough (status 500, body {"error":{"message":"mock upstream error","type":"upstream_error"}})
PASS upstream-429 passthrough (status 429, body {"error":{"message":"mock upstream error","type":"upstream_error"}})
PASS refused-upstream 500 error (status 500, type error)
PASS rejected-token-exchange exit (exit 1, token leaked false, output ghcp: token exchange failed: HTTP 401)
PASS non-loopback bind warning (exit 1, stderr ghcp: warning: binding 0.0.0.0 exposes the proxy to the network; ...)
PASS auth device-flow pending,token (exit 0, dpapi:v1: true)
PASS start from store chat S1 (status 200, 457 bytes)
PASS revokeCopilotTokens replay S1 (status 200, exchanges 2)
PASS import-ghc-proxy fixture (exit 0, sourceUnchanged=true)
PASS Goal 0004 BOM config, operator routes and banner (one config warning, operator routes OK, TCP connected after banner)
PASS Goal 0004 config hard failures (accountRouting exit 1; gheDomain exit 1)
PASS Goal 0004 env proxy and NO_PROXY (S1 200 via 127.0.0.1:... (2 proxy entries); S1 200 with NO_PROXY (0 proxy entries))
PASS Goal 0004 held S2 graceful drain (GenerateConsoleCtrlEvent(1, <pid>) succeeded; stdout: Shutting down gracefully...; S2 [DONE]; exit 0 in 0.04 s)
PASS Goal 0004c extra CA (trusted S1 200 (exact body); unset exit 1; unrelated exit 1)
PASS Goal 0004c SOCKS5 (S1 200 (exact body) via port 61753; {"method":"SOCKS5","authority":"127.0.0.1:61750","socksUser":"u","socksPassword":"p","greetingHex":"05020002","authenticationHex":"0101750170","addressType":1})
SMOKE: PASS (24 checks)
```

## Probes and oracle fixtures

`docs/evidence/0005-chat-completions-parity/probes/README.md` records the exact commands, Bun 1.4.5 and the
ghc-proxy commit `a2ace26`, with the generator scripts (`generate-request-fixtures.ts`,
`generate-response-fixtures.ts`, `generate-invalid-fixtures.ts`), the Q7 stream probe
(`stream-probe.ts`, `stream-probe.out.txt`), validation/order probes and `ct-probe.ts` / `ct-probe.out.txt`.
The generators produced 111 request fixtures, 35 response fixtures, 147 invalid-request fixtures and the S1
`bench/scenarios/s1/upstream.chat.*` oracle files. Every fixture carries `meta.deltas` as RFC 6902 patches
whose ids are restricted to the seven allowed delta ids; the integrity tests apply the patches and compare
canonical JSON/SSE. `probes/` also contains `bun-version.txt` and `ghc-proxy-commit.txt`.

## Fix round 2: effective tool declarations (Codex P1)

`OpenAiChatRequestValidator.Fields.cs` and the fast scanner previously resolved a named `tool_choice`
only against `tools`, while `CopilotChatPatchPlan` upgrades non-null `functions` into `tools` when
`tools` is absent or null. A request with legacy `functions` and a current named `tool_choice` was
therefore answered `400` even though op 0 makes the reference valid (design decision 15). The
single resolver `EffectiveToolDeclarations` now implements the op 0 rule once (`tools` when present
and non-null, else upgraded `functions`) and is shared by the scanner, the detailed validator and
`CopilotChatPatchPlan`; the scanner and validator use it for both `tool_choice` and `function_call`
references, and the scanner uses it for the last-tool checkpoint index.

The oracle generator was extended and re-run with ghc-proxy `a2ace26` / Bun 1.4.5 to pin the five
requested cases (oracles generated by `parseOpenAIChatPayload` + `OpenAIChatAdapter.toCapiPlan`):

| Case | Input | ghc-proxy oracle | ghcp expected | Fixture |
|---|---|---|---|---|
| a | `functions` + named `tool_choice` | 400 `tool_choice.function.name must reference a declared tool` | 200, upgraded `tools` + `tool_choice` + cache checkpoint | `CopilotChatWire/functions-tool-choice-named` (`legacy-upgrade`) |
| b | `functions` + `function_call:{"name":"f"}` | 200 `{model,messages}` (legacy fields ignored) | 200, upgraded `tools` + `tool_choice` + cache checkpoint | existing `CopilotChatWire/functions-named` (`legacy-upgrade`) |
| c | `tools` + `functions`, name only in `functions` | 400 custom reference error | 400 custom reference error | `invalid/tool-choice-only-in-functions-with-tools` (`deltas: []`) |
| d | name absent from both | 400 custom reference error | 400 custom reference error | `invalid/tool-choice-undeclared-with-tools-and-functions`, `invalid/functions-tool-choice-undeclared` (`deltas: []`) |
| e | `tools: null` + `functions` + named `tool_choice` | 400 custom reference error | 200, upgraded `tools` replaces null + `tool_choice` + cache checkpoint | `CopilotChatWire/functions-tool-choice-named-tools-null` (`legacy-upgrade`) |

The sibling `tool_choice: null` + `function_call:{"name":"f"}` case is pinned by
`CopilotChatWire/functions-tool-choice-null-function-call` (`legacy-upgrade`). The deterministic
differential corpus grew from 600 to 704 cases (`600` random plus `8 x 13` legacy
declaration/reference combinations) so the scanner, detailed validator and full validation path
must agree on accept/reject and facts for every combination.

## Review round 1 allocation check (F3) and fix round 1b

Measured on Windows 11, win-x64, SDK 11.0.101, Release. The local `AllocProbe.csproj` in the OS
temp directory runs the same 975-byte S1 through validation, plan creation and rewriting with 1,000
warm and 1,000 measured iterations (`GC.GetAllocatedBytesForCurrentThread`). It runs the first S2
chunk 1,000 times in one warm in-memory stream through `WriteStreamAsync`, measuring
`GC.GetTotalAllocatedBytes(true)` and dividing by 1,000. S2 includes the SSE reader, framing and
writes to a pre-sized sink; input and sink storage are excluded. The probe checks that the stream
completes with the full expected byte count.

| Scenario | Committed baseline | Review round 1 | Fix round 1b | Goal 0005b threshold |
|---|---:|---:|---:|---:|
| S1 request | 41,472 B/request | 41,432 B/request | 2,504 B/request | <= 4 KB/request (met) |
| S2 chunk | 5,057 B/chunk | 2 B/chunk | 2 B/chunk | <= 256 B/chunk (met in this probe) |

Round 1b replaces the request DOM with the section A single-pass design: `OpenAiChatRequestScanner`
validates the zod rules and records compact facts in one read-only `Utf8JsonReader` pass
(`RequestFactsScanner` owns UTF-8/BOM framing and duplicate-key detection); `CopilotChatPatchPlan`
builds its op list from those facts; and `JsonStreamRewriter.RewriteInto` walks the input once from
`Utf8JsonReader` into a `Utf8JsonWriter` over a pooled `JsonRewriteBuffer`, copying untouched spans
verbatim and applying the patch vocabulary. `OpenAiChatRequestFacts.Root` lazily re-parses the DOM
only for the streaming-vs-DOM equivalence reference; the product request path never reads it.
The S1 probe breakdown is validate 288 B, plan 1,896 B, rewrite 280 B (new pooled buffer per
iteration, matching the runner), full 2,504 B/request. The S1 output equals the DOM-path output
exactly on all 111 request fixtures and the 200-request deterministic generated removal corpus
(`StreamingPathMatchesDomPathForEveryFixture`). These
diagnostic measurements do not substitute for the 0005b `bench micro --job short` gate or change
either threshold.

## Mutation proofs

The logs record one mutation per run on a committed tree. `rw-identity`, `rw-wildcard-index-0` and
`lossy-null-drop-counted` were recorded from `00871c06a77a0de530330089ff67d4fb29bd640c`; all other
rows were re-run on merge commit `52c5e8a2365a79f753a16c891d892187b09a3227` (`origin/main`
`fa6bfe147fe66b1d01aa536b16a2c717aebf248d` merged into the goal branch) with the same product
changes and strengthened tests. `facts-stream-true` and `scanner-null-text-image` were recorded on
`7c3422ff4276096d341902f7149c9f7b70440af5` after unifying fallback facts with the scanner path.
The two fix-round-2 rows (`scanner-reference-ignores-functions` and `validator-reference-ignores-functions`)
were recorded on clean committed head `a926ef9e058aaa2585d8f8aebfe4320415c1fd47`, where the fix code and
its tests already exist. Raw stdout+stderr pairs are in
`docs/evidence/0005-chat-completions-parity/mutations/`. Each red log starts with `commit:`,
`command:`, `mutation: <path>:<line>`, `- <old>` and `+ <new>`; each green log carries `commit:`,
`command:` and `restored: <path>:<line>`. Each red log fails only its cited test and each green log
passes that same test. The test column below copies the failing test display name from the
corresponding red log, prefixed with its project/class.

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| `config-pending` | `src/Ghcp/Features/GhcpConfiguration/GhcpConfigKeyRegistry.cs:97` | `Ghcp.CodecTests.GhcpOptionsResolverTests.DeletedTokenShimKeyWarnsOnceAndIsNotPending({"chatCompletionsUseMaxCompletionTokens":[]})` | [red](0005-chat-completions-parity/mutations/config-pending.red.txt) | [green](0005-chat-completions-parity/mutations/config-pending.green.txt) | red |
| `config-warning` | `src/Ghcp/Features/GhcpConfiguration/GhcpOptionsResolver.cs:80` | `Ghcp.CodecTests.GhcpOptionsResolverTests.DeletedTokenShimKeyWarnsOnceAndIsNotPending({"chatCompletionsUseMaxCompletionTokens":"bad"})` | [red](0005-chat-completions-parity/mutations/config-warning.red.txt) | [green](0005-chat-completions-parity/mutations/config-warning.green.txt) | red |
| `decision-unknown-model` | `src/Ghcp/Features/GenerativePipeline/PassthroughDecision.cs:29` | `Ghcp.CodecTests.PassthroughDecisionTests.UnknownModelStillUsesPassthroughPatched` | [red](0005-chat-completions-parity/mutations/decision-unknown-model.red.txt) | [green](0005-chat-completions-parity/mutations/decision-unknown-model.green.txt) | red |
| `error-details` | `src/Ghcp/Kernel/ProxyErrors/ProxyError.cs:17` | `Ghcp.HostTests.ChatParityTests.ValidationFailureReturnsDetailsWithoutCallingUpstream` | [red](0005-chat-completions-parity/mutations/error-details.red.txt) | [green](0005-chat-completions-parity/mutations/error-details.green.txt) | red |
| `error-type` | `src/Ghcp/Features/ChatCompletions/ChatCompletionsErrorEncoder.cs:18` | `Ghcp.HostTests.ChatCompletionsHandlerTests.BadRequestBodyKeepsItsStatusCode` | [red](0005-chat-completions-parity/mutations/error-type.red.txt) | [green](0005-chat-completions-parity/mutations/error-type.green.txt) | red |
| `headers-new-request-id` | `src/Ghcp/Features/CopilotRequestHeaders/CopilotHeaders.cs:25` | `Ghcp.HostTests.ChatParityTests.UnauthorizedReplayReusesBytesAndInteractionIdWithANewRequestId` | [red](0005-chat-completions-parity/mutations/headers-new-request-id.red.txt) | [green](0005-chat-completions-parity/mutations/headers-new-request-id.green.txt) | red |
| `initiator-empty-fallback` | `src/Ghcp/Features/CopilotRequestHeaders/CopilotRequestContext.cs:32` | `Ghcp.CodecTests.InitiatorResolutionTests.EmptyClientSessionIdSuppressesTheSessionAliasAndTheHeader` | [red](0005-chat-completions-parity/mutations/initiator-empty-fallback.red.txt) | [green](0005-chat-completions-parity/mutations/initiator-empty-fallback.green.txt) | red |
| `initiator-empty-type-default` | `src/Ghcp/Features/CopilotRequestHeaders/InitiatorResolution.cs:33` | `Ghcp.CodecTests.InitiatorResolutionTests.ExplicitEmptyInteractionTypeSuppressesHeaderAndUsesInference` | [red](0005-chat-completions-parity/mutations/initiator-empty-type-default.red.txt) | [green](0005-chat-completions-parity/mutations/initiator-empty-type-default.green.txt) | red |
| `initiator-parent` | `src/Ghcp/Features/CopilotRequestHeaders/InitiatorResolution.cs:35` | `Ghcp.CodecTests.InitiatorResolutionTests.AllClientHeadersAreForwardedIncludingParentAndMachine` | [red](0005-chat-completions-parity/mutations/initiator-parent.red.txt) | [green](0005-chat-completions-parity/mutations/initiator-parent.green.txt) | red |
| `initiator-session-fallback` | `src/Ghcp/Features/CopilotRequestHeaders/CopilotRequestContext.cs:32` | `Ghcp.CodecTests.InitiatorResolutionTests.ClientSessionIdWinsOverSessionIdAlias` | [red](0005-chat-completions-parity/mutations/initiator-session-fallback.red.txt) | [green](0005-chat-completions-parity/mutations/initiator-session-fallback.green.txt) | red |
| `initiator-user-type` | `src/Ghcp/Features/CopilotRequestHeaders/InitiatorResolution.cs:11` | `Ghcp.CodecTests.InitiatorResolutionTests.UserInteractionTypeForcesUserInitiator` | [red](0005-chat-completions-parity/mutations/initiator-user-type.red.txt) | [green](0005-chat-completions-parity/mutations/initiator-user-type.green.txt) | red |
| `initiator-vision` | `src/Ghcp/Features/CopilotRequestHeaders/InitiatorResolution.cs:39` | `Ghcp.CodecTests.InitiatorResolutionTests.VisionHeaderIsSetOnlyWhenHasImage` | [red](0005-chat-completions-parity/mutations/initiator-vision.red.txt) | [green](0005-chat-completions-parity/mutations/initiator-vision.green.txt) | red |
| `legacy-current-wins` | `src/Ghcp/Features/CopilotChatWire/CopilotChatPatchPlan.cs:178` | `Ghcp.CodecTests.ChatLegacyUpgradeTests.CurrentToolsWinsOverLegacyFunctions` | [red](0005-chat-completions-parity/mutations/legacy-current-wins.red.txt) | [green](0005-chat-completions-parity/mutations/legacy-current-wins.green.txt) | red |
| `legacy-orphan` | `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatRequestValidator.Messages.cs:68` | `Ghcp.CodecTests.ChatLegacyUpgradeTests.OrphanFunctionMessageIsRejectedWithTheCustomMessage` | [red](0005-chat-completions-parity/mutations/legacy-orphan.red.txt) | [green](0005-chat-completions-parity/mutations/legacy-orphan.green.txt) | red |
| `legacy-pair-id` | `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatRequestScanner.Messages.cs:280` | `Ghcp.CodecTests.ChatLegacyUpgradeTests.AssistantFunctionCallAndFunctionMessagePairIntoCallFnId` | [red](0005-chat-completions-parity/mutations/legacy-pair-id.red.txt) | [green](0005-chat-completions-parity/mutations/legacy-pair-id.green.txt) | red |
| `legacy-upgrade-skipped` | `src/Ghcp/Features/CopilotChatWire/CopilotChatPatchPlan.cs:175` | `Ghcp.CodecTests.ChatLegacyUpgradeTests.FunctionsAndFunctionCallAutoUpgradeToTools` | [red](0005-chat-completions-parity/mutations/legacy-upgrade-skipped.red.txt) | [green](0005-chat-completions-parity/mutations/legacy-upgrade-skipped.green.txt) | red |
| `lossy-effect-dedup` | `src/Ghcp/Features/CopilotChatWire/CopilotChatPatchPlan.cs:145` | `Ghcp.CodecTests.ChatLegacyUpgradeTests.WildcardEffectsAreRecordedOncePerPathNotPerElement` | [red](0005-chat-completions-parity/mutations/lossy-effect-dedup.red.txt) | [green](0005-chat-completions-parity/mutations/lossy-effect-dedup.green.txt) | red |
| `lossy-effect-missing` | `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatRequestScanner.cs:411` | `Ghcp.CodecTests.CopilotChatWireRequestTests.RequestFixtureMatchesOracle(tools)` | [red](0005-chat-completions-parity/mutations/lossy-effect-missing.red.txt) | [green](0005-chat-completions-parity/mutations/lossy-effect-missing.green.txt) | red |
| `lossy-null-drop-counted` | `src/Ghcp/Features/CopilotChatWire/CopilotChatPatchPlan.cs:337` | `Ghcp.CodecTests.CopilotChatWireRequestTests.RequestFixtureMatchesOracle(null-fields)` | [red](0005-chat-completions-parity/mutations/lossy-null-drop-counted.red.txt) | [green](0005-chat-completions-parity/mutations/lossy-null-drop-counted.green.txt) | red |
| `marker-asst-tc-removed` | `src/Ghcp/Kernel/JsonRewrite/JsonRewriteEngine.cs:337` | `Ghcp.CodecTests.CopilotChatWireRequestTests.RequestFixtureMatchesOracle(asst-null)` | [red](0005-chat-completions-parity/mutations/marker-asst-tc-removed.red.txt) | [green](0005-chat-completions-parity/mutations/marker-asst-tc-removed.green.txt) | red |
| `marker-falsy-agent` | `src/Ghcp/Features/CopilotRequestHeaders/SubagentMarker.cs:28` | `Ghcp.CodecTests.SubagentMarkerTests.ApplyChoosesAFalsyNonNullAgentIdAndThenSuppressesTheHeader(0)` | [red](0005-chat-completions-parity/mutations/marker-falsy-agent.red.txt) | [green](0005-chat-completions-parity/mutations/marker-falsy-agent.green.txt) | red |
| `marker-feff` | `src/Ghcp/Kernel/JsonRewrite/SubagentMarkerText.cs:40` | `Ghcp.CodecTests.SubagentMarkerTests.JsWhitespaceSetDiffersFromDotNetAtFeff0085And180E` | [red](0005-chat-completions-parity/mutations/marker-feff.red.txt) | [green](0005-chat-completions-parity/mutations/marker-feff.green.txt) | red |
| `marker-first-marker` | `src/Ghcp/Kernel/JsonRewrite/SubagentMarkerText.cs:72` | `Ghcp.CodecTests.SubagentMarkerTests.KeepsOnlyTheFirstMarkerPerText` | [red](0005-chat-completions-parity/mutations/marker-first-marker.red.txt) | [green](0005-chat-completions-parity/mutations/marker-first-marker.green.txt) | red |
| `marker-reminder-open` | `src/Ghcp/Kernel/JsonRewrite/SubagentMarkerText.cs:125` | `Ghcp.CodecTests.SubagentMarkerTests.ReminderRangeUsesTheLastOpenTagBeforeTheMarker` | [red](0005-chat-completions-parity/mutations/marker-reminder-open.red.txt) | [green](0005-chat-completions-parity/mutations/marker-reminder-open.green.txt) | red |
| `model-dashdot-body` | `src/Ghcp/Features/CopilotChatWire/CopilotChatPatchPlan.cs:151` | `Ghcp.HostTests.ChatParityTests.DashDotModelIdIsResolvedInTheRequestBody` | [red](0005-chat-completions-parity/mutations/model-dashdot-body.red.txt) | [green](0005-chat-completions-parity/mutations/model-dashdot-body.green.txt) | red |
| `model-fetch` | `src/Ghcp/Features/ModelResolution/ModelResolver.cs:22` | `Ghcp.CodecTests.ModelResolutionTests.UnloadedCatalogDoesNotFetchOnTheRequestPath` | [red](0005-chat-completions-parity/mutations/model-fetch.red.txt) | [green](0005-chat-completions-parity/mutations/model-fetch.green.txt) | red |
| `model-image-before-correction` | `src/Ghcp/Features/ModelResolution/ModelResolver.cs:24` | `Ghcp.CodecTests.ModelResolutionTests.ImageOnlyIsResolvedThroughDashDotBeforeTheCheck` | [red](0005-chat-completions-parity/mutations/model-image-before-correction.red.txt) | [green](0005-chat-completions-parity/mutations/model-image-before-correction.green.txt) | red |
| `model-image-only` | `src/Ghcp/Features/ModelResolution/ModelResolver.cs:40` | `Ghcp.CodecTests.ModelResolutionTests.ImageOnlyGenerationEndpointIsDetected` | [red](0005-chat-completions-parity/mutations/model-image-only.red.txt) | [green](0005-chat-completions-parity/mutations/model-image-only.green.txt) | red |
| `plan-cache-checkpoint` | `src/Ghcp/Features/CopilotChatWire/CopilotChatPatchPlan.cs:295` | `Ghcp.CodecTests.ChatLegacyUpgradeTests.AssistantFunctionCallAndFunctionMessagePairIntoCallFnId` | [red](0005-chat-completions-parity/mutations/plan-cache-checkpoint.red.txt) | [green](0005-chat-completions-parity/mutations/plan-cache-checkpoint.green.txt) | red |
| `plan-checkpoint-before-removal` | `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatRequestScanner.Messages.cs:312` | `Ghcp.CodecTests.CopilotChatWireRequestTests.RequestFixtureMatchesOracle(asst-empty-no-tc)` | [red](0005-chat-completions-parity/mutations/plan-checkpoint-before-removal.red.txt) | [green](0005-chat-completions-parity/mutations/plan-checkpoint-before-removal.green.txt) | red |
| `plan-checkpoint-last-user` | `src/Ghcp/Features/CopilotChatWire/CopilotChatPatchPlan.cs:298` | `Ghcp.CodecTests.ChatLegacyUpgradeTests.AssistantFunctionCallAndFunctionMessagePairIntoCallFnId` | [red](0005-chat-completions-parity/mutations/plan-checkpoint-last-user.red.txt) | [green](0005-chat-completions-parity/mutations/plan-checkpoint-last-user.green.txt) | red |
| `plan-default-spelling` | `src/Ghcp/Features/CopilotChatWire/CopilotChatPatchPlan.cs:307` | `Ghcp.CodecTests.CopilotChatWireRequestTests.RequestFixtureMatchesOracle(model-dashdot)` | [red](0005-chat-completions-parity/mutations/plan-default-spelling.red.txt) | [green](0005-chat-completions-parity/mutations/plan-default-spelling.green.txt) | red |
| `plan-default-tokens` | `src/Ghcp/Features/CopilotChatWire/CopilotChatPatchPlan.cs:303` | `Ghcp.HostTests.ChatParityTests.CatalogDefaultMaxCompletionTokensIsApplied` | [red](0005-chat-completions-parity/mutations/plan-default-tokens.red.txt) | [green](0005-chat-completions-parity/mutations/plan-default-tokens.green.txt) | red |
| `plan-effort-explicit` | `src/Ghcp/Features/CopilotChatWire/CopilotChatPatchPlan.cs:266` | `Ghcp.CodecTests.CopilotChatWireRequestTests.RequestFixtureMatchesOracle(effort-explicit)` | [red](0005-chat-completions-parity/mutations/plan-effort-explicit.red.txt) | [green](0005-chat-completions-parity/mutations/plan-effort-explicit.green.txt) | red |
| `plan-empty-message` | `src/Ghcp/Features/CopilotChatWire/CopilotChatPatchPlan.cs:113` | `Ghcp.CodecTests.CopilotChatWireRequestTests.RequestFixtureMatchesOracle(user-null)` | [red](0005-chat-completions-parity/mutations/plan-empty-message.red.txt) | [green](0005-chat-completions-parity/mutations/plan-empty-message.green.txt) | red |
| `plan-integrity-delta` | `tests/Ghcp.CodecTests/Fixtures/CopilotChatWire/mct-with-catalog.meta.json:29` | `Ghcp.CodecTests.CopilotChatWireRequestTests.FixtureSetIsCompleteAndUsesAllowedDeltas` | [red](0005-chat-completions-parity/mutations/plan-integrity-delta.red.txt) | [green](0005-chat-completions-parity/mutations/plan-integrity-delta.green.txt) | red |
| `plan-max-tokens-both` | `src/Ghcp/Features/CopilotChatWire/CopilotChatPatchPlan.cs:162` | `Ghcp.CodecTests.CopilotChatWireRequestTests.RequestFixtureMatchesOracle(mct)` | [red](0005-chat-completions-parity/mutations/plan-max-tokens-both.red.txt) | [green](0005-chat-completions-parity/mutations/plan-max-tokens-both.green.txt) | red |
| `plan-null-temp` | `src/Ghcp/Features/CopilotChatWire/CopilotChatPatchPlan.cs:80` | `Ghcp.CodecTests.CopilotChatWireRequestTests.RequestFixtureMatchesOracle(null-fields)` | [red](0005-chat-completions-parity/mutations/plan-null-temp.red.txt) | [green](0005-chat-completions-parity/mutations/plan-null-temp.green.txt) | red |
| `plan-part-count` | `src/Ghcp/Kernel/JsonRewrite/JsonRewriteProducers.cs:53` | `Ghcp.CodecTests.CopilotChatWireRequestTests.RequestFixtureMatchesOracle(parts-one-empty-text)` | [red](0005-chat-completions-parity/mutations/plan-part-count.red.txt) | [green](0005-chat-completions-parity/mutations/plan-part-count.green.txt) | red |
| `plan-response-format` | `src/Ghcp/Features/CopilotChatWire/CopilotChatPatchPlan.cs:101` | `Ghcp.CodecTests.CopilotChatWireRequestTests.RequestFixtureMatchesOracle(rf-extra)` | [red](0005-chat-completions-parity/mutations/plan-response-format.red.txt) | [green](0005-chat-completions-parity/mutations/plan-response-format.green.txt) | red |
| `plan-stream-options-kept` | `src/Ghcp/Features/CopilotChatWire/CopilotChatPatchPlan.cs:105` | `Ghcp.CodecTests.CopilotChatWireRequestTests.RequestFixtureMatchesOracle(stream-false-opts)` | [red](0005-chat-completions-parity/mutations/plan-stream-options-kept.red.txt) | [green](0005-chat-completions-parity/mutations/plan-stream-options-kept.green.txt) | red |
| `plan-stream-options` | `src/Ghcp/Features/CopilotChatWire/CopilotChatPatchPlan.cs:276` | `Ghcp.HostTests.ChatParityTests.StreamTrueWithJsonBodyGivesEmptySseResponse` | [red](0005-chat-completions-parity/mutations/plan-stream-options.red.txt) | [green](0005-chat-completions-parity/mutations/plan-stream-options.green.txt) | red |
| `plan-thinking-nonclaude` | `src/Ghcp/Features/CopilotChatWire/CopilotChatPatchPlan.cs:269` | `Ghcp.CodecTests.CopilotChatWireRequestTests.RequestFixtureMatchesOracle(effort-explicit)` | [red](0005-chat-completions-parity/mutations/plan-thinking-nonclaude.red.txt) | [green](0005-chat-completions-parity/mutations/plan-thinking-nonclaude.green.txt) | red |
| `plan-tool-call-id-user` | `src/Ghcp/Features/CopilotChatWire/CopilotChatPatchPlan.cs:238` | `Ghcp.CodecTests.CopilotChatWireRequestTests.RequestFixtureMatchesOracle(uid-plan)` | [red](0005-chat-completions-parity/mutations/plan-tool-call-id-user.red.txt) | [green](0005-chat-completions-parity/mutations/plan-tool-call-id-user.green.txt) | red |
| `plan-toolcalls-empty` | `src/Ghcp/Features/CopilotChatWire/CopilotChatPatchPlan.cs:84` | `Ghcp.CodecTests.CopilotChatWireRequestTests.RequestFixtureMatchesOracle(asst-tc-empty)` | [red](0005-chat-completions-parity/mutations/plan-toolcalls-empty.red.txt) | [green](0005-chat-completions-parity/mutations/plan-toolcalls-empty.green.txt) | red |
| `response-delta-primitive` | `src/Ghcp/Features/CopilotChatWire/CopilotChatStreamProjection.cs:118` | `Ghcp.CodecTests.CopilotChatFrameProjectionTests.StreamDeltaPrimitiveProjectsToEmptyObjectAndContinues` | [red](0005-chat-completions-parity/mutations/response-delta-primitive.red.txt) | [green](0005-chat-completions-parity/mutations/response-delta-primitive.green.txt) | red |
| `response-delta-role` | `src/Ghcp/Features/CopilotChatWire/CopilotChatStreamProjection.cs:86` | `Ghcp.CodecTests.CopilotChatFrameProjectionTests.StreamDropsOnlyFalsyAndDeveloperRoles` | [red](0005-chat-completions-parity/mutations/response-delta-role.red.txt) | [green](0005-chat-completions-parity/mutations/response-delta-role.green.txt) | red |
| `response-done-projected` | `src/Ghcp/Features/CopilotChatWire/CopilotChatResponseShaper.cs:81` | `Ghcp.CodecTests.CopilotChatFrameProjectionTests.StreamKeepsMetadataDropsCommentsAndEmptyData` | [red](0005-chat-completions-parity/mutations/response-done-projected.red.txt) | [green](0005-chat-completions-parity/mutations/response-done-projected.green.txt) | red |
| `response-mode-content-type` | `src/Ghcp/Features/GenerativePipeline/GenerativePipelineRunner.cs:108` | `Ghcp.HostTests.ChatParityTests.StreamFalseWithSseBodyGives500TypeError` | [red](0005-chat-completions-parity/mutations/response-mode-content-type.red.txt) | [green](0005-chat-completions-parity/mutations/response-mode-content-type.green.txt) | red |
| `response-multidata` | `src/Ghcp/Kernel/Sse/SseFrameReader.cs:159` | `Ghcp.CodecTests.CopilotChatFrameProjectionTests.StreamMultiDataEventIsJoinedAndReEmittedOnce` | [red](0005-chat-completions-parity/mutations/response-multidata.red.txt) | [green](0005-chat-completions-parity/mutations/response-multidata.green.txt) | red |
| `response-nochoices-200` | `src/Ghcp/Features/CopilotChatWire/CopilotChatResponseShaper.cs:27` | `Ghcp.CodecTests.CopilotChatFrameProjectionTests.NonStreamInvalidBodiesGiveTheReasonedError` | [red](0005-chat-completions-parity/mutations/response-nochoices-200.red.txt) | [green](0005-chat-completions-parity/mutations/response-nochoices-200.green.txt) | red |
| `response-nochoices` | `src/Ghcp/Features/CopilotChatWire/CopilotChatFrameProjection.cs:34` | `Ghcp.CodecTests.CopilotChatFrameProjectionTests.NonStreamInvalidBodiesGiveTheReasonedError` | [red](0005-chat-completions-parity/mutations/response-nochoices.red.txt) | [green](0005-chat-completions-parity/mutations/response-nochoices.green.txt) | red |
| `response-nonstream-developer` | `src/Ghcp/Features/CopilotChatWire/CopilotChatFrameProjection.cs:19` | `Ghcp.CodecTests.CopilotChatFrameProjectionTests.ResponseFixtureMatchesOracle(nonstream-developer-role)` | [red](0005-chat-completions-parity/mutations/response-nonstream-developer.red.txt) | [green](0005-chat-completions-parity/mutations/response-nonstream-developer.green.txt) | red |
| `response-toolcalls-falsy` | `src/Ghcp/Features/CopilotChatWire/CopilotChatFrameProjection.cs:20` | `Ghcp.CodecTests.CopilotChatFrameProjectionTests.NonStreamDropsFalsyToolCallsAndKeepsAnEmptyArray` | [red](0005-chat-completions-parity/mutations/response-toolcalls-falsy.red.txt) | [green](0005-chat-completions-parity/mutations/response-toolcalls-falsy.green.txt) | red |
| `response-unprojectable` | `src/Ghcp/Features/CopilotChatWire/CopilotChatResponseShaper.cs:83` | `Ghcp.CodecTests.CopilotChatFrameProjectionTests.StreamUnprojectableFrameStopsWithoutDone` | [red](0005-chat-completions-parity/mutations/response-unprojectable.red.txt) | [green](0005-chat-completions-parity/mutations/response-unprojectable.green.txt) | red |
| `runner-diagnostics` | `src/Ghcp/Features/GenerativePipeline/GenerativePipelineRunner.cs:209` | `Ghcp.HostTests.ChatParityTests.UpstreamErrorBodyPassesThroughWithDiagnosticHeaders` | [red](0005-chat-completions-parity/mutations/runner-diagnostics.red.txt) | [green](0005-chat-completions-parity/mutations/runner-diagnostics.green.txt) | red |
| `runner-replay-body` | `src/Ghcp/Features/UpstreamDispatch/UpstreamDispatcher.cs:51` | `Ghcp.HostTests.ChatParityTests.UnauthorizedReplayReusesBytesAndInteractionIdWithANewRequestId` | [red](0005-chat-completions-parity/mutations/runner-replay-body.red.txt) | [green](0005-chat-completions-parity/mutations/runner-replay-body.green.txt) | red |
| `rw-identity` | `src/Ghcp/Kernel/JsonRewrite/JsonStreamRewriter.cs:42` | `Ghcp.CodecTests.JsonStreamRewriterTests.NoOpIdentityOnS1Request` | [red](0005-chat-completions-parity/mutations/rw-identity.red.txt) | [green](0005-chat-completions-parity/mutations/rw-identity.green.txt) | red |
| `rw-wildcard-index-0` | `src/Ghcp/Kernel/JsonRewrite/JsonRewriteEngine.cs:117` | `Ghcp.CodecTests.JsonStreamRewriterTests.ProjectObjectDropsKeysAtThreeDepthsThroughWildcards` | [red](0005-chat-completions-parity/mutations/rw-wildcard-index-0.red.txt) | [green](0005-chat-completions-parity/mutations/rw-wildcard-index-0.green.txt) | red |
| `rw-remove-wildcard-index-0` | `src/Ghcp/Kernel/JsonRewrite/JsonRewriteStream.cs:460` | `Ghcp.CodecTests.JsonStreamRewriterTests.RemoveAtPathWildcardRemovesAPropertyFromEveryElement` | [red](0005-chat-completions-parity/mutations/rw-remove-wildcard-index-0.red.txt) | [green](0005-chat-completions-parity/mutations/rw-remove-wildcard-index-0.green.txt) | red |
| `surrogate-decode` | `src/Ghcp/Kernel/JsonRewrite/JsonRewriteNode.cs:218` | `Ghcp.HostTests.ChatParityTests.LoneSurrogateEscapesReachUpstreamUnchanged({"model":"m","messages":[{"role":"user","content":"a\ud800"}]}, {"model":"m","messages":[{"role":"user","content":"a\ud800"}]})` | [red](0005-chat-completions-parity/mutations/surrogate-decode.red.txt) | [green](0005-chat-completions-parity/mutations/surrogate-decode.green.txt) | red |
| `rw-null-predicate` | `src/Ghcp/Kernel/JsonRewrite/JsonRewriteStream.Frames.cs:331` | `Ghcp.CodecTests.JsonStreamRewriterTests.RemoveAtPathNullPredicateKeepsNonNullValues` | [red](0005-chat-completions-parity/mutations/rw-null-predicate.red.txt) | [green](0005-chat-completions-parity/mutations/rw-null-predicate.green.txt) | red |
| `rw-producer-output-skip` | `src/Ghcp/Kernel/JsonRewrite/JsonRewriteStream.cs:66` | `Ghcp.CodecTests.JsonStreamRewriterTests.AnOpRunsOnProducerOutputInListOrder` | [red](0005-chat-completions-parity/mutations/rw-producer-output-skip.red.txt) | [green](0005-chat-completions-parity/mutations/rw-producer-output-skip.green.txt) | red |
| `rw-producer-output` | `src/Ghcp/Features/CopilotChatWire/CopilotChatPatchPlan.cs:98` | `Ghcp.CodecTests.CopilotChatWireRequestTests.RequestFixtureMatchesOracle(tools)` | [red](0005-chat-completions-parity/mutations/rw-producer-output.red.txt) | [green](0005-chat-completions-parity/mutations/rw-producer-output.green.txt) | red |
| `rw-remove-array-offbyone` | `src/Ghcp/Kernel/JsonRewrite/JsonRewriteStream.Arrays.cs:186` | `Ghcp.CodecTests.JsonStreamRewriterTests.RemoveArrayElementsWhereRemovesFirstMiddleAndLastMatches` | [red](0005-chat-completions-parity/mutations/rw-remove-array-offbyone.red.txt) | [green](0005-chat-completions-parity/mutations/rw-remove-array-offbyone.green.txt) | red |
| `rw-remove-array` | `src/Ghcp/Kernel/JsonRewrite/JsonRewriteStream.Arrays.cs:342` | `Ghcp.CodecTests.JsonStreamRewriterTests.RemoveArrayElementsWhereRemovesFirstMiddleAndLastMatches` | [red](0005-chat-completions-parity/mutations/rw-remove-array.red.txt) | [green](0005-chat-completions-parity/mutations/rw-remove-array.green.txt) | red |
| `rw-rename-target` | `src/Ghcp/Kernel/JsonRewrite/JsonRewriteStream.Frames.cs:415` | `Ghcp.CodecTests.JsonStreamRewriterTests.RenameKeyWithTargetPresentOverwritesTheTarget` | [red](0005-chat-completions-parity/mutations/rw-rename-target.red.txt) | [green](0005-chat-completions-parity/mutations/rw-rename-target.green.txt) | red |
| `validator-1point0` | `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatRequestScanner.Fields.cs:48` | `Ghcp.CodecTests.OpenAiChatRequestValidatorTests.IntegerDomainMatchesZod` | [red](0005-chat-completions-parity/mutations/validator-1point0.red.txt) | [green](0005-chat-completions-parity/mutations/validator-1point0.green.txt) | red |
| `validator-aborted-guard` | `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatRequestValidator.cs:204` | `Ghcp.CodecTests.OpenAiChatRequestValidatorTests.InvalidFixtureMatchesOracle(top-k-plus-model-number)` | [red](0005-chat-completions-parity/mutations/validator-aborted-guard.red.txt) | [green](0005-chat-completions-parity/mutations/validator-aborted-guard.green.txt) | red |
| `validator-bom` | `src/Ghcp/Kernel/JsonRewrite/RequestFactsScanner.cs:34` | `Ghcp.CodecTests.OpenAiChatRequestValidatorTests.BomIsAcceptedAndNotPartOfTheParsedDocument` | [red](0005-chat-completions-parity/mutations/validator-bom.red.txt) | [green](0005-chat-completions-parity/mutations/validator-bom.green.txt) | red |
| `validator-bound` | `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatRequestValidator.Fields.cs:176` | `Ghcp.CodecTests.OpenAiChatRequestValidatorTests.InvalidFixtureMatchesOracle(temperature-high)` | [red](0005-chat-completions-parity/mutations/validator-bound.red.txt) | [green](0005-chat-completions-parity/mutations/validator-bound.green.txt) | red |
| `validator-content-type` | `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatRequestValidator.cs:84` | `Ghcp.CodecTests.OpenAiChatRequestValidatorTests.JsonContentTypeIsCaseInsensitiveAndIgnoresParameters` | [red](0005-chat-completions-parity/mutations/validator-content-type.red.txt) | [green](0005-chat-completions-parity/mutations/validator-content-type.green.txt) | red |
| `validator-details-order` | `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatRequestValidator.cs:95` | `Ghcp.CodecTests.OpenAiChatRequestValidatorTests.InvalidFixtureMatchesOracle(stop-array-number)` | [red](0005-chat-completions-parity/mutations/validator-details-order.red.txt) | [green](0005-chat-completions-parity/mutations/validator-details-order.green.txt) | red |
| `validator-duplicate-keys` | `src/Ghcp/Kernel/JsonRewrite/RequestFactsScanner.cs:76` | `Ghcp.HostTests.ChatParityTests.DuplicateKeysGiveTheBadRequestBodyByteForByte` | [red](0005-chat-completions-parity/mutations/validator-duplicate-keys.red.txt) | [green](0005-chat-completions-parity/mutations/validator-duplicate-keys.green.txt) | red |
| `validator-integer-domain` | `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatRequestValidator.Fields.cs:7` | `Ghcp.CodecTests.OpenAiChatRequestValidatorTests.IntegerDomainMatchesZod` | [red](0005-chat-completions-parity/mutations/validator-integer-domain.red.txt) | [green](0005-chat-completions-parity/mutations/validator-integer-domain.green.txt) | red |
| `validator-missing-content-type` | `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatRequestValidator.cs:25` | `Ghcp.CodecTests.OpenAiChatRequestValidatorTests.InvalidFixtureMatchesOracle(ct-missing-malformed)` | [red](0005-chat-completions-parity/mutations/validator-missing-content-type.red.txt) | [green](0005-chat-completions-parity/mutations/validator-missing-content-type.green.txt) | red |
| `validator-param` | `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatRequestValidator.cs:13` | `Ghcp.CodecTests.OpenAiChatRequestValidatorTests.InvalidFixtureMatchesOracle(msg-tool-calls-absent-name)` | [red](0005-chat-completions-parity/mutations/validator-param.red.txt) | [green](0005-chat-completions-parity/mutations/validator-param.green.txt) | red |
| `validator-stop-order` | `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatRequestValidator.Fields.cs:215` | `Ghcp.CodecTests.OpenAiChatRequestValidatorTests.InvalidFixtureMatchesOracle(stop-array-number)` | [red](0005-chat-completions-parity/mutations/validator-stop-order.red.txt) | [green](0005-chat-completions-parity/mutations/validator-stop-order.green.txt) | red |
| `validator-topk-presence` | `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatRequestValidator.cs:209` | `Ghcp.CodecTests.OpenAiChatRequestValidatorTests.InvalidFixtureMatchesOracle(top-k-null)` | [red](0005-chat-completions-parity/mutations/validator-topk-presence.red.txt) | [green](0005-chat-completions-parity/mutations/validator-topk-presence.green.txt) | red |
| `validator-topk` | `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatRequestValidator.cs:209` | `Ghcp.CodecTests.OpenAiChatRequestValidatorTests.InvalidFixtureMatchesOracle(top-k-null)` | [red](0005-chat-completions-parity/mutations/validator-topk.red.txt) | [green](0005-chat-completions-parity/mutations/validator-topk.green.txt) | red |
| `validator-union` | `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatRequestValidator.Messages.cs:207` | `Ghcp.CodecTests.OpenAiChatRequestValidatorTests.InvalidFixtureMatchesOracle(msg-content-number)` | [red](0005-chat-completions-parity/mutations/validator-union.red.txt) | [green](0005-chat-completions-parity/mutations/validator-union.green.txt) | red |
| `streaming-dom-equivalence` | `src/Ghcp/Kernel/JsonRewrite/JsonRewriteStream.cs:186` | `Ghcp.CodecTests.CopilotChatWireRequestTests.StreamingPathMatchesDomPathForEveryFixture` | [red](0005-chat-completions-parity/mutations/streaming-dom-equivalence.red.txt) | [green](0005-chat-completions-parity/mutations/streaming-dom-equivalence.green.txt) | red |
| `s1-allocations` | `src/Ghcp/Kernel/JsonRewrite/JsonRewriteStream.cs:63` | `Ghcp.CodecTests.CopilotChatWireRequestTests.S1RequestPathAllocatesUnderFourKilobytes` | [red](0005-chat-completions-parity/mutations/s1-allocations.red.txt) | [green](0005-chat-completions-parity/mutations/s1-allocations.green.txt) | red |
| `n1-compacted-index` | `src/Ghcp/Kernel/JsonRewrite/JsonRewriteStream.Arrays.cs:42` | `Ghcp.CodecTests.CopilotChatWireRequestTests.StreamingPathMatchesDomPathForEveryFixture` | [red](0005-chat-completions-parity/mutations/n1-compacted-index.red.txt) | [green](0005-chat-completions-parity/mutations/n1-compacted-index.green.txt) | red |
| `n2-test-dom-path` | `tests/Ghcp.CodecTests/ChatLegacyUpgradeTests.cs:25` | `Ghcp.CodecTests.ChatLegacyUpgradeTests.AssistantFunctionCallAndFunctionMessagePairIntoCallFnId` | [red](0005-chat-completions-parity/mutations/n2-test-dom-path.red.txt) | [green](0005-chat-completions-parity/mutations/n2-test-dom-path.green.txt) | red |
| `facts-stream-true` | `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatRequestScanner.cs:475` | `Ghcp.HostTests.ChatParityTests.StreamingImagePartWithExtraNullTextStreamsSse` | [red](0005-chat-completions-parity/mutations/facts-stream-true.red.txt) | [green](0005-chat-completions-parity/mutations/facts-stream-true.green.txt) | red |
| `scanner-null-text-image` | `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatRequestScanner.Content.cs:127` | `Ghcp.CodecTests.ChatRequestFactsDifferentialTests.StreamingImagePartWithNullTextIsAcceptedAndFactsEqual` | [red](0005-chat-completions-parity/mutations/scanner-null-text-image.red.txt) | [green](0005-chat-completions-parity/mutations/scanner-null-text-image.green.txt) | red |
| `scanner-reference-ignores-functions` | `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatRequestScanner.cs:350` | `Ghcp.CodecTests.ChatLegacyUpgradeTests.ScannerAcceptsNamedToolChoiceReferencingUpgradedFunctions` | [red](0005-chat-completions-parity/mutations/scanner-reference-ignores-functions.red.txt) | [green](0005-chat-completions-parity/mutations/scanner-reference-ignores-functions.green.txt) | red |
| `validator-reference-ignores-functions` | `src/Ghcp/Features/OpenAiChatProtocol/OpenAiChatRequestValidator.Fields.cs:630` | `Ghcp.CodecTests.ChatLegacyUpgradeTests.DetailedValidatorAcceptsNamedToolChoiceReferencingUpgradedFunctions` | [red](0005-chat-completions-parity/mutations/validator-reference-ignores-functions.red.txt) | [green](0005-chat-completions-parity/mutations/validator-reference-ignores-functions.green.txt) | red |

## Rule -> op -> fixture -> test coverage (sections B-E)

| Rule (sections B-E) | Op / implementation | Fixture family | Tests |
|---|---|---|---|
| Op 0 legacy fields: `max_tokens` rename/current-wins/`0`, `prompt_cache_retention` drop+count, `functions`/`function_call`/assistant `function_call`+`function` pairing with `call_fn_<turn>` and orphan 400, shared effective tool declarations for `tool_choice`/`function_call` references | `CopilotChatPatchPlan` op 0, `EffectiveToolDeclarations`, `ChatLegacyFunctionsToTools`, `ChatLegacyFunctionCallToToolChoice`, `ChatLegacyFunctionMessage`, validator pairing | `CopilotChatWire/{max-tokens-alone,max-tokens-zero,both-present-current-wins,mct-null-max-tokens,prompt-cache-retention,functions-*,function-call-*,assistant-function-call-*}.json`; `OpenAiChatProtocol/invalid/legacy-*`, `invalid/{tool-choice-only-in-functions-with-tools,tool-choice-undeclared-with-tools-and-functions,functions-tool-choice-undeclared}` | `CopilotChatWireRequestTests` (114), `ChatLegacyUpgradeTests` (25), `FixtureSetIsCompleteAndUsesAllowedDeltas` |
| Op 1 allowlist + null removal (`temperature`/`top_p` retained, `stop: []`/`tools: []` kept, `stream: null` removed), op 2 message projection/content normalization (`""`/`[]`/parts/emptied), `tool_calls` only assistant and `tool_call_id` only tool, op 3 `tool_calls` projection | `Allowlist`, `NullableRemovedKeys`, `ChatMessageContentNormalize`, `JsonRewriteEngine` projector | `CopilotChatWire/{null-fields,user-null,user-empty-arr,sys-empty,sys-null,tool-empty,tool-null,asst-empty-no-tc,asst-tc-empty,asst-null,parts,parts-one-empty,parts-one-empty-text,img-nodetail,two-text,tool-msg-parts,uid-plan,name-field,tc-extra,stop-str,tools,tools-empty}.json` | `RequestFixtureMatchesOracle` (111 cases), `JsonStreamRewriterTests` (47) |
| Op 4 stop/tools/tool_choice/response_format producers; op 5 Claude/base thinking profile; op 6 stream_options replacement/removal + lossy count; op 7 cache checkpoints over post-removal sequence; op 8 catalog `max_output_tokens` default (not `0`, not `max_tokens`); op 9 marker strip/emptied removal (including U+0085/U+FEFF/U+180E) | `ChatStopToArray`, `ChatToolNormalize`, `ChatToolChoiceNormalize`, `ProjectObject response_format`, profile block, stream options block, checkpoint block, max-token block, marker ops/predicates | `CopilotChatWire/{effort-explicit,budget-base,budget-24001,budget-only-null-effort,effort-only,stream-false-opts,stream-options-null,stream-true-options,dup-sys,tools-last-checkpoint,default-from-catalog,mct-with-catalog,max-tokens-with-catalog,explicit-zero-kept,model-dashdot,marker-*.json}` | `RequestFixtureMatchesOracle`, `SubagentMarkerTests` (24), `ChatLegacyUpgradeTests` (25), `CopilotChatFrameProjectionTests` (45) |
| Model resolution (exact, `.`<->`-`, unknown unchanged, loaded catalog only) and image-only 400 with exact message before dispatch | `ModelResolver.Resolve`, `IsImageOnly`, canonical `ModelResolution` slice | request `model-dashdot`, unknown model, `image-only` Host harness catalog | `ModelResolutionTests` (14), `HostTests.ChatParityTests.DashDotModelIdIsResolvedInTheRequestBody` / `ImageOnlyModelIsRejectedBeforeAnyUpstreamCall` |
| Validation: every zod rule, legacy function/function_call acceptance, effective tool declarations for `tool_choice`/`function_call` references, details order/dedup/truncation, integer domain (`2^53`, `-0`, `1.0`, `1.5`, `1e400`), duplicate keys, invalid UTF-8, malformed JSON, BOM, Content-Type matrix, local error types/param/details | `OpenAiChatRequestValidator.*`, `RequestFactsScanner`, `EffectiveToolDeclarations`, `ProxyErrorBody`, `ChatCompletionsErrorEncoder` | `OpenAiChatProtocol/invalid/*` (147 cases); Host malformed/duplicate/UTF-8/content-type tests | `OpenAiChatRequestValidatorTests` (152), `ProxyErrorBodyTests`, Host `ChatParityTests` validation/error tests |
| Headers: absent-vs-empty `??` fallbacks, marker interaction type/agent-task/session/machine forwarding, initiator inference, defaults, 401 replay bytes/interaction-id/new x-request-id, vision flag, `x-github-api-version: 2025-04-01` | `CopilotRequestContext`, `SubagentMarker.Apply`, `InitiatorResolution.BuildChatHeaders`, `CopilotHeaders`, `UpstreamDispatcher` replay | `CopilotChatWire/{hdr-*,marker-header-*,empty-*,agent0,...}` meta inbound/expected headers; Host capture tests | `InitiatorResolutionTests` (26), `SubagentMarkerTests` (24), `CopilotChatWireRequestTests` (114), Host `ChatParityTests` (46) |
| Response: mode by post-patch `stream`, non-stream projection (developer kept, `reasoning_text` dropped, falsy `tool_calls` omitted/`[]` kept), no-choices 500 delta, malformed/unindexable 500, stream framing/id/event/comments/empty data/multi-data/`[DONE]`, unprojectable stop without `[DONE]`, primitive delta -> `{}` continue, no-op bytes | `CopilotChatResponseShaper`, `CopilotChatFrameProjection`, `JsonStreamRewriter` no-op fast path, runner mode branch | `CopilotChatWire/response/*` (35 cases); Host parity response tests | `CopilotChatFrameProjectionTests` (46), Host `ChatParityTests` (46), `JsonStreamRewriterTests` (47) |
| Config: `chatCompletionsUseMaxCompletionTokens` ignored with exactly one warning, not pending, any JSON shape | `GhcpConfigKeyRegistry.ParseIgnoredTokenArray`, `GhcpOptionsResolver.WritePendingKeysWarning` | `GhcpOptionsResolverTests` config cases | `GhcpOptionsResolverTests` (15) |
| Pipeline decision and passthrough tier: chat client + chat wire always `PassthroughPatched` (unknown/image/stream included), never `ForwardRaw`; runner scans/validates/plans/rewrites/dispatches/replays; diagnostics comment corrected to `chat-diagnostic-headers` | `PassthroughDecision`, `GenerativePipelineRunner`, `PatchOutcome`, `UpstreamDispatcher` | S1/S2 scenarios, Host `/chat/completions` and `/v1/chat/completions`, 429/upstream error/connection failure | `PassthroughDecisionTests` (8), Host `ChatParityTests` (46), `ChatForwardingTests`, smoke S1/S2 |
| Output framing / S1 upstream smoke: S1 upstream canonical equals `bench/scenarios/s1/upstream.chat.json` (checkpoints on system + assistant), captured headers `x-initiator: agent`, `x-interaction-type: conversation-agent`; S1/S2 client bytes unchanged | `CopilotChatPatchPlan` + `JsonStreamRewriter` + runner; `.harness/Smoke.fs` | `bench/scenarios/s1/upstream.chat.{json,oracle.json,meta.json}`, `bench/scenarios/s2/response.sse`, `request.json` | `CopilotChatWireRequestTests.FixtureSetIsCompleteAndUsesAllowedDeltas`, `JsonStreamRewriterTests.NoOpIdentityOnS1Request`, smoke 24 checks |
| Section A single-pass request path: one read-only scan for validation+facts, one reader->writer pass into a pooled buffer, no DOM on the request path; output equals DOM path on every fixture; S1 allocations <= 4 KB | `RequestFactsScanner`, `OpenAiChatRequestScanner`, `CopilotChatPatchPlan`, `JsonStreamRewriter.RewriteInto`, `JsonRewriteStream`, `JsonRewriteBuffer` | all 111 `CopilotChatWire/*.in.json` fixtures, the 200-request deterministic generated removal corpus, `bench/scenarios/s1/request.json` | `StreamingPathMatchesDomPathForEveryFixture`, `S1RequestPathAllocatesUnderFourKilobytes`; mutations `streaming-dom-equivalence`, `s1-allocations`, `n1-compacted-index`, `n2-test-dom-path` |

`OpenAiChatProtocol` has no OS-specific code, no reflection-based JSON and no new package; `deprecated-field-guard`
and `bench micro` are in 0005b per the cut line. The `deprecated-field-guard` captures/fixture rows, the
`bench micro --job short` threshold evidence and the dated OpenAI deprecation citation are tracked there.

## Residual risks and limits

- Linux-x64/osx-arm64 JIT/AOT/smoke and the three-RID PR CI run are not available on this Windows host; they
  must run on the pushed final head before the goal is marked Done.
- `vision-before-delete`: not applicable. A valid image part itself counts as content, so its message
  cannot be removed by the Chat empty/marker-emptied predicate. `initiator-vision` proves only the
  independent `HasImage` header toggle.
