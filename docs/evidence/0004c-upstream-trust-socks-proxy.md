# 0004c upstream trust anchors and SOCKS5 environment proxy: evidence

Host: Windows 11 `win-x64`, .NET SDK 11.0.101, runtime 11.0.1, Node v26.15.0 (undici 7.30.1 from
the reference `ghc-proxy` `node_modules`). Repository head `c763170e24ec88e5d9b9b2fbc79418762216dbef`
with `feat/0004-config-catalog-operator-routes` (`6ae5b2c`, which contains main `d0b7298` and Goal
0019) merged and the merge staged, plus the uncommitted Goal 0004c fix-round changes; per the
fix-stage instruction nothing was committed or pushed. `git diff
feat/0004-config-catalog-operator-routes` lists only Goal 0004c paths. The implementation is locally
green; tier-1 CI on the final pushed head is still external to this worktree.

## Implemented behavior

- **Trust bundle loader.** `UpstreamTrustAnchors.LoadAsync` reads one PEM bundle once per process,
  caps it at 1 MiB, requires an absolute readable regular file (on Unix the type is checked before
  the nonblocking open and again with `fstat` on the descriptor), accepts only `CERTIFICATE` blocks,
  rejects a malformed/truncated/invalid block, and never echoes file content. Errors are
  `<GHCP_EXTRA_CA_CERTS|config.json extraCaCertsPath> <reason>: <path>`; `NODE_EXTRA_CA_CERTS` is not
  read. Precedence is env > `config.json` > none; an empty env value is unset; a non-string or `""`
  file value warns and falls back to none; a selected bad bundle exits 1.
- **Trust decision.** `UpstreamTrustAnchors.Apply` installs the callback only through that file;
  `CopilotHttpClientSetup` is the single handler factory and sole `AddHttpClient`/`new
  SocketsHttpHandler` construction site. `Validate` accepts `SslPolicyErrors.None`, and otherwise
  only `RemoteCertificateChainErrors` with anchors: it clones the platform chain policy, changes
  only `TrustMode = CustomRootTrust` and `CustomTrustStore` to the anchors, preserves
  serverAuth/EKU/revocation/extra-store settings, rejects all other policy errors, and disposes the
  rebuilt chain and every chain certificate on both outcomes. `SslOptions.CertificateChainPolicy`
  stays null. The pinned bundle shapes are identical to the decision rows below.
- **Wiring and coverage.** `start` bootstrap, `GhcpApplication`, and `auth` all obtain `github` and
  `copilot` through `CopilotHttpClientSetup`; the wiring test scans every `CreateClient(` site in
  `src` and requires `CopilotHttpClientSetup` const names (>= 2 distinct). Anchors apply to direct,
  HTTP `CONNECT`, and SOCKS5 tunnels.
- **Mechanical trust guard.** `trust-guard` (`.harness/TrustGuard.fs`) is registered in
  `GuardRegistry`, `Gate` and self-test. Rules: `TRUST.banned-store-access` (including
  `CertificateChainPolicy =`, `?=` and `??=`, excluding the read-only snapshot),
  `TRUST.banned-certificate-context` (`SslStreamCertificateContext` everywhere),
  `TRUST.banned-verification-flags` (`src` only), `TRUST.snapshot-allowlist` (in
  `TrustStoreSnapshot.cs`, every code line whose comments and string/char literal text are blanked
  and whose interpolation holes are lexed as code that contains `X509Store`, `OpenFlags` or the
  identifier `store` must, after trimming, be exactly
  `using var store = new X509Store(name, location);`, `store.Open(OpenFlags.ReadOnly);` or
  `foreach (X509Certificate2 certificate in store.Certificates)`),
  `TRUST.unicode-escape` (`\uXXXX`/`\UXXXXXXXX` in code, including interpolation holes, in every
  scanned file under `src`, `tools` and `tests`; literal text stays legal),
  `TRUST.shadow-trust-type` (no declaration of a type named `OpenFlags`, `X509Store`, `StoreName` or
  `StoreLocation`, or an extension method named `Open`, in any scanned file),
  `TRUST.remote-callback-allowlist` (only `UpstreamTrustAnchors.cs`),
  `TRUST.handler-factory-allowlist` (only `CopilotHttpClientSetup.cs`), and
  `TRUST.macos-key-storage` (`PersistKeySet`/`MachineKeySet`). `trust-guard` is a lint against
  accidental or obvious OS-store writes and trust bypasses by authors, not a sandbox against
  deliberate multi-file obfuscation (reflection, shadow types, string-built type names), which the
  mandatory Opus review covers. Self-test covers one pass tree and 40 fail fixtures, including each
  ban/allowlist alternative, each snapshot-allowlist bypass (arithmetic/complement/cast flags,
  aliases, method groups, other receivers, split three-argument constructors, interpolation holes in
  regular/verbatim/raw strings, and unicode escapes in src/snapshot/tests and holes), the shadow-type
  and extension-ban fixtures, plus six lexer cases for interpolation-hole shapes, format specifiers
  and alignment.
- **SOCKS5 environment proxy.** `socks5`/`socks` (case-insensitive) map to `socks5://host:port`
  with default port 1080; other schemes (`socks4`, `socks4a`, `socks5h`) exit 1 naming the variable
  without user info. User info is percent-decoded and the 255-byte UTF-8 limit is checked on the
  decoded user and password at startup (deltas `socks-userinfo-decoded` and
  `socks-auth-method-order` recorded in `parity-matrix.md`). A credential is registered only when
  both decoded parts are non-empty; credentials are keyed by selected URI instance. There is no
  direct fallback on proxy/auth/connect failure.
- **Mock and smoke.** `mock --connect-proxy` sniffs the first byte: `0x05` is SOCKS5 (methods 0 and
  2, ATYP 1/3/4, RFC 1929 sub-negotiation, JSONL entries with `socksUser`/`socksPassword` plus
  handshake bytes, loopback-only relay, 5 s idle close, `0x02` refusal); other bytes keep the
  HTTP `CONNECT`/absolute-form stub. `mock --tls-port/--tls-dir` adds an HTTPS listener with the
  one `TestCertificateAuthority` generator (`tools/Ghcp.MockUpstream/Certificates/`, linked into
  both test projects) and writes only public `ca-a.pem`/`ca-b.pem`. `--socks-require-auth` enforces
  RFC 1929. Both new AOT smoke cases pass locally (see below).
- **macOS PKCS#12 residual-risk note.** Per the operator decision of 2026-12-16, the mock loads its
  throwaway leaf through `X509CertificateLoader.LoadPkcs12(pfx, password)` with default flags, so on
  macOS the BCL uses its disposable process-private temporary keychain and deletes it on dispose.
  No `PersistKeySet`/`MachineKeySet`, `X509Store` write/keychain API, trust-setting change, or
  `security` CLI call is used, and every loaded certificate is disposed. This mechanism was not
  executed on an osx-arm64 host here; if the BCL loader fails on the CI macOS runner, stop and
  report the exact exception (no workaround was added on this host).

## Unix regular-file reader (P2-2)

No public BCL API exposes the Unix `st_mode` file-type bits: `File.GetUnixFileMode` returns
permission bits only, `FileAttributes` exposes only directory/symlink/read-only/hidden (a FIFO is
reported as `Normal`), and `File.ResolveLinkTarget` resolves links without classifying FIFO/device.
`UnixRegularFileReader` therefore keeps the runtime PAL `SystemNative_Stat`/`SystemNative_FStat`
entries (normalized Linux/Darwin layout) and `RegularFileReaderTests` in `Ghcp.CodecTests` pins the
regular, directory, FIFO, device and symlink outcomes through the product reader on every tier-1
RID. Observed: Windows filtered run `1 passed`; Linux run in non-root `mcr.microsoft.com/dotnet/sdk:11.0`
via `docker run --user 1654:1654` with the local NuGet cache mounted read-only and offline restore
printed `passed [+1/x0/?0]`, `total: 1, failed: 0`; macOS runs in the external tier-1 CI job.

## Design-doc edits

| File | Change and reason |
|---|---|
| `docs/design/parity-matrix.md` | `proxy-env-strict` now names all four supported schemes; config row and env-proxy row record 0004c behavior; added deltas `extra-ca-strict`, `node-extra-ca-env` (with OS-store vs Mozilla-bundle root set), `socks-userinfo-decoded`, and `socks-auth-method-order`. |
| `docs/design/security.md` | Upstream-proxy section states `http`/`https` vs `socks5`/`socks`; `extraCaCertsPath` row records absolute/regular/1 MiB/env-only (`NODE_EXTRA_CA_CERTS` not read), `start` and `auth` exit 1 on bad bundles. |
| `docs/design/aot-and-dependencies.md` | Trust callback over a clone of the platform policy; Unix regular-file check before open and on the descriptor via the PAL stat layout because no public BCL API exposes the file-type bits, pinned by `RegularFileReaderTests` on every RID. |
| `docs/design/harness-and-ci.md` | `mock` flags for SOCKS5 auth and HTTPS listener plus the two Goal 0004c smoke cases; `trust-guard` command row and module list entry; trust-guard scope decision (lint, not sandbox), `TRUST.shadow-trust-type`, and interpolation-hole lexing in `codeOnly`. |
| `docs/design/slice-map.md` | `UpstreamDispatch` names `CopilotHttpClientSetup` and `UpstreamTrustAnchors` (`.harness/slice-dependencies.txt` already allows `Any -> UpstreamDispatch` and `Any -> Platform`). |
| `docs/design.md` | Startup failure list includes a bad selected extra CA bundle (delta `extra-ca-strict`). |

## Test inventory, thresholds, and key -> test rows

`NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx test --filter "/*/*/UpstreamTrust*/*"`
exits 0: codec 34 tests, host 20 tests, 0 failed (54 total, threshold >= 44).

`NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx test --filter "/*/*/Socks5*/*"`
exits 0: codec 16 tests, host 14 tests, 0 failed (30 total, threshold >= 24).

Per-project breakdown (input rows): trust CodecTests = loader 14 + decision 20 (17 inputs + disposal 2
+ policy clone 2, minus shared table cases counted by TUnit arguments) = 34; trust HostTests = real
TLS 13 + wiring 6 + proxy-hop 1 = 20. SOCKS CodecTests = parse 16; SOCKS HostTests = handshake 7 +
stub 7 = 14. The filter counts satisfy the contract thresholds; the rows below map the named inputs.

| Input / clause | Proof test (and observed result) |
|---|---|
| `GHCP_EXTRA_CA_CERTS` env alone | `UpstreamTrustTlsTests.StartEnforcesTlsTrustAndSourcePrecedence(environment, True)` exit 0, S1 exact body |
| `extraCaCertsPath` file alone | `StartEnforcesTlsTrustAndSourcePrecedence(file, True)` exit 0 |
| Env over file (env wins) | `StartEnforcesTlsTrustAndSourcePrecedence(environmentWins, False)` exit 1 (env ca-b rejected) |
| Unset / unrelated ca-b / wrong DNS name / `NODE_EXTRA_CA_CERTS` ignored | `StartEnforcesTlsTrustAndSourcePrecedence(none/unrelated/wrongName/nodeOnly, False)` exit 1 with safe TLS message |
| `auth` uses same trust (with/without bundle); invalid bundle exits 1 before network | `AuthUsesTheSameTlsTrust(True/False)`, `InvalidTrustExitsOneBeforeEitherCommandMakesARequest(False/True)` |
| Trust through HTTP CONNECT and SOCKS5 tunnels | `StartEnforcesTlsTrustAndSourcePrecedence(connect/socks, True)` S1 200 and proxy log holds the TLS authority |
| Loader inputs (2 certs, key ignored, exact 1 MiB, missing/directory/relative/key-only/empty/DER/truncated/malformed/DER-after-valid/too large, FIFO) | `UpstreamTrustAnchorsLoaderTests` methods; each failure asserts exact source+reason+path and no content |
| Decision inputs (None, A/A accept, B/A reject, name mismatch alone/combined, not available, expired, clientAuth-only, no-CDP, 7 pinned bundle shapes, self-signed, no anchors, disposal, policy clone) | `UpstreamTrustDecisionTests` methods; 54 total trust tests pass |
| Wiring (start bootstrap, application, auth; anchors on/off; scanned `CreateClient` names; `CertificateChainPolicy` null; revocation `NoCheck`) | `UpstreamTrustWiringTests.EveryUsedNameGetsTheSharedPrimaryHandler` (6 args) |
| SOCKS parse (`socks5://h:1`, `SOCKS://h:1`, default 1080, `u:p`, `%75:%70`, user-only/password-only no credential, 256-byte decoded reject, 255-byte escaped accept, `socks4`/`socks4a`/`socks5h` reject, `NO_PROXY`, per-variable same authority) | `Socks5ProxyParseTests` (16 args) |
| SOCKS real handshake (no-auth, select-first method order, forced method 2 with `--socks-require-auth`, localhost ATYP 3, wrong/missing credentials, request-time `0x02` refusal with no direct request) | `Socks5HandshakeTests` (7 args) |
| Mock stub (non-loopback `10.0.0.1`/`example.test`/`127.0.0.2`/IPv6 reject logged, localhost relay, 5 s silent close, HTTP CONNECT on same port) | `Socks5StubTests` (7 args) |
| Secrets (console stdout+stderr, verbose; `u:p`, `dTpw`, `%75%40:%70`, `u@:p`, `dUA6cA==`, fake tokens, no `-----BEGIN`) | `Socks5HandshakeTests` console assertions, `UpstreamTrustTlsTests` console assertions, and both new smoke cases |

JIT/AOT CodecTests on `win-x64` from the local gate below: JIT 281/0 failed, NativeAOT 281/0 failed
(32.76 MB); host JIT 254/0 failed. `RegularFileReaderTests` adds one CodecTests case in every RID
run; the filtered trust/SOCKS counts above are unchanged by the merge. `linux-x64` and `osx-arm64`
JIT/AOT counts and CI logs are pending the external final-head PR CI run (the Linux
`RegularFileReaderTests` row was exercised locally in docker).

## Windows trust-store snapshot

`dotnet test --project tests/Ghcp.HostTests/Ghcp.HostTests.csproj -c Release --no-restore -- --treenode-filter '/*/*/UpstreamTrustTlsTests/*' --progress off --output Detailed`
and the same for `Socks5HandshakeTests` printed the four thumbprint-set counts before -> after:

- `CurrentUser/CertificateAuthority`: 110 -> 110 (`changed: False`)
- `CurrentUser/Root`: 54 -> 54 (`changed: False`)
- `LocalMachine/CertificateAuthority`: 96 -> 96 (`changed: False`)
- `LocalMachine/Root`: 54 -> 54 (`changed: False`)

No certificate with subject or issuer prefix `CN=ghcp-0004c-test-` appeared in any store. The
snapshot file opens the four stores with `OpenFlags.ReadOnly` only. Per operator decision R1/R3 the
guard's own proof mutation (writing an intermediate into a store) runs only on an ephemeral CI
runner, never locally; it was not run here.

## Smoke cases (win-x64, published AOT binaries)

From the final local gate (`AOT smoke (22 smoke checks)`):

- `PASS Goal 0004c extra CA (trusted S1 200 (exact body); unset exit 1; unrelated exit 1)`
- `PASS Goal 0004c SOCKS5 (S1 200 (exact body) via port 52193; {"method":"SOCKS5","authority":"127.0.0.1:52190","socksUser":"u","socksPassword":"p","greetingHex":"05020002","authenticationHex":"0101750170","addressType":1})`

The SOCKS5 smoke case also verified the captured ghcp console did not contain `u:p`, `dTpw`, or the
fake token. The other tier-1 RID smoke outputs are pending the external CI run.

## Dated probes (2026-12-16)

- **Node `NODE_EXTRA_CA_CERTS` missing file** (Node v26.15.0):
  `NODE_EXTRA_CA_CERTS='Q:/ghcp-0004c-no-such-path/ca.pem' node -p 'JSON.stringify({ node:process.version, path:process.env.NODE_EXTRA_CA_CERTS, options:process.env.NODE_OPTIONS, tls:require("node:tls").getCACertificates("extra").length })'`
  printed `Warning: Ignoring extra certs from ... load failed` and continued with `"tls":0`
  (exit 0). Node warns and continues; ghcp exits 1 (delta `extra-ca-strict`).
- **undici ProxyAgent schemes and handshake** (reference `Q:/repos/ghc-proxy/node_modules/undici`):
  `powershell -NoProfile -Command "Get-Content -Raw 'Q:/.tools/.temp/ghcp-g0004c-socks5-undici.txt' | node"`
  printed `Node v26.15.0, undici 7.30.1`; `socks5: constructed`, `socks: constructed`,
  `socks4: Invalid URL protocol ...`, `socks5h: Invalid URL protocol ...`; no-credential
  `greeting=050100 selected=0 auth= ATYP=1`; raw encoded `%75%40:%70` userinfo
  `greeting=05020200 selected=2 auth=010625373525343003253730 ATYP=1` (encoded bytes on the wire).
- **.NET 11.0.1 SOCKS5 bytes**:
  `dotnet fsi Q:/.tools/.temp/ghcp-g0004c-socks5-runtime.fsx` printed
  `runtime=.NET 11.0.1`;
  `target=127.0.0.1 greeting=050100 selected=0 auth= ATYP=1`;
  `target=127.0.0.1 greeting=05020002 selected=0 auth= ATYP=1` (decoded credentials, peer selects
  first offered method 0);
  `target=localhost greeting=05020002 selected=2 auth=010275400170 ATYP=3` (decoded `u@`/`p`,
  forced method 2, RFC 1929 frame);
  `target=[::1] greeting=050100 selected=0 auth= ATYP=4`.
  The product stub-log assertions in `Socks5HandshakeTests` pin the same bytes
  (`050100`/`05020002`, `010275400170`, `0101750170` for smoke `u:p`) and the smoke log above
  shows the live stub entry.
- **Pinned bundle shapes** (Windows `.NET 11.0.1`, same policy as the product; probe script
  `Q:/.tools/.temp/ghcp-g0004c-chain-shapes.fsx`): all seven rows matched:
  `A/{A}` true; `I/{I}/peer-I` false (`PartialChain`); `I/{A}/peer-I` true; `I/{A,I}/peer-I` true;
  `I/{A,I}/leaf-only` true; `I/{A}/leaf-only` false (`PartialChain`); `self/{self}` true;
  `clientAuth/{A}` false (`NotValidForUsage`). The same rows are the in-memory CodecTests decision
  table and run NativeAOT on every RID; per-RID CI outcomes are pending the external run.
- **HTTPS proxy-hop trust observation**:
  `dotnet test --project tests/Ghcp.HostTests/Ghcp.HostTests.csproj -c Release --no-restore -- --treenode-filter '/*/*/UpstreamTrustProxyHopTests/*' --progress off --output Detailed`
  printed `HTTPS proxy hop; no bundle: SecureConnectionError; matching bundle: ProxyTunnelError`.
  Under .NET 11.0.1 the handler's callback covers the `https://` proxy's own TLS hop (with the
  matching bundle TLS to the loopback proxy succeeds and the request then fails at the CONNECT
  tunnel, not certificate validation); no follow-up gap is observed on this host.

## Mutation logs

Protocol: one mutation per run, red log in
`Q:/repos/ghcp-wt/g0004c-mutation-logs/<id>.txt` (line 1 exact command, line 2 exact mutation),
green log `<id>.green.txt`; each red log below shows the cited test name failing (or, for the guard
proof, the failing gate check and rule finding), and each green log is green (`Test run summary:
Passed!` or `GATE: PASS`) — the one exception is `r6fix-verbatim-quote-platform-blind`, whose restored
state is the guard reporting the probe again, because the probe file stays in the tree. 50 cited
red/green pairs, all with bash-form matching line-1 commands and
distinct md5 digests. `load-empty`'s green log was re-run to complete the pair; `load-missing` was
re-run in bash form with `TESTINGPLATFORM_TELEMETRY_OPTOUT=1`; `trust-guard-callback` is the new
gate guard mutation; `r3fix-*`, `r4fix-*` and `r5fix-*` are the round-3 shape-rule, round-4
exact-line allowlist/unicode-escape and round-5 interpolation-hole/shadow-type proof mutations run
with the standalone `trust-guard` command; `r6fix-*` are the round-6 verbatim-quote proof mutations
(lexer self-test, and the `platform-guard` probe the reverted lexer blinds). No mutation remains in
the tree.

| Id | Mutation (file:line old -> new) | Failing test(s) copied from red log | Green |
|---|---|---|---|
| `trust-guard-callback` | `CopilotTokenExchanger.cs:14` add `internal static System.Net.Security.RemoteCertificateValidationCallback? ReviewProbe { get; set; }` | `TRUST.remote-callback-allowlist src/Ghcp/Features/CopilotTokenExchange/CopilotTokenExchanger.cs:15 RemoteCertificateValidationCallback belongs only in UpstreamTrustAnchors.cs`; `FAIL Upstream trust bans and allowlists (1 finding(s))`; gate guards `11 passed, 1 failed, 0 skipped` / `GATE: FAIL` | pass (`GATE: PASS`, 12 passed) |
| `load-missing` | `UpstreamTrustAnchors.cs:36` cancellation line -> early `if (!File.Exists(path)) return null;` | `RejectsBadBundlesWithOnlyTheSourcePathAndReason(directory, cannot be read)`; `RejectsBadBundlesWithOnlyTheSourcePathAndReason(missing, cannot be read)` | pass |
| `load-empty` | `UpstreamTrustAnchors.cs:80` `return certificates.Count > 0` -> `>= 0` | `RejectsBadBundlesWithOnlyTheSourcePathAndReason(empty, contains no certificate)`; `(keyOnly, contains no certificate)`; `(der, contains no certificate)` | pass (re-run) |
| `load-relative` | `UpstreamTrustAnchors.cs:27-30` absolute-path check removed | `RejectsBadBundlesWithOnlyTheSourcePathAndReason(relative, is not an absolute path)` | pass |
| `load-echo` | `UpstreamTrustAnchors.cs:73,87` invalid-certificate message includes bundle text | `RejectsBadBundlesWithOnlyTheSourcePathAndReason(truncated, contains an invalid certificate)`; `(malformedThenValid, ...)`; `(invalidDerAfterValid, ...)` | pass |
| `decision-callback-true` | `UpstreamTrustAnchors.cs:104` `errors == None` -> `errors == None || certificate is not null` | 13 failing cases, including `RebuildPreservesPlatformPolicyAndRequiresATrustedChain(B, A, False, RemoteCertificateChainErrors, False)`, `(expired, A, ...)`, `(clientAuth, A, ...)`, `(I, I, True, ...)`, `(A, , False, ...)`, `(A, A, False, RemoteCertificateNameMismatch, False)`, `(A, A, False, RemoteCertificateNameMismatch, RemoteCertificateChainErrors, False)`, `(A, A, False, RemoteCertificateNotAvailable, False)`, `RebuildDisposesTheChainAndItsCertificatesOnBothOutcomes(True/False)`, `RebuildClonesThePlatformPolicyAndChangesOnlyTrustMode(True/False)` | pass |
| `decision-any-error` | `UpstreamTrustAnchors.cs:109` drop `errors != RemoteCertificateChainErrors` guard | `RebuildPreservesPlatformPolicyAndRequiresATrustedChain(A, A, False, RemoteCertificateNameMismatch, False)`; `(A, A, False, RemoteCertificateNameMismatch, RemoteCertificateChainErrors, False)`; `(A, A, False, RemoteCertificateNotAvailable, False)` | pass |
| `decision-unknown-ca` | `UpstreamTrustAnchors.cs:118` add `VerificationFlags = AllowUnknownCertificateAuthority` | `RebuildPreservesPlatformPolicyAndRequiresATrustedChain(B, A, False, ...)`; `(I, A, False, ...)`; `(I, I, True, ...)`; `RebuildDisposes...(False)`; `RebuildClones...(True/False)` | pass |
| `decision-ignore-time` | `UpstreamTrustAnchors.cs:118` add `VerificationFlags = IgnoreNotTimeValid` | `RebuildPreservesPlatformPolicyAndRequiresATrustedChain(expired, A, False, ...)`; `RebuildClones...(False/True)` | pass |
| `decision-fresh-policy` | `UpstreamTrustAnchors.cs:116` `chain.ChainPolicy.Clone()` -> `new X509ChainPolicy()` | `RebuildClones...(True/False)`; `RebuildPreserves...(A, A, ...)`; `(I, A, True, ...)`; `(I, AI, False, ...)`; `(I, AI, True, ...)`; `(noCDP, A, ...)`; `RebuildDisposes...(True)` | pass |
| `decision-revocation-online` | `UpstreamTrustAnchors.cs:118` add `RevocationMode = Online` | `RebuildClones...(True/False)`; `RebuildPreserves...(A, A, ...)`; `(I, A, True, ...)`; `(I, AI, False, ...)`; `(I, AI, True, ...)`; `(noCDP, A, ...)`; `RebuildDisposes...(True)` | pass |
| `decision-partial-chain` | `UpstreamTrustAnchors.cs:122` accept failed chain whose terminal element is an anchor | `RebuildPreservesPlatformPolicyAndRequiresATrustedChain(I, I, True, RemoteCertificateChainErrors, False)`; `(clientAuth, A, ...)`; `(expired, A, ...)` | pass |
| `wiring-copilot-only` | `CopilotHttpClientSetup.cs:59` `AddGitHubClient(..., trustAnchors)` -> `null` | `EveryUsedNameGetsTheSharedPrimaryHandler(auth, True)`; `(start, True)`; `(application, True)` | pass |
| `wiring-auth-no-anchors` | `AuthCommand.cs:240` pass `null` trust anchors in `BuildUpstreamProvider` | `EveryUsedNameGetsTheSharedPrimaryHandler(auth, True)` | pass |
| `wiring-chain-policy` | `CopilotHttpClientSetup.cs:97` set `SslOptions.CertificateChainPolicy` to custom-root policy | `EveryUsedNameGetsTheSharedPrimaryHandler(auth, True)`; `(start, True)`; `(application, True)` | pass |
| `tls-env-file-swap` | `GhcpOptionsResolver.cs:63` prefer file over env for `ExtraCaCertsPath` | `StartEnforcesTlsTrustAndSourcePrecedence(environmentWins, False)` | pass |
| `tls-node-env-read` | `GhcpOptionsResolver.cs:214` fallback to `NODE_EXTRA_CA_CERTS` | `StartEnforcesTlsTrustAndSourcePrecedence(nodeOnly, False)` | pass |
| `tls-skip-auth` | `AuthCommand.cs:166-167` `loadedAnchors = null` | `AuthUsesTheSameTlsTrust(True)` | pass |
| `tls-pending-warning` | `GhcpOptionsResolver.cs:27` restore `GHCP_EXTRA_CA_CERTS is not applied yet` warning | `StartEnforcesTlsTrustAndSourcePrecedence(connect, True)`; `(socks, True)`; `(environment, True)`; `(wrongName, False)`; `(environmentWins, False)`; `(unrelated, False)` | pass |
| `tunnels-direct-only` | `CopilotHttpClientSetup.cs:96` apply anchors only when `proxy is null` | `StartEnforcesTlsTrustAndSourcePrecedence(connect, True)`; `(socks, True)` | pass |
| `socks-refused` | `UpstreamProxyFromEnv.cs:203` insert `if (socks) throw Invalid(..., "SOCKS proxies need Goal 0004c")` | 13 failing cases including `NormalizesProxyWithoutExposingUserInfo(socks5://h:1, ...)`, `(SOCKS://h:1, ...)`, `(socks5://h, 1080, ...)`, `(socks5://u:p@h:1, ...)`, `(socks5://%75:%70@h:1, ...)`, `(socks5://u@h:1, ...)`, `(socks5://:p@h:1, ...)`, `(socks5://u:@h:1, ...)`, `RejectsDecodedCredentialOver255Bytes(False/True)`, `AcceptsEncodedFormLongerThan255WhenDecodedFormIs255`, `NoProxyBypassesSocks`, `SameProxyAuthorityKeepsCredentialsOfEachVariableSeparate` | pass |
| `socks-not-mapped` | `UpstreamProxyFromEnv.cs:202` `scheme is "socks5" or "socks"` -> `scheme is "socks5"` | `NormalizesProxyWithoutExposingUserInfo(SOCKS://h:1, 1, null, null)` | pass |
| `socks4-accepted` | `UpstreamProxyFromEnv.cs:202` add `or "socks4"` | `UnsupportedSchemesAreRejectedWithoutUserInfo(socks4://u:p@h:1)` | pass |
| `socks-default-port` | `UpstreamProxyFromEnv.cs:226` default `1080` -> `-1` | `NormalizesProxyWithoutExposingUserInfo(socks5://h, 1080, null, null)` | pass |
| `socks-user-only-credential` | `UpstreamProxyFromEnv.cs:219` keep credential when `user.Length > 0` | `NormalizesProxyWithoutExposingUserInfo(socks5://u@h:1, ...)`; `(socks5://u:@h:1, ...)` | pass |
| `socks-length-removed` | `UpstreamProxyFromEnv.cs:214-217` remove 255-byte check | `RejectsDecodedCredentialOver255Bytes(False)`; `(True)` | pass |
| `socks-userinfo-echoed` | `UpstreamProxyFromEnv.cs:205` unsupported-scheme message includes raw value | `UnsupportedSchemesAreRejectedWithoutUserInfo(socks4://u:p@h:1)`; `(socks4a://h:1)`; `(socks5h://h:1)` | pass |
| `socks-credentials-lost` | `UpstreamProxyFromEnv.cs:255` `_socks.Add(uri, credential)` -> `_socks.Clear(); _ = (uri, credential)` | `ProductHandshakePinsMethodsCredentialsAndAddressType(forcePassword)`; `(selectFirst)` | pass |
| `socks-silent-direct` | `UpstreamProxyFromEnv.cs:76-79` return `null` for a SOCKS proxy (direct fallback) | `ProductHandshakePinsMethodsCredentialsAndAddressType(noAuth/selectFirst/forcePassword/localhost)`; `MissingOrWrongCredentialsNeverReachTheOrigin()`; `(u:wrong@)`; `ConnectRejectionAtRequestTimeDoesNotFallBackToDirect` | pass |
| `secrets-logged` | `StartCommand.cs:236` verbose block writes raw `ALL_PROXY` to stderr | `MissingOrWrongCredentialsNeverReachTheOrigin(u:wrong@)`; `ProductHandshakePinsMethodsCredentialsAndAddressType(selectFirst)` | pass |
| `r3fix-snapshot-other-receiver` | `TrustStoreSnapshot.cs:47` add `ReviewMutAdd` using `var s = store; s.Add(certificate)` | `TRUST.snapshot-store-mutation tests/Ghcp.HostTests/Platform/TrustStoreSnapshot.cs:52 ... through '.Add('`; `TRUST-GUARD: FAIL` (exit 1) | pass |
| `r3fix-snapshot-openflag-cast` | `TrustStoreSnapshot.cs:47` add `ReviewMutCast` using `store.Open((OpenFlags)1)` | `TRUST.snapshot-read-only tests/Ghcp.HostTests/Platform/TrustStoreSnapshot.cs:50 trust-store snapshot may only use OpenFlags.ReadOnly`; `TRUST-GUARD: FAIL` (exit 1) | pass |
| `r3fix-snapshot-chained-call` | `TrustStoreSnapshot.cs:47` add `new X509Store(StoreName.Root, StoreLocation.CurrentUser).Add(certificate)` | `TRUST.snapshot-store-mutation` and `TRUST.snapshot-store-shape` at `TrustStoreSnapshot.cs:49`; `TRUST-GUARD: FAIL` (exit 1) | pass |
| `r3fix-snapshot-three-args` | `TrustStoreSnapshot.cs:47` add `using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser, OpenFlags.ReadOnly)` | `TRUST.snapshot-store-shape tests/Ghcp.HostTests/Platform/TrustStoreSnapshot.cs:49 ... without an OpenFlags constructor ...`; `TRUST-GUARD: FAIL` (exit 1) | pass |
| `r3fix-unicode-escape` | `UpstreamDispatcher.cs:127` add `X509\u0053tore(...)` method | `TRUST.unicode-escape src/Ghcp/Features/UpstreamDispatch/UpstreamDispatcher.cs:128 unicode escape sequence '\u0053' obfuscates code`; `TRUST-GUARD: FAIL` (exit 1) | pass |
| `r4fix-snapshot-openflag-add` | `TrustStoreSnapshot.cs:47` add `ReviewMutOpenFlagAdd` using `store.Open(OpenFlags.ReadOnly + 1)` | `TRUST.snapshot-allowlist tests/Ghcp.HostTests/Platform/TrustStoreSnapshot.cs:47 trust-store snapshot may use a store only as ...`; `TRUST-GUARD: FAIL` (exit 1) | pass |
| `r4fix-snapshot-openflag-complement` | `TrustStoreSnapshot.cs:47` add `ReviewMutOpenFlagComplement` using `store.Open(~OpenFlags.ReadOnly)` | `TRUST.snapshot-allowlist tests/Ghcp.HostTests/Platform/TrustStoreSnapshot.cs:47 trust-store snapshot may use a store only as ...`; `TRUST-GUARD: FAIL` (exit 1) | pass |
| `r4fix-snapshot-method-group` | `TrustStoreSnapshot.cs:47` add `ReviewMutMethodGroup` using `Action<X509Certificate2> add = store.Add; add(certificate);` | `TRUST.snapshot-allowlist tests/Ghcp.HostTests/Platform/TrustStoreSnapshot.cs:47 trust-store snapshot may use a store only as ...`; `TRUST-GUARD: FAIL` (exit 1) | pass |
| `r4fix-snapshot-store-alias` | `TrustStoreSnapshot.cs:47` add `ReviewMutStoreAlias` using `var thumbprints = store; thumbprints.Add(certificate);` | `TRUST.snapshot-allowlist tests/Ghcp.HostTests/Platform/TrustStoreSnapshot.cs:47 trust-store snapshot may use a store only as ...`; `TRUST-GUARD: FAIL` (exit 1) | pass |
| `r4fix-snapshot-multiline-ctor` | `TrustStoreSnapshot.cs:47` add `ReviewMutMultilineCtor` with the three-argument constructor split across lines 49-52 | `TRUST.snapshot-allowlist` at `TrustStoreSnapshot.cs:49` and `:52`; `TRUST-GUARD: FAIL` (exit 1) | pass |
| `r4fix-unicode-escape-tests` | `UpstreamTrustWiringTests.cs:18` add `ReviewMutUnicodeEscape` using `X509\u0053tore(...)` | `TRUST.unicode-escape tests/Ghcp.HostTests/UpstreamTrustWiringTests.cs:18 unicode escape sequence '\u0053' obfuscates code`; `TRUST-GUARD: FAIL` (exit 1) | pass |
| `r5fix-snapshot-interpolated-hole` | `TrustStoreSnapshot.cs:67` add `ReviewMutInterpolatedHole` using `$"{new Func<int>(() => { using var s = new X509Store(StoreName.Root, StoreLocation.CurrentUser, OpenFlags.ReadWrite); s.Add(certificate); return 0; })()}"` | `TRUST.snapshot-allowlist tests/Ghcp.HostTests/Platform/TrustStoreSnapshot.cs:68 trust-store snapshot may use a store only as ...`; `TRUST-GUARD: FAIL` (exit 1) | pass |
| `r5fix-snapshot-verbatim-hole` | `TrustStoreSnapshot.cs:67` add `ReviewMutVerbatimHole` using `@$"{new Func<int>(() => { using var s = new X509Store(StoreName.Root, StoreLocation.CurrentUser, OpenFlags.ReadWrite); s.Add(certificate); return 0; })()}"` | `TRUST.snapshot-allowlist tests/Ghcp.HostTests/Platform/TrustStoreSnapshot.cs:68 trust-store snapshot may use a store only as ...`; `TRUST-GUARD: FAIL` (exit 1) | pass |
| `r5fix-snapshot-raw-hole` | `TrustStoreSnapshot.cs:67` add `ReviewMutRawHole` using `$"""{new Func<int>(() => { using var s = new X509Store(StoreName.Root, StoreLocation.CurrentUser, OpenFlags.ReadWrite); s.Add(certificate); return 0; })()}"""` | `TRUST.snapshot-allowlist tests/Ghcp.HostTests/Platform/TrustStoreSnapshot.cs:68 trust-store snapshot may use a store only as ...`; `TRUST-GUARD: FAIL` (exit 1) | pass |
| `r5fix-unicode-escape-hole` | `UpstreamDispatcher.cs:127` add `ReviewMutUnicodeEscape` using `X509\u0053tore(...)` inside an interpolation hole | `TRUST.unicode-escape src/Ghcp/Features/UpstreamDispatch/UpstreamDispatcher.cs:129 unicode escape sequence '\u0053' obfuscates code`; `TRUST-GUARD: FAIL` (exit 1) | pass |
| `r5fix-shadow-openflags` | `tests/Ghcp.HostTests/Platform/OpenFlags.cs:3` add `public static class OpenFlags` | `TRUST.shadow-trust-type tests/Ghcp.HostTests/Platform/OpenFlags.cs:3 declaring trust-store type 'OpenFlags' shadows the BCL type`; `TRUST-GUARD: FAIL` (exit 1) | pass |
| `r5fix-extension-open` | `tests/Ghcp.HostTests/Platform/OpenExtensions.cs:5` add `public static void Open(this object value)` | `TRUST.shadow-trust-type tests/Ghcp.HostTests/Platform/OpenExtensions.cs:5 extension method named 'Open' is banned by trust-guard`; `TRUST-GUARD: FAIL` (exit 1) | pass |
| `r6fix-verbatim-quote-lexer` | `.harness/CSharpDeclarations.fs:367` `if quotes >= 3 && not verbatim then` -> `if quotes >= 3 then` | `FAIL lexer.verbatim-quote-literal (expected 'varq=;Danger();varr=;' got 'varq=')`; `FAIL lexer.interpolated-verbatim-quote-literal`; `FAIL lexer.interpolated-verbatim-quote-run-hole`; `FAIL lexer.verbatim-quote-run`; `FAIL trust-guard.fail-unicode-escape-verbatim-quote (TRUST.allowlist-missing)`; `SELF-TEST: FAIL` (exit 1) | pass (`SELF-TEST: PASS (152 cases)`) |
| `r6fix-verbatim-quote-platform-guard` | `UpstreamDispatcher.cs:10,:12` add `private const string ReviewQuote = @"""";` and `private static bool ReviewPlatformProbe() => System.OperatingSystem.IsWindows();` | `R9.os-check-outside-platform src/Ghcp/Features/UpstreamDispatch/UpstreamDispatcher.cs:12 OperatingSystem.IsWindows is an OS check outside a Platform/ folder`; `PLATFORM-GUARD: FAIL` (exit 1) | pass (`PLATFORM-GUARD: PASS`, probe removed) |
| `r6fix-verbatim-quote-platform-blind` | same probe present, `.harness/CSharpDeclarations.fs:367` `if quotes >= 3 && not verbatim then` -> `if quotes >= 3 then` | `PLATFORM-GUARD: PASS` (exit 0: the reverted lexer blanks line 12) | restored lexer reports `R9.os-check-outside-platform ...UpstreamDispatcher.cs:12` again (`PLATFORM-GUARD: FAIL`, exit 1) |

## Gates (final worktree)

All runs used process-local `NuGetAudit=false`, `DOTNET_CLI_TELEMETRY_OPTOUT=1` and
`TESTINGPLATFORM_TELEMETRY_OPTOUT=1`. The judged full gate command was exactly:

`CI=false NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx gate`

| Command | Exit | Observed result |
|---|---:|---|
| `CI=false NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx gate` | 0 | `GATE: PASS`, 18 passed/0 failed/0 skipped; 0 guard findings across 12 checks including `trust-guard` (0 findings, 273 C# files); JIT codec 281 / host 254, 0 failed; AOT codec 281/0 failed (32.76 MB); smoke 22 (both Goal 0004c cases pass); self-test 152 |
| `NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx test --filter "/*/*/UpstreamTrust*/*"` | 0 | codec 34, host 20, 0 failed (54) |
| `NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx test --filter "/*/*/Socks5*/*"` | 0 | codec 16, host 14, 0 failed (30) |
| `NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1 dotnet test --project tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj -c Release --no-restore -- --treenode-filter '/*/*/RegularFileReaderTests/*' --progress off` | 0 | 1 passed, 0 failed (win-x64; Linux docker run 1 passed) |
| `cd Q:/repos/ghcp-wt/g0004c && CI=false NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx gate --group guards` | 0 | green re-run of `trust-guard-callback`: 12 passed/0 failed/0 skipped, `GATE: PASS` |

The full gate is judged with `CI=false` because this host's ambient environment sets `CI=true`
while the pinned .NET 10 SDK 10.0.405 (`<Compile ... net10.0>` target pack) is not installed on the
workstation (SDK 11.0.101 and ref pack 10.0.16 are present). Without `CI=false`, the host-only
`harness-compile` precheck exits 1; every other check, including all tests and smoke, passes. The
CI workflow installs the pinned SDK, so CI runs the same gate with CI's own environment. The final
pushed-head win-x64/linux-x64/osx-arm64 CI run (including per-RID JIT/AOT counts, bundle-shape rows,
and smoke output) is external to this fix stage because committing and pushing are prohibited here;
PR #12's pull_request CI could not start while the PR was conflicting (P0-2).
