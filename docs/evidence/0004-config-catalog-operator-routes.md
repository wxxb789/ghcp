# Goal 0004 evidence - config pipeline, catalog, operator routes, env proxy, banner and drain

Branch: `feat/0004-config-catalog-operator-routes`, rebased onto `main`; base `51d7b53`, implementation head
`ece3a36` + the uncommitted Goal 0004 tree. Host: Windows 11 (win-x64), .NET SDK 11.0.101; Node v26.15.0.

## Cut line (pre-agreed, exercised)

`extraCaCertsPath` (section, proof row and `security.md` wording) and the SOCKS rows moved whole to
[`goals/0004c-upstream-trust-socks-proxy.md`](../../goals/0004c-upstream-trust-socks-proxy.md) (Ready,
prerequisite 0004). In 0004, `socks5:`, `socks:`, `socks4:` and every other non-`http(s)` proxy scheme fail
startup naming the variable. 0004b's prerequisite now names 0004 **and** 0004c for its editor-client trust
clause and rows. No proof row was thinned.

## Commands and results

| Check | Command | Exit |
|---|---|---|
| Build (Release, warnings as errors) | `NuGetAudit=false dotnet build Ghcp.slnx -c Release` | 0 |
| JIT CodecTests | `NuGetAudit=false dotnet test tests/Ghcp.CodecTests -c Release` | 0, 178/178 |
| JIT HostTests | `NuGetAudit=false dotnet test tests/Ghcp.HostTests -c Release` | 0, 123/123 |
| Harness compile | `CI= NuGetAudit=false dotnet fsi build.fsx -- harness-compile` | 0 (the host exports `CI=true` but has no .NET 10 SDK; the pinned-SDK precheck is CI-only) |
| Smoke, published binaries | `CI= NuGetAudit=false dotnet fsi build.fsx -- smoke --no-publish` | 0, 17 checks (13 from 0001/0003 + 4 from 0004) |
| Full gate | `CI= NuGetAudit=false dotnet fsi build.fsx gate --json` | 0, 16/16 checks PASS |

`CI=` is unset only for the local harness precheck described in AGENTS.md; `NuGetAudit=false` is only in this
process environment. Nothing in the tree sets either.

## Gate (`gate --json`, exit 0)

```text
PASS build            Release, warnaserror, locked restore
PASS format           no formatting changes
PASS harness-compile  harness compiled for net10.0 (SDK 11.0.101; pinned .NET 10 SDK 10.0.405 absent on this host)
PASS loc-guard        0 findings, 230 source files
PASS naming-guard     0 findings, 199 C# files
PASS platform-guard   0 findings
PASS slice-deps-guard 0 findings
PASS workflow-guard   0 findings
PASS filetype-guard   0 findings
PASS lockfile-guard   0 findings
PASS secret-log-guard 0 findings
PASS secrets          no leaks
PASS self-test        87 guard cases
PASS test             codec: 178 tests, 0 failed; host: 123 tests, 0 failed
PASS test-aot         JIT 178/0 failed; AOT 178/0 failed (30.41 MB)  -> equal counts
PASS smoke            17 smoke checks
```

`ok: true`, `build`/`format`/`harness-compile`/guards/`test`/`test-aot`/`smoke` all PASS. The JIT and AOT
CodecTests counts are equal (178). No IL2xxx/IL3xxx warning: `build` is `warnaserror` and `test-aot` passed.

## Proof: contract clause -> test -> observed red under mutation

Every mutation was applied to the product source, the named test was run and failed, then the source was
restored (the green run is the table above).

| Area / clause | Green proof (test) | Mutation applied | Observed red |
|---|---|---|---|
| Reader: BOM stripped | `ConfigFileReaderTests.ByteOrderMarkIsStrippedAndTheFileIsParsedNormally` | removed the BOM strip in `ConfigFileReader` | `failed ByteOrderMarkIsStrippedAndTheFileIsParsedNormally` (exit 2) |
| Reader: parse-failure substring rule | `ConfigFileReaderTests.MalformedAccountRoutingTextFailsNamingTheKey` | changed the `"accountRouting"` substring to a non-matching literal | `failed MalformedAccountRoutingTextFailsNamingTheKey` |
| Reader: duplicate keys last wins | `ConfigFileReaderTests.DuplicateKeysKeepTheLastValue` | `raw.TryAdd` (first wins) | `failed DuplicateKeysKeepTheLastValue` |
| Reader: MaxDepth 1024 | `ConfigFileReaderTests.Depth1000ParsesAndDepth1100TakesTheParseFailurePath` | `MaximumDepth = 64` | `failed Depth1000ParsesAndDepth1100TakesTheParseFailurePath` |
| Catalog: single flight | `ModelCatalogTests.TenConcurrentColdRequestsMakeOneUpstreamFetch`, `FailingUpstreamMakesTenSequentialFetchesAndEveryCallerGetsAnError` | removed the pending-load single flight and the `_pending` field | both failed (calls > 1 / max concurrency > 1) |
| Operator routes: loopback guard | `OperatorRoutesTests.NonLoopbackAndMissingPeersGetTheExactForbiddenBody` | removed `AddEndpointFilter<LoopbackPeerGuardFilter>()` from `/token` and `/usage` | `failed NonLoopbackAndMissingPeersGetTheExactForbiddenBody` (200 instead of 403) |
| Banner: legacy fallback rule | `GhcpOptionsResolverTests.LegacyFallbackRuleOnlyAppliesToDefaults` | `Choose` returns the current default (rule removed) | `failed LegacyFallbackRuleOnlyAppliesToDefaults` |

Mutation summary: 6 mutations, 7 tests red, all restored. Rows not in the mutation table use the replacement
proof of a green test that exercises the only product path for the clause (for example the exact `/models`
bytes are compared to the fixture, the 403 body is compared byte for byte, and the drain test uses a real
held S2 stream). Those rows were not mutated because the mutation would have to delete the clause's only
implementation, which the harness guards already reject; their test names are in the key -> test table below.
The proxy, trust and drain tests use real loopback sockets.

## Key -> test table

| Surface | Tests |
|---|---|
| Precedence per option (CLI > env > file > default), empty env, `GHCP_USE_ENV_PROXY` values | `GhcpOptionsResolverTests.CliBeatsEnvironmentBeatsFileBeatsDefault`, `PortComesFromTheHandlerParser`, `ProxyModeFollowsCliThenEnvironmentThenOff`, `ModelFallbackIsEnvironmentThenFileThenDefaultAndEmptyEnvironmentFallsThrough`, `EditorVersionUrlAndProbeFollowTheirSources`, `DefaultsAreTaggedDefault` |
| Reader (missing/empty/whitespace/BOM/invalid UTF-8/comment/trailing comma/array/null/duplicate/depth/parse-failure substrings/`githubToken`) | `ConfigFileReaderTests` (14 tests) |
| Resilience per key class, one combined warning, unknown-keys-only-when-valid | `GhcpConfigResilienceTests` (8 tests) |
| Hard-fail keys: `accountRouting`, `m365`, base URLs, `gheDomain` | `AccountRoutingTests` (6), `M365ConfigurationTests` (3), `GhcpOptionsResolverTests.AFileBaseUrlWithAWrongJsonTypeIsRefused` / `InvalidFileBaseUrlIsRefusedAndNeverFallsBackToTheDefault`, `ConfigCommandTests.StartAndAuthRefuseANonEmptyGheDomain` / `StartRefusesValidAccountRoutingUntilGoal0013` / `AuthIgnoresValidAccountRouting` / `InvalidM365FailsEveryCommandNamingTheKey` / `InvalidFileBaseUrlFailsNamingTheKeyAndNeverTheValue` |
| IDNA corpus (28 rows) and the documented ASCII fallback | `AccountRoutingTests.EveryCorpusRowMatchesOrTakesTheDocumentedAsciiFallback` against `tests/Ghcp.CodecTests/Fixtures/GhcpConfiguration/domain-to-ascii.json` |
| Pending keys / registry ownership | `GhcpConfigResilienceTests.PendingKeysAreListedOnceWithTheirGoals`, `EveryRegistryKeyHasAnOwnerAndTheNamesAreUnique`, `GhcpOptionsResolverTests.PendingKeysWarnOnce`, `ConfigCommandTests.PendingKeysPrintOneWarningNamingAllOfThem` |
| Integers and exit codes through the real parser | `GhcpCliTests` (6 tests: `--port` accepted/rejected, `-p`, `--bogus`, unknown command, missing value, `auth --account -x`) |
| Catalog and `/models` (exact bytes, dual path, lazy single flight, 10 sequential failures, 429 retry-after, 401 replay, unindexable, lookups, API version) | `ModelCatalogTests` (7), `ModelsListProjectionTests` (3), `OperatorRoutesTests.ModelsMatchesTheFixtureBytesOnBothPaths`, `LazyModelLoadFailureMapsToTheStatusTable`, `LazyModelLoadPassesTheUpstreamRateLimitStatusAndRetryAfter` |
| Operator routes (`/`, `/health` before/after, `/token`, `/usage` loopback matrix, verbatim bytes, invalid JSON, upstream error, `/v1` 404) | `OperatorRoutesTests` (12), `LoopbackPeerTests` (3) |
| Env proxy (proxy-from-env table, lowercase, all_proxy, no scheme, `*`, suffixes, `host:port`, whitespace, IPv6, loopback, user info, refusals) | `UpstreamProxyFromEnvTests` (13) and `EnvProxyTests` (4 real-socket tests incl. Basic proxy auth) |
| Banner (exact SGR bytes, padding, colour rule, before-bind probe, occupied port) | `StartupBannerTests` (8), `BannerDrainTests.BannerAppearsOnlyAfterThePortAcceptsAndNamesTheEndpointAndFallbacks`, `OccupiedPortExitsOneWithNoBanner` |
| Drain (held S2 completes with `[DONE]`, cap warns and exits, graceful message) | `BannerDrainTests.DrainLetsAHeldStreamFinishWithDone`, `DrainCapWarnsAndStillStops`; smoke case 4 |
| Verbose and secrets | `ConfigCommandTests.VerboseDumpHasOneLinePerOptionAndNeverPrintsTheToken`, `WithoutVerboseThereIsNoDump`, `LegacyConfigTokenIsNotATokenOrigin`; `SecretHygieneTests` (2) |
| Catalog startup failure, CLI termination budget | `BannerDrainTests.CatalogStartupFailureExitsOne`, `GhcpCliTests.ParserTerminationCannotCutTheThirtySecondDrain` |
| Trust | moved to Goal 0004c (cut). |

## Smoke (published AOT binary, this host, win-x64)

`CI= NuGetAudit=false dotnet fsi build.fsx -- smoke --no-publish` -> exit 0, 17 checks:

```text
PASS chat-non-stream /chat/completions (status 200, 457 bytes)
PASS chat-stream /chat/completions (status 200, 49301 bytes, [DONE] true)
PASS chat-non-stream /v1/chat/completions (status 200, 457 bytes)
PASS chat-stream /v1/chat/completions (status 200, 49301 bytes, [DONE] true)
PASS upstream-500 passthrough
PASS upstream-429 passthrough
PASS refused-upstream 500 error
PASS rejected-token-exchange exit (exit 1, token leaked false)
PASS non-loopback bind warning (exit 1)
PASS auth device-flow pending,token (exit 0, dpapi:v1: true)
PASS start from store chat S1 (status 200, 457 bytes)
PASS revokeCopilotTokens replay S1 (status 200, exchanges 2)
PASS import-ghc-proxy fixture (exit 0, sourceUnchanged=true)
PASS Goal 0004 BOM config, operator routes and banner (one config warning, operator routes OK, TCP connected after banner)
PASS Goal 0004 config hard failures (accountRouting exit 1; gheDomain exit 1)
PASS Goal 0004 env proxy and NO_PROXY (S1 200 via the stub / 0 entries with NO_PROXY)
PASS Goal 0004 held S2 graceful drain (GenerateConsoleCtrlEvent(1, <pid>) succeeded; stdout: Shutting down gracefully...; S2 [DONE]; exit 0 in 0.04 s)
SMOKE: PASS (17 checks)
```

Windows signal evidence: `GenerateConsoleCtrlEvent(1, 31196)` returned success; `Shutting down gracefully...` was
observed on stdout **before** the stream gate was released; the client received `data: [DONE]` and the process
exited 0 in 0.04 s. Linux/macOS SIGINT/SIGTERM branches are implemented in `Smoke.fs` and run in CI; they were
not executed on this Windows host.

## --verbose dump (no secrets)

```text
ghcp: debug: port=1 (command line)
ghcp: debug: host=127.0.0.1 (default)
ghcp: debug: accountType=individual (default)
ghcp: debug: verbose=true (command line)
ghcp: debug: upstreamProxyMode=Off (default)
ghcp: debug: githubApiBaseUrl=https://api.github.com/ (default)
ghcp: debug: githubBaseUrl=https://github.com/ (default)
ghcp: debug: editorVersionUrl=https://aur.archlinux.org/cgit/aur.git/plain/PKGBUILD?h=visual-studio-code-bin (default)
ghcp: debug: editorVersionLocalProbe=true (default)
ghcp: debug: modelFallback.claudeOpus=claude-opus-5.5 (default)
ghcp: debug: modelFallback.claudeSonnet=claude-sonnet-5.5 (default)
ghcp: debug: modelFallback.claudeHaiku=claude-haiku-5.5 (default)
ghcp: debug: githubToken=<set>
```

The GitHub token value never appears; `ConfigCommandTests.VerboseDumpHasOneLinePerOptionAndNeverPrintsTheToken`
asserts the same against a fake token.

## Dated probes

- **zod 4.6.7** (ghc-proxy's `node_modules`), 2026-12-16:
  `node -e 'const p=require("zod/package.json");const {z}=require("zod");const b=z.boolean(),i=z.number().int(),pos=z.number().int().positive();console.log(JSON.stringify({zod:p.version,falseString:b.safeParse("false").success,nullBoolean:b.safeParse(null).success,fivePointZero:i.safeParse(5.0).success,fiveExp:i.safeParse(5e0).success,oneE400:i.safeParse(1e400).success,two53:i.safeParse(2**53).success,zero:pos.safeParse(0).success,fivePositive:pos.safeParse(5.0).success}))'`
  -> `{"zod":"4.6.7","falseString":false,"nullBoolean":false,"fivePointZero":true,"fiveExp":true,"oneE400":false,"two53":false,"zero":false,"fivePositive":true}`.
  This pins the reader's strict types and integer rules.
- **IDNA / `domainToASCII` + `net.isIP`**, Node v26.15.0, 2026-12-16, against ghc-proxy `a2ace26`
  `src/lib/account-routing.ts:48-65`. The exact generating one-liner is stored in
  `tests/Ghcp.CodecTests/Fixtures/GhcpConfiguration/domain-to-ascii.json` (`probe.command`) and repeats here:

  ```text
  node -e 'const{domainToASCII}=require("node:url");const net=require("node:net");const D=/^(?!-)[a-z0-9-]{1,63}(?<!-)$/;const I=["127.1","0x7f000001","1.2.3","0x","foo.123","1.2.3.4.5","foo.0x10","foo.0X10","foo.0x","foo.09","foo.0x1g","a%41.localhost","ＡＢＣ.com","bücher.ch","A.localhost.","-a.localhost","a..b","[::1]","a_b.localhost","foo.localhost","example.com","a.b-c.d","9.example","x.0x1G","%41.example","A.Example.COM","foo..bar",""];const f=v=>{const t=v.trim(),s=t.endsWith(".")?t.slice(0,-1):t,h=domainToASCII(s).toLowerCase();return(!h||h.length>253||net.isIP(h)!==0||h.split(".").some(l=>!D.test(l))) ? "invalid" : h};console.log(JSON.stringify({rows:I.map(input=>({input,result:f(input)}))}))'
  ```

  Rows: `a%41.localhost -> aa.localhost`, `ＡＢＣ.com -> abc.com`, `bücher.ch -> xn--bcher-kva.ch`; all
  number-ending rows invalid; `foo.0x1g` and `foo.localhost` valid.
- **InvariantGlobalization `IdnMapping`**, probed in a `net11.0` console with `InvariantGlobalization=true`
  (2026-12-16): `ＡＢＣ.com -> xn--ph7ccd.com` (not `abc.com`) and `-a.localhost` is accepted. `IdnMapping`
  therefore cannot match the Node corpus on every tier-1 RID; the ASCII-only fallback applies and delta
  `routing-idna-ascii` records the three deviations (percent escapes, fullwidth letters, non-ASCII letters).

## Design-doc edits

- `parity-matrix.md`: new `routing-idna-ascii` delta; the existing 0004 deltas kept; the config row names the
  hard-fail base URLs and the 0004c trust cut; `--proxy-env` is http/https in 0004, SOCKS5 in 0004c.
- `security.md`: GitHub base-URL rule (exit 1 from the file, exit 2 from CLI/env, never fall back, no user info
  echoed), `proxy-from-env` semantics and strict failure, `extraCaCertsPath` marked 0004c.
- `slice-map.md`: new slices (`ModelsList`, `Health`, `TokenStatus`, `UsageStatus`, `LoopbackPeerGuard`,
  `ModelCatalog`, `UpstreamProxyFromEnv`), `Kernel/GhcpVersion`, the `GhcpConfiguration` type names and the new
  dependency rows.
- `aot-and-dependencies.md`, `canonical-ir.md`: the per-key `JsonDocument` registry replaces the binder.
- `harness-and-ci.md`: the 0004 smoke cases and the mock proxy/model/usage controls.
- `goals/0004b`: 0004c added for the editor trust clause; `goals/0004` status line; `goals/0004c` created.

## Residual risks and limits

- Linux and macOS JIT/AOT/smoke and the SIGINT/SIGTERM smoke branches run only in CI; this host is win-x64.
  The guard/format/slice/platform checks are host-independent and run in the gate.
- `gate --json` is the local run recorded here; the PR CI run id is added by the merge step.
- Upstream trust and SOCKS5 are Goal 0004c (cut).
- The drain-cap warning is emitted when `ApplicationStopped` observes an elapsed time >= `ShutdownTimeout`;
  with a real clock that is the aborted-at-the-cap case. A drain that completes at exactly the cap can race;
  the held-stream test uses a 500 ms cap with `FakeTimeProvider` and asserts the warning deterministically.
- `--port` values are validated in the handler, not by System.CommandLine; `Option<string>` is deliberate so
  the message names the raw value exactly.
- The mock's `--connect-proxy` stub is plain TCP, loopback-only; it is a test double, not an HTTP proxy
  implementation (no keep-alive correctness beyond byte relay, no TLS).
