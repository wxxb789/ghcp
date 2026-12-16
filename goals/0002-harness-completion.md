# 0002 - Harness completion: all guards, AOT codec tests, benchmark statistics and report

Status: Ready
Status note (fix round 2): PR CI run `49744704848` on `b0e4b41` is green on all six jobs (`guards`,
the three tier-1 publish/test jobs, both tier-2 jobs). The contract stays `Ready`: done on merge after
CI on the final head is green. Round 1 fixed the ANSI-blind test-summary parser that made the
`c600795` run red on all three tier-1 jobs; round 2 fixed the PR review findings. Both are recorded in
[docs/evidence/0002-harness-completion.md](../docs/evidence/0002-harness-completion.md).
Prerequisite: 0001 accepted
Design: [harness-and-ci](../docs/design/harness-and-ci.md) (commands marked "0002"), [slice-map](../docs/design/slice-map.md) (R1-R9),
[aot-and-dependencies](../docs/design/aot-and-dependencies.md) (test strategy), [performance](../docs/design/performance.md) (statistics)

## Why

Every later goal is judged by harness commands with thresholds. Before features accumulate, the
remaining guards, the NativeAOT test run and the benchmark statistics must exist and be proven to
fail when they should. Then "no regression", "no OS checks outside Platform", "SHA-pinned CI" and
"codec tests pass under AOT" are commands, not opinions.

## Scope

- Guards with `.harness/fixtures/<guard>/{pass,fail}` self-tests: `platform-guard` (R9),
  `slice-deps-guard` (+ initial `.harness/slice-dependencies.txt`), `workflow-guard` (SHA pins,
  permissions, telemetry env, exact tier-1 RID set), `filetype-guard`, `lockfile-guard` (incl. IL
  `NoWarn` ban and no TestHost in `Ghcp.CodecTests`), `secret-log-guard`, `secrets` (gitleaks; SKIP
  locally when absent, required with `CI=true`), `format`. Shared brace-depth-aware `CSharpDeclarations.fs` scanner (slice-map.md)
  with fixtures for records, `record struct`, generics, nested types, partial aspect files,
  verbatim/raw strings and comments.
- `test --aot`: publish `Ghcp.CodecTests` NativeAOT for the host RID and run it; CI runs it on all
  three tier-1 RIDs. Seed CodecTests with `SseFrameReader` fixtures (LF/CRLF, multi-line data,
  comments, split reads) so the AOT run has real content.
- `.harness/Ghcp.Harness.fsproj` (net10.0, D13) compiled in `gate --group build` as check
  `harness-compile`. Every CI job installs the .NET 10 SDK next to the `global.json` SDK
  (`setup-dotnet` with the exact version in `.harness/dotnet10-sdk.txt`, whose ref-pack patch
  matches the pinned .NET 11 SDK), and `workflow-guard` asserts that. The project's
  `.harness/packages.lock.json` (FSharp.Core) is committed and checked by `lockfile-guard`
  (harness-and-ci.md). Locally the check SKIPs when no .NET 10 SDK is
  present and fails under `CI=true`.
- Benchmark statistics: `BenchStatistics.fs` (bootstrap CIs, resolution floor, zero-event rule,
  regression rule from performance.md), `bench compare`, `bench report` (renders
  `docs/perf/report.md` from result JSON deterministically), `bench micro` with
  `bench/Ghcp.Benchmarks` (`SseFrameReader` benchmark), and `--job dry` in CI.
- CI: `guards` job running `gate --group guards`, which includes `self-test`; `test --aot` and
  `bench micro --job dry` in the tier-1 matrix.

## Done when

1. **Observable pass condition.**
   - `dotnet fsi build.fsx gate` exits 0 locally, and the PR CI run is green on all tier-1 jobs.
   - `build.fsx self-test` passes, and for every guard in scope shows its `fail` fixture rejected
     with the expected rule id and its `pass` fixture accepted.
   - Scanner fixtures extract exactly the expected type names. The fixtures cover constraint
     clauses (`where T : class`), tuple/generic delegates, keywords inside strings, comments and
     method bodies, nested types, and both namespace styles.
   - `build.fsx test --aot` runs the same number of CodecTests as the JIT run (asserted by the
     harness), with 0 failures, on each tier-1 RID in CI.
   - `bench compare` on two checked-in synthetic result files reports "regression" for one pair
     and "no regression" for another, per the performance.md rule; on a zero-GC fixture it reports
     the floor-limited form, not a ratio.
   - `bench report` rendered twice from 0001's S1 JSON produces byte-identical
     `docs/perf/report.md`.
   - Introducing an `OperatingSystem.IsWindows()` call under `Features/` makes `gate` fail
     (demonstrated by a self-test fixture, not by committing it).
2. **Judging artifact.** The outputs of `gate --json` and `self-test`; `docs/perf/report.md`; the PR
   CI run.
3. **Failure control.** A guard whose rule cannot be checked reliably with the lexer (false
   positives on its fixture set) is narrowed and documented in harness-and-ci.md, never silently
   weakened. Stop and report if gitleaks cannot be installed in CI.
4. **Out of scope.** Product features; `ui*` commands (0016-0017); the ghc-proxy baseline and the
   full benchmark matrix (0022).
5. **Evidence plan.** A table of guard -> fixture -> observed verdict; the JIT vs AOT test counts
   per RID; the compare/report outputs.
6. **Mergeable alone.** Yes. It only adds checks and tooling.

Activation note: decide how `harness-compile` enforces the `.harness/dotnet10-sdk.txt` rule (for
example, fail if restore issues a `Microsoft.NETCore.App.Ref` `PackageDownload`, or assert the
expected `packs/Microsoft.NETCore.App.Ref/<version>` exists before restore), so a `global.json`
bump without a matching pin fails the gate.
