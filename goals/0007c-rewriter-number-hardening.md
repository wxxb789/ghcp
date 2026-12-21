# 0007c - Rewrite vocabulary, validator boundaries and existing number-path hardening

Status: Provisional - refine before activation. Before it can start, this file needs its own self-contained Done-when
with R-COUNTS, R-SELFTEST and a must-fail. Copy the 0007a text referenced below to build it.
Prerequisite: 0007a. 0007a creates `source-literal-guard`, its `issue-path-root` allowlist entries with reason
`0007c`, `Kernel/JsJson/JsNumberText`, `trx-counts` and `self-test --json`, and this goal's checks read them.

**Contract text to copy.** The text this goal will carry is in [0007a](0007a-canonical-ir-chat-translation.md),
section J and "Deferred contract text" (the Part C rows and design edits):
- J.1 first half and J.2 for the rewrite vocabulary. That includes `RewriteVocabularyMatrixTests`, 9 depths x 4
  shapes x every `Enum.GetValues` member (1,296 cases at `a2763737`), and the `EvaluateArrayPredicate` stream/DOM fix.
  The matrix may use `[Timeout(20_000)]`. A new 20 s member is a `test-timeout` finding, because the rule covers all of
  `tests/`. 0007c adds that member to `source-literal-rules.json` with reason `0007c vocabulary matrix`, never
  `pre-0007a`.
- J.4 for the legacy JS-number call sites: `SubagentMarkerValue.JsNumber`, `JsonRewriteProducers.ClampNumber`,
  `JsonRewriteStream.TryClampNumber`, plus 0008's `FormatJsNumber` if merged. Their reason-`0007c` `number-format`
  allowlist entries are removed.
- J.3, whole (moved from 0007a). That covers the 3 `issue-path-root` fixes (`AnthropicMessagesRequestValidator.Fields.cs`
  `ValidateOptionalBoolean`, `OpenAiChatRequestValidator.Fields.cs:182,236`) and the Messages-mode nested-path
  fixtures. Their reason-`0007c` allowlist entries are removed, and the rule reports 0.
- J.5 for both validators (Messages mode moved from 0007a): Messages 13 x 3 = 39, Chat 13 x 5 = 65, plus Responses if
  merged.
- Mutations, including the 0007a deferred rows and the restored row "`issue-path-root` accepts a parameter element".
- Design edit: canonical-ir.md sections 6 and 7 get "vocabulary matrix at depth boundaries".

**Candidate must-fails** for the Done-when written at activation:
- on 0007a's head, `RewriteVocabularyMatrix*` matches 0 tests, so `trx-counts` exits 1;
- `issue-path-root` reports 3 on 0007a's head and must report 0 here;
- `number-format` has reason-`0007c` entries on 0007a's head and must have 0 here.
