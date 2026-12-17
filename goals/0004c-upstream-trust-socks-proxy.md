# 0004c - Upstream trust anchors and SOCKS5 environment proxy

Status: Done (2026-12-18, PR #12); was Ready
Prerequisite: [0004](0004-config-catalog-operator-routes.md) accepted. Authored stacked on the 0004 branch
(operator guidance `briefs/stacked-goal-guidance.md`). Before merge it is rebased onto `main` after 0004 merges, and
onto Goal 0002b (harness egress guard) once 0002b merges. The operator split this goal out of 0004 at the
pre-agreed cut line (0004 "Failure control", operator decision 2026-12-16). Both clauses and their proof rows moved
whole.
Consumers: [0004b](0004b-editor-version-check-usage.md) (editor-version client trust) and
[0019a](0019a-m365-broker-msalruntime.md) (`nuget` download client trust) reuse the trust seam built here. Neither
may build its own `SocketsHttpHandler`.
Design: [security](../docs/design/security.md) ("Upstream proxy and overrides"),
[aot-and-dependencies](../docs/design/aot-and-dependencies.md) (".NET practices", HTTP client),
[slice-map](../docs/design/slice-map.md), [harness-and-ci](../docs/design/harness-and-ci.md) (`mock`, smoke).
Parity rows: `start --proxy-env` / `GHCP_USE_ENV_PROXY=1` (SOCKS5 part); the `config.json` row (`extraCaCertsPath`);
delta `proxy-env-strict`.
Reference (ghc-proxy v0.12.6, `a2ace26`, Node baseline, undici 7.30.1 from its `node_modules`):
- `src/cli/proxy.ts:5-79` (per-URL dispatcher; `:41` `new ProxyAgent(proxyUrl)`; `:55-57` direct fallback);
- `src/start.ts:159-161` (`--proxy-env` only in `start`);
- `node_modules/undici/lib/dispatcher/proxy-agent.js:127` (HTTP user info is percent-decoded into `Basic`),
  `:137-147` (`socks5:` and `socks:` go to `Socks5ProxyAgent`), `:143-144` (passes the **raw, still-encoded**
  `URL.username`/`URL.password` as `opts.username`/`opts.password`);
- `node_modules/undici/lib/dispatcher/socks5-proxy-agent.js:50-51` (only `socks5:`/`socks:`), `:61-62` (prefers
  `options.username`/`options.password`, so the `decodeURIComponent` fallback never runs on the `ProxyAgent` path:
  SOCKS5 user info is sent **encoded**; review probe P-B, 2026-12-17), `:80` (default port 1080);
- `node_modules/undici/lib/core/socks5-client.js:83-87` (offers username/password only when **both** are
  non-empty, always also offers no-auth), `:232-233` (user or password over 255 bytes throws);
- `node_modules/undici/lib/core/socks5-utils.js:12-35` (IPv4 and IPv6 literals use ATYP 1/4, everything else
  ATYP 3, so names resolve at the proxy);
- `node_modules/undici/lib/core/util.js:185` (`socks4:`, `socks5h:` and other schemes throw `Invalid URL protocol`).

ghc-proxy has no extra-CA option of its own, but it runs under Node (`package.json` `bin` -> `dist/main.mjs`), and
Node applies `NODE_EXTRA_CA_CERTS` process-wide, undici included (Bun honors it too, `performance.md:190`). So
ghc-proxy effectively honors `NODE_EXTRA_CA_CERTS`. Node v26.15.0, probed 2026-12-16 on the Windows host: with a
missing file, Node prints `Warning: Ignoring extra certs from ..., load failed` and runs anyway. ghcp reads only
its own `GHCP_EXTRA_CA_CERTS` / `extraCaCertsPath` (delta `node-extra-ca-env`), and these fail closed (delta
`extra-ca-strict`). The base root set also differs: Node trusts its bundled Mozilla roots plus the extras (unless
`--use-system-ca`), while ghcp trusts the OS store plus the extras. Only the "plus extras" part is parity.

## Why

Corporate networks that intercept TLS or allow egress only through SOCKS5 must be able to run ghcp:

- **Trust.** A PEM bundle adds trust anchors to every upstream TLS connection. The OS roots stay trusted, and
  validation is never weakened (the base root set differs from Node's, see above).
- **SOCKS5.** `UpstreamProxyMode=Environment` accepts `socks5://` and `socks://` like undici's `ProxyAgent`.
  Goal 0004 shipped `http`/`https` and refuses SOCKS at startup. This goal replaces that refusal.

## Scope

### Upstream trust (`extraCaCertsPath`)

- **Source and precedence.** Env `GHCP_EXTRA_CA_CERTS` > `config.json` `extraCaCertsPath` > none. There is no CLI
  flag. An empty env value counts as unset (0004 rule). The key is ghcp-only, `NODE_EXTRA_CA_CERTS` is never read,
  and it becomes a consumed registry key: 0004's pending-key entry (owner 0004c) and the
  `GHCP_EXTRA_CA_CERTS is not applied yet` warning are removed. `--verbose` prints one line with the path and its
  source.
- **Validation of the value.** One rule set, applied in `start` and `auth` before any network call (0004b adds
  `check-usage`):
  - In the file, a non-string value or `""` is an ordinary invalid field under 0004's resilience rules: one warning,
    and the key falls back to none.
  - The chosen value (from env or file) must be an absolute path to a readable regular file. It must contain at least
    one PEM `CERTIFICATE` block, and every `CERTIFICATE` block must decode. Other PEM labels (a private key, for
    example) are ignored and never echoed. Otherwise ghcp exits 1 with
    `ghcp: <GHCP_EXTRA_CA_CERTS|config.json extraCaCertsPath> <reason>`. The reason is one of `is not an absolute
    path`, `cannot be read`, `contains no certificate` or `contains an invalid certificate`. The message names the key
    or variable and the path, never the file content. A bad value is never ignored and never falls back.
  - The bundle is read once per process, with no reload, and is capped at 1 MiB. A larger file exits 1
    (`is larger than 1 MiB`).
- **Validation of the connection.** `UpstreamTrustAnchors` attaches a `RemoteCertificateValidationCallback` to the
  shared upstream handler:
  - `SslPolicyErrors.None`: accept. The platform's validation with system roots already passed.
  - Exactly `RemoteCertificateChainErrors`, with anchors configured: rebuild from `chain.ChainPolicy.Clone()`, the
    policy the platform just used. It carries the serverAuth `ApplicationPolicy`, the handler's `RevocationMode` and
    `RevocationFlag`, `DisableCertificateDownloads`, and the peer's intermediates in `ExtraStore`. Change only
    `TrustMode = X509ChainTrustMode.CustomRootTrust` and `CustomTrustStore = anchors`. Never touch
    `VerificationFlags`, `ApplicationPolicy`, `CertificatePolicy`, `RevocationMode`, `RevocationFlag`,
    `VerificationTime` or `DisableCertificateDownloads`. Accept only if `Build(leaf)` returns true. Dispose the
    rebuilt `X509Chain` and every `ChainElements[i].Certificate` it created, on both outcomes.
  - **Bundle shapes (pinned, identical on all three tier-1 RIDs).**
    - An anchor is any bundle certificate, used as the chain's terminal trust point only when the chain built from
      the leaf ends at it. A bundle holding only an intermediate I (signed by an untrusted root A) does **not** make
      a chain `leaf -> I -> A` valid: rejected. Node also rejects it (OpenSSL without `X509_V_FLAG_PARTIAL_CHAIN`).
    - Every shape below is pinned. I is signed by A, and the test certificates carry no AIA, so a missing I cannot
      be fetched. The outcomes are review probe P-C (Windows, 2026-12-17).

      | Leaf issued by | Bundle | Server sends | Outcome |
      |---|---|---|---|
      | A | {A} | leaf alone | accept |
      | I | {I} | leaf + I | **reject** (partial chain) |
      | I | {A} | leaf + I | accept |
      | I | {A, I} | leaf + I | accept |
      | I | {A, I} | leaf alone | accept (I comes from the bundle) |
      | I | {A} | leaf alone | **reject** (no source of I) |
      | self-signed leaf | {leaf} | leaf alone | accept, if name, validity and EKU pass |

    - These shapes are exercised only in the in-memory decision CodecTests, never over real TLS (see the
      trust-store rule).
    - If a tier-1 RID gives a different result for any of these shapes, stop and propose a delta. Never ship
      per-OS trust semantics and never add OS-specific code to force agreement.
  - Anything else, including a name mismatch or a missing certificate, and any chain error when no anchors are
    configured: reject.
  - `SslOptions.CertificateChainPolicy` stays null. A custom-root policy alone would drop the system roots.
  - With no anchors configured, the callback is not installed at all, which is the 0004 behavior.
- **Coverage.** The anchors apply to every named upstream client: `github` and `copilot` now, `editor-version`
  (0004b) and `nuget` (0019a) later. They apply on every path to the origin: direct, an HTTP `CONNECT` tunnel and a
  SOCKS5 tunnel. All named clients get their primary handler from one factory, `CopilotHttpClientSetup` in
  `UpstreamDispatch` (renaming it is allowed, but there is one file). Two checks enforce this:
  - **Mechanical guard.** Only that file may construct `SocketsHttpHandler` or `HttpClientHandler`, or call
    `AddHttpClient(`; see "Done when" 1. The three registration points (`StartCommand.cs:200` bootstrap,
    `GhcpApplication.cs:43-52`, `AuthCommand.cs:124`) all call the factory.
  - **Installation point.** `CopilotHttpClientSetup` installs the callback only by calling
    `UpstreamTrustAnchors.Apply(SocketsHttpHandler)`. Only `UpstreamTrustAnchors.cs` names
    `RemoteCertificateValidationCallback`, so the two allowlists in "Done when" 1 do not overlap.
  - **Wiring test.** On the production path (`primaryHandlerFactory` null), for each of the three registration
    points, every client name that `src` passes to `CreateClient(...)` resolves to a primary handler that carries
    the callback when anchors are set, and none otherwise. The test scans the `src` tree for `CreateClient(` call
    sites. The call sites today are `UpstreamDispatcher.cs:74,129`, `CopilotTokenExchanger.cs:35` and
    `GitHubDeviceFlowClient.cs:48,115,254`.
    - Resolution rule: each argument must be `CopilotHttpClientSetup.<Name>`, a `const string` on the factory
      type, and is resolved to its value by reflection on that name.
    - Any other argument fails the test, whether it is a literal, a local or another type's member.
    - The scan must find **>= 2** distinct names (today `github` and `copilot`), so an empty scan cannot pass.
  - A proxy's own TLS hop (`https://` proxy) is probed and recorded but not required. See "Out of scope".
- **Fail closed.** A rejected chain surfaces as 0004's existing upstream-failure path: exit 1 at startup for the
  exchange or catalog, and the parity status-table envelope at request time. Neither path logs certificate bytes.

### SOCKS5 environment proxy (`UpstreamProxyMode=Environment`)

- **Schemes.** `socks5` and `socks` (case-insensitive) select SOCKS5 and are handed to `SocketsHttpHandler` as
  `socks5://host:port`. A missing port becomes 1080 (`socks5-proxy-agent.js:80`). Scheme handling stays undici's:
  `http`/`https` are HTTP proxies (0004), and anything else, including `socks4`, `socks4a` and `socks5h`, exits 1
  naming the variable. .NET supports `socks4` but undici does not, so it is refused.
- **Selection.** The same `getProxyForUrl` from 0004 applies (lowercase over uppercase, `<scheme>_proxy` then
  `all_proxy`, `NO_PROXY`), so a SOCKS value works in any of those variables.
- **Credentials.**
  - User info is percent-decoded into a SOCKS5 username and password (RFC 1929), as undici does for HTTP `Basic`
    (`proxy-agent.js:127`). undici's SOCKS path sends the encoded form (`proxy-agent.js:143-144`,
    `socks5-proxy-agent.js:61-62`, probe P-B). ghcp keeps decoding, recorded as delta `socks-userinfo-decoded`.
  - A credential is registered only when **both** decoded parts are non-empty (`socks5-client.js:83-87`).
    `socks5://u@h` registers no credential and offers no-auth only.
  - The 255-byte limit is checked on the **decoded** UTF-8 form, the bytes actually sent. A longer username or
    password exits 1 at startup naming the variable. undici checks the encoded form per request
    (`socks5-client.js:232-233`). Both differences go in `socks-userinfo-decoded`.
- **Addressing.** IP literals are sent as ATYP 1/4 and names as ATYP 3, as .NET and undici both do. The handshake
  probe records what .NET sends.
- **No fallback.** A refused handshake, a failed authentication or a non-success reply fails that request. It never
  connects direct.
- **User info is never printed.** This covers startup errors, the `--verbose` dump (0004's masking), debug or trace
  logs of proxy selection, and exception messages that reach the console.

### Mock and harness

- `mock --connect-proxy <p>` keeps a single port. The first byte `0x05` selects SOCKS5. Anything else is 0004's
  HTTP `CONNECT`/absolute-form path, unchanged. SOCKS5 behavior:
  - It accepts method 0 (no auth) and method 2 (RFC 1929), and ATYP 1, 3 and 4.
  - It appends `{method:"SOCKS5", authority, socksUser, socksPassword}` to the same JSONL log. These are fake test
    credentials, read only by assertions.
  - It relays only when the destination is literally `127.0.0.1`, `::1` or `localhost` (case-insensitive). An ATYP 3
    name is compared as a string and never resolved. `localhost` relays to `127.0.0.1` explicitly, because Kestrel
    binds IPv4 only. Any other destination is logged and answered with reply `0x02` (not allowed), with no outbound
    connect. A relay counter, incremented only on the loopback branch, is exposed for tests.
  - The protocol split peeks one byte and replays it (the existing single-byte reader in `MockConnectProxy.cs`). A
    client that sends nothing for 5 s is closed, so no test hangs past its `[Timeout(10_000)]`.
  - `--socks-require-auth <user:pass>` answers `0xFF` to a greeting without method 2 and fails a wrong pair with
    status `0x01`.
  - The stub may grow past 400 lines. If so, split it into `MockSocks5Session.cs`, one type per file.
- `mock --tls-port <p> --tls-dir <dir>` adds an HTTPS listener on loopback for the same mock app. At startup it
  generates, in memory:
  - a throwaway root CA A;
  - a leaf signed by A for `IP:127.0.0.1` and `DNS:localhost`, valid for 30 days, with EKU serverAuth;
  - a second root CA B.
  It writes only the public `ca-a.pem` and `ca-b.pem` to `<dir>`. Kestrel gets the leaf through an in-memory PKCS#12
  round-trip, because macOS cannot use ephemeral keys.
- **One certificate generator.** `TestCertificateAuthority` lives in a Kestrel-free source file,
  `tools/Ghcp.MockUpstream/Certificates/TestCertificateAuthority.cs`. It uses BCL `CertificateRequest` only. The mock
  compiles it, and `Ghcp.CodecTests` and `Ghcp.HostTests` include the same file with
  `<Compile Include="..." Link="...">`. That keeps CodecTests free of ASP.NET and TestHost references and AOT-clean.
  It builds every certificate the rows need:
  - roots A and B, and intermediate I signed by A;
  - leaves from A, from B and from I;
  - a `DNS:other.test`-only leaf from A, and an expired leaf from A;
  - a clientAuth-only leaf from A, and a no-CDP leaf from A;
  - a self-signed serverAuth leaf for `127.0.0.1`.
- **Trust-store rule (binding).**
  - No product, test or mock code writes to any OS certificate store or keychain, imports into one, or edits OS trust
    settings. The only exception is a read-only snapshot, described below.
  - Real-TLS servers (the mock's `--tls-port`, Kestrel in HostTests, and smoke) serve **the leaf only, never
    intermediates**:
    - The PKCS#12 given to Kestrel holds the leaf and its key only.
    - Never pass an intermediate collection to `SslStreamCertificateContext.Create`, never set Kestrel's
      `ServerCertificateChain`, and never load a PEM chain into Kestrel.
    - Reason: on Windows, a server context whose intermediates the OS cannot chain makes the BCL open
      `CurrentUser\CA` (LocalMachine first) `ReadWrite` and add them (`SslStreamCertificateContext.Windows.cs`;
      review probe P-C, 2026-12-17). That mutates developer and CI stores, and stale same-subject intermediates then
      poison later chain builds across tests and runs.
  - **Windows store guard.** `tests/Ghcp.HostTests/Platform/TrustStoreSnapshot.cs` opens `CurrentUser\CA`,
    `CurrentUser\Root`, `LocalMachine\CA` and `LocalMachine\Root` with `OpenFlags.ReadOnly` only, and records
    each store's thumbprint set. It is the only OS check in the file.
  - The class hooks of `UpstreamTrustTlsTests` and `Socks5HandshakeTests` (TUnit `[Before(Class)]`/`[After(Class)]`)
    take a snapshot before and after. On Windows they fail the class if any of the four sets changed. On other OSes
    the snapshot is empty and the assertion is trivially true. That is recorded, not skipped, because the BCL write
    path is Windows-only.
  - The proof is the greps in "Done when" 1 plus this guard.

## Done when

1. **Observable pass conditions.**
   - `dotnet fsi build.fsx gate --json` exits 0 on the implementation host. Every group is `pass`, and the
     `guards` group (`naming-guard`, `slice-deps-guard`, `platform-guard`, `loc-guard`, `secret-log-guard` and, after
     the 0002b rebase, its egress guard) reports 0 findings.
   - PR CI is green on the final pushed head for all three tier-1 jobs (win-x64, linux-x64, osx-arm64). Each job runs
     `test`, `test --aot` and `smoke`. Marking the goal Done before that run is green is a failure.
   - `test --aot`: the JIT and AOT CodecTests counts are equal on every tier-1 RID (CI logs). The PEM loader, the
     chain-rebuild decision (a callback driven with in-memory certificates and every `SslPolicyErrors` value) and the
     SOCKS scheme table are CodecTests, so they run NativeAOT on every RID.
   - Test classes are named so the filters count them:
     - `UpstreamTrustAnchorsLoaderTests` and `UpstreamTrustDecisionTests` (CodecTests);
     - `UpstreamTrustWiringTests` and `UpstreamTrustTlsTests`, the latter covering the real-TLS and tunnel rows
       (HostTests; the wiring test reads the `src` tree from the repo root);
     - `Socks5ProxyParseTests` (CodecTests);
     - `Socks5HandshakeTests` and `Socks5StubTests` (HostTests).
     `dotnet fsi build.fsx test --filter "/*/*/UpstreamTrust*/*"` exits 0 with **>= 44** tests passed, and
     `... --filter "/*/*/Socks5*/*"` exits 0 with **>= 24**. These are the input counts of the rows below
     (trust: loader 10, decision 17, wiring 6 = 3 registration points x anchors on/off, real TLS 9, tunnels 2;
     SOCKS: parse 13, handshake 6, stub 5). The
     evidence records the counts per project.
   - `smoke` on every tier-1 RID reports two new passed cases. Each uses published AOT binaries, a temp `GHCP_HOME`
     and only loopback:
     - `Goal 0004c extra CA`. The mock runs with `--tls-port`, and `githubApiBaseUrl` plus the exchange's
       `endpoints.api` point at `https://127.0.0.1:<tls>`. With `GHCP_EXTRA_CA_CERTS=<dir>/ca-a.pem`, chat S1 returns
       200. Unset, `start` exits 1 within 30 s. Set to `ca-b.pem`, it exits 1.
     - `Goal 0004c SOCKS5`. `GHCP_USE_ENV_PROXY=1` with `ALL_PROXY=socks5://u:p@127.0.0.1:<connect-proxy>`: S1
       returns 200, the proxy log holds a `SOCKS5` entry for the mock authority with `socksUser` `u`, and the
       captured stdout and stderr do not contain `u:p`.
   - Ban greps, each printing 0 lines:
     - `git grep -nE "X509Store|DangerousAcceptAnyServerCertificateValidator|ServerCertificateCustomValidationCallback|SslCertificateTrust|AllowUnknownCertificateAuthority|CertificateChainPolicy[[:space:]]*\??=|ServerCertificateChain|SslStreamCertificateContext\.Create\([^)]*," -- src tools tests ":(exclude)tests/Ghcp.HostTests/Platform/TrustStoreSnapshot.cs"`;
     - `git grep -nE "X509VerificationFlags\." -- src`. This one is `src` only, so tests may assert
       `VerificationFlags == X509VerificationFlags.NoFlag`;
     - The snapshot rules are enforced by `trust-guard` as an exact-line allowlist: in
       `tests/Ghcp.HostTests/Platform/TrustStoreSnapshot.cs`, every code line (comments and string/char
       literal text are blanked before matching; interpolation holes in `$"..."`, `@$"..."`/`$@"..."`
       and raw `$"""..."""` / `$$"""..."""` strings are lexed as code) that contains `X509Store`,
       `OpenFlags` or the identifier `store` must, after trimming, be exactly one of
       `using var store = new X509Store(name, location);`, `store.Open(OpenFlags.ReadOnly);` or
       `foreach (X509Certificate2 certificate in store.Certificates)`. Any other store-shaped line
       fails, so arithmetic or complemented flags, casts, `Enum.Parse`, aliases, method groups, other
       receivers and split three-argument constructors are rejected. In every scanned file under
       `src`, `tools` and `tests`, `trust-guard` also bans `\uXXXX`/`\UXXXXXXXX` escapes in code,
       including inside interpolation holes (identifier obfuscation), while literal text stays legal,
       and bans declaring a type named `OpenFlags`, `X509Store`, `StoreName` or `StoreLocation` or an
       extension method named `Open` (`TRUST.shadow-trust-type`). An additional ban grep
       `git grep -nE "OpenFlags\.(ReadWrite|MaxAllowed)|\(OpenFlags\)|new X509Store\([^)]*,[^)]*,|\.(Add|AddRange|Remove|RemoveRange|Import)\(" -- tests/Ghcp.HostTests/Platform/TrustStoreSnapshot.cs | grep -vE "thumbprints\.Add\(|result\._testCertificates\.Add\("`
       prints 0 lines.
     - **Scope (operator decision, round 5).** `trust-guard` is a lint against accidental or obvious
       OS-store writes and trust bypasses by authors. It is not a sandbox against deliberate
       multi-file obfuscation (reflection, shadow types, string-built type names); those are caught by
       the mandatory Opus review. The shadow-type declaration ban is cheap hardening of the obvious
       case, not a sandboxing claim.
   - On win-x64, locally and in CI, the `TrustStoreSnapshot` assertions pass. The evidence records the four
     thumbprint-set counts before and after.
   - Allowlist greps (each prints exactly the listed files, nothing else):
     - `git grep -lE "RemoteCertificateValidationCallback" -- src` prints only
       `src/Ghcp/Features/UpstreamDispatch/UpstreamTrustAnchors.cs`. The factory calls
       `UpstreamTrustAnchors.Apply` and never names the callback;
     - `git grep -lE "new (SocketsHttpHandler|HttpClientHandler)|AddHttpClient\(" -- src` prints only
       `src/Ghcp/Features/UpstreamDispatch/CopilotHttpClientSetup.cs`.
     (`tools/` and `tests/` may build their own handlers. They are not upstream clients.)
   - Zero IL2xxx/IL3xxx warnings. No new package. The X.509, PEM and SOCKS code all comes from the BCL.
   - Every test uses `[Timeout(10_000)]` or less. No test sleeps or calls `Task.Delay`. X.509 time validity is
     exercised with certificates whose `notAfter` is in the past, never by moving a clock.
   - **Test quality (binding).**
     - Each proof test exists, passes, drives product code (`StartCommand.RunAsync`/`AuthCommand.RunAsync`, the
       real factory-built handler, or the real loader), and fails under its mutation.
     - The inputs listed are minimums: every branch the implementation adds gets a row.
     - TLS and SOCKS tests use real loopback sockets: Kestrel on port 0 and the mock stub. `TestServer` bypasses
       `SocketsHttpHandler`, so it is not enough.
     - Every real-socket test also carries 0004's `OutboundGuard` `ConnectCallback`. Because a proxy is configured,
       the guard sees the proxy endpoint, and the stub enforces loopback for the tunneled authority.

   | Area | Proof tests (inputs) | Mutation each must catch |
   |---|---|---|
   | Trust: loader (CodecTests) | a bundle of 2 certificates; a cert plus a private key block (key ignored, not echoed); a key-only PEM; empty file; a DER file; a truncated `CERTIFICATE` block; a missing path; a directory; a relative path; a file over 1 MiB. Each failure exits 1 naming the env variable or the file key | missing path ignored; zero-cert bundle accepted; relative path resolved against cwd; content echoed |
   | Trust: decision (CodecTests; the input chain policy is a serverAuth `ApplicationPolicy` with `RevocationMode.NoCheck`, as the handler supplies) | `None` is accepted with no anchors consulted; chain error with the leaf from A and anchors {A} is accepted; chain error with the leaf from B and anchors {A} is rejected; `RemoteCertificateNameMismatch` (alone and combined with chain errors) is rejected even with anchors {A}; `RemoteCertificateNotAvailable` is rejected; an expired leaf from A is rejected; a clientAuth-only leaf from A is rejected; a no-CDP leaf from A is accepted; bundle shapes per the pinned table: {I} + (leaf from I, I) rejected, {A} + (leaf from I, I) accepted, {A, I} + (leaf from I, I) accepted, {A, I} + leaf from I alone accepted, {A} + leaf from I alone rejected, self-signed leaf in the bundle accepted (leaf from A alone with {A} is the second input above); with no anchors, a chain error is rejected; the rebuilt chain is disposed (a counting wrapper) | callback returns true (validation disabled); any error accepted once anchors exist (custom roots replacing the policy for every error); `AllowUnknownCertificateAuthority` in the rebuild; `IgnoreNotTimeValid` in the rebuild; fresh `X509ChainPolicy` instead of the clone (`ApplicationPolicy` dropped); `RevocationMode = Online` set on the rebuild; partial-chain acceptance of an intermediate anchor |
   | Trust: wiring | for the `start` bootstrap, `GhcpApplication` and `auth` service collections, with `primaryHandlerFactory` null: every name found at a `CreateClient(` call site in `src` (scanned by the test, each argument resolved as a `CopilotHttpClientSetup` `const string`, any other argument failing; >= 2 distinct names) resolves to a primary handler that has the callback when anchors are set and none otherwise, `SslOptions.CertificateChainPolicy` is null, and `SslOptions.CertificateRevocationCheckMode` is `NoCheck` | anchors wired into `copilot` only; the `auth` registration built without anchors; `CertificateChainPolicy` set to a custom root store |
   | Trust: real TLS (HostTests) | Kestrel on `https://127.0.0.1:0` with the A leaf as GitHub API and Copilot base. With `GHCP_EXTRA_CA_CERTS=ca-a.pem`, `start` completes the exchange and catalog and serves S1. Unset: exit 1, and stderr names a TLS/certificate failure without certificate bytes. With `ca-b.pem`: exit 1. The `DNS:other.test` leaf from A: exit 1. `NODE_EXTRA_CA_CERTS=ca-a.pem` alone: exit 1. `extraCaCertsPath` in the file alone: succeeds. Env `ca-b.pem` over file `ca-a.pem`: exit 1 (env wins). `auth` against an HTTPS device-flow mock with `ca-a.pem` succeeds, and without it exits 1 | env and file order swapped; `NODE_EXTRA_CA_CERTS` read; trust skipped in `auth`; pending-key warning left in place |
   | Trust through tunnels (HostTests) | A-leaf Kestrel reached through the `CONNECT` stub (`HTTPS_PROXY`) and through the SOCKS5 stub (`ALL_PROXY=socks5://`) with `ca-a.pem`: S1 is 200 and the stub log holds the TLS authority | trust attached to the direct path only |
   | SOCKS: parse (CodecTests) | `socks5://h:1` and `SOCKS://h:1` give `socks5://h:1` on the built proxy; `socks5://h` gives port 1080; `socks5://u:p@h:1` gives credential `u`/`p`; `socks5://%75:%70@h:1` decodes to `u`/`p` (delta `socks-userinfo-decoded`); `socks5://u@h:1` and `socks5://:p@h:1` give no credential; a decoded 256-byte user exits 1, while a 255-byte decoded user written with percent escapes (encoded form over 255) is accepted; `socks4://u:p@h:1`, `socks4a://h:1` and `socks5h://h:1` exit 1 naming the variable with no `u:p` in the message; `NO_PROXY` bypasses a SOCKS `ALL_PROXY` | SOCKS refused (0004 refusal restored); `socks` not mapped to `socks5`; `socks4` accepted; default port removed; credential kept for user-only; length check removed; user info echoed |
   | SOCKS: real handshake (HostTests) | `ALL_PROXY=socks5://127.0.0.1:<stub>`: exchange, catalog and S1 go through the stub (no-auth, log holds the mock authority). `HTTP_PROXY=socks://u:p@...` with `--socks-require-auth u:p`: log `socksUser` `u`, `socksPassword` `p`. A wrong pair or no user info against `--socks-require-auth`: start exits 1 and the mock capture stays empty. A mock base of `http://localhost:<port>` gives log authority `localhost:<port>` (ATYP 3). The stub refusing (reply `0x02`) a request-time call gives the status-table error, with 0 direct requests in the mock capture | credentials lost; silent direct fallback |
   | Mock stub (HostTests) | a raw-socket client sends a SOCKS5 CONNECT to `10.0.0.1:443` and to `example.test:443`: reply `0x02`, both logged, and the relay counter stays 0; an ATYP 3 `localhost` destination relays to `127.0.0.1`; a client silent for 5 s is closed; an HTTP `CONNECT` on the same port still works | test infrastructure, no product mutation; a stub regression fails these rows |
   | Secrets | with every log level and both console streams captured over the SOCKS and trust error paths above, plus `--verbose`, the strings `u:p`, `dTpw` and the fake tokens never appear, and no PEM body (`-----BEGIN`) appears | user info or PEM content logged |

2. **Judging artifact.** `gate --json`, the PR CI run id on the final head and
   `docs/evidence/0004c-upstream-trust-socks-proxy.md`. Mutation logs live in `Q:/repos/ghcp-wt/g0004c-mutation-logs/`.
3. **Failure control.**
   - **Never mutate a system trust store.** If any tier-1 RID can only pass a TLS test by importing into a store or
     keychain, or by trusting the CA through OS settings, stop and report with the attempt's output. Never install,
     never skip the test, never weaken the callback.
   - **Never leave loopback.** No test, mock or smoke step connects to, or resolves, a non-loopback name. A real
     corporate TLS-intercepting proxy or authenticated SOCKS5 proxy is **external**: an optional manual check, never
     required and never in CI.
   - If .NET's SOCKS5 client differs from undici on a pinned behavior (method offer, ATYP, default port, credential
     lookup) beyond the recorded `socks-userinfo-decoded` delta, record a dated probe. Then either match undici in ghcp code or stop and propose a delta. Never silently
     diverge.
   - If `CustomRootTrust` rebuilds behave differently across tier-1 RIDs on a test-leaf detail (for example, macOS
     caps leaf validity), adjust the **test leaf** to the strictest platform and record it. A difference in a pinned
     bundle-shape or EKU outcome is product-visible: stop and propose a delta. Never adjust the decision rule per OS. No OS-specific product code is expected. If some becomes necessary, it goes under `Platform/`, and its
     other-OS mutations are proven by one CI run of a temporary `mut/0004c` branch, deleted afterwards.
   - If the run nears its budget, do not thin the rows. Stop and report what is left. This goal has no further cut
     line.
   - Rebase onto 0002b when it merges. If 0002b's egress guard flags any test here, fix the test, never the guard.
4. **Out of scope.**
   - Everything 0004 shipped (config pipeline, catalog, operator routes, http/https env proxy, banner, drain).
   - Applying trust to the editor-version (0004b) and `nuget` (0019a) clients. Those goals wire their clients through
     this goal's factory and add their own rows.
   - TLS validation of an `https://` proxy's own hop (`proxyTls`). It is probed and recorded only. If .NET's
     callback does not cover it, the evidence says so and the gap goes to the operator as a follow-up. It is not
     fixed here.
   - Client certificates, CRL/OCSP changes, certificate pinning and hot reload of the bundle.
   - SOCKS4/4a, `socks5h`, a SOCKS proxy over TLS, and `GSSAPI` auth (undici supports none of them).
   - `--proxy-env` for `auth` (ghc-proxy wires the env proxy only in `start`, `src/start.ts:159-161`).
   - The 0022 benchmark TLS front. It may reuse `TestCertificateAuthority` later.
5. **Evidence plan** (`docs/evidence/0004c-upstream-trust-socks-proxy.md`).
   - **Mutation-log protocol (owner rule, binding).**
     - One mutation per run, never batched.
     - For each, save the raw red console output to `g0004c-mutation-logs/<id>.txt`. Line 1 is the exact command
       (normally `dotnet fsi build.fsx test --filter <expr>`), line 2 the exact `file:line old -> new`. Save the
       restored green re-run of the same command to `<id>.green.txt`.
     - Each proof row cites its log file and the failing test names **copied from that mutation's own red log**.
     - A mutation without a red log is "not run", never "red". A mutation that fails to compile is not evidence:
       rewrite it to compile.
     - Every mutation in the right-hand column above gets its own id.
   - A key -> test table for `extraCaCertsPath` / `GHCP_EXTRA_CA_CERTS` and for each SOCKS scheme input.
   - JIT/AOT CodecTests counts per RID, and the filtered test counts from "Done when" 1.
   - Smoke output per RID for both new cases, including the proxy-log line and the exit codes.
   - Dated probes, each with the exact command:
     - the Node `NODE_EXTRA_CA_CERTS` missing-file probe;
     - undici `new ProxyAgent(...)` over `socks5`, `socks`, `socks4` and `socks5h` (Node v26.15.0, 2026-12-16:
       `socks5`/`socks` construct, `socks4`/`socks5h` throw `Invalid URL protocol`; re-run on the implementation
       date);
     - the bytes .NET sends in the SOCKS5 greeting and RFC 1929 sub-negotiation, with and without credentials and
       with percent-encoded user info, from the stub log, next to review probe P-B's undici bytes (`[5,2,2,0]`,
       encoded `%75%40`/`%70`);
     - the per-RID outcome of the six bundle-shape inputs (seven table rows, the leaf-from-A row being shared), from the CI logs of all three tier-1 jobs;
     - the `https://` proxy-hop trust observation.
   - Design-doc edits with reasons:
     - `parity-matrix.md`: the env-proxy row becomes Done for SOCKS5; the config row gets `extraCaCertsPath` Done;
       `proxy-env-strict` loses "socks fail until 0004c". Add three deltas:
       - `extra-ca-strict` (none): a bad bundle exits 1, where Node's `NODE_EXTRA_CA_CERTS` warns and continues;
       - `node-extra-ca-env` (none): ghcp reads `GHCP_EXTRA_CA_CERTS` / `extraCaCertsPath` only, never
         `NODE_EXTRA_CA_CERTS`, which ghc-proxy honors through Node or Bun, so a migrating user renames the
         variable. The row also states the base root set: Node trusts its bundled Mozilla roots (unless
         `--use-system-ca`), ghcp the OS store, and both add the extras;
       - `socks-userinfo-decoded` (none): SOCKS5 user info is percent-decoded and the 255-byte limit applies to the
         decoded bytes. undici sends the encoded form (`proxy-agent.js:143-144`, `socks5-proxy-agent.js:61-62`, probe
         P-B) and checks the encoded length.
     - `security.md`: the `extraCaCertsPath` row (absolute path, 1 MiB, `NODE_EXTRA_CA_CERTS` not read), and remove
       "SOCKS5 support lands in 0004c".
     - `aot-and-dependencies.md`: already updated by this refinement (callback over a clone of the platform
       policy). Keep it true to the code.
     - `harness-and-ci.md`: `mock --tls-port/--tls-dir`, the SOCKS5 sniffing on `--connect-proxy`,
       `--socks-require-auth`, and the two smoke cases.
     - `slice-map.md` and `.harness/slice-dependencies.txt`: `UpstreamTrustAnchors` and the shared handler factory
       inside `UpstreamDispatch`. `Any -> UpstreamDispatch` already exists, so a new row is needed only if the loader
       lives elsewhere.
6. **Mergeable alone.** Yes.
   - With neither `GHCP_EXTRA_CA_CERTS` nor `extraCaCertsPath` set, the handler has no callback, and TLS behavior
     equals 0004.
   - With `UpstreamProxyMode=Off` nothing changes. An `http`/`https` proxy value behaves exactly as in 0004.
   - The only newly accepted inputs are `socks5`/`socks` values (previously exit 1) and the trust key (previously a
     pending-key warning). Every 0001-0004 smoke case stays green.
   - Size: about 12 h. Trust loader and decision about 3.5 h, SOCKS mapping about 1.5 h, mock SOCKS5, TLS listener
     and certificate generator about 2.5 h, smoke about 1.5 h, evidence and mutations about 3 h. There are about 35
     mutation ids, each with its own red and green run. Expect overrun there. The rule is still stop and report,
     never thin a row.
