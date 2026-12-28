# 0014b - Decisions and System One evidence

Goal: `goals/0014b-decisions-systemone.md`.

## Done when

- Codec 127 + Host 34 = 161 targeted cases pass and the `count-thresholds.json` rows match the
  contract R-COUNTS table (16 rows).
- Base-red on `54fa10a3` (every new class filter matches zero tests and exits 8), 18 mutation proofs
  (`d01`-`d18`), probes regenerate byte-identically, and the two smoke checks `smoke-decisions-native`
  and `smoke-systemone` pass on the published binary.

## Base-red proof

On merge-base `54fa10a3c7` the artifacts under `artifacts/0014b/base/` record the base commit and
class-scoped filters that match zero tests and exit 8 with `@total = 0`.

## Mutation proofs

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| d01 | `src/Ghcp/Features/Decisions/DecisionsRequestValidator.cs:75` — accept an unknown top-level field | `Ghcp.CodecTests.DecisionsValidationTests.UnknownFieldRejected` | [red](0014b-decisions-systemone/mutations/d01.red.trx) | [green](0014b-decisions-systemone/mutations/d01.green.trx) | red |
| d02 | `src/Ghcp/Features/Decisions/DecisionsContentValidator.cs:224` — skip the `input_json` container-depth check | `Ghcp.CodecTests.DecisionsValidationTests.InputJsonDepthRejected` | [red](0014b-decisions-systemone/mutations/d02.red.trx) | [green](0014b-decisions-systemone/mutations/d02.green.trx) | red |
| d03 | `src/Ghcp/Features/Decisions/DecisionsRequestValidator.cs:307` — allow a choice question with one choice | `Ghcp.CodecTests.DecisionsValidationTests.ChoiceQuestionNeedsTwoChoices` | [red](0014b-decisions-systemone/mutations/d03.red.trx) | [green](0014b-decisions-systemone/mutations/d03.green.trx) | red |
| d04 | `src/Ghcp/Features/CopilotSystemOneWire/DecisionRequestPolicy.cs:171` — skip duplicate typed choice-value rejection | `Ghcp.CodecTests.DecisionsRequestTranslationTests.DuplicateChoiceValuesRejected` | [red](0014b-decisions-systemone/mutations/d04.red.trx) | [green](0014b-decisions-systemone/mutations/d04.green.trx) | red |
| d05 | `src/Ghcp/Features/CopilotSystemOneWire/DecisionRequestMap.cs:94` — render string choice labels unquoted instead of `JSON.stringify` | `Ghcp.CodecTests.DecisionsRequestTranslationTests.ChoiceCriteriaQuotesStringsAndKeepsBooleans` | [red](0014b-decisions-systemone/mutations/d05.red.trx) | [green](0014b-decisions-systemone/mutations/d05.green.trx) | red |
| d06 | `src/Ghcp/Features/CopilotSystemOneWire/DecisionRequestMap.cs:154` — join instruction parts with a single newline | `Ghcp.CodecTests.DecisionsRequestTranslationTests.InstructionPartsJoinWithBlankLine` | [red](0014b-decisions-systemone/mutations/d06.red.trx) | [green](0014b-decisions-systemone/mutations/d06.green.trx) | red |
| d07 | `src/Ghcp/Features/CopilotSystemOneWire/DecisionRequestPolicy.cs:88` — allow `input_image` through | `Ghcp.CodecTests.DecisionsRequestTranslationTests.ImageEvidenceRejected` | [red](0014b-decisions-systemone/mutations/d07.red.trx) | [green](0014b-decisions-systemone/mutations/d07.green.trx) | red |
| d08 | `src/Ghcp/Features/CopilotDecisionsWire/NativeDecisionPlaceholders.cs:55` — assign `q{index}` without the collision prefix loop | `Ghcp.CodecTests.DecisionsNativeTests.PlaceholderCollisionPrefixesUnderscoreUntilUnique` | [red](0014b-decisions-systemone/mutations/d08.red.trx) | [green](0014b-decisions-systemone/mutations/d08.green.trx) | red |
| d09 | `src/Ghcp/Features/CopilotDecisionsWire/NativeDecisionPlaceholders.cs:92` — skip restoring placeholder names in answers | `Ghcp.CodecTests.DecisionsNativeTests.PlaceholderRestoredInAnswers` | [red](0014b-decisions-systemone/mutations/d09.red.trx) | [green](0014b-decisions-systemone/mutations/d09.green.trx) | red |
| d10 | `src/Ghcp/Features/CopilotDecisionsWire/NativeDecisionResponseValidator.cs:33` — accept an answers array with wrong length | `Ghcp.CodecTests.DecisionsNativeTests.NativeResponseMissingAnswerRejected` | [red](0014b-decisions-systemone/mutations/d10.red.trx) | [green](0014b-decisions-systemone/mutations/d10.green.trx) | red |
| d11 | `src/Ghcp/Features/CopilotSystemOneWire/DecisionResponseMap.cs:109` — emit the raw synthetic choice key instead of the original boolean/string value | `Ghcp.CodecTests.DecisionsResponseTranslationTests.ChoiceAnswerMapsValueAndOrderedProbabilities` | [red](0014b-decisions-systemone/mutations/d11.red.trx) | [green](0014b-decisions-systemone/mutations/d11.green.trx) | red |
| d12 | `src/Ghcp/Features/CopilotSystemOneWire/DecisionResponseMap.cs:162` — omit zero-default detail fields | `Ghcp.CodecTests.DecisionsResponseTranslationTests.UsageDetailsDefaultZeros` | [red](0014b-decisions-systemone/mutations/d12.red.trx) | [green](0014b-decisions-systemone/mutations/d12.green.trx) | red |
| d13 | `src/Ghcp/Features/CopilotSystemOneWire/DecisionErrorNormalizer.cs:102` — map all statuses to `invalid_request_error` | `Ghcp.CodecTests.DecisionsErrorNormalizationTests.ErrorTypeByStatus` | [red](0014b-decisions-systemone/mutations/d13.red.trx) | [green](0014b-decisions-systemone/mutations/d13.green.trx) | red |
| d14 | `src/Ghcp/Features/CopilotSystemOneWire/DecisionErrorNormalizer.cs:373` — keep internal `questions.qN` paths instead of `questions[N]` | `Ghcp.CodecTests.DecisionsErrorNormalizationTests.ArrayDetailMapsQuestionPathsOrdered` | [red](0014b-decisions-systemone/mutations/d14.red.trx) | [green](0014b-decisions-systemone/mutations/d14.green.trx) | red |
| d15 | `src/Ghcp/Features/CopilotSystemOneWire/DecisionErrorNormalizer.cs:146` — remove the 20-detail cap | `Ghcp.CodecTests.DecisionsErrorNormalizationTests.ArrayDetailCapped20` | [red](0014b-decisions-systemone/mutations/d15.red.trx) | [green](0014b-decisions-systemone/mutations/d15.green.trx) | red |
| d16 | `src/Ghcp/Features/SystemOne/SystemOneRequestValidator.cs:91` — accept an unknown top-level field | `Ghcp.CodecTests.SystemOneValidationTests.UnknownFieldRejected` | [red](0014b-decisions-systemone/mutations/d16.red.trx) | [green](0014b-decisions-systemone/mutations/d16.green.trx) | red |
| d17 | `src/Ghcp/Features/SystemOne/SystemOneResponseValidator.cs:116` — skip box coordinate ordering check | `Ghcp.CodecTests.SystemOneResponseTests.InvertedBoxRejected` | [red](0014b-decisions-systemone/mutations/d17.red.trx) | [green](0014b-decisions-systemone/mutations/d17.green.trx) | red |
| d18 | `src/Ghcp/Features/Decisions/DecisionModelAdmission.cs:77` — prefer System One before native when both endpoints are advertised | `Ghcp.CodecTests.DecisionsModelAdmissionTests.NativeEndpointPreferredWhenBothAdvertised` | [red](0014b-decisions-systemone/mutations/d18.red.trx) | [green](0014b-decisions-systemone/mutations/d18.green.trx) | red |

## Probes and fixtures

Six Bun oracle generators write `tests/Ghcp.CodecTests/Fixtures/Decisions/` and
`tests/Ghcp.CodecTests/Fixtures/SystemOne/`; `parse-count-thresholds.ts` and
`parse-mutation-plan.ts` parse this goal and evidence with mdast+GFM; `check-generators.ts` records
the import closure in `probes/generators.check.json`. Every probe manifest pins
`ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` clean and its generated SHA-256 values.
