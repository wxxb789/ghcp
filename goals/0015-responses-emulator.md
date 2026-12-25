# 0015 - Responses official emulator

Status: Provisional
Activation: refine against accepted earlier goals first.
Prerequisite: 0010a accepted
Design: [canonical-ir section 5](../docs/design/canonical-ir.md) (stateful features force `translated`)
Parity rows: `responsesOfficialEmulator`, `responsesOfficialEmulatorTtlSeconds`, local `previous_response_id`/`conversation`,
local retrieve/input_items/delete, local `input_tokens`, memory cap 10,000 entries + 60 s sweep.
Reference: ghc-proxy `src/routes/responses/emulator.ts`, `src/state/responses-emulator-state.ts`.

## Intended advance

With the emulator on, Responses clients that rely on server-side state work through ghcp, with
bounded memory and TTL expiry on `TimeProvider`.

## Provisional contract

1. **Observable pass condition.** Tests show:
   - chaining through `previous_response_id` and `conversation`;
   - resource routes served locally;
   - TTL expiry and cap eviction order as specified;
   - after 20,000 inserts, entry count <= 10,000;
   - local `input_tokens` equals the shared tokenizer's count;
   - the bridge accepts `store=true` when the emulator is on.
2. **Judging artifact.** `build.fsx gate`.
3. **Failure control.** Memory bounds are asserted, never assumed.
4. **Out of scope.** Persistence across restarts (ghc-proxy is memory-only).
5. **Evidence plan.** A behavior -> test table.
6. **Mergeable alone.** Yes (off by default).
