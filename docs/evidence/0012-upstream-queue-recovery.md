# Goal 0012 — first implementation evidence

The [activation runs](0012-upstream-queue-recovery/probes/activation/runs.json) name the exact
commands, checkout, Bun version and exit codes. Their inputs and raw outputs sit beside the run
index. They use stubbed upstream fetches or loopback listeners, never live Copilot. The pinned
reference is `a2ace26`; the local checkout differs under `src/` only in M365 modules that the probes
do not exercise. In the Bun 1.5.0 rerun of p9, the silent connection closed at about four seconds;
the original Bun 1.4.5 observation differs. The implementation asserts Kestrel keep-alive options
rather than trying to match either Bun timer by wall clock.

The generated schedules also cover an effect-free retry whose request outlives its recovery
budget after a transient non-capacity status. The reference retains 408, 500, 502 or 503 with
`upstream_error` and the last status in the message; 504 remains a recovery timeout. This is
distinct from a fallback fetch that runs out of recovery budget, which always reports 504.

The generated `Retry-After` corpus adds the midnight boundary: Bun rejects `24:00:10`, but
normalizes `24:00:00` to midnight on the following day. Two-digit seconds `60`–`99` become `00`.
Zero-delay replay is a due-now timer, so an already-due retry is allowed to publish its cooldown
first; the deterministic schedules check that ordering without advancing wall time.

## Existing upstream-error cases

| Existing case | Status or failure | Disposition |
|---|---|---|
| 0006 `chat-upstream-429-structured`, `messages-upstream-429-structured` | 429 with `Retry-After: 7` | Retries 0 by case name; header remains verbatim. |
| 0006 `messages-upstream-429-nonstructured`, `messages-upstream-529-typed` | 429/529, direct oracle | Retries 0 by case name; original fixture bytes retained. The old direct oracle did not run response-header synthesis. |
| 0006 `messages-upstream-500-plain` | 500 | Unchanged. The generation retry class does not retry a 500. |
| 0006 `messages-upstream-{429,529}-queue-pending` | 429/529 with no header | Replaced by generated `*-queue` cases with the default retry count and three pinned jitter values. |
| 0008 Responses create `Upstream429And529MapTypesAndCallOnce` | 429/529 with no header | Retries 0 for the original count; generated cases also exercise the default count. |
| 0008 Responses create 500/502 cases | 500/502 | Unchanged. They are generation calls. |
| 0008 ResponsesResources `retrieve-upstream-text`, `retrieve-upstream-empty-error`, `input-items-upstream-empty-error`, `input-tokens-upstream-empty-error` | 502 or 500 | Retries 0 by case name; frozen fixture bytes retained. |
| 0008 ResponsesResources `delete-upstream-empty-error` | 500 | Unchanged; DELETE does not retry. |
| 0008 ResponsesResources `input-items-upstream-529-queue-pending`, `input-tokens-upstream-429-queue-pending` | 529/429 with no header | Replaced by generated `*-queue` cases with the default retry count and three pinned jitter values. |
| `UpstreamFailureTests.UpstreamErrorStatusBodyAndDiagnosticsAreForwarded` | 429/500 | Retries 0 for the 429 with `Retry-After: 7`; 500 retains generation defaults. |
| `OperatorRoutesTests.LazyModelLoadPassesTheUpstreamRateLimitStatusAndRetryAfter` | 429 with `Retry-After: 11` | Explicit 0 and 1 retry cases, with the 11-second wait advanced on a fake clock. |
| `OperatorRoutesTests` model catalog failure and transport failure | 200 with invalid JSON shape; unclassified `HttpRequestException` | Unchanged. Neither result is eligible for transport replay. |
| `OperatorRoutesTests.UsageUpstreamErrorUsesTheEnvelopeAndRetryAfter` | 500 with `Retry-After: 7` | Unchanged; GitHub usage is outside admission and recovery. |
| `ModelCatalogTests.FailingUpstreamMakesTenSequentialFetchesAndEveryCallerGetsAnError`, `RateLimitStatusAndRetryAfterAreCarriedOver` | 500/429 | Retries 0 for the original counts; `TransientCatalogFailureIsRetriedByDefault` exercises a second call. |
| `ChatParityTests.UpstreamErrorBodyPassesThroughWithDiagnosticHeaders` | 429 with `Retry-After: 7` | The harness pins retries 0; forwarded diagnostics remain asserted. |
| `CopilotTokenLifecycleTests` GitHub token exchange, `DeviceFlowTests` GitHub web calls | 503, 500/503 | Unchanged; these use the credential clients, outside Copilot admission and recovery. |
| Published smoke `upstream-429 passthrough` | 429 with `Retry-After: 7` | Retries 0 for passthrough. A separate scripted 429 then 200 check asserts byte-identical replay under defaults. |

The [supersession inventory](0012-upstream-queue-recovery/probes/superseded.json) retains the
deleted fixtures' hashes and their legacy manifest links. Mutation evidence and lifecycle changes
are not part of the uncommitted implementation pass.

## Windows verification

`dotnet fsi build.fsx gate --group build`, `--group guards`, and `--group tests` passed with
`CI=false`, `NuGetAudit=false`, `DOTNET_CLI_TELEMETRY_OPTOUT=1`, and
`TESTINGPLATFORM_TELEMETRY_OPTOUT=1` set only in the process environment. The build had zero
warnings. Guards had zero findings and passed 323 self-tests. CodecTests passed 2,757 tests in
both JIT and NativeAOT; HostTests passed 776. All three suites reported zero egress violations.
The dedicated egress canary passed 30 cases, and published NativeAOT smoke passed 40 checks.

An actual Windows pseudo-terminal run against the published NativeAOT proxy also observed
`Accept incoming request? (Y/n)` before each request settled. `y` and Enter returned 200; `n`,
Esc and Ctrl+C returned 403 with `Request rejected` / `forbidden`. Only two requests reached the
loopback mock, `/health` remained 200 after the in-prompt Ctrl+C, and Ctrl+C outside the prompt
shut down the proxy with exit code 0. WinPTY can deliver Ctrl+C as raw ETX without modifier flags;
the codec regression case reproduces that `ConsoleKeyInfo` shape.

The codec suite counts come from `artifacts/aot-tests/win-x64/trx/{jit,aot}.trx`. The filtered
counts below were read from `ResultSummary/Counters/@passed` in `artifacts/goal0012-trx/win-x64/`.
Each run used `--treenode-filter '/*/*/<class>/*' --report-trx --report-trx-filename <run>.trx`.

| Filter class | Codec JIT | Codec NativeAOT | Host JIT |
|---|---:|---:|---:|
| `UpstreamAdmissionScheduleTests` | 245 | 245 | — |
| `UpstreamAdmissionQueueTests` | 28 | 28 | — |
| `AdmissionStressTests` | 3 | 3 | — |
| `RetryAfterValueTests` | 55 | 55 | — |
| `UpstreamRecoveryPolicyTests` | 85 | 85 | — |
| `OverloadFallbackEligibilityTests` | 608 | 608 | — |
| `OverloadFallbackDisclosureTests` | 13 | 13 | — |
| `OracleProvenanceTests` | 5 | 5 | — |
| `DeltaRegistryTests` | 2 | 2 | — |
| `CodecTestTimeoutPolicyTests` | 1 | 1 | — |
| `RequestRateLimiterTests` | 16 | 16 | — |
| `ManualApprovalTests` | 31 | 31 | — |
| `UpstreamRecoveryRouteTests` | — | — | 77 |
| `OverloadFallbackRouteTests` | — | — | 39 |
| `UpstreamTimeoutTests` | — | — | 12 |
| `ClientAbortPropagationTests` | — | — | 8 |
| `QueueConfigTests` | — | — | 57 |
| `HostTestTimeoutPolicyTests` | — | — | 1 |
| `RequestGuardRouteTests` | — | — | 27 |
