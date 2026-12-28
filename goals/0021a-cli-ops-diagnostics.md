# 0021a - CLI diagnostics: debug, selfcheck and failed-payload dumps

Status: Ready (2026-12-28, split from 0021 under the 12 h ceiling: ~11.5 h, band 11-12 h, no waiver)

Prerequisite: **0013a, 0013b, 0019, 0019a and 0019b merged** (verified on initial activation base
`3489c1e8`; activation branch merged `79ba81b0`, 2026-12-28, including 0016c). May run in parallel
with the remaining UI goals (0017/0018) and with [0021b](0021b-claude-code-release.md). **0016c is
merged** and provides `tools/Ghcp.ContractExport` (`DashboardContractCommand`),
`.harness/UiContract.fs`, `ui-contract` and `contract/dashboard/*.schema.json`; this goal adds
`CliContractCommand` beside `DashboardContractCommand`, `.harness/CliContract.fs` beside
`UiContract.fs`, and `contract/cli/*.schema.json` without touching dashboard output. If an
implementation merge-base predates 0016c, create the tool CLI-only and leave `ui-contract` to
0016c. 0017 (`ui/`, embedded dashboard manifest) is **not** a prerequisite: the dashboard integrity
probe passes when no `dashboard/manifest.json` resource is embedded and verifies it when present.

Activation: full contract below; the former provisional 0021 was split at the diagnostic/release
seam (0021a = `debug`, `selfcheck`, failed-payload dumps; 0021b = `start --claude-code` and release
distribution). Each half is <= 12 h and standalone. This activation PR creates this file, adds
[0021b](0021b-claude-code-release.md), replaces the 0021 goal-table row and updates the design rows,
parity tags and slice map; no product code.

Design: [parity-matrix](../docs/design/parity-matrix.md) rows `debug [--json]`, `selfcheck [--json]`,
`--dump-failed-payloads/-D` / `DUMP_FAILED_PAYLOADS`; [security](../docs/design/security.md)
(dump file owner-only, no token/prompt logging, debug/selfcheck token-free);
[harness-and-ci](../docs/design/harness-and-ci.md) (`cli-contract`, R-COUNTS, mutation evidence);
[slice-map](../docs/design/slice-map.md) (`DebugCommand`, `SelfcheckCommand`, `FailedPayloadDump`);
[aot-and-dependencies](../docs/design/aot-and-dependencies.md) (embedded UI manifest, no new package);
[design.md](../docs/design.md) decisions 7, 11, 15, 17 and D19/item 78.

Pinned reference: ghc-proxy `ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f` (short `ee0b3d56`, clean
checkout at `Q:/.tools/temp/ghc-proxy-ee0b3d56`, verified 2026-12-28). Behavioural reference only;
never port it line by line.

## Why

ghc-proxy exposes three operator diagnostics that ghcp does not: `debug [--json]` reports version,
runtime, paths and credential state; `selfcheck [--json]` probes the shipped bundle for tokenizer
and runtime regressions; `start --dump-failed-payloads/-D` (or `DUMP_FAILED_PAYLOADS`) writes an
upstream Responses 400 payload to `<app dir>/dumps/400-<timestamp>.json` so users can report bad
requests without a debugger. On `main` `3489c1e8` the CLI registers only `start`, `auth`,
`check-usage`, `import-ghc-proxy` and `m365` (`GhcpCli.cs:48-56`); there is no
`DebugCommand`/`SelfcheckCommand`/`FailedPayloadDump` slice, no dump option, and no checked-in JSON
Schema for CLI output. This goal adds them without touching the `start --claude-code` surface or
release packaging (0021b).

## Starting point (verified on `origin/main` `79ba81b0`, 2026-12-28)

All anchors are **base-relative**: re-verify them on the actual implementation merge-base; later
merges may shift line numbers. No new symbol in this goal exists on `79ba81b0`.

- **CLI root.** `GhcpCli.InvokeAsync` builds one `RootCommand`, registers subcommands
  (`GhcpCli.cs:48-56`), maps every parse error to stderr + exit 2 (`:58-67`), and invokes with
  `ProcessTerminationTimeout` (`:69-76`). Exit 2 is the usage-error convention (`cli-usage-exit`).
- **Platform environment / app dir.** `PlatformRegistration.AddGhcpPlatform`
  (`PlatformRegistration.cs:19-82`) registers `IPlatformEnvironment`, `IAppDataLocation`,
  `IOwnerOnlyFileStore`, `ICredentialProtector` and `IProcessLiveness`. `IAppDataLocation`
  (`IAppDataLocation.cs:3-8`) resolves `<app dir>`; `AccountManagementPaths.FromAppDirectory`
  (`AccountManagementPaths.cs:5-15`) gives `config.json` and `credentials.json` paths.
  `IOwnerOnlyFileStore` (`IOwnerOnlyFileStore.cs:3-14`) has `EnsureDirectory`,
  `WriteAtomicallyAsync`, `DeleteIfExistsAsync`; `UnixOwnerOnlyFileStore` sets 0700 directories and
  0600 files (`UnixOwnerOnlyFileStore.cs:11-14,24-47,97-130`).
- **Config and credential state.** `GhcpOptionsResolver.ResolveAsync`
  (`GhcpOptionsResolver.cs:16-96`) merges CLI > env > config > default and exposes `GhcpOptions`
  (`GhcpOptions.cs:6-57`, with `Sourced<T>` values and `File`); invalid ordinary keys warn and use
  defaults, hard-fail keys throw `GhcpConfigurationException`/`GhcpUsageException`.
  `GhcpOptionsDump.Write` (`GhcpOptionsDump.cs:14-55`) is the `--verbose` dump (allowlisted fields,
  `<set>`/`<unset>`, `<redacted>`). `GitHubTokenStore.ReadAsync`
  (`GitHubTokenStore.cs:39-55`) returns `GitHubCredentialSnapshot?` or throws
  `GitHubTokenStoreException` without logging token values; `GitHubCredentialSnapshot`
  (`GitHubCredentialSnapshot.cs:3-7`) maps accounts to `GitHubStoredCredential`.
- **M365 status.** `M365BrokerCredential` (`M365BrokerCredential.cs:12-125`) owns the broker chain;
  `StatusAsync` (`:124-125`) returns `IReadOnlyList<M365BackendStatus>` in configured order;
  `LastServingBackend` (`:42`) is rule 7; `GetInstallState` (`:107`) delegates to the chain.
  `M365BrokerChain.StatusAsync` (`M365BrokerChain.cs:22-37`) reports each backend's availability
  and install state; `M365BrokerChain.GetInstallState` (`:64-67`) returns the first
  non-`NotApplicable` backend state. `M365BackendStatus` (`M365BackendStatus.cs:5`) is
  `(Backend, Availability, Cause, InstallState)`. `M365BrokerOptions` (`M365BrokerOptions.cs:3-36`)
  defaults `AuthBackends` to `["winrt", "msal"]` and validates only those two lowercase names.
  `M365BackendInstallState` (`M365BackendInstallState.cs:3-7`) carries
  `(Kind, Path, Version, Verified, Cause)`; `M365InstallKind` is
  `NotApplicable|NotInstalled|Installing|Installed|Failed`; `M365AvailabilityKind` is
  `Ready|Installable|Unavailable`. `IM365TokenBroker` (`IM365TokenBroker.cs:3-21`) has
  `GetInstallState` and `InstallAsync` but no read-only on-disk verification and no pinned-version
  member. `MsalRuntimeProvisioner.GetInstallState` (`MsalRuntimeProvisioner.cs:91-113`) reports
  `NotInstalled` until a load/install has run; the pinned final path is
  `native/msalruntime/<version>/<rid>/msalruntime.dll` (`MsalRuntimeProvisioner.cs:83-89`).
  `MsalRuntimeLoader.VerifyFile` (`MsalRuntimeLoader.cs:182-211`) opens one held handle, checks
  pinned length + SHA-256 (`VerifyHash`, `:584-610`) and Authenticode (`VerifyHandle`, `:541-545`)
  with default cache-only revocation (`AuthenticodeVerifier.FlagsFor`, `:36-45`); loading is a
  separate `Load` call, so `load:false, readOnly:true` verifies without loading. `MsalRuntimePins`
  (`MsalRuntimePins.cs:5-33`) pins version `0.20.7` and per-RID file hashes.
  `MsalRuntimeProvisioner.ColdProbe.cs:25-113` is the existing loaded self-check; it is **not**
  reused for the read-only installed-runtime probe.
- **Tokenizer.** `TokenizerBackend` (`TokenizerBackend.cs:16-100`) lazily loads `o200k_base` and
  `cl100k_base` rank data from `Microsoft.ML.Tokenizers.Data.*`; `TokenCounter.Count`
  (`TokenCounter.cs:40-70`) counts a Chat body with `RequestedEncoding` (`TokenCountParameters`,
  `TokenCountParameters.cs:10-26`). `SelectEncoding` maps `p50k_*`/`r50k_base` to `o200k_base`
  with `Recorded=true`; ghcp ships only the two encodings (`aot-and-dependencies.md` tokenizer row).
- **Error envelopes / payload validation.** `ProxyErrorBody.Encode` (`ProxyErrorBody.cs:93-113`)
  emits `{error:{message,type,...}}`; `WriteAnthropic` (`:26-31`) emits
  `{type:"error",error:{...}}`; `ErrorDialect.ForPath` (`ErrorDialect.cs:7-17`) chooses the dialect
  by path; `ProxyErrorMapping.Map` (`ProxyErrorMapping.cs:21-82`) is the terminal mapping.
  `OpenAiChatRequestValidator.Validate` (`OpenAiChatRequestValidator.cs:24`),
  `OpenAiResponsesRequestValidator.Validate` (`OpenAiResponsesRequestValidator.cs:56`) and
  `AnthropicMessagesRequestValidator.Validate` (`AnthropicMessagesRequestValidator.cs:38`) are the
  three inbound validators.
- **Dispatch and Responses failures.** `UpstreamDispatcher.SendAsync`
  (`UpstreamDispatcher.cs:97-142`) dispatches; retryable status handling and terminal
  `UpstreamFailureException.FromResponseAsync` are at `:330-410`; `UpstreamAttempt`
  (`UpstreamAttempt.cs:6-21`) carries retry class, recovery, timeout and `DefaultError`.
  `UpstreamFailureException` (`UpstreamFailureException.cs:16-82,211`) keeps `StatusCode`, `Body`,
  `RawBody`, `RetryAfter`; `FromResponseAsync` reads and normalizes the error body. In
  `GenerativePipelineRunner`, constructor (`GenerativePipelineRunner.cs:50-72`),
  `ExecuteWithLeaseAsync` (`:147-319`) captures
  the runtime, prepares the plan, and dispatches through `DispatchAsync` (`:350-375`) calling
  `UpstreamDispatcher.SendAsync`; `GenerationPlan` (`:413-424`) carries `Selection`, `DefaultError`
  and output; the native Responses plan is the passthrough branch at
  `GenerativePipelineRunner.Planning.cs:306-328`; the Responses -> Chat bridge is `:255-279` and
  Responses -> Messages is `:281-305`; `DefaultError` for Responses is
  `"Failed to create responses"` (`GenerativePipelineRunner.Planning.cs:323,403`). `ClientProtocol.OpenAiResponses` and
  `UpstreamWire.CopilotResponses` are the native Responses pair; the bridge cells use
  `UpstreamWire.CopilotChat` / `CopilotMessages`.
- **Start options and dump flag absence.** `StartCommand` builds its CLI options/action at
  `StartCommand.cs:40-178` and `:180-215`, resolves `GhcpOptions` at `:236-343` and maps runtime
  options at `:482-535`;
  `StartCommandOptions` (`StartCommandOptions.cs:6-59`) has no `DumpFailedPayloads`;
  `GhcpRuntimeOptions` (`GhcpRuntimeOptions.cs:31-135`) and `GhcpOptions` have no dump field;
  `GhcpEnvironment` (`GhcpEnvironment.cs:3-22`) has no `DUMP_FAILED_PAYLOADS`;
  `GhcpOptionInputs` (`GhcpOptionInputs.cs:4-39`) has no dump input. `GhcpConfigKeyRegistry` has no
  dump key (CLI + env only, reference parity).
- **Harness and schemas.** 0016c (merged via `79ba81b0`) provides `tools/Ghcp.ContractExport`
  (`Program.Main` calls `DashboardContractCommand.Run(args)`), `.harness/UiContract.fs`
  (`ui-contract [--check] [--dir <path>]`, Release `--no-restore`, byte-for-byte compare) and
  `contract/dashboard/*.schema.json`. There is no `CliContractCommand`, no `CliContract.fs`, no
  `cli-contract` command and no `contract/cli/` directory. This goal follows the same pattern.
- **Docs (base `79ba81b0`; this activation updates the tags/rows).** `parity-matrix.md:160`
  (`debug`), `:161` (`selfcheck`), `:156` (dump row with the provisional shape
  `{payload, status, message}`), `:142` (env list); `slice-map.md:169-170` already lists
  `DebugCommand`, `SelfcheckCommand`, `FailedPayloadDump`; the dependency table already lists
  `DebugCommand`/`SelfcheckCommand` -> `M365BrokerCredential`; `security.md:177-180` describes the
  dump; `aot-and-dependencies.md:13` (embedded UI manifest) and `:205-209` (notices/release text).

## Reference map (ghc-proxy `ee0b3d56` -> ghcp landing)

| Reference | Behaviour to match / adapt | ghcp landing |
|---|---|---|
| `src/debug.ts:12-130` | `DebugInfo`: version, runtime `{name,version,platform,arch}`, paths `{APP_DIR, CONFIG_PATH, CONFIG_MIGRATION_BACKUP_PATH, CREDENTIALS_PATH}`, `configExists` (regular file with non-whitespace), `credentialError?`, `credentialMigrationPending`, `tokenExists`, `gheDomain?`; `--json` pretty JSON; plain labelled output. | `DebugCommand` slice; ghcp adaptation below (runtime `{name:"ghcp",version,rid}`, no migration backup key, `credentialMigrationPending: false`, added `m365` block). |
| `src/selfcheck.ts:38-177` | `probes` (encoding, ok, tokenCount?, error?), `runtimeProbes` (name, ok, error?), `failedCount`, `ok`; tokenizer probes on a non-empty probe string must return > 0 tokens; JSON shape identical; exit 1 when any probe fails; plain `[ok ]`/`[FAIL]` list and `PASS|FAIL — n/m probes passed`. | `SelfcheckCommand` slice; two encodings (`o200k_base`, `cl100k_base`) and seven runtime probes, named below. |
| `src/selfcheck/http-probes.ts:20-80` | server lifecycle, HTTP error response, protocol payload probes. | `server-lifecycle-contract`, `http-error-response-contract`, `protocol-payload-contract`. |
| `src/selfcheck/queue-probes.ts:28-113,145-179` | connection classification (DNS/refused, timeout disqualified), caller cancellation. | `connection-error-classification`, `caller-cancellation`. |
| `src/selfcheck/account-dashboard-probes.ts:241-272`, `src/selfcheck.ts:30` (`dashboard-bundle-contract`) | embedded dashboard bundle integrity. | `dashboard-bundle-integrity` (hash + manifest completeness; passes when no UI is embedded). |
| `src/start.ts:597-605,726-731`; `src/routes/responses/strategy.ts:136-140,175-201`; `src/routes/responses/handler.ts:52-55,257-268`; `src/pipeline/runner.ts:113,285-286,308`; `src/transform/responses-upstream.ts:33-58` | `--dump-failed-payloads`/`-D` or env `DUMP_FAILED_PAYLOADS` (`1` or case-insensitive `true`); only a Responses upstream 400 dumps; `dumpFailedPayload(payload, error)` receives `ctx.payload`, the **shaped upstream request payload after `afterIngest`/`afterTransform`** (emulator `upstreamPayload`, fallback target `model`, `store=false` + input filtering, `shapeResponsesUpstreamPayload` parameter/output-token shaping, reasoning-effort clamp; `strategy.ts:138`), not the raw client body; file `<app dir>/dumps/400-<iso-with-colon/dot-to-dash>.json`; shape `{timestamp, error:{status,message}, payload}` (2-space JSON); newest 20 kept by filename; failures silent. | `FailedPayloadDump` slice + dispatcher/pipeline hook; dumps `UpstreamAttempt.Body` at the terminal throw; best-effort with a sanitized warning line (no payload). |
| `tests/responses-input-sanitization.test.ts:57,334-402` | Dump shape and pruning fixtures. | Dump oracle fixture (no token/header). |

**Reference shape correction.** The provisional 0021 and the old parity row said the dump contains
`{payload, status, message}`. The pinned reference (`strategy.ts:185-189` and
`tests/responses-input-sanitization.test.ts:57,77-78`) writes:

```json
{
  "timestamp": "2026-12-28T12:34:56.789Z",
  "error": { "status": 400, "message": "<error.message>" },
  "payload": { "...": "the shaped upstream request payload sent to Copilot" }
}
```

ghcp writes exactly that shape; this contract and the parity row replace the provisional wording.
**Payload source.** The reference passes `ctx.payload` to `dumpFailedPayload` (`strategy.ts:138`):
the mutable payload after `runPipeline` ingest (`runner.ts:113`), model-target override
(`runner.ts:285-286`), `afterTransform` (`handler.ts:257-268`; `responses-upstream.ts:33-58`) and
`buildStrategyContext` (`runner.ts:308`). In ghcp the equivalent body is `UpstreamAttempt.Body`,
the exact shaped bytes handed to the dispatcher after plan ops (model target, `store=false`,
input filtering, parameter/output-token shaping, emulator preparation); the dump uses those bytes,
never the raw client request bytes.

## Scope

### A. `DebugCommand` (`src/Ghcp/Features/DebugCommand/`)

- Root subcommand `debug [--json]` (description `Print debug information about the application`).
  Only `--json` (boolean, default false); unknown flags/args exit 2; `--help` exits 0. Registered in
  `GhcpCli.cs` after existing subcommands. `GhcpCli.InvokeAsync` gains overrides/seams only if
  needed for tests (file store, app dir, platform env, time provider, owner-only store); existing
  subcommands and their outputs stay unchanged.
- Handler resolves `<app dir>` via `IAppDataLocation`, paths via
  `AccountManagementPaths.FromAppDirectory` (`config.json`, `credentials.json`), and the effective
  options via `GhcpOptionsResolver.ResolveAsync` with empty inputs (no CLI flags/env/config
  fallbacks beyond the normal env + config + defaults). Invalid hard-fail config -> stderr
  `ghcp: <message>` and exit 1, stdout empty; ordinary invalid keys warn on stderr and proceed.
  No mutations of config/credentials; `IOwnerOnlyFileStore` repair warnings go to stderr
  (`ghcp: warning: ...`).
- `configExists`: true iff `config.json` exists, is a regular file, and contains non-whitespace
  UTF-8 text (reference `checkConfigExists`); read-only, IO/decoding failures -> false.
- Credential state: read `credentials.json` via `GitHubTokenStore.ReadAsync` with a warning sink;
  `tokenExists` is true iff a snapshot exists and the active account has a non-empty stored token.
  `credentialError` is present only when the file exists but cannot be parsed/decoded/decrypted;
  it is a bounded (<= 400 chars) sanitized category/message and **never** contains token text or
  ciphertext: `GitHubTokenStoreException` -> its message; decryption failure -> `"credential could
  not be decrypted"`; IO failure -> `"credential file could not be read"`; anything else ->
  `"credential could not be read"`. `credentialMigrationPending` is always `false` (ghcp has no
  ghc-proxy migration backup state).
- `gheDomain`: from the resolved config file (`gheDomain`) when non-null; omitted when null.
- `m365` block (new; no token ever):
  - Build options via `M365TargetConfiguration.BrokerOptionsFor` /
    `M365BrokerCredential` (default options when no M365 config) and resolve
    `M365BrokerCredential` from a platform service provider (same registration as `StartCommand`
    and `M365Command`; no sign-in, no install, no network).
  - `configuredOrder`: `M365BrokerOptions.AuthBackends` in configured order (default
    `["winrt","msal"]`).
  - `backends`: one entry per configured backend in `configuredOrder`: `name`, `availability`
    (`ready|installable|unavailable` from `M365BackendStatus.Availability`), `cause` (nullable,
    already bounded by the chain), `pinnedVersion` (nullable; new
    `IM365TokenBroker.PinnedVersion`: `null` for winrt/unsupported, `"0.20.7"` for msal), and
    `install {kind, path, version, verified, cause}` where `kind` is
    `notApplicable|notInstalled|installing|installed|failed` (camelCase of `M365InstallKind`).
  - `install` comes from the new read-only `M365BrokerCredential.VerifyInstalledAsync` (section B):
    it reports an on-disk installed msalruntime as `installed` with `verified` true/false without
    loading it; non-Windows/not-installed stays `notApplicable`/`notInstalled`. The probe must not
    trigger a download or call `Startup`/`LoadLibraryEx`.
  - `lastServingBackend`: `M365BrokerCredential.LastServingBackend` or `null` in a fresh process
    (no token acquisition in debug).
- JSON (`--json`): exact property order and 2-space indented UTF-8 no-BOM with a trailing `\n`:
  `version`, `runtime {name:"ghcp", version, rid}`, `paths {APP_DIR, CONFIG_PATH,
  CREDENTIALS_PATH}`, `configExists`, then optional `credentialError`, `credentialMigrationPending`,
  `tokenExists`, optional `gheDomain`, `m365 {configuredOrder, lastServingBackend, backends}`.
  `version` is `GhcpVersion.Informational`; `runtime.version` is the same value; `runtime.rid` is
  `RuntimeInformation.RuntimeIdentifier`. `credentialError` and `gheDomain` are omitted when null;
  `lastServingBackend` and M365 fields are present with `null` when absent. Serializer is a
  source-generated `DebugInfoJsonContext` (STJ source generation only; no reflection).
- Plain output (no `--json`), stdout, trailing newline:

```text
ghcp debug

Version: <version>
Runtime: ghcp <version> (<rid>)

Paths:
- APP_DIR: <path>
- CONFIG_PATH: <path>
- CREDENTIALS_PATH: <path>

Config exists: Yes|No
Token exists: Yes|No
Credential migration pending: No
Credential error: <error|none>
GHE Domain: <domain|none>

M365:
- configured order: <name, name>
- last serving backend: <name|none>
- <name>: availability=<ready|installable|unavailable>, pinned=<version|none>, install=<kind>[/verified=<true|false>][, installCause=<cause>], cause=<cause|none>
```

- Files (one top-level type per file): `DebugCommand.cs` (CLI command), `DebugCommandHandler.cs`
  (composition + state), `DebugInfo.cs` / `DebugInfoJsonContext.cs` (DTOs + STJ context),
  `DebugCommandWriter.cs` (plain/JSON output). Slice dependencies:
  `DebugCommand -> GhcpConfiguration, GitHubTokenStore, AccountRegistry, M365Target,
  M365BrokerCredential` (plus existing `Any -> Platform`). `DebugCommand` must not reference
  `StartCommand`/`Hosting`.

### B. `SelfcheckCommand` (`src/Ghcp/Features/SelfcheckCommand/`)

- Root subcommand `selfcheck [--json]` (description `Probe the packaged bundle for tokenizer and
  runtime regressions.`), exit 0 when all probes pass, exit 1 when `failedCount > 0` (JSON still
  printed on stdout), exit 2 on usage errors, exit 0 `--help`. No other flags.
- JSON shape identical to reference (`selfcheck.ts:40-46,119-166`), 2-space indented UTF-8 no-BOM
  with trailing `\n`:

```json
{
  "ok": false,
  "probes": [
    { "encoding": "o200k_base", "ok": true, "tokenCount": 12 },
    { "encoding": "cl100k_base", "ok": true, "tokenCount": 13 }
  ],
  "runtimeProbes": [
    { "name": "server-lifecycle-contract", "ok": true },
    { "name": "m365-installed-runtime-contract", "ok": false, "error": "msal: ..." }
  ],
  "failedCount": 1
}
```

  - `probes` has exactly two entries in order `o200k_base`, `cl100k_base`; `tokenCount` is present
    only when `ok`; `error` (bounded <= 400 chars, non-empty) only when failed. Token probe counts
    the fixed non-empty message `ghcp selfcheck: probe text for tokenizer chunk load` through
    `TokenCounter.Count` with `RequestedEncoding=<encoding>` on a minimal Chat body
    `{"model":"gpt-4o","messages":[{"role":"user","content":"..."}]}`; `tokenCount =
    result.InputTokens` (whole-request input count) and **must be > 0** (zero tokens on non-empty
    input is a failure, catching trimmed rank data). No other encodings are probed (ghcp maps
    `p50k_*`/`r50k_base` to `o200k_base`; `cl100k_base` and `o200k_base` are the only shipped
    tokenizers).
  - `runtimeProbes` has exactly seven entries in this order: `server-lifecycle-contract`,
    `http-error-response-contract`, `protocol-payload-contract`,
    `connection-error-classification`, `caller-cancellation`, `dashboard-bundle-integrity`,
    `m365-installed-runtime-contract`. Each `{name, ok}` plus `error` only on failure; execution is
    sequential in this order and a probe failure never prevents later probes from running.
  - `ok = failedCount == 0`; `failedCount = count(!ok)` over `probes` + `runtimeProbes`; serializer
    is source-generated (`SelfcheckJsonContext`).
- Probe semantics:
  1. `server-lifecycle-contract`: builds a minimal Kestrel app
     (`WebApplication.CreateSlimBuilder`, `UseUrls("http://127.0.0.1:0")`), maps one `GET
     /selfcheck` returning 200 `ok`, starts, discovers the bound loopback address from
     `IServerAddressesFeature`, sends one loopback `HttpClient` GET, asserts 200 and body `ok`,
     stops and disposes in `finally` (no listener left). Failure reports the stage (start,
     address, request, status/body, stop). Loopback only (0002b egress allowed).
  2. `http-error-response-contract`: encodes a 400 `ProxyError` (`message`, `type`, `param`,
     `code`, one detail) with `ProxyErrorBody.Encode` for an OpenAI path and with the Anthropic
     envelope for `/v1/messages` (`ErrorDialect.ForPath`); parses the bytes with `JsonDocument` and
     asserts the exact envelope keys (`error.message/type/param/code/details[0].path/message` and
     the Anthropic `type:"error"` wrapper) and that `ProxyErrorMapping.Map` on a failure built by
     `UpstreamFailureException.FromResponseAsync` over an in-memory `HttpResponseMessage`
     (the exception constructor is private, `UpstreamFailureException.cs:18`) keeps
     status/RetryAfter. Failure message names the first mismatched path. No network or sockets.
  3. `protocol-payload-contract`: validates one minimal valid request and one invalid request with
     each of `OpenAiChatRequestValidator`, `OpenAiResponsesRequestValidator` and
     `AnthropicMessagesRequestValidator` (`OpenAiChatRequestValidator.cs:24`,
     `OpenAiResponsesRequestValidator.cs:56`, `AnthropicMessagesRequestValidator.cs:38`): valid
     minimal JSON with `application/json` succeeds; malformed JSON returns a validation failure
     (not success). Failure names the protocol and phase.
  4. `connection-error-classification`: uses `ConnectionEstablishmentClassifier.Classify`
     (`ConnectionEstablishmentClassifier.cs:7-66`) on synthetic exceptions: `SocketException(
     HostNotFound)` -> `"dns"`; `SocketException(ConnectionRefused)` -> `"connection-refused"`;
     `SocketException(TimedOut)` and `TimeoutException` -> `null` (disqualified, not classified);
     nested `AggregateException`/inner exceptions walk to the first non-disqualified result.
  5. `caller-cancellation`: cancels a `CancellationTokenSource`, constructs
     `UpstreamTimeoutPolicy(TimeProvider.System, TimeSpan.FromSeconds(30), cts.Token)` (internal
     seam), asserts `policy.Token.IsCancellationRequested`, `cts.Token.ThrowIfCancellationRequested`
     throws `OperationCanceledException`, and disposes the policy. No timers wait.
  6. `dashboard-bundle-integrity`: inspects the `Ghcp` assembly's `dashboard/` manifest resources.
     If no `dashboard/manifest.json` resource exists (no UI embedded on this build, e.g. before
     0017) -> ok. If present: parse the 0017 manifest through source-generated STJ (malformed ->
     fail), verify every manifest file has an embedded `dashboard/...` resource with matching
     SHA-256, every embedded file resource (other than `dashboard/manifest.json`) is listed, and
     no listed path escapes `dashboard/`; mismatch/missing/unlisted/duplicate -> fail naming the
     relative resource path (never file content). The verification is a pure helper over
     `(manifestJson, resourceNames, resourceBytes)` so tests cover it without embedding resources.
  7. `m365-installed-runtime-contract`: resolves the platform's `IM365TokenBroker`s in configured
     order through `M365BrokerCredential` (default options; read-only) and calls the new
     `M365BrokerCredential.VerifyInstalledAsync` (below). Non-Windows (`UnsupportedM365TokenBroker`)
     and Windows not-installed (`NotInstalled`/`NotApplicable`) -> ok (never downloads). If a
     backend reports `Installed` with `Verified != true` or `Kind == Failed`, the probe fails with
     `"<backend>: <cause>"` (bounded). It never calls `InstallAsync`, `GetBearerAsync`,
     `TokenAsync`, `MsalRuntimeNative.Startup`, `LoadLibraryEx`, or `MsalRuntimeProvisioner.ColdProbe`.
- Read-only installed-runtime seam (Platform, owned by this goal):
  - `IM365TokenBroker` gains `string? PinnedVersion { get; }` and
    `ValueTask<M365BackendInstallState> VerifyInstalledAsync(CancellationToken cancellationToken)`.
    `WinRtM365TokenBroker` and `UnsupportedM365TokenBroker`: `PinnedVersion` null,
    `VerifyInstalledAsync` returns `GetInstallState()` (`NotApplicable`).
    `MsalRuntimeM365TokenBroker`: `PinnedVersion => MsalRuntimePins.Version`; verify inspects the
    pinned final path (`native/msalruntime/<pinned>/<rid>/msalruntime.dll`): absent ->
    `NotInstalled`; present -> verify through a read-only `MsalRuntimeLoader.VerifyFile(path, pin,
    load:false, readOnly:true, cancellationToken)` (pinned length+SHA-256+Authenticode cache-only;
    no `Load`, no `Startup`, no handle disclosure), returning `Installed(path, PinnedVersion,
    Verified:true)` or `Installed(path, PinnedVersion, Verified:false, Cause:<bounded>)` on
    hash/signature/path error; cancellation propagates. It must not mutate or remove the file
    (`removeRejected:false`).
  - `M365BrokerChain.VerifyInstalledAsync(ct)` / `M365BrokerCredential.VerifyInstalledAsync(ct)`
    return `IReadOnlyList<M365BackendInstallState>` in configured order, one per backend.
  - `M365BackendStatus` gains nullable `PinnedVersion` (trailing optional parameter) populated in
    `M365BrokerChain.StatusAsync`; existing callers/tests compile and keep semantics.
  - Slice dependency: `SelfcheckCommand -> MessagesCountTokens, M365BrokerCredential,
    UpstreamRecovery` (plus `Any -> Platform`; `OpenAiChatProtocol`, `OpenAiResponsesProtocol`,
    `AnthropicMessagesProtocol` and `UpstreamDispatch` need
    `SelfcheckCommand -> ...` rows because the `Any -> UpstreamDispatch` row does not cover the
    protocol validators; add `SelfcheckCommand -> OpenAiChatProtocol, OpenAiResponsesProtocol,
    AnthropicMessagesProtocol, UpstreamDispatch`).
- Plain output (no `--json`) to stdout, reference wording adapted to `ghcp`:
  `ghcp selfcheck — tokenizer dynamic-chunk load`, two token lines
  `  [ok ] <encoding> tokens=<n>` / `  [FAIL] <encoding> error=<e>`, a blank line,
  `ghcp runtime probes`, seven lines `  [ok ] <name>` / `  [FAIL] <name> error=<e>`, a blank line,
  and `<PASS|FAIL> — <passed>/<total> probes passed` (matching `selfcheck.ts:136-160`). Exit code
  1 when failed.
- Files: `SelfcheckCommand.cs`, `SelfcheckCommandHandler.cs`, `SelfcheckProbe.cs` (probe result
  record), `SelfcheckProbes.cs` (the seven probes + tokenizer probe), `SelfcheckJsonContext.cs`,
  `SelfcheckCommandWriter.cs`. Tokenizer probes call `TokenizerBackend`/`TokenCounter` directly or
  `TokenCounter.Count` (no HTTP). No new package.

### C. `FailedPayloadDump` (`src/Ghcp/Features/FailedPayloadDump/`) and Responses hook

- Resolution: `--dump-failed-payloads` / `-D` boolean on `start` (default false) and env
  `DUMP_FAILED_PAYLOADS`; true iff CLI flag is true OR env is `"1"` OR env case-insensitive
  `"true"`; every other env value (including unset, `"0"`, `"yes"`) is false. No `config.json`
  key. Add `GhcpEnvironment.DumpFailedPayloads = "DUMP_FAILED_PAYLOADS"`,
  `GhcpOptionInputs.DumpFailedPayloads`, `GhcpOptions.DumpFailedPayloads` (`Sourced<bool>`,
  default false; flag source CommandLine, env source Environment), `GhcpRuntimeOptions` bool,
  `StartCommandOptions.DumpFailedPayloads`, and `GhcpOptionsDump` line `dumpFailedPayloads`
  (`true|false (<source>)`). CLI flag true overrides env false/absent; env true applies when flag
  absent. `GhcpOptionSource` has existing CommandLine/Environment/Default values.
- Trigger: **only** a client `POST /responses` (or `/v1/responses`) request whose selected upstream
  wire is native `UpstreamWire.CopilotResponses` (the Responses passthrough strategy) and whose
  upstream response status is exactly `400`. Responses -> Chat/Messages bridge cells, Chat and
  Messages clients, non-400 failures (401/403/404/413/429/5xx), local errors, cancellations, and
  stream failures after headers do not dump. For each eligible failure, the dump receives the
  **shaped upstream request body actually sent** — `UpstreamAttempt.Body` from the dispatch
  attempt, after inbound decoding, routing/emulator preparation, model-target fallback and plan
  shaping such as `store=false`, input/parameter filters and output-token/reasoning-effort
  clamping — never the raw pre-shaping client body. If the upstream body is absent or does not
  parse as JSON, no dump is written. It also receives the upstream status (400) and the error
  message (`body.error.message` when the upstream response JSON body has a string
  `error.message`; else the dispatcher `DefaultError`, i.e. `"Failed to create responses"`). No
  request headers, auth token, response headers, or model headers are written.
- File: directory `<app dir>/dumps/` ensured via `IOwnerOnlyFileStore.EnsureDirectory` (0700 on
  Unix, owner-only ACL on Windows); filename `400-<timestamp>.json` where timestamp is
  `TimeProvider.GetUtcNow().UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'")` with every `:`
  and `.` replaced by `-` (e.g. `400-2026-12-28T12-34-56-789Z.json`; reference
  `strategy.ts:177-183`). Written via `IOwnerOnlyFileStore.WriteAtomicallyAsync` (0600 file on
  Unix, owner-only on Windows) as 2-space indented UTF-8 no BOM + trailing newline, with property
  order `timestamp`, `error {status, message}`, `payload`: `timestamp` is the raw
  `TimeProvider` UTC timestamp formatted `yyyy-MM-dd'T'HH:mm:ss.fff'Z'` (with colons/dots intact;
  the filename escapes them), `error.status` is `400`, `error.message` is the extracted message,
  and `payload` is the parsed shaped upstream request JSON value from `UpstreamAttempt.Body`
  (preserve numbers/strings/order via `JsonDocument`/writer, no re-serialization through DTOs).
  No headers anywhere.
- Pruning: after each successful write, enumerate `dumps/` files whose name matches
  `^\d{3}-` and ends `.json` (reference `DUMP_FILE_RE = /^\d{3}-/`), sort ordinal by filename
  ascending, and delete oldest until at most 20 remain (newest 20 kept). Delete failures ignored.
  Existing files without the pattern are never touched. Same timestamp collision: overwrite via
  atomic write (last request wins) and prune still bounded.
- Failure handling: dump is best-effort and never changes the response. All dump IO/parse
  exceptions are caught inside the dump service; log a warning through `[LoggerMessage]`
  containing only a sanitized generic reason (never payload, message, path with user info, or
  headers), and continue the upstream error path unchanged. On success log a warning line via the
  same warning sink (`ghcp: warning: Dumped failed /responses payload -> <file>`; reference
  `consola.warn`, adapted to the `ghcp:` prefix; filename only, no payload). No token values.
- Hook placement: `FailedPayloadDumpWriter` is registered by `Hosting` with `IAppDataLocation`,
  `IOwnerOnlyFileStore`, `TimeProvider`, the options bool and a logger. `GenerativePipelineRunner`
  receives it (constructor injection, optional/nullable when not registered) and builds an
  attempt-scoped callback only when `request.Protocol == ClientProtocol.OpenAiResponses &&
  plan.Selection.Decision.Wire == UpstreamWire.CopilotResponses` (the native passthrough branch).
  The callback payload is the new Kernel record
  `src/Ghcp/Kernel/ProxyErrors/UpstreamFailedPayload.cs`:
  `UpstreamFailedPayload(int Status, ReadOnlyMemory<byte> UpstreamBody, string DefaultError)`,
  where `UpstreamBody` is the request body from the dispatch attempt (`UpstreamAttempt.Body`),
  not the response error body.
  `UpstreamAttempt` gains one trailing optional parameter
  `Func<UpstreamFailedPayload, CancellationToken, ValueTask>? OnFailedPayload = null`.
  `UpstreamDispatcher` builds `UpstreamFailedPayload(status, sentBody, defaultError)` from
  `attempt.Body` and awaits `attempt.OnFailedPayload(failure, token)` once, only when the callback
  is non-null and `attempt.Body` is present, immediately before throwing the terminal
  `UpstreamFailureException` (`UpstreamDispatcher.cs:408-412`), after retry/capacity/refresh
  decisions; retried attempts never invoke it and null/absent body is a no-op. Because
  `UpstreamDispatcher.cs` is 799 lines on `79ba81b0`, the terminal-failure block moves to partial
  aspect `UpstreamDispatcher.Failure.cs` to stay under the 800-line ratchet (Section H). The callback
  extracts the error message from the upstream response (string `error.message` from that JSON,
  else `DefaultError`) and parses the shaped upstream request body `UpstreamBody`; absent or
  invalid JSON skips the dump. It awaits
  `FailedPayloadDumpWriter.WriteAsync(upstreamBody, failure, token)` before returning, so Host
  route tests deterministically observe the file when the 400 response completes. The writer
  catches all parse/IO/cancellation errors and logs bounded warnings, so it cannot fail or
  meaningfully delay the response path. `UpstreamBody` is the already-shaped body bytes held by
  the live dispatch attempt (the same `body` passed to `DispatchAsync`,
  `GenerativePipelineRunner.cs:350-375`): no copy is made on success paths, and the writer must
  not retain the memory beyond the awaited callback.
- Files: `FailedPayloadDump.cs` (writer service), `FailedPayloadDumpWriter.cs`
  (payload/error parsing, file naming/shape, prune), `FailedPayloadDump.Log.cs` (source-generated
  warning log); the callback type lives in `Kernel/ProxyErrors/UpstreamFailedPayload.cs`.
  Slice dependencies: `FailedPayloadDump` uses only Platform/Kernel (`Any -> Platform` covers);
  `GenerativePipeline -> FailedPayloadDump` (new row); `UpstreamDispatch` uses only the Kernel
  record/delegate (no feature-slice edge). `Hosting` wires the writer into the runner factory.

### D. CLI/config/hosting integration

- `GhcpCli` registers `DebugCommand.Create(...)` and `SelfcheckCommand.Create(...)` beside the
  existing subcommands; `InvokeAsync` signature stays source-compatible (optional test seams only).
- `StartCommand.Create` adds the `--dump-failed-payloads` option with alias `-D` (boolean, default
  false, description `Dump failed /responses payloads on upstream 400 errors`) and maps it into
  `StartCommandOptions`; `StartCommand.RunAsync` passes it through `GhcpOptionInputs` and
  `GhcpRuntimeOptions`; the pipeline registration uses it to enable the writer. The rest of
  `start` behavior (banner, listen, drain, routes) is unchanged.
- `GhcpOptionsResolver` resolves `DumpFailedPayloads` (CLI > env > default false; env `"1"` or
  case-insensitive `"true"` only) and records its source. `GhcpOptionsDump` prints
  `dumpFailedPayloads=<true|false> (<source>)`. No config key; `GhcpConfigKeyRegistry` unchanged.

### E. Schemas, contract tool and harness command

- `contract/cli/debug.schema.json` and `contract/cli/selfcheck.schema.json` (checked-in JSON
  Schema 2020-12, generated by `tools/Ghcp.ContractExport` using `JsonSchemaExporter` over the
  STJ DTO types `DebugInfo`, `SelfcheckResult` and their nested records/enums). Schemas describe
  exact property names, optional vs required (matching the omitted-when-null rules), enum values
  (`ready|installable|unavailable`, `notApplicable|notInstalled|installing|installed|failed`),
  and `additionalProperties: false`.
- `tools/Ghcp.ContractExport` (exists from 0016c): add `CliContractCommand.cs` (namespace
  `Ghcp.ContractExport`). `Program.Main` dispatches `--cli` (or `cli`) to
  `CliContractCommand.Run`, preserving the existing dashboard invocation
  (`DashboardContractCommand.Run(args)`) as the default/`--dashboard` behavior and keeping
  `contract/dashboard/*.schema.json` byte-identical. `CliContractCommand` runs in Release with
  `--no-restore`, recomputes the two schema bytes, and compares/writes under
  `contract/cli/`; `--check` compares byte-for-byte and fails naming drifted relative paths;
  `--dir <path>` targets another directory. No new package (uses `System.Text.Json.Schema` from
  the shared framework; tool already has `JsonSchemaExporter` reference per
  `aot-and-dependencies.md:27,43`).
- `.harness/CliContract.fs` (new; patterned on merged `.harness/UiContract.fs`): `Cli.fs`
  parses `cli-contract [--check] [--dir <path>]`; invokes `dotnet run --project
  tools/Ghcp.ContractExport/Ghcp.ContractExport.csproj -c Release --no-restore -- --cli ...`;
  `--check` is in the `guards` gate group. `CliUsage.fs` and `HarnessList.fs` include the command.
  `self-test` adds `cli-contract.drift` (a mutated temp schema directory fails `--check` naming the
  relative path) and `cli-contract.clean` (the checked-in directory passes).
- `.harness/Ghcp.Harness.fsproj` and `.harness/All.fsx` compile `CliContract.fs` next to the
  existing `UiContract.fs`, before `SelfTest`/`Cli`; `ui-contract` remains unchanged.
- `CliSchemaContractTests` (Codec) does not reference the exporter tool; it validates the checked-in
  schemas structurally with `JsonDocument` (required/optional/enums/`additionalProperties`),
  validates serialized `DebugInfo`/`SelfcheckResult` sample instances from `DebugInfoJsonContext`/
  `SelfcheckJsonContext` against the schema property rules (small hand-written validator, no new
  package), and checks the schema files are LF UTF-8 no BOM with stable formatting. Generator
  drift is covered by `cli-contract --check` in the guards gate and its self-test cases; Codec
  covers document shape plus serializer round-trip.

### F. Tests, mutations, smoke, fixtures, CI and evidence

#### Scope coverage surfaces

| Surface | Slice / seam owner | Mutation ids | Test classes |
|---|---|---|---|
| `debug [--json]` + plain, config/credential state, M365 read-only block | `DebugCommand`, `M365BrokerCredential` verify seam | d01-d04 | `DebugCommandTests`, `CliSchemaContractTests` |
| `selfcheck [--json]` prompts, 2 tokenizers + 7 runtime probes, exit codes | `SelfcheckCommand` | s01-s05 | `SelfcheckProbeContractTests`, `SelfcheckCommandTests`, `CliSchemaContractTests` |
| `--dump-failed-payloads/-D` + `DUMP_FAILED_PAYLOADS`, Responses native-wire 400 dump shape/prune | `FailedPayloadDump`, `GhcpConfiguration`, `StartCommand`, `GenerativePipeline` hook | f01-f04 | `FailedPayloadDumpTests`, `FailedPayloadDumpRouteTests` |
| `cli-contract [--check] [--dir]` schema export/drift | `CliContractCommand`, `CliContract.fs`, `contract/cli/*.schema.json` | none (generator guard + self-tests `cli-contract.drift`/`cli-contract.clean`) | `CliSchemaContractTests` |

#### Filtered counts (R-COUNTS, exact)

| Project | Class | Cases | Focus |
|---|---|---|---|
| Codec (`tests/Ghcp.CodecTests/`) | `FailedPayloadDumpTests` | 14 | Writer shape, status filter 400 only, filename timestamp escaping, newest-20 prune (25 inputs, lexicographic), ignore non-matching files, collision overwrite, payload/error.message extraction and fallback, parse failure -> skip, IO exception -> no throw, no headers/token in file, owner-only mode/atomic write (fake store), 20/21 boundary + deterministic ordering, `UpstreamFailedPayload` callback semantics, `TimeProvider` timestamps, Unicode/whitespace payload preservation. |
| | `SelfcheckProbeContractTests` | 12 | Token probe >0 gating and error bounding; runtime probe list/order (7 names); failedCount/ok aggregation across token+runtime; JSON shape with failures; error message bound; dashboard manifest absent -> ok; dashboard hash mismatch/unlisted/missing/malformed -> fail; M365 state mapping (notApplicable/notInstalled -> ok; Installed verified true -> ok; verified false/Failed -> fail with backend+cause); error helper preserves first mismatch path; connection classifier outcomes; cancellation policy canceled token; protocol validator valid/invalid matrix. |
| | `CliSchemaContractTests` | 8 | debug schema required/optional/order-insensitive properties; debug schema enum values; selfcheck schema token probe required fields; selfcheck schema runtime probe fields; `additionalProperties:false` at root; sample `DebugInfo` JSON validates against schema rules; sample `SelfcheckResult` JSON validates; schema files are LF UTF-8 no BOM and stable formatting. |
| | `CliOpsThresholdsTests` | 1 | Reads `docs/evidence/0021a-cli-ops-diagnostics/count-thresholds.oracle.json` and `count-thresholds.json` with `JsonDocument` (same pattern as `M365TargetThresholdsTests`; both files are generated by a Bun `parse-count-thresholds.ts` probe from this goal's R-COUNTS table) and asserts each class's threshold equals the listed count and >= contract minimum. Codec does not reference Markdig. |
| | `CliOpsMutationPlanTests` | 1 | Reads `probes/mutation-plan.json` plus each `<id>.json` descriptor/red/green log path (v2 format); checks the 13 ids d01-d04/s01-s05/f01-f04 have unique `(path, line)` pairs and each cited proof test exists; follows `M365TargetMutationPlanTests.cs:16-36`. |
| | `CliOpsProvenanceTests` | 2 | Reference manifest pins `ee0b3d56` clean checkout + oracle file hashes (debug/selfcheck/dump shape); evidence files (goal, smoke names, count thresholds) are present and consistent with the pinned reference. |
| | `CliOpsMatrixCoverageTests` | 2 | Maps parity rows 142/156/160/161 -> slice/test owners; asserts every `Scope coverage surfaces` row names an existing planned test class and mutation id (or the explicit generator-guard exception for `cli-contract`). |
| **Codec total** | **7 classes** | **40** | |
| Host (`tests/Ghcp.HostTests/`) | `DebugCommandTests` | 14 | CLI `debug --json` exit 0 and schema-valid shape; `debug` plain exact lines; unknown arg exit 2/help exit 0; empty/whitespace/absent config -> configExists false vs valid/non-empty true; invalid hard config exit 1 stderr; ordinary invalid key warns and continues; `credentialError` states (missing file no error, malformed -> bounded error, decrypt failure sanitized, no token/ciphertext in output); tokenExists true with stored token and token never printed; `--json` omits null credentialError/gheDomain; gheDomain reported; M365 block default order/backends/pinned/install/availability/cause; M365 configured order reflected; `lastServingBackend` null fresh process; path values use app dir/config/credentials; JSON deterministic indentation/trailing newline/UTF-8 no BOM. |
| | `SelfcheckCommandTests` | 11 | `selfcheck --json` exit 0 real probes, schema-valid shape with 2 token probes >0 and 7 runtime probes ok; `--json` failure exit 1 + shape (failing probe injected via probe seam) and failedCount counts both lists; plain output format + PASS line; failure plain output `[FAIL]` + error; help exit 0; unknown arg exit 2; dashboard manifest absent passes; server-lifecycle probe leaves no listener and reports request result (inject failing route seam); tokenizer zero-token failure turns ok false; M365 verified false failure from injected fake broker; error Bounding/no secret in failure output; probes run in listed order (recorded order seam). |
| | `FailedPayloadDumpRouteTests` | 14 | End-to-end loopback/TestHost: Responses native 400 with flag -> one dump file exact shape `{timestamp,error:{status,message},payload}` and payload equal to the shaped upstream body observed by the mock, no headers; shaping-changes-body case (`store:true` forced to `false` and/or a parameter filter) asserts dumped `payload` equals the upstream request body, not the raw client body; env `DUMP_FAILED_PAYLOADS=1` and `TRUE` enable; env `yes`/`0`/unset do not; flag false with env true dumps; flag true with env false dumps; Chat 400 does not dump; Responses bridge 400 does not dump; non-400 Responses (401/500/429 after retries, 404) does not dump; local validation 400 does not dump; non-JSON upstream 400 body skips dump and response unchanged; upstream 400 error envelope unchanged to client; 25 sequential failures leave newest 20 files; dump disabled writes nothing; dump failure (read-only/failing store seam) still returns upstream 400 unchanged with warning; model/request headers/token absent from dump (header-bearing request); stream request upstream 400 dumps; timestamp filename uses `FakeTimeProvider` fixed UTC; cancellation before response writes nothing. |
| **Host total** | **3 classes** | **39** | |
| **0021a total** | **10 classes** | **79** | 40 Codec + 39 Host |

#### Mutations (13; one physical line per mutation, full red/green TRX logs)

| Id | Mutation (allowed roots only) | Proof test(s) |
|---|---|---|
| d01 | `src/Ghcp/Features/DebugCommand/DebugCommandHandler.cs`: set `tokenExists` false (drop credential snapshot token check) | `Ghcp.HostTests.DebugCommandTests.TokenExistsReportsStoredCredentialAndNeverToken` |
| d02 | `src/Ghcp/Features/DebugCommand/DebugCommandHandler.cs`: order `backends` alphabetically instead of configured order | `Ghcp.HostTests.DebugCommandTests.M365BackendsFollowConfiguredOrder` |
| d03 | `src/Ghcp/Features/DebugCommand/DebugCommandHandler.cs`: `configExists` returns `File.Exists` only (accept empty file) | `Ghcp.HostTests.DebugCommandTests.ConfigExistsRequiresNonWhitespaceRegularFile` |
| d04 | `src/Ghcp/Features/DebugCommand/DebugCommandHandler.cs`: drop `credentialError` reporting (null on failure) | `Ghcp.HostTests.DebugCommandTests.CredentialErrorReportedAndSanitized` |
| s01 | `src/Ghcp/Features/SelfcheckCommand/SelfcheckCommandHandler.cs`: `failedCount` counts token probes only | `Ghcp.HostTests.SelfcheckCommandTests.RuntimeProbeFailureMakesExitOneAndFailedCount` |
| s02 | `src/Ghcp/Features/SelfcheckCommand/SelfcheckProbes.cs`: accept `tokenCount == 0` as ok | `Ghcp.CodecTests.SelfcheckProbeContractTests.TokenProbeZeroTokensFails` |
| s03 | `src/Ghcp/Features/SelfcheckCommand/SelfcheckProbes.cs`: dashboard probe ignores SHA-256 mismatch | `Ghcp.CodecTests.SelfcheckProbeContractTests.DashboardManifestHashMismatchFails` |
| s04 | `src/Ghcp/Features/SelfcheckCommand/SelfcheckProbes.cs`: M365 probe accepts `Installed` with `Verified == false` | `Ghcp.CodecTests.SelfcheckProbeContractTests.M365VerifiedFalseFailsProbe` |
| s05 | `src/Ghcp/Features/SelfcheckCommand/SelfcheckCommandHandler.cs`: `ok` is always true (ignores failures) | `Ghcp.HostTests.SelfcheckCommandTests.JsonShapeMatchesReferenceWithFailures` |
| f01 | `src/Ghcp/Features/FailedPayloadDump/FailedPayloadDumpWriter.cs`: drop the status == 400 check | `Ghcp.CodecTests.FailedPayloadDumpTests.DumpWritesOnlyOnStatusCode400` |
| f02 | `src/Ghcp/Features/FailedPayloadDump/FailedPayloadDumpWriter.cs`: write `{payload,status,message}` provisional shape | `Ghcp.CodecTests.FailedPayloadDumpTests.DumpFileShapeMatchesReference` |
| f03 | `src/Ghcp/Features/FailedPayloadDump/FailedPayloadDumpWriter.cs`: prune to 21 files / keep oldest 20 | `Ghcp.CodecTests.FailedPayloadDumpTests.PruneKeepsNewestTwentyLexicographic` |
| f04 | `src/Ghcp/Features/GenerativePipeline/GenerativePipelineRunner.cs`: pass dump callback for every client/wire | `Ghcp.HostTests.FailedPayloadDumpRouteTests.ChatAndTranslatedResponsesRequestsDoNotDump` |

Each mutation is v2 evidence (0002e/EvidenceGuard): `mutations/<id>.json` is a schema-2 descriptor
`{schema:2, commit:<40-hex>, command:<exact dotnet test ... --report-trx --report-trx-filename <id>.red.trx --results-directory docs/evidence/0021a-cli-ops-diagnostics/mutations>, mutation:{path,line,old,new}, restored:{path,line}}`;
red/green logs are TUnit `.trx` files (`mutations/<id>.red.trx`, `<id>.green.trx`) produced with
`--output detailed` and a class-scoped `--treenode-filter`; proof test names are exact
`Namespace.Class.Method` (append parameter display text character-for-character if
parameterized). The evidence doc's canonical `Mutation proofs` table links the `.trx` files and
cites the proof test in column 3. Red = at least the cited proof fails; green = restored file and
cited proof passes. No v1 `.txt` logs, no trimmed logs. No mutation touches a line outside the
table.

#### Smoke checks (2, recorded in `docs/evidence/0021a-cli-ops-diagnostics.md` expectations)

1. `Goal 0021a debug and selfcheck json` (`SmokeCliOps.fs`): with a temp `GHCP_HOME` (no config,
   no credentials) run the published `ghcp debug --json`; parse stdout as JSON and assert exit 0,
   `version`/`runtime.name=="ghcp"`/`runtime.rid`/`paths.APP_DIR` point at temp dir,
   `configExists==false`, `tokenExists==false`, `credentialMigrationPending==false`, `m365` has
   `configuredOrder==["winrt","msal"]` and two backends with required names/kinds. Run published
   `ghcp selfcheck --json`; assert exit 0, `ok==true`, `failedCount==0`, token encodings
   `["o200k_base","cl100k_base"]` both ok with tokenCount>0, runtime probe names exactly the seven
   listed and all ok. Never asserts a token.
2. `Goal 0021a dump failed responses payload` (`SmokeCliOps.fs`): publish `ghcp`, start it with
   the in-process mock configured to answer `POST /responses` with HTTP 400
   `{"error":{"message":"smoke bad payload","type":"invalid_request_error"}}`, temp `GHCP_HOME`,
   `--dump-failed-payloads`; send one Responses request with a unique JSON payload whose shaping
   changes the body (e.g. `store:true`, plus a marker header); assert client receives the 400
   status/body; find exactly one file `<appDir>/dumps/400-*.json`; parse it and assert keys
   exactly `timestamp`, `error.status==400`, `error.message=="smoke bad payload"`, `payload`
   deep-equals the shaped upstream request body captured by the mock (not the raw sent body);
   assert file bytes
   contain no authorization/header values and no `"headers"` key; stop server. A second scenario
   sends a Chat request that gets 400 and asserts no second dump file (count stays 1). Non-Windows
   smoke checks verify owner-only mode bits (0600 file / 0700 dir) via `File.GetUnixFileMode`;
   Windows checks only presence (ACL owner-only is covered by the platform store tests).

#### Fixtures and probes

- `tests/Ghcp.CodecTests/Fixtures/FailedPayloadDump/` (mirrors slice name): `dump-oracle.json`
  (pinned reference `strategy.ts`/`runner.ts`/`handler.ts` facts: timestamp format, filename regex,
  `MAX_DUMPS=20`, shape keys, payload is `ctx.payload` after ingest/transform; no payload secrets),
  `prune-cases.json` (25 filenames + expected survivors), `shape-cases.json`
  (valid/malformed/non-JSON upstream 400 bodies, headers excluded). Fixture files LF UTF-8.
- `tests/Ghcp.CodecTests/Fixtures/SelfcheckCommand/`: `manifest-valid.json`,
  `manifest-hash-mismatch.json`, `manifest-unlisted-file.json`,
  `manifest-missing-file.json`, `manifest-malformed.json`, `probe-results-oracle.json`
  (expected names/order/failure mapping). No fixture directory outside these is edited.
- `tests/Ghcp.CodecTests/Fixtures/DebugCommand/`: `debug-oracle.json` (reference field map and
  ghcp adaptation table; pinned commit + hashes), `m365-status-cases.json` (availability/install/
  pinned/cause samples). Fixtures are data, not source.
- Reference provenance: `docs/evidence/0021a-cli-ops-diagnostics/probes/` contains
  `generate-ops-oracle.ts` (Bun, reads pinned `src/debug.ts`, `src/selfcheck.ts`,
  `src/routes/responses/strategy.ts`, `tests/responses-input-sanitization.test.ts` from
  `Q:/.tools/temp/ghc-proxy-ee0b3d56` and emits `dump-oracle.json`/`debug-oracle.json` with
  manifest `{commit, clean, files:{path:{sha256}}}`), `cli-schema.manifest.json` listing
  `contract/cli/debug.schema.json` and `selfcheck.schema.json` hashes + exporter pin,
  `parse-count-thresholds.ts` (mdast + GFM; parses this goal's R-COUNTS table into
  `count-thresholds.oracle.json` and `docs/evidence/0021a-cli-ops-diagnostics/count-thresholds.json`),
  `parse-mutation-plan.ts` (parses the mutation table/evidence into `probes/mutation-plan.json`), and
  `check-generators.ts` (reruns the generator twice, validates provenance manifest fields and
  compares bytes). `CliOpsProvenanceTests` verifies the checked-in manifests equal the fixture
  hashes and pin `ee0b3d56`; Codec does not run Bun.
- Evidence layout: `docs/evidence/0021a-cli-ops-diagnostics.md` +
  `docs/evidence/0021a-cli-ops-diagnostics/{count-thresholds.json,smoke-expected.json,
  mutations/<id>.json, mutations/<id>.red.trx, mutations/<id>.green.trx, probes/...}`; the
  canonical `Mutation proofs` table has `Id | Mutation | Test | Red log | Green log | Result`
  columns with relative links `0021a-cli-ops-diagnostics/mutations/<id>.{red,green}.trx`; v2
  descriptor fields and TRX logs follow 0002e/EvidenceGuard (schema 2, commit + command +
  mutation/restored path/line, complete raw output, no trimming markers, one summary per run,
  UTF-8/LF). Goal stem `0021a-cli-ops-diagnostics` is appended to
  `.harness/evidence-frozen.txt` only in the merging PR.

#### CI and base-red

- Add `trx-counts --capture` step for 0021a to `.github/workflows/ci.yml` immediately after the
  last existing capture step on the implementation merge-base (`0019b`/`0019c`/`0016c`/`0016b`
  steps or later), with threshold file
  `docs/evidence/0021a-cli-ops-diagnostics/count-thresholds.json`; no other CI steps change.
- Base-red commands (run on the implementation merge-base, record raw output under
  `artifacts/0021a/base/` and commit the command + exit/assertion summary into the evidence doc):

```text
ghcp debug --json                         # base: unknown command, exit 2
ghcp selfcheck --json                     # base: unknown command, exit 2
ghcp start --dump-failed-payloads ...     # base: unknown option, exit 2 (help shows no -D)
dotnet fsi build.fsx cli-contract --check # base: unknown command, exit 2
dotnet fsi build.fsx self-test --filter cli-contract.drift  # base: no matching case, exit 1
```

  Also confirm zero hits for the new class names / `DebugCommand` / `SelfcheckCommand` /
  `FailedPayloadDump` under `src/` and `tests/` on the base.

## Done when

Run on the implementation merge-base after all edits; every command exits 0 and the focused
thresholds match the table above. Record exact commands, exit codes and outputs in the evidence
doc; CI `.github/workflows/ci.yml` tier-1 capture includes the 0021a threshold file.

```text
dotnet fsi build.fsx gate
dotnet fsi build.fsx test --aot
dotnet fsi build.fsx cli-contract --check
dotnet fsi build.fsx self-test --filter cli-contract.drift
dotnet fsi build.fsx self-test --filter cli-contract.clean
dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj --output detailed -- --treenode-filter "/*/*/FailedPayloadDumpTests/*"
dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj --output detailed -- --treenode-filter "/*/*/SelfcheckProbeContractTests/*"
dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj --output detailed -- --treenode-filter "/*/*/CliSchemaContractTests/*"
dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj --output detailed -- --treenode-filter "/*/*/CliOpsThresholdsTests/*"
dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj --output detailed -- --treenode-filter "/*/*/CliOpsMutationPlanTests/*"
dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj --output detailed -- --treenode-filter "/*/*/CliOpsProvenanceTests/*"
dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj --output detailed -- --treenode-filter "/*/*/CliOpsMatrixCoverageTests/*"
dotnet test tests/Ghcp.HostTests/Ghcp.HostTests.csproj --output detailed -- --treenode-filter "/*/*/DebugCommandTests/*"
dotnet test tests/Ghcp.HostTests/Ghcp.HostTests.csproj --output detailed -- --treenode-filter "/*/*/SelfcheckCommandTests/*"
dotnet test tests/Ghcp.HostTests/Ghcp.HostTests.csproj --output detailed -- --treenode-filter "/*/*/FailedPayloadDumpRouteTests/*"
dotnet fsi build.fsx smoke --rid win-x64
dotnet fsi build.fsx evidence-guard --json
git diff --check
```

(Smoke command names are `Goal 0021a debug and selfcheck json` and `Goal 0021a dump failed
responses payload`; run `smoke --rid <rid>` on each enabled tier-1 RID on its host, matching
0021b. `win-x64` and `linux-x64` are enabled on `3489c1e8`; macOS is disabled in `ci.yml:117` and
is added only if the implementation merge-base enables it. If the local/CI smoke invocation uses
`--rid` as on `main`, adapt to the actual harness CLI on the merge-base without changing the
checks.)

Additional pass conditions:

- Filtered counts: `FailedPayloadDumpTests` 14, `SelfcheckProbeContractTests` 12,
  `CliSchemaContractTests` 8, `CliOpsThresholdsTests` 1, `CliOpsMutationPlanTests` 1,
  `CliOpsProvenanceTests` 2, `CliOpsMatrixCoverageTests` 2 (Codec 40); `DebugCommandTests` 14,
  `SelfcheckCommandTests` 11, `FailedPayloadDumpRouteTests` 14 (Host 39); total 79. All new tests
  carry `[Timeout(10_000)]`; Host test-timeout policy scan and Codec scan are updated with the
  new class names (Section H).
- `debug --json` and `selfcheck --json` validate against the checked-in schemas; `cli-contract
  --check` is green and fails on a drifted temp directory; `debug` contains no token value or
  ciphertext in any test/smoke.
- `selfcheck` passes all nine probes on a clean build with no embedded UI and no M365 install;
  `m365-installed-runtime-contract` uses the read-only verifier (no load/download) and fails on a
  tampered installed file in unit coverage; `dashboard-bundle-integrity` passes with no manifest
  and fails on hash/missing/unlisted/malformed manifest cases.
- Dump: only Responses native-wire upstream 400 writes `<app dir>/dumps/400-<timestamp>.json`,
  shape `{timestamp, error:{status,message}, payload}` where `payload` is the shaped upstream
  request body actually sent (`UpstreamAttempt.Body`), with no headers/tokens, owner-only
  directory/file via `IOwnerOnlyFileStore`, newest 20 retained; env and flag precedence per
  section C; failures never alter client responses.
- `dumpFailedPayloads` appears in `GhcpOptionsDump` and `--verbose`; no config key; no change to
  `GhcpConfigKeyRegistry`.
- `gate` succeeds on the implementation host (all guards, including `naming-guard`, `loc-guard`
  <= 800 new files, `slice-dependency-guard` with the new rows, `scrape-guard`, `evidence-guard`
  with findings `[]`), Codec AOT tests pass, and the evidence doc contains 13 mutation rows
  d01-d04, s01-s05, f01-f04 with matching red/green logs.
- On merge: `Status:` first word `Done` and goal-table cell `Done`; append
  `0021a-cli-ops-diagnostics` to `.harness/evidence-frozen.txt`; PR squash title
  `feat: Goal 0021a ...`.

## Size (honest, no waiver)

**Honest size: 11.5 h, band 11-12 h (<= 12 h ceiling, no waiver).**

| Area | Work | Estimate |
|---|---|---|
| A | `DebugCommand` slice + M365 read-only install verify seam + JSON/plain writer + tests (14 Host) | 2.75 h |
| B | `SelfcheckCommand` slice, 2 tokenizer + 7 runtime probes, dashboard manifest verifier, M365 probe, JSON/plain writer + tests (12 Codec + 11 Host) | 3.0 h |
| C | `FailedPayloadDump` slice, options/env/CLI resolution, dispatcher/runner hook (shaped `UpstreamAttempt.Body`), prune/shape writer + tests (14 Codec + 14 Host incl. shaping-changes-body route case) | 2.75 h |
| D | CLI registration, config resolver/options dump, hosting wiring, slice-dependency rows | 0.75 h |
| E | `contract/cli` schemas, `tools/Ghcp.ContractExport` CLI mode, `.harness/CliContract.fs`, self-tests (8 Codec + 1+1+2+2 tests) | 0.9 h |
| F | Smoke module (2 checks), fixtures/probes, base-red, evidence doc, 13 mutations, CI capture step | 1.35 h |
| | **Total** | **11.5 h (11-12 h)** |

Split rationale: the former 0021 was ~21.5 h (band 20-23 h), over the 12 h ceiling. The clean seam
is independent CLI surfaces: diagnostics (`debug`, `selfcheck`, dumps) share no product code or
config with the Claude Code prompt/launch line and release workflow (0021b). 0021a is 11.5 h and
0021b is 10.0 h, both <= 12 h; no waiver is requested or needed. The 11.5 h estimate accounts for
the shaped-body dump source and the added shaping-changes-body route case (one extra Host case).
Test-code cost is high relative
to product code because the evidence rules require exact counts, 13 mutations, two smoke checks
and reference-derived fixtures.

## Section H pins (files the implementation edits, and why)

Every pin is intentional; unlisted files stay byte-identical. Re-verify line numbers on the
actual implementation merge-base.

| File | Pin / reason |
|---|---|
| `src/Ghcp/Hosting/GhcpCli.cs:16-40,48-56,58-76` | Register `debug` and `selfcheck`; keep existing subcommands and exit-2 mapping unchanged; optional test seams if required. |
| `src/Ghcp/Hosting/GhcpApplication.cs` and `src/Ghcp/Hosting/*` | Register `FailedPayloadDumpWriter` and pass the dump hook into `GenerativePipelineRunner`; no behavior change when disabled/not eligible. |
| `src/Ghcp/Features/StartCommand/StartCommand.cs:40-178,180-215,236-343,482-535` | Add `--dump-failed-payloads`/`-D`; map to `StartCommandOptions`/`GhcpOptionInputs`/`GhcpRuntimeOptions`; keep existing options/flags and help. |
| `src/Ghcp/Features/StartCommand/StartCommandOptions.cs:6-59` | Add `DumpFailedPayloads` (bool, default false). |
| `src/Ghcp/Features/GhcpConfiguration/GhcpEnvironment.cs:3-22` | Add `DumpFailedPayloads = "DUMP_FAILED_PAYLOADS"`; no `GH_TOKEN` etc. |
| `src/Ghcp/Features/GhcpConfiguration/GhcpOptionInputs.cs:4-39` | Add `DumpFailedPayloads` bool input. |
| `src/Ghcp/Features/GhcpConfiguration/GhcpOptions.cs:6-57` | Add `Sourced<bool> DumpFailedPayloads`. |
| `src/Ghcp/Features/GhcpConfiguration/GhcpRuntimeOptions.cs:31-135` | Add `bool DumpFailedPayloads`. |
| `src/Ghcp/Features/GhcpConfiguration/GhcpOptionsResolver.cs:16-96` | Resolve dump flag/env (`1` or case-insensitive `true`; CLI wins); no config key. |
| `src/Ghcp/Features/GhcpConfiguration/GhcpOptionsDump.cs:14-55` | Print `dumpFailedPayloads` with source; existing lines unchanged. |
| `src/Ghcp/Features/GenerativePipeline/GenerativePipelineRunner.cs:50-72,350-375` | Add optional dump callback to `UpstreamAttempt` only for Responses client + native `CopilotResponses` wire; pass the same shaped `body` (`UpstreamAttempt.Body`); constructor receives optional writer; no change to Chat/Messages/bridge paths. |
| `src/Ghcp/Features/UpstreamDispatch/UpstreamAttempt.cs:6-21` | Add trailing optional `Func<UpstreamFailedPayload, CancellationToken, ValueTask>? OnFailedPayload = null` (Kernel type so `UpstreamDispatch` adds no feature-slice edge). |
| `src/Ghcp/Features/UpstreamDispatch/UpstreamDispatcher.cs:330-412`, new partial aspect `src/Ghcp/Features/UpstreamDispatch/UpstreamDispatcher.Failure.cs` | File is **799 lines** on `79ba81b0`; adding the await would cross the 800-line `loc-guard` ratchet. Move the terminal failure block into the partial aspect `UpstreamDispatcher.Failure.cs` (same partial type/directory; `Foo.Aspect.cs` naming pattern) so both files stay <= 800; no `.harness/loc-ratchet.txt` row. Await `OnFailedPayload(new UpstreamFailedPayload(status, attempt.Body.Value, defaultError), token)` immediately before the terminal `UpstreamFailureException` throw (`:408-412`) only when callback and `attempt.Body` are present; retry/capacity/refresh behavior unchanged; no callback on null or retried attempts. |
| `src/Ghcp/Platform/IM365TokenBroker.cs:3-21` | Add `PinnedVersion` and `VerifyInstalledAsync`; all implementations updated (`WinRtM365TokenBroker`, `MsalRuntimeM365TokenBroker`, `UnsupportedM365TokenBroker`); existing methods/semantics unchanged. |
| `src/Ghcp/Platform/Windows/MsalRuntimeM365TokenBroker.cs`, `MsalRuntimeProvisioner.cs:83-113`, `MsalRuntimeLoader.cs:182-211` | Implement read-only installed verification (`VerifyFile(load:false, readOnly:true)`, no Load/Startup, no mutation); keep `GetInstallState`/install/load behavior and tests unchanged. |
| `src/Ghcp/Platform/M365BackendInstallState.cs`, `src/Ghcp/Platform/M365InstallKind.cs`, `M365AvailabilityKind.cs` | Reuse existing enum/record; no shape change needed; document JSON mapping. |
| `src/Ghcp/Features/M365BrokerCredential/M365BrokerChain.cs:22-37,64-67`, `M365BrokerCredential.cs:42-125`, `M365BackendStatus.cs:5` | Add `VerifyInstalledAsync` chain/credential delegation; add trailing `PinnedVersion` to `M365BackendStatus`; existing status/credential tests unchanged. |
| `src/Ghcp/Features/M365Command` / `StartCommand` M365 composition | Reuse `PlatformRegistration.AddGhcpPlatform` + `M365TargetConfiguration.BrokerOptionsFor`; no duplicate broker construction. |
| `src/Ghcp/Features/MessagesCountTokens/TokenizerBackend.cs`, `TokenCounter.cs` | Read-only use for selfcheck token probes; no change to counting formulas. |
| `src/Ghcp/Kernel/ProxyErrors/UpstreamFailedPayload.cs` (new) | Kernel record `(int Status, ReadOnlyMemory<byte> UpstreamBody, string DefaultError)` shared by `UpstreamDispatch`, `GenerativePipeline` and `FailedPayloadDump`; `UpstreamBody` is the shaped request body (`UpstreamAttempt.Body`), not the response error body; one top-level type per file. |
| `src/Ghcp/Kernel/ProxyErrors/ProxyErrorBody.cs`, `ProxyErrorMapping.cs`, `ErrorDialect.cs` | Read-only use in selfcheck probes; no envelope change. |
| `src/Ghcp/Features/UpstreamRecovery/ConnectionEstablishmentClassifier.cs:7-66` | Read-only use in selfcheck probe; classifier semantics unchanged. |
| `src/Ghcp/Features/UpstreamDispatch/UpstreamTimeoutPolicy.cs:3-68` | Read-only use in caller-cancellation probe; no timer/dispose change. |
| `tools/Ghcp.ContractExport/*` | 0016c provides `Program.cs`/`DashboardContractCommand.cs`; add `CliContractCommand.cs` and dispatch `--cli`/`cli` in `Program.cs` while preserving `DashboardContractCommand` and dashboard schemas byte-identically; no new package. |
| `contract/cli/debug.schema.json`, `contract/cli/selfcheck.schema.json` | New checked-in generated schemas; `contract/dashboard/*` untouched. |
| `.harness/CliContract.fs` (new), `.harness/Cli.fs`, `.harness/CliUsage.fs`, `.harness/HarnessList.fs`, `.harness/Ghcp.Harness.fsproj`, `.harness/All.fsx` | Add `cli-contract [--check] [--dir]`, gate `guards` entry, self-test cases next to existing `UiContract.fs`; keep `ui-contract` behavior unchanged. |
| `.harness/self-test` expected names (whatever list file/registry the base uses, e.g. `SelfTest`/`HarnessList`) | Add `cli-contract.drift`, `cli-contract.clean` to both expected list and registry (0016c/0002e conventions). |
| `tests/Ghcp.CodecTests/CliSchema*` new classes + `CodecTestTimeoutPolicyTests.cs` | Add the seven new Codec classes to the timeout-policy scan; existing classes unchanged. |
| `tests/Ghcp.HostTests/{DebugCommandTests,SelfcheckCommandTests,FailedPayloadDumpRouteTests}.cs` + `HostTestTimeoutPolicyTests.cs` | Add the three new Host classes to the timeout-policy scan; existing classes unchanged. |
| `tests/Ghcp.HostTests/HostFixture.cs`, in-process mock scenario helpers | Add loopback/TestHost helpers only for dump/selfcheck/debug tests; default fixture unchanged; mock scripted path control (`TryWriteScriptAsync`) supplies the 400 `/responses` body (no mock product change required unless a missing control capability is discovered, then mock-only with tests). |
| `.harness/SmokeCliOps.fs` (new), `.harness/Smoke.fs`, `.harness/Ghcp.Harness.fsproj`, `.harness/All.fsx` | Add after the last existing `Smoke*.fs` module on the implementation base and before `Smoke.fs`; call `SmokeCliOps.run` once; existing checks unchanged. |
| `tests/Ghcp.CodecTests/Fixtures/{FailedPayloadDump,SelfcheckCommand,DebugCommand}/*` (new) | New fixtures only; no existing fixture edited. |
| `.github/workflows/ci.yml` | Insert 0021a `trx-counts --capture` step after the last existing capture step on the implementation base; no other workflow changes. |
| `docs/design/*`, `docs/design.md`, `docs/evidence/0021a-cli-ops-diagnostics.md` | Implementation updates parity row 156 to the reference shape and shaped-upstream-body source, confirms rows 142/156/160/161, slice-map rows for the three slices and edges, security dump/selfcheck notes, aot manifest/no-package note, harness command rows; this activation PR already updates the goal table, parity tags, and provisional dump shape/source. |
| `.harness/evidence-frozen.txt` | Append `0021a-cli-ops-diagnostics` only in the merging PR. |
| `docs/design/parity-matrix.md` delta table | Do not add a new delta id in this activation PR (it would require `DeltaIds` test updates); the implementation PR may record intentional deltas (`debug` runtime/m365 shape, selfcheck probe set redesign, line-based select only if needed) only with the corresponding `DeltaIds`/registry tests updated in that PR. |

## Change log

- 2026-12-28: review fix: dump the shaped upstream request body `UpstreamAttempt.Body` at the terminal
  throw (reference `ctx.payload` after ingest/transform), correct parity row 156/security.md,
  add shaping-changes-body route case (39 Host / 79 total), re-anchor to `79ba81b0`, base-red
  unknown harness command exit 2, plan `UpstreamDispatcher.Failure.cs` split at the 799-line
  ratchet, refine estimate to 11.5 h (band 11-12 h).
- 2026-12-28: activation split from provisional 0021 into 0021a (this file, ~11.5 h no waiver) and
  [0021b](0021b-claude-code-release.md) (~10.0 h); full contract written from pinned reference
  `ee0b3d56`, base `3489c1e8`. Corrected dump shape to reference
  `{timestamp,error:{status,message},payload}`; selfcheck redesigned to 2 tokenizer + 7 runtime
  probes including read-only M365 installed-runtime verification; debug M365 block and schema
  tooling specified; Status Ready; no product code touched.
