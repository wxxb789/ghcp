# M365 broker auth in-process: Native AOT spike (D2, D15)

Date: 2026-12-16. Host: Windows 11 Enterprise 10.0.26300, win-x64, .NET SDK 11.0.101 (ILCompiler
11.0.1), signed-in WAM work account. The scratch projects lived outside the repo
(`Q:/repos/ghcp-wt/scratch-*`) and none of them is committed. This host cannot reach
`api.nuget.org` (V3), which fails with `schannel: SEC_E_ILLEGAL_MESSAGE`. Every restore therefore
used a scratch `nuget.config` with the single source `https://www.nuget.org/api/v2/`
(`protocolVersion="2"`), passed with `--configfile`. That config was never committed.

## Question

Can ghcp call the same MSAL API surface as ghc-proxy's `msc-auth` helper in-process, inside the
single Native AOT binary? The checks were: zero IL2xxx/IL3xxx warnings, a real broker token, a
working native `msalruntime` load, and linux-x64 and osx-arm64 unaffected.

## Packages (latest stable on nuget.org, 2026-12-16)

| Package | Version | Assets used on `net11.0` | License |
|---|---|---|---|
| `Microsoft.Identity.Client` | 4.93.0 | `lib/net8.0` (assembly carries `IsTrimmable`) | MIT |
| `Microsoft.Identity.Client.Broker` | 4.93.0 | `lib/netstandard2.0` (no net*-windows asset exists) | MIT |
| `Microsoft.Identity.Client.NativeInterop` | 0.20.7 (pulled by Broker; 0.20.8 exists, Broker pins `>= 0.20.7`) | `lib/net9.0` (`IsTrimmable`) + `runtimes/<rid>/native/` | Microsoft Software License Terms (file `LICENSE`) |
| `Microsoft.IdentityModel.Abstractions` | 8.14.0 (transitive) | - | MIT |

The native runtime files in NativeInterop 0.20.7 are `win-x64/msalruntime.dll` (3,233,568 bytes,
SHA-256 `8e915c71452c0676b84178ca55b64c875e21dba1fdca425b42e8131fd1ca2ed3`, Authenticode `Valid`,
signer `CN=Microsoft Corporation`), `win-arm64/msalruntime_arm64.dll` (3,442,984 bytes),
`win-x86/msalruntime_x86.dll`, `linux-x64/libmsalruntime.so`, `osx-arm64/msalruntime_arm64.dylib`
and `osx-x64/msalruntime.dylib`. `msalruntime.dll` imports only OS DLLs (`CRYPT32`, `USER32`,
`WININET`, `ole32`, `bcrypt`, `ncrypt`, `api-ms-win-*`, ...).

## API surface exercised (same as `msc-auth/Program.cs`)

`PublicClientApplicationBuilder.Create(0ec893e0-...)`, `.WithAuthority(AzureCloudInstance.AzurePublic, 72f988bf-...)`,
`.WithRedirectUri("ms-appx-web://Microsoft.AAD.BrokerPlugin/<client>")`,
`.WithBroker(new BrokerOptions(BrokerOptions.OperatingSystems.Windows) { Title, ListOperatingSystemAccounts = true })`,
`.WithLogging(cb, LogLevel.Warning, enablePiiLogging: false)`, `GetAccountsAsync()`,
`AcquireTokenSilent(scope, PublicClientApplication.OperatingSystemAccount)` and
`AcquireTokenSilent(scope, accounts[0])`. The spike also compiled
`AcquireTokenInteractive(...).WithParentActivityOrWindow(hwnd).WithUseEmbeddedWebView(false).WithPrompt(Prompt.SelectAccount).WithLoginHint(...)`
with a `[LibraryImport("kernel32.dll")] GetConsoleWindow`. That path was compiled and analyzed but not
run, because it opens UI.

## Runs

| # | Project settings | Command | Result |
|---|---|---|---|
| 1 | `net11.0-windows10.0.19041.0`, `RuntimeIdentifier=win-x64`, `PublishAot`, `TrimmerSingleWarn=false` | `dotnet restore --configfile nuget.config`; `dotnet publish -c Release -r win-x64 -p:PublishAot=true -p:TreatWarningsAsErrors=false --no-restore -o out/aot` | exit 0, **0 warning lines** (full log is 3 lines: build, `Generating native code`, publish). Output: `Spike.exe` 8,814,592, `Spike.pdb`, `msalruntime.dll` 3,233,568 (side by side) |
| 2 | `net11.0` (no Windows TFM), `RuntimeIdentifiers=win-x64;linux-x64;osx-arm64`, plus a canary `Type.GetType(string)` | same publish | exit 0. The only warnings are the canary's `Program.cs(27,64): warning IL2057: Unrecognized value passed to the parameter 'typeName' of method 'System.Type.GetType(String)'...`, which proves the analyzer was live. **No MSAL warning.** Output: `Spike.exe` 8,842,240, `msalruntime.dll` |
| 3 | run 2 + ghcp's `Directory.Build.props` copied in (`TreatWarningsAsErrors`, `IsAotCompatible=true`, the feature switches, `JsonSerializerIsReflectionEnabledByDefault=false`, `UseSystemResourceKeys`), canary removed, interactive path compiled | `dotnet publish -c Release -r win-x64 --no-restore -warnaserror` | exit 0, **0 warnings** |
| 4 | run 3 with NativeInterop referenced directly with `ExcludeAssets="native"` + `GeneratePathProperty`, and `msalruntime.dll` added as an `EmbeddedResource` only when `RuntimeIdentifier == win-x64` | same | exit 0, 0 warnings. Publish dir: **`Spike.exe` (12,342,784) + `Spike.pdb` only** |
| 5 | run 4 | `dotnet publish -r linux-x64 --self-contained -p:PublishAot=false -p:PublishTrimmed=true` (ILLink trim analysis for the Unix graph; NativeAOT does not cross-compile) | exit 0, 0 warnings; no `libmsalruntime.so` in the output (`ExcludeAssets="native"` works) |
| 6 | run 1 + `-p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true` | publish | exit 0, but `msalruntime.dll` is still emitted side by side: NativeAOT does not bundle native dependencies |
| 7 | the real ghcp tree (main 4bffbc6) copied to scratch, `Ghcp.csproj` + the three packages, a `Platform/` probe class calling the API surface above behind `OperatingSystem.IsWindows()` | restore, then `dotnet publish src/Ghcp/Ghcp.csproj -c Release -r win-x64 --no-restore -warnaserror` | exit 0, 0 warnings. Lock file graphs: `net11.0`, `net11.0/{linux-arm64,linux-x64,osx-arm64,win-arm64,win-x64}` (all six) |
| 8 | fold test: run 3 with `if (!OperatingSystem.IsLinux()) return 0;` before every MSAL call, no embed | publish win-x64 | `Spike.exe` **1,378,304** bytes: ILC folds `OperatingSystem.Is*` per RID and drops the unreachable MSAL graph |

## Runtime behavior (AOT binaries, live WAM)

| Case | Result |
|---|---|
| Runs 1-4, silent with `OperatingSystemAccount` | `accounts=2`; `ok token_len=3363 ... source=Broker` |
| Silent with `accounts[0]` (a different account) | `msal_error unknown_broker_error`, identical under JIT (`dotnet run`): account-specific, not an AOT defect |
| Run 2 exe copied alone (no `msalruntime.dll` beside it), normal PATH | **succeeded with a different token** (`token_len=2828`). The `msalruntime` log line differs (`TryEnqueueMsaDeviceCredentialAcquisitionAndContinue:1297` vs `:1351`). `where msalruntime.dll` finds `C:\Program Files\Git\ucrt64\bin\msalruntime.dll` and `...\Windows Kits\10\Windows Performance Toolkit\msalruntime.dll`. **NativeInterop's default `DllImport("msalruntime")` resolves through the DLL search order and loaded a foreign copy from PATH** |
| Same exe, `PATH=C:\Windows\System32;C:\Windows` | `MsalClientException: wam_runtime_init_failed ... Unable to load DLL 'msalruntime'` (fails closed) |
| `NativeLibrary.Load(<exe dir>\msalruntime.dll)` before the first MSAL call, DLL absent, foreign copy on PATH | `DllNotFoundException` with the absolute path (fails closed; the PATH copy is not used) |
| Run 4: embedded resource read (SHA-256 matches the package file), written to a per-user dir, `NativeLibrary.Load(absolute path)`, clean PATH | `ok token_len=3363 ... source=Broker`, log line `:1351` (the packaged runtime) |
| `NativeLibrary.SetDllImportResolver(typeof(Microsoft.Identity.Client.NativeInterop.Core).Assembly, ...)` returning `NativeLibrary.Load(extractedPath, asm, DllImportSearchPath.System32)`, foreign copy on PATH | resolver called once with `name=msalruntime`; `:1351`; token OK. AOT-clean (0 warnings) |

## Binary size (win-x64, ghcp main 4bffbc6, no UI embedded)

| Build | `ghcp.exe` bytes | MB |
|---|---|---|
| baseline | 13,060,096 | 12.46 |
| + MSAL/Broker/NativeInterop managed code (`ExcludeAssets="native"`) | 16,783,360 | 16.01 |
| + embedded `msalruntime.dll` | 20,016,640 | 19.09 (**+6.63 MB**) |

linux-x64 and osx-arm64 were not linked here (no cross-OS NativeAOT). Run 8 shows that ILC removes the
MSAL graph when the only path to it is behind a folded `OperatingSystem.IsWindows()`. Goal 0019 measures the
Unix delta on CI.

## Verdict

- **AOT/trim clean.** MSAL 4.93.0 + Broker 4.93.0 + NativeInterop 0.20.7 produce zero IL2xxx/IL3xxx
  warnings under ghcp's real build settings with `-warnaserror`, on `net11.0` and on
  `net11.0-windows10.0.19041.0`. The AOT binary obtains a real WAM token.
- **No Windows TFM needed.** Broker ships only `net462`/`netstandard2.0`, and plain `net11.0` works.
- **Single file requires embed + extract + absolute load.** NativeAOT never bundles `msalruntime.dll`.
  Without an explicit absolute load, NativeInterop's bare-name P/Invoke follows the DLL search order and
  picked up a foreign `msalruntime.dll` from PATH on this host. ghcp must bind the library itself.

## Reproduce

Scratch layout: `Spike.csproj` + `Program.cs` (top-level statements are fine in scratch), `global.json`
`11.0.100`/`latestFeature`, and the V2 `nuget.config` above. Then:

```text
dotnet restore --configfile nuget.config
dotnet publish -c Release -r win-x64 -p:PublishAot=true -p:TreatWarningsAsErrors=false --no-restore -o out/aot
```

Grep the log for `warning IL`.
