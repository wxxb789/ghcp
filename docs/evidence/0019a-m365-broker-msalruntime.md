# 0019a - MSALRuntime broker evidence

Contract: [0019a](../../goals/0019a-m365-broker-msalruntime.md). Merge commit:
`4bf5f6e7bcb7c97de2b58d5ce098624818f02e06` (merge of `origin/main` into the 0019a branch; local merge commit).
Evidence logs were re-run on that commit and migrated to the canonical 0002c layout; the goal is **Done**
(PR #13) in `docs/design.md`, its goal file and `.harness/evidence-frozen.txt`.

## Implementation choices

- The accepted design in [aot-and-dependencies](../design/aot-and-dependencies.md),
  [slice-map](../design/slice-map.md), [security](../design/security.md),
  [harness-and-ci](../design/harness-and-ci.md) and [parity-matrix](../design/parity-matrix.md) is reused
  without a new package or backend abstraction. Backend A is `MsalRuntimeM365TokenBroker` under
  `src/Ghcp/Platform/Windows/`, registered as `msal` by `PlatformRegistration.AddWindowsM365`; B stays primary.
- `MsalRuntimeProvisioner` owns the download, pin checks, extraction, Authenticode verification, protected
  cache directory, file move/verify-existing race path, stale-temp cleanup, and 10-minute failure backoff.
  `MsalRuntimeDownload` follows at most three HTTPS nuget.org redirects (predicate injectable for the loopback
  mock), enforces the 64 MiB streaming cap and 120 s deadline, and invokes the license notice callback before
  its first request. `MsalRuntimePackage` inflates only the selected ZIP32 entry with a counted bound at
  `pin.Length + 1`, rejects a declared or actual length mismatch before hashing, and never extracts other
  entries.
- `AuthenticodeVerifier` is split into the WinVerifyTrust call on a held handle, chain extraction, a pure
  signer policy (Microsoft leaf subject, Code Signing EKU, root 2011 thumbprint, at least two certificates),
  and a pure HRESULT map. Install uses the configured revocation mode; load always uses
  `WTD_REVOKE_NONE` + `WTD_CACHE_ONLY_URL_RETRIEVAL` so a cached CRL expiry cannot make a pinned image
  unavailable.
- `MsalRuntimeLoader` walks the app-dir path with reparse/DACL/generic-rights checks, uses a final-path compare,
  verifies the normative file hash before load, and calls the function table's
  `LoadLibraryExW(absolutePath, 0, 0x900)` (`LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR |
  LOAD_LIBRARY_SEARCH_SYSTEM32`), never `NativeLibrary.Load(path)`. The process seam
  (`IProcessStartHooks` / `WindowsProcessStartHooks`) separates `RestrictDllSearch()` (idempotent
  `SetDefaultDllDirectories`) from the once-registered resolver; the resolver calls `GetModuleHandleExW` with
  flag 0 on every `msalruntime` lookup to hand each NativeAOT fixup its own module reference and returns 0 for
  other names.
- Download composition: `CopilotHttpClientSetup.NuGetClientName = "nuget"` is registered beside `github` and
  `copilot` in the shared handler factory with the 120 s timeout, proxy/trust anchoring and
  `AllowAutoRedirect = false`; `MsalRuntimeHttpClient` is filled from `CreateClient(NuGetClientName)`.
  `M365Command.Create` takes the injected `IPlatformEnvironment` and socket hook; its composition uses
  `GhcpOptionsResolver`, `UpstreamProxyMode`, `extraCaCertsPath`/`GHCP_EXTRA_CA_CERTS`, and one install
  entry point. The 0019 notice seam is `IM365TokenBroker.InstallAsync(Action<string>? notice, CancellationToken)`;
  `M365BrokerCredential` and `M365BrokerChain` pass the stderr writer / logger callback through and never invoke
  it when no download runs.
- Test-hygiene choices required by the repository guards, not contract changes: the two Host test classes that
  lived in `MsalRuntimeInstallTests.cs` were split into their own files; the Codec child's `LoadLibraryW`
  interop was moved to `tests/Ghcp.CodecTests/Platform/ChildNative.cs` so R9/platform-guard sees it under
  `Platform/`; `BrokerAccountCache.Entry` was named `AccountEntry` to keep type names unique;
  `MsalRuntimeOperationTests` and `MsalRuntimeBrokerTests` run `[NotInParallel]` so a freed `GCHandle` slot
  cannot be reused by another test
  during a cookie assertion. `TwoConcurrentInstallersYieldOneVerifiedFile` also asserts the losing cause
  contains `image pin mismatch`, which catches the `File.Move(..., overwrite: true)` mutation on Windows even
  though the ACL-protected replace fails with `UnauthorizedAccessException` instead of allowing both moves.
- The CodecTests child-process host sets `<GenerateTestingPlatformEntryPoint>false</GenerateTestingPlatformEntryPoint>`
  and `<GenerateTestingPlatformApplicationHelper>true</GenerateTestingPlatformApplicationHelper>` explicitly;
  `CodecTestsProgram.Main` dispatches the test-only `--ghcp-child` modes (`smoke`, `cl8-control`, `cl8-call`,
  `load-decoy`) before `MicrosoftTestingPlatformApplication.RunAsync(args)`. No product CLI flag was added.
- Midpoint cut: every proof-table row had a compiling test at the check, so the Q8 `dependency-guard` content
  cut was not taken and those guards remain in this PR.

## Provenance, license and activation

- Pinned package: `Microsoft.Identity.Client.NativeInterop` **0.20.7**; nupkg SHA-256
  `f3a24b5fda3da5e17669370863e665bad0eb24e0c4d2e8a46a894c75406d4269` (22,696,717 B).
  - `win-x64`: `runtimes/win-x64/native/msalruntime.dll`, 3,233,568 B, file SHA-256
    `8e915c71452c0676b84178ca55b64c875e21dba1fdca425b42e8131fd1ca2ed3`, 4 KiB prefix SHA-256
    `91e3900e3f02b8ef92d98823d3eff7bc5911cac50fbcc2e9777f60778fc272cb`, unsigned-image SHA-256
    `20fbeebae4fa6f94caafd3009ff38bb2030db879f351d0743ec793658b547437`.
  - `win-arm64`: `runtimes/win-arm64/native/msalruntime_arm64.dll`, 3,442,984 B, file SHA-256
    `74a06ead92211a70b6622e54935f34e99f69e01209013b6a35cdf492709a05c5`, 4 KiB prefix SHA-256
    `bc3b710d9af94153b6c24ad10d54652adccd9506d7460501ff12c637cbcf5402`, unsigned-image SHA-256
    `3d09aafed8b81992c45c40b5e1c577200db2048fe931c34654ee252a1566fbba`.
- License check (2026-12-17): the NativeInterop package, including `msalruntime.dll`, is under the Microsoft
  Software License Terms; the Windows `dotnet` runtime binaries are under the Microsoft .NET Library license;
  `System32` files are under the Windows license; the pymsalruntime 0.20.8 wheel's DLL is MIT but unsigned and
  is not the pinned build. None is committed and none is needed in the tree. The MIT header notice in
  `MsalRuntimeNative.cs` and `THIRD_PARTY_NOTICES.md` is checked by `MsalRuntimeNoticeTests`.
- `msalruntime-fetch` on the implementation host (recorded activation; the `api.nuget.org/v3-flatcontainer`
  path fails TLS on this host, so the V2 feed was used):

```text
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'; $env:TESTINGPLATFORM_TELEMETRY_OPTOUT='1'; $env:NuGetAudit='false'; dotnet fsi build.fsx msalruntime-fetch --feed 'https://www.nuget.org/api/v2/package/Microsoft.Identity.Client.NativeInterop/0.20.7'
win-x64: 3233568 bytes; file, prefix and unsigned-image SHA-256 pins match
win-arm64: 3442984 bytes; file, prefix and unsigned-image SHA-256 pins match
0.20.7: 22696717 bytes; nupkg SHA-256 pin matches (https://www.nuget.org/api/v2/package/Microsoft.Identity.Client.NativeInterop/0.20.7)
exit 0
```

The following operator activation transcript is prior evidence, not a final-head CI run.

## 0019a activation checks (operator, 2026-12-17)

Pinned DLL: `Microsoft.Identity.Client.NativeInterop` 0.20.7, `runtimes/win-x64/native/msalruntime.dll`,
3,233,568 B, SHA-256 `8e915c71452c0676b84178ca55b64c875e21dba1fdca425b42e8131fd1ca2ed3` (equal to the pin, both on
the runner and in the local cache used for CL-9). Signed `.nupkg` SHA-256
`f3a24b5fda3da5e17669370863e665bad0eb24e0c4d2e8a46a894c75406d4269` (equal to the pin). The DLL has no version
resource, so the version is the package version and the hash pin.

### Startup on windows-latest (Server SKU)

- Run: `https://github.com/wxxb789/ghcp/actions/runs/49972424618` (run id `49972424618`, job `154033668654`,
  `workflow_dispatch`, conclusion `success`).
- Scratch branch `scratch/0019a-activation` from `origin/main` `d0b7298`; head commit
  `1532943a55a17037546a1acd7c01fd7a05151a04` (first commit `e991fb786c5a67c756900133b996dc0133bdfbb5`). Branch deleted
  on the remote and locally after the run. Contents: a stripped copy of spike C (absolute `NativeLibrary.Load`, resolver,
  `Startup`, `SetRequestedScopes(0, "x")`, `Shutdown`; no `SignIn*`/`AcquireToken*`/`DiscoverAccounts*`, no WAM, no
  account access) plus the temporary workflow. `gh workflow run` only dispatches workflows that exist on the default
  branch, so the temporary workflow replaced `.github/workflows/ci.yml` **on the scratch branch only** (same pinned
  `actions/checkout@3d3c42e5...` and `actions/setup-dotnet@0f4a354d...`, `permissions: contents: read`,
  `DOTNET_CLI_TELEMETRY_OPTOUT=1`, `TESTINGPLATFORM_TELEMETRY_OPTOUT=1`). Nothing reached `main` or the feature branch.
- Runner: `caption=Microsoft Windows Server 2025 Datacenter version=10.0.26100 build=26100 producttype=3`,
  `image=win25-vs2026 imageversion=20261207.335.1`, SDK 11.0.101.
- Download: `api.nuget.org/v3-flatcontainer` answered on the runner (it fails TLS only on the implementation host).

Log lines (verbatim):

```text
nupkg url=https://api.nuget.org/v3-flatcontainer/microsoft.identity.client.nativeinterop/0.20.7/microsoft.identity.client.nativeinterop.0.20.7.nupkg bytes=22696717 sha256=f3a24b5fda3da5e17669370863e665bad0eb24e0c4d2e8a46a894c75406d4269 pin_match=True
dll bytes=3233568 sha256=8e915c71452c0676b84178ca55b64c875e21dba1fdca425b42e8131fd1ca2ed3 pin_match=True
authenticode status=Valid subject=CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US
os=Microsoft Windows NT 10.0.26100.0 x64=True
path_before=2694
loaded by absolute path
Startup -> ok (null error handle)
path_after=2694
SetRequestedScopes(0,"x") -> error status=6 code=0x0 tag=0x2039C1CB release=1
Shutdown ok
```

Verdict: **pass**. `Startup` succeeds on the Server SKU, `PATH` is unchanged, the offline status-6 probe decodes, and
`Shutdown` is clean. The ABI test can run on the win-x64 `windows-latest` job as designed.

### CL-9 start-error spike (local, Windows 11 10.0.26300, pinned DLL from the local cache, no download)

Probe: JIT `net11.0`, absolute load + resolver, `Startup`, one start call per process, `*asyncHandle` pre-set to the
sentinel `0x5A5A5A5A5A5A`, callback counter read when the start call returns and polled for 5 s, `Shutdown`.
Declarations from the MIT headers (`WINDOW_HANDLE` = `void*` on Windows). A start call that returned no error was
cancelled at once and reported, not continued. 2026-12-17T04:03-04:04Z.

| Start call (invalid argument) | Start return | `*asyncHandle` | Callback (5 s) |
|---|---|---|---|
| `SignInInteractivelyAsync(hwnd = 0, authParameters = 0, accountHint = "")` | error, status 6, code 0x0, tag `0x203D05C1` | 0 | not fired |
| `AcquireTokenInteractivelyAsync(hwnd = 0, authParameters = 0, account = 0)` | error, status 6, code 0x0, tag `0x203D05C4` | 0 | not fired |
| `DiscoverAccountsAsync(clientId = valid, callback = null)` | error, status 6, code 0x0, tag `0x1F382444` | 0 | not fired |
| `DiscoverAccountsAsync(clientId = null, callback valid)` | **no error** | non-zero | **fired once, synchronously inside the start call** (count 1 when start returned) |

```text
SignInInteractivelyAsync(hwnd = 0, authParameters = 0, accountHint = ""): start error status=6 code=0x0 tag=0x203D05C1 releaseError=1 asyncHandle=0
  callback after 5 s wait: not fired
AcquireTokenInteractivelyAsync(hwnd = 0, authParameters = 0, account = 0): start error status=6 code=0x0 tag=0x203D05C4 releaseError=1 asyncHandle=0
  callback after 5 s wait: not fired
DiscoverAccountsAsync(clientId = valid GUID, callback = null): start error status=6 code=0x0 tag=0x1F382444 releaseError=1 asyncHandle=0
  callback after 5 s wait: not fired
  callback count when start returned: 1
DiscoverAccountsAsync(clientId = null): START SUCCEEDED (no error) asyncHandle=non-zero -> ABORTED via Cancel (ok (null error handle))
  callback after 5 s wait: FIRED x1 at 0 ms
  ReleaseAsyncHandle -> ok (null error handle)
```

Every run ended `Startup -> ok` / `Shutdown ok`. No UI appeared.

Findings for CL-9:
- `SignInInteractivelyAsync` and `AcquireTokenInteractivelyAsync` return a start error with no callback when the
  start error occurs. For `DiscoverAccountsAsync` the probe only provoked a start error with `callback = null`; a
  start error with a non-null callback was not tested, so the product keeps the start-error cookie for
  `DiscoverAccountsAsync` (`RetainDiscoverStartFailureCookie = true`) instead of freeing it in the start path.
- The callback for `DiscoverAccountsAsync` is retained until a late callback or process exit; the `clientId = null`
  row above succeeded and fired the callback synchronously inside the start call, before `*asyncHandle` returned.
- Unlike the silent calls (status 6, non-zero `*asyncHandle`, see "Start-call failure"), these three start errors
  write `*asyncHandle = 0`; the sentinel was overwritten. CL-1 case (b) (0 handle) is the real shape here.
- `DiscoverAccountsAsync` does not validate `clientId` at start: a null (and, per review r4, empty) `clientId` returns
  no error and fires the callback synchronously inside the start call, before `*asyncHandle` is returned. This is the
  CL-1 (c) / callback-before-handle ordering. It is not a start error, so the CL-9 "no callback after a start error"
  rule is not affected.

## Implementation baseline (local, 2026-12-17)

All commands used `env -u CI NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1`
from `Q:/repos/ghcp-wt/g0019a`, except where the recorded activation transcript is copied above. The pre-implementation
baseline recorded before the 0019a code was `gate` exit 0 with 18 checks, 119 self-test cases, CodecTests JIT/AOT
281/281, HostTests 254 and 22 smoke checks (the Windows `msal` row was the placeholder). The F5 pre-switch baseline
recorded before `CodecTestsProgram`/csproj changes was CodecTests JIT 349 tests (3 child failure, 1 skipped) and AOT
349 (3 child failure, 1 skipped); the failures were the three missing `--ghcp-child` rows. Both baselines are
recorded provenance, not current-tree failures.

| Command | Exit | Observed counts/output |
|---|---:|---|
| `dotnet test tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -c Release -- --output detailed` | 0 | `total: 349`, `succeeded: 348`, `failed: 0`, `skipped: 1` (`NativeDirectoryOwnedByAnotherSidIsRefusedNeverAdopted`, non-elevated dev host; CI=true fails instead of skipping) |
| `dotnet test tests/Ghcp.HostTests/Ghcp.HostTests.csproj -c Release -- --output detailed` | 0 | `total: 299`, `succeeded: 298`, `failed: 0`, `skipped: 1` (`InstallOnUnsupportedPlatformExitsOneWithoutDownloading`, Linux/macOS only) |
| `env -u CI artifacts/aot-tests/win-x64/Ghcp.CodecTests.exe` | 0 | `total: 349`, `succeeded: 348`, `failed: 0`, `skipped: 1`; published AOT test binary 35,894,784 B (34.23 MB) |
| `dotnet fsi build.fsx publish --rid win-x64` | 0 | `ghcp.exe: 14.22 MB, 0 IL warnings` (14,908,416 B); `ghcp-mock.exe: 10.86 MB, 0 IL warnings`; `ghcp-load.exe: 6.25 MB, 0 IL warnings`; version exit 0; UI embedded false; published product directory contains only `ghcp.exe` and `ghcp.pdb` |
| `dotnet fsi build.fsx dependency-guard --binaries artifacts/publish/win-x64` | 0 | `DEPENDENCY-GUARD (binaries): PASS`; no prohibited name, embedded prefix, unsigned-image or NativeInterop content finding |
| `dotnet fsi build.fsx smoke --no-publish` | 0 | `SMOKE: PASS (22 checks)`; Windows `m365 backend status` exit 0 contains `{"backend":"msal","availability":"Installable","cause":"native library is not installed","installState":{"kind":"NotInstalled",...}}`; no Windows smoke step runs `m365 install` |
| `dotnet fsi build.fsx self-test` (also the `gate` check) | 0 | `SELF-TEST: PASS (135 passed, 0 not run)`; CL-7 fixture cases include `utf16`, `prefix`, `unsigned`, `native-fixture`; the `dependency-guard --binaries` and platform R9 fixtures pass |

`HostTests` `TrustStoreSnapshot` counts before -> after the TLS classes in the full run were unchanged:
`CurrentUser/CertificateAuthority 110 -> 110`, `CurrentUser/Root 54 -> 54`,
`LocalMachine/CertificateAuthority 96 -> 96`, `LocalMachine/Root 54 -> 54` (`changed: False` on every line).
The source/allowlist checks on the current worktree found `new SocketsHttpHandler|HttpClientHandler` /
`AddHttpClient(` only in `src/Ghcp/Features/UpstreamDispatch/CopilotHttpClientSetup.cs`,
`RemoteCertificateValidationCallback` only in `src/Ghcp/Features/UpstreamDispatch/UpstreamTrustAnchors.cs`,
and no `Ghcp.Features` reference under `src/Ghcp/Platform`. The unstaged tracked-file check did not see two newly
added harness files; the Round 6 verification table below is the authoritative baseline for that check.

## Round 6 verification (local, 2026-12-22)

All commands ran from `Q:/repos/ghcp-wt/g0019a` with `CI=false NuGetAudit=false
DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1`:

| Command | Exit | Observed counts/output |
|---|---:|---|
| `dotnet fsi build.fsx loc-guard` | 0 | `LOC-GUARD: PASS` (792 source files); `.harness/loc-ratchet.txt` has no entries |
| `dotnet fsi build.fsx naming-guard` | 0 | `NAMING-GUARD: PASS` (662 C# files) |
| `dotnet fsi build.fsx platform-guard` | 0 | `PLATFORM-GUARD: PASS` (662 C# files) |
| `dotnet fsi build.fsx gate --group build` | 0 | `GATE: PASS`; 3 passed (`build` Release warnaserror, `dotnet format --verify-no-changes`, `harness-compile`), 0 failed |
| `dotnet fsi build.fsx test` | 0 | codec: 2375 tests, 0 failed (egress 0 violations); host: 678 tests, 0 failed (egress 0 violations) |
| `dotnet fsi build.fsx self-test --filter-prefix dependency-guard.` | 0 | `SELF-TEST: PASS (45 cases)`; includes CL-7 `utf16`, `prefix`, `unsigned`, `native-fixture` and the `tracked`/`binaries` rows |
| `dotnet fsi build.fsx evidence-guard` | 0 | `EVIDENCE-GUARD: PASS`; 764 red rows; INFO 0 rows accepted via HEAD-line fallback |

Round 6 added `MsalRuntimeBrokerLifetimeTests.SequentialBrokersRestartNativeRuntimeAfterShutdown`,
`MsalRuntimeProvisionerWalkTests.VolumeRootRejectionPrecedesDirectoryMutationAndStaleCleanup`,
`MsalRuntimeLoaderTests.ConcurrentLoadsOnOneLoaderSerializeHandlesAndState`,
`MsalRuntimeInstallPolicyTests.LastCallerCancellationReturnsImmediatelyWhileVerificationIsBlocked`, and
`MsalRuntimeDownloadTests.DeclaredLengthAtLimitStillRejectsStreamedOversizeMidCopy`; the mock's
`--nuget-lying-length` mode omits `Content-Length` and streams chunked past the limit.

**CI status / residual:** historical PR #13 CI runs, each passing 7/7 jobs (`guards`,
`tier2 ubuntu-24.04-arm / linux-arm64`, `tier2 windows-11-arm / win-arm64`, `egress-deny`,
`ubuntu-latest / linux-x64`, `macos-latest / osx-arm64`, `windows-latest / win-x64`):
[`50959544563`](https://github.com/wxxb789/ghcp/actions/runs/50959544563) on `8d64abd1`,
[`50980132808`](https://github.com/wxxb789/ghcp/actions/runs/50980132808) on `38989dfc`, and
[`50988654902`](https://github.com/wxxb789/ghcp/actions/runs/50988654902) on `d35f8a67`. Against the
`main` baseline run [`50930542819`](https://github.com/wxxb789/ghcp/actions/runs/50930542819) (`2846d556`), the
published sizes on `8d64abd1` were linux-x64 `15.12 MB` vs `15.09 MB` (`+0.03 MB`), osx-arm64 `13.97 MB` vs
`13.95 MB` (`+0.02 MB`), win-x64 `15.52 MB` vs `15.09 MB` (`+0.43 MB`); on `38989dfc` they were linux-x64
`15.12 MB`, osx-arm64 `13.97 MB`, win-x64 `15.53 MB`. The Windows job on `38989dfc` ran the full `self-test`
(`755 cases`), including the 14 `dependency-guard.CL-7.*` cases (`no-cache`, `ci-requires-cache`, `cache-present`,
malformed-pin cases, `utf16`, `prefix`, `unsigned`, `native-fixture`), and JIT/AOT CodecTests `2372/2372`, 0 failed;
the guards job passed. The final-head CI verification for the head this round pushes is recorded separately after
that push. NativeAOT cannot cross-OS compile on this Windows host, so only win-x64 publish/binary-guard/smoke were
observed locally.
No live owner broker token/sign-in transcript was run; that is an external optional check.

## Contract proof rows

The contract proof tests below are green in the final suites unless noted. Every red/green mutation pair is in the
`## Mutation proofs` table below: each mutation was run singly on the commit in its log header (the original merge
commit `4bf5f6e7bcb7c97de2b58d5ce098624818f02e06` or a later fix commit named below), with the product source edited
and then restored. Test names in the canonical `Test` column are copied from that row's red log and match its green
rerun.

| Contract row | Executed proof tests (all green in the final suites unless noted)  |
|---|---|
| Verify (Host + Codec) | `Ghcp.HostTests.MsalRuntimeProvisionerTests.RealPinnedPackageInstallsWithProductionPinsAndVerifier`, `SyntheticPackageDownloadsVerifiesNoticeFirstAndInstallsOnlyPinnedEntry`, `RefusedDownloadsAndVerificationLeaveNoFinalOrTempFile` (`oversize`: declared `Content-Length` above the configured limit rejected before reading; `lying-length`: omitted `Content-Length` streams chunked one byte past the limit and is rejected mid-copy); `MsalRuntimeDownloadTests.OversizeBodyIsRefusedWithOrWithoutContentLength`, `DeclaredLengthAtLimitStillRejectsStreamedOversizeMidCopy` (declared length at the limit with a stream one byte longer is rejected mid-copy); `Ghcp.CodecTests.Platform.AuthenticodeTests.*`  |
| Authenticode (CodecTests) | `RealPinnedImagePassesRevocationNoneAndPolicy`, `FlippedTextByteFailsWithBadDigest`, `CatalogSignedSystem32ImageWithoutEmbeddedSignatureFails`, `SignerPolicyRejectsWrongRootWrongSubjectMissingEkuAndSingleElement`, `ResultMappingCoversOfflineWarningsAndEveryFailureClass`, `TrustFlagsUseNoRevocationAtLoadAndWholeChainAtOnlineInstall`, `OfflineRevocationWarningStillRequiresTheSignerPolicy`  |
| Download trust | `NuGetClientUsesConfiguredTrustForTlsDownload` (envA/configA/none/envB), `UpstreamTrustWiringTests.EveryUsedNameGetsTheSharedPrimaryHandler` (`m365` rows)  |
| Download routing | `ProxyEnvRoutingAndOffMode` (connect/socks/off), `PrimaryHttpErrorFallsBackToV2WithNoticeFirst` (404/500), `DownloadRedirectPolicyFollowsAllowedHttpsAndRefusesInvalid` (follow/http/fourth/outside), `MsalRuntimeRedirectPredicateTests.NuGetRedirectPredicateChecksHttpsAndNuGetHostSuffix`, `MsalRuntimeDownloadTests` (including `DeadlineAbortEndingTheStalledResponseIsClassifiedAsTimeout` and `CallerCancellationEndingTheStalledResponseIsReportedAsCancellation`)  |
| Install races | `TwoConcurrentInstallersYieldOneVerifiedFile`, `StaleTemporaryFilesAreCleanedAndLockedOnesKept`, `CorruptHeldFinalIsRefusedNeverLoadedAndUnlockedCorruptFinalIsReplaced`, `SyntheticPackageDownloadsVerifiesNoticeFirstAndInstallsOnlyPinnedEntry`, `DeclaredLengthMismatchAndInflatedOverrunAreRefusedAndLeaveNoFile`, `InflatedEntryPastPinnedLengthIsStoppedAtLengthPlusOne`, `Arm64PinnedEntryKeepsArm64FileName`, `ClosedLoopbackPortFailsImmediatelyWithoutFileAndStallHonorsDeadlineBackoffAndCancellation`, `AcquireKeepsThePinnedImageWhenLoadingFailsForANonCorruptionReason`, `AcquireDeletesThePinnedImageOnlyWhenItsHashOrSignatureFails`, `InstallKeepsThePinnedImageWhenLoadingFailsForANonCorruptionReason`, `InstallReplacesThePinnedImageOnlyWhenItsHashOrSignatureFails`  |
| `m365 install` CLI | `InstallCliPrintsNoticeBeforeFirstRequestAndSecondRunDownloadsNothing`, `BackgroundInstallLogsTheNoticeOnceBeforeFirstRequest`, `InstallCliFailureExitsOneWithUnavailableAndLeavesNoFile`, `InstallCliUsageAndConfigurationErrorsExitExpectedCodes`, `PrimaryHttpErrorFallsBackToV2WithNoticeFirst`, `DownloadRedirectPolicyFollowsAllowedHttpsAndRefusesInvalid`, `ProxyEnvRoutingAndOffMode`; `MsalRuntimeUnsupportedCliTests` is `RunOn(Linux/MacOS)` and skipped on Windows  |
| Path walk | `JunctionInsideNativePathRefused`, `JunctionCreatedAfterWalkCaughtByFinalPathCompare`, `WrongDaclOnUserOwnedNativeDirectoryIsRepaired`, `WrongDaclGrantingUserOnlyModifyIsRepaired`, `ProtectedDaclGrantingModifyOnlyIsRepairedToFullControl`, `DaclRepairFailureReportsCouldNotSecureNativeDirectory`, `NativeDirectoryOwnedByAnotherSidIsRefusedNeverAdopted` (skip non-elevated), `PureSddlAncestorVectorsAndGenericMappingAndInheritOnly`, `DefaultLocalAppDataChainPassesAncestorCheck`, `RemovableAndRemoteVolumesAreRefused`, `NonNtfsFileSystemIsRefused`, `UncAndRemoteUncPathsAreRefused`, `VolumeRootIsWalkedFirstAndRefusedWhenItGrantsAuthenticatedUsersModify`, `NativeDirectoryRequiresFullControlAndInheritanceOnEveryAllowedAce`  |
| Load | `MsalRuntimeChildProcessTests.LoadDecoyChildNeverMapsUninstalledOrImportDecoys`, `FlippedCachedByteIsRefusedByNormativePinBeforeLoad`, `RealPinnedDllLoadsWithProtectedCacheDirectoryAndStaysUnwritableAndUndeletable`, `LoaderCallsLoadLibraryExWOnceWithAbsolutePathZeroFileAnd0x900`, `ResolverCallsGetModuleHandleExWPerInvocationAndModuleSurvivesOneFreeLibrary`, `FailedLoadClosesWalkedDirectoryHandlesAndLeavesTheTreeDeletable`; platform R9 self-test fixtures  |
| ABI | `RealPinnedDllSelfCheckStartupAuthParametersAndContext` (all 33 exports, Startup/AuthParameters/Context/Release/Shutdown)  |
| CL-8 | `SetDefaultDllDirectoriesBlocksExeDirAndCwdDecoysInChildren` (smoke, cl8-control, cl8-call; decoy names `decoy-exe.dll`/`decoy-cwd.dll`; exit 126)  |
| A failure mapping | `StatusMappingCoversEveryResponseStatusAndFallbacksUseCorrectCauses` (0-22 and `int.MaxValue`), `EmptyAccessTokenIsBackendFailure`, `NotInstalledReportsInstallableWithoutNativeCalls`, `MissingExportFailsSelfCheckWithoutStartup`, `StartupFailureIsUnavailableWithDistinctCause`  |
| A accounts | `ListsAccountsAndEqualsWinRtAccountShape`, `InteractiveWithSelectedAccountUsesAcquireTokenInteractively`, `InteractiveWithoutAccountUsesSignInInteractivelyWithHint`  |
| A account cache / CL-2 (a) | `AccountCacheBorrowsReusesEvictsOnFailureAndReleasesOnlyAfterLateCompletion`; 0019 `BrokerAccountCacheTests` remain green  |
| Late completion and abandon | `FourAbandonedCallsDisableUntilRestartAndSkipShutdownOnDispose`, `UnverifiedStartErrorKeepsCookieUntilLateCallbackFreesIt`, `DeadlineIsArmedAfterTheStartCallReturns`, `CallbackConcurrentWithBlockedCancelReleasesOnceByTimeoutPath`, `TimeoutSkipsCancelWhenPublishedHandleIsZeroAndReleasesLateOnce`, `DeadlineInAdmissionWindowReturnsCallbackSuccessAndNeverCountsAbandonment`, `DeadlineInAdmissionWindowReturnsDiscoverBatchInsteadOfLeakingIt`, `CancelWhileStartPendingThenDisposeSkipsShutdownWhenCallbackReleasesLastAdmission`, `DisposeWhileCallerAwaitsCompletesAndDefersShutdownAfterCallback`, `InlineCallbackInsideStartThenDisposeSkipsShutdownWithoutDeadlock`, `CrossThreadDisposeWhileCallbackFrameUnwindsDefersShutdown`, `KeepStartErrorCookieNeverShutsDownEvenAfterLateCallback`  |
| Deadlines / CL-6(A) | `DiscoverAccountsDeadlineIsThirtySecondsAndCancelsPublishedHandle`, `AcquireTokenSilentlyDeadlineIsThirtySecondsAndCancelsPublishedHandle`, `SignInInteractivelyDeadlineIsOneHundredTwentySecondsAndCancels`, `AcquireTokenInteractivelyDeadlineIsOneHundredTwentySecondsAndCancels`, `CredentialPassDeadlineStopsSilentPassAtNinetySeconds`  |
| Release gate / CL-1..CL-5, CL-9 | `InlineCallbackThenStartErrorReturnsStartErrorAndNeverDropsBelowZero`, `TimeoutSkipsCancelWhenPublishedHandleIsZeroAndReleasesLateOnce`, `StartErrorReleasesOnceImmediatelyForBothAsyncHandleShapes`, `CallbackInvokedSynchronouslyInsideStartReleasesOnceAfterStartReturns`, `CallbackConcurrentWithBlockedCancelReleasesOnceByTimeoutPath`, `CancelErrorHandleIsReleasedExactlyOnceAndCancelNeverSeesZero`, `OperationDeadlineCoversSignInSilentlyAsync`  |
| `dependency-guard` content | `self-test` cases `dependency-guard.CL-7.utf16`, `prefix`, `unsigned`, `native-fixture` with the fetched cache; `dependency-guard --binaries artifacts/publish/win-x64` PASS  |
| `dependency-guard` tracked/package | self-test tracked cases and `dependency-guard.fail-identity-package` / `fail-csharp` / `pass`; real tree gate `dependency-guard` 0 findings  |
| Notice | `MsalRuntimeNoticeTests.SourceHeaderAndThirdPartyNoticesCarryTheSameMicrosoftMitNotice`  |

## Review round 1 proof

The 16 `r1fix-*` rows and the Linux teardown characterization are in the canonical `## Mutation proofs` table
(re-run on merge commit `4bf5f6e7bcb7c97de2b58d5ce098624818f02e06`). For the Linux teardown finding, the red log is
the Linux characterization of the trust-store teardown hook (the same command on Windows is the green log).
The unchanged production code was also characterized before the fixes: the five new install-policy,
warning and concurrency cases failed as expected, and the throwing-start case reached the fake error
decoder with an unissued handle. The existing post-load identity check required new proof, not a product change.

| Finding | Proof rows | Failing test or guard case in the red log |
|---|---|---|
| P1-1 | `r1fix-file-id`, `r1fix-file-id-free` | `Ghcp.CodecTests.Platform.MsalRuntimeLoaderTests.PostLoadFileIdentityMismatchFreesModuleWithoutPublishingPath` |
| P1-2 / install-only online revocation | `r1fix-policy-acquire`, `r1fix-policy-existing`, `r1fix-policy-collision`, `r1fix-policy-install` | `Ghcp.HostTests.MsalRuntimeInstallPolicyTests.OnlyNewImageUsesOnlineRevocation` (`acquire`, `existing`, `collision`, `collision`, respectively) |
| P2-1 / warning on the install notice | `r1fix-offline-warning` | `Ghcp.HostTests.MsalRuntimeInstallPolicyTests.InstallReportsRevocationOfflineAfterTheLicenseNotice` |
| P2-2 / start exception, no fake handle | `r1fix-throw-start` | `Ghcp.CodecTests.Platform.MsalRuntimeOperationTests.ThrowingStartReleasesInputsWithoutPassingAnErrorHandleToNative` |
| P2-3 / live peer survives | `r1fix-live-temp` | `Ghcp.HostTests.MsalRuntimeInstallPolicyTests.ConcurrentInstallerDoesNotDeletePeersClosedPackage` |
| P2-3 / freshness boundary and dead PID | `r1fix-stale-boundary`, `r1fix-stale-dead` | `Ghcp.HostTests.MsalRuntimeProvisionerTests.StaleTemporaryFilesAreCleanedAndLockedOnesKept` |
| P3-1 / no embedded signature and exact HRESULT | `r1fix-catalog-premise`, `r1fix-catalog-reject` | `Ghcp.CodecTests.Platform.AuthenticodeTests.CatalogSignedSystem32ImageWithoutEmbeddedSignatureFails` |
| P3-2 / direct and wrapped injected handlers | `r1fix-injected-redirect` | `Ghcp.HostTests.UpstreamTrustWiringTests.NuGetDisablesRedirectsOnInjectedHttpTransports` (`True`, `False`) |
| Guard / fail closed on malformed pins | `r1fix-invalid-pins` | `dependency-guard.CL-7.invalid-pins` |
| Linux gate / Windows-only trust teardown | `r1fix-windows-trust-hook` | `Ghcp.HostTests.MsalRuntimeInstallTests.ProxyEnvRoutingAndOffMode(off)` (Linux red log: TUnit ran the class teardown after all cases were skipped; the restored Windows green log passes all 17 tests) |


P3-1 uses `System32\where.exe`. On this host `Get-AuthenticodeSignature` reported
`SignatureType=Catalog, Status=Valid`, and its PE certificate directory had size zero;
`kernel32.dll` had an embedded certificate directory (34,600 bytes). P3-3 moves error and result
decoding into partials without changing either ABI; the original files now have 601 and 791 lines.
P1-3 remains an operator-owned rebase and CI step.

The staged working-tree `dotnet fsi build.fsx gate` on win-x64 exited 0 with 18/18 checks
passing: 136 self-tests, 351 CodecTests each in JIT and NativeAOT (350 passed, one elevation
skip), 306 HostTests (305 passed, one OS skip), and 22 smoke checks. The staged tracked-file
search printed nothing, and the published-binary guard exited 0. The actual working-tree
artifacts measured 14,911,488 bytes (`ghcp.exe`) and 36,100,608 bytes (`Ghcp.CodecTests.exe`).
An earlier isolated Windows snapshot gate hit a loopback address-in-use in the existing
`Socks5HandshakeTests.ProductHandshakePinsMethodsCredentialsAndAddressType(noAuth)`; it did
not recur in the working-tree gate.

The working-tree Windows gate and binary guard transcripts are `Q:/repos/ghcp-wt/g0019a-r1-gate.txt`
and `Q:/repos/ghcp-wt/g0019a-r1-binaries-win.txt`. The non-root Linux container transcript, including
the locked restore with the host-only V2 configuration, is `Q:/repos/ghcp-wt/g0019a-r1-linux-final.txt`.
The Linux retry uses the non-root account's normal home directory: the first run set `HOME=/tmp`,
which incorrectly put the fake broker's app directory under the temporary directory.
No rebase or CI run was recorded in review round 1.

### Design-doc and contract reconciliation

The contract itself is unchanged; Q1-Q8 are reflected in `docs/design.md` (D17), `aot-and-dependencies.md`
(timeout/revocation parameters, cache-only `WTD_REVOKE_NONE` at load, shared `nuget` client, prefix/unsigned pins,
extraction bound, offline Authenticode split, `BrokerAbandonment`, `LoadLibraryExW` flags, resolver per-call
reference, two process-start seam entry points, AOT callback shape), `harness-and-ci.md` (fetch `--feed`,
windows-only CI fetch, offline guards `not run (no cache)`, `DEPEND.tracked-native`, widened package rule,
`R9.native-library-load`, CodecTests hand-written entry point), `slice-map.md` plus
`.harness/slice-dependencies.txt` (`M365Command` composition rows, `IM365TokenBroker.InstallAsync` notice hook),
`security.md` (notice ordering and cache-only load), `parity-matrix.md` (`m365 install` Done and
`m365-install-transport` delta), and `goals/0019-m365-broker-chain-winrt.md` (Q5 exit-code text corrected to 2).
No contract file was archived or rewritten; the merge lifecycle now records the goal as Done (PR #13) in the goal file,
`docs/design.md` and `.harness/evidence-frozen.txt`.

## Review flake fix (2026-12-18)

The operator gate failed once in
`Ghcp.HostTests.MsalRuntimeInstallTests.InstallCliFailureExitsOneWithUnavailableAndLeavesNoFile` because the
truncated synthetic body could surface either a body-length mismatch or a raw localized TCP reset message
(`net_io_readfailure, ...`). `MsalRuntimeDownload` now classifies every transport/body failure of the package
fetch into one stable, non-localized cause, `could not read package: <kind>` (`length-mismatch`,
`connection-reset`, `timeout`, `http-status`, `tls`, `connection`, `limit`, `redirect`), keeping the raw
exception only as the inner exception; the nupkg hash mismatch keeps the contract cause `nupkg pin mismatch`.
`MsalRuntimeDownloadTests.ClassifierMapsEveryFailureKindToStableCause` covers each kind. The mock's
`NuGetTruncate` mode now sends the declared `Content-Length`, writes half the body and completes the response
gracefully (deterministic `ResponseEnded` -> `length-mismatch`); the new `NuGetReset` option aborts the
connection after the same partial write (deterministic `ConnectionReset` -> `connection-reset`). The CLI rows
`InstallCliFailureExitsOneWithUnavailableAndLeavesNoFile` and
`InstallCliResetFailureExitsOneWithUnavailableAndLeavesNoFile` assert their exact causes; the provisioner rows
assert the exact causes for truncation, reset, TLS and redirect failures. Before the product change the two
CLI rows failed with raw causes `net_http_invalid_response_premature_eof_bytecount, 91 (ResponseEnded)` and
`net_http_client_execution_error`.

The 20-run stress of `Ghcp.HostTests.MsalRuntimeInstallTests` (full class) after the fix passed 20/20 runs
(0 failures; each run `total: 18`, `succeeded: 18`, `failed: 0`, `skipped: 0`). The current-tree gate supersedes
the earlier round's counts: `CI=false NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1
TESTINGPLATFORM_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx gate` exited 0 with 21/21 checks passing, 324 self-tests,
888 CodecTests each in JIT and NativeAOT, 417 HostTests, and 24 smoke checks.

## CI flake fix: deadline classification (2026-12-18)

The linux-x64 gate on PR #13 head `a435b99` failed once in
`Ghcp.HostTests.MsalRuntimeDownloadTests.StalledBodyObservesDeadlineAndCallerCancellation(False)`. Reproduced on
Linux (`mcr.microsoft.com/dotnet/sdk:11.0`, non-root, pinned cores) before any change: 2 of 60 full `Ghcp.HostTests`
runs and 15 of 1800 class-scoped runs failed the same row, with the stalled body's abort surfacing
`could not read package: length-mismatch` or `connection-reset` instead of `timeout`. The deadline had fired; the
transport symptom of the abort won the classification race. This was not a lost `FakeTimeProvider` advance: the
failing runs completed in ~150 ms, and `CancellationTokenSource(delay, provider)` registers its timer at construction.

`MsalRuntimeDownload.FetchAsync` now classifies any failure observed after the deadline token fires as
`could not read package: timeout` (inner exception kept), and any failure observed after caller cancellation as
`OperationCanceledException` carrying the caller token, so an abort-induced `ResponseEnded`/reset symptom is no
longer misreported as a download failure. The deterministic rows
`DeadlineAbortEndingTheStalledResponseIsClassifiedAsTimeout` and
`CallerCancellationEndingTheStalledResponseIsReportedAsCancellation` drive a stalled response that throws
`HttpIOException(ResponseEnded)` on cancellation; both failed before the product change (wrapped as
`length-mismatch`) and pass after it. The stalled-body row and its 0019a siblings (provisioner, broker, operation)
now wait for the `ObservingFakeTimeProvider`/`TimerObservingClock` timer registration before advancing the clock.

After the fix: 1800 class-scoped Linux runs and 600 more on the final tree passed with 0 failures; the final
`Ghcp.HostTests` Linux run was `total: 436`, `succeeded: 397`, `failed: 0`, `skipped: 39`.

## Cross-family review (Neon) proof

The six fix mutations and their red/green logs were recorded on commit
`32a52a63a6d48e685f880e7cf2f33c8d597d1245`; the 30 rows whose target line moved between `0adf146` and `32a52a6`
were re-recorded there too. P2-4 is documentation-only; P3 is `not run` for the stated reason.

| Finding | Proof rows | Failing test or guard case in the red log |
|---|---|---|
| P1-1 / signer policy when online revocation is offline | `signer-policy-offline` | `Ghcp.CodecTests.Platform.AuthenticodeTests.OfflineRevocationWarningStillRequiresTheSignerPolicy` |
| P1-2 / volume root in the ancestor walk | `loader-walk-volume-root` | `Ghcp.CodecTests.Platform.MsalRuntimeLoaderWalkTests.VolumeRootIsWalkedFirstAndRefusedWhenItGrantsAuthenticatedUsersModify` |
| P1-3 / walked handles released on failed load | `loader-handles-released` | `Ghcp.CodecTests.Platform.MsalRuntimeLoaderFailureTests.FailedLoadClosesWalkedDirectoryHandlesAndLeavesTheTreeDeletable` (six stage cases) |
| P2-1 / pinned image kept on unrelated load failures | `provisioner-keeps-valid-dll` | `Ghcp.HostTests.MsalRuntimeInstallPolicyTests.AcquireKeepsThePinnedImageWhenLoadingFailsForANonCorruptionReason` (`acl`, `load`, `path`) |
| P2-2 / native directory FullControl and inheritance | `native-dir-ace-rights` | `Ghcp.CodecTests.Platform.MsalRuntimePathPolicyTests.NativeDirectoryRequiresFullControlAndInheritanceOnEveryAllowedAce` |
| P2-3 / m365 composition trust registration | `m365-trust-wiring` | `Ghcp.HostTests.UpstreamTrustWiringTests.EveryUsedNameGetsTheSharedPrimaryHandler` (`m365`, `True`) |
| P2-4 / stale CI status residual text | doc-only (`CI status / residual`) | n/a; placeholder text, no mutation |
| P3 / account Find and TryBorrow atomicity | `accounts-find-borrow-atomic` (`not run`) | not run: adjacent synchronous lookups with no await or injectable seam and a sealed, broker-constructed cache; replacement proof is `BrokerAccountCacheTests` plus the by-construction pairing from the found entry |

## Mutation proofs

One mutation per run on merge commit `4bf5f6e7bcb7c97de2b58d5ce098624818f02e06` (the ten `ci1-*` rows on commit
`3d5058f004545b86cdb53992fc9094673f7c81f8` after the binary-descriptor fix, the `r4-dacl-repair-owner` row on
commit `e2f9add916682d8e39fe00ddbb667331bc22ea9c` after the DACL repair fix, the `download-reset-kind` row on
commit `0ee176c947c4d448d74ac14f1f20ec993eb70bfc` after the download classifier fix, the `shutdown-callback-release`
row on commit `696256eff17293faf4f3390662b95873a28021d8` after the callback-shutdown fix, the
`abandon-committed-result` row on commit `8d91543454dba355a145703c6e8892faf3697a6d` after the committed-result fix, and
the `download-cancel-classified` and `download-deadline-classified` rows on commit
`58129ebffe0b955cbbeb66f76860bb7e0b35e131` after the deadline-classification fix) with
a clean tree apart from the
single one-line change recorded in each log header. The `signer-policy-offline`, `loader-walk-volume-root`,
`loader-handles-released`, `provisioner-keeps-valid-dll`, `native-dir-ace-rights`, and `m365-trust-wiring` rows, and
the 30 previously recorded rows whose target line moved between `0adf146` and `32a52a6`, were run on commit
`32a52a63a6d48e685f880e7cf2f33c8d597d1245` after the cross-family review fixes; `accounts-find-borrow-atomic` is
`not run` with its reason in the table. Each red log is the raw console output of the mutated tree;
each green log is the restored re-run of the exact same command. TUnit runs use `--output detailed
--show-test-results all` with a class-scoped `--treenode-filter`; guard and self-test proofs use
`self-test --filter <case>` (or the full self-test for multi-case rows) and cite `harness:<case>`. Every log is
complete raw LF UTF-8 output within 64 KiB and 600 lines, with no trimming. `r1fix-windows-trust-hook` has a Linux
red log (same command and commit) to exercise the Windows-only teardown hook; its green log is the restored
Windows run of that command. The 21 rows whose target line moved or changed in the round 6 commit
(`abandon-shutdown-always`, `shutdown-callback-release`, the eight `MsalRuntimeLoader.cs` rows, the ten shifted
`MsalRuntimeProvisioner.cs` rows and `lifetime-shutdown-outstanding-only`) were re-recorded on commit
`2adf96c9de795a73b6a787f919569433f1234a9b`, superseding the earlier commit headers for those rows.

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| `download-reset-kind` | `src/Ghcp/Platform/Windows/MsalRuntimeDownload.cs:72` — Classifier maps connection reset to length-mismatch | `Ghcp.HostTests.MsalRuntimeInstallTests.InstallCliResetFailureExitsOneWithUnavailableAndLeavesNoFile` | [red](0019a-m365-broker-msalruntime/mutations/download-reset-kind.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/download-reset-kind.green.txt) | red |
| `abandon-shutdown-always` | `src/Ghcp/Platform/Windows/MsalRuntimeProcessLifetime.cs:79` — Mandate removal drops the abandonment guard so Shutdown is always called | `Ghcp.CodecTests.Platform.MsalRuntimeBrokerTests.FourAbandonedCallsDisableUntilRestartAndSkipShutdownOnDispose` | [red](0019a-m365-broker-msalruntime/mutations/abandon-shutdown-always.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/abandon-shutdown-always.green.txt) | red |
| `abi-export-drop` | `src/Ghcp/Platform/Windows/MsalRuntimeSelfCheck.cs:35` — Self-check export list drops GetStatus | `Ghcp.CodecTests.Platform.MsalRuntimeAbiTests.RealPinnedDllSelfCheckStartupAuthParametersAndContext` | [red](0019a-m365-broker-msalruntime/mutations/abi-export-drop.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/abi-export-drop.green.txt) | red |
| `accounts-home-getter` | `src/Ghcp/Platform/Windows/MsalRuntimeM365TokenBroker.Results.cs:90` — HomeAccountId read from the username getter | `Ghcp.CodecTests.Platform.MsalRuntimeBrokerTests.ListsAccountsAndEqualsWinRtAccountShape` | [red](0019a-m365-broker-msalruntime/mutations/accounts-home-getter.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/accounts-home-getter.green.txt) | red |
| `auth-leaf-subject` | `src/Ghcp/Platform/Windows/AuthenticodeVerifier.cs:85` — Signer policy skips the leaf subject check | `Ghcp.CodecTests.Platform.AuthenticodeTests.SignerPolicyRejectsWrongRootWrongSubjectMissingEkuAndSingleElement` | [red](0019a-m365-broker-msalruntime/mutations/auth-leaf-subject.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/auth-leaf-subject.green.txt) | red |
| `auth-load-revocation` | `src/Ghcp/Platform/Windows/AuthenticodeVerifier.cs:48` — Load flags only use revocation none when the mode is none | `Ghcp.CodecTests.Platform.AuthenticodeTests.TrustFlagsUseNoRevocationAtLoadAndWholeChainAtOnlineInstall` | [red](0019a-m365-broker-msalruntime/mutations/auth-load-revocation.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/auth-load-revocation.green.txt) | red |
| `auth-root-thumbprint` | `src/Ghcp/Platform/Windows/AuthenticodeVerifier.cs:99` — Signer policy skips the root thumbprint check | `Ghcp.CodecTests.Platform.AuthenticodeTests.SignerPolicyRejectsWrongRootWrongSubjectMissingEkuAndSingleElement` | [red](0019a-m365-broker-msalruntime/mutations/auth-root-thumbprint.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/auth-root-thumbprint.green.txt) | red; shared-signature: verify-signer-policy |
| `cache-eviction-direct` | `src/Ghcp/Platform/Windows/BrokerAccountCache.cs:47` — Eviction drops the account handle twice | `Ghcp.CodecTests.Platform.MsalRuntimeBrokerTests.AccountCacheBorrowsReusesEvictsOnFailureAndReleasesOnlyAfterLateCompletion` | [red](0019a-m365-broker-msalruntime/mutations/cache-eviction-direct.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/cache-eviction-direct.green.txt) | red |
| `cl8-restrict-remove` | `src/Ghcp/Platform/Windows/WindowsProcessStartHooks.cs:17` — RestrictDllSearch becomes a no-op | `Ghcp.CodecTests.Platform.MsalRuntimeChildProcessTests.SetDefaultDllDirectoriesBlocksExeDirAndCwdDecoysInChildren` | [red](0019a-m365-broker-msalruntime/mutations/cl8-restrict-remove.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/cl8-restrict-remove.green.txt) | red |
| `cli-notice-after` | `src/Ghcp/Platform/Windows/MsalRuntimeProvisioner.cs:310` — License notice is emitted after the download instead of before | `Ghcp.HostTests.MsalRuntimeInstallTests.InstallCliPrintsNoticeBeforeFirstRequestAndSecondRunDownloadsNothing` | [red](0019a-m365-broker-msalruntime/mutations/cli-notice-after.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/cli-notice-after.green.txt) | red |
| `cli-process-env` | `src/Ghcp/Features/M365Command/M365Command.cs:24` — m365 command ignores the injected platform environment | `Ghcp.HostTests.MsalRuntimeInstallTests.InstallCliUsageAndConfigurationErrorsExitExpectedCodes` | [red](0019a-m365-broker-msalruntime/mutations/cli-process-env.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/cli-process-env.green.txt) | red |
| `deadline-discover` | `src/Ghcp/Platform/Windows/MsalRuntimeM365TokenBroker.cs:189` — DiscoverAccounts call uses an infinite timeout | `Ghcp.CodecTests.Platform.MsalRuntimeBrokerTests.DiscoverAccountsDeadlineIsThirtySecondsAndCancelsPublishedHandle` | [red](0019a-m365-broker-msalruntime/mutations/deadline-discover.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/deadline-discover.green.txt) | red |
| `dep-unsigned` | `.harness/DependencyGuard.fs:93` — Unsigned-image hash check is disabled | `harness:dependency-guard.CL-7.unsigned` | [red](0019a-m365-broker-msalruntime/mutations/dep-unsigned.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/dep-unsigned.green.txt) | red |
| `dep-utf16` | `.harness/DependencyGuard.fs:32` — NativeInterop module literal is searched as UTF-16 | `harness:dependency-guard.CL-7.utf16`; `harness:dependency-guard.CL-7.native-fixture` | [red](0019a-m365-broker-msalruntime/mutations/dep-utf16.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/dep-utf16.green.txt) | red |
| `failure-status-19-20` | `src/Ghcp/Platform/Windows/MsalRuntimeM365TokenBroker.cs:91` — Response statuses 19 and 20 map to InteractionRequired | `Ghcp.CodecTests.Platform.MsalRuntimeBrokerTests.StatusMappingCoversEveryResponseStatusAndFallbacksUseCorrectCauses` | [red](0019a-m365-broker-msalruntime/mutations/failure-status-19-20.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/failure-status-19-20.green.txt) | red |
| `gate-callback-cas` | `src/Ghcp/Platform/Windows/MsalRuntimeOperation.cs:250` — Callback drop gate always drops instead of an atomic exchange | `Ghcp.CodecTests.Platform.MsalRuntimeOperationTests.InlineCallbackThenStartErrorReturnsStartErrorAndNeverDropsBelowZero` | [red](0019a-m365-broker-msalruntime/mutations/gate-callback-cas.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/gate-callback-cas.green.txt) | red |
| `gate-cancel-zero` | `src/Ghcp/Platform/Windows/MsalRuntimeOperation.cs:213` — Cancel is called even when the published async handle is zero | `Ghcp.CodecTests.Platform.MsalRuntimeOperationTests.TimeoutSkipsCancelWhenPublishedHandleIsZeroAndReleasesLateOnce` | [red](0019a-m365-broker-msalruntime/mutations/gate-cancel-zero.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/gate-cancel-zero.green.txt) | red |
| `load-hash-skip` | `src/Ghcp/Platform/Windows/MsalRuntimeLoader.cs:101` — Loader skips the normative file hash before load | `Ghcp.CodecTests.Platform.MsalRuntimeLoaderTests.FlippedCachedByteIsRefusedByNormativePinBeforeLoad` | [red](0019a-m365-broker-msalruntime/mutations/load-hash-skip.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/load-hash-skip.green.txt) | red |
| `load-native-library` | `src/Ghcp/Platform/Windows/MsalRuntimeLoader.cs:117` — Loader passes zero search flags to LoadLibraryExW | `Ghcp.CodecTests.Platform.MsalRuntimeLoaderTests.LoaderCallsLoadLibraryExWOnceWithAbsolutePathZeroFileAnd0x900` | [red](0019a-m365-broker-msalruntime/mutations/load-native-library.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/load-native-library.green.txt) | red |
| `load-resolver-no-ref` | `src/Ghcp/Platform/Windows/MsalRuntimeLoader.cs:380` — Resolver requests a module reference with GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT | `Ghcp.CodecTests.Platform.MsalRuntimeLoaderTests.ResolverCallsGetModuleHandleExWPerInvocationAndModuleSurvivesOneFreeLibrary` | [red](0019a-m365-broker-msalruntime/mutations/load-resolver-no-ref.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/load-resolver-no-ref.green.txt) | red |
| `load-resolver-zero` | `src/Ghcp/Platform/Windows/WindowsProcessStartHooks.cs:42` — Resolver returns zero instead of resolving the verified runtime | `Ghcp.CodecTests.Platform.MsalRuntimeChildProcessTests.LoadDecoyChildNeverMapsUninstalledOrImportDecoys` | [red](0019a-m365-broker-msalruntime/mutations/load-resolver-zero.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/load-resolver-zero.green.txt) | red |
| `notice-drift` | `src/Ghcp/Platform/Windows/MsalRuntimeNative.cs:3` — MIT notice text drifts in the native source header | `Ghcp.CodecTests.Platform.MsalRuntimeNoticeTests.SourceHeaderAndThirdPartyNoticesCarryTheSameMicrosoftMitNotice` | [red](0019a-m365-broker-msalruntime/mutations/notice-drift.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/notice-drift.green.txt) | red |
| `package-prefix` | `.harness/analyzers/DependencyRules.fs:122` — Package rule prefix narrowed back to Microsoft.Identity.Client | `harness:dependency-guard.fail-identity-package` | [red](0019a-m365-broker-msalruntime/mutations/package-prefix.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/package-prefix.green.txt) | red |
| `path-final-compare` | `src/Ghcp/Platform/Windows/MsalRuntimeLoader.cs:412` — Final path comparison is bypassed | `Ghcp.CodecTests.Platform.MsalRuntimeLoaderTests.JunctionCreatedAfterWalkCaughtByFinalPathCompare` | [red](0019a-m365-broker-msalruntime/mutations/path-final-compare.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/path-final-compare.green.txt) | red |
| `path-generic-map` | `src/Ghcp/Platform/Windows/MsalRuntimePathSecurity.cs:122` — Generic rights mapping returns rights unchanged | `Ghcp.CodecTests.Platform.MsalRuntimeLoaderTests.PureSddlAncestorVectorsAndGenericMappingAndInheritOnly` | [red](0019a-m365-broker-msalruntime/mutations/path-generic-map.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/path-generic-map.green.txt) | red |
| `path-inherit-only` | `src/Ghcp/Platform/Windows/MsalRuntimePathSecurity.cs:79` — Inherit-only ACE flag is not skipped | `Ghcp.CodecTests.Platform.MsalRuntimeLoaderTests.PureSddlAncestorVectorsAndGenericMappingAndInheritOnly` | [red](0019a-m365-broker-msalruntime/mutations/path-inherit-only.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/path-inherit-only.green.txt) | red |
| `ci1-user-trusted` | `src/Ghcp/Platform/Windows/MsalRuntimePathSecurity.cs:453` — Current user removed from the trusted TCB set | `Ghcp.CodecTests.Platform.MsalRuntimePathPolicyTests.BuiltinAdministratorProfileChainPasses` | [red](0019a-m365-broker-msalruntime/mutations/ci1-user-trusted.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/ci1-user-trusted.green.txt) | red |
| `ci1-owner` | `src/Ghcp/Platform/Windows/MsalRuntimePathSecurity.cs:71` — Untrusted owner check returns null and always passes | `Ghcp.CodecTests.Platform.MsalRuntimePathPolicyTests.UntrustedOwnerIsRefused` | [red](0019a-m365-broker-msalruntime/mutations/ci1-owner.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/ci1-owner.green.txt) | red |
| `ci1-null-dacl` | `src/Ghcp/Platform/Windows/MsalRuntimePathSecurity.cs:60` — NULL DACL check returns null and always passes | `Ghcp.CodecTests.Platform.MsalRuntimePathPolicyTests.NullDaclIsRefused` | [red](0019a-m365-broker-msalruntime/mutations/ci1-null-dacl.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/ci1-null-dacl.green.txt) | red |
| `ci1-dangerous-mask` | `src/Ghcp/Platform/Windows/MsalRuntimePathSecurity.cs:19` — DELETE right dropped from DangerousRights | `Ghcp.CodecTests.Platform.MsalRuntimeLoaderTests.PureSddlAncestorVectorsAndGenericMappingAndInheritOnly` | [red](0019a-m365-broker-msalruntime/mutations/ci1-dangerous-mask.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/ci1-dangerous-mask.green.txt) | red |
| `ci1-creator-owner` | `src/Ghcp/Platform/Windows/MsalRuntimePathSecurity.cs:104` — Effective CREATOR OWNER is treated as trusted | `Ghcp.CodecTests.Platform.MsalRuntimePathPolicyTests.EffectiveCreatorOwnerFailsClosedInheritOnlyPasses` | [red](0019a-m365-broker-msalruntime/mutations/ci1-creator-owner.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/ci1-creator-owner.green.txt) | red |
| `ci1-owner-rights` | `src/Ghcp/Platform/Windows/MsalRuntimePathSecurity.cs:100` — OWNER RIGHTS is treated as untrusted | `Ghcp.CodecTests.Platform.MsalRuntimePathPolicyTests.OwnerRightsFollowsOwner` | [red](0019a-m365-broker-msalruntime/mutations/ci1-owner-rights.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/ci1-owner-rights.green.txt) | red |
| `ci1-native-owner` | `src/Ghcp/Platform/Windows/MsalRuntimePathSecurity.cs:157` — Native directory owner check accepts any trusted TCB owner | `Ghcp.CodecTests.Platform.MsalRuntimePathPolicyTests.NativeDirectoryAcceptsAliasedUserAndRefusesAdministratorsOwner` | [red](0019a-m365-broker-msalruntime/mutations/ci1-native-owner.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/ci1-native-owner.green.txt) | red |
| `ci1-create-owner` | `src/Ghcp/Platform/Windows/MsalRuntimePathSecurity.cs:409` — SetOwner(user) removed from BuildProtectedDirectorySecurity | `Ghcp.CodecTests.Platform.MsalRuntimePathPolicyTests.ProtectedDirectorySecuritySetsOwnerToCurrentUser` | [red](0019a-m365-broker-msalruntime/mutations/ci1-create-owner.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/ci1-create-owner.green.txt) | red |
| `ci1-unknown-ace` | `src/Ghcp/Platform/Windows/MsalRuntimePathSecurity.cs:94` — Unsupported ACE qualifier is ignored instead of rejected | `Ghcp.CodecTests.Platform.MsalRuntimePathPolicyTests.UnknownAceIsRefused` | [red](0019a-m365-broker-msalruntime/mutations/ci1-unknown-ace.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/ci1-unknown-ace.green.txt) | red |
| `ci1-diagnostics` | `src/Ghcp/Platform/Windows/MsalRuntimePathSecurity.cs:213` — Dangerous-rights rejection message omits the rights mask | `Ghcp.CodecTests.Platform.MsalRuntimePathPolicyTests.RejectionMessageNamesCheckSidAndPath` | [red](0019a-m365-broker-msalruntime/mutations/ci1-diagnostics.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/ci1-diagnostics.green.txt) | red |
| `r4-dacl-repair-owner` | `src/Ghcp/Platform/Windows/MsalRuntimePathSecurity.cs:309` — Repair path sets the owner again by using BuildProtectedDirectorySecurity | `Ghcp.CodecTests.Platform.MsalRuntimeLoaderTests.WrongDaclGrantingUserOnlyModifyIsRepaired` | [red](0019a-m365-broker-msalruntime/mutations/r4-dacl-repair-owner.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/r4-dacl-repair-owner.green.txt) | red |
| `race-length-after-inflate` | `src/Ghcp/Platform/Windows/MsalRuntimePackage.cs:42` — Declared/inflated length check accepts longer inflated entries | `Ghcp.HostTests.MsalRuntimeProvisionerTests.InflatedEntryPastPinnedLengthIsStoppedAtLengthPlusOne` | [red](0019a-m365-broker-msalruntime/mutations/race-length-after-inflate.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/race-length-after-inflate.green.txt) | red |
| `race-move-overwrite` | `src/Ghcp/Platform/Windows/MsalRuntimeProvisioner.cs:341` — Race install uses File.Move with overwrite | `Ghcp.HostTests.MsalRuntimeProvisionerTests.TwoConcurrentInstallersYieldOneVerifiedFile` | [red](0019a-m365-broker-msalruntime/mutations/race-move-overwrite.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/race-move-overwrite.green.txt) | red |
| `race-whole-package` | `src/Ghcp/Platform/Windows/MsalRuntimeProvisioner.cs:319` — Download extracts the whole package before reading the pinned entry | `Ghcp.HostTests.MsalRuntimeProvisionerTests.SyntheticPackageDownloadsVerifiesNoticeFirstAndInstallsOnlyPinnedEntry` | [red](0019a-m365-broker-msalruntime/mutations/race-whole-package.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/race-whole-package.green.txt) | red |
| `routing-auto-redirect` | `src/Ghcp/Features/UpstreamDispatch/CopilotHttpClientSetup.cs:127` — nuget client leaves automatic redirects enabled | `Ghcp.HostTests.MsalRuntimeInstallTests.DownloadRedirectPolicyFollowsAllowedHttpsAndRefusesInvalid(http)`; `Ghcp.HostTests.MsalRuntimeInstallTests.DownloadRedirectPolicyFollowsAllowedHttpsAndRefusesInvalid(outside)`; `Ghcp.HostTests.MsalRuntimeInstallTests.DownloadRedirectPolicyFollowsAllowedHttpsAndRefusesInvalid(fourth)` | [red](0019a-m365-broker-msalruntime/mutations/routing-auto-redirect.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/routing-auto-redirect.green.txt) | red |
| `routing-no-proxy` | `src/Ghcp/Features/UpstreamDispatch/CopilotHttpClientSetup.cs:106` — nuget client ignores the configured proxy | `Ghcp.HostTests.MsalRuntimeInstallTests.ProxyEnvRoutingAndOffMode(socks)`; `Ghcp.HostTests.MsalRuntimeInstallTests.ProxyEnvRoutingAndOffMode(connect)` | [red](0019a-m365-broker-msalruntime/mutations/routing-no-proxy.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/routing-no-proxy.green.txt) | red |
| `routing-redirect-host` | `src/Ghcp/Platform/Windows/MsalRuntimeDownload.cs:30` — Redirect predicate accepts any absolute URI host | `Ghcp.HostTests.MsalRuntimeRedirectPredicateTests.NuGetRedirectPredicateChecksHttpsAndNuGetHostSuffix(https://nuget·org·attacker·test/package·nupkg, False)`; `Ghcp.HostTests.MsalRuntimeRedirectPredicateTests.NuGetRedirectPredicateChecksHttpsAndNuGetHostSuffix(https://evilnuget·org/package·nupkg, False)` | [red](0019a-m365-broker-msalruntime/mutations/routing-redirect-host.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/routing-redirect-host.green.txt) | red |
| `tracked-extension` | `.harness/DependencyGuard.fs:21` — Tracked-file rule drops the .cs/.md exclusion | `harness:dependency-guard.tracked.MsalRuntimeNative.cs`; `harness:dependency-guard.tracked.msalruntime-notes.md` | [red](0019a-m365-broker-msalruntime/mutations/tracked-extension.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/tracked-extension.green.txt) | red |
| `tracked-rule` | `.harness/GuardRegistry.fs:74` — Tracked-file scan is removed from the dependency guard | `harness:dependency-guard.tracked.msalruntime.dll`; `harness:dependency-guard.tracked.microsoft.identity.client.nativeinterop.0.20.7.nupkg` | [red](0019a-m365-broker-msalruntime/mutations/tracked-rule.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/tracked-rule.green.txt) | red |
| `trust-outside-factory` | `src/Ghcp/Features/UpstreamDispatch/CopilotHttpClientSetup.cs:86` — nuget client is built outside the shared handler factory | `Ghcp.HostTests.MsalRuntimeInstallTests.NuGetClientUsesConfiguredTrustForTlsDownload(configA)`; `Ghcp.HostTests.MsalRuntimeInstallTests.NuGetClientUsesConfiguredTrustForTlsDownload(envA)` | [red](0019a-m365-broker-msalruntime/mutations/trust-outside-factory.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/trust-outside-factory.green.txt) | red |
| `verify-nupkg-pin` | `src/Ghcp/Platform/Windows/MsalRuntimeDownload.cs:244` — Nupkg hash mismatch check is skipped | `Ghcp.HostTests.MsalRuntimeProvisionerTests.RefusedDownloadsAndVerificationLeaveNoFinalOrTempFile(nupkg-hash)` | [red](0019a-m365-broker-msalruntime/mutations/verify-nupkg-pin.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/verify-nupkg-pin.green.txt) | red |
| `verify-signer-policy` | `src/Ghcp/Platform/Windows/AuthenticodeVerifier.cs:79` — Signer policy is bypassed for every chain, so any root, subject or EKU is accepted | `Ghcp.CodecTests.Platform.AuthenticodeTests.SignerPolicyRejectsWrongRootWrongSubjectMissingEkuAndSingleElement` | [red](0019a-m365-broker-msalruntime/mutations/verify-signer-policy.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/verify-signer-policy.green.txt) | red; shared-signature: auth-root-thumbprint |
| `r1fix-catalog-premise` | `tests/Ghcp.CodecTests/Platform/AuthenticodeTests.cs:53` — Catalog premise reads kernel32.dll (embedded signature) instead of where.exe | `Ghcp.CodecTests.Platform.AuthenticodeTests.CatalogSignedSystem32ImageWithoutEmbeddedSignatureFails` | [red](0019a-m365-broker-msalruntime/mutations/r1fix-catalog-premise.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/r1fix-catalog-premise.green.txt) | red |
| `r1fix-catalog-reject` | `src/Ghcp/Platform/Windows/AuthenticodeVerifier.cs:58` — TRUST_E_NOSIGNATURE maps to a passing outcome | `Ghcp.CodecTests.Platform.AuthenticodeTests.CatalogSignedSystem32ImageWithoutEmbeddedSignatureFails` | [red](0019a-m365-broker-msalruntime/mutations/r1fix-catalog-reject.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/r1fix-catalog-reject.green.txt) | red |
| `r1fix-file-id-free` | `src/Ghcp/Platform/Windows/MsalRuntimeLoader.cs:127` — File-id mismatch path does not free the loaded module | `Ghcp.CodecTests.Platform.MsalRuntimeLoaderTests.PostLoadFileIdentityMismatchFreesModuleWithoutPublishingPath` | [red](0019a-m365-broker-msalruntime/mutations/r1fix-file-id-free.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/r1fix-file-id-free.green.txt) | red |
| `r1fix-file-id` | `src/Ghcp/Platform/Windows/MsalRuntimeLoader.cs:125` — Post-load file-id identity check is bypassed | `Ghcp.CodecTests.Platform.MsalRuntimeLoaderTests.PostLoadFileIdentityMismatchFreesModuleWithoutPublishingPath` | [red](0019a-m365-broker-msalruntime/mutations/r1fix-file-id.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/r1fix-file-id.green.txt) | red |
| `r1fix-injected-redirect` | `src/Ghcp/Features/UpstreamDispatch/CopilotHttpClientSetup.cs:107` — Redirect disable skipped when a primary handler factory is injected | `Ghcp.HostTests.UpstreamTrustWiringTests.NuGetDisablesRedirectsOnInjectedHttpTransports(True)`; `Ghcp.HostTests.UpstreamTrustWiringTests.NuGetDisablesRedirectsOnInjectedHttpTransports(False)` | [red](0019a-m365-broker-msalruntime/mutations/r1fix-injected-redirect.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/r1fix-injected-redirect.green.txt) | red |
| `r1fix-invalid-pins` | `.harness/DependencyGuard.fs:100` — Unparsable pins no longer fail closed | `harness:dependency-guard.CL-7.invalid-pins` | [red](0019a-m365-broker-msalruntime/mutations/r1fix-invalid-pins.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/r1fix-invalid-pins.green.txt) | red |
| `r1fix-live-temp` | `src/Ghcp/Platform/Windows/MsalRuntimeProvisioner.cs:528` — Temporary-file sweep ignores live-installer ownership | `Ghcp.HostTests.MsalRuntimeInstallPolicyTests.ConcurrentInstallerDoesNotDeletePeersClosedPackage` | [red](0019a-m365-broker-msalruntime/mutations/r1fix-live-temp.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/r1fix-live-temp.green.txt) | red |
| `r1fix-offline-warning` | `src/Ghcp/Platform/Windows/MsalRuntimeProvisioner.cs:334` — Offline revocation warning is not reported through the install notice | `Ghcp.HostTests.MsalRuntimeInstallPolicyTests.InstallReportsRevocationOfflineAfterTheLicenseNotice` | [red](0019a-m365-broker-msalruntime/mutations/r1fix-offline-warning.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/r1fix-offline-warning.green.txt) | red |
| `r1fix-policy-acquire` | `src/Ghcp/Platform/Windows/MsalRuntimeProvisioner.cs:129` — Acquire path verifies an existing image with online revocation | `Ghcp.HostTests.MsalRuntimeInstallPolicyTests.OnlyNewImageUsesOnlineRevocation(acquire)` | [red](0019a-m365-broker-msalruntime/mutations/r1fix-policy-acquire.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/r1fix-policy-acquire.green.txt) | red |
| `r1fix-policy-collision` | `src/Ghcp/Platform/Windows/MsalRuntimeProvisioner.cs:426` — Losing race file verification uses online revocation | `Ghcp.HostTests.MsalRuntimeInstallPolicyTests.OnlyNewImageUsesOnlineRevocation(collision)` | [red](0019a-m365-broker-msalruntime/mutations/r1fix-policy-collision.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/r1fix-policy-collision.green.txt) | red |
| `r1fix-policy-existing` | `src/Ghcp/Platform/Windows/MsalRuntimeProvisioner.cs:261` — Existing installed file verification uses online revocation | `Ghcp.HostTests.MsalRuntimeInstallPolicyTests.OnlyNewImageUsesOnlineRevocation(existing)` | [red](0019a-m365-broker-msalruntime/mutations/r1fix-policy-existing.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/r1fix-policy-existing.green.txt) | red |
| `r1fix-policy-install` | `src/Ghcp/Platform/Windows/MsalRuntimeProvisioner.cs:331` — New image install verification skips online revocation | `Ghcp.HostTests.MsalRuntimeInstallPolicyTests.OnlyNewImageUsesOnlineRevocation(collision)` | [red](0019a-m365-broker-msalruntime/mutations/r1fix-policy-install.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/r1fix-policy-install.green.txt) | red |
| `r1fix-stale-boundary` | `src/Ghcp/Platform/Windows/MsalRuntimeProvisioner.cs:554` — Stale temporary age check uses inclusive boundary | `Ghcp.HostTests.MsalRuntimeProvisionerTests.StaleTemporaryFilesAreCleanedAndLockedOnesKept` | [red](0019a-m365-broker-msalruntime/mutations/r1fix-stale-boundary.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/r1fix-stale-boundary.green.txt) | red |
| `r1fix-stale-dead` | `src/Ghcp/Platform/Windows/MsalRuntimeProvisioner.cs:569` — Dead-PID extraction path is treated as alive | `Ghcp.HostTests.MsalRuntimeProvisionerTests.StaleTemporaryFilesAreCleanedAndLockedOnesKept` | [red](0019a-m365-broker-msalruntime/mutations/r1fix-stale-dead.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/r1fix-stale-dead.green.txt) | red |
| `r1fix-throw-start` | `src/Ghcp/Platform/Windows/MsalRuntimeOperation.cs:88` — Throwing start decodes a fake error handle instead of failing with the exception message | `Ghcp.CodecTests.Platform.MsalRuntimeOperationTests.ThrowingStartReleasesInputsWithoutPassingAnErrorHandleToNative` | [red](0019a-m365-broker-msalruntime/mutations/r1fix-throw-start.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/r1fix-throw-start.green.txt) | red |
| `r1fix-windows-trust-hook` | `tests/Ghcp.HostTests/MsalRuntimeInstallTests.cs:27` — Trust teardown calls _snapshot!.Verify() directly instead of VerifyWindows (Linux red; Windows green) | `Ghcp.HostTests.MsalRuntimeInstallTests.ProxyEnvRoutingAndOffMode(off)` | [red](0019a-m365-broker-msalruntime/mutations/r1fix-windows-trust-hook.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/r1fix-windows-trust-hook.green.txt) | red |
| `race-backoff-chain` | `src/Ghcp/Features/M365BrokerCredential/M365BrokerChain.cs:162` — Chain awaits install inline when a backend is unavailable | `Ghcp.HostTests.M365BrokerChainTests.ReverseOrderFallsThroughOnceWhenMsalCannotRun(offline)`; `Ghcp.HostTests.M365BrokerChainTests.ReverseOrderFallsThroughOnceWhenMsalCannotRun(not installed)`; `Ghcp.HostTests.M365BrokerChainTests.ReverseOrderFallsThroughOnceWhenMsalCannotRun(hash rejected)`; `Ghcp.HostTests.M365BrokerChainTests.ReverseOrderFallsThroughOnceWhenMsalCannotRun(load failed)`; `Ghcp.HostTests.M365BrokerChainTests.ReverseOrderFallsThroughOnceWhenMsalCannotRun(signature rejected)`; `Ghcp.HostTests.M365BrokerChainTests.ReverseOrderFallsThroughOnceWhenMsalCannotRun(self-check failed)` | [red](0019a-m365-broker-msalruntime/mutations/race-backoff-chain.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/race-backoff-chain.green.txt) | red |
| `lifetime-shutdown-outstanding-only` | `src/Ghcp/Platform/Windows/MsalRuntimeM365TokenBroker.cs:380` — Dispose calls native Shutdown directly instead of the process lifetime gate | `Ghcp.CodecTests.Platform.MsalRuntimeBrokerTests.CancelWhileStartPendingThenDisposeSkipsShutdownWhenCallbackReleasesLastAdmission`; `Ghcp.CodecTests.Platform.MsalRuntimeBrokerTests.InlineCallbackInsideStartThenDisposeSkipsShutdownWithoutDeadlock`; `Ghcp.CodecTests.Platform.MsalRuntimeBrokerCallbackTests.CrossThreadDisposeWhileCallbackFrameUnwindsDefersShutdown` | [red](0019a-m365-broker-msalruntime/mutations/lifetime-shutdown-outstanding-only.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/lifetime-shutdown-outstanding-only.green.txt) | red |
| `lifetime-batch-caller-finally` | `src/Ghcp/Platform/Windows/MsalRuntimeM365TokenBroker.cs:193` — batch disposed in caller finally | `Ghcp.CodecTests.Platform.MsalRuntimeBrokerTests.DeadlineDuringDiscoverDecodeDefersAccountReleaseUntilCallbackReturns` | [red](0019a-m365-broker-msalruntime/mutations/lifetime-batch-caller-finally.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/lifetime-batch-caller-finally.green.txt) | red |
| `shutdown-callback-release` | `src/Ghcp/Platform/Windows/MsalRuntimeProcessLifetime.cs:89` — Callback-path last release calls Shutdown again | `Ghcp.CodecTests.Platform.MsalRuntimeBrokerTests.CancelWhileStartPendingThenDisposeSkipsShutdownWhenCallbackReleasesLastAdmission`; `Ghcp.CodecTests.Platform.MsalRuntimeBrokerTests.KeepStartErrorCookieNeverShutsDownEvenAfterLateCallback` | [red](0019a-m365-broker-msalruntime/mutations/shutdown-callback-release.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/shutdown-callback-release.green.txt) | red |
| `abandon-committed-result` | `src/Ghcp/Platform/Windows/MsalRuntimeOperation.cs:318` — FinishDrop discards the committed result under the abandon lock | `Ghcp.CodecTests.Platform.MsalRuntimeOperationTests.DeadlineInAdmissionWindowReturnsCallbackSuccessAndNeverCountsAbandonment`; `Ghcp.CodecTests.Platform.MsalRuntimeOperationTests.DeadlineInAdmissionWindowReturnsDiscoverBatchInsteadOfLeakingIt` | [red](0019a-m365-broker-msalruntime/mutations/abandon-committed-result.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/abandon-committed-result.green.txt) | red |
| `download-cancel-classified` | `src/Ghcp/Platform/Windows/MsalRuntimeDownload.cs:143` — Caller-cancellation classification filter also requires the deadline token | `Ghcp.HostTests.MsalRuntimeDownloadTests.CallerCancellationEndingTheStalledResponseIsReportedAsCancellation` | [red](0019a-m365-broker-msalruntime/mutations/download-cancel-classified.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/download-cancel-classified.green.txt) | red |
| `download-deadline-classified` | `src/Ghcp/Platform/Windows/MsalRuntimeDownload.cs:147` — Deadline classification filter also requires caller cancellation | `Ghcp.HostTests.MsalRuntimeDownloadTests.DeadlineAbortEndingTheStalledResponseIsClassifiedAsTimeout` | [red](0019a-m365-broker-msalruntime/mutations/download-deadline-classified.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/download-deadline-classified.green.txt) | red |
| `signer-policy-offline` | `src/Ghcp/Platform/Windows/AuthenticodeVerifier.cs:74` — Signer policy is skipped when revocation is offline | `Ghcp.CodecTests.Platform.AuthenticodeTests.OfflineRevocationWarningStillRequiresTheSignerPolicy` | [red](0019a-m365-broker-msalruntime/mutations/signer-policy-offline.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/signer-policy-offline.green.txt) | red |
| `loader-walk-volume-root` | `src/Ghcp/Platform/Windows/MsalRuntimeLoader.cs:220` — Ancestor walk omits the volume root | `Ghcp.CodecTests.Platform.MsalRuntimeLoaderWalkTests.VolumeRootIsWalkedFirstAndRefusedWhenItGrantsAuthenticatedUsersModify` | [red](0019a-m365-broker-msalruntime/mutations/loader-walk-volume-root.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/loader-walk-volume-root.green.txt) | red |
| `loader-handles-released` | `src/Ghcp/Platform/Windows/MsalRuntimeLoader.cs:285` — Walked directory handles are cached before the load succeeds | `Ghcp.CodecTests.Platform.MsalRuntimeLoaderFailureTests.FailedLoadClosesWalkedDirectoryHandlesAndLeavesTheTreeDeletable(verifier, verifier exploded)`; `Ghcp.CodecTests.Platform.MsalRuntimeLoaderFailureTests.FailedLoadClosesWalkedDirectoryHandlesAndLeavesTheTreeDeletable(load, MSALRuntime load failed)`; `Ghcp.CodecTests.Platform.MsalRuntimeLoaderFailureTests.FailedLoadClosesWalkedDirectoryHandlesAndLeavesTheTreeDeletable(identity, loaded module file identity mismatch)`; `Ghcp.CodecTests.Platform.MsalRuntimeLoaderFailureTests.FailedLoadClosesWalkedDirectoryHandlesAndLeavesTheTreeDeletable(policy, policy refused test signature)`; `Ghcp.CodecTests.Platform.MsalRuntimeLoaderFailureTests.FailedLoadClosesWalkedDirectoryHandlesAndLeavesTheTreeDeletable(final-path, final path mismatch)`; `Ghcp.CodecTests.Platform.MsalRuntimeLoaderFailureTests.FailedLoadClosesWalkedDirectoryHandlesAndLeavesTheTreeDeletable(pin, MSALRuntime image pin mismatch)` | [red](0019a-m365-broker-msalruntime/mutations/loader-handles-released.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/loader-handles-released.green.txt) | red |
| `provisioner-keeps-valid-dll` | `src/Ghcp/Platform/Windows/MsalRuntimeProvisioner.cs:142` — Non-corruption load failures delete the pinned image | `Ghcp.HostTests.MsalRuntimeInstallPolicyTests.AcquireKeepsThePinnedImageWhenLoadingFailsForANonCorruptionReason(acl)`; `Ghcp.HostTests.MsalRuntimeInstallPolicyTests.AcquireKeepsThePinnedImageWhenLoadingFailsForANonCorruptionReason(load)`; `Ghcp.HostTests.MsalRuntimeInstallPolicyTests.AcquireKeepsThePinnedImageWhenLoadingFailsForANonCorruptionReason(path)` | [red](0019a-m365-broker-msalruntime/mutations/provisioner-keeps-valid-dll.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/provisioner-keeps-valid-dll.green.txt) | red |
| `native-dir-ace-rights` | `src/Ghcp/Platform/Windows/MsalRuntimePathSecurity.cs:185` — Native directory trust ignores ACE rights and inheritance | `Ghcp.CodecTests.Platform.MsalRuntimePathPolicyTests.NativeDirectoryRequiresFullControlAndInheritanceOnEveryAllowedAce` | [red](0019a-m365-broker-msalruntime/mutations/native-dir-ace-rights.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/native-dir-ace-rights.green.txt) | red |
| `m365-trust-wiring` | `tests/Ghcp.HostTests/UpstreamTrustWiringTests.cs:94` — m365 trust assertion drops the extra CA certificate | `Ghcp.HostTests.UpstreamTrustWiringTests.EveryUsedNameGetsTheSharedPrimaryHandler(m365, True)` | [red](0019a-m365-broker-msalruntime/mutations/m365-trust-wiring.red.txt) | [green](0019a-m365-broker-msalruntime/mutations/m365-trust-wiring.green.txt) | red |
| `accounts-find-borrow-atomic` | `src/Ghcp/Platform/Windows/MsalRuntimeM365TokenBroker.cs:264` — Borrow uses a separate `TryBorrow` lookup instead of the found entry — not run: the two lookups are adjacent synchronous lines with no await or injectable seam, and the cache is sealed and broker-constructed, so no deterministic test distinguishes the mutation; replacement proof is the `BrokerAccountCacheTests` CAS/eviction suite plus the by-construction pairing | n/a | not run | not run | not run |
