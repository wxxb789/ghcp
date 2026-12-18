# Goal 0006 evidence - Native Messages passthrough, error dialects and terminal mapping

Branch: `feat/0006`, base `a7a9701b53b060216f95a1e8c55d05a1fa04dd0c` (Goal 0005 merged on `main`).
Host: Windows 11 (win-x64), .NET SDK 11.0.101; Bun 1.4.5; ghc-proxy v0.12.6 at
`a2ace268cae2ffef08ea228d3b350da9bf089b71` (read-only reference at `Q:/repos/ghc-proxy`).
The working tree is the implementation increment; repository mutation-proof logs require a clean
implementation commit, so they are produced by the verification stage after this tree is committed.

## Oracle probes and generators

`probes/README.md` records the exact commands, Bun version, ghc-proxy commit and generator scripts
(all committed text): 86 Anthropic Messages validation fixtures, 72 CopilotMessagesWire request
fixtures (RFC 6902 deltas `legacy-upgrade`), 31 response fixtures (`messages-sse-multiline`),
36 `claude-family.oracle.json` rows (17 ids x catalogs A/B + env + catalog C absent-default),
S3/S4 bench fixtures, and 25 route-level `ErrorDialect` fixtures. The 2026-12-17 Anthropic
Messages API citation for the `output_format` deprecated row and the deferred P-V/P-M fallback are
in the same README.

## Commands and results

| Check | Command | Exit |
|---|---|---|
| Build | `CI=false NuGetAudit=false dotnet fsi build.fsx -- build` | 0 |
| Harness compile | `CI=false NuGetAudit=false dotnet fsi build.fsx -- harness-compile` | 0 |
| Naming guard | `dotnet fsi build.fsx -- naming-guard` | 0, 415 files |
| LOC guard | `dotnet fsi build.fsx -- loc-guard` | 0, 466 files |
| Slice deps guard | `dotnet fsi build.fsx -- slice-deps-guard` | 0 |
| Guard group | `CI=false NuGetAudit=false dotnet fsi build.fsx -- gate --group guards --json` | 0 after fixes |
| CodecTests (JIT) | `dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -c Release -p:RestoreLockedMode=true` | 0, 1186 passed / 0 failed |
| HostTests (JIT) | `dotnet test tests/Ghcp.HostTests/Ghcp.HostTests.csproj -c Release -p:RestoreLockedMode=true` | 0, 412 passed / 0 failed |

### Filtered counts (JIT, Release)

Every command exited 0 with 0 failed.

| Filter | Project | Passed | Minimum |
|---|---|---:|---:|
| `/*/*/CopilotMessagesWire*/*` | `Ghcp.CodecTests` | 76 | 55 |
| `/*/*/CopilotMessagesFrame*/*` | `Ghcp.CodecTests` | 36 | 15 |
| `/*/*/AnthropicMessagesRequestValidator*/*` | `Ghcp.CodecTests` | 94 | 45 |
| `/*/*/MessagesLegacyUpgrade*/*` | `Ghcp.CodecTests` | 12 | 8 |
| `/*/*/MessagesSubagentMarker*/*` | `Ghcp.CodecTests` | 15 | 12 |
| `/*/*/PassthroughDecision*/*` | `Ghcp.CodecTests` | 22 | 12 |
| `/*/*/CopilotModelQuirks*/*` | `Ghcp.CodecTests` | 10 | 6 |
| `/*/*/ClaudeFamilyResolution*/*` | `Ghcp.CodecTests` | 38 | 37 |
| `/*/*/ClaudeFamilyRoutingPin*/*` | `Ghcp.CodecTests` | 36 | 34 |
| `/*/*/ProxyErrorMapping*/*` | `Ghcp.CodecTests` | 19 | 14 |
| `/*/*/ErrorDialect*/*` | `Ghcp.CodecTests` | 29 | 20 |
| `/*/*/MessagesParity*/*` | `Ghcp.HostTests` | 24 | 24 |
| `/*/*/ErrorRoute*/*` | `Ghcp.HostTests` | 26 | 12 |

## ghc-proxy rule -> op -> fixture -> test

| Area | ghc-proxy rule / op | Fixture / scenario | Proof test |
|---|---|---|---|
| A. Route + validation | `anthropic-messages.ts:16-321` zod schema, union best-match, duplicate/invalid UTF-8/Content-Type (`Bad Request` / `Invalid request payload`) | `Fixtures/AnthropicMessagesProtocol/invalid/` (86 cases) | `AnthropicMessagesRequestValidatorTests` (94), Host `MessagesParityTests` validation/400 tests |
| A. Route | `POST /v1/messages` and trailing slash served; `GET`/`PUT` 404 Anthropic dialect; image-only rejected after resolution | `MessagesParityTests` S3/S4, 404, image-only | `MessagesParityTests` (24) |
| B. Decision/model | Native iff `/v1/messages` and format eligibility (`structured_outputs`, quirks, no `strict`/`description`); pending 400; format 400; family mapping on Messages only | `ModelResolution/claude-family.oracle.json` (36 rows) | `ClaudeFamilyResolutionTests` (38), `ClaudeFamilyRoutingPinTests` (36), `CopilotModelQuirksTests` (10), `PassthroughDecisionTests` (22) |
| C. Request ops | op 0 legacy upgrade (`output_format` move/merge/null; current wins), op 0a model write-back, op 1 marker strip/emptied, op 2 adaptive thinking + effort, op 3 thinking filter, op 4 output_config, op 5 sampling, op 6 cache_control projection, op 7 clamp, op 8 citations/search flatten; headers/no defaults/no vision/beta strip/no `anthropic-version` | `Fixtures/CopilotMessagesWire/*` (72 cases) | `CopilotMessagesWireRequestTests` (76), `MessagesLegacyUpgradeTests` (12), `MessagesSubagentMarkerTests` (15), Host `MessagesParityTests` captures/headers |
| C. Engine vocabulary | predicate/producer/transform dispatch outside `JsonRewriteEngine.cs`; unknown members throw; facts-marked set empty | unit inputs | `JsonRewriteUnimplementedTests` (5), `CopilotMessagesWireRequestTests` stream=DOM parity |
| D. Response | non-stream JSON verbatim (`messages-response-bytes`); non-JSON -> 500 Anthropic; `stream:false` + SSE -> 500; `stream:true` + JSON -> 200 empty SSE response; `fetch-event-stream` field rule + Elysia `sse()` framing (multiline delta) | `Fixtures/CopilotMessagesWire/response/` (31 cases) | `CopilotMessagesFrameWriterTests` (36), Host `MessagesParityTests`, `ErrorRouteTests` |
| E. Errors | full `ProxyErrorKind` list; one terminal mapping (upstream failure status/body/retry-after, timeout 504, connection failure 500, missing bearer, other InvalidOperation generic 500); dialect by `ErrorDialect.ForPath` (one trailing slash normalized), no double wrap; unknown path/wrong method JSON 404 per dialect | `Fixtures/ErrorDialect/` (25 route cases) | `ProxyErrorMappingTests` (19), `ErrorDialectTests` (29), Host `ErrorRouteTests` (26) |
| F. Bench | S3 non-stream 200 KB / S4 stream 200 events; upstream oracle/meta; `stage: pre-parity` | `bench/scenarios/s3`, `s4`, `scenarios.json` | `MessagesParityTests` S3/S4 capture/byte checks, smoke S3/S4 |
| G. Guard stacking | 0005b not merged -> Messages list `messages: ["output_format"]` and Messages fixture scan added to `goals/0005b-deprecated-field-guard-bench-micro.md`; no Messages expected fixture/capture carries `output_format` | grep + fixture check | `CopilotMessagesWireRequestTests` fixture integrity, `git grep` checks |

## Greps (all 0 matches over the working tree)

- `gpt-5|gpt5` in `src` excluding `Features/GhcpConfiguration/`.
- `"output_format"` literal in `CopilotMessagesWire`/`AnthropicMessagesProtocol` except
  `LegacyOutputFormatKey =`.
- `anthropic-version` in `CopilotMessagesWire` and `UpstreamDispatch`.
- `OperatingSystem.Is|RuntimeInformation` in `CopilotMessagesWire`, `AnthropicMessagesProtocol`,
  `Messages`, `Kernel/ProxyErrors`, `Kernel/ErrorDialect`.
- `"claude-(opus|sonnet|haiku)-"` in `src` except `ClaudeFamilyTable.cs`.

## Smoke and native-AOT

Full gate: `CI=false NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx -- gate --json`
exited 0 with every check PASS: build, format, harness-compile (SDK 11.0.101, ref pack 10.0.16),
all 16 guard checks (loc 466 files, naming 415 files, slice-deps, platform, workflow, filetype,
lockfile, dependency, secret-log, trust 413 files, egress 4 files, evidence-guard 0 findings,
secrets, 307 self-test cases), JIT CodecTests 1186/0 failed, HostTests 412/0 failed, NativeAOT
CodecTests 1186/0 failed (36.08 MB, equal JIT/AOT counts; egress 0 violations), test-egress canary
30 cases/0 failed, and smoke 30 checks PASS on the published win-x64 binaries.

Smoke adds S3/S4 `/v1/messages` checks (canonical captured upstream equals
`s3/upstream.messages.json`, `x-initiator: agent`, no `anthropic-version`/`copilot-vision-request`,
S4 bytes equal `response.sse`) and GET 404 dialect checks (`/v1/messages` Anthropic, `/v1/nope`
OpenAI). The mock catalog's legacy haiku fallback prints `claude-haiku-4.5` and `/models` lists
four entries (tests and smoke updated).

## Residual notes

- Goal 0006c (version adoption after probes P-M/P-V and the three `2026-10-21` request changes) is
  listed in `docs/design.md`; no request action or header is adopted in 0006.
- `POST /v1/messages/count_tokens` remains 404 in the Anthropic dialect (delta
  `messages-count-tokens-pending`) until 0007.
- `deprecated-field-guard` itself lands with 0005b; its Messages list row is recorded there.
- Mutation-proof logs and the goal status/frozen append are verification-stage work after the clean
  commit required by the 0002c log format.
