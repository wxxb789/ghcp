# AOT constraints, dependencies and .NET practices

## AOT rules

| Constraint | How ghcp satisfies it |
|---|---|
| No reflection-based JSON | `JsonSerializerIsReflectionEnabledByDefault=false`; every serialized type is in a slice-owned `JsonSerializerContext`; hot paths (IR codecs, patch ops, SSE) use `Utf8JsonReader`/`Utf8JsonWriter` directly and have no DTOs. |
| Minimal API without runtime codegen | `CreateSlimBuilder` + Request Delegate Generator (on by default with `PublishAot`); generative endpoints read the body themselves (`Request.BodyReader`). |
| Configuration binding | `EnableConfigurationBindingGenerator=true`; `Bind`/`Get<T>` calls are intercepted by the source generator. |
| Options validation | `[OptionsValidator]` source-generated validators on `GhcpOptions` sections, applied with ghc-proxy's resilience contract: `accountRouting`, `m365` and `--port` are validated on start and fail it; every other section is validated per field, and an invalid field logs a warning naming the key and falls back to its default while valid siblings are kept (`GhcpOptionsResilientBinder`). |
| Logging | `[LoggerMessage]` source-gen only (in `Foo.Log.cs` partial files); templates never take token/prompt/payload parameters (security.md). |
| CLI parsing | `System.CommandLine` 2.x (trim/AOT-annotated); no reflection model binding. |
| Embedded UI | No generated source. `Ghcp.csproj` includes `artifacts/ui/**` as `EmbeddedResource` with `LogicalName="dashboard/%(RecursiveDir)%(Filename)%(Extension)"`, conditioned on the folder existing. At startup `DashboardAssetIndex` enumerates `Assembly.GetManifestResourceNames()` under `dashboard/` into a frozen dictionary (path -> identity/br/gz variants, content type, SHA-256 per file in a sibling `dashboard/manifest.json` resource written by the harness, used by `selfcheck` for integrity, not for HTTP caching: dashboard responses are `no-store`, security.md). With no assets embedded, `/dashboard*` answers 503 "Dashboard UI is not built." (ghc-proxy parity), so a clean `dotnet build` always works. |
| Globalization | `InvariantGlobalization=true`; all comparisons ordinal; `UseSystemResourceKeys=true`. |
| Warnings | `IsAotCompatible=true` on every product, tool and codec-test project (trim, AOT and single-file analyzers run during *build*); `TreatWarningsAsErrors=true`; publish runs with `-warnaserror`. `lockfile-guard` also rejects any `NoWarn`/`WarningsNotAsErrors` containing `IL2`/`IL3`. |
| Trimming features | `EventSourceSupport=false`, `HttpActivityPropagationSupport=false`, `MetricsSupport=false`. Runtime GC statistics for benchmarks come from plain BCL calls (`GC.GetTotalAllocatedBytes(true)`, `GC.CollectionCount(0..2)`, `GC.GetTotalPauseDuration()`, `Environment.WorkingSet`) behind the opt-in `--runtime-stats` endpoint (performance.md M4). No EventPipe dependency. |
| GC defaults | Workstation, non-concurrent GC, DATAS default; tuned only with evidence (Goal 0023). |

## Dependencies

Prefer BCL / shared framework. Every package is centrally versioned in `Directory.Packages.props`
with `packages.lock.json` per project and `RestoreLockedMode=true` in CI; `nuget.config` maps all
packages to nuget.org only (`packageSourceMapping`).

| Package | Used by | Why / AOT status |
|---|---|---|
| `Microsoft.AspNetCore.App` (framework reference) | `Ghcp`, `Ghcp.MockUpstream` | Kestrel, Minimal API + RDG, `IHttpClientFactory`, Options, Logging, Configuration (JSON/env/command-line providers), `System.IO.Pipelines`, STJ, `JsonSchemaExporter` (contract export tool only). |
| `System.CommandLine` | `Ghcp`, `Ghcp.LoadClient` | Subcommands/aliases (`-p`, `-g`, `-a`, `-r`, `-w`, `-v`, `-c`, `-D`, `--ghe`) matching ghc-proxy; stable 2.x, AOT-annotated. |
| `Microsoft.ML.Tokenizers` + `Microsoft.ML.Tokenizers.Data.O200kBase` + `.Cl100kBase` | `MessagesCountTokens`, `ResponsesEmulator` | Tiktoken BPE parity with `gpt-tokenizer` for the two encodings Copilot catalogs report; loaded lazily on first count. Other encodings fall back to o200k_base (ghc-proxy's own fallback for unknown encodings) with an effect counter; recorded delta. **AOT cleanliness and binary-size delta are proven in Goal 0007 (D3)**; fallback is an in-repo `TiktokenRanks` reader over embedded rank files (exempt from LOC as data). |
| `System.Security.Cryptography.ProtectedData` | `Platform/Windows` credential protector | DPAPI CurrentUser envelope for stored token values; thin P/Invoke wrapper, AOT-safe; referenced only by the Windows implementation. |
| `TUnit` | `tests/*` | See test strategy. |
| `Microsoft.AspNetCore.TestHost` | `tests/Ghcp.HostTests` only | `TestServer` for the in-memory host (JIT only). |
| `BenchmarkDotNet` | `bench/Ghcp.Benchmarks` | Micro benchmarks (JIT and NativeAOT toolchains); never referenced by product code. |

Not used: Newtonsoft.Json, MediatR, AutoMapper, Polly (recovery semantics are bespoke and
specified), Serilog, FluentValidation, YARP (passthrough needs patch ops and SSE frame patches; a
dedicated forwarder is a few hundred lines), any `Microsoft.Identity.Client*` package (MSAL.NET,
`.Broker`, `.NativeInterop`, `.Extensions.Msal`: the M365 backends call WAM and `msalruntime` directly,
so ghcp ships no non-MIT code, D17; `dependency-guard` enforces this). No third-party analyzers initially: SDK `Microsoft.CodeAnalysis.NetAnalyzers`
with `AnalysisLevel=latest-recommended`, `EnforceCodeStyleInBuild=true` and `.editorconfig`
severities.

Frontend (`ui/package.json`, pnpm, exact versions, `pnpm-lock.yaml` checked in, `packageManager`
field pins pnpm): `svelte` 5.x, `vite`, `@sveltejs/vite-plugin-svelte`, `typescript`,
`svelte-check`, `vitest`, `@testing-library/svelte`, `jsdom`, `json-schema-to-typescript`
(contract codegen), `@playwright/test` (e2e). The no-flash theme script is authored as
`ui/src/theme-init.ts` and emitted by Vite as a separate entry at the fixed path
`/dashboard/theme-init.js` (no hand-written `.js` is tracked). Svelte plugin options live inline in `ui/vite.config.ts` (`svelte({ compilerOptions })`); there is no `svelte.config.js`. Vitest uses `ui/vitest.config.ts` and Playwright `ui/playwright.config.ts`, so every config is `.ts` and `filetype-guard` needs no waiver.

## Feed, toolchain pins and 0001 verification

- `nuget.config` lists one source, `https://api.nuget.org/v3/index.json`, with `packageSourceMapping`
  mapping `*` to it. A source URL is not recorded in `packages.lock.json`, so a host that cannot reach
  `api.nuget.org` (TLS handshake failure observed on the implementation host 2026-12-16) restores the
  same packages through the V2 endpoint by passing a local, uncommitted config with `--configfile`; the
  override is never committed (AGENTS.md).
- The three AOT executables declare `RuntimeIdentifiers` = all five shipped RIDs, so the committed lock
  files carry every RID graph and a Linux or macOS CI runner restores in locked mode. `publish` restores
  the solution once (no `-r`) and then publishes each RID with `--no-restore`: NuGet treats `-r <rid>`
  as a narrowed RID set, which does not match a five-RID lock file.
- Central pins landed in 0001: `System.CommandLine` 2.0.16, `TUnit` 1.94.1 (it ships `net11.0` assets, so
  the xUnit v3 fallback was not needed) and `Microsoft.AspNetCore.TestHost` 11.0.1.
- `global.json` keeps SDK `11.0.100` (`rollForward: latestFeature`) and adds
  `"test": { "runner": "Microsoft.Testing.Platform" }`. Without the runner entry, `dotnet test` on the
  .NET 11 SDK refuses to run an MTP project ("VSTest target is no longer supported"); the entry changes
  no SDK resolution.
- The implementation host has SDK 11.0.101 and no .NET 10 SDK, so `harness-compile` (0002) was not
  exercised; the `dotnet fsi` path compiles every `.harness/*.fs` module.
- 0001 AOT verification: `publish` (win-x64) reported 0 IL2xxx/IL3xxx warnings and
  `ghcp --version` exited 0; sizes are recorded in `docs/evidence/0001-walking-skeleton.md`.

## M365 broker backends: TFM/RID mapping, WinRT WAM, msalruntime C API (D16, D17)

- **One TFM, unchanged RIDs, no new packages, no native files shipped.** Every project stays `net11.0`.
  Both backends use hand-written interop only, with no NuGet package. CsWinRT works (spike B1) but needs
  a `net11.0-windows10.0.x` TFM, which would mean conditional TFMs per RID and a second lock-file graph
  shape. `RuntimeIdentifiers`, lock files, CI matrices and the toolchain are unchanged. Every RID publishes
  exactly one file (`ghcp[.exe]` + pdb). `Ghcp.csproj` gains only `AllowUnsafeBlocks` (function pointers,
  `LibraryImport`).
- **Reachability.** Both backends live in `Platform/Windows/` behind `[SupportedOSPlatform("windows")]`,
  selected in `PlatformRegistration` behind `OperatingSystem.IsWindows()`. ILC folds that check per RID,
  so Linux and macOS link neither backend (an earlier spike saw a guarded graph dropped completely). Goal
  0019 measures the Unix delta.
- **Order.** `m365.authBackends`, default `["winrt", "msal"]`: B first, A only when B fails (slice-map.md
  `M365BrokerChain`).
- **Backend B (primary), `WinRtM365TokenBroker`: WAM through WinRT.**
  - `[LibraryImport("combase.dll")]` for `RoGetActivationFactory` and the HSTRING functions. Vtable calls
    use `delegate* unmanaged[Stdcall]`. A static native `AsyncOperationCompletedHandler<T>`
    (`[UnmanagedCallersOnly]`, agile) bridges `IAsyncOperation<T>` to `Task`. IIDs and vtable slots are
    constants read from `Windows.winmd`, and a CodecTests table pins them (spike B2: 181 lines, 0 warnings).
  - Calls: `FindAccountProviderAsync("https://login.microsoft.com", authority)`,
    `FindAllAccountsAsync(provider, clientId)`, `WebTokenRequest(provider, scope, clientId)` with
    properties `authority` and **`wam_compat=2.0`** (without it WAM returns success with an empty token),
    then `GetTokenSilentlyAsync(request[, account])`. Interactive sign-in uses
    `IWebAuthenticationCoreManagerInterop.RequestTokenForWindowAsync(hwnd, request)` with msc-auth's
    parent-window rule (`GetConsoleWindow`, else `GetForegroundWindow`). Expiry is `TokenExpiresOn`
    (seconds since 1601 UTC).
  - The backend maps a `WebAccount` to `M365BrokerAccount` (home account id `oid.tid`, username,
    environment), so selection and `m365.account` behave the same across backends. 0019 verifies this mapping.
- **Backend A (fallback), `MsalRuntimeM365TokenBroker`: the `msalruntime` C API via `LibraryImport`.**
  - *ABI* (spike C, derived from the DLL export table (70 `MSALRUNTIME_*` exports, identical names in
    the arm64 build) and from the P/Invoke metadata of NativeInterop 0.20.7, read once as a reference and
    never referenced). Rules:
    - Default x64/arm64 calling convention.
    - Strings are UTF-16 (`StringMarshalling.Utf16`).
    - Every call returns an `MSALRUNTIME_ERROR_HANDLE` (`0` = success; otherwise read `GetStatus`,
      `GetErrorCode`, `GetTag` and `GetContext`, then `ReleaseError`).
    - String getters use the two-call pattern: a null buffer returns status `InsufficientBuffer` (10)
      and the size in UTF-16 units including the NUL.
    - Async functions take an `[UnmanagedCallersOnly] void(nint result, nint callbackData)` completion
      routine and a `GCHandle` cookie, return an async handle, and the result handle arrives on a
      runtime thread.
    - Every handle has a `Release*` function. The async handle is released after completion, the result
      after reading, and each account and auth-parameters handle when done. `Startup` runs once per
      process and `Shutdown` at host stop.
  - *Function set* (`MsalRuntimeNative`, 30 entries): `Startup`, `Shutdown`, `SetIsPiiEnabled(0)`;
    `CreateAuthParameters(clientId, authority)`, `SetRequestedScopes`, `SetRedirectUri`
    (`ms-appx-web://Microsoft.AAD.BrokerPlugin/<client>`), `SetAdditionalParameter`, `ReleaseAuthParameters`;
    `DiscoverAccountsAsync`, `GetDiscoverAccountsAt`, `GetDiscoverAccountsError`,
    `ReleaseDiscoverAccountsResult`; `SignInSilentlyAsync` (default OS account), `AcquireTokenSilentlyAsync`
    (selected account), `SignInInteractivelyAsync` / `AcquireTokenInteractivelyAsync(hwnd, ...)` (dashboard
    sign-in), `ReleaseAsyncHandle`; `GetError`, `GetAccessToken`, `GetExpiresOn` (Unix seconds),
    `GetGrantedScopes`, `GetAccount`, `ReleaseAuthResult`; `GetHomeAccountId`, `GetUserName`,
    `GetEnvironment`, `ReleaseAccount`; `GetStatus`, `GetErrorCode`, `GetTag`, `GetContext`, `ReleaseError`.
    `RegisterLogCallback` is never called (no logging, no PII).
  - *ABI-stability risk.* The `msalruntime` C API is not a documented public contract. Microsoft can
    change signatures, enums or ownership rules in any NativeInterop release, and a mismatch is memory
    corruption rather than an exception. Containment:
    - The pin fixes the exact bytes (nupkg SHA-256 + file SHA-256), so an ABI change cannot arrive
      without a source change that updates `MsalRuntimePins` and the signatures together.
    - At load, `MsalRuntimeSelfCheck` resolves every one of the 30 exports by name
      (`NativeLibrary.TryGetExport`) before `Startup` (the DLL has no version resource; the hash pin is
      the version check). Any miss makes A `Unavailable` and the chain stays on B. After `Startup`, the
      first error-free `CreateAuthParameters` + `SetRequestedScopes` round confirms that the error-handle
      protocol behaves.
    - A Windows CI test loads the pinned DLL and exercises the ABI without a WAM account:
      `Startup`/`Shutdown`, auth parameters, and the error handle (`GetStatus`/`GetErrorCode`/`GetTag`/
      `GetContext`/`ReleaseError`) on a deliberately misconfigured silent sign-in. In the spike that
      returned status 9 `IncorrectConfiguration`, code `0xCAA2000B`. The test asserts only that a
      non-zero handle decodes and releases, plus the two-call string reads.
    - A version bump is its own PR: re-run spike C, update the signature table and the pins.
  - *Pins* (`MsalRuntimePins`, source constants): NativeInterop version `0.20.7`; SHA-256 of the signed
    `.nupkg` as nuget.org serves it (`f3a24b5f...4269`); per RID the zip entry path, length and SHA-256
    of `msalruntime.dll` (win-x64, `8e915c71...2ed3`) and `msalruntime_arm64.dll` (win-arm64,
    `74a06ead...05c5`). The lock-file `contentHash` excludes the package signature, so it is not usable
    as a pin (spike A2). ghcp has no `PackageReference` to NativeInterop: the version lives only in
    `MsalRuntimePins`.
  - *Fetch*: `https://api.nuget.org/v3-flatcontainer/microsoft.identity.client.nativeinterop/<v>/microsoft.identity.client.nativeinterop.<v>.nupkg`,
    then `https://www.nuget.org/api/v2/package/Microsoft.Identity.Client.NativeInterop/<v>` (redirects
    only to `https` `*.nuget.org`, at most 3). It uses the named client `nuget`, which applies
    `UpstreamProxyMode` and `extraCaCertsPath`, a 64 MB cap and a 120 s timeout. The body streams into a
    temp file and is hashed incrementally. Only the pinned zip entry is extracted, and its length must
    match. Nothing else from the package (managed assemblies, other runtimes) is written to disk.
  - *Verify*:
    1. The nupkg SHA-256 pin.
    2. The extracted file's SHA-256 pin.
    3. Authenticode: `[LibraryImport("wintrust.dll")] WinVerifyTrust(WINTRUST_ACTION_GENERIC_VERIFY_V2,
       WTD_UI_NONE, WTD_CHOICE_FILE with hFile)`.
    4. Signer policy over the chain WinVerifyTrust built (`WTHelper*`): leaf subject
       `CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US`, Code Signing
       EKU, root thumbprint `8F43288A...BCFE` (Microsoft Root Certificate Authority 2011).

    The leaf thumbprint is not pinned: it rotates (expires 2027-04-16; the signature is timestamped), and
    the hash pins already fix the bytes. Revocation is checked online at install and cache-only at load.
    `X509Certificate.CreateFromSignedFile` is obsolete (`SYSLIB0057`) and is not used.
  - *Cache*: `<app dir>/native/msalruntime/<version>/<rid>/msalruntime.dll`, a tree created with a
    protected DACL (current user + SYSTEM, no inheritance).
  - *Install, concurrency, partial files*:
    - Installs are single flight within a process.
    - Separate processes download to `.tmp-<pid>-<guid>` in the same directory, verify it, then
      `File.Move(tmp, final, overwrite: false)`. The loser deletes its temp file and uses the winner's
      file, which is verified again before load.
    - Stale `.tmp-*` files are removed at startup.
    - A truncated or corrupt file fails the hash, is deleted, and is fetched again on the next install.
  - *Load (TOCTOU)*: open the final file with `FileShare.Read` (no write or delete share), run checks 2-4
    on that handle, then `NativeLibrary.Load(absolutePath)` while the handle is held, then the self-check.
    `SetDllImportResolver` on the ghcp assembly maps the `msalruntime` library name of the
    `[LibraryImport]` declarations to that handle. This repeats on every process start. The DLL search
    order is never consulted; a foreign `msalruntime.dll` on PATH was loaded in spike A1 without this.
  - *When*: `ghcp m365 install` installs explicitly and reports. Otherwise, when B fails and A is next and
    not installed, the chain installs A in that call, bounded by the fetch timeout. Offline, or after a
    download failure, A is `Unavailable` and is not retried for 10 minutes, except through `ghcp m365 install`.
- **Rejected.**
  - MSAL.NET + `.Broker` + `.NativeInterop` (AOT-clean in spike A1, but `.NativeInterop`'s managed
    assembly is under Microsoft's non-MIT license and would be compiled into `ghcp.exe`; D17).
  - Embedding `msalruntime.dll` (D16).
  - A side-by-side DLL in the release archive (ghcp would redistribute it).
  - CsWinRT (needs a Windows TFM).
- **Guards.**
  - `platform-guard` (R9): `LibraryImport`/`DllImport`, `NativeLibrary`, `UnmanagedCallersOnly` and
    function-pointer types appear only under `Platform/`.
  - **`dependency-guard`** (new, lands with 0019 in the `lockfile-guard` family) fails when any of these
    appears:
    - a `Microsoft.Identity.Client.NativeInterop` or `Microsoft.Identity.Client.Broker` id (and, D17, any
      `Microsoft.Identity.Client*` id) in any `*.csproj`, `Directory.Packages.props`, `*.props`/`*.targets`
      or `packages.lock.json`;
    - a `Microsoft.Identity.Client*.dll` or `msalruntime*` file in any publish output;
    - a `Microsoft.Identity.Client` assembly reference or the `Microsoft.Identity.Client.NativeInterop`
      namespace string in `ghcp[.exe]` (byte scan of the published binary).

    It has a failing self-test fixture for each case.
  - `naming-guard` covers `IM365TokenBroker`, `M365BrokerChain`, `WinRtM365TokenBroker`,
    `WinRtAsyncCompletion`, `MsalRuntimeM365TokenBroker`, `MsalRuntimeNative`, `MsalRuntimeCompletion`,
    `MsalRuntimeSelfCheck`, `MsalRuntimeProvisioner`, `MsalRuntimePins`, `AuthenticodeVerifier` and
    `UnsupportedM365TokenBroker` (no banned suffix).
  - `loc-guard`: every file stays well below 800 lines.
- **Tests.**
  - No test touches WAM or nuget.org.
  - HostTests drive `M365BrokerChain` with fake backends.
  - Windows CodecTests:
    - pin the WinRT IID and vtable table;
    - run `MsalRuntimeProvisioner`, which takes its pins as a parameter, against the mock serving a
      synthetic package with test pins: tampered, truncated, oversized and wrong-hash variants, two
      concurrent installers, stale temp files and proxy routing;
    - run `AuthenticodeVerifier`, `MsalRuntimeSelfCheck` and the offline ABI test above on the real pinned
      package. The harness step `msalruntime-fetch` downloads it once into git-ignored
      `artifacts/msalruntime/` and checks it against `MsalRuntimePins`, on Windows CI only. It is a
      harness download, not a test, so tests still stay on loopback.

## .NET practices (binding)

- **HTTP client.** `IHttpClientFactory` named clients per route target, primary handler
  `SocketsHttpHandler { PooledConnectionLifetime = 5 min, PooledConnectionIdleTimeout = 90 s,
  EnableMultipleHttp2Connections = true, ConnectTimeout = 10 s, AutomaticDecompression = All,
  UseProxy = (UpstreamProxyMode == Environment), Proxy = environment proxy }`. `UpstreamProxyMode`
  is the single switch, set by `--proxy-env` or `GHCP_USE_ENV_PROXY=1` (security.md); default `Off`. The Copilot upstream dispatch (`copilot` client) uses `CopilotHttpVersion`: 2.0
  with `RequestVersionOrLower` (HTTPS negotiates h2 via ALPN, plain-HTTP mock stays 1.1). The
  GitHub token exchange (`github` client) intentionally stays on the HTTP/1.1 default. `HttpCompletionOption.ResponseHeadersRead`
  everywhere. Optional `extraCaCertsPath` (env `GHCP_EXTRA_CA_CERTS`, PEM bundle) adds trust
  anchors for upstream TLS through `SslClientAuthenticationOptions.CertificateChainPolicy`
  (`CustomTrustStore` + system roots); it never disables validation. Overall timeouts come from
  `UpstreamTimeoutPolicy` via linked `CancellationTokenSource`, not `HttpClient.Timeout`.
- **Zero-copy I/O.** Request bodies via `Request.BodyReader` into `ArrayPool<byte>` buffers (size
  cap from options); responses written to `HttpResponse.BodyWriter`; upstream bodies read with
  `PipeReader.Create(stream)`. `Span<T>`/`ReadOnlySequence<T>` over copies; `string` creation only
  at seams that need it.
- **Time.** All clocks, delays, TTLs, cooldowns and refresh timers use an injected `TimeProvider`
  (`FakeTimeProvider` in tests).
- **State.** No static mutable state; per-target state lives in `RouteTarget` objects owned by
  `RouteTargetTable`, swapped atomically. Request-scoped context flows through
  `HttpContext.Features`, not `AsyncLocal`.
- **Platform.** OS differences only through `Platform/` interfaces (slice-map.md, R9).
- **Cancellation.** Every async API takes a `CancellationToken`; `HttpContext.RequestAborted` is
  linked into the upstream token.
- **Errors.** Expected failures are `ProxyError` values; exceptions only for bugs and I/O failures,
  mapped once in a terminal middleware to the route's dialect and the parity status table.
- **Defaults.** Upstream queue concurrency 10, retries 1, recovery budget 60 s, upstream timeout
  1800 s, idle timeout 120 s (ghc-proxy defaults).
- **Build hygiene.** `Directory.Build.props`: `net11.0`, `LangVersion latest`, `Nullable enable`,
  `ImplicitUsings enable`, `TreatWarningsAsErrors`, `Deterministic`, `ContinuousIntegrationBuild`
  under CI, `RestorePackagesWithLockFile`, `SatelliteResourceLanguages=en`.
  `Directory.Packages.props`: `ManagePackageVersionsCentrally`, `CentralPackageTransitivePinningEnabled`.

## Test strategy

**Framework: TUnit.** Discovery and invocation are source-generated (no reflection scan), it runs
on Microsoft.Testing.Platform, and a TUnit project can be published with `PublishAot`. That lets
the codec, patch, SSE and fidelity suites run *as a NativeAOT binary*, the reliable way to catch
trimmed STJ metadata or AOT-only behavior in the code that matters most. xUnit v3 discovery is
reflection-based. If TUnit blocks on .NET 11 in Goal 0001, the agent records why and falls back to
xUnit v3 on MTP; only the AOT test run is lost (the AOT binary smoke stays).

| Project | Runs as | Contents | References |
|---|---|---|---|
| `tests/Ghcp.CodecTests` | JIT (`test`) and NativeAOT (`test --aot`) | IR codecs, `JsonStreamRewriter` + patch ops, per-wire patch lists, `SseFrameReader`, fidelity/selector, `JsonText` escapes | `Ghcp` (as library), TUnit; **no TestHost** |
| `tests/Ghcp.HostTests` | JIT only | in-memory host: `GhcpApplication.Create(options)` + `UseTestServer()`, mock upstream in-process via `TestServer.CreateHandler()` as the named clients' primary handler; queue/refresh scenarios with `FakeTimeProvider` | `Ghcp`, `Ghcp.MockUpstream`, TestHost, TUnit |
| harness `smoke` | published binaries per RID | fixed request script against published `ghcp` + mock (chat non-stream + stream, health, models, error statuses, dashboard 200 when UI embedded) | - |
| `ui` (Vitest) / `ui-e2e` (Playwright) | pnpm | component tests; e2e against the AOT binary + mock | - |

Test code rules: same naming/LOC/platform guards as product code; builders over ad-hoc JSON
strings; fixtures are data files; no sleeps (`FakeTimeProvider` or awaited signals); tests are
independent and parallel-safe (unique temp dirs, ephemeral ports); no test calls real GitHub,
Copilot or the internet (all base URLs point at the mock).
