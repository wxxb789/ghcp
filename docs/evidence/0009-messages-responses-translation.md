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
| `MessagesToResponsesRequest` | `Ghcp.CodecTests` | 47 |
| `MessagesToResponsesResponse` | `Ghcp.CodecTests` | 19 |
| `MessagesToResponsesStream` | `Ghcp.CodecTests` | 25 |
| `MessagesToResponsesGuard` | `Ghcp.CodecTests` | 11 |
| `ResponsesCarrier` | `Ghcp.CodecTests` | 9 |
| `ResponsesStructuredOutput` | `Ghcp.CodecTests` | 5 |
| `ResponsesUsage` | `Ghcp.CodecTests` | 5 |
| `MessagesToResponsesMatrixCoverage` | `Ghcp.CodecTests` | 3 |
| `MessagesToResponsesProvenance` | `Ghcp.CodecTests` | 3 |
| `MessagesToResponsesThresholds` | `Ghcp.CodecTests` | 1 |
| `MessagesToResponsesMutationPlan` | `Ghcp.CodecTests` | 1 |
| `MessagesToResponsesBench` | `Ghcp.CodecTests` | 2 |
| `MessagesResponsesParity` | `Ghcp.HostTests` | 9 |

## Mutation proofs

One mutation per run, the mutated line restored before the green run, both logs recorded with
`commit:`, `command:` and `mutation:`/`restored:` headers.

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| m001 | `status:"completed"` omitted from the encoded function call `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesRequestEncoder.cs:548` | `Ghcp.CodecTests.MessagesToResponsesRequestTests.RequestCaseMatchesTheReference(assistant-tool-use)` | [red](0009-messages-responses-translation/mutations/m001.red.txt) | [green](0009-messages-responses-translation/mutations/m001.green.txt) | caught |
| m002 | the encoder strips `phase` itself `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesRequestEncoder.cs:399` | `Ghcp.CodecTests.MessagesToResponsesRequestTests.RequestCaseMatchesTheReference(assistant-tool-use)` | [red](0009-messages-responses-translation/mutations/m002.red.txt) | [green](0009-messages-responses-translation/mutations/m002.green.txt) | caught |
| m003 | the `StopSequences` rejection removed `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesRequestEncoder.cs:120` | `Ghcp.CodecTests.MessagesToResponsesRequestTests.RequestCaseMatchesTheReference(stop-sequences)` | [red](0009-messages-responses-translation/mutations/m003.red.txt) | [green](0009-messages-responses-translation/mutations/m003.green.txt) | caught |
| m004 | `ConversationOpaqueCarrierCodec.Decode` splits reasoning at the first `@` `src/Ghcp/Kernel/Conversation/ConversationOpaqueCarrierCodec.cs:58` | `Ghcp.CodecTests.ResponsesCarrierTests.ReasoningSplitsAtTheLastSeparator` | [red](0009-messages-responses-translation/mutations/m004.red.txt) | [green](0009-messages-responses-translation/mutations/m004.green.txt) | caught |
| m005 | `text.format.description` dropped `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesRequestEncoder.cs:839` | `Ghcp.CodecTests.ResponsesStructuredOutputTests.DescriptionAndStrictAreCarriedOnlyWhenSent` | [red](0009-messages-responses-translation/mutations/m005.red.txt) | [green](0009-messages-responses-translation/mutations/m005.green.txt) | caught |
| m006 | `MaxStructuralWhitespace` 20 → 21 `src/Ghcp/Features/CopilotResponsesWire/ResponsesFunctionCallGuard.cs:10` | `Ghcp.CodecTests.MessagesToResponsesGuardTests.StructuralRunOfTwentyOneTrips` | [red](0009-messages-responses-translation/mutations/m006.red.txt) | [green](0009-messages-responses-translation/mutations/m006.green.txt) | caught |
| m007 | `cached_tokens` no longer subtracted from `input_tokens` `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesResponseDecoder.cs:525` | `Ghcp.CodecTests.ResponsesUsageTests.CachedInputSplitsFromInputTokens` | [red](0009-messages-responses-translation/mutations/m007.red.txt) | [green](0009-messages-responses-translation/mutations/m007.green.txt) | caught |
| m008 | the EOF `StreamFailed` removed `src/Ghcp/Features/CopilotResponsesWire/CopilotResponsesSseDecoder.cs:132` | `Ghcp.CodecTests.MessagesToResponsesStreamTests.StreamCaseMatchesTheReference(eof)` | [red](0009-messages-responses-translation/mutations/m008.red.txt) | [green](0009-messages-responses-translation/mutations/m008.green.txt) | caught |
| m009 | the `CopilotResponsesWire` pair removed from the expected adapter table `.harness/analyzers/SourceRules.fs:346` | `harness:source-literal-guard.clean` | [red](0009-messages-responses-translation/mutations/m009.red.txt) | [green](0009-messages-responses-translation/mutations/m009.green.txt) | caught |
