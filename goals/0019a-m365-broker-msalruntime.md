# 0019a - M365 backend A (msalruntime C API, on-demand verified download)

Status: Ready
Prerequisite: 0019, 0004 and 0004c accepted (0004 owns `UpstreamProxyMode`; 0004c owns `extraCaCertsPath`)
Design: [aot-and-dependencies](../docs/design/aot-and-dependencies.md) ("M365 broker backends": backend A, "Guards"),
[slice-map](../docs/design/slice-map.md) (`IM365TokenBroker`, "Failure classes", "Accounts"), [security](../docs/design/security.md)
("M365 broker", "Native code supply", "ABI risk"), [harness-and-ci](../docs/design/harness-and-ci.md) (`dependency-guard`,
`msalruntime-fetch`); D16, D17
Parity rows: M365 broker credential (backend A), `ghcp m365 install [--json]`, delta `m365-in-process`.
Reference: ghc-proxy `msc-auth/Program.cs` (MSAL parameters only); Microsoft's MIT `MSALRuntime*.h` headers in
`pymsalruntime-0.15.0a1.tar.gz` `build_resources/` (the only ABI source; evidence "Provenance").
Evidence: [m365-auth-aot-spike](../docs/evidence/m365-auth-aot-spike.md) (spikes A2, C; "Start-call failure", "Fold test").
Split from the former 0019 (2026-12-16) together with [0019](0019-m365-broker-chain-winrt.md) and [0019b](0019b-m365-target.md).

## Why

Backend B can break with a Windows update (`wam_compat=2.0` is undocumented). Backend A is the fallback that keeps M365
working, without shipping any non-MIT code: ghcp fetches Microsoft's DLL from nuget.org on demand, verifies it, and
calls its C API directly. 0019 already runs the chain against a placeholder `msal`; this goal replaces it.

## Scope

- `MsalRuntimeM365TokenBroker` in `Platform/Windows/`, registered as `msal` in place of 0019's placeholder:
  `MsalRuntimeNative` (33 `LibraryImport` entries from the headers, MIT notice header comment), `MsalRuntimeOperation`
  release gate, account cache gate, `MsalRuntimeCompletion`, `MsalRuntimeSelfCheck`, `MsalRuntimeProvisioner`
  (fetch, extract one entry, `MsalRuntimePins`, `AuthenticodeVerifier`), `MsalRuntimeLoader` (path walk, owner/DACL,
  final-path compare, held handles, absolute load, file-id tripwire, throwing resolver) and
  `SetDefaultDllDirectories` at process start, all per aot-and-dependencies.md "Backend A".
- Downloads use a named `IHttpClientFactory` client `nuget` (64 MB cap, 120 s timeout, redirect policy) that applies
  0004's `UpstreamProxyMode` and 0004c's `extraCaCertsPath` like every other upstream client
  (aot-and-dependencies.md ".NET practices").
- The account cache reuses 0019's shared account-cache gate type for `MSALRUNTIME_ACCOUNT_HANDLE`.
- `ghcp m365 install [--json] [--auth-backends <list>]` in `M365Command`, through the `M365BrokerCredential` entry
  point, which reads `IM365TokenBroker.InstallAsync`/`GetInstallState` only. It and
  the chain's background install print and log the one-line license notice (security.md) before the first download.
- `msalruntime-fetch` harness command; `dependency-guard`'s **content** checks (embedded `msalruntime` prefix or
  unsigned-image hash; compiled-in NativeInterop module name) with their fixtures (CL-7).
- `THIRD_PARTY_NOTICES.md` at the repo root.

## Done when

1. **Observable pass condition.**
   - `dotnet fsi build.fsx gate` exits 0; the PR CI run on the final head is green on all three tier-1 jobs, with the
     windows job running `msalruntime-fetch` before `gate --group tests` and before `dependency-guard --binaries`.
     Linux/macOS still build, AOT-publish, pass `dependency-guard`, and report `msal` `Unavailable` with "M365 requires
     the Windows token broker".
   - `publish` stays 0 IL2xxx/IL3xxx on every RID with `-warnaserror`; every publish dir holds only `ghcp[.exe]` (+ pdb);
     `publish` fails if any `msalruntime*` file is present or embedded. The linux-x64 and osx-arm64 sizes stay within the
     0.2 MB budget over the pre-0019 baseline.
   - The 0019 suites pass unchanged with the placeholder replaced (the chain tests stay on fakes).
   - Smoke update: on win-x64, `m365 status --json` now reports `msal` `Installable` (not installed, no backoff) and
     leaves `<app dir>/native` absent afterwards (status starts no background install); Linux/macOS output is
     unchanged.
   - Each proof test below exists, passes, and fails under its named mutation (same rules as 0019: real product code
     over a fake native layer or the real pinned DLL; inputs are minimums; no filler fixtures). Windows tests are in
     `tests/Ghcp.CodecTests/Platform/` (JIT and NativeAOT) and report skipped elsewhere.

   | Area | Proof tests (inputs) | Mutation each must catch |
   |---|---|---|
   | Verify | mock serving a synthetic package with test pins, plus the real pinned package from `msalruntime-fetch`: nupkg SHA-256, file SHA-256, Authenticode + signer policy pass; tampered, truncated, oversized and wrong-hash downloads are refused and leave no final file; a nupkg pin mismatch (re-signed package) -> `Unavailable` with that cause; revocation-offline at install accepted with a warning (`RevocationMode` injected) | nupkg pin check skipped; signer policy skipped |
   | Download trust | the `nuget` client trusts a loopback TLS mock signed by a throwaway CA only with `extraCaCertsPath` set (0004c's option), and never with validation disabled | `nuget` client built without the trust-store option |
   | Install races | two concurrent installers yield one verified file; a stale `.tmp-*` is cleaned and a locked one kept; a corrupt final file held by another handle is renamed aside or refused, never loaded; only the pinned entry is written; win-arm64 entry keeps the name `msalruntime_arm64.dll`; offline -> `Unavailable` within an injected 1 s timeout, then 10 min backoff except via `m365 install`; `UpstreamProxyMode=Environment` routes the download through the mock `--connect-proxy` | `Move` with overwrite; whole package extracted; `nuget` client built without the proxy handler |
   | Path walk | a junction anywhere in `<app dir>/native/...` refused; a junction created after the walk (hook between steps 1 and 3) caught by the final-path compare; an ancestor granting `DELETE`/`WRITE_DAC` to another SID on the object refused; a `C:\`-shaped ancestor (owner TrustedInstaller, INHERIT_ONLY Authenticated Users `0xE0010000`, `CreateDirectories` on the object) and the default `%LOCALAPPDATA%` chain pass; a root granting Authenticated Users `Modify` on itself refused; a `native` owned by another SID refused, a wrong DACL on a user-owned dir repaired; a non-fixed or non-NTFS/ReFS app dir refused; a file-id mismatch after load refused | `INHERIT_ONLY_ACE` not skipped; final-path compare removed |
   | Load | a decoy `msalruntime.dll` on `PATH` with A not installed is never mapped (loaded-module check) and the resolver throws, never returns 0; a flipped byte in the cached file is refused at load; the cache dir DACL is user + SYSTEM only; the file stays unwritable while held | resolver returns 0; load-time hash skipped |
   | ABI (real pinned DLL; no WAM, no network, no `SignIn*`/`AcquireToken*`/`DiscoverAccounts*`) | `MsalRuntimeSelfCheck` resolves all 33 exports and fails on a renamed one; `Startup`, a valid `CreateAuthParameters` + `SetRequestedScopes` + `ReleaseAuthParameters`, `SetRequestedScopes(0, "x")` returning a local error handle (status 6) decoded via `GetStatus`/`GetErrorCode`/`GetTag`, two-call `GetContext`, `ReleaseError` non-zero, `Shutdown`; `PATH` unchanged after `Startup`; CL-8 | one export dropped from the self-check list |
   | A failure mapping | every A cell of slice-map.md "Failure classes": `RESPONSE_STATUS` 0-21 one row each plus 22 and `int.MaxValue`; `GetAccessToken` empty -> `Backend`; not installed, pin, signature, path, self-check and `Startup` failures -> `Unavailable` | status 19/20 mapped to `InteractionRequired` |
   | A accounts | fixtures of A and B accounts for one identity yield equal `HomeAccountId`, `Username`, `Environment`; interactive with a selected account uses `AcquireTokenInteractivelyAsync(account)`, without one an `@` selector becomes `SignInInteractivelyAsync` `accountHint` | home id built from a different getter |
   | Late completion and abandon (A) | a late completion after the timeout path finished performs every release (result, async handle, account borrow, parameters, cookie) exactly once on the fake native layer, the timeout path none; 4th outstanding abandoned call -> `Unavailable` until restart; with abandoned calls outstanding at host stop, `Shutdown` is skipped | `Shutdown` always called |
   | Deadlines (A) | CL-6(A) on the fake native layer | deadline not armed for `DiscoverAccountsAsync` |
   | Release gate (A) | fake native layer, barriers: the callback invoked synchronously inside the start call before the out-handle returns; the callback concurrent with the timeout path's `Cancel`; in each case the async handle is released exactly once and no call (`Cancel` included) receives it after release; CL-1 to CL-5, CL-9 | `callbackDropped` CAS removed; `Cancel(0)` allowed |
   | `dependency-guard` content | fail fixtures: a test binary embedding the pinned DLL (signed form) by 4 KiB prefix, one by unsigned-image hash only, and a real NativeAOT binary that references NativeInterop (CL-7); pass fixture with the bare string `msalruntime` and the UTF-16 URL/notice literals; the guard passes on the tree and on every published binary | unsigned-image hash check removed; UTF-16 literal counted |
   | Notice | `MsalRuntimeNative.cs` starts with the full Microsoft MIT notice and the header source (sdist name and SHA-256); `THIRD_PARTY_NOTICES.md` has the matching entry (a test compares both against one expected text) | notice text drifted in one place |

2. **Judging artifact.** `gate --json`, the PR CI run id on the final head, `docs/evidence/0019a-m365-broker-msalruntime.md`.
3. **Failure control.** No test, smoke or CI step calls WAM, a `SignIn*`/`AcquireToken*`/`DiscoverAccounts*` export, or
   `login.microsoftonline.com`; only `msalruntime-fetch` reaches nuget.org. A NativeInterop version other than the
   spike-verified 0.20.7 needs a new spike C (export list, signatures, live token) and new pins; otherwise keep 0.20.7.
   A live check needs the owner's broker account: external, not required. Never suppress a warning.
4. **Out of scope.** `debug`/`selfcheck` output
   and release archives (0021). The dashboard install state (0019b API, 0020 panel). win-arm64 A is tier-2: it builds,
   its pins are recorded, it is untested on hardware and non-blocking.
5. **Evidence plan.** The proof table with the red test per mutation (a `mut/0019a` branch run through
   `workflow_dispatch`: `gh workflow run ci.yml --ref mut/0019a`, then deleted; record the run id); the activation check
   transcripts below; per-RID sizes; optional owner-run live transcripts (dated; token length and expiry only):
   `m365 install`, a silent token through A alone (`--auth-backends msal`), through the default chain, and interactive
   sign-in on A. All external and not required.
6. **Mergeable alone.** Yes. B stays primary; A only adds a fallback.

## Activation checks (before work starts)

- Run the offline ABI test once on `windows-latest` (through `workflow_dispatch` on a scratch branch). Pass means
  `Startup` succeeds there; the ABI test then runs on every win-x64 CI job and a `Startup` failure fails it, never
  skips it (aot-and-dependencies.md "Offline ABI test"). If `Startup` fails on the Server SKU, stop and report to the
  operator before work starts: the choice of a client-SKU runner is an operator decision that also changes that
  design paragraph.
- CL-9 spike on the pinned DLL: start error with an invalid handle for `DiscoverAccountsAsync`,
  `SignInInteractivelyAsync` and `AcquireTokenInteractivelyAsync`, 5 s wait for a callback; record in the evidence file.

## Concurrency and lifetime requirements (backend A)

Binding (reviews r4-r6). Fakes run on the fake native layer; "barrier" means a test-controlled
`Barrier`/`ManualResetEventSlim` inside the fake. CL-2(B), CL-6 (WinRT half and the 90 s pass cap) and CL-10 are in
0019.

| # | Requirement | Test |
|---|---|---|
| CL-1 | A start call that returns an error handle drops both initial references (start and callback) in the start path, releases the async handle if non-zero, the parameters, the account borrow and the cookie at once, maps the error immediately, arms no deadline, and is never abandoned; the callback reference is dropped only by whichever of `OnComplete` and the start-failure branch first sets the interlocked `callbackDropped` flag (measured: status 6 with a non-zero handle and no callback) | fake start returns an error with (a) a non-zero handle and (b) a 0 handle, never calling back, and (c) a fake that fires the callback synchronously inside the start call and then returns an error: each object released once, the count never below 0 (the `callbackDropped` CAS is won exactly once), the mapped class returned with no `Timeout` wait, abandoned count 0; in (c) the returned outcome is the start error and the callback's result handle is released once (N5-3) |
| CL-2 | The account cache owns each `MSALRUNTIME_ACCOUNT_HANDLE` through a gate: the entry count starts at 1 (the cache's reference); a borrow is a CAS increment only if > 0 (a failed CAS is a cache miss and re-resolves); eviction removes the entry and drops the cache's reference once (CAS-guarded `evicted` flag); whoever reaches 0 calls `ReleaseAccount`; the operation gate never releases it | (a) cache hit, then abandon (timeout), then evict, then late completion: `ReleaseAccount` called exactly once, after the late completion; a second hit before eviction reuses the handle with no release; (b1) a test seam in the cache parks the borrower between lookup and the borrow CAS while another thread runs eviction to completion, then opens: the CAS fails, the borrower re-resolves, `ReleaseAccount` ran exactly once; (b2) the seam parks the borrower after a successful CAS while another thread evicts: the `evicted` re-check makes it a miss, and `ReleaseAccount` runs exactly once, only when its borrow is returned (N6-5, N6-6); (b3) a stale evictor of E1 after E2 is inserted under the same key leaves E2 in the map with its cache reference (N6-1); (c) eviction run twice concurrently drops the cache's reference once |
| CL-3 | Whoever drops the gate to 0 does the releases, including the timeout path when the callback fired during `Cancel` | fake `Cancel` parks on a barrier; the test fires the callback from another thread, waits for its drop, then releases the barrier: releases happen once, by the timeout path |
| CL-4 | Never `Cancel(0)`: the deadline is armed only after the start call returns, and `Cancel` is skipped while the published handle is 0; any error handle `Cancel` returns is released | fake `Cancel` returning an error handle: `ReleaseError` called once; a fake that records `Cancel` arguments never sees 0 |
| CL-5 | Timeout after both other references are gone: the CAS sees 0 and `Cancel` is never called | fake completes and start returns, then the test advances `FakeTimeProvider` past the deadline: `Cancel` count 0, releases once |
| CL-6(A) | Every awaited C API call has its deadline: `DiscoverAccountsAsync`, `SignInSilentlyAsync` and `AcquireTokenSilentlyAsync` 30 s, `SignInInteractivelyAsync` and `AcquireTokenInteractivelyAsync` 120 s; A's calls count toward 0019's 90 s pass cap | for each start call, a fake that never calls back yields `Timeout` at its deadline (not 1 ms before) with `CancelAsyncOperation` called exactly once on the published handle; a chain whose B and A calls each take 29 s stops with `Timeout` at 90 s |
| CL-7 | The fail fixture for `dependency-guard` is generated in a temp dir by `self-test`, restored from the `msalruntime-fetch` cache, and never tracked, so the source half and `lockfile-guard` never see it | `dependency-guard` source half passes on the repo while `self-test`'s fail fixture fails the binary half |
| CL-8 | The `SetDefaultDllDirectories` decoy check runs the control and the call each in its own child process, never in the test host (the setting is process-wide and irreversible, and has no getter) | asserted only through the child processes' observed behavior: the exe-dir and CWD decoys have distinct names (`decoy-exe.dll`, `decoy-cwd.dll`), so the control child loads each by its own bare name and the call child gets error 126 for each (N5-5, N6-6) |
| CL-9 | No callback after a start error, for every start call: the "no callback" behavior is measured only for `SignInSilentlyAsync` and `AcquireTokenSilentlyAsync`; before activation it is verified for `DiscoverAccountsAsync`, `SignInInteractivelyAsync` and `AcquireTokenInteractivelyAsync` on the pinned DLL. Any start call not so verified keeps its cookie (and operation) after the start error until a callback or process exit, never freeing it on a timer; such a callback only releases its result handle and then frees the cookie (N5-2, N6-4) | activation spike recorded in the evidence file (start error with an invalid handle per call, 5 s wait for the callback); fake: an unverified start call errors, then calls back after an arbitrary `FakeTimeProvider` advance: the callback resolves the kept cookie, releases only its result handle, and the cookie is freed exactly once, by that callback |

## Refine before activation

- Re-pin `MsalRuntimePins` (nupkg SHA-256, file SHA-256 per RID) only together with a new spike C.
- Run size: this is a full ~12 h run. If the activation checks add work, move the `dependency-guard` content checks and
  CL-7 to a follow-up goal rather than thinning the proof table.
