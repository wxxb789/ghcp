# 0007d - Count tokens, tokenizer, and Chat SSE field rule

Status: Provisional - refine before activation. Before it can start, this file needs its own self-contained Done-when
with R-COUNTS, R-SELFTEST and a must-fail. Copy the 0007a text referenced below to build it.
Prerequisite: 0007a and 0007c. The count-mode validator fixtures need 0007c's J.3 path fix and J.5 no-early-return
fix.

This goal was renamed from the `0007b` cut stub on 2026-12-19, when the corpus goal took the `0007b` name.

**Contract text to copy.** It is in [0007a "Deferred contract text"](0007a-canonical-ir-chat-translation.md#deferred-contract-text-referenced-by-0007c-and-0007d-not-part-of-0007a):
- sections F and G;
- count-mode validator fixtures: J.3 nested paths with `param:"anthropic.messages.count_tokens"`, and the J.5
  13 x 3 boundary cases;
- the r5 Part B count rows and mutation rows;
- the r5 Part B smoke check: `count_tokens` on a fixed body returns the oracle number;
- AOT parity: the token counter is in CodecTests, so JIT and AOT counts are equal;
- the Part B design edits listed there.

The goal reuses the Messages decoder, the Chat request encoder and the JS serializer from 0007a. It removes
`messages-count-tokens-pending` and switches the Chat wire from `Spec` to `FetchEventStream`, with the pinned edge
cases. If 0007b has merged, the recorded `Fixtures/Corpus/count_tokens/claude-code/` inputs are added as count oracle
cases.

**Candidate must-fails** for the Done-when written at activation:
- on 0007a's head, `MessagesCountTokens*` matches 0 tests, so `trx-counts` exits 1;
- `POST /v1/messages/count_tokens` answers 404 on `main`;
- `ChatSseFieldRule*` matches 0 tests.
