# Goal 0007c — first implementation evidence

The rewrite vocabulary matrix, the validator integer boundary set and the legacy JS-number migration
land together. The pinned reference for every oracle is ghc-proxy `ee0b3d5`
(`ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f`); `probes/generate-validator-boundaries.ts` imports its
zod payload parsers from that checkout and records either the accepted payload or the `HTTPError`
envelope it would send.

Two boundaries are worth stating up front:

- `ghc-proxy` does not validate `max_completion_tokens` (its Chat schema is loose). ghcp validates it,
  which is the existing `chat-validation-current-fields` delta; each of the 13 Chat cells for that
  field records the delta as an RFC 6902 patch from the accepted oracle payload to the 400 envelope
  ghcp returns, exactly as `Fixtures/OpenAiChatProtocol/invalid/mct-2p53.*` does.
- The Responses boundary cells live under `Fixtures/ValidatorBoundaries/responses`, outside
  `Fixtures/OpenAiResponsesProtocol/`: 0012's `OracleProvenanceTests` scans that root recursively and
  requires every file there to be claimed by a 0012 manifest entry. 0007c's own
  `NumberHardeningProvenanceTests` claims the new root instead.

## Regeneration

```text
commit: <filled at merge>
reference: Q:/repos/ghc-proxy at ee0b3d5 (src/ read from the pinned blobs)
bun: 1.5.0
GHCP_REPO_ROOT=<repo> NODE_PATH="<reference>/node_modules;<temp>/pin" \
  bun docs/evidence/0007c-rewriter-number-hardening/probes/generate-validator-boundaries.ts
```

`generate-validator-boundaries.manifest.json` lists all 576 generated files with their sha256.
`check-generators.json` (written by `probes/check-generators.ts`) records every probe's import
closure: the generator imports `ghc-proxy/src/...`; `parse-mutation-plan.ts` imports
`mdast-util-from-markdown`, `mdast-util-gfm` and `micromark-extension-gfm` and declares its two input
files.

## Filtered counts

| Suite (CodecTests) | Threshold | Source |
|---|---:|---|
| `RewriteVocabularyMatrix` | 1404 | 9 depths x 4 shapes x 39 members, counted from `Enum.GetValues<T>()` |
| `RewriteVocabularyMatrixCoverage` | 1 | the literal 9 x 4 x member-count equality |
| `ValidatorBoundaryMessages` | 39 | 13 inputs x `max_tokens`, `top_k`, `thinking.budget_tokens` |
| `ValidatorBoundaryChat` | 65 | 13 inputs x `max_tokens`, `max_completion_tokens`, `n`, `seed`, `thinking_budget` |
| `ValidatorBoundaryResponses` | 39 | 13 inputs x `max_output_tokens`, `max_tool_calls`, `context_management[0].compact_threshold` |
| `JsNumberSites` | 15 | five numbers at each of the three migrated sites |
| `NumberHardeningProvenance` | 2 | boundary manifest, probes and generators |
| `NumberHardeningThresholds` | 1 | committed thresholds equal the R-COUNTS literals |
| `NumberHardeningMutationPlan` | 1 | one id per planned mutation, at most 10% unproven |

`RewriteVocabularyMatrixFramesTests` (36 cases) is not a threshold row: it exists so the
"shape flattened by one level" mutation has a small red log. `RewriteVocabularyMatrix*` is a
`trx-counts` class prefix, so the CI run executes 1405 cases for that row against its 1404 floor.

## Validator parity

The generated cells are the reference's own zod results. ghcp already matched all of them: on the
first run of the 143 cells, 38 Messages, 65 Chat and 39 Responses cells passed with no divergence
to fix, so this PR records "0 fixes" for `OpenAiChatRequestValidator` and
`OpenAiResponsesRequestValidator` and "0 fixes" for `AnthropicMessagesRequestValidator`. The two
`-9007199254740992` cells per field carry the two issues zod emits, in zod's order:
`too_small` for the safe-integer bound, then `too_small` for `>=0`/`>0`.

## Self-test results

`source-literal-guard` reports `issue-path-root` 0 matches / 0 allowed (was 3 / 3) and
`number-format` 9 matches / 9 allowed (was 15 / 15, nine matches across the six permanent members).
`test-timeout` stays at its frozen `a2763737` baseline of 176 matches, all allowed. The one new
plant, `source-literal-guard.issue-path-root.appended-path`, passes: `Issue([.. path, name])` is a
two-element collection built from a parameter and is not a finding, while the existing
`issue-path-root` and `issue-path-root.array` plants still report.

## Mutation proofs

Each recorded pair is one changed physical line, restored byte-for-byte before the green run. Test
rows cite a class-scoped TUnit TRX; the analyzer row cites the guard's own self-test case and its
JSON verdict.

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| m001 | [array-frame path capacity](0007c-rewriter-number-hardening/mutations/m001.red.trx) | not run | not run | not run | not run |
| m002 | [depth source](0007c-rewriter-number-hardening/mutations/m002.red.trx) | not run | not run | not run | not run |
| m003 | [shape flattening](0007c-rewriter-number-hardening/mutations/m003.red.trx) | not run | not run | not run | not run |
| m004 | [streaming arm silence](0007c-rewriter-number-hardening/mutations/m004.red.trx) | not run | not run | not run | not run |
| m005 | [array predicate throw](0007c-rewriter-number-hardening/mutations/m005.red.trx) | not run | not run | not run | not run |
| m006 | [marker number text](0007c-rewriter-number-hardening/mutations/m006.red.trx) | not run | not run | not run | not run |
| m007 | [stream clamp number text](0007c-rewriter-number-hardening/mutations/m007.red.trx) | not run | not run | not run | not run |
| m008 | [max-token caller path](0007c-rewriter-number-hardening/mutations/m008.red.trx) | not run | not run | not run | not run |
| m009 | [penalty caller path](0007c-rewriter-number-hardening/mutations/m009.red.trx) | not run | not run | not run | not run |
| m010 | [issue-path analyzer plant](0007c-rewriter-number-hardening/mutations/m010.red.json) | not run | not run | not run | not run |
| m011 | [Chat unsafe-int early return](0007c-rewriter-number-hardening/mutations/m011.red.trx) | not run | not run | not run | not run |
| m012 | [Chat non-integer guard](0007c-rewriter-number-hardening/mutations/m012.red.trx) | not run | not run | not run | not run |
| m013 | [Chat max_completion_tokens](0007c-rewriter-number-hardening/mutations/m013.red.trx) | not run | not run | not run | not run |
| m014 | [Responses unsafe-int early return](0007c-rewriter-number-hardening/mutations/m014.red.trx) | not run | not run | not run | not run |
| m015 | [compact_threshold parent path](0007c-rewriter-number-hardening/mutations/m015.red.trx) | not run | not run | not run | not run |
| m016 | [generated fixture byte](0007c-rewriter-number-hardening/mutations/m016.red.trx) | not run | not run | not run | not run |

## Gate and CI

Placeholder until the head is green; the numbers are filled from the run recorded in the PR.
