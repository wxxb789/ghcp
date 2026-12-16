# 0012 - Upstream admission, same-model recovery, same-wire overload fallback, timeouts, throttling, manual approval

Status: Provisional
Activation: refine against accepted earlier goals first.
Prerequisite: 0006 accepted (error dialects, and both Chat and native Messages wires, exist)
Design: [docs/design.md](../docs/design.md) (request flow), [canonical-ir section 5](../docs/design/canonical-ir.md) (retries vs overload fallback),
[aot-and-dependencies](../docs/design/aot-and-dependencies.md) (defaults, TimeProvider), [performance](../docs/design/performance.md) (regression rule); D4
Parity rows: upstream queue (concurrency 10, FIFO, depth 1000 -> 503, 429 account / 529 model cooldowns, retries 0..2,
recovery budget, backoff), overload model fallback (same wire; cross-wire in 0011), `--upstream-timeout`,
`--idle-timeout`, client-abort propagation, `--rate-limit/-r`, `--wait/-w`, `--manual`, the matching `config.json` keys.
Reference: ghc-proxy `src/clients/upstream-queue*.ts`, `src/pipeline/{runner,fallback-eligibility}.ts`,
`src/lib/{retry,request-timeout,upstream-signal}.ts`, `src/state/rate-limiter.ts`, `src/guard/approval.ts`,
`docs/design/upstream-request-queue.md`, `CONCEPTS.md` (Upstream Recovery).

## Intended advance

ghcp survives Copilot capacity events exactly as ghc-proxy specifies. There are two layers, each
deterministic under `FakeTimeProvider`:

- `UpstreamDispatcher` owns admission and same-model retries that replay the encoded bytes.
- `GenerativePipelineRunner` owns overload model fallback, re-encoding from the pristine request.

## Provisional contract

1. **Observable pass condition.**
   - HostTests (mock injecting 429/529/refused connection/slow body) reproduce each dispatcher rule:
     - the cooldown scope table;
     - FIFO with cooled models skipped;
     - queue-full `503 overloaded_error` with `Retry-After`;
     - retry bounds 0..2, with retries replaying byte-identical upstream bodies (mock log);
     - recovery budget expiry;
     - no replay after response commit;
     - timeout -> `504 timeout_error` in the route's dialect, on a Chat route and a Messages route;
     - client abort cancels upstream without an error record.
   - Runner rules, same-wire only:
     - on a terminal model-scoped 529 for a Chat model and for a native-Messages model, with a
       configured `overloadFallbacks` target on the same wire, exactly one fallback dispatch
       happens, re-encoded for the fallback model and with no new retry allowance;
     - the served model is disclosed;
     - the runner-owned `RequestBufferLease` is still valid when the fallback encodes (debug
       assertion);
     - blank, same-model and reciprocal `overloadFallbacks` entries are ignored with a warning
       naming the entry, and the valid entries are kept (D11, ghc-proxy `sanitizeConfig`).
   - `--rate-limit` with and without `--wait`; `--manual` approve/deny through a scripted console.
   - `bench compare` of S1 before/after reports no regression per the performance.md rule.
2. **Judging artifact.** `build.fsx gate`; compare output.
3. **Failure control.** Any rule that cannot be tested deterministically is redesigned until it can.
   No sleeps.
4. **Out of scope.** Cross-wire overload fallback (0011); per-account queue partitioning across
   hostnames (0013).
5. **Evidence plan.** A rule -> test table; compare output.
6. **Mergeable alone.** Yes.
