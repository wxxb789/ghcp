# Vertical slice map, platform seams and naming rules

## Repository layout

```text
ghcp/
  build.fsx                      thin dispatcher (<= 30 LOC)
  .harness/                      F# harness modules (harness-and-ci.md)
  Ghcp.slnx
  global.json  Directory.Build.props  Directory.Packages.props  nuget.config
  src/Ghcp/                      the product: one AOT executable
  tools/Ghcp.MockUpstream/       deterministic mock Copilot/GitHub upstream (AOT exe + library for tests)
  tools/Ghcp.LoadClient/         macro load client (AOT exe)
  tools/Ghcp.ContractExport/     net11 console: exports dashboard + CLI contract JSON Schemas (run by `ui-contract`, `cli-contract`)
  bench/Ghcp.Benchmarks/         BenchmarkDotNet micro suite
  bench/scenarios/               scenario definitions, known-deltas.json + canned upstream fixtures (JSON/SSE)
  bench/baseline/                pinned ghc-proxy 0.12.6 baseline manifest (package.json + lockfile only)
  bench/results/                 checked-in result sets (JSON) consumed by docs/perf/report.md
  tests/Ghcp.CodecTests/         TUnit, IsAotCompatible, PublishAot: IR codecs, SSE, rewriter, patch lists, fidelity
  tests/Ghcp.HostTests/          TUnit, JIT only: in-memory host (TestHost) + in-process mock
  ui/                            Svelte 5 + Vite dashboard (pnpm); ui/e2e Playwright (TS)
  docs/  goals/  AGENTS.md
```

## `src/Ghcp/` slices

Every folder under `Features/` is one slice. A slice owns its endpoint mapping, handler, wire
readers/writers, options section and `JsonSerializerContext` (if any). Slices depend on `Kernel/`,
on `Platform/` interfaces, and on another slice's *public seam type* only where the dependency
table allows. `Hosting/` is the only place that knows all slices.

```text
src/Ghcp/
  GhcpProgram.cs                       entry point: `static class GhcpProgram { static int Main }` (no top-level
                                       statements; every exe uses a unique `<Project>Program`, e.g. `MockUpstreamProgram`)
  Hosting/
    GhcpApplication.cs                 builds the WebApplication (also used by HostTests)
    GhcpCli.cs                         root CLI dispatcher (`start`, `auth`, `import-ghc-proxy`, ...); the one place that
                                       maps every parse/usage error to exit 2 (Goal 0004)
    GhcpEndpointMap.cs                 single route-registration source of truth (root + /v1 aliases)
    GhcpJsonContexts.cs                TypeInfoResolverChain registration of slice contexts
  Platform/                            the ONLY place allowed to branch on OS (platform-guard)
    IAppDataLocation.cs                app dir resolution (GHCP_HOME override handled here)
    ICredentialProtector.cs            token value envelope (DPAPI on Windows, identity on Unix)
    IOwnerOnlyFileStore.cs             atomic owner-only writes (0600/0700 on Unix; per-user ACL on Windows) plus
                                       TryWriteAtomicallyIfAbsentAsync (exclusive create-if-absent for journal begin, 0013b)
    IProcessLiveness.cs                owner liveness probe for journal recovery (Running | Exited | Unavailable(cause), 0013b)
    IExternalProcessLauncher.cs        open URL in browser; run a child process with timeout (code --version):
                                       Unix PATH resolution through IPlatformEnvironment (execute bit), Windows
                                       validated fully qualified regular .exe path with no PATH search, 64 KiB
                                       stdout cap, synchronous process-tree kill at the deadline, then up to 2 s
                                       of kill grace if the root was still running, ArgumentList only (0004b)
    IEditorInstallProbe.cs             ordered version commands (empty on Windows) and the VS Code package.json
                                       candidates, one parity list on every OS (0004b)
    IApprovalConsole.cs                interactive key input for `--manual`; cross-platform BCL implementation
    ICommandShellDetector.cs            shell detection for `start --claude-code` (CommandShell enum; OS implementations +
                                       pure resolver, 0021b); no child-shell spawn
    IM365TokenBroker.cs                one M365 auth backend (D16): Name, GetAvailabilityAsync (Ready | Installable |
                                       Unavailable(cause)), ListAccountsAsync, AcquireSilentAsync(homeAccountId),
                                       SignInAsync(account | loginHint), GetInstallState() -> M365BackendInstallState
                                       (NotApplicable for winrt/unsupported; NotInstalled | Installing | Installed(path,
                                       version, verified) | Failed(cause) for msal), InstallAsync(notice, ct) (no-op success when
                                       NotApplicable); returns M365BrokerToken / M365BrokerAccount /
                                       M365BrokerFailure(class, code, cause) values, never throws OS types
                                       Windows (two named backends, registered unordered; M365BrokerChain orders them):
                                         WinRtM365TokenBroker     B (primary): WebAuthenticationCoreManager via hand-written
                                                                  WinRT ABI (WinRtAsyncCompletion); no download
                                         MsalRuntimeM365TokenBroker A (fallback): msalruntime C API via LibraryImport
                                                                  (MsalRuntimeNative, MsalRuntimeCompletion, MsalRuntimeSelfCheck);
                                                                  MsalRuntimeProvisioner fetches the pinned nupkg, extracts only
                                                                  the DLL, MsalRuntimePins + AuthenticodeVerifier, held-handle
                                                                  absolute load + DllImport resolver
                                       Linux/macOS: UnsupportedM365TokenBroker ("M365 requires the Windows token broker")
    Windows/  Linux/  MacOs/  Unix/    one implementation per interface per OS (`Unix/` holds shared Linux/macOS
                                       implementations when behavior is identical; still selected in `PlatformRegistration`)
    PlatformRegistration.cs            selects implementations once at startup
  Kernel/                              shared kernel: small, named, no behavior buckets
    Conversation/                      canonical IR, adapter interfaces and RequestBufferLease (canonical-ir.md section 3)
    JsJson/                            JsJsonWriter and JsNumberText for JS-exact re-serialization
    ProxyErrors/                       ProxyError ProxyErrorKind ProxyErrorException ProxyErrorBody ProxyErrorMapping
                                       ProxyErrorDetail
    ErrorDialect/                      ErrorDialect ErrorDialectKind (maps a request path to the error envelope)
    Sse/                               SseFrameReader SseFrameWriter SseFrame SseFieldRule
    JsonRewrite/                       JsonStreamRewriter JsonRewriteOp JsonPath JsonRewriteParser JsonRewriteNode
                                       JsonRewriteEngine JsonRewritePredicates JsonRewriteProducers JsonRewriteMessagesProducers
                                       RequestFacts RequestFactsScanner SubagentMarkerText
                                       SubagentMarkerPayload SubagentMarkerValue
    Wire/                              ClientProtocol UpstreamWire OverloadFallbackMap
    InboundGuard/                      IRequestGuard (after syntax checking and before schema validation)
    UpstreamCredentials/               IUpstreamBearerSource UpstreamBearer CopilotBearerUnavailableException (consumed by UpstreamDispatcher, implemented by CopilotBearerSource & M365)
    LoopbackPeer/                      LoopbackPeer.IsLoopback(IPAddress?) pure predicate (no I/O; the 403 filter is the
                                       `LoopbackPeerGuard` Feature slice)
    JsonText/                          JsonText.TryReadString/TryReadName/TryNameEquals: an STJ lone-surrogate
                                       unescape becomes the owning slice's controlled error (0004)
    GhcpVersion/                       informational version shared by the startup banner and /health
    Decisions/                         DecisionQuestionSet (the decisions IR shared by Decisions/SystemOne slices and wires)
  Features/
    # --- client protocol adapters (inbound, M = 3) ---
    OpenAiChatProtocol/  OpenAiResponsesProtocol/  AnthropicMessagesProtocol/
        <Protocol>RequestDecoder <Protocol>ResponseEncoder <Protocol>StreamEncoder <Protocol>ErrorEncoder
        OpenAiChatProtocol: OpenAiChatAdapter OpenAiChatRequestValidator OpenAiChatRequestFacts OpenAiChatValidationResult
                            OpenAiChatRequestDecoder OpenAiChatResponseEncoder OpenAiChatStreamEncoder (0010b)
        OpenAiChatProtocol: OpenAiErrorEncoder (moved from ChatCompletions in 0006)
        OpenAiResponsesProtocol: OpenAiResponsesAdapter OpenAiResponsesRequestDecoder OpenAiResponsesResponseEncoder
                                 OpenAiResponsesStreamEncoder OpenAiResponsesRequestFacts OpenAiResponsesBridgeContext
        AnthropicMessagesProtocol: AnthropicMessagesRequestValidator AnthropicMessagesRequestFacts
                                   AnthropicMessagesValidationResult AnthropicErrorEncoder
                                   AnthropicMessagesAdapter AnthropicMessagesRequestDecoder
                                   AnthropicMessagesResponseEncoder AnthropicMessagesStreamEncoder
    # --- upstream wire adapters (outbound, N = 3) + non-generative wires ---
    CopilotChatWire/  CopilotResponsesWire/  CopilotMessagesWire/
        Copilot<Wire>RequestEncoder ...ResponseDecoder ...SseDecoder ...PatchList (request + frame ops)
        CopilotChatWire: CopilotChatPatchPlan CopilotChatFrameProjection CopilotChatResponseShaper
                         CopilotChatAdapter CopilotChatRequestEncoder CopilotChatResponseDecoder CopilotChatSseDecoder
        CopilotMessagesWire: CopilotMessagesAdapter CopilotMessagesPatchPlan CopilotMessagesFrameWriter
                             CopilotMessagesRequestEncoder CopilotMessagesResponseDecoder CopilotMessagesSseDecoder (0010b)
    CopilotDecisionsWire/  CopilotSystemOneWire/
    # --- generative HTTP endpoints (thin: map -> GenerativePipeline) ---
    ChatCompletions/  Messages/  MessagesCountTokens/  Responses/  ResponsesResources/
    ResponsesEmulator/      ResponsesEmulatorState ResponsesEmulatorSettings ResponsesEmulatorPreparedRequest
                            ResponsesEmulatorRequests ResponsesEmulatorResources ResponsesEmulatorTokenCounter
                            ResponsesEmulatorJson ResponsesEmulatorErrors ResponsesEmulatorResourcesHandler
                            ResponsesEmulatorResourcesEndpoint ResponsesEmulatorPagination (0015)
    # --- generative pipeline (one implementation for all three generative routes) ---
    GenerativePipeline/                GenerativePipelineRunner PatchOutcome, owns the request lease for all tiers;
                                       0009 also runs the translated Messages -> Responses branch here
                                       0010a also runs the translated Responses -> Chat bridge branch here
                                       0010b also runs the Chat -> Responses/Messages and Responses -> Messages branches here
                                       OverloadFallbackEligibility OverloadFallbackModelDisclosure
    WireSelection/                     WireSelector WireSelection PassthroughDecision CopilotFidelityTable
                                       SemanticFieldList IgnoredFieldList
    ModelResolution/  ModelRoutingPolicy/
        ModelResolution: ModelResolver ModelResolutionResult ModelResolutionScope ModelResolutionReason
                         ModelProfile CopilotModelQuirks ClaudeFamilyTable ClaudeFamily
                         (exact id, dash/dot, then the family step on every scope, D5; Steps trace)
        ModelRoutingPolicy: ModelRoutingOptions ModelRewritePolicy ModelRewriteResult ModelRewriteReason
                            ModelGlob ContextBetaParser MessagesRoutingFacts MessagesCompactPolicy
                            ModelRoutingResolver (rewrite -> compact -> resolve; single model trace)
    # --- other API endpoints ---
    Embeddings/          EmbeddingsEndpoint EmbeddingsHandler EmbeddingsRequestValidator EmbeddingsRequest
    ImagesGenerations/   ImagesGenerationsEndpoint ImagesHandler ImagesRequestValidator ImageGenerationRequest
                         ImageEditRequest ImageReference ImagesModelAdmission ImagesStreamWriter
    ImagesEdits/         ImagesEditsEndpoint ImagesMultipartCodec ImagesMultipartForm ImagesMultipartPart
    Decisions/  SystemOne/
    ModelsList/  Health/  TokenStatus/  UsageStatus/ (Goal 0004; CopilotUsageClient, Goal 0004b)
    LoopbackPeerGuard/                 LoopbackPeerGuardFilter (403 endpoint filter, Goal 0004)
    RuntimeStats/                      RuntimeStatsEndpoint RuntimeStatsHandler (opt-in --runtime-stats
                                       loopback GET /_ghcp/runtime-stats for M4, 0022)
    # --- upstream access ---
    UpstreamDispatch/                  UpstreamDispatcher CopilotHttpClientSetup UpstreamTrustAnchors
                                       UpstreamRetryClass UpstreamAttempt UpstreamExchange TerminalCapacityException UpstreamTimeoutPolicy
    UpstreamAdmission/                 UpstreamAdmissionQueue AdmissionLease AdmissionRequest IUpstreamAdmissionObserver
    UpstreamRecovery/                  UpstreamRecoveryOptions RetryAfterValue ConnectionEstablishmentClassifier UpstreamRecoveryRecord
    CopilotRequestHeaders/             EditorVersionResolver (0004b)
    ModelCatalog/  UpstreamProxyFromEnv/ (Goal 0004)
    RequestGuard/                      RequestGuardChain RequestRateLimiter ManualApprovalGate
    # --- credentials and targets ---
    GitHubTokenStore/  GitHubDeviceFlow/  CopilotTokenExchange/  GitHubEnterpriseDomain/  GhcProxyImport/
    M365Target/  M365TargetGate/  M365BrokerCredential/  AccountRouting/  AccountRegistry/
    AccountRouting/ (0013a)            CompiledAccountRouting AccountTargetKind AccountRoutingCompiler
                                       AccountRuntime AccountRuntimeTable AccountRuntimeAccessor
                                       AccountRoutingSelectionMiddleware AccountRuntimeFeature
                                       RoutedAccountStartup RoutedAccountStartupInput
    # --- configuration ---
    GhcpConfiguration/                 GhcpOptions GhcpOptionsResolver GhcpConfigFile GhcpConfigKeyRegistry ConfigFileReader
                                       DnsHostname AccountRoutingSchema M365EndpointSchema IntegerArguments (0004)
                                       ConfigFileStore (writer, 0013b; m365 merge 0019c)
    # --- observability & dashboard ---
    RequestCorrelation/  RequestActivity/  RequestConsoleLog/  LoopbackCors/  DashboardAccessGuard/
    DashboardShell/                    DashboardShellEndpoint DashboardShellHandler DashboardAssetIndex DashboardShellAsset
    DashboardOverview/  DashboardRequests/  DashboardModels/  DashboardBehavior/  DashboardAccounts/  DashboardRefresh/  DashboardContract/  DashboardM365/
    # --- CLI commands ---
    StartCommand/  AuthCommand/  M365Command/  CheckUsageCommand/  DebugCommand/  SelfcheckCommand/
    ClaudeCodeLaunchLine/  FailedPayloadDump/
    # StartCommand also owns the start-only editor-version probe (EditorVersionResolver, 0004b).
```

Type names are indicative; the receiving goal agent may rename, but the rules below hold.

`OpenAiErrorEncoder` (formerly `ChatCompletionsErrorEncoder`, moved to `OpenAiChatProtocol` in 0006)
is the OpenAI chat `<Protocol>ErrorEncoder`; both dialects are written behind the single terminal
mapping (`ProxyErrorMapping` + `ErrorDialect.ForPath`).

### Allowed cross-slice dependencies

| Consumer | May use |
|---|---|
| `ChatCompletions`, `Messages` | `GenerativePipeline` (runner entry point only) |
| `MessagesCountTokens` | `AnthropicMessagesProtocol` (validator, decoder, error encoder), `CopilotChatWire` (token-count payload), `ModelCatalog` (`capabilities.tokenizer`), `ModelResolution` (Messages-scope resolution), `ModelRoutingPolicy` (`ModelRoutingResolver` rewrite/dash-dot/family, never compact). The pooled request buffer (`Kernel/Conversation/RequestBufferLease`) and the guard interface (`Kernel/InboundGuard/IRequestGuard`) are `Kernel` types, not slice edges |
| `Responses` | `GenerativePipeline` (runner entry point only), `OpenAiChatProtocol` (`OpenAiErrorEncoder`) |
| `ResponsesResources` | `OpenAiResponsesProtocol`, `CopilotResponsesWire`, `OpenAiChatProtocol` |
| `OpenAiResponsesProtocol` | `ModelResolution` (request decoder takes `ModelProfile`) |
| `OpenAiChatProtocol` | `ModelResolution` (translated request decoder takes `ModelProfile` and the catalog default max tokens, 0010b) |
| `GenerativePipeline` | `*Protocol` and `*Wire` adapters via `Kernel/Wire` interfaces, `WireSelection`, `ModelResolution`, `ModelRoutingPolicy`, `UpstreamDispatch`, `UpstreamRecovery`, `RequestActivity` |
| `UpstreamDispatch` | `UpstreamAdmission`, `UpstreamRecovery` |
| `UpstreamAdmission` | `UpstreamRecovery` (cooldown scope and local errors) |
| `CopilotChatWire` | `OpenAiChatProtocol`, `ModelResolution`, `CopilotRequestHeaders` (shared header profile: `CopilotRequestContext`, `SubagentMarker`, `InitiatorResolution`), `Kernel/JsonRewrite` |
| `CopilotMessagesWire` | `AnthropicMessagesProtocol`, `ModelResolution`, `CopilotRequestHeaders`, `Kernel/JsonRewrite` |
| `CopilotResponsesWire` | `OpenAiResponsesProtocol`, `ModelResolution`, `CopilotRequestHeaders`, `Kernel/JsonRewrite`, `ModelRoutingPolicy` (`ModelGlob` for 0011b configured parameter filters) |
| `ModelResolution` | `ModelCatalog`, `GhcpConfiguration` (family defaults) |
| `ModelResolution` (0019b) | `M365Target` (Claude family fallbacks for the M365 target); the GitHub fallback selection is unchanged |
| `ModelRoutingPolicy` (0011a) | `GhcpConfiguration` (`ModelRewrite` rules), `ModelCatalog`, `ModelResolution` (resolver + result); `ModelGlob` is reused by 0011b's configured parameter filters (`CopilotResponsesWire -> ModelRoutingPolicy`) |
| `Hosting` | all slices for the endpoint map, the unknown-route fallback, the first-pipeline hostname-selection middleware, the process-wide `AccountRuntimeTable`/`AccountRuntimeAccessor`, the per-target dispatcher/rate-limiter factories passed to `AccountRouting`'s routed startup composition, and (0016a) correlation -> activity -> CORS pipeline ordering, the monitor handlers/`DashboardBehaviorInput`/`DashboardQuotaCache` wiring, `AccountRegistryAccessor`, and `AccountRegistryFactory` attachment for routed/migrated starts; 0016c adds the refresh handler/refresher and the runtime-bound identity/model reload delegates |
| Any upstream-calling slice | `UpstreamDispatch`, `CopilotRequestHeaders`, `AccountRouting` (current `AccountRuntime`) |
| `AccountRouting` (0013a) | `GhcpConfiguration`, `CopilotTokenExchange`, `ModelCatalog`, `UpstreamAdmission`, `RequestGuard` (`UpstreamDispatch` through the existing `Any -> UpstreamDispatch` row; `Hosting` supplies per-target dispatcher/limiter factories, so no `UpstreamRecovery` edge is needed); 0013b adds `GitHubEnterpriseDomain` (per-account GHE URLs/account-type promotion); 0019b adds `M365Target` and `M365BrokerCredential` (M365 runtime build, nullable GitHub token/API fields on `AccountRuntime`, descriptors and routed startup). `GenerativePipeline`, `ModelResolution` and `UsageStatus` reach the current runtime through the `Any -> AccountRouting` row |
| `M365Target` (0019b) | `M365BrokerCredential` (credential entry point, throw-only `IUpstreamBearerSource`), `ModelCatalog` (`IModelCatalogSource` seam), `GhcpConfiguration` (`M365Config` endpoint/authBackends/account/upn binding); owns the endpoint allowlist/built-ins, typed catalog and static fallback, state/initializer, routed runtime and family rewrites |
| `M365TargetGate` (0019b) | `AccountRouting` (`AccountRuntime`/accessor and `AccountTargetKind.M365`), `M365Target` (availability state and single-flight reinitialize); pure path/peer/dialect/bind policy plus the HTTP gate middleware |
| `RuntimeStats` (0022) | `LoopbackPeerGuard` (loopback-only peer filter), BCL counters only (`GC.GetTotalAllocatedBytes(true)`, `GC.CollectionCount(0..2)`, `GC.GetTotalPauseDuration()`, `Environment.WorkingSet`); mapped by `Hosting` only when `--runtime-stats` is on |
| `AccountRegistry` (0013b) | `GhcpConfiguration` (`ConfigFileStore`), `GitHubTokenStore` (read current account names in the routing journal; 0016b adds create-only write and remove-account operations), `AccountRouting` through the `Any -> AccountRouting` row (0016b adds `AccountRoutingUpdate` and rebase); 0016b owns the add/remove/default mutations, mutation serialization queue, in-journal publish/republish and bootstrap route backing. The `m365` methods are 0019c's |
| `Dashboard*` | read-only snapshot types published by the slice they project (`AccountRegistry.GetSnapshot()`, `RequestActivityStore`, `ModelCatalog`, `CopilotUsage`/`CopilotBearerSource` status, admission queue snapshot) and `DashboardAccessGuard` base headers/error helpers. `DashboardOverview`/`DashboardRequests`/`DashboardModels`/`DashboardBehavior` stay read-only; `DashboardRefresh` and `DashboardContract` (0016c) own metadata refresh and the schema snapshots; `DashboardM365` and the M365 accounts/models/overview/refresh branches are 0019c's |
| `DashboardShell` (0017a) | `DashboardAccessGuard` only (endpoint filter and base headers); no dependency on API slices or `RequestActivity` |
| `DashboardAccounts` (0016b) | `AccountRegistry` (list snapshot, mutations, bootstrap), `DashboardOverview` (`DashboardQuotaCache`, `DashboardGithubHealth`/`DashboardCopilotHealth`/`DashboardQuota`), `DashboardAccessGuard` (base headers, error responses, endpoint filter); `DashboardAccountHealthProjection` reuses the 0016a health projection and `GitHubDeviceFlow` through `Hosting`'s `IAccountAuthenticationFlow` adapter |
| Any slice | `Platform` interfaces (never implementations) |
| `StartCommand` | `CopilotTokenExchange` (exchange entry point), `GhcpConfiguration` (startup options), `UpstreamProxyFromEnv`, `ModelCatalog`; 0019b adds `M365Target` (`--upstream m365` settings), `M365TargetGate` (bind/warning policy), `M365BrokerCredential` (`--msc-auth-account`/config options) |
| `StartCommand` (0021b) | `ClaudeCodeLaunchLine` (model choice, prompts, launch-line formatting), `ICommandShellDetector` via `Any -> Platform` |
| `StartCommand` | `GitHubTokenStore`, `GitHubDeviceFlow` (store origin and device-flow re-auth); `CopilotRequestHeaders` (editor-version fallback constant); `AccountRegistry` (journal recovery and migration bootstrap, 0013b; registry attachment, 0016a); `GitHubEnterpriseDomain` (0013b) |
| `CopilotTokenExchange` | `GhcpConfiguration` (`GhcpApiBaseUrl`, `GhcpEnvironment`) |
| `AuthCommand` | `GhcpConfiguration`, `GitHubTokenStore`, `GitHubDeviceFlow`, `UpstreamProxyFromEnv`; `GitHubEnterpriseDomain` (0013b) |
| `GhcProxyImport` | `GitHubTokenStore` |
| `ModelsList`, `Health` | `ModelCatalog` |
| `Embeddings` (0014a) | `OpenAiChatProtocol` (`OpenAiErrorEncoder`), `RequestActivity` (activity accessor/recorder); `Kernel/RequestBody/RequestLimits`, `RequestBufferLease`, `UpstreamDispatch`, `RequestGuard` and `AccountRouting` via existing rows |
| `ImagesGenerations` (0014a) | `OpenAiChatProtocol` (`OpenAiErrorEncoder`), `ModelCatalog` (lazy catalog load and endpoint gate), `ModelResolution`, `RequestActivity`; `Kernel/RequestBody/RequestLimits`, `RequestBufferLease`, `UpstreamDispatch`, `RequestGuard` and `AccountRouting` via existing rows |
| `ImagesEdits` (0014a) | `ImagesGenerations` (shared handler, request/response types and `ImagesHandler.IImagesMultipartRequest`), `Kernel/RequestBody/RequestLimits`; `ImagesGenerations` exposes the shared 64 MiB cap |
| `Decisions` (0014b) | `CopilotDecisionsWire`, `CopilotSystemOneWire`, `ModelCatalog` (lazy catalog load and endpoint gate), `ModelResolution`, `OpenAiChatProtocol` (`OpenAiErrorEncoder`), `RequestActivity`, `UpstreamRecovery`; `Kernel/RequestBody/RequestLimits`, `RequestBufferLease`, `UpstreamDispatch`, `RequestGuard` and `AccountRouting` via existing rows |
| `SystemOne` (0014b) | `CopilotSystemOneWire` (`DecisionErrorNormalizer`), `ModelCatalog` (lazy catalog load and endpoint gate), `ModelResolution`, `OpenAiChatProtocol` (`OpenAiErrorEncoder`), `RequestActivity`, `UpstreamRecovery`; `Kernel/RequestBody/RequestLimits`, `RequestBufferLease`, `UpstreamDispatch`, `RequestGuard` and `AccountRouting` via existing rows |
| `CopilotDecisionsWire`, `CopilotSystemOneWire` (0014b) | `Kernel/Decisions`, `Kernel/JsonRewrite`, `Kernel/JsJson`, `Kernel/ProxyErrors` only |
| `TokenStatus` | `LoopbackPeerGuard` |
| `UsageStatus` | `GhcpConfiguration`, `LoopbackPeerGuard`, `ModelsList` (shared JSON error response writer) |
| `CheckUsageCommand` | `GhcpConfiguration`, `GitHubTokenStore`, `GitHubDeviceFlow`, `StartCommand` (origin + editor version), `UpstreamProxyFromEnv`, `UsageStatus`; `GitHubEnterpriseDomain` (0013b) |
| `UpstreamProxyFromEnv` | `GhcpConfiguration` |
| `M365Target`, `DashboardM365`, `StartCommand`, `DebugCommand`, `SelfcheckCommand` (0021a) | `M365BrokerCredential` (credential entry point: token, accounts, sign-in, install; debug/selfcheck use read-only status/install verification only) |
| `DebugCommand` (0021a) | `GhcpConfiguration` (effective options), `GitHubTokenStore` (read-only credential state; sanitized errors, no token output), `AccountRegistry` (`AccountManagementPaths.FromAppDirectory` for app/config/credential paths), `M365Target` (`M365TargetConfiguration.BrokerOptionsFor`), `M365BrokerCredential` (status + read-only install verification) |
| `SelfcheckCommand` (0021a) | `MessagesCountTokens` (tokenizer probes), `OpenAiChatProtocol`, `OpenAiResponsesProtocol`, `AnthropicMessagesProtocol` (payload and error-envelope probes), `UpstreamDispatch` (`UpstreamTimeoutPolicy` cancellation probe), `UpstreamRecovery` (`ConnectionEstablishmentClassifier` probe), `M365BrokerCredential` (read-only installed-runtime probe); no network, loopback listener probe only |
| `FailedPayloadDump` (0021a) | `Platform` via `Any -> Platform` (`IAppDataLocation`, `IOwnerOnlyFileStore`) and Kernel types only; `GenerativePipeline -> FailedPayloadDump`; `UpstreamDispatch` uses only Kernel `UpstreamFailedPayload` with `Func<UpstreamFailedPayload, CancellationToken, ValueTask>? OnFailedPayload` (no feature-slice edge) |
| `ClaudeCodeLaunchLine` (0021b) | `ModelCatalog` (`CopilotModel` id/picker), `Platform` via `Any -> Platform` (`CommandShell`, `ICommandShellDetector`); `StartCommand -> ClaudeCodeLaunchLine` |
| `M365Command` (0019a) | `M365BrokerCredential`, `GhcpConfiguration`, `UpstreamProxyFromEnv` (one composition for all five subcommands: options, trust, shared clients) |
| `RequestConsoleLog` (0016a) | `RequestActivity` (completed query/effect record), `UpstreamRecovery` (structured recovery event); `Kernel` types otherwise |
| `ResponsesResources` (0016a) | `RequestActivity` (activity accessor/effects), `UpstreamRecovery` (per-request effects collector); existing rows unchanged |
| `ModelsList` (0016a) | `RequestActivity` (activity accessor for model list lifecycle), `UpstreamRecovery` (optional recovery/effects collector); existing `ModelCatalog` row unchanged |
| `ModelCatalog` (0016a) | `UpstreamRecovery` (optional recovery/effects collector on catalog refresh) |
| `Health`, `TokenStatus`, `UsageStatus`, `MessagesCountTokens` (0016a) | `RequestActivity` (activity accessor metadata); existing rows unchanged |
| `DashboardOverview` (0016a) | `RequestActivity`, `AccountRegistry`, `UsageStatus`, `ModelCatalog`, `UpstreamAdmission`, `CopilotTokenExchange` (read-only bearer status), `DashboardAccessGuard` |
| `DashboardRequests` (0016a) | `RequestActivity`, `DashboardAccessGuard` |
| `DashboardModels` (0016a) | `ModelCatalog`, `ModelResolution`, `WireSelection`, `AccountRegistry`, `DashboardAccessGuard` |
| `DashboardBehavior` (0016a) | `RequestActivity`, `DashboardAccessGuard` |
| `DashboardRefresh` (0016c) | `AccountRegistry` (`AccountSnapshot`/`AccountSnapshotEntry`, runtime binding), `DashboardOverview` (`DashboardQuotaCache`/health projection), `ModelCatalog` (model reload delegate/status), `DashboardAccessGuard` (response/error/base-header helpers) |
| `DashboardContract` (0016c) | `DashboardOverview`, `DashboardRequests`, `DashboardModels`, `DashboardBehavior`, `DashboardAccounts`, `DashboardRefresh`, `DashboardAccessGuard` (error/base helper types) |
| `DashboardM365` (0019c) | `M365Target` (state/read helpers), `M365BrokerCredential` (`GetInstallState`/sign-in), `AccountRouting` (`AccountRuntimeTable`, `AccountTargetKind.M365`), `AccountRegistry` (M365 mutations, snapshot), `DashboardAccessGuard` (base headers, error responses, endpoint filter), `GhcpConfiguration` (`M365EndpointSchema`) |
| `DashboardAccounts` M365 branch (0019c) | `M365Target` (identity/tenant, health projection) on top of 0016b's `AccountRegistry`/`DashboardAccessGuard` rows |
| `DashboardModels` M365 branch (0019c) | `M365Target` through `AccountRegistryAccessor` snapshots; `target.upstream`/`targets[].upstream` report `"m365"` |
| `DashboardOverview` M365 branch (0019c) | `M365Target` (`M365TargetState` availability, identity, token expiry); quota/github `not_applicable` and availability-aware `copilotHealthy` |
| `DashboardRefresh` M365 branch (0019c) | `M365Target`; M365 accounts skip GitHub identity/quota refresh while models reload through the M365 catalog |

Goal 0016a slice notes: `RequestActivity` uses only `TimeProvider` and `Kernel`; it has no
`WireSelection` edge because `GenerativePipeline` (already `-> RequestActivity` and `-> WireSelection`)
maps `PassthroughTier` to `ObservedRequestPath` before calling the recorder. `RequestCorrelation` and
`LoopbackCors` use `Kernel` only. Hosting invokes the `DashboardBehaviorInput` live routing delegate
under the selected runtime bind so `DashboardBehavior` needs no `ModelCatalog`/`ModelResolution` row.
`DashboardModels` resolves targets through `AccountRegistryAccessor`; detached legacy hosts expose
`targets: []` with no table fallback.

The table lives in `.harness/slice-dependencies.txt` (landing with 0002, seeded with these rows) and
is checked by `slice-deps-guard` from `using` directives and fully qualified names: namespace
`Ghcp.Features.X` may reference `Ghcp.Features.Y` only if `(X, Y)` is listed.

### `M365BrokerCredential` slice (D15-D17)

The only consumer of `IM365TokenBroker`. It implements `IUpstreamBearerSource` for the M365 target
(canonical-ir.md section 2: one adapter, so the credential axis stays 5 origins + 2 consumers). Landing order:
the chain, selection, token cache and backend B in Goal 0019 (until 0019a, `msal` is an
`UnsupportedM365TokenBroker` with a "not built" cause), backend A in 0019a, and the `IUpstreamBearerSource`
adapter and `config.json` binding in 0019b. All options reach the slice as one `M365BrokerOptions` record
(`AuthBackends`, the `--msc-auth-account` slot, `Account`, `Upn`): 0019 fills it from `ghcp m365` flags, 0019b
also from `config.json` `m365.*` and `start --msc-auth-account`. The options are replaceable at runtime through the
credential's `UpdateOptions(M365BrokerOptions)` entry point, which re-resolves the pin (0019c's config reload calls it).
`PlatformRegistration` registers an **unordered set of named backends** (`winrt`, `msal`; only
`UnsupportedM365TokenBroker` on Unix). `M365BrokerChain` is the only reader of `m365.authBackends`
(default `["winrt", "msal"]`). On every OS the list is validated against the fixed name set
`{winrt, msal}`: an unknown, duplicate or empty list fails startup with the other `m365` errors. On Unix
a valid list is accepted, and every backend reports `Unavailable` with "M365 requires the Windows token broker". The chain is the only code that sees more
than one backend. Install, status, `ghcp m365 install`, the dashboard and `debug` all go through
`IM365TokenBroker` members (`GetInstallState`, `InstallAsync`), so nothing names a concrete backend type
outside `PlatformRegistration`. Test projects are exempt from that naming rule.

The M365 header profile lives in `CopilotRequestHeaders` (`M365Headers`, selected by
`UpstreamBearer.Profile = UpstreamHeaderProfile.M365` in `UpstreamDispatcher`), and
`ModelCatalog` exposes the target-neutral `IModelCatalogSource` seam (`GitHubModelCatalogSource` for
GitHub, `M365Catalog` for the M365 gateway). `AccountRuntime` carries nullable GitHub token/API-base
fields and the optional `M365TargetState`; M365 targets never populate GitHub identity fields.

**Chain rules.**
1. One pass per call: every configured backend is tried at most once, in configured order. There is no
   wrap-around or retry inside a pass.
2. A backend is skipped when its availability is `Unavailable`. An `Installable` backend is also skipped
   for this pass, and the chain starts its background install (aot-and-dependencies.md "When"). The pass
   moves on after a `Backend` or `Timeout` failure.
3. `InteractionRequired`, `NoUniqueAccount` and `Cancelled` stop the pass.
4. Sign-in (`SignInAsync`) falls through only past backends that are `Unavailable` (or `Installable`)
   before the call. Any result an interactive call returns is final, because no backend reports whether
   its picker was shown.
5. There is no stickiness. Every pass starts at the first configured backend, so the order is always
   the configured one. A backend that failed with `Backend`/`Timeout` is marked unhealthy for 60 s and
   skipped by passes in that window. This bounds the cost of a broken primary without inverting the order.
6. When the pass ends without a token, the result carries one `(backend, class, code, bounded cause)`
   entry per backend tried or skipped. If it stopped under rule 3, the class is that stopping class.
   Otherwise the class is `Unavailable` when every entry is `Unavailable` or `Installable` (nothing ran),
   else `Backend` (or `Timeout`
   if that was the last failure). These are all exit-code class 3. The target's `unavailable` cause lists
   all entries.
7. The backend that served the last token is shown in `/dashboard/api/m365` and `debug`; nothing branches
   on it.

**Failure classes** map to ghc-proxy's exit-code classes: `InteractionRequired`/`NoUniqueAccount`/`Cancelled`
= 2, `Backend`/`Timeout` = 3, and `Unavailable` (3 when no backend is ready). Per-backend sources:

| Outcome | B (WinRT) | A (msalruntime) | Class |
|---|---|---|---|
| backend cannot run | activation `REGDB_E_CLASSNOTREG`/`E_NOINTERFACE`, `FindAccountProviderAsync` null | not installed, pin/signature/path/self-check failure, `Startup` error | `Unavailable` |
| needs UI | `WebTokenRequestStatus` 3 `UserInteractionRequired`, 2 `AccountSwitch` | `ResponseStatus` 2 `InteractionRequired`, 12 `UserSwitch`, 13 `AccountUnusable`, 16 `AccountNotFound` | `InteractionRequired` |
| user or app cancel | status 1 `UserCancel`; async status `Canceled` after a user action | 7 `UserCanceled`, 8 `ApplicationCanceled` | `Cancelled` |
| needs UI (A, headers 0-21) | - | 18 `AccountSwitch` | `InteractionRequired` |
| broker missing or device state | - | 19 `RequiredBrokerMissing`, 20 `DeviceNotRegistered` | `Backend` (falls through; B may still serve) |
| deadline expired | ghcp deadline (below) | ghcp deadline | `Timeout` |
| empty token on success | `Success` with empty `Token` (e.g. `wam_compat` ignored) | `GetAccessToken` empty | `Backend` |
| anything else | status 4 `AccountProviderNotAvailable`, 5 `ProviderError` (+ `ResponseError.ErrorCode`), async `Error` (`IAsyncInfo.ErrorCode`) | 0 `Unexpected`, 1 `Reserved`, 3-5 network, 6, 9-11, 14, 15, 17 `TransientError`, 21 `FallbackToNativeMsal`, any value > 21 (+ `GetErrorCode`, `GetTag`) | `Backend` |

**Deadlines.** As in msc-auth (`msc-auth.ts:79`, `signInMscAccount`): 30 s for every awaited list,
provider and silent call (B's `FindAccountProviderAsync` included) and 120 s for sign-in, plus a 90 s cap
on the whole token pass, below ghc-proxy's 120 s idle timeout (aot-and-dependencies.md "When"); all
injectable (`M365BrokerTimeouts`). On expiry the chain:
1. requests cancellation (B: `IAsyncInfo.Cancel` only; A: `MSALRUNTIME_CancelAsyncOperation`, which is
   advisory for silent calls);
2. requests cancel only under the operation's release gate, and hands ownership of every native object
   of that call to the gate: whichever party drops it to 0 (the completion, or the timeout path itself
   when the callback fired during `Cancel`) releases each exactly once (aot-and-dependencies.md "Release
   gate"). A cached account is only borrowed and stays owned by the backend's account cache;
3. returns `Timeout`, releases the single flight, and marks the backend unhealthy (rule 5);
4. counts the call as abandoned until its completion fires. At 4 outstanding abandoned calls, the backend
   is `Unavailable` until restart. At host stop, A calls `Shutdown` once when nothing is outstanding and
   the last admission release is on a caller or `Dispose` thread; with any call outstanding, or when the
   last release is the late callback's, A skips `Shutdown` (process exit reclaims).

A native call that never returns cannot hold a request: every native wait is an awaited completion,
never a blocked thread.

**Accounts.** Both backends return `M365BrokerAccount(HomeAccountId, Username, Environment)` with
`HomeAccountId = "<oid>.<tid>"`:
- A uses `GetHomeAccountId`, `GetUserName` and `GetEnvironment`.
- B uses `WebAccount.Properties["HomeOID"] + "." + ["HomeTenantId"]`, `["UPN"]`, and as `Environment`
  the host of `["Authority"]` (`login.microsoftonline.com`).
- B collapses `FindAllAccountsAsync` entries with an equal `HomeAccountId` into one account, keeping the
  first `WebAccount` for the silent call. WAM returns duplicate `WebAccount`s (different `Id`) for one
  identity (review r1, verified 2026-12-16).
- **One selection per credential (N-6).** Selection runs once, on the account list of the first
  configured backend that is `Ready`. The chosen `HomeAccountId` is pinned on the credential. Every later
  call, and every fallback backend, acquires for that `HomeAccountId` (`AcquireSilentAsync(homeAccountId)`
  matches by home id in the backend's own list). Where it is absent, the result is `NoUniqueAccount`; a
  fallback backend never selects independently. The pin is re-resolved only when the selector config
  changes or a sign-in succeeds.
  If a `Ready` backend's account listing fails with `Backend` or `Timeout` before an identity is pinned,
  rule 2 takes precedence for silent acquisition: the next `Ready` backend uses the same selection rules
  to establish the pin, which all subsequent attempts, including a recovered first backend, must honor.
- Selection (ported from msc-auth `SelectAccount`) runs on these deduplicated accounts:
  - precedence is `--msc-auth-account` > `m365.account` > `m365.upn` > the unique account in the
    authority tenant > the only account;
  - an `--msc-auth-account`/`m365.account` value matches `Username` (ordinal-ignore-case) or
    `HomeAccountId`;
  - `m365.upn` matches `Username`;
  - more than one match is `NoUniqueAccount`.
- A successful sign-in clears the slice's token cache, as `signInMscAccount` did.
- An absent, malformed or out-of-range WinRT expiry yields an unknown expiry
  (`DateTimeOffset.MinValue`), so it cannot make a token eligible for cache reuse.
- Interactive sign-in with a selected account uses B's `RequestTokenWithWebAccountForWindowAsync` or A's
  `AcquireTokenInteractivelyAsync(account)`, in both cases with prompt select-account. Without an
  account, a selector containing `@` becomes the login hint (B: `LoginHint` request property; A:
  `SignInInteractivelyAsync` `accountHint`).

The slice owns the per-identity in-memory token, re-acquisition 5 minutes before expiry, single flight
and the bounded `unavailable` cause. It has no OS dependency, and HostTests drive it through fake
backends. `ghcp m365 install [--json]` (slice `M365Command`, 0019a) uses the same `GhcpOptionsResolver`
(`UpstreamProxyMode` from `GHCP_USE_ENV_PROXY`, `extraCaCertsPath`/`GHCP_EXTRA_CA_CERTS` with
`UpstreamTrustAnchors.LoadAsync`), the shared handler factory and the chain's install entry point,
which only `msal` implements, whatever the order; it has no `--proxy-env` flag and exits 0 installed,
1 for an install failure (`Unavailable`), refused configuration or I/O error, 2 for a usage/parse or
app-dir error. `M365Command` also hosts `status`, `accounts`, `token` and `login` (0019); it prints a
token's length and expiry, never the token. `IM365TokenBroker.InstallAsync(Action<string>? notice,
CancellationToken)` receives the synchronous one-line license notice before the first download
request (stderr for `m365 install`, `[LoggerMessage]` for a background chain install).
`status` is a read-only availability/install-state check, in configured order. It never starts
installation or reports a serving backend. The four commands take `--auth-backends` and `--json`
after the subcommand; only `accounts`, `token` and `login` take `--account`. A cancelled waiter
leaves a shared silent acquisition running for other waiters; cancellation of the last waiter
releases the flight and signals the broker call.

## Naming rules (enforced)

| Rule | Check |
|---|---|
| R1 One top-level type per file; file name == type name (`Foo.cs` declares `Foo`; generic `Foo<T>` -> `Foo.cs`). A `partial` type may be split into `Foo.<Aspect>.cs` files in the same folder (e.g. `Foo.Log.cs` for `[LoggerMessage]` methods). Top-level statements are banned (they generate a shared `Program` type); entry points are explicit `<Project>Program` classes. Exempt: `GlobalUsings.cs`, `AssemblyInfo.cs`. | `naming-guard` |
| R2 Type names are unique across `src/`, `tools/`, `bench/`, `tests/` (no same simple name in two namespaces). `partial` parts must live in one folder. | `naming-guard` (duplicate type-name guard) |
| R3 Banned type-name suffixes: `Service`, `Services`, `Helper`, `Helpers`, `Manager`, `Util`, `Utils`, `Utility`, `Utilities`, `Common`, `Misc`, `Base`. | `naming-guard` (banned-suffix guard) |
| R4 Banned folder names under `src/`, `tools/`, `tests/`: `Common`, `Shared`, `Helpers`, `Utils`, `Services`, `Managers`, `Misc`, `Core`. | `naming-guard` |
| R5 Slice folders are PascalCase and unique; namespace == folder path (`Ghcp.Features.Messages`). | `naming-guard` |
| R6 HTTP slices expose `<Slice>Endpoint` (static `Map(IEndpointRouteBuilder)`) and, when logic exists, `<Slice>Handler`. | `naming-guard` (endpoint presence for folders referenced in `GhcpEndpointMap`) |
| R7 Test classes are `<Subject>Tests`; fixture folders mirror slice names in both test projects except the exact `Ghcp.CodecTests/Fixtures/AnthropicToChat`, `Ghcp.CodecTests/Fixtures/Corpus` and `Ghcp.CodecTests/Fixtures/ValidatorBoundaries` roots, which span adapters or several protocol validators. `Ghcp.CodecTests` may not reference `Microsoft.AspNetCore.TestHost`. | `naming-guard` + `lockfile-guard` |
| R8 Svelte/TS: one component per `.svelte` file, PascalCase component names unique across `ui/src`. TypeScript names use lowercase kebab-case segments under `ui/src/{lib,shell,views}` and `ui/scripts`; generated `contract.generated.ts` is excluded. | `naming-guard` (UI pass, 0017a) |
| R9 `OperatingSystem.Is*`, `RuntimeInformation.IsOSPlatform`, `RuntimeInformation.OSDescription` branching and `#if WINDOWS`-style symbols appear only under a `Platform/` folder (one per project). Interop (`LibraryImport`, `DllImport`, `NativeLibrary`, `UnmanagedCallersOnly`, `delegate* unmanaged`) appears only under `Platform/` (D16, D17). No `Microsoft.Identity.Client*` namespace appears anywhere (`dependency-guard`). | `platform-guard` |

Declaration extraction (`CSharpDeclarations.fs`) is a Roslyn-free scanner, not a single regex:

1. A lexer drops comments, regular/verbatim/raw/interpolated strings and char literals.
2. A brace-depth tracker records the depth at which each namespace body opens. File-scoped
   namespaces add no depth.
3. A type declaration is recognized only at type-member depth (the namespace body, or the body of
   an enclosing type for nested types), and only when the keyword (`class`, `struct`, `interface`,
   `enum`, `record`, `record class`, `record struct`) follows a modifier, an attribute or a
   statement boundary. Keywords inside method bodies, `where T : class/struct` constraint clauses,
   `typeof(...)`, `default(...)` and parameter lists are therefore never declarations.
4. A `delegate` declaration is read by scanning to the parameter list `(` and taking the
   identifier immediately before it (or before its `<...>`), so tuple and generic return types
   are handled.

Accuracy is pinned by harness self-test fixtures: records, generics, nested types, file-scoped and
block namespaces, `partial` aspect files, constraint clauses, tuple-returning delegates, and
keywords inside strings and comments.

## Shared kernel policy

`Kernel/` holds only types that at least two slices exchange through a seam (IR, error model,
SSE framing, JSON rewrite, wire enums, fidelity). A type used by one slice moves into that slice.
Kernel files have no I/O and no DI registrations; additions require a design-doc update in the
same PR. `Platform/` holds interfaces and per-OS implementations only, no business rules.
