# Goal 0009 — first implementation evidence

Messages ⇄ Responses through the IR: the translated cell replaces the pending 400, the Responses
result and stream map back to Anthropic events, the stream guard bounds structural whitespace,
and the request-side carriers, structured output and usage are pinned against ghc-proxy at
`ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f`.

## Regeneration

The pinned reference is `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` (short `ee0b3d5`), recorded
in every manifest.

Every fixture, oracle and parsed table under this directory is produced by a probe that refuses to
write unless the pinned reference checkout is clean at that commit (`ghcProxyCommit` and
`ghcProxyClean` in each manifest). Bun 1.4.5, `GHCP_PROXY_ROOT` pointing at the checkout:

```text
GHCP_PROXY_ROOT=<checkout> bun docs/evidence/0009-messages-responses-translation/probes/generate-messages-responses.ts
GHCP_REPO_ROOT=<this repo> NODE_PATH=<mdast> bun docs/evidence/0009-messages-responses-translation/probes/parse-mapping-tables.ts
GHCP_REPO_ROOT=<this repo> NODE_PATH=<mdast> bun docs/evidence/0009-messages-responses-translation/probes/parse-mutation-plan.ts
GHCP_REPO_ROOT=<this repo> NODE_PATH=<typescript> bun docs/evidence/0009-messages-responses-translation/probes/check-generators.ts
```

`generate-messages-responses.ts` drives `createMessagesViaResponsesStrategy` through `runStrategy`'s
stream path, so the stream oracle reproduces the catch that turns a thrown guard error into one
`error` frame. `parse-mapping-tables.ts` reads the reference doc's two tables plus the unsupported
list, and this goal's filtered-count table, into `matrix-rows.oracle.json` and
`count-thresholds.oracle.json`. `check-generators.ts` records the import closure of every probe:
`generate-*.ts` reach the pinned `ghc-proxy/src/` tree, `parse-*.ts` declare their mdast/GFM inputs.

## Filtered counts

Committed in `count-thresholds.json`, parsed from the goal's contract table by
`parse-mapping-tables.ts`, and enforced by the `ci.yml` `trx-counts --capture` step:

| Class | Project | Threshold |
|---|---|---|
| `MessagesToResponsesRequest` | `Ghcp.CodecTests` | 50 |
| `MessagesToResponsesResponse` | `Ghcp.CodecTests` | 21 |
| `MessagesToResponsesStream` | `Ghcp.CodecTests` | 33 |
| `MessagesToResponsesGuard` | `Ghcp.CodecTests` | 11 |
| `ResponsesCarrier` | `Ghcp.CodecTests` | 9 |
| `ResponsesStructuredOutput` | `Ghcp.CodecTests` | 5 |
| `ResponsesUsage` | `Ghcp.CodecTests` | 5 |
| `MessagesToResponsesMatrixCoverage` | `Ghcp.CodecTests` | 3 |
| `MessagesToResponsesProvenance` | `Ghcp.CodecTests` | 3 |
| `MessagesToResponsesThresholds` | `Ghcp.CodecTests` | 1 |
| `MessagesToResponsesMutationPlan` | `Ghcp.CodecTests` | 1 |
| `MessagesToResponsesBench` | `Ghcp.CodecTests` | 2 |
| `MessagesResponsesParity` | `Ghcp.HostTests` | 10 |

## Base-red must-fail

The new suites do not exist on the base, and the route-level parity test fails there, so every
assertion in this goal has a red starting point. Both runs use the base commit `c53abc98` in a
detached worktree; the TRX files are local (git-ignored `artifacts/`) and are cited here.

| Proof | Command | Result |
|---|---|---|
| the suites are new | `dotnet test tests/Ghcp.CodecTests --treenode-filter "/*/*/MessagesToResponses*/*" --report-trx --results-directory artifacts/0009/base` on `c53abc98` | exit **8**, `@total = 0`, `succeeded: 0` — no such class exists on the base |
| the route-level cell is new | the head's `MessagesTranslatedParityTests`/`MessagesTranslatedParityDispatchTests`/`MessagesResponsesParityTests` and the head's `Fixtures/WireSelection/messages.oracle.json` copied onto `c53abc98`, then `dotnet test tests/Ghcp.HostTests --treenode-filter "/*/*/MessagesTranslatedParity*/*"` | `@failed = 7`, exactly the rows the contract names: `SelectionDispatchesOnTheExpectedWireOrRejectsBeforeDispatch(4),(5),(8),(9),(10),(11),(19)`; `@passed = 31` |

## Line endings of the probe pins

`check-generators.ts` hashes each probe's text with its line endings normalized to `\n`, and
`TranslationOracleProvenanceTests` applies the same normalization (`TranslationOracleFiles.Sha256Text`)
before comparing. `.gitattributes` keeps `* text=auto eol=lf` in the index, but a Windows worktree can
hold CRLF, so a raw-byte pin could only ever match the machine that wrote it. The normalization is the
whole fix: the recorded hashes are the LF form, which is what a Linux CI checkout contains and what a
CRLF checkout normalizes to.

## Round 2 (review of `90f29f79`)

| Item | Finding | Resolution |
|---|---|---|
| P1-1 | an empty `function_call_arguments.delta` opened the lane and suppressed the real `done` payload | `CopilotResponsesSseDecoder` now skips an empty delta; stream case `arguments-empty-delta` (upstream empty delta + real `done`) asserts the `tool_use` input survives |
| P1-2 | malformed frames aborted the connection instead of emitting one `error` frame | the whole dispatch, envelope and usage reads included, runs inside one `try` in `CopilotResponsesSseDecoder.DecodeFrame`; stream cases `malformed-frame-trailing-comma`, `malformed-frame-missing-envelope` and `usage-not-a-number` assert exactly one `error` frame with the pinned text |
| P1-3 | typed IR fields were dropped silently on the Responses cell | `tools[*].strict`, `tool_choice.disable_parallel_tool_use`, `cache_control`, `citations` and `output_config.effort` with `thinking:disabled` are counted as `lossy_field_ignored`, and `ignored-fields-counted` asserts the counters |
| P1-4 | `MessagesResponsesParity` cases were partly vacuous | the guard case trips a real whitespace run, the overload case sends a 529 through the route with an `OverloadFallbackEligibility` assertion, `service_tier` goes through the validator, `X-Initiator` is asserted per 0008 and the captured body is compared to `upstream.responses.json` |
| P1-5 | nothing proved the S6 upstream body | `smoke` asserts the captured `/responses` body equals `upstream.responses.json` for both S6 cases (46 checks), and `SmokeChat` sends `s6/request.json` |
| P1-6 | design edits were incomplete or wrong | `slice-map.md` no longer lists `AnthropicMessagesProtocol` under `CopilotResponsesWire`; `performance.md` marks S6 landed and drops the pending-400 sentence; `canonical-ir.md` gains the six-adapter table (§2), the implemented guard wording (§3), the `BuildTranslated` ops 8-11 paragraph and carrier table (§5), the decoder/guard/ping/error frame description (§6) and the fixture roots plus suites (§7); `parity-matrix.md` notes `messages-sse-multiline` also applies to this cell |
| P2-1 | no base-red evidence | the section above |
| P2-2 | the claim that the reference emits an item for empty string content | falsified against the pinned reference *service*: its dispatched body for `[user "hi", assistant "", user ""]` has exactly one `input` item, which is why the committed `empty-string-content` fixture pins one item. Calling `translateAnthropicToResponsesPayload` directly keeps three, so the divergence the reviewer saw is one layer below the service, not a cell behavior |
| P2-3 | `RewriteInto` ran with zero ops | the runner returns the encoded body unchanged when `Ops` is empty |
| P2-4 | the matrix outcome check restated itself | each fixture's declared `outcome` is compared with the parsed row's (the probe now records the parsed `Lossy` for the ten policy rows), and the extras count is pinned (26 after Round 3) |
| P2-5 | no U4 fixture | `tool-addition-definition` sends an inline definition and asserts the 400 plus `unsupported_tool_addition_definition` |
| P2-6 | PR title and body | title is the contract squash title; the body no longer claims the goal reads `Provisional`, no longer claims `OpenAiResponsesAdapter` gained IR entry points, and names the Host-fixture deviation |
| P2-7 | non-ASCII ellipsis | replaced with `...` |

## CI round 2

The merge `fa101f9c` turned the guards job green and left two real failures:

- `windows-latest` and `ubuntu-latest` codec: `TranslationOracleProvenanceTests.GeneratorsCallThePinnedReference`
  compared a CRLF-hashed pin with the LF bytes a Linux checkout has; both jobs' gate summary named
  exactly that one test. Fixed by hashing the normalized text on both sides (see "Line endings of
  the probe pins").
- `egress-deny` failed as a derivative of the same codec test.

The `banned-api` lines in the windows log are the `banned-api` self-test fixture's deliberate
failure output (`PASS banned-api.build-handwritten-generated-markers`); no logging code changed.

## Round 3 (review of `285b4950`)

| Item | Finding | Resolution |
|---|---|---|
| N-P1-1 | `usage: null` and null token counts failed the translated cell in both modes | `CopilotResponsesResponseDecoder.ReadUsage` treats a `null` `usage` like an absent one and `ReadTokenCount` maps `null` to absent (0); a non-`null` non-number count still fails with the pinned shape text (delta `messages-responses-stream-shape-error`). Stream cases `usage-null` (`created` and `completed`) and `usage-null-tokens`, response cases `usage-null` and `usage-null-tokens` |
| N-P2-1 | `messages-responses-stream-shape-error` was missing from the parity matrix | the row is in `parity-matrix.md`; `DeltaRegistryTests` now parses the matrix's intentional-delta table and fails when `DeltaIds.All` carries an undocumented id |
| N-P2-2 | a non-JSON frame was accepted when the bad bytes followed the fields read | `CopilotResponsesSseDecoder.ValidateFrame` parses the whole frame once before `Dispatch`; stream case `malformed-frame-trailing-garbage` puts garbage after `output_index`/`content_index`/`delta` and still yields one `error` frame; stream case `malformed-frame-null-root` pins a JSON `null` root as a shape failure |
| N-P2-3 | false or stale evidence and design-doc claims | evidence CI section records only the pin failure; the Round 2 P1-2 row names the single `try`; `canonical-ir.md` names `ResponsesFunctionCallGuard`, writes `parallel_tool_calls: true` and lists the nine `CopilotResponsesTranslatedFacts` members; `performance.md` names `client.messages.sse` and the structural body compare; `slice-map.md`'s `GenerativePipeline` row records the translated Responses branch |
| N-P2-4 | `lossy_field_ignored` effects were deduplicated on the Responses cell | `CopilotResponsesRequestEncoder.AddEffect` appends per occurrence, like Chat; `ignored-fields-counted` repeats `system[*].cache_control`, `messages[*].content[*].title`/`cache_control`/`citations` and `tools[*].strict` and pins count 2 for each |
| N-P2-5 | stale PR body counts and wording | body refreshed on the pushed head (counts, Codec total, self-test count, canonical body comparison, Round 3) |
| P3 | citation, catch width, undisclosed `output_text` fix, slice-map note | `empty-string-content` cites `core/capi/subagent-marker.ts:86-95` via `ingest/anthropic-messages.ts:11`; the reopen transition throws `ResponsesReopenException` so the decoder catches only its own type; request fixture `assistant-content-output-text` pins assistant content blocks as `output_text`; `slice-map.md` note above |

Verification on the round-3 worktree: `dotnet build tests/Ghcp.CodecTests -c Release` and
`dotnet build tests/Ghcp.HostTests -c Release` both 0 warnings / 0 errors; Codec filtered runs
`MessagesToResponses*` **125/125**, `Responses*` 140/140, `AnthropicToChat*` 303/303,
`TranslationOracle*` 3/3, `DeltaRegistry*` 2/2, `WireSelector*` 52/52, `*Provenance*` 13/13; Host
`MessagesResponsesParity*` **10/10**, `Messages*Parity*` 73/73, `ErrorRoute*` 33/33,
`OverloadFallback*` 46/46, `TranslationOracleProvenance*` 1/1. The probes were regenerated with
Bun 1.4.5 at the pinned `ee0b3d5` worktree (generator, `parse-mapping-tables.ts`,
`check-generators.ts`). `gate --group guards --json` reports all 17 guards PASS with `findings: []`;
only `self-test` fails its three known host `dependency-guard.CL-7.*` cases (763 cases, 760 pass).
`smoke --rid win-x64` passes 46/46, including both S6 `-upstream-body` checks.

## Mutation proofs

One mutation per run, the mutated line restored before the green run, both logs recorded with
`commit:`, `command:` and `mutation:`/`restored:` headers.

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| m001 | status:`completed` omitted from the encoded function call `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesRequestEncoder.cs:548` | `Ghcp.CodecTests.MessagesToResponsesRequestTests.RequestCaseMatchesTheReference(server-tool-use)` | [red](0009-messages-responses-translation/mutations/m001.red.trx) | [green](0009-messages-responses-translation/mutations/m001.green.trx) | red |
| m002 | the encoder strips `phase` itself `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesRequestEncoder.cs:399` | `Ghcp.CodecTests.MessagesToResponsesRequestTests.RequestCaseMatchesTheReference(context-compaction)` | [red](0009-messages-responses-translation/mutations/m002.red.trx) | [green](0009-messages-responses-translation/mutations/m002.green.trx) | red |
| m003 | the `StopSequences` rejection removed `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesRequestEncoder.cs:120` | `Ghcp.CodecTests.MessagesToResponsesRequestTests.RequestCaseMatchesTheReference(stop-sequences)` | [red](0009-messages-responses-translation/mutations/m003.red.trx) | [green](0009-messages-responses-translation/mutations/m003.green.trx) | red |
| m004 | `ConversationOpaqueCarrierCodec.Decode` splits reasoning at the first `@` `src/Ghcp/Kernel/Conversation/ConversationOpaqueCarrierCodec.cs:58` | `Ghcp.CodecTests.ResponsesCarrierTests.ReasoningSplitsAtTheLastSeparator` | [red](0009-messages-responses-translation/mutations/m004.red.trx) | [green](0009-messages-responses-translation/mutations/m004.green.trx) | red |
| m005 | `text.format.description` dropped `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesRequestEncoder.OutputFormat.cs:32` | `Ghcp.CodecTests.ResponsesStructuredOutputTests.DescriptionAndStrictAreCarriedOnlyWhenSent` | [red](0009-messages-responses-translation/mutations/m005.red.trx) | [green](0009-messages-responses-translation/mutations/m005.green.trx) | red |
| m006 | `MaxStructuralWhitespace` 20 -> 21 `src/Ghcp/Features/CopilotResponsesWire/ResponsesFunctionCallGuard.cs:10` | `Ghcp.CodecTests.MessagesToResponsesGuardTests.StructuralRunOfTwentyOneTrips` | [red](0009-messages-responses-translation/mutations/m006.red.trx) | [green](0009-messages-responses-translation/mutations/m006.green.trx) | red |
| m007 | `cached_tokens` no longer subtracted from `input_tokens` `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesResponseDecoder.cs:525` | `Ghcp.CodecTests.ResponsesUsageTests.CachedInputSplitsFromInputTokens` | [red](0009-messages-responses-translation/mutations/m007.red.trx) | [green](0009-messages-responses-translation/mutations/m007.green.trx) | red |
| m008 | the EOF `StreamFailed` removed `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesSseDecoder.cs:132` | `Ghcp.CodecTests.MessagesToResponsesStreamTests.StreamCaseMatchesTheReference(eof)` | [red](0009-messages-responses-translation/mutations/m008.red.trx) | [green](0009-messages-responses-translation/mutations/m008.green.trx) | red |
| m009 | the `CopilotResponsesWire` pair removed from the expected adapter table `.harness/analyzers/SourceRules.fs:347` | `harness:source-literal-guard.clean` | [red](0009-messages-responses-translation/mutations/m009.red.json) | [green](0009-messages-responses-translation/mutations/m009.green.json) | red |

## Gate and CI

`dotnet fsi build.fsx gate --json artifacts/gate.json` on head `6dd1779`: the build and guards groups
are green except for the host gaps below, and the tests group's two failures are the same msal gap plus
its AOT derivative.

| Check | Host reason |
|---|---|
| `harness-compile` | the pinned .NET 10 SDK `10.0.405` is not installed on this host; `CI=true` refuses a substitute |
| `self-test` (`dependency-guard.CL-7.prefix`, `.unsigned`, `.native-fixture`) | the audit/feed probes reach `api.nuget.org`; this host cannot (`dotnet fsi build.fsx msalruntime-fetch` reports `The SSL connection could not be established`) |
| `test` (CodecTests) | 46 of 5347 fail, every one under `Ghcp.CodecTests.Platform.*`: `MsalRuntimeTestSupport.CachedImage` throws `Run msalruntime-fetch before the Windows tests`. That folder, its support type and `Ghcp.HostTests.MsalRuntimeProvisionerTests` are byte-identical to `origin/main`; the Host suite's single failure is `RealPinnedPackageInstallsWithProductionPinsAndVerifier` from the same family |
| `test-aot` | the same msal cases fail in both JIT and AOT, so the gate cannot read a `Completed` summary |

Everything this goal adds is green inside that run: `build`, `format`, `loc-guard`, `naming-guard`,
`platform-guard`, `slice-deps-guard`, `workflow-guard`, `filetype-guard`, `lockfile-guard`,
`dependency-guard`, `secret-log-guard`, `trust-guard`, `egress-guard`, `scrape-guard`, `banned-api`,
`evidence-guard` (0 findings), `deprecated-field-guard`, `source-literal-guard` (adapter-count 0),
`secrets`, `smoke` (46 checks) and `test-egress`.

**Filtered counts.** `trx-counts --capture` (run locally with `GITHUB_ACTIONS=true GITHUB_JOB=tier1`,
the CI step's own environment) exits 0 and writes `artifacts/counts/0009/<project>/win-x64/`:
12 Codec classes totalling **144** passed and `Ghcp.HostTests.MessagesResponsesParity` **10** passed;
`--capture` also fails on any executed class outside the requested filter, so these are the exact
per-class counts of the contract table.

**Publish.** `publish --rid win-x64`: `ghcp.exe` 15.98 MB, `ghcp-mock.exe` 10.99 MB,
`ghcp-load.exe` 6.25 MB, **0 IL warnings** on each, `ghcp --version` exit 0.

**Smoke.** `smoke --rid win-x64` passes 46/46, including
`messages-responses-only-translated` and `messages-chat-responses-translated`
(status 200, `text/event-stream`, the S6 client event list) and, for both, the
`-upstream-body` case: the captured `/responses` body equals `upstream.responses.json` with only the
`model` member differing. The mock keys S6 off both fixture models so the Chat-and-Responses model
streams the same frames; the earlier failure was the assertion (it demanded the absence of
`temperature`, which the translator always writes) plus that missing second model key, not the product.

**Guards.** `gate --group guards` on `6dd1779`: every guard PASS with `findings: []` except
`self-test` (`dependency-guard.CL-7.prefix`, `.unsigned`, `.native-fixture`, the host's unfetchable
msal package). The round-2 edits added two findings that were fixed before this run: `loc-guard`
reported `CopilotResponsesRequestEncoder.cs` at 829 lines without a ratchet entry (the field writers
moved to `CopilotResponsesRequestEncoder.Writer.cs`, 797 lines left) and `scrape-guard` reported
`JsonSerializer.SerializeToElement` in `SmokeChat.fs` (the comparison now walks the parsed
`JsonElement`s instead of re-serializing).

**AOT parity.** `test --aot` on the `9e73ab`-series head: the JIT and AOT TRX counter sets were equal
element for element (`total 5341 / passed 5296 / failed 45`), and the check reported `FAIL` only
because the msal family fails in both runs on this host. Not re-run after the round-2 cases; CI's
`test-aot` job is the authority for `6dd1779`.
