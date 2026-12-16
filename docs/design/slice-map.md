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
  tools/Ghcp.ContractExport/     net11 console: exports dashboard contract JSON Schemas (run by `ui-contract`)
  bench/Ghcp.Benchmarks/         BenchmarkDotNet micro suite
  bench/scenarios/               scenario definitions + canned upstream fixtures (JSON/SSE)
  bench/baseline/                pinned ghc-proxy baseline manifest (package.json + lockfile only)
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
    GhcpEndpointMap.cs                 single route-registration source of truth (root + /v1 aliases)
    GhcpJsonContexts.cs                TypeInfoResolverChain registration of slice contexts
  Platform/                            the ONLY place allowed to branch on OS (platform-guard)
    IAppDataLocation.cs                app dir resolution (GHCP_HOME override handled here)
    ICredentialProtector.cs            token value envelope (DPAPI on Windows, identity on Unix)
    IOwnerOnlyFileStore.cs             atomic owner-only writes (0600/0700 on Unix; per-user ACL on Windows)
    IExternalProcessLauncher.cs        open URL in browser; run a child process with timeout (code --version)
    IEditorInstallProbe.cs             VS Code package.json candidate paths per OS (parity list)
    IM365TokenBroker.cs                one M365 auth backend (D16): Name, GetAvailabilityAsync, ListAccountsAsync,
                                       AcquireSilentAsync(account), SignInAsync(loginHint); returns M365BrokerToken /
                                       M365BrokerAccount / M365BrokerFailure(class, code, cause) values, never throws OS/MSAL types
                                       Windows (two backends, registered in configured order; default B then A):
                                         WinRtM365TokenBroker     B (primary): WebAuthenticationCoreManager via hand-written
                                                                  WinRT ABI (WinRtAsyncCompletion); no download
                                         MsalRuntimeM365TokenBroker A (fallback): msalruntime C API via LibraryImport
                                                                  (MsalRuntimeNative, MsalRuntimeCompletion, MsalRuntimeSelfCheck);
                                                                  MsalRuntimeProvisioner fetches the pinned nupkg, extracts only
                                                                  the DLL, MsalRuntimePins + AuthenticodeVerifier, held-handle
                                                                  absolute load + DllImport resolver
                                       Linux/macOS: UnsupportedM365TokenBroker ("M365 requires the Windows token broker")
    Windows/  Linux/  MacOs/           one implementation per interface per OS (Linux and macOS may share a
                                       `Unix*` class only when behavior is identical; it is still selected here)
    PlatformRegistration.cs            selects implementations once at startup
  Kernel/                              shared kernel: small, named, no behavior buckets
    Conversation/                      canonical IR (canonical-ir.md section 3)
    Fidelity/                          FieldFidelity FidelityTable TranslationIssue SemanticFieldList
    ProxyErrors/                       ProxyError ProxyErrorKind ProxyErrorException
    Sse/                               SseFrameReader SseFrameWriter SseFrame
    JsonRewrite/                       JsonStreamRewriter JsonPatchOperation RequestFacts RequestFactsScanner
    Wire/                              ClientProtocol UpstreamWire IClientProtocolAdapter IUpstreamWireAdapter
    Decisions/                         DecisionQuestionSet (the decisions IR shared by Decisions/SystemOne slices and wires)
  Features/
    # --- client protocol adapters (inbound, M = 3) ---
    OpenAiChatProtocol/  OpenAiResponsesProtocol/  AnthropicMessagesProtocol/
        <Protocol>RequestDecoder <Protocol>ResponseEncoder <Protocol>StreamEncoder <Protocol>ErrorEncoder
    # --- upstream wire adapters (outbound, N = 3) + non-generative wires ---
    CopilotChatWire/  CopilotResponsesWire/  CopilotMessagesWire/
        Copilot<Wire>RequestEncoder ...ResponseDecoder ...SseDecoder ...PatchList (request + frame ops)
    CopilotDecisionsWire/  CopilotSystemOneWire/
    # --- generative HTTP endpoints (thin: map -> GenerativePipeline) ---
    ChatCompletions/  Messages/  MessagesCountTokens/  Responses/  ResponsesResources/  ResponsesEmulator/
    # --- generative pipeline (one implementation for all three generative routes) ---
    GenerativePipeline/                GenerativePipelineRunner PassthroughDecision PatchedForwarder TranslatedExchange
    WireSelection/                     WireSelector WireCandidate CopilotFidelityTable
    ModelResolution/  ModelRoutingPolicy/
    # --- other API endpoints ---
    Embeddings/  ImagesGenerations/  ImagesEdits/  Decisions/  SystemOne/
    ModelsList/  Health/  TokenStatus/  UsageStatus/
    # --- upstream access ---
    UpstreamDispatch/  UpstreamAdmission/  UpstreamRecovery/  CopilotRequestHeaders/  ModelCatalog/
    RequestRateLimit/  ManualApproval/
    # --- credentials and targets ---
    GitHubTokenStore/  GitHubDeviceFlow/  CopilotTokenExchange/  GitHubEnterpriseDomain/  GhcProxyImport/
    M365Target/  M365TargetGate/  M365BrokerCredential/  AccountRouting/  AccountRegistry/
    # --- configuration ---
    GhcpConfiguration/                 GhcpOptions GhcpOptionsValidator ConfigFileStore EnvConfigurationAliases
    # --- observability & dashboard ---
    RequestCorrelation/  RequestActivity/  RequestConsoleLog/  LoopbackCors/  DashboardAccessGuard/
    DashboardShell/                    DashboardAssetEndpoint DashboardAssetIndex (built from manifest resource names)
    DashboardOverview/  DashboardRequests/  DashboardModels/  DashboardBehavior/  DashboardAccounts/  DashboardM365/
    # --- CLI commands ---
    StartCommand/  AuthCommand/  CheckUsageCommand/  DebugCommand/  SelfcheckCommand/
    ClaudeCodeLaunchLine/  UpstreamProxyFromEnv/  FailedPayloadDump/
```

Type names are indicative; the receiving goal agent may rename, but the rules below hold.

`ChatCompletionsErrorEncoder` (0001) still lives in the `ChatCompletions` slice. It is the OpenAI chat
`<Protocol>ErrorEncoder`, and it moves to `OpenAiChatProtocol` when Goal 0006 puts error encoding behind
the single terminal mapping instead of the endpoint writing it directly.

### Allowed cross-slice dependencies

| Consumer | May use |
|---|---|
| `ChatCompletions`, `Messages`, `Responses` | `GenerativePipeline` (runner entry point only) |
| `GenerativePipeline` | `*Protocol` and `*Wire` adapters via `Kernel/Wire` interfaces, `WireSelection`, `ModelResolution`, `ModelRoutingPolicy`, `UpstreamDispatch`, `RequestActivity` |
| Any upstream-calling slice | `UpstreamDispatch`, `CopilotRequestHeaders`, `AccountRouting` (current `RouteTarget`) |
| `Dashboard*` | read-only snapshot types published by the slice they project |
| Any slice | `Platform` interfaces (never implementations) |
| `StartCommand` | `CopilotTokenExchange` (exchange entry point), `GhcpConfiguration` (`GhcpRuntimeOptions`, `GhcpEnvironment`, `GhcpApiBaseUrl`) |
| `CopilotTokenExchange` | `GhcpConfiguration` (`GhcpApiBaseUrl`, `GhcpEnvironment`) |
| `M365Target`, `DashboardM365`, `StartCommand` | `M365BrokerCredential` (credential entry point: token, accounts, sign-in) |

The table lives in `.harness/slice-dependencies.txt` (landing with 0002, seeded with these rows) and
is checked by `slice-deps-guard` from `using` directives and fully qualified names: namespace
`Ghcp.Features.X` may reference `Ghcp.Features.Y` only if `(X, Y)` is listed.

### `M365BrokerCredential` slice (D15, D16)

The only consumer of the `IM365TokenBroker` backends, through one `M365BrokerChain`: the ordered
list from `m365.authBackends` (default `["winrt", "msal"]`: B first, A only when B fails; unknown or
duplicate names, or an empty list, fail startup with the other `m365` errors). For each call the chain uses the first backend whose availability is
`Ready`, and moves to the next on `Unavailable` (A not installed or offline, download or signature
failure, load or self-check failure; for B, WinRT activation failure) or on a backend-level failure (`M365BrokerFailure` class `Backend`). An account-level
answer (class `InteractionRequired` or `NoUniqueAccount`) is final, because another backend would talk
to the same WAM account state. The backend that served the last token is sticky until it fails, and the
dashboard and `debug` show it. Nothing outside the chain knows which backend ran. The slice owns
everything else once, for both backends. It implements `IUpstreamBearerSource` for the M365 target
(canonical-ir.md section 2: one adapter, so the credential axis stays 5 origins + 2 consumers). It
owns account selection, ported from the helper's rules: `--msc-auth-account` > `m365.account` (home
account id) > `m365.upn` > the unique account in the authority tenant > the only account, and an
ambiguous selector fails. It also owns the per-identity in-memory token, re-acquisition 5 minutes
before expiry, single flight, a bounded `unavailable` cause, and the interactive sign-in used by the
dashboard. Each backend maps its own errors to the shared failure classes, which map to ghc-proxy's
exit-code classes (2 = interaction required / no unique account, 3 = broker error). The slice has no
OS or MSAL dependency, and HostTests drive it through fake backends. `ghcp m365 install` (in
`StartCommand`'s CLI tree) calls the chain's install entry point, which only backend A implements. It
installs whatever the configured order is.

## Naming rules (enforced)

| Rule | Check |
|---|---|
| R1 One top-level type per file; file name == type name (`Foo.cs` declares `Foo`; generic `Foo<T>` -> `Foo.cs`). A `partial` type may be split into `Foo.<Aspect>.cs` files in the same folder (e.g. `Foo.Log.cs` for `[LoggerMessage]` methods). Top-level statements are banned (they generate a shared `Program` type); entry points are explicit `<Project>Program` classes. Exempt: `GlobalUsings.cs`, `AssemblyInfo.cs`. | `naming-guard` |
| R2 Type names are unique across `src/`, `tools/`, `bench/`, `tests/` (no same simple name in two namespaces). `partial` parts must live in one folder. | `naming-guard` (duplicate type-name guard) |
| R3 Banned type-name suffixes: `Service`, `Services`, `Helper`, `Helpers`, `Manager`, `Util`, `Utils`, `Utility`, `Utilities`, `Common`, `Misc`, `Base`. | `naming-guard` (banned-suffix guard) |
| R4 Banned folder names under `src/`, `tools/`, `tests/`: `Common`, `Shared`, `Helpers`, `Utils`, `Services`, `Managers`, `Misc`, `Core`. | `naming-guard` |
| R5 Slice folders are PascalCase and unique; namespace == folder path (`Ghcp.Features.Messages`). | `naming-guard` |
| R6 HTTP slices expose `<Slice>Endpoint` (static `Map(IEndpointRouteBuilder)`) and, when logic exists, `<Slice>Handler`. | `naming-guard` (endpoint presence for folders referenced in `GhcpEndpointMap`) |
| R7 Test classes are `<Subject>Tests`; fixture folders mirror slice names in both `Ghcp.CodecTests` and `Ghcp.HostTests`; `Ghcp.CodecTests` may not reference `Microsoft.AspNetCore.TestHost`. | `naming-guard` + `lockfile-guard` |
| R8 Svelte/TS: one component per file, PascalCase component names unique across `ui/src`. | `naming-guard` (ui pass) |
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
