# 0019 - M365 broker chain, credential core and backend B (WinRT WAM)

Status: Ready
Prerequisite: 0003 accepted
Design: [slice-map](../docs/design/slice-map.md) (`IM365TokenBroker`, `M365BrokerCredential`: chain rules, "Failure classes",
"Deadlines", "Accounts"; R9), [aot-and-dependencies](../docs/design/aot-and-dependencies.md) ("M365 broker backends": backend B,
"Guards"), [security](../docs/design/security.md) ("M365 broker"), [harness-and-ci](../docs/design/harness-and-ci.md) (`dependency-guard`); D15-D17
Parity rows: M365 broker credential (in-process; chain and backend B), `ghcp m365 status|accounts|token|login` (ghcp-only),
delta `m365-in-process` (the `--msc-auth-exe` drop).
Reference (ghc-proxy v0.12.6, behavior only): `src/clients/{msc-auth,m365-credential}.ts`, `msc-auth/Program.cs` (MSAL
parameters and `SelectAccount` rules only).
Evidence: [m365-auth-aot-spike](../docs/evidence/m365-auth-aot-spike.md) (spikes B1, B2; "Account identity").
Split from the former 0019 (2026-12-16): backend A is [0019a](0019a-m365-broker-msalruntime.md), the route target is
[0019b](0019b-m365-target.md).

## Why

The M365 credential is the largest Windows-only piece of ghcp, and none of it needs routing, targets or multi-account
(0013). This goal lands the backend-agnostic half (chain, selection, token cache, deadlines, failure classes) and the
primary backend B, behind a small `ghcp m365` CLI. A Windows user can then get a WAM token from the single ghcp
binary with no helper exe, and the chain contract is proven before backend A (0019a) or the target (0019b) build on it.
Nothing is wired into routing, and no wire adapter is added.

## Scope

- **Platform seam** `Platform/IM365TokenBroker.cs` exactly as slice-map.md describes (`Name`, `GetAvailabilityAsync`,
  `ListAccountsAsync`, `AcquireSilentAsync(homeAccountId)`, `SignInAsync(account | loginHint)`, `GetInstallState`,
  `InstallAsync`; value results, never OS exceptions). `PlatformRegistration` registers the unordered named set:
  - Windows: `winrt` = `WinRtM365TokenBroker`; `msal` = `UnsupportedM365TokenBroker` with cause
    "msal backend not built (Goal 0019a)" until 0019a replaces it. No placeholder type is added.
  - Linux/macOS: both names = `UnsupportedM365TokenBroker` ("M365 requires the Windows token broker").
- **Slice `M365BrokerCredential`** (no OS dependency): `M365BrokerChain` (rules 1-7), selection and pin, per-identity
  in-memory token with 5-minute re-acquire skew, single flight, `M365BrokerTimeouts` (30 s call, 120 s sign-in, 90 s
  pass cap, 60 s unhealthy skip; all injectable), abandon accounting, bounded token-masked causes.
  - Options come from one `M365BrokerOptions` record (`AuthBackends`, the `--msc-auth-account` slot, `Account`, `Upn`)
    plus its validator. This goal binds only CLI flags; 0019b binds `config.json` `m365.*` and `start --msc-auth-account`
    to the same record. Validation: names in `{winrt, msal}` exactly (ordinal, lowercase), no duplicates, non-empty.
  - The credential entry point returns `M365BrokerToken`/`M365BrokerAccount`/`M365BrokerFailure`. The
    `IUpstreamBearerSource` adapter (needs the target's endpoint) lands in 0019b.
- **Backend B** in `Platform/Windows/`: hand-written WinRT ABI (`combase.dll` via `LibraryImport`, `delegate*
  unmanaged[Stdcall]`, agile `[UnmanagedCallersOnly]` completion, `WinRtHString`/`WinRtRef`), the calls, properties
  (`authority`, `wam_compat=2.0`), interop interface, parent-window rule, `TokenExpiresOn` and account mapping of
  aot-and-dependencies.md "Backend B". Native calls go through one internal function table that tests replace with a
  fake WinRT layer; the product code above the table is the code under test. `GetAvailabilityAsync` activates the
  `WebAuthenticationCoreManager` factory and queries the interop interface only (no provider, account or token call);
  a null provider at acquire time maps to `Unavailable`.
- **Account-cache gate** (CL-2(B)): implemented once as a backend-neutral type in `Platform/Windows/` (count, `evicted`
  CAS, remove by key and identity, release callback). B uses it for its `WebAccount`/provider; 0019a reuses the same
  type for `MSALRUNTIME_ACCOUNT_HANDLE` (R2 forbids a second copy).
- **Slice `M365Command`** (`ghcp m365 ...`; new slice-dependency row `M365Command -> M365BrokerCredential`). It calls
  only the `M365BrokerCredential` entry point, which alone reads `IM365TokenBroker` (`GetAvailabilityAsync`,
  `GetInstallState`, ...). Each subcommand declares the options it takes, written after the subcommand
  (`ghcp m365 status --auth-backends winrt,msal`): `--auth-backends <comma list>` (default `winrt,msal`; all four),
  `--account <selector>` (fills the `--msc-auth-account` slot; `accounts`, `token`, `login`), `--json` (all four).
  - `status`: configured order; per backend availability, cause and install state. No token call, and no background
    install is started. (Rule 7's serving backend is shown by the long-running process in 0019b and 0021; a one-shot
    CLI has none, so `status` does not report it.)
  - `accounts`: the deduplicated list from the first `Ready` backend (`HomeAccountId`, `Username`, `Environment`).
  - `token`: one silent pass; prints the serving backend, token length and expiry only, never the token.
  - `login`: interactive sign-in through the chain (rule 4), then the same output as `token`.
  - Exit codes: 0 success, including `accounts` with an empty list from a `Ready` backend; 1 for any failure class
    (`accounts` with no `Ready` backend is class `Unavailable`), with the class, its ghc-proxy exit class (2 or 3), the
    per-backend entries and the class hint below; 2 for an invalid option value (`--auth-backends`), as `AuthCommand`
    does for an invalid account name. Parse errors (unknown option or subcommand) are not special-cased: they exit
    with whatever `GhcpCli` returns for every other command (System.CommandLine's default, 1, on the 0003 branch),
    so `m365` and `start --msc-auth-exe x` behave alike. `--show-token` does not exist here.
  - Class hints (ghc-proxy `msc-auth.ts` `describeFailure`, command names updated): class 2 carries "no broker account
    matched; run ghcp m365 accounts or ghcp m365 login once", class 3 "the selected account could not obtain a gateway
    token; pick another account". The same text is part of `M365BrokerFailure`'s cause (bounded to 600 characters, as
    ghc-proxy), so 0019b's target `unavailable` cause carries it too.
- **Guards.**
  - `platform-guard` gains the R9 interop rule (`LibraryImport`, `DllImport`, `NativeLibrary`,
    `UnmanagedCallersOnly`, function-pointer types only under `Platform/`) and the naming rule (outside `Platform/`
    only `M365BrokerChain` handles more than one backend; `WinRtM365TokenBroker`/`MsalRuntimeM365TokenBroker` named only
    in `PlatformRegistration`; test projects exempt), each with a failing `self-test` fixture.
  - `dependency-guard` lands (`.harness/DependencyGuard.fs`, `lockfile-guard` family, in `gate --group guards` and after
    `publish`) with its **source half** and the **file-name** part of the binary half; 0019a adds the content checks.
- `Ghcp.csproj` gains only `AllowUnsafeBlocks`. No package is added.

## Done when

1. **Observable pass condition.**
   - `dotnet fsi build.fsx gate` exits 0 on the implementation host; the PR CI run on the final head is green on all
     three tier-1 jobs (`test`, `test --aot` with JIT count = AOT CodecTests count, `publish`, `dependency-guard
     --binaries`, `smoke`), and tier-2 win-arm64 builds and AOT-publishes (non-blocking).
   - `publish` reports 0 IL2xxx/IL3xxx on every RID with `-warnaserror`; every publish dir holds only `ghcp[.exe]`
     (+ pdb). The linux-x64 and osx-arm64 binaries grow <= 0.2 MB over the CI size on `main` before this PR (the ILC
     fold of the `OperatingSystem.IsWindows()` registration); the win-x64 delta is recorded.
   - Smoke (published binary, every tier-1 RID): `m365 status --auth-backends winrt,winrt` exits 2 naming the
     duplicate; Linux/macOS `m365 status --json` exits 0 with both backends `Unavailable` and the message "M365 requires
     the Windows token broker", and `m365 token` exits 1 with class `Unavailable`; win-x64 `m365 status --json` exits 0
     with order `["winrt","msal"]` and `msal` `Unavailable` (0019a cause). B's availability on `windows-latest` is
     recorded (`Ready` or `Unavailable` with cause; both pass), proving the AOT binary runs the activation path.
   - `start --msc-auth-exe x` fails with the normal unknown-option error (D17).
   - Tests: chain, credential and CLI tests in `tests/Ghcp.HostTests` (fakes at the `IM365TokenBroker` seam only, the
     real `M365BrokerChain`/`M365BrokerCredential`/`M365Command` code); backend B tests in
     `tests/Ghcp.CodecTests/Platform/` (so they also run NativeAOT), driving the real `WinRtM365TokenBroker` over the
     fake WinRT layer. Fake-layer B tests run on every tier-1 job; the WinMetadata comparison runs on
     win-x64 and is reported skipped elsewhere. The `UnsupportedM365TokenBroker` and registration tests
     run (not skipped) on Linux and macOS. `FakeTimeProvider`,
     `[Timeout(10_000)]`, barriers for every concurrency case; no sleeps.
   - Each proof test below exists, passes, and fails under its named mutation. Inputs are minimums: every branch the
     implementation adds gets a row. Every fixture file is read by a named test that fails when the fixture changes;
     no test only asserts that a fixture parses.

   | Area | Proof tests (inputs) | Mutation each must catch |
   |---|---|---|
   | Order, one pass | no `--auth-backends`: order `["winrt","msal"]`, a healthy chain calls B only (A count 0, A never installed); `["msal","winrt"]` with A `Unavailable` (not installed, offline, hash, signature, load, self-check causes) -> B serves; `["winrt"]` never touches A; each backend called at most once per pass | chain iterates registration order; retry inside a pass |
   | Fall-through | B `Unavailable` (activation failure) or `Backend` -> a `Ready` A serves the same request; `InteractionRequired`/`NoUniqueAccount`/`Cancelled` from the first backend stop the pass | stop-set check removed |
   | Installable | A `Installable`: the request returns B's failure, 16 concurrent requests start exactly one background `InstallAsync`, the next request is served by A | install inline on the request path; install single flight removed |
   | Sign-in | falls through only past a backend that was `Unavailable`/`Installable` before the call; a `Cancelled`, `Backend` or `Timeout` result of an interactive call is final | interactive result falls through |
   | Health window | `Backend`/`Timeout` skips that backend at +59 s, and at +60 s the pass starts at the first configured backend again | stickiness (start at last server); skip window removed |
   | Aggregate (rule 6) | one entry per backend tried or skipped; all `Unavailable`/`Installable` -> `Unavailable` (`["msal"]` on first run); stop class wins; `Timeout` last -> `Timeout`; else `Backend` | class taken from the last entry only |
   | Options | `--auth-backends` values `""`, `"winrt,winrt"`, `"wam"`, `"WinRT"`, `" winrt"`, `"winrt,"` each exit 2 on every OS (validator also table-tested on `M365BrokerOptions`); valid `"winrt,msal"` on Linux/macOS is accepted and both backends report `Unavailable` with "M365 requires the Windows token broker" | duplicates de-duplicated; case-folded names; whitespace trimmed |
   | Selection | precedence `--msc-auth-account` > `Account` > `Upn` > unique account in the authority tenant > the only account (one row per level, each with a lower level also set); `Username` ordinal-ignore-case or exact `HomeAccountId`; `Upn` matches `Username` only; two matches, zero accounts, two accounts none in tenant -> `NoUniqueAccount` | two precedence levels swapped; tenant rule removed |
   | Pin | diverging lists (B: one identity; A: it plus another): B's selection is pinned and A serves that `HomeAccountId` after a B failure; A lacking it -> `NoUniqueAccount`; the pin re-resolves after a successful sign-in and after a selector change through the credential's `UpdateOptions(M365BrokerOptions)` entry point (the seam 0019b's config reload calls; in 0019 only tests call it), and not otherwise | fallback backend selects independently; pin kept after `UpdateOptions` |
   | Token cache | expiry - 5 min - 1 s re-acquires, - 5 min + 1 s serves the cache; 32 concurrent callers -> 1 acquisition per identity; a successful sign-in clears the cache | skew removed; single flight removed; cache kept after sign-in |
   | Interactive args | selected account -> B's `RequestTokenWithWebAccountForWindowAsync` with prompt select-account; no account and selector `a@b` -> `LoginHint`; selector without `@` and no match -> no hint | hint sent for a non-`@` selector |
   | Deadlines | a never-completing fake: `Timeout` at 30 s (not at 29.999 s), sign-in at 120 s, its cancel hook called once; the single flight is released and a second request starts a new acquisition; CL-6 | provider-call deadline not armed; pass cap removed |
   | Abandon (B) | 3 outstanding abandoned calls: still `Ready`; the 4th: `Unavailable` until restart; a late completion after the timeout path finished does every release (result, `Close`, `Release`) exactly once, the timeout path none | abandon counter not incremented; release on the timeout path |
   | Release gate (B) | on the fake WinRT layer, with barriers: `Invoke` runs synchronously inside `put_Completed`; `Invoke` runs concurrently with `Cancel`, which runs between the timeout path's `AddRef` and `Release`; in each case the async operation is released exactly once and no call (`Cancel` included) receives it after release; CL-2(B), CL-10 | timeout path calls `Cancel` without the gate; borrow without the CAS |
   | B failure mapping | every B cell of slice-map.md "Failure classes": `WebTokenRequestStatus` 0-5 and an unknown 6, async `Canceled` and `Error` (`IAsyncInfo.ErrorCode`), `Success` with empty `Token` -> `Backend`, activation `REGDB_E_CLASSNOTREG`/`E_NOINTERFACE`, null provider -> `Unavailable` | empty-token success returned as a token |
   | B accounts | 3 `WebAccount`s, 2 identities (duplicate `HomeOID.HomeTenantId`, different `Id`) -> 2 accounts, the first `WebAccount` kept for the silent call, and the tenant rule then serves a token (no `NoUniqueAccount`); an entry missing `HomeOID` or `HomeTenantId` is skipped and counted; `Environment` = host of `Authority`; `TokenExpiresOn` table (0, a 2026 value, `long.MaxValue`, negative) | duplicate collapse removed; 1601 epoch replaced by 1970 |
   | B ABI | WinRT IIDs, vtable ordinals and pinterface IIDs (incl. the interactive riid `0a815852-...`) derived from `%WINDIR%\System32\WinMetadata\*.winmd` with `System.Reflection.Metadata` equal the constants; `IWebAuthenticationCoreManagerInterop` IID and slots are derived separately from SDK 10.0.26100 or a pinned excerpt, and both signatures are exercised through a fake vtable | one ordinal off by one; one IID byte flipped |
   | B ownership | HSTRING create/delete counter (test hook) balanced after silent, failed and cancelled calls; the completion handler's refcount returns to 0 | `WindowsDeleteString` skipped on the error path |
   | Platform | Linux/macOS registration yields `UnsupportedM365TokenBroker` for both names with the exact message; Windows yields `winrt` = B; `platform-guard` fails its fixtures (`LibraryImport` outside `Platform/`; `WinRtM365TokenBroker` named in a slice) and passes the tree | Windows type registered on Unix; interop rule removed |
   | `dependency-guard` | source fixtures fail on `Microsoft.Identity.Client` in a csproj, `Microsoft.Identity.Client.Broker` in `Directory.Packages.props`, `Microsoft.Identity.Client.NativeInterop` in a `packages.lock.json` and in a `.targets`; `Microsoft.IdentityModel.Tokens` passes; publish-dir fixtures fail on `msalruntime.dll`, `MSALRUNTIME_ARM64.DLL`, `Microsoft.Identity.Client.dll`; the tree and all published dirs pass | prefix match narrowed to exact ids; case-sensitive file match |
   | Class hints | a `NoUniqueAccount` (class 2) and a `Backend` (class 3) pass each print and carry their ghc-proxy hint text in `M365BrokerFailure.Cause` and in `--json`; a 700-character backend cause is bounded to 600 | hint dropped or swapped between classes; bound removed |
   | CLI and secrets | `token`/`login` exit 0/1/2 as specified, `accounts` with no `Ready` backend exits 1 (`Unavailable`), an unknown option exits with the same code as `start --unknown-x`, `--json` carries class, exit class and entries; a full scenario (accounts, token, re-acquire, timeout, sign-in) with every log level captured: no fake token or username in logs, and no token in console output | token printed; username logged |

2. **Judging artifact.** `gate --json`, the PR CI run id on the final head, `docs/evidence/0019-m365-broker-chain-winrt.md`.
3. **Failure control.** No test, smoke or CI step calls `FindAccountProviderAsync`, `FindAllAccountsAsync`, any token
   request, or `login.microsoftonline.com`; factory activation is the only WinRT call outside the fake layer. A live
   WAM check needs the owner's account and an interactive Windows 11 session: external, optional, never required.
   Mutations of Windows-only code are proven on a temporary `mut/0019` branch run through `workflow_dispatch`
   (`gh workflow run ci.yml --ref mut/0019`; a push alone does not trigger `ci.yml`), expected red on the named tests;
   delete the branch afterwards. If AOT publish emits any IL2xxx/IL3xxx for the WinRT interop, or the winmd-derived
   constants disagree with spike B2, stop and report; never suppress or skip.
4. **Out of scope.** Backend A, `ghcp m365 install`, `msalruntime-fetch`, `dependency-guard`'s content checks,
   `THIRD_PARTY_NOTICES.md` (0019a). Target registration, `config.json` `m365.*`, `start --upstream m365` and
   `--msc-auth-account`, `IUpstreamBearerSource`, gates, `/dashboard/api/m365*` (0019b). `debug` output (0021). The
   dashboard panel (0020). Non-Windows M365 credentials. win-arm64 B is tier-2: it builds and publishes, untested on
   hardware, non-blocking.
5. **Evidence plan.** The proof table with the observed red test per mutation (local, or the `mut/0019` dispatch run id); JIT/AOT
   CodecTests counts per RID; per-RID sizes before/after; smoke output per RID including B's recorded availability on
   `windows-latest`; a fake-broker CLI transcript. Optional owner-run live transcripts (dated; backend, token length
   and expiry only): `m365 token --auth-backends winrt` (also re-checks `wam_compat=2.0`) and `m365 login` on B.
   Design-doc edits (slice-map for `M365Command` and `M365BrokerOptions`, slice-dependencies, parity-matrix,
   security.md for `m365 login`) with reasons.
6. **Mergeable alone.** Yes. Nothing routes to M365; the existing GitHub path is unchanged.

## Concurrency and lifetime requirements (backend B and chain)

Rows are numbered as in the former 0019; A-only rows are in 0019a. Fakes run on the fake WinRT layer, and "barrier"
means a test-controlled `Barrier`/`ManualResetEventSlim` inside the fake.

| # | Requirement | Test |
|---|---|---|
| CL-2(B) | B's cached `WebAccount`/provider uses the shared account-cache gate type (aot-and-dependencies.md "Account cache"; 0019a reuses it for A): the cache owns one `AddRef` and a count reference starting at 1; a borrow is a CAS increment only if > 0 (else a miss), then `AddRef`s its own reference; after a successful CAS the borrower re-checks `evicted`; eviction wins a CAS `evicted` flag, removes by key **and** identity, then drops the cache reference; whoever reaches 0 `Release`s | (b1) a seam parks the borrower between lookup and CAS while eviction completes: CAS fails, re-resolve, final `Release` once; (b2) parked after a successful CAS while another thread evicts: the re-check makes it a miss, final `Release` once, only when its borrow returns; (b3) a stale evictor of E1 after E2 is inserted under the same key leaves E2 with its cache reference; (c) two concurrent evictions drop the cache reference once |
| CL-6 | Every awaited WinRT call has its deadline, `FindAccountProviderAsync` included; one per-pass cap (90 s default) bounds the pass below ghc-proxy's 120 s idle timeout. The C API half is CL-6(A) in 0019a | a provider lookup that never completes yields `Timeout` at 30 s; a chain whose 5 calls each take 29 s stops with `Timeout` at 90 s |
| CL-10 | B start failing synchronously (`GetTokenSilentlyAsync`, `RequestToken*ForWindowAsync` or `put_Completed` returns a failing HRESULT) releases the per-operation `WebAccount`/provider `AddRef`s and the request in the start path, since `Invoke` never runs; the HRESULT maps at once, not abandoned | fake layer failing each of those calls: every per-operation reference and the count borrow returned exactly once, cache-owned reference intact, mapped class returned with no `Timeout` wait |

## Refine before activation

- Account identity data (spike, 2026-12-16): B's `HomeOID.HomeTenantId` equals A's `GetHomeAccountId` for the same
  identity, and WAM returns duplicate `WebAccount`s per identity. Nothing else is open.

## Split fallback (size valve)

This is a full ~12 h run. If the run is over budget at its midpoint, stop and split rather than thin the proof table:
- **0019 keeps** the seam, `M365BrokerChain`/`M365BrokerCredential` with every chain, selection, pin, token-cache,
  deadline and class-hint row (on fakes), the shared account-cache gate with CL-2(B), `UnsupportedM365TokenBroker`,
  the `platform-guard` interop rule and the `dependency-guard` source half, plus `m365 status` only.
- **A follow-up goal 0019c (prerequisite 0019) takes** `WinRtM365TokenBroker` with its fake WinRT layer (B mapping,
  accounts, ABI, ownership, release gate, CL-10, the win-x64 smoke line) and `m365 accounts|token|login`, the
  backend-naming rule and the `dependency-guard` file-name half. Until 0019c, `winrt` is also an
  `UnsupportedM365TokenBroker` with a "not built" cause.
0019a's prerequisite then becomes 0019c and 0004 (it extends B's smoke line and the `dependency-guard` binary half).
Record the split in design.md's goal table (new 0019c row, 0019a's prerequisite) and this file in the same PR.
