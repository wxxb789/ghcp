# 0012 - Upstream admission, recovery, timeouts, throttling and manual approval

Status: Provisional
Activation: refine against accepted earlier goals first.
Prerequisite: 0005 accepted (independent of 0006-0011)
Design: [docs/design.md](../docs/design.md) (request flow), [aot-and-dependencies](../docs/design/aot-and-dependencies.md) (defaults, TimeProvider),
[performance](../docs/design/performance.md) (regression rule); D4
Parity rows: upstream queue (concurrency 10, FIFO, depth 1000 -> 503, 429 account / 529 model cooldowns, retries 0..2,
recovery budget, backoff), overload fallback, `--upstream-timeout`, `--idle-timeout`, client-abort propagation,
`--rate-limit/-r`, `--wait/-w`, `--manual`, the matching `config.json` keys.
Reference: ghc-proxy `src/clients/upstream-queue*.ts`, `src/pipeline/*`, `src/lib/{retry,request-timeout,upstream-signal}.ts`,
`src/state/rate-limiter.ts`, `src/guard/approval.ts`, `docs/design/upstream-request-queue.md`, `CONCEPTS.md` (Upstream Recovery).

## Intended advance

ghcp survives Copilot capacity events exactly as ghc-proxy specifies, with one `UpstreamDispatcher`
below all routes, deterministic under `FakeTimeProvider`.

## Provisional contract

1. **Observable pass condition.**
   - HostTests (mock injecting 429/529/refused connection/slow body) reproduce each rule:
     - the cooldown scope table;
     - FIFO with cooled models skipped;
     - queue-full `503 overloaded_error` with `Retry-After`;
     - retry bounds;
     - recovery budget expiry;
     - no replay after response commit;
     - overload fallback disclosed in the trace;
     - timeout -> `504 timeout_error` in the route's dialect;
     - client abort cancels upstream without an error record;
     - `--rate-limit` with and without `--wait`;
     - `--manual` approve/deny through a scripted console.
   - `bench compare` of S1 before/after reports no regression per the performance.md rule.
2. **Judging artifact.** `build.fsx gate`; compare output.
3. **Failure control.** Any rule that cannot be tested deterministically is redesigned until it can.
   No sleeps.
4. **Out of scope.** Per-account queue partitioning across hostnames (0013).
5. **Evidence plan.** A rule -> test table; compare output.
6. **Mergeable alone.** Yes.
