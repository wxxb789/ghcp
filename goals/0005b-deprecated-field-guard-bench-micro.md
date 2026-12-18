# 0005b - Deprecated-field guard and chat wire micro benchmark

Status: Ready
Prerequisite: 0005. Split out of [0005](0005-chat-completions-parity.md) by the pre-agreed cut line
when 0005 neared its run limit: Part A (passthrough-patched chat parity, validation, legacy upgrade,
headers and response shaping) ships in 0005; the two self-contained Part B pieces move here whole
with their proof rows, so 0005 and the goals that depend on it are not thinned.

## Why

Goal 0005's Part A implements decision 15 for Chat (legacy inbound fields upgrade, current field
names outbound, validation and shaping) and passes its gates. The mechanical guard that keeps
deprecated fields out of checked-in fixtures and mock captures, and the micro benchmark entry for
the chat rewrite path, are independent of correctness of the proxy itself and move here.

## Scope

### B2. `deprecated-field-guard`

- `.harness/DeprecatedFieldGuard.fs` and `.harness/deprecated-fields.json` with the Chat list and
  the Messages list `messages: ["output_format"]` (added by Goal 0006 when it landed first; the
  2026-12-17 Anthropic Messages API reference documents only `output_config.format`; the legacy
  field is an SDK helper argument; canonical-ir.md section 4). Before writing the Chat list,
  re-check it against the current OpenAI
  reference with a dated citation. Fetched 2026-12-17 by the 0005 author: `functions`,
  `function_call`, `max_tokens`, `prompt_cache_retention` and assistant `function_call` are marked
  deprecated; the `function` message role is not marked deprecated, and `user` is "being replaced"
  but is not marked deprecated (notes Q9).
- Fixture mode scans `tests/**/Fixtures/**/<case>.out.<wire>.json` (including
  `*.out.messages.json`) and `bench/scenarios/**/upstream.<wire>.json` (including
  `upstream.messages.json`), never `*.oracle.*`. `--captures` mode scans mock JSONL
  captures, taking the wire from the path.
- Zero scanned files is a finding. The guard is registered in `GuardRegistry` and in gate groups
  `guards` (fixture mode) and `tests` (captures after `test` and `smoke`).
- `self-test` cases: `pass`; `fail-fixture` (an `out.chat.json` carrying `max_tokens`);
  `fail-fixture-messages` (an `out.messages.json` carrying `output_format`); `fail-capture` (a
  captured `/chat/completions` request carrying `functions`); `fail-empty` (no files).

### B3. `bench micro`

- `JsonStreamRewriterBenchmarks` covers the S1 request through the full `CopilotChatWire` plan and
  one S2 chunk projection, with `[MemoryDiagnoser]`.
- The bench project compiles `Kernel/JsonRewrite` and the `CopilotChatWire` sources directly
  (net10.0, so they must not use net11-only APIs).
- Threshold: <= 4 KB allocated per S1 request and <= 256 B per S2 chunk, measured with `--job short`
  on the implementation host. PR CI keeps `--job dry`.

## Proof rows (moved from 0005, not thinned)

| Area | Proof tests (inputs) | Mutation each must catch |
|---|---|---|
| Part B guard | the 4 `self-test` cases; captures mode on `artifacts/mock-captures` after `test` and `smoke` scans >= 1 file; an `*.oracle.json` with `max_tokens` is not scanned | guard accepts a listed field; zero files pass; oracle files scanned |
| Micro benchmark | S1 request through the full plan and one S2 chunk projection with `[MemoryDiagnoser]`; `--job short` allocation thresholds <= 4 KB per S1 request and <= 256 B per S2 chunk | allocation above threshold; path skips the rewriter |

## Done when

1. `dotnet fsi build.fsx gate --json` exits 0 on the implementation host with every group `pass`;
   `guards` includes `deprecated-field-guard` (fixture mode) and `tests` includes
   `deprecated-field-guard --captures artifacts/mock-captures` after `test` and `smoke`, and both
   report 0 findings with a non-zero scanned count.
2. PR CI is green on all three tier-1 jobs.
3. `self-test` reports the 5 `deprecated-field-guard` cases.
4. `bench micro --job short` meets the allocation thresholds; the recorded output is in
   `docs/evidence/0005b-deprecated-field-guard-bench-micro.md` with the dated OpenAI deprecation
   citation and mutation logs in `docs/evidence/0005b-deprecated-field-guard-bench-micro/mutations/`.
5. Every proof row above exists, passes, drives product code, and fails under its mutation.

## Out of scope

- Everything Goal 0005 Part A shipped: passthrough-patched chat shaping, validation, legacy upgrade,
  headers, response shaping, oracle fixtures and its evidence.
- Other wires' deprecated-field lists (Responses 0008; the Messages `output_format` row is in scope
  above because Goal 0006 landed before this goal).
- `bench macro`/`equivalence`, S1/S2 pre-parity bench rows (0022).
