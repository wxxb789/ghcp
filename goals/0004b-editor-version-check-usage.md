# 0004b - Editor version header and `check-usage`

Status: Ready (implemented on the feat/0004b branch; done on merge with PR CI green)
Prerequisite: [0004](0004-config-catalog-operator-routes.md) accepted; the editor-client trust clause and its proof
rows also require [0004c](0004c-upstream-trust-socks-proxy.md) accepted. All other rows need only 0004. The
editor-version keys (`editorVersionUrl`, `editorVersionLocalProbe`) live in 0004's config registry, the editor-version
client follows 0004's `UpstreamProxyMode`, and `check-usage` reuses 0004's `GhcpOptions`, the `/copilot_internal/user`
fetch (`UsageStatus`) and the mock usage fixture. This goal can run in parallel with 0005. Both touch
`CopilotRequestHeaders`, so whichever merges second rebases.
Design: [slice-map](../docs/design/slice-map.md) (`Platform/`: `IExternalProcessLauncher`, `IEditorInstallProbe`), [security](../docs/design/security.md)
("Upstream proxy and overrides"), [canonical-ir section 2](../docs/design/canonical-ir.md) (platform 6 x 3)
Parity rows: VS Code version header, `check-usage`.
Reference (ghc-proxy v0.12.6, `a2ace26`): `src/clients/vscode-client.ts`, `src/clients/factory.ts:119-127`,
`src/clients/api-config.ts:23-32`, `src/check-usage.ts`, `src/types/github.ts:41-52`, `tests/vscode-client.test.ts`.

## Why

Copilot requests carry a real `editor-version`, obtained the way ghc-proxy obtains it, and `ghcp check-usage` prints
the quota summary.

## Scope

### Editor version (`CopilotRequestHeaders`)

- It is resolved once per process, before the first GitHub API call, in `start` and `check-usage`. `auth` sends no
  `editor-version`, as in 0003. Every header that 0003 sends as `vscode/unknown` becomes `vscode/<version>`, on the
  token exchange, `/usage` and every Copilot request. The value is injected, never static mutable state.
- The remote and local probes run concurrently. The remote value wins over the local one, which wins over the
  constant `1.104.3` (`vscode-client.ts:8,158-165`).
- Remote probe:
  - `GET editorVersionUrl` through an editor-version named client that uses the same primary handler and
    `UpstreamProxyMode` as the other clients. It also uses the same `extraCaCertsPath` trust (requires 0004c).
  - 5 s deadline via `TimeProvider`; the body read is capped at 1 MiB.
  - `pkgver=([0-9.]+)` is matched on the body whatever the HTTP status, because ghc-proxy reads non-2xx bodies too
    (`vscode-client.ts:53-73`).
  - A transport error, timeout or no match yields no value.
- Local probe, in order:
  1. Version commands from `IEditorInstallProbe`, each run with `--version`. Each has a 3 s deadline via
     `TimeProvider`, and the child is killed when it expires. The value is the first trimmed stdout line matching
     `^\d+\.\d+\.\d+$` (`vscode-client.ts:39-46,75-97`).
  2. The `package.json` candidates, in ghc-proxy's order and as the same list on every OS (`vscode-client.ts:99-133`).
     The Windows roots come from `LOCALAPPDATA`, `PROGRAMFILES` and `PROGRAMFILES(X86)` via `IPlatformEnvironment`.
     The first readable file with a non-empty string `version` wins, and malformed JSON is skipped. ghcp also skips
     a value with any non-printable-ASCII character: control characters are a header-injection risk and any
     non-ASCII value would make `HttpClient` reject the header on every request. No realistic install has one.
- An invalid `GHCP_EDITOR_VERSION_URL` (not `off`, not `https`, not `http` to loopback) exits 2 naming the
  variable. An invalid file value warns and uses the default, as a resilient key. User info is never printed.
- `editorVersionUrl=off` skips the remote probe, and `editorVersionLocalProbe=false` skips the local one. With both
  off, the constant is used.
- **Windows runs no version command** (operator decision 2026-12-16, parity with ghc-proxy under Node):
  - ghc-proxy tries `code.cmd`, `code-insiders.cmd`, then `code` (`vscode-client.ts:76-78`).
  - Node refuses to `execFile` a `.cmd` without a shell (EINVAL, CVE-2024-27980).
  - The extensionless `code` in VS Code's `bin` is a shell script, not a PE image.
  - So under Node the command probe never yields a value on Windows, and the result comes from the remote probe,
    then `package.json`, then the constant.
  - Probed 2026-12-16 on this Windows 11 host, VS Code 1.149.1, with ghc-proxy's exact `execFile` calls. Node
    v26.15.0 gave `code.cmd` EINVAL, `code-insiders.cmd` EINVAL, `code` ENOENT.
  - Bun 1.4.5 gave `code` = `1.149.1`. That is a runtime divergence inside ghc-proxy, and ghcp follows the Node
    outcome.
  - The same probe found that VS Code 1.149 keeps `package.json` under `<install>\<commit>\resources\app\`, which
    none of ghc-proxy's candidates match. ghcp keeps the parity list unchanged.
- **Platform** (`src/Ghcp/Platform/`, the only OS branch):
  - `IEditorInstallProbe.VersionCommands` is empty on Windows and is `code`, `code-insiders` on Linux and macOS.
  - `IExternalProcessLauncher.RunAsync(fileName, args, deadline, ct)` starts the target with
    `UseShellExecute=false`, no window and stdin closed, passes arguments only through `ArgumentList`, captures
    stdout capped at 64 KiB, and kills the process tree on deadline or cancellation. On Unix it resolves a bare
    name against `PATH` read through `IPlatformEnvironment`; the hit must carry an execute bit, as `execvp`
    requires, and a non-executable hit is skipped. On Windows it never searches `PATH`: a request starts only when
    (a) `fileName` has no `"`, no control character (`< 0x20` or U+007F), and no `%`, `^`, `&`, `|`, `<` or `>`,
    (b) it is a fully qualified drive path outside UNC/device namespaces, and (c) it names an existing regular
    `.exe` file (ordinal-ignore-case) with no trailing dot/space and no `:` after the drive letter. Every other
    request is refused with `ArgumentException` before any process starts, so no batch file is ever spawned.

### `check-usage` (`CheckUsageCommand`, `check-usage.ts`)

- The command reads the config. A valid `accountRouting` is ignored here; an invalid one fails, as in 0004. A
  non-empty config `gheDomain`, or a stored GHE account, exits 1 with 0003's or 0004's GHE refusal.
- It resolves the origin like `start` with no flags: `GHCP_GITHUB_TOKEN` > store > device flow when interactive,
  else exit 2. A device-flow credential is persisted, as ghc-proxy's `setupGitHubToken` does.
- It resolves the editor version and fetches usage through 0004's `/copilot_internal/user` call.
- Output lines:
  - `Copilot Usage (plan: <copilot_plan>)`
  - `Quota resets: <quota_reset_date>`
  - `Quotas:`
  - `  Premium: `, `  Chat: ` and `  Completions: `, each in ghc-proxy's `summarizeQuota` format: `<used>/<total> used
    (<x.x>% used, <y.y>% remaining)`. An absent snapshot prints `N/A`, and an entitlement of 0 gives `0.0%` used.
- Percentages are formatted as JS `toFixed(1)`, with the invariant culture. Probed under Node v26.15.0 on
  2026-12-16: 1.25 -> `1.3`, 0.05 -> `0.1`, 0.15 -> `0.1`, 0.35 -> `0.3`, 2.45 -> `2.5`, 99.95 -> `100.0`.
- The quota lines go to stdout (`consola.box`); warnings and errors go to stderr.
- Exit 0 on success. Any failure prints `Failed to fetch Copilot usage: ...` and exits 1.
- Plain lines replace `consola.box`; the content is the same.

### Tests never leave loopback

- Every HostTests environment defaults `GHCP_EDITOR_VERSION_URL` to the mock; a case that must not probe at all
  sets `off`, and the harness smoke environment sets one of the two for every ghcp process it starts. A test that
  asserts a header value also turns the local probe off or injects its candidates, because hosted runners can have
  VS Code installed.
- `MockBaseGuard`, or an equivalent handler, wraps every named client, editor-version included. A request to a
  non-loopback host other than the mock's virtual hosts fails the test.

### Mock and smoke

- Mock: `GET /__mock/editor-version` serves PKGBUILD text (`pkgver=` line), and a `editorVersionStatus` control
  sets its status.
- Smoke, run on every tier-1 RID with published binaries, a temp `GHCP_HOME` and every URL on the mock:
  - `GHCP_EDITOR_VERSION_URL` on the mock: the captured exchange and chat carry `editor-version: vscode/<mock pkgver>`.
  - With the remote probe `off` and a temp `package.json` under an injected Windows root (or, on Unix, a `0755`
    fake `code` on an injected `PATH`), the header carries that version.
  - `check-usage` exits 0 and prints the quota lines.

## Done when

1. **Observable pass condition.**
   - `dotnet fsi build.fsx gate` exits 0 on the implementation host.
   - PR CI is green on all three tier-1 jobs (`test`, `test --aot` with equal JIT/AOT CodecTests counts, extended
     `smoke`) on the final pushed head. Marking the goal Done before that run is green is a failure.
   - Guards report 0 findings, there are zero IL2xxx/IL3xxx warnings, and no new package is added.
   - Platform tests live in `tests/Ghcp.CodecTests/Platform/` (so they also run NativeAOT). Each runs on every RID,
     asserts that OS's branch, and is never skipped:
     - Unix: `RunAsync` runs a temp `0755` script found through an injected `PATH` and reads its version.
     - Windows: `RunAsync` runs `%SystemRoot%\System32\cmd.exe /d /c echo 1.2.3` by absolute path, and refuses a
       temp `fake.cmd`, unsafe names, relative/UNC/device paths and a directory named `folder.exe`; a renamed
       batch `x.exe` never writes its marker.
     - Every OS: a child that never exits is killed once a `FakeTimeProvider` passes the deadline; stdout over
       64 KiB is capped; `IEditorInstallProbe` returns the exact ordered command list (empty on Windows) and
       candidate list, with the Windows roots taken from an injected env.
   - Timers (remote 5 s, command 3 s) use `FakeTimeProvider` and `[Timeout(10_000)]`. No test sleeps or calls
     `Task.Delay`.
   - **Test quality (binding).** Each proof test below exists, passes, drives product code (not a copy of it), and
     fails under its mutation. The inputs listed are minimums: every branch the implementation adds gets a row.
     Fixtures hold only what an assertion reads.

   | Area | Proof tests (inputs) | Mutation each must catch |
   |---|---|---|
   | Precedence | remote wins over local; local command wins over `package.json`; the first command fails and the second wins; every probe fails, giving `1.104.3`; each `off` switch and both together | remote and local order swapped; constant changed |
   | Remote | 404 body containing `pkgver=1.2.3` is used; no match; transport error; timeout at 5 s falls back to local; 2 MiB body is capped and does not hang; a URL from env and from the file; `off` | status check added; deadline removed; no read cap |
   | Concurrency | the remote fake completes only after the local probe has started, otherwise the test timeout fails; 10 concurrent first requests resolve once | sequential await; resolution not cached |
   | Local | stdout with a banner line before the version; a non-semver first line (`1.2`); a command timing out at 3 s, then the next command; malformed `package.json` skipped; `version` of `""`, a number, or text with a control character skipped; Windows roots read from env (`PROGRAMFILES(X86)` included) | trim removed; first-line-only parsing; candidate order changed |
   | Windows parity | on Windows, resolution starts no process (launcher spy records 0 calls) and reads `package.json` | `code.cmd` added to the Windows list |
   | Header | the captured token exchange, `/usage` and chat carry `editor-version: vscode/<resolved>`; `auth` carries none | header still `unknown`; value captured before resolution |
   | `check-usage` | full fixture gives the exact lines; its own `/copilot_internal/user` request carries `editor-version: vscode/<resolved>`; absent snapshot gives `N/A`; entitlement 0 gives `0.0%`; fractional percentages are formatted invariantly under a `de-DE` current culture; upstream 500 exits 1; an invalid usage body exits 1; non-interactive with no origin exits 2; a valid `accountRouting` is ignored | percent computed from the wrong field; culture-sensitive formatting; constant version passed to the dispatcher; failure or parse failure exits 0 |
   | Loopback only | a HostTest started without an explicit editor URL hits the guard, not the network | the fixture left using the AUR default URL; guard removed from the editor client |
   | Remote URL input | invalid env URL exits 2 naming the variable; invalid file URL warns and uses the default; `https://u:p@h/` is never printed | env value silently ignored; user info echoed |
   | `check-usage` edges | the six probed rounding inputs give the Node strings; device flow persists the credential; a stored GHE account and a config `gheDomain` each exit 1; an invalid `accountRouting` exits 1 | `ToString("F1")` midpoint differing from `toFixed`; no persist |
   | Secrets | with every log level and both console streams captured, no fake token appears | token logged |

2. **Judging artifact.** `gate --json`, the PR CI run id on the final head, and
   `docs/evidence/0004b-editor-version-check-usage.md`.
3. **Failure control.**
   - No test or smoke step leaves loopback.
   - A real VS Code install and a real AUR fetch are **external**: optional manual checks, never required or in CI.
   - If a tier-1 runner cannot kill a process tree or cap stdout, stop and report. Never skip the test.
   - Mutations of another OS's platform code are proven by one CI run of a temporary `mut/0004b` branch, expected to
     go red on the named tests. Delete the branch afterwards.
4. **Out of scope.** Additional VS Code install paths (such as the 1.149 `<commit>` folder): a later parity
   discussion, never a silent addition. Dashboard quota (0016).
5. **Evidence plan.**
   - The proof table with the observed red test per mutation (local run or the `mut/0004b` run id).
   - JIT/AOT CodecTests counts per RID.
   - Smoke output per RID, including the captured `editor-version`.
   - A re-run of the dated Node/Bun Windows probe above, if the host still has both runtimes.
   - Design-doc edits: slice-map and `.harness/slice-dependencies.txt` rows, the parity-matrix row statuses, the
     harness-and-ci smoke list, and the 0003 delta `noninteractive-start` extended to `check-usage` (exit 2 when
     non-interactive with no origin). Usage errors of `check-usage` go through 0004's `GhcpCli` exit-2 mapping.
6. **Mergeable alone.** Yes. Without a reachable remote, a VS Code install or `package.json`, the header becomes
   `vscode/1.104.3` (the ghc-proxy constant). Every 0001-0004 smoke case stays green.
