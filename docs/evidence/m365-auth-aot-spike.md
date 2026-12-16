# M365 broker auth in-process: Native AOT spikes (D15-D17)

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

Account identity (re-run 2026-12-16, values masked):
- `FindAllAccountsAsync` returned 2 `WebAccount`s with different `Id` but the same
  `HomeOID`/`HomeTenantId`/`UPN`/`Authority` in each of two runs. Review r1 saw the same, and design
  collapses them.
- Their `HomeOID.HomeTenantId` (`6a3a..8a93.72f9..db47`) equals A's `GetHomeAccountId` for that
  identity. A's discovery listed it once, plus a second (MSA-tenant) identity.

Still open for 0019: the interactive call (not run), and COM/HSTRING ownership (the spike leaked
references deliberately; design.md rules fix it).

## Spike A: MSAL + Broker with msalruntime fetched on demand

A1 is history: D17 dropped MSAL.NET, Broker and NativeInterop, and spike C replaced them. A2's
download/verify/load path is the one backend A keeps.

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
| Fold test: every MSAL call behind `if (!OperatingSystem.IsLinux()) return 0;`, published win-x64 | `Spike.exe` 1,378,304 B (vs 8.8 MB): ILC folds `OperatingSystem.Is*` per RID and drops the unreachable MSAL graph |
| Silent token, AOT | `ok token_len=3363 source=Broker` |

**Search-order finding.** NativeInterop P/Invokes the bare name `msalruntime`. With no copy beside the exe,
the AOT binary loaded an unrelated `msalruntime.dll` from PATH (`C:\Program Files\Git\ucrt64\bin`), visible
as a different native log line (`...AndContinue:1297` vs `:1351`) and a different token. With
`PATH=C:\Windows\System32;C:\Windows` it failed with `wam_runtime_init_failed`. ghcp must bind the library itself.

### A2: download, verify, load by absolute path (AOT)

Scratch `Ondemand` (net11.0, 138 lines). It still referenced MSAL + Broker + NativeInterop (`ExcludeAssets="native"`) to obtain the token; spike C repeats the token step with no package.
It downloads, verifies, caches and loads `msalruntime.dll`, then acquires a token. 0 warnings with
`-warnaserror`. `Ondemand.exe` 9,029,632 B.

| Item | Observed |
|---|---|
| Download | `GET https://www.nuget.org/api/v2/package/Microsoft.Identity.Client.NativeInterop/0.20.7` -> `302` to `https://globalcdn.nuget.org/packages/microsoft.identity.client.nativeinterop.0.20.7.nupkg?packageVersion=0.20.7` -> 22,696,717 B. `api.nuget.org/v3-flatcontainer/...` fails TLS on this host; `globalcdn.nuget.org` answers 200 |
| Package pin | SHA-256 of the signed `.nupkg` `f3a24b5fda3da5e17669370863e665bad0eb24e0c4d2e8a46a894c75406d4269` (equal to the restored global-packages copy; its `.nupkg.sha512` equals SHA-512 of the download). **The lock file `contentHash` (`87gvxuPd...`) is NuGet's signature-excluding content hash, so it cannot serve as the download pin** |
| Native file pins | `runtimes/win-x64/native/msalruntime.dll` 3,233,568 B, SHA-256 `8e915c71452c0676b84178ca55b64c875e21dba1fdca425b42e8131fd1ca2ed3`; `runtimes/win-arm64/native/msalruntime_arm64.dll` 3,442,984 B, SHA-256 `74a06ead92211a70b6622e54935f34e99f69e01209013b6a35cdf492709a05c5` |
| Signature | Authenticode `Valid`; leaf `CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US`, thumbprint `AB172913A2960A224809EE8A0C371CD47A079B72` (expires 2027-04-16), EKU Code Signing + Microsoft Publisher; intermediate `Microsoft Code Signing PCA 2024` `5039C8DC...`; root `Microsoft Root Certificate Authority 2011` `8F43288AD272F3103B6FB1428485EA3014C0BCFE`; timestamped |
| Verify | `[LibraryImport("wintrust.dll")] WinVerifyTrust(INVALID_HANDLE_VALUE, WINTRUST_ACTION_GENERIC_VERIFY_V2, WTD_UI_NONE, WTD_CHOICE_FILE with hFile = held handle, WTD_STATEACTION_VERIFY, revocation none + WTD_CACHE_ONLY_URL_RETRIEVAL)`, then the signer policy over the chain WinVerifyTrust built (`WTHelperProvDataFromStateData` / `WTHelperGetProvSignerFromChain` / `WTHelperGetProvCertFromChain`): leaf subject exact, Code Signing EKU, root thumbprint pinned; then `WTD_STATEACTION_CLOSE`. `X509Certificate.CreateFromSignedFile` was rejected by `-warnaserror` (`SYSLIB0057`) |
| TOCTOU | the file is opened with `FileShare.Read` before verification and held until `NativeLibrary.Load(absolutePath)` returns (the plain one-argument overload); an `OpenHandle(ReadWrite)` attempt while held is **denied**. Rename and delete denial, and the junction-retarget gap, come from review r1, not from this spike |
| Load | `NativeLibrary.Load(absolute)` + `SetDllImportResolver(NativeInterop assembly)` returning that handle for `msalruntime*` |
| Fresh run, `PATH=C:\Windows\System32;C:\Windows` | `sha256_match=True`, extracted hash `8e915c71...`, `WinVerifyTrust hr=0x00000000 chain=3 subject_ok=True root_ok=True codesign_eku=True`, `write while held: denied`, `ok token_len=3363 source=Broker` |
| Cached run (no download) | verify again, same result, token OK |
| Tampered cached file (one byte flipped) | `WinVerifyTrust hr=0xC000A000`, refused, exit before load |

## Spike C: msalruntime C API via LibraryImport (no MSAL package; D17)

Scratch `CApi` (`Q:/repos/ghcp-wt/scratch-msalruntime-capi/`, 351 lines): plain `net11.0`,
`RuntimeIdentifiers=win-x64;linux-x64;osx-arm64`, `AllowUnsafeBlocks`, **no PackageReference at all**
(`project.assets.json` has 0 `Microsoft.Identity*` entries). It reuses A2's `WinVerifyTrust` code. It
loads the A2-verified `msalruntime.dll` by absolute path from a `FileShare.Read`-held handle. A
`SetDllImportResolver` on its own assembly maps `msalruntime` to that handle.

**ABI source (corrected in review r2, N-4b).** The first version of this spike took signatures from
decoding the P/Invoke metadata of the Microsoft-licensed `Microsoft.Identity.Client.NativeInterop`
managed assembly. That decode is **withdrawn as a source**. Its license (§3(b)) forbids decompiling,
and nothing in the design rests on it any longer. The declarations were re-derived from Microsoft's
MIT-licensed public headers (section "Provenance" below), and spike C was rebuilt from them. The
headers needed three type corrections: `int32_t` discover index, `int32_t` PII flag, and
`bool_t` = `int` return of `ReleaseError`. After rebuilding, spike C returned a live token again (run
below). The DLL export table (`objdump -p`: 70 `MSALRUNTIME_*` names, the same in `msalruntime_arm64.dll`)
is used to confirm names only.

Spike C declares 32 functions (`MsalRuntimeNative.cs`, regenerated from the headers). The design's 33
add the two interactive calls and drop `GetAccountId`:

| Group | Functions (prefix `MSALRUNTIME_`; C types from the headers) |
|---|---|
| Lifecycle | `Startup() -> err`, `Shutdown() -> void`, `SetIsPiiEnabled(int32_t) -> void` |
| Auth parameters | `CreateAuthParameters(os_char* clientId, os_char* authority, out h)`, `SetRequestedScopes(h, os_char*)`, `SetRedirectUri(h, os_char*)`, `SetAdditionalParameter(h, os_char*, os_char*)`, `ReleaseAuthParameters(h)` |
| Async operations | `DiscoverAccountsAsync(os_char* clientId, os_char* correlationId, cb, void*, out async)`, `SignInSilentlyAsync(params, os_char* correlationId, cb, void*, out async)`, `AcquireTokenSilentlyAsync(params, os_char* correlationId, account, cb, void*, out async)`, `ReleaseAsyncHandle(async)`, `CancelAsyncOperation(async)` |
| Auth result | `GetError(res, out err)`, `GetAccessToken(res, os_char*, int32_t*)`, `GetGrantedScopes(res, os_char*, int32_t*)`, `GetExpiresOn(res, int64_t*)`, `GetAccount(res, out account)`, `ReleaseAuthResult(res)` |
| Accounts | `GetDiscoverAccountsAt(r, int32_t, out account)`, `GetDiscoverAccountsError(r, out err)`, `ReleaseDiscoverAccountsResult(r)`, `GetAccountId`/`GetHomeAccountId`/`GetEnvironment`/`GetUserName(account, os_char*, int32_t*)`, `ReleaseAccount(account)` |
| Errors | `GetStatus(err, MSALRUNTIME_RESPONSE_STATUS*)`, `GetErrorCode(err, int64_t*)`, `GetTag(err, int32_t*)`, `GetContext(err, os_char*, int32_t*)`, `ReleaseError(err) -> bool_t (int)` |

Product design adds `SignInInteractivelyAsync`/`AcquireTokenInteractivelyAsync(hwnd, ...)` for dashboard
sign-in (same shape plus `parentHwnd` and `accountHint`/`account`); spike C did not call them because
they open UI.

ABI rules observed:
Rules below are stated by the headers (see "Provenance") and observed in this spike:
- Default platform calling convention (`MSALRUNTIME_API` = `__stdcall` on Win32, the x64/arm64 default).
- UTF-16 strings in, UTF-16 two-call getters out: a null buffer gives status `InsufficientBuffer`
  (10) and the size in UTF-16 units including the NUL.
- Every function returns an error handle (0 = OK) that must be released with `ReleaseError`.
- The completion routine is an `[UnmanagedCallersOnly]` function with a `GCHandle` cookie, called on a
  runtime thread.
- The async handle is released after completion, and result, account and parameter handles each by
  their own `Release*` function.

| Run | Result |
|---|---|
| `dotnet publish -c Release -r win-x64 --no-restore -warnaserror` with ghcp's `Directory.Build.props` and `IsAotCompatible` | exit 0, **0 warnings**; `CApi.exe` 2,149,888 B. A linux-x64 `PublishTrimmed` build is also 0 warnings |
| `PATH=C:\Windows\System32;C:\Windows`, verified DLL | `verify hr=0x00000000 subject_ok root_ok eku`, `startup ok`; `DiscoverAccountsAsync`: 2 accounts, home account id 73 chars with `.` (`oid.tid`), env `login.microsoftonline.com` |
| `SignInSilentlyAsync` (default OS account) | `ok token_len=3360`, `expires_on=1797412474` (Unix seconds, 2026-12-16T09:14:34Z), granted scopes 445 chars |
| `AcquireTokenSilentlyAsync` with the account from that result | `ok token_len=3360` |
| Claims (non-PII subset) | `aud=42c8f7bd-...`, `azp=0ec893e0-...`, `scp=Chat.Read LLM.Read LlmApiCompliance.ReadWrite Mail.Read Policy.Read User.Read User.ReadWrite`, `ver=2.0`, `tid=72f988bf-...` (identical to MSAL.NET and WinRT) |
| Throwing resolver | resolver throws `DllNotFoundException` for `msalruntime` before any verified load, with the foreign `C:\Program Files\Git\ucrt64\bin\msalruntime.dll` on PATH: `MSALRUNTIME_Startup` threw, and the process module list contained no `msalruntime` |
| Post-load file id | `GetModuleFileNameW(module)` -> `GetFileInformationByHandle` equals the held handle's volume serial + file index (`same file id=True`); no reparse point among the ancestors |
| Self-check | `NativeLibrary.TryGetExport` is true for the bound exports and false for `MSALRUNTIME_DoesNotExist`. The DLL has no version resource (`FileVersion` empty), so the hash pin stands in for a version check |
| Error path | live (WAM + AAD, so not usable in CI): a silent sign-in with an unconsented scope returns an error handle: `status=9` (`IncorrectConfiguration`), `code=0xCAA2000B`, context read via the two-call getter, released cleanly. The offline error path used in CI is in "Provenance" (status 6 on a null handle) |
| `Shutdown` | clean exit 0 |

**ABI risk.** Neither the export list nor the signatures are a documented Microsoft contract. They are
fixed by the pinned bytes, and the self-check refuses a DLL that lacks a bound export. A new
NativeInterop version requires repeating this spike.

## Provenance of the msalruntime C API (review r2 N-4b, 2026-12-16)

| Source | What | License | Used |
|---|---|---|---|
| PyPI `pymsalruntime` 0.15.0a1 sdist (`pymsalruntime-0.15.0a1.tar.gz`, uploaded 2024-03-22, SHA-256 `7c130097...190d` = the PyPI index digest; fetched via the `mirrors.aliyun.com` PyPI mirror because `files.pythonhosted.org` fails TLS on this host) | `build_resources/MSALRuntime*.h`: 11 headers, 64 declared functions; `MSALRUNTIME_RESPONSE_STATUS` 0-21 | Package metadata `License: MIT`, `Classifier: License :: OSI Approved :: MIT License`, author Microsoft Corporation (`MSALRuntime@microsoft.com`). `MANIFEST.in`, `setup.py` and **every header** begin `// Copyright (c) Microsoft Corporation. // Licensed under the MIT License.` | **Primary source** for every declaration, enum value, callback shape, string encoding and release rule |
| PyPI `pymsalruntime` 0.14.2 sdist (SHA-256 `fca3e8a6...7524`) | same header set | MIT (same metadata) | cross-check |
| PyPI `pymsalruntime` 0.20.8 `cp312-win_amd64` wheel (SHA-256 `c800c21e...ee2a`, matching pypi.org's JSON digest) | no headers; `PyMsalRuntime.pyi`, an unsigned `msalruntime.dll` 3,442,176 B with the same 70 export names, `LICENSE` | `dist-info/licenses/LICENSE` is the MIT License, "Copyright (c) Microsoft Corporation" | export-name cross-check only. (The 0.20.6 wheel's LICENSE is the Microsoft Software License Terms, so the license of the PyPI wheels varies by version; ghcp relies only on the sdist headers) |
| `github.com/wargio/native-msal-cpp` (MIT, third party, 2026-07-21) | `subprojects/packagefiles/pymsalruntime-0.20.6/build_resources/*.h`, the same 11 headers, unpacked from Microsoft's 0.20.6 wheel/build (its meson wrap pins the 0.20.6 win_amd64 wheel hash, `eee01ce1...`) | headers carry the Microsoft MIT notice | **Newer-version check only**: 10 of 11 headers are byte-identical to 0.15.0a1. `MSALRuntimeTypes.h` only adds `SSO_POLICY_TYPE` and comments out `__stdcall` (no effect on x64/arm64). Its `RESPONSE_STATUS` block (0-21) is byte-identical to 0.15.0a1. Not a primary source, because the third party's origin claim is unverified |
| npm `@azure/msal-node-runtime` | - | - | not reachable from this host (registry TLS failure); not used |

Every one of the 33 functions in the design is declared in the 0.15.0a1 headers with the signature the
design states. `RESPONSE_STATUS` 0-21 is identical in 0.14.2, 0.15.0a1 and 0.20.6. The rebuilt spike C (declarations
from the headers) on 2026-12-16:
- 0 warnings with `-warnaserror`.
- `discovered=2`, `signin_silent ok token_len=3362`, `acquire_silent ok`, `shutdown`.
- Local error handles with no WAM or network call:
  - `SetRequestedScopes(0,"x")`, `ReleaseAuthParameters(0)`, `ReleaseAuthResult(0)` and `GetError(0)` each
    return status 6 `ApiContractViolation`.
  - `CreateAuthParameters(clientId, "not a url")` returns **no** error (no local validation), so it is not
    usable as the offline probe.
- `CancelAsyncOperation` on a silent `SignInSilentlyAsync`: no error, and the callback still fired after
  30 ms with a token. Cancel is advisory for silent calls; the header documents it for interactive flows.

`SetDefaultDllDirectories` (review r3 R3-5; re-run 2026-12-16). In spike C,
`SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32 | LOAD_LIBRARY_SEARCH_USER_DIRS)` was called first,
with `PATH=C:\Windows\System32;C:\Windows`. Results:
- The call returned `True`.
- The flow ran in full: verify `hr=0`, no reparse ancestor, post-load file id equal, `Startup`, discover
  (2 accounts), silent sign-in (`token_len=3362`), silent acquire, `Shutdown`.
- Null-handle probe: status 6.
- Decoy (a valid DLL renamed `ghcpdecoy.dll`), loaded by bare-name `LoadLibraryW`:

  | Decoy location | Without the call | With the call |
  |---|---|---|
  | exe dir | loads | error 126 |
  | CWD | loads | error 126 |

  This is the 0019a test (CL-8).

Compiled-in NativeInterop marker (R3-8): spike A2's `Ondemand.exe` (NativeAOT, NativeInterop compiled in)
contains the UTF-8 string `Microsoft.Identity.Client.NativeInterop.dll` 1x and `...NativeInterop.Core` 0x.
Spike C's `CApi.exe` contains neither.

Ancestor ACLs (R3-6), this host, rights that apply to the object itself (INHERIT_ONLY skipped):
- `C:\` (owner TrustedInstaller, with an INHERIT_ONLY Authenticated Users ACE `0xE0010000`), `C:\Users`,
  `C:\Users\<u>`, `...\AppData` and `...\AppData\Local` all show no `DELETE`/`WRITE_DAC`/`WRITE_OWNER`/
  `FILE_DELETE_CHILD` grant to another principal, so the default chain passes.
- `Q:\` grants Authenticated Users `Modify` on itself (review r3), so it is refused.

PE layout of the pinned win-x64 DLL (for `dependency-guard`): file 3,233,568 B, end of last section
3,223,552 B, security directory at 3,223,552 with size 10,016, checksum field at offset 392.
SHA-256 of the image with the certificate removed and the checksum and security entry zeroed:
`20fbeebae4fa6f94caafd3009ff38bb2030db879f351d0743ec793658b547437`.

Start-call failure (N4-1; measured by review r4 on the pinned 0.20.7 DLL, a copy of the SDD probe with a
start-failure mode; each case waits 5 s for the callback):

| Start call | Return | `*asyncHandle` | Callback |
|---|---|---|---|
| `SignInSilentlyAsync(params = 0, ...)` | error, status 6 | non-zero (sentinel overwritten) | not fired |
| `AcquireTokenSilentlyAsync(params, account = 0, ...)` | error, status 6 | non-zero | not fired |
| `DiscoverAccountsAsync("", ...)` | no error | non-zero | fired (error in the result) |

`ReleaseAsyncHandle` on each returned handle succeeded and `Shutdown` was clean. The headers document
only `@return - null handle, success, otherwise fail` for start calls and say nothing about the callback
or `*asyncHandle` on failure, so the design's start-failure rule (aot-and-dependencies.md "Release gate")
rests on this measurement.

## Verdict

- **B (primary) is clean.** It works on plain `net11.0` with hand-written WinRT interop and 0 warnings,
  and the token is equivalent to MSAL's. It needs `wam_compat=2.0`. No Windows TFM is needed. CsWinRT
  works only on a `net11.0-windows*` TFM and is rejected.
- **A (fallback) is clean without any Microsoft package.** The `msalruntime` C API through `LibraryImport`
  has 0 warnings and returned a live token (spike C). The on-demand download, pin, Authenticode,
  held-handle and absolute-load path also passed, and tampering is refused (spike A2).
- **No blocker.** ghcp references no `Microsoft.Identity.Client*` package and ships no non-MIT code.
  Backend A's declarations come from Microsoft's MIT-licensed headers ("Provenance").
