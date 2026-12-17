# 0004c upstream trust anchors and SOCKS5 environment proxy: evidence

Host: Windows 11 `win-x64`, .NET SDK 11.0.101, runtime 11.0.1, Node v26.15.0 (undici 7.30.1 from
the reference `ghc-proxy` `node_modules`). Evaluation base: local merge commit
`1e3eb00b88cfb04710d3fa311c0c8b1fab71a86d`, merging `origin/main`
`fa6bfe147fe66b1d01aa536b16a2c717aebf248d` (includes Goal 0002c) into the 0004c branch. The
mutation logs below were recorded on that merge commit; the evidence migration is a local commit,
not pushed. The implementation is locally green; tier-1 CI on the final pushed head is still
external to this worktree.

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

JIT/AOT CodecTests on `win-x64` from the local gate below: JIT 341/0 failed, NativeAOT 341/0 failed
(33.13 MB); host JIT 316/0 failed. `RegularFileReaderTests` adds one CodecTests case in every RID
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
- `PASS Goal 0004c SOCKS5` — S1 returned 200 with the exact body through the loopback stub; the JSONL entry recorded `method` `SOCKS5`, `socksUser` `u`, `socksPassword` `p`, `greetingHex` `05020002`, `authenticationHex` `0101750170`, and `addressType` 1.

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

## Mutation proofs

One mutation per run on merge commit `1e3eb00b88cfb04710d3fa311c0c8b1fab71a86d` (origin/main `fa6bfe1` merged into the 0004c branch), with a clean tree apart from the single one-line change in the log header. Each red log is the raw console output of the mutated tree; each green log is the restored re-run of the exact same command. TUnit runs use `--output detailed --show-test-results all` with a class filter or `--filter-uid` for one cited parameterized case; guard and self-test proofs use `self-test --filter <case>` and cite `harness:<case>`. Every log is complete raw output within 64 KiB and 600 lines, with no trimming. The 50 rows below replace the pre-0002c table and the three unreferenced apply-stage pairs are deleted.

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| `trust-guard-callback` | `.harness/fixtures/trust-guard/fail-callback-allowlist/src/Ghcp/Features/Probe/Probe.cs:5` — remove RemoteCertificateValidationCallback from the fail-callback-allowlist fixture | `harness:trust-guard.fail-callback-allowlist` | [red](0004c-upstream-trust-socks-proxy/mutations/trust-guard-callback.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/trust-guard-callback.green.txt) | red |
| `load-missing` | `src/Ghcp/Features/UpstreamDispatch/UpstreamTrustAnchors.cs:50` — return null for an unreadable bundle instead of throwing cannot be read | `Ghcp.CodecTests.UpstreamTrustAnchorsLoaderTests.RejectsBadBundlesWithOnlyTheSourcePathAndReason(missing, cannot be read)`; `Ghcp.CodecTests.UpstreamTrustAnchorsLoaderTests.RejectsBadBundlesWithOnlyTheSourcePathAndReason(directory, cannot be read)` | [red](0004c-upstream-trust-socks-proxy/mutations/load-missing.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/load-missing.green.txt) | red |
| `load-empty` | `src/Ghcp/Features/UpstreamDispatch/UpstreamTrustAnchors.cs:80` — accept a zero-certificate bundle (Count > 0 -> >= 0) | `Ghcp.CodecTests.UpstreamTrustAnchorsLoaderTests.RejectsBadBundlesWithOnlyTheSourcePathAndReason(empty, contains no certificate)`; `Ghcp.CodecTests.UpstreamTrustAnchorsLoaderTests.RejectsBadBundlesWithOnlyTheSourcePathAndReason(keyOnly, contains no certificate)`; `Ghcp.CodecTests.UpstreamTrustAnchorsLoaderTests.RejectsBadBundlesWithOnlyTheSourcePathAndReason(der, contains no certificate)` | [red](0004c-upstream-trust-socks-proxy/mutations/load-empty.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/load-empty.green.txt) | red |
| `load-relative` | `src/Ghcp/Features/UpstreamDispatch/UpstreamTrustAnchors.cs:27` — invert the absolute-path check | `Ghcp.CodecTests.UpstreamTrustAnchorsLoaderTests.RejectsBadBundlesWithOnlyTheSourcePathAndReason(relative, is not an absolute path)` | [red](0004c-upstream-trust-socks-proxy/mutations/load-relative.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/load-relative.green.txt) | red |
| `load-echo` | `src/Ghcp/Features/UpstreamDispatch/UpstreamTrustAnchors.cs:87` — append the bundle text to the invalid-certificate error | `Ghcp.CodecTests.UpstreamTrustAnchorsLoaderTests.RejectsBadBundlesWithOnlyTheSourcePathAndReason(invalidDerAfterValid, contains an invalid certificate)` | [red](0004c-upstream-trust-socks-proxy/mutations/load-echo.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/load-echo.green.txt) | red |
| `decision-callback-true` | `src/Ghcp/Features/UpstreamDispatch/UpstreamTrustAnchors.cs:104` — accept any chain error when a certificate is present | `Ghcp.CodecTests.UpstreamTrustDecisionTests.RebuildPreservesPlatformPolicyAndRequiresATrustedChain(B, A, False, RemoteCertificateChainErrors, False)` | [red](0004c-upstream-trust-socks-proxy/mutations/decision-callback-true.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/decision-callback-true.green.txt) | red |
| `decision-any-error` | `src/Ghcp/Features/UpstreamDispatch/UpstreamTrustAnchors.cs:109` — drop the RemoteCertificateChainErrors guard from Validate | `Ghcp.CodecTests.UpstreamTrustDecisionTests.RebuildPreservesPlatformPolicyAndRequiresATrustedChain(A, A, False, RemoteCertificateNotAvailable, False)` | [red](0004c-upstream-trust-socks-proxy/mutations/decision-any-error.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/decision-any-error.green.txt) | red |
| `decision-unknown-ca` | `src/Ghcp/Features/UpstreamDispatch/UpstreamTrustAnchors.cs:117` — set VerificationFlags = AllowUnknownCertificateAuthority on the rebuilt chain | `Ghcp.CodecTests.UpstreamTrustDecisionTests.RebuildClonesThePlatformPolicyAndChangesOnlyTrustMode(True)` | [red](0004c-upstream-trust-socks-proxy/mutations/decision-unknown-ca.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/decision-unknown-ca.green.txt) | red |
| `decision-ignore-time` | `src/Ghcp/Features/UpstreamDispatch/UpstreamTrustAnchors.cs:117` — set VerificationFlags = IgnoreNotTimeValid on the rebuilt chain | `Ghcp.CodecTests.UpstreamTrustDecisionTests.RebuildPreservesPlatformPolicyAndRequiresATrustedChain(expired, A, False, RemoteCertificateChainErrors, False)` | [red](0004c-upstream-trust-socks-proxy/mutations/decision-ignore-time.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/decision-ignore-time.green.txt) | red |
| `decision-fresh-policy` | `src/Ghcp/Features/UpstreamDispatch/UpstreamTrustAnchors.cs:116` — replace chain.ChainPolicy.Clone() with a new X509ChainPolicy() | `Ghcp.CodecTests.UpstreamTrustDecisionTests.RebuildPreservesPlatformPolicyAndRequiresATrustedChain(noCDP, A, False, RemoteCertificateChainErrors, True)` | [red](0004c-upstream-trust-socks-proxy/mutations/decision-fresh-policy.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/decision-fresh-policy.green.txt) | red |
| `decision-revocation-online` | `src/Ghcp/Features/UpstreamDispatch/UpstreamTrustAnchors.cs:117` — set RevocationMode = Online on the rebuilt chain policy | `Ghcp.CodecTests.UpstreamTrustDecisionTests.RebuildClonesThePlatformPolicyAndChangesOnlyTrustMode(True)` | [red](0004c-upstream-trust-socks-proxy/mutations/decision-revocation-online.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/decision-revocation-online.green.txt) | red |
| `decision-partial-chain` | `src/Ghcp/Features/UpstreamDispatch/UpstreamTrustAnchors.cs:122` — accept a failed chain when a chain element thumbprint matches an anchor | `Ghcp.CodecTests.UpstreamTrustDecisionTests.RebuildPreservesPlatformPolicyAndRequiresATrustedChain(I, I, True, RemoteCertificateChainErrors, False)` | [red](0004c-upstream-trust-socks-proxy/mutations/decision-partial-chain.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/decision-partial-chain.green.txt) | red |
| `wiring-copilot-only` | `src/Ghcp/Features/UpstreamDispatch/CopilotHttpClientSetup.cs:59` — pass null anchors to AddGitHubClient in AddUpstreamClients | `Ghcp.HostTests.UpstreamTrustWiringTests.EveryUsedNameGetsTheSharedPrimaryHandler(auth, True)`; `Ghcp.HostTests.UpstreamTrustWiringTests.EveryUsedNameGetsTheSharedPrimaryHandler(start, True)`; `Ghcp.HostTests.UpstreamTrustWiringTests.EveryUsedNameGetsTheSharedPrimaryHandler(application, True)` | [red](0004c-upstream-trust-socks-proxy/mutations/wiring-copilot-only.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/wiring-copilot-only.green.txt) | red |
| `wiring-auth-no-anchors` | `src/Ghcp/Features/AuthCommand/AuthCommand.cs:245` — pass null anchors to AddUpstreamClients in AuthCommand.BuildUpstreamProvider | `Ghcp.HostTests.UpstreamTrustWiringTests.EveryUsedNameGetsTheSharedPrimaryHandler(auth, True)` | [red](0004c-upstream-trust-socks-proxy/mutations/wiring-auth-no-anchors.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/wiring-auth-no-anchors.green.txt) | red |
| `wiring-chain-policy` | `src/Ghcp/Features/UpstreamDispatch/CopilotHttpClientSetup.cs:96` — set SslOptions.CertificateChainPolicy to a custom-root policy when anchors exist | `Ghcp.HostTests.UpstreamTrustWiringTests.EveryUsedNameGetsTheSharedPrimaryHandler(auth, True)`; `Ghcp.HostTests.UpstreamTrustWiringTests.EveryUsedNameGetsTheSharedPrimaryHandler(start, True)`; `Ghcp.HostTests.UpstreamTrustWiringTests.EveryUsedNameGetsTheSharedPrimaryHandler(application, True)` | [red](0004c-upstream-trust-socks-proxy/mutations/wiring-chain-policy.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/wiring-chain-policy.green.txt) | red |
| `tls-env-file-swap` | `src/Ghcp/Features/GhcpConfiguration/GhcpOptionsResolver.cs:61` — prefer config.json extraCaCertsPath over the environment variable | `Ghcp.HostTests.UpstreamTrustTlsTests.StartEnforcesTlsTrustAndSourcePrecedence(environmentWins, False)` | [red](0004c-upstream-trust-socks-proxy/mutations/tls-env-file-swap.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/tls-env-file-swap.green.txt) | red |
| `tls-node-env-read` | `src/Ghcp/Features/GhcpConfiguration/GhcpOptionsResolver.cs:209` — fall back to NODE_EXTRA_CA_CERTS in ResolveFallback | `Ghcp.HostTests.UpstreamTrustTlsTests.StartEnforcesTlsTrustAndSourcePrecedence(nodeOnly, False)` | [red](0004c-upstream-trust-socks-proxy/mutations/tls-node-env-read.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/tls-node-env-read.green.txt) | red |
| `tls-skip-auth` | `src/Ghcp/Features/AuthCommand/AuthCommand.cs:150` — pass a null bundle path to UpstreamTrustAnchors.LoadAsync in AuthCommand | `Ghcp.HostTests.UpstreamTrustTlsTests.AuthUsesTheSameTlsTrust(True)` | [red](0004c-upstream-trust-socks-proxy/mutations/tls-skip-auth.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/tls-skip-auth.green.txt) | red |
| `tls-pending-warning` | `src/Ghcp/Features/GhcpConfiguration/GhcpOptionsResolver.cs:31` — restore the GHCP_EXTRA_CA_CERTS is not applied yet warning | `Ghcp.HostTests.UpstreamTrustTlsTests.StartEnforcesTlsTrustAndSourcePrecedence(unrelated, False)` | [red](0004c-upstream-trust-socks-proxy/mutations/tls-pending-warning.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/tls-pending-warning.green.txt) | red |
| `tunnels-direct-only` | `src/Ghcp/Features/UpstreamDispatch/CopilotHttpClientSetup.cs:96` — apply trust anchors only when no proxy is configured | `Ghcp.HostTests.UpstreamTrustTlsTests.StartEnforcesTlsTrustAndSourcePrecedence(connect, True)` | [red](0004c-upstream-trust-socks-proxy/mutations/tunnels-direct-only.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/tunnels-direct-only.green.txt) | red |
| `socks-refused` | `src/Ghcp/Features/UpstreamProxyFromEnv/UpstreamProxyFromEnv.cs:202` — reject SOCKS schemes as unsupported again | `Ghcp.CodecTests.Socks5ProxyParseTests.NormalizesProxyWithoutExposingUserInfo(socks5://h:1, 1, null, null)`; `Ghcp.CodecTests.Socks5ProxyParseTests.NormalizesProxyWithoutExposingUserInfo(SOCKS://h:1, 1, null, null)` | [red](0004c-upstream-trust-socks-proxy/mutations/socks-refused.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/socks-refused.green.txt) | red |
| `socks-not-mapped` | `src/Ghcp/Features/UpstreamProxyFromEnv/UpstreamProxyFromEnv.cs:201` — map socks5 only, not socks | `Ghcp.CodecTests.Socks5ProxyParseTests.NormalizesProxyWithoutExposingUserInfo(SOCKS://h:1, 1, null, null)` | [red](0004c-upstream-trust-socks-proxy/mutations/socks-not-mapped.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/socks-not-mapped.green.txt) | red |
| `socks4-accepted` | `src/Ghcp/Features/UpstreamProxyFromEnv/UpstreamProxyFromEnv.cs:202` — accept the socks4 scheme as a SOCKS proxy | `Ghcp.CodecTests.Socks5ProxyParseTests.UnsupportedSchemesAreRejectedWithoutUserInfo(socks4://u:p@h:1)` | [red](0004c-upstream-trust-socks-proxy/mutations/socks4-accepted.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/socks4-accepted.green.txt) | red |
| `socks-default-port` | `src/Ghcp/Features/UpstreamProxyFromEnv/UpstreamProxyFromEnv.cs:225` — use -1 instead of 1080 as the default SOCKS port | `Ghcp.CodecTests.Socks5ProxyParseTests.NormalizesProxyWithoutExposingUserInfo(socks5://h, 1080, null, null)` | [red](0004c-upstream-trust-socks-proxy/mutations/socks-default-port.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/socks-default-port.green.txt) | red |
| `socks-user-only-credential` | `src/Ghcp/Features/UpstreamProxyFromEnv/UpstreamProxyFromEnv.cs:218` — keep a credential when only the username is non-empty | `Ghcp.CodecTests.Socks5ProxyParseTests.NormalizesProxyWithoutExposingUserInfo(socks5://u@h:1, 1, null, null)`; `Ghcp.CodecTests.Socks5ProxyParseTests.NormalizesProxyWithoutExposingUserInfo(socks5://u:@h:1, 1, null, null)` | [red](0004c-upstream-trust-socks-proxy/mutations/socks-user-only-credential.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/socks-user-only-credential.green.txt) | red |
| `socks-length-removed` | `src/Ghcp/Features/UpstreamProxyFromEnv/UpstreamProxyFromEnv.cs:213` — raise the decoded 255-byte credential limit to 256 | `Ghcp.CodecTests.Socks5ProxyParseTests.RejectsDecodedCredentialOver255Bytes(True)`; `Ghcp.CodecTests.Socks5ProxyParseTests.RejectsDecodedCredentialOver255Bytes(False)` | [red](0004c-upstream-trust-socks-proxy/mutations/socks-length-removed.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/socks-length-removed.green.txt) | red |
| `socks-userinfo-echoed` | `src/Ghcp/Features/UpstreamProxyFromEnv/UpstreamProxyFromEnv.cs:204` — append the raw proxy value to the unsupported-scheme error | `Ghcp.CodecTests.Socks5ProxyParseTests.UnsupportedSchemesAreRejectedWithoutUserInfo(socks4://u:p@h:1)`; `Ghcp.CodecTests.Socks5ProxyParseTests.UnsupportedSchemesAreRejectedWithoutUserInfo(socks4a://h:1)`; `Ghcp.CodecTests.Socks5ProxyParseTests.UnsupportedSchemesAreRejectedWithoutUserInfo(socks5h://h:1)` | [red](0004c-upstream-trust-socks-proxy/mutations/socks-userinfo-echoed.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/socks-userinfo-echoed.green.txt) | red |
| `socks-credentials-lost` | `src/Ghcp/Features/UpstreamProxyFromEnv/UpstreamProxyFromEnv.cs:284` — drop the SOCKS credential registration assignment | `Ghcp.HostTests.Socks5HandshakeTests.ProductHandshakePinsMethodsCredentialsAndAddressType(forcePassword)` | [red](0004c-upstream-trust-socks-proxy/mutations/socks-credentials-lost.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/socks-credentials-lost.green.txt) | red |
| `socks-silent-direct` | `src/Ghcp/Features/UpstreamProxyFromEnv/UpstreamProxyFromEnv.cs:81` — return null from GetProxy for a SOCKS proxy (silent direct fallback) | `Ghcp.HostTests.Socks5HandshakeTests.ConnectRejectionAtRequestTimeDoesNotFallBackToDirect` | [red](0004c-upstream-trust-socks-proxy/mutations/socks-silent-direct.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/socks-silent-direct.green.txt) | red |
| `secrets-logged` | `src/Ghcp/Features/StartCommand/StartCommand.cs:228` — write the raw ALL_PROXY value to stderr in verbose mode | `Ghcp.HostTests.Socks5HandshakeTests.MissingOrWrongCredentialsNeverReachTheOrigin(u:wrong@)` | [red](0004c-upstream-trust-socks-proxy/mutations/secrets-logged.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/secrets-logged.green.txt) | red |
| `r3fix-snapshot-other-receiver` | `.harness/fixtures/trust-guard/fail-snapshot-other-receiver/tests/Ghcp.HostTests/Platform/TrustStoreSnapshot.cs:11` — replace the aliased store receiver in the fail-snapshot-other-receiver fixture | `harness:trust-guard.fail-snapshot-other-receiver` | [red](0004c-upstream-trust-socks-proxy/mutations/r3fix-snapshot-other-receiver.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/r3fix-snapshot-other-receiver.green.txt) | red |
| `r3fix-snapshot-openflag-cast` | `.harness/fixtures/trust-guard/fail-snapshot-openflag-cast/tests/Ghcp.HostTests/Platform/TrustStoreSnapshot.cs:10` — replace the OpenFlags cast with the allowlisted ReadOnly call | `harness:trust-guard.fail-snapshot-openflag-cast` | [red](0004c-upstream-trust-socks-proxy/mutations/r3fix-snapshot-openflag-cast.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/r3fix-snapshot-openflag-cast.green.txt) | red |
| `r3fix-snapshot-chained-call` | `.harness/fixtures/trust-guard/fail-snapshot-chained-call/tests/Ghcp.HostTests/Platform/TrustStoreSnapshot.cs:9` — remove the chained X509Store call from the chained-call fixture | `harness:trust-guard.fail-snapshot-chained-call` | [red](0004c-upstream-trust-socks-proxy/mutations/r3fix-snapshot-chained-call.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/r3fix-snapshot-chained-call.green.txt) | red |
| `r3fix-snapshot-three-args` | `.harness/fixtures/trust-guard/fail-snapshot-three-args/tests/Ghcp.HostTests/Platform/TrustStoreSnapshot.cs:9` — replace the three-argument store constructor with the allowlisted two-argument form | `harness:trust-guard.fail-snapshot-three-args` | [red](0004c-upstream-trust-socks-proxy/mutations/r3fix-snapshot-three-args.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/r3fix-snapshot-three-args.green.txt) | red |
| `r3fix-unicode-escape` | `.harness/fixtures/trust-guard/fail-unicode-escape/src/Ghcp/Features/Probe/Probe.cs:9` — write X509Store literally in the unicode-escape fixture | `harness:trust-guard.fail-unicode-escape` | [red](0004c-upstream-trust-socks-proxy/mutations/r3fix-unicode-escape.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/r3fix-unicode-escape.green.txt) | red |
| `r4fix-snapshot-openflag-add` | `.harness/fixtures/trust-guard/fail-snapshot-openflag-add/tests/Ghcp.HostTests/Platform/TrustStoreSnapshot.cs:10` — replace the OpenFlags arithmetic with the allowlisted ReadOnly call | `harness:trust-guard.fail-snapshot-openflag-add` | [red](0004c-upstream-trust-socks-proxy/mutations/r4fix-snapshot-openflag-add.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/r4fix-snapshot-openflag-add.green.txt) | red |
| `r4fix-snapshot-openflag-complement` | `.harness/fixtures/trust-guard/fail-snapshot-openflag-complement/tests/Ghcp.HostTests/Platform/TrustStoreSnapshot.cs:10` — replace the complemented OpenFlags with the allowlisted ReadOnly call | `harness:trust-guard.fail-snapshot-openflag-complement` | [red](0004c-upstream-trust-socks-proxy/mutations/r4fix-snapshot-openflag-complement.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/r4fix-snapshot-openflag-complement.green.txt) | red |
| `r4fix-snapshot-method-group` | `.harness/fixtures/trust-guard/fail-snapshot-method-group/tests/Ghcp.HostTests/Platform/TrustStoreSnapshot.cs:11` — replace the store.Add method group with certificate.Dispose in the fixture | `harness:trust-guard.fail-snapshot-method-group` | [red](0004c-upstream-trust-socks-proxy/mutations/r4fix-snapshot-method-group.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/r4fix-snapshot-method-group.green.txt) | red |
| `r4fix-snapshot-store-alias` | `.harness/fixtures/trust-guard/fail-snapshot-store-alias/tests/Ghcp.HostTests/Platform/TrustStoreSnapshot.cs:10` — remove the store alias from the store-alias fixture | `harness:trust-guard.fail-snapshot-store-alias` | [red](0004c-upstream-trust-socks-proxy/mutations/r4fix-snapshot-store-alias.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/r4fix-snapshot-store-alias.green.txt) | red |
| `r4fix-snapshot-multiline-ctor` | `.harness/TrustGuard.fs:105` — disable the snapshot-allowlist reporting branch in TrustGuard.fs | `harness:trust-guard.fail-snapshot-multiline-ctor` | [red](0004c-upstream-trust-socks-proxy/mutations/r4fix-snapshot-multiline-ctor.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/r4fix-snapshot-multiline-ctor.green.txt) | red |
| `r4fix-unicode-escape-tests` | `.harness/fixtures/trust-guard/fail-unicode-escape-tests/tests/Ghcp.CodecTests/Probe.cs:6` — write X509Store literally in the unicode-escape-tests fixture | `harness:trust-guard.fail-unicode-escape-tests` | [red](0004c-upstream-trust-socks-proxy/mutations/r4fix-unicode-escape-tests.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/r4fix-unicode-escape-tests.green.txt) | red |
| `r5fix-snapshot-interpolated-hole` | `.harness/fixtures/trust-guard/fail-snapshot-interpolated-hole/tests/Ghcp.HostTests/Platform/TrustStoreSnapshot.cs:9` — replace the interpolation-hole expression with a plain string literal | `harness:trust-guard.fail-snapshot-interpolated-hole` | [red](0004c-upstream-trust-socks-proxy/mutations/r5fix-snapshot-interpolated-hole.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/r5fix-snapshot-interpolated-hole.green.txt) | red |
| `r5fix-snapshot-verbatim-hole` | `.harness/fixtures/trust-guard/fail-snapshot-verbatim-hole/tests/Ghcp.HostTests/Platform/TrustStoreSnapshot.cs:9` — replace the verbatim interpolation-hole expression with a plain string literal | `harness:trust-guard.fail-snapshot-verbatim-hole` | [red](0004c-upstream-trust-socks-proxy/mutations/r5fix-snapshot-verbatim-hole.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/r5fix-snapshot-verbatim-hole.green.txt) | red |
| `r5fix-snapshot-raw-hole` | `.harness/fixtures/trust-guard/fail-snapshot-raw-hole/tests/Ghcp.HostTests/Platform/TrustStoreSnapshot.cs:9` — replace the raw interpolation-hole expression with a plain string literal | `harness:trust-guard.fail-snapshot-raw-hole` | [red](0004c-upstream-trust-socks-proxy/mutations/r5fix-snapshot-raw-hole.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/r5fix-snapshot-raw-hole.green.txt) | red |
| `r5fix-unicode-escape-hole` | `.harness/fixtures/trust-guard/fail-unicode-escape-hole/src/Ghcp/Features/Probe/Probe.cs:9` — write X509Store literally inside the interpolation hole | `harness:trust-guard.fail-unicode-escape-hole` | [red](0004c-upstream-trust-socks-proxy/mutations/r5fix-unicode-escape-hole.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/r5fix-unicode-escape-hole.green.txt) | red |
| `r5fix-shadow-openflags` | `.harness/fixtures/trust-guard/fail-shadow-openflags/src/Ghcp/Features/Probe/OpenFlags.cs:3` — rename the fixture class OpenFlags to ProbeFlags | `harness:trust-guard.fail-shadow-openflags` | [red](0004c-upstream-trust-socks-proxy/mutations/r5fix-shadow-openflags.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/r5fix-shadow-openflags.green.txt) | red |
| `r5fix-extension-open` | `.harness/fixtures/trust-guard/fail-extension-open/src/Ghcp/Features/Probe/Probe.cs:5` — remove this from the fixture Open method | `harness:trust-guard.fail-extension-open` | [red](0004c-upstream-trust-socks-proxy/mutations/r5fix-extension-open.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/r5fix-extension-open.green.txt) | red |
| `r6fix-verbatim-quote-lexer` | `.harness/CSharpDeclarations.fs:367` — revert the verbatim-string guard so triple quotes take the raw-string branch | `harness:lexer.verbatim-quote-literal` | [red](0004c-upstream-trust-socks-proxy/mutations/r6fix-verbatim-quote-lexer.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/r6fix-verbatim-quote-lexer.green.txt) | red |
| `r6fix-verbatim-quote-platform-guard` | `.harness/fixtures/platform-guard/fail-os-check/src/Ghcp/Features/ChatCompletions/ChatCompletionsHandler.cs:7` — remove OperatingSystem.IsWindows from the platform-guard fail-os-check fixture | `harness:platform-guard.fail-os-check` | [red](0004c-upstream-trust-socks-proxy/mutations/r6fix-verbatim-quote-platform-guard.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/r6fix-verbatim-quote-platform-guard.green.txt) | red |
| `r6fix-verbatim-quote-platform-blind` | `.harness/CSharpDeclarations.fs:367` — revert the verbatim-string guard so code-only guards misparse verbatim quotes | `harness:trust-guard.fail-unicode-escape-verbatim-quote` | [red](0004c-upstream-trust-socks-proxy/mutations/r6fix-verbatim-quote-platform-blind.red.txt) | [green](0004c-upstream-trust-socks-proxy/mutations/r6fix-verbatim-quote-platform-blind.green.txt) | red |

## Gates (final worktree)

All runs used process-local `NuGetAudit=false`, `DOTNET_CLI_TELEMETRY_OPTOUT=1` and
`TESTINGPLATFORM_TELEMETRY_OPTOUT=1`. The judged full gate command was exactly:

`CI=false NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx gate`

| Command | Exit | Observed result |
|---|---:|---|
| `CI=false NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx gate` | 0 | `GATE: PASS`, 21 passed / 0 failed / 0 skipped; 0 guard findings across 14 guards (`trust-guard` 0 findings / 307 C# files; `evidence-guard` 0 findings, evidence base `fa6bfe1` (source `origin/main`), 3 canonical tables, 165 red rows, 0 fallback; `loc-guard` 0 findings / 348 source files); JIT codec 341 / host 316, 0 failed; AOT codec 341/0 failed (33.13 MB); `test-egress` 30 cases; smoke 22 checks; `self-test` 307 guard cases |
| `dotnet fsi build.fsx evidence-guard` | 0 | `EVIDENCE-GUARD: PASS`, 0 findings; evidence base `fa6bfe1` (`origin/main`), 3 canonical tables, 165 red rows, `INFO 0 rows accepted via HEAD-line fallback` |
| `dotnet fsi build.fsx loc-guard` | 0 | `LOC-GUARD: PASS`, 0 findings, 348 source files (`.harness/SelfTest.fs` ratcheted at 883 lines) |
| `NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx test --filter "/*/*/UpstreamTrust*/*"` | 0 | codec 34, host 20, 0 failed (54) |
| `NuGetAudit=false DOTNET_CLI_TELEMETRY_OPTOUT=1 TESTINGPLATFORM_TELEMETRY_OPTOUT=1 dotnet fsi build.fsx test --filter "/*/*/Socks5*/*"` | 0 | codec 16, host 14, 0 failed (30) |

The full gate is judged with `CI=false` because this host's ambient environment sets `CI=true`
while the pinned .NET 10 SDK 10.0.405 (`<Compile ... net10.0>` target pack) is not installed on the
workstation (SDK 11.0.101 and ref pack 10.0.16 are present). Without `CI=false`, the host-only
`harness-compile` precheck exits 1; every other check, including all tests and smoke, passes. The
CI workflow installs the pinned SDK, so CI runs the same gate with CI's own environment. The final
pushed-head win-x64/linux-x64/osx-arm64 CI run (including per-RID JIT/AOT counts, bundle-shape rows,
and smoke output) is external to this worktree because pushing is prohibited here.
