# Goal 0005b evidence - Deprecated-field guard and chat wire micro benchmark

Branch `feat/0005b-deprecated-field-guard-bench-micro`, base and `origin/main`
`a7a9701b53b060216f95a1e8c55d05a1fa04dd0c` (Goal 0005, PR #15). Code, guard, tests and design docs:
`730fea4b10ed211a196c14c2fed0c53ff3a3c136`. The pass fixture gained the wire-declaring oracle file in
`9fac670a103b725aa61c3117e5d09b15bfefdd4d`, so `guard-scans-oracle` is recorded on that commit and
every other row on `730fea4b`. Host: Windows 11 (win-x64), .NET SDK 11.0.101, benchmark rows on the
pinned .NET 10.0.16 runtime with BenchmarkDotNet 0.15.8 (AMD EPYC 7763, Hyper-V guest, 16 logical
cores). Fix round 1 is committed as `cc6f064c208dc80c662ef86f265f287afafbc133` on top of
`b62775768d1d6489910f5beb7e74522618e48f5e`; the eleven fix-round mutation rows were recorded on that
commit. Fix round 2 is committed as `a168662b46f018bf8f90185bd31abe70d41650aa`; `guard-array-first-only`
was recorded on that commit. Fix round 3 is committed as `aa1d67788ad1ce02bcad8fc5fd236216413bd4a2`;
the three evidence-round mutation rows were recorded on that commit, and the gate block below was
refreshed on the evidence tree (uncommitted log and doc additions).

## OpenAI deprecation citation

Fetched **2026-12-18** from
<https://developers.openai.com/api/reference/resources/chat/subresources/completions/methods/create>
(the markdown alternate of "Create chat completion"). The request-side deprecation text, verbatim:

- `max_tokens`: "This value is now deprecated in favor of `max_completion_tokens`".
- `functions`: "Deprecated in favor of `tools`."
- `function_call`: "Deprecated in favor of `tool_choice`."
- assistant message `function_call`: "Deprecated and replaced by `tool_calls`."
- `prompt_cache_retention`: "Deprecated. Use `prompt_cache_options.ttl` instead."

Not on the list, matching the 0005 author's 2026-12-17 reading: `role: "function"` is documented but not
marked deprecated, and `user` is "being replaced by `safety_identifier` and `prompt_cache_key`" without a
deprecation marker. `role: "function"` stays listed because canonical-ir.md section 4 is the binding list
and the Chat wire upgrades it.

## Part B2 - `deprecated-field-guard`

`.harness/deprecated-fields.json` carries the five cited Chat entries plus the section 4 `role` row, each
with `id`, `path`, `value` (only for the role row), `action` and `mapping`; the Responses and Messages
arrays are empty until 0006 and 0008. Fixture mode scanned **112** expected-upstream files with 0
findings; captures mode after `test` and `smoke` scanned **34** capture files / **15** upstream
requests with 0 findings (**31** under `test/Ghcp.HostTests`, **3** under `smoke`; the gate requires
at least one file from each source).

| Mode | Command | Result |
|---|---|---|
| Fixture (`guards`) | gate check `deprecated-field-guard` | PASS, 0 findings, 112 expected-upstream files |
| Captures (`tests`, last) | gate check `deprecated-field-guard-captures` (`--captures artifacts/mock-captures`) | PASS, 0 findings, 34 capture files, 15 upstream requests (test 31 >= 1, smoke 3 >= 1) |
| Standalone | `dotnet fsi build.fsx deprecated-field-guard` | exit 0, `DEPRECATED-FIELD-GUARD: PASS`, 112 files |
| Captures, failing input | `dotnet fsi build.fsx deprecated-field-guard --captures .harness/fixtures/deprecated-field-guard/fail-capture` | exit 1, `DEPRECATED.listed-field ... functions is on the chat deprecated-field list` |
| Captures, empty directory | `dotnet fsi build.fsx deprecated-field-guard --captures .harness/fixtures/deprecated-field-guard/fail-empty` | exit 1, `DEPRECATED.no-files` |

`self-test` reports the four contract cases plus one planted fail case per listed rule, the
malformed-record case, the two-fields case, the captures coverage case and the captures-outside-repository case (327
cases in total):

```text
PASS deprecated-field-guard.fail-fixture (DEPRECATED.listed-field)
PASS deprecated-field-guard.pass (0 findings)
PASS deprecated-field-guard.fail-capture (2 files, 2 requests, DEPRECATED.listed-field)
PASS deprecated-field-guard.fail-empty (DEPRECATED.no-files)
PASS deprecated-field-guard.fail-capture-record (1 files, 0 requests, DEPRECATED.capture-record)
PASS deprecated-field-guard.fail-rule-chat-max-tokens (DEPRECATED.listed-field)
PASS deprecated-field-guard.fail-rule-chat-functions (DEPRECATED.listed-field)
PASS deprecated-field-guard.fail-rule-chat-function-call (DEPRECATED.listed-field)
PASS deprecated-field-guard.fail-rule-chat-message-function-call (DEPRECATED.listed-field)
PASS deprecated-field-guard.fail-rule-chat-function-role (DEPRECATED.listed-field)
PASS deprecated-field-guard.fail-rule-chat-prompt-cache-retention (DEPRECATED.listed-field)
PASS deprecated-field-guard.fail-two-fields (2 findings: DEPRECATED.listed-field)
PASS deprecated-field-guard.captures-coverage (after test missing=[smoke]; after both missing=[]; test 1 capture files >= 1, smoke 1 capture files >= 1)
PASS deprecated-field-guard.list-outside-repo (1 files, 1 requests, DEPRECATED.listed-field)
SELF-TEST: PASS (327 cases)
```

The `pass` tree holds a clean `out.chat.json`, the S1 scenario pair whose oracle carries `max_tokens` and
`prompt_cache_retention`, and `legacy.oracle.out.chat.json`, whose name declares a wire *and* carries
`.oracle.`: the exclusion has to win or that file's `max_tokens` fails the case. `fail-fixture` is an
`a-clean.out.chat.json` sorted before `legacy.out.chat.json` carrying `max_tokens`, `fail-capture` holds a
clean `requests-0-...jsonl` sorted before `requests-1-...jsonl` whose `/chat/completions` body carries
`functions` and requires the exact 2 files, 2 requests and one finding, `fail-two-fields` carries
`max_tokens` and a nested assistant `messages[1].function_call` and requires both findings in order, and
`fail-empty` has no fixture tree at all. Each `fail-rule-*` case plants
exactly one listed field in its own `out.chat.json` (max_tokens, functions, top-level function_call,
nested assistant `messages[*].function_call`, `messages[*].role: "function"`, prompt_cache_retention)
so a matcher that skips any rule fails its case; the nested fixtures stay out of the `pass` tree.
`fail-capture-record` carries a valid first line and a malformed second line and requires
`DEPRECATED.capture-record` at line 2. The list always resolves from the harness repository root, so
`list-outside-repo` points captures mode at a temp directory outside the repository and still gets
the `chat-max-tokens` finding.

## Part B3 - `bench micro`

`JsonStreamRewriterBenchmarks` compiles `src/Ghcp/Kernel/JsonRewrite`, `src/Ghcp/Features/CopilotChatWire`
and that slice's inputs (request facts/validator, headers, `ModelResolutionResult`, catalog model types,
`Kernel/ProxyErrors`, `Kernel/Sse`) directly at net10.0. The ASP.NET Core shared framework supplies
`IHeaderDictionary`/`StringValues` for `CopilotRequestContext` and `HttpResponse` for the response shaper;
no package and no lock-file change is involved. The S1 row builds the whole `CopilotChatPatchPlan` once
(plan building is a function of the facts scan) and charges one `RewriteInto` with a fresh pooled buffer
per request, as `GenerativePipelineRunner` does; it fails the benchmark when the rewritten body is
unchanged or lacks the `copilot_cache_control` checkpoint the plan inserts. The S2 row projects the first
`data:` frame of `bench/scenarios/s2/response.sse` and fails when the projection does not see `delta`.

Recorded run (full raw output in
`0005b-deprecated-field-guard-bench-micro/bench-micro-short.txt`, 403 lines):

```text
command: CI=false NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx bench micro --job short

| Method                   | Mean      | Error     | StdDev    | Allocated |
|------------------------- |----------:|----------:|----------:|----------:|
| S1RequestThroughFullPlan | 15.985 us | 0.7322 us | 0.0401 us |     416 B |
| S2ChunkProjection        |  1.271 us | 0.0235 us | 0.0013 us |         - |

PASS micro.s1-request-allocation (416 B <= 4096 B)
PASS micro.s2-chunk-allocation (0 B <= 256 B)
BENCH-MICRO: PASS
exit 0
```

The second table in the same run (`SseFrameReaderBenchmarks.ParseWholePayload`, 3.98 KB) has no
threshold. `--job dry` (what PR CI runs) prints the same allocation numbers unjudged, because the single
cold invocation pays first-call costs. A `--filter` that leaves no threshold row prints
`SKIP <case> (filtered out)` for each row, then `FAIL micro.filter-empty` and exits 1; a partial filter
prints `SKIP` for the omitted row and judges the measured one.

## Gate (`gate --json`, exit 0)

Command: `CI=false NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx gate --json`
on `aa1d67788ad1ce02bcad8fc5fd236216413bd4a2` plus the evidence-round log and doc additions
(uncommitted).

```text
PASS build | Release, warnaserror, locked restore
PASS format | no formatting changes
PASS harness-compile | harness compiled for net10.0 with no targeting-pack download (SDK 11.0.101 (pinned .NET 10 SDK 10.0.405 is not installed on this host); ref pack 10.0.16)
PASS loc-guard | 0 findings, 457 source files
PASS naming-guard | 0 findings, 401 C# files
PASS platform-guard | 0 findings
PASS slice-deps-guard | 0 findings
PASS workflow-guard | 0 findings
PASS filetype-guard | 0 findings
PASS lockfile-guard | 0 findings
PASS dependency-guard | 0 findings
PASS secret-log-guard | 0 findings
PASS trust-guard | 0 findings, 398 C# files
PASS egress-guard | 0 findings, 4 files under tests/
PASS evidence-guard | 0 findings, evidence base fcdd0d46c1e3adf811e495cef3c4ce84c6afb9c8 (source origin/main, ref a2763737eb3eae0fd5d37dea5a2f3daf9fe44102); 6 canonical table(s); 320 red row(s); INFO 0 rows accepted via HEAD-line fallback; INFO shared-signature C3-no-tree-kill, I3-parent-only-kill; INFO shared-signature guard-accepts-listed, guard-fixture-first-file-only
PASS deprecated-field-guard | 0 findings, 112 expected-upstream files
PASS secrets | no leaks
PASS self-test | 327 guard cases
PASS test | codec: 867 tests, 0 failed (egress: 0 violations, 2 loopback connects, 0 pending, self-check passed); host: 379 tests, 0 failed (egress: 0 violations, 149 loopback connects, 0 pending, self-check passed)
PASS test-aot | JIT 867 tests/0 failed; AOT 867 tests/0 failed (35.65 MB); jit egress: 0 violations, 2 loopback connects, 0 pending, self-check passed; aot egress: 0 violations, 2 loopback connects, 0 pending, self-check passed
PASS test-egress | 30 cases, 0 failed (default mode)
PASS smoke | 27 smoke checks
PASS deprecated-field-guard-captures | 0 findings, 34 capture files, 15 upstream requests (test 31 capture files >= 1, smoke 3 capture files >= 1)
```

`gate --json` returned `"ok": true` with `"partial": []`; the captures row ran after `test`,
`test-aot`, `test-egress` and `smoke`. `test` writes under `artifacts/mock-captures/test/<suite>` and
`smoke` owns `artifacts/mock-captures/smoke` (clearing only its own subdirectory), so the check scans
both sources and fails unless each contributed at least one file.

## Mutation proofs

One mutation per run on a committed tree, logs under
`docs/evidence/0005b-deprecated-field-guard-bench-micro/mutations/`. Each red log starts with `commit:`,
`command:`, `mutation: <path>:<line>`, `- <old>` and `+ <new>`; each green log carries `commit:`,
`command:` and `restored: <path>:<line>`. Rows were recorded on `730fea4b`
(`guard-accepts-listed`, `guard-zero-files`, `micro-s1-allocates`, `micro-skips-rewriter`), on its
successor `9fac670a` (`guard-scans-oracle`, which needs the oracle-shaped pass fixture), on
`cc6f064c` (the eleven fix-round rows: six `guard-rule-chat-*`, `guard-captures-coverage`,
`guard-capture-record`, `guard-list-outside-repo`, `micro-filter-empty` and `micro-filter-subset`),
on `a168662` (`guard-array-first-only`), and on `aa1d6778` (`guard-fixture-first-file-only`,
`guard-capture-first-file-only` and `guard-first-finding-only`). The guard rows and the two micro filter rows run
`self-test --filter <case>` so the red log fails exactly the cited case(s); the two original
benchmark rows run `bench micro --job short`, whose harness verdict is `BENCH-MICRO`.

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| `guard-accepts-listed` | `.harness/DeprecatedFieldGuard.fs:147` | `harness:deprecated-field-guard.fail-fixture` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-accepts-listed.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-accepts-listed.green.txt) | red; shared-signature: guard-fixture-first-file-only |
| `guard-zero-files` | `.harness/DeprecatedFieldGuard.fs:217` | `harness:deprecated-field-guard.fail-empty` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-zero-files.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-zero-files.green.txt) | red |
| `guard-scans-oracle` | `.harness/DeprecatedFieldGuard.fs:158` | `harness:deprecated-field-guard.pass` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-scans-oracle.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-scans-oracle.green.txt) | red |
| `micro-s1-allocates` | `src/Ghcp/Kernel/JsonRewrite/JsonStreamRewriter.cs:37` | `harness:micro.s1-request-allocation` | [red](0005b-deprecated-field-guard-bench-micro/mutations/micro-s1-allocates.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/micro-s1-allocates.green.txt) | red |
| `micro-skips-rewriter` | `bench/Ghcp.Benchmarks/JsonStreamRewriterBenchmarks.cs:65` | `harness:micro.s1-request-allocation` | [red](0005b-deprecated-field-guard-bench-micro/mutations/micro-skips-rewriter.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/micro-skips-rewriter.green.txt) | red |
| `guard-rule-chat-max-tokens` | `.harness/DeprecatedFieldGuard.fs:152` | `harness:deprecated-field-guard.fail-rule-chat-max-tokens` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-rule-chat-max-tokens.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-rule-chat-max-tokens.green.txt) | red |
| `guard-rule-chat-functions` | `.harness/DeprecatedFieldGuard.fs:152` | `harness:deprecated-field-guard.fail-rule-chat-functions` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-rule-chat-functions.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-rule-chat-functions.green.txt) | red |
| `guard-rule-chat-function-call` | `.harness/DeprecatedFieldGuard.fs:152` | `harness:deprecated-field-guard.fail-rule-chat-function-call` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-rule-chat-function-call.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-rule-chat-function-call.green.txt) | red |
| `guard-rule-chat-message-function-call` | `.harness/DeprecatedFieldGuard.fs:152` | `harness:deprecated-field-guard.fail-rule-chat-message-function-call` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-rule-chat-message-function-call.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-rule-chat-message-function-call.green.txt) | red |
| `guard-rule-chat-function-role` | `.harness/DeprecatedFieldGuard.fs:158` | `harness:deprecated-field-guard.fail-rule-chat-function-role` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-rule-chat-function-role.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-rule-chat-function-role.green.txt) | red |
| `guard-rule-chat-prompt-cache-retention` | `.harness/DeprecatedFieldGuard.fs:152` | `harness:deprecated-field-guard.fail-rule-chat-prompt-cache-retention` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-rule-chat-prompt-cache-retention.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-rule-chat-prompt-cache-retention.green.txt) | red |
| `guard-captures-coverage` | `.harness/DotNet.fs:29` | `harness:deprecated-field-guard.captures-coverage` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-captures-coverage.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-captures-coverage.green.txt) | red |
| `guard-capture-record` | `.harness/DeprecatedFieldGuard.fs:277` | `harness:deprecated-field-guard.fail-capture-record` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-capture-record.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-capture-record.green.txt) | red |
| `guard-list-outside-repo` | `.harness/DeprecatedFieldGuard.fs:248` | `harness:deprecated-field-guard.list-outside-repo` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-list-outside-repo.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-list-outside-repo.green.txt) | red |
| `micro-filter-empty` | `.harness/BenchMicro.fs:129` | `harness:bench.micro-filter-empty` | [red](0005b-deprecated-field-guard-bench-micro/mutations/micro-filter-empty.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/micro-filter-empty.green.txt) | red |
| `micro-filter-subset` | `.harness/BenchMicro.fs:127` | `harness:bench.micro-filter-subset` | [red](0005b-deprecated-field-guard-bench-micro/mutations/micro-filter-subset.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/micro-filter-subset.green.txt) | red |
| `guard-array-first-only` | `.harness/DeprecatedFieldGuard.fs:124` | `harness:deprecated-field-guard.fail-rule-chat-message-function-call`; `harness:deprecated-field-guard.fail-rule-chat-function-role` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-array-first-only.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-array-first-only.green.txt) | red |
| `guard-fixture-first-file-only` | `.harness/DeprecatedFieldGuard.fs:229` | `harness:deprecated-field-guard.fail-fixture` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-fixture-first-file-only.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-fixture-first-file-only.green.txt) | red; shared-signature: guard-accepts-listed |
| `guard-capture-first-file-only` | `.harness/DeprecatedFieldGuard.fs:265` | `harness:deprecated-field-guard.fail-capture` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-capture-first-file-only.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-capture-first-file-only.green.txt) | red |
| `guard-first-finding-only` | `.harness/DeprecatedFieldGuard.fs:163` | `harness:deprecated-field-guard.fail-two-fields` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-first-finding-only.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-first-finding-only.green.txt) | red |

What each pair shows:

- `guard-accepts-listed` stops the matcher from accepting a rule without a value, so a listed
  `max_tokens` passes: `FAIL deprecated-field-guard.fail-fixture (0 findings)`.
- `guard-zero-files` returns an empty finding list when no file matched:
  `FAIL deprecated-field-guard.fail-empty (0 findings)`.
- `guard-scans-oracle` retires the `.oracle.` exclusion, so the pass tree's oracle-shaped file is scanned:
  `FAIL deprecated-field-guard.pass (DEPRECATED.listed-field)`.
- `micro-s1-allocates` charges a 5 KiB copy in `RewriteInto` for the BOM sniff:
  `FAIL micro.s1-request-allocation (5512 B > 4096 B)` while S2 still passes, so the failure is the
  threshold and not the benchmark.
- `micro-skips-rewriter` replaces the measured `RewriteInto` call with a result that reports no change;
  the benchmark's own check throws, BenchmarkDotNet drops the row and the harness reports
  `FAIL micro.s1-request-allocation (no allocation row for ...)`.

- The six `guard-rule-*` rows each exclude one listed rule id from `documentFindings` (the role row
  instead disables the `Some` value predicate), so its planted fixture reports
  `FAIL deprecated-field-guard.fail-rule-<rule> (0 findings)`.
- `guard-captures-coverage` makes `MockCaptures.missingSources` return no missing source, so the case's
  `afterTest = ["smoke"]` assertion fails with `after test missing=[]`.
- `guard-capture-record` catches the malformed-record parse and falls through without a finding, so
  `recordMatches` is false and the case reports `1 files, 0 requests, 0 findings`.
- `guard-list-outside-repo` requires the list path under the captures directory; the outside-repo temp
  directory has none, so the scan reports `DEPRECATED.list-invalid` and the case fails without the
  `chat-max-tokens` finding.
- `micro-filter-empty` only fails when `measuredThresholds` is negative, so an empty filter prints
  `BENCH-MICRO: PASS` and the case fails.
- `micro-filter-subset` drops the `SKIP` line for a filtered-out threshold, so the subset verdict lacks
  `SKIP micro.s2-chunk-allocation (filtered out)` and the case fails.
- `guard-array-first-only` truncates the `*` array walk to its first element, so both nested-rule
  fixtures (`messages[1].function_call` and `messages[1].role`) report
  `FAIL deprecated-field-guard.fail-rule-<rule> (0 findings)`.
- `guard-fixture-first-file-only` truncates fixture-mode file enumeration to its first file, so
  `fail-fixture` scans only the clean `a-clean.out.chat.json`:
  `FAIL deprecated-field-guard.fail-fixture (0 findings)`.
- `guard-capture-first-file-only` truncates captures-mode file enumeration to its first file, so
  `fail-capture` scans only the clean `requests-0-...jsonl`:
  `FAIL deprecated-field-guard.fail-capture (2 files, 1 requests, 0 findings)`.
- `guard-first-finding-only` truncates the matcher's findings list to the first finding per document, so
  `fail-two-fields` reports `FAIL deprecated-field-guard.fail-two-fields (1 findings: DEPRECATED.listed-field)`.

## Clause to evidence

| Clause | Evidence |
|---|---|
| Guard files, Chat list with a dated reference re-check, oracle files never scanned | `.harness/deprecated-fields.json` (`source.fetched` 2026-12-18), `guard-scans-oracle` pair, `pass` fixture |
| Fixture mode scope, wire from the file name, zero files is a finding | `deprecated-field-guard` gate row (112 files), `guard-zero-files` pair |
| Captures mode, wire from the request path, run after `test` and `smoke` | `deprecated-field-guard-captures` gate row (34 files, 15 requests; test 31, smoke 3, threshold >= 1 each), `fail-capture` case, `guard-captures-coverage` pair, CLI captures rows above |
| Registered in `GuardRegistry` and both gate groups | `GuardRegistry.names`, `gate --json` rows for `deprecated-field-guard` (guards) and `deprecated-field-guard-captures` (tests) |
| Four contract `self-test` cases plus per-rule, malformed-record and list/coverage cases | the `PASS deprecated-field-guard.*` lines above |
| Every listed Chat rule enforced, including `messages[*].function_call` and `messages[*].role=function` | `fail-rule-*` fixtures and self-test cases; `guard-rule-chat-*` mutation pairs; visible in `self-test` output above |
| `*` array wildcards match every element, not only the first | `fail-rule-chat-message-function-call` and `fail-rule-chat-function-role` nested fixtures; `guard-array-first-only` pair (both cases fail with `0 findings`) |
| Every expected-upstream fixture file is scanned, not only the first | `fail-fixture` clean-first/dirty-second tree; `guard-fixture-first-file-only` pair (`fail-fixture` fails with `0 findings`) |
| Every capture file is scanned, not only the first | `fail-capture` clean-first/dirty-second two-file fixture and exact `2 files, 2 requests` assertion; `guard-capture-first-file-only` pair |
| Every finding in a document is reported, not only the first | `fail-two-fields` fixture and exact two-finding self-test assertion; `guard-first-finding-only` pair |
| Malformed capture JSONL is reported with file and line | `fail-capture-record` fixture and self-test; `guard-capture-record` pair; `DEPRECATED.capture-record` |
| Captures list resolves from the harness repository root | `deprecated-field-guard.list-outside-repo` self-test and `guard-list-outside-repo` pair |
| Empty `bench micro --filter` fails instead of passing | `micro.filter-empty` line; `bench.micro-filter-empty` and `bench.micro-filter-subset` self-tests and pairs |
| Micro entry: S1 through the full plan, one S2 chunk, `[MemoryDiagnoser]`, sources compiled at net10.0 | `JsonStreamRewriterBenchmarks.cs`, `bench/Ghcp.Benchmarks.csproj`, recorded short run |
| Thresholds <= 4 KB per S1 request, <= 256 B per S2 chunk | `PASS micro.s1-request-allocation (416 B <= 4096 B)`, `PASS micro.s2-chunk-allocation (0 B <= 256 B)`, `micro-s1-allocates` pair |
| Path skips the rewriter is caught | `micro-skips-rewriter` pair |
| `gate --json` exit 0, every group pass, non-zero scanned counts | gate block above, `"ok": true`, `"partial": []` |

## Limits

- The allocation thresholds are measured on this host; the `--job short` numbers move with the machine,
  but the contract's limits are order-of-magnitude above the observed 416 B and 0 B.
- PR CI runs `bench micro --job dry`, which reports the allocation numbers without judging them, so a
  regression that only shows in steady-state allocations is caught by the recorded `--job short` run,
  not by CI. This is the pre-existing CI shape the contract keeps.
- The guard proves the checked-in fixtures and one host's mock captures are clean; it does not inspect
  a live client's request. `tests/**/Fixtures` copies under `bin/`/`obj/` are excluded so a build output
  cannot be scanned as a fixture.
- Tier-1 linux-x64 and osx-arm64 gate/smoke runs are PR CI's job, not run on this Windows host.
