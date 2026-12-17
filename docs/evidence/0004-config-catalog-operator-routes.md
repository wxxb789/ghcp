# Goal 0004 evidence - config pipeline, catalog, operator routes, env proxy, banner and drain

Branch: `feat/0004-config-catalog-operator-routes`; base `51d7b53`, review head `973b4ae`, plus the
uncommitted fix-round-1, apply-round (accepted simplify findings), fix-round-3 (accepted r3 review findings),
fix-round-4, fix-round-5 (accepted r4 and r5 review findings) and the integration of `origin/main`
`ba31441` (Goal 0002b egress guard merged) trees. Host: Windows 11 (win-x64), .NET SDK
11.0.101; Node v26.15.0; Linux container checks in Docker. The counts and gate block below are from the
post-integration tree.

## Cut line (pre-agreed, exercised)

`extraCaCertsPath` (section, proof row and `security.md` wording) and the SOCKS rows moved whole to
[`goals/0004c-upstream-trust-socks-proxy.md`](../../goals/0004c-upstream-trust-socks-proxy.md) (Ready,
prerequisite 0004). In 0004, `socks5:`, `socks:`, `socks4:` and every other non-`http(s)` proxy scheme fail
startup naming the variable. 0004b's prerequisite now names 0004 **and** 0004c for its editor-client trust
clause and rows; 0019a's prerequisite names 0019, 0004 **and** 0004c. **The cut was taken as a size decision:**
the single 0004 run had reached its practical run limit (no separate time/budget record was kept), so the two
self-contained clauses moved under the pre-agreed cut line. No proof row failed or was thinned; 0004 registers
`extraCaCertsPath` and `GHCP_EXTRA_CA_CERTS` as pending (owner 0004c) and warns instead of ignoring them.

## Commands and results

| Check | Command | Exit |
|---|---|---|
| Build (Release, warnings as errors) | `NuGetAudit=false dotnet build Ghcp.slnx -c Release` | 0 |
| JIT CodecTests | `NuGetAudit=false dotnet test tests/Ghcp.CodecTests -c Release` | 0, 261/261 |
| JIT HostTests | `NuGetAudit=false dotnet test tests/Ghcp.HostTests -c Release` | 0, 260/260 |
| Linux container JIT tests (non-root `1000:1000`) | `dotnet test tests/Ghcp.CodecTests -c Release -p:RestoreLockedMode=true`; `dotnet test tests/Ghcp.HostTests -c Release -p:RestoreLockedMode=true` | not re-run in the apply or fix-round-3 work; last recorded on the pre-apply tree: 0, Codec 185/185; Host 133/133 |
| Linux container smoke (non-root `1000:1000`) | `dotnet fsi --exec build.fsx smoke --no-publish` | not re-run in the apply or fix-round-3 work; last recorded 0, 17 checks |
| Harness compile | `CI= NuGetAudit=false dotnet fsi build.fsx -- harness-compile` | 0 (host exports `CI=true`, which demands the pinned .NET 10 SDK 10.0.405; with `CI=` the harness compiles against ref pack 10.0.16 without a download) |
| Smoke, published binaries | `CI= NuGetAudit=false dotnet fsi build.fsx -- smoke --no-publish` | 0, 20 checks (13 from 0001/0003 + 4 from 0004 + 3 from 0019) |
| Full gate | `CI= NuGetAudit=false dotnet fsi build.fsx gate` | 0, 19/19 checks PASS |

The 0002b egress detector reports 0 violations and 0 pending activities for every suite it now wraps:
codec 261 tests (`2` loopback connects), host 260 tests (`85` loopback connects), and the AOT codec run
(`2` loopback connects), all with `self-check passed`. The canary (`test-egress`) passes 30/30 cases.
The 28 new codec cases are 0002b's `EgressClassifierTests` (26, parameterized) and `InFlightTrackerTests`
(2), which is why the codec count moved from 233 to 261; the host count is unchanged.

`CI=` is unset only for the local harness precheck described in AGENTS.md; `NuGetAudit=false` is only in this
process environment. Nothing in the tree sets either.

The Linux checks ran in `ghcp-0019-sdk:local`, which is `mcr.microsoft.com/dotnet/sdk:11.0` plus the
`apt-get install clang zlib1g-dev` layer required by NativeAOT (the plain SDK image has no linker; the
published smoke binary was built with clang). The host `.NET 10` reference packs were mounted into the
container for the net10.0 benchmark project, the host NuGet packages cache was mounted read-only, and
`ASPNETCORE_HTTP_PORTS` was unset for smoke (the base image sets `8080`, which adds a hosting warning to
stdout). The Linux smoke's signal cases exercised both `kill(pid, SIGINT)` and `kill(pid, SIGTERM)`.

## Gate (`gate`, exit 0)

```text
PASS build            Release, warnaserror, locked restore
PASS format           no formatting changes
PASS harness-compile  harness compiled for net10.0 with no targeting-pack download (SDK 11.0.101; ref pack 10.0.16)
PASS loc-guard        0 findings, 317 source files
PASS naming-guard     0 findings, 283 C# files
PASS platform-guard   0 findings
PASS slice-deps-guard 0 findings
PASS workflow-guard   0 findings
PASS filetype-guard   0 findings
PASS lockfile-guard   0 findings
PASS dependency-guard 0 findings
PASS secret-log-guard 0 findings
PASS egress-guard     0 findings, 4 files under tests/
PASS secrets          no leaks (gitleaks)
PASS self-test        113 guard cases
PASS test             codec: 261 tests, 0 failed (egress 0 violations); host: 260 tests, 0 failed (egress 0 violations)
PASS test-aot         JIT 261/0 failed; AOT 261/0 failed (31.81 MB)  -> equal counts, both egress clean
PASS test-egress      30 cases, 0 failed
PASS smoke            20 smoke checks
```

`build`/`format`/`harness-compile`/guards/`test`/`test-aot`/`test-egress`/`smoke` all PASS (19 checks). The JIT
and AOT CodecTests counts are equal (261). No IL2xxx/IL3xxx warning: `build` is `warnaserror` and `test-aot` passed.
The run above is the gate with `CI=` unset for the local harness precheck (see the commands table); the
literal host command `dotnet fsi build.fsx gate` with the host's exported `CI=true` fails only
`harness-compile` on the missing pinned .NET 10 SDK (host problem, documented in AGENTS.md).

## P0-1 Windows owner-only ACL diagnosis and verification

`WindowsOwnerOnlyFileStore.IsOwnerOnlyDacl` accepts a protected DACL whose allow ACEs are exactly the current
user SID and LocalSystem SID, and rejects any other identity ACE. The old smoke fixture used
`icacls /inheritance:r /grant:r`; on GitHub's administrator `runneradmin` runner that leaves explicit ACEs
copied from an ancestor without auto-inheritance, so the product repaired the DACL and emitted the unexpected
`Repaired overly permissive Windows ACL` warning. The fixture now writes the protected DACL directly with
`DirectorySecurity`/`FileSecurity` (`SetAccessRuleProtection(true, false)`, current user + SYSTEM FullControl,
inheriting to children), matching `WindowsOwnerOnlyFileStore`.

Local verification ran in this non-elevated (UAC-filtered) Windows session. An elevated administrator token
was not available on this host, so admin-token verification is delegated to the GitHub runner where the
failure occurred. After the fix, `PlatformSeamTests.OwnerOnlyFileStoreEnforcesAndRepairsCurrentOsPermissions`
asserts the store accepts its own DACL with zero warnings, and the gate smoke case passes with no repair
warning (`one config warning` is the fixture's BOM comment, not an ACL warning).

## Proof: contract clause -> test -> observed red under mutation

Raw console logs are in `Q:\repos\ghcp-wt\g0004-mutation-logs\`. Every `<id>.txt` has line 1 the exact
command, line 2 the exact `file:line old -> new` mutation, and the red test output; every `<id>.green.txt`
is the restored green re-run of the same command. All 58 mutations below built cleanly and failed in an
assertion/test (no compile failures), and all restored green runs passed.

| Id | Mutation (exact text in log line 2; red log) | Failing test copied from log |
|---|---|---|
| m01-reader-bom | removed BOM strip (`ConfigFileReader.cs:39`) -> `m01-reader-bom.txt` | `ByteOrderMarkIsStrippedAndTheFileIsParsedNormally` |
| m02-reader-substring | `"accountRouting"` parse-failure substring changed -> `m02-reader-substring.txt` | `MalformedAccountRoutingTextFailsNamingTheKey` |
| m03-reader-duplicate | `raw.TryAdd` (first duplicate wins) -> `m03-reader-duplicate.txt` | `DuplicateKeysKeepTheLastValue` |
| m04-reader-depth | `MaximumDepth = 64` -> `m04-reader-depth.txt` | `Depth1000ParsesAndDepth1100TakesTheParseFailurePath` |
| m05-resilience-whole-file | invalid field returns `Empty` (whole-file fallback) -> `m05-resilience-whole-file.txt` | `InvalidBooleanLeavesTheValidSibling`, `AllInvalidKeysGoIntoOneWarningAndValidFieldsAreKept` |
| m06-resilience-drop-siblings | break after invalid field (drops siblings) -> `m06-resilience-drop-siblings.txt` | `AllInvalidKeysGoIntoOneWarningAndValidFieldsAreKept` |
| m07-hardfail-accountrouting | accountRouting hard-fail validation disabled -> `m07-hardfail-accountrouting.txt` | `InvalidShapesFailNamingTheKey`, `EveryCorpusRowMatchesOrTakesTheDocumentedAsciiFallback` |
| m08-hardfail-m365 | m365 hard-fail validation disabled -> `m08-hardfail-m365.txt` | `InvalidEndpointFailsNamingTheKey` |
| m09-dns-newline-strip | ASCII tab/newline strip removed -> `m09-dns-newline-strip.txt` | `EveryCorpusRowMatchesOrTakesTheDocumentedAsciiFallback` |
| m10-account-ascii-class | account regex back to Unicode `\w` + `$` -> `m10-account-ascii-class.txt` | `AccountNamesUseTheAsciiWordClassOfNode` |
| m11-ghe-refusal | gheDomain refusal throw removed -> `m11-ghe-refusal.txt` | `StartAndAuthRefuseANonEmptyGheDomain` |
| m12-pending-warning-removed | pending-key warning call removed -> `m12-pending-warning-removed.txt` | `PendingKeysWarnOnce`, `ExtraCaCertsPathIsReportedPendingInFileAndEnvironment` |
| m13-registry-owner-empty | registry owner for `smallModel` emptied -> `m13-registry-owner-empty.txt` | `EveryRegistryKeyHasAnOwnerAndTheNamesAreUnique` |
| m14-extra-certs-env-warning-removed | `GHCP_EXTRA_CA_CERTS` pending warning suppressed -> `m14-extra-certs-env-warning-removed.txt` | `ExtraCaCertsPathIsReportedPendingInFileAndEnvironment` |
| m15-integer-signs | integer parser accepts signs/whitespace -> `m15-integer-signs.txt` | `InvalidPortValuesExitTwoNamingTheRawValue(+80)` |
| m16-parse-exit-one | parse error exit 2 -> 1 -> `m16-parse-exit-one.txt` | `ParseErrorsExitTwoAndKeepTheMessageOnStderr` |
| m17-catalog-single-flight | pending single-flight CAS does not publish -> `m17-catalog-single-flight.txt` | `TenConcurrentColdRequestsMakeOneUpstreamFetch`, `FailingUpstreamMakesTenSequentialFetchesAndEveryCallerGetsAnError` |
| m18-projection-key | `owned_by` renamed to `owner` -> `m18-projection-key.txt` | `ProjectionMatchesTheFixtureByteForByte`, `MissingVendorIsOmittedAndNullStaysNull` |
| m19-retry-after | retry-after reader returns null -> `m19-retry-after.txt` | `UsageUpstreamErrorUsesTheEnvelopeAndRetryAfter` |
| m20-loopback-isloopback | loopback predicate uses `IPAddress.IsLoopback` only -> `m20-loopback-isloopback.txt` | `TokenAndUsageAreServedFromEveryLoopbackForm` (`::ffff:127.1.2.3`) |
| m21-guard-removed | `/token` loopback filter removed -> `m21-guard-removed.txt` | `NonLoopbackAndMissingPeersGetTheExactForbiddenBody` |
| m22-usage-transport-catch | `/usage` transport catch removed -> `m22-usage-transport-catch.txt` | `UsageTransportFailureUsesTheErrorEnvelope` |
| m23-models-transport-catch | lazy `/models` transport catch removed -> `m23-models-transport-catch.txt` | `LazyModelLoadTransportFailureUsesTheErrorEnvelope` |
| m24-env-use-proxy-false | `SocketsHttpHandler.UseProxy = false` -> `m24-env-use-proxy-false.txt` | `ProxyFromEnvironmentRoutesTheExchangeCatalogAndChatThroughTheStub`, `ProxyEnvFlagRoutesTheExchangeCatalogAndChatThroughTheStub` |
| m25-env-noproxy-ignored | no_proxy stored as null -> `m25-env-noproxy-ignored.txt` | `NoProxyWildcardBypassesEverything`, `HostPortEntryMustMatchThePortToo` |
| m26-env-lowercase-order | uppercase proxy variable wins -> `m26-env-lowercase-order.txt` | `LowercaseVariableWinsOverUppercase` |
| m27-env-userinfo-echo | proxy parse error echoes raw URL -> `m27-env-userinfo-echo.txt` | `BadProxyVariablesExitOneNamingTheVariableWithoutUserInfo(http://u:p@[::bad)` |
| m28-env-silent-fallback | env proxy failure falls back direct -> `m28-env-silent-fallback.txt` | `BadProxyVariablesExitOneNamingTheVariableWithoutUserInfo` |
| m29-banner-colour-rule | Windows colour rule inverted -> `m29-banner-colour-rule.txt` | `WindowsWithoutDumbTermIsColoured` |
| m30-banner-padding | label padding 12 -> 11 -> `m30-banner-padding.txt` | `ColouredBannerMatchesConsolaBytes`, `PlainBannerHasTheSamePaddingWithoutSgrCodes` |
| m31-banner-before-start | banner printed before `StartAsync` -> `m31-banner-before-start.txt` | `BannerAppearsOnlyAfterThePortAcceptsAndNamesTheEndpointAndFallbacks` |
| m32-legacy-fallback-rule | legacy catalog fallback rule disabled -> `m32-legacy-fallback-rule.txt` | `BannerAppearsOnlyAfterThePortAcceptsAndNamesTheEndpointAndFallbacks` |
| m33-endpoint-trailing-slash | endpoint trailing slash not stripped -> `m33-endpoint-trailing-slash.txt` | `BannerNamesTheStoreLoginAndStripsTheEndpointTrailingSlash` |
| m34-shutdown-timeout-zero | `ShutdownTimeout` forced to zero -> `m34-shutdown-timeout-zero.txt` | `DrainLetsAHeldStreamFinishWithDone` |
| m35-cli-termination-default | System.CommandLine timeout left at 2 s -> `m35-cli-termination-default.txt` | `ParserTerminationCannotCutTheThirtySecondDrain` |
| m36-drain-abort-warning-removed | drain abort warning suppressed -> `m36-drain-abort-warning-removed.txt` | `DrainCapWarnsAndStillStops` |
| m37-verbose-source | dump token source forced to environment -> `m37-verbose-source.txt` | `VerboseDumpTagsTheStoreTokenSource` |
| m38-verbose-token-printed | verbose path writes token -> `m38-verbose-token-printed.txt` | `VerboseDumpHasOneLinePerOptionAndNeverPrintsTheToken` |
| m39-verbose-dump-always | dump condition no longer needs `--verbose` -> `m39-verbose-dump-always.txt` | `WithoutVerboseThereIsNoDump` |
| m40-outbound-guard-throw | outbound guard no longer rejects non-loopback -> `m40-outbound-guard-throw.txt` | `NonLoopbackDestinationsAreBlocked` |
| m41-outbound-hook-wiring | socket handler hook not invoked -> `m41-outbound-hook-wiring.txt` | `ProductHttpClientAppliesTheConfiguredSocketsHandler` |
| m42-proxy-off-reads-env | Off mode reads env proxy anyway -> `m42-proxy-off-reads-env.txt` | `OffModeNeverReadsTheProxyVariables` |
| m43-proxy-flag-ignored | `--proxy-env` flag ignored -> `m43-proxy-flag-ignored.txt` | `ProxyEnvFlagRoutesTheExchangeCatalogAndChatThroughTheStub` |
| m44-precedence-order | env/file fallback order swapped -> `m44-precedence-order.txt` | `ModelFallbackIsEnvironmentThenFileThenDefaultAndEmptyEnvironmentFallsThrough` |
| m45-empty-env-as-set | empty fallback env treated as set -> `m45-empty-env-as-set.txt` | `ModelFallbackIsEnvironmentThenFileThenDefaultAndEmptyEnvironmentFallsThrough` |
| m46-proxy-copilot-client | Copilot client registered with `proxy: null` (`GhcpApplication.cs:105`) -> `m46-proxy-copilot-client.txt` | `ProxyFromEnvironmentRoutesTheExchangeCatalogAndChatThroughTheStub` |
| m47-account-duplicate-guard | `hostnames.TryAdd` duplicate guard replaced by an assignment (`AccountRoutingSchema.cs:51`) -> `m47-account-duplicate-guard.txt` | `InvalidShapesFailNamingTheKey` |
| m48-normalized-index-never-consulted | `ByNormalizedId` lookup returns null (`ModelCatalog.cs:107`) -> `m48-normalized-index-never-consulted.txt` | `LookupsUseLastDuplicateAndFirstNormalizedId` |
| m49-resilience-drops-valid-sibling | `break` after an invalid field drops its valid sibling (`ConfigFileReader.cs:103`) -> `m49-resilience-drops-valid-sibling.txt` | `PositiveIntegerRulesRejectAndKeepSiblings({"upstreamQueueConcurrency":0,"upstreamQueueMaxRetries":2}, 2)` |
| m50-default-api-url-constant | `Default` GitHub API URL changed to `https://api.example.com/` (`GhcpApiBaseUrl.cs:7`) -> `m50-default-api-url-constant.txt` | `DefaultsAreTaggedDefault` |
| m51-token-body-null | `/token` writes a JSON null token (`TokenStatusHandler.cs:24`) -> `m51-token-body-null.txt` | `TokenAndUsageAreServedFromEveryLoopbackForm` |
| m52-catalog-post-claim-recheck | post-claim `HasData` recheck deleted (`ModelCatalog.cs:68-75`) -> `m52-catalog-post-claim-recheck.txt` | `APublishInsideTheClaimWindowStartsNoSecondFetch` |
| m53-cold-load-refreshes | `LoadAsync` refreshes the bearer before the GET (`ModelCatalog.cs:124`) -> `m53-cold-load-refreshes.txt` | `ColdCacheLoadsOnceAndCarriesTheModelsApiVersion` |
| m54-drain-client-disconnect | abort warning gate drops the drain-cap check (`ShutdownDrainTracker.cs:57`) -> `m54-drain-client-disconnect.txt` | `AClientDisconnectDuringDrainDoesNotWarn` |
| m55-cli-termination-default-2s | `ProcessTerminationTimeout` 35 s -> 2 s (`GhcpCli.cs:12`; re-run of m35 against the rewritten cross-process test) -> `m55-cli-termination-default-2s.txt` | `ParserTerminationCannotCutTheThirtySecondDrain` |
| m56-registry-name-drift | `Get("smallModel")` -> `Get("small_model")` (`GhcpConfigKeyRegistry.cs:53`) -> `m56-registry-name-drift.txt` | `EveryTypedKeyRoundTripsIntoItsProperty` |
| m57-termination-budget-equals-cap | `ProcessTerminationTimeout` 35 s -> 30 s, equal to the drain cap (`GhcpCli.cs:12`) -> `m57-termination-budget-equals-cap.txt` | `TheCliTerminationBudgetExceedsTheDrainCap` |
| r4fix-01-fail-closed | unparsable URL echoed again: `<redacted>` -> `value` (`GhcpOptionsDump.cs:67`; r4 P1-1) -> `r4fix-01.txt`, `r4fix-01b.txt` | `MaskUserInfoNeverLeavesACredentialBehind(https://u:SECRETPW@[bad/a@b, <redacted>)`, `MaskUserInfoNeverLeavesACredentialBehind(https://u:SECRETPW@[bad?q=a@b, <redacted>)`, `MaskUserInfoNeverLeavesACredentialBehind(@SECRETPW, <redacted>)`, and the real streams in `r4fix-01b`: `VerboseDumpMasksEditorVersionUrlUserInfoOnBothStreams` x3 print `ghcp: debug: editorVersionUrl=https://u:SECRETPW@[bad/a@b (environment)` |
| r5fix-01-echo-path | head echo body restored: `MaskUserInfo(Uri)` prints `AbsoluteUri` whenever `UserInfo` is empty (`GhcpOptionsDump.cs`; r5 P1-1, P2-1) -> `r5fix-01.txt`, `r5fix-01b.txt` | `MaskUserInfoNeverLeavesACredentialBehind` x8 (`C:\u:SECRETPW@x` -> `file:///C:/u:SECRETPW@x`, `\\host\u:SECRETPW@x` -> `file://host/u:SECRETPW@x`, `foo:u:SECRETPW@x`, `news:u:SECRETPW@x`, `urn:u:SECRETPW`, `user:SECRETPW@proxy.example.com:8080`, `https://u:x@h/x?token=SECRETPW` -> `https://***@h/x?token=SECRETPW`, `https://h/x#SECRETPW` -> `https://h/x#SECRETPW`) plus the real streams in `r5fix-01b`: `ghcp: debug: editorVersionUrl=file:///C:/u:SECRETPW@x (environment)` |
| r5fix-02-scheme-check | `http`/`https` scheme allowlist dropped, only `IsFile`/`IsUnc` left (`GhcpOptionsDump.cs:114`) -> `r5fix-02.txt` | `MaskUserInfoNeverLeavesACredentialBehind` x4: `news://u:SECRETPW@x`, `foo://u:SECRETPW@x`, `urn://u:SECRETPW`, `user://SECRETPW@proxy.example.com:8080` |
| r5fix-03-query-printed | `?<redacted>` replaced by `uri.Query` (`GhcpOptionsDump.cs:102`) -> `r5fix-03.txt` | `MaskUserInfoNeverLeavesACredentialBehind(https://u:x@h/x?token=SECRETPW, https://***@h/x?<redacted>)` -> `https://***@h/x?token=SECRETPW` |

Not run in this round (explicitly "not run", never claimed red):

- Hard-fail keys: raw schema only without normalization; a base-URL key falling back to the default; user
  info echoed from a base-URL error. Their green tests are in the key -> test table.
- Integers: `Option<int>` kept.
- Catalog and `/models`: failure cached; failure fanned out to every waiter; 401 replay removed.
- Operator routes: guard placed after the upstream call.
- Env proxy: SOCKS refused (SOCKS rows moved to 0004c; 0004's refusal is pinned by
  `UpstreamProxyFromEnvTests.UnsupportedOrUnparsableValuesFailNamingTheVariable` and
  `EnvProxyTests.BadProxyVariablesExitOneNamingTheVariableWithoutUserInfo`).
- Trust: moved to 0004c.

The outbound-guard probe (`p0-2-outbound-guard-probe.txt`) is a temporary test targeting
`http://non-loopback.invalid/` with `OutboundGuard.Configure`: `UncaughtNonLoopbackRequestFailsTheTest` failed
red (43 ms) with `HttpRequestException: test outbound guard blocked non-loopback destination:
non-loopback.invalid:80`, and the temporary test was deleted afterwards.
The proxy, trust and drain tests use real loopback sockets.

## Key -> test table

| Surface | Tests |
|---|---|
| Precedence per option (CLI > env > file > default), empty env, `GHCP_USE_ENV_PROXY` values | `GhcpOptionsResolverTests.CliBeatsEnvironmentBeatsFileBeatsDefault`, `PortComesFromTheHandlerParser`, `ProxyModeFollowsCliThenEnvironmentThenOff`, `ModelFallbackIsEnvironmentThenFileThenDefaultAndEmptyEnvironmentFallsThrough`, `EditorVersionUrlAndProbeFollowTheirSources`, `DefaultsAreTaggedDefault` |
| Reader (missing/empty/whitespace/BOM/invalid UTF-8/comment/trailing comma/array/null/duplicate/depth/parse-failure substrings/`githubToken`) | `ConfigFileReaderTests` (14 tests) |
| Resilience per key class, one combined warning, unknown-keys-only-when-valid, every typed key round-trips | `GhcpConfigResilienceTests` (9 tests) |
| Hard-fail keys: `accountRouting`, `m365`, base URLs, `gheDomain` | `AccountRoutingTests` (6), `M365ConfigurationTests` (3), `GhcpOptionsResolverTests.AFileBaseUrlWithAWrongJsonTypeIsRefused` / `InvalidFileBaseUrlIsRefusedAndNeverFallsBackToTheDefault`, `ConfigCommandTests.StartAndAuthRefuseANonEmptyGheDomain` / `StartRefusesValidAccountRoutingUntilGoal0013` / `AuthIgnoresValidAccountRouting` / `InvalidM365FailsEveryCommandNamingTheKey` / `InvalidFileBaseUrlFailsNamingTheKeyAndNeverTheValue` |
| IDNA corpus (37 rows, including a leading U+FEFF) and the documented ASCII fallback | `AccountRoutingTests.EveryCorpusRowMatchesOrTakesTheDocumentedAsciiFallback` against `tests/Ghcp.CodecTests/Fixtures/GhcpConfiguration/domain-to-ascii.json`; `AccountRoutingTests.AccountNamesUseTheAsciiWordClassOfNode` |
| Pending keys / registry ownership | `GhcpConfigResilienceTests.PendingKeysAreListedOnceWithTheirGoals`, `EveryRegistryKeyHasAnOwnerAndTheNamesAreUnique`, `GhcpOptionsResolverTests.PendingKeysWarnOnce`, `ExtraCaCertsPathIsReportedPendingInFileAndEnvironment`, `ConfigCommandTests.PendingKeysPrintOneWarningNamingAllOfThem` |
| Integers and exit codes through the real parser | `GhcpCliTests` (6 tests: `--port` accepted/rejected, `-p`, `--bogus`, unknown command, missing value, `auth --account -x`) |
| Catalog and `/models` (exact bytes, dual path, lazy single flight incl. a publish inside the claim window, 10 sequential failures, 429 retry-after, 401 replay, unindexable, normalized lookups, API version) | `ModelCatalogTests` (8), `ModelsListProjectionTests` (3), `OperatorRoutesTests.ModelsMatchesTheFixtureBytesOnBothPaths`, `LazyModelLoadFailureMapsToTheStatusTable`, `LazyModelLoadPassesTheUpstreamRateLimitStatusAndRetryAfter` |
| Operator routes (`/`, `/health` before/after, `/token` body non-empty with no extra token exchange, `/usage` loopback matrix, verbatim bytes, invalid JSON, upstream error, transport failure, `/v1` 404) | `OperatorRoutesTests`, `UsageTransportFailureUsesTheErrorEnvelope`, `LazyModelLoadTransportFailureUsesTheErrorEnvelope`, `LoopbackPeerTests` (3) |
| Env proxy (proxy-from-env table, lowercase, all_proxy, no scheme, `*`, suffixes, `host:port`, whitespace, IPv6, loopback, user info, one stub entry per named client, refusals) | `UpstreamProxyFromEnvTests`, `EnvProxyTests` (real-socket tests incl. Basic proxy auth, `--proxy-env` flag, and Off with `HTTP_PROXY` set) |
| Banner (exact SGR bytes, padding, colour rule, before-bind probe, occupied port, store login, trailing-slash endpoint, env/file/legacy fallbacks) | `StartupBannerTests` (8), `BannerDrainTests.BannerAppearsOnlyAfterThePortAcceptsAndNamesTheEndpointAndFallbacks`, `BannerNamesTheStoreLoginAndStripsTheEndpointTrailingSlash`, `BannerUsesFallbackValuesFromEnvironmentAndFile`, `OccupiedPortExitsOneWithNoBanner` |
| Drain (held S2 completes with `[DONE]`, refuses new connections, cap warns and exits, a client disconnect during the drain never warns, graceful message) | `BannerDrainTests.DrainLetsAHeldStreamFinishWithDone`, `DrainCapWarnsAndStillStops`, `AClientDisconnectDuringDrainDoesNotWarn`; smoke case 4 |
| Verbose and secrets | `ConfigCommandTests.VerboseDumpHasOneLinePerOptionAndNeverPrintsTheToken`, `VerboseDumpTagsTheStoreTokenSource`, `WithoutVerboseThereIsNoDump`, `LegacyConfigTokenIsNotATokenOrigin`, `VerboseDumpMasksEditorVersionUrlUserInfoOnBothStreams` (16 rows), `GhcpOptionsDumpTests.EveryUrlOptionIsMaskedWithItsSource` / `MaskUserInfoNeverLeavesACredentialBehind` (25 rows); `SecretHygieneTests` (2) |
| Catalog startup failure, CLI termination budget (35 s > 30 s drain cap, asserted) | `BannerDrainTests.CatalogStartupFailureExitsOne`, `GhcpCliTests.ParserTerminationCannotCutTheThirtySecondDrain`, `TheCliTerminationBudgetExceedsTheDrainCap` |
| Loopback test guard | `OutboundGuardTests.NonLoopbackDestinationsAreBlocked`, `ProductHttpClientAppliesTheConfiguredSocketsHandler`; every HostTests sockets client configures `OutboundGuard.Configure` |
| Trust | moved to Goal 0004c (cut). |

## Smoke (published AOT binary, this host, win-x64)

`CI= NuGetAudit=false dotnet fsi build.fsx -- smoke --no-publish` -> exit 0, 20 checks:

```text
PASS m365 duplicate backend (exit 2, ghcp: --auth-backends contains duplicate backend 'winrt'.)
PASS m365 removed helper flag (exit 2, normal unknown-option exit 2)
PASS m365 backend status (exit 0, winrt Ready / msal Unavailable)
PASS chat-non-stream /chat/completions (status 200, 457 bytes)
PASS chat-stream /chat/completions (status 200, 49301 bytes, [DONE] true)
PASS chat-non-stream /v1/chat/completions (status 200, 457 bytes)
PASS chat-stream /v1/chat/completions (status 200, 49301 bytes, [DONE] true)
PASS upstream-500 passthrough (status 500, body {"error":{"message":"mock upstream error","type":"upstream_error"}})
PASS upstream-429 passthrough (status 429, body {"error":{"message":"mock upstream error","type":"upstream_error"}})
PASS refused-upstream 500 error (status 500, type error)
PASS rejected-token-exchange exit (exit 1, token leaked false)
PASS non-loopback bind warning (exit 1, warn binding 0.0.0.0)
PASS auth device-flow pending,token (exit 0, dpapi:v1: true)
PASS start from store chat S1 (status 200, 457 bytes)
PASS revokeCopilotTokens replay S1 (status 200, exchanges 2)
PASS import-ghc-proxy fixture (exit 0, sourceUnchanged=true)
PASS Goal 0004 BOM config, operator routes and banner (one config warning, operator routes OK, TCP connected after banner)
PASS Goal 0004 config hard failures (accountRouting exit 1; gheDomain exit 1)
PASS Goal 0004 env proxy and NO_PROXY (S1 200 through the stub (2 proxy entries); S1 200 with NO_PROXY (0 proxy entries))
PASS Goal 0004 held S2 graceful drain (GenerateConsoleCtrlEvent(1, <pid>) succeeded; stdout: Shutting down gracefully...; S2 [DONE]; exit 0 in 0.05 s)
SMOKE: PASS (20 checks)
```

Windows signal evidence: `GenerateConsoleCtrlEvent(1, <pid>)` returned success; `Shutting down gracefully...` was
observed on stdout **before** the stream gate was released; the client received `data: [DONE]` and the process
exited 0 in 0.05 s. The apply round re-ran the host smoke only; the Linux non-root container smoke was last
recorded on the pre-apply tree (17 checks, exit 0, `kill(pid, SIGINT)` and `kill(pid, SIGTERM)`), and CI
re-runs it on every RID after the rebase. macOS signal branches are implemented in `Smoke.fs` and run in CI.

## --verbose dump (no secrets)

```text
ghcp: debug: port=1 (command line)
ghcp: debug: host=127.0.0.1 (default)
ghcp: debug: accountType=individual (default)
ghcp: debug: verbose=true (command line)
ghcp: debug: upstreamProxyMode=Off (default)
ghcp: debug: githubApiBaseUrl=https://api.github.com/ (default)
ghcp: debug: githubBaseUrl=https://github.com/ (default)
ghcp: debug: editorVersionUrl=https://aur.archlinux.org/cgit/aur.git/plain/PKGBUILD?<redacted> (default)
ghcp: debug: editorVersionLocalProbe=true (default)
ghcp: debug: modelFallback.claudeOpus=claude-opus-5.5 (default)
ghcp: debug: modelFallback.claudeSonnet=claude-sonnet-5.5 (default)
ghcp: debug: modelFallback.claudeHaiku=claude-haiku-5.5 (default)
ghcp: debug: githubToken=<set> (command line)
```

The GitHub token value never appears; `ConfigCommandTests.VerboseDumpHasOneLinePerOptionAndNeverPrintsTheToken`
asserts the same against a fake token. User info is masked on every URL option (r3 P1-1):
`GhcpOptionsDumpTests.EveryUrlOptionIsMaskedWithItsSource` reflects over `GhcpOptions`, puts a
`https://u:SECRETPW@example.test/x` value into each URL-shaped option (the `Sourced<Uri>` pair and every
`Sourced<string>` named `*Url`), and fails if the secret reaches the dump; it also pins the audited list.
`GhcpOptionsDump.MaskUserInfo(string)` is built from an allowlist (r5 P1-1, P2-1): only an absolute
`http`/`https` URI is printed, and its text is assembled from scheme, `***@` for any user info, host,
non-default port, path, and `?<redacted>` / `#<redacted>`. Everything else is printed as `<redacted>`, never
echoed and never scanned for `@` (r4 P1-1: `https://u:SECRETPW@[bad/a@b`, `https://u:SECRETPW@[bad?q=a@b` and
`@SECRETPW` leaked because a later `@` defeated the authority check; r5 P1-1: `C:\u:SECRETPW@x`,
`\\host\u:SECRETPW@x`, `/u:SECRETPW@host/x`, `foo:`, `news:`, `urn:` and `user:SECRETPW@proxy.example.com:8080`
leaked through the same echo because a non-hierarchical URI has no authority to mask).
`ConfigCommandTests.VerboseDumpMasksEditorVersionUrlUserInfoOnBothStreams` runs the real parser with
`GHCP_EDITOR_VERSION_URL` set to a parsable value, the malformed values, the non-http shapes and a query and
fragment carrying the secret; it asserts the exact dumped value (`https://***@editor.test/x`,
`https://***@h/x?<redacted>`, `https://h/x#<redacted>`, `<redacted>`, verbatim) on stderr and no `SECRETPW` on
either stream.

The shipped AOT `artifacts/publish/win-x64/ghcp.exe` from the gate run was probed with an isolated `GHCP_HOME`
and loopback only (`start --verbose --github-token ghu_FAKE_r5_0001 --github-api-base-url
http://127.0.0.1:9 --github-base-url http://127.0.0.1:9`): all 15 rows exit 1, print exactly
`ghcp: debug: editorVersionUrl=<expected> (environment)` on stderr, and count zero `SECRETPW` on stdout and
stderr (`r5fix-04-exe.txt`). The rows are `C:\u:SECRETPW@x`, `\\host\u:SECRETPW@x`, `news:`, `foo:`, `urn:`,
`user:SECRETPW@proxy.example.com:8080`, `/u:SECRETPW@host/x`, the query and fragment cases,
`https://u:SECRETPW@editor.test/x`, `https://h:8443/p` (verbatim), `https://u:SECRETPW@[::1]:8443/x`, and the
three r4 rows.

## Test port allocation (r3 P1-2)

The in-process start tests no longer probe a free port and release it: `StartCommandOptions.BindEphemeralPort`
lets `BannerDrainTests` (4 tests, 5 calls) and `EnvProxyTests` (2 calls) bind `127.0.0.1:0` and read the bound
URL back from `IServerAddressesFeature` before the banner is written. `HostFixture.FindFreePort` remains only
for the child process. The CLI keeps `--port 0` = exit 2 (Goal 0004) and the port has no env or config source
(`GhcpOptionsResolver.ResolvePort` is the CLI value or the default), so a separate process cannot be told to
bind 0 without adding an option source the goal's precedence table does not have; the `GhcpCliTests` child
instead retries a fresh port at most three times when it exits with address-in-use before its banner.
Mutations `r3fix-02a` (seam ignored; `BannerAppearsOnlyAfter…` fails because the configured port it occupies is
taken) and `r3fix-02b` (banner keeps the pre-bind URL; the probe connects to port 0) show the tests fail without
the fix.

## Dated probes

- **zod 4.6.7** (ghc-proxy's `node_modules`), 2026-12-16:
  `node -e 'const p=require("zod/package.json");const {z}=require("zod");const b=z.boolean(),i=z.number().int(),pos=z.number().int().positive();console.log(JSON.stringify({zod:p.version,falseString:b.safeParse("false").success,nullBoolean:b.safeParse(null).success,fivePointZero:i.safeParse(5.0).success,fiveExp:i.safeParse(5e0).success,oneE400:i.safeParse(1e400).success,two53:i.safeParse(2**53).success,zero:pos.safeParse(0).success,fivePositive:pos.safeParse(5.0).success}))'`
  -> `{"zod":"4.6.7","falseString":false,"nullBoolean":false,"fivePointZero":true,"fiveExp":true,"oneE400":false,"two53":false,"zero":false,"fivePositive":true}`.
  This pins the reader's strict types and integer rules.
- **IDNA / `domainToASCII` + `net.isIP`**, Node v26.15.0, 2026-12-16, against ghc-proxy `a2ace26`
  `src/lib/account-routing.ts:48-65`. The exact generating one-liner is stored in
  `tests/Ghcp.CodecTests/Fixtures/GhcpConfiguration/domain-to-ascii.json` (`probe.command`) and repeats here:

  ```text
  node -e 'const{domainToASCII}=require("node:url");const net=require("node:net");const D=/^(?!-)[a-z0-9-]{1,63}(?<!-)$/;const I=["127.1","0x7f000001","1.2.3","0x","foo.123","1.2.3.4.5","foo.0x10","foo.0X10","foo.0x","foo.09","foo.0x1g","a%41.localhost","ＡＢＣ.com","bücher.ch","A.localhost.","-a.localhost","a..b","[::1]","a_b.localhost","foo.localhost","example.com","a.b-c.d","9.example","x.0x1G","%41.example","A.Example.COM","foo..bar","","abc\n.com","abc\r.com","abc\t.com","a\n.","a\n-b.localhost","a b.localhost","café","a٣","\uFEFFfoo.localhost"];const f=v=>{const t=v.trim(),s=t.endsWith(".")?t.slice(0,-1):t,h=domainToASCII(s).toLowerCase();return(!h||h.length>253||net.isIP(h)!==0||h.split(".").some(l=>!D.test(l))) ? "invalid" : h};console.log(JSON.stringify({rows:I.map(input=>({input,result:f(input)}))}))'
  ```

  Rows: `a%41.localhost -> aa.localhost`, `ＡＢＣ.com -> abc.com`, `bücher.ch -> xn--bcher-kva.ch`;
  all number-ending rows invalid; `foo.0x1g` and `foo.localhost` valid; `abc\n.com`, `abc\r.com` and
  `abc\t.com` -> `abc.com` (WHATWG strips ASCII tab/newline); `a\n.` -> `a`; `a\n-b.localhost` ->
  `a-b.localhost`; `a b.localhost` and `a٣` invalid; `café` -> `xn--caf-dma` (ASCII fallback rejects);
  a leading U+FEFF is trimmed by Node (`\ufefffoo.localhost` -> `foo.localhost`) and is rejected by the
  ASCII-only fallback in this build (the row documents the Node result).
  The account-name regex probe (`^[a-z0-9][\w.-]{0,63}$` with `i`) rejects `café`, `a٣`, `aſ` and `a\u212A`;
  `AccountNamesUseTheAsciiWordClassOfNode` pins the same on the product class.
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

- Linux JIT tests (last recorded: 185 Codec + 133 Host) and the 17-check smoke, including SIGINT/SIGTERM, ran
  locally in the non-root container on the pre-apply tree; the apply round and fix rounds 3-5 re-ran the host
  gate only, and the integration round re-ran it on the merged tree (261 codec / 260 host JIT, 261 AOT codec,
  20-check host smoke). macOS JIT/AOT/smoke runs only in
  CI; this host is win-x64. The guard/format/slice/platform checks are host-independent and run in the gate.
- `gate` is the local run recorded here; the PR CI run id is added by the merge step.
- The branch is not rebased onto 0003 (review P2-7): this fix round is forbidden to commit, rewrite or stash;
  the operator rebases the stacked branch after the prerequisite merges and re-runs CI.
- Admin-token Windows DACL verification was not available locally (UAC-filtered session); the fix targets the
  GitHub administrator runner, and the next PR CI run confirms it.
- Upstream trust and SOCKS5 are Goal 0004c (cut).
- The drain-cap warning is emitted by `ShutdownDrainTracker` only for an in-flight request aborted at or after
  the drain cap elapsed (`TimeProvider`), so a client that disconnects during the drain warns nothing. A
  request that finishes before the cap warns nothing; the held-stream test uses a 500 ms cap with
  `FakeTimeProvider` and asserts the warning deterministically, and `AClientDisconnectDuringDrainDoesNotWarn`
  pins the client-disconnect case.
- `--port` values are validated in the handler, not by System.CommandLine; `Option<string>` is deliberate so
  the message names the raw value exactly.
- The mock's `--connect-proxy` stub is plain TCP, loopback-only; it is a test double, not an HTTP proxy
  implementation (no keep-alive correctness beyond byte relay, no TLS).
