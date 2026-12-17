# Goal 0004 evidence - config pipeline, catalog, operator routes, env proxy, banner and drain

Branch: `feat/0004-config-catalog-operator-routes`; base `51d7b53`, review head `973b4ae`, plus the
uncommitted fix-round-1, apply-round (accepted simplify findings), fix-round-3 (accepted r3 review findings),
fix-round-4, fix-round-5 (accepted r4 and r5 review findings), the integration of `origin/main`
`ba31441` (Goal 0002b egress guard merged) and fix-round-6 (Codex review on `83ef7c1`: the mutation logs
move into the repository and `auth` applies the resolved environment proxy) and fix-round-7 (Codex review on
`5142f9d`: a `null` catalog entry maps to the controlled catalog error, the auth-env-proxy mutation is
re-run on the committed head, and the proxy tests delete the temp log directories they create) and
fix-round-8 (Opus r9 P2-1 and Codex P2 on `0103770`: a lone-surrogate catalog string maps to the
controlled catalog error, and proxy credentials are keyed by scheme, host and effective port) and
fix-round-9 (Opus r10 F1/F2: the credential table is built once by `Create`, so concurrent requests only
read it, and a host test proves the per-proxy key under concurrent lookups) trees. Host:
Windows 11 (win-x64), .NET SDK 11.0.101; Node v26.15.0; Linux container checks in Docker. The counts and
gate block below are from the fix-round-9 tree.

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
| JIT CodecTests | `NuGetAudit=false dotnet test tests/Ghcp.CodecTests -c Release` | 0, 272/272 |
| JIT HostTests | `NuGetAudit=false dotnet test tests/Ghcp.HostTests -c Release` | 0, 269/269 |
| Linux container JIT tests (non-root `1000:1000`) | `dotnet test tests/Ghcp.CodecTests -c Release -p:RestoreLockedMode=true`; `dotnet test tests/Ghcp.HostTests -c Release -p:RestoreLockedMode=true` | not re-run in the apply or fix-round-3 work; last recorded on the pre-apply tree: 0, Codec 185/185; Host 133/133 |
| Linux container smoke (non-root `1000:1000`) | `dotnet fsi --exec build.fsx smoke --no-publish` | not re-run in the apply or fix-round-3 work; last recorded 0, 17 checks |
| Harness compile | `CI= NuGetAudit=false dotnet fsi build.fsx -- harness-compile` | 0 (host exports `CI=true`, which demands the pinned .NET 10 SDK 10.0.405; with `CI=` the harness compiles against ref pack 10.0.16 without a download) |
| Smoke, published binaries | `CI= NuGetAudit=false dotnet fsi build.fsx -- smoke --no-publish` | 0, 20 checks (13 from 0001/0003 + 4 from 0004 + 3 from 0019) |
| Full gate | `CI= NuGetAudit=false dotnet fsi build.fsx gate` | 0, 19/19 checks PASS |

The 0002b egress detector reports 0 violations and 0 pending activities for every suite it now wraps:
codec 272 tests (`2` loopback connects), host 269 tests (`107` loopback connects), and the AOT codec run
(`2` loopback connects), all with `self-check passed`. The canary (`test-egress`) passes 30/30 cases.
The 28 codec cases from 0002b are its `EgressClassifierTests` (26, parameterized) and `InFlightTrackerTests`
(2), and the two host cases are `AuthEnvProxyTests`; fix-round-7 adds
`ModelCatalogTests.ANullCatalogEntryFailsTheLazyPathAndStartup` (codec 262 from 261) and
`CatalogNullEntryTests` (two host cases with real loopback sockets, host 264 from 262, 93 loopback connects
from 88). Fix-round-8 adds 10 codec cases (six lone-surrogate parameter rows, one `supported_endpoints`
row and three credential-key rows; codec 272 from 262) and four host cases (`CatalogInvalidStringTests` 3,
`ProxyCredentialTests` 1; host 268 from 264, 107 loopback connects from 93). Fix-round-9 adds one host
case (`ProxyCredentialTests.ConcurrentRequestsKeepEachSchemesOwnProxyCredential`, no sockets; host 269
from 268, 107 loopback connects unchanged).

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
PASS loc-guard        0 findings, 323 source files
PASS naming-guard     0 findings, 289 C# files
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
PASS test             codec: 272 tests, 0 failed (egress 0 violations, 2 loopback connects); host: 269 tests, 0 failed (egress 0 violations, 107 loopback connects)
PASS test-aot         JIT 272/0 failed; AOT 272/0 failed (31.85 MB)  -> equal counts, both egress clean
PASS test-egress      30 cases, 0 failed
PASS smoke            20 smoke checks
```

`build`/`format`/`harness-compile`/guards/`test`/`test-aot`/`test-egress`/`smoke` all PASS (19 checks). The JIT
and AOT CodecTests counts are equal (272). No IL2xxx/IL3xxx warning: `build` is `warnaserror` and `test-aot` passed.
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

## Mutation proofs

The round-6 mutations were re-run alone on head `83ef7c1` against a clean tree, then restored before
their green re-run; the raw stdout+stderr pairs are under
`docs/evidence/0004-config-catalog-operator-routes/mutations/`. A red log starts with `commit:`,
`command:`, `mutation: <path>:<line>`, `- <old>` and `+ <new>`; a green log with `commit:`,
`command:` and `restored: <path>:<line>`. TUnit renders a parameterized argument's ASCII dots as `·`,
so the cites below copy that rendering. All 64 round-6 re-run mutations built cleanly and failed in an
assertion; every restored green run passed, and so did the two fix-round-7 pairs, the two fix-round-8
pairs and the re-recorded fix-round-9 proxy pair. TUnit runs carry
`--output detailed --show-test-results all`; the `r4fix-01b` and `r5fix-01b` pairs are the exception
(`VerboseDumpMasksEditorVersionUrlUserInfoOnBothStreams` runs 16 parameter rows and prints its dump per
case, which would exceed the 64 KiB / 600-line log cap), so their red logs carry the `failed <DisplayName>`
line and their green logs the `failed: 0` summary instead of per-test result lines. `m35` and `m55`
mutate the same line and run the same rewritten
cross-process test, so `m35` is superseded and says `not run`. The `auth-env-proxy` pair records the
commit at capture; fix-round-7 re-ran it on `5142f9d` against a clean tree, so the header matches the
commit that holds its `-` line. The `null-entry` pair carries a `tree:` line: the stage forbids
committing, so it ran on the fix-round-7 tree (HEAD `5142f9d` plus the uncommitted guard and tests),
and the `-` line is the guard this round adds. The proxy tests' temp log directories now come from
`ProxyLogDirectory`, which deletes them; a snapshot of the temp directory before and after the
`AuthEnvProxyTests` and `EnvProxyTests` runs shows no new `ghcp-*` directory. The fix-round-8 pairs carry
the same `tree:` disclosure on the fix-round-8 tree. The fix-round-9 proxy pair re-ran on the fix-round-9
tree, where `Create` builds the credential table once: its red log shows the three credential-key rows and
both host tests failing — the two-stub loopback test now dies at startup because the shared host key hands
it the other proxy's credential — so all five are cited.

| Id | Mutation | Test | Red log | Green log | Result |
|---|---|---|---|---|---|
| `m01` | `src/Ghcp/Features/GhcpConfiguration/ConfigFileReader.cs:39` BOM strip disabled | `Ghcp.CodecTests.ConfigFileReaderTests.ByteOrderMarkIsStrippedAndTheFileIsParsedNormally` | [red](0004-config-catalog-operator-routes/mutations/m01.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m01.green.txt) | red |
| `m02` | `src/Ghcp/Features/GhcpConfiguration/ConfigFileReader.cs:172` parse-failure substring renamed | `Ghcp.CodecTests.ConfigFileReaderTests.MalformedAccountRoutingTextFailsNamingTheKey` | [red](0004-config-catalog-operator-routes/mutations/m02.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m02.green.txt) | red |
| `m03` | `src/Ghcp/Features/GhcpConfiguration/ConfigFileReader.cs:71` first duplicate wins | `Ghcp.CodecTests.ConfigFileReaderTests.DuplicateKeysKeepTheLastValue` | [red](0004-config-catalog-operator-routes/mutations/m03.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m03.green.txt) | red |
| `m04` | `src/Ghcp/Features/GhcpConfiguration/ConfigFileReader.cs:13` depth limited to 64 | `Ghcp.CodecTests.ConfigFileReaderTests.Depth1000ParsesAndDepth1100TakesTheParseFailurePath` | [red](0004-config-catalog-operator-routes/mutations/m04.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m04.green.txt) | red |
| `m05` | `src/Ghcp/Features/GhcpConfiguration/ConfigFileReader.cs:123` whole-file fallback | `Ghcp.CodecTests.GhcpConfigResilienceTests.InvalidBooleanLeavesTheValidSibling` | [red](0004-config-catalog-operator-routes/mutations/m05.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m05.green.txt) | red |
| `m06` | `src/Ghcp/Features/GhcpConfiguration/ConfigFileReader.cs:103` invalid field drops its siblings | `Ghcp.CodecTests.GhcpConfigResilienceTests.AllInvalidKeysGoIntoOneWarningAndValidFieldsAreKept` | [red](0004-config-catalog-operator-routes/mutations/m06.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m06.green.txt) | red |
| `m07` | `src/Ghcp/Features/GhcpConfiguration/ConfigFileReader.cs:80` accountRouting hard-fail disabled | `Ghcp.CodecTests.AccountRoutingTests.InvalidShapesFailNamingTheKey({"baseHostname":"bad host!","defaultAccount":"x"})` | [red](0004-config-catalog-operator-routes/mutations/m07.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m07.green.txt) | red |
| `m08` | `src/Ghcp/Features/GhcpConfiguration/ConfigFileReader.cs:81` m365 hard-fail disabled | `Ghcp.CodecTests.M365ConfigurationTests.InvalidEndpointFailsNamingTheKey("https://notoffice·com/api/v1/llmapi")` | [red](0004-config-catalog-operator-routes/mutations/m08.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m08.green.txt) | red |
| `m09` | `src/Ghcp/Features/GhcpConfiguration/DnsHostname.cs:23` ASCII tab and newline strip removed | `Ghcp.CodecTests.AccountRoutingTests.EveryCorpusRowMatchesOrTakesTheDocumentedAsciiFallback` | [red](0004-config-catalog-operator-routes/mutations/m09.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m09.green.txt) | red |
| `m10` | `src/Ghcp/Features/GhcpConfiguration/AccountRoutingName.cs:27` account regex back to the Unicode word class | `Ghcp.CodecTests.AccountRoutingTests.AccountNamesUseTheAsciiWordClassOfNode(café)` | [red](0004-config-catalog-operator-routes/mutations/m10.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m10.green.txt) | red |
| `m11` | `src/Ghcp/Features/StartCommand/StartCommand.cs:298` gheDomain refusal removed | `Ghcp.HostTests.ConfigCommandTests.StartAndAuthRefuseANonEmptyGheDomain` | [red](0004-config-catalog-operator-routes/mutations/m11.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m11.green.txt) | red |
| `m12` | `src/Ghcp/Features/GhcpConfiguration/GhcpOptionsResolver.cs:31` pending-key warning removed | `Ghcp.CodecTests.GhcpOptionsResolverTests.PendingKeysWarnOnce` | [red](0004-config-catalog-operator-routes/mutations/m12.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m12.green.txt) | red |
| `m13` | `src/Ghcp/Features/GhcpConfiguration/GhcpConfigKeyRegistry.cs:88` registry entry without an owner | `Ghcp.CodecTests.GhcpConfigResilienceTests.EveryRegistryKeyHasAnOwnerAndTheNamesAreUnique` | [red](0004-config-catalog-operator-routes/mutations/m13.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m13.green.txt) | red |
| `m14` | `src/Ghcp/Features/GhcpConfiguration/GhcpOptionsResolver.cs:90` GHCP_EXTRA_CA_CERTS pending warning suppressed | `Ghcp.CodecTests.GhcpOptionsResolverTests.ExtraCaCertsPathIsReportedPendingInFileAndEnvironment` | [red](0004-config-catalog-operator-routes/mutations/m14.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m14.green.txt) | red |
| `m15` | `src/Ghcp/Features/GhcpConfiguration/IntegerArguments.cs:12` the parser strips a leading sign | `Ghcp.HostTests.GhcpCliTests.InvalidPortValuesExitTwoNamingTheRawValue(+80)` | [red](0004-config-catalog-operator-routes/mutations/m15.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m15.green.txt) | red |
| `m16` | `src/Ghcp/Hosting/GhcpCli.cs:48` parse errors mapped back to exit 1 | `Ghcp.HostTests.GhcpCliTests.ParseErrorsExitTwoAndKeepTheMessageOnStderr(start, --bogus)` | [red](0004-config-catalog-operator-routes/mutations/m16.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m16.green.txt) | red |
| `m17` | `src/Ghcp/Features/ModelCatalog/ModelCatalog.cs:63` the single-flight claim never publishes | `Ghcp.CodecTests.ModelCatalogTests.TenConcurrentColdRequestsMakeOneUpstreamFetch` | [red](0004-config-catalog-operator-routes/mutations/m17.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m17.green.txt) | red |
| `m18` | `src/Ghcp/Features/ModelsList/ModelsListProjection.cs:36` owned_by renamed | `Ghcp.CodecTests.ModelsListProjectionTests.ProjectionMatchesTheFixtureByteForByte` | [red](0004-config-catalog-operator-routes/mutations/m18.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m18.green.txt) | red |
| `m19` | `src/Ghcp/Features/UpstreamDispatch/UpstreamFailureException.cs:79` the retry-after reader looks up the wrong header | `Ghcp.HostTests.OperatorRoutesTests.UsageUpstreamErrorUsesTheEnvelopeAndRetryAfter` | [red](0004-config-catalog-operator-routes/mutations/m19.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m19.green.txt) | red |
| `m20` | `src/Ghcp/Kernel/LoopbackPeer/LoopbackPeer.cs:26` the predicate accepts only 127.0.0.1 | `Ghcp.HostTests.OperatorRoutesTests.TokenAndUsageAreServedFromEveryLoopbackForm` | [red](0004-config-catalog-operator-routes/mutations/m20.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m20.green.txt) | red |
| `m21` | `src/Ghcp/Features/TokenStatus/TokenStatusEndpoint.cs:10` the loopback filter is removed | `Ghcp.HostTests.OperatorRoutesTests.NonLoopbackAndMissingPeersGetTheExactForbiddenBody` | [red](0004-config-catalog-operator-routes/mutations/m21.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m21.green.txt) | red |
| `m22` | `src/Ghcp/Features/UsageStatus/UsageStatusHandler.cs:41` the transport catch matches the cancellation path | `Ghcp.HostTests.OperatorRoutesTests.UsageTransportFailureUsesTheErrorEnvelope` | [red](0004-config-catalog-operator-routes/mutations/m22.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m22.green.txt) | red |
| `m23` | `src/Ghcp/Features/ModelsList/ModelsListHandler.cs:36` the transport catch matches the cancellation path | `Ghcp.HostTests.OperatorRoutesTests.LazyModelLoadTransportFailureUsesTheErrorEnvelope` | [red](0004-config-catalog-operator-routes/mutations/m23.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m23.green.txt) | red |
| `m24` | `src/Ghcp/Features/UpstreamDispatch/CopilotHttpClientSetup.cs:74` SocketsHttpHandler stops using the proxy | `Ghcp.HostTests.EnvProxyTests.ProxyFromEnvironmentRoutesTheExchangeCatalogAndChatThroughTheStub` | [red](0004-config-catalog-operator-routes/mutations/m24.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m24.green.txt) | red |
| `m25` | `src/Ghcp/Features/UpstreamProxyFromEnv/UpstreamProxyFromEnv.cs:30` NO_PROXY is stored as null | `Ghcp.CodecTests.UpstreamProxyFromEnvTests.NoProxyWildcardBypassesEverything` | [red](0004-config-catalog-operator-routes/mutations/m25.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m25.green.txt) | red |
| `m26` | `src/Ghcp/Features/UpstreamProxyFromEnv/UpstreamProxyFromEnv.cs:166` the uppercase variable is read first | `Ghcp.CodecTests.UpstreamProxyFromEnvTests.LowercaseVariableWinsOverUppercase` | [red](0004-config-catalog-operator-routes/mutations/m26.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m26.green.txt) | red |
| `m27` | `src/Ghcp/Features/UpstreamProxyFromEnv/UpstreamProxyFromEnv.cs:186` the parse error echoes the raw URL | `Ghcp.HostTests.EnvProxyTests.BadProxyVariablesExitOneNamingTheVariableWithoutUserInfo(http://u:p@[::bad)` | [red](0004-config-catalog-operator-routes/mutations/m27.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m27.green.txt) | red |
| `m28` | `src/Ghcp/Features/StartCommand/StartCommand.cs:181` the env proxy failure falls back to direct | `Ghcp.HostTests.EnvProxyTests.BadProxyVariablesExitOneNamingTheVariableWithoutUserInfo(socks4://u:p@h:1)` | [red](0004-config-catalog-operator-routes/mutations/m28.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m28.green.txt) | red |
| `m29` | `src/Ghcp/Platform/ConsoleColorSupport.cs:31` the Windows colour rule inverted | `Ghcp.CodecTests.StartupBannerTests.WindowsWithoutDumbTermIsColoured` | [red](0004-config-catalog-operator-routes/mutations/m29.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m29.green.txt) | red |
| `m30` | `src/Ghcp/Features/StartCommand/StartupBanner.cs:45` label padding 12 lowered to 11 | `Ghcp.CodecTests.StartupBannerTests.ColouredBannerMatchesConsolaBytes` | [red](0004-config-catalog-operator-routes/mutations/m30.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m30.green.txt) | red |
| `m31` | `src/Ghcp/Features/StartCommand/StartCommand.cs:265` the banner is written before the bind | `Ghcp.HostTests.BannerDrainTests.BannerAppearsOnlyAfterThePortAcceptsAndNamesTheEndpointAndFallbacks` | [red](0004-config-catalog-operator-routes/mutations/m31.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m31.green.txt) | red |
| `m32` | `src/Ghcp/Features/GhcpConfiguration/ModelFallbackSelection.cs:46` the legacy fallback rule can never fire | `Ghcp.HostTests.BannerDrainTests.BannerAppearsOnlyAfterThePortAcceptsAndNamesTheEndpointAndFallbacks` | [red](0004-config-catalog-operator-routes/mutations/m32.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m32.green.txt) | red |
| `m33` | `src/Ghcp/Features/StartCommand/StartCommand.cs:429` the endpoint keeps its trailing slash | `Ghcp.HostTests.BannerDrainTests.BannerNamesTheStoreLoginAndStripsTheEndpointTrailingSlash` | [red](0004-config-catalog-operator-routes/mutations/m33.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m33.green.txt) | red |
| `m34` | `src/Ghcp/Hosting/GhcpApplication.cs:34` the shutdown timeout is forced to zero | `Ghcp.HostTests.BannerDrainTests.DrainLetsAHeldStreamFinishWithDone` | [red](0004-config-catalog-operator-routes/mutations/m34.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m34.green.txt) | red |
| `m35` | `src/Ghcp/Hosting/GhcpCli.cs:12` the CLI termination budget drops to 2 s | `Ghcp.HostTests.GhcpCliTests.ParserTerminationCannotCutTheThirtySecondDrain` | not run | not run | not run |
| `m36` | `src/Ghcp/Hosting/ShutdownDrainTracker.cs:57` the stopping check matches, so the cap warning is suppressed | `Ghcp.HostTests.BannerDrainTests.DrainCapWarnsAndStillStops` | [red](0004-config-catalog-operator-routes/mutations/m36.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m36.green.txt) | red |
| `m37` | `src/Ghcp/Features/GhcpConfiguration/GhcpOptionsDump.cs:39` the token source is pinned to Environment | `Ghcp.HostTests.ConfigCommandTests.VerboseDumpTagsTheStoreTokenSource` | [red](0004-config-catalog-operator-routes/mutations/m37.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m37.green.txt) | red |
| `m38` | `src/Ghcp/Features/StartCommand/StartCommand.cs:234` the verbose path prints the token | `Ghcp.HostTests.ConfigCommandTests.VerboseDumpHasOneLinePerOptionAndNeverPrintsTheToken` | [red](0004-config-catalog-operator-routes/mutations/m38.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m38.green.txt) | red |
| `m39` | `src/Ghcp/Features/StartCommand/StartCommand.cs:232` the dump no longer requires --verbose | `Ghcp.HostTests.ConfigCommandTests.WithoutVerboseThereIsNoDump` | [red](0004-config-catalog-operator-routes/mutations/m39.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m39.green.txt) | red |
| `m40` | `tests/Ghcp.HostTests/OutboundGuard.cs:32` the guard throws a type callers cannot classify | `Ghcp.HostTests.OutboundGuardTests.NonLoopbackDestinationsAreBlocked(http://192·0·2·1:9/)` | [red](0004-config-catalog-operator-routes/mutations/m40.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m40.green.txt) | red |
| `m41` | `src/Ghcp/Features/UpstreamDispatch/CopilotHttpClientSetup.cs:78` the sockets hook is not invoked | `Ghcp.HostTests.OutboundGuardTests.ProductHttpClientAppliesTheConfiguredSocketsHandler` | [red](0004-config-catalog-operator-routes/mutations/m41.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m41.green.txt) | red |
| `m42` | `src/Ghcp/Features/StartCommand/StartCommand.cs:179` Off mode still builds the env proxy | `Ghcp.HostTests.EnvProxyTests.OffModeNeverReadsTheProxyVariables` | [red](0004-config-catalog-operator-routes/mutations/m42.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m42.green.txt) | red |
| `m43` | `src/Ghcp/Features/GhcpConfiguration/GhcpOptionsResolver.cs:132` the --proxy-env flag is ignored | `Ghcp.HostTests.EnvProxyTests.ProxyEnvFlagRoutesTheExchangeCatalogAndChatThroughTheStub` | [red](0004-config-catalog-operator-routes/mutations/m43.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m43.green.txt) | red |
| `m44` | `src/Ghcp/Features/GhcpConfiguration/GhcpOptionsResolver.cs:218` the file value is read in the environment slot | `Ghcp.CodecTests.GhcpOptionsResolverTests.ModelFallbackIsEnvironmentThenFileThenDefaultAndEmptyEnvironmentFallsThrough` | [red](0004-config-catalog-operator-routes/mutations/m44.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m44.green.txt) | red |
| `m45` | `src/Ghcp/Features/GhcpConfiguration/GhcpOptionsResolver.cs:219` an empty environment value counts as set | `Ghcp.CodecTests.GhcpOptionsResolverTests.ModelFallbackIsEnvironmentThenFileThenDefaultAndEmptyEnvironmentFallsThrough` | [red](0004-config-catalog-operator-routes/mutations/m45.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m45.green.txt) | red |
| `m46` | `src/Ghcp/Hosting/GhcpApplication.cs:51` the Copilot client is registered without the proxy | `Ghcp.HostTests.EnvProxyTests.ProxyFromEnvironmentRoutesTheExchangeCatalogAndChatThroughTheStub` | [red](0004-config-catalog-operator-routes/mutations/m46.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m46.green.txt) | red |
| `m47` | `src/Ghcp/Features/GhcpConfiguration/AccountRoutingSchema.cs:51` the duplicate guard never fires | `Ghcp.CodecTests.AccountRoutingTests.InvalidShapesFailNamingTheKey({"baseHostname":"base·localhost","defaultAccount":"x","hostnames":{"A·localhost":"y","a·localhost·":"z"}})` | [red](0004-config-catalog-operator-routes/mutations/m47.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m47.green.txt) | red |
| `m48` | `src/Ghcp/Features/ModelCatalog/ModelCatalog.cs:107` the normalized index is never consulted | `Ghcp.CodecTests.ModelCatalogTests.LookupsUseLastDuplicateAndFirstNormalizedId` | [red](0004-config-catalog-operator-routes/mutations/m48.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m48.green.txt) | red |
| `m49` | `src/Ghcp/Features/GhcpConfiguration/ConfigFileReader.cs:103` break after the invalid field drops its valid sibling | `Ghcp.CodecTests.GhcpConfigResilienceTests.PositiveIntegerRulesRejectAndKeepSiblings({"upstreamQueueConcurrency":0,"upstreamQueueMaxRetries":2}, 2)` | [red](0004-config-catalog-operator-routes/mutations/m49.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m49.green.txt) | red |
| `m50` | `src/Ghcp/Features/GhcpConfiguration/GhcpApiBaseUrl.cs:7` the default API URL changes | `Ghcp.CodecTests.GhcpOptionsResolverTests.DefaultsAreTaggedDefault` | [red](0004-config-catalog-operator-routes/mutations/m50.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m50.green.txt) | red |
| `m51` | `src/Ghcp/Features/TokenStatus/TokenStatusHandler.cs:24` /token writes a JSON null | `Ghcp.HostTests.OperatorRoutesTests.TokenAndUsageAreServedFromEveryLoopbackForm` | [red](0004-config-catalog-operator-routes/mutations/m51.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m51.green.txt) | red |
| `m52` | `src/Ghcp/Features/ModelCatalog/ModelCatalog.cs:70` the post-claim recheck is inverted | `Ghcp.CodecTests.ModelCatalogTests.APublishInsideTheClaimWindowStartsNoSecondFetch` | [red](0004-config-catalog-operator-routes/mutations/m52.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m52.green.txt) | red |
| `m53` | `src/Ghcp/Features/ModelCatalog/ModelCatalog.cs:124` the cold load refreshes the bearer before the GET | `Ghcp.CodecTests.ModelCatalogTests.ColdCacheLoadsOnceAndCarriesTheModelsApiVersion` | [red](0004-config-catalog-operator-routes/mutations/m53.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m53.green.txt) | red |
| `m54` | `src/Ghcp/Hosting/ShutdownDrainTracker.cs:57` any abort during the drain warns | `Ghcp.HostTests.BannerDrainTests.AClientDisconnectDuringDrainDoesNotWarn` | [red](0004-config-catalog-operator-routes/mutations/m54.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m54.green.txt) | red |
| `m55` | `src/Ghcp/Hosting/GhcpCli.cs:12` the CLI termination budget drops to the 2 s default | `Ghcp.HostTests.GhcpCliTests.ParserTerminationCannotCutTheThirtySecondDrain` | [red](0004-config-catalog-operator-routes/mutations/m55.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m55.green.txt) | red |
| `m56` | `src/Ghcp/Features/GhcpConfiguration/GhcpConfigKeyRegistry.cs:53` the typed key name drifts | `Ghcp.CodecTests.GhcpConfigResilienceTests.EveryTypedKeyRoundTripsIntoItsProperty` | [red](0004-config-catalog-operator-routes/mutations/m56.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m56.green.txt) | red |
| `m57` | `src/Ghcp/Hosting/GhcpCli.cs:12` the termination budget equals the 30 s drain cap | `Ghcp.HostTests.GhcpCliTests.TheCliTerminationBudgetExceedsTheDrainCap` | [red](0004-config-catalog-operator-routes/mutations/m57.red.txt) | [green](0004-config-catalog-operator-routes/mutations/m57.green.txt) | red |
| `r3fix-02a` | `src/Ghcp/Features/StartCommand/StartCommand.cs:243` the ephemeral-port seam is ignored | `Ghcp.HostTests.BannerDrainTests.BannerAppearsOnlyAfterThePortAcceptsAndNamesTheEndpointAndFallbacks` | [red](0004-config-catalog-operator-routes/mutations/r3fix-02a.red.txt) | [green](0004-config-catalog-operator-routes/mutations/r3fix-02a.green.txt) | red |
| `r4fix-01` | `src/Ghcp/Features/GhcpConfiguration/GhcpOptionsDump.cs:64` an unparsable URL is echoed raw | `Ghcp.HostTests.GhcpOptionsDumpTests.MaskUserInfoNeverLeavesACredentialBehind(not a url u:SECRETPW@example·test, <redacted>)` | [red](0004-config-catalog-operator-routes/mutations/r4fix-01.red.txt) | [green](0004-config-catalog-operator-routes/mutations/r4fix-01.green.txt) | red |
| `r4fix-01b` | `src/Ghcp/Features/GhcpConfiguration/GhcpOptionsDump.cs:64` an unparsable URL is echoed raw | `Ghcp.HostTests.ConfigCommandTests.VerboseDumpMasksEditorVersionUrlUserInfoOnBothStreams(@SECRETPW, <redacted>)` | [red](0004-config-catalog-operator-routes/mutations/r4fix-01b.red.txt) | [green](0004-config-catalog-operator-routes/mutations/r4fix-01b.green.txt) | red |
| `r5fix-01` | `src/Ghcp/Features/GhcpConfiguration/GhcpOptionsDump.cs:110` the masked assembly is discarded and the raw URI returned | `Ghcp.HostTests.GhcpOptionsDumpTests.MaskUserInfoNeverLeavesACredentialBehind(https://h/x#SECRETPW, https://h/x#<redacted>)` | [red](0004-config-catalog-operator-routes/mutations/r5fix-01.red.txt) | [green](0004-config-catalog-operator-routes/mutations/r5fix-01.green.txt) | red |
| `r5fix-01b` | `src/Ghcp/Features/GhcpConfiguration/GhcpOptionsDump.cs:110` the masked assembly is discarded and the raw URI returned | `Ghcp.HostTests.ConfigCommandTests.VerboseDumpMasksEditorVersionUrlUserInfoOnBothStreams(https://h/x#SECRETPW, https://h/x#<redacted>)` | [red](0004-config-catalog-operator-routes/mutations/r5fix-01b.red.txt) | [green](0004-config-catalog-operator-routes/mutations/r5fix-01b.green.txt) | red |
| `r5fix-02` | `src/Ghcp/Features/GhcpConfiguration/GhcpOptionsDump.cs:114` the scheme allowlist is dropped | `Ghcp.HostTests.GhcpOptionsDumpTests.MaskUserInfoNeverLeavesACredentialBehind(urn:u:SECRETPW, <redacted>)` | [red](0004-config-catalog-operator-routes/mutations/r5fix-02.red.txt) | [green](0004-config-catalog-operator-routes/mutations/r5fix-02.green.txt) | red |
| `r5fix-03` | `src/Ghcp/Features/GhcpConfiguration/GhcpOptionsDump.cs:102` the query text reaches the dump | `Ghcp.HostTests.GhcpOptionsDumpTests.MaskUserInfoNeverLeavesACredentialBehind(https://u:x@h/x?token=SECRETPW, https://***@h/x?<redacted>)` | [red](0004-config-catalog-operator-routes/mutations/r5fix-03.red.txt) | [green](0004-config-catalog-operator-routes/mutations/r5fix-03.green.txt) | red |
| `auth-env-proxy` | `src/Ghcp/Features/AuthCommand/AuthCommand.cs:179` the auth client registration passes `proxy: null` again | `Ghcp.HostTests.AuthEnvProxyTests.AuthRoutesDeviceCodePollingAndUserLookupThroughTheEnvProxy` | [red](0004-config-catalog-operator-routes/mutations/auth-env-proxy.red.txt) | [green](0004-config-catalog-operator-routes/mutations/auth-env-proxy.green.txt) | red |
| `null-entry` | `src/Ghcp/Features/ModelCatalog/ModelCatalog.cs:159` the null-entry guard never fires | `Ghcp.CodecTests.ModelCatalogTests.ANullCatalogEntryFailsTheLazyPathAndStartup`, `Ghcp.HostTests.CatalogNullEntryTests.StartupWithANullCatalogEntryExitsOneWithTheReason`, `Ghcp.HostTests.CatalogNullEntryTests.LazyModelsLoadOfANullEntryGivesTheErrorEnvelope` | [red](0004-config-catalog-operator-routes/mutations/null-entry.red.txt) | [green](0004-config-catalog-operator-routes/mutations/null-entry.green.txt) | red |
| `catalog-utf16` | `src/Ghcp/Features/ModelCatalog/ModelCatalog.cs:174` the catalog string validation is dropped | `Ghcp.CodecTests.ModelCatalogTests.ALoneSurrogateInACatalogStringIsAControlledCatalogError({"data":[{"id":"\uD800"}]}, the model catalog has an id that is not valid UTF-16)`, `Ghcp.CodecTests.ModelCatalogTests.ALoneSurrogateInACatalogStringIsAControlledCatalogError({"data":[{"id":"m","vendor":{"name":"\uD800"}}]}, the model catalog has a vendor that is not valid UTF-16)`, `Ghcp.HostTests.CatalogInvalidStringTests.StartupWithALoneSurrogateIdExitsOneWithTheReason`, `Ghcp.HostTests.CatalogInvalidStringTests.StartupWithALoneSurrogateVendorExitsOneWithTheReason`, `Ghcp.HostTests.CatalogInvalidStringTests.LazyLoadOfALoneSurrogateVendorGivesTheErrorEnvelopeAndIsNotCached` | [red](0004-config-catalog-operator-routes/mutations/catalog-utf16.red.txt) | [green](0004-config-catalog-operator-routes/mutations/catalog-utf16.green.txt) | red |
| `proxy-credential-key` | `src/Ghcp/Features/UpstreamProxyFromEnv/UpstreamProxyFromEnv.cs:267` proxy credentials are keyed by host only | `Ghcp.CodecTests.UpstreamProxyFromEnvTests.CredentialsDistinguishTheHttpProxyFromTheHttpsProxyAtTheirDefaultPorts`, `Ghcp.CodecTests.UpstreamProxyFromEnvTests.CredentialsDistinguishProxiesBySchemeAndPort`, `Ghcp.CodecTests.UpstreamProxyFromEnvTests.CredentialsDistinguishProxiesOnTwoPortsOfTheSameHost`, `Ghcp.HostTests.ProxyCredentialTests.ConcurrentRequestsKeepEachSchemesOwnProxyCredential`, `Ghcp.HostTests.ProxyCredentialTests.EachProxyStubReceivesItsOwnProxyAuthorization` | [red](0004-config-catalog-operator-routes/mutations/proxy-credential-key.red.txt) | [green](0004-config-catalog-operator-routes/mutations/proxy-credential-key.green.txt) | red |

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
- `m40`'s "guard no longer rejects" form: with the 0002b egress detector merged, disabling the test-side
  guard makes the run attempt `192.0.2.1:9` and fail the session as an egress violation by design, so the
  re-run pins the guard's classified failure instead and no socket leaves loopback.

The outbound-guard probe (`0004-config-catalog-operator-routes/probes/p0-2-outbound-guard-probe.txt`) is a temporary test targeting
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
| Catalog and `/models` (exact bytes, dual path, lazy single flight incl. a publish inside the claim window, 10 sequential failures, 429 retry-after, 401 replay, unindexable incl. a `null` entry and a lone surrogate in `id`, `vendor`, `name` or `supported_endpoints` on both paths, normalized lookups, API version) | `ModelCatalogTests` (11 methods, 16 cases), `ModelsListProjectionTests` (3), `CatalogNullEntryTests` (2, real loopback mock), `CatalogInvalidStringTests` (3, real loopback mock incl. the uncached retry), `OperatorRoutesTests.ModelsMatchesTheFixtureBytesOnBothPaths`, `LazyModelLoadFailureMapsToTheStatusTable`, `LazyModelLoadPassesTheUpstreamRateLimitStatusAndRetryAfter` |
| Operator routes (`/`, `/health` before/after, `/token` body non-empty with no extra token exchange, `/usage` loopback matrix, verbatim bytes, invalid JSON, upstream error, transport failure, `/v1` 404) | `OperatorRoutesTests`, `UsageTransportFailureUsesTheErrorEnvelope`, `LazyModelLoadTransportFailureUsesTheErrorEnvelope`, `LoopbackPeerTests` (3) |
| Env proxy (proxy-from-env table, lowercase, all_proxy, no scheme, `*`, suffixes, `host:port`, whitespace, IPv6, loopback, user info, one stub entry per named client, refusals) | `UpstreamProxyFromEnvTests`, `EnvProxyTests` (real-socket tests incl. Basic proxy auth, `--proxy-env` flag, and Off with `HTTP_PROXY` set) |
| Proxy credentials per proxy (scheme and effective port part of the key, table built once at startup) | `UpstreamProxyFromEnvTests.CredentialsDistinguishTheHttpProxyFromTheHttpsProxyAtTheirDefaultPorts` / `CredentialsDistinguishProxiesBySchemeAndPort` / `CredentialsDistinguishProxiesOnTwoPortsOfTheSameHost`; `ProxyCredentialTests.ConcurrentRequestsKeepEachSchemesOwnProxyCredential` (both schemes resolved before the first lookup, then two concurrent request paths keep their own credential); `ProxyCredentialTests.EachProxyStubReceivesItsOwnProxyAuthorization` (two loopback stubs: the https token exchange carries HTTPS_PROXY's `Proxy-Authorization`, the http catalog and chat carry HTTP_PROXY's) |
| `auth` on the resolved env proxy | `AuthEnvProxyTests.AuthRoutesDeviceCodePollingAndUserLookupThroughTheEnvProxy` (a loopback CONNECT stub in front of a loopback HTTPS device-flow server: device code, poll and `/user` traverse it with `GHCP_USE_ENV_PROXY=1` + `HTTPS_PROXY`), `AuthEnvProxyTests.AuthWithoutTheEnvProxySwitchConnectsDirectly` (`HTTPS_PROXY` set, switch unset: stub log empty and the same three paths served directly) |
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
Mutation `r3fix-02a` (seam ignored; `BannerAppearsOnlyAfter…` fails because the configured port it occupies is
taken) in the mutation table shows the tests fail without the fix.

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

- `parity-matrix.md`: new `routing-idna-ascii` and `catalog-invalid-utf16` deltas; the existing 0004 deltas
  kept; the config row names the hard-fail base URLs and the 0004c trust cut; `--proxy-env` is http/https in
  0004, SOCKS5 in 0004c.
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
  locally in the non-root container on the pre-apply tree; the apply round and fix rounds 3-9 re-ran the host
  gate only, the latest being the fix-round-9 tree (272 codec / 269 host JIT, 272 AOT codec, 20-check host
  smoke). macOS JIT/AOT/smoke runs only in
  CI; this host is win-x64. The guard/format/slice/platform checks are host-independent and run in the gate.
- Proxy credentials are keyed by scheme, host and effective port, and the table is built once by `Create`,
  so a request only reads it. Two variables naming the exact same proxy endpoint with different credentials
  still share one key: an `IWebProxy` lookup receives only the proxy URI, so that irreducible ambiguity
  resolves to the registration the https destination selects instead of varying with request order.
  `NO_PROXY` is still per destination, not per proxy.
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
