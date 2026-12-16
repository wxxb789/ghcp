# M365 broker auth in-process: Native AOT spikes (D15, D16)

Date: 2026-12-16. Host: Windows 11 Enterprise 10.0.26300, win-x64, .NET SDK 11.0.101 (ILCompiler
11.0.1), signed-in WAM work account. All scratch projects lived outside the repo
(`Q:/repos/ghcp-wt/scratch-*`) and none of them is committed. Every spike that had to be warning-clean
copied ghcp's `Directory.Build.props` (`TreatWarningsAsErrors`, `AnalysisLevel=latest-recommended`, the
feature switches, `JsonSerializerIsReflectionEnabledByDefault=false`), set `IsAotCompatible=true`, and
published with `dotnet publish -c Release -r win-x64 --no-restore -warnaserror`. This host cannot reach
`api.nuget.org` (V3; `schannel: SEC_E_ILLEGAL_MESSAGE`), so restores used a scratch `nuget.config` with
`https://www.nuget.org/api/v2/` via `--configfile` (never committed).

Shared parameters (from `msc-auth/Program.cs`): client `0ec893e0-5785-4de6-99da-4ed124e5296c`, scope
`api://42c8f7bd-c7a8-4ba9-bc1c-91edfb716247/.default`, authority
`https://login.microsoftonline.com/72f988bf-86f1-41af-91ab-2d7cd011db47`.

## Spike B: direct WAM through WinRT (no MSAL, no msalruntime)

| # | Project | Result |
|---|---|---|
| B1 | CsWinRT projection: `net11.0-windows10.0.19041.0` (pulls `Microsoft.Windows.SDK.NET.Ref` 10.0.19041.57 + `.Windows`), typed `WebAuthenticationCoreManager` calls | 0 warnings; `Wam.exe` 3,899,904 B; silent token OK |
| B2 | **Hand-written WinRT ABI on plain `net11.0`**, `RuntimeIdentifiers=win-x64;linux-x64;osx-arm64`, `AllowUnsafeBlocks`: `[LibraryImport("combase.dll")]` (`RoGetActivationFactory`, `WindowsCreateString`, `WindowsGetStringRawBuffer`, `WindowsDeleteString`), vtable calls via `delegate* unmanaged[Stdcall]`, a native `AsyncOperationCompletedHandler<T>` (static vtable, `[UnmanagedCallersOnly]` QI/AddRef/Release/Invoke, answers `IAgileObject`). 181 lines in 3 files | **0 warnings** (`-warnaserror`); `WamRaw.exe` 1,184,768 B; silent token OK. A linux-x64 trimmed publish (`PublishTrimmed`, `-warnaserror`) is also 0 warnings |

The calls B2 makes, with IIDs and vtable slots read from `Windows.winmd` (UnionMetadata 10.0.26100.0) using
`System.Reflection.Metadata`:

| Step | ABI |
|---|---|
| `IWebAuthenticationCoreManagerStatics` `{6aca7c92-a581-4479-9c10-752eff44fd34}` | `[12] FindAccountProviderAsync(id, authority)`, `[6] GetTokenSilentlyAsync(request)`, `[7] GetTokenSilentlyAsync(request, account)` |
| `...Statics4` `{54e633fe-96e0-41e8-9832-1298897c2aaf}` | `[7] FindAllAccountsAsync(provider, clientId)` |
| `IWebTokenRequestFactory` `{6cf2141c-0ff0-4c67-b84f-99ddbe4a72c9}` | `[6] Create(provider, scope, clientId)`; then `IWebTokenRequest [10] get_Properties`, `IMap<String,String> [10] Insert` |
| `IWebTokenRequestResult` / `IWebTokenResponse` | `[7] ResponseStatus`, `[8] ResponseError`, `[6] ResponseData`; response `[6] Token`, `[9] Properties` |
| Completion handler IIDs (pinterface, computed offline, hard-coded) | `WebAccountProvider` `9477622b-1340-5574-81fc-5013581f57c9`, `FindAllAccountsResult` `5de9ba5e-0ade-5344-9fe4-987f1d387ef7`, `WebTokenRequestResult` `deb54b22-70f2-55ab-97c0-6cbdc5ddb6f0` |
| `IWebAuthenticationCoreManagerInterop` `{F4B8E804-811E-4436-B69C-44CB67B72084}` (interactive, `RequestTokenForWindowAsync(hwnd, ...)`) | QueryInterface on the statics succeeds; not invoked (it opens UI) |

Runtime (AOT binary, provider id `https://login.microsoft.com`, authority above):

| Case | Result |
|---|---|
| Request properties `authority` only | `status=Success` but **`Token` is empty** (length 0); only id-token style properties |
| `authority` + **`wam_compat=2.0`** | `status=Success`, access token length 3362; properties add `wamcompat_scopes`, `wamcompat_id_token`, `wamcompat_client_info` |
| Same + scope `... offline_access openid profile` | same token shape |
| Silent with the default account vs `FindAllAccountsAsync()[0]` | both OK (`FindAllAccountsAsync` returned 2 accounts in one run and 1 in the next) |
| Claims (non-PII subset), WAM vs MSAL token | identical: `aud=42c8f7bd-c7a8-4ba9-bc1c-91edfb716247`, `scp=Chat.Read LLM.Read LlmApiCompliance.ReadWrite Mail.Read Policy.Read User.Read User.ReadWrite`, `ver=2.0`, `tid=72f988bf-...`; WAM adds `azp=0ec893e0-...` |
| Expiry | response property `TokenExpiresOn=13441883768`: seconds since 1601-01-01 UTC; minus 11644473600 = 1797410168, the JWT `exp` (1797410169) |

Gaps left to 0019: account identity mapping (WAM `WebAccount.Id` is opaque; the home account id `oid.tid`
must come from `WebAccount` properties or response `HomeOID`/`HomeTenantId`), the interactive call, and
COM reference hygiene (the spike leaked references deliberately).

## Spike A: MSAL + Broker with msalruntime fetched on demand

Packages (latest stable 2026-12-16): `Microsoft.Identity.Client` 4.93.0 (MIT), `Microsoft.Identity.Client.Broker`
4.93.0 (MIT; ships only `net462`/`netstandard2.0`), `Microsoft.Identity.Client.NativeInterop` 0.20.7 (Broker's
floor; 0.20.8 exists; license: Microsoft Software License Terms, file `LICENSE`, covering the **managed
`Microsoft.Identity.Client.NativeInterop.dll` as well as the native files**), `Microsoft.IdentityModel.Abstractions` 8.14.0.

### A1: MSAL API surface under AOT (as in msc-auth)

`PublicClientApplicationBuilder` + `WithAuthority` + `WithRedirectUri("ms-appx-web://Microsoft.AAD.BrokerPlugin/<client>")`
+ `WithBroker(new BrokerOptions(Windows) { ListOperatingSystemAccounts = true })` + `GetAccountsAsync` +
`AcquireTokenSilent(scope, OperatingSystemAccount)`. `AcquireTokenInteractive(...).WithParentActivityOrWindow(hwnd)`
was compiled but not run.

| Settings | Result |
|---|---|
| `net11.0-windows10.0.19041.0`, `-p:PublishAot=true -p:TreatWarningsAsErrors=false` | 0 warning lines; publish emits `Spike.exe` + `msalruntime.dll` |
| plain `net11.0` + a canary `Type.GetType(string)` | only the canary's `warning IL2057` (analyzer live); no MSAL warning |
| plain `net11.0`, ghcp props, `-warnaserror`; also the real ghcp tree (main 4bffbc6) + the three packages | 0 warnings; lock file has `net11.0` + all five RID graphs |
| `PublishSingleFile` + `IncludeNativeLibrariesForSelfExtract` | `msalruntime.dll` still side by side: NativeAOT never bundles native files |
| Silent token, AOT | `ok token_len=3363 source=Broker` |

**Search-order finding.** NativeInterop P/Invokes the bare name `msalruntime`. With no copy beside the exe,
the AOT binary loaded an unrelated `msalruntime.dll` from PATH (`C:\Program Files\Git\ucrt64\bin`), visible
as a different native log line (`...AndContinue:1297` vs `:1351`) and a different token. With
`PATH=C:\Windows\System32;C:\Windows` it failed with `wam_runtime_init_failed`. ghcp must bind the library itself.

### A2: download, verify, load by absolute path (AOT)

Scratch `Ondemand` (net11.0, MSAL + Broker + NativeInterop with `ExcludeAssets="native"`, 138 lines).
It downloads, verifies, caches and loads `msalruntime.dll`, then acquires a token. 0 warnings with
`-warnaserror`. `Ondemand.exe` 9,029,632 B.

| Item | Observed |
|---|---|
| Download | `GET https://www.nuget.org/api/v2/package/Microsoft.Identity.Client.NativeInterop/0.20.7` -> `302` to `https://globalcdn.nuget.org/packages/microsoft.identity.client.nativeinterop.0.20.7.nupkg?packageVersion=0.20.7` -> 22,696,717 B. `api.nuget.org/v3-flatcontainer/...` fails TLS on this host; `globalcdn.nuget.org` answers 200 |
| Package pin | SHA-256 of the signed `.nupkg` `f3a24b5fda3da5e17669370863e665bad0eb24e0c4d2e8a46a894c75406d4269` (equal to the restored global-packages copy; its `.nupkg.sha512` equals SHA-512 of the download). **The lock file `contentHash` (`87gvxuPd...`) is NuGet's signature-excluding content hash, so it cannot serve as the download pin** |
| Native file pins | `runtimes/win-x64/native/msalruntime.dll` 3,233,568 B, SHA-256 `8e915c71452c0676b84178ca55b64c875e21dba1fdca425b42e8131fd1ca2ed3`; `runtimes/win-arm64/native/msalruntime_arm64.dll` 3,442,984 B, SHA-256 `74a06ead92211a70b6622e54935f34e99f69e01209013b6a35cdf492709a05c5` |
| Signature | Authenticode `Valid`; leaf `CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US`, thumbprint `AB172913A2960A224809EE8A0C371CD47A079B72` (expires 2027-04-16), EKU Code Signing + Microsoft Publisher; intermediate `Microsoft Code Signing PCA 2024` `5039C8DC...`; root `Microsoft Root Certificate Authority 2011` `8F43288AD272F3103B6FB1428485EA3014C0BCFE`; timestamped |
| Verify | `[LibraryImport("wintrust.dll")] WinVerifyTrust(INVALID_HANDLE_VALUE, WINTRUST_ACTION_GENERIC_VERIFY_V2, WTD_UI_NONE, WTD_CHOICE_FILE with hFile = held handle, WTD_STATEACTION_VERIFY, revocation none + WTD_CACHE_ONLY_URL_RETRIEVAL)`, then the signer policy over the chain WinVerifyTrust built (`WTHelperProvDataFromStateData` / `WTHelperGetProvSignerFromChain` / `WTHelperGetProvCertFromChain`): leaf subject exact, Code Signing EKU, root thumbprint pinned; then `WTD_STATEACTION_CLOSE`. `X509Certificate.CreateFromSignedFile` was rejected by `-warnaserror` (`SYSLIB0057`) |
| TOCTOU | the file is opened with `FileShare.Read` before verification and held until `NativeLibrary.Load(absolutePath)` returns; an `OpenHandle(ReadWrite)` attempt while held is **denied** |
| Load | `NativeLibrary.Load(absolute)` + `SetDllImportResolver(NativeInterop assembly)` returning that handle for `msalruntime*` |
| Fresh run, `PATH=C:\Windows\System32;C:\Windows` | `sha256_match=True`, extracted hash `8e915c71...`, `WinVerifyTrust hr=0x00000000 chain=3 subject_ok=True root_ok=True codesign_eku=True`, `write while held: denied`, `ok token_len=3363 source=Broker` |
| Cached run (no download) | verify again, same result, token OK |
| Tampered cached file (one byte flipped) | `WinVerifyTrust hr=0xC000A000`, refused, exit before load |

## Verdict

- **B is clean.** It works on plain `net11.0` with hand-written interop and 0 warnings, and the
  token is equivalent to MSAL's. It needs `wam_compat=2.0`. No Windows TFM is needed. CsWinRT works too,
  but only on a `net11.0-windows*` TFM.
- **A is clean.** It has 0 warnings and passed the download, pin, Authenticode, held-handle and
  absolute-load path with a live token. Tampering is refused.
- **License point for the owner.** Backend A compiles NativeInterop's managed assembly, which is under
  Microsoft's license terms and not MIT, into `ghcp.exe`. Only `msalruntime.dll` is fetched on demand.
