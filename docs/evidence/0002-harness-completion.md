# 0002 harness completion — evidence

Implementation date: 2026-12-16. Host: Windows 11, `win-x64`, .NET SDK 11.0.101, 16 logical cores,
gitleaks 8.30.1 on `PATH`, no .NET 10 SDK installed (the .NET 10.0.16 runtime and ref pack are
installed). Base `e8699735a7a9a8542672588e8ecd06dd9e1dc815`; the tree is uncommitted, so the bench
rows and `source.dirty` still describe the 0001 head. The PR CI run is the judging artifact for
cross-RID behavior and is not available before the branch is pushed:
`CI: see the PR checks on the pushed head`. Every command below ran through
`dotnet fsi build.fsx <cmd>` (`fsion` v0.2.0 is still not installed on this host) with
`NuGetAudit=false`, because this host cannot reach `api.nuget.org` (V3) for the audit feed; restores
otherwise run in locked mode. The shell has `CI=true`, so `RestoreLockedMode` is on for every
restore the gate performs.

## Gate results (final run, after the last source edit)

| Command | Exit | Key output |
|---|---|---|
| `dotnet fsi build.fsx gate --group build` | 0 | 3 passed: `build` (Release, warnaserror, locked restore), `format` (no formatting changes), `harness-compile` (`harness compiled for net10.0 with no targeting-pack download (SDK 11.0.101 (pinned .NET 10 SDK 10.0.405 is not installed on this host); ref pack 10.0.16)`) |
| `dotnet fsi build.fsx gate --group guards` | 0 | 10 passed, 0 failed, 0 skipped; `loc-guard` 91 source files, `naming-guard` 60 C# files, `self-test` 46 cases, `secrets` `no leaks` |
| `dotnet fsi build.fsx publish` | 0 | `ghcp.exe: 12.46 MB, 0 IL warnings`; `ghcp-mock.exe: 9.01 MB`; `ghcp-load.exe: 6.24 MB`; `ghcp --version: exit 0`; `ui embedded: false` |
| `dotnet fsi build.fsx gate --group tests --no-publish` | 0 | `test` codec 14 tests / 0 failed, host 30 / 0 failed; `test-aot` `JIT 14 tests/0 failed; AOT 14 tests/0 failed (27.93 MB)`; `smoke` 9 checks |
| `dotnet fsi build.fsx self-test` | 0 | `SELF-TEST: PASS (46 cases)` |
| `dotnet fsi build.fsx gate` | 0 | 16 passed, 0 failed, 0 skipped; `GATE: PASS` (see `gate --json` below) |
| `CI=true dotnet restore Ghcp.slnx --locked-mode` | 0 | default RID graph |
| `CI=true dotnet restore Ghcp.slnx --locked-mode -p:NETCoreSdkPortableRuntimeIdentifier=<rid>` | 0 | win-x64, linux-x64, osx-arm64, linux-arm64, win-arm64 (one run each) |
| `CI=true dotnet restore .harness/Ghcp.Harness.fsproj --locked-mode` | 0 | `.harness/packages.lock.json` is exact (FSharp.Core 11.0.101) |
| `dotnet fsi build.fsx bench micro --job dry` | 0 | `SseFrameReaderBenchmarks.ParseWholePayload: Dry ... | ParseWholePayload | 5.005 ms | NA | 49.38 KB |` |
| `dotnet fsi build.fsx bench compare <before> <after> -- regression pair` | 1 | `compare: regression` |
| `dotnet fsi build.fsx bench compare` stable pair | 0 | `compare: no regression` |
| `dotnet fsi build.fsx bench compare` zero-GC pair | 0 | `0 GCs in 20000 requests; ratio >= 40.00x (floor-limited)` and `p50 ratio >= 16.00x (floor-limited)` |
| `dotnet fsi build.fsx bench report` (twice) | 0 | `report: docs/perf/report.md`, SHA-1 `77c1178a4bef97b870c15cdccdb87c38aa969df8` both times, `cmp` byte-identical |

## Guard -> fixture -> observed verdict

`self-test` runs every guard's `pass` tree (zero findings required) and every `fail-*` tree (the
listed rule id must appear). `filetype-guard` fixtures are untracked, so the self-test scans them
through `FileTypeGuard.scanPaths (Repo.treeFiles <fixture>)`; the gate always scans `git ls-files`.

| Guard | `pass` | `fail` fixture -> rule id observed | Real tree |
|---|---|---|---|
| `platform-guard` | 0 findings (OS checks inside `Platform/Windows`, keyword inside a comment and a string) | `fail-os-check` -> `R9.os-check-outside-platform`; `fail-directive` -> `R9.platform-directive` | 0 |
| `slice-deps-guard` | 0 findings (listed pair) | `fail-unlisted` -> `SLICE.unlisted-dependency` | 0 |
| `workflow-guard` | 0 findings (SHA pins + `# vX.Y.Z`, permissions, telemetry env, tier-1 RIDs, exact `dotnet-version`) | `fail-unpinned` -> `WF.action-unpinned`; `fail-permissions` -> `WF.permissions-missing`; `fail-telemetry` -> `WF.telemetry-env`; `fail-rids` -> `WF.tier1-rids`; `fail-pin` -> `WF.setup-dotnet-pin` | 0 |
| `filetype-guard` | 0 findings | `fail-script` -> `FT.script`; `fail-output` -> `FT.generated-directory` | 0 |
| `lockfile-guard` | 0 findings | `fail-missing-lock` -> `LOCK.missing-lockfile`; `fail-feed` -> `LOCK.feed`; `fail-il-nowarn` -> `LOCK.il-nowarn`; `fail-testhost` -> `LOCK.testhost-codec`; `fail-ui-lock` -> `LOCK.ui-lockfile` | 0 |
| `secret-log-guard` | 0 findings | `fail-token`, `fail-body`, `fail-prompt` -> `SECRETLOG.banned-placeholder` | 0 |
| `secrets` | `Available = true`, `ExitCode = 0`, `no leaks found` | a missing binary is SKIP locally and FAIL with `CI=true` | `no leaks` |
| `naming-guard` R7 | `naming.pass` | `fail-test-class-name` -> `R7.test-class-name`; `fail-fixture-mirror` -> `R7.fixture-mirror` | 0 |

Scanner fixtures (`scanner.fixtures`, 9 files, exact ordered comparison of
`Name<TAB>kind<TAB>top|nested<TAB>partial|plain` plus the namespace): `records` (record,
record struct, record class, generic record), `block-namespace`, `delegates` (tuple return,
`in`/`out` generics, `where T : class`), `constraints` (`where T : class/struct`, `new()`, `typeof`,
`default(T)`, `is` pattern), `strings-and-comments` (regular, verbatim, interpolated, raw strings,
comments, `char` literal), `nested-types` (nested class/struct/enum/record/delegate at two depths),
`partial-widget` + `partial-widget.log` (aspect files), `method-bodies` (local functions, lambdas,
anonymous types, tuples, object initializers). All 9 match exactly.

## JIT vs AOT codec tests

| Runner | Command | Total | Failed | Binary |
|---|---|---|---|---|
| JIT | `dotnet test tests/Ghcp.CodecTests` | 14 | 0 | - |
| NativeAOT (win-x64) | `build.fsx test --aot` (publish + run) | 14 | 0 | 27.93 MB |

`test --aot` runs the JIT suite first and fails unless the AOT run reports the same `total:` with
`failed: 0`; both numbers are printed in the check detail. The suite now contains real content: the
six `SseFrameReader` cases behind `Kernel/Sse` (`ReadsLfFrames`, `ReadsCrLfFrames`,
`ReadsMultiLineDataAndIgnoresUnknownFields`, `SkipsCommentOnlyDispatches`,
`ReadsTheSameFramesWhenBytesArriveOneByOne`, `DispatchesOnlyAfterTheBlankLine`), driven by the
byte-exact fixtures in `tests/Ghcp.CodecTests/Fixtures/Sse/`.

## Compare and report

`bench/fixtures/compare/` holds synthetic inputs (3 repetitions x 20 samples per target, scenario
`S1`). The regression rule is applied exactly as performance.md states: delta `>= max(5 us, 10%)`
**and** non-overlapping 95% bootstrap CIs (10,000 resamples, seed 20260102).

| Pair | p50 before -> after (delta, threshold) | 95% CIs | Verdict | Exit |
|---|---|---|---|---|
| regression | `10.00 -> 25.00 us` (+15.00, threshold 5.00) | `[9.60, 10.40]` vs `[24.65, 25.30]` | `compare: regression` | 1 |
| stable | `10.00 -> 12.00 us` (+2.00, threshold 5.00) | `[9.60, 10.40]` vs `[11.60, 12.40]` | `compare: no regression` | 0 |
| zero-GC | `40.00 -> 42.00 us` (+2.00, threshold 5.00; floor-limited `p50 ratio >= 16.00x`) | `[39.60, 40.40]` vs `[41.50, 42.50]` | `0 GCs in 20000 requests; ratio >= 40.00x (floor-limited)` | 0 |

`docs/perf/report.md` is rendered by `bench report` from the three checked-in 0001 S1 rows
(`bench/results/2026-12-16-*.json`, sorted by file name) and is byte-identical across runs
(SHA-1 `77c1178a4bef97b870c15cdccdb87c38aa969df8`); it is not hand-edited.

## Contract clause -> proof

| Contract clause | Executable proof | Observed result |
|---|---|---|
| `gate` exits 0 locally | `dotnet fsi build.fsx gate` | exit 0, 16 checks, `GATE: PASS` |
| `self-test` passes and every guard rejects its `fail` fixture with the expected rule id and accepts `pass` | `dotnet fsi build.fsx self-test` | exit 0, 46 cases, table above |
| Scanner fixtures extract exactly the expected type names (constraints, tuple/generic delegates, keywords in strings/comments/bodies, nested types, both namespace styles) | `self-test` case `scanner.fixtures` | 9 fixture files, 0 mismatches, exact ordered comparison |
| `test --aot` runs the same count as JIT with 0 failures | `gate --group tests` check `test-aot` | JIT 14/0, AOT 14/0 |
| `bench compare` reports regression for one pair and no regression for another, and the floor-limited form on a zero-GC fixture | `bench compare` on the three synthetic pairs | `regression` (exit 1), `no regression` (exit 0), `0 GCs in 20000 requests; ratio >= 40.00x (floor-limited)` (exit 0) |
| `bench report` rendered twice from 0001's S1 JSON is byte-identical | `bench report` twice + `sha1sum`/`cmp` | identical SHA-1, `cmp` clean |
| An `OperatingSystem.IsWindows()` call under `Features/` makes the gate fail, demonstrated by a self-test fixture | `self-test` case `platform-guard.fail-os-check` (fixture `src/Ghcp/Features/ChatCompletions/ChatCompletionsHandler.cs`) | `R9.os-check-outside-platform` reported; the real tree reports 0 |
| `.harness/Ghcp.Harness.fsproj` (net10.0, D13) compiles in `gate --group build` as `harness-compile`; the ref-pack pin is enforced | `gate --group build` check `harness-compile`; `CI=true dotnet restore .harness/Ghcp.Harness.fsproj --locked-mode` | compiled with 0 warnings under `-warnaserror`; no `Microsoft.NETCore.App.Ref` `PackageDownload`; locked restore exit 0 |
| Every CI job installs the pinned .NET 10 SDK and `workflow-guard` asserts it | `workflow-guard` (0 findings) and `.github/workflows/ci.yml` | three `setup-dotnet` steps with `global-json-file: global.json` + `dotnet-version: 10.0.405` |
| `guards` job runs `gate --group guards`, which includes `self-test`; `test --aot` and `bench micro --job dry` run in the tier-1 matrix | `.github/workflows/ci.yml`; `workflow-guard` | `gate --group guards --json` after a gitleaks install step; `gate --group tests --no-publish` (contains `test-aot`) and `bench micro --job dry` as steps |
| CI stays SHA-pinned with permissions and telemetry env | `workflow-guard` (0 findings) | all `uses:` 40-hex + `# vX.Y.Z`, `permissions: contents: read`, three telemetry env vars |
| `gitleaks` is required in CI and skipped locally when absent | `secrets` check; CI install step pinned by version + SHA-256 | local run real (`gitleaks 8.30.1`, `no leaks`); CI step `551f6fc8...` checksum verified by `sha256sum -c` |
| Receiving goal's activation note: a `global.json` bump without a matching pin fails the gate | `harness-compile` (missing ref pack or pin/ref-pack mismatch) + self-test `harness-compile.refpack-download` / `.refpack-mismatch` | self-test: pass props `10.0.16` vs mismatch props `10.0.15` differ; download fixture returns `[Microsoft.NETCore.App.Ref]`, pass fixture `[]` |

`gate --json` (final run) reports `"ok": true` with 16 checks and an empty `partial` array; the
`--json` document is a single object, so it parses as one JSON value.

## Failure-first observations (red before green)

- `dotnet format Ghcp.slnx --verify-no-changes` on the base tree: **exit 2**, four `IMPORTS: Fix
  imports ordering` errors in `Ghcp.HostTests` (`ChatCompletionsHandlerTests.cs`, `HostFixture.cs`,
  `TestApp.cs`, `TokenExchangeTests.cs`). `dotnet format Ghcp.slnx` fixed them; the check then passes.
- `harness-compile` first run: **FAIL** `the net10.0 targeting pack 10.0.16 is missing at
  C:\Program Files\dotnet\sdk\packs\Microsoft.NETCore.App.Ref\10.0.16`. The check derived the dotnet
  root one directory too deep; the pack root is `<dotnet root>`, two levels above the selected SDK
  directory.
- `dotnet build .harness/Ghcp.Harness.fsproj` first run: **12 `FS3261` nullness errors treated as
  errors** (`Publish.fs` `Path.GetDirectoryName`, `Smoke.fs` `MediaTypeHeaderValue.MediaType`,
  `SelfTest.fs`/`LockfileGuard.fs`/`BenchReport.fs`/`HarnessCompile.fs` directory lookups). Fixed
  with `Repo.parentDirectory` (fails on a filesystem root instead of propagating null) and
  `defaultArg (Option.ofObj ...)`; the net10.0 build now reports 0 warnings.
- `secrets` first run after the AOT publish: **exit 1**, `WRN leaks found: 1` over 177.95 MB with
  `File: tests/Ghcp.CodecTests/obj/Release/net11.0/win-x64/native/Ghcp.CodecTests.obj`,
  `RuleID: github-pat`, i.e. random bytes in a NativeAOT object file. Narrowed (documented in
  harness-and-ci.md): the runner copies what a commit would contain
  (`git ls-files --cached --others --exclude-standard`) into a scratch tree and scans that with the
  repo `.gitleaks.toml`; 708 KB / 270 files, `no leaks found`, 0.2 s.
- `bench compare` on the first regression fixture pair: printed `compare: no regression` (the fixture
  moved p50 from 10 to 12 us, a 2 us delta below the 5 us floor, so the rule correctly declined to
  call it a regression). The synthetic pair was rebuilt as 10 -> 25 us with disjoint CIs; the
  self-test case now red-to-green covers it.
- `self-test` first run with the guard fixtures: `filetype-guard.fail-script` and
  `filetype-guard.fail-output` reported **0 findings** because `git ls-files` does not list untracked
  fixtures. Added `GuardRegistry.scanTree`, which feeds `FileTypeGuard.scanPaths (Repo.treeFiles ...)`
  for fixture roots; both cases now report their rule ids.
- Publishing the codec suite as NativeAOT before adding `RuntimeIdentifiers`: **NU1004** (`The
  project's runtime identifiers have changed ... lock file's runtime identifiers .`). The test project
  now declares the five shipped RIDs and its regenerated lock file carries every RID graph.
- The `filetype-guard/fail-output` fixture lived inside a git-ignored `bin/`, so it could never be
  committed and CI would have run the case against a missing file. `.gitignore` now re-includes
  exactly that fixture directory (`!.harness/fixtures/filetype-guard/fail-output/src/Ghcp/bin/`), and
  `git check-ignore` confirms the file is trackable while the guard still rejects it.
- A subagent's first build of the bench project surfaced a broken char literal in
  `SseFrameReader.cs` (`(byte)'` + newline + `'`, from a double-unescaped write). The delimiter is now
  `private const byte LineFeed = 0x0A`, and the six `SseFrameReader` tests pass under JIT and AOT.

## Decisions left open by the contract

- **`harness-compile` enforcement (activation note).** Chosen: pin file must hold one
  `major.minor.patch`; the selecting SDK's `KnownFrameworkReference` for `net10.0` must resolve to a
  present `packs/Microsoft.NETCore.App.Ref/<version>`; when the pinned SDK is installed, its
  ref-pack version must equal the selecting SDK's; the project builds with `-warnaserror` and locked
  restore; and `.harness/obj/project.assets.json` must not record a `Microsoft.NETCore.App.Ref`
  `downloadDependencies` entry. The alternative in the goal (a SKIP locally without a .NET 10 SDK)
  was rejected: the pack 10.0.16 is installed here, so the build and the no-download rule run
  locally instead of skipping. Locally the pin-consistency arm cannot run (no .NET 10 SDK); CI runs
  it because `setup-dotnet` installs 10.0.405.
- **Manifest parity.** `harness-compile` also requires `.harness/All.fsx` and
  `.harness/Ghcp.Harness.fsproj` to list the same files (self-test
  `harness-compile.manifest-drift`), because otherwise the net10.0 compile could stop covering a
  module that the script still loads.
- **R7 completion.** The 0001 note deferred `<Subject>Tests` naming and fixture-folder mirroring to
  0002; both now run in `naming-guard` and are self-tested. The `<Subject>Tests` half keys on a file
  that declares `[Test]` (a helper file without one is not a test class), and the mirror half checks
  only the first folder level under `tests/<Project>/Fixtures/`.
- **Pin value.** `10.0.405` is the .NET 10 SDK whose runtime (and therefore
  `Microsoft.NETCore.App.Ref`) is 10.0.16, the version the pinned .NET 11.0.101 SDK expects for
  `net10.0` (derived from `Microsoft.NETCoreSdk.BundledVersions.props` and the .NET 10 release
  metadata).
- **`bench micro` TFM.** `bench/Ghcp.Benchmarks` targets `net10.0` and compiles
  `src/Ghcp/Kernel/Sse/*.cs` directly: BenchmarkDotNet 0.15.8 (latest) throws
  `NotImplementedException: GetRuntimeVersion not implemented for NotRecognized` on a .NET 11 host,
  and a `net10.0` project cannot reference `src/Ghcp` (net11.0). 0022 owns the full matrix and can
  revisit when BenchmarkDotNet supports .NET 11; `bench micro --aot` is deferred to 0022.
- **gitleaks narrowing.** Documented above (false positive in a native `.obj`, scratch tree built
  from committable files, explicit `--config`).
- **`filetype-guard` fixture exemption.** Paths under `.harness/fixtures/` are exempt from the
  real-tree scan because the `fail` fixtures must contain the shapes the guard rejects; the rule is
  unchanged and exercised through fixture roots.
- **Scanner self-test supersedes 0001's `scanner.accuracy`.** 0001 asserted declarations by presence
  in the `naming/pass` fixture (11 assertions). 0002's `scanner.fixtures` compares the exact ordered
  `Name/kind/nesting/partiality` list per file over nine dedicated fixtures, which is a superset of
  every 0001 assertion except that it does not re-scan the naming fixtures; those still run under
  `naming.pass`. Nothing was relaxed to make a check pass.
- **Out of scope, as the goal states:** product features, `ui*` commands (0016-0017), the ghc-proxy
  baseline and the full benchmark matrix (0022), `deprecated-field-guard` (0005).

## Residual risks and limits

- Cross-RID evidence is the locked restore only; `publish`, smoke and `test --aot` ran for win-x64
  on this host. NativeAOT does not cross-compile, so linux-x64/osx-arm64 coverage is the PR CI run.
- `harness-compile`'s pin-consistency arm and the CI gitleaks install execute for the first time in
  that CI run; the local run covers the pack lookup, the net10.0 build and the no-download rule.
- `bench micro --job dry` measures 5.005 ms per 64-frame payload, below BenchmarkDotNet's 100 ms
  guidance; the dry job exists to keep the suite compiling and runnable, not to report numbers.
- The gate's `build` and `test` checks each restore; on this host they need `NuGetAudit=false`
  because the audit feed is unreachable. CI keeps the audit on.
- `docs/perf/report.md` mirrors the `machine`/`os` columns of the 0001 rows by design (performance.md
  requires provenance), so it contains the implementation host name.
