# 0019a - MSALRuntime broker evidence

Contract: [0019a](../../goals/0019a-m365-broker-msalruntime.md). Worktree HEAD:
`1dc45f30bf49df6cfff1e5f3acacee5628da44d8` (stacked prerequisite worktree, uncommitted implementation).
Implementation date: 2026-12-17. Local implementation complete; PR CI is pending, so the goal remains
**Ready** in `docs/design.md` and is not archived as Done.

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
  `Platform/`; `BrokerAccountCache.Entry` was named `AccountEntry` to keep type names unique; the two files
  over 800 lines are recorded in `.harness/loc-ratchet.txt`; `MsalRuntimeOperationTests` and
  `MsalRuntimeBrokerTests` run `[NotInParallel]` so a freed `GCHandle` slot cannot be reused by another test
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
- All three calls return a start error with no callback when the start error occurs: verified for
  `SignInInteractivelyAsync`, `AcquireTokenInteractivelyAsync` and `DiscoverAccountsAsync` (null callback).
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
| `dotnet fsi build.fsx gate --json` at tracked head `683f8a1` | 1 | 17/18 PASS; `dependency-guard` failed with 2 `DEPEND.tracked-native` findings. Self-test: 135 passed; CodecTests JIT/AOT: 349 each, 0 failed; HostTests: 299, 0 failed; smoke: 22 passed. This supersedes the implementation run's unstaged gate result. |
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
added harness files; the review-round gate above is the authoritative baseline for that check.

**CI status / residual:** no commit or push was performed by this implement stage, so there is no final-head PR CI
run id. Therefore the `guards` job's CL-7 `not run (no cache)` log line, the windows-latest job's
`msalruntime-fetch` + CL-7 PASS lines, the linux-x64/osx-arm64/tier-2 `publish` + `dependency-guard --binaries` +
`smoke` records, and the final-head `git ls-files` checks remain **pending CI**. NativeAOT cannot cross-OS compile
on this Windows host; only win-x64 publish/binary-guard/smoke were observed locally. The goal remains **Ready**
(implemented; merge/CI green pending), not Done. No live owner broker token/sign-in transcript was run; that is an
external optional check.

## Contract proof rows and mutation logs

Each mutation was run singly with the product source edited, then restored; the raw red output is in
`Q:/repos/ghcp-wt/g0019a-mutation-logs/<id>.txt` and the restored green rerun in `<id>.green.txt`. All 37 red logs
exit non-zero on a test assertion or self-test failure (no compile error); all 37 green reruns exit 0. The
first two lines of each new log are the exact command and the exact `file:line old -> new` mutation. The
three tracked/package logs already present in the directory use the recorded PowerShell command form; their
green reruns pass the same self-test. Failing test names below are copied from the respective red log and
match with `grep -F`.

| Contract row | Executed proof tests (all green in the final suites unless noted) | Mutation log / test named in that red log |
|---|---|---|
| Verify (Host + Codec) | `Ghcp.HostTests.MsalRuntimeProvisionerTests.RealPinnedPackageInstallsWithProductionPinsAndVerifier`, `SyntheticPackageDownloadsVerifiesNoticeFirstAndInstallsOnlyPinnedEntry`, `RefusedDownloadsAndVerificationLeaveNoFinalOrTempFile`; `Ghcp.CodecTests.Platform.AuthenticodeTests.*` | `verify-nupkg-pin.txt`: `Ghcp.HostTests.MsalRuntimeProvisionerTests.RefusedDownloadsAndVerificationLeaveNoFinalOrTempFile`; `verify-signer-policy.txt`: `Ghcp.CodecTests.Platform.AuthenticodeTests.SignerPolicyRejectsWrongRootWrongSubjectMissingEkuAndSingleElement` |
| Authenticode (CodecTests) | `RealPinnedImagePassesRevocationNoneAndPolicy`, `FlippedTextByteFailsWithBadDigest`, `CatalogSignedSystem32ImageWithoutEmbeddedSignatureFails`, `SignerPolicyRejectsWrongRootWrongSubjectMissingEkuAndSingleElement`, `ResultMappingCoversOfflineWarningsAndEveryFailureClass`, `TrustFlagsUseNoRevocationAtLoadAndWholeChainAtOnlineInstall` | `auth-root-thumbprint.txt` and `auth-leaf-subject.txt`: `Ghcp.CodecTests.Platform.AuthenticodeTests.SignerPolicyRejectsWrongRootWrongSubjectMissingEkuAndSingleElement`; `auth-load-revocation.txt`: `Ghcp.CodecTests.Platform.AuthenticodeTests.TrustFlagsUseNoRevocationAtLoadAndWholeChainAtOnlineInstall` |
| Download trust | `NuGetClientUsesConfiguredTrustForTlsDownload` (envA/configA/none/envB) | `trust-outside-factory.txt`: `Ghcp.HostTests.MsalRuntimeInstallTests.NuGetClientUsesConfiguredTrustForTlsDownload` |
| Download routing | `ProxyEnvRoutingAndOffMode` (connect/socks/off), `PrimaryHttpErrorFallsBackToV2WithNoticeFirst` (404/500), `DownloadRedirectPolicyFollowsAllowedHttpsAndRefusesInvalid` (follow/http/fourth/outside), `MsalRuntimeRedirectPredicateTests.NuGetRedirectPredicateChecksHttpsAndNuGetHostSuffix`, `MsalRuntimeDownloadTests` | `routing-no-proxy.txt`: `Ghcp.HostTests.MsalRuntimeInstallTests.ProxyEnvRoutingAndOffMode`; `routing-auto-redirect.txt`: `Ghcp.HostTests.MsalRuntimeInstallTests.DownloadRedirectPolicyFollowsAllowedHttpsAndRefusesInvalid`; `routing-redirect-host.txt`: `Ghcp.HostTests.MsalRuntimeRedirectPredicateTests.NuGetRedirectPredicateChecksHttpsAndNuGetHostSuffix` |
| Install races | `TwoConcurrentInstallersYieldOneVerifiedFile`, `StaleTemporaryFilesAreCleanedAndLockedOnesKept`, `CorruptHeldFinalIsRefusedNeverLoadedAndUnlockedCorruptFinalIsReplaced`, `SyntheticPackageDownloadsVerifiesNoticeFirstAndInstallsOnlyPinnedEntry`, `DeclaredLengthMismatchAndInflatedOverrunAreRefusedAndLeaveNoFile`, `InflatedEntryPastPinnedLengthIsStoppedAtLengthPlusOne`, `Arm64PinnedEntryKeepsArm64FileName`, `ClosedLoopbackPortFailsImmediatelyWithoutFileAndStallHonorsDeadlineBackoffAndCancellation` | `race-move-overwrite.txt`: `Ghcp.HostTests.MsalRuntimeProvisionerTests.TwoConcurrentInstallersYieldOneVerifiedFile`; `race-whole-package.txt`: `Ghcp.HostTests.MsalRuntimeProvisionerTests.SyntheticPackageDownloadsVerifiesNoticeFirstAndInstallsOnlyPinnedEntry`; `race-backoff-chain.txt`: `Ghcp.HostTests.M365BrokerChainTests.ReverseOrderFallsThroughOnceWhenMsalCannotRun`; `race-length-after-inflate.txt`: `Ghcp.HostTests.MsalRuntimeProvisionerTests.InflatedEntryPastPinnedLengthIsStoppedAtLengthPlusOne` |
| `m365 install` CLI | `InstallCliPrintsNoticeBeforeFirstRequestAndSecondRunDownloadsNothing`, `BackgroundInstallLogsTheNoticeOnceBeforeFirstRequest`, `InstallCliFailureExitsOneWithUnavailableAndLeavesNoFile`, `InstallCliUsageAndConfigurationErrorsExitExpectedCodes`, `PrimaryHttpErrorFallsBackToV2WithNoticeFirst`, `DownloadRedirectPolicyFollowsAllowedHttpsAndRefusesInvalid`, `ProxyEnvRoutingAndOffMode`; `MsalRuntimeUnsupportedCliTests` is `RunOn(Linux|MacOS)` and skipped on Windows | `cli-notice-after.txt`: `Ghcp.HostTests.MsalRuntimeInstallTests.InstallCliPrintsNoticeBeforeFirstRequestAndSecondRunDownloadsNothing`; `cli-process-env.txt`: `Ghcp.HostTests.MsalRuntimeInstallTests.InstallCliUsageAndConfigurationErrorsExitExpectedCodes` |
| Path walk | `JunctionInsideNativePathRefused`, `JunctionCreatedAfterWalkCaughtByFinalPathCompare`, `WrongDaclOnUserOwnedNativeDirectoryIsRepaired`, `NativeDirectoryOwnedByAnotherSidIsRefusedNeverAdopted` (skip non-elevated), `PureSddlAncestorVectorsAndGenericMappingAndInheritOnly`, `DefaultLocalAppDataChainPassesAncestorCheck`, `RemovableAndRemoteVolumesAreRefused`, `NonNtfsFileSystemIsRefused`, `UncAndRemoteUncPathsAreRefused` | `path-inherit-only.txt` and `path-generic-map.txt`: `Ghcp.CodecTests.Platform.MsalRuntimeLoaderTests.PureSddlAncestorVectorsAndGenericMappingAndInheritOnly`; `path-final-compare.txt`: `Ghcp.CodecTests.Platform.MsalRuntimeLoaderTests.JunctionCreatedAfterWalkCaughtByFinalPathCompare` |
| Load | `MsalRuntimeChildProcessTests.LoadDecoyChildNeverMapsUninstalledOrImportDecoys`, `FlippedCachedByteIsRefusedByNormativePinBeforeLoad`, `RealPinnedDllLoadsWithProtectedCacheDirectoryAndStaysUnwritableAndUndeletable`, `LoaderCallsLoadLibraryExWOnceWithAbsolutePathZeroFileAnd0x900`, `ResolverCallsGetModuleHandleExWPerInvocationAndModuleSurvivesOneFreeLibrary`; platform R9 self-test fixtures | `load-resolver-zero.txt`: `Ghcp.CodecTests.Platform.MsalRuntimeChildProcessTests.LoadDecoyChildNeverMapsUninstalledOrImportDecoys`; `load-hash-skip.txt`: `Ghcp.CodecTests.Platform.MsalRuntimeLoaderTests.FlippedCachedByteIsRefusedByNormativePinBeforeLoad`; `load-native-library.txt`: `Ghcp.CodecTests.Platform.MsalRuntimeLoaderTests.LoaderCallsLoadLibraryExWOnceWithAbsolutePathZeroFileAnd0x900`; `load-resolver-no-ref.txt`: `Ghcp.CodecTests.Platform.MsalRuntimeLoaderTests.ResolverCallsGetModuleHandleExWPerInvocationAndModuleSurvivesOneFreeLibrary` |
| ABI | `RealPinnedDllSelfCheckStartupAuthParametersAndContext` (all 33 exports, Startup/AuthParameters/Context/Release/Shutdown) | `abi-export-drop.txt`: `Ghcp.CodecTests.Platform.MsalRuntimeAbiTests.RealPinnedDllSelfCheckStartupAuthParametersAndContext` |
| CL-8 | `SetDefaultDllDirectoriesBlocksExeDirAndCwdDecoysInChildren` (smoke, cl8-control, cl8-call; decoy names `decoy-exe.dll`/`decoy-cwd.dll`; exit 126) | `cl8-restrict-remove.txt`: `Ghcp.CodecTests.Platform.MsalRuntimeChildProcessTests.SetDefaultDllDirectoriesBlocksExeDirAndCwdDecoysInChildren` |
| A failure mapping | `StatusMappingCoversEveryResponseStatusAndFallbacksUseCorrectCauses` (0-22 and `int.MaxValue`), `EmptyAccessTokenIsBackendFailure`, `NotInstalledReportsInstallableWithoutNativeCalls`, `MissingExportFailsSelfCheckWithoutStartup`, `StartupFailureIsUnavailableWithDistinctCause` | `failure-status-19-20.txt`: `Ghcp.CodecTests.Platform.MsalRuntimeBrokerTests.StatusMappingCoversEveryResponseStatusAndFallbacksUseCorrectCauses` |
| A accounts | `ListsAccountsAndEqualsWinRtAccountShape`, `InteractiveWithSelectedAccountUsesAcquireTokenInteractively`, `InteractiveWithoutAccountUsesSignInInteractivelyWithHint` | `accounts-home-getter.txt`: `Ghcp.CodecTests.Platform.MsalRuntimeBrokerTests.ListsAccountsAndEqualsWinRtAccountShape` |
| A account cache / CL-2 (a) | `AccountCacheBorrowsReusesEvictsOnFailureAndReleasesOnlyAfterLateCompletion`; 0019 `BrokerAccountCacheTests` remain green | `cache-eviction-direct.txt`: `Ghcp.CodecTests.Platform.MsalRuntimeBrokerTests.AccountCacheBorrowsReusesEvictsOnFailureAndReleasesOnlyAfterLateCompletion` |
| Late completion and abandon | `FourAbandonedCallsDisableUntilRestartAndSkipShutdownOnDispose`, `UnverifiedStartErrorKeepsCookieUntilLateCallbackFreesIt`, `DeadlineIsArmedAfterTheStartCallReturns`, `CallbackConcurrentWithBlockedCancelReleasesOnceByTimeoutPath`, `TimeoutSkipsCancelWhenPublishedHandleIsZeroAndReleasesLateOnce` | `abandon-shutdown-always.txt`: `Ghcp.CodecTests.Platform.MsalRuntimeBrokerTests.FourAbandonedCallsDisableUntilRestartAndSkipShutdownOnDispose` |
| Deadlines / CL-6(A) | `DiscoverAccountsDeadlineIsThirtySecondsAndCancelsPublishedHandle`, `AcquireTokenSilentlyDeadlineIsThirtySecondsAndCancelsPublishedHandle`, `SignInInteractivelyDeadlineIsOneHundredTwentySecondsAndCancels`, `AcquireTokenInteractivelyDeadlineIsOneHundredTwentySecondsAndCancels`, `CredentialPassDeadlineStopsSilentPassAtNinetySeconds` | `deadline-discover.txt`: `Ghcp.CodecTests.Platform.MsalRuntimeBrokerTests.DiscoverAccountsDeadlineIsThirtySecondsAndCancelsPublishedHandle` |
| Release gate / CL-1..CL-5, CL-9 | `InlineCallbackThenStartErrorReturnsStartErrorAndNeverDropsBelowZero`, `TimeoutSkipsCancelWhenPublishedHandleIsZeroAndReleasesLateOnce`, `StartErrorReleasesOnceImmediatelyForBothAsyncHandleShapes`, `CallbackInvokedSynchronouslyInsideStartReleasesOnceAfterStartReturns`, `CallbackConcurrentWithBlockedCancelReleasesOnceByTimeoutPath`, `CancelErrorHandleIsReleasedExactlyOnceAndCancelNeverSeesZero`, `OperationDeadlineCoversSignInSilentlyAsync` | `gate-callback-cas.txt`: `Ghcp.CodecTests.Platform.MsalRuntimeOperationTests.InlineCallbackThenStartErrorReturnsStartErrorAndNeverDropsBelowZero`; `gate-cancel-zero.txt`: `Ghcp.CodecTests.Platform.MsalRuntimeOperationTests.TimeoutSkipsCancelWhenPublishedHandleIsZeroAndReleasesLateOnce` |
| `dependency-guard` content | `self-test` cases `dependency-guard.CL-7.utf16`, `prefix`, `unsigned`, `native-fixture` with the fetched cache; `dependency-guard --binaries artifacts/publish/win-x64` PASS | `dep-unsigned.txt`: `dependency-guard.CL-7.unsigned`; `dep-utf16.txt`: `dependency-guard.CL-7.utf16`, `dependency-guard.CL-7.native-fixture` |
| `dependency-guard` tracked/package | self-test tracked cases and `dependency-guard.fail-identity-package` / `fail-csharp` / `pass`; real tree gate `dependency-guard` 0 findings | `tracked-rule.txt`: `dependency-guard.tracked.msalruntime.dll`, `dependency-guard.tracked.microsoft.identity.client.nativeinterop.0.20.7.nupkg`; `tracked-extension.txt`: `dependency-guard.tracked.MsalRuntimeNative.cs`, `dependency-guard.tracked.msalruntime-notes.md`; `package-prefix.txt`: `dependency-guard.fail-identity-package` |
| Notice | `MsalRuntimeNoticeTests.SourceHeaderAndThirdPartyNoticesCarryTheSameMicrosoftMitNotice` | `notice-drift.txt`: `Ghcp.CodecTests.Platform.MsalRuntimeNoticeTests.SourceHeaderAndThirdPartyNoticesCarryTheSameMicrosoftMitNotice` |

## Review round 1 proof

Each log below is under `Q:/repos/ghcp-wt/g0019a-mutation-logs/`. The `r1fix-*.txt` file
contains a single mutation and its raw red output; the matching `.green.txt` contains the restored run.
For the Linux teardown finding, the red log is a characterization of the original unmodified hook.
The unchanged production code was also characterized before the fixes: the five new install-policy,
warning and concurrency cases failed as expected, and the throwing-start case reached the fake error
decoder with an unissued handle. The existing post-load identity check required new proof, not a product change.

| Finding | Mutation log basename(s) | Failing test or guard case in the red log |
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
| Linux gate / Windows-only trust teardown | `r1fix-windows-trust-hook` | `Ghcp.HostTests.MsalRuntimeInstallTests.DownloadRedirectPolicyFollowsAllowedHttpsAndRefusesInvalid(http)` (TUnit ran the class teardown after all cases were skipped; the Windows snapshot verification is unchanged) |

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
No rebase or CI run was made in this fix stage.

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
No contract file was archived or rewritten; final merge/CI remains the gate for marking the goal Done.
