# 0019a - M365 backend A (msalruntime C API, on-demand verified download)

Status: Done (PR #13)
Prerequisite: 0019 (merged, `d0b7298`), 0004 and 0004c accepted. 0004 owns `UpstreamProxyMode`, `GhcpOptionsResolver`
and `GhcpCli`'s exit-2 mapping. 0004c owns `extraCaCertsPath`, `UpstreamTrustAnchors`, the shared handler factory in
`CopilotHttpClientSetup` and `trust-guard`. Authored stacked on the 0004c branch (`c728dfc`) under
`briefs/stacked-goal-guidance.md`: the prerequisite code on this branch counts as accepted. Before merge, the branch is
rebased onto `main` after 0004 and 0004c merge, and onto Goal 0002b (egress guard) once that merges. If 0002b's guard
flags a test here, fix the test, never the guard.
Design: [aot-and-dependencies](../docs/design/aot-and-dependencies.md) ("M365 broker backends": backend A, "Guards",
"Tests"), [slice-map](../docs/design/slice-map.md) (`IM365TokenBroker`, "Failure classes", "Accounts"),
[security](../docs/design/security.md) ("M365 broker", "Native code supply", "ABI risk"),
[harness-and-ci](../docs/design/harness-and-ci.md) (`dependency-guard`, `msalruntime-fetch`); D16, D17
Parity rows: M365 broker credential (backend A), `ghcp m365 install [--json]`, deltas `m365-in-process` and
`m365-install-transport` (new, Q3).
Reference: ghc-proxy `msc-auth/Program.cs` (MSAL parameters only); Microsoft's MIT `MSALRuntime*.h` headers in
`pymsalruntime-0.15.0a1.tar.gz` `build_resources/` (the only ABI source; evidence "Provenance").
Evidence: [m365-auth-aot-spike](../docs/evidence/m365-auth-aot-spike.md) (spikes A2, C; "Start-call failure", "Fold test");
[0019 evidence](../docs/evidence/0019-m365-broker-chain-winrt.md).
Split from the former 0019 (2026-12-16) together with [0019](0019-m365-broker-chain-winrt.md) and [0019b](0019b-m365-target.md).
Reconciled 2026-12-17 with the code of 0019, 0004 and 0004c (open questions: `briefs/g0019a-notes.md`).

## Why

Backend B can break with a Windows update (`wam_compat=2.0` is undocumented). Backend A is the fallback that keeps M365
working, without shipping any non-MIT code: ghcp fetches Microsoft's DLL from nuget.org on demand, verifies it, and
calls its C API directly. 0019 registered `msal` as `UnsupportedM365TokenBroker("msal", "msal backend not built (Goal
0019a)")` (`PlatformRegistration.AddWindowsM365`); this goal replaces that registration.

## What exists (do not rebuild)

- Seam `Platform/IM365TokenBroker` (`Name`, `GetAvailabilityAsync`, `ListAccountsAsync`, `AcquireSilentAsync`,
  `SignInAsync`, `GetInstallState`, `InstallAsync`) and its value types: `M365AvailabilityKind {Ready, Installable,
  Unavailable}`, `M365InstallKind {NotApplicable, NotInstalled, Installing, Installed, Failed}`,
  `M365BackendInstallState(Kind, Path, Version, Verified, Cause)`, `M365FailureClass`, `M365BrokerResult<T>`.
- `M365BrokerChain` already starts a single-flight background `InstallAsync` for an `Installable` backend (not in an
  accounts pass) and reports install state in `StatusAsync`. `M365BrokerCredential` is the only consumer of the seam
  (`platform-guard` `R9.broker-seam`). `MsalRuntimeM365TokenBroker` is already in `platform-guard`'s concrete-broker
  pattern, so only `PlatformRegistration` may name it.
- `Platform/Windows/BrokerAccountCache` (count gate, `evicted` CAS, remove by key and identity, `retain`/`release`
  callbacks, test seams `afterMark`/`afterIncrement`) with its generic proofs in `BrokerAccountCacheTests`.
  `WinRtAbandonment` (outstanding count, disabled at 4). `WinRtM365TokenBroker` takes its 30 s / 120 s deadlines through
  an internal constructor; A follows the same pattern.
- `CopilotHttpClientSetup.AddUpstreamClients(services, primaryHandlerFactory, proxy, configureSocketsHandler,
  trustAnchors)`: the only place that may call `AddHttpClient` or construct a handler (`trust-guard`
  `TRUST.handler-factory-allowlist`). `UpstreamTrustWiringTests` scans every `CreateClient(` call in `src` and requires
  each argument to be a `CopilotHttpClientSetup` `const string`.
- Test infrastructure: `tools/Ghcp.MockUpstream` (`--connect-proxy` CONNECT + SOCKS5 stub, `--tls-port`/`--tls-dir`,
  `--proxy-log`), `TestCertificateAuthority` (linked into both test projects), `HostTests/OutboundGuard`,
  `HostTests/Platform/TrustStoreSnapshot`, `FakeTimeProvider`.
- `.harness/DependencyGuard.fs`: the source half (`Microsoft.Identity.Client*` in projects, props, targets, lock files and
  `.cs` code) and the binary **file-name** half (`msalruntime*`, `Microsoft.Identity.Client*`). It has no content check.

## Scope

- **Backend A** in `src/Ghcp/Platform/Windows/` only (all Windows-only code lives there; `platform-guard` R9), per
  aot-and-dependencies.md "Backend A": `MsalRuntimeM365TokenBroker`, `MsalRuntimeNative` (33 `LibraryImport` entries
  from the headers, MIT notice header comment; `msalruntime` is never listed as a direct P/Invoke, so binding stays
  lazy and goes through the resolver), `MsalRuntimeOperation` (release gate), `MsalRuntimeCompletion`,
  `MsalRuntimeSelfCheck`, `MsalRuntimeProvisioner` (fetch, extract one entry, `MsalRuntimePins`),
  `AuthenticodeVerifier`, `MsalRuntimeLoader` (path walk, owner/DACL, final-path compare, held handles, absolute load,
  file-id tripwire, throwing resolver). Native calls go through one internal function table that tests replace with a
  fake native layer, as 0019 did for WinRT; the product code above the table is the code under test.
  - **Extraction bound (zip bomb).** The provisioner inflates the one pinned entry into a counted stream that stops at
    the pinned entry length + 1 byte. An entry whose declared (`ZipArchiveEntry.Length`) or actual inflated length
    differs from the pin is refused before any hash is computed, and no file is left behind.
  - **Absolute load with pinned search flags (P1-4).** `MsalRuntimeLoader` maps the verified file with
    `[LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    LoadLibraryExW(absolutePath, 0, LOAD_LIBRARY_SEARCH_SYSTEM32)` (`0x800` only: the image's static imports
    resolve from System32/KnownDLLs, never from the verified image's own directory, so a sibling DLL dropped into
    the cache directory cannot be mapped as a dependency), called through the function table. It never calls
    `NativeLibrary.Load(string)`/`TryLoad(string,
    ...)`; the new `platform-guard` rule `R9.native-library-load` fails on the regex
    `\bNativeLibrary\s*\.\s*(?:Try)?Load\s*\(` (whitespace variants caught, `LoadLibrary*` names not) and on
    `using static System.Runtime.InteropServices.NativeLibrary;` (which would allow a bare `Load(`), in any code
    (comments excluded) under `src/` (`NativeLibrary.TryGetExport` and `SetDllImportResolver` stay allowed), with a
    `self-test` fail fixture for each form. Verified 2026-12-17 by decoding the IL of
    `System.Runtime.InteropServices.NativeLibrary.LoadFromPath` in both 11.0.1 CoreLibs on this host
    (`microsoft.netcore.app.runtime.nativeaot.win-x64/11.0.1/.../System.Private.CoreLib.dll` and
    `C:\Program Files\dotnet\shared\Microsoft.NETCore.App\11.0.1\System.Private.CoreLib.dll`): `LoadFromPath` passes
    the constant `8` (`LOAD_WITH_ALTERED_SEARCH_PATH`) to `LoadLibraryHelper`, which calls
    `Kernel32.LoadLibraryEx(path, 0, flags & 0xFFFFFF00)` and then `(flags & 0xFF)`, so the effective call is
    `LoadLibraryExW(path, 0, LOAD_WITH_ALTERED_SEARCH_PATH)`. Per the Win32 "Dynamic-link library search order"
    documentation, that flag resolves the DLL's own static imports with the alternate standard order (DLL dir,
    System32, Windows, CWD, `PATH`), not with the `SetDefaultDllDirectories` set. The spike C import table (49
    imports, all in System32 or KnownDLLs) is recorded in the evidence, so today's pinned bytes are not exploitable
    either way; the `0x800` flags remove the dependence on that fact. The pinned imports all resolve from System32
    either way, and the sibling-decoy child process observes the difference directly: the `load-native-library`
    mutation that adds `0x100` (`LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR`) turns `pinned-load` into `failed`, while the
    unchanged flags load the same image. The System32-only flags are additionally proven by the fake function table
    and the guard rule (Load row).
  - **Independent module reference per resolver call (F3).** NativeAOT's `FixupModuleCell` binds a cell with
    `Interlocked.CompareExchange` and calls `FreeLibrary` on the handle of a thread that loses the race. Each resolver
    invocation for `msalruntime` therefore returns a handle carrying its own module reference:
    `GetModuleHandleExW(0, <absolute verified path>, out h)` on the already-loaded module, through the function
    table. A runtime `FreeLibrary` on a lost fixup race is then balanced; the loader's own `LoadLibraryExW` reference
    is never released for the process lifetime.
  - **AOT interop shape.** The completion callback is a static
    `[UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]` method passed as `delegate* unmanaged[Cdecl]`; the
    cookie is a `GCHandle` (normal, freed exactly once per CL-1/CL-9). No `Marshal.GetFunctionPointerForDelegate`, no
    delegate marshalling. `os_char*` parameters use `StringMarshalling.Utf16`. Bindings stay lazy: no `DirectPInvoke`
    item for `msalruntime`, so binding goes through the resolver. The AOT ABI run (`test --aot`, win-x64) is the
    proof that the shape works under NativeAOT.
  - Deadlines (30 s call, 120 s interactive), the fetch deadline (120 s), the backoff (10 min) and the
    `RevocationMode` are **internal constructor parameters** with those defaults, like `WinRtM365TokenBroker`.
    `M365BrokerTimeouts` belongs to the `M365BrokerCredential` slice, and `Platform` must not depend on a slice.
    aot-and-dependencies.md "Install" is corrected to say so.
  - The account cache **is** `BrokerAccountCache` with `retain: null` (ownership transfer; MSALRuntime has no AddRef)
    and `release: ReleaseAccount`. No second cache type. `ReleaseAccount` is called only from that release delegate.
  - Abandon accounting reuses `WinRtAbandonment`, renamed to the backend-neutral `BrokerAbandonment` in this PR
    (`naming-guard` list and aot-and-dependencies.md updated). No second copy.
- **Process start** (Windows only, through one `Platform/` seam called first in `GhcpProgram.Main`):
  `SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32 | LOAD_LIBRARY_SEARCH_USER_DIRS)`, then the single
  `NativeLibrary.SetDllImportResolver` for the `Ghcp` assembly. For `msalruntime` it returns a new reference to the
  verified module (`GetModuleHandleExW`, see above) or throws `DllNotFoundException`; for any other name it returns 0
  (default probing, which WinRT's `combase` needs).
  `GhcpProgram` stays free of OS checks.
  - The seam has two idempotent entry points (P1-5), because tests never run `GhcpProgram.Main`, CL-8 forbids
    `SetDefaultDllDirectories` in the test host, and `SetDllImportResolver` throws when called twice for one
    assembly: `RegisterResolver()` (once per process, guarded by a static `Interlocked.CompareExchange`; the Load and
    ABI test rows call it) and `RestrictDllSearch()` (`SetDefaultDllDirectories`; product start and the CL-8 child
    only). `Main` calls both, `RestrictDllSearch` first. Both are no-ops off Windows (selected once in `Platform/`).
- **Registration.** `PlatformRegistration.AddWindowsM365` registers `MsalRuntimeM365TokenBroker` as `msal` in place
  of the placeholder. Linux/macOS keep `UnsupportedM365TokenBroker` for both names, unchanged.
- **Download client `nuget`** (review note 0004c, `:30`). It is built **by the shared handler factory**:
  `CopilotHttpClientSetup` gains `public const string NuGetClientName = "nuget"`, and `AddUpstreamClients` registers it
  next to `github` and `copilot`, with the same `proxy`, `configureSocketsHandler` and `trustAnchors`. That puts it in
  all three existing registration points (`start` bootstrap, `GhcpApplication`, `auth`) and in `m365`. Client-level
  settings only: `HttpClient.Timeout` 120 s, and `AllowAutoRedirect = false` set inside `CopilotHttpClientSetup`
  (redirects are followed by the provisioner: `https` and a host of `nuget.org` or `*.nuget.org` only, at most 3).
  The 64 MB cap is enforced while streaming (`Content-Length` over the cap is refused before reading, and a running
  count stops the read). The provisioner gets its `HttpClient` from a `Platform`-owned seam that the composition root
  fills with `CreateClient(CopilotHttpClientSetup.NuGetClientName)`; `Platform/` never references a `Features`
  namespace, and no `src` file outside `CopilotHttpClientSetup.cs` calls `AddHttpClient` or builds a handler.
  `UpstreamTrustWiringTests` then finds >= 3 client names and gains an `m365` registration point, and it asserts
  `AllowAutoRedirect == false` for `nuget` only.
- **Feed URLs** (`MsalRuntimePins`/provisioner constants): primary
  `https://api.nuget.org/v3-flatcontainer/microsoft.identity.client.nativeinterop/<v>/microsoft.identity.client.nativeinterop.<v>.nupkg`,
  fallback `https://www.nuget.org/api/v2/package/Microsoft.Identity.Client.NativeInterop/<v>`. The feed base and the
  redirect-host predicate are internal constructor parameters so tests point them at the loopback mock. The product
  reads **no** environment variable or config key for the feed.
- **`ghcp m365 install [--json]`** in `M365Command` (parity row: no `--auth-backends`; install targets `msal`
  whatever the order, slice-map.md). It goes through the `M365BrokerCredential` entry point, which alone calls
  `IM365TokenBroker.InstallAsync`/`GetInstallState`.
  - `M365Command.Create` takes the injected `IPlatformEnvironment` and `Action<SocketsHttpHandler>?` from `GhcpCli`, as
    `start` and `auth` do, and uses that environment for `AddGhcpPlatform` (today it reads the process environment).
  - All five subcommands share one composition: `GhcpOptionsResolver` (CLI > env > file > default) supplies
    `UpstreamProxyMode` (`GHCP_USE_ENV_PROXY=1`; `m365` adds no `--proxy-env` flag) and `extraCaCertsPath` /
    `GHCP_EXTRA_CA_CERTS`, loaded with `UpstreamTrustAnchors.LoadAsync`; then `AddUpstreamClients`. New slice row
    `M365Command -> GhcpConfiguration` and `M365Command -> UpstreamProxyFromEnv` (slice-map.md and
    `.harness/slice-dependencies.txt`). `UpstreamDispatch` is already `Any`.
  - **Parity delta `m365-install-transport` (Q3, new row in parity-matrix.md):** `m365 install` honors
    `GHCP_USE_ENV_PROXY=1`/`UpstreamProxyMode` and `extraCaCertsPath`/`GHCP_EXTRA_CA_CERTS`, has no `--proxy-env`
    flag, and has no ghc-proxy equivalent.
  - Exit codes, as `auth`: 0 installed (also when already installed and verified); 1 for an install failure (class
    `Unavailable`, the cause), a refused config value (`GhcpConfigurationException`, `UpstreamTrustConfigurationException`,
    proxy-env-strict) or an I/O error; 2 for a usage or parse error (`GhcpCli`'s one mapping, delta `cli-usage-exit`) or
    an app-dir location error. On Linux/macOS `install` exits 1 with class `Unavailable` and "M365 requires the Windows
    token broker", with no network call. JSON: `{"backend":"msal","installState":{kind,path,version,verified,cause}}`
    on success, 0019's failure object otherwise.
  - The one-line license notice (security.md "M365 broker") is written to stderr by `m365 install`, and logged once
    through `[LoggerMessage]` by a background install, **before the first request is sent**.
  - **Seam hook (Q4, minimal).** `IM365TokenBroker.InstallAsync` becomes `InstallAsync(Action<string>? notice,
    CancellationToken cancellationToken)`; nothing else on the seam changes. A backend that downloads invokes `notice`
    synchronously, exactly once, with the notice line, before its first request is sent, and never when no download
    happens. (`IProgress<T>` is not used: `Progress<T>` posts asynchronously and would lose the ordering.)
    `M365BrokerCredential`'s install entry point and `M365BrokerChain`'s background install pass the callback through
    (stderr writer for `m365 install`, the `[LoggerMessage]` for the background install).
    `UnsupportedM365TokenBroker` and `WinRtM365TokenBroker` take the parameter and never invoke it. slice-map.md
    `IM365TokenBroker` is updated in the same PR; the 0019 fakes gain the parameter only.
- **Install state mapping** (`GetInstallState` / `GetAvailabilityAsync`): not installed and not in backoff ->
  `NotInstalled` / `Installable`; install running -> `Installing` / `Installable`; verified and loaded -> `Installed`
  (path, version `0.20.7`, `Verified = true`) / `Ready`; failed or in backoff -> `Failed` (cause) / `Unavailable`
  (cause), and a cached image that fails verification -> `NotInstalled` / `Installable` (rejection cause), since
  only an install can replace it. `GetInstallState` and `GetAvailabilityAsync` never create `<app dir>/native`,
  never download, never delete a rejected image and never record a backoff: reporting the state (`m365 status`) is
  read-only. The active probe a token request runs before its operation is what removes a rejected image and starts
  the backoff, so a status query never changes what a later request observes.
- **One-shot CLI and background install.** `m365 token|login` do not wait for a background install the chain starts.
  The install runs under the chain's `stopping` token; a process exit mid-download leaves at most a `.tmp-*` file,
  which the next start removes (stale-temp row).
- **`msalruntime-fetch`** harness command (`.harness/`, F#): plain HTTPS GET of the pinned nupkg into git-ignored
  `artifacts/msalruntime/` (a `--feed <url>` override for hosts where `api.nuget.org` fails TLS; never committed),
  verifies the nupkg, file, 4 KiB-prefix and unsigned-image pins for both RIDs, and extracts only the pinned entries.
  It runs on every OS (hashes only; Authenticode is a Windows test). It is a harness download, not a test. In CI only
  the windows (win-x64) job runs it (Q2); the `guards` job never runs it and stays offline. The CL-7 self-test cases
  that need only the cached image bytes (the 4 KiB-prefix and unsigned-image cases) therefore run on every host whose
  cache exists, not just win-x64; only the NativeAOT fixture case needs a win-x64 host as well.
- **`dependency-guard` content checks** (CL-7), at every `MZ`+`PE\0\0` offset of `ghcp[.exe]`: the SHA-256 of the next
  4 KiB equals a pinned per-RID **prefix hash** (new pin `Prefix4KSha256`; the guard needs no DLL bytes, so it runs on
  every RID without `msalruntime-fetch`), or the rebuilt unsigned image equals the pinned unsigned-image hash; plus the
  UTF-8 string `Microsoft.Identity.Client.NativeInterop.dll`. The guard reads the pins from `MsalRuntimePins.cs`
  (one source of truth) and fails closed if it cannot parse them.
- **`DEPEND.tracked-native`** (new rule, stays in 0019a under the Q8 cut): fails on any tracked path (`git ls-files`)
  whose file name matches `msalruntime*` case-insensitively **and** whose extension is not `.cs` or `.md`, and on any
  tracked `.nupkg` whose file name starts with `microsoft.identity.` (case-insensitive). `MsalRuntime*.cs` and
  `goals/0019a-m365-broker-msalruntime.md` therefore pass. The self-test builds its fail fixture (a tracked
  `msalruntime.dll` and a tracked `microsoft.identity.client.nativeinterop.0.20.7.nupkg`, both a few dummy bytes) and
  its pass fixture (`MsalRuntimeNative.cs`, `msalruntime-notes.md`) in a temp `git init` repo under
  `Path.GetTempPath()`, runs the rule against that repo, and deletes it; the fixture is never committed.
- **Package rule widened (P2-9, stays in 0019a).** The source half's package rule bans every `Microsoft.Identity.*`
  package id (regex `(?<![\w.])Microsoft\.Identity\.[\w.-]+`, so `Microsoft.IdentityModel.*` still passes, as the
  existing pass fixture requires) in `*proj`, props, targets and lock files. The `.cs` code half keeps
  `Microsoft.Identity.Client*`. New self-test fail fixture: `Microsoft.Identity.Abstractions` in a project file.
- **Docs touch-up (Q5).** `goals/0019-m365-broker-chain-winrt.md:64-66` says parse errors exit "System.CommandLine's
  default, 1, on the 0003 branch". This PR corrects it to exit 2 (`GhcpCli`'s one mapping, delta `cli-usage-exit`),
  in its own commit whose text uses lower-case "goal".
- `THIRD_PARTY_NOTICES.md` at the repo root.
- Mock: `Ghcp.MockUpstream` gains a NuGet feed route (flat-container and v2 paths) serving a package file given by
  option, on both the HTTP port and `--tls-port`, with control knobs for 404/500 on the primary, redirect chains
  (count, scheme, host), truncation, oversize, a body that stalls, and a request log for ordering assertions. It
  serves the leaf only (0004c rule; `SslStreamCertificateContext` and `ServerCertificateChain` stay banned).

## Done when

1. **Observable pass condition.**
   - `dotnet fsi build.fsx gate --json` exits 0 on the Windows implementation host after `msalruntime-fetch`; every
     group passes, and `guards` (including `trust-guard`, `platform-guard`, `naming-guard`, `slice-deps-guard`,
     `dependency-guard`, and 0002b's egress guard after that rebase) reports 0 findings.
   - The PR CI run on the final pushed head is green on all three tier-1 jobs. The `guards` job does **not** run
     `msalruntime-fetch` and stays offline (Q2); there, `self-test`'s CL-7 case reports `not run (no cache)`, which is
     never PASS. The windows-latest win-x64 job runs `msalruntime-fetch`, then `dotnet fsi build.fsx self-test` (CL-7
     must report PASS; with `CI=true` on Windows, `not run` fails the step), then `gate --group tests`. Linux/macOS still build,
     AOT-publish, pass `dependency-guard --binaries` (content check included, no fetch needed) and report `msal`
     `Unavailable` with "M365 requires the Windows token broker". Marking the goal Done before that run is green is a
     failure.
   - `publish` stays 0 IL2xxx/IL3xxx on every RID with `-warnaserror`; every publish dir holds only `ghcp[.exe]` (+ pdb);
     `dependency-guard --binaries` fails if any `msalruntime*` file is present or embedded. linux-x64 and osx-arm64
     sizes stay within 0.2 MB of the CI publish artifacts of this branch's parent commit after the final rebase (that
     run id is recorded in the evidence). `ci.yml` keeps publish artifacts 7 days (`retention-days: 7`): if the
     parent's artifacts have expired, re-run `ci.yml` via `workflow_dispatch` on the parent commit and record that run
     id instead (`workflow_dispatch` takes a ref, not a SHA: use `--ref main` if `main` still points at the parent,
     else a temporary branch at the parent commit, deleted afterwards).
   - **`msalruntime.dll` is never committed or shipped:** `git ls-files | grep -iE 'msalruntime[^/]*$' | grep -viE
     '\.(cs|md)$'` prints nothing, and `git ls-files | grep -iE '(^|/)microsoft\.identity\.[^/]*\.nupkg$'` prints
     nothing; `DEPEND.tracked-native` enforces both.
   - The 0019 suites pass unchanged except the two placeholder assertions this goal retires (`M365RegistrationTests`'
     Windows `msal` cause, `Smoke.fs` `m365 backend status`), which now expect `MsalRuntimeM365TokenBroker` /
     `Installable`.
   - Smoke (published binaries, temp `GHCP_HOME`; the existing M365 cases gain that `GHCP_HOME`, which they lack
     today): on win-x64, `m365 status --json` reports `msal` `Installable` with install state `NotInstalled` and leaves
     `<GHCP_HOME>/native` absent; no smoke step runs `m365 install` on Windows. On Linux/macOS, status output is
     unchanged and `m365 install --json` exits 1 with class `Unavailable` and the unsupported cause.
   - Allowlist greps stay as 0004c left them: `git grep -lE "new (SocketsHttpHandler|HttpClientHandler)|AddHttpClient\(" -- src`
     prints only `CopilotHttpClientSetup.cs`; `git grep -lE "RemoteCertificateValidationCallback" -- src` prints only
     `UpstreamTrustAnchors.cs`. `git grep -nE "Ghcp\.Features" -- src/Ghcp/Platform` prints nothing.
   - Each proof test below exists, passes, drives product code (the real broker over the fake native layer, the real
     provisioner and loader, the real pinned DLL, or `GhcpCli.InvokeAsync`) and fails under its named mutation. Inputs
     are minimums; every branch the implementation adds gets a row input; no filler fixtures. Native-layer, loader,
     verifier and ABI tests are in `tests/Ghcp.CodecTests/Platform/` (`RunOn(OS.Windows)`, JIT and NativeAOT; reported
     skipped elsewhere). Download, trust, proxy and CLI rows are in `tests/Ghcp.HostTests/` (real loopback Kestrel via
     the mock, `OutboundGuard.Configure` on every product handler, `TrustStoreSnapshot` around every TLS class). No
     sleeps: deadlines and backoff run on `FakeTimeProvider`; every test has `[Timeout(10_000)]` or less, except the
     CL-8 and decoy child-process rows (`[Timeout(30_000)]`).
   - **Windows test app dirs (F2).** Every Windows loader, ABI, path-walk and verify test roots its app dir under
     `Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ghcp-tests", <guid>)`,
     directly under `%LOCALAPPDATA%`, the chain aot-and-dependencies.md verifies (`C:\Users\<u>\AppData\Local`;
     icacls-checked on the implementation host 2026-12-17: every ancestor and a fresh `ghcp-tests\<guid>` dir pass
     the walk), whatever `TEMP` is. Not under its `Temp` child: some hosts, the implementation host included, give
     other principals explicit `(OI)(CI)(M)` on `%LOCALAPPDATA%\Temp`, and `Modify` includes `DELETE`, which the
     walk refuses. Never under `Path.GetTempPath()` (on the implementation host `TEMP=TMP=Q:\.tools\.temp`, and
     aot-and-dependencies.md refuses a `Q:\`-shaped root by design), the repo checkout or `RUNNER_TEMP`. The test asserts that root first and fails
     naming the cause if the walk refuses it. Each test deletes its `<guid>` dir in a `finally` (after releasing every
     handle the loader holds, which the test owns through the loader instance; a DLL mapped into the test host process
     cannot be deleted, so a leftover dir is tolerated and swept by age (> 1 day) at the start of the next run, never
     a failure). The self-test `git init` fixture does no path walk and stays under `Path.GetTempPath()`.
   - **Download rows' platform and verifier seam (F4).** The HostTests rows that install (Verify, Download trust,
     Download routing, Install races, `m365 install` success) are `RunOn(OS.Windows)`. Synthetic-package rows inject a
     test Authenticode verifier through the provisioner's internal constructor (it accepts the synthetic file and
     records the call; it never touches a store). Only the Verify row's real-package case uses the production verifier
     and the `msalruntime-fetch` cache; without the cache it fails with "run `msalruntime-fetch`", never skips.
     Linux/macOS run only the pure predicate rows (redirect-host predicate, pins and extraction table) and the
     unsupported-CLI cases.
   - **Child-process host (CL-8 and the Load decoy).** The CodecTests assembly is re-invoked with a test-only
     `--ghcp-child <mode>` argument handled before the testing platform starts (JIT: `dotnet <Ghcp.CodecTests.dll>
     --ghcp-child <mode>`; AOT: the AOT test executable with the same argument). Mechanism (F5; property names checked
     2026-12-17 in `Microsoft.Testing.Platform.MSBuild` 2.5.3 `buildMultiTargeting/Microsoft.Testing.Platform.MSBuild.targets`,
     the version locked for CodecTests under TUnit 1.94.1, whose `TUnit.Engine.props` sets
     `IsTestingPlatformApplication=true` and registers its builder hook): `Ghcp.CodecTests.csproj` sets
     `<GenerateTestingPlatformEntryPoint>false</GenerateTestingPlatformEntryPoint>` and sets
     `<GenerateTestingPlatformApplicationHelper>true</GenerateTestingPlatformApplicationHelper>` **explicitly** (its
     default follows `GenerateTestingPlatformEntryPoint`, `targets:170`, so leaving it unset turns it off and the build
     cannot resolve the helper). MSBuild then still generates the internal
     `MicrosoftTestingPlatformApplication.RunAsync(string[] args)` helper (which builds the test application and runs
     the self-registered extensions, TUnit included; `GenerateSelfRegisteredExtensions` does not depend on the entry
     point) but no `Main`. The helper may be emitted inside `$(RootNamespace)`, so `CodecTestsProgram` lives in that
     namespace or fully qualifies the call. A hand-written `CodecTestsProgram.Main(string[]
     args)` dispatches `--ghcp-child <mode>` to the child modes and otherwise returns
     `await MicrosoftTestingPlatformApplication.RunAsync(args)`. Acceptance: under both JIT and `test --aot` the full
     CodecTests count is unchanged from before the switch (same number of tests discovered and run; the pre-switch JIT
     and AOT totals are recorded in the evidence as the baseline before the csproj changes), and a
     `--ghcp-child` smoke mode exits with its expected code. The child calls the product seam
     (`RestrictDllSearch`, `RegisterResolver`, `MsalRuntimeLoader`) and reports through its exit code and stdout. No
     `ghcp` CLI flag, hidden or otherwise, is added.

   | Area | Proof tests (inputs) | Mutation each must catch |
   |---|---|---|
   | Verify (HostTests + CodecTests) | mock serving a synthetic package with test pins, plus the real pinned package from `msalruntime-fetch` served by the mock with the production pins: nupkg SHA-256, file SHA-256, Authenticode + signer policy pass and the file is installed; tampered, truncated, oversized (by `Content-Length` and by a lying length) and wrong-hash downloads are refused and leave no final file; a nupkg pin mismatch (a re-signed package) -> `Unavailable` with cause `nupkg pin mismatch` | nupkg pin check skipped; signer policy skipped |
   | Authenticode (CodecTests, offline; see "Offline Authenticode") | real: the pinned DLL from the git-ignored fetch cache passes WinVerifyTrust and the policy with `RevocationMode.None`; a temp copy with one flipped byte in `.text` fails (`TRUST_E_BAD_DIGEST`); a catalog-signed `System32` file read in place (no embedded signature) fails. Policy (pure, over the chain extracted from `WTHelper*`, fed self-made chains from `TestCertificateAuthority`): Microsoft-shaped leaf + Code Signing EKU + a root whose subject is "Microsoft Root Certificate Authority 2011" but whose thumbprint differs -> refused; correct-looking chain whose leaf subject is `CN=.NET, O=Microsoft Corporation, ...` -> refused; leaf without Code Signing EKU (serverAuth only) -> refused; a one-element chain -> refused. Result mapping (pure, table over HRESULTs): 0 pass; `CRYPT_E_REVOCATION_OFFLINE`/`CERT_E_REVOCATION_FAILURE` pass with a recorded warning at install (`RevocationMode.Online`); `TRUST_E_NOSIGNATURE`, `TRUST_E_BAD_DIGEST`, `CERT_E_UNTRUSTEDROOT`, `CERT_E_CHAINING`, `TRUST_E_EXPLICIT_DISTRUST` and any other non-zero fail. Load flags (pure, over the `WINTRUST_DATA` the verifier builds for the load call): `fdwRevocationChecks = WTD_REVOKE_NONE` and `dwProvFlags` includes `WTD_CACHE_ONLY_URL_RETRIEVAL`; for the install call with `RevocationMode.Online`, `WTD_REVOKE_WHOLECHAIN` | root thumbprint check removed; leaf subject check removed; load verifies with revocation on |
   | Download trust (HostTests) | the `nuget` client against `mock --tls-port` serving a leaf issued by 0004c's `TestCertificateAuthority` root A (leaf only, under `TrustStoreSnapshot`): install succeeds with `GHCP_EXTRA_CA_CERTS=ca-a.pem` and with `extraCaCertsPath` in `config.json`; without either, and with `ca-b.pem`, it fails with a TLS cause, leaves no final file and no `.tmp-*`, and never succeeds with validation disabled | `nuget` client built outside the shared handler factory |
   | Download routing (HostTests) | `GHCP_USE_ENV_PROXY=1` + `HTTPS_PROXY=http://127.0.0.1:<connect-proxy>` routes the TLS download through the CONNECT stub (proxy log holds the mock authority); `ALL_PROXY=socks5://127.0.0.1:<stub>` does the same through SOCKS5; with `UpstreamProxyMode=Off` the proxy log stays empty; primary 404 and primary 500 each fall back to the v2 path; a redirect to `https` loopback (test predicate) is followed, while a redirect to `http`, a 4th redirect, and a host outside the predicate are refused. Pure predicate: `https://globalcdn.nuget.org/...` accepted; `http://www.nuget.org/...`, `https://nuget.org.attacker.test/...`, `https://evilnuget.org/...` refused. Default path (egress rule): the production feed under `OutboundGuard` is blocked by the guard's marker naming `api.nuget.org`, and no connection leaves loopback | `nuget` client built without the proxy; auto-redirect left on; redirect host check removed |
   | Install races (HostTests, Windows) | two concurrent installers (two provisioner instances, one directory) yield one verified file; a stale `.tmp-*` is cleaned and a locked one kept; a corrupt final file held by another handle is renamed to `.bad-<guid>` or refused, never loaded; only the pinned entry is written (directory listing after install); a synthetic package whose pinned entry declares the pinned length but inflates past it (stopped at length + 1, refused), and one whose declared length differs from the pin (refused before inflating), each leave no file; win-arm64 entry keeps the name `msalruntime_arm64.dll` (pins and extraction table-tested; tier-2, no load); a closed loopback port -> `Unavailable` at once, and a stalled body -> `Unavailable` when the injected fetch deadline (1 s on `FakeTimeProvider`) fires; then 10 min backoff (no request reaches the mock before `FakeTimeProvider` passes 10 min) except via `m365 install`; cancellation mid-body leaves no final file | `Move` with overwrite; whole package extracted; backoff bypassed by the chain's background install; length check after full inflate |
   | `m365 install` CLI (HostTests, through `GhcpCli.InvokeAsync` with an injected `IPlatformEnvironment` and `OutboundGuard.Configure`, the broker built with the loopback feed) | success prints the notice line on stderr before the mock logs the first request (ordering asserted through the seam's `notice` callback: the callback's timestamp/sequence number precedes the mock's first request-log entry), then the JSON state, exit 0; a background install through `M365BrokerChain` logs the notice once before its first request; a second run reports `Installed` with no request; a failure exits 1 with class `Unavailable`; `m365 install --bogus` exits 2; a bad `GHCP_EXTRA_CA_CERTS` exits 1 naming the variable; a bad proxy value with `GHCP_USE_ENV_PROXY=1` exits 1; Linux/macOS (fake environment not needed: real registration) exits 1 with the unsupported cause and 0 mock requests | notice printed after the download; process environment read instead of the injected one |
   | Path walk (CodecTests, Windows) | real temp dirs: a junction anywhere in `<app dir>/native/...` refused; a junction created after the walk (test hook between steps 1 and 3) caught by the final-path compare; a `native` owned by another SID (Administrators; elevated runner) refused, never adopted; a wrong DACL on a user-owned dir repaired; a file-id mismatch after load refused (hook swaps the id). Pure ACE evaluation over SDDL vectors: an ancestor granting `DELETE` or `WRITE_DAC` to another SID on the object refused; `C:\`-shaped (owner TrustedInstaller, INHERIT_ONLY Authenticated Users `0xE0010000`, `CreateDirectories` on the object) passes; the default `%LOCALAPPDATA%` chain passes; a root granting Authenticated Users `Modify` on itself refused; a `GENERIC_ALL` allow ACE is mapped and refused; a deny ACE is ignored; binary-descriptor vectors (owner `LA` = machine RID 500): builtin-administrator profile / `AppData\Local` / elevated `O:BA` chains pass, `O:BA` native owner refused, OWNER RIGHTS follows owner, effective CREATOR OWNER fails closed (inherit-only passes), NULL DACL refused, broad groups `BU`/`WD`/`AU`/`IU` with `0x001301BF` refused, unsupported ACE kinds fail closed, rejection message names check/SID/kind/path, protected directory security sets owner to current user. Volume (seam over `GetDriveType`/`GetVolumeInformationByHandleW`): removable, remote, FAT32 refused; `\\?\UNC\...` and `\\host\share\...` app dirs refused | `INHERIT_ONLY_ACE` not skipped; `GENERIC_*` not mapped; final-path compare removed; `ci1-user-trusted`, `ci1-owner`, `ci1-null-dacl`, `ci1-dangerous-mask`, `ci1-creator-owner`, `ci1-owner-rights`, `ci1-native-owner`, `ci1-create-owner` |
   | Load (CodecTests, Windows) | a decoy `msalruntime.dll` in a temp dir on `PATH` with A not installed is never mapped (loaded-module list) and the resolver throws, never returns 0; a flipped byte in the cached file is refused at load; the cache dir DACL is user + SYSTEM only, protected; the file stays unwritable and undeletable while held; a held native directory cannot be renamed or deleted until the module's handles are released, and can be deleted once they are; a non-`msalruntime` name still resolves through default probing; `RegisterResolver()` called twice does not throw. Loader flags (fake function table): `MsalRuntimeLoader` calls the table's `LoadLibraryExW` exactly once, with the absolute verified path, `hFile = 0` and flags `0x800` (`LOAD_LIBRARY_SEARCH_SYSTEM32` only; `LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR` never set, so the image's own directory is never searched for dependencies), and the production table binds that entry to `kernel32!LoadLibraryExW`; `platform-guard` `R9.native-library-load` passes on the tree and its `self-test` fail fixtures (`NativeLibrary.Load(path)`, `NativeLibrary . TryLoad (path, out h)` and `using static System.Runtime.InteropServices.NativeLibrary;`, each in a `src/Ghcp/Platform/Windows/` file) fail; a `LoadLibraryExW(` call passes. Module references (real DLL): the resolver called twice returns two handles, each from its own `GetModuleHandleExW` call (a recording table that forwards every entry to the production `kernel32` bindings, not the pure fake, records both), and after `FreeLibrary` on one result the module stays loaded (`GetModuleHandleExW` with `GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT` still finds it) and an export call still succeeds. Import decoy (child process, `--ghcp-child load-decoy`, `RestrictDllSearch` **not** called; defense-in-depth against the real DLL): a copy of the pinned DLL is installed in a temp app dir; decoy DLLs named like one of `msalruntime.dll`'s imports that is not a KnownDLL (chosen from the spike C import table, recorded in the evidence) are placed in the child's CWD, in a dir on its `PATH` and next to the verified image in its own directory; after the load none of the decoys is in the child's loaded-module list | resolver returns 0; load-time hash skipped; loader uses `NativeLibrary.Load(path)` (caught by the flags assertion and the guard rule); resolver returns the loader's handle without a new reference; loader passes `LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR` (caught by the flags assertion and the sibling-decoy child case) |
   | ABI (CodecTests, Windows, the real pinned DLL loaded through `MsalRuntimeLoader` from a temp app dir; no WAM, no network, no `SignIn*`/`AcquireToken*`/`DiscoverAccounts*`) | `MsalRuntimeSelfCheck` resolves all 33 exports and fails on a renamed one; `Startup`; a valid `CreateAuthParameters` + `SetRequestedScopes` + `ReleaseAuthParameters`; `SetRequestedScopes(0, "x")` returns a local error handle (status 6) decoded via `GetStatus`/`GetErrorCode`/`GetTag`; two-call `GetContext`; `ReleaseError` non-zero; `Shutdown`; `PATH` unchanged after `Startup`. A `Startup` failure fails the test, never skips it | one export dropped from the self-check list |
   | CL-8 (CodecTests, child processes) | per CL-8 below | `SetDefaultDllDirectories` call removed from the start seam |
   | A failure mapping (CodecTests) | every A cell of slice-map.md "Failure classes": `RESPONSE_STATUS` 0-21 one row each, plus 22 and `int.MaxValue`; `GetAccessToken` empty -> `Backend`; not installed -> `Installable`; pin, signature, path, self-check and `Startup` failures -> `Unavailable` with distinct causes | status 19/20 mapped to `InteractionRequired` |
   | A accounts (CodecTests) | fixtures of A and B accounts for one identity yield equal `HomeAccountId`, `Username`, `Environment`; interactive with a selected account uses `AcquireTokenInteractivelyAsync(account)`; without one an `@` selector becomes `SignInInteractivelyAsync` `accountHint` | home id built from a different getter |
   | A account cache (CodecTests; CL-2 (a)) | through A on the fake native layer: cache hit, abandon (timeout), evict, late completion: `ReleaseAccount` exactly once, after the late completion; a second hit before eviction reuses the handle with no release; an A call failure evicts | eviction releases the handle directly instead of through the cache |
   | Late completion and abandon (CodecTests) | a late completion after the timeout path finished performs every release (result, async handle, account borrow, parameters, cookie) exactly once, the timeout path none; 4th outstanding abandoned call -> `Unavailable` until restart; with abandoned calls outstanding at host stop, `Shutdown` is skipped; when the late callback is the last admission release after `Dispose`, `Shutdown` is skipped (`shutdownDone` set), while a caller-thread or `Dispose`-thread release still calls `Shutdown` once; a deadline fired between the callback's admission release and the publish returns the stored success with no abandonment counted, and the discover batch stays with the caller | `Shutdown` always called; `Shutdown` called inside the callback; `Abandon` ignores the committed outcome |
   | Deadlines (CodecTests) | CL-6(A) | deadline not armed for `DiscoverAccountsAsync` |
   | Release gate (CodecTests) | fake native layer, barriers: callback invoked synchronously inside the start call before the out-handle returns; callback concurrent with the timeout path's `Cancel`; in each case the async handle is released exactly once and no call (`Cancel` included) receives it after release; CL-1 to CL-5, CL-9 | `callbackDropped` CAS removed; `Cancel(0)` allowed |
   | `dependency-guard` content (self-test) | fail fixtures: a test binary embedding the pinned win-x64 DLL by its 4 KiB prefix, one by unsigned-image form only, and a real NativeAOT binary that references NativeInterop (CL-7); pass fixture with the bare string `msalruntime` and the UTF-16 URL/notice literals; unparsable pins fail closed; the guard passes on the tree and on every published binary of every tier-1 RID | unsigned-image hash check removed; UTF-16 literal counted |
   | `dependency-guard` tracked and package rules (self-test; not cut) | temp `git init` repo: tracked `msalruntime.dll` and tracked `microsoft.identity.client.nativeinterop.0.20.7.nupkg` each fail `DEPEND.tracked-native`; tracked `MsalRuntimeNative.cs` and `msalruntime-notes.md` pass; an untracked `msalruntime.dll` in the work tree passes. `Microsoft.Identity.Abstractions` in a project file fails the package rule; the existing `Microsoft.IdentityModel.Tokens` pass fixture still passes; the real tree passes | tracked-file rule removed; `.cs`/`.md` exclusion dropped (real tree fails); package prefix narrowed back to `Microsoft.Identity.Client` |
   | Notice (CodecTests) | `MsalRuntimeNative.cs` starts with the full Microsoft MIT notice and the header source (sdist name and SHA-256); `THIRD_PARTY_NOTICES.md` has the matching entry (one expected text compared with both) | notice text drifted in one place |

2. **Judging artifact.** `gate --json`, the PR CI run id on the final head, `docs/evidence/0019a-m365-broker-msalruntime.md`,
   and the mutation logs in `Q:/repos/ghcp-wt/g0019a-mutation-logs/`.
3. **Failure control.**
   - **Never leave loopback.** No test, mock or smoke step connects to or resolves a non-loopback name. Every download
     test uses the loopback mock feed; the real pinned package reaches tests only as a file in the git-ignored
     `msalruntime-fetch` cache, served by the mock. Only `msalruntime-fetch` (a harness command) reaches nuget.org.
     No test, smoke or CI step calls WAM, a `SignIn*`/`AcquireToken*`/`DiscoverAccounts*` export, or
     `login.microsoftonline.com`. The `guards` CI job makes no network call (Q2).
   - **No CryptoAPI network.** Tests pass `RevocationMode.None`; the verifier then sets `WTD_REVOKE_NONE` and
     `WTD_CACHE_ONLY_URL_RETRIEVAL`, so WinVerifyTrust fetches no CRL, OCSP or AIA. **Revocation at load (P1-3):** the
     load-time verify always uses `WTD_REVOKE_NONE` + `WTD_CACHE_ONLY_URL_RETRIEVAL`, whatever `RevocationMode` is.
     The bytes are pinned by hash and were revocation-checked at install, so a revocation result never occurs at
     load; checking revocation there would make A unavailable on every start once the cached CRL expires
     (`CRYPT_E_REVOCATION_OFFLINE` under cache-only retrieval). Only install honors `RevocationMode.Online`. Root auto-update by crypt32 is
     outside ghcp's control; the evidence records it as a residual risk.
   - **Never write an OS certificate store or keychain.** WinVerifyTrust is read-only; self-made chains stay in memory;
     the TLS mock serves the leaf only; `trust-guard`'s `TRUST.*` rules (banned `X509Store`, `SslStreamCertificateContext`,
     `ServerCertificateChain`, `PersistKeySet`/`MachineKeySet`, `X509VerificationFlags.` in `src`) cover every new file.
     If a row can only pass by trusting a certificate through a store, stop and report.
   - **Telemetry off.** Every recorded command runs with `DOTNET_CLI_TELEMETRY_OPTOUT=1` and
     `TESTINGPLATFORM_TELEMETRY_OPTOUT=1` (the harness sets the `DOTNET_*` trio; the evidence command lines show both).
     The backend calls `SetIsPiiEnabled(0)` and never `RegisterLogCallback`.
   - Elevation: the "owned by another SID" row needs an elevated process. `windows-latest` is elevated; the test fails
     (never skips) when `CI=true` and the process is not elevated, and reports skipped only on a non-elevated
     developer host, with the CI log cited in the evidence.
   - A NativeInterop version other than the spike-verified 0.20.7 needs a new spike C (export list, signatures, live
     token) and new pins; otherwise keep 0.20.7. A live check needs the owner's broker account: external, not required.
   - Never suppress a warning. Never weaken a 0004c rule to make a row pass; if 0004c's wiring test or a `TRUST.*` rule
     blocks the `nuget` client, change the client, not the rule.
4. **Out of scope.** `debug`/`selfcheck` output and release archives (0021). The dashboard install state (0019b API,
   0020 panel). Persisting the backoff across processes. A `--proxy-env` flag for `m365`. win-arm64 A is tier-2: it
   builds, its pins are recorded and table-tested, it is untested on hardware and non-blocking. Known path-policy
   limitation (owner decision 2026-12-18): `Domain Admins` (`S-1-5-21-*-512`) is not in the trusted set; an
   ancestor that grants it dangerous rights is refused with a message naming its SID.
5. **Evidence plan** (`docs/evidence/0019a-m365-broker-msalruntime.md`).
   - **Mutation-log protocol (owner rule, binding).**
     - One mutation per run, never batched. Every mutation in the right-hand column above gets its own id.
     - For each, save the raw red console output to `g0019a-mutation-logs/<id>.txt`: line 1 the exact command (with the
       telemetry opt-outs and a `--treenode-filter`), line 2 the exact `file:line old -> new`. Save the restored green
       re-run of the same command to `<id>.green.txt`.
     - Each proof row cites its log file and the failing tests as fully qualified names
       (`Namespace.Class.Method`) **copied from that mutation's own red log**; each cited name must appear verbatim in
       that file (`grep -F` checks it). Run with `--output detailed` if the default output omits the namespace.
     - A mutation without a red log is "not run", never "red". A mutation that fails to compile is not evidence:
       rewrite it to compile.
     - Mutations that only CI can run (elevated rows on a non-elevated host, other RIDs) use one `mut/0019a-<id>`
       branch per mutation through `gh workflow run ci.yml --ref mut/0019a-<id>`, each deleted afterwards; the run id
       and the downloaded job log stand in for the local log. Expected count: **at most one** such branch (a mutation
       whose only catching test is the elevated "owned by another SID" row, when the implementation host is not
       elevated; zero on an elevated host), so CI cost stays at one extra `ci.yml` run at most; any further
       `mut/` branch needs a sentence in the evidence saying why it could not run locally.
   - From the final PR CI run: the `guards` job log line showing CL-7 `not run (no cache)`, and the windows job log
     lines showing `msalruntime-fetch` success and CL-7 PASS.
   - The activation-check transcripts below; per-RID sizes before/after; JIT/AOT CodecTests counts per RID; smoke
     output per RID; the `TrustStoreSnapshot` counts before/after for the TLS class; the license statement below.
   - Optional owner-run live transcripts (dated; token length and expiry only): `m365 install`, a silent token through
     A alone (`--auth-backends msal`), through the default chain, and interactive sign-in on A. External, not required.
   - Design-doc edits with reasons: aot-and-dependencies.md (constructor-injected timeouts and revocation; revocation
     "cache-only at load" -> "none at load" in "Install" step 4 (`:287-288`); the shared factory's `nuget` client with
     `AllowAutoRedirect = false`; the prefix-hash pin; the extraction length bound; the offline Authenticode test
     split; `BrokerAbandonment`; the resolver returning 0 for other names; `LoadLibraryExW` with
     `LOAD_LIBRARY_SEARCH_SYSTEM32` only instead of `NativeLibrary.Load(path)`, with
     the verified `LOAD_WITH_ALTERED_SEARCH_PATH` fact; the resolver's per-call `GetModuleHandleExW` reference and
     the NativeAOT fixup-race reason; the two seam entry points; the AOT callback shape);
     harness-and-ci.md (`msalruntime-fetch --feed`, run only by the windows job before `self-test`; the guards job
     stays offline and reports CL-7 `not run`; `DEPEND.tracked-native`; the widened `Microsoft.Identity.*` package
     rule; `platform-guard` `R9.native-library-load`; the CodecTests hand-written entry point); slice-map.md and `slice-dependencies.txt` (the two `M365Command` rows, `m365 install` exit codes, the
     `IM365TokenBroker.InstallAsync` `notice` hook); security.md (the notice ordering); parity-matrix.md (the `m365
     install` row Done; new delta `m365-install-transport`); goals/0019 (Q5 exit-code text).
6. **Mergeable alone.** Yes. B stays primary; A only adds a fallback. With A never installed, behavior equals 0019
   except `msal` reporting `Installable` and the chain's background install.

## Offline Authenticode (how the verifier is testable without shipping Microsoft binaries)

License check (2026-12-17): the NativeInterop package, including `msalruntime.dll`, is under the Microsoft Software
License Terms (spike evidence "Spike A"); the Windows `dotnet` runtime binaries ship under the Microsoft .NET Library
license (`C:\Program Files\dotnet\LICENSE.txt`); `System32` files under the Windows license; the pymsalruntime 0.20.8
wheel's DLL is MIT but **unsigned** and not the pinned build. None of them may be committed, and none is needed:

- `AuthenticodeVerifier` is split into (1) the `WinVerifyTrust` call (`WTD_CHOICE_FILE` on the held handle), (2) chain
  extraction through `WTHelperProvDataFromStateData`/`WTHelperGetProvSignerFromChain` into `X509Certificate2`s by
  their encoded bytes, (3) a pure signer policy over that list (exact leaf subject, Code Signing EKU
  `1.3.6.1.5.5.7.3.3`, root SHA-1 thumbprint `8F43288A...BCFE`, length >= 2), and (4) a pure HRESULT-to-outcome map.
- (3) and (4) are tested with in-memory chains from `TestCertificateAuthority` (extended with a Code Signing leaf and a
  subject parameter; nothing is persisted, and no store is opened).
- (1) and (2) are tested positively only on the pinned DLL from the git-ignored `msalruntime-fetch` cache, and
  negatively on a byte-flipped temp copy and on a catalog-signed `System32` file read in place. On the dev host,
  `C:\Program Files\dotnet\...\coreclr.dll` (leaf `CN=.NET, O=Microsoft Corporation`, root 2011, EKUs
  `1.3.6.1.4.1.311.76.8.1` + Code Signing) is a real-signature negative for the leaf-subject rule; it is optional
  because its path differs per runner.
- Self-signing a PE for a positive WinVerifyTrust result would need its root in a trust store, which is banned. The
  positive path therefore depends on the fetch cache: when the cache is absent, these Windows tests fail with "run
  `msalruntime-fetch`", never skip.

## Activation checks (before work starts)

- Run a scratch-branch copy of the spike C harness (not committed; the branch is deleted afterwards) once on
  `windows-latest` through `workflow_dispatch`, because the ABI test does not exist yet. Pass means `Startup` succeeds
  there; the ABI test then runs on every win-x64 CI job and a `Startup` failure fails it
  (aot-and-dependencies.md "Offline ABI test"). If `Startup` fails on the Server SKU, stop and report to the operator:
  the choice of a client-SKU runner is an operator decision that also changes that design paragraph.
- CL-9 spike on the pinned DLL: start error with an invalid handle for `DiscoverAccountsAsync`,
  `SignInInteractivelyAsync` and `AcquireTokenInteractivelyAsync`, 5 s wait for a callback; record in the evidence file.
- `msalruntime-fetch` on the implementation host: `api.nuget.org/v3-flatcontainer` failed TLS here in the spike, so
  record which `--feed` worked and that all pins matched.

## Concurrency and lifetime requirements (backend A)

Binding (reviews r4-r6). Fakes run on the fake native layer; "barrier" means a test-controlled
`Barrier`/`ManualResetEventSlim` inside the fake. CL-2(B), CL-6 (WinRT half and the 90 s pass cap) and CL-10 are in
0019. The generic `BrokerAccountCache` races (CL-2 (b1), (b2), (b3), (c)) are already proven by 0019's
`BrokerAccountCacheTests` on the shared type and must stay green; A adds (a) through its own code.

| # | Requirement | Test |
|---|---|---|
| CL-1 | A start call that returns an error handle drops both initial references (start and callback) in the start path, releases the async handle if non-zero, the parameters, the account borrow and the cookie at once, maps the error immediately, arms no deadline, and is never abandoned; the callback reference is dropped only by whichever of `OnComplete` and the start-failure branch first sets the interlocked `callbackDropped` flag (measured: status 6 with a non-zero handle and no callback) | fake start returns an error with (a) a non-zero handle and (b) a 0 handle, never calling back, and (c) a fake that fires the callback synchronously inside the start call and then returns an error: each object released once, the count never below 0 (the `callbackDropped` CAS is won exactly once), the mapped class returned with no `Timeout` wait, abandoned count 0; in (c) the returned outcome is the start error and the callback's result handle is released once (N5-3) |
| CL-2 | The account cache owns each `MSALRUNTIME_ACCOUNT_HANDLE` through `BrokerAccountCache` (`retain: null`): the entry count starts at 1 (the cache's reference); a borrow is a CAS increment only if > 0 (a failed CAS is a miss and re-resolves); after a successful borrow the borrower re-checks `evicted`; eviction wins the `evicted` CAS, removes by key and identity, then drops the cache's reference once; whoever reaches 0 calls `ReleaseAccount`; the operation gate never releases it | (a) through A: cache hit, then abandon (timeout), then evict, then late completion: `ReleaseAccount` exactly once, after the late completion; a second hit before eviction reuses the handle with no release. (b1)-(c): 0019's `BrokerAccountCacheTests` on the same type |
| CL-3 | Whoever drops the gate to 0 does the releases, including the timeout path when the callback fired during `Cancel` | fake `Cancel` parks on a barrier; the test fires the callback from another thread, waits for its drop, then releases the barrier: releases happen once, by the timeout path |
| CL-4 | Never `Cancel(0)`: the deadline is armed only after the start call returns, and `Cancel` is skipped while the published handle is 0; any error handle `Cancel` returns is released | fake `Cancel` returning an error handle: `ReleaseError` called once; a fake that records `Cancel` arguments never sees 0 |
| CL-5 | Timeout after both other references are gone: the CAS sees 0 and `Cancel` is never called | fake completes and start returns, then the test advances `FakeTimeProvider` past the deadline: `Cancel` count 0, releases once |
| CL-6(A) | Every awaited C API call has its deadline: `DiscoverAccountsAsync`, `SignInSilentlyAsync` and `AcquireTokenSilentlyAsync` 30 s, `SignInInteractivelyAsync` and `AcquireTokenInteractivelyAsync` 120 s; A's calls count toward 0019's 90 s pass cap | for each start call, a fake that never calls back yields `Timeout` at its deadline (not 1 tick before) with `CancelAsyncOperation` called exactly once on the published handle; an `M365BrokerCredential` over a fake B and the real A on the fake native layer, each call taking 29 s, stops with `Timeout` at 90 s |
| CL-7 | The fail fixture for `dependency-guard` is generated in a temp dir by `self-test`, restored only from the `msalruntime-fetch` cache (a local folder feed plus the existing global packages; no network), and never tracked, so the source half and `lockfile-guard` never see it. A missing cache reports the case as `not run (no cache)`: a distinct status in text and `--json`, never PASS, and not a gate failure off Windows. On Windows with `CI=true` a missing cache fails the case with "run `msalruntime-fetch`" | `dependency-guard` source half passes on the repo while `self-test`'s fail fixture fails the binary half; a self-test unit over the status function: no cache + not Windows -> `not run`, no cache + Windows + `CI=true` -> fail, cache present -> run |
| CL-8 | The `SetDefaultDllDirectories` decoy check runs the control and the call each in its own child process, never in the test host (the setting is process-wide and irreversible, and has no getter) | asserted only through the child processes' observed behavior: the exe-dir and CWD decoys have distinct names (`decoy-exe.dll`, `decoy-cwd.dll`), so the control child loads each by its own bare name and the call child (`--ghcp-child cl8-call`, which runs the product's `RestrictDllSearch()`) gets error 126 for each (N5-5, N6-6). Child host: see "Child-process host" above |
| CL-9 | No callback after a start error, for every start call: the "no callback" behavior is measured only for `SignInSilentlyAsync` and `AcquireTokenSilentlyAsync`; before activation it is verified for `DiscoverAccountsAsync`, `SignInInteractivelyAsync` and `AcquireTokenInteractivelyAsync` on the pinned DLL. Any start call not so verified keeps its cookie (and operation) after the start error until a callback or process exit, never freeing it on a timer; such a callback only releases its result handle and then frees the cookie (N5-2, N6-4) | activation spike recorded in the evidence file (start error with an invalid handle per call, 5 s wait for the callback); fake: an unverified start call errors, then calls back after an arbitrary `FakeTimeProvider` advance: the callback resolves the kept cookie, releases only its result handle, and the cookie is freed exactly once, by that callback |

## Size and cut line

This is one PR, a full ~12 h run; the reconciliation and r1 added work (shared-factory client, `m365` composition,
mock feed, offline Authenticode split, tracked-file and widened package rules, `LoadLibraryExW` loader with an import
decoy child, seam hook, extraction bound); r2 added the loader-flags assertion and `R9.native-library-load`, the
per-call module reference, and the CodecTests entry point. The pre-agreed cut (Q8) is recorded in design.md's goal table and this file
in the same PR when taken.

- **Midpoint trigger (measurable):** check once, when 6 h of the run have elapsed or when every proof row above the
  `dependency-guard` rows has a test that compiles, whichever comes first. Take the cut if, at that check, fewer than
  half of the proof-table rows (count rows, the CL table excluded) have all their tests green. Record the elapsed
  time and the green/total row count in the evidence either way.
- **Cut:** the `dependency-guard` content checks (prefix and unsigned-image hash, NativeInterop module name, CL-7
  fixture and its CI wiring) and the `Prefix4KSha256` pin move to a follow-up goal **0019d** (prerequisite 0019a).
  `DEPEND.tracked-native`, the widened package rule, the file-name half and the single-file publish check stay here,
  so "never committed or shipped" stays enforced.
- Nothing else is cut. If the run still nears its budget, stop and report what is left; never thin a proof row.

## Refine before activation

- Re-pin `MsalRuntimePins` (nupkg SHA-256, file SHA-256, prefix hash and unsigned-image hash per RID) only together with
  a new spike C.
