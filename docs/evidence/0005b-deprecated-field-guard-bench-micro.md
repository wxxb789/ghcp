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
refreshed on the evidence tree (uncommitted log and doc additions). Fix round 4 is committed as
`e1029e1dbeb0fc4283aced94e94988fe5a813657`; the fifteen guard rows were re-recorded there because
the guard refactor moved their target lines, the fourteen weakening rows (`w01`-`w30`) were recorded
on that commit, and the gate block below was refreshed on the evidence tree (uncommitted log and doc
additions). Fix round 5 (R-0005b) merges `origin/main`
`a2763737eb3eae0fd5d37dea5a2f3daf9fe44102` (Goal 0006) as merge commit `fbaafa2`; the R-0005b guard
`--json`, Messages list, must-fail plant and bench rerun are uncommitted on top of it. The recorded
`--job short` run and the gate block were produced on that merged tree. Fix round 6 (round-2 dual
cross-family review on `d7d889b2d2af`) is uncommitted on top of `d7d889b2d2af`; the root-object and
duplicate-key structure checks, strict list validation, scoped captures gate, negative-allocation and
locked-restore/env bench hardening, permanent per-run export directory, zero `FS3886` diagnostics,
the fresh `--job short` run, both guard `--json` outputs and the full `gate --json` below were
produced on that tree.
Fix round 7 (round-3 dual review on `97d782ebfd4d`, Sol r3 findings) is uncommitted on top of
`97d782e`; the JSON object-root and duplicate-property checks now cover outer JSONL records and
the rules list, captures mode scans only `requests-*.jsonl` files, each gate run allocates its own
`artifacts/mock-captures/runs/<run-id>/{test,smoke}` directory, gate and self-test share one
coverage judgment, request/fixture parsing uses the product's 1024-level depth limit, diagnostics
never echo dynamic property names or parser exception text, fixture mode applies strict
per-directory file-name rules over git-tracked files, and the benchmark S2 projection check
compares decoded JSON strings with a sample containing escapes. The fresh `--job short` run and
the full `gate --json` below were produced on this tree.
Sol round-4 review (on `d6dd851b3183`; Neon approved) is uncommitted on top of `d6dd851`:
temp-tree git commands clear every variable `git rev-parse --local-env-vars` names (an external
`GIT_INDEX_FILE` is verified untouched), explicit test capture directories mirror into this run's
`test/<suite>` capture directory, the gate and its self-tests share one `evaluateCaptureRun`
entry point that fails a run missing `test` or `smoke`, duplicate-key checks compare property
names with product lone-surrogate semantics (`\uD800` is a key; identical duplicates still fail),
and outer capture-record decoding errors emit fixed-wording `DEPRECATED.capture-record` and
continue the scan. The full `gate --json` below was refreshed on this tree (381 self-test cases;
captures 96 files / 35 requests: test 93/27, smoke 3/8).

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
and the Chat wire upgrades it. The 2026-12-18 fetch date satisfies the contract's >= 2026-12-17
requirement; the Messages `output_format` row cites the Anthropic Messages API reference fetched
2026-12-17 (canonical-ir.md section 4).

## Part B2 - `deprecated-field-guard`

`.harness/deprecated-fields.json` carries the five cited Chat entries plus the section 4 `role` row,
each with `id`, `path`, `value` (only for the role row), `action` and `mapping`, and the Messages
`output_format` -> `output_config.format` upgrade row from canonical-ir.md section 4 (Anthropic
reference fetched 2026-12-17); the Responses array stays empty until 0008. Fixture mode scanned
**186** expected-upstream files with 0 findings after the 0006 merge; captures mode after `test` and
`smoke` scanned **96** capture files / **35** counted upstream requests with 0 findings (**93**
capture files / **27** requests under `test`, **3** files / **8** requests under `smoke`; each gate
run scans only its own `artifacts/mock-captures/runs/<run-id>/{test,smoke}` directories, scans only
`requests-*.jsonl` files, never stale files from older runs, and requires at least one file and one
counted request from each source). Tests that pass an explicit capture directory mirror every
request into this run's `test/<suite>` directory while still writing their test-owned directory
(`MockUpstreamOptions.MirrorCaptureDirectory`), so `MessagesParityTests` and other explicit-capture
tests stay visible to the gate scan. A captured request counts toward coverage only after its outer
record and body pass JSON parsing, root-object and duplicate-key checks; the rules list, fixtures,
captured bodies and outer records must be JSON objects with unique property names compared with
the product's decoded-string semantics (a lone surrogate escape such as `\uD800` stays a key, and
identical duplicates still fail), and list entries
reject non-string `value`/`mapping`, duplicate rule ids and malformed wildcard paths (`[*]`,
`messages[*][*]`, `messages[0].role`). Parsing follows the product's 1024-level nesting limit, and
diagnostics emit only file, line and fixed wording (never a dynamic property name or exception
text); an outer record string that STJ cannot decode as UTF-16 is fixed-wording
`DEPRECATED.capture-record` and the scan continues with the next line. Fixture mode is restricted
to git-tracked files with `*.out.<wire>.json` only under
`tests/**/Fixtures/**` and `upstream.<wire>.json` only under `bench/scenarios/**`.

| Mode | Command | Result |
|---|---|---|
| Full gate (`--json`) | `CI=false NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx gate --json artifacts/0005b-gate.json` | exit 0; STJ parse: `ok = true`, `partial = []`, `23` checks all `PASS`; evidence copy `0005b-deprecated-field-guard-bench-micro/gate.json` |
| Fixture (`guards`) | gate check `deprecated-field-guard` | PASS, 0 findings, 186 expected-upstream files |
| Captures (`tests`, last) | gate check `deprecated-field-guard-captures` (this run's `test` and `smoke` run directories) | PASS, 0 findings, 96 capture files, 35 upstream requests (test 93 files / 27 requests, smoke 3 files / 8 requests, each >= 1) |
| Standalone | `dotnet fsi build.fsx deprecated-field-guard` | exit 0, `DEPRECATED-FIELD-GUARD: PASS`, 186 files |
| Fixture `--json` | `dotnet fsi build.fsx deprecated-field-guard --json artifacts/0005b-fixture.json` | exit 0; STJ parse: `{scanned: 186, findings: []}`; evidence copy `0005b-deprecated-field-guard-bench-micro/deprecated-field-guard-fixture.json` |
| Captures `--json` | `dotnet fsi build.fsx deprecated-field-guard --captures artifacts/mock-captures --json artifacts/0005b-captures.json` | exit 0; STJ parse: `{scanned: 80, findings: []}`; evidence copy `0005b-deprecated-field-guard-bench-micro/deprecated-field-guard-captures.json` |
| Captures, failing input | `dotnet fsi build.fsx deprecated-field-guard --captures .harness/fixtures/deprecated-field-guard/fail-capture` | exit 1, `DEPRECATED.listed-field ... functions is on the chat deprecated-field list` |
| Captures, empty directory | `dotnet fsi build.fsx deprecated-field-guard --captures .harness/fixtures/deprecated-field-guard/fail-empty` | exit 1, `DEPRECATED.no-files` |

`self-test` reports the five contract cases (`pass`, `fail-fixture`, `fail-fixture-messages`,
`fail-capture`, `fail-empty`), one planted fail case per listed rule (seven: the six Chat rows plus
the Messages `output_format` row), the explicit oracle-not-scanned case, the malformed-record case,
the two-fields case, the list-validation cases, the bench-scenario and unreadable-fixture scope
cases, the mixed/empty/missing-directory/messages capture cases, the captures coverage case, the
captures-outside-repository case, the null-body/duplicate-key/non-object structure cases, the
duplicate outer-record, redacted-diagnostics,
proxy-log-exclusion, fixture-rules-scope, run-directory, >64-level deep-JSON, temp-tree git
environment isolation, lone-surrogate property keys and duplicate, lone-surrogate outer fields,
scoped-sources case and the must-fail plant case (381 cases in total):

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
PASS deprecated-field-guard.fail-rule-messages-output-format (DEPRECATED.listed-field)
PASS deprecated-field-guard.fail-two-fields (2 findings: DEPRECATED.listed-field)
PASS deprecated-field-guard.fail-fixture-messages (DEPRECATED.listed-field tests/Ghcp.CodecTests/Fixtures/CopilotMessagesWire/legacy.out.messages.json:0 output_format is on the messages deprecated-field list (messages-output-format); action upgrade -> output_config.format)
PASS deprecated-field-guard.oracle-not-scanned (2 oracle files, 2 scanned files, 0 findings)
PASS deprecated-field-guard.list-entry-invalid (0 files, 0 requests, DEPRECATED.list-invalid .harness/deprecated-fields.json:0 a chat entry has no id, path or action)
PASS deprecated-field-guard.list-wire-missing (0 files, 0 requests, DEPRECATED.list-invalid .harness/deprecated-fields.json:0 wires.messages is missing or is not an array)
PASS deprecated-field-guard.list-no-entries (0 files, 0 requests, DEPRECATED.list-invalid .harness/deprecated-fields.json:0 the list has no entries, so no field was checked)
PASS deprecated-field-guard.list-responses-rule (1 files, 1 requests, DEPRECATED.listed-field requests-1.jsonl:1 legacy is on the responses deprecated-field list (r); action 400)
PASS deprecated-field-guard.list-wires-not-object (0 files, 0 requests, DEPRECATED.list-invalid .harness/deprecated-fields.json:0 wires is missing or is not an object)
PASS deprecated-field-guard.list-wire-not-array (0 files, 0 requests, DEPRECATED.list-invalid .harness/deprecated-fields.json:0 wires.chat is missing or is not an array)
PASS deprecated-field-guard.list-non-string-value (0 files, 0 requests, DEPRECATED.list-invalid .harness/deprecated-fields.json:0 a chat entry has a non-string value)
PASS deprecated-field-guard.list-non-string-mapping (0 files, 0 requests, DEPRECATED.list-invalid .harness/deprecated-fields.json:0 a chat entry has a non-string mapping)
PASS deprecated-field-guard.list-duplicate-id (0 files, 0 requests, DEPRECATED.list-invalid .harness/deprecated-fields.json:0 the list repeats rule id 'c')
PASS deprecated-field-guard.list-empty-wildcard-head (0 files, 0 requests, DEPRECATED.list-invalid .harness/deprecated-fields.json:0 a chat entry has a malformed path '[*]')
PASS deprecated-field-guard.list-double-wildcard (0 files, 0 requests, DEPRECATED.list-invalid .harness/deprecated-fields.json:0 a chat entry has a malformed path 'messages[*][*]')
PASS deprecated-field-guard.list-indexed-wildcard (0 files, 0 requests, DEPRECATED.list-invalid .harness/deprecated-fields.json:0 a chat entry has a malformed path 'messages[0].role')
PASS deprecated-field-guard.list-duplicate-property (0 files, 0 requests, DEPRECATED.list-invalid .harness/deprecated-fields.json:0 the list repeats a property name)
PASS deprecated-field-guard.list-root-not-object (0 files, 0 requests, DEPRECATED.list-invalid .harness/deprecated-fields.json:0 the list root is not a JSON object)
PASS deprecated-field-guard.list-malformed (0 files, 0 requests, DEPRECATED.list-invalid .harness/deprecated-fields.json:0 the list is not valid JSON)
PASS deprecated-field-guard.list-missing (0 files, 0 requests, DEPRECATED.list-missing .harness/deprecated-fields.json:0 the per-wire deprecated-field list is missing, so no field was checked)
PASS deprecated-field-guard.fail-bench-scenario (DEPRECATED.listed-field bench/scenarios/s9/upstream.chat.json:0 max_tokens is on the chat deprecated-field list (chat-max-tokens); action upgrade -> max_completion_tokens)
PASS deprecated-field-guard.fail-file-invalid (DEPRECATED.file-invalid tests/Ghcp.CodecTests/Fixtures/CopilotChatWire/case.out.chat.json:0 expected-upstream file is not a JSON document)
PASS deprecated-field-guard.fail-capture-mixed (2 files, 4 requests, DEPRECATED.listed-field nested/suite/requests-2.jsonl:1 max_tokens is on the chat deprecated-field list (chat-max-tokens); action upgrade -> max_completion_tokens; DEPRECATED.listed-field requests-1.jsonl:1 max_tokens is on the chat deprecated-field list (chat-max-tokens); action upgrade -> max_completion_tokens; DEPRECATED.capture-body requests-1.jsonl:4 a chat request was captured without a body, so it could not be checked; DEPRECATED.capture-body requests-1.jsonl:5 a captured chat request body is not JSON)
PASS deprecated-field-guard.fail-capture-messages (1 files, 1 requests, 0 findings)
PASS deprecated-field-guard.fail-capture-null-body (1 files, 0 requests, DEPRECATED.capture-body requests-1.jsonl:1 a captured chat request body is not a valid JSON object: the JSON root is null, not an object)
PASS deprecated-field-guard.fail-capture-duplicate-key (1 files, 0 requests, DEPRECATED.capture-body requests-1.jsonl:1 a captured chat request body is not a valid JSON object: the JSON document repeats a property name)
PASS deprecated-field-guard.fail-fixture-duplicate-key (DEPRECATED.file-invalid tests/Ghcp.CodecTests/Fixtures/CopilotChatWire/case.out.chat.json:0 expected-upstream file is not a valid JSON object: the JSON document repeats a property name)
PASS deprecated-field-guard.fail-fixture-non-object (DEPRECATED.file-invalid tests/Ghcp.CodecTests/Fixtures/CopilotChatWire/case.out.chat.json:0 expected-upstream file is not a valid JSON object: the JSON root is array, not an object)
PASS deprecated-field-guard.capture-duplicate-record-key (1 files, 0 requests, DEPRECATED.capture-record requests-1.jsonl:1 a captured request record repeats a property name)
PASS deprecated-field-guard.capture-diagnostics-redacted (DEPRECATED.capture-body requests-1.jsonl:1 a captured chat request body is not a valid JSON object: the JSON document repeats a property name; DEPRECATED.capture-body requests-1.jsonl:2 a captured chat request body is not JSON; DEPRECATED.capture-record requests-1.jsonl:3 a captured request record repeats a property name)
PASS deprecated-field-guard.capture-ignores-proxy-log (1 files, 1 requests, 0 findings)
PASS deprecated-field-guard.fixture-rules-scoped (2 files, 0 findings)
PASS deprecated-field-guard.captures-run-scoped (2 files, 2 requests, 0 findings; distinct runs true)
PASS deprecated-field-guard.temp-tree-git-env-isolated (caller index untouched true; decoy index untouched true; clean true; temp index own true)
PASS deprecated-field-guard.deep-json-clean (capture 1 files/1 requests/0 findings; fixture 1 files/0 findings)
PASS deprecated-field-guard.deep-json-deprecated (capture 1 files/1 requests/DEPRECATED.listed-field; fixture 1 files/DEPRECATED.listed-field)
PASS deprecated-field-guard.lone-surrogate-key (capture 1 files/1 requests/0 findings; fixture 1 files/0 findings)
PASS deprecated-field-guard.duplicate-lone-surrogate-key (capture 1 files/0 requests/DEPRECATED.capture-body; fixture 1 files/DEPRECATED.file-invalid)
PASS deprecated-field-guard.capture-lone-surrogate-field (1 files, 2 requests, DEPRECATED.capture-record requests-1.jsonl:2 a captured request record has a string that is not valid UTF-16; DEPRECATED.capture-record requests-1.jsonl:3 a captured request record has a string that is not valid UTF-16; DEPRECATED.listed-field requests-1.jsonl:4 max_tokens is on the chat deprecated-field list (chat-max-tokens); action upgrade -> max_completion_tokens)
PASS deprecated-field-guard.captures-coverage (after test missing=[smoke] ok=false; after non-generative missing=[smoke]; missing test=[test]; missing smoke=[smoke]; after both missing=[]; test 1 capture files, 1 upstream requests >= 1, smoke 1 capture files, 1 upstream requests >= 1)
PASS deprecated-field-guard.captures-scoped (before smoke [test 1 files/1 requests, smoke 0 files/0 requests]; after both [test 1 files/1 requests, smoke 1 files/1 requests]; recursive 3 files, 3 requests, stale true)
PASS deprecated-field-guard.list-outside-repo (1 files, 1 requests, DEPRECATED.listed-field)
PASS deprecated-field-guard.must-fail-plant (clean exit 0 ok true; planted exit 1, scanned 186, path tests/Ghcp.CodecTests/Fixtures/CopilotChatWire/agent-false.out.chat.json listed true)
SELF-TEST: PASS (381 cases)
```

The `pass` tree holds a clean `out.chat.json`, the S1 scenario pair whose oracle carries `max_tokens` and
`prompt_cache_retention`, and `legacy.oracle.out.chat.json`, whose name declares a wire *and* carries
`.oracle.`: the exclusion has to win or that file's `max_tokens` fails the case. `fail-fixture` is an
`a-clean.out.chat.json` sorted before `legacy.out.chat.json` carrying `max_tokens`, `fail-capture` holds a
clean `requests-0-...jsonl` sorted before `requests-1-...jsonl` whose `/chat/completions` body carries
`functions` and requires the exact 2 files, 2 requests and one finding, `fail-two-fields` carries
`max_tokens` and a nested assistant `messages[1].function_call` and requires both findings in order, and
`fail-empty` has no fixture tree at all. `fail-fixture-messages` is a clean `a-clean.out.messages.json`
sorted before `legacy.out.messages.json` carrying `output_format` and requires the exact finding at
`tests/Ghcp.CodecTests/Fixtures/CopilotMessagesWire/legacy.out.messages.json`. Each `fail-rule-*` case
plants exactly one listed field in its own `out.<wire>.json` (max_tokens, functions, top-level
function_call, nested assistant `messages[*].function_call`, `messages[*].role: "function"`,
prompt_cache_retention, and the Messages top-level `output_format`) so a matcher that skips any rule
fails its case; the nested fixtures stay out of the `pass` tree. `oracle-not-scanned` asserts the pass
tree holds two `.oracle.` files on disk, scans two non-oracle files, and reports 0 findings. The
must-fail plant copies the tree to a temp directory, runs the CLI clean (exit 0, parsed JSON
`{scanned: 186, findings: []}`), plants `max_tokens` in one `*.out.chat.json` via `JsonNode`, and runs
again: exit 1 and the parsed JSON lists that file (`rule: DEPRECATED.listed-field`), with no console
text parsed.
`fail-capture-record` carries a valid first line and a malformed second line and requires
`DEPRECATED.capture-record` at line 2. The list always resolves from the harness repository root, so
`list-outside-repo` points captures mode at a temp directory outside the repository and still gets
the `chat-max-tokens` finding. The r4 fixtures cover the list-validation paths (`lists/L1-entry-no-action.json`
through `lists/L7-malformed.json` and a missing list; L4 with `fail-list-responses` proves a non-chat
`responses` rule is read and its `/responses` capture routed), `fail-bench-scenario` (one
`bench/scenarios/s9/upstream.chat.json` listed-field file beside ignored `tests/.../Cases` and
`.../Fixtures/.../bin` copies), `fail-file-invalid` (`{truncated` under `tests/**/Fixtures/**`),
`fail-capture-mixed` (five-line `requests-1.jsonl` with a query-string chat path, `/responses`,
`/v1/messages`, a missing body and an invalid body, plus nested `nested/suite/requests-2.jsonl`;
expects 2 files, 4 counted requests and the exact four findings; the missing and invalid bodies add
findings and do not count toward coverage), `fail-capture-messages` (`/models`
ignored, `/messages` routed), and `fail-empty` as an empty captures directory and a missing
directory, both requiring `DEPRECATED.no-files`. Round-2 structure cases add
`fail-capture-null-body` (body `"null"` is `DEPRECATED.capture-body` with 0 counted requests),
`fail-capture-duplicate-key` (two `messages` properties, the first with `function_call`, are
rejected as `DEPRECATED.capture-body` rather than hidden by the last property, 0 counted requests),
`fail-fixture-duplicate-key` (a nested repeated `role` property is `DEPRECATED.file-invalid`),
`fail-fixture-non-object` (`[]` root is `DEPRECATED.file-invalid`), the six list-validation fixtures
`L11`-`L16` (non-string `value`/`mapping`, duplicate id, empty wildcard head, double wildcard and
indexed wildcard), and `captures-scoped` (scoped `test`/`smoke` scan ignores a stale root
`requests-stale.jsonl`, reports per-source counts, while standalone recursive `scanCaptures` still
sees it). Round-3 review cases add `L17`/`L18` (duplicate wire array key and non-object list root),
`fail-capture-duplicate-record-key` (the first outer `body` carries `max_tokens` and a second `body`
cannot hide it), `fail-capture-secret-diagnostics` (duplicate and parse-error diagnostics never
echo the secret property name), `capture-ignores-proxy-log` (`proxy.jsonl` without `path` is not a
request capture), `fixture-rules-scoped` (`upstream.<wire>.json` under `tests/Fixtures` and
`scratch.out.<wire>.json` under `bench/scenarios` are not scanned), `captures-run-scoped` (a
fresh run directory ignores a stale sibling run), `deep-json-clean` and `deep-json-deprecated`
(70-level capture bodies and fixtures parse under the 1024 limit, clean passes and a listed field
at the root still fails), and the `captures-coverage` case now asserts the shared
`evaluateCaptureCoverage` judgment fails for either missing `test` or missing `smoke` counts.

## Part B3 - `bench micro`

`JsonStreamRewriterBenchmarks` compiles `src/Ghcp/Kernel/JsonRewrite`, `src/Ghcp/Features/CopilotChatWire`
and that slice's inputs (request facts/validator, headers, `ModelResolutionResult`,
`ModelResolutionReason`, catalog model types, `Kernel/ProxyErrors` excluding the host terminal
`ProxyErrorMapping.cs` that reaches `UpstreamDispatch`/`UpstreamCredentials`, `Kernel/Sse`) directly at
net10.0. The ASP.NET Core shared framework supplies
`IHeaderDictionary`/`StringValues` for `CopilotRequestContext` and `HttpResponse` for the response shaper;
no package and no lock-file change is involved. The S1 row builds the whole `CopilotChatPatchPlan` once
(plan building is a function of the facts scan) and charges one `RewriteInto` with a fresh pooled buffer
per request, as `GenerativePipelineRunner` does; it fails the benchmark when the rewritten body is
unchanged or lacks the `copilot_cache_control` checkpoint the plan inserts. The S2 row projects the first
`data:` frame of `bench/scenarios/s2/response.sse` with injected escaped content (quote, backslash
and `\uXXXX`) and fails when the projection does not see `delta` or does not preserve the decoded
content; the check uses allocation-free `Utf8JsonReader.ValueTextEquals` instead of comparing raw
escaped bytes.

Recorded run on `97d782ebfd4d` plus the round-7 fixes (full raw output in
`0005b-deprecated-field-guard-bench-micro/bench-micro-short.txt`, 403 lines including the printed
artifacts path; BenchmarkDotNet JSON export copied from
`artifacts/bench-micro/badd6d3cca8e48b79aca3f4b7f1c7190/results/Ghcp.Benchmarks.JsonStreamRewriterBenchmarks-report-full-compressed.json`
to `0005b-deprecated-field-guard-bench-micro/bench-micro-results.json`):

```text
command: CI=false NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx bench micro --job short
bench micro artifacts: artifacts/bench-micro/badd6d3cca8e48b79aca3f4b7f1c7190

| Method                   | Mean      | Error     | StdDev    | Allocated |
|------------------------- |----------:|----------:|----------:|----------:|
| S1RequestThroughFullPlan | 16.078 us |  1.8449 us | 0.1011 us |     424 B |
| S2ChunkProjection        |  2.229 us |  0.7630 us | 0.0418 us |         - |

PASS micro.s1-request-allocation (424 B <= 4096 B)
PASS micro.s2-chunk-allocation (0 B <= 256 B)
BENCH-MICRO: PASS
exit 0
```

The JSON export's `Benchmarks[].Memory.BytesAllocatedPerOperation` is `424` for
`Ghcp.Benchmarks.JsonStreamRewriterBenchmarks.S1RequestThroughFullPlan` (<= 4096) and `0` for
`Ghcp.Benchmarks.JsonStreamRewriterBenchmarks.S2ChunkProjection` (<= 256). `--job short` is forwarded
to BenchmarkDotNet as `short`; the rejected `ShortRun` spelling exits 0 without running any benchmark
(`The provided base job "ShortRun" is invalid. Available options are: default, dry, short, medium,
long, verylong.`), so the harness now passes the accepted spelling (fixed in `730fea4`). The 0006
merge also pulled `ProxyErrorMapping.cs` into the `Kernel/ProxyErrors` glob; excluding it and adding
`ModelResolutionReason.cs` keeps the benchmark project compiling and host-free. Each run now keeps
its BenchmarkDotNet JSON export in an owner-only `artifacts/bench-micro/<run-id>/` directory and
prints the path instead of deleting it, and the child `dotnet run` receives `DotNet.environment` and
`-p:RestoreLockedMode=true`. `parseReading` rejects negative `BytesAllocatedPerOperation` values;
`bench.micro-parse-report` covers the negative integer and fractional rejections.

The second table in the same run (`SseFrameReaderBenchmarks.ParseWholePayload`, 3.98 KB) has no
threshold. `--job dry` (what PR CI runs) prints the same allocation numbers without enforcing the
allocation thresholds, because the single cold invocation pays first-call costs, but a selected
benchmark failure, a missing threshold row or a non-zero BenchmarkDotNet exit still fails the
command. A `--filter` that matches no benchmark at all (empty report) prints `SKIP <case> (filtered
out)` for each threshold row, then `FAIL micro.filter-empty` and exits 1; a filter selecting only
non-threshold benchmarks (for example `*SseFrameReaderBenchmarks* --job dry`) passes with both
threshold rows `SKIP` unless a selected benchmark fails; a partial filter prints `SKIP` for the
omitted threshold row and judges the measured one.

## Gate (`gate`, exit 0)

Command: `CI=false NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx gate --json artifacts/0005b-gate.json`
on `d6dd851b3183` plus the uncommitted Sol round-4 fixes. Exit code 0, no `FS3886` diagnostics, and the
parsed report is `{"schema_version":1,"ok":true,"partial":[],"checks":[23 all PASS]}`. The full JSON
report (53,439 bytes) is saved at
`0005b-deprecated-field-guard-bench-micro/gate.json`; the two guard `--json` outputs are saved at
`0005b-deprecated-field-guard-bench-micro/deprecated-field-guard-fixture.json`
(`{scanned: 186, findings: []}`) and
`0005b-deprecated-field-guard-bench-micro/deprecated-field-guard-captures.json`
(`{scanned: 80, findings: []}`).

```text
PASS build — Release, warnaserror, locked restore
PASS format — no formatting changes
PASS harness-compile — harness compiled for net10.0 with no targeting-pack download (SDK 11.0.101 (pinned .NET 10 SDK 10.0.405 is not installed on this host); ref pack 10.0.16)
PASS loc-guard — 0 findings, 506 source files
PASS naming-guard — 0 findings, 443 C# files
PASS platform-guard — 0 findings
PASS slice-deps-guard — 0 findings
PASS workflow-guard — 0 findings
PASS filetype-guard — 0 findings
PASS lockfile-guard — 0 findings
PASS dependency-guard — 0 findings
PASS secret-log-guard — 0 findings
PASS trust-guard — 0 findings, 440 C# files
PASS egress-guard — 0 findings, 4 files under tests/
PASS evidence-guard — 0 findings, evidence base a2763737eb3eae0fd5d37dea5a2f3daf9fe44102 (source origin/main); 7 canonical table(s); 407 red row(s); INFO 0 rows accepted via HEAD-line fallback
PASS deprecated-field-guard — 0 findings, 186 expected-upstream files
PASS secrets — no leaks
PASS self-test — 381 guard cases
PASS test — codec: 1271 tests, 0 failed (egress: 0 violations, 2 loopback connects, 0 pending, self-check passed); host: 439 tests, 0 failed (egress: 0 violations, 149 loopback connects, 0 pending, self-check passed)
PASS test-aot — JIT 1271 tests/0 failed; AOT 1271 tests/0 failed (36.99 MB); jit egress clean; aot egress clean
PASS test-egress — 30 cases, 0 failed (default mode)
PASS smoke — 33 smoke checks
PASS deprecated-field-guard-captures — 0 findings, 96 capture files, 35 upstream requests (test 93 capture files, 27 upstream requests >= 1, smoke 3 capture files, 8 upstream requests >= 1)

23 passed, 0 failed, 0 skipped
```

`gate` exited 0 with every group passing; the captures row ran after `test`, `test-aot`,
`test-egress` and `smoke`. Each gate run allocates a unique
`artifacts/mock-captures/runs/<run-id>/` directory; `test` writes under its `test/<suite>` and
`smoke` owns its `smoke` subdirectory, and the gate check scans exactly those two source directories
through the shared `evaluateCaptureRun` entry point, which builds the `test` and `smoke` sources,
scans them (only `requests-*.jsonl`, never stale files from earlier runs, renamed suites or the
captures root), computes per-source coverage and renders the final verdict, so a run directory
missing either source fails. Explicit test capture directories mirror into `test/<suite>` as well.
Standalone `deprecated-field-guard --captures <dir>` remains recursive over `requests-*.jsonl`.

## R-0005b proof rows (not mutation-recorded this round)

| Proof | Command or input | Observed |
|---|---|---|
| Full gate `--json` | `dotnet fsi build.fsx gate --json artifacts/0005b-gate.json` | exit 0; STJ parse: `ok = true`, `partial = []`, 23/23 checks `PASS`; evidence `gate.json` |
| `--json` fixture mode | `dotnet fsi build.fsx deprecated-field-guard --json artifacts/0005b-fixture.json` | exit 0; STJ parse: `scanned = 186`, `findings = []`; evidence `deprecated-field-guard-fixture.json` |
| `--json` captures mode | `dotnet fsi build.fsx deprecated-field-guard --captures artifacts/mock-captures --json artifacts/0005b-captures.json` | exit 0; STJ parse: `scanned = 80`, `findings = []`; evidence `deprecated-field-guard-captures.json` |
| Must-fail plant | self-test `deprecated-field-guard.must-fail-plant`: temp copy of the tree; clean run exit 0 with parsed `{scanned: 186, findings: []}`; plant `max_tokens` in one `*.out.chat.json` -> exit 1 with parsed finding `rule = DEPRECATED.listed-field`, `path = tests/Ghcp.CodecTests/Fixtures/CopilotChatWire/agent-false.out.chat.json` | PASS; JSON parsed with STJ, console text never parsed |
| Messages rule | `fail-fixture-messages` (`out.messages.json` with `output_format`) and `fail-rule-messages-output-format` self-tests; `messages-output-format` in `.harness/deprecated-fields.json` | PASS |
| Benchmark export kept | `bench micro --job short` prints the owner-only `artifacts/bench-micro/<run-id>/` path and does not delete it | `artifacts/bench-micro/badd6d3cca8e48b79aca3f4b7f1c7190/results/…-report-full-compressed.json` copied to `bench-micro-results.json` |
| `bench micro --job short` | `CI=false NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx bench micro --job short` | exit 0; fresh export: S1 `BytesAllocatedPerOperation = 424` (<= 4096), S2 `0` (<= 256); `BENCH-MICRO: PASS` |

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
`guard-capture-first-file-only` and `guard-first-finding-only`). On `e1029e1` the fourteen r4
weakening rows (`w01`-`w30`) were recorded, and the fifteen guard rows whose target lines moved in
the r4 refactor were re-recorded. The guard rows and the two micro filter rows run
`self-test --filter <case>` so the red log fails exactly the cited case(s); the two original benchmark
rows run `bench micro --job short`, whose harness verdict is `BENCH-MICRO`.

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| `guard-accepts-listed` | `.harness/DeprecatedFieldGuard.fs:315` | `harness:deprecated-field-guard.fail-fixture` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-accepts-listed.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-accepts-listed.green.txt) | red; shared-signature: guard-fixture-first-file-only |
| `guard-zero-files` | `.harness/DeprecatedFieldGuard.fs:425` | `harness:deprecated-field-guard.fail-empty` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-zero-files.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-zero-files.green.txt) | red |
| `guard-scans-oracle` | `.harness/DeprecatedFieldGuard.fs:346` | `harness:deprecated-field-guard.pass` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-scans-oracle.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-scans-oracle.green.txt) | red |
| `micro-s1-allocates` | `src/Ghcp/Kernel/JsonRewrite/JsonStreamRewriter.cs:37` | `harness:micro.s1-request-allocation` | [red](0005b-deprecated-field-guard-bench-micro/mutations/micro-s1-allocates.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/micro-s1-allocates.green.txt) | red |
| `micro-skips-rewriter` | `bench/Ghcp.Benchmarks/JsonStreamRewriterBenchmarks.cs:82` | `harness:micro.s1-request-allocation` | [red](0005b-deprecated-field-guard-bench-micro/mutations/micro-skips-rewriter.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/micro-skips-rewriter.green.txt) | red |
| `guard-rule-chat-max-tokens` | `.harness/DeprecatedFieldGuard.fs:310` | `harness:deprecated-field-guard.fail-rule-chat-max-tokens` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-rule-chat-max-tokens.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-rule-chat-max-tokens.green.txt) | red |
| `guard-rule-chat-functions` | `.harness/DeprecatedFieldGuard.fs:310` | `harness:deprecated-field-guard.fail-rule-chat-functions` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-rule-chat-functions.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-rule-chat-functions.green.txt) | red |
| `guard-rule-chat-function-call` | `.harness/DeprecatedFieldGuard.fs:310` | `harness:deprecated-field-guard.fail-rule-chat-function-call` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-rule-chat-function-call.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-rule-chat-function-call.green.txt) | red |
| `guard-rule-chat-message-function-call` | `.harness/DeprecatedFieldGuard.fs:310` | `harness:deprecated-field-guard.fail-rule-chat-message-function-call` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-rule-chat-message-function-call.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-rule-chat-message-function-call.green.txt) | red |
| `guard-rule-chat-function-role` | `.harness/DeprecatedFieldGuard.fs:316` | `harness:deprecated-field-guard.fail-rule-chat-function-role` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-rule-chat-function-role.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-rule-chat-function-role.green.txt) | red |
| `guard-rule-chat-prompt-cache-retention` | `.harness/DeprecatedFieldGuard.fs:310` | `harness:deprecated-field-guard.fail-rule-chat-prompt-cache-retention` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-rule-chat-prompt-cache-retention.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-rule-chat-prompt-cache-retention.green.txt) | red |
| `guard-captures-coverage` | `.harness/DeprecatedFieldGuard.fs:492` | `harness:deprecated-field-guard.captures-coverage` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-captures-coverage.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-captures-coverage.green.txt) | red |
| `guard-capture-record` | `.harness/DeprecatedFieldGuard.fs:549` | `harness:deprecated-field-guard.fail-capture-record` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-capture-record.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-capture-record.green.txt) | red |
| `guard-list-outside-repo` | `.harness/DeprecatedFieldGuard.fs:693` | `harness:deprecated-field-guard.list-outside-repo` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-list-outside-repo.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-list-outside-repo.green.txt) | red |
| `micro-filter-empty` | `.harness/BenchMicro.fs:214` | `harness:bench.micro-filter-empty` | [red](0005b-deprecated-field-guard-bench-micro/mutations/micro-filter-empty.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/micro-filter-empty.green.txt) | red |
| `micro-filter-subset` | `.harness/BenchMicro.fs:173` | `harness:bench.micro-filter-subset` | [red](0005b-deprecated-field-guard-bench-micro/mutations/micro-filter-subset.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/micro-filter-subset.green.txt) | red |
| `guard-array-first-only` | `.harness/DeprecatedFieldGuard.fs:281` | `harness:deprecated-field-guard.fail-rule-chat-message-function-call`; `harness:deprecated-field-guard.fail-rule-chat-function-role` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-array-first-only.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-array-first-only.green.txt) | red |
| `guard-fixture-first-file-only` | `.harness/DeprecatedFieldGuard.fs:428` | `harness:deprecated-field-guard.fail-fixture` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-fixture-first-file-only.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-fixture-first-file-only.green.txt) | red; shared-signature: guard-accepts-listed |
| `guard-capture-first-file-only` | `.harness/DeprecatedFieldGuard.fs:534` | `harness:deprecated-field-guard.fail-capture` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-capture-first-file-only.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-capture-first-file-only.green.txt) | red |
| `guard-first-finding-only` | `.harness/DeprecatedFieldGuard.fs:321` | `harness:deprecated-field-guard.fail-two-fields` | [red](0005b-deprecated-field-guard-bench-micro/mutations/guard-first-finding-only.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/guard-first-finding-only.green.txt) | red |
| `w01-wires-first` | `.harness/DeprecatedFieldGuard.fs:219` | `harness:deprecated-field-guard.list-wire-missing` | [red](0005b-deprecated-field-guard-bench-micro/mutations/w01-wires-first.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/w01-wires-first.green.txt) | red; shared-signature: w04-wire-missing-ignored |
| `w03-entry-invalid-ignored` | `.harness/DeprecatedFieldGuard.fs:259` | `harness:deprecated-field-guard.list-entry-invalid` | [red](0005b-deprecated-field-guard-bench-micro/mutations/w03-entry-invalid-ignored.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/w03-entry-invalid-ignored.green.txt) | red |
| `w04-wire-missing-ignored` | `.harness/DeprecatedFieldGuard.fs:260` | `harness:deprecated-field-guard.list-wire-missing` | [red](0005b-deprecated-field-guard-bench-micro/mutations/w04-wire-missing-ignored.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/w04-wire-missing-ignored.green.txt) | red; shared-signature: w01-wires-first |
| `w05-empty-list-ok` | `.harness/DeprecatedFieldGuard.fs:265` | `harness:deprecated-field-guard.list-no-entries` | [red](0005b-deprecated-field-guard-bench-micro/mutations/w05-empty-list-ok.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/w05-empty-list-ok.green.txt) | red |
| `w14-no-upstream-name` | `.harness/DeprecatedFieldGuard.fs:355` | `harness:deprecated-field-guard.fail-bench-scenario` | [red](0005b-deprecated-field-guard-bench-micro/mutations/w14-no-upstream-name.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/w14-no-upstream-name.green.txt) | red; shared-signature: w15-no-bench-tree |
| `w15-no-bench-tree` | `.harness/DeprecatedFieldGuard.fs:354` | `harness:deprecated-field-guard.fail-bench-scenario` | [red](0005b-deprecated-field-guard-bench-micro/mutations/w15-no-bench-tree.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/w15-no-bench-tree.green.txt) | red; shared-signature: w14-no-upstream-name |
| `w16b-file-invalid-swallow` | `.harness/DeprecatedFieldGuard.fs:397` | `harness:deprecated-field-guard.fail-file-invalid` | [red](0005b-deprecated-field-guard-bench-micro/mutations/w16b-file-invalid-swallow.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/w16b-file-invalid-swallow.green.txt) | red |
| `w19-query-not-stripped` | `.harness/DeprecatedFieldGuard.fs:446` | `harness:deprecated-field-guard.fail-capture-mixed` | [red](0005b-deprecated-field-guard-bench-micro/mutations/w19-query-not-stripped.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/w19-query-not-stripped.green.txt) | red |
| `w21-responses-off` | `.harness/DeprecatedFieldGuard.fs:450` | `harness:deprecated-field-guard.fail-capture-mixed` | [red](0005b-deprecated-field-guard-bench-micro/mutations/w21-responses-off.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/w21-responses-off.green.txt) | red; shared-signature: w22-messages-off |
| `w22-messages-off` | `.harness/DeprecatedFieldGuard.fs:451` | `harness:deprecated-field-guard.fail-capture-mixed` | [red](0005b-deprecated-field-guard-bench-micro/mutations/w22-messages-off.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/w22-messages-off.green.txt) | red; shared-signature: w21-responses-off |
| `w23-captures-top-only` | `.harness/DeprecatedFieldGuard.fs:525` | `harness:deprecated-field-guard.fail-capture-mixed` | [red](0005b-deprecated-field-guard-bench-micro/mutations/w23-captures-top-only.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/w23-captures-top-only.green.txt) | red |
| `w24-captures-empty-ok` | `.harness/DeprecatedFieldGuard.fs:641` | `harness:deprecated-field-guard.fail-capture-empty` | [red](0005b-deprecated-field-guard-bench-micro/mutations/w24-captures-empty-ok.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/w24-captures-empty-ok.green.txt) | red |
| `w29-body-missing-silent` | `.harness/DeprecatedFieldGuard.fs:586` | `harness:deprecated-field-guard.fail-capture-mixed` | [red](0005b-deprecated-field-guard-bench-micro/mutations/w29-body-missing-silent.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/w29-body-missing-silent.green.txt) | red |
| `w30-body-invalid-silent` | `.harness/DeprecatedFieldGuard.fs:621` | `harness:deprecated-field-guard.fail-capture-mixed` | [red](0005b-deprecated-field-guard-bench-micro/mutations/w30-body-invalid-silent.red.txt) | [green](0005b-deprecated-field-guard-bench-micro/mutations/w30-body-invalid-silent.green.txt) | red |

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
- `guard-captures-coverage` (recorded at `cc6f064c`) makes the then-current
  `MockCaptures.missingSources` return no missing source, so the case's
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
- `w01-wires-first` truncates the wire loop to its first wire, so `list-wire-missing` no longer
  reports `DEPRECATED.list-invalid` and fails with `1 files, 1 requests, 0 findings`.
- `w03-entry-invalid-ignored` swallows an entry with no id, path or action, so `list-entry-invalid`
  fails with `1 files, 1 requests, 0 findings`.
- `w04-wire-missing-ignored` swallows a missing or non-array wire, so `list-wire-missing` fails with
  `1 files, 1 requests, 0 findings`.
- `w05-empty-list-ok` accepts a list with no entries, so `list-no-entries` fails with
  `1 files, 1 requests, 0 findings`.
- `w14-no-upstream-name` drops the `upstream.<wire>.json` fixture-name match, so `fail-bench-scenario`
  reports `DEPRECATED.no-files` instead of the bench scenario finding.
- `w15-no-bench-tree` omits `bench/scenarios` from fixture scope, so `fail-bench-scenario` reports
  `DEPRECATED.no-files`.
- `w16b-file-invalid-swallow` replaces an unparsable expected-upstream fixture with `{}`, so
  `fail-file-invalid` reports `0 findings` instead of `DEPRECATED.file-invalid`.
- `w19-query-not-stripped` stops stripping the query string, so the mixed capture's
  `/chat/completions?api-version=1` record is not routed: `5 requests` and its listed field is missed.
- `w21-responses-off` stops routing `/responses`, so `fail-capture-mixed` counts `5 requests`.
- `w22-messages-off` stops routing `/v1/messages` and `/messages`, so `fail-capture-mixed` counts
  `5 requests`.
- `w23-captures-top-only` scans only the top captures directory, so nested `requests-2.jsonl` is
  missed and `fail-capture-mixed` reports `1 files, 5 requests`.
- `w24-captures-empty-ok` drops the empty-directory finding, so `fail-capture-empty` reports
  `0 files, 0 requests, 0 findings`.
- `w29-body-missing-silent` swallows a captured request with no body, so `fail-capture-mixed` loses
  the line-4 `DEPRECATED.capture-body` finding.
- `w30-body-invalid-silent` swallows a captured body that is not JSON, so `fail-capture-mixed` loses
  the line-5 `DEPRECATED.capture-body` finding.

## Clause to evidence

| Clause | Evidence |
|---|---|
| Guard files, Chat and Messages lists with dated references, oracle files never scanned | `.harness/deprecated-fields.json` (`source.fetched` 2026-12-18; Messages citation 2026-12-17), `guard-scans-oracle` pair, `pass` fixture, `oracle-not-scanned` self-test |
| Fixture mode scope, strict per-directory file names over git-tracked files, zero files is a finding | `deprecated-field-guard` gate row (186 files), `fixture-rules-scoped` self-test, `guard-zero-files` pair |
| Captures mode, wire from the request path, `requests-*.jsonl` only, run after `test` and `smoke` | `deprecated-field-guard-captures` gate row (96 files, 35 requests; test 93 files/27 requests, smoke 3 files/8 requests, each >= 1), `fail-capture` case, `capture-ignores-proxy-log` self-test, `guard-captures-coverage` pair, CLI captures rows above; explicit test capture dirs mirror into `test/<suite>` (`HostFixture.StartMockAsync` / `MockUpstreamOptions.MirrorCaptureDirectory`) |
| Gate captures scan is scoped to this run's unique `test` and `smoke` run directories with per-source coverage from one shared judgment | `MockCaptures.createRun`, `DeprecatedFieldGuard.evaluateCaptureRun` (builds sources, scans, verdict), `Gate.runCaptures`, `captures-scoped` and `captures-run-scoped` self-tests (stale files ignored by scoped scan, seen by recursive standalone scan), `captures-coverage` asserts failure for a run missing `test` or `smoke`, `gate.json` captures row |
| Registered in `GuardRegistry` and both gate groups | `GuardRegistry.names`, `gate --json` rows for `deprecated-field-guard` (guards) and `deprecated-field-guard-captures` (tests) |
| Five contract `self-test` cases plus per-rule, malformed-record, list-validation, structure, scope, coverage, scoped-source, redaction, depth, temp-tree git isolation, lone-surrogate key/field and must-fail cases | the `PASS deprecated-field-guard.*` lines above (`SELF-TEST: PASS (381 cases)`) |
| Messages `output_format` rule read from the list and enforced on `*.out.messages.json` fixtures | `messages-output-format` in `.harness/deprecated-fields.json`; `fail-fixture-messages` and `fail-rule-messages-output-format` self-tests |
| `--json <path>` writes `{scanned:int, findings:[...]}` with `Utf8JsonWriter` in fixture and captures mode | CLI `--json` rows above (`scanned 186` and `scanned 80`, both `findings = []`, parsed with STJ); evidence `deprecated-field-guard-fixture.json` and `deprecated-field-guard-captures.json` |
| Must-fail: temp copy with planted `max_tokens` exits 1 and lists that file in JSON; clean copy exits 0 | `deprecated-field-guard.must-fail-plant` self-test (temp copy of the tree, JSON parsed with STJ) |
| Every listed Chat rule enforced, including `messages[*].function_call` and `messages[*].role=function` | `fail-rule-*` fixtures and self-test cases; `guard-rule-chat-*` mutation pairs; visible in `self-test` output above |
| `*` array wildcards match every element, not only the first | `fail-rule-chat-message-function-call` and `fail-rule-chat-function-role` nested fixtures; `guard-array-first-only` pair (both cases fail with `0 findings`) |
| Every expected-upstream fixture file is scanned, not only the first | `fail-fixture` clean-first/dirty-second tree; `guard-fixture-first-file-only` pair (`fail-fixture` fails with `0 findings`) |
| Every capture file is scanned, not only the first | `fail-capture` clean-first/dirty-second two-file fixture and exact `2 files, 2 requests` assertion; `guard-capture-first-file-only` pair |
| Every finding in a document is reported, not only the first | `fail-two-fields` fixture and exact two-finding self-test assertion; `guard-first-finding-only` pair |
| Malformed capture JSONL is reported with file and line | `fail-capture-record` fixture and self-test; `guard-capture-record` pair; `DEPRECATED.capture-record` |
| Captures list resolves from the harness repository root | `deprecated-field-guard.list-outside-repo` self-test and `guard-list-outside-repo` pair |
| List validation: missing/empty/malformed list, non-object root, duplicate property, invalid entries, missing/non-array wires, non-string `value`/`mapping`, duplicate ids, malformed wildcard paths | `list-entry-invalid`, `list-wire-missing`, `list-no-entries`, `list-responses-rule`, `list-wires-not-object`, `list-wire-not-array`, `list-root-not-object`, `list-duplicate-property`, `list-malformed`, `list-missing`, `list-non-string-value`, `list-non-string-mapping`, `list-duplicate-id`, `list-empty-wildcard-head`, `list-double-wildcard`, `list-indexed-wildcard` self-tests; `w01-wires-first`, `w03-entry-invalid-ignored`, `w04-wire-missing-ignored`, `w05-empty-list-ok` pairs |
| Non-chat wire rules are read and routed from the request path | `list-responses-rule` (L4 with `fail-list-responses`, expects `legacy is on the responses deprecated-field list`); `fail-capture-messages` (`/messages` routed, `/models` ignored) |
| Fixture scope includes `bench/scenarios/**/upstream.<wire>.json`; unreadable expected-upstream fixture is a finding with fixed wording | `fail-bench-scenario`, `fail-file-invalid` and `fixture-rules-scoped` self-tests; `w14-no-upstream-name`, `w15-no-bench-tree`, `w16b-file-invalid-swallow` pairs |
| Capture path matching strips the query and routes `/responses` and `/messages` | `fail-capture-mixed` (`/chat/completions?api-version=1`, `/responses`, `/v1/messages`; exact 2 files, 4 counted requests) and `fail-capture-messages`; `w19-query-not-stripped`, `w21-responses-off`, `w22-messages-off` pairs |
| Captures mode scans nested directories and reports an empty or missing directory | `fail-capture-mixed` nested `requests-2.jsonl` (exact 2 files); `fail-capture-empty` and `fail-capture-missing-dir` self-tests; `w23-captures-top-only` and `w24-captures-empty-ok` pairs |
| Missing or non-JSON captured request body is reported | `fail-capture-mixed` line-4/line-5 `DEPRECATED.capture-body` findings and exact four-finding assertion; `w29-body-missing-silent` and `w30-body-invalid-silent` pairs |
| Generative bodies, outer capture records, the rules list and expected-upstream fixtures must be JSON object roots without duplicate properties; key comparison follows product lone-surrogate string semantics; invalid captures are not counted; outer record decode failures are fixed-wording `DEPRECATED.capture-record` and continue; diagnostics never echo property names or parser text; >64-level bodies/fixtures parse under the 1024 limit | `fail-capture-null-body`, `fail-capture-duplicate-key`, `fail-capture-duplicate-record-key`, `fail-capture-secret-diagnostics`, `fail-fixture-duplicate-key`, `fail-fixture-non-object`, `lone-surrogate-key`, `duplicate-lone-surrogate-key`, `capture-lone-surrogate-field`, `deep-json-clean`, `deep-json-deprecated`, `L17`/`L18` self-tests; `fail-capture-mixed` expects 4 counted requests |
| Temp-tree guard CLI copies clear all `git rev-parse --local-env-vars` variables and leave an external `GIT_INDEX_FILE` untouched | `deprecated-field-guard.temp-tree-git-env-isolated` self-test; `SelfTestDeprecatedExtra.clearedGitEnvironment` used by `git init`, `git add --all` and the guard CLI child |
| Empty `bench micro --filter` fails instead of passing; a filter selecting only non-threshold benchmarks passes with both threshold rows skipped | `micro.filter-empty` line; `bench.micro-filter-empty`, `bench.micro-filter-subset`, `bench.micro-filter-no-threshold`, `bench.micro-filter-failed-non-threshold` self-tests and filter pairs |
| `--job dry` skips only allocation thresholds; benchmark failures, missing rows and non-zero benchmark exits still fail | `bench.micro-dry-missing-row`, `bench.micro-dry-failure-propagates`, `bench.micro-short-failure-propagates` self-tests; `BenchMicro.run` non-zero exit branch |
| Negative `BytesAllocatedPerOperation` is rejected | `parseReading` and `bench.micro-parse-report` self-test (`negative rejected=true/true`) |
| Micro entry: S1 through the full plan, one S2 chunk with decoded-string `ValueTextEquals` over escaped content, `[MemoryDiagnoser]`, sources compiled at net10.0 | `JsonStreamRewriterBenchmarks.cs`, `bench/Ghcp.Benchmarks.csproj`, recorded short run, `bench-micro-results.json` |
| Thresholds <= 4 KB per S1 request, <= 256 B per S2 chunk | `PASS micro.s1-request-allocation (424 B <= 4096 B)`, `PASS micro.s2-chunk-allocation (0 B <= 256 B)`, `bench-micro-results.json` (`424` / `0`), `micro-s1-allocates` pair |
| Each bench run keeps an owner-only per-run export directory and runs under `DotNet.environment` with locked restore | `BenchMicro.run` (`artifacts/bench-micro/<guid>/`, `Repo.createPrivateDirectory`), printed path in `bench-micro-short.txt`, export copied to `bench-micro-results.json` |
| Path skips the rewriter is caught | `micro-skips-rewriter` pair |
| `gate` exit 0, every group pass, non-zero scanned counts | `gate.json` above (`schema_version: 1`, `ok: true`, `partial: []`, 23/23 `PASS`), `deprecated-field-guard-fixture.json`, `deprecated-field-guard-captures.json` |

## Limits

- The allocation thresholds are measured on this host; the `--job short` numbers move with the machine,
  but the contract's limits are order-of-magnitude above the observed 424 B and 0 B.
- PR CI runs `bench micro --job dry`, which reports the allocation numbers without enforcing the
  allocation thresholds (benchmark failures and missing rows still fail), so a regression that only
  shows in steady-state allocations is caught by the recorded `--job short` run, not by CI. This is
  the pre-existing CI shape the contract keeps.
- The guard proves the checked-in fixtures and one host's mock captures are clean; it does not inspect
  a live client's request. `tests/**/Fixtures` copies under `bin/`/`obj/` are excluded so a build output
  cannot be scanned as a fixture.
- Tier-1 linux-x64 and osx-arm64 gate/smoke runs are PR CI's job, not run on this Windows host.
