# AOT constraints, dependencies and .NET practices

## AOT rules

| Constraint | How ghcp satisfies it |
|---|---|
| No reflection-based JSON | `JsonSerializerIsReflectionEnabledByDefault=false`; every serialized type is in a slice-owned `JsonSerializerContext`; hot paths (IR codecs, patch ops, SSE) use `Utf8JsonReader`/`Utf8JsonWriter` directly and have no DTOs. |
| Minimal API without runtime codegen | `CreateSlimBuilder` + Request Delegate Generator (on by default with `PublishAot`); generative endpoints read the body themselves (`Request.BodyReader`). |
| Configuration binding | `GhcpConfigKeyRegistry` reads `config.json` per key with `JsonDocument` and strict JSON types, not the `IConfiguration` binder. Like ghc-proxy's zod schema, it rejects `"false"` as a boolean and accepts `5.0` as an integer. CLI and env use their own parsers; the three sources merge once into `GhcpOptions` with the source of each resolved value recorded (Goal 0004). |
| Options validation | An invalid ordinary top-level key warns and uses its default without discarding valid siblings. Invalid `accountRouting`, `m365` and file-sourced GitHub base URLs exit 1. `accountRouting` is served by 0013a; `gheDomain` is accepted and normalized at URL derivation by 0013b, with an invalid non-empty config value exiting 1 and an invalid `--ghe-domain` flag exiting 2. CLI parse and usage errors, including invalid `--port` and CLI/env GitHub base URLs, exit 2. The [GitHub base-URL rules](security.md#upstream-proxy-and-overrides) never fall back on invalid input. |
| Logging | `[LoggerMessage]` source-gen only (in `Foo.Log.cs` partial files); templates never take token/prompt/payload parameters (security.md). |
| CLI parsing | `System.CommandLine` 2.x (trim/AOT-annotated); no reflection model binding. |
| Embedded UI | `Ghcp.csproj` embeds `artifacts/ui/**` when `manifest.json` exists, with `LogicalName="dashboard/%(RecursiveDir)%(Filename)%(Extension)"`. No compile-time generation or frontend tool invocation. The 13 files are four raw files, four `.br` files (BCL Brotli quality 11), four `.gz` files (BCL gzip level 9), and the schema-1 manifest. The manifest lists `/dashboard/index.html` (served at `/dashboard`), `/dashboard/assets/app.js`, `/dashboard/assets/app.css` and `/dashboard/theme-init.js`, with content types and each variant's length and SHA-256. `DashboardAssetIndex` validates it at startup, not for HTTP caching. A clean `dotnet build` works without the bundle; only the shell and three asset routes then return 503. |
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
| `Microsoft.ML.Tokenizers` + `Microsoft.ML.Tokenizers.Data.O200kBase` + `Microsoft.ML.Tokenizers.Data.Cl100kBase` | `MessagesCountTokens`, `ResponsesEmulator` | **Verified in Goal 0007d (D3): the package route shipped.** Token ids equal `gpt-tokenizer@3.4.0` element for element for `o200k_base` and `cl100k_base` (46 oracle strings each, non-BMP, buffer-boundary and BOM-leading text included). U+FEFF equality is not free: the reference keys its rank map by `TextDecoder`-decoded strings, so the nine o200k and eight cl100k ranks whose bytes begin `EF BB BF` are unreachable there, and the backend neutralizes exactly those ranks in one pass over the rank stream before the byte-pair table is built (`TokenizerBackend.NeutralizeBomMerges`), which is why no `count-tokens-bom` delta exists and `TokenizerTests.BomLeadingTextIdsMatchTheGptTokenizerOracle` asserts the BOM rows. The AOT publish reports zero IL2xxx/IL3xxx warnings with no suppression. Rank data is read from the data packages' embedded `*.tiktoken.deflate` with `specialTokens: null` and a hand-written tiktoken pre-tokenizer (the project bans `Regex`), so a marker like `<|endoftext|>` counts as ordinary text where `gpt-tokenizer`'s default `encode` throws (delta `count-tokens-special-tokens`). Loaded lazily on first count; other encodings fall back to o200k_base with the `tokenizer` effect. The binary-size delta per tier-1 RID is recorded at merge from the `ghcp-<rid>` artifacts (`docs/evidence/0007d-count-tokens-tokenizer/binary-size.json`, judged by `probes/check-binary-size.ts`); the fallback that did not ship is an in-repo `TiktokenRanks` reader over embedded rank files. |
| `System.Security.Cryptography.ProtectedData` | `Platform/Windows` credential protector | DPAPI CurrentUser envelope for stored token values; thin P/Invoke wrapper, AOT-safe; referenced only by the Windows implementation. |
| `Microsoft.Extensions.TimeProvider.Testing` | `tests/Ghcp.CodecTests`, `tests/Ghcp.HostTests` (test-only) | `FakeTimeProvider` for deterministic device-flow polling, refresh schedules, retry backoff and expiry tests; never referenced by product code. |
| `Microsoft.CodeAnalysis.BannedApiAnalyzers` (5.6.0) | `Ghcp`, `tests/Ghcp.CodecTests`, `tests/Ghcp.HostTests` (analyzer only) | Enforces explicit clock and timer APIs at compile time (`RS0030`); `PrivateAssets="all"`, no runtime dependency. |
| `TUnit` | `tests/*` | See test strategy. |
| `TUnit.Core` | `tests/Ghcp.TestEgress`, `tests/Ghcp.TestEgress.Canary` | Hook attributes and `TestContext` only (the detector never runs tests). Central pin equal to `TUnit` 1.94.1. |
| `Microsoft.AspNetCore.TestHost` | `tests/Ghcp.HostTests` only | `TestServer` for the in-memory host (JIT only). |
| `YamlDotNet` | `tests/Ghcp.HostTests` only | Test-only parser for `CaptureWorkflowTests`, which reads `.github/workflows/corpus-capture.yml` through YamlDotNet's representation model (no regex, no string scraping); never referenced by an AOT executable or by CodecTests. Operator decision 2026-12-19. `18.1.2` clears advisory GHSA-r5w3-c3gf-w53h (CVE-2026-142212, recursive node hashing stack exhaustion, affected < 18.1.2), 2026-12-24. |
| `BenchmarkDotNet` | `bench/Ghcp.Benchmarks` | Micro benchmarks (JIT and NativeAOT toolchains); never referenced by product code. |
| `Markdig` | `.harness/analyzers/Ghcp.HarnessAnalyzers.fsproj` (analyzer child only) | Markdown parser for `SCRAPE.primitive-doc`, `SCRAPE.rule-doc` and the parser-rule tables; never referenced by product code. |
| `Microsoft.CodeAnalysis.BannedApiAnalyzers` | every C# project via `Directory.Build.props` (`PrivateAssets=all`) | Enforces `BannedSymbols.txt` (production) and `tests/BannedSymbols.txt` (tests) with RS0030. The build exempts generated code so `[LoggerMessage]` partial methods can use the generator's logging factories; the guard also checks original compile inputs even when marked as generated. Build-time analyzer only, never shipped. |

Tool projects: `tools/Ghcp.LoadClient` and `tools/Ghcp.ContractExport` are unshipped `net11.0`
executables (no `PublishAot`/RID declarations, lockfiles committed); `tools/Ghcp.MockUpstream` is the
smoke/test upstream. `tools/Ghcp.ContractExport` uses the BCL `System.Text.Json.Schema.JsonSchemaExporter`
over the source-generated dashboard contract contexts, adds no NuGet package, and is invoked by the
`ui-contract` harness command.

The analyzer host uses the selected SDK's own copies of Roslyn (`<RoslynTargetsPath>/bincore/Microsoft.CodeAnalysis*.dll`)
and FSharp.Compiler.Service (`<sdk>/FSharp/FSharp.Compiler.Service.dll`); neither is a NuGet package.
`Markdig` is the only third-party parser package linked by the analyzer project.

Goal 0014b adds no package and no serializer context: the Decisions and System One validators, native
and translated wire adapters, and upstream error normalizer use the BCL, `Utf8JsonWriter`/`Utf8JsonReader`
and the kernel JSON rewriters; all types were checked by the AOT/trim analyzers in the Codec AOT test build.

Goals 0021a/0021b add no package: `debug`/`selfcheck` use source-generated STJ contexts, the read-only
msalruntime verification reuses `MsalRuntimeLoader.VerifyFile(load:false)`, and release packaging uses
BCL `ZipArchive`/`TarWriter`/`SHA256`. `selfcheck`'s dashboard integrity probe verifies the
`dashboard/manifest.json` resource when 0017 embeds UI and passes on builds without embedded UI.

Not used: Newtonsoft.Json, MediatR, AutoMapper, Polly (recovery semantics are bespoke and
specified), Serilog, FluentValidation, YARP (passthrough needs patch ops and SSE frame patches; a
dedicated forwarder is a few hundred lines), any `Microsoft.Identity.Client*` package (MSAL.NET,
`.Broker`, `.NativeInterop`, `.Extensions.Msal`: the M365 backends call WAM and `msalruntime` directly,
so ghcp ships no non-MIT code, D17; `dependency-guard` enforces this), runtime `Regex` in product code
(all ten `[GeneratedRegex]` members are BCL validators; `BannedApiAnalyzers` keeps them out). No
third-party analyzers initially: SDK `Microsoft.CodeAnalysis.NetAnalyzers` with
`AnalysisLevel=latest-recommended`, `EnforceCodeStyleInBuild=true` and `.editorconfig` severities,
plus `Microsoft.CodeAnalysis.BannedApiAnalyzers` from 0002d.

Frontend build and test dependencies (`ui/package.json`, checked-in `ui/pnpm-lock.yaml`):
`svelte` 5.57.3, `vite` 8.3.5,
`@sveltejs/vite-plugin-svelte` 7.3.1, `typescript` 5.9.3, `svelte-check` 4.7.7, `vitest` 5.0.5,
`@testing-library/dom` 10.4.2, `@testing-library/jest-dom` 7.0.1, `@testing-library/svelte` 5.4.2,
`@testing-library/user-event` 14.6.8, `jsdom` 30.1.3, `json-schema-to-typescript` 16.0.0 and
`@playwright/test` 1.66.1 (e2e in 0017b/0018). `@types/node` 24.9.2 is dev-only and supplies Node types
for `ui/scripts/*.ts` and tool configuration. There is no new NuGet package. CI installs Node
24.24.0 (`engines.node`) through `actions/setup-node` and pnpm 10.34.10 (`packageManager`) through
`pnpm/action-setup` with `standalone: true`. The harness needs the native executable on PATH;
`Proc` does not resolve the Windows `pnpm.cmd` shim. Vite and Vitest configs are TypeScript.
The Playwright browser is never shipped and never enters the AOT binary: the `ui-e2e` job runs
`pnpm install --frozen-lockfile` and `pnpm exec playwright install --with-deps chromium` in `ui/`
before `build.fsx ui-e2e`; `ui-e2e` itself only spawns the literal `pnpm` executable and fails with
a message naming that install command when the Chromium build is missing. Its `results.json` and ten
screenshots (0017b: four, 0018: ten, including the routed account/model/behavior views) are CI artifacts, never package content.
The [dashboard build](dashboard-ui.md#build-and-policy) enforces gzip budgets (bytes): JavaScript
58,200 soft / 60,500 hard for `app.js` and `theme-init.js` combined; CSS 12,000 soft / 20,000 hard.

The Goal 0015 Responses emulator adds no package: its 60 s lazy sweep timer uses `TimeProvider`
(`CreateTimer`) and its `input_tokens` estimator reuses the embedded `Microsoft.ML.Tokenizers`
encodings selected through `TokenizerBackend`.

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
- 0002 lands the .NET 10 SDK pin `.harness/dotnet10-sdk.txt` = `10.0.405`, the SDK that ships
  `Microsoft.NETCore.App.Ref` 10.0.16, the ref pack the pinned .NET 11.0.101 SDK expects for
  `net10.0`. `.harness/Ghcp.Harness.fsproj` (`net10.0`, `FSharp.Core` 11.0.101, its own
  `packages.lock.json`) is built by `gate --group build` as `harness-compile`, which also fails on a
  `Microsoft.NETCore.App.Ref` `PackageDownload` in `.harness/obj/project.assets.json`. The
  implementation host has SDK 11.0.101 and ref pack 10.0.16 but no .NET 10 SDK, so the local run
  exercises the build and the no-download rule while the pin/ref-pack consistency step is enforced
  in CI, where `setup-dotnet` installs `10.0.405`.
- Goal 0007 compiles analyzers in `.harness/analyzers/Ghcp.HarnessAnalyzers.fsproj` and runs them in a
  child `dotnet fsi` at the repo root. It loads the selected SDK's own Roslyn (`Roslyn/bincore`) and
  FCS (`FSharp`) assemblies, not NuGet packages.
- `tests/Ghcp.CodecTests` sets `PublishAot` and `RuntimeIdentifiers` (the five shipped RIDs) so
  `test --aot` publishes for the host RID with `--no-restore` from a lock file that carries every RID
  graph, and requires the same test count as the JIT run.
- `BenchmarkDotNet` 0.15.8 (central version) is used by `bench/Ghcp.Benchmarks`, which targets
  `net10.0` and compiles the SSE sources directly: the package cannot drive its toolchain on a .NET
  11 host (`GetRuntimeVersion not implemented for NotRecognized`). It is never referenced by product
  code, and `test --aot`/`publish` ignore it.
- 0001 AOT verification: `publish` (win-x64) reported 0 IL2xxx/IL3xxx warnings and
  `ghcp --version` exited 0; sizes are recorded in `docs/evidence/0001-walking-skeleton.md`.

## M365 broker backends: TFM/RID mapping, WinRT WAM, msalruntime C API (D16, D17)

- **One TFM, unchanged RIDs, no new packages, no native files shipped.** Every project stays `net11.0`.
  Both backends use hand-written interop only, with no NuGet package. CsWinRT works (spike B1) but needs
  a `net11.0-windows10.0.x` TFM, which would mean conditional TFMs per RID and a second lock-file graph
  shape. `RuntimeIdentifiers`, lock files, CI matrices and the toolchain are unchanged. Every RID publishes
  exactly one file (`ghcp[.exe]` + pdb). `Ghcp.csproj` gains only `AllowUnsafeBlocks` (function pointers,
  `LibraryImport`).
- **M365 route target and header profile (0019b).** `M365Target`, `M365TargetGate`,
  `CopilotRequestHeaders.M365Headers` and the `UpstreamHeaderProfile` switch add no package and no
  reflection: catalog payloads use the source-generated `M365CatalogJsonContext` (STJ only), and
  target headers/state are plain typed code. NativeAOT/trimming warnings stay at zero, including
  the AOT Codec test run.
- **M365 dashboard slice and schema regeneration (0019c).** `DashboardM365` uses the existing
  source-generated STJ context and dashboard guard/error helpers; the M365 registry/config changes
  add no package and no reflection. The contract export catalog stays at 10 files, with
  `dashboard-{accounts,models,overview}.schema.json` regenerated for the M365 value sets.
- **Reachability.** Both backends live in `Platform/Windows/` behind `[SupportedOSPlatform("windows")]`,
  selected in `PlatformRegistration` behind `OperatingSystem.IsWindows()`. ILC folds that check per RID,
  and evidence "Fold test" shows a guarded MSAL graph removed from a win-x64 binary. Goal 0019 measures
  the Unix delta (<= 0.2 MB; 0019a keeps it in that budget).
- **Order.** `m365.authBackends`, default `["winrt", "msal"]`: B first, A only when B fails (slice-map.md
  `M365BrokerChain`).
- **Backend B (primary), `WinRtM365TokenBroker`: WAM through WinRT.**
  - `[LibraryImport("combase.dll")]` for `RoGetActivationFactory` and the HSTRING functions. Vtable calls
    use `delegate* unmanaged[Stdcall]`. A static native `AsyncOperationCompletedHandler<T>`
    (`[UnmanagedCallersOnly]`, agile) bridges `IAsyncOperation<T>` to `Task`. IIDs and vtable slots are
    constants (spike B2: 181 lines, 0 warnings). The interactive call's riid is
    `IAsyncOperation<WebTokenRequestResult>` `0a815852-7c44-5674-b3d2-fa2e4c1e46c9`. A Windows CodecTests
    test derives the WinRT GUIDs and method ordinals from `%WINDIR%\System32\WinMetadata\Windows.Security.winmd`
    and `Windows.Foundation.winmd` (present on every Windows host) with `System.Reflection.Metadata`,
    computes the pinterface IIDs (WinRT SHA-1 v5 algorithm), and compares them with the constants. Off
    Windows it is skipped and reported as skipped. Excluded by name: `IWebAuthenticationCoreManagerInterop`
    `{F4B8E804-811E-4436-B69C-44CB67B72084}` and its `RequestTokenForWindowAsync` /
    `RequestTokenWithWebAccountForWindowAsync` slots. The interface is not in any winmd; it inherits
    `IInspectable`, so the methods occupy zero-based slots 6 and 7. CodecTests derive the IID and slots
    from Windows SDK 10.0.26100's `um/WebAuthenticationCoreManagerInterop.h` (or a pinned excerpt)
    and exercise both function-pointer signatures through the fake WinRT layer.
  - *Ownership and threading* (`WinRtHString`, `WinRtRef` disposable wrappers):
    - ghcp deletes every HSTRING it creates after the call, and deletes out-HSTRINGs after reading them;
    - every out-interface is released by the caller;
    - the timeout path calls only `IAsyncInfo.Cancel`. Every terminal step runs in the handler's `Invoke`,
      whatever the status: `GetResults` (Completed only) or `IAsyncInfo.ErrorCode` (Error), release the
      result, then `Close` (tolerating `E_ILLEGAL_METHOD_CALL`) and `Release`;
    - the handler state owns the request, account and provider references until `Invoke`, as backend A's
      operation does. A cached `WebAccount` or provider follows A's account-cache gate (N5-1): the cache
      owns one `AddRef` and one count reference; a borrower increments the entry count by CAS only if it
      is > 0 (else a cache miss), then `AddRef`s its own reference. Both that reference and the count
      borrow are returned together, in `Invoke`, or in the start path when `GetTokenSilentlyAsync`,
      `RequestToken*ForWindowAsync` or `put_Completed` fails synchronously with an HRESULT, so `Invoke`
      never runs (N5-4, N6-2). The timeout path first `AddRef`s the async operation, under the same interlocked
      gate as A (taken only while `Invoke` has not finished), then calls `Cancel`, then `Release`s it. So
      `Cancel` never reaches an operation that `Invoke` already closed and released. Abandoned operations are capped the same way (4 -> `Unavailable` until restart).

    Calls run on any MTA thread with no `RoInitialize`: the .NET thread pool is MTA, and review r1
    verified a silent token from a pool thread. No STA is needed; interactive calls pass an explicit HWND.
  - Calls: `FindAccountProviderAsync("https://login.microsoft.com", authority)`,
    `FindAllAccountsAsync(provider, clientId)`, `WebTokenRequest(provider, scope, clientId)` with
    properties `authority` and **`wam_compat=2.0`** (without it WAM returns success with an empty token),
    then `GetTokenSilentlyAsync(request[, account])`. Interactive sign-in uses
    `IWebAuthenticationCoreManagerInterop.RequestTokenForWindowAsync(hwnd, request)` or, with a selected
    account, `RequestTokenWithWebAccountForWindowAsync(hwnd, request, account)`, with msc-auth's
    parent-window rule (`GetConsoleWindow`, else `GetForegroundWindow`). Expiry is `TokenExpiresOn`
    (seconds since 1601 UTC).
  - Account mapping and duplicate collapse: slice-map.md "Accounts".
  - *Risk: `wam_compat=2.0`* is an undocumented AAD WAM plugin property found empirically. If a Windows
    update changes it, the symptom is `Success` with an empty token, which the chain classifies as
    `Backend`, so A serves. The 0019 evidence plan keeps a dated live check.
- **Backend A (fallback), `MsalRuntimeM365TokenBroker`: the `msalruntime` C API via `LibraryImport`.**
  - *ABI source (provenance).* Every declaration is transcribed from Microsoft's public headers
    `MSALRuntime*.h` (11 files, each headed "Copyright (c) Microsoft Corporation. Licensed under the MIT
    License."). They ship in Microsoft's own `pymsalruntime` source distributions on PyPI
    (`pymsalruntime-0.15.0a1.tar.gz` `build_resources/`; package metadata `License: MIT`, author Microsoft
    Corporation; fetched 2026-12-16; evidence "Provenance"). The DLL export table is used only to confirm
    that each declared name exists (names only). No knowledge from any Microsoft-licensed package's
    managed code is used. Rules from the headers:
    - Calling convention: the platform default (`MSALRUNTIME_API` is `__stdcall` on Win32, the x64/arm64
      default).
    - Strings are `os_char` = `wchar_t` (UTF-16) on Windows.
    - Integers: `int32_t` sizes and indices, `int64_t` error code and expiry, and `bool_t` = `int`.
    - Every call returns an `MSALRUNTIME_ERROR_HANDLE` (`MSALRUNTIME_SUCCEED` = 0); otherwise read
      `GetStatus`/`GetErrorCode`/`GetTag`/`GetContext`, then `ReleaseError`.
    - String getters take `bufferSize` = "number of characters + null terminator" and return
      `InsufficientBuffer` (10) with the needed size.
    - Completion is `void (*)(MSALRUNTIME_AUTH_RESULT_HANDLE, void* callbackData)`; discover-accounts has
      its own routine of the same shape.
    - Every handle type has a `Release*`.
    - `Startup` "must be called before calling any MSALRuntime functions" and pins the DLL. `Shutdown`
      "must be called ... before unloading".
    - `CancelAsyncOperation` is documented for interactive flows ("the callback ... will be returned
      with Cancel status"). For a silent call the spike shows it is advisory: the callback still fired
      30 ms later, carrying a token.
  - *Attribution (R3-4).* `MsalRuntimeNative.cs` starts with a comment carrying the full MIT notice
    ("Copyright (c) Microsoft Corporation" + permission text), the source
    `pymsalruntime-0.15.0a1.tar.gz` `build_resources/MSALRuntime*.h` and its SHA-256 `7c130097...190d`.
    `THIRD_PARTY_NOTICES.md` (repo root, lands with 0019a) carries the same entry. `release.yml` (0021b)
    packs that file next to `ghcp[.exe]` in every release archive. That file is a text notice, not code,
    so the single-binary rule holds.
  - *Function set* (`MsalRuntimeNative`, 33 entries, all from the headers): `Startup`, `Shutdown`,
    `SetIsPiiEnabled(int32_t 0)`; `CreateAuthParameters(clientId, authority, out)`, `SetRequestedScopes`,
    `SetRedirectUri` (`ms-appx-web://Microsoft.AAD.BrokerPlugin/<client>`), `SetAdditionalParameter`,
    `ReleaseAuthParameters`; `DiscoverAccountsAsync`, `GetDiscoverAccountsAt(result, int32_t, out)`,
    `GetDiscoverAccountsError`, `ReleaseDiscoverAccountsResult`; `SignInSilentlyAsync` (default OS
    account), `AcquireTokenSilentlyAsync` (selected account), `SignInInteractivelyAsync` /
    `AcquireTokenInteractivelyAsync(WINDOW_HANDLE, ...)` (dashboard sign-in), `ReleaseAsyncHandle`,
    `CancelAsyncOperation`; `GetError`, `GetAccessToken`, `GetExpiresOn` (Unix seconds),
    `GetGrantedScopes`, `GetAccount`, `ReleaseAuthResult`; `GetHomeAccountId`, `GetUserName`,
    `GetEnvironment`, `ReleaseAccount`; `GetStatus`, `GetErrorCode`, `GetTag`, `GetContext`,
    `ReleaseError -> bool_t`. `RegisterLogCallback` is never called (no logging, no PII).
  - *AOT interop shape.* The completion callback is a static
    `[UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]` method passed as a
    `delegate* unmanaged[Cdecl]` function pointer; the cookie is a normal `GCHandle`, freed exactly
    once per CL-1/CL-9. There is no `Marshal.GetFunctionPointerForDelegate` and no delegate
    marshalling. `os_char*` parameters use `StringMarshalling.Utf16`. Bindings stay lazy because
    there is no `DirectPInvoke` item for `msalruntime`, so the import always goes through the
    process resolver; the AOT ABI run (`test --aot`, win-x64) is the proof of this shape.
  - *Ownership and abandon (N-2).*
    - Each acquisition is one `MsalRuntimeOperation` that owns its auth-parameters handle, the async
      handle and the `GCHandle` cookie, and borrows the account handle.
    - **Account cache (N4-2, N5-1).** The cache owns each `MSALRUNTIME_ACCOUNT_HANDLE` (MSALRuntime has
      no AddRef for it) through the same gate pattern as operations. The entry's interlocked count starts
      at 1, the cache's own reference. A borrow (before the start call) is a CAS increment only if the
      count is > 0; a failed CAS is a cache miss and the account is re-resolved. After a successful
      borrow the borrower re-checks `evicted`; if set, it returns the borrow and treats it as a miss
      (N6-5). Eviction (a call on the entry failed, or the pin changed) first wins a per-entry CAS
      `evicted` flag, then removes the entry by key **and** identity (`TryRemove(KeyValuePair)`), then
      drops the cache's reference; a loser of the CAS does nothing (N6-1). Insertion never overwrites a
      live entry: it runs under the single flight and evicts the old entry first. A borrower returns its borrow by decrement
      where the operation would otherwise release. Whoever drops the count to 0 calls `ReleaseAccount`,
      so an abandoned borrower defers the release to its own late completion. The operation gate never
      releases the account itself.
    - **Release gate (R3-1).** The operation holds an interlocked reference count that starts at 2: one
      reference for "start call returned", one for "completion fired". A third reference, `cancel`, is
      taken only by the timeout path, and only while the count is still above 0.
      - The start call stores the out-handle, then drops its reference.
      - `OnComplete` reads and releases the result handle, then drops its reference.
      - The deadline is armed only after the start call returns (N4-3). The timeout path increments the
        count only if it is still > 0 (CAS loop), calls `CancelAsyncOperation` only if the published
        handle is non-zero (never `Cancel(0)`), releases any error handle `Cancel` returns, then drops
        that reference.
      - Whoever drops the count to 0 releases the async handle, returns the account borrow, releases the
        parameters and frees the cookie. That can be the timeout path itself, when the callback fired
        during `Cancel`.
      - **Start failure (N4-1).** When the start call returns an error handle, the start path drops its
        own reference and the callback reference, and whoever reaches 0 does the releases at once: the
        async handle if non-zero, the parameters, the account borrow, the cookie. The callback reference is
        dropped exactly once: `OnComplete` and the start-failure branch each set a per-operation
        interlocked `callbackDropped` flag (CAS 0 -> 1) and drop that reference only if they won, so a
        callback fired synchronously inside a start call that then returns an error leaves the count at 0,
        never below. The result is published only after the start call returns, and a start error wins
        (N5-3, N6-3): `OnComplete` only stores its outcome; on a start error the start path releases any
        stored result handle and publishes the mapped error; on a start success, whichever of
        start-return and `OnComplete` runs second publishes the stored outcome. It frees the cookie at
        once except for a start call not yet verified under 0019a CL-9, which keeps the cookie until a
        callback or process exit (N6-4). With `keepStartErrorCookie=true`, that retained callback
        reference also keeps the operation admitted until its callback arrives, so this configuration
        never calls `Shutdown` (a missing callback pins admission; a late callback's last release is
        skipped on the callback thread). It maps the error immediately, never
        waits for a callback, arms no deadline and never counts as abandoned. This is the measured
        behavior of the pinned DLL, not a header contract (the headers say nothing): with an invalid
        handle, `SignInSilentlyAsync` and `AcquireTokenSilentlyAsync` return status 6 **and** a non-zero
        async handle, and the callback never fires (evidence "Start-call failure").

      So `ReleaseAsyncHandle` never runs before the out-handle is published (a callback fired
      synchronously inside the start call just drops its reference first). It never runs while `Cancel`
      is in flight, and `Cancel` is skipped once both other references are gone.
    - On deadline, ghcp requests cancel as above and returns `Timeout`. A completion that fires after the
      timeout path has finished owns the result and does every release; in the concurrent case the
      releases happen exactly once, by whichever party reaches 0.
    - The party that drops the last reference commits its outcome under the operation lock before it
      releases admission, and `Abandon` prefers that committed outcome over `Timeout`; `completion` is
      published after the admission release. A deadline that fires while that release is still in
      flight therefore returns the received result, counts no abandonment and leaves a decoded value
      (the discover batch) with the caller. The callback's release may still be in flight after the
      caller returns; if it is last after a concurrent `Dispose`, it runs on the callback thread and
      skips `Shutdown`, the safe direction above. Start-error and keep-cookie publishing are unchanged.
    - Outstanding abandoned operations are counted through the shared `BrokerAbandonment` (renamed
      from `WinRtAbandonment`, with no second copy). At 4, A is `Unavailable` until restart.
    - At host stop, `Shutdown` is called once when no operation is outstanding, the last admission
      release runs on a caller or `Dispose` thread, and no completion callback has been observed on
      this broker. Once any callback-based operation on the broker enters its native completion
      callback, the broker never calls `Shutdown` and defers cleanup to process exit: a managed
      release inside the callback cannot prove the unmanaged callback frame has unwound on that
      thread, so another thread racing `Dispose` must not call into MSALRuntime while it is still
      returning. A release inside any native callback also never calls `Shutdown`.
  - *ABI-stability risk.* The C API is published only as headers inside a Python interop package; it has
    no stability promise. The headers were last published in an sdist at 0.15.0a1 (2024-03); later
    releases are wheels only. The pinned DLL is 0.20.7, so the declarations are checked against the
    newer build as follows:
    - The pin fixes the exact bytes, so an ABI change cannot arrive without a source change.
    - At load, `MsalRuntimeSelfCheck` resolves all 33 exports by name (`NativeLibrary.TryGetExport`)
      before `Startup` (the DLL has no version resource; the hash pin is the version). Any miss makes A
      `Unavailable`, and under the default order the chain stays on B.
    - `MSALRUNTIME_RESPONSE_STATUS` 0-21 is defined in the 0.15.0a1 headers and is byte-identical in the
      0.14.2 headers and in a 0.20.6 header copy (evidence). The mapping table covers all 22 values, plus
      "> 21" (slice-map.md "Failure classes").
    - The offline ABI test below runs against the pinned DLL.
    - A version bump is its own PR: re-run spike C, re-check the headers and the pins.
  - *Offline ABI test* (Windows CI, no WAM, no network; N-3):
    - Load the pinned DLL and run `Startup`.
    - Call `SetRequestedScopes(0, "x")` (null handle). The spike returned a local error handle,
      status 6 `ApiContractViolation`. Assert decode via `GetStatus`/`GetErrorCode`/`GetTag`, the
      two-call `GetContext`, and `ReleaseError` returning non-zero.
    - Run `CreateAuthParameters` + `SetRequestedScopes` + `ReleaseAuthParameters` on a valid handle,
      then `Shutdown`.
    - No `SignIn*`/`AcquireToken*`/`DiscoverAccounts*` call runs in CI.
    - If `Startup` fails on the Server runner, the test fails with that cause. It is not skipped: the
      0019a activation check runs it once on `windows-latest` first.
  - *Pins* (`MsalRuntimePins`, source constants): NativeInterop version `0.20.7`; SHA-256 of the signed
    `.nupkg` as nuget.org serves it (`f3a24b5f...4269`), a cheap pre-parse gate. If nuget.org re-signs
    packages (it did in 2018), this pin fails and A is `Unavailable` with cause `nupkg pin mismatch` (B
    keeps serving) until a ghcp release re-pins. The real integrity checks are the file hash and
    Authenticode. Per RID the zip entry path, length and SHA-256 of `msalruntime.dll` (win-x64,
    `8e915c71...2ed3`) and `msalruntime_arm64.dll` (win-arm64, `74a06ead...05c5`), plus the SHA-256 of
    the first 4 KiB (`Prefix4KSha256`) and of the unsigned image, so `dependency-guard` can reject an
    embedded image without the DLL bytes. The lock-file `contentHash` excludes the package signature, so
    it is not usable as a pin (spike A2). ghcp has no `PackageReference` to NativeInterop: the runtime
    constants live in `MsalRuntimePins`, and the native fetch/dependency-guard manifest in
    `.harness/msal-pins.json` carries the same values. A Windows CodecTest asserts every manifest field
    (`version`, `packageSha256`, each RID's `zipPath`, `length`, `fileSha256`, `prefixSha256`,
    `unsignedImageSha256`) and both feed URLs match `MsalRuntimePins` exactly, so a pin bump updates
    both files in the same PR. `NativeInteropFetch.readPins` validates the manifest fail-closed
    (three-part numeric semver, 64-character lowercase hex SHA-256 hashes, positive lengths, non-empty
    zip paths, exactly `win-x64` and `win-arm64`). `dependency-guard` allows the package-id and feed
    string literals only in the four documented constant initializers of `MsalRuntimePins.cs`; any
    concatenated or interpolated constant spelling a `Microsoft.Identity.Client*` package name outside
    that file is rejected through Roslyn's semantic constant value, not token text alone.
  - *Fetch*: `https://api.nuget.org/v3-flatcontainer/microsoft.identity.client.nativeinterop/<v>/microsoft.identity.client.nativeinterop.<v>.nupkg`,
    then `https://www.nuget.org/api/v2/package/Microsoft.Identity.Client.NativeInterop/<v>` (redirects
    only to `https` `nuget.org` or `*.nuget.org`, at most 3). It uses the shared-factory named client
    `nuget` (`CopilotHttpClientSetup.NuGetClientName`), which applies `UpstreamProxyMode`,
    `extraCaCertsPath`, a 64 MB streaming cap, a 120 s timeout and `AllowAutoRedirect = false`; the
    provisioner follows redirects through the predicate. The body streams into a temp file and is
    hashed incrementally; a declared `Content-Length` over the cap is refused before reading, and a
    running count stops the read. Only the pinned zip entry is extracted into a counted stream that
    stops at the pinned length + 1: an entry whose declared `ZipArchiveEntry.Length` or actual inflated
    length differs from the pin is refused before/without a hash, and no file is left behind. Nothing
    else from the package (managed assemblies, other runtimes) is written to disk.
    Every transport or body failure of the package fetch is classified into one stable,
    non-localized cause, `could not read package: <kind>` (`length-mismatch`, `connection-reset`,
    `timeout`, `http-status`, `tls`, `connection`, `limit`, `redirect`), with the raw exception kept
    only as the inner exception; the nupkg hash mismatch keeps the cause `nupkg pin mismatch`.
  - *Verify*:
    1. The nupkg SHA-256 pin.
    2. The extracted file's SHA-256 pin.
    3. Authenticode: `[LibraryImport("wintrust.dll")] WinVerifyTrust(WINTRUST_ACTION_GENERIC_VERIFY_V2,
       WTD_UI_NONE, WTD_CHOICE_FILE with hFile)`.
    4. Signer policy over the chain WinVerifyTrust built (`WTHelper*`): leaf subject
       `CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US`, Code Signing
       EKU, root thumbprint `8F43288A...BCFE` (Microsoft Root Certificate Authority 2011).

    The leaf thumbprint is not pinned: it rotates (expires 2027-04-16; the signature is timestamped), and
    the hash pins already fix the bytes. Revocation (`RevocationMode`, internal constructor parameter)
    is honored only at install (online when `RevocationMode.Online`). **Load-time verification always
    uses `WTD_REVOKE_NONE` + `WTD_CACHE_ONLY_URL_RETRIEVAL`**, whatever `RevocationMode` is: the bytes
    are pinned and were revocation-checked at install, and checking revocation at load would make A
    `Unavailable` once the cached CRL expires (`CRYPT_E_REVOCATION_OFFLINE` under cache-only retrieval).
    CryptoAPI fetches CRL/OCSP through the system (WinInet) proxy, not `UpstreamProxyMode`.
    `CRYPT_E_REVOCATION_OFFLINE` / `CERT_E_REVOCATION_FAILURE` at install is accepted with a recorded
    warning, because the file hash is pinned. Any other trust error is a failure. Tests calling the
    real verifier use `RevocationMode.None` or load-time flags; install-policy tests use a fake
    verifier, so no test reaches a CRL. `X509Certificate.CreateFromSignedFile` is obsolete
    (`SYSLIB0057`) and is not used. The verifier is split into (1) the `WinVerifyTrust` call on the held
    handle, (2) chain extraction via `WTHelperProvDataFromStateData`/`WTHelperGetProvSignerFromChain`
    into `X509Certificate2`s by encoded bytes, (3) a pure signer policy (exact leaf subject, Code
    Signing EKU, pinned root SHA-1 thumbprint, chain length >= 2) and (4) a pure HRESULT-to-outcome
    map. (3) and (4) are tested offline with in-memory chains from `TestCertificateAuthority`; (1) and
    (2) run positively only on the pinned DLL from the git-ignored cache and negatively on a byte-flipped
    copy and a catalog-signed `System32` file read in place.
  - *Cache*: `<app dir>/native/msalruntime/<version>/<rid>/<entry file name>` (`msalruntime.dll` on
    win-x64, `msalruntime_arm64.dll` on win-arm64; the name is never changed). ghcp creates
    `<app dir>/native` and everything below it with a protected DACL (current user + SYSTEM, no
    inheritance), owner = current user.
  - *Directory creation*: the chain is created and then verified one component at a time
    (`<app dir>`, `native`, `msalruntime`, `<version>`, `<rid>`). A component that already exists is
    never accepted on the strength of `DirectoryInfo.Create(DirectorySecurity)`, which keeps whatever
    descriptor a concurrent writer created first: every component is reopened with
    `FILE_FLAG_OPEN_REPARSE_POINT`, refused if it is a reparse point, has its owner checked, has its
    DACL repaired, and then stays held without delete share until the install finishes, so no
    component can be swapped or re-created while the download is staged and the final file is moved.
    A load that succeeds opens and adopts its own handles instead of inheriting the install's.
  - *Install, concurrency, partial files*:
    - Installs are single flight within a process.
    - Separate processes download to `.tmp-<pid>-<guid>`, opened with `FileShare.None` until closed, in
      the same directory. Each verifies its temp file, then `File.Move(tmp, final, overwrite: false)`.
      The loser deletes its temp file and uses the winner's file, which is verified again before load.
    - Stale `.tmp-*` files that can be opened exclusively are removed at startup; locked ones belong to a
      live installer.
    - A truncated or corrupt file fails the hash and is deleted. If deletion hits a sharing violation
      (another ghcp holds or maps it), it is renamed to `.bad-<guid>` if possible, else left alone and
      refused. It is fetched again on the next install.
    - Existing cache files are verified and removed only through `MsalRuntimeLoader`: the path walk
      holds the protected directory chain, one file handle is opened and its final path checked
      before hashing and Authenticode verification, and deletion is attempted only after that handle
      confirms the file is inside the protected native cache directory.
    - Provisioner disposal is non-blocking: it marks the provisioner disposed, cancels the lifetime
      token and closes the loader once no load is in flight, then returns without waiting for a
      draining install. The draining install observes the cancellation, never publishes, and closes
      its own handles; post-dispose install/load calls are rejected and cannot create a module or
      leave a directory handle open.
    - The final `File.Move` and every abandonment share one commit gate. Each install waiter registers
      a cancellation callback with `useSynchronizationContext: false` under the same gate that counts
      it, and a flight's first waiter is registered *before* its worker starts, so no directory prep
      and no download can begin before the callback that may abandon it is armed; a token already
      cancelled at registration abandons the flight, which then never starts a worker at all. The last
      waiter that cancelled marks the flight abandoned under that gate before the worker may commit,
      so an install nobody waits for never places the DLL. `Dispose` takes the same gate and marks the
      current flight abandoned before the lifetime token is cancelled, so disposal can never race a
      commit either, and the waiting path repeats the decision from the token state in its `finally`,
      so a cancellation delivered while the waiter resumes still decides.
      `M365BrokerChain.Dispose` (called by `M365BrokerCredential.Dispose`)
      cancels background install tasks and returns without waiting for them, and `M365Command` passes
      its stderr notice sink so CLI background installs print the license notice.
    - Fetch timeout (120 s), backoff (10 min), call deadline (30 s), sign-in deadline (120 s) and
      `RevocationMode` are internal constructor parameters with production defaults. `M365BrokerTimeouts`
      stays in `M365BrokerCredential`; `Platform/` does not depend on a slice.
  - *Load (TOCTOU)*, on every process start, in this order (`MsalRuntimeLoader`). A is `Unavailable`
    unless `<app dir>` is on a local fixed volume (`GetDriveType` = `DRIVE_FIXED`, file system NTFS or
    ReFS via `GetVolumeInformationByHandleW`). UNC, `\\?\UNC`, network, subst-to-network and removable
    paths are refused.
    A cold probe passes its caller's cancellation token into `Load`/`VerifyFile`; the loader checks it
    *inside* the loader lock, so a probe that waited behind another load and was cancelled meanwhile
    never hashes, verifies or maps the image, and the provisioner checks it again under its own gate
    before a mapped image may be published. A cancelled probe that fails through its verifier reports
    `Cancelled` and never starts the 10-minute backoff.
    1. **Path walk.** From the volume root of `<app dir>` down to the file, open each component with
       `FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS` and refuse if any has
       `FILE_ATTRIBUTE_REPARSE_POINT` (junction, symlink, mount point). Hold the directory handles from
       `<app dir>/native` downward without delete share, so those directories cannot be renamed or
       replaced while held.
    2. **Owner and DACL.** Descriptors are read in binary form
       (`DirectorySecurity.GetSecurityDescriptorBinaryForm()` -> `RawSecurityDescriptor`); owner and
       trustees are `SecurityIdentifier` values compared by value, never SDDL text aliases. Every
       component from the volume root down to `<app dir>`, and every component below it, must be owned by
       the current user, SYSTEM, BUILTIN\Administrators or TrustedInstaller (so `LA`, the machine's
       RID-500 local Administrator, passes only when it is the current user). A NULL DACL
       (`D:NO_ACCESS_CONTROL`, no `DiscretionaryAcl`) is refused (A1). No ancestor may grant `DELETE`,
       `WRITE_DAC`, `WRITE_OWNER` or `FILE_DELETE_CHILD` to any other principal; otherwise A is
       refused, because such a principal could swap a component during the walk.
       **ACE evaluation (R3-6)** looks only at rights that apply to the object itself:
       - skip ACEs with `INHERIT_ONLY_ACE`;
       - skip deny ACEs (including callback/object deny), which can only reduce rights;
       - reject any ACE that is not a `CommonAce`/`ObjectAce` with an allow or deny qualifier
         (`CustomAce`, `CompoundAce`, audit/alarm ACE in a DACL; A5, fail closed), while callback allow
         counts as allow;
       - evaluate `OWNER RIGHTS` (`S-1-3-4`) as the owner; an effective (non-`INHERIT_ONLY`)
         `CREATOR OWNER` (`S-1-3-0`) or `CREATOR GROUP` (`S-1-3-1`) ACE fails closed, while the normal
         inherit-only placeholder is skipped (A6);
       - map `GENERIC_*` bits through `FILE_GENERIC_MAPPING` before testing;
       - test allow ACEs whose SID is not the current user, SYSTEM, Administrators or TrustedInstaller.

       `C:\`'s default inherit-only ACE (Authenticated Users `0xE0010000`, which includes `DELETE`) therefore
       does not count, and the default `C:\Users\<u>\AppData\Local` chain passes (verified on this host).
       A root that grants Authenticated Users `Modify` on itself (seen on a non-system drive, `Q:\`) is
       refused by design. `native` and below must be owned by the current user, with exactly the
       protected user + SYSTEM DACL. New cache directories are created with
       `DirectoryInfo.Create(DirectorySecurity)` (`FileSystemAclExtensions.Create`) using owner = current
       user, protected DACL, user + SYSTEM `FullControl` `OICI`, so an elevated administrator's default
       `BUILTIN\Administrators` owner never applies. A pre-existing `native` with another owner
       (including `BA`/SYSTEM) is refused (A `Unavailable`, cause names the path), never adopted. A wrong
       DACL on a user-owned dir is repaired by an active acquire or install; the read-only availability
       report (`m365 status`) instead verifies the descriptor without `WriteDac` or `SetNamedSecurityInfo`
       and reports `Installable`, so reporting never changes what a later install would find. Rejections
       name the check id, path and (for untrusted
       owners/trustees) the SID with a static kind label, e.g. `owner-untrusted`,
       `ace-dangerous-rights trustee=... (builtin-users) mask=0x...` or `null-dacl`; the current-user SID
       is printed only on the native owner mismatch. `Domain Admins` (`S-1-5-21-*-512`) is not trusted; a
       domain profile that grants it dangerous rights is refused with a message naming its SID (known
       limitation, owner decision 2026-12-18).
    3. **File.** Open the DLL with `FileShare.Read` (no write or delete share). Run checks 2-4 on that
       handle. Then call `GetFinalPathNameByHandleW(file, VOLUME_NAME_GUID)` and compare it,
       case-insensitively, with `GetFinalPathNameByHandleW(nativeDirHandle, VOLUME_NAME_GUID)` plus the
       expected relative suffix. A mismatch means a component was redirected between walk and open. With
       every handle held, nothing in the path can change after this point (renames are denied, and a
       non-empty directory cannot become a reparse point).
    4. **Load.** `LoadLibraryExW(absolutePath, 0, LOAD_LIBRARY_SEARCH_SYSTEM32)` (`0x800`) through the
       function table while all handles are held. Only System32 may satisfy the image's static imports:
       adding `LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR` would put the cache directory on the dependency search
       path first, so an unverified sibling DLL dropped next to the verified image (nobody else can
       create it, but the directory is also where the installer writes) would be mapped as a dependency.
       The pinned image imports only System32/KnownDLLs, and the child-process decoy test keeps a
       same-directory `WININET.dll` decoy unmapped. Then compare `GetModuleFileNameW(module)` -> `GetFileInformationByHandle`
       with the held handle: `GetFileInformationByHandleEx(FileIdInfo)` gives the 64-bit volume serial
       number plus the full 128-bit file id, compared losslessly so ReFS identities are never
       truncated, and the legacy `BY_HANDLE_FILE_INFORMATION` 64-bit index is only the fallback for a
       file system that rejects `FileIdInfo` (FAT32). On a mismatch, `FreeLibrary` and refuse. This
       is a tripwire; the walk is the control. Spike C confirmed the ids match on a normal load.
       **Why not `NativeLibrary.Load(path)` (P1-4):** decoding the IL of
       `System.Runtime.InteropServices.NativeLibrary.LoadFromPath` in both 11.0.1 CoreLibs on this host
       shows it passes constant `8` (`LOAD_WITH_ALTERED_SEARCH_PATH`) to `LoadLibraryHelper`, which calls
       `Kernel32.LoadLibraryEx(path, 0, flags & 0xFFFFFF00)`; per the Win32 search-order documentation
       that flag resolves a DLL's own static imports with the alternate standard order (DLL dir,
       System32, Windows, CWD, `PATH`), not with the `SetDefaultDllDirectories` set. The spike C import
       table (49 imports, all in System32 or KnownDLLs) makes today's pinned bytes safe either way, but
       the explicit flags remove the dependence on that fact. The fake function table asserts the
       `LoadLibraryExW` arguments and `platform-guard`/`dependency-guard` enforce the rule.
    5. **Self-check.**

    The held handle blocks write, rename and delete of the file and its ancestors, but not retargeting of a
    reparse point. Step 1 excludes reparse points, and step 2 stops another principal from creating them.
    - The process-start seam has two idempotent entry points, because tests never run
      `GhcpProgram.Main` and `SetDllImportResolver` throws if called twice for one assembly:
      `RestrictDllSearch()` (`SetDefaultDllDirectories`) and `RegisterResolver()` (once per process,
      guarded by a static `Interlocked.CompareExchange`). `GhcpProgram.Main` calls
      `RestrictDllSearch` first, then `RegisterResolver`; both are no-ops off Windows (selected once in
      `Platform/`). The CL-8 child calls `RestrictDllSearch`; the Load and ABI tests call
      `RegisterResolver` (twice in a row is a no-op).
    - For the name `msalruntime` the resolver returns a **new module reference** each invocation via
      `GetModuleHandleExW(0, <absolute verified path>, out h)` through the function table, on an already
      loaded module, or **throws `DllNotFoundException`**. It never returns 0 for `msalruntime`, which
      would fall back to default probing. NativeAOT's `FixupModuleCell` binds a cell with
      `Interlocked.CompareExchange` and calls `FreeLibrary` on the handle of a thread that loses the
      race; a per-invocation reference balances that `FreeLibrary` (the loader's own `LoadLibraryExW`
      reference is never released for the process lifetime). For every other library name the resolver
      returns 0, so default probing still resolves e.g. `kernel32.dll`. Verified in spike C: with the
      throwing resolver and a foreign `msalruntime.dll` on PATH, the call threw and no `msalruntime`
      module was mapped. A calls nothing native until a verified load succeeded, and reports
      `Unavailable` until then.
    - **DLL search for the DLL's own loads (N-11).** At process start, `Platform/Windows` calls
      `SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32 | LOAD_LIBRARY_SEARCH_USER_DIRS)`. ghcp
      itself needs no other directory. `msalruntime`'s static imports (49, all present in System32) and
      its bare-name `LoadLibrary*` calls then never search the exe directory, the CWD or `PATH`. ghcp
      never modifies `PATH`. The ABI test asserts `PATH` is unchanged after `Startup`; the DLL imports
      `SetEnvironmentVariable`, so this is checked, not assumed.
      - Evidence: spike C with the call made first ran the full flow. A bare-name `LoadLibraryW` of a
        decoy DLL in the exe dir or the CWD loads without the call and fails with 126 after it.
        The 0019a child-process tests (`--ghcp-child cl8-control`/`cl8-call`, distinct `decoy-exe.dll`
        and `decoy-cwd.dll` names) assert exactly this; there is no getter to read the setting back.
  - *When* (N-7):
    - `ghcp m365 install` installs explicitly and reports.
    - Otherwise A's install state is `Installable` (not installed, not in backoff). A request that reaches
      an `Installable` A does not install inline. It returns the earlier backend's failure for that
      request and starts a background install (single flight). The next request finds A `Ready`.
    - So a request never waits for the 22.7 MB download. Worst case per pass, with the selected
      `HomeAccountId` pinned (N4-5): every awaited WinRT or C API call has the 30 s deadline, including
      B's `FindAccountProviderAsync`. B makes up to 3 calls (provider, `FindAllAccountsAsync`, silent) and
      A up to 2 (`DiscoverAccountsAsync`, silent), so 5 x 30 s = 150 s uncapped. The bound that matters is
      ghc-proxy's 120 s idle timeout (Bun `idleTimeout` also closes a connection whose response is
      pending), not the 1800 s upstream timeout. So one per-request deadline of 90 s (injectable) caps the
      whole pass; on expiry the chain stops with `Timeout`, and each call in flight is abandoned under its
      gate. A per-attempt `M365DeadlineGate` records whether the per-call timer fired before the backend
      returned, so a committed result is only relabelled `Timeout` when the deadline genuinely won; a
      backend that reports its own cancellation, and any real failure class that overlaps the pass cap,
      keeps its own class and the chain stops on it. Each in-flight call attaches its own
      `M365DeadlineGate` directly to the pass cap (`M365PassCap.Attach`/`Detach`), so expiry of either
      the per-call timer or the pass cap settles that call's gate directly, wakes the caller before
      queueing backend cancellation asynchronously (preventing a slow native cancel from stalling
      timeout return), and rejects late successes once a timer wins; where the cap stopped a remaining
      fallback, the pass reports `Timeout`, while an exhausted final backend preserves its real
      failure. Each backend caches the provider and the account for
      the pinned id (the account cache above),
      so the steady state is one silent call.
    - Offline, or after a download failure, A is `Unavailable` and is not retried for 10 minutes, except
      through `ghcp m365 install`.
- **Rejected.**
  - MSAL.NET + `.Broker` + `.NativeInterop` (AOT-clean in spike A1, but `.NativeInterop`'s managed
    assembly is under Microsoft's non-MIT license and would be compiled into `ghcp.exe`; D17).
  - Embedding `msalruntime.dll` (D16).
  - A side-by-side DLL in the release archive (ghcp would redistribute it).
  - CsWinRT (needs a Windows TFM).
- **Guards.**
  - `platform-guard` (R9): `LibraryImport`/`DllImport`, `NativeLibrary`, `UnmanagedCallersOnly` and
    function-pointer types appear only under `Platform/`.
    `R9.native-library-load` bans `NativeLibrary.Load`/`TryLoad` and the static import of
    `NativeLibrary` in `src/`; it leaves export lookup and resolver registration available.
  - **`dependency-guard`** (new, `lockfile-guard` family; lands with 0019 for the source half and file names, 0019a adds the
    embedded-`msalruntime` and compiled-in NativeInterop checks) fails when any of these
    appears:
    - a `Microsoft.Identity.*` package ID in a project, props, targets or lock file;
      `Microsoft.IdentityModel.*` is outside this prefix. The C# scan still bans `Microsoft.Identity.Client*`,
      including concatenated or interpolated constants via the semantic constant value; the only
      exemption is the four package-id/feed string constant initializers in
      `src/Ghcp/Platform/Windows/MsalRuntimePins.cs`.
    - a tracked `msalruntime*` file other than C# or Markdown, or a tracked `microsoft.identity.*.nupkg`,
      matched against the Git index (`git ls-files -z`) so indexed-but-deleted files are still caught;
    - in any publish dir or release archive, a file whose name matches `msalruntime*` or
      `Microsoft.Identity.Client*` (case-insensitive);
    - **embedded msalruntime** (N-5): in `ghcp[.exe]`, the first 4 KiB of any pinned `msalruntime` file
      by its pinned SHA-256 (headers + start of `.text`), or its unsigned-image hash. `MsalRuntimePins` records
      per RID the SHA-256 of the image with the Authenticode blob removed: bytes `[0, security-dir offset)`
      with the checksum and security-directory entry zeroed (`20fbeeba...7437` for win-x64). At each
      `MZ`+`PE\0\0` offset the guard rebuilds that form from `SizeOfHeaders` and the section table and
      compares. The file-hash pin itself is only for the downloaded file. The bare string `msalruntime`
      is expected (the `LibraryImport` name) and is **not** a finding;
    - **compiled-in NativeInterop** (N-1, R3-8): the UTF-8 string `Microsoft.Identity.Client.NativeInterop.dll`
      in `ghcp[.exe]`. NativeAOT keeps it as the module name of the compiled-in assembly: spike A2's
      `Ondemand.exe`, which compiles NativeInterop in, contains it once, while spike C's `CApi.exe` has 0
      occurrences. ghcp's own URL and notice literals for the package id are UTF-16 (C# string literals),
      so they are **not** findings. Fixtures:
      - fail: a real NativeAOT binary that references NativeInterop, not a hand-made byte string.
        `self-test` generates the fixture project in a temp dir (never tracked, so the source half and
        `lockfile-guard` never see it; N4-6) and restores the package from the `msalruntime-fetch` cache
        only, so CI restore of the repo never pulls it;
      - pass: a binary carrying the UTF-16 URL and notice.

    It has a failing self-test fixture for each case.
  - The source and lock half runs in the `guards` job. The binary half runs after `publish` in each
    tier-1 job and in `release.yml` (harness-and-ci.md).
  - `naming-guard` covers `IM365TokenBroker`, `M365BackendInstallState`, `MsalRuntimeOperation`, `M365BrokerChain`, `WinRtM365TokenBroker`,
    `WinRtAsyncCompletion`, `MsalRuntimeM365TokenBroker`, `MsalRuntimeNative`, `MsalRuntimeCompletion`,
    `MsalRuntimeSelfCheck`, `MsalRuntimeProvisioner`, `MsalRuntimeLoader`, `MsalRuntimePins`,
    `AuthenticodeVerifier`, `WinRtHString`, `WinRtRef`, `M365BrokerTimeouts` and
    `UnsupportedM365TokenBroker` (no banned suffix).
  - `loc-guard`: every file stays well below 800 lines.
- **Tests.**
  - No test touches WAM or nuget.org.
  - HostTests drive `M365BrokerChain` with fake backends, including one that never completes
    (`FakeTimeProvider` deadlines), and drive backend A through loopback Kestrel mocks for download
    trust/routing, install races, and `GhcpCli.InvokeAsync` `m365 install` (notice ordering, background
    install, exit codes, unsupported platforms). Synthetic-package rows inject a test verifier through
    the provisioner's internal constructor; only the real-package row uses the production verifier and
    the `msalruntime-fetch` cache (fails with "run `msalruntime-fetch`", never skips).
  - Windows CodecTests (JIT and NativeAOT):
    - derive the WinRT IIDs and vtable ordinals from `System32\WinMetadata` and compare them with the
      constants;
    - cover `MsalRuntimeOperation` release-gate cases, broker status/account mapping and deadlines,
      package extraction bounds, the pure path-walk/ACE vectors, the loader flags (`LoadLibraryExW`
      path, `hFile=0`, flags `0x800` = `LOAD_LIBRARY_SEARCH_SYSTEM32` only) and the per-call resolver
      reference, plus the held-directory sharing test (rename and delete of a held native directory
      fail until the module's handles are released);
    - run `AuthenticodeVerifier` offline-policy tests and the real pinned DLL load/self-check/ABI test;
    - run child processes for the CL-8 decoy check and the `load-decoy` uninstalled/import decoy check;
      the CodecTests project supplies its own `Main` (`--ghcp-child`) around the testing-platform helper;
    - an offline notice test compares the `MsalRuntimeNative.cs` MIT header with
      `THIRD_PARTY_NOTICES.md`. The harness step `msalruntime-fetch [--feed <url>]` downloads the
      pinned package once into git-ignored `artifacts/msalruntime/` and checks its pins on Windows CI
      only; it is a harness download, not a test, so tests still stay on loopback.

## .NET practices (binding)

- **Startup configuration.** `GhcpOptionsResolver` merges CLI > env > file > default once, with
  no hot reload. The file uses the per-key `JsonDocument` registry and strict JSON types above;
  hard-fail file settings exit 1, and CLI/env usage errors exit 2. `GhcpCli` maps parser errors
  to exit 2 before invoking a command.
- **HTTP client.** `IHttpClientFactory` named clients per route target, primary handler
  `SocketsHttpHandler { PooledConnectionLifetime = 5 min, PooledConnectionIdleTimeout = 90 s,
  EnableMultipleHttp2Connections = true, ConnectTimeout = 10 s, AutomaticDecompression = All,
  UseProxy = (UpstreamProxyMode == Environment), Proxy = environment proxy }`. `UpstreamProxyMode`
  is the single switch, set by `--proxy-env` or `GHCP_USE_ENV_PROXY=1` (security.md); default `Off`. The Copilot upstream dispatch (`copilot` client) uses `CopilotHttpVersion`: 2.0
  with `RequestVersionOrLower` (HTTPS negotiates h2 via ALPN, plain-HTTP mock stays 1.1). The
  GitHub token exchange (`github` client) intentionally stays on the HTTP/1.1 default. `HttpCompletionOption.ResponseHeadersRead`
  everywhere. Goal 0004c's optional `extraCaCertsPath` (env `GHCP_EXTRA_CA_CERTS`, PEM bundle) adds trust
  anchors for upstream TLS through a `RemoteCertificateValidationCallback` on the shared upstream
  handler: `SslPolicyErrors.None` is accepted as is (OS roots), and exactly
  `RemoteCertificateChainErrors` is re-validated by an `X509Chain` built from a clone of the platform
  policy (`chain.ChainPolicy.Clone()`, which keeps serverAuth EKU, revocation and the peer's
  intermediates), changing only `TrustMode = CustomRootTrust` and `CustomTrustStore = anchors`.
  Every other error is rejected. Only `CopilotHttpClientSetup` builds upstream handlers. `CertificateChainPolicy` stays null, because a custom-root
  policy alone would drop the system roots. It never disables validation and never touches an OS store.
  The bundle reader checks the file type on Unix before opening it and again on the descriptor,
  using nonblocking open so a FIFO cannot hang startup. The platform reader gets the normalized
  Unix stat layout from the .NET runtime PAL because no public BCL API exposes the `st_mode`
  file-type bits (`FileAttributes` exposes only directory/symlink/read-only/hidden and
  `File.GetUnixFileMode` returns permission bits only); `RegularFileReaderTests` pins the regular,
  directory, FIFO, device and symlink outcomes on every RID. Overall timeouts come from
  `UpstreamTimeoutPolicy` via linked cancellation, not `HttpClient.Timeout`. `UpstreamAdmissionQueue`
  owns concurrency and cooldown state, and its lease is held through upstream body consumption.
- **Zero-copy I/O.** Request bodies via `Request.BodyReader` into `ArrayPool<byte>` buffers (size
  cap from options); responses written to `HttpResponse.BodyWriter`; upstream bodies read with
  `PipeReader.Create(stream)`. `Span<T>`/`ReadOnlySequence<T>` over copies; `string` creation only
  at seams that need it.
- **Time.** All clocks, delays, TTLs, cooldowns and refresh timers use an injected `TimeProvider`
  (`FakeTimeProvider` in tests). Recovery takes an injectable jitter function, defaulting to
  `Random.Shared.NextDouble`.
- **State.** No static mutable state; per-target state lives in `RouteTarget` objects owned by
  `RouteTargetTable`, swapped atomically. Request-scoped context flows through
  `HttpContext.Features`, not `AsyncLocal`.
- **Platform.** OS differences only through `Platform/` interfaces (slice-map.md, R9).
- **Cancellation.** Every async API takes a `CancellationToken`; `HttpContext.RequestAborted` is
  linked into the upstream token.
- **Errors.** Expected failures are `ProxyError` values; exceptions only for bugs and I/O failures,
  mapped once in a terminal middleware to the route's dialect and the parity status table.
- **Defaults.** Upstream queue concurrency 10, pending depth 1000, retries 1, recovery budget 60 s,
  jittered backoff base 2 s and maximum 60 s, upstream timeout 1800 s, idle timeout 120 s
  (ghc-proxy defaults).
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
| `tests/Ghcp.CodecTests` | JIT (`test`) and NativeAOT (`test --aot`) | IR codecs, `JsonStreamRewriter` + patch ops, per-wire patch lists, `SseFrameReader`, fidelity/selector, `ConversationText` escapes; the egress classifier and pending-rule unit tests | `Ghcp` (as library), `Ghcp.TestEgress`, TUnit; **no TestHost** |
| `tests/Ghcp.HostTests` | JIT only | in-memory host: `GhcpApplication.Create(options)` + `UseTestServer()`, mock upstream in-process via `TestServer.CreateHandler()` as the named clients' primary handler; queue/refresh scenarios with `FakeTimeProvider` | `Ghcp`, `Ghcp.MockUpstream`, `Ghcp.TestEgress`, TestHost, TUnit |
| `tests/Ghcp.TestEgress` | library, loaded by every test process (JIT and AOT) | process-wide `ActivityListener` detector, `EgressClassifier`, `InFlightTracker` pending rule, TUnit hooks and the JSON report | TUnit.Core only |
| `tests/Ghcp.TestEgress.Canary` | JIT and NativeAOT via `test-egress`; every test `[Explicit]` | loopback-clean, TEST-NET-1 carve-out, never-stopped connect and denied-mode reverse DNS; proves the detector fires | TUnit, `Ghcp.TestEgress` |
| harness `smoke` | published binaries per RID | fixed request script against published `ghcp` + mock (chat non-stream + stream, health, models, error statuses, dashboard 200 when UI embedded) | - |
| `ui` (Vitest) / `ui-e2e` (Playwright) | pnpm | component tests; e2e against the AOT binary + mock | - |

Test code rules: same naming/LOC/platform guards as product code; builders over ad-hoc JSON
strings; fixtures are data files; no sleeps (`FakeTimeProvider` or awaited signals); tests are
independent and parallel-safe (unique temp dirs, ephemeral ports); no test calls real GitHub,
Copilot or the internet (all base URLs point at the mock).
