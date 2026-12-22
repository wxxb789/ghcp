# 0012 - Upstream admission, same-model recovery, same-wire overload fallback, timeouts, throttling, manual approval

Status: Ready (refined 2026-12-19 by Opus; r2 applies review r1 `g0012-contract-review-r1.md`, see "Change log";
operator questions Q1-Q9 in `briefs/g0012-notes.md` were accepted as written, and Q2 turned out to be parity)
Prerequisites: 0006 merged (`a276373`, PR #16). **0008 merged** (Q1: Responses create and resource routes are in
scope unconditionally; 0008 is in pre-merge review r2 on `feat/0008-responses-passthrough` `6518bd4`). If 0008 has not
merged at dispatch, stack on its branch under `briefs/stacked-goal-guidance.md`. 0007 runs in parallel (see
"Stacking"). Expected rebase conflicts: `GenerativePipelineRunner*.cs`, `PatchOutcome.cs`, `MockEndpointMap.cs`,
`GhcpEndpointMap.cs`, the parity-matrix delta table, `.harness/slice-dependencies.txt` (keep both sides' rows).
Design: [design.md](../docs/design.md) (request flow, D4, D10, D11); [canonical-ir](../docs/design/canonical-ir.md) section 3
(`ProxyError` table) and section 5 ("Retries vs overload fallback"); [aot-and-dependencies](../docs/design/aot-and-dependencies.md)
(defaults, `TimeProvider`, `UpstreamTimeoutPolicy`, cancellation); [performance](../docs/design/performance.md) (rule 5,
regression rule); [parity-matrix](../docs/design/parity-matrix.md) rows 46-47, 51, 92-96, 128, deltas `queue-pending`,
`diagnostic-headers`, `runtime-error-message`.
Parity rows: upstream queue (concurrency 10, FIFO, depth 1000 -> 503, 429 account / 529 model cooldowns, retries
0..2, recovery budget, backoff); same-model recovery incl. the connection-establishment allowlist; overload model
fallback (same wire; cross wire in 0011); `--upstream-timeout`, `--idle-timeout`; client-abort propagation;
`--rate-limit/-r`, `--wait/-w`; `--manual`; config keys `upstreamQueueConcurrency`, `upstreamQueueMaxRetries`,
`upstreamRecoveryBudgetSeconds`, `upstreamQueueBaseDelaySeconds`, `upstreamQueueMaxDelaySeconds`, `overloadFallbacks`;
the `start` flags `--upstream-queue-*`, `--upstream-recovery-budget`.
Reference: ghc-proxy v0.12.6 `a2ace26` (read-only at `Q:/repos/ghc-proxy`; its working tree is at `ee0b3d5`, whose
`src/` differs from `a2ace26` only in `src/clients/msc-auth*.ts`, verified with `git diff --stat a2ace26 ee0b3d5 -- src`).
Lines read 2026-12-19 by the author. Bun 1.4.5 probes `p1`-`p16` were run 2026-12-19 from the scratch directory
`$TMP/g12probe/` (`Q:/.tools/.temp/g12probe/`), with `fetch` stubbed (only `*.githubcopilot.com`/`api.github.com` were
answered by stubs; anything else threw), and only loopback listeners. Reviewer re-probes (`rq.ts`, `rq2.ts`, `rq3.ts`,
`p2-timed.ts`, `p16cancel.ts`) ran 2026-12-19 from `Q:/.tools/.temp/g12review/` under the same rules. Files:
- queue: `src/clients/upstream-queue.ts:146-233` (dispatch, local model cooldown offer), `:235-379` (attempt loop,
  capacity classification, commit), `:381-450` (acquire, queue-full 503), `:452-507` (cooldown wait, drain, FIFO with
  cooled waiters skipped), `:599-657` (cooldown state), `:659-726` (recovery record, budget, `getRetryDelay`,
  `getBackoffDelay`), `:728-827` (waits, `fetchBeforeDeadline`, `committed` + `ensureRetryAfter`);
  `src/clients/upstream-queue-recovery.ts:89-96` (defaults), `:98-176` (`Retry-After` grammar), `:182-199`
  (normalization), `:224-238` (`ensureRetryAfter`, `formatRetryAfter`), `:327-363` (local capacity errors), `:365-387`
  (effects); `src/lib/error.ts:52-104` (transient set, cooldown scope, connection allowlist);
  `src/clients/copilot-client.ts:150-211` (401 refresh releases the slot and re-enters the queue), `:240-305`
  (`requestStreamable` = `retryable:'capacity'`, `withRelease`), `:340-430,470-541` (per-call `retryable`);
  `src/clients/factory.ts:17-60`, `src/clients/account-queue.ts` (one queue per account runtime);
  `docs/design/upstream-request-queue.md` (2026 design note, cited as ghc-proxy's own spec);
- runner: `src/pipeline/runner.ts:100-243` (one fallback hop, pristine clone, `retryLimit = retryCount`, shared
  deadline), `:389-426` (`shouldPreservePristinePayload`, `validateFallback`), `:428-487` (served-model disclosure);
  `src/pipeline/fallback-eligibility.ts:27-79`; `src/routes/{chat-completions,messages,responses}/fallback-eligibility.ts`;
  `src/lib/config.ts:196-228` (`sanitizeConfig` for `overloadFallbacks`), `:22-26,52-60` (bounds);
- timeouts: `src/lib/upstream-signal.ts:1-137` (1800 s total deadline, `ClientAbortError`), `src/lib/request-timeout.ts`
  (`disableIdleTimeout` on generative routes), `src/lib/server-runtime.ts:25-33` (Bun `idleTimeout`),
  `src/lib/timeout-error.ts`, `src/server.ts:173-212,313-325`;
- guard: `src/guard/{gate,approval}.ts`, `src/state/rate-limiter.ts`, `src/routes/middleware/request-guard.ts`,
  `{ guarded: true }` on chat, messages (+ `count_tokens`), models, responses (all five), embeddings, images, decisions,
  systemone; `src/start.ts:560-576` (`parseIntArg`), `:625-760` (flags);
- consola 3.4.2 `dist/chunks/prompt.mjs` (`confirm`: `y`/`n` keys, Enter = initial `true`, cancel = `Symbol(clack:cancel)`,
  which `handleCancel` maps through `switch (opts.cancel)` to the default case `opts.default ?? opts.initial`).

## Why

ghcp sends every request upstream exactly once. Copilot answers 429 (account rate limit) and 529 (model overload) in
bursts. ghc-proxy absorbs them with a per-account admission queue, same-model retries that wait for cooldowns, a
recovery budget, and one hop to a configured fallback model. ghcp has none of this. It also has no upstream timeout
(`HttpClient.Timeout` is infinite), no `--idle-timeout`, no local throttle and no `--manual`. Delta `queue-pending`
records the gap. This goal closes it. The design keeps two layers (canonical-ir.md section 5):
- `UpstreamDispatcher` owns admission and the same-model retries, which replay the encoded bytes.
- `GenerativePipelineRunner` owns overload fallback, which re-encodes from the pristine request.

Both layers run deterministically under `FakeTimeProvider`, with injected jitter.

## Starting point (`main` `a276373`, plus 0008 as on `feat/0008-responses-passthrough` `6518bd4`)

- `UpstreamDispatcher` (133 lines; 152 on the 0008 branch): `PostAsync`/`GetAsync` (+ 0008 `GetResourceAsync`/
  `DeleteResourceAsync`). It does one `SendAsync` with `ResponseHeadersRead` and a single 401 refresh-and-replay
  (`ReplayOnceAsync`). There is no queue, no retry, no timeout and no jitter. `CopilotHeaders.Apply` adds a fresh
  `x-request-id` GUID on every send.
- `UpstreamFailureException.FromResponseAsync` implements `throwUpstreamError` and copies the upstream `retry-after`.
  `ProxyErrorMapping.Map` is total. `ProxyErrorKind.QueueFull`/`Timeout` exist (`ProxyErrorBody.TypeFor`: QueueFull ->
  `overloaded_error`). There is no kind for a local rate limit or for an approval rejection.
- `GenerativePipelineRunner` (369 lines; 380 + `GenerativePipelineRunner.Responses.cs` on 0008) validates, resolves,
  plans, rewrites and dispatches once per protocol. It returns `PatchOutcome`. The handlers rent the request buffer and
  return it after `ExecuteAsync` returns. `RequestBufferLease` belongs to 0007 and does not exist yet.
- Config: the six keys are parsed with ghc-proxy's bounds (`GhcpConfigKeyRegistry.cs:105-110`), owner `0012`,
  `AppliedInThisBuild: false`. `GhcpRuntimeOptions` has none of them. `StartCommand` has no timeout, queue, throttle or
  manual flags. `IntegerArguments.TryParse` is ghc-proxy's `parseIntArg`.
- `CopilotHttpClientSetup`: `client.Timeout = Timeout.InfiniteTimeSpan`, `ConnectTimeout = 10 s`.
- HostTests have `ObservingFakeTimeProvider` (`WaitForTimerAsync`), `RefusedChatHandler`, `CapturingLoggerProvider`.
  The mock has `MockStreamGate` and a single `ErrorStatus` knob. It cannot script a per-call sequence.
- Delta `queue-pending` is asserted by `tests/Ghcp.HostTests/ErrorRouteTests.cs:22,151` and by the fixtures
  `Fixtures/ErrorDialect/messages-upstream-{429,529}-queue-pending.expected.json` (0006). 0008 adds its route-level
  429/529 cases under the same delta.

## Oracle findings this contract pins (author probes 2026-12-19; the implementer re-runs them under `probes/`)

**Admission** (`p1`, `p4`, `p6`). The rules below come from the queue, driven by a virtual clock, captured timers and a
pinned `random`.
- Concurrency and FIFO. The default is 10 active slots. The 11th request queues and is granted when a slot is released.
  Pending requests are granted strictly FIFO (`p1 A1`: `b0,b1,b2`).
- Queue full. Depth 1000 counts every waiter, cooled ones included. Admission past the depth fails with
  `503 {"error":{"message":"Upstream queue full","type":"overloaded_error"}}` and no `retry-after`. On
  `/v1/messages` the same error takes the Anthropic envelope (`p1 A2`, `p4 E1`).
- Exception to queue full. If a slot is free, an eligible request is granted even when cooled waiters fill the depth.
  A cooled request at full depth still gets the 503 (`p6 cooledWaitersDoNotBlockEligible`).
- Cooldown scope:
  - 429 is account scope and blocks every model until the deadline. At `t+2999` nothing is granted; at `t+3000` the
    request is granted (`p1 A4`).
  - 529 with a model is model scope. The drain skips waiters for the cooled model and grants a later waiter for
    another model first (`p1 A3`: `Y-held, Y1, X1`; `p7 T3`: a cooled request waits for the cooldown, then dispatches
    once).
  - 529 without a model is request scope: no shared state, but `retry-after` is still synthesized (`p1 A5`).
- Ownership:
  - The cooldown is installed before the lease is released, also when the retry count is 0.
  - The slot is held until the body is consumed or the stream ends.
  - A client abort while queued removes the waiter, and the next waiter is granted (`p1 A13`).
  - A client abort while active releases the slot (`p4 E1` `snapshotAfterAbort`).

**Same-model recovery** (`p1 A6`, `A11`; `p2 R1`, `R5`; `p8`; `p13`).
- Generation calls (Chat, Messages, Responses create) are `retryable:'capacity'`. They replay only on 429 and 529:
  500, 502, 503 and 408 are one call. Effect-free calls are `retryable:true` and also replay on 408, 500, 502, 503
  and 504. These are the models catalog GET, Responses retrieve, `input_items` and `input_tokens`. Responses DELETE
  never replays.
- Both classes also replay connection-establishment failures: `ECONNREFUSED`, Bun `ConnectionRefused`, `ENOTFOUND`
  and `EAI_AGAIN`. Not replayed: reset, timeout shapes, a generic `TypeError`. Capacity and connection retries share
  one counter.
- Retry limit: the default is 1 and the range is 0..2. `529x3` with max 2 makes 3 calls, then returns 529.
- A retry replays byte-identical bodies, the same `x-request-id` and the same bearer (`p13 replay`).
- A 401 refresh-and-replay does not consume the retry counter. The 401 releases the slot before the refresh, and the
  replay re-enters admission (`p8 b401then429`: 401 -> token -> replay -> 429 -> retry -> 200).
- After a 2xx response is returned, there is no replay and no fallback, even if the stream fails before its first
  event.

**Retry-After and backoff** (`p1 A7-A10`, `p3`).
- Grammar. After header trimming, one or more ASCII digits, optionally followed by `.` and one or more ASCII digits,
  is seconds: `ms = ceil(s*1000)`, so `0.0001` -> 1 ms, `" 7 "`/`"07"` -> 7000, and `"1."`/`".5"` are invalid
  (reviewer probe `rq3`). An IMF-fixdate (`Fri, 18 Dec 2026 00:00:10 GMT`) is measured against the upstream `Date`
  header if it parses, else wall-clock now, and a past date gives 0. The date check is JS `Date.parse`: a wrong
  weekday is accepted, `31 Feb` rolls over (6393610000 in `rq3`), `23:59:60` is accepted and hour `24` is rejected.
  `1e3`, `-1`, `+3`, `Infinity`, `UTC` dates and words are invalid.
- Backoff when the header is absent or invalid: full jitter `floor(min(base*2^n, maxDelay, remainingBudget) * r)`,
  where `n` is the retry count (0 for the first retry), `base = 2000 ms` and `maxDelay = 60000 ms`. `r` is
  `random()` clamped to `[0,1]`. Pinned `r` gives `0, 500, 1000, 1500, 1999` ms for the first retry
  (`r = 0, .25, .5, .75, .9995`) and twice that for the second retry.
- A valid server value is a lower bound. `maxDelay` never clamps it. It is stored as the full cooldown deadline. If
  it does not fit the remaining budget, the retry is skipped and the response commits with the source header
  (`p1 A10`: `retry-after: 10`, budget 10 s, one call).
- `Retry-After` on terminal capacity responses:
  - a valid upstream value is kept verbatim (`7`, `2.5`, HTTP-date);
  - an absent or invalid value is replaced by `String(ceil(delayMs/1000))`, where `delayMs` is the jitter of the
    **last** classified attempt: `floor(min(2000*2^n, 60000, remaining)*r)`. With `n = 0` (retries 0) the result is
    `0` for r < 0.0005, `1` for 0.0005 <= r < 0.5005, and `2` for r >= 0.5005 (`p1 A8`; `p3` route-level, both
    dialects; reviewer probe `rq`: r = 0.5001 -> `1`). With `n = 1` (default retries 1) it is `1`/`2`/`4` at
    r = 0.0004/0.5/0.9995 (reviewer probe `rq2`); `0` is unreachable under the default policy;
  - this is the nondeterminism that 0006 and 0008 recorded as "1 or 2". It is fully determined by `r`.
- When `Math.random` is read. The queue captures `Math.random` when it is constructed, which happens lazily on the
  first request. Reassigning it later has no effect (`p2 R2`: every value `0`). Generators must therefore pin it
  before importing ghc-proxy.
- Local capacity errors:
  - A request that meets a cooldown longer than its recovery budget fails at once without an upstream call. A 529
    cooldown gives `529 {"error":{"message":"The selected upstream model is temporarily overloaded.","type":"overloaded_error"}}`.
    A 429 cooldown gives `429 ... "The upstream account is temporarily rate limited." ... "rate_limit_error"`.
    `retry-after` is the remaining cooldown rounded up (`p6 accountCooledBeyondBudget`: `30`, then `29` after 1 s;
    `p11`: `29` after 1.234 s).
  - A retry fetch that is still pending when the budget expires is aborted and gives the same local error with the
    backoff-derived `retry-after` (`p6 retryFetchHangs429/529`).
  - A connection error followed by a budget expiry rethrows the original connection error. It maps to 500 with the
    runtime message (`p6 refusedThenHang`).

**Overload fallback** (`p2 R3-R4`, `p4 E2`, `p6`, `p10`, `p11`, `p13`, `p14`).
- When it triggers. A terminal 529 on the source after the same-model retries (`src, src, tgt` with retries = 1), or
  a local 529 error. A 429 never triggers it (`p2 R3 chatFallback429NoFallback`).
- Pre-existing cooldown. If the source model is already cooled, a fallback exists and it is eligible, the source
  gets no upstream call and the fallback is dispatched directly (`p2 R3 cooledSourceSecond`, `p10 second`). Without a
  usable fallback the request waits out the cooldown and then dispatches once (`p2-timed`: first call at +29 998 ms;
  `p7 T3`). If the cooldown is longer than the budget, the request gets the local 529 error (`p11`).
- Lookup. The key is the resolved source model id after dash/dot normalization: client `gpt-4-1` matches key
  `gpt-4.1`, but key `gpt-4-1` matches nothing. The target is an exact catalog id, so a target `gpt-4-1-mini` is
  unknown (`p13`).
- Rejections, each answered with the source error: not configured, same model, unknown target, the per-route
  eligibility table, and a target that is itself cooled (`p4 E2 sourceThenCooledTarget`: source body, synthesized
  `retry-after`).
- Eligibility tables (`p6`, `p14`):
  - Chat checks tools (non-empty array), `parallel_tool_calls === true`, `stream` vs `streaming === false`, vision,
    `reasoning_effort` (anything but `'none'`, including `null`), `thinking_budget > 0` and `response_format.type` not
    `text`. It never checks endpoints.
  - Messages first rejects targets with no strategy. Any tools require parallel tool calls. It checks
    `thinking.type` `enabled|adaptive` and rejects an `output_config.format` on a chat-served target.
  - Responses requires a `/responses` target (bridge off).
- Dispatch. The fallback is dispatched once with no retry allowance: `retryLimit = retryCount`, and a 529 on the
  target returns the target's error (`p2 R3 chatFallbackFails529`: body `tgt busy`).
- Re-encoding. The fallback request is re-encoded from the pristine request for the target. On Messages,
  `max_tokens` 20000 is clamped to the target's 8000. The fallback gets a new `x-request-id` (`p13 messagesReencode`).
- Deadlines:
  - The source attempts and the fallback share one upstream deadline (`p14`: `--upstream-timeout 3` -> 504 at
    `t0+3000` during the fallback fetch).
  - A fallback fetch still pending when the recovery budget expires gives
    `504 {"error":{"message":"The upstream recovery budget was exhausted.","type":"timeout_error"}}` (`p11`).
- Disclosure. Non-stream: the top-level `model` is replaced, and so are `message.model` and `response.model`. Stream:
  every SSE `data` that contains `"model"` and parses is rewritten the same way (Chat chunks, `message_start`).
  Other frames pass byte-identical.
- `sanitizeConfig` (`p5 U3`, `p13`):
  - keys and values are trimmed;
  - entries with a blank source, a blank target or source == target are dropped;
  - for each remaining pair whose target maps back to its source, both are dropped (a 3-cycle `a->b->c->a` is kept);
  - one warning lists the dropped original keys: `config.json contains invalid overloadFallbacks entries: <k1>, <k2>.
    Ignoring those entries.`, with an empty key shown as `<blank>`;
  - a non-object value, or a non-string value, is the generic invalid-field path (the field is omitted).

**Timeouts and abort** (`p4 E5-E6`, `p7`, `p9`, `p12`, `p15`).
- `--upstream-timeout` (default 1800 s, 0 = disabled) is a total-duration deadline. It is created when the pipeline
  starts, after the guard, and covers queue wait, retries, the fallback and body streaming.
  - Before headers: `504 timeout_error` "Upstream request timed out before a response was received." in the route
    dialect.
  - While queued: 504 with no upstream call (`p7 T1`, Messages dialect).
  - Mid-stream: the stream ends after the frames already sent, with status 200, no error event and no `[DONE]` (`p4
    E5`, Chat; `p7 T2`, native Messages).
- `--idle-timeout` (default 120 s, applied only when the flag parses) is Bun `serve.idleTimeout`:
  - a keep-alive connection idle after a response is closed (`p9`: closed at about 4 s with idle = 2);
  - a connection that never sends a request is not closed, and a request pending upstream is not closed (`p9`: both
    still open at 12 s);
  - a value of 256 or more makes `listen` throw (`p12`);
  - an invalid flag falls back to Bun's default (`p15`: the keep-alive was still open at 30 s).
- Client abort. The upstream fetch is aborted with `ClientAbortError`, the queue slot or waiter is released, no
  error is recorded, and the request is marked aborted (`p4 E1/E6`). In-process `app.handle` reports such requests as
  504 because the client signal is an `AbortError`. A real client never sees that response.

**Throttle and approval** (`p2 R6-R7`, `p4 E3-E4`, `p5 U1-U2`, `p8 c`, `p16`).
- Guarded routes: chat, messages, `count_tokens`, `GET /models`, the five Responses routes, embeddings, images,
  decisions and systemone. `/health`, `/token`, `/usage` and unknown routes are not guarded.
- Order: rate limit, then approval. A request refused by the rate limit is never prompted.
- Malformed JSON (`{bad`) is rejected (400 Bad Request) before the guard: it consumes no slot and gets no prompt. A
  schema-invalid body passes the guard first: it consumes the slot (the next valid request gets 429) and it is
  prompted (`p4 E3`, `p8 c`).
- Rate limit, no-wait mode (`p5 U1`):
  - `429 {"error":{"message":"Rate limit exceeded","type":"rate_limit_error"}}`, Anthropic envelope on Messages
    routes, no `retry-after`;
  - warning `Rate limit exceeded. Need to wait <ceil(s)> more seconds.`;
  - the slot reopens at exactly `last + interval` (at +9999 ms -> 429, at +10000 ms -> ok);
  - interval 0 means no limit.
- Rate limit, `--wait` mode:
  - each waiter claims the next slot synchronously, so waits are `10000, 20000` for three requests at interval 10 s;
  - warning `Rate limit reached. Waiting <ceil(s)> seconds before proceeding...`;
  - three requests at `-r 1 -w` complete at about 1 s, 1 s and 2 s (`p4 E4`).
- `--rate-limit` parses with `parseIntArg`, minimum 0. An invalid value warns `Invalid --rate-limit value "<raw>".
  Rate limiting disabled.` (`p5 U2`). `--wait` without `--rate-limit` has no effect. Neither is a `config.json` key.
- `--manual` shows the prompt `Accept incoming request?` (confirm).
  - `n` rejects with `403 {"error":{"message":"Request rejected","type":"forbidden"}}` (Anthropic envelope on
    Messages).
  - `y` or Enter approves (the initial value is `true`).
  - Cancel (Esc or Ctrl+C in the raw-mode prompt) rejects with 403. consola maps the clack cancel symbol to
    `opts.default ?? opts.initial`, which is `undefined` (`p16cancel`, real keypresses). `p2 R7 cancelSymbol` stubbed
    the prompt and is not an oracle.
  - `undefined` rejects.
  - With stdin at EOF the prompt never resolves (`p16`: still pending at 5 s).
  - Prompts are not serialized and are not cancelled by a client abort (read from `approval.ts`).

**`p2 R3.cooledSourceNoFallback` (resolved by the reviewer 2026-12-19).** p2's `run()` has no client deadline. The
request waited out the real 30 s model cooldown (inside the 60 s budget) and then dispatched once (timed re-run:
first call at +29 998 ms). This matches `p7 T3`. In `p10`/`p10b` `thirdNoFallback` and `p3 whileCooled`, the
probe's 1.5 s client abort is reported as 504 by in-process `app.handle`. Those 504s are not a ghc-proxy local
error. The generated virtual-clock oracle pins the wait-then-dispatch behavior.

## Scope

### A. `UpstreamAdmission` slice (new): `UpstreamAdmissionQueue`

- There is one queue per route target. Until 0013 there is one process-wide target, created in `GhcpApplication`. The
  options are `Concurrency` (>= 1, default 10), `MaxQueueDepth` (1000, no flag), the account deadline and a per-model
  deadline map keyed by the effective upstream model.
- All state is under one lock. Waiters are FIFO `TaskCompletionSource<AdmissionLease>` with
  `RunContinuationsAsynchronously`. One coalesced `ITimer` from the injected `TimeProvider` tracks the earliest wake
  (cooldown or waiter recovery deadline). Monotonic time is `TimeProvider.GetTimestamp()`.
- `AcquireAsync(AdmissionRequest, CancellationToken)` follows ghc-proxy `acquire` exactly:
  1. If a slot is free and the request is eligible, drain older waiters first and then grant.
  2. Otherwise, at full depth, run one drain and re-check, then throw `ProxyErrorException` with
     `ProxyErrorKind.QueueFull`, 503, no `Retry-After`. There is no slice-owned exception type, so `ProxyErrorMapping`
     (Kernel) gains no `Features.*` reference.
  3. Otherwise enqueue.
- Cancellation removes the waiter and reschedules the wake.
- `AdmissionLease` is an idempotent `Release`. A release drains. `InstallCooldown(scope, model, delay)` drains.
  `Snapshot()` returns `active`, `concurrency`, `pending`, `maxPending`, `accountCooldown` and `modelCooldowns`; 0016
  publishes it.
- Test seam `IUpstreamAdmissionObserver` (default no-op). It receives `Queued`, `Granted(sequence)`, `Rejected`,
  `Cooldown` and `Woke` under the lock, each with a monotonically increasing grant sequence. Concurrency proofs read
  this log. They never sample timing.

### B. `UpstreamRecovery` slice (new): policy, jitter, `Retry-After`

- `UpstreamRetryClass` { `None`, `Capacity`, `EffectFree` } is the call site's declaration. It lives in
  `UpstreamDispatch` (the call-site API, with `UpstreamAttempt` and `UpstreamExchange`), so the existing
  `Any -> UpstreamDispatch` row covers every caller. `UpstreamRecovery` holds only the policy internals listed below.
  Generation POSTs (Chat, Messages, Responses create) declare `Capacity`. `ModelCatalog` GET, Responses retrieve,
  `input_items` and `input_tokens` declare `EffectFree`. Responses DELETE declares `None`. The GitHub-host calls
  (`GetGitHubAsync`: usage, token exchange) declare `None`, because ghc-proxy's `GitHubClient` calls `fetch`
  directly, outside the queue. 0014 declares its own routes.
- `ConnectionEstablishmentClassifier` walks the exception chain to a bounded depth of 5, including
  `AggregateException.InnerExceptions`. `SocketException` with `ConnectionRefused` is `connection-refused`;
  `HostNotFound` or `TryAgain` is `dns`. Anything timeout-like (`ProxyErrorMapping.IsTimeoutLike`), TLS
  (`AuthenticationException`), `ConnectionReset`, a proxy tunnel failure or an unclassified `HttpRequestException` is
  not retryable.
- `RetryAfterValue.TryParse(string?, DateTimeOffset? upstreamDate, DateTimeOffset now, out long ms)` implements the
  grammar above and `ceil`. `RetryAfterValue.Format(long ms)` is `max(0, ceil(ms/1000))` as invariant digits.
  `RetryAfterValue` is a hand-written ASCII parser (`'0'..'9'`, no `Regex`). The fixdate path reproduces
  `Date.parse`. The table pins: wrong weekday accepted; `31 Feb` rolls over; `:60` accepted; hour `24` invalid;
  `" 7 "`/`"07"` = 7000; `"1."`/`".5"` invalid; `0.0001` = 1 (reviewer probe `rq3`). `RetryAfterValue` >= **26**.
- `UpstreamRecoveryOptions` holds `MaxRetries` (0..2, default 1), `RecoveryBudget` (1..120 s, default 60),
  `BaseDelay` (default 2 s), `MaxDelay` (default 60 s) and `Jitter` (`Func<double>`, default `Random.Shared.NextDouble`,
  clamped to `[0,1]`). Normalization follows `normalizeQueueOptions`. Backoff is
  `floor(min(base*2^n, max, remaining) * r)` in milliseconds as `double`, with the same IEEE arithmetic as JS.
- `UpstreamRecoveryRecord` (per request) holds `RetryCount`, `RetryLimit`, `StartedAt`, `Deadline`, `Cooldown`,
  `PublicError` (status + `retry-after` text), `SourceModel`, `FallbackFetchStarted` and a `RequestId`. The record is
  created by the runner (or by the dispatcher for non-pipeline calls) and is shared by the source attempts and the
  fallback.

### C. `UpstreamDispatcher`: one dispatch loop below every slice

- New entry point: `SendAsync(UpstreamAttempt attempt, CancellationToken)`. It returns an `UpstreamExchange`
  (`IAsyncDisposable`: `HttpResponseMessage` + `AdmissionLease`). The exchange releases the lease once, when the body
  is consumed, the stream ends, the caller aborts, or the exchange is disposed.
- `UpstreamAttempt` carries: method, path, body `ReadOnlyMemory<byte>`, headers, `RetryClass`, `EffectiveModel`, the
  record, the upstream deadline, `FallbackAttempt` and `OfferLocalModelCooldown`. The existing
  `PostAsync`/`GetAsync`/`GetResourceAsync`/`DeleteResourceAsync` become thin wrappers. Callers that need no exchange
  read the body and dispose it.
- The loop reproduces `runDispatch` + `dispatch`:
  - throw if the fallback target is cooled;
  - offer a local model cooldown;
  - acquire;
  - send with the recovery deadline linked once recovery has started;
  - on send failure, honor the total upstream deadline first, then the recovery deadline or its linked timer;
    only then classify the independent failure for connection recovery;
  - classify the status: install the cooldown and the public error, decide whether to replay, check the budget fit;
  - commit, or discard the body, release, back off with `TimeProvider`-based `Task.Delay`, and loop.
- On commit of a capacity status, the client-visible `retry-after` is ensured as pinned. An existing equal value is
  left untouched.
- **Replay identity.**
  - Same-model retries rebuild the `HttpRequestMessage` from the same body bytes and the same header values, including
    the bearer and the `x-request-id` drawn once per attempt chain.
  - The 401 refresh-and-replay keeps 0003's single-flight refresh. It releases the slot before the refresh and re-enters
    admission. It does not consume the retry counter. It draws a new `x-request-id`, which matches ghc-proxy's
    recursive `request()`.
  - The dispatcher never re-encodes.
- **`UpstreamTimeoutPolicy`** (aot-and-dependencies.md "HTTP"):
  - one `CancellationTokenSource` with the upstream deadline, created with the injected `TimeProvider`;
  - it is created once per runner exchange, when `ExecuteAsync` starts, and once per direct call;
  - it is linked with `HttpContext.RequestAborted`;
  - it is not `HttpClient.Timeout`;
  - 0 disables it.
  Deadline cancellation before headers maps to `504 timeout_error`, except for an undispatched fallback (section D).
  After commit it ends the body read like any mid-stream failure (no error event, effect `stream_upstream_failed`).
  A client abort takes precedence and is distinguished by `RequestAborted.IsCancellationRequested`. On abort: no
  response is written, no error log, and the slot or waiter is released.
- Terminal failures, as exceptions the runner and the terminal mapping recognize:
  - `UpstreamFailureException` (now carrying the record) for committed non-2xx responses;
  - a local capacity error for status 429, 529 or 504, with the pinned messages and `retry-after`, thrown as
    `ProxyErrorException` with the new `ProxyErrorKind.LocalCapacity` and `RetryAfter` set on the `ProxyError`;
  - the original connection exception;
  - queue full (`ProxyErrorException`, `QueueFull`).
  `QueueFull`, `LocalCapacity`, `RateLimited` and `ApprovalRejected` are all `ProxyErrorException`, so
  `ProxyErrorMapping` gains no new `Features.*` reference. Only the terminal-529 claim stays a typed exception:
  `TerminalCapacityException` in `UpstreamDispatch` (which `ProxyErrorMapping` already references), wrapping either the
  `UpstreamFailureException` or the local 529 `ProxyErrorException`, with `IsTerminalCapacity529` and a one-shot
  `TryClaimFallback()`, the equivalent of `TerminalUpstreamRecoveryError`. It maps exactly as the error it wraps.
- Effects, appended to the caller's effect list for 0016: `recovery.queued` (a grant that waited longer than 0),
  `recovery.retry`, `recovery.cooldown`, `recovery.budget_exhausted` (deadline exceeded or server delay too long).
- Warning log through `[LoggerMessage]`, text exactly as ghc-proxy:
  `Upstream <rate limited (429)|overloaded (529)|<status>>; retrying <METHOD> <path> in <dur> (attempt <n>/<limit>)`.
  `<dur>` is `<ms>ms` below 1000, otherwise round(s) followed by `s`. No prompt, body, header or token is logged.

### D. `GenerativePipelineRunner`: same-wire overload fallback (new partial `GenerativePipelineRunner.Fallback.cs`)

- One `UpstreamRecoveryRecord` and one upstream deadline per exchange. The source attempt runs as today, plus the
  `OfferLocalModelCooldown` predicate. The predicate is true iff a valid, eligible fallback exists for the resolved
  source model (ghc-proxy `offerLocalModelCooldown`).
- The runner creates the record and reads the terminal-529 claim, so it needs the new row
  `GenerativePipeline -> UpstreamRecovery`. The fallback map reaches the runner as a Kernel value,
  `Kernel/Wire/OverloadFallbackMap` (sanitized, immutable), built by `GhcpConfiguration` and injected by `Hosting`. No
  `GenerativePipeline -> GhcpConfiguration` row is added.
- On a terminal 529 before commit:
  1. If the record has no source model, rethrow.
  2. Validate in order: configured (key = resolved source id), not the same model, target in the catalog by exact id,
     route eligibility.
  3. Claim the fallback once.
  4. Re-run model resolution, the passthrough decision and the wire patch plan **from the pristine request bytes**
     with `model` set to the target. The pristine bytes are the handler-owned buffer on `main`, or 0007's
     `RequestBufferLease` if 0007 merged first (see "Stacking").
  5. Set `RetryLimit = RetryCount` and dispatch once with `FallbackAttempt = true`.
- **Same wire only.** The target's selected upstream wire must equal the source selection's wire: Chat route ->
  `CopilotChat` (ghc-proxy's Chat eligibility never checks endpoints); Messages route -> the target must select the
  same wire as the source, i.e. native `/v1/messages` (`CopilotMessages`) when the source is native, or the 0007a
  translated `CopilotChat` when the source is translated; Responses route -> the target must advertise
  `/responses`. A Messages target that `WireSelector` would serve through a different wire (chat or responses for a
  native source; native Messages or Responses for a translated source) is rejected with reason
  `cross-wire-pending` and the source error. This is delta `overload-fallback-cross-wire-pending` (Q7), and 0011
  removes it.
- Eligibility checks are facts read from the protocol scanners. `OpenAiChatRequestFacts`,
  `AnthropicMessagesRequestFacts` and `OpenAiResponsesRequestFacts` gain any missing booleans: tools non-empty,
  `parallel_tool_calls === true`, `stream === true`, vision part (recursive `image|image_url|input_image`),
  reasoning-effort requested, thinking, structured-output format. They are evaluated against `ModelProfile`. There is
  no second parse.
- Outcomes. A rejection, a cooled target or any failure before the fallback fetch rethrows the **source** error.
  This includes expiration of the shared upstream deadline while the fallback is still queued. Once dispatched, the
  fallback returns the **target** outcome; expiration of the shared deadline before headers then maps to
  `504 timeout_error`. A client abort always propagates instead of committing either error.
- Disclosure. On success the client sees the target id.
  - Non-stream JSON: `SetAtPath model`, `message.model`, `response.model`, only where present as strings. This goes
    through `JsonStreamRewriter`, canonical-equal (deltas `*-response-bytes`).
  - Stream: a frame producer `OverloadFallbackModelDisclosure` touches only `data` containing `"model"` that parses
    as an object. All other frames are copied raw.
  - `PatchOutcome` gains `OverloadFallback(Source, Target)` for 0016's model trace.
- LOC. `GenerativePipelineRunner.cs` must not grow past 800 lines and gets no ratchet row. Fallback code lives in the
  new partial and in `OverloadFallbackEligibility.cs`.

### E. Configuration, CLI, hosting

- The six keys become `AppliedInThisBuild: true`, owner 0012. `overloadFallbacks` is sanitized as pinned, with
  ghc-proxy's warning text. The keys are listed in document order. ghc-proxy's JS object order puts integer-like keys
  first; that is delta `overload-fallbacks-warning-order` (none).
- `start` flags, parsed by `IntegerArguments` with ghc-proxy's bounds and fallback messages (copied verbatim from
  `start.ts:737-744`):
  - `--upstream-timeout` (0..max, default 1800);
  - `--idle-timeout` (0..max at parse time; Q5);
  - `--upstream-queue-concurrency` (min 1), `--upstream-queue-retries` (0..2), `--upstream-recovery-budget` (1..120),
    `--upstream-queue-base-delay`, `--upstream-queue-max-delay`;
  - `--rate-limit/-r`, `--wait/-w`, `--manual`.
  The CLI overrides `config.json`, which overrides the default. `GhcpRuntimeOptions` carries the resolved values.
- `--idle-timeout N` sets `KestrelServerOptions.Limits.KeepAliveTimeout`: N seconds, or `Timeout.InfiniteTimeSpan`
  for 0. Without the flag the default is 120 s. An invalid value gives the warning and Kestrel's default keep-alive
  (130 s), not Bun's; that is recorded in delta `idle-timeout-range`. N >= 256 is a usage error with exit 2 (Q5, delta
  `idle-timeout-range`); ghc-proxy throws at `listen`. Kestrel also closes a
  connection that never sends a request; Bun does not. That is delta `idle-timeout-silent-connection` (none).
- `ProxyErrorKind` gains `LocalCapacity` (type by status: 429 `rate_limit_error`, 529 `overloaded_error`, 504
  `timeout_error`) in Part A, and `RateLimited` (429 `rate_limit_error`) and `ApprovalRejected` (403 `forbidden`,
  ghc-proxy's non-standard type, parity) in Part B. These are canonical-ir.md section 3 table edits.

### F. `RequestGuard` slice (new; replaces slice-map's `RequestRateLimit/` + `ManualApproval/`): Part B

- `Kernel/InboundGuard/IRequestGuard.AcquireAsync(ErrorDialectKind, CancellationToken)` is implemented by
  `RequestGuardChain` (rate limiter, then approval) and registered in DI by `GhcpApplication`. Consumers depend on the
  Kernel interface only, so no slice row is added.
- Call sites, at ghc-proxy's position:
  - the runner calls it after the validator's syntax phase (`Bad Request` class: malformed, empty, invalid UTF-8,
    duplicate keys) and before schema validation (Q6);
  - `ModelsListHandler` calls it first;
  - the Responses resource handlers (0008) call it first;
  - 0007's `count_tokens` and 0014's routes adopt it when they land.
- `RequestRateLimiter` reproduces `RateLimiter` on `TimeProvider` monotonic time (delta `rate-limit-monotonic`, none;
  Q9). No-wait mode throws `RateLimited` and logs the warning text. Wait mode claims the next slot under a lock before
  awaiting `Task.Delay(wait, timeProvider, ct)`. A cancelled waiter keeps its claimed slot, as in ghc-proxy.
- `ManualApprovalGate` uses `IApprovalConsole`: a BCL console implementation, plus a scripted one in tests. The
  scripted console is a queue of typed events (`Key(ConsoleKey, char)`, `Cancel`, `EndOfInput`) and records each
  `Prompt(string text)` call in a list, which tests compare by equality.
  - The prompt is a two-state confirm whose cursor starts on Yes, rendered `Accept incoming request? (Y/n)` and
    re-rendered as `Yes`/`No` when the cursor moves.
  - `y`/`Y` approves at once and `n`/`N` rejects at once (`ApprovalRejected`), with no Enter needed.
  - `LeftArrow`, `RightArrow`, `UpArrow`, `DownArrow`, `h`, `j`, `k`, `l` and uppercase `H`, `J`, `K`, `L` toggle the
    cursor (review r3 C1: in ghc-proxy uppercase `H`/`J`/`K`/`L` + Enter also rejects with 403; they are not
    ignored).
  - Enter submits the cursor's current value. An operator who moves to No and presses Enter is rejected, never
    approved.
  - Every other key is ignored (parity: Tab and `x` leave the cursor on Yes). Space is ignored. ghc-proxy's behavior
    on Space+Enter is not pinned (`p16cancel`: pending at 5 s).

  This follows consola 3.4.2 / clack `ConfirmPrompt` (reviewer probe `p16cancel`, arrows/hjkl + Enter -> 403).
  - Ctrl+C/Esc **rejects** (parity; real consola cancel -> `undefined` -> 403). While a prompt is reading,
    `Console.TreatControlCAsInput = true`, so Ctrl+C is read as a key (`ConsoleKey.C` with `Control`) and does not
    raise `CancelKeyPress`/SIGINT host shutdown. The previous value is restored after each prompt. Outside a prompt,
    Ctrl+C keeps shutting the server down.
  - EOF or redirected stdin rejects, with one warning per process (Q3, delta `manual-approval-eof`).
  - Prompts are serialized FIFO. A client abort removes a queued prompt and discards an answer already given (Q4,
    delta `manual-approval-serialized`).
  `Console.ReadKey` is cross-platform BCL, so no `Platform/` code is needed. The guard is skipped entirely when
  neither flag is set (zero cost on the hot path).

### G. Delta `queue-pending` removed

- The row is deleted from parity-matrix.md and from every fixture allowlist.
- The 0006 and 0008 route cases that assert "exactly one upstream call" for 429/529 are rewritten. They now assert the
  default policy: two calls, the synthesized `retry-after` at the pinned `r`, and the 0006 diagnostic headers.
- Their fixtures are regenerated by this goal's generator under new names (`*-queue.{oracle,expected}.json`). The old
  files are deleted and listed in `docs/evidence/0012-upstream-queue-recovery/probes/superseded.json` (Q8, section H).
- **Every existing case whose upstream status is 408/429/500/502/503/504/529** is listed in the evidence, in a
  table with one of two dispositions:
  - (i) **pinned to the policy its oracle used**: retries 0 is set in the test's options (for 0006/0008 cases, a
    typed `FrozenSet<string>` of case names in the consuming test class; never by editing a 0006/0008 fixture). This applies to every 0006/0008 oracle generated with
    `maxRetries: 0` or as a direct oracle;
  - (ii) **regenerated** under the default policy at pinned `r` (the two `queue-pending` pairs per goal).

  The table covers at least the 0006 ErrorDialect `*-429-*`, `*-529-*` and `*-500-*` cases, the 0008
  ResponsesResources 429/500/502/529 cases, `UpstreamFailureTests`, `OperatorRoutesTests`,
  `ResponsesParityResponseTests` and smoke `upstream-429`.
- `HostFixture.StartAsync` gains `TimeProvider? timeProvider` and `Func<double>? jitter` parameters, passed to
  `GhcpApplicationOptions`. Any HostTests case that reaches a retry wait uses `ObservingFakeTimeProvider` and
  advances it explicitly. No HostTests case waits on the real clock for a backoff or a `retry-after`.
- Known affected cases and how each is re-pinned (author survey of `a2763737` and `6518bd4`; the evidence table is
  the binding list and may only grow):

  | Case | Change under the default policy | Re-pin |
  |---|---|---|
  | 0006 `ErrorDialect/messages-upstream-429-nonstructured`, `messages-upstream-529-typed` (direct oracles, expected headers `{}`) | 2 calls, synthesized `retry-after` | (i) case name in `ErrorRouteTests`' retries-0 `FrozenSet<string>` (fixture unchanged). One call stays, and so does the oracle; the oracle had no `retry-after` because it was generated as a direct oracle, so the retries-0 run is a policy pin, not a parity claim. The `retry-after` synthesized at retries 0 is pinned by the new route cases (section H), not here |
  | 0006 `messages-upstream-429-structured`, `chat-upstream-429-structured` (`retry-after: 7`) | 7 s wait and a retry | (i) case name in `ErrorRouteTests`' retries-0 set; one call; `retry-after: 7` kept verbatim |
  | 0006 `messages-upstream-500-plain` | none on a generation call (`Capacity` does not replay 500) | listed with disposition "unchanged"; the evidence row cites the policy test that proves it |
  | 0006 `messages-upstream-{429,529}-queue-pending` | delta removed | (ii) regenerated as `*-queue` at r = 0.0004/0.5/0.9995 under retries 1 (`1`/`2`/`4`); old pair in `superseded.json` |
  | `ErrorRouteTests` (`:22,151` and the `upstreamCalls == 1` assertion at `:130`) | the assertion depends on the case | `upstreamCalls` is present only in 0012-generated fixtures, read with `JsonDocument`. An absent key means 1. The 0006 retries-0 pins are a typed `FrozenSet<string>` of case names in `ErrorRouteTests`, as for 0008, so no 0006 fixture byte changes; `queue-pending` branch deleted |
  | `UpstreamFailureTests.UpstreamErrorStatusBodyAndDiagnosticsAreForwarded(429)` (mock `ErrorHeaders` carry `retry-after: 7`) | 2 calls with a **7 s real wait**, no `[Timeout]` | (i) the test sets `upstreamQueueMaxRetries: 0` through `HostFixture.StartAsync` options and gains `[Timeout(10_000)]`; the `(500)` case is unchanged (`Capacity`) |
  | `OperatorRoutesTests.LazyModelLoadPassesTheUpstreamRateLimitStatusAndRetryAfter` (models GET, `EffectFree`, `retry-after: 11`) | **11 s real wait** and a second call | moves to `ObservingFakeTimeProvider`: the test builds the dispatcher with `MaxRetries 0`, asserts one call, 429 and `retry-after: 11`; a new sibling row with the default policy advances the fake clock 11 s and asserts 2 calls |
  | `OperatorRoutesTests.UsageUpstreamErrorUsesTheEnvelopeAndRetryAfter` (`/usage` 500, `retry-after: 7`) | none: `GetGitHubAsync` declares `None` (ghc-proxy's `GitHubClient` is outside the queue) | unchanged; listed |
  | `OperatorRoutesTests.LazyModelLoadFailureMapsToTheStatusTable`, `...TransportFailureUsesTheErrorEnvelope` (models GET: 200 bad body; refused) | the refused case is a connection error and `EffectFree` replays connection-establishment failures, but `HttpRequestException("Connection refused (mock)")` without a `SocketException` is unclassified | unchanged; listed, the classifier row "generic `HttpRequestException` not retried" covers it |
  | `ModelCatalogTests.FailingUpstreamMakesTenSequentialFetchesAndEveryCallerGetsAnError` (500, `EffectFree`) | each fetch retries once: 20 calls, a backoff wait on the real clock | catalog built with `MaxRetries 0` (asserts 10 calls); a default-policy sibling on `FakeTimeProvider` asserts 2 calls per fetch |
  | `ModelCatalogTests.RateLimitStatusAndRetryAfterAreCarriedOver` (429, `retry-after: 7`) | 7 s wait and a retry | `MaxRetries 0` |
  | `ChatParityTests.UpstreamErrorBodyPassesThroughWithDiagnosticHeaders` (429, `retry-after: 7`) | 7 s wait and a retry | the `Harness` builds its dispatcher with `MaxRetries 0` |
  | `CopilotTokenLifecycleTests` 503 exchange rows | none: token exchange is a GitHub-host call (`None`) | unchanged; listed |
  | 0008 `ResponsesParityResponseTests.Upstream429And529MapTypesAndCallOnce` (asserts 1 call, no `retry-after`) | 2 calls, synthesized `retry-after` | (i) the test's host options set retries 0; the name stays; a `*-queue` default-policy row is added to the regenerated route set |
  | 0008 `ResponsesParityResponseTests` create 500/502 rows | none (`Capacity`) | unchanged; listed |
  | 0008 `ResponsesResources` `retrieve-upstream-text` (502) and `retrieve-`/`input-items-`/`input-tokens-upstream-empty-error` (500) (`EffectFree`; oracles generated with `maxRetries: 0`) | now replayed | (i) retries 0 through the test's options, keyed by a typed `FrozenSet<string>` of case names in the test (the 0008 fixture files are manifested, so they are not edited) |
  | 0008 `ResponsesResources` `delete-upstream-empty-error` | none (`None`) | unchanged; listed |
  | 0008 `ResponsesResourcesTests` (`:17,200,204,450` on `6518bd4`: `queue-pending` allowlist entry, its branch, the no-`retry-after` assertion, and `seenDeltaIds.Contains("queue-pending")).IsTrue()`) | the presence assertion fails once the delta is removed | the `queue-pending` allowlist entry, its branch and the presence assertion are deleted; the new `*-queue` cases are asserted through the fixture's `upstreamCalls`; the allowlist reads `DeltaIds.ResponsesResources` |
  | 0008 `CopilotResponsesWireRequestTests` (`:32`, allows `queue-pending`) | the id is no longer a delta | the allowlist reads `DeltaIds.ResponsesWire`, which lacks `queue-pending` |
  | 0008 `ResponsesResources` `input-items-upstream-529-queue-pending`, `input-tokens-upstream-429-queue-pending` | delta removed | (ii) regenerated as `*-queue` under the default policy at the three pinned `r`; old files in `superseded.json` |
  | smoke `upstream-429 passthrough` (mock `errorStatus` + `retry-after: 7`) | a 7 s wait, still passes | the smoke config sets `upstreamQueueMaxRetries: 0` for that check; the new smoke `429 then 200` check covers the default policy |

  No 0006 or 0008 fixture byte changes in this section: every retries-0 pin is a typed `FrozenSet<string>` of case
  names in the consuming test class (`ErrorRouteTests`, `ResponsesResourcesTests`) or an option in the test's own
  setup. The `upstream.json` wording in disposition (i) above therefore applies only to fixtures that 0012 generates.

### H. Oracle fixtures, mock, bench

- **Generators (binding; no hand-written oracles).** Every oracle file is the output of a Bun script that imports and
  runs ghc-proxy `a2ace26` source:
  - `Fixtures/UpstreamAdmission/*.oracle.json`, `Fixtures/UpstreamRecovery/*.oracle.json`,
    `Fixtures/GenerativePipeline/OverloadFallback/*.oracle.json`, `Fixtures/RequestGuard/*.oracle.json` (CodecTests;
    every first-level folder is a slice, so `naming-guard` R7.fixture-mirror passes);
  - the HostTests `Fixtures/UpstreamRecovery/Route/*.{oracle,expected}.json`;
  - the regenerated ErrorDialect and Responses queue cases.

  A script whose output is a literal table, or that imports only `node:*`, is not a generator. Scripts run from the
  OS temp dir. Script text, exact command, Bun version and the ghc-proxy commit go under
  `docs/evidence/0012-upstream-queue-recovery/probes/`.
- **Determinism rule for oracles (binding; resolves the "1 or 2").** Every generator installs a virtual clock and a
  pinned `Math.random` **before its first ghc-proxy import**. The virtual clock replaces `performance.now`,
  `Date.now`, `setTimeout` and `clearTimeout` with a captured timer list that a driver advances (author probe `p11`:
  three runs, byte-identical; per-run stdout md5 `1cc0087c...`, reproduced by the reviewer). Generators use
  `await import(...)` for ghc-proxy modules, because static `import` declarations are hoisted above the pinning code. Each fixture's `meta.json` records `random` and the virtual
  start time. The ghcp test uses the same `r` (`UpstreamRecoveryOptions.Jitter = () => r`) and a `FakeTimeProvider` at
  the same start.
  - Comparison is exact: no masking, no canonicalization, no `exclude` entry for `retry-after`.
  - Every terminal-capacity route case is generated at `r ∈ {0.0004, 0.5, 0.9995}`, Chat and Messages, under **both**
    `upstreamQueueMaxRetries: 0` (pins `0`/`1`/`2`) and the default `1` (pins `1`/`2`/`4`). Each fixture's
    `meta.json` records `maxRetries`.
  - Queue-level oracles use ghc-proxy's own deps injection (`new UpstreamRequestQueue(options, {now, wallNow, random,
    setTimeout, clearTimeout, logger})`, as in `p1` and in its `tests/helpers/upstream-transport.ts`).
- **Schedule DSL (deterministic concurrency proof).** `Fixtures/UpstreamAdmission/<case>.schedule.json` is an ordered
  list of operations:
  - `dispatch{id, model?, retryClass, outcomes:[{status, retryAfter?, date?}|{error:"refused"|"dns"|"reset"|"timeout"|"hang"}], fallbackAttempt?}`;
  - `release{id}`, `abort{id}`, `advance{ms}`, `snapshot`.

  The generator runs it against ghc-proxy's queue and writes the event log: `fetch{id, attempt, t}`,
  `settle{id, status|error, retryAfter, body, t}`, `snapshot{...}`, plus the logger warnings. The ghcp side:
  - `UpstreamAdmissionScheduleTests` drives `UpstreamDispatcher` + `UpstreamAdmissionQueue` with a scripted
    `HttpMessageHandler` on a single-threaded `DeterministicTaskScheduler` (test-owned `TaskScheduler` plus
    `SynchronizationContext`). After each DSL step, the test pumps until the work queue is empty (quiescence) and then
    compares the **complete** event log of that step. A missing or an extra event fails. Every
    `IUpstreamAdmissionObserver` callback, every scripted-handler call and every `FakeTimeProvider` timer callback
    asserts `Environment.CurrentManagedThreadId == pumpThreadId`. A callback on another thread fails the test. The
    slices `UpstreamAdmission`, `UpstreamRecovery` and `UpstreamDispatch` add no `ConfigureAwait(false)` (proved by
    this assertion, not by text search).
  - Order key: `grant` events in grant-sequence order (this is the FIFO proof). All other events are compared per
    `(id, attempt)` and sorted by `(t, id, attempt)`. The generator writes the same normalized order.
  - The generator replaces `crypto.randomUUID` with a counter before import. Oracles record `x-request-id` as an
    equality class (`rid#1`, `rid#2`), never as a value.
  - The `timeout` and `hang` outcomes are materialized as `TaskCanceledException(TimeoutException)` and as a
    never-completing handler that observes the token.
  - At least 30 hand-designed schedules. They cover every Admission and Recovery bullet above, including FIFO with
    cooled skips, depth incl. the free-slot exception, every cooldown scope, abort while queued, abort while active,
    budget expiry while waiting, server delay past the budget, retries 0/1/2, the connection classes, and 401 inside a
    chain.
  - **200 random schedules**, whose operations are drawn by the Bun generator from a seeded PRNG and recorded as data
    (the seed is in the meta, so ghcp replays them and does not regenerate them). Each has 4-12 requests over 1-3
    models with concurrency 1-3.
- **Real-thread invariant test** (`AdmissionStressTests`, no oracle, invariants only). 64 parallel dispatches with
  concurrency 10 against a mock that completes after a per-request gate. The gates are released in a seeded random
  order, 50 iterations. Asserts:
  - the observer's active count never exceeds 10;
  - every request is granted exactly once;
  - same-model waiters are granted in enqueue order;
  - pending returns to 0;
  - no lease leaks (`Snapshot()` at the end).
- **Provenance (structured; no text scanning).**
  - Each generator writes `probes/<script>.manifest.json`, a JSON array of `{ "path", "sha256" }`, next to its raw
    stdout (`<script>.out.txt`, kept for humans). The tests read only the JSON.
  - `probes/superseded.json`: `[{ "path", "sha256", "supersededBy": "0012", "manifest" }]` for every deleted
    0006/0008 fixture file (each case's `request`, `upstream`, `oracle` and `expected` files: 4 per case, so 8 for
    0006's two `queue-pending` cases and 8 for 0008's two). `manifest` names the JSON manifest that lists it
    (`probes/legacy-0008.manifest.json`, see (a) below), or is `null` for an unmanifested 0006 file. The superseding generator computes each `sha256` from the file's bytes
    before it deletes the file, in the same Bun process; nothing is parsed from text.
  - `probes/provenance-ast.ts` loads `typescript` from `Q:/repos/ghc-proxy/node_modules/typescript` (5.9.3,
    present) and parses each `probes/generate-*.ts` with `ts.createSourceFile`. It writes `probes/provenance.json`.
    Each entry has the generator path, its sha256, every `ImportDeclaration` **and** `ImportCall` specifier with its
    kind, the bound names (including object-destructuring of `await import(...)`), and the callee identifiers of every
    `CallExpression`/`NewExpression`. It also records the source position of each pinning assignment
    (`BinaryExpression` with `=` on `Math.random`, `performance.now`, `Date.now`, `globalThis.setTimeout`,
    `globalThis.clearTimeout`, `crypto.randomUUID`) and the position of the first `ghc-proxy/src/` `ImportCall`.
    `provenance-ast.ts` also parses 0008's frozen generators (read-only) so that their entries exist in the same
    format; it never writes into a frozen directory.
  - `OracleProvenanceTests` lives in `Ghcp.CodecTests` only (one type name repo-wide, `naming-guard` R2). It reads
    both projects' fixture trees from the repo root, as 0008's test already does. 0008's
    `ResponsesOracleProvenanceTests` is deleted and its roots and thresholds move into it. It asserts:
    - (a) The test covers an **explicit** list of roots and globs, held as a typed array in the test:
      - 0008's four roots;
      - `tests/Ghcp.CodecTests/Fixtures/{UpstreamAdmission,UpstreamRecovery,RequestGuard}`;
      - `tests/Ghcp.CodecTests/Fixtures/GenerativePipeline/OverloadFallback`;
      - `tests/Ghcp.HostTests/Fixtures/UpstreamRecovery`;
      - the new `tests/Ghcp.HostTests/Fixtures/ErrorDialect/*-queue.*` and `.../ResponsesResources/*-queue.*` files.

      Each file in scope is named in exactly one `*.manifest.json`, with a matching sha256. Trees without per-file
      manifests (0005/0006 frozen) are out of scope by construction. They are listed in the test as
      `LegacyUnmanifestedRoots`, with the reason. 0008's frozen manifests are `wrote <path> sha256=<hex>` text; the
      0012 evidence step converts them once into `probes/legacy-0008.manifest.json` by re-running 0008's generators
      unchanged into a scratch copy and recording their own JSON-equivalent output (each generator's
      `fs.writeFileSync` target and bytes, captured by a Bun wrapper that hooks `fs.writeFileSync` before the
      generator's import), so no text line is parsed. The re-run writes into the scratch copy only, so it never
      recreates in the tree the `queue-pending` files that 0012 deletes. The test asserts that every path in that
      JSON is either (i) a committed file under one of 0008's four roots whose sha256 matches, or (ii) listed in
      `superseded.json` with the same sha256. Paths outside 0008's four roots (for example
      `bench/scenarios/scenarios.json`) are recorded but not asserted, because later goals may own them.
    - (b) Generator provenance, read from `provenance.json` with `JsonDocument`:
      - the recorded sha256 equals each generator's current bytes;
      - at least one `ghc-proxy/src/` specifier exists;
      - a bound name from it is a callee;
      - for 0012 generators, every pinning position precedes the first ghc-proxy import position and no static
        `ImportDeclaration` targets `ghc-proxy/src/`. (0008's generators use static imports and are checked only for
        the first three properties.)
    - (c) every 0012 route or queue fixture `meta.json` has numeric `random`, numeric `maxRetries` and
      `virtualClock: true`.
    - (d) every `superseded.json` entry's file is absent from the tree, and its `sha256` equals the entry in the named
      manifest JSON (for `manifest: null`, only the absence is checked; the sha256 is the record).
- **Re-run proof.** On the final committed head, every 0012 generator is re-run into a scratch copy, which writes
  fresh `*.manifest.json` files there. `OracleProvenanceTests` gains no access to the scratch copy; instead the
  evidence step (an F# `.harness` command or a Bun script, never `diff`) reads both manifest sets with a JSON parser
  and compares them as `(path, sha256)` sets. The command, the generator count, the file count and the result
  (`equal: true`) are committed as `probes/regenerate.json`.
- **Fixture catalogs** use non-GPT-5 ids (`gpt-4.1`, `gpt-4.1-mini`, `claude-opus-5.5`, `claude-sonnet-4.5`, synthetic
  capability variants as in `p6`).
- **Mock.** `MockControlState` gains a per-path FIFO script of steps (`status`, `headers`, `body`, `gate`, `refuse`),
  set through the existing control endpoint. A refused connection is simulated in HostTests by a `DelegatingHandler`
  that throws `HttpRequestException(SocketException(ConnectionRefused))`; `RefusedChatHandler` is generalized. Captures
  record `x-request-id` and the body sha256 per call. The pinned catalog bytes are updated in the same PR if models are
  added.
- **Bench.** Publish separately from `main` (before) and the final head (after). In each checkout, with its own
  absolute scratch `GHCP_HOME`, run these two S1 commands serially against the binaries from that checkout:
  ```sh
  dotnet fsi build.fsx -- publish
  dotnet fsi build.fsx -- bench macro --scenario S1 --target ghcp,direct --concurrency 1 --requests 10000 --warmup 1000 --repetitions 5 --no-publish
  dotnet fsi build.fsx -- bench macro --scenario S1 --target ghcp,direct --concurrency 32 --requests 10000 --warmup 1000 --repetitions 5 --no-publish
  ```
  Pin the upstream limit to 32 at both client concurrencies where supported (performance.md rule 5): the server
  `start` option is `--upstream-queue-concurrency 32`, but `bench macro` does not forward it. Put
  `{"upstreamQueueConcurrency":32}` in the after run's `$GHCP_HOME/config.json` instead. Use an empty `GHCP_HOME`
  before the queue exists and record that the setting is not applicable. Use the same environment otherwise;
  set `GHCP_EDITOR_VERSION_URL=off` for both to keep the run on loopback.
  After each successful macro run, copy the JSON at its printed `result:` path before running the next workload;
  the generated name does not include concurrency. Save the four files in
  `docs/evidence/0012-upstream-queue-recovery/bench/` as `s1-before-c1.json`, `s1-after-c1.json`,
  `s1-before-c32.json`, and `s1-after-c32.json` respectively. `bench macro` has no output-file flag.
  From the final checkout, run both independent comparisons and save their output and exit codes; both must exit 0:
  ```sh
  dotnet fsi build.fsx -- bench compare docs/evidence/0012-upstream-queue-recovery/bench/s1-before-c1.json docs/evidence/0012-upstream-queue-recovery/bench/s1-after-c1.json
  dotnet fsi build.fsx -- bench compare docs/evidence/0012-upstream-queue-recovery/bench/s1-before-c32.json docs/evidence/0012-upstream-queue-recovery/bench/s1-after-c32.json
  ```

## Activation

- No live Copilot call. Claims about Copilot capacity behavior are not made; ghc-proxy's design note is the cited
  source for the policy.
- Re-read the reference at `a2ace26`. Re-run `p1`-`p16` and `p16cancel` (real Esc/Ctrl+C/y/n/Enter bytes piped to
  the real `awaitApproval()`), whose inputs are listed in "Oracle findings", with outputs
  under `probes/`, before writing the matching code. Where a probe disagrees with this contract, the probe wins and the
  bullet is updated in the same PR. The reviewer re-probes `rq`, `rq2`, `rq3`, `p2-timed` and `p16cancel` are
  re-run too.
- Kestrel's keep-alive timer is not `TimeProvider`-driven. `--idle-timeout` is therefore proven at the options level
  (`KestrelServerOptions` read back from the built host), not by waiting.

## Stacking

- On top of 0008 (Q1). 0007 runs in parallel; both edit the runner, `PatchOutcome`, the mock and the delta table.
  - If **0007 merges first**, the fallback re-encode uses `RequestBufferLease`. The row "lease valid at fallback
    encode" asserts `lease.IsValid` (debug assertion), and the lease is disposed exactly once after the hop.
  - If **0012 merges first**, the same row asserts the handler-owned contract instead: a test handler poisons its
    buffer only after `ExecuteAsync` returns, and the fallback body still equals the oracle. 0007 then converts the
    row to the lease when it rebases.
  Either way, the pristine-bytes proof row exists.
- After each rebase `evidence-guard` is re-run. Rows reported as `MUT.commit-unknown` or `MUT.old-text` are re-recorded
  on the rebased, committed head (commit first, then record). Logs are never edited.
- Later goals:
  - 0011 removes `overload-fallback-cross-wire-pending` and reuses section D unchanged above wire selection;
  - 0013 partitions `UpstreamAdmissionQueue` and `RequestRateLimiter` per `RouteTarget`;
  - 0014 declares retry classes for embeddings (`EffectFree`), decisions and systemone (`Capacity`) and images (none);
  - 0016 projects `Snapshot()`, the effects and `OverloadFallback`.

## Done when

1. **Observable pass conditions.**
   - `dotnet fsi build.fsx gate --json` exits 0 with every group `pass`; `guards` report 0 findings; no file over 800
     lines and no new `.harness/loc-ratchet.txt` row.
   - PR CI green on the final pushed head for win-x64, linux-x64, osx-arm64 (`test`, `test --aot`, `smoke`), plus
     `guards` and `egress-deny`.
   - `test --aot`: JIT and AOT CodecTests counts are equal on every tier-1 RID. The queue, policy, `Retry-After`,
     classifier, eligibility, disclosure producer and rate limiter are CodecTests.
   - Filtered counts. Each command exits 0 with at least this many passed:
     - `"/*/*/UpstreamAdmissionSchedule*/*"` (CodecTests) >= **230** (>= 30 designed + 200 random schedules);
     - `"/*/*/UpstreamAdmissionQueue*/*"` >= **15** (unit rows of section A);
     - `"/*/*/AdmissionStress*/*"` >= **3**;
     - `"/*/*/RetryAfterValue*/*"` >= **26**;
     - `"/*/*/UpstreamRecoveryPolicy*/*"` >= **25** (status classes x retry classes, backoff table, connection classes);
     - `"/*/*/UpstreamRecoveryRoute*/*"` (HostTests) >= **30**;
     - `"/*/*/OverloadFallbackEligibility*/*"` (CodecTests) >= **40**;
     - `"/*/*/OverloadFallbackRoute*/*"` (HostTests) >= **18**;
     - `"/*/*/OverloadFallbackDisclosure*/*"` >= **8**;
     - `"/*/*/UpstreamTimeout*/*"` (HostTests) >= **10**;
     - `"/*/*/ClientAbortPropagation*/*"` (HostTests) >= **6**;
     - `"/*/*/QueueConfig*/*"` >= **25** (keys, flags, precedence, sanitize, idle mapping);
     - `"/*/*/OracleProvenance*/*"` (CodecTests only) >= **4**;
     - `"/*/*/DeltaRegistry*/*"` (CodecTests) >= **2**;
     - `"/*/*/*TestTimeoutPolicy*/*"` >= **1** per test project;
     - Part B: `"/*/*/RequestRateLimiter*/*"` (CodecTests) >= **12**; `"/*/*/ManualApproval*/*"` >= **10**;
       `"/*/*/RequestGuardRoute*/*"` (HostTests) >= **10**.
     The evidence records the counts per project and RID.
   - **Counts.** Every filtered-count command adds `--report-trx --report-trx-filename <class>.trx`. The count is
     `ResultSummary/Counters/@passed`, read with `XDocument` by `.harness` (or by the evidence step) and recorded per
     project and RID. Console text is never parsed. JIT/AOT equality is compared on the same TRX counters.
   - **TRX under `test --aot` (author probe 2026-12-19, win-x64, SDK 11.0.101, `a2763737`).** The NativeAOT CodecTests
     executable, published as `AotTests.fs` publishes it (`-c Release -r win-x64 --self-contained -warnaserror
     -p:PublishAot=true`, `NuGetAudit=false` set in the host's own environment only), run with `--treenode-filter
     "/*/*/ErrorDialectTests/*" --report-trx --report-trx-filename ErrorDialectTests.trx --results-directory <dir>`,
     exited 0 and wrote `<dir>/ErrorDialectTests.trx`; `ResultSummary/Counters` read as XML gave `total=29
     executed=29 passed=29 failed=0`, `outcome=Completed`. The implementer re-runs this on the PR head for the full
     suite and commits the TRX path and counters in the evidence; if any tier-1 RID emits no TRX, stop and report and
     do not fall back to console text. Harness change (in this PR, `harness-compile` and `self-test` green):
     - `AotTests.run` passes `--report-trx --report-trx-filename jit.trx --results-directory <artifacts>/aot-tests/
       <rid>/trx` to the JIT `dotnet test` (after `--`) and `--report-trx --report-trx-filename aot.trx
       --results-directory` the same directory to the AOT executable;
     - a new `.harness/TrxCounters.fs` reads `TestRun/ResultSummary/Counters/@total|@passed|@failed` with
       `XDocument` (namespace `http://microsoft.com/schemas/VisualStudio/TeamTest/2010`), returning
       `Result<Counters, string>`; a missing file, a missing element or a non-integer attribute is an `Error`;
     - `AotTests.run` compares JIT and AOT on `TrxCounters`, and its failed-test list is the TRX
       `UnitTestResult[@outcome='Failed']/@testName` list. 0012 migrates only `AotTests` and the evidence counts to
       TRX: `AotTests` stops calling `DotNet.testTotals` and `DotNet.failedTestNames`, but `DotNet.summaryTotals`,
       `DotNet.failedTestNames` (and `testTotals` if still referenced) stay, because `Gate.fs` (`:213,244`),
       `TestEgress.fs` (`:346,473,578,607`) and their `SelfTest.fs` cases still use them; those call sites belong to
       0002d. A `self-test` case plants a TRX with a failed result and one with a missing `Counters`;
     - the filtered-count step of the evidence uses the same `TrxCounters` reader.
   - `smoke` on every tier-1 RID: existing checks stay green. New checks:
     - mock scripted `429` (no header) then `200` on `/v1/chat/completions`: the client gets 200 and the mock saw 2 calls
       with identical body sha256;
     - `overloadFallbacks` `{"claude-opus-5.5":"claude-sonnet-4.5"}` with two scripted 529s then 200: the client body
       `model` is `claude-sonnet-4.5`;
     - Part B: `--rate-limit 30`: the second request gets 429 `Rate limit exceeded`.

     Smoke parses the 429 body with `JsonDocument` and compares `error.message` and `error.type` by equality. Every
     warning assertion in this goal (rate limit, sanitize, `--rate-limit`/`--idle-timeout` fallback, manual-approval
     EOF, retry log) reads `CapturingLoggerProvider` records by `EventId.Name` (the `[LoggerMessage]` method name) and
     by the structured state value (`{Seconds}` etc.). The formatted message is compared with **ordinal equality**
     against the oracle's string. There is no `Contains`, `StartsWith` or regex. Prompts are compared as the
     scripted `IApprovalConsole`'s recorded `Prompt(string)` list, by equality.
   - **Analyzer gates (no text search).**
     - Add `Microsoft.CodeAnalysis.BannedApiAnalyzers` (first-party, MIT, nuget.org; `PrivateAssets="all"`, version
       pinned in `Directory.Packages.props`, lock files regenerated, one row in `docs/design/aot-and-dependencies.md`
       "Packages"). It is a compile-time analyzer run by the SDK's own compiler; it ships nothing and needs no hosting.
       No NuGet Roslyn is added. If any 0012 check ever needs Roslyn or FCS outside the build, it uses the 0007 J.10
       child-`dotnet fsi` hosting of the SDK's own copies (Roslyn 5.12, FCS 43.14), never a package.
     - `src/Ghcp/BannedSymbols.txt` applies to the whole product. A reviewer text search of `a276373` (re-checked by
       the author on `a2763737`) found no hit, so no existing code is grandfathered. It bans:
       `M:System.Threading.Thread.Sleep(System.Int32)`, `M:System.Threading.Thread.Sleep(System.TimeSpan)`,
       `M:System.Threading.Tasks.Task.Delay(System.Int32)`, `M:System.Threading.Tasks.Task.Delay(System.TimeSpan)`,
       `M:System.Threading.Tasks.Task.Delay(System.Int32,System.Threading.CancellationToken)`,
       `M:System.Threading.Tasks.Task.Delay(System.TimeSpan,System.Threading.CancellationToken)`,
       `P:System.DateTime.Now`, `P:System.DateTime.UtcNow`, `P:System.DateTimeOffset.Now`,
       `P:System.DateTimeOffset.UtcNow`, `T:System.Diagnostics.Stopwatch`, `P:System.Environment.TickCount`,
       `P:System.Environment.TickCount64`, `M:System.Threading.CancellationTokenSource.#ctor(System.TimeSpan)`,
       `M:System.Threading.CancellationTokenSource.#ctor(System.Int32)`,
       `M:System.Threading.Tasks.Task.WaitAsync(System.TimeSpan)`,
       `M:System.Threading.Tasks.Task.WaitAsync(System.TimeSpan,System.Threading.CancellationToken)`,
       ``M:System.Threading.Tasks.Task`1.WaitAsync(System.TimeSpan)``,
       ``M:System.Threading.Tasks.Task`1.WaitAsync(System.TimeSpan,System.Threading.CancellationToken)``,
       `M:System.Threading.PeriodicTimer.#ctor(System.TimeSpan)`, `T:System.Threading.Timer`,
       `T:System.Timers.Timer`, `T:System.Threading.SpinWait`. `HttpClient.Timeout` is not banned: the
       default is 100 s, so the three `Timeout.InfiniteTimeSpan` assignments in `CopilotHttpClientSetup.cs:27,46,64`
       stay. A CodecTests row reads each named client's `Timeout` from the built `IHttpClientFactory` and asserts
       `InfiniteTimeSpan`. That row covers the "`HttpClient.Timeout` used" mutation.
     - `tests/BannedSymbols.Tests.txt` applies to `Ghcp.CodecTests` and `Ghcp.HostTests`. It bans the `Thread.Sleep`,
       `Task.Delay` (no `TimeProvider`), `SpinWait`, `CancellationTokenSource(TimeSpan|Int32)`,
       `CancellationTokenSource.CancelAfter(*)` and `WaitAsync(TimeSpan[,CancellationToken])` symbols above. Every
       existing call site is fixed in this PR. The author's survey of `a2763737` finds 25 (the reviewer named three).
       The binding list is the analyzer's own: the first build with the ban reports every site as RS0030, and the
       build stays red until each is fixed:
       - `EditorVersionResolverTests.cs:174` and `GhcpCliTests.cs:62` pass `TimeProvider.System` or the fake explicitly
         (`Task.Delay(TimeSpan, TimeProvider, CancellationToken)`);
       - `BannerDrainTests.cs:376` uses `new CancellationTokenSource(TimeSpan, TimeProvider)`;
       - the 22 `WaitAsync(TimeSpan[, ct])` bounds in `ModelCatalogTests`, `ExternalProcessLauncherTests`,
         `BannerDrainTests`, `ChatForwardingTests`, `EnvProxyTests`, `GhcpCliTests`, `MessagesParityTests` and
         `MessagesTerminalProofTests` become `WaitAsync(TimeSpan, TimeProvider.System, ct)`. These are real-process
         or real-socket safety bounds, not backoff waits; the explicit `TimeProvider.System` makes that visible.
       `tests/Ghcp.TestEgress.Canary` is not in scope (its 500 ms SYN bound is the AGENTS.md carve-out).
     - RS0030 is an error (`.editorconfig` `dotnet_diagnostic.RS0030.severity = error`). Build warnings 0.
   - **Structured replacements for the former greps.**
     - `max_tokens`: `OverloadFallbackRouteTests` parses every captured upstream Chat body with `JsonDocument`. It
       asserts `TryGetProperty("max_tokens")` is false and `max_completion_tokens` equals the oracle.
     - `OperatingSystem`/`RuntimeInformation`: covered by `platform-guard` reporting 0 findings in `gate --json`.
       No extra command.
     - `queue-pending`: `DeltaRegistryTests` (CodecTests) does two things. (1) It reads every `*.expected.json` and
       `*meta.json` under `tests/*/Fixtures` with `JsonDocument` and asserts that no `deltas[].id` equals
       `queue-pending`. (2) It reads the `AllowedDeltaIds` sets through a single shared, typed registry
       (`Ghcp.CodecTests.DeltaIds`). `DeltaIds` exposes one named `FrozenSet<string>` per existing class allowlist
       (`ChatWire`, `ChatFrames`, `ChatValidator`, `MessagesWire`, `ResponsesWire`, `ErrorRoute`, `ResponsesResources`)
       with today's members minus `queue-pending` plus the 0012 ids each class needs. Each class reads only its own
       set, so no allowlist is widened. The consumers are `CopilotChatWireRequestTests`,
       `CopilotChatFrameProjectionTests`, `OpenAiChatRequestValidatorTests`, `CopilotMessagesWireRequestTests`,
       `CopilotResponsesWireRequestTests`, and in HostTests (via a linked `DeltaIds.cs` compile item, so the type is
       declared once) `ErrorRouteTests` and `ResponsesResourcesTests`. `DeltaRegistryTests` asserts no set contains
       `queue-pending`, and that every id in every set is a delta id of parity-matrix.md's delta table read by the same
       Markdown table reader `evidence-guard` uses (or, until 0002d, by a `DeltaIds.All` set that the parity-matrix edit
       mirrors and the reviewer checks).
     - 0012 adds no new text-scanning guard, and relies on the existing guards (`platform-guard`, `slice-deps-guard`,
       `naming-guard`, `evidence-guard`, which use `Regex` today) only until 0002d replaces them.
   - Zero IL2xxx/IL3xxx warnings. One new package (`Microsoft.CodeAnalysis.BannedApiAnalyzers`, analyzer only, with
     its row); `FakeTimeProvider` is already test-only.
   - **Timeouts.** `CodecTestTimeoutPolicyTests` and `HostTestTimeoutPolicyTests` (one per test project, distinct names
     for `naming-guard` R2) enumerate, through reflection over the test assembly, every method with
     `TUnit.Core.TestAttribute` in the classes this goal adds or changes (a `typeof(...)` list in the test). Each
     method or its class has a `TimeoutAttribute` of at most 10 000 ms. No unbounded or implicit waits (RS0030). The only real-clock waits are
     calls that pass `TimeProvider.System` explicitly: the 25 existing safety bounds, plus the `GhcpCliTests` 3 s
     child-process hold, which has no injectable clock. Every test class this goal adds builds its host or
     dispatcher with a `FakeTimeProvider`. `HostFixture.StartAsync` throws if a class in the `TestTimeoutPolicy`
     `typeof(...)` list passes no `timeProvider`. The egress detector
     reports 0 violations.
   - **Test quality (binding).** Each proof test drives product code and fails under its mutation. Every branch the
     implementation adds gets a row. Fixtures hold only what an assertion reads.

   | Area | Proof tests (inputs) | Mutation each must catch |
   |---|---|---|
   | Admission (schedules + units) | FIFO 10+3; depth 2 -> 503 body, no `retry-after`, both dialects (route); free-slot exception; cooled waiter skipped (`Y-held,Y1,X1`); 429 account at `t+2999`/`t+3000`; 529 no model -> no shared state; abort while queued (waiter removed, next granted); abort while active (slot freed); release idempotent; cooldown installed before release with retries 0; 200 random schedules | LIFO grant; cooled waiter granted; depth not counting cooled waiters; 503 when slot free; account cooldown treated as model; deadline off by one (`>` vs `>=`); waiter leak on abort; double release decrements twice |
   | Recovery policy | capacity vs effect-free status sets (408/429/500/502/503/504/529 each, both classes, DELETE none); retries 0/1/2 incl. `529x3`; `Retry-After` grammar table (`p1 A9` + `Date` header reference + past date); backoff `r` table; server delay >= remaining -> commit with source header; jitter clamp; connection classes (refused, dns, try-again, reset, timeout, TLS, generic, AggregateException depth) | 500 retried on generation; `maxDelay` clamping `retry-after`; `round` instead of `ceil`; HTTP-date measured against now despite `Date`; reset retried; timeout retried; connection retry not sharing the counter |
   | Replay identity | retry bodies byte-identical (mock sha), same `x-request-id`, same bearer; 401 -> refresh -> replay re-enters admission, new id, does not consume the retry (401, 429, 200 with retries 1 -> 200) | re-encode on retry; new id per retry; 401 counted as a retry; slot held across the refresh |
   | Retry-After synthesis (route) | terminal 429/529 without header at `r` 0.0004/0.5/0.9995 -> `0/1/2` under retries 0 and `1/2/4` under the default retries 1, plus r = 0.5001 -> `1` (boundary 0.5005), Chat and Messages; valid upstream `7`/`2.5`/HTTP-date kept; invalid `soon`/`-1` replaced; local cooled-beyond-budget `29` at `t+1.234 s`; queue-full none | header dropped; synthesized when upstream valid; floor rounding; remaining cooldown not rounded up |
   | Budget | cooldown > budget -> immediate local 529/429 (no upstream call); retry fetch past budget -> local error with backoff `retry-after`; refused then past budget -> original connection error (500); fallback fetch past budget -> 504 "recovery budget was exhausted" | budget not started at the first retryable outcome; budget reset by the fallback; 504 instead of the local 529 |
   | Fallback (route + eligibility) | Chat `src,src,tgt` 200 with disclosed model (non-stream + stream); Messages same incl. `max_tokens` re-clamped and a new `x-request-id`; Responses same; target 529 -> target body, no retry; 429 -> no fallback; not configured / same / unknown target / dash key / dash target; each eligibility cell of `p6`/`p14`; Messages cross-wire target -> source error (delta); cooled source + valid fallback -> no source call; cooled target -> source error; shared upstream deadline -> 504 during the fallback; sanitize table (trim, blank, same, reciprocal, 3-cycle kept, warning text) | fallback on 429; second hop; retry allowance on the fallback; encoded from patched bytes instead of pristine; key looked up before dash normalization; disclosure rewrites a frame without `"model"`; reciprocal pair kept; eligibility ignores `parallel_tool_calls`; source error replaced by the target pre-fetch error |
   | Pristine bytes | stacking row above (lease valid, or handler-poison test) | fallback reads a disposed buffer |
   | Timeouts | `--upstream-timeout 3`: before headers 504 (Chat, Messages, Responses dialects), while queued 504 with 0 upstream calls, mid-stream ends after the sent frames without an error event (Chat, Messages), 0 disables; `--idle-timeout` 2 / 0 / absent / `abc` / 256 -> Kestrel option or exit 2 | `HttpClient.Timeout` used; deadline restarted per attempt; error event synthesized mid-stream; 0 treated as immediate |
   | Client abort | abort before headers (mock sees cancellation, slot freed, no error log, no body written), abort while queued (waiter removed), abort during backoff wait, abort mid-stream (slot freed), abort during the fallback | slot leak; error logged at Warning or above; fallback dispatched after abort |
   | Config/CLI | six keys absent/valid/invalid per bound; each flag valid/invalid (`parseIntArg` table `p5 U2`) with warning text; CLI > file > default; `Snapshot().concurrency` reflects it | flag ignored; bound off by one; file wins over CLI |
   | Rate limit (B) | no-wait 429 body (both dialects), warning `ceil`, `+9999`/`+10000`, interval 0, wait mode `10000,20000` with `FakeTimeProvider`, `-w` without `-r`, models GET guarded, `/health` not guarded, malformed JSON not counted, schema-invalid counted | slot not claimed before await; wall clock used; malformed counted; `/health` guarded |
   | Manual approval (B) | `y` alone -> approve; Enter -> approve; `n` alone -> 403 `forbidden` (both dialects); one row per toggle key: `Left`, `Right`, `Up`, `Down`, `h`, `j`, `k`, `l`, `H`, `J`, `K`, `L`, each + Enter -> 403; `Right`,`Left`+Enter -> approve; `x`+Enter and Tab+Enter -> approve; Ctrl+C and Esc -> 403 (parity; scripted `Cancel` and `Key(C, Control)`), `TreatControlCAsInput` restored after the prompt, EOF -> 403 + one warning (`EventId.Name` + ordinal text), two concurrent requests prompt in FIFO order, aborted request's prompt skipped, rate-limited request not prompted, malformed JSON not prompted | cancel approves; arrow keys ignored (Enter after a toggle approves); `hjkl` not mapped as toggles; uppercase `HJKL` ignored (toggle matched case-sensitively); concurrent prompts; prompt before the rate limit |
   | Provenance | each explicit root vs the JSON manifests; `superseded.json`; `provenance.json` imports, callees and pinning positions; meta `random`/`maxRetries`/`virtualClock` | an oracle byte hand-edited; a generator without a ghc-proxy import; meta without `random`; a pinning assignment moved after the first ghc-proxy `ImportCall` |

2. **Judging artifact.** The following, together:
   - `gate --json`;
   - the PR CI run id on the final head;
   - `docs/evidence/0012-upstream-queue-recovery.md` with `0012-upstream-queue-recovery/` (`mutations/`, `probes/`);
   - the fixture trees, the smoke output, and the four S1 `bench macro` result files with both `bench compare` outputs.
3. **Failure control.**
   - A rule that cannot be tested deterministically is redesigned until it can. Admission and recovery expose
     observers and an injected `TimeProvider`/jitter for exactly this reason. No test samples elapsed time.
   - Oracle disagreement: the oracle wins. Where following it would break a security or AOT rule, stop and propose a
     delta. Q3, Q4 and Q5 are such cases, already decided. (Q2 turned out to be parity, see the change log.)
   - Never leave loopback; no live probe.
   - **Cut line (pre-agreed).** Part A = sections A-E, G, H and the Part A rows. Part B = section F (rate limit + manual
     approval) and its rows. If the run nears its budget after Part A is green, Part B moves whole to
     `goals/0012b-request-guard.md` (Ready, prerequisite 0012). Rows are never thinned.
     - Part A alone leaves `main` compliant. `--rate-limit/-r`, `--wait/-w` and `--manual` are then rejected by the
       CLI with exit 2 and the message `--<flag> is not available until goal 0012b`, under delta
       `request-guard-pending` (none; removed by 0012b). They are never silently accepted.
     - Part A adds no Part B enum member, delta or validator split. They land with 0012b: the `ProxyErrorKind`
       members `RateLimited`/`ApprovalRejected`, the deltas `rate-limit-monotonic`, `manual-approval-eof` and
       `manual-approval-serialized`, the validator syntax/schema phase split (Q6), and parity rows 95-96 (re-pointed
       to 0012b).
     - Part A has no inner cut. If Part A overruns, stop and report.
4. **Out of scope.**
   - Cross-wire fallback (0011).
   - Per-account partitioning and hostname routing (0013).
   - Retry classes for embeddings, images, decisions and systemone (0014).
   - `RequestActivity`, the console recovery summaries, the dashboard queue snapshot and CORS (0016).
   - The M365 target's queue (0019b).
   - Retry-progress SSE events, custom recovery headers and a metrics endpoint (ghc-proxy has none).
   - `bench equivalence`/matrix (0022).
5. **Evidence plan** (`docs/evidence/0012-upstream-queue-recovery.md`, 0002c canonical layout).
   - **Commit first, then record.** Code and tests are committed first. Each mutation is recorded on that clean
     commit (`commit:` = its SHA, true line numbers), one mutation per run, never batched, never on an uncommitted tree.
     The evidence is committed afterwards.
   - Logs go under `docs/evidence/0012-upstream-queue-recovery/mutations/<id>.red.txt` and `<id>.green.txt`, LF,
     UTF-8, <= 64 KiB / 600 lines, complete raw output with no trimming marker, and one complete run summary per
     invocation. Headers: `commit:`, `command:`, then `mutation: <path>:<line>` with `- old`/`+ new` (red) or
     `restored: <path>:<line>` (green).
   - Command: `dotnet test tests/<Project>/<Project>.csproj -c Release -p:RestoreLockedMode=true -- --treenode-filter
     "/*/<Namespace>/<Class>/*" --output detailed --show-test-results all`.
   - Table header: `| Id | Mutation | Test | Red log | Green log | Result |`. Tests are cited fully qualified
     (parameterized cases by their exact display text), and only those failing in that mutation's own red log. Every
     right-hand-column entry of the table above gets its own id: at least **50** ids for Part A (the reviewer's 49
     plus the new provenance pinning-order mutation) and **10** for Part B (the reviewer's 7 plus the two key-model mutations of r3 N1 and the uppercase mutation of r4 C1). `evidence-guard` passes and reports 0
     `MUT.not-run`.
   - Under `probes/`: every generator and probe script (`p1`-`p16` re-runs included), exact command, Bun version,
     ghc-proxy commit, raw output, the `*.manifest.json` files, `provenance-ast.ts`, `provenance.json`,
     `superseded.json`, `legacy-0008.manifest.json` and `regenerate.json`.
   - A table mapping each "Oracle findings" bullet to its component, fixture and test.
   - JIT/AOT counts per RID, filtered counts, smoke output, the S1 `bench compare` output.
   - The merging PR's squash title is `feat: Goal 0012 <title> (#N)`. It makes `Done` the first word of this file's
     `Status:` and of the design.md goal-table cell, and appends `0012-upstream-queue-recovery` to
     `.harness/evidence-frozen.txt`. 0012b, if cut, does the same for its stem.
6. **Mergeable alone.** Yes. Every 0001-0008 smoke case stays green.
   - Behavior changes: 429/529 are retried once by default; `retry-after` is synthesized; new flags; config keys
     applied; upstream timeout enforced; Kestrel keep-alive 120 s.
   - The 0006/0008 tests that pinned one call are rewritten in this PR (section G).
   - Size: Part A about 15 h (queue 3 h, policy + `Retry-After` + classifier 1.5 h, dispatcher loop + exchange + timeout
     3 h, runner fallback + eligibility + disclosure 2.5 h, config/CLI/Kestrel 1 h, generators + schedules + provenance
     2 h, at least 50 mutation ids 2 h). Part B about 4 h. One PR if both fit; the cut line above otherwise.

## Design-doc edits this goal makes (same PR, each with its reason)

- **canonical-ir.md section 3:** `ProxyError` table rows:
  - `LocalCapacity` 429/529/504, with the messages and the `retry-after` rule;
  - `RateLimited` 429;
  - `ApprovalRejected` 403 `forbidden`;
  - `QueueFull` stays 503 with **no** `Retry-After` (the current text "(+ `Retry-After`)" is wrong per `p1 A2`).
- **canonical-ir.md section 5 "Retries vs overload fallback":**
  - add the retry classes, the replay identity rule (same `x-request-id`/bearer; 401 replay new id, not counted), the
    commit boundary, the eligibility-facts source, and same-wire enforcement with `cross-wire-pending`;
  - replace "approved connection failures" with the allowlist.
- **design.md:** the request-flow block shows the admission and recovery layers and the `RequestGuard` position. D4
  cites Q3-Q4. The goal table marks 0012 Ready (0012b if cut).
- **aot-and-dependencies.md:** "Defaults" adds base delay 2 s, max delay 60 s, depth 1000. "HTTP" names
  `UpstreamTimeoutPolicy` and `UpstreamAdmissionQueue`. "Time" names the jitter injection.
- **parity-matrix.md:**
  - rows 46, 51, 92-96 and 128 get their status;
  - status-table rows added: local cooldown 429/529, recovery budget 504, rate limit 429, manual deny 403;
  - `queue-pending` deleted;
  - new deltas: `overload-fallback-cross-wire-pending` (client, removed by 0011), `overload-fallbacks-warning-order`
    (none), `idle-timeout-range` (none), `idle-timeout-silent-connection` (none), `rate-limit-monotonic` (none),
    `manual-approval-eof`, `manual-approval-serialized` (client), and `request-guard-pending` only if cut.
    `idle-timeout-range` also records that an invalid `--idle-timeout` value uses Kestrel's default keep-alive
    (130 s), not Bun's. There is no `manual-approval-cancel` delta: cancel rejects in both (parity, `p16cancel`).
- **slice-map.md and `.harness/slice-dependencies.txt`:**
  - new slices `UpstreamAdmission` (`UpstreamAdmissionQueue`, `AdmissionLease`, `AdmissionRequest`,
    `IUpstreamAdmissionObserver`), `UpstreamRecovery` (policy internals only: `UpstreamRecoveryOptions`,
    `RetryAfterValue`, `ConnectionEstablishmentClassifier`, `UpstreamRecoveryRecord`) and `RequestGuard`
    (`RequestGuardChain`, `RequestRateLimiter`, `ManualApprovalGate`, `IApprovalConsole`); the last replaces the
    `RequestRateLimit/` and `ManualApproval/` placeholders;
  - `UpstreamDispatch` gains the call-site API `UpstreamRetryClass`, `UpstreamAttempt`, `UpstreamExchange` and
    `TerminalCapacityException`, so `Any -> UpstreamDispatch` covers `ModelCatalog`, the Responses resource slice and
    every other caller;
  - Kernel gains `Kernel/InboundGuard/IRequestGuard` (renamed from the r1 `Kernel/RequestGuard/`, so that no two
    namespaces end in `RequestGuard`) and `Kernel/Wire/OverloadFallbackMap`. Kernel depends on no feature slice:
    queue full, local capacity, rate limit and approval rejection are `ProxyErrorException` with a Kernel
    `ProxyErrorKind`, so `ProxyErrorMapping` gains no `Features.*` reference (its existing `UpstreamDispatch`
    reference is not repeated for any new slice);
  - `GenerativePipeline` gains `GenerativePipelineRunner.Fallback.cs`, `OverloadFallbackEligibility`,
    `OverloadFallbackModelDisclosure`;
  - rows `UpstreamDispatch -> UpstreamAdmission`, `UpstreamDispatch -> UpstreamRecovery`,
    `UpstreamAdmission -> UpstreamRecovery` (cooldown scope type) and **`GenerativePipeline -> UpstreamRecovery`**
    (record and terminal-529 claim);
  - no `GenerativePipeline -> GhcpConfiguration` row (the fallback map is the Kernel value above, built by
    `GhcpConfiguration` and injected by `Hosting`); no row for `RequestGuard` (Kernel interface, wired by Hosting).
    `GenerativePipeline -> UpstreamDispatch` and `GenerativePipeline -> *Protocol` already exist.
- **harness-and-ci.md:** smoke checks; mock script control; `OracleProvenanceTests` generalization (JSON manifests,
  `provenance.json`, `superseded.json`); BannedApiAnalyzers RS0030 as the time and sleep gate; TRX counts. Added text:
  "`test --aot` and the filtered-count step read `ResultSummary/Counters` from TRX with `XDocument`.
  `AotTests` no longer uses the console summary parsers; `DotNet.summaryTotals`/`failedTestNames` remain for
  `Gate.fs` and `TestEgress.fs` until 0002d. Before relying on TRX under AOT, the implementer runs the AOT
  CodecTests binary once with `--report-trx` on win-x64 and commits the TRX path and counters in the evidence. If it
  emits no TRX, stop and report; do not fall back to console text."
- **performance.md:** S1 before/after compare recorded for 0012. Rule 6 "queue (0012) in place" is now satisfied.
- **goals/0011:** cross-wire fallback reuses section D; delta `overload-fallback-cross-wire-pending` removed there.
  **goals/0013:** partitions the queue and limiter. **goals/0014:** retry classes per route.

## Change log

- **r2 (2026-12-19, Opus).** Applies review r1 (`g0012-contract-review-r1.md`, REQUEST_CHANGES) with the reviewer's
  replacement text, except where a deviation is noted below.
  - P0-1 (owner rule): the five `git grep` gates are replaced by BannedApiAnalyzers (RS0030 = error, product and test
    ban lists as given), structured replacements (`JsonDocument` for `max_tokens`, `platform-guard` for OS checks,
    `DeltaRegistryTests` for `queue-pending`), TRX counts, reflection-based timeout checks, `EventId.Name` + ordinal
    log assertions, the typed `IApprovalConsole` script, and `JsonDocument` smoke. Deviations: (1) the test ban list's
    existing call sites are 25 on `a2763737`, not 3 (author survey; the 22 extra are `WaitAsync(TimeSpan[, ct])`
    safety bounds), so the contract lists them and makes the analyzer's own first run the binding list; (2) the
    timeout policy test is two classes, `CodecTestTimeoutPolicyTests` and `HostTestTimeoutPolicyTests`, because one
    name in two projects fails `naming-guard` R2 (the same reason as P0-3); (3) the shared `DeltaIds` registry is
    one file linked into HostTests, for the same reason; (4) BannedApiAnalyzers is a build-time analyzer, so no
    hosting is needed; the 0007 J.10 child-`dotnet fsi` SDK Roslyn/FCS hosting is named as the only allowed route if
    a later check needs it; (5) `regenerate.txt` (`git diff --no-index`) becomes `regenerate.json`, a JSON set
    comparison of the two manifest sets, since `diff` is a text tool the owner rule also excludes.
  - P0-1 (b) and P0-2: `provenance.json` from the TypeScript AST (`ImportDeclaration` + `ImportCall`, bound names,
    callees, pinning positions incl. `crypto.randomUUID`); JSON `*.manifest.json` and `superseded.json`; explicit
    roots with `LegacyUnmanifestedRoots` for the frozen 0005/0006 trees, so provenance does not fail on frozen 0006.
    Deviations: (1) 0008's frozen `wrote ...` text manifests are not parsed; they are reproduced as
    `legacy-0008.manifest.json` by re-running 0008's generators unchanged under a `fs.writeFileSync` hook, because
    reading them would be the text scraping P0-1 removes; (2) 0008's static-import generators are checked for the
    first three (b) properties only, since the pin-before-import rule is a 0012 rule; (3) the `superseded.json`
    `sha256` is computed by the superseding generator before deletion, and `manifest` is `null` for unmanifested 0006
    files.
  - P0-3: fixtures move to `Fixtures/GenerativePipeline/OverloadFallback/` and `Fixtures/UpstreamRecovery/Route/`;
    `OracleProvenanceTests` lives in CodecTests only and replaces 0008's `ResponsesOracleProvenanceTests`.
  - P0-4: section G gains the reviewer's disposition rule, the `HostFixture` `TimeProvider`/jitter parameters and a
    per-case table. Deviations: the table adds cases the reviewer did not list (`ModelCatalogTests` 500 and 429,
    `ChatParityTests.UpstreamErrorBodyPassesThroughWithDiagnosticHeaders`, 0008 `input-items-`/`input-tokens-`
    `queue-pending` pairs, and the unchanged GitHub-host and `Capacity` 500/502 rows for completeness);
    `OperatorRoutesTests` moves to `ObservingFakeTimeProvider` with a retries-0 pin plus a default-policy sibling;
    for manifested 0008 fixtures the retries-0 pin goes in the test options, not in `upstream.json`, so no manifested
    byte changes. `GetGitHubAsync` declares `None` (ghc-proxy's `GitHubClient` calls `fetch` outside the queue).
  - P1-5: Q2 is parity. Cancel rejects (403) in ghc-proxy via consola's `handleCancel` -> `undefined`. Delta
    `manual-approval-cancel` is deleted from section F, the parity-matrix list and D4 (now Q3-Q4); `p16cancel` added;
    `TreatControlCAsInput` handling added; the "cancel approves" mutation stays as a parity guard.
  - P1-6: synthesis boundary `r >= 0.5005`; default retries 1 gives `1`/`2`/`4`; route cases generated under both
    retries 0 and 1 with `maxRetries` in `meta.json`.
  - P1-7: `UpstreamRetryClass`/`UpstreamAttempt`/`UpstreamExchange` move to `UpstreamDispatch`; new row
    `GenerativePipeline -> UpstreamRecovery`; `Kernel/Wire/OverloadFallbackMap` instead of a
    `GenerativePipeline -> GhcpConfiguration` row; `QueueFullException` and `LocalCapacityException` are dropped in
    favor of `ProxyErrorException`, so Kernel gains no feature dependency; `Kernel/RequestGuard/` ->
    `Kernel/InboundGuard/`. Deviation: the terminal-529 claim type is named (`TerminalCapacityException` in
    `UpstreamDispatch`, wrapping the source error).
  - P1-8: `DeterministicTaskScheduler` with quiescence and complete per-step logs, the order key, the `randomUUID`
    counter with `rid#n` classes, and the `timeout`/`hang` materialization.
  - P2-9: mutation ids at least 50 (Part A: the reviewer's 49 plus the new provenance pinning-order mutation) and 7
    (Part B), with 0 `MUT.not-run`.
  - P2-10, P2-11: the `p2` anomaly paragraph is replaced by the resolution (the request waits out the full 30 s
    cooldown); p11 md5 is the per-run `1cc0087c...`.
  - P2-12: ASCII `RetryAfterValue` parser with the `Date.parse` edge rows; threshold 18 -> 26.
  - P2-13: invalid `--idle-timeout` uses Kestrel's 130 s, recorded in `idle-timeout-range`.
  - P2-14: Part B members, deltas, validator split and rows 95-96 move with the cut.
- **r3 (2026-12-19, Opus).** Applies review r2 (`g0012-contract-review-r2.md`, REQUEST_CHANGES narrow) with the
  reviewer's replacement text.
  - N1: section F specifies the full consola/clack two-state confirm (cursor on Yes; `y`/`n` immediate; arrows and
    `hjkl` toggle; Enter submits the cursor; other keys ignored); the Manual approval row gets one input per key path
    (each toggle key + Enter -> 403, toggle twice + Enter -> approve, `x`/Tab + Enter -> approve) and the mutations
    "arrow keys ignored" and "`hjkl` not mapped". The `hjkl` mutation is an addition to the reviewer's text, so that
    the vi-key path has its own catching mutation (the Part B id floor rises from 7 to 9).
  - N2: provenance (a) accepts a `legacy-0008` path only as a committed matching file or a `superseded.json` entry
    with the same sha256, and does not assert paths outside 0008's roots; the re-run writes into the scratch copy
    only. `superseded.json` lists all 4 files of each deleted case.
  - N3: author probe (win-x64) shows the NativeAOT CodecTests executable writes TRX with `--report-trx`
    (`total=29 passed=29`); the harness change (`TrxCounters.fs`, `AotTests.run` on TRX, removal of
    `DotNet.testTotals` console parsing, self-test plants) is specified in Done-when 1. Deviation: the reviewer
    proposed the text for harness-and-ci.md only; it is also placed in Done-when because it is a pass condition.
  - N4: section G adds `ResponsesResourcesTests` (`:17,200,204,450`) and `CopilotResponsesWireRequestTests` (`:32`);
    `DeltaIds` has one named set per class allowlist, so no allowlist widens; 0006 fixtures are not edited (retries-0
    pins are typed case-name sets in the consuming test; `upstreamCalls` absent means 1); the `upstream.json` pin
    sentence is deleted.
  - N5: thread-identity assertions on every observer, scripted-handler and fake-timer callback.
  - N6: "No sleeps" replaced by the explicit real-clock wait inventory and the `HostFixture` `timeProvider` check.
  - N7: Space is ignored and Space+Enter is not pinned.
- **r4 (2026-12-19, Opus).** Applies the two conditions of review r3 (`g0012-contract-review-r3.md`, APPROVE).
  - C1: uppercase `H`/`J`/`K`/`L` toggle the cursor (+ Enter -> 403, parity), with one proof row each and a new
    mutation "uppercase `HJKL` ignored"; the Part B mutation floor rises from 9 to 10.
  - C2: 0012 migrates only `AotTests` and the evidence counts to TRX; `DotNet.summaryTotals` and
    `DotNet.failedTestNames` are kept for `Gate.fs` and `TestEgress.fs`, whose migration belongs to 0002d.
