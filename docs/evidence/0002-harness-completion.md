# 0002 harness completion — evidence

Implementation date: 2026-12-16 (fix rounds 1 and 2 applied the same day). Host: Windows 11, `win-x64`,
.NET SDK 11.0.101, 16 logical cores, gitleaks 8.30.1 on `PATH`, no .NET 10 SDK installed (the .NET
10.0.16 runtime, ref pack and the cached `FSharp.Core` 10.1.404 package are installed). Base
`4bffbc6` (`origin/main`). PR CI run `49744704848` on the pushed head `b0e4b41` is green on all six
jobs (`guards`, the three tier-1 jobs and both tier-2 jobs); the goal contract stays **Ready** because
it is done on merge, after CI on the final head is green. The round-1 run on `c600795` was red on all
three tier-1 jobs (ANSI-blind test-summary parse). Every command below ran through
`dotnet fsi build.fsx <cmd>` (`fsion` v0.2.0 is not installed on this host). This host cannot reach
`api.nuget.org` and exports `CI=true`:

- `NuGetAudit=false` is passed **in the environment only** for restores/builds; no harness command
  sets it (fix round 1 finding 11). A plain `CI=true dotnet restore Ghcp.slnx --locked-mode` fails
  with `NU1900` (`TreatWarningsAsErrors` upgrades the unreachable audit feed), which is a host limit,
  not a repository property; CI keeps the audit on.
- The final gate ran with `CI` unset (`env -u CI … gate`) because fix round 1 made `harness-compile`
  fail under `CI=true` when the pinned .NET 10 SDK is missing, and this host does not have it. That
  failure is demonstrated on its own below.

## Gate results (final run, after the last source edit)

| Command | Exit | Key output |
|---|---|---|
| `env -u CI NuGetAudit=false dotnet fsi build.fsx gate` | 0 | 16 passed, 0 failed, 0 skipped; `GATE: PASS` |
| `dotnet fsi build.fsx self-test` | 0 | `SELF-TEST: PASS (87 cases)` (79 after fix round 1, 46 before it) |
| `dotnet fsi build.fsx gate` checks | 0 | `build` (Release, warnaserror, locked restore), `format` (no changes), `harness-compile` (`SDK 11.0.101 (pinned .NET 10 SDK 10.0.405 is not installed on this host); ref pack 10.0.16`), 8 guards 0 findings, `secrets` `no leaks`, `test` codec 26 tests/0 failed + host 31/0, `test-aot` `JIT 26 tests/0 failed; AOT 26 tests/0 failed (28.03 MB)`, `smoke` 9 checks |
| `CI=true NuGetAudit=false dotnet fsi build.fsx harness-compile` | 1 | `HARNESS-COMPILE: FAIL (the pinned .NET 10 SDK 10.0.405 is not installed and CI=true requires it)` — the rule fix round 1 added |
| `CI=true NuGetAudit=false dotnet restore Ghcp.slnx --locked-mode` | 0 | default RID graph |
| `CI=true NuGetAudit=false dotnet restore Ghcp.slnx --locked-mode -p:NETCoreSdkPortableRuntimeIdentifier=<rid>` | 0 | win-x64, linux-x64, osx-arm64, linux-arm64, win-arm64 (one run each) |
| `CI=true NuGetAudit=false dotnet restore .harness/Ghcp.Harness.fsproj --locked-mode` | 0 | `.harness/packages.lock.json` exact (FSharp.Core 10.1.404) |
| `NuGetAudit=false dotnet fsi build.fsx bench micro --job dry` | 0 | `ParseWholePayload: 6.562 ms, 3.98 KB allocated` (was `5.005 ms, 49.38 KB`) |

Guard scope in the final gate: `loc-guard` 93 source files, `naming-guard` 62 C# files. Everything
under `.harness/fixtures/` is untouched by the real-tree scans by design.

## Guard -> fixture -> observed verdict

`self-test` runs every guard's `pass` tree (zero findings required) and every `fail-*` tree (the
listed rule id must appear). `filetype-guard` fixtures are untracked, so the self-test scans them
through `FileTypeGuard.scanPaths (Repo.treeFiles <fixture>)`; the gate always scans `git ls-files`.

| Guard | `pass` | `fail` fixture -> rule id observed | Real tree |
|---|---|---|---|
| `platform-guard` | 0 findings (OS checks under `src/Ghcp/Platform/Windows`, keyword inside a comment and a string) | `fail-os-check`, `fail-static-import` (`using static System.OperatingSystem`), `fail-using-alias` (`using Os = System.OperatingSystem;` / `RI = ...RuntimeInformation;`), `fail-nested-platform` (`Features/.../Platform/` is not a seam) -> `R9.os-check-outside-platform`; `fail-directive` -> `R9.platform-directive` | 0 |
| `slice-deps-guard` | 0 findings (listed pair, fully qualified names) | `fail-unlisted` (qualified), `fail-unqualified` (`Messages.X` inside `Ghcp.Features.ChatCompletions`), `fail-global-using` (`global using Ghcp.Features.Messages`) -> `SLICE.unlisted-dependency` | 0 |
| `workflow-guard` | 0 findings: `ci.yml` plus a `bench.yml` without a `tier1` job (SHA pins, block permissions, telemetry env) | `fail-unpinned`, `fail-quoted-uses` (`"uses": …@main`), `fail-yaml-unpinned` (`x.yaml`) -> `WF.action-unpinned`; `fail-permissions` (missing), `fail-write-all` (`permissions: write-all`), `fail-contents-write`, `fail-job-permissions` (job block grants `contents: write`), `fail-job-write-all` (job scalar `write-all`) -> `WF.permissions-missing`; `fail-telemetry`, `fail-job-telemetry` (job-level `env: …: 0`), `fail-flow-telemetry` (`env: { DOTNET_NOLOGO: 0 }`) -> `WF.telemetry-env`; `fail-rids` -> `WF.tier1-rids`; `fail-pin` -> `WF.setup-dotnet-pin` | 0 |
| `filetype-guard` | 0 findings | `fail-script` -> `FT.script`; `fail-output` -> `FT.generated-directory` | 0 |
| `lockfile-guard` | 0 findings | `fail-missing-lock` -> `LOCK.missing-lockfile`; `fail-feed`, `fail-nested-feed` (`src/nuget.config`) -> `LOCK.feed`; `fail-il-nowarn`, `fail-trim-suppression` (`SuppressTrimAnalysisWarnings=true`) -> `LOCK.il-nowarn`; `fail-testhost`, `fail-project-reference` (ProjectReference to `Ghcp.HostTests`), `fail-testhost-lock` (TestHost in the codec lock file), `fail-testhost-props` (TestHost in a `Directory.Build.props` above the codec project) -> `LOCK.testhost-codec`; `fail-ui-lock` -> `LOCK.ui-lockfile` | 0 |
| `secret-log-guard` | 0 findings (allowlisted `{InputTokens}`, `{TokenCount}`, `{BodyBytes}`, safe same-class `const string` template) | `fail-token`, `fail-body`, `fail-prompt`, `fail-const-template` (`Message = Template` with `const string Template = "… {Authorization}"`), `fail-const-other-class` (`Message = RequestActivityTemplates.Rejected`, template in a sibling class), `fail-access-tokens` (`{AccessTokens}`), `fail-authorization-bytes` (`{AuthorizationBytes}`) -> `SECRETLOG.banned-placeholder` | 0 |
| `secrets` | `Available = true`, `ExitCode = 0`, `no leaks found` | a missing binary is SKIP locally and FAIL with `CI=true` | `no leaks` |
| `naming-guard` R7 | `naming.pass` | `fail-test-class-name` -> `R7.test-class-name`; `fail-fixture-mirror` -> `R7.fixture-mirror` | 0 |

Scanner fixtures (`scanner.fixtures`, 9 files, exact ordered comparison of
`Name<TAB>kind<TAB>top|nested<TAB>partial|plain` plus the namespace): `records`, `block-namespace`,
`delegates`, `constraints`, `strings-and-comments`, `nested-types`, `partial-widget` +
`partial-widget.log`, `method-bodies`. All 9 match exactly.

## Self-test cases (87)

loc 3, naming 8, one `fail-*` fixture per guarded rule 40, one `pass` tree per new guard 6, the
scanner suite 1, the ANSI-tolerant test-summary parse 3 (`dotnet.summary-ansi` reads the coloured
`ESC[m  total: 14` line, `dotnet.summary-plain` the uncoloured pair, `dotnet.summary-incomplete`
rejects half a summary), the harness ref-pack/precheck/manifest rules 15, `bench compare` 9
(regression/stable/overlap/zero-GC, four golden whole-output renderings, report determinism),
`bench.load-result-file` 1 (a 200,000-sample result file, 1,467,689 bytes, read back in full) and
`build.fsx` <= 30 lines 1.

## JIT vs AOT codec tests

| Runner | Command | Total | Failed | Binary |
|---|---|---|---|---|
| JIT | `gate` check `test` | 26 | 0 | - |
| NativeAOT (win-x64) | `gate` check `test-aot` (publish + run) | 26 | 0 | 28.03 MB |

`test --aot` runs the JIT suite first and fails unless the AOT run reports the same `total:` with
`failed: 0`; both numbers are printed in the check detail. The suite carries the `SseFrameReader`
fixtures (`tests/Ghcp.CodecTests/Fixtures/Sse/`): byte-exact LF, CRLF, bare-CR, BOM-prefixed,
multi-line `data`, comments, unknown fields, empty `data`, a metadata-only frame that must not
dispatch, a frame whose fields and UTF-8 values straddle sequence segments, a frame that spans
segments, buffer growth, "leaves a trailing CR unconsumed until the CRLF is complete" and a
one-byte-at-a-time replay, plus four end-of-stream cases (`eof-cr-cr`, `eof-lf-lf`,
`eof-crlf-crlf`, `eof-unterminated`) whose last event is dispatched only through the new
`isFinalBlock: true` completion path (the unterminated one must dispatch nothing), with
`<case>.expect.json` derived from the SSE spec.

The P0 was that CI read the Microsoft.Testing.Platform summary with ANSI SGR colour in front of it
(`ESC[m  total: 14`), so `test --aot` reported "no `total:`/`failed:` summary" on every runner even
though 14/14 passed. `DotNet.summaryTotals` now strips CSI sequences before matching, and the three
self-test cases above pin both the coloured and the plain form.

## Compare and report

`bench/fixtures/compare/` holds synthetic inputs (3 repetitions x 20 samples per target, scenario
`S1`). The regression rule is applied exactly as performance.md states: delta `>= max(5 us, 10%)`
**and** non-overlapping 95% bootstrap CIs (10,000 resamples, seed 20260102). Each pair also has a
committed golden rendering (`<pair>.expected.txt`) compared as a whole line list; the zero-GC and
floor-limited lines are additionally asserted as exact strings, and the overlap pair asserts
`before 6.00 us, after 18.00 us, delta +12.00 us, threshold 5.00 us` together with the CI-overlap
relation parsed from the printed bounds.

| Pair | p50 before -> after (delta, threshold) | 95% CIs | Verdict | Exit |
|---|---|---|---|---|
| regression | `10.00 -> 25.00 us` (+15.00, threshold 5.00) | `[9.60, 10.40]` vs `[24.70, 25.30]` | `compare: regression` | 1 |
| stable | `10.00 -> 12.00 us` (+2.00, threshold 5.00) | `[9.60, 10.40]` vs `[11.60, 12.40]` | `compare: no regression` | 0 |
| zero-GC | `40.00 -> 42.00 us` (+2.00, threshold 5.00) | `[39.60, 40.40]` vs `[41.50, 42.50]` | `p50 ratio >= 16.00x (floor-limited)`; `0 GCs in 20000 requests; ratio >= 40.00x (floor-limited)` | 0 |
| overlap | `6.00 -> 18.00 us` (+12.00, threshold 5.00) | `[-11.50, 23.50]` vs `[0.50, 35.50]` (overlap) | `compare: no regression` | 0 |

`docs/perf/report.md` is rendered by `bench report` from the three checked-in 0001 S1 rows
(`bench/results/2026-12-16-*.json`, sorted by file name) and is byte-identical across runs; it is
not hand-edited.

**Pipeline and cost.** `Ghcp.LoadClient` now writes `samples_us` (raw per-request samples), and
`bench macro --repetitions N` (default 3) runs the measured window N times per target and writes
each window's samples into `targets.<t>.repetitions`, which is exactly what `bench compare` reads:
a macro row is a compare input without post-processing. Each window's result travels through the
load client's `--result-file` path; a real `bench macro --target direct --concurrency 8 --requests
200000 --warmup 1000 --repetitions 1 --no-publish` run wrote a **1,161,614-byte** result (200,000
samples) and the macro read it back as 200,000 measured / 0 errors, p50 283.9 us, p99 784.1 us
(`BENCH: PASS`, exit 0). That file is larger than `Proc.MaxCaptureBytes` (1,048,576), whose elided
middle would have left only a JSON suffix on stdout. The pools are sorted once and each resample
reads order statistics through per-value draw counts (counts cleared per resample, buffers rented
from `ArrayPool`), so no resample sorts. Measured on a 5 x 20,000-sample-per-target window
(100,000 samples per target, 2.4 MB of JSON): `bench compare` takes **3.5 s warm** (8.5 s on the
first call inside a cold FSI process, which is where the tiered JIT warms up). The previous
implementation, measured on the same window at 200 resamples and extrapolated linearly, needs
**≈ 2,283 s** (~38 min) for the same compare.

## Benchmark pipeline and NativeAOT allocation

- `bench micro --job dry`: `ParseWholePayload 6.562 ms, 3.98 KB allocated` per 64-frame payload,
  down from `5.005 ms, 49.38 KB`. `SseFrameReader` linearizes each frame's `data` into one reusable
  `ArrayPool<byte>` buffer, returns a `readonly ref struct SseFrame` whose `Data` is a single-segment
  `ReadOnlyMemory<byte>` borrowed until the next `TryRead`/`Dispose`, and allocates no per-line
  strings — the shape canonical-ir.md requires.
- `bench micro` no longer injects `NuGetAudit=false`; the local run above passed it through the
  environment, and AGENTS.md states that rule.

## Mutation proofs (fix round 1)

Each mutation was applied to the working tree, `dotnet fsi build.fsx self-test` was run, the named
case(s) went red, and the file was restored from a byte-identical backup.

| Mutation | Case(s) that went red |
|---|---|
| `DotNet.stripAnsi` returns the text unchanged | `dotnet.summary-ansi` (`None`) |
| regression predicate reduced to `delta >= threshold` (CI arm deleted) | `bench.compare-overlap`, `bench.compare-golden-overlap` |
| bootstrap replaced by `estimate ± 0.0001` (zero-width CIs) | `bench.compare-overlap` (verdict flips to regression), all four goldens |
| `resolutionFloor` replaced by `1e9` | `bench.compare-zero-gc`, all four goldens (`p50 ratio >= 0.00x`) |
| `harness-compile` CI=true branch disabled | `harness-compile.precheck-ci-requires-pin` |
| `harness-compile` pin/ref-pack mismatch branch disabled | `harness-compile.precheck-pin-mismatch` |
| `refPackDownloadFailure` never reports | `harness-compile.refpack-download-verdict` |
| tier-1 matrix rule applied to every workflow | `workflow-guard.pass` (`bench.yml` false positive) |
| `contents: read` block rule replaced by `allowed = true` | `workflow-guard.fail-contents-write` |
| job/step telemetry scan disabled | `workflow-guard.fail-job-telemetry` |
| `.yaml` extension dropped from the workflow scan | `workflow-guard.fail-yaml-unpinned` |
| keys not unquoted before `uses:` matching | `workflow-guard.fail-quoted-uses` |
| any path segment `Platform` exempt again | `platform-guard.fail-nested-platform` |
| `using static` import scan disabled | `platform-guard.fail-static-import` |
| `global using` scan disabled / folder-qualifier scan disabled | `slice-deps-guard.fail-global-using` / `fail-unqualified` |
| project-reference, lock-file, `Directory.Build.props`, nested-feed and trim-suppression rules each disabled | `lockfile-guard.fail-project-reference`, `fail-testhost-lock`, `fail-testhost-props`, `fail-nested-feed`, `fail-trim-suppression` |
| `const string` template resolution disabled / counter allowlist removed | `secret-log-guard.fail-const-template` / `secret-log-guard.pass` |

## Mutation proofs (fix round 2)

Same method: mutate the working tree, run the named command, restore from a byte-identical backup
(`cmp` clean afterwards).

| Mutation | Case(s) that went red |
|---|---|
| `isFinalBlock` ignored in `TryReadLine` (`if (local.End)` again) | codec `NeedsTheFinalBlockFlagToCompleteATrailingCr` and the `eof-cr-cr` fixture (2 failures) |
| job-level `addExcessWrites` call removed (`Some _ -> ()`) | `workflow-guard.fail-job-permissions` (0 findings) |
| job-level scalar `permissions` branch disabled | `workflow-guard.fail-job-write-all` (0 findings) |
| `flowEntries` returns `[]` | `workflow-guard.fail-flow-telemetry` (0 findings) |
| `importPattern` reduced back to the `using static` form | `platform-guard.fail-using-alias` (0 findings) |
| const templates resolved per file instead of per project | `secret-log-guard.fail-const-other-class` (0 findings); the same-class `fail-const-template` stays green, so the case isolates the sibling-class path |
| `tokens` removed from the banned words | `secret-log-guard.fail-access-tokens` (0 findings) |
| `authorizationbytes` added to the counter allowlist (the old suffix rule reintroduced) | `secret-log-guard.fail-authorization-bytes` (0 findings) |
| `readResultFile` parses only the first half of the file — exactly what a 1 MiB capture keeps | `self-test` aborts: `'1' is an invalid end of a number … BytePositionInLine: 733844` (exit 1) |

## Contract clause -> proof

| Contract clause | Executable proof | Observed result |
|---|---|---|
| `gate` exits 0 locally | `env -u CI NuGetAudit=false dotnet fsi build.fsx gate` | exit 0, 16 checks, `GATE: PASS` |
| `self-test` passes and every guard rejects its `fail` fixture with the expected rule id and accepts `pass` | `dotnet fsi build.fsx self-test` | exit 0, 87 cases, table above |
| `test --aot` runs the same count as JIT with 0 failures, on every tier-1 RID | `gate` check `test-aot`; CI installs the pinned SDK | local win-x64 JIT 26/0, AOT 26/0; the ANSI parse that broke linux-x64/osx-arm64 is now pinned by a coloured-summary case |
| `bench compare` reports regression for one pair, no regression for another, the floor-limited form on a zero-GC fixture, and no regression when CIs overlap | `bench compare` on the four synthetic pairs | table above; exit 1/0/0/0 |
| `bench macro` produces what `bench compare` consumes | `LoadClient` `samples_us` + `bench macro --repetitions`, performance.md compare-input schema | schema matches `targets.<t>.repetitions`; a 200,000-request window (1,161,614-byte result) reads back through `--result-file` |
| `bench report` rendered twice from 0001's S1 JSON is byte-identical | `self-test` case `bench.report-deterministic` | identical rendering |
| OS checks only under a project-level `Platform/` | self-test `platform-guard.fail-os-check` / `.fail-static-import` / `.fail-using-alias` / `.fail-nested-platform` | each rule reported; real tree 0 |
| `.harness/Ghcp.Harness.fsproj` (net10.0, D13) compiles for fsion's F# 10 / FSharp.Core 10 / nullness-off | `gate` check `harness-compile`; `CI=true dotnet restore .harness/Ghcp.Harness.fsproj --locked-mode` | compiled with 0 warnings under `-warnaserror`; `LangVersion 10.0`, `Nullable disable`, FSharp.Core 10.1.404 |
| A missing pinned SDK fails the check under `CI=true` | `CI=true … harness-compile` | exit 1 with the pin message |
| `bench micro` keeps no host-specific audit override | `self-test`; `BenchMicro.fs` | no `NuGetAudit` in harness code; AGENTS.md documents the environment rule |
| SSE reader dispatches the last event of a stream ending at EOF and discards an unterminated one | codec `eof-cr-cr` / `eof-lf-lf` / `eof-crlf-crlf` / `eof-unterminated` / `NeedsTheFinalBlockFlagToCompleteATrailingCr` | trailing-CR frame dispatched only with `isFinalBlock: true`; unterminated event dispatches nothing |
| No log template prints a credential, whatever class declares its `const string` | self-test `secret-log-guard.fail-const-other-class` / `.fail-access-tokens` / `.fail-authorization-bytes` | each rule reported; real tree 0 |
| Goal stays `Ready` until the merge head is green | `goals/0002-harness-completion.md`, `docs/design.md` | both say `Ready`, CI run `49744704848` on `b0e4b41` green on all six jobs, done on merge |

## Failure-first observations (originals kept)

- `dotnet format Ghcp.slnx --verify-no-changes` on the base tree: **exit 2**, four `IMPORTS` errors
  in `Ghcp.HostTests`; `dotnet format` fixed them.
- `harness-compile` first run: **FAIL** `the net10.0 targeting pack 10.0.16 is missing at
  C:\Program Files\dotnet\sdk\packs\…`; the pack root is two levels above the SDK directory.
- `dotnet build .harness/Ghcp.Harness.fsproj` first run: **12 `FS3261` nullness errors treated as
  errors**; fixed with `Repo.parentDirectory` and `defaultArg (Option.ofObj ...)`. Fix round 1 now
  sets nullness off deliberately, matching fsion's FSI.
- `secrets` first run after the AOT publish: **exit 1**, a `github-pat` hit in a NativeAOT `.obj`;
  narrowed to a scratch tree of committable files with the repo `.gitleaks.toml`.
- `bench compare` on the first regression fixture: `compare: no regression`, correctly, because the
  pair moved 10 -> 12 us (below the 5 us floor); the fixture was rebuilt at 10 -> 25 us.
- `self-test` first run with the guard fixtures: `filetype-guard.fail-script`/`fail-output` reported
  **0 findings** because `git ls-files` does not list untracked fixtures; added
  `GuardRegistry.scanTree`.
- Publishing the codec suite as NativeAOT before adding `RuntimeIdentifiers`: **NU1004**; the test
  project now declares the five shipped RIDs.
- The `filetype-guard/fail-output` fixture lived inside a git-ignored `bin/`; `.gitignore` now
  re-includes exactly that fixture directory.
- Fix round 1: on this host `CI=true` makes `harness-compile` fail (no .NET 10 SDK), which is the
  behaviour the finding asked for; the local gate therefore runs with `CI` unset, and the failure is
  shown as its own command.
- Fix round 2, before-state proof for the SSE finding: with `isFinalBlock` ignored, the codec suite
  reported 2 failures (`eof-cr-cr`, `NeedsTheFinalBlockFlagToCompleteATrailingCr`) — a stream ending
  `data: tail\r\r` produced no frame. Restoring the branch makes both green.
- Fix round 2, before-state proof for the load-client finding: the result file a real
  200,000-request window produces is 1,161,614 bytes, and parsing only the first half (what
  `Proc.MaxCaptureBytes` keeps of a captured pipe) fails with
  `'1' is an invalid end of a number … BytePositionInLine: 733844`. The old stdout transport was not
  re-run on that window; the size relation plus that mutant is the replacement proof.
- Fix round 2, before-state proof for each guard finding: the new `fail-*` fixture reports
  `0 findings` against the unmodified rule (rows in the round-2 mutation table), so each fixture
  exercises the widened rule rather than an existing one.

## Decisions left open by the contract

- **`harness-compile` enforcement (activation note).** Chosen: pin file must hold one
  `major.minor.patch`; the selecting SDK's `KnownFrameworkReference` for `net10.0` must resolve to a
  present `packs/Microsoft.NETCore.App.Ref/<version>`; when the pinned SDK is installed, its
  ref-pack version must equal the selecting SDK's; the project builds with `-warnaserror` and locked
  restore; `.harness/obj/project.assets.json` must not record a `Microsoft.NETCore.App.Ref`
  `downloadDependencies` entry; and a missing pinned SDK is a **failure** under `CI=true` and a pass
  with a note locally. The decision logic is a pure `precheck` over host facts, table-tested by nine
  self-test cases.
- **Manifest parity.** `harness-compile` also requires `.harness/All.fsx` and
  `.harness/Ghcp.Harness.fsproj` to list the same files (self-test `harness-compile.manifest-drift`).
- **F# 10 / FSharp.Core 10.** `LangVersion 10.0`, `Nullable disable` and `FSharp.Core 10.1.404` in
  the harness project, so the compile proof cannot accept an F# 11 feature or a FSharp.Core 11 API
  that fsion's net10.0 FSI cannot run.
- **R7 completion.** `<Subject>Tests` naming and fixture-folder mirroring run in `naming-guard` and
  are self-tested.
- **Pin value.** `10.0.405` is the .NET 10 SDK whose runtime (and therefore
  `Microsoft.NETCore.App.Ref`) is 10.0.16, the version the pinned .NET 11.0.101 SDK expects for
  `net10.0`.
- **`bench micro` TFM.** `bench/Ghcp.Benchmarks` targets `net10.0` and compiles
  `src/Ghcp/Kernel/Sse/*.cs` directly (BenchmarkDotNet 0.15.8 refuses a .NET 11 host and a net10.0
  project cannot reference net11.0 `src/Ghcp`); 0022 owns the full matrix.
- **Benchmark repetitions.** `bench macro --repetitions` defaults to 3 measured windows per target;
  the bootstrap needs repetitions, and every window must still meet the measured-request and
  zero-error thresholds.
- **`filetype-guard` fixture exemption.** Paths under `.harness/fixtures/` are exempt from the
  real-tree scan because the `fail` fixtures must contain the shapes the guard rejects; the rule is
  unchanged and exercised through fixture roots.

## Residual risks and limits

- **The contract is Ready, not Done.** PR CI run `49744704848` on `b0e4b41` is green on all six jobs
  (`guards`, three tier-1, two tier-2), so `goals/0002` keeps `Status: Ready` with "Done on merge
  after CI on the final head is green": the merge head differs from `b0e4b41` and the local win-x64
  run cannot prove runner behaviour on the other RIDs.
- The load-client file transport is proven by one real 200,000-request `direct` window
  (1,161,614-byte result, `BENCH: PASS`) and by the `bench.load-result-file` self-test case; the full
  `ghcp,direct` macro at the default three repetitions was not re-run in round 2.
- `SseFrameReader`'s `isFinalBlock` completion path has no production caller yet (the SSE consumers
  land in 0005/0006), so it is exercised by the codec fixtures only; a consumer that forgets the flag
  keeps today's behaviour of dropping a final bare-CR event.
- `secret-log-guard` resolves a template by identifier across the scanned project, so two same-named
  `const string` templates in one project are both inspected; a template declared outside the scanned
  tree (another assembly) cannot resolve. The counter exemption is the explicit five-name list.
- Cross-RID evidence is the locked restore for five RIDs; `publish`, smoke and `test --aot` ran for
  win-x64 only (NativeAOT does not cross-compile).
- The local gate needs `CI` unset because this host has no .NET 10 SDK and exports `CI=true`; the
  `CI=true` behaviour is verified as a deliberate failure.
- `bench micro --job dry` measures 6.562 ms per 64-frame payload, below BenchmarkDotNet's 100 ms
  guidance; the dry job exists to keep the suite compiling and runnable.
- The gate's `build`/`test` checks need `NuGetAudit=false` on this host because the audit feed is
  unreachable; CI keeps the audit on.
- `docs/perf/report.md` mirrors the `machine`/`os` columns of the 0001 rows by design, so it
  contains the implementation host name.
- `SseFrameReader` now matches canonical-ir.md; its consumers (0005/0006) must copy `SseFrame.Data`
  if they keep it past the next `TryRead`, which the type documents.
