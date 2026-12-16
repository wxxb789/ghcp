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
| `Microsoft.Identity.Client` 4.93.0 + `Microsoft.Identity.Client.Broker` 4.93.0 | `Platform/Windows/WindowsM365TokenBroker` only (D15) | MSAL.NET public client + WAM broker binding for the M365 gateway token, in-process. 0 IL2xxx/IL3xxx under ghcp's props with `-warnaserror` and a live WAM token from the AOT binary ([spike](../evidence/m365-auth-aot-spike.md)). Assets resolve as `lib/net8.0` and `lib/netstandard2.0` on plain `net11.0`. |
| `Microsoft.Identity.Client.NativeInterop` 0.20.7 (direct, `ExcludeAssets="native"`, `GeneratePathProperty="true"`) | same | Managed P/Invoke layer over `msalruntime` (the native WAM client). Referenced directly so its pin is central and its `runtimes/` files are never copied; the Windows binaries embed the one native file they need ("M365 broker" below). Non-MIT Microsoft license terms (open question in design.md D15). |
| `TUnit` | `tests/*` | See test strategy. |
| `Microsoft.AspNetCore.TestHost` | `tests/Ghcp.HostTests` only | `TestServer` for the in-memory host (JIT only). |
| `BenchmarkDotNet` | `bench/Ghcp.Benchmarks` | Micro benchmarks (JIT and NativeAOT toolchains); never referenced by product code. |

Not used: Newtonsoft.Json, MediatR, AutoMapper, Polly (recovery semantics are bespoke and
specified), Serilog, FluentValidation, YARP (passthrough needs patch ops and SSE frame patches; a
dedicated forwarder is a few hundred lines), `Microsoft.Identity.Client.Extensions.Msal` (no
persistent token cache, security.md). No third-party analyzers initially: SDK `Microsoft.CodeAnalysis.NetAnalyzers`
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

## M365 broker: packaging, TFM/RID mapping and native load (D15)

- **One TFM, unchanged RIDs.** Every project stays `net11.0`; there is no `net11.0-windows*` TFM and no
  multi-targeting. Broker ships only `net462`/`netstandard2.0`, and the spike ran the full WAM silent
  path on plain `net11.0`. The three packages are unconditional `PackageReference`s in `Ghcp.csproj`,
  so every RID graph in `packages.lock.json` (`net11.0` + the five shipped RIDs) contains them.
  Conditional per-RID package references would give per-RID graphs that one lock file cannot hold.
  Adding them needs one `dotnet restore --force-evaluate`. `RuntimeIdentifiers` and CI matrices are
  unchanged, and no Windows SDK or extra workload is needed beyond the existing AOT toolchain.
- **Code reachability.** MSAL types appear only in `Platform/Windows/`. `PlatformRegistration` picks
  `WindowsM365TokenBroker` behind `OperatingSystem.IsWindows()`, which ILC folds per RID, so linux-x64
  and osx-arm64 link no MSAL code. Spike run 8 dropped an equally guarded MSAL graph completely, and
  0019 measures the Unix delta on CI. The Windows class carries `[SupportedOSPlatform("windows")]` so
  CA1416 holds. `platform-guard` also rejects `Microsoft.Identity.Client*` namespaces outside
  `Platform/Windows/`.
- **Native file.** NativeAOT never bundles native libraries: `PublishSingleFile` +
  `IncludeNativeLibrariesForSelfExtract` still emits `msalruntime.dll` beside the exe. To keep one
  file, `Ghcp.csproj` embeds `$(PkgMicrosoft_Identity_Client_NativeInterop)/runtimes/<rid>/native/`
  `msalruntime.dll` (win-x64) or `msalruntime_arm64.dll` (win-arm64) as `EmbeddedResource`
  `native/msalruntime.dll`, conditioned on `RuntimeIdentifier`. Linux and macOS binaries embed nothing.
  Cost on win-x64: +6.63 MB (12.46 -> 19.09 MB; 3.55 MB managed, 3.23 MB native).
- **Load rule (fails closed).** NativeInterop P/Invokes the bare name `msalruntime`, which follows the
  DLL search order. In the spike an AOT exe with no side-by-side DLL loaded an unrelated
  `msalruntime.dll` from PATH (Git's `ucrt64in`). ghcp therefore never relies on default probing.
  On first use, `MsalRuntimeLibrary` writes the embedded bytes to
  `<app dir>/native/<sha256-16>/msalruntime.dll` (owner-only, temp + rename). It verifies the SHA-256
  of the file against the embedded bytes every process start, and replaces it on mismatch. The hash is
  computed on a handle opened with `FileShare.Read`, which stays open until the load, so the file cannot
  change between check and load. Then it
  registers `NativeLibrary.SetDllImportResolver` on the NativeInterop assembly, loading every
  `msalruntime*` name from that absolute path with `DllImportSearchPath.System32`. Any failure makes
  the target unavailable with the cause; there is no fallback to PATH. The resolver is AOT-clean and
  was exercised in the spike.
- **Rejected options.** A side-by-side DLL in the release archive breaks the single-binary rule and
  keeps the search-order risk. Hand-written WAM interop (`WebAuthenticationCoreManager` /
  `IWebAccountManager` via CsWin32 COM) needs no native file, but it is a large, unproven re-implementation of
  the broker protocol (account discovery, `ms-appx-web` redirect, MSA passthrough) with nothing to
  gain while MSAL is clean. Calling `msalruntime`'s C API directly via `LibraryImport` saves ~3.5 MB
  of managed MSAL but re-implements MSAL's glue and still needs the DLL. It is the documented
  fallback if a future MSAL release regresses AOT.
- **Guards.** `naming-guard`: the new names (`IM365TokenBroker`, `WindowsM365TokenBroker`,
  `UnsupportedM365TokenBroker`, `MsalRuntimeLibrary`, `M365BrokerCredential`) use no banned suffix.
  `loc-guard`: `msc-auth/Program.cs` is ~220 lines, so the split files stay far below 800. `platform-guard`:
  0019 adds the R9 namespace rule. `lockfile-guard`: unchanged (nuget.org only, no `IL2`/`IL3` waivers).
  The parent-window P/Invokes for interactive sign-in (`GetConsoleWindow`, then `GetForegroundWindow`)
  are `[LibraryImport]` in `Platform/Windows/`, which requires `AllowUnsafeBlocks` on `Ghcp.csproj`.
- **Tests.** No test touches WAM. Codec and host tests use a fake `IM365TokenBroker`. `ExcludeAssets="native"`
  keeps `msalruntime.dll` out of test outputs, and the Windows CI job tests `MsalRuntimeLibrary`
  extraction and replacement only.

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
